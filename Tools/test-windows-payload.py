#!/usr/bin/env python3
"""Offline checks for the Windows packaging rules (R18-W1).

Runs on any host with Python 3.9 or newer: no Windows, no PowerShell, no network.
The 3.9 floor is what this suite and the engine agree on, and it is not a
statement about CI. An earlier revision of this docstring asserted that "the CI
Windows leg provisions 3.13, see .github/workflows/ci.yml"; that was false. No
workflow installs Python on a Windows job -- actions/setup-python@v7 appears
exactly once, at ci.yml:268, inside a macOS job -- while the Windows legs take the
interpreter from the runner image (PYTHON: python, ci.yml:490-493) and
Tools/build-windows.ps1 resolves it from PATH and refuses anything below 3.9. So
the version that runs these tests on a Windows leg is the image's, unpinned, and
the floor is enforced by the script rather than by the workflow.
Since round 18 this file is executed automatically: Tools/build-windows.ps1 runs
it as its "testing the packaging rule engine" step, so a rule-table change is
tested on the same leg that ships the artifact it decides. The payload is a synthetic publish directory built
by this file, and the PE images
are minimal synthetic images with real Import / Delay Import / COM image
directories and a real VS_VERSION_INFO tree, so the architecture, closure and
version rules are exercised against actual header bytes rather than mocked
answers.

    python Tools/test-windows-payload.py
"""
from __future__ import annotations

import hashlib
import importlib.util
import io
import json
import os
import re
import shutil
import stat
import struct
import sys
import tempfile
import unittest
import zipfile
from contextlib import redirect_stdout
from pathlib import Path

HERE = os.path.dirname(os.path.abspath(__file__))


def _load(module_name: str, file_name: str):
    spec = importlib.util.spec_from_file_location(
        module_name, os.path.join(HERE, file_name + ".py"))
    module = importlib.util.module_from_spec(spec)
    sys.modules[module_name] = module
    spec.loader.exec_module(module)
    return module


payload = _load("windows_payload_under_test", "windows-payload")
winpe = _load("winpe_under_test", "winpe")

RULES_PATH = Path(HERE) / "windows-payload-rules.json"
RVA_BASE = 0x1000
RAW_BASE = 0x400


def _node(key: str, value: bytes = b"", vtype: int = 0, value_length=None,
          children: bytes = b"") -> bytes:
    """One VS_VERSION_INFO tree node, 4-byte aligned like the real resource."""
    key_bytes = key.encode("utf-16-le") + b"\x00\x00"
    prefix = 6 + len(key_bytes)
    pad = (-prefix) % 4
    after_value = prefix + pad + len(value)
    child_pad = (-after_value) % 4
    length = after_value + child_pad + len(children)
    counted = len(value) // 2 if vtype == 1 else len(value)
    if value_length is not None:
        counted = value_length
    return (struct.pack("<HHH", length, counted, vtype) + key_bytes + b"\x00" * pad
            + value + b"\x00" * child_pad + children)


def version_block(file_version=(0, 0, 0, 0), product_version=None, product_text=None,
                  file_text=None) -> bytes:
    """VS_FIXEDFILEINFO plus the StringFileInfo values, as Windows writes them."""
    product_version = product_version or file_version
    high, low = file_version[0] << 16 | file_version[1], file_version[2] << 16 | file_version[3]
    phigh, plow = product_version[0] << 16 | product_version[1], (
        product_version[2] << 16 | product_version[3])
    fixed = struct.pack("<13I", 0xFEEF04BD, 0x10000, high, low, phigh, plow,
                        0, 0, 0, 0x00000004, 0, 0, 0)
    entries = b""
    if file_text is not None:
        entries += _node("FileVersion", value=file_text.encode("utf-16-le") + b"\x00\x00",
                         vtype=1, value_length=len(file_text) + 1)
    if product_text is not None:
        entries += _node("ProductVersion",
                         value=product_text.encode("utf-16-le") + b"\x00\x00",
                         vtype=1, value_length=len(product_text) + 1)
    if not entries:
        return fixed
    tree = _node("000004b0", children=entries)
    language = _node("StringFileInfo", children=tree)
    return _node("VS_VERSION_INFO", value=fixed, vtype=0, value_length=52,
                 children=language)


def codeview_record(path: str, signature: bytes = b"RSDS", guid: bytes = b"\x11" * 16,
                    age: int = 1) -> bytes:
    """An IMAGE_DEBUG_TYPE_CODEVIEW record body, shaped like the apphost's own.

    Microsoft writes exactly this: `RSDS`, a 16-byte GUID, a 4-byte age and a
    NUL-terminated PDB path, with SizeOfData = len(record) and no alignment
    padding -- the apphost record measured by the round-18 artifact is 4+16+4+96+1
    = 121 bytes, which is what this helper produces for the same path length.
    """
    body = path.encode("ascii") + b"\x00"
    return signature + guid + struct.pack("<I", age) + body


def pe_bytes(machine=0x8664, imports=(), delay_imports=(), pe32=True, managed=None,
             version=None, product_text=None, file_text=None, extra: bytes = b"",
             debug=()) -> bytes:
    """Build a PE image whose directories are real enough to parse.

    `debug` is a sequence of (IMAGE_DEBUG_TYPE, record bytes) pairs laid out as a
    real debug directory: the 28-byte entry table first, then the record bodies.
    Both `AddressOfRawData` (an RVA) and `PointerToRawData` (a file offset) are
    derived from the single section mapping this function emits, so a debug record
    is reachable by both address spaces the way the linker leaves it.
    """
    names = list(imports)
    delay = list(delay_imports)
    content = bytearray(20 * (len(names) + 1))
    strings = bytearray()
    strings_offset = len(content)
    for index, name in enumerate(names):
        name_rva = RVA_BASE + strings_offset + len(strings)
        struct.pack_into("<IIIII", content, index * 20, 0, 0, 0, name_rva, 0)
        strings += name.encode("ascii") + b"\x00"

    delay_start = len(content) + len(strings)
    content += strings
    content += bytearray(32 * (len(delay) + 1))
    delay_strings = bytearray()
    delay_strings_offset = len(content)
    for index, name in enumerate(delay):
        slot = delay_start + index * 32
        name_rva = RVA_BASE + delay_strings_offset + len(delay_strings)
        struct.pack_into("<7I", content, slot, 0, name_rva, 0, 0, 0, 0, 0)
        delay_strings += name.encode("ascii") + b"\x00"
    content += delay_strings

    clr_rva = 0
    if managed is not None:
        clr_start = len(content)
        content += bytearray(20)
        struct.pack_into("<I", content, clr_start, 96)
        struct.pack_into("<I", content, clr_start + 16, managed)
        clr_rva = RVA_BASE + clr_start

    if version is not None or product_text is not None or file_text is not None:
        content += version_block(version or (0, 0, 0, 0), version, product_text, file_text)
    debug_start = 0
    if debug:
        debug_start = len(content)
        content += bytearray(28 * len(debug))
        record_at = []
        for _dtype, blob in debug:
            record_at.append(len(content))
            content += blob
        for index, ((dtype, blob), at) in enumerate(zip(debug, record_at)):
            # Characteristics, TimeDateStamp, Major/MinorVersion, Type, SizeOfData,
            # AddressOfRawData, PointerToRawData.
            struct.pack_into("<IIHHIIIi", content, debug_start + index * 28,
                             0, 0, 0, 0, dtype, len(blob), RVA_BASE + at, RAW_BASE + at)
    content += extra

    number_of_directories = 16
    # A PE32+ optional header is 240 bytes with 16 directories: 112 bytes up to
    # and including NumberOfRvaAndSizes, then 8 bytes per directory entry.
    size_of_optional = (112 if pe32 else 96) + 8 * number_of_directories
    header = bytearray(b"MZ" + b"\x00" * 58 + struct.pack("<I", 64))
    header += b"PE\x00\x00"
    header += struct.pack("<HHIIIHH", machine, 1, 0, 0, 0, size_of_optional, 0x2022)
    optional = bytearray(struct.pack("<HBB", 0x20B if pe32 else 0x10B, 14, 0))
    optional += b"\x00" * ((112 if pe32 else 96) - 4 - len(optional))
    optional += struct.pack("<I", number_of_directories)
    directories = [
        (0, 0), (RVA_BASE, 20 * (len(names) + 1)), (0, 0), (0, 0), (0, 0), (0, 0),
        (RVA_BASE + debug_start, 28 * len(debug)) if debug else (0, 0),
        (0, 0), (0, 0), (0, 0), (0, 0), (0, 0), (0, 0),
        (RVA_BASE + delay_start, 32 * (len(delay) + 1)) if delay else (0, 0),
        (clr_rva, 96) if managed is not None else (0, 0),
        (0, 0),
    ]
    for rva, size in directories:
        optional += struct.pack("<II", rva, size)
    assert len(optional) == size_of_optional, (len(optional), size_of_optional)
    header += optional
    header += struct.pack("<8sIIIIHHII", b".text\x00\x00\x00", len(content), RVA_BASE,
                          len(content), RAW_BASE, 0, 0, 0, 0)
    header += b"\x00" * (RAW_BASE - len(header))
    return bytes(header) + bytes(content)


def write_image(directory: Path, name: str, **kwargs) -> Path:
    path = directory / name
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(pe_bytes(**kwargs))
    return path


def prune_outside_the_deny_list(prune_entries, deny_entries) -> list[str]:
    """Entries a build prune may not delete, i.e. the drift the seam forbids.

    This is a Python mirror of the guard Tools/build-windows.ps1 applies to
    `rules.buildArtifacts.pruneExtensions` before it removes a single file: a prune
    extension must already be a denied extension, so the prune can only delete bytes the
    check would block anyway. The mirror exists so the committed table can be tested
    against the rule and a drifted table can be shown to violate it without a Windows
    runner -- `pwsh` on this host is a Linux aarch64 ELF, so the PowerShell statement
    itself is NOT VERIFIED here and stays a Windows-runner claim.
    """
    denied = {str(ext).lower() for ext in deny_entries}
    return [ext for ext in prune_entries if str(ext).lower() not in denied]


class FixtureCase(unittest.TestCase):
    """Base class that builds one compliant synthetic publish directory."""

    maxDiff = None

    def setUp(self) -> None:
        self.root = Path(tempfile.mkdtemp(prefix="rspay-"))
        self.addCleanup(shutil.rmtree, self.root, ignore_errors=True)
        self.rules = self.fixture_rules()
        self.directory = self.build_payload()

    def fixture_rules(self, **overrides) -> dict:
        """The committed table with only the file list relaxed for the fixture.

        Rule semantics, deny lists, locale handling, architecture, version,
        duplicate, disclosure and executable policies are the real ones.

        `runtimeVersion.modules` is emptied here because the synthetic payload has
        no .NET runtime closure: `hostpolicy.dll` is written without a version
        resource and `System.Private.CoreLib.dll` is not created, so the band rule
        would report a gap in all 150-odd unrelated fixtures instead of only where
        it is the subject. RuntimeVersionRuleTests restores the committed block and
        stamps real synthetic resources.
        """
        data = json.loads(RULES_PATH.read_text(encoding="utf-8"))
        data["required"] = ["RetouchStudio.exe", "studioscore_core.dll"]
        data["notices"] = [{
            "path": "AI/LICENSE", "minBytes": 32,
            "mustContain": ["Permission is hereby granted"], "seam": "fixture",
        }]
        data["version"] = {"modules": ["RetouchStudio.exe"],
                           "comparison": "file-version-prefix"}
        data["runtimeVersion"] = dict(data["runtimeVersion"], modules=[])
        data["disclosure"]["firstPartyPrefixes"] = ["retouchstudio", "studioscore", "ai/"]
        for key, value in overrides.items():
            data[key] = value
        self.rules_path = self.root / "rules.json"
        self.rules_path.write_text(json.dumps(data), encoding="utf-8")
        return payload.load_rules(self.rules_path)

    def build_payload(self) -> Path:
        directory = self.root / "payload"
        write_image(directory, "RetouchStudio.exe", imports=["hostpolicy.dll"],
                    version=(1, 0, 0, 0), file_text="1.0.0.0", product_text="1.0.0+deadbeef")
        write_image(directory, "RetouchStudio.dll", imports=["coreclr.dll"], managed=1,
                    version=(1, 0, 0, 0), file_text="1.0.0.0", product_text="1.0.0+deadbeef")
        write_image(directory, "coreclr.dll", imports=["kernel32.dll", "ntdll.dll"])
        write_image(directory, "hostpolicy.dll", imports=["kernel32.dll"])
        write_image(directory, "studioscore_core.dll",
                    imports=["swiftCore.dll", "Foundation.dll", "ole32.dll"])
        write_image(directory, "swiftCore.dll", imports=["kernel32.dll", "bcrypt.dll"])
        write_image(directory, "Foundation.dll", imports=["swiftCore.dll", "kernel32.dll"])
        write_image(directory, "onnxruntime.dll", imports=["ole32.dll"])
        (directory / "RetouchStudio.deps.json").write_text('{"a":1}\n', encoding="utf-8")
        (directory / "model-catalog.json").write_text("{}\n", encoding="utf-8")
        ai = directory / "AI"
        write_image(ai, "RetouchStudio.AI.Worker.exe", imports=["hostpolicy.dll"])
        # Deliberately different bytes from the root copy: in the audited artifact
        # the two onnxruntime.dll files are byte-identical, but a duplicate pair has
        # to be created on purpose here (shutil.copy2) so each test controls it.
        write_image(ai, "onnxruntime.dll", imports=["ole32.dll", "bcrypt.dll"])
        (ai / "LICENSE").write_text(
            "MIT License\n\nPermission is hereby granted, free of charge, to any person.\n"
            + "x" * 40, encoding="utf-8")
        (directory / "cs").mkdir()
        write_image(directory / "cs", "RetouchStudio.resources.dll", managed=1)
        return directory

    def check(self, **kwargs) -> dict:
        records, problems = payload.inventory(self.directory)
        return payload.evaluate(records, self.rules, **kwargs, problems=problems)

    def violations(self, report: dict, rule: str) -> list[dict]:
        return [v for v in report["violations"] if v["rule"] == rule]

    def blocked(self, report: dict, rule: str) -> list[str]:
        return [v["path"] for v in self.violations(report, rule)
                if v["severity"] == "block"]

    def cli(self, argv: list[str]) -> tuple[int, str]:
        buffer = io.StringIO()
        with redirect_stdout(buffer):
            code = payload.main(argv)
        return code, buffer.getvalue()


class RulesLoadingTests(unittest.TestCase):
    def setUp(self) -> None:
        self.root = Path(tempfile.mkdtemp(prefix="rspay-"))
        self.addCleanup(shutil.rmtree, self.root, ignore_errors=True)
        self.committed = json.loads(RULES_PATH.read_text(encoding="utf-8"))

    def write(self, data: dict) -> Path:
        path = self.root / "rules.json"
        path.write_text(json.dumps(data), encoding="utf-8")
        return path

    def test_committed_table_loads(self) -> None:
        rules = payload.load_rules(RULES_PATH)
        self.assertEqual(rules["schema"], payload.RULES_SCHEMA)
        self.assertEqual(rules["arch"]["allowedNativeMachines"], ["0x8664"])
        self.assertGreaterEqual(len(rules["refusedNames"]), 100)

    def test_committed_deny_list_covers_the_measured_census_classes(self) -> None:
        rules = self.committed
        refused = {name.lower() for name in rules["refusedNames"]}
        for name in ("SwiftSyntax.dll", "swbBuildService.dll", "SPMBuildCore.dll",
                     "CoreCommands.dll", "FoundationMacros.dll", "liblldb.dll"):
            self.assertIn(name.lower(), refused, name)

    def test_committed_deny_list_keeps_the_net_ambiguous_names_out(self) -> None:
        refused = {name.lower() for name in self.committed["refusedNames"]}
        for name in self.committed["provenance"]["ambiguousNamesMovedToCopyStep"]:
            self.assertNotIn(name.lower(), refused, name)

    def test_bad_schema_is_rejected(self) -> None:
        path = self.write({"schema": "other/0"})
        with self.assertRaises(payload.RuleError):
            payload.load_rules(path)

    def test_invalid_json_is_rejected(self) -> None:
        path = self.root / "broken.json"
        path.write_text("{nope", encoding="utf-8")
        with self.assertRaises(payload.RuleError):
            payload.load_rules(path)

    def test_missing_key_is_rejected(self) -> None:
        data = dict(self.committed)
        del data["notices"]
        with self.assertRaises(payload.RuleError):
            payload.load_rules(self.write(data))

    def test_self_contradicting_table_is_rejected(self) -> None:
        data = dict(self.committed)
        data["refusedNames"] = list(data["refusedNames"]) + ["Foundation.dll"]
        with self.assertRaises(payload.RuleError) as caught:
            payload.load_rules(self.write(data))
        self.assertIn("foundation.dll", str(caught.exception).lower())

    def test_absent_table_is_rejected(self) -> None:
        with self.assertRaises(payload.RuleError):
            payload.load_rules(self.root / "nope.json")

    # --- issue #154: R10's selection policy is settled at load time, not at report time --- #

    def disclosure_table(self, **overrides) -> dict:
        data = dict(self.committed)
        disclosure = dict(data["disclosure"])
        disclosure.update(overrides)
        data["disclosure"] = disclosure
        return data

    def test_extensionless_screening_defaults_to_on_when_the_key_is_absent(self) -> None:
        # A table that omits the key must not silently become the permissive one: the defect
        # being fixed is a silent skip, so the default has to be the fail-closed value.
        data = self.disclosure_table()
        data["disclosure"].pop("scanExtensionless", None)
        rules = payload.load_rules(self.write(data))
        self.assertIs(rules["_disclosure_extensionless"], True)

    def test_non_boolean_scan_extensionless_is_rejected(self) -> None:
        # `"false"`, `0` and `""` are all truthy-or-not traps in a gate switch.
        for value in ("false", 0, 1, [], None):
            with self.subTest(value=value):
                with self.assertRaises(payload.RuleError):
                    payload.load_rules(self.write(self.disclosure_table(
                        scanExtensionless=value)))

    def test_explicit_false_scan_extensionless_is_accepted(self) -> None:
        # The validator refuses wrong types, not the value it dislikes: an operator who turns
        # the widening off on purpose must be able to do it, or the check is a ratchet rather
        # than a policy.
        rules = payload.load_rules(self.write(self.disclosure_table(scanExtensionless=False)))
        self.assertIs(rules["_disclosure_extensionless"], False)

    def test_empty_block_extension_is_rejected(self) -> None:
        # `""` in blockExtensions would not name a set of files, it would name "every leaf
        # without a dot" -- the same widening R10 now expresses explicitly. Refusing it keeps
        # the empty suffix meaning exactly one thing.
        with self.assertRaises(payload.RuleError) as caught:
            payload.load_rules(self.write(self.disclosure_table(
                blockExtensions=list(self.committed["disclosure"]["blockExtensions"]) + [""])))
        self.assertIn("blockExtensions", str(caught.exception))

    def test_dot_block_extension_is_rejected(self) -> None:
        # "." never matches `_suffix()` output, so it reads like a wildcard and does nothing.
        with self.assertRaises(payload.RuleError):
            payload.load_rules(self.write(self.disclosure_table(
                blockExtensions=list(self.committed["disclosure"]["blockExtensions"]) + ["."])))

    def test_empty_first_party_prefix_is_rejected(self) -> None:
        # An empty prefix matches every leaf, which would escalate every advisory third-party
        # finding to a block: a widening in the opposite direction, and equally silent.
        with self.assertRaises(payload.RuleError):
            payload.load_rules(self.write(self.disclosure_table(
                firstPartyPrefixes=list(self.committed["disclosure"]["firstPartyPrefixes"])
                + [""])))

    def test_non_lowercase_first_party_prefix_is_rejected(self) -> None:
        # Prefixes are compared against lowered paths, so a capitalised entry can never match
        # and first-party blocking would quietly disappear for that file.
        with self.assertRaises(payload.RuleError) as caught:
            payload.load_rules(self.write(self.disclosure_table(
                firstPartyPrefixes=list(self.committed["disclosure"]["firstPartyPrefixes"])
                + ["AI/Worker"])))
        self.assertIn("never match", str(caught.exception))

    def test_committed_prefixes_are_all_lowercase(self) -> None:
        # The committed table must satisfy the rule above, not just the rejections.
        prefixes = self.committed["disclosure"]["firstPartyPrefixes"]
        self.assertEqual([p for p in prefixes if p != p.lower()], [])
        self.assertNotIn("", prefixes)

    def test_block_extensions_are_lowered_when_derived(self) -> None:
        # `_suffix()` always returns a lowercase suffix, so a table entry written as ".TXT"
        # either gets lowered on load or silently matches nothing. The committed table is
        # lowercase, so only a derived-set assertion can observe which of the two happened.
        rules = payload.load_rules(self.write(self.disclosure_table(
            blockExtensions=[".TXT", ".DLL"])))
        self.assertEqual(rules["_disclosure_extensions"], {".txt", ".dll"})
        self.assertNotIn(".TXT", rules["_disclosure_extensions"])

    def test_mandated_set_is_derived_from_the_paths_the_table_demands(self) -> None:
        # Not a copy of the list: the selection set is computed from `required` and
        # `notices[].path`, so a path added to either is screened without also being added to a
        # second place that can drift.
        rules = payload.load_rules(RULES_PATH)
        mandated = rules["_disclosure_mandated"]
        for entry in rules["notices"]:
            self.assertIn(entry["path"].lower(), mandated)
        for path in rules["required"]:
            self.assertIn(path.lower(), mandated)
        self.assertNotIn("nothing/whatever.dll", mandated)

    def test_only_the_shipped_licence_is_a_mandated_extension_less_leaf(self) -> None:
        # The scope claim of this slice, pinned: exactly one mandated payload file has no
        # extension, and it is the one the disclosure fix is about. A future mandate of another
        # extension-less file is allowed but must be registered here deliberately, because it
        # changes what the gate screens.
        rules = payload.load_rules(RULES_PATH)
        extensionless = sorted(path for path in rules["_disclosure_mandated"]
                               if payload._suffix(path) == "")
        self.assertEqual(extensionless, ["ai/license"])

    def test_committed_table_admits_the_licence_as_first_party(self) -> None:
        # The second gap in the report: the licence is now screened *and* attributed, so a
        # disclosure inside it blocks rather than being reported away.
        rules = payload.load_rules(RULES_PATH)
        self.assertIn("ai/license", rules["_first_party"])
        lowered, leaf = "ai/license", "license"
        self.assertTrue(any(leaf.startswith(prefix) or lowered.startswith(prefix)
                            for prefix in rules["_first_party"]))


class InventoryTests(unittest.TestCase):
    def setUp(self) -> None:
        self.root = Path(tempfile.mkdtemp(prefix="rspay-"))
        self.addCleanup(shutil.rmtree, self.root, ignore_errors=True)

    def test_relative_posix_paths_and_digests(self) -> None:
        directory = self.root / "p"
        (directory / "sub").mkdir(parents=True)
        (directory / "a.dll").write_bytes(b"123")
        (directory / "sub" / "b.txt").write_text("hello", encoding="utf-8")
        records, problems = payload.inventory(directory)
        self.assertEqual(problems, [])
        self.assertEqual([r["path"] for r in records], ["a.dll", "sub/b.txt"])
        self.assertEqual(records[0]["sha256"], hashlib.sha256(b"123").hexdigest())
        self.assertEqual(records[0]["bytes"], 3)

    def test_symlink_is_a_problem_not_a_record(self) -> None:
        directory = self.root / "p"
        directory.mkdir()
        (directory / "real.dll").write_bytes(b"1")
        try:
            (directory / "link.dll").symlink_to(directory / "real.dll")
        except OSError as exc:
            # A Windows runner without SeCreateSymbolicLinkPrivilege (Developer Mode off,
            # no elevation) refuses the link with WinError 1314 before the rule under test
            # ever sees a path. Failing to build the fixture is not the rule passing, so the
            # row names itself unexercised on that runner instead of reporting green. The
            # payload rule itself stays covered on any runner that can make a link, and
            # `inventory()` still refuses a link it finds, which is what a real build emits.
            if getattr(exc, "winerror", None) == 1314:
                self.skipTest("WinError 1314: this runner may not create symlinks, so the "
                              "symlink-is-a-problem rule is unexercised here")
            raise
        records, problems = payload.inventory(directory)
        self.assertEqual([r["path"] for r in records], ["real.dll"])
        self.assertEqual([p["rule"] for p in problems], ["symlink"])


class _FakeStatResult:
    """A stand-in for os.stat_result with the Windows-only attributes filled in.

    `os.stat_result` cannot carry `st_file_attributes` on a POSIX build, so a
    reparse point -- the object class S_ISLNK cannot see on Windows -- can only be
    represented by an object with the same attributes. `refuse_indirection()` reads
    nothing else, which is what makes the case runnable on every host instead of
    only on a Windows one that may lack the privilege to make a junction.
    """

    def __init__(self, mode, file_attributes=None, reparse_tag=None) -> None:
        self.st_mode = mode
        self.st_size = 0
        if file_attributes is not None:
            self.st_file_attributes = file_attributes
        if reparse_tag is not None:
            self.st_reparse_tag = reparse_tag


