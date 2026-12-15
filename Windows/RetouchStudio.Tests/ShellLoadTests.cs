using System.Collections;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Xml;
using System.Xml.Linq;
using RetouchStudio.App;
using RetouchStudio.App.Design;
using RetouchStudio.App.Workspace;
using RetouchStudio.Core.Design;
using RetouchStudio.Core.Workspace;

namespace RetouchStudio.Tests;

/// <summary>
/// The checks that load the window, which is the half no compile and no text read could do.
///
/// On 2026-12-15 the U2 build passed 823 checks and then could not open: the markup assigns
/// <c>DesignMetrics.LeftPanel</c> to <c>ColumnDefinition.Width</c> with <c>x:Static</c>, and
/// <c>x:Static</c> hands the value to <c>SetValue</c> without running a type converter, so a
/// <see cref="double"/> landed on a <see cref="GridLength"/> property and the load threw
/// "'292' is not a valid value for property 'Width'" inside <c>Application.DoStartup</c>. Every
/// existing check was about the layer as data. Nothing asked whether the window could be built.
///
/// This file asks. It constructs the real <see cref="MainWindow"/> on the harness's UI thread and
/// never shows it, so the BAML the app will load is the BAML being proven here - the same resource
/// in the same assembly, not a transcription. Around that it audits every <c>x:Static</c> site in
/// the three markup files against the type of the property it lands on, checks that every resource
/// key the markup names actually resolves, and keeps two negative controls: the minimal probe that
/// reproduces the crash, and the real file with the fix reverted. A check that cannot be shown to
/// fail on the markup it claims to guard is not a regression check.
/// </summary>
internal static class ShellLoadTests
{
    private const string AppDir = "Windows/RetouchStudio.App";
    private const string Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private const string XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string CoreNsDecl =
        "clr-namespace:RetouchStudio.Core.Design;assembly=RetouchStudio.Core";
    // Spelled out with its assembly, which is what a loose loader needs. The markup itself omits it,
    // because the compiler resolves a bare clr-namespace against the project being compiled; inside
    // this assembly, that answer would be RetouchStudio.Tests, and the type is not there. The host's
    // assembly is named "RetouchStudio", not after its project folder - the name the loader binds is
    // the one in <c>AssemblyName</c>, and a wrong one reads as a missing type.
    private const string DesignNsDecl =
        "clr-namespace:RetouchStudio.App.Design;assembly=RetouchStudio";

    /// <summary>The assemblies the markup names types from, in the order a lookup tries them.</summary>
    private static readonly string[] MarkupAssemblies =
    {
        "RetouchStudio", "RetouchStudio.Core", "RetouchStudio.Imaging",
    };

    /// <summary>The S1 surface the earlier slices name, which the mount had to preserve.</summary>
    private static readonly string[] PreservedNames =
    {
        "MainMenu", "ModeRail", "BusyChip", "ModeHint", "ToastHost", "CompareToggle",
        "ToneSection", "CropSection", "ExportSection",
    };

    /// <summary>The regions the shell hands its state to, by the name the code-behind uses.</summary>
    private static readonly string[] ShellHosts =
    {
        "ToolRailHost", "BarStatusHost", "LeftColumn", "AccordionHost", "EmptyStateHost",
    };

    /// <summary>Cached XAML type resolution, because the same tag is asked about repeatedly.</summary>
    private static readonly Dictionary<string, Type?> TypeCache = new(StringComparer.Ordinal);

    /// <summary>Cached namespace-to-assembly answers, because reading an assembly's types is not free.</summary>
    private static readonly Dictionary<string, string?> AssemblyCache = new(StringComparer.Ordinal);

    private static string _windowRaw = "";
    private static List<Site>? _sites;

    internal static void Run()
    {
        try
        {
            UiThread.Run(RunChecks);
        }
        catch (Exception error)
        {
            Check($"the window-load checks ran on the UI thread — {Describe(error)}", false);
        }
    }

    // MARK: The load

