# U1 — visual shell parity: design layer, glyph registry, shell state

Engineer: Full-stack engineer. Date: 2026-12-14. Branch `feature/windows-ui-parity-shell`
(worktree `dev-windows/wt-ui1`), stacked on `feature/windows-workspace-nav` (S1, Draft #171).
Base of this Draft PR: `feature/windows-workspace-nav`.

Constraints honoured: nothing was launched. `dotnet build` was run against the App project as a
compile check only, and the test runner is the headless console suite. No GUI exe, no UI
automation, no `taskkill`, no writes to `develop`/`main`, no macOS source touched, no new package
references, no weights, no inference.

## Commits

| SHA | What it carries |
| --- | --- |
| `fc46e35` | Core: `Design/DesignTokens.cs` (colour, metric, radius, type, motion) and the `ToolRailCatalog` / `InspectorCatalog` / `GenerativeCards` / `ShellCopy` catalogues. |
| `b9e60e6` | App: `Themes/Shell.xaml` style layer merged into `App.xaml`, `Design/GlyphCatalog.cs`, `Design/ShellControls.cs`, `Workspace/ShellParts.cs`, `Workspace/ShellState.cs`. 2015 insertions across 8 files. |

## What is implemented

### 1. Token, style, typography and vector-icon layer — DONE

`Windows/RetouchStudio.Core/Design/DesignTokens.cs` publishes the macOS numbers once, as constants:
every hex is the conversion of a `Theme.swift` RGB fraction (bone `#F6F6F6`, background `#1D1D1D`,
panel `#242424`, inset `#2E2E2E`, raised `#383838`, accent `#DFF57A`, accent ink `#1B2105`, sky
`#8FC8F8`, card hairline bone at 8.5 % `#16F6F6F6`, groove bone at 14 % `#24F6F6F6`, zero tick bone
at 22 % `#38F6F6F6`), with the `.opacity` percentages kept as names so a check can assert the
layering rule rather than a string. Metrics and radii are the reference's own: bar 52, gutter 14,
left column 292, right column 318, header padding 16, tool pill 46×34 with a 19 pt glyph, bar
button 32 with radius 9, card radius 18 with a 0.75 hairline, slider knob 12 over a 4 pt groove with
a 22 pt hover halo, filled button 38, secondary button 34, chip 28, empty-state mark 54.

`Windows/RetouchStudio.App/Themes/Shell.xaml` renders those numbers as WPF resources under
`Rs`-prefixed keys so nothing in the S1 resource set is shadowed: the palette, the type scale
(15 / 14.5 / 12.5 / 12 / 11.5 / 11 / 10.5 with `Typography.NumeralAlignment=Tabular` on every
read-out), `RsCard`, `RsHairline`, `RsToolPill`, `RsBarAction`, `RsExportPill`, `RsFilled`,
`RsFilledSky`, `RsSecondary`, `RsChip`, `RsStatusChip`, `RsCardTile`, `RsSlider` (fill measured from
the row's neutral value, so a bipolar row grows outward from the tick, as `BipolarSlider` does),
`RsAccordion`, and the row templates `RsSliderRow`, `RsNoteRow`, `RsColorWellRow`, `RsReadoutRow`,
`RsFeatureBullet`. `App.xaml` merges the dictionary; the existing keys are byte-identical.

`Windows/RetouchStudio.App/Design/GlyphCatalog.cs` draws 38 marks as `PathGeometry` on the 24-unit
grid. 28 are transcriptions of `LineIcon.swift` calls made through `GlyphPen`, a port of the private
Swift `Pen` DSL with the same fluent shape and the same quad→cubic conversion at two thirds, so a
reviewer can compare a Windows glyph against the macOS one line by line: sparkles, bandage,
face.smiling, eye, paintpalette, camera.filters, film, crop, wand.and.stars, wand.and.rays, mouth,
hand.draw, arrow.uturn.backward/forward, arrow.counterclockwise, arrow.down.to.line.compact,
arrow.up.left.and.arrow.down.right, minus/plus.magnifyingglass, rectangle.split.2x1, face.dashed,
arrow.left.and.right, chevron.down, xmark.circle, checkmark.circle.fill,
exclamationmark.triangle.fill, photo, photo.on.rectangle.angled. Ten more are host drawings for the
SF Symbols this machine has no path for (figure.stand, person.and.background.dotted, star.circle,
viewfinder, questionmark.circle, lock.shield, checkmark, xmark, magnifyingglass, info.circle). No
emoji and no text glyph appears anywhere in the layer: `Glyph.OnRender` either strokes a geometry or
draws a dashed empty frame, which makes a missing mark visible in a screenshot instead of silently
substituting a character.

### 2. Shell state, wired honestly — DONE (as state)

`Workspace/ShellParts.cs` and `Workspace/ShellState.cs` build the twelve pills in bar order with
their keys `1…=`, and the eleven reference accordion sections in source order, from the catalogues.
A slider row that has a live property writes straight through to the `AdjustmentItem` the renderer
reads, so the label, the track and the read-out cannot disagree with the engine; the read-out reuses
`AdjustmentItem.ValueText` and reproduces the macOS signed/unsigned grammar for the display rows.
Undo, redo and a project load call `RefreshEngineValues()` so the text is the engine's number, not
the last one a pointer left behind.

Selection is navigation: an unwired tool pill still selects, and the section it opens says why its
rows are read-only (parity M18/M21–M32 quoted from the parity file). Editing requires both an
engine behind the row and a photo open — nine tone sliders, straighten and the export controls have
one. The Smart Analyze and AI Edit surfaces exist with the reference's own defaults (70 and 100) and
carry the owner-gated reason on their face; `ShellCopy.AppleLocalNote` exists only so a check can
prove the Mac sentence is not what the Windows card says.

## Build and test evidence

```
dotnet build Windows/RetouchStudio.App/RetouchStudio.App.csproj -c Debug
  -> Build succeeded.  0 Warning(s)  0 Error(s)     (compile only; the exe was not run)

dotnet run --project Windows/RetouchStudio.Tests/RetouchStudio.Tests.csproj -c Debug
  -> WINDOWS HOST TESTS: PASS (513 checks)
```

Two notes on that evidence, so it is read correctly:

- The 513 checks construct `new RetouchStudio.App.App()` on an STA thread, which loads `App.xaml`
  and therefore parses and resolves the merged `Themes/Shell.xaml`. The pass is proof the new
  resource layer loads; it is not proof of how anything looks.
- The first run in this worktree aborted with `DllNotFoundException: studioscore_core`. That is the
  native engine not having been built in `wt-ui1`, not a code defect. `studioscore_core.dll` was
  copied from the sibling S1 worktree into `wt-ui1`'s `bin` output for the local run. It is a build
  artifact outside version control; nothing was committed to work around it.

## What remains for an exact screenshot match

1. **The shell is not mounted.** `MainWindow.xaml` is still the S1 layout. The bar, the left cards,
   the centre empty state and the accordion exist as resources and view state, with nothing binding
   them yet. Until this commit lands, a screenshot shows the S1 shell — the shapes and copy of the
   reference are not on screen. This is the single remaining gap, it is the next commit, and it
   cannot be trusted as "done" until it is both built and seen.
2. **Headless checks over the new catalogues are not written yet.** Section order, the twelve pills,
   per-section slider names, glyph-registry completeness against `IconKeys` + `ChromeIconKeys` +
   `FeatureBullets`, token hexes and the empty-state sentences are all assertable from the state
   layer and none of them is asserted yet.
3. **Behaviour relocation.** Rotate, flip, compare, models, batch and cancel currently live in the S1
   toolbar. The reference has no such strip, so mounting means moving them onto the canvas overlay;
   the S1 command catalogue and menu must stay intact while that happens.
4. **Unverified by construction:** fonts (Vazirmatn/Vazir are not Windows system faces, so the list
   is a preference order and the shell must not assume the first one resolved), spring curves
   (recorded as durations and damping in `DesignMotion`, mapped onto WPF easing rather than
   reproduced), the travelling capsule behind the selected pill (SwiftUI `matchedGeometryEffect`;
   the pill halo is static until the mount proves the layout), and the real rendering of each glyph.

## Deviations recorded deliberately

- "Runs on this Mac" → "Runs on this PC" (`ShellCopy.AiLocalNote`).
- "Pinch or ⌘-scroll to zoom" → "Drag to move the photo, or hold Ctrl and scroll to zoom".
- The empty-state subtitle lists JPEG, PNG, TIFF and BMP instead of HEIC, because this host's open
  filter has no HEIC.

Each is a sentence that would be false on Windows; all three are in this file rather than only in a
resource, so a reviewer sees them without reading the diff.

## Suggested acceptance for the screenshot window

- Region order: floating bar, left column (Smart Analyze, AI Edit, status), centre canvas card with
  its empty state, right accordion with Skin open.
- Check the pill count and that the selected pill's ink is the window colour, not white.
- Check that an unwired section shows its parity sentence rather than a live-looking dead slider.
- Report any character-shaped glyph: none is intended, so one is a defect.
