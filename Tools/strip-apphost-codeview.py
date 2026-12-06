#!/usr/bin/env python3
r"""Clear a disclosing CodeView record out of the two shipping Windows apphosts.

Why this file exists
--------------------
`dotnet publish` builds a native launcher (`apphost.exe` from the runtime pack) and
renames it to the assembly's name. Microsoft compiled that template on its own CI
machine, so the template carries an IMAGE_DEBUG_TYPE_CODEVIEW record naming
`D:\a\_work\1\s\src\runtime\artifacts\obj\win-x64.Release\corehost\apphost\standalone\
apphost.pdb`. No MSBuild property reaches those bytes: they arrive with the template,
and `-p:DebugType=none`, PathMap, Deterministic and ContinuousIntegrationBuild all act
on the compile of *our* assembly, not on a launcher that was already linked. Our payload
rule attributes first-party status by filename prefix, so our own filename carrying
Microsoft's build root still blocks -- which is the correct verdict for a shipped
artifact and the wrong thing to leave unaddressed.

The remedy is to remove the disclosure from those two files, between the publishing and
the packaging, rather than to reclassify them as third-party or to stop shipping an
apphost. This tool does exactly that and nothing else.

What is modified
----------------
For each entry of the IMAGE_DEBUG_DIRECTORY (data directory 6) that is
  * of type IMAGE_DEBUG_TYPE_CODEVIEW (2),
  * whose record begins with the `RSDS` signature, and
  * whose path bytes contain one of the disclosure patterns,

two ranges are zeroed:
  1. the path bytes of that record: `[record + 24, record + SizeOfData)`, i.e. after
     the `RSDS` signature, the 16-byte GUID and the 4-byte age. Those three fields are
     preserved, so a crash report can still identify the build the launcher came from.
  2. the last twelve bytes of that entry: SizeOfData, AddressOfRawData and
     PointerToRawData. Characteristics, TimeDateStamp, MajorVersion, MinorVersion and
     Type are preserved, so a reader sees a CodeView entry that was cleared rather than
     an entry that never existed.

What is preserved
-----------------
MS-DOS header, NT headers, the section table, every section's virtual and raw sizes,
SectionCharacteristics, the file alignment, the Optional Header CheckSum, the attribute
certificate directory, the export/import/delay-import/IAT tables, the resource directory
(version identity), TLS, LOAD_CONFIG (including guard-check metadata) and every other
debug record. Nothing is resized, repadded or relocated: the file keeps its exact byte
count, so the payload manifest, the ZIP, the MSI cabinet and the version-identity rule
see the same sizes as before.

Why the image stays loadable
----------------------------
The Windows loader maps sections according to the section table and resolves imports
through the import directory; it does not read the debug directory to decide anything
about loading. The cleared bytes live in a readable data section, hold no instruction,
and are referenced only by the one directory entry this tool also zeroes, so after the
clear nothing points into them. An entry that declares SizeOfData = 0 is the shape the
loader and the symbol consumers already handle for an image with no CodeView record:
the image simply has no PDB path to advertise, which is the intent, because no .pdb
ships in the payload (`windows-payload-rules.json` denies the extension).

Fail-closed
-----------
Every uncertainty is a non-zero refusal, never a warning: a missing target, an image
that is not a native PE, an image carrying an Authenticode certificate (this tool does
not re-sign, so it must not invalidate a signature), a debug table whose size is not a
whole number of entries, a record that maps into no section or runs past the file, an
RVA/offset pair that disagrees with the section mapping, a CodeView record that is not
`RSDS`, records that overlap each other, and -- the post-condition that ties all of it
to the gate -- any disclosure pattern that would still be present after the planned
clear. Nothing is written unless the in-memory result of the write is proven clean
first, so a refusal leaves the input byte-identical.

    python Tools/strip-apphost-codeview.py \
        --target build/windows/app/RetouchStudio.exe \
        --target build/windows/app/AI/RetouchStudio.AI.Worker.exe \
        --rules Tools/windows-payload-rules.json
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import struct
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
if HERE not in sys.path:
    sys.path.insert(0, HERE)

import winpe  # noqa: E402

DIRECTORY_CERTIFICATE = 4
DIRECTORY_DEBUG = 6
DEBUG_ENTRY_SIZE = 28
DEBUG_TYPE_CODEVIEW = 2
CODEVIEW_SIGNATURE = b"RSDS"
# signature(4) + GUID(16) + age(4): everything before the NUL-terminated PDB path.
CODEVIEW_HEADER_SIZE = 4 + 16 + 4
FIELD_SIZE_OF_DATA = 16
FIELD_ADDRESS_OF_RAW_DATA = 20
FIELD_POINTER_TO_RAW_DATA = 24
# Used only when the caller does not name a rules table. The gate's own list is read
# from `disclosure.patterns` in Tools/windows-payload-rules.json so that this tool and
# the payload check cannot drift apart; the fallback keeps the tool usable standalone.
FALLBACK_NEEDLES = ["D:\\a\\", "D:/a/"]
MAX_DEBUG_ENTRIES = 4096
VERDICT = "APPHOST CODEVIEW STRIP"


class StripError(Exception):
    """Raised for every condition this tool refuses to act on.

    The message is the operator-facing explanation, so it names the file, the structure
    and the value that made the refusal necessary.
    """


def digest(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def _headers_end(data: bytes) -> int:
    """First byte after the headers and section table: the region never written here."""
    e_lfanew = struct.unpack_from("<I", data, 0x3C)[0]
    coff = e_lfanew + 4
    number_of_sections, size_of_optional = struct.unpack_from("<HH", data, coff + 2)
    return coff + 20 + size_of_optional + 40 * number_of_sections


def _offset_for_rva(pe: winpe.Pe, rva: int) -> int | None:
    for virtual_address, virtual_size, raw_pointer, raw_size in pe.sections:
        span = max(virtual_size, raw_size)
        if virtual_address <= rva < virtual_address + span:
            return raw_pointer + (rva - virtual_address)
    return None


def pe_rva_for(pe: winpe.Pe, offset: int) -> int | None:
    """The inverse of `_offset_for_rva`, for checking an entry's own RVA/offset pair."""
    for virtual_address, virtual_size, raw_pointer, raw_size in pe.sections:
        if raw_pointer <= offset < raw_pointer + max(virtual_size, raw_size):
            return virtual_address + (offset - raw_pointer)
    return None


