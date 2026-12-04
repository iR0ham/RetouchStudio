# Releasing Retouch Studio

This is the checklist for turning the working tree into a public build. It is written for the current state of the project: universal (Apple silicon and Intel), ad-hoc signed, with an optional local AI helper. Release builds ship without the helper. In the current stabilization build the protocol-v2 runtime installer is disabled (`AIRuntime.package` is nil), so the AI tools report the runtime as unavailable and the app downloads no runtime. When an official protocol-v2 package is configured, the app will fetch it only after the owner approves its name, size and SHA256; model weights stay a separate download. A build with the worker bundled is still supported for offline use. The helper itself is Apple-silicon-only.

## 1. Public identity

These are the values for the first public release:

| Item | Value | Where |
|---|---|---|
| Bundle identifier | `app.retouchstudio.mac` | `Resources/Info.plist` |
| Project UTI | `app.retouchstudio.project` | `Resources/Info.plist`, `Project.swift` |
| Version / build | `2.0.0` / `2` | `Resources/Info.plist` |
| Developer | iRoham — Design and development (localized) | `Sources/RetouchStudio/Models/DeveloperProfile.swift` |
| Contact, website | blank (rows stay hidden) | `DeveloperProfile.swift` |
| Licence | MIT, alongside the bundled third-party notices | macOS: `LICENSE` and `Resources/THIRD_PARTY_NOTICES.txt` → `Contents/Resources/`. Windows (true at `f538fc09` and later, since PR #150 merged): `Tools/build-windows.ps1`'s licence copy loop (`foreach ($licence in @(`, at `:449-468` in that head) copies the repository `LICENSE` byte for byte to `LICENSE.txt` and `Windows/THIRD_PARTY_NOTICES.txt` to `NOTICES.txt`, both at the payload root, and `Tools/windows-payload-rules.json`'s `notices[]` entries `"path": "LICENSE.txt"` and `"path": "NOTICES.txt"` (at `:293-309`) require each with a `minBytes` floor and `mustContain` markers, so a payload missing either one fails the build; proven inside the built MSI's `File` table in run `47228992927` (`LICENSE.txt` 1063 B, `NOTICES.txt` 3866 B). Not included: the installer's own EULA dialog — `Windows/installer/License.rtf` is still the only entry in that file's `pendingLicenceSeams` (at `:322-329`) and `Windows/installer/Product.wxs` carries no `WixUI` reference and no `WixUILicenseRtf` variable, so the installer shows no licence dialog; the install proof runs `msiexec /qn`, so dialog rendering is NOT VERIFIED. |

The bundle identifier appears in `Info.plist`, the UTI appears in both `Info.plist` and `Project.swift`, and the recovery path falls back to the identifier in `Recovery.swift`. Change all of them together; changing the identifier after a release changes the app's identity for macOS, saved state and the recovery file. The version in `Info.plist` is what the About window, Settings and export dialogs display at runtime.

*(Dated correction 2026-11-26: this table row previously read `1.0.0` / `1`, which contradicted the tree. Measured at `origin/main` (`5aac9c3a`): `Resources/Info.plist:22` = `2.0.0`, `:24` = `2`; `Windows/Directory.Build.props:13` = `<Version>2.0.0</Version>`; `Tools/check-versions.sh` exits 0 printing "version check: Info.plist and Directory.Build.props agree on 2.0.0 (no tag to compare)" (re-verified 2026-11-26 on a clean clone). The canonical release identity from the tracked sources is therefore **`2.0.0` / `2`** — build number `2` is the committed `CFBundleVersion` and the value a build without overrides stamps. The M3 acceptance round deliberately stamped its release-shaped test bundle `2.0.0` / `1` via environment overrides; that is a recorded test-time choice (see `RELEASE_2.0.0_UPSCALER_GATE.md` §6.1b/§6.1c), not the canonical build number. The historical `v1.0.0` release was legitimately stamped `1.0.0` / `1`; the pre-existing published assets keep that identity.)*

## 2. Version stamping

The bundle version is stamped at build time, so nothing has to be committed for each release:

```bash
RETOUCH_VERSION=2.0.0 RETOUCH_BUILD=2 ./build.sh release
```

Without the overrides the values in `Resources/Info.plist` are used. Bump `CFBundleShortVersionString` for a release and `CFBundleVersion` for every uploaded build.

The stamping mechanism, measured at `d4ada2ac` (M3 branch) with byte-identical line numbers at `origin/main` `5aac9c3a`: `build.sh:110-115` rewrites **only** the two plist keys — `CFBundleShortVersionString` via `/usr/libexec/PlistBuddy … Set` when `RETOUCH_VERSION` is non-empty, `CFBundleVersion` likewise when `RETOUCH_BUILD` is non-empty — and `:116-117` reads both values back for later echo and naming. Nothing else in the binary is stamped: `build.sh` never validates `LC_BUILD_VERSION` against the stamp, and that string appears nowhere in `build.sh` or `Tools/` (grep measured 2026-11-26, zero hits; the same negative is recorded in `RELEASE_2.0.0_READINESS.md` §S.2.5).

Two consequences that no earlier version of this checklist stated:

- `build.sh:99` runs `rm -rf "$APP_BUNDLE"` before assembling — a re-stamped build **destroys the previous bundle** in place. Any evidence that depends on an already-built bundle (digests, mounted DMG inputs, acceptance artefacts) must be captured before re-running the build.
- The built bundle's payload digest is a function of the stamp, not only of the code: `Contents/Info.plist` is a digest input, and it is also a sealed resource whose SHA-256 is recorded inside the executable's code directory, so the Mach-O changes too. Measured at commit `d4ada2ac`: the same commit built `2.0.0`/`1` digests to tree `4705068c0ce98ef46ac2f4fc84269eb3808cd6302d7ef7b6ab3d857ceece1be0` and built diagnostic-stamped to `df2649a9…`, differing in **exactly two entries** (`Contents/Info.plist` and `Contents/MacOS/RetouchStudio`), and the executable difference is only the 32-byte CodeDirectory field storing `sha256(Info.plist)` — the Mach-O program bytes `[0:9988448)` hash identically on both sides: `6b5752772b31be78be1a71637afe73942f3080597a44889b166af0a630eaf901`. The stable cross-stamp invariants for acceptance are therefore the executable's **program-bytes hash**, the M3 fixture pins, and the worker-bundle stamp — **not** the tree digest and **not** the DMG container hash (the UDZO container is not reproducible across runs at all; see `RELEASE_2.0.0_UPSCALER_GATE.md` §6.1c).

## 3. Pre-flight

```bash
git status                                  # expect a clean tree
./Tests/run.sh                              # 2 boundary gates + 10 suites (Tests/run.sh:41-42, :61-70)
cd "$RETOUCH_WORKER_ROOT" && ../.venv/bin/python -m unittest discover -s tests   # worker suite, if shipping the helper
```

The build itself runs the engine self-test (`--selftest`) and stops if it fails; details land in `build/selftest/selftest.log`.

## 4. Build and verify

```bash
RETOUCH_VERSION=2.0.0 RETOUCH_BUILD=2 RETOUCH_SKIP_WORKER=1 ./build.sh release   # light universal app
codesign --verify --deep --strict "Retouch Studio.app"
lipo -archs "Retouch Studio.app/Contents/MacOS/RetouchStudio"   # arm64 x86_64
"Retouch Studio.app/Contents/MacOS/RetouchStudio" --selftest --out /tmp/rs-selftest
```

The build runs the self-test on the executable **inside the bundle** (not the loose `build/bin` copy) natively and, on an Apple-silicon machine with Rosetta, again on the Intel slice (`build/selftest-intel/`). A failure in either stops the build. `build.sh` finishes with `codesign --verify --deep --strict` and `Tools/validate-bundle.sh`, which checks the plist keys, the architecture set, the signature kind and the bundled helper layout; a validation failure stops the build. It also fails a bundle with no `Contents/Resources/LICENSE`, no `Contents/Resources/THIRD_PARTY_NOTICES.txt`, or an `NSHumanReadableCopyright` that still says "All rights reserved" or does not name the MIT licence. The rights-reserved guard is case-sensitive by design: it rejects exactly the two spellings this project has shipped — `All rights reserved` and `all rights reserved` — so a template placeholder written in another casing (e.g. `ALL RIGHTS RESERVED.`) passes this check; what anchors the wording positively is the second rule, that the string must contain `MIT`. It then runs `Tools/audit-bundle-notices.sh`, which walks every file in the bundle, prints the notice that covers it, and fails on a file nothing accounts for. Its scope is deliberate: it audits per-file ownership only for the app's own files, so each Vazirmatn font must be named in `Contents/Resources/THIRD_PARTY_NOTICES.txt` and a notice may not name a font the bundle does not carry. Three things are out of scope by design and must not be described as checked — the per-file content of `Contents/MacOS/**` (every path there is claimed as this project's own source), the contents of the `Contents/Resources/Worker/**` tree beyond the presence of the helper's own `LICENSE`, `THIRD_PARTY_NOTICES.md` and a `requirements.lock` whose pinned distributions the helper notice names, and the protocol-v2 runtime installed outside the bundle under `~/Library/Application Support/RetouchStudio/AI/runtimes/`, which no bundle audit can see. Use `RETOUCH_ARCH=arm64` or `RETOUCH_ARCH=x86_64` only for a deliberate single-architecture build.

Check the bundle contents:

```bash
du -sh "Retouch Studio.app"                                # ~16 MB light universal; ~1.3–1.6 GB with the helper
ls "Retouch Studio.app/Contents/Resources/Worker"          # only if the helper was bundled; Apple-silicon runtime
find "Retouch Studio.app/Contents" -name '*.pyc'           # must be empty; bytecode is memory-only. Manual, offline-only check: no shipped code path performs this scan at runtime (see the dated addendum in `PRIVACY_AUDIT.md` §3.4).
cat "Retouch Studio.app/Contents/Resources/LICENSE"        # MIT notice travels with the app
cat "Retouch Studio.app/Contents/Resources/THIRD_PARTY_NOTICES.txt"
plutil -extract NSHumanReadableCopyright raw "Retouch Studio.app/Contents/Info.plist"
./Tools/audit-bundle-notices.sh "Retouch Studio.app"       # every app file must have an owner; the helper tree is checked only for its own three notice files (see the scope note in §4)
```

Model weights must not appear inside the bundle. They belong in `~/Library/Application Support/RetouchStudio/AI/models` after the owner approves a download. The on-demand protocol-v2 runtime installs under `~/Library/Application Support/RetouchStudio/AI/runtimes/protocol-v2`; the installer is currently disabled because `AIRuntime.package` is nil, so this build does not install a runtime.

