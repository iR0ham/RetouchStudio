using System.Collections;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml;
using RetouchStudio.App;
using RetouchStudio.App.Design;
using RetouchStudio.App.Workspace;
using RetouchStudio.Core.Design;
using RetouchStudio.Core.Project;

namespace RetouchStudio.Tests;

/// <summary>
/// The live half of the shell checks: the same markup the surface file reads as text, loaded as
/// real WPF objects on an STA thread with nothing shown.
///
/// A design layer that never parses, a template whose resource reference misses at run time, a
/// converter the markup asks the wrong question of, or an accordion header that does not carry its
/// section's identity to an automation walk are all invisible to a compile. They are also exactly
/// the failures that turn the next screenshot window into a blank panel, so they are tested here
/// rather than discovered by eye. No window is shown: an element is measured and arranged, which
/// is enough for its template to instantiate, for its bindings to evaluate, and for an attached
/// property to take the value the markup gave it. The one group that needs the mounted window -
/// the document gates, which window #6's D3, D6, D7, D8 and D10 are all about - builds the real
/// MainWindow on the harness's UI thread, where the application's resources live, and reads it the
/// same way: measured, arranged, never shown.
/// </summary>
internal static class ShellLiveTests
{
    private const string AppDir = "Windows/RetouchStudio.App";

    /// <summary>
    /// The S1 keys the styles written before this slice name, with the token each one has to
    /// resolve to. Asserting the pair, rather than the literal again, is what proves the aliasing
    /// rather than restating it.
    /// </summary>
    private static readonly (string Legacy, string Token, string Expected)[] Aliases =
    {
        ("ShellBrush", "RsColorShell", "#FF1D1D1D"),
        ("PanelBrush", "RsColorCard", "#FF202020"),
        ("LineBrush", "RsColorSeparator", "#FF3A3A3A"),
        ("TextBrush", "RsColorText", "#FFF2F2F2"),
        ("MutedBrush", "RsColorMuted", "#FFA3A3A3"),
        ("AccentBrush", "RsColorAccent", "#FFDFF57A"),
        ("SkyBrush", "RsColorSky", "#FF8FC8F8"),
    };

    /// <summary>
    /// The RGB triplets of the near-miss colour family the accent fix retired, without their alpha:
    /// the old family reused the same hues at other opacities (#CC0B0D0F scrim, #F2191C1F chip
    /// ground), and a guard keyed on the eight-digit string would miss a variant. None may reach a
    /// live brush.
    /// </summary>
    private static readonly string[] Retired =
    {
        "C8F135", "17191B", "212528", "32383D", "98A2AA", "101214", "1E242A", "191C1F", "0B0D0F",
        "7FD4F5", "1B1F22", "E8A33D", "252A2E", "2E353A", "DDE3E8", "E9ECEF",
    };

    private static ResourceDictionary Table { get; set; } = null!;
    private static ShellState Shell { get; set; } = null!;
    private static EditorViewModel Model { get; set; } = null!;

