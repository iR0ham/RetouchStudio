# U6 — headless product fixes for window #7's P1/P2/P3

Date: 2026-12-15. Branch `feature/windows-ui-parity-shell`, worktree `dev-windows/wt-ui1`,
starting HEAD `cc74d55` (clean). All work headless: no `RetouchStudio.exe`, no
`RetouchStudio.UiTests.exe`, no window shown, `pm-gui-watchdog.stop` left absent (verified
before and after); the watchdog and every TE-owned file (`te-ui-*.ps1`, `ui-visual/`, ledger)
untouched. `studioscore_core.dll` md5 verified `f92a681e20b3483b35bef43bd74079b2` after the
run (both output copies). No macOS source edits — `git status` shows only `Windows/` files.

Source of findings: `te-ui-window-run-1439.md` (window #7, the first live U5 matrix: 23 PNG +
23 `.uia.tsv` at 1320x860 and the client floor, `u5-contract.tsv` rows=86 pass=49 fail=23).

## Acceptance runs (exact commands and results)

- `dotnet build Windows/RetouchStudio.App/RetouchStudio.App.csproj -c Debug`
  → `Build succeeded. 0 Warning(s) 0 Error(s)`.
- `dotnet run --project Windows/RetouchStudio.Tests/RetouchStudio.Tests.csproj -c Debug`
  → `WINDOWS HOST TESTS: PASS (919 checks)` (floor was ≥912; net +7 checks for P1/P2/P3,
  full log in `evidence-windows/u6-harness.txt`).
- `md5sum` of both `studioscore_core.dll` output copies → `f92a681e20b3483b35bef43bd74079b2`.

Harness iterations, recorded as they happened:

| run | result | cause |
|---|---|---|
| 1 | FAIL 8 of 919 | two bugs in my own new helpers, not the product: `Mounted()` walked for a `Window`, but the harness only lays out `window.Content`, so the visual chain legitimately ends at the content root with a null parent; and `PeerIds()` called `CreatePeerForElement(content)` on a plain panel, which returns `null` — only element types that override the peer factory raise one. |
| 2 | FAIL 1 of 919 | the new "no printed reason line" check read `Text="{Binding GenerativeReason}"` as a bare substring, and `HelpText=` contains `Text=`. Fixed with a negative-lookbehind regex. |
| 3 | PASS 919 of 919 | — |

## P1 — collapsed gates left unrendered peers in the tree — FIXED (slot detach), headless-proven

Window #7 measured, rect-qualified, that the peer-less `Visibility` gates do **not** take the
subtree out: every `GATE-LEAK` row carried `invalid-rect w=-1 h=-1` — WPF still builds
automation peers for collapsed elements — and after a load `canvas.emptyState` was still
laid out behind the photo with a real `604x691` rect (D3). U5's D3 fix (collapsed peer-less
`Grid` gate) rested on a claim the captures disproved, so the mechanism changed.

The four gated regions now sit in `ContentControl` slots whose `Content` the code-behind takes
out of the tree when the phase closes (`MainWindow.xaml`: `DotSlot`, `EmptyStateSlot`,
`NavDockSlot`, `StatusPillSlot`; `MainWindow.xaml.cs`: `RefreshSlotPhases` + `SetSlot`, called
from the constructor and on every `PropertyChanged`). A detached subtree contributes nothing to
the visual, logical or automation tree — that is removal, not collapse. A `ContentControl`
raises no peer of its own and promotes its attached content, so the ids behave exactly as the
reference's phases:

| phase | ids present | reference anchor |
|---|---|---|
| rest (no document) | `canvas.emptyState` | `CompareCanvas.swift:690-780` empty state while `!hasImage` |
| document open | `shell.navDock`, `shell.rail`, `shell.status` | `CompareCanvas.swift:96-97`, `:113-114` dock while `hasImage‖export‖batch` |
| document open + dirty | `bar.unsavedDot` | `TopBar.swift:110-115` dot while `hasDocument && isDirty` |
| any phase | never `shell.hint`, `shell.hostStrip` | `TopBar.swift:113-117` (U5 D4, retained) |