## 5. Signing and notarization

Without a signing identity, `build.sh` signs ad-hoc (`codesign --force --sign -`). That is enough for the build machine and for other Macs where the user approves the first launch, but it is **not** a public, warning-free distribution. The build no longer treats a failed signature as a warning: `codesign` errors and `codesign --verify --deep --strict` failures stop the build.

`build.sh` is identity-aware for the future public build:

```bash
RETOUCH_SIGN_IDENTITY="Developer ID Application: <Name> (<TEAMID>)" \
RETOUCH_ENTITLEMENTS=Resources/RetouchStudio.entitlements \
  ./build.sh release
```

With an identity it signs Hardened Runtime (`--options runtime --timestamp`), applies the entitlements file (empty today: file access and the bundled helper need no exceptions), signs the nested Mach-O files under `Contents/Resources/Worker` first, then the bundle. `Tools/validate-bundle.sh` reports the resulting signature as ad-hoc or Developer ID.

A notarized release requires an Apple Developer ID Application certificate and a `notarytool` keychain profile; neither exists in this repository or on the current machine, and no credential is stored in the repository. Once they exist, use `Tools/notarize.sh`, which refuses to run without `RETOUCH_NOTARY_PROFILE` and a Developer ID signature:

```bash
./Tools/notarize.sh "Retouch Studio.app"          # or a .dmg
```

It submits with `notarytool ... --wait`, staples and validates the result, and runs `spctl --assess`. Until then, release notes must state that the build is ad-hoc signed, light (the current build offers no runtime download; a future approved runtime package would be a separate Apple-silicon download), and opened with **right-click → Open** on first launch.

## 6. Package and publish

The two disk images are light builds. The current build offers no runtime download (`AIRuntime.package` is nil); packaging a future runtime is a separate step, enabled only when an official protocol-v2 package is approved. *(Dated note 2026-11-26: the example filenames below preserve the historical `1.0.0` identity because that block is the procedure that produced the published `v1.0.0` assets; a fresh run from a head with the tracked plist names its artifacts `RetouchStudio-2.0.0-<arch>.dmg`. On the M3 branch (`w5-m3-packaged-acceptance`, commits after `d4ada2ac`) `Tools/make-dmg.sh` additionally refuses to overwrite an existing image or sidecar unless `RETOUCH_DMG_FORCE=1` is set, accepts `RETOUCH_DMG_DIR` for out-of-tree output (default: repository root), and records an absolute image path in the sidecar; those behaviours are not yet on `main`.)* *(Dated correction 2026-11-28: superseded by merge, and the sidecar format itself changed before that merge. `main` is now `fd2ce021` (PR #140 merged 2026-11-28T00:02:16+03:30, on top of PR #139's `11d05952`), and at `fd2ce021` `Tools/make-dmg.sh` writes the portable basename-only sidecar line — `( cd "$OUT_ABS" && shasum -a 256 "$NAME.dmg" ) > "$SIDECAR"` at `:71`, so the record is `<64hex>  <basename>` and verifies next to the image anywhere — while the absolute-path line survives only in the separate `<name>.dmg.sha256.abs` companion (`:72`), whose suffix deliberately falls outside the `release.yml` `*.sha256` glob; the overwrite guard also refuses any of the three output paths that is a symlink even under `RETOUCH_DMG_FORCE=1` (`:42-49`). The "records an absolute image path" wording above was true only of the branch's intermediate commits (`3267174`/`9d20ec4`) and is kept as the 2026-11-26 record.)* That archive is cut from a helper build first:

```bash
RETOUCH_ARCH=arm64 ./build.sh release                 # helper build, source available
./Tools/make-runtime.sh "Retouch Studio.app/Contents/Resources/Worker"
                                         # RetouchStudio-1.0.0-ai-runtime-arm64.zip + checksum
```

Do not publish that archive as installable until an official protocol-v2 package exists. Enabling the installer requires an `AIRuntime.Package` entry (URL, byte count and SHA256) in `Sources/RetouchStudio/Core/AIRuntime.swift`; the current build keeps `package` nil, so no runtime is offered, verified or installed. When an approved package is configured, the app verifies both size and SHA256 before installing under `~/Library/Application Support/RetouchStudio/AI/runtimes/protocol-v2`.

```bash
RETOUCH_ARCH=arm64 RETOUCH_SKIP_WORKER=1 ./build.sh release
./Tools/make-dmg.sh                                  # RetouchStudio-1.0.0-arm64.dmg

RETOUCH_ARCH=x86_64 RETOUCH_SKIP_WORKER=1 ./build.sh release
./Tools/make-dmg.sh                                  # RetouchStudio-1.0.0-x86_64.dmg

# Optional, and never done by CI: the single-file archive some owners prefer.
# This is the step that produced the universal zip published on v1.0.0.
RETOUCH_ARCH=universal RETOUCH_SKIP_WORKER=1 ./build.sh release
ditto -c -k --keepParent "Retouch Studio.app" "RetouchStudio-1.0.0-universal.zip"
shasum -a 256 "RetouchStudio-1.0.0-universal.zip" > "RetouchStudio-1.0.0-universal.zip.sha256"

git tag -a v1.0.0 -m "Retouch Studio 1.0.0"
git push origin main --tags
gh release create v1.0.0 \
  "RetouchStudio-1.0.0-arm64.dmg" "RetouchStudio-1.0.0-arm64.dmg.sha256" \
  "RetouchStudio-1.0.0-x86_64.dmg" "RetouchStudio-1.0.0-x86_64.dmg.sha256" \
  "RetouchStudio-1.0.0-universal.zip" "RetouchStudio-1.0.0-universal.zip.sha256" \
  --title "Retouch Studio 1.0.0" --notes-file Docs/RELEASE_NOTES_1.0.0.md
```

Attach a runtime archive only when an approved `AIRuntime.Package` points at that exact file; an archive without that entry cannot be installed by the app. Each DMG holds the app next to an `Applications` symlink, so installing is one drag. The two per-architecture DMGs and their `.sha256` sidecars are the only macOS artifacts the workflow produces: `Tools/make-dmg.sh` writes `<name>.dmg` and `<name>.dmg.sha256`, and `.github/workflows/release.yml` builds one per architecture (`RETOUCH_ARCH: arm64`, then `RETOUCH_ARCH: x86_64`) beside the Windows zip and MSI. A universal archive is a different, manual thing. The default `./build.sh release` is already universal — `build.sh` runs the self-test natively and again through the Intel slice — and `make-dmg.sh` names its output from `lipo -archs`, so a hand-run universal build yields `<name>-universal.dmg`. What gets *published* is the `ditto` zip above, and `gh release create` lists it explicitly: v1.0.0 carries `RetouchStudio-1.0.0-universal.zip` with its `.sha256` because that release predates `.github/workflows/` entirely (no such directory exists at tag `v1.0.0`, commit `d4e7d58`), so every asset on that page came from this checklist. The consequence for release notes: the two architecture images may be promised unconditionally, a universal archive only for a release whose manual step was actually run. `ditto` preserves the code signature and resource forks; avoid `zip` from the command line for the app bundle.

Before running the tag step above, read **§6.1 of this file** — "What the publish
gate proves — and what it cannot" — which states what a green checksum gate does
and does not prove and what is still unexecuted. *(Dated 2026-11-28: pointers in
these documents are written file-qualified because `§6.1` is not unique:
`Docs/RELEASE_2.0.0_UPSCALER_GATE.md:250`, `Docs/AI_RUNTIME.md:198`,
`Docs/AI_11_ARCHITECTURE.md:202` and others each number a different section 6.1.)*

### 6.1 What the publish gate proves — and what it cannot (dated 2026-11-28)

`.github/workflows/release.yml` has a step named `Verify every checksum before
publishing` inside the `Publish GitHub Release` job. The `artifacts/` directory
it inspects is assembled by `actions/download-artifact@v8` with
`merge-multiple: true` (`:190-194`), so it holds exactly what this same run
uploaded at `:55-62`, `:85-92` and `:154-163`.

**The gate proves self-consistency, not artifact authenticity.** Every payload
it validates and every manifest that names it were produced by the same
workflow run, so a green gate cannot certify that a bytes-to-record match
descends from reviewed source. **The trust boundary is write access to this run's
uploaded workflow artifacts, or to the code that produces them:** anyone able to
place a payload and an allow-listed manifest side by side passes every layer,
because the digest in the record and the bytes it describes come from the same
hand. *(Dated correction 2026-11-28: this sentence originally read "write access
to the release asset store", which is the wrong noun — no layer of this step
reads a GitHub Release. The same sentence in `.github/workflows/release.yml` and
`Docs/CI_GATES.md` was corrected the same day so all three agree.)* The gate's value is catching
**generator and integration accidents** before publication — wrong or missing
checksums, truncated or CRLF-mangled records, a stale payload next to a fresh
manifest, a partial architecture matrix — not adversarial containment.

A second limit follows from where the step sits: it is **pre-publish only**. It
runs before the `Publish` step's `gh release create` (`release.yml:385`), and
nothing after publication re-checks anything, so the gate cannot detect an asset
added, replaced or removed on the release page afterwards. That window is
reachable with the same `contents: write` permission the publish job itself
declares (`release.yml:185`); this workflow never exercises it, and no gate here
would notice.

What it does guarantee, layer by layer. *(Dated anchor reconciliation
2026-11-28: this list was first written against `release.yml` as it landed on this
branch — 347 lines, gate step `:195-319`. The CR guard commit added 29 lines and
a comment-only pass added 11 more, so the file is 387 lines and the step is
`:195-371`. Every `:NNN` below is re-measured at that state. The earlier numbers
were accurate at the revision they named; they are superseded here rather than
deleted, because they were anchor drift on landing and not false claims.)*

- at least one `*.sha256` exists (`manifests=(*.sha256)` at `:305`, refusal at
  `:307`);
- every `*.sha256` passes the `-f` test (`:313`, refusal at `:314`) — and `-f`
  **follows symlinks**, so what is enforced is "a regular file or a symlink to
  one", not "a regular file" — and its name is one of the four uploaded-manifest
  patterns (`is_uploaded_manifest` `:296-304`, patterns `:298-301`, refusal at
  `:318`) — a payload that ships its own
  self-authored `*.sha256` is an unlisted artifact, not a manifest;
- each manifest holds at least one record shaped exactly
  `<64-lowercase-hex>  <name>` (`:325-326`, refusal at `:327`);
- a manifest containing a CR byte anywhere is refused by the gate itself, before
  any verifier is reached (read `:340`, test `:341`, message `:342`);
- each manifest then validates under `sha256sum -c --strict` (`:345`), which is
  what turns a malformed line into a failure instead of a warning;
- every non-manifest entry in the directory, dotfiles included (`dotglob` at
  `:293`), is named by some record and is not a directory (sweep loop `:351`,
  remainder comparison `:361-362`, refusal at `:368`), so
  an unlisted artifact can never publish;
- both mandatory macOS architecture manifests exist (guard `:347`, refusal at
  `:348`);
- directory entries are refused (message at `:353`).

Two residues in that list are stated because they were measured, not because the
gate intends to allow them (probes run 2026-11-28 on macOS 27.2 arm64, the
verbatim step body, `sha256sum (Darwin) 1.0`): a **symlinked payload** passes —
with two legitimate records and both `.dmg` files replaced by links to targets
outside `artifacts/`, the gate exits 0 and prints `OK` for both, because the sweep
tests `-d` only; and a **manifest that is itself a symlink** passes the `-f` test
for the same reason. Neither is a digest bypass: the linked bytes are the bytes the
record hashes, so the gate's self-consistency claim still holds, and
`Tools/make-dmg.sh` refuses to write through a symlinked output path. A `-L`
refusal was deliberately **not** added in this round: it cannot be shown harmless
to every legitimate generator without knowing how
`actions/download-artifact@v8` with `merge-multiple: true` represents a symlinked
artifact member, which is not observable from this checkout. The residue is
documented instead, and is the item to revisit if the artifact action ever starts
producing links.

Operational consequence: a macOS release that is missing either architecture
manifest cannot publish, while Windows absence does not block one —
`windows-app` runs only when the repository variable `WINDOWS_APP_READY` is
`true` (`:125`) and the publish job accepts that dependency as `skipped`
(`:178-179`).

Limits, stated as the step's own honesty comments state them (the comment block
is `:199-292` at this head; `:223-267` was the same block before the CR guard
moved it): the
GNU semantics the gate leans on are not exercised on macOS, so
`Tools/test-release-gate.sh` runs the verbatim step body on ubuntu-24.04 too
(`Docs/CI_GATES.md`); `gh release create "$GITHUB_REF_NAME" artifacts/*`
(`release.yml:385`, previously cited here as `:345`) never expands a dotfile, so a dotfile would be excluded from the
published set rather than published unchecked — the dotfile refusal keeps the
checked inventory equal to the present inventory; and the `Tools/make-dmg.sh`
`.abs` companion
never enters this directory because its suffix falls outside every upload glob.

**CR bytes: what the measurement was, and what changed (dated 2026-11-28).** The
quotation in this paragraph is the pre-guard record, kept verbatim as written at
`3181d93`: "Measured on 2026-11-28 in this checkout (`sha256sum (Darwin) 1.0`,
bash 3.2.57(1)-release): a CRLF manifest is refused by the verifier itself —
`sha256sum:  RetouchStudio-1.0.0-arm64.dmg\r: No such file or directory`, gate
exit 1 — and it is refused with a correct digest exactly as with a wrong one, so
on macOS the refusal is a filename-lookup failure, never a digest comparison;
GNU behaviour remains unmeasured locally." That was true, and it is now no longer
the whole story. The gate refuses a CR-bearing manifest itself, at `:340-344`,
**before** `sha256sum -c --strict` is reached, so the refusal no longer depends on
how a given `sha256sum` treats a carriage return: the checked bytes, the message
(`release: <manifest> contains CR bytes; refusing`) and the exit path are the
gate's own on any platform. Two consequences are worth recording precisely:

