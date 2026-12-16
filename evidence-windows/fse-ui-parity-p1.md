# FSE UI parity P1 bundle + P2 glyph fix + P5 recents ids — implementation report

- Date: 2026-12-15
- Worktree: `dev-windows/wt-ui1`, branch `feature/windows-ui-parity-shell`, HEAD `ca89df6`
- Role: Full-stack Engineer (member task, PM brief seq 139)
- Tree state: all changes uncommitted working-tree edits; nothing committed, pushed, or staged.
- Directive honoured: headless-only. No GUI window was opened, no `RetouchStudio.exe` /
  `RetouchStudio.UiTests.exe` was launched, no `ui-visual/`, archive, ledger, watchdog or
  stop-file was touched, no TE-owned `te-ui-*.ps1` was edited, no `%LOCALAPPDATA%` access.

## Conclusions

Every P1 bundle item is implemented, or resolved "unchanged with measurement" where the
brief's own conditional applied (G10, G12). P2 was confirmed by 4x crops and fixed by
redrawing three glyph geometries fill-first with per-pill glyph-name asserts added. P5 is
implemented with stable `menu.<id>` AutomationIds on every recents row and headless
asserts finding the empty-state row by id and by text.

Verification: build clean (0 warnings, 0 errors); full headless suite **PASS 933 checks,
0 fails** vs baseline **PASS 924** at `ca89df6` (+9 = exactly the nine new checks); native
`studioscore_core.dll` md5 identical before and after in both output copies.

## Per-item status

### G2 — strength labels uppercase: FIXED
- `Windows/RetouchStudio.Core/Design/ToolRailCatalog.cs:375-385` — `StrengthRow` gained
  `UppercaseTitle => Title.ToUpperInvariant()`; `Title` keeps its own case, so ids and
  automation names are untouched (the slider's `AutomationId` still binds `Id` and
  `AutomationProperties.Name` still binds `Title`, MainWindow.xaml:295-296).
- `Windows/RetouchStudio.App/MainWindow.xaml:281-282` — label binds `UppercaseTitle` with
  the new `RsStrengthLabel` style (`Themes/Shell.xaml:175-181`, muted, 10.5 SemiBold).
- Reference basis: `ToolPanel.swift:379` `Text(title.uppercased())`, same voice as
  `Components.swift:61,480`. Note: `ref-header-presets.png` proved the macOS *inspector*
  headers are title-case, so uppercasing stays scoped to the two strength labels.
- Asserts: static `ShellSurfaceTests.cs:626` ("the strength labels render uppercased from an
  unchanged title"), live `ShellLiveTests.cs:1307` (labels read "AUTO RETOUCH" /
  "AUTO COLOR & LIGHT" in the mounted tree).

### G3 — privacy line to card footer: FIXED
- `Windows/RetouchStudio.App/MainWindow.xaml:337-342` — card header subtitle now prints
  `ShellCopy.AiQuickEdit` ("Quick Edit"), per `ToolPanel.swift:108-112`.
- `MainWindow.xaml:397-416` — the mid-card "Quick Edit" section header line was removed;
  the privacy sentence `ShellCopy.AiLocalNote` (wording unchanged, owner-approved) now sits
  in a card-foot row **below the Remove-object button**, beside a `lock.shield` glyph
  (`ToolRailCatalog.cs:351` new `LockShieldIcon` const, wired into `ChromeIconKeys` :359).
- Placement basis: `ref-left-column.png` (fse-p2-crops) shows the note in the foot with the
  shield, not under the header. The earlier code comment claiming header placement was
  disproved by the crop and rewritten.
- Assert: live `ShellLiveTests.cs:1244` — the note is inside `card.ai`, mounted, and later
  in document order than `card.ai.remove`.

### G4 — AI-Edit chips two rows of three: FIXED
- `MainWindow.xaml:361-396` — both chip `ItemsPanel`s are now `<UniformGrid Columns="3" />`
  (chips margin `0,0,6,12`, masks `0,0,6,0`), replacing the `WrapPanel` that let "Heal small
  area" push "Reimagine" onto its own line (the capture's 2/1/2).
- Geometry basis: `Components.swift:445-472` PresetChip `.frame(maxWidth:.infinity)` in
  `HStack(spacing: 6)` — equal-width cells, one row per list. The Windows card holds the
  presets and the mask tools as two separate three-column grids, so the rendered card shows
  two rows of three (Remove object/Heal/Reimagine over Point/Brush/Box).