Headless checks (all in `Windows/RetouchStudio.Tests`):

- `ShellLiveTests` window group: `Mounted()` (visual-chain climb to the content root) and
  `PeerIds()` (walk the visual tree asking every element for the peer the platform would build —
  an id is present iff its element is still mounted). At rest: empty-state slot holds the host
  and mounted; the four gated slots hold nothing; the peer walk carries `canvas.emptyState` and
  none of the gated ids. After open: slots refill (`navSlot.Content == navDock`, mounted), the
  walk carries `shell.navDock`/`shell.rail`/`shell.status` and drops `canvas.emptyState` and
  `bar.unsavedDot`. After the first engine write (`Adjustments["exposure"] = 25`): the dot slot
  refills, mounted, and the walk carries `bar.unsavedDot` — window #7's permanently
  unexercised D8 `edited` half, now exercised headlessly.
- `ShellLoadTests`: `shell.navDock`/`shell.rail`/`shell.status` dropped from the `wanted`
  id table (detached at rest — no walk reaches them); the old gate-visibility negative replaced
  by the three-way fact: slots empty, owners unreachable by any walk, peer walk clean.
- `ShellSurfaceTests`: the D3 mechanism check now follows the slot (the slot wraps the host, the
  code-behind reaches `EmptyStateSlot` and `HasDocument`) instead of a `DataTrigger`.

**Needs a live window:** the TE capture's `.uia.tsv` dumps showing the same absence/presence —
the headless walk mirrors what the platform builds, but window #8's matrix is the shared
evidence, and H7/H8 (TE-owned) still need the product decision this change implements: a
collapsed gate now genuinely leaves the tree, so `GATE-LEAK` rows should disappear rather than
be re-qualified.

## P2 — left column's action row clipped at 1320x860 — FIXED, headless-proven (geometry)

Window #7 measured `card.status` bottom 987 against a client bottom of ~969: the accent
`Open`/`Reset` row was cut mid-height in C01 and C06, while the macOS reference shows the row
complete. The overflow was the AI card's foot line (hairline rule + printed
`GenerativeReason` note, removed under P3 below — ~30-38 px against an ~18 px overflow).

`ShellLiveTests.CheckLeftRowFits` proves the arithmetic at both sizes the window can take:

- 1320x860 (reference content size): the row's rect, transformed into the left column's
  `ScrollViewer` viewport, lies wholly inside the viewport and wholly inside `card.status`,
  with no scroll — run pre-open and again inside the D7 size loop.
- 1104x661 (measured client floor, C08/C09): the row stays whole inside its card and the
  column's scroll (`ScrollToEnd`) brings it wholly into the viewport. At the floor the
  reference's own column also scrolls — `ToolPanel.swift:11-27` wraps the same three cards in
  `ScrollView(.vertical)` — so scroll reachability, not unsrolled fit, is the parity standard.

**Needs a live window:** pixels. The frames (re-shot C01/C06) must show the row complete, as
the macOS reference crop does.

## P3 — copy deviations vs the macOS reference — FIXED to the documented minimum

Reference strings read from `Sources/RetouchStudio/Models/Localization.swift` (read-only):

| item | reference | Windows now | deviation |
|---|---|---|---|
| zoom bullet (`ToolRailCatalog.FeatureZoom`, `Localization.swift:475`) | "Drag to move the photo, or pinch or ⌘-scroll to zoom" | "Drag to move the photo, or Ctrl-scroll to zoom" | ⌘→Ctrl (keyboard truth); pinch dropped — the canvas offers no pinch (`PreviewHost_MouseWheel`, `MainWindow.xaml.cs:574-597`: Ctrl+wheel zooms about the pointer, plain wheel pans when zoomed). Irreducible. |
| AI local note (`ShellCopy.AiLocalNote`, `Localization.swift:1439`) | "Runs on this Mac. Nothing is uploaded." | "Runs on this PC. Nothing is uploaded." | Mac→PC. Irreducible; kept, recorded. |
| AI card foot (TE-flagged extra line "AI editing needs the local AI models, which are not enabled in this version.") | the card ends at its controls plus the header note (`ToolPanel.swift:108-172`: `CardHeader` + chips + masks + remove button; the foot is `lock.shield` + `aiLocalNote`, which the header already carries) | foot deleted (hairline rule + printed `GenerativeReason` TextBlock) | none — this removes an addition, aligning to the reference. The reason now lives on the controls only: tooltip + `AutomationProperties.HelpText` (`MainWindow.xaml:292-297`, `:363`, `:382`, `:390-393`), which the existing surface check (GenerativeReason bound, jargon-free) still proves. |
| compare tooltip (`MainWindow.xaml:454`, cf. `Localization.swift:483`, `:32`) | "(hold Space to see the original)" phrasing kept | "Drag to move the photo, Ctrl-scroll to zoom, hold Space to see the original" | gesture clause carries the same Ctrl substitution as the bullet. |