- `tr -d '\r'` still normalizes only the record-shape (`:325`) and sweep
  (`:361`) reads, and that is deliberate, and **layer (a) has no fixture coverage of
  its own** — a mutation that drops the CR removal while leaving both awk reads intact
  (`tr -d '\r' < "$manifest" | awk` → `cat < "$manifest" | awk`, both sites) still
  prints `release gate fixtures: PASS (17 runs, 0 bad)`, measured on this tree at
  commit `25cbbdf` (log `/private/tmp/rs-225-logs/70-suite-no-cr-normalise.log`) and
  re-confirmed at this round's code head `341b9e8` with the awk input preserved
  (log `/private/tmp/rs-227-logs/r4-18-nit2b.log`, section 3, case `h1`: `ok=17`,
  `BAD=0`, `release gate fixtures: PASS (17 runs, 0 bad)`, rc 0).
  *(Round-4 NIT-2, dated 2026-11-29: the clause this replaces explained both sites by
  "because the guard fires first". That is the sweep site's reason and not the shape
  site's; the two are inert for different causes. The conclusion — no fixture coverage,
  all the numbers above — is unchanged, and only its cause is now split per site.)*
  The shape read at `:325` does not notice a carriage return with or without a guard:
  its pattern `$0 ~ /^[0-9a-f]{64}  [^ ]/` (continuation at `:326`) is a prefix test with
  **no end-of-line anchor**, and awk's record separator is `\n`, so the CR of a CRLF line
  sits past everything the pattern examines. Measured three ways, in section 2 of
  `/private/tmp/rs-227-logs/r4-19-nit2c.log` and probes p2/p3 of the same pass plus p11 of
  `…/r4-22-nit2d.log`: that pattern applied to one CRLF record exits 0, while an anchored,
  CR-excluding variant `$0 ~ /^[0-9a-f]{64}  [^ \r]+$/` exits 1 on the same bytes and 0 on
  their LF form; with the guard deleted, a gate whose shape site reads
  `cat < "$manifest" | awk` refuses **byte-identically** to one that still reads
  `tr -d '\r' < "$manifest" | awk` (`cmp -s` rc 0, 71 bytes each, both printing
  `sha256sum:  RetouchStudio-1.0.0-arm64.dmg\r: No such file or directory`); and a
  guardless, `cat`-reading shape site with only its pattern re-anchored *does* print
  `holds zero valid checksum records` (rc 1) — the anchor, not the ordering, is what
  blinds this site. The sweep read at `:361` is the opposite case: it **is** CR-sensitive,
  because `substr($0, 67) == want` at `:362` compares the recorded name byte for byte and a
  surviving CR makes it unequal (micro-probe: rc 1 on CRLF, rc 0 on LF). With the guard
  deleted and `sha256sum -c --strict` neutered so the sweep is the only live decision,
  dropping just that site's `tr` turns a correct-digest release into `release:
  RetouchStudio-1.0.0-arm64.dmg is recorded by no manifest` (rc 1, probe p5) while keeping
  it passes silently (rc 0, probe p6). So in the shipped gate the sweep site is inert only
  because `:340-344` exits before `:351` is reached — which is also why removing the two
  `tr` stages cannot turn a fixture red: probes p8–p10 print the guard's own message
  whichever site is mutated, and probe p4 shows that even a correct-digest CRLF manifest
  was refused on this host before the guard existed, by the verifier's filename lookup.
  The *policy* is therefore asserted by the guard, not by the normalisation; the
  `tr` sites are kept as defence in depth. Two controls show the matrix is not
  generally insensitive to this area: deleting the guard block turns exactly one
  fixture BAD (`crlf-manifest-wrong-digest: output lacks 'contains CR bytes'`,
  `FAIL (17 runs, 1 bad)`, log `…/70-suite-no-guard.log`), and deleting the whole
  `tr -d '\r' < "$manifest" | ` stage — which leaves awk with no input file —
  gives `FAIL (17 runs, 11 bad)` (log `…/70-suite-break-tr.log`; the same mutation
  scored 10 bad at `3181d93`, before the CR message assertion existed).
  *(Round-5 SF-3 correction, dated 2026-11-29, executed at head `359072b`. The FIRST of those two
  controls no longer reproduces in the form written above, and it already did not when the sentence
  was committed: `/private/tmp/rs-227-logs/pm-r4-verify.log` section 2, case `M2`, records
  `rc=1`, `ok=0 bad=0`, `early_exit=1` and the single line `gate body extraction failed (CR guard)`.
  Deleting the guard block now aborts the harness before any fixture runs, because the extraction pin
  installed in round 4 sits at `Tools/test-release-gate.sh:142` and greps the extracted body for the
  guard's own message. Re-measured at this head (`/private/tmp/rs-231-logs/r5-22-sf3-reproduction.log`,
  case `s2-guard-deleted`): rc 1, zero stdout lines, zero `ok` lines, NO verdict line, and exactly one
  line on stderr — `gate body extraction failed (CR guard)`. So `FAIL (17 runs, 1 bad)` and
  `crlf-manifest-wrong-digest: output lacks 'contains CR bytes'` stay above as the record of the
  revision where `…/70-suite-no-guard.log` was produced, and must not be read as current behaviour.
  Post-fix behaviour is a named preflight refusal, which is stronger detection than one fixture
  message (a dead guard can no longer be masked by a verifier accident) but is not a fixture BAD.
  The SECOND control does still reproduce exactly: deleting the whole `tr -d '\r' < "$manifest" | `
  stage prints `release gate fixtures: FAIL (17 runs, 11 bad)` with 11 `BAD` lines (same log, case
  `s6-no-tr`), and the `cat` form of both sites, of the shape site alone, and of the sweep site alone
  each still print `PASS (17 runs, 0 bad)` with rc 0 (cases `s3-both-cat`, `s4-shape-cat`,
  `s5-sweep-cat`). The claimed inertness of the `tr` sites is therefore real; only the guard-deletion
  figure moved.)*
- The correct-digest-CRLF case remains **not** a fixture. It is now assertable on
  either platform, but adding it moves the run count to 18 and the literal in
  `.github/workflows/ci.yml:126` must move in the same commit; that workflow file
  is contended by the integration branch, so the case was prepared and verified
  locally (`PASS (18 runs, 0 bad)` with the guard, `FAIL (18 runs, 2 bad)`
  without it) and left uncommitted. GNU `sha256sum` CR behaviour is still
  unmeasured locally, and after this change it is no longer load-bearing.
  *(Round-4 NIT-3, dated 2026-11-29: what the guard changes on the GNU side is a
  **tightening**, and it is stated here as a property of the step's own logic, not as a
  GNU measurement — this host carries `/sbin/sha256sum` = `sha256sum (Darwin) 1.0`, no
  bash 5, no GNU coreutils and no container runtime, so GNU semantics are structurally
  unobtainable here and are deliberately not simulated. Before the guard, the manifests
  the step accepted on GNU were exactly whatever `sha256sum -c --strict` happened to
  tolerate, and the text above recorded only the possibility that GNU "may accept the
  record" for a correct-digest CRLF manifest. If GNU does accept it, that same input is now
  refused by the gate itself at `release.yml:340-344` — pure shell: a `$(< "$manifest")` read
  at `:340` and an `[[ … == *$'\r'* ]]` test at `:341`, no verifier involved — before `:345`
  is ever reached. A guard of
  that shape can only shrink the accepted set; it cannot admit anything the verifier would
  have refused. The accepted set of the shipping pipeline does not move at all, because
  every manifest writer emits LF explicitly: `Tools/package-windows.ps1:42-43` and
  `Tools/package-windows-msi.ps1:87-88` build `$hash + '  ' + $name + `` `n `` and save with
  `[System.Text.UTF8Encoding]::new($false)`, and `Tools/make-dmg.sh:90-91` writes each
  record with `printf '%s\n'`; those three files and `.gitattributes:3`
  (`* text=auto eol=lf`) contain 0 CR lines at this head, measured in
  `/private/tmp/rs-227-logs/r4-20-facts.log` and re-checked for this commit. GNU
  `sha256sum` CR handling therefore stays in the **NOT VERIFIED** bucket below, unmodified
  and no longer load-bearing.)*

The gate's regression face is `Tools/test-release-gate.sh`, whose verdict line
`release gate fixtures: PASS (17 runs, 0 bad)` is asserted literally in
`.github/workflows/ci.yml:126` (job `Platform-neutral Conformance` at `:66`,
step `Run release gate fixtures` at `:118`, invocation at `:121`); that coupling
means any added fixture case must change the workflow literal in the same
commit. None of this
makes a build release-ready: signing is ad-hoc only (§5), there is no Apple
Developer Program membership, and this section exists precisely to record what a
green gate does not prove.

**Status of this section's claims as of 2026-11-28.** `Docs/MASTER_PRODUCT_COMPLETION_STATUS.md:42-45`
is the vocabulary this repository uses for exactly this kind of paragraph: a row
may say **VERIFIED** only when a reproducible result is linked from that
document's §5 ledger, and everything else is **IMPLEMENTED**, **NOT VERIFIED**,
**BLOCKED** or **ABSENT** — and this branch line additionally writes **NOT RUN**
for evidence a CI job could produce but has not. Applying those buckets,
honestly, to what is written above:

- the layer-by-layer guarantees and the two measured residues: **NOT VERIFIED**
  in that strict sense. Each was executed on this checkout against the verbatim
  extracted step body (17 fixtures, plus the mutation probes named above), so the
  results are reproducible here, but the evidence lives under
  `/private/tmp/rs-225-logs/` and is linked from no §5 row;
- "the GNU semantics are exercised where they will run": **NOT RUN**. The
  registration exists (`ci.yml:118-126` on ubuntu-24.04), and no run of this
  branch has executed it in this round, because CI and GitHub operations were out
  of scope;
- the end-to-end tag path (`check-versions.sh` → artifacts → gate → `gh release
  create`): **BLOCKED**, owner-reserved; no tag was minted and nothing was
  published, so release readiness remains **BLOCKED**;
- GNU `sha256sum` CR handling and any container/Linux behaviour: **NOT VERIFIED**
  and deliberately not inferred from the Darwin measurements;
- the correct-digest-CRLF fixture: **ABSENT** from this branch — prepared,
  locally verified at 18 runs, left uncommitted because of the paired `ci.yml`
  literal;
- line anchors **into** this document: two code comments cite
  `Docs/RELEASING.md:186` for the runtime size figure
  (`Sources/RetouchStudio/Core/AIRuntimeInstaller.swift:521` and
  `Tests/RuntimeTransferTests.swift:245`, which pins
  `let documentedDownload: Int64 = 390_000_000`). That anchor was already false
  at this branch's base: `git show 3181d93:Docs/RELEASING.md` line 186 is
  "never enters this directory because its suffix falls outside every upload
  glob.", and the same mis-anchor is recorded against an earlier head in
  `Docs/RELEASE_2.0.0_READINESS.md:2925-2929`. The sentences those comments mean
  are the two ~390 MB statements, which sit at `:209` and `:273` at the base and
  at `:312` and `:376` here — this section's growth moved each of them by 103
  lines. **NOT VERIFIED** as a live contract: nothing reads these line
  numbers at build or test time, so no check fails when they drift, and the
  figures themselves still agree with `AIRuntimeDiskPreflight`. Repairing the
  anchor means editing a Swift source and a CI-pinned test file, which is outside
  this round's file scope, so it is filed as a ticket here rather than
  half-corrected from the documentation side alone.
  *(Round-4 SHOULD-FIX-1, dated 2026-11-29: the "here" pair in the sentence above is false
  at the shipped head, and the shift is not 103. Measured per revision with `grep -n` on
  each blob's distinguishing wording — `would be about 390 MB` and `optional ~390 MB` — as
  recorded in `/private/tmp/rs-227-logs/r4-13-390revs.log`: tier base `fd2ce021`
  `:128`/`:192`; `3b34087` `:137`/`:201`; merge-base `3181d93` and `25cbbdf`
  `:209`/`:273`; `2bf0243` and `d4a8fb8` `:312`/`:376`; `920b64c`, the reviewed head
  `dc13655` and this round's code commits `:329`/`:393`. So `:209`/`:273` was correct for
  the revision that sentence calls the base and is kept, `:312`/`:376` was correct only
  from `2bf0243` to `d4a8fb8`, and the distance from `3181d93` to the head this branch was
  reviewed at is 120 lines, not 103: `920b64c` grew this file by a net 17 lines (diffstat
  18 insertions, 1 deletion) after the sentence was written, which is how it rotted.)*
  *Round-4 second sentence, same date, and computed from the tree being committed rather
  than from the measurement above — which is the discipline the sentence it corrects
  skipped: at this round's head this file is 466 lines, and the two statements sit at `:398`
  and `:462`, both re-measured with `grep -n` after the paragraph above was inserted, since
  that insertion moves them by its own length. Note that `grep` now answers twice per
  pattern here: the first hit is this correction quoting the wording, the second is the
  statement itself. Repairing the Swift-side mirror remains a ticket, not a doc edit.*

Release notes should include:

- what changed, and the minimum macOS version (14.0);
- that the build is ad-hoc signed, with first-launch instructions;
- that the editor runs on Intel while the AI tools require Apple silicon and a runtime that the current build does not offer;
- that the current build offers no runtime download; a future approved protocol-v2 runtime would be about 390 MB and fetched only after its size and SHA256 are shown, and models are always downloaded separately;
- the SHA256 of every archive;
- a link to `PRIVACY_AUDIT.md` for the network claim.

### 6.2 What round 6 changed about the gate's own test — and did not change (dated 2026-11-29)

SEC-HYGIENE round 6 edited only `Tools/test-release-gate.sh` (the fixture harness that
`ci.yml:121-126` runs and greps) plus these two documents. `.github/workflows/release.yml`
is byte-identical to `3a74d70973469896f1f8e34ac6a7be7aa73a8f74`, `.github/workflows/ci.yml`
to `ab5080d1aa3ccd47b1087faf63e00cb3ba485176`, and the gate step is still `:195-371` with
the same code-only body digest `8cb906b470f300f95a8e9d0583a38602c142e9259a56a507285663c3f1163da3`
over 69 lines. So **nothing in §6.1 above changes**: the gate still proves self-consistency
of one run's `artifacts/` directory, not artifact authenticity, and the trust boundary stays
"write access to this run's uploaded workflow artifacts, or to the code that produces them".

What did change is how much the *harness* is worth as evidence. Before round 6 it certified
text found inside an awk window selected by step-name match, so nine single-line edits to
`release.yml` (`if: false`, `continue-on-error: true`, moving the step after `Publish`, a
skipped decoy copy of the step, a decoy copy as its own job) left it printing
`release gate fixtures: PASS (17 runs, 0 bad)` with a clean stderr about a step Actions would
not execute, or would execute differently. It now certifies the step the runner actually runs:
a unique step header, gate-before-Publish ordering inside the release job, no step-level
`if:`/`continue-on-error:`/`env:`/`shell:` and a `[run:]`-only key signature for the gate
region, a single `run:` key for `Publish`, the release job's folded condition read back
whole-block, a window that cannot reopen, and a count read-back that fails closed on a
digit-free, mismatched, duplicated or no-op'd advertisement.

*(Dated correction 2026-11-29, round 7: the sentence **"It now certifies the step the runner
actually runs"** is false as written and is superseded by §6.3 below. Round 6's new refusals
compared canonical literal text, so YAML-equivalent spellings of the same step key walked past
them while the harness still printed `release gate fixtures: PASS (17 runs, 0 bad)` with 0 stderr
bytes and the frozen `ci.yml:126` literal matched. The PM reproduced 11 such rows; the load-bearing
one is a single quoted line — `        "if": false` under `Assert the tag matches the version
sources` (`release.yml:188`) — which skips the version assertion on a real `v*` tag push and leaves
the gate green. Exact reproduction: `/bin/bash /private/tmp/rs-242-pm/r7-run.sh`, table
`/private/tmp/rs-242-pm/logs/r7-matrix.tsv`. The claim holds only of the round-7 census, and even
that is bounded in the ways §6.3 names. A second overstatement in the same paragraph: "**nine**
single-line edits" measures as **seven** workflow-only routes at the base head — `s-if-false`,
`s-continueerr`, `s-move-after`, `d-skip-del`, `d-skip-kill`, `d-job-del`, `d-job-kill` — and only two
of those seven (`/private/tmp/rs-235-bin/mutate6.py:391-392`) are the single-line insertions that
sentence implies: `s-move-after` is a multi-line move, and each `d-*` route is two edits (a decoy
block insertion plus a guard kill or deletion). The
round-6 addendum in `Docs/CI_GATES.md` already said seven; §6.2 did not.)*

Two limits are honesty requirements for any wording about this gate, both recorded in full in
`Docs/CI_GATES.md` (round-6 addendum, KL-7 and KL-9):

- Three coordinated edits — add `if: false` to the gate step and delete the two structure
  assertions that name it — still mint a green matrix over a step that never runs. The
  measured floor for "certified bytes ≠ executed bytes" is 3, and for "dead CR guard with a
  green matrix" it is 4. Both need write access to this repository, which is the same
  boundary §6.1 already names.
- The harness now *prints* the digest of the body it tested, but nothing asserts it: `ci.yml`
  is byte-locked, so binding CI to that digest is a filed follow-up (one `grep -qxF` line)
  that must first be proved stable on a real `ubuntu-24.04` runner. GNU `sha256sum`
  behaviour, live CI, and packaged or live update acceptance remain **NOT VERIFIED**.

### 6.3 What round 7 changed, and what it still cannot prove (dated 2026-11-29)

Round 7 re-ran round 6's falsification against round 6's own tip (`20695fec93`) and confirmed the
refutation this section had to carry: the harness refusals for step and job keys compared **canonical
literal text**, so YAML-equivalent spellings bypassed them while the baseline verdict still printed
`release gate fixtures: PASS (17 runs, 0 bad)` over 0 stderr bytes and the frozen `ci.yml:126` literal
matched. Eleven bypasses were measured green at that tip — quoted keys (`"if": false`,
`'if': false`), a space before the colon (`if : false`), an explicit key pair (`? if` / `: false`), a
merge key (`<<: { if: false }`), `"continue-on-error": true`, `"if": always()` on `Publish`, a second
job-level `if:` (plain and quoted, which YAML resolves last-wins against the first that round 6 read),
the quoted `if:` on `Assert the tag matches the version sources`, and a neutralised `BAD` counter
combined with a flipped expectation. Every spelling is named rather than trusted: `        if: false`,
`        "if": false`, `        'if': false`, `        if : false`, an explicit key pair, `<<: { if: false }`,
`        "continue-on-error": true`, `        "if": always()` on `Publish`. The load-bearing single edit is
`        "if": false` under `Assert the tag matches the version sources` (`release.yml:188`), which skips
the version assertion on a real `v*` tag push while the gate stays green. That is the exact
single-edit class §6.2 claimed to have closed.

What round 7 replaced, all in `Tools/test-release-gate.sh` (`.github/workflows/release.yml` and
`.github/workflows/ci.yml` stay byte-identical to `3a74d70973469896f1f8e34ac6a7be7aa73a8f74` and
`ab5080d1aa3ccd47b1087faf63e00cb3ba485176`):

- one structural census of the release job (`:377-400` pins, `:401-588` awk scanner, `:584-588` relay)
  enumerating 4-space job keys and 8-space step keys, quote-normalising keys, comparing a **multiset**
  against the pinned set, and refusing any shape it cannot resolve (explicit key, merge key,
  unterminated quote, multi-word plain key, tab indentation). No step key is matched as literal text
  any more, so the bypass space is closed by construction rather than by enumeration; the two
  round-6 layers stay in place and still fire — the deny-list (round-6 `:143-152`, here `:282-291`) and the
  `[run:]`-only allow-list (round-6 `:172-179`, here `:311-318`), each observed refusing at this head:
  `gate-if-false`, `gate-continueerr`, `gate-env`, `gate-shell`, `pub-if-false`, `comb-if-cont` in
  `/private/tmp/rs-244-bat/logs/pm32.tsv`.
- every step of the release job certified, not just the gate: pinned step count, pinned step-name
  allow-list, per-step normalised key-set signature, the assert-tag `run:` literal, the artifact
  `with:` children (`path=artifacts`, `merge-multiple=true`), the `Publish` `env:` children
  (`GH_TOKEN=${{ github.token }}`), plus job-level `name`, `needs`, `runs-on`, `timeout-minutes` and
  the `permissions:` sub-map — which closes the reviewer's `j-needs-cut`, `j-perm-actions`,
  `j-perm-idtoken`, `j-perm-quoted`, `j-env`, `j-cone`, `j-defaults` family. A second job-level `if:`
  of any spelling is now refused, and the folded condition is compared as a normalised value, so the
  duplicate-key class in §6.2's job paragraph is closed too.
- self-certified tallies (`:848-862`, `:1034`): every BAD line is written to `$WORK/bad.lines` and the
  printed bad-count comes from `wc -l` on that marker, cross-checked against the `^BAD ` lines in the
  captured stream and against `RUNS`; PASS now requires an empty marker, a matching `ok.lines` count,
  the pinned fixture-name set, the pinned run-line count and the advertised `# Properties proven`
  header. Measured on the same mutation at both tips: neutralising `BAD=$((BAD+1))` and flipping one
  expectation printed `release gate fixtures: PASS (17 runs, 0 bad)` with `rc 0` at `20695fec93` while a
  `BAD` line sat in the same stdout (`pm11-r6tip.tsv`, row `bad-neutralize-plus-flip`: `ok=16 bad=1`,
  literal matched), and prints `release gate fixtures: FAIL (bad tally disagrees: counter=0 marker=1
  captured-stream=1)` with `rc 1` at this head (`pm12.tsv`, same row). A dead counter, a dead marker
  writer, a deleted fixture call or a flipped expectation now
  disagree with something other than a constant.