    internal static void Run(string root)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            async void Execute()
            {
                try
                {
                    await ExecuteOnSta(root);
                }
                catch (Exception error)
                {
                    failure = error;
                }
                finally
                {
                    dispatcher.InvokeShutdown();
                }
            }
            dispatcher.InvokeAsync(Execute);
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromMinutes(4)))
        {
            Program.Check("the live shell checks returned within four minutes — the STA thread "
                          + "never came back, so a template or a document open hung", false);
            return;
        }
        if (failure is not null)
        {
            var where = string.Join(" <- ", (failure.StackTrace ?? string.Empty)
                .Split('\n').Take(4).Select(line => line.Trim()
                    .Replace("at RetouchStudio.Tests.", string.Empty)
                    .Replace(" in C:\\Users\\roham\\Documents\\Projects\\Retouch studio"
                             + "\\dev-windows\\wt-ui1\\Windows", string.Empty)));
            Program.Check($"the live shell checks ran without an exception — {failure.GetType().Name}"
                          + $": {failure.Message} @ {where}", false);
        }
    }

    /// <summary>
    /// The live half, on the thread the dispatcher objects belong to. Each group is guarded so one
    /// failing template reports itself and still lets the rest of the shell be read.
    /// </summary>
    private static async Task ExecuteOnSta(string root)
    {
        Table = LiveTable(out var provenance);
        Check($"the live checks have a parsed design layer to work with — built from {provenance}",
              Table.Contains("RsAccordion") && Table.Contains("RsRowTemplates"));

        var fixture = Path.Combine(Program.RepoRoot(), "Tests", "Corpus", "Fixtures",
                                   "F01_portrait_srgb_8.png");
        // The shell the window mounts is built from the same view model the menu and the rail use,
        // so these checks exercise the object the screenshot will be taken of, not a stand-in.
        Model = new EditorViewModel();
        Shell = new ShellState(Model);

        try
        {
            Guard("resource table", Resources);
            Guard("converter", Converters);
            Guard("row template", Templates);
            Guard("accordion", Accordion);
            Guard("selection", Selection);
            Guard("accordion automation", AccordionPeers);
            if (File.Exists(fixture))
            {
                await GuardedAsync(async () => await WithDocument(root, fixture));
                // Window #6's D3, D6, D7, D8 and D10 are all about what the shell looks like once a
                // photo is open: the gates that key regions to the document, the dot that appears with
                // the first edit, the bands that must not overlap, the card's own copy. The state half
                // above proves the facts; this group proves the mount - the real window, built on the
                // harness's UI thread where the application's resources live, with the fixture open in
                // its own view model, laid out at the reference's size and at the minimum, and read.
                await GuardedAsync(async () => await UiThread.RunAsync(
                    () => WindowWithDocument(root, fixture)));
            }
            else
            {
                Check("the portrait fixture was present for the live document checks — "
                      + $"{fixture} was not found", false);
            }
        }
        finally
        {
            // C4-B: opening the fixture above fires the adoption refresh, and under
            // the opted-in environment that launches a real contained worker and
            // creates an owned scratch root under %TEMP%. This view model was
            // previously never disposed, so its worker was killed at process exit
            // and the root was left behind - one of the two deterministic
            // shutdown=null leak births the host opted-in suite measured. The
            // window half disposes its own view model in WindowWithDocument.
            await Model.DisposeAiAsync();
        }
    }

    /// <summary>
    /// The live resource table, from the application object when it can be reached from this
    /// thread and otherwise from the same two files parsed here. The menu checks build the real
    /// <see cref="App"/> on their own thread, and a resource dictionary belongs to the thread that
    /// made it, so the fallback is not a workaround for a defect - it keeps the assertion about the
    /// markup rather than about which thread got there first.
    /// </summary>
    private static ResourceDictionary LiveTable(out string provenance)
    {
        if (Application.Current is global::RetouchStudio.App.App app)
        {
            try
            {
                if (!app.Resources.Contains("RsFace"))
                {
                    app.InitializeComponent();
                }
                if (app.Resources.Contains("RsAccordion"))
                {
                    provenance = "the application object's own table";
                    return app.Resources;
                }
            }
            catch (Exception)
            {
                // The application object is owned by a dispatcher that has already shut down.
                // Falling through is the honest answer; nothing in the product is being excused.
            }
        }

        var dir = Path.Combine(Program.RepoRoot(), AppDir);
        var (shellAttrs, shellBody) = DictionaryParts(File.ReadAllText(
            Path.Combine(dir, "Themes", "Shell.xaml")));
        var appText = File.ReadAllText(Path.Combine(dir, "App.xaml"));
        var (appAttrs, appBody) = DictionaryParts(appText);
        // The application's own prefixes - ws for the workspace view models - are declared on the
        // Application root, where the window's loader can see them, so a parse of the body alone
        // would report the prefix as undeclared.
        appAttrs += " " + Regex.Match(appText, "<Application\\b([^>]*)>").Groups[1].Value;
        // The application merges the shell by pack path, which needs a running application, so the
        // two bodies are laid into one dictionary here in the order the window reads them. The S1
        // keys are StaticResource aliases of the shell's colours, so a parse that saw only the
        // application body would fail on them rather than prove anything about the layer.
        appBody = new Regex("<ResourceDictionary\\.MergedDictionaries>.*?</ResourceDictionary"
                            + "\\.MergedDictionaries>", RegexOptions.Singleline)
            .Replace(appBody, string.Empty);
        var combined = "<ResourceDictionary" + Namespaces(shellAttrs, appAttrs) + ">"
            + shellBody + appBody + "</ResourceDictionary>";
        var dictionary = (ResourceDictionary)XamlReader.Load(XmlReader.Create(
            new StringReader(Qualify(combined))));
        provenance = "Themes/Shell.xaml and App.xaml merged and parsed in this check";
        return dictionary;
    }

    /// <summary>
    /// The root element's declarations and its body, from either file. Read by position rather than
    /// by DOM because the parse that follows needs the text itself: a loaded dictionary cannot be
    /// re-keyed without the objects the markup built.
    /// </summary>
    private static (string Attributes, string Body) DictionaryParts(string text)
    {
        var open = Regex.Match(text, "<ResourceDictionary\\b([^>]*)>");
        var close = text.LastIndexOf("</ResourceDictionary>", StringComparison.Ordinal);
        if (!open.Success || close <= open.Index)
        {
            return (string.Empty, string.Empty);
        }
        return (open.Groups[1].Value,
            text.Substring(open.Index + open.Length, close - open.Index - open.Length));
    }

    /// <summary>
    /// The union of the two files' namespace declarations, keyed by prefix. Each file declares the
    /// ones its own body needs, so a merged root has to carry both sets; a prefix two files agree
    /// on is written once.
    /// </summary>
    private static string Namespaces(string shellAttrs, string appAttrs)
    {
        var byPrefix = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var match in Regex.Matches(shellAttrs + " " + appAttrs,
                     "xmlns(?::([A-Za-z0-9_]+))?=\"([^\"]+)\"").Cast<Match>())
        {
            byPrefix[match.Groups[1].Value] = match.Groups[2].Value;
        }
        byPrefix.TryAdd(string.Empty, "http://schemas.microsoft.com/winfx/2006/xaml/presentation");
        byPrefix.TryAdd("x", "http://schemas.microsoft.com/winfx/2006/xaml");
        var builder = new System.Text.StringBuilder();
        foreach (var (prefix, value) in byPrefix)
        {
            builder.Append(prefix.Length == 0
                ? $" xmlns=\"{value}\""
                : $" xmlns:{prefix}=\"{value}\"");
        }
        return builder.ToString();
    }

    /// <summary>
    /// Writes out the assembly each clr-namespace mapping means. Inside the application an
    /// unqualified mapping is the assembly that owns the file; to a standalone parse it says
    /// nothing, and XamlReader answers with an unknown type rather than the converter or selector
    /// the markup named. The names are read from the loaded assemblies rather than typed: the
    /// project called RetouchStudio.App builds an assembly called RetouchStudio, so a mapping
    /// written from the folder name is a lookup that cannot succeed.
    /// </summary>
    private static string Qualify(string text)
    {
        var appAssembly = typeof(SliderGeometryConverter).Assembly.GetName().Name!;
        var coreAssembly = typeof(DesignColors).Assembly.GetName().Name!;
        return Regex.Replace(text, @"clr-namespace:([A-Za-z0-9_.]+)(?!;assembly=)", match =>
        {
            var ns = match.Groups[1].Value;
            var assembly = ns.StartsWith("RetouchStudio.Core", StringComparison.Ordinal)
                ? coreAssembly
                : appAssembly;
            return $"clr-namespace:{ns};assembly={assembly}";
        });
    }

    // MARK: The merged layer

    /// <summary>
    /// Every key the markup asks for, found in the table the window will actually read, and every
    /// measured colour as the renderer receives it. WPF answers a missed DynamicResource with
    /// nothing at all, so a typo costs a surface rather than an error.
    /// </summary>
    private static void Resources()
    {
        Check("the design layer carries the token family, the chrome and the row templates",
              Table.Contains("RsFace") && Table.Contains("RsToolPill")
              && Table.Contains("RsAccordion") && Table.Contains("RsRowTemplates")
              && Table.Contains("RsSlider") && Table.Contains("RsSliderGeo"));

        var keys = new SortedSet<string>(StringComparer.Ordinal);
        var pattern = new Regex(@"\{(?:Static|Dynamic)Resource\s+([A-Za-z0-9_.]+)\}");
        foreach (var file in new[] { "MainWindow.xaml", "App.xaml", "Themes/Shell.xaml" })
        {
            var text = File.ReadAllText(Path.Combine(Program.RepoRoot(), AppDir, file));
            foreach (var match in pattern.Matches(text).Cast<Match>())
            {
                keys.Add(match.Groups[1].Value);
            }
        }
        Check("the markup asks for a usable number of resources", keys.Count > 40,
            $"only {keys.Count}");
        var resolved = keys.Where(key => Table.Contains(key)).ToHashSet(StringComparer.Ordinal);
        var unresolved = keys.Where(key => !resolved.Contains(key)).ToArray();
        Check(unresolved.Length == 0
                ? "every resource the markup names exists in the live table"
                : "every resource the markup names exists in the live table — missing "
                  + string.Join("/", unresolved),
            unresolved.Length == 0);

        CheckBrush("RsAccent", "#FFDFF57A");
        CheckBrush("RsAccentInk", "#FF1B2105");
        CheckBrush("RsBackground", "#FF1D1D1D");
        CheckBrush("RsBarSurface", "#FF1D1D1D");
        CheckBrush("RsCardSurface", "#FF202020");
        CheckBrush("RsCanvasSurface", "#FF232323");
        CheckBrush("RsSeparator", "#FF3A3A3A");
        CheckBrush("RsSky", "#FF8FC8F8");
        CheckBrush("RsFaint", "#FF969696");

        // G9: the value read-outs paint in the neutral text ink. The reference renders every
        // value in Theme.text (ToolPanel.swift:385-386), so the style points at RsText and the
        // lime variant is gone - an accent-tinted value read-out coming back fails here.
        var valueStyle = Table["RsValue"] as Style;
        Check("the value read-out takes its ink from the neutral text token and no accent "
              + "variant of it exists (G9)",
              valueStyle is not null
              && valueStyle.Setters.OfType<Setter>().Any(setter =>
                     setter.Property == TextBlock.ForegroundProperty
                     && setter.Value is DynamicResourceExtension { ResourceKey: "RsText" })
              && !Table.Contains("RsValueLime"),
              valueStyle is null ? "the RsValue style is missing"
                  : string.Join(",", valueStyle.Setters.OfType<Setter>()
                      .Where(setter => setter.Property == TextBlock.ForegroundProperty)
                      .Select(setter => setter.Value?.GetType().Name ?? "null")));

        // A palette brush is painted with on every pass, so it has to be frozen: WPF then shares
        // one instance instead of copying it per render, and the object is safe from the
        // dispatcher threads the shell spans. The design layer is XAML, so the freeze is declared
        // there - and one key would prove nothing about the other forty-five, so all of them are
        // read off the parsed table and the unfrozen ones are named.
        var unfrozen = Table.Cast<DictionaryEntry>()
            .Where(entry => entry.Value is SolidColorBrush { IsFrozen: false })
            .Select(entry => entry.Key)
            .ToArray();
        Check(unfrozen.Length == 0
                ? "every brush in the live design layer is frozen, so the window paints with shared instances"
                : "every brush in the live design layer is frozen, so the window paints with shared instances — "
                  + "unfrozen " + string.Join("/", unfrozen),
            unfrozen.Length == 0);
        Check("the accent the window paints with is the reference's chartreuse, frozen",
              Argb(((SolidColorBrush)Table["RsAccent"]!).Color) == "#FFDFF57A"
              && ((SolidColorBrush)Table["RsAccent"]!).IsFrozen,
              Argb(((SolidColorBrush)Table["RsAccent"]!).Color));

        var aliased = Aliases.Where(pair => !(Table[pair.Legacy] is SolidColorBrush legacy
                && legacy.Color == (Color)Table[pair.Token]
                && Argb(legacy.Color) == pair.Expected)).ToArray();
        Check(aliased.Length == 0
                ? "each S1 key resolves to the reference token it was pointed at"
                : "each S1 key resolves to the reference token it was pointed at — off "
                  + string.Join("/", aliased.Select(pair => pair.Legacy)),
            aliased.Length == 0);

        // The retired family is compared on the colour itself, not on the eight-digit string: an
        // EndsWith against "#C8F135" can never match "#FFC8F135", so the guard would have passed
        // while reading nothing.
        var stale = Brushes(Table).Where(brush => Retired.Any(rgb =>
            Argb(brush.Color).EndsWith(rgb, StringComparison.OrdinalIgnoreCase))).ToArray();
        Check(stale.Length == 0
                ? "no live brush carries a colour the accent fix retired"
                : "no live brush carries a colour the accent fix retired — found "
                  + string.Join("/", stale.Select(brush => Argb(brush.Color))),
            stale.Length == 0);
    }

    private static void CheckBrush(string key, string expected)
    {
        var brush = Table[key] as SolidColorBrush;
        Check($"the runtime brush {key} is {expected}",
              brush is not null && Argb(brush.Color) == expected,
              brush is null ? "the key was not a brush" : Argb(brush.Color));
    }

    // MARK: Converters

    private static void Converters()
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var geometry = Table["RsSliderGeo"] as SliderGeometryConverter;
        Check("the slider geometry converter is the object the markup declared",
              geometry is not null);
        if (geometry is null)
        {
            return;
        }

        // Knob 12 on a 200-wide groove: the centre travels 188, so an untouched bipolar row
        // puts its handle at 94 - the middle of the track, where the reference draws it.
        var centre = (Thickness)geometry.Convert(
            new object[] { 200.0, -100.0, 100.0, 0.0, 0.0 }, typeof(Thickness), "knob", culture);
        Check("an untouched bipolar row sits its handle on the middle of the groove",
              Math.Abs(centre.Left - 94) < 0.01, centre.Left.ToString("0.##", culture));
        var min = (Thickness)geometry.Convert(
            new object[] { 200.0, -100.0, 100.0, -100.0, 0.0 }, typeof(Thickness), "knob", culture);
        var max = (Thickness)geometry.Convert(
            new object[] { 200.0, -100.0, 100.0, 100.0, 0.0 }, typeof(Thickness), "knob", culture);
        Check("a handle at either end of the range stays inside the card",
              Math.Abs(min.Left) < 0.01 && Math.Abs(max.Left - 188) < 0.01,
              $"{min.Left}/{max.Left}");

        // Export quality runs 0.4 to 1, so its neutral is not zero and the groove cannot be
        // computed as if it were. A markup-written Tag also arrives as a string.
        var fill = (Thickness)geometry.Convert(
            new object[] { 200.0, 0.4, 1.0, 1.0, "0.4" }, typeof(Thickness), "fill", culture);
        Check("a range whose neutral is not zero fills from its own start, not from nothing",
              fill.Left >= 0 && fill.Left + fill.Right <= 200.01 && fill.Right < 1,
              $"{fill.Left}/{fill.Right}");
        var tick = (Thickness)geometry.Convert(
            new object[] { 200.0, 0.4, 1.0, 0.7, "0.4" }, typeof(Thickness), "zero", culture);
        Check("the neutral tick of a range that excludes zero is drawn on the groove",
              tick.Left >= 0 && tick.Left <= 200, tick.Left.ToString("0.##", culture));

        var state = Table["RsState"] as ShellStateConverter;
        Check("the state converter is the object the markup declared", state is not null);
        if (state is null)
        {
            return;
        }
        Check("a true state is a visible element and a false one is gone rather than a gap",
              (Visibility)state.Convert(true, typeof(Visibility), "vis", culture)
                  == Visibility.Visible
              && (Visibility)state.Convert(false, typeof(Visibility), "vis", culture)
                  == Visibility.Collapsed
              && (Visibility)state.Convert(true, typeof(Visibility), "!vis", culture)
                  == Visibility.Collapsed);
        Check("an active pill takes the window's own ground as its ink and an inactive one the faint",
              Argb(((SolidColorBrush)state.Convert(true, typeof(Brush), null!, culture)!).Color)
                  == "#FF1D1D1D"
              && Argb(((SolidColorBrush)state.Convert(false, typeof(Brush), null!, culture)!).Color)
                  == "#FF969696");
    }

    // MARK: Row templates

    private static void Templates()
    {
        var selector = Table["RsRowTemplates"] as InspectorRowTemplateSelector;
        Check("the row template selector is the object the markup built", selector is not null);
        if (selector is null)
        {
            return;
        }
        Check("the selector answers every row kind the catalogue can name",
              Enum.GetValues<InspectorRowKind>().All(kind => selector.TemplateFor(kind) is not null),
              string.Join("/", Enum.GetValues<InspectorRowKind>()
                  .Where(kind => selector.TemplateFor(kind) is null)));

        var rows = Shell.CatalogueSections.SelectMany(section => section.Rows).ToArray();
        var withoutTemplate = rows.Where(row => selector.SelectTemplate(row, new ContentControl())
            is null).Select(row => $"{row.Id}:{row.Kind}").ToArray();
        Check(withoutTemplate.Length == 0
                ? "every catalogue row is given a template by its kind"
                : "every catalogue row is given a template by its kind — none for "
                  + string.Join("/", withoutTemplate),
            withoutTemplate.Length == 0);
        var empty = rows.Where(row => !HasContent(Realize(selector.SelectTemplate(row,
                new ContentControl())!.LoadContent(), row))).Select(row => row.Id).ToArray();
        Check(empty.Length == 0
                ? "each row template builds a visual that carries content, not an empty shell"
                : "each row template builds a visual that carries content — empty "
                  + string.Join("/", empty),
            empty.Length == 0);

        var skin = Shell.Section("skin");
        var smoothing = skin.Rows.First(row => row.Id == "skinSmoothing");
        var built = Realize(selector.Slider!.LoadContent(), smoothing);
        var slider = Descendants(built).OfType<Slider>().FirstOrDefault();
        Check("a skin row presents a real slider rather than a painted track", slider is not null);
        if (slider is null)
        {
            return;
        }
        Check("the slider carries the row's own automation identity into the visual tree",
              AutomationProperties.GetAutomationId(slider) == "row.skinSmoothing"
              && AutomationProperties.GetName(slider) == "Skin Smoothing",
              $"{AutomationProperties.GetAutomationId(slider)}/"
              + $"{AutomationProperties.GetName(slider)}");
        Check("the slider's range comes from the catalogue, not from a control default",
              Math.Abs(slider.Minimum) < 1e-9 && Math.Abs(slider.Maximum - 100) < 1e-9,
              $"{slider.Minimum}/{slider.Maximum}");
        Check("the slider is switched off because no engine behind it can take the value",
              !slider.IsEnabled);
        Check("the row's read-out and label are the catalogue's own words",
              Descendants(built).OfType<TextBlock>().Any(text => text.Text == "Skin Smoothing")
              && Descendants(built).OfType<TextBlock>().Any(text => text.Text == "0"),
              string.Join("/", Descendants(built).OfType<TextBlock>().Select(text => text.Text)));

        var finish = skin.Rows.First(row => row.Id == "skinFinish");
        var bipolarVisual = Realize(selector.Slider!.LoadContent(), finish);
        var bipolar = Descendants(bipolarVisual).OfType<Slider>().First();
        Check("a bipolar row is given the range that straddles its neutral value",
              Math.Abs(bipolar.Minimum - InspectorCatalog.BipolarMin) < 1e-9
              && Math.Abs(bipolar.Maximum - InspectorCatalog.BipolarMax) < 1e-9
              && bipolar.Tag is double neutral && Math.Abs(neutral) < 1e-9,
              $"{bipolar.Minimum}/{bipolar.Maximum}/{bipolar.Tag}");

        var note = Shell.CatalogueSections.SelectMany(section => section.Rows)
            .First(row => row.Kind == InspectorRowKind.Note);
        var noteVisual = Realize(selector.Note!.LoadContent(), note);
        // The note row's template root IS the text element, and a TextBlock has no TextBlock
        // descendants to find, so the sentence is read from the root as well as under it - the
        // alternative is asserting a shape the markup was never written to have.
        Check("a note row shows its sentence rather than a control nobody can use",
              Tree(noteVisual).OfType<TextBlock>().Any(text => text.Text == note.Title),
              $"{noteVisual.GetType().Name}: "
              + string.Join("/", Tree(noteVisual).OfType<TextBlock>().Select(text => text.Text)));

        var readout = Shell.CatalogueSections.SelectMany(section => section.Rows)
            .First(row => row.Kind == InspectorRowKind.Readout);
        var readoutVisual = Realize(selector.Readout!.LoadContent(), readout);
        Check("the histogram row builds its planes without a value behind the row",
              Descendants(readoutVisual).Count() > 2 && readout.IsWired
              && Math.Abs(readout.Value) < 1e-9, readout.Id);

        var well = Shell.CatalogueSections.SelectMany(section => section.Rows)
            .First(row => row.Kind == InspectorRowKind.ColorWell);
        var wellVisual = Realize(selector.ColorWell!.LoadContent(), well);
        Check("a colour well states its reason on the control the pointer would reach",
              Descendants(wellVisual).OfType<FrameworkElement>().Any(element =>
                  Equals(element.ToolTip, well.Reason)
                  || AutomationProperties.GetHelpText(element) == well.Reason),
              well.Reason);
    }

    // MARK: The accordion

    /// <summary>
    /// The section style, instantiated against the real state. The header is the only place the
    /// section's identity reaches an automation walk, and its command is the only thing that keeps
    /// one panel open, so both are read off the built template rather than off the text.
    /// </summary>
    private static void Accordion()
    {
        var style = Table["RsAccordion"] as Style;
        Check("the accordion style is a real style the mounted markup can apply", style is not null);
        if (style is null)
        {
            return;
        }

        var section = Shell.Section("skin");
        var control = BuildSection(style, section);
        // The header is the template part named "Head", which is what the body's trigger is keyed
        // to, so the walk takes that part by name instead of taking whichever toggle came first.
        var toggles = Descendants(control).OfType<ToggleButton>().ToArray();
        var head = toggles.FirstOrDefault(toggle => toggle.Name == "Head");
        Check("each section builds one header toggle, named for the trigger that shows the body",
              toggles.Length == 1 && head is not null,
              string.Join("/", toggles.Select(toggle => $"{toggle.GetType().Name}:{toggle.Name}")));
        Check("a section header is a toggle that announces the section's own id and title",
              head is not null
              && AutomationProperties.GetAutomationId(head) == "inspector.skin"
              && AutomationProperties.GetName(head) == "Skin",
              head is null ? "the template built no header" : "the identity was not on it");
        if (head is null)
        {
            return;
        }
        Check("the open section's header reads as checked to the automation tree",
              head.IsChecked == true);
        Check("the collapsed sections' headers read as unchecked",
              Descendants(BuildSection(style, Shell.Section("shape"))).OfType<ToggleButton>()
                  .First().IsChecked == false);

        head.IsChecked = false;
        Check("closing the header writes the state back, so one fact governs the panel",
              !section.IsExpanded, $"section={section.Id} checked={head.IsChecked}");
        control.UpdateLayout();
        // The template's body part is named "Body", and the header is a toggle button whose own
        // content is a presenter too - above the body in the tree. Taking the first presenter
        // found the header's, so the check asserted a visibility that governs no panel at all.
        var body = Descendants(control).OfType<ContentPresenter>()
            .FirstOrDefault(presenter => presenter.Name == "Body");
        Check("the accordion template realizes the named body part its trigger addresses",
              body is not null, "no ContentPresenter named Body was realized");
        if (body is null)
        {
            return;
        }
        Check("a collapsed section keeps its body off screen",
              body.Visibility == Visibility.Collapsed, body.Visibility.ToString());
        head.IsChecked = true;
        control.UpdateLayout();
        Check("reopening the header brings the body back and the state with it",
              section.IsExpanded && body.Visibility == Visibility.Visible,
              body.Visibility.ToString());
        Check("the header's command is the state's own expand command, aimed at the section",
              head.Command is ICommand command && command.CanExecute(section)
              && Equals(head.CommandParameter, section));

        // Every mounted header, walked as the Test Engineer's UIA pass will walk them.
        var mounted = ShellState.MountMap.Select(pair => (Shell.Section(pair.Id), pair.Accessor));
        var mismatched = mounted.Where(entry =>
        {
            var built = BuildSection(style, entry.Item1);
            var toggle = Descendants(built).OfType<ToggleButton>().FirstOrDefault();
            return toggle is null
                   || AutomationProperties.GetAutomationId(toggle) != entry.Item1.AutomationId
                   || AutomationProperties.GetName(toggle) != entry.Item1.Title;
        }).Select(entry => entry.Item1.Id).ToArray();
        Check(mismatched.Length == 0
                ? "each mounted section header carries its catalogue identity"
                : "each mounted section header carries its catalogue identity — wrong on "
                  + string.Join("/", mismatched),
            mismatched.Length == 0);
        var ids = mounted.Select(entry => entry.Item1.AutomationId)
            .Distinct(StringComparer.Ordinal).Count();
        Check("the mounted headers announce thirteen distinct ids, so a walk can name each panel",
              ids == ShellState.MountMap.Count, ids.ToString());
    }

    private static HeaderedContentControl BuildSection(Style style, InspectorSectionVm section)
    {
        var control = new HeaderedContentControl
        {
            Style = style,
            Header = section,
            Content = new TextBlock { Text = section.Title },
            DataContext = Shell,
        };
        control.Measure(new Size(300, 260));
        control.Arrange(new Rect(0, 0, 300, 260));
        control.UpdateLayout();
        return control;
    }

    // MARK: What a UIA client sees of the accordion

    /// <summary>
    /// The patterns an inspector walk asks an accordion header for, and whether using one moves the
    /// section.
    ///
    /// The first real-pixel window recorded that the headers it reached answered
    /// <c>Unsupported Pattern.</c> to ExpandCollapse (<c>te-ui-window-run-0340.md</c> §5.1). The review
    /// of that run (<c>cr-ui-visual-review-0340.md</c> §1a) is right that a plain
    /// <see cref="ToggleButton" /> exposes a Toggle pattern rather than nothing, and so graded the
    /// finding LOW - but it then accepted the sections as "toggleable via TogglePattern", and they were
    /// not toggleable by anything. <c>IsChecked</c> is bound two-way to the section's own
    /// <c>IsExpanded</c>, and the header's command is <c>ShellState.Expand</c>, which computes the new
    /// state from the current one: the framework's own self-write moved the state first, the command
    /// inverted what it found, and every press - pointer, Toggle, Invoke - left the panel shut. The
    /// last check here reproduces that sequence on the live state, so the fix is guarded against a
    /// defect that is demonstrated rather than asserted.
    /// </summary>
    private static void AccordionPeers()
    {
        var style = Table["RsAccordion"] as Style;
        Check("the automation checks had the mounted accordion style to build headers from",
              style is not null);
        if (style is null)
        {
            return;
        }

        // Where the shell started, so the checks below - which open and shut panels on purpose - hand
        // the groups that run after them the state they assume.
        var startOpen = Shell.Sections.Where(section => section.IsExpanded)
            .Select(section => section.Id).ToArray();

        var mounted = ShellState.MountMap.Select(pair => Shell.Section(pair.Id)).ToArray();
        var peers = new Dictionary<string, AutomationPeer>(StringComparer.Ordinal);
        var patternless = new List<string>();
        var misnamed = new List<string>();
        var misstate = new List<string>();
        var undescribed = new List<string>();
        foreach (var section in mounted)
        {
            var head = HeadOf(BuildSection(style, section));
            if (head is null)
            {
                patternless.Add($"{section.Id}: no header part was realized");
                continue;
            }
            var peer = UIElementAutomationPeer.CreatePeerForElement(head);
            if (peer is null)
            {
                patternless.Add($"{section.Id}: the element made no automation peer");
                continue;
            }
            peers[section.Id] = peer;

            var expand = peer.GetPattern(PatternInterface.ExpandCollapse);
            var invoke = peer.GetPattern(PatternInterface.Invoke);
            var toggle = peer.GetPattern(PatternInterface.Toggle);
            if (expand is not IExpandCollapseProvider || invoke is not IInvokeProvider
                || toggle is not IToggleProvider)
            {
                patternless.Add($"{section.Id}: expand={expand?.GetType().Name ?? "null"}, "
                                + $"invoke={invoke?.GetType().Name ?? "null"}, "
                                + $"toggle={toggle?.GetType().Name ?? "null"}");
            }

            if (expand is IExpandCollapseProvider state)
            {
                var wanted = section.IsExpanded
                    ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;
                if (state.ExpandCollapseState != wanted)
                {
                    misstate.Add($"{section.Id} reads {state.ExpandCollapseState}, the state is {wanted}");
                }
            }

            if (!string.Equals(peer.GetName(), section.Title, StringComparison.Ordinal))
            {
                misnamed.Add($"{section.Id}: '{peer.GetName()}' against '{section.Title}'");
            }

            // The hint sentence no longer occupies a line of its own under the title, because neither
            // the reference's source nor its screenshot has one there. That is only honest if the
            // sentence still reaches the two audiences the reference served: a pointer, through the
            // tooltip .help() installs, and a screen reader, through the help text. Both are read here
            // as realised values, so a rewrite that drops the line and the sentence together fails.
            var described = string.IsNullOrWhiteSpace(section.Hint)
                || (string.Equals(peer.GetHelpText(), section.Hint, StringComparison.Ordinal)
                    && string.Equals(head.ToolTip as string, section.Hint, StringComparison.Ordinal));
            if (!described)
            {
                undescribed.Add($"{section.Id}: help='{peer.GetHelpText()}', "
                                + $"tooltip='{head.ToolTip as string}', hint='{section.Hint}'");
            }
        }

        Check("each of the thirteen section headers answers ExpandCollapse, Invoke and Toggle to a "
              + "UIA client, which is what the first window could not do",
              patternless.Count == 0 && peers.Count == mounted.Length,
              patternless.Count == 0
                  ? $"{peers.Count}/{mounted.Length} headers carry all three patterns"
                  : string.Join(" | ", patternless.Take(4)));
        Check("the pattern's state is the section's state, so a reader names the panel that is open",
              misstate.Count == 0,
              misstate.Count == 0 ? "all thirteen agree" : string.Join(" | ", misstate.Take(4)));
        Check("a header says its section's title to the automation tree, not its type name",
              misnamed.Count == 0,
              misnamed.Count == 0 ? "all thirteen named" : string.Join(" | ", misnamed.Take(4)));
        Check("the sentence that used to sit under the title is still where the reference puts it - "
              + "a tooltip for a pointer and help text for a reader",
              undescribed.Count == 0,
              undescribed.Count == 0 ? "all thirteen carry their hint twice over"
                                     : string.Join(" | ", undescribed.Take(3)));

        // The pattern calls have to do the work, not merely exist. The restoring block below is a
        // finally rather than a last statement because a group that throws halfway through must not
        // leave the accordion open in a state the later document checks do not expect.
        try
        {
            var shut = Shell.Section("makeup");
            var open = Shell.Section("skin");
            open.IsExpanded = true;
            shut.IsExpanded = false;
            var shutPeer = peers["makeup"];
            ExpandCollapse(shutPeer).Expand();
            Check("a UIA Expand opens that panel and closes the one that was open, so the accordion's "
                  + "one-open rule holds for a pattern client",
                  shut.IsExpanded && !open.IsExpanded
                  && ExpandCollapse(shutPeer).ExpandCollapseState == ExpandCollapseState.Expanded,
                  $"makeup={shut.IsExpanded}, skin={open.IsExpanded}");
            ExpandCollapse(shutPeer).Collapse();
            Check("a UIA Collapse shuts it again and the pattern reads the state back",
                  !shut.IsExpanded
                  && ExpandCollapse(shutPeer).ExpandCollapseState == ExpandCollapseState.Collapsed,
                  $"makeup={shut.IsExpanded}");

            var body = Shell.Section("body");
            open.IsExpanded = true;
            body.IsExpanded = false;
            Invoke(peers["body"]).Invoke();
            Check("the invoke a pointer's press takes opens the panel - the click path, not just the state",
                  body.IsExpanded && !open.IsExpanded, $"body={body.IsExpanded}, skin={open.IsExpanded}");

            var looks = Shell.Section("looks");
            open.IsExpanded = true;
            looks.IsExpanded = false;
            Toggle(peers["looks"]).Toggle();
            Check("the toggle pattern opens a shut panel as well, so all three routes mean one press",
                  looks.IsExpanded && !open.IsExpanded, $"looks={looks.IsExpanded}");

            var plain = new ToggleButton();
            var plainPeer = FrameworkElementAutomationPeer.CreatePeerForElement(plain);
            Check("a bare ToggleButton - what the header used to be - still answers no ExpandCollapse, "
                  + "so the pattern is this subclass's work and not a framework default",
                  plainPeer?.GetPattern(PatternInterface.ExpandCollapse) is null,
                  plainPeer?.GetPattern(PatternInterface.ExpandCollapse)?.GetType().Name ?? "null");

            var victim = Shell.Section("eyes");
            victim.IsExpanded = false;
            victim.IsExpanded = true;
            Shell.Expand(victim);
            Check("write-the-bound-state-then-run-the-command leaves the panel shut, which is the "
                  + "inversion the suppressed self-write removes",
                  !victim.IsExpanded, $"eyes={victim.IsExpanded}");
            victim.IsExpanded = false;
            Shell.Expand(victim);
            Check("the same command on its own opens it, so the state was never the problem",
                  victim.IsExpanded, $"eyes={victim.IsExpanded}");
        }
        finally
        {
            foreach (var section in Shell.Sections)
            {
                section.IsExpanded = startOpen.Contains(section.Id, StringComparer.Ordinal);
            }
        }
        Check("the accordion's own state came back where the capture starts it",
              Shell.Sections.Where(section => section.IsExpanded)
                  .Select(section => section.Id).SequenceEqual(startOpen),
              string.Join("/", Shell.Sections.Where(section => section.IsExpanded)
                  .Select(section => section.Id)));
    }

    /// <summary>
    /// The three pattern providers a header answers, taken from a peer. Each throws with the peer's
    /// own identity in the message rather than the bare null-reference the cast would give, so a
    /// header that lost one pattern says which one instead of failing the group on a cast.
    /// </summary>
    private static IExpandCollapseProvider ExpandCollapse(AutomationPeer peer) =>
        peer.GetPattern(PatternInterface.ExpandCollapse) as IExpandCollapseProvider
        ?? throw new InvalidOperationException($"{peer.GetName()}: no ExpandCollapse provider");

    private static IInvokeProvider Invoke(AutomationPeer peer) =>
        peer.GetPattern(PatternInterface.Invoke) as IInvokeProvider
        ?? throw new InvalidOperationException($"{peer.GetName()}: no Invoke provider");

    private static IToggleProvider Toggle(AutomationPeer peer) =>
        peer.GetPattern(PatternInterface.Toggle) as IToggleProvider
        ?? throw new InvalidOperationException($"{peer.GetName()}: no Toggle provider");

    /// <summary>The template's header part, which is the node a UIA walk of a section reaches.</summary>
    private static AccordionHeader? HeadOf(HeaderedContentControl control) =>
        Descendants(control).OfType<AccordionHeader>().FirstOrDefault(head => head.Name == "Head");

    // MARK: Selection and focus

    /// <summary>
    /// The panels that are open, by id. The accordion's whole job is which of these names appears,
    /// so a failing selection check reports the list rather than asserting a bare boolean.
    /// </summary>
    private static string OpenPanels() =>
        string.Join("/", Shell.Sections.Where(section => section.IsExpanded)
            .Select(section => section.Id));

    private static void Selection()
    {
        Check("the shell starts where the capture does: the skin pill and its panel open",
              Shell.SelectedTool?.Id == "skin" && Shell.Skin.IsExpanded
              && !Shell.Presets.IsExpanded, Shell.SelectedTool?.Id);
        Check("exactly one panel is open at rest - the reference's own open set is one panel",
              Shell.Sections.Count(section => section.IsExpanded) == 1,
              OpenPanels());
        Check("one pill is highlighted and it is the selected one",
              Shell.Tools.Count(pill => pill.IsSelected) == 1
              && Shell.Tools.Single(pill => pill.IsSelected).Id == "skin");

        Shell.SelectById("color");
        Check("choosing the colour pill opens the panel that drives it and closes the last",
              Shell.SelectedTool?.Id == "color" && Shell.Color.IsExpanded
              && !Shell.Skin.IsExpanded && !Shell.Presets.IsExpanded);
        Check("the selection names the section it opened, which is the scroll cue the window reads",
              Shell.FocusedSectionId == "color");
        Check("the highlight follows the selection rather than lagging behind it",
              Shell.Tools.Single(pill => pill.IsSelected).Id == "color");
        var makeupPill = Shell.Tools.First(pill => pill.Id == "makeup");
        Check("a pill that cannot run here is still selectable and still says why, in plain words",
              !makeupPill.IsWired
              && makeupPill.Reason is { Length: > 0 }
              && !Program.UsesInternalJargon(makeupPill.Reason),
              makeupPill.Reason);
        Shell.SelectById("makeup");
        Check("choosing an unwired tool opens its panel, which is where the reason is read",
              Shell.Makeup.IsExpanded && Shell.SelectedTool?.Id == "makeup"
              && Shell.Makeup.Reason is { Length: > 0 }
              && Shell.Makeup.Rows.All(row => !row.IsEnabled),
              $"{Shell.Makeup.Reason}");
        // The catalogue keeps a panel's scope sentence in Note, which is the line the section body
        // prints under its rows; the reason accessor resolves to that same string rather than to a
        // second copy, so "why is this off" stays one fact a screenshot and a check agree on.
        Check("a panel's reason is the sentence its body prints, not a second copy of it",
              Shell.Makeup.Reason == Shell.Makeup.Note && Shell.Makeup.Note is { Length: > 0 }
              && Shell.Looks.Reason == Shell.Looks.Note && Shell.Presets.Reason == Shell.Presets.Note,
              $"{Shell.Makeup.Reason}");
        // Which panels can move something here is the fact the disabled states rest on, so it is
        // named one by one: the tone sliders, and the host's two bodies.
        var still = Shell.Sections.Where(section => !section.IsEditable)
            .Select(section => section.Id)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        Check("three panels change the photo on this host and the ten that cannot are named",
              Shell.Color.IsEditable && Shell.Crop.IsEditable && Shell.Export.IsEditable
              && string.Join(",", still)
              == "analysis,art,background,body,eyes,looks,makeup,presets,shape,skin",
              $"{Shell.Sections.Count(section => section.IsEditable)} editable: "
              + string.Join(",", still));

        Shell.SelectById("nosuchtool");
        Check("an id the rail does not have selects nothing rather than moving the panel",
              Shell.SelectedTool is null && Shell.Tools.All(pill => !pill.IsSelected));

        // The state's focus rule and the catalogue's mapping have to agree for every pill;
        // checking one pair would leave the other eleven unproven. The walk covers every section,
        // not just the catalogued ones, because the crop pill legitimately maps to the host's own
        // crop body - restricting it to catalogue sections made a correct expansion look like a
        // miss, which is exactly the kind of difference this loop exists to catch.
        var disagreed = new List<string>();
        foreach (var entry in ToolRailCatalog.Entries)
        {
            Shell.FocusForTool(entry.Id);
            var expected = InspectorCatalog.ForTool(entry.Id)?.Id;
            var open = Shell.Sections.Where(section => section.IsExpanded)
                .Select(section => section.Id).ToArray();
            if (open.Length != (expected is null ? 0 : 1)
                || (expected is not null && open[0] != expected))
            {
                disagreed.Add($"{entry.Id}:{string.Join("+", open)}");
            }
        }
        Check(disagreed.Count == 0
                ? "every rail entry opens the panel the catalogue maps it to, and only that one"
                : "every rail entry opens the panel the catalogue maps it to, and only that one — "
                  + "wrong for " + string.Join("/", disagreed),
            disagreed.Count == 0);
        Check("presets stays shut through every selection, which is what the reference's chevron measured",
              !Shell.Presets.IsExpanded);

        Shell.FocusForTool("skin");
        Check("focusing a tool opens its panel and closes every other, the host's bodies included",
              Shell.Skin.IsExpanded && !Shell.Color.IsExpanded && !Shell.Crop.IsExpanded);
        Shell.OpenSection(Shell.Crop.AutomationId);
        // One tool panel is open at a time, so reaching the host's crop body from the rail closes
        // the retouching panel the rail selection had left open; the other host body stays as it
        // was, and presets - no longer exempt in U5 - closes with the rest.
        Check("the rail's crop id opens the host's crop body and closes the tool panel it replaces",
              Shell.Crop.IsExpanded && !Shell.Skin.IsExpanded && !Shell.Presets.IsExpanded
              && !Shell.Export.IsExpanded, OpenPanels());
        Shell.OpenSection(Shell.Export.AutomationId);
        Check("host bodies are independent, so the export panel joins the crop one",
              Shell.Export.IsExpanded && Shell.Crop.IsExpanded, OpenPanels());
        Shell.OpenSection(null);
        Shell.OpenSection("inspector.nothere");
        Check("an absent or stale id leaves the accordion where it was instead of guessing",
              Shell.Crop.IsExpanded && Shell.Export.IsExpanded, OpenPanels());
        Shell.OpenSection(Shell.Color.AutomationId);
        Check("the rail's tone id opens the colour panel and closes the tool panel",
              Shell.Color.IsExpanded && !Shell.Skin.IsExpanded && !Shell.Shape.IsExpanded,
              OpenPanels());
        Shell.Expand(Shell.Color);
        Check("the accordion toggles, so a second click on the same header closes it",
              !Shell.Color.IsExpanded);

        Check("with no photo the bar and the status card say so in the reference's own words",
              Shell.DocumentLabel == ShellCopy.NoImageOpen
              && Shell.StatusTitle == ShellCopy.NoImageSelected
              && !Shell.ShowsEdited && !Shell.ShowsUnsavedDot, Shell.DocumentLabel);
        Check("no row is live before a photo is in the plane",
              Shell.Sections.SelectMany(section => section.Rows).All(row => !row.IsEnabled));
        var wired = InspectorCatalog.Sections.SelectMany(section => section.Rows)
            .Count(row => row.IsWired);
        var mountedWired = Shell.CatalogueSections.SelectMany(section => section.Rows)
            .Count(row => row.IsWired);
        Check("the mounted rows report the wiring the catalogue publishes",
              wired == mountedWired, $"{mountedWired}/{wired}");
        Check("the live rows are the nine tone sliders and the histogram, and nothing else",
              mountedWired == 10 && Shell.CatalogueSections.SelectMany(section => section.Rows)
                  .Count(row => row.IsWired && row.Kind == InspectorRowKind.Slider) == 9,
              mountedWired.ToString());
        Check("the strength tracks reach the panel with the reference's defaults and tints",
              Shell.StrengthRows.Count == 2 && Shell.StrengthRows[0].Value == 70
              && Shell.StrengthRows[1].Value == 100
              && Shell.StrengthRows[0].Tint == "sky" && Shell.StrengthRows[1].Tint == "accent",
              string.Join("/", Shell.StrengthRows.Select(row => $"{row.Value}:{row.Tint}")));
        Check("the quick edit chips, the mask modes and their note reach the panel in order",
              Shell.QuickEditChips.Count == 3 && Shell.MaskTools.Count == 3
              && Shell.QuickEditNote.Length > 40 && Shell.GenerativeReason.Length > 10);
        Check("the five sentences under the empty state are the reference's, each with a glyph",
              Shell.Bullets.Count == 5 && Shell.Bullets.All(bullet =>
                  bullet.Text.Length > 10 && GlyphCatalog.Defines(bullet.Icon)),
              string.Join("/", Shell.Bullets.Select(bullet => bullet.Icon)));
        Check("the analyse control states why it is switched off, without the port's own words",
              Shell.AnalyzeReason.Length > 10 && !Program.UsesInternalJargon(Shell.AnalyzeReason),
              Shell.AnalyzeReason);

        // The review of the first window (cr-ui-visual-review-0340.md, N-1) found the export pill lit
        // on an empty plane. TopBar.swift:159,164 gates it on hasImage, so the gate is asserted here
        // on both sides of a document open rather than only where it already held.
        Check("with no photo the export gate is shut, as the reference gates its pill",
              !Model.HasDocument && !Model.CanStartExport,
              $"document={Model.HasDocument}, export={Model.CanStartExport}");
        Check("batch stays offered without a photo but not while an operation runs",
              Model.CanStartBatch && !Model.IsBatchRunning && !Model.IsExportRunning,
              $"batch={Model.CanStartBatch}");
    }

    // MARK: With a document

    /// <summary>
    /// A real photo in the plane is the only way to see whether the mounted shell is wired to the
    /// engine, so one is opened - into a redirected recovery folder, from the shared fixture - and
    /// the row's write path is exercised in both directions.
    /// </summary>
    private static async Task WithDocument(string root, string fixture)
    {
        var previous = Environment.GetEnvironmentVariable("RETOUCHSTUDIO_RECOVERY");
        Environment.SetEnvironmentVariable("RETOUCHSTUDIO_RECOVERY",
            Path.Combine(root, "shell-live-recovery"));
        try
        {
            // The pill is only dim or lit if the view model says so at the moment the document
            // arrives, so the notification is captured across the open rather than the value being
            // read afterwards: a gate that flips without a PropertyChanged leaves a live predicate
            // bound to a dead button until something else refreshes the tree.
            var raised = new System.Collections.Concurrent.ConcurrentQueue<string>();
            System.ComponentModel.PropertyChangedEventHandler watch =
                (_, args) => raised.Enqueue(args.PropertyName ?? string.Empty);
            Model.PropertyChanged += watch;
            try
            {
                await Model.OpenImageAsync(fixture);
            }
            finally
            {
                Model.PropertyChanged -= watch;
            }
            Check("the live checks could run against an open document", Model.HasDocument);
            if (!Model.HasDocument)
            {
                return;
            }
            Check("opening the photo lights the export gate and tells the binding it did",
                  Model.CanStartExport
                  && raised.Contains(nameof(EditorViewModel.CanStartExport)),
                  $"export={Model.CanStartExport}, notified={raised.Contains(nameof(EditorViewModel.CanStartExport))}");

            // The same state object the window holds: opening a photo has to move what is mounted,
            // not merely what a fresh object would report.
            Check("a photo open switches the wired rows live without rebuilding the shell",
                Shell.CatalogueSections.SelectMany(section => section.Rows)
                    .Where(row => row.IsWired && row.Kind == InspectorRowKind.Slider)
                    .All(row => row.IsEnabled)
                && Shell.Sections.SelectMany(section => section.Rows)
                    .Where(row => !row.IsWired).All(row => !row.IsEnabled));
            Check("the bar and the status card read the document's own name",
                Shell.DocumentLabel == Model.ImageName && Shell.StatusTitle == Model.ImageName,
                Shell.DocumentLabel);

            var color = Shell.Section("color");
            var exposure = color.Rows.First(row => row.Id == "exposure");
            var item = Model.Adjustments.First(candidate => candidate.Key == "exposure");
            exposure.Value = 25;
            Check("dragging a colour row writes the engine's value rather than a copy of it",
                Math.Abs(item.Value - 25) < 1e-9 && Math.Abs(exposure.Value - 25) < 1e-9,
                item.Value.ToString());
            Check("the row's read-out is the engine's own signed text",
                exposure.ValueText == item.ValueText && exposure.ValueText == "+25",
                exposure.ValueText);
            Check("the unsaved mark reaches the bar once an edit exists",
                Model.IsDirty && Shell.ShowsEdited && Shell.ShowsUnsavedDot);

            // The engine moves without the row asking - undo, a reset, a project load - and the
            // number on screen has to follow, because it is the renderer's value, not the last
            // place a pointer happened to stop.
            item.SetSilently(-30);
            Check("when the engine moves on its own the row reads the new number",
                Math.Abs(exposure.Value + 30) < 1e-9 && exposure.ValueText == "-30"
                && exposure.ValueText == item.ValueText, exposure.ValueText);
            Check("a row that holds work announces it, which is what lights the tint dot",
                exposure.HasValue);

            item.Value = 12;
            exposure.Reset();
            Check("a row's reset returns the engine to the row's neutral value",
                Math.Abs(item.Value) < 1e-9 && Math.Abs(exposure.Value) < 1e-9
                && exposure.ValueText == "0" && !exposure.HasValue, exposure.ValueText);

            var selector = (InspectorRowTemplateSelector)Table["RsRowTemplates"];
            var vibrance = color.Rows.First(row => row.Id == "vibrance");
            var vibranceItem = Model.Adjustments.First(candidate => candidate.Key == "vibrance");
            var visual = Realize(selector.Slider!.LoadContent(), vibrance);
            var slider = Descendants(visual).OfType<Slider>().First();
            slider.Value = 40;
            Check("the value a slider control is given reaches the engine through the row",
                Math.Abs(vibranceItem.Value - 40) < 1e-9 && Math.Abs(vibrance.Value - 40) < 1e-9,
                vibranceItem.Value.ToString());
            Check("a live row's slider is enabled and carries the row's identity",
                slider.IsEnabled && AutomationProperties.GetAutomationId(slider) == "row.vibrance");
            var readout = Descendants(visual).OfType<TextBlock>().FirstOrDefault(text =>
                text.Text == "+40");
            Check("the read-out on screen is the number the engine holds", readout is not null,
                string.Join("/", Descendants(visual).OfType<TextBlock>().Select(t => t.Text)));
            slider.Value = 0;

            var splitTone = color.Rows.First(row => row.Id == "splitTone");
            Check("the row this host does not apply stays switched off with its reason",
                !splitTone.IsEnabled && !splitTone.IsWired
                && splitTone.Reason == ToolRailCatalog.NoSplitTone);
            Check("the nine live rows of the colour panel are the engine's nine keys",
                color.Rows.Count(row => row.IsWired && row.Kind == InspectorRowKind.Slider) == 9
                && DocumentModel.GlobalAdjustmentNames.Count == 9
                && color.Rows.Where(row => row.IsWired && row.Kind == InspectorRowKind.Slider)
                    .All(row => Model.Adjustments.Any(candidate =>
                        candidate.Key == row.Row.WiredKey)));
            var looks = Shell.Section("looks");
            Check("a section with no engine behind it keeps its rows read-only with a photo open",
                looks.Rows.Count == 2 && looks.Rows.All(row => !row.IsEnabled && !row.IsWired)
                && looks.Reason is { Length: > 0 }, looks.Reason);
        }
        finally
        {
            Environment.SetEnvironmentVariable("RETOUCHSTUDIO_RECOVERY", previous);
        }
    }

    // MARK: With a document, in the real window

    /// <summary>
    /// Window #6 measured the shell at rest and found the mount lying about the state: the
    /// empty-state canvas still advertised after the photo arrived (D3), the nav strip and status
    /// pill missing while a document was open (D6), an unsaved dot over an unedited photo (D8),
    /// the zoom cluster overlapping the pill row (D7), and the recents card still promising a drop
    /// after the drop had happened (D10). Every one of those is a question about the mounted
    /// window, which the state group above cannot answer because it never builds one. This group
    /// does: the real MainWindow on the harness's UI thread - the only thread the application's
    /// resources exist on - the fixture opened through the window's own view model, then the gates,
    /// bands and card copy read off the laid-out tree at the reference's content size and at the
    /// measured minimum client size. Nothing is shown; measure-arrange-update is what makes a
    /// trigger's target visibility, an ActualWidth and a TransformToVisual position real numbers.
    /// </summary>
    private static async Task WindowWithDocument(string root, string fixture)
    {
        var window = new MainWindow();
        var content = window.Content as FrameworkElement;
        var vm = window.DataContext as EditorViewModel;
        var shell = (window.FindName("LeftColumn") as FrameworkElement)?.DataContext
                      as ShellState;

        var emptySlot = window.FindName("EmptyStateSlot") as ContentControl;
        var emptyHost = window.FindName("EmptyStateHost") as FrameworkElement;
        var navSlot = window.FindName("NavDockSlot") as ContentControl;
        var statusSlot = window.FindName("StatusPillSlot") as ContentControl;
        var dotSlot = window.FindName("DotSlot") as ContentControl;
        var navDock = window.FindName("NavDock") as FrameworkElement;
        var statusPill = window.FindName("StatusPill") as FrameworkElement;
        var zoomDock = window.FindName("ZoomDock") as FrameworkElement;
        var previewHost = window.FindName("PreviewHost") as FrameworkElement;
        var statusHint = window.FindName("StatusHint") as TextBlock;

        var missing = new List<string>();
        if (content is null) { missing.Add("Content"); }
        if (vm is null) { missing.Add("DataContext"); }
        if (shell is null) { missing.Add("ShellState"); }
        if (emptySlot is null) { missing.Add("EmptyStateSlot"); }
        if (emptyHost is null) { missing.Add("EmptyStateHost"); }
        if (navSlot is null) { missing.Add("NavDockSlot"); }
        if (statusSlot is null) { missing.Add("StatusPillSlot"); }
        if (dotSlot is null) { missing.Add("DotSlot"); }
        if (navDock is null) { missing.Add("NavDock"); }
        if (statusPill is null) { missing.Add("StatusPill"); }
        if (zoomDock is null) { missing.Add("ZoomDock"); }
        if (previewHost is null) { missing.Add("PreviewHost"); }
        if (statusHint is null) { missing.Add("StatusHint"); }
        Check("the window group found every part it is about to measure",
              missing.Count == 0, string.Join(", ", missing));
        if (missing.Count > 0 || content is null || vm is null || shell is null
            || emptySlot is null || emptyHost is null || navSlot is null || statusSlot is null
            || dotSlot is null || navDock is null || statusPill is null || zoomDock is null
            || previewHost is null || statusHint is null)
        {
            return;
        }

        Layout(content, DesignMetrics.ContentWidth, DesignMetrics.ContentHeight);
        var gated = new[] { "bar.unsavedDot", "shell.navDock", "shell.rail", "shell.status" };
        Check("before the photo the empty state owns the canvas and the gated regions sleep",
              emptySlot.Content is not null && Mounted(emptyHost, content)
              && navSlot.Content is null && statusSlot.Content is null && dotSlot.Content is null,
              $"empty={emptySlot.Content?.GetType().Name}, nav={navSlot.Content?.GetType().Name}, "
              + $"pill={statusSlot.Content?.GetType().Name}, dot={dotSlot.Content?.GetType().Name}");
        var restPeers = PeerIds(content);
        Check("at rest the platform's tree carries the empty state and none of the gated ids (P1)",
              restPeers.Contains("canvas.emptyState")
              && gated.All(id => !restPeers.Contains(id)),
              $"empty={restPeers.Contains("canvas.emptyState")}, "
              + $"leaked [{string.Join(",", gated.Where(restPeers.Contains))}]");

        // P4 negative control, at rest. Window #8 measured every Skin slider with a document open
        // as RangeValue-IsReadOnly=True and read that shape as a product defect. The mechanism is
        // WPF's own: RangeBaseAutomationPeer answers IsReadOnly with !IsEnabled() and refuses
        // SetValue with ElementNotEnabledException while the element is off. This proves the
        // refused shape on a wired row in the state the row is supposed to be off in, so the
        // post-open block below can tell "off because no photo" from "off because no engine".
        //
        // The Color & Light section has to be opened first for its rows to exist at all: a
        // collapsed accordion body is never laid out, so its ItemsControl never realizes the row
        // containers, and the walk finds no row.exposure until the section opens. The wired rows
        // of this window were in a collapsed panel while window #8 probed, so no tree walk could
        // reach them; the Skin rows it could reach are the ones this host does not wire.
        shell.OpenSection("inspector.tone");
        Layout(content, DesignMetrics.ContentWidth, DesignMetrics.ContentHeight);
        var restExposure = SliderById(content, "row.exposure");
        var restProvider = restExposure is null ? null : RangeProvider(restExposure);
        var restRefusal = restExposure is null ? "missing" : RefuseWrite(restExposure, 25);
        Check("with no photo open a wired slider is off and its range peer refuses the write (P4)",
              restExposure is not null && Mounted(restExposure, content)
              && !restExposure.IsEnabled && restProvider?.IsReadOnly == true
              && restRefusal == "ElementNotEnabledException",
              $"found={restExposure is not null}, "
              + $"mounted={restExposure is not null && Mounted(restExposure, content)}, "
              + $"enabled={restExposure?.IsEnabled}, readonly={restProvider?.IsReadOnly}, "
              + $"refusal={restRefusal}");

        // The launch state is restored: Skin is the section the reference opens on
        // (InspectorView.swift:13), and every check after this one reads the window as it launches.
        shell.OpenSection("inspector.skin");
        Layout(content, DesignMetrics.ContentWidth, DesignMetrics.ContentHeight);

        // P2, at the reference's content size: the status card's action row sits inside the
        // left column's viewport, not below its fold - window #7 measured it cut at C01.
        CheckLeftRowFits(window, content, DesignMetrics.ContentWidth, DesignMetrics.ContentHeight,
                         scroll: false);

        // The parity bundle (G3, G4, G5, G9) read off the laid-out at-rest tree: these are
        // shape facts about the mounted window, the same facts the C01 capture measured, so
        // each one is measured here rather than asserted from the markup text.
        var all = Descendants(content).ToList();

        // G3: the privacy line sits in the card foot, below the action button - the reference's
        // own order (ToolPanel.swift:108-112 header subtitle is the Quick Edit name; the note
        // prints under the controls, ref-left-column.png). Under the header is the defect.
        var note = all.OfType<TextBlock>().FirstOrDefault(t => t.Text == ShellCopy.AiLocalNote);
        var removeBtn = all.OfType<FrameworkElement>().FirstOrDefault(e =>
            AutomationProperties.GetAutomationId(e) == "card.ai.remove");
        var aiCard = all.OfType<FrameworkElement>().FirstOrDefault(e =>
            AutomationProperties.GetAutomationId(e) == "card.ai");
        Check("the privacy line sits below the action button inside the AI card's foot (G3)",
              note is not null && removeBtn is not null && aiCard is not null
              && Mounted(note, content) && Ancestor<FrameworkElement>(note) is not null
              && Tree(aiCard).Contains(note)
              && all.IndexOf(note) > all.IndexOf(removeBtn),
              $"note={note?.GetType().Name}, remove={removeBtn?.GetType().Name}, "
              + $"noteIdx={(note is null ? -1 : all.IndexOf(note))}, "
              + $"removeIdx={(removeBtn is null ? -1 : all.IndexOf(removeBtn))}");

        // G4: the card shows two rows of three - the preset row (Remove object, Heal, Reimagine)
        // and the mask row (Point, Brush, Box) below it. A WrapPanel let the long chip titles
        // push the third chip onto its own line (the capture's 2/1/2); the UniformGrid cells are
        // the reference's maxWidth:.infinity geometry (Components.swift:445-472), so each grid is
        // one row of three equal-width cells and the mask grid sits below the chip grid.
        var grids = all.OfType<UniformGrid>().ToList();
        var chipRows = grids.Count > 0 ? RowsOf(grids[0]) : new List<List<FrameworkElement>>();
        var maskRows = grids.Count > 1 ? RowsOf(grids[1]) : new List<List<FrameworkElement>>();
        Check("the AI card lays its chips out as two equal rows of three (G4)",
              grids.Count >= 2 && grids[0].Columns == 3 && grids[1].Columns == 3
              && chipRows.Count == 1 && chipRows[0].Count == 3 && WidthsEqual(chipRows[0])
              && maskRows.Count == 1 && maskRows[0].Count == 3 && WidthsEqual(maskRows[0])
              && grids[1].TransformToVisual(grids[0]).Transform(new Point(0, 0)).Y > 0,
              $"grids={grids.Count}, chipRows=[{string.Join(",", chipRows.Select(r => r.Count.ToString()))}], "
              + $"maskRows=[{string.Join(",", maskRows.Select(r => r.Count.ToString()))}], "
              + $"equalWidths=({chipRows.All(WidthsEqual)},{maskRows.All(WidthsEqual)}), "
              + $"rowsBelow={(grids.Count > 1 ? grids[1].TransformToVisual(grids[0]).Transform(new Point(0, 0)).Y > 0 : false)}");

        // G5: the empty state reads as one recessed capsule holding the words, not a bold
        // heading, and Open/Reset are bare words on one row - no filled button, no grey chrome
        // (ToolPanel.swift:407-464, Components.swift:602-628).
        var statusTitle = all.OfType<TextBlock>().FirstOrDefault(t =>
            AutomationProperties.GetAutomationId(t) == "card.status.title");
        var capsule = statusTitle is null ? null : Ancestor<Border>(statusTitle);
        var openBtn = all.OfType<Button>().FirstOrDefault(e =>
            AutomationProperties.GetAutomationId(e) == "card.status.open");
        var resetBtn = all.OfType<Button>().FirstOrDefault(e =>
            AutomationProperties.GetAutomationId(e) == "card.status.reset");
        var openTop = openBtn is not null && resetBtn is not null
            ? resetBtn.TransformToVisual(content).Transform(new Point(0, 0)).Y
              - openBtn.TransformToVisual(content).Transform(new Point(0, 0)).Y
            : double.NaN;
        Check("the empty state is a capsule pill with plain Open and Reset on one row (G5)",
              statusTitle is not null && capsule is not null
              && capsule.CornerRadius.TopLeft >= 999
              && statusTitle.FontWeight <= FontWeights.Medium
              && openBtn is not null && resetBtn is not null && Math.Abs(openTop) < 0.5
              && TransparentChrome(openBtn) && TransparentChrome(resetBtn)
              && !AccentPainted(openBtn) && !AccentPainted(resetBtn),
              $"capsule={capsule?.CornerRadius.TopLeft}, weight={statusTitle?.FontWeight}, "
              + $"rowDelta={openTop:0.##}, chrome=({TransparentChrome(openBtn)},{TransparentChrome(resetBtn)}), "
              + $"accentPainted=({AccentPainted(openBtn)},{AccentPainted(resetBtn)})");

        // G9: the strength value read-outs paint in the neutral text token, not the accent -
        // the reference renders every value in Theme.text (ToolPanel.swift:385-386,
        // Components.swift:362-363), and the probe measured zero accent pixels in the reference
        // value column against 639 warm pixels in the Windows build before this change.
        var strengths = all.OfType<FrameworkElement>().FirstOrDefault(e =>
            AutomationProperties.GetAutomationId(e) == "card.smart.strengths");
        var values = strengths is null
            ? new List<TextBlock>()
            : Tree(strengths).OfType<TextBlock>()
                .Where(t => t.Text.EndsWith("%", StringComparison.Ordinal)).ToList();
        var textInk = Table["RsText"] as Brush;
        Check("the strength value labels paint in the neutral text ink and read uppercased (G9, G2)",
              values.Count == 2 && textInk is not null
              && values.All(v => v.Foreground is SolidColorBrush vInk
                  && Argb(vInk.Color) == Argb(((SolidColorBrush)textInk).Color))
              && values.Select(v => v.Text).SequenceEqual(new[] { "70%", "100%" },
                  StringComparer.Ordinal)
              && Tree(strengths!).OfType<TextBlock>()
                  .Any(t => t.Text == "AUTO RETOUCH")
              && Tree(strengths!).OfType<TextBlock>()
                  .Any(t => t.Text == "AUTO COLOR & LIGHT"),
              $"values={string.Join("/", values.Select(v => v.Text))}, "
              + $"ink={string.Join(",", values.Select(v => Argb((v.Foreground as SolidColorBrush)?.Color ?? Colors.Transparent)))}");

        // CR F4: the header ink follows the section's state. The reference splits it (shut panels
        // read Theme.muted, the open one Theme.text - InspectorView.swift:1114-1116), and the
        // captured bands confirm the split once the empty state's 0.5 column opacity
        // (InspectorView.swift:47) is accounted for: shut max=98 against open skin max=137
        // (make-crops.log). Windows used to paint every header in the one faint ink. Skin is the
        // launch-expanded section and Presets a shut one, so this reads both states off the
        // mounted tree without changing any state.
        FrameworkElement? HeaderById(string sectionId) =>
            all.OfType<FrameworkElement>().FirstOrDefault(e =>
                AutomationProperties.GetAutomationId(e) == sectionId);
        var shutHead = HeaderById("inspector.presets");
        var openHead = HeaderById("inspector.skin");
        var shutTitle = shutHead is null ? null : Descendants(shutHead).OfType<TextBlock>().FirstOrDefault();
        var openTitle = openHead is null ? null : Descendants(openHead).OfType<TextBlock>().FirstOrDefault();
        var mutedInk = Table["RsMuted"] as SolidColorBrush;
        var openTextInk = Table["RsText"] as SolidColorBrush;
        Check("section header ink follows the section state - a shut header reads muted and the "
              + "open one reads text (CR F4)",
              shutTitle is not null && openTitle is not null
              && mutedInk is not null && openTextInk is not null
              && shutTitle.Foreground is SolidColorBrush shutFill
              && Argb(shutFill.Color) == Argb(mutedInk.Color)
              && openTitle.Foreground is SolidColorBrush openFill
              && Argb(openFill.Color) == Argb(openTextInk.Color),
              $"shut={Argb((shutTitle?.Foreground as SolidColorBrush)?.Color ?? Colors.Transparent):X8} "
              + $"vs muted={Argb(mutedInk?.Color ?? Colors.Transparent):X8}, "
              + $"open={Argb((openTitle?.Foreground as SolidColorBrush)?.Color ?? Colors.Transparent):X8} "
              + $"vs text={Argb(openTextInk?.Color ?? Colors.Transparent):X8}");

        // C-1/C-2: the empty-state column dimming. The reference dims BOTH side columns to 0.5
        // until a photo opens (InspectorView.swift:47, ToolPanel.swift:32 - applied on the column
        // frame, so the card fill, hairlines, headers and sliders dim together; the reference's
        // 98/137 header bands are exactly these inks composited at 0.5 over the card). The
        // trigger must sit on the column ScrollViewer, not the inner stack: the stacks are
        // re-handed ShellState in the constructor (MainWindow.xaml.cs:112-113), where HasDocument
        // does not exist. Reading the live style and DataContext off the mounted element is the
        // non-vacuous half: a dead path never fires the trigger, and a trigger bound to the wrong
        // object never un-fires when the photo arrives (checked below, after the open).
        var leftStack = window.FindName("LeftColumn") as FrameworkElement;
        var rightStack = window.FindName("AccordionHost") as FrameworkElement;
        var leftViewer = leftStack is null ? null : ScrollParent(leftStack);
        var rightViewer = rightStack is null ? null : ScrollParent(rightStack);
        bool DimTriggered(Style? style) =>
            style is not null && style.Triggers.OfType<DataTrigger>().Any(t =>
                (t.Binding as Binding)?.Path?.Path == "HasDocument"
                && t.Value?.ToString() == "False"
                && t.Setters.OfType<Setter>().Any(s =>
                    s.Property == UIElement.OpacityProperty
                    && s.Value is double opacity && Math.Abs(opacity - 0.5) < 0.001));
        var dimCards = new[] { "card.smart", "card.ai", "card.status" };
        var leftCovered = leftViewer is null
            ? Array.Empty<string>()
            : dimCards.Where(id => Tree(leftViewer).OfType<FrameworkElement>().Any(e =>
                AutomationProperties.GetAutomationId(e) == id)).ToArray();
        Check("both side columns dim to the reference's empty-state half-opacity, covering the "
              + "cards and the accordion rather than only the headers (C-1, C-2)",
              leftViewer is not null && rightViewer is not null
              && Mounted(leftViewer, content) && Mounted(rightViewer, content)
              && Math.Abs(leftViewer.Opacity - 0.5) < 0.001
              && Math.Abs(rightViewer.Opacity - 0.5) < 0.001
              && DimTriggered(leftViewer.Style) && DimTriggered(rightViewer.Style)
              && leftCovered.Length == dimCards.Length
              && rightStack is not null && Tree(rightViewer).Contains(rightStack),
              $"opacity=({leftViewer?.Opacity},{rightViewer?.Opacity}), "
              + $"triggered=({DimTriggered(leftViewer?.Style)},{DimTriggered(rightViewer?.Style)}), "
              + $"left covers [{string.Join(",", leftCovered)} of {dimCards.Length}], "
              + $"right covers accordion={(rightViewer is not null && rightStack is not null && Tree(rightViewer).Contains(rightStack))}");
        Check("the dimming trigger binds the live view-model's HasDocument on both columns, not a "
              + "dead path (C-1, C-2)",
              leftViewer is not null && rightViewer is not null
              && ReferenceEquals(leftViewer.DataContext, vm)
              && ReferenceEquals(rightViewer.DataContext, vm) && !vm.HasDocument,
              $"left={leftViewer?.DataContext?.GetType().Name}, "
              + $"right={rightViewer?.DataContext?.GetType().Name}, "
              + $"sameInstance=({ReferenceEquals(leftViewer?.DataContext, vm)},"
              + $"{ReferenceEquals(rightViewer?.DataContext, vm)}), hasDocument={vm.HasDocument}");

        var previous = Environment.GetEnvironmentVariable("RETOUCHSTUDIO_RECOVERY");
        Environment.SetEnvironmentVariable("RETOUCHSTUDIO_RECOVERY",
            Path.Combine(root, "shell-live-window-recovery"));
        try
        {
            // Opened through the window's own view model, on the thread that owns its resources,
            // awaited natively: the open awaits codec and resize tasks whose continuations post
            // back to this dispatcher, so a blocking wait here would deadlock the group.
            await vm.OpenImageAsync(fixture);
            Check("the window's own view model took the photo", vm.HasDocument, vm.Status);
            if (!vm.HasDocument)
            {
                return;
            }
            Layout(content, DesignMetrics.ContentWidth, DesignMetrics.ContentHeight);

            // D3 + P1: the empty state leaves the visual tree the moment the document arrives, so
            // the platform builds no peer for it (CompareCanvas.swift:113-114 gates the whole
            // canvas dock on hasImage; window #7 measured it still laid out behind the photo).
            Check("the empty state leaves the canvas once the photo arrives (D3, P1)",
                  emptySlot.Content is null && !Mounted(emptyHost, content),
                  $"slot={emptySlot.Content?.GetType().Name}, mounted={Mounted(emptyHost, content)}");

            // C-1/C-2, the runtime half: the arriving photo un-fires the trigger through the real
            // property change (EditorViewModel raises HasDocument on open at :898 and on close at
            // :937), returning both columns to full opacity - the populated state where the
            // reference's headers read 163/242 at 1.0, not the dimmed 98/137.
            Check("both side columns return to full opacity once the photo is open (C-1, C-2)",
                  leftViewer is not null && rightViewer is not null
                  && Math.Abs(leftViewer.Opacity - 1.0) < 0.001
                  && Math.Abs(rightViewer.Opacity - 1.0) < 0.001,
                  $"left={leftViewer?.Opacity:0.###}, right={rightViewer?.Opacity:0.###}");

            // D6 + P1: the nav strip and the status pill own the canvas while a document is open,
            // the zoom cluster stays reachable in the same band, and the tree now carries them.
            Check("the nav strip and the status pill take the canvas once the photo arrives (D6)",
                  navSlot.Content == navDock && Mounted(navDock, content)
                  && statusSlot.Content == statusPill && Mounted(statusPill, content)
                  && zoomDock.Visibility == Visibility.Visible,
                  $"nav={navSlot.Content?.GetType().Name}/{Mounted(navDock, content)}, "
                  + $"pill={statusSlot.Content?.GetType().Name}/{Mounted(statusPill, content)}, "
                  + $"zoom visible={zoomDock.Visibility}");
            var openPeers = PeerIds(content);
            var missingOpen = new[] { "shell.navDock", "shell.rail", "shell.status" }
                .Where(id => !openPeers.Contains(id)).ToArray();
            Check("with a photo open the tree carries the dock, the rail and the pill, and drops "
                  + "the empty state and the sleeping dot (P1)",
                  openPeers.Contains("shell.navDock") && openPeers.Contains("shell.rail")
                  && openPeers.Contains("shell.status") && !openPeers.Contains("canvas.emptyState")
                  && !openPeers.Contains("bar.unsavedDot"),
                  $"missing [{string.Join(",", missingOpen)}], "
                  + $"empty={openPeers.Contains("canvas.emptyState")}, "
                  + $"dot={openPeers.Contains("bar.unsavedDot")}");

            // D8 + P1, clean: an open photo with no edit keeps the dot asleep, and the slot keeps
            // it out of the tree as well (TopBar.swift:110-113 gates it on hasUnsavedChanges).
            Check("the unsaved dot sleeps over an open photo with no edit (D8, P1)",
                  !vm.IsDirty && !shell.ShowsUnsavedDot && dotSlot.Content is null,
                  $"dirty={vm.IsDirty}, shell={shell.ShowsUnsavedDot}, "
                  + $"slot={dotSlot.Content?.GetType().Name}");

            // P4, the read-only half. Window #8's four candidates are Skin rows, and Skin is the
            // panel this host does not render: the section carries "Skin retouching happens on the
            // Mac version" and its rows name no engine key (InspectorCatalog.SkinRows), so they
            // are unwired by design and a document being open cannot enable them. This runs while
            // Skin is still the launch-expanded section - the exact state window #8 measured -
            // and proves the refusal is the designed one: off, read-only, refused, with the
            // panel's own reason beside them.
            var candidates = new[] { "row.skinSmoothing", "row.texturePreserve", "row.skinTone",
                                     "row.skinBrightness" };
            var shapes = candidates.Select(id =>
            {
                var slider = SliderById(content, id);
                var provider = slider is null ? null : RangeProvider(slider);
                return (Id: id, Slider: slider, Provider: provider,
                        Refusal: slider is null ? "missing" : RefuseWrite(slider, 30));
            }).ToArray();
            Check("window #8's four candidates stay read-only by design, each refused the same "
                  + "way, and the panel says why (P4)",
                  shell.Section("skin").Reason is { Length: > 0 }
                  && shell.Section("skin").Reason!.Contains("Mac version")
                  && shapes.All(shape => shape.Slider is not null && !shape.Slider.IsEnabled
                      && shape.Provider?.IsReadOnly == true
                      && shape.Refusal == "ElementNotEnabledException"),
                  string.Join(" | ", shapes.Select(shape =>
                      $"{shape.Id}: enabled={shape.Slider?.IsEnabled}, "
                      + $"readonly={shape.Provider?.IsReadOnly}, refusal={shape.Refusal}")));

            // P4, the writable half. The wired rows are the Color & Light nine, and they sit in a
            // collapsed panel at launch - opened here through the product's own section route, the
            // same one the accordion header's command runs. With a photo open these rows are live,
            // writable through the very pattern window #8's driver reached for, and the write
            // lands in the engine. This runs while the document is still clean, so the UIA write
            // below is the document's first edit, and its wake of the unsaved dot is the D8 half
            // window #8 could not exercise.
            shell.OpenSection("inspector.tone");
            Layout(content, DesignMetrics.ContentWidth, DesignMetrics.ContentHeight);
            var openExposure = SliderById(content, "row.exposure");
            var openProvider = openExposure is null ? null : RangeProvider(openExposure);
            Check("with a photo open a wired slider is live and its range peer reports it writable (P4)",
                  openExposure is not null && Mounted(openExposure, content)
                  && openExposure.IsEnabled && openProvider?.IsReadOnly == false
                  && openProvider.Value is double resting && Math.Abs(resting) < 1e-9,
                  $"enabled={openExposure?.IsEnabled}, readonly={openProvider?.IsReadOnly}, "
                  + $"value={openProvider?.Value}");

            var vibrance = SliderById(content, "row.vibrance");
            var vibranceProvider = vibrance is null ? null : RangeProvider(vibrance);
            vibranceProvider?.SetValue(15);
            Layout(content, DesignMetrics.ContentWidth, DesignMetrics.ContentHeight);
            var writtenDot = dotSlot.Content as FrameworkElement;
            var engineVibrance = vm.Adjustments.First(item => item.Key == "vibrance");
            Check("the range-value write an automation driver makes is the first edit, it reaches "
                  + "the engine, and it wakes the unsaved dot (D8 wake half, P4)",
                  vibranceProvider?.IsReadOnly == false
                  && Math.Abs(engineVibrance.Value - 15) < 1e-9
                  && Math.Abs(vm.Adjustments.First(item => item.Key == "exposure").Value) < 1e-9
                  && vm.IsDirty && shell.ShowsUnsavedDot && shell.ShowsEdited
                  && writtenDot is not null && Mounted(writtenDot, content),
                  $"engine={engineVibrance.Value}, dirty={vm.IsDirty}, "
                  + $"shell={shell.ShowsUnsavedDot}, dot={dotSlot.Content?.GetType().Name}");

            var contrast = SliderById(content, "row.contrast");
            var contrastProvider = contrast is null ? null : RangeProvider(contrast);
            contrastProvider?.SetValue(30);
            var engineContrast = vm.Adjustments.First(item => item.Key == "contrast");
            Check("a second wired row takes the same route through its own peer (P4)",
                  contrast?.IsEnabled == true && contrastProvider?.IsReadOnly == false
                  && Math.Abs(engineContrast.Value - 30) < 1e-9,
                  $"enabled={contrast?.IsEnabled}, engine={engineContrast.Value}");

            // D8 + P1, edited: the view model's engine write keeps the dot awake and the slot
            // holds it in the tree - ShellState raises ShowsUnsavedDot when the session reports
            // IsDirty. The P4 block above made the first edit through the range-value pattern;
            // this is the same fact measured through the view model's own door.
            vm.Adjustments.First(item => item.Key == "exposure").Value = 25;
            Layout(content, DesignMetrics.ContentWidth, DesignMetrics.ContentHeight);
            var dot = dotSlot.Content as FrameworkElement;
            var dotMounted = dot is not null && Mounted(dot, content);
            Check("the engine write keeps the dot awake and returns it to the tree (D8, P1)",
                  vm.IsDirty && shell.ShowsUnsavedDot && shell.ShowsEdited
                  && dot is not null && dotMounted,
                  $"dirty={vm.IsDirty}, shell={shell.ShowsUnsavedDot}, "
                  + $"slot={dotSlot.Content?.GetType().Name}, mounted={dotMounted}");
            var editedPeers = PeerIds(content);
            Check("the edited tree carries the dot (P1)",
                  editedPeers.Contains("bar.unsavedDot"), string.Empty);

            // D10: the recents card reads the photo that is open, and its second line promises
            // another drop rather than the first - both from the same state the gate above reads.
            var card = Descendants(content).OfType<FrameworkElement>().FirstOrDefault(element =>
                AutomationProperties.GetAutomationId(element) == "card.status");
            var cardTitle = card is null
                ? null
                : Descendants(card).OfType<TextBlock>().FirstOrDefault(text =>
                    AutomationProperties.GetAutomationId(text) == "card.status.title");
            Check("the recents card reads the open photo and the open-hint copy (D10)",
                  cardTitle is not null && cardTitle.Text == vm.ImageName
                  && statusHint.Text == ShellCopy.DropHintOpen
                  && shell.DropHint == ShellCopy.DropHintOpen
                  && shell.StatusTitle == vm.ImageName,
                  $"card='{cardTitle?.Text}' vs '{vm.ImageName}', "
                  + $"hint='{statusHint.Text}', shell hint='{shell.DropHint}'");

            // D7: the zoom cluster must not sit on top of the nav strip or the pill at either
            // size. Position-based, because that is what the screenshot measured: each element's
            // corner transformed into the canvas host, then compared against its neighbour.
            foreach (var (width, height) in new[]
                     {
                         (DesignMetrics.ContentWidth, DesignMetrics.ContentHeight),
                         // The measured client floor: the window refused 1000x600 and gave its
                         // DesignMetrics minimum (1120x700), whose client area measured 1104x661.
                         (DesignMetrics.MinWidth - 16, DesignMetrics.MinHeight - 39),
                     })
            {
                Layout(content, width, height);
                var zoomOrigin = zoomDock.TransformToVisual(previewHost)
                    .Transform(new Point(0, 0));
                var navOrigin = navDock.TransformToVisual(previewHost)
                    .Transform(new Point(0, 0));
                var pillOrigin = statusPill.TransformToVisual(previewHost)
                    .Transform(new Point(0, 0));
                var band = zoomOrigin.Y + zoomDock.ActualHeight <= navOrigin.Y + 0.5;
                var side = pillOrigin.X + statusPill.ActualWidth <= zoomOrigin.X - 0.5;
                Check($"the zoom cluster clears the nav strip and the pill at {width:0}x{height:0} (D7)",
                      band && side,
                      $"band={band} (zoom bottom {zoomOrigin.Y + zoomDock.ActualHeight:0} vs nav "
                      + $"top {navOrigin.Y:0}), side={side} (pill right "
                      + $"{pillOrigin.X + statusPill.ActualWidth:0} vs zoom left {zoomOrigin.X:0}); "
                      + $"host {previewHost.ActualWidth:0}x{previewHost.ActualHeight:0}");

                // P2 at the same two sizes: the action row must sit whole inside the viewport at
                // the content size, and the column's scroll must reach it whole at the client
                // floor, where the reference's own column also scrolls (ToolPanel.swift:11-27).
                CheckLeftRowFits(window, content, width, height,
                                 scroll: height < DesignMetrics.ContentHeight);
            }

            // C1-C3 (TE cycle 2 §2.3): commit 69d5fd9's harness fixes rest on exactly this
            // realization contract — the crop chip and the format box join the built tree only
            // once their host body is open, and an open-again call cannot close it. Measured
            // headless on the live window: nothing is shown, and the section state is restored
            // to both-bodies-closed before C52 below measures its export-alone phase, so every
            // later group sees what it saw before this block existed.
            Button? HoldChip() => Descendants(content).OfType<Button>().FirstOrDefault(e =>
                AutomationProperties.GetName(e) == "Enter a custom crop ratio");
            ComboBox? HoldFormatBox() => Descendants(content).OfType<ComboBox>().FirstOrDefault(e =>
                AutomationProperties.GetAutomationId(e) == "export.format");
            Check("with both host bodies closed neither the crop chip nor the export.format "
                  + "box is in the built tree — the collapsed rest state CI's crop failure "
                  + "measured (C1)",
                  HoldChip() is null && HoldFormatBox() is null,
                  $"chip={HoldChip() is not null}, box={HoldFormatBox() is not null}");
            shell.OpenSection("inspector.crop");
            Layout(content, DesignMetrics.ContentWidth, DesignMetrics.ContentHeight);
            var holdChip = HoldChip();
            Check("OpenSection(inspector.crop) realizes the chip RunCrop looks up, with the "
                  + "content the markup gives it (C1)",
                  holdChip is not null && (holdChip.Content as string) == "Custom…",
                  holdChip is null ? "no chip after the open" : holdChip.Content as string);
            shell.OpenSection("inspector.crop");
            Layout(content, DesignMetrics.ContentWidth, DesignMetrics.ContentHeight);
            Check("OpenSection on the already-open host body stays idempotent, so RunCrop's "
                  + "post-apply re-open cannot double-toggle the caption shut (C3)",
                  shell.Crop.IsExpanded && HoldChip() is not null,
                  $"crop={shell.Crop.IsExpanded}");
            shell.OpenSection("inspector.export");
            Layout(content, DesignMetrics.ContentWidth, DesignMetrics.ContentHeight);
            var holdBox = HoldFormatBox();
            var holdInitial = holdBox is null ? null : vm.ExportFormat;
            string? holdPicked = null;
            string? holdEngine = null;
            if (holdBox is not null)
            {
                holdBox.SelectedValue = "png";
                holdPicked = (holdBox.SelectedItem as ComboBoxItem)?.Content as string;
                holdEngine = vm.ExportFormat;
                holdBox.SelectedValue = holdInitial;
            }
            Check("OpenSection(inspector.export) realizes the export.format box and a Tag-driven "
                  + "selection reads back through the box and the view model — SelectFormat's "
                  + "interaction minus the UIA client — with the default restored (C2)",
                  holdPicked == "PNG" && holdEngine == "png" && vm.ExportFormat == holdInitial,
                  $"box={holdBox is not null}, picked={holdPicked}, engine={holdEngine}, "
                  + $"initial={holdInitial}, restored={vm.ExportFormat}");
            // Hand C52 the same rest state it assumed before this block existed.
            shell.Crop.IsExpanded = false;
            shell.Export.IsExpanded = false;
            Layout(content, DesignMetrics.ContentWidth, DesignMetrics.ContentHeight);

            // C52: the Export panel is this host's own addition to the inspector column ("the crop
            // and export panels this host has and macOS does not", MainWindow.xaml:844-846), and
            // the macOS export UI scrolls by design: the sheet's own comment says "the shell
            // scrolls instead of pushing Save past the bottom of the sheet" (EditorView.swift:
            // 130-131), its content sits in a ScrollView capped at 520 (:132, :227), and the
            // inspector column is a ScrollView too (InspectorView.swift:19). Window #11 measured
            // row.exportQuality cut 10 px at the 1320x860 fold (te-ui-window-run-2006.md section
            // 10). The recorded decision is NOT to force-fit: the Windows export spacing already
            // matches the sheet's group rhythm (8/8/2 against the sheet's 18/8/2), and tightening
            // it below the reference would trade one parity for another, so the fact that must
            // hold headlessly is reachability - the column's own scroll brings every export
            // control wholly into the viewport. The numbers print as a measure line so the log
            // carries the bounds, not just a verdict.
            //
            // The dump explains the clip's cause. Window #11's C52 capture had Crop AND Export
            // open together (C52-export-expanded-inspector.uia.tsv, archive-w11-5bacd1d: crop
            // header 589-619 with its body running down to export's header at 820-853, export
            // slider 949-971 under the 961 fold, inspector.root 178-1193 at scroll offset 0).
            // Both are host-body sections exempt from the accordion's one-open rule (ShellState.cs:
            // 327 closes only sections without a host body, InspectorCatalog.cs:285,291 mark crop
            // and export), so the pair is a legitimate product state rather than a defect - and
            // macOS has no equivalent state to match because its export lives in a scrolling sheet
            // outside the inspector entirely. Both states are therefore measured: export alone,
            // and the crop+export pair window #11 captured.
            shell.OpenSection("inspector.export");
            Layout(content, DesignMetrics.ContentWidth, DesignMetrics.ContentHeight);
            var exportSlider = SliderById(content, "row.exportQuality");
            var exportRun = Descendants(content).OfType<FrameworkElement>().FirstOrDefault(e =>
                AutomationProperties.GetAutomationId(e) == "export.run");
            var metadataBox = Descendants(content).OfType<CheckBox>().FirstOrDefault(c =>
                (c.Content as string)?.StartsWith("Keep camera metadata",
                    StringComparison.Ordinal) == true);
            var exportViewer = exportSlider is null ? null : ScrollParent(exportSlider);
            if (exportSlider is null || exportRun is null || metadataBox is null
                || exportViewer is null)
            {
                Check("the export section's controls are measured at 1320x860 (C52)", false,
                      $"slider={exportSlider?.GetType().Name}, run={exportRun?.GetType().Name}, "
                      + $"checkbox={metadataBox?.GetType().Name}, "
                      + $"viewer={exportViewer?.GetType().Name}");
                return;
            }
            var exportViewport = new Rect(0, 0, exportViewer.ActualWidth, exportViewer.ActualHeight);
            Rect ExportRect(FrameworkElement element)
            {
                var origin = element.TransformToVisual(exportViewer).Transform(new Point(0, 0));
                return new Rect(origin, new Size(element.ActualWidth, element.ActualHeight));
            }
            var sliderAtRest = ExportRect(exportSlider);
            var boxAtRest = ExportRect(metadataBox);
            var runAtRest = ExportRect(exportRun);
            exportViewer.ScrollToEnd();
            exportViewer.UpdateLayout();
            var sliderScrolled = ExportRect(exportSlider);
            var boxScrolled = ExportRect(metadataBox);
            var runScrolled = ExportRect(exportRun);
            Console.WriteLine($"  C52 measure at {DesignMetrics.ContentWidth:0}x"
                              + $"{DesignMetrics.ContentHeight:0}: viewport="
                              + $"{exportViewport.Width:0}x{exportViewport.Height:0}, "
                              + $"extent={exportViewer.ExtentHeight:0}, "
                              + $"scrollable={exportViewer.ScrollableHeight:0}; "
                              + $"slider rest={sliderAtRest} scrolled={sliderScrolled}; "
                              + $"checkbox rest={boxAtRest} scrolled={boxScrolled}; "
                              + $"run rest={runAtRest} scrolled={runScrolled}; "
                              + $"fold={exportViewport.Bottom:0}, sliderBottomRest="
                              + $"{sliderAtRest.Bottom:0}");
            Check("the export section's controls sit past the fold at 1320x860 by design and the "
                  + "column's scroll brings them wholly into the viewport (C52)",
                  Mounted(exportSlider, content)
                  && exportViewport.Contains(sliderScrolled)
                  && exportViewport.Contains(boxScrolled)
                  && exportViewport.Contains(runScrolled),
                  $"slider rest={sliderAtRest}, scrolled={sliderScrolled}, "
                  + $"checkbox scrolled={boxScrolled}, run scrolled={runScrolled}, "
                  + $"viewport={exportViewport}, scrollable={exportViewer.ScrollableHeight:0}");

            // Phase 2: the state window #11 actually measured - crop and export open together.
            // Scroll is pinned to the top before the rest measurements so the bounds are
            // comparable with the dump's (its inspector.root sat at the viewport top, offset 0).
            shell.OpenSection("inspector.crop");
            Layout(content, DesignMetrics.ContentWidth, DesignMetrics.ContentHeight);
            exportViewer.ScrollToTop();
            exportViewer.UpdateLayout();
            var bothViewport = new Rect(0, 0, exportViewer.ActualWidth, exportViewer.ActualHeight);
            var sliderBothRest = ExportRect(exportSlider);
            var boxBothRest = ExportRect(metadataBox);
            var runBothRest = ExportRect(exportRun);
            exportViewer.ScrollToEnd();
            exportViewer.UpdateLayout();
            var sliderBothScrolled = ExportRect(exportSlider);
            var boxBothScrolled = ExportRect(metadataBox);
            var runBothScrolled = ExportRect(exportRun);
            Console.WriteLine($"  C52 measure (crop+export both open) at "
                              + $"{DesignMetrics.ContentWidth:0}x{DesignMetrics.ContentHeight:0}: "
                              + $"viewport={bothViewport.Width:0}x{bothViewport.Height:0}, "
                              + $"extent={exportViewer.ExtentHeight:0}, "
                              + $"scrollable={exportViewer.ScrollableHeight:0}; "
                              + $"slider rest={sliderBothRest} scrolled={sliderBothScrolled}; "
                              + $"checkbox rest={boxBothRest} scrolled={boxBothScrolled}; "
                              + $"run rest={runBothRest} scrolled={runBothScrolled}; "
                              + $"fold={bothViewport.Bottom:0}, sliderBottomRest="
                              + $"{sliderBothRest.Bottom:0}");
            Check("with crop and export open together - the state window #11 measured - the "
                  + "export controls sit past the fold and the column's scroll still brings them "
                  + "wholly into the viewport (C52)",
                  Mounted(exportSlider, content)
                  && bothViewport.Contains(sliderBothScrolled)
                  && bothViewport.Contains(boxBothScrolled)
                  && bothViewport.Contains(runBothScrolled),
                  $"slider rest={sliderBothRest}, scrolled={sliderBothScrolled}, "
                  + $"checkbox scrolled={boxBothScrolled}, run scrolled={runBothScrolled}, "
                  + $"viewport={bothViewport}, scrollable={exportViewer.ScrollableHeight:0}");
        }
        finally
        {
            Environment.SetEnvironmentVariable("RETOUCHSTUDIO_RECOVERY", previous);
            // C4-B: this view model opened the fixture above, which fires the
            // adoption refresh - under the opted-in environment that launches a
            // real contained worker and creates an owned scratch root under
            // %TEMP%. The window is never shown or closed here (headless order),
            // so nothing else would ever dispose it; the same MINOR-8 contract
            // Program.cs applies to its own view models is applied here, and it
            // also covers the in-try early return when the open did not
            // produce a document.
            await vm.DisposeAiAsync();
        }
    }

    // MARK: Helpers

    /// <summary>
    /// Puts a template's or a style's visual through layout so its bindings evaluate and its
    /// children exist, then optionally hands it a data object. Nothing is shown.
    /// </summary>
    private static FrameworkElement Realize(object content, object? dataContext = null)
    {
        var element = (FrameworkElement)content;
        if (dataContext is not null)
        {
            element.DataContext = dataContext;
        }
        element.Measure(new Size(300, 400));
        element.Arrange(new Rect(0, 0, 300, 400));
        element.UpdateLayout();
        return element;
    }

    /// <summary>
    /// Puts the window's content through layout at the given size without showing anything - the
    /// same pass the load checks run, at the size the checks name. It is what makes a trigger's
    /// target visibility, an <c>ActualWidth</c> and a <c>TransformToVisual</c> position all real
    /// numbers rather than defaults.
    /// </summary>
    private static void Layout(FrameworkElement content, double width, double height)
    {
        content.Measure(new Size(width, height));
        content.Arrange(new Rect(0, 0, width, height));
        content.UpdateLayout();
    }

    /// <summary>
    /// Whether the element still climbs to the mount, walking the visual tree. The harness lays the
    /// window's content out but never the window itself, so the chain ends at the content root with
    /// a null parent - reaching that root is the same fact as reaching the window: the subtree is
    /// still connected. A subtree whose content was taken out of a slot answers false at the first
    /// hop, which is the fact window #7's P1 turned into a check: <c>IsVisible</c> and
    /// <c>Visibility</c> cannot tell a collapsed gate from a removed one, because a collapsed
    /// element stays in the visual tree.
    /// </summary>
    internal static bool Mounted(FrameworkElement element, FrameworkElement root)
    {
        DependencyObject? current = element;
        for (var hops = 0; current is not null && hops < 200; hops++)
        {
            if (current is Window || ReferenceEquals(current, root))
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    /// <summary>
    /// The automation ids the tree carries, headlessly: walk the visual tree from the mount and ask
    /// every element for the peer the platform would build for it. This is what window #7's captures
    /// measured - an id is present if and only if its element is still in the visual tree - and a
    /// subtree that left a slot contributes nothing, because there is nothing to walk. Asking the
    /// root for one peer instead would answer null for a plain panel: only element types that
    /// override the peer factory raise one, which is why every id here sits on an Exposed container
    /// or a control. A visual child that is not a UIElement at all raises no peer either and must
    /// not be handed to CreatePeerForElement, which throws on null: the walk meets one of these
    /// once the histogram readout's rows are realized (a Viewbox hosts an internal ContainerVisual
    /// under itself), measured in U7.
    /// </summary>
    internal static HashSet<string> PeerIds(UIElement root)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Walk(DependencyObject current)
        {
            if (current is UIElement element
                && UIElementAutomationPeer.CreatePeerForElement(element) is { } peer)
            {
                var id = peer.GetAutomationId();
                if (!string.IsNullOrEmpty(id))
                {
                    seen.Add(id);
                }
            }
            var children = VisualTreeHelper.GetChildrenCount(current);
            for (var i = 0; i < children; i++)
            {
                Walk(VisualTreeHelper.GetChild(current, i));
            }
        }
        Walk(root);
        return seen;
    }

    /// <summary>
    /// The slider the tree carries under an automation id - the way a UIA driver finds one.
    /// </summary>
    private static Slider? SliderById(FrameworkElement content, string automationId) =>
        Descendants(content).OfType<Slider>().FirstOrDefault(slider =>
            AutomationProperties.GetAutomationId(slider) == automationId);

    /// <summary>
    /// The range-value provider the platform builds for the slider: the pattern window #8's driver
    /// reached for. WPF's RangeBaseAutomationPeer answers IsReadOnly with !IsEnabled() and throws
    /// ElementNotEnabledException out of SetValue while the element is off, so the provider's shape
    /// here is the shape the live window measured - not a missing pattern and not a custom control.
    /// </summary>
    private static IRangeValueProvider? RangeProvider(Slider slider) =>
        UIElementAutomationPeer.CreatePeerForElement(slider) as IRangeValueProvider;

    /// <summary>
    /// What a UIA write to the slider meets: "accepted" when the value goes through, otherwise the
    /// exception's type name. "ElementNotEnabledException" is the refusal a photo-less or unwired
    /// row gives; recording the name keeps any other failure loud instead of letting it pass as
    /// the expected one.
    /// </summary>
    private static string RefuseWrite(Slider slider, double value)
    {
        var provider = RangeProvider(slider);
        if (provider is null)
        {
            return "no-provider";
        }
        try
        {
            provider.SetValue(value);
            return "accepted";
        }
        catch (Exception exception)
        {
            return exception.GetType().Name;
        }
    }

    /// <summary>
    /// P2: the status card's action row, measured in the left column's viewport at the size named.
    /// At the reference's content size the column holds all three cards, so the row's rect lies
    /// inside the viewport with no scroll - window #7 measured it cut mid-height at 1320x860 (C01
    /// and C06). At the client floor the column cannot hold all three cards, exactly as the
    /// reference's own column cannot at its minimum (ToolPanel.swift:11-27 scrolls the same three
    /// cards), so the row must still lie whole inside its card and the column's scroll must bring
    /// it wholly into the viewport.
    /// </summary>
    private static void CheckLeftRowFits(Window window, FrameworkElement content,
        double width, double height, bool scroll)
    {
        Layout(content, width, height);
        var open = Descendants(content).OfType<FrameworkElement>().FirstOrDefault(element =>
            AutomationProperties.GetAutomationId(element) == "card.status.open");
        var card = Descendants(content).OfType<FrameworkElement>().FirstOrDefault(element =>
            AutomationProperties.GetAutomationId(element) == "card.status");
        var viewer = card is null ? null : ScrollParent(card);
        if (open is null || card is null || viewer is null)
        {
            Check($"the left action row is measured at {width:0}x{height:0} (P2)", false,
                  $"open={open?.GetType().Name}, card={card?.GetType().Name}, "
                  + $"viewer={viewer?.GetType().Name}");
            return;
        }
        var viewport = new Rect(0, 0, viewer.ActualWidth, viewer.ActualHeight);
        Rect Row()
        {
            var origin = open.TransformToVisual(viewer).Transform(new Point(0, 0));
            return new Rect(origin, new Size(open.ActualWidth, open.ActualHeight));
        }
        var cardOrigin = card.TransformToVisual(viewer).Transform(new Point(0, 0));
        var cardRect = new Rect(cardOrigin, new Size(card.ActualWidth, card.ActualHeight));
        var insideCard = cardRect.Contains(Row());
        if (scroll)
        {
            viewer.ScrollToEnd();
            viewer.UpdateLayout();
            var scrolled = Row();
            Check($"at the client floor the action row stays whole inside its card and the column's "
                  + $"scroll brings it into the viewport at {width:0}x{height:0} (P2)",
                  insideCard && viewport.Contains(scrolled),
                  $"row={scrolled}, viewport={viewport}, card={cardRect}");
        }
        else
        {
            var row = Row();
            Check($"the left column's action row sits whole inside the viewport at "
                  + $"{width:0}x{height:0} (P2)",
                  insideCard && viewport.Contains(row),
                  $"row={row}, viewport={viewport}, card={cardRect}");
        }
    }

    /// <summary>The scroll viewer whose viewport a card lives in, walking up the visual tree.</summary>
    private static ScrollViewer? ScrollParent(FrameworkElement element)
    {
        DependencyObject? current = element;
        for (var hops = 0; current is not null && hops < 200; hops++)
        {
            if (current is ScrollViewer viewer)
            {
                return viewer;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    /// <summary>The nearest visual ancestor of a given type, walking up the tree.</summary>
    private static T? Ancestor<T>(DependencyObject element) where T : DependencyObject
    {
        DependencyObject? current = VisualTreeHelper.GetParent(element);
        for (var hops = 0; current is not null && hops < 200; hops++)
        {
            if (current is T match)
            {
                return match;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    /// <summary>
    /// A grid's realized children grouped into rows by their vertical position: the way the
    /// reference's HStack rows are read off a capture, and the way the chip layout is checked -
    /// one row per line, three cells per row, cells of equal width.
    /// </summary>
    private static List<List<FrameworkElement>> RowsOf(UniformGrid grid)
    {
        var rows = new List<List<FrameworkElement>>();
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(grid); i++)
        {
            if (VisualTreeHelper.GetChild(grid, i) is not FrameworkElement child)
            {
                continue;
            }
            var origin = child.TransformToVisual(grid).Transform(new Point(0, 0));
            var row = rows.FirstOrDefault(existing =>
                Math.Abs(existing[0].TransformToVisual(grid).Transform(new Point(0, 0)).Y
                         - origin.Y) < 0.5);
            if (row is null)
            {
                row = new List<FrameworkElement>();
                rows.Add(row);
            }
            row.Add(child);
        }
        return rows;
    }

    /// <summary>Whether every cell in a row has the same width, within half a pixel.</summary>
    private static bool WidthsEqual(List<FrameworkElement> row)
    {
        if (row.Count < 2)
        {
            return true;
        }
        var widths = row.Select(cell => cell.ActualWidth).ToArray();
        return widths.Max() - widths.Min() < 0.5;
    }

    /// <summary>
    /// Whether a plain button's template chrome is transparent: the RsPlain template paints a
    /// Border named Chrome with a transparent fill, so a button that shows no chrome at all is
    /// one whose only border carries the transparent brush.
    /// </summary>
    private static bool TransparentChrome(Button? button) =>
        button is not null
        && Descendants(button).OfType<Border>()
            .Any(border => border.Background is SolidColorBrush fill
                           && fill.Color == Colors.Transparent);

    /// <summary>
    /// Whether a button paints the accent in its visible chrome. The probe reads the borders the
    /// button's own template actually paints, not Button.Background: the RsFilled template leaves
    /// the button background alone and paints the accent through the Chrome Border's
    /// {TemplateBinding Tag} (Tag carries {DynamicResource RsAccent}), so a reverted RsFilled Open
    /// would be invisible to a Button.Background compare (CR F2). A disabled RsFilled repaints the
    /// chrome to RsInset, which correctly does not count as accent-painted.
    /// </summary>
    private static bool AccentPainted(Button? button)
    {
        if (button is null || Table["RsAccent"] is not SolidColorBrush accent)
        {
            return false;
        }
        return Descendants(button).OfType<Border>()
            .Any(border => border.Background is SolidColorBrush fill
                           && fill.Color == accent.Color);
    }

    /// <summary>
    /// Whether a built template root put anything on screen: children for a panel, evaluated text
    /// for a single text element. A TextBlock has no visual children of its own, so it is judged
    /// by the string its binding produced.
    /// </summary>
    private static bool HasContent(FrameworkElement element) =>
        Descendants(element).Any()
        || element is TextBlock { Text.Length: > 0 }
        || element is Border { Child: not null } or Border { Background: not null };

    private static void Guard(string name, Action body)
    {
        try
        {
            body();
        }
        catch (Exception error)
        {
            Check($"the {name} checks ran without an exception — {error.GetType().Name}"
                  + $": {error.Message}", false);
        }
    }

    private static async Task GuardedAsync(Func<Task> body)
    {
        try
        {
            await body();
        }
        catch (Exception error)
        {
            var where = string.Join(" <- ", (error.StackTrace ?? string.Empty)
                .Split('\n').Take(3).Select(line => line.Trim()));
            Check($"the live document checks ran without an exception — {error.GetType().Name}"
                  + $": {error.Message} @ {where}", false);
        }
    }

    private static void Check(string name, bool condition, string? detail = null)
    {
        if (condition)
        {
            Program.Check(name, true);
            return;
        }
        Program.Check(detail is { Length: > 0 } ? $"{name} — last value: {detail}" : name, false);
    }

    /// <summary>
    /// The realized element together with everything under it. Several row templates are a single
    /// element rather than a panel, so a check that walked only the children would miss the very
    /// node the markup put there.
    /// </summary>
    private static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        foreach (var inner in Descendants(root))
        {
            yield return inner;
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var inner in Descendants(child))
            {
                yield return inner;
            }
        }
    }

    private static IEnumerable<SolidColorBrush> Brushes(ResourceDictionary dictionary)
    {
        foreach (var key in dictionary.Keys)
        {
            if (dictionary[key] is SolidColorBrush brush)
            {
                yield return brush;
            }
        }
        foreach (var merged in dictionary.MergedDictionaries)
        {
            foreach (var brush in Brushes(merged))
            {
                yield return brush;
            }
        }
    }

    private static string Argb(Color color) =>
        $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
}