Checks: the deviations table in `ShellSurfaceTests` now pins the new `FeatureZoom` string
(`WindowText.Contains(value) == false` — the wording lives in the catalogue, not the markup);
a new check pins that no printed `Text=` binds `GenerativeReason` (negative-lookbehind regex —
`HelpText=` contains `Text=`, measured in run 2) while tooltip and help bindings survive.

**Needs a live window:** the re-shot frames showing the AI card ending at its controls, and a
screen-reader pass confirming the reason is announced from the control's tooltip/help.

## Confirmed unchanged (no product edit was owed)

- D5/HEIC: window #7 graded PASS; `ShellCopy.DropSubtitle` still generated from
  `PromiseFormats` (JPEG, PNG, HEIC, TIFF).
- D1's "12/13 headers": TE harness bug (`$U5Sections` listed `color`; the live header is
  `inspector.tone`). All 13 headers remain visible; no markup change.
- `ModeHint` x:Name residue (D4): untouched, still mounted-unaddressed.

## Check accounting

912 → 919, net +7: rest peer walk (+1), open peer walk (+1), edited peer walk (+1),
`CheckLeftRowFits` at 1320x860 (+1) and in the D7 loop at both sizes (+2), no-printed-reason
(+1); the rewritten checks (D3 open, D6 open, D8 clean/edited, load-group negative, surface D3
mechanism) replace old ones one-for-one.

## Remaining scope for window #8 (from TE report §7, minus what U6 closed)

1. Re-shot C01/C06 at 1320x860 proving the action row is visually complete (P2 pixels).
2. `.uia.tsv` dumps proving the slot mechanism: gated ids absent at rest, present after open,
   `canvas.emptyState` absent after open, dot absent clean / present edited (P1 shared evidence).
3. AI card crop vs the reference after the foot removal (P3 pixels).
4. TE-owned H7/H8 verdict text (collapsed gates now leave the tree; `GATE-LEAK` should not
   recur) — decision belongs to TE, mechanism now shipped.
5. Tier 2/3 breadth, V10–V17 flows, M09 Save-As — untouched by U6, still owed.

## Files changed

- `Windows/RetouchStudio.App/MainWindow.xaml` — four `ContentControl` slots replacing the
  Visibility gates; AI card foot removed; tooltip HelpText aligned.
- `Windows/RetouchStudio.App/MainWindow.xaml.cs` — `_held*` fields, `RefreshSlotPhases`,
  `SetSlot`, ctor + `PropertyChanged` hooks.
- `Windows/RetouchStudio.Core/Design/ToolRailCatalog.cs` — `FeatureZoom` reworded with the
  deviation record; `AiUnavailable` retained for tooltip/help only.
- `Windows/RetouchStudio.Tests/ShellLiveTests.cs` — `Mounted`, `PeerIds`, `CheckLeftRowFits`,
  `ScrollParent`; window group rewritten to slot/peer assertions; `Shows()` deleted.
- `Windows/RetouchStudio.Tests/ShellLoadTests.cs` — `wanted` table trimmed; gate negative
  rewritten as slot-null + owners-absent + peer-walk.
- `Windows/RetouchStudio.Tests/ShellSurfaceTests.cs` — D3 mechanism check, deviations table,
  no-printed-reason check.
- `evidence-windows/u6-harness.txt` — the PASS 919 log (this folder, worktree-local).