- a shield self-census (`:104-240`, 52 `# @pin` rows, pinned row total at `:159`, enforced twice — the
  named refusal at `:233-240` and the pre-verdict positive-evidence guard at `:1088`): deleting a
  guard block, rewriting its text, or rewriting this census's own table makes the script refuse in
  its own name instead of silently certifying less.

Measured at this head, with per-row tables, SHA-256s and reproduction commands in
`Docs/CI_GATES.md` (round-7 addendum): all 11 PM bypass rows refuse **by name**
(`/private/tmp/rs-244-bat/logs/pm12.tsv`, `f463d41b…`), the job-level family refuses 17 of 20 rows
(`j5f.tsv`, `e0afac3d…`; its 3 greens are the no-op control and two spelling-equivalence controls
`j-needs-quoted` and `j-comment`), the 33-row PM round-6 matrix gives 30 refusals and 3 explained greens
(`pm32.tsv`, `4c65dea7…`), the deletion family gives 17 refusals of 20 rows (`n5u.tsv`, `1082bee5…`; its two
greens and one no-verdict row are registered below and in the addendum), and the tester's 23
line-number-anchored rows re-anchored by content all refuse (`m241r2.tsv`, `013c50e9…`, 0 apply failures).
The pristine harness output is byte-identical to round 6's (`/private/tmp/rs-244-bat/r7.out`
sha `6fd9e20c…`, same as `r6.out`; stderr empty; `rc 0`; 17 `ok`, 0 `BAD`).

