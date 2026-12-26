#!/usr/bin/env python3
"""Select, verify and audit the Windows distributable payload from one rule table.

Why this exists
---------------
`Tools/build-windows.ps1` used to copy every DLL from the Swift toolchain's
runtime directories except a seven-name blocklist, then package the whole publish
folder with a `*` glob (`Tools/package-windows.ps1`) and a whole-directory
harvest (`heat dir`). The R17-T1 audit of the artifact that produced
(actions artifact 15239092856, run 46084962841, head 82b3b09f) measured 755
payload files / 499,257,409 bytes containing 77 Swift package-manager / Swift
Build / compiler modules (71,466,696 B), 6 `.lib` import libraries
(43,852,960 B, 8.8% of the package), 6 `.pdb` debug symbols (188,340 B) and an
`AI/` subtree that byte-for-byte repeats 195 root files (123,725,544 B).

Modes
-----
* `select` - copy the Swift toolchain payload into a directory by explicit rule:
  a curated runtime seed widened by the real PE import closure. Anything that is
  neither reachable, allowed, nor provided by Windows stops the build with the
  name that caused it.
* `check` - verify an assembled payload directory (optionally plus the built zip
  and an MSI file list), write the per-file SHA-256 manifest and a JSON report,
  and exit non-zero on any block-level violation. Missing or empty notices fail
  the build here: that is the fail-open copy loop closed.
* `audit` - run the same rule table over two recorded manifest files, which is
  how a historical artifact census is re-checked without the bytes.

Nothing in here needs Windows; only `select`'s file reads and `check`'s PE walk
depend on the machine that assembled the payload.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import stat
import sys
import zipfile
from pathlib import Path

HERE = os.path.dirname(os.path.abspath(__file__))
if HERE not in sys.path:
    sys.path.insert(0, HERE)

import winpe  # noqa: E402  (sibling module, loaded from this file's directory)

RULES_SCHEMA = "retouchstudio.windows-payload-rules/1"
MANIFEST_SCHEMA = "retouchstudio.windows-payload-manifest/1"
REPORT_SCHEMA = "retouchstudio.windows-payload-report/1"
PE_SUFFIXES = (".dll", ".exe")


class RuleError(Exception):
    """The rule table is missing, malformed or internally inconsistent."""


class Violation(Exception):
    """A single block-level packaging violation, carrying its own message."""


# `os.O_NOFOLLOW` and `os.O_CLOEXEC` are C-library extensions. CPython documents
# O_CLOEXEC under "the above constants are only available on Unix" and O_NOFOLLOW
# under "extensions and not present if they are not defined by the C library", so
# Windows CPython defines neither and naming them outright raised AttributeError
# while the arguments of os.open() were still being evaluated -- before any
# syscall, therefore for every call site. On the windows-app leg that killed
# sha256_of() inside inventory() and left 76 of the 113 packaging rule tests
# unexecuted (run 47008775072, attempts 1 and 2). Resolving the constants where
# they exist keeps the Unix open() flags byte-for-byte identical to before; the
# no-follow decision then no longer depends on a flag that only half the
# platforms have, because refuse_indirection() below makes it on every platform.
_O_NOFOLLOW = getattr(os, "O_NOFOLLOW", 0)
_O_CLOEXEC = getattr(os, "O_CLOEXEC", 0)

# Windows marks every reparse point -- symbolic link, junction, mount point -- with
# this attribute in lstat's st_file_attributes. S_ISLNK cannot see the others:
# CPython models a junction as a separate kind of object from a symlink (there is a
# dedicated os.path.isjunction(), and os.path.realpath only learned to resolve
# junctions in 3.8), so a fix that only tests S_ISLNK still follows a junction
# straight out of the payload.
_FILE_ATTRIBUTE_REPARSE_POINT = getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0x400)

# os.open() passes its flags to the C library, and on Windows the C library gives a
# descriptor a newline translation mode: _open() takes it from O_TEXT / O_BINARY when
# the caller names one and from a process-wide default when it does not. In text mode
# _read() folds each CRLF to LF while the descriptor is read, so hashing through
# os.open() + os.read() can digest fewer bytes than st_size reports -- a wrong manifest
# digest for exactly the payload entries whose bytes contain a CRLF pair, and no wrong
# digest anywhere else. Run 47028658007 measured that signature on the windows-app leg:
# eleven synthetic PE images matched their zip members and the three payload files the
# suite writes as text did not, while the reported payload total of 13061 bytes was the
# fixture's all-CRLF size (13056 bytes with LF endings), so the bytes on disk were the
# same CRLF bytes the zip had been built from. Naming O_BINARY, which POSIX does not
# define, makes the read mode explicit instead of inherited; the hashed-length test in
# sha256_of() below refuses to hide the symptom if a CRT ignores the flag.
_O_BINARY = getattr(os, "O_BINARY", 0)


def refuse_indirection(path: Path) -> None:
    """Refuse, before opening, any entry that is a link rather than itself.

    A manifest digest has to be the digest of the payload entry that the inventory
    named, never of whatever it points at. On Unix os.open() enforces that with
    O_NOFOLLOW; there is no such flag on Windows, so the same decision is made here
    from lstat(): a symbolic link by st_mode, and any reparse point -- junctions
    included -- by st_file_attributes, with the reparse tag named in the refusal.
    The post-open regular-file test in sha256_of() stays as the second half, so an
    entry swapped for a link between this lstat and the open is still caught by the
    descriptor's own type rather than hashed through.
    """
    info = os.lstat(path)
    if stat.S_ISLNK(info.st_mode):
        raise RuleError(f"payload entry is a symbolic link: {path}")
    if getattr(info, "st_file_attributes", 0) & _FILE_ATTRIBUTE_REPARSE_POINT:
        raise RuleError(
            "payload entry is a reparse point (tag 0x%08x): %s"
            % (getattr(info, "st_reparse_tag", 0), path)
        )


def sha256_of(path: Path) -> str:
    hasher = hashlib.sha256()
    hashed = 0
    refuse_indirection(path)
    descriptor = os.open(path, os.O_RDONLY | _O_BINARY | _O_NOFOLLOW | _O_CLOEXEC)
    try:
        info = os.fstat(descriptor)
        if not stat.S_ISREG(info.st_mode):
            raise RuleError(f"payload entry is not a regular file: {path}")
        expected = info.st_size
        while chunk := os.read(descriptor, 4 << 20):
            hasher.update(chunk)
            hashed += len(chunk)
    finally:
        os.close(descriptor)
    if hashed != expected:
        raise RuleError(
            f"payload entry reported {expected} bytes but yielded {hashed} while "
            f"being hashed: {path}"
        )
    return hasher.hexdigest()


def load_rules(path: Path) -> dict:
    try:
        rules = json.loads(Path(path).read_text(encoding="utf-8"))
    except OSError as error:
        raise RuleError(f"rule table cannot be read: {error}") from error
    except json.JSONDecodeError as error:
        raise RuleError(f"rule table is not valid JSON: {error}") from error
    if rules.get("schema") != RULES_SCHEMA:
        raise RuleError(
            f"rule table schema is {rules.get('schema')!r}, expected {RULES_SCHEMA!r}"
        )
    for key in (
        "seed", "refusedNames", "denyExtensions", "required", "notices",
        "locale", "topLevelDirs", "duplicates", "disclosure", "systemImports",
        "arch", "version", "runtimeVersion",
    ):
        if key not in rules:
            raise RuleError(f"rule table is missing required key {key!r}")
    # runtimeVersion is the machine-readable counterpart of the .NET version
    # claim in Windows/THIRD_PARTY_NOTICES.txt. A table that lost the block, or
    # the band it compares against, is a broken table: the claim would silently
    # stop being checked while the index kept asserting it.
    runtime = rules["runtimeVersion"]
    if not isinstance(runtime, dict):
        raise RuleError("runtimeVersion must be an object")
    if not isinstance(runtime.get("modules"), list):
        raise RuleError("runtimeVersion.modules must be a list of payload paths")
    if not str(runtime.get("band", "")).strip():
        raise RuleError("runtimeVersion.band is empty (the series the payload must carry)")
    if runtime.get("comparison", "file-version-prefix") != "file-version-prefix":
        raise RuleError(
            f"runtimeVersion.comparison {runtime.get('comparison')!r} is not supported; "
            "the runtime is never stamped with the packaged app version, so only the "
            "band-prefix comparison exists here"
        )
    rules["_refused"] = {name.lower() for name in rules["refusedNames"]}
    rules["_seed"] = [name for name in rules["seed"]]
    # A table that denies a name it also seeds or requires would silently drop a
    # shipped module, so the contradiction is a load error rather than a surprise
    # at packaging time.
    seeded = {name.lower() for name in rules["seed"]}
    required_names = {entry.rsplit("/", 1)[-1].lower() for entry in rules["required"]}
    notices = {entry["path"].rsplit("/", 1)[-1].lower() for entry in rules["notices"]}
    contradictions = sorted(rules["_refused"] & (seeded | required_names | notices))
    if contradictions:
        raise RuleError(
            "rule table denies names it also seeds or requires: " + ", ".join(contradictions)
        )
    # A notice may pin the exact bytes it expects. `source` names the committed
    # repo file the payload copy is made from and `sha256` is the digest of that
    # file, so R2 can refuse a payload whose bytes differ while keeping the same
    # length -- the one edit the `minBytes` floor and the `mustContain` tokens
    # cannot see. The pair is enforced at load time: a `source` with no usable
    # digest is a shipped-byte promise nothing checks, so the table is refused
    # rather than downgraded to prose, and a digest that is not 64 hex characters
    # cannot match anything.
    for entry in rules["notices"]:
        pinned = entry.get("sha256")
        if pinned is not None and not (
                isinstance(pinned, str) and _looks_like_digest(pinned)):
            raise RuleError(
                f"notice {entry['path']!r} pins a sha256 that is not 64 hexadecimal "
                f"characters: {pinned!r}"
            )
        source = entry.get("source")
        if source is not None:
            # The source is repo-relative by contract; the tests resolve it from
            # the repository root, so an escaping or absolute spelling would make
            # the pinned digest attest to a file outside the tree.
            if not isinstance(source, str) or not source or "\\" in source \
                    or source.startswith("/") or ".." in source.split("/"):
                raise RuleError(
                    f"notice {entry['path']!r} names a source that is not a "
                    f"repository-relative path: {source!r}"
                )
            if pinned is None:
                raise RuleError(
                    f"notice {entry['path']!r} names a vendored source {source!r} "
                    "without a sha256, so the byte-for-byte claim would be unchecked"
                )
    rules["_system"] = {name.lower() for name in rules["systemImports"]["names"]}
    rules["_system_prefixes"] = tuple(
        prefix.lower() for prefix in rules["systemImports"]["prefixes"]
    )
    rules["_deny_ext"] = {ext.lower(): why for ext, why in rules["denyExtensions"].items()}
    rules["_locales"] = set(rules["locale"]["dirs"])
    rules["_top_level_dirs"] = set(rules["topLevelDirs"])
    rules["_first_party"] = tuple(p.lower() for p in rules["disclosure"]["firstPartyPrefixes"])
    # R10 decides *which files it pattern-scans* from this part of the table, so every
    # part of that decision is settled here, while a wrong table is still a load error,
    # rather than at report time where the only remaining remedy is a printed sentence.
    disclosure = rules["disclosure"]
    # `_suffix()` returns "" for a leaf without a dot, so an "" entry in `blockExtensions`
    # would not mean "extension-less files" but "every name that has no extension" - the
    # very set R10 now handles explicitly, reached by a key that looks like an extension.
    # A "." entry would match nothing at all.  Both are refused so the empty suffix keeps
    # exactly one meaning.
    pseudo = sorted({ext for ext in disclosure["blockExtensions"]
                     if not str(ext).lstrip(".").strip()})
    if pseudo:
        raise RuleError(
            "disclosure.blockExtensions must not contain %s: an empty suffix is not an "
            "extension but 'type unknown'; use disclosure.scanExtensionless for that"
            % ", ".join(repr(ext) for ext in pseudo)
        )
    rules["_disclosure_extensions"] = {str(ext).lower() for ext in disclosure["blockExtensions"]}
    extensionless = disclosure.get("scanExtensionless", True)
    if not isinstance(extensionless, bool):
        raise RuleError(
            "disclosure.scanExtensionless must be a boolean, got %r"
            % type(extensionless).__name__
        )
    rules["_disclosure_extensionless"] = extensionless
    # The paths this table itself demands, so a mandated leaf can never fall out of the
    # scan for a naming reason.  `AI/LICENSE` is the only mandated payload file with no
    # extension, which is exactly why the extension filter cannot be the only selector.
    rules["_disclosure_mandated"] = frozenset(
        [entry["path"].lower() for entry in rules["notices"]]
        + [path.lower() for path in rules["required"]]
    )
    if "" in rules["_first_party"]:
        raise RuleError(
            "disclosure.firstPartyPrefixes must not contain an empty prefix: it would "
            "classify every scanned file as first-party and turn advisory third-party "
            "findings into build failures"
        )
    mismatched = sorted(prefix for prefix in disclosure["firstPartyPrefixes"]
                        if prefix != prefix.lower())
    if mismatched:
        raise RuleError(
            "disclosure.firstPartyPrefixes are matched against lowered paths, so %s could "
            "never match and would silently drop first-party blocking"
            % ", ".join(repr(prefix) for prefix in mismatched)
        )
    return rules


def is_system_import(name: str, rules: dict) -> bool:
    lowered = name.lower()
    return lowered in rules["_system"] or lowered.startswith(rules["_system_prefixes"])


# --------------------------------------------------------------------------- #
# payload inventory
# --------------------------------------------------------------------------- #

def inventory(root: Path) -> tuple[list[dict], list[dict]]:
    """Walk a payload directory into records, refusing symlinks and specials."""
    records: list[dict] = []
    problems: list[dict] = []
    if root.is_symlink():
        problems.append({"rule": "symlink-payload-root", "path": str(root),
                         "detail": "the payload root must be a real directory"})
        return records, problems
    for base, directories, files in os.walk(root, followlinks=False):
        directories.sort()
        for name in sorted(directories):
            path = Path(base) / name
            if path.is_symlink():
                problems.append({
                    "rule": "symlink", "path": _rel(root, path),
                    "detail": "directory symlinks are not distributable content",
                })
        for name in sorted(files):
            path = Path(base) / name
            relative = _rel(root, path)
            if path.is_symlink():
                problems.append({
                    "rule": "symlink", "path": relative,
                    "detail": "file symlinks are not distributable content",
                })
                continue
            mode = path.lstat().st_mode
            if not stat.S_ISREG(mode):
                problems.append({
                    "rule": "non-regular", "path": relative,
                    "detail": f"mode 0o{stat.S_IMODE(mode):o} is not a regular file",
                })
                continue
            records.append({
                "path": relative,
                "bytes": path.stat().st_size,
                "sha256": sha256_of(path),
                "abs": str(path),
            })
    return records, problems


def _rel(root: Path, path: Path) -> str:
    return path.relative_to(root).as_posix()


def read_manifest_file(path: Path, *, msi: bool = False) -> list[dict]:
    """Read a recorded manifest, accepting the layouts this project has used.

    * `path<TAB>bytes<TAB>sha256` - what `check --manifest-out` writes here;
    * `bytes<TAB>sha256<TAB>path` - the R17-T1 zip census;
    * `path<TAB>bytes<TAB>filekey` - the MSI File table dump. The third
      column of that layout is the File *key* (heat names it `fil...`),
      never a digest, so MSI rows carry no content hash and no digest
      comparison is possible from them. With `msi=True` the name column is
      additionally read as the Windows Installer Filename data type by
      `_msi_target_name`; the other readers keep their byte-identical
      behaviour without it.
    """
    rows: list[dict] = []
    with open(path, encoding="utf-8", newline="") as handle:
        for line in handle:
            line = line.rstrip("\n").rstrip("\r")
            if not line.strip() or line.startswith("#"):
                continue
            fields = line.split("\t")
            if len(fields) < 2:
                raise RuleError(f"manifest line is not tab separated: {line!r}")
            if not rows and _is_header(fields):
                continue  # a column-name header line, only ever the first row
            if fields[0].isdigit() and len(fields) >= 3 and _looks_like_digest(fields[1]):
                size, digest, name = int(fields[0]), fields[1], fields[2]
            elif fields[1].isdigit():
                name, size = fields[0], int(fields[1])
                digest = fields[2] if len(fields) > 2 and _looks_like_digest(fields[2]) else ""
            else:
                raise RuleError(f"manifest line has no byte count: {line!r}")
            if msi:
                name = _msi_target_name(name)
            rows.append({"path": name.replace("\\", "/"), "bytes": size,
                         "sha256": digest.lower()})
    return rows


def _msi_target_name(value: str) -> str:
    """Resolve an MSI File.FileName value to the installed file's name.

    The Filename data type is "short|long" -- the 8.3 short name first, the
    real long name after one vertical bar (Microsoft Learn, "Filename":
    "projec~1.txt|Project Status.txt"). WiX v3 writes exactly that pair:
    Compiler.cs:374 GetMsiFilenameValue returns "{0}|{1}" with the generated
    short name in {0}, stored into File.FileName at :6444. A name that is
    itself 8.3-valid is written bare, with no pipe. The data type forbids
    full-path syntax, so directories arrive only when a dump prefix-joins
    them onto the row; that prefix is kept, and the long half names the
    file. Malformed forms -- two or more pipes, an empty long half, or a
    separator inside the long half -- are refused instead of guessed.
    """
    head, sep, tail = value.partition("|")
    if not sep:
        return value
    if "|" in tail:
        raise RuleError(
            f"MSI Filename column holds more than one pipe: {value!r}")
    if not tail:
        raise RuleError(
            f"MSI Filename column has an empty long name: {value!r}")
    if "/" in tail or "\\" in tail or ":" in tail:
        raise RuleError(
            "MSI Filename long half is a path, but the data type allows no "
            f"full-path syntax: {value!r}")
    slash = max(head.rfind("/"), head.rfind("\\"))
    if slash >= 0:
        return head[:slash + 1] + tail
    return tail


def _looks_like_digest(value: str) -> bool:
    return len(value) == 64 and all(c in "0123456789abcdefABCDEF" for c in value)


HEADER_WORDS = {
    "path", "relpath", "relative", "name", "file", "filename", "bytes", "size",
    "sha256", "sha1", "digest", "hash", "filekey", "category",
}


def _is_header(fields: list[str]) -> bool:
    """True for a column-name row, in any of the orders the census used.

    The recorded files were written by different tools, so the header arrives as
    `path/bytes/sha256`, `bytes/sha256/path` or `path/bytes/filekey`. A row is a
    header only when every field is a known column word, which keeps a malformed
    data line from being skipped.
    """
    return bool(fields) and all(f.strip().lower() in HEADER_WORDS for f in fields)


# --------------------------------------------------------------------------- #
# rule evaluation - shared by check (live directory) and audit (recorded rows)
# --------------------------------------------------------------------------- #

def evaluate(records: list[dict], rules: dict, *, version: str = "",
             problems: list[dict] | None = None,
             allow_worker_dedupe: bool = False,
             digests_available: bool = True,
             pefile_reader=None) -> dict:
    """Apply every content rule to a payload inventory.

    `records` carry `path`, `bytes` and `sha256`. Content-dependent rules
    (notice text, PE headers, disclosure scan, import closure) need the bytes;
    when only a recorded manifest is available they degrade to the checks the
    columns allow, and `limitations` says exactly which ones were skipped.
    """
    violations: list[dict] = list(problems or [])
    limitations: list[str] = []

    def block(rule: str, path: str, detail: str) -> None:
        violations.append({"rule": rule, "path": path, "detail": detail,
                           "severity": "block"})

    def report(rule: str, path: str, detail: str) -> None:
        violations.append({"rule": rule, "path": path, "detail": detail,
                           "severity": "report"})

    by_path = {record["path"]: record for record in records}

    # R1 - every file the host and the worker load must be there and non-empty.
    for required in rules["required"]:
        record = by_path.get(required)
        if record is None:
            block("missing-required", required, "a required payload file is absent")
        elif record["bytes"] == 0:
            block("empty-file", required, "a required payload file is empty")

    # R2 - notices fail closed. A missing, empty or wrong-text notice stops the build for
    # every entry; a wrong-bytes one stops it for every entry the table pins. Six notices
    # are pinned -- the four vendored upstream texts and the two committed repo files the
    # build renames into the payload root (LICENSE.txt, NOTICES.txt) -- and
    # Tools/build-windows.ps1 hashes each of those six sources before it copies them, so
    # the byte-for-byte promise is checked twice rather than asserted in prose. The two
    # ONNX Runtime texts arrive from a nupkg with no committed blob to hash offline, so for
    # them only the floor and the tokens speak and a same-length rewrite still passes:
    # that is a recorded limitation of those two seams, not a claim this loop makes.
    # (Before the licence slices, the loop copied these files only "if (Test-Path $source)".)
    for notice in rules["notices"]:
        record = by_path.get(notice["path"])
        if record is None:
            block("notice-missing", notice["path"],
                  f"required notice is absent ({notice['seam']})")
            continue
        if record["bytes"] == 0:
            block("notice-empty", notice["path"], "required notice is empty")
            continue
        if record["bytes"] < notice["minBytes"]:
            block("notice-too-small", notice["path"],
                  f"{record['bytes']} bytes is below the {notice['minBytes']} byte floor")
            continue
        # The pinned digest is the only notice dimension that sees a same-length
        # edit: a reworded licensor or a retagged upstream keeps the floor and the
        # `mustContain` tokens intact, so the byte-for-byte claim would otherwise
        # pass on text that is not the vendored file.
        pinned = notice.get("sha256")
        if pinned is not None:
            actual = str(record.get("sha256") or "").lower()
            if actual:
                if actual != pinned.lower():
                    block("notice-digest", notice["path"],
                          f"the shipped bytes hash to {actual}, the rule table pins "
                          f"{pinned.lower()} "
                          f"(source {notice.get('source', 'not recorded')})")
                    continue
            else:
                limitations.append(
                    f"the sha256 pinned for {notice['path']} was not compared "
                    "(the input manifest carries no content hashes)")
        text = _read_text(record, pefile_reader)
        if text is None:
            limitations.append(
                f"notice text for {notice['path']} was not checked "
                "(the input manifest carries no file bytes)")
            continue
        for token in notice["mustContain"]:
            if token not in text:
                block("notice-content", notice["path"],
                      f"required notice does not contain {token!r}")

    # R3/R4 - denied extensions and refused names, whatever their directory.
    for record in records:
        suffix = _suffix(record["path"])
        if suffix in rules["_deny_ext"]:
            block("denied-extension", record["path"],
                  f"{rules['_deny_ext'][suffix]} has no place in a runnable payload")
        name = record["path"].rsplit("/", 1)[-1]
        if name.lower() in rules["_refused"]:
            block("refused-name", record["path"],
                  "Swift package-manager / Swift Build / compiler-side module")

    # R5 - directory layout: only AI/ and the locale satellites are allowed.
    for record in records:
        parts = record["path"].split("/")
        if len(parts) == 1:
            continue
        top = parts[0]
        if top == "AI":
            continue
        if top not in rules["_top_level_dirs"]:
            block("unexpected-dir", record["path"],
                  f"{top}/ is not an allowed top-level payload directory")
        elif top in rules["_locales"]:
            if len(parts) != 2:
                block("locale-nesting", record["path"],
                      "locale directories are flat")
            if not record["path"].endswith(rules["locale"]["onlySuffix"]):
                block("locale-content", record["path"],
                      "locale directories hold only *.resources.dll")
        elif len(parts) != 2:
            report("nested-dir", record["path"], "unexpected nesting")

    # R5b - the payload holds two apphosts and the crash-dump helper, named here.
    # A toolchain executable reaching the package is exactly the glob leak that
    # shipped 77 compiler modules once, so it is an explicit allow-list, not a
    # deny list.
    executables = rules.get("executables")
    if executables:
        allowed = {name.lower() for name in executables["allowedRoot"]}
        allowed_ai = {name.lower() for name in executables["allowedAi"]}
        for record in records:
            if _suffix(record["path"]) != ".exe":
                continue
            name = record["path"].rsplit("/", 1)[-1]
            directory = record["path"].rsplit("/", 1)[0] if "/" in record["path"] else ""
            if directory == "AI":
                if name.lower() not in allowed_ai:
                    block("unexpected-executable", record["path"],
                          "AI/ may only hold %s" % ", ".join(sorted(executables["allowedAi"])))
            elif directory:
                block("unexpected-executable", record["path"],
                      "executables belong at the payload root or in AI/")
            elif name.lower() not in allowed:
                block("unexpected-executable", record["path"],
                      "root may only hold %s" % ", ".join(sorted(executables["allowedRoot"])))

    # R6 - architecture, read from the PE headers of the shipped modules.
    modules = [record for record in records
               if record["path"].lower().endswith(PE_SUFFIXES)]
    parsed: dict[str, winpe.Pe] = {}
    unread: list[str] = []
    for record in modules:
        pe = _read_pe(record, pefile_reader)
        if pe is None:
            unread.append(record["path"])
            continue
        parsed[record["path"]] = pe
        if not pe.parsed:
            block("not-pe", record["path"], "a .dll/.exe in the payload is not a PE image")
            continue
        architecture = pe.architecture
        if not pe.clr_flags_valid:
            block("cli-flags", record["path"],
                  f"COMIMAGE_FLAGS 0x{pe.clr_flags:08x} is outside the IL mask")
        if pe.managed:
            if architecture == "managed-32bit-required":
                block("architecture", record["path"],
                      "a 32BITREQUIRED managed module cannot load in an x64 process")
        elif architecture != "native-amd64":
            block("architecture", record["path"],
                  f"{architecture} module inside an x64-only package")
        if pe.parse_problems:
            # Declared-but-unreadable import data is not the same fact as "imports nothing".
            # Without this the closure rule below is vacuously satisfied for exactly the images
            # that are malformed enough to hide an import, which is the shape a build-time
            # trimming accident (a stripped or truncated .rdata) actually has.
            block("unreadable-import-table", record["path"],
                  "; ".join(pe.parse_problems[:2]) + " (the import closure of this module is "
                  "incomplete, so an unsatisfied or refused import could be hidden in it)")
    if unread:
        limitations.append(
            "PE headers of %d of %d modules were not read (no file bytes available)"
            % (len(unread), len(modules)))

    # R7 - the payload must satisfy its own imports.
    missing_imports: list[str] = []
    shipped_names = {name.rsplit("/", 1)[-1].lower() for name in by_path}
    for record in modules:
        pe = parsed.get(record["path"])
        if pe is None or not pe.parsed:
            continue
        for imported in pe.imported_names():
            if imported.lower() in shipped_names or is_system_import(imported, rules):
                continue
            missing_imports.append(f"{record['path']} -> {imported}")
            block("missing-import", record["path"],
                  f"imports {imported}, which is neither in the payload nor a system module")
    if modules and not parsed:
        limitations.append("the import closure was not verified (no file bytes available)")

    # R8 - version identity of the first-party modules.
    if version:
        numeric = _numeric_prefix(version)
        comparison = rules["version"].get("comparison", "file-version-prefix")
        for relative in rules["version"]["modules"]:
            record = by_path.get(relative)
            if record is None:
                block("version-module-missing", relative,
                      "a module named for the version identity check is absent")
                continue
            pe = parsed.get(relative)
            if pe is None or not pe.parsed:
                continue
            stamped = pe.file_version or pe.string_values.get("FileVersion", "")
            if comparison == "file-version-exact":
                matches = stamped == version or stamped == numeric
            else:
                matches = stamped.startswith(numeric)
            if not matches:
                block("version-mismatch", relative,
                      f"FileVersion {stamped or 'missing'} does not carry {numeric}")
            text = pe.product_version_text or pe.product_version
            if text and not text.startswith(version) and not text.startswith(numeric):
                block("version-mismatch", relative,
                      f"ProductVersion {text!r} does not start with {version!r}")

    # R8b - the .NET runtime the payload actually carries, against the band this
    # repository declares. It is a separate rule from R8 because R8's reference
    # version is the packaged app version, which no Microsoft runtime DLL can
    # ever match: hostpolicy.dll and System.Private.CoreLib.dll carry the runtime
    # version, not the app version. A module that is present and readable but
    # outside the band is a false claim in the shipped attribution index, so it
    # blocks; a module that is absent or carries no readable version resource is
    # a gap in this tool's reach, so it is reported and named in `limitations`
    # rather than being allowed to read as agreement.
    runtime_rule = rules.get("runtimeVersion") or {}
    runtime_modules = list(runtime_rule.get("modules") or [])
    if runtime_modules:
        band = str(runtime_rule.get("band", "")).strip()
        tag = str(runtime_rule.get("claimedUpstreamTag", "")).strip()
        tag_series = tag.lstrip("vV")
        observed_any = False
        for relative in runtime_modules:
            record = by_path.get(relative)
            if record is None:
                report("runtime-version-absent", relative,
                       f"named for the runtime band check but not in the payload "
                       f"(declared band {band})")
                continue
            pe = parsed.get(relative)
            stamped = ""
            if pe is not None and pe.parsed:
                stamped = pe.file_version or pe.string_values.get("FileVersion", "")
            if not stamped:
                report("runtime-version-unreadable", relative,
                       f"carries no readable FileVersion resource, so the runtime band "
                       f"({band}) was not observed in this payload")
                continue
            observed_any = True
            detail = f"FileVersion {stamped}, declared band {band}"
            if tag:
                detail += f", licence text vendored from {tag}"
            if not stamped.startswith(band):
                block("runtime-version-mismatch", relative,
                      f"{detail}: the shipped runtime is outside the band this "
                      "repository declares")
            elif tag_series and not stamped.startswith(tag_series + ".") and stamped != tag_series:
                detail += ("; the patch that ships is not the tag the vendored licence "
                           "text was taken from (that tag is provenance, not a pin)")
            report("runtime-version-observed", relative, detail)
        if not observed_any:
            limitations.append(
                f"the .NET runtime band {band} was not observed: no module named by "
                "runtimeVersion carried a readable FileVersion")

    # R9 - duplicates between the root and AI/.
    duplicate_groups = []
    if digests_available:
        seen: dict[str, list[dict]] = {}
        for record in records:
            if record["sha256"]:
                seen.setdefault(record["sha256"], []).append(record)
        for digest, group in sorted(seen.items()):
            if len(group) > 1:
                duplicate_groups.append({"sha256": digest,
                                         "bytes": group[0]["bytes"],
                                         "paths": [g["path"] for g in group]})
    else:
        limitations.append("duplicate detection needs per-file digests")
    ai_duplicate_bytes = 0
    ai_duplicate_files = 0
    for group in duplicate_groups:
        paths = group["paths"]
        ai = [p for p in paths if p.startswith("AI/")]
        root = [p for p in paths if "/" not in p]
        if ai and root:
            ai_duplicate_files += len(ai)
            ai_duplicate_bytes += group["bytes"] * len(ai)
            if allow_worker_dedupe:
                for path in ai:
                    block("duplicate-payload", path,
                          f"byte-identical to {root[0]} and the operator asserted that "
                          "the worker starts without the AI/ copy")
            else:
                report("duplicate-payload", ", ".join(sorted(ai)[:3]),
                       f"{len(ai)} AI/ file(s) byte-identical to a root file, "
                       f"{group['bytes']} bytes each")

    # R10 - path disclosure and credential patterns.
    #
    # Selection is the whole point of this rule: a file that is never opened can never
    # hit a pattern, and the old shape of it trusted one property - "the leaf has an
    # extension listed in blockExtensions" - to imply "the content was screened".  It did
    # not.  `_suffix()` reports "" for a leaf without a dot, which means *type unknown*,
    # and the one mandated payload file with no extension is `AI/LICENSE`, a licence text
    # of exactly the kind a copied build path or token lands in.  So the filter now has
    # three independent admissions and a file is counted as scanned only after it passes
    # one of them:
    #   1. its suffix is in blockExtensions (the documented blocking set);
    #   2. its path is one this rule table itself mandates (required/notices);
    #   3. it has no suffix and scanExtensionless is on (default on: fail-closed).
    # Files with a *known* suffix outside blockExtensions stay policy-ignored, which is
    # what test_non_scanned_extension_is_ignored asserts and what the rule comment says.
    disclosure = rules["disclosure"]
    scanned_extensions = rules["_disclosure_extensions"]
    mandated_paths = rules["_disclosure_mandated"]
    scanned = 0
    policy_skipped = 0
    unreadable = 0
    for record in records:
        payload_bytes = _read_bytes(record, pefile_reader)
        if payload_bytes is None:
            unreadable += 1
            continue
        relative = record["path"]
        lowered = relative.lower()
        suffix = _suffix(relative)
        selected = (
            suffix in scanned_extensions
            or lowered in mandated_paths
            or (suffix == "" and rules["_disclosure_extensionless"])
        )
        if not selected:
            policy_skipped += 1
            continue
        scanned += 1
        leaf = lowered.rsplit("/", 1)[-1]
        first_party = any(
            leaf.startswith(prefix) or lowered.startswith(prefix)
            for prefix in rules["_first_party"]
        )
        for pattern in disclosure["patterns"]:
            count = payload_bytes.count(pattern.encode("utf-8"))
            if not count:
                continue
            detail = f"{count} occurrence(s) of {pattern!r}"
            if first_party:
                block("path-disclosure", relative, detail)
            else:
                report("path-disclosure", relative, detail)
        for pattern in disclosure["credentialPatterns"]:
            count = payload_bytes.count(pattern.encode("utf-8"))
            if not count:
                continue
            detail = f"{count} occurrence(s) of credential pattern {pattern!r}"
            if first_party:
                block("credential-pattern", relative, detail)
            else:
                report("credential-pattern", relative, detail)
    # The old limitation line fired when `scanned` was 0, but `scanned` also counted files
    # the policy had just declined to open, so a payload whose only candidate was an
    # ignored name reported "needs file bytes" - a false excuse - while a payload in which
    # nothing was readable and a payload in which nothing was selected looked identical.
    # The two conditions are now separate and each is reachable.
    if records and scanned + policy_skipped == 0:
        limitations.append("path and credential scanning needs file bytes")
    elif records and scanned == 0:
        limitations.append(
            "no payload file was selected for path and credential scanning, so no "
            "disclosure pattern was applied to any content"
        )

    blocks = [v for v in violations if v["severity"] == "block"]
    reports = [v for v in violations if v["severity"] == "report"]
    by_rule: dict[str, int] = {}
    for violation in violations:
        key = violation["rule"]
        by_rule[key] = by_rule.get(key, 0) + 1
    return {
        "schema": REPORT_SCHEMA,
        "verdict": "FAIL" if blocks else "PASS",
        "files": len(records),
        "bytes": sum(record["bytes"] for record in records),
        "modules": len(modules),
        "violations": violations,
        "blocking": len(blocks),
        "reported": len(reports),
        "byRule": by_rule,
        "duplicates": {
            "groups": len(duplicate_groups),
            "aiFiles": ai_duplicate_files,
            "aiBytes": ai_duplicate_bytes,
            "policy": rules["duplicates"]["policy"],
        },
        "missingImports": missing_imports,
        # R10 accounting: "scanned" now means "content was matched against the disclosure
        # patterns", and the two ways a file can miss that set are named separately, so a
        # reader of the report can tell a policy decision from a read failure from a silent
        # gap.  candidates = scanned + policySkipped + unreadable.
        "disclosure": {
            "candidates": len(records),
            "scanned": scanned,
            "policySkipped": policy_skipped,
            "unreadable": unreadable,
            "extensionlessMode": (
                "screened" if rules["_disclosure_extensionless"] else "ignored"
            ),
        },
        "limitations": limitations,
    }


def _suffix(path: str) -> str:
    name = path.rsplit("/", 1)[-1]
    if "." not in name:
        return ""
    return "." + name.rsplit(".", 1)[-1].lower()


def _numeric_prefix(version: str) -> str:
    parts = version.split(".")
    numeric: list[str] = []
    for part in parts:
        digits = ""
        for char in part:
            if not char.isdigit():
                break
            digits += char
        if not digits:
            break
        numeric.append(digits)
    return ".".join(numeric) if numeric else version


def _read_bytes(record: dict, reader) -> bytes | None:
    if reader is not None:
        return reader(record["path"])
    path = record.get("abs")
    if not path:
        return None
    try:
        return Path(path).read_bytes()
    except OSError:
        return None


def _read_text(record: dict, reader) -> str | None:
    data = _read_bytes(record, reader)
    if data is None:
        return None
    return data.decode("utf-8", "replace")


def _read_pe(record: dict, reader) -> winpe.Pe | None:
    data = _read_bytes(record, reader)
    if data is None:
        return None
    return winpe.parse(data, record["path"])


# --------------------------------------------------------------------------- #
# select - copy the toolchain payload by rule, not by glob
# --------------------------------------------------------------------------- #

def select_payload(rules: dict, dest: Path, sources: list[Path],
                   roots: list[str], overwrite: bool = False,
                   dry_run: bool = False) -> dict:
    candidates: dict[str, dict] = {}
    collisions: list[dict] = []
    for index, source in enumerate(sources):
        if not source.is_dir():
            raise RuleError(f"payload source directory is missing: {source}")
        for name in sorted(os.listdir(source)):
            path = source / name
            if not path.is_file() or path.is_symlink():
                continue
            if _suffix(name) != ".dll":
                continue
            lowered = name.lower()
            if lowered in rules["_refused"]:
                continue
            if lowered in candidates:
                collisions.append({
                    "name": name,
                    "kept": candidates[lowered]["path"],
                    "ignored": str(path),
                })
                continue
            candidates[lowered] = {
                "name": name, "path": str(path), "bytes": path.stat().st_size,
                "source": index,
            }

    dest_present = {}
    if dest.is_dir():
        for name in os.listdir(dest):
            path = dest / name
            if path.is_file():
                dest_present[name.lower()] = str(path)

    keep: dict[str, str] = {}
    reasons: dict[str, str] = {}
    queue: list[str] = []
    unresolved: list[dict] = []
    seed_missing: list[str] = []

    def offer(name: str, reason: str) -> None:
        lowered = name.lower()
        if lowered in keep:
            return
        candidate = candidates.get(lowered)
        if candidate is None:
            return
        keep[lowered] = candidate["path"]
        reasons[lowered] = reason
        queue.append(lowered)

    for name in rules["seed"]:
        if name.lower() in candidates:
            offer(name, "seed")
        else:
            seed_missing.append(name)

    for root in roots:
        path = dest_present.get(root.lower()) or keep.get(root.lower())
        if path is None:
            candidate = candidates.get(root.lower())
            path = candidate["path"] if candidate else None
        if path is None:
            raise RuleError(f"closure root {root!r} is not in the payload or the sources")
        keep.setdefault(root.lower(), path)
        reasons.setdefault(root.lower(), "root")
        queue.append(root.lower())

    present = {name.rsplit("/", 1)[-1].lower() for name in dest_present}

    while queue:
        lowered = queue.pop()
        path = keep[lowered]
        try:
            pe = winpe.read(path)
        except OSError as error:
            raise RuleError(f"{path} cannot be read: {error}") from error
        if not pe.parsed:
            raise RuleError(f"{os.path.basename(path)} is not a PE image")
        for imported in pe.imported_names():
            key = imported.lower()
            if key in keep or key in present or is_system_import(imported, rules):
                continue
            if key not in candidates:
                unresolved.append({"module": os.path.basename(path),
                                   "import": imported})
                continue
            offer(imported, f"closure of {os.path.basename(path)}")

    left_out = sorted(
        candidate["name"] for lowered, candidate in candidates.items()
        if lowered not in keep
    )
    if unresolved:
        # Fail closed. An import the closure needs that no source directory can
        # satisfy is precisely the case a broad glob "fixes" by copying the whole
        # toolchain, so nothing is written and the rule table must be corrected.
        return {
            "schema": "retouchstudio.windows-payload-selection/1",
            "verdict": "FAIL",
            "copied": [],
            "shadowed": [],
            "collisions": collisions,
            "seedMissing": seed_missing,
            "unresolved": unresolved,
            "leftOut": left_out,
            "copiedBytes": 0,
            "leftOutBytes": 0,
            "written": False,
        }

    copied: list[dict] = []
    shadowed: list[dict] = []
    dest.mkdir(parents=True, exist_ok=True)
    for lowered in sorted(keep):
        source_path = Path(keep[lowered])
        target = dest / source_path.name
        source_bytes = source_path.stat().st_size
        source_digest = sha256_of(source_path)
        if target.exists():
            if target.is_symlink() or not target.is_file():
                raise RuleError(f"{target} exists and is not a regular file")
            if sha256_of(target) == source_digest:
                copied.append({"name": source_path.name, "bytes": source_bytes,
                               "sha256": source_digest, "reason": reasons[lowered],
                               "source": str(source_path), "preexisting": True})
                continue
            if not overwrite:
                shadowed.append({"name": source_path.name, "bytes": source_bytes,
                                 "sha256": source_digest,
                                 "reason": reasons[lowered],
                                 "source": str(source_path)})
                continue
        if not dry_run:
            with open(source_path, "rb") as reader, open(target, "wb") as writer:
                while chunk := reader.read(4 << 20):
                    writer.write(chunk)
            written_digest = sha256_of(target)
            written_bytes = target.stat().st_size
            if written_digest != source_digest or written_bytes != source_bytes:
                raise RuleError(
                    f"{target.name} was copied wrongly: {written_bytes} bytes "
                    f"{written_digest} instead of {source_bytes} bytes {source_digest}")
        copied.append({"name": source_path.name, "bytes": source_bytes,
                       "sha256": source_digest, "reason": reasons[lowered],
                       "source": str(source_path), "preexisting": False})

    left_out = sorted(
        candidate["name"] for lowered, candidate in candidates.items()
        if lowered not in keep
    )
    return {
        "schema": "retouchstudio.windows-payload-selection/1",
        "verdict": "PASS",
        "written": not dry_run,
        "copied": copied,
        "shadowed": shadowed,
        "collisions": collisions,
        "seedMissing": seed_missing,
        "unresolved": [],
        "leftOut": left_out,
        "copiedBytes": sum(entry["bytes"] for entry in copied),
        "leftOutBytes": sum(
            candidates[name.lower()]["bytes"] for name in left_out if name.lower() in candidates
        ),
    }


# --------------------------------------------------------------------------- #
# zip / MSI comparison
# --------------------------------------------------------------------------- #

def zip_records(path: Path, with_digests: bool = True) -> list[dict]:
    records: list[dict] = []
    with zipfile.ZipFile(path) as archive:
        for info in archive.infolist():
            if info.is_dir():
                continue
            digest = ""
            if with_digests:
                hasher = hashlib.sha256()
                with archive.open(info) as member:
                    while chunk := member.read(4 << 20):
                        hasher.update(chunk)
                digest = hasher.hexdigest()
            records.append({"path": info.filename.replace("\\", "/"),
                            "bytes": info.file_size, "sha256": digest, "abs": ""})
    return records


def _duplicate_paths(records: list[dict]) -> list[dict]:
    """Paths a side lists more than once, as {path, count} sorted by path.

    Collapsing them into a dictionary would hide the collision: the R18-I
    incident turned 629 MSI rows into 618 comparable ones because 11 short
    names shared a long half, and the checker never mentioned it.
    """
    counts: dict[str, int] = {}
    for record in records:
        counts[record["path"]] = counts.get(record["path"], 0) + 1
    return [{"path": path, "count": count}
            for path, count in sorted(counts.items()) if count > 1]


# --------------------------------------------------------------------------- #
# digest coverage (issue #155, option 1b)
# --------------------------------------------------------------------------- #
# `WINDOWS PAYLOAD CHECK: PASS` is a membership and byte-count verdict. Whether
# it also means "the bytes were compared" depends on the census on the far side:
# the zip carries a digest per member, but the MSI File table dump that
# `check --msi-paths` reads records File keys ("fil..."), never hashes, so that
# leg never opened a byte of the installed files while printing the same PASS.
# These names state, per comparison, how much of the overlap was actually
# compared on content, so the summary can carry the fact next to the verdict.
# They are deliberately coverage words, not verdict words: no state here changes
# `verdict`, and `ci.yml`'s `-SimpleMatch` needle stays byte-identical.
DIGEST_COVERED = "digest-compared"      # every shared path had two digests and they were compared
DIGEST_SIZE_ONLY = "size-only"          # a shared path had no digest: path plus byte count only
DIGEST_NONE = "no-hash-available"       # neither census carries a single content digest
DIGEST_NO_OVERLAP = "no-overlap"        # the censuses share no path, so nothing was compared
DIGEST_NO_COMPARISON = "no-comparison"  # the report holds no second census at all

# Weakest leg decides, because a strong zip leg must not hide a hashless MSI leg.
_DIGEST_COVERAGE_RANK = {
    DIGEST_COVERED: 0,
    DIGEST_SIZE_ONLY: 1,
    DIGEST_NO_OVERLAP: 2,
    DIGEST_NONE: 3,
}

# Every non-covering state is restated as a limitation, so a reader of the report
# file alone gets the same disclosure as a reader of the build log.
_DIGEST_COVERAGE_LIMITATION = {
    DIGEST_SIZE_ONLY: (
        "digest coverage is size-only: a census carries no content digest for at "
        "least one shared path, so those files were matched by path and byte count "
        "and their bytes were never compared"
    ),
    DIGEST_NONE: (
        "digest coverage is none: neither census carries a content digest, so the "
        "verdict rests on paths and byte counts alone"
    ),
    DIGEST_NO_OVERLAP: (
        "digest coverage is none: the two censuses share no path, so no file was "
        "compared by content or by size"
    ),
    DIGEST_NO_COMPARISON: (
        "digest coverage is none: this report matches no second census against the "
        "payload inventory, so its verdict says nothing about any package's file content"
    ),
}


def _digest_coverage(left_by: dict, right_by: dict, shared: "set[str]") -> str:
    """Classify how much of `shared` was compared on content, not just by size."""
    left_hashed = any(record["sha256"] for record in left_by.values())
    right_hashed = any(record["sha256"] for record in right_by.values())
    if not left_hashed and not right_hashed:
        return DIGEST_NONE
    if not shared:
        return DIGEST_NO_OVERLAP
    compared = sum(1 for path in shared
                   if left_by[path]["sha256"] and right_by[path]["sha256"])
    return DIGEST_COVERED if compared == len(shared) else DIGEST_SIZE_ONLY


def _promote_digest_coverage(comparisons: list[dict]) -> str:
    """One coverage word for the whole report: the weakest comparison decides it."""
    if not comparisons:
        return DIGEST_NO_COMPARISON
    return max((comparison["digestCoverage"] for comparison in comparisons),
               key=lambda state: _DIGEST_COVERAGE_RANK[state])


def compare_records(left: list[dict], right: list[dict], left_name: str,
                    right_name: str) -> dict:
    left_by = {record["path"]: record for record in left}
    right_by = {record["path"]: record for record in right}
    only_left = sorted(set(left_by) - set(right_by))
    only_right = sorted(set(right_by) - set(left_by))
    size_mismatch = sorted(
        path for path in set(left_by) & set(right_by)
        if left_by[path]["bytes"] != right_by[path]["bytes"]
    )
    # A digest comparison is only real if both sides can carry digests. The
    # MSI File table dump names File keys ("fil..."), not hashes, so its
    # sha256 fields are empty and an empty mismatch list would be a pass
    # that never compared anything. Report it as unavailable instead.
    digest_check = ("compared"
                    if any(r["sha256"] for r in left)
                    and any(r["sha256"] for r in right)
                    else "unavailable")
    digest_mismatch = None
    if digest_check == "compared":
        digest_mismatch = sorted(
            path for path in set(left_by) & set(right_by)
            if left_by[path]["sha256"] and right_by[path]["sha256"]
            and left_by[path]["sha256"] != right_by[path]["sha256"]
        )
    duplicates = {"left": _duplicate_paths(left), "right": _duplicate_paths(right)}
    # `digestCheck` says whether the digest dimension was switched on at all; this
    # says how much of the overlap it actually reached, which is the honest measure
    # of what the PASS below proves about file bytes. The two agree on every census
    # this project ships and part company only when one side is partly unhashed.
    coverage = _digest_coverage(left_by, right_by, set(left_by) & set(right_by))
    return {
        "left": {"name": left_name, "files": len(left),
                 "bytes": sum(r["bytes"] for r in left)},
        "right": {"name": right_name, "files": len(right),
                  "bytes": sum(r["bytes"] for r in right)},
        "onlyInLeft": only_left,
        "onlyInRight": only_right,
        "sizeMismatch": size_mismatch,
        "digestCheck": digest_check,
        "digestCoverage": coverage,
        "digestMismatch": digest_mismatch,
        "duplicates": duplicates,
        "verdict": "PASS" if not (only_left or only_right or size_mismatch
                                  or digest_mismatch
                                  or duplicates["left"]
                                  or duplicates["right"]) else "FAIL",
    }


# --------------------------------------------------------------------------- #
# command line
# --------------------------------------------------------------------------- #

def _write(path: Path, text: str) -> None:
    """Write LF text with a Python that predates Path.write_text(newline=)."""
    path.parent.mkdir(parents=True, exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="\n") as handle:
        handle.write(text)


def command_select(arguments: argparse.Namespace) -> int:
    rules = load_rules(Path(arguments.rules))
    result = select_payload(
        rules, Path(arguments.dest), [Path(s) for s in arguments.source],
        arguments.root, overwrite=arguments.overwrite, dry_run=arguments.dry_run,
    )
    print("selected %d modules (%d bytes)" % (len(result["copied"]), result["copiedBytes"]))
    for entry in result["copied"]:
        print("   keep   %-46s %10d  %s" % (entry["name"], entry["bytes"], entry["reason"]))
    for entry in result["shadowed"]:
        print("   shadow %-46s %10d  payload copy kept, toolchain copy ignored"
              % (entry["name"], entry["bytes"]))
    for entry in result["collisions"]:
        print("   twice  %-46s  ignored %s" % (entry["name"], entry["ignored"]))
    for name in result["seedMissing"]:
        print("   absent %-46s  seed module is not in the toolchain directories" % name)
    for name in result["leftOut"]:
        print("   left   %-46s  not reachable from the shipped modules" % name)
    for item in result["unresolved"]:
        print("   UNRESOLVED %s imports %s" % (item["module"], item["import"]))
    print("left out %d modules, %d bytes" % (len(result["leftOut"]), result["leftOutBytes"]))
    if arguments.report:
        _write(Path(arguments.report), json.dumps(result, indent=2, sort_keys=True) + "\n")
    if arguments.provenance:
        lines = ["relpath\tbytes\tsha256\tsource\treason"]
        for entry in result["copied"]:
            lines.append("\t".join((
                entry["name"], str(entry["bytes"]), entry["sha256"],
                entry["source"], entry["reason"],
            )))
        _write(Path(arguments.provenance), "\n".join(lines) + "\n")
    print("SWIFT RUNTIME SELECTION: %s" % result["verdict"])
    return 0 if result["verdict"] == "PASS" else 1


def command_check(arguments: argparse.Namespace) -> int:
    rules = load_rules(Path(arguments.rules))
    root = Path(arguments.payload)
    if not root.is_dir():
        raise RuleError(f"payload directory is missing: {root}")
    records, problems = inventory(root)
    report = evaluate(
        records, rules, version=arguments.version, problems=problems,
        allow_worker_dedupe=arguments.allow_worker_dedupe,
    )
    comparisons: list[dict] = []
    if arguments.zip:
        zip_path = Path(arguments.zip)
        if not zip_path.is_file():
            raise RuleError(f"zip was not written: {zip_path}")
        comparison = compare_records(records, zip_records(zip_path),
                                     "payload", os.path.basename(str(zip_path)))
        comparisons.append(comparison)
        for path in comparison["onlyInLeft"]:
            report["violations"].append({"rule": "zip-missing-member", "path": path,
                                        "detail": "the payload file is not in the zip",
                                        "severity": "block"})
        for path in comparison["onlyInRight"]:
            report["violations"].append({"rule": "zip-extra-member", "path": path,
                                        "detail": "the zip carries a file the payload does not have",
                                        "severity": "block"})
        for path in comparison["sizeMismatch"] + (comparison["digestMismatch"] or []):
            report["violations"].append({"rule": "zip-member-differs", "path": path,
                                        "detail": "the zip member differs from the payload file",
                                        "severity": "block"})
        for dup in comparison["duplicates"]["right"]:
            report["violations"].append({"rule": "zip-duplicate-member", "path": dup["path"],
                                        "detail": "the zip lists the same member %d times" % dup["count"],
                                        "severity": "block"})
        for dup in comparison["duplicates"]["left"]:
            report["violations"].append({"rule": "duplicate-payload-path", "path": dup["path"],
                                        "detail": "the payload inventory lists the same path %d times" % dup["count"],
                                        "severity": "block"})
        report["blocking"] = sum(1 for v in report["violations"] if v["severity"] == "block")
        report["reported"] = sum(1 for v in report["violations"] if v["severity"] == "report")
        report["verdict"] = "FAIL" if report["blocking"] else "PASS"
    if arguments.msi_paths:
        msi_rows = read_manifest_file(Path(arguments.msi_paths), msi=True)
        comparison = compare_records(records, msi_rows, "payload",
                                     os.path.basename(arguments.msi_paths))
        comparisons.append(comparison)
        for path in comparison["onlyInLeft"]:
            report["violations"].append({"rule": "msi-missing-file", "path": path,
                                        "detail": "the payload file is not harvested into the MSI",
                                        "severity": "block"})
        for path in comparison["onlyInRight"]:
            report["violations"].append({"rule": "msi-extra-file", "path": path,
                                        "detail": "the MSI carries a file the payload does not have",
                                        "severity": "block"})
        # A digest mismatch blocks, exactly as it does on the zip leg above.
        # Before this line the MSI loop consumed only `sizeMismatch`, so a census
        # that carried digests could record `comparisons[0]["verdict"] == "FAIL"`
        # over a same-size substituted file while the report still printed
        # `WINDOWS PAYLOAD CHECK: PASS` with `blocking: 0`. The shipped heat dump
        # names File keys, so `digestMismatch` is None there and this stays a
        # no-op for the census the build actually feeds it -- the two lists are
        # concatenated in the same shape as `:1084` because a path can differ in
        # size and digest at once, and one difference must not erase the other.
        for path in comparison["sizeMismatch"] + (comparison["digestMismatch"] or []):
            report["violations"].append({"rule": "msi-file-differs", "path": path,
                                        "detail": "the MSI file row differs from the payload file",
                                        "severity": "block"})
        for dup in comparison["duplicates"]["right"]:
            report["violations"].append({"rule": "duplicate-msi-path", "path": dup["path"],
                                        "detail": "%d MSI rows resolve to the same installed path" % dup["count"],
                                        "severity": "block"})
        for dup in comparison["duplicates"]["left"]:
            report["violations"].append({"rule": "duplicate-payload-path", "path": dup["path"],
                                        "detail": "the payload inventory lists the same path %d times" % dup["count"],
                                        "severity": "block"})
        report["blocking"] = sum(1 for v in report["violations"] if v["severity"] == "block")
        report["reported"] = sum(1 for v in report["violations"] if v["severity"] == "report")
        report["verdict"] = "FAIL" if report["blocking"] else "PASS"

    report["comparisons"] = comparisons
    # Issue #155 option 1b: the coverage word is promoted to a genuine top-level
    # report key rather than staying inside report["comparisons"], because
    # Tools/build-windows.ps1 restates the summary fields of this file and its
    # guard counts them -- `digestCoverage` and the ps1 `$fields` entry are one
    # change and must never ship apart (Tools/test-windows-payload.py,
    # DigestCoverageDisclosureTests).
    coverage = _promote_digest_coverage(comparisons)
    report["digestCoverage"] = coverage
    report["exclusions"] = {
        "deniedExtensions": rules["denyExtensions"],
        "refusedNameCount": len(rules["refusedNames"]),
        "duplicatePolicy": rules["duplicates"],
    }
    report["limitations"] = report["limitations"] + [
        "MSI installation, upgrade and uninstall are not exercised by this tool",
        "MsiFileHash coverage is measured on Windows, not here",
    ]
    if coverage in _DIGEST_COVERAGE_LIMITATION:
        report["limitations"] = report["limitations"] + [
            _DIGEST_COVERAGE_LIMITATION[coverage]]

    print("payload files %d, %d bytes, %d modules"
          % (report["files"], report["bytes"], report["modules"]))
    for rule, count in sorted(report["byRule"].items()):
        print("   %-24s %d" % (rule, count))
    for violation in report["violations"]:
        if violation["severity"] == "block":
            print("   BLOCK %-22s %-52s %s" % (violation["rule"], violation["path"],
                                               violation["detail"]))
    if report["duplicates"]["groups"]:
        print("   duplicates: %d groups, %d AI/ files, %d bytes (%s)"
              % (report["duplicates"]["groups"], report["duplicates"]["aiFiles"],
                 report["duplicates"]["aiBytes"], report["duplicates"]["policy"]))
    for limitation in report["limitations"]:
        print("   limitation: %s" % limitation)
    if arguments.manifest_out:
        lines = ["relpath\tbytes\tsha256"]
        for record in sorted(records, key=lambda r: r["path"]):
            lines.append("\t".join((record["path"], str(record["bytes"]), record["sha256"])))
        header = "# %s %s files=%d bytes=%d" % (
            MANIFEST_SCHEMA, os.path.basename(str(arguments.manifest_out)),
            report["files"], report["bytes"])
        _write(Path(arguments.manifest_out), "\n".join([header] + lines) + "\n")
    if arguments.report_out:
        _write(Path(arguments.report_out), json.dumps(report, indent=2, sort_keys=True) + "\n")
    # Printed below the verdict, in lower case, on purpose: `WINDOWS PAYLOAD
    # CHECK: %s` is matched by ci.yml's unanchored -SimpleMatch needle, so it must
    # stay byte-stable, and a new verdict-shaped upper-case line would be read as
    # one. This is a disclosure line, not a gate.
    print("WINDOWS PAYLOAD CHECK: %s" % report["verdict"])
    print("   digest coverage: %s" % report["digestCoverage"])
    return 0 if report["verdict"] == "PASS" else 1


def command_audit(arguments: argparse.Namespace) -> int:
    rules = load_rules(Path(arguments.rules))
    rows = read_manifest_file(Path(arguments.manifest))
    reader = None
    extracted = Path(arguments.extracted) if arguments.extracted else None
    if extracted is not None:
        def reader(relative: str, _root=extracted) -> bytes | None:
            path = _root / relative
            return path.read_bytes() if path.is_file() else None
    report = evaluate(
        rows, rules, version=arguments.version,
        allow_worker_dedupe=arguments.allow_worker_dedupe,
        pefile_reader=reader,
    )
    report["manifest"] = os.path.basename(arguments.manifest)
    print("audited %s: %d files, %d bytes" % (report["manifest"], report["files"],
                                              report["bytes"]))
    for rule, count in sorted(report["byRule"].items()):
        print("   %-24s %d" % (rule, count))
    by_rule_bytes: dict[str, int] = {}
    for violation in report["violations"]:
        row = next((r for r in rows if r["path"] == violation["path"]), None)
        if row:
            by_rule_bytes[violation["rule"]] = by_rule_bytes.get(violation["rule"], 0) + row["bytes"]
    for rule, total in sorted(by_rule_bytes.items()):
        print("   %-24s %d bytes" % (rule + "-bytes", total))
    if report["duplicates"]["groups"]:
        print("   duplicates: %d groups, %d AI/ files, %d bytes"
              % (report["duplicates"]["groups"], report["duplicates"]["aiFiles"],
                 report["duplicates"]["aiBytes"]))
    for limitation in report["limitations"]:
        print("   limitation: %s" % limitation)
    if arguments.compare:
        other = read_manifest_file(Path(arguments.compare))
        comparison = compare_records(rows, other, os.path.basename(arguments.manifest),
                                     os.path.basename(arguments.compare))
        report["comparison"] = comparison
        print("   comparison %s: only-in-left=%d only-in-right=%d size-mismatch=%d"
              % (comparison["verdict"], len(comparison["onlyInLeft"]),
                 len(comparison["onlyInRight"]), len(comparison["sizeMismatch"])))
    if arguments.report:
        _write(Path(arguments.report), json.dumps(report, indent=2, sort_keys=True) + "\n")
    print("WINDOWS PAYLOAD AUDIT: %s" % report["verdict"])
    return 0 if report["verdict"] == "PASS" else 1


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(prog="windows-payload.py", description=__doc__.splitlines()[0])
    sub = parser.add_subparsers(dest="command", required=True)

    common = argparse.ArgumentParser(add_help=False)
    common.add_argument("--rules", default=os.path.join(HERE, "windows-payload-rules.json"))

    select = sub.add_parser("select", parents=[common],
                            help="copy the toolchain payload by rule and closure")
    select.add_argument("--dest", required=True)
    select.add_argument("--source", action="append", required=True)
    select.add_argument("--root", action="append", default=[],
                        help="module whose imports must be satisfied, e.g. studioscore_core.dll")
    select.add_argument("--provenance", default="")
    select.add_argument("--report", default="")
    select.add_argument("--overwrite", action="store_true",
                        help="replace a payload file that differs from the toolchain module")
    select.add_argument("--dry-run", action="store_true")
    select.set_defaults(handler=command_select)

    check = sub.add_parser("check", parents=[common],
                           help="verify an assembled payload directory")
    check.add_argument("--payload", required=True)
    check.add_argument("--version", default="", help="packaged version the binaries must carry")
    check.add_argument("--zip", default="", help="built zip to compare against the payload")
    check.add_argument("--msi-paths", default="", help="MSI File table dump (path<TAB>bytes<TAB>key)")
    check.add_argument("--manifest-out", default="")
    check.add_argument("--report-out", default="")
    check.add_argument("--allow-worker-dedupe", action="store_true",
                       help="turn byte-identical AI/ copies into a blocking violation")
    check.set_defaults(handler=command_check)

    audit = sub.add_parser("audit", parents=[common],
                           help="run the rule table over a recorded manifest")
    audit.add_argument("--manifest", required=True)
    audit.add_argument("--compare", default="", help="second manifest to compare membership with")
    audit.add_argument("--extracted", default="", help="directory holding the extracted bytes")
    audit.add_argument("--version", default="")
    audit.add_argument("--report", default="")
    audit.add_argument("--allow-worker-dedupe", action="store_true")
    audit.set_defaults(handler=command_audit)
    return parser


def main(argv: list[str] | None = None) -> int:
    arguments = build_parser().parse_args(argv)
    try:
        return arguments.handler(arguments)
    except RuleError as error:
        print("WINDOWS PAYLOAD: ERROR: %s" % error, file=sys.stderr)
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
