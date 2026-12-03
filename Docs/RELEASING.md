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
| Licence | MIT, alongside the bundled third-party notice | macOS (true at this head): `LICENSE`, `Resources/THIRD_PARTY_NOTICES.txt` → `Contents/Resources/`. Windows (true only on the licence slice's branch — see the 2026-12-03 addendum under §8 item 4 — and **not** at `a51a9235`): the repository `LICENSE` is copied to `LICENSE.txt` at the payload root, `NOTICES.txt` is generated there from the dependencies and models the assembled payload really carries, and `Windows/installer/License.rtf` is the installer's own EULA dialog; `Tools/windows-payload-rules.json` requires `LICENSE.txt` and `NOTICES.txt`, so a payload missing either one fails the build. The dialog rendering is NOT VERIFIED (the install proof runs `msiexec /qn`, which shows no dialog). |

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

Release notes should include:

- what changed, and the minimum macOS version (14.0);
- that the build is ad-hoc signed, with first-launch instructions;
- that the editor runs on Intel while the AI tools require Apple silicon and a runtime that the current build does not offer;
- that the current build offers no runtime download; a future approved protocol-v2 runtime would be about 390 MB and fetched only after its size and SHA256 are shown, and models are always downloaded separately;
- the SHA256 of every archive;
- a link to `PRIVACY_AUDIT.md` for the network claim.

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
4. Windows: the shared StudioCore module builds and passes its tests on the native `windows-2025` CI runner, and a light C#/WPF editor in `Windows/` builds and opens its window there, but this codebase has no Windows AI support, updater, code signing or macOS parity, and no Windows release has been published from a tag. Linux is unimplemented and stays on the long-term roadmap after a verified Windows release candidate. 2026-11-15: corrected — a Windows zip and MSI are built on CI (MSI install, in-place upgrade and uninstall in run 43563787267; zip and MSI uploaded by the manual Release run 43598113385), so the installer/artifact gap is closed on CI, while AI support, an updater, signing, macOS parity and a tag-published release remain absent. Re-verified 2026-11-23 against `.github/workflows/ci.yml`, whose Windows App job runs `Tools/build-windows.ps1 -RequireMsi` (`ci.yml:524`) and uploads the packaged zip and MSI (`ci.yml:546`). 2026-12-03 (TASK R18-G): those two pins are head-scoped and have drifted — at `a51a9235`, `ci.yml` is 597 lines (blob `b7ef521a`, byte-identical at `fd2ce021` and here) in which `:524` is the `windows-app:` job key and `:546` is `- name: Install the .NET SDK`, while the `-RequireMsi` invocation is `ci.yml:560` and the zip/MSI upload step is `ci.yml:582` (`- name: Upload the packaged zip and MSI`); the 2026-11-23 wording is left in place above because this document is a decision ledger, and the corrected pins are the ones to use. 2026-12-03 (licence slice, placed by TASK R18-G): the Windows package now carries its own licence text, but only on that slice's branch (`65dc51efd8c113b339048c2116252c9bb73e77b0`, local branch `r18e2-licence`, **not pushed** and not reachable from `a51a9235` or `fd2ce021` — at this head `Windows/installer/License.rtf` and `Tools/windows-payload-rules.json` are absent from the tree and `Windows/installer/Product.wxs` (blob `718acd6f`) has no `WixUILicenseRtf` reference). There `Tools/build-windows.ps1` copies the repository `LICENSE` to `LICENSE.txt` in the payload root and refuses a missing, empty or size-mismatched copy; `NOTICES.txt` is rendered at the same root from the dependency and model records that the assembled payload actually carries, and a `shippedPaths` entry that is absent or empty in the payload refuses the command rather than producing a notice that overclaims. `Windows/installer/License.rtf` (blob `05577b54`) plus `WixUILicenseRtf`, `WIXUI_INSTALLDIR`, `UIRef WixUI_InstallDir` and `light -ext WixUIExtension -cultures:en-us` mean a person installing by double-click reads the MIT licence before any file is copied; `Tools/package-windows-msi.ps1` refuses the build when that document or the WiX UI extension is absent. The licence document is copied into a dialog `Control` row by WiX, not harvested as a `File` row, so the MSI-versus-payload comparison stays strict. Verified there only as far as the rule table, its renderer and the 144 structural checks that slice recorded (`Tools/test-windows-payload.py`, whose `InstallerEulaWiringTests` class is at `:1233` with 9 methods — the 144 is the whole file's `def test_` count, measured by me at that blob); linking the dialog set and a human seeing it are NOT VERIFIED, no MSI has been installed or upgraded, and nothing here is re-run at this head.
5. The worker lives in this repository under `worker/`, and a plain clone bundles it: `Tools/bundle-worker.sh:16` defaults `WORKER_ROOT` to `$REPO_ROOT/worker`, so `RETOUCH_WORKER_ROOT` is only an override. A bundle built with `RETOUCH_SKIP_WORKER=1`, or one whose helper payload is missing, is the light app whose AI tools report that the runtime is unavailable. *(Corrected 2026-11-23: this item previously said the worker source lives outside this repository, which stopped being true when W5 landed the worker on 2026-11-18 — see `AI_11_ARCHITECTURE.md` §17.)*
6. Downloaded models range from tens of megabytes to several gigabytes — under `Application Support` on macOS and under `%LOCALAPPDATA%\Retouch Studio\AI\models` on Windows (`Windows/RetouchStudio.AI/Models/ModelStore.cs:332-334`, overridable with `RETOUCH_AI_MODELS`); removing the app and that folder is the documented uninstall on both. 2026-12-03 (TASK R18-G, from the packaging slice's pending delta, verified at this head): the Windows MSI removes the program files, the Start menu shortcut and its folder, and the `HKCU\Software\Retouch Studio` `installed` value (`Windows/installer/Product.wxs:49-50`) — nothing in that file touches the model or recovery directories, so per-user state survives an uninstall by design (`Windows/README.md:470` states the same removal list). Recovery data lives under `%LOCALAPPDATA%\Retouch Studio\Recovery` (`Windows/RetouchStudio.App/EditorViewModel.cs:530-537`, overridable with `RETOUCHSTUDIO_RECOVERY`). The uninstall behaviour is CI-measured, not re-run here, and remains labelled NOT VERIFIED for a human-performed uninstall.

## 9. Gate anchor and variable facts a release operator needs (2026-12-03, TASK R18-G)

Nothing in this checklist depends on the release-gate anchor today, and the reason is
measurable rather than assumed: `Tools/verify-gate.py`, `Tools/gate-probes.tsv`,
`Tools/test-release-gate.sh`, the five `Tools/*.sha256` witnesses and
`Tests/UpdateNetworkTests.swift` do not exist at `fd2ce021` (`main` = `develop`) or at the
documentation head `a51a9235` (`git cat-file -e` exits 128). The composite `GATE_SURFACE`
digest therefore has **no value at this head**, and a documentation-only commit cannot change
it. The digests, the eleven-member list and the reproduction method are recorded in
`Docs/CI_GATES.md` under "Gate anchor and enforcement variable".

Two facts that do affect a release, re-measured on 2026-12-03:

1. The repository Variables collection contains exactly one entry, `WINDOWS_APP_READY = true`,
   which is why a `v*` tag publishes without further setup. The gate verifier's pin,
   `GATE_VERIFIER_SHA256`, is **not present** (`GET …/actions/variables/GATE_VERIFIER_SHA256`
   returns HTTP 404), so the action for the owner is to CREATE it, not to rotate it.
2. Its value must be the digest recomputed **at the final merged head**, never copied from a PR
   head or from an earlier round: the anchored set includes `.github/workflows/ci.yml` itself,
   so any tree difference in that file — including one introduced by the merge — invalidates a
   pre-merge digest. Measured across heads that do carry the machinery, four different digests
   are current at once (`9dec02ce…`, `84ebe429…`, `38bb237d…` at eleven members each and
   `4a732abc…` at nine), which is exactly why "the" anchor value cannot be quoted from a
   register.

Also correct in this document's own steps: `./Tests/run.sh` at `§3` runs **two boundary gates
and ten suites** at this head (`Tests/run.sh:41-42` and `:61-70`), not the four suites this
line of the checklist used to name, and there is no `Tools/run.sh` — the runner lives under
`Tests/`.
