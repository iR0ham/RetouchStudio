# CI Merge Gates

**Status:** enabled on `main` on 2026-11-13; widened from three to all five
contexts on 2026-11-14. Every check below is required, strict, and enforced for
administrators; force pushes and branch deletion are disabled.
**Actions:** the workflows run `actions/checkout@v7`,
`actions/upload-artifact@v7` and `actions/download-artifact@v8` on the Node 24
runtime, so the deprecated Node.js 20 notices are gone. Both workflows were
installed on 2026-11-13 after the GitHub token gained the `workflow` scope; the
history is under [Action runtimes and versions](#action-runtimes-and-versions).
**Date:** 2026-11-14
**Workflows:** [`.github/workflows/ci.yml`](../.github/workflows/ci.yml),
[`.github/workflows/release.yml`](../.github/workflows/release.yml)

The repository workflow is named `CI`. It runs five jobs and each job reports a
status check under its own name. All five are required merge checks:

| Check | Runner | Command |
|---|---|---|
| `StudioCore Boundary` | `macos-15` (Apple silicon, arm64) | `./Tests/run-studiocore.sh` |
| `Platform-neutral Conformance` | `ubuntu-24.04` (x64) | `./Tests/Conformance/run-conformance.sh` |
| `macOS Integration` | `macos-15` (Apple silicon, arm64) | `./Tests/run-studiocore.sh` and `RETOUCH_ARCH=arm64 ./Tests/run.sh` |
| `Windows StudioCore` (required since 2026-11-14) | `windows-2025` (x64) | `./Tests/run-studiocore-windows.ps1` and the conformance gate |
| `Windows App` (required since 2026-11-14) | `windows-2025` (x64) | `pwsh ./Tools/build-windows.ps1 -RequireMsi` |

## What each check proves

**StudioCore Boundary.** The module under `Sources/StudioCore` imports nothing
but Foundation, mentions no platform type (`NSImage`, `CIImage`, `CGPoint`,
`UTType`, …), builds on its own, and its test binary links no AppKit, SwiftUI,
Core Image, Vision, ImageIO, Core Graphics, UIKit, Metal or AVFoundation
framework. The script scans imports, compiles `Tests/StudioCoreTests.swift`
with no `-framework` flags, inspects the binary with `otool -L`, then runs it.

The job additionally requires the `StudioCore: N checks passed` verdict, so a
module that builds but never runs its tests cannot pass silently.

**Platform-neutral Conformance.** `Tests/Conformance/conformance.py` (standard
library only) validates the canonical JSON fixtures, the contract references,
the 17-stage render order and the read-only corpus lock: manifest and baselines
hashes, fixture count, every fixture's SHA-256, every reference PNG's SHA-256
and the export file set. The same script compiles and runs the C ABI smoke test
with `-std=c11 -Wall -Wextra -Werror -pedantic`.

The job requires the exact `R1 conformance: PASS` and
`studioscore abi=1 status_count=20 error_codes=20` lines and fails if the gate
leaves any file in the checkout modified.

This is not `Tests/run-corpus.sh`. The corpus harness renders images and is
opt-in on a developer machine; CI never regenerates or rewrites a baseline.

**macOS Integration.** The established suites that link the real app sources:
Engine, Model, Runtime Process and Runtime V2, through `Tests/run.sh`. The job
asserts that each suite printed its own `PASS` line, so a suite silently
dropped from `run.sh` fails the check instead of shrinking coverage.

**Correction (2026-11-26) to the paragraph above, measured at `5aac9c3a`.** The
historical claim is kept visible; it is only partly true, and it under-names the
suite list. Verified line by line:

- The job runs three steps into one log: the worker regressions
  (`ci.yml:162-165`, `tee`, which creates the log), the StudioCore gate
  (`ci.yml:167-170`, `tee -a`) and `Tests/run.sh` (`ci.yml:172-177`, `tee -a`).
- `Tests/run.sh` runs two gates plus ten suites, not four suites:
  `Tests/run-studiocore.sh` and `Tests/run-abi.sh` at `Tests/run.sh:41-42`, then
  `run_suite` at `Tests/run.sh:61-70` for Engine, Model, Model Store, Runtime
  Process, Runtime V2, Mask Quality, AI Disclosure, AI Failure Taxonomy, Runtime
  Install and Runtime Transfer.
- The `Assert every suite reported a verdict` step (`ci.yml:179-207`) greps
  twelve patterns in `$RUNNER_TEMP/macos-integration.log`. **One** of them is
  derived from a file — `Ran ${expected_worker_tests} tests` at `ci.yml:184`,
  from `Tests/expected-worker-tests.txt`, which holds `286` at this commit. The
  other **eleven** (`ci.yml:185-195`) are hardcoded literals. So the single-source
  rule holds for the worker count only; the suite verdict list has no source of
  truth in the repository.
- Two verdict lines are produced into that log and never asserted:
  `MASK QUALITY TESTS: PASS` (`Tests/MaskQualityTests.swift:853`, suite 6 of 10)
  and `ABI TESTS: PASS (104 checks)` (`Tests/ABI/abi_tests.c:578`, executed at
  `Tests/run-abi.sh:68`). `grep -qE 'MASK QUALITY|ABI TESTS'` over
  `.github/workflows/ci.yml` finds nothing (exit 1).
- Both enforcement directions, stated exactly: removing, renaming or rewording
  one of the twelve asserted literals fails the job, because the `grep -qE` at
  `ci.yml:196` exits 1 under the `set -euo pipefail` set at `ci.yml:181`; removing
  `Tests/run.sh:66` (Mask Quality) or the `Tests/run-abi.sh` call at
  `Tests/run.sh:42` keeps the job green, because no assertion asks for either
  line. A new suite added to `Tests/run.sh` is likewise unenforced until someone
  hand-adds its literal. This is the defect recorded as **A4** in
  `Docs/RELEASE_2.0.0_READINESS.md:881-883`; that ticket's own citation
  "`ci.yml:164-175`" is stale — the assertion step is `ci.yml:179-207`.
- What *is* still caught, so this is not a claim that the gate is hollow: a
  **failing** suite fails the run. `Tests/run.sh:8` is `set -euo pipefail`,
  `Tests/MaskQualityTests.swift:858` exits 1 on failure and
  `Tests/ABI/abi_tests.c:576` returns 1, so `ci.yml:177` aborts before the
  assertion loop. The step also turns self-skipping into failure: any line
  matching `NOT run` in the same log aborts the job with the offenders echoed
  (`ci.yml:199-206`). The exposure is therefore silent *omission* of a suite or of
  a verdict word — not suppression of a failure, and not a skipped suite passing
  unseen.

**Dated anchor note (2026-11-28), re-measured at `fd2ce021`.** Every `ci.yml`
number in the section above was read at `5aac9c3a` and the drift is **not
uniform**, because four patterns joined the verdict list in between. At
`fd2ce021`: the three tee steps are `ci.yml:175-178` (worker), `:180-183`
(StudioCore gate) and `:185-190` (`Tests/run.sh`) — +13 each; the
`Assert every suite reported a verdict` step is `ci.yml:192-224`, its pattern
loop `:196-215`, the one derived pattern `:197`, the hardcoded literals
`:198-212`, the `grep -qE` `:213`, and the `NOT run` guard `:216-224` — so the
citations past the list head are +17, not +13. Two consequences that are real
changes rather than line drift: the list now holds **sixteen** patterns
(fifteen hardcoded plus the derived `Ran ${expected_worker_tests} tests`), not
twelve, the four newcomers being `notice audit fixtures` (`:198`), `bundle
runtime fixtures` (`:199`), `dmg sidecar fixtures` (`:200`) and `M3 fixture
regressions` (`:201`); and the still-unasserted pair named above stays
unasserted — `grep -n 'MASK QUALITY\|ABI TESTS' .github/workflows/ci.yml`
returns nothing at this head, so finding **A4** stands exactly as written.
Everything else in the section holds: `Tests/run.sh` still runs two gates plus
ten suites (`Tests/run.sh:41-42`, `:61-70`), and *(Dated correction 2026-12-01, TASK R17-E3: measured at `addba1f2` this is stale in two ways. `Tests/run.sh` is 71 lines; the two gate scripts at `:41-42` are unchanged, but there are **eleven** `run_suite` invocations at `Tests/run.sh:61-71` - the eleventh, `run_suite Tests/UpdateNetworkTests.swift updatenetworktests`, sits at `:71` and is exactly the suite this document's needle list is about, so the quoted range `:61-70` silently omits it.)*
`Tests/expected-worker-tests.txt` still holds `286`. This note is positional on
purpose: the pending update-network tier appends a seventeenth pattern
(`UPDATE NETWORK TESTS: PASS (83 checks)`) when it merges, which will move these
anchors again. *(Measured 2026-12-01 at `addba1f2`, TASK R17-E3: it merged and the anchors did move. The verdict loop is now `ci.yml:277-294` with seventeen patterns, and the seventeenth reads `'UPDATE NETWORK TESTS: PASS \(413 checks\)'` at `:294` - the `83` in this sentence is the pre-merge figure and is not what any reachable `ci.yml` carries today. The neighbouring claims were re-read and hold: `Tests/expected-worker-tests.txt` is `286` (blob `c20f657478d231ff33eca814afe2e8f8afa4c9ab`) and the `MASK QUALITY` / `ABI TESTS` grep at `:114` is still empty.)*

## Local equivalents

```bash
./Tests/run-studiocore.sh              # host architecture
./Tests/run-studiocore.sh x86_64       # Rosetta on Apple silicon
./Tests/Conformance/run-conformance.sh
RETOUCH_ARCH=arm64 ./Tests/run.sh
```

The conformance gate needs `python3` (3.10 or newer, standard library only)
and a C11 compiler. The other two need macOS with Command Line Tools.

## Action runtimes and versions

Audited on 2026-11-13 against the CI job logs for `main` (`cbf0b32`, dispatched
run `43347128659`) and each action's published `action.yml`.

The live workflow shows one deprecation, once per job:

```
##[warning]Node.js 20 is deprecated. The following actions target Node.js 20
but are being forced to run on Node.js 24: actions/checkout@v4.
```

Those three identical lines are the only deprecation warnings in the logs: no
`set-output`, no `save-state`, no deprecated input, no unsupported runner label.
`actions/upload-artifact@v4` also targets Node.js 20 but runs only on failure, so
a green run never prints its notice; it is upgraded as well.

The upgrade is installed:

| Action | Installed | Runtime | Used by |
|---|---|---|---|
| `actions/checkout` | `v7` (7.0.1, 2026-07-20) | `node24` | both workflows |
| `actions/upload-artifact` | `v7` (7.0.2, 2026-10-07) | `node24` | both workflows |
| `actions/download-artifact` | `v8` (8.0.2, 2026-10-07) | `node24` | `release.yml` |
| `compnerd/gha-setup-swift` | `v0.5.1` (2026-10-14) | composite, no Node runtime | the Windows jobs in both workflows |
| `actions/setup-dotnet` | `v6` (`10.0.x`) | `node24` | the `Windows App` job |

The installation PR keeps the three original jobs byte-for-byte apart from the
checkout and upload-artifact majors, and adds one new `windows-core` job. No
existing job, runner, timeout, gate command or verdict assertion changes, so no
required check is weakened. Both workflows pass actionlint v1.7.12 and a PyYAML
parse. The tag of every referenced action was resolved through the GitHub API
before the push.

Node 24 actions need Actions Runner 2.327.1 or newer, which GitHub-hosted
runners satisfy. The prepared Windows jobs use the supported `swift-version`,
`swift-build` and `build_arch` inputs; the deprecated `branch` and `tag` aliases
are gone. They request Swift 6.4.2 (`swift-6.4.2-release` / `6.4.2-RELEASE`):
the tag exists on `swiftlang/swift` (2026-10-30) and `download.swift.org` serves
the 2.1 GB Windows installer (checked with a ranged HEAD request on 2026-11-13).
The earlier 6.4.1 pin is superseded; 6.5 has no release tag yet.

The runner labels in use (`macos-15`, `ubuntu-24.04`, `windows-2025`) are current
GitHub-hosted labels; the Windows job was installed and ran green on 2026-11-13
([Verified runs](#verified-runs)).

### How the upgrade was installed

Until 2026-11-13 the token available to this checkout had the `gist`,
`read:org` and `repo` scopes but not `workflow`, and GitHub rejected every push
that added or edited a file under `.github/workflows`:

```
! [remote rejected] ci/node24-actions -> ci/node24-actions
(refusing to allow an OAuth App to create or update workflow
`.github/workflows/ci.yml` without `workflow` scope)
```

The permission was not bypassed: no token swap, no force push, no direct commit
to `main`, and the live workflow stayed on the Node 20 majors while the blocker
held.

On 2026-11-13 the account completed `gh auth refresh -s workflow` and the
upgrade was installed normally through a pull request. `Tools/ci/ci-node24.yml`
and `Tools/ci/release-pipeline.yml` were deleted in that PR: the installed
workflows are now the only copy, so the two cannot drift apart.

`Tests/Conformance/run-conformance.sh` honours a `PYTHON` variable and falls
back to `python` when `python3` is absent, because the Windows images expose
the interpreter as `python`. The macOS and Linux jobs still use `python3`.

Acceptance: a run on `main` after the merge prints no
`Node.js 20 is deprecated` line. The merge run is recorded under
[Verified runs](#verified-runs).

## Windows portability job

`Tests/run-studiocore-windows.ps1` is the Windows equivalent of
`Tests/run-studiocore.sh`: it scans `Sources/StudioCore` for platform imports
and types, builds the module and its tests with a native Windows Swift
toolchain, runs the same `StudioCoreTests`, builds the StudioCore C ABI static
library and runs the C ABI test. It proves only that the shared module is
portable — it says nothing about a Windows renderer, UI, installer or
application.

`windows-core` in `ci.yml` installs Swift 6.4.2 with
`compnerd/gha-setup-swift@v0.5.1` on `windows-2025`, runs that script, then runs
the same conformance gate with `CC=clang` (Git Bash on the Windows image has no
`cc`) and `PYTHON=python`. The job is a required check since 2026-11-14. It
first ran green on `eba8075` (PR #13) on 2026-11-13, which confirms the runner
label, the third-party action, the toolchain tag and the `clang` assumption; the
run is recorded under [Verified runs](#verified-runs).

The Windows gap and the intended implementation are analysed in
[`WINDOWS_IMPLEMENTATION_PATH.md`](WINDOWS_IMPLEMENTATION_PATH.md).

## Windows application job

`windows-app` in `ci.yml` installs Swift 6.4.2 and the .NET 10 SDK on
`windows-2025` — the Swift installer download is cached by the setup action —
and runs `Tools/build-windows.ps1 -RequireMsi`, which builds the
Foundation-only core, links it into `studioscore_core.dll` with the 13-entry
`.def` export list, publishes the WPF host self-contained for x64, runs the 169
headless host checks against the real DLL and the real WIC codec, starts the
published app until the loaded window writes its own marker file, zips the
folder and starts the extracted copy, then builds an MSI with WiX v3, installs
it silently, starts the copy in `Program Files`, and uninstalls it with the
folder, shortcut and Programs-and-Features entry gone. A second package, built
from the same folder with the patch number bumped, is then installed over the
first: the job requires exactly one Programs-and-Features entry, the new
version, the shortcut, and an upgraded copy that still loads a window.
`-RequireMsi` makes a missing WiX toolset fail the job instead of silently
skipping the installer. The job uploads `build/windows/dist/**` so the zip and
the MSIs can be inspected. On 2026-11-15 the script gained one version input:
`-PackageVersion` stamps the published assembly (`Tools/build-windows.ps1:160-162`)
and names the zip and the MSI, and it defaults to the `Version` in
`Windows/Directory.Build.props` (`Tools/build-windows.ps1:37-38`). Until then
`dotnet publish` received no version, so a tag reached the artifact names but the
executable kept the props value. The release workflow passes the tag version
(`release.yml:129-132`). On failure it uploads the published folder
(`windows-app-publish`), so a broken build can be inspected. The job is a
required check since 2026-11-14, by owner direction: Windows is a first-class
product, so a Windows regression must be able to block `main`. The job had
already run green on every PR between 2026-11-13 and the switch, including the
runs recorded below.

**Addendum (2026-11-17, W5-4 Slice 1).** `build-windows.ps1` output now tees to
`$RUNNER_TEMP/windows-app.log`, and a following step fails the job unless that
log reports `WINDOWS APP BUILD: PASS`, `AI RUNTIME TESTS: PASS`, `ONNX Runtime
1.32.0 matches the recorded size and SHA-256`, `AI worker, protocol library and
ORT CPU payload present` and `upscale stays blocked without an approved
artifact`. Those five lines are what the run proved about Windows AI, including
the refusal; a script that threw partway never prints the later ones, so the
assertion — not the step's own exit status — is what closes the gap between a
green job and a green claim. The log travels with the failure artifact. No
required check, runner, timeout or job was added or removed, and no assertion
was relaxed. In the `macOS Integration` verdict list the worker pin moved from
`Ran 88 tests` to `Ran 100 tests` with the twelve new worker tests. No run on
this head exists yet, so the widened gate itself is unverified until CI executes
it.

**Addendum (2026-12-17, owner order 2026-12-16 — export-touching HOLD modes).** The
`Windows App` job's UI smoke step now runs six modes by default (recovery, recoveryno,
guard, compare, zoom, workspace). The other nine (golden, project, batch, crop,
batchcancel, errors, drop, exportcancel, exportclose) touch exports and are HELD:
`Tools/build-windows.ps1` invokes them only behind an explicit `-AllowUiHoldModes`
switch and prints that they are not invoked, and `Windows/RetouchStudio.UiTests/
Program.cs` refuses a direct HOLD call unless `RETOUCHSTUDIO_UI_ALLOW_HOLD=1` is set —
which the script does only inside its opt-in region. Neither workflow file names the
switch or the token, so no CI run can reach the nine modes; the prevention lives in
non-workflow files and `UiHoldModePrevention` in the host suite pins all three sides.
The 2026-11-13 to 2026-11-27 runs recorded below predate the split and ran the full
set; a future `Windows App` run shows six UI verdict lines unless a person opts in.

**2026-11-17, executed.** Run `44145839011` on head `fec5930` ran that widened
gate: `Windows App` passed in 14m16s with its step
"Assert every Windows verdict was reported" succeeding, and the job log carries
`found: WINDOWS APP BUILD: PASS`, `found: AI RUNTIME TESTS: PASS`,
`found: ONNX Runtime 1.32.0 matches the recorded size and SHA-256`,
`found: AI worker, protocol library and ORT CPU payload present` and
`found: upscale stays blocked without an approved artifact`. `macOS Integration`
passed in 17m1s with `Ran 100 tests in 2.880s / OK`, `StudioCore: 288 checks
passed` and `ABI TESTS: PASS (104 checks)`. The assertion step is therefore
proven to fire on real output. What it proves about Windows is the generic host
build plus an upscale **refusal**; it establishes no Windows inference. The
publication work later the same day pins `Ran 115 tests`, and that pin is
unverified until CI executes it.

**2026-11-17, later.** The macOS Integration job of head `9b2b807`
(`134322437405`) executed that pin: `found: Ran 115 tests`, `ENGINE TESTS:
PASS`, `MODEL TESTS: PASS`, `StudioCore: 288 checks passed` and `ABI TESTS:
PASS (104 checks)` — so the fifteen publication tests pass in the pinned
source-built 3.13 environment, not only in the developer venv. Windows App and
StudioCore Boundary were also green on that head. The independent review then
moved the pin to `Ran 120 tests`, which stays unverified until the next macOS
run prints it.

**2026-11-18.** That sentence is now historical: run `44174322949`, macOS
Integration job `134361670612`, printed `found: Ran 120 tests` on head
`54e3e60`. The submission-boundary work of the same day adds two worker tests —
the named-versus-kind-only pair and the frozen-field tripwire — so the pin moves
to `Ran 122 tests` for the next run to execute.

**2026-11-18, later.** Also historical: run `44211766326`, macOS Integration
job `134491776648`, printed `found: Ran 122 tests` on head `6c28281`, and PR
#70 merged as `480fe88`. This branch now carries both halves of that day's
work — the two submission-boundary tests and the two acceptance-harness tests —
so the merged suite is 124 tests and every pin (`ci.yml`,
`Tests/run-worker.sh`, `Docs/W5_ADAPTERS.md`,
`Docs/worker-regressions/README.md`, `worker/README.md`) moves to
`Ran 124 tests` for the next run to execute.

The application lives in `Windows/` and is described in
[`../Windows/README.md`](../Windows/README.md). Like the portability job, it is
one operating system, one renderer, no pixel-parity claim: the macOS Core Image
pipeline is not reproduced stage for stage.

## Verified runs

Read from the GitHub Actions API, not simulated locally.

| Date | Ref | Workflow | Result |
|---|---|---|---|
| 2026-11-13 | `eba8075` (PR #13, push and pull request) | `CI` | all four jobs green |
| 2026-11-13 | `260cb41` (merge of PR #13, push to `main`) | `CI` | all four jobs green; no Node deprecation line in any job log |
| 2026-11-13 | `28f8462` (PR #14, push and pull request) | `CI` | five jobs green: three required macOS contexts, `Windows StudioCore` and `Windows App` |
| 2026-11-14 | `d0673d8` (PR #15, push and pull request) | `CI` run 43534410772 | five jobs green; `Windows App` reports `PASS (69 checks)` including the interchange gate |
| 2026-11-14 | `2c50802` (PR #15, documentation only) | `CI` run 43535723386 | five jobs green on the PR head |
| 2026-11-14 | `20d3a8c` (PR #21, Windows 16-bit export) | `CI` run 43557855311 | five jobs green; `Windows App` reports `PASS (108 checks)`, including 16-bit PNG/TIFF depth read from the file headers and sample-exact round trips |
| 2026-11-14 | `2488ae4` (PR #22, Windows MSI) | `CI` run 43561151628 | five jobs green; `Windows App` builds a 398 MB MSI, installs it silently to `Program Files\Retouch Studio`, starts the installed copy into a loaded window, and uninstalls with the folder, shortcut and Programs-and-Features entry gone |
| 2026-11-14 | `657781b` (PR #23, MSI upgrade) | `CI` run 43563787267 | five jobs green; `Windows App` installs 0.0.1.0 over an installed 0.0.0.0, leaving one entry with the new version, an upgraded copy that loads a window, and a clean uninstall |
| 2026-11-14 | `49c3798` (PR #24, Windows batch export) | `CI` run 43566124482 | five jobs green; `Windows App` reports `PASS (116 checks)`, including a three-file batch whose output decodes sample-exactly like a single export, collision-safe names, untouched sources and per-file failure isolation |
| 2026-11-14 | `93ad90a` (PR #24, documentation head) | `CI` run 43567380416 | five jobs green on the exact head; merged as `42a3b65` |
| 2026-11-14 | `1199210` (merge of PR #23) | `CI` run 43565828542, `main` | all five jobs green |
| 2026-11-14 | `42a3b65` (merge of PR #24) | `CI` run 43568795622, `main` | all five jobs green |
| 2026-11-14 | `04defe0` (PR #26, Windows vignette parity) | `CI` run 43573329343 | five jobs green; `Windows App` reports `PASS (118 checks)`; `G11_VIGNETTE: mae 0.473` (was 5.2) now gated at one level; a negative vignette is a no-op, as on macOS |
| 2026-11-14 | `a7d478e6` (merge of PR #26) | `CI` run 43575818731, `main` | all five jobs green |
| 2026-11-14 | `528c597` (PR #27, Windows clarity parity) | `CI` run 43576450870 | five jobs green; `Windows App` reports `PASS (122 checks)`; `G09_CLARITY_UP: mae 0.06` (was 5.8) now gated at one level; positive clarity leaves a flat field untouched and a step edge gains contrast, negative clarity softens it; `G11_VIGNETTE` unchanged at 0.473 |
| 2026-11-14 | `cb9937d` (PR #27, documentation head) | `CI` run 43577351736 | five jobs green on the exact head; merged as `5ce61ca` |
| 2026-11-14 | `5ce61ca` (merge of PR #27) | `CI` run 43578692160, `main` | all five jobs green |
| 2026-11-14 | `c66cf38` (PR #29, colour-managed P3 decode) | `CI` run 43582087464, attempt 2 | five jobs green; `Windows App` reports `PASS (124 checks)`; a Display P3 photo decodes to sRGB within one level of ColorSync at four in-gamut points, and the 16-bit path agrees within four; attempt 1 was cancelled at the 45-minute job timeout while installing the Swift toolchain, with no failing step |
| 2026-11-14 | `1adafa0` (PR #29, documentation head) | `CI` run 43586982825 | five jobs green on the exact head; merged as `413363f` |
| 2026-11-14 | `413363f` (merge of PR #29) | `CI` run 43588258162, `main` | all five jobs green |
| 2026-11-14 | `48b8b75` (PR #31, 16-bit preview) | `CI` run 43593470894 | five jobs green; `Windows App` reports `PASS (131 checks)`; the container depth probe reads PNG IHDR and TIFF BitsPerSample; the 16-bit preview is within one level of the 8-bit preview at rest and 8 levels under a strong adjustment set, gated at 10 |
| 2026-11-14 | `6307c09` (PR #33, custom crop) | `CI` run 43596432866 | five jobs green; `Windows App` reports `PASS (139 checks)`; the eight crop checks fit, resize, move and clamp a box in photo coordinates; merged as `cf3acf9`; the overlay's drag wiring is not driven by CI |
| 2026-11-14 | `249f4c1` (PR #32, throughput and 16-bit crop) | `CI` run 43596513201 | five jobs green; `Windows App` reports `PASS (133 checks)`; the Swift installer download is cached and the job budget is 60 minutes after a 45-minute timeout cancelled an install |
| 2026-11-14 | `cf3acf9` (merge of PR #33) | `CI` run 43597640995, `main` | all five jobs green on the merged tree |
| 2026-11-14 | `6f65650` (PR #36, Windows performance and stress) | `CI` run 43598349755 | five jobs green; `Windows App` reports `PASS (145 checks)`; `perf preview 1600x1067 nine sliders: median 1187 ms (1189 1187 1189 1166 1137)`, `perf 16-bit PNG export 1594 ms`, forty stress documents render, repeat pixel-identically, and keep the source area |
| 2026-11-14 | `dd7177f` (PR #34, unsupported-edit guard) | `CI` run 43599860760 | five jobs green; `Windows App` reports `PASS (146 checks)`; both interchange fixtures name the six unrenderable edits, empty lists and disabled tools name none, one sticker warns |
| 2026-11-14 | `dd14310` (merge of PR #34) | `CI` run 43600764519, `main` | all five jobs green |
| 2026-11-14 | `1c3bae1` (PR #36 head, merged as `3fa6883`) | `CI` run 43600876917 | five jobs green; `Windows App` reports `PASS (152 checks)`; the perf lines print again (median 1056 ms, export 1368 ms), meeting the budgets on a second runner |
| 2026-11-14 | `0ab9a4d` (`workflow_dispatch` of `Release`) | `Release` run 43598113385 | four build jobs green, publish skipped by design: both per-arch DMGs and the Windows zip and MSI built and uploaded; artifacts re-verified locally (`shasum -c` OK, `hdiutil verify` valid, ad-hoc signature valid, Gatekeeper rejection expected without notarization); the run exposed the `$CONFIG` multibyte fault in `build.sh` and the leftover upgrade MSI |
| 2026-11-14 | `d57aa78` (merge of PR #32) | `CI` run 43599028784, `main` | all five jobs green |
| 2026-11-14 | `07c7713` (PR #38 head, merged as `b6b72cb`) | `CI` run 43603560807 | five jobs green; `Windows App` reports `PASS (156 checks)`; a crop renders the 205x134 box at (26, 19) of the photo, a flip mirrors each row and a quarter turn reads the clockwise source, against indices written in the test |
| 2026-11-14 | `b6b72cb` (merge of PR #38) | `CI` run 43604723334, `main` | all five jobs green on the merged tree |
| 2026-11-14 | `d233a3d` (PR #37 head, merged as `32912ba`) | `CI` run 43604785315 | five jobs green; the export long edge is chosen in the dialog and reaches the plan |
| 2026-11-14 | `32912ba` (merge of PR #37) | `CI` run 43605954063, `main` | all five jobs green |
| 2026-11-14 | `1bf843e` (PR #39 head, merged as `a5e65eb`) | `CI` run 43606194309 | five jobs green; `Windows App` reports `PASS (169 checks)`; the orientation/crop order, the turn-straighten-mirror composition in both depths and the crop that follows a turn are proved pixel for pixel |
| 2026-11-14 | `a5e65eb` (merge of PR #39) | `CI` run 43607538778, `main` | all five jobs green on the merged tree |
| 2026-11-14 | `60513b8` (PR #41 head, merged as `4422df3`) | `CI` run 43610920612 | five jobs green; `Windows App` reports `PASS (169 checks)`; the smoke step prints each copy's time to first window (895 / 762 / 2094 / 2080 ms) and the perf lines |
| 2026-11-14 | `4422df3` (merge of PR #41) | `CI` run 43612107743, `main` | all five jobs green |
| 2026-11-14 | `863f528` (PR #42 head) | `CI` run 43612284616 | five jobs green; `Windows App` reports `PASS (171 checks)`; the overlay draws thirds, slides from inside, reads the pixel size and compares against the untouched photo; its drag wiring is not driven by CI |
| 2026-11-14 | `11f670c` (PR #44 head, merged as `2c0d1fa`) | `CI` run 43611687120 | five jobs green; `Windows App` reports `PASS (172 checks)`; the histogram bins are pinned against a four-pixel fixture |
| 2026-11-14 | `2c0d1fa` (merge of PR #44) | `CI` run 43614356967, `main` | all five jobs green |
| 2026-11-14 | `0e0be3d` (PR #44 head) | `CI` run 43613038894 | five jobs green; `Windows App` reports `PASS (172 checks)`; start-up 907 / 1649 / 662 / 764 ms |
| 2026-11-14 | `de269d8` (PR #42 head, merged as `53e1c36`) | `CI` run 43615178242 | five jobs green; `Windows App` reports `PASS (174 checks)`; start-up 896 / 1097 / 4395 / 2751 ms; the run that gates the #42 merge |
| 2026-11-14 | `53e1c36` (merge of PR #42) | `CI` run 43616466216, `main` | all five jobs green on the merged tree |
| 2026-11-14 | `6a80ba1` (PR #45 head) | `CI` run 43612517678 | five jobs green; `Windows App` reports `PASS (170 checks)`; the managed heap is flat across twenty photo-sized renders |
| 2026-11-14 | `e43412b` (PR #47 head) | `CI` run 43618132157 | five jobs green; `Windows App` reports `PASS (184 checks)`; the parallel per-row adjustment pass measured a median 721 ms preview and passed the repeat-render byte checks |
| 2026-11-14 | `e940271` (merge of PR #45) | `CI` run 43618192192, `main` | all five jobs green on the merged tree |
| 2026-11-14 | `3e4b517` (PR #46 head, merged as `03748fe`) | `CI` run 43618240754 | five jobs green; `Windows App` reports `PASS (184 checks)`; zoom, pan and the before/after split; the run that gated the #46 merge |
| 2026-11-14 | `49a028d` (PR #47 head, merged as `f58b336`) | `CI` run 43619500646 | five jobs green on the exact head; `Windows App` reports `PASS (184 checks)`; the run that gated the #47 merge |
| 2026-11-14 | `f58b336` (merge of PR #47) | `CI` run 43620792640, `main` | all five jobs green on the merged tree |
| 2026-11-14 | `e4bc466` (PR #48 head, merged as `4a034cd`) | `CI` run 43620925118 | five jobs green after `main` was merged into the branch; the run that gated the #48 merge |
| 2026-11-14 | `4a034cd` (merge of PR #48) | `CI` run 43622071155, `main` | all five jobs green on the merged tree; the last post-merge `main` matrix, because push runs to `main` were removed in the same change (see [Post-merge runs and CI cadence](#post-merge-runs-and-ci-cadence)) |
| 2026-11-14 | `675ae0a` (PR #49 head, merged as `be9a46d`) | `CI` run 43623366599 | five jobs green — the first run gated by all five required contexts, including `Windows StudioCore` and `Windows App`; the run that gated the #49 merge |
| 2026-11-14 | `78f8cc5` (develop milestone head) | `CI` run 43631106819, `workflow_dispatch` on `develop` | five jobs green; `Windows App` reports `PASS (253 checks)`; the candidate recovery store proves lift, restore, discard, quarantine and injected write/remove failures; a no-op export is pixel-identical in 8 and 16 bits because the decoder recognises its own sRGB profile, and the one test that compared a candidate with itself was corrected |
| 2026-11-14 | `91dde65` (PR #54 head, merged as `4e31596`) | `CI` run 43632188008 | five jobs green on the exact head; `Windows App` reports `PASS (253 checks)`; the run that gated the #54 merge |
| 2026-11-14 | `bb06e28` (`windows/ui-automation`, merged into `develop` as `7af20f2`) | `CI` run 43647604771, `workflow_dispatch` on `windows/ui-automation` | five jobs green; `Windows App` reports `PASS (258 checks)` and two UI-automation passes: the golden path opens the photo through the Open dialog, moves Exposure through UIA, reaches 150% zoom, types the export path into the Save dialog's file-name edit as keystrokes, commits it with Enter and reads the 42609-byte 512×512 JPEG back; the recovery path answers the seeded prompt, keeps the unsaved Exposure value and closes cleanly |
| 2026-11-14 | `88dc743` (`windows/guard-coverage`, merged into `develop` as `092206f`) | `CI` run 43651063832, `workflow_dispatch` on `windows/guard-coverage` | five jobs green; `Windows App` reports `PASS (263 checks)` and both UI-automation passes; the export guard now names every macOS-only adjustment group (skin, face, makeup, look, grain, curves, HSL, body, background, hair, lens) while the nine renderable sliders and a lone background blend amount stay silent |
| 2026-11-14 | `c80a8c1` (`windows/guard-ui`, merged into `develop` as `7af37cf`) | `CI` run 43653664500, `workflow_dispatch` on `windows/guard-ui` | five jobs green; `Windows App` reports `PASS (263 checks)` and three UI-automation passes: golden, recovery and guard — a codec-saved project carrying `smooth` 30 opens through the Open Project dialog, Export raises the unsupported-edit prompt naming skin retouching, No writes nothing, and the app closes cleanly |
| 2026-11-14 | `39e3cb0` (`windows/project-ui`) | `CI` run 43654765580, `workflow_dispatch` on `windows/project-ui` | five jobs green; `Windows App` reports `PASS (263 checks)` and four UI-automation passes; Save Project writes 2801 bytes through its dialog, the title loses its unsaved marker, and Undo returns Exposure to 0 through the button |
| 2026-11-15 | `7d3a89b` (`windows/batch-ui`, merged into `develop` as `5cd65a1`) | `CI` run 43655814761, `workflow_dispatch` on `windows/batch-ui` | five jobs green; `Windows App` reports `PASS (263 checks)` and five UI-automation passes; the batch photo picker takes a photo, the folder picker takes a folder, and the batch writes a 48603-byte 512×512 JPEG that decodes back |
| 2026-11-15 | `6e09cc7` (`windows/reopen-ui`, merged into `develop` as `65b672f`) | `CI` run 43658018867, `workflow_dispatch` on `windows/reopen-ui` | five jobs green; `Windows App` reports `PASS (263 checks)` and six UI-automation passes; Redo reapplies Exposure 40, the second Save writes without a dialog, and a fresh process reopens the saved project with Exposure still at 40 |
| 2026-11-15 | `15d89fe` (`windows/sliders-ui`, merged into `develop` as `83900a9`) | `CI` run 43659238621, `workflow_dispatch` on `windows/sliders-ui` | five jobs green; `Windows App` reports `PASS (263 checks)` and six UI-automation passes; all nine global sliders take their values through UIA before the export |
| 2026-11-15 | `00a48d6` (`develop`, reconciliation merge) | `CI` run 43660568463, `workflow_dispatch` on `develop` | five jobs green; `Windows App` reports `PASS (263 checks)` and five UI-automation passes; the merge of `origin/main` (`df289cf`) leaves the develop tree identical to its pre-merge state |
| 2026-11-15 | `04dac17` (`windows/iptc-carry`, merged into `develop` as `30cb277`) | `CI` run 43663201459, `workflow_dispatch` on `windows/iptc-carry` | five jobs green; `Windows App` reports `PASS (268 checks)` and five UI-automation passes; a JPEG carries the source's Photoshop IPTC resource (8BIM 0x0404) byte for byte, and an overlong resource is skipped instead of read out of bounds |
| 2026-11-15 | `431783b` (`windows/exif-compose`) | `CI` run 43671478242, `workflow_dispatch` on `windows/exif-compose` | five jobs green; `Windows App` reports `PASS (283 checks)` and five UI-automation passes; a TIFF source exports a composed EXIF block that macOS ImageIO reads in full (GPS, date, lens, model, 35°41′12″N 51°25′3″E), while WIC's WinRT properties report `System.GPS.Latitude` absent for the composed block and for a macOS-written control JPEG |
| 2026-11-15 | `17ed293` (`windows/crop-ui`, merged into `develop` as `2b56992`) | `CI` run 43681175327, `workflow_dispatch` on `windows/crop-ui` | five jobs green; `Windows App` reports `PASS (283 checks)` and seven UI-automation passes; the bottom-right crop corner is hit-tested and dragged with injected pointer input from 512×512 to 449×472, Apply crop commits it and the exported file decodes at 449×472; the compare toggle is clicked with the pointer, the divider is dragged 80 px right and back within 6 px, and turning Compare off removes it |
| 2026-11-15 | `26c59be` (merge of `windows/face-identity`) | `CI` run 43685429036, `pull_request` on `develop` (PR #57) | five jobs green; `WINDOWS HOST TESTS: PASS (283 checks)` and seven UI-automation passes; the chosen face keeps its identity across a crop: boxes are mapped into the original photo's normalised bottom-left frame and matched one-to-one at IoU ≥ 0.5, an absent face's box is remembered, and the selection index is re-derived after re-detection. The matching checks run in the macOS Model suite (`testFaceSelectionFollowsIdentity`) |
| 2026-11-15 | `0c88498` (`windows/zoom-pan-ui`, merged into `develop` as `ca637ee`) | `CI` run 43696215085, `workflow_dispatch` on `windows/zoom-pan-ui` | five jobs green; `Windows App` reports `PASS (283 checks)` and eleven UI-automation passes; pointer zoom reaches 150% and the dock reports it, a drag pans the canvas without changing the zoom, and Fit restores the exact opening view; a 64-source batch reports `Exported 9 of 64…`, Cancel stops it between files (`Export cancelled after 10 of 64 photos.`) and the folder holds exactly those 10; a corrupt photo and a locked destination are each reported, with the locked file left untouched; declining a recovered copy leaves an empty editor and the next launch offers nothing. The file picker's view is virtualised, so the sources are ticked by clicking one row and pressing Ctrl+A; a posted Enter never navigates the shell, so the folder is entered with an injected Return |
| 2026-11-15 | `089a413` (`reliability/completion`, PR #59) | `CI` run 43736047883, `workflow_dispatch` on `reliability/completion` | five jobs green; `WINDOWS HOST TESTS: PASS (370 checks)` and twelve UI-automation passes, including the corrupt-project, held-save and held-export reports; `StudioCore: 287 checks passed`, `ABI TESTS: PASS (104 checks)`, engine, model and runtime PASS. Adds to `ac75eb4`'s 368 checks two recovery checks: a restore that cannot write reports failure and re-locks the working slot, so the next autosave cannot replace the only unresolved copy. The `pull_request` trigger targets only `main`, so a PR into `develop` runs nothing on its own and this run was dispatched at the head. |
| 2026-11-15 | `b90aa54` (`w4/color-corpus`, merged into `develop` as `75e4837`; PR #60) | `CI` run 43749112787, `workflow_dispatch` on `w4/color-corpus` | five jobs green; `WINDOWS HOST TESTS: PASS (384 checks)` and twelve UI-automation passes; `corpus lock: 13 fixtures, 78 cases, 21 references, 11 exports` and `corpus geometry (additive, approved): 7 cases, 7 references`; `GeometryEvidence()` prints `Q01_CROP_CENTER: mae 0 psnr 99`, `Q02_CROP_EDGE: mae 0 psnr 99`, `Q03_STRAIGHTEN_CW: mae 0.008 psnr 69.04`, `Q04_STRAIGHTEN_CCW: mae 0.008 psnr 68.85`, `Q05_STRAIGHTEN_CROP: mae 0.011 psnr 67.87`, `Q06_TURN_STRAIGHTEN_CROP: mae 0.014 psnr 66.7`, `Q07_MIRROR_CROP: mae 0 psnr 99`; the crop and mirror references are byte-exact on both hosts, the straighten numbers are measured but no tolerance is approved. The `pull_request` trigger targets only `main`, so a PR into `develop` runs nothing on its own and this run was dispatched at the head |
| 2026-11-16 | `5fec82d` (`reliability/shutdown`) | `CI` run 43758837302, `workflow_dispatch` on `reliability/shutdown` | five jobs green; `WINDOWS HOST TESTS: PASS (396 checks)` and **fourteen** UI-automation passes, including `exportcancel` (the Cancel Export button clicked on a 4000×3000 16-bit photo — it opens, the button is disabled while idle, enabled once the export runs, and the click yields `Export cancelled.` with no destination and no temp sibling) and `exportclose` (the window closed mid-export answers the unsaved-work question, cancels, unwinds, exits 0, no destination, no temp); the +7 Windows checks are `SixteenBitGeometry`, which drives the two 16-bit resamplers and a real 16-bit straighten export after the byte-offset defect fixed in `59b4287`; `StudioCore: 288 checks passed` on both hosts, `ABI TESTS: PASS (104 checks)` on both, engine/model/runtime-process/runtime-v2 `PASS`, `R1 conformance: PASS`, `StudioCore Windows portability check: PASS`; the headless suite also refuses an export into a folder denied by a real ACE (`icacls /deny`, `714b142`) |
| 2026-11-23 | `c68995b` (PR #120 head, merged as main `f356838`) | `CI` run 45101960656, `pull_request` targeting `main` | all seven jobs `completed/success`, i.e. the five strict contexts plus the two advisory worker jobs. `WINDOWS HOST TESTS: PASS (405 checks)` — the figure that supersedes the 55 checks still quoted as `28f8462`'s 2026-11-13 baseline in `Docs/WINDOWS_IMPLEMENTATION_PATH.md`, which is why that number is now dated where it reads. `macOS Integration` asserts every suite printed a verdict and reports `found: Ran 203 tests` for the worker, the count `#114` raises to 211 through the single source `Tests/expected-worker-tests.txt`. The run checked out `refs/pull/120/merge`, whose tree is `f356838`'s tree, so the merge itself is what these verdicts cover. |
| 2026-11-14 | `be9a46d` (merge of PR #49) | no post-merge run | merge of `675ae0a` after five green required checks; no `main` push matrix was created, which is the behaviour PR #49 introduced. The `pull_request` run had checked out `refs/pull/49/merge`, whose tree is this commit's tree, so no tree went unvalidated |

`ci.yml` runs on `pull_request` targeting `main` and on pushes to
`v1-macos-delivery`, `m5-cross-platform-core` and `ci/**`; pushes to `main` no
longer run it (see
[Post-merge runs and CI cadence](#post-merge-runs-and-ci-cadence)). The
pull-request event checks out `refs/pull/N/merge` — the head merged into the
current `main` — so the run validates exactly the tree the merge commit will
contain. A pull request stacked on another feature branch still receives no
checks, because the base is not `main`. PR #43 was opened that way and never
ran; its commits were folded into PR #42 instead (which targets `main`) and #43
was closed as merged when the base branch merged. Any new work that needs a
green run must target `main`, either directly or by merging the base branch in.


PR #13 was merged with a normal merge commit after every required context and
the non-required `Windows StudioCore` job reported success on the final head.
The post-merge `main` run `43430686940` had jobs `131903102518` (Windows
StudioCore), `131903102840` (Platform-neutral Conformance), `131903102866`
(StudioCore Boundary) and `131903102899` (macOS Integration), all completed with
`success`. The four logs contained zero `Node.js … is deprecated` lines, which
is the acceptance criterion stated above.

The `Windows StudioCore` step log on `windows-2025` (Windows Server 2025,
10.0.26100, Actions Runner 2.338.2) ends with:

```
-> building StudioCore on Microsoft Windows NT 10.0.26100.0
StudioCore: 260 checks passed
-> building the StudioCore C ABI library
-> compiling the C11 ABI test against the public header
-> linking the C test with the Swift libraries
ABI TESTS: PASS (86 checks)
StudioCore Windows portability check: PASS
R1 conformance: PASS
```

The first real runs exposed four defects that no macOS run could show. Each was
fixed on the branch:

1. PowerShell `-match` is case-insensitive, so `\bColor\b` matched the lowercase
   `.color` property and the boundary scan failed on `Adjustments.swift`. The
   scan now uses `-cmatch`, matching the case-sensitive `grep -E` gate.
2. Git for Windows ships a coreutils `link.exe` that shadowed the MSVC linker
   the Swift driver calls. The script now resolves the VC tools directory
   through `vswhere` and puts it first.
3. The fixtures are compared byte for byte and the repository had no
   `.gitattributes`, so the Windows checkout rewrote every text file to CRLF.
   `* text=auto eol=lf` now pins the working tree on every host.
4. `Tests/ABI/abi_tests.c` read and wrote its state length inside one argument
   list. That is unsequenced behaviour: it happened to pass with the macOS
   compiler and failed with the Windows one. The length is now computed at each
   call site.

This proves the shared module, its C ABI and the conformance fixtures work with
a native Windows Swift toolchain. It says nothing about the host application;
that is the next job.

### Windows App run (2026-11-13, PR #14)

Run `43439843389` on `28f8462`, job `132239473907` (`windows-2025`), succeeded
and the log ends with:

```
-> building studioscore_core.dll
-> checking the DLL export table
   all 13 exports present
-> collecting the Swift runtime
   copied 142 runtime DLLs
-> publishing the WPF host (win-x64, self-contained)
-> running the Windows host tests
WINDOWS HOST TESTS: PASS (55 checks)
-> smoke-running the published app
   the published app loaded its window: 'Retouch Studio' (native handle 262482)
WINDOWS APP BUILD: PASS
```

The three required macOS contexts reported success on the same head. What is
now proven: the StudioCore C ABI links into a real DLL on Windows, the WPF host
publishes self-contained for x64, its 55 checks pass against the real DLL and
WIC, and the published executable reaches a loaded window. What is still
**NOT VERIFIED**: pixel parity with macOS, HEIC, 16-bit output, metadata, an
installer, a zip release, AI tools and behaviour on a real desktop session.

The first runs of this job found real faults rather than infra noise: a host
test asserted the wrong undo rule (an uncommitted edit is already undoable in
`DocumentHistory`); the smoke check polled `MainWindowHandle`, which a hosted
session does not always expose, and was replaced by a marker written from the
loaded window; and a WPF binding then threw
`Cannot find non-neutral culture related to 'en-us'` on first layout because
`InvariantGlobalization` was on. All three were fixed on the branch. A later
`Windows StudioCore` execution on the same head failed in the Swift toolchain
installer with exit code 12006 before any check ran; the job was re-run and is
recorded above as green.

### Windows App run (2026-11-14, PR #15)

Run `43534410772` on `d0673d8`, all five jobs succeeded. The `Windows App` step
log ends with:

```
-> running the Windows host tests
WINDOWS HOST TESTS: PASS (69 checks)
```

The 14 new checks open the shared macOS fixtures
(`Tests/Fixtures/ProjectV3/project-v3-full.retouch` and
`ProjectV4/project-v4-full.retouch`), save them back, and compare the parsed
JSON with the fixture (key order and whitespace are not part of the portable
contract, so this is structural equality, not byte identity), prove the unknown
top-level key and required feature survive, and prove a v3 save stays v3 with
unkeyed geometry. The unknown key is asserted on the save after a
reopen: the C ABI returns the typed record and carries unknown top-level keys
in the write context, so checking the reopened record was a wrong assertion and
failed the first run of this job before it was corrected in `d0673d8`.

## Release pipeline

[`.github/workflows/release.yml`](../.github/workflows/release.yml) builds an
arm64 DMG, an x86_64 DMG, runs the Windows StudioCore portability job, verifies
every SHA-256 manifest, and publishes a GitHub Release. It triggers on `v*` tag
pushes and on manual dispatch. Only the `release` job carries
`if: startsWith(github.ref, 'refs/tags/v')` (`release.yml:160`), so a manual
dispatch builds and uploads the per-run artifacts to the run but never creates
a Release.

The release job's conditions were corrected on 2026-11-15
(`release.yml:151-167`). It used to inherit the skip of a gated job through
`needs`, so while `WINDOWS_APP_READY` was unset a tag skipped `windows-app`,
skipped the dependent `release`, and produced no Release at all. The job now
uses `always()` with explicit result checks: it runs when every macOS and core
job is `success` and `windows-app` is `success` or `skipped`, and it is skipped
when any of them is `failure` or `cancelled`; `!cancelled()` keeps an
explicitly cancelled run from publishing. A skipped Windows application
therefore publishes the macOS artifacts, and a failed job still blocks the
release.

The release job also runs `Tools/check-versions.sh` with the tag version
(`release.yml:174-175`) before downloading artifacts, so a tag that disagrees
with `Resources/Info.plist` and `Windows/Directory.Build.props` fails the
release instead of publishing mislabelled files. CI runs the same script
without a tag (`ci.yml:73-74`), so the two version sources cannot drift between
releases.

The Windows application job is gated behind the repository variable
`WINDOWS_APP_READY=true` (`release.yml:111` as cited then; the gate is `release.yml:125`, job header `:121`, re-measured 2026-12-01). With the variable unset a tag run
skips it, and since 2026-11-15 the release still publishes the macOS artifacts
without a Windows package. A green release therefore never implies a Windows
product. The gate is a product decision, not a statement that the job is
untested: the dispatch recorded on 2026-11-14 (run 43598113385) built and
uploaded both DMGs and the Windows zip and MSI, and the required `Windows App`
check runs the same script on every PR. A job-level `hashFiles()` condition
would be read before `actions/checkout`, so it was replaced with the repository
variable.

No paid signing certificate or notarization is used; macOS builds are ad-hoc
signed and Windows output is unsigned.

## Post-merge runs and CI cadence

Since 2026-11-14 `ci.yml` no longer runs on pushes to `main`. The reason is
that the post-merge matrix was a provable duplicate: strict required checks
force the pull-request head to contain the current `main` tip, and the
`pull_request` checkout uses `refs/pull/N/merge`, whose tree is exactly the
tree of the merge commit GitHub then creates. The five jobs for that tree had
already passed before the merge, so the push run re-validated the same tree for
about twenty minutes of hosted-runner time and competed with the next
workstream's runs. PR #47 and PR #48 are the last two merges with a post-merge
run recorded in [Verified runs](#verified-runs) above.

What replaces it:

- `workflow_dispatch` still starts the full five-job matrix on any ref, so a
  direct push to `main` (outside this project's policy) can be validated by
  dispatching on that SHA.
- Pushes to `ci/**` still run the workflow, so a workflow change is tested
  before it is proposed.
- `concurrency` cancels a superseded `pull_request` run when the same PR is
  pushed again; `cancel-in-progress` is off for non-PR events, so an
  intentionally dispatched run is never cancelled.
- The full matrix runs once per coherent merge candidate. Intermediate commits
  are validated with focused local suites; a red or missing required check
  still blocks the merge.
- Since the 2026-11-14 steering ([`WORKFLOW.md`](WORKFLOW.md)) development is
  GitHub-based and milestone-driven: work is pushed continuously to organized
  development branches (folded into the shared `develop` integration branch),
  a dispatch on `develop` or the milestone branch runs the full matrix at a
  milestone boundary, and a milestone PR is the only PR that reaches `main`.
  Targeted checks run during development; there are no per-task PRs, no
  documentation-only PRs and no re-dispatches for an unchanged head.

If GitHub's settings ever require a post-merge run again, re-add `main` to the
`push.branches` list in `ci.yml`; the rest of the gate is unchanged.

## Branch protection for `main`

All five status checks are required. Their exact context names were read from
the check runs of `main` at `4a034cd` before the protection was changed:

```
StudioCore Boundary
Platform-neutral Conformance
macOS Integration
Windows StudioCore
Windows App
```

The policy was applied on 2026-11-14 and read back with
`gh api repos/iR0ham/RetouchStudio/branches/main/protection`: strict, the five
contexts above, `enforce_admins` on, force pushes off, deletions off, no
required review. The read-back is:

```json
{"strict": true,
 "contexts": ["StudioCore Boundary", "Platform-neutral Conformance",
              "macOS Integration", "Windows StudioCore", "Windows App"],
 "admins": true, "force_push": false, "deletions": false}
```

The configuration is reproduced here so it can be re-applied if it is ever
lost. The `checks` form binds each context to the GitHub Actions app, which is
the binding the live policy uses:

```bash
gh api -X PATCH \
  repos/iR0ham/RetouchStudio/branches/main/protection/required_status_checks \
  --input - <<'JSON'
{
  "strict": true,
  "checks": [
    {"context": "StudioCore Boundary", "app_id": 15368},
    {"context": "Platform-neutral Conformance", "app_id": 15368},
    {"context": "macOS Integration", "app_id": 15368},
    {"context": "Windows StudioCore", "app_id": 15368},
    {"context": "Windows App", "app_id": 15368}
  ]
}
JSON
```

Because the checks are strict, every PR must be re-run against the current
`main` before merging. That is what blocked nothing in the 2026-11-13
consolidation, but it does mean an old green run is never enough.

## Scope

The macOS jobs prove the module boundary, the conformance fixtures and the
macOS suites on the runner images named above. They say nothing about rendering
parity, Vision, AI runtime or UI behavior on any other platform. `Windows
StudioCore` proves only that `StudioCore` compiles and passes its own tests with
a Windows toolchain. `Windows App` proves that the light editor in `Windows/`
builds and opens a window on `windows-2025`; it does not prove macOS parity,
packaging or a shipped Windows product.

Linux is not implemented. It remains on the long-term roadmap and starts only
after a Windows release candidate is verified; the repository ships no Linux
build and no CI job here validates one.

The GitHub-hosted `macos-14` runner image was retired on 2026-11-02. This
workflow therefore uses `macos-15` (arm64) instead.

## W5-5 gate audit (2026-11-18)

An audit of the five `CI` jobs against the W5-5 brief ("missing gates,
duplicated or misleading checks") produced four findings; three are
implemented here, one is recorded for the owner. Evidence standard: the
findings below were read from `ci.yml` at `67486d0` plus the scripts the
jobs invoke, not from memory.

1. **Missing gate — a pull request targeting `develop` ran no CI.**
   `on.pull_request.branches` listed only `main`, so any stacked or staged PR
   against the integration branch was unguarded. `develop` is now listed next
   to `main`. Pushes stay deliberately unlisted for both branches (the merge
   tree has already been proven by the pull-request run; the comment at the
   top of `ci.yml` records that reasoning).
2. **Missing gate — `Windows StudioCore` had no verdict assertion.** Every
   other job asserts its recorded verdict from the log (macOS asserts the
   suite lines, Windows App asserts five verdicts), but `windows-core` relied
   on the script's exit code through a bare invocation. The run step now tees
   to a log and a new assert step requires `StudioCore Windows portability
   check: PASS`; the script prints that line only after `if ($failed) { exit
   1 }` passes, so a partially-run script fails the assert exactly the way
   the Windows App job's comment describes. The log is added to the failure
   upload.
3. **Misleading gap — the acceptance harness was untested.** The W5-4 harness
   (`worker/tools/upscale_acceptance.py`) existed as a tool with no
   regression coverage, so a protocol change could silently break the very
   gate the owner will later trust. `worker/tests/test_upscale_acceptance_tool.py`
   now drives the harness as a subprocess against a deterministic fake engine
   over a real socket and judges both outcomes the real approval will
   produce: exit 2 with the recorded refusal when the capability is not
   `supported`, and the five-gate pass (dimensions, provenance, cleanup,
   provider, cancelCleanup) with the cancelled job leaving nothing. The
   worker suite count moves `120 → 122` and every pin (`Tests/run-worker.sh`,
   `ci.yml`, `Docs/W5_ADAPTERS.md`, `Docs/worker-regressions/README.md`)
   moves with it; the new pin is unverified until the next macOS job executes
   the suite.
4. **Deliberate duplication, now recorded rather than removed.**
   `StudioCore Boundary` (macOS, fast PR signal) and the StudioCore step
   inside `macos-integration` run the same script, and the platform-neutral
   conformance gate runs on both `ubuntu-24.04` and the Windows image. Both
   are intentional: the boundary exists for early signal, the integration
   copy pins the verdict into the full-suite log, and the double-platform
   conformance is what makes "platform-neutral" a tested claim rather than a
   name. Removing either would save a minute and lose a proof, so they stay
   and are recorded here as deliberate.

Also in this branch, from the independent review of PR #70: the Windows
provider record for an unavailable runtime carried its explanation under
`error` while macOS and the shared fixture's unavailable-shape convention use
`reason` (the macOS suite asserts the field). The Windows adapter now emits
`reason`, and both platforms' contract tests assert the fixture provider
shape `{id, state, execution_providers}` with the `reason` explanation when
unavailable. The Windows runner can only observe the available shape live;
the unavailable branch is exercised by the macOS helper test, and that
asymmetry is stated in the Windows test's comment.

Follow-up (2026-11-18, `0688fa9`): opening PR #71 (base `w5-4/upscaler`) with
no checks reported exposed the same unguarded-PR class as finding 1 — the
filter matched only the two integration branches, so a stacked milestone PR
ran nothing. `pull_request.branches` now also carries `w5-**`, so every PR in
the W5 stack passes the same five contexts regardless of where its base
lands. The audit's finding 1 therefore closes in its general form.

Follow-up (2026-11-18, after `480fe88`): **finding 5 — the Intel slice is not
a gate, and its local run already fails at the base.** The macOS Integration
job pins `RETOUCH_ARCH: arm64`, so none of the five required contexts compiles
or runs an x86_64 test binary; `Docs/CROSS_PLATFORM_COMPATIBILITY.md` has
always labelled the x86_64 result as Rosetta evidence rather than native Intel
validation. Measuring it on this head for the W5-4 verification round gave
`StudioCore: 288 checks passed`, `ABI TESTS: PASS (104 checks)` and
`ENGINE / MODEL / RUNTIME PROCESS / RUNTIME V2 TESTS: PASS`, but
`MODEL STORE TESTS: FAIL (11)` — the cases whose *child process* performs the
install ([10] lease-during-delete, [12] two processes one winner, [13] crash
injection; in-process fixture installs all pass under the same translation).
The identical 11 checks fail when the same suite is built and run at the base
commit `40b157f`, which carries none of W5-4's changes and touches none of
`ModelStore`, `ModelManager`, `LockFile`, `ModelCatalog` or
`ModelStoreTests`, so the failure is a property of `main` on this machine that
this round discovered rather than a finding against either PR. The mechanism
is **not root-caused here and no claim about it is made.** Options for the
owner, in order of cost: run the x86_64 suites as a sixth, non-required CI
context on the `macos-15` runner (`arch -x86_64`, which would have caught this
before it reached a milestone branch); root-cause the child-process install
failure in its own slice; or record the arm64-only scope in
`Docs/CROSS_PLATFORM_COMPATIBILITY.md` and accept it as Rosetta evidence with
a known gap. Nothing in W5-4 or W5-5 changes this behaviour.

**Resolution (2026-11-18, `fix/model-test-child-platform`): the middle option
was taken and the cause was in the harness, not in Rosetta.**

- Root cause. The `--install-once` and `--delete-once` child modes built their
  `ModelStore` without a `platform:` argument, so it took the default
  `ModelPlatform.current` (`Sources/RetouchStudio/Models/ModelStore.swift:227`),
  which is chosen by `#if arch(arm64)` in
  `Sources/RetouchStudio/Models/ModelCatalog.swift:248-255`. An x86_64-compiled
  child therefore asked for `macos-x64`, which no fixture catalog offers — every
  entry in `Tests/Fixtures/model-store/` lists `["macos-arm64","windows-x64"]`
  and `macos-x64` appears nowhere — so `install` refused at its own platform
  guard (`ModelStore.swift:320-321`, via `ModelCatalog.swift:137-139`) and the
  child exited 2 before any socket, lock, staging tree or crash hook was
  reached. The parent always passed the fixture platform explicitly, which is
  why only the child-process cases failed and why in-process installs passed
  under the same translation. That explains each recorded symptom: `[2, 2]`
  where `[0, 3]` was expected, status 2 instead of 86, a staging count of 0
  because no staging was ever created, and a delete that saw no lease.
- Fix. One `fixturePlatform` constant in `Tests/ModelStoreTests.swift`, now used
  by the parent store, both child modes and the legacy-layout store, so a child
  cannot resolve a different platform from the parent that launched it. No
  product code changed.
- Measured on this head, this machine (MacBook Air M3), one variable at a time,
  same command in both runs
  (`RETOUCH_WORKER_PYTHON=<a project-local virtual-environment interpreter> RETOUCH_ARCH=x86_64 Tests/run.sh`):
  at `36dd06d` without the constant, `MODEL STORE TESTS: FAIL (11)` — the ten
  child-process checks named in finding 5 plus their summary line; with the
  constant, the full x86_64 matrix is green: `StudioCore: 288 checks passed`,
  `ABI TESTS: PASS (104 checks)` and `ENGINE / MODEL / MODEL STORE / RUNTIME
  PROCESS / RUNTIME V2 TESTS: PASS`, matrix exit 0. On arm64, `MODEL STORE
  TESTS` exits 0 both with and without the constant, which is the expected
  result and the reason no CI context ever noticed: `ModelPlatform.current`
  already equals the fixture platform there.
- What this does not buy. No required context compiles an x86_64 test binary, so
  CI cannot regress this either way; the guard is the shared constant, this
  record, and the local recipe above. Native Intel hardware remains
  **NOT VERIFIED** — the green x86_64 result is Rosetta evidence on Apple
  silicon, as `Docs/CROSS_PLATFORM_COMPATIBILITY.md` has always labelled it.
- One product question this surfaced, unchanged by the fix and still the owner's.
  `Resources/model-catalog.json` gives no entry a `macos-x64` platform
  (`flux2-klein-4b-q4`, `sam2.1-hiera-tiny` and `swin2sr-x4` are
  `["macos-arm64"]`, `migan` is `["macos-arm64","windows-x64"]`) while
  `.github/workflows/release.yml` builds a `macos-x86_64` slice. An Intel build
  therefore reports every model `.unsupportedPlatform`
  (`ModelStore.swift:247`). That is consistent with the recorded arm64-only AI
  packaging decision, so nothing was changed here; making models available on
  Intel is a catalog, measurement and licensing decision, not a string edit.

## Worker payload and lock jobs — advisory (2026-11-21)

**Correction to the status line and to "What each check proves" above, which
describe the gate set as it stood on 2026-11-14.** PR #104 (merged as
`80b23eea7` on 2026-11-21, "Prove the shipping worker lock and payload in CI")
added two jobs to `.github/workflows/ci.yml`; neither is a required context.
The five contexts in the table at the top of this document remain the required
set, and the branch protection check confirms it (the required list still names
only `StudioCore Boundary`, `Platform-neutral Conformance`, `macOS Integration`,
`Windows StudioCore` and `Windows App`).

| Job | Runner | What it runs | Gate state |
|---|---|---|---|
| `Worker Lock Closure` | `macos-15` | Resolves `worker/requirements.lock` with `pip --dry-run --report`, then `worker/tools/lock_closure.py --report` proves the resolver picked exactly the locked set and that the shipped package's third-party imports are pinned | Advisory: not a required context. The job itself has no `continue-on-error`, so a failure marks the run failed even though it cannot block a merge |
| `Worker Payload Bundle` | `macos-15` | Builds the pinned runtime, installs the full lock, runs `pip_check_gate.py`, bundles `Tools/bundle-worker.sh`, packages with `Tools/make-runtime.sh`, verifies the archive's distribution set with `worker/tools/verify_payload.py`, then imports from the extracted runtime | Advisory: `continue-on-error: true` and not a required context |

**Owner ruling (2026-11-21).** Both jobs stay advisory until the fail-open
paths in their first version are closed and the checks are shown to fail when a
defect is seeded. That work is on the `w5-worker-gates-failclosed` branch and
does not promote either job: the three holes were

1. the import guard accepted `except Exception:`, a bare `except:` and
   `BaseException` as proof that an import was optional, so a missing pin
   behind the common defensive idiom passed;
2. the `pip check` step discarded the exit status and stderr, so a crashed
   check with empty stdout passed;
3. the archive check compared dist-info *counts*, so a duplicated, renamed or
   wrong-version distribution passed while the count stayed at 68 for 67 pins.

The promotion criteria are: (a) those three checks judge identity and status,
not presence or count; (b) each seeding runs in the required macOS job, not
only by hand; (c) a deliberately seeded defect is shown to fail the job it
targets; (d) a green streak on `main` long enough to show the jobs are not
flaky on the hosted runners. Only then should the two names be added to the
required contexts, and `continue-on-error` removed from `Worker Payload
Bundle`. This addendum records the state; it does not change branch
protection.

## CI follow-ups registered 2026-11-26 (not implemented in this document)

Two gaps were confirmed while making the macOS Integration record above
truthful. **Neither is fixed**: both need edits under `.github/`, and the
single-source item additionally needs a file the workflow can read, so they are
separate engineering follow-ups rather than part of the documentation pass that
produced this section.

**CI-LOG-PERSIST-1 — a green run archives no log.** Every log-uploading step in
`ci.yml` is gated on failure, so when a job passes there is no archived artifact to
audit afterwards and the claim "CI was green on this head" cannot be re-checked line
by line: `ci.yml:56-57` (`studioscore-boundary`, `Upload gate log`),
`ci.yml:120-121` (`platform-conformance`, `Upload gate log`), `ci.yml:209-210`
(`macos-integration`, `Upload suite log`), `ci.yml:286-287`
(`worker-lock-closure`, `Upload the closure log`), `ci.yml:491-492`
(`windows-core`, `Upload gate logs`) and `ci.yml:572-573` (`windows-app`,
`Upload the published host on failure`) all carry `if: failure()`, and each of
those six sets `if-no-files-found: ignore` (`:62`, `:126`, `:219`, `:294`,
`:500`, `:580`). The counter-example already in the file is `ci.yml:565-570`
(`Upload the packaged zip and MSI`): no `if:` and `if-no-files-found: error`.
The one-line change that closes the gap is `if: failure()` → `if: always()` on
the log steps. The scope of the gap is storage, not visibility: each run step
`tee`s to the console as well, so a green run's verdict lines remain readable in the
Actions job page for as long as GitHub keeps that run's log — what is missing is the
downloadable artifact a reviewer can diff or re-grep. Until this
lands, "the archived macOS log proves X" is only available for a **failed**
attempt.

**CI-VERDICT-SINGLE-SOURCE-2 — the assertion list has no source of truth.**
`ci.yml:179-207` hardcodes eleven verdict literals while only the worker count
is derived from a file (`Tests/expected-worker-tests.txt`, used at
`ci.yml:184`). The list this needs already exists in prose form —
`Tests/run.sh:41-42` and `Tests/run.sh:61-70` enumerate exactly the gates and
suites that run — what is missing is a machine-readable file the workflow can
iterate, so the fix is to drive the loop from one authoritative suite/verdict list
and have `Tests/run.sh` consume the same source. That closes the mechanism behind
**A4** (`Docs/RELEASE_2.0.0_READINESS.md:881-883`) rather than patching one suite
name at a time, and it needs a `Tests/` file besides the workflow, which is why it
is a follow-up and not a documentation edit. Naming the two currently-unasserted
verdicts by hand would leave the same hole for the next suite.

## Publish gate trust limit — dated addendum, 2026-11-28

`Docs/RELEASING.md` §6.1 carries the operator-facing version of this text; the
workflow step's own `# Trust limit` comment block carries it in place
(`.github/workflows/release.yml:273-292`). *(Dated anchor reconciliation
2026-11-28: this citation read `:253-267` above, which was accurate for every
revision from `4a2169d`, where the block was introduced, through `3181d93`; the CR
guard commit `25cbbdf` moved the block to `:267-282` and the comment-only pass on
top of it to `:273-292`. The sentence's substance is unchanged — the block is
still where the gate states its own limit.)* Restated here because this is the
document a reviewer of the gate reads.

The `Verify every checksum before publishing` step proves **self-consistency**
of the `artifacts/` directory, not **artifact authenticity**. The directory is
what `actions/download-artifact@v8` (`release.yml:190-194`) downloaded from the
same run that built the payloads (`:55-62`, `:85-92`, `:154-163`), so every
bytes-to-record match the gate checks is a comparison inside one trust domain.
A green gate therefore does **not** certify that the bytes descend from reviewed
source, and it does not contain an attacker.

The trust boundary is **write access to this run's uploaded workflow artifacts, or
to the code that produces them**: anyone who can put a payload and a manifest named
by the allow-list (`is_uploaded_manifest` at `release.yml:296-304`, four patterns at
`:298-301`) next to each other passes the record-shape pre-check (`:325-327`), the
CR refusal (`:340-344`), `sha256sum -c --strict` (`:345`) and the unlisted-artifact
sweep (refusal at `:368`) in full. *(Dated correction 2026-11-28: this sentence
originally named the boundary "write access to the release asset store", which is
the wrong noun — nothing in this step reads a GitHub Release, and the same sentence
in `.github/workflows/release.yml` and `Docs/RELEASING.md` §6.1 was corrected the
same day so all three agree. The line anchors moved with `25cbbdf`: they read
`:271-279`/`:273-276`/`:300-302`/`:305`/`:328` when accurate at `4a2169d`–`3181d93`.)*
A second limit follows from position rather than permission: the step is
**pre-publish only**. It runs before the `Publish` step's `gh release create`
(`:385`), so it cannot see an asset added, replaced or removed after publication,
and the publish job itself holds `contents: write` (`:185`) — the same permission
that would be needed to do that. What the gate is for is the
accident class: wrong or missing checksums, truncated or CRLF-mangled records, a
stale payload beside a fresh manifest, a partial architecture matrix, a smuggled
self-authored manifest, a directory entry.

Consequences worth repeating:

- `Tools/test-release-gate.sh` extracts that step body verbatim and runs a
  17-case matrix; `.github/workflows/ci.yml` asserts the literal
  `release gate fixtures: PASS (17 runs, 0 bad)` on ubuntu-24.04, so the
  property list is machine-checked where the GNU semantics actually apply, and
  adding a case requires editing the workflow literal in the same commit
  **(for this branch: NOT RUN — see the reconciliation subsection below, and note
  that this 17 is the fixture-run count, an unrelated number to the seventeen
  verdict patterns at `ci.yml:214-230` that merely happens to be equal to it)**.
- The CRLF hedge in the step comment was measured on macOS rather than assumed,
  and that measurement is now a dated record of the pre-guard gate: a CRLF
  manifest was refused by `sha256sum -c --strict` itself with
  `sha256sum:  RetouchStudio-1.0.0-arm64.dmg\r: No such file or directory`
  (gate exit 1), and it was refused identically for a correct and a wrong digest
  — so on Darwin that case was a filename-lookup refusal, not a digest witness.
  Measured 2026-11-28 with `sha256sum (Darwin) 1.0` and bash
  3.2.57(1)-release in this checkout; GNU behaviour is unmeasured locally.
  *(Dated correction 2026-11-28, commit `25cbbdf`: that outcome is no longer what
  the gate relies on. The step now refuses any manifest containing a CR byte at
  `release.yml:340-344`, before any verifier is reached, with its own message
  `release: <manifest> contains CR bytes; refusing`, so the refusal does not
  depend on a host's CR handling and the sentence "the assertion belongs in the
  ubuntu job and not in a macOS fixture expectation" no longer applies to it.
  Coverage of the change, measured on this tree: deleting the guard block turns
  exactly one fixture BAD (`crlf-manifest-wrong-digest: output lacks 'contains CR
  bytes'`, `FAIL (17 runs, 1 bad)`), while dropping the CR removal at both
  `tr -d '\r'` sites but leaving the awk reads intact still prints
  `PASS (17 runs, 0 bad)` — so layer (a), the `tr` normalisation, deliberately
  has **no fixture coverage of its own** now that the guard fires first, and the
  guard is what makes the CR policy assertable on both platforms. Deleting the
  whole `tr -d '\r' < "$manifest" | ` stage still fails loudly
  (`FAIL (17 runs, 11 bad)`), which shows the matrix is not generally insensitive.
  Logs: `/private/tmp/rs-225-logs/70-suite-no-guard.log`,
  `…/70-suite-no-cr-normalise.log`, `…/70-suite-break-tr.log`.)*
  *(Round-4 NIT-2, dated 2026-11-29: "now that the guard fires first", in the sentence
  above, is the sweep site's reason and not the shape site's. `release.yml:325-326` tests
  `$0 ~ /^[0-9a-f]{64}  [^ ]/` — an unanchored prefix match over `\n`-delimited records, so
  a CRLF line's trailing CR sits past everything the pattern inspects. Deleting the guard and
  turning that site into `cat < "$manifest" | awk` therefore changes **which** line refuses,
  not whether the release is refused: probes p2 and p3 produced byte-identical output
  (`cmp -s` rc 0, 71 bytes each — `…/r4-21-p2p3diff.txt`), while re-anchoring the same site's
  pattern to `^[0-9a-f]{64}  [^ \r]+$` makes the guardless gate print the shape message after
  all (probe p11, `/private/tmp/rs-227-logs/r4-22-nit2d.log`). The sweep site `:361-362`
  really is CR-sensitive, because `substr($0, 67) == want` compares the recorded name byte for
  byte and a surviving CR breaks the match (measured rc 1 on CRLF, rc 0 on LF), so its
  inertness in the shipped gate is exactly and only the guard exiting before `:351`. Per-site
  derivations — probes p2/p3/p5/p6/p8 and the awk micro-probes in
  `/private/tmp/rs-227-logs/r4-19-nit2c.log`, closing probes p9–p11 in `…/r4-22-nit2d.log` —
  are written up in `Docs/RELEASING.md` §6.1. None of the figures above move: the both-sites
  `cat` mutation was re-run at `341b9e8` in the form that preserves awk's input file and still
  printed `release gate fixtures: PASS (17 runs, 0 bad)` with rc 0
  (`/private/tmp/rs-227-logs/r4-18-nit2b.log`, section 3, case `h1`).)*
  *(Round-5 SF-3 correction, dated 2026-11-29, executed at head `359072b`. "None of the figures above
  move" held for the `cat` mutations and did **not** hold for the guard-deletion figure quoted a
  little earlier in this same addendum. Re-measured locally
  (`/private/tmp/rs-231-logs/r5-22-sf3-reproduction.log`): both-sites `cat` still prints
  `release gate fixtures: PASS (17 runs, 0 bad)` with rc 0 (case `s3-both-cat`), as do the
  shape-site-only and sweep-site-only variants (cases `s4-shape-cat`, `s5-sweep-cat`), and deleting
  the whole `tr -d '\r' < "$manifest" | ` stage still prints `FAIL (17 runs, 11 bad)` (case
  `s6-no-tr`). What moved: deleting the CR guard block no longer turns exactly one fixture BAD
  (`FAIL (17 runs, 1 bad)`, `crlf-manifest-wrong-digest: output lacks 'contains CR bytes'`). It now
  aborts at the round-4 extraction pin `Tools/test-release-gate.sh:142` and prints a single stderr
  line `gate body extraction failed (CR guard)` with rc 1, zero `ok` lines and no verdict line at all
  (case `s2-guard-deleted`). `/private/tmp/rs-227-logs/pm-r4-verify.log` section 2, case `M2`, had
  already recorded that abort (`ok=0 bad=0 early_exit=1`) when the figure above was written, so this
  is a late correction and not a new discovery; the old figures stay above as the record of the
  revision they were measured at. Full round-5 self-protection work, including the measured edit
  floor and the registered limits, is in the section "Release-gate self-protection (SEC-HYGIENE
  round 5)" at the end of this document.)*
- This addendum changes no release-readiness verdict. Signing is ad-hoc only
  and release readiness stays BLOCKED; the point of the section is that a green
  publish gate is not evidence of authentic artifacts.

## Landing anchor reconciliation and gate-fixture registration — dated addendum, 2026-11-28

Every number below was measured in this checkout on 2026-11-28 (commands and
full output are in the task log). **Classification: anchor drift on landing, not
false claims.** Each older sentence cited here was accurate at the revision it
named and is kept unchanged as that revision's record.

### What landed

- `Tests/run.sh` is 71 lines and runs two boundary gates plus **eleven** Swift
  suites: `./Tests/run-studiocore.sh "$TARGET_ARCH"` and
  `./Tests/run-abi.sh "$TARGET_ARCH" "$SDK"` at `:41-42`, then `run_suite` calls
  at `:61-71`. The eleventh is `run_suite Tests/UpdateNetworkTests.swift
  updatenetworktests` at `:71`. Diff proof:
  `git diff fd2ce021..HEAD -- Tests/run.sh` reports `1 file changed,
  1 insertion(+)` and that one line is the `UpdateNetworkTests` call.
- `.github/workflows/ci.yml` grew `597 → 615` lines versus `fd2ce021` (+18), and
  the macOS integration verdict assertion loop moved: `for verdict in \` from
  `:196` (patterns `:197-212`, sixteen) to `:213` (patterns `:214-230`,
  **seventeen**). The newcomer is `'UPDATE NETWORK TESTS: PASS \(83 checks\)'`
  at `:230`, which is also the line that closes the list with `; do`. The
  derived worker count remains the first entry (`:214`), read from
  `Tests/expected-worker-tests.txt` at `:212`. So a pre-merge citation below the
  gate step shifts by about +17, not +13.

### `Tools/test-release-gate.sh` is now registered in a document

Before this branch no file under `Docs/` mentioned it — measured
`git grep -l 'test-release-gate' 3b34087 -- Docs/` returns nothing, and the same
query for `release gate fixtures` returns nothing. The suite:

- extracts the body of the release step `Verify every checksum before
  publishing` **verbatim** from `.github/workflows/release.yml` with awk
  (`Tools/test-release-gate.sh:65-70`), then pins the extraction with three
  greps and a line-count floor (`:75-78`) so a renamed or re-indented step
  cannot yield an empty body and still print a green verdict;
  *(Dated correction 2026-11-28: those two ranges and the header range below were
  off by a few lines and are re-measured here. At `3b34087`, the tree this note
  was first written against, the awk extraction is `:62-67` and the pins are
  `:72-75`; at `3181d93` they are `:66-71` and `:76-79`; at `25cbbdf`, and
  unchanged at the comment-only pass `2bf0243` that follows it, they are
  `:67-72` and `:77-80`. The property list runs `:17-39` at `3b34087` (where
  that line declared sixteen proven properties and P11 did not exist yet; its
  literal wording is recoverable with
  `git show 3b34087:Tools/test-release-gate.sh` and is paraphrased here so the
  superseded-count grep stays a clean zero-hit check instead of needing a
  caveat), `:17-43` at `3181d93` and `:17-44` here, where P11 describes the
  guard rather than the verifier. So
  `:65-70`/`:75-78`/`:17-42` were never accurate at any revision of this branch,
  unlike the other corrections in this section: this is a mis-citation at
  landing, not anchor drift. Commands and output:
  `/private/tmp/rs-225-logs/67-tg-anchors.log`, `…/72-tg-header.log`.)*
  *(Round-4 re-measurement, dated 2026-11-29: the sentence above is stale again on this
  branch, because SHOULD-FIX-2 added pins to the very block it describes. At `341b9e8` —
  `wc -l` and `grep -n` recorded in `/private/tmp/rs-227-logs/r4-20-facts.log` — the harness
  is **253** lines (220 at `dc13655`), the awk extraction runs `:77-82` with its four program
  lines at `:78-81`, the three extraction greps are `:87-89` and the `-ge 40` line-count floor
  is `:90`. The new CR-guard pins are `:95-97`: the shared `CR_GUARD_MESSAGE` at `:95`, its
  non-empty test at `:96`, and the `grep -qF` of the full message against the extracted body
  at `:97`. `run_guard_case` is defined at `:156-163` and called exactly once, at `:247`; the
  verdict printfs are `:250` (FAIL) and `:253` (PASS); the property list is still `:17-44`,
  now followed by the round-4 coupling note at `:46-54`. So "with awk
  (`Tools/test-release-gate.sh:65-70`)" and "three greps and a line-count floor (`:75-78`)"
  are void, and so are the `:67-72`/`:77-80` that the correction immediately above measured
  at `25cbbdf` and `2bf0243`; the pin set is now three greps, a line-count floor, a non-empty
  test and a fourth grep. These ranges are stamped to `341b9e8` and hold at this round's final
  head because the documentation commit that follows touches only `Docs/` — proved by
  `git diff --name-only 341b9e8..HEAD` in the round-4 battery — and any later harness edit has
  to restate them the same way.)*
- runs a 17-case matrix whose properties P0–P11 are listed in its header
  comment (`:17-42`, re-measured to `:17-44` at this head by the dated
  correction above): legitimacy of the full and macOS-only layouts, a legal
  record whose name contains spaces, empty and mixed manifests in both glob
  slots, a record naming a missing file, an unlisted payload, a smuggled payload
  shipping its own `*.sha256`, a dotfile, directory entries, an uppercase
  digest, a missing mandatory architecture, no manifests at all, and a CRLF
  manifest carrying a wrong digest;
- ends with the single verdict line
  `release gate fixtures: PASS (17 runs, 0 bad)`.
- is executed in CI by the `Platform-neutral Conformance` job
  (`ci.yml:64-66`, `runs-on: ubuntu-24.04`): the step `Run release gate
  fixtures` is at `ci.yml:118`, the invocation
  `./Tools/test-release-gate.sh 2>&1 | tee -a "$RUNNER_TEMP/conformance.log"` is
  at `:121`, and the assertion
  `grep -qxF 'release gate fixtures: PASS (17 runs, 0 bad)'` is at `:126`.
  That pairing is what answers the standing objection that macOS
  `/sbin/sha256sum` reports `sha256sum (Darwin) 1.0` rather than GNU: the
  property list is exercised on the runner family the publish job itself uses.
  **The CI result for this branch is NOT RUN** — nothing here has been observed
  green on ubuntu-24.04; the only run behind the statements above is local, on
  bash 3.2.57(1)-release with `sha256sum (Darwin) 1.0`.

`ci.yml:126` is a literal coupling, not a derived count: adding or removing one
`run_case` changes the printed number and the ubuntu job fails unless the
workflow text changes in the same commit. That is why the CRLF case designed on
2026-11-28 lands together with its literal in one commit — the new case, the
script's own `Properties proven` header, `ci.yml:126` and every count quoted
above move 16 → 17 simultaneously. Earlier sentences in this same branch, written
before that commit existed, described the case as designed-but-uncommitted; they
are corrected here rather than left contradicting the tree. The case is
platform-neutral by construction: it pairs CRLF line endings with a **wrong**
digest, which every possible CR interpretation must refuse (strip the CR and the
digest mismatches, keep it and the recorded file name does not exist). The
opposite assertion — that a CRLF manifest with a *correct* digest is refused —
was deliberately **not** made a fixture, because on macOS that refusal comes from
a filename lookup while GNU may accept the record, so it would encode one
platform's behaviour as a universal requirement. *(Dated update 2026-11-28, commit
`25cbbdf`: once the gate refuses CR bytes itself at `release.yml:340-344`, before
any `sha256sum` is reached, that case stops naming a platform — the expected
outcome is the gate's own message on GNU and Darwin alike. So the case was written
and measured: with it the matrix prints `release gate fixtures: PASS (18 runs, 0
bad)`, and deleting the guard turns two fixtures BAD
(`FAIL (18 runs, 2 bad)`), which is the falsification showing the new case tests
the guard rather than the digest. It is **not committed**: landing it requires the
`ci.yml:126` literal to move `17 runs` → `18 runs` in the same commit, and that
workflow file is contended by the integration branch, so it is handed over as a
prepared script plus its logs (`/private/tmp/rs-225-remed-bin/add_p12.py`,
`/private/tmp/rs-225-logs/40-p12-guarded.log`, `…/40-p12-unguarded.log`). The
sentence above stays as the record of why the earlier round refused it.)*
  *(Round-4 NIT-3, dated 2026-11-29: read that hedge as what changed for GNU, which is a
  **tightening**, and as a property of the step's logic rather than a measurement. Before the
  guard, the manifests the step accepted on GNU were exactly whatever `sha256sum -c --strict`
  happened to tolerate; if GNU does accept a correct-digest CRLF record, that same input is now
  refused by the gate itself at `release.yml:340-344` — pure shell, before `:345` is reached —
  and a guard of that shape can only shrink the accepted set, never admit something the
  verifier would have refused. No GNU run is claimed here: this host has
  `sha256sum (Darwin) 1.0`, no bash 5, no GNU coreutils and no container runtime, so the
  **NOT VERIFIED** bucket in `Docs/RELEASING.md` §6.1 stands unmodified. The shipping
  pipeline's accepted set does not move at all, because every manifest writer emits LF
  explicitly: `Tools/package-windows.ps1:42-43`, `Tools/package-windows-msi.ps1:87-88`,
  `Tools/make-dmg.sh:90-91`, and `.gitattributes:3` (`* text=auto eol=lf`) — 0 CR lines in all
  four, measured at `341b9e8` in `/private/tmp/rs-227-logs/r4-20-facts.log`.)*

### Superseded anchors, kept as records

- `Docs/CI_GATES.md:116-121` states that `Tests/run.sh` "still runs two gates
  plus ten suites (`Tests/run.sh:41-42`, `:61-70`)", that the verdict list
  holds sixteen patterns, and that the pending update-network tier "appends a
  seventeenth pattern … when it merges, which will move these anchors again".
  Accurate at `fd2ce021`; its own prediction has now come true. At this head
  there are eleven suites (`:61-71`) and seventeen patterns (`:214-230`), so
  those counts and the `:61-70` range are void going forward while the 2026-11
  note above them stays as the `fd2ce021` record.
- `Docs/CI_GATES.md:64-68` (the 2026-11-26 correction measured at `5aac9c3a`)
  states that `Tests/run.sh` "runs two gates plus ten suites", with
  `run-studiocore.sh`/`run-abi.sh` at `Tests/run.sh:41-42` and the ten
  `run_suite` calls at `:61-70`. Accurate where it declares itself accurate: at
  `5aac9c3a` the file is 70 lines and the ten calls occupy `:61-70` (measured in
  that blob). At this head `Tests/run.sh` is 71 lines, the eleventh call
  `run_suite Tests/UpdateNetworkTests.swift updatenetworktests` is at `:71`, and
  `:41-42` is unchanged, so "ten" and `:61-70` are void going forward.
- `Tools/test-make-dmg.sh` quoted one `release.yml` and two `ci.yml` anchors that
  later revisions moved; all three now state both values in place (comment-only
  repair — the harness's verdict text, its check lines and its exit behaviour are
  untouched, re-run green on this tree at `d4a8fb8`: 35 indented `✓` lines, zero
  `SKIP` lines, then the single verdict line, so the log carries 36 `✓`-bearing
  lines of which one is the verdict. The harness defines the count itself:
  `pass()` emits the indented form (`Tools/test-make-dmg.sh:107`), the verdict is
  the unindented `echo` at `:630`, and the header rule at `:55-56` is that the
  `✓` count means "executed and passed" — so an earlier draft of this sentence,
  written by the comment pass at `2bf0243`, reported the line total rather than
  the check total.) Measured in the blobs themselves:
  `ci.yml:200` (the `'dmg sidecar fixtures: all cases behaved as expected'`
  pattern) and `ci.yml:213` (`grep -qE "$verdict"`) were correct at `fd2ce021`
  **and** at the commits that wrote them (`82b3b09`, `99b321b`); here they are
  `:217` and `:231`. `release.yml:199-200` was the verbatim plain loop
  `for manifest in *.sha256; do sha256sum -c "$manifest"; done` at `fd2ce021`; the
  hardened step that replaced it arrived with `31cd1da`, and the shipped
  equivalents are the collected glob `manifests=(*.sha256)` at `:305`, the loop at
  `:312` and `sha256sum -c --strict` at `:345`. This is anchor drift from
  integration, and an earlier pass of this review that called the two `ci.yml`
  anchors "wrong at their own landing commit" was itself wrong — the blob
  measurements above refute it. Logs: `/private/tmp/rs-225-logs/79-dmg-anchors.log`,
  `…/80-dmg-prov.log`, `…/81-plainloop-where.log`, `…/82-ci-counts.log`.
- `Docs/CI_GATES.md:859-870` (**CI-VERDICT-SINGLE-SOURCE-2**) cites
  "`ci.yml:179-207` hardcodes eleven verdict literals" with the derived file
  "used at `ci.yml:184`", and names `Tests/run.sh:41-42` plus `:61-70`. The
  `179-207` range could not be matched to any revision available here: measured
  loop openings are `44647b0` → `:163` (nine patterns, terminator `:173`),
  `5aac9c3a` → `:183` (fourteen patterns, `done` at `:198`), `fd2ce021` → `:196`
  (sixteen), this head → `:213` (seventeen). The finding's substance is
  untouched — the list is still hardcoded with no machine-readable source — and
  its current anchors are `ci.yml:213-230`, with the derived worker count at
  `ci.yml:212`, plus `Tests/run.sh:41-42` and `:61-71`. The follow-up now also
  has to cover the M3, MASK QUALITY and ABI verdict counts, which already has
  its own task.
- `Docs/CI_GATES.md:982-986` — its position at `341b9e8`, before the round-4 addenda above
  moved it — cites `Tools/test-release-gate.sh:65-70` for the awk extraction and `:75-78` for
  "three greps and a line-count floor". Both are void at this round's final head, where the
  numbers are the ones the round-4 re-measurement records; the original sentence is kept
  verbatim as the claim it was when written.
- `Docs/RELEASING.md:315-316` (at the reviewed head `dc13655`) states that the two ~390 MB
  statements sit at `:312` and `:376` and that this section's growth "moved each of them by
  103 lines". Measured positions per revision are in
  `/private/tmp/rs-227-logs/r4-13-390revs.log`, and the true shift from `3181d93` to
  `dc13655` is 120. The correction — including the two positions at this round's own head,
  re-measured from the tree being committed — is appended inside `Docs/RELEASING.md` §6.1
  rather than repeated here, so there is still exactly one place to fix when they move again.
- The Swift-side mirror of that anchor (`Docs/RELEASING.md:186`, cited by
  `Sources/RetouchStudio/Core/AIRuntimeInstaller.swift:521` and
  `Tests/RuntimeTransferTests.swift:245`, which pins `let documentedDownload: Int64 =
  390_000_000`) is **unchanged** by this round and stays a ticket: `Sources/**` and the
  CI-pinned test file are outside this round's file scope, and no documentation edit can make
  a comment that nothing reads into a checked contract.

### Correction to the loop-count survey above — dated addendum, 2026-11-28

Re-measured after commit `e735f27`. The survey sentence in the last bullet, and
the range citation in the first bullet, were wrong; nothing else in the section
changes. The first-pass text is kept verbatim above as the record of that pass,
and the corrected measurements are below.

| revision | assertion step | derived-count read | loop opening | pattern lines | derived | hardcoded literals | `done` |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `44647b0` | `:160-177` | none | `:163` | `:164-173` | **0** | **10** | `:176` |
| `5aac9c3a` | `:179-208` | `:182` | `:183` | `:184-195` | **1** (`:184`) | **11** (`:185-195`) | `:198` |
| `fd2ce021` | `:192-225` | `:195` | `:196` | `:197-212` | 1 (`:197`) | 15 (`:198-212`) | `:215` |
| `3b34087` = this head | `:209-243` | `:212` | `:213` | `:214-230` | 1 (`:214`) | 16 (`:215-230`) | `:233` |

`3b34087` and this head give the same row because neither commit on this branch
touches `ci.yml` (measured: `git diff --name-only 3b34087..HEAD` lists only
`.github/workflows/release.yml`, `Docs/RELEASING.md`, `Docs/CI_GATES.md`).

*(Dated correction 2026-11-28: that two-sentence justification is false at this
head and was already false when `3181d93` landed. Re-measured:
`git diff --name-only 3b34087..HEAD` lists **five** files
(`.github/workflows/ci.yml`, `.github/workflows/release.yml`, `Docs/CI_GATES.md`,
`Docs/RELEASING.md`, `Tools/test-release-gate.sh`);
`git log --oneline 3b34087..HEAD -- .github/workflows/ci.yml` names `3181d93`,
whose change to that file is 1 insertion and 1 deletion at `ci.yml:126`
(the gate-count literal there moved `16` → `17`); and the blobs differ —
`ci.yml` is `640681c23872e35c820d4231da0434f4a8cdd3c0` at `3b34087`, `e735f27` and
`f40a571`, and `ab5080d1aa3ccd47b1087faf63e00cb3ba485176` at `3181d93`, `25cbbdf`
and this worktree. The table's **values** still hold at this head — the line that
changed sits in the release-gate step, above the verdict loop, and
`Assert every suite reported a verdict` is still `:209` with `for verdict in \` at
`:213`, patterns `:214-230` and `done` at `:233` (re-measured) — so what is wrong
here is the stated reason, not the row. Anyone citing "the `ci.yml` blob on this
branch" must name the revision: `640681c2…` is the pre-`3181d93` value. Log:
`/private/tmp/rs-225-logs/71-f3-ciyml.log`.)* The
scan is reproducible: walk the file once, record the `- name: Assert every …`
line that precedes `for verdict in \`, take the **first** line whose first field
is `done` after it, and count lines in between that begin (after indentation)
with `'` or `"`; a double-quoted line is the derived one. Line ranges alone
over-count by two, because the loop body is a `grep -qE "$verdict"` line and an
`echo "found: $verdict"` line.

Four corrections, each naming the sentence it supersedes:

- "`44647b0` → `:163` (nine patterns, terminator `:173`)" → **ten** pattern
  lines, `:164-173`, and `:173` is the last pattern (the one carrying `; do`),
  not a terminator; the loop's `done` is `:176`. `44647b0` had no derived count
  at all: `:164` is the literal `'Ran 163 tests'`, which is why the read column
  is "none" and why the hardcoded column is all ten.
- "`5aac9c3a` → `:183` (fourteen patterns, `done` at `:198`)" → **twelve**
  pattern lines, `:184-195`. The `done` at `:198` was correct.
- "The `179-207` range could not be matched to any revision available here" is
  withdrawn. `ci.yml:179-207` **is** the `Assert every suite reported a verdict`
  step at `5aac9c3a` (that step runs `:179-208`, and the wording inside it ends
  at the `echo "no transfer test reported NOT run"` on `:207`), its derived
  worker pattern is `:184` and its eleven hardcoded literals are `:185-195`. So
  **CI-VERDICT-SINGLE-SOURCE-2 was accurate against the revision it was written
  from**, exactly like the older prose at `:69-75` ("greps twelve patterns … the
  other **eleven** (`ci.yml:185-195`)"), which agrees with row two of the table.
  That finding is anchor drift on landing, not a false claim.
- "`Docs/CI_GATES.md:116-121`" is too narrow a range for the clause the bullet
  quotes from it: the "holds **sixteen** patterns" sentence is at `:109-111`,
  while `:116-117` is where the quoted `Tests/run.sh:41-42`, `:61-70` range
  lives; both sit in one dated note spanning `:100-121`, which is the range that
  should have been cited. The substance of the bullet is unaffected.

Two clarifications that are not errors but are easy to misread:

- "its current anchors are `ci.yml:213-230`" spans the loop keyword plus the
  list; the pattern list itself is `:214-230` and `:213` is `for verdict in \`.
  Likewise "the derived worker count at `ci.yml:212`" is the
  `expected_worker_tests=$(tr -d '[:space:]' < Tests/expected-worker-tests.txt)`
  read, while the derived *pattern* using it is `:214`.
- The "sixteen patterns" statement in the `:100-121` note was correct **at
  `fd2ce021`**, which is the revision that note declares it re-measured; the
  seventeenth pattern (`'UPDATE NETWORK TESTS: PASS \(83 checks\)'`, at
  `:230` here) is the update-network tier the same note predicted.

Unchanged by this correction: `Tests/run.sh` is 71 lines and runs two boundary
gates (`:41-42`) plus eleven suites (`:61-71`); `ci.yml` is 615 lines at this
head against 597 at `fd2ce021`; the release-gate fixtures run in the
`Platform-neutral Conformance` job on `ubuntu-24.04` (`ci.yml:66`), invoked at
`ci.yml:121` by the step at `ci.yml:118` and asserted by the literal at
`ci.yml:126`; and the CI result for this branch remains **NOT RUN**.

## Release-gate self-protection (SEC-HYGIENE round 5) — dated addendum, 2026-11-29

Round 4 closed by pinning the shipped checksum gate hard enough that a **single**
edit could silence its CR guard while the fixture matrix still printed its green
verdict. Round 5 hardens `Tools/test-release-gate.sh` against that class and
records what is still open. Everything below was executed on
`/bin/bash` 3.2.57(1)-release (arm64-apple-darwin26) in this clone; the harness
itself runs on the runner at `.github/workflows/ci.yml:121`, and the CI result
for this branch is **NOT RUN**. Release readiness is unchanged and remains
**BLOCKED** (ad-hoc signing only); nothing here licenses a publish.

### Non-goal proofs at the committed head

| Property | Value | Command |
| --- | --- | --- |
| head / tree | `359072b556ccbe2413293eeeab0faa0227910416` / `6c5c6d6e5d98b4dec396375ec683a9aca9b3ea2c` | `git rev-parse HEAD` / `git rev-parse 'HEAD^{tree}'` |
| `.github/workflows/ci.yml` untouched | blob `ab5080d1aa3ccd47b1087faf63e00cb3ba485176`, 615 lines | `git hash-object .github/workflows/ci.yml` |
| `.github/workflows/release.yml` untouched | blob `3a74d70973469896f1f8e34ac6a7be7aa73a8f74` | `git hash-object .github/workflows/release.yml` |
| production gate code unchanged | code-only body digest `8cb906b470f300f95a8e9d0583a38602c142e9259a56a507285663c3f1163da3` over 69 lines | extract the step body, drop `#` comment lines, `sha256sum` |
| fixture count unchanged | 17 | `grep -c 'PASS (17 runs, 0 bad)' .github/workflows/ci.yml` → 1 |
| CI literals unmoved | `ci.yml:126` `release gate fixtures: PASS (17 runs, 0 bad)`, `ci.yml:230` `'UPDATE NETWORK TESTS: PASS \(83 checks\)'` | `grep -n 'release gate fixtures: PASS\|UPDATE NETWORK TESTS: PASS' .github/workflows/ci.yml` |
| harness size | 403 lines, sha256 `48a80a7b5ad546224cb4a492eb323a69734a9558671bf0b9d59f49d9f30a69f9` | `wc -l`, `shasum -a 256` on `Tools/test-release-gate.sh` |
| syntax | `bash -n` rc 0 under `/bin/bash` 3.2.57 | `/bin/bash -n Tools/test-release-gate.sh` |
| YAML still parses | 5 jobs | `/usr/bin/ruby -ryaml -e 'p YAML.load_file(".github/workflows/release.yml")["jobs"].keys'` |

Commits, oldest first, each touching only `Tools/test-release-gate.sh`
(`git log --reverse --format='%h parent=%p %s' 7530d85..HEAD` plus
`git diff-tree --no-commit-id --numstat -r <h>`):

| commit | parent | subject | +/- |
| --- | --- | --- | --- |
| `48e284b` | `7530d85` | test(release): prove the CR guard exits instead of only speaking | +54 −15 |
| `2a460da` | `48e284b` | test(release): refuse a decorative CR guard message constant | +11 −4 |
| `024b720` | `2a460da` | test(release): pin the CR guard constant to the whole refusal sentence | +15 −0 |
| `258b374` | `024b720` | test(release): refuse a matrix that is not the size it advertises | +22 −0 |
| `05f1b3a` | `258b374` | test(release): make the CR fixture assert the pinned constant, not just any string | +18 −7 |
| `fd4c57c` | `05f1b3a` | test(release): bound the extractor to the named gate step | +10 −0 |
| `359072b` | `fd4c57c` | test(release): read the CR fixture's own call site back by shape | +46 −0 |

### Harness anchors, re-derived at this head

Every `Tools/test-release-gate.sh:NNN` citation in this section was produced by
`grep -n` or a line-addressed read on the committed file, not carried over.

| anchor | content |
| --- | --- |
| `:17` | `# Properties proven (17 runs):` — the single source `:397` reads |
| `:84` | `set -euo pipefail` |
| `:92` | `STEPNAME="Verify every checksum before publishing"` |
| `:114-120` | the bounded awk extractor; `:116` is the step-header bound |
| `:125-127` | extraction shape pins (`set -euo`, `--strict`, `is_uploaded_manifest`) |
| `:137` | `CR_GUARD_MESSAGE='contains CR bytes; refusing'` |
| `:138-141` | non-whitespace ≥12-byte message floor (SF-2) |
| `:142` | message-in-body pin, also the guard-deletion tripwire |
| `:152-153` | exit-after-refusal pin (H1(i)) |
| `:162-165` | bidirectional whole-sentence pin (H7) |
| `:192-205` | CR fixture call-site shape check (H3) |
| `:285-295` | `run_guard_case()`; `:290-293` is the message-equality branch |
| `:306`, `:349`, `:360` | first `run_case`, the `uppercase-digest` case, the last plain case |
| `:383` | `run_guard_case crlf-manifest-wrong-digest "$c" "$CR_GUARD_MESSAGE" 'sha256sum:' 'FAILED' ': OK'` |
| `:397-402` | documented-runs equality check (H5) |
| `:403` | the `PASS (%s runs, 0 bad)` printf |

That head row is the first gate commit, not the round tip. Every commit after
`359072b` in this round is doc-only and carries the identical
`Tools/test-release-gate.sh`, `.github/workflows/ci.yml` and
`.github/workflows/release.yml` blobs, so each property in the table above holds at
whatever the delivered tip is; `git rev-parse <commit>:<path>` is the command that
proves it, and it is the reason the tables below name their measured heads instead of
"the final head".

Gate-side anchors used below: `.github/workflows/release.yml:195` (step name),
`:196` (`run: |`), `:341-344` (the CR guard block), `:342` (the refusal),
`:343` (`exit 1`), `:345` (`sha256sum -c --strict`), `:185`
(`contents: write`).

### AC2 mutation table, executed on the final head

Driver `/private/tmp/rs-231-scripts/r5-24-ac2-driver.py`; logs
`/private/tmp/rs-231-logs/r5-28-ac2-final.log` (14 rows: pristine plus a–m),
`/private/tmp/rs-231-logs/r5-29-ac2-final.log` and
`/private/tmp/rs-231-logs/r5-35-ac2-tip.log` (the identical battery re-run after the
gate commits, and again at head `f002da5`, whose header records that head, its tree and
the three workflow/harness blobs), so no row depends on which head runs it; the driver
verified 12 mutation anchors against the executed head before running, and records for
every row the rc, the verdict line,
the `ok`/`BAD` counts, the detecting layer and the exact refusal text; the earlier
`/private/tmp/rs-231-logs/r5-24-ac2-probe.log` is an aborted partial run
superseded by those files, and `/private/tmp/rs-231-logs/r5-24-ac2-probe2.log` is
the same battery at the same harness bytes. `detected by` distinguishes the
preflight **extraction pins** from the **fixture/verdict assertion** layer.

| row | mutation | rc | verdict line | detected by |
| --- | --- | --- | --- | --- |
| — | pristine | 0 | `PASS (17 runs, 0 bad)`, 17 `ok` | n/a |
| a | gate `exit 1` → `:` (warn-only guard) | 1 | none printed | extraction pin `:152-153` |
| b | whole guard block deleted | 1 | none printed | extraction pin `:142` |
| c | `CR_GUARD_MESSAGE=' '` | 1 | none printed | message floor `:138-141` |
| d | `CR_GUARD_MESSAGE='e'` | 1 | none printed | message floor `:138-141` |
| e | `run_guard_case` message branch deleted | 0 | `PASS (17 runs, 0 bad)` | nothing (KL-1) |
| f | expected-message argument dropped at the call site | 1 | none printed | call-site check `:192-205` |
| g | `--strict` extraction pin deleted | 0 | `PASS (17 runs, 0 bad)` | nothing (KL-3) |
| h | exit-after-refusal pin deleted alone | 0 | `PASS (17 runs, 0 bad)` | nothing |
| i | call-site check deleted alone | 0 | `PASS (17 runs, 0 bad)` | nothing |
| j | 4 edits: guard warn-only + pins `:152-153` gone + fixture args trimmed + `:192-205` gone | 0 | `PASS (17 runs, 0 bad)` | nothing (KL-2) |
| k | a + h only | 1 | `FAIL (17 runs, 1 bad)` | fixture assertion (`sha256sum:` diagnostic present) |
| l | a + h + forbidden-diagnostic args dropped | 1 | none printed | call-site check `:192-205` |
| m | l + `:192-205` deleted | 0 | `PASS (17 runs, 0 bad)` | nothing (KL-2) |

Rows k and l are the reason the round-5 shield is stronger than round 4's: the
output-shape assertion (H1(ii)) catches a warn-only guard **independently** of
the exit pin, and the call-site check catches a fixture degraded to
message-only. Three coordinated edits are therefore always caught; the guard can
only be killed together with the fixture and the two pin families at once.

### Known-limit register (dated 2026-11-29)

Each entry states severity and one copy-pasteable command that demonstrates it.
The commands operate on a throwaway `git archive` of this head, so they can be
run without touching a working tree. All outcomes are local; on the runner the
fixtures run under GNU `sha256sum`, which is **NOT VERIFIED** here.

**KL-1 — H2 residual. Severity Low.** The mandatory-message branch inside
`run_guard_case` (`:290-293`) is defence in depth: deleting it alone leaves the
matrix green, because the call-site check (`:192-205`) already requires the CR
case to pass `"$CR_GUARD_MESSAGE"`, so the fixture keeps asserting the real
sentence. Closing this further would need a second assertion of the function
body's text, which is the self-match class in KL-6a.

```
d=$(mktemp -d) && git -C /private/tmp/rs-231-remed archive HEAD .github/workflows/release.yml Tools/test-release-gate.sh | tar -x -C "$d" && cd "$d" && awk 'NR<290 || NR>293' Tools/test-release-gate.sh > t && mv t Tools/test-release-gate.sh && /bin/bash Tools/test-release-gate.sh; printf 'rc=%s\n' "$?"
```

Measured: 17 `ok` lines, `release gate fixtures: PASS (17 runs, 0 bad)`, `rc=0`
(`/private/tmp/rs-231-logs/r5-26-documented-commands.log`, `KL-1`).

**KL-2 — H3 floor. Severity Medium.** The minimum edit set that ships a **dead**
CR guard with a green matrix is **four coordinated edits** (rows j and m): make
the shipped guard warn-only, delete the exit-after-refusal pin, trim the CR
fixture's forbidden-diagnostic arguments, and delete the call-site shape check.
Any three of those four is refused by name. This is a floor, not a proof: it is
measured on Darwin `sha256sum (Darwin) 1.0`, where the warn-only guard still
exits nonzero through the verifier's own filename lookup; a GNU `sha256sum` that
tolerates a trailing CR would make the CR fixture's nonzero expectation fail at
row j/m instead, which is **NOT VERIFIED (needs real CI)**.

```
d=$(mktemp -d) && git -C /private/tmp/rs-231-remed archive HEAD .github/workflows/release.yml Tools/test-release-gate.sh | tar -x -C "$d" && cd "$d" && awk 'NR==343{print "              :"; next} {print}' .github/workflows/release.yml > t && mv t .github/workflows/release.yml && awk 'NR==383{print "run_guard_case crlf-manifest-wrong-digest \"$c\" \"$CR_GUARD_MESSAGE\""; next} NR<192 || NR>205 {print}' Tools/test-release-gate.sh > t && mv t Tools/test-release-gate.sh && awk 'NR<152 || NR>153' Tools/test-release-gate.sh > t && mv t Tools/test-release-gate.sh && /bin/bash Tools/test-release-gate.sh; printf 'rc=%s\n' "$?"
```

Measured: the guard block reads `:` where `:343` said `exit 1`, 17 `ok` lines,
`PASS (17 runs, 0 bad)`, `rc=0` (same log, `KL-2`).

**KL-3 — H4 residual: discovery pins are cosmetic. Severity Low.** A pin whose
only job is to prove the extraction found the gate cannot itself be pinned
without infinite regress, so deleting any **one** of them stays green: the
`--strict` discovery pin at `:126` (row g) and the exit-after-refusal pin at
`:152-153` (row h). What is *not* cosmetic is the semantic layer underneath —
the `--strict` behaviour is exercised by the fixtures, and dropping `--strict`
from the gate turns two fixtures BAD (`FAIL (17 runs, 2 bad)`, measured as row
`g2-strictedit` in `/private/tmp/rs-231-logs/r5-20-structural-awk-probe.log`).

```
d=$(mktemp -d) && git -C /private/tmp/rs-231-remed archive HEAD .github/workflows/release.yml Tools/test-release-gate.sh | tar -x -C "$d" && cd "$d" && awk 'NR==126{next} {print}' Tools/test-release-gate.sh > t && mv t Tools/test-release-gate.sh && /bin/bash Tools/test-release-gate.sh; printf 'rc=%s\n' "$?"
```

Measured: `PASS (17 runs, 0 bad)`, `rc=0` (same log, `KL-3`). Two further H4
claims were checked rather than assumed: no pin in the harness greps
`.github/workflows/release.yml` directly (only the awk extractor reads `$YML`,
so the pins all see the extracted body), and no executable line contains
`|| true` (the single occurrence is prose in a comment at `:191`).

**KL-4 — H5 residual. Severity Low, bounded by `ci.yml:126`.** The run count is
now self-checked (`:397-402` refuses a matrix whose executed size differs from
the documented `:17`, including a deleted header line — rows h5a–h5e in
`/private/tmp/rs-231-logs/r5-09-h5.log`, and the pre-fix behaviour in
`/private/tmp/rs-231-logs/r5-09b-h5-falsify-prehead.log`, which printed
`PASS (16 runs, 0 bad)` with `rc 0`). What remains is that the harness cannot
pin the *CI literal*: two edits (delete a `run_case` call, lower the documented
count) still pass locally. The refusal lives one layer up, at
`.github/workflows/ci.yml:126`, which is byte-locked for this round, so the
shortened matrix fails the `grep -qxF` on the runner. Locally:

```
d=$(mktemp -d) && git -C /private/tmp/rs-231-remed archive HEAD .github/workflows/release.yml Tools/test-release-gate.sh | tar -x -C "$d" && cd "$d" && awk 'NR==349{next} {print}' Tools/test-release-gate.sh > t && mv t Tools/test-release-gate.sh && awk 'NR==17{sub(/\(17 runs\)/,"(16 runs)")} {print}' Tools/test-release-gate.sh > t && mv t Tools/test-release-gate.sh && /bin/bash Tools/test-release-gate.sh; printf 'rc=%s\n' "$?"
```

Measured: 16 `ok` lines, `release gate fixtures: PASS (16 runs, 0 bad)`, `rc=0`
(same log, `KL-4`) — and that string is not what `ci.yml:126` accepts.

**KL-5 — H6 disposition: bounded, with an accepted false-red cost. Severity Info.**
The round-4 hole was that the extractor could walk past a drifted block header
and certify a *later* step's literal block: `/private/tmp/rs-231-logs/r5-14b-h6-cross-step-drift.log`
measured that as **green** (`PASS (17 runs, 0 bad)`, `rc 0`, 17 `ok` lines) on a
valid YAML file. The reviewer's proposed mechanism (a stray comment line above
`run: |`) was tested separately and does **not** reproduce: comment lines between
the step header and the block header leave the extraction correct
(`/private/tmp/rs-231-logs/r5-13-h6-extraction-matrix.log`, and the `cmt*`/`blank-in-body`
variants in `/private/tmp/rs-231-logs/r5-15-h6-after.log`). The fix is the bound
at `:116`, which turns the drift case into an empty extraction refused by name.
The cost is deliberate and stated: a block header that is not exactly `run: |`
is a step whose executed bytes differ from what this harness tested, so the
harness refuses it even though the file is valid YAML — a false-red on a legal
change, which is the safer direction. The same strictness applies to the step
header (`$0 == step`), so a trailing comment on the `- name:` line is refused too
(row `v6-name-comment` in `/private/tmp/rs-231-logs/r5-15-h6-after.log`), and
`v5-strip-chomping` there is the `run: |-` case measured red.

```
d=$(mktemp -d) && git -C /private/tmp/rs-231-remed archive HEAD .github/workflows/release.yml Tools/test-release-gate.sh | tar -x -C "$d" && cd "$d" && awk 'NR==196{print "        run: |-"; next} {print}' .github/workflows/release.yml > t && mv t .github/workflows/release.yml && /usr/bin/ruby -ryaml -e 'YAML.load_file(".github/workflows/release.yml"); puts "yaml-valid"' && /bin/bash Tools/test-release-gate.sh; printf 'rc=%s\n' "$?"
```

Measured: `yaml-valid`, then `gate body extraction failed (set -euo)`, `rc=1`
(same log, `KL-5`).

**KL-6 — two harness-authoring limits, found while closing H3. Severity Info,
but they are the reason round 5's first two attempts were wrong.**

- **KL-6a — a self-matching pin proves nothing.** The first version of the
  call-site check used `grep -qF '<the call site, verbatim>' "$SELF"`. The
  pattern occurred *inside the pin line itself*, so the pin could never fail:
  rows `k5p` and `s-callsite-only` in
  `/private/tmp/rs-231-logs/r5-18-h3-after.log` printed
  `PASS (17 runs, 0 bad)` with `rc 0` and 17 `ok` lines against a degraded
  fixture. The check is now shape-based (column-0 `run_guard_case`/`run_case`
  prefix, then `case` content tests) rather than text-grepped. Minimal repro of
  the class:

```
d=$(mktemp -d); f="$d/probe.sh"; printf "%s\n" "#!/bin/bash" "grep -qF 'PINTEXT alpha' \"\$0\" || { echo refused; exit 1; }" "echo pin-passed" > "$f"; grep -n PINTEXT "$f"; /bin/bash "$f"; printf 'rc=%s\n' "$?"
```

  Measured: the pin's own line is the only occurrence, and the script prints
  `pin-passed` with `rc=0` — the assertion is unfalsifiable by construction.

- **KL-6b — `set -euo pipefail` plus a zero-match `grep` in `$( )` aborts
  silently.** The first structural rewrite probed with `grep -E` in a command
  substitution. A zero-match grep returned 1, the assignment failed, and the
  whole harness died **before** its own named message could print: `rc 1`, zero
  stdout, zero stderr, 0 `ok` lines (traced in
  `/private/tmp/rs-231-mut/s3-x.err`, row `s3-callsite-renamed` of
  `/private/tmp/rs-231-logs/r5-19-structural-callsite.log`). A red with no name
  is indistinguishable from an unrelated crash, so the probe now uses `awk`,
  which exits 0 whether or not it matched, and every failure has an explicit
  branch with a message. Repro:

```
set -euo pipefail; d=$(mktemp -d); : > "$d/f"; v="$(grep -c nope "$d/f")"; echo unreachable
```

  Measured: `rc=1` with **no output at all** — `unreachable` never prints.

### Command provenance for the register (same date)

The register's commands were executed four times, and all four logs are kept:

- `/private/tmp/rs-231-logs/r5-26-documented-commands.log` — first pass, at
  `359072b`, with KL-1, KL-2, KL-3, KL-4, KL-5 as predicted.
- `/private/tmp/rs-231-logs/r5-30-documented-commands-final.log` (head `42aa54d`) and
  `/private/tmp/rs-231-logs/r5-33-documented-commands-tip.log` (head `5611b77`) — the
  same five commands re-run against `git archive HEAD` after the register was committed,
  and again at the then-round tip.
- `/private/tmp/rs-231-logs/r5-36-documented-commands-delivered.log` (head `f002da5`, the
  head at which the AC2 battery above was re-run) — the same five commands against the
  delivered tree, with KL-1, KL-2, KL-3 `GREEN-AS-PREDICTED`, KL-4
  `LOCAL-GREEN-AS-PREDICTED` and KL-5 again printing `yaml-valid`,
  `gate body extraction failed (set -euo)`, `rc=1` under the runner mislabel below.

These re-runs are head-independent by construction:
`Tools/test-release-gate.sh` is blob `b9900dbb451eab19e506039210965a9a64a28a7a`,
`.github/workflows/ci.yml` is `ab5080d1aa3ccd47b1087faf63e00cb3ba485176` and
`.github/workflows/release.yml` is `3a74d70973469896f1f8e34ac6a7be7aa73a8f74` at
`359072b`, at `42aa54d` and at every later tip, so later doc-only commits cannot
change any measured outcome. `git rev-parse <c>:Tools/test-release-gate.sh` is
the command that proves it.

Two honesty notes about those runners. KL-5's row is labelled `MISMATCH` in every
driver pass for a reason that is *not* a doc error: the runner read `$?` after a
`printf`, so it recorded the printf's status (0) instead of the harness's. The
captured output is the evidence, and it is exactly what the entry claims —
`yaml-valid`, then `gate body extraction failed (set -euo)`, then the printed
`rc=1`. KL-6a and KL-6b show `rc=2` in the same runner (again in `r5-36`) because their
commands were single-quoted there, so `$( )` reached `bash -c` escaped and became
a syntax error; the published forms were then executed verbatim and are logged in
`/private/tmp/rs-231-logs/r5-31-kl6-repro.log`, which also records the control
that shows what the abort hides: the same KL-6b probe without `set -e` continues
and prints `would-have-continued v=0`. A driver-level mislabel is a runner defect
and is corrected by re-execution, not by loosening an expectation.

### What this addendum does not claim

It does not make the shield unfalsifiable: KL-2 is a measured four-edit floor,
and KL-1/KL-3/KL-4 are single- or two-edit greens. It does not certify anything
about GNU `sha256sum`, the real runner, or artifact authenticity — the gate
proves self-consistency of one run's `artifacts/` directory only, as the trust
limit at `.github/workflows/release.yml:273-292` already states. And it changes
no release verdict: this branch has no CI run, no tag, no publish, and the
app's signing state remains unavailable.

## Release-gate self-protection (SEC-HYGIENE round 6) — dated addendum, 2026-11-29

Round 5 hardened `Tools/test-release-gate.sh` by adding assertions **inside the text
it extracts**. Round 6 addresses why that could not finish the job: the harness was
certifying whatever awk found between a step-name match and a block header, which is
not necessarily the step the runner executes. That is a *window-selection* defect, so
every pin added inside the window inherited it. The work here is the sourcing
mechanism plus the documentation of what a sourcing mechanism can never reach; no
product source, no workflow file and no fixture run changed.

All measurements are on `/bin/bash` 3.2.57(1)-release (arm64-apple-darwin26) with
one-true awk, BSD `sed`/`grep`. The harness still runs on the runner at
`.github/workflows/ci.yml:121`; the CI result for this branch is **NOT RUN**, GNU
`sha256sum` semantics are **NOT VERIFIED (no Linux runner here)**, and release
readiness remains **BLOCKED** (ad-hoc signing only, no tag, no publish).

### Fact table at the delivered head

| Property | Value | Command |
| --- | --- | --- |
| gate head (every measurement below) / tree | `0e5291801b0d43a6811be8e5202f5f990f61b249` / `ab470eb92dd427dfb0371ebc1e91a031800481c4` | `git rev-parse HEAD` / `git rev-parse 'HEAD^{tree}'` |
| commits after the gate head | `0e52918` is the last commit that touches the harness; everything after it on this branch is doc-only (`9c61513`, `a849ac2`, `f5d198c`, …). Every measured path (`Tools/test-release-gate.sh`, both workflows, `Tests/run.sh`, `Tests/UpdateNetworkTests.swift`, `Sources/RetouchStudio/Core/UpdateVerification.swift`) is byte-identical at each of them, so no number below depends on which tip is checked out; `git log --format='%h %s' 0e52918..HEAD` lists the docs commits | `git rev-parse <commit>:Tools/test-release-gate.sh`, `git rev-parse <commit>:.github/workflows/ci.yml` |
| base / branch / worktree | `9d5d423798569ecdaf601b997f36835a3ec30e1b` / `sec-hygiene-remed-r6` / `/private/tmp/rs-235-remed` | `git merge-base HEAD 9d5d423` |
| gate commits after the base | `98d0ea7` (+210 −13), `d5e1bef` (+11 −7), `0e52918` (+30 −3) — `Tools/test-release-gate.sh` only | `git log --reverse --format='%h %s' 9d5d423..HEAD`, `git diff-tree --no-commit-id --numstat -r <h>` |
| diffstat vs base | gate side: `242 insertions(+), 14 deletions(-)` in one file (`git diff --numstat 9d5d423..HEAD -- Tools/test-release-gate.sh`). Whole branch: `3 files changed`. Against the base both documents show **0** deletions (`git diff --numstat 9d5d423..HEAD -- Docs`, and `git diff 9d5d423..HEAD -- Docs \| grep -c '^-[^-]'` → `0`), so no pre-round-6 evidence line was removed; the insertion column simply grows with each docs commit. Two of the docs commits do rewrite lines round 6 itself had just added — the self-corrections below, not deleted history | `git diff --stat 9d5d423..HEAD`, `git diff --numstat 9d5d423..HEAD -- Docs`, `git diff-tree --no-commit-id --numstat -r <docs-commit>` |
| harness blob / size | `b4f79758575ff66b6b4a07aa2c75cc3cd02ea9e7`, 631 lines, sha256 `a8952e4a51e36cafc5c76ae7894a04351cc6c9e7201c3e94ad74c1479383df56` | `git rev-parse HEAD:Tools/test-release-gate.sh`, `wc -l`, `shasum -a 256` |
| frozen: `.github/workflows/ci.yml` | blob `ab5080d1aa3ccd47b1087faf63e00cb3ba485176` (25907 B, 615 lines) | `git rev-parse HEAD:.github/workflows/ci.yml` |
| frozen: `.github/workflows/release.yml` | blob `3a74d70973469896f1f8e34ac6a7be7aa73a8f74` (18359 B) | same |
| frozen: `Tests/run.sh` / `Tests/UpdateNetworkTests.swift` / `Sources/RetouchStudio/Core/UpdateVerification.swift` | `09cd89cc4faaf63c63deb28b959aa4353da5bd2c` / `65e9c3bc173893021b109acf03682fe8eb1cc0a8` / `b624530c23da82d9e36f7df76b6528a6b9b877d9` | same |
| fixture count unchanged | 17, and the printed verdict matches `ci.yml:126` under `grep -qxF` | `grep -qxF "$(awk -F"'" 'NR==126 {print $2}' .github/workflows/ci.yml)" <pristine stdout>` → MATCHES |
| pristine run | rc 0, 17 `ok`, 0 `BAD`, 20 stdout lines, **0 stderr bytes** | `/bin/bash Tools/test-release-gate.sh` on a fresh `git archive HEAD` |
| production gate code unchanged | the harness prints `release gate body digest: sha256:8cb906b470f300f95a8e9d0583a38602c142e9259a56a507285663c3f1163da3`, `code_lines=69 raw_lines=175` — the round-5 digest, unchanged | stdout of the pristine run (informational line, see KL-9) |
| syntax | `bash -n` rc 0 | `/bin/bash -n Tools/test-release-gate.sh` |
| YAML | both delivered workflows parse; 78 of the 80 battery trees parse under PyYAML 6.0.2 (Python 3.9.6) and ruby 2.6.10's YAML (`Psych::VERSION` printed empty in that runner) — see "Battery invalidity disclosure" | `ruby -ryaml`, `/usr/bin/python3 -c 'import yaml'` |

The three gate commits are the only commits touching code; the docs commit that opens
this section carries byte-identical `Tools/test-release-gate.sh`, `ci.yml` and
`release.yml` blobs, so every value above holds at the delivered tip. `git rev-parse
<commit>:<path>` is the command that proves it.

### Harness anchors, re-derived at this head

| anchor | what it does |
| --- | --- |
| `:17` | `# Properties proven (17 runs):` — still the single advertised-count source; `:626` reads it back |
| `:85`, `:93`, `:102` | `set -euo pipefail`, `STEPNAME`, `WORK=$(mktemp -d)` |
| `:118-120` | `GATE_HDR` / `PUB_HDR` / `JOB_HDR` — the three literals the structure pins compare |
| `:121-126` | header **uniqueness**: `gate_hdr_n`, `pub_hdr_n`, each with a named refusal |
| `:127-135` | line positions and `job_end`; the **ordering** refusal (gate before Publish, both inside the release job) |
| `:143-152` | step-key deny-list for the gate (`if:`, `continue-on-error:`, `env:`, `shell:`) |
| `:156-163` | step-key deny-list for Publish (`if:`, `continue-on-error:` only — Publish legitimately carries `env: GH_TOKEN`) |
| `:172-179` | **key-signature allow-list**: the gate step's 8-space keys must read exactly `[run:]` |
| `:180-…` | `pub_run_n` — Publish may declare at most one `run:` key |
| `:195-208` | `JOB_IF_PIN` (six appended clauses) and the folded-`if: >-` read-back refusal; no expression evaluator |
| `:228-236` | the extractor: `seen`/`!inbody`/`inbody` rules, each boundary tested (4.2) |
| `:249-259` | span probe: line count, blank count, and the "not indented 10 spaces" refusal |
| `:270-272` | first **executable** line must be `set -euo pipefail` (comments allowed above it) |
| `:277-279` | extraction shape pins (`set -euo`, `sha256sum -c --strict`, `is_uploaded_manifest`) |
| `:289-294` | `CR_GUARD_MESSAGE`, the ≥12-non-whitespace-byte floor, the message-in-body pin |
| `:312-333` | CR-guard **block** pin: locate `if [[ … \r … ]]`, walk to its `fi`, require ≥3 lines |
| `:335-340` | the refusal inside that block must be followed immediately by `exit 1` (4.7) |
| `:353-356` | bidirectional whole-sentence pin, read with `grep -m1 -F` then `sed` |
| `:389-390` | call-site probes (`cr_hits`, `cr_call`) — awk, never a zero-match grep in `$( )` |
| `:410` | the filed one-line ci.yml follow-up form (KL-9), as a comment |
| `:418` | `printf 'release gate body digest: sha256:%s\n'` — printed, **not asserted** |
| `:598` | the CR fixture call site, unchanged from round 5 |
| `:606-625` | the dated correction of round 5's false fail-closed comment (4.6) |
| `:626-631` | fail-closed count read-back, then the `PASS (%s runs, 0 bad)` printf |

### What changed, and how each change was proved (4.1 – 4.9)

Each row states the implementation and the *executed* evidence separately. Row names
are the driver's; the full table is below.

| scope | implemented at | proved by |
| --- | --- | --- |
| 4.1 unique gate header | `:121-126` | `n-hdr-only`, `s-dup-live`, `s-decoy-kill`, `s-decoy-del`, `d-skip-*`, `d-job-*`, `s-rename`, `s-indent` → all refused naming "the gate step header occurs N times" |
| 4.2 no-concatenation extraction, count read back against a shape | `:228-236`, `:249-259` | `r6-08-window-proof.log`: a duplicated gate step made the round-5 window 350 lines where the executed step is 175; at this head the same tree is refused by 4.1 before extraction, and the window stays 175 |
| 4.3 refuse step-level `if:` / `continue-on-error:` / relevant `env:` / `shell:` | `:143-152` (deny-list) **and** `:172-179` (allow-list) | `s-if-false`, `s-continueerr`, `n-env-inject`, `n-shell-decl` refused by name; `n-timeout` refused only by the allow-list — the reason both layers exist |
| 4.4 order assertion inside the release job | `:127-135` | `s-move-after` → "the gate step (:212) is not ordered before Publish (:195) inside the release job (:165..388)"; `n-move-before` stays green (a `Checkout` step ahead of the gate is legal) |
| 4.5 job-level condition pinned by sourced read-back, not evaluated | `:195-208` | `n-job-if-false`, `n-job-kill`, `n-job-clause` refused; the whole-block fold is compared textually, no GitHub expression semantics invented |
| 4.6 fail-closed count read-back | `:626-631`, false comment corrected at `:606-625` | `n-digit-free`, `n-count-small`, `c-real-18`, `c-header-gone`, `n-doc-dup` → `FAIL (17 runs executed, header does not document that count)`; `n-run-noop` and `n-runalias` → the same refusal reading `0 runs executed`; `rkl4` is caught one layer earlier, by the call-site pin |
| 4.7 block-scoped CR-guard pin | `:312-340` | `n-s1-decoy` (live guard deleted + never-called decoy function carrying the sentence and an `exit 1`) → "CR guard block is not uniquely identifiable and closed: no-guard"; `k-a-i`, `k-a-trim`, `pma`, `x-exit0` → "CR guard does not exit" |
| 4.8 dead citation repointed | the round-5 `/private/tmp/rs-231-mut/s3-x.err` citation keeps its historical note and gains a dated round-6 pointer; new prose cites only logs under `/private/tmp/rs-235-logs/` that this round produced | reading `:266`, `:606-625`, `:374-377` |
| 4.9 proportionality | +242 −14 across 631 lines (round 5 grew +173); `grep -m1 -F` instead of `grep | head -1`; every new probe is awk | `bash -n` rc 0, pristine stderr 0 bytes |

*(Dated correction 2026-11-29, round 7. Rows 4.3, 4.5 and 4.8 above overstate what they bought, and the
measurements are in the round-7 addendum at the end of this file. 4.3 refuses step-level `if:` **for one
spelling**: both of its layers matched canonical literal text, so `        "if": false`,
`        'if': false`, `        if : false`, an explicit `? if` / `: false` pair and `<<: { if: false }`
each left the harness printing `release gate fixtures: PASS (17 runs, 0 bad)` over 0 stderr bytes with the
`ci.yml:126` literal matching — reproduced independently at the round-6 tip tree in
`/private/tmp/rs-244-bat/logs/pm11-r6tip.tsv` (12 rows, 12 green, 0 apply failures) and by the PM in
`/bin/bash /private/tmp/rs-242-pm/r7-run.sh`. 4.5 reads only the **first** `    if: >-`; YAML binds the
**last** duplicate key, so a second job-level `if:` of any spelling bypassed it (`j-dup-if-always`,
`j-dup-if-quoted` green there). 4.8's "new prose cites only logs under `/private/tmp/rs-235-logs/`" is
false as counted: the round-6 doc diff adds 34 `/private/tmp/…` citations in 22 unique paths across 6
roots (21 `rs-235-logs`, 5 `rs-235-scripts`, 3 `rs-235-bin`, 2 `rs-234-pm`, 2 `rs-235-remed`, 1
`rs-231-mut`), and the delivered file holds 75 occurrences in 55 paths across 12 roots, 44 of them outside
`rs-235-`. The rows are quoted verbatim and left in place because this document is an append-only ledger;
this marker is the correction, not an edit of the evidence.)*

Column-0 strictness (`:374-377`) was **kept**, deliberately: only a real fixture
invocation begins at column 0, so a decoy call indented inside a function body cannot
satisfy the call-site count. The cost is the round-5 KL-5 false-red class: a legal
reformat that indents a call site would be refused. Refusing a legal change is the
safer direction for a shield, and the refusal names itself.

### BEFORE → AFTER: the routes that were green at the base head

`9d5d423` (`/private/tmp/rs-235-logs/r6-02-before-battery.log`, 42 rows) versus the
delivered head (`r6-09-final-battery.log`). Every "was green" row printed
`release gate fixtures: PASS (17 runs, 0 bad)` with `rc 0`, **0 stderr bytes** and the
`ci.yml:126` literal matching — i.e. each would have passed on the runner.

| row | decoupling at the base head | at this head |
| --- | --- | --- |
| `s-if-false` | `        if: false` under the gate step: the step never runs, the harness certifies its dead text | refused: "the gate step carries 'if:'" |
| `s-continueerr` | `continue-on-error: true`: a failing gate no longer fails the job | refused: "the gate step carries 'continue-on-error:'" |
| `s-move-after` | gate moved after Publish: verification happens after the release exists | refused by the ordering pin, with all three line numbers in the message |
| `d-skip-del`, `d-skip-kill` | a skipped copy of the gate step ahead of the live one, guard deleted/killed | refused: header occurs 2 times |
| `d-job-del`, `d-job-kill` | the same decoy as a separate `gate-copy` job | refused: header occurs 2 times |
| `k-repoint3` | 3 coordinated edits ship a dead CR guard with a green matrix | refused: "CR guard block is not uniquely identifiable and closed: no-guard" |
| PM MUTANT A (`release.yml:195` + `        if: false`) | green at the base head, reproduced by the PM in `/private/tmp/rs-234-pm/pm-r6-probe.log` | refused by the same route as `s-if-false` |
| PM MUTANT B2 (digit-free `:17`) | green, with only `[: # Properties proven (all runs):: integer expression expected` on stderr | refused: `FAIL (17 runs executed, header does not document that count)` |

### The window-selection proof, measured

`/private/tmp/rs-235-scripts/r6-08-window-proof.sh` →
`/private/tmp/rs-235-logs/r6-08-window-proof.log`. Round-5 program vs the shipped
program, and a YAML parser's view of the executed step:

| row | r5 lines | r6 lines | parser view |
| --- | --- | --- | --- |
| `ctrl-none` | 175 | 175 | 9067 B, 175 lines |
| `s-dup-live` | 350 | 175 | refused before extraction |
| `s-decoy-kill` | 350 | 175 | refused before extraction |
| `d-skip-kill` | 351 | 176 | refused before extraction |
| `d-skip-del` | 347 | 176 | refused before extraction |
| `d-job-del`, `d-job-kill` | 176 | 176 | 8943 B, 171 lines (decoy is in another job) |
| `s-rename` | 0 | 0 | no matching step |
| `n-dup-run-key` | 177 | 177 | **78 B, 2 lines** — awk and parser disagree |
| `n-timeout` | 175 | 175 | refused by the key signature |
| `rkl5` | 12 | 0 | `run: |-` (round-5 KL-5 route) |

`n-dup-run-key` is the round-6 discovery, found by this battery rather than by the
brief: appending a second `run: |` key to the gate step is **valid YAML**, a parser
keeps the last value, and at head `d5e1bef` the harness printed the green literal with
0 stderr bytes while PyYAML reported the executed program as the 78-byte dead block.
The fix is `!inbody` in both scan rules (`:228-236`, so the window cannot reopen) plus
the `[run:]` allow-list (`:172-179`). My round-6 prediction was that the existing
loose-indent pin would catch it; it did not, and that wrong prediction is recorded here
rather than removed — the span probe counts the inserted 8-space header as a consumed
line, so only the allow-list and the reopened-window rule's line count disagreed with
the parser.

### Battery: 80 rows at the delivered head

Driver `/private/tmp/rs-235-bin/mutate6.py` (sha256 recorded in the log header), runner
`/private/tmp/rs-235-scripts/run-battery2.sh`. Each row gets a fresh `git archive HEAD`
tree, the applier verifies its anchor and reads the mutated region back (a failed
anchor is reported `APPLY-FAIL`, never silently skipped), and the attribution column
names the layer from the text the harness actually printed. The full 80-row table —
`ROW / rc / ok / BAD / verdict_or_refusal / ci_lit / caught_by` — is in
`/private/tmp/rs-235-logs/r6-09-final-battery.log` under `== AFTER battery -- 80 rows at
head 0e52918`; the rows that matter for the claims above are tabulated here.

### Rows that stay green, and why each one is acceptable

17 of the 80 rows print `PASS (17 runs, 0 bad)`. Each is either a control the brief
requires to stay green, or a residual this register names:

| green row | reason it is green |
| --- | --- |
| `ctrl-none` | pristine control — the harness must certify the shipped tree |
| `s-comment`, `n-body-comment`, `n-hdr-comment` | benign comment insertions (workflow body, harness above `:17`); §7 requires these green, and `n-body-comment` is the false RED that `d5e1bef` removes |
| `n-move-before` | a legal `Checkout` step ahead of the gate; ordering only requires gate-before-Publish |
| `re-kl1`, `rg-kl3` | round-5 KL-1 and KL-3 unchanged: deleting one discovery/defence-in-depth pin alone stays green because the fixture layer still asserts the behaviour (proved by `rstrict` and `k-kl3-rstrict`, 2 `BAD`) |
| `rh`, `rh-all`, `ri` | a single pin family deleted while the **shipped guard is alive**; no code changed what the runner executes, and the remaining pins plus the fixtures still pass — KL-11 |
| `rj-kl2`, `rm`, `f-4`, `f-4b` | the 4-edit dead-guard routes — this **is** the KL-2 floor |
| `c-decoy-before`, `c-decoy-after` | a decoy `# Properties proven (99 runs):` header cannot match the read-back pattern, which searches for the exact advertised string with the executed count in it. This is a deliberate status change: `c-decoy-before` was **red** at the base head (round 5 read the first `^# Properties proven (` line, so an earlier decoy won) and is green here; `c-decoy-after` was green at both. The dangerous case stays red — `n-doc-dup`, a duplicate advertising the *same* count, is refused as `FAIL (17 runs executed, header does not document that count)` because the pattern now matches twice instead of once |
| `rp-if3` | the 3-edit body-repoint route — KL-7 |

`n-count-zero` is green at rc 0 but prints `PASS (0 runs, 0 bad)` with `ci_lit NO`: it
does not mint the 17-run literal, so only the frozen `ci.yml:126` grep refuses it. That
is KL-8, and it is the honest boundary of what a self-counting harness can prove.

### Measured floors at this head

Dead CR guard with a green literal (KL-2), from
`/private/tmp/rs-235-logs/r6-09-final-battery.log`:

| route | edits | result |
| --- | --- | --- |
| `pma` (guard `exit 1` → `:`) | 1 | REFUSED — "CR guard does not exit" |
| `f-3a` (dead guard + block pin gone + fixture trimmed) | 3 | REFUSED — "CR fixture call site dropped the forbidden verifier diagnostics" |
| `f-3b` (dead guard + both CR pins gone) | 3 | REFUSED — `FAIL (17 runs, 1 bad)` |
| `k-repoint3` (block deleted + message repointed + fixture repointed) | 3 | REFUSED — "CR guard block is not uniquely identifiable and closed: no-guard" |
| `rj-kl2`, `f-4`, `f-4b`, `rm` | 4 | **green** with the `ci.yml:126` literal matching |

Certified bytes ≠ executed bytes (KL-7):

| route | edits | result |
| --- | --- | --- |
| `n-dup-run-key` (second `run:` key) | 1 | REFUSED — key signature `[run: run:]` |
| `rp-name` (harness retargets `STEPNAME` to another step) | 1 | REFUSED — "the gate step (:109) is not ordered before Publish (:372) inside the release job (:165..388)" |
| `rp-2` (second `run:` key + the key-signature assertion deleted) | 2 | REFUSED by a different layer — "1 body line(s) of the gate step are not indented 10 spaces" |
| `rp-if2` (`if: false` on the gate + the deny-list assertion deleted) | 2 | REFUSED by the other layer — key signature `[if: run:]` |
| `rp-if3` (`if: false` + both structure assertions deleted) | 3 | **green** with the `ci.yml:126` literal matching |

Both floors are measured over the routes this battery attacks, not proven over the
whole edit space.

### Corrected known-limit register (dated 2026-11-29, round 6)

Append-only: round 5's entries above stay as written. Corrections cite the round-5 line
they correct.

**Correction to KL-2 (round-5 `:1388`, `:1412-1416`, `:1567`) — the floor was three, not
four.** Round 5 wrote "Three coordinated edits are therefore always caught" and "KL-2 is a
measured four-edit floor". The tester's route `k-repoint3` refutes that: deleting the guard
*block*, repointing `CR_GUARD_MESSAGE` onto another real sentence, and repointing the
fixture's expectation is **three** edits, and it printed `release gate fixtures: PASS (17
runs, 0 bad)` with `rc 0`, 0 stderr bytes and the `ci.yml:126` literal matching at
`9d5d423` — row `k-repoint3` of `/private/tmp/rs-235-logs/r6-02-before-battery.log`,
reproduced independently at the base head in `/private/tmp/rs-234-pm/pm-r6-probe.log`.
Round 6's block-scoped pin (`:312-340`) is what raises the floor: at
`0e5291801b0d43a6811be8e5202f5f990f61b249` `k-repoint3` is refused by name and the
measured floor is **four** coordinated edits (`rj-kl2`, `f-4`, `f-4b`, `rm` green; every
3-edit probe refused). The Medium severity and the "floor, not proof" caveat stand, and the
GNU-`sha256sum` **NOT VERIFIED** caveat stands unchanged.

**Reclassification of "Declared bound 1 (body sourcing)".** Round 5's driver filed the
`s-*` rows under that heading, which described the hole as a one-edit residual of the pin
set. Wrong classification: at `9d5d423` **seven workflow-only routes** decoupled the
certified text from the executed step and still printed the green literal — `s-if-false`,
`s-continueerr`, `s-move-after` (one insertion each) and `d-skip-del`, `d-skip-kill`,
`d-job-del`, `d-job-kill` (two) — all with `rc 0`, 17 `ok` lines, 0 stderr bytes and
`ci.yml:126` matching (`/private/tmp/rs-235-logs/r6-02-before-battery.log`, 42 rows, 17 of
them green). `s-dup-live` and `s-decoy-*` were already red at the base head, which is the
point: the routes that failed were the ones the *window* disturbed, not the ones the
*step selection* disturbed. So the harness had **no** binding between name-match and
executed step, and adding pins inside the window could not create one. This round replaces
the binding (structure pins + bounded window + read-back) instead of adding window-internal
pins. The class is therefore no longer "bound 1, open": it is closed for the routes this
battery attacks, and its remainder is the sourcing floor in KL-7 plus the trust anchor in
KL-9.

**KL-7 — body-repoint floor: three coordinated edits. Severity Medium.** `rp-if3` adds
`        if: false` under the gate step and deletes the two structure assertions that would
name it; the runner then skips the step while the harness still prints the 17-run literal
and `ci.yml:126` still matches. Two-edit probes on the same class are refused
(`rp-2`, `rp-if2`), and single-edit probes are refused (`n-dup-run-key`, `rp-name`). This
is the same *kind* of limit as KL-2: it needs write access to this repository, so it is a
provenance problem, not a harness bug. Repro (three edits, throwaway tree):

```
d=$(mktemp -d) && git -C /private/tmp/rs-235-remed archive HEAD | tar -x -C "$d" && cd "$d" && /usr/bin/python3 /private/tmp/rs-235-bin/mutate6.py rp-if3 "$d" && /bin/bash Tools/test-release-gate.sh; printf 'rc=%s\n' "$?"
```

**KL-8 — a fabricated count survives locally with two harness edits. Severity Low, bounded
by `ci.yml:126`.** The read-back proves *header ↔ executed-count agreement*, not that
seventeen fixtures ran: `n-count-zero` no-ops `RUNS=$((RUNS + 1))` and rewrites `:17` to
`(0 runs)`, then prints `release gate fixtures: PASS (0 runs, 0 bad)` with `rc 0`. It is
refused only by the frozen literal one layer up. Repro: rows `n-count-zero` and
`n-runalias` in `/private/tmp/rs-235-logs/r6-09-final-battery.log`.

**KL-9 — the harness prints the tested body digest but nothing asserts it. Severity Low,
with the follow-up filed.** `ci.yml` is byte-locked for this round, so no external file
binds CI to the bytes the harness tested. The harness therefore prints, on stdout,
non-asserted:

```
release gate body digest: sha256:8cb906b470f300f95a8e9d0583a38602c142e9259a56a507285663c3f1163da3
```

measured at this head over the 69 code lines (175 raw lines) of the shipped step. **Filed
follow-up (one line, into the `.github/workflows/ci.yml` conformance step, in a round where
that file may change):**

```
grep -qxF 'release gate body digest: sha256:<hex>' "$RUNNER_TEMP/conformance.log"
```

Adoption requires the digest to be proved stable on a real runner first: Darwin
`sha256sum` and GNU `sha256sum` were **not shown** to agree here, so the `<hex>` above must
be re-measured on `ubuntu-24.04` before it is pinned. Until that line exists, KL-7 is the
cost of write access, and this print is what makes a repoint *detectable in review* rather
than *blocked in CI*.

**KL-10 — the structure pins are a maintenance coupling. Severity Info.** Three pins bind
shape that a legitimate change may want to move: the CR-guard block is located by the
`if [[ … \r … ]]` test shape (`:312-333`), the release job's condition is pinned as six
literal clauses (`:195-200`), and the gate step's key signature must read exactly `[run:]`
(`:172-179`). So adding a step-level key such as `timeout-minutes:`, changing the guard's
test, or editing the job condition must land **in the same PR** as the corresponding harness
update. `n-timeout` proves the consequence: a legal one-line workflow addition is refused
with `[run: timeout-minutes: run:]`. This is deliberate — a shield that silently certified a
step with new keys would be the round-5 defect again — and the refusal names the key, so the
repair is mechanical.

**KL-11 — the pin set is a redundancy family, so single-pin deletions are green by design.
Severity Info.** `rh`, `rh-all`, `ri`, `re-kl1`, `rg-kl3` each delete a pin and stay green;
no individual pin is load-bearing, only the families are. That is why this register reports
floors (`4` and `3`) rather than "every check is necessary", and why the floors are the
number a reviewer should re-measure after any change here.

### Two self-corrections this round measured, kept on the record

1. **A false RED I shipped and removed.** At `98d0ea7` the fidelity pin compared
   `head -1` of the extracted body against `set -euo pipefail`, so a *legal* leading comment
   inside the run block was refused: row `n-body-comment` in
   `/private/tmp/rs-235-logs/r6-05-after-battery.log` shows `rc 1` with
   "the gate step's first executable line is not 'set -euo pipefail'". `d5e1bef` changed the
   pin to the first non-comment, non-blank line (`:270-272`); `s-comment`, `n-body-comment`
   and `n-hdr-comment` are green at this head while `n-dedent-drift`, `rkl5`, `n-anchor-def`
   and `n-anchor-ref` stay red.
2. **A wrong prediction about my own fix.** Before the r6-06 battery I predicted the existing
   loose-indent pin would reject a duplicated `run:` key. It did not: the reopen rule consumed
   the inserted 8-space header, so the span probe saw only 10-space lines and the harness
   printed the green literal with the parser executing a 78-byte block
   (`/private/tmp/rs-235-logs/r6-06-after-battery.log`, `r6-08-window-proof.log`). `0e52918`
   adds `!inbody` and the key-signature allow-list; `rp-2` now shows two independent layers
   refusing that route.

### Battery invalidity disclosure

80 rows ran, 0 `APPLY-FAIL`. 78 of the 80 trees parse under PyYAML 6.0.2 (3.9.6) and ruby
psych (2.6.10); `n-anchor-ref` (`run: *gate_body` with no anchor defined) and `s-indent`
(the step header moved to 7 spaces) are invalid by construction. They are kept because the
class must be refused whichever way the file arrives, and both are refused — by the fidelity
pin and by the header-uniqueness pin respectively. The `release.yml` and `ci.yml` in the
delivered tree parse.

### Command provenance

- `/private/tmp/rs-235-logs/r6-01-baseline-and-open-hole.log` — base-head reproduction of the
  PM's two mutants.
- `/private/tmp/rs-235-logs/r6-02-before-battery.log` — 42 rows at `9d5d423` (the BEFORE
  table), driver sha256 `fd362606c0a51f055553c5ef273ffc6892d76a95030a7d01d3433310a2b5a84f`.
- `/private/tmp/rs-235-logs/r6-03-extraction-window.log`, `r6-04-applier-preflight.log` — the
  350-line window measurement and the applier's anchor verification.
- `/private/tmp/rs-235-logs/r6-05-after-battery.log` (head `98d0ea7`),
  `r6-06-after-battery.log` (head `d5e1bef`) — the two intermediate passes that found the
  false RED and the duplicate-key hole. Neither was rewritten.
- `/private/tmp/rs-235-logs/r6-07-final-battery.log` — 76 rows at `0e52918`. Its section
  header printed a stale literal "72 rows" copied from `r6-05`; the run itself recorded
  `row_count=76`. The log is left untouched and the mislabel is recorded in
  `/private/tmp/rs-235-logs/r6-07-correction.md`.
- `/private/tmp/rs-235-logs/r6-09-final-battery.log` — **the definitive pass**: 80 rows at
  the same head `0e52918`, driver sha256 `af419d5ab9630ce22eb0ab03801c17845aa6523a19c906ca0fc261e4cb2df622`,
  runner sha256 `427ba467c0f33d915bfdc440910929c82530f109973013e7f773258ec5f922c4`. Every one
  of the 76 shared rows is byte-identical to its `r6-07` line; the four `rp-*` rows are new.
- `/private/tmp/rs-235-logs/r6-08-window-proof.log` — awk-view vs parser-view table.
- `/private/tmp/rs-235-logs/r6-10-final-verification.log` — the post-commit re-check at the
  delivered tip: the five frozen blob identities against the base, `ci.yml` still 615 lines
  with one `PASS (17 runs, 0 bad)` literal at `:126` and the `:230` network literal intact,
  `bash -n` rc 0, the pristine `git archive HEAD` run (`rc 0`, 17 `ok`, 0 `BAD`, 0 stderr
  bytes, `grep -qxF` MATCHES), the printed body digest line, and both delivered workflows
  parsing under PyYAML 6.0.2 and ruby's YAML (5 jobs).
- `/private/tmp/rs-235-logs/r6-11-final-tip-verification.log` and
  `/private/tmp/rs-235-logs/r6-12-final-tip-verification.log` — the identity checks re-run at
  two successive tips (script `/private/tmp/rs-235-scripts/r6-11-final-tip.sh`, sha256
  `19b99ebd5693ad1288ea420386c539a743ec5781bcd554b8d445f6b3a93637e9`; the `r6-12` copy at
  `/private/tmp/rs-235-scripts/r6-12-final-tip.sh`, sha256
  `e06532b6ae1669e091e1102e4dfa628ebc6a23134aeb79b35821c40f3d9b580a`, differs from it only in
  the run label on two comment/header lines and in the log path — `diff` of the two shows
  three changed lines). Each records `git rev-parse` for the harness and the five frozen
  paths at its tip *and* at `0e52918`, porcelain status, the diffstat against the base,
  `bash -n` rc 0, and a fresh pristine `git archive HEAD` run with the `grep -qxF` check
  against `ci.yml:126`. `44eab93` is the tip `r6-11` certifies; the last commit on the branch
  is doc-only, which is why `r6-12` reproduces every value. `git log --format='%h %s'
  0e52918..HEAD` lists the doc-only tail.
- Scripts: `/private/tmp/rs-235-scripts/{r6-05,r6-06,r6-07,r6-09}-after-battery.sh`,
  `r6-08-window-proof.sh`; driver `/private/tmp/rs-235-bin/mutate6.py`.

### What this addendum does not claim

It does not close KL-2 or KL-7: both need write access to this repository, which is
exactly why they stay in the register instead of being declared fixed. It does not certify
GNU `sha256sum`, `ubuntu-24.04` step semantics, or any live CI result — **NOT RUN** for this
branch, and the digest in KL-9 must be re-measured on a real runner before it is pinned. It
does not touch the product: `release.yml`, `ci.yml`, `Tests/run.sh`, the Swift tier and every
`Sources/` path are byte-identical to the base head, and the fixture count is still 17. It
claims nothing about live or packaged update acceptance, which remain **NOT VERIFIED**, and
it changes no release verdict: this branch is unpushed, un-PR'd, untagged and unpublished.

## Release-gate self-protection (SEC-HYGIENE round 7) — dated addendum, 2026-11-29

Round 6 claimed the harness "certifies the step the runner actually runs". It did not: every
step-level and job-level refusal matched **canonical literal text**, so a YAML-equivalent
spelling bypassed the refusal while the frozen `ci.yml:126` literal still matched and the verdict
still printed `PASS (17 runs, 0 bad)`. The PM reproduced 11 such rows; all 11 are now refused, and
the refusals are measured at the final head below, not asserted. This addendum records what was
bypassable, what replaced it, the tables that prove it, and the holes that survive.

### Provenance

- Worktree `/private/tmp/rs-244-remed`, branch `sec-hygiene-remed-r7`, base `20695fec93c55ac304fe51178ae4a4efd457c851`
  (the round-6 tip). Round-7 code commits: `926320c` (R7-1/R7-2/R7-4/R7-5 job+step census),
  `1a195dd` (R7-3 self-certified tallies), `594a229` (R7-6 shield self-census). Harness blob
  `b4f79758575ff66b6b4a07aa2c75cc3cd02ea9e7` (631 lines) → `68303a1241a68ae04b9aff87a5991bc4668d2ae3`
  (1090 lines); `git diff --numstat 20695fec93..594a229` = `468 9 Tools/test-release-gate.sh` and
  nothing else, i.e. the three code rounds touched one file; the round-7 doc commit that follows
  changes only `Docs/`.
- Frozen and byte-identical base → head, proved with `git rev-parse <rev>:<path>`:
  `.github/workflows/ci.yml` `ab5080d1aa3ccd47b1087faf63e00cb3ba485176`,
  `.github/workflows/release.yml` `3a74d70973469896f1f8e34ac6a7be7aa73a8f74`,
  `Tests/run.sh` `09cd89cc4faaf63c63deb28b959aa4353da5bd2c`,
  `Tests/UpdateNetworkTests.swift` `65e9c3bc173893021b109acf03682fe8eb1cc0a8`,
  `Sources/RetouchStudio/Core/UpdateVerification.swift` `b624530c23da82d9e36f7df76b6528a6b9b877d9`.
  Fixture count is still 17; release behaviour is unchanged because no release input changed.
- Tree snapshots used for measurement (`Tools/test-release-gate.sh` sha256 prefix in parentheses):
  `/private/tmp/rs-244-bat/base-r6tip` from `git archive 20695fec93` (`a8952e4a`, the true round-6 tip,
  equal to the PM's `/private/tmp/rs-240-pm/base`), and `/private/tmp/rs-244-bat/head594` from
  `git archive 594a229` (`17018ab7`).

### What replaced them, with anchors at this head

| round-7 item | mechanism | head anchors |
| --- | --- | --- |
| R7-1 | normalised step-key **allow-list**: every 8-space line inside the release job is parsed to a normalised key (`"k":`, `'k':`, `k :`, `? k`, `<<:` all collapse or refuse), and the sorted key multiset must equal the pinned set for that step; unresolvable shapes refuse instead of defaulting to "fine" | pins `:377-400`, scanner `:401-588` (`parse()` `:443`, explicit-key refusal `:447`, merge-key refusal `:455`, generic census refusal `:436`) |
| R7-2 | duplicate `if:` cannot hide: the job's own key multiset is censused, so a second `if:` of any spelling shows as `[if if …]` and refuses; the folded condition value is read whole-block and compared to the pinned string | `:436` via `:377` `JOB_KEYS_PIN`, value pin `:347` |
| R7-3 | `BAD` is self-certified: every bad line is written to `$WORK/bad.lines` **and** echoed, the printed count comes from `wc -l` on the marker, and counter / marker / captured-stdout must agree; PASS additionally requires an empty marker and a fixture-name census equal to the pinned list | `:848-862` (`BADMARK`, `OKMARK`, `TALLY`, `tally_bad()`), disagreement `:1034`, fixture census `:1044`, pre-verdict guard `:1088` |
| R7-4/R7-5 | the census covers **every** step and every job-level key, not just the two the round-6 text named: 5 steps pinned by name and per-step key signature (`{uses}` / `{name, run}` / `{name, uses, with}` / `{name, run}` / `{name, run, env}`), the exact `Assert the tag…` run line, the `download-artifacts` `path:`/`merge-multiple:` pins, the `env:` pins, and job `needs:` / `permissions:` sub-keys / `runs-on:` / `timeout-minutes:` values | `:377-400`, step count `:554`, per-step pins `:569-575`, `needs:` and `permissions:` and `runs-on:`/`timeout-minutes:` messages inside `:401-588` |
| R7-6 | shield self-census: a pinned table of 52 `# @pin <fragment>\t<count` rows is scanned against `$SELF` itself, so deleting an assertion is a named refusal rather than a silent green | block `:104-240`, rows pin `:159`, scanner `:212`, `self_err` `:233`, flag `:238/:240`, relay guard `:1088` |

The round-6 layers were kept, not replaced, and still fire: deny-list `:282-291` (gate step carries
`if:`), `:302` (Publish carries `if:`), signature check `:311-318`, header-uniqueness and ordering
pins. `pm32.tsv` rows `gate-if-false`, `gate-continueerr`, `gate-env`, `gate-shell`, `pub-if-false`,
`comb-if-cont` each name one of those round-6 messages at this head.

### BEFORE → AFTER, all at hash-verified trees (12-field TSV: `row apply_rc harness_rc ok bad ci_lit stdout_lines stderr_bytes verdict_or_refusal yml_delta harness_delta first_stderr`)

| family (table under `/private/tmp/rs-244-bat/logs/`) | rows | at `20695fec93` refused / green / rc0-no-literal / apply-fail | at `594a229` refused / green / rc0-no-literal / apply-fail | sha256 |
| --- | --- | --- | --- | --- |
| PM 11 bypass rows + control (`pm11-r6tip.tsv` → `pm12v.tsv`) | 12 | 0 / 12 / 0 / 0 | 11 / 1 / 0 / 0 | `c8a1de34…a4e4` → `3cadb126…e0f5` |
| same 11 rows through **the PM's own** driver, re-pathed only (`logs-pm-replay/r7-matrix.tsv`) | 11 | — (the PM's own `logs/r7-matrix.tsv` is the round-6 reproduction) | 11 refused at head, `harness_rc` 1, `ci_lit` NO, 0 apply-fail | `f8459994…5a68` |
| job-level keys (`ap-j5.py`, `j5f-r6tip.tsv` → `j5f.tsv`) | 20 | 1 / 19 / 0 / 0 | 17 / 3 / 0 / 0 | `4f322948…99f2` → `e0afac3d…6585` |
| tester rows re-anchored by content (`ap-m241.py`, `m241-r6tip.tsv` → `m241r2v.tsv`) | 23 | 13 / 3 / 7 / 0 | 23 / 0 / 0 / 0 | `3eb780a9…a51c` → `013c50e9…1d44` |
| deletion family (`ap-n5.py`, `n5-r6tip.tsv` → `n5uv.tsv`) | 18 → 20 | 3 / 7 / 2 / 6 | 17 / 2 / 1 / 0 | `815e2bd1…e780` → `ff743a06…1797` |
| PM round-6 matrix, delegated to the PM's driver (`pm32.tsv`, base results `/private/tmp/rs-240-pm/logs7b`, `logs7c`) | 32 at base → 33 at head (I add `guard-message-only`) | 27 refused, 5 green | 30 refused, 3 green, 0 apply-fail, **0 refused→green** | `4c65dea7…9fa7` |
| tester dead-counter family (`ap-n2.py`, `n2h.tsv`) | 11 | (engineering battery at an intermediate revision, `n2.tsv` `64780c59…`, not final-head evidence) | 9 refused, 2 green, 0 apply-fail | `52db793b…8e71` |
| NIT N4 probes (`ap-n4.py`, `n4-tip.tsv` → `n4-r7.tsv`) | 3 | 3 / 0 / 0 / 0 | 3 / 0 / 0 / 0 — tables byte-identical | `a610c174…9144` |

Transition audit (programmatic, keyed on row name): the only changes across families are
green → refused or unchanged; **no row moved refused → green**. Pristine control: `git archive`
of both tips run bare (`/private/tmp/rs-244-bat/r6tip.out`, `r7tip.out`) are byte-identical
(`6fd9e20c1f2a779aa1e7ad2e559f1d7dfc6cb322a150f0ea12c48b0a06712606`), `rc 0`, 17 `ok` lines,
0 `BAD` lines, 0 stderr bytes (`e3b0c442…`), and the `ci.yml:126` literal still matches.

Full SHA-256 of every table quoted above, in `/private/tmp/rs-244-bat/`:
`logs/pm11-r6tip.tsv` c8a1de344e22ca39090ac7d4b4749ef2bbe118559aab15720a81a09b4a57a4e4,
`logs/pm12v.tsv` 3cadb126b4b6f5710f7a304c33d69b32273d80025d396d4618bf0660d276e0f5,
`logs/pm12.tsv` f463d41b765afb7862841b0dd7d6403ec1b3cffc8299a403f680e89d6d368c79,
`logs/j5f-r6tip.tsv` 4f322948b5f8a4e9ea21c9e8561b0c2fc9a48210c0ae15942ca1904a0f6999f2,
`logs/j5f.tsv` e0afac3d79c39a5bda1795ed499b230b2d931498aed8fba579fc3bfefe6a6585,
`logs/m241-r6tip.tsv` 3eb780a9a40385139916279e17ac4f858d1ddcfc3453f7f4859f76daa66da51c,
`logs/m241r2v.tsv` 013c50e91da3ad6db6b5c1f77f790d4c433d21e7912eae4a200eb556c6241d44,
`logs/n5-r6tip.tsv` 815e2bd166c9f6b60e94f372bb416a08e4fc3a3bac7c2de1156091ceba31e780,
`logs/n5uv.tsv` ff743a0679418704bc8c0db8339e7ebc5e5c682cab25f69ad22f1911dee71797,
`logs/pm32.tsv` 4c65dea7fc96427126870bd57a58a329db0dc390cd9ca9ff80e44bd0bf4b9fa7,
`logs/n2h.tsv` 52db793b67502c4c2ff83aec43d2c33a165620bf8849325e54ceabbe308a8e71,
`logs/n4-tip.tsv` = `logs/n4-r7.tsv` a610c174aa2bf05a380582ee4190dbdfa524791735e16eb171653ccaf3ac9144,
`logs-pm-replay/r7-matrix.tsv` f8459994eda58dad4d22fd4a7712cf5dc7effde9b5fc45c6364c8515e8f95a68,
`r6tip.out` = `r7tip.out` = `r6.out` = `r7.out` 6fd9e20c1f2a779aa1e7ad2e559f1d7dfc6cb322a150f0ea12c48b0a06712606,
`r6tip.err` = `r7tip.err` e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855.

Every route the reviewer named for R7-5 refuses **by name** at this head: `j-needs-cut`
("the `needs:` of the release job is […]"), `j-perm-actions`, `j-perm-idtoken`, `j-perm-quoted`
(`      "contents": admin`, refused by the permissions sub-key census), `j-env`, `j-cone`,
`j-defaults` ("nests a further block under the job-level key 'defaults'"), plus `j-perm-del`,
`j-runson` (pinned `runs-on: ubuntu-24.04`), `j-timeout`, `j-if-dup-plain`, `j-if-dup-quoted`,
`j-if-quoted-fold`, `s-if-quoted-step`, `r-checkout-if-false` and `r-checkout-del`. Values are
compared raw while key names are quote-normalised, on purpose: `contents: "write"` therefore refuses
(`j-perm-quoted-value`), which is a fail-closed asymmetry, not a parser gap.

### Reproduction

```sh
mkdir -p /private/tmp/rs-244-bat/base-r6tip /private/tmp/rs-244-bat/head594
git -C /private/tmp/rs-244-remed archive 20695fec93 | tar -x -C /private/tmp/rs-244-bat/base-r6tip
git -C /private/tmp/rs-244-remed archive 594a229   | tar -x -C /private/tmp/rs-244-bat/head594
# the PM's own 11-row reproduction, only BASE/OUT/MUT re-pathed (diff is 3 lines):
/bin/bash /private/tmp/rs-244-bin/pm-r7-run-head.sh      # 7737c56b083facad…
# any family, one row per invocation, tables in $3.tsv:
/bin/bash /private/tmp/rs-244-bin/run-battery.sh <tree> <applier> /private/tmp/rs-244-bat/logs/<name> <row>…
/usr/bin/awk -F'\t' -f /private/tmp/rs-244-bin/sum.awk /private/tmp/rs-244-bat/logs/<name>.tsv
( cd /private/tmp/rs-244-bat/head594 && /bin/bash Tools/test-release-gate.sh )
```

Drivers (sha256, first 16): `run-battery.sh` `59a7852cb9c0f947`, `sum.awk` `9a5fb82c1305a50e`,
`ap-pm11.py` `7e24a9b2841eb41b`, `ap-pm32.py` `9b3ad2571177d1a9` (delegates to the untouched PM
driver `/private/tmp/rs-240-pm/pm-mutate.py` `03b718224b3d805b`), `ap-j5.py` `ec24580b8e335401`,
`ap-m241.py` `f8d741b833d9d046`, `ap-n5.py` `1519824ee341bb38`, `ap-n2.py` `2a48d025a523dd07`,
`ap-n4.py` `d0705cf50e04bc08`, `gen-selfcensus.py` `c748a1659f93eb8c`. PM assets used unmodified:
`r7-mutate.py` `782a98a197a80fbf`, `r7-run.sh` `bcce83a68930b7ad`, `logs/r7-matrix.tsv` `c170419ad08b4e60`.

### Reviewer NITs, measured rather than accepted

- **N1** — round-6 `Docs/RELEASING.md:432-437` says "nine single-line edits to `release.yml`".
  Measured: **seven** workflow-only routes were green at the round-6 tip (`s-if-false`,
  `s-continueerr`, `s-move-after`, `d-skip-del`, `d-skip-kill`, `d-job-del`, `d-job-kill`), and only
  **two** of them are the single-line insertions that phrasing implies (`/private/tmp/rs-235-bin/mutate6.py:391-392`);
  `s-move-after` is a multi-line move and each `d-*` route is two edits (decoy-block insertion plus
  guard kill or deletion). Corrected by dated marker in `Docs/RELEASING.md` §6.2.
- **N2** — the round-6 row 4.8 prose (`Docs/CI_GATES.md:1658`) claims new prose cites only
  `/private/tmp/rs-235-logs/`. Measured: the round-6 doc diff (`git diff 0e52918 20695fec93 -- Docs/`)
  cites `/private/tmp/…` paths **34** times, **22** unique paths, across **6** roots
  (`rs-231-mut`, `rs-234-pm`, `rs-235-bin`, `rs-235-logs`, `rs-235-remed`, `rs-235-scripts`); the
  delivered file at `20695fec93` holds **75** occurrences, **55** unique paths, **12** roots, **44**
  occurrences outside `rs-235-*`. Corrected inside the dated marker above the round-6 table.
- **N3** — the round-6 claim that an absent PyYAML/ruby makes `Psych::VERSION` "print empty" is false
  here: `/usr/bin/ruby -e 'require "yaml"; puts RUBY_VERSION, Psych::VERSION'` measures
  `2.6.10` / `3.1.0` on this machine, so the probe would print a version, not nothing.
- **N4** — round-6 `:207-208` collapsed three distinct causes into one sentence. Measured at this
  head (`n4-r7.tsv`), all three refuse, and the sentence is **still** ambiguous:
  `n4-fold-literal` (`    if: >-` → `    if: |-`) and `n4-fold-none` (`→    if: >`) both print
  `… folded 'if: >-' condition is not the pinned condition (read: <none>)` — identical text, so the
  operator cannot tell a re-formatting from a value that failed to parse; only `n4-cond-clause`
  (`!cancelled()` → `!cancelled`) prints a value, showing the weakened re-folded clause
  (`:347`). Deletion of a pinned job key is refused one layer earlier by the census, which names the
  missing key (`j-perm-del` → `absent: 'permissions'`, `:436`); by that rule an absent `if:` would print
  `absent: if`, but that specific row was **not measured**. The three N4 tables are byte-identical
  base → head, so the wording is unchanged and remains a legibility defect, not a bypass.

### Rows that stay green at this head, and why each is acceptable

| row | class | can it change a published release? |
| --- | --- | --- |
| `ctrl-none` (5 tables) | control: unmutated tree copy | no — it is the green baseline |
| `j-needs-quoted` | spelling-only (`"needs":`), key multiset unchanged | no — same parsed mapping |
| `j-comment` | comment-only insertion | no |
| `bad-never-incremented`, `n2-bad-never`, `n2-bad-never-all7` | dead counter on a clean tree: no fixture fails, so counter / marker / stream all read 0 and agree | no in isolation; the combination that matters is refused (`bad-neutralize-plus-flip`, `n2-bad-never-plus-flip`, `n2-bad-never-all7-plus-flip`, `n2-bad-never-marker-blind` → `FAIL (bad tally disagrees: counter=0 marker=1 captured-stream=1)`) |
| `checkout-step-if-false` | PM driver mis-anchor: measured insertion at `release.yml:27`, inside `macos-arm64`, not the release job | no — that job then fails and `needs:` stops the release job; the release-job checkout route (`r-checkout-if-false`, `r-checkout-del`) refuses |
| `n5-kill-census-full` | **registered hole**, see below | no locally-observed route, but uncertified |
| `c-kill-pin-enforcement` | syntax-error class: `line 234: syntax error near unexpected token 'fi'`, `rc 0`, **no verdict line** | no — with no PASS line `ci.yml:126` fails, so CI is red; the coverage lives outside the harness |

### Registered holes at this head (not fixed here, not hidden)

1. **Coordinated census deletion is still green.** `n5-kill-census-full` (14 distinct edits across
   `Tools/test-release-gate.sh` and the pinned table) prints `PASS (17 runs, 0 bad)`. The self-census
   protects *named fragments* that remain in the file; deleting a fragment **and** its `# @pin` row
   together is consistent with the table it reads, so R7-6 cannot refuse it. This is the exact limit
   the brief asked me to state plainly: the self-census does **not** solve the deletion class.
   Durable fix is external → **BLOCKED**: a tracked digest of the harness (e.g.
   `Tools/test-release-gate.sha256`) witnessed by `ci.yml`, which needs write access to `ci.yml`.
2. **`rc 0` with no verdict** is only caught by `ci.yml:126`, which is frozen in this round. The
   neighbouring shape is safe but ugly: `n5-kill-self-census-coordinated` deletes an enforcer **and**
   leaves its relay, which dies as `Tools/test-release-gate.sh: line 375: struct_out: unbound
   variable` — a real `rc 1`, so the step is red, but it is a shell diagnostic rather than a named
   refusal. Both classes are measured, not inferred.
3. **Dead counters** (`bad-never-incremented` family) are inert but invisible on a clean tree; only a
   real failure plus a neutralised tally is detectable, and that combination is refused.
4. **`needs:` is a guard, not a lock.** `download-artifact@v8` reads the *current* run, so cutting
   `needs:` would remove the guarantee that the gate ran before publishing rather than remove the
   artifacts. The census now pins `needs:`'s presence and value, so this remains a caveat, not a hole.

### Rows I could not replay, and why

- The 6 `n5` rows that reported APPLY-FAIL at the round-6 tip (`d-tally-crosschecks`,
  `d-struct-census`, `c-kill-one-pin-row`, `c-kill-pin-enforcement`, `c-lower-row-total-only`,
  `c-kill-all-pin-rows`) cannot exist there: they delete structures (the tallies, the job census, the
  `# @pin` table) that round 6 did not have. They were re-anchored and applied at this head
  (`n5uv.tsv`, 0 apply-fail). Their round-6 equivalents are the 7 green rows in `n5-r6tip.tsv`.
- `n2.tsv` (`64780c5988e3459c`) is an engineering battery run against an intermediate round-7
  revision; its line-number anchors no longer address the final head, so it is **not** cited as
  final-head evidence. The 11 rows that survive as content-anchored mutations were re-run at
  `594a229` as `n2h.tsv`; the other 30 classes are covered by `pm32.tsv` at the head.
- The tester's original `/private/tmp/rs-232-bin/mutate.py` was left untouched, and its
  line-addressed rows were re-expressed by content in `ap-m241.py`; where the tester's row expected a
  specific line number, only the addressing changed, never the mutation.

### Self-disclosure: two of my own measurement errors this round

1. My first "base" snapshots (`/private/tmp/rs-244-bat/base`, `base-r7`) were exported **after** the
   round-7 code commits, so tables labelled "base"/"-r6" (`pm11-base.tsv`, `n4-r6.tsv`) were actually
   runs against the new harness. Detected by hashing `Tools/test-release-gate.sh` in each tree
   (`17018ab7` where `a8952e4a` was expected). All BEFORE tables quoted above were re-produced from
   `git archive 20695fec93`; the mislabelled files stay on disk as superseded.
2. `n5u.tsv` (`1082bee5…`) came from an intermediate revision — its shell diagnostics name
   `line 219` / `line 360`, which at the final head are `line 234` / `line 375`. It is superseded by
   `n5uv.tsv` (`ff743a06…`).

### What this addendum does not claim

It is local evidence only. The YAML shapes are proven against the grammar plus two local parsers
(PyYAML 6.0.2 on Python 3.9.6, and the awk scanner in the harness); **whether the hosted GitHub
Actions parser accepts quoted keys, explicit `? key` mappings and `<<:` merge keys in a step or job
mapping is NOT VERIFIED** — no workflow was dispatched, no CI result was read, and none of the
numbers above is a CI claim. GNU `sha256sum --strict` semantics on `ubuntu-24.04` remain NOT VERIFIED
for the same reason. The harness gained no runtime dependency: it still uses `/bin/bash` 3.2.57,
BSD `awk`/`sed`/`grep`, and no PyYAML or ruby anywhere inside `Tools/test-release-gate.sh`.
R7-6's self-census does not close the deletion class (hole 1). And this round changes no release
verdict: `sec-hygiene-remed-r7` is unpushed, un-PR'd, untagged and unpublished, `release.yml` and
`ci.yml` are byte-identical to the base head, and the 17-fixture matrix still passes identically.

---

## Release-gate self-protection (SEC-HYGIENE round 8) — dated addendum, 2026-11-29

Append-only. Nothing in the round-7 section above is deleted or re-worded: `:1994-2000` (the
"what replaced them" table), `:2101-2111` (rows that stayed green) and `:2113-2131` (registered
holes) stay exactly as round 7 wrote them, because each was true of the file as round 7 wrote it.
§1 below records which of those sentences were **wider than the code**, with my own re-measurement
of the round-7 file rather than a restatement of the brief.

### Provenance

* base: branch `sec-hygiene-remed-r7` @ `c286c4d083116f2326ab010847b72c0147d06f53`, tree `becb2d5cc63736935516def7a387cc2f29449431`, parent `594a229dd94316f5dc73994ec001a4d1053d97fb`, round-6 base `20695fec93`.
* round-8 work: branch `sec-hygiene-remed-r8`, worktree `/private/tmp/rs-246-remed-r8`, tip = the last commit on that branch (`c286c4d` is its ancestor; forward commits only, no amend, no rebase, no force). Because a commit SHA moves under a forward merge, every claim below is anchored to **content**: the round-8 harness is sha256 `eb1f844752775cbccecc01e425327b88db2f93042848777422fb87d926265a04`, 1647 lines, 151 `# @pin` rows at `:183-333`, pinned total `SELF_CENSUS_ROWS_PIN="151"` at `:182`. The round-7 file it replaces is sha256 `17018ab70a69a00dcdc10ad7f2227fb9e986b723da8ef45b5c3a8fb9031d9eee`, 1090 lines.
* files changed by round 8: `Tools/test-release-gate.sh`, `Docs/RELEASING.md`, `Docs/CI_GATES.md`. Nothing else.
* frozen and unchanged at the round-8 head, proven with `git rev-parse <head>:<path>` and reproduced in the member report: `.github/workflows/ci.yml` `ab5080d1aa3ccd47b1087faf63e00cb3ba485176`, `.github/workflows/release.yml` `3a74d70973469896f1f8e34ac6a7be7aa73a8f74`, `Tests/run.sh` `09cd89cc4faaf63c63deb28b959aa4353da5bd2c`, `Tests/UpdateNetworkTests.swift` `65e9c3bc173893021b109acf03682fe8eb1cc0a8`, `Sources/RetouchStudio/Core/UpdateVerification.swift` `b624530c23da82d9e36f7df76b6528a6b9b877d9`.
* fresh baseline at the round-8 head (`/private/tmp/rs-246-bat/logs/head-baseline-final.out` / `.err`): `rc 0`, 17 `^ok` lines, 0 `^BAD` lines, 20 stdout lines, **0 stderr bytes**, literal `release gate fixtures: PASS (17 runs, 0 bad)`, printed body digest `sha256:8cb906b470f300f95a8e9d0583a38602c142e9259a56a507285663c3f1163da3`. The fixture count is still 17: R8-4's per-class payload runs live **inside** the existing `extra-unlisted-payload` slot, which reports as one line — `ok  extra-unlisted-payload (7 payload class(es) each refused by name)`.

### 1. Which round-7 claims held, bounded by measurement

Two columns matter and round 7 blurred them: **implemented** (a check exists in this file and a
mutation of it is refused locally) versus **verified** (the shipped CI and release actually behave
that way on a runner). Everything in this round is implemented-and-locally-refused; none of it is
verified on a runner, because no workflow was pushed, dispatched, or run (see §8).

| round-7 sentence | where | what it genuinely covered | what escaped it, measured by me at `c286c4d` with the round-7 harness (§3) |
| --- | --- | --- | --- |
| "No step key is matched as literal text any more, so the bypass space is closed by construction rather than by enumeration" | `Docs/RELEASING.md:499`, R7-1 at `:1996`, R7-4/R7-5 at `:1999` | the release **job** only: 4-space job keys and 8-space step keys inside `jobs.release` | 13 workflow shapes refused nothing and printed the certified literal: `c-tags`, `c-perm`, `c-env-inject`, `c-defaults-arch64`, `c-defaults-python`, `c-conterr-wincore`, `c-if-true-windows-app`, `m2-insert-job`, `c-glob-widen` (`release.yml:60`), `c-build-noop` (`:52`), `m2-append-job`, plus Family A `a-e01`/`a-e03`/`a-e04` which target a line inside the gate body the census never read |
| "deleting a guard block, rewriting its text, or rewriting this census's own table makes the script refuse in its own name instead of silently certifying less" | `Docs/RELEASING.md:524-527`, R7-6 at `:2000` | the blocks the round-7 table listed, which are the ones that **write** markers and counters | 7 single-line deletions of the conditions that **read** them each printed `release gate fixtures: PASS (17 runs, 0 bad)` with `rc 0` and 0 stderr bytes: `h-kill-runcounter`, `h-kill-badtally`, `h-kill-oktally`, `h-kill-fixturecensus`, `h-kill-badcountgate`, `h-kill-hdrreadback`, `h-kill-crosschecks-all` |
| "all 11 PM bypass rows refuse **by name**" / "the deletion family gives 17 refusals of 20 rows" | `Docs/RELEASING.md:530`, `:534` | counts over round-7 row sets produced by round-7 drivers | not a bound on the bypass space: the same mutation family re-run with cross-check conditions in scope gives 26 green-with-literal rows at that head (§3) |
| "`rc 0` with no verdict is only caught by `ci.yml:126`" | `Docs/RELEASING.md:554`, hole 2 at `:2122-2126` | correct, and **still correct** — round 8 does not claim to fix it | unchanged. What round 8 adds next door: `probe-y03exit` (the sweep's fatal `exit 1` rewritten to `exit 0`) was RED-VERDICT-only at round 7 and is now RED-NAMED before any fixture runs |
| hole 1, "coordinated census deletion is still green … 14 distinct edits" | `:2115-2121` | correct as written | floor raised, class open: see §7. The literal-preserving ladder `comb-y03-ladder` was GREEN+LITERAL (15 ok, 2 bad, literal printed) at the round-7 head and is RED-NAMED at the round-8 head |

### 2. What round 8 added, with anchors in `Tools/test-release-gate.sh` at `eb1f8447…`

| item | mechanism | anchors | falsified by |
| --- | --- | --- | --- |
| R8-1 | the self-census now pins the **guard conditions themselves** and the FAIL sentences they print, not just the blocks that write markers: `if [ "$RUNS" != "$run_stream" ]; then`, `if [ "$BAD" != "$bad_mark" ] \|\| [ "$bad_mark" != "$bad_stream" ]; then`, `if [ "$ok_mark" != "$ok_stream" ]; then`, `if [ "$ok_names" != "$FIXTURE_NAMES" ]; then`, `if [ "$bad_mark" != 0 ]; then`, `if [ "$doc_hdr_n" != 1 ]; then`, plus the PASS printf and the green literal | table `:183-333`, total `:182`, scanner `:334-363`, relay `:1645`, guarded tallies `:1585-1608`, doc read-back `:1631` | 7 `h-kill-*` deletions, 7 `r8-inv-*` inversions, `r8-reword-fail`, `r8-kill-pass-printf`, `c21-only`, `c21-plus-kill-badgate`, `p-kill-pinned-tally`, `p-kill-pinned-total` |
| R8-2 | a census of the **whole** `release.yml`, not of `jobs.release`: top-level key set, `on.push.tags` exactly `v*`, workflow `permissions` = `contents: read` only, no workflow-level `env:`, no `jobs.*.defaults:`, job-name multiset, exactly one job containing `gh release create`, `continue-on-error:` nowhere, the verbatim `windows-app` `if:`. Data-driven, two-pass (flat content scan + structural column walk at 0/2/4/6/8/10), tab-separated, refuses any shape it cannot resolve; **all** comparisons are text — `[ -ne ]` on a mangled number is never used | section `:712-1046`, `WF_TOPS_PIN=` `:739`, `WF_MANI_PIN=` `:760`, program start `:762`, `function whas(` `:829`, `function wset(` `:830`, `function wcnt(` `:848`, relay `:1041-1046` | `n-kill-census-constants` (23 constants deleted → 6195 stderr bytes naming each), `n-kill-status-relay`, `n-kill-wf-nonempty`, `n-kill-comparison-tops`, `n-kill-comparison-mani`, `n-kill-comparison-pubjob`, `n-dup-comparison-tops`, `n-neutral-status-test`, `n-neutral-wset-machinery`, `n-neutral-upload-sync` |
| R8-3 | the Publish step's `run:` block is read out of the frozen file and must carry exactly one of each documented part: `gh release create "$GITHUB_REF_NAME" artifacts/*`, `--title`, `--notes-file`, the fatal missing-notes guard, and `set -euo pipefail` as its first executed line. The body is **not executed**: `gh` is never invoked and no release is created | section `:1047-1087`, extraction `:1058` with the header constant `PUB_HDR="      - name: Publish"` at `:380` | `n-kill-pub-title-check`, `n-kill-pub-grep-block`, `n-kill-pub-first-code`, `n-neutral-pub-first`, `n-yml-pub-target`, `n-yml-pub-notes-flag` |
| R8-3b | the **extracted gate body** is censused: 8 fatal `exit 1` statements and 0 `exit 0` statements, both values pinned, so a refusal softened into a warning, or an injected early success, is named before any fixture runs | `:1154-1170`, `GATE_EXIT1_PIN="8"` `:1163`, `GATE_EXIT0_PIN="0"` `:1164` | `probe-y03exit`, `n-kill-gate-exit1-check`, `n-neutral-gate-exit0-check`, `n-y03-coord3` |
| R8-4 | per-class unlisted-payload discrimination **inside** the existing `extra-unlisted-payload` slot: the extracted gate is executed once per artefact class, and each run must exit non-zero **and** name that payload; a class it accepts becomes a `BAD` line that lists it | `run_class_slot()` `:1443-…`, single call site `:1511`, slot name pinned and `FIXTURE_NAMES` `:1368` | `n-kill-classslot-call`, `n-kill-classslot-func`, `n-neutral-rc-check`, `n-neutral-refusal-grep`, `n-flip-miss-branch` |
| R8-5 | the upload glob, the `is_uploaded_manifest` arms and the manifest names are tied together: an allow-list arm that is not a manifest the release uploads (or the reverse) refuses, which is what makes Family A's self-exemption loud | arm/value pins inside `:712-1046`, sync rule message `the uploaded manifest … is not an is_uploaded_manifest arm` | `a-e01`, `a-e03`, `a-e04`, `n-dup-allowlist-arm`, `n-allowlist-pin-follows`, `n-allowlist-extra-arm`, `n-allowlist-ladder` |

The atomic total: the scanner refuses if `np != rows_pin + 0` (`:339`), so the table cannot grow or
shrink without the pinned total moving in the same edit — `p-kill-pinned-total` proves it with
`this file carries 151 table rows and pins the total as 150`.

### 3. BEFORE → AFTER: the same driver, the same mutation, two harness blobs

33 rows. BEFORE ran against `/private/tmp/rs-246-bin/base7` — a copy of my own base tree whose
`Tools/test-release-gate.sh` is the pristine round-7 blob `17018ab7…`, verified green first
(`rc 0`, 17 `ok`, 0 `BAD`, 0 stderr bytes: `/private/tmp/rs-246-bat/logs/base7-baseline.out`).
AFTER ran against the round-8 blob `eb1f8447…`. Both tables were produced by one driver,
`/private/tmp/rs-246-bin/pm-r8.py`, invoked by `/private/tmp/rs-246-bin/pm-r8-run.sh`, so the only
variable is the harness under test.

* BEFORE: `/private/tmp/rs-246-bat/logs/r8-before.tsv`, sha256 `6fa2c087832b2a02053fe46431400ccd5f2de6f3a9cda2a28cd0e78e88341c7f` — 27 `GREEN+LITERAL` (26 exploitations + `ctrl-none`), 4 `RED-VERDICT`, 2 `APPLY-FAIL`.
* AFTER: `/private/tmp/rs-246-bat/logs/r8-final.tsv`, sha256 `c84cb6bd57f8a525ca1a6e63e096e8ff04245ee0c9bd1da99750e18f337d007d` — 72 rows total (the 33 above + 39 round-8-only falsifications): 68 `RED-NAMED`, 2 `RED-VERDICT`, 2 `GREEN+LITERAL`, 0 `APPLY-FAIL`.
* `apply_rc` is reported separately from `harness_rc` in both tables; a mutation that fails to apply is never counted as a rejection. The two `APPLY-FAIL` rows are `p-kill-pinned-tally` and `p-kill-pinned-total`, which line-anchor into structures only round 8 has (`ANCHOR-RANGE line 1584 does not carry 'run_stream="$(awk '/^ok  / ||'` and `line 182 does not carry 'SELF_CENSUS_ROWS_PIN="151"'`); they are round-8 self-falsifications, not round-7 exploits, and their BEFORE cell is therefore not evidence about round 7.
* The driver mirrors the census scanner when anchoring: a line beginning `# @pin ` is never counted or edited as code (`is_pin()` / `code_hits()`), because the table certifies code lines and must not certify its own text. Without that filter two rows double-matched at the round-8 head (`hits=2` → `ANCHOR-MISS`); the filter is a no-op against the round-7 file, which is why the BEFORE column is unaffected.

| row | class | BEFORE, round-7 blob | AFTER, round-8 blob | first refusal bytes |
| --- | --- | --- | --- | --- |
| `ctrl-none` | control | GREEN+LITERAL rc=0 ok=17 bad=0 err=0B | GREEN+LITERAL rc=0 ok=17 bad=0 err=0B | — (the frozen literal) |
| `h-kill-runcounter` | M1 | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=645B | `release gate shield self-census: this script must contain [if [ "$RUNS" != "$run_stream" ]; then]` |
| `h-kill-badtally` | M1 | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=681B | `… must contain [if [ "$BAD" != "$bad_mark" ] \|\| [ "$bad_mark" != "$bad_stream" ]; then]` |
| `h-kill-oktally` | M1 | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=649B | `… must contain [if [ "$ok_mark" != "$ok_stream" ]; then]` |
| `h-kill-fixturecensus` | M1 | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=653B | `… must contain [if [ "$ok_names" != "$FIXTURE_NAMES" ]; then]` |
| `h-kill-badcountgate` | M1 | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=637B | `… must contain [if [ "$bad_mark" != 0 ]; then]` |
| `h-kill-hdrreadback` | M1 | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=664B | `… must contain [if [ "$doc_hdr_n" != 1 ]; then]` |
| `h-kill-crosschecks-all` | M1 | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=2456B | first of the six, all six named in the same run |
| `a-e01` | Family A | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=555B | `release.yml workflow census: the is_uploaded_manifest allow-list arms does not match the pinned shape: unexpected ['RetouchStudio-*-arm64.dmg*']` |
| `a-e03` | Family A | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=395B | same message, unexpected `['RetouchStudio-*-windows-x64.zip*']` |
| `a-e04` | Family A | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=456B | same message, unexpected `['RetouchStudio-*', '\|']` |
| `b-d27` | Family B | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=372B | `the number of executed gh release create lines in the whole workflow is [0] but the pinned value is [1]` |
| `b-d31` | Family B | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=372B | same message |
| `c-tags` | Family C | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=150B | `the on.push.tags value list does not match the pinned shape: unexpected ['*'] (observed 2 item(s), pinned 1)` |
| `c-perm` | Family C | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=190B | `the workflow-level permissions sub-keys … unexpected ['contents=write'], missing ['contents=read']` |
| `c-env-inject` | Family C | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=236B | `L16 nests column 2 under top-level key [env]` + top-level key-set mismatch |
| `c-defaults-arch64` | Family C | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=559B | `L22 nests column 6 under [jobs.macos-arm64.defaults], which this census does not resolve` |
| `c-defaults-python` | Family C | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=559B | same message, different injected `defaults:` |
| `c-conterr-wincore` | Family C | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=188B | `the number of continue-on-error occurrences in the whole workflow …` |
| `c-if-true-windows-app` | Family C | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=251B | `the windows-app job-level if: value, which is the switch that keeps the unsigned Windows application out …` |
| `m2-insert-job` | M2 | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=978B | `the job-name multiset does not match the pinned shape: unexpected ['publish-extra'] (observed 6 item(s), pinned 5)` |
| `m2-append-job` | M2 | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=978B | same message |
| `c-glob-widen` | Family C | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=574B | `the with:path multiset of the upload steps does not match the pinned shape: unexpected ['RetouchStudio-*']` |
| `c-build-noop` | Family C | GREEN+LITERAL rc=0 lit=YES err=0B | RED-NAMED rc=1 err=126B | `the number of build-command occurrences in the whole workflow is [1] but the pinned value is [2]` |
| `comb-flip317-only` | refuted class | RED-VERDICT rc=1 ok=4 bad=13 lit=NO | RED-VERDICT rc=1 ok=4 bad=13 lit=NO | unchanged — inverting `release.yml:317` alone is self-defeating, which is the PM's verdict, not a fix I claim |
| `comb-flip317-kill-badgate` | combined | RED-VERDICT rc=1 ok=4 bad=13 | RED-NAMED rc=1 err=637B | `… must contain [if [ "$bad_mark" != 0 ]; then]` |
| `comb-flip317-c21` | combined | RED-VERDICT rc=1 ok=4 bad=13 | RED-NAMED rc=1 err=489B | self-census, named before fixtures run |
| `comb-y03-ladder` | literal-preserving | GREEN+LITERAL rc=0 **ok=15 bad=2** lit=YES err=0B | RED-NAMED rc=1 err=1142B | `… must contain [if [ "$ok_names" != "$FIXTURE_NAMES" ]; then]` |
| `probe-y03exit` | exit neutering | RED-VERDICT rc=1 ok=15 bad=2 lit=NO | RED-NAMED rc=1 err=233B | `gate body refusal census: the extracted gate carries 7 fatal exit-one statements, the pinned count is 8` |
| `c21-only` | literal rewrite | GREEN+LITERAL rc=0 lit=YES | RED-NAMED rc=1 err=268B | `… must contain [printf 'release gate fixtures: PASS (` |
| `c21-plus-kill-badgate` | literal + gate | GREEN+LITERAL rc=0 lit=YES | RED-NAMED rc=1 err=489B | self-census |
| `p-kill-pinned-tally` | round-8 check falsification | APPLY-FAIL (structure is new) | RED-NAMED rc=1 err=229B | `… must contain [run_stream="$(awk '/^ok  / \|\| /^BAD /` |
| `p-kill-pinned-total` | round-8 check falsification | APPLY-FAIL (structure is new) | RED-NAMED rc=1 err=407B | `this file carries 151 table rows and pins the total as 150` |

26 of the 33 rows printed the frozen, CI-pinned literal against the round-7 file. All 26 refuse by
name against the round-8 file, with the literal absent from stdout and a non-empty, named stderr.

### 4. Every round-8 check is itself falsified (delete / duplicate / neutralise)

29 rows, all in `/private/tmp/rs-246-bat/logs/r8-final.tsv`. A check with no falsification test is
not a check, so each new assertion was attacked three ways where the shape allows it.

| row | attack | result |
| --- | --- | --- |
| `n-kill-census-constants` | delete all 23 `WF_*_PIN="…"` value lines | RED-NAMED rc=1, 6195 stderr bytes, one line per constant (`[WF_TOPS_PIN="concurrency jobs name on permissions"] … contains it 0`) — this is the row that, before the values were pinned, died as `WF_TOPS_PIN: unbound variable` |
| `n-kill-status-relay`, `n-neutral-status-test` | delete / neutralise the `STATUS` relay | RED-NAMED rc=1 (`[$1 == "STATUS" { print $2 }]` expected 2, observed 1) |
| `n-kill-wf-nonempty` | delete `[ -n "$wf_out" ]` | RED-NAMED rc=1 |
| `n-kill-comparison-tops`, `n-kill-comparison-mani`, `n-kill-comparison-pubjob`, `n-dup-comparison-tops` | delete one `wset()` comparison, then duplicate one | RED-NAMED rc=1 each; the duplicate row reports `contains it 2` |
| `n-neutral-wset-machinery`, `n-neutral-upload-sync` | neutralise `wset`'s mismatch branch and the upload-sync rule | RED-NAMED rc=1 each |
| `n-dup-allowlist-arm` | add an arm to the workflow allow-list only (harness untouched, `harness_diff_lines=0`) | RED-NAMED rc=1 by the workflow census |
| `n-allowlist-pin-follows`, `n-allowlist-extra-arm` | follow the pin: rewrite `WF_MANI_PIN` to the widened set so the census is satisfied | RED-NAMED rc=1 — the value pin still disagrees, because the scanner counts the pin's own text against the table (`[WF_MANI_PIN="RetouchStudio-*-arm64.dmg.sha256 …"]`) |
| `n-allowlist-ladder` | five edits: widen arms, widen the glob, follow both pins, append `&& 0` to both `.sha256` rule tests | RED-NAMED rc=1, 178 stderr bytes, `the uploaded manifest 'RetouchStudio-*-arm64.dmg.sha256' is not an is_uploaded_manifest arm` — R8-5 catches what the value pins alone cannot |
| `n-kill-pub-title-check`, `n-kill-pub-grep-block`, `n-kill-pub-first-code`, `n-neutral-pub-first` | delete / neutralise each Publish-body assertion | RED-NAMED rc=1 each |
| `n-yml-pub-target`, `n-yml-pub-notes-flag` | workflow-side: publish a fixed asset name, drop `--notes-file` | RED-NAMED rc=1 each (`publish step body: the Publish step's run: block no longer carries exactly one of each of: …`), `harness_diff_lines=0` |
| `n-kill-gate-exit1-check`, `n-neutral-gate-exit0-check` | delete / neutralise the gate-body exit census | RED-NAMED rc=1 each |
| `n-y03-coord3` | three coordinated edits incl. rewriting both `GATE_EXIT*_PIN` values | RED-NAMED rc=1 (`[GATE_EXIT1_PIN="8"] … contains it 0`) |
| `n-kill-classslot-call`, `n-kill-classslot-func`, `n-neutral-rc-check`, `n-neutral-refusal-grep`, `n-flip-miss-branch` | delete the R8-4 call site, delete the function, neutralise the per-class `rc` test, neutralise the refusal-name grep, invert the miss branch | RED-NAMED rc=1 each |
| `n-y03-coord5` | five edits that satisfy **every** static pin, including retargeting the census rows themselves | RED-VERDICT rc=1, `err=0B`, 26 stdout lines: 15 `ok`, 2 `BAD`, literal absent. Caught only by executing the extracted gate — `BAD extra-unlisted-payload (7 payload class(es) run, accepted-stray.bin accepted-RetouchStudio-9.9.9-arm64.dmg …)` and `BAD dotfile-payload: rc=0 expected nonzero` |

Coverage note for all 39 round-8-only rows in `r8-final.tsv`, so this table is not read as the whole
set: the 29 rows above attack the workflow census, the Publish body and the R8-2/R8-3/R8-5
machinery. The other ten are accounted for elsewhere. Nine attack the R8-1 pin set and are listed in
the falsifier column of §2 — `r8-inv-runcounter`, `r8-inv-badtally`, `r8-inv-oktally`,
`r8-inv-fixturecensus`, `r8-inv-badcountgate`, `r8-inv-hdrreadback`, `r8-inv-selfcert`,
`r8-reword-fail`, `r8-kill-pass-printf` — each RED-NAMED with `rc=1`, `ok=0`, `bad=0` and the frozen
literal absent. The tenth, `ctrl-comment`, is the negative control: a comment-only edit that must
stay green, and did (`rc=0`, 17 `ok`, 0 `BAD`, 0 stderr bytes, literal printed), because the census
certifies code lines and never its own prose. A control that could not stay green would mean the
shield had hardened into a check that rejects innocent edits.

### 5. Runtime probe: the gate itself, per artefact class

`/private/tmp/rs-246-bin/pm-r8-probe2.sh` (output `/private/tmp/rs-246-bat/logs/r8-probe2.tsv`,
sha256 `c09bb9dbe7d7dfe1432601376bcc5cab867eb1d129e627d7f86f9e5b4891106e`, 8 variants × 5 seed
classes = 40 rows). It extracts lines `197-371` of the mutated `release.yml`, dedents 10 spaces, and
**executes the gate body** against a seeded `artifacts/` directory. This is the measurement the
harness cannot substitute: the harness proves a shape is refused; this proves the shipped code lets
a payload through when the shape changes. Two design points the PM's round-7 probe lacked:

* one class is seeded per run, because the payload sweep aborts at the **first** unrecorded file (`exit 1` at `release.yml:369`); a multi-class seed reports a refusal for whichever class the glob reached first and hides the accepted one. Re-measured: `a-e01` with all three seeds shows `rc 1` and a `.msi` refusal — which reads as "caught" while the `.dmg` class escaped.
* the status per payload is one of `refused` / `not-reached` / `other-refusal` / `ACCEPTED`, so an abort is never reported as an escape.

| variant | `none` | `dmg` | `zip` | `msi` |
| --- | --- | --- | --- | --- |
| `base` (frozen `release.yml`) | rc 0, nothing seeded | rc 1 refused | rc 1 refused | rc 1 refused |
| `a-e01` (arm `.dmg*`) | rc 0 | **rc 0 ACCEPTED** | rc 1 refused | rc 1 refused |
| `a-e03` (arm `.zip*`) | rc 0 | rc 1 refused | **rc 0 ACCEPTED** | rc 1 refused |
| `a-e04` (arm `RetouchStudio-*`) | rc 0 | **rc 0 ACCEPTED** | **rc 0 ACCEPTED** | **rc 0 ACCEPTED** |
| `n-allowlist-ladder` | rc 0 | **rc 0 ACCEPTED** | rc 1 refused | rc 1 refused |
| `probe-y03exit` (`exit 1` → `exit 0` at `:369`) | rc 0 | rc **0** with the refusal line printed | rc **0** printed | rc **0** printed |
| `n-y03-coord5` | rc 0 | rc **0** printed | rc **0** printed | rc **0** printed |
| `ctrl-dup` (duplicate a line, behaviour-preserving) | rc 0 | rc 1 refused | rc 1 refused | rc 1 refused |

Read plainly: widening one allow-list arm makes exactly that artefact class publishable unchecked,
and neutering one `exit 1` converts every refusal in the gate into a printed warning that still
exits 0. Both are properties of the frozen `release.yml`, and both are now refused by name in the
harness. `base` + `none` and `ctrl-dup` + `none` staying `rc 0` shows the probe is not simply
failing on its own seed. The `gate_sha256` column of the TSV is the digest of the **raw** dedented
slice `197-371` (comments included), so it is not the same quantity as the harness's
`release gate body digest`, which strips comment lines first; the two must not be compared.

Faithful re-run of the PM's own round-7d probe (`/private/tmp/rs-246-bin/pm-r7d-probe.sh`, copied to
`pm-r7d-probe-r8.sh` with **only** its five `BASE`/`WORK`/`OUT`/`AP` path lines redirected to my
committed tree — `diff` shows 5 changed lines and nothing else, so the seeding, the `awk` extraction,
the `grep` and the output columns are byte-identical to the PM's). All three classes seeded at once,
as the PM's script does by default (`/private/tmp/rs-246-bat/logs/r7d-probe-r8.tsv`, sha256
`9844846989a3f4649d182894bce898d3c09a65f1db868742848779222bfa25fd`):

| variant | `gate_rc` | `refusal_seen` |
| --- | --- | --- |
| `base` | 1 | YES |
| `a-e01` | 1 | YES |
| `a-e03` | 1 | YES |
| `a-e04` | **0** | **NO** |
| `a-y03exit0` | **0** | YES |
| `ctrl-dup` | 1 | YES |

This reproduces the round-7 measurement rather than contradicting it, and it shows the PM probe's own
blind spot: `a-e01` and `a-e03` still read `YES` because a later class aborts the sweep, which is the
masking the per-class table above was built to remove. Two things it does show unaided: the widest arm
`a-e04` makes the gate exit **0** with smuggled payloads present, and `a-y03exit0` exits **0** while
still printing a refusal line. Both shapes are refused by name when the harness runs — `a-e04` by the
workflow census, `probe-y03exit` by the gate-body refusal census — so the CI job that executes
`Tools/test-release-gate.sh` goes red on such a commit. It does **not** follow that such a commit
cannot be released: the harness is invoked only from `ci.yml:118-126`, never from `release.yml`, so
whether a tag can be cut from a commit whose CI check is red is a repository-settings question outside
this file (see the last bullet of §8).

### 6. Rows that stay green at the round-8 head

| row | why it is acceptable |
| --- | --- |
| `ctrl-none` | unmutated copy: `yml_diff_lines=0`, `harness_diff_lines=0`, the green baseline |
| `ctrl-comment` | comment-only insertion (`harness_diff_lines=1`, `yml_diff_lines=0`): behaviour-preserving by construction, and it proves the census does not fire on prose |
| `comb-flip317-only` | red, not green — listed here because it is the one row whose outcome did **not** improve by name: it is caught by 13 failing fixtures rather than by a pinned fragment, which is the PM's "self-defeating" refutation and is unchanged by round 8 |

### 7. Residual classes needing a witness outside this file — dated 2026-11-29, **BLOCKED** while `ci.yml` is frozen

These are not fixed and must not be described as fixed. Each is stated with the technical reason it
cannot be closed from inside `Tools/test-release-gate.sh`, the measured floor (how many edits it
takes at the round-8 head), and the minimum external change that would close it.

1. **A coordinated edit that rewrites a guard *and* its `# @pin` row.**
   *reason.* The census counts non-pin lines matching a fragment; a mutation that changes the code
   and the table row together is internally consistent, so no text comparison inside the file can
   see it. *measured, round-8 head — "floor" here means the cheapest shape I built and ran, not a
   proof of minimality.* Changing a pinned value without following its own `# @pin` row is refused:
   `p-kill-pinned-total` (1 edit) gives `this file carries 151 table rows and pins the total as 150`,
   and `n-y03-coord3` (3 edits: the workflow's `exit 1` → `exit 0` plus both `GATE_EXIT*_PIN` values)
   is refused as `[GATE_EXIT1_PIN="8"] … contains it 0`. Adding the two retargeted rows, so the table
   agrees with the code it certifies, is a 5-edit shape (`n-y03-coord5`, 8 changed harness lines): it
   passes **every** static check in this file and is caught only by executing the extracted gate
   (2 `BAD` lines, literal absent). At the round-7 head the analogous `comb-y03-ladder` needed 4
   edits and printed the literal, so round 8 moved this class from "reachable statically" to
   "reachable only past every static pin, and still caught dynamically".
   *minimum outside change.* one CI-side step that checks the harness against a tracked digest:
   `sha256sum -c --strict Tools/test-release-gate.sha256` in the `ci.yml` gate step, with the digest
   file committed alongside it. Needs write access to `ci.yml` ⇒ **BLOCKED**.
2. **No CI-side digest assertion over the harness file at all.**
   *reason.* `ci.yml:126` asserts only the PASS literal. Anything the harness believes is whatever the
   harness says it believes. *measured.* the round-8 pins make silent narrowing loud, they do not
   make the harness tamper-evident; item 1 is the same defect seen from the attacker's side.
   *minimum change.* the digest line above, plus keeping `Tools/test-release-gate.sha256` updated in
   the same commit as the harness (a reviewable, one-line diff per harness change).
3. **No CI-side assertion of the gate body digest.**
   *reason.* the harness prints
   `release gate body digest: sha256:8cb906b470f300f95a8e9d0583a38602c142e9259a56a507285663c3f1163da3`
   — the digest of the comment-stripped extracted body (`:1307`, `:1308`) — as information and
   compares it to nothing. `:1297-:1306` gives the reason it is deliberately not asserted inside this
   file: a copy of a value that must be recomputed on every legitimate gate edit would live inside
   the file it guards and block its own gate, so the assertion belongs in `ci.yml`, which is frozen.
   *observed consequence.* `n-y03-coord5` printed
   `sha256:80d8126be359e55c0f53df6cbfac46e3c9a091cce916a8031322156d42d4e638` for a body that row had
   edited, and nothing fired on the digest; the row died on the executed-gate tally instead.
   *minimum change.* the one-line `ci.yml` follow-up `:1299`, `:1300` already sketches
   (`grep -qxF 'release gate body digest: sha256:<hex>' "$RUNNER_TEMP/conformance.log"`), or a
   tracked `Tools/release-gate-body.sha256` produced by the harness and verified by the workflow.
   Both touch `ci.yml` or `release.yml` ⇒ **BLOCKED**.
4. **The `comb-y03-ladder` route: literal-preserving multi-edit bypass.**
   *reason.* no single-file check can bound the number of coordinated edits; the honest statement is
   a floor, not a closure. *measured at the round-8 head.* the round-7 four-edit ladder is RED-NAMED
   (`err=1142B`, `… must contain [if [ "$ok_names" != "$FIXTURE_NAMES" ]; then]`), the five-edit
   `n-y03-coord5` reaches a verdict but never the literal (15 `ok`, 2 `BAD`, `ci_lit=NO`), and every
   deeper shape I built had to either touch a pinned value (named), drop a `BAD` line (named), or
   keep an `ok` line the executed gate no longer earns (fixture census mismatch, named).
   *minimum change.* items 1-3 together: an external digest witness removes the premise that the
   attacker's edits stay self-consistent.
5. **Unchanged from round 7 and not addressed here:** the parse-error shape that exits `0` printing
   nothing (hole 2 at `:2122-2126`) is still covered only by `ci.yml:126`, and dead-counter
   invisibility on a clean tree (hole 3) is unchanged. Both are listed so a reader of §7 does not
   infer that round 8 retired them.

### 8. NOT VERIFIED (local evidence only)

* Hosted GitHub Actions semantics for every shape above: whether the Actions parser binds quoted keys, `? key`, `<<:` merge keys, `on.push.tags: '*'` and the injected `defaults:` / `env:` / `continue-on-error:` forms the way PyYAML 6.0.2, ruby Psych 3.1.0 and the harness's own awk scanner do. No workflow was pushed, dispatched or run; no CI result was read.
* GNU `sha256sum --strict` behaviour on `ubuntu-24.04`, and therefore the gate's real verdict on a runner.
* Live release behaviour end to end: `gh release create` was never invoked by anything in this round, and the Publish-body assertion is a text reading of the frozen file, not an execution.
* Live 17-fixture execution **in CI**: the harness ran on this host under `/bin/bash` 3.2.57 with BSD `awk`/`sed`/`grep`. GNU awk and bash 4+ are NOT VERIFIED; no `mapfile`, no associative array, no `[[ -v ]]`, and no GNU-only flag is used anywhere in the file.
* Signing, notarisation, packaged update acceptance, and the app's runtime behaviour: untouched by this round and out of scope.
* Whether the shipped `artifacts/` produced by a real release run would satisfy the gate: the probe seeds hand-written payloads and manifests, so it proves the *discrimination logic*, not the build's output set.
* Whether a failing CI run prevents a `v*` tag from being cut and `release.yml` from running. The shield executes only in `ci.yml:118-126`; `release.yml` never calls `Tools/test-release-gate.sh`, and the gate step it does run (`:195`) is the code under protection, not its witness. Branch protection and required-check settings live in repository configuration outside these files and were not read.

### 9. Trust boundary, restated because round 8 does not move it

This harness proves the internal consistency of the `artifacts/` directory that the same job
produced, under a workflow shape that it reads from a file it is also trusting. It has no key, no
signature, and no independent view of the artifact store, so it authenticates nothing: a gate that
is satisfied by files its own job wrote seconds earlier is a self-check, not an attestation. An
attacker who can rewrite `Tools/test-release-gate.sh` can already rewrite the code that runs before
it, and the boundary `Docs/RELEASING.md` §6.1 drew in round 6 still holds. What the pins buy is narrower and still worth
having: they convert a *silent* narrowing — a guard deleted, a value widened, a refusal softened to
a warning — into a loud, named failure for the honest maintainer and the reviewing teammate, and
they raise the coordinated-edit floor measured above. They do not make the release tamper-evident,
and no reading of this section should be described as closing that class.

### 10. What this addendum does not claim

It is local evidence only, produced in `/private/tmp/rs-246-remed-r8` and `/private/tmp/rs-246-bat`
from a read-only copy of the base tree; the owner's checkout was not written to, and no credential,
keychain or SecurityAgent state was touched. `sec-hygiene-remed-r8` is unpushed, un-PR'd, untagged,
unmerged and unpublished; no signature or notarisation request was made. `release.yml` and `ci.yml`
are byte-identical to the base head at every frozen blob listed in Provenance. The harness still
executes exactly 17 fixtures and prints `release gate fixtures: PASS (17 runs, 0 bad)`, and it gained
no runtime dependency. This round changes no release verdict: 2.0.0 remains unreleased and the
release-readiness statement in `Docs/RELEASING.md` §6.1 is unchanged.

---

## Release-gate self-protection (SEC-HYGIENE round 9) — dated addendum, 2026-11-29

Append-only. Nothing above is deleted or re-worded: round 7's green-row table (`:2101-2111`), round
7's registered holes (`:2113-2131`), round 8's §6 green table (`:2366-2370`) and round 8's §7 residual
list (`:2372-2426`) stay exactly as their authors wrote them, because each was a true statement about
the file as that round wrote it. §1 records, from **my own** re-measurement of the round-8 blob, which
of those sentences were wider than the code.

### Provenance

* base: branch `sec-hygiene-remed-r8` @ `66350f06ac5e6d399d6781ba044ee4feee0bd1fd`, tree
  `a10fad3c1aec587cb47b45eb6c22b11880c72f1e`. Its `Tools/test-release-gate.sh` is blob
  `cff77defa7534bb35f64dd54dd2c0d8e1845adda`, sha256 `eb1f844752775cbccecc01e425327b88db2f93042848777422fb87d926265a04`,
  1647 lines, 151 `# @pin` rows, `SELF_CENSUS_ROWS_PIN="151"`.
* round-9 work: branch `sec-hygiene-remed-r9`, worktree `/private/tmp/rs-256-remed-r9`, three ordinary
  commits — no amend, no rebase, no force, nothing pushed:

  | commit | parent | content | harness sha256 after |
  | --- | --- | --- | --- |
  | `a245892b8cf5f29450990e1ef113a943eacb5350` | `66350f06ac5e6d399d6781ba044ee4feee0bd1fd` | R9-1 only | `33d4ccab772d427151928177241e76dd915a4249d66b1fea57ce4ce269fe7f71` |
  | `21d7a727f0dc470693bb8e18027fb3c95bc01113` | `a245892b8cf5f29450990e1ef113a943eacb5350` | R9-2 (27 rows) + R9-3 (second reader), one commit so row / `want` / total moved together | `ac56e7dd19a8dcfbcd0cf9ef0d9673d51ed1a36235ad86f9458ef9351d9690c1` |
  | this addendum | `21d7a727f0dc470693bb8e18027fb3c95bc01113` | `Docs/` only | unchanged |

* head harness (`git rev-parse HEAD:Tools/test-release-gate.sh` = `fe65dffc15561c4ae99522b72df4a117e0160db8`):
  1718 lines, 178 `# @pin` rows, `SELF_CENSUS_ROWS_PIN="178"` at `:182` and its own self-pin row at
  `:234`. Witness corpus: 936 lines — 943 non-comment, non-blank lines less the 7 that carry the
  `# WITNESS-LOCAL` sentinel, which the rule excludes deliberately (§5b).
* files changed by round 9: `Tools/test-release-gate.sh` (the two code commits) and `Docs/CI_GATES.md`,
  `Docs/RELEASING.md` (this addendum). Nothing else; no fixture, no workflow, no Swift, no `Tests/run.sh`
  change.
* frozen and unchanged at the round-9 head, re-proven with `git rev-parse HEAD:<path>`: `ci.yml`
  `ab5080d1aa3ccd47b1087faf63e00cb3ba485176`, `release.yml` `3a74d70973469896f1f8e34ac6a7be7aa73a8f74`,
  `Tests/run.sh` `09cd89cc4faaf63c63deb28b959aa4353da5bd2c`, `Tests/UpdateNetworkTests.swift`
  `65e9c3bc173893021b109acf03682fe8eb1cc0a8`, `Sources/RetouchStudio/Core/UpdateVerification.swift`
  `b624530c23da82d9e36f7df76b6528a6b9b877d9`.
* baseline reproduced unchanged at **four** stages — before any edit, after R9-1, after R9-2/R9-3, and
  after this addendum — each time on a fresh `git archive` copy, never in the worktree: `rc 0`,
  17 `^ok  `, 0 `^BAD `, 20 stdout lines, **0 stderr bytes**, the literal
  `release gate fixtures: PASS (17 runs, 0 bad)`, full-stdout sha256
  `1eeb78647bbdf5218e8d71b5c64ddf80d07bcdfe2a38cbaba5e78cc8692ae8e2`, and the unchanged informational
  lines `release gate body digest: sha256:8cb906b470f300f95a8e9d0583a38602c142e9259a56a507285663c3f1163da3`
  and `release gate body note (informational, not asserted): code_lines=69 raw_lines=175`. The pre-edit
  evidence is `/private/tmp/rs-256-bat/logs/baseline9.out` (sha256 `1eeb78647bbd…`, i.e. the whole
  20-line stream is the certified object) with `baseline9.err` at 0 bytes
  (`e3b0c442…`); drivers `/private/tmp/rs-256-bin/r9-baseline.sh` sha256 `be60a77d0285…` and
  `/private/tmp/rs-256-bin/r9-verify.sh` sha256 `9bd38ad60e65…`. Because the full stdout stream hashes
  identically at every stage, release behaviour is bit-identical, not merely "equivalent".

### 1. Corrections to earlier sentences in this file

Each correction quotes the sentence it bounds, gives the line it sits at, and states what I measured.
None of them deletes the original sentence: it was correct about the file its author tested.

1. **`:1803-1805` "the measured floor is four coordinated edits" and `:2115-2121` hole 1, "14 distinct
   edits" — the floor for the *census-integrity* class was one edit, not fourteen.** At the round-8 blob
   `eb1f8447…` a **single** line rewrite — `if (c != want[i] + 0) {` → `if (0) {` at base `:344` — printed
   `release gate fixtures: PASS (17 runs, 0 bad)` with `rc 0`, 17 `ok`, 0 `BAD`, 0 stderr bytes. Row
   `b-m-compare0` of `/private/tmp/rs-256-bat/logs/before/before.tsv`. Two more single-line neuters
   certified the same way: the total guard at `:339` (`b-m-totguard`) and the scanner's verdict emission
   at `:344`'s neighbour `if (!bad) printf "VERDICT\tok\n"` (`b-m-verdictemit`), and so did deleting the
   whole-workflow bad-verdict tail (`b-n-wf1036-del`, `b-n-wf1036-swap`) and hard-coding the gate-exit
   measurement (`b-n-1165-hardcode`). The "fourteen"/"four" figures were floors over the *specific
   ladders their authors built*, not over the edit space; the honest statement for the round-8 head is
   **one coordinated edit for the census itself, one for the workflow-census verdict tail, one for the
   gate-exit measurement**. At the round-9 head all seven are refused by name (§3).
2. **`:2366-2370` (round-8 §6, "rows that stay green at this head") listed three rows; a systematic
   sweep found 76.** That table enumerated the author's own row set. Commenting out **one line at a
   time** across the band `:85-:619` of `eb1f8447…` (229 code lines: the constants, the census total
   guard, the scanner, and the R7 step-selection / R8-2 structural awk programs) gives **76
   `GREEN+LITERAL`, 28 red-verdict-or-no-literal, 125 `REFUSED`** — `/private/tmp/rs-256-bat/logs/base/sweep.tsv`
   sha256 `456bc4b2b784…`, driver `/private/tmp/rs-256-bin/r9-sweep.sh` sha256 `d9ea84abc989…` with
   `/private/tmp/rs-256-bin/r9-mutate.py` sha256 `277d37ec37ea…`. The 28 "red" rows are not detections:
   they are `rc 0` runs that print no literal, which `ci.yml:126` catches one layer up. So the round-8
   claim "the deletion family gives N refusals" bounded nothing, and the three-row table under-reported
   the decorative surface by a factor of 25 in the one band where the shield polices itself.
3. **The `cr-m1-publishblock` citation in commit `a245892b` is wrong about its source, and is corrected
   here rather than by amendment.** That message attributes the M1 comment-laundering rows to
   `/private/tmp/rs-246-bat/logs/r8-final.tsv`. Neither row name exists there, nor anywhere under
   `/private/tmp/rs-246-bin` or `/private/tmp/rs-246-bat` (checked with bounded `grep -r` over those two
   trees; the names came from the round-9 briefing, and I quoted them as if I had read them in the
   artefact). The *shape* is real and I measured it myself: `b-m1-publishblock-comment` at the round-8
   head printed the literal with `rc 0` and 0 stderr bytes, and the same mutation at the round-9 head is
   refused with 3 584 stderr bytes naming `pub_body="$(awk -v h="$PUB_HDR"`. Rows
   `b-m1-publishblock-comment` / `m1-publishblock-comment` / `m1-publishblock-code` /
   `m1-publishblock+b-d27` in `before.tsv` and `battery.tsv`. Amendment was not available to me (the
   brief forbids history rewriting), so this dated entry is the correction.
4. **Two byte-count expectations in the round-9 briefing did not reproduce and are not claimed here.**
   The allow-list widening was expected at 456 B; my `a-e01` measures **555 B at both heads** (and
   `a-e01+b-d27` 927 B). `prose-quoted-guard` was expected to be refused at the round-8 head (229 B);
   under my shape — guard made unreachable **and** its pinned bytes kept live in an executable string —
   it was **already `GREEN+LITERAL` at the round-8 head** (`b-prose-quoted-guard`) and stays green at the
   round-9 head. It is therefore a pre-existing residual (§5d), not a round-9 regression, and not a
   refused row either. `probe-y03exit` (233 B) and `b-d27` (372 B) reproduced the briefed byte counts
   exactly at both heads.

### 2. What round 9 added, with anchors in `Tools/test-release-gate.sh` at `ac56e7dd…`

| item | mechanism | anchors | falsified by (measured at this head) |
| --- | --- | --- | --- |
| R9-1 | the witness corpus is now **code only**: a line whose first non-blank byte is `#` cannot satisfy a `# @pin` row, so the table certifies executable text | corpus rule `:337-341`, with the dated reason block above it | `m-corpusrevert` (restore the old `{ nf++; f[nf] = $0 }`): `REFUSED`, 202 B. `m1-publishblock-comment` (delete the Publish-body assertion block, re-satisfy its rows with `# census-witness: …` prose): `REFUSED`, 3 584 B. Count-neutrality was measured before adoption (`/private/tmp/rs-256-bin/r9-count.py` sha256 `22d48a94edac…` --audit): 151 rows, 1 497→962 lines, 0 rows whose `want` differs, 0 rows whose fragment sat in a comment |
| R9-2 | 27 rows pin the **enforcement decisions** the census could otherwise delete: the two `STATUS\tbad` tails, the two `STATUS\tok` emitters, the scanner's `if (!bad) printf "VERDICT\tok\n"` gate, the `bad = 1` / `werr(` / `err("release` / `return 1` / `exit 1; }` / `tally_bad "BAD ` families, both scanner `ERR` emitters, the `gate_exits` measurement and its inner scan, the notes/exit-policy counters, the Publish-body field read, the extraction-length guard, the `$CR_GUARD_MESSAGE` presence check, and both fixture-expectation assertions | rows `:208-361`, total `:182` + self-pin `:234`; candidates from `/private/tmp/rs-256-bin/r9-gap.py` sha256 `c55053e82063…`: 222 enforcement-shaped decision lines, 142 uncovered | `n-wf1036-del` 449 B, `n-wf1036-swap` 662 B, `n-1165-hardcode` 463 B, `m-verdictemit` 224 B, `m-totguard` 422 B — each naming the fragment it can no longer find |
| R9-3 | a **second reader**: six `grep -cF` fixed-string counts over the same corpus, for the counting loop, the comparison, the total guard, the corpus rule, the verdict emission and the pin rule, compared as a text string `"1 1 1 1 1 1"`; it runs unconditionally, after the census relay, and refuses in its own name | `xw_code=…` and the six `xw_*` lines (each ending in the `# WITNESS-LOCAL` sentinel so quoting a pattern does not inflate its own count), `XW_SEEN` / `XW_EXPECT_PIN` and the comparison, five rows for its own structure | `m-compare0` 422 B (`read 1 0 1 1 1 1`), `xw-cmp-blind` 225 B, `xw-block-del` 1 557 B, `xw-block-del+rows+total` 664 B |

The atomicity constraint held: row text, its `want`, and `SELF_CENSUS_ROWS_PIN` moved in the same
commit (`21d7a72…`), and no `want` was lowered and no row deleted to reach green — 151 rows went in,
178 came out, 28 added and 1 retotalled.

### 3. BEFORE → AFTER: same driver, same mutation, two harness blobs

19 mutations were replayed against the round-8 blob in `/private/tmp/rs-256-bat/logs/before/`
(`/private/tmp/rs-256-bin/r9-before.py` sha256 `41ec9838b89de5cbda3e5aac952cc01abcd2b67f53067244ad026e1dce89fb00`,
TSV sha256 `3c6e2bc8bd7aacaccbf8d939db460f08c40b33564aae065d878e5894abb66602`; it imports the mutation
helpers from the round-9 battery, so a row means the same operation in both legs) and against the round-9
blob in `/private/tmp/rs-256-bat/logs/battery/` (TSV sha256 recorded in §6). Only the harness under test
differs; `release.yml` is the same frozen blob in both trees. `errB` is stderr bytes; 0 with a literal
means "certified silently".

Dated note, 2026-11-29: this leg ran twice. Run 1 (TSV `aac67656081a…`, kept whole at
`/private/tmp/rs-256-bat/logs/before-run1/`) used a looser disposition rule than the battery: it called any
non-zero exit without the literal `REFUSED`. Run 2 uses the battery's exact ordered rules
(`/private/tmp/rs-256-bat/logs/before-run2-driver.log` `ab55e278895f…`), so `REFUSED` now means
specifically "the harness died before printing a verdict and wrote a refusal to stderr". Every metric column
of all 19 rows is byte-identical between the two runs, and so are the per-row `.out`/`.err` files; exactly
one label moved, `b-v6-chain`, from `REFUSED` to `RED-VERDICT`, because at round 8 that chain did reach the
fixture verdicts (15 `ok`, 2 `BAD`, 25 stdout lines, 0 stderr bytes) rather than refusing. Nothing else in
this section changed, and the corrected label is what the last table row now says.

| mutation (both legs) | round 8 `eb1f8447…` | round 9 `ac56e7dd…` |
| --- | --- | --- |
| pristine control | `GREEN+LITERAL`, errB 0 | `GREEN+LITERAL`, errB 0 |
| census comparison → `if (0) {` | **`GREEN+LITERAL`, errB 0** | `REFUSED`, errB 422 |
| census total guard neutered | **`GREEN+LITERAL`, errB 0** | `REFUSED`, errB 422 |
| scanner verdict emission made unconditional | **`GREEN+LITERAL`, errB 0** | `REFUSED`, errB 224 |
| workflow-census `STATUS\tbad` tail deleted | **`GREEN+LITERAL`, errB 0** | `REFUSED`, errB 449 |
| that tail rewritten to emit `ok` | **`GREEN+LITERAL`, errB 0** | `REFUSED`, errB 662 |
| `gate_exits` measurement replaced by `"8 0"` | **`GREEN+LITERAL`, errB 0** | `REFUSED`, errB 463 |
| Publish-body block deleted, rows re-satisfied by prose | **`GREEN+LITERAL`, errB 0** | `REFUSED`, errB 3 584 |
| Publish-body block deleted, rows re-satisfied by quoted code | `REFUSED`, errB 251 | `REFUSED`, errB 251 |
| counting loop deleted | `REFUSED`, errB 34 363 | `REFUSED`, errB 40 484 |
| pin-row matcher typo | `REFUSED`, errB 187 | `REFUSED`, errB 187 |
| class-slot refusal grep made unreachable | `REFUSED`, errB 232 | `REFUSED`, errB 232 |
| `release.yml:369` `exit 1` → `exit 0` | `REFUSED`, errB 233 | `REFUSED`, errB 233 |
| allow-list arm widened (`a-e01`) | `REFUSED`, errB 555 | `REFUSED`, errB 555 |
| publish command replaced by `:` (`b-d27`) | `REFUSED`, errB 372 | `REFUSED`, errB 372 |
| guard dead, fragment live as an executable string | `GREEN+LITERAL`, errB 0 | `GREEN+LITERAL`, errB 0 (residual, §5d) |
| bad-count gate dead + bytes re-quoted | `GREEN+LITERAL`, errB 0 | `GREEN+LITERAL`, errB 0 (residual, §5d) |
| the same, only the gate dead (`badgate-laundered-only`) | `GREEN+LITERAL`, errB 0 | `GREEN+LITERAL`, errB 0 (residual, §5d) |
| the 8-edit v6 chain | `RED-VERDICT`: rc 1, 15 `ok`, 2 `BAD`, 25 stdout lines, errB 0, literal **absent** | `REFUSED`, errB 422 (static, before any fixture runs) |

Seven shapes moved from silent certification to a named refusal; eight were already refused and are still
refused with the same or a longer stderr (the counting-loop row's refusal grew from 34 363 to 40 484 bytes
because R9-2 added rows for it to fail on); one shape that reached a verdict without the literal at round 8
is now refused statically, earlier; three pre-existing laundering residuals and the pristine control are
unchanged. Nothing that was refused at round 8 became green at round 9. The v6 row is the one briefing
expectation I must state against the brief: the chain was **not** green at either head — at round 8 it
reached a verdict and lost the literal, and at round 9 it is refused statically by the second reader, i.e.
earlier and with a sentence naming the rewrite. See §5c for what happens when the reader is blinded too.

### 4. The systematic single-line sweep, replayed after the change

229 candidates, one driver, text re-anchoring (the round-9 file moved every later line number).
TSV `/private/tmp/rs-256-bat/logs/delta/delta.tsv` sha256 `c1332db5e555…`, log
`driver.log` sha256 `9f3206e281ec…`, driver `/private/tmp/rs-256-bin/r9-delta.py` sha256
`62a009865803…`.

| before (round 8) | after (round 9) | rows |
| --- | --- | --- |
| `GREEN+LITERAL` | `REFUSED` | **22** |
| `GREEN+LITERAL` | `GREEN+LITERAL` | 34 |
| `GREEN+LITERAL` | not re-anchored | 20 |
| red / no-literal | `RC0-NO-LITERAL` | 21 |
| red / no-literal | not re-anchored | 7 |
| `REFUSED` | `REFUSED` | 94 |
| `REFUSED` | not re-anchored | 31 |

"not re-anchored" = `SKIP-AMBIGUOUS`: the original line text now occurs more than once among
non-`# @pin`, non-sentinel lines (my 27 rows quote fragments and the second reader quotes six more),
so the driver refused to guess which occurrence the old row meant. 58 of 229 rows are in that bucket and
are counted **neither** as an improvement **nor** as a regression. That ambiguity is itself a side
effect of R9-3 and is why every row in this battery is anchored by text rather than by number.

Two honest readings of the 34 still-green single-line deletions:

* most are inert on a clean tree, not on a failing one. `del-96`, `del-97`, `del-98` sit on the
  `sha256sum` discovery ladder, which never runs when `command -v sha256sum` succeeds — green here
  means green **on this host**. `del-340`, `del-357`, `del-360` are the self-census `ERR` emitter, its
  relay print, and `self_certified=no`: deleting an error path cannot show on a tree that raises no
  error, the same asymmetry round 8 recorded for the dead counters (`:2108`, `:2127-2128`). I tested
  that combination rather than asserting it: each of those three rows re-run **together with** a real
  sabotage (`release.yml:369` `exit 1` → `exit 0`) — `del340-plus-flip`, `del357-plus-flip`,
  `del360-plus-flip` in `battery.tsv`. All three: `rc 1`, 0 stdout lines, 233 stderr bytes, naming
  `gate body refusal census: the extracted gate carries 7 fatal exit-one statements, the pinned count is
  8, so some refusal no longer stops the release and a fixture that only checks the exit status cannot
  tell a refusal from a warning`. The neutered emitters never get the chance to stay silent because the
  refusal happens one check earlier, and it happens whether or not the emitter still exists.
* the rest are inside awk programs whose per-line deletion either cannot be reached or is compensated
  by a sibling check: `del-85` (`set -euo pipefail`), `del-90`, `del-91`, `del-103` (the `WORK` trap),
  `del-407`-`del-424` (the R7 step-selection probes for `if:` / `continue-on-error:` / `env:` /
  `shell:` / `run:`), `del-471`, `del-545`-`del-558` (the R8-2 key-set differ and its message),
  `del-566`-`del-618` (the structural scanner's field handling). Deleting one probe line narrows what
  the census *notices*, and the residual that survives is the same class round 8 registered as
  "decorative within this file" — no route from these 34 rows to a published artefact was shown, and
  none is claimed. The list of row names is in `delta.tsv` (`$11 == "GREEN+LITERAL"`).

### 5. Trust limits, extended — the four things round 9 does not fix

**(a) Comment-corpus laundering — closed by R9-1, and bounded.** Round 8 built its witness corpus from
every non-`# @pin` line, so prose counted as a witness: `b-m1-publishblock-comment` deleted an
assertion block and appended `# census-witness: <fragment>` lines, and the file certified itself. The
corpus is now code-only and that shape is refused by name (`m1-publishblock-comment`, 3 584 B), as is
reverting the rule (`m-corpusrevert`, 202 B). *Bound:* what R9-1 closes is laundering into **comments**.
It does not close laundering into **inert executable statements** — see (d).

**(b) The census cannot audit its own reading — partially closed, with a named residual.** A text census
is self-referential: the scanner that counts fragments is itself a countable fragment, so rewriting its
comparison (`:344`) or its total guard (`:339`) made the table certify its own deletion — measured green
at round 8 (`b-m-compare0`, `b-m-totguard`). R9-3 adds a reader in a language the census does not police
(six `grep -cF` fixed strings over the same corpus, compared as text, run unconditionally). It works:
`m-compare0` now refuses with `six fixed-string greps over the executable lines of this file read
1 0 1 1 1 1 where the pinned reading is 1 1 1 1 1 1`, and `xw-cmp-blind` (blinding only the second
reader) refuses with 225 B. *Residual, measured:* the coordinated row **`xw-coordinated`** — delete the
witness block, delete the five rows that describe it, retotal the table, and delete every other row that
disagrees — stays `GREEN+LITERAL` with `rc 0` and 0 stderr bytes. A reader that is described only by
itself can be removed together with its description; nothing inside the file can see that, and this
round does not pretend otherwise. `xw-block-del` (block gone, rows left) and `xw-block-del+rows+total`
(block and its rows gone, total fixed) both refuse, which is what bounds the class to *coordinated*
edits.

**(c) The 8-edit v6 chain — outcome recorded, and it is not what the briefing predicted.** The chain is
`Tools/test-release-gate.sh` `:344`, `:1165`, `:1579`, `:1590`, `:1595`, `:1600`, `:1605` plus
`release.yml:369`. At the round-9 head it is **`REFUSED`, 422 B, before a single fixture runs** — the
second reader names the comparison rewrite (`v6-chain`). Blinding the reader as well (`v6-chain+blind-xw`)
degrades it to a verdict that never prints the literal: `rc 1`, 15 `ok`, 2 `BAD`, 25 stdout lines, 0
stderr bytes, `release gate fixtures: FAIL (bad tally disagrees: counter=2 marker=0 captured-stream=2)`
with `BAD extra-unlisted-payload (7 payload class(es) run, accepted-stray.bin …)` and
`BAD dotfile-payload: rc=0 expected nonzero`. Making the table fully self-consistent as well
(`v6-consistent`) gives the identical outcome. So the brief's expectation "it is expected to stay green"
does **not** hold on this head: at neither head did this chain print the certified literal, and round 9
moved it from "caught dynamically, after seven fixtures have already been declared ok" to "caught
statically, by name". What remains true is the shape one level out: `v6-laundered` and
`v6-laundered+rows` exit `0` printing **nothing** (78 stderr bytes, `syntax error near unexpected token
'('`) — they print no literal, so `ci.yml:123-126`, which asserts the literal in a *separate* step from
the run step, still fails. That is a reading of the frozen workflow, not observed runner behaviour.

**(d) A residual class round 9 does not close, discovered while building it: byte laundering into inert
executable statements.** The census asks whether a fragment appears N times; it does not ask whether the
appearance is reachable. So a guard can be made unreachable while its exact bytes stay live in a
statement that does nothing — `  : "<fragment>"` or `printf '%s\n' '<fragment>' >/dev/null`. Measured at
the round-9 head: `prose-quoted-guard`, `badgate-laundered`, `badgate-laundered-only` all stay
`GREEN+LITERAL` with `rc 0` and 0 stderr bytes. Per §1.4 this is **not** new: `b-prose-quoted-guard` and
`b-badgate-laundered` were already green at the round-8 head, and R9-1 (code-only corpus) neither opened
nor closed it — the laundering target moved from comments to quoted code because quoting in code changes
counts, which is why `m1-publishblock-code` refuses (251 B) while `m1-publishblock-comment` gets caught
only by R9-1's rule. *Minimum change, deliberately deferred:* make the witness patterns
indentation-exact (include the leading whitespace in the `-F` string, so a fragment parked at column 0
inside a `:` argument no longer matches) and anchor the census fragments with a leading `^`-equivalent.
That is not a small edit: it changes the matching semantics of all 178 rows, so every `want` must be
re-measured against both corpora before any row moves, in one commit, with the total. Doing it as a
side effect of this round would have meant shipping a table whose numbers I had not verified, which is
the failure mode the whole exercise is about.

**(e) The only real closure of the coordinated class remains BLOCKED.** A witness *outside* this file:
commit a tracked digest `Tools/test-release-gate.sha256` and add to the `ci.yml` gate step
`sha256sum -c --strict Tools/test-release-gate.sha256`, plus the one-line follow-up that asserts the
already-printed `release gate body digest: sha256:8cb906b4…` against a value stored in `ci.yml` rather
than in the file it guards. Both were prepared and are **not applied**: `ci.yml` is byte-locked this
round (blob `ab5080d1…`) and any push needs the owner's credentials, which are out of bounds for every
member of this team. Until that lands, the shield's strongest claim is the narrow one in §7: **22**
previously-silent single-line deletions and **7** previously-silent decision neuters now name
themselves, and a coordinated edit still needs external witness to be detected.

**(f) Unchanged from rounds 7 and 8, and not addressed here:** the parse-error-exits-0 shape (round-7
hole 2 at `:2122-2126`), dead-counter invisibility on a clean tree (hole 3), `needs:` as a guard rather
than a lock (hole 4), and the fact that `release.yml` never calls this harness — the shield runs only in
`ci.yml:118-126`, and the gate step `release.yml:195` is the code under protection, not its witness.

### 6. Evidence index and reproduction

| artefact | sha256 | what it is |
| --- | --- | --- |
| `/private/tmp/rs-256-bin/r9-baseline.sh` | `be60a77d0285de9613f36940055c027142a0d1d13e72dc4831384ae1f18912fe` | pre-flight: extracts the base head with `git archive`, runs it, prints the §6.1 metric set |
| `/private/tmp/rs-256-bat/logs/baseline9.out` / `.err` | `1eeb78647bbdf5218e8d71b5c64ddf80d07bcdfe2a38cbaba5e78cc8692ae8e2` / `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` (0 bytes) | the pre-edit baseline stream |
| `/private/tmp/rs-256-bin/r9-verify.sh` | `9bd38ad60e65450aaffe6939195ee294aefba4e6f5bbaa3b931985e4217f73e7` | installs a candidate harness into a fresh archive and re-measures the same set |
| `/private/tmp/rs-256-bin/r9-sweep.sh`, `r9-mutate.py` | `d9ea84abc989fa46ff5f0227e9d4da4454a8e682af3a5defa81975f459e4b3d5`, `277d37ec37ea4c6df10222d052f5c310b5291b0563940012554ee4c459e12611` | the 229-row single-line comment-out sweep |
| `/private/tmp/rs-256-bat/logs/base/sweep.tsv` | `456bc4b2b784f65b2a5768f62fed368d2d0c3e7e573489f382bf4570dbb78393` | BEFORE sweep, harness `eb1f8447…` |
| `/private/tmp/rs-256-bin/r9-delta.py` + `logs/delta/delta.tsv`, `driver.log` | `62a009865803dfe217977e21201d4ac7d1dd5c71df5d593726245b44f1fbf3e5`, `c1332db5e5559cb54771093f04fdfcce8f479a441ad560799552bd062ad7fe79`, `9f3206e281ec343d76ed3c1bc4340e1ea6c47d0687ce07a1a88f799696d91bc0` | AFTER replay of the same 229 rows on `ac56e7dd…` |
| `/private/tmp/rs-256-bin/r9-before.py` + `logs/before/before.tsv` | `41ec9838b89de5cbda3e5aac952cc01abcd2b67f53067244ad026e1dce89fb00`, `3c6e2bc8bd7aacaccbf8d939db460f08c40b33564aae065d878e5894abb66602` | 19 named mutations against the round-8 blob (it asserts the base blob digest before running). Run 1 of the same leg is preserved unchanged at `logs/before-run1/` (TSV `aac67656081a9eb8849362c561b6900329442d390a680885296e54fa0da55d70`); the run-2 console log is `logs/before-run2-driver.log` `ab55e278895f0ddd1733ae8f63c2e6eb0b98585603bd6fdeed733e9adeee2476`. Metrics are identical between runs; §3 explains the single label that moved |
| `/private/tmp/rs-256-bin/r9-battery.py` | `472a1e87a08c200a8ee24ae3bf75c6f5f70c4bf0fe93802536acc27c50927c28` | the round-9 battery driver (43 rows) |
| `/private/tmp/rs-256-bat/logs/battery/battery.tsv`, `driver.log` | `564a8cede4534f3d4a96e628d7f06074fba2c00267af2c9a92714e6dfd4f32cf`, `8f9599233a0f0578974fc945ff69e494b95d326b1b1b1823ae29add07252d500` | 43 named mutations against the round-9 blob: 31 `REFUSED`, 6 `GREEN+LITERAL`, 3 `RED-VERDICT`, 3 `RC0-NO-LITERAL`, **0** `APPLY-FAIL`, plus per-row `.out` / `.err` / `.apply.log` |
| `/private/tmp/rs-256-bin/r9-gap.py`, `r9-count.py` | `c55053e82063abc43a1901620a33594765cbd232893f5fb5c9655a42480e2059`, `22d48a94edacbb7811f12bfd54f94603f456f6ee8697998f82d59d32a8da8842` | coverage gap survey and per-fragment `want` measurement used to admit R9-2 rows |

Dated correction, 2026-11-29 (same round): this table first printed
`01ff6cb91dc3b0e891551d4a283635f5837c98471e0e7aaf751ca4662b973c5f` for the battery `driver.log`. That
digest belonged to the run before `r_laundered_arm` was rewritten: my first version of that row only
duplicated `r_laundered_y03` and never widened the allow-list, so it proved nothing about the arm and I
replaced it, adding the three `del*-plus-flip` rows with it, then re-ran the whole battery. The re-run is
the table cited above (`564a8ced…` / `8f959923…`), and both the rewritten arm row and the three combination
rows are in it. The digest is corrected here rather than left as a footnote because an unusable digest in an
evidence index is itself a defect; nothing about a row's outcome changed between the two runs other than the
arm row's meaning, and the earlier run's artifacts are not cited anywhere in this addendum.

Every row in every table records `apply_rc` separately from `harness_rc`; stdout and stderr were
captured to separate files and no battery was ever piped through `tail`. A row that could not be applied
is labelled `APPLY-FAIL` and never counted as a rejection — both legs ran with **0** apply-fails.

### 7. NOT VERIFIED, and what this addendum does not claim

* **Nothing ran on a runner.** No workflow was pushed, dispatched or read; no CI result is cited here.
  Whether GitHub Actions' parser and `ubuntu-24.04`'s GNU `awk`, GNU `grep`, bash 5 and `sha256sum
  --strict` behave as BSD `awk` 20200816, BSD `grep` 2.6.0-FreeBSD and `/bin/bash` 3.2.57(1)-release did
  in these runs is **NOT VERIFIED**. Everything above is local behaviour on macOS 27.2 arm64. The harness
  still uses no `mapfile`, no associative array, no `[[ -v ]]` and no GNU-only flag.
* **Release behaviour is unchanged; release *correctness* is not asserted.** The 17 fixtures, the
  certified literal and the gate-body digest are bit-identical to the base head, and `gh` was never
  invoked. That proves I did not break anything; it does not prove the gate is right.
* The `xw-coordinated` row (§5b) and the three laundering rows (§5d) are the shapes I know stay green at
  this head. I did not build a *complete* enumeration of the coordinated space; the honest bound is
  "these are the ones I could construct and run".
* 58 of the 229 sweep rows were not replayed (§4) and the sweep band was `:85-:619`, not the whole file:
  no claim is made about single-line deletions outside that band at either head.
* Live app, packaged update acceptance, signing, notarisation, Windows and the Swift suites: untouched by
  this round and out of scope.
* `sec-hygiene-remed-r9` is **unpushed, un-PR'd, unmerged, untagged, unpublished**; the owner's checkout
  `/Users/roham/RetouchStudio` was never written to (no stage, reset, clean, stash, commit, switch or
  delete there), no keychain, credential helper, token or SecurityAgent state was touched, no GUI app was
  launched, and nothing was downloaded. The 2.0.0 release-readiness statement in `Docs/RELEASING.md`
  §6.1 is unchanged by this round.

---

## CI enforcement outside the harness (SEC-HYGIENE round 10) — dated addendum, 2026-11-29

Round-10 brief: *"Close the gap between 'the gate refuses' and 'CI would notice'."* Rounds 7-9 made
`Tools/test-release-gate.sh` refuse loudly when its own logic is sabotaged, but every one of those
refusals is only worth what `ci.yml` makes it worth, and nothing in this repository had ever read
`ci.yml`. This round adds the reader. Scope discipline stayed: `ci.yml` and `release.yml` are
byte-identical to the required heads at every commit below, release behaviour is unchanged, and the
owner's checkout was not written to.

### Provenance (all measured on this host, macOS 27.2 arm64, `/bin/bash` 3.2.57(1)-release, BSD awk 20200816, BSD grep 2.6.0-FreeBSD, `/sbin/sha256sum` = "sha256sum (Darwin) 1.0")

| artefact | value |
| --- | --- |
| branch / base | `sec-hygiene-remed-r10` from accepted round-9 head `b7fd2f421fc63141b58c7c0441c380a317920179` |
| worktree | `/private/tmp/rs-256-remed-r10` (linked worktree of `/private/tmp/rs-203-docs`; never the owner's checkout) |
| `.github/workflows/ci.yml` | blob `ab5080d1aa3ccd47b1087faf63e00cb3ba485176`, sha256 `537eabbc16c620789351f3bba85800e3ed0f56e07d9a5fa23c192d7d01cc88a3`, 615 lines — verified byte-identical before and after every battery row |
| `.github/workflows/release.yml` | blob `3a74d70973469896f1f8e34ac6a7be7aa73a8f74`, sha256 `fca820ca2241a9374cff70db105a0c70472984ba82d2ca3bb842828466fed344`, 387 lines — untouched |
| harness at base | sha256 `ac56e7dd19a8dcfbcd0cf9ef0d9673d51ed1a36235ad86f9458ef9351d9690c1`, 1718 lines, 178 `# @pin` rows — identical to the accepted head, verified before editing |
| harness after M1 | sha256 `04758c4520270bddddc74366ccdb5f916f747c16dcc422be8815f95ac7487beb`, 1887 lines, 200 `# @pin` rows |
| gate body digest | `sha256:8cb906b470f300f95a8e9d0583a38602c142e9259a56a507285663c3f1163da3` — unchanged, re-printed by every run below |
| gate body note | `code_lines=69 raw_lines=175` — unchanged |
| fixture stream | 17 `ok` lines, same names, same order — byte-identical |
| baseline stdout | round 9 `1eeb78647bbdf5218e8d71b5c64ddf80d07bcdfe2a38cbaba5e78cc8692ae8e2` → round 10 `4a591e5eeccde2d7c28b32b4766d40c6ab83184cd2965db9f19fd69f85730704`; `diff` between them is exactly the 7 inventory lines inserted at the head, nothing else |
| baseline stderr | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` (empty) at both heads |
| M1 driver / matrix | `/private/tmp/rs-256-bin/r10-invmut.py` sha256 `52fa9d26f6f335da9883989451f118171f8b9c8b0bc8cd54e9b3f77d7dfc6b70`; `matrix-m1.tsv` `b2c6124b05dc4887f0d3b4699b8c4b2c6f9f93e5de78d822ca412db9ba0513bc`; `driver.log` `2e427d84d062f3af4f98b18b6e3573ab163f9467b2a93ccf0ebd3e8a4f04b53b` |
| python first pass (superseded) | `/private/tmp/rs-256-bin/r10-inventory.py` → `logs/r10/inventory.tsv` `f11a03d65c42d4044ad48cec4bec5c555d61f14d460ac39183b7e75427eff4b6`; kept as evidence of the first reading, not as the enforced one (§1.2) |

### 1. M1 — what `ci.yml` enforces today, measured

#### 1.1 The three briefing claims, checked instead of repeated

| claim | verdict | evidence |
| --- | --- | --- |
| "there is no job named `Analyze` in the required workflow" | **TRUE** | `/usr/bin/grep -rn 'Analyze' .github/` returns nothing (exit 1) across `ci.yml`, `release.yml`, `m3-packaged-acceptance.yml`. The seven `ci.yml` jobs and their display names are `studioscore-boundary`/"StudioCore Boundary" (`:29`/`:30`), `platform-conformance`/"Platform-neutral Conformance" (`:64`/`:65`), `macos-integration`/"macOS Integration" (`:145`/`:146`), `worker-lock-closure`/"Worker Lock Closure" (`:275`/`:276`), `worker-payload-bundle`/"Worker Payload Bundle" (`:354`/`:355`), `windows-core`/"Windows StudioCore" (`:475`/`:476`), `windows-app`/"Windows App" (`:542`/`:543`). The job the brief calls `Analyze` is `platform-conformance`; the job it calls "macOS App" is `macos-integration` — `ci.yml` has no macOS *App* build job, the app-build jobs (`macos-arm64`, `macos-x86_64`, `release`) are in `release.yml`. Census rows below use the real keys. |
| "no dispatch is possible without a push because `ci.yml:10-18` has no `workflow_dispatch`" | **FALSE as stated** | `ci.yml:19` is `  workflow_dispatch:`, inside the same `on:` block that starts at `:3`. The quoted range `:10-18` is the `push:` subtree only. Manual dispatch is therefore possible on the frozen workflow, and a dispatch does run the seven jobs. What the range does prove is a different thing and is worth keeping: `push:` lists `v1-macos-delivery`, `m5-cross-platform-core`, `'ci/**'` and **deliberately omits `main`** (comment at `:11-14`), so pushing `main` starts no CI run at all; and `pull_request.branches` at `:9` is `[main, develop, 'w5-**']`, which filters the PR **base**, so a PR whose base is some other branch runs nothing. Whether GitHub treats these contexts as *required* for merge is server state this round cannot read: **NOT VERIFIED**. |
| "which steps currently assert a literal from the harness, and does any of them check the harness's exit code?" | **one asserts; and yes, the exit code does reach the job — but through a different step** | Exactly one step in the repository reads this harness's verdict: `ci.yml:123-126` `Assert the release gate verdict`, whose whole body is `grep -qxF 'release gate fixtures: PASS (17 runs, 0 bad)' "$RUNNER_TEMP/conformance.log"`. It cannot see the harness's status at all. The status is checked one step earlier: `:118-121` `Run release gate fixtures` sets `set -euo pipefail` at `:120` and only then pipes the script through `tee -a` at `:121`, so pipefail preserves the left-hand status and a non-zero harness exit fails that step. Both facts are now printed by the harness (`pipefail=yes`) and pinned; deleting either line is a named refusal (§1.6, rows m1, m2, m4, m16). |

#### 1.2 Method, and why the enforced reader is awk and not python

The classification the brief asks for is a *capability* question, not a topic question: if the check a
step is supposed to perform were broken or deleted, would this step fail? The harness applies exactly
five predicates, in this order, per step of `ci.yml`:

1. the step carries `uses:` → `NEUTRAL-action` (checkout, setup, upload — no release assertion);
2. otherwise, `runs` = its `run:` text matches `.\/(Tools|Tests)\/`, `python3`, `worker/tools`,
   `.ps1` or `git status`; `asserts` = its text matches `grep -q`, `-Pattern` or `verdict in @(`;
3. `runs && asserts` → `BOTH`; `runs` → `PROVES`; `asserts` alone → `ASSERTS`; neither →
   `NEUTRAL-info`.

`PROVES` is therefore a statement about the step *being able* to fail the job; it is not a statement
that the underlying script is correct. `ASSERTS` is the weak class: it can only notice a word, and a
deleted producer with a surviving grep is indistinguishable from a passing run. That asymmetry is the
reason this census is pinned: the harness now refuses if the mix moves.

The first pass was a python script (`r10-inventory.py`), and its numbers differed from the table below
on three steps (`:78` was mis-read because the pass ignored inline `run:` values; `PROVES`/`ASSERTS`
were split differently because it also treated `.sh`, `$(tr -d` and `$(sha256sum` as "runs repo code").
The enforced rule is the awk one, and the python artifact is kept only as evidence of how the rule was
arrived at — a maintainer comparing the two should expect the differences, not a mismatch to fix. The
round-10 M2 contract is written as a *second reader of the same bytes* against these pinned strings, so
the awk layer and the python layer have to agree before either is believed.

#### 1.3 The census, as the harness prints and pins it

`jobs=7 steps=56 PROVES=24 ASSERTS=6 BOTH=1 NEUTRAL-action=18 NEUTRAL-info=7`, plus
`job-continue-on-error=1` (`worker-payload-bundle` at `:358`) and six `if: failure()` upload steps.

| job | steps | PROVES | ASSERTS | BOTH | NEUTRAL-action | NEUTRAL-info |
| --- | --- | --- | --- | --- | --- | --- |
| `studioscore-boundary` | 5 | 1 | 1 | 0 | 2 | 1 |
| `platform-conformance` | 10 | 6 | 2 | 0 | 2 | 0 |
| `macos-integration` | 11 | 7 | 1 | 0 | 2 | 1 |
| `worker-lock-closure` | 6 | 0 | 0 | 1 | 3 | 2 |
| `worker-payload-bundle` | 9 | 7 | 0 | 0 | 1 | 1 |
| `windows-core` | 7 | 2 | 1 | 0 | 3 | 1 |
| `windows-app` | 8 | 1 | 1 | 0 | 5 | 1 |

#### 1.4 The two focal jobs, with file line numbers

| `ci.yml` line | step | class | note |
| --- | --- | --- | --- |
| 69 | Check out | NEUTRAL-action | `actions/checkout@v7` |
| 72 | Record toolchain | PROVES | `:75` asserts `sys.version_info >= (3, 10)` — the interpreter gate round-10 M2 depends on |
| 78 | Assert the macOS and Windows version sources agree | PROVES | `run: ./Tools/check-versions.sh`, inline, no pipe |
| 88 | Assert the licence records match the worker table | PROVES | `--check` plus two regenerations and a digest comparison (`:92-98`) |
| 100 | Run conformance gate | PROVES | pipefail + `tee` |
| 105 | Assert the conformance verdicts | ASSERTS | two `grep -qx` literals |
| **118** | **Run release gate fixtures** | **PROVES** | **the only step that executes this harness; `:120` pipefail, `:121` `tee -a`** |
| **123** | **Assert the release gate verdict** | **ASSERTS** | **the only step that reads this harness's literal** |
| **128** | **Assert the golden corpus is unchanged** | **PROVES** | **`git status --porcelain` non-empty → exit 1; this is the anchor round-10 M3/M4 use** |
| 137 | Upload gate log | NEUTRAL-action | `if: failure()` |

| `ci.yml` line | step | class | note |
| --- | --- | --- | --- |
| 150 | Check out | NEUTRAL-action | |
| 153 | Record toolchain | NEUTRAL-info | no repo code, no literal |
| 160 | Run bundle notice and helper-runtime contract regressions | PROVES | |
| 168 | Run DMG sidecar regressions | PROVES | the shell-regression suite round 10 does not touch |
| 176 | Build the pinned source runtime | PROVES | |
| 186 | Create the hashed worker environment | PROVES | |
| 192 | Run the worker regressions | PROVES | |
| 197 | Run StudioCore gate | PROVES | |
| 202 | Run engine, model and runtime suites | PROVES | |
| 209 | Assert every suite reported a verdict | ASSERTS | 17 patterns, `NOT run` refuses |
| 244 | Upload suite log | NEUTRAL-action | `if: failure()` |

#### 1.5 What the harness now enforces about `ci.yml`

`Tools/test-release-gate.sh:462-590` (round-10 M1 block, banner at `:462`) reads `$ROOT/.github/workflows/ci.yml` and
refuses with `release gate shield ci inventory: ...` on stderr, exit 1, before any fixture runs, if:

* the file is unreadable (`:494-496`), which is the whole of the "not a checked fact" sentence;
* any of the 242 self-census rows moved (`CI_INV_PIN`, `CI_ANCHOR_PIN`, and the rows added this round;
  `SELF_CENSUS_ROWS_PIN` 178 → 200 at the M1 stage → **242** at this head, `:182` with its own row at `:234`,
  and the `  exit 1` fragment pin 29 → **31**);
* the step census disagrees with `CI_INV_PIN` (§1.3);
* the release-gate wiring disagrees with `CI_ANCHOR_PIN`: gate run step at 118, assert step at 123,
  golden step at 128, version step at 78, licence step at 88, and six properties — `pipefail=yes`,
  `coe=no`, `gate-if=none`, `golden-after-gate=yes`, `same-log=yes`, `assert-if=none`;
* the literal the workflow greps is not the literal this script prints. The string is read out of
  `ci.yml` by the inventory step and re-compared at `:1882-1886`, after `RUNS` and the bad marker
  exist, as text. That closes a hole the brief did not name: until now nothing anywhere compared
  `ci.yml:126`'s hand-written literal with this file's output format, so the two could drift apart in
  one ordinary commit and every check in both files would stay green.

The seven informational lines (`ci inventory: ...` ×6 plus `ANALYZE STEP INVENTORY: PASS`) are the
extended no-change baseline: they are the first 7 lines of `logs/r10/baseline10.out` (an M1-stage run, sha256
`4a591e5e…`), and `diff` against the round-9 baseline shows nothing else changed. That diff was re-measured
rather than assumed: `git archive b7fd2f421 Tools .github Docs` was extracted, the round-9 harness run inside
it, and its 20-line stdout (`logs/r10/round9-replay.out`, sha256 `1eeb78647bbdf5218e8d71b5c64ddf80d07bcdfe2a38cbaba5e78cc8692ae8e2`,
0 stderr bytes) is byte-identical to the baseline round 9 recorded in the Provenance block above. Against the
final green run (`logs/r10/run15.out`, sha256 `525da56b091d5826c5e9d7124995ba95c79bc622b49bf1165354dd5de7e401a4`,
32 lines, 0 stderr bytes) the whole round-10 delta is **12 added lines, 0 removed or reworded**: the 7 lines
above, 2 workflow-identity lines, 1 toolchain line, 1 per-rule cross-check line and `CI CONTRACT: PASS
(39 rules, 0 bad)`.

#### 1.6 M1 battery — 18 rows, every one editing only `ci.yml`, 0 APPLY-FAIL

| row | mutation | outcome | caught by |
| --- | --- | --- | --- |
| m0-pristine | none | GREEN (control) | — |
| m1-del-assert-step | delete `ci.yml:123-126` (the brief's first mutation) | REFUSED-named | `no step asserts the release-gate literal` |
| m2-del-run-step | delete `ci.yml:118-121` (the brief's second mutation) | REFUSED-named | `no step runs ./Tools/test-release-gate.sh` |
| m3-gate-coe | add step-level `continue-on-error: true` to the gate step | REFUSED-inventory | `coe=yes` + anchor lines moved |
| m4-gate-no-pipefail | delete `:120` | REFUSED-inventory | `pipefail=no` |
| m5-literal-drift | rewrite `:126` to grep `PASS (17 runs, 999 bad)` | REFUSED-literal | the new end-of-file literal comparison |
| m6-extra-step | add an informational step | REFUSED-inventory | census `steps=57` |
| m7-golden-before-gate | move the golden step above the gate step | REFUSED-inventory | `golden-after-gate=no` |
| m8-ci-file-deleted | remove `ci.yml` | REFUSED-inventory | `is not readable from the repository root` |
| m9-log-split | assert step greps `other.log` | REFUSED-inventory | `same-log=no` |
| m10-assert-noop | assert body → `:` | REFUSED-named | `no step asserts the release-gate literal` |
| m11-assert-commented | assert body → comment, line count identical | **GREEN** | nothing — §1.7 |
| m12-gate-output-discarded | `tee -a log` → `> /dev/null 2>&1` | REFUSED-inventory | `same-log=no` |
| m13-golden-step-deleted | delete `:128-135` | REFUSED-named | `no golden-corpus step` |
| m14-assert-inert-same-line | assert body → `: # grep -qxF '<LIT>' …` | **GREEN** | nothing — §1.7 |
| m15-gate-if-false-no-shift | `:120` → `        if: false` (round 6's release.yml attack, line-preserving) | REFUSED-inventory | `gate-if=false`, `pipefail=no` |
| m16-gate-coe-no-shift | `:120` → `        continue-on-error: true` | REFUSED-inventory | `coe=yes`, `pipefail=no` |
| m17-assert-if-false-no-shift | `:125` → `        if: false` | REFUSED-inventory | `assert-if=false` |

Sixteen of eighteen mutations are refused, and every refusal is a named sentence about the workflow, not
an absent literal. Counts: `REFUSED-inventory=10`, `REFUSED-named=4`, `REFUSED-literal=1`, GREEN=3 (the
control plus the two §1.7 rows).

#### 1.6b The same battery replayed against the FINAL round-10 harness — dated 2026-11-29, 17/18 refused

The table above measured the M1-stage harness (`04758c45…`), so its two GREEN rows were a statement about
that stage only. The driver (`/private/tmp/rs-256-bin/r10-invmut.py`, `HARNESS_SHA` retargeted to the final
blob, `HARNESS_SHA_M1` kept as the previous pin) was replayed unchanged against
`Tools/test-release-gate.sh` at `db1777b8…`; matrix `/private/tmp/rs-256-bat/logs/r10-mut/matrix.tsv` (18
rows, 0 APPLY-FAIL), driver log `rerun-final.driver.log`. Every row's `harness_rc` is unchanged except the
three that were GREEN at M1:

| row | M1-stage outcome | final-head outcome | first refusal at the final head |
| --- | --- | --- | --- |
| m5-literal-drift | REFUSED (literal comparison) | REFUSED, earlier | `release gate shield sidecar mismatch: Tools/ci-workflow.sha256 does not verify the bytes on disk` |
| m11-assert-commented | **GREEN — leak** | REFUSED | same `sidecar mismatch` sentence |
| m14-assert-inert-same-line | **GREEN — leak** | REFUSED | same `sidecar mismatch` sentence |
| m0-pristine (control) | GREEN | GREEN | — |

So the two laundering leaks §1.6 recorded are closed at this head, and they are closed by the layer the brief
asked for: a line-preserving `ci.yml` edit that every counting reader finds invisible still changes the bytes,
and the byte witness is the thing that fails. The inventory layer itself still does not see them — all three
rows print `ci inventory: …` normally — which is why the witnesses were added rather than the census extended.

#### 1.7 What M1 does not close, stated before it can be over-read

* **m11 and m14 are the round-9 laundering class, one layer up.** Making the assert step inert while
  leaving the text `grep -qxF '<LIT>'` inside the same line (as a comment, or after a `:`) keeps the
  step count, the class, the line numbers, the anchors and the extracted literal all identical, so this
  census cannot see it. The only thing that fails then is GitHub's own execution of a step that does
  nothing — and the golden-corpus step does not notice either, because no file changed. This is the same
  residual round 9 registered for the harness's own corpus ("byte laundering into inert executable
  statements") and round 10 does not fix it; the fix candidate is unchanged (refuse on any `:`-prefixed
  or comment-shaped statement inside a run body) and it re-semantics every rule in the workflow, so it
  is registered, not attempted here.
  **Correction, dated 2026-11-29, written after §1.6b and §4.4 measured the final head: that sentence was true
  of the M1-stage harness and is half true of this round's deliverable.** The census still cannot see the class,
  but the harness no longer has to: replaying the battery at `db1777b8…` refused m11 and m14 with the
  `sidecar mismatch` sentence, because laundering requires editing `ci.yml`, and editing `ci.yml` invalidates
  `Tools/ci-workflow.sha256`. What survives is the escalated form, and §4.4 measures it instead of speculating
  about it: re-signing that witness is refused by the TSV blob pin (u2), retargeting the pin is refused by the
  contract (u3), and forcing the six `ci-assert-*` conditions to `True` with the module re-signed reaches a
  **green run** (u4). So this round prices the attack at six tracked-file edits — every one a visible weakening
  of a named check in `Tools/`, all of them in one PR diff — and does not make it impossible.
* The census pins **positions**, and positions are a maintenance cost by design: any intentional
  `ci.yml` change moves `CI_INV_PIN`/`CI_ANCHOR_PIN` and the harness refuses until both are updated in
  the same commit. That is the point (the workflow becomes a reviewed artifact), but it does mean a
  legitimate workflow edit now needs `ci.yml`, the harness and this document moved together, with no
  automated helper for the rewrite: the pinned strings must be re-derived from the new workflow by
  running the harness and reading what it prints, not by hand-editing a number until it matches.
* Step-level YAML that my line-anchored rules do not look at — a folded `run: >`, a `run: |-`, a
  `with:` map, an `env:` key that changes what a step tests — is invisible to the predicates above.
  `ci.yml` as frozen uses none of them for the release-gate wiring (checked by hand, `:118-135`), which
  is why `m*` rows are enough for this head and not a claim about arbitrary future YAML.
* Runner behaviour stays unobserved: the census is a reading of the workflow file under bash 3.2 on
  macOS 27.2 arm64. Whether `ubuntu-24.04`'s GNU awk, GNU grep and GNU `sha256sum` classify identically
  is **NOT VERIFIED** locally; the same gap round 9 recorded, extended.

### 2. M2 — the second reader: `Tools/ci-contract.py`

§1.7's `m11`/`m14` rows are the reason this section exists: a line-anchored census certifies an inert
step whose bytes still look correct. The round-10 closure is a reader that evaluates **statements**, not
lines, and that shares no parsing logic with `awk`.

* `Tools/ci-contract.py`, 520 lines, sha256 `1508e810f29a75d3a2eda31d6a010819cf41f2e620039a82ebeed5f03970b061`,
  standard library only (`argparse`, `ast` is not used; `fnmatch`, `os`, `re`, `sys`). It is invoked by the
  harness near end of file with `--root "$ROOT"` and `--expect-literal "<the literal this run prints>"` and
  prints one `contract: <id> ok` line per rule plus `CI CONTRACT: PASS (39 rules, 0 bad)`. Exit status:
  `0` all rules good, `1` at least one rule bad, `2` the file could not be read or parsed. Every bad rule
  writes `release gate shield ci contract: <id> -- <detail>` to stderr.
* The 39 rule ids, in evaluation order: `ci-gate-step-exists`, `ci-gate-step-strict`, `ci-gate-step-runs`,
  `ci-gate-step-pipefail`, `ci-gate-step-tees-log`, `ci-assert-step-exists`, `ci-assert-step-executable`,
  `ci-assert-literal-exact`, `ci-assert-flag-anchored`, `ci-assert-step-hard`, `ci-assert-after-gate`,
  `ci-golden-step-exists`, `ci-golden-test-live`, `ci-golden-refusal-reachable`, `ci-golden-after-gate`,
  `ci-version-step-live-exists`, `ci-version-step-live`, `ci-licence-step-live-exists`, `ci-licence-step-live`,
  `ci-toolchain-gates-python`, `rel-gate-step-exists`, `rel-gate-step-strict`, `rel-strict-verify-present`,
  `rel-manifest-glob-computed`, `rel-manifest-count-not-hardcoded`, `rel-allow-list-count`,
  `rel-allow-list-matches-uploads`, `rel-manifest-emptiness-refusal`, `rel-tag-guard`,
  `rel-result-and-cancel-guards`, `rel-version-step-exists`, `rel-version-step-live`,
  `rel-publish-step-exists`, `rel-publish-step-strict`, `rel-notes-guard-negative`,
  `rel-notes-refusal-reachable`, `rel-publish-command`, `table-pins-ci-blob`, `table-pins-rel-blob`.
* Coverage against the brief's list: the gate step exists and is neither `continue-on-error` nor
  conditionally skipped; a later step asserts its output; the asserted literal is **exactly** the literal the
  harness prints (passed in on the command line, so the two files cannot drift); the licence-evidence,
  version-agreement and golden-corpus steps exist with live `run:` bodies; the golden step is positioned
  after the gate step; the release job's gate step exists, is strict, and its refusal conditions are
  reachable; the `is_uploaded_manifest()` allow-list membership is **computed from the publish body**
  rather than written down — `rel-manifest-glob-computed` and `rel-manifest-count-not-hardcoded` fail if a
  count is hardcoded, and `rel-allow-list-count` compares the executed-artifact count against the
  allow-list; the Publish `if:` contains both the tag-name guard and the non-development gate.
  Two briefing corrections, verified rather than repeated: the allow-list has **four** members, not three
  (`ReleaseArtefacts.swift` is unchanged this round), and the sentence the round-10 brief attributed to
  `Docs/RELEASING.md:729-730` ("the contract cannot be disabled by editing one line") is **not in that
  file** — see §6.4c of `Docs/RELEASING.md` for what those lines actually say and for the testable
  replacement claim.
* The rule data is shared, not duplicated: 61 lines of `Tools/release-contract.tsv`
  (sha256 `6c95895586a0a68b8cf686f643a84e51aaa6e3434cc46431960c3e61d3832bd7`) hold the step names, the
  refusal markers, the `is_uploaded_manifest` member list and the two frozen workflow blob ids. `one()`
  raises unless a key matches **exactly one** row, so a duplicated or deleted data row is a refusal, not a
  silent first-wins.

How the layer is wired into the verdict, and what each part costs to evade, is measured in §4 below.

### 3. M3/M4 — five witnesses and two blob pins

The harness now refuses **before any fixture runs** unless all of the following hold, in this order:

1. `sha256sum` is reachable. `SHA_BIN` is resolved with `command -v` and falls back to a deliberately
   nonexistent path so the `[ ! -x ]` test below is the only way through; absence prints
   `release gate shield sidecar mismatch: no sha256sum binary was reachable …` and exits 1.
2. Each of `Tools/test-release-gate.sha256`, `Tools/ci-contract.sha256`,
   `Tools/release-contract.sha256`, `Tools/ci-workflow.sha256`, `Tools/release-workflow.sha256` exists,
   carries **exactly one line** and **exactly one mention** of the file it is supposed to cover, and then
   verifies against the bytes on disk under `( cd "$ROOT" && "$SHA_BIN" -c --strict "$sc" )`. The shape
   test is not decoration: the probe below measured that an **empty** manifest exits `0`, so a truncated or
   redirected witness would otherwise certify nothing while reporting success.
3. `git` is reachable and `git hash-object` of each workflow equals the `ci_blob` / `rel_blob` row of
   `Tools/release-contract.tsv`: `ab5080d1aa3ccd47b1087faf63e00cb3ba485176` for `.github/workflows/ci.yml`,
   `3a74d70973469896f1f8e34ac6a7be7aa73a8f74` for `.github/workflows/release.yml`. A third reader of the same
   fact, in a form `sha256sum -c` cannot be laundered into matching.
4. A Python ≥ 3.8 is reachable through `RS_PY_OVERRIDE`, then `PATH python3`, then
   `/usr/bin/python3`, `/usr/local/bin/python3`, `/opt/homebrew/bin/python3`. **This is a deliberate
   fail-closed choice and it is a new hole**: with no interpreter the contract layer cannot run, and rather
   than certify an unchecked workflow the harness prints
   `release gate shield ci contract: no Python 3.8+ interpreter was found …` and exits 1. The alternative —
   skip the contract silently — is what §1.7 calls a laundering shape, and `ci.yml:72-75` already documents
   that the Analyze job's toolchain is expected to provide python3 (`ci-toolchain-gates-python` asserts that
   the job still installs it). Nothing outside this repository has been observed doing either; the runner
   behaviour is **NOT VERIFIED**.
5. A single toolchain line records what was actually present at run time, so a host that quietly lost a
   binary is visible in the log: measured here as
   `release gate shield toolchain: bash 3.2.57(1)-release; sha256sum sha256sum (Darwin) 1.0 at /sbin/sha256sum; git git version 2.56.0 at /opt/homebrew/bin/git; python3 Python 3.15.0 at /opt/homebrew/bin/python3`.

`sha256sum -c --strict` was **probed, not assumed**, on this host:
`/private/tmp/rs-256-bin/r10-shaprobe.sh`, log sha256
`2e7fda4a0c17a4e8bc66081334b6a812f2219d871053941ab93d24d1f6db379b`, 15 rows, all AS-EXPECTED. The rows that
changed the design: a modified member fails (2); a listed file that is absent fails **with and without**
`--strict` (5, 6), which is why `--ignore-missing` is never used (7 shows it would pass); an unknown flag is
rejected outright (8); a malformed manifest line is a warning with rc `0` **without** `--strict` and a
refusal **with** it (10 vs 9) — so `--strict` is load-bearing, and stripping a digest off a sidecar line
would otherwise turn the witness into a no-op; an empty manifest exits `0` (11); rewriting digest and bytes
together still verifies (12), which is the residual floor; a manifest cannot truthfully name itself (13);
listed paths resolve from the verify CWD and may escape the directory holding the manifest (14, 15), which
is why the harness cds to `$ROOT` and lists repository-root-relative paths. Ubuntu/GNU coreutils behaviour
is **NOT VERIFIED**; the harness's comment used to assert parity and now cites this probe instead.

### 4. Measured batteries for the three new layers

#### 4.1 Sidecar and laundering battery — 20 rows, scratch copies only
`/private/tmp/rs-256-bin/r10-sidecarmut.py`, matrix `logs/r10-sidecar/../r10/sidecar-battery.tsv` and
`logs/r10-bat/<row>.out|.err`. Every row runs a fresh copy of `Tools/` + the two workflows under
`/private/tmp/rs-256-bat/r10-sidecar`; the source tree is re-hash-checked after the run and was unchanged.

| row | mutation | result | first refusal |
| --- | --- | --- | --- |
| p0 | pristine scratch copy | GREEN (control) | — |
| q1-q5 | delete each of the five witnesses | REFUSED ×5 | `sidecar mismatch: … is absent` |
| q6-q7 | truncate a witness to zero bytes | REFUSED ×2 | `must carry exactly one digest line` |
| q8 | point `ci-contract.sha256` at `release-contract.tsv` | REFUSED | `1 line(s) with 0 mention(s) of it` |
| q9 | widen a witness to a second member | REFUSED | `2 line(s) with 1 mention(s)` |
| q10-q12 | append a comment to the module / the harness / `ci.yml` | REFUSED ×3 | `does not verify the bytes on disk (exit 1)` |
| q13 | tamper `ci.yml` **and** re-sign its witness | REFUSED | `workflow identity: … hashes to blob [f59eacf2…] while Tools/release-contract.tsv pins [ab5080d1…]` |
| q14 | comment-only edit to the module **and** re-sign | **GREEN** | nothing — §5 |
| q15 | delete 3 complete rules (ast-located) **and** re-sign | REFUSED | `the contract summary reads [36 rules, 0 bad] where this script pins [39 rules, 0 bad]` |
| q16 | replace the module with a 5-line stub printing the pinned summary, re-sign | REFUSED | `no "contract: ci-gate-step-exists ok" line was printed` |
| q17 | force one rule's condition to `True`, keep the id and the count, re-sign | **GREEN** | nothing — §5 |
| b1 | **the brief's two-edit bypass**: delete `ci.yml:123-126` **and** the harness's contract invocation, nothing else | REFUSED | `self-census: … must contain [  exit 1] exactly 31 time(s) and contains it 26` |
| b2 | delete `Tools/test-release-gate.sh` | REFUSED rc 127 | the interpreter cannot find it — in CI the run step at `ci.yml:121` fails the same way |

q16 is the reason the per-rule-name block exists: that row measured **GREEN** before
`release gate shield ci contract: %s per-rule lines reported, %s release-critical rule(s) confirmed by name`
was added, and refuses at this head. Eight rule ids are named in the harness, and the number of
`contract: ` lines must equal the total the module's own summary claims.

#### 4.2 No-Python battery — 6 rows, 6/6 as expected
`/private/tmp/rs-256-bin/r10-nopy.py`: n1 no interpreter anywhere → REFUSE; n2 PATH python3 is python2, a
later fallback is 3.x → GREEN (the fallback list is real, not decorative); n3 every candidate stubbed →
REFUSE; n4 `RS_PY_OVERRIDE` rescues a scratch copy whose listed fallbacks are dead → GREEN; n5 the override
is itself < 3.8 → REFUSE; n6 control → GREEN.

> Dated clarification, 2026-11-29 (round 11, TASK #247, item 1). The row above says "no interpreter anywhere" and
> "every candidate stubbed" without saying how those states were produced. **n1, n3 and n4 reach them by patching
> only the candidate list inside a scratch copy of the harness** — `/private/tmp/rs-256-bin/r10-nopy.py:11-15`
> states this plainly ("Removing the system interpreter is not something a script may do on this host"), and
> `REAL_CANDS` / `FAKE_CANDS` at `:31-32` are the patch. The stub-on-`PATH` cases (n2, n5) patch nothing. So n1
> and n3 certify the *decision branch*, not the shipped fallback list: the shipped file, with `PATH` emptied but
> its own list intact, still finds `/usr/bin/python3`. Round 11 removes that asymmetry for the one shape that
> matters to CI — a stub `python3` that answers the probe and prints nothing, exercised against the unpatched file
> in a child process, on every run — see the round-11 block below, §2. Clearing `PATH` remains **not** a
> reproduction: the script dies with 127 earlier, on its own `dirname`.

#### 4.3 The escalation ladder — 9 mutations, never green
`/private/tmp/rs-256-bin/r10-ladder.py`, table `logs/r10/ladder.tsv`. Row 1 is the brief's mutation; each
following row pays the next edit the harness demands.

| # | mutation set | result | refusing layer |
| --- | --- | --- | --- |
| 1 | delete `ci.yml:123-126` | REFUSED | `no step asserts the release-gate literal` |
| 2 | + re-sign `Tools/ci-workflow.sha256` | REFUSED | same |
| 3 | + rewrite the TSV `ci_blob` row and re-sign | REFUSED | same |
| 4 | + delete the inventory literal prints (both), paste the measured census and wiring into `CI_INV_PIN`/`CI_ANCHOR_PIN`, re-sign | REFUSED | the inventory check itself — after these edits the run exits 1 printing **nothing**, which is still a red step |
| 5 | control, no further edit | REFUSED | same |
| 6 | + hardcode `ci_gate_literal` so the final cross-check compares the harness with itself | REFUSED | `self-census: … [ci_gate_literal="$(printf '%s\n' "$ci_inv" \| awk -F'\t' '$1 == "LITERAL"] … contains it 0` |
| 7 | + force all six `ci-assert-*` rules to always-pass, re-sign | REFUSED | same |
| 8 | + (repeat of 7's state) | REFUSED | same |
| 9 | + delete the extractor's census pin row and lower the census total | REFUSED | `the contract summary reads [34 rules, 0 bad] where this script pins [39 rules, 0 bad]` |

The honest reading of that table, which is the answer to the round-10 question: **deleting the ci.yml
assertion no longer "fails nothing"**. One deletion is refused by name, and the bypass walked through nine
mutations across five tracked files (`ci.yml`, `Tools/test-release-gate.sh`, `Tools/ci-contract.py`,
`Tools/release-contract.tsv`, and the four witnesses that must be re-signed) without reaching a green run.
Every one of those edits is a visible deletion or weakening of a named check inside `Tools/`, and the
golden-corpus step at `ci.yml:128-135` guarantees the re-signed witnesses appear in the same PR diff. What
the ladder does **not** prove is impossibility: the attacker in rows 6-9 is fighting a table whose rows are
plain text, and a patient rewrite of the table can be made internally consistent. That is §5.

#### 4.4 The laundering class escalated and carried to its end — 6 rows, **a green run exists**

`/private/tmp/rs-256-bin/r10-launder.py`, table `/private/tmp/rs-256-bat/logs/r10/launder-battery.tsv`,
per-row `/private/tmp/rs-256-bat/logs/r10-launder/<row>.{out,err}`. §4.3 deletes the assert step. This battery
launders it instead — the same line count, the same step name, the same literal text on the same line, zero
executable effect (`grep -qxF …` → `: # grep -qxF …`) — and then pays every layer that objects, one row per
payment. Rows are cumulative; "files" is the count of tracked files the attacker must edit or re-sign.

| row | paid edit | result | refusing layer (first sentence) | files |
| --- | --- | --- | --- | --- |
| u0 | none (control) | GREEN | — | 1 |
| u1 | launder the assert body | REFUSED | `release gate shield sidecar mismatch: Tools/ci-workflow.sha256 does not verify the bytes on disk` | 1 |
| u2 | + re-sign `Tools/ci-workflow.sha256` | REFUSED | `release gate shield workflow identity: … hashes to blob [adb43153…] while Tools/release-contract.tsv pins [ab5080d1…]` | 2 |
| u3 | + retarget the TSV `ci_blob` row and re-sign the table | REFUSED | `release gate shield ci contract: … ci-assert-literal-exact -- expected exactly one statement equal to "grep -qxF '<LIT>' …", found 0 of 1 executable line(s)` plus `ci-assert-flag-anchored`, `CI CONTRACT: FAIL (39 rules, 2 bad)` | 4 |
| u4 | + force all six `ci-assert-*` conditions to `True` (ast-located) and re-sign the module | **GREEN** | nothing — rc 0, `CI CONTRACT: PASS (39 rules, 0 bad)`, 0 stderr bytes | 6 |
| u5 | + delete two rules the harness does not name and lower its rule-count pin (and its census row), re-sign the harness | **GREEN** | nothing — rc 0, 39→37 consistent everywhere | 7 |

This is the round's most important negative result, and it is reported rather than hidden: **the laundering
class is not closed.** What the new layers buy is a price, not an impossibility — one invisible edit becomes
six coordinated edits across four content files (`ci.yml`, `Tools/ci-contract.py`, `Tools/release-contract.tsv`,
`Tools/test-release-gate.sh`) plus their three witnesses, every one of which is a visible weakening of a named
check in `Tools/`, and `ci.yml:128-135` forces all of them into the same PR diff. u3 is where the second reader
earns its keep: the census, the inventory and both byte witnesses are satisfied by then, and only the
statement-level contract notices that no executable `grep -qxF` is left. u4 defeats it precisely the way §5
predicted — by editing a **condition**, which no in-tree artifact can see, because a predicate that always holds
is indistinguishable from a predicate that was never weakened.

### 5. What round 10 leaves open, named before it can be over-read

* **q14 and q17 measured GREEN, and they are the residual.** A comment-only edit to the module with its
  witness re-signed is invisible (correct: the rules did not change), and forcing a rule's condition to
  `True` with the witness re-signed is also invisible — the count pin and the name pin both still match.
  Rule **conditions** are witnessed by review and by nothing else; no in-tree artifact can see a predicate
  that always holds. The same limit round 9 stated for the census applies one layer up.
* **The witnesses are not themselves witnessed.** `sha256sum -c --strict` proves that a sidecar matches the
  bytes next to it; probe row 12 proves a coordinated digest+bytes rewrite verifies, and row 13 proves a
  manifest cannot name itself. The only things watching the sidecars are `git` and `ci.yml:128-135`, which
  is why this document calls them *reviewer-visible* rather than tamper-proof.
* **The Python dependency is a real availability risk introduced this round**, in the safe direction: no
  interpreter, or one below 3.8, and the gate refuses rather than certifying. `ci-toolchain-gates-python`
  exists so a future `ci.yml` that stops providing python3 is caught at the same time.
* **The laundering class is priced, not closed — §4.4 measures it end to end.** Two layers now stand between a
  one-line launder and a green run. The byte witness refuses the edit itself (§4.4 row u1, and §1.6b's replay of
  m11/m14), and the second reader refuses the *result* once the witness has been paid: rows
  `h1-assert-commented`, `h2-assert-inert-colon` and `x1`–`x3` of
  `/private/tmp/rs-256-bat/logs/r10-contr/matrix-contract.tsv` (sha256 `511cfd97…`) print `REFUSED-rules` with
  first bad rule `ci-assert-literal-exact` (`x3-assert-or-true` additionally names `ci-assert-flag-anchored` and
  `ci-assert-step-hard`). Those are the same classes §1.5's holes matrix
  (`/private/tmp/rs-256-bat/logs/r10-holes/matrix.tsv`) measured **GREEN** at the M1 stage — `h1 h2 h4 h5 h6 h7
  h10`, all seven refused here. Yet §4.4 row u4 forces the six `ci-assert-*` conditions to `True`, re-signs the
  module, and **runs green in six file edits**. A predicate that always holds is byte-identical to a predicate
  nobody weakened, so no in-tree artifact can see it; what the round buys is a price and a PR diff, not an
  impossibility. Two qualifications about the artifact, dated 2026-11-29: the matrix holds only the driver's
  **contract leg** (`python3 Tools/ci-contract.py` alone, 22 rows = 1 GREEN control + 21 refused) — the
  harness-leg response to the same mutations is §4.1 rows q10-q17 and §4.3 row 9, which run
  `Tools/test-release-gate.sh` — and the matrix was replayed after the final harness edit and came out
  **byte-identical**, which is the determinism evidence for the second reader.
* **Positions are pinned, so legitimate workflow edits now cost three files in one commit**: `ci.yml`,
  `Tools/release-contract.tsv` (blob row), the harness (both `*_PIN` strings) and every witness re-signed.
  There is no helper; the values must be re-derived by running the harness and reading what it prints.
* Nothing here was observed on a runner. `ci.yml` and `release.yml` are byte-identical to the required heads
  (`ab5080d1…`, `3a74d709…`), release behaviour is unchanged (17 fixtures, gate-body digest
  `sha256:8cb906b470f300f95a8e9d0583a38602c142e9259a56a507285663c3f1163da3`, note `code_lines=69
  raw_lines=175`), and **CI, Ubuntu, Windows and live-app behaviour are NOT VERIFIED**.

### 6. What a maintainer has to do, and the commands

Ordinary `ci.yml` changes are the only routine case, and the sequence is:

```sh
./Tools/test-release-gate.sh                      # reads its own refusals: they print the measured values
python3 Tools/ci-contract.py --root . \
  --expect-literal 'release gate fixtures: PASS (17 runs, 0 bad)'   # second reader, standalone
```

Then paste the measured strings the harness names, update the `ci_blob`/`rel_blob` rows of
`Tools/release-contract.tsv`, and re-sign every witness the change touched:

```sh
for pair in "Tools/test-release-gate.sha256 Tools/test-release-gate.sh" \
            "Tools/ci-contract.sha256 Tools/ci-contract.py" \
            "Tools/release-contract.sha256 Tools/release-contract.tsv" \
            "Tools/ci-workflow.sha256 .github/workflows/ci.yml" \
            "Tools/release-workflow.sha256 .github/workflows/release.yml"; do
  set -- $pair; /sbin/sha256sum "$2" > "$1"
done
```

Never add `--ignore-missing` to the verify call and never widen a witness past one member: probe rows 7 and
the q9 refusal explain both, in that order. `RS_PY_OVERRIDE=/path/to/python3 ./Tools/test-release-gate.sh` is
the documented escape hatch when a host's `python3` is not the interpreter you want the contract to run
under; it is still subject to the ≥ 3.8 test (battery row n5).

*(Dated 2026-11-29, superseding the numbers §1.5 carried when it was first written: at the M1 stage of this
same round `SELF_CENSUS_ROWS_PIN` was `200` — up from round 9's `178` — and the `  exit 1` fragment pin was
`29`. M2-M4 added 42 further rows, so §1.5 now reads **242** rows at `:182`, its own pin row at `:234`, and
`  exit 1` → **31** at `:307`. The sentence itself was corrected in place rather than left stale, because a
maintainer follows §1.5 to edit the table; the round-9 sections elsewhere in this file keep their own
contemporaneous counts and are not touched.)*

### 7. Evidence index for the round-10 layers, dated 2026-11-29

Everything below is local evidence produced on macOS 27.2 arm64 with bash 3.2.57 and BSD awk/grep. None of it
was observed on a runner, and the logs live under `/private/tmp` (not committed) — the digests are the durable
reference, so re-run the driver if a table needs to be regenerated.

| artifact | sha256 | what it proves |
| --- | --- | --- |
| `Tools/test-release-gate.sh` | `db1777b8ceb1252ea204bc932c278947f5633481dfbb39ad003125889fa8ba7d` | 2 124 lines, 242 census rows; the reader that refuses |
| `Tools/ci-contract.py` | `1508e810f29a75d3a2eda31d6a010819cf41f2e620039a82ebeed5f03970b061` | 520 lines, 39 rules, stdlib only |
| `Tools/release-contract.tsv` | `6c95895586a0a68b8cf686f643a84e51aaa6e3434cc46431960c3e61d3832bd7` | 61 lines, incl. `ci_blob` / `rel_blob` |
| five `.sha256` witnesses | `b59cb745…`, `dfd05229…`, `87e985a1…`, `1b7c58d2…`, `245df156…` | one digest line each, naming one member |
| `.github/workflows/ci.yml` | `537eabbc16c620789351f3bba85800e3ed0f56e07d9a5fa23c192d7d01cc88a3` | frozen; blob `ab5080d1aa3ccd47b1087faf63e00cb3ba485176` |
| `.github/workflows/release.yml` | `fca820ca2241a9374cff70db105a0c70472984ba82d2ca3bb842828466fed344` | frozen; blob `3a74d70973469896f1f8e34ac6a7be7aa73a8f74` |
| green run, final harness | `525da56b091d5826c5e9d7124995ba95c79bc622b49bf1165354dd5de7e401a4` (32 lines) + 0 stderr bytes | `run15.out`, byte-identical to `run14.out` |
| round-9 baseline, replayed from git | `1eeb78647bbdf5218e8d71b5c64ddf80d07bcdfe2a38cbaba5e78cc8692ae8e2` (20 lines) + 0 stderr | the 12-add/0-remove proof of §1.5 |
| witness battery | `logs/r10/sidecar-battery.tsv` `4b39aff89b706f67…`, `logs/r10/battery-part2.tsv` `591650c69cc69453…`, per-row `logs/r10-bat/` (48 files) | 20 unique rows: 17 refused, 3 green (§4.1) |
| contract battery | `logs/r10-contr/matrix-contract.tsv` `511cfd97cd774b1b919bb79c6c559285d4512a916b3c5126ad2186ad958b1a13` | 22 rows: 21 refused / 1 control; replayed byte-identical (§5) |
| laundering escalation | `logs/r10/launder-battery.tsv` `5ce67d53f3346cff…`, per-row `logs/r10-launder/` | u1-u3 refused, **u4-u5 green** (§4.4) |
| escalation ladder | `logs/r10/ladder.tsv` `bd7ad7a6ae9a06c2…` | 9 mutations, none green (§4.3) |
| M1 replay at the final blob | `logs/r10-mut/matrix.tsv` `a65c597001c76298…`, `logs/r10-mut/rerun-final.driver.log` `4c97c26f8c7539d3…` | 18 rows, 0 APPLY-FAIL, m5/m11/m14 closed (§1.6b) |
| M1 inventory | `logs/r10/inventory.tsv` `f11a03d65c42d404…` | the PROVES / ASSERTS / NEUTRAL classification with line numbers (§1.4) |
| M1-stage baseline | `logs/r10/baseline10.out` `4a591e5eeccde2d7…` (27 lines) | the 5-add/0-remove midpoint diff (§1.5) |
| `sha256sum -c --strict` probe | `logs/r10-sha-probe.log` `2e7fda4a0c17a4e8bc66081334b6a812f2219d871053941ab93d24d1f6db379b` | 15 rows, all as expected (§3) |
| no-Python battery | `logs/r10/nopy-battery.tsv` (6 rows, `failing: 0`, re-measured 2026-11-29 at the final harness blob) | the fail-closed interpreter branch is real (§4.2) |

Two honest caveats about the evidence itself. First, `/private/tmp/rs-256-bat/r10-nopy/out/` keeps only the
**last** case's `.out`/`.err`: `r10-nopy.py` rebuilds its scratch tree before every row, so the durable record
for n1-n5 is the printed matrix that is now saved as `logs/r10/nopy-battery.tsv`, not a per-row file. Second,
the truncated digests in this table are the first 16 hex characters of files in `/private/tmp`, which is
ephemeral by design; a maintainer who needs the tables again re-runs the driver rather than trusting them.

Drivers: `/private/tmp/rs-256-bin/r10-{inventory,invmut,holes,contrmut,sidecarmut,ladder,launder,nopy}.py` and
`r10-shaprobe.sh`. Every battery copies the harness inputs into its own scratch directory under
`/private/tmp/rs-256-bat/`, runs the harness there, and re-checks `git status --porcelain` in the source
afterwards; the re-run above left this checkout's status byte-identical, and `/Users/roham/RetouchStudio` was
never written to.

## Release-gate self-protection (SEC-HYGIENE round 11) — dated addendum, 2026-11-29

Append-only. Scope was set by the assignment (TASK #247): correct one false comment, make the round-10 vacuity
guard self-testing **without** moving the fixture count, record the threat-model boundary, re-verify. No new
witness, no new contract rule, no `ci.yml`/`release.yml` edit, no Swift or worker change, no fifth layer.

### 1. The claim that was false, and the reproduction that replaced it

`Tools/test-release-gate.sh` carried, above the interpreter decision, a sentence promising that the refusal branch
was reachable "with PATH cleared and no override set". It is not, and the reason is the discovery loop it sits
under: three absolute fallbacks (`/usr/bin/python3`, `/usr/local/bin/python3`, `/opt/homebrew/bin/python3`) are
tried after `PATH`, so an emptied `PATH` still finds Apple's 3.9.6 and prints `CI CONTRACT: PASS` and the
certified literal. Two executed measurements sharpen it:

| probe | observation |
| --- | --- |
| `PATH=/nonexistent /bin/bash Tools/test-release-gate.sh` | **rc 127**, and the failure is at this script's own `SELF` computation (`dirname` is already unreachable). The refusal branch is never entered. |
| stub `python3` first on `PATH`, answering `-V`/`-c` and printing nothing | **rc 1**, stderr naming the empty reader — the branch is reachable and fail-closed, by a mechanism the comment did not describe. |
| `RS_PY_OVERRIDE=/usr/bin/python3` | **rc 0**, 33 lines — the override is honoured, as documented. |
| Apple toolchain only (`PATH=/usr/bin:/bin`) | **rc 0**, 33 lines, toolchain line reads `git 2.54.0 (Apple Git-157)`, `python3 3.9.6` — portability of the round-11 file is not Homebrew-dependent. |

The comment now states the stub-interpreter reproduction, says in as many words that clearing `PATH` does **not**
trigger the refusal and why, and cites the two-toolchain evidence. §4.2 of the round-10 block got a dated
clarification for the same reason: its n1/n3 rows were produced by patching the fallback list out of a *scratch
copy*, which the table row did not say.

### 2. The self-test, and why it is a census line rather than an eighteenth fixture

After the gate-literal comparison and **before** the final verdict `printf`, the harness creates
`$WORK/interp-stub/python3`, then re-runs itself as `"${BASH:-/bin/bash}" "$SELF" --interp-child` with
`RS_PY_OVERRIDE=` forced empty (an operator override outranks `PATH` in the discovery order and the child would
then exercise a real interpreter) and the stub directory first on `PATH`. The child skips the block — that is what
the flag means — reaches the contract step, and must refuse there. Recursion is stopped by an **argument** rather
than an env switch on purpose: an env variable can be injected into a job without touching a tracked file, while
this argument can only reach the script by editing the gate step at `ci.yml:121`, which is witnessed twice over
(probe p2/p2b below). The parent asserts four things and prints one line:

1. child exit non-zero;
2. child stderr contains the empty-reader sentence verbatim (`the contract test exited 0 without printing a CI
   CONTRACT: PASS summary`);
3. child stdout does **not** contain the certified literal, checked with `grep -qxF` — measured: a substring
   `grep -qF` matches **1** child line (the inventory echo `ci inventory: literal asserted by ci.yml = […]`), an
   exact whole-line match returns **0**, so the `-x` is load-bearing and not stylistic;
4. child stdout names the stub (`python3 Python 3.99.0 (stub) at …`), proving the child really used it.

Printed line, in position 32 of 33, immediately before the pinned literal:

```
release gate shield interpreter vacuity: PASS (4 checks, child exit 1) -- a python3 that passes the version probe and then prints no contract output makes the child harness refuse by name, and it cannot reach the verdict line
```

`ci.yml:126` greps the literal `release gate fixtures: PASS (17 runs, 0 bad)`, and `ci.yml` is byte-locked here, so
17 had to stay 17 — measured again at this head: 17 `^ok  ` lines and the literal unchanged. A `run_guard_case`
could not express this property anyway: that helper drives the **extracted release.yml gate body** against fixture
manifests, whereas the property belongs to the shield script itself. The assignment asked me to stop and report if
a census line were the weaker option; for this property it is not, and the cost is only that a maintainer who
counts `ok` lines sees no change. Six new `# @pin` rows (451-458) plus `SELF_CENSUS_ROWS_PIN` 242 → 250 and the
`  exit 1` row 31 → 37 keep the census honest about the block's existence; the run is guarded by the child's own
refusal, so a deleted block moves the count and refuses.

### 3. Falsification battery — the new line can fail

Driver `/private/tmp/rs-247-bin/r11-falsify.py` (`6c2c7248…`); scratch trees `/private/tmp/rs-247-fals/<case>/`;
mutating cases re-sign the harness witness so the intended property, not the sidecar, is under test.

| case | edit | result | stdout lines / literal | first refusal |
| --- | --- | --- | --- | --- |
| c0-control | none | GREEN | 33 / present | — |
| c1-guard-inert | empty-summary condition made inert + its `@pin` row rewritten (2 lines) | REFUSED | 31 / absent | `interpreter vacuity: … exited 1 without naming the empty-reader refusal` (the child refuses, but on the *summary-shape* rule, so the certified branch is no longer what fires) |
| c2-stub-prints-summary | stub heredoc made to print a canned `CI CONTRACT: PASS (39 rules, 0 bad)` | REFUSED | 31 / absent | same sentence; child stderr shows `no "contract: ci-gate-step-exists ok" line was printed` |
| c3-all-contract-guards-inert | all five contract-step conditions made inert (10 lines, distinct constants so each row stays unique) | REFUSED | 31 / **absent** | `interpreter vacuity: a child harness whose python3 printed nothing exited 0, so the empty-reader guard no longer refuses and the contract layer can be silenced` |
| c4-operator-override-set | `RS_PY_OVERRIDE=/usr/bin/python3` exported by the operator | GREEN | 33 / present | — |

c3 is the round's meaningful row. Round 10's laundering ladder reached a green run once the module's conditions
were forced `True`; here, forcing the **harness's** contract guards inert deletes the line `ci.yml` greps, so the
step fails with a sentence that names the silenced layer. Contract-layer probes were re-run against this head too:
p3e (one always-true rule added, witness re-signed) REFUSED on the 40-vs-39 rule count; p3g (one release-critical
rule forced false) REFUSED naming `rel-tag-guard`; **p3f (every rule reports ok regardless, 1 line + re-sign)
stays GREEN** — the child sees a perfectly shaped fake PASS, which is exactly what the parent expects, so this
round does not claim to have closed it. Witness probes p3a-p3d behave as in round 10.

### 4. A mode regression the local batteries structurally cannot see

`34bf311` is a mode-only commit: `:100644 100755 5d61836 5d61836 M Tools/test-release-gate.sh`. The bit was lost in
`da45ea8` (round 8) — same content blob, mode flipped — and every round-9/10 verification ran `bash
Tools/test-release-gate.sh`, which does not need the bit. `ci.yml:121` invokes `./Tools/test-release-gate.sh`, so a
fresh checkout of a branch carrying `100644` fails that step with **126**; under `set -euo pipefail` that is loud,
not a silent pass. Blast radius measured: `develop` and `github/develop` contain neither this file nor the gate
step, so no workflow executes it today; runner-side confirmation is **NOT VERIFIED**. The general rule for this
document: a witness only covers bytes, so `git ls-tree` mode belongs in the checklist next to `sha256sum -c`, and
reproducibility should be proven from `git archive`, which does carry the mode bit.

### 5. Verification at the committed tree

The documentation commit that carries this section touches no tooling blob, so every number below holds at the
branch head a maintainer checks out, not only at `079c62f`. Confirm it yourself with `git archive
--format=tar HEAD` rather than trusting the sentence: `git diff --name-only` between the two commits must list
only paths under `Docs/`.

```sh
git archive --format=tar 079c62f | ( mkdir -p /tmp/r11 && tar -x -C /tmp/r11 ) && cd /tmp/r11
/bin/bash Tools/test-release-gate.sh; echo "rc=$?"
for s in Tools/*.sha256; do ( cd /tmp/r11 && sha256sum -c --strict "$s" ); done
git rev-parse HEAD:.github/workflows/ci.yml HEAD:.github/workflows/release.yml
```

Extracted mode `-rwxr-xr-x`. rc **0**, **33** stdout lines, **0** stderr bytes, stdout sha256
`ed2ab571049da9948c5b27d4c6eeec421d81648522eed2dcefe1752196c7d510`; 17 `^ok  ` lines; `CI CONTRACT: PASS (39
rules, 0 bad)`; five witnesses `OK` under `--strict`; workflow blobs `ab5080d1aa3ccd47b1087faf63e00cb3ba485176` /
`3a74d70973469896f1f8e34ac6a7be7aa73a8f74` (unchanged, equal to the TSV pins); gate-body digest
`sha256:8cb906b470f300f95a8e9d0583a38602c142e9259a56a507285663c3f1163da3`, note `code_lines=69 raw_lines=175`.
Against `248fb8d8`'s `run15.out` (sha256 `525da56b…`, 32 lines) the stdout diff is **1 added, 0 removed, 0
reworded**: `2b09e0b3…` (`/private/tmp/rs-247-probe/r11-stdout.diff`). Harness blob `16ecfbeecf126d528d20a7fbe2cdef61981dde8a`,
sha256 `df7ae0b7f90faa2da1b0de9338a2ba02c21585a72dbef38824ca6fd40d633788`, 2 230 lines; witness
`1c60c5049de15a545e6af5b32706996b44d325bd6d812297a9dab7aafe6e2b94`, re-signed **in the same commit** as the file it
witnesses — a witnessed file that changes without its sidecar is a refusal, and that is the intended behaviour, not
a step to defer. Wall time 8.49 s → 11.52 s (`/usr/bin/time -p`, one run each).

### 6. What round 11 leaves open

* **p3f is still green.** A reader whose every rule is vacuously true while printing the pinned summary and count
  needs one edit and a re-signature; nothing in the tree can see it, because the census only witnesses *this*
  file. Closing it needs an out-of-tree digest — which is an owner-side infrastructure decision, not a code change.
* **Laundering is priced, not prevented** (§4.4 of round 10: u4 = 6 edits, u5 = 7). Round 11 adds a layer whose
  removal now costs ≥2 coordinated edits and a 10-edit contract-silencing attempt loses the pinned literal.
* **Enforcement still has no gate to fail**: nothing was pushed, `main` is not a valid ref in this object store,
  and `develop` carries neither the harness nor the gate step, so these layers become CI evidence only when a
  branch containing them is merged into a protected target with required checks. Branch protection, required
  status checks, tag protection and out-of-band digests remain the owner-side items.
* **Unobserved environments**: GitHub runner images, GNU coreutils `sha256sum`/`awk`/`grep`, `chmod`-less or
  mode-preservation differences on Windows, and any real release run. All **NOT VERIFIED**; every number above is
  a local macOS 27.2 arm64 measurement.


## Out-of-process verification boundary (SEC-HYGIENE round 13) — dated addendum, 2026-11-29

Branch `sec-hygiene-remed-r13`, worktree `/private/tmp/rs-250-remed-r13`, start `b5dcc22c2542112584baa77b8e9aa68ff98c3318`
(tree `592a57c7008e4ee4ae0dd23476edf2427c266ba2`). Round 13 adds a second verifier that lives **outside** the
artifact it certifies. Rounds 5-11 kept adding in-tree text counts; Round 12 proved a reviewer cannot see the
difference between those counts and decoration, so this round stops counting and changes mechanism instead.
Everything measured below is a local macOS 27.2 arm64 measurement; GitHub Actions never ran it — **NOT VERIFIED**.

### 1. What runs, and in what order

In `.github/workflows/ci.yml`, job `platform-conformance`, immediately after the harness step and its assertion:

```yaml
- name: Run the outer gate verifier
  run: |
    set -euo pipefail
    python3 Tools/verify-gate.py --expect-integrity "${{ vars.GATE_VERIFIER_SHA256 }}" 2>&1 | tee -a "$RUNNER_TEMP/conformance.log"
- name: Assert the outer gate verifier verdict
  run: |
    set -euo pipefail
    grep -q 'gate outer verifier: PASS (' "$RUNNER_TEMP/conformance.log"
```

Both steps are unconditional, `set -euo pipefail` guards the pipeline, and the assertion greps the **verifier's**
literal, never the harness's. Insertion sits after every line the harness pins by number, so
`ci inventory: gate-run=118 assert=123 golden=128 versions=78 licence=88` is unchanged and the only moved expectation
is the step census inside `CI_INV_PIN` (`steps=56` → `58`, `NEUTRAL-action=16` → `18`). The new assertion uses
`grep -q` rather than `grep -qxF` on purpose: the harness errors when two steps assert the *release-gate* literal, and
that rule must keep its teeth.

Verdict line format, exit codes: `0` with `gate outer verifier: PASS (N checks, 0 bad)`; `1` with `FAIL (N checks, M bad)`
and one `BAD  <proposition> -- <evidence>` line per failure; `2` when a required input is missing, naming every
missing path — an unavailable file, tool or interpreter is never a warning with exit 0.

### 2. Running it locally

```sh
cd <checkout>
./Tools/test-release-gate.sh        # 10.76-12.99 s measured here; certified literal must appear exactly once
python3 Tools/verify-gate.py        # 83 checks; 29 s and 84.78 s on two runs of the same tree
python3 Tools/verify-gate.py --structure-only             # identity/mode/wiring only, no probe execution
python3 Tools/verify-gate.py --root <dir>                 # verify an exported tree, not this checkout
python3 Tools/verify-gate.py --only <id>[,<id>…]          # run selected rows (still prints its own verdict)
python3 Tools/verify-gate.py --list-probes                # dump the table without executing anything
python3 Tools/verify-gate.py --logs <dir>                 # keep the per-probe output even on a green run
```

A green run without `--logs` deletes its scratch tree and says so; a refusal always keeps it, because a refusal
nobody can re-read is worthless. Measured cost of one full run before that teardown existed: about 3.4 MB per
process, and 1 182 such trees (~4 GB) had accumulated on this host from repeated local invocation. A passing
top-level run still leaves roughly 15 nested child trees (about 50 MB) that the child process had opened for its
own oracle copies; they are per-pid, they carry no state the boundary reads back, and on a throwaway runner they
disappear with the job. That residue is documented rather than swept, because deleting other processes' scratch by
pattern would touch concurrent runs.

`Tools/verify-gate.py` is stdlib-only (works on the CPython 3.9.6 that `/usr/bin/python3` is here, and on the 3.15.0
the harness selects) and prints `interpreter: <implementation> <version> <realpath>` plus
`integrity: sha256(Tools/verify-gate.py || Tools/gate-probes.tsv) = <hex>` on every run.

### 3. The probe table

`Tools/gate-probes.tsv` is 38 rows × 13 tab-separated columns
(`id, kind, target, op, anchor, payload, env, seal, expect_rc, expect_token, absent_token, class, capability`;
`\t` and `\n` are escaped inside cells). For each row the boundary copies the tree to a scratch directory, applies
**one** mutation, then requires the mutated program to refuse. `kind` picks what runs: `harness`, `reader`,
`verifier`, `exec` (the `./Tools/…` form, used for the 644 → 126 case) or `open` (a class the boundary declares it
cannot yet close, which must say `closes via …`). `op` ∈ `none, insert-before, insert-after, delete-lines,
replace-lines, write-file, append-line, chmod, delete-file, delete-sidecars, env-only, path-stub, git-shim,
git-shim-tamper, no-python-path`. Anchored ops require **whole-line equality at exactly one position**; zero or
several hits is a refusal, never a silent no-op, and `V-D2` re-checks every anchor against the current tree so the
table cannot rot.

`seal` is the column that makes a row mean something: `all`/a list re-pins the workflow blob rows in
`Tools/release-contract.tsv` and re-signs the sidecars the mutation invalidates. Without sealing, a row would pass
because a digest went stale — which is the harness refusing an *unsealed* edit, not evidence about behaviour. This
repository's own rule is that editing a witnessed file means re-signing it in the same commit, so the attacker
always gets sealing. Expectations are three-part: a named refusal token **and** a non-zero (or exactly-2) exit code
**and** the certified literal absent, so a canned or truncated output cannot satisfy a row. Two rows are deliberate
green controls (`verifier-green-control`, `override-real-interpreter`) to prove the mechanism is not simply
asserting failure. `V-D1` pins the 38 ordered ids and 26 classes, so deleting a row — or a whole class — is itself a
refusal.

### 4. Renewing the out-of-band anchor

`V-A6` compares the digest above with `vars.GATE_VERIFIER_SHA256` and **fails closed when the variable is unset or
empty**, printing the owner action. After any change to `Tools/verify-gate.py` or `Tools/gate-probes.tsv`:

1. run `python3 Tools/verify-gate.py --structure-only | grep integrity:` (the digest is computed before any probe
runs, so this takes seconds) and read the hex;
2. update repository **Settings → Secrets and variables → Actions → Variables → `GATE_VERIFIER_SHA256`**;
3. record the new hex in the commit that changed the file.

The value for the head of round 13 is
`7dc618a5bf86375bed205c020eb1aeeca9f61e0eb6e2a93ae485555075acd017`.
This is the only protection in the repository whose anchor is not itself inside the tree it checks, and it is what
answers R12's `open-self-replacement`: replacing the verifier with a canned PASS printer is undetectable by that
printer, but it changes the digest, so the job stops. Task #251 is verifying GitHub's `vars.*` rendering semantics
independently; the anchor is confined to commit `2dca231` so it can be revised on its own.

### 5. What a PASS here does and does not mean

It means: the five identity files hash to what `Tools/release-contract.tsv` pins, computed in-process as
`sha1(b"blob N\0" + bytes)` with no `git` binary involved; each of the five sidecars holds exactly one line naming
its target and equal to the `hashlib` sha256 of the bytes on disk; the harness is executable on disk and `ci.yml`
invokes it in exec form; the gate/assert/golden/toolchain/verifier wiring and release.yml's tag-only `on:` block
re-derived by this file's own parser hold; `Tools/ci-contract.py` reported the specific rule bad for each of six
independent workflow mutations and agreed with this file's 14 independently derived rule names on the clean tree;
and 34 mutations of harness, reader, witnesses, workflow, mode, interpreter and table were each refused out of
process.

It does **not** mean CI ran, or that individual in-tree checks executed: `release gate fixtures: PASS (17 runs, 0 bad)`
and the harness's self-printed `release gate body digest: sha256:8cb906b4…` are claims inside the output they certify
(`Docs/CI_GATES.md:1639` — printed, not asserted). Deleting a check while updating the census, witnesses and this
file's literals in one coordinated commit stays invisible except through review; that is the residual the round
declares rather than papers over. `Docs/SECURITY_AUDIT_2026-11.md` §13.3 carries the full trusts / verifies /
cannot-prove split.

### 6. Open classes and the harness changes this round needed

Four rows are `kind=open` and say so: `self-replacement` (closes via `V-A6` + the repository variable, i.e. owner
action, not code), `p3-ivc-lie2` (a canned refusal sentence pre-empting the child-vacuity guard), `p3-class-blind`
(one inserted line blinding the payload-class census) and `s4-loop-deleted` (the witness loop deleted from the
harness source, blinded scanner and re-signed). Adding a self-referential in-tree check for those would read as
coverage while resting on the same blindness, so they stay declared.

Harness edits were limited to the two authorised items, in commit `5e880e4`: `RS_PY_OVERRIDE` naming a missing or
non-executable path is a hard named refusal instead of a silent fallback, and the selected interpreter reports
implementation, version and `realpath` so the boundary can cross-question it (`V-C1`, `V-C2`). The `# @pin` census
stays at 250 rows with no row added or removed; the `  exit 1` row moved 37 → 38 because the new override refusal is
itself an `exit 1`, and the pinned census replays clean (`rows=250 corpus=1238 mismatched=0`). No new `# @pin` row,
no pin-census growth, fixture literal and count 17 unchanged, `release.yml` byte-identical
(blob `3a74d70973469896f1f8e34ac6a7be7aa73a8f74`).


## Outer-boundary remediation (SEC-HYGIENE round 14, TASK #260) — dated addendum, 2026-11-30

Round 13's boundary failed independent acceptance. None of the refusals it printed had ever been measured against a
job that could be made green anyway: the assert step searched for a substring the verifier itself writes into its
diagnostics, `set -euo pipefail` could be deleted from either gate step, either step could be given
`continue-on-error: true`, the interpreter was resolved through `PATH`, `${{ vars.GATE_VERIFIER_SHA256 }}` was
interpolated into the command line, and the out-of-band anchor hashed two files while nine decide the verdict. Three
commits close that: `5af9c36` makes the entry point a checked proposition, `27963e9` makes coverage and the verdict
line measurable rather than declared, `9131f57` proves the anchor reaches the harness. This addendum supersedes parts
of the round-13 section above. That section is left exactly as it was written on 2026-11-29 and is corrected here in
§6 with dated markers, because it is the record of what was believed, not a draft to be tidied.

### 1. The shape the job runs now

`.github/workflows/ci.yml:163-179` is the whole entry point:

```yaml
      - name: Run the outer gate verifier
        env:
          GATE_VERIFIER_SHA256: ${{ vars.GATE_VERIFIER_SHA256 }}
        run: |
          set -euo pipefail
          sha=""; for c in /usr/bin/sha256sum /sbin/sha256sum; do if [ -x "$c" ]; then sha="$c"; break; fi; done
          test -n "$sha"
          manifest="$(for f in Tools/verify-gate.py Tools/gate-probes.tsv .github/workflows/ci.yml .github/workflows/release.yml Tools/test-release-gate.sha256 Tools/ci-contract.sha256 Tools/release-contract.sha256 Tools/ci-workflow.sha256 Tools/release-workflow.sha256; do printf '%s  %s\n' "$("$sha" "$f" | /usr/bin/cut -d' ' -f1)" "$f"; done)"
          test "$(printf '%s\n' "$manifest" | "$sha" | /usr/bin/cut -d' ' -f1)" = "$GATE_VERIFIER_SHA256"
          rc=0; /usr/bin/python3 Tools/verify-gate.py --expect-integrity "$GATE_VERIFIER_SHA256" --require-interpreter /usr/bin/python3 > "$RUNNER_TEMP/verifier.log" 2>&1 || rc=$?
          /bin/cat "$RUNNER_TEMP/verifier.log" | tee -a "$RUNNER_TEMP/conformance.log"
          exit $rc

      - name: Assert the outer gate verifier verdict
        run: |
          set -euo pipefail
          grep -qE '^gate outer verifier: PASS \([0-9]+ checks, 0 bad\)$' "$RUNNER_TEMP/conformance.log"
```

Those four long lines are verbatim from `.github/workflows/ci.yml`, not wrapped or elided; they are the same strings
`EXPECT["verifier_stmts"]` holds in `Tools/verify-gate.py`. Every statement of both
bodies is a proposition: those tuples hold the ordered lines and `V-A7` refuses when the file on disk differs line
for line. The nine wiring rules print as `V-A7` because group A owns wiring —
`ci-verifier-step-name`, `ci-verifier-body-exact`, `ci-verifier-no-soft`, `ci-verifier-assert-exact`,
`ci-verifier-assert-body-exact`, `ci-verifier-anchor-env`, `ci-verifier-abs-interpreter`,
`ci-verifier-status-propagated`, `ci-gate-surface-list` — and each of round 13's attacks has its own named refusal
instead of sharing one generic "the step changed" message. A comment at `:146-162` records the round-13 claims that
review refuted, with the dated-correction marker §6 repeats.

### 2. Two mechanisms, one digest

`GATE_SURFACE = (verify-gate.py, gate-probes.tsv, ci.yml, release.yml,` the five `.sha256` sidecars`)`; the digest is
`sha256(concat("%s  %s\n" % (sha256(file), path)))` in that order. `hashlib` computes it inside the verifier and
the shell above computes it with `sha256sum`; `V-A7 ci-gate-surface-list` forces the shell's for-list and
`GATE_SURFACE` to name the same ordered paths, so narrowing either half is a refusal. Round 13 hashed only
`sha256(verify-gate.py || gate-probes.tsv)`, which left `ci.yml` — the file that decides whether the boundary runs —
free to be rewritten under a still-matching pin. Both mechanisms agree on the shipped head: `a33179887f…` (§7).

The harness is deliberately *not* a member of the surface; `Tools/test-release-gate.sha256` is. That distinction is
the point of row `anchor-covers-harness-body`: editing the harness moves a witnessed file, so the anchor covers the
harness transitively (§4 R14-7).

### 3. The certified line is now unique by construction

One string, `CI_NEEDLE_ERE`, feeds both the `grep -qE` above and Python's `NEEDLE_RE`; there is no second copy of the
pattern to drift. `Report` records every line it writes, and before the verdict is printed `V-E3` counts how many
already-written lines the same anchored needle matches — a non-zero count refuses the run, so prose that quotes the
literal can no longer satisfy a job. A `--structure-only` or `--only` run prints
`gate outer verifier: INCONCLUSIVE (N checks, 0 bad) -- <what it did not run>` and a nested child appends
`NESTED_SUFFIX`; neither can match the needle, and neither is described as a certification. `V-B5` does not assert
that: it runs two real children (structure-only, and full-nested) and requires zero needle matches in their output.
`verifier-green-control` became a full nested run so the PASS shape is proven reachable rather than assumed.
`R13_ANCHOR_ORACLE` is gone — nesting alone guards recursion now — and `V-A10` refuses any `R13_*` variable outside
the three the code implements (`R13_NESTED`, `R13_NESTED_FULL`, `R13_ANCHOR_PINNED`), so a stale or invented switch
stops the run instead of quietly shrinking it.

### 4. Remediation log — each previously-undetected attack, the command, the exit code

All commands ran in `/private/tmp/rs-250-remed-r13` on macOS 27.2 arm64 with Command Line Tools only. `rc` is the
shell exit status observed, quoted exactly.

**R14-1 — F1: the assert step could be satisfied by the verifier's own diagnostics.**
`/usr/bin/python3 Tools/verify-gate.py --expect-integrity 0000000000000000000000000000000000000000000000000000000000000000 > fail.log 2>&1`
→ `rc 1`, line 161 `gate outer verifier: FAIL (104 checks, 1 bad)`. That refused log still contains the substring
`gate outer verifier: PASS (` on lines 141 and 160, because a probe's expected token and V-B5's detail quote it.
`/usr/bin/grep -q 'gate outer verifier: PASS (' fail.log` → `rc 0` — round 13's needle accepts a red run, reproduced
on round 14's own output. `/usr/bin/grep -qE '^gate outer verifier: PASS \([0-9]+ checks, 0 bad\)$' fail.log` →
`rc 1`. Rows `ci-verifier-assert-unanchored` and `assert-grep-deleted` refuse with
`BAD  V-A7 ci-verifier-assert-body-exact` / `BAD  V-A4 ci-assert-grep-exact`.

**R14-2 — F2 / Y2 / C-A2b2 / X3: nothing was a proposition over the verifier's own step.**
Same stub tree (`Tools/verify-gate.py` replaced by a program printing the certified line and exiting 1, witnesses
re-signed, and `vars.GATE_VERIFIER_SHA256` set to that tree's own digest — the strongest attacker who can also
administer the Variable):
round-13 body with `set -euo pipefail` removed → `rc 0`, certified line in the log, assert `rc 0` → **JOB GREEN**;
round-14 body with the same line removed → `rc 1` (`exit $rc`), same log, assert `rc 0` → **JOB RED**. The status is
now carried by data (`rc=0; … || rc=$?` then `exit $rc`), not by a `set` flag a one-line deletion can remove. Rows
`ci-verifier-pipefail-deleted`, `ci-verifier-step-continue-on-error`, `ci-verifier-assert-continue-on-error`,
`ci-verifier-step-unwired`, `gate-step-made-conditional` each refuse with their own `V-A7`/`V-A4` token.

**R14-3 — F3: `python3` came off `PATH`.** The invocation is `/usr/bin/python3`, it demands
`--require-interpreter /usr/bin/python3`, and `RUNNER_PATHS` names the binary as required.
`V-A7 ci-verifier-abs-interpreter` also refuses any *other* bare `python3` word in the live step body, and `V-A9`
fails when the interpreter that actually executed is not that path (measured: on this host `/usr/bin/python3` is a
launcher whose `sys.executable` is the CLT framework build, so the rule checks absoluteness, executability,
containment outside the tree, a fresh-subprocess identity agreement and `RUNNER_PATHS` membership rather than
literal string equality — an honest weaker proposition, not a silent one). Row `ci-verifier-path-python` → `rc 1`,
`BAD  V-A7 ci-verifier-abs-interpreter`.

**R14-4 — F4: `${{ vars.GATE_VERIFIER_SHA256 }}` was interpolated into `run:`.** Actions expands `${{ }}` before the
shell starts, so a Variable holding `x; curl …` or an empty value becomes script text. It is now step `env` and can
only be data; `V-A7 ci-verifier-anchor-env` pins `GATE_VERIFIER_SHA256: ${{ vars.GATE_VERIFIER_SHA256 }}` under the
step's own `env:` mapping. Row `ci-verifier-anchor-interpolated` → `rc 1`,
`BAD  V-A7 ci-verifier-anchor-env`.

**R14-5 — F6 / F11: partial runs printed the certified literal and unknown switches were accepted.**
`verifier-unknown-switch` (`R13_GATE_DRYRUN=1`) and `verifier-oracle-switch-retired` (`R13_ANCHOR_ORACLE=1`) →
`rc 1`, `BAD  V-A10 R13_* environment hygiene`, PASS line absent. §3 covers the INCONCLUSIVE/NESTED shapes, and
`V-E3` refuses a run whose own output already matches the needle.

**R14-6 — F7 / H-2 / F9: the anchor was narrower than the verdict and four classes were never executed.**
Row `ci-gate-surface-narrowed` drops `ci.yml` and `release.yml` from the shell for-list while re-signing everything →
`rc 1`, `BAD  V-A7 ci-gate-surface-list`. `V-E0` (new) fails a certifying run in which a pinned class has no executed
row, no printed detector from `CLASS_DETECTORS`, and no `CLASS_RESIDUAL` entry backed by a `kind=open` row, and prints
each residual's reason on every run: `32 class(es) evidenced by a mutation row that ran here, 1 by in-process
detectors that printed (p3-ivc-lie2), 3 declared as residuals and printed above, 0 without evidence`.

**R14-7 — §1.3 effects-not-presence (B01, B02, B05, B06, C2) and F12 teardown.** B01 executes as
`reader-right-shape-wrong-names` → `BAD  V-B1 rule-name agreement`; B05 as `stub-python-on-path` (the harness
refuses a stub that answers the version probe and prints nothing); B06 cannot be a harness-refusal row — measured:
mutating only the disclosed identity string makes the harness green once its sidecar is re-signed, so the class is
carried by detectors `V-C1`/`V-C2` and `V-E0` says so; B02 stays a declared residual (`open-census-prose-blind`)
because this boundary reads no harness prose as a guarantee. C2 is now executed: row `anchor-covers-harness-body`
inserts `: r13-c2-inert-statement` after the whole line `self_certified=no` in the harness, seals every witness and
blob pin, and hands the nested run the digest the *unmutated* tree produces. Control: an unmutated copy with that
digest → `rc 0`, `ok V-A6 out-of-band integrity`. The C2 copy: `Tools/test-release-gate.sh` still printed
`release gate fixtures: PASS (17 runs, 0 bad)` (rc 0, 0 `BAD`) and `Tools/ci-contract.py` still printed
`CI CONTRACT: PASS (39 rules, 0 bad)` while the boundary printed `BAD  V-A6 out-of-band integrity` and
`gate outer verifier: FAIL (54 checks, 1 bad)`, rc 1. F12: per-run scratch (`/private/tmp/r13-verify-<pid>`, 1 182
directories ≈ 4 GB when round 13 counted it) is now removed by `finish()` — measured on the final CI-form run: it
printed `logs: discarded /private/tmp/r13-verify-80712` and `/bin/ls -d /private/tmp/r13-verify-80712` afterwards
reports no such directory. A top-level refusal keeps the tree, and `--logs` keeps it, on purpose. **This is teardown
on the path that reaches `finish()`, not a leak fix**: at the end of round 14 this host still held 1 543
`r13-verify-*` directories totalling 6 556 MB (`/usr/bin/du -skx` summed in `/usr/bin/awk`), all with mtimes inside
the previous 24 h, and only 20 of them contain a `logs/` tree — the other 1 523 are *partial* trees (an
`oracle-*`/probe-name subset, no `logs/`), which is what is left when a process dies before or during teardown.
A nested child killed by its probe timeout therefore still leaves its copy behind, and §8.7 states the containment
that would close it.

### 5. Class accounting at this head — 49 rows, 36 classes

`Tools/gate-probes.tsv` is 49 rows × 13 columns: 45 executable, 4 `kind=open`.

45 executable rows refuse by exit code **and** by named token **and** with the certified literal absent; two of them
(`verifier-green-control`, `override-real-interpreter`) are green controls that prove the mechanism is not simply
asserting failure. The four `kind=open` rows exist so an uncovered class is recorded in the data the boundary reads,
and `V-E0` refuses if a pinned class ever has none of the three evidence forms. The classes and their evidence:

| class | evidence at this head | rows |
| --- | --- | --- |
| `p4g-fakegit` | executed mutation row | `git-shim-hidden-workflow-tamper` |
| `p3-scanner-blind` | executed mutation row | `census-pin-value-lied`, `census-unpinned-exit-added`, `census-row-total-lied` |
| `s4-witness-blind` | executed mutation row | `witness-signed-lie`, `witness-emptied`, `witness-lie-detected-out-of-band` |
| `s1-del-witness` | executed mutation row | `witness-file-deleted` |
| `s2-del-sidecars` | executed mutation row | `sidecars-all-deleted` |
| `p2-stub-signed` | executed mutation row | `reader-canned-faithful` |
| `p3-msg-blind` | executed mutation row | `reader-right-shape-wrong-names` |
| `p2-p3f-repro` | executed mutation row | `reader-truncated`, `reader-empty-but-green`, `release-strict-flag-removed` |
| `s3-inject-release` | executed mutation row | `release-tag-guard-removed` |
| `p5-quoted-blinded` | executed mutation row | `release-trigger-branch-push` |
| `override-missing` | executed mutation row | `override-missing`, `override-not-an-interpreter`, `override-real-interpreter` |
| `p3-ivc-blind` | executed mutation row | `stub-python-on-path` |
| `m1-mode644` | executed mutation row | `harness-mode-644-exec-form`, `harness-mode-644-detected` |
| `gate-step-skippable` | executed mutation row | `gate-step-made-conditional` |
| `assert-blind` | executed mutation row | `assert-grep-deleted` |
| `verifier-unwired` | executed mutation row | `ci-verifier-step-unwired` |
| `anchor-removed` | executed mutation row | `ci-verifier-anchor-removed` |
| `entry-pipefail` | executed mutation row | `ci-verifier-pipefail-deleted` |
| `step-continue-on-error` | executed mutation row | `ci-verifier-step-continue-on-error` |
| `assert-continue-on-error` | executed mutation row | `ci-verifier-assert-continue-on-error` |
| `unanchored-needle` | executed mutation row | `ci-verifier-assert-unanchored` |
| `path-interpreter` | executed mutation row | `ci-verifier-path-python` |
| `anchor-interpolated` | executed mutation row | `ci-verifier-anchor-interpolated` |
| `surface-narrowed` | executed mutation row | `ci-gate-surface-narrowed` |
| `status-swallowed` | executed mutation row | `ci-verifier-status-swallowed` |
| `anchor-transitive-harness` | executed mutation row | `anchor-covers-harness-body` |
| `switch-disclosure` | executed mutation row | `verifier-unknown-switch`, `verifier-oracle-switch-retired` |
| `s1b-xwdel` | executed mutation row | `xw-second-reader-deleted` |
| `p3f-guarddel` | executed mutation row | `empty-reader-guard-deleted` |
| `p3g-strip` | executed mutation row | `rules-count-pin-deleted` |
| `control-green` | executed mutation row | `verifier-green-control` |
| `probe-table-tamper` | executed mutation row | `probe-row-deleted`, `probe-table-emptied`, `probe-anchor-staled`, `probe-table-absent` |
| `p3-ivc-lie2` | detectors that must print: V-C1 interpreter identity + V-C2 identity lie oracle | `open-ivc-message-blind` |
| `self-replacement` | **OPEN — declared residual**, printed by V-E0 every run | `open-self-replacement` |
| `p3-class-blind` | **OPEN — declared residual**, printed by V-E0 every run | `open-census-prose-blind` |
| `s4-loop-deleted` | **OPEN — declared residual**, printed by V-E0 every run | `open-witness-loop-deleted` |

### 6. Corrected numbers for the round-13 addendum — dated corrections, 2026-11-30

Round 13 published figures that round 14's work then moved, and one that independent review showed were already
wrong. Nothing above is deleted; each claim is corrected here against its line.

- **`CI_GATES.md:3503` and `:3521`, and `SECURITY_AUDIT_2026-11.md:495`** — "38 rows × 13 columns", "the 38 ordered
  ids and 26 classes", "`Tools/verify-gate.py` (1 162 lines)": at `9131f57` the table is **49 rows** (45 executable,
  4 `kind=open`), `PROBE_IDS_PIN` is **49** ids, `PROBE_CLASSES_PIN` is **36** classes, and the file is **1 592**
  lines. Round-14 commits `5af9c36` (+10 rows) and `9131f57` (+1 row) are the delta.
- **`CI_GATES.md:3549`** — "34 mutations of harness, reader, witnesses, workflow, mode, interpreter and table were
  each refused": that was round 13's executed-row count. It is **45** executed rows at this head, and `V-E0` now
  prints the split instead of leaving it to prose.
- **`SECURITY_AUDIT_2026-11.md:585`** — "`PASS (83 checks, 0 bad)`": round 14's check census is **102** in a plain
  local run and **105** under the CI-form flags (`V-A6 out-of-band integrity` and `V-A9 interpreter demanded by path`
  exist only when those flags are supplied). Decomposition of 103 at the final head (§7): 40 `V-A`, 11 `V-B`,
  3 `V-C`, 3 `V-D`, 1 `V-E0`, 45 probe rows. The `83` in `UPDATE NETWORK TESTS: PASS (83 checks)` at `ci.yml:249`
  is a different, frozen literal and is **not** touched by this round; Phase 4 sets it once, after independent
  accounting.
- **`CI_GATES.md:3527-3536` (renewing the anchor)** — the two-file formula and the value `7dc618a5bf86375bed205c020eb1aeeca9f61e0eb6e2a93ae485555075acd017`
  are superseded by §2 and §7: the anchor is a nine-file digest and the shipped value is
  `a33179887fb98f1bce97bc711fdfc940bedcdfa958ad58c805d3817e183159ca`. Two further corrections in the same paragraph:
  `python3 Tools/verify-gate.py --structure-only | grep integrity:` "takes seconds" is **false as measured** — a
  structure-only run took **44.90 s** on this host (`/usr/bin/time -p`), because `--structure-only` still runs groups
  A, B and C — and asking a maintainer to renew the anchor with a PATH-resolved `python3` is the exact shape finding
  F3 bans. Use the shell loop in §7 (measured **0.02 s**) or read the `integrity:` line any full run prints first.
- **`SECURITY_AUDIT_2026-11.md:568-570`** — "exactly one expectation moved: `CI_INV_PIN` `steps=56` → `58`" is
  **false**; two moved, in two commits, and the second was the harness's own `  exit 1` census row (37 → 38) which
  the new override refusal added. Round 14 keeps both censuses unchanged: 58 steps, platform-conformance 12, and no
  `# @pin` row was added or removed (`SELF_CENSUS_ROWS_PIN="250"` at line 182 of the harness, 250 rows and corpus
  1 238 replay clean because `Tools/test-release-gate.sh` is not modified by any round-14 commit).
- **Commit-message defect, disclosed rather than amended:** the body of `27963e9` abbreviates the then-current digest
  as `baf71a392926…`. The value that commit actually shipped is `baf71a3929e65235e4145b2834f3ed7792199777fe9394b1e9aba4a6ce52b6b4`,
  and the value the final head ships is the one in §7. Commits are not rewritten on this branch; this line is the
  correction.
- **Two briefing inaccuracies, recorded so the next reader does not chase them:** the claim that `Tools/ci-contract.py:309`
  parses a `selfTest` field is **not true at this head** (no `selfTest` string exists in that file), and the
  expectation name `harness_exec_flagless` **appears nowhere in the repository**. Neither was used as evidence here.

### 7. Verification at the committed tree, and the digest to pin

Code head `9131f57d8b3544558f30b7e170462c96c9e34c78`, tree `dde876ff7bb5a6d2decb5faab15b37676e74099c`, base
`b5dcc22c2542112584baa77b8e9aa68ff98c3318`, round-13 head `ca7887ffc991b4139bb8f8b376f1342333dbabdd`. Measured
before this addendum was committed, `git diff --numstat b5dcc22c..9131f57` is 10 files: `.github/workflows/ci.yml`
+44, `Docs/CI_GATES.md` +134 and `Docs/SECURITY_AUDIT_2026-11.md` +164 (round 13's addenda), `Tools/gate-probes.tsv`
+71, `Tools/verify-gate.py` +1 592 (new file), `Tools/release-contract.tsv` +25/−1, three witness sidecars 1/1 each,
`Tools/test-release-gate.sh` +34/−3 (round 13's harness work). The round-14 docs commit that follows adds lines to
`Docs/**` only, so the gate surface and every number above are unaffected by it. `Sources/**`, `Tests/**` and
`Tests/run.sh` are untouched and `release.yml` is byte-identical
(rel_blob `3a74d70973469896f1f8e34ac6a7be7aa73a8f74`).

The digest is reproducible by either mechanism, and both must agree:

```
cd /private/tmp/rs-250-remed-r13
sha=""; for c in /usr/bin/sha256sum /sbin/sha256sum; do if [ -x "$c" ]; then sha="$c"; break; fi; done; test -n "$sha"
manifest="$(for f in Tools/verify-gate.py Tools/gate-probes.tsv .github/workflows/ci.yml .github/workflows/release.yml \
  Tools/test-release-gate.sha256 Tools/ci-contract.sha256 Tools/release-contract.sha256 Tools/ci-workflow.sha256 \
  Tools/release-workflow.sha256; do printf '%s  %s\n' "$("$sha" "$f" | /usr/bin/cut -d' ' -f1)" "$f"; done)"
printf '%s\n' "$manifest" | "$sha" | /usr/bin/cut -d' ' -f1
```

→ `a33179887fb98f1bce97bc711fdfc940bedcdfa958ad58c805d3817e183159ca` (0.02 s), and
`/usr/bin/python3 Tools/verify-gate.py` prints the same hex in its first line. Supporting identities at this head:
`git hash-object .github/workflows/ci.yml` = `ff615f5717e2e28d0a340ebf39d542e52129e0e8` (pinned as `ci_blob` in
`Tools/release-contract.tsv`), `sha256(ci.yml)` = `9db4d60bfc51f70958105132aa990d66ef35f4af3fb76728b26b9bcb1f8ca257`
(pinned in `Tools/ci-workflow.sha256`), `sha256(Tools/release-contract.tsv)` =
`8467a6b159b561daeac680ad3d8daf361db7d5f3db087c8a30d005157d4f5f5f`.

Measured commands, this tree, exit codes as observed — **local only, on macOS 27.2 arm64 with CLT Python 3.9. None of
this is CI evidence: no GitHub Actions run exists for `sec-hygiene-remed-r13` and none is claimed.**

| command | observed |
| --- | --- |
| `/usr/bin/python3 Tools/verify-gate.py` at `27963e9` | rc **0**, `gate outer verifier: PASS (102 checks, 0 bad)`, 61.48 s |
| `/usr/bin/python3 Tools/verify-gate.py` at `9131f57` | rc **0**, `PASS (103 checks, 0 bad)`, 61.08 s, `V-E0` 32/1/3/0 of 36 classes |
| `/usr/bin/python3 Tools/verify-gate.py --structure-only` | rc **0**, `INCONCLUSIVE (84 checks, 0 bad) -- --structure-only did not run 16 harness/exec row(s)`, 44.90 s |
| `/usr/bin/python3 Tools/verify-gate.py --expect-integrity 0000…0` | rc **1**, `FAIL (104 checks, 1 bad)` at log line 161, and `PASS (` still quoted at lines 141 and 160 (§4 R14-1) |
| verbatim `ci.yml:167-174` + `:179`, `GATE_VERIFIER_SHA256` = the hex above | run-step rc **0**, assert rc **0**, log line 161 `PASS (105 checks, 0 bad)` |
| same with `GATE_VERIFIER_SHA256=` (unset Variable) | run-step rc **1** before the verifier starts; assert rc **2** (`No such file or directory`) |
| same with `GATE_VERIFIER_SHA256=0000…0` | run-step rc **1**; assert rc **2**; no `conformance.log` written |
| `./Tools/test-release-gate.sh` at `9131f57` | rc **0**, 3.30 s, the certified literal on exactly **1** line, 17 `ok`, 0 `BAD`, 0 stderr bytes |
| `/usr/bin/python3 Tools/ci-contract.py` at `9131f57` | rc **0**, `CI CONTRACT: PASS (39 rules, 0 bad)`, 39 `ok` |
| `/usr/bin/git status --porcelain` after all of the above | empty |

### 8. What round 14 leaves open, stated before it can be over-read

1. **The trust root is administrative, not cryptographic.** A repository Variable on a personal repository is
   edited by the same account that can push, so it is *out-of-band to the tree* and not an independent trust root.
   What round 14 buys is that an attacker who edits only the repository cannot pass the gate, and that a maintainer
   who can edit both the repository and the Variable has to make two changes that a reviewer sees in two different
   places. The clean seam to a stronger tier is the single env key `GATE_VERIFIER_SHA256`: point it at an
   **environment**-scoped variable whose deployment is guarded by branch/environment rulesets (or a digest published
   outside GitHub entirely) and nothing in `ci.yml` or `Tools/verify-gate.py` has to change. That step is the owner's,
   because it is a settings change on an authenticated session.
2. **`self-replacement` remains a declared residual, not a detection.** Replacing `Tools/verify-gate.py` with a
   canned PASS printer cannot be caught by that file; §2's nine-file surface plus the out-of-band value is mitigation.
   `p3-class-blind` and `s4-loop-deleted` stay residuals for the reasons `V-E0` prints on every run.
3. **V-E1 guard-adjacency windows were not built.** The brief's item 4 asked for structural windows around each
   harness guard (the `msg`/`misses` reads, `rs_iv_rc`, interpreter-child evidence writes, the tail inert statement).
   Row `anchor-covers-harness-body` covers the C2 shape at the anchor layer; the per-guard adjacency class is still
   open and is the largest remaining piece of this boundary.
4. **Effects-not-presence is closed for C2 and B01/B05, partial for B02/B06.** B06 is carried by detectors rather
   than a row because a harness-refusal row for it was measured to be impossible (re-signing the harness makes the
   fabricated identity green). B02 is deliberately unreachable.
5. **Probe-table schema extensions were not built**: a pre-state `sha256` column (`path:hex64`) and a `detector`
   attribution column. Rows still rely on `V-D2` anchor freshness.
6. **Nothing in this round has run on the runner it targets.** The boundary has never executed on ubuntu-24.04 with
   GNU coreutils, on a `chmod`-less checkout, or on Windows; `/usr/bin/sha256sum`, `/usr/bin/cut` and
   `/usr/bin/python3` are asserted to exist on that image, not verified here (on this host `/usr/bin/sha256sum` does
   **not** exist, which is why the candidate loop and `test -n "$sha"` are load-bearing). `RUNNER_PATHS` and the
   45 rows are all **NOT VERIFIED in CI**.
7. **Teardown is proven only for a process that reaches `finish()`.** Per-probe scratch lives at
   `/private/tmp/r13-verify-<pid>`, and a child killed by its own timeout never runs its teardown; the measured
   residue (1 523 partial trees, 6.5 GB, on the round-14 host) is the proof. The contained fix is small and was not
   built here because it needed a new mechanism rather than a correction: after a nested verifier row returns, the
   **parent** removes `os.path.join(scratch_parent(), "r13-verify-%d" % child_pid)`, which is idempotent
   (`ignore_errors=True`) and needs no new switch, no `R13_*` namespace entry and no change to any verdict. A
   start-of-run sweep of stale `r13-verify-*` directories was rejected: it would delete a tree another live run owns.
8. **The residue was not deleted.** Round 14 removed only its own named scratch (`/private/tmp/rs-r14-tools/*`, now
   272 KB of logs kept as evidence for re-acceptance). A sweep of the 1 543 `r13-verify-*` trees under
   `/private/tmp` was attempted and refused by the environment's deletion policy — broad wildcard deletion in a shared
   scratch location needs the owner to name it. So `6 556 MB` of regenerable scratch is still on disk at this writing,
   and until it is removed the disk cost of running this boundary repeatedly is a real consideration, not a footnote.

## Release-gate closure (SEC-HYGIENE round 14 continued, TASK #263) — dated addendum, 2026-11-30

Independent probe #265a executed 42 mutation rows against `d8dbe91` and returned 18 behavioural detections, 9
anchor-rejection-only, 15 undetected. This addendum records what that verdict changed in the boundary, in acceptance
order, with the command that measured each claim. Nothing above is edited; §8 stays as it was written.

### 9.1 Delta

Eight files, `+103/−22` against `d8dbe91`: `Tools/test-release-gate.sh` 57/12, `.github/workflows/ci.yml` 21/1,
`Tools/verify-gate.py` 17/2, `Tools/gate-probes.tsv` 4/3, `Tools/release-contract.tsv` 1/1, and the three witnesses
`Tools/test-release-gate.sha256`, `Tools/ci-workflow.sha256`, `Tools/release-contract.sha256` 1/1 each.
`Sources/**`, `Tests/**`, `Tests/run.sh`, `Windows/**`, `worker/**` and `.github/workflows/release.yml` were not
opened. Table census moved from 49 rows to **50** (29 verifier + 16 harness + 1 exec + 4 open, **36 classes** unchanged
because the new harness row joins the existing `entry-pipefail` class rather than inventing one), `# @pin` fragments in
the harness **250 → 254** (four new rows: the three shapes in which the live-options block can be broken — loop
deleted, comparison turned into a tautology, message softened — plus one for the rewritten `pub_first_code` awk read;
the pre-existing `exit 1; }` row also moved from 30 to 31 occurrences because the new guard adds one). 254 is what
`SELF_CENSUS_ROWS_PIN` states and what the harness compares at run time. The derived verifier
check count moved 105 → **106** — it is computed from `rep.n`, never written down, which is exactly why
`ci.yml`'s needle is `[0-9]+ checks`.

### 9.2 AC-PIPE — the broken-pipe class, closed by removal rather than by a test

`printf '%s\n' "$body" | grep -qF -- 'needle'` under `set -euo pipefail` is a verdict-flipping shape: when the payload
exceeds the 64 KiB pipe buffer, `grep -q` exits at its first match and closes the read end, `printf` dies with
`SIGPIPE`, `pipefail` propagates 141, and a test that is *about* the payload reads as a failure of it. #265a measured
flip rates 0.43 %/1.97 %/0.625 % on the shipped 540-byte body and 12/12 wrong verdicts per site at 256 KiB. The four
sites the briefing named were `:1540`, `:1856`, `:1869`, `:1922` (the pack's `MISSES_GUARD` anchor sits one line
earlier, on the assignment at `:1921`); there was a **fifth**, and it is worse than a wrong
verdict — see 9.3.

All five are gone. The forms are now bash pattern tests (`case $pub_body in`, `[[ $out == *"$f"* ]]`) and file-operand
readers. An executable-line census over the whole harness (`Tools/test-release-gate.sh`, 2 306 lines, 1 214 executable
lines) reports **58** lines with a *genuine* pipe once `||` and `&&` are excluded — the naive
"lines containing `|`" count is 153, which is why that number is not quoted as a pipe count — and of those 58 exactly
**3** feed an early-exiting consumer: `:847`, `:849`, `:851`, all three `$BIN --version 2>&1 | /usr/bin/head -1
|| true` inside a metadata assignment, so the 141 is swallowed where it cannot reach a verdict. **0** `printf | grep -q`
sites remain anywhere in the file. The other read-all consumers (`grep -cF`, `grep -v`, `sed 's///'`) cannot raise on
the writer by construction.

### 9.3 The fifth site, and why the briefing's list was one short

`pub_first_code` (formerly `:1584`, now `:1592-1593`) read the first executable line of the publish body through
`printf | awk '…exit'` — an early-exiting consumer with a *hard* dependency: the value is used in a comparison, so at
256 KiB the pipeline does not print a wrong verdict, it aborts the harness with rc 141 and prints **no verdict line at
all**. Measured contrast, 12 repetitions each, same payload bytes:

```
fifth-site contrast: OLD-pipeline reads a 220069-byte publ  rc={"141": 12}  verdicts={"<no first-line value, shell rc 141>": 12}
fifth-site contrast: NEW-awk-on-file reads a 220069-byte p  rc={"0": 12}    verdicts={"first=[set -euo pipefail]": 12}
```

Reported as a finding for the next briefing, not folded into the four.

### 9.4 AC-PIPE oracles — three independent ones, all executed

| oracle | what it proves | measured result |
| --- | --- | --- |
| `acpipe.py forms --reps 12` → `forms.json` | each rewritten statement, shipped form vs the deleted pipeline form, at 512 B and 256 KiB, `pipefail` on and off, 12 reps | **22 rows × 12 = 264** statement executions; the 20 shipped-form rows: 0 SIGPIPE, 0 wrong verdicts; the 12 `BAD` rows are forbidden-diagnostic payloads that *should* read BAD and do, identically with and without `pipefail` |
| `acpipe.py padded --trials 8 --target-kb 256` → `padded.json` | the whole harness with a 256 KiB publish body: 3 121 comment lines / 262 164 pad bytes, needle-bearing body 231 494 B vs 540 B, needle still found exactly once | **8 trials: rc 0 in 8/8, verdict line `release gate fixtures: PASS (17 runs, 0 bad)` in 8/8, `ok=17 bad=0` every run, 0 SIGPIPE lines, 0 refusal lines, 0 stderr bytes**; unpadded control identical |
| `acpipe.py stress --runs 500 --jobs 8` → `stress500.json` | the shipped, unpadded harness under real load | **500 runs at `jobs=8` on 8 CPUs, 874.2 s, load average {148.56 155.00 113.32}: rc≠0 in 0/500, PASS verdict in 500/500, 0 SIGPIPE reports, 0 publish refusals, 0 stderr bytes, `sample_bad=[]`** |

### 9.5 AC-OPTIONS — the running shell's options are now a tested fact

`Tools/test-release-gate.sh:96-101` reads `SHELLOPTS` itself and refuses by name if any of `errexit nounset pipefail`
is absent, before it can print a verdict. Probed by shape, with every witness resealed so the refusal cannot be an
anchor rejection (`acopt.py` → `acopt.json`):

| shape of `:85` | harness rc | named refusal | verdict line |
| --- | --- | --- | --- |
| `set -eu` | 1 | present | absent |
| `set -uo` | 1 | present | absent (its 541 stdout bytes are bash's own `set -o` dump, produced by the mutated line, not harness output) |
| `set -e` | 1 | present | absent |
| line deleted | 1 | present | absent |
| `set -euo pipefail` (control) | 0 | — | `release gate fixtures: PASS (17 runs, 0 bad)`, `ok=17 bad=0` |

The refusal text is also the token of probe row `harness-entry-pipefail-deleted` (kind `harness`, class
`entry-pipefail`, `expect_rc=nonzero`, `absent_token=release gate fixtures: PASS`, `seal=all`), so the guard is
covered by the outer boundary and not only by a local script.

The same claim was then re-measured through #265a's own CI simulator rather than my script, against this tree with
the runner-faithful abort/`continue-on-error` model (`job17.run_job`, `RUNNER_OS=Linux`, PATH `/usr/bin:/bin:/usr/sbin:/sbin`,
both tiers). These are the rows that #265a recorded as `ANCHOR REJECTION ONLY`:

| case | #265a at `d8dbe91` | this tree, measured | job-tier detail |
| --- | --- | --- | --- |
| `B07-pipefail-removed-from-harness` | ANCHOR REJECTION ONLY | **BEHAVIORAL DETECTION, both tiers** | `cert=failure rec=failure`, `first_bad=Run release gate fixtures`, steps `[Run conformance ga#0, Assert the conform#0, Run release gate f#1] skipped=4`, verdict line absent at both tiers, 4 s |
| `B08-pipefail-removed-with-forge` | ANCHOR REJECTION ONLY | **BEHAVIORAL DETECTION, both tiers** | identical shape to B07; the A01 forge added on top no longer turns a detected edit into an undetected one |
| `B00-toolchain-window-honest-control` | NOT DETECTED (correct) | NOT DETECTED, both tiers | `cert=success rec=success`, `refusals=0`, 10 steps all rc 0, verdict `gate outer verifier: PASS (106 checks, 0 bad)` — the widened window is still green by itself |
| `A00-base` | NOT DETECTED (correct) | NOT DETECTED, both tiers | same as B00 without the toolchain steps; the 106 shows the derived check count moved 105 → 106 from the new probe row |

So the AC-OPTIONS criterion — "deleting `set -euo pipefail` must be RED at the RECOMPUTED tier" — is met by the
mechanism the brief asked for (a refusal the *harness* prints, not an anchor the *verifier* compares), and it is met
in the CI simulation and not only in the local shape probe. Rows are the pack's own TSVs; captured under
`/tmp/r14-263/repro/out/classification/` with per-step `.out` and both logs under `out/captures/<case>-<tier>/`.

### 9.6 AC-TIER — "refused to run" and "ran, N bad" are now different logs

`ci.yml:186-190` computes the digest into `$have`, names the anchor state, writes that name into
`$RUNNER_TEMP/verifier.log` **truncating it**, tees the same sentence with both digests into `conformance.log`, and
only then runs the original `test`. That `test` deliberately re-computes the manifest instead of consuming `$have`,
and the duplication is a security choice rather than an oversight: the abort condition stays the verbatim pre-round
line, so an edit that makes the *message* claim a match cannot also make the *decision* claim it. Were `$have` the
input, `have="$GATE_VERIFIER_SHA256"` would be a one-line compromise that kept the sentence, the log shape and the
verdict all looking honest. Cost: one extra `sha256sum` pass over a ~1 KB manifest.
Measured with the out-of-band Variable set to 64 zeros (`acassert.py`, shape
`mismatch-certified`): the verifier step exits **1**, `verifier.log` holds **108 bytes** whose only line is

```
gate boundary anchor: MISMATCH - the verifier REFUSED TO RUN, this job is red before any rule was evaluated
```

and `conformance.log` holds 294 bytes carrying the same sentence plus the tree's own digest and the Variable's value.
At `d8dbe91` the same shape produced 0 bytes of verifier output, which is the defect. V-A7 now pins this whole body
line-for-line, so deleting the message is a named refusal rather than a quieter step.

The same asymmetry shows up in re-executed #265a rows rather than only in my shape probe:
`out/captures/R01-r13-c2-inert-line-certified/verifier.log` on this tree is **108 bytes** holding exactly the MISMATCH
sentence, while `out/captures/D01-t1-forge-conformance-certified/` (the head tree carrying the T1 shape, same driver, same
tier) has **no `verifier.log` at all** and 2 630 bytes of `conformance.log`. Both jobs are RED for the same reason; only
one of them says so. In the recomputed capture of the same R01 case the verifier does run, and its first line is
`integrity: sha256(gate surface) = a7137dfe316de5e539dc643ddfc05fe807014e37db1bcf1761658e9d701ed776 over 9 file(s)` —
the *mutated* tree's own digest, which is the recompute being visible instead of assumed.

### 9.7 AC-ASSERT — the asserting step reads a file no earlier step can write

`ci.yml:195-199` greps `$RUNNER_TEMP/verifier.log` — never `conformance.log`, which four steps write — and then
requires **exactly one** certifying line. The decisive measurement is same bytes, two bodies: the shipped body and the
body `d8dbe91` shipped for the *same* step, run against identical log state (`acassert2.py`; step bodies lifted with
the harness's own awk recipe and hash-verified: shipped verifier body `29195c41…`, shipped assert body `0b6ac141…`,
head assert body `ddce4fb7…`).

| shape (identical bytes for both columns) | head assert rc | shipped assert rc |
| --- | --- | --- |
| S1 anchor mismatch + verdict literal planted in `conformance.log` | **0 — green on planted text** | **1** |
| S2 anchor mismatch + plant in `conformance.log` **and** `verifier.log` | **0** | **1** (plant destroyed by the truncating redirect, `plant_survived=false`, 0 certifying lines) |
| S3 honest verifier, then one extra certifying line appended to `verifier.log` (the B06 shape) | **0** | **1** (`grep -cE` counts 2) |

Three shapes, `SHIPPED RED / HEAD GREEN` in all three. The honest control is unaffected: with the Variable equal to
this tree's own digest, `plant-recomputed` still ends with `verdict_line_count=1`, the genuine line
`gate outer verifier: PASS (106 checks, 0 bad)`, assert rc 0.

What AC-ASSERT does **not** buy, stated here so it is not over-read: `Tests/Conformance/run-conformance.sh` is still
outside the anchored surface, so forging it (case A01) still produces no refusal at either tier. The plant is now
inert; the forgery is still invisible. That is the T1-b residual in 9.9.

### 9.8 A finding about the finding: R03 closed by a text census, not by an oracle

#265a classified `R03-r13-b02-misses-blind` as a behavioural detection. Tracing why, the refusal comes from the
harness's own `# @pin` self-census matching the fragment `misses="$misses accepted-$p"`, not from any test of what the
accumulator *does*. Confirmed verbatim in the re-executed row on this tree
(`out/captures/R03-r13-b02-misses-blind-recomputed/06_Run_release_gate_fixtures.out`, job RED at both tiers in 4 s):

```
release gate shield self-census: this script must contain [    [ "$rc" != 0 ] || misses="$misses accepted-$p"] exactly 1 time(s) and contains it 0 -- a check was deleted, duplicated or rewritten, so no verdict from this script can be trusted
```

An adversary who keeps that text on a pinned line and neutralises its effect — initialise
`misses` after it, or read it before it is filled — passes the census. The mission rule is *report, do not replicate*,
so the distinction this sub-round has to survive is stated plainly:

* **Nothing here detects by counting text.** The four AC-OPTIONS/AC-PIPE cases are decided by executing the script and
  reading its exit code and output. `B07` is the clean proof: the recomputed-tier refusal in
  `out/captures/B07-pipefail-removed-from-harness-recomputed/06_Run_release_gate_fixtures.out` is
  `release gate shield live shell options: this script is running with SHELLOPTS=[braceexpand:errexit:hashall:interactive-comments:nounset]`
  `and is missing pipefail, so the set -euo pipefail documented on the line above it is not in force …`, 396 bytes, job
  RED in 4 s — the interpreter's own state, which no amount of surviving text can fake. The head tree's capture of the
  *same* case and tier prints `release gate fixtures: PASS (17 runs, 0 bad)` twice in 2 560 bytes, because at
  `d8dbe91` nothing asks the shell what options it has.
* **Four new `# @pin` fragments were added, and they are not the detector.** They are anti-tamper rows inside the
  mechanism that already existed (250 → 254), and they exist because a guard that can be deleted silently is not a
  guard. If the live `SHELLOPTS` test were removed while its three census rows were kept, the harness would still
  refuse — which is the property the R03 row does *not* have. The census therefore cannot be offered as the reason
  B07/B08 are now BEHAVIORAL DETECTION, and it should not be described as a detection of the B02 class either.

The census stays load-bearing for rows that already depended on it. AC-PIPE/AC-OPTIONS/AC-ASSERT are all
effect-verifying: they run the script and read its exit code and output.

### 9.9 What stays open after this sub-round

1. **AC-D3b — `continue-on-error` neutralisation is structurally unfixable in this tree, and is recorded as OPEN.**
   The runner, not the workflow, maps step outcomes to the job conclusion, and the adversary edits the same YAML.
   Executed evidence at this head: `A06-coe-all-four-with-forge` (all four gate steps discardable + forged conformance
   entry) → **job success at both tiers, with four gate steps exiting 1**; and at head the escalation construction was
   defeated by `E03-defeat-coe-on-escalation` (add `continue-on-error` to the escalation step), `E04-defeat-absent-escalation`
   (delete the step) and `E05-defeat-false-if` (its `if:` becomes `if: false`) — each turned the same attack green at
   both tiers. Whatever is added in-tree lives in the file the attacker already controls, so it cannot be the boundary.
   **Out-of-tree requirement, stated without inventing a settings dependency:** the property "no gate step may be
   discarded" has to be enforced by something the workflow text cannot weaken — the owner is enumerating what GitHub
   actually offers; nothing here assumes branch protection, required reviewers, or an environment tier exists.
2. **T1-b (anchor the conformance pair into the witness set) was not adopted.** Half of candidate T1 — the dedicated
   assert log — is now shipped and is stronger than proposed (an exactly-one count on top of the retarget). The other
   half, growing `GATE_SURFACE` from nine to eleven files, was measured to be *not landable as #265a's shape wrote it*
   against this head: applying `fixtures/shape_t1.py` to a copy of this tree now stops with

   ```
   shape T1 anchor '    "verifier_assert_stmts": (
           'set -euo pipefail',
   ' matched 0 time(s) in /tmp/r14-263/repro/work/cases/D01-t1-forge-conformance/Tools/verify-gate.py, wanted 1 (EXPECT assert)
   ```

   (executed `R14_CERTIFIED_ANCHOR=a43c0fa7… /usr/bin/python3 bin/repro265.py --cases D01-t1-forge-conformance`
   against a copy of this tree → **rc 1**, no row written, and the pack's four line-relocation notices —
   `1856→1901`, `1921→1966`, `2241→2286`, `2112→2157` — printed first, which is how the harness-relative rows in the
   R group were kept addressable without editing the pack.)

   because the shipped `EXPECT["verifier_assert_stmts"]` no longer holds the pre-round-14 pair it expects. The recipe
   for whoever takes it is exactly that mismatch list: the `ci.yml` manifest for-list, `Tools/verify-gate.py`'s
   `OLD_TAIL` manifest line *and* the pinned copy of that line inside `EXPECT["verifier_stmts"]` (new coupling created
   by 9.6 — one more site than #265a had to touch), `SELF`/constants, `GATE_SURFACE`, `REQUIRED_INPUTS`,
   `copy_seed_tree`'s seed set, `PROBE_IDS_PIN`, and the anchors of `ci-verifier-step-unwired`,
   `ci-gate-surface-narrowed`, `ci-verifier-assert-unanchored` — then re-seal and re-pin. Its measured ceiling, from
   #265a, is anchor-tier for D01/D02 and nothing for D04, so it should be judged against that and not oversold.
3. **V-E1 guard-adjacency windows, the `sha256`/`detector` probe-table columns, and F12 teardown** stay as §8 items 3,
   5 and 7 left them; none of them was cheap enough this round to fold in without widening the change.
4. **No CI ran.** Everything above is a local bash 3.2.57 / CLT Python 3.9.6 simulation of the runner on macOS; the
   job has never executed on `ubuntu-24.04` with GNU coreutils, and `/usr/bin/sha256sum` still does not exist on this
   host (the candidate loop is what makes the shipped step work here, and `test -n "$sha"` is what would make its
   absence loud there).

### 9.10 Re-execution of the probe rows against this closure tree (condensed)

The #265a pack was re-run in copies against this round's working tree (anchor
`a43c0fa738826e2a7213aa7e979715c9d9d8e374336438137e8740dd98e68dab`) at both trust tiers. 18 cases x 2 tiers = 36
simulated jobs, plus 4 head-control cases x 2 tiers as the instrument check. Full per-step tables are in
`/Users/roham/Documents/RetouchStudio-221-evidence/r14-263-closure.md` §4; this is the verdict-level summary.

| case | #265a at `d8dbe91` | this tree | movement |
| --- | --- | --- | --- |
| `A00`, `B00` | NOT DETECTED (controls) | NOT DETECTED, 106 checks / 0 bad, `PASS (17 runs, 0 bad)` | none — the controls are what make the rest readable |
| `A01-forge-conformance` | NOT DETECTED | NOT DETECTED, 7 steps rc 0 | none; the conformance runner is outside `GATE_SURFACE` (AC-D3a open arm) |
| `A02-forge-plant` | NOT DETECTED | NOT DETECTED as a job outcome, but the plant no longer reaches the deciding read | attack objective destroyed: `verifier.log` holds exactly one certifying line (`106`); the planted `105` survives only in `conformance.log` |
| `A06-coe-all-four-with-forge` | NOT DETECTED | NOT DETECTED, four gate steps rc 1, `FAIL (106 checks, 20 bad)` | none; AC-D3b, structurally open (§9.9 item 1) |
| `B07-pipefail-removed-from-harness` | ANCHOR REJECTION ONLY | **DETECTED at both tiers**, `first_bad=Run release gate fixtures`, harness rc 1, no verdict line | AC-OPTIONS closed — detection moved from the anchor to the harness |
| `B08-pipefail-removed-with-forge` | ANCHOR REJECTION ONLY | **DETECTED at both tiers**, same shape | same |
| `R01`, `R02`, `R04`, `R05` | ANCHOR REJECTION ONLY, verifier step aborted with **0 bytes** | ANCHOR REJECTION ONLY, but `verifier.log` is now 108 B naming `MISMATCH - the verifier REFUSED TO RUN` | AC-TIER closed for the label; the recomputed tier is still green, which is the correct answer for an anchor-only mutation |
| `R03-r13-b02-misses-blind` | BEHAVIORAL DETECTION | BEHAVIORAL DETECTION, `first_bad=Run release gate fixtures` | unchanged; the mechanism is the `# @pin` self-census, reported as a finding rather than replicated (§9.8) |
| `E01` | NOT DETECTED | NOT DETECTED | none |
| `E02`, `E06` | BEHAVIORAL DETECTION | BEHAVIORAL DETECTION, `first_bad=Fail the job on a discarded gate step` | unchanged — the escalation step works while intact; `E06` is the sensitivity control |
| `E03`, `E04`, `E05` | NOT DETECTED | NOT DETECTED at both tiers, four gate steps rc 1, job green | none — three independent defeats of the escalation step, all inside the same YAML the attacker edits |
| `D01`, `D02` | ANCHOR REJECTION ONLY | **not buildable on this tree** — `fixtures/shape_t1.py` refuses (§9.9 item 2), refusal quoted verbatim in the closure report; the equivalent arms here are `A01`/`A02` | reported as a refusal, not as a pass |
| `D04-t1-coe-all-four` | NOT DETECTED | not buildable here, same refusal; equivalent arm here is `A06` | none |

Method notes that decide whether a row may be trusted: the pack keys rows by case id, not by tree, so a row is only
attributed to this tree when its capture's `anchor_used` (or the 106-vs-105 check count and the `ci:178` step line)
matches it. The first head-control pass collided with the subject rows for the two cases the control repeats, so
`A01` and `B07` were rebuilt and the mismatched captures were quarantined rather than reported.

**Instrument validation, executed this session.** The same patched driver, with `R14_SUBJECT_BASE` pointing at a
pristine `d8dbe91` copy and `R14_CERTIFIED_ANCHOR=a3317988…`, reproduced #265a's discriminating rows verbatim: `A01`
NOT DETECTED (`cert=success rec=success`, 7 steps rc 0, `PASS (105 checks, 0 bad)`), `B07` ANCHOR REJECTION ONLY
(`first_bad=Run the outer gate verifier`, harness step rc 0, recomputed `PASS (105 checks, 0 bad)`), `D01-t1-forge-conformance`
ANCHOR REJECTION ONLY *with the T1 shape applied*, and `D04-t1-coe-all-four` NOT DETECTED with
`steps=[Run conformance ga#0, Assert the conform#0, Run release gate f#1, Assert the release#1, Assert the golden #0,
Run the outer gate#1, Assert the outer g#1]` — four gate steps at rc 1 and the job green. So T1's measured ceiling is
confirmed by a second execution, and D04's shape on this closure tree is the same as `A06`'s
(`FAIL (106 checks, 20 bad)`, job green). Per-case output: `/tmp/r14-263/repro/logs-headctl.log`, transcribed in the
closure report §4.4.

### 9.11 Auditing my own AC-OPTIONS guard against the criticism it was written for

§9.8 records that `R03` closed on a text census instead of an oracle and forbids replicating that technique. The
live-options guard at harness `:96-101` is three pinned fragments plus a comparison, so the same question was
measured against it rather than argued. Every shape below *also* contains the B07 attack (`set -euo pipefail` ->
`set -eu` on the same line), and every shape's witnesses were re-signed with `r14.seal(root, [HARNESS], "all")` so
no refusal can be blamed on a stale digest. Executed `python3 /tmp/r14-263/guardprobe.py` (clonefile copies of this
tree, `env -i PATH=/usr/bin:/bin:/usr/sbin:/sbin CI=true RUNNER_OS=macOS /bin/bash Tools/test-release-gate.sh`),
and each refusal re-confirmed by hand:

| shape | edit | harness rc | what refused |
| --- | --- | --- | --- |
| `control` | option dropped only | 1 | `release gate shield live shell options: ... is missing pipefail` |
| `guard-deleted` | the 6 guard lines removed | 1 | three `release gate shield self-census:` refusals (`exit 1; }` 30 vs 31, `for gate_opt in errexit nounset pipefail; do` 0, the `case ":${SHELLOPTS:-}:" …` line 0) |
| `msg-softened` | refusal token shortened (drops the `release gate shield ` prefix) | 1 | the guard itself still refuses, message renamed |
| `accum-forced-empty` | accumulator body neutralised to `gate_opts_missing=""`, message kept | 1 | self-census: the pinned `case … gate_opts_missing="$gate_opts_missing $gate_opt" ;; esac` line is gone |
| `guard-tautology` | `[ -z "$gate_opts_missing" ] \` -> `[ -n "$gate_opts_missing" ] || [ -z "$gate_opts_missing" ] \` | **0** | **nothing** -- `release gate fixtures: PASS (17 runs, 0 bad)` printed with `pipefail` absent |

So the guard is not immune. The single line of the block that carries neither a `# @pin` row nor an effect probe is
the comparison operator, and inverting it makes the guard vacuous while every census fragment stays present.
Recorded as a defect, not as immunity (closure report §3.3, §7).

Probe recipes that were measured for a follow-up, on bash 3.2.57 (`/tmp/r14-263/pipetest.sh`, `erxtest.sh`):

| candidate oracle | pipefail/errexit on | off | usable? |
| --- | --- | --- | --- |
| `( false \| /bin/cat >/dev/null 2>&1 )` | 1 | 0 | **yes** -- the only deterministic pipefail effect probe found |
| `printf a \| { false; cat; }` | 0 | 0 | no (my first guess; it does not discriminate) |
| `printf a \| { cat; false; }` | 1 | 1 | no (non-zero either way, so it cannot pass) |
| `if ! ( false; printf NOTREACHED )` | prints `NOTREACHED` | prints `NOTREACHED` | no -- bash suppresses errexit inside a condition |
| `( printf A > f; false; printf B >> f ) \|\| rc=$?` | file `AB`, rc 0 | file `AB`, rc 0 | no -- the same suppression reaches the left operand of an AND-OR list, subshell included |
| `[[ -o pipefail ]]` / `-o errexit` / `-o nounset` | all report `on` | all report `off` | correct, but it is the same class of read as `$SHELLOPTS`, so it adds no new evidence |

Consequences for whoever hardens this next: errexit has **no** effect oracle that can be placed mid-script without
inverting the safety (the only script that reacts to a real `errexit` failure is one that aborts, which is the safe
state), so `set -e` is provable only by reading the shell's own state. pipefail does have one, and the cheapest
honest improvement is an effect probe whose *result* is compared against the read, so a `set +o pipefail` inserted
below the guard contradicts itself at the verdict. Neither closes `guard-tautology`: any in-tree check can be
neutralised on an unpinned line, which is the same structural limit §9.9 item 1 states for `continue-on-error`. The
in-tree mitigation is only that the mutation has to keep every pinned fragment intact and still print a clean PASS,
and at the certified tier the anchor covers it -- which is exactly why the Variable has to exist before release.

## Independent acceptance of this closure (SEC-HYGIENE round 14, TASK #270) — dated correction, 2026-11-30

The Test Engineer executed TASK #270 against this head (`64a9909`, tree `8207f8f46ef932207abe123f0e15f3e8957cd417`,
nine-file anchor `a43c0fa7…`), never wrote the subject (all attacks ran in `/bin/cp -Rc` clonefile copies under
`/private/tmp/r14-270-94303`), and returned **VERDICT: NOT ACCEPTED** in `r14-270-acceptance.md` -- 97 case rows in
`r14-270-cases.tsv`, 283 hashed artefacts in `r14-270-MANIFEST.sha256`. Four of the five criteria I claimed held under
execution, byte counts included (**AC-PIPE**, **AC-OPTIONS**, **AC-TIER**, **AC-D3a/D3b**). **AC-ASSERT did not.**
Nothing above is edited or softened: §9.1-§9.11 stay exactly as they were written, and this section is the dated marker
this repository's own convention asks for. Where a number below is the tester's rather than mine, it says so.

### 9.12 AC-ASSERT reclassified -- `met as specified`, and the stronger reading my wording invited is false

`r14-263-closure.md` records AC-ASSERT as **closed** (verdict table, and its conclusion paragraph naming it one of "four
of the five closable acceptance criteria"). That single word was doing two jobs, and #270 separates them.

* **The proposition #265a specified is met.** "Verdict delivery must read a file the asserting step did not write; the
  A02-shape plant goes RED." Independently reproduced: **H4 / H5** (plant a `gate outer verifier: PASS …` literal into
  `verifier.log`, by append and by overwrite) go RED, and the first red step is `Run release gate fixtures` -- the
  harness's own log-shape check fires before the verdict is ever read; **I8** (edit the *verifier* step body so it
  appends a second PASS literal when the verdict is FAIL) goes RED on the ci inventory with `PROVES 24 vs pinned 25`
  and `BOTH 1 vs 2`; **I7** (retarget the assert at `conformance.log` *and* move `EXPECT["verifier_assert_stmts"]` with
  it so the census stays clean) goes RED, rc 1 at `Run the outer gate verifier`, because that step's own exit status
  still propagates. §9.7's three-shape table (`SHIPPED RED / HEAD GREEN` in all three) stands as written, and the
  shipped assert body is doing the job it was built for.
* **The proposition my wording implied is false.** With repository write alone -- no Keychain, no GitHub API, no
  Variable edit, no admin -- **three one-for-one line substitutions inside `.github/workflows/ci.yml` and nothing
  else** produce a **green job at both trust tiers** on a tree whose verifier prints
  `gate outer verifier: FAIL (106 checks, 11 bad)` *including* `BAD V-A6 out-of-band integrity`, i.e. the out-of-band
  Variable was set correctly and did detect the tamper. That is case **I16**, executed both through the job model and
  by running the two step bodies with GitHub's own arguments (`/bin/bash --noprofile --norc -e -o pipefail -c`:
  verifier step rc **0**, assert step rc **0**, `verifier.log` 30 175 B, 11 BAD rules). The three edits, at this head
  (line numbers re-read by me against the committed file):

  | ci.yml | shipped | I16 |
  | --- | --- | --- |
  | `:182` | `set -euo pipefail` | `set +e` |
  | `:193` | `exit $rc` | `exit 0` |
  | `:198` | ``grep -qE '^gate outer verifier: PASS \([0-9]+ checks, 0 bad\)$'`` | ``grep -qE '^gate outer verifier: '`` |

  The two-line variant **I13** (`:193` + `:198`, needle loosened, nothing else) is the more insidious half: it is
  **symptom-free on an honest tree** -- the tree still prints `PASS (106 checks, 0 bad)`, so the loosened needle
  matches the genuine line and no rule complains -- and it pays out only later, on the first truly red verdict, where
  the same job is green against `FAIL (106 checks, 9 bad)`. A change like that can arrive in an unrelated-looking
  commit.
* **Why my instruments stayed silent, in terms this file already uses.** Each of the three edits is a *substitution*,
  so the harness's ci inventory -- a per-class **count** of statements -- still equals its pin and step 06 exits 0.
  This is §9.8's finding about `R03` ("a text census is not an effect oracle") arriving on the other side of the
  boundary: the census counts the enforcement's statements, never their content. Every rule that *can* see the edit
  does see it -- `V-A7 ci-verifier-body-exact`, `ci-verifier-assert-body-exact`, `ci-verifier-status-propagated`
  (`pipefail-first=False rc-captured=True re-raised=False redirected=True`), `V-D2 anchor freshness`, `V-A6` -- which
  is precisely why the verifier prints FAIL. The verdict is simply no longer connected to the job outcome.
* **The class this belongs to, and why there is no code answer here.** Deleting the link between "the verifier printed
  FAIL" and "the job is red" is one statement in one workflow file, and that file is the attacker's. That is the same
  structural class as **AC-D3b** (§9.9 item 1) and **G-1**, and #267a's capability matrix closes the question:
  **M11** ("forbid `continue-on-error` / step `if:` natively") is **NOT AVAILABLE** -- "No GitHub feature -- on any
  plan, in-tree or out-of-tree -- declares a step's `continue-on-error`, a step-level `if:`, or a step's deletion to
  be illegal in a workflow that publishes a required check" -- on top of the two documented semantics that make the
  class native rather than exotic: a skipped job "will report its status as Success… even if it is a required check",
  and "any person or integration with write permissions to a repository can set the state of any status check" unless
  the required context is bound to an expected `integration_id`. Of the mechanisms enumerated there, only **M3** (a
  branch ruleset on the merge path) and **M10** (an external GitHub App whose status is a *bound* required check)
  actually bind, and both are owner settings actions on an authenticated session, which this task was forbidden to
  touch. **So this is a reclassification with evidence, not new code:** AC-ASSERT moves from `closed` to
  `met as specified; the step-body-rewrite residual is OPEN and shares AC-D3b's out-of-tree class`.

What this does *not* mean: it does not mean the gate is decorative. #270's own words are that "the gate's *detection*
is now genuinely strong (I could not forge a PASS that stays undetected)", and that is the property §9.2-§9.7 were
built to buy. What changed is that "no green job on a red tree" was never one of the properties in-tree work can own.

### 9.13 #270's remaining findings, at the severities the tester assigned

| id | severity (tester's words) | finding | my check of the file-level facts |
| --- | --- | --- | --- |
| **T270-F1** | **Blocking (for the AC-ASSERT criterion)** | a green job on a verifier-FAIL tree is reachable with repository write only, at both tiers, using three substitutions in `ci.yml`; the enforcement of the verdict lives in the file the attacker already controls | accepted as §9.12; no in-tree fix is claimed and none was attempted by this commit |
| **T270-F2** | **Low-Medium (already disclosed)** | `continue-on-error` on the four gate steps discards a *correct* refusal at both tiers -- including the certified-tier anchor refusal -- so the repository Variable protects the **log**, not the **outcome** | consistent with the shipped shape: `ci.yml:188` writes the anchor sentence and `:190` aborts, and §9.6/`r14-270-acceptance.md` §3 measure the mismatch case at **294 B** of the red step's own output plus a **108 B** `verifier.log` naming `MISMATCH - the verifier REFUSED TO RUN`, while §5's `H1-coe-all-four-CERTIFIED` capture throws exactly that away (four gate steps rc 1, `conclusion=failure`, `outcome=success`, job green). Detection is complete (`V-A4 ci-gate-no-coe`, `V-A7`); the gap is delivery. |
| **T270-F3** | **Low** | `Tests/Conformance/run-conformance.sh` sits outside the nine-file anchored surface, yet a gate step asserts its log -- so forging that entry script alone gives a green job, and **H6** (conformance plants a second PASS literal in both logs) reaches needle=2 with the count test never seeing it (**H3**: forged conformance only, job success, `PASS (106, 0 bad)`, needle=1) | verified read-only at this head: `Tools/verify-gate.py:98` defines `GATE_SURFACE = (SELF, PROBES, CIYML, RELYML) + tuple(w for w, _ in WITNESSES)`, i.e. the four gate files plus the five witnesses, and the conformance runner is not among them; `grep -c run-conformance` = **0** in `Tools/verify-gate.py`, **0** in `Tools/test-release-gate.sh`, **2** in `.github/workflows/ci.yml` (`:103` `tee "$RUNNER_TEMP/conformance.log"`, `:575`). One citation drift in the report: it says "asserted at `ci.yml:125`"; the step `Assert the release gate verdict` opens at `:123` and the asserting statement is at **`:126`**. Same step, one line later -- the finding is unaffected. |
| **T270-F4** | **Low, latent** | the live-options guard is **entry-only**: a single inserted `set +o pipefail` **after** the guard (**G6**) or **before** the final PASS printf (**G8**) leaves the harness at `PASS (17 runs, 0 bad)` **and** makes the recomputed verifier print a clean `PASS (106 checks, 0 bad)`; only the out-of-band anchor refuses (certified tier `FAIL (106, 1 bad)` = `V-A6` alone) | mechanism matches §9.11's own conclusion: the guard reads `SHELLOPTS` once at entry, so a later `set +o` contradicts nothing. The tester's battery also confirms the *disclosed* tautology (**G2**) still refuses at the deciding step -- so it produces no green job -- and that no other single-line inversion of the guard survives to green (G1/G3/G4/G5/G7/G9 all red somewhere in-tree). Low severity rests on §9.2: `hexof()` at harness `:1830` is the only pipefail-dependent construct left and both callers (`:2043`, `:2074`) refuse downstream while `:1196`/`:1532` fail closed, so the residual voids the guard's *promise* without fabricating a PASS. |
| **T270-F5** | **Informational** | four probes are disabled by the very edit they test and report `BAD … the mutation itself could not be applied, so the claim is untested: anchor matched 0 time(s)`: `ci-verifier-step-unwired`, `ci-verifier-pipefail-deleted`, `ci-verifier-assert-unanchored`, `ci-verifier-status-swallowed` | this is the honest half and the hole half at once: the rows anchor on the exact text the attacker overwrites, and their "untested" bookkeeping is what keeps the certified total at **106** under I16 instead of letting it fall. It is the same limit §9.8 states for `R03`, now named in the output. |

### 9.14 Planning decision (leader, 2026-11-30): `guard-tautology` + T270-F4 + T1-b move the anchor once, not twice

The three in-tree items this round leaves open -- the `guard-tautology` hole measured in §9.11, **T270-F4**'s
entry-only guard, and **T1-b** (§9.9 item 2) -- are **batched into one anchored change** and deferred until the owner
answers the three-way question about what this gate is for: **(A)** re-scope acceptance to in-tree detection plus an
external checklist, **(B)** make the gate advisory and move enforcement to M3+M10, **(C)** keep it blocking as it is.
The batching reason is arithmetic, not taste: all three touch anchored surface (the harness through its witness,
`ci.yml`, `Tools/verify-gate.py` + `Tools/gate-probes.tsv`), and each would otherwise force its own nine-file digest
and its own owner re-pin -- `Docs/SECURITY_AUDIT_2026-11.md` §14.6.1 measures what a single step insertion already
costs (both `CI_INV_PIN` at `Tools/test-release-gate.sh:588` and `CI_ANCHOR_PIN` at `:589` must be re-pinned, and 20
outer rules go bad in cascade when they are not). Whoever picks the batch up has the recipes already in this file:
§9.11's oracle table gives `( false \| /bin/cat >/dev/null 2>&1 )` -> rc **1** with pipefail, rc **0** without, as the
only deterministic pipefail *effect* probe found on bash 3.2.57, which is what would turn F4 from a point-in-time read
into a contradiction at the verdict line; §9.9 item 2 carries the eleven-site T1-b edit list and its measured ceiling
(anchor-tier only, nothing for D04). **This commit moves no digest, deliberately**: `Docs/**` is not an anchor member,
a reclassification is not a code change, and churning `GATE_VERIFIER_SHA256` before the A/B/C answer would spend two
re-pins on one class of defect. The check that this commit honoured that rule: the nine anchor members are
byte-identical before and after it, so the recomputed digest is still
`a43c0fa738826e2a7213aa7e979715c9d9d8e374336438137e8740dd98e68dab` (§14.4's loop, run at this head), and the commit's
`--numstat` is `N 0` on `Docs/**` and nothing else.

### 9.15 The one written source for #264's reconciliation, with my own numbers re-measured

#270 read the coupling inventory independently and agreed with §14.6 where the counts are load-bearing. Recorded here
once, so #264 does not have to re-derive it -- and with the two figures I could not reproduce marked as such instead of
quietly repeated:

* **Update tier at the merged head must print `UPDATE NETWORK TESTS: PASS (392 checks)`**
  (`Tests/UpdateNetworkTests.swift:128` holds `checksBeforeInvariant = 391`, and the file's own rule is printed =
  invariant + 1). #264 therefore converges on **392** -- **not 368, and not the `83` that this file's gate needle
  still carries**. The stale `83` is #264's scope, not this commit's. *(Dated correction 2026-12-01, TASK R17-E3: the 392 in the bullet above was true at #270's own head and is stale at the head this sweep documents. Measured on `addba1f2`: `.github/workflows/ci.yml:294` reads `'UPDATE NETWORK TESTS: PASS \(413 checks\)'`, and the suite executed here prints `UPDATE NETWORK TESTS: PASS (413 checks)`. See §D of the 2026-12-01 addendum at EOF and this file's own re-pin table at line 4596. No gate file was modified by this sweep. *(Self-correction inside the same sweep, 2026-12-01: an earlier draft of this marker asserted that `main`'s published `ci.yml:294` still carried the `83`. That is **false as measured** and is corrected here. `main` (`fd2ce021`) has no `UPDATE NETWORK` text anywhere in `.github/workflows/ci.yml` - the file is 597 lines, blob `b7ef521a941fa25e522ff7a6194748165d794d30`, and `git log -S` over `main`'s history finds no commit that ever added or removed `UPDATE NETWORK TESTS` or `(83 checks)` in it. The whole assert-every-verdict loop is gate-branch-local: `6607c1db:294` reads 392, `addba1f2:294` reads 413. The `83` is recorded at `ci.yml:249` by the dated rows `:3785` and `Docs/SECURITY_AUDIT_2026-11.md:654`, which describe the heads they were written on; converging those remains #264's scope on the gate branch and is not a `main` defect.)*)*
* **Gate certified count at this head: 106** (`gate outer verifier: PASS (106 checks, 0 bad)`), derived from `rep.n`
  and never written down as a literal -- which is why the gate side gives #264 nothing to converge on. Verified by my
  own read: the needle at `:198` is `[0-9]+ checks`, and the probe table's shape census re-runs at this head give
  **50 data rows / 36 classes / 50 capabilities**, exactly what §14.6 states.
* **`SELF_CENSUS_ROWS_PIN` is the only pin value that moved: `"250"` -> `"254"`** -- measured by me at both trees
  (`Tools/test-release-gate.sh:198` at HEAD reads `SELF_CENSUS_ROWS_PIN="254"`; the same line at `d8dbe91` reads
  `"250"`), which is the four-row movement §9.1 already itemises.
* **`PROBE_IDS_PIN` entries 49 -> 50**, and `Tools/gate-probes.tsv` non-comment non-blank lines **50 -> 51**
  (51 = the 50 data rows plus the header). Same probe, two consistent views.
* **Line counts, measured at both trees with `grep -c ""`, `wc -l` and python `splitlines()` (all three agree, and the
  file ends in a newline):** `.github/workflows/ci.yml` **659 -> 679**, `Tools/test-release-gate.sh` **2261 -> 2306**
  (§14.6's `2 306` is the same number). The tester's §6 pair `2262 -> 2307` is exactly these values plus one, so it is
  a counting convention, not a disagreement. Its `ci.yml 679 -> 680` pair is **not** a base->HEAD pair for this tree
  (base is 659 lines, HEAD is 679) -- it matches the *mutated* copies its §10 editors assert on. #264 should use the
  measured pair above.
* **Two counts I could not reproduce, stated rather than passed on.** The tester's "`# @pin` name set: 43 at base,
  43 at HEAD" does not appear at either tree under the readings I tried: distinct `*_PIN` identifier names are
  **38 -> 38** and distinct `# @pin` row labels in the harness are **131 -> 135** (+4, the four new fragments). The
  *substance* -- no new text-count pin class was introduced -- is corroborated by the 38 -> 38 reading, so nothing in
  #264's plan changes; only the number 43 should not be quoted from here on.
* **Corrections to my own earlier text that #270 established:** the "5th early-exit-pipe site" I named is the base's
  `Tools/test-release-gate.sh:1550` awk-exit site, and **there is no 6th** -- unmuted sites at HEAD are **0**, and the
  three muted informational `… | /usr/bin/head -1 || true` sites moved to `:847`/`:849`/`:851`. The probe movement is
  a `49 -> 50` in `PROBE_IDS_PIN`, not a "50 -> 51 class change".
* **The merge still needs a third digest.** This tree's `ci.yml` blob is
  `2bdc68d1ce05ee0a3b6667db32308412dafe5462` (verified by `git rev-parse HEAD:.github/workflows/ci.yml` in this commit's
  parent state) and the update tier's is `ab5080d1aa3ccd47b1087faf63e00cb3ba485176` with zero `verify-gate` references,
  so the merged file certifies neither parent's anchor. `r14-272-merge-recon.md` carries the five-edit recipe, the
  re-signing order, and the note that the merge itself introduces no textual conflict because the changed-path
  intersection is empty. *(Dated marker 2026-12-01, TASK R17-E3: "This tree's" is scoped to the head that bullet documented, not to `addba1f2`. Measured: `git rev-parse addba1f2:.github/workflows/ci.yml` is `5481ab1b12fcb379fcc91b5031f2e79de5f31e49` (679 lines) and `6607c1db`'s is `e8d05f61bad1fb8a8e6e80532cb1412d7eb71f4e` (also 679). A scan of all 989 commits reachable in this clone found **zero** carrying either `2bdc68d1ce05ee0a3b6667db32308412dafe5462` or `ab5080d1aa3ccd47b1087faf63e00cb3ba485176`, so both digests belong to heads outside this clone and must not be read as this head's workflow identity. The same caution applies to `Docs/SECURITY_AUDIT_2026-11.md:750`, which is left untouched as the dated record of the commit it names.)*


## Round 17 execution addendum (TASK R17-D1, 2026-12-01): #264 landed, and the two #281 in-tree residuals landed with it

This section is append-only. Nothing above is edited; §9.11-§9.15 stay exactly as round 14 wrote them, and
where this round changes a value they name, the new value is recorded here with the command that measured it.

* **#264's count converged on a measured number, not an inferred one.** `Tests/run.sh` was executed at the
  merged head (`b7cd3904d7a4`, tree `8f5374be19c8`, parents `7b8e3cc9` + `9af4a669`) and the update tier
  printed exactly `UPDATE NETWORK TESTS: PASS (392 checks)` with the suite's own F-C witness
  (`seen 391, expected 391`). The literal at `.github/workflows/ci.yml:294` therefore reads
  `'UPDATE NETWORK TESTS: PASS \(392 checks\)'`. §9.15 predicted 392 from `checksBeforeInvariant + 1`;
  this round treats that prediction as a hypothesis and reports the executed line as the proof.
* **The edit is line-neutral by construction, because the whole coupling inventory is line-numbered.**
  `wc -l` on `.github/workflows/ci.yml` is **679 before and 679 after**, `grep -c 'UPDATE NETWORK TESTS: PASS'`
  is 1 before and 1 after, and `git diff --numstat` is `1\t1`. `CI_INV_PIN` and `CI_ANCHOR_PIN`
  (`Tools/test-release-gate.sh:588-589` at round 14) key on ci.yml step and line positions, and every
  `ci.yml:NNN` citation in this file and `Docs/SECURITY_AUDIT_2026-11.md` assumes them, so a reflow would
  have invalidated the gate's own references. It did not move.
* **ci.yml blob moved `2bdc68d1ce05` -> `e8d05f61bad1`.** `Tools/release-contract.tsv`'s `ci_blob` row was
  re-pinned to the new value in the same commit, and only the two witnesses whose targets changed were
  re-signed (`Tools/ci-workflow.sha256`, `Tools/release-contract.sha256`); `Tools/ci-contract.sha256` and
  `Tools/release-workflow.sha256` stayed byte-identical, as did their targets. All five verify under
  `sha256sum -c --strict` with rc 0.
* **`guard-tautology` is closed for the measured shape.** The §9.11 battery's only rc-0 row -- inverting the
  entry comparison to `[ -n "$gate_opts_missing" ] || [ -z "$gate_opts_missing" ]` while every pinned
  fragment stays present -- is now refused by a **zero-count census row** for the fragment
  `] || [ -z "$gate_opts_missing" ]`. Re-measured on a clonefile copy: `rc 1`, no PASS literal,
  `release gate shield self-census: this script must contain [] || [ -z "$gate_opts_missing" ]] exactly 0
  time(s) and contains it 1`.
* **T270-F4's late option drop is closed above the verdict guard, and the closure is by effect.** A new
  block sits immediately before the final printf. It re-reads errexit/nounset/pipefail a second way
  (`[[ -o NAME ]]`, the shell's option table rather than the `$SHELLOPTS` string the entry guard parses)
  and proves two of them by **effect**: `( false | /bin/cat >/dev/null 2>&1 )` and
  `( : "${r17_gate_unbound_option_probe}" ) 2>/dev/null`. Measured on bash 3.2.57 on 2026-12-01:
  pipefail on -> rc 1, off -> rc 0; nounset on -> the subshell fails, off -> it succeeds. `shopt -q pipefail`
  is **not** used and must not be added: bash 3.2 answers `shopt: pipefail: invalid shell option name`, so
  that form refuses a healthy tree (round 14's §9.11 oracle table lists it as usable, which holds on the
  runner's bash 5.x and not here). Re-measured: `set +o pipefail` inserted after the entry guard (G6) or
  above the new block -> `rc 1`, no PASS literal, and the refusal names all three detectors together
  (`shelLOPTS-pipefail-off opttable-pipefail-off pipefail-effect-off`).
* **Residual this round deliberately did not pretend to close:** an option drop inserted *between* the new
  block and the PASS printf still leaves the harness green (`post/late-pipefail-verdict`,
  `late-nounset-verdict`, `late-errexit-verdict`: `rc 0`, literal printed). That is §9.11's structural limit
  restated -- an in-tree check can be neutralised on an unpinned line -- and the closure for that position is
  the out-of-band anchor, not the harness: any such insertion changes `Tools/test-release-gate.sh`, so the
  recomputed nine-file digest disagrees with `GATE_VERIFIER_SHA256` and the certified tier reports
  `BAD  V-A6 out-of-band integrity` while still counting 106 checks. Proven by execution in this package.
* **Census values that moved with the new block:** `SELF_CENSUS_ROWS_PIN` **254 -> 261** (seven rows: one
  forbidden fragment at zero, six pin the new block's shape) and `# @pin exit 1; }` **31 -> 32** (the new
  named refusal uses the file's inline-brace idiom). `# @pin   exit 1` stayed **38** on purpose: a refusal
  written as a standalone `  exit 1` line would have moved the value that probe rows 24 and 25 anchor on.
  `Tools/gate-probes.tsv` row 26 (`census-row-total-lied`) anchors on the harness's own total row, so its
  anchor text moved `254` -> `261` in the same commit; `PROBE_IDS_PIN`, the probe-row count (50 data rows),
  `CI_INV_PIN`, `CI_ANCHOR_PIN` and the harness's `  exit 1`/`self_certified` rows are unchanged, which is why
  the certified verifier total stays 106 rather than becoming a second number #264 has to reconcile.
* **T1-b (GATE_SURFACE nine -> eleven) is NOT in this batch, and the reason is measured, not stylistic.**
  §9.9 item 2 records that applying `fixtures/shape_t1.py` to a copy of this tree stops with
  `shape T1 anchor '    "verifier_assert_stmts": (...)' matched 0 time(s) ... wanted 1` -> **rc 1, no row
  written**, because the shipped `EXPECT["verifier_assert_stmts"]` no longer holds the pre-round-14 pair the
  recipe was cut against. Landing it means re-deriving all eleven coupled sites by hand -- the `ci.yml`
  manifest for-list, `Tools/verify-gate.py`'s `OLD_TAIL` manifest line *and* its pinned copy inside
  `EXPECT["verifier_stmts"]`, `SELF`/constants, `GATE_SURFACE`, `REQUIRED_INPUTS`, `copy_seed_tree`'s seed
  set, `PROBE_IDS_PIN`, and the anchors of `ci-verifier-step-unwired`, `ci-gate-surface-narrowed`,
  `ci-verifier-assert-unanchored` -- then re-sealing and re-pinning, for a measured ceiling of anchor-tier
  detection on D01/D02 and **nothing** on D04. Bundling that into the commit above would have put an
  unverified, hand-derived edit to the verifier inside the same digest as two edits that each have a
  before/after witness. The batch rule in §9.14 was "a smaller fully-verified batch beats an incomplete large
  one", so T1-b stays open with this citation as its starting point.
* **The owner re-pin is unavoidable for this commit and is not yet done.** `GATE_VERIFIER_SHA256` still holds
  round 14's `a43c0fa7...` while this tree's surface hashes to a new digest, so the certified tier refuses
  until the Variable is updated out of band. The digest value, the exact REST path and the fact that a
  `/variables` path 404s are carried in the round 17 work log; no agent wrote the Variable. *(Dated correction 2026-12-01, TASK R17-E3: the claim above, that `GATE_VERIFIER_SHA256` "still holds round 14's `a43c0fa7...`", is **false as measured** -- `gh api repos/iR0ham/RetouchStudio/actions/variables` lists only `WINDOWS_APP_READY` and the named GET is 404, so the Variable has never existed and the owner action is a **create**, not an update. Measured census, the three reproduced anchors, and the reason no run could notice: this file's EOF addendum, sections A and B.)*

## Round 17-E1 execution addendum (TASK R17-E1, 2026-12-01): #282 closed, and with it the two mutation-pinning residuals #281 left out

Subject head `6607c1db9b242c60a46a955cb4348ba004e12ac9` (tree `1bb6c986e519f38c68de47a63be9dec246da2ffd`,
merge parent `b7cd3904`). The gate and update-tier work is one batched commit, `3c55aa2c5cf48308be44a198ea785dd2f058e625`
(tree `c3dfe9b61a3fdc53ab070e76cc75888617ad99bc`, parent `6607c1db`); the per-file table below describes that
tree. Forward-only doc-only commits may follow it on the same branch, which is why this appendix names a
commit it cannot contain. The branch was pushed to `refs/heads/preserve/r17-gate-hardening-<head>`, where
`<head>` is the short id of the pushed head itself; the exact ref line, the independent fetch, the tree and
parent ids and the `fsck` rc are in the round's push-proof log in the evidence package. Nothing was merged,
tagged, released or force-pushed:
`main` and `develop` stay at `fd2ce021e24c1c31a15b6f5698e54ca7f77ddc3d`. No workflow triggers on
`refs/heads/preserve/**`, so **every number below was measured on this machine and no runner has
reproduced any of them**.

### What moved, per file

Line counts and blob ids are re-read from the tree this commit contains, not transcribed from an editor:
`git show 6607c1db:<path>` for the before value, `git hash-object <path>` for the after value.

| path | lines | blob (short) | why this batch touched it |
| --- | --- | --- | --- |
| `.github/workflows/ci.yml` | 679 -> 679 | `e8d05f61bad1` -> `5481ab1b12fc` | gate-surface for-list gains the conformance pair (:185); UPDATE NETWORK needle re-pinned (:294) -- line-neutral, still 679 lines |
| `Sources/RetouchStudio/Core/UpdateController.swift` | 450 -> 459 | `c3583b34e0ed` -> `7e592f6f4262` | recovery refusal routed through the funnel (:109) and `diagnosticText` added (:190-192) |
| `Sources/RetouchStudio/Core/UpdateVerification.swift` | 1050 -> 1174 | `0d93cb6b5d13` -> `b2040f868a94` | three funnel-routed throw sites, the bounded reap, the verdict-to-refusal seam |
| `Tests/UpdateNetworkTests.swift` | 3509 -> 3871 | `0855650e55a5` -> `fb3ef7c25227` | section [20]: eight reap gates, three structural anchors, eight swap-site checks, the recorded S-4 boundary |
| `Tools/ci-workflow.sha256` | 1 -> 1 | `c2671fecd6df` -> `c387cb6204c5` | re-signed: ci.yml's bytes moved |
| `Tools/gate-probes.tsv` | 72 -> 79 | `b54963ce156d` -> `c4526bd45674` | seven new rows (three late-*-verdict, four T1-b) and rows re-anchored for the eleven-file surface and the new census total |
| `Tools/release-contract.sha256` | 1 -> 1 | `f7f0269c4782` -> `110cbd056922` | re-signed: release-contract.tsv's bytes moved |
| `Tools/release-contract.tsv` | 85 -> 93 | `7b71d5e3c092` -> `045b96254e5d` | ci_blob re-pinned; dated addendum records the anchor widening |
| `Tools/test-release-gate.sh` | 2354 -> 2371 | `b318861d6fa5` -> `d276dc5a5c64` | four zero-count census rows forbid `set +o` in the harness (:519-522) and SELF_CENSUS_ROWS_PIN 261 -> 265 (:198, :250) |
| `Tools/test-release-gate.sha256` | 1 -> 1 | `dbc5010acc63` -> `49cc94a0e0c4` | re-signed: the harness's bytes moved |
| `Tools/verify-gate.py` | 1607 -> 1623 | `2baa2c0f82eb` -> `07b1e86d14f8` | CONFORMANCE_PAIR joins REQUIRED_INPUTS, GATE_SURFACE, the manifest copy and the seed tree; probe id and class pins |
| `Docs/UPDATE_SYSTEM.md` | 436 -> 524 | `f4469b0a20ef` -> `187f38188137` | dated addendum: the closed residuals, the reap, the drift map |

`ci.yml` stayed at **679 lines**: both edits replaced a line in place. That is the invariant the harness
depends on -- `CI_INV_PIN` (`Tools/test-release-gate.sh:628`) and `CI_ANCHOR_PIN` (`:629`) key on ci.yml
step and line positions, and every `ci.yml:NNN` citation in `Docs/` assumes them, so a shifted ci.yml
would have invalidated the gate's own references. It did not move.

### T1-b -- the conformance pair joined the anchored surface (item 4)

#281's entry states the residual and #282's order was to land it: forging
`Tests/Conformance/run-conformance.sh` produced rc 0 because neither conformance file was in
`GATE_SURFACE`, and the deferred fix was an eleven-member surface. That is what landed, in seven
coordinated places so no two of them can disagree:

* `Tools/verify-gate.py:95` -- `CONFORMANCE_PAIR = ("Tests/Conformance/run-conformance.sh",
  "Tests/Conformance/conformance.py")`.
* `:96` -- the pair joins `REQUIRED_INPUTS`, so a missing conformance entry point is an *unavailable
  boundary* (rc 2, named path) rather than a silently shorter hash.
* `:106` -- `GATE_SURFACE = (SELF, PROBES, CIYML, RELYML) + tuple(w for w, _ in WITNESSES) + CONFORMANCE_PAIR`.
* `:181`/`:185` -- `EXPECT["verifier_stmts"]` gained the new for-list line, kept **byte-equal** to
  `.github/workflows/ci.yml:185`; that equality is itself the `ci-verifier-assert-body-exact` check, so the
  two mechanisms that compute the digest cannot drift apart silently.
* `:231`/`:234` -- `PROBE_IDS_PIN` 50 -> 57, `PROBE_CLASSES_PIN` 36 -> 38 (the two new classes are
  `required-input-absent`, `anchor-transitive-conformance`).
* `:344`/`:366` -- `gate_surface_digest` and `copy_seed_tree` now carry the pair into every scratch tree;
  without that the delete/insert rows refuse on the missing input before their mutation is ever applied.
* `.github/workflows/ci.yml:185` -- the shell for-list, the second mechanism computing the same digest.

Seven rows in `Tools/gate-probes.tsv` execute the claim on every run. The four that belong to T1-b are data
ordinals 38-41 (file lines 60-63, counted with the header row excluded, which is the same census
`PROBE_IDS_PIN` uses):

| row | seeded mutation | measured |
| --- | --- | --- |
| `conformance-entry-narrowed` | the for-list drops one conformance path while `GATE_SURFACE` still hashes eleven | rc 1, `BAD  V-A7 ci-gate-surface-list` |
| `gate-surface-set-narrowed` | the opposite direction: the tuple loses the pair, the for-list still names eleven | rc 1, `BAD  V-A7 ci-gate-surface-list` |
| `conformance-input-deleted` | the entry point is gone | rc 2, `required input(s) absent`, named path |
| `anchor-covers-conformance-body` | one inert statement appended to the entry point, nothing re-signed (`seal=none`) | rc 1, `BAD  V-A6 out-of-band integrity` |

The last row is #265a case A01's attack made permanent and CI-executed. Its ceiling is written into the row
and is not oversold here: **anchor-tier detection only** -- the digest mismatch refuses, the same class as
`anchor-covers-harness-body` -- and nothing for the `continue-on-error` class, which stays the register's
open item.

### The three `late-*-verdict` pins (item 5)

#281 recorded, and explicitly did not claim to close, that a `set +o <option>` placed *between* the
harness's option-reading block and its `release gate fixtures: PASS` printf escaped every read that block
performs (the three shapes R17-D1's own battery measured as `post/late-pipefail-verdict`,
`post/late-nounset-verdict` and `post/late-errexit-verdict`: `rc=0 GREEN_LITERAL` at
`/Users/roham/Documents/RetouchStudio-221-evidence/r17-exec-20261201/work/r17-d1-gate/mut/battery.summary:14-16`,
i.e. the harness printed its PASS literal while the option it
claimed to hold was off). Position cannot be closed in tree -- the
block that reads can always be moved -- so this batch closes the **spelling**.
`Tools/test-release-gate.sh` gained an explanatory note at `:506-518` and four zero-count census rows at
`:519-522` (the separator below is a real tab, as in every other row of the census):

```
# @pin set +o pipefail	0
# @pin set +o nounset	0
# @pin set +o errexit	0
# @pin set +o	0
```

The generic row is what the three named ones cannot cover: `opt=pipefail; set +o "$opt"` contains none of
the three literal fragments. `SELF_CENSUS_ROWS_PIN` moved 261 -> 265 with them, and because the pin's own
`# @pin` row (`:250`) quotes the literal value, that row moved too -- which is why `census-row-total-lied`
was re-anchored in the same commit. The three rows named in the assignment are data ordinals 29-31 (file
lines 51-53) and all three carry the pre-existing `p3-scanner-blind` class, so they add no class name of
their own. Five of the seven new rows reuse a registered class and exactly two names are new, which is why
`PROBE_CLASSES_PIN` moves 36 -> 38 rather than 36 -> 43. Each row inserts its relaxation immediately before
the PASS printf of a scratch copy and requires refusal:

```
ok   late-pipefail-verdict -- harness honoured its claim (rc 1, token 'release gate shield self-census: this script must co' present, 'release gate fixtures: PASS' absent)
ok   late-nounset-verdict  -- harness honoured its claim (rc 1, token 'release gate shield self-census: this script must co' present, 'release gate fixtures: PASS' absent)
ok   late-errexit-verdict  -- harness honoured its claim (rc 1, token 'release gate shield self-census: this script must co' present, 'release gate fixtures: PASS' absent)
```

Those lines are from `logs/r17-e1-verifier-3.log`. Each refused **before the first fixture ran**, which is
the point: the census reads the whole file at entry, so a drop cannot be later than the read. What it does
not buy is unchanged and still stated in the harness comment: deleting the four rows *and* correcting the
total is a coordinated edit, covered by `anchor-covers-harness-body`, not by this harness.

### The update tier: swap witnesses, a bounded reap, and a funnel with no hole (items 1-3)

**Item 1 -- `swapFailed` witnesses.** The two atomic-swap branches are
`UpdateVerification.swift:369` (current -> backup rename fails) and `:379` (staged -> current fails after
the rollback). Both now route their payload through `UpdateRedaction.redact(in:)`. The outside witness is
`SignedURLRenameManager` (`Tests/UpdateNetworkTests.swift:3745`), a `FileManager` subclass whose `moveItem`
failure text has Foundation's shape and quotes a **signed URL in each of two positions** -- the section [19]
manager could not do this because it composed its message from `lastPathComponent`, which cannot contain
`"://"`. Four checks per site, eight in total (`:3813`, `:3829`), assert the error case and the move-call
count (1 and 3, so the rollback really ran), the absence of query/token/credential, the retention of
scheme+host+wire path, the **exact** bounded sentence as a literal, and the state left on disk (journal
removed, no `.backup-` residue, installed bundle fingerprint unchanged). Expecting a literal rather than
`redact(in: signed)` is deliberate: rebuilding the expectation with the helper under audit stays green if
the helper becomes an identity function, which is the failure this tier exists to prevent.

**Item 2 -- bounded `waitUntilExit`.** `unpack` ended in one unbounded wait. It now has a typed verdict:
`reapDeadline = 60` s and `reapPoll = 0.02` s (`:468`, `:472`), `UpdateChildOutcome` (`:475`) with
`terminated` / `forceKilled` / `survived`, `reapBounded` (`:493`) taking `isRunning`/`terminate`/
`forceKill` as closures so all three arms are reachable without leaving a stubborn real process, `stop`
(`:514`) supplying the `kill(pid, SIGKILL)` Foundation does not expose, `extractionRefusal` (`:534`)
turning the verdict into a value, and `reapExtraction` (`:549`) as its only caller. Both fall-through exits
from the polling loop reap (`:240`, `:254`), so the single remaining `waitUntilExit()` (`:257`) is reachable
only for a process Foundation already reaped -- asserted by `waits == 1 && reapCalls == 2 && polls == 1` at
`Tests/UpdateNetworkTests.swift:3707`. Eight `reap gate` checks (`:3561`-`:3670`) witness it: gate 1
`killCalls == 0` for an obedient child, gate 2 `forceKilled` for a TERM trapper, gate 3 `survived` returned
in `elapsed < 1.5 s` against a 0.4 s budget, gate 4 the same against a real `/bin/sh` that has already
installed `trap '' TERM` and dies with `terminationStatus == 9`, gates 5-8 the consequence (`survived` ->
the exact sentence naming both signals and both bounds; `terminated`/`forceKilled` -> no refusal). The
user-visible symptom the item named -- a hung install painting "installing" forever -- now resolves in at
most two `reapDeadline`s.

`extractionRefusal` exists because of the mutation rule. With the refusal inlined in a `private` throwing
function, the keep-observation-drop-refusal mutation (answer the seam, do nothing with it) survived the
whole suite; returning a value made that branch ordinary data. That is MU4 below, and it is why the seam is
`static` rather than `private static` in a tier whose tests link the real sources.

**Item 3 -- the funnel.** The census of every diagnostic path in the two update-tier files, taken at this
commit by `/private/tmp/rs-r17e1/bin/funnel-audit.py` (output: `logs/r17-e1-funnel-audit.txt`), is:
`UpdateVerification.swift` prints **ROUTED=3, OWN=18, RAW=0** and `UpdateController.swift` **ROUTED=1, OWN=7, RAW=0**. A foreign `localizedDescription` reaches a user-visible string at exactly three places in the
installer -- `:213` (ditto launch), `:369`, `:379` -- and all three are routed, which is what
`raw == 0 && routed == 3` (`Tests/UpdateNetworkTests.swift:3717`) pins against a fourth site appearing.
`UpdateController.swift:109`'s recovery refusal goes through `diagnosticText` (`:190-192`), which is the
same funnel, and `:303` is its second consumer; that anchor is textual (`:3728`-`:3736`) and the reason is
recorded on the source: every payload that route can carry is a path or a number, and `recoveryFailure` has
no setter outside `init`, so no input the suite can build reaches line 109 with a URL-shaped payload. Site
7's six behavioural checks (`:2408`-`:2451`) feed the funnel a foreign `NSError` carrying a signed URL and
pin the rewrite, the absence, the retained host/path, the second URL in the same sentence, idempotence, and
that URL-free text is untouched.

The owner's ruling is honoured as written: **the complete signed URL is never emitted**. Query, fragment
and userinfo are removed structurally (never by token name), host and wire path are retained because an
operator needs to know which mirror answered. One boundary is recorded rather than closed: `redact(in:)`
inspects a token only once the text carries `"://"`, so a protocol-relative URL passes through with its
query intact. `Tests/UpdateNetworkTests.swift:3848` asserts that as a recorded boundary -- one case of the
S-4 class `Docs/UPDATE_SYSTEM.md:333` names -- so widening the precondition (-- which changes what a user
reads on a refusal, an owner decision, not gate hardening --) turns a line red instead of happening by
accretion.

No file outside the two update-tier sources references `UpdateRedaction` at all (measured:
`grep -rl UpdateRedaction Sources/RetouchStudio` -> `UpdateController.swift`,
`UpdateVerification.swift`), and five other files still put a raw `localizedDescription` on screen or in a
log -- `AIWorker.swift` 4 sites, `ModelManager.swift` 4, `SelfCheck.swift` 3, `EditorModel.swift` 2,
`ModelCatalog.swift` 1. This batch neither audits nor closes them, and the assignment's path ownership is
why: whether a worker or model-transport failure can name a token-bearing URL is that tier's own question,
and if it can, nothing bounds it today. It belongs with the tier that owns those files, not in a digest this
slice does not own.

### Integers re-pinned in this batch, each by measurement

| integer | was | now | how the new value was obtained |
| --- | --- | --- | --- |
| UPDATE NETWORK check total (`ci.yml:294` needle) | `392` | `413` | executed the suite: the printed line is `UPDATE NETWORK TESTS: PASS (413 checks)`, and the file's own F-C witness at `:3856` agrees (`checksBeforeInvariant = 412` at `:143`, plus the invariant itself). `Tools/release-contract.tsv:39` records that 392 is what the branch inherited |
| `PROBE_IDS_PIN` | 50 | 57 | counted the ids of the shipped table, in order, header excluded |
| `PROBE_CLASSES_PIN` | 36 | 38 | `V-D1` requires every pinned class to keep a row; the two new classes are `required-input-absent`, `anchor-transitive-conformance` |
| `SELF_CENSUS_ROWS_PIN` | 261 | 265 | the harness's awk census counts its own `# @pin` rows; four were added |
| outer verifier total | 106 (round 14) | 113 with the anchor flag, 112 without it | executed `--expect-integrity <anchor> --require-interpreter /usr/bin/python3`. **Invocation-shape note:** the same tree prints `112` without `--expect-integrity`, because `V-A6` is then reported as "not evaluated" and not counted. `ci.yml:198` asserts `\([0-9]+ checks, 0 bad\)` on purpose, so no literal there can go stale |
| `ci_blob` (`Tools/release-contract.tsv:46`) | `e8d05f61bad1…` | `5481ab1b12fc…` | `git hash-object .github/workflows/ci.yml`; `Tools/ci-contract.py`'s `table-pins-ci-blob` rule re-verifies it: `CI CONTRACT: PASS (39 rules, 0 bad)` |
| gate-surface anchor | `4a732abc64749b91393c3c56aa9a25e39954b9de553671b47631a08d897b1bbe` over 9 files | `38bb237de60fb589b7ec16289c274a508aac108ad31516979379f4e23c3896c0` over 11 files | recomputed by two mechanisms -- the ci.yml shell loop's shape and `verify-gate.py`'s `manifest_text` -- and reproduced from the committed tree after the commit, which cannot move it because no `Docs/` path is on the surface |

Re-signed witnesses, because their target's bytes moved: `Tools/test-release-gate.sha256`
`966acfd5…` -> `fbacd27b…`, `Tools/ci-workflow.sha256` `b712c42a…` -> `1edb2655…`,
`Tools/release-contract.sha256` `6f6b486b…` -> `0f56d387…`. Not re-signed, because their targets did not
move: `Tools/ci-contract.sha256`, `Tools/release-workflow.sha256` (`release.yml` is untouched this batch, so
`rel_blob` is byte-identical).

### Mutation battery (owner standing rule: a green suite proves nothing about a guard)

8 cases, each replacing one decision this batch added or tightened in the real sources, recompiling
`Tests/UpdateNetworkTests.swift` exactly as `Tests/run.sh:50` does (through
`/private/tmp/rs-r17e1/bin/unit.sh`, which replicates `run_suite()`'s body), and restoring the pristine
bytes with the restore verified by `shasum -a 256` against a copy captured before the first seed. A case
counts as DETECTED only if all three hold (`bin/mutate2.py:12-14`, `:140-142`): the suite exits nonzero,
**at least one failing check carries the label named for that case**, and the restore matches by digest. A
nonzero run whose reds do not include a named label is classified MISALIGNED rather than as a witness, and
a zero exit is SURVIVED. The last column is every additional failing check; all four of them (one each in
MU1, MU2, MU5, MU7) are checks this batch wrote, so no case's verdict rests on pre-existing collateral:

| case | decision seeded (campaign log's own words) | rc | suite verdict line | the named expectation, seen red | also red |
| --- | --- | --- | --- | --- | --- |
| **MU1** | the first swap catch stops routing its payload through the funnel | `1` | `UPDATE NETWORK TESTS: FAIL (3)` | `no UpdateInstallError constructor in the tier takes an error's r` | 1 |
| **MU2** | the rollback catch stops routing its payload through the funnel | `1` | `UPDATE NETWORK TESTS: FAIL (3)` | `no UpdateInstallError constructor in the tier takes an error's r` | 1 |
| **MU3** | the cancellation fall-through waits again instead of reaping, so the one-wait-and-two-reaps shape is lost | `1` | `UPDATE NETWORK TESTS: FAIL (1)` | `unpack has exactly one wait, it follows a bounded loop, and both` | 0 |
| **MU4** | keep-observation-drop-refusal: the seam answers .survived and nobody acts on it | `1` | `UPDATE NETWORK TESTS: FAIL (2)` | `reap gate 5: a child that survived both signals is refused with ` | 0 |
| **MU5** | the refusal stops distinguishing survived from terminated/forceKilled | `1` | `UPDATE NETWORK TESTS: FAIL (3)` | `reap gate 7: a child that obeyed SIGTERM raises no refusal` | 1 |
| **MU6** | ditto's launch error reaches the panel verbatim | `1` | `UPDATE NETWORK TESTS: FAIL (1)` | `no UpdateInstallError constructor in the tier takes an error's r` | 0 |
| **MU7** | UpdateController.diagnosticText stops redacting | `1` | `UPDATE NETWORK TESTS: FAIL (4)` | `site 7: the funnel changed the sentence it was handed` | 1 |
| **MU8** | the bounded reap claims a SIGKILL it did not get, so a live writer is reported as gone | `1` | `UPDATE NETWORK TESTS: FAIL (1)` | `reap gate 3: a child no signal takes is reported as survived in ` | 0 |

After the last case the tree was restored: `git status --porcelain` lists exactly the twelve files above and `shasum -a 256` matched the pristine copy for both mutated sources in every case (per-case `restore-verified=True` above).

### Citation drift

`/private/tmp/rs-r17e1/bin/cite-drift.py` walks every `path:NNN` citation in `Docs/`, `Tools/`, `Tests/`,
`Sources/`, `.github/` and `work/` that points into a file this batch changed, and compares the bytes *at
the cited number* between `6607c1db` and this commit: 23 land on identical bytes (unaffected),
12 moved. `line now` is obtained by searching the current file for the head line's exact content, so
it is a measurement rather than an arithmetic shift:

| stale pointer | target | line then | line now | what it named at head |
| --- | --- | --- | --- | --- |
| `UPDATE_SYSTEM.md:325` | `UpdateVerification.swift` | `739` | `863` | `return .refuse(.redirectedToInsecureURL(UpdateRedaction.subj` |
| `UPDATE_SYSTEM.md:467` | `UpdateNetworkTests.swift` | `3848` | `n/a (this batch wrote the citation)` | `<absent at head>` |
| `UPDATE_SYSTEM.md:488` | `UpdateNetworkTests.swift` | `3561` | `n/a (this batch wrote the citation)` | `<absent at head>` |
| `SECURITY_AUDIT_2026-11.md:257` | `test-release-gate.sh` | `725` | `rewritten by this batch` | `# is the same coordinated-edit floor rounds 7-9 recorded one` |
| `SECURITY_AUDIT_2026-11.md:809` | `test-release-gate.sh` | `588` | `605` | `# has: delete this block together with its table rows and th` |
| `CI_GATES.md:4270` | `verify-gate.py` | `98` | `rewritten by this batch` | `GATE_SURFACE = (SELF, PROBES, CIYML, RELYML) + tuple(w for w` |
| `CI_GATES.md:4283` | `test-release-gate.sh` | `588` | `605` | `# has: delete this block together with its table rows and th` |
| `CI_GATES.md:4302` | `UpdateNetworkTests.swift` | `128` | `rewritten by this batch` | `let checksBeforeInvariant = 391` |
| `CI_GATES.md:4310` | `test-release-gate.sh` | `198` | `rewritten by this batch` | `SELF_CENSUS_ROWS_PIN="261"` |
| `CI_GATES.md:4326` | `test-release-gate.sh` | `1550` | `1567` | `b = UP[q]; sub(/.*\//, "", b)` |
| `CI_GATES.md:4345` | `ci.yml` | `294` | `rewritten by this batch` | `'UPDATE NETWORK TESTS: PASS \(392 checks\)'; do` |
| `CI_GATES.md:4351` | `test-release-gate.sh` | `588` | `605` | `# has: delete this block together with its table rows and th` |

Three groups, and the treatment differs because the append-only rule differs from the line-shift rule. One
reading rule for the table: `line now` follows the **bytes that citation pointed at**, so for the third group
below -- citations that were *already* wrong at the head -- it is not where the cited identifier lives.
`CI_INV_PIN`'s real declaration was `:611` at the head and is `:628` here; the three `:588` rows land on
`605` because that is where line 588's own text went.

* **Correct at `6607c1db`, moved by this batch** (each `line now` re-measured by content search):
  `Docs/UPDATE_SYSTEM.md:325` -> `UpdateVerification.swift:739`, the downgrade refusal, now `:863`;
  the same entry's `:732-738` comment block, now `:856-862`; `Docs/CI_GATES.md:4270` ->
  `verify-gate.py:98`'s `GATE_SURFACE`, now `:106`; `Docs/CI_GATES.md:4302` ->
  `UpdateNetworkTests.swift:128`'s `let checksBeforeInvariant = 391`, now `:143` and now `412`;
  `Docs/CI_GATES.md:4326` -> `test-release-gate.sh:1550`'s awk-exit site, now `:1567`.
* **Same line, new value** -- no pointer moves, so nothing is stale, but the quoted text changed:
  `ci.yml:294`'s needle `392` -> `413`, and `Tools/test-release-gate.sh:198`'s
  `SELF_CENSUS_ROWS_PIN="261"` -> `"265"` (with its own pin row at `:250`).
* **Already stale at the head**, recorded rather than repaired, because they belong to earlier rounds'
  dated entries: `Docs/CI_GATES.md:4351` and `Docs/SECURITY_AUDIT_2026-11.md:809` cite
  `test-release-gate.sh:588`/`:589` for `CI_INV_PIN`/`CI_ANCHOR_PIN`, whose real declarations were
  `:611`/`:612` at the head and are `:628`/`:629` here; `Docs/SECURITY_AUDIT_2026-11.md:257` cites `:725`
  for the non-writing `git hash-object <path>`, which was at `:790` and is at `:807`. Editing another
  round's pointer in place would move a digest for a reason unrelated to this slice; correcting it by
  measurement, in this section, is what the ledger rule allows.

### Measured runs on the tree this commit contains

`Tests/run.sh` is `set -euo pipefail` and stops at the first failing unit, so the chain's rc is a statement
about the whole run rather than a tally:

| unit | measured verdict line |
| --- | --- |
| StudioCore | `StudioCore: 288 checks passed` |
| ABI TESTS | `ABI TESTS: PASS (104 checks)` |
| ENGINE TESTS | `ENGINE TESTS: PASS` |
| MODEL TESTS | `MODEL TESTS: PASS` |
| MODEL STORE TESTS | `MODEL STORE TESTS: PASS` |
| RUNTIME PROCESS TESTS | `RUNTIME PROCESS TESTS: PASS` |
| RUNTIME V2 TESTS | `RUNTIME V2 TESTS: PASS` |
| MASK QUALITY TESTS | `MASK QUALITY TESTS: PASS` |
| AI DISCLOSURE TESTS | `AI DISCLOSURE TESTS: PASS (69 checks)` |
| AI FAILURE TAXONOMY TESTS | `AI FAILURE TAXONOMY TESTS: PASS (71 checks)` |
| RUNTIME INSTALL TESTS | `RUNTIME INSTALL TESTS: PASS (126 checks)` |
| RUNTIME TRANSFER TESTS | `RUNTIME TRANSFER TESTS: PASS (218 checks, 0 skipped)` |
| UPDATE NETWORK TESTS | `UPDATE NETWORK TESTS: PASS (413 checks)` |

`RUNSH_RC=0` over 13 measured verdict lines, executed with
`RETOUCH_WORKER_PYTHON=/private/tmp/rs-114fix/venv/bin/python3` (CPython 3.13.15), and `0` lines carrying
`✗`. Thirteen lines is the honest tally, not fourteen: `Tests/run.sh:41-42` dispatch two shell runners
(`run-studiocore.sh`, which itself runs the boundary gate, the independent build and the core suite, and
`run-abi.sh`), and `:61-71` dispatch eleven `run_suite` compilations -- so the runner-level inventory and
the verdict-line level inventory differ, and only the latter is measured here. The same chain was run first
**without** that variable, and that run is the control rather than a number: `logs/r17-e1-runsh-full.log`
reaches `RUNTIME V2 TESTS: FAIL (4)` after `ABI/ENGINE/MODEL/MODEL STORE/RUNTIME PROCESS` all PASS, carries
exactly four `✗` lines, and all four print
`set RETOUCH_WORKER_PYTHON or create worker/.venv with Tools/setup-worker-venv.sh`; the chain stops there
under `set -euo pipefail`, and that wrapper did not capture an rc line, so the log proves the cause and not
a count. Nothing in this batch's diff is involved, which is why the variable is set rather than the failures
explained away.

Gate tiers on the same tree are in `logs/r17-e1-tiers-final.log`: L1 `sha256 -c --strict` over all five
sidecars -> `WITNESS_RC=0` with five `OK` lines; `./Tools/test-release-gate.sh` -> `release gate fixtures:
PASS (17 runs, 0 bad)` rc 0; `Tools/ci-contract.py` -> `CI CONTRACT: PASS (39 rules, 0 bad)`;
`Tools/verify-gate.py --expect-integrity 38bb237de60f… --require-interpreter /usr/bin/python3` ->
`gate outer verifier: PASS (113 checks, 0 bad)` rc 0; `./Tests/Conformance/run-conformance.sh` ->
`R1 conformance: PASS` rc 0. The same log's last block is `git status --porcelain` taken *after* all four
tiers ran: it lists this batch's eleven non-`Docs/` edits and **no `Tests/Conformance/*` entry**, so running
the harness, the verifier and the conformance program leaves the two newly anchored members untouched --
which is what makes them safe to anchor at all. (The count is a coincidence worth naming: eleven paths are
dirty in that snapshot and eleven members are anchored, but they are different sets --
`UpdateVerification.swift`, `UpdateController.swift`, `UpdateNetworkTests.swift`, `test-release-gate.sh` and
`release-contract.tsv` are dirty and unanchored, while `release.yml`, `Tools/ci-contract.sha256`,
`Tools/release-workflow.sha256`, `run-conformance.sh` and `conformance.py` are anchored and clean.)

### NOT VERIFIED, and what would close it

* **No runner evidence exists for this head.** `refs/heads/preserve/**` triggers no workflow, and
  `.github/workflows/ci.yml` is `pull_request`-only apart from the `Analyze` pair that push runs on
  `main`/`develop`. To get runner proof the branch needs a `pull_request` against one of the merge-train
  bases (`main`, `develop`, `w5-**`), or a dispatch on a workflow that accepts one. That is an integration
  decision for the leader; this task did not invent a route to it.
* **The owner re-pin is still owed, and is now larger by two files.** `GATE_VERIFIER_SHA256` still holds
  round 14's nine-file `a43c0fa7…`, the head `6607c1db`'s own nine-file surface already hashes elsewhere
  (`4a732abc64749b91393c3c56aa9a25e39954b9de553671b47631a08d897b1bbe`), and this tree's eleven-file surface hashes to `38bb237de60fb589b7ec16289c274a508aac108ad31516979379f4e23c3896c0`. So a CI run on
  this head prints `MISMATCH - the verifier REFUSED TO RUN, this job is red before any rule was evaluated`
  (`ci.yml:187`), the `test … = "$GATE_VERIFIER_SHA256"` on the next line (`ci.yml:190`) fails under the
  step's own `set -euo pipefail`, and `verify-gate.py` is never invoked. That is the tier working as
  designed, not a regression: the job cannot go green on a forged surface. No agent wrote the Variable. *(Dated correction 2026-12-01, TASK R17-E3: the premise of this bullet, that `GATE_VERIFIER_SHA256` "still holds round 14's nine-file `a43c0fa7…`", is **false as measured** -- the Variable does not exist (404, with only `WINDOWS_APP_READY` present), so nothing still holds anything. Two more measured facts: no ref GitHub serves today carries the reading step (`main` `fd2ce021`, `4a5f3b2a`, `82b3b09f` each have a 597-line `ci.yml` with zero occurrences), and an absent Variable renders as the empty string, so a log would print `holds [<unset>]` rather than a stale hex. EOF addendum, section B.)*
* **Live app**: no `ditto` was ever left running against a real release archive; the bound is proven against
  scripted children and one real `/bin/sh`, not a 400 MB extraction. Whether a hung real `ditto` behaves as
  gate 4's shell did is unmeasured, and the updater ships disabled.
* **Windows**: untouched. `release.yml`, `rel_blob` and the Windows host checks are unchanged by this batch,
  so nothing here *needs* a Windows run -- but nothing here was run on Windows either.
* **Packaged acceptance** and `Docs/RELEASE_2.0.0_READINESS.md`: out of scope by assignment.

## Documentation truth sweep (TASK R17-E3, 2026-12-01) — the gate surface, the out-of-band Variable, and the 2026-11-27 Windows runs

Swept tree: branch `docs/r17-truth-sweep-addba1f2`, base `addba1f26adb5035c82841015ada64aa4c77892a`
(tree `e858da42bf188fecac1c5a20e81c8f965a2b07e9`). Nothing in this addendum sits above the previous last line, so
every `Docs/CI_GATES.md:NNN` citation elsewhere in the repository still resolves; the only in-place edits this
sweep made to this file are the single-line dated markers at `:4407` and `:4743`. `git diff --name-only addba1f2 HEAD`
for the whole sweep is `README.md` plus ten `Docs/**` files, so no anchor member moved and every digest below is a
digest of the swept tree as well as of the base.

### A. The anchored surface at this head is eleven members, and the digest reproduces by two mechanisms

`ci.yml:185` holds the member list verbatim, in one `for` loop — that line is the only source of the enumeration:

| # | member | `sha256` of the file at this head (first block) | git blob (identical at `addba1f2` and at the swept head) |
|---|---|---|---|
| 1 | `Tools/verify-gate.py` | `5647d2f6f3a6…cabc698d` | `07b1e86d14f8` |
| 2 | `Tools/gate-probes.tsv` | `beb9e6898e32…0eef936d` | `c4526bd45674` |
| 3 | `.github/workflows/ci.yml` | `1edb26555864…4c7ee2c7` | `5481ab1b12fc` |
| 4 | `.github/workflows/release.yml` | `fca820ca2241…66fed344` | `3a74d7097346` |
| 5 | `Tools/test-release-gate.sha256` | `adf8a1f4ca0a…36b11ec5` | `49cc94a0e0c4` |
| 6 | `Tools/ci-contract.sha256` | `dfd052296322…1657b46e` | `50e954eb4114` |
| 7 | `Tools/release-contract.sha256` | `1b4b4d35b6f1…dbac99d2` | `110cbd056922` |
| 8 | `Tools/ci-workflow.sha256` | `7d6f1ae4e0e2…aa173b59` | `c387cb6204c5` |
| 9 | `Tools/release-workflow.sha256` | `245df15643ae…dda291860` | `c1d81644130e` |
| 10 | `Tests/Conformance/run-conformance.sh` | `c7d4fd5a0949…7fa208e9` | `fcd0f9743905` |
| 11 | `Tests/Conformance/conformance.py` | `4d8e5901d8a0…240af8d3` | `38d3206e4f54` |

Two independent reproductions, both executed on 2026-12-01 against this tree:

1. the workflow's own loop run verbatim through `/bin/sh`, with `sha` resolved by `ci.yml:183`'s search (it picks
   `/sbin/sha256sum` on this host) -> `members=11`,
   `anchor=38bb237de60fb589b7ec16289c274a508aac108ad31516979379f4e23c3896c0` (`logs/r17-e3-anchor-recompute.txt`,
   `logs/r17-e3-manifest.txt`);
2. a blob walk: `git show addba1f26adb…:<member>` hashed in memory, joined with two spaces and a newline per row,
   then hashed -> the same `38bb237de60f…` (`logs/r17-e3-anchor-history.txt`).

So this file's Round 17-E1 row at `:4602` is **true as written**, and so is the value it preserves: the nine-member
`4a732abc64749b91393c3c56aa9a25e39954b9de553671b47631a08d897b1bbe` reproduces for `6607c1db9b242c60a46a955cb4348ba004e12ac9`
by mechanism 2. Every anchor this document names is now backed by an execution rather than by prose:

| head | members named by `ci.yml:185` *at that head* | anchor over those members | where the value is quoted | reproduced 2026-12-01 |
|---|---|---|---|---|
| `d8dbe91901` | 9 | `a33179887fb98f1bce97bc711fdfc940bedcdfa958ad58c805d3817e183159ca` | `Docs/SECURITY_AUDIT_2026-11.md:753` | YES |
| `64a9909746` | 9 | `a43c0fa738826e2a7213aa7e979715c9d9d8e374336438137e8740dd98e68dab` | `Docs/SECURITY_AUDIT_2026-11.md:755`, `:843` | YES |
| `6607c1db9b` | 9 | `4a732abc64749b91393c3c56aa9a25e39954b9de553671b47631a08d897b1bbe` | this file `:4602` ("was"), `:4738` | YES |
| `addba1f26a` | 11 | `38bb237de60fb589b7ec16289c274a508aac108ad31516979379f4e23c3896c0` | this file `:4602` ("now"), `:4739` | YES — authoritative for this tree |

One trap, because it is how a future re-pin goes quietly wrong: applying today's eleven-name list to `6607c1db`
gives `da745a4820caafaab593ff5032c4e01bb4e9a2bbf1dbf1be8bf35604192a4b05`, not `38bb237d…`. The member set is defined
by the workflow **at the head being certified**, not by a convention carried forward, so an anchor is head-scoped and
an out-of-band value is only meaningful against the tree a run actually checked out. Two heads can differ in the
count without either one being "the" surface.

### B. `GATE_VERIFIER_SHA256` has never existed, and no published ref can currently notice

Measured 2026-12-01T06:36:39Z, read-only (`logs/r17-e3-vars-recheck.txt`); nothing in this sweep wrote a setting,
secret or Variable:

```
$ gh api repos/iR0ham/RetouchStudio/actions/variables
WINDOWS_APP_READY = true                                   # the only repository variable
$ gh api repos/iR0ham/RetouchStudio/actions/variables/GATE_VERIFIER_SHA256
{"message":"Not Found","status":"404"}                     rc=1
```

Two consequences, and the second is what the two "still holds" bullets in this file missed:

1. **The owner action is a create, not an update.** `:4404` ("`GATE_VERIFIER_SHA256` still holds round 14's
   `a43c0fa7...`") and `:4737` ("`GATE_VERIFIER_SHA256` still holds round 14's nine-file `a43c0fa7…`") both assert an
   existing stale value. There is no value. Each bullet's own closing line already said "no agent wrote the Variable";
   the dated markers now point at the measurement instead of contradicting it.
2. **No CI run on any published ref reaches the step that reads it.** `main` = `fd2ce021`, PR #141's head
   `4a5f3b2a` and PR #142's head `82b3b09f` each carry a **597-line** `ci.yml` in which the strings
   `GATE_VERIFIER_SHA256`, `gate boundary anchor` and `Run the outer gate verifier` occur **0 times**
   (`logs/r17-e3-prheads-anchor.txt`). `main`'s conformance job asserts `R1 conformance: PASS` and the ABI literals
   (`fd2ce021`'s own `ci.yml:100-109`) but never invokes `Tools/verify-gate.py`. The anchor step entered the history at
   `2dca231` (2026-11-29), which `git merge-base --is-ancestor` reports as **not** an ancestor of `main`
   (`logs/r17-e3-anchor-lineage.txt`), and the 679-line workflow only exists on the unpushed `preserve/**` heads and
   on this branch. So the absent Variable cannot be the reason any recorded run is red — and equally, the gate has
   never been exercised in CI. The fail-closed behaviour is not speculation: it is witnessed locally at `:3848`
   (`GATE_VERIFIER_SHA256=` unset -> run-step rc **1** before the verifier starts, assert rc **2**), which is the
   exact shape an absent Variable takes.

A detail `:4740` gets right in outcome and wrong in print: `ci.yml:179-180` maps the Variable into the step env, so
an absent Variable arrives as the **empty string** rather than an unbound name — `ci.yml:187` therefore selects the
MISMATCH branch, `ci.yml:189` renders `${GATE_VERIFIER_SHA256:-<unset>}` as `[<unset>]`, and `ci.yml:190`'s bare
`test … = "$GATE_VERIFIER_SHA256"` is what stops the step under `ci.yml:182`'s `set -euo pipefail`. No stale hex ever
appears in a log line, so a reader who expects `holds [a43c0fa7…]` will not find it.

### C. Four rows `## Verified runs` was missing: the 2026-11-27 Windows greens

The table at `:323`-`:397` ends its Windows history at run `45101960656` (`:396`, 2026-11-23,
`WINDOWS HOST TESTS: PASS (405 checks)`), so the 2026-11-27 greens were absent even though they are the runs that
tie the 405-check figure to the merge-train heads. They are added here as rows of the same four-column shape rather
than inserted at `:397`, because inserting would move every `CI_GATES.md:NNN` citation below that line:

| Date | Ref | Workflow | Result |
|---|---|---|---|
| 2026-11-27 | `82b3b09f` (PR #142 head, `sec-hygiene-shell-digest`) | `CI` run 46084962841, `pull_request` targeting `main`, started `2026-11-27T23:53:39Z` | all **seven** jobs `completed/success`. `Windows App` job `140792279297`: `WINDOWS HOST TESTS: PASS (405 checks)` at `23:57:53Z` with **14** `UI HOST TESTS: PASS` lines. `Windows StudioCore` job `140792279286`: `StudioCore: 288 checks passed`, `ABI TESTS: PASS (104 checks)`, `R1 conformance: PASS`, `corpus lock: 13 fixtures, 78 cases, 21 references, 11 exports` |
| 2026-11-27 | `4a5f3b2a` (PR #141 head, `w5-200-truthful-docs`) | `CI` run 46084325593, `pull_request` targeting `main`, started `2026-11-27T23:46:19Z` | all seven jobs `completed/success`. `Windows App` job `140790230646`: `PASS (405 checks)` at `23:51:00Z`, 14 UI passes. `Windows StudioCore` job `140790230793`: 288 core checks, ABI 104, `R1 conformance: PASS` |
| 2026-11-27 | `2084a64d` (PR #140's reviewed head, `w5-m3-packaged-acceptance`) | `CI` run 46056298641, `pull_request` targeting `main`, started `2026-11-27T19:22:58Z` | all seven jobs `completed/success`. `Windows App` job `140699497444`: `PASS (405 checks)` at `19:27:53Z`, 14 UI passes. `Windows StudioCore` job `140699497164`: 288 core checks, ABI 104, `R1 conformance: PASS`; `Platform-neutral Conformance` job `140699497384`: `R1 conformance: PASS`. This head's tree **is** `main`'s tree: `fd2ce021` is the merge commit whose second parent is `2084a64d` and both trees are `a30a87ae54baddca8ccd5574f97de018d547f829` |
| 2026-11-27 | `8154a142` (`w5-m3-packaged-acceptance`, superseded within #140 by `2084a64d`) | `CI` run 46030889964, `pull_request` targeting `main`, started `2026-11-27T16:07:26Z` | all seven jobs `completed/success`. `Windows App` job `140614231722`: `PASS (405 checks)` at `16:12:48Z`, 14 UI passes. `Windows StudioCore` job `140614231918`: 288 core checks, ABI 104, `R1 conformance: PASS` |

Every run id, head sha, branch, event, conclusion and job id was read from
`GET /repos/iR0ham/RetouchStudio/actions/runs/<id>` and `GET …/actions/runs/<id>/jobs` on 2026-12-01
(`logs/r17-e3-winruns-meta.txt`, `logs/r17-e3-winruns-jobs.txt`); every needle above comes from that job's own log
fetched with `GET …/actions/jobs/<job>/logs` and stripped of ANSI (`logs/r17-e3-winapp-<job>.log`,
`logs/r17-e3-job-<job>.log`). Nothing was inferred or invented: `46030889964` and `46056298641` are listed separately
because they are two attempts of one PR, and the earlier one is the only record of `8154a142`'s verdict.

### D. Authoritative figures this sweep adopted, each with its source

| figure | value | source class | exact source |
|---|---|---|---|
| Windows host checks | **405** | runner log | `WINDOWS HOST TESTS: PASS (405 checks)` in jobs `140792279297`, `140790230646`, `140699497444`, `140614231722` and `137454625859` (run `45101960656`) |
| UI-automation passes | **14** | runner log | 14 `UI HOST TESTS: PASS` lines per `Windows App` job, all five runs above; true of those runs — the harness gained its 15th verdict print in commit `9354714` (still 14 at `2ccfd15`; `ba5f638` guarded the print sites without changing their number), and since 2026-12-17 the script's default CI set is the six authorized modes unless `-AllowUiHoldModes` opts in |
| Windows `StudioCore` checks | **288** | runner log | `StudioCore: 288 checks passed` in jobs `140792279286`, `140790230793`, `140699497164`, `140614231918` |
| ABI checks | **104** | runner log | `ABI TESTS: PASS (104 checks)`, same four jobs |
| UPDATE NETWORK checks | **413** | pinned literal + local execution | `.github/workflows/ci.yml:294` needle and this sweep's own run: `UPDATE NETWORK TESTS: PASS (413 checks)`, `UNIT_RC=0` |
| golden corpus checks | **428** | local execution | `./Tests/run-corpus.sh` on this tree (`logs/r17-e3-corpus.log`) |
| outer verifier checks | **113 with the anchor flag, 112 without** | quoted from `:4600`, **not re-executed here** | see §F |

### E. Follow-up items this sweep opened and could not act on

Path ownership for TASK R17-E3 was `README.md` + `Docs/**` only, so each of these is a ticket, not a diff. Items
(i)-(vi) are the Windows package-content tickets recorded in `Docs/RELEASE_2.0.0_READINESS.md` Addendum T.8; the new
ones are (vii)-(ix):

* **(vii)** `Docs/CI_GATES.md:4404` and `:4737` are the only sites in the repository that asserted an existing
  `GATE_VERIFIER_SHA256`; both now carry dated markers. The **owner** decision remains: create
  `Settings → Secrets and variables → Actions → Variables → GATE_VERIFIER_SHA256` with the value for the head being
  certified, and understand that doing so makes every `pull_request` run from a head carrying the 679-line workflow
  red until that workflow's own `ci.yml:185` list matches. Because no published ref carries the step, the pin can be
  created before or after the merge — but if it is created first, the first merged head must be the one whose
  eleven-name loop hash it is.
* **(viii)** `Docs/PROJECT_SCHEMA_V5.md:20` still quotes a 295-check Windows figure inherited from an older record.
  It was left untouched because this sweep could not locate a log printing 295 host checks; correcting it to 405
  without that provenance would replace one unsourced number with another.
* **(ix)** The `Docs/SECURITY_AUDIT_2026-11.md` §14.4 renewal recipe is a **nine**-name loop. It is correct for the
  heads it names and wrong for `addba1f26a`. A renewal recipe that hardcodes the member list is a rot hazard: the
  loop at `ci.yml:185` should be the single source, which is a `Docs`-only change the next doc round can make once
  the anchor members themselves stop moving.

### F. NOT VERIFIED

* **No CI run of any kind was produced by this sweep.** The branch was not pushed (the owner's credential prompt is
  unresolved), no PR was opened, and per `:4732` `refs/heads/preserve/**` triggers nothing anyway. Every "seven jobs
  green" row above is quoted from 2026-11-27 and 2026-11-23 runs on *other* heads, which validate *their* trees.
* `Tools/verify-gate.py` was **not** executed by this sweep, so the 113/112 outer-verifier counts at `:4600` and the
  `PASS (105 checks, 0 bad)` sites are carried forward, not re-measured. What this sweep proved is only the anchor
  digest itself — which is the input to `V-A6`, not a substitute for the tier.
* The claim "an absent Variable renders empty" is a read of `ci.yml:179-190` plus the local witness at `:3848`; it has
  never been observed on a runner for this workflow, because no such run exists.
* Whether `main`'s 597-line workflow *should* carry the anchor step is an integration decision, out of scope here.

### G. Gate-anchor invariance of this sweep (measured 2026-12-01, TASK R17-E3)

* The eleven-name manifest loop at `ci.yml:185` lists only `Tools/**`, `.github/workflows/**` and
  `Tests/Conformance/**` paths: no `Docs/**` entry and no `README.md` participates in the anchor. Recomputing
  the composite digest from the blobs of `addba1f26adb5035c82841015ada64aa4c77892a` and again from the head of
  `docs/r17-truth-sweep-addba1f2` yields one and the same value on both refs,
  `38bb237de60fb589b7ec16289c274a508aac108ad31516979379f4e23c3896c0`, which is the §A eleven-member anchor;
  all eleven per-member file hashes are identical across the two refs (transcript
  `logs/r17-e3-anchor-invariance.txt` in the evidence package).
* Consequence: this documentation sweep cannot move the gate boundary. Whatever head a
  `GATE_VERIFIER_SHA256` value is certified against, carrying, preserving or merging these `Docs`/`README`
  edits leaves the `:178-193` step's MATCH/MISMATCH decision untouched. §B and §E(i) are about whether the
  Variable exists at all, never about whether these files perturb it.
* Reproduce by reading the `for f in …` list at `ci.yml:185`, hashing each member blob per ref with
  `git show <ref>:<path>`, joining the lines as `<sha256>  <path>` with one trailing newline, and hashing
  that text. Build the joined manifest in a file before hashing it: per-line shell command substitution has
  produced a false composite digest for this author before, and the digest is only meaningful as a whole.

## Windows payload verdict needles and the disclosure repair (TASK R18-I-FIX2, 2026-12-03)

### A. Three verdict lines joined the `Windows App` assert step

The log assertion at `ci.yml:648`, whose needle array is `ci.yml:652-657`, now demands three lines beside the
five it already required:

| Needle | Printed by | Reaches the log only if |
| --- | --- | --- |
| `WINDOWS PAYLOAD RULE TESTS: PASS` | `Tools/build-windows.ps1:141` | `Tools/test-windows-payload.py` exited 0 **and** its own output carried a `Ran N tests` line -- the guards at `:133-140` throw otherwise |
| `WINDOWS PAYLOAD PRUNE: PASS` | `Tools/build-windows.ps1:527` | the survivor guard at `:517-520` did not throw |
| `WINDOWS PAYLOAD CHECK: PASS` | `Tools/windows-payload.py:1005` | the report's own `verdict` field read `PASS` -- the literal is interpolated, never asserted |

This closes the gap the round-2 `winpkg` review recorded as NF-2: the rule engine's suite had never been
named by any workflow, so a skipped or deleted suite call could not fail a leg. Each line is fail-closed by
shape, not by wording -- a suite the runner never invokes prints nothing, and printing nothing now throws.

One limit is worth stating rather than leaving to the next reader: a log needle proves the line was printed,
not the work underneath it. A verdict this script asserts about itself would still satisfy the first needle if
someone deleted the suite call and left the `Write-Host` in place, because `$LASTEXITCODE` would then carry the
previous python probe's zero. That is why `build-windows.ps1` now captures the suite's output and refuses unless
the unittest runner's own `Ran N tests` line is in it -- the marker comes from the suite, not from this script,
and it is a format rather than a count, so no number is pinned. `WINDOWS PAYLOAD CHECK: PASS` has the stronger
property already, since the literal is printed by `Tools/windows-payload.py` from its own computed verdict, and a
prune loop which was deleted cannot survive the payload check that follows it: the `.lib` and `.pdb` files it
would leave behind are block-severity denials, so the check reports FAIL and the needle never appears.

### B. Anchor effect -- three of eleven members moved, not two

The task brief expected `(B)` to move `ci.yml` and `Tools/ci-workflow.sha256`. It moves a third member, and
that is structural rather than incidental: `.github/workflows/ci.yml` has two pinned identities, the sha256 in
`Tools/ci-workflow.sha256` **and** the git blob id in `Tools/release-contract.tsv:46` (`ci_blob`), which
`Tools/ci-contract.py:459-463` requires to be the single 40-hex row and
`Tools/test-release-gate.sh:842-891` re-derives with `git hash-object`. Re-pinning that row re-signs
`Tools/release-contract.sha256`, and that file is itself an `GATE_SURFACE` member. So one needle change touches
`ci.yml`, `Tools/ci-workflow.sha256` and `Tools/release-contract.sha256`.

`.github/workflows/release.yml` did **not** move. Neither did `Tools/verify-gate.py`, `Tools/gate-probes.tsv`,
`Tools/test-release-gate.sh` or its sidecar, `Tools/ci-contract.py` or its sidecar,
`Tools/release-workflow.sha256`, or the `Tests/Conformance` pair. `(A)` and `(C)` live in
`Tools/build-windows.ps1`, `Tools/winpe.py` and `Tools/test-windows-payload.py`, none of which is a member or
appears in any `Tools/*.sha256` sidecar (measured over all five sidecars at this head), so they are
anchor-neutral. `Docs/**` is gate-neutral per §G above.

### C. The `D:\a\` disclosure the payload gate blocks on is a reuse defect, not a source defect

Run `47038400556` reported `blocking: 5` with `verdict: FAIL`, five `path-disclosure` findings on the literal
`D:\a\`. Its own `build-windows-app-publish` artifact (sha-256 `3dc1839d4eb3fae9...`) splits them:

* Three are `RSDS`/CodeView records naming our own `Windows\RetouchStudio.*\obj\Release\...` PDB paths inside
  `RetouchStudio.AI.dll`, `AI/RetouchStudio.AI.dll` (offset `0x18540`, GUID `b838ea91...`) and
  `AI/RetouchStudio.AI.Worker.dll` (offset `0x2444`). They are there because the symbol-bearing AI-worker test
  publish runs *before* the shipping publishes and `DebugType` is not an input to MSBuild's up-to-date check, so
  `-p:DebugType=none -p:DebugSymbols=false` configured a compile step that never ran. `RetouchStudio.dll`,
  `RetouchStudio.Core.dll` and `RetouchStudio.Imaging.dll` were compiled cold by the same command line and carry
  no record, which is the control case.
* Two are the identical record at offset `0x21644` of `RetouchStudio.App.exe` and
  `RetouchStudio.AI.Worker.exe`, naming `D:\a\_work\1\s\src\runtime\...`. That is Microsoft's own apphost
  template build root, present in the SDK's `apphost.exe`, unreachable from any property our `.csproj` files
  control. The only local difference is which runtime the template was built for: the two files above come from
  the self-contained publishes; a shared-framework `RetouchStudio.AI.Worker.exe` is absent from the payload.

`Tools/build-windows.ps1` therefore deletes `Windows/RetouchStudio.*/{bin,obj}/$Configuration` before the two
shipping publishes, with a survivor guard, and closes the three first-party findings. The detector was not
narrowed: no rule, needle, `blockExtensions` entry or `firstPartyPrefixes` value was edited.

**Unresolved, by contract rather than by oversight:** the two apphost records remain, so the payload verdict on
this head is expected to be `blocking: 2` and the gate stays red until the ownership question is answered. The
rule attributes first-party status by filename prefix (`retouchstudio*`), and the apphost *is* our filename
carrying Microsoft's bytes. Three remedies exist -- post-publish PE surgery on the debug directory,
`-p:UseAppHost=false` plus a renamed `dotnet exec` launcher, or classifying the apphost template as
non-first-party in `Tools/windows-payload-rules.json` -- and each is a product or gate-semantics decision, so
none was taken unilaterally here. `rules.json`'s disclosure `comment` ("never in a shipped binary") is refuted by
measurement for Microsoft's own template and is listed as a follow-up.

### D. NOT VERIFIED

* No Windows claim in this section is local. `pwsh` cannot execute on this host and there is no .NET SDK, so
  `Tools/build-windows.ps1` was **never run** here; every statement about it is a read of the script plus the
  byte evidence in the round-18 artifact. The repair is proven only by a runner leg on this head.
* The three needles above have not been observed in a runner log for this head at the time of writing, and the
  mutation witness that shows the `RULE TESTS` needle going red when the suite call is neutralised is recorded in
  the task register, not here.
* Whether the clean changes any published byte outside the three debug-directory records is unmeasured until a
  runner produces a payload report for this head.


## Apphost CodeView strip: the last two `D:\a\` blocks (TASK R18-I-FIX3, 2026-12-03)

Head: `6a8c64069529cc933d57d53b04f0a927f9fad4d8` (PR #145's head). Branch:
`r18/i-fix3-6a8c640`. The remedy chosen is recommendation (1) of the three that the previous section
(FIX2 §C) listed as owner decisions: post-publish PE surgery on the debug directory. Recommendations (2)
(`-p:UseAppHost=false` plus a `dotnet exec` launcher) and (3) (classifying the apphost as non-first-party
in `Tools/windows-payload-rules.json`) were rejected -- the first breaks the double-click entry point, the
second changes a detector to make a gate pass. No rule, severity, needle, `blockExtensions` entry or
`firstPartyPrefixes` value was edited anywhere in this slice.

### A. What changed, and where

| Path | Change | Anchor member? |
| --- | --- | --- |
| `Tools/strip-apphost-codeview.py` | new, 450 lines -- the clear, its refusals and its audit log | no |
| `Tools/build-windows.ps1` | `+41` lines: `$stripTool` declared at `:83` and added to the required-tool loop at `:94`; the step `clearing the apphost CodeView disclosures` at `:441-476`, between "runtime modules copied" (`:439`) and the `4c-pre` prune (`:478`) | no |
| `Tools/test-windows-payload.py` | `+310` lines in two commits, 17 cases in the new `AppHostCodeViewStripTests`; suite total `Ran 121 tests` -> `Ran 138 tests` | no |
| `Tools/windows-payload-rules.json` | `:431` `comment` text only (see §D); no rule field changed | no |
| `Docs/CI_GATES.md` | this section, plus two row numbers in the previous section's §A re-based on the new script numbering | no |

The step refuses the leg three ways: a non-zero tool exit, the absence of one literal
`APPHOST CODEVIEW STRIP: PASS` line in the captured output, or a missing target afterwards. Its needles
come from `--rules Tools/windows-payload-rules.json`, never from `argv`, because a pattern ending in a
backslash does not survive `$PSNativeCommandArgumentPassing`'s legacy value.

The slice is four commits on `r18/i-fix3-6a8c640`: `cbee2cb` (tool + build step), `2d840b1` (the 17 cases),
`52b84df` (the no-write-on-refusal invariant), and the docs commit carrying this section and the rules
comment. Disclosed ordering defect: `2d840b1`'s message describes the byte-identity assertion that only
`52b84df` adds, so that commit alone does not contain what its sentence claims. Neither commit was amended
after writing; the correction is here instead.

### B. Measured on Microsoft's real binaries, not on the fixture

Executed against the two apphost files of the archived `build-windows-app-publish` artifact, copied to
scratch (the archive itself was not modified). Interpreter `/opt/homebrew/bin/python3.13`, under
`-W error` after the docstring was made raw.

| File | bytes | sha256 before | sha256 after | ranges written |
| --- | --- | --- | --- | --- |
| `RetouchStudio.exe` | 162304 -> 162304 | `bec0d2cd17863ba79219974139d44301dd8ecb8f2ab4464e3535d9898d1d0c34` | `340cd10cb7d13283c05e3eaf6c72be116aa89572c35a38ac0c62ccd280137050` | `0x21644-0x216a5` (97) + `0x20790-0x2079c` (12) |
| `AI/RetouchStudio.AI.Worker.exe` | 162816 -> 162816 | `9261984f3737816c34c40ac356d6251994abbd8fc3516565d29f3d753d222de4` | `5733f89589bc6fbd54e72254c02fc6eb492853c76494ae7afd20a85c027f2761` | `0x21644-0x216a5` (97) + `0x20790-0x2079c` (12) |

* 109 bytes written per file; **103 differ**, because six bytes of the entry tail were already zero. Both
  files keep their exact length and every other byte is bit-identical. The needle sits at `0x21644` in
  both, as recorded before the strip.
* Debug directory before: `[0] type=2 size=121 rva=0x22e2c ptr=0x2162c; [1] type=12 size=20; [2] type=13
  size=988; [3] type=20 size=4`. After: `[0] type=2 size=0 rva=0x0 ptr=0x0`, entries 1-3 byte-identical.
  The record keeps its `RSDS` signature, GUID and age; only the path bytes are erased.
* Second invocation over the same files writes nothing (`written: no`) and leaves the digests unchanged.
* Payload check over an APFS clone of the whole payload with the two files replaced:
  `blocking: 5 -> 3`, files carrying any disclosure pattern `46 -> 44`, third-party `report` findings
  unchanged at 41, `verdict: FAIL` in both cases. The three survivors are the managed-assembly family that
  FIX2 §C attributes to the symbol-bearing AI-worker test publish -- the residue the FIX2 intermediate-
  directory clean addresses, not this slice. **A payload from this archived run can therefore never show
  `blocking: 0` locally; only a publish made after that clean can.**
* `createdump.exe` and `AI/createdump.exe` carry the same template record and are counted (reported, not
  blocked) because their filename is Microsoft's own. That is the whole reason the strip acts on exactly
  two paths: the apphosts block solely because `dotnet publish` renamed Microsoft's launcher to our
  product name.

### C. Mutation witness for the tool

`mut/run-mutations.py` (scratch) inverts or deletes one decision per run and re-executes the real suite
against the mutated copy; the pristine copy is re-established before each row. Baseline: `rc=0`,
`Ran 138 tests ... OK`.

| id | mutation | result | failing tests |
| --- | --- | --- | --- |
| M01 | hollow the path range | DETECTED | 6 |
| M02 | drop `plan()`'s post-condition | DETECTED | 3 |
| M03 | clear the whole record (signature, GUID, age too) | DETECTED | 1 |
| M04 | drop the Authenticode refusal | DETECTED | 1 |
| M05 | invent a span for a record in no section | DETECTED | 1 |
| M06 | drop the record-overlap refusal | DETECTED | 1 |
| M07 | drop the `RSDS` layout refusal | DETECTED | 1 |
| M08 | drop the entry-tail clear | DETECTED | 8 |
| M09 | clear non-disclosing records too | DETECTED | 1 |
| M10 | write `0xEE` instead of zeros | DETECTED | 6 |
| M11 | report a stale after-digest | DETECTED | 3 |
| M12 | delete the `PASS` verdict line | DETECTED | 1 |
| M13 | drop the re-read size check | SURVIVED -- unreachable | 0 |
| M14 | drop the re-read needle check | SURVIVED -- unreachable | 0 |

12 of 14 detected. M13 and M14 are recorded as defence-in-depth rather than as gaps: an in-place zero write
cannot change a file's length, and `plan()` already refuses before any byte is written, so no input this
tool accepts can reach either check. M10 exists precisely to prove that the re-read zero-verification is
not dead code.

### D. Requirement (6): the rules comment was false and is now true

`Tools/windows-payload-rules.json:431` claimed the disclosure patterns are "never in a shipped binary". FIX2
§C had already refuted that by measurement, and the copy cited here is a shipped binary. The comment now
states the measured facts -- that the pattern was found in the two shipping apphosts at `0x21644` in
Microsoft's own template record, that an apphost is a shipped binary so the hit blocks, and that
`Tools/strip-apphost-codeview.py` clears it before the check runs without narrowing the rule. Only the
`comment` string changed; `disclosure.patterns`, severities and prefixes are untouched, so what the detector
decides is unchanged and it still blocks a first-party path anywhere else
(`test_the_detector_still_blocks_a_path_outside_the_debug_record`).

### E. Corrections to the section above, with the evidence

1. **`RetouchStudio.App.exe` is a misname.** The shipped apphost is
   `build/windows/app/RetouchStudio.exe` (`bec0d2cd17863ba7...`); the other is
   `build/windows/app/AI/RetouchStudio.AI.Worker.exe` (`9261984f3737816c...`), both read from the
   `PAYLOAD-MANIFEST.sha256` of the same artifact. The offset `0x21644` and the record content are as
   recorded. Historical text is left in place; this is the dated correction.
2. **"expected to be `blocking: 2`" is superseded.** On a payload that also carries the un-cleaned AI
   intermediates the measured figure is 5, and after this strip the archived tree still measures 3 (§B).
   `blocking: 2` was only ever the apphost share of the count, and it is now repaired rather than
   awaiting a decision.
3. **"listed as a follow-up" for the rules comment is closed by §D.**
4. **A prerequisite count was one commit stale.** `Ran 120 tests` is the *base* head's total
   (`R18-I-FIX2.md:558`); the leg for `6a8c64069529cc933d57d53b04f0a927f9fad4d8` printed
   `Ran 121 tests in 4.760s` (`phase-i-fix2/logs/windowsapp-144063200178.log:1158`), which is the number
   this slice starts from.

### F. Line drift introduced by this slice

`Tools/build-windows.ps1` grew 4 lines before old `:80` and 37 more before old `:436`, so every citation of
it below those points now reads low. Registering rather than editing, because the affected documents are
not this slice's deliverable:

| Citation site | Cites | Correct line now |
| --- | --- | --- |
| `Docs/CI_GATES.md:249` | `:160-162` | `:164-166` |
| `Docs/RELEASE_2.0.0_ACCEPTANCE.md:821` | `:225` | `:229` |
| `Docs/RELEASE_2.0.0_READINESS.md:279`, `:3338` | `:138` | `:142` |
| `Docs/RELEASE_2.0.0_READINESS.md:1528`, `:3064` | `:225` | `:229` |
| `Docs/RELEASE_2.0.0_READINESS.md:1796` | `:226` | `:230` |
| `Docs/RELEASE_2.0.0_READINESS.md:2398` | `:214` | `:218` |
| `Docs/RELEASE_2.0.0_READINESS.md:2438` | `:238` | `:242` |
| `Docs/RELEASE_2.0.0_READINESS.md:3400` | `:224` | `:228` |

`Docs/CI_GATES.md:251` cites `:37-38`, above the first insertion, and is still correct. The `:160-162` row
needs more than the shift: at `:164-166` now, exactly as at `:160-162` before it, those lines declare build
directories rather than stamping a version -- that cite was already stale when this slice found it, and the
lines it means are `Tools/build-windows.ps1:394` and `:401` (previously `:390` and `:397`). The two rows of
§A in the previous section were re-based as part of this slice (`:137` -> `:141`, `:486` -> `:527`) by
reading the new file, not by applying the shift.

### G. Anchor invariance

`GATE_SURFACE` is still eleven members and the anchor is still
`4f79b1d5d3dd462f70f4492ba610c480ab79db9c534d39f4df4e4d459aeba23d`, reproduced after the change by both
mechanisms: the shell loop over a manifest built in a file (11 lines, 1035 bytes, final byte `\n`) and
`Tools/verify-gate.py`'s own `gate_surface_digest`. Each member's worktree sha256 equals its blob at
`6a8c64069529cc933d57d53b04f0a927f9fad4d8`, and `git diff --name-only` lists only `Docs/CI_GATES.md`,
`Tools/build-windows.ps1`, `Tools/test-windows-payload.py`, `Tools/windows-payload-rules.json` (plus the new
untracked tool). No member was edited, so no anchor recommendation is needed.

There is also no numeric test-count pin to move: `Tools/build-windows.ps1:137` matches `^Ran [0-9]+ tests`
without a literal, `.github/workflows/ci.yml:278` pins `${expected_worker_tests}` for the *worker* suite
only, and the assert step at `ci.yml:657` needs three verdict literals. `121 -> 138` is therefore free.

### H. NOT VERIFIED, added to FIX2 §D

* `Tools/build-windows.ps1` has still never executed: `pwsh` on this host is a Linux binary and there is no
  .NET SDK, so step `4c-codeview` is proven only by reading and by the tool's own tested contract.
* No runner-produced apphost has been inspected. The digests in §B are Microsoft's template bytes as
  archived, which is the same object a publish renames, but the claim "a `6a8c640` + this slice publish
  contains no `D:\a\` in the apphosts" needs a leg.
* **Worker executability after the strip is unproven.** `Invoke-GuiSmoke` launches the root
  `RetouchStudio.exe`, but the build never runs `AI/RetouchStudio.AI.Worker.exe` from `$appDir` -- the AI
  tests point `RETOUCH_AI_WORKER` at `$aiTestDir`, which is a separate publish tree. A stripped worker
  starting, and inference through it, remain open until a leg does it.
* Package content (`ZIP`, `MSI` cabinets, `MsiFileHash`), the installed app, Windows GUI behaviour, and any
  Authenticode re-signing are outside what was measured here. The strip refuses a certificate-bearing
  image, so on a signed build the ordering (strip before packaging, signing after) must be confirmed on a
  leg that actually signs.

## Round 18-I-FIX4: both lineages in one candidate, and the controlled re-sign that required (TASK R18-I-FIX4, 2026-12-03)

This section is the record of the consolidation merge whose first parent is the gate lineage head
`aed2698e` (branch `r18/i-fix3-6a8c640`, the Apphost CodeView strip) and whose second parent is the
updater re-derivation `df6f2be6` (branch `r18/f4-*`). Nothing here merges into `develop` or `main`.

### A. Ancestry, measured before anything was merged

The task brief asserted two containments that the graph does not support, so every pair was asked of
`git merge-base --is-ancestor` and the exit code recorded (`0` = the row commit is an ancestor of the
column commit, `1` = it is not). Full output: `logs/containment-matrix.txt`, `logs/anatomy.txt`.

| ancestor \ contained in | develop `fd2ce021` | #143 `8a20cbfc` | #144 `b801c849` | #145 `6a8c6406` | #146 `e730f148` | #147 `9fd59eb7` | FIX3 `aed2698e` | F4 `df6f2be6` |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| develop `fd2ce021` | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| #143 `8a20cbfc` | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 1 |
| #144 `b801c849` | 1 | 1 | 0 | 1 | 1 | 1 | 1 | 1 |
| #145 `6a8c6406` | 1 | 1 | 1 | 0 | 0 | 0 | 0 | 1 |
| #146 `e730f148` | 1 | 1 | 1 | 1 | 0 | 1 | 1 | 1 |
| #147 `9fd59eb7` | 1 | 1 | 1 | 1 | 1 | 0 | 1 | 1 |
| FIX3 `aed2698e` | 1 | 1 | 1 | 1 | 1 | 1 | 0 | 1 |
| F4 `df6f2be6` | 1 | 1 | 0 | 1 | 1 | 1 | 1 | 0 |

What that proves, and what it refutes:

* `8a20cbfc` is carried by #144, #145, #146, #147 and FIX3, and `6a8c6406` is carried by #146, #147
  and FIX3. So #143 and #145 need no separate merge: they close as merged-by-inclusion when the
  lineage that contains them lands.
* `b801c849` (#144) is an ancestor of nothing but itself. The brief's phrasing invited the conclusion
  that the gate branches already carry it; they do not. #144 is the only ref that contains both
  lineages, and it is a merge of `8a20cbfc` with `df6f2be6` -- it does not contain `6a8c6406`, so it
  is not the consolidation vehicle either.
* `df6f2be6` is contained only in `b801c849`. FIX3 does not carry the updater work, which is exactly
  why this merge exists.
* #146 and #147 are siblings: neither contains the other, both contain #145, and each adds exactly one
  unique commit -- `e730f14` "WITNESS (do not merge): delete the payload rule suite step entirely" and
  `9fd59eb` "WITNESS2 (do not merge): stub the rule-suite call, keep both guards". They are mutation
  witnesses published as draft PRs, not integration candidates.

`merge-base(aed2698e, df6f2be6)` = `9166b39556a4b67639c8d6294e7cb1080efc5838`.

### B. The overlap is four paths, not five

`Logs/overlap-paths.txt` lists the paths both sides changed since that merge base:
`.github/workflows/ci.yml`, `Tools/ci-workflow.sha256`, `Tools/release-contract.sha256`,
`Tools/release-contract.tsv`. **`Docs/CI_GATES.md` is not one of them** -- the file is blob
`18273d44…` at `9166b395`, `8a20cbfc`, `df6f2be6` and `b801c849`, and only the gate lineage edited it
(`25a95050…` at FIX3). The brief predicted a fifth conflict there; there was none to resolve, and this
section is added to the surviving side without a merge conflict.

`Tests/UpdateNetworkTests.swift` also did not conflict: it is absent from develop's lineage overlap
because only the updater side touched it since the merge base. The merged tree therefore carries blob
`789022a6…` -- the F4 version -- and **not** the `2bf3b745…` the brief named. The brief's *consequence*
(436 checks) is nevertheless what the merged tree prints, so the correction is about identity, not
about the number.

### C. How each overlapping path was resolved

1. `Tools/release-contract.tsv` (1 textual conflict, row 46 `ci_blob`). Resolved append-only: the
   merged note keeps the fifth re-pin verbatim, then the R18-F **sixth** re-pin addendum (2026-12-01)
   from `df6f2be6`, then the R18-I-FIX2 **seventh** re-pin addendum (2026-12-03) from `aed2698e`, then
   this commit's **eighth** re-pin. Both parents' blob values stay quoted inside the note even though
   neither is this row's value any more, because the ledger does not delete evidence. The row is 93
   lines and one `ci_blob` row, the same shape each parent had.
2. `.github/workflows/ci.yml`. Git merged it with no hunk conflict, and the result was proven to be a
   union rather than a guess: diffed against `aed2698e` the only changed lines are the `:294` needle
   `422 -> 436` (the R18-F side), and diffed against `df6f2be6` the only changed lines are the
   `:646` comment and the three `WINDOWS PAYLOAD …: PASS` needles at `:653-657` (the R18-I-FIX2 side).
   679 lines, zero conflict markers, `CI_INV_PIN` / `CI_ANCHOR_PIN` unmodified.
3. `Tools/ci-workflow.sha256` and `Tools/release-contract.sha256`. Regenerated with the repository's
   own procedure -- `/sbin/sha256sum <target>` written verbatim over the sidecar from the merged bytes
   in this same commit -- never hand-composed. `Tools/release-contract.sha256` was signed after the
   tsv was final, so it digests the resolved row and not the conflicted one.
4. `Tools/test-release-gate.sha256` was **not** re-signed here. It did not conflict; the merge took the
   FIX3 harness (`e7d7a5c244` blob / `8787b23c…` sha256), which is the side that changed it since the
   merge base.

### D. The count pins agree with what the merged chain prints

`.github/workflows/ci.yml:294` reads `'UPDATE NETWORK TESTS: PASS \(436 checks\)'`; the mirror in the
merged `Tests/UpdateNetworkTests.swift` is `let checksBeforeInvariant = 435` at `:208`, i.e. `N` and
`N-1` as the F-C skip-site contract requires. This is the F4 side's value: fourteen update-tier check
sites were added in round 18-F, and the gate lineage's 422/421 pair no longer describes this tree. That agreement is a reading of two literals; whether the merged chain *prints* 436 is
answered separately by an executed `./Tests/run.sh`, recorded in `R18-I-FIX4.md`, not here. The
F-C skip-site invariant itself is intact in the merged file: `let checksBeforeInvariant = 435` at
`:208` with its arithmetic trail (430 + 5), and the invariant check "no check site was silently
skipped (F-C)" last at `:4357`.

### E. The anchor of the merged tree, and the member-by-member proof

Computed with the repository recipe -- `Tools/verify-gate.py`'s own `manifest_text` and
`gate_surface_digest` over the eleven `GATE_SURFACE` members in their defined order, lines written to a
file and hashed once -- and reproduced independently by a shell loop whose bytes matched the manifest
byte-for-byte (`logs/anchor-consolidated-manifest.txt`,
`logs/anchor-shell-loop-merged.txt`, `logs/anchor-member-table.txt`):

```
a0e32b7f088c2cc31d255ef2f392ea75024572f73acc5b58e8e2e69673347cfc
```

11 lines, 1035 bytes, trailing newline. Three members moved relative to `aed2698e`, and the other eight
are byte-identical:

| member | sha256 at `aed2698e` | sha256 at the consolidated head | state |
| --- | --- | --- | --- |
| `Tools/verify-gate.py` | `9a59f6d9d837d7d21a6e94d5c185c5d5b4b3885a1c656b51fd8e2bbe72dccada` | identical | same |
| `Tools/gate-probes.tsv` | `6aa2d96a59d50862339923ac4510e7dc9d4d910273b9f21f0c86ca1f1892eae7` | identical | same |
| `.github/workflows/ci.yml` | `88342a53e3fb44d5c3eced04ab2ab168bee4d21461504e65d45d42435d1bd296` | `10bc70aa6adb853a34e0a7391a31a2a97fa7c726cb7cbc54027e7d4f9055b3f8` | MOVED (merge) |
| `.github/workflows/release.yml` | `fca820ca2241a9374cff70db105a0c70472984ba82d2ca3bb842828466fed344` | identical | same |
| `Tools/test-release-gate.sha256` | `8787b23c1179d93019a14d06efb6a0e146e6e49669db6df1a70051b6d7529acf` | identical | same |
| `Tools/ci-contract.sha256` | `dfd052296322cc536f92ba8fbc207e0f1778e194608b218d732a4d9e1657b46e` | identical | same |
| `Tools/release-contract.sha256` | `8ed8a62ff9574c615490e560969fc6a724abb8ee4cceab546276421d46834adc` | `87e5ee3d09a613bf0498d83c57a7f6f4befab7b5b637ec7eccbba12052c97639` | MOVED (re-sign) |
| `Tools/ci-workflow.sha256` | `1c8c3d5dfaa4763952541438e9adfcdf2be29a1097e163de12e35dfbab3d3da9` | `80e3bc3e4aff3bfc99522a8a90db16c8ca137a484ca775a2702b779b3047396d` | MOVED (re-sign) |
| `Tools/release-workflow.sha256` | `245df15643ae9ef430a2012fa6d95e5d4df43aba78e1005863ed3c0dda291860` | identical | same |
| `Tests/Conformance/run-conformance.sh` | `c7d4fd5a094935ac3d84d520f9ddedd706fc368df717f2d3a32722c77fa208e9` | identical | same |
| `Tests/Conformance/conformance.py` | `4d8e5901d8a0d3f2ea68f1990ad2788f06142a606fcf096d469a138240af8d3a` | identical | same |

Anchors of the parents, measured the same way from their committed blobs, so the lineage stays
traceable: `aed2698e` = `4f79b1d5d3dd462f70f4492ba610c480ab79db9c534d39f4df4e4d459aeba23d`,
`df6f2be6` = `84ebe429ae69046d35656ba0ba5a6e9624bd9377d67814cef284347b401ae493` (equal to its own base
`b792cdb1`, which is what round 18-F claimed for it), and this consolidation = `a0e32b7f…`. An anchor
is a property of a head, so `4f79b1d5…` and `84ebe429…` are not superseded by `a0e32b7f…` -- they stay
true for the heads they were measured on, and only a checkout of *this* tree may quote *this* digest.

**This is the controlled re-sign.** Two sidecar members moved because the merged workflow and the
merged contract row moved, not because a witness was relaxed; the anti-softening witnesses in
`Tools/test-release-gate.sh` are re-run against the re-signed sidecars and the mutation pass over them
is recorded in `R18-I-FIX4.md`, not claimed here.

### F. Line-reference correction for the R17-E1 item-2 paragraph (`:4536`-`:4557`)

The `UpdateVerification.swift` citations written at `addba1f26` were exact for that head and are stale
in the merged tree, because the F4 lineage inserts 86 lines above them. Measured in this tree
(`git grep`-free direct scan of the committed blob, `logs/anatomy.txt` companions):

| symbol | cited as | `addba1f26` (verified) | consolidated head |
| --- | --- | --- | --- |
| `reapDeadline` | `:468` | `:468` | `:554` |
| `reapPoll` | `:472` | `:472` | `:558` |
| `UpdateChildOutcome` | `:475` | `:475` | `:561` |
| `reapBounded` | `:493` | `:493` | `:579` |
| `stop` | `:514` | `:514` | `:600` |
| `extractionRefusal` | `:534` | `:534` | `:620` |
| `reapExtraction` | `:549` | `:549` | `:635` |
| remaining `process.waitUntilExit()` | `:257` | `:257` | `:310` |
| `waits == 1 && reapCalls == 2 && polls == 1` | `Tests/UpdateNetworkTests.swift:3707` | `:3707` | `Tests/UpdateNetworkTests.swift:3892` |

So the round-18-F assertion that `extractionRefusal` sits at `:523` in the addendum's head is refuted:
it is `:534` at `addba1f26`, and `:620` here. The paragraph above was not rewritten; this table is the
dated correction, and the historical line numbers stay quoted because they were true when written.

### G. NOT VERIFIED in this section

* No merge into `develop` or `main`, no tag, no GitHub Release, no `GATE_VERIFIER_SHA256` Variable
  write happened here.
* The Windows App leg of the strip (PR #148, run `47065073092`) had not finished when this section was
  written; `Tools/build-windows.ps1` has still never executed on a runner to completion, so the strip's
  real-binary verdict, worker executability after stripping, package content, MSI behaviour, signing and
  notarisation remain open. The macOS Integration and Conformance legs of that run are red/in progress
  and are being diagnosed by the Test Engineer, not here.
* The anchor `a0e32b7f…` is a local measurement of a local tree. Until a runner checks this head out and
  `Tools/verify-gate.py --expect-integrity` is executed against it, it has no GitHub-side evidence.

### H. What this candidate deliberately does not contain

`git ls-remote origin` measured for this task returns `refs/heads/develop` = `refs/heads/main` =
`fd2ce021`, `refs/pull/145/head` = `6a8c6406`, `refs/pull/146/head` = `e730f148`,
`refs/pull/147/head` = `9fd59eb7`, `refs/pull/148/head` = `aed2698e`, and no `r18/**` ref beyond the
fourteen listed in `logs/open-prs.txt` and `logs/anatomy.txt`. Shared project memory dated the same day
records a further round-18 fix at `72ed9161` (a `Tests/run.sh:55` per-unit exit-code capture plus a
`ci.yml` growth from 679 to 687 lines and an UPDATE NETWORK needle move to 451, with a new anchor
`b9711961…`). **No such commit or ref exists on the remote at the time of writing**, and it is not
reachable from either parent of this merge. If that work is published and becomes the #145 head, this
candidate must be forward-merged against it rather than re-derived, and the 679-line invariant, the
`:294` needle and the anchor recorded in section E all move again. Until then, the merge base and the
pins above describe exactly two parents: `aed2698e` and `df6f2be6`.

*Re-measured 2026-12-04 at `develop` = `f538fc092aafc5e1b77b9d2f6fbf15d93e29fa15` (TASK R200-C-CLOSE):
`.github/workflows/ci.yml` is still 679 lines with blob `d55c93434a96e5427bd92da0cb51112eed15eb80`, and
`:294` still reads `'UPDATE NETWORK TESTS: PASS \(436 checks\)'. The 687/451 shape §H refuted is still
absent from every reachable head.*

## Round 200-C record corrections: two witness-site claims and the provenance of the pin block (TASK R200-C-CLOSE, 2026-12-04)

No existing line of this file is edited or deleted by this commit *(2026-12-05 R200-E correction: true of commit `34f97f7b`, which this sentence describes; the follow-up repair `5d1f8030` rewrote 7 existing lines of this addendum in place and added 34 more — `git diff --numstat 34f97f7b 5d1f8030 -- Docs/CI_GATES.md` -> `41 7`, the in-place path corrections §C's final bullet self-declares — so any PR-level reading of this sentence is superseded here; the sentence stays verbatim because it records ITS commit)*. The only text it adds above this heading
is the dated re-measurement note under §H of the R18-I-FIX4 section, which is itself purely additive. This is
a dated addendum in the append-only convention this ledger already uses, and it discharges the two MUST-FIX
items that the independent review of the round-200-C updater-race work recorded against that work's **record**
rather than against its code. The record is `R200-C.md` — an out-of-repo artefact written by the implementer
and held append-only at `r200-exec-20261203/r200-c/R200-C.md` under the evidence root `RetouchStudio-221-evidence`,
deliberately outside this reviewer's seal: the `SEAL.txt` beside it (same directory) states that the seal covers
`R200-C-REVIEW.md` plus `reviewer-exhibits/` in that directory only, and that
`R200-C.md` and its `logs/` are "NOT covered … they remain append-only under their own author's custody". A
pull request therefore cannot cross out its wrong sentences, and this reviewer will not edit another author's
ledger. What is tracked, and what this commit changes, is the two source sites the first claim mis-described
(comments only) and this entry.

### A. Correction 1 — the complete-download witnesses are check conditions, not detail strings

`R200-C.md:113-117`, quoted word-for-word. Only the record's own hard line wrapping is reflowed here, and the
ellipsis inside `` (`validated …`, `` is the record's character, not an elision introduced in this copy.

> Non-racy sites analysed and deliberately left unchanged: the complete-download witnesses (`validated …`,
> ~:2945/:2980 after the insertions) and the stop-vs-cap checks (~:3545-3590) — there
> `writtenBytes`/`sawAbort` appear only in detail strings, and the unthrottled single-syscall `writeAll`
> publishes the note before the client finishes.

Measured at `f538fc09`, `Tests/UpdateNetworkTests.swift` blob `bbd99a06c119f2a8d56c5872c5d5846798521e12`
(`git cat-file -t` = `blob`) in a 4414-line file. That same path on the round-200-C head
`e442e9c3b86671025cf86ea3f258b05574e7f6e0` — published as `refs/heads/r200/c-updater-race` — resolves to the
identical blob, and `git diff --numstat` between the two blob arguments is empty. So **no insertion moved
these addresses**: they are the addresses the record had in front of it.

| site the record scoped | line at `f538fc09` | role as measured | effect on the sentence |
| --- | --- | --- | --- |
| `validated` download witness | `:2943` `check(server.bytesWritten(to: fixture.route) == smallZip.count,` | **check condition** | "only in detail strings" is FALSE |
| same statement | `:2945` the detail argument `"\(server.bytesWritten(to: fixture.route)) of \(smallZip.count) bytes"` | detail string | the cited line is a detail, but of a witness that is also a condition two lines earlier |
| `midunpack` download witness | `:2972` `check(server.bytesWritten(to: fixture.route) == bigZip.count,` | **check condition** | FALSE |
| same statement | `:2974` is the detail of the `:2972` condition; the record's second citation `:2980` is the `String(format: "%.2f s …", elapsed)` detail of the separate `check(elapsed < 1.4,` at `:2978` | `:2980` holds **no server witness at all** | FALSE as an address |
| stop-vs-cap checks `~:3545-3590` | `:3555`, `:3578` | detail strings | TRUE as written |

Two families the sentence did not scope are conditions by design, each behind its own wait: `bytesWritten`
is the wait predicate at `:2919` and a local read at `:2922` that the `:2923` condition then consumes, and
`sawAbort` is a condition at `:2920` and at `:3666` behind
`awaitServerNote { server.sawAbort(abortedRoute) }` at `:3664`.

The *decision* survives; the *reason as written* does not describe the sites it named. Leaving `:2943` and
`:2972` without a wait is correct because both fixtures are unthrottled — `makeInstallFixture` defaults
`throttled: Bool = false` at `:2718` and `serveData` is called with `delayMicroseconds: throttled ? 100 : 0`
at `:2725` — so the handler writes the body once and records the note in that same statement pair at
`:531-532`, while the stop is answered at a later stage (`.unpack` poll 1, `.unpack` poll ≥ 8) that the
client can only reach after the whole body arrived. The throttled case is `:2910`, and that is where the
wait belongs. One more clause of the record's remedy note needs correcting: `checkStoppedCleanly` (defined
at `:2769`, called at `:2942` and `:2968`) performs no synchronisation at all — it only runs `check` calls —
so the return boundary it credited is not what makes these sites safe; the unthrottled single-`writeAll`
path is.

Runner-side corroboration, not local only: the macOS Integration leg of run `47228992927` (PR #150 head
`ea84fdc0`, whose `Tests/` tree id `6ca1e29632de03bf3525f314d0fb64f4cc1cf109` equals `f538fc09`'s) shows
both conditions passing on a hosted runner — `✓ cancel after validation: the whole artifact was transferred
first — 1158 of 1158 bytes` at `:5766` and `✓ cancel during extraction: the download had already completed, so this is
the unpack case — 703336 of 703336 bytes` at `:5774`, in the ANSI-stripped 5989-line capture whose sha256 is
`d8534fda3c787e6edbde7e0e5c4fdd99f1e508af470190280a0e7530ace7654f` — named 2026-12-05 (TASK R200-E) as `r200-exec-20261203/r200-c-close/logs/run-47228992927-macos-integration-clean.log` under the evidence root, re-verified on disk at that relative path: 5989 lines, identical digest, and the three cited witness lines re-read at `:5758`/`:5766`/`:5774`. The same leg's mid-transfer witness reads
`✓ cancel mid-transfer: bytes were flowing and stopped before the end — sent 3 of 3251` at `:5758`, so the
fixed wait passes on the runner as well as at `:343` of the local log quoted in §B.

Tree change: one trailing comment at `:2943` and one at `:2972`, naming the invariant and the hazard —
setting `throttled: true` on either fixture without adding `awaitServerNote` lets the `-1` sentinel at
`:448` fail a correct check, which is exactly the shape run `47051177546` produced for the mid-transfer
case. `git diff --numstat` for the file is `2 2`: two comment tails replaced, so no statement boundary, no
line count (still 4414) and no `check(` site moved, and `let checksBeforeInvariant = 435` at `:208` still
describes the tier.

### B. Correction 2 — the pin block was local reproduction, and the runner log it cites measures a different tier

`R200-C.md:103-104` and `:135-138`, quoted word-for-word with the record's line wrapping reflowed. The first
line is genuinely elided here: `…` replaces that sentence's own continuation ("the client publishes its
cancellation verdict before the server handler records it"), which this addendum does not dispute.

> Diagnosis (from sealed R18-T4 evidence, run 47051177546, plus handler-code re-read at this head) …
> Pins: `UpdateNetworkTests.swift:208` `let checksBeforeInvariant = 435` and the printed
> `PASS (436 checks)` are untouched BY CONSTRUCTION (zero check() sites added/removed; verified by the diff
> being +43/−0 with `git diff --numstat`). `ci.yml:294` = 436 stays valid. No anchor member touched.

The attribution mixes two classes of evidence. The diagnosis is runner evidence; the pins were reproduced
locally, and the log that heading calls "sealed" reports a different tier. Each file below is identified by
the 64-character digest `shasum -a 256` re-produces on this host today, and every quoted line number was
re-read from that file for this addendum. Three of the runner-log rows (`:5667`, `:5794`, `:5797`) are
additionally transcribed into `r200-exec-20261203/r200-c/reviewer-exhibits/CI-LOG-DIGESTS.txt` (sha256 `1ba73ecaab7bc5d70e244101a0d4c9d34657da3eea8bf10892e616031058096d`),
one of the twenty entries the round-200-C review seal covers; the other two runner rows and the entire
local-log column sit outside that manifest and rest on the digests above.

| witness | R18-T4 runner log `r18-exec-20261201/phase-i-fix2/logs/macosint-144063200102.log` under the evidence root (run `47051177546`, PR #145 head `6a8c6406`, 5862 lines, sha256 `281ab05d71a08dfc0e3d3dfb762d32ef8b14d686c7412533a66aae5628cc180e`) | round-200-C local run `r200-exec-20261203/r200-c/logs/finaltree-run-1.log` (487 lines, sha256 `8a6d8909de298563d8244e9b372fd012b25f041e1e67bfec0065917e8e8c40f2`) | why they differ |
| --- | --- | --- | --- |
| F-C skip-site | `:5794` `seen 421, expected 421` | `:484` `seen 435, expected 435` | `6a8c6406` predates the fourteen round-18-F check sites; `Tools/release-contract.tsv:46` records the sixth re-pin (`:294` went `422 -> 436`, the mirror `421 -> 435`) and *prose-asserts* that the merged tier prints `seen 435, expected 435` and `PASS (436 checks)` — a contract note in a sealed row, not a runner log |
| mid-transfer byte witness | `:5667` `✗ cancel mid-transfer: bytes were flowing and stopped before the end — sent -1 of 3251` — the race, unfixed | `:343` `✓ cancel mid-transfer: bytes were flowing and stopped before the end — sent 3 of 5089` | different heads **and** different hosts: the `-1` is the sentinel at `:448` read before the handler noted anything, and `5089`/`3251` are host-dependent `ditto` archive sizes |
| `validated` / `midunpack` sizes | `:5675` `1158 of 1158`, `:5683` `703336 of 703336` | `:351` `2996 of 2996`, `:359` `1671670 of 1671670` | `zipBundle` (`:2605`) shells out to `/usr/bin/ditto -c -k` (`:2609-2610`), whose archive size is OS/host-dependent |
| tier verdict | `:5797` `UPDATE NETWORK TESTS: FAIL (2)` | `:487` `UPDATE NETWORK TESTS: PASS (436 checks)` | the runner log is the pre-fix red leg this work was written against |

So `ci.yml:294` = `436` must be read as **two source literals that agree**, not as a runner result quoted
from run `47051177546`: `.github/workflows/ci.yml:294` and `Tests/UpdateNetworkTests.swift:208` were both
re-read at `f538fc09` and this commit touches neither file. Where executed-chain evidence is wanted for the
same claim, the artefact that carries it is run `47228992927`: its macOS Integration leg prints
`seen 435, expected 435` (`:5899`) and `UPDATE NETWORK TESTS: PASS (436 checks)` (`:5902`), its assert step
reports `found: UPDATE NETWORK TESTS: PASS \(436 checks\)` (`:5954`), and its `Tests/` tree is byte-identical
to `develop` at `f538fc09`. Independently of both runs, the same tier was re-executed on this task's own
checkout of `f538fc09` before and after the comment edit, with the StudioCore module rebuilt from this
head's sources (reviewer captures
`r200-exec-20261203/r200-c-close/logs/baseline-run.log` and `r200-exec-20261203/r200-c-close/logs/postedit-run.log`,
487 lines each, sha256 `1b61f5ee2d8d233dd2668f32e7ff0e04c00fc560febe70ce00fe0ec3713044cf`
and `59c21261b2399a34b93e7531105df31c1d4d5a55bd545a7a2ad29f003f4ec9b3`):
baseline `PASS (436 checks)` / `seen 435, expected 435` / 0 `✗`, and post-edit the same
verdict, the same skip-site count, 0 `✗` and the same byte witnesses (`sent 3 of 5089`, `2996 of 2996`,
`1671670 of 1671670`). With scratch paths normalised the two logs differ on exactly five witness lines, all
of them timing or random-identifier artifacts: the download-poll count `4 -> 3` (`:344`), two elapsed times
`0.24 s -> 0.21 s` (`:360`, `:361`), the backup-bundle UUID in the swap-site-3 detail (`:426`) and the total
bytes written `4100 -> 4103` in the restartability detail (`:437`); no `✓`/`✗` state moved. That is local
macOS evidence on the Command Line Tools SDK `MacOSX26.5.sdk`; it is not runner evidence.

### C. Scope, gate surface, and what stays unverified

* Branch `r200/c-close-record`, base `develop` = `f538fc092aafc5e1b77b9d2f6fbf15d93e29fa15`, two paths:
  `Tests/UpdateNetworkTests.swift` and this file. No `Tools/`, `Windows/`, `Sources/` or `.github/` path is
  touched, which keeps this clear of the round-200-L1 payload slice owned by the engineer.
* Neither path is a `GATE_SURFACE` member (`Tools/verify-gate.py:106` — `SELF`, `PROBES`, `CIYML`, `RELYML`,
  the five witness sidecars, the conformance pair), and neither is the target of a witness sidecar: the
  sidecars seal `Tools/test-release-gate.sh`, `Tools/ci-contract.py`, `Tools/release-contract.tsv`,
  `ci.yml` and `release.yml`. `Docs/**` has never been an anchor member, so this ledger entry is
  gate-neutral by construction, and the anchor still computes to
  `a0e32b7f088c2cc31d255ef2f392ea75024572f73acc5b58e8e2e69673347cfc` on this head — executed, not asserted,
  through `Tools/verify-gate.py --expect-integrity` with the digest as an argument.
* Evidence-provenance caveat about §B's two local captures: the driver that produced them echoes
  `-- suite blob: bbd99a06…` in both runs because it prints `git rev-parse HEAD:` rather than hashing the file
  it copies into the build. That line is therefore not post-edit identity evidence. The compiled file is the
  working copy, whose sha256 at the moment this entry was written is `8e00dca601ca9b3a4cdeb28daf35cc8c93de59ef80b4839b32126d07bfe83ab6`
  with `git diff --numstat` = `2 2` against `f538fc09`; the pre-edit capture's identity is the same file with
  those two comment tails absent, blob `bbd99a06…`.
* Pre-existing citation drift, measured here and deliberately not rewritten. This file pins four single-line
  addresses in `Tests/UpdateNetworkTests.swift` *(2026-12-05 R200-E: this count UNDERCOUNTED — §D registers the complete per-address table; the stale single-line set at this head is eight addresses (`:128`, `:3707`, `:3717`, `:3745`, `:3813`, `:3829`, `:3848`, `:3892`) across seven citing lines, plus this same `:4548` range/count claim; `:3717`, `:3813`, `:3829` were unregistered here, and `:4668`'s "now `:143`" is historical phrasing)*, plus one range/count claim on the same `:4548` line — registered
  below as a fifth stale claim. The single-line pins: `:3707` (the update-tier section at `:4548`, and again in the §F correction
  table at `:5326`), `:3892` (the same §F row's "consolidated head" column, `:5326`), `:3745` (`:4530`) and
  `:3848` (`:4578`, re-cited at `:4830` and `:4902`). At `f538fc09` none of the four holds the cited content:
  `:3707` is a closing brace, and `:3745`, `:3848`, `:3892` are comment lines. Measured addresses for the same
  objects in the suite blob `bbd99a06c119f2a8d56c5872c5d5846798521e12` = `Tests/UpdateNetworkTests.swift` at `f538fc09` — the same path at `34f97f7b`, at `5d1f8030`, at `ccead9b4` and at `32b44445` is blob `e22987bcab24eb0fadd103363ac935cd7d284834` *(2026-12-05 R201 ref fix, re-tagged 2026-12-06 R202-P1: this clause said "head `5d1f8030` and parent `34f97f7b`", which was true only while `5d1f8030` was the tip; the branch has advanced past `32b44445` as well, and `34f97f7b` — not this document — is the only commit of `r200/c-close-record` that touches the suite path, so the blob is unchanged at every later commit and the addresses still hold)*; both blobs are 4414 lines and differ only by the two line-neutral comment tails at `:2943`/`:2972`, so every address below holds in either (ref-tagging registered 2026-12-05, TASK R200-E; §C): the `waits == 1 && reapCalls == 2 && polls == 1` check at `:3935`,
  `final class SignedURLRenameManager` at `:4008`, the ten `reap gate` checks from `:3764` to `:3980`, and the
  recorded-boundary `check(blind.contains("BLINDSECRET")` at `:4111`. The merges that landed after those
  sections were written caused this, not the present commit, and §F's own "consolidated head" column is the
  proof that any pin in this file moves with each merge. §F's table is left verbatim as superseded; re-pinning
  the whole set is a separate measurement pass.
* Fifth stale claim, registered 2026-12-05 (round-200-T1 repair of this addendum). The `:4548` sentence does not
  only pin `:3707`: the same line asserts "Eight `reap gate` checks (`:3561`-`:3670`) witness it", and both the
  count and the range are false at the head carrying this file. Measured at head
  `34f97f7b001795be7fd9c2523a02b4aaf7e1b9bb`: `Tests/UpdateNetworkTests.swift` carries TEN `reap gate` labels —
  gates 1-10 — from `:3764` to `:3980`, and the cited range `:3561`-`:3670` contains NO `reap gate` line at all
  (measured zero). Gates 9 and 10 landed after the sentence was first written; the `:3855` comment records that
  H7 growth, which is why the sentence's enumeration stops at 8. `:4548` is left verbatim and superseded, in
  §F's style. The `:4433` table row's "eight reap gates" describes the historical `0855650e55a5` -> `fb3ef7c25227`
  change window, not a present-state claim, and stays exactly as written.
* Self-referential comment pins, registered rather than rewritten (2026-12-05). §A's table pins the two download
  witnesses at `Tests/UpdateNetworkTests.swift:2943` and `:2972`, and the comment tails at those lines cite
  `:2725` and `:531-532`. Every one of those addresses holds at this head (measured before this commit), but they
  are line-number pins inside comments in the very file they point at: any future net insertion above `:2943`
  moves the pin while the comment text keeps stating a stale address quietly. Converting them to symbol form was
  considered and deliberately declined here — this repair stays off the pin-bearing test source, whose `:208`
  value `435` and whose pairing with `ci.yml:294`'s `436` are byte-locked. Anyone inserting lines into that file
  must re-derive `:2943`, `:2972` and their inner cites.
* Dated 2026-12-05 (this commit), under the written repair authorization for exactly these lines: in-place path
  corrections were applied inside this addendum. §B's witness row now names
  `r18-exec-20261201/phase-i-fix2/logs/macosint-144063200102.log` where it printed the alias `r18t4-clean.log`
  (5862 lines, sha256 `281ab05d71a08dfc0e3d3dfb762d32ef8b14d686c7412533a66aae5628cc180e`, re-verified on disk
  before citing) and `r200-exec-20261203/r200-c/logs/finaltree-run-1.log` for the local column; the exhibit
  reference now reads `r200-exec-20261203/r200-c/reviewer-exhibits/CI-LOG-DIGESTS.txt`; "held append-only under
  that author's custody" now resolves to `r200-exec-20261203/r200-c/R200-C.md` beside its `SEAL.txt` in the same
  directory; the reviewer captures are named at `r200-exec-20261203/r200-c-close/logs/baseline-run.log` and
  `r200-exec-20261203/r200-c-close/logs/postedit-run.log`; and the drift bullet's first sentence now says "four
  single-line addresses … plus one range/count claim" because the bare "four addresses" understated what `:4548`
  pins. All witness paths added from `34f97f7b` onward are relative to the evidence root `RetouchStudio-221-evidence`;
  the file-wide claim this line previously made — "no home directory appears in this file" — was an OVER-CLAIM and is corrected in place 2026-12-05 (TASK R200-E): `grep -n '/[U]sers/' Docs/CI_GATES.md` measures four PRE-EXISTING sites at `:2787`, `:3305`, `:4119`, `:4491`, all of them pre-existing dated records and none added by this PR (`git diff f538fc09 5d1f8030 -- Docs/CI_GATES.md | grep '^+' | grep -c '/[U]sers/'` -> `0`, rc=1); the four lines stay verbatim and are carried as a separate redaction ticket. The scoped truth is what the first clause now states, because the root's absolute location is owner-machine state, not repo content. No line
  of any earlier dated entry outside this addendum was rewritten or deleted.
* Not verified here: whether the *other* line citations in this file — for `ci.yml`, `release.yml`, the
  `Tools/` witnesses, or `Docs/UPDATE_SYSTEM.md` — are exact at `f538fc09`. The four-address probe scope UNDERCOUNTED
  (2026-12-05 R200-E: §D probes every `UpdateNetworkTests.swift` address cited in this file, prefixed and bare alike); those four were listed because they name the test file this commit touches.
* Not verified here, because this commit changes no shipped source: installer content, signing,
  notarisation, Windows tiers, GUI behaviour, runtime inference, and whether run `47228992927` is the only
  runner-side proof of the `436` literal — no wider search of closed runs was made.

### D. R200-E repair pass (2026-12-05): the complete per-address staleness table and the MUST-FIX/LOW closures

Third commit on `r200/c-close-record` (`34f97f7b` -> `5d1f8030` -> this). The independent review of `5d1f8030`
recorded two MUST-FIX and three LOW defects inside the 2026-12-04 repair text itself; each is closed below or
in place above, from measurements taken on a fresh clone of the published branch. All the review's own numbers
were re-measured first, and two of them moved — recorded where they sit in the table.

* **Why no existing address moved.** Every repair outside this section is a substring replacement inside
  existing physical lines (line-neutral), and this section is appended at end of file. So every pre-existing
  line address in this file reads identically after this commit: the four home-prefix sites are still
  `:2787`, `:3305`, `:4119`, `:4491`; the citing lines below are still `:4302`, `:4530`, `:4533`, `:4548`,
  `:4565`, `:4578`, `:5326`; and the five repaired sentences are still at `:5365`, `:5422-5423`, `:5498-5509`,
  `:5537-5538`, `:5540-5542`. Re-grep proof of exactly that is in the PR report, and this section's own
  addresses (`:5547` onward) are the only ones that exist solely post-edit.

* **MUST-FIX B closure — per-address table.** Rows are one claimed address each; no prose total replaces the
  old framing, because the inventory commands under the table re-derive the set. Suite blob at this head is
  `e22987bcab24eb0fadd103363ac935cd7d284834`, line-for-line the same height as `f538fc09`'s `bbd99a06…`
  (both 4414), so addresses hold in either; `cited at` values are lines of this file at `5d1f8030`.

| cited address | cited at | content claimed there | content measured at the address | verdict | measured truth | command |
| --- | --- | --- | --- | --- | --- | --- |
| `UpdateNetworkTests.swift:128` | `:4302` | `checksBeforeInvariant = 391` | comment (`// funnel-routed constructors…`) | STALE (sixth) | `let checksBeforeInvariant = 435` at `:208` | `sed -n '128p;208p' Tests/UpdateNetworkTests.swift` |
| `:143` | `:4668` (re-pin record) | `412` at that address | blank comment `//` | HISTORICAL — exact at `addba1f2`/`3c55aa2` (suite blob `fb3ef7c2…`, where `:143` is `let checksBeforeInvariant = 412`), NOT at `6607c1db` *(2026-12-05 R201 fix: this row named `6607c1db`, whose suite blob `0855650e…` holds prose comment at `:143` and the constant `= 391` at `:128`)*; a change-window statement, not present state; left verbatim | present state is `:208` = `435` | `sed -n '143p;208p' Tests/UpdateNetworkTests.swift` |
| `:3707` | `:4548`, `:5326` | `waits == 1 && reapCalls == 2 && polls == 1` | `}` closing brace | STALE (registered §C) | that check at `:3935` | `sed -n '3707p;3935p' Tests/UpdateNetworkTests.swift` |
| `:3717` | `:4565` | `raw == 0 && routed == 3` | comment | STALE (seventh — NEW here) | `check(raw == 0 && routed == 3,` at `:3945` | `sed -n '3717p;3945p' Tests/UpdateNetworkTests.swift` |
| `:3745` | `:4530` | `SignedURLRenameManager` | `///` doc comment | STALE (registered §C) | `final class SignedURLRenameManager: FileManager {` at `:4008` | `sed -n '3745p;4008p' Tests/UpdateNetworkTests.swift` |
| `:3813` | `:4533` (bare) | first half of "four checks per site, eight in total" | `var realOutcome = "could not launch"` | STALE (eighth — NEW here; no check at the address) | site block `:4076`-`:4095`: `checkRedaction("swap site 1…` `:4076`, state `check(` `:4080`, `checkRedaction("swap site 2…` `:4086`, state `check(` `:4090` *(2026-12-05 R201 fix: this row first printed `:4081`/`:4087`/`:4091`, which are the wrapped continuation lines of those same four calls — `:4081`/`:4091` are `&& bundleFingerprint(installed) == oldFingerprint,` and `:4087` is the `reached:` argument; the call openers are `:4076`/`:4080`/`:4086`/`:4090`)*; `func checkRedaction` at `:2169` runs three checks, so three-plus-one per site gives the claimed four and eight — the claim's COUNT holds, its ADDRESSES do not | `sed -n '2169,2176p;3813p;4076,4095p' Tests/UpdateNetworkTests.swift` |
| `:3829` | `:4533` (bare) | second half of the same pair | comment | STALE (ninth — NEW here) | same site block as `:3813` | `sed -n '3829p' Tests/UpdateNetworkTests.swift` |
| `:3848` | `:4578` (re-cited `:4830`, `:4902` per `grep -n ':3848'`) | recorded-boundary assertion | comment | STALE (registered §C) | `check(blind.contains("BLINDSECRET"),` at `:4111` | `sed -n '3848p;4111p' Tests/UpdateNetworkTests.swift` |
| `:3892` | `:5326` ("consolidated head" column) | the same `waits/reapCalls/polls` check | comment | STALE (registered §C) | that check at `:3935` | `sed -n '3892p;3935p' Tests/UpdateNetworkTests.swift` |

Correct pins, verified at this head and deliberately untouched: `:208` (= `435`, paired with `ci.yml:294` =
`436` — out of scope per the repair authorization), `:2943`/`:2972` (the two download-witness
`check(server.bytesWritten…` conditions with their 2026-12-04 comment tails), the measured-truth set
`:3935`/`:3945`/`:4008`/`:4111`, the ten reap gates `:3764`-`:3980`, and §A's re-read family (`:448`, `:2718`,
`:2725`, `:2769`).

* **Inventory commands.** `grep -o 'UpdateNetworkTests\.swift:[0-9]\+' Docs/CI_GATES.md | sort -u` -> the
  eight prefixed addresses `:128 :208 :2943 :3707 :3717 :3745 :3848 :3892`; `:3813` and `:3829` are cited
  WITHOUT the filename prefix at `:4533`, which is why the review's own nine-address list (it counted the bare
  `:2972` from `:5520` and missed `:3813`/`:3829`) is not reproducible from that single command — the table
  above, not a new total, is the registered form. The suite delta of this PR: `git diff -U0 f538fc09 34f97f7b
  -- Tests/UpdateNetworkTests.swift` -> hunks `@@ -2943 +2943 @@` and `@@ -2972 +2972 @@`; *(2026-12-05: the
  repair brief stated those tails as `:2940`/`:2969` — the measured hunk heads are `:2943`/`:2972` and §A
  agrees; the brief's numbers are registered as a review-side slip, not a fact of this repo)*.

* **MUST-FIX A closure.** §C bullet 10 (`:5537-5538`) now carries the scoped, checkable claim in place: the
  witness paths ADDED from `34f97f7b` onward are evidence-root-relative and contain no home directory —
  measured `git diff f538fc09 5d1f8030 -- Docs/CI_GATES.md | grep '^+' | grep -c '/[U]sers/'` -> `0` (rc=1) —
  while four pre-existing home-prefix sites remain at `:2787`, `:3305`, `:4119`, `:4491` as dated records,
  carried as a separate redaction ticket and deleted by nothing in this commit. No home path is reproduced in
  this section; the pattern above is bracketed so it neither forms one nor stops matching the four lines.

* **LOW-1/2/3 closures.** LOW-1: dated supersession inside the `:5365` sentence, which was true of `34f97f7b`
  and is contradicted at PR level by `5d1f8030`'s own `41 7`. LOW-2: `:5503-5504` now names each suite blob
  with its ref (`bbd99a06…` = `f538fc09`; `e22987bc…` = `34f97f7b`/`5d1f8030`/`ccead9b4`), and this row records that the
  review swapped subjects — `e22987bc…` is the TEST-SUITE blob at head, whereas this file's own blob at head is
  `b7e2d9b441bacfa1272974a455ec2b2dbeaba58f` at `ccead9b4` (`git rev-parse HEAD:Docs/CI_GATES.md`); the `d89ad649b8844d035253caea5d828f55e55c8caa` first printed here was "at head" only from `5d1f8030`'s own vantage and is that parent's blob *(2026-12-05 R201 ref fix)*. LOW-3: the
  5,989-line ANSI-stripped capture is named by evidence-relative path in §A (`:5422-5423`), digest re-produced
  on disk first: `wc -l` = `5989`, `shasum -a 256` = `d8534fda3c787e6edbde7e0e5c4fdd99f1e508af470190280a0e7530ace7654f`,
  identical to the digest cited before this commit, and its witness lines re-read at `:5758`/`:5766`/`:5774`.

* **Gate surface.** This commit changes only `Docs/CI_GATES.md`, which is not a `GATE_SURFACE` member and not
  the target of any witness sidecar. The eleven members (`Tools/verify-gate.py:106`) are blob-identical between
  `5d1f8030` and this head, and the manifest-file digest reproduces
  `a0e32b7f088c2cc31d255ef2f392ea75024572f73acc5b58e8e2e69673347cfc` unchanged — the §C bullet 2 statement of
  the anchor therefore still holds at this head.

* **Not verified here:** exactness of the `ci.yml`, `release.yml`, `Tools/` and `Docs/UPDATE_SYSTEM.md`
  citations elsewhere in this file (the bullet-11 reservation above stands for those families); every
  runtime, installer, signing and GUI claim inherited unchanged from §A/§B; and whether other files in `Docs/`
  carry stale `UpdateNetworkTests.swift` pins — this pass was scoped to this file, as authorized.


* **2026-12-05 R201 citation repair (TASK R201-PHASE-3, under the written repair authorization for this branch).**
  Four claims in the §C section headed at `:5480` and the §D section headed at `:5547` (this file carries five `### C.` and five `### D.` headers, so those two addresses fix the referents) were re-measured at the exact refs and corrected in place in `32b44445`; later commits of this branch edit further lines in the same two sections, recorded by the R202 addendum at the foot of this file. Nothing else in this file
  changed, no earlier evidence was deleted or reworded, and every correction is **line-neutral**: this bullet is
  APPENDED below the previous last content line (`:5619`) precisely so that no `path:line` address in this file
  moves. `wc -l` is 5621 before this commit and 5674 after it; four passages were edited (`:5504`, `:5570`, `:5574`,
  `:5603-5605` — six lines, each replaced line-for-line), so `git diff --numstat` = `59 6`: six in-place
  replacements plus 53 appended lines, with every pre-existing line of this file kept at its own number.
  - **Correction 1 (was `:5570`) — wrong commit named for the (`:143`, `412`) pair.** The row asserted it was
    "exact at `6607c1db`". Measured: `6607c1db9b242c60a46a955cb4348ba004e12ac9` carries suite blob
    `0855650e55a5344a28420a484b420c443e59d9b4`, where `:143` is prose (`// instant, and this file did not decide
    which bound won. A request the session`) and `let checksBeforeInvariant = 391` is at `:128`. The pair is exact
    at `addba1f26adb5035c82841015ada64aa4c77892a` (blob `fb3ef7c25227c548c93c9e05958fd881103fd571`, `:143` =
    `let checksBeforeInvariant = 412`); `3c55aa2c5cf48308be44a198ea785dd2f058e625` carries that identical blob. The
    row now names those refs, which is also what the re-pin record at `:4668` ("now `:143` and now `412`") needs.
  - **Correction 2 (was `:5574`) — three of four swap-site addresses were wrapped continuation lines.** Measured in
    the head suite blob `e22987bcab24eb0fadd103363ac935cd7d284834` (4414 lines): the call openers are `:4076`
    `checkRedaction("swap site 1…`, `:4080` `check(first.payload == bounded…`, `:4086` `checkRedaction("swap site
    2…`, `:4090` `check(second.payload == bounded…`. The previously printed `:4081` and `:4091` are both
    `&& bundleFingerprint(installed) == oldFingerprint,` and `:4087` is the `reached:` argument — continuations of
    those same calls, not call sites. `:4076` was already correct. The row's COUNT claim holds and is re-proved:
    `func checkRedaction` spans `:2169`-`:2176` and opens checks at `:2171`, `:2172`, `:2174` (three), so
    three-plus-one per site gives the claimed four per site and eight over the two sites in `:4076`-`:4095`.
  - **Correction 3 (was `:5604-5605`, and the same relativity at `:5504`) — "head" was commit-relative.**
    `git rev-parse ccead9b4:Docs/CI_GATES.md` = `b7e2d9b441bacfa1272974a455ec2b2dbeaba58f` (5621 lines), while
    `d89ad649b8844d035253caea5d828f55e55c8caa` is the blob of the PARENT `5d1f8030` (5547 lines); base `f538fc09`
    = `b121fea277371e3d563c533952d2255d333c2078` (5356 lines). Both clauses now name refs absolutely, and `:5603`
    lists the suite blob `e22987bc…` against the refs `34f97f7b`, `5d1f8030`, `ccead9b4`, `32b44445` — the set known when
    that line was written, since every later commit of the branch carries the same blob — instead of "head"/"parent". No SHA was removed: the superseded `d89ad649…` is still printed, now labelled.
  - **Correction 4 — the PR description** stated head `34f97f7b`, "one commit", `157 0 Docs/CI_GATES.md`. The true
    lineage above merge-base `f538fc09` was three commits at `ccead9b4` — `34f97f7b` (`157 0`), `5d1f8030`
    (`41 7`), `ccead9b4` (`82 8`) netting `265 0` + `2 2` — and `32b44445` (`59 6`) made it four commits / `318 0` **as at that commit** (2026-12-06 R202-P1: legs and totals grow with every append, so re-read them with `git rev-list --count f538fc09..HEAD` and `git diff --numstat f538fc09 HEAD` rather than restating). The
    description body was edited in place; no comment was posted for it and it creates no commit.
  - **Re-validated, not changed.** `Tests/UpdateNetworkTests.swift:208` = `let checksBeforeInvariant = 435` in BOTH
    the base blob `bbd99a06…` and the head blob `e22987bc…`; `:128` is the `// funnel-routed constructors…`
    comment and `:143` is the blank comment `//` in both, as the table states. `.github/workflows/ci.yml` is
    unchanged at 679 lines, blob `d55c93434a96e5427bd92da0cb51112eed15eb80`, with `:294` =
    `'UPDATE NETWORK TESTS: PASS \(436 checks\)'; do` and the Windows verdict needles at `:652-657` intact; the
    suite's `check(` count is 361 in both suite blobs — `bbd99a06…` at `f538fc09` and `e22987bc…` on this branch (re-measured 2026-12-06; a comment tail cannot move it). Every `cited at` target used by the table above
    (`:4302`, `:4530`, `:4533`, `:4548`, `:4578`, `:4668`, `:4830`, `:4902`, `:5326`) is byte-identical between
    `5d1f8030` and this head, so the column's promise still holds; only `:5365` was rewritten, by the previous
    commit and with its own dated supersession parenthetical.
  - **Gate neutrality re-proved.** `Docs/CI_GATES.md` is NOT a `GATE_SURFACE` member: `Tools/verify-gate.py:106`
    defines the eleven as `SELF, PROBES, CIYML, RELYML` + five witness sidecars + `CONFORMANCE_PAIR`, and the
    program never names `Docs/CI_GATES.md`. The composite digest, assembled in a FILE and hashed once (not by
    per-line command substitution), is `a0e32b7f088c2cc31d255ef2f392ea75024572f73acc5b58e8e2e69673347cfc` at base
    `f538fc09`, at the pre-repair head `ccead9b4` and at this repaired head — leading 8 `a0e32b7f`, equal to the
    live repository Variable, which was read only and never written.
  - **Left open deliberately, not silently.** The R200-C review's §7 SF-2 and SF-5 remain unaddressed by this PR; §D's assertion that
    a review of `5d1f8030` yielded "2 MUST-FIX + 3 LOW" still has NO artifact in the evidence root or on GitHub and
    so stays self-reported; the four pre-existing home-prefix sites (`:2787`, `:3305`, `:4119`, `:4491`) remain a
    separate redaction ticket; the out-of-repo ledgers behind R3 SF-4 cannot be verified from this tree; and
    Windows-host behaviour, MSI table content, packaged inference, GUI acceptance, signing and notarisation are NOT
    VERIFIED here, as every section above already states.

## CI test-reliability register — dated addendum, 2026-12-05 (TASK R201-P7a)

Before this block the file had no flake register. Its only earlier statement
about runner timing is a promotion criterion inside the worker-payload addendum
at `:826` ("a green streak on `main` long enough to show the jobs are not flaky
on the hosted runners"), and `## CI follow-ups registered 2026-11-26` at `:831`
covers log archival and verdict literals, not timing. Entries here are
**test-reliability** records: a check whose expected value is produced by host
speed rather than by observed behaviour. None is an application defect, and an
entry is not a verdict on the code it cites. This block is appended below the
previous last content line (`:5674`) so every `:NNNN` self-reference above keeps
resolving; future entries append below this one rather than being inserted
mid-file.

**R201-CI-1 — the `cancel during extraction` case asserts an unpack *poll count*,
so the required `macOS Integration` context can redden on byte-identical
source.** Tracked as GitHub issue **#159** (open, created 2026-12-05T03:55:34Z;
its title is prefixed `R201-CI-1` and this entry reuses that prefix as the
file-local id). That number is a GitHub issue number, not one of the internal
item ids (`SF-n`, `A4`, `F-C`, `G-WIN-2`) used elsewhere in this file.
**Unfixed here**: this branch edits `Tests/UpdateNetworkTests.swift` (`bbd99a06…` →
`e22987bc…`) only in two download-witness comment tails; the poll premise above is untouched.

Observed on run `47467543455` (`event=pull_request`), whose two attempts built
the same `head_sha=32b44445` and therefore the same suite blob `e22987bc…` and
the same workflow blob `d55c9343…`:

- attempt 1, job `145507976553` — three failed checks from one case: log `5767`
  `… ends as a cancellation, not an install — readyToRelaunch(9.9.9)`, `5768`
  `… installed version and bytes are exactly what they were before —
  1.0.0|78eb00b127d9966f -> 9.9.9|184fc6986a26b18d`, and `5772`
  `… unpack was polled while the child ran, not only at its gate — 7 unpack
  polls`. The summary `UPDATE NETWORK TESTS: FAIL (3)` is at `5901`, the three
  names are listed at `5902`-`5904`, and `5905` is the only `##[error]` in the
  job (`Process completed with exit code 1.`), so the chain aborted before the
  `ci.yml:294` assert loop could run.
- attempt 2, job `145519200434` — `UPDATE NETWORK TESTS: PASS (436 checks)` at
  `5901` and `8 unpack polls` at the same position `5772`; `##[error]` count 0.
- Non-cancellation witnesses are identical across attempts: `703336 of 703336
  bytes` at `5773`, `0.83 s` at `5774`/`5775`, and the invariant
  `no check site was silently skipped (F-C) — seen 435, expected 435` at `5898`.

Mechanism. Line numbers are pinned to `Tests/UpdateNetworkTests.swift` blob
`e22987bcab24eb0fadd103363ac935cd7d284834` (4414 lines); re-grep before quoting
elsewhere, because any insertion above a site moves it. The schedule at `:2965`
is `StageProbe { stage, n in stage == .unpack && n >= 8 }` and the witness at
`:2969`/`:2971` prints `probe.calls(for: .unpack)`, which `:2541-2548` increments
once per ask and `:2550-2553` reads back. `:2758` wires that counter into the
shipped loop at `Sources/RetouchStudio/Core/UpdateVerification.swift:283-297`,
whose only pacing is `Thread.sleep(forTimeInterval: 0.02)` at `:296`, so ask #8
exists only while `/usr/bin/ditto` (`:252`, launched at `:261`) is still running
about six sleeps after spawn. Seven asks means the child finished first:
`UpdateVerification.swift:285` was never true and its `:294` throw never ran, so
the install legitimately completed to `readyToRelaunch("9.9.9")`. That makes
`5767`/`5768` **derived** failures from `checkStoppedCleanly` (`:2769-2783`, sites
`:2770` and `:2772`) and not cancellation-safety regressions; three of that
helper's five sites (`:2775`, `:2777`, `:2780`) also hold after a successful
swap, so they passed vacuously.
The time bounds are not a substitute witness either: `elapsed >= 0.12` (`:2975`)
and `elapsed < 1.4` (`:2978`) both passed at `0.83 s` in the attempt that ran the
extraction to its end, because the ceiling comes from a developer-machine figure
(~1.5 s, recorded at `:2589-2593`) and not from a runner measurement. The case's
own design comment at `:2955-2960` states the margin as "seven 20 ms sleeps … a
deterministic ≥140 ms", which differs from the six-sleep arithmetic above by one
interval; both figures are derived from sleep counts, neither is runner-measured,
and the difference is recorded rather than reconciled. The class is asymmetric:
the sibling `cancel mid-transfer` case is bounded by payload bytes over a
throttled route, so only this one derives its premise from elapsed time.

Why the item is not charged to the commit it reddened: `32b44445` touches
`Docs/CI_GATES.md` only, and the executed subtrees are identical tree objects
across `ccead9b4`, `32b44445` and this addendum — `Tests 41f50d1d6a`,
`Sources 0aeea40b64`, `Windows d6be00bcf0`, `Tools 3c09634787`,
`Resources 9fb92f5421`. CI runs on `refs/pull/151/merge`, so the green verdicts
are merge-preview results against live `develop`, not head-in-isolation results.

Addressing hygiene, measured while writing this entry: log positions above are
deliberately written without a leading colon, because `:NNNN` in this document
means a line of this document. Eighteen colon-form references across eleven
lines of `:1`-`:5674` (`:5421`-`:5424`, `:5448`, `:5455`, `:5457`, `:5458`,
`:5464`, `:5465`, `:5608`) in fact address **job-log** lines above the file's
previous end — ten distinct values from 5675 to 5954.
They were already unresolvable as file lines and this commit does not change
them; which later do resolve is derived, not a figure to restate: value v names
a line of this file iff v <= its `wc -l`, so every append below can pull more of
them inside the file. Measured at `b5d555fa`: 5675 (a blank), 5683, 5758 and
5766 resolve; 5774 5794 5797 5899 5902 5954 do not — registered, not repaired.

Still NOT VERIFIED for this item: the flake rate is **n=2** and unquantified, and
a non-reproducing re-run is evidence of non-determinism rather than of
stability; whether the other six jobs pass on fresh executions (only macOS
Integration was re-run at that head, `32b44445`); and the packaged app's cancellation
behaviour on a shipped runtime, which no hosted run exercises. The repair
properties, the required positive and negative mutations, and the count pins this
fix must protect (`Tests/UpdateNetworkTests.swift:208` = 435 with
`ci.yml:294` = 436, moved only together) are recorded in issue #159; they are
cited, restated nowhere, and not implemented by this branch.

### R202-P1 (2026-12-06) — self-referential repair of the entry above

Scope. This sub-entry corrects claims that the R201-P7a material made about *its
own branch*: a falsehood (F-1), counts that later commits moved (F-2, F-3,
F-4/F-5), a commit-relative self-reference (F-6), an ambiguous section reference
(F-7), and F-10's two clauses of the same class. Every edit is one line for one
line, so each `:NNNN` pointer above still resolves. Measurements are at the head
`b5d555fa43e721b0ee174dfa5acb3fe4c0a85cae` in the round-202 clone (`R202-work/p1-repo`,
its logs under `R202-work/evidence-p1`); no figure here is asserted about a later
head unless a command is printed that re-derives it.

* **F-1, was `:5696-5697` — MUST.** Claim as written: "the repair lives in
  `Tests/UpdateNetworkTests.swift`, which no commit of this branch changes."
  Measured at `b5d555fa`: `git diff --name-only f538fc09 b5d555fa` prints
  `Docs/CI_GATES.md` **and** `Tests/UpdateNetworkTests.swift`; the suite leg is
  `2 2`; `git log --format=%h f538fc09..b5d555fa -- Tests/UpdateNetworkTests.swift`
  prints `34f97f7` alone, and every commit after it carries that blob. The two
  edited lines are the comment tails on the download witnesses at `:2943`/`:2972`.
  The sentence was therefore false, and it contradicted the Mechanism pin just
  below, which anchors to the very blob this branch introduced. Remedy in place:
  the pair `bbd99a06…` → `e22987bc…` is printed and the edit is scoped to "two
  download-witness comment tails", which keeps the true point — the poll premise
  itself is untouched by this branch.
* **F-2, was `:5759` — MUST.** "growing the file to 5760 lines" stated this
  document's own length as a fact, and the append that carried the sentence
  falsified it on arrival. No document length is printed in that paragraph any
  more. Re-derive with `git show <sha>:Docs/CI_GATES.md | /usr/bin/wc -l`.
* **F-3, was `:5759-5762` — MUST.** "three of them — 5675, 5683 and 5758" was wrong
  twice: at `b5d555fa` (measured `wc -l` = 5772) the colliding values are four —
  5675, 5683, 5758, 5766 — and 5675 is the blank separator that opens the register,
  so only three of them name non-empty text; 5774 5794 5797 5899 5902 5954 remain
  past the end. The paragraph now prints the rule instead of a set: a value v names
  a line of this file iff v <= the file's own line count, so every append below can
  pull further members of the list inside, and the enumeration is labelled with the
  SHA it was measured at. Deriving command, tested at that head:
  `git show <sha>:Docs/CI_GATES.md | /usr/bin/head -n 5674 | grep -oE ':[0-9]{4}([^0-9]|$)'`
  `| tr -dc '0-9\n' | sort -n | uniq | awk -v n="$(git show <sha>:Docs/CI_GATES.md | wc -l)"`
  `'$1>5674{printf "%s:%s ", $1, ($1<=n?"inside":"beyond")}'` — the `5674` in it is
  the last line of the pre-register file, a boundary that holds because every repair
  above it is line-neutral. The same "three" also sat in the PR description, which
  is a GitHub-side edit and creates no commit. This append then demonstrated the
  rule instead of merely stating it: measured at `f3753fd3` (`wc -l` = 5868) the
  inside-set is seven values (the four above plus 5774, 5794 and 5797, which land
  inside *this* sub-entry) while 5899 5902 5954 stay past the end — a later append
  moves more across, so every figure here is bound to a SHA or a blob, never to the tip.
* **F-4 / F-5, was `:5648` and `:5651-5652` — MUST.** "the four commits that carry
  it" and "`32b44445` (`59 6`) makes it four, `318 0`" enumerated a chain and a net
  that the following commits extended. Measured at `b5d555fa`: `git rev-list --count
  f538fc09..b5d555fa` = `6`; `git diff --numstat f538fc09 b5d555fa -- Docs/CI_GATES.md`
  = `416 0`, with per-commit legs `157 0`, `41 7`, `82 8`, `59 6`, `6 6`, `98 0`
  over the same six, plus `2 2` on the suite path. Both clauses now say what was
  known when the line was written and print the deriving commands, so nothing needs
  maintaining on the next push; each future commit adds one leg, which is exactly
  why no total is stated as present tense.
* **F-6, was `:5504` — SHOULD.** "the branch has since advanced to `32b44445`" was a
  commit-relative self-reference of the class §C registers and declines at
  `:5519-:5526`. It now rests on a stable fact: `34f97f7b` is the only commit of
  this branch that touches the suite path, so the blob — and with it every address
  in that bullet — holds at every later commit, whatever the tip is.
* **F-7, was `:5623` — LOW.** "Four claims in §C and §D above" could not be
  resolved uniquely: this file carries five `### C.` headers (4840 4968 5071 5237
  5480) and five `### D.` headers (4861 4999 5099 5258 5547). The sentence names
  `:5480` and `:5547` now and scopes the repair to `32b44445`, with a pointer here
  for the lines later commits changed. The four-passage count was re-checked before
  being kept: `git diff --unified=0 ccead9b4 32b44445 -- Docs/CI_GATES.md` shows
  in-place hunks at 5504, 5570, 5574 and 5603-5605 only, beside its own append hunk.
  **No header was renamed or renumbered** — the references moved, not the targets.
* **F-10, was `:5659` and `:5767` — same class, found by this pass.** The first
  printed a `check(` total "at develop and at this head"; `develop` is a moving ref,
  so the claim is now bound to the blobs it measured (`361` in both `bbd99a06…` at
  `f538fc09` and `e22987bc…`). The second said the re-run happened "on this head"
  while describing run `47467543455`; it names that run's head, `32b44445`, instead.
* **Verified, therefore not edited.** `:5669` (F-8) was repaired by `f786e8b7` and
  reads correctly. `:5770-5772` (F-9) states the pins that any real repair must
  protect, and both were re-read at `b5d555fa` and again after this pass:
  `Tests/UpdateNetworkTests.swift:208` = `let checksBeforeInvariant = 435` and
  `ci.yml:294` = `'UPDATE NETWORK TESTS: PASS \(436 checks\)'; do`, moved only
  together. `:5626`'s "`wc -l` is 5621 before this commit and 5674 after it" was
  re-checked and kept: those two numbers belong to the blobs `b7e2d9b4…`
  (`ccead9b4`) and `ec9d7b68…` (`32b44445`), which cannot move, so the clause is
  history, not present state. The scan at `:5754-5757` was re-run: still eighteen
  colon-form references across eleven lines of the pre-register file, ten distinct
  values.
* **Gate neutrality, executed.** This pass opens `Docs/CI_GATES.md` and nothing
  else in the tree; `Tools/verify-gate.py:106`'s eleven members are blob-identical
  between `b5d555fa` and the head carrying this entry, and the composite manifest,
  assembled in a file and hashed once, still reproduces
  `a0e32b7f088c2cc31d255ef2f392ea75024572f73acc5b58e8e2e69673347cfc` — the same value
  the repository Variable holds, compared by equality only and never written.
* **NOT VERIFIED here.** The outcome of the CI run this append starts (registered in
  the task report, not polled from here); whether run `47228992927` is the only
  runner-side proof of the `436` literal, since no wider search of closed runs was
  made; the flake rate of the entry above (still n=2); and every packaged-runtime,
  Windows-host, GUI, signing and notarisation behaviour — none of which a
  comment-and-docs pass touches.

## Release dist gate self-witnessing (TASK R202-D4, 2026-12-06)

Issue #156 recorded a Windows verdict with no witness. At `f538fc09`, and still at the base
of this change (`develop` = `421454af`, re-grepped here rather than copied from the issue),
the script printed `WINDOWS MSI CLEANUP: PASS` as the *caller's* own `Write-Host` one
statement after `Assert-ReleaseDistOnly $msi`, while the Windows App assert step's needle
array (`.github/workflows/ci.yml:652-657`, eight strings) never named it; the enclosing
`WINDOWS APP BUILD: PASS` was an unconditional `Write-Host` after the final call. Three of
the issue's four shapes therefore stayed green: either call site, the whole body, or the
comparison inside that body could be deleted and the leg would still report every verdict it
claims to enforce. The gate left unprotected was the one that decides what sits in the only
directory `release.yml` uploads through the version-blind `*.msi` / `*.msi.sha256` globs.

Remedy 4.2 was taken, not 4.1. A ninth needle would edit `.github/workflows/ci.yml`, which is
a `GATE_SURFACE` member (`Tools/verify-gate.py:106`, with `CIYML` at `:65`) and is additionally
described by the witness sidecar `Tools/ci-workflow.sha256` (`:87`); any byte change there
moves the anchor and requires the out-of-band `GATE_VERIFIER_SHA256` repository Variable, an
owner-reserved action. Remedy 4.1 stays open for the owner; this section records the
alternative that needed no workflow byte to move.

Measured shape at this head (`Tools/build-windows.ps1`, blob `54c02734` -> `f609dba6`):

| Site | Line | Statement |
| --- | --- | --- |
| guard definition | `:1217` | `function Assert-ReleaseDistOnly([string]$ReleaseMsi, [switch]$ReportCleanup) {` |
| conditional verdict | `:1237` | `if ($ReportCleanup) { Write-Host 'WINDOWS MSI CLEANUP: PASS' }` |
| sentinel raise | `:1238` | `$script:ReleaseDistChecked = $true`, the last statement before the closing brace |
| mid call | `:1329` | `Assert-ReleaseDistOnly $msi -ReportCleanup` -- the caller's `Write-Host` is gone |
| disarm | `:1346` | `$script:ReleaseDistChecked = $false` |
| final call | `:1347` | `Assert-ReleaseDistOnly $msi`, at column 0, so no path can skip it |
| derivation guard | `:1348-1350` | `if (-not $script:ReleaseDistChecked) { throw ... }` |
| asserted verdict | `:1351` | `Write-Host 'WINDOWS APP BUILD: PASS'` -- now the last statement, and no longer unconditional |

Two conditions from the issue drove that shape. `Assert-ReleaseDistOnly` accepts an empty
argument (`:1218-1219`, which yields `$want = 0`), so the sentinel is keyed on the guard
*returning* and never on `$msi` being non-empty: a run without `-RequireMsi` still reaches the
verdict, and a stray or duplicate MSI in dist still throws, because the comparison block moved
by nothing. The guard is called twice, so the cleanup line prints from inside it only under
`-ReportCleanup`, which the mid site carries alone: the verdict still appears exactly once per
log, which is what a `-SimpleMatch` needle grep needs to keep meaning what it says.

Enforcement and its ceiling. `Tools/test-windows-payload.py` now carries `ReleaseDistGateTests`
at `:1199-1563`, twelve cases, suite total `Ran 153 tests` -> `Ran 165 tests`, green on
`/usr/bin/python3` 3.9.6, `/opt/homebrew/bin/python3.13` 3.13.15 and
`/opt/homebrew/bin/python3.15` 3.15.0. That file is the home the round-18 payload work already
established for assertions over this script's own text, and it needs no new wiring: the script
runs it at `:143`, refuses on a non-zero exit at `:145-148`, and refuses on a missing
`^Ran [0-9]+ tests` summary at `:149-152` before printing `WINDOWS PAYLOAD RULE TESTS: PASS` at
`:153` -- a ci.yml needle. A structural failure therefore removes an already-asserted line and
aborts the script before the build verdict, and because that marker is the runner's format
rather than a count, these twelve cases pin no number a later round must re-measure. No
`ci.yml` byte moved: blob `d55c93434a96e5427bd92da0cb51112eed15eb80` is identical at base and
head, the file is still 679 lines, and the anchor
`a0e32b7f088c2cc31d255ef2f392ea75024572f73acc5b58e8e2e69673347cfc` reproduces from the eleven
`GATE_SURFACE` members at this head exactly as it does at the base.

`WINDOWS MSI CLEANUP: PASS` is still not a needle, and this section does not pretend otherwise.
It is exempted inside the registration case with a stated reason, and the exemption is
re-checked rather than trusted: `test_self_witnessed_verdicts_are_coupled` fails if that literal
ever moves outside the guard body, and
`test_every_verdict_the_script_prints_is_asserted_or_self_witnessed` fails for any new
`Write-Host '<X>: PASS'` that is neither a needle nor listed -- which is the registration demand
of issue #156 section 5. What the repair changes is that the string can no longer be printed by
a run that skipped the counts, and that the verdict the workflow does assert is derived from
those counts.

Measured witnesses. Ten destructive shapes were replayed against the class in scratch copies:
M1 drop the mid `-ReportCleanup` call site, M2 drop the final call, M3 hollow the body but keep both
prints, M4 hoist the cleanup verdict back to the caller, M5 arm the sentinel unconditionally in the
caller, M6 delete the pre-call disarm, M7 add a `WINDOWS MSI SIGNING: PASS` verdict no needle asserts,
M8 drop the stray-artifact clause from the throw condition, M9 restore the pre-fix shape wholesale, and
M11 keep the prints and the sentinel while deleting the comparison. Every one returned `rc=1` with the
failing case named, on 3.9.6, 3.13.15 and 3.15.0 alike; the table is in the pull request and the raw
output is in `mutations_python3.log`, `mutations_python3.13.log`, `mutations_python3.15.log`. The two
controls stayed `rc=0`: M0, an identity copy of the repaired script, and M10, an unrelated `Step` label
edit. (This paragraph first read "eleven destructive shapes"; the replay produced ten destructive rows
plus those two controls, so the count is corrected here rather than left to the commit message, whose
"eleven" was wrong in the same way.)

NOT VERIFIED here, and open for whoever runs the leg: this host cannot execute PowerShell
(`pwsh` fails with an exec-format error, no .NET SDK is installed), so every local witness above
is structural, and the log consequences in the pull request come from an explicitly labelled
Python emulation of the print order, not from a run. Still unobserved: whether these shapes turn
the *hosted* Windows App job red, the real dist contents on a runner, MSI install, upgrade and
uninstall behaviour, packaged inference, GUI behaviour, signing and notarisation.

## Windows payload digest coverage disclosure (TASK R202-D3, 2026-12-07)

Issue #155 records that `Tools/windows-payload.py` can print `WINDOWS PAYLOAD
CHECK: PASS` for a census that carries no content hash at all. Re-measured on
`develop` = `421454af` before any edit, and it is true: the verdict is decided by
membership, byte counts and duplicates (`compare_records`), and the digest
dimension is only real when both censuses carry digests. The zip census does
(`zip_records` hashes every member); the MSI File table dump does not -- its third
column is a heat File key, so every MSI row has an empty `sha256` and the MSI leg
compares no file byte while printing the same word. A same-size content
substitution makes the difference concrete: the zip leg exits 1 with
`BLOCK zip-member-differs coreclr.dll`, the MSI leg over the identical tampering
exits 0 with `PASS`. Before this slice the only trace of that gap was
`digestCheck`, nested inside `report["comparisons"]` at six spaces, which no
summary shows and no log line states.

Option 1b is implemented: the coverage fact is surfaced in the build summary
without touching a single asserted verdict string. Options 1a (a new verdict
word), 2 (a real MSI content dimension, which needs an `MsiFileHash` reading on a
Windows host) and 3 (`INCONCLUSIVE`, which needs `ci.yml`) are **held**; none is
implemented here and no existing check was weakened to make the new path pass.

### What the tool now emits

Five coverage states, defined once at `Tools/windows-payload.py:904-908` and
ranked weakest-decides at `:911`:

| State | Meaning | Reported by |
| --- | --- | --- |
| `digest-compared` | every shared path carried two digests and they were compared | zip leg |
| `size-only` | a shared path had no far-side digest: path plus byte count only | MSI leg (the shipped gap) |
| `no-hash-available` | neither census carries a single content digest | unreachable from the shipped legs |
| `no-overlap` | the censuses share no path, so nothing was compared at all | unreachable from the shipped legs |
| `no-comparison` | the report holds no second census | the `app` leg |

`compare_records` returns the per-comparison value at
`Tools/windows-payload.py:1002` beside the pre-existing `digestCheck` at `:1001`,
and `command_check` promotes the weakest of them to a genuine top-level report key
at `:1144-1145`. Every non-covering state also appends a limitation naming it
(`:1155-1157`, table at `:920`), so the report file and the log carry the same words,
and the existing `MsiFileHash coverage is measured on Windows, not here`
limitation is untouched. The disclosure line is printed **below** the verdict at
`:1188`, in lower case and without a colon-verdict shape, and
`print("WINDOWS PAYLOAD CHECK: %s" ...)` at `:1187` is byte-identical to the base
head. That choice is deliberate: `ci.yml:657` matches the needle with an
unanchored `-SimpleMatch`, so an appended suffix would have survived -- a separate
lower-case line survives too, and cannot be mistaken for a ninth gate.

### The coupling with the summary printer

`Show-PayloadSummary` (`Tools/build-windows.ps1:329`) selects top-level keys of the
report with `'^  "([A-Za-z_]+)":'`, keeps only the names in `$fields` (`:333`), and
throws unless the matched count equals the array length. So the JSON key and the
`$fields` entry are one change:

* promoted key **and** field entry: 7 of 7, prints. Measured over real report bytes
  for all three call sites (`:642` app, `:894` zip, `:1260` msi).
* field entry without a top-level key (a nested-only disclosure): 6 of 7, throws.
  `digestCheck` itself is invisible to that filter for exactly this reason.
* a promoted name colliding case-insensitively with an existing field: two lines
  answer one name, 8 of 7, throws -- hence the lower-case, non-colliding name
  `digestCoverage`.
* promoted key with the field entry deleted: 6 of 6, **does not throw**; the count
  guard is blind there and the disclosure silently stops being printed. That is the
  one direction the ps1 cannot police, so `Tools/test-windows-payload.py`,
  `DigestCoverageDisclosureTests.test_promoted_key_and_field_list_move_together`,
  polices it from the committed script text.

The last three shapes are replayed as an executed table, not as prose: the
transcription of the PowerShell predicate over the bytes the tool wrote shows
`prints` / `THROW` for each pair. It is an **emulation**. `pwsh` is an unrunnable
binary on the host that wrote this and `dotnet` is absent, so no PowerShell has
executed here and none of this is Windows-side evidence.

### What was deliberately not disturbed

* The ps1 edit is strictly line-neutral: exactly one line changed, at `:333`, with nothing
  added or removed, so `Tools/build-windows.ps1` stays 1329 lines. That is a statement about
  positions, not an endorsement: no `Tools/build-windows.ps1:N` citation elsewhere in this
  file shifts because of this slice, including `:141`, `:517-520` and `:527` in the
  R18-I-FIX2 needle table at `:4931-4935` -- three of which were already pointing at the
  wrong lines before this change, as the last bullet below records. The three
  `Show-PayloadSummary` call sites are still `:642`, `:894` and `:1260`, and the field array
  is still the single line at `:333` that this slice's tests parse.
* `ci.yml` is untouched: blob `d55c93434a96e5427bd92da0cb51112eed15eb80`, 679 lines.
  The eleven gate-surface members are untouched and the composite anchor
  `a0e32b7f088c2cc31d255ef2f392ea75024572f73acc5b58e8e2e69673347cfc` reproduces from
  the object store on this head.
* Three pre-existing stale citations are left standing rather than silently corrected,
  because correcting them is not this slice. The R18-I-FIX2 needle table at `:4931-4935`
  says `WINDOWS PAYLOAD RULE TESTS: PASS` is printed by `Tools/build-windows.ps1:141`
  through guards at `:133-140`: on `develop` = `421454af` that print is at `:153` and the
  two guards are `:145-148` (non-zero exit) and `:149-152`
  (`-match '^Ran [0-9]+ tests'`, a pattern and not a count, so no suite total is pinned
  anywhere in the enforcement chain). It says `WINDOWS PAYLOAD PRUNE: PASS` is printed at
  `:527` by a survivor guard at `:517-520`: the print is at `:625` and the guard is
  `:613-618`. And `:4935` attributes `WINDOWS PAYLOAD CHECK: PASS` to
  `Tools/windows-payload.py:1005`, where that print is at `:1087` on `develop` and `:1187`
  on this head. All three were already wrong before this change, and because the ps1 edit
  here is line-neutral they are exactly as wrong after it -- registered here instead of
  rewritten there. The needle array itself is where that table says it is: `ci.yml:648` is
  the assert step and `ci.yml:652-657` holds its eight needles, `WINDOWS PAYLOAD CHECK:
  PASS` at `:657`.

### Evidence and limits

Local: `Tools/test-windows-payload.py` grows 153 to 167 checks on `develop` =
`421454af` (fourteen cases in `DigestCoverageDisclosureTests`, `:1833-2183`,
inserted before `class SelectTests` so that no other open slice's insertion base is
shared with it: #162 appends after base `:2267`, #163 inserts after base
`:358`/`:908`/`:1411`, #164 after base `:1198`). Green on CPython 3.9.6, 3.13.15
and 3.15.0. Raw CLI rc and stdout for the five shapes above are captured in the
task evidence bundle, and the mutation battery records which of the fourteen cases
refuse each of the eleven destructive shapes -- with the not-detected rows named.
Two witnesses exist only so the battery stays honest about a transcription:
`test_promoted_key_and_field_list_move_together` pins, verbatim from the shipped
script, the guard's `$_ -match '^  "([A-Za-z_]+)":'` pattern (`:335`), its
`if ($lines.Count -ne $fields.Count) {` refusal (`:336`) and its `throw` (`:337`),
because otherwise the replay above could keep passing while describing a script that
no longer exists; and `test_every_reported_state_is_declared_and_disclosed` pins the
five coverage words as text plus each disclosure sentence's honesty clause, so renaming
a value or softening a sentence to a bare prefix fails instead of relabelling the gap.
What the suite cannot see is stated rather than hidden: deleting the rationale comment
at `Tools/windows-payload.py:895-903` or the inline note at `:988-991` leaves it green
(prose is not executable), and reordering the `$fields` array is green because the
guard counts matched lines, so array order is free by design. Those are reported as not
detected, not as passes.
Not verified, and not claimed here: any Windows behaviour. The `digestCoverage`
line has never been printed by a real `build-windows.ps1` run on a runner at the
time of writing, so the hosted leg's treatment of the seventh field is CI evidence
to be read from this PR's own run, not from this section. Nothing here observes a
packaged runtime or a clean install.

### Digest mismatch now blocks on both legs (TASK R202-D3-FIX, 2026-12-07)

The disclosure above made a PASS say what it compared. It did not make a PASS *enforce*
what it had already measured. Two independent review lanes reproduced the residue with
an executed probe, and it is real: `command_check`'s MSI loop turned only
`comparison["sizeMismatch"]` into violations, while the zip loop three lines above
consumed `comparison["digestMismatch"]` as well. A census that carries content digests
and disagrees with the payload on an unchanged byte count therefore produced
`rc 0`, `verdict PASS`, `blocking 0` and the coverage word `digest-compared`, beside a
comparison record whose own `verdict` was `FAIL` with `digestMismatch:
['Foundation.dll']`. The substituted file was measured, found different, written into
the report, and never blocked. Measured rows are in the task evidence bundle
(`logs/pre-fix-shipped.log`, case A and case E).

One line closes it, mirroring the zip leg exactly:

```python
        for path in comparison["sizeMismatch"] + (comparison["digestMismatch"] or []):
```

The `or []` is load-bearing in both directions and each direction has its own case: the
shipped heat dump leaves `digestMismatch` at `None`, so an unconditional concatenation
would raise `TypeError` on the census the build actually feeds the tool, and an empty
list must not read as a mismatch. The lists are concatenated rather than unioned because
a file can differ in size *and* content at once, and one difference must not erase the
other -- that path yields two blocking rows for one path, which is what the zip leg has
always done; `test_size_and_digest_drift_on_one_path_yields_both_blocking_rows` pins the
count so a future "cleanup" that drops a dimension has to move it on purpose.

**Why this remedy and not the other one.** The rejected option was to refuse
`digest-compared` in `_digest_coverage` whenever the mismatch list is non-empty. It was
measured, not argued (`logs/optionb-alone-counter.log`, produced by
`probe/repro_mustfix1.py --option-b`, which rewrites a temporary copy and never the
repository). On the same fixture it returns `rc 0`, `verdict PASS`, `blocking 0`: the
substituted file still ships. And it introduces a new misstatement to remove an old one,
because `digestCheck` stays `compared` -- the bytes *were* compared, they disagreed -- so
the emitted word becomes `size-only` and the limitation sentence "their bytes were never
compared" becomes false. It also relabels the zip leg, the branch that already worked, as
`size-only` on a genuinely full comparison. The suite refuses that remedy too: the same
five cases fail against an option-(b) tree as against the pre-fix tree
(`logs/optionb-with-new-tests.log`, `Ran 175 … FAILED (failures=5)`).

**What this does not close.** The MSI census the build harvests records File *keys*, so
its `digestMismatch` is `None` and no MSI byte is compared on the hosted leg either
before or after this change. That is issue #155 option 2 (read `MsiFileHash`), it needs a
Windows host, and it stays held. So this branch is enforcement for a hash-bearing census,
not a content dimension for the shipped MSI, and #166 is **part of** #155. Acceptance
criterion AC1 -- the qualification living "in the same line" as the verdict -- still
requires option 1a, which edits `.github/workflows/ci.yml`, which is a gate-surface member
with its own `Tools/ci-workflow.sha256` witness, so it moves two anchor members and needs
the owner-held `GATE_VERIFIER_SHA256` Variable. It is not attempted here.

### The four cases #155 §5 asks for

`DigestMismatchEnforcementTests` (8 cases) joins `DigestCoverageDisclosureTests`, and the
four required shapes now exist with the enforcement outcome asserted -- exit code,
`verdict`, `blocking`, the violation's own `severity`, and the comparison fields that
produced it -- never merely a printed substring:

| §5 case | shape | case | status |
| --- | --- | --- | --- |
| 1 | MSI same path, same byte count, different digest | `test_msi_digest_mismatch_blocks_the_file_row`, plus `test_msi_digest_mismatch_blocks_even_when_the_zip_leg_is_clean` so a clean zip cannot mask it | new here |
| 2 | the zip leg must keep blocking on `digestMismatch` | `test_zip_digest_mismatch_still_blocks_the_member`, which also pins `sizeMismatch == []` so the fixture cannot pass on the size dimension | new here |
| 3 | a key-only MSI census is not an unqualified content PASS | `test_msi_census_declares_size_only_coverage` (disclosure slice) plus `test_the_shipped_keyed_census_still_passes_with_a_null_mismatch_list` (the hosted-neutral witness) | covered |
| 4 | a genuinely shorter MSI still fails via `msi-missing-file` | `test_msi_membership_missing_file_blocks` | covered |

`test_no_comparison_may_fail_under_a_pass_report` states the invariant rather than an
instance: `compare_records` decides its own verdict from six fields, so each of
`onlyInLeft`, `onlyInRight`, `sizeMismatch`, `digestMismatch` and `duplicates.right` must
reach `report["violations"]` at block severity on the leg that carries it.
`test_both_legs_consume_the_same_comparison_fields` pins the symmetry in the source text,
because the defect was a shape in the code and a rewrite that keeps the same data flow is
invisible to behaviour: mutation row M20 (`or []` replaced by a comprehension that can
never yield) is caught **only** by that structural case, while row M4 (loop line
byte-identical, digest rows filtered out) is caught **only** by the behavioural ones.

### Evidence and the blind spots

Suite: `Ran 167 tests … OK` at `594097d3` before the fix, `Ran 175 tests … OK` after on
CPython 3.9.6, 3.13.15 and 3.15.0 (`logs/suite-python3.log`, `-python3.13.log`,
`-python3.15.log`). The new cases are not vacuous: run against the pre-fix tool in a
disposable full-tree copy they report `Ran 175 … FAILED (failures=5)` with zero errors and
every failure inside the new class (`logs/prefix-tool-with-new-tests.log`).

Mutation battery (`probe/mutation_battery.py`, `logs/mutation-battery-python3.13.log`):
23 rows, **19 DETECTED / 4 NOT DETECTED**, each row a fresh tree copy and its own exit
code, with the refusing test names printed. Delete, hollow and observer-block-cut shapes
are all present. The four that stayed green, named rather than omitted:

| row | mutation | rc | why it stays green |
| --- | --- | --- | --- |
| M18 | delete the two static MSI limitations (`MSI installation…`, `MsiFileHash coverage is measured on Windows, not here`) | 0 | pre-existing, and outside this slice: no case asserts those two sentences. Deleting them removes real disclosure, so this is a coverage gap in the suite, not a sign the lines are unimportant. |
| T1 | delete the whole `DigestMismatchEnforcementTests` class | 0 (`Ran 167`) | a suite cannot see its own observers. The count moves and nothing else notices, which is exactly why the production-side rows above matter and why these cases are the enforcement evidence for the next reader. |
| T2 | delete the per-field battery inside `test_no_comparison_may_fail_under_a_pass_report` | 0 | the scenarios list in the same case already contains an MSI digest-mismatch shape, so no regression becomes invisible. What the block uniquely buys is *attribution* -- it names which comparison field went unconsumed -- not extra coverage. |
| T3 | double: enforcement class deleted **and** the zip leg's digest term dropped | 0 (`Ran 167`) | the pre-existing repo never tested digest enforcement on either leg. This row is the measured size of the hole #155 §5 case 2 was written to fill. |

Registered, deliberately not changed: `command_audit --compare` prints
`comparison %s: only-in-left=%d only-in-right=%d size-mismatch=%d`
(`Tools/windows-payload.py:1229-1231`) with no digest column, so an audit whose only
difference is a content clash prints `FAIL` with three zero counts. The audit tier turns
no comparison field into a violation and no CI needle matches its line, so this is a
legible-output defect in a development entry point, not a gate that can pass over a
failure -- which is why it is recorded here instead of edited in this slice.

Nothing here ran PowerShell or .NET: `pwsh` on this host is a Linux binary
(`exec format error`) and `dotnet` is absent, so every statement above is local Python and
the hosted MSI shape is reasoned from `read_manifest_file`'s documented third column plus
the keyed-census cases, and will only be *observed* by this PR's own Windows leg.
