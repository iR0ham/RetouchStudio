# U4 — shell engineering evidence (the host band removed, copy that describes the product, ids that reach an inspector)

Date: 2026-12-15. Worktree: `dev-windows/wt-ui1`, branch `feature/windows-ui-parity-shell`,
incoming HEAD `ef13372` (U3). **Headless only** — no `RetouchStudio.exe`, no
`RetouchStudio.UiTests.exe`, no GUI automation, no window shown; `pm-gui-watchdog.stop` left absent;
no image-name taskkill; no merge, tag, push to `develop`/`main`; macOS sources and the archive
read-only. Nothing in this file was produced by looking at a screen.

**The work is uncommitted.** The tree at `ef13372` plus the changes listed here is the slice; the
commit is left for the owner/leader to authorise (suggested message in §9).

Everything below came from `dotnet build`, `dotnet run`, file reads and the two evidence reports the
test engineer left (`te-ui-window-run-0517.md` and the `.uia.tsv` tree it captured).

---

## 0. The commands and what they returned

```
dotnet build Windows/RetouchStudio.Tests/RetouchStudio.Tests.csproj -c Debug
  Build succeeded.  0 Warning(s)  0 Error(s)

dotnet run --project Windows/RetouchStudio.Tests/RetouchStudio.Tests.csproj -c Debug
  ...
  WINDOWS HOST TESTS: PASS (892 checks)

dotnet build Windows/RetouchStudio.UiTests/RetouchStudio.UiTests.csproj -c Release
dotnet build Windows/RetouchStudio.{AI,AI.Tests,AI.Worker}/*.csproj -c Release
  Build succeeded. (each)
```

Full log: `evidence-windows/u4-harness.txt` — 939 lines, 892 `ok`, 0 `x`.
Baseline at `ef13372` was 881, so **+11 net assertions** (24 `Check(` call sites added, 12 removed or
folded into a rewritten one; two of the new assertions carry their own count in their name, which is
why the total moved by 11 and not by 24).

Artifacts after the run:

```
Windows/RetouchStudio.App/bin/Debug/net10.0-windows10.0.19041.0/
  RetouchStudio.exe   162,304 B  2026-12-15 09:12
  RetouchStudio.dll   238,592 B  2026-12-15 09:12   (232,960 B at U3 — the shell grew)
  studioscore_core.dll 559,104 B 2026-12-14 23:01   unchanged, so a re-capture is shell-vs-shell
```

---

## 1. The four things the second window reported, and where each landed

The report (`evidence-windows/te-ui-window-run-0517.md`) ended with: *"expose
`inspector.root` / `column.canvas` / `shell.bar` / `canvas.emptyState`"* and recorded that
`shell.hostStrip`, `bar.unsavedDot`, `card.smart`, `card.ai`, `card.status`, `canvas.viewTools` were
set in markup and absent from the captured tree, and that copy on screen said "parity M30",
"owner-gated" and "macOS host".

| Reported | Cause | This slice |
| --- | --- | --- |
| 10 ids in markup, not in the UIA tree | the id sat on a `Border`/`Grid`/`StackPanel`/`ItemsControl`, which raise no automation peer | `Windows/RetouchStudio.App/Design/ExposedElements.cs` + 22 containers re-typed in `MainWindow.xaml`; proved by §4 |
| `shell.hostStrip` missing | the band was the port's own narration, not the reference's | band deleted from markup and code-behind; its three actions moved to menu rows (§2) |
| copy naming the migration | internal vocabulary was the author's shorthand | every displayed sentence rewritten; a sweep over **291** sentences now forbids the vocabulary (§3) |
| the empty state promised 4 formats, the picker opened 7 | the sentence was typed instead of generated | generated from one list, checked three ways (§3.2) |

---

## 2. The host band is gone and its actions have an address

`shell.hostStrip` was the strip that told the reader what the port could not do. It failed on both
counts: the reference has no such strip, and its always-visible Cancel button was enabled while
nothing was running — the report's verdict on it was `NO-VISIBLE-CHANGE`.

- Deleted: the `ExposedBorder` band, its `shell.hostStrip` id, and its code-behind wiring.
  `ShellLoadTests.ExposedIds` now asserts `!owners.ContainsKey("shell.hostStrip")` against the built
  tree, not against the text of the file, and `ShellSurfaceTests.Mount` asserts the markup never
  reintroduces the id.
