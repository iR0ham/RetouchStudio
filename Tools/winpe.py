#!/usr/bin/env python3
"""Read the parts of a Windows PE image the packaging rules need, on any host.

Only the standard library is used, so the same code runs on the macOS
development machine, on a Linux container and on the Windows CI legs, where
Python is available as `python` (`.github/workflows/ci.yml`, WINDOWS_APP job).

Three questions are answered per module:

* architecture - the COFF machine plus the COM image descriptor flags, because
  Roslyn writes 0x014C for architecture-neutral managed assemblies, so the
  machine alone would call every .NET DLL a 32-bit binary;
* imports - the Import Directory and the Delay Import Directory, which is how
  the payload's dependency closure is computed instead of guessed;
* version - VS_FIXEDFILEINFO and the StringFileInfo values, decoded from the
  resource bytes without a Windows API.

The COR20 header layout is cb(4) + MajorRuntimeVersion(2) +
MinorRuntimeVersion(2) + MetaData(8) + Flags(4), so COMIMAGE_FLAGS sits at
offset 16 of the descriptor. Reading it anywhere else yields values outside the
0x1/0x2/0x4/0x8 mask and mislabels managed assemblies as native.
"""
from __future__ import annotations

import struct
from typing import Iterable

IMAGE_DIRECTORY_ENTRY_IMPORT = 1
IMAGE_DIRECTORY_ENTRY_RESOURCE = 2
IMAGE_DIRECTORY_ENTRY_DELAY_IMPORT = 13
IMAGE_DIRECTORY_ENTRY_LOAD_CONFIG = 10
IMAGE_DIRECTORY_ENTRY_CLR = 14

COMIMAGE_FLAGS_ILONLY = 0x00000001
COMIMAGE_FLAGS_32BITREQUIRED = 0x00000002
COMIMAGE_FLAGS_IL_LIBRARY = 0x00000004
COMIMAGE_FLAGS_32BITPREFERRED = 0x00000008
COMIMAGE_FLAGS_VALID_MASK = (
    COMIMAGE_FLAGS_ILONLY
    | COMIMAGE_FLAGS_32BITREQUIRED
    | COMIMAGE_FLAGS_IL_LIBRARY
    | COMIMAGE_FLAGS_32BITPREFERRED
)

VS_FIXEDFILEINFO_SIGNATURE = 0xFEEF04BD


class PeError(Exception):
    """Raised when a file claims to be a PE but cannot be parsed."""


class Pe:
    """One parsed module. `path` is kept so verdicts can name the file."""

    def __init__(self) -> None:
        self.path = ""
        self.size = 0
        self.parsed = False
        self.machine = 0
        self.machine_name = ""
        self.pe32 = False
        self.sections: list[tuple[int, int, int, int]] = []
        self.directories: dict[int, tuple[int, int]] = {}
        self.clr_flags = 0
        self.clr_flags_valid = True
        self.imports: list[str] = []
        self.delay_imports: list[str] = []
        # Non-empty means the import or delay-import table was declared but could not be read
        # to its end, so `imports` is incomplete rather than empty. The payload check turns this
        # into a block; see read_names().
        self.parse_problems: list[str] = []
        self.has_certificate = False
        self.file_version = ""
        self.product_version = ""
        self.string_values: dict[str, str] = {}
        self.product_version_text = ""

    @property
    def managed(self) -> bool:
        return bool(self.clr_flags & COMIMAGE_FLAGS_ILONLY)

    @property
    def native(self) -> bool:
        return self.parsed and not self.managed

    @property
    def architecture(self) -> str:
        """A short verdict used by the packaging report."""
        if not self.parsed:
            return "not-pe"
        if self.managed:
            if self.clr_flags & COMIMAGE_FLAGS_32BITREQUIRED:
                return "managed-32bit-required"
            if self.machine == 0x014C and not self.pe32:
                return "managed-anycpu"
            if self.clr_flags & COMIMAGE_FLAGS_32BITPREFERRED:
                return "managed-anycpu-prefer32"
            return "managed-ilonly"
        return f"native-{self.machine_name}"

    def imported_names(self) -> list[str]:
        return sorted(set(self.imports) | set(self.delay_imports))

    def __repr__(self) -> str:  # pragma: no cover - debugging aid
        return f"<Pe {self.path} {self.architecture} imports={len(self.imports)}>"


MACHINE_NAMES = {
    0x014C: "i386",
    0x8664: "amd64",
    0xAA64: "arm64",
    0x1C0: "arm",
    0x200: "ia64",
}


def _read_cstring(data: bytes, offset: int, limit: int = 256) -> str:
    end = data.find(b"\x00", offset, offset + limit)
    if end < 0:
        return ""
    return data[offset:end].decode("ascii", "replace")