What round 7 did **not** achieve, stated as limits rather than as follow-ups:

- The census proves the workflow *shape* the harness tested, under a local parser's reading of YAML.
  Whether the hosted Actions parser binds `"if": false`, `'if': false`, `if : false`, `? if`/`: false`
  and `<<: { if: false }` exactly as PyYAML 6.0.2 and ruby Psych `3.1.0` do is **NOT VERIFIED**; no
  workflow was pushed, dispatched or run for this round.
- Deleting the census together with its enforcement relay — 14 distinct edits across 2 files
  (1 workflow line, 3 harness spans of 189/10/8 lines, 8 orphaned table rows, the pinned total and its
  own row) — is still **GREEN** (row `n5-kill-census-full`). The self-census raises the deletion floor
  from round 6's 3 edits to 14; it does not close the deletion class, and no self-referential script
  can. Closing it needs a witness outside the file: one `sha256sum -c --strict` line against a tracked
  `Tools/test-release-gate.sha256` in the frozen `ci.yml` gate step, which is **BLOCKED** because
  `ci.yml` is byte-locked for this round.
- A harness edit that breaks bash parsing exits **0** and prints no verdict (row
  `c-kill-pin-enforcement`: `syntax error near unexpected token 'fi'` at `:219`, empty stdout,
  `rc 0`). Under `set -euo pipefail` with an `EXIT` trap that is a real bash behaviour, so the only
  thing that turns it into a CI failure is `ci.yml:126` asserting the PASS literal — a status code
  alone would not. That coverage is a reading of the frozen workflow text, not an observed runner
  result.
- `BAD`-only mutations on an otherwise clean tree can still pass while they are dead code
  (`bad-never-incremented`, `n2-bad-never`, `n2-bad-never-all7`): with nothing to count, a neutralised
  counter agrees with its markers. Every paired row that creates a real disagreement
  (`bad-neutralize-plus-flip`, `n2-bad-never-all7-plus-flip`, `n2-bad-never-marker-blind`) refuses with
  the three-way counts named. Registered as a hole, not as a fix.
- Release readiness is unchanged by this round: the gate still proves self-consistency of one run's
  `artifacts/` directory, §6.1's trust boundary still holds, and nothing here is CI or release
  evidence. GNU `sha256sum` semantics, live CI, live and packaged update acceptance remain
  **NOT VERIFIED**.

### 6.4 What round 8 changed, and what it still cannot prove (dated 2026-11-29)

Append-only addendum. Nothing above is deleted or re-worded, because each claim was true of the
file as round 7 wrote it; four of them were wider than what round 7 actually pinned, and they are
quoted and bounded below rather than corrected in place.

Scope of this round: `Tools/test-release-gate.sh` and these two documents.
`.github/workflows/release.yml` (blob `3a74d70973469896f1f8e34ac6a7be7aa73a8f74`),
`.github/workflows/ci.yml` (blob `ab5080d1aa3ccd47b1087faf63e00cb3ba485176`), `Tests/run.sh`,
`Tests/UpdateNetworkTests.swift` and `Sources/RetouchStudio/Core/UpdateVerification.swift` are
byte-identical to `c286c4d`, proven by `git rev-parse` at the round-8 head and recorded in
`Docs/CI_GATES.md`. No Swift, no build, no app-code change, no CI behaviour change, nothing pushed,
tagged, merged, opened or published.

At the round-8 head the harness is 1647 lines carrying 151 `# @pin` rows (table `:183-333`, pinned
row total at `:182`), sha256 `eb1f844752775cbccecc01e425327b88db2f93042848777422fb87d926265a04`,
and its baseline output is unchanged in kind: `rc 0`, exactly 17 `^ok` lines, 0 `^BAD` lines, 20
stdout lines, **0 stderr bytes**, and the frozen literal
`release gate fixtures: PASS (17 runs, 0 bad)`. The gate body digest it prints is still
`sha256:8cb906b470f300f95a8e9d0583a38602c142e9259a56a507285663c3f1163da3`. The fixture count did not
move: R8-4's per-class payload discrimination runs inside the existing `extra-unlisted-payload`
slot, so there is no 18th run.

The four over-broad sentences, and their bounds:

1. `:499` — "No step key is matched as literal text any more, so the bypass space is closed by
   construction rather than by enumeration." That construction covered the *step keys of the release
   job*, which is the only region the round-7 walk entered. Independent re-measurement at
   `c286c4d` refused none of the shapes outside it: an inserted or appended second job
   (`m2-insert-job`, `m2-append-job`), `on.push.tags` widened to `*` (`c-tags`), workflow
   `permissions:` widened (`c-perm`), a workflow-level `env:` (`c-env-inject`), job `defaults:`
   (`c-defaults-arch64`, `c-defaults-python`), `continue-on-error:` in the Windows core job
   (`c-conterr-wincore`), `if: true` on `windows-app` (`c-if-true-windows-app`), the upload glob
   widened (`c-glob-widen`, `release.yml:60`) and a build command replaced by a no-op
   (`c-build-noop`, `:52`). Round 8 widens the walk to the whole file: top-level key set,
   `on.push.tags`, workflow-level `permissions:`, "no workflow-level `env:` and no `jobs.*.defaults:`",
   the job-name multiset, "exactly one job contains `gh release create`", "`continue-on-error:`
   appears nowhere", the verbatim `windows-app` `if:` value, and the upload-path/build-command
   values. All 11 rows now refuse by name, and every comparison is over text, never over an
   arithmetic result — the round-6 lesson that a numeric test on a mangled value takes the false
   branch and prints PASS.
2. `:524-527` — "deleting a guard block, rewriting its text, or rewriting this census's own table
   makes the script refuse in its own name instead of silently certifying less." True for the blocks
   round 7 listed there. Seven single-line deletions were measured green at `c286c4d` (exit 0, the
   certified literal, 0 stderr bytes): `h-kill-runcounter`, `h-kill-badtally`, `h-kill-oktally`,
   `h-kill-fixturecensus`, `h-kill-badcountgate`, `h-kill-hdrreadback`, `h-kill-crosschecks-all`.
   Round 7 pinned the blocks that *write* the markers and counters and assumed the lines that *read*
   them. Round 8 pins those conditions and the FAIL sentences they print, and pins the compared
   **values** as well (`WF_*_PIN="…"`, `PUB_HDR="      - name: Publish"`, `GATE_EXIT1_PIN="8"`,
   `GATE_EXIT0_PIN="0"`), which turns "constant deleted" into a named missing fragment instead of a
   `set -u` death and "constant rewritten" into a table-versus-file disagreement. All seven rows now
   refuse with the named missing fragment, for example
   `release gate shield self-census: this script must contain [if [ "$RUNS" != "$run_stream" ]; then]`
   followed by `exactly 1 time(s) and contains it 0 -- a check was deleted, duplicated or rewritten`,
   with the fragment different per row.
3. `:530` and `:534` — "all 11 PM bypass rows refuse by name", "the deletion family gives 17
   refusals of 20 rows". Those are counts over round-7 row sets produced by round-7 drivers at the
   round-7 head; they are not a bound on the bypass space, and the round-7 battery's own two greens
   and one no-verdict row are registered below §6.3. The round-8 numbers to read alongside them are
   `r8-final.tsv` (72 rows, sha256 `c84cb6bd57f8a525ca1a6e63e096e8ff04245ee0c9bd1da99750e18f337d007d`):
   68 rows refuse by name, 2 refuse with a verdict line and no literal, 2 are green controls
   (`ctrl-none` and a comment-only insertion), 0 rows failed to apply.
4. `:554` — the "`rc 0` with no verdict" limit is unchanged by round 8 and is not claimed as fixed.
   An edit that breaks bash parsing still exits 0 printing nothing, and only `ci.yml:126` asserting
   the PASS literal makes the step red. What round 8 adds is adjacent and narrower: the extracted
   gate body is censused for its own fatal refusals (8 `exit 1`, 0 `exit 0`, both pinned), so the
   `probe-y03exit` shape — the sweep's fatal `exit 1` rewritten to `exit 0` — is named before any
   fixture runs (`… the extracted gate carries 7 fatal exit-one statements, the pinned count is 8 …`).

Three mechanisms in this file are new rather than widened, and each is falsified in the round-8
battery by deletion, duplication and neutralisation rows:

- The Publish step body is read out of the frozen file and asserted part by part (`:1047-1087`,
  header constant at `:380`): the `gh release create "$GITHUB_REF_NAME" artifacts/*` command, the
  `--title` flag, the `--notes-file` flag, the fatal missing-notes guard, and `set -euo pipefail` as
  the first executed line, in the pinned step order. At `c286c4d` a no-op publish (`b-d27`) and the
  three-line deletion that carried the release name (`b-d31`) both left the harness green with an
  unchanged gate-body digest. The harness does **not** execute this body: `gh` is never invoked, no
  release is created, no network is touched.
- Unlisted-payload discrimination is proven per artefact class by running the extracted gate once
  per class inside the existing slot (`run_class_slot()` `:1443-…`, call at `:1511`). Seven payloads
  are seeded — `stray.bin`, `-arm64.dmg`, `-x86_64.dmg`, `-windows-x64.zip`, `-windows-x64.msi`,
  `-x64.zip`, `-x64.msi` — and each gate run must exit non-zero **and** name that payload; a class
  the gate accepts is a `BAD` line that lists it. The task named `-x64.zip`/`-x64.msi`; the shipped
  generator writes `-windows-x64.…`, so both spellings are seeded rather than one. The runtime probe
  that proves the discrimination is real (not a grep over text) is `pm-r8-probe.sh`, and it is the
  reason this class cannot be closed by assertion text alone: widening `is_uploaded_manifest` makes
  the matching *payload* self-exempt at `release.yml:317`, so the gate exits 0 on an unchecked
  binary — measured `rc 0` with no refusal at `c286c4d`, measured `rc 1` with the named refusal at
  this head, and measured `rc 0` again with `SMUGGLE=none` at both.
- The upload↔allow-list sync rule ties `WF_MANI_PIN` to the upload glob and to the arms of
  `is_uploaded_manifest`. `n-allowlist-ladder` is where a coordinated widening dies, naming
  `the uploaded manifest 'RetouchStudio-*-arm64.dmg.sha256' is not an is_uploaded_manifest arm`.
  Deepening that ladder until every static pin is satisfied (`n-y03-coord5`, five edits) is caught
  only by executing the extracted gate: it prints two `BAD` lines naming the payloads the gate
  accepted — (wrapped for page width; the first `BAD` line is a single physical line)

  ```text
  BAD extra-unlisted-payload (7 payload class(es) run, accepted-stray.bin
    accepted-RetouchStudio-9.9.9-arm64.dmg accepted-RetouchStudio-9.9.9-x86_64.dmg
    accepted-RetouchStudio-9.9.9-windows-x64.zip accepted-RetouchStudio-9.9.9-windows-x64.msi
    accepted-RetouchStudio-9.9.9-x64.zip accepted-RetouchStudio-9.9.9-x64.msi)
  BAD dotfile-payload: rc=0 expected nonzero
  ```

  and then the verdict `release gate fixtures: FAIL (fixture census is […], the pinned list is […])`
  because those two fixtures lost their `ok` lines. That is the strongest evidence in this round that
  R8-4 is a check and not a comment.

Trust boundary, restated because round 8 does not move it: this harness proves the *internal
consistency* of the `artifacts/` directory that the same job produced, under the workflow shape the
harness itself read from the frozen file. It does not authenticate anything. It has no key, no
signature check and no independent view of the artifact store; a gate that is happy about a
directory of files it made seconds earlier in the same job is a self-check, not an attestation. An
attacker who can rewrite `Tools/test-release-gate.sh` can already rewrite the code that runs before
it. The value of the pins is that they make a *silent* narrowing loud for the honest maintainer and
the reviewing teammate, and the residual classes that need a witness outside this file — coordinated
guard-plus-pin rewrites, the absent CI-side digest assertions over the harness and over the gate body
digest `sha256:8cb906b4…`, and the multi-edit ladder route — are listed with their measured floors
in `Docs/CI_GATES.md` (dated 2026-11-29 residual list). They are **BLOCKED**, not fixed: each needs a
write to `ci.yml`, which this round has byte-locked.

### 6.4b What round 9 changed about the gate's own shield, and what it still cannot prove (dated 2026-11-29)

Append-only. §6.1 through §6.4 stay exactly as their authors wrote them; where a sentence there is
narrower than the code it described, the correction lives in `Docs/CI_GATES.md` (SEC-HYGIENE round 9,
§1) and is summarised here in release terms.

Branch `sec-hygiene-remed-r9`, worktree `/private/tmp/rs-256-remed-r9`, three ordinary commits from
`66350f06ac5e6d399d6781ba044ee4feee0bd1fd` (`a245892b…` → `21d7a727…` → this docs commit; no amend, no
rebase, no push). One file changed in code: `Tools/test-release-gate.sh`.

1. **Release behaviour is bit-identical, not merely equivalent.** Before any edit, after each commit,
   and after these documents, a fresh `git archive` copy of the head ran the harness and produced the
   same 20-line stdout stream, byte for byte: sha256
   `1eeb78647bbdf5218e8d71b5c64ddf80d07bcdfe2a38cbaba5e78cc8692ae8e2`, `rc 0`, 17 `ok`, 0 `BAD`, 0 stderr
   bytes, the `ci.yml`-pinned literal `release gate fixtures: PASS (17 runs, 0 bad)`, and the unchanged
   informational lines `release gate body digest: sha256:8cb906b470f300f95a8e9d0583a38602c142e9259a56a507285663c3f1163da3`
   and `code_lines=69 raw_lines=175`. The fixture count is still exactly 17, `FIXTURE_NAMES` is
   unchanged, and `ci.yml`, `release.yml`, `Tests/run.sh`, `Tests/UpdateNetworkTests.swift`,
   `Sources/RetouchStudio/Core/UpdateVerification.swift` are byte-identical to the base head (blobs
   `ab5080d1aa3ccd47b1087faf63e00cb3ba485176`, `3a74d70973469896f1f8e34ac6a7be7aa73a8f74`,
   `09cd89cc4faaf63c63deb28b959aa4353da5bd2c`, `65e9c3bc173893021b109acf03682fe8eb1cc0a8`,
   `b624530c23da82d9e36f7df76b6528a6b9b877d9`). Nothing published, tagged, downloaded, signed, or run on
   a runner changes because of this round.
