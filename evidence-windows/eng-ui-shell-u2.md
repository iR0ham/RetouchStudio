# U2 — the shell mounted, the accent corrected, and what the new checks found in it

Engineer: Full-stack engineer. Date: 2026-12-15 (work started 2026-12-14). Branch
`feature/windows-ui-parity-shell` (worktree `dev-windows/wt-ui1`), stacked on
`feature/windows-workspace-nav` (S1, Draft #171). Draft PR **#172**.

Constraints honoured: nothing was launched. No `RetouchStudio.exe`, no `RetouchStudio.UiTests.exe`,
no UI automation, no window shown, no `taskkill`. Verification was `dotnet build` (compile only) and
the headless console harness through `dotnet run --project Windows/RetouchStudio.Tests`. No macOS
source read-write beyond reading, no new package reference, no model weight downloaded, no inference.
S1 branch and `wt-s1` untouched.

## Verdict in one line

`WINDOWS HOST TESTS: PASS (823 checks)` — the 513 S1/Core checks still pass, **310 shell checks added
on top, zero failures**; the App project compiles with 0 errors and no warning of its own.

## 1. Accent and token alignment — DONE

The window had a second, near-miss colour family that U1's design layer did not use. Before this
slice the legacy S1 keys carried their own literals; now every one of them except `ErrorBrush` is an
alias of the reference token in `Themes/Shell.xaml`, which is the transcription of `Theme.swift`, so
one copy of each number exists in the build.

| Key | Before (U1) | After (U2) | Where it is now defined |
| --- | --- | --- | --- |
| `AccentBrush` | `#C8F135` | `#DFF57A` | alias → `RsColorAccent` (`Themes/Shell.xaml`) |
| `ShellBrush` | `#17191B` | `#1D1D1D` | alias → `RsColorShell` |
| `PanelBrush` | `#212528` | `#202020` | alias → `RsColorCard` (`Themes/Shell.xaml:81`) |
| `LineBrush` | `#32383D` | `#3A3A3A` | alias → `RsColorSeparator` |
| `MutedBrush` | `#98A2AA` | `#A3A3A3` | alias → `RsColorMuted` |
| `SkyBrush` | `#7FD4F5` | `#8FC8F8` | alias → `RsColorSky` |
| `MenuBrush` | `#1B1F22` | `#1D1D1D` | alias → `RsColorShell` |
| `WarnBrush` | `#E8A33D` | `#D9AD70` | alias → `RsColorWarning` |
| accent ink | `#101214` (4 uses) | `#1B2105` | `RsAccentInk` |
| scrim / chip ground | `#CC0B0D0F`, `#F2191C1F` | `#A6000000`, token surfaces | `RsScrim`, `RsShellSurface` |

The Test Engineer measured the old accent against the macOS value at **ΔE76 25.6** — a visible hue
and lightness shift, not a rounding difference. `DesignTokens.Accent` is `#DFF57A`, and three checks
hold the line:

- `the accent the design layer publishes is the macOS chartreuse #DFF57A` (constant),
- `the code-built accent brush is the same colour as the token` and `the runtime brush RsAccent is
  #FFDFF57A` (the two implementations agree),
- `no live brush carries a colour the accent fix retired` — walks **every** `SolidColorBrush` in the
  parsed resource table against the 16 RGB triplets of the retired family (`C8F135 17191B 212528
  32383D 98A2AA 101214 1E242A 191C1F 0B0D0F 7FD4F5 1B1F22 E8A33D 252A2E 2E353A DDE3E8 E9ECEF`),
  compared on the colour rather than on the eight-digit string so an alpha variant cannot slip
  through, and names any offender; plus `each S1 key resolves to the reference token it was pointed
  at` and `every brush in the live design layer is frozen`.

Discipline note on that guard: its first version filtered on `Argb(...).EndsWith("#C8F135")`, which
can never match `#FFC8F135`, so it passed while reading nothing. Caught while writing this file,
fixed, and the list was widened from 9 to 16 triplets; the corrected guard still passes, which is
what makes the claim above worth anything.

Whole-tree grep after the change: `#C8F135` survives only in the retired lists in the two check files
and in the `App.xaml` comment that explains why it was retired. No live control paints with it.

## 2. What is mounted, region by region

`MainWindow.xaml` (+788/−351) is now the reference shell, bound to `ShellState`, which is built
from `ToolRailCatalog` / `InspectorCatalog` / `GenerativeCards` / `ShellCopy`. Screenshot status:
**compile-and-object-graph verified only** — no pixels have been produced, by order.

| Region | Status | What is behind it |
| --- | --- | --- |
| Floating top pill toolbar | **mounted** | 12 pills from `ToolRailCatalog.Entries`, each with a vector `Glyph` (19 pt, no emoji/text substitute), white selected ground, ink from `RsState`; centre status (`DocumentLabel` + unsaved dot); undo/redo, help `?`, Export pill. Shortcuts `1`…`9` select through `SelectById`. |
| Left — Smart Analyze card | **disabled-with-reason** | AUTO RETOUCH (sky, 70 %) and AUTO COLOR & LIGHT (chartreuse, 100 %) strength tracks from `GenerativeCards.StrengthRows`, Analyze button with `ShellCopy.SmartDisabled` as its reason. No inference, no weights. |
| Left — AI Edit / Quick Edit card | **disabled-with-reason** | Remove object / Heal small area / Reimagine chips with their own instruction sentences, Point/Brush/Box mask modes, note line = first chip's instruction, owner-gated reason at the foot (`GenerativeCards.OwnerGatedReason`). |
| Left — bottom status card | **mounted** | `No image selected` → the open document's name; dirty dot and `Edited` from the session, not copied. |
| Centre — canvas card | **mounted / wired** | Rounded card, empty state (icon, `Drop a portrait here`, chartreuse `Open Image` pill, 5 icon bullets) and the real canvas when a document is open. Rotate / flip / compare / models / batch / cancel kept working, relocated to the host strip under the canvas. |
| Right — inspector accordion | **mounted**, 1 section **wired** | All 11 macOS sections in `InspectorCatalog` order + the host's crop and export bodies. Skin expanded by default with its 9 named sliders. Chevron header is a `ToggleButton` (part `Head`) whose `IsChecked` is two-way to `IsExpanded`; body is the part named `Body`, shown by trigger. Row grammar (label / value / groove / knob / neutral tick / reset) from `RsRowTemplates`. |
| Wired rows | **wired** | The nine tone sliders bind `AdjustmentItem` through `ShellState` → `EditorViewModel`; `IsEnabled = IsWired && HasDocument`, so a row is live only with an engine behind it *and* a photo open. |
| Everything else | **disabled-with-reason** | 10 panels report `IsEditable == false` and print the parity sentence; the pill for an unavailable tool stays selectable so the panel can state its limit. |

Preserved S1 surface, each verified by name and by code-behind reference: `MainMenu`, `ModeRail`,
`BusyChip`, `ModeHint`, `ToastHost`, `CompareToggle`, `ToneSection`, `CropSection`, `ExportSection`.
The S1 command catalogue, menu structure, shortcuts and recents behaviours are unchanged
(`Program.cs`'s 513 checks still pass). For the UIA walk: 88 `AutomationProperties.*` assignments in
`MainWindow.xaml` and 5 in `Themes/Shell.xaml`; every mounted header announces its catalogue id and
title, every slider carries `row.<id>`, and a check asserts the thirteen ids are distinct.

## 3. Defects the new checks found (all real, all fixed)

1. **`ShellState` threw in its constructor** — `SelectedTool` was assigned before `_byId` existed, so
   `FocusForTool` walked a null dictionary. Nothing in the previous build constructed the state
   without a window, so this was an opening-the-window crash that no check could see. Fixed by
   building the sections first and selecting afterwards, with the reason recorded in the comment.
2. **Duplicate `RsHairline` resource key** — a style and a brush shared a key, so the later
   definition shadowed the earlier and the rules/separators bound a style. The style is now
   `RsHairlineRule`, and a duplicate-key check over the three dictionaries catches the class of
   mistake, not just this instance.
3. **`strokeHover` had no code token** — the markup asked for a token `ShellTheme.Tokens` did not
   publish. `DesignColors.StrokeHover` and `ShellControls.StrokeHover` now exist and the palette
   cross-check compares markup keys with code tokens one by one.
4. **Every palette brush was unfrozen** — 46 keyed brushes are painted with on each pass. They now
   declare `po:Freeze="True"` in XAML, and an aggregate check over the parsed table names any brush
   that is not frozen, so a new unfrozen key fails rather than quietly costing a copy per frame.
5. **Two section checks passed vacuously** — `InspectorSection.UnavailableReason` is never filled by
   the catalogue (a panel's scope sentence lives in `Note`, which is what the accordion prints), so a
   check filtered on it walked an empty set, and `InspectorSectionVm.Reason` was therefore always
   null. `Reason` now resolves `UnavailableReason ?? Note`, `IsEditable` was added as the honest
   panel-level answer, and both checks were rewritten over the channel that reaches the screen:
   *a panel this host cannot move explains itself in the note the section prints*, and
   *every published explanation has a place to be printed in the mounted markup*
   (11 note bindings for 10 published notes).
6. Dead `ShellState.RefreshEngineValues()` (and its `InspectorRowVm.RefreshFromEngine()` helper)
   removed — the rows read their value through the binding, so the method was a second path to the
   same number that nothing called.

## 4. Headless checks: 513 → 823

Two files, 2 797 lines, **174 assertion sites that execute as 310 checks** — aggregate checks report one
verdict and embed the offender list in the check name, so a failure reads
`— wrong for presets/eyes` rather than a bare false:

- `Windows/RetouchStudio.Tests/ShellSurfaceTests.cs` (1 835 lines) — the layer as text and as XML:
  token constants vs. markup hexes vs. code brushes; glyph registry completeness and every pill's
  glyph key resolving; section order and the 11-section catalogue contract; `MountMap` (catalogue id
  ↔ accessor) so a section with no accessor is reported as unmounted; the 9 Skin slider labels;
  x:Name preservation; the walker over every bound path, command, template and handler
  (`no interactive control in the shell is dead or unbound`, and every markup event names a method
  the code-behind declares); literal-hex strays; duplicate keys; copy strings sourced from
  `ShellCopy` rather than typed in markup.
- `Windows/RetouchStudio.Tests/ShellLiveTests.cs` (962 lines) — the same layer as live WPF objects:
  the resource table parsed from `Themes/Shell.xaml` + `App.xaml` (loose parse, provenance stated in
  the check name), both converters' arithmetic (knob travel on a 200 px groove, non-zero neutrals,
  bipolar ranges), each row template realized and measured, the accordion style realized against the
  real state (header identity, two-way expand, the named `Body` part collapsing and reopening),
  selection/focus rules for all 12 pills, and the state with and without a document — including the
  fixture-backed checks that a wired row actually moves the engine value.

Neither file shows a window. `WorkspaceTests` constructs the real `Application` on its own STA thread
and that thread then shuts down, so by the time these checks run `Application.Current` belongs to a
dead thread; the fallback parse is deliberate and says so inside a passing check name instead of
pretending to read the live resource table.

## 5. Build and run evidence

```
cd "C:\Users\roham\Documents\Projects\Retouch studio\dev-windows\wt-ui1"
dotnet build Windows/RetouchStudio.App/RetouchStudio.App.csproj -c Debug --no-incremental
  -> Build succeeded.  1 Warning(s)  0 Error(s)
     (the one warning is pre-existing: Windows/RetouchStudio.AI/WorkerClient.cs(16,24) CS0114)
dotnet run --project Windows/RetouchStudio.Tests/RetouchStudio.Tests.csproj -c Debug
  -> WINDOWS HOST TESTS: PASS (823 checks)
```

`Windows/RetouchStudio.Tests/Program.cs` also lost its pre-existing nullable warning
(`a mid-render cancel leaves a complete file` now reads the destination once), and the two suites are
registered in `Program.Main` after `WorkspaceTests.Run`, so one run is still one verdict. No warning
remains in either new file. Nothing was executed beyond the console harness.

## 6. Copy deviations recorded deliberately

The screenshot's text is not all reproducible on this host, and the honest sentence was kept rather
than the reference's claim:

- `Runs on this PC. Nothing is uploaded.` where macOS says the work happens on-device with its
  model stack — this host runs no model at all.
- Ctrl+scroll for zoom (macOS: ⌘-scroll / pinch), stated in the hint text.
- `The Windows host writes JPEG, and 16-bit PNG and TIFF, applies the nine global sliders, crop and
  orientation, and keeps the project file format shared with macOS. Exports keep only the resolution
  unless you choose to keep camera metadata, which carries the camera model and ISO. AI tools,
  healing and stickers are not part of this host yet.` — sourced as `ShellCopy.HostScopeNote` and
  referenced with `{x:Static}` so the markup cannot drift from it (a check asserts the literal is not
  typed into the window).
- Parity sentences (`parity M30: …`, `… is applied by the macOS host; this Windows build reads the
  value but cannot change it yet.`) stand in for rows the reference lets you move.
- `ErrorBrush #E2564F` stays a host-only colour (no macOS equivalent in the capture); `HelpDisabled`,
  the `Working…` literal on `BusyChip`, and the photo-overlay inks are host chrome.
- Presets is a note, not a grid: no look presets exist on this host.
- The status card's face-detection lines are pending, not asserted.

## 7. What is NOT verified

- **Pixels.** No screenshot, no measured region, no visual diff — by the headless-only order. The
  layout numbers are the reference's, the bindings are proven, but "it looks like the capture" is
  still unverified until the window is run under the owner's authorization.
- No UIA run against a live window; the automation ids are asserted on the objects, not through
  an inspector.
- Drag-and-drop onto the canvas, file dialogs, and the crop gesture are compile-and-command verified
  only (their S1 command wiring is unchanged); they need the interactive window pass.
- Font: `RsFace` lists Vazirmatn/Vazir first and falls back to Segoe — the reference's face is not
  installed on this machine, so type metrics will differ slightly.

## 8. Handoff for the screenshot window

`studioscore_core.dll` (559 104 bytes, md5 `f92a681e20b3483b35bef43bd74079b2`) sits next to the fresh
Debug output in **both** `Windows/RetouchStudio.App/bin/Debug/net10.0-windows10.0.19041.0/` and
`Windows/RetouchStudio.Tests/bin/Debug/net10.0-windows10.0.19041.0/`. It is a build artifact, never
committed, and the first harness check (`studioscore_core.dll reports ABI version 1`) proves it is the
right one. If the acceptance machine builds a different checkout, either

```
pwsh -File Tools/build-windows.ps1
```

or copy an existing build next to the outputs:

```
cp "C:/Users/roham/Documents/Projects/Retouch studio/dev-windows/wt-ui-verify/build/windows/native/studioscore_core.dll" \
   "<checkout>/Windows/RetouchStudio.App/bin/Debug/net10.0-windows10.0.19041.0/"
```

Acceptance order: (a) tree clean, (b) the two commands in §5 with `PASS (823 checks)`, (c) then — with
owner authorization to show a window — capture the four regions and compare against the macOS capture
using §1's hexes and §6's deviation list as the tolerance contract.

## 9. Remaining work (for U3)

- Screenshot pass and per-region measured colour/metric comparison; adjust the measured surface
  brushes against real pixels, not against the capture's JPEG-affected samples.
- One source of truth for the palette: the hexes are currently transcribed twice (`DesignColors`
  constants and `Themes/Shell.xaml`). The checks compare the two, which prevents drift but not
  duplication — a generated or single-sourced table would remove the class of finding.
- `InspectorSection.UnavailableReason` is now unused by the catalogue: either delete the channel or
  use it for panels switched off as a whole, so a future consumer does not read `IsWired` as
  "editable here".
- `AssemblyName` is `RetouchStudio` while `RootNamespace` is `RetouchStudio.App`, so any loose XAML
  (tools and these checks) must resolve the assembly name itself — worth aligning deliberately rather
  than by accident.
- The 12th pill (healing) has no inspector panel by design; its reason belongs on the canvas cursor
  once the interaction exists.