class NoFollowTests(unittest.TestCase):
    """`sha256_of()` must record the entry's own bytes on every platform.

    Red B of run 47008775072: the engine named `os.O_NOFOLLOW` and `os.O_CLOEXEC`
    outright. Windows CPython defines neither (CPython documents O_CLOEXEC under
    "only available on Unix" and O_NOFOLLOW under "extensions and not present if
    they are not defined by the C library"), and the lookup failed while the
    arguments of `os.open()` were still being evaluated -- before any syscall, so
    for every call site. 76 of the 113 rows errored and the payload decision was
    never reached. These cases pin the property, not the flag: the simulated-Windows
    rows force the module's own constants to 0 and still require a refusal, because
    that is the state the windows-app leg is in.
    """

    ABSENT = object()

    def setUp(self) -> None:
        self.root = Path(tempfile.mkdtemp(prefix="rsnofollow-"))
        self.addCleanup(shutil.rmtree, self.root, ignore_errors=True)

    def _patch(self, target, name, value) -> None:
        original = getattr(target, name, self.ABSENT)
        if original is self.ABSENT:
            self.addCleanup(delattr, target, name)
        else:
            self.addCleanup(setattr, target, name, original)
        setattr(target, name, value)

    def _refusing_lstat(self, result) -> None:
        """Force lstat's answer while making any open() a hard failure."""
        self._patch(payload.os, "lstat", lambda path, *a, **k: result)
        self._patch(payload.os, "open", lambda *a, **k: self.fail(
            "sha256_of() opened the entry although the pre-open refusal should have stopped it"))

    def test_plain_file_hashes_and_the_posix_flags_are_unchanged(self) -> None:
        target = self.root / "a.dll"
        target.write_bytes(b"12345")
        seen = {}
        real_open = os.open

        def spy(path, flags, *a, **k):
            seen["flags"] = flags
            return real_open(path, flags, *a, **k)

        self._patch(payload.os, "open", spy)
        self.assertEqual(payload.sha256_of(target),
                         hashlib.sha256(b"12345").hexdigest())
        if hasattr(os, "O_NOFOLLOW") and hasattr(os, "O_CLOEXEC"):
            # The Unix open() request must keep asking for exactly what it asked for
            # before this repair: read-only, no-follow, close-on-exec. O_BINARY is not
            # defined on this platform, so it contributes nothing to the value.
            self.assertEqual(seen["flags"],
                             os.O_RDONLY | os.O_NOFOLLOW | os.O_CLOEXEC)
        else:  # pragma: no cover - Windows only
            self.assertEqual(seen["flags"],
                             os.O_RDONLY | getattr(os, "O_BINARY", 0))

    def test_hashing_a_crlf_file_digests_the_exact_bytes(self) -> None:
        # The digest must be over the bytes on disk, whatever their line endings. On a
        # Windows leg opened in the C library's default text mode, os.read() folds every
        # CRLF to LF, so this row is the one that distinguishes "the file's bytes" from
        # "the file's bytes with the newlines the CRT chose": a payload that carries CRLF
        # text is normal (notices, licenses, JSON written by PowerShell), and the manifest
        # digest has to match what the packer put in the zip and the MSI.
        raw = b"line one\r\nline two\r\n\r\ntrailing\r"
        target = self.root / "NOTICE.txt"
        target.write_bytes(raw)
        self.assertGreaterEqual(raw.count(b"\r\n"), 2)
        digest = payload.sha256_of(target)
        self.assertEqual(digest, hashlib.sha256(raw).hexdigest())
        self.assertNotEqual(digest,
                            hashlib.sha256(raw.replace(b"\r\n", b"\n")).hexdigest())

    def test_hashing_refuses_a_short_read(self) -> None:
        # If a descriptor ever does yield fewer bytes than it reports, that is a refusal
        # naming both counts -- not a silently wrong digest, and not a digest of content
        # the payload entry never held.
        target = self.root / "one.dll"
        target.write_bytes(b"0123456789")

        class TranslateReads:
            """Forward payload.os, but drop the last byte of the first chunk."""

            def __init__(self, real):
                self._real = real
                self.dropped = False

            def __getattr__(self, name):
                return getattr(self._real, name)

            def read(self, fd, size):
                data = self._real.read(fd, size)
                if data and not self.dropped:
                    self.dropped = True
                    return data[:-1]
                return data

        proxy = TranslateReads(os)
        self._patch(payload, "os", proxy)
        with self.assertRaisesRegex(payload.RuleError, "yielded 9 while") as caught:
            payload.sha256_of(target)
        self.assertIn("reported 10 bytes", str(caught.exception))

    def test_symlink_is_refused_before_any_open(self) -> None:
        real = self.root / "real.dll"
        real.write_bytes(b"target-bytes")
        link = self.root / "link.dll"
        try:
            link.symlink_to(real)
        except OSError as exc:
            if sys.platform == "win32":
                # Unprivileged Windows runners refuse with WinError 1314 (or 1311).
                # Failing to build the fixture is not the rule passing, so the row names
                # itself unexercised there; the mode-shaped half is covered by
                # test_refusal_survives_absent_unix_flags, which needs no privilege.
                self.skipTest("this Windows runner cannot create a symbolic link (%s), so the "
                              "S_ISLNK half of the refusal is unexercised here" % exc)
            raise
        with self.assertRaisesRegex(payload.RuleError, "symbolic link"):
            payload.sha256_of(link)

    def test_reparse_point_is_refused_by_attribute_not_by_mode(self) -> None:
        # A junction looks like an ordinary directory entry to S_ISLNK and like an
        # ordinary file to a post-open S_ISREG test; only st_file_attributes names it.
        target = self.root / "junction-like.dll"
        target.write_bytes(b"payload")
        self._refusing_lstat(_FakeStatResult(
            stat.S_IFREG | 0o644, file_attributes=0x400, reparse_tag=0xA0000003))
        with self.assertRaisesRegex(payload.RuleError, "reparse point") as caught:
            payload.sha256_of(target)
        self.assertIn("0xa0000003", str(caught.exception))

    def test_refusal_survives_absent_unix_flags(self) -> None:
        # The Windows state: the constants do not exist, so the module fell back to 0.
        # Deleting the flags is the one-line "fix" this row exists to forbid -- the
        # protection has to come from the refusal, not from the flag.
        self._patch(payload, "_O_NOFOLLOW", 0)
        self._patch(payload, "_O_CLOEXEC", 0)
        target = self.root / "plain.dll"
        target.write_bytes(b"payload")
        self._refusing_lstat(_FakeStatResult(stat.S_IFLNK | 0o777))
        with self.assertRaisesRegex(payload.RuleError, "symbolic link"):
            payload.sha256_of(target)


class SyntheticPeTests(unittest.TestCase):
    def test_native_amd64(self) -> None:
        pe = winpe.parse(pe_bytes(machine=0x8664, imports=["kernel32.dll"]), "a.dll")
        self.assertTrue(pe.parsed)
        self.assertEqual(pe.architecture, "native-amd64")
        self.assertEqual(pe.imports, ["kernel32.dll"])
        self.assertFalse(pe.managed)

    def test_managed_ilonly_with_the_roslyn_machine_field(self) -> None:
        pe = winpe.parse(pe_bytes(machine=0x014C, managed=1), "b.dll")
        self.assertTrue(pe.managed)
        self.assertEqual(pe.architecture, "managed-ilonly")

    def test_clr_flags_are_read_at_offset_sixteen(self) -> None:
        """The R17-T1 reader used +24 and reported 0x00015d78 for these files."""
        pe = winpe.parse(pe_bytes(machine=0x014C, managed=1 | 2), "c.dll")
        self.assertEqual(pe.clr_flags, 3)
        self.assertTrue(pe.clr_flags_valid)
        self.assertEqual(pe.architecture, "managed-32bit-required")
        bogus = winpe.parse(pe_bytes(machine=0x014C, managed=0x00015D78), "d.dll")
        self.assertFalse(bogus.clr_flags_valid)

    def test_delay_import_names(self) -> None:
        pe = winpe.parse(pe_bytes(delay_imports=["winhttp.dll", "dwrite.dll"]), "e.dll")
        self.assertEqual(pe.delay_imports, ["winhttp.dll", "dwrite.dll"])
        self.assertEqual(pe.imported_names(), ["dwrite.dll", "winhttp.dll"])

    def test_version_resource(self) -> None:
        pe = winpe.parse(pe_bytes(version=(1, 0, 0, 0), file_text="1.0.0.0",
                                  product_text="1.0.0+abc"), "f.dll")
        self.assertEqual(pe.file_version, "1.0.0.0")
        self.assertEqual(pe.product_version, "1.0.0.0")
        self.assertEqual(pe.string_values["FileVersion"], "1.0.0.0")
        self.assertEqual(pe.product_version_text, "1.0.0+abc")

    def test_non_pe(self) -> None:
        pe = winpe.parse(b"nothing here", "g.dll")
        self.assertFalse(pe.parsed)
        self.assertEqual(pe.architecture, "not-pe")

    def test_version_tree_is_read_from_a_misaligned_block(self) -> None:
        """The synthetic resource does not start on a four-byte file offset, which is
        how the same bytes look inside an extracted MSI stream. Padding counted from
        the structure start - not from the file start - is what keeps both string
        entries reachable; counting from the file start yields only the first one."""
        raw = pe_bytes(machine=0x8664, imports=["hostpolicy.dll"], version=(1, 0, 0, 0),
                       file_text="1.0.0.0", product_text="1.0.0+abc")
        start = raw.find("VS_VERSION_INFO".encode("utf-16-le")) - 6
        self.assertEqual(start % 4, 3)
        pe = winpe.parse(raw, "misaligned.dll")
        self.assertEqual(sorted(pe.string_values), ["FileVersion", "ProductVersion"])

    def test_version_tree_parses_at_every_base_alignment(self) -> None:
        block = version_block((1, 0, 0, 0), (1, 0, 0, 0), "1.0.0+abc", "1.0.0.0")
        for shift in range(4):
            data = bytes(b"\x00" * shift) + block + b"\x00" * 64
            values = winpe._walk_version_tree(data, shift, shift)
            self.assertEqual(sorted(values), ["FileVersion", "ProductVersion"],
                             "shift %d gave %r" % (shift, values))


class BaselineTests(FixtureCase):
    def test_compliant_payload_passes(self) -> None:
        report = self.check()
        self.assertEqual(
            [v for v in report["violations"] if v["severity"] == "block"], [],
            json.dumps(report["violations"], indent=1),
        )
        self.assertEqual(report["verdict"], "PASS")
        self.assertGreaterEqual(report["modules"], 9)

    def test_no_version_requested_skips_the_version_rule(self) -> None:
        write_image(self.directory, "RetouchStudio.exe", imports=["hostpolicy.dll"],
                    version=(8, 50, 19001, 0), file_text="8.50.19001.0")
        report = self.check()
        self.assertEqual(self.violations(report, "version-mismatch"), [])


class DenyRuleTests(FixtureCase):
    def test_import_library_blocks(self) -> None:
        (self.directory / "onnxruntime.lib").write_bytes(b"!\n" + b"\x00" * 40)
        report = self.check()
        self.assertEqual(self.blocked(report, "denied-extension"), ["onnxruntime.lib"])
        self.assertEqual(report["verdict"], "FAIL")

    def test_debug_symbol_blocks(self) -> None:
        (self.directory / "RetouchStudio.pdb").write_bytes(b"MDB" + b"\x00" * 20)
        report = self.check()
        self.assertEqual(self.blocked(report, "denied-extension"), ["RetouchStudio.pdb"])

    def test_denied_extension_applies_inside_ai(self) -> None:
        (self.directory / "AI" / "onnxruntime_providers_azure.lib").write_bytes(b"!\n")
        report = self.check()
        self.assertEqual(self.blocked(report, "denied-extension"),
                         ["AI/onnxruntime_providers_azure.lib"])

    def test_refused_compiler_module_blocks(self) -> None:
        write_image(self.directory, "SwiftSyntax.dll")
        report = self.check()
        self.assertEqual(self.blocked(report, "refused-name"), ["SwiftSyntax.dll"])
        self.assertEqual(report["verdict"], "FAIL")

    def test_refused_package_manager_module_blocks(self) -> None:
        write_image(self.directory, "swbBuildService.dll")
        self.assertEqual(self.blocked(self.check(), "refused-name"),
                         ["swbBuildService.dll"])

    def test_refused_name_blocks_inside_a_locale_directory(self) -> None:
        write_image(self.directory / "cs", "CoreCommands.dll")
        report = self.check()
        self.assertEqual(self.blocked(report, "refused-name"), ["cs/CoreCommands.dll"])


# The twelve names the audited R17-T1 artifact actually carried, in the root/AI split it
# actually had them in. Byte COUNTS are synthetic; the names, the split, and which pairs were
# byte-identical to their twin are the measured parts (rules.json buildArtifacts.auditedCensus,
# whose four uncaptured .pdb sizes it also declines to invent).
AUDITED_BUILD_PRODUCTS = [
    "RetouchStudio.pdb",
    "RetouchStudio.AI.pdb",
    "RetouchStudio.Core.pdb",
    "RetouchStudio.Imaging.pdb",
    "AI/RetouchStudio.AI.pdb",
    "AI/RetouchStudio.AI.Worker.pdb",
    "onnxruntime.lib",
    "onnxruntime_providers_azure.lib",
    "onnxruntime_providers_shared.lib",
    "AI/onnxruntime.lib",
    "AI/onnxruntime_providers_azure.lib",
    "AI/onnxruntime_providers_shared.lib",
]
# The pairs the census found byte-identical across the AI/ boundary.
IDENTICAL_TWIN_PAIRS = [
    "RetouchStudio.AI.pdb",
    "onnxruntime.lib",
    "onnxruntime_providers_azure.lib",
    "onnxruntime_providers_shared.lib",
]


class PublishBuildArtifactTests(FixtureCase):
    """MF-2: what a real `dotnet publish` output does to this rule engine.

    `dotnet publish` emits a program database beside every assembly it builds, and the ONNX
    Runtime package ships a static-import library beside every native DLL the import closure
    needs. Both families are denied at block severity, so an unmodified publish FAILS the gate:
    the rows below reproduce the audited shape of that failure, then show that pruning exactly
    the extension list in `buildArtifacts.pruneExtensions` clears it and nothing else.

    The PowerShell side of the seam is the part this host cannot test. `pwsh` here is a Linux
    aarch64 ELF (`exec format error`, rc 126), so `Tools/build-windows.ps1` is only structurally
    inspected; everything asserted below is the Python rule engine plus the table it reads. The
    build leg staying unverified on this machine is a Windows-runner claim, NOT VERIFIED here.
    """

    def write_build_products(self) -> None:
        for relative in AUDITED_BUILD_PRODUCTS:
            path = self.directory / relative
            path.parent.mkdir(parents=True, exist_ok=True)
            base = path.name
            # A twin pair must really be identical, because that is what made the duplicate
            # rule report on them in the census as well as the deny rule blocking them.
            if base in IDENTICAL_TWIN_PAIRS and relative.startswith("AI/"):
                path.write_bytes((self.directory / base).read_bytes())
                continue
            path.write_bytes(b"!<arch>\n" + base.encode("utf-8") * 8)

    def test_publish_output_carrying_the_audited_products_fails(self) -> None:
        baseline = self.check()
        self.write_build_products()
        report = self.check()
        blocked = sorted(self.blocked(report, "denied-extension"))
        self.assertEqual(blocked, sorted(AUDITED_BUILD_PRODUCTS))
        self.assertEqual(baseline["verdict"], "PASS")
        self.assertEqual(report["verdict"], "FAIL")
        # The duplicate rule is report-only by policy, so four of these twelve bytes are
        # counted by two rules at once. Measured as a delta against the compliant fixture,
        # which already carries its own pair: pinning an absolute group count here would make
        # an unrelated fixture edit look like a rule-table change.
        added_groups = report["duplicates"]["groups"] - baseline["duplicates"]["groups"]
        added_files = report["duplicates"]["aiFiles"] - baseline["duplicates"]["aiFiles"]
        self.assertEqual((added_groups, added_files), (len(IDENTICAL_TWIN_PAIRS),
                                                       len(IDENTICAL_TWIN_PAIRS)))
        self.assertTrue(all(v["severity"] == "report"
                            for v in self.violations(report, "duplicate-payload")))

    def test_pruning_the_table_list_clears_them_and_only_them(self) -> None:
        self.write_build_products()
        before = sorted(r["path"] for r in payload.inventory(self.directory)[0])
        prunable = {ext.lstrip(".").lower()
                    for ext in self.rules["buildArtifacts"]["pruneExtensions"]}
        for relative in list(before):
            if Path(relative).suffix.lower().lstrip(".") in prunable:
                (self.directory / relative).unlink()
        after = sorted(r["path"] for r in payload.inventory(self.directory)[0])
        self.assertEqual(set(before) - set(after), set(AUDITED_BUILD_PRODUCTS))
        self.assertEqual(self.blocked(self.check(), "denied-extension"), [])
        self.assertEqual(self.check()["verdict"], "PASS")

    def test_unpruned_leak_families_survive_the_prune_and_still_block(self) -> None:
        # .met, .cs, .wxs, .jsx and .stat are denied but deliberately NOT pruned: Swift module
        # metadata or C# source inside a shipped payload is a leak to investigate, not
        # housekeeping to delete. If someone adds them to pruneExtensions, this row goes red and
        # the gate quietly starts deleting the evidence it exists to find.
        (self.directory / "SwiftSyntax.met").write_bytes(b"module\n")
        (self.directory / "Leak.cs").write_text("class L {}\n", encoding="utf-8")
        pruned = [e for e in self.rules["buildArtifacts"]["pruneExtensions"]]
        self.assertEqual([e for e in (".met", ".cs") if e in pruned], [])
        report = self.check()
        self.assertEqual(sorted(self.blocked(report, "denied-extension")),
                         ["Leak.cs", "SwiftSyntax.met"])

    def test_committed_prune_list_cannot_narrow_the_gate(self) -> None:
        # The real table, against the real rule: every prune entry is already a deny entry, so
        # the prune is incapable of deleting a file the check would have allowed.
        committed = payload.load_rules(RULES_PATH)
        self.assertEqual(
            prune_outside_the_deny_list(committed["buildArtifacts"]["pruneExtensions"],
                                        committed["denyExtensions"]), [])
        self.assertEqual(committed["buildArtifacts"]["auditedCensus"]["paths"],
                         AUDITED_BUILD_PRODUCTS)
        self.assertEqual(
            committed["buildArtifacts"]["auditedCensus"]["libCount"]
            + committed["buildArtifacts"]["auditedCensus"]["pdbCount"],
            len(AUDITED_BUILD_PRODUCTS))

    def test_a_prune_entry_the_deny_list_does_not_cover_is_refused(self) -> None:
        drifted = dict(self.rules["buildArtifacts"])
        drifted["pruneExtensions"] = list(drifted["pruneExtensions"]) + [".json"]
        self.assertEqual(prune_outside_the_deny_list(drifted["pruneExtensions"],
                                                    self.rules["denyExtensions"]), [".json"])


class CommittedTableAgreementTests(FixtureCase):
    """MF-6: the committed `required` and `notices` lists against one real payload shape.

    `fixture_rules` relaxes `required` to two names and the `AI/LICENSE` floor to 32 bytes so
    that most rows can concentrate on one rule at a time. That relaxation is itself a blind
    spot: a typo in the committed list, or a floor the build cannot meet, passes every other
    test in this file. This class keeps the committed file lists and supplies what they ask
    for. The `version` modules list stays relaxed to the apphost, because stamping seven
    managed modules is the version rule's own coverage, not this one.
    """

    def fixture_rules(self, **overrides) -> dict:
        super().fixture_rules(**overrides)
        committed = json.loads(RULES_PATH.read_text(encoding="utf-8"))
        data = json.loads(self.rules_path.read_text(encoding="utf-8"))
        data["required"] = committed["required"]
        data["notices"] = committed["notices"]
        # The committed disclosure prefixes are committed state too: without this
        # restore, the fixture rewrite made the licence pair's escalation
        # unobservable and revertible (finding F-2).
        data["disclosure"]["firstPartyPrefixes"] = committed["disclosure"]["firstPartyPrefixes"]
        self.rules_path.write_text(json.dumps(data), encoding="utf-8")
        return payload.load_rules(self.rules_path)

    def build_payload(self) -> Path:
        directory = super().build_payload()
        write_image(directory, "RetouchStudio.Core.dll", imports=["coreclr.dll"], managed=1)
        write_image(directory, "RetouchStudio.Imaging.dll", imports=["coreclr.dll"], managed=1)
        write_image(directory, "RetouchStudio.AI.dll", imports=["coreclr.dll"], managed=1)
        (directory / "RetouchStudio.runtimeconfig.json").write_text('{"r":1}\n', encoding="utf-8")
        ai = directory / "AI"
        write_image(ai, "RetouchStudio.AI.dll", imports=["coreclr.dll"], managed=1)
        (ai / "RetouchStudio.AI.Worker.deps.json").write_text('{"a":1}\n', encoding="utf-8")
        (ai / "RetouchStudio.AI.Worker.runtimeconfig.json").write_text('{"r":1}\n',
                                                                       encoding="utf-8")
        # The fixture's own LICENSE is ~103 bytes, which the relaxed 32-byte floor accepts and
        # the committed 200-byte floor blocks. The real nupkg text is 1094 bytes (recorded in
        # NoticeFailClosedTests), so stand in for it with a notice that actually clears 200.
        (ai / "LICENSE").write_text(
            "MIT License\n\nCopyright (c) Microsoft Corporation.\n\n"
            "Permission is hereby granted, free of charge, to any person obtaining a copy of "
            "this software and associated documentation files (the \"Software\"), to deal in "
            "the Software without restriction, including without limitation the rights to use, "
            "copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the "
            "Software, and to permit persons to whom the Software is furnished to do so, "
            "subject to the following conditions.\n", encoding="utf-8")
        (ai / "ThirdPartyNotices.txt").write_text(
            "OPEN NOTICES AND INFORMATION\nDo Not Translate or Localize\n\n"
            "This file is based on or incorporates material from the projects listed below "
            "(Third Party IP). The original copyright notice and the license under which "
            "Microsoft received such Third Party IP, are set forth below.\n\n"
            + "Redistribution and use in source and binary forms, with or without\n"
            "modification, are permitted.\n\n" * 40, encoding="utf-8")
        # The committed table also names the payload-root licence pair, and the
        # build copies those two paths byte for byte from the repo, so the
        # fixture mirrors the copy exactly: same sources, same bytes, no
        # stand-in text (the floors in the table are the measured source sizes).
        repo_root = Path(HERE).parent
        (directory / "LICENSE.txt").write_bytes((repo_root / "LICENSE").read_bytes())
        (directory / "NOTICES.txt").write_bytes(
            (repo_root / "Windows" / "THIRD_PARTY_NOTICES.txt").read_bytes())
        # dotnet-LICENSE.txt / dotnet-ThirdPartyNotices.txt / swift-LICENSE.txt /
        # foundation-LICENSE.txt are vendored upstream texts under Windows/notices/
        # and the build copies them byte for byte into the payload root, so the
        # fixture mirrors the copy exactly: same sources, same bytes (the floors
        # in the table are the measured upstream sizes).
        for vendored in ("dotnet-LICENSE.txt", "dotnet-ThirdPartyNotices.txt",
                         "swift-LICENSE.txt", "foundation-LICENSE.txt"):
            (directory / vendored).write_bytes(
                (repo_root / "Windows" / "notices" / vendored).read_bytes())
        return directory

    def test_committed_required_list_is_satisfiable_and_agrees_with_the_fixture(self) -> None:
        committed = payload.load_rules(RULES_PATH)
        present = {r["path"] for r in payload.inventory(self.directory)[0]}
        self.assertEqual([p for p in committed["required"] if p not in present], [])
        report = self.check()
        self.assertEqual(self.blocked(report, "missing-required"), [])
        self.assertEqual(self.blocked(report, "empty-file"), [])
        self.assertEqual(self.blocked(report, "notice-missing"), [])
        self.assertEqual(self.blocked(report, "notice-content"), [])
        self.assertEqual(report["verdict"], "PASS", json.dumps(report["blocking"], indent=1))

    def test_dropping_the_shared_ai_assembly_is_a_real_failure(self) -> None:
        # rules.json names both AI/RetouchStudio.AI.Worker.exe and AI/RetouchStudio.AI.dll;
        # the second one is the shared assembly the worker apphost loads. Deleting it must be
        # the gate's problem, not a silent resolution failure at runtime.
        (self.directory / "AI" / "RetouchStudio.AI.dll").unlink()
        self.assertEqual(self.blocked(self.check(), "missing-required"),
                         ["AI/RetouchStudio.AI.dll"])

    def test_the_committed_prefixes_block_a_disclosure_in_the_licence_pair(self) -> None:
        # F-2 regression witness: for the whole life of the licence slice the
        # fixture rewrote firstPartyPrefixes, so no test observed the committed
        # "license.txt"/"notices.txt" entries and the escalation they cause was
        # silently revertible. A leaked build-machine path inside the attribution
        # index must be a block under the committed list, not a report.
        notices = self.directory / "NOTICES.txt"
        notices.write_text(notices.read_text(encoding="utf-8")
                           + "Build machine residue: D:\\a\\RetouchStudio\\RetouchStudio\n",
                           encoding="utf-8")
        report = self.check()
        self.assertEqual(self.blocked(report, "path-disclosure"), ["NOTICES.txt"])
        self.assertEqual(report["verdict"], "FAIL")
        # The escalation is caused by the committed pair specifically: with the
        # licence pair removed from the table the same bytes are only reported.
        data = json.loads(self.rules_path.read_text(encoding="utf-8"))
        data["disclosure"]["firstPartyPrefixes"] = [
            prefix for prefix in data["disclosure"]["firstPartyPrefixes"]
            if prefix not in ("license.txt", "notices.txt")]
        self.rules_path.write_text(json.dumps(data), encoding="utf-8")
        self.rules = payload.load_rules(self.rules_path)
        self.assertEqual(self.blocked(self.check(), "path-disclosure"), [])

    def test_the_committed_table_screens_the_extension_less_licence(self) -> None:
        # The committed half of issue #154. The row above proves the licence *pair* escalates;
        # this one proves the file the base filter could never reach does anything at all under
        # the committed table: `AI/LICENSE` has no suffix, so before the fix no committed prefix
        # could escalate it because its bytes were never opened. Now it is selected, attributed
        # to us through the exact `ai/license` entry, and blocks on both pattern families.
        licence = self.directory / "AI" / "LICENSE"
        licence.write_text(licence.read_text(encoding="utf-8")
                           + "Build residue: /Users/admin/w/RetouchStudio\n"
                             "token=abc123def456\n",
                           encoding="utf-8")
        report = self.check()
        self.assertEqual(self.blocked(report, "path-disclosure"), ["AI/LICENSE"])
        self.assertEqual(self.blocked(report, "credential-pattern"), ["AI/LICENSE"])
        self.assertEqual(report["verdict"], "FAIL")
        self.assertEqual(report["disclosure"]["policySkipped"], 0,
                         "every committed-table file is selected, so nothing may hide in the skip")
        self.assertEqual(report["disclosure"]["scanned"], report["disclosure"]["candidates"])

    def test_the_fixture_floor_hides_a_licence_the_committed_floor_blocks(self) -> None:
        # The blind spot, demonstrated rather than asserted in prose: a licence stub long
        # enough for the relaxed fixture table and short of the real 200-byte floor. Under
        # `fixture_rules` this file is invisible; under the committed list it stops the build.
        licence = self.directory / "AI" / "LICENSE"
        licence.write_bytes(b"MIT License\n\nPermission is hereby granted, free of charge.\n"
                            + b"x" * 60)
        size = licence.stat().st_size
        self.assertTrue(32 < size < 200, size)
        self.assertEqual(self.blocked(self.check(), "notice-too-small"), ["AI/LICENSE"])
        relaxed = dict(self.rules)
        relaxed["notices"] = [{"path": "AI/LICENSE", "minBytes": 32,
                               "mustContain": ["Permission is hereby granted"],
                               "seam": "fixture"}]
        self.rules = relaxed
        self.assertEqual(self.blocked(self.check(), "notice-too-small"), [])


def retarget_directory(data: bytes, index: int, rva: int, size: int) -> bytes:
    """Overwrite one data-directory entry in a synthetic image, header bytes otherwise intact.

    Directory 1 is the Import Table and directory 13 the Delay Import Table, which is all the
    closure rule reads. `pe_bytes` emits PE32+, so the directory table starts 112 bytes into the
    optional header.
    """
    pe_offset = struct.unpack_from("<I", data, 0x3C)[0]
    optional = pe_offset + 4 + 20
    magic = struct.unpack_from("<H", data, optional)[0]
    table = optional + (112 if magic == 0x20B else 96)
    out = bytearray(data)
    struct.pack_into("<II", out, table + 8 * index, rva, size)
    return bytes(out)