    private static void RunChecks()
    {
        var app = Application.Current;
        Check("the harness has one application object and App.xaml is read into it",
              app is global::RetouchStudio.App.App
              && app.Resources.Contains("RsAccordion")
              && app.Resources.Contains("MenuBarHeaderTemplate"),
              app is null ? "no application object exists" : $"{app.Resources.Count} keys");

        _windowRaw = File.ReadAllText(Path.Combine(Program.RepoRoot(), AppDir, "MainWindow.xaml"));

        // 1. The line the whole slice exists for: build the window the way startup builds it.
        MainWindow? window = null;
        Exception? load = null;
        try
        {
            window = new MainWindow();
        }
        catch (Exception error)
        {
            load = error;
        }
        Check("the window's own markup loads on an STA thread without a XamlParseException",
              load is null, load is null ? null : Describe(load));
        if (window is null)
        {
            // Every check below reads the object the constructor produced. Reporting the absence
            // once is clearer than reporting fifteen dependent failures.
            Check("the remaining load checks had a loaded window to read — the constructor threw",
                  false);
            return;
        }

        // 2. That this is the file, not a stand-in: every name the markup declares is a live part.
        var declared = DeclaredNames();
        var missing = declared.Where(name => Part(window, name) is null).ToArray();
        Check("every x:Name the markup declares is a part of the loaded window",
              missing.Length == 0 && declared.Length >= 40,
              $"{declared.Length - missing.Length}/{declared.Length} resolved"
              + (missing.Length == 0 ? string.Empty : $", missing {Join(missing)}"));
        var lost = PreservedNames.Where(name => Part(window, name) is null).ToArray();
        Check("the S1 surface is still addressable on the loaded window", lost.Length == 0,
              lost.Length == 0 ? $"{PreservedNames.Length} names" : $"lost {Join(lost)}");
        var liveIds = Descendants(window)
            .Select(el => AutomationProperties.GetAutomationId(el))
            .Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
        var declaredIds = Regex.Matches(_windowRaw,
                @"AutomationProperties\.AutomationId=""([^""]+)""")
            .Select(match => match.Groups[1].Value).Distinct(StringComparer.Ordinal).Count();
        // Only the ids the walk starts from are demanded by name: an id inside a control template
        // belongs to a visual tree that does not exist until the element is measured, and this
        // window is never measured.
        var wanted = new[] { "menu.bar", "shell.hostStrip", "column.left" };
        var absent = wanted.Where(id => !liveIds.Contains(id)).ToArray();
        Check("the loaded tree carries the automation ids an inspector walk starts from",
              absent.Length == 0 && liveIds.Count >= 15,
              $"{liveIds.Count} live ids against {declaredIds} declared"
              + (absent.Length == 0 ? string.Empty : $", absent {Join(absent)}"));

        // 3. The two crashing lines, read as the values they now hold.
        var grid = ThreeColumns(window);
        Check("the three columns hold the reference widths after the load",
              grid is not null
              && grid.ColumnDefinitions[0].Width == new GridLength(DesignMetrics.LeftPanel)
              && grid.ColumnDefinitions[1].Width.IsStar
              && grid.ColumnDefinitions[2].Width == new GridLength(DesignMetrics.RightPanel),
              grid is null ? "no three-column grid was found"
                  : string.Join(" / ", grid.ColumnDefinitions
                      .Select(def => def.Width.ToString())));
        Check("the GridLength bridge carries Core's number rather than a copy of it",
              ShellLayout.LeftPanel == new GridLength(DesignMetrics.LeftPanel)
              && ShellLayout.RightPanel == new GridLength(DesignMetrics.RightPanel),
              $"{ShellLayout.LeftPanel} / {ShellLayout.RightPanel}");

        // 4. The other x:Static sites, proven as loaded values rather than as text.
        Check("the window's minimum size came through the markup as the reference's",
              Math.Abs(window.MinWidth - DesignMetrics.MinWidth) < 0.01
              && Math.Abs(window.MinHeight - DesignMetrics.MinHeight) < 0.01,
              $"{window.MinWidth} x {window.MinHeight}");
        var empty = Descendants(window).OfType<Glyph>()
            .FirstOrDefault(glyph => Math.Abs(glyph.Size - DesignMetrics.EmptyStateIcon) < 0.01);
        Check("the empty-state glyph took its size from the metric, which is a double",
              empty is not null,
              $"{Descendants(window).OfType<Glyph>().Count()} glyphs realised");

        // 5. What the load wired, and that the load stayed headless.
        var bound = ShellHosts.Where(name
            => Part(window, name) is FrameworkElement host && host.DataContext is ShellState).Count();
        Check("each mounted region is bound to the shell state the screenshot will render",
              window.DataContext is EditorViewModel && bound == ShellHosts.Length,
              $"{bound}/{ShellHosts.Length} regions bound");
        Check("loading the window showed nothing",
              !window.IsVisible && !window.IsLoaded
              && new WindowInteropHelper(window).Handle == IntPtr.Zero,
              $"visible {window.IsVisible}, loaded {window.IsLoaded}");
        Check("the menu bar filled from the application's own templates",
              Part(window, "MainMenu") is Menu menu && menu.Items.Count >= 5,
              Part(window, "MainMenu") is Menu withItems
                  ? $"{withItems.Items.Count} top-level menus" : "no menu part");

        Sizing(window);
        RailNames(window);
        ToolKeys(window);
        Keys(window);
        StaticAudit();
        NegativeControls();
    }

    // MARK: The box the shell is drawn in