2. **What got stronger.** The shield now polices itself in two ways it did not before. Its witness corpus
   is code-only, so a comment can no longer stand in for a check: the round-8 head certified a mutation
   that deleted the Publish-body assertion block and appended `# census-witness: …` lines carrying the
   fragments the table counts; at this head the same mutation refuses with 3 584 stderr bytes naming
   `pub_body="$(awk -v h="$PUB_HDR"`. And 27 new table rows (151 → 178, `SELF_CENSUS_ROWS_PIN` moved in
   the same commit) pin the lines that *decide* verdicts rather than the prose that reports them, so the
   single-line neuters that certified silently at round 8 — the census comparison, the census total
   guard, the scanner's verdict emission, the whole-workflow `STATUS\tbad` tail, and hard-coding the
   extracted gate's `exit 1`/`exit 0` measurement — are each refused by name at round 9. Measured
   before/after on one driver: 7 decision shapes moved from silent certification to a named refusal, 8
   already-refused shapes still refuse, the 8-edit v6 chain moved from a verdict-failure (15 `ok`, 2 `BAD`,
   literal absent) to a refusal raised before any fixture runs, and 22 of the 56 replayable single-line
   deletions that used to print the literal now refuse. Those counts come from a second run of the BEFORE
   leg that uses the battery's own disposition rules verbatim; the first run's table is preserved on disk
   and `Docs/CI_GATES.md` §3 records the single label that moved and why.
3. **A second reader, with its limit stated.** The census cannot audit its own reading, so a
   `grep -cF`-based witness block now re-reads the same bytes in a language the census does not police
   and refuses if the six structures it counts are not exactly the six it expects. It is what catches the
   8-edit v6 chain statically (422 bytes, before any fixture runs) where round 8 only caught it after
   seven fixtures had already been declared ok. Its own residual is named: deleting the witness **and**
   every table row that describes it, with the total retotalled, is still internally consistent and
   prints the literal (row `xw-coordinated`). Nothing inside a file can see that.
4. **Residual classes, unchanged or newly recorded — none of them is described as fixed here.**
   * Coordinated guard-plus-pin rewrites, and the absence of any CI-side digest over the harness or over
     the printed gate-body digest: the only real closure is a `ci.yml` step running
     `sha256sum -c --strict Tools/test-release-gate.sha256` plus a `ci.yml`-side assertion of
     `sha256:8cb906b4…`. Prepared, **not applied**, **BLOCKED**: `ci.yml` is byte-locked in this scope and
     a push needs the owner's credentials, which no member of this team holds.
   * **Byte laundering into inert executable statements** — a guard made unreachable while its exact
     bytes stay live inside `  : "<fragment>"` or `printf '%s\n' '<fragment>' >/dev/null`. Rows
     `prose-quoted-guard`, `badgate-laundered`, `badgate-laundered-only` print the literal at **both**
     heads, so this is a pre-existing class that round 9 neither opened nor closed. The minimum fix
     (indentation-exact witness patterns and anchored census fragments) changes the matching semantics of
     all 178 rows and therefore needs every `want` re-measured in its own commit; it is deferred, not
     forgotten.
   * `rc 0` printing nothing, and the parse-error-exits-0 shape, remain caught only by `ci.yml:123-126`,
     which asserts the literal in a separate step from the run step — a reading of the frozen workflow,
     not observed runner behaviour.
   * Single-line deletions of prose, message emitters and tool-discovery fallbacks stay inert on a clean
     tree; three of them inside the self-census were re-tested together with a real gate sabotage and all
     three were refused by name, so the decoration is not a hiding place for that route.
5. **Trust boundary, restated because round 9 does not move it either.** This harness proves the internal
   consistency of the `artifacts/` directory the same job produced, under a workflow shape it reads from
   a file it is also trusting. It has no key, no signature, and no independent view of the artifact
   store: it authenticates nothing. What the pins buy is narrower — a *silent* narrowing becomes a loud,
   named failure for the honest maintainer and the reviewing teammate, and the coordinated-edit floor
   rises for the census, the verdict tails and the gate-body measurement. All of it is local evidence on
   macOS 27.2 arm64 with `/bin/bash` 3.2.57 and BSD `awk`/`sed`/`grep`; **no CI, Windows, Ubuntu or
   runner behaviour was observed, and no statement above is a CI claim.** 2.0.0 remains unreleased, and
   the release-readiness statement in §6.1 is unchanged.

### 6.4c What round 10 changed about "would CI notice", and the promise this round was asked to make testable (dated 2026-11-29)

1. **Why this section exists.** The round-10 brief asked for `Docs/RELEASING.md:729-730` to be corrected
   because, in the brief's words, those lines "say 'the contract cannot be disabled by editing one line'".
   **That sentence is not in this file, and no edit was made to a claim that does not exist.** What those
   lines actually say, verbatim, is §6.4b item 3: "A second reader, with its limit stated. The census cannot
   audit its own reading, so a `grep -cF`-based witness block now re-reads the same bytes in a language the
   census does not police and refuses if the six structures it counts are not exactly the six it expects."
   The nearby promise that *is* load-bearing, and that this round had to either keep or discharge, is §6.4b
   item 4's first bullet: the only real closure for the missing CI-side digest was "a `ci.yml` step running
   `sha256sum -c --strict Tools/test-release-gate.sha256`", and it was recorded **BLOCKED**.
2. **The BLOCKED closure is no longer blocked, and it needed no `ci.yml` edit.** `ci.yml:118-121` already runs
   `./Tools/test-release-gate.sh` under `set -euo pipefail`, and `ci.yml:128-135` already fails the job on any
   tracked change. So the harness now performs that verification itself, at startup, over five tracked
   witnesses — `Tools/test-release-gate.sha256`, `Tools/ci-contract.sha256`,
   `Tools/release-contract.sha256`, `Tools/ci-workflow.sha256`, `Tools/release-workflow.sha256` — plus a
   `git hash-object` comparison of both workflows against the `ci_blob`/`rel_blob` rows of
   `Tools/release-contract.tsv` (`ab5080d1aa3ccd47b1087faf63e00cb3ba485176` and
   `3a74d70973469896f1f8e34ac6a7be7aa73a8f74`), plus a 39-rule statement-level contract in
   `Tools/ci-contract.py`. `sha256sum -c --strict` was probed on this host rather than assumed: 15 rows,
   all as expected, log sha256 `2e7fda4a0c17a4e8bc66081334b6a812f2219d871053941ab93d24d1f6db379b`, which is
   also how the design learned that an **empty** manifest exits 0 and that a malformed line without
   `--strict` is a warning rather than a refusal. Full detail, tables and reproduction commands:
   `Docs/CI_GATES.md` §2-§6 and `Docs/SECURITY_AUDIT_2026-11.md`.
3. **The one-line claim, made testable in place of the sentence that was never here.** Not "cannot be disabled
   by editing one line" — that is unfalsifiable as written and round 10 does not assert it. The testable form,
   rewritten once at this head (dated 2026-11-29, after `r10-launder.py` measured the sixth row): *deleting the
   ci.yml assertion step — alone, or together with the harness's contract invocation, or through nine
   coordinated escalating edits across five tracked files — is refused and never reaches a green run; making
   the same step **inert while keeping its bytes** is refused for the first three edits and then does reach a
   green run, at six.*
   Both halves are measured, not argued. Battery rows: `q1`-`q17`, `b1`, `b2` (20 rows,
   `/private/tmp/rs-256-bin/r10-sidecarmut.py`), ladder rows 1-9
   (`/private/tmp/rs-256-bin/r10-ladder.py`, table `/private/tmp/rs-256-bat/logs/r10/ladder.tsv`) and laundering
   rows u0-u5 (`/private/tmp/rs-256-bin/r10-launder.py`, table
   `/private/tmp/rs-256-bat/logs/r10/launder-battery.tsv`, per-row streams under
   `/private/tmp/rs-256-bat/logs/r10-launder/`: u4 is rc 0 with 0 stderr bytes). The
   brief's named bypass is row `b1` — delete `ci.yml:123-126` **and** the contract invocation — and it is
   refused by the self-census (`this script must contain [  exit 1] exactly 31 time(s) and contains it 26`).
   Would CI still notice? **Yes, on the reading of the frozen workflow**, through two routes that do not
   depend on the deleted step: the run step's own `set -euo pipefail` propagates any non-zero exit from the
   harness, and any byte change to `ci.yml` invalidates a tracked witness the harness verifies before it runs
   a single fixture. That is a reading of `ci.yml:118-135`, not observed runner behaviour.
4. **What §6.4b item 3's residual now looks like, because it did not go away.** It moved, and the move is
   worth stating precisely. "Nothing inside a file can see" a coordinated rewrite is still true; what is new
   is that the rewrite now has to be *larger* and *more legible*. Four measured leaks in the design as it
   stands: a comment-only edit to `Tools/ci-contract.py` with its witness re-signed passes (battery row
   `q14`), and so does forcing one contract rule's condition to `True` with the count and the witness intact
   (row `q17`) — rule predicates are witnessed by review alone. That single-rule result was escalated to a
   whole-class one in row **u4** of `/private/tmp/rs-256-bat/logs/r10/launder-battery.tsv`: launder the
   `ci.yml` assert body, re-sign `Tools/ci-workflow.sha256`, retarget the TSV `ci_blob` row and re-sign the
   table, force all six `ci-assert-*` conditions to `True` and re-sign the module — six tracked files, and the
   gate prints `release gate fixtures: PASS (17 runs, 0 bad)` with rc 0. u5 shows the same at seven files with
   the harness's own rule-count pin rewritten. So the answer to "would CI notice" is *CI notices the deletion,
   and CI does not notice the laundering*: the residual is a review obligation over `Tools/`, stated here so it
   cannot be read as a machine guarantee. A stub module that merely prints the pinned
   summary is refused (row `q16`), but only because the harness requires eight named rule lines and a
   per-rule-line count that matches the module's own total; a module that prints all 39 names and evaluates
   none of them is indistinguishable from this position. And nothing in the tree witnesses the witnesses:
   probe rows 12 and 13 show a re-signed sidecar verifies and a manifest cannot name itself.
5. **A dependency this round deliberately created, stated as such.** The contract layer needs Python ≥ 3.8.
   If no interpreter is reachable through `RS_PY_OVERRIDE`, `PATH python3`, or the three absolute fallbacks,
   the harness **refuses** rather than certifying an unchecked workflow (battery rows n1/n3/n5 refuse,
   n2/n4/n6 pass). That converts "the contract silently disappeared" into "the gate is red on a host with no
   Python", which was the choice the brief asked to be made explicitly.