class ImportTableFailClosedTests(FixtureCase):
    """MF-5: an import table the reader cannot walk must refuse, not read as empty.

    `winpe.read_names` used to answer three different failures -- an import directory that maps
    into no section, a descriptor whose name RVA maps into no section, and a descriptor table
    that never terminates -- with the same empty list a genuinely import-free module produces.
    The payload closure rule then had nothing to check for that module, so the images most
    likely to be hiding a refused or unsatisfied import were the ones that passed it silently.
    `Pe.parse_problems` now distinguishes the two, and `unreadable-import-table` blocks.
    """

    def parse(self, data: bytes, name: str = "probe.dll"):
        return winpe.parse(data, name)

    def test_declared_directory_outside_every_section_is_a_problem(self) -> None:
        good = pe_bytes(imports=["kernel32.dll"])
        self.assertEqual(self.parse(good).parse_problems, [])
        broken = self.parse(retarget_directory(good, 1, 0x99990000, 40))
        self.assertEqual(broken.imports, [])
        self.assertEqual(len(broken.parse_problems), 1)
        self.assertIn("maps into no section", broken.parse_problems[0])
        self.assertIn("import directory", broken.parse_problems[0].lower())

    def test_descriptor_name_outside_every_section_is_counted_not_dropped(self) -> None:
        data = bytearray(pe_bytes(imports=["kernel32.dll", "ole32.dll"]))
        # First descriptor's Name field, at raw offset RAW_BASE + 12.
        struct.pack_into("<I", data, RAW_BASE + 12, 0x77770000)
        pe = self.parse(bytes(data))
        self.assertEqual(pe.imports, ["ole32.dll"])
        self.assertEqual(len(pe.parse_problems), 1)
        self.assertIn("1 import descriptor", pe.parse_problems[0])

    def test_table_running_past_the_file_end_is_a_problem(self) -> None:
        data = pe_bytes(imports=["kernel32.dll"])
        content_length = len(data) - RAW_BASE
        # Point the directory at the last eight bytes of the section: one descriptor fits, the
        # terminator does not, so the walk stops at the end of the file rather than cleanly.
        broken = self.parse(retarget_directory(data, 1, RVA_BASE + content_length - 8, 40))
        self.assertEqual(len(broken.parse_problems), 1)
        self.assertIn("ran past the end of the file", broken.parse_problems[0])

    def test_four_thousand_nine_six_descriptors_without_a_terminator_is_a_problem(self) -> None:
        names = [f"mod{index:04d}.dll" for index in range(5000)]
        pe = self.parse(pe_bytes(imports=names))
        self.assertEqual(len(pe.parse_problems), 1)
        self.assertIn("never reached its terminating zero pair", pe.parse_problems[0])
        self.assertEqual(len(pe.imports), 4096)

    def test_mapped_but_empty_import_name_is_reported_not_dropped(self) -> None:
        # NF-1: a descriptor whose name RVA resolves, but whose string is empty or has no NUL
        # inside the read window, names an unknown module -- not no module. Before the fix the
        # `if name:` guard fell through and the closure for that image read short but complete,
        # which is the same silent-success shape MF-5 exists to close.
        data = pe_bytes(imports=["kernel32.dll", "ole32.dll"])
        blanked = bytearray(data)
        blanked[blanked.index(b"kernel32.dll")] = 0x00
        pe = self.parse(bytes(blanked))
        self.assertEqual(pe.imports, ["ole32.dll"])
        self.assertEqual(len(pe.parse_problems), 1, pe.parse_problems)
        self.assertIn("1 import descriptor", pe.parse_problems[0])
        self.assertIn("empty or unterminated module string", pe.parse_problems[0])
        self.assertIn("first at descriptor 0", pe.parse_problems[0])

        # The unterminated half: the same image with the name's terminator removed, so the read
        # window holds no NUL at all. One import keeps the descriptor table intact and proves the
        # refusal comes from the name, not from the walk running off the end of the file.
        single = pe_bytes(imports=["kernel32.dll"])
        cut_at = single.index(b"kernel32.dll") + len("kernel32.dll")
        unterminated = self.parse(single[:cut_at])
        self.assertEqual(unterminated.imports, [])
        self.assertEqual([len(unterminated.parse_problems),
                          "empty or unterminated module string" in unterminated.parse_problems[0]],
                         [1, True], unterminated.parse_problems)

    def test_unreadable_import_table_blocks_the_payload(self) -> None:
        write_image(self.directory, "RetouchStudio.Mangled.dll")
        path = self.directory / "RetouchStudio.Mangled.dll"
        path.write_bytes(retarget_directory(path.read_bytes(), 1, 0x99990000, 40))
        report = self.check()
        self.assertEqual(self.blocked(report, "unreadable-import-table"),
                         ["RetouchStudio.Mangled.dll"])
        self.assertEqual(report["verdict"], "FAIL")

    def test_the_compliant_payload_produces_no_unreadable_table_blocks(self) -> None:
        # The row that bounds the blast radius: every module the fixture builds from real header
        # bytes, plus the seed and closure set the rule table knows, parses clean. A Windows leg
        # that trips this on a legitimate system module is a false positive worth triaging,
        # because it means the reader cannot resolve a directory a working loader can.
        report = self.check()
        self.assertEqual(self.blocked(report, "unreadable-import-table"), [])

    def test_manifest_only_runs_do_not_invent_unreadable_table_blocks(self) -> None:
        # A recorded census carries no file bytes, so nothing is parsed. The new rule must stay
        # silent there rather than reading "not read" as "unreadable"; the pre-existing
        # limitation is what covers that state, and this row keeps the two distinct.
        records = [{"path": record["path"], "bytes": record["bytes"],
                    "sha256": record["sha256"]}
                   for record in payload.inventory(self.directory)[0]]
        self.assertTrue(all("abs" not in record for record in records))
        report = payload.evaluate(records, self.rules)
        self.assertEqual(self.blocked(report, "unreadable-import-table"), [])
        self.assertTrue(any("PE headers" in limitation for limitation in report["limitations"]),
                        report["limitations"])


class NoticeFailClosedTests(FixtureCase):
    def test_missing_notice_blocks(self) -> None:
        (self.directory / "AI" / "LICENSE").unlink()
        report = self.check()
        self.assertEqual(self.blocked(report, "notice-missing"), ["AI/LICENSE"])
        self.assertEqual(report["verdict"], "FAIL")

    def test_empty_notice_blocks(self) -> None:
        (self.directory / "AI" / "LICENSE").write_text("", encoding="utf-8")
        report = self.check()
        self.assertEqual(self.blocked(report, "notice-empty"), ["AI/LICENSE"])

    def test_notice_below_the_byte_floor_blocks(self) -> None:
        (self.directory / "AI" / "LICENSE").write_text("Permission is hereby granted",
                                                      encoding="utf-8")
        written = (self.directory / "AI" / "LICENSE").stat().st_size
        self.assertLess(written, self.rules["notices"][0]["minBytes"])
        report = self.check()
        self.assertEqual(self.blocked(report, "notice-too-small"), ["AI/LICENSE"])

    def test_notice_without_licence_text_blocks(self) -> None:
        (self.directory / "AI" / "LICENSE").write_text("Nothing to see here. "
                                                       + "y" * 60, encoding="utf-8")
        self.assertEqual(self.blocked(self.check(), "notice-content"), ["AI/LICENSE"])

    def test_committed_table_names_the_two_ai_and_six_root_notices(self) -> None:
        committed = payload.load_rules(RULES_PATH)
        paths = [n["path"] for n in committed["notices"]]
        self.assertEqual(paths, ["AI/LICENSE", "AI/ThirdPartyNotices.txt",
                                 "LICENSE.txt", "NOTICES.txt",
                                 "dotnet-LICENSE.txt", "dotnet-ThirdPartyNotices.txt",
                                 "swift-LICENSE.txt", "foundation-LICENSE.txt"])
        by_path = {n["path"]: n for n in committed["notices"]}
        self.assertLessEqual(by_path["AI/LICENSE"]["minBytes"], 1094)
        self.assertLessEqual(by_path["AI/ThirdPartyNotices.txt"]["minBytes"], 341120)
        self.assertIn("Permission is hereby granted",
                      by_path["AI/LICENSE"]["mustContain"])
        self.assertLessEqual(by_path["LICENSE.txt"]["minBytes"], 1063)
        self.assertLessEqual(by_path["NOTICES.txt"]["minBytes"], 5184)
        self.assertLessEqual(by_path["dotnet-LICENSE.txt"]["minBytes"], 1116)
        self.assertIn("The MIT License", by_path["dotnet-LICENSE.txt"]["mustContain"])
        self.assertIn("Permission is hereby granted",
                      by_path["dotnet-LICENSE.txt"]["mustContain"])
        self.assertLessEqual(by_path["dotnet-ThirdPartyNotices.txt"]["minBytes"], 76623)
        self.assertIn("Microsoft",
                      by_path["dotnet-ThirdPartyNotices.txt"]["mustContain"])
        self.assertIn("Permission is hereby granted",
                      by_path["dotnet-ThirdPartyNotices.txt"]["mustContain"])
        self.assertLessEqual(by_path["swift-LICENSE.txt"]["minBytes"], 11751)
        self.assertIn("Apache License", by_path["swift-LICENSE.txt"]["mustContain"])
        self.assertIn("Runtime Library Exception",
                      by_path["swift-LICENSE.txt"]["mustContain"])
        self.assertLessEqual(by_path["foundation-LICENSE.txt"]["minBytes"], 11759)
        self.assertIn("Apache License",
                      by_path["foundation-LICENSE.txt"]["mustContain"])
        self.assertIn("Runtime Library Exception",
                      by_path["foundation-LICENSE.txt"]["mustContain"])


class RootLicencePairTests(unittest.TestCase):
    """The payload-root attribution set added by the Windows licence slice.

    Tools/build-windows.ps1 copies six committed repo files byte for byte into
    the payload root: LICENSE and Windows/THIRD_PARTY_NOTICES.txt as the
    LICENSE.txt/NOTICES.txt pair, plus the four vendored upstream texts under
    Windows/notices/ (the .NET runtime's MIT licence and third-party notices
    from dotnet/runtime v10.0.15, and the Swift toolchain's and Foundation
    library's Apache 2.0 licences with the Runtime Library Exception from the
    swift-6.4.2-RELEASE tags). These tests keep the committed floors equal to
    the real bytes, prove the attribution index cites only files that exist in
    this repository, and pin the licence tokens each vendored text must carry,
    so a shipped notice line can never drift into an unattributable claim.
    """

    repo_root = Path(HERE).parent

    def committed_notice(self, path: str) -> dict:
        committed = json.loads(RULES_PATH.read_text(encoding="utf-8"))
        return next(n for n in committed["notices"] if n["path"] == path)

    def test_licence_floor_matches_the_committed_repo_licence(self) -> None:
        entry = self.committed_notice("LICENSE.txt")
        source = self.repo_root / "LICENSE"
        self.assertEqual(entry["minBytes"], source.stat().st_size)
        text = source.read_text(encoding="utf-8")
        for token in entry["mustContain"]:
            self.assertIn(token, text)

    def test_notices_floor_matches_the_committed_attribution_index(self) -> None:
        entry = self.committed_notice("NOTICES.txt")
        source = self.repo_root / "Windows" / "THIRD_PARTY_NOTICES.txt"
        self.assertEqual(entry["minBytes"], source.stat().st_size)
        text = source.read_text(encoding="utf-8")
        for token in entry["mustContain"]:
            self.assertIn(token, text)

    def test_vendored_dotnet_licence_floor_matches_the_vendored_bytes(self) -> None:
        entry = self.committed_notice("dotnet-LICENSE.txt")
        source = self.repo_root / "Windows" / "notices" / "dotnet-LICENSE.txt"
        self.assertEqual(entry["minBytes"], source.stat().st_size)
        text = source.read_text(encoding="utf-8")
        for token in entry["mustContain"]:
            self.assertIn(token, text)

    def test_vendored_dotnet_third_party_notices_floor_matches_the_vendored_bytes(self) -> None:
        entry = self.committed_notice("dotnet-ThirdPartyNotices.txt")
        source = (self.repo_root / "Windows" / "notices"
                  / "dotnet-ThirdPartyNotices.txt")
        self.assertEqual(entry["minBytes"], source.stat().st_size)
        text = source.read_text(encoding="utf-8")
        for token in entry["mustContain"]:
            self.assertIn(token, text)

    def test_vendored_swift_licence_floor_matches_the_vendored_bytes(self) -> None:
        entry = self.committed_notice("swift-LICENSE.txt")
        source = self.repo_root / "Windows" / "notices" / "swift-LICENSE.txt"
        self.assertEqual(entry["minBytes"], source.stat().st_size)
        text = source.read_text(encoding="utf-8")
        for token in entry["mustContain"]:
            self.assertIn(token, text)

    def test_vendored_foundation_licence_floor_matches_the_vendored_bytes(self) -> None:
        entry = self.committed_notice("foundation-LICENSE.txt")
        source = self.repo_root / "Windows" / "notices" / "foundation-LICENSE.txt"
        self.assertEqual(entry["minBytes"], source.stat().st_size)
        text = source.read_text(encoding="utf-8")
        for token in entry["mustContain"]:
            self.assertIn(token, text)

    def test_every_recorded_in_line_names_a_committed_file(self) -> None:
        text = (self.repo_root / "Windows" / "THIRD_PARTY_NOTICES.txt").read_text(
            encoding="utf-8")
        cited = [line.split("Recorded in:", 1)[1].strip()
                 for line in text.splitlines()
                 if line.lstrip().startswith("Recorded in:")]
        self.assertGreaterEqual(len(cited), 8)
        for cited_path in cited:
            self.assertTrue((self.repo_root / cited_path).is_file(),
                            f"attribution index cites a missing file: {cited_path}")

    def test_committed_disclosure_prefixes_name_the_licence_pair(self) -> None:
        # The committed table, read directly rather than through any fixture
        # rewrite: the licence pair must stay first-party, so a disclosure
        # inside the shipped licence texts blocks the build instead of being
        # reported away.
        committed = json.loads(RULES_PATH.read_text(encoding="utf-8"))
        prefixes = committed["disclosure"]["firstPartyPrefixes"]
        self.assertIn("license.txt", prefixes)
        self.assertIn("notices.txt", prefixes)


class ReleaseDistGateTests(unittest.TestCase):
    """The release dist gate must witness itself (issue #156, remedy 4.2).

    `.github/workflows/ci.yml` turns the Windows App log into a gate by
    demanding a fixed list of verdict strings (the `foreach ($verdict in @(`
    array of the "Assert every Windows verdict was reported" step). That gate
    has teeth only for strings the array names, and only when a string cannot
    be printed by a run that skipped the check behind it. Before this repair
    `WINDOWS MSI CLEANUP: PASS` was the caller's own `Write-Host` one statement
    after the guard call, and `WINDOWS APP BUILD: PASS` was printed
    unconditionally after the final call, so deleting the guard, either call
    site, or the whole comparison body left every needle printed and the leg
    green -- while the guard it protects is the end state of the one directory
    `release.yml` uploads through the version-blind `*.msi` / `*.msi.sha256`
    globs.

    These cases pin the repaired shape: the cleanup verdict is printed only
    from inside the verified path, the final verdict is derived from a sentinel
    the guard raises on that same path, and the dist comparison itself is
    unchanged. The suite's own verdict line is already a needle, so a failure
    here turns the Windows App leg red without adding a needle and without
    editing the workflow.

    Scope limit, stated rather than left to the next reader: every case below
    is a structural witness over the script's text. No host in this round
    could execute PowerShell (`pwsh` fails with an exec-format error and no
    .NET SDK is installed), so the hosted Windows App job remains the only
    runtime witness of the throw paths and of what the dist tree really holds.
    """

    SCRIPT = Path(HERE) / "build-windows.ps1"
    WORKFLOW = Path(HERE).parent / ".github" / "workflows" / "ci.yml"
    PAYLOAD_ENGINE = Path(HERE) / "windows-payload.py"
    HOST_TEST_PROGRAM = (Path(HERE).parent / "Windows"
                         / "RetouchStudio.AI.Tests" / "Program.cs")

    GUARD = "Assert-ReleaseDistOnly"
    SENTINEL = "$script:ReleaseDistChecked"
    CLEANUP_VERDICT = "WINDOWS MSI CLEANUP: PASS"
    BUILD_VERDICT = "WINDOWS APP BUILD: PASS"

    # The eight strings the Windows App assert step demanded at the base of
    # this change. A ninth may be added by its owner; one of these going quiet
    # is the silent-gate change this list forbids.
    BASELINE_NEEDLES = (
        BUILD_VERDICT,
        "AI RUNTIME TESTS: PASS",
        "ONNX Runtime 1.32.0 matches the recorded size and SHA-256",
        "AI worker, protocol library and ORT CPU payload present",
        "upscale stays blocked without an approved artifact",
        "WINDOWS PAYLOAD RULE TESTS: PASS",
        "WINDOWS PAYLOAD PRUNE: PASS",
        "WINDOWS PAYLOAD CHECK: PASS",
    )
    # Verdicts the assert step never names, each exempt only because its line
    # is unreachable unless the check behind it ran. The exemption is not
    # taken on trust: test_self_witnessed_verdicts_are_coupled replays the
    # coupling here, so the entry cannot survive a hoist back to a caller.
    SELF_WITNESSED = {
        CLEANUP_VERDICT: "printed only from inside Assert-ReleaseDistOnly, "
                         "after the dist counts have passed",
    }
    # Needles no file spells as one literal because the verdict value is
    # interpolated. Each entry names the fragment the emitter does print.
    COMPOSED_NEEDLES = {"WINDOWS PAYLOAD CHECK: PASS": "WINDOWS PAYLOAD CHECK:"}

    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        cls.text = cls.SCRIPT.read_text(encoding="utf-8")
        cls.lines = cls.text.splitlines()
        cls.workflow_text = cls.WORKFLOW.read_text(encoding="utf-8")

    # -- text helpers ----------------------------------------------------
    def code_lines(self):
        """Numbered non-comment lines. A comment may quote a verdict to
        explain it, so prose is never counted as a print site."""
        return [(index, line) for index, line in enumerate(self.lines, 1)
                if not line.lstrip().startswith("#")]

    def hits(self, needle):
        return [index for index, line in self.code_lines() if needle in line]

    def one_hit(self, needle):
        found = self.hits(needle)
        self.assertEqual(
            len(found), 1,
            "%r is emitted %d time(s) by %s, expected exactly once at %s"
            % (needle, len(found), self.SCRIPT.name, found))
        return found[0]

    def exact_hit(self, statement):
        found = [index for index, line in self.code_lines()
                 if line.strip() == statement]
        self.assertEqual(
            len(found), 1,
            "no single statement of %s equals %r (hits: %s)"
            % (self.SCRIPT.name, statement, found))
        return found[0]

    def guard_span(self):
        """First and last line of Assert-ReleaseDistOnly's own definition."""
        starts = [index for index, line in enumerate(self.lines, 1)
                  if line.startswith("function " + self.GUARD)]
        self.assertEqual(len(starts), 1,
                         "the script must define %s exactly once" % self.GUARD)
        for index in range(starts[0] + 1, len(self.lines) + 1):
            if self.lines[index - 1] == "}":
                return starts[0], index
        self.fail("%s has no closing brace at column 0" % self.GUARD)

    def call_sites(self):
        return [(index, line.strip()) for index, line in self.code_lines()
                if self.GUARD + " $" in line]

    def needles(self):
        """The verdict array of the Windows App assert step, read from the
        workflow rather than restated here, so the two cannot drift silently."""
        lines = self.workflow_text.splitlines()
        starts = [index for index, line in enumerate(lines, 1)
                  if "foreach ($verdict in @(" in line]
        self.assertEqual(len(starts), 1,
                         "ci.yml must carry one Windows verdict array to audit")
        collected = []
        for index in range(starts[0] - 1, len(lines)):
            collected.append(lines[index])
            if ")) {" in lines[index]:
                break
        else:
            self.fail("the ci.yml verdict array never closes")
        blob = "\n".join(collected)
        parts = blob.split("'")
        self.assertEqual(len(parts) % 2, 1,
                         "unbalanced quoting in the ci.yml verdict array")
        found = [parts[i] for i in range(1, len(parts), 2)]
        self.assertEqual(len(found), len(set(found)),
                         "the ci.yml verdict array holds a duplicate")
        return found

    def emitted_verdicts(self):
        """Every `: PASS` string the script hands to the log. Extraction is by
        quoted literal, not by statement shape: the repaired cleanup print is
        an `if (...) { Write-Host ... }` one-liner, and a scanner that only
        recognised a bare `Write-Host` statement would be blind to exactly the
        line this issue is about."""
        found = []
        for _, line in self.code_lines():
            if "Write-Host" not in line:
                continue
            for chunk in line.split("'")[1::2]:
                if chunk.endswith(": PASS") and chunk not in found:
                    found.append(chunk)
        return found

    # -- the guard -------------------------------------------------------
    def test_the_guard_is_defined_and_reports_from_inside_itself(self):
        start, end = self.guard_span()
        signature = self.lines[start - 1]
        self.assertEqual(
            signature,
            "function %s([string]$ReleaseMsi, [switch]$ReportCleanup) {" % self.GUARD)
        verdict = self.one_hit("'" + self.CLEANUP_VERDICT + "'")
        self.assertTrue(start <= verdict <= end,
                        "the cleanup verdict is printed outside the guard it "
                        "reports on (guard %d-%d, print %d)" % (start, end, verdict))
        self.assertEqual(self.lines[verdict - 1].strip(),
                         "if ($ReportCleanup) { Write-Host '%s' }"
                         % self.CLEANUP_VERDICT)

    def test_the_verdict_order_inside_the_guard_is_check_then_report(self):
        start, end = self.guard_span()
        compare = self.exact_hit(
            "if ($msiCount -ne $want -or $sidecarCount -ne $want "
            "-or $extra.Count -gt 0) {")
        refuse = self.one_hit('throw "dist must hold $required')
        verdict = self.one_hit("'" + self.CLEANUP_VERDICT + "'")
        raised = self.one_hit(self.SENTINEL + " = $true")
        for index in (compare, refuse, verdict, raised):
            self.assertTrue(start < index < end,
                            "statement at %d is outside the guard body" % index)
        self.assertLess(compare, refuse,
                        "the counts are no longer compared before the refusal")
        self.assertLess(refuse, verdict,
                        "the cleanup verdict no longer follows the refusal it "
                        "did not take")
        self.assertLess(verdict, raised,
                        "the sentinel is raised before the verdict it certifies")

    def test_the_release_only_comparison_was_not_weakened(self):
        start, end = self.guard_span()
        for statement in (
            "$leaf = if ($ReleaseMsi) { Split-Path $ReleaseMsi -Leaf } else { '' }",
            "$want = if ($leaf) { 1 } else { 0 }",
            "if ($msiCount -ne $want -or $sidecarCount -ne $want "
            "-or $extra.Count -gt 0) {",
            "$required = if ($leaf) { \"exactly '$leaf' and '$leaf.sha256'\" } "
            "else { 'no MSI-family artifact at all' }",
            "$extraText = if ($extra.Count -gt 0) { \", extra: "
            "$($extra -join ', ')\" } else { '' }",
            "if ($leaf -and $file.Name -eq $leaf) { $msiCount++ } "
            "else { $extra += $file.Name }",
            "if ($leaf -and $file.Name -eq \"$leaf.sha256\") { $sidecarCount++ } "
            "else { $extra += $file.Name }",
        ):
            index = self.exact_hit(statement)
            self.assertTrue(start <= index <= end,
                            "%r left the guard body" % statement)
        self.assertEqual(len(self.hits("$extra += $file.Name }")), 2,
                         "a stray-MSI branch no longer routes to the extra list")
        refuse = self.one_hit('throw "dist must hold $required')
        self.assertIn("$sidecarCount sidecar(s)$extraText",
                      self.lines[refuse - 1])

    def test_the_empty_argument_still_counts_as_a_verified_end_state(self):
        # Without -RequireMsi the guard is called with an empty path, so $want
        # is 0 and the same body must still certify "no MSI-family artifact".
        # Keying the sentinel on $ReleaseMsi instead of on the guard returning
        # would withhold the build verdict from every non-packaging run.
        start, end = self.guard_span()
        want = self.exact_hit("$want = if ($leaf) { 1 } else { 0 }")
        raised = self.one_hit(self.SENTINEL + " = $true")
        self.assertTrue(start < want < raised <= end)
        self.assertNotIn("$ReleaseMsi", self.lines[raised - 1])
        self.assertEqual(self.lines[raised - 1].strip(),
                         self.SENTINEL + " = $true")
        self.assertEqual(self.lines[end - 2].strip(), self.SENTINEL + " = $true",
                         "the sentinel is no longer the last thing the guard "
                         "does before returning")

    # -- the callers -----------------------------------------------------
    def test_the_guard_is_called_twice_and_only_the_mid_site_reports(self):
        _, end = self.guard_span()
        sites = self.call_sites()
        self.assertEqual(len(sites), 2,
                         "the release dist gate must run from the mid-script "
                         "and the final site: %s" % sites)
        reporting = [s for s in sites if "-ReportCleanup" in s[1]]
        bare = [s for s in sites if "-ReportCleanup" not in s[1]]
        self.assertEqual(len(reporting), 1, "exactly one call may print cleanup")
        self.assertEqual(len(bare), 1)
        for index, _ in sites:
            self.assertGreater(index, end,
                               "a guard call sits inside the definition")
        self.assertEqual(reporting[0][1],
                         "%s $msi -ReportCleanup" % self.GUARD)
        self.assertEqual(bare[0][1], "%s $msi" % self.GUARD)
        self.assertEqual(self.lines[bare[0][0] - 1], "%s $msi" % self.GUARD,
                         "the final call is indented, so a path can skip it")
        self.assertGreater(bare[0][0], reporting[0][0],
                           "the unconditional final call must come last")

    def test_the_final_verdict_is_derived_from_the_sentinel(self):
        disarm = self.exact_hit(self.SENTINEL + " = $false")
        _, end = self.guard_span()
        self.assertGreater(disarm, end,
                           "the sentinel is disarmed inside the guard body")
        final_call = [s for s in self.call_sites()
                      if "-ReportCleanup" not in s[1]][0][0]
        refusal_guard = self.exact_hit("if (-not %s) {" % self.SENTINEL)
        refusal = self.exact_hit(
            "throw 'the release dist gate returned without verifying the end "
            "state, so the build verdict is withheld'")
        verdict = self.exact_hit("Write-Host '%s'" % self.BUILD_VERDICT)
        self.assertLess(disarm, final_call,
                        "the sentinel is armed after the call meant to clear it")
        self.assertLess(final_call, refusal_guard)
        self.assertLess(refusal_guard, refusal)
        self.assertLess(refusal, verdict)
        self.assertEqual(disarm, self.one_hit(self.SENTINEL + " = $false"),
                         "the sentinel is disarmed more than once")
        self.assertEqual(
            verdict,
            max(index for index, line in self.code_lines() if line.strip()),
            "the build verdict is no longer the script's last statement")

    def test_the_derivation_cannot_be_short_circuited(self):
        # The two shapes that would restore the silent gate: forcing the
        # sentinel true from a caller, or making the guard's own raise
        # unconditional. Both leave every needle printed.
        start, end = self.guard_span()
        raised = self.one_hit(self.SENTINEL + " = $true")
        self.assertTrue(start < raised < end,
                        "the sentinel is raised outside the verified path")
        self.assertEqual(len(self.hits(self.SENTINEL + " = $true")), 1)
        self.assertEqual(len(self.hits("if (-not %s)" % self.SENTINEL)), 1)
        self.assertNotIn(self.SENTINEL + " = $true",
                         "\n".join(self.lines[end:]),
                         "the sentinel is re-armed after the guard returns")
        self.assertNotIn("-and $true", self.text)
        self.assertNotIn("-or $true", self.text)

    def test_no_error_handling_can_swallow_the_gate_throw(self):
        # The whole derivation rests on a throw aborting the script: the
        # release dist gate has no catch, and a future try/catch around the
        # final block would print the verdict after a refusal.
        for token in ("try {", "catch", "trap "):
            self.assertEqual(self.hits(token), [],
                             "%r now exists in the script, so a gate throw "
                             "can be swallowed" % token)
        self.assertEqual(self.hits("$ErrorActionPreference = 'Stop'"), [41],
                         "the script no longer stops on the first error at :41")

    # -- registration (issue #156 section 5) -----------------------------
    def test_every_needle_the_workflow_demands_is_printed_by_code(self):
        corpus = {
            self.SCRIPT.name: self.text,
            self.PAYLOAD_ENGINE.name:
                self.PAYLOAD_ENGINE.read_text(encoding="utf-8"),
            self.HOST_TEST_PROGRAM.name:
                self.HOST_TEST_PROGRAM.read_text(encoding="utf-8"),
        }
        declared = self.needles()
        for needle in self.BASELINE_NEEDLES:
            self.assertIn(needle, declared,
                          "ci.yml no longer demands %r; the assert step was "
                          "softened" % needle)
            fragment = self.COMPOSED_NEEDLES.get(needle, needle)
            if any(fragment in body for body in corpus.values()):
                continue
            self.fail("no code in the Windows leg prints %r, so the workflow "
                      "asserts a string nothing can emit" % needle)

    def test_every_verdict_the_script_prints_is_asserted_or_self_witnessed(self):
        declared = set(self.needles())
        emitted = self.emitted_verdicts()
        self.assertIn(self.BUILD_VERDICT, emitted,
                      "the script stopped printing the build verdict")
        for verdict in emitted:
            if verdict in declared:
                continue
            self.assertIn(
                verdict, self.SELF_WITNESSED,
                "%r is printed by Tools/build-windows.ps1, is not a ci.yml "
                "needle and is not documented as self-witnessed: this is the "
                "unasserted-verdict gap of issue #156 reopening" % verdict)
        self.assertEqual(
            sorted(self.SELF_WITNESSED),
            [v for v in emitted if v not in declared],
            "the self-witnessed exemption list no longer matches the verdicts "
            "the script prints without a needle")

    def test_self_witnessed_verdicts_are_coupled(self):
        # An exemption is only honest while the coupling holds: re-check the
        # shape here rather than trusting the test above to a comment.
        for verdict in self.SELF_WITNESSED:
            index = self.one_hit("'" + verdict + "'")
            start, end = self.guard_span()
            self.assertTrue(start < index < end,
                            "%r is exempt from a needle but is printed outside "
                            "the guard that verifies it" % verdict)
            self.assertTrue(self.lines[index - 1].lstrip().startswith(
                "if ($ReportCleanup) {"),
                "%r is no longer conditional on the reporting call site"
                % verdict)
            self.assertLess(index, self.one_hit(self.SENTINEL + " = $true"))

    def test_no_verdict_is_printed_from_a_double_quoted_string(self):
        # emitted_verdicts() reads single-quoted literals only, which is what
        # this script uses for every verdict. A double-quoted one would be
        # invisible to the registration audit above.
        for index, line in self.code_lines():
            for chunk in line.split('"')[1::2]:
                self.assertNotIn(": PASS", chunk,
                                 "line %d prints a verdict the registration "
                                 "audit cannot see" % index)


