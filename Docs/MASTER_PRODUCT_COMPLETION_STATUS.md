# Master product completion status

**Basis:** `main` at `be9a46d` (merge of PR #49, 2026-11-14). PR #49 (five
required checks; duplicate post-merge matrices removed) is verified by run
[43623366599](https://github.com/iR0ham/RetouchStudio/actions/runs/43623366599)
on head `675ae0a` and merged as `be9a46d`; no post-merge `main` run was created,
which is the change's own behaviour and leaves no tree unvalidated (the
`pull_request` run checked out `refs/pull/49/merge`). PR #47 (parallel
adjustment pass) is verified by run
[43619500646](https://github.com/iR0ham/RetouchStudio/actions/runs/43619500646)
on head `49a028d` and merged as `f58b336`; post-merge `main` is green in run
43620792640. PR #48 (drop-to-open, accessibility names, compare split off by
default) is verified by run
[43620925118](https://github.com/iR0ham/RetouchStudio/actions/runs/43620925118)
on head `e4bc466` and merged as `4a034cd`; post-merge `main` is green in run
[43622071155](https://github.com/iR0ham/RetouchStudio/actions/runs/43622071155).
All five checks are required on `main` since 2026-11-14. Earlier merges follow.
PR #21 (16-bit export) is verified by CI run
[43557855311](https://github.com/iR0ham/RetouchStudio/actions/runs/43557855311)
and merged as `18d4e46`; PR #22 (Windows MSI) is verified by run
[43561151628](https://github.com/iR0ham/RetouchStudio/actions/runs/43561151628)
and merged as `950636d`; PR #23 (in-place MSI upgrade) by run
[43563787267](https://github.com/iR0ham/RetouchStudio/actions/runs/43563787267),
merged as `1199210`; PR #24 (Windows batch export) by run
[43566124482](https://github.com/iR0ham/RetouchStudio/actions/runs/43566124482)
and its documentation head by run 43567380416. PR #26 (vignette parity) is
verified by run
[43573329343](https://github.com/iR0ham/RetouchStudio/actions/runs/43573329343),
merged as `a7d478e6`, and post-merge `main` is green in run 43575818731. PR #27
(clarity parity) is verified by run
[43576450870](https://github.com/iR0ham/RetouchStudio/actions/runs/43576450870)
and its documentation head by run 43577351736, merged as `5ce61ca`, with
post-merge `main` green in run 43578692160. PR #29 (colour-managed P3 decode) is
verified by run
[43582087464](https://github.com/iR0ham/RetouchStudio/actions/runs/43582087464)
(attempt 2; attempt 1 was cancelled at the job timeout during toolchain setup)
and its documentation head by run 43586982825, merged as `413363f`, with
post-merge `main` green in run 43588258162.
The original audit ran on `1d32842` (CI run 43531081160, also green).
**Updated:** 2026-11-15.

This is the single progress and evidence record for the cross-platform
completion mission. A row may only say VERIFIED when a reproducible result is
linked from [§5](#5-verification-ledger). Everything else is IMPLEMENTED,
NOT VERIFIED, BLOCKED, or ABSENT, and says which one.

## 1. Execution model

The mission asks for a Lead Orchestrator plus specialist agents. In this
environment the specialist agent runtime was unavailable (`Model 'sonnet' is
unavailable`), so the lead performed the discovery and implementation directly.
No work is attributed to an agent that did not run. The ownership column below
therefore names the role the work belongs to, and the implementation column
names the real commit.

Repository safety rules in force: no force-push, no reset/rebase, no rewriting
published history, no deletion of user work, no merge of a pull request without
the owner's standing authorization for in-scope, reviewed changes (Master Plan
v4, §17), no golden-corpus regeneration, no private photos, no secrets, no
authentication or branch-protection bypass.

## 2. Capability matrix

`Shared core` = `Sources/StudioCore` behind the C ABI v1. `macOS` = the SwiftUI
app. `Windows` = the WPF host in `Windows/`. Evidence is in §5.

| Capability | Shared core | macOS | Windows | Tests | Status |
|---|---|---|---|---|---|
| v3 project read/write | codec | yes | via C ABI | v3 fixture byte identity, conformance | VERIFIED |
| v4 project read/write, keyed geometry | codec | yes | via C ABI | v4 fixture byte identity, ModelTests | VERIFIED |
| Unknown top-level keys across a save | context | yes | via C ABI | fixture `futureFlag`, Windows host test | VERIFIED |
| Nested unknown fields | capture/apply | yes | via C ABI | R4.8 tests | VERIFIED (top-level and modelled records; unmodelled nested records are dropped by design) |
| Cross-platform project interchange | codec | macOS fixtures | opens the same fixtures, saves structurally identical JSON | 14 host checks, CI run 43534410772 | VERIFIED |
| Edits a host cannot render are named, not dropped | `DocumentModel.UnsupportedEdits` | renders heal/stickers/AI/analysis | keeps the records, names them in the status bar and asks before an export writes without them | 5 host checks | TESTED (headless; the confirmation dialog is UI, NOT VERIFIED) |
| Undo/redo, 100-step history | `DocumentHistory` | yes | yes | StudioCore suite, 55 host checks (2026-11-13; 405 as of 2026-11-23) | VERIFIED |
| Nine global adjustments | `Adjustments` | full engine | 9-slider pipeline | host checks; G-case metrics vs macOS references | VERIFIED per host; exposure/levels aligned (MAE 0.01 / 0.007), vignette aligned (MAE 0.47, gated at 1), clarity aligned (MAE 0.06, gated at 1); negative vignette is a no-op on both hosts and negative clarity blurs instead of inverting; cross-host parity NOT VERIFIED |
| Crop, quarter turns, mirror, straighten | values + policy | full freeform | 4 presets and a freeform overlay (corner handles, body drag, thirds guides, live pixel readout, Apply/Cancel), turns, mirror, straighten | host checks of the crop arithmetic, the orientation order and the drag rules; window smoke run | VERIFIED (unit); the Windows render now bakes the orientation, then crops in the upright frame, composes turn–straighten–mirror like macOS, and moves a stored crop with a turn or mirror; the overlay's corner drag, Apply crop and the exported frame are driven through UIA against the published app (run 43681175327) |
| Canvas zoom and pan | view state | fit–4×, pointer-anchored, clamped | fit–4×, Ctrl+wheel, dock buttons, Ctrl+/−/0, drag pan, double-click toggle | 6 host checks of `CanvasView`; window smoke run | TESTED (arithmetic); the pointer wiring is NOT VERIFIED by CI, and there are no pinch gestures |
| Before/after compare | view state | split at 45% of the frame, draggable, settings-remembered | split at 45%, starts off (the macOS editor ships it on), Compare toggle, draggable divider with BEFORE/AFTER tags, hold-Space peek | 3 host checks of `CompareSplit`; window smoke run | TESTED (arithmetic); the divider drag is NOT VERIFIED by CI, and the position is not remembered between sessions |
| Face detection, landmarks, multi-face, confidence | — | Vision, biggest-first | ABSENT | engine suite, `--selftest` | VERIFIED macOS |
| Face line mesh | — | ~76 Vision points + forehead/cheek rows, drawn as a web | ABSENT | self-check draws-mesh probe | VERIFIED macOS; no dense/3D mesh exists |
| Semantic segmentation of skin/regions | — | geometric regions + YCbCr/luma gates | ABSENT | engine suite | VERIFIED macOS; not a learned segmentation model |
| Masks (preview 1024 px, export 4096 px) | — | Core Image, feather + gates | ABSENT | engine suite, corpus | VERIFIED macOS |
| Heal stamps, stickers, watermarks | values | yes | ABSENT | corpus references | VERIFIED macOS |
| AI edits (composite, patch lifecycle) | values | yes, needs worker | ABSENT | engine/model suites | VERIFIED macOS for the record and patch lifecycle only; no inference has been run from the app, because this build ships no approved runtime package (`AIRuntime.package` is nil), and the worker source is tracked under `worker/` in this repository |
| Export JPEG/PNG | contract | 8-bit | 8-bit JPEG; 16-bit PNG | host checks, run 43557855311 | VERIFIED per host; Windows PNG depth VERIFIED |
| Export TIFF | contract | 16-bit | 16-bit pixels, header-read | host checks, run 43557855311 | macOS VERIFIED; Windows VERIFIED per host |
| Export HEIC | contract | 8-bit, alpha flattened | explicit refusal | corpus `F01_export_256.heic` | macOS VERIFIED; Windows ABSENT by design |
| Orientation and alpha on load | — | EXIF baked, premultiplied compare | EXIF baked, straight alpha, white flatten for JPEG | corpus checks F10/F09 | Windows TESTED, no-op export pixel-identical |
| 16-bit pixels | — | PNG/TIFF source and output | PNG/TIFF export decodes and writes 16 bits; a 16-bit source previews through the 16-bit pipeline (header probe); JPEG stays 8-bit | host checks, runs 43557855311 and 43593470894 | macOS VERIFIED; Windows VERIFIED for PNG/TIFF export; 16-bit preview TESTED (at rest within one level of the 8-bit preview, 8 levels apart under strong adjustments, gated at 10) |
| HEIC decode | — | ImageIO | no decoder on `windows-2025` (probe fails `0x88982F8B`) | format probe, run 43549524897 | macOS VERIFIED; Windows NOT AVAILABLE on CI |
| Metadata keep/strip | — | EXIF/TIFF/IPTC/GPS + XMP | camera model + ISO when kept in JPEG, TIFF and 16-bit PNG; resolution always; source EXIF/XMP (JPEG, PNG) and IPTC (JPEG) carried; a source with no block to splice gets a composed EXIF from the decoded properties; TIFF target and TIFF/HEIC sources keep no XMP/IPTC | Windows host tests, runs 43545230075, 43557855311, 43663201459, 43671478242 | macOS VERIFIED; Windows TESTED (measured allowlist + composed EXIF; WIC exposes no GPS through its WinRT properties) |
| ICC handling | — | source profile carried to render/write | source profile converted to sRGB on decode (WIC colour management), write always sRGB | corpus F11 P3, host checks, run 43582087464 | macOS VERIFIED; Windows decode TESTED (four in-gamut points within one level of ColorSync, wide-gamut colours clipped to sRGB; the P3 profile is not preserved on write) |
| Batch export | planner | yes | several sources rendered with one document through the single-export path, 16-bit PNG | host checks, run 43566124482 | macOS VERIFIED; Windows TESTED (output sample-exact against a single export, collision-safe names, per-file failure isolation; the WPF dialogs are not driven by CI; 2026-11-15: the batch dialogs are driven — 64 sources selected through the picker, progress counted, Cancel Batch pressed, run 43696215085; a cancel inside the file in flight now stops it at the next stage boundary with no temp and an intact destination, run 43733372210) |
| AI runtime install | `AIRuntime` | disabled (`package == nil`) | ABSENT | runtime v2 suites | BLOCKED — no approved package |
| Signed update feed | `UpdatePolicy` | prepared, no feed shipped | ABSENT | update tests | IMPLEMENTED, not published |
| macOS packaging + DMG | — | per-arch, ad-hoc signed | — | `Tools/make-dmg.sh` | VERIFIED locally; clean-machine install NOT VERIFIED |
| Windows packaging | — | — | zip + SHA-256, built and re-checked on CI | zip manifest check, extracted-app smoke | VERIFIED |
| Windows installer | — | — | WiX v3 MSI, per-machine, Start menu, fixed `UpgradeCode` | silent install → window from `Program Files` → uninstall, runs 43561151628 and 43563787267 | VERIFIED per host, including an upgrade to a higher version in place |
| Windows updater | — | — | ABSENT | — | NOT STARTED |
| Notarization | — | pipeline ready | — | — | BLOCKED — no Apple Developer membership |
| CI matrix | — | 5 required contexts | `windows-2025` core and app jobs | §5, `CI_GATES.md` | VERIFIED |

## 3. Phase status

| Phase | Scope | Status | Evidence / gap |
|---|---|---|---|
| 0 | Baseline and gap analysis | VERIFIED | This document; `main` `1d32842`; run 43531081160 |
| 1 | Shared core and portable project architecture | VERIFIED | StudioCore boundary suite, conformance gate, R2–R4.8 docs |
| 2 | W3 face analysis and masking | macOS VERIFIED; Windows BLOCKED | Vision landmarks and masks exist and are tested on macOS; the Windows host has no face path, and its only in-box detector returns boxes without landmarks, so a distributable landmark model must be chosen |
| 3 | W4 image engine and rendering parity | PARTIAL | macOS pipeline characterised (16-bit PNG/TIFF, ICC, metadata, corpus references); Windows exports 16-bit PNG/TIFF sample-exactly (run 43557855311), previews 16-bit PNG/TIFF sources through the 16-bit pipeline (run 43593470894) and keeps 8-bit sRGB for other previews and JPEG exports, with tested metadata keep/strip, upright orientation, alpha, an exact no-op and exposure/levels that match the macOS references (MAE 0.01 / 0.007); the vignette follows CIVignette's measured shape in linear light and lands at MAE 0.47, gated at one level (run 43573329343); clarity reproduces CIUnsharpMask's Gaussian and the keepLuminance rebuild in linear light, landing at MAE 0.06, gated at one level (run 43576450870); Windows batch export shares the single-export path and its output is sample-exact against one-off exports (run 43566124482); the source profile is converted to sRGB on decode, proven against ColorSync at four in-gamut points (run 43582087464), but wide-gamut colours are clipped and ICC preservation on write is absent; HEIC read is absent, the missing HEIF decoder measured; full cross-host parity NOT VERIFIED |
| 4 | W5 AI runtime and model management | BLOCKED | Runtime installer disabled by design (`AIRuntime.package` nil); model weights and official package unavailable |
| 5 | Performance, stability, reliability | PARTIAL | macOS benchmarks recorded in `Docs/PERFORMANCE_BENCHMARKS.md`; the Windows host now prints a photo-sized preview (median 1187 ms, five runs, run 43598349755; the per-pixel adjustment loop now runs one row per worker and the same measurement reported a median 721 ms on run 43618132157 at head `e43412b`, with the repeat-render byte comparison still gating the output) and a 16-bit PNG export (1594 ms, and 1189 ms on that later run), gated at deliberately loose 3 s / 30 s ceilings so only a pathological regression fails a noisy runner; a 40-document loop renders varied crops, quarter turns, flips, straighten angles and both clarity signs without a failure and requires pixel-identical repeats; Windows start-up to first window is now printed by the smoke step on every run (974 / 1230 / 3851 / 5740 ms for the published, extracted, installed and upgraded copies on run 43609703310, recorded not gated; they move run to run, e.g. 896 / 1097 / 4395 / 2751 ms on run 43615178242); twenty photo-sized preview renders after the forty-document stress loop leave the managed heap flat (-0.0 MB growth with a full collection on both sides, gated at 150 MB, run 43612517678); no Windows working-set or AI timing exists, and long-session stability beyond twenty renders is NOT VERIFIED |
| 6 | macOS product completion | PARTIAL | Native app builds, self-tests, corpus and engine suites pass; signing is ad-hoc and notarization is BLOCKED |
| 7 | Windows product completion | PARTIAL | Light native editor builds, runs 405 headless checks (2026-11-27 run 46084962841; 370 at run 43736047883) and opens a window on `windows-2025`, with verified 16-bit PNG/TIFF export, a 16-bit preview, a freeform crop overlay that slides from the inside, draws thirds and reads the frame's pixel size, a before/after split at 45% (off until Compare is pressed, deliberately unlike macOS) with a draggable divider and a hold-Space peek at the untouched photo, a live histogram of the rendered preview, zoom and pan at the macOS limits (fit–4×, pointer-anchored, clamped, with a dock and Ctrl shortcuts), a photo or project dropped on the canvas opening through the same unsaved-work check as the Open buttons, named sliders and symbol controls for screen readers, batch export through the same path as a single export, an export guard for project edits the host cannot render, and an MSI that installs into `Program Files` and uninstalls cleanly on CI; no updater, face analysis or AI; the crop corner drag and the compare divider are driven through UIA with injected pointer input (run 43681175327), pointer zoom/pan are driven with injected input (run 43696215085) and the photo open/export failure reports through the dialogs (run 43696215085), a cancel inside the file in flight, a refused save, the unresolved-recovery-slot guard and a restore that cannot write (which leaves the slot locked) are proven headlessly, the corrupt-project, held-save and held-export reports are driven through their dialogs and leave the open photo and the held bytes intact (run 43736047883), the Cancel Export button is clicked through UIA and a window closed mid-export asks the unsaved-work question first, then cancels, unwinds and exits with no destination and no temp (run 43758837302), and drop-to-open is driven by a helper WPF drag source with an injected button-up (run 43712286626 on `89c9683`) |
| 8 | Cross-platform project interchange | VERIFIED | macOS v3 and v4 fixtures open on Windows, round-trip with structurally identical JSON, keep the unknown key and required feature, and a v3 save stays v3 (CI run 43534410772) |
| 9 | Distribution, installers, updates | PARTIAL | A release dry run (43598113385) built both per-arch DMGs on CI with checksums and the bundles verify (`hdiutil verify`, `codesign --verify` valid, ad-hoc, Gatekeeper rejects until notarized); Windows ships a zip and an unsigned per-machine MSI whose silent install, start from `Program Files`, in-place upgrade and clean uninstall are proved on CI (runs 43561151628, 43563787267); a tag publishing a release is NOT VERIFIED; no updater, no update feed, no signing |
| 10 | CI/CD and release engineering | VERIFIED (CI) / release DRY RUN VERIFIED | Five jobs green; a `workflow_dispatch` of `release.yml` built and uploaded both per-arch DMGs with checksums and the Windows zip and MSI (install, in-place upgrade, uninstall) on run 43598113385 without publishing; a tag publishing a release is NOT VERIFIED |
| 11 | Documentation and product definition | IN PROGRESS | This record plus the existing Windows, CI, release and StudioCore documents |

## 4. W3 gap analysis (face analysis and masks)

This is the next implementation wave, so its exact starting point is recorded
here.

**Verified on macOS** (`Sources/RetouchStudio/Core/FaceAnalyzer.swift`):

- `VNDetectFaceLandmarksRequest` on a reused BGRA pixel buffer; results are
  filtered by confidence `>= 0.35` and area `>= 0.2%` of the frame, then sorted
  largest-first (`FaceAnalyzer.swift:439-459`).
- Landmarks: face contour, eyes, pupils, brows, outer/inner lips, nose, nose
  crest, median line, converted to absolute normalized bottom-left coordinates
  (`:541-577`).
- Derived regions for every tool: eye/lip shields, lids, lash line, iris,
  forehead, cheeks, blush, jaw, chin, under-eye, teeth/enamel
  (`:55-366`).
- Multiple faces exist as an ordered array; the document stores only
  `selectedFace` (an index). There is no stable per-face identity or mask
  persistence beyond the chosen index and the analysis pins.
- Masks are built geometrically and refined by kernels
  (`Sources/RetouchStudio/Core/MaskBuilder.swift`): opaque grayscale coverage,
  1024 px preview, 4096 px export, feather/softness, subtract/union/intersect,
  and luminance/saturation/YCbCr gates.
- Orientation: analysis runs on the oriented working image; stored pins are
  normalized bottom-left and flipped on draw (`AnalysisOverlay.swift:120-134`),
  which is a documented inconsistency with the canonical top-left space.

**Absent on Windows:** no face detection, landmarks, masks, analysis overlay,
or corresponding host tests. The shared v4 schema can already carry
`analysis`, `selectedFace`, `crop`, `healSpots`, `stickers` and `aiEdits`, so a
Windows face path must consume the same records rather than invent a second
format.

**Windows options, assessed 2026-11-14:** `Windows.Media.FaceAnalysis` detects
and tracks faces as boxes and exposes no landmarks. Masks need landmark
regions, so a box-only detector would be the fake feature this plan forbids.
The only route to real Windows landmarks is a distributable landmark model
(for example ONNX) with approved weights; none is in the repository and no
download is approved. W3 on Windows is therefore BLOCKED on an owner decision
about the detector and its weights, not on missing code structure.

**Not implemented anywhere:** dense 3D face mesh, learned semantic
segmentation, per-face identities, and standalone mask layers. The product
must not claim them.

## 5. Verification ledger

| Date | Commit | Workflow / job | Result |
|---|---|---|---|
| 2026-11-13 | `ef27d15` | CI, all five jobs | success; PR #14 merged as `1d32842` |
| 2026-11-13 | `1d32842` | CI run 43531081160, all five jobs | success |
| 2026-11-13 | `28f8462` | Windows App job 132239473907 | 13 exports, 142 runtime DLLs, 55 host checks, window `Retouch Studio` loaded, `WINDOWS APP BUILD: PASS` |
| 2026-11-14 | `983fb21` | local macOS codec probe | v3 fixture re-encodes byte-identically and stays v3; v4 stays v4 with `futureFlag`, `requiredFeatures`, keyed crop |
| 2026-11-14 | `d0673d8` | CI run 43534410772, all five jobs | success; Windows App job `WINDOWS HOST TESTS: PASS (69 checks)` including the 14 interchange checks |
| 2026-11-14 | `2c50802` | CI run 43535723386, all five jobs | success (documentation only; PR #15 head, mergeable) |
| 2026-11-14 | `a43bdeb` | PR #15 checks, all five jobs | success; merged with a merge commit as `223063c` |
| 2026-11-14 | `e36fd94` | PR #16 checks, all five jobs | success; merged with a merge commit as `de96fd6` |
| 2026-11-14 | `c32d344` | CI run 43545230075, Windows App job | `WINDOWS HOST TESTS: PASS (79 checks)`; probe: only camera model and ISO survive, GPS/date/make/exposure/aperture/flash/white-balance/comment dropped, `DateTaken` throws |
| 2026-11-14 | `44a2869` | PR #17 checks, all five jobs | success; merged with a merge commit as `9278d65` |
| 2026-11-14 | `0afcce5` | CI run 43547671904, Windows App job | `WINDOWS HOST TESTS: PASS (86 checks)`; F10 upright 480x720 at luma 115.442 / sd 61.798 against macOS 115.746 / 61.530, identical on the next run; F01 no-op export pixel-identical; merged as `27028d1` |
| 2026-11-14 | `432e443` | CI run 43549524897, Windows App job | probe: F11 decodes as Rgba16 (512x512, 2 097 152 bytes); 16-bit PNG and TIFF encode store 16 bits (IHDR, TIFF `BitsPerSample`); HEIC decode unavailable `0x88982F8B` |
| 2026-11-14 | `bc0514e` | PR #19 checks, all five jobs | success; merged with a merge commit |
| 2026-11-14 | `516f549` | CI run 43553381673, Windows App job | `WINDOWS HOST TESTS: PASS (91 checks)`; against the macOS references: G01 MAE 0.01, G04 MAE 0.007, G09 MAE 5.80, G11 MAE 5.22 |
| 2026-11-14 | `3824b80` | PR #20 checks, all five jobs | success; merged as `1d2673c`; adjustments follow the shared scales |
| 2026-11-14 | `20d3a8c` | CI run 43557855311, Windows App job | `WINDOWS HOST TESTS: PASS (108 checks)`; PNG IHDR and TIFF `BitsPerSample` read back 16; 8-bit source promotes exactly; 16-bit no-op export sample-exact and 8-bit re-decode byte-identical; the 16-bit P3 fixture exports sample-exact; 766 310 of 786 432 colour samples off the 8-bit grid after an adjustment; pipelines drift 1 level (tone/colour) and 2 (clarity, 8-bit blur truncation); a kept 16-bit PNG carries the camera model and nothing outside the allowlist, a stripped one carries neither |
| 2026-11-14 | `20d3a8c` | PR #21 checks, all five jobs | success; merged with a merge commit as `18d4e46` |
| 2026-11-14 | `18d4e46` | CI run 43560222549 (post-merge `main`) | all five jobs green |
| 2026-11-14 | `2488ae4` | CI run 43561151628, Windows App job | MSI 398 086 490 bytes, msi version 0.0.0.0; silent install registered in Programs and Features; the installed copy in `Program Files\Retouch Studio` loaded a window; uninstall left no folder, shortcut or entry |
| 2026-11-14 | `657781b` | CI run 43563787267, Windows App job | 0.0.1.0 installed over an installed 0.0.0.0; one Programs and Features entry with the new version; the upgraded copy loaded a window; the final uninstall left nothing behind |
| 2026-11-14 | `49c3798` | CI run 43566124482, Windows App job | `WINDOWS HOST TESTS: PASS (116 checks)`; a three-file batch exports one result per source as 16-bit PNG, leaves the sources byte-identical, decodes sample-exactly like a single export of the same file, writes `one-retouched-2.png` instead of overwriting a pre-existing `one-retouched.png`, and reports a missing input while the next file still exports; MSI install/upgrade/uninstall path unchanged |
| 2026-11-14 | `93ad90a` | CI run 43567380416 (PR #24 documentation head) | five jobs green on the exact merge head; merged with a merge commit as `42a3b65` |
| 2026-11-14 | `1199210` | CI run 43565828542 (post-merge `main`) | all five jobs green |
| 2026-11-14 | `42a3b65` | CI run 43568795622 (post-merge `main`) | all five jobs green |
| 2026-11-14 | `04defe0` | CI run 43573329343, Windows App job | `WINDOWS HOST TESTS: PASS (118 checks)`; `G11_VIGNETTE: mae 0.473` (was 5.2), rmse 0.688, luma delta −0.4, now gated at one level; a negative vignette leaves every pixel unchanged; the committed oracle reproduces `G11_VIGNETTE.png` byte-for-byte (SHA-256 `af9bebfd…`) |
| 2026-11-14 | `a7d478e6` | CI run 43575818731 (post-merge `main`) | all five jobs green |
| 2026-11-14 | `528c597` | CI run 43576450870, Windows App job | `WINDOWS HOST TESTS: PASS (122 checks)`; `G09_CLARITY_UP: mae 0.06` (was 5.8), rmse 0.246, psnr 60.33 dB, changed 6.5%, luma delta −0.04, now gated at one level; a flat field is untouched by positive clarity, a step edge gains contrast at +100 and loses it at −100; `G11_VIGNETTE` still 0.473; both depths drift 3 levels with clarity on (8-bit pass quantises the pre-clarity picture) |
| 2026-11-14 | `cb9937d` | CI run 43577351736 (PR #27 documentation head) | five jobs green on the exact merge head; merged with a merge commit as `5ce61ca` |
| 2026-11-14 | `5ce61ca` | CI run 43578692160 (post-merge `main`) | all five jobs green |
| 2026-11-14 | `c66cf38` | CI run 43582087464 (attempt 2), Windows App job | `WINDOWS HOST TESTS: PASS (124 checks)`; a Display P3 photo decodes colour-managed to sRGB — four in-gamut points within one level of ColorSync, the saturated cyan within 8 levels (rendering-intent difference) and more than 10 levels from the raw P3 numbers; the 16-bit path agrees within four levels (attempt 1 was cancelled at the 45-minute job timeout while installing the Swift toolchain; nothing failed) |
| 2026-11-14 | `1adafa0` | CI run 43586982825 (PR #29 documentation head) | five jobs green on the exact merge head; merged with a merge commit as `413363f` |
| 2026-11-14 | `413363f` | CI run 43588258162 (post-merge `main`) | all five jobs green |
| 2026-11-14 | `48b8b75` | CI run 43593470894, Windows App job | `WINDOWS HOST TESTS: PASS (131 checks)`; the depth probe reads PNG IHDR and TIFF BitsPerSample (16-bit fixture 16, 8-bit PNG 8, JPEG 8, an exported 16-bit TIFF 16); the 16-bit preview matches the 8-bit preview within one level at rest and 8 levels under a strong adjustment set, gated at 10; an exact-level reduction check pins the BGRA order |
| 2026-11-14 | `6307c09` | CI run 43596432866, all five jobs | success; `Windows App` `PASS (139 checks)`; the crop box fit/resize/move/clamp arithmetic is tested in photo coordinates; merged as `cf3acf9` (PR #33); the overlay drag wiring is not driven by CI |
| 2026-11-14 | `249f4c1` | CI run 43596513201, all five jobs | success; `Windows App` `PASS (133 checks)`; the Swift installer is cached and the job budget raised to 60 minutes (PR #32) |
| 2026-11-14 | `d57aa78` | CI run 43599028784 (post-merge `main`) | all five jobs green |
| 2026-11-14 | `6f65650` | CI run 43598349755, Windows App job | `WINDOWS HOST TESTS: PASS (145 checks)`; a 1600×1067 preview with all nine sliders renders at a median 1187 ms over five runs (1189 1187 1189 1166 1137) and a 16-bit PNG export takes 1594 ms, both under deliberately loose 3 s / 30 s ceilings; forty documents differing by crop, quarter turn, flip, straighten and clarity sign all render, repeat pixel-identically, and never exceed the source area (PR #36) |
| 2026-11-14 | `dd7177f` | CI run 43599860760 (PR #34 head) | five jobs green; `Windows App` `PASS (146 checks)`; a v4 and a v3 project each name all six edits this host cannot render, empty lists and disabled tools name none, and one sticker is enough to warn; the export and batch dialogs ask before writing pixels that lack them, a dialog no CI run drives |
| 2026-11-14 | `dd14310` | CI run 43600764519 (post-merge `main`, PR #34) | all five jobs green |
| 2026-11-14 | `1c3bae1` | CI run 43600876917 (PR #36 head, merged as `3fa6883`) | five jobs green; `Windows App` `PASS (152 checks)`, the merged count; the measurement printed again at median **1056 ms** (1092 1085 1056 1027 1033) and **1368 ms** for the 16-bit export, so the budget is met on a second runner with a different load |
| 2026-11-14 | `0ab9a4d` | Release run 43598113385 (`workflow_dispatch`) | all four build jobs green and the publish job skipped by design; artifacts downloaded and re-verified locally: arm64 and x86_64 DMGs (`hdiutil verify` valid, bundle `app.retouchstudio.mac` 0.0.0-ci, thin per-arch, ad-hoc signature valid and Gatekeeper rejection expected) plus the Windows zip and two MSIs; the run exposed and fixed a `build.sh` fault where a multibyte comma joined the `CONFIG` variable name, and the leftover upgrade MSI that would have shipped as a second installer |
| 2026-11-14 | `07c7713` | CI run 43603560807 (PR #38 head, merged as `b6b72cb`) | five jobs green; `Windows App` `PASS (156 checks)`; a 0.1/0.1/0.8/0.7 crop of a 256x192 photo renders the 205x134 box at (26, 19) pixel for pixel, a flip mirrors each row and a quarter turn reads the clockwise source, against indices written in the test |
| 2026-11-14 | `b6b72cb` | CI run 43604723334 (post-merge `main`, PR #38) | all five jobs green |
| 2026-11-14 | `d233a3d` | CI run 43604785315 (PR #37 head, merged as `32912ba`) | five jobs green; `Windows App` `PASS (156 checks)`; the export dialog's long edge reaches the plan |
| 2026-11-14 | `32912ba` | CI run 43605954063 (post-merge `main`, PR #37) | all five jobs green |
| 2026-11-14 | `1bf843e` | CI run 43606194309 (PR #39 head, merged as `a5e65eb`) | five jobs green; `Windows App` `PASS (169 checks)`; a crop renders the upright frame's left half after a quarter turn in 8 and 16 bits, a turn-then-mirror maps (x, y) to the photo's (y, x), every corner of a 20-degree straighten comes from inside the photo, `CropGeometry.Rotate`/`Mirror` keep a chosen region through turns and a mirror, and the 16:9 preset on a quarter-turned 4:3 photo is full width |
| 2026-11-14 | `a5e65eb` | CI run 43607538778 (post-merge `main`, PR #39) | all five jobs green |
| 2026-11-14 | `60513b8` | CI run 43610920612 (PR #41 head, merged as `4422df3`) | five jobs green; `Windows App` `PASS (169 checks)`; the smoke step prints each copy's time to first window — published **895 ms**, extracted **762 ms**, installed **2094 ms**, upgraded **2080 ms** — and the perf lines read median 1285 ms preview and 1622 ms 16-bit export |
| 2026-11-14 | `4422df3` | CI run 43612107743 (post-merge `main`, PR #41) | all five jobs green |
| 2026-11-14 | `863f528` | CI run 43612284616 (PR #42 head) | five jobs green; `Windows App` `PASS (171 checks)`; the freeform overlay now draws thirds guides, slides from inside and reads the frame's pixel size, and the compare key peeks at a pre-rendered untouched photo; the overlay's drag wiring is still not driven by CI |
| 2026-11-14 | `11f670c` | CI run 43611687120 (PR #44 head, merged as `2c0d1fa`) | five jobs green; `Windows App` `PASS (172 checks)`; histogram bins are checked against a four-pixel fixture (black, white, red, black) in 64 and 4 bins and an empty buffer yields no polylines |
| 2026-11-14 | `2c0d1fa` | CI run 43614356967 (post-merge `main`, PR #44) | all five jobs green |
| 2026-11-14 | `0e0be3d` | CI run 43613038894 (PR #44 head) | five jobs green; `Windows App` `PASS (172 checks)`; start-up printed 907 / 1649 / 662 / 764 ms, preview median 1222 ms, 16-bit export 1606 ms |
| 2026-11-14 | `de269d8` | CI run 43615178242 (PR #42 head, merged as `53e1c36`) | five jobs green; `Windows App` `PASS (174 checks)`; the histogram, compare and overlay features ride together on top of `main`; start-up printed 896 / 1097 / 4395 / 2751 ms, preview median 1070 ms, 16-bit export 1375 ms |
| 2026-11-14 | `53e1c36` | CI run 43616466216 (post-merge `main`, PR #42) | all five jobs green on the merged tree |
| 2026-11-14 | `6a80ba1` | CI run 43612517678 (PR #45 head) | five jobs green; `Windows App` `PASS (170 checks)`; `stress heap growth -0.0 MB over twenty preview renders` after a full collection on both sides, gated at 150 MB; preview median 1073 ms (1082 1073 1083 1041 1019), 16-bit export 1364 ms |
| 2026-11-14 | `e43412b` | CI run 43618132157 (PR #47 head) | five jobs green; `Windows App` `PASS (184 checks)`; the per-pixel adjustment pass now runs one row per worker, and the same preview measured a median **721 ms** (721 699 710 803 804) with the 16-bit export at 1189 ms and every repeat-render byte check still passing; start-up 800 / 1103 / 1414 / 993 ms |
| 2026-11-14 | `e940271` | CI run 43618192192 (post-merge `main`, PR #45) | all five jobs green on the merged tree |
| 2026-11-14 | `3e4b517` | CI run 43618240754 (PR #46 head, merged as `03748fe`) | five jobs green; `Windows App` `PASS (184 checks)`; zoom, pan and the before/after split ride together with the macOS limits (fit–4×, anchored, clamped, 45% split); start-up 752 / 892 / 1554 / 887 ms, preview median 1041 ms |
| 2026-11-14 | `49a028d` | CI run 43619500646 (PR #47 head, merged as `f58b336`) | five jobs green; `Windows App` `PASS (184 checks)`; the run that gated the #47 merge |
| 2026-11-14 | `f58b336` | CI run 43620792640 (post-merge `main`, PR #47) | all five jobs green on the merged tree |
| 2026-11-14 | `e4bc466` | CI run 43620925118 (PR #48 head, merged as `4a034cd`) | five jobs green after `main` was merged into the branch; the run that gated the #48 merge |
| 2026-11-14 | `4a034cd` | CI run 43622071155 (post-merge `main`, PR #48) | all five jobs green on the merged tree; `Windows StudioCore` and `Windows App` now required contexts |
| 2026-11-14 | `675ae0a` | CI run 43623366599 (PR #49 head, merged as `be9a46d`) | five jobs green; the first merge gated by all five required contexts, Windows included; no post-merge `main` matrix was created, as designed |
| 2026-11-14 | `78f8cc5` | CI run 43631106819 (`workflow_dispatch` on `develop`) | five jobs green; `WINDOWS HOST TESTS: PASS (253 checks)`; the candidate recovery store proves lift, restore, discard, quarantine and injected write/remove failures, and a no-op export is pixel-identical because the decoder recognises its own sRGB profile |
| 2026-11-14 | `91dde65` | CI run 43632188008 (PR #54 head, merged as `4e31596`) | five jobs green on the exact head; `Windows App` reports `PASS (253 checks)`; the run that gated the #54 merge. The tree is the one the merge commit holds, so no post-merge `main` matrix was created |
| 2026-11-14 | `bb06e28` | CI run 43647604771 (`workflow_dispatch` on `windows/ui-automation`, merged into `develop` as `7af20f2`) | five jobs green; `WINDOWS HOST TESTS: PASS (258 checks)` plus two UI-automation passes. Golden path: the window is seen, Open Photo's dialog opens the photo, the Exposure slider moves through UIA, zoom reaches 150%, Export's dialog opens, the path is typed into the file-name edit as keystrokes and committed with Enter, and a 42609-byte 512×512 JPEG is decoded back. Recovery path: the seeded unsaved copy raises the prompt, the restored document keeps the unsaved Exposure value, and the app closes cleanly |
| 2026-11-14 | `88dc743` | CI run 43651063832 (`workflow_dispatch` on `windows/guard-coverage`, merged into `develop` as `092206f`) | five jobs green; `WINDOWS HOST TESTS: PASS (263 checks)` and both UI-automation passes; the guard on export names the macOS-only adjustment groups the host cannot draw (a full v4/v3 project names eight, four of them adjustment groups) and stays silent for the nine renderable sliders, an empty background blend amount and the auto-retouch settings |
| 2026-11-14 | `c80a8c1` | CI run 43653664500 (`workflow_dispatch` on `windows/guard-ui`, merged into `develop` as `7af37cf`) | five jobs green; `WINDOWS HOST TESTS: PASS (263 checks)` and three UI-automation passes. The guard path seeds a v4 project with `smooth` 30 through the codec, opens it through the Open Project dialog, sees Export name the skin retouching, answers No, and proves no file was written before closing cleanly |
| 2026-11-14 | `39e3cb0` | CI run 43654765580 (`workflow_dispatch` on `windows/project-ui`) | five jobs green; `WINDOWS HOST TESTS: PASS (263 checks)` and four UI-automation passes; Save Project writes 2801 bytes through its dialog, the title loses its unsaved marker, and the Undo button returns Exposure to 0 |
| 2026-11-15 | `7d3a89b` | CI run 43655814761 (`workflow_dispatch` on `windows/batch-ui`, merged into `develop` as `5cd65a1`) | five jobs green; `WINDOWS HOST TESTS: PASS (263 checks)` and five UI-automation passes; Batch Export takes a photo through its picker and a folder through the folder picker, then writes a 48603-byte 512×512 JPEG that decodes back |
| 2026-11-15 | `6e09cc7` | CI run 43658018867 (`workflow_dispatch` on `windows/reopen-ui`, merged into `develop` as `65b672f`) | five jobs green; `WINDOWS HOST TESTS: PASS (263 checks)` and six UI-automation passes; the Redo button reapplies Exposure 40, Save Project writes again through the known path, and a second process opens the saved project through its dialog with Exposure still at 40 |
| 2026-11-15 | `15d89fe` | CI run 43659238621 (`workflow_dispatch` on `windows/sliders-ui`, merged into `develop` as `83900a9`) | five jobs green; `WINDOWS HOST TESTS: PASS (263 checks)` and six UI-automation passes; every global slider — exposure, contrast, blacks, whites, saturation, vibrance, warmth, clarity, vignette — takes its value through UIA before the export is written |
| 2026-11-15 | `00a48d6` | CI run 43660568463 (`workflow_dispatch` on `develop`) | five jobs green; `WINDOWS HOST TESTS: PASS (263 checks)` and five UI-automation passes. Reconciles the two branches: the three commits `main` held that `develop` did not (`4e31596`, `792aac9`, `df289cf`) are merge commits whose net diff against `94376fc` is empty, and merging `origin/main` (`df289cf`) into `develop` (`63fdbd3`) produced a merge whose tree is identical to the pre-merge develop tree, so no content, test or check changed |
| 2026-11-15 | `04dac17` | CI run 43663201459 (`workflow_dispatch` on `windows/iptc-carry`) | five jobs green; `WINDOWS HOST TESTS: PASS (268 checks)` and five UI-automation passes. A JPEG whose APP13 block carries a Photoshop IPTC resource (8BIM 0x0404) exports that resource byte for byte, other 8BIM resources in the same block are not carried, stripping and a PNG export carry none, and a resource declaring more data than the block holds is skipped instead of read out of bounds. |
| 2026-11-15 | `431783b` | CI run 43671478242 (`workflow_dispatch` on `windows/exif-compose`) | five jobs green; `WINDOWS HOST TESTS: PASS (283 checks)` and five UI-automation passes. A source with no EXIF block to splice (a TIFF photo) exports a composed canonical EXIF block naming make, model, capture time, exposure, aperture, ISO, flash, focal length, white balance and lens, at the written resolution and upright; the block and the spliced JPEG are gated through the parser, WIC reads back date, exposure, aperture and lens, and macOS ImageIO read the composed bytes in full (GPS 35°41′12″N 51°25′3″E, date, lens, model) when the block was extracted from the run log. WIC's WinRT surface reports `System.GPS.Latitude` absent for every JPEG, including a control file macOS ImageIO wrote with a GPS IFD, so GPS is printed rather than asserted. |
| 2026-11-15 | `17ed293` | CI run 43681175327 (`workflow_dispatch` on `windows/crop-ui`, merged into `develop` as `2b56992`) | five jobs green; `WINDOWS HOST TESTS: PASS (283 checks)` and seven UI-automation passes. The bottom-right crop corner is chosen only once a UIA hit test at its centre returns the handle, then dragged with injected pointer input from 512×512 to 449×472; Apply crop commits it and the exported JPEG decodes at 449×472. The compare toggle is clicked with the pointer (its TogglePattern flips IsChecked without raising Click, so a state flip left the overlay collapsed), the divider is dragged 80 px right and back within 6 px, and turning Compare off removes it. The published Windows host cannot shrink below the runner's 1024-pixel desktop, so the harness maximizes the window and aims at the visible part of a control. |
| 2026-11-15 | `26c59be` | CI run 43685429036 (`pull_request` on `develop`, PR #57; merge of `windows/face-identity`) | five jobs green; `WINDOWS HOST TESTS: PASS (283 checks)` and seven UI-automation passes. The selected face follows its person across a crop: detection boxes are mapped into the original photo's normalised bottom-left frame (crop window first, then the orientation's inverted map), matched one-to-one at IoU ≥ 0.5, an absent face's box is remembered, and the selection index is re-derived after re-detection; when no match comes back the selection clears instead of pointing at another person. The identity checks live in the macOS Model suite (`testFaceSelectionFollowsIdentity`, cases a–d) and no schema, wire or ABI form changed. |
| 2026-11-15 | `0c88498` | CI run 43696215085 (`workflow_dispatch` on `windows/zoom-pan-ui`, merged into `develop` as `ca637ee`) | five jobs green; `WINDOWS HOST TESTS: PASS (283 checks)` and eleven UI-automation passes. Pointer zoom takes the dock from Fit to 150% and the canvas changes with it; a 70-pixel drag pans the canvas without touching the zoom; Fit returns the exact opening view (sampled screen pixels differ by less than 0.2%). A batch of 64 sources reports progress (`Exported 9 of 64…`), Cancel lands between files and the verdict reads `Export cancelled after 10 of 64 photos.`, with the destination holding exactly the ten written files. A corrupt photo opens nothing and reports `The photo could not be opened`; an export onto a destination another process holds reports `The photo could not be exported` and leaves the file untouched. Answering No to the launch prompt leaves an empty editor and a relaunch offers nothing to recover. The shell picker's folder is entered with an injected Return (a posted Enter never moves the view) and its virtualised list is taken with one click and Ctrl+A. |
| 2026-11-15 | `deac78c` | Release workflow and version sources (`windows/release-gate`, merged into `develop`) | A `v*` tag no longer skips its Release when `windows-app` is skipped: the `release` job uses `always()` with explicit `needs` results (`success` for both macOS jobs and `windows-core`, `success` or `skipped` for `windows-app`) and `!cancelled()`. `-PackageVersion` now defaults to `Directory.Build.props`'s `Version` and stamps `dotnet publish` with `-p:Version`, so the binary, the zip and the MSI share one version. `Tools/check-versions.sh` asserts Info.plist, props and (in the release job) the tag agree; CI runs the untagged form. NOT VERIFIED by CI: the tag-only paths cannot run without creating a tag, and the PowerShell default is statically reviewed. |
| 2026-11-15 | `89c9683` | CI run 43712286626 (`workflow_dispatch` on `windows/drop-open-test`), Windows App job | five jobs green; the drop mode passes: a helper WPF window (24×24, covering 264,360 at 96 dpi) takes the press, its pressed-button move starts `DragDrop.DoDragDrop`, OLE ends the drag on the injected button-up over the canvas with `DROPEFFECT_COPY`, the dropped photo opens (`F01_portrait_srgb_8.png — Retouch Studio`) and the export decodes at 512×512; `UI HOST TESTS: PASS`. The mode runs from `Tools/build-windows.ps1` on `windows-2025`; the input is injected, not a physical mouse, and no drag-out is covered |
| 2026-11-15 | `ac75eb4` | CI run 43733372210 (`workflow_dispatch` on `reliability/completion`) | five jobs green; `WINDOWS HOST TESTS: PASS (368 checks)` and twelve UI-automation passes, including the failure mode that now opens a corrupt project, saves onto a held file and exports onto a held file — each reports a message, leaves the open photo in place and the held bytes untouched; `StudioCore: 287 checks passed`, `ABI TESTS: PASS (104 checks)`, engine, model and runtime PASS. Reliability completion: a cancel inside an 8-bit or 16-bit write returns `OperationCanceledException` after the encoder, deletes the temp and leaves an existing destination byte-for-byte; a cancel before the call never reaches the codec and one after decode never invokes it; a successful export replaces an existing destination through a sibling temp and leaves none; a held destination or a folder refuses and leaves it untouched; the sweep removes only the exact sibling names older than a day (32 hex on Windows, a dashed UUID or 32 hex on macOS, the Windows metadata tail included) and keeps a fresh sibling, a same-basename neighbour, a dotless name and a plain user file; a save over a held project or onto a directory leaves the earlier project and the dirty flag intact and a retry succeeds; a working slot that cannot be lifted is offered as a candidate and never overwritten by an autosave; a single export and a batch refuse to overlap. macOS: a commit-point cancel publishes nothing and keeps an existing destination, an unwritable folder reports failure, and the stale sweep touches only the exact temp names. The write, remove and lift failures are injected, the encode is not interrupted mid-encode, and the UI Cancel button is not clicked |
| 2026-11-15 | `089a413` | CI run 43736047883 (`workflow_dispatch` on `reliability/completion`) | five jobs green; `WINDOWS HOST TESTS: PASS (370 checks)` and twelve UI-automation passes; `StudioCore: 287 checks passed`, `ABI TESTS: PASS (104 checks)`, engine, model and runtime PASS. Continues `ac75eb4` with the recovery fix: `Restore` clears the working-slot lock to write the stuck candidate, and a write that fails re-locks the slot, so the next autosave cannot replace the only unresolved copy; two checks prove the failed restore reports failure and leaves the slot locked with the old bytes. |
| 2026-11-16 | `5fec82d` | CI run 43758837302 (`workflow_dispatch` on `reliability/shutdown`) | five jobs green; `WINDOWS HOST TESTS: PASS (396 checks)` and fourteen UI-automation passes. A critical defect is closed: opening any 16-bit photo whose size exceeds the preview panel threw `IndexOutOfRangeException`, because the two 16-bit resamplers passed a byte offset to a sample-indexed `Sample` (`59b4287`); seven new checks drive resize down and up, a straighten and a real 16-bit straighten export. The Cancel Export button is now clicked on a 4000×3000 16-bit photo — disabled while idle, enabled once the export runs, `Export cancelled.` after the click, no destination and no temp sibling. Closing the window mid-export asks the unsaved-work question first; Yes cancels, unwinds and exits 0 with no destination and no temp, No would leave both the window and the export untouched. An export into a folder denied by a real ACE (`icacls /deny`) refuses with the OS exception (`714b142`). `StudioCore: 288 checks passed` on both hosts, `ABI TESTS: PASS (104 checks)` on both, engine/model/runtime-process/runtime-v2 PASS, `R1 conformance: PASS`, portability check PASS. Still not exercised: a full disk, an interrupted codec encode, a real logoff/shutdown, and a process killed between temp write and replace. |

That run is the Windows leg of PR #15: all five jobs green on the exact head
commit `d0673d8`, including the macOS Integration and Platform-neutral
Conformance gates. The unknown-key check is proved on the save *after* a reopen,
because the C ABI returns the typed record and carries unknown top-level keys in
the write context (`Sources/StudioCoreABI/ProjectABI.swift`).

## 6. Blockers

| Blocker | Affects | Needed |
|---|---|---|
| No Apple Developer Program membership / Developer ID | notarization, warning-free macOS distribution | owner-provided certificate and notarytool profile |
| No official protocol-v2 AI runtime package | AI install, model download, inference | approved package with URL, size and SHA256 |
| Model weights not in the repository | AI feature verification | owner-approved download |
| Worker source lives outside this repository | helper builds from a fresh clone | keep the external checkout or publish the source |
| No physical Windows machine | interactive Windows verification | CI-only evidence remains the standard |
| No approved face landmark model | W3 on Windows | owner-approved, distributable model and weights |
| WIC exposes no XMP/IPTC write path | metadata parity | a separate XMP packet writer, if the owner wants it |
| WinRT metadata writer drops most EXIF keys | metadata parity | an EXIF rewrite outside WIC, if the owner wants it |
| No HEIF decoder on `windows-2025` | HEIC read on CI | install the HEIF extension or accept the measured gap |
| Windows output is always sRGB, with wide-gamut colours clipped at decode | ICC preservation and wide-gamut rendering | carry the source profile into the render and write, a scoped project of its own |
| Branch protection on `main` required only `StudioCore Boundary`, `Platform-neutral Conformance` and `macOS Integration` | a Windows regression could merge while `Windows App` or `Windows StudioCore` was red or still running | RESOLVED 2026-11-14: all five contexts are required, strict and admin-enforced; read back from the protection API after the change, recorded in `CI_GATES.md` |
| The golden corpus may not be regenerated without owner approval | pixel-level straighten/crop agreement between hosts | owner-approved fixture and reference images added to `Tests/Corpus`, so a Windows straighten can be compared to the macOS render rather than to the shared formulas |

## 7. Next actions

1. W4 remaining: ICC preservation on write, wide-gamut rendering and HEIC
   read on CI (no decoder). The decode now converts the source profile to sRGB
   and is proven against ColorSync; a 16-bit source previews at 16-bit
   precision. The vignette (MAE 0.47) and clarity (MAE 0.06) now follow measured
   Core Image behaviour in both depths. None of the remaining items is claimed
   until tested.
2. W3 on Windows is BLOCKED on an approved, distributable landmark model.
   The in-box detector gives boxes only, which cannot drive masks.
3. W5: only after an approved runtime package exists.
4. W6: the Windows MSI exists and CI proves install, start, in-place upgrade
   and uninstall; what remains is an updater, which needs a signed feed first.
5. Notarization stays BLOCKED until credentials exist; never simulate it.
6. Reliability completion (stage-boundary cancel, atomic publish through a
   sibling temp, stale-temp sweep, open/save and recovery failure paths) is
   green on `reliability/completion` at `089a413` (run 43736047883, 370 host
   checks). It lands only through its integration PR; no tag or release
   follows from it.

## 8. Execution rules (owner directive, 2026-11-14)

These govern how this plan is carried out; they supersede any habit of idling
on CI.

1. CI never blocks the workstream. While a run is in flight, the next
   independent task starts; status checks are quick reads (30–60 s), never
   multi-minute sleeps.
2. Documentation rides in the active workstream. No documentation-only pull
   requests are opened just to record a merge; the record is updated in the
   workstream's own changes before its final validation run.
3. No CI run is started for documentation-only or intermediate commits when an
   existing run already validates the change. CI is the hard gate at the merge
   boundary, and required checks are never bypassed.
4. A prioritized queue of independent tasks is kept; when a task waits on an
   external process, the queue moves.
5. Slow jobs are fixed, not endured: the Windows Swift toolchain download now
   runs with the setup action's cache enabled and the app job has a 60-minute
   budget, after one run was cancelled at the old 45-minute timeout during
   installation.
6. Green checks are a checkpoint, not a stopping point; implementation
   continues automatically.
7. Work is delivered as workstream batches: one PR per coherent, reviewable
   milestone, carrying its implementation, tests and status updates. A PR is
   not opened for a single commit, a small fix, or merge bookkeeping.
8. The full five-job matrix runs once per merge candidate; intermediate commits
   are validated with focused local suites. Post-merge matrices on `main` were
   removed on 2026-11-14 because the strict gate already validates the merge
   commit's exact tree (see `CI_GATES.md`, "Post-merge runs and CI cadence").
9. All five checks are required, including `Windows StudioCore` and
   `Windows App`. A red or missing Windows check blocks the merge candidate;
   no check is ever bypassed, skipped or weakened.

## 9. Current product direction / user steering

**Product Owner:** the owner; the Lead owns technical execution and routine
engineering decisions. The authoritative direction is
[`ORIGINAL_MASTER_PLAN.md`](ORIGINAL_MASTER_PLAN.md) (v4, received
2026-11-14), and later owner instructions take precedence over it.

- **Current direction:** continue autonomous execution under the v4
  priorities, with workstream batching instead of micro-PRs. The owner has not
  paused any workstream.
- **Applied 2026-11-14:** all five checks required on `main`; duplicate
  post-merge matrices removed; status record reconciled with the #47 and #48
  merges; the missing plan/audit/acceptance documents created as one batch.
- **Preserved:** the local-only branch `windows/memory-perf` (`3e00182`,
  working-set and peak-memory instrumentation) is deliberately unpushed; its
  integration waits for a workstream decision.
- **Next milestone:** W4 on Windows — the remaining metadata, colour and
  format work (plan §4 and the final directive).
- **Decisions recorded, not blocking:** wide-gamut/ICC preservation on write is
  a scoped project of its own; HEIC read waits for a decoder on the CI image or
  stays a documented gap; the Windows face-landmark backend is a measured Lead
  decision under plan §5; notarization stays BLOCKED on Apple credentials.
- **Excluded unless the owner authorizes:** a public production release, paid
  services or certificates, and any Linux product build.