    /// <summary>
    /// The window's own geometry, read off the loaded object.
    ///
    /// The first real-pixel window recorded a surface that opened 1280x840 and "refused a resize"
    /// (<c>te-ui-window-run-0340.md</c> §5.3), against a reference that opens 1320x860
    /// (<c>App.swift:207</c>). Two separate facts were folded into that one complaint. The resize half
    /// was the modal file picker switching its owner off, not <c>ResizeMode</c>, which the markup
    /// already set to <c>CanResize</c>; the size half was a literal the sources do not contain. This
    /// method pins both halves as loaded values - the property, the arithmetic that compensates the
    /// non-client frame, and the fallback that keeps the window usable on a screen smaller than the
    /// reference - because a capture pass cannot tell a deliberate 1320 from an unexamined 1280.
    /// </summary>
    private static void Sizing(Window window)
    {
        var frame = SystemParameters.WindowNonClientFrameThickness;
        var work = new Size(SystemParameters.WorkArea.Width, SystemParameters.WorkArea.Height);
        var wanted = ShellLayout.WindowSizeFor(ShellLayout.ReferenceContent, frame, work);
        Check("the window's opening box is the reference's content plus this machine's non-client "
              + "frame, which is what leaves the shell 1320x860 as the target has it",
              Math.Abs(window.Width - wanted.Width) < 0.01
              && Math.Abs(window.Height - wanted.Height) < 0.01,
              $"{window.Width:0.#}x{window.Height:0.#} against {wanted.Width:0.#}x{wanted.Height:0.#}"
              + $" (content {DesignMetrics.ContentWidth:0}x{DesignMetrics.ContentHeight:0}, frame "
              + $"{frame.Left:0.#},{frame.Top:0.#},{frame.Right:0.#},{frame.Bottom:0.#}, work area "
              + $"{work.Width:0}x{work.Height:0})");
        Check("the frame metric is a real window's frame: equal sides, a caption taller than the "
              + "border, and the overhead the first capture measured reported alongside",
              Math.Abs(frame.Left - frame.Right) < 0.01 && frame.Top > frame.Bottom
              && frame.Bottom > 0,
              $"{frame.Left:0.#},{frame.Top:0.#},{frame.Right:0.#},{frame.Bottom:0.#} against the "
              + $"16x39 of V01's tree");
        Check("the window is resizable, sizes to itself, and centres, so a capture pass can give it "
              + "the target's frame and find the shell inside it",
              window.ResizeMode == ResizeMode.CanResize
              && window.SizeToContent == SizeToContent.Manual
              && window.WindowStartupLocation == WindowStartupLocation.CenterScreen,
              $"{window.ResizeMode} / {window.SizeToContent} / {window.WindowStartupLocation}");
        // Judged on code and not on prose. The file explains the numbers it replaced - "the markup
        // had 14,14,14,10 there" is a comment, not a value WPF will read - so a check that searches
        // the raw text reports its own documentation as a violation, and a check that fails for the
        // wrong reason teaches nobody anything. XML comments come out first, and the attribute
        // pattern is anchored on the left so MaxWidth="190" stops standing in for a window size.
        var code = Regex.Replace(_windowRaw, @"(?s)<!--.*?-->", string.Empty);
        Check("the markup names the reference's own numbers and carries neither the invented size "
              + "nor the invented bottom inset",
              code.Contains("core:DesignMetrics.ContentWidth", StringComparison.Ordinal)
              && code.Contains("core:DesignMetrics.ContentHeight", StringComparison.Ordinal)
              && !Regex.IsMatch(code, @"(?<![A-Za-z])(Width|Height)=""(?:1280|840)""")
              && !code.Contains("14,14,14,10", StringComparison.Ordinal),
              "the code still says " + (Regex.Matches(code, @"(?<![A-Za-z])(Width|Height)=""\d{3,4}""")
                  .Select(match => match.Value).FirstOrDefault() ?? "no literal size")
              + ", " + (Regex.Match(code, @"Margin=""(\d+,\d+,\d+,\d+)""").Groups[1].Value));

        // The arithmetic, proven on a frame of known size rather than on the host's, which varies.
        var measured = ShellLayout.WindowSizeFor(new Size(1320, 860),
            new Thickness(8, 31, 8, 8), new Size(1920, 1080));
        Check("on a screen with room, a frame of 8,31,8,8 around 1320x860 gives 1336x899",
              Math.Abs(measured.Width - 1336) < 0.01 && Math.Abs(measured.Height - 899) < 0.01,
              $"{measured.Width:0.#}x{measured.Height:0.#}");
        var cramped = ShellLayout.WindowSizeFor(new Size(1320, 860),
            new Thickness(8, 31, 8, 8), new Size(1000, 900));
        Check("when the compensated box would not fit, the width falls back to the reference "
              + "minimum instead of growing past the screen",
              Math.Abs(cramped.Width - DesignMetrics.MinWidth) < 0.01
              && Math.Abs(cramped.Height - 899) < 0.01,
              $"{cramped.Width:0.#}x{cramped.Height:0.#}");
        var blind = ShellLayout.WindowSizeFor(new Size(1320, 860),
            new Thickness(8, 31, 8, 8), new Size(0, 0));
        Check("an unknown work area leaves the compensation alone instead of inventing a size",
              Math.Abs(blind.Width - 1336) < 0.01 && Math.Abs(blind.Height - 899) < 0.01,
              $"{blind.Width:0.#}x{blind.Height:0.#}");

        // The two insets the first capture's edges disagreed over, read as loaded values.
        var body = ThreeColumns(window);
        Check("the three columns take the reference's equal gutter, which is one token and not four numbers",
              body is not null && body.Margin == ShellLayout.BodyInset
              && body.Margin == new Thickness(DesignMetrics.Gutter),
              body?.Margin.ToString() ?? "no three-column grid was found");
        var bar = Descendants(window).OfType<Border>()
            .FirstOrDefault(el => AutomationProperties.GetAutomationId(el) == "shell.bar");
        Check("the bar sits at the top gutter with no bottom inset of its own, and pads its pills by 8",
              bar is not null && bar.Margin == ShellLayout.BarInset
              && bar.Padding == new Thickness(8, 0, 8, 0)
              && Math.Abs(bar.Height - DesignMetrics.Bar) < 0.01,
              bar is null ? "no shell.bar was found"
                  : $"{bar.Margin} / {bar.Padding} / {bar.Height}");
    }

    // MARK: What the generated lists say about themselves