class LayoutRuleTests(FixtureCase):
    def test_unknown_top_level_directory_blocks(self) -> None:
        (self.directory / "toolchain").mkdir()
        write_image(self.directory / "toolchain", "some-runtime.dll")
        self.assertEqual(self.blocked(self.check(), "unexpected-dir"),
                         ["toolchain/some-runtime.dll"])

    def test_non_resource_file_in_locale_directory_blocks(self) -> None:
        write_image(self.directory / "cs", "Some.Managed.dll")
        self.assertEqual(self.blocked(self.check(), "locale-content"),
                         ["cs/Some.Managed.dll"])

    def test_nested_locale_file_blocks(self) -> None:
        (self.directory / "cs" / "sub").mkdir()
        (self.directory / "cs" / "sub" / "x.resources.dll").write_bytes(b"x")
        self.assertEqual(self.blocked(self.check(), "locale-nesting"),
                         ["cs/sub/x.resources.dll"])

    def test_root_executable_outside_the_allow_list_blocks(self) -> None:
        write_image(self.directory, "swift-driver.exe")
        self.assertEqual(self.blocked(self.check(), "unexpected-executable"),
                         ["swift-driver.exe"])

    def test_ai_executable_outside_the_allow_list_blocks(self) -> None:
        write_image(self.directory / "AI", "swift.exe")
        self.assertEqual(self.blocked(self.check(), "unexpected-executable"),
                         ["AI/swift.exe"])

    def test_measured_executables_are_allowed(self) -> None:
        write_image(self.directory, "createdump.exe")
        write_image(self.directory / "AI", "createdump.exe")
        self.assertEqual(self.violations(self.check(), "unexpected-executable"), [])

    def test_missing_required_file_blocks(self) -> None:
        (self.directory / "studioscore_core.dll").unlink()
        self.assertEqual(self.blocked(self.check(), "missing-required"),
                         ["studioscore_core.dll"])

    def test_empty_required_file_blocks(self) -> None:
        (self.directory / "studioscore_core.dll").write_bytes(b"")
        self.assertEqual(self.blocked(self.check(), "empty-file"),
                         ["studioscore_core.dll"])


class ArchitectureTests(FixtureCase):
    def test_native_i386_module_blocks(self) -> None:
        write_image(self.directory, "onnxruntime_providers_shared.dll", machine=0x014C)
        report = self.check()
        self.assertEqual(self.blocked(report, "architecture"),
                         ["onnxruntime_providers_shared.dll"])
        self.assertIn("native-i386", self.violations(report, "architecture")[0]["detail"])

    def test_arm64_module_blocks_because_x64_is_the_documented_target(self) -> None:
        write_image(self.directory, "onnxruntime_providers_shared.dll", machine=0xAA64)
        report = self.check()
        self.assertIn("native-arm64", self.violations(report, "architecture")[0]["detail"])

    def test_managed_32bit_required_blocks(self) -> None:
        write_image(self.directory, "Some.ThreeBit.dll", machine=0x014C, managed=1 | 2)
        self.assertEqual(self.blocked(self.check(), "architecture"),
                         ["Some.ThreeBit.dll"])

    def test_managed_anycpu_ilonly_is_allowed(self) -> None:
        write_image(self.directory, "Some.Any.dll", machine=0x014C, managed=1)
        self.assertEqual(self.violations(self.check(), "architecture"), [])

    def test_garbage_clr_flags_block(self) -> None:
        write_image(self.directory, "Broken.dll", machine=0x014C, managed=0x00015D78)
        self.assertEqual(self.blocked(self.check(), "cli-flags"), ["Broken.dll"])

    def test_text_file_named_dll_blocks(self) -> None:
        (self.directory / "readme.dll").write_text("not a PE", encoding="utf-8")
        report = self.check()
        self.assertEqual(self.blocked(report, "not-pe"), ["readme.dll"])


class ImportClosureTests(FixtureCase):
    def test_import_of_a_missing_module_blocks(self) -> None:
        write_image(self.directory, "studioscore_core.dll",
                    imports=["swiftCore.dll", "libclang.dll"])
        report = self.check()
        self.assertEqual(self.blocked(report, "missing-import"), ["studioscore_core.dll"])
        self.assertIn("libclang.dll", self.violations(report, "missing-import")[0]["detail"])

    def test_system_and_payload_imports_are_satisfied(self) -> None:
        write_image(self.directory, "studioscore_core.dll",
                    imports=["kernel32.dll", "api-ms-win-core-synch-l1-2-0.dll",
                             "vcruntime140.dll", "ole32.dll", "secur32.dll",
                             "mscoree.dll", "rpcrt4.dll", "sspicli.dll",
                             "swiftCore.dll"])
        self.assertEqual(self.violations(self.check(), "missing-import"), [])

    def test_delay_imports_are_checked_too(self) -> None:
        write_image(self.directory, "studioscore_core.dll",
                    imports=["swiftCore.dll"], delay_imports=["mystery-helper.dll"])
        report = self.check()
        self.assertIn("mystery-helper.dll",
                      self.violations(report, "missing-import")[0]["detail"])


class VersionIdentityTests(FixtureCase):
    def test_stamp_from_a_different_series_blocks(self) -> None:
        """The 2026-11 audit found binaries stamped with the .NET series they were
        built beside instead of the packaged version; both fields are reported."""
        write_image(self.directory, "RetouchStudio.exe", imports=["hostpolicy.dll"],
                    version=(8, 50, 19001, 0), file_text="8.50.19001.0",
                    product_text="8.50.19001")
        report = self.check(version="1.0.0-ci")
        mismatched = self.violations(report, "version-mismatch")
        self.assertEqual([v["path"] for v in mismatched],
                         ["RetouchStudio.exe", "RetouchStudio.exe"])
        self.assertEqual([v["severity"] for v in mismatched], ["block", "block"])
        details = " | ".join(v["detail"] for v in mismatched)
        self.assertIn("FileVersion 8.50.19001.0", details)
        self.assertIn("8.50.19001", details)

    def test_product_string_mismatch_blocks(self) -> None:
        write_image(self.directory, "RetouchStudio.exe", imports=["hostpolicy.dll"],
                    version=(1, 0, 0, 0), file_text="1.0.0.0", product_text="2.0.0+abc")
        report = self.check(version="1.0.0-ci")
        mismatched = self.violations(report, "version-mismatch")
        self.assertEqual([v["path"] for v in mismatched], ["RetouchStudio.exe"])
        self.assertIn("ProductVersion", mismatched[0]["detail"])
        self.assertIn("2.0.0+abc", mismatched[0]["detail"])
        self.assertEqual(report["verdict"], "FAIL")

    def test_matching_build_passes(self) -> None:
        report = self.check(version="1.0.0-ci")
        self.assertEqual(self.violations(report, "version-mismatch"), [])

    def test_missing_versioned_module_blocks(self) -> None:
        (self.directory / "RetouchStudio.exe").unlink()
        report = self.check(version="1.0.0-ci")
        self.assertEqual(self.blocked(report, "version-module-missing"),
                         ["RetouchStudio.exe"])


class RuntimeVersionRuleTests(FixtureCase):
    """Issue #158 A2: the .NET version claim is a rule, not only prose.

    Windows/THIRD_PARTY_NOTICES.txt used to assert that every entry names "the
    version pinned in this repository". For .NET that was not true: the repo
    declares the install band 10.0.x in two workflow files and holds no
    global.json and no RuntimeFrameworkVersion, so the shipped patch is chosen by
    the runner image. R8 could not check the claim either, because its reference
    version is the packaged app version. This class holds the committed
    runtimeVersion block to account on both sides: the claim stays true of the
    repository as it stands, and the shipped FileVersions are compared with the
    band it declares.
    """

    def fixture_rules(self, **overrides) -> dict:
        super().fixture_rules(**overrides)
        committed = json.loads(RULES_PATH.read_text(encoding="utf-8"))
        data = json.loads(self.rules_path.read_text(encoding="utf-8"))
        data["runtimeVersion"] = committed["runtimeVersion"]
        self.rules_path.write_text(json.dumps(data), encoding="utf-8")
        return payload.load_rules(self.rules_path)

    def stamp(self, name: str, text: str, quadruple=None) -> Path:
        """Write one synthetic runtime DLL carrying `text` as its FileVersion."""
        parts = quadruple or tuple(int(p) for p in text.split(".")[:4])
        return write_image(self.directory, name, imports=["kernel32.dll"],
                           version=parts, file_text=text)

    # --- the committed block against the repository as it stands ---------------
    def test_committed_block_names_a_band_the_workflows_actually_declare(self) -> None:
        committed = json.loads(RULES_PATH.read_text(encoding="utf-8"))
        block = committed["runtimeVersion"]
        self.assertEqual(block["band"], "10.0")
        self.assertEqual(block["comparison"], "file-version-prefix")
        self.assertEqual(block["modules"],
                         ["hostpolicy.dll", "System.Private.CoreLib.dll"])
        self.assertTrue(block["declaredIn"], "the band must name where it is declared")
        repo_root = Path(HERE).parent
        for declared in block["declaredIn"]:
            path = repo_root / declared
            self.assertTrue(path.is_file(), f"{declared} is cited but absent")
            self.assertIn(block["declaredInstallConstraint"],
                          path.read_text(encoding="utf-8"),
                          f"{declared} no longer declares {block['declaredInstallConstraint']!r}")

    def test_committed_block_does_not_claim_a_patch_pin_that_does_not_exist(self) -> None:
        # The whole point of A1/A2 is that the repository must not assert more than
        # it enforces. If a pin is ever added, this row goes red and the claim - in
        # this table, in the attribution index and in this test - has to move
        # together; that coupling is the guard against the over-claim returning.
        repo_root = Path(HERE).parent
        committed = json.loads(RULES_PATH.read_text(encoding="utf-8"))
        block = committed["runtimeVersion"]
        self.assertFalse((repo_root / "global.json").exists(),
                         "a global.json now pins the SDK: the band claim is stale")
        self.assertNotIn("RuntimeFrameworkVersion",
                         (repo_root / "Windows" / "RetouchStudio.App"
                          / "RetouchStudio.App.csproj").read_text(encoding="utf-8"),
                         "the app now pins the runtime: the band claim is stale")
        index = (repo_root / "Windows" / "THIRD_PARTY_NOTICES.txt").read_text(
            encoding="utf-8")
        self.assertIn(block["claimedUpstreamTag"], index)
        self.assertIn("10.0.x", index)
        # Positive tokens alone would still pass if the reword only added a sentence
        # and kept the old assertions, so the removed claims are pinned negatively.
        self.assertNotIn("version pinned in this repository", index)
        self.assertNotIn("produced by the .NET 10 SDK", index)

    def test_no_table_string_calls_ai_license_the_dotnet_runtime_licence(self) -> None:
        # Two different MIT texts ship, and the rule table names both: AI/LICENSE is
        # the ONNX Runtime text copied from the pinned nupkg, and the .NET runtime's
        # own MIT text is dotnet-LICENSE.txt at the payload root. Conflating them is
        # not a wording nicety - the table is the only committed file that records
        # where each licence comes from, so a string that sends a reader to
        # AI/LICENSE for the .NET licence misattributes the file that actually
        # discharges the MIT retention duty. The scan walks every string in the
        # committed table, so the claim cannot survive by moving to another key.
        committed = json.loads(RULES_PATH.read_text(encoding="utf-8"))

        def strings(node):
            if isinstance(node, str):
                yield node
            elif isinstance(node, dict):
                for value in node.values():
                    yield from strings(value)
            elif isinstance(node, list):
                for value in node:
                    yield from strings(value)

        offenders = [text for text in strings(committed)
                     if "ai/license" in text.lower()
                     and ".net runtime licence" in text.lower()]
        self.assertEqual(offenders, [],
                         "AI/LICENSE is the ONNX Runtime MIT text; the .NET runtime "
                         "licence is dotnet-LICENSE.txt")
        seam = next(n for n in committed["notices"]
                    if n["path"] == "AI/LICENSE")["seam"]
        self.assertIn("ONNX Runtime", seam)
        dotnet = next(n for n in committed["notices"]
                      if n["path"] == "dotnet-LICENSE.txt")
        self.assertIn("v10.0.15", json.dumps(dotnet))

    # --- band enforcement ------------------------------------------------------
    def test_the_index_size_pin_has_a_second_witness(self) -> None:
        """The attribution index is size-frozen, and one line of that freeze lives in
        CommittedTableAgreementTests. A pin with a single witness is a pin someone can
        delete silently, so the equality is repeated here, in a class that has no other
        reason to be edited when the prose changes: the file is 5184 bytes, the table
        says 5184, and the ceiling the payload suite tolerates is 5184. If the index
        legitimately changes size, all three move together with this row.
        """
        repo_root = Path(HERE).parent
        size = (repo_root / "Windows" / "THIRD_PARTY_NOTICES.txt").stat().st_size
        committed = json.loads(RULES_PATH.read_text(encoding="utf-8"))
        entry = next(n for n in committed["notices"] if n["path"] == "NOTICES.txt")
        self.assertEqual(size, 5184)
        self.assertEqual(entry["minBytes"], size)
        self.assertLessEqual(size, 5184)

    def test_runtime_outside_the_declared_band_blocks(self) -> None:
        self.stamp("hostpolicy.dll", "9.0.11.0")
        self.stamp("System.Private.CoreLib.dll", "9.0.11.0")
        report = self.check()
        mismatched = self.violations(report, "runtime-version-mismatch")
        self.assertEqual([v["path"] for v in mismatched],
                         ["hostpolicy.dll", "System.Private.CoreLib.dll"])
        self.assertEqual({v["severity"] for v in mismatched}, {"block"})
        details = " | ".join(v["detail"] for v in mismatched)
        self.assertIn("FileVersion 9.0.11.0", details)
        self.assertIn("declared band 10.0", details)
        self.assertEqual(report["verdict"], "FAIL")

    def test_runtime_inside_the_band_does_not_block(self) -> None:
        self.stamp("hostpolicy.dll", "10.0.15.2507")
        self.stamp("System.Private.CoreLib.dll", "10.0.15.2507")
        report = self.check()
        self.assertEqual(self.violations(report, "runtime-version-mismatch"), [])
        observed = self.violations(report, "runtime-version-observed")
        self.assertEqual([v["severity"] for v in observed], ["report", "report"])
        self.assertEqual(report["verdict"], "PASS")

    def test_the_observed_stamp_is_printed_even_when_it_agrees_with_the_tag(self) -> None:
        # The hosted log has to record what actually shipped; a rule that only
        # speaks on failure leaves the version unmeasured, which is the gap this
        # issue was opened about.
        self.stamp("hostpolicy.dll", "10.0.15.2507")
        report = self.check()
        rows = {v["path"]: v["detail"] for v in self.violations(report, "runtime-version-observed")}
        self.assertIn("FileVersion 10.0.15.2507", rows["hostpolicy.dll"])
        self.assertIn("v10.0.15", rows["hostpolicy.dll"])
        self.assertNotIn("not the tag", rows["hostpolicy.dll"])

    def test_patch_drift_from_the_licence_tag_is_reported_not_blocked(self) -> None:
        # A newer patch inside the band is not a packaging defect: 10.0.15 is the
        # tag the vendored licence text was fetched from, not a pin on the runtime.
        self.stamp("hostpolicy.dll", "10.0.16.0")
        report = self.check()
        self.assertEqual(self.violations(report, "runtime-version-mismatch"), [])
        rows = {v["path"]: v["detail"] for v in self.violations(report, "runtime-version-observed")}
        self.assertIn("not the tag the vendored licence text was taken from",
                      rows["hostpolicy.dll"])
        self.assertEqual(report["verdict"], "PASS")

    def test_the_rule_runs_without_a_packaged_version(self) -> None:
        # R8 only fires when --version is supplied; the runtime band must not
        # inherit that condition, or a check run without the app version silently
        # drops the only .NET version assertion in the package.
        self.stamp("hostpolicy.dll", "11.0.0.0")
        self.stamp("System.Private.CoreLib.dll", "11.0.0.0")
        report = self.check()
        self.assertEqual(sorted(v["path"] for v in
                                self.violations(report, "runtime-version-mismatch")),
                         ["System.Private.CoreLib.dll", "hostpolicy.dll"])
        self.assertEqual(self.violations(report, "version-mismatch"), [])

    # --- degradation, stated rather than hidden --------------------------------
    def test_absent_module_is_reported_and_does_not_read_as_agreement(self) -> None:
        self.stamp("hostpolicy.dll", "10.0.15.2507")
        report = self.check()
        absent = self.violations(report, "runtime-version-absent")
        self.assertEqual([v["path"] for v in absent], ["System.Private.CoreLib.dll"])
        self.assertEqual([v["severity"] for v in absent], ["report"])
        self.assertEqual(report["verdict"], "PASS")
        self.assertIn("declared band 10.0", absent[0]["detail"])

    def test_unreadable_resource_adds_a_limitation_instead_of_a_block(self) -> None:
        # build_payload writes hostpolicy.dll with no version resource at all.
        report = self.check()
        self.assertEqual(self.violations(report, "runtime-version-mismatch"), [])
        self.assertEqual([v["path"] for v in self.violations(report, "runtime-version-unreadable")],
                         ["hostpolicy.dll"])
        self.assertTrue(any("runtime band 10.0 was not observed" in line
                            for line in report["limitations"]), report["limitations"])
        self.assertEqual(report["verdict"], "PASS")

    def test_manifest_only_rows_cannot_observe_the_band(self) -> None:
        records = [{"path": r["path"], "bytes": r["bytes"], "sha256": r["sha256"]}
                   for r in payload.inventory(self.directory)[0]]
        self.assertTrue(all("abs" not in r for r in records))
        report = payload.evaluate(records, self.rules, problems=[])
        self.assertEqual(self.blocked(report, "runtime-version-mismatch"), [])
        self.assertTrue(any("runtime band 10.0 was not observed" in line
                            for line in report["limitations"]), report["limitations"])

    # --- table integrity -------------------------------------------------------
    def test_a_table_without_the_runtime_block_refuses_to_load(self) -> None:
        data = json.loads(self.rules_path.read_text(encoding="utf-8"))
        del data["runtimeVersion"]
        self.rules_path.write_text(json.dumps(data), encoding="utf-8")
        with self.assertRaises(payload.RuleError):
            payload.load_rules(self.rules_path)

    def test_an_empty_band_refuses_to_load(self) -> None:
        data = json.loads(self.rules_path.read_text(encoding="utf-8"))
        data["runtimeVersion"] = dict(data["runtimeVersion"], band="  ")
        self.rules_path.write_text(json.dumps(data), encoding="utf-8")
        with self.assertRaises(payload.RuleError):
            payload.load_rules(self.rules_path)

    def test_an_unsupported_runtime_comparison_refuses_to_load(self) -> None:
        data = json.loads(self.rules_path.read_text(encoding="utf-8"))
        data["runtimeVersion"] = dict(data["runtimeVersion"],
                                      comparison="file-version-exact")
        self.rules_path.write_text(json.dumps(data), encoding="utf-8")
        with self.assertRaises(payload.RuleError):
            payload.load_rules(self.rules_path)


class DuplicateTests(FixtureCase):
    def test_identical_ai_copy_is_reported_not_blocked(self) -> None:
        shutil.copy2(self.directory / "onnxruntime.dll", self.directory / "AI" / "onnxruntime.dll")
        shutil.copy2(self.directory / "coreclr.dll", self.directory / "AI" / "coreclr.dll")
        report = self.check()
        self.assertEqual(report["duplicates"]["policy"], "report")
        self.assertEqual(report["duplicates"]["aiFiles"], 2)
        self.assertEqual(report["verdict"], "PASS")
        self.assertEqual([v["severity"] for v in self.violations(report, "duplicate-payload")],
                         ["report", "report"])

    def test_worker_dedupe_flag_blocks_the_same_files(self) -> None:
        shutil.copy2(self.directory / "onnxruntime.dll", self.directory / "AI" / "onnxruntime.dll")
        report = self.check(allow_worker_dedupe=True)
        self.assertEqual(self.blocked(report, "duplicate-payload"), ["AI/onnxruntime.dll"])
        self.assertEqual(report["verdict"], "FAIL")

    def test_identical_root_file_without_the_flag_is_reported(self) -> None:
        """Until a Windows run proves the worker starts without its own copy, an
        identical pair is a size finding, not a build failure."""
        shutil.copy2(self.directory / "coreclr.dll", self.directory / "AI" / "coreclr.dll")
        report = self.check()
        pairs = self.violations(report, "duplicate-payload")
        self.assertEqual([v["severity"] for v in pairs], ["report"])
        self.assertEqual(report["duplicates"]["aiFiles"], 1)
        self.assertEqual(report["verdict"], "PASS")

    def test_divergent_pair_is_not_reported_as_a_duplicate(self) -> None:
        write_image(self.directory, "WindowsBase.dll", version=(0, 0, 0, 1))
        write_image(self.directory / "AI", "WindowsBase.dll", version=(0, 0, 0, 2))
        report = self.check()
        self.assertEqual(report["duplicates"]["groups"], 0)
        self.assertEqual(self.violations(report, "duplicate-payload"), [])

    def test_committed_policy_is_report_until_windows_proves_dedupe(self) -> None:
        committed = payload.load_rules(RULES_PATH)
        self.assertEqual(committed["duplicates"]["policy"], "report")
        self.assertEqual(committed["duplicates"]["pruneFlag"], "--allow-worker-dedupe")
        measured = committed["duplicates"]["measured"]
        self.assertEqual(measured["byteIdenticalPairs"], 195)
        self.assertEqual(measured["byteIdenticalAiSide"], 123725544)