def _span_for_offset(pe: winpe.Pe, offset: int) -> tuple[int, int] | None:
    """The (raw pointer, raw size) of the section holding a file offset, if any."""
    for _virtual_address, _virtual_size, raw_pointer, raw_size in pe.sections:
        if raw_pointer <= offset < raw_pointer + raw_size:
            return raw_pointer, raw_size
    return None


def parse_image(data: bytes, name: str) -> winpe.Pe:
    """Return a parsed image, or refuse before any structural claim is made about it."""
    if len(data) < 0x40 or data[:2] != b"MZ":
        raise StripError(f"{name} is not a PE image: no MZ signature")
    pe = winpe.parse(data, name)
    if not pe.parsed:
        raise StripError(f"{name} cannot be parsed as a PE image: the NT headers or "
                         "the optional header magic are unreadable")
    if not pe.sections:
        raise StripError(f"{name} declares no sections, so no RVA can be resolved")
    if pe.managed:
        raise StripError(f"{name} is a managed assembly (COMIMAGE_FLAGS_ILONLY is set), "
                         "not the native apphost launcher this tool is for")
    if pe.directories.get(DIRECTORY_CERTIFICATE, (0, 0))[1]:
        raise StripError(
            f"{name} carries an Authenticode certificate directory: clearing bytes would "
            "invalidate the signature and this build does not re-sign, so the strip "
            "refuses rather than shipping a broken signature")
    return pe


