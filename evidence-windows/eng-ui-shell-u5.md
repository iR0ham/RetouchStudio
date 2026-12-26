# U5 — headless product fix for window #6's D1–D10

Date: 2026-12-15. Branch `feature/windows-ui-parity-shell`, worktree `dev-windows/wt-ui1`,
starting HEAD `acc1d93` (clean). All work headless: no `RetouchStudio.exe`, no
`RetouchStudio.UiTests.exe`, no window shown, no stop-file changes; the watchdog was never
touched. `studioscore_core.dll` md5 verified `f92a681e20b3483b35bef43bd74079b2` before and
after (both output copies). No macOS source edits — `git status` shows only `Windows/` files.

Source of findings: `te-ui-window-run-1241.md` (window #6) and the 24 C-frames/TSVs in the
shared `evidence-windows/ui-visual` folder (read only; nothing there was written).

## Acceptance runs (exact commands and results)

- `dotnet build Windows/RetouchStudio.App/RetouchStudio.App.csproj -c Debug`
  → `Build succeeded. 0 Warning(s) 0 Error(s)` (the pre-existing CS0114 lives in
  RetouchStudio.AI, which the App project does not build).
- `dotnet run --project Windows/RetouchStudio.Tests/RetouchStudio.Tests.csproj -c Debug`
  → `WINDOWS HOST TESTS: PASS (912 checks)` (floor was ≥892; +20 checks added for D1–D10).
- `md5sum` of both `studioscore_core.dll` output copies → `f92a681e20b3483b35bef43bd74079b2`.

## Per-defect conclusions

### D1 (BLOCKER) — inspector sections unreachable when Skin is expanded — FIXED, headless-proven
The reference wraps its accordion in a scroll view with overlay indicators
(`InspectorView.swift:13` opens `.skin`; `:40-44` scrolls the opened panel to the top anchor;
`:18` `showsIndicators:false`). The Windows mount already had `ScrollViewer` +
`Auto` vertical scrollbar, but nothing proved every section reachable at 1320x860.
Added `ShellLoadTests.ScrollReachability`: measures the content at 1320x860, asserts the
viewer is `Auto` with a `PART_VerticalScrollBar`, that the accordion's content overflows into
a real `ScrollableHeight`, then for each of the 13 sections computes the header's content-space
top at rest, clamps to the extent, calls `ScrollToVerticalOffset`, and requires the viewer to
accept it (`VerticalOffset == clamped`). Also proves `card.status` is reachable in the left
column's viewer (window #6 measured it clipped by the 860 px height) and that selecting a tool
raises `FocusedSectionId` — the cue the window turns into the reference's scroll
(`MainWindow.ScrollSectionIntoView`, deferred via `Dispatcher.BeginInvoke(DispatcherPriority.Loaded)`
so the expansion's layout pass runs first; `IsLoaded` guards make it a no-op headlessly).
Checks: "the inspector accordion sits in a constrained viewer whose overlay scrollbar exists",
"an accordion taller than its viewport yields a scrollable extent, not clipped rows",
"all thirteen sections are reachable by scrolling, at the reference's own size",
"the status card is reachable inside the left column's scroll, not clipped away",
"selecting a tool names the section it opened, so the window can scroll to it".
**Needs a live window:** that the deferred scroll actually lands visually, and that the overlay
bar paints as the reference's faded overlay.

### D2 — Presets default expanded, reference shows collapsed — FIXED
`ShellState` ctor now opens exactly the reference's default: `IsExpanded = section.Id == "skin"`
(`InspectorView.swift:13` `open: Set<Panel> = [.skin]`); `FocusForTool` and `Expand` lost the
presets exemption, so every selection closes the others. Checks: the selection group in
`ShellLiveTests` asserts one open panel at rest, presets shut through every selection, and
"exactly one panel is open at rest".

### D3 — canvas.emptyState stays in the tree with an invalid rect after a document loads — FIXED (mechanism), tree-absence owed to the next capture
Window #6's C06 measured `canvas.emptyState` at w=-1 h=-1 offscreen while a document was open:
collapsing a peer-owning `ExposedGrid` leaves an offscreen stub. The fix moves the collapse onto
a peer-less plain `Grid` gate (`EmptyStateGate`) wrapping the host — a collapsed peer-less
ancestor removes the whole subtree (the C04 rule the shut accordion already relies on).
Headless checks: gate `Visibility == Collapsed` and the host not shown after open
(`ShellLiveTests` window group, D3 check), plus the surface check that the trigger lives on the
gate with `HasDocument == False`. **Needs a live window:** the automation tree actually carrying
no `canvas.emptyState` node after a load (a headless process has no platform tree).

### D4 — shell.hint nameless with an invalid rect in every shot — FIXED
The reference's bar centre carries the document label and the dot only
(`TopBar.swift:113-117`); U3 already moved the tool-help sentence to the pill's tooltip/HelpText.
The `shell.hint` automation id is deleted from the markup; `ModeHint` stays as an empty S1
residue (`x:Name` preserved, no id, no text, never written). Checks: "the hint id is gone from
the tree entirely" and "the orphaned hint name stays a residue: mounted, unaddressed, never
written" (exactly one markup mention, no code-behind reference, no AutomationId).

### D5 — BMP in the formats line vs the reference's "JPEG, PNG, HEIC and TIFF" — FIXED, no owner decision needed
HEIC open is genuinely supported on this build: the measured decode probe
(`evidence-windows/u3-harness.txt`: "probe HEIC decode: kept (256x256)"); HEIC export is not
supported and is not promised. The empty-state sentence is now the reference's own wording
(`Localization.swift:467-468`, em dash U+2014) generated from `ShellCopy.PromiseFormats`
(`"Or use the button below — JPEG, PNG, HEIC and TIFF are supported"`), and every promised
format is checked to stand behind a real picker pattern. The picker keeps BMP honestly —
this build opens it through WIC — but does not advertise it, because a five-format sentence
would no longer be the reference's. Caveat recorded in the catalog comment: the windows-2025 CI
runner lacks the HEIF decoder (`Windows/README.md:226-229`), so HEIC open is proven on this
machine, not on CI. Checks: "the empty-state sentence is the reference's own wording, generated
from its list" and "the open dialog filters on exactly its declared table, which covers the
promise".

### D6 — empty-state footer (status strip + host pills + "Open a photo to begin.") absent in the reference — FIXED
`CompareCanvas.swift:96-97` gates the status pill on `hasImage || isBusy`; `:113-114` gates the
bottom dock on `hasImage`. The Windows mount now has `StatusPillGate` (keyed
`HasDocument || IsExportRunning || IsBatchRunning` — the reference's own condition, including
its second half) and `NavDockGate` (keyed `HasDocument`), both plain peer-less Grids. S1's
x:Names and command catalogue are untouched — `CompareToggle`, `ModeRail`, `MainMenu` remain
mounted and reached. Checks: the window group's before/after gate reads and "the nav strip and
the status pill take the canvas once the photo arrives (D6)". **Needs a live window:** the tree
absence of `shell.status`/`shell.navDock` at rest and their reappearance after a load.

### D7 — zoom cluster overlaps the pill row ("Fit" clipped) — FIXED with the reference's own rule
Measured at the minimum client size the pill's right edge reached 8 px into the zoom dock
(pill right 293 vs zoom left 285 on a 437 px stage). The reference never lets that happen:
its pill appends the image dimensions **only while the stage is wider than 980 pt**
(`CompareCanvas.swift:490` `if !model.imageInfo.isEmpty && model.canvasSize.width > 980`), so
on a narrow canvas the pill is the status sentence alone. Transcribed as
`CanvasWidthConverter` (`ShellControls.cs`, key `RsStageWide`, threshold 980) gating the
pill's dimension half on `PreviewHost.ActualWidth`. At every size this window can be (stage
654 at 1320x860 content; 437 at the 1104 floor) the dimensions are therefore off and the pill
cannot reach the dock; a maximized window wide enough reproduces the reference's behaviour.
The band rule (zoom above the nav strip) holds at both sizes. Checks: "the zoom cluster clears
the nav strip and the pill at 1320x860 (D7)" and "... at 1104x661 (D7)" — both position-based
(`TransformToVisual` into the canvas host), not margin arithmetic. **Needs a live window:**
pixel confirmation that "Fit" is unclipped and that the dimension half reappears on a stage
wider than 980.

### D8 — bar.unsavedDot visible with no image/edits — FIXED
`TopBar.swift:110-115` fades the dot on `hasUnsavedChanges`; opacity alone kept the node
addressable (window #6's D8), so `DotGate` — a plain peer-less Grid keyed to
`ShellState.ShowsUnsavedDot` (`_vm.HasDocument && _vm.IsDirty`, raised on the session's
`IsDirty`/`HasDocument` changes) — takes it out of the tree while it is not painted. Checks:
"the unsaved dot sleeps over an open photo with no edit (D8)", "the first edit wakes the unsaved
dot (D8)" (the edit goes through the engine's own adjustment item), and the load checks'
collapsed-at-rest gate read. **Needs a live window:** tree absence/presence of `bar.unsavedDot`.

### D9 — measured minimum client size 1104x661 vs the refused 1000x600 — NOT A DEFECT; intended minimum documented
`EditorView.swift:23` sets `.frame(minWidth: 1120, minHeight: 700)`; `DesignMetrics.MinWidth/
MinHeight` are 1120/700 and `ShellLayout.WindowSizeFor` refuses anything smaller
(`Math.Max(MinWidth, Math.Min(content, available))`). The refused 1000x600 request yields the
1120x700 window whose client area, minus the measured frame (8,31,8,8), is exactly 1104x661 —
the floor window #6 measured. New check: "a screen too small for the reference is refused at the
reference's own minimum, whose client size is the floor window #6 measured (D9)" asserts
MinWidth==1120, MinHeight==700, refused==1120x700, and the 1104/661 arithmetic. **For the PM/
owner:** the intended minimum is the reference's 1120x700 window (1104x661 client); if a
smaller floor is wanted, it is an owner decision that would deviate from `EditorView.swift:23`.

### D10 — recents card copy stale after a successful load; card clipped by the 860 px height — FIXED
`ShellState.DropHint` now follows the document (`_vm.HasDocument ? DropHintOpen : DropHint`,
raised when `HasDocument` changes), with `DropHintOpen = "Drop another photo here, or click Open."`
and the card title reading `StatusTitle` (the open photo's name). The clipping half is D1's
left-column proof: `card.status` is reachable inside the left viewer's scroll. Checks: "the
recents card reads the open photo and the open-hint copy (D10)" and "the status card is
reachable inside the left column's scroll, not clipped away".

## Copy and vocabulary contract (U4)
No internal vocabulary is user-visible: the new strings are the reference's own copy
(`DropHintOpen`, `DropSubtitle`) checked by `Program.UsesInternalJargon` where applicable and
by the surface checks; the markup still binds `DropSubtitle` via `x:Static` (no retyped
literal), and the old hardcoded hint strings are asserted absent.

## Iteration log (what failed and how it was fixed — honest record)
1. `ToolRailCatalog.PromiseFormatNames` used `IReadOnlyList.Length`/range operators → CS1061/
   CS1503; fixed with `Count` + `Take`.
2. `ShellLoadTests` unreachable-list string used a conditional inside interpolation with nested
   quotes → CS8076; moved to a local.
3. `UiThread.RunAsync` used `TrySetResult(null)` on a non-generic TCS → CS1501; parameterless.
4. `ShellLoadTests` card lookup returned `DependencyObject` → CS1503; `.OfType<FrameworkElement>()`.
5. `ShellSurfaceTests` used `Contains(name, StringComparison.Ordinal)` on `string[]` — no such
   overload; `StringComparer.Ordinal`.
6. First live run: 5 of 911 failed. `IsVisible` answers false for a whole tree with no
   presentation source, so the gate checks needed a `Shows()` ancestor walk (visibility chain)
   instead — the D6/D3 checks had been passing/failing for the wrong reason.
7. D7 at 1104x661 genuinely failed (8 px overlap) — fixed with the reference's own 980 pt
   stage-width gate (above), not by nudging margins.
8. Two surface checks were written against the pre-fix markup: the empty-state trigger moved to
   the gate (D3), and `ModeHint` became an orphan by design (D4); both checks now state the new
   mechanism explicitly.

## What is proven headlessly vs what needs a live window
Proven: reachability arithmetic at 1320x860 and 1104x661; gate visibility transitions around a
real document open through the real window's view model; dot gating on dirty state; card copy
refresh; no-overlap geometry by position; copy/format contracts; minimum-size refusal math.
Owed to the next authorized visual window (15-min protocol): the platform automation tree's
actual absence/presence of the gated ids (`canvas.emptyState`, `shell.status`, `shell.navDock`,
`bar.unsavedDot`, and the gone `shell.hint`); the visual scroll-into-view on selection; the pill
and dock pixels at both sizes; dimensions reappearing on a stage wider than 980.

## Capture-driver id contract update (for the next window's TSV pass)
At rest (no document, no edits): `shell.hint` must be absent (id deleted); `canvas.emptyState`
present; `shell.status`, `shell.navDock`, `shell.rail`, `bar.unsavedDot` absent (collapsed
peer-less gates). After a load: `canvas.emptyState` absent; `shell.status`, `shell.navDock`
present; `bar.unsavedDot` still absent until the first edit, present after. The pill shows the
status sentence alone (no `· dimensions` tail) unless the stage is wider than 980 px.

## Files changed
- `Windows/RetouchStudio.App/MainWindow.xaml` — gates (DotGate, EmptyStateGate, NavDockGate,
  StatusPillGate), hint id removed, pill dimension half gated, StatusHint named.
- `Windows/RetouchStudio.App/MainWindow.xaml.cs` — FocusedSectionId → ScrollSectionIntoView;
  Navigate no longer writes the mode description.
- `Windows/RetouchStudio.App/Workspace/ShellState.cs` — skin-only default open, DropHint,
  FocusedSectionId, presets exemption removed, MountMap.
- `Windows/RetouchStudio.Core/Design/ToolRailCatalog.cs` — DropHintOpen, PromiseFormats,
  PromiseFormatNames, DropSubtitle, OpenFormats doc.
- `Windows/RetouchStudio.App/Design/ShellControls.cs` — CanvasWidthConverter (980 pt rule).
- `Windows/RetouchStudio.App/Themes/Shell.xaml` — RsStageWide registration.
- `Windows/RetouchStudio.Tests/ShellLoadTests.cs` — ScrollReachability (D1), D9 arithmetic,
  gated-region negatives, demanded-id table reduced.
- `Windows/RetouchStudio.Tests/ShellSurfaceTests.cs` — format/promise contract, empty-state
  gate mechanism, ModeHint residue, markup id list.
- `Windows/RetouchStudio.Tests/ShellLiveTests.cs` — D2 selection group, WindowWithDocument
  group (D3/D6/D7/D8/D10), Shows()/Layout helpers.
- `Windows/RetouchStudio.Tests/UiThread.cs` — RunAsync (BeginInvoke + TCS, no sync-over-async
  deadlock on the document open).