- Measurement: before = the C01 capture's wrapped 2/1/2 (gap table); after = live layout at
  1320x860 asserted in `ShellLiveTests.cs:1261` — both grids `Columns=3`, chip grid one row
  of 3 cells with equal widths (within 0.5px), mask grid one row of 3 equal-width cells
  below it. The check passed (post-edit log line 961); the assert itself is the logged
  evidence, no separate pixel dump was kept.

### G5 — bottom-left card pill + plain Open/Reset: FIXED
- `MainWindow.xaml:422-485` — status card rebuilt: `RsStatusChip` capsule (radius 999,
  `RsInset` fill) holding the status-idle glyph (12, `RsFaint`) + `card.status.title`
  TextBlock (10.5 Medium, `RsFaint`, ellipsis-trimmed); `StatusHint` second line; hairline
  rule (`ToolPanel.swift:431`); then a three-column grid with plain `RsPlain` Open (left,
  `card.status.open`) and Reset (right, `card.status.reset`, `RsFaint` ink, arrow glyph,
  gated on `HasDocument`).
- `Themes/Shell.xaml:425-449` — new `RsPlain` button style: 26 high, 11.5 Medium, `RsMuted`
  ink, transparent template chrome (`Border x:Name="Chrome" Background="Transparent"`),
  hover lifts to `RsText`, disabled dims to 0.6. No accent-filled Open, no grey chip chrome.
- Reference basis: `ToolPanel.swift:407-464` statusCard, `Components.swift:602-628`
  neutral StatusChip.