def debug_entries(data: bytes, name: str = "<image>") -> list[dict]:
    """Every IMAGE_DEBUG_DIRECTORY entry, with the file offsets needed to audit it.

    Refuses rather than guessing: an unreadable table means the record layout cannot be
    verified, and `winpe.parse` reporting no problem is not evidence that the debug
    directory is intact (it does not read that directory).
    """
    pe = parse_image(data, name)
    rva, size = pe.directories.get(DIRECTORY_DEBUG, (0, 0))
    if not rva or not size:
        return []
    if size % DEBUG_ENTRY_SIZE:
        raise StripError(f"{name}: the debug directory declares {size} bytes, which is not "
                         "a whole number of 28-byte entries")
    count = size // DEBUG_ENTRY_SIZE
    if count > MAX_DEBUG_ENTRIES:
        raise StripError(f"{name}: the debug directory declares {count} entries, which is "
                         "beyond any image this build produces")
    table = _offset_for_rva(pe, rva)
    if table is None or table < 0:
        raise StripError(f"{name}: the debug directory at RVA 0x{rva:x} maps into no section")
    if table + size > len(data):
        raise StripError(f"{name}: the debug directory at 0x{table:x} runs past the end of "
                         f"the file ({len(data)} bytes)")
    entries = []
    for index in range(count):
        slot = table + index * DEBUG_ENTRY_SIZE
        (_characteristics, _timestamp, _major, _minor, dtype, size_of_data,
         address_of_raw_data, pointer_to_raw_data) = struct.unpack_from(
            "<IIHHIIIi", data, slot)
        record_offset = None
        if size_of_data:
            if not pointer_to_raw_data:
                raise StripError(
                    f"{name}: debug entry {index} (type {dtype}) declares {size_of_data} "
                    "bytes of data but a zero PointerToRawData")
            if pointer_to_raw_data < 0 or pointer_to_raw_data + size_of_data > len(data):
                raise StripError(
                    f"{name}: debug entry {index} (type {dtype}) points at "
                    f"0x{pointer_to_raw_data & 0xFFFFFFFF:x}+{size_of_data} bytes, which runs "
                    "past the end of the file")
            span = _span_for_offset(pe, pointer_to_raw_data)
            if span is None:
                raise StripError(
                    f"{name}: debug entry {index} (type {dtype}) points at file offset "
                    f"0x{pointer_to_raw_data:x}, which is in no section")
            raw_pointer, raw_size = span
            if pointer_to_raw_data + size_of_data > raw_pointer + raw_size:
                raise StripError(
                    f"{name}: debug entry {index} (type {dtype}) runs past the end of the "
                    f"section holding 0x{pointer_to_raw_data:x}")
            if address_of_raw_data != pe_rva_for(pe, pointer_to_raw_data):
                raise StripError(
                    f"{name}: debug entry {index} (type {dtype}) gives AddressOfRawData "
                    f"0x{address_of_raw_data:x}, which the section mapping says should be "
                    f"0x{pe_rva_for(pe, pointer_to_raw_data):x}")
            record_offset = pointer_to_raw_data
        entries.append({
            "index": index,
            "entry_offset": slot,
            "type": dtype,
            "size_of_data": size_of_data,
            "address_of_raw_data": address_of_raw_data,
            "pointer_to_raw_data": pointer_to_raw_data,
            "record_offset": record_offset,
        })
    return entries


def read_needles(rules_path: str | None) -> list[str]:
    """The disclosure patterns the payload gate itself looks for."""
    if not rules_path:
        return list(FALLBACK_NEEDLES)
    try:
        with open(rules_path, encoding="utf-8") as handle:
            table = json.load(handle)
    except (OSError, ValueError) as error:
        raise StripError(f"packaging rules {rules_path} cannot be read: {error}") from error
    patterns = table.get("disclosure", {}).get("patterns")
    if not isinstance(patterns, list) or not patterns:
        raise StripError(f"packaging rules {rules_path} carries no disclosure.patterns")
    needles = []
    for pattern in patterns:
        if not isinstance(pattern, str) or not pattern:
            raise StripError(f"packaging rules {rules_path} has an empty disclosure pattern")
        needles.append(pattern)
    return needles