    /// <summary>
    /// The three lists the window generates rather than writes out: the workspace rail, the tool
    /// pills, and the empty-state sentences.
    ///
    /// The first capture's tree named these items <c>ShellMode { Id = tone, Title = Light &amp; Color,
    /// ... }</c> and <c>BulletItem { Icon = ..., Text = ... }</c> - a plain <see cref="ItemsControl" />
    /// hands its container to UIA, and the container's name is the record's <c>ToString()</c>. That is
    /// why the window's own report could not find the rail items it was told to look for. The markup now
    /// sets a name on each container, so this walks the same nodes an inspector does: the container peer,
    /// and the id-bearing control inside it, which is where the addressable name belongs.
    /// </summary>
    private static void RailNames(Window window)
    {
        var bullets = Descendants(window).OfType<ItemsControl>()
            .FirstOrDefault(el => AutomationProperties.GetAutomationId(el) == "canvas.bullets");
        var modeRail = Part(window, "ModeRail") as ItemsControl;
        var toolRail = Part(window, "ToolRailHost") as ItemsControl;
        Check("the loaded window has the three generated lists to read names from",
              modeRail is not null && toolRail is not null && bullets is not null,
              $"modes {modeRail is not null}, tools {toolRail is not null}, "
              + $"bullets {bullets is not null}");
        if (modeRail is null || toolRail is null || bullets is null)
        {
            return;
        }

        var modeIds = ShellModeCatalog.VisibleModes().Select(mode => mode.Id).ToArray();
        var toolIds = ToolRailCatalog.Entries.Select(entry => entry.Id).ToArray();
        var toolWanted = toolIds.Select(id => "tool." + id).ToArray();
        var modeWanted = modeIds.Select(id => "mode." + id).ToArray();
        var toolSeen = Sequence(toolRail);
        var modeSeen = Sequence(modeRail);
        Check("the tool pills are the catalogue's twelve, in order, so an id a driver builds from the "
              + "catalogue is an id the tree answers",
              toolSeen.SequenceEqual(toolWanted, StringComparer.Ordinal),
              string.Join("/", toolSeen));
        Check("the workspace rail addresses its modes mode.<id>, for the same reason",
              modeSeen.SequenceEqual(modeWanted, StringComparer.Ordinal),
              string.Join("/", modeSeen));

        // The name of an item is what the first capture could not read: an unstyled container answers
        // with the record's ToString(). Each list is asked twice, once through the container the
        // markup styles and once through the automation peer that wraps it, so the check fails if
        // either route is the one that regressed, and reports which.
        var expected = new (string Label, ItemsControl Rail, string[] Names)[]
        {
            ("modes", modeRail, ShellModeCatalog.VisibleModes().Select(mode => mode.Title).ToArray()),
            ("tools", toolRail, ToolRailCatalog.Entries.Select(entry => entry.Title).ToArray()),
            ("bullets", bullets, ShellCopy.FeatureBullets.Select(bullet => bullet.Text).ToArray()),
        };
        var wrong = new List<string>();
        var peerRoute = "no";
        foreach (var (label, rail, names) in expected)
        {
            var items = Realized(rail);
            if (items.Count != names.Length)
            {
                wrong.Add($"{label}: {items.Count} containers for {names.Length} catalogue entries");
                continue;
            }
            for (var index = 0; index < items.Count; index++)
            {
                var presenter = rail.ItemContainerGenerator
                    .ContainerFromIndex(index) as ContentPresenter;
                var held = presenter is null ? null : AutomationProperties.GetName(presenter);
                if (string.IsNullOrEmpty(held) || held!.Contains('{', StringComparison.Ordinal))
                {
                    wrong.Add($"{label}[{index}]: the container says '{Trim(held ?? string.Empty)}'");
                }
            }
            var peers = UIElementAutomationPeer.CreatePeerForElement(rail)?.GetChildren()
                ?? new List<AutomationPeer>();
            if (peers.Count == names.Length)
            {
                peerRoute = peers.Count.ToString();
                var misnamed = peers.Select((peer, index) => (peer.GetName(), index))
                    .Where(entry => !string.Equals(entry.Item1, names[entry.index],
                        StringComparison.Ordinal))
                    .Select(entry => $"{entry.index}:'{Trim(entry.Item1)}'")
                    .ToArray();
                if (misnamed.Length > 0)
                {
                    wrong.Add($"{label}: the item peers answer {string.Join(",", misnamed)} "
                              + "against the catalogue's titles");
                }
            }
        }
        Check("no generated item introduces itself as a record: the containers and the item peers "
              + "both say the catalogue's own words",
              wrong.Count == 0, wrong.Count == 0
                  ? $"peer route read on {peerRoute} nodes"
                  : string.Join(" | ", wrong.Take(4)));
    }

    /// <summary>
    /// The ids the realized containers hand to a walk, in list order. A missing container or an
    /// id-less item is reported as the placeholder it produced rather than skipped, because a silently
    /// short list is the failure mode this whole method exists to catch.
    /// </summary>
    private static string[] Sequence(ItemsControl rail)
    {
        var items = Realized(rail);
        return Enumerable.Range(0, items.Count)
            .Select(index => IdOf(rail, index)).ToArray();
    }

    /// <summary>
    /// The items of a generated list, with their containers built. The window is never measured, so
    /// an <see cref="ItemsControl" />'s containers do not exist until it is put through layout - the
    /// same step the accordion checks take for a template. Nothing is shown.
    /// </summary>
    private static List<object> Realized(ItemsControl rail)
    {
        rail.Measure(new Size(960, 200));
        rail.Arrange(new Rect(0, 0, 960, 200));
        rail.UpdateLayout();
        return rail.Items.Cast<object>().ToList();
    }

    /// <summary>The addressable id of the control a realized item holds.</summary>
    private static string IdOf(ItemsControl rail, int index)
    {
        var container = rail.ItemContainerGenerator.ContainerFromIndex(index) as DependencyObject;
        if (container is null)
        {
            return "<no container>";
        }
        var target = Visuals(container).OfType<FrameworkElement>()
            .FirstOrDefault(el => AutomationProperties.GetAutomationId(el).Length > 0);
        return target is null ? "<no id>" : AutomationProperties.GetAutomationId(target);
    }