class DisclosureTests(FixtureCase):
    def test_build_path_in_first_party_file_blocks(self) -> None:
        (self.directory / "RetouchStudio.runtimeconfig.json").write_text(
            '{"runtimeOptions":{"additionalProbingPaths":["C:\\\\Users\\\\runneradmin"]}}',
            encoding="utf-8")
        self.assertEqual(self.blocked(self.check(), "path-disclosure"),
                         ["RetouchStudio.runtimeconfig.json"])

    def test_build_path_in_ai_file_blocks(self) -> None:
        (self.directory / "AI" / "RetouchStudio.AI.Worker.runtimeconfig.json").write_text(
            '{"runner":"/home/runner/work/x"}', encoding="utf-8")
        self.assertEqual(self.blocked(self.check(), "path-disclosure"),
                         ["AI/RetouchStudio.AI.Worker.runtimeconfig.json"])

    def test_third_party_hit_is_report_only(self) -> None:
        write_image(self.directory, "onnxruntime.dll", imports=["ole32.dll"],
                    extra=b"N:\\_work\\_temp\\x" * 4)
        report = self.check()
        self.assertEqual([v["severity"] for v in self.violations(report, "path-disclosure")],
                         ["report"])
        self.assertEqual(report["verdict"], "PASS")

    def test_credential_pattern_in_first_party_file_blocks(self) -> None:
        (self.directory / "studioscore_core.dll").write_bytes(
            pe_bytes(imports=["swiftCore.dll"]) + b"-----BEGIN PRIVATE KEY-----")
        self.assertEqual(self.blocked(self.check(), "credential-pattern"),
                         ["studioscore_core.dll"])

    def test_non_scanned_extension_is_ignored(self) -> None:
        (self.directory / "RetouchStudio.notes").write_text(
            "token=abcdefghijklmnopqrstuvwxyz", encoding="utf-8")
        self.assertEqual(self.violations(self.check(), "credential-pattern"), [])

    # --- issue #154: the empty suffix is "type unknown", not "not of interest" --------- #

    def rules_with(self, **disclosure_overrides) -> dict:
        """The fixture table with disclosure fields changed, reloaded from disk."""
        data = json.loads(self.rules_path.read_text(encoding="utf-8"))
        data["disclosure"].update(disclosure_overrides)
        self.rules_path.write_text(json.dumps(data), encoding="utf-8")
        return payload.load_rules(self.rules_path)

    def check_with(self, rules: dict) -> dict:
        records, problems = payload.inventory(self.directory)
        return payload.evaluate(records, rules, problems=problems)

    def disclosure_rules(self, report: dict) -> dict:
        return report["disclosure"]

    def test_extension_less_mandated_licence_is_content_screened(self) -> None:
        # The reported defect: `AI/LICENSE` has no suffix, so the extension filter declined
        # it while `scanned += 1` had already happened. A build path copied into the shipped
        # licence must stop the build, not be counted and skipped. One pattern only, so the
        # assertion below names the file rather than the number of patterns it happens to hit.
        (self.directory / "AI" / "LICENSE").write_text(
            "MIT License\n\nPermission is hereby granted, free of charge.\n"
            "residue: /Users/admin/actions/RetouchStudio/Tools\n",
            encoding="utf-8")
        report = self.check()
        self.assertEqual(self.blocked(report, "path-disclosure"), ["AI/LICENSE"])
        self.assertEqual(report["verdict"], "FAIL")
        self.assertIn("AI/LICENSE", [v["path"] for v in report["violations"]])

    def test_extension_less_credential_in_a_mandated_licence_blocks(self) -> None:
        (self.directory / "AI" / "LICENSE").write_text(
            "MIT License\n\nPermission is hereby granted, free of charge.\n"
            "token=abc123def456\n", encoding="utf-8")
        report = self.check()
        self.assertEqual(self.blocked(report, "credential-pattern"), ["AI/LICENSE"])
        self.assertEqual(report["verdict"], "FAIL")

    def test_planted_disclosure_in_the_licence_fails_the_command(self) -> None:
        # The gate is the CLI exit code that build-windows.ps1 tests, so the fix has to be
        # observable there and not only inside the report dict.
        (self.directory / "AI" / "LICENSE").write_text(
            "MIT License\n\nPermission is hereby granted, free of charge.\n"
            "runner path /Users/admin/actions/RetouchStudio\n", encoding="utf-8")
        code, out = self.cli(["check", "--rules", str(self.rules_path),
                              "--payload", str(self.directory)])
        self.assertEqual(code, 1, out)
        self.assertIn("WINDOWS PAYLOAD CHECK: FAIL", out)

    def test_mandated_path_is_screened_even_with_the_extensionless_flag_off(self) -> None:
        # The three admissions are independent. Turning the default off must not be able to
        # un-mandate a path this very table requires and lists as a notice.
        (self.directory / "AI" / "LICENSE").write_text(
            "MIT License\n\nPermission is hereby granted, free of charge.\n"
            "residue: /Users/admin/x\n", encoding="utf-8")
        report = self.check_with(self.rules_with(scanExtensionless=False))
        self.assertEqual(self.blocked(report, "path-disclosure"), ["AI/LICENSE"])
        self.assertEqual(report["verdict"], "FAIL")

    def test_extension_less_third_party_file_is_still_report_only(self) -> None:
        # Widening must not over-block: a vendored extension-less text is now opened (it was
        # skipped outright before) but stays advisory because it is not first-party, so the
        # PASS verdict of a clean payload cannot be turned red by upstream prose.
        (self.directory / "AUTHORS").write_text(
            "contributions from /Users/upstream/dev\n", encoding="utf-8")
        report = self.check()
        self.assertEqual([v["severity"] for v in self.violations(report, "path-disclosure")],
                         ["report"])
        self.assertEqual(self.blocked(report, "path-disclosure"), [])
        self.assertEqual(report["verdict"], "PASS")

    def test_policy_off_leaves_a_non_mandated_extension_less_leaf_unscreened(self) -> None:
        (self.directory / "AUTHORS").write_text("packed from /Users/someone/src\n",
                                                encoding="utf-8")
        off = self.rules_with(scanExtensionless=False)
        report = self.check_with(off)
        self.assertEqual(self.violations(report, "path-disclosure"), [])
        self.assertEqual(self.disclosure_rules(report)["extensionlessMode"], "ignored")
        self.assertEqual(self.disclosure_rules(report)["policySkipped"], 1)

    def test_scanned_counts_only_files_whose_content_was_matched(self) -> None:
        # The accounting pin. On the base code `scanned` counted every readable file before the
        # extension filter ran, so it could not be used to tell "screened" from "looked at the
        # name". The three buckets are now a partition of the candidate set, and a file with a
        # known, unlisted suffix lands in policySkipped rather than scanned.
        (self.directory / "RetouchStudio.notes").write_text(
            "token=abcdefghijklmnopqrstuvwxyz", encoding="utf-8")
        report = self.check()
        records, _ = payload.inventory(self.directory)
        counts = self.disclosure_rules(report)
        self.assertEqual(counts["candidates"], len(records))
        self.assertEqual(counts["scanned"] + counts["policySkipped"] + counts["unreadable"],
                         counts["candidates"])
        self.assertEqual(counts["unreadable"], 0)
        self.assertEqual(counts["policySkipped"], 1,
                         "the .notes leaf is policy-ignored, so it may not be counted as scanned")
        self.assertGreaterEqual(counts["scanned"], 1)

    def test_extension_less_licence_is_inside_the_scanned_set(self) -> None:
        # Same counter, asserted from the other side: the file the defect let through must be
        # in the screened set even when it is the only reason a name would not be picked.
        report = self.check()
        counts = self.disclosure_rules(report)
        self.assertEqual(counts["scanned"], counts["candidates"])
        self.assertEqual(counts["policySkipped"], 0)

    def test_nothing_selected_says_so_instead_of_blaming_the_bytes(self) -> None:
        # The old limitation fired whenever `scanned` was 0, which a policy skip also produced,
        # so a payload in which nothing was screened printed an excuse about file bytes. Here
        # every byte is readable and nothing is selected: the report must say that plainly.
        data = json.loads(self.rules_path.read_text(encoding="utf-8"))
        data["required"] = []
        data["notices"] = []
        data["disclosure"]["blockExtensions"] = [".mftest"]
        self.rules_path.write_text(json.dumps(data), encoding="utf-8")
        self.rules = payload.load_rules(self.rules_path)
        for path in sorted((p for p in self.directory.rglob("*") if p.is_file()),
                           key=lambda p: -len(str(p))):
            path.unlink()
        (self.directory / "RetouchStudio.notes").write_text("token=ghp_x\n", encoding="utf-8")
        (self.directory / "README.local").write_text("built on /Users/someone/x\n",
                                                     encoding="utf-8")
        report = self.check()
        self.assertTrue(any("no payload file was selected" in line
                            for line in report["limitations"]), report["limitations"])
        self.assertFalse(any("needs file bytes" in line
                             for line in report["limitations"]), report["limitations"])
        counts = self.disclosure_rules(report)
        self.assertEqual(counts["scanned"], 0)
        self.assertEqual(counts["unreadable"], 0)
        self.assertEqual(counts["policySkipped"], 2)
        self.assertEqual(self.violations(report, "credential-pattern"), [])

    def test_unreadable_records_keep_the_bytes_limitation_distinct(self) -> None:
        # The other half of the split: with no bytes at all, the original sentence stays and the
        # new one does not, so a reader can tell a read failure from a selection decision.
        records, problems = payload.inventory(self.directory)
        blinded = [dict(record, abs=None) for record in records]
        report = payload.evaluate(blinded, self.rules, problems=problems)
        self.assertTrue(any("needs file bytes" in line for line in report["limitations"]),
                        report["limitations"])
        self.assertFalse(any("no payload file was selected" in line
                             for line in report["limitations"]), report["limitations"])
        counts = self.disclosure_rules(report)
        self.assertEqual(counts["scanned"], 0)
        self.assertEqual(counts["unreadable"], counts["candidates"])

    def test_uppercase_block_extension_still_screens_a_lowercase_leaf(self) -> None:
        # Same property, observed through behaviour rather than a derived set: a table that
        # writes ".NOTES" must screen `RetouchStudio.notes`, not quietly screen nothing. The
        # three mandated leaves stay scanned, so the skip count names exactly the files whose
        # known suffix is outside the (narrowed) policy set.
        (self.directory / "RetouchStudio.notes").write_text("token=abc123\n", encoding="utf-8")
        report = self.check_with(self.rules_with(blockExtensions=[".NOTES"]))
        self.assertEqual(self.blocked(report, "credential-pattern"), ["RetouchStudio.notes"])
        counts = self.disclosure_rules(report)
        self.assertEqual(counts["scanned"], 4)
        self.assertEqual(counts["policySkipped"], counts["candidates"] - 4)

    def test_suffix_distinguishes_no_extension_from_an_unlisted_one(self) -> None:
        # `_suffix` is what the filter compares, and its "" is the whole defect: pin the two
        # shapes so a future "just lowercase the extension" change cannot merge them again.
        self.assertEqual(payload._suffix("AI/LICENSE"), "")
        self.assertEqual(payload._suffix("RetouchStudio.notes"), ".notes")
        self.assertEqual(payload._suffix("AI/ThirdPartyNotices.txt"), ".txt")

    def test_unknown_suffix_limitation_is_not_reused_for_screened_payloads(self) -> None:
        # A compliant fixture payload screens everything, so neither limitation may appear.
        # Without this, "always append a limitation" would pass the two tests above.
        report = self.check()
        self.assertEqual(report["limitations"], [], report["limitations"])
        self.assertEqual(report["verdict"], "PASS")


class AppHostCodeViewStripTests(FixtureCase):
    """R18-I-FIX3: clearing the apphost's own CodeView record, without touching the detector.

    The two shipping apphosts carry `D:\\a\\_work\\1\\s\\src\\runtime\\...` in an
    IMAGE_DEBUG_TYPE_CODEVIEW record written by Microsoft's `apphost.exe` template, so no MSBuild
    property reaches those bytes and the payload gate's first-party filename prefix still attributes
    them to us. `Tools/strip-apphost-codeview.py` removes the disclosure by clearing the record's
    path and the debug-directory entry that points at it. These cases pin the two things that make
    that remedy safe rather than a way of hiding a finding: the strip is confined to the bytes it can
    prove are a disclosing CodeView record, and a disclosure anywhere else still blocks and still
    refuses the strip.
    """

    @classmethod
    def setUpClass(cls) -> None:
        cls.strip = _load("strip_apphost_codeview_under_test", "strip-apphost-codeview")

    DISCLOSURE = (r"D:\a\_work\1\s\src\runtime\artifacts\obj\win-x64.Release"
                  r"\corehost\apphost\standalone\apphost.pdb")
    INCONSPICUOUS = r"\\buildshare\pdbs\apphost.pdb"
    NEEDLES = ("D:\\a\\", "D:/a/")

    def strip_file(self, path: Path, needles=None) -> dict:
        return self.strip.strip_image_file(str(path), needles or list(self.NEEDLES))

    def refusal(self, path: Path) -> str:
        """Assert the refusal, and assert that refusing cost nothing.

        Fail-closed means two things at once: the tool says no, and the payload it said no about is
        still the bytes that came from the publish. A refusal which wrote a partial clear would leave
        an apphost with a zeroed path behind a live debug entry and no disclosure to show for it --
        corrupt, and quieter than the failure it replaced. Every refusal case in this class goes
        through here, so none of them can pass by raising while damaging the file.
        """
        before = path.read_bytes()
        with self.assertRaises(self.strip.StripError) as caught:
            self.strip.strip_image_file(str(path), list(self.NEEDLES))
        self.assertEqual(path.read_bytes(), before,
                         "the strip refused, so it must not have written anything")
        return str(caught.exception)

    def disclosing_image(self, **overrides) -> bytes:
        kwargs = {"imports": ["hostpolicy.dll"], "version": (1, 0, 0, 0),
                  "file_text": "1.0.0.0", "product_text": "1.0.0+deadbeef",
                  "debug": [(2, codeview_record(self.DISCLOSURE)), (13, b"\x00" * 20)]}
        kwargs.update(overrides)
        return pe_bytes(**kwargs)

    def test_disclosing_codeview_record_is_cleared(self) -> None:
        path = self.directory / "RetouchStudio.exe"
        path.write_bytes(self.disclosing_image())
        self.assertEqual(path.read_bytes().count(b"D:\\a\\"), 1)
        self.strip_file(path)
        after = path.read_bytes()
        self.assertEqual(after.count(b"D:\\a\\"), 0)
        self.assertEqual(after.count(b"D:/a/"), 0)
        self.assertEqual([v for v in self.check()["violations"]
                          if v["rule"] == "path-disclosure"
                          and v["severity"] == "block"], [])

    def test_only_the_record_path_and_its_own_entry_fields_change(self) -> None:
        path = self.directory / "RetouchStudio.exe"
        before = self.disclosing_image()
        path.write_bytes(before)
        report = self.strip_file(path)
        after = path.read_bytes()
        self.assertEqual(len(after), len(before))
        self.assertEqual(report["size_before"], report["size_after"])
        mask = bytearray(len(after))
        for start, end, _label in report["ranges"]:
            for index in range(start, end):
                mask[index] = 1
        self.assertEqual(bytes(b for i, b in enumerate(before) if not mask[i]),
                         bytes(b for i, b in enumerate(after) if not mask[i]))
        self.assertTrue(all(after[i] == 0
                            for start, end, _label in report["ranges"]
                            for i in range(start, end)))
        # The record keeps its identity: signature, GUID and age are untouched, so a crash
        # report can still name the build, while the path itself is gone.
        entry = report["entries_before"][0]
        record = entry["record_offset"]
        self.assertEqual(after[record:record + 4], b"RSDS")
        self.assertEqual(after[record + 4:record + 20], b"\x11" * 16)
        self.assertEqual(after[record + 24:record + entry["size_of_data"]],
                         b"\x00" * (entry["size_of_data"] - 24))
        # The entry must stop pointing at the bytes that were cleared. A zeroed path behind a live
        # SizeOfData/AddressOfRawData/PointerToRawData would leave a symbol reader walking a record
        # whose declared length no longer matches anything, which is the opposite of the design
        # claim: the record is cleared, not deleted, and it declares itself cleared.
        cleared = report["entries_after"][0]
        self.assertEqual(cleared["type"], 2)
        self.assertEqual(cleared["size_of_data"], 0)
        self.assertEqual(cleared["address_of_raw_data"], 0)
        self.assertEqual(cleared["pointer_to_raw_data"], 0)
        self.assertEqual(after[entry["entry_offset"]:entry["entry_offset"] + 16],
                         before[entry["entry_offset"]:entry["entry_offset"] + 16])
        # The sibling record (type 13 here) is not ours to clear and keeps its offset.
        later = report["entries_before"][1]
        self.assertEqual(after[later["record_offset"]:
                               later["record_offset"] + later["size_of_data"]],
                         before[later["record_offset"]:
                                later["record_offset"] + later["size_of_data"]])

    def test_the_report_digests_match_the_files(self) -> None:
        """Requirement: a human must be able to audit the exact byte delta from the log alone."""
        path = self.directory / "RetouchStudio.exe"
        before = self.disclosing_image()
        path.write_bytes(before)
        report = self.strip_file(path)
        after = path.read_bytes()
        self.assertEqual(report["sha256_before"], hashlib.sha256(before).hexdigest())
        self.assertEqual(report["sha256_after"], hashlib.sha256(after).hexdigest())
        self.assertNotEqual(report["sha256_before"], report["sha256_after"])
        self.assertEqual(report["size_before"], len(before))
        self.assertEqual(report["size_after"], len(after))
        self.assertEqual(len(report["entries_after"]), len(report["entries_before"]))

    def test_the_command_line_reports_both_states_and_verdicts(self) -> None:
        """The build leg consumes main()'s exit code and its verdict line, so both are tested.

        Nothing else in this suite reaches main(), and Tools/build-windows.ps1 refuses the leg on
        exactly two properties of its output: a zero exit and one `APPHOST CODEVIEW STRIP: PASS`
        line. A stub that returns 0 without printing, or prints without reporting the before/after
        size, digest and debug entries, must fail here rather than on a Windows runner.
        """
        path = self.directory / "RetouchStudio.exe"
        before = self.disclosing_image()
        path.write_bytes(before)
        buffer = io.StringIO()
        with redirect_stdout(buffer):
            code = self.strip.main(["--target", str(path), "--needle", "D:\\a\\"])
        output = buffer.getvalue()
        after = path.read_bytes()
        self.assertEqual(code, 0, output)
        self.assertIn("APPHOST CODEVIEW STRIP: PASS", output)
        self.assertIn("size %d -> %d bytes" % (len(before), len(after)), output)
        self.assertIn(hashlib.sha256(before).hexdigest(), output)
        self.assertIn(hashlib.sha256(after).hexdigest(), output)
        self.assertIn("debug entries before:", output)
        self.assertIn("debug entries after:", output)
        # A second invocation over the same command line still reports, and still passes.
        buffer = io.StringIO()
        with redirect_stdout(buffer):
            code = self.strip.main(["--target", str(path), "--needle", "D:\\a\\"])
        self.assertEqual(code, 0, buffer.getvalue())
        self.assertIn("written: no", buffer.getvalue())

    def test_the_command_line_refuses_a_missing_target(self) -> None:
        buffer = io.StringIO()
        with redirect_stdout(buffer):
            code = self.strip.main(["--target", str(self.directory / "absent.exe")])
        self.assertEqual(code, 1)
        self.assertIn("APPHOST CODEVIEW STRIP: FAIL", buffer.getvalue())

    def test_record_without_a_disclosure_is_left_intact(self) -> None:
        path = self.directory / "RetouchStudio.exe"
        before = self.disclosing_image(
            debug=[(2, codeview_record(self.INCONSPICUOUS))])
        path.write_bytes(before)
        report = self.strip_file(path)
        self.assertEqual(path.read_bytes(), before)
        self.assertEqual(report["written"], False)
        self.assertEqual(report["ranges"], [])

    def test_a_second_invocation_writes_nothing(self) -> None:
        path = self.directory / "RetouchStudio.exe"
        path.write_bytes(self.disclosing_image())
        first = self.strip_file(path)
        after_first = path.read_bytes()
        second = self.strip_file(path)
        self.assertEqual(second["written"], False)
        self.assertEqual(path.read_bytes(), after_first)
        self.assertEqual(first["sha256_after"], second["sha256_after"])
        self.assertEqual(second["needles_after"], {needle: 0 for needle in self.NEEDLES})

    def test_disclosure_outside_a_codeview_record_is_refused(self) -> None:
        path = self.directory / "RetouchStudio.exe"
        path.write_bytes(self.disclosing_image(extra=b"load from " + self.DISCLOSURE.encode()))
        self.assertIn("outside any CodeView record", self.refusal(path))

    def test_the_detector_still_blocks_a_path_outside_the_debug_record(self) -> None:
        """The witness that the strip is not a cover-up: an undroppable disclosure still blocks."""
        path = self.directory / "RetouchStudio.exe"
        path.write_bytes(self.disclosing_image(extra=b"load from " + self.DISCLOSURE.encode()))
        with self.assertRaises(self.strip.StripError):
            self.strip_file(path)
        self.assertEqual(path.read_bytes().count(b"D:\\a\\"), 2)
        self.assertEqual(self.blocked(self.check(), "path-disclosure"), ["RetouchStudio.exe"])

    def test_disclosure_in_a_non_codeview_record_is_refused(self) -> None:
        """Only IMAGE_DEBUG_TYPE_CODEVIEW is ours to clear, even when the layout looks alike.

        A type-13 (IMAGE_DEBUG_TYPE_MISC) record can hold a path too. Clearing it would mean
        writing a structure whose consumer contract this tool has not established, so the strip
        refuses and the payload check keeps blocking -- the finding stays visible instead of moving
        from one record type to another.
        """
        path = self.directory / "RetouchStudio.exe"
        path.write_bytes(self.disclosing_image(
            debug=[(13, codeview_record(self.DISCLOSURE))]))
        self.assertIn("outside any CodeView record", self.refusal(path))
        self.assertEqual(self.blocked(self.check(), "path-disclosure"), ["RetouchStudio.exe"])

    def test_record_outside_every_section_is_refused(self) -> None:
        path = self.directory / "RetouchStudio.exe"
        data = bytearray(self.disclosing_image())
        entry = self.strip.debug_entries(bytes(data))[0]
        # 0x200 is inside the headers, before the first section's raw data at 0x400, so the
        # record cannot be attributed to any section and the refusal is about the mapping.
        struct.pack_into("<I", data, entry["entry_offset"] + 24, 0x200)
        path.write_bytes(bytes(data))
        self.assertIn("is in no section", self.refusal(path))

    def test_record_not_starting_with_rsds_is_refused(self) -> None:
        path = self.directory / "RetouchStudio.exe"
        path.write_bytes(self.disclosing_image(
            debug=[(2, codeview_record(self.DISCLOSURE, signature=b"ONES"))]))
        self.assertIn("RSDS", self.refusal(path))

    def test_overlapping_debug_records_are_refused(self) -> None:
        first = codeview_record(self.DISCLOSURE)
        path = self.directory / "RetouchStudio.exe"
        data = bytearray(self.disclosing_image(
            debug=[(2, first), (2, codeview_record(self.DISCLOSURE + "2"))]))
        entries = self.strip.debug_entries(bytes(data))
        # Point the second entry at the first record, with a self-consistent RVA/offset pair,
        # so the only thing wrong with the image is that two records claim the same bytes.
        struct.pack_into("<I", data, entries[1]["entry_offset"] + 16, len(first))
        struct.pack_into("<I", data, entries[1]["entry_offset"] + 20,
                         entries[0]["address_of_raw_data"])
        struct.pack_into("<I", data, entries[1]["entry_offset"] + 24,
                         entries[0]["record_offset"])
        path.write_bytes(bytes(data))
        self.assertIn("overlap", self.refusal(path))

    def test_signed_target_is_refused(self) -> None:
        path = self.directory / "RetouchStudio.exe"
        path.write_bytes(retarget_directory(self.disclosing_image(), 4, 0x2000, 64))
        self.assertIn("Authenticode", self.refusal(path))

    def test_missing_target_is_refused(self) -> None:
        with self.assertRaises(self.strip.StripError) as caught:
            self.strip.strip_image_file(str(self.directory / "no-such-apphost.exe"),
                                        list(self.NEEDLES))
        self.assertIn("no-such-apphost.exe", str(caught.exception))

    def test_non_pe_target_is_refused(self) -> None:
        path = self.directory / "RetouchStudio.exe"
        path.write_bytes(b"MZ\x90\x00" + b"\x00" * 512)
        self.assertIn("cannot be parsed as a PE image", self.refusal(path))

    def test_stripped_apphosts_pass_the_payload_check(self) -> None:
        """Requirement (c): the executable allow-list and version identity survive the clear."""
        root = self.directory / "RetouchStudio.exe"
        root.write_bytes(self.disclosing_image())
        worker = self.directory / "AI" / "RetouchStudio.AI.Worker.exe"
        worker.write_bytes(pe_bytes(imports=["hostpolicy.dll"],
                                    debug=[(2, codeview_record(self.DISCLOSURE))]))
        self.assertEqual(sorted(self.blocked(self.check(), "path-disclosure")),
                         ["AI/RetouchStudio.AI.Worker.exe", "RetouchStudio.exe"])
        self.strip_file(root)
        self.strip_file(worker)
        report = self.check()
        self.assertEqual(self.blocked(report, "path-disclosure"), [])
        self.assertEqual(self.violations(report, "unexpected-executable"), [])
        self.assertEqual(self.violations(report, "version-mismatch"), [])
        self.assertEqual(report["verdict"], "PASS")


class ManifestAndComparisonTests(FixtureCase):
    def test_manifest_round_trips_through_the_reader(self) -> None:
        records, _ = payload.inventory(self.directory)
        manifest = self.root / "manifest.tsv"
        lines = ["# %s" % payload.MANIFEST_SCHEMA, "relpath\tbytes\tsha256"]
        lines += ["\t".join((r["path"], str(r["bytes"]), r["sha256"])) for r in records]
        manifest.write_text("\n".join(lines) + "\n", encoding="utf-8")
        rows = payload.read_manifest_file(manifest)
        self.assertEqual(len(rows), len(records))
        self.assertEqual({r["path"] for r in rows}, {r["path"] for r in records})

    def test_reader_accepts_the_census_and_msi_column_orders(self) -> None:
        zip_style = self.root / "zip.tsv"
        zip_style.write_text("20816\t%s\tAccessibility.dll\n" % ("a" * 64), encoding="utf-8")
        rows = payload.read_manifest_file(zip_style)
        self.assertEqual(rows, [{"path": "Accessibility.dll", "bytes": 20816,
                                "sha256": "a" * 64}])
        msi_style = self.root / "msi.tsv"
        msi_style.write_text("path\tbytes\tfilekey\nRetouchStudio.exe\t162304\tfile1\n",
                             encoding="utf-8")
        self.assertEqual(payload.read_manifest_file(msi_style),
                         [{"path": "RetouchStudio.exe", "bytes": 162304, "sha256": ""}])

    def test_reader_takes_the_long_side_of_the_msi_short_long_alias(self) -> None:
        # The MSI Filename data type is "short|long": the generated 8.3 short
        # name FIRST, then the file's real long name after the single pipe
        # (Microsoft Learn, "Filename" data type: "projec~1.txt|Project
        # Status.txt" -- "No full-path syntax is allowed"). WiX v3 writes
        # exactly that pair: Compiler.cs:374 GetMsiFilenameValue returns
        # "{0}|{1}" with the short name in {0}, and :6444 stores it into
        # File.FileName. So the payload-identifying name is the side AFTER the
        # pipe (the long half); the side BEFORE it is the 8.3 alias. A name
        # with no pipe is 8.3-valid and already final (WiX emits it verbatim).
        # File.FileName itself is a bare name -- installed directories come
        # from the Directory table -- but a dump may prefix-join a directory
        # onto the row; that prefix is kept. msi=True selects the reading.
        alias = self.root / "alias.tsv"
        alias.write_text(
            "AI/onnxru~1.dll|onnxruntime.dll\t2680832\tfile42\n"
            "onnxru~1.dll|onnxruntime.dll\t2680832\tfile43\n"
            "pl/k3x9_2ab.dll|PresentationCore.resources.dll\t323584\tfile44\n"
            "LICENSE\t1094\tfile45\n"
            "AI/hostpolicy.dll\t118272\tfile46\n"
            "AI\\wbase1.dll|WindowsBase.dll\t2680832\tfile47\n",
            encoding="utf-8")
        self.assertEqual(payload.read_manifest_file(alias, msi=True), [
            {"path": "AI/onnxruntime.dll", "bytes": 2680832, "sha256": ""},
            {"path": "onnxruntime.dll", "bytes": 2680832, "sha256": ""},
            {"path": "pl/PresentationCore.resources.dll", "bytes": 323584,
             "sha256": ""},
            {"path": "LICENSE", "bytes": 1094, "sha256": ""},
            {"path": "AI/hostpolicy.dll", "bytes": 118272, "sha256": ""},
            {"path": "AI/WindowsBase.dll", "bytes": 2680832, "sha256": ""},
        ])

    def test_reader_leaves_non_msi_rows_untouched(self) -> None:
        # read_manifest_file is shared with the zip census, whose member names
        # are real relative paths. Pipe semantics therefore apply ONLY when
        # msi=True; the census keeps its byte-identical behaviour even for
        # values that could not exist on a Windows file system, and its
        # backslash normalisation stays.
        census = self.root / "census.tsv"
        census.write_text(
            "20816\t%s\tpl/we|ird.dll\nAI\\host.dll\t3\tzz\n" % ("a" * 64),
            encoding="utf-8")
        self.assertEqual(payload.read_manifest_file(census), [
            {"path": "pl/we|ird.dll", "bytes": 20816, "sha256": "a" * 64},
            {"path": "AI/host.dll", "bytes": 3, "sha256": ""},
        ])

    def test_reader_refuses_malformed_msi_filenames(self) -> None:
        # Two pipes cannot be a Filename value (WiX writes at most one short
        # and one long half); an empty long half names nothing to install; a
        # separator in the long half contradicts "No full-path syntax is
        # allowed". All three abort instead of guessing which half was meant.
        for index, line in enumerate((
                "a|b|c.dll\t10\tfile1",
                "onnxru~1.dll|\t10\tfile2",
                "short.dll|AI/onnxruntime.dll\t10\tfile3",
                "AI/x|a\\b.dll\t10\tfile4",
        )):
            bad = self.root / ("bad-%d.tsv" % index)
            bad.write_text(line + "\n", encoding="utf-8")
            with self.assertRaises(payload.RuleError):
                payload.read_manifest_file(bad, msi=True)

    def test_compare_refuses_duplicate_paths_instead_of_collapsing(self) -> None:
        # 629 MSI rows became 618 keys because File.FileName carries no
        # directory: `LICENSE` in the application root and `LICENSE` inside
        # AI/ share one bare name, and the keyed dict silently overwrote.
        # With the directory column the two rows stay distinct; if an
        # inventory still repeats a path, compare_records reports it at block
        # severity rather than losing the row.
        msi = self.root / "collapse.tsv"
        msi.write_text("LICENSE\t1094\tfile1\nAI/LICENSE\t1094\tfile2\n",
                       encoding="utf-8")
        rows = payload.read_manifest_file(msi, msi=True)
        self.assertEqual([r["path"] for r in rows], ["LICENSE", "AI/LICENSE"])
        payload_side = [{"path": p, "bytes": 1094, "sha256": "a" * 64}
                        for p in ("LICENSE", "AI/LICENSE")]
        result = payload.compare_records(payload_side, rows, "payload", "msi")
        self.assertEqual(result["verdict"], "PASS")
        self.assertEqual(result["duplicates"], {"left": [], "right": []})
        collapsed = [dict(record, path="LICENSE") for record in rows]
        result = payload.compare_records(payload_side, collapsed,
                                         "payload", "msi")
        self.assertEqual(result["verdict"], "FAIL")
        self.assertEqual(result["duplicates"]["right"],
                         [{"path": "LICENSE", "count": 2}])

    def test_compare_marks_digest_check_unavailable(self) -> None:
        # The MSI dump's third column is a File key, never a digest, so an
        # empty digestMismatch on that side was structurally vacuous while
        # reading like a pass. A side with no digests at all now yields
        # digestMismatch null plus an explicit marker; when both sides carry
        # digests the list semantics are unchanged.
        left = [{"path": "a.dll", "bytes": 1, "sha256": "b" * 64}]
        keyed = [{"path": "a.dll", "bytes": 1, "sha256": ""}]
        result = payload.compare_records(left, keyed, "payload", "msi")
        self.assertIsNone(result["digestMismatch"])
        self.assertEqual(result["digestCheck"], "unavailable")
        self.assertEqual(result["verdict"], "PASS")
        both = [{"path": "a.dll", "bytes": 1, "sha256": "b" * 64}]
        result = payload.compare_records(left, both, "payload", "zip")
        self.assertEqual(result["digestMismatch"], [])
        self.assertEqual(result["digestCheck"], "compared")
        self.assertEqual(result["verdict"], "PASS")
        clash = [{"path": "a.dll", "bytes": 1, "sha256": "c" * 64}]
        result = payload.compare_records(left, clash, "payload", "zip")
        self.assertEqual(result["digestMismatch"], ["a.dll"])
        self.assertEqual(result["digestCheck"], "compared")
        self.assertEqual(result["verdict"], "FAIL")

    def test_reader_rejects_a_line_without_size(self) -> None:
        bad = self.root / "bad.tsv"
        bad.write_text("RetouchStudio.exe\tnotanumber\n", encoding="utf-8")
        with self.assertRaises(payload.RuleError):
            payload.read_manifest_file(bad)

    def test_compare_reports_membership_and_size(self) -> None:
        left = [{"path": "a.dll", "bytes": 10, "sha256": "x"},
                {"path": "b.dll", "bytes": 20, "sha256": "y"}]
        right = [{"path": "a.dll", "bytes": 11, "sha256": "x"},
                 {"path": "c.dll", "bytes": 30, "sha256": "z"}]
        result = payload.compare_records(left, right, "zip", "msi")
        self.assertEqual(result["onlyInLeft"], ["b.dll"])
        self.assertEqual(result["onlyInRight"], ["c.dll"])
        self.assertEqual(result["sizeMismatch"], ["a.dll"])
        self.assertEqual(result["verdict"], "FAIL")