def _utf16z(data: bytes, offset: int, limit: int = 512) -> tuple[str, int]:
    chars: list[str] = []
    while offset + 1 < len(data) and len(chars) < limit:
        code = struct.unpack_from("<H", data, offset)[0]
        offset += 2
        if code == 0:
            break
        chars.append(chr(code))
    return "".join(chars), offset


def parse(data: bytes, path: str = "") -> Pe:
    """Parse a PE image out of an in-memory buffer."""
    pe = Pe()
    pe.path = path
    pe.size = len(data)
    if len(data) < 0x40 or data[:2] != b"MZ":
        return pe
    e_lfanew = struct.unpack_from("<I", data, 0x3C)[0]
    if e_lfanew + 24 > len(data) or data[e_lfanew:e_lfanew + 4] != b"PE\0\0":
        return pe
    coff = e_lfanew + 4
    (
        machine,
        number_of_sections,
        _timestamp,
        _pointer_symbol,
        _number_of_symbols,
        size_of_optional,
        _characteristics,
    ) = struct.unpack_from("<HHIIIHH", data, coff)
    pe.machine = machine
    pe.machine_name = MACHINE_NAMES.get(machine, "0x%04x" % machine)
    optional = coff + 20
    if optional + 2 > len(data):
        return pe
    magic = struct.unpack_from("<H", data, optional)[0]
    if magic not in (0x10B, 0x20B):
        return pe
    pe.pe32 = magic == 0x20B
    directories_offset = optional + (112 if pe.pe32 else 96)
    # NumberOfRvaAndSizes is the four bytes immediately before the directory
    # array. A header too small to hold it means no directories are declared.
    count_slot = directories_offset - 4
    number_of_directories = 0
    if count_slot + 4 <= optional + size_of_optional and count_slot + 4 <= len(data):
        number_of_directories = struct.unpack_from("<I", data, count_slot)[0]
    pe.directories = {}
    for index in range(min(number_of_directories or 16, 16)):
        slot = directories_offset + index * 8
        if slot + 8 > len(data):
            break
        rva, size = struct.unpack_from("<II", data, slot)
        pe.directories[index] = (rva, size)
    sections_offset = optional + size_of_optional
    for index in range(number_of_sections):
        slot = sections_offset + index * 40
        if slot + 40 > len(data):
            break
        virtual_size, virtual_address, raw_size, raw_pointer = struct.unpack_from(
            "<IIII", data, slot + 8
        )
        pe.sections.append((virtual_address, virtual_size, raw_pointer, raw_size))

    def rva_to_offset(rva: int) -> int | None:
        for virtual_address, virtual_size, raw_pointer, raw_size in pe.sections:
            span = max(virtual_size, raw_size)
            if virtual_address <= rva < virtual_address + span:
                return raw_pointer + (rva - virtual_address)
        return None

    pe.has_certificate = bool(pe.directories.get(4, (0, 0))[1])

    def read_names(directive: int, descriptor_size: int, name_slot: int,
                   label: str) -> list[str]:
        rva, size = pe.directories.get(directive, (0, 0))
        if not rva or not size:
            return []
        offset = rva_to_offset(rva)
        if offset is None or offset < 0 or offset >= len(data):
            # An image that declares an import table it cannot resolve is not an image with no
            # imports. Returning the empty list here used to be indistinguishable from "this
            # module imports nothing", which made the closure rule vacuously satisfied for any
            # header malformed enough to trip it. The refusal is recorded, and the payload check
            # turns it into a block.
            pe.parse_problems.append(
                f"{label} directory declares {size} bytes at RVA 0x{rva:x}, which maps into no "
                "section")
            return []
        names: list[str] = []
        terminated = False
        stopped = False
        skipped_names = 0
        unnamed_names = 0
        first_unnamed_descriptor = -1
        for index in range(0, 4096):
            start = offset + index * descriptor_size
            if start + descriptor_size > len(data):
                pe.parse_problems.append(
                    f"{label} descriptor table ran past the end of the file at descriptor {index}")
                stopped = True
                break
            name_rva = struct.unpack_from("<I", data, start + name_slot)[0]
            first_thunk = struct.unpack_from("<I", data, start)[0]
            if name_rva == 0 and first_thunk == 0:
                terminated = True
                break
            name_offset = rva_to_offset(name_rva)
            if name_offset is None:
                # The descriptor is real but its name is unreachable, so the imported module is
                # unknown rather than absent. Dropping it silently is what let a refused import
                # disappear from the closure.
                skipped_names += 1
                continue
            name = _read_cstring(data, name_offset)
            if name:
                names.append(name)
            else:
                # The descriptor is real and its name RVA is reachable, but the string it points
                # at is empty or has no NUL inside the read window. That module is unnamed, not
                # absent, and an unnamed import cannot be matched against the refused or unsatisfied
                # lists -- so dropping it here made a corrupt table read as a complete one with a
                # smaller closure. It is counted and reported like the unreachable case above.
                unnamed_names += 1
                if first_unnamed_descriptor < 0:
                    first_unnamed_descriptor = index
        if not terminated and not stopped:
            pe.parse_problems.append(
                f"{label} descriptor table never reached its terminating zero pair")
        if skipped_names:
            pe.parse_problems.append(
                f"{skipped_names} {label} descriptor(s) name an RVA that maps into no section")
        if unnamed_names:
            pe.parse_problems.append(
                f"{unnamed_names} {label} descriptor(s) name an empty or unterminated module "
                f"string, first at descriptor {first_unnamed_descriptor}")
        return names

    pe.imports = read_names(IMAGE_DIRECTORY_ENTRY_IMPORT, 20, 12, "import")
    pe.delay_imports = read_names(IMAGE_DIRECTORY_ENTRY_DELAY_IMPORT, 32, 4, "delay-import")

    clr_rva, clr_size = pe.directories.get(IMAGE_DIRECTORY_ENTRY_CLR, (0, 0))
    if clr_rva and clr_size:
        clr_offset = rva_to_offset(clr_rva)
        if clr_offset is not None and clr_offset + 20 <= len(data):
            pe.clr_flags = struct.unpack_from("<I", data, clr_offset + 16)[0]
            pe.clr_flags_valid = not (pe.clr_flags & ~COMIMAGE_FLAGS_VALID_MASK)

    # Version information: the fixed structure carries the numeric stamps and
    # the StringFileInfo block carries the textual ones. Both are located by
    # signature rather than by walking the whole resource directory, which is
    # how the R17-T1 audit read them from a macOS host.
    signature = struct.pack("<I", VS_FIXEDFILEINFO_SIGNATURE)
    hit = data.find(signature)
    if hit >= 0 and hit + 52 <= len(data):
        vals = struct.unpack_from("<13I", data, hit)
        pe.file_version = "%d.%d.%d.%d" % (
            (vals[2] >> 16) & 0xFFFF, vals[2] & 0xFFFF,
            (vals[3] >> 16) & 0xFFFF, vals[3] & 0xFFFF,
        )
        pe.product_version = "%d.%d.%d.%d" % (
            (vals[4] >> 16) & 0xFFFF, vals[4] & 0xFFFF,
            (vals[5] >> 16) & 0xFFFF, vals[5] & 0xFFFF,
        )
    marker = "VS_VERSION_INFO".encode("utf-16-le")
    at = data.find(marker)
    if at >= 6:
        pe.string_values = _walk_version_tree(data, at - 6, at - 6)
        text = pe.string_values.get("ProductVersion", "")
        if text:
            pe.product_version_text = text
    pe.parsed = True
    return pe