def plan(data: bytes, needles: list[str], name: str = "<image>") -> dict:
    """Decide the exact byte ranges a clear would write, without writing anything."""
    pe = parse_image(data, name)
    entries = debug_entries(data, name)
    forbidden_start = _headers_end(data)
    table_rva, table_size = pe.directories.get(DIRECTORY_DEBUG, (0, 0))
    table_offset = _offset_for_rva(pe, table_rva) if table_rva else None
    coded = [entry for entry in entries
             if entry["record_offset"] is not None and entry["index"] is not None]
    ranges: list[tuple[int, int, str]] = []
    targets = []
    for entry in entries:
        if entry["type"] != DEBUG_TYPE_CODEVIEW or not entry["size_of_data"]:
            continue
        record = entry["record_offset"]
        end = record + entry["size_of_data"]
        body = data[record + CODEVIEW_HEADER_SIZE:end]
        hits = {needle: body.count(needle.encode("utf-8")) for needle in needles}
        if not any(hits.values()):
            continue
        if data[record:record + 4] != CODEVIEW_SIGNATURE:
            raise StripError(
                f"{name}: debug entry {entry['index']} is a CodeView record beginning "
                f"{data[record:record + 4]!r}, not {CODEVIEW_SIGNATURE!r}, so its layout is "
                "not one this tool can verify")
        if record < forbidden_start:
            raise StripError(
                f"{name}: debug entry {entry['index']} points inside the headers or section "
                f"table at 0x{record:x}, which the strip may never write")
        for other in coded:
            if other["index"] == entry["index"]:
                continue
            other_end = other["record_offset"] + other["size_of_data"]
            if record < other_end and other["record_offset"] < end:
                raise StripError(
                    f"{name}: debug entry {entry['index']} overlaps debug record "
                    f"{other['index']}, so clearing one would disturb the other")
        if table_offset is not None and record < table_offset + table_size:
            if table_offset < end:
                raise StripError(
                    f"{name}: debug record {entry['index']} overlaps the debug entry table "
                    "itself, which is not a layout this tool will write into")
        ranges.append((record + CODEVIEW_HEADER_SIZE, end,
                       f"codeview-path@0x{record:x}"))
        ranges.append((entry["entry_offset"] + FIELD_SIZE_OF_DATA,
                       entry["entry_offset"] + DEBUG_ENTRY_SIZE,
                       f"debug-entry@0x{entry['entry_offset']:x}"))
        targets.append({
            "entry_offset": entry["entry_offset"],
            "record_offset": record,
            "size_of_data": entry["size_of_data"],
            "hits": hits,
        })
    candidate = bytearray(data)
    for start, end, _label in ranges:
        candidate[start:end] = b"\x00" * (end - start)
    remaining = {needle: candidate.count(needle.encode("utf-8")) for needle in needles}
    if any(remaining.values()):
        detail = ", ".join(f"{needle!r}: {count}" for needle, count in remaining.items()
                           if count)
        raise StripError(
            f"{name}: {detail} would still be present after clearing the CodeView records, "
            "because the disclosure sits in bytes outside any CodeView record this strip may "
            "clear. Removing it means editing a structure this tool does not verify, so "
            "nothing was written.")
    return {
        "name": name,
        "size": len(data),
        "entries_before": entries,
        "ranges": ranges,
        "targets": targets,
        "needles_before": {needle: data.count(needle.encode("utf-8")) for needle in needles},
        "needles_after": remaining,
        "candidate": bytes(candidate),
    }