- Its actions went where a menu can state a condition:
  `file.cancel.batch` requires `EditorFlags.IsBatchRunning`, `file.cancel.export` requires
  `EditorFlags.IsExportRunning`, `retouch.models` opens the model manager
  (`EditorCommandCatalog.cs:137-140`, `IEditorCommandTarget.cs:43-52`,
  `WorkspaceCommand.cs:144-146`). The flags name the running state positively because the resolver
  only ever tests "these bits are set", never "this bit is clear" (`EditorCommand.cs:50-60`).
- Consequential fix in the suite: `WorkspaceTests.RecordingTarget` was still missing the three
  interface members the branch had added, which is a **build break** in the test project, not a test
  failure (it is why U3's 881 could not be reproduced without this). Adding them was not enough — the
  "every menu item runs its own handler, once" arm drove its commands from a flag set that left the
  two running bits clear, so the cancel rows never executed and the route stayed unproved. That state
  now sets both bits, with the reason written above it: coverage of the map, not a claim that the
  editor is idle and exporting at once.

---

## 3. Copy that describes the product

### 3.1 The vocabulary sweep

`Program.UsesInternalJargon` (added in this batch, `Tests/Program.cs:4519`) marks `parity`,
`owner-gated`, `this host`, `the host`, `macOS host`, `not on Windows`, `ABI`, `catalogue`,
`view model` and the matrix-row form `\b[MS]\d{1,2}\b`. The check collects **every string a surface
can display** — each `ShellCopy` literal field and static string property, every tool entry's title /
subtitle / help / reason, every inspector section's title, note and reason, every row's label and
note, every menu command's title and reason, every rail mode's title, description and reason — and
asserts two directions:

- `the 291 displayed sentences carry no internal vocabulary` (assertion floor 120, so a catalogue that
  shrinks until the sweep is vacuous fails rather than passes);
- `an unwired entry keeps its matrix citation in the parallel field, never in the copy` — every
  entry with a reason also has a non-empty `ParityRow`, and no displayed sentence matches
  `[MS]\d{1,2}`. The citation was not deleted, it was moved to the field the harness reads
  (`ToolRailCatalog.NoSkin` is the sentence, `ToolRailCatalog.NoSkinRow` is `M21`).

Boundary, stated because it is a judgement call: comments in `.xaml` and `.cs` keep the internal
vocabulary on purpose — they are the trace back to the reference. The sweep is of *displayed* values.
A literal sweep of the two files for `parity|this host|…` in attributes found nothing.

### 3.2 Formats, counts and scope

- One source: `ShellCopy.OpenFormats` is the list; `OpenFileFilter`, `OpenFormatNames` and
  `DropSubtitle` are derived from it (`ToolRailCatalog.cs:208-254`). A retyped sentence is what let
  the empty state name four formats while the picker offered seven.
- Three checks: the sentence is generated (the markup binds `{x:Static core:ShellCopy.DropSubtitle}`
  and the literal appears nowhere in the file); the filter is exactly the patterns; and the
  name↔extension pairs are a **declared table** in the test (`JPEG/jpg`, `JPEG/jpeg`, `PNG/png`,
  `HEIC/heic`, `TIFF/tif`, `TIFF/tiff`, `BMP/bmp`) — no derivation can prove a human name stands
  behind a pattern, and adding a pattern without one is the drift that starts the next report.
- HEIC is a measured exception: decoded on this machine (`u3-harness.txt`: `probe HEIC decode: kept
  (256x256)`), not encodable here (`WindowsImageCodec.cs:295-296`), so the export picker's own
  `ComboBoxItem`s in the markup are read and compared against `ExportFormatNames`, and the empty-state
  sentence is required to say nothing about saving.
- `HostScopeNote` is plain language and its numbers are looked up, not typed: the slider count in the
  sentence comes from `InspectorCatalog`'s wired colour rows (measured 9), and the same check requires
  the skin section's wired rows to be 0 — if a row loses its engine, the sentence has to change with
  it or this fails.

---

## 4. Ids that reach an inspector

### 4.1 Why the containers are subclasses

`UIElement.OnCreateAutomationPeer` returns null and nothing in `Border`, `Grid`, `StackPanel`,
`ContentControl`, `HeaderedContentControl`, `DockPanel`, `UniformGrid`, `Popup`, the shapes — or
`ItemsControl` — overrides it. Verified by reflection over `PresentationFramework`, not from memory.
For those types WPF promotes the children to the grandparent, so an `AutomationId` written on one is
dropped at the tree boundary; that is the whole of the report's "10 ids missing".

`Design/ExposedElements.cs` is `ExposedBorder`, `ExposedGrid`, `ExposedStack`, `ExposedItems` and
`ExposedDot`, each overriding only `OnCreateAutomationPeer`, plus `ExposedPeer`, which reports the
control type the markup asks for (`ToolBar` for the bar, `List` for the collections, `Text` for the
status line, `Group` for the cards, `Image` for the dot) and answers
`IsControlElementCore => true`. `ExposedDot` is a
`FrameworkElement` with one `DrawEllipse`, because `Ellipse` is sealed and cannot be given a peer; the
reference's dot is `Circle().fill(Theme.warning).frame(5,5).help(...)`
(`TopBar.swift:110-115`), i.e. a marker with a description and no pattern.

`ExposedItems` is new in this slice: the second window's own harness could not find `shell.rail` or
`shell.toasts` either, and the reason is the same rule — the U3 fix covered the panels and the shapes
and missed the collections. `MainWindow.xaml` now carries 22 exposed elements (8 `ExposedBorder`,
7 `ExposedItems`, 3 `ExposedGrid`, 2 `ExposedStack`, 2 `ExposedDot`); 10 plain `ItemsControl` remain
where nothing addresses them by id (the ten sections' row lists), which is the scoping rule: exposure
is for regions a driver names, not for every panel.

### 4.2 Three assertions, each in the place that can prove it

1. **Structural, needs no window** — `ShellSurfaceTests.Mount`:
   `no automation id is written on a type that cannot raise an automation peer`. Every id-bearing
   element in `MainWindow.xaml` and `Themes/Shell.xaml` is resolved to its CLR type through the
   document's own namespace declarations, and the type must override `OnCreateAutomationPeer` above
   `UIElement`. This catches the class of defect, including a container added later that nobody
   thought to write a case for.
2. **The tree the platform builds** — `ShellLoadTests.ExposedIds` (new `// MARK: The tree an inspector
   actually reads`): lay the loaded window's content out with `Measure`/`Arrange`/`UpdateLayout`
   (which is what makes templates and peers exist) without showing it — the "loading the window showed
   nothing" assertion still holds afterwards — index every id-bearing element, take its **real** peer,
   and assert: the element makes one; it answers with the id; `the 22 ids the capture harness addresses
   are nodes in the peer tree`.
3. **Nesting** — `each region's node sits under its container's node …`: 16 of the 22 ids are declared
   with the region they must sit under. Each pair is required in the element tree (visual parent,
   then logical, then templated), and required again through the peer tree; at rest **14 of 16**
   nested pairs descended from their container's peer, and 2 are excused on one specific fact —
   `export.run` and `row.straighten` are inside accordion sections that start shut, so their body is
   collapsed and WPF gives that subtree no peer to walk. `ShellLiveTests` drives the three patterns on
   all thirteen headers and reads a row's value back after opening, which is the half a headless pass
   cannot do. The excuse is only available when `holder.IsVisible` is false; a visible node that the
   container's peer does not reach is the flattening defect and still fails.

Two claims in the code that were wrong and are now narrower, with the reason in the file:
`peer.IsControlElement()` is asked of the `Exposed*` containers only (a framework peer gates
control-view membership on visibility, so headlessly it measures the harness, not the markup), and the
old "the id is in the markup" case was replaced by the report's own id list plus the negative for the
deleted band.

---

## 5. Honesty record — five of my own checks were wrong before they were right

1. `string.EndsWith('.', StringComparison)` does not exist; `reason[^1] == '.'` does. Rewritten.
2. `Words.Length` is not a constant, so it cannot be the bound of a `switch` pattern (CS9135). The
   count-to-word helper is now a plain guard.
3. My first name↔extension rule ("the pattern starts with the first three letters of the name") was
   false on `("JPEG", "*.jpg")` on its first run. Replaced by the declared table in §3.2. Inventing a
   derivation that "proves" a human naming decision is how a green check hides a wrong sentence.
4. The peer-tree check initially demanded `IsControlElement` of every addressed id and failed on a
   button, a text block and the menu — a visibility gate, not a product defect (§4.2).
5. `ShellSurfaceTests.Walk` matched items controls by the **local name** `ItemsControl`, so re-typing
   the rail broke the walk, not the markup: the container style's setters were judged against
   `ShellState` (`ShellState.Title does not exist`) and seven inline templates lost their item context.
   The walk now decides by CLR type, which is the same walker bug U3 recorded for container styles
   (`eng-ui-shell-u3.md` §6.4) reached from the other side. **A check that names a type instead of
   resolving one is a rename waiting to fail.**

---

## 6. Proven headlessly versus still needing a window

Proven here: 22 ids are real nodes with the right id and, where the markup names them, the right name;
14 nested pairs descend through the peer tree; no id sits on a peer-less type anywhere in the two
markup files; the band and its id are gone from both the tree and the markup; 291 displayed sentences
carry no internal vocabulary and no matrix citation; the format sentence, the dialog filter and the
export picker agree in both directions; the scope sentence's slider count is measured; every menu
route, including the two cancel rows, arrives at its own handler.

Needs a window, and is owed by the next visual run: whether the exposed regions have the **rectangles**
the report asked for (a peer exists without a pixel — the accent pill row, the three cards, the canvas
column and the status dot all need their bounds reported from the live tree); the dot's 5 px circle and
its help text on hover; `IsControlElement` for the framework controls on a shown window; the two
collapsed sections' rows reaching the tree *after* a pattern opens them; the tooltip that carries each
tool's help; the window box after DWM composition; and the reference screenshot compared region by
region. **Parity is still not asserted by this slice** — U4 changed what an inspector can address and
what a reader reads, not the measured pixel match.

---

## 7. Handoff to the capture driver

- Address the shell by these ids, all of which are now nodes: `shell.bar` (`ToolBar`), `bar.tools`,
  `bar.unsavedDot` (`Image`), `shell.hint`, `menu.bar`, `column.left`, `card.smart`,
  `card.smart.strengths`, `card.ai`, `card.ai.chips`, `card.ai.masks`, `card.status`,
  `card.status.open`, `card.status.reset`, `column.canvas`, `canvas.emptyState`, `canvas.viewTools`,
  `shell.navDock`, `shell.rail` (`List`), `shell.status`, `shell.toasts` (`List`), `canvas.bullets`,
  `canvas.openImage`, `inspector.root`, `export.run`, `row.straighten`, plus `tool.<id>` and
  `inspector.<id>` and `mode.<id>` from U3. `shell.hostStrip` must be **absent** — its presence in a
  captured tree is a regression.
- Do not derive an id from a title, and do not address a region by coordinates now that it has a node.
- For `export.run` and `row.straighten`, expand their section first (`ExpandCollapse` on the header),
  then read them under `inspector.root`; a tree captured at rest correctly omits them.
- The existing `Windows/RetouchStudio.UiTests` harness still finds some surfaces by `x:Name`
  (`FormatBox`, `ToastCard`, `ToastDismiss`) — WPF uses `x:Name` as the automation id fallback, which
  is why those work today. Migrating them to the ids above is the harness's job, not the product's,
  and its copy assertions were updated here (`this host cannot render` → `this version cannot show`) so
  it matches what the dialogs now say.
- `ModelManagerWindow.xaml` carries no automation ids at all. Its rows are reachable by name and
  control type only; if the next capture needs to address it, say which nodes and that becomes a slice.

---

## 8. Risks and what would change the verdict

- **Control view is asserted headlessly only for the shell's own containers.** If the owner authorises
  a visual window, the first thing to read out of it is `C01-empty-window.uia.tsv` again: every id in
  the §7 list should appear with `IsControlElement` true. If any does not, the visibility gate is the
  suspect, not the peer.
- **`ExposedDot` draws its own circle.** It asks for nothing in `MeasureOverride`, so its frame comes
  from the markup's `Width`/`Height`. A style that stretches it would draw an ellipse instead of a dot;
  no headless check catches a size the markup did not fix.
- **The name↔extension table pins seven patterns.** Adding AVIF, or dropping HEIC on a runner with no
  decoder, fails `the open dialog filters on exactly the formats the sentence names` by design.
- **The walker now decides items-hostness by type.** A custom control that derives from `ItemsControl`
  and is *not* meant to bind a collection would be treated as one; the cost is a false "no item
  context" message, which is loud, not silent.

## 9. Not done here

No commit, no push, no PR, no merge, no tag, no release, no gate change, no model change. No change to
the archive, the S1 branch, or another member's worktree. `Windows/RetouchStudio.UiTests/Program.cs`
was touched only for the two copy strings §7 mentions; its driver logic is the test engineer's.
No `app.manifest`, no AI inference, no new dependency.

Suggested commit (awaiting authorisation, message only — not run):

```
Give the shell regions a node, and let the copy describe the product

The second window's tree was missing ten ids because they sat on containers
that raise no automation peer; the band that narrated the port is gone and its
actions are menu rows that state when they apply.
```
