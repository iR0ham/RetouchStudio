# U3 — shell engineering evidence (accordion automation, section inventory, window box, rail ids, geometry)

Date: 2026-12-15. Worktree: `dev-windows/wt-ui1`, branch `feature/windows-ui-parity-shell`,
incoming HEAD `14c0270`, Draft PR #172. Order: PM seq 66, **headless only** — no `RetouchStudio.exe`,
no `RetouchStudio.UiTests.exe`, no GUI automation; `pm-gui-watchdog.stop` left absent; no
image-name taskkill; no merge, tag, push to `develop`/`main`; macOS sources and the archive read-only.

Implementation commit: **`26dc906`** ("Make the accordion headers actionable, and fix what the first
window measured"), on top of `14c0270`. This file and `u3-harness.txt` follow it as a second commit.

Everything below was produced with `dotnet build`, `dotnet run`, file reads and the capture files the
first window left behind. No window was opened by this slice.

---

## 0. The two commands and what they returned

```
dotnet build Windows/RetouchStudio.App/RetouchStudio.App.csproj -c Debug
  Build succeeded.
      0 Warning(s)
      0 Error(s)

dotnet run --project Windows/RetouchStudio.Tests/RetouchStudio.Tests.csproj -c Debug
  ...
  WINDOWS HOST TESTS: PASS (881 checks)
```

Full log: `evidence-windows/u3-harness.txt` (881 `ok` lines, 0 `x` lines, 928 lines).
Baseline at `14c0270` was 848. **33 checks added, 0 removed** — 33 added `Check(` call sites
(16 in `ShellLiveTests.cs`, 13 in `ShellLoadTests.cs`, 4 in `ShellSurfaceTests.cs`), each of which
executes once, which is exactly the 848 → 881 delta.

Artifacts after the run:

```
Windows/RetouchStudio.App/bin/Debug/net10.0-windows10.0.19041.0/
  RetouchStudio.exe   162,304 B  2026-12-15 04:54
  RetouchStudio.dll   232,960 B  2026-12-15 04:54
  studioscore_core.dll 559,104 B 2026-12-14 23:01   md5 f92a681e20b3483b35bef43bd74079b2
```

The native core is unchanged from the build the first window used, so a re-capture compares shell
against shell. The newest app-layer source edit is 04:38 and the managed assemblies are 04:54, so the
shipped binaries contain every change in this file.

---

## 1. Item 1 — the accordion headers had no pattern, and no working click

**Two defects, not one.** The Code Reviewer's report (`evidence-windows/cr-ui-visual-review-0340.md`)
listed the missing ExpandCollapse pattern and treated the headers as "toggleable via TogglePattern".
That half is wrong, and the capture itself is the proof: the same headers could not be opened by a
press either.

1. `RsAccordion`'s header was a plain `ToggleButton`. A framework toggle answers `Toggle` and nothing
   else, so `ExpandCollapse` returned "Unsupported Pattern" for all thirteen sections.
2. `ToggleButton.OnClick()` is `OnToggle(); base.OnClick();` — it writes the bound `IsChecked`
   **before** the command runs. `ShellState.Expand` then inverts the state it was just handed, so the
   two-way binding and the command cancelled each other out: a press left the panel exactly where it
   was. A header driven by a pattern client that only set the state worked, which is why the state
   checks in U2 passed while the panel was dead to a pointer.

**Fix.** `Windows/RetouchStudio.App/Design/AccordionHeader.cs` (new): a `ToggleButton` subclass that
suppresses the self-write (`OnToggle` is empty), keeps the two-way binding and the command, and whose
own peer answers `ExpandCollapse`, `Invoke` and `Toggle` as one press — all three mean "press this
header", which is what the reference's single `Button(action: toggle)` is
(`InspectorView.swift:1107`). It raises `ExpandCollapse` property-change notifications from
`OnPropertyChanged(IsChecked)` so a client that was already watching hears a rail entry or a shortcut
open the panel, not only a pointer.

**Proven headlessly** (`ShellLiveTests.AccordionPeers`, plus two static guards):

- `each of the thirteen section headers answers ExpandCollapse, Invoke and Toggle to a UIA client`
- `the pattern's state is the section's state` / `a header says its section's title to the automation tree, not its type name`
- `a UIA Expand opens that panel and closes the one that was open` / `a UIA Collapse shuts it again`
- `the invoke a pointer's press takes opens the panel - the click path, not just the state`
- `the toggle pattern opens a shut panel as well, so all three routes mean one press`
- negative control: `a bare ToggleButton - what the header used to be - still answers no ExpandCollapse, so the pattern is this subclass's work and not a framework default`
- the inversion reproduced on purpose: `write-the-bound-state-then-run-the-command leaves the panel shut, which is the inversion the suppressed self-write removes` and `the same command on its own opens it, so the state was never the problem`
- `the header the markup mounts is the automation subclass, and its peer is its own`
- `the sentence that used to sit under the title is still where the reference puts it - a tooltip for a pointer and help text for a reader`

Not claimed: that a UIA client *receives* the property-changed event. WPF suppresses peer events while
no client is attached, so a headless harness cannot observe them; the guard there is a source-level
assertion that the notification is raised from the property change rather than from the pattern call.
That needs a real window.

## 2. Item 2 — "Art" and "Analysis" are not missing; the driver searched for the wrong strings

The reference's inspector is generated from an enum:

```swift
// live-clone/Sources/RetouchStudio/Views/InspectorView.swift:1185-1196
enum Panel: String, CaseIterable, Identifiable {
    case presets, skin, shape, eyes, makeup, color, looks, body, background, art, analysis
}
// InspectorView.swift:19-21  ScrollView { VStack(spacing: 0) { ForEach(Panel.allCases) { PanelRow(...) } } }
// InspectorView.swift:13     @State private var open: Set<Panel> = [.skin]
```

and its English titles (`Models/Localization.swift:1117-1131`, `:363`, `:393`) are
Presets, Skin, Shape, Eyes & Teeth, Makeup, Color & Light, Looks, Body, Background, **Stickers**
(`artTitle`), **Face Analysis** (`analysisTitle`).

`Windows/RetouchStudio.Core/Design/InspectorCatalog.cs:242-296` carries those eleven, in that order,
with those titles and subtitles verbatim (`InspectorCatalog.cs:268-272` for Stickers / Face Analysis),
and exposes them as `AppleSections`. The Windows host then mounts **thirteen** accordion sections: the
reference eleven plus `crop` and `export`, which this host has and macOS does not — they are declared
last, in-source, with the reason written next to them (`InspectorCatalog.cs:274-288`).

So the capture's "missing Art and Analysis" is a driver artifact: the sections are addressed as
`inspector.art` / `inspector.analysis` and titled "Stickers" / "Face Analysis"; the run looked for the
literal words "Art" and "Analysis" as names. Nothing to fix in the app.

The real defect under that heading was that generated containers introduced themselves as
`BulletItem { … }` / `ShellMode { … }`. Fixed with `ItemContainerStyle` name setters and proven by
`ShellLoadTests.RailNames` (see item 4).

## 3. Item 3 — the window box, and why it "refused a resize"

- `MainWindow.xaml` hardcoded a 1280×840 box. The reference's box is
  `.defaultSize(width: 1320, height: 860)` with `.frame(minWidth: 1120, minHeight: 700)`
  (`App.swift:205-207`, `EditorView.swift:23`).
- V01's own tree measured the frame cost: the tree ran 1264 wide inside a 1280-wide window and the
  first content row began 31 px below the top of the frame — **16 px across, 39 px down** of
  non-client overhead, at **100 % scaling** (V01 bounds are 1 DIP = 1 px, so no `app.manifest` change
  is warranted; that was checked and rejected).
- `DesignMetrics.ContentWidth/Height = 1320/860` are now the declared box in markup, and the
  constructor grows it by `SystemParameters.WindowNonClientFrameThickness`, falling back to the
  reference minimum when the compensated box would not fit `SystemParameters.WorkArea`.
- "Refuses a resize" was not `ResizeMode` (it was already `CanResize`): the capture ran while a modal
  owned the window. `RETOUCHSTUDIO_NO_DIALOG` suppresses the startup dialog; the close path still
  shows a `MessageBox` when the document is dirty, so **resize must be verified by a non-UIA route**
  (Win32 `MoveWindow`/`SetWindowPos` or a drag) inside the window.

Checks: `the window's opening box is the reference's content plus this machine's non-client frame`,
`the frame metric is a real window's frame`, `the window is resizable, sizes to itself, and centres`,
`the markup names the reference's own numbers and carries neither the invented size nor the invented
bottom inset`, plus three pure-arithmetic proofs of `ShellLayout.WindowSizeFor`
(1320×860 + 8,31,8,8 on 1920×1080 → 1336×899; work area 1000×900 → 1120×899; unknown work area leaves
the compensation alone).

## 4. Item 4 — rail ids exist; the driver built a name that never was

Real ids: `tool.<catalogue id>` for the twelve tool pills (`ShellParts.cs:38`) and `mode.<id>` for the
workspace rail. `shell.rail.item.kin` is a substring construction ("kin" from "skin") and was never an
id. The genuine defect was the unnamed generated containers.

`ShellLoadTests.RailNames` now realises the three generated lists and asserts:
`the tool pills are the catalogue's twelve, in order, so an id a driver builds from the title is not
needed`; `the workspace rail addresses its modes mode.<id>, for the same reason`;
`no generated item introduces itself as a record: the containers and the item peers both answer with
the reference's own words` — read through **two** routes (container `AutomationId`/`Name` and
`UIElementAutomationPeer.CreatePeerForElement(rail).GetChildren()`), so it cannot pass vacuously.

## 5. Item 5 — geometry: what was already right, what was corrected, what is still suspected

Audited against the mounted Swift sources and found **already correct**: bar height 52
(`TopBar.swift:38`), top gutter 8 and gutters 14 (`EditorView.swift:20-22`), panels 292 / 318
(`Theme.Metrics.leftPanel/rightPanel`), card radius 18 and stroke 0.75, the row's 4×4 tint dot and
6 pt label spacing (`Components.swift:305-317`).

Corrected in this slice, each with a source line behind it:

| # | deviation | evidence | change |
|---|---|---|---|
| 1 | body grid bottom inset was 10 | `EditorView.swift:21-22` pads trailing and bottom with the same `gutter` | `ShellLayout.BodyInset = new Thickness(DesignMetrics.Gutter)` (14 on all four sides) |
| 2 | bar inner padding was 10 | `TopBar.swift:37` `.padding(.horizontal, 8)` | `RsBar` padding `8,0` |
| 3 | bar carried its own bottom inset | the gap under the bar is the outer `VStack` spacing (`EditorView.swift:11`), which the body grid's top margin already supplies | `ShellLayout.BarInset` bottom = 0 |
| 4 | AI card offered the chips above its instruction | `ToolPanel.swift:107-137` orders header → instruction → preset row | markup reordered, guarded by `the AI card states the selected action before it offers the chips` |
| 5 | **every section header printed a second line (the hint) under its title** | `InspectorView.swift:1105-1152` is the whole header row, and it hands the hint to `.help("\(panel.title) — \(panel.hint)")` at `:1143` — a tooltip, never a second line — while `evidence-windows/ui-visual/reference/ref-right_col.png` shows one line per header: "Presets" and "Skin" have nothing beneath either | hint removed from `RsSectionHeaderTemplate`, re-exposed as `ToolTip` + `AutomationProperties.HelpText` on the header |
| 6 | shut chevron pointed sideways, stayed faint when open | `InspectorView.swift:1133-1139`: `Icon(name: "chevron.down", size: 13.5)` with `.foregroundStyle(isOpen ? Theme.accent : Theme.faint)` (`:1134`) and `.rotationEffect(.degrees(isOpen ? 180 : 0))` (`:1135`) — down when shut, up in accent when open | trigger now keyed on the open state, angle 180, ink `RsAccent`, glyph size 13.5 |

(5) is the largest single contributor to the right column's edge mismatch: thirteen phantom text rows
pushed every card below the first two out of register with the target.

**Still suspected, deliberately not changed without a pixel measurement** — this is the list the next
window should settle:

1. **Header row height.** The source says `.frame(height: 44)` (`InspectorView.swift:1139`, applied
   after `.padding(.horizontal, 16)` at `:1138`); the
   reference crop measures a header band nearer 36 pt (card top ≈ y 205, divider ≈ y 278 in a
   640-px-wide crop of a 318-pt column at ≈2.01 px/pt). The two disagree, so the number needs a real
   measurement before the shell adopts one. Mine is content-driven (`Chrome Padding="0,7"`).
2. **Divider inset.** In the crop the hairline under a shut header starts left of the title, so it is
   inset less than 16 pt; mine inherits the card's 16 pt padding on both sides.
3. **Header tint dot and header reset glyph.** The reference draws a 5×5 accent dot and a
   13 pt `arrow.counterclockwise` in a 20×20 frame in the *header* when the panel holds work
   (`InspectorView.swift:1109-1112` for the 5×5 dot, `:1120-1128` for the reset glyph). Mine has
   neither; the per-row dot matches
   (`Components.swift:307-310`). Adding them needs a section-level modified flag that row changes
   invalidate, which is wiring this slice did not attempt.
4. **Row pitch inside an open panel.** Reference `VStack(spacing: 12)` with `.padding(.bottom, 16)`
   (`InspectorView.swift:1146` spacing 12, `:1149-1150` the padding); mine uses a 9 pt bottom margin
   per row. Unmeasured against the
   target's slider rows.
5. **Native chrome.** The reference hides the title bar (`App.swift:153-156`
   `titleVisibility = .hidden`, `.fullSizeContentView`) and has no Windows-style caption; the host
   window carries a caption + menu bar + host strip, which is the ≈31 px vertical offset V01 measured.
   Removing chrome is a window-style change and is an owner decision (CR P3), not a silent edit.
6. **Glyph inventory.** SF Symbols (`chevron.down`, `arrow.counterclockwise`) versus the host's drawn
   marks; the first capture's `edgeIoU` 0.205 is dominated by stroke-level differences that only a
   pixel pass can attribute.
7. **Status card placement and the "Runs on this PC" line** (the reference says "Mac"); the export
   pill's label colour.

## 6. Things this slice broke, and how they were caught

Honesty record — all three were my own new checks failing, not pre-existing ones:

1. An XML comment placed **inside** the `<Window …>` start tag: `MC3000: Name cannot begin with the
   '<' character … XML is not valid`. XML forbids comments between attributes. Moved above the root
   element. Build then reported 0 warnings / 0 errors.
2. `typeof(AccordionHeader).GetMethod("OnToggle")` returned null because `Type.GetMethod(string)` only
   surfaces public members and both overrides are `protected`. The check now passes
   `BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public`.
3. The "no invented literals" check failed on **its own file's explanation**: the comment recording
   that the markup "read 14,14,14,10" contains the string the check forbids, and the diagnostic regex
   matched `MaxWidth="190"` as if it were a window size. The assertions now run on comment-stripped
   markup with a left-anchored attribute pattern.
4. A pre-existing binding-walk check started failing once container-name setters were added, because
   `ShellSurfaceTests.Walk` judged `ItemsControl.ItemContainerStyle` setters against the object that
   owns the collection instead of the item the container wraps. That was a **walker bug**, not a markup
   bug: the runtime behaviour was already proven by `RailNames`. The walk now re-scopes a container
   style exactly as it re-scopes an inline `DataTemplate`, which removes the five false positives
   without loosening any other rule.

## 7. Proven headlessly versus still needing a real window

Proven here: the three patterns and their behaviour on all thirteen headers; the section inventory and
order against `Panel.allCases`; the export gate both ways (`CanStartExport` is false with no document
and true after a load, with the `PropertyChanged` it needs); the twelve tool ids and the mode ids in
catalogue order; the container naming through two routes; the window box arithmetic, `ResizeMode`,
`SizeToContent`, `WindowStartupLocation`; the insets and paddings as loaded values; the header's
one-line grammar and chevron trigger.

Needs a window: the rendered header height and divider inset (§5 items 1-2); the chevron's on-screen
direction and colour; the tooltip actually appearing; UIA property-change *delivery*; real drag-resize
while no dialog owns the window; the 1320×860 content box after DWM composition; glyph-by-glyph edge
comparison; the close-path export gate, which shows a `MessageBox`.

## 8. For the capture driver (Test Engineer)

- Address sections by `inspector.<id>` and tools by `tool.<id>`, workspace entries by `mode.<id>`; do
  not derive ids from titles. `inspector.root` is the accordion host.
- The header is now the actionable node: it supports ExpandCollapse / Invoke / Toggle, its Name is the
  title and its HelpText is the hint. Prefer the pattern over a coordinate click.
- Drop `RETOUCHSTUDIO_NO_DIALOG` for the resize probe and verify resize through Win32, not UIA, then
  re-add it for the close probe.
- Report region rectangles from the live tree (not screenshot pixels) for the header band, the divider
  x-origin, and the row pitch, so §5's remaining items become numbers instead of arguments.
- Re-capture empty at 1320×860 content, then skin-expanded, then presets-expanded, then the AI card.

## 9. Scope not covered

No window-chrome change (owner decision), no header tint dot or header reset glyph (needs a
section-level modified flag), no `app.manifest` (100 % scaling proven from V01), no change to the S1
branch or worktree, no AI inference or model downloads, no merge, no tag, no release.
