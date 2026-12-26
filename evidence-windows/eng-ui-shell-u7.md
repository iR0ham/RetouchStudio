# U7 — window #8's P4: root-caused, pinned headlessly, wake half proven; no product edit was owed

Date: 2026-12-15. Branch `feature/windows-ui-parity-shell`, worktree `dev-windows/wt-ui1`,
starting HEAD `4679b62` (U6, the exe window #8 captured). All work headless: no
`RetouchStudio.exe`, no `RetouchStudio.UiTests.exe`, no window shown; `pm-gui-watchdog.stop`
left absent (verified before and after); watchdog untouched (its log still ends at TE's
`16:01:44 watchdog start pid=2544 minutes=120`); TE-owned files (`te-ui-*.ps1`, `ui-visual/`,
ledger) untouched; no macOS source edits — `git status` shows only `Windows/` test files and
this folder. `studioscore_core.dll` md5 verified `f92a681e20b3483b35bef43bd74079b2` after the
run (both output copies).

Source of findings: `te-ui-window-run-1555.md` (window #8) §4 (P4) and §5 (harness defect,
TE-owned).

## 1. Root cause of P4 — the sliders refuse because they are unwired BY DESIGN, and WPF's own peer says so

TE measured, correctly: `row.skinSmoothing / row.texturePreserve / row.skinTone /
row.skinBrightness` each report `RangeValue-IsReadOnly=True v=0`, no `Value` pattern, and
`edit ok=False path=none`. TE's hypothesis — "likely a custom control whose peer declares a
read-only range" — is disproved by the framework source (dotnet/wpf, fetched during U7):

- `Slider` uses the standard `RangeBaseAutomationPeer`. Its `IRangeValueProvider.IsReadOnly`
  is implemented as `!IsEnabled()`, and its `SetValue` throws `ElementNotEnabledException`
  while the element is disabled. There is no custom peer involved; the rows are stock WPF
  sliders reporting a stock disabled state.
- The disabled state comes from the data, not the control: `InspectorCatalog.SkinRows`
  (`Windows/RetouchStudio.Core/Design/InspectorCatalog.cs:138-151`) passes no `wired:` key,
  so each row VM gets `WiredKey=null` → `IsWired=false` → `InspectorRowVm.IsEnabled =
  IsWired && _editable` (`Windows/RetouchStudio.App/Workspace/ShellParts.cs:126`) is always
  false. The Skin section itself carries `Unavailable("Skin retouching")` → the panel prints
  "Skin retouching happens on the Mac version: this version shows the value, but cannot change
  it yet." (`InspectorCatalog.cs:246-293`).
- The engine has nothing to accept: `DocumentModel.GlobalAdjustmentNames`
  (`Windows/RetouchStudio.Core/Project/DocumentModel.cs:44-48`) is the 9 keys the Windows
  renderer draws (exposure, contrast, blacks, whites, saturation, vibrance, warmth, clarity,
  vignette). The 78-key wire format documented at `DocumentModel.cs:337-377` does carry skin
  keys, but `GlobalAdjustments.FromDocument` never renders them on Windows. Wiring the skin
  rows to a value the renderer ignores would be fake adjustability — "never left pretending to
  be adjustable" (U6 P3's own principle) — so **U7 makes no product change to the skin rows**.
  The designed refusal is the product truth, and U7 pins it headlessly so window #9's grader
  stops reading it as a defect.

**Consequence for the D8 wake half:** it is not blocked by the product. It was blocked by a
second, previously undocumented fact —

## 2. New finding — a collapsed accordion section never realizes its rows, so no UIA walk can reach them until it is expanded

A collapsed accordion body is never laid out, so its `ItemsControl` never applies the row
templates: `row.exposure`, `row.vibrance`, `row.contrast` … **do not exist in the visual tree**
(and therefore not in the live UIA tree) while Color & Light is collapsed. The Skin rows window
#8 could reach exist precisely because Skin is the launch-expanded section
(`ShellState.cs:47`: `IsExpanded = section.Id == "skin"`). The wired rows sat in a collapsed
panel while the driver probed; the reachable rows are the ones this host does not wire. Measured
directly: expanding Color & Light headlessly makes `row.exposure` findable, enabled and
UIA-writable with a document open (check P4-C below) — and without a document open it is present,
mounted, disabled and refuses writes (check P4 rest-negative). This also explains harness run 1's
4 failures (below), which is how the finding surfaced.

**Live route for TE (window #9), D8 wake half:** with a document open, expand Color & Light —
the accordion header answers ExpandCollapse/Invoke/Toggle (`d:AccordionHeader`,
`Themes/Shell.xaml:664-671`) — or navigate via the rail (`shell.OpenSection` is the product's own
route; opening one tool section closes the other panels, `ShellState.cs:343-359`). Then
`RangeValuePattern.SetValue` on any of the 9 wired sliders (`row.exposure`, `row.vibrance`,
`row.contrast`, …) writes the engine and wakes `bar.unsavedDot`. The Skin rows will keep refusing
(`ElementNotEnabledException`) — by design; grade that as the designed state (P4-F pins it), not
as a leak or a defect. Caveat for repair-7: even with `Try-EditKeys` fixed (TE §5), keyboard
arrows only operate *enabled* sliders, so the keyboard tier also needs the Color & Light expansion
first; on Skin rows it stays dead for the same `IsEnabled=false` reason the UIA tier hit.

## 3. The picker minor item (TE §5 last paragraph) — measured cause: OS-owned dialog, nothing to fix in the product

The Open/Replace pickers are stock `Microsoft.Win32.OpenFileDialog`
(`MainWindow.xaml.cs:870`, `:895`, `:1073`) — a native Win32 common dialog. Its default button is
owned by the OS shell, not by any WPF markup, so an automation driver's `InvokePattern` on it
hitting "Unsupported Pattern" is expected for a native dialog; there is no product markup defect
and no product-side fix. TE's bounded PostMessage fallback firing (`fx commit-postmessage ok=Y`)
and the document verifying afterwards (`fx verify-document-label ok=Y F01_portrait_srgb_8`) is
the correct harness behavior. Recorded, no change.

## 4. What changed (test-only), and the five new checks (919 → 924)

All in `Windows/RetouchStudio.Tests/ShellLiveTests.cs`:

1. **"with no photo open a wired slider is off and its range peer refuses the write (P4)"** —
   negative control at rest: expands Color & Light via the product route, finds `row.exposure`,
   asserts it is mounted, `IsEnabled=false`, peer `IsReadOnly=true`, and `SetValue(25)` throws
   `ElementNotEnabledException`; then restores Skin as the launch-expanded section so the window's
   opening state is unchanged.
2. **"window #8's four candidates stay read-only by design, each refused the same way, and the
   panel says why (P4)"** — with a document open, all four of TE's candidates (`row.skinSmoothing`,
   `row.texturePreserve`, `row.skinTone`, `row.skinBrightness`) are asserted off / read-only /
   refused identically, and `shell.Section("skin").Reason` carries the Mac-version sentence.
   This converts window #8's P4 measurement into a pinned contract.
3. **"with a photo open a wired slider is live and its range peer reports it writable (P4)"** —
   after expanding Color & Light with the document open: `row.exposure` mounted, enabled,
   `IsReadOnly=false`, value 0.
4. **"the range-value write an automation driver makes is the first edit, it reaches the engine,
   and it wakes the unsaved dot (D8 wake half, P4)"** — `IRangeValueProvider.SetValue(15)` on
   `row.vibrance`'s own peer: engine vibrance=15, exposure still 0, `vm.IsDirty`,
   `shell.ShowsUnsavedDot`/`ShowsEdited`, and the dot's slot refills and is mounted. This is the
   D8 wake half window #8 left NOT-EXERCISED, now exercised through the same UIA route a driver
   uses.
5. **"a second wired row takes the same route through its own peer (P4)"** — contrast via
   `SetValue(30)` → engine 30, proving the route is per-row, not a one-off.

New helpers: `SliderById` (find by automation id), `RangeProvider`
(`UIElementAutomationPeer.CreatePeerForElement(slider) as IRangeValueProvider`), `RefuseWrite`
(attempted write → exception type name). The former "first engine write keeps the dot" check was
renamed "the engine write keeps the dot awake and returns it to the tree (D8, P1)"; its assertions
are unchanged.

### Harness defect fixed along the way (U6-era, latent)

`PeerIds` walked the visual tree calling `CreatePeerForElement(current as UIElement)` — for a
visual child that is **not a UIElement**, `as` yields null and the platform call throws
`ArgumentNullException`. U6's runs never met one because only the Skin rows were ever realized in
the window tree; realizing the histogram readout's rows puts one in the tree: **a `ContainerVisual`
hosted under the readout's `Viewbox`** (measured, not guessed — see the iteration table). The walk
now guards with `current is UIElement element && …` and the fact is recorded in the helper's doc
comment. A non-UIElement visual raises no automation peer, so skipping it changes no id the checks
see.

Also kept: the `GuardedAsync` catch-all now appends the top three stack frames to the failure
message ("the live document checks ran without an exception — {Type}: {Message} @ {frames}"). That
diagnostic is what turned the opaque run-2 failure into run-3's located stack; it follows the same
pattern as the existing line-114 diagnostic and stays in.

## 5. Acceptance runs (exact commands and results)

- `dotnet build Windows/RetouchStudio.App/RetouchStudio.App.csproj -c Debug`
  → `Build succeeded.` / `0 Warning(s)` / `0 Error(s)`.
- `dotnet run --project Windows/RetouchStudio.Tests/RetouchStudio.Tests.csproj -c Debug`
  → `WINDOWS HOST TESTS: PASS (924 checks)` — floor was ≥919, net +5 (the accounting above).
  Full log: `evidence-windows/u7-harness.txt` (971 lines, zero `x` failure lines).
- `md5sum` of both `studioscore_core.dll` output copies
  (`bin/Debug/net10.0-windows10.0.19041.0/`) → `f92a681e20b3483b35bef43bd74079b2` (unchanged).
- Guards after the run: `pm-gui-watchdog.stop` absent; `tasklist | grep -ci RetouchStudio` → 0;
  watchdog log unmodified.

Harness iterations, recorded as they happened:

| run | result | cause |
|---|---|---|
| 1 | FAIL 4 of 924 | rest-negative + P4-C/D/E could not find `row.exposure`/`row.vibrance`/`row.contrast` — the collapsed Color & Light section never realizes its rows (§2). Fixed by expanding via `shell.OpenSection("inspector.tone")` + layout before searching, restoring Skin after the rest check; P4-F reordered to run first (Skin still expanded, mirroring window #8's exact conditions). This failure is what produced finding §2. |
| 2 | FAIL 1 of 912 | `ArgumentNullException: Value cannot be null. (Parameter 'element')` right after the D6 check, aborting the window group before openPeers/P4/D10/D7 (count 924→912). The catch-all had no stack info. |
| 3 | FAIL 1 of 912 | same failure, stack captured via the new diagnostic: `at System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(UIElement element)` — a null reached the platform call inside `PeerIds`'s walk (§4's latent defect). |
| 4 | PASS 924 of 924 | guarded cast in `PeerIds`; temporary instrumentation printed the skipped node: `ContainerVisual under Viewbox` at all three walk sites (rest walk: none; the readout rows realize only after the document opens). |
| 5 | PASS 924 of 924 | instrumentation removed (finding recorded in the helper's comment instead); this run is the evidence log. |

## 6. Check accounting

919 → 924, net +5: rest negative (+1), P4-F candidates (+1), P4-C writable (+1), P4-D UIA
first-edit-wakes-dot (+1), P4-E second row (+1). No check was deleted or weakened; the renamed
engine-write check keeps its assertions.

## 7. Remaining scope (unchanged by U7, owed by others)

* **Live confirmation of the D8 wake half** — proven headlessly through the real UIA peer route
  (§2 gives TE the live path); window #9's capture is still the shared evidence.
* Engine-side skin rendering (the 78-key wire format's skin keys) — a product gap requiring
  engine work; out of U7 scope and out of parity-window scope.
* Export flow, batch flow, `IsExportRunning`/`IsBatchRunning` gate arms; V10–V17 flows; M09
  Save-As; S1 "No Recent Files"; undo/redo affordances; the 36 D1 scroll-reachability advisories
  (TE §6).
* TE-owned: repair-7's `Try-EditKeys` fix (§5's caveat applies: keyboard tier needs the same
  Color & Light expansion first).

## 8. Bottom line

Window #8's P4 was a correct measurement with an incorrect diagnosis. The four skin sliders
refuse UIA writes because they are deliberately unwired (no engine keys, panel says why) and
WPF's stock peer reports `IsReadOnly=!IsEnabled()` — not a custom control, and not a fixable
defect: wiring them would be fake. The D8 wake half was never blocked by the product but by
realization: wired rows don't exist in the tree until Color & Light is expanded. U7 pins both
facts headlessly (+5 checks, 924 PASS, 0 failures), hands TE the live route for window #9,
fixes a latent `PeerIds` null-crash the new rows exposed, documents the picker item as
OS-owned, and changes no product code.

## Files changed

- `Windows/RetouchStudio.Tests/ShellLiveTests.cs` — five P4 checks, three helpers, `PeerIds`
  null-safety, `GuardedAsync` stack diagnostic, rest-state restore.
- `evidence-windows/u7-harness.txt` — the PASS 924 log (this folder, worktree-local).
- `evidence-windows/eng-ui-shell-u7.md` — this file.