- Assert: live `ShellLiveTests.cs:1285` — title's ancestor Border radius >= 999, title
  weight <= Medium (not a bold heading), Open/Reset tops equal within 0.5px, both buttons'
  painted chrome transparent, neither accent-painted. One measured surprise is recorded in
  the assert's detail path: WPF's theme-default Button background (#FFDDDDDD) is non-null
  but never painted because the transparent template Border covers it — the meaningful
  probe is "not accent-filled", which is what `AccentPainted` checks.

### G9 — inspector/strength value labels neutral: FIXED
- `Themes/Shell.xaml:160-169` — `RsValue` Foreground changed from `RsSky` to
  `{DynamicResource RsText}`; the `RsValueLime` style was deleted and its only consumer — the
  `RsSliderRow` ValueText presenter in `Shell.xaml` — repointed to `RsValue`.
  *(Correction 2026-12-15, CR F1: this bullet originally claimed the inspector value labels were
  repointed at `MainWindow.xaml:960,1023`. Those two inspector value sites already used `RsValue`
  at `ca89df6` (pre-edit :914/:977; this change only shifted them down ~46 lines) and were not
  edited. The real RsValueLime-consumer edit is the Shell.xaml `RsSliderRow` template.)*
- Reference basis: `ToolPanel.swift:385-386` / `Components.swift:362-363` render every value
  in `Theme.text`. Probe evidence (`fse-p2-crops/make-p1-probe.log`): `REF warm-value-pixels 0`
  vs `WIN warm-value-pixels 639` before the change.
- Asserts: resource-level `ShellLiveTests.cs:327` (RsValue foreground is DynamicResource
  RsText; `RsValueLime` absent from the live table), live `ShellLiveTests.cs:1307` (both
  strength value read-outs paint in the resolved RsText ink and read "70%"/"100%").

### G10 — canvas surface token: UNCHANGED (premise disproved by measurement)
- The brief asked to move `#202020` → `#232323`. Pixel sampling of the Windows capture shows
  the canvas already renders `#232323` at all 5 sample points (`make-p1-probe.log`:
  `WIN canvas ... -> #232323` x5), and the live token check `CheckBrush("RsCanvasSurface",
  "#FF232323")` (`ShellLiveTests.cs:318`) has always passed. `RsCanvasSurface` is already
  `#232323`; there is nothing to change. Reference samples read #212121–#232323 across the
  same points (PNG rescale variance in the 2640x1720 source).

### G12 — Presets header dimmer: UNCHANGED (conditional applied, reference disagrees)
- The brief's conditional: verify against the reference crop first; if the reference does not
  actually show Presets dimmer, leave unchanged and say so. It does not. Logged band stats
  (`fse-p2-crops/make-crops.log`, re-run during this task so the numbers are on disk):
  `REF presets max=98` — identical to the other collapsed headers `REF shape max=98`,
  `REF eyes max=98`, `REF makeup max=98` (skin reads 137), while `WIN presets max=150` with
  every Windows header at max=150. The reference's collapsed headers are uniform; Presets is
  not singled out as dimmer. No change made.

### P2/G6 — pill glyphs: CONFIRMED MISMATCH, FIXED
- 4x crops produced under `evidence-windows/fse-p2-crops/`: `ref-pills-9-11.png` (1216x344)
  and `win-pills-9-11.png` (632x212), from `ref-window-crop.png` and `C01-empty-window.png`
  (`make-crops.ps1` + `make-crops.log`).
- Root cause: the icon **keys** already matched macOS `ToolMode.swift` exactly; the defect was
  the host-drawn **geometry** — stroke-based stick figure / corner-frame / outline star where
  the reference draws a filled silhouette, a dot-grid+person, and a ring+filled star.
- Fix: `Design/GlyphCatalog.cs:434-468` — `figure.stand` and `person.and.background.dotted`
  redrawn as fill-only silhouettes (empty stroke delegate), `star.circle` as ring stroke +
  `Star5` fill. Fill-first rendering already existed in `ShellControls.OnRender`.
- Asserts: per-pill glyph-name check `ShellSurfaceTests.cs:460` (body → `figure.stand`,
  background → `person.and.background.dotted`, art → `star.circle`, each building a non-null
  Fill; helpers `Pill`/`HasFill` at :546-551), citing `ToolMode.swift:55-57`.

### P5 — recents AutomationIds: IMPLEMENTED
- `Workspace/MenuBarBuilder.cs:127` — the disabled empty-state row now carries
  `menu.recent.empty`; `:154-155` — entry rows carry `menu.recent.{index}` (invariant
  culture, position-stable across rebuilds, distinct from every catalog command id).
- Asserts in `WorkspaceTests.cs` (MenuRows, real `MenuBarBuilder.Populate` + App templates):
  - `:804` "the empty recent row is findable by id and says No Recent Files" — finds the row
    by `menu.recent.empty` and checks the found row is disabled and its text is exactly
    "No Recent Files" (both halves, per the brief).
  - `:833` "recent entry rows carry stable menu.recent.n ids" — `menu.recent.0` / `.1`.
  - `:865-867` — the reopened empty state keeps the same id (added inside the existing
    re-read check, so it costs no extra check count).

## Files changed (all uncommitted)

| File | Change |
|---|---|
| `Windows/RetouchStudio.Core/Design/ToolRailCatalog.cs` | `UppercaseTitle` (:375-385), `LockShieldIcon` const (:351) + `ChromeIconKeys` wiring (:359) |
| `Windows/RetouchStudio.App/Themes/Shell.xaml` | `RsValue` → RsText (:160-169), `RsValueLime` deleted, `RsStrengthLabel` (:175-181), `RsPlain` (:425-449) |
| `Windows/RetouchStudio.App/MainWindow.xaml` | strength label (:281-284), AI header subtitle (:337-342), UniformGrid chip panels (:361-396), card foot note (:403-416), status card rebuild (:422-485). *(Correction 2026-12-15, CR F1: this row originally ended with "inspector values → RsValue (:960, :1023)" — those two inspector value sites were already `RsValue` before the change and were not edited; they only shifted lines.)* |
| `Windows/RetouchStudio.App/Design/GlyphCatalog.cs` | three glyphs redrawn fill-first (:434-468) |
| `Windows/RetouchStudio.App/Workspace/MenuBarBuilder.cs` | recents row AutomationIds (:127, :154-155) |
| `Windows/RetouchStudio.Tests/WorkspaceTests.cs` | P5 asserts (:804, :833, :865-867) |
| `Windows/RetouchStudio.Tests/ShellSurfaceTests.cs` | P2 glyph asserts (:460, helpers :546-551), G2 static assert (:626) |
| `Windows/RetouchStudio.Tests/ShellLiveTests.cs` | G9 resource assert (:327), G3/G4/G5/G9+G2 live asserts (:1244, :1261, :1285, :1307), helpers `Ancestor`/`RowsOf`/`WidthsEqual`/`TransparentChrome`/`AccentPainted` (:1715-1795) |

Evidence artifacts (untracked, under my own folder): `fse-p1-baseline.txt`,
`fse-p1-post-edit.txt`, `fse-p2-crops/` (scripts, logs, crops, left-column references).

## Verification — exact commands and results

1. Baseline (recorded earlier at `ca89df6`):
   `dotnet run --project Windows/RetouchStudio.Tests/RetouchStudio.Tests.csproj -c Debug`
   → `evidence-windows/fse-p1-baseline.txt:972`: `WINDOWS HOST TESTS: PASS (924 checks)`
2. Build after edits:
   `dotnet build Windows/RetouchStudio.Tests/RetouchStudio.Tests.csproj -c Debug`
   → `Build succeeded. 0 Warning(s) 0 Error(s)`. Two compile errors were hit and fixed
   during the pass (CS0201 on a `g => g` stroke lambda — replaced with `_ => { }`;
   CS8361 on a conditional inside string interpolation — parenthesised); the final build is
   warning-free.
3. Suite after edits:
   `dotnet run --project Windows/RetouchStudio.Tests/RetouchStudio.Tests.csproj -c Debug`
   → exit 0; `evidence-windows/fse-p1-post-edit.txt:980`: `WINDOWS HOST TESTS: PASS (933
   checks)`; `grep "^  x "` → no failures. 933 = 924 baseline + 9 new checks (WorkspaceTests
   +2, ShellSurfaceTests +2, ShellLiveTests +5); every existing check still passes, including
   the dependency anchors (chip-title sequence, `card.smart.analyze`/`card.ai.remove` ids,
   QuickEditNote-before-chips order, `card.status.*` parenting, `card.status.title`, brush
   tokens).
4. Guards: `evidence-windows/pm-gui-watchdog.stop` absent; `tasklist` shows 0 RetouchStudio
   and 0 RetouchStudio.UiTests processes; no interlock probes, no Tier/capture runs.
5. Native dll md5 (`studioscore_core.dll`):
   - before (task start, and re-verified immediately before the suite run):
     `f92a681e20b3483b35bef43bd74079b2`
   - after (both `bin/Debug/net10.0-windows10.0.19041.0/` copies under App and Tests):
     `f92a681e20b3483b35bef43bd74079b2` — unchanged, matches the expected value.
6. Working tree: `git status --porcelain` shows exactly the 8 modified source/test files
   above plus untracked `evidence-windows/` logs and crops; branch `feature/windows-ui-parity-shell`
   at `ca89df6`; nothing committed or pushed.

## New assertions (9 new checks, all headlessly feasible — none impossible)

1. `WorkspaceTests.cs:804` — empty recents row findable by `menu.recent.empty` and by text.
2. `WorkspaceTests.cs:833` — entry rows carry `menu.recent.0` / `menu.recent.1`.
3. `ShellSurfaceTests.cs:460` — per-pill glyph names + non-null Fill for the three redrawn marks.
4. `ShellSurfaceTests.cs:626` — strength titles unchanged, `UppercaseTitle` invariant-uppercase, markup binds it.
5. `ShellLiveTests.cs:327` — RsValue foreground is DynamicResource RsText; no RsValueLime.
6. `ShellLiveTests.cs:1244` — privacy line inside card.ai, below card.ai.remove in document order.
7. `ShellLiveTests.cs:1261` — chip/mask grids: 3 columns, one row of three equal-width cells each, masks below chips.
8. `ShellLiveTests.cs:1285` — capsule radius >= 999, title not bold, Open/Reset one row, transparent non-accent chrome.
9. `ShellLiveTests.cs:1307` — strength values paint in resolved RsText ink and read 70%/100%; uppercase labels present.

Plus one assertion folded into an existing check: `WorkspaceTests.cs:865-867` (reopened empty
row keeps `menu.recent.empty`).

## Uncovered scope, limitations, observations, blockers

- **Visual re-proof owed**: the headless-only directive means the G3/G4/G5 layout changes are
  proven structurally (mounted-tree geometry asserts), not by a new screenshot. A live capture
  window is the Test Engineer's/owner's next step; nothing in this task may open one.
- **WPF limitation**: `TextBlock` has no letter-spacing/tracking property, so the macOS
  0.6 tracking on the uppercase strength labels cannot be carried; noted in the
  `RsStrengthLabel` style comment. Upper-casing itself is exact.
- **Observations noted, deliberately not fixed (outside the brief)**: the reference's active
  chip accent state (Windows chips are disabled by design — engine absent), the reference's
  full-width Remove-object button vs Windows' left-aligned one, and Windows' missing
  expanded-header highlight.
- **Measurement caveats**: the G4 equal-width result is asserted inside a passing check
  (log line 961), not dumped as raw pixel numbers; the G12 band numbers and the G10 canvas
  hexes are logged (`make-crops.log`, `make-p1-probe.log`).
- **Blockers**: none. No file contention encountered (TE-owned scripts untouched).