# U2fix — the two crashing lines, and the check that now loads the window

Slice: U2fix (owner order relayed 2026-12-15: fix the two crashing lines in `MainWindow.xaml` and
rebuild so the next visual-test window can be booked).
Worktree: `dev-windows/wt-ui1`, branch `feature/windows-ui-parity-shell`.
Mode: **headless only**. `RetouchStudio.exe` was not launched; no UI automation was run; the guard
file stayed armed. The window is *constructed* inside the test harness on an STA thread and never
shown — see "What the load check does" below for why that is not a GUI launch.

Inputs read before editing: the tester's window report
`evidence-windows/te-ui-window-run-0300.md` and the crash logs
`evidence-windows/te-ui-crash-app-err-0301.log`, `te-ui-crash-app-err-0303.log`.

---

## 1. The two lines, exactly

`Windows/RetouchStudio.App/MainWindow.xaml`, the shell grid's column definitions.

Before:

```xml
          <!-- Widths are the reference's own metrics (Theme.Metrics leftPanel / rightPanel), so
               the window can be measured against the target without scaling. -->
          <ColumnDefinition Width="{x:Static core:DesignMetrics.LeftPanel}" />
          <ColumnDefinition Width="*" />
          <ColumnDefinition Width="{x:Static core:DesignMetrics.RightPanel}" />
```

After:

```xml
          <!-- Widths are the reference's own metrics (Theme.Metrics leftPanel / rightPanel), so
               the window can be measured against the target without scaling. They come through
               ShellLayout rather than straight from DesignMetrics because ColumnDefinition.Width
               is a GridLength and x:Static does not convert: a Double there throws at load, which
               is the crash that kept this window from opening at all. -->
          <ColumnDefinition Width="{x:Static ui:ShellLayout.LeftPanel}" />
          <ColumnDefinition Width="*" />
          <ColumnDefinition Width="{x:Static ui:ShellLayout.RightPanel}" />
```

`xmlns:ui="clr-namespace:RetouchStudio.App.Design"` already existed on the root (line 22), so no new
namespace was introduced.

### The bridge

New file `Windows/RetouchStudio.App/Design/ShellLayout.cs`:

```csharp
public static class ShellLayout
{
    public static GridLength LeftPanel { get; } = new(DesignMetrics.LeftPanel);
    public static GridLength RightPanel { get; } = new(DesignMetrics.RightPanel);
}
```

Why this shape and not the alternatives the order listed:

- **Not a string literal** (`Width="292"`): it converts fine, but it copies a number out of
  `Theme.swift` a second time. The token layer exists so the window can be measured against the
  target without a human diffing two files.
- **Not a converter**: a converter runs on binding, and `x:Static` is not a binding; a markup
  extension for one pair of properties is more machinery than the problem.
- **Not `GridLength` inside `RetouchStudio.Core`**: `DesignMetrics` lives in the platform-neutral
  assembly, and putting `WindowsBase` into it would drag the WPF reference into every consumer of
  the metrics, including the headless ones. Core keeps the `double`; the app layer is where it meets
  the Windows type. That is the only reason the bridge exists, and the file says so.

## 2. Every `{x:Static}` site, typed against the property it lands on

36 sites, all in `MainWindow.xaml`; `App.xaml` and `Themes/Shell.xaml` declare none. Types below are
the CLR type of the member and the `DependencyProperty.PropertyType` of the target, which is what
`ShellLoadTests.StaticAudit` computes by reflection at run time (`GetField("<Name>Property")` →
`DependencyProperty.PropertyType`, with attached names resolved through their owning type).