def _align(value: int, modulus: int = 4) -> int:
    return (value + modulus - 1) // modulus * modulus


def _align_from(base: int, position: int, modulus: int = 4) -> int:
    """Round `position` up to the next boundary counted from `base`.

    VS_VERSION_INFO pads its members to four-byte boundaries measured from the
    start of the structure, not from the start of the file, so a version resource
    that begins at an unaligned offset inside a larger buffer still parses.
    """
    return base + _align(position - base, modulus)


def _walk_version_tree(data: bytes, offset: int, base: int, depth: int = 0,
                       out: dict[str, str] | None = None) -> dict[str, str]:
    """Collect the StringFileInfo values of a VS_VERSION_INFO tree.

    `base` is the start of the whole structure; every member is padded to a
    four-byte boundary counted from it. Treating that padding as file-absolute is
    what loses the second string entry of a nested node, which silently returns a
    tree holding only the first value.
    """
    values: dict[str, str] = {} if out is None else out
    if depth > 12 or offset + 6 > len(data) or offset < base:
        return values
    length, value_length, value_type = struct.unpack_from("<HHH", data, offset)
    if length == 0 or offset + length > len(data):
        return values
    key, after_key = _utf16z(data, offset + 6)
    value_at = _align_from(base, after_key)
    if value_type == 1 and value_length:
        raw = data[value_at:value_at + value_length * 2]
        text = raw.decode("utf-16-le", "replace").rstrip("\x00")
        if key and text:
            values[key] = text
        child_at = _align_from(base, value_at + value_length * 2)
    elif value_length:
        child_at = _align_from(base, value_at + value_length)
    else:
        child_at = value_at
    limit = offset + length
    child = child_at
    while child + 6 <= limit:
        child_length = struct.unpack_from("<H", data, child)[0]
        if child_length == 0 or child + child_length > limit:
            break
        _walk_version_tree(data, child, base, depth + 1, values)
        child = _align_from(base, child + child_length)
    return values


def read(path: str) -> Pe:
    with open(path, "rb") as handle:
        return parse(handle.read(), path)


def summary(modules: Iterable[Pe]) -> dict[str, int]:
    counts: dict[str, int] = {}
    for module in modules:
        counts[module.architecture] = counts.get(module.architecture, 0) + 1
    return counts