6. **Release behaviour is unchanged, deliberately, in every respect the brief froze.** 17 fixtures with the
   same literal `release gate fixtures: PASS (17 runs, 0 bad)`; gate-body digest
   `sha256:8cb906b470f300f95a8e9d0583a38602c142e9259a56a507285663c3f1163da3`; informational note
   `code_lines=69 raw_lines=175`; `ci.yml` and `release.yml` byte-identical to the heads in item 2. The stdout
   delta of a green run versus the round-9 head is exactly twelve added informational lines and **zero
   removed or reworded** lines, measured `20 lines → 32 lines`. The baseline was not assumed: the round-9
   harness was re-extracted with `git archive b7fd2f42 Tools .github Docs`, run in that scratch tree
   (`/private/tmp/rs-256-bat/logs/r10/round9-replay.out`, sha256
   `1eeb78647bbdf5218e8d71b5c64ddf80d07bcdfe2a38cbaba5e78cc8692ae8e2`, empty stderr) and diffed against the
   current green run (`/private/tmp/rs-256-bat/logs/r10/run15.out`, sha256
   `525da56b091d5826c5e9d7124995ba95c79bc622b49bf1165354dd5de7e401a4`, empty stderr, byte-identical to
   `run14.out`). The replay is byte-identical to the round-9 baseline already recorded in the Provenance block
   of the round-9 addendum in `Docs/CI_GATES.md` (`logs/baseline9.out`, same digest), so the comparison is
   reproducible from two independent runs. The twelve lines are: six `ci inventory:` lines plus `ANALYZE STEP INVENTORY: PASS` (M1),
   two `release gate shield workflow identity:` lines and one `release gate shield toolchain:` line (M3), and
   `release gate shield ci contract: 39 per-rule lines reported, 8 release-critical rule(s) confirmed by name`
   plus `CI CONTRACT: PASS (39 rules, 0 bad)` (M2/M4). These logs live under `/private/tmp` and are **not**
   committed; the digests are the durable reference. Artifacts at
   this head: harness `Tools/test-release-gate.sh` sha256
   `db1777b8ceb1252ea204bc932c278947f5633481dfbb39ad003125889fa8ba7d` (2 124 lines, 242 census rows),
   `Tools/ci-contract.py` `1508e810f29a75d3a2eda31d6a010819cf41f2e620039a82ebeed5f03970b061` (520 lines, 39
   rules), `Tools/release-contract.tsv` `6c95895586a0a68b8cf686f643a84e51aaa6e3434cc46431960c3e61d3832bd7`
   (61 lines).
7. **NOT VERIFIED, unchanged from §6.4b item 5 and now wider in one respect.** No runner, Ubuntu, GNU
   coreutils, Windows or GitHub Actions behaviour was observed; the GNU `sha256sum` `--strict` semantics that
   `ci.yml:112-117` says this script targets are the Darwin measurements above and nothing more. No push, tag,
   download, signing or GUI launch happened in this round, and `Docs/SECURITY_AUDIT_2026-11.md` — which the
   round-10 brief listed as an existing file to append to — **did not exist before this round**; it is created
   here as the round's append-only ledger, and it inherits §6.4b item 5's trust boundary rather than moving it.

## 6.5 Signed update feed (prepared, not published)

No feed is published for 1.0.0 and the shipped `Info.plist` contains no
`RSUpdateFeedURL*` key, so the About window reports that no feed is configured
and performs no request. When a feed is ready:

1. Build the release, then the zip the manifest will name:
   `ditto -c -k --keepParent "Retouch Studio.app" RetouchStudio-<version>-<arch>.zip`.
2. Compute the size and SHA-256 of that zip and write one `UpdateArtifact` per
   platform/architecture (`platform` `macos`, `architecture` `arm64`, `x86_64`
   or `universal`, `format` `zip`, HTTPS `url`).
3. Sign the descriptor with the release private key kept outside the repository
   (`~/.config/retouchstudio/update-signing-key.txt`, base64 of 32 raw bytes,
   mode 600). The descriptor function and the key check ship in the app, so a
   signing helper can link `StudioCore` and use the same code path:

   ```swift
   import CryptoKit
   import Foundation
   import StudioCore

   let artifact = UpdateArtifact(platform: "macos", architecture: "arm64",
                                 url: "https://…/RetouchStudio-1.1.0-arm64.zip",
                                 size: 12345678, sha256: "<64 hex>",
                                 signature: "")
   let release = UpdateRelease(version: "1.1.0", build: 2,
                               minimumSystemVersion: "14.0",
                               artifacts: [artifact])
   let descriptor = UpdatePolicy.descriptor(release: release, artifact: artifact)
   let raw = Data(base64Encoded: try String(contentsOfFile: "…/update-signing-key.txt",
                                            encoding: .utf8)
                   .trimmingCharacters(in: .whitespacesAndNewlines))!
   let key = try Curve25519.Signing.PrivateKey(rawRepresentation: raw)
   let signature = try key.signature(for: Data(descriptor.utf8))
       .base64EncodedString()
   ```

   Put the signature into the manifest's `signature` field. A manifest whose
   signature was produced over a different URL, hash, size or version is refused
   by every client.
4. Host the manifest at an HTTPS URL no larger than 1 MB and set it in a build's
   `Info.plist` (`RSUpdateFeedURL` or `RSUpdateFeedURLs`). Changing the feed
   later needs a new signed build, but no code change.
5. Test on a second machine: point it at an older build, confirm the About
   window offers the release, install, relaunch, and confirm the version. Also
   interrupt the download and quit the app mid-swap to exercise the rollback and
   journal recovery described in `Docs/UPDATE_SYSTEM.md`. These live checks have
   **not** been performed yet.

## 7. Post-publish checks

- Download the DMG from the release page, verify its checksum, mount it, drag the app to Applications and launch it from a different account or folder. Repeat once with the zip.
- Open a photo, run one Auto Retouch, export, and reopen the saved `.retouch` project.
- In the current build, confirm **Settings → Manage Models…** offers no runtime download and the AI tools report the runtime as unavailable. When an approved protocol-v2 package is configured, approve its download, watch the SHA256 check and install, then confirm the helper answers and a model downloads and runs one AI job. Repeat the idle socket check described in `PRIVACY_AUDIT.md` §5.
- Confirm the About window and Settings show the stamped version.

## 8. Known limitations to repeat in the release notes

1. Ad-hoc signature, no notarization — Gatekeeper asks once on other Macs.
2. No clean-machine install has been tested on a second physical Mac.
3. The current build offers no AI runtime download. A future approved protocol-v2 runtime would be an optional ~390 MB Apple-silicon download (about 1.3 GB unpacked); models add tens of megabytes to several gigabytes on top. Intel has no AI.
4. Windows: the shared StudioCore module builds and passes its tests on the native `windows-2025` CI runner, and a light C#/WPF editor in `Windows/` builds and opens its window there, but this codebase has no Windows AI support, updater, code signing or macOS parity, and no Windows release has been published from a tag. Linux is unimplemented and stays on the long-term roadmap after a verified Windows release candidate. 2026-11-15: corrected — a Windows zip and MSI are built on CI (MSI install, in-place upgrade and uninstall in run 43563787267; zip and MSI uploaded by the manual Release run 43598113385), so the installer/artifact gap is closed on CI, while AI support, an updater, signing, macOS parity and a tag-published release remain absent. Re-verified 2026-11-23 against `.github/workflows/ci.yml`, whose Windows App job runs `Tools/build-windows.ps1 -RequireMsi` (`ci.yml:524`) and uploads the packaged zip and MSI (`ci.yml:546`). *(Re-pinned 2026-12-01, TASK R17-E3, against `.github/workflows/ci.yml` at 679 lines: the build invocation is `ci.yml:642` (`./Tools/build-windows.ps1 -RequireMsi`), the five-verdict assertion step is `ci.yml:648-662`, and the zip/MSI upload is `ci.yml:664-669`. `ci.yml:524` is a comment inside the macOS runtime-import step and `ci.yml:546` is a blank line in `windows-core`, so the two anchors above are dated and must not be followed literally.)*
5. The worker lives in this repository under `worker/`, and a plain clone bundles it: `Tools/bundle-worker.sh:16` defaults `WORKER_ROOT` to `$REPO_ROOT/worker`, so `RETOUCH_WORKER_ROOT` is only an override. A bundle built with `RETOUCH_SKIP_WORKER=1`, or one whose helper payload is missing, is the light app whose AI tools report that the runtime is unavailable. *(Corrected 2026-11-23: this item previously said the worker source lives outside this repository, which stopped being true when W5 landed the worker on 2026-11-18 — see `AI_11_ARCHITECTURE.md` §17.)*
6. Downloaded models range from tens of megabytes to several gigabytes — under `Application Support` on macOS and under `%LOCALAPPDATA%\Retouch Studio\AI\models` on Windows (`Windows/RetouchStudio.AI/Models/ModelStore.cs:332-334`, overridable with `RETOUCH_AI_MODELS`); removing the app and that folder is the documented uninstall on both. *(Dated marker 2026-12-04, TASK R200-M2, measured at `f538fc09`: the Windows MSI removes the program files, the Start-menu shortcut and its folder, and the `HKCU\Software\Retouch Studio` `installed` value (`Windows/installer/Product.wxs:49-50`) — nothing in that file touches the model or recovery directories, and `Windows/README.md:470` states the same removal list, so a Windows uninstall leaves downloaded models and AI runtime state on disk; recovery data lives under `%LOCALAPPDATA%\Retouch Studio\Recovery` (`Windows/RetouchStudio.App/EditorViewModel.cs:530-537`, overridable with `RETOUCHSTUDIO_RECOVERY`). This is the R17-E3 finding, re-confirmed against the current tree, and it keeps the original instruction: Windows release notes and any Windows uninstall instruction must say so — see `Docs/RELEASE_2.0.0_READINESS.md` Addendum T. The uninstall behaviour is CI-measured, not re-run here, and stays NOT VERIFIED for a human-performed uninstall.)*
7. The published checksums prove that each archive still matches the digest recorded beside it in the same release; they are not a provenance or signing claim, and no third party can attribute the bytes to reviewed source from the checksum alone. Anyone writing release-notes wording about artifact verification must read **`Docs/RELEASING.md` §6.1** first ("What the publish gate proves — and what it cannot", added 2026-11-28), which is file-qualified on purpose because other documents in this repository number a different §6.1. *(Added 2026-11-28 so §6.1 is reachable from both the §6 procedure and the §8 notes checklist; the underlying limits are the gate's own honesty comments and are not new in this round.)*