class DigestCoverageDisclosureTests(FixtureCase):
    """Issue #155 option 1b: a PASS states what its census proved about content.

    `WINDOWS PAYLOAD CHECK: PASS` is decided by membership and byte counts, and the
    digest dimension behind it is not uniform across the censuses the build feeds
    it: the zip carries a SHA-256 per member, while the MSI File table dump records
    File keys, so the MSI leg compares no file bytes at all yet prints the same
    verdict. Before this slice the only trace of the difference was `digestCheck`
    nested inside `report["comparisons"]`, which no summary shows. These tests pin
    the promoted `digestCoverage` key, the limitation that names it, the byte
    stability of the verdict line, and the coupling with the PowerShell field list
    that prints it. No PowerShell runs on a host writing this file -- `pwsh` is an
    unrunnable binary and `dotnet` is absent here -- so the guard is *transcribed*
    and replayed over real report bytes rather than executed, and is labelled as an
    emulation everywhere it is used.
    """

    repo_root = Path(HERE).parent
    TOOL_PATH = repo_root / "Tools" / "windows-payload.py"
    SCRIPT_PATH = repo_root / "Tools" / "build-windows.ps1"
    NEEDLE = "WINDOWS PAYLOAD CHECK: PASS"

    # -- fixtures shaped like the three shipped call sites ------------------- #

    def write_zip(self) -> Path:
        zip_path = self.root / "pkg.zip"
        with zipfile.ZipFile(zip_path, "w") as archive:
            for base, _dirs, files in os.walk(self.directory):
                for name in files:
                    full = Path(base) / name
                    archive.write(full, full.relative_to(self.directory).as_posix())
        return zip_path

    def write_msi(self) -> Path:
        """The census the shipped build feeds the tool: three columns whose third
        is a heat File key, so no row carries a content digest."""
        records = payload.inventory(self.directory)[0]
        msi = self.root / "msi.tsv"
        msi.write_text("".join("%s\t%d\tfile%d\n" % (r["path"], r["bytes"], index)
                               for index, r in enumerate(records)), encoding="utf-8")
        return msi

    def run_check(self, *extra: str) -> tuple[int, str, dict]:
        report = self.root / "report.json"
        argv = ["check", "--rules", str(self.rules_path), "--payload",
                str(self.directory)] + list(extra) + ["--report-out", str(report)]
        code, out = self.cli(argv)
        return code, out, json.loads(report.read_text(encoding="utf-8"))

    # -- transcription of the PowerShell guard ------------------------------ #

    def ps1_summary_fields(self) -> list[str]:
        """The `$fields` array Show-PayloadSummary counts its matches against.

        Read from the committed script rather than restated here: a copy of the
        list would keep passing after someone edited the script, which is the
        exact failure mode this slice exists to refuse.
        """
        rows = [line for line in self.SCRIPT_PATH.read_text(encoding="utf-8").splitlines()
                if "$fields = @(" in line]
        self.assertEqual(len(rows), 1,
                         "the payload summary field array is no longer exactly one line")
        declaration = rows[0].split("#", 1)[0]  # a trailing comment is not array content
        inside = declaration.split("@(", 1)[1].rsplit(")", 1)[0]
        names = [part.strip().strip("'") for part in inside.split(",") if part.strip()]
        self.assertTrue(names, "the payload summary field array is empty")
        return names

    @staticmethod
    def guard_matches(report_text: str, fields: list[str]) -> list[str]:
        """Emulation of ``$_ -match '^  \"([A-Za-z_]+)\":' -and $fields -contains $Matches[1]``.

        Two transcription facts carry the weight: the pattern is anchored at two
        spaces, so only top-level keys of the `indent=2, sort_keys=True` dump can
        match at all, and `-contains` is case-insensitive for strings in
        PowerShell, so two keys differing only in case would both match one entry
        and raise the count above the array length.
        """
        lowered = {name.lower() for name in fields}
        matched: list[str] = []
        for line in report_text.splitlines():
            if line[:2] != "  " or line[2:3] != '"':
                continue
            closing = line.find('"', 3)
            if closing < 0:
                continue
            name = line[3:closing]
            if not name or not all((ch.isascii() and ch.isalpha()) or ch == "_"
                                   for ch in name):
                continue
            if line[closing:closing + 2] != '":':
                continue
            if name.lower() in lowered:
                matched.append(line)
        return matched

    # -- coverage states, at the checker tier -------------------------------- #

    def test_inventory_only_report_declares_no_comparison(self) -> None:
        code, out, data = self.run_check("--version", "1.0.0-ci")
        self.assertEqual(code, 0, out)
        self.assertEqual(data["digestCoverage"], payload.DIGEST_NO_COMPARISON)
        self.assertEqual(data["comparisons"], [])
        self.assertTrue(any("no second census" in line for line in data["limitations"]),
                        data["limitations"])
        self.assertIn("   digest coverage: %s" % payload.DIGEST_NO_COMPARISON, out)

    def test_zip_census_declares_digests_were_compared(self) -> None:
        code, out, data = self.run_check("--zip", str(self.write_zip()))
        self.assertEqual(code, 0, out)
        self.assertEqual(data["digestCoverage"], payload.DIGEST_COVERED)
        self.assertEqual([c["digestCoverage"] for c in data["comparisons"]],
                         [payload.DIGEST_COVERED])
        comparison = data["comparisons"][0]
        self.assertEqual(comparison["digestCheck"], "compared")
        self.assertEqual(comparison["digestMismatch"], [])
        self.assertFalse(any(line.startswith("digest coverage")
                             for line in data["limitations"]),
                         "a fully compared census must not claim a coverage gap")

    def test_msi_census_declares_size_only_coverage(self) -> None:
        # The shipped gap: every MSI row is a File key, so the pass below rests on
        # paths and byte counts. The verdict is unchanged (option 1b adds no new
        # verdict word); what is new is that the report can no longer hide it.
        code, out, data = self.run_check("--msi-paths", str(self.write_msi()))
        self.assertEqual(code, 0, out)
        self.assertEqual(data["verdict"], "PASS")
        self.assertEqual(data["digestCoverage"], payload.DIGEST_SIZE_ONLY)
        comparison = data["comparisons"][0]
        self.assertEqual(comparison["digestCheck"], "unavailable")
        self.assertIsNone(comparison["digestMismatch"])
        self.assertEqual(comparison["verdict"], "PASS")
        self.assertTrue(any(line.startswith("digest coverage is size-only")
                            for line in data["limitations"]), data["limitations"])
        self.assertIn("   digest coverage: %s" % payload.DIGEST_SIZE_ONLY, out)

    def test_two_legs_together_report_the_weaker_coverage(self) -> None:
        zip_path = self.write_zip()
        msi = self.write_msi()
        code, out, data = self.run_check("--zip", str(zip_path), "--msi-paths", str(msi))
        self.assertEqual(code, 0, out)
        self.assertEqual([c["digestCoverage"] for c in data["comparisons"]],
                         [payload.DIGEST_COVERED, payload.DIGEST_SIZE_ONLY])
        self.assertEqual(data["digestCoverage"], payload.DIGEST_SIZE_ONLY,
                         "the strong zip leg may not mask the hashless MSI leg")

    def test_partially_unhashed_census_is_never_reported_as_compared(self) -> None:
        # The one place `digestCheck` and `digestCoverage` part company: the
        # dimension was switched on, so digestMismatch is a real list, yet a shared
        # path had no far-side digest and its bytes were never compared.
        left = [{"path": "a.dll", "bytes": 1, "sha256": "b" * 64},
                {"path": "b.dll", "bytes": 1, "sha256": "c" * 64}]
        right = [{"path": "a.dll", "bytes": 1, "sha256": "b" * 64},
                 {"path": "b.dll", "bytes": 1, "sha256": ""}]
        result = payload.compare_records(left, right, "payload", "zip")
        self.assertEqual(result["digestCheck"], "compared")
        self.assertEqual(result["digestMismatch"], [])
        self.assertEqual(result["digestCoverage"], payload.DIGEST_SIZE_ONLY)

    def test_neither_census_hashed_declares_no_hash_available(self) -> None:
        left = [{"path": "a.dll", "bytes": 4, "sha256": ""}]
        right = [{"path": "a.dll", "bytes": 4, "sha256": ""}]
        result = payload.compare_records(left, right, "zip", "msi")
        self.assertEqual(result["digestCoverage"], payload.DIGEST_NONE)
        self.assertIsNone(result["digestMismatch"])
        self.assertEqual(result["verdict"], "PASS")

    def test_disjoint_censuses_declare_no_overlap(self) -> None:
        # Nothing in common means nothing compared, on any dimension. A vacuous
        # `all shared paths were digest-compared` over an empty set would be the
        # same over-statement this slice removes, in a new place.
        left = [{"path": "a.dll", "bytes": 4, "sha256": "b" * 64}]
        right = [{"path": "z.dll", "bytes": 4, "sha256": "c" * 64}]
        result = payload.compare_records(left, right, "zip", "msi")
        self.assertEqual(result["digestCoverage"], payload.DIGEST_NO_OVERLAP)
        self.assertEqual(result["verdict"], "FAIL")

    def test_promotion_never_reports_the_strongest_leg(self) -> None:
        self.assertEqual(payload._promote_digest_coverage([]), payload.DIGEST_NO_COMPARISON)
        self.assertEqual(payload._promote_digest_coverage(
            [{"digestCoverage": payload.DIGEST_COVERED},
             {"digestCoverage": payload.DIGEST_NONE}]), payload.DIGEST_NONE)
        self.assertEqual(payload._promote_digest_coverage(
            [{"digestCoverage": payload.DIGEST_SIZE_ONLY},
             {"digestCoverage": payload.DIGEST_NO_OVERLAP}]), payload.DIGEST_NO_OVERLAP)
        self.assertEqual(payload._promote_digest_coverage(
            [{"digestCoverage": payload.DIGEST_COVERED}]), payload.DIGEST_COVERED)

    def test_every_reported_state_is_declared_and_disclosed(self) -> None:
        vocabulary = {payload.DIGEST_COVERED, payload.DIGEST_SIZE_ONLY, payload.DIGEST_NONE,
                      payload.DIGEST_NO_OVERLAP, payload.DIGEST_NO_COMPARISON}
        # The words themselves are part of the contract: they are printed in the build log
        # and written to the report a human reads, so they are pinned as text and not only
        # as constants. Nothing else refuses a rename of a value that keeps its name.
        self.assertEqual(vocabulary, {"digest-compared", "size-only", "no-hash-available",
                                     "no-overlap", "no-comparison"},
                         "the coverage vocabulary changed shape")
        # Each disclosure sentence must say which dimension is missing, in words a reader of
        # the log cannot misread as "content was checked": a prefix alone is not honesty.
        sentences = {
            payload.DIGEST_SIZE_ONLY: ("digest coverage is size-only", "bytes were never compared"),
            payload.DIGEST_NONE: ("digest coverage is none", "paths and byte counts alone"),
            payload.DIGEST_NO_OVERLAP: ("digest coverage is none", "no file was compared"),
            payload.DIGEST_NO_COMPARISON: ("digest coverage is none", "no second census",
                                           "says nothing about any package's file content"),
        }
        for state, phrases in sentences.items():
            text = payload._DIGEST_COVERAGE_LIMITATION[state]
            for phrase in phrases:
                self.assertIn(phrase, text,
                              "%s stopped disclosing what was not compared" % state)
        self.assertNotIn(payload.DIGEST_COVERED, payload._DIGEST_COVERAGE_LIMITATION,
                         "a fully compared census must not carry a coverage limitation")
        zip_path = self.write_zip()
        msi = self.write_msi()
        shapes = [("app", ()), ("zip", ("--zip", str(zip_path))),
                  ("msi", ("--msi-paths", str(msi)))]
        for label, extra in shapes:
            code, _out, data = self.run_check(*extra)
            self.assertEqual(code, 0, label)
            state = data["digestCoverage"]
            self.assertIn(state, vocabulary, label)
            self.assertTrue(all(c["digestCoverage"] in vocabulary
                                for c in data["comparisons"]), label)
            if state != payload.DIGEST_COVERED:
                self.assertTrue(any(line.startswith("digest coverage")
                                    for line in data["limitations"]),
                                "%s reported %s with no limitation" % (label, state))
            else:
                for comparison in data["comparisons"]:
                    self.assertEqual(comparison["digestCheck"], "compared", label)
                    self.assertIsNotNone(comparison["digestMismatch"], label)

    def test_verdict_line_is_byte_stable_under_the_needle(self) -> None:
        # ci.yml:657 matches this needle with an unanchored -SimpleMatch, so an
        # appended suffix would survive and a changed verdict word would not. This
        # slice chose neither: the line is emitted exactly as before and the
        # disclosure is a separate, lower-case line beneath it.
        code, out, _data = self.run_check("--zip", str(self.write_zip()))
        self.assertEqual(code, 0, out)
        self.assertIn(self.NEEDLE, out)
        printed = [line for line in out.splitlines()
                   if line.startswith("WINDOWS PAYLOAD CHECK:")]
        self.assertEqual(printed, [self.NEEDLE])
        disclosed = [line for line in out.splitlines() if "digest coverage" in line]
        self.assertEqual(disclosed, ["   digest coverage: %s" % payload.DIGEST_COVERED],
                         "the disclosure is one lower-case line, never a verdict-shaped one")

    # -- the coupling the issue is about ------------------------------------ #

    def test_promoted_key_and_field_list_move_together(self) -> None:
        tool = self.TOOL_PATH.read_text(encoding="utf-8")
        fields = self.ps1_summary_fields()
        self.assertEqual(tool.count('report["digestCoverage"] = '), 1,
                         'the report must assign exactly one top-level "digestCoverage"')
        self.assertEqual([name for name in fields
                          if name.lower() == "digestcoverage"], ["digestCoverage"],
                         "$fields must carry the promoted name once, and only once")
        # The replay in this class transcribes two load-bearing facts about the real
        # guard, so both are pinned against the shipped script: the match is anchored at
        # exactly two spaces (only top-level keys can be seen) and the refusal is a count
        # equality. If either changes, the emulation below stops describing the script and
        # the coverage disclosure can be silently dropped from the build log.
        script = self.SCRIPT_PATH.read_text(encoding="utf-8")
        self.assertIn("""$_ -match '^  "([A-Za-z_]+)":' -and $fields -contains $Matches[1]""",
                      script, "Show-PayloadSummary no longer filters lines the way this "
                              "class transcribes it; re-read the guard before trusting the replay")
        self.assertIn("if ($lines.Count -ne $fields.Count) {", script,
                      "Show-PayloadSummary no longer refuses on a field-count mismatch")
        self.assertIn("throw \"the payload report $ReportPath holds", script,
                      "the payload summary refusal is no longer a throw, so a lost field "
                      "would print instead of failing the leg")

    def test_summary_field_names_survive_the_filter_shape(self) -> None:
        fields = self.ps1_summary_fields()
        for name in fields:
            self.assertTrue(name, "an empty field name can never be matched")
            self.assertTrue(all((ch.isascii() and ch.isalpha()) or ch == "_" for ch in name),
                            "%r falls outside the guard's [A-Za-z_]+ class" % name)
        lowered = [name.lower() for name in fields]
        self.assertEqual(len(set(lowered)), len(fields),
                         "the guard counts matching lines against the length of $fields, so an "
                         "entry that duplicates another case-insensitively raises the expectation "
                         "without adding a match: %r" % (fields,))

    def test_report_bytes_satisfy_the_guard_at_every_call_site(self) -> None:
        # Emulation, not execution: the real guard is PowerShell, and no PowerShell
        # runs on this host. The transcription above is replayed over the bytes the
        # tool actually wrote, for each of the three Show-PayloadSummary call sites
        # in Tools/build-windows.ps1 (app, zip, msi).
        fields = self.ps1_summary_fields()
        zip_path = self.write_zip()
        msi = self.write_msi()
        shapes = [("app", ()), ("zip", ("--zip", str(zip_path))),
                  ("msi", ("--msi-paths", str(msi)))]
        self.assertEqual(len(shapes), len(self.summary_call_sites()),
                         "Show-PayloadSummary is called somewhere other than here")
        for label, extra in shapes:
            code, _out, data = self.run_check(*extra)
            self.assertEqual(code, 0, label)
            text = (self.root / "report.json").read_text(encoding="utf-8")
            matched = self.guard_matches(text, fields)
            self.assertEqual(len(matched), len(fields),
                             "%s report: the guard would see %d of %d fields: %r"
                             % (label, len(matched), len(fields), matched))
            self.assertEqual(sorted(name for name in fields
                                    if any(('"%s":' % name) in line for line in matched)),
                             sorted(fields))
            lines = [line for line in text.splitlines() if '"digestCoverage":' in line]
            self.assertTrue(any(line.startswith('  "digestCoverage": ') for line in lines),
                            "%s report carries no top-level digestCoverage" % label)

    def test_the_guard_controls_are_detectable_and_bounded(self) -> None:
        # The controls that make the replay above non-vacuous, in the shapes the issue
        # says break the summary. Only the first two are caught by the count; the third
        # says out loud where the count is blind, and is caught structurally instead.
        fields = self.ps1_summary_fields()
        code, _out, data = self.run_check("--zip", str(self.write_zip()))
        self.assertEqual(code, 0, str(data["verdict"]))
        text = (self.root / "report.json").read_text(encoding="utf-8")
        self.assertEqual(len(self.guard_matches(text, fields)), len(fields))
        promoted = [line for line in text.splitlines()
                    if line.startswith('  "digestCoverage": ')]
        self.assertEqual(len(promoted), 1, promoted)

        # (1) promoted key deleted, $fields entry kept: six lines answer seven expected
        # fields, and the leg throws on the real bytes rather than on a guess.
        nested_only = "\n".join(line for line in text.splitlines() if line not in promoted)
        self.assertTrue(any('"digestCoverage":' in line
                            for line in nested_only.splitlines()),
                        "the control must leave the nested per-comparison copy behind")
        self.assertEqual(len(self.guard_matches(nested_only, fields)), len(fields) - 1)

        # (2) a case-colliding top-level key, the naming rule the guard enforces: two
        # lines answer one field name, so the count overshoots.
        colliding = text.replace('  "bytes": ', '  "Bytes": 0,\n  "bytes": ', 1)
        self.assertNotEqual(colliding, text, "the collision fixture did not apply")
        self.assertEqual(len(self.guard_matches(colliding, fields)), len(fields) + 1)

        # (3) $fields entry deleted, promoted key kept: the count guard is BLIND, six of
        # six still answer, and the disclosure merely stops being printed. That silence
        # is what test_promoted_key_and_field_list_move_together refuses.
        without_field = [name for name in fields if name != "digestCoverage"]
        self.assertEqual(len(without_field), len(fields) - 1)
        self.assertEqual(len(self.guard_matches(text, without_field)), len(without_field))

    def summary_call_sites(self) -> list[str]:
        """Every Show-PayloadSummary call in the shipped script, minus its def."""
        return [line.strip() for line in
                self.SCRIPT_PATH.read_text(encoding="utf-8").splitlines()
                if "Show-PayloadSummary " in line and not line.startswith("function")]

class DigestMismatchEnforcementTests(FixtureCase):
    """Issue #155 §5, the two rule-layer cases the disclosure slice could not add.

    `DigestCoverageDisclosureTests` proves that a PASS now *says* what its census
    compared. These cases prove what a PASS *enforces*. Before this class the MSI leg
    of `command_check` turned only `comparison["sizeMismatch"]` into violations while
    the zip leg above it consumed `digestMismatch` too, so a census that carried real
    content digests and disagreed with the payload on the same byte count produced
    `rc 0`, `verdict PASS`, `blocking 0` and the coverage word `digest-compared`
    beside a comparison record whose own verdict was `FAIL`. The substituted file was
    measured, found different, written to the report, and never blocked.

    Two boundaries keep this honest. The census the shipped build actually feeds the
    tool is the heat File-table dump, whose third column is a File key and whose
    `digestMismatch` is therefore `None`; the hosted verdict is unchanged by this
    branch, which is what the null-list case below measures. And a null-list census
    still compares no file byte at all -- closing *that* is option 2 (`MsiFileHash`),
    which needs a Windows host and is not implemented here. So this is enforcement for
    a hash-bearing census, not a content dimension for the shipped MSI.
    """

    repo_root = Path(HERE).parent
    TOOL_PATH = repo_root / "Tools" / "windows-payload.py"

    # -- census builders, in each of the three layouts the reader accepts ------ #

    def records(self) -> list[dict]:
        return payload.inventory(self.directory)[0]

    def write_msi(self, name: str, row_for) -> Path:
        """One `path<TAB>bytes<TAB>third` census, shaped by `row_for` per record.

        `row_for(record, index)` returns the three columns, so the keyed and hashed
        fixtures differ only in the third column -- the same byte counts, the same
        paths, the same ordering. A fixture that changed two things at once could not
        show which column is load-bearing.
        """
        lines = ["\t".join(str(part) for part in row_for(record, index))
                 for index, record in enumerate(self.records())]
        out = self.root / name
        out.write_text("\n".join(lines) + "\n", encoding="utf-8")
        return out

    @staticmethod
    def keyed_row(record: dict, index: int) -> tuple:
        """The shipped heat dump: a File key, never a digest."""
        return record["path"], record["bytes"], "file%d" % index

    @staticmethod
    def hashed_row(record: dict, _index: int) -> tuple:
        return record["path"], record["bytes"], record["sha256"]

    @staticmethod
    def clashing_row(target: str, resize: int = 0):
        """A hash-bearing row for `target` whose content differs (and optionally its
        size too), i.e. the stale-rebuild substitution §7 of the issue describes."""
        def row_for(record: dict, _index: int) -> tuple:
            digest = record["sha256"]
            size = record["bytes"]
            if record["path"] == target:
                digest = "".join("0" if ch != "0" else "1" for ch in digest)
                size += resize
            return record["path"], size, digest
        return row_for

    def write_zip(self, name: str = "pkg.zip", swap: str | None = None) -> Path:
        """A zip of the payload; with `swap`, that member keeps its length and every
        byte is flipped, so only a digest can catch it."""
        zip_path = self.root / name
        with zipfile.ZipFile(zip_path, "w") as archive:
            for base, _dirs, files in os.walk(self.directory):
                for fname in files:
                    full = Path(base) / fname
                    relative = full.relative_to(self.directory).as_posix()
                    if relative == swap:
                        original = full.read_bytes()
                        self.assertEqual(len(original), len(bytes(b ^ 0xFF for b in original)))
                        archive.writestr(relative, bytes(b ^ 0xFF for b in original))
                    else:
                        archive.write(full, relative)
        return zip_path

    def run_check(self, *extra: str) -> tuple[int, str, dict]:
        report = self.root / "report.json"
        code, out = self.cli(["check", "--rules", str(self.rules_path), "--payload",
                              str(self.directory)] + list(extra)
                             + ["--report-out", str(report)])
        return code, out, json.loads(report.read_text(encoding="utf-8"))

    def rules_of(self, data: dict, rule: str) -> list[dict]:
        return [v for v in data["violations"] if v["rule"] == rule]

    # -- §5 case 1: the MSI leg must block a same-size content difference ------ #

    def test_msi_digest_mismatch_blocks_the_file_row(self) -> None:
        census = self.write_msi("msi-clash.tsv", self.clashing_row("Foundation.dll"))
        code, out, data = self.run_check("--msi-paths", str(census))
        self.assertEqual(code, 1, out)
        self.assertIn("WINDOWS PAYLOAD CHECK: FAIL", out)
        self.assertEqual(data["verdict"], "FAIL")
        self.assertRegex(out, r"BLOCK\s+msi-file-differs\s+Foundation\.dll\b")
        blocking = self.rules_of(data, "msi-file-differs")
        self.assertEqual([v["path"] for v in blocking], ["Foundation.dll"],
                         "the mismatched row must produce exactly one blocking finding")
        self.assertEqual([v["severity"] for v in blocking], ["block"],
                         "a content difference may not be downgraded to a report")
        self.assertEqual(data["blocking"], 1, data["violations"])
        comparison = data["comparisons"][0]
        self.assertEqual(comparison["digestCheck"], "compared")
        self.assertEqual(comparison["digestMismatch"], ["Foundation.dll"])
        self.assertEqual(comparison["sizeMismatch"], [])
        self.assertEqual(comparison["verdict"], "FAIL")
        self.assertEqual(data["digestCoverage"], payload.DIGEST_COVERED,
                         "both digests existed and were compared; the word is about "
                         "coverage, and the verdict now agrees with the comparison")

    def test_msi_digest_mismatch_blocks_even_when_the_zip_leg_is_clean(self) -> None:
        # The shipped report carries both legs, and the zip leg was always the strong
        # one. A clean zip must not be able to mask a mismatching MSI: the pre-fix
        # report over exactly this fixture printed `rc 0 / PASS / blocking 0` while
        # `comparisons[1]["verdict"]` said FAIL.
        zip_path = self.write_zip("pkg-clean.zip")
        census = self.write_msi("msi-clash.tsv", self.clashing_row("coreclr.dll"))
        code, out, data = self.run_check("--zip", str(zip_path), "--msi-paths", str(census))
        self.assertEqual(code, 1, out)
        self.assertEqual([c["verdict"] for c in data["comparisons"]], ["PASS", "FAIL"])
        self.assertEqual([c["digestMismatch"] for c in data["comparisons"]],
                         [[], ["coreclr.dll"]])
        self.assertEqual([v["rule"] for v in data["violations"]], ["msi-file-differs"])
        self.assertEqual(data["blocking"], 1, data["violations"])
        self.assertEqual(data["verdict"], "FAIL")

    # -- §5 case 2: the branch that already worked must keep working ----------- #

    def test_zip_digest_mismatch_still_blocks_the_member(self) -> None:
        zip_path = self.write_zip("pkg-swap.zip", swap="Foundation.dll")
        code, out, data = self.run_check("--zip", str(zip_path))
        self.assertEqual(code, 1, out)
        self.assertIn("WINDOWS PAYLOAD CHECK: FAIL", out)
        self.assertRegex(out, r"BLOCK\s+zip-member-differs\s+Foundation\.dll\b")
        blocking = self.rules_of(data, "zip-member-differs")
        self.assertEqual([v["path"] for v in blocking], ["Foundation.dll"])
        self.assertEqual([v["severity"] for v in blocking], ["block"])
        self.assertEqual(data["blocking"], 1, data["violations"])
        self.assertEqual(data["comparisons"][0]["digestMismatch"], ["Foundation.dll"])
        self.assertEqual(data["comparisons"][0]["sizeMismatch"], [],
                         "the fixture must stay a same-size substitution, or this case "
                         "would be passing on the size dimension it is not testing")
        self.assertEqual(self.rules_of(data, "msi-file-differs"), [],
                         "no MSI leg was given, so the zip finding must not be relabelled")

    def test_size_and_digest_drift_on_one_path_yields_both_blocking_rows(self) -> None:
        # The two lists are concatenated, not unioned, exactly as the zip leg has
        # always done: one file that differs in size *and* content is reported twice.
        # The verdict is unaffected (one block is enough to fail), and the duplication
        # is pinned here rather than left as an accident, so a future "cleanup" that
        # drops a dimension has to move this case on purpose.
        census = self.write_msi("msi-both.tsv", self.clashing_row("Foundation.dll", resize=2))
        code, out, data = self.run_check("--msi-paths", str(census))
        self.assertEqual(code, 1, out)
        blocking = self.rules_of(data, "msi-file-differs")
        self.assertEqual([v["path"] for v in blocking], ["Foundation.dll", "Foundation.dll"])
        self.assertEqual(data["blocking"], 2, data["violations"])
        comparison = data["comparisons"][0]
        self.assertEqual(comparison["sizeMismatch"], ["Foundation.dll"])
        self.assertEqual(comparison["digestMismatch"], ["Foundation.dll"])

    # -- the hosted leg must not move ------------------------------------------ #

    def test_the_shipped_keyed_census_still_passes_with_a_null_mismatch_list(self) -> None:
        # Every MSI row the build harvests is a File key, so `digestMismatch` is None
        # and the new consumption contributes nothing. This is the witness that the
        # hosted verdict is unchanged by this branch: rc 0, no MSI finding, and the
        # disclosure still names the gap out loud.
        census = self.write_msi("msi-keyed.tsv", self.keyed_row)
        code, out, data = self.run_check("--msi-paths", str(census))
        self.assertEqual(code, 0, out)
        self.assertEqual(data["verdict"], "PASS")
        self.assertEqual(data["blocking"], 0, data["violations"])
        self.assertEqual(self.rules_of(data, "msi-file-differs"), [])
        comparison = data["comparisons"][0]
        self.assertIsNone(comparison["digestMismatch"])
        self.assertEqual(comparison["digestCheck"], "unavailable")
        self.assertEqual(comparison["verdict"], "PASS")
        self.assertEqual(data["digestCoverage"], payload.DIGEST_SIZE_ONLY)
        self.assertTrue(any(line.startswith("digest coverage is size-only")
                            for line in data["limitations"]), data["limitations"])

    def test_an_agreeing_hashed_census_adds_no_violation(self) -> None:
        # The other half of the null-list guard: an *empty* list is not a failure. If
        # the branch consumed `digestMismatch` unconditionally it would still be
        # correct here, so this case exists to refuse over-blocking, while the case
        # above refuses a `TypeError` on None.
        census = self.write_msi("msi-agree.tsv", self.hashed_row)
        code, out, data = self.run_check("--msi-paths", str(census))
        self.assertEqual(code, 0, out)
        self.assertEqual(data["verdict"], "PASS")
        self.assertEqual(data["violations"], [])
        self.assertEqual(data["comparisons"][0]["digestMismatch"], [])
        self.assertEqual(data["digestCoverage"], payload.DIGEST_COVERED)
        self.assertFalse(any(line.startswith("digest coverage")
                             for line in data["limitations"]),
                         "a fully compared and agreeing census must not claim a gap")

    # -- the generalised invariant, and the shape that keeps it ---------------- #

    def test_no_comparison_may_fail_under_a_pass_report(self) -> None:
        """The defect class, not one instance of it.

        `compare_records` decides its own verdict from six fields. Every one of them
        must reach `report["violations"]` at block severity on *both* legs, or a PASS
        can be printed over a comparison that says FAIL -- which is exactly what the
        MSI digest branch did. Each scenario below is a single-field perturbation of a
        census that otherwise matches, so a scenario that goes green while its
        comparison fails names the unconsumed field.
        """
        clean_zip = self.write_zip("inv-clean.zip")
        swapped_zip = self.write_zip("inv-swap.zip", swap="hostpolicy.dll")

        scenarios = [
            ("clean zip + keyed msi", ["--zip", str(clean_zip),
                                       "--msi-paths", str(self.write_msi("i1.tsv", self.keyed_row))],
             "PASS"),
            ("clean zip + agreeing hashed msi", ["--zip", str(clean_zip),
                                                "--msi-paths", str(self.write_msi("i2.tsv", self.hashed_row))],
             "PASS"),
            ("swapped zip member", ["--zip", str(swapped_zip)], "FAIL"),
            ("msi digest mismatch", ["--msi-paths",
                                     str(self.write_msi("i4.tsv", self.clashing_row("Foundation.dll")))],
             "FAIL"),
            ("msi size mismatch", ["--msi-paths",
                                   str(self.write_msi("i5.tsv", self.clashing_row("Foundation.dll", 3)))],
             "FAIL"),
        ]
        for label, extra, expected in scenarios:
            code, out, data = self.run_check(*extra)
            failed = [c["verdict"] for c in data["comparisons"] if c["verdict"] == "FAIL"]
            self.assertEqual(data["verdict"], expected, "%s: %s" % (label, out))
            self.assertEqual(code, 0 if expected == "PASS" else 1, label)
            if not failed:
                continue
            self.assertEqual(expected, "FAIL",
                             "%s: comparison %s failed under a %s report" % (label, failed, expected))

        # The four single-field perturbations, each observed as its own violation, so
        # an unconsumed field cannot hide behind the others.
        fields = [
            ("onlyInLeft", self.msi_missing(), "msi-missing-file"),
            ("onlyInRight", self.msi_extra(), "msi-extra-file"),
            ("sizeMismatch", self.msi_size(), "msi-file-differs"),
            ("digestMismatch", self.msi_digest(), "msi-file-differs"),
            ("duplicates.right", self.msi_duplicate(), "duplicate-msi-path"),
        ]
        for field, census, rule in fields:
            code, out, data = self.run_check("--msi-paths", str(census))
            comparison = data["comparisons"][0]
            observed = comparison["duplicates"]["right"] if field.startswith("duplicates") \
                else comparison[field]
            self.assertTrue(observed, "%s produced no %s to consume" % (field, field))
            self.assertEqual(comparison["verdict"], "FAIL", field)
            self.assertEqual(data["verdict"], "FAIL", "%s: %s" % (field, out))
            self.assertEqual(code, 1, field)
            self.assertTrue(self.rules_of(data, rule),
                            "%s failed the comparison without a %s violation" % (field, rule))
            self.assertGreaterEqual(data["blocking"], 1, field)

    def msi_missing(self) -> Path:
        def row_for(record, index):
            return None if record["path"] == "AI/LICENSE" else self.keyed_row(record, index)
        rows = [row_for(record, index) for index, record in enumerate(self.records())]
        out = self.root / "inv-missing.tsv"
        out.write_text("\n".join("\t".join(str(part) for part in row)
                                 for row in rows if row is not None) + "\n", encoding="utf-8")
        return out

    def msi_extra(self) -> Path:
        census = self.write_msi("inv-extra.tsv", self.keyed_row)
        with open(census, "a", encoding="utf-8", newline="\n") as handle:
            handle.write("pl/sw4stfr0.dll|swift-frontend.dll\t4242\tfileX\n")
        return census

    def msi_size(self) -> Path:
        return self.write_msi("inv-size.tsv", self.clashing_row("hostpolicy.dll", resize=4))

    def msi_digest(self) -> Path:
        return self.write_msi("inv-digest.tsv", self.clashing_row("Foundation.dll"))

    def msi_duplicate(self) -> Path:
        census = self.write_msi("inv-dupe.tsv", self.keyed_row)
        with open(census, "a", encoding="utf-8", newline="\n") as handle:
            handle.write("AI/LICENSE\t1094\tdup\n")
        return census

    def test_both_legs_consume_the_same_comparison_fields(self) -> None:
        # The structural half of the fix: the asymmetry was in the source, not in a
        # value, so the symmetry is pinned in the source too. If either leg drops a
        # dimension the behaviour cases above catch it only while their fixtures still
        # reach it; this one refuses the shape outright.
        tool = self.TOOL_PATH.read_text(encoding="utf-8")
        loops = [line.strip() for line in tool.splitlines()
                 if line.strip().startswith('for path in comparison["sizeMismatch"]')]
        self.assertEqual(len(loops), 2,
                         "the zip and MSI legs no longer hold one size-mismatch loop each: %r"
                         % (loops,))
        expected = 'for path in comparison["sizeMismatch"] + (comparison["digestMismatch"] or []):'
        for line in loops:
            self.assertEqual(line, expected,
                             "one leg stopped consuming digestMismatch, so a comparison "
                             "can fail there without blocking the report")
        self.assertIn('for dup in comparison["duplicates"]["right"]:', tool)
        self.assertIn('for path in comparison["onlyInLeft"]:', tool)