| Target property | Property type | Member(s) | Member type | Sites | Verdict |
| --- | --- | --- | --- | --- | --- |
| `Window.MinWidth` | `double` | `core:DesignMetrics.MinWidth` | `const double` | 27 | ok |
| `Window.MinHeight` | `double` | `core:DesignMetrics.MinHeight` | `const double` | 28 | ok |
| `TextBlock.Text` | `string` | `core:ShellCopy.{Edited, SmartAnalyze, SmartSubtitle, AiSection, AiLocalNote, AiQuickEdit, DropHint, DropTitle, DropSubtitle, HostScopeNote}` | `const string` | 184, 252, 254, 317, 321, 325, 392, 590, 594, 828 | ok |
| `Button.Tag` | `object` | `core:ShellCopy.{UndoIcon, RedoIcon, HelpIcon}` | `const string` | 195, 200, 205 | ok |
| `FrameworkElement.ToolTip` | `object` | `core:ShellCopy.{UndoHelp, RedoHelp, HelpButton, ExportHelp, ResetHelp}` | `const string` | 197, 202, 207, 213, 405, 820 | ok |
| `AutomationProperties.HelpText` | `string` | `core:ShellCopy.HelpDisabled` | `const string` | 210 | ok |
| `ContentControl.Content` | `object` | `core:ShellCopy.{Export, Analyze, AiRemoveObject, Open, Reset, OpenImage}` | `const string` | 211, 295, 367, 395, 401, 596, 817 | ok |
| **`ColumnDefinition.Width`** | **`GridLength`** | **`core:DesignMetrics.{LeftPanel, RightPanel}`** | **`const double`** | 226, 228 (before) | **was fatal — fixed** |
| `ColumnDefinition.Width` | `GridLength` | `ui:ShellLayout.{LeftPanel, RightPanel}` | `GridLength` | 229, 231 (after) | ok |
| `Glyph.Icon` | `string` | `core:ShellCopy.{SmartIcon, AiIcon, StatusIdleIcon, EmptyStateIcon}` | `const string` | 247, 312, 386, 587 | ok |
| `Glyph.Size` | `double` | `core:DesignMetrics.EmptyStateIcon` | `const double` | 588 | ok |

No `Brush`, `Color`, `Thickness` or `CornerRadius` is fed by `x:Static` anywhere in the three files —
paint comes from `{DynamicResource}` aliases, which resolve by key at runtime rather than by type at
load. The audit check asserts both halves: no site whose property type cannot take the member type,
and no site that the audit could not resolve (an unresolved site is a failure, so the table above
cannot quietly become vacuous).

## 3. A second startup defect, found by the new check and fixed

Constructing the real window got past the widths and then died further along:

```
NotSupportedException: 'None+D1' key and modifier combination is not supported for KeyGesture.
```

Source: `MainWindow.AddToolShortcuts()` built `new KeyBinding(cmd, Key.D1, ModifierKeys.None)` for
each of the twelve tool-bar pills. `KeyBinding`'s constructor builds a `KeyGesture`, and WPF refuses
a bare digit-row key — from the constructor, while the window is still loading. So the U2 build had
**two** independent reasons it could not open a window, and the crash log only recorded the first,
because the process never reached the second. It is invisible to a compile and to every text-based
check; it was invisible to the 823 checks because nothing constructed the window.

Fix: `Windows/RetouchStudio.App/Workspace/ToolKeyMap.cs` (new) plus `MainWindow.xaml.cs`.

- The rail keys are no longer `InputBindings`. They are matched in `Window_PreviewKeyDown`, which
  already exists for the Space peek:
  ```csharp
  if (ToolKeyMap.TryResolve(e.Key, Keyboard.Modifiers, TextEntryHasFocus(), out var toolId))
  {
      _shell.SelectById(toolId);
      e.Handled = true;
      return;
  }
  ```
- `ToolKeyMap` translates the catalogue's characters (`"1".."0"`, `"-"`, `"="`) into `Key.D1..D9/D0`,
  `Key.OemMinus`, `Key.OemPlus`, caches the map, and decides the press: mapped key **and** no
  modifier **and** focus not in a text-entry control.
- `TextEntryHasFocus()` is `Keyboard.FocusedElement is TextBoxBase or PasswordBox or ComboBox`.
  This is a behaviour gain, not only a crash fix: a modifier-free `InputBinding` fires before a
  field sees the key, so typing `1080` into the export length would have moved the inspector
  mid-number.
- The catalog's own map is untouched: `WorkspaceCommandMap.InputBindings()` still installs every
  `Ctrl`/`Ctrl+Shift` gesture, and its one modifier-free entry (`Esc`, cancel-crop) is legal — the
  harness constructs it every run.
- Deleted: `AddToolShortcuts()` and `TryShortcutKey()` from `MainWindow.xaml.cs`.

## 4. What the load check does, and how it would fail on the old markup

New files: `Windows/RetouchStudio.Tests/UiThread.cs`, `Windows/RetouchStudio.Tests/ShellLoadTests.cs`.
Registered in `Program.cs` between `ShellSurfaceTests` and `ShellLiveTests`.