def strip_image_file(path: str, needles: list[str]) -> dict:
    """Clear one image in place. Returns the audit record; raises StripError to refuse."""
    if not os.path.exists(path):
        raise StripError(f"{path} does not exist: the publish produced no apphost there")
    if os.path.isdir(path):
        raise StripError(f"{path} is a directory, not an apphost executable")
    with open(path, "rb") as handle:
        data = handle.read()
    decision = plan(data, needles, name=path)
    ranges = decision["ranges"]
    report = {
        "path": path,
        "size_before": len(data),
        "size_after": len(data),
        "sha256_before": digest(data),
        "sha256_after": digest(data),
        "entries_before": decision["entries_before"],
        "entries_after": decision["entries_before"],
        "ranges": ranges,
        "targets": decision["targets"],
        "needles_before": decision["needles_before"],
        "needles_after": decision["needles_after"],
        "written": False,
    }
    if not ranges:
        return report
    after = decision["candidate"]
    with open(path, "r+b") as handle:
        for start, end, _label in ranges:
            handle.seek(start)
            handle.write(b"\x00" * (end - start))
        handle.flush()
        os.fsync(handle.fileno())
    with open(path, "rb") as handle:
        reread = handle.read()
    if len(reread) != len(data):
        raise StripError(f"{path}: the file changed size during the strip "
                         f"({len(data)} to {len(reread)} bytes), which was not intended")
    for start, end, _label in ranges:
        if any(reread[index] for index in range(start, end)):
            raise StripError(f"{path}: the cleared range 0x{start:x}-0x{end:x} is not zero "
                             "after re-reading the file")
    remaining = {needle: reread.count(needle.encode("utf-8")) for needle in needles}
    if any(remaining.values()):
        raise StripError(f"{path}: {remaining} still present after re-reading the file")
    report["size_after"] = len(reread)
    report["sha256_after"] = digest(reread)
    report["entries_after"] = debug_entries(reread, path)
    report["needles_after"] = remaining
    report["written"] = True
    return report


def describe_entries(entries: list[dict]) -> str:
    if not entries:
        return "no debug directory"
    return "; ".join(
        "[{index}] type={type} size={size_of_data} rva=0x{address_of_raw_data:x} "
        "ptr=0x{pointer_to_raw_data:x}".format(**entry) for entry in entries)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("--target", action="append", default=[],
                        help="an apphost to clear; repeat once per shipping apphost")
    parser.add_argument("--needle", action="append", default=[],
                        help="a disclosure pattern that must not survive; repeatable")
    parser.add_argument("--rules", default=None,
                        help="read the patterns from this payload rules table instead of "
                             "the built-in fallback list")
    arguments = parser.parse_args(argv)
    if not arguments.target:
        print(f"{VERDICT}: FAIL (no --target was given)")
        return 1
    try:
        needles = list(arguments.needle) or read_needles(arguments.rules)
    except StripError as error:
        print(f"{VERDICT}: FAIL ({error})")
        return 1
    print("   needles: %s" % ", ".join(repr(needle) for needle in needles))
    failures = 0
    for path in arguments.target:
        try:
            report = strip_image_file(path, needles)
        except StripError as error:
            failures += 1
            print(f"   {error}")
            continue
        print(f"   target {path}")
        print("     size %d -> %d bytes" % (report["size_before"], report["size_after"]))
        print("     sha256 %s -> %s" % (report["sha256_before"], report["sha256_after"]))
        print("     debug entries before: %s" % describe_entries(report["entries_before"]))
        print("     debug entries after:  %s" % describe_entries(report["entries_after"]))
        if report["ranges"]:
            print("     cleared %d range(s): %s" % (
                len(report["ranges"]),
                ", ".join("0x%x-0x%x %s" % (start, end, label)
                          for start, end, label in report["ranges"])))
        else:
            print("     nothing cleared: no CodeView record carries a disclosure pattern")
        print("     needles before: %s" % report["needles_before"])
        print("     needles after:  %s" % report["needles_after"])
        print("     written: %s" % ("yes" if report["written"] else "no"))
    if failures:
        print(f"{VERDICT}: FAIL ({failures} target(s) refused)")
        return 1
    print(f"{VERDICT}: PASS")
    return 0


if __name__ == "__main__":
    sys.exit(main())