class SelectTests(FixtureCase):
    def setUp(self) -> None:
        super().setUp()
        self.toolchain = self.root / "bin"
        self.toolchain.mkdir()
        write_image(self.toolchain, "swiftCore.dll",
                    imports=["kernel32.dll", "swiftCRT.dll", "winrt.runtime.dll"])
        write_image(self.toolchain, "swiftCRT.dll")
        write_image(self.toolchain, "Foundation.dll", imports=["swiftCore.dll"])
        write_image(self.toolchain, "dispatch.dll", imports=["kernel32.dll"])
        write_image(self.toolchain, "SwiftSyntax.dll")
        write_image(self.toolchain, "swbBuildService.dll")
        write_image(self.toolchain, "libclang.dll")
        # Neither refused nor seeded: the committed table leaves these to the
        # closure, so selection must copy winrt.runtime.dll (reachable) and leave
        # swiftDemangle.dll out (unreachable) instead of copying the whole bin/.
        write_image(self.toolchain, "winrt.runtime.dll")
        write_image(self.toolchain, "swiftDemangle.dll")
        (self.toolchain / "swiftCore.lib").write_bytes(b"!\n")
        (self.toolchain / "swiftCore.pdb").write_bytes(b"MDB")
        # A staging directory that only holds the closure root, so every copied
        # file below is attributable to the selection and not to the fixture.
        self.dest = self.root / "stage"
        self.dest.mkdir()
        shutil.copy2(self.directory / "studioscore_core.dll",
                     self.dest / "studioscore_core.dll")

    def select(self, **kwargs) -> dict:
        return payload.select_payload(self.rules, self.dest, [self.toolchain],
                                      ["studioscore_core.dll"], **kwargs)

    def test_seed_and_closure_are_copied(self) -> None:
        result = self.select()
        names = sorted(e["name"] for e in result["copied"])
        for expected in ("Foundation.dll", "swiftCore.dll", "swiftCRT.dll",
                         "dispatch.dll", "winrt.runtime.dll"):
            self.assertIn(expected, names)
        self.assertEqual(result["verdict"], "PASS")
        self.assertTrue(result["written"])
        reasons = {e["name"]: e["reason"] for e in result["copied"]}
        self.assertEqual(reasons["Foundation.dll"], "seed")
        self.assertEqual(reasons["winrt.runtime.dll"], "closure of swiftCore.dll")
        self.assertEqual(reasons["studioscore_core.dll"], "root")

    def test_unreachable_module_is_left_out(self) -> None:
        result = self.select()
        self.assertIn("swiftDemangle.dll", result["leftOut"])
        self.assertFalse((self.dest / "swiftDemangle.dll").exists())

    def test_closure_only_module_is_not_a_seed(self) -> None:
        """Proves winrt.runtime.dll reaches the payload by the PE import walk, not
        because the table lists it: it appears in neither seed nor refusedNames."""
        committed = json.loads(RULES_PATH.read_text(encoding="utf-8"))
        lowered = {n.lower() for n in committed["seed"]}
        self.assertNotIn("winrt.runtime.dll", lowered)
        self.assertNotIn("winrt.runtime.dll", {n.lower() for n in committed["refusedNames"]})
        self.assertIn("winrt.runtime.dll",
                      [e["name"] for e in self.select()["copied"]])

    def test_no_library_or_symbol_is_copied(self) -> None:
        self.select()
        self.assertEqual(sorted(p.name for p in self.dest.glob("*.lib")), [])
        self.assertEqual(sorted(p.name for p in self.dest.glob("*.pdb")), [])

    def test_refused_module_is_never_copied(self) -> None:
        result = self.select()
        for name in ("SwiftSyntax.dll", "swbBuildService.dll", "libclang.dll"):
            self.assertFalse((self.dest / name).exists(), name)
            self.assertNotIn(name, [e["name"] for e in result["copied"]])

    def test_existing_payload_file_wins_and_is_reported(self) -> None:
        write_image(self.dest, "Foundation.dll", version=(9, 9, 9, 9))
        result = self.select()
        self.assertIn("Foundation.dll", [e["name"] for e in result["shadowed"]])
        pe = winpe.read(str(self.dest / "Foundation.dll"))
        self.assertEqual(pe.file_version, "9.9.9.9")
        self.assertEqual(result["verdict"], "PASS")

    def test_identical_existing_file_is_not_rewritten(self) -> None:
        target = self.dest / "swiftCRT.dll"
        shutil.copy2(self.toolchain / "swiftCRT.dll", target)
        before = target.stat().st_mtime_ns
        result = self.select()
        entry = next(e for e in result["copied"] if e["name"] == "swiftCRT.dll")
        self.assertTrue(entry["preexisting"])
        self.assertEqual(target.stat().st_mtime_ns, before)

    def test_overwrite_flag_replaces_a_differing_file(self) -> None:
        write_image(self.dest, "Foundation.dll", version=(9, 9, 9, 9))
        payload.select_payload(self.rules, self.dest, [self.toolchain],
                              ["studioscore_core.dll"], overwrite=True)
        pe = winpe.read(str(self.dest / "Foundation.dll"))
        self.assertEqual(pe.file_version, "")

    def test_unresolvable_import_stops_the_selection(self) -> None:
        write_image(self.toolchain, "swiftCore.dll", imports=["kernel32.dll", "mystery.dll"])
        result = self.select()
        self.assertEqual(result["verdict"], "FAIL")
        self.assertEqual(result["unresolved"],
                         [{"module": "swiftCore.dll", "import": "mystery.dll"}])
        self.assertFalse(result["written"])
        self.assertEqual([p.name for p in self.dest.iterdir()],
                         ["studioscore_core.dll"])

    def test_a_system_import_no_toolchain_directory_carries_still_selects(self) -> None:
        """Run 47030881771 let Tools/windows-payload.py select reach a real Swift runtime for
        the first time, and it stopped the whole selection because Foundation.dll and
        FoundationEssentials.dll import Secur32.dll -- a DLL Windows keeps in
        %SystemRoot%\\System32 and no toolchain bin directory has, so no import closure can
        ever reach it. build-windows.ps1 then threw `Swift runtime selection failed (1)` with
        zero runtime modules copied. The rule table classifies it as a system import; this row
        keeps that classification load-bearing, next to the refusal above that must still fire
        for a name the table does not list.
        """
        committed = json.loads(RULES_PATH.read_text(encoding="utf-8"))
        table = {name.lower() for name in committed["systemImports"]["names"]}
        # mscoree/rpcrt4/sspicli join secur32 from run 47032762139, the first payload check over a
        # real publish: 335 missing-import BLOCK rows named exactly those three targets and nothing
        # else, and all three live in %SystemRoot%\System32, not in the toolchain directories.
        for measured in ("secur32.dll", "mscoree.dll", "rpcrt4.dll", "sspicli.dll"):
            self.assertIn(measured, table)
        write_image(self.toolchain, "Foundation.dll",
                    imports=["swiftCore.dll", "Secur32.dll"])
        result = self.select()
        self.assertEqual(result["unresolved"], [])
        self.assertEqual(result["verdict"], "PASS")
        self.assertIn("Foundation.dll", [entry["name"] for entry in result["copied"]])

    def test_import_of_a_refused_module_is_a_failure_not_a_silent_drop(self) -> None:
        write_image(self.toolchain, "swiftCore.dll", imports=["kernel32.dll", "libclang.dll"])
        result = self.select()
        self.assertEqual(result["verdict"], "FAIL")
        self.assertEqual(result["unresolved"][0]["import"], "libclang.dll")

    def test_written_copy_is_re_read_and_verified(self) -> None:
        """A truncated or altered copy must abort the selection, not be reported as
        packaged. The witness corrupts the digest of the file inside the staging
        directory only, which is what a short write looks like to the engine."""
        original = payload.sha256_of

        def corrupt(path):
            target = Path(path)
            if target.parent == self.dest:
                return "0" * 64
            return original(target)

        payload.sha256_of = corrupt
        try:
            with self.assertRaises(payload.RuleError) as caught:
                self.select()
        finally:
            payload.sha256_of = original
        self.assertIn("was copied wrongly", str(caught.exception))

    def test_provenance_records_digest_and_source(self) -> None:
        result = self.select()
        entry = next(e for e in result["copied"] if e["name"] == "swiftCRT.dll")
        source = self.toolchain / "swiftCRT.dll"
        self.assertEqual(entry["sha256"], hashlib.sha256(source.read_bytes()).hexdigest())
        self.assertEqual(entry["bytes"], source.stat().st_size)
        self.assertEqual(entry["source"], str(source))

    def test_copied_bytes_match_the_written_files(self) -> None:
        result = self.select()
        total = sum((self.dest / e["name"]).stat().st_size
                    for e in result["copied"] if not e["preexisting"])
        self.assertEqual(total, sum(e["bytes"] for e in result["copied"]
                                   if not e["preexisting"]))

    def test_dry_run_writes_nothing(self) -> None:
        result = self.select(dry_run=True)
        self.assertEqual(result["verdict"], "PASS")
        self.assertFalse(result["written"])
        self.assertGreater(len(result["copied"]), 4)
        self.assertEqual([p.name for p in self.dest.iterdir()],
                         ["studioscore_core.dll"])

    def test_missing_closure_root_is_an_error(self) -> None:
        with self.assertRaises(payload.RuleError):
            payload.select_payload(self.rules, self.dest, [self.toolchain], ["nope.dll"])

    def test_missing_source_directory_is_an_error(self) -> None:
        with self.assertRaises(payload.RuleError):
            payload.select_payload(self.rules, self.dest,
                                   [self.root / "absent"], ["studioscore_core.dll"])

    def test_first_source_directory_wins(self) -> None:
        other = self.root / "other"
        other.mkdir()
        write_image(other, "swiftCore.dll", version=(7, 7, 7, 7),
                    imports=["kernel32.dll", "swiftCRT.dll"])
        result = payload.select_payload(self.rules, self.dest, [other, self.toolchain],
                                       ["studioscore_core.dll"])
        entry = next(e for e in result["copied"] if e["name"] == "swiftCore.dll")
        self.assertEqual(entry["source"], str(other / "swiftCore.dll"))
        self.assertEqual([c["name"] for c in result["collisions"]], ["swiftCore.dll"])


class CommandTests(FixtureCase):
    def test_check_passes_and_writes_artifacts(self) -> None:
        manifest = self.root / "m.tsv"
        report = self.root / "r.json"
        code, out = self.cli(["check", "--rules", str(self.rules_path),
                              "--payload", str(self.directory), "--version", "1.0.0-ci",
                              "--manifest-out", str(manifest), "--report-out", str(report)])
        self.assertEqual(code, 0, out)
        self.assertIn("WINDOWS PAYLOAD CHECK: PASS", out)
        self.assertIn("relpath\tbytes\tsha256", manifest.read_text(encoding="utf-8"))
        data = json.loads(report.read_text(encoding="utf-8"))
        self.assertEqual(data["verdict"], "PASS")
        on_disk = sorted((Path(base) / name).relative_to(self.directory).as_posix()
                         for base, _dirs, files in os.walk(self.directory) for name in files)
        self.assertEqual(data["files"], len(on_disk))
        rows = [line for line in manifest.read_text(encoding="utf-8").splitlines()
                if not line.startswith("#")]
        self.assertEqual(rows[0], "relpath\tbytes\tsha256")  # the column header
        self.assertEqual(sorted(line.split("\t")[0] for line in rows[1:]), on_disk)

    def test_check_fails_closed_on_a_missing_notice(self) -> None:
        (self.directory / "AI" / "LICENSE").unlink()
        code, out = self.cli(["check", "--rules", str(self.rules_path),
                              "--payload", str(self.directory)])
        self.assertEqual(code, 1)
        self.assertIn("BLOCK notice-missing", out)
        self.assertIn("WINDOWS PAYLOAD CHECK: FAIL", out)

    def test_zip_membership_extra_member_blocks(self) -> None:
        zip_path = self.root / "pkg.zip"
        with zipfile.ZipFile(zip_path, "w") as archive:
            for base, _dirs, files in os.walk(self.directory):
                for name in files:
                    full = Path(base) / name
                    archive.write(full, full.relative_to(self.directory).as_posix())
            archive.writestr("swift-frontend.dll", "junk")
        code, out = self.cli(["check", "--rules", str(self.rules_path),
                              "--payload", str(self.directory), "--zip", str(zip_path)])
        self.assertEqual(code, 1)
        self.assertIn("zip-extra-member", out)

    def test_zip_membership_missing_member_blocks(self) -> None:
        zip_path = self.root / "pkg.zip"
        with zipfile.ZipFile(zip_path, "w") as archive:
            for base, _dirs, files in os.walk(self.directory):
                for name in files:
                    full = Path(base) / name
                    relative = full.relative_to(self.directory).as_posix()
                    if relative != "coreclr.dll":
                        archive.write(full, relative)
        code, out = self.cli(["check", "--rules", str(self.rules_path),
                              "--payload", str(self.directory), "--zip", str(zip_path)])
        self.assertEqual(code, 1)
        self.assertIn("zip-missing-member", out)
        self.assertIn("coreclr.dll", out)

    def test_zip_membership_match_passes(self) -> None:
        zip_path = self.root / "pkg.zip"
        with zipfile.ZipFile(zip_path, "w") as archive:
            for base, _dirs, files in os.walk(self.directory):
                for name in files:
                    full = Path(base) / name
                    archive.write(full, full.relative_to(self.directory).as_posix())
        code, out = self.cli(["check", "--rules", str(self.rules_path),
                              "--payload", str(self.directory), "--zip", str(zip_path)])
        self.assertEqual(code, 0, out)
        self.assertIn("WINDOWS PAYLOAD CHECK: PASS", out)

    def test_msi_membership_missing_file_blocks(self) -> None:
        # The fixtures carry the directory column the reconstruction emits:
        # every row is payload-relative (or, for one row, the raw
        # "short|long" alias form a bare File table dump would hold), and
        # only the genuinely absent harvested file blocks. A nested path must
        # resolve -- it is no longer compared against a bare name.
        records = payload.inventory(self.directory)[0]
        rows = []
        for index, record in enumerate(records):
            if record["path"] == "AI/LICENSE":
                continue  # the MSI is missing this harvested file
            if record["path"] == "RetouchStudio.dll":
                rows.append("ge7re0us.dll|RetouchStudio.dll\t%d\tfile%d"
                            % (record["bytes"], index))
            else:
                rows.append("%s\t%d\tfile%d"
                            % (record["path"], record["bytes"], index))
        msi = self.root / "msi.tsv"
        msi.write_text("\n".join(rows) + "\n", encoding="utf-8")
        code, out = self.cli(["check", "--rules", str(self.rules_path),
                              "--payload", str(self.directory), "--msi-paths", str(msi)])
        self.assertEqual(code, 1)
        self.assertRegex(out, r"BLOCK\s+msi-missing-file\s+AI/LICENSE\b")
        # the alias row resolved onto the payload file: matched rows are
        # never printed, so the name appears in no finding at all
        self.assertNotIn("msi-extra-file", out)
        self.assertNotIn("RetouchStudio.dll", out)

    def test_msi_malformed_filename_fails_closed(self) -> None:
        # A long half holding a path contradicts the Filename data type; the
        # check aborts with the reader error (rc 2) rather than comparing a
        # guessed half.
        msi = self.root / "bad.tsv"
        msi.write_text("AI/onnxru~1.dll|AI/ghost.dll\t10\tfile1\n",
                       encoding="utf-8")
        code, _out = self.cli(["check", "--rules", str(self.rules_path),
                               "--payload", str(self.directory),
                               "--msi-paths", str(msi)])
        self.assertEqual(code, 2)

    def test_msi_duplicate_path_blocks(self) -> None:
        # The 629-into-618 collapse class: an inventory row that repeats a
        # path is a refusal (duplicate-msi-path), never a silent overwrite.
        records = payload.inventory(self.directory)[0]
        rows = ["%s\t%d\tfile%d" % (r["path"], r["bytes"], index)
                for index, r in enumerate(records)]
        duplicate = next(r for r in records if r["path"] == "AI/LICENSE")
        rows.append("AI/LICENSE\t%d\tdup\n" % duplicate["bytes"])
        msi = self.root / "dupe.tsv"
        msi.write_text("\n".join(rows) + "\n", encoding="utf-8")
        code, out = self.cli(["check", "--rules", str(self.rules_path),
                              "--payload", str(self.directory),
                              "--msi-paths", str(msi)])
        self.assertEqual(code, 1)
        self.assertRegex(out, r"BLOCK\s+duplicate-msi-path\s+AI/LICENSE\b")
        self.assertIn("WINDOWS PAYLOAD CHECK: FAIL", out)

    def test_msi_membership_extra_row_blocks(self) -> None:
        """A heat harvest that carries a file the payload does not have is the other
        half of the ZIP/MSI parity assertion. The extra row arrives in the spec's
        directory-prefixed "short|long" form, so the reported path must be the
        resolved long name under its directory -- never the 8.3 alias half."""
        msi = self.root / "msi.tsv"
        records = payload.inventory(self.directory)[0]
        rows = ["%s\t%d\tfile%d" % (r["path"], r["bytes"], index)
                for index, r in enumerate(records)]
        rows.append("pl/sw4stfr0.dll|swift-frontend.dll\t4242\tfileX")
        msi.write_text("\n".join(rows) + "\n", encoding="utf-8")
        code, out = self.cli(["check", "--rules", str(self.rules_path),
                              "--payload", str(self.directory), "--msi-paths", str(msi)])
        self.assertEqual(code, 1)
        self.assertIn("msi-extra-file", out)
        self.assertIn("pl/swift-frontend.dll", out)
        self.assertNotIn("sw4stfr0", out)

    def test_select_command_writes_provenance(self) -> None:
        toolchain = self.root / "tc"
        toolchain.mkdir()
        write_image(toolchain, "swiftCRT.dll")
        provenance = self.root / "prov.tsv"
        write_image(self.directory, "studioscore_core.dll", imports=["swiftCRT.dll"])
        code, out = self.cli(["select", "--rules", str(self.rules_path),
                              "--dest", str(self.directory), "--source", str(toolchain),
                              "--root", "studioscore_core.dll",
                              "--provenance", str(provenance)])
        self.assertEqual(code, 0, out)
        self.assertIn("SWIFT RUNTIME SELECTION: PASS", out)
        self.assertIn("swiftCRT.dll", provenance.read_text(encoding="utf-8"))

    def test_select_command_fails_on_unresolved_import(self) -> None:
        toolchain = self.root / "tc"
        toolchain.mkdir()
        write_image(toolchain, "swiftCRT.dll", imports=["ghost.dll"])
        write_image(self.directory, "studioscore_core.dll", imports=["swiftCRT.dll"])
        code, out = self.cli(["select", "--rules", str(self.rules_path),
                              "--dest", str(self.directory), "--source", str(toolchain),
                              "--root", "studioscore_core.dll"])
        self.assertEqual(code, 1)
        self.assertIn("UNRESOLVED swiftCRT.dll imports ghost.dll", out)

    def test_missing_payload_directory_exits_two(self) -> None:
        code, _ = self.cli(["check", "--rules", str(self.rules_path),
                            "--payload", str(self.root / "absent")])
        self.assertEqual(code, 2)

    def test_missing_rules_file_exits_two(self) -> None:
        code, _ = self.cli(["check", "--rules", str(self.root / "nope.json"),
                            "--payload", str(self.directory)])
        self.assertEqual(code, 2)