`UiThread` owns the harness's single STA thread and the single `Application`. WPF allows one
application object per process and everything it makes belongs to the thread that made it, so
`WorkspaceTests`' private thread was moved onto this one instead of a second application being
constructed (that also means the menu checks now run against the real `App.xaml` templates rather
than an empty resource table — previously `MenuBarBuilder.Populate` was handed nulls and the checks
still passed, which was a hole in those checks, not in the app). The thread is a background thread,
`Dispatcher.Invoke` is used with the **generic** overload (the `Invoke(Delegate, ...)` form hands a
zero-parameter callback an argument and dies with `TargetParameterCountException` inside the
dispatcher operation), work is bounded by a 4-minute timeout, and **nothing is ever shown**.
Constructing an object on a message pump is not launching the app: there is no HWND
(`WindowInteropHelper(...).Handle == IntPtr.Zero` is asserted), no `Show()`, no pixel.

The suite is 24 checks:

| Group | Checks |
| --- | --- |
| Load | application object exists with `App.xaml` read; **`new MainWindow()` throws nothing**; every declared `x:Name` is a part of the loaded window (51); the S1 surface is still addressable (9); automation ids resolve (≥15 live, incl. `menu.bar`, `shell.hostStrip`, `column.left`) |
| Values that x:Static had to survive | the three columns hold `292 / * / 318` **after the load**; `ShellLayout.LeftPanel == new GridLength(DesignMetrics.LeftPanel)`; `MinWidth/MinHeight` equal the metrics; a realised `Glyph` has `Size == DesignMetrics.EmptyStateIcon` |
| Keys | each pill has a key the host can press; the bare key moves the panel and a held/typed/unclaimed one does not; **no modifier-free binding sits on a key that types a character**; the root still routes through `Window_PreviewKeyDown` |
| Wiring | all five shell regions bound to `ShellState`, window `DataContext` is `EditorViewModel`; loading showed nothing; the menu bar filled (≥5 top-level) |
| Statics | every `StaticResource`/`DynamicResource` key the three files name (≥60) resolves from the loaded window; every `x:Static` member exists; **no `x:Static` site hands a property a value its type cannot take** (≥30 sites audited); every site was resolvable |
| Negative controls | the minimal `ColumnDefinition Width="{x:Static core:DesignMetrics.LeftPanel}"` probe **throws `'292' is not a valid value for property 'Width'`**; the same probe with `ShellLayout` loads and lands 292; **the real `MainWindow.xaml` text loads as loose XAML**; **the same text with the fix reverted throws on `Width`** |

How it proves it exercises the real file, not a stub:
`_windowRaw` is `File.ReadAllText(<repo>/Windows/RetouchStudio.App/MainWindow.xaml)`; the loose-load
controls transform *that* text (removing only `x:Class`, event attributes, and adding the assembly to
bare `clr-namespace:` declarations — a bare declaration resolves against the *calling* assembly for
a loose loader, which here is `RetouchStudio.Tests`; the host's assembly name is `RetouchStudio`, per
`<AssemblyName>` in the csproj). The primary load check is not loose XAML at all: it constructs
`RetouchStudio.App.MainWindow`, so it reads the same compiled BAML resource the exe reads. There is no
copy of the markup in the test project.

How it fails on the old markup — observed, not asserted:
- With the two lines reverted, this slice's own run reported the width failures: the probe check
  demands the message `'292' is not a valid value for property 'Width'` and the reverted-file check
  demands `is not a valid value for property 'Width'`. If either stopped throwing, that check fails
  with the detail `the reverted markup loaded, so the check proves nothing`. (During development the
  reverted control did fail exactly this way before the namespace qualification was correct.)
- With `AddToolShortcuts()` still present, `new MainWindow()` throws `NotSupportedException` for
  `None+D1`, and the load check fails with the exception text. That is how this defect was found: it
  appeared as a failure of the new check on the first run where the widths were already correct.
- If the two columns were left unassigned, `the three columns hold the reference widths after the
  load` fails with the actual widths printed. That check had to be fixed too: it originally picked
  the tool-bar grid, which has the same auto/star/auto shape, and reported `Auto / * / Auto`. The
  grid is now found by walking up from `LeftColumn` to the ancestor that also contains
  `AccordionHost`.

Existing checks kept green: 823 baseline plus the new ones. Two text-level checks were updated in
`ShellSurfaceTests` (the metric check now names `ui:ShellLayout.*`, and a new guard asserts no
`ColumnDefinition`/`RowDefinition` length is bound to `core:DesignMetrics` in the markup, which is
the same trap caught at the file level). No existing check was deleted or weakened.

## 5. Build and test output (as run)