    private static IEnumerable<DependencyObject> Visuals(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var inner in Visuals(child))
            {
                yield return inner;
            }
        }
    }

    private static string Trim(string text) =>
        text.Length <= 46 ? text : text[..46] + "…";

    // MARK: The bare keys a gesture cannot carry

    /// <summary>
    /// The pill keys. WPF refuses to build a <c>KeyGesture</c> for a bare digit-row key and says so
    /// from the constructor, which is a startup crash rather than one dead shortcut; that was the
    /// second thing keeping this window from opening, once its widths loaded. The presses are
    /// matched in the window's preview handler instead, so the proof has two halves: the rule that
    /// decides a press has to be the one the acceptance tester will hit, and the window must not be
    /// carrying a modifier-free gesture on a key that types a character.
    /// </summary>
    private static void ToolKeys(Window window)
    {
        var entries = ToolRailCatalog.Entries;
        var map = ToolKeyMap.Build();
        var unmapped = entries.Where(entry => !ToolKeyMap.TryKey(entry.Shortcut, out _))
            .Select(entry => entry.Id).ToArray();
        Check("each of the twelve pills has a key the host can press",
              unmapped.Length == 0 && map.Count == entries.Count,
              unmapped.Length > 0
                  ? $"no key for {Join(unmapped)}"
                  : $"{map.Count} keys for {entries.Count} pills");

        // The rule as it will be pressed: a bare digit moves the panel, a modifier leaves the press
        // to the catalog's own gestures, and a focused field keeps its typing.
        var first = entries[0];
        var minus = entries.First(entry => string.Equals(entry.Shortcut, "-", StringComparison.Ordinal));
        var plus = entries.First(entry => string.Equals(entry.Shortcut, "=", StringComparison.Ordinal));
        var bare = ToolKeyMap.TryResolve(Key.D1, ModifierKeys.None, false, out var chosen)
                   && chosen == first.Id;
        var held = !ToolKeyMap.TryResolve(Key.D1, ModifierKeys.Control, false, out _);
        var typed = !ToolKeyMap.TryResolve(Key.D1, ModifierKeys.None, true, out _);
        var unclaimed = !ToolKeyMap.TryResolve(Key.A, ModifierKeys.None, false, out _);
        ToolKeyMap.TryResolve(Key.OemMinus, ModifierKeys.None, false, out var minusId);
        ToolKeyMap.TryResolve(Key.OemPlus, ModifierKeys.None, false, out var plusId);
        var symbol = minusId == minus.Id && plusId == plus.Id;
        Check("the bare key moves the panel, and a held, typed or unclaimed one leaves it alone",
              bare && held && typed && unclaimed && symbol,
              $"{first.Shortcut}->{chosen}, ctrl held {held}, field focused {typed}, "
              + $"unclaimed {unclaimed}, -->{minusId}, =->{plusId}");

        // Nothing may sit on a modifier-free typable key: the digits would not construct, and the
        // letters that do would take the character away from every field in the window.
        var typable = new HashSet<Key>();
        for (var digit = Key.D0; digit <= Key.D9; digit++)
        {
            typable.Add(digit);
        }
        for (var letter = Key.A; letter <= Key.Z; letter++)
        {
            typable.Add(letter);
        }
        typable.UnionWith(new[]
        {
            Key.OemMinus, Key.OemPlus, Key.OemPeriod, Key.OemComma, Key.OemSemicolon,
            Key.OemQuotes, Key.OemQuestion, Key.OemBackslash, Key.OemPipe, Key.OemTilde,
            Key.Space,
        });
        var bareGestures = window.InputBindings.OfType<InputBinding>()
            .Select(binding => binding.Gesture as KeyGesture)
            .Where(gesture => gesture is not null)
            .Select(gesture => gesture!)
            .Where(gesture => gesture.Modifiers == ModifierKeys.None && typable.Contains(gesture.Key))
            .Select(gesture => gesture.Key.ToString())
            .ToArray();
        Check("no modifier-free binding sits on a key that types a character",
              bareGestures.Length == 0,
              bareGestures.Length > 0
                  ? string.Join(",", bareGestures)
                  : $"{window.InputBindings.Count} bindings carry the catalog's gestures");
        Check("the window routes these presses through the handler that has the rule",
              _windowRaw.Contains("PreviewKeyDown=\"Window_PreviewKeyDown\"", StringComparison.Ordinal),
              "the root declares the handler the rule lives in");
    }

    // MARK: Keys the markup names

    /// <summary>
    /// Every resource key the three files name, checked against what the loaded window can reach.
    /// A <c>StaticResource</c> that misses throws during the load, so the successful construction
    /// above already proves those; a <c>DynamicResource</c> that misses does not throw at all - it
    /// paints nothing and waits for a change that never comes - so it is named here.
    /// </summary>
    private static void Keys(Window window)
    {
        var markup = MarkupFiles();
        var used = markup.SelectMany(pair => Regex.Matches(pair.Text,
                    @"\{(?:Static|Dynamic)Resource\s+([A-Za-z0-9_.]+)\}")
                .Select(match => match.Groups[1].Value))
            .Distinct(StringComparer.Ordinal).OrderBy(key => key, StringComparer.Ordinal).ToArray();
        var defined = new HashSet<string>(markup.SelectMany(pair => Regex.Matches(pair.Text,
                    @"x:Key=""([^""]+)""").Select(match => match.Groups[1].Value)),
                StringComparer.Ordinal);
        var silent = used.Where(key => !defined.Contains(key)
            && window.TryFindResource(key) is null
            && Application.Current?.TryFindResource(key) is null).ToArray();
        Check("every resource key the markup names is defined somewhere it can reach",
              silent.Length == 0 && used.Length >= 60,
              $"{used.Length} keys named"
              + (silent.Length == 0 ? string.Empty : $", unreachable {Join(silent)}"));

        // The same question for x:Static: a member the code does not have is a load-time throw, and
        // naming it here says which file and line, which the parser does not.
        var ghosts = Sites(markup).Where(site => site.MemberType is null)
            .Select(site => $"{site.File}:{site.Line} {site.Expression}")
            .ToArray();
        Check("every x:Static member exists in the code the assembly carries",
              ghosts.Length == 0,
              $"{ghosts.Length} unresolved: {Join(ghosts)}");
    }

    // MARK: The x:Static type audit

    /// <summary>
    /// Each <c>x:Static</c> site in the markup, compared with the type of the property it lands on.
    /// This is the class the crash belonged to: the value and the property both exist, the compile
    /// is happy because the markup is not typed, and the load throws. The audit resolves the
    /// property through its dependency property, so an attached property and a plain one are the
    /// same question, and it reports the pair rather than a count.
    /// </summary>
    private static void StaticAudit()
    {
        var sites = Sites(MarkupFiles());
        var offenders = sites
            .Where(site => site.MemberType is not null && site.PropertyType is not null
                           && !site.PropertyType!.IsAssignableFrom(site.MemberType))
            .Select(site => $"{site.File}:{site.Line} {site.Element}.{site.Attribute} takes a "
                            + $"{site.PropertyType!.Name} and x:Static hands it a "
                            + $"{site.MemberType!.Name}")
            .ToArray();
        var unread = sites.Where(site => site.MemberType is null || site.PropertyType is null)
            .Select(site => $"{site.File}:{site.Line} {site.Element}.{site.Attribute}")
            .ToArray();
        Check("no x:Static site hands a property a value its type cannot take",
              offenders.Length == 0 && sites.Count >= 30,
              $"{sites.Count} sites audited"
              + (offenders.Length == 0 ? string.Empty : $", wrong {Join(offenders)}"));
        Check("every x:Static site in the markup was readable well enough to type-check",
              unread.Length == 0, unread.Length == 0 ? "all sites resolved" : $"unreadable {Join(unread)}");
    }

    private sealed record Site(string File, string Line, string Element, string Attribute,
                               string Expression, Type? MemberType, Type? PropertyType);

    private static List<Site> Sites((string File, string Text)[] markup)
    {
        if (_sites is not null)
        {
            return _sites;
        }
        var sites = new List<Site>();
        foreach (var (file, text) in markup)
        {
            var doc = Parse(text);
            if (doc?.Root is null)
            {
                continue;
            }
            var decls = Declarations(doc);
            foreach (var el in doc.Root.DescendantsAndSelf())
            {
                foreach (var attr in el.Attributes().Where(attr => !attr.IsNamespaceDeclaration
                             && attr.Value.Contains("{x:Static", StringComparison.Ordinal)))
                {
                    var expression = Regex.Match(attr.Value,
                        @"\{x:Static\s+([A-Za-z0-9_]+):([A-Za-z0-9_.]+)\.([A-Za-z0-9_]+)\s*\}");
                    var owner = ElementType(el, decls);
                    Type? memberType = null;
                    Type? propertyType = null;
                    if (expression.Success)
                    {
                        memberType = MemberType(expression.Groups[1].Value,
                            expression.Groups[2].Value, expression.Groups[3].Value, decls);
                        propertyType = owner is null
                            ? null : PropertyType(owner, attr.Name);
                    }
                    sites.Add(new Site(file, Line(el), el.Name.LocalName, attr.Name.LocalName,
                        expression.Success ? expression.Value : attr.Value,
                        memberType, propertyType));
                }
            }
        }
        return _sites = sites;
    }

    // MARK: Negative controls

    /// <summary>
    /// Proof that the checks above are not decorative. The first pair is the mechanism in isolation:
    /// the same <c>x:Static</c> the window was given, on the same property, loaded and rejected. The
    /// second pair is the real file: the markup as it stands loads, and the markup with the fix
    /// reverted throws the width error the crash log recorded.
    /// </summary>
    private static void NegativeControls()
    {
        var raw = ProbeMarkup("core:DesignMetrics.LeftPanel",
            $"xmlns:core=\"{CoreNsDecl}\"");
        Exception? rawError = null;
        try
        {
            XamlReader.Load(XmlReader.Create(new StringReader(raw)));
        }
        catch (Exception error)
        {
            rawError = error;
        }
        Check("the old shape is proven fatal, not merely disfavoured — a raw double on "
              + "ColumnDefinition.Width throws the crash log's message",
              rawError is not null
              && AllMessages(rawError).Contains("'292' is not a valid value for property 'Width'",
                    StringComparison.Ordinal),
              rawError is null ? "the probe loaded, so the mechanism is not what the log said"
                  : Describe(rawError));

        var bridged = ProbeMarkup("app:ShellLayout.LeftPanel",
            $"xmlns:app=\"{DesignNsDecl}\"");
        Exception? bridgeError = null;
        GridLength landed = default;
        try
        {
            landed = ((Grid)XamlReader.Load(XmlReader.Create(new StringReader(bridged))))
                .ColumnDefinitions[0].Width;
        }
        catch (Exception error)
        {
            bridgeError = error;
        }
        Check("the same probe accepts the bridge and lands the reference width",
              bridgeError is null && landed == new GridLength(DesignMetrics.LeftPanel),
              bridgeError is null ? landed.ToString() : Describe(bridgeError));

        // The real file, with the handlers the loose loader cannot bind removed. The transformation
        // is the same on both texts, so it cannot be what makes one of them load.
        var loadable = LoadableMarkup(_windowRaw);
        Exception? currentError = null;
        try
        {
            _ = XamlReader.Load(XmlReader.Create(new StringReader(loadable)));
        }
        catch (Exception error)
        {
            currentError = error;
        }
        var reverted = loadable
            .Replace("ui:ShellLayout.LeftPanel", "core:DesignMetrics.LeftPanel",
                StringComparison.Ordinal)
            .Replace("ui:ShellLayout.RightPanel", "core:DesignMetrics.RightPanel",
                StringComparison.Ordinal);
        Exception? revertedError = null;
        try
        {
            _ = XamlReader.Load(XmlReader.Create(new StringReader(reverted)));
        }
        catch (Exception error)
        {
            revertedError = error;
        }
        Check("the window's own markup loads as loose XAML, so the file itself is what is proven",
              currentError is null, currentError is null ? null : Describe(currentError));
        Check("the same file with the fix reverted throws on the width, which is how the "
              + "regression is caught rather than asserted",
              revertedError is not null
              && AllMessages(revertedError).Contains("is not a valid value for property 'Width'",
                    StringComparison.Ordinal),
              revertedError is null ? "the reverted markup loaded, so the check proves nothing"
                  : Describe(revertedError));
    }

    private static string ProbeMarkup(string width, string extraNamespace) =>
        "<Grid xmlns=\"" + Presentation + "\" xmlns:x=\"" + XamlNs + "\" " + extraNamespace + ">"
        + "<Grid.ColumnDefinitions>"
        + "<ColumnDefinition Width=\"{x:Static " + width + "}\" />"
        + "</Grid.ColumnDefinitions></Grid>";

    /// <summary>
    /// The window markup in a form a loose loader accepts: no <c>x:Class</c>, and no event
    /// attributes, because a handler needs the code-behind the loader does not compile. Those two
    /// removals are all that is taken away. One thing is added: each <c>clr-namespace:</c> that the
    /// markup leaves unqualified is spelled out with its assembly, because the compiler resolves the
    /// short form against the project it is compiling and this loader would resolve it against the
    /// test assembly. No property, binding, style or layout value is touched, and neither change can
    /// alter what a property accepts - which is what the pair of checks around it demonstrates by
    /// running both texts through this same transformation.
    /// </summary>
    private static string LoadableMarkup(string text)
    {
        // Qualified in the text, before it is parsed: an XML tree scopes its elements at parse time,
        // so editing a declaration afterwards leaves every <c>ui:</c> element bound to the old URI.
        var doc = XDocument.Parse(QualifyDeclarations(text));
        doc.Root!.Attributes()
            .Where(attr => attr.Name.LocalName == "Class" && attr.Name.NamespaceName == XamlNs)
            .Remove();
        var decls = Declarations(doc);
        foreach (var el in doc.Root!.DescendantsAndSelf().ToList())
        {
            var owner = ElementType(el, decls);
            if (owner is null)
            {
                continue;
            }
            foreach (var attr in el.Attributes().Where(attr => !attr.IsNamespaceDeclaration)
                         .ToList())
            {
                if (IsEvent(owner, attr.Name))
                {
                    attr.Remove();
                }
            }
        }
        return doc.ToString();
    }

    /// <summary>
    /// Every unqualified <c>clr-namespace:</c> declaration in the text, with the assembly that
    /// carries it named. Only declarations whose value ends there are touched, so a declaration that
    /// already names its assembly is left exactly as the file wrote it.
    /// </summary>
    private static string QualifyDeclarations(string text) =>
        Regex.Replace(text, @"clr-namespace:([A-Za-z0-9_.]+)""", match =>
            AssemblyFor(match.Groups[1].Value) is { } name
                ? $@"clr-namespace:{match.Groups[1].Value};assembly={name}"""
                : match.Value);

    private static bool IsEvent(Type owner, XName attr)
    {
        // An x:-prefixed attribute is a loader directive, never an event. An unprefixed one is in
        // no XML namespace at all, which is how XAML writes a plain property or event.
        if (attr.NamespaceName == XamlNs)
        {
            return false;
        }
        var target = owner;
        var name = attr.LocalName;
        if (name.Contains('.'))
        {
            var parts = name.Split('.', 2);
            var attached = NamedType(parts[0]);
            if (attached is null)
            {
                return false;
            }
            target = attached;
            name = parts[1];
        }
        return target.GetEvent(name, BindingFlags.Public | BindingFlags.Instance
                                       | BindingFlags.Static) is not null;
    }

    // MARK: Markup and type helpers

    private static (string File, string Text)[] MarkupFiles()
    {
        var dir = Path.Combine(Program.RepoRoot(), AppDir);
        return new[]
        {
            ("MainWindow.xaml", File.ReadAllText(Path.Combine(dir, "MainWindow.xaml"))),
            ("App.xaml", File.ReadAllText(Path.Combine(dir, "App.xaml"))),
            ("Themes/Shell.xaml", File.ReadAllText(Path.Combine(dir, "Themes", "Shell.xaml"))),
        };
    }

    private static XDocument? Parse(string text)
    {
        try
        {
            return XDocument.Parse(text, LoadOptions.SetLineInfo);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static string Line(XElement el) =>
        el is IXmlLineInfo info && info.HasLineInfo() ? info.LineNumber.ToString() : "?";

    private static string[] DeclaredNames()
    {
        var doc = Parse(_windowRaw);
        if (doc?.Root is null)
        {
            return Array.Empty<string>();
        }
        return doc.Root.DescendantsAndSelf()
            .Select(el => el.Attributes().FirstOrDefault(attr => attr.Name.LocalName == "Name"
                        && attr.Name.NamespaceName == XamlNs)?.Value)
            .Where(name => name is { Length: > 0 }).Select(name => name!)
            .Distinct(StringComparer.Ordinal).ToArray();
    }

    private static Grid? ThreeColumns(Window window)
    {
        // The grid that holds the two outer regions, found by walking up from one of them and asking
        // whether the other is inside it. The bar's grid has the same shape - auto, star, auto - and
        // is the first one the tree yields, so reading whichever grid has three definitions would
        // report the shell's widths as unset while the window is correct.
        if (Part(window, "LeftColumn") is not DependencyObject left)
        {
            return null;
        }
        var right = Part(window, "AccordionHost") as DependencyObject;
        for (DependencyObject? current = LogicalTreeHelper.GetParent(left);
             current is not null;
             current = LogicalTreeHelper.GetParent(current))
        {
            if (current is Grid grid && grid.ColumnDefinitions.Count == 3
                && (right is null || IsInside(grid, right)))
            {
                return grid;
            }
        }
        return null;
    }

    private static bool IsInside(DependencyObject root, DependencyObject node)
    {
        for (DependencyObject? current = node; current is not null;
             current = LogicalTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, root))
            {
                return true;
            }
        }
        return false;
    }

    private static object? Part(Window window, string name)
    {
        var found = window.FindName(name);
        if (found is not null)
        {
            return found;
        }
        // A name the loader kept in the field rather than the name scope is still the part; both
        // routes are read so the check is about the element, not about which one WPF chose.
        var field = window.GetType().GetField(name, BindingFlags.Instance
                      | BindingFlags.NonPublic | BindingFlags.Public);
        return field?.GetValue(window);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject node)
            {
                continue;
            }
            yield return node;
            foreach (var inner in Descendants(node))
            {
                yield return inner;
            }
        }
    }

    /// <summary>The root element's namespace declarations, prefix to URI, default prefix as "".</summary>
    private static Dictionary<string, string> Declarations(XDocument doc)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var attr in doc.Root!.Attributes().Where(attr => attr.IsNamespaceDeclaration))
        {
            var prefix = attr.Name.LocalName == "xmlns" ? string.Empty : attr.Name.LocalName;
            map[prefix] = attr.Value;
        }
        return map;
    }

    private static string PrefixFor(string nsUri, IReadOnlyDictionary<string, string> decls) =>
        decls.FirstOrDefault(pair => pair.Value == nsUri).Key ?? string.Empty;

    /// <summary>
    /// The project assembly that carries <paramref name="clrNamespace"/>, or null when none does.
    /// Looked up rather than assumed, because the answer is what makes a bare <c>clr-namespace:</c>
    /// declaration mean the same thing to this loader as it does to the compiler.
    /// </summary>
    private static string? AssemblyFor(string clrNamespace)
    {
        if (AssemblyCache.TryGetValue(clrNamespace, out var known))
        {
            return known;
        }
        foreach (var name in MarkupAssemblies)
        {
            var assembly = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(candidate => candidate.GetName().Name == name);
            if (assembly is not null && SafeTypes(assembly).Any(type =>
                    string.Equals(type.Namespace, clrNamespace, StringComparison.Ordinal)))
            {
                return AssemblyCache[clrNamespace] = name;
            }
        }
        return AssemblyCache[clrNamespace] = null;
    }

    /// <summary>
    /// A CLR declaration with its assembly spelled out. Types the compiler finds in the project it is
    /// compiling have to be named exactly here, because this code runs in the test assembly and a
    /// loose loader reads an unqualified declaration as a reference to the calling one.
    /// </summary>
    private static string QualifiedUri(string uri)
    {
        var match = Regex.Match(uri, @"^clr-namespace:([^;]+)$");
        if (!match.Success || AssemblyFor(match.Groups[1].Value) is not { } name)
        {
            return uri;
        }
        return $"{uri};assembly={name}";
    }

    /// <summary>
    /// The CLR type a tag names, resolved the way the loader resolves it: by parsing the element on
    /// its own with the file's declarations. A name that cannot be parsed is reported rather than
    /// guessed at, because a type the loader cannot find is itself a load failure.
    /// </summary>
    private static Type? ElementType(XElement el, IReadOnlyDictionary<string, string> decls)
    {
        var key = el.Name.NamespaceName + "|" + el.Name.LocalName;
        if (TypeCache.TryGetValue(key, out var cached))
        {
            return cached;
        }
        var prefix = PrefixFor(el.Name.NamespaceName, decls);
        var tag = prefix.Length == 0 ? el.Name.LocalName : $"{prefix}:{el.Name.LocalName}";
        var declsText = string.Join(" ", decls.Select(pair => pair.Key.Length == 0
            ? $@"xmlns=""{QualifiedUri(pair.Value)}"""
            : $@"xmlns:{pair.Key}=""{QualifiedUri(pair.Value)}"""));
        Type? type = null;
        try
        {
            type = XamlReader.Parse($"<{tag} {declsText} />")?.GetType();
        }
        catch (Exception)
        {
            // Abstract, content-required, or not a type at all. The audit says so in its own check.
            type = null;
        }
        TypeCache[key] = type;
        return type;
    }

    private static Type? NamedType(string name) =>
        AppDomain.CurrentDomain.GetAssemblies()
            .Where(assembly => assembly.GetName().Name
                               is "PresentationFramework" or "PresentationCore" or "WindowsBase")
            .SelectMany(SafeTypes)
            .FirstOrDefault(type => type.Name == name
                                    && type.Namespace?.StartsWith("System.Windows",
                                        StringComparison.Ordinal) == true);

    private static IEnumerable<Type> SafeTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException error)
        {
            return error.Types.Where(type => type is not null).Select(type => type!);
        }
    }

    private static Type? MemberType(string prefix, string typeName, string member,
                                   IReadOnlyDictionary<string, string> decls)
    {
        if (!decls.TryGetValue(prefix, out var uri))
        {
            return null;
        }
        var type = ClrType(uri, typeName);
        if (type is null)
        {
            return null;
        }
        return type.GetMember(member, BindingFlags.Public | BindingFlags.Static) switch
        {
            [FieldInfo field, ..] => field.FieldType,
            [PropertyInfo property, ..] => property.PropertyType,
            _ => null,
        };
    }

    private static Type? ClrType(string uri, string typeName)
    {
        // "clr-namespace:X;assembly=Y" is the shape the markup uses; the short form is legal too.
        var ns = Regex.Match(uri, @"clr-namespace:([^;]+)").Groups[1].Value;
        var assembly = Regex.Match(uri, @"assembly=([^;]+)").Groups[1].Value;
        if (ns.Length == 0)
        {
            return null;
        }
        var full = $"{ns}.{typeName}";
        if (assembly.Length == 0)
        {
            // The short form is what the project's own markup uses. The compiler reads it as "this
            // assembly"; here it has to be read as "the assembly that actually has that namespace".
            return AssemblyFor(ns) is { } owner
                ? AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(candidate => candidate.GetName().Name == owner)?.GetType(full)
                : Type.GetType(full);
        }
        return Type.GetType($"{full}, {assembly}")
              ?? AppDomain.CurrentDomain.GetAssemblies()
                  .FirstOrDefault(candidate => candidate.GetName().Name == assembly)
                  ?.GetType(full);
    }

    private static Type? PropertyType(Type owner, XName attr)
    {
        if (attr.NamespaceName == XamlNs)
        {
            // x:Name, x:Key and friends are loader directives, not properties with a type.
            return typeof(string);
        }
        var target = owner;
        var name = attr.LocalName;
        if (name.Contains('.'))
        {
            var parts = name.Split('.', 2);
            var attached = NamedType(parts[0]);
            if (attached is null)
            {
                return null;
            }
            target = attached;
            name = parts[1];
        }
        var dp = target.GetField(name + "Property", BindingFlags.Public | BindingFlags.Static)
                   ?.GetValue(null) as DependencyProperty;
        if (dp is not null)
        {
            return dp.PropertyType;
        }
        return target.GetProperty(name, BindingFlags.Public | BindingFlags.Instance
                                       | BindingFlags.Static)?.PropertyType;
    }

    // MARK: Reporting

    private static void Check(string name, bool condition, string? detail = null)
    {
        if (condition)
        {
            Program.Check(name, true);
            return;
        }
        Program.Check(detail is { Length: > 0 } ? $"{name} — {detail}" : name, false);
    }

    private static string Join(IEnumerable<string> values) =>
        string.Join(", ", values.Take(6));

    /// <summary>The exception chain as one short line, innermost last.</summary>
    private static string Describe(Exception error)
    {
        var text = new StringBuilder();
        for (var current = error; current is not null; current = current.InnerException)
        {
            text.Append(current.GetType().Name).Append(": ")
                .Append(Clean(current.Message)).Append(" <- ");
        }
        var joined = text.ToString(0, Math.Max(0, text.Length - 4));
        return joined.Length <= 320 ? joined : joined[..320] + "…";
    }

    private static string AllMessages(Exception error)
    {
        var text = new StringBuilder();
        for (var current = error; current is not null; current = current.InnerException)
        {
            text.Append(current.Message).Append('\n');
        }
        return text.ToString();
    }

    private static string Clean(string message) =>
        Regex.Replace(message, @"\s+", " ").Trim();
}