class AuditCommandTests(FixtureCase):
    def write_zip_style(self, name: str, rows: list[tuple[str, int]]) -> Path:
        path = self.root / name
        lines = ["bytes\tsha256\tpath"]
        for rel, size in rows:
            lines.append("%d\t%s\t%s" % (size, hashlib.sha256(b"z" * size).hexdigest(), rel))
        path.write_text("\n".join(lines) + "\n", encoding="utf-8")
        return path

    def test_audit_flags_the_recorded_defect_classes(self) -> None:
        path = self.write_zip_style("census.tsv", [
            ("RetouchStudio.exe", 64),
            ("onnxruntime_providers_azure.lib", 128),
            ("AI/onnxruntime_providers_azure.lib", 128),
            ("SwiftSyntax.dll", 96),
            ("RetouchStudio.pdb", 48),
        ])
        report = self.root / "audit.json"
        code, out = self.cli(["audit", "--rules", str(self.rules_path),
                              "--manifest", str(path), "--report", str(report)])
        self.assertEqual(code, 1)
        self.assertIn("denied-extension", out)
        self.assertIn("refused-name", out)
        data = json.loads(report.read_text(encoding="utf-8"))
        self.assertEqual(data["byRule"]["denied-extension"], 3)
        self.assertEqual(data["byRule"]["refused-name"], 1)
        self.assertEqual(data["files"], 5)
        self.assertTrue(any("import closure was not verified" in line
                            for line in data["limitations"]))

    def test_audit_compares_two_recorded_manifests(self) -> None:
        left = self.write_zip_style("zip.tsv", [("a.dll", 16), ("b.dll", 32)])
        right = self.root / "msi.tsv"
        right.write_text("a.dll\t16\tfile1\nc.dll\t64\tfile2\n", encoding="utf-8")
        report = self.root / "cmp.json"
        code, out = self.cli(["audit", "--rules", str(self.rules_path),
                              "--manifest", str(left), "--compare", str(right),
                              "--report", str(report)])
        self.assertIn("only-in-left=1 only-in-right=1", out)
        data = json.loads(report.read_text(encoding="utf-8"))
        self.assertEqual(data["comparison"]["onlyInLeft"], ["b.dll"])
        self.assertEqual(data["comparison"]["onlyInRight"], ["c.dll"])
        self.assertEqual(code, 1)

    def test_audit_of_a_live_layout_with_extracted_bytes(self) -> None:
        extracted = self.root / "extracted"
        shutil.copytree(self.directory, extracted)
        rows = payload.inventory(extracted)[0]
        manifest = self.root / "live.tsv"
        manifest.write_text("".join("%d\t%s\t%s\n" % (r["bytes"], r["sha256"], r["path"])
                                    for r in rows), encoding="utf-8")
        code, out = self.cli(["audit", "--rules", str(self.rules_path),
                              "--manifest", str(manifest),
                              "--extracted", str(extracted), "--version", "1.0.0-ci"])
        self.assertEqual(code, 0, out)
        self.assertIn("WINDOWS PAYLOAD AUDIT: PASS", out)


VENDORED_NOTICES = ("dotnet-LICENSE.txt", "dotnet-ThirdPartyNotices.txt",
                   "swift-LICENSE.txt", "foundation-LICENSE.txt")

# Same-length, token-preserving rewordings for the two notices the build copies from a
# committed repo path into the payload root under a different name (LICENSE -> LICENSE.txt,
# Windows/THIRD_PARTY_NOTICES.txt -> NOTICES.txt). Issue #157 acceptance F-1/F-2 measured that
# exactly this shape shipped untouched while those two entries carried no digest.
ROOT_COPY_REWORDINGS = {
    "LICENSE.txt": (b"OF MERCHANTABILITY,", b"OF MerchantAbility,"),
    "NOTICES.txt": (b"SHA-256 verified", b"SHA-256 checked "),
}

# Same-length, token-preserving rewordings, one per vendored text. Each keeps the
# file's byte length, its UTF-8 validity and every `mustContain` token intact, so
# the pre-existing notice dimensions stay blind to it: this is the shape of drift
# a floor and a token list cannot see (issue #157 witnesses W1 and W2).
LENGTH_NEUTRAL_REWORDINGS = {
    "dotnet-LICENSE.txt": (b"OF MERCHANTABILITY,", b"OF MerchantAbility,"),
    "dotnet-ThirdPartyNotices.txt": (b"Copyright (c) .NET Foundation",
                                    b"Copyright (c) Vendor Holdings"),
    "swift-LICENSE.txt": (b"[name of copyright owner]", b"[name of trademark owner]"),
    "foundation-LICENSE.txt": (b"[name of copyright owner]", b"[name of trademark owner]"),
}


class VendoredLicenceDigestTests(unittest.TestCase):
    """The shipped-byte promise is a check, not a sentence (issue #157).

    Windows/THIRD_PARTY_NOTICES.txt states twice that the four texts under
    `Windows/notices/` were SHA-256 verified against their upstream tags. The
    digests were committed, but only inside the `seam` prose of the rule table and
    the `upstream` string of the build script, and nothing read them: the suite
    compared each vendored text's byte *length* and its licence tokens, so
    `Copyright (c) .NET Foundation` could become `Copyright (c) Vendor Holdings` --
    same length, same tokens -- and every leg stayed green while the shipped
    attribution went false. These rows make that claim machine-checked in both
    directions and keep the prose and the field from drifting apart.

    The table-side rows here catch a tampered vendored text. The payload-side rows
    in VendoredDigestGateTests catch a payload copy that differs from the pin,
    which is what the build itself enforces through R2.
    """

    repo_root = Path(HERE).parent
    notices_dir = Path(HERE).parent / "Windows" / "notices"

    def setUp(self) -> None:
        self.root = Path(tempfile.mkdtemp(prefix="rspay-"))
        self.addCleanup(shutil.rmtree, self.root, ignore_errors=True)
        self.committed = json.loads(RULES_PATH.read_text(encoding="utf-8"))

    def write(self, data: dict) -> Path:
        path = self.root / "rules.json"
        path.write_text(json.dumps(data), encoding="utf-8")
        return path

    def pinned_entries(self, data=None) -> list:
        table = self.committed if data is None else data
        return [entry for entry in table["notices"] if entry.get("source")]

    def vendored_entries(self, data=None) -> list:
        """Pinned notices whose source is one of the files under `Windows/notices/`."""
        return [entry for entry in self.pinned_entries(data)
                if str(entry["source"]).startswith("Windows/notices/")]

    def repo_root_entries(self, data=None) -> list:
        """Pinned notices whose source is a repo file the build renames into the payload."""
        return [entry for entry in self.pinned_entries(data)
                if not str(entry["source"]).startswith("Windows/notices/")]

    def test_every_vendored_text_is_pinned_in_the_rule_table(self) -> None:
        shipped = sorted(path.name for path in self.notices_dir.iterdir()
                         if path.is_file())
        pinned = sorted(Path(entry["source"]).name
                        for entry in self.vendored_entries())
        # Both directions: a vendored text nobody pins, and a pin whose file is no
        # longer in the tree. The directory holds exactly the four upstream texts
        # the attribution index ships, so an unlisted fifth file is also a finding.
        self.assertEqual(shipped, pinned)
        self.assertEqual(len(shipped), 4)
        # The remaining pins are the repo files the build copies under a new name.
        # Naming them here keeps "the table pins everything it copies" a claim this row
        # can falsify in both directions instead of a sentence in the seam prose.
        self.assertEqual(sorted(entry["source"] for entry in self.repo_root_entries()),
                         ["LICENSE", "Windows/THIRD_PARTY_NOTICES.txt"])

    def test_each_pinned_digest_is_the_hash_of_the_committed_bytes(self) -> None:
        for entry in self.pinned_entries():
            source = self.repo_root / entry["source"]
            with self.subTest(path=entry["path"]):
                self.assertTrue(source.is_file(), entry["source"])
                if entry["source"].startswith("Windows/notices/"):
                    # A vendored text keeps its file name into the payload root.
                    self.assertEqual(entry["path"], source.name)
                else:
                    # The two repo-root copies are deliberately renamed by the build,
                    # so the leaf spelling differs and the pairing is pinned against
                    # the build script itself by the row below.
                    self.assertNotEqual(entry["path"], source.name)
                data = source.read_bytes()
                self.assertEqual(entry["sha256"], hashlib.sha256(data).hexdigest())
                # The floor is the measured size of the same bytes, so a length
                # change and a content change are both refused, not just one.
                self.assertEqual(entry["minBytes"], len(data))

    def test_the_pinned_digest_is_a_full_sha256(self) -> None:
        for entry in self.pinned_entries():
            with self.subTest(path=entry["path"]):
                self.assertTrue(payload._looks_like_digest(entry["sha256"]),
                                entry["sha256"])

    def test_the_seam_prose_agrees_with_the_pinned_field(self) -> None:
        # The prose is what a human reads and the field is what the gate checks;
        # the two naming different digests would be the same false assurance this
        # issue is about, so neither may move without the other.
        for entry in self.pinned_entries():
            with self.subTest(path=entry["path"]):
                self.assertIn(entry["sha256"], entry["seam"])
                self.assertIn(entry["source"], entry["seam"])

    def test_the_build_script_literals_agree_with_the_pinned_field(self) -> None:
        # Tools/build-windows.ps1 now verifies each copy against the table's field, and
        # it still prints the digest it carries in its own `upstream`/`origin` string.
        # That printed half is what this row guards: a report line naming a digest the
        # table does not pin would be the same false assurance issue #157 was raised
        # against, just moved into a log. The script cannot be executed on this host
        # (pwsh here is a Linux binary), so the throw itself is proven by the ordering
        # row below and, in the hosted tier, by the Windows App leg.
        script = (self.repo_root / "Tools" / "build-windows.ps1").read_text(
            encoding="utf-8")
        for entry in self.pinned_entries():
            with self.subTest(path=entry["path"]):
                self.assertIn(entry["sha256"], script)

    def test_the_two_repo_root_copies_are_pinned_too(self) -> None:
        # Issue #157 is about a byte-for-byte promise nothing hashes, and the build makes
        # that promise for the app's own licence and the attribution index too. Both
        # sources are committed repo files, so unlike the two ONNX texts there is no
        # version of this gap that has to stay open for want of an offline digest.
        by_path = {entry["path"]: entry for entry in self.committed["notices"]}
        for leaf, source in (("LICENSE.txt", "LICENSE"),
                             ("NOTICES.txt", "Windows/THIRD_PARTY_NOTICES.txt")):
            with self.subTest(path=leaf):
                entry = by_path[leaf]
                self.assertEqual(entry["source"], source)
                self.assertTrue(payload._looks_like_digest(entry["sha256"]),
                                entry["sha256"])
                self.assertEqual(entry["sha256"],
                                 hashlib.sha256((self.repo_root / source)
                                                .read_bytes()).hexdigest())
                self.assertEqual(entry["minBytes"],
                                 (self.repo_root / source).stat().st_size)

    def test_the_build_script_names_the_same_source_leaf_pairs_as_the_table(self) -> None:
        # The build script is the only thing that puts these bytes into the payload, so its
        # copy table -- not the seam prose -- is the real scope of the promise. Every
        # `@{ source = (Join-Path $root 'X'); leaf = 'Y' }` entry must be a pinned notice
        # naming that source, and no pinned notice may quietly lose its copy step.
        script = (self.repo_root / "Tools" / "build-windows.ps1").read_text(
            encoding="utf-8")
        pairs = re.findall(r"Join-Path \$root '([^']+)'\)\s*;\s*leaf = '([^']+)'", script)
        self.assertEqual(len(pairs), 6, pairs)
        self.assertEqual(set(pairs), {(entry["source"], entry["path"])
                                      for entry in self.pinned_entries()})

    def test_the_build_script_hashes_each_copied_source_before_copying_it(self) -> None:
        # The copy step has to consume the field, not quote it: printing a digest that is
        # never compared is the exact shape issue #157 describes. This is a text check --
        # pwsh on this host is a Linux binary, so the statement itself is NOT VERIFIED
        # here and the throw firing on a real payload is the Windows App leg's evidence.
        # What this row does prove, and what a relocated or deleted guard would not:
        # the lookup reads the table, the comparison hashes the source, a mismatch throws,
        # and both copy loops verify before they copy.
        script = (self.repo_root / "Tools" / "build-windows.ps1").read_text(
            encoding="utf-8")
        definition = script.index("function Assert-RulePinnedSource(")
        body = script[definition:script.index("\n}", definition)]
        for needle in ("$payloadRuleTable.notices", "Get-FileHash", "-Algorithm SHA256",
                       "ToLowerInvariant", "throw"):
            self.assertIn(needle, body, needle)
        # The comparison must guard a refusal, not just sit beside one: an armed
        # condition with no throw, or a throw that no longer follows it, is the same
        # print-instead-of-assert shape issue #157 was raised against.
        comparison = body.index("if ($actual -ne $pinned.ToLowerInvariant()) {")
        following = body[comparison:].splitlines()
        self.assertTrue(following[1].strip().startswith("throw"),
                        "the digest comparison guards nothing: %r" % following[1])
        calls = [m.start() for m in re.finditer(r"= Assert-RulePinnedSource \$", script)]
        self.assertEqual(len(calls), 2, calls)
        self.assertLess(definition, min(calls))
        for opener, closer, label in (
                ("foreach ($licence in @(", "    # The Swift runtime", "repo-root licence pair"),
                ("foreach ($notice in $vendoredNotices)", "    foreach ($probe in @(",
                "vendored texts")):
            loop = script[script.index(opener):script.index(closer)]
            with self.subTest(loop=label):
                self.assertIn("Assert-RulePinnedSource", loop, label)
                self.assertLess(loop.index("Assert-RulePinnedSource"),
                                loop.index("Copy-Item"),
                                "%s verifies the digest only after Copy-Item" % label)

    def _digest_function_body(self) -> str:
        """The whole Assert-RulePinnedSource definition, from signature to its own brace."""
        script = (self.repo_root / "Tools" / "build-windows.ps1").read_text(encoding="utf-8")
        definition = script.index("function Assert-RulePinnedSource(")
        return script[definition:script.index("\n}", definition)]

    def _licence_loops(self):
        """The two copy loops that put a committed licence text into the payload root."""
        script = (self.repo_root / "Tools" / "build-windows.ps1").read_text(encoding="utf-8")
        for opener, closer, label in (
                ("foreach ($licence in @(", "    # The Swift runtime", "repo-root licence pair"),
                ("foreach ($notice in $vendoredNotices)", "    foreach ($probe in @(",
                 "vendored texts")):
            yield label, script[script.index(opener):script.index(closer)]

    def test_the_digest_gate_distinguishes_a_tool_failure_from_a_mismatch(self) -> None:
        # A host whose Get-FileHash cannot run must not reach the "copied byte for byte"
        # line. Three separate refusals are required before any copy: no pin, a pin that
        # is not a digest, and a digest the tool did not produce. Ordering is the point --
        # an empty `$actual` tested after the comparison reports a tool failure as a
        # licence mismatch, which is a different accusation and a worse one. pwsh is a
        # Linux binary on this host, so this row is LOCAL STRUCTURAL ONLY: it reads the
        # text the Windows leg executes and does NOT RUN it.
        body = self._digest_function_body()
        # Each refusal is asserted as an exact condition line, not as a substring: the
        # battery round found that a substring needle lets `... -and $false` disarm the
        # guard while every needle still matches, which is the print-instead-of-assert
        # shape issue #157 was raised against, reproduced inside the witness itself.
        for line, label in (
                ("    if ($pinned -notmatch '^[0-9a-fA-F]{64}$') {", "pin shape"),
                ("    if (-not $actual) {", "empty digest"),
                ("    if ($actual -ne $pinned.ToLowerInvariant()) {", "digest mismatch")):
            with self.subTest(guard=label):
                self.assertEqual(body.count(line), 1, label)
        for disarm in (" -and $false", " -and $true", "-and (-not $"):
            self.assertNotIn(disarm, body, "disarmed condition %r" % disarm)
        shape = body.index("    if ($pinned -notmatch '^[0-9a-fA-F]{64}$') {")
        empty = body.index("    if (-not $actual) {")
        comparison = body.index("    if ($actual -ne $pinned.ToLowerInvariant()) {")
        self.assertLess(shape, comparison, "the pin-shape guard runs after the comparison")
        self.assertLess(empty, comparison, "the empty-digest guard runs after the comparison")
        for marker, label in ((shape, "pin shape"), (empty, "empty digest")):
            line = body[marker:].splitlines()[1]
            with self.subTest(guard=label):
                self.assertTrue(line.strip().startswith("throw"),
                                "guard %s guards nothing: %r" % (label, line))

    def test_the_hashing_and_copy_of_a_licence_are_explicitly_terminating(self) -> None:
        # $ErrorActionPreference = 'Stop' at the top of the script is the reason any of
        # this throws at all, and a preference is a caller-editable thing. The digest and
        # the two licence copies therefore state their own error action, and this row
        # refuses a copy or a hash in the licence path that would inherit it instead.
        body = self._digest_function_body()
        self.assertIn("Get-FileHash -Path $Source -Algorithm SHA256 -ErrorAction Stop", body)
        for label, loop in self._licence_loops():
            copies = [line for line in loop.splitlines()
                      if line.strip().startswith("Copy-Item ")]
            with self.subTest(loop=label):
                self.assertEqual(len(copies), 1, copies)
                self.assertIn("-ErrorAction Stop", copies[0],
                              "%s copies under an inherited preference only" % label)

    def test_the_licence_gate_contains_no_error_swallowing_shape(self) -> None:
        # The mutation the acceptance round had to reason about rather than observe: a
        # `2>$null` or a SilentlyContinue anywhere between the digest lookup and the copy
        # turns "the attestation could not be produced" into a green log line. Nothing in
        # the shipped script needs that, so the shape is refused here instead of trusted.
        regions = [("digest function", self._digest_function_body())]
        regions += [("copy loop: " + label, loop) for label, loop in self._licence_loops()]
        for label, text in regions:
            with self.subTest(region=label):
                for shape in ("2>", "-ErrorAction SilentlyContinue", "-ErrorAction Ignore",
                              "-ErrorAction Continue"):
                    self.assertNotIn(shape, text, "%s in %s" % (shape, label))

    def test_each_pinned_digest_carries_a_regeneration_command(self) -> None:
        # A pin nobody can recompute is an authority claim, and the review round could not
        # check the vendored digests for exactly that reason. Each pinned entry names the
        # command and the command names that entry's own source, so a recipe cannot point
        # at a different file than the digest it justifies. The suite recomputes the digest
        # itself rather than shelling out: `shasum` exists on the macOS hosts and the
        # GitHub runners but is not guaranteed on every Linux image, and a test that could
        # pass by skipping the check is the thing this issue is about.
        for entry in self.pinned_entries():
            with self.subTest(path=entry["path"]):
                command = entry.get("regenerate")
                self.assertTrue(command, "no regeneration command for %s" % entry["path"])
                self.assertTrue(command.startswith("shasum -a 256 "), command)
                self.assertIn(entry["source"], command, command)
                # The command names the field it must reproduce without repeating the
                # digest: a second copy of the pin in the prose would be a second
                # authority to keep in step, which is the drift this issue is about.
                self.assertIn("sha256", command, command)

    def test_a_source_without_a_pinned_digest_is_refused(self) -> None:
        # Negative 3: deleting the field rather than changing it must fail closed.
        data = json.loads(RULES_PATH.read_text(encoding="utf-8"))
        entry = self.pinned_entries(data)[0]
        del entry["sha256"]
        with self.assertRaises(payload.RuleError) as caught:
            payload.load_rules(self.write(data))
        self.assertIn("without a sha256", str(caught.exception))

    def test_a_null_pinned_digest_is_refused(self) -> None:
        data = json.loads(RULES_PATH.read_text(encoding="utf-8"))
        self.pinned_entries(data)[0]["sha256"] = None
        with self.assertRaises(payload.RuleError):
            payload.load_rules(self.write(data))

    def test_an_empty_pinned_digest_is_refused(self) -> None:
        data = json.loads(RULES_PATH.read_text(encoding="utf-8"))
        self.pinned_entries(data)[0]["sha256"] = ""
        with self.assertRaises(payload.RuleError) as caught:
            payload.load_rules(self.write(data))
        self.assertIn("64 hexadecimal", str(caught.exception))

    def test_a_truncated_pinned_digest_is_refused(self) -> None:
        data = json.loads(RULES_PATH.read_text(encoding="utf-8"))
        entry = self.pinned_entries(data)[0]
        entry["sha256"] = entry["sha256"][:63]
        with self.assertRaises(payload.RuleError):
            payload.load_rules(self.write(data))

    def test_a_non_hexadecimal_pinned_digest_is_refused(self) -> None:
        data = json.loads(RULES_PATH.read_text(encoding="utf-8"))
        entry = self.pinned_entries(data)[0]
        entry["sha256"] = "z" * 64
        with self.assertRaises(payload.RuleError):
            payload.load_rules(self.write(data))

    def test_a_source_escaping_the_repository_is_refused(self) -> None:
        for spelling in ("../LICENSE", "/etc/passwd", "Windows\\notices\\x.txt", ""):
            data = json.loads(RULES_PATH.read_text(encoding="utf-8"))
            entry = self.pinned_entries(data)[0]
            entry["source"] = spelling
            with self.subTest(source=spelling):
                with self.assertRaises(payload.RuleError) as caught:
                    payload.load_rules(self.write(data))
                self.assertIn("repository-relative path", str(caught.exception))

    def test_a_pinned_digest_may_stay_without_a_source(self) -> None:
        # A payload-side pin needs no repo file: the ONNX texts arrive from a
        # nupkg, so an entry that pins only the shipped bytes must keep loading.
        data = json.loads(RULES_PATH.read_text(encoding="utf-8"))
        entry = next(n for n in data["notices"] if n["path"] == "AI/LICENSE")
        entry["sha256"] = "a" * 64
        rules = payload.load_rules(self.write(data))
        self.assertEqual([n for n in rules["notices"] if n["path"] == "AI/LICENSE"][0]
                         ["sha256"], "a" * 64)

    def test_an_unpinned_notice_still_loads(self) -> None:
        # The fixture table most of this file runs on carries one synthetic notice
        # with neither field; making the digest unconditionally required would
        # have broken every fixture row instead of only the vendored ones.
        data = json.loads(RULES_PATH.read_text(encoding="utf-8"))
        data["notices"] = [{"path": "AI/LICENSE", "minBytes": 32,
                            "mustContain": ["Permission is hereby granted"],
                            "seam": "fixture"}]
        rules = payload.load_rules(self.write(data))
        self.assertEqual(len(rules["notices"]), 1)


class VendoredDigestGateTests(CommittedTableAgreementTests):
    """R2 refuses a payload copy whose bytes differ from the pinned digest.

    Inherited rows re-run here on purpose: the payload this class builds mirrors
    `Windows/notices/` byte for byte, so the same fixture that proves the pin
    matches a correct build is the fixture a length-neutral rewrite must break.
    The class adds the witness issue #157 asked for -- a tampered vendored text is
    now a red leg -- and the counterfactual that shows the pre-existing notice
    dimensions were blind to it.
    """

    def test_the_byte_for_byte_copy_passes_the_pinned_digest(self) -> None:
        report = self.check()
        self.assertEqual(self.blocked(report, "notice-digest"), [])
        self.assertEqual([limitation for limitation in report["limitations"]
                          if "was not compared" in limitation], [])
        self.assertEqual(report["verdict"], "PASS", json.dumps(report["blocking"], indent=1))

    def test_a_length_neutral_rewording_of_a_vendored_copy_blocks(self) -> None:
        for leaf in VENDORED_NOTICES:
            old, new = LENGTH_NEUTRAL_REWORDINGS[leaf]
            self.assertEqual(len(old), len(new), leaf)
            target = self.directory / leaf
            original = target.read_bytes()
            self.assertIn(old, original, leaf)
            tampered = original.replace(old, new, 1)
            self.assertNotEqual(tampered, original, leaf)
            self.assertEqual(len(tampered), len(original), leaf)
            with self.subTest(path=leaf):
                target.write_bytes(tampered)
                report = self.check()
                self.assertEqual(self.blocked(report, "notice-digest"), [leaf])
                # The blindness proof: the same bytes satisfy the floor and every
                # licence token, so nothing that existed before this change could
                # have seen them.
                self.assertEqual(self.blocked(report, "notice-too-small"), [])
                self.assertEqual(self.blocked(report, "notice-content"), [])
                self.assertEqual(self.blocked(report, "notice-missing"), [])
                self.assertEqual(report["verdict"], "FAIL")
                target.write_bytes(original)

    def test_a_length_neutral_rewording_of_a_repo_root_copy_blocks(self) -> None:
        # The witness issue #157 acceptance recorded as NOT DETECTED at the previous head:
        # one letter changed in the shipped attribution index, same byte count, every
        # `mustContain` token intact, floor satisfied -- and the copy of the app's own MIT
        # text in the same shape. Both are pinned now, so R2 refuses them by digest.
        for leaf in sorted(ROOT_COPY_REWORDINGS):
            old, new = ROOT_COPY_REWORDINGS[leaf]
            self.assertEqual(len(old), len(new), leaf)
            target = self.directory / leaf
            original = target.read_bytes()
            self.assertIn(old, original, leaf)
            tampered = original.replace(old, new, 1)
            self.assertNotEqual(tampered, original, leaf)
            self.assertEqual(len(tampered), len(original), leaf)
            with self.subTest(path=leaf):
                target.write_bytes(tampered)
                report = self.check()
                self.assertEqual(self.blocked(report, "notice-digest"), [leaf])
                self.assertEqual(self.blocked(report, "notice-too-small"), [])
                self.assertEqual(self.blocked(report, "notice-content"), [])
                self.assertEqual(self.blocked(report, "notice-missing"), [])
                self.assertEqual(report["verdict"], "FAIL")
                target.write_bytes(original)

    def test_the_digest_block_survives_the_checks_it_short_circuits(self) -> None:
        # Removing the pinned field must return the same tampered bytes to a silent
        # pass, which is what ties the new block to the specific defect rather than
        # to the fixture: without the field, the byte-for-byte claim is unchecked.
        leaf = "dotnet-LICENSE.txt"
        old, new = LENGTH_NEUTRAL_REWORDINGS[leaf]
        target = self.directory / leaf
        tampered = target.read_bytes().replace(old, new, 1)
        self.assertEqual(len(tampered), target.stat().st_size)
        target.write_bytes(tampered)
        unpinned = dict(self.rules)
        unpinned["notices"] = [{key: value for key, value in entry.items()
                                if key != "sha256"} for entry in self.rules["notices"]]
        self.rules = unpinned
        report = self.check()
        self.assertEqual(self.blocked(report, "notice-digest"), [])
        self.assertEqual(self.blocked(report, "notice-too-small"), [])
        self.assertEqual(self.blocked(report, "notice-content"), [])

    def test_an_uppercase_spelling_of_the_pinned_digest_still_passes(self) -> None:
        # Hex case is presentation, not content: a pin written in upper case must
        # not fail a correct payload.
        data = json.loads(self.rules_path.read_text(encoding="utf-8"))
        for entry in data["notices"]:
            if entry.get("sha256"):
                entry["sha256"] = entry["sha256"].upper()
        self.rules_path.write_text(json.dumps(data), encoding="utf-8")
        self.rules = payload.load_rules(self.rules_path)
        report = self.check()
        self.assertEqual(self.blocked(report, "notice-digest"), [])
        self.assertEqual(report["verdict"], "PASS", json.dumps(report["blocking"], indent=1))

    def test_a_pinned_notice_without_content_hashes_is_a_limitation(self) -> None:
        # A recorded census carries no hashes, and an absent hash is not a mismatch:
        # the run reports the comparison it could not make instead of inventing a
        # pass or a failure.
        records = [{"path": record["path"], "bytes": record["bytes"], "sha256": ""}
                   for record in payload.inventory(self.directory)[0]]
        report = payload.evaluate(records, self.rules)
        self.assertEqual(self.blocked(report, "notice-digest"), [])
        unnamed = [leaf for leaf in VENDORED_NOTICES
                   if not any(leaf in limitation for limitation in report["limitations"]
                              if "was not compared" in limitation)]
        self.assertEqual(unnamed, [], report["limitations"])

    def test_the_cli_reports_the_digest_block_and_refuses_the_payload(self) -> None:
        leaf = "dotnet-LICENSE.txt"
        old, new = LENGTH_NEUTRAL_REWORDINGS[leaf]
        target = self.directory / leaf
        target.write_bytes(target.read_bytes().replace(old, new, 1))
        code, out = self.cli(["check", "--rules", str(self.rules_path),
                              "--payload", str(self.directory)])
        self.assertEqual(code, 1, out)
        self.assertRegex(out, r"BLOCK\s+notice-digest\s+dotnet-LICENSE\.txt\b")
        self.assertIn("Windows/notices/dotnet-LICENSE.txt", out)
        self.assertNotIn("WINDOWS PAYLOAD CHECK: PASS", out)


if __name__ == "__main__":
    unittest.main(verbosity=2)