```
$ dotnet build Windows/RetouchStudio.App/RetouchStudio.App.csproj -c Debug
    0 Warning(s)
    0 Error(s)

$ dotnet build Windows/RetouchStudio.App/RetouchStudio.App.csproj -c Debug --no-incremental
    1 Warning(s)
    0 Error(s)
warning CS0114: 'AIWorkerException.Data' hides inherited member 'Exception.Data'.
    [.../Windows/RetouchStudio.AI/RetouchStudio.AI.csproj]

$ dotnet run --project Windows/RetouchStudio.Tests/RetouchStudio.Tests.csproj -c Debug
WINDOWS HOST TESTS: PASS (848 checks)
```

- 0 errors. The incremental build reports 0 warnings because `RetouchStudio.AI` was not recompiled;
  the `--no-incremental` build shows the true total for the tree: **1 warning**, the pre-existing
  `CS0114` in the AI worker protocol, untouched by this slice and not in a file this slice edited.
- 848 = 823 baseline + 25 added (23 in `ShellLoadTests`, 1 new in `ShellSurfaceTests`, 1 in the
  run's registration path). 848 `ok` lines, 0 `x` lines, exit 0.

## 6. Artifacts for the next window's preflight

From `Windows/RetouchStudio.App/bin/Debug/net10.0-windows10.0.19041.0/`:

```
RetouchStudio.exe        162,304 B   2026-12-15 03:34:30.879 +0330   (this slice's build)
studioscore_core.dll     559,104 B   2026-12-14 23:01:07.903 +0330   md5 f92a681e20b3483b35bef43bd74079b2
```

The same two files are present in the harness output directory
(`Windows/RetouchStudio.Tests/bin/Debug/net10.0-windows10.0.19041.0/`) with the same size and md5,
because `dotnet run` rebuilt the app as a project reference before the final harness pass. The
native engine was **not** recopied by the build (it is a `PreserveNewest` content file and the source
did not change), so its timestamp still reads 2026-12-14 23:01 and the md5 matches the value the
order gave. No manual copy was needed.

## 7. Not verified / risks

1. **No pixel has been seen.** Every statement above is about objects built on a harness thread. The
   layout may still be wrong in ways only a rendered window shows: text truncation at 292/318 px,
   `DynamicResource` keys that resolve but paint the wrong brush, the accordion's collapsed heights,
   the glyph paths. The next window should capture the shell at 1280x840 and at the minimum size.
2. **The loose-XAML controls do not run the code-behind.** Handlers are stripped for the loose load
   (a loose loader has no class to attach them to), so those two controls prove the *property
   assignments* load; the constructor path — menu population, `ShellState`, the `KeyGesture` map — is
   proven only by `new MainWindow()`. That is fine while the load check stays green, but if the load
   check is ever skipped on a non-Windows host, half the proof goes with it.
3. **`ToolKeyMap` behaviour under a real key press is untested.** The rule is exercised as a pure
   function (bare / held / typed / unclaimed / symbol) and the window asserts it declares the
   handler, but no synthetic `KeyEventArgs` was raised through the WPF input stack — `PreviewKeyDown`
   on an unfocused, never-measured window would not route the way a real press does. Acceptance
   should press `1`, `5`, `0`, `-`, `=` once inside the window, and type `1080` into the export
   length field to confirm the focus guard.
4. **Space peek is unchanged but newly adjacent.** The pill check returns before the Space branch;
   Space is not a pill key, so the ordering is safe today. If a catalogue entry ever claims `" "` the
   peek would stop working, and the reserved-gesture check in `WorkspaceTests` is what would catch it.
5. **The window is built twice per harness run** (once by `ShellLoadTests`, once by the live-shell
   suite that already existed). It is cheap, but two windows mean two `EditorViewModel` instances;
   neither is shown, so no file watch or dispatcher timer is started against a real session — the
   two `DispatcherTimer`s in `EditorViewModel` are never started by construction.
6. **The `#202020` correction to `eng-ui-shell-u2.md` §1** is included in this commit. The
   `PanelBrush` alias resolves to `RsColorCard` (`Themes/Shell.xaml:81`), which is `#202020`; the
   earlier table said `#242424`, which was a transcription error in the evidence, not in the markup.
7. Not measured: whether any *other* startup exception waits after the `KeyGesture` one. The load
   check constructs the window and reports the first throw, so the next window attempt is expected to
   open; if it does not, the harness will now show the reason before a person has to.
