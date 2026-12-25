# Retouch Studio 2.0.0 — owner manual-acceptance session pack (G-ACC)

> **HONESTY RULE — read this first.**
> A step is **PASS** only if you saw the stated result with your own eyes in the running app.
> Anything else is **NOT RUN**. "It should work", "the code says so" and "CI is green" are not PASS.
> This document is a **blank form**. It asserts no result, contains no verdict and states no
> readiness opinion. Every evidence cell below is empty on purpose and stays empty until you fill it.
> When you finish, the filled form is the evidence; this file un-filled proves nothing.
> A fourth mark exists and is not a dodge: **N/A** means the precondition cannot exist in the build under test,
> so the row is unscoreable rather than untried. §0b lists which rows are N/A for the accepted light artefact,
> and says why PASS, FAIL and NOT RUN would each be a lie in those cells.

---

## 0. What is being accepted, and how to confirm you are testing the right build

**Scope of this session:** the macOS arm64 `2.0.0` release-candidate bundle only — the light
editor, its optional local AI helper path, and the bilingual shell. The Windows host is explicitly
out of scope for this session (§13).

**Build identity — check before anything else.** The version string shown in the app comes from the
bundle's `Info.plist`, which `build.sh` stamps from environment variables:

| Fact | Where it is defined | How to read it |
|---|---|---|
| Version + build displayed by the app | `Resources/Info.plist:21-24` (`CFBundleShortVersionString`, `CFBundleVersion`) → rendered as `DeveloperProfile.versionLine` = `"version (build)"` (`Sources/RetouchStudio/Models/DeveloperProfile.swift:19-21`) | In-app: menu **Retouch Studio → About Retouch Studio**, or **Settings (⌘,) → DEVELOPER → Version** (`Sources/RetouchStudio/Views/SettingsView.swift:261`). |
| How the RC gets its number | `build.sh:110-117` writes `RETOUCH_VERSION` / `RETOUCH_BUILD` into the plist via PlistBuddy | `./Tools/check-versions.sh 2.0.0` must agree with the tag (ledger §3 G-VER). |
| The DMG under test | `Tools/make-dmg.sh:11-18,27-31` names it `RetouchStudio-<version>-<arch>.dmg` and writes `<name>.dmg.sha256` (`:31`) *(Dated correction 2026-11-28, measured in this branch's own tree, which is `fd2ce021` after PR #140 merged: the naming block is still `:11-18`, the output paths are defined at `:26-32`, and `<name>.dmg.sha256` is now written at `:71` as the portable basename-only line `<64hex>  <basename>`, with the absolute-path record moved to the `*.sha256.abs` companion at `:72`; the cited `27-31`/`:31` described the pre-#140 script whose sidecar carried the absolute path. Consequence for the right-hand column: its verify command is true at this head, and would NOT have succeeded on a downloaded pre-#140 sidecar. The compute-then-write reordering that moves the two writes to `:90-91` exists only on the unmerged draft PR #142 head `82b3b09` and is not part of this tree. **Dated addendum 2026-11-28, measured in this clone:** that draft branch is `sec-hygiene-shell-digest` and its tip has since moved one commit forward to `fb4c63d` (`test(tools): close gate-mirror vacuity, SKIP-promise, and status-propagation gaps`); `git merge-base --is-ancestor 82b3b09 fb4c63d` is true, `git diff --stat 82b3b09 fb4c63d` touches only `Tools/test-make-dmg.sh` (+117/−39) so `Tools/make-dmg.sh` is byte-identical between them, and `fb4c63d` is likewise not an ancestor of `fd2ce021`. Therefore the `:90-91` citation above is still exact at the current tip and its conclusion is unchanged — only the head SHA named above is now historical.)* *(Round-5 NIT-6 correction, dated 2026-11-29, measured in this clone at head `359072b556ccbe2413293eeeab0faa0227910416`, log `/private/tmp/rs-231-logs/r5-23-nit6-authorship.log`. Two statements above are wrong here. **(1) Authorship.** The compute-then-write reordering was authored by `cab2af7305257bead4071867a03a461810e1d098` — `chore(packaging): compute both DMG checksum records before writing either`, parent `fd2ce021`, `git show --stat` = `.gitignore` +4 and `Tools/make-dmg.sh` +27/−4 — not by `82b3b09`. `git log --format='%h %ad %s' --date=short fd2ce021..fb4c63d` gives the chain `cab2af7 → 99b321b → 82b3b09 → fb4c63d`, and those last three each touch only `Tools/test-make-dmg.sh` (+261/−32, +109/−22, +117/−39). `git log --format='%h %s' -L 88,91:Tools/make-dmg.sh` names `cab2af7` as the commit that last moved those write lines, and `git log -1 -- Tools/make-dmg.sh` is `cab2af7`. **(2) "not part of this tree".** On this branch it *is* part of the tree: `git merge-base --is-ancestor fb4c63d HEAD` returned 0 (the integration commit `dc13655` merged the draft branch into this remediation line), and `git rev-parse HEAD:Tools/make-dmg.sh` is `1580dae374abf0e1d74e89a8163eb1380085e341`, byte-identical to `cab2af7:Tools/make-dmg.sh` and `fb4c63d:Tools/make-dmg.sh`, whereas `fd2ce021:Tools/make-dmg.sh` is `f97dab551cda44805e35155a876dd15c0b0ef1c5`. Still true: the branch is unmerged upstream — `git merge-base --is-ancestor fb4c63d fd2ce021` returned 1, so PR #142 has not reached `main`. **Consequence for the numbering in this row.** This tree's `Tools/make-dmg.sh` is 96 lines, not the 77 of `fd2ce021`: the naming block is `:11-18` and the output paths `:26-34` (`SIDECAR` at `:30`, `SIDECAR_ABS` at `:34`), the portable record is written at `:90` and the absolute companion at `:91`, and `:71-:72` are comment lines here. So the `:71`/`:72` figures from the 2026-11-28 correction are exact at `fd2ce021` only, the `:90-91` citation is exact at this head, and the phrase "this branch's own tree, which is `fd2ce021`" describes `main`/`develop` rather than this head. The right-hand column's verify command is nonetheless true here, because `:90` writes exactly the portable basename-only record it expects; the pre-`#140` conclusion is unchanged.)* *(R200-T6 dated correction 2026-12-05, measured in this tree: this document now lives on `develop` `f538fc092aafc5e1b77b9d2f6fbf15d93e29fa15`, whose `Tools/make-dmg.sh` IS the NIT-6 blob `1580dae374abf0e1d74e89a8163eb1380085e341` (96 lines) — PR #140's portable-sidecar work reached `develop` through the #149/#150 integrations, while `main` `fd2ce021` still holds `f97dab551cda44805e35155a876dd15c0b0ef1c5` (77 lines). So on `develop` the portable record is written at `:90` and the `.abs` companion at `:91` (path defs `:26-34`: `SIDECAR` `:30`, `SIDECAR_ABS` `:34`; naming block `:11-18` still exact), and `:31` plus `:71-72` are comment lines there; the `:71`/`:72` write anchors are exact only at `main`, and the original `:27-31`/`:31` citation is exact at neither branch today. Rule for this row going forward: name the branch — `develop` -> `:90`/`:91`, `main` -> `:71`/`:72` — before following any sidecar anchor.)* — so the version part is `2.0.0` on a tag build and `0.0.0-ci` on a pre-publication candidate (§0) | Verify the sidecar **before mounting**, against whichever name you actually hold: `cd <the folder the dmg is in> && shasum -a 256 -c "RetouchStudio-<version>-arm64.dmg.sha256"`. It must print `…: OK`; anything else means **stop** (§2, row 2.0). |
| Getting a mountable DMG out of an Actions artefact | A workflow artefact is a **zip**: `release.yml` uploads the `macos-arm64` name, and GitHub repacks it. Either button **Download artifact** in the run page, or `gh run download <run-id> --repo iR0ham/RetouchStudio --name macos-arm64 -D <folder>` | Unzip/`-D` into a folder and you get the `.dmg` **and** its `.dmg.sha256` sidecar together; verify the sidecar, then mount the `.dmg` (`hdiutil attach -readonly -nobrowse <name>.dmg`, `hdiutil detach` when done). Do not mount anything inside `.zip` form, and do not treat the zip's own hash as the DMG's. |

**Write the identity here before starting:** version `(build)` observed in About: `__________` ·
DMG sha-256 match: `__________`.

**Note on the source default, corrected 2026-11-23.** `Resources/Info.plist` carries `2.0.0` / build `2`
in the source, but **no CI build has ever shipped that pair, and none will.** `release.yml` injects both
values (`:38` and, on the Intel job, `:68`):
`RETOUCH_VERSION="$VERSION" RETOUCH_BUILD="$GITHUB_RUN_NUMBER" ./build.sh release`, where `VERSION` is
the tag minus `v` on a tag run and hard-coded `0.0.0-ci` otherwise (`:33-37`). Only the bundle copy is
rewritten — `build.sh:105` copies `Resources/Info.plist` into the `.app`, then `:109` points `PLIST` at
that copy and `:111`/`:114` `Set` the two keys with PlistBuddy — so the committed plist is a fallback a CI
build never shows. And nothing guards the build number: `Tools/check-versions.sh` compares
`CFBundleShortVersionString` against `Windows/Directory.Build.props`' `<Version>` and the tag, and never
reads `CFBundleVersion` at all (ledger §3 G-VER describes the same mechanism).

**Which artefact is this session allowed to run against?** Two cases, and conflating them would invalidate
every row below, so pick one and write it in the identity line:

- **Tag build** — only possible after the owner tags `v2.0.0` and publishes (ledger D7 reserves it). About
  must then read `2.0.0 (<that run's number>)`, the image must be `RetouchStudio-2.0.0-<arch>.dmg`, and it
  must answer `shasum -a 256 -c "RetouchStudio-2.0.0-arm64.dmg.sha256"`. Anything else means you are not
  holding the artefact you think you are: **stop**.
- **Pre-publication candidate** — what actually exists as of 2026-11-23. The packages come from a
  `workflow_dispatch` run of the `Release` workflow, so they are named
  `RetouchStudio-0.0.0-ci-<arch>.dmg` and the bundle's `Info.plist` carries
  `CFBundleShortVersionString = 0.0.0-ci` with `CFBundleVersion` equal to the run number — that pair was read
  directly out of the arm64 image of run `45197302277` (ledger Addendum S.12.10), so **if you are holding that
  run's image** About reads `0.0.0-ci (5)`. Any later `Release` dispatch carries a higher number. *Corrected
  2026-11-23:* an earlier line here said the counter "is shared with every other workflow run", which is wrong
  and contradicts ledger S.12.3 — `GITHUB_RUN_NUMBER` is **per workflow**, measured (`Release` went 4→5 while
  `CI` was at 510→513 in the same span). The only binding rule is therefore *the number equals the run number
  of the run you downloaded* — do not treat `(5)` as expected if your artefact came from another run.
  **The rendered string itself is still unobserved, because no window has been opened.**
  **That label is correct for an unpublished candidate, not a defect** — do not stop the session over it;
  record the exact pair and the run number, and quote the run number in every FAIL block (§15). Two honest
  consequences: the download comes from the *Actions run* page rather than a release page, and a GitHub
  artefact is a zip round-trip that may not preserve `com.apple.quarantine`, so §1's Gatekeeper outcome
  taken from that path is **indicative only** — a truthful §1 verdict needs the published image. The
  readiness ledger's Addenda S.11 and S.12 record which run was built and which head it used.

**Before you start, confirm the source agrees:** `./Tools/check-versions.sh 2.0.0` must pass. It cannot
tell you the build number, and it never will — that is the owner's open "build stamping" decision, not a
gap in this checklist.

### Prerequisites (all must be true before minute 1)

1. The RC DMG was downloaded fresh over HTTPS — from the release page for a tag build, or from the
   `Release` workflow run's Artefacts list for a pre-publication candidate (§0) — into a normal browser
   download folder, **not** copied from a local build directory (a local copy carries no quarantine
   attribute and would make §1 meaningless). If you obtained it from an Actions run, say so in §1's note
   cell, because that zip round-trip weakens the Gatekeeper conclusion.
2. You have: one portrait photo where a face is clearly visible, one large landscape photo with no
   face, and a free folder for exports.
3. You have **72 minutes** of uninterrupted clicking — that is the exact sum of the budget table below,
   re-added by hand on 2026-11-23: `5+5+3+5+4+5+5+8+4+8+6+4+8+2 = 72`. An earlier revision of this line asked
   for "at least 75 minutes"; those three extra minutes were a buffer no row justified, so the heading and the
   rows now carry the same measured number and the buffer is stated where it actually belongs — **note-taking
   is what makes a FAIL row usable, and it is not inside the 72.** With the shipped no-helper artefact, 11 of
   those minutes are N/A by construction (§0b and the table's last column), so this session is **61 minutes** of
   clicking. The AI rows that do run assume the network works once.
4. macOS 14 or later on Apple silicon (`Resources/Info.plist` `LSMinimumSystemVersion` = `14.0`; the
   helper is Apple-silicon-only — `aiRuntimeIntelUnavailable` at `Localization.swift:848` in English,
   `PersianL10n.swift:817` in Persian). The shipped build has no helper at all, so an Intel Mac simply has the editor.
5. Note the current state of the helper before you start, because **§9** has two branches (its heading says
   "helper absent vs installed"):
   `ls ~/Library/Application\ Support/RetouchStudio/AI/runtimes` → helper absent / present: `______`.

### Time budget

The last column, added 2026-11-23, scores each section against **the artefact this session will actually
hold** — the light CI-built arm64 DMG with no helper (`release.yml:25`, `AIRuntime.swift:40`). Minutes marked
N/A are not "failed" and not "skipped for convenience": the precondition cannot exist in that build, so the
row is structurally unscoreable and must be recorded as **N/A**, never PASS or FAIL (§15).

| Section | Topic | Min | Runnable with the shipped no-helper RC |
|---|---|---|---|
| 1 | First launch + Gatekeeper | 5 | 5 — indicative only: an Actions artefact is a zip round-trip (§0b) |
| 2 | Build identity + updater honesty | 5 | 5 |
| 3 | Import a photo | 3 | 3 |
| 4 | Non-AI edit + export | 5 | 5 |
| 4b | Canvas toast vs compare chrome (PR #130/#131) | 4 | 4 |
| 5 | Watermark size-percentage path | 5 | 5 |
| 6 | Batch export + cancel | 5 | 5 |
| 7 | Project save → quit → restore + recovery | 8 | 8 |
| 8 | Undo/redo across an AI edit | 4 | 1 — row 8.1 only; **8.2–8.4 N/A** (need a completed AI quick edit) |
| 9 | AI consent sheet + Model Manager states | 8 | 7 — Branch A rows 9.1–9.6; **9.7 N/A** (no helper present) |
| 10 | Upscale a large image + ETA wording | 6 | 2 — **10.4 and 10.5 run** (both are host-side, gated on `AIWorker.isInstalled` at `EditorModel.swift:3383`/`:3393`); 10.1 gives the estimate **string** only; **10.2–10.3 N/A** (need real inference) |
| 11 | Disk-nearly-full behaviour | 4 | 1 — 11B acknowledgment only; **11A N/A** (no runtime download is offered) |
| 12 | Persian locale pass | 8 | 8 |
| 13 | Windows statement (no execution) | 2 | 2 — a statement, not a test (§13) |
| **Total** | *hand-added 2026-11-23* | **72** | **61 runnable · 11 N/A** |

---

## 0b. This session's artefact, fixed 2026-11-23

The owner accepted the documentation tip as the **acceptance** candidate; that acceptance is **not** publication
authorisation, and no tag exists. One specific build was chosen for this session and is named here so that no
other bytes can be mistaken for it.

| Field | Value |
|---|---|
| Built from | `5ce98ec`, the frozen code candidate — code-identical to the accepted tip: `git diff --name-only 5ce98ec..<accepted tip>` returns only the two `Docs/RELEASE_2.0.0_*.md` files (ledger S.13.2 states the rule, so it survives further doc merges) |
| Workflow run | `45197302277` (a `workflow_dispatch` of `Release`, not a tag run) |
| Artefact name | `macos-arm64` (a zip containing the DMG and its `.sha256` sidecar) |
| File | `RetouchStudio-0.0.0-ci-arm64.dmg` |
| Size | **4,531,423 bytes** |
| SHA-256 | `b3711d0ce222aa03bddc41dbbf85c4c18a453431c9944a528c385dfe9d2ed2b4` |
| Bundle stamps | `CFBundleShortVersionString = 0.0.0-ci`, `CFBundleVersion = 5` — read directly from the image (ledger S.12.10), so About must say `0.0.0-ci (5)` |

**Fetch it (reproducible, needs your own GitHub login):**

```
gh run download 45197302277 --repo iR0ham/RetouchStudio --name macos-arm64 -D ~/Downloads/rs-rc
cd ~/Downloads/rs-rc && unzip -o macos-arm64.zip
shasum -a 256 RetouchStudio-0.0.0-ci-arm64.dmg
```

That last line must print `b3711d0c…2ed2b4`, i.e. the digest above, **before** anything is mounted. The sidecar
form `shasum -a 256 -c "RetouchStudio-0.0.0-ci-arm64.dmg.sha256"` must print `: OK`. Any other digest ⇒ stop,
you are not holding the accepted build (§2, row 2.0).

A verified copy is already staged on this Mac at `~/Downloads/rs-rc-0758ad8/RetouchStudio-0.0.0-ci-arm64.dmg`
beside its sidecar; the re-hash and `hdiutil verify` that prove it are recorded in ledger S.14.2. Treat that
directory as convenience, not provenance — it is outside the repository and can be moved or cleaned, so re-derive
from the run above whenever the digest does not answer.

**Two traps on this Mac right now, both real:**

1. A **different** arm64 DMG from a different run exists locally
   (`/private/tmp/rcverify/x14807709194/RetouchStudio-0.0.0-ci-arm64.dmg`, 4,507,771 bytes, SHA-256 beginning
   `9ce472b7`). Same filename, same nominal version, different bytes. Mount only the image whose digest matches
   the row above; the filename alone identifies nothing.
2. Anything under `/private/tmp` is ephemeral and may vanish on reboot. Re-download from the run page rather
   than accepting a stale local copy — and say in §1's note cell which path you used, because a GitHub artefact
   is a zip round-trip that does not reliably carry `com.apple.quarantine`. The locally cached copy of this
   image has **no** quarantine attribute, so a double-click that opens with no prompt at all is an artefact of
   the transport, not a Gatekeeper verdict: §1 stays **indicative only** until the published image is tested
   (§0, prerequisite 1).

**What cannot be scored with this build.** 11 minutes of the plan above are structurally unreachable — §8 rows
8.2–8.4, §9 row 9.7, §10 rows 10.1–10.3 (with the nuance that 10.1's **estimate text** is still visible), §11 row
11A. Mark them **N/A**, never PASS or FAIL. Two corrections
worth knowing before you start, because both were overstated in an earlier summary:

- §10 is **not** wholly unreachable. Rows 10.4 (the 40 MP ceiling text and a dead toggle) and 10.5 (a refusal
  that writes no file) are decided in the host, not the helper: `exportUpscaleAvailable` is pure geometry
  (`ExportPlanner.swift:32-35` → `RenderPolicy.upscaleAvailable`) and the refusal is returned at
  `EditorModel.swift:3383`/`:3393` on `AIWorker.isInstalled`. With no helper you must get
  `exportUpscaleUnavailable` verbatim — "…is not available on this Mac **or in this build**…"
  (`Localization.swift:514-516`) — and **no file on disk**. `exportUpscaleFailed` (`:519-520`) belongs to the
  helper-ran-and-failed class and cannot appear here; scoring row 10.5 against that wording would be unfalsifiable.
- §9's chip rule needs one clarification, added here rather than discovered mid-session: line "if a model you
  know you downloaded says `Not installed` in Branch A, that is a genuine FAIL" applies **only to `.ready`
  rows**. `sam2.1-hiera-tiny` carries `unverifiableReason`, so `statusChip` prints `Not installed`
  (`ModelManagerView.swift:535-538`) even though its weights are on disk here — that pairing is the documented
  expectation (§9's own last paragraph, and §14 row 9). Failing sam2 for it would be a false FAIL.

---

## 1. First launch from the downloaded DMG (ad-hoc signing truthfulness)

**Flow.** Mount the checksummed DMG, drag **Retouch Studio.app** to **Applications** (the image
ships an `Applications` symlink — `Tools/make-dmg.sh:24`), then launch it the way a new user would.

**Click path.** Double-click the app once. Then, whatever Gatekeeper says, follow what our own
release notes instruct: right-click the app → **Open** → confirm.

**Expected observable result.** Ledger §7 records that the published Gatekeeper copy is
**NOT VERIFIED**, and warns that `--noqtn` never applies to the downloaded `.app` itself. So the
test is not "does it open" but "**does the dialog text match what we told users to do**". Write the
dialog wording verbatim into the note cell. If double-click opens the app with no prompt at all,
record that too — it changes what the release notes must say.

| # | Evidence (PASS / FAIL / NOT RUN + note) |
|---|---|
| 1.1 First double-click outcome (quote the dialog) | |
| 1.2 Right-click → Open reaches the editor window | |
| 1.3 Second launch needs no override | |

---

## 2. Build identity and the disabled updater

**Flow.** Confirm the RC number, then confirm the updater cannot install anything and says so.

**Click path.**
1. Menu **Retouch Studio → About Retouch Studio** (`App.swift:210` → `InfoWindows.showAbout()`).
2. In the About window press **Check for Updates** (`Views/InfoViews.swift:211`, the `else` branch of
   `updateSection`; label `updateCheck` at `Localization.swift:909`). *Anchor corrected 2026-11-23:* this step
   first cited `InfoViews.swift:200` / `Localization.swift:878`, which are a `.foregroundStyle` line and the
   unrelated `modelsCapabilityLabel`.
3. Separately: **Settings (⌘,) → DEVELOPER** row **Version** (`SettingsView.swift:242-262`; the row is
   `detailRow(model.s.aboutVersion, DeveloperProfile.versionLine)` at `:261`, and `aboutVersion` = "Version" at
   `Localization.swift:908`).

**Expected observable result.** About and Settings show the **same** version and build, and that pair is
whichever §0 says your artefact must carry — `2.0.0 (<run number>)` from a tag build, or
`0.0.0-ci (<run number>)` from the pre-publication `Release` dispatch. *Corrected 2026-11-23:* this row
formerly demanded `2.0.0 (build)`, which no CI-built candidate can show; a pre-publication image reading
`0.0.0-ci` is the **expected** case per §0, not a FAIL. What still fails the row is an *internal* mismatch
(About ≠ Settings), or a build number that is not the run number of the run you downloaded. Pressing
**Check for Updates** ends in a failure line built from `updateFailed` + `updateFeedMissing`
(`UpdateController.swift:65-70`, `Localization.swift:914-915` — *anchors corrected 2026-11-23*, the earlier
`:883-884` pointed inside `modelsCapabilityLabel`; the quoted sentence itself was right):
`The update check failed: This build has no update feed configured.` No download starts, no
network request appears in Activity Monitor, and no **Install** button ever replaces it. Ledger §3
G-UPD marks the *rendered* panel **NOT VERIFIED** — this step is what closes it.

| # | Evidence |
|---|---|
| 2.0 Sidecar verified before mounting: `shasum -a 256 -c "<name>.dmg.sha256"` printed `OK` for the exact file you mounted (§0) | |
| 2.1 Version/build equals §0's case, and About agrees with Settings | |
| 2.2 Check-for-Updates refuses with the no-feed sentence | |
| 2.3 No update was installed or downloaded | |

---

## 3. Import a photo

**Flow.** Two entry points must both work: the toolbar/menu opener and a Finder drop.

**Click path.**
1. With no photo open: bottom-left card **Open** (`ToolPanel.swift:434-441`, label
   `Localization.swift:24`, help `openHelp` = `Open an image (⌘O)` at `:29`), or menu **File →
   Open Image…** (`App.swift:243`, ⌘O). Choose the portrait.
2. Drag a second photo from Finder onto the canvas area.

**Expected observable result.** The top bar shows the file name and the pixel readout
`W × H px` appears under the face-status chip (`EditorModel.imageInfo`, `EditorModel.swift:3148-3151`).
Face detection reports a count through the status chip; a faceless photo instead shows
`No face found — only the Color & Light tools apply.` (`Localization.swift:219-221`). A browser
drag (no file behind it) is ignored rather than crashing (`EditorView.swift:74-91`).

| # | Evidence |
|---|---|
| 3.1 ⌘O / Open loads the portrait, name + px readout correct | |
| 3.2 Finder drop loads the second photo | |
| 3.3 Face count / no-face message matches the photo | |

---

## 4. Non-AI edit and export

**Flow.** One measured slider, then a full-quality export to disk.

**Click path.**
1. Tool pills in the top bar (`TopBar.swift:53-58`): click **Skin** (shortcut `1`) and raise
   **Skin Smoothing**; or click **Color & Light** (`6`) and move Exposure.
2. Press the chartreuse **Export** pill at the trailing edge of the top bar
   (`TopBar.swift:146-166`, label `Localization.swift:25`), or ⌘E.
3. In the Export sheet: pick **JPEG** from the format row (`EditorView.swift:135-139`, `formatPicker` defined at `:472-500`, titles from
   `Sources/StudioCore/RenderContract.swift:11-16`), set **Quality**, optionally change **Long edge**
   (`Original` / `4096` / `2048` / `1080`, `EditorView.swift:101,166-192`), then press **Save…**
   (`EditorView.swift:273-288`, label `Localization.swift:521`).
4. In the save panel (message `Choose where to save the retouched image`,
   `Localization.swift:1261`) choose the export folder and save.

**Expected observable result.** The status line reads `Rendering full-quality export…`
(`Localization.swift:242`), then `Saved <name>` (`:246`). The file exists, opens in Preview, and
differs from the original. Choosing the **source photo itself** as the destination must refuse with
`That is the photo you are editing. Choose a different name or folder.` (`:248-250`) and leave the
original bytes untouched. Colour expectation is governed by `Docs/OUTPUT_COLOR_POLICY.md`: output is
declared sRGB, macOS JPEG/PNG carry no embedded ICC profile, and wide-gamut colours are clipped —
that is policy, not a defect.

| # | Evidence |
|---|---|
| 4.1 Slider visibly changes the canvas | |
| 4.2 Export writes the file and reports `Saved <name>` | |
| 4.3 Long-edge choice is honoured in the written file's dimensions | |
| 4.4 Exporting onto the source is refused, source intact | |

---

## 4b. The canvas status toast never hides behind the compare chrome *(added 2026-11-23)*

**Why this section exists.** PR #130 (`9edd774`) and PR #131 (`5ce98ec`) moved the status pill so it
reserves the BEFORE/AFTER tags, the divider's grab strip, and the zoom dock as hard obstacles and the photo
as a soft one, and PR #131 gated the hidden measuring twin behind `model.hasImage || model.isBusy`
(`CompareCanvas.swift`, the `.overlay(alignment: .topLeading)` on `statusPill`). **All of that is verified
only headlessly** — `testToastObstaclesMirrorTheDrawnChrome` (`Tests/ModelTests.swift:8111`, called at `:7436`)
sweeps 120 states — 2 canvases × 3 zooms (1/2/4) × 5 pans × 4 split positions — against a transcription of the
view's own arithmetic, and the local run recorded `MODEL TESTS: PASS` with 1252 `✓` / 0 `✗`. *Attribution
corrected 2026-11-23:* that pass count is a figure from that run's log (ledger S.12.2), not something the source
prints, so quote it as history rather than checking it on screen. How
it looks and moves in a real window is still NOT VERIFIED. This section is the only thing that can close
that. The code under test is `ToastPlacement.frame(in:toast:obstacles:)` reached from
`CompareCanvas.statusToast(canvas:)`, and the obstacle set comes from
`ToastObstacles.compareWorkspace(…)` fed by `model.compareEnabled`, `model.comparePosition`,
`model.isPeekingOriginal`, `model.toolOwnsCanvas` and the measured dock.

**Flow.** Keep a status message on screen (any long-running action prints one — an export, an upscale
attempt, a save) and drive the chrome around it. The pill appears only while
`model.hasImage && !model.status.isEmpty && model.status != model.faceStatusText`, so a standing face count
is not a toast; trigger real actions to keep one visible.

**Click path.**
1. **Menu / toolbar Compare** (`Localization.compare` = **Compare**, help text `compareHelp` =
   "Show the before/after comparison (hold Space to see the original)") on the portrait.
2. Drag the divider to its two ends, then start an export so a toast is live while you watch it.
3. Zoom to 4× and pan the photo well off-centre (⌘+/scroll and drag), still with a toast visible.
4. Hold **Space** (peek the original), then release; repeat while compare is on.
5. Enter **Crop** and **Heal** and the AI **Remove object** picker — each sets `model.toolOwnsCanvas`
   (`EditorModel.swift:1422-1425`: `.crop`, `.heal`, `.art`, `.analysis`, or `isAIPicking`) and drops the
   compare reservations. *Corrected 2026-11-23:* an earlier draft of this step said "Crop (⇧⌘X)" and called
   the last control the "mask picker" — neither exists. The real switches are the **top-bar tool pills**
   (`TopBar.swift:52-56`, one per `ToolMode`, labelled by `mode.title`) or their **bare-digit shortcuts**:
   **2** = Heal, **8** = Crop (`EditorModel.swift:1445-1455`, which also accepts Persian digits **۲ / ۸**).
   Digits only reach the tool when the modifiers are empty (`CanvasInteraction.swift:58-59`) and the editor
   window is key with no sheet and no text caret (`:87-92`). **Remove object** is the AI Edit card's own
   option (`Localization.swift:1326`), not a chrome label.
6. Quit back to the empty stage, then press ⌘O and watch the **first** toast that appears after the load.
7. Repeat 2–6 with the shell in Persian (**Retouch Studio → Language → فارسی**), where the tags read
   «قبل» / «بعد» (`PersianL10n.swift:497-498`).

**Expected observable result.** Every word of the pill stays readable and no part of it hides behind another
control: never under the 28 pt divider strip, never behind a tag, never behind the zoom dock, and never
clipped by a tool's own overlay. *Corrected 2026-11-23 — what this section can and cannot falsify:* the
geometry "the pill lies inside the stage" is **not** testable by eye, and here is the exact reason.
`ToastPlacement.fit` clamps `y` into the inset range before it returns (`ToastPlacement.swift:241-242`,
`let lowest = max(inset, canvas.height - inset - height)` then `let y = min(max(y, inset), lowest)`); `x` is not
clamped but *derived* from the free horizontal spans left after the hard obstacles are subtracted
(`:247-256`), and if the row has no usable width at all `fit` returns `nil` (`:245`) so `search` moves on
(`:192-195`). A pill that gets drawn is therefore inside the canvas by construction, and a canvas with no room
draws nothing. So record **overlaps and readability**, not the rectangle: a FAIL needs a named control the
pill sat on top of, or text you could not read. During the Space peek the BEFORE badge keeps its corner and
the pill moves clear of it rather than of the compare chrome it no longer draws. In tool mode the pill may
sit where the compare strip would have been — the reservations are deliberately dropped — but it must not sit
under a tool's own overlay. On the very first toast after a load, the gate at `CompareCanvas.swift:95-97` opens
with `hasImage` while preference propagation lands a render pass later, so exactly one frame is placed from the
deliberate 200 pt default before the measured width arrives (`:88-94`) — that fallback is intended, and it is
**observable**: what you are judging is whether that one frame is legible and clear of chrome. **What to write in the note cell for each row:** which edge or control the pill came
within a few points of, whether any text was unreadable, and whether the pill moved smoothly
(`Motion.snappy`) or jumped.

| # | Evidence |
|---|---|
| 4b.1 Divider at both extremes: pill clear of the strip and both tags | |
| 4b.2 Zoomed and panned off-stage: no control covers the pill and all its text is readable (name the control if it does) | |
| 4b.3 Space peek: badge keeps its corner, pill clears it | |
| 4b.4 Crop (8) / Heal (2) / Remove object: no reservation artifacts, pill readable | |
| 4b.5 First toast after ⌘O: during the one fallback frame, is all its text readable and clear of every named control? PASS = yes (say whether you saw the width snap into place); FAIL = clipped text, or a control you can name under the pill | |
| 4b.6 Persian tags «قبل»/«بعد» never overlap the pill | |
| 4b.7 Motion: the pill animates rather than teleporting between obstacles | |

---

## 5. Watermark and the size-percentage path

**Flow.** Sign an export and prove the two watermark sliders move in the units they claim.

**Click path.** In the Export sheet, turn on the **WATERMARK** switch (`EditorView.swift:404-419`,
section label `Localization.swift:526`). Then: type into the text field (placeholder
`Name or ©`, `:528`), pick one of the six position chips (`Top left` … `Center`, `:534-543`), and
drag **Opacity** (`:529`) and **Size** (`:530`).

**Expected observable result.**
- Opacity spans `0.05…1` in **0.05 steps** and its readout is a whole percent
  (`EditorView.swift:112-113`, `Components.swift:243-262`). The released 1.0.0 defect was a 1-point
  step collapsing this range to 0 and 1 — a mid-range value such as `65%` must be reachable and must
  persist.
- Size spans `1…10` **percent** in 1-step increments with default `3` (`EditorView.swift:115-116`),
  i.e. glyph height as a percentage of the frame, not pixels.
- Hovering a row reveals its reset arrow (`Components.swift:319-327`).
- The note says the mark is drawn on saved copies only
  (`watermarkNote`, `Localization.swift:531-533`): the editor preview stays clean while the exported
  file carries the mark.

| # | Evidence |
|---|---|
| 5.1 Opacity stops at intermediate values (e.g. 65%), not only 0/100 | |
| 5.2 Size reads as a percent in 1…10 and changes glyph size proportionally | |
| 5.3 Position chip lands the mark where it claims | |
| 5.4 Preview clean, exported file watermarked | |

---

## 6. Batch export and cancelling a batch

**Flow.** Start a multi-file batch, stop it partway, then let one finish.

**Click path.** Menu **File → Batch Export…** (⇧⌘E, `App.swift:277-278`, label
`Localization.swift:309`). Two panels open in order: **Choose photos to export** (multi-select,
images only — `EditorModel.swift:3585-3590`) then **Choose a folder for the exported photos**
(`:3592-3597`). The **Batch Export** sheet then shows `N selected` (`EditorView.swift:531`,
`Localization.swift:326`) with two switches — **Healing stamps and stickers** and **Analysis
overlay** (`:329-334`) — and a **Start Export** button (`:335`, `EditorView.swift:556-557`).

**Expected observable result.** While running: a linear progress bar, `Exporting X of Y` style
progress text (`batchProgress`, `Localization.swift:311`) and a percent readout
(`EditorView.swift:583-601`). Press **Cancel** (`EditorView.swift:546` →
`EditorModel.cancelBatchExport()`, `:3616-3621`): the run stops, the sheet switches to the report,
and the status line reads `Batch export cancelled.` (`Localization.swift:324`). Files already
written stay written; no partial file appears for the interrupted one. Starting a second batch while
one runs is impossible — the menu item is disabled (`App.swift:278`). Finishing normally reports
`Batch export finished: …` with saved/skipped/failed counts (`Localization.swift:314-322`).

| # | Evidence |
|---|---|
| 6.1 Both selection panels behave as described | |
| 6.2 Progress advances and per-file output appears | |
| 6.3 Cancel stops cleanly and reports cancellation | |
| 6.4 Re-run without cancel completes and reports counts | |

---

## 7. Project save → quit → restore, including recovery candidates

**Flow.** Save a project, verify round-trip; then separately verify the crash-recovery candidate.

**Click path.**
1. Make edits → menu **File → Save Project** (⌘S, `App.swift:267-268`) — first time it becomes
   **Save Project As…** and a panel titled by `chooseProjectLocation` = `Choose where to save the
   project` opens (`Localization.swift:272`, `EditorModel.swift:3457-3467`). The file is
   `.<retouch>` (`Sources/StudioCore/ProjectDocument.swift:14`).
2. Status should read `Saved project <name>` (`Localization.swift:273`).
3. Quit (⌘Q) and relaunch → **File → Open Project…** (⇧⌘O, `App.swift:246`) → pick the project.
4. Now the recovery branch: open a photo, make an edit, and **do not save**. Quit the app. Because a
   clean quit clears the working copy (`settingsRecoveryNote`: "Cleared as soon as the photo is saved
   or exported", `Localization.swift:624-626`), exercise the real path by forcing a quit — Apple
   menu → **Force Quit**, or kill the process by hand. Relaunch.

**Expected observable result.** Step 3 restores every slider, healing stamp, crop and orientation
and reports `Project restored.` (`Localization.swift:275`). Step 4 raises the modal
**Reopen unsaved work?** with buttons **Restore Edits / Cancel / Discard**
(`Localization.swift:934-942`, built in `EditorModel.recoveryChoice`, `:3100-3130`). **Escape or
closing the alert means Cancel — only the third, destructive button may delete the copy**
(`:3113-3123`). After Restore, the working copy is written and verified before the candidate is
removed (`finishRestore`, `:3058-3077`); if removal fails you get
`The recovered photo is saved, but its old recovery copy could not be removed.`
(`Localization.swift:296-298`) and the candidate is re-offered next launch. If the source photo moved,
the first prompt is **Locate Photo / Cancel / Discard** (`:280`, `missingSourceChoice` `:3083-3091`).
The recovery toggle itself lives in **Settings → RECOVERY** (`SettingsView.swift:213-236`).

| # | Evidence |
|---|---|
| 7.1 Save Project writes the file and reports it | |
| 7.2 Reopen restores all edits | |
| 7.3 Force-quit leaves a candidate; relaunch prompts | |
| 7.4 Escape/Cancel preserves the candidate (re-prompts next launch) | |
| 7.5 Restore Edits replays the work and the prompt does not repeat | |
| 7.6 Missing source offers Locate Photo and relinks | |

---

## 8. Undo / redo across a risky operation

**Flow.** Prove history survives an operation that touches both the mask store and the layer list —
an AI quick edit — not just a slider drag.

**Click path.**
1. Move any slider; wait ~1 s so the debounce commits (`commitAdjustments`, `EditorModel.swift:380-384`).
2. Click the **arrow.uturn.backward** icon in the top bar (`TopBar.swift:23-25`, tooltip
   `Undo (⌘Z)`, `Localization.swift:192`) → the slider returns.
3. Click **arrow.uturn.forward** (`TopBar.swift:26-29`, `Redo (⇧⌘Z)`) → it goes forward again.
4. Now the risky part: in the **AI Edit** card (`ToolPanel.swift:109`, section label
   `Localization.swift:1292`) run one quick edit, then undo it with ⌘Z. Redo with ⇧⌘Z.
5. Cross-check the dedicated control: after an AI edit the card also offers
   **Remove the last AI edit** (`ToolPanel.swift:160-163`, `Localization.swift:1378`), whose doc
   comment states undo can bring it back (`EditorModel.swift:1901-1909`).

**Expected observable result.** `addAIEdit` commits history *before* appending and then refreshes the
toolbar flags explicitly (`EditorModel.swift:1913-1925`), so the undo arrow must be enabled
immediately after an edit finishes — without touching a slider first. Undo removes exactly the last
edit; redo restores it; **Remove the last AI edit** followed by ⌘Z must bring the layer back. During
any running job the arrows go dead and the status says
`Another operation is still running — try again when it finishes.` (`isHistoryBlocked`
`EditorModel.swift:299`; `operationBusy` `Localization.swift:253-255`). Editing after an undo starts
a new branch and drops the old redo chain (`:405-408`).

| # | Evidence |
|---|---|
| 8.1 Slider undo/redo round-trips | |
| 8.2 Undo arrow live immediately after an AI edit — **N/A on this artefact: no helper, so no AI edit can complete (§0b)** | |
| 8.3 Remove-last-AI-edit is itself undoable — **N/A on this artefact, same reason** | |
| 8.4 Arrows disabled during a running job, busy message shown — **N/A on this artefact: no job can run** | |

*Added 2026-11-23:* row 8.1 remains in scope and is the only AI-free part of this section; steps 4 and 5 of the
click path above require a finished quick edit, which the shipped build cannot produce. Record 8.2–8.4 as **N/A**,
not FAIL — the precondition is absent by design (`release.yml:25`), and a FAIL here would be a report about the
packaging decision rather than about the app.

---

## 9. AI consent sheet and Model Manager states — helper absent vs installed

**Entry point (both branches).** **Settings (⌘,) → AI MODELS → Manage Models…**
(`SettingsView.swift:184-207`, section title `settingsModels` = "AI MODELS" at `Localization.swift:641`, button
`settingsModelsManage` at `:645`, sheet opened at `SettingsView.swift:193` → `ModelManagerView` at `:31`). The
sheet header is **AI Models** with the line `Models run on this Mac. Nothing is uploaded, and no model is
downloaded without your approval.` (`ModelManagerView.swift:167-183`; `modelsTitle` `Localization.swift:646`,
`modelsOfflineNote` `:647-649`) and a **Done** chip (`modelsClose`, `:678`, rendered `ModelManagerView.swift:177`).
*Anchors corrected 2026-11-23:* this block earlier cited `:640` / `:641-644` / `:673`, which are a comment line,
the Settings note, and `modelsMissing` — the strings quoted were right, the pointers were not.

**Branch A — helper absent (this is the shipped light-build state).**
- `AIRuntime.package` is hard-coded `nil` (`Sources/RetouchStudio/Core/AIRuntime.swift:40`), so
  `showsRuntimeCard` is false (`ModelManagerView.swift:146-148`) and **no runtime card and no
  "Download runtime" button appear at all**. Record that explicitly: `Docs/AI_RUNTIME.md` §2 step 3
  and `Docs/RELEASING.md:179` both assert this, and neither is marked verified anywhere.
- The **AI CAPABILITIES** block instead shows the helper-stopped note
  `The local AI helper is not running, so the capability list cannot be read.`
  (`capabilityHelperStopped`, `Localization.swift:658-660`, wired at `ModelManager.swift:100`).
- Model rows still list the four catalogue entries with chips from `statusChip`
  (`ModelManagerView.swift:530-566`): `Not installed`, and — if weights were ever downloaded —
  `Installed · can't run` (`modelsInstalledNoRuntime`, `Localization.swift:666`) plus the warning line
  `modelsInstalledNoRuntimeNote` (`:667-669`, rendered `ModelManagerView.swift:405-409`).
  Installing, verifying and removing must still work in that state.
- **Which chip is truthful here.** `statusChip` resolves `.ready` / `.notInstalled` rows through
  `ModelRunState.resolve(weightsInstalled: !record.versions.isEmpty, helperCanRun: AIWorker.isInstalled)`
  (`ModelManagerView.swift:542-560`, `Models/ModelRunState.swift:19`, `Core/AIWorker.swift:615`). With no helper on the machine, a model whose weights
  are on disk therefore reads `Installed · can't run`, and only an un-downloaded one reads `Not installed`.
  If a model you know you downloaded says `Not installed` in Branch A, that is a genuine FAIL — record it.
  *Scoped 2026-11-23, because as written it would have produced a false FAIL:* that rule covers **`.ready`** rows
  only. `statusChip` answers `.unverifiable` before the weights/helper test and prints `Not installed`
  (`ModelManagerView.swift:534-538`) regardless of what is on disk, so `sam2.1-hiera-tiny` reads
  `Not installed` **and** `Not installable: …` on a machine that holds its weights — the pairing §9's own last
  paragraph and §14 row 9 both expect. On this Mac three catalogue models already have weight directories
  (`~/Library/Application Support/RetouchStudio/AI/models`: `migan`, `swin2sr-x4`, `sam2.1-hiera-tiny`), so the
  honest row-9.3 expectation here is `Installed · can't run` for the two `.ready` ones, the sam2 pair above, and
  a live **Install…** chip on `flux2-klein-4b-q4` — which you must not press (§14 row 16).
- The disk line `On disk: X · Free: Y` (`modelsDiskUsage`, `:746-748`) must render real numbers, or
  `Size unknown` when capacity is unreadable (`ModelManagerView.swift:186-198`).

**Branch B — helper installed / bundled.** Repeat the same checks and additionally confirm the
capability grid renders one row per capability with a chip among **Ready / Needs a model / Blocked /
Not available** (`capabilityReady`…`capabilityUnavailable`, `:651-654`, assigned as the row titles at
`ModelManagerView.swift:245-256`) and that a blocked row prints `Waiting for: <reason>` underneath
(`capabilityWaitingFor`, `:657`, rendered `ModelManagerView.swift:274`).

**Consent alert (either branch, if an install is offered).** *Labels corrected 2026-11-23 — a row chip is not
the alert button, and the earlier text mixed them up.* One naming note first: "consent sheet" is the term the
other release documents use (`Docs/MODEL_LICENCES.md`, ledger §3 **G-UI**); the control itself is a SwiftUI
**`.alert`** presented over the Model Manager sheet (`ModelManagerView.swift:88-103`), not a second sheet —
expect a standard app-modal alert with two buttons. The chip on a model row reads
**Install…** when no version of that model is on disk, or **Update…** when an older one is
(`modelsInstallVersion` / `modelsUpdate`, `Localization.swift:712-713`, chosen at
`Views/ModelManagerView.swift:506-514`). Chips appear **only** for `.ready` entries — an
`.unverifiable`, `.unsupportedPlatform` or `.notInstalled` record renders **no chip at all**
(`ModelManagerView.swift:524-525`). There is no **Download…** chip: `modelsDownload` (`Localization.swift:674`)
and `modelsDownloadAgain` (`:675`) are defined in both language tables and rendered by nothing in the app.
**Download** — no ellipsis — is the **primary button of the consent alert** that the chip opens
(`modelsDownloadAction`, `:687`, used at `ModelManagerView.swift:100`). In that alert the title is
`Install <name>, version <v>?` and its body must show,
verbatim, the file count, total size, source host, **code licence**, **weights licence** and a
16-character SHA-256 prefix, ending with `This is the only step that uses the internet. Nothing is
installed unless every file matches its size and checksum.`
(`modelsConsentTitle` `Localization.swift:733-735` and `modelsConsentBody` `:736-745`; assembled
`ModelManagerView.swift:90-103`).
Ledger §3 **G-UI** records that `licenseEvidenceUrl` is decoded but **never rendered** — so expect
SPDX names only, with **no clickable licence link**. Confirm whether that is acceptable to you as a
user-visible fact, and record what you actually see.

Also observe: **Verify** (`modelsVerify`, `Localization.swift:676`, chip at `ModelManagerView.swift:484`) reports
`Checksums match.` (`modelsVerified`, `:680`, rendered `ModelManagerView.swift:470`) or, on failure, the manager's
detail sentence `Verification failed: <detail>` (`modelsUnverified`, `:731`, mapped from `E_MODEL_UNVERIFIED` at
`ModelManager.swift:284`). *Corrected 2026-11-23:* this row earlier promised `Checksum mismatch: <file>` — that
string is real (`modelsVerifyFailed`, `:681`) but **rendered by nothing**, the same dead-key class as
`modelsDownload`, so scoring row 9.6 against it would be unfalsifiable. Judge the words the app can actually
print. Note also that a row whose manifest is bad shows `Verification failed: manifest`
(`ModelManagerView.swift:462-463`) **before** you press anything. **Remove…** warns `The model files are deleted from this Mac. You can
download them again later.` (`:695-696`); a cancelled download says `Download cancelled. Nothing was installed.`
(`:692`); an unverifiable entry's status chip reads **Not installed** (`modelsMissing`, `:673`, applied at
`ModelManagerView.swift:535-538`) **and** the row prints a separate warning line
`Not installable: <reason>` (`modelsUnverifiable`, `Localization.swift:715`, rendered at
`ModelManagerView.swift:411-416`) — `sam2.1-hiera-tiny` is expected to show that pair.

| # | Evidence |
|---|---|
| 9.1 Branch A: no runtime card, no Download-runtime button | |
| 9.2 Branch A: capabilities show the helper-stopped note | |
| 9.3 Row chips match the real on-disk state | |
| 9.4 Consent sheet shows count/size/host/licences/SHA-16 | |
| 9.5 No licence URL is presented (G-UI as recorded) | |
| 9.6 Verify + Remove print the two sentences §9 quotes (not `Checksum mismatch:`, which no view renders) | |
| 9.7 Branch B (only if a helper is present) — **N/A on this artefact: three independent gates keep it absent (§0b)** | |

---

## 10. Upscale with a large image and the ETA wording

**Flow.** Drive the 4× path and check the promise the sheet makes before it runs.

**Click path.** Open the **large** photo. Press **Export** and set **Long edge** to a value *above*
the photo's own longest side (`exportEnlargementRequested`, `EditorModel.swift:3153-3157`). The
**AI upscale 4×** row then appears (`upscaleSection`, `EditorView.swift:310-344`; toggle label
`Localization.swift:498`). Read the description, switch it on, press **Save…**, and watch the status
line while it tiles.

**Expected observable result.**
- Available case: the row reads `Adds detail with the local Swin2SR model, then trims to the chosen
  edge. Nothing leaves this Mac.` followed by `About N min on this Mac.`
  (`exportUpscaleDetail` + `exportUpscaleEstimate`, `Localization.swift:499-508`). **N is rounded to
  whole minutes with a floor of 1** — the estimate is `12 s + 9.0 s per output megapixel`
  (`Sources/StudioCore/RenderPolicy.swift:46-55`), a developer-machine measurement, so compare the
  wall clock against it and record the difference rather than assuming it is a guarantee.
- Over-ceiling case: with a photo past the 40 MP output ceiling the row stays visible but the toggle
  is **off** and the text becomes `This photo is too large for a 4× pass. The limit is 40 MP of
  output, about 2.5 MP in.` (`exportUpscaleTooLarge`, `:502-504`).
- During the run the status reads `Upscaling X of Y tiles…` (`upscaling`, `:243-245`).
- Refusal cases: no helper → `AI upscale could not run, so nothing was exported. … turn off AI
  upscale to save the photo without it.` (`:514-516`); helper ran but failed →
  `AI upscale failed before any file was written. Nothing was exported; …` (`:519-520`). Either way
  **no file may appear on disk**.
  *Anchors corrected 2026-11-23, and the reachability note matters more than the numbers:* this block cited
  `:512-514` / `:517-519`, which are comment lines shifted two rows up — the same wrong-offset class S.13
  records elsewhere. More importantly, **the first of these two cases is the only refusal this artefact can
  produce, and it is decided in the host, not the helper**: `EditorModel.swift:3383` and `:3393` both return
  `.exportUpscaleUnavailable` off `AIWorker.isInstalled`, so rows 10.4–10.5 are in scope for a no-helper build
  while 10.1–10.3 are not (§0b). `exportUpscaleFailed` requires a helper that actually ran and therefore
  **cannot** appear here; do not score 10.5 against its wording.

| # | Evidence |
|---|---|
| 10.1 Estimate shown; measured wall time: ______ — **PARTIAL: the estimate string is visible without a helper (`EditorView.swift:316-319` renders detail + estimate on geometry alone), the wall-clock comparison is N/A** | |
| 10.2 Tile progress reported while running — **N/A on this artefact** | |
| 10.3 Output file at the requested long edge, sharper, no artifacts you'd file — **N/A on this artefact** | |
| 10.4 Too-large photo shows the ceiling text and disables the toggle — **IN SCOPE: pure geometry, no helper involved** | |
| 10.5 A refusal writes nothing — **IN SCOPE, and the important one: expect `exportUpscaleUnavailable`, not `exportUpscaleFailed`** | |

---

## 11. Export when the disk is nearly full — scoped honestly

**What the source actually contains.** There is **one** capacity gate in the app, and it belongs to
the **AI runtime installer**, not to export: `AIRuntimeInstaller.insufficientDiskFailure(required:)`
compares `volumeAvailableCapacityForImportantUsageKey` against the reservation and, when short,
fails the phase with `Not enough free disk space: installing the AI runtime needs about X free to
download and unpack, and Y is available. Nothing was installed.`
(`Sources/RetouchStudio/Core/AIRuntimeInstaller.swift:166-173`, `:626-632`; text
`Localization.swift:757-759`). It re-checks before verify and before install (`:288`, `:327`), and a
disk that fills *during* unpack surfaces as `The disk filled up while installing the AI runtime.
Nothing was installed.` (`aiRuntimeDiskFull`, `:763-765`) or the ENOSPC mapping in
`AIRuntimeInstallPhase.swift:152-212`.

**Export has no capacity preflight.** `ExportService.swift` contains no space/capacity check, and
`EditorModel.exportPreflight` (`:3431-3438`) only asks the *helper* whether the upscale may run. The
Model Manager's `Free:` figure (`ModelManagerView.swift:191-193`) is display only.

**Therefore:**
- **IN SCOPE (11A):** if a runtime download is offered on your build (§9 Branch A says it will not
  be on the light build), fill the volume near capacity and confirm the refusal text and that nothing
  was installed.
- **OUT OF SCOPE (11B):** "export refuses gracefully when the disk is nearly full" — there is no
  implemented preflight to accept. Do not test it, do not fail it, and do not let anyone write that
  2.0.0 handles low disk space during export. If you want it, it is a feature request, not a defect.

| # | Evidence |
|---|---|
| 11A Runtime-install refusal (skip if no runtime is offered) — **N/A on this artefact: `AIRuntime.package` is `nil`, so no install is ever offered and this gate cannot be reached (§0b)** | |
| 11B Explicitly out of scope — no export capacity preflight exists | |

---

## 12. Persian (Farsi) locale pass

**Flow.** Switch the whole shell to Persian and re-read the numbers.

**Click path.** Menu **Retouch Studio → Language → فارسی** (`App.swift:212-228`), or the language
segment at the top of **Settings**. Then walk: status card → Export sheet → watermark rows → Batch
sheet → Model Manager.

**Expected observable result.**
- Direction flips to right-to-left across the shell (`.environment(\.layoutDirection, …)`,
  `EditorView.swift:34`), and the top-bar undo/redo arrows swap glyphs rather than mirroring
  (`TopBar.swift:21-29`).
- Digits become Persian-Indic `۰-۹` (`Sources/RetouchStudio/Models/Digits.swift:6-24`); percentages
  use `٪` (`Digits.percent`, `:13-16`).
- Units stay Latin: the pixel readout is `۱۲۳۴ × ۵۶۷۸ px` (`EditorModel.swift:3148-3151`), brush size
  `… px` (`ToolPanel.swift:487`), tile progress and the minute estimate
  `حدود N دقیقه روی این مک.` (`PersianL10n.swift:519-522`). The shared byte formatter deliberately
  keeps English unit names — `KB/MB/GB/TB/PB` — with the Persian table converting only the digits,
  because `ByteCountFormatter` cannot pin its locale (`Localization.swift:764-785`, used at
  `PersianL10n.swift:774-775`). Ledger §9 item 6 phrases this as "`MB` stays `MB`; one bidi-isolated
  run". **Caution:** I did not find an explicit Unicode directional-isolation character in the view
  sources, and Model Manager sizes go through `ByteCountFormatter` directly
  (`ModelManagerView.swift:631-639`), which reads the process locale. Treat isolation as
  **NOT VERIFIED** and judge it by what you see: a run like `۱٫۲ GB` must not reorder into `GB ۱٫۲`
  mid-sentence or strand the unit at the wrong end of the line.
- Legibility sweep: caption-size text is `Theme.Font.caption` = 11 pt at
  `Theme.faint = rgb(0.431, 0.431, 0.431)` (`Views/Theme.swift:37,99`) on the dark panel. Walk every
  faint/caption line in Persian — `modelsOfflineNote`, `watermarkNote`, `settingsModelsNote`, the
  capability reasons, the export size lines — and record any that is unreadable, clipped, truncated
  with `…`, or overlaps in RTL. Persian glyph shaping (broken/disconnected letters) is part of this
  check.

| # | Evidence |
|---|---|
| 12.1 Full RTL flip, no mirrored icons except intended | |
| 12.2 Persian digits everywhere numbers appear | |
| 12.3 Latin units preserved and correctly ordered | |
| 12.4 Percent sign renders as ٪ in Persian | |
| 12.5 Caption/faint text legible in Persian | |
| 12.6 No truncation/overlap in sheets at default size | |

---

## 13. Windows — statement, not a test

**Do not attempt any Windows step in this session.** There is no Windows machine in this acceptance
scope, and per ledger §12 Addendum D an actual Windows install on a real desktop is recorded
**NOT VERIFIED**: every Windows artefact comes from a GitHub-hosted runner.

What is true today, from the record: the .NET host builds, packages, installs, upgrades and
uninstalls through MSI in CI, passes **405 headless host checks** and drives the app through
**fourteen UI-automation passes** (measured 2026-11-27 in runs `46084962841` job `140792279297`, `46084325593` job `140790230646`, `46056298641` job `140699497444`, `46030889964` job `140614231722`, each printing `WINDOWS HOST TESTS: PASS (405 checks)` and fourteen `UI HOST TESTS: PASS`; the 396-check era was run `43758837302` (row `Docs/CI_GATES.md:395`) and run `44936922862` (row `Docs/RELEASE_2.0.0_READINESS.md:265`), and the 405 figure itself predates these runs: `CI` run `45101960656` job `137454625859` printed `WINDOWS HOST TESTS: PASS (405 checks)` with fourteen `UI HOST TESTS: PASS` on 2026-11-23 (row `Docs/CI_GATES.md:396`, log re-read 2026-12-01)). All four catalogue
models are `macos-arm64` and every Windows `job.submit` is refused `-32020` — **there is no AI on
Windows** (ledger §3 G-WIN).

| # | Evidence |
|---|---|
| 13.1 Acknowledged: Windows is CI-only, untested locally in this session | |

*Added 2026-11-23, to stop a silent default:* row 13.1 accepts only that **no Windows testing happened here**. It
is not a decision about distribution. Because `vars.WINDOWS_APP_READY` is currently `true`, a `v2.0.0` tag would
build **and publish** the MSI on its own (`release.yml:111` as cited then — the gate is `windows-app:` at `release.yml:121` with `if: ${{ vars.WINDOWS_APP_READY == 'true' }}` at `:125`, re-measured 2026-12-01; then the release job publishes `artifacts/*` at `:385-387`), so
"include the Windows artefact in the 2.0.0 release" is a separate owner decision that must be stated explicitly
rather than inherited from a repository variable. Ledger S.14 records it as still open.

---

## 14. Known limitations to expect — do **not** file these as bugs

Each row is sourced. *Clarified 2026-11-23:* most rows restate ledger evidence, but rows **8, 15 and 16**
contain claims this document itself made or corrected during the pre-release audit — each carries its date and
the file it was checked against, so treat those three as this pack's own findings rather than as ledger history.
*Coverage note, same day:* the independent citation pass that confirmed the anchors in §2, §4b and §9 explicitly
stopped short of rows **15 and 16**'s prose, so those two rest on the author's own source reading only; the
ledger records this in S.12.6 pass 4.

1. **No AI on Windows.** Every catalogue model is `macos-arm64` (`Resources/model-catalog.json`: all four
   entries), so Windows `job.submit` → `-32020`.
   — `Docs/RELEASE_2.0.0_READINESS.md` §3 G-WIN, §12 Addendum D.
   *Clarified 2026-11-23, because "no AI" is easy to misread:* the Windows **worker binaries do ship** —
   `AI/RetouchStudio.AI.Worker.exe`, `RetouchStudio.AI.dll` and `onnxruntime.dll` are required by
   `Tools/build-windows.ps1` and are the reason the MSI is 176 MB against a 4.5 MB DMG — and `migan`'s
   `requiredProvider` is `cpu`, not `macos-python`. What does not exist is an approved model for that
   platform. *Corrected 2026-11-23:* the earlier wording "and any capability the host will run" overstated it —
   the macOS host does run healing entirely in-process (`SkinEngine.healSpots(_:mask:radius:)`,
   `Core/SkinEngine.swift:213`), needing neither a helper nor a model. The accurate statement is about the
   Windows **adapter**: `WorkerServer.cs:171-172` routes every `job.submit` to `RefuseJob`, which answers
   `-32020` with that capability's recorded state and reason (`WorkerServer.cs:188-210`,
   `Capabilities.cs:32-67`), so the packaged transport is deliberately inert before any model is consulted.
   Absent capability, not a broken one.
2. **Ad-hoc signed, never notarised; Gatekeeper will prompt on other Macs.** Owner decision D4/D5;
   `Docs/RELEASING.md:81,184`. Right-click → Open on first launch is the supported path.
3. **`--noqtn` does not fix Gatekeeper for the downloaded `.app`** — it only covers extracted runtime
   files. Claiming otherwise is listed FALSE. — ledger §7.
4. **Updater disabled and effectively unimplemented in this build.** No feed URL is compiled in;
   `RSUpdateFeedURLs`/`RSUpdateFeedURL` are absent from `Resources/Info.plist`, so the check can only
   fail with "no update feed configured". Manual DMG install is the supported path. — D6,
   `UpdateController.swift:156-162`, ledger §3 G-UPD, §6.
5. **Colour output is sRGB by policy, with no source-profile preservation.** macOS JPEG/PNG declare
   sRGB **without** an embedded ICC profile (TIFF embeds it); wide-gamut input is converted and
   out-of-gamut colours are **clipped**. This is decision W4-4 Option A, not a defect.
   — `Docs/OUTPUT_COLOR_POLICY.md` §Decision; `MacDocumentRenderer.swift:67,97`.
6. **No runtime download in the light build.** `AIRuntime.package` is `nil`
   (`AIRuntime.swift:40`), so Settings offers no runtime card and the AI tools report unavailable.
   — `Docs/AI_RUNTIME.md` §1–§2, `Docs/TECHNICAL_AUDIT.md` addendum (2026-11-09/10).
7. **Consent sheet shows SPDX names only — no licence-evidence URL rendered.** `licenseEvidenceUrl`
   is decoded and validated but never displayed. — ledger §3 **G-UI**.
8. **Catalogue integrity is fail-closed at this head — this row used to say the opposite, and that was
   the stale claim.** *Superseded (2026-11-22, ledger §3 G-INT):* "a pin absent from a manifest is trusted
   rather than refused on the legacy path", citing `catalog.py:330,358,401,418`. *Measured at `5ce98ec` on
   2026-11-23:* those lines no longer hold that shape (`:330` is now `def installed(self, root:)`, `:358` is
   `REASON_MISSING_SIZE = "missing-size"`, `:401` is the `json.dumps` inside the proof tuple and `:418` is a
   blank line between helpers); `pin_problem` (`worker/retouch_ai_worker/catalog.py:470`, body `:482-497`) is documented as "the
   single admission rule", returns `missing-digest` / `invalid-digest` / `missing-size` instead of skipping,
   and is consulted from `catalog.py:1173,1194,1258,1296,1357`, `capabilities.py:150` and `plan.py:56`. All
   four model-load paths call `catalog.require_verified` (`engine.py:884,938,951,971`), which closes the
   "only the upscaler hashes at load" half as well — pinned by
   `test_a_same_length_substitution_fails_the_job_over_rpc` (`worker/tests/test_server.py`), whose comment
   records the old behaviour on `cd5741b`. Landed as PR #115 (`0cf536b`) after adversarial review. **So a
   model whose pin is missing must read `Not installable: …`, never installable: if you see one offered for
   download, that is a NEW failure against this row, not a known limitation.**
9. **`sam2.1-hiera-tiny` is catalogued but not installable** — missing `sam2` runtime package, shown
   as `Not installable: <reason>`. — ledger §3 G-NOC/§4, Addendum A, DR-5.
10. **Generative FLUX work is excluded on 16 GB Apple silicon** (measured 16.7 GB peak) and its pin is
    under re-recording. — ledger §4, Addendum R.3.
11. **First export after boot may differ by ≤1 LSB** because of the cold `com.apple.metal` cache.
    Pre-existing, P3, not a 2.0.0 gate. — ledger §5 (Issue #64).
12. **Intel Macs get the full editor with no AI.** — `Localization.swift:848`
    (`aiRuntimeIntelUnavailable`, Persian override at `PersianL10n.swift:817`), `Docs/RELEASING.md:121`.
    *Anchor corrected 2026-11-23:* this row cited `Localization.swift:817-819`, which is `byteSize`, not this
    string — a citation that passes a "does the line exist" check while pointing at the wrong code.
13. **Bundle-notice validation has known bypasses** (un-attributed pinned distribution, empty helper
    notice, removed fonts, uppercase `ALL RIGHTS RESERVED` all exit 0). Not release-blocking while the
    DMG ships no `Contents/Resources/Worker`. — ledger §12 Addendum B, Q.3.
14. **Windows MSI ships no LICENSE/notice file yet.** — ledger §12 Q.3 final paragraph.
    *Weakened 2026-11-23, and it matters for honesty more than for the count:* "ships no" is an assertion about
    bytes nobody has listed. `Tools/build-windows.ps1:225-231` copies `LICENSE` / `ThirdPartyNotices.txt` into the
    payload **conditionally**, when they sit beside the pinned ONNX package (`:184-185`), and
    `Tools/package-windows-msi.ps1:68` heat-harvests the publish directory recursively — so nothing in the source
    proves either outcome, and no MSI has been unpacked locally. Read this row as **NOT VERIFIED (unasserted)**;
    the defect that Q.3 actually established is the *absence of a check*, not an absence of files. Ledger S.14.5
    carries the correction.
15. **Every ledger item still marked NOT VERIFIED that this session can touch:** G-UI (rendered
    consent evidence), G-UPD's *UI* half, "Gatekeeper instructions in the release notes are truthful"
    (§7), G-QA core behaviour on the release artefact (§3), the canvas status-toast placement (§4b), and
    the licence-refusal wording as a user actually reads it. *Corrected 2026-11-23:* this row previously
    called the last item "blocked by PR #99's ownership of the two localisation files" — PR #99 merged as
    `9e43e14` on 2026-11-23, and the sentence itself exists in both tables (`EditorModel.swift:1765` routes
    `-32010` to `aiLicenseBlocked`, defined at `Localization.swift:1368` and overridden at
    `PersianL10n.swift:1240`). What is missing is not code, it is **an eye on the sentence as a user actually
    reads it**. *Corrected 2026-11-23:* an earlier draft called it "the rendered alert" — there is no alert.
    The mapped text lands in `aiMaskMessage` (`EditorModel.swift:1631`) or in
    `quickEditStage = .failed(…)` (`:1888`), and both render as an **inline warning-colour line inside the
    tool panel** (`ToolPanel.swift:214-218` and `:219-223`), so judge whether that line is readable, fully
    visible and not truncated by the panel width. **Reachability caveat added 2026-11-23:** `-32010` is a
    *worker* answer, so it only reaches the screen if the local helper actually runs. In Branch A (no helper —
    the shipped CI state) no job can be submitted, which means this particular sentence is **not observable in
    this session** and stays NOT VERIFIED; it is closable only from Branch B, or from a locally built bundle
    that carries the helper. Record which branch you were in before claiming anything about it.
    Anything on this list that you do not exercise stays
    NOT VERIFIED after the session; do not let a completed form imply it was covered.
16. **The install door checks integrity, not the licence record** (open work item #157). *Mechanism
    corrected 2026-11-23 — the earlier version of this row was wrong, and it wrong-told you what to look for.*
    `ModelStore.install` asks only "does the hash match", not "does the record permit this use class", and
    host-side availability is an **integrity-only** decision: `ModelStore.records()` marks an entry
    `.unverifiable` only from `supports(platform:)` and `entry.verificationProblem`
    (`Models/ModelStore.swift:246-252`), and `verificationProblem` (`Models/ModelCatalog.swift:441-451`)
    looks at `unverifiableReason`, an empty file list, and a missing size/digest — it never reads
    `permittedUse`. On the host, `permittedUse` is **display-only** (the licence labels at
    `Views/ModelManagerView.swift:393,627-628`) plus a structural self-consistency check at decode
    (`ModelCatalog.swift:478-479`, which refuses a record whose own `admitted` flag disagrees with its
    verdicts). Consequence, and this is what you can actually observe today: `Resources/model-catalog.json`
    carries `unverifiableReason` on **one** entry only (`sam2.1-hiera-tiny`, `:140`), so on this machine the
    other three — `flux2-klein-4b-q4`, `swin2sr-x4`, `migan` — are all `.ready` and all show an active
    **Install…** / **Update…** chip (with nothing on disk yet, the label is `Install…`)
    — those are the real labels (`Localization.swift:712-713`
    `modelsInstallVersion` / `modelsUpdate`; the chip code is `ModelManagerView.swift:506-514`). The word
    **Download** belongs to a different control: the consent alert's primary button
    (`modelsDownloadAction`, `Localization.swift:687`, used at `ModelManagerView.swift:100`). *An earlier
    draft told you to look for a "Download…" chip for FLUX — no such chip exists on that row, so that row
    could never be scored.* The licence refusal you do get comes **later**, from the worker:
    `-32010` (`protocol.py:24 LICENSE_BLOCKED`) is raised by `catalog.py`'s `_require_licensed`
    (`:1011`, three raise sites `:1025`/`:1035`/`:1044`), which both catalogue accessors call
    (`:1172`, `:1257`), and independently by the plan builder (`plan.py:33`/`:39`/`:47`) and the submit route
    (`server.py:344`) →
    `E_LICENCE_REFUSED` (`Core/WorkerClient.swift:34`) → `aiLicenseBlocked` (`Models/EditorModel.swift:1765`).
    So: **expect exactly three rows with an active chip** (`flux2-klein-4b-q4`, `swin2sr-x4`, `migan`) and
    `sam2.1-hiera-tiny` showing `Not installed` plus `Not installable: …` — if sam2 offers a chip, that is the
    FAIL on this row. **Do not press any of them for a model whose use class is unsettled**: FLUX is a
    multi-gigabyte download and nothing in this session authorises it. A FAIL is
    only: completing such a download and getting a real generated image out of it. Do not read the closure
    of row 8 as "licence admission is enforced at every door": the refusal sits on the paths that hand bytes to
    a runtime (`catalog.require` at `:1172`, `catalog.require_verified` at `:1257`), on the capability route
    (`server.py:344`, which is also where `capabilityId` is attached) and on the plan builder
    (`plan.py:33-47`) — but **not** on the host's install door, which is why #157 stays open.

**Dated restatement (2026-11-23, after the live session).** The **N/A** marks used throughout this pack mean
"the precondition is absent from this build", and they were never meant to imply that the underlying feature
works. The post-session audit in [`W5_SCOPE_AUDIT_2.0.0.md`](W5_SCOPE_AUDIT_2.0.0.md) found one case where that
distinction matters and where the pack understated the position: the **weight download** path is not merely
unreachable-without-a-helper, it **fails** — `ModelStore.urlSession(_:task:willPerformHTTPRedirection:completionHandler:)`
refuses every redirect, and all nine `huggingface.co` file URLs in `Resources/model-catalog.json` now answer
`302`/`307`, while the one non-redirecting URL (`sam2.1_hiera_tiny.pt`) is refused by its own `unverifiableReason`.
So for every AI row in this pack, read **N/A** as *"committed in W5-1 … W5-5 or promised in `README.md`, not
delivered in this artefact"* rather than *"not applicable to this product"*. No AI row of this pack is accepted as
working, and none is counted as a passed test; they are open delivery gaps, tracked as R1 … R9 in the audit.

---

## 15. Defect triage — what to record for any FAIL

For each FAIL, write one block. Nothing more is required, and no bug tracker, label or assignee
should be invented here.

- **Step id** (e.g. `9.4`) and the section title.
- **Exact build**: version `(build)` from About, plus the DMG filename you mounted.
- **Steps replayed**, numbered, using the labels you actually saw on screen.
- **Expected** — quote this document's line.
- **Actual** — quote the app's text character-for-character, including punctuation and digits.
- **Chrome language at the time**: English or Persian (a defect seen only in one table is a
  localisation defect, not an engine defect — say which).
- **Document involved**: the photo's filename and rough pixel size, whether it has a face, and
  whether it came from the phone/camera/stock set. For recovery/export defects also say **the
  destination folder** and whether the file existed beforehand.
- **State**: helper absent or installed, model installed or not, disk roughly full or not.
- **Reproducibility**: once / every time / only after quit-and-relaunch.
- **Artefacts**: screenshot path, and for any write failure the exact error line plus
  `Console.app` output copied while it happened.

Mark a step **NOT RUN** whenever you skipped it or ran out of time. Mark it **N/A** only when the precondition
cannot exist in the build you are holding — §9 Branch B with no helper, §11A with no runtime offered. The two
carry different information: NOT RUN says coverage is still owed, N/A says coverage is impossible until the
packaging decision changes, and a future reader must be able to tell them apart. A NOT RUN cell is honest
information; an empty cell is not.

---

## 16. Session close-out

Fill in and keep with the RC archive (ledger §3 G-LOG requires the logs and reports preserved
alongside the candidate):

- Tester: ____________ Date: ____________ Start: ______ End: ______
- Build tested: `__________ ( __ )` · DMG: `____________________________`
- Steps PASS: ____ / FAIL: ____ / N/A: ____ / NOT RUN: ____
- Failures that block publication in my judgement: ____________________
- Signature: ____________

**This form's completion is not a release approval.** Publication remains reserved to the owner
(ledger D7 / DR-3).
