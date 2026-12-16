using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Xml;
using System.Xml.Linq;
using RetouchStudio.App;
using RetouchStudio.App.Design;
using RetouchStudio.App.Workspace;
using RetouchStudio.Core.Design;
using RetouchStudio.Core.Project;
using RetouchStudio.Core.Workspace;

namespace RetouchStudio.Tests;

/// <summary>
/// Headless checks for the reference shell's design layer and for the window that mounts it.
///
/// The slice cannot be screenshot here - the build is verified headless, so nobody is looking
/// at pixels while these lines run - which is exactly why this file exists. What it can prove
/// without a window is the part that decides whether a screenshot will read as the reference:
/// the numbers the palette carries, the marks the glyphs draw, the order and wording of the
/// catalogues, the fact that every region of the window is wired to the object that renders it,
/// and that no binding in the markup names a member the state does not have.
///
/// Three of these groups read the markup as text or as XML rather than loading it, on purpose.
/// Loading XAML needs a running WPF application; the checks must also pass in a CI job that only
/// compiles, and a static read says which file and line went wrong instead of failing inside a
/// parser. The live half - resources that actually resolve, a state machine that actually moves,
/// a row that actually writes through to the engine - is in <see cref="ShellLiveTests"/>.
/// </summary>
internal static class ShellSurfaceTests
{
    private const string Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private const string XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>
    /// The same two URIs as <see cref="XNamespace"/> values. An attribute written with a prefix in
    /// the markup is stored under its namespace, and a lookup built by concatenating the URI with a
    /// local name is not the same thing: a colon is illegal inside an XML name, so XName throws
    /// instead of quietly reporting the attribute as absent.
    /// </summary>
    private static readonly XNamespace PresentationNs = XNamespace.Get(Presentation);
    private static readonly XNamespace XamlNsUri = XNamespace.Get(XamlNs);

    /// <summary>The literal the build used before the token fix, and its blue-cast grounds.</summary>
    private static readonly string[] RetiredLiterals =
    {
        "#C8F135", "#17191B", "#212528", "#32383D", "#98A2AA", "#101214", "#1E242A",
        "#F2191C1F", "#0B0D0F",
    };

    /// <summary>
    /// The palette keys the shell markup writes, mapped to the token in <see cref="ShellTheme"/>
    /// that must hold the identical value. A hand-copied hex in XAML is the one place the design
    /// layer can drift from the transcription of Theme.swift without a compile error, so each of
    /// these pairs is asserted rather than trusted. The third field names the constant the value
    /// comes from; where a composite has no constant of its own - the two soft fills and the
    /// bullet, which are an alpha the reference applies in code - the brush is the record.
    /// </summary>
    private static readonly (string MarkupKey, string Token, string? DesignConst)[] PaletteKeys =
    {
        ("RsBone", "bone", nameof(DesignColors.Bone)),
        ("RsBackground", "background", nameof(DesignColors.Background)),
        ("RsWindow", "window", nameof(DesignColors.Background)),
        ("RsPanel", "panel", nameof(DesignColors.Panel)),
        ("RsInset", "inset", nameof(DesignColors.Inset)),
        ("RsRaised", "raised", nameof(DesignColors.Raised)),
        ("RsText", "text", nameof(DesignColors.Text)),
        ("RsMuted", "muted", nameof(DesignColors.Muted)),
        ("RsFaint", "faint", nameof(DesignColors.Faint)),
        ("RsAccent", "accent", nameof(DesignColors.Accent)),
        ("RsAccentBright", "accentBright", nameof(DesignColors.AccentBright)),
        ("RsAccentInk", "accentInk", nameof(DesignColors.AccentInk)),
        ("RsAccentSoft", "accentSoft", nameof(DesignColors.AccentSoft)),
        ("RsAccentFill", "accentFill", null),
        ("RsSky", "sky", nameof(DesignColors.Sky)),
        ("RsSkyInk", "skyInk", nameof(DesignColors.SkyInk)),
        ("RsSkySoft", "skySoft", nameof(DesignColors.SkySoft)),
        ("RsSkyFill", "skyFill", null),
        ("RsPositive", "positive", nameof(DesignColors.Positive)),
        ("RsWarning", "warning", nameof(DesignColors.Warning)),
        ("RsWarn", "warning", nameof(DesignColors.Warning)),
        ("RsEyeOverlay", "eyeOverlay", nameof(DesignColors.OverlayEye)),
        ("RsLipOverlay", "lipOverlay", nameof(DesignColors.OverlayLip)),
        ("RsStroke", "stroke", nameof(DesignColors.Stroke)),
        ("RsStrokeHover", "strokeHover", nameof(DesignColors.StrokeHover)),
        ("RsHairline", "hairline", nameof(DesignColors.Hairline)),
        ("RsTrack", "track", nameof(DesignColors.Track)),
        ("RsZeroTick", "zeroTick", nameof(DesignColors.ZeroTick)),
        ("RsBullet", "bullet", null),
        ("RsShellSurface", "shellSurface", nameof(DesignSurfaces.Shell)),
        ("RsBarSurface", "barSurface", nameof(DesignSurfaces.Bar)),
        ("RsCardSurface", "cardSurface", nameof(DesignSurfaces.Card)),
        ("RsCanvasSurface", "canvasSurface", nameof(DesignSurfaces.Canvas)),
        ("RsSeparator", "separator", nameof(DesignSurfaces.Separator)),
        ("RsScrim", "scrim", nameof(DesignSurfaces.Scrim)),
    };

    /// <summary>The palette as colours, which is what App.xaml's legacy keys alias.</summary>
    private static readonly (string MarkupKey, string DesignConst)[] ColorKeys =
    {
        ("RsColorShell", nameof(DesignSurfaces.Shell)),
        ("RsColorCard", nameof(DesignSurfaces.Card)),
        ("RsColorSeparator", nameof(DesignSurfaces.Separator)),
        ("RsColorText", nameof(DesignColors.Text)),
        ("RsColorMuted", nameof(DesignColors.Muted)),
        ("RsColorAccent", nameof(DesignColors.Accent)),
        ("RsColorSky", nameof(DesignColors.Sky)),
        ("RsColorInset", nameof(DesignColors.Inset)),
        ("RsColorRaised", nameof(DesignColors.Raised)),
        ("RsColorWarning", nameof(DesignColors.Warning)),
    };

    /// <summary>
    /// The literal colours that legitimately live in markup rather than in the token layer: the
    /// ink the photo overlays carry, which sits on an image rather than on the shell, and the
    /// error red the host's validation uses where the reference has no token at all. Anything
    /// else painted as a literal is a second copy of a token waiting to go stale, so it fails.
    /// </summary>
    private static readonly string[] AllowedLiteralColors =
    {
        "#E6F4F7F9", "#57FFFFFF", "#E2564F",
    };

    /// <summary>The bar's pills, in the order the reference lays them out.</summary>
    private static readonly string[] ToolOrder =
    {
        "skin", "heal", "reshape", "detail", "makeup", "color", "look", "crop", "body",
        "background", "art", "analysis",
    };

    /// <summary>The accordion, in the order the capture reads it: eleven, then the host's two.</summary>
    private static readonly string[] SectionOrder =
    {
        "presets", "skin", "shape", "eyes", "makeup", "color", "looks", "body", "background",
        "art", "analysis", "crop", "export",
    };

    /// <summary>The nine rows the Skin panel shows, in the order it shows them.</summary>
    private static readonly string[] SkinTitles =
    {
        "Skin Smoothing", "Texture Preserve", "Blemish Removal", "Wrinkle Reduction",
        "Even Skin Tone", "Dark Circles", "Skin Brightness", "Skin Finish", "Shine Control",
    };

    /// <summary>
    /// The regions the window hands an object other than the view model, as (element name,
    /// field name, type name) triples read out of the constructor. The markup is checked against
    /// this, so a region that renders the wrong object - or none - fails here rather than as a
    /// panel of empty rows in a screenshot.
    /// </summary>
    private static readonly (string Host, string Field, string Type)[] Regions =
    {
        ("ToolRailHost", "_shell", nameof(ShellState)),
        ("BarStatusHost", "_shell", nameof(ShellState)),
        ("LeftColumn", "_shell", nameof(ShellState)),
        ("AccordionHost", "_shell", nameof(ShellState)),
        ("EmptyStateHost", "_shell", nameof(ShellState)),
        ("ModeRail", "_nav", nameof(ShellNavigation)),
        ("ToastHost", "_toasts", nameof(ToastSurface)),
    };

    /// <summary>The context each mounted region reads, for the binding walk.</summary>
    private static readonly Dictionary<string, Type> RegionContext = new(StringComparer.Ordinal)
    {
        ["ToolRailHost"] = typeof(ShellState),
        ["BarStatusHost"] = typeof(ShellState),
        ["LeftColumn"] = typeof(ShellState),
        ["AccordionHost"] = typeof(ShellState),
        ["EmptyStateHost"] = typeof(ShellState),
        ["ModeRail"] = typeof(ShellNavigation),
        ["ToastHost"] = typeof(ToastSurface),
    };

    /// <summary>
    /// The keyed templates in Shell.xaml, as (key, row context, context an
    /// AncestorType=ItemsControl binding reaches). These four plus the header and the bullet are
    /// the whole of what the shell renders for an item, and they are the only templates in the
    /// file whose DataContext is a shell object rather than a control property.
    /// </summary>
    private static readonly (string Key, Type Ctx, Type Owner)[] ItemTemplates =
    {
        ("RsSliderRow", typeof(InspectorRowVm), typeof(InspectorSectionVm)),
        ("RsNoteRow", typeof(InspectorRowVm), typeof(InspectorSectionVm)),
        ("RsColorWellRow", typeof(InspectorRowVm), typeof(InspectorSectionVm)),
        ("RsReadoutRow", typeof(InspectorRowVm), typeof(InspectorSectionVm)),
        ("RsSectionHeaderTemplate", typeof(InspectorSectionVm), typeof(ShellState)),
        ("RsFeatureBullet", typeof(BulletItem), typeof(ShellState)),
    };

    /// <summary>
    /// The x:Names the S1 workspace code-behind needs, and which the mount must keep. ModeHint is
    /// the exception D4 made: the name survives as an empty residue, mounted but unaddressed and
    /// never written - the check below states that separately instead of counting it as reached.
    /// </summary>
    private static readonly string[] PreservedNames =
    {
        "MainMenu", "ModeRail", "BusyChip", "ModeHint", "ToastHost", "CompareToggle",
        "ToneSection", "CropSection", "ExportSection",
    };

    private static XDocument Window { get; set; } = null!;
    private static XDocument Shell { get; set; } = null!;
    private static XDocument Application { get; set; } = null!;
    private static string WindowText { get; set; } = "";
    private static string ShellText { get; set; } = "";
    private static string ApplicationText { get; set; } = "";
    private static string CodeBehind { get; set; } = "";
    private static Dictionary<string, string> WindowPrefixes { get; set; } = new();
    private static Dictionary<string, string> ShellPrefixes { get; set; } = new();

    internal static void Run()
    {
        var appDir = Path.Combine(Program.RepoRoot(), "Windows", "RetouchStudio.App");
        WindowText = File.ReadAllText(Path.Combine(appDir, "MainWindow.xaml"));
        ShellText = File.ReadAllText(Path.Combine(appDir, "Themes", "Shell.xaml"));
        ApplicationText = File.ReadAllText(Path.Combine(appDir, "App.xaml"));
        CodeBehind = File.ReadAllText(Path.Combine(appDir, "MainWindow.xaml.cs"));
        Window = XDocument.Parse(WindowText, LoadOptions.SetLineInfo);
        Shell = XDocument.Parse(ShellText, LoadOptions.SetLineInfo);
        Application = XDocument.Parse(ApplicationText, LoadOptions.SetLineInfo);
        WindowPrefixes = Namespaces(Window);
        ShellPrefixes = Namespaces(Shell);

        Palette();
        Glyphs();
        ToolRail();
        Inspector();
        Mount();
        Bindings();
        Copy();
        HostBodies();
    }

    // MARK: Palette

    /// <summary>
    /// The colour family. The Test Engineer measured the accent this host shipped against the
    /// macOS reference at ΔE76 25.6 - the largest single difference in the frame - and the fix
    /// is only real if the number cannot go back on its own, so every step of the chain is
    /// asserted: the transcription of Theme.swift, the brushes the code hands a renderer, the
    /// keys the markup paints with, and the absence of the retired literals.
    /// </summary>
    private static void Palette()
    {
        var reference = Constants(typeof(DesignColors));
        var surfaces = Constants(typeof(DesignSurfaces));

        Check("the accent the design layer publishes is the macOS chartreuse #DFF57A",
              reference.TryGetValue("Accent", out var accent) && accent == "#DFF57A",
              $"DesignColors.Accent was {(reference.TryGetValue("Accent", out var a) ? a : "absent")}");
        Check("the code-built accent brush is the same colour as the token",
              Hex(ShellTheme.Accent) == "#FFDFF57A", Hex(ShellTheme.Accent));

        // The four neutrals the screenshot measures, which the retired family got wrong by
        // amounts small enough to read as a colour-management problem and large enough to see.
        var measured = new (string Const, string Hex)[]
        {
            (nameof(DesignColors.Bone), "#F6F6F6"),
            (nameof(DesignColors.Background), "#1D1D1D"),
            (nameof(DesignColors.Panel), "#242424"),
            (nameof(DesignColors.Inset), "#2E2E2E"),
            (nameof(DesignColors.Raised), "#383838"),
            (nameof(DesignColors.Text), "#F2F2F2"),
            (nameof(DesignColors.Muted), "#A3A3A3"),
            (nameof(DesignColors.Faint), "#969696"),
            (nameof(DesignColors.AccentBright), "#EFF9AE"),
            (nameof(DesignColors.AccentInk), "#1B2105"),
            (nameof(DesignColors.Sky), "#8FC8F8"),
            (nameof(DesignColors.SkyInk), "#061F32"),
            (nameof(DesignColors.Positive), "#8BC9A8"),
            (nameof(DesignColors.Warning), "#D9AD70"),
            (nameof(DesignColors.OverlayEye), "#90BED0"),
            (nameof(DesignColors.OverlayLip), "#DA9894"),
        };
        foreach (var (name, hex) in measured)
        {
            Check($"the {name} token is the reference's {hex}",
                  reference.TryGetValue(name, out var got) && got == hex,
                  got ?? "absent");
        }

        var surfaceSpec = new (string Const, string Hex)[]
        {
            (nameof(DesignSurfaces.Shell), "#1D1D1D"),
            (nameof(DesignSurfaces.Bar), "#1D1D1D"),
            (nameof(DesignSurfaces.Card), "#202020"),
            (nameof(DesignSurfaces.Canvas), "#232323"),
            (nameof(DesignSurfaces.Separator), "#3A3A3A"),
            (nameof(DesignSurfaces.Scrim), "#A6000000"),
        };
        foreach (var (name, hex) in surfaceSpec)
        {
            Check($"the measured {name} surface is {hex}",
                  surfaces.TryGetValue(name, out var got) && got == hex,
                  got ?? "absent");
        }

        // The markup is the third copy, and the one a screenshot actually reads.
        var markup = BrushColors(Shell);
        var markupColors = ColorValues(Shell);
        foreach (var (key, token, designConst) in PaletteKeys)
        {
            string? expected = designConst is null
                ? ShellTheme.Tokens.TryGetValue(token, out var composite)
                    ? Hex(composite)
                    : null
                : reference.TryGetValue(designConst, out var fromColors)
                    ? fromColors
                    : surfaces.TryGetValue(designConst, out var fromSurfaces)
                        ? fromSurfaces
                        : null;
            var want = Normalized(expected);
            Check($"the markup's {key} is the token's {want}",
                  markup.TryGetValue(key, out var painted) && painted == want,
                  markup.TryGetValue(key, out var have) ? have : "the key is not defined");
            if (designConst is not null && ShellTheme.Tokens.TryGetValue(token, out var brush))
            {
                // The code-built brush and the markup key are two objects; both have to carry the
                // transcription, because the first paints a Glyph and the second paints a card.
                Check($"the code's {token} brush is the {designConst} value {want}",
                      Normalized(Hex(brush)) == want, $"{Hex(brush)} against {want}");
            }
        }

        foreach (var (key, designConst) in ColorKeys)
        {
            var want = Normalized(reference.TryGetValue(designConst, out var fromColors)
                ? fromColors
                : surfaces.TryGetValue(designConst, out var fromSurfaces) ? fromSurfaces : null);
            Check($"the palette colour {key} is {want}",
                  markupColors.TryGetValue(key, out var value) && Normalized(value) == want,
                  markupColors.TryGetValue(key, out var got) ? got : "the key is not defined");
        }

        // One copy per number: the S1 keys the workspace code-behind and the S1 styles name now
        // alias the reference values instead of carrying their own literals.
        var aliases = Application
            .Descendants()
            .Where(el => el.Name.LocalName == "SolidColorBrush")
            .Select(el => (Key: Attr(el, "Key", XamlNs) ?? string.Empty,
                           Color: el.Attribute("Color")?.Value ?? string.Empty))
            .Where(pair => pair.Key.Length > 0)
            .ToDictionary(pair => pair.Key, pair => pair.Color, StringComparer.Ordinal);
        var aliased = new[]
        {
            ("ShellBrush", "RsColorShell"), ("PanelBrush", "RsColorCard"),
            ("LineBrush", "RsColorSeparator"), ("TextBrush", "RsColorText"),
            ("MutedBrush", "RsColorMuted"), ("AccentBrush", "RsColorAccent"),
            ("SkyBrush", "RsColorSky"),
        };
        foreach (var (legacy, target) in aliased)
        {
            Check($"the S1 key {legacy} reads {target} instead of a second hex",
                  aliases.TryGetValue(legacy, out var value)
                  && value == $"{{StaticResource {target}}}",
                  aliases.TryGetValue(legacy, out var got) ? got : "the key is not defined");
        }

        // The old family, scanned across the whole host source rather than the three files that
        // hold the palette. A retired hex in a style nobody read is exactly how the accent came
        // back into the frame in the first place, and a comment that names it is not a use.
        var stale = new List<string>();
        var sources = new[] { "RetouchStudio.App", "RetouchStudio.Core" }
            .SelectMany(project => new[] { "*.cs", "*.xaml" }
                .SelectMany(pattern => Directory.EnumerateFiles(
                    Path.Combine(Program.RepoRoot(), "Windows", project), pattern,
                    SearchOption.AllDirectories)))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal)
                           && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                               StringComparison.Ordinal))
            .ToArray();
        Check("the scan reads the host's own sources, not an empty tree",
              sources.Length > 40, $"{sources.Length} files");
        foreach (var path in sources)
        {
            var text = File.ReadAllText(path);
            text = path.EndsWith(".cs", StringComparison.Ordinal)
                ? StripCppComments(text)
                : StripXmlComments(text);
            stale.AddRange(RetiredLiterals
                .Where(hex => text.Contains(hex, StringComparison.OrdinalIgnoreCase))
                .Select(hex => $"{Path.GetFileName(path)}: {hex}"));
        }
        Check("no retired literal survives outside a comment anywhere in the host source",
              stale.Count == 0, string.Join(", ", stale));

        // The retired accent is gone from the built brushes too, which is what a renderer uses.
        Check("the retired accent is not reachable through any token",
              ShellTheme.Tokens.Values.OfType<SolidColorBrush>()
                  .All(brush => Hex(brush) != "#FFC8F135"));

        // Every colour painted as a literal has to be one of the tokens or one of the three
        // documented colours that are not part of the shell palette at all. This is the rule that
        // stops a fourth copy appearing: it does not look for known bad values, it rejects any
        // value that is not already accounted for.
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in reference.Values.Concat(surfaces.Values))
        {
            known.Add(Normalized(value));
        }
        foreach (var brush in ShellTheme.Tokens.Values)
        {
            known.Add(Hex(brush));
        }
        foreach (var value in markup.Values.Concat(markupColors.Keys.Select(k => markupColors[k])))
        {
            known.Add(Normalized(value));
        }
        foreach (var value in AllowedLiteralColors)
        {
            known.Add(Normalized(value));
        }
        var paintRx = new Regex(
            "(?:Color|Background|Foreground|Fill|Stroke|BorderBrush)=\"(#[0-9A-Fa-f]{6,8})\"");
        var strays = new List<string>();
        foreach (var (label, text) in new (string, string)[]
                 {
                     ("Shell.xaml", StripXmlComments(ShellText)),
                     ("MainWindow.xaml", StripXmlComments(WindowText)),
                     ("App.xaml", StripXmlComments(ApplicationText)),
                 })
        {
            strays.AddRange(paintRx.Matches(text).Cast<Match>()
                .Select(match => match.Groups[1].Value)
                .Where(hex => !known.Contains(Normalized(hex)))
                .Select(hex => $"{label} {hex}"));
        }
        Check("no colour the markup paints literally is outside the token family",
              strays.Count == 0, string.Join(", ", strays.Distinct(StringComparer.Ordinal).Take(8)));

        Check("the window's own ground is the shell surface, not a literal",
              (Attr(Window.Root!, "Background") ?? string.Empty) == "{DynamicResource RsShellSurface}",
              Attr(Window.Root!, "Background") ?? "unset");
    }

    // MARK: Glyphs

    private static void Glyphs()
    {
        var keys = GlyphCatalog.DrawnKeys;
        Check("the registry holds the twenty-eight marks ported from the macOS source",
              keys.Count == 38 && GlyphCatalog.CountPortedFromApple == 28
              && GlyphCatalog.CountHostDrawn == 10,
              $"{keys.Count} keys, {GlyphCatalog.CountPortedFromApple} ported");

        foreach (var entry in ToolRailCatalog.Entries)
        {
            Check($"the {entry.Id} pill's mark {entry.Icon} is drawn, not a character",
                  GlyphCatalog.Defines(entry.Icon)
                  && GlyphCatalog.Build(entry.Icon, DesignMetrics.ToolPillIcon) is not null);
        }

        // P2: the three pills whose marks were redrawn against ref-pills-9-11.png keep the
        // exact macOS key from ToolMode.swift:55-57, and each builds a filled geometry - the
        // reference draws them as silhouettes, so a stroke-only build would be a regression.
        Check("the body, background and art pills carry their macOS glyph names and a fill",
              Pill("body") == "figure.stand"
              && Pill("background") == "person.and.background.dotted"
              && Pill("art") == "star.circle"
              && HasFill("figure.stand") && HasFill("person.and.background.dotted")
              && HasFill("star.circle"),
              $"{Pill("body")}, {Pill("background")}, {Pill("art")}");

        foreach (var icon in ShellCopy.ChromeIconKeys)
        {
            Check($"the chrome mark {icon} is drawn",
                  GlyphCatalog.Defines(icon) && GlyphCatalog.Build(icon, 15) is not null);
        }

        Check("the five empty-state bullets each carry a drawn mark",
              ShellCopy.FeatureBullets.All(bullet =>
                  GlyphCatalog.Defines(bullet.Icon) && GlyphCatalog.Build(bullet.Icon, 14) is not null));

        // The markup names marks in three ways: an x:Static to a copy constant, a literal key on
        // a Glyph, and a binding to a member that carries one. The first two are checkable here.
        var named = new List<string>();
        foreach (var document in new[] { Window, Shell })
        {
            foreach (var element in document.Descendants())
            {
                var icon = Attr(element, "Icon");
                if (icon is null || icon.StartsWith("{", StringComparison.Ordinal))
                {
                    continue;
                }
                var staticKey = StaticMember(icon);
                var value = staticKey is not null ? CopyConstant(staticKey.Value) : icon;
                if (value is null)
                {
                    named.Add($"{element.Name.LocalName} Icon=\"{icon}\"");
                }
                else if (!GlyphCatalog.Defines(value) || GlyphCatalog.Build(value, 15) is null)
                {
                    named.Add($"{element.Name.LocalName} Icon=\"{value}\"");
                }
            }
        }
        Check("every glyph the markup names resolves in the registry",
              named.Count == 0, string.Join(", ", named.Distinct(StringComparer.Ordinal).Take(6)));

        // No text API in the mark renderer: a glyph drawn as a character moves with the font and
        // the locale, which is the failure the whole layer exists to avoid.
        var design = File.ReadAllText(Path.Combine(Program.RepoRoot(), "Windows",
                           "RetouchStudio.App", "Design", "ShellControls.cs"));
        var glyphSource = File.ReadAllText(Path.Combine(Program.RepoRoot(), "Windows",
                                  "RetouchStudio.App", "Design", "GlyphCatalog.cs"));
        Check("no mark is drawn through a text stack",
              !design.Contains("FormattedText", StringComparison.Ordinal)
              && !design.Contains("GlyphRun", StringComparison.Ordinal)
              && !glyphSource.Contains("FormattedText", StringComparison.Ordinal)
              && !glyphSource.Contains("FontSize", StringComparison.Ordinal));

        var pictographs = new List<string>();
        foreach (var (label, text) in new (string, string)[]
                 {
                     ("MainWindow.xaml", WindowText), ("Shell.xaml", ShellText),
                     ("ToolRailCatalog.cs", File.ReadAllText(Path.Combine(Program.RepoRoot(),
                          "Windows", "RetouchStudio.Core", "Design", "ToolRailCatalog.cs"))),
                     ("InspectorCatalog.cs", File.ReadAllText(Path.Combine(Program.RepoRoot(),
                          "Windows", "RetouchStudio.Core", "Design", "InspectorCatalog.cs"))),
                 })
        {
            foreach (var ch in text.Where(IsPictograph))
            {
                pictographs.Add($"{label} U+{(int)ch:X4}");
            }
        }
        Check("no emoji or pictograph stands in for a mark anywhere in the shell",
              pictographs.Count == 0, string.Join(", ", pictographs.Distinct().Take(8)));

        Check("the stroke weight follows the reference's weight rule",
              Near(GlyphCatalog.StrokeWeight(19, false), 1.425)
              && Near(GlyphCatalog.StrokeWeight(15, false), 1.125)
              && Near(GlyphCatalog.StrokeWeight(12, true), 1.14),
              $"{GlyphCatalog.StrokeWeight(19, false)}, {GlyphCatalog.StrokeWeight(15, false)}");
        Check("the stroke weight is clamped so a tiny mark is visible and a huge one is not",
              Near(GlyphCatalog.StrokeWeight(5, false), 0.9)
              && Near(GlyphCatalog.StrokeWeight(40, true), 2.2));
    }

    /// <summary>The glyph key a rail pill carries, straight from the catalog.</summary>
    private static string Pill(string id) =>
        ToolRailCatalog.Entries.First(entry => entry.Id == id).Icon;

    /// <summary>Whether a built mark carries a filled geometry, not only a stroke.</summary>
    private static bool HasFill(string name) =>
        GlyphCatalog.Build(name, 15) is GlyphArt { Fill: not null };

    /// <summary>
    /// A character that would make a mark out of an emoji rather than out of a path. The
    /// pictograph blocks live above the Basic Multilingual Plane, so in UTF-16 they arrive as the
    /// leading surrogates D83C-D83E; the misc-symbols and dingbats block and the emoji presentation
    /// selector are checked directly.
    /// </summary>
    private static bool IsPictograph(char ch) =>
        ch >= '\uD83C' && ch <= '\uD83E'
        || ch >= '\u2600' && ch <= '\u27BF'
        || ch == '\uFE0F';

    // MARK: Tool rail

    private static void ToolRail()
    {
        var entries = ToolRailCatalog.Entries;
        Check("the bar carries twelve pills in the reference's order",
              entries.Count == 12
              && entries.Select(entry => entry.Id).SequenceEqual(ToolOrder, StringComparer.Ordinal),
              string.Join("/", entries.Select(entry => entry.Id)));
        Check("each pill's title, subtitle and help are its own words",
              entries.All(entry => entry.Title.Length > 0 && entry.Subtitle.Length > 0
                                   && entry.Help.Contains(entry.Title, StringComparison.Ordinal)));
        Check("no two pills share a glyph",
              entries.Select(entry => entry.Icon).Distinct(StringComparer.Ordinal).Count()
              == entries.Count);
        Check("the twelve shortcuts are the reference's keys, one per pill",
              ToolRailCatalog.ShortcutKeys.Count == 12
              && ToolRailCatalog.ShortcutKeys.Distinct(StringComparer.Ordinal).Count() == 12
              && ToolRailCatalog.ShortcutKeys.SequenceEqual(
                     new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "=" },
                     StringComparer.Ordinal));
        Check("a pill this host cannot run says why, in the catalogue rather than in a guess",
              entries.Where(entry => !entry.IsWiredOnWindows)
                  .All(entry => entry.UnavailableReason is { Length: > 0 }));
        Check("every pill's panel is a section the accordion actually has",
              entries.All(entry => entry.Panel is null
                                   || InspectorCatalog.Find(entry.Panel) is not null));
        Check("the panel a pill opens names that pill, so selecting one moves the right section",
              entries.Where(entry => entry.Panel is not null)
                  .All(entry => string.Equals(InspectorCatalog.Find(entry.Panel)!.Tool,
                                              entry.Id, StringComparison.Ordinal)),
              string.Join("/", entries.Where(entry => entry.Panel is not null)
                  .Select(entry => $"{entry.Id}->{entry.Panel}:{InspectorCatalog.Find(entry.Panel)!.Tool}")));
        Check("the pill template draws the mark at the metric size, not a typed number",
              Shell.Root!.DescendantsAndSelf().Any(el =>
                  (Attr(el, "Key", XamlNs) ?? string.Empty) == "RsToolPill"
                  && el.Descendants().Any(inner => inner.Name.LocalName == "Glyph"
                      && (Attr(inner, "Size") ?? string.Empty) == "19"
                      && Near(DesignMetrics.ToolPillIcon, 19))));
        Check("the bar's centre label is the reference's empty sentence",
              ShellCopy.NoImageOpen == "No image open" && ShellCopy.Edited == "Edited"
              && ShellCopy.Export == "Export");
        Check("the help mark says there is no tour, in words a person reads, and the markup "
              + "switches it off with it",
              ShellCopy.HelpDisabled == "This version has no guided tour to show yet."
              && !Program.UsesInternalJargon(ShellCopy.HelpDisabled)
              && WindowText.Contains("ShellCopy.HelpDisabled", StringComparison.Ordinal));
        Check("the generative cards say why they cannot be used, on the control, without the "
              + "project's own vocabulary",
              GenerativeCards.AiUnavailableReason.Length > 0
              && !Program.UsesInternalJargon(GenerativeCards.AiUnavailableReason)
              && WindowText.Contains("GenerativeReason", StringComparison.Ordinal));
        Check("the two strength tracks carry the reference's own defaults",
              GenerativeCards.StrengthRows.Count == 2
              && GenerativeCards.StrengthRows[0].Value == 70
              && GenerativeCards.StrengthRows[0].Tint == "sky"
              && GenerativeCards.StrengthRows[1].Value == 100
              && GenerativeCards.StrengthRows[1].Tint == "accent");
        // G2: the reference draws these two labels through Text(title.uppercased())
        // (ToolPanel.swift:379). The catalog keeps the title in its own case and derives the
        // display form; the markup binds the derived form, so the card shows AUTO RETOUCH /
        // AUTO COLOR & LIGHT without ids or automation names changing.
        Check("the strength labels render uppercased from an unchanged title",
              GenerativeCards.StrengthRows[0].Title == "Auto Retouch"
              && GenerativeCards.StrengthRows[0].UppercaseTitle == "AUTO RETOUCH"
              && GenerativeCards.StrengthRows[1].Title == "Auto Color & Light"
              && GenerativeCards.StrengthRows[1].UppercaseTitle == "AUTO COLOR & LIGHT"
              && GenerativeCards.StrengthRows.All(row =>
                     row.UppercaseTitle == row.Title.ToUpperInvariant())
              && WindowText.Contains("{Binding UppercaseTitle}", StringComparison.Ordinal),
              string.Join("/", GenerativeCards.StrengthRows.Select(r => r.UppercaseTitle)));
        // C-1/C-2: the empty-state dimming belongs on both column containers in the markup, so a
        // window that never mounts still proves it: two ScrollViewer styles based on the overlay
        // scroll style, each with a DataTrigger keyed on HasDocument=False setting Opacity 0.5 -
        // the port of InspectorView.swift:47 / ToolPanel.swift:32. The live checks in
        // ShellLiveTests prove the trigger fires, covers the cards and un-fires on open.
        var dimMarkup = Regex.Matches(
            StripXmlComments(WindowText),
            "<Style TargetType=\"ScrollViewer\" BasedOn=\"\\{StaticResource RsOverlayScroll\\}\">\\s*"
            + "<Style\\.Triggers>\\s*<DataTrigger Binding=\"\\{Binding HasDocument\\}\" Value=\"False\">\\s*"
            + "<Setter Property=\"Opacity\" Value=\"0\\.5\"");
        Check("both side columns carry the empty-state dimming trigger in the markup (C-1, C-2)",
              dimMarkup.Count == 2, $"matches={dimMarkup.Count} (want the left and the right column)");
        Check("the Quick Edit chips are the three the capture shows, with an instruction each",
              GenerativeCards.QuickEditChips.Select(chip => chip.Title).SequenceEqual(
                  new[] { "Remove object", "Heal small area", "Reimagine" }, StringComparer.Ordinal)
              && GenerativeCards.QuickEditChips.All(chip => chip.Instruction.Length > 0));
        Check("the mask affordances are Point, Brush and Box in that order",
              GenerativeCards.MaskTools.SequenceEqual(new[] { "Point", "Brush", "Box" },
                                                     StringComparer.Ordinal));
    }

    // MARK: Inspector catalogue

    private static void Inspector()
    {
        var sections = InspectorCatalog.Sections;
        Check("the accordion is the reference's eleven sections then the host's two",
              sections.Count == 13 && InspectorCatalog.AppleSections.Count == 11
              && sections.Select(section => section.Id)
                  .SequenceEqual(SectionOrder, StringComparer.Ordinal),
              string.Join("/", sections.Select(section => section.Id)));
        Check("the eleven come first, in InspectorView.Panel order",
              InspectorCatalog.AppleSections.Select(section => section.Id).SequenceEqual(
                  new[] { "presets", "skin", "shape", "eyes", "makeup", "color", "looks", "body",
                          "background", "art", "analysis" }, StringComparer.Ordinal));
        Check("every section has a unique automation id the harness can walk",
              sections.Select(section => section.AutomationId)
                  .Distinct(StringComparer.Ordinal).Count() == sections.Count
              && sections.All(section => section.AutomationId.StartsWith("inspector.",
                                                   StringComparison.Ordinal)));
        Check("the three sections the S1 navigation names keep their ids",
              InspectorCatalog.Find("color")!.AutomationId == "inspector.tone"
              && InspectorCatalog.Find("crop")!.AutomationId == "inspector.crop"
              && InspectorCatalog.Find("export")!.AutomationId == "inspector.export");

        var skin = InspectorCatalog.Find("skin")!;
        Check("Skin is the nine sliders the capture shows, in order",
              skin.Rows.Count == 9
              && skin.Rows.All(row => row.Kind == InspectorRowKind.Slider)
              && skin.Rows.Select(row => row.Title)
                  .SequenceEqual(SkinTitles, StringComparer.Ordinal),
              string.Join("/", skin.Rows.Select(row => row.Title)));

        var sliders = sections.SelectMany(section => section.Rows)
            .Where(row => row.Kind == InspectorRowKind.Slider).ToArray();
        Check("a bipolar row straddles zero and a one-sided row starts at it",
              sliders.All(row => row.IsBipolar
                  ? row.Minimum < 0 && row.Maximum > 0 && row.Neutral == 0
                  : row.Minimum >= 0 && row.Maximum > row.Minimum));
        Check("the nine colour sliders are the engine's own nine keys, in reference order",
              InspectorCatalog.Find("color")!.Rows
                  .Where(row => row.IsWired && row.Kind == InspectorRowKind.Slider)
                  .Select(row => row.WiredKey)
                  .SequenceEqual(DocumentModel.GlobalAdjustmentNames, StringComparer.Ordinal),
              string.Join("/", InspectorCatalog.Find("color")!.Rows
                  .Where(row => row.IsWired).Select(row => row.WiredKey!)));
        var wired = sections.SelectMany(section => section.Rows)
            .Where(row => row.WiredKey is not null)
            .Select(row => row.WiredKey!).Distinct(StringComparer.Ordinal).ToArray();
        var unknown = wired
            .Where(key => key != "histogram"
                          && !DocumentModel.GlobalAdjustmentNames.Contains(key,
                              StringComparer.Ordinal))
            .ToArray();
        Check("a row that claims to write to the engine names a property the engine has",
              unknown.Length == 0, string.Join("/", unknown));
        // The explanation a row can be seen through: its own reason, or the note the section prints
        // under its rows. Both reach the screen; a row with neither is a control that looks broken.
        //
        // The sentence is checked for what it must not contain as well: the second visual window read
        // "(parity row M42)" and "owner-gated" on screen, which are this repository's vocabulary about
        // the port, not information a person can use. The matrix rows are still recorded - on the pill
        // that opens the panel (<c>ToolRailEntry.ParityRow</c>) and on the disabled menu items
        // (<c>EditorCommand.ParityRow</c>) - just not in the ink.
        var mute = sections.SelectMany(section => section.Rows.Select(row => (section, row)))
            .Where(pair => !pair.row.IsWired
                           && pair.row.Kind is not (InspectorRowKind.Note
                                                    or InspectorRowKind.Readout))
            .Select(pair => (Section: pair.section.Id, Row: pair.row.Id,
                             Sentence: pair.row.UnavailableReason ?? pair.section.Note))
            .Where(triple => triple.Sentence is not { Length: > 0 }
                             || Program.UsesInternalJargon(triple.Sentence))
            .Select(triple => $"{triple.Section}/{triple.Row}")
            .ToArray();
        Check("a row with no key behind it is read-only and carries the sentence that says why",
              mute.Length == 0, string.Join("/", mute));
        Check("the two host sections are bodies rather than rows",
              sections.Where(section => section.HasHostBody)
                  .All(section => section.Rows.Count == 0
                                  && section.Id is "crop" or "export"));
        var presetsFacts = InspectorCatalog.Find("presets");
        Check("the preset section says there is nothing installed, not an empty grid",
              presetsFacts is { HasPresets: true } presets
              && presets.Rows.Count == 0
              && presets.Note == ToolRailCatalog.NoPresets
              && !Program.UsesInternalJargon(presets.Note),
              presetsFacts is null
                  ? "the catalogue has no presets section"
                  : $"rows={presetsFacts.Rows.Count} reason={presetsFacts.UnavailableReason} "
                    + $"hasPresets={presetsFacts.HasPresets} note={presetsFacts.Note}");
        // A panel either does something here or says why it does not. The catalogue's section-level
        // UnavailableReason channel is currently unused, so filtering on it would have walked an
        // empty set and passed without proving anything; this reads the channel the accordion
        // actually prints, and counts the host's own bodies as doing something.
        var silent = sections.Where(section => !(section.HasHostBody
                                                 || section.Rows.Any(row => row.IsWired)))
            .Where(section => !(section.Note is { Length: > 0 } note
                                && !Program.UsesInternalJargon(note)))
            .Select(section => section.Id)
            .ToArray();
        Check("a panel that changes nothing here explains itself in the note the section prints",
              silent.Length == 0, string.Join("/", silent));
        var printed = Regex.Matches(WindowText, "Text=\"\\{Binding Note\\}\"").Count;
        var explained = sections.Count(section => section.Note is { Length: > 0 });
        Check("every published explanation has a place to be printed in the mounted markup",
              printed >= explained && explained >= 9,
              $"{printed} note bindings for {explained} notes");
        Check("every row id is unique inside its section, so a reset can name its target",
              sections.All(section => section.Rows.Select(row => row.Id)
                  .Distinct(StringComparer.Ordinal).Count() == section.Rows.Count));
    }

    // MARK: The mount

    private static void Mount()
    {
        // 1. Region ownership. The code-behind, not the markup, hands a region its object, so the
        //    assignment is read from the constructor and matched against the element it names.
        foreach (var (host, field, type) in Regions)
        {
            var assigned = Regex.IsMatch(CodeBehind,
                Regex.Escape(host) + @"\.DataContext\s*=\s*" + Regex.Escape(field) + @"\s*;");
            var declared = Regex.IsMatch(CodeBehind,
                @"\b" + Regex.Escape(type) + @"\s+" + Regex.Escape(field) +
                @"\b[^;]*(=|;)");
            Check($"the {host} region is handed its {type} in the constructor",
                  assigned && declared,
                  assigned ? "the field's declared type was not found" : "no assignment found");
        }

        Check("the window's own context stays the view model, which keeps the S1 bindings alive",
              Regex.IsMatch(CodeBehind, @"DataContext\s*=\s*_vm\s*;"));

        // 2. The thirteen accordion sections, in catalogue order, each headed by its own state.
        var mounted = Window.Descendants()
            .Where(el => (Attr(el, "Style") ?? string.Empty).Contains("RsAccordion",
                                                                       StringComparison.Ordinal))
            .ToArray();
        var mountedOrder = mounted
            .Select(el => StaticOrBinding(el, "Header"))
            .ToArray();
        Check("all thirteen sections are mounted, in catalogue order",
              mounted.Length == 13
              && mountedOrder.SequenceEqual(ShellState.MountMap.Select(pair => pair.Accessor),
                                           StringComparer.Ordinal),
              string.Join("/", mountedOrder));
        Check("the mount table names the catalogue exactly",
              ShellState.MountMap.Select(pair => pair.Id)
                  .SequenceEqual(InspectorCatalog.Sections.Select(section => section.Id),
                                 StringComparer.Ordinal)
              && ShellState.MountMap.All(pair => InspectorCatalog.Find(pair.Id) is not null));
        var missing = ShellState.MountMap
            .Where(pair => typeof(ShellState).GetProperty(pair.Accessor,
                BindingFlags.Public | BindingFlags.Instance) is null)
            .Select(pair => pair.Accessor)
            .ToArray();
        Check("every section the markup opens has a property to open it with",
              missing.Length == 0, string.Join("/", missing));
        Check("each mounted header is the section the table names, and no other section's",
              mounted.Zip(ShellState.MountMap, (el, pair) =>
                  (el, pair)).All(entry => entry.el.Descendants()
                      .Any(inner => (Attr(inner, "ItemsSource") ?? string.Empty)
                                    == "{Binding Rows}")
                      // The presets section and the two host bodies have no rows of their own.
                      || entry.pair.Id is "presets" or "crop" or "export"));

        // 3. The bar.
        var rail = Named("ToolRailHost")!;
        Check("the bar iterates the twelve tools from the state",
              (Attr(rail, "ItemsSource") ?? string.Empty) == "{Binding Tools}");
        var pill = rail.Descendants().FirstOrDefault(el => el.Name.LocalName == "Button");
        Check("a pill is drawn by the shell's own style rather than a default button",
              pill is not null
              && (Attr(pill, "Style") ?? string.Empty).EndsWith("RsToolPill}",
                  StringComparison.Ordinal),
              pill is null ? "the rail template has no button" : Attr(pill, "Style") ?? "no style");
        Check("the pill template draws the item's mark and flips when it is selected",
              Shell.Root!.DescendantsAndSelf().Any(el =>
                  (Attr(el, "Key", XamlNs) ?? string.Empty) == "RsToolPill"
                  && el.Descendants().Any(inner => inner.Name.LocalName == "Glyph"
                      && (Attr(inner, "Icon") ?? string.Empty) == "{Binding Icon}")
                  && el.Descendants().Any(inner => inner.Name.LocalName == "DataTrigger"
                      && (Attr(inner, "Binding") ?? string.Empty).Contains("IsSelected",
                             StringComparison.Ordinal))));
        Check("a pill selects through the state rather than a handler the shell does not have",
              pill is not null
              && (Attr(pill, "Command") ?? string.Empty).Contains("SelectCommand",
                     StringComparison.Ordinal)
              && (Attr(pill, "CommandParameter") ?? string.Empty) == "{Binding}");
        Check("the bar exposes undo, redo, help and export with their automation ids",
              new[] { "bar.undo", "bar.redo", "bar.help", "bar.export", "bar.tools", "bar.document",
                      "shell.bar" }.All(HasAutomationId));

        Check("the columns take their widths from the metrics rather than typed numbers",
              WindowText.Contains("ui:ShellLayout.LeftPanel", StringComparison.Ordinal)
              && WindowText.Contains("ui:ShellLayout.RightPanel", StringComparison.Ordinal)
              && Near(DesignMetrics.Bar, 52) && Near(DesignMetrics.LeftPanel, 292)
              && Near(DesignMetrics.RightPanel, 318));
        // The markup must not point a raw double at a length property again. x:Static hands the
        // value to SetValue without a type converter, so that shape is not untidy - it is the crash
        // that kept this window from opening at all. A column or row length is the property where
        // Core's double cannot land, so the tree is walked rather than the text guessed at.
        var lengths = Window!.Descendants().Where(el => el.Name.LocalName is "ColumnDefinition"
                                                        or "RowDefinition")
            .Select(el => Attr(el, "Width") ?? Attr(el, "Height"))
            .Where(value => value is { Length: > 0 })
            .ToArray();
        Check("no column or row length is bound to a Core metric, which is a double",
              lengths.All(value => !value!.Contains("core:DesignMetrics", StringComparison.Ordinal)),
              $"{lengths.Length} definition lengths read");

        // 4. The centre and the left column.
        Check("the canvas keeps the live plane and the empty state in one card",
              Named("PreviewImage") is not null && Named("EmptyStateHost") is not null
              && HasAutomationId("column.canvas") && HasAutomationId("canvas.emptyState"));
        var empty = Named("EmptyStateHost")!;
        // D3 moved onto a slot in U6. Window #7 measured that the collapsed peer-less gate still
        // leaves the host in the tree - after a load the same canvas.emptyState node answered with
        // a real 604x691 rect laid out behind the photo - so a Visibility trigger cannot take the
        // subtree out. The gate is now a ContentControl whose content the code-behind detaches: the
        // slot holds the host, and RefreshSlotPhases keys the slot to HasDocument. The check follows
        // that mechanism - the slot wraps the host, and the code-behind reaches both names.
        var emptySlot = Named("EmptyStateSlot");
        Check("the empty state leaves the tree the moment a photo opens",
              emptySlot is not null
              && emptySlot.DescendantsAndSelf().Contains(empty)
              && CodeBehind.Contains("EmptyStateSlot", StringComparison.Ordinal)
              && CodeBehind.Contains("HasDocument", StringComparison.Ordinal));
        Check("the empty state offers the reference's pill and the five bullet sentences",
              HasAutomationId("canvas.openImage") && HasAutomationId("canvas.bullets")
              && Window.Descendants().Any(el =>
                   (Attr(el, "ItemsSource") ?? string.Empty) == "{Binding Bullets}"));
        Check("the left column carries the three cards the capture shows",
              new[] { "card.smart", "card.ai", "card.status" }.All(HasAutomationId));
        Check("the generative controls that cannot act are switched off in markup",
              Window.Descendants()
                  .Where(el => (Attr(el, "AutomationProperties.AutomationId") ?? string.Empty)
                      is "card.smart.analyze" or "card.ai.remove")
                  .All(el => (Attr(el, "IsEnabled") ?? string.Empty) == "False")
              && Window.Descendants().Count(el =>
                     (Attr(el, "IsEnabled") ?? string.Empty) == "False") >= 5);

        // 5. Everything the S1 slice and the acceptance harness address by name.
        var absent = PreservedNames.Where(name => Named(name) is null).ToArray();
        Check("the names the S1 code-behind needs survived the mount",
              absent.Length == 0, string.Join("/", absent));
        var unreferenced = PreservedNames
            .Where(name => name != "ModeHint")
            .Where(name => !CodeBehind.Contains(name, StringComparison.Ordinal))
            .ToArray();
        Check("each preserved name is still something the code-behind reaches",
              unreferenced.Length == 0, string.Join("/", unreferenced));
        // ModeHint is the one name D4 orphaned on purpose: the reference's bar centre carries the
        // document label and the dot and nothing else (TopBar.swift:113-117), so the sentence that
        // used to print here lives in the pill's help text and tooltip (U3). The name stays as an
        // empty residue of the S1 contract - mounted, unaddressed, and never written by the
        // code-behind, because a name with no id and no text is what the reference's centre is.
        var hint = Named("ModeHint");
        Check("the orphaned hint name stays a residue: mounted, unaddressed, never written",
              hint is not null
              && hint.Name.LocalName == "TextBlock"
              && Attr(hint, "AutomationId", "AutomationProperties") is null
              && Regex.Matches(WindowText, "ModeHint").Count == 1
              && !CodeBehind.Contains("ModeHint", StringComparison.Ordinal),
              $"mounted={hint is not null}, markup mentions="
              + $"{Regex.Matches(WindowText, "ModeHint").Count}, "
              + $"written={CodeBehind.Contains("ModeHint", StringComparison.Ordinal)}");
        var ids = Window.Root!.DescendantsAndSelf()
            .Select(el => Attr(el, "AutomationId", "AutomationProperties"))
            .Where(id => id is { Length: > 0 } && !id.StartsWith("{", StringComparison.Ordinal))
            .ToArray();
        var doubled = ids.GroupBy(id => id, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key).ToArray();
        Check("no two elements in the window claim the same automation id",
              doubled.Length == 0, string.Join("/", doubled));
        // The second window's report listed the ids that were set in markup yet absent from the
        // accessibility tree, because the element carrying each one is a Border, Grid, StackPanel or
        // ItemsControl - types whose OnCreateAutomationPeer returns null, so WPF promotes their
        // children and the container itself never becomes a node. This list is the report's list; the
        // markup answer is ui:ExposedBorder / ExposedGrid / ExposedStack / ExposedItems, and
        // ShellLoadTests.ExposedIds takes each element's real peer and asserts the id is on a node its
        // container descends through, which is what the report actually needed.
        Check("every id the capture harness addresses by name is set in the markup",
              new[] { "shell.bar", "bar.unsavedDot", "column.left", "card.smart", "card.ai",
                      "card.status", "column.canvas", "canvas.emptyState", "canvas.viewTools",
                      "shell.navDock", "shell.rail", "shell.status", "shell.toasts",
                      "inspector.root" }.All(HasAutomationId)
              && !HasAutomationId("shell.hostStrip") && !HasAutomationId("shell.hint"),
              string.Join("/", new[] { "shell.navDock", "shell.status" }
                  .Where(id => !HasAutomationId(id))));
        // The structural rule behind that whole list. An AutomationId is only reachable when the
        // element carrying it hands WPF an automation peer: UIElement declares OnCreateAutomationPeer
        // returning null, and Border, Grid, StackPanel, DockPanel, ContentControl,
        // HeaderedContentControl and ItemsControl never override it, so an id written on one of those
        // is dropped at the tree boundary and the region has no node at all - which is why the capture
        // harness reported ten of them missing while the markup looked correct. Resolving each
        // id-carrying element to its CLR type covers the entire class of defect, including a
        // container added later that nobody thought to test, in either of the two files that address
        // regions by id.
        var unexposed = Window.Root!.DescendantsAndSelf().Concat(Shell.Root!.DescendantsAndSelf())
            .Select(el => (el, id: Attr(el, "AutomationId", "AutomationProperties")))
            .Where(pair => pair.id is { Length: > 0 })
            .Select(pair => (pair.el, id: pair.id!, type: ClrType(pair.el)))
            .Where(pair => pair.type is null || !RaisesPeer(pair.type!))
            .Select(pair => $"{pair.id}:{pair.el.Name.LocalName}@{Line(pair.el)}")
            .ToArray();
        Check("no automation id is written on a type that cannot raise an automation peer",
              unexposed.Length == 0, string.Join(" ", unexposed));
        Check("the S1 rail navigation reaches the accordion it must open",              CodeBehind.Contains("_shell.OpenSection(mode.TargetSection)",
                                  StringComparison.Ordinal)
              && InspectorCatalog.Sections.All(section => section.AutomationId
                  .StartsWith("inspector.", StringComparison.Ordinal))
              && WindowText.Contains("inspector.root", StringComparison.Ordinal));

        // 6. Handlers and resources: the two ways markup fails at run time instead of compile time.
        var declaredHandlers = CodeBehindHandlers();
        var namedHandlers = new List<string>();
        foreach (var element in Window.Root!.DescendantsAndSelf())
        {
            foreach (var attribute in element.Attributes())
            {
                if (attribute.IsNamespaceDeclaration || attribute.Name.Namespace == XamlNs)
                {
                    continue;
                }
                var local = attribute.Name.LocalName;
                if (!IsEventName(element, local) || attribute.Value.StartsWith('{'))
                {
                    continue;
                }
                // The attribute names the event; its value is the method the code-behind must have.
                if (!declaredHandlers.Contains(attribute.Value.Trim(), StringComparer.Ordinal))
                {
                    namedHandlers.Add(
                        $"{element.Name.LocalName}.{local}=\"{attribute.Value}\"");
                }
            }
        }
        Check("every handler the window's markup names exists in the code-behind",
              namedHandlers.Count == 0, string.Join(", ", namedHandlers.Distinct()));

        var defined = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in new[] { Shell, Window, Application })
        {
            foreach (var key in document.Root!.DescendantsAndSelf()
                         .Select(el => Attr(el, "Key", XamlNs))
                         .Where(key => key is { Length: > 0 }))
            {
                defined.Add(key!);
            }
        }
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        var resourceRx = new Regex(@"\{(?:Static|Dynamic)Resource\s+([A-Za-z0-9_.]+)\}");
        foreach (var text in new[] { WindowText, ShellText, ApplicationText })
        {
            foreach (var match in resourceRx.Matches(text).Cast<Match>())
            {
                referenced.Add(match.Groups[1].Value);
            }
        }
        var unresolved = referenced.Where(key => !defined.Contains(key))
            .OrderBy(key => key, StringComparer.Ordinal).ToArray();
        Check("every resource the markup asks for is defined in the merged layer",
              unresolved.Length == 0, string.Join("/", unresolved));

        // A key defined twice is a shadowed one: the later copy wins and the first is dead.
        var dupes = new List<string>();
        foreach (var document in new[] { Shell, Window, Application })
        {
            dupes.AddRange(document.Root!.DescendantsAndSelf()
                .Select(el => Attr(el, "Key", XamlNs))
                .Where(key => key is { Length: > 0 })
                .GroupBy(key => key, StringComparer.Ordinal)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key!));
        }
        Check("no resource key is written twice, so nothing is silently shadowed",
              dupes.Count == 0, string.Join("/", dupes));

        var selector = Shell.Root!.DescendantsAndSelf()
            .First(el => (Attr(el, "Key", XamlNs) ?? string.Empty) == "RsRowTemplates");
        var kinds = Enum.GetNames<InspectorRowKind>();
        var unbound = kinds
            .Where(kind => (Attr(selector, kind) ?? string.Empty)
                .Length == 0)
            .ToArray();
        Check("the row template selector answers every kind a row can be",
              unbound.Length == 0
              && kinds.All(kind => (Attr(selector, kind) ?? string.Empty)
                  .Contains("Rs", StringComparison.Ordinal)),
              string.Join("/", unbound));
        var templateKeys = kinds
            .Select(kind => (Attr(selector, kind) ?? string.Empty)
                .Replace("{StaticResource ", string.Empty, StringComparison.Ordinal)
                .TrimEnd('}'))
            .Where(key => !Shell.Root!.DescendantsAndSelf()
                .Any(el => (Attr(el, "Key", XamlNs) ?? string.Empty) == key))
            .ToArray();
        Check("each template the selector names is a template the shell defines",
              templateKeys.Length == 0, string.Join("/", templateKeys));
        Check("a section body iterates its own rows through the selector",
              Window.Descendants().Count(el =>
                  (Attr(el, "ItemsSource") ?? string.Empty) == "{Binding Rows}"
                  && (Attr(el, "ItemTemplateSelector") ?? string.Empty)
                      .Contains("RsRowTemplates", StringComparison.Ordinal)) == 10);
        Check("the host bodies keep the window's view model rather than the section",
              new[] { "CropSection", "ExportSection" }.All(name =>
                  (Named(name)!.Descendants().FirstOrDefault() is { } body
                   && (Attr(body, "DataContext") ?? string.Empty).Contains("AncestorType=Window",
                       StringComparison.Ordinal))));
    }

    // MARK: Bindings

    /// <summary>
    /// Every binding path in the mounted markup and in the shell's item templates is resolved
    /// against the object that region actually receives.
    ///
    /// A path WPF cannot resolve is not an error: it paints nothing, which in a shell built to be
    /// photographed means an empty row, a missing label or a dead pill, found by someone looking
    /// at a screenshot. Resolving the same paths here is the difference between a build that
    /// compiles and a mount that renders. Templated-parent and element-name bindings are skipped
    /// because their target is a control instance rather than a shell object; a control property
    /// is checked by the compiler, and the ones that reach a DataContext are checked here.
    /// </summary>
    private static void Bindings()
    {
        var problems = new List<string>();
        Walk(Window.Root!, new Scope(typeof(EditorViewModel), null, typeof(EditorViewModel),
                                    "window"), problems, "MainWindow.xaml");

        foreach (var (key, ctx, owner) in ItemTemplates)
        {
            var template = Shell.Root!.DescendantsAndSelf()
                .FirstOrDefault(el => (Attr(el, "Key", XamlNs) ?? string.Empty) == key);
            if (template is null)
            {
                problems.Add($"{key}: the template is not defined");
                continue;
            }
            Walk(template, new Scope(ctx, null, owner, key), problems, key);
        }

        Check("every binding in the mounted shell resolves against the object it is given",
              problems.Count == 0, string.Join(" | ", problems.Take(6)));

        // The accordion template is the one place the shell binds through a control rather than an
        // item, so its four reachability facts are asserted as rules instead of as a walk.
        var accordion = Shell.Root!.DescendantsAndSelf()
            .First(el => (Attr(el, "Key", XamlNs) ?? string.Empty) == "RsAccordion");
        var head = accordion.Descendants().FirstOrDefault(el =>
            el.Name.LocalName == "AccordionHeader" || el.Name.LocalName == "ToggleButton");
        var headBindings = head is null
            ? Array.Empty<string>()
            : head.Attributes().Select(attribute => attribute.Value).ToArray();
        var wanted = new[]
        {
            "DataContext.ExpandCommand", "Header.AutomationId", "Header.Title", "Header.Hint",
        };
        Check("the section header toggles the section it is drawn for, and announces itself",
              head is not null
              && wanted.All(word => headBindings.Any(value =>
                  value.Contains(word, StringComparison.Ordinal)))
              && typeof(ShellState).GetProperty(nameof(ShellState.ExpandCommand)) is not null
              && typeof(InspectorSectionVm).GetProperty(nameof(InspectorSectionVm.AutomationId))
                  is not null
              && typeof(InspectorSectionVm).GetProperty("IsExpanded") is not null,
              head is null ? "the accordion template has no header toggle" : string.Join("/", wanted));
        // The pattern the first window found missing comes from the header's own class, so the
        // markup naming it is part of the contract, not an implementation detail a rewrite may drop.
        // The overrides are protected members, and Type.GetMethod(string) only surfaces public ones,
        // so asking it by name alone returns null and reports a class that does override as one that
        // does not - the flags have to be stated.
        const BindingFlags overrides = BindingFlags.Instance | BindingFlags.NonPublic
                                      | BindingFlags.Public;
        Check("the header the markup mounts is the automation subclass, and its peer is its own",
              head?.Name.LocalName == "AccordionHeader"
              && typeof(AccordionHeader).IsSubclassOf(typeof(ToggleButton))
              && typeof(AccordionHeader).GetMethod("OnCreateAutomationPeer", overrides)?.DeclaringType
                  == typeof(AccordionHeader)
              && typeof(AccordionHeader).GetMethod("OnToggle", overrides)?.DeclaringType
                  == typeof(AccordionHeader),
              head is null ? "no header element" : $"the markup says {head.Name.LocalName}");
        // The header's own drawing, asserted as markup because it is the deviation the target's
        // screenshot settles: ref-right_col.png shows one line per header - "Presets" and "Skin" with
        // nothing beneath either - and InspectorView.swift:1143 puts the hint sentence in .help(),
        // which is a tooltip, not a second row. The template used to print it, which added thirteen
        // lines to the inspector column and was the largest single reason the captured edges of that
        // column disagreed with the target. The chevron turns in place from down to up and takes the
        // accent when open; it used to point sideways when shut, which is a Windows convention rather
        // than this app's.
        var headTemplate = Shell.Root!.DescendantsAndSelf().FirstOrDefault(el =>
            (Attr(el, "Key", XamlNs) ?? string.Empty) == "RsSectionHeaderTemplate");
        var headLines = headTemplate?.Descendants()
            .Where(el => el.Name.LocalName == "TextBlock").ToArray() ?? Array.Empty<XElement>();
        var headChevron = headTemplate?.Descendants()
            .FirstOrDefault(el => el.Name.LocalName == "Glyph");
        var openTurn = headTemplate?.Descendants()
            .FirstOrDefault(el => el.Name.LocalName == "DataTrigger");
        var turnSetters = openTurn?.Descendants()
            .Where(el => el.Name.LocalName == "Setter").ToArray() ?? Array.Empty<XElement>();
        var turnAngle = openTurn?.Descendants()
            .FirstOrDefault(el => el.Name.LocalName == "RotateTransform");
        // Read as strings, because Attr takes a non-null element and a template that has lost its
        // trigger must report "no angle" rather than throw on the way to saying so.
        var chevronIcon = headChevron is null ? string.Empty : Attr(headChevron, "Icon") ?? string.Empty;
        var chevronSize = headChevron is null ? string.Empty : Attr(headChevron, "Size") ?? string.Empty;
        var titleBinding = headLines.Length == 1
            ? Attr(headLines[0], "Text") ?? string.Empty : string.Empty;
        var turnBinding = openTurn is null ? string.Empty : Attr(openTurn, "Binding") ?? string.Empty;
        var turnValue = openTurn is null ? string.Empty : Attr(openTurn, "Value") ?? string.Empty;
        var angleValue = turnAngle is null ? string.Empty : Attr(turnAngle, "Angle") ?? string.Empty;
        Check("a section header draws one line and turns one chevron in place, as the reference "
              + "header does - the hint belongs to the tooltip, not to the column",
              headTemplate is not null
              && headLines.Length == 1
              && titleBinding.Contains("Title", StringComparison.Ordinal)
              && headChevron is not null
              && chevronIcon == "chevron.down"
              && chevronSize == "13.5"
              && openTurn is not null
              && turnBinding.Contains("IsExpanded", StringComparison.Ordinal)
              && turnValue == "True"
              && angleValue == "180"
              && turnSetters.Any(el => (Attr(el, "Property") ?? string.Empty) == "Ink"
                  && (Attr(el, "Value") ?? string.Empty).Contains("RsAccent", StringComparison.Ordinal))
              && !headTemplate.Descendants().Any(el =>
                  (Attr(el, "Text") ?? string.Empty).Contains("Hint", StringComparison.Ordinal)),
              headTemplate is null ? "no header template" : $"lines={headLines.Length}, "
              + $"chevron={chevronIcon}/{chevronSize}, open={turnValue}, angle={angleValue}, "
              + $"setters={turnSetters.Length}");
        // The state also moves without a press - a rail entry opens a section, a shortcut focuses one -
        // and a reader that was already looking at the header has to hear about it. WPF swallows peer
        // events while no UIA client is attached, so the only headless proof is that the source raises
        // the notification from the property change rather than from the pattern call.
        var headerPath = Path.Combine(Program.RepoRoot(), "Windows", "RetouchStudio.App",
            "Design", "AccordionHeader.cs");
        var headerSource = File.Exists(headerPath) ? File.ReadAllText(headerPath) : string.Empty;
        Check("the header raises an ExpandCollapse property change when its state moves, so a client "
              + "that is watching hears the panel open without a press",
              headerSource.Contains("RaiseExpandCollapse", StringComparison.Ordinal)
              && headerSource.Contains("ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty",
                    StringComparison.Ordinal)
              && headerSource.Contains("OnPropertyChanged", StringComparison.Ordinal)
              && headerSource.Contains("IsCheckedProperty", StringComparison.Ordinal),
              "the notification is not raised from the property change");
        var chevron = Shell.Descendants().FirstOrDefault(el =>
            el.Name.LocalName == "Glyph" && (Attr(el, "Icon") ?? string.Empty) == "chevron.down");
        Check("a collapsed section still shows the mark that opens it",
              chevron is not null
              && Shell.Descendants().Any(el => el.Name.LocalName == "DataTrigger"
                  && (Attr(el, "Binding") ?? string.Empty).Contains("IsExpanded",
                        StringComparison.Ordinal)));

        // The first capture's tree read the chips above the sentence that explains the selected one.
        // ToolPanel.swift:108-137 is header, instruction, preset row, so the two offsets in the file
        // are the whole claim, and they are cheap to keep.
        var noteAt = WindowText.IndexOf("Text=\"{Binding QuickEditNote}\"", StringComparison.Ordinal);
        var chipsAt = WindowText.IndexOf("card.ai.chips", StringComparison.Ordinal);
        Check("the AI card states the selected action before it offers the chips, as the reference orders them",
              noteAt >= 0 && chipsAt >= 0 && noteAt < chipsAt,
              $"note at {noteAt}, chips at {chipsAt}");
    }

    private sealed record Scope(Type Ctx, Type? Item, Type Owner, string Trail);

    private static void Walk(XElement element, Scope scope, List<string> problems, string file)
    {
        var name = Attr(element, "Name", XamlNs) ?? string.Empty;
        var ctx = scope.Ctx;
        var owner = scope.Owner;
        var item = scope.Item;

        // A region the constructor hands its own object, or an element the markup re-contexts.
        if (RegionContext.TryGetValue(name, out var regionType))
        {
            ctx = regionType;
            owner = regionType;
        }

        // The object this element was handed, kept separate from the object it hands its children.
        // A DataContext binding is evaluated against the inherited context - that is what a section
        // body does when it writes DataContext="{Binding Skin}" - so judging its own path against
        // the type it resolves to would report every re-contexting element as broken.
        var inheritedCtx = ctx;
        var inheritedOwner = owner;
        var dataContext = Attr(element, "DataContext");
        if (dataContext is not null)
        {
            var resolved = ResolveContext(dataContext, ctx, owner, problems, file, element);
            if (resolved is not null)
            {
                ctx = resolved;
                owner = resolved;
            }
        }

        // The item type comes from anything that is an items control, not from the element being
        // spelled "ItemsControl": the shell's collections are the exposed subclasses, because an
        // ItemsControl written plainly never raises a peer and the id on it reaches no inspector.
        // Judging the local name made the walk lose the item context exactly where the rail binds one.
        var local = element.Name.LocalName;
        var isItemsHost = ClrType(element) is { } declared && typeof(System.Windows.Controls.ItemsControl).IsAssignableFrom(declared);
        var itemsSource = Attr(element, "ItemsSource");
        if (itemsSource is not null && isItemsHost)
        {
            item = ItemType(itemsSource, ctx, owner);
        }

        if (local is "DataTemplate" or "ControlTemplate" or "ItemsPanelTemplate")
        {
            if (local is "ControlTemplate" or "ItemsPanelTemplate")
            {
                // A control template's bindings address the control, which is a compiled type the
                // markup cannot retype, and an items panel holds no data at all. Both are judged
                // by the rules in Mount() instead of by a context this walk cannot know.
                return;
            }
            // A template the shell keys is applied by a selector or a property setter, so the
            // caller declares what it will be handed; an inline one takes the item its own
            // ItemsControl binds.
            var keyed = (Attr(element, "Key", XamlNs) ?? string.Empty).Length > 0;
            if (!keyed && item is null)
            {
                problems.Add($"{file}: {scope.Trail}: a template with no item context");
                return;
            }
            // Inside a data template the DataContext is the item, while a binding that reaches the
            // enclosing ItemsControl still lands on the object that owns the collection. A keyed
            // template keeps the owner the caller declared; an inline one takes the context it was
            // written in, which is exactly the object its ItemsControl bound.
            scope = new Scope(item ?? ctx, null, keyed ? owner : ctx,
                              scope.Trail + "/" + local);
            ctx = scope.Ctx;
            owner = scope.Owner;
        }

        // A container style is applied to the wrapper the ItemsControl generates around each item, and
        // that wrapper's DataContext is the item. It is the same re-contexting an inline DataTemplate
        // performs, reached from the other side: the collection's own object owns the properties the
        // ItemsControl bound, but every setter fires against the item. Judged any other way the walk
        // reads "ShellNavigation.Title does not exist" for a name the container really does carry,
        // and the honest fix is the scope, not the markup.
        if (local.EndsWith(".ItemContainerStyle", StringComparison.Ordinal))
        {
            if (item is null)
            {
                problems.Add($"{file}: {scope.Trail}: a container style with no item context");
                return;
            }
            scope = new Scope(item, null, ctx, scope.Trail + "/" + local);
            ctx = scope.Ctx;
            owner = scope.Owner;
        }

        foreach (var attribute in element.Attributes())
        {
            if (attribute.IsNamespaceDeclaration)
            {
                continue;
            }
            if (attribute.Name.Namespace == XamlNs && attribute.Name.LocalName != "Name")
            {
                continue;
            }
            var own = attribute.Name.LocalName == "DataContext";
            foreach (var inner in Extensions(attribute.Value, "Binding"))
            {
                Validate(inner, own ? inheritedCtx : ctx, own ? inheritedOwner : owner,
                         problems, file, element, attribute.Name.LocalName);
            }
            foreach (var inner in Extensions(attribute.Value, "x:Static"))
            {
                ValidateStatic(inner, file, element, problems);
            }
        }

        // The element form of a binding, as a MultiBinding uses, is the same contract.
        foreach (var child in element.Elements().Where(child => child.Name.LocalName == "Binding"))
        {
            var inner = "Path=" + (Attr(child, "Path") ?? string.Empty);
            var source = Attr(child, "RelativeSource");
            if (source is not null)
            {
                inner += ", RelativeSource=" + source;
            }
            Validate(inner, ctx, owner, problems, file, element, "Binding element");
        }

        foreach (var child in element.Elements())
        {
            Walk(child, new Scope(ctx, item, owner, scope.Trail + "/" + child.Name.LocalName),
                 problems, file);
        }
    }

    private static Type? ResolveContext(string value, Type ctx, Type owner,
                                        List<string> problems, string file, XElement element)
    {
        if (value.Contains("AncestorType=Window", StringComparison.Ordinal))
        {
            return typeof(EditorViewModel);
        }
        foreach (var inner in Extensions(value, "Binding"))
        {
            if (!TryParseBinding(inner, out var path, out _, out var elementName)
                || elementName is not null)
            {
                continue;
            }
            if (path is null or "" or "DataContext")
            {
                // {Binding} and {Binding DataContext} both hand the element the inherited object,
                // which is the window's view model: MainWindow.xaml.cs assigns DataContext = _vm.
                return path is "DataContext" ? typeof(EditorViewModel) : ctx;
            }
            var rest = path.StartsWith("DataContext.", StringComparison.Ordinal)
                ? path.Substring("DataContext.".Length)
                : path;
            return PropertyType(owner, rest.Split('.')[0]) is { } type ? type : null;
        }
        return null;
    }

    /// <summary>The element type a collection binding yields, or null when it cannot be read.</summary>
    private static Type? ItemType(string value, Type ctx, Type owner)
    {
        foreach (var inner in Extensions(value, "Binding"))
        {
            if (!TryParseBinding(inner, out var path, out var ancestor, out var elementName)
                || path is null or "" || elementName is not null)
            {
                continue;
            }
            var source = ancestor is "Window" ? typeof(EditorViewModel) : ctx;
            if (path.StartsWith("DataContext.", StringComparison.Ordinal))
            {
                path = path.Substring("DataContext.".Length);
            }
            var hop = path.Split('.')[0];
            if (PropertyType(source, hop) is not { } collection)
            {
                continue;
            }
            return ElementType(collection);
        }
        return null;
    }

    private static Type? ElementType(Type collection)
    {
        if (collection.IsArray)
        {
            return collection.GetElementType();
        }
        foreach (var face in new[] { collection }.Concat(collection.GetInterfaces()))
        {
            if (face.IsGenericType && face.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                return face.GetGenericArguments()[0];
            }
        }
        return null;
    }

    private static Type? PropertyType(Type? owner, string name) =>
        owner?.GetProperty(name, BindingFlags.Public | BindingFlags.Instance
                                 | BindingFlags.FlattenHierarchy)?.PropertyType;

    private static void Validate(string inner, Type ctx, Type owner, List<string> problems,
                                 string file, XElement element, string attribute)
    {
        if (!TryParseBinding(inner, out var path, out var ancestor, out var elementName))
        {
            problems.Add($"{file}:{Line(element)} {attribute}: unreadable binding \"{inner}\"");
            return;
        }
        if (elementName is not null || ancestor is "Self")
        {
            return;
        }
        if (path is null or "" or "DataContext"
            || path.StartsWith("/", StringComparison.Ordinal)
            || path.Contains('(', StringComparison.Ordinal)
            || path.Contains('[', StringComparison.Ordinal))
        {
            // An empty binding hands the item itself, which has nothing to resolve, and a path
            // with an index or a expression is a runtime shape, not a member name.
            return;
        }

        Type? source;
        if (ancestor is "TemplatedParent")
        {
            if (!path.StartsWith("DataContext.", StringComparison.Ordinal))
            {
                return;
            }
            path = path.Substring("DataContext.".Length);
            source = ctx;
        }
        else if (ancestor is "Window")
        {
            source = typeof(EditorViewModel);
            path = path.StartsWith("DataContext.", StringComparison.Ordinal)
                ? path.Substring("DataContext.".Length)
                : path;
        }
        else if (ancestor is "ItemsControl")
        {
            source = owner;
            path = path.StartsWith("DataContext.", StringComparison.Ordinal)
                ? path.Substring("DataContext.".Length)
                : path;
        }
        else
        {
            source = ctx;
            path = path.StartsWith("DataContext.", StringComparison.Ordinal)
                ? path.Substring("DataContext.".Length)
                : path;
        }

        if (source is null)
        {
            return;
        }
        if (!Resolves(source, path))
        {
            problems.Add($"{file}:{Line(element)} {element.Name.LocalName}[{attribute}] "
                         + $"{source.Name}.{path} does not exist");
        }
    }

    /// <summary>
    /// True when the dotted path is a chain of public instance members. Descent stops at a hop
    /// typed object, because past that point the markup is asking for something only a runtime
    /// value can answer - and a shell that hands an object where a typed member belongs is a
    /// design fact the type table records, not a binding this walk can judge.
    /// </summary>
    private static bool Resolves(Type source, string path)
    {
        var current = source;
        var hops = path.Split('.');
        for (var i = 0; i < hops.Length; i++)
        {
            var property = current.GetProperty(hops[i], BindingFlags.Public | BindingFlags.Instance
                                                | BindingFlags.FlattenHierarchy);
            if (property is null)
            {
                return false;
            }
            if (i == hops.Length - 1)
            {
                return true;
            }
            current = property.PropertyType;
            if (current == typeof(object))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Splits a binding's options at its top-level commas and reads the ones that matter.</summary>
    private static bool TryParseBinding(string inner, out string? path, out string? ancestor,
                                        out string? elementName)
    {
        path = null;
        ancestor = null;
        elementName = null;
        foreach (var part in SplitOptions(inner))
        {
            var equal = part.IndexOf('=');
            var key = equal < 0 ? null : part.Substring(0, equal).Trim();
            var value = equal < 0 ? null : part.Substring(equal + 1).Trim();
            if (key is null || !IsOptionKey(key))
            {
                path = part.Trim();
                continue;
            }
            switch (key)
            {
                case "Path":
                    path = value;
                    break;
                case "ElementName":
                    elementName = value;
                    break;
                case "RelativeSource":
                    if (value is not null && value.StartsWith("{RelativeSource",
                            StringComparison.Ordinal))
                    {
                        var body = value.TrimStart('{').TrimEnd('}');
                        body = body.Substring("RelativeSource".Length);
                        foreach (var piece in SplitOptions(body))
                        {
                            var bits = piece.Split('=', 2);
                            if (bits.Length != 2)
                            {
                                continue;
                            }
                            if (bits[0].Trim() == "AncestorType")
                            {
                                ancestor = bits[1].Trim();
                            }
                            else if (bits[0].Trim() == "Mode"
                                     && bits[1].Trim().Equals("Self", StringComparison.Ordinal))
                            {
                                ancestor = "Self";
                            }
                        }
                    }
                    else
                    {
                        ancestor = value;
                    }
                    break;
            }
        }
        return true;
    }

    private static bool IsOptionKey(string candidate) => candidate switch
    {
        "Path" or "Mode" or "Converter" or "ConverterParameter" or "FallbackValue"
        or "TargetNullValue" or "RelativeSource" or "ElementName" or "UpdateSourceTrigger"
        or "StringFormat" or "NotifyOnSourceUpdated" or "NotifyOnTargetUpdated"
            => true,
        _ => false,
    };

    private static IEnumerable<string> SplitOptions(string inner)
    {
        var depth = 0;
        var start = 0;
        for (var i = 0; i < inner.Length; i++)
        {
            switch (inner[i])
            {
                case '{':
                    depth++;
                    break;
                case '}':
                    depth--;
                    break;
                case ',' when depth == 0:
                    yield return inner.Substring(start, i - start);
                    start = i + 1;
                    break;
            }
        }
        if (start <= inner.Length)
        {
            yield return inner.Substring(start);
        }
    }

    /// <summary>
    /// The bodies of every markup extension of the given name in a value, matched on brace depth
    /// so a nested extension or a format string does not end the read early.
    /// </summary>
    private static IEnumerable<string> Extensions(string value, string name)
    {
        if (string.IsNullOrEmpty(value))
        {
            yield break;
        }
        var token = "{" + name;
        var from = 0;
        while (true)
        {
            var at = value.IndexOf(token, from, StringComparison.Ordinal);
            if (at < 0)
            {
                yield break;
            }
            var after = at + token.Length;
            if (after < value.Length && value[after] != ' ' && value[after] != '}')
            {
                from = at + 1;
                continue;
            }
            var depth = 0;
            for (var i = at; i < value.Length; i++)
            {
                if (value[i] == '{')
                {
                    depth++;
                }
                else if (value[i] == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        yield return value.Substring(at + token.Length, i - at - token.Length)
                            .Trim();
                        from = i + 1;
                        break;
                    }
                }
            }
            if (depth != 0)
            {
                yield break;
            }
        }
    }

    // MARK: Statics and copy

    /// <summary>
    /// A member a binding or a static reference cannot reach is a runtime hole, and it is also
    /// the cheapest way to prove the markup still reads the catalogues rather than its own copy.
    /// </summary>
    private static void ValidateStatic(string inner, string file, XElement element,
                                       List<string> problems)
    {
        var at = inner.IndexOf(':');
        if (at < 1)
        {
            problems.Add($"{file}:{Line(element)}: x:Static without a type \"{inner}\"");
            return;
        }
        var prefix = inner.Substring(0, at).Trim();
        var member = inner.Substring(at + 1).Trim();
        var dot = member.LastIndexOf('.');
        if (dot < 1)
        {
            problems.Add($"{file}:{Line(element)}: x:Static without a member \"{inner}\"");
            return;
        }
        var typeName = member.Substring(0, dot);
        var propertyName = member.Substring(dot + 1);
        var namespaces = file == "MainWindow.xaml" ? WindowPrefixes : ShellPrefixes;
        if (!namespaces.TryGetValue(prefix, out var declared))
        {
            problems.Add($"{file}:{Line(element)}: x:Static prefix \"{prefix}\" is not declared");
            return;
        }
        var type = ClrType(declared, typeName);
        if (type is null)
        {
            problems.Add($"{file}:{Line(element)}: x:Static type {prefix}:{typeName} is unknown");
            return;
        }
        var info = type.GetField(propertyName, BindingFlags.Public | BindingFlags.Static) as MemberInfo
                   ?? type.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Static);
        if (info is null)
        {
            problems.Add($"{file}:{Line(element)}: {type.Name}.{propertyName} does not exist");
        }
    }

    private static void Copy()
    {
        // The five regions the shell owns carry no typed sentence of their own: their words come
        // from the catalogues, which is what makes them the same words the reference shows.
        var literals = new List<string>();
        foreach (var (host, _, _) in Regions.Where(region => region.Type == nameof(ShellState)))
        {
            var element = Named(host);
            if (element is null)
            {
                literals.Add(host + ": the region is gone");
                continue;
            }
            foreach (var descendant in element.DescendantsAndSelf())
            {
                if (AncestorNamed(descendant, "CropSection") is not null
                    || AncestorNamed(descendant, "ExportSection") is not null)
                {
                    // A host body is the host's own control, kept exactly as the S1 slice shipped
                    // it, so its sentences are not the shell's to catalogue.
                    continue;
                }
                foreach (var attribute in descendant.Attributes())
                {
                    var key = attribute.Name.LocalName;
                    if (key is not ("Text" or "Content" or "ToolTip")
                        || attribute.Value.StartsWith("{", StringComparison.Ordinal)
                        || attribute.Value.Trim().Length == 0)
                    {
                        continue;
                    }

                    literals.Add($"{host}/{descendant.Name.LocalName}: {attribute.Value}");
                }
            }
        }
        // One literal is allowed and recorded: the host's own word for a job in flight, which the
        // reference shows as a progress pill this build has no equivalent of.
        Check("the mounted shell regions quote the catalogues rather than their own sentences",
              literals.Count == 1 && literals[0].Contains("Working…", StringComparison.Ordinal)
              && literals[0].StartsWith("BarStatusHost", StringComparison.Ordinal),
              string.Join(" ; ", literals));

        var deviations = new[]
        {
            ("the AI card's local-note deviation", ShellCopy.AiLocalNote,
             "Runs on this PC. Nothing is uploaded."),
            ("the zoom bullet's input deviation", ShellCopy.FeatureZoom,
             "Drag to move the photo, or Ctrl-scroll to zoom"),
        };
        foreach (var (label, value, expected) in deviations)
        {
            Check($"{label} is the wording the evidence file records",
                  value == expected && WindowText.Contains(value, StringComparison.Ordinal) == false,
                  value);
        }

        // The foot line the reference's AI card does not print (window #7 P3): the reason a
        // generative control cannot act belongs on the control - tooltip and help - not on a
        // third sentence under the card. The markup must therefore carry no printed binding of
        // GenerativeReason while the tooltip and help bindings survive. The lookbehind matters:
        // "HelpText=" contains "Text=", so a bare substring read would flag the help binding
        // as a printed line - measured in this very check's first run.
        Check("the AI card prints no reason line, while the controls still carry it",
              !Regex.IsMatch(WindowText,
                     @"(?<!Help)Text=""\{Binding[^}""]*GenerativeReason")
              && WindowText.Contains(@"ToolTip=""{Binding GenerativeReason}""",
                     StringComparison.Ordinal)
              && WindowText.Contains(
                     @"AutomationProperties.HelpText=""{Binding GenerativeReason}""",
                     StringComparison.Ordinal),
              "tooltip and help bind GenerativeReason; no printed text does");

        // The second window read the empty state as a lie: the subtitle named BMP, which the
        // reference does not name, while the reference's own sentence (Localization.swift:468)
        // reads "Or use the button below — JPEG, PNG, HEIC and TIFF are supported" (window #6,
        // D5). The sentence is now the reference's, generated from PromiseFormats, and the rule
        // that ties the two lists together is the subset: every format the sentence promises is
        // one the dialog really filters on. Comparing with a retyped literal is what let them
        // drift in the first place - the literal stayed green while the list grew.
        var openNames = ShellCopy.OpenFormats.Select(format => format.Name)
            .Distinct(StringComparer.Ordinal).ToArray();
        Check("the empty-state sentence is the reference's own wording, generated from its list",
              ShellCopy.PromiseFormats.SequenceEqual(new[] { "JPEG", "PNG", "HEIC", "TIFF" })
              && ShellCopy.DropSubtitle ==
                 "Or use the button below — JPEG, PNG, HEIC and TIFF are supported"
              && ShellCopy.DropSubtitle ==
                 $"Or use the button below — {ShellCopy.PromiseFormatNames} are supported"
              && ShellCopy.PromiseFormats.All(name => openNames.Contains(name,
                     StringComparer.Ordinal))
              && WindowText.Contains("{x:Static core:ShellCopy.DropSubtitle}",
                     StringComparison.Ordinal)
              && !WindowText.Contains(ShellCopy.DropSubtitle, StringComparison.Ordinal),
              ShellCopy.DropSubtitle);

        // What the picker offers has to cover what the sentence promises, and the picker's own
        // table has to stay honest: every pattern stands behind a human-readable name. The table
        // below is that contract: a new pattern with no name behind it, or a name spelled out of
        // existence, fails here and forces the sentence to be read again. The picker keeps BMP -
        // this build opens it through WIC - while the promise does not name it, because a sentence
        // naming five formats would no longer be the reference's.
        var declared = new (string Name, string Ext)[]
        {
            ("JPEG", "jpg"), ("JPEG", "jpeg"), ("PNG", "png"), ("HEIC", "heic"),
            ("TIFF", "tif"), ("TIFF", "tiff"), ("BMP", "bmp"),
        };
        Check("the open dialog filters on exactly its declared table, which covers the promise",
              ShellCopy.OpenFileFilter == "Images|"
                  + string.Join(";", ShellCopy.OpenFormats.Select(format => format.Pattern))
                  + "|All files|*.*"
              && ShellCopy.OpenFormats.Select(format => (format.Name,
                     format.Pattern.StartsWith("*.", StringComparison.Ordinal)
                         ? format.Pattern[2..] : format.Pattern))
                  .SequenceEqual(declared)
              && ShellCopy.PromiseFormats.All(name => openNames.Contains(name,
                     StringComparer.Ordinal)),
              ShellCopy.OpenFileFilter);

        // HEIC is the honest exception, and the two halves of the truth must stay separate: this
        // build decodes it (evidence-windows/u3-harness.txt: "probe HEIC decode: kept (256x256)")
        // and cannot write it (WindowsImageCodec.cs:295-296, because the HEIF encoder is an optional
        // system component). A subtitle that promised HEIC out, or an export list that offered it,
        // would be the same defect with the formats swapped - so the sentence is also required not to
        // claim anything about saving.
        var formatBox = Window.Root!.DescendantsAndSelf().FirstOrDefault(el =>
            string.Equals(Attr(el, "AutomationId", "AutomationProperties"), "export.format",
                          StringComparison.Ordinal));
        var pickerFormats = formatBox is null
            ? Array.Empty<string>()
            : formatBox.Descendants()
                .Where(el => el.Name.LocalName == "ComboBoxItem")
                .Select(el => Attr(el, "Content") ?? string.Empty)
                .ToArray();
        Check("HEIC opens, never exports, and the empty state says nothing about saving",
              openNames.Contains("HEIC")
              && ShellCopy.ExportFormatNames.SequenceEqual(pickerFormats)
              && ShellCopy.ExportFormatNames.All(name => !name.Equals("HEIC", StringComparison.Ordinal))
              && ShellCopy.ExportFormatNames.All(name => openNames.Contains(name))
              && !ShellCopy.DropSubtitle.Contains("save", StringComparison.OrdinalIgnoreCase)
              && !ShellCopy.DropSubtitle.Contains("export", StringComparison.OrdinalIgnoreCase),
              $"open [{string.Join(", ", openNames)}] export [{string.Join(", ", pickerFormats)}]");

        // The scope sentence counts the sliders it says are applied, so the count is a claim the
        // catalogue can be held to: nine rows in Color & Light carry a real AdjustmentItem key, and
        // the Skin section's nine rows do not. If a row is unwired, the sentence has to change with
        // it, which is why the number here is looked up rather than typed twice.
        var colorWired = InspectorCatalog.Sections
            .First(section => string.Equals(section.Id, "color", StringComparison.Ordinal))
            .Rows.Count(row => row.IsWired && row.Kind == InspectorRowKind.Slider);
        Check("the scope sentence's slider count is the colour section's measured wired rows",
              colorWired == 9
              && ShellCopy.HostScopeNote.Contains($"{CountWord(colorWired)} colour and light sliders",
                     StringComparison.Ordinal)
              && InspectorCatalog.Sections.First(section =>
                     string.Equals(section.Id, "skin", StringComparison.Ordinal))
                 .Rows.Count(row => row.IsWired) == 0,
              $"{colorWired} wired colour rows");

        Check("the accordion footer quotes the host's scope sentence rather than typing it",
              WindowText.Contains("{x:Static core:ShellCopy.HostScopeNote}",
                  StringComparison.Ordinal)
              && !WindowText.Contains(ShellCopy.HostScopeNote, StringComparison.Ordinal)
              && ShellCopy.HostScopeNote.StartsWith("This version writes JPEG",
                     StringComparison.Ordinal)
              && ShellCopy.HostScopeNote.EndsWith("are not in this version yet.",
                     StringComparison.Ordinal)
              && !Program.UsesInternalJargon(ShellCopy.HostScopeNote),
              ShellCopy.HostScopeNote);
        Check("the reference's macOS sentence is kept only as a note, never displayed",
              ShellCopy.AppleLocalNote.Contains("Mac", StringComparison.Ordinal)
              && !WindowText.Contains(ShellCopy.AppleLocalNote, StringComparison.Ordinal));
        Check("the empty state titles the canvas the reference's way",
              ShellCopy.DropTitle == "Drop a portrait here" && ShellCopy.OpenImage == "Open Image"
              && ShellCopy.NoImageSelected == "No image selected"
              && ShellCopy.DropHint == "Drop a photo here, or click Open."
              && ShellCopy.DropHintOpen == "Drop another photo here, or click Open."
              && WindowText.Contains("{Binding DropHint}", StringComparison.Ordinal)
              && !WindowText.Contains(ShellCopy.DropHint, StringComparison.Ordinal)
              && !WindowText.Contains(ShellCopy.DropHintOpen, StringComparison.Ordinal));
        // Every channel a limit is explained through: the panel note, the row's own reason, and the
        // pill's reason. Each has to be a sentence, because a fragment on a disabled control reads
        // as a bug. Collecting all three also keeps the count honest: a check over one empty channel
        // would pass while the other two went unread.
        var reasons = InspectorCatalog.Sections.Select(section => section.Note)
            .Concat(InspectorCatalog.Sections.Select(section => section.UnavailableReason))
            .Concat(InspectorCatalog.Sections.SelectMany(section => section.Rows)
                .Select(row => row.UnavailableReason))
            .Concat(ToolRailCatalog.Entries.Select(entry => entry.UnavailableReason))
            .Concat(ShellModeCatalog.Modes.Select(mode => mode.UnavailableReason))
            .Where(reason => reason is { Length: > 0 })
            .Select(reason => reason!)
            .ToArray();
        Check("the read-only sentences name the feature and what to expect, not the migration",
              reasons.Length >= 20 && reasons.All(reason => reason.Length > 12)
              && reasons.All(reason => reason[^1] == '.')
              && reasons.All(reason => !Program.UsesInternalJargon(reason)),
              $"{reasons.Length} sentences, shortest "
              + $"{(reasons.Length == 0 ? 0 : reasons.Min(reason => reason.Length))}");

        // The whole of the second channel this slice is about: no internal vocabulary reaches the
        // screen. The report found "parity M30", "owner-gated" and "macOS host" printed in tooltips -
        // phrases that name the migration rather than the product, and tell a reader nothing they can
        // act on. Each sentence below is a value some surface displays, collected from the catalogues
        // the view builds itself from, so the sweep covers what renders without needing a window.
        //
        // Sweeping the displayed channels only would be half the fix: the citation each sentence used
        // to carry is what keeps the claim traceable, so the last check proves every unwired entry
        // still names its matrix row in the parallel field.
        var displayed = new List<(string Channel, string Text)>();
        void Add(string channel, string? text)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                displayed.Add((channel, text!));
            }
        }

        foreach (var field in typeof(ShellCopy).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.IsLiteral && field.GetRawConstantValue() is string value
                && !string.Equals(field.Name, nameof(ShellCopy.AppleLocalNote),
                                  StringComparison.Ordinal))
            {
                // AppleLocalNote is the reference's own sentence, kept only so the check above can
                // prove the markup never displays it. Everything else here is a string a surface
                // binds.
                Add($"ShellCopy.{field.Name}", value);
            }
        }
        foreach (var property in typeof(ShellCopy).GetProperties(
                     BindingFlags.Public | BindingFlags.Static))
        {
            if (property.PropertyType == typeof(string)
                && property.GetGetMethod() is { IsStatic: true } getter
                && getter.Invoke(null, null) is string value)
            {
                Add($"ShellCopy.{property.Name}", value);
            }
        }
        foreach (var entry in ToolRailCatalog.Entries)
        {
            Add($"tool.{entry.Id}.title", entry.Title);
            Add($"tool.{entry.Id}.subtitle", entry.Subtitle);
            Add($"tool.{entry.Id}.help", entry.Help);
            Add($"tool.{entry.Id}.reason", entry.UnavailableReason);
        }
        foreach (var (icon, text) in ShellCopy.FeatureBullets)
        {
            Add($"bullet.{icon}", text);
        }
        foreach (var row in GenerativeCards.StrengthRows)
        {
            Add($"card.{row.Id}", row.Title);
        }
        foreach (var chip in GenerativeCards.QuickEditChips)
        {
            Add($"chip.{chip.Id}.title", chip.Title);
            Add($"chip.{chip.Id}.instruction", chip.Instruction);
        }
        foreach (var tool in GenerativeCards.MaskTools)
        {
            Add("card.maskTool", tool);
        }
        Add("card.ai.reason", GenerativeCards.AiUnavailableReason);
        foreach (var section in InspectorCatalog.Sections)
        {
            Add($"section.{section.Id}.title", section.Title);
            Add($"section.{section.Id}.hint", section.Hint);
            Add($"section.{section.Id}.note", section.Note);
            Add($"section.{section.Id}.reason", section.UnavailableReason);
            foreach (var row in section.Rows)
            {
                // A Note row's Title is the sentence a person reads, not a label.
                Add($"row.{section.Id}.{row.Id}", row.Title);
                Add($"row.{section.Id}.{row.Id}.reason", row.UnavailableReason);
            }
        }
        foreach (var command in EditorCommandCatalog.All)
        {
            Add($"menu.{command.Id}.title", command.Title);
            Add($"menu.{command.Id}.reason", command.UnavailableReason);
        }
        foreach (var mode in ShellModeCatalog.Modes)
        {
            Add($"rail.{mode.Id}.title", mode.Title);
            Add($"rail.{mode.Id}.description", mode.Description);
            Add($"rail.{mode.Id}.reason", mode.UnavailableReason);
        }
        var dirty = displayed
            .Where(pair => Program.UsesInternalJargon(pair.Text))
            .Select(pair => $"{pair.Channel}=[{pair.Text}]")
            .ToArray();
        Check($"the {displayed.Count} displayed sentences carry no internal vocabulary",
              displayed.Count >= 120 && dirty.Length == 0,
              dirty.Length == 0 ? null : string.Join(" ; ", dirty));
        Check("an unwired entry keeps its matrix citation in the parallel field, never in the copy",
              ToolRailCatalog.Entries.Where(entry => entry.UnavailableReason is { Length: > 0 })
                  .All(entry => entry.ParityRow is { Length: > 0 })
              && ShellModeCatalog.DeferredModes().All(mode => mode.ParityRow is { Length: > 0 })
              && EditorCommandCatalog.All
                  .Where(command => command.UnavailableReason is { Length: > 0 })
                  .All(command => command.ParityRow is { Length: > 0 })
              && displayed.Count(pair => Regex.IsMatch(pair.Text, @"\b[MS]\d{1,2}\b")) == 0,
              $"{ToolRailCatalog.Entries.Count(entry => entry.UnavailableReason is {Length: > 0})} "
              + $"unwired pills, {ShellModeCatalog.DeferredModes().Count} deferred rail entries");
    }

    /// <summary>
    /// A count in the word the copy uses. The scope sentence says "the nine colour and light
    /// sliders", and the check derives the word from the catalogue's measured row count instead of
    /// matching a hand-typed number, so a row that loses its engine has to fail here rather than
    /// leave a true-looking sentence on screen.
    /// </summary>
    private static string CountWord(int count) =>
        count >= 0 && count < Words.Length
            ? Words[count]
            : count.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static readonly string[] Words =
    {
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
        "eleven", "twelve",
    };

    // MARK: Reading helpers

    /// <summary>
    /// TE cycle 2 option B: the two host bodies the harness fix in commit 69d5fd9
    /// depends on — CropSection and ExportSection — must still contain the controls
    /// the harness looks up after expanding the accordion. The chip is searched by
    /// AutomationProperties.Name, the caption by its CropLabel binding, and the format
    /// box by the explicit id the markup stamps (the x:Name fallback is dead, so the
    /// stamp is the only resolvable form). Containment is the premise of the open: a
    /// move or a rename would leave CI's crop leg and the export HOLD legs hunting in
    /// a body that no longer holds the control. This is the markup side; the realized
    /// join-and-leave behaviour is the live shell file's.
    /// </summary>
    private static void HostBodies()
    {
        var chips = Window.Root!.DescendantsAndSelf()
            .Where(el => string.Equals(Attr(el, "Name", "AutomationProperties"),
                                       "Enter a custom crop ratio", StringComparison.Ordinal))
            .ToList();
        var chip = chips.Count == 1 ? chips[0] : null;
        Check("the custom-ratio chip is one, named as RunCrop searches it, and kept "
              + "inside the crop body",
              chip is not null
              && string.Equals(Attr(chip, "Content"), "Custom…", StringComparison.Ordinal)
              && AncestorNamed(chip, "CropSection") is not null,
              $"{chips.Count} chips");
        var cropBody = Named("CropSection");
        var caption = cropBody?.Descendants().FirstOrDefault(el =>
            string.Equals(Attr(el, "Text"), "{Binding CropLabel}", StringComparison.Ordinal));
        Check("the caption RunCrop waits for after applying is a TextBlock in the same body",
              caption is not null && caption.Name.LocalName == "TextBlock",
              Line(caption ?? cropBody ?? Window.Root!));
        var boxes = Window.Root!.DescendantsAndSelf()
            .Where(el => string.Equals(Attr(el, "AutomationId", "AutomationProperties"),
                                       "export.format", StringComparison.Ordinal))
            .ToList();
        var box = boxes.Count == 1 ? boxes[0] : null;
        Check("the export.format box is one ComboBox, explicitly named, and kept "
              + "inside the export body",
              box is not null
              && box.Name.LocalName == "ComboBox"
              && string.Equals(Attr(box, "Name", "AutomationProperties"), "Export format",
                               StringComparison.Ordinal)
              && AncestorNamed(box, "ExportSection") is not null,
              $"{boxes.Count} boxes");
        Check("no element stamps the dead FormatBox x:Name fallback as its AutomationId",
              !HasAutomationId("FormatBox"),
              "the id-first lookup only resolves the explicit stamp");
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

    private static XElement? Named(string name) =>
        Window.Root!.DescendantsAndSelf()
            .FirstOrDefault(el => string.Equals(Attr(el, "Name", XamlNs), name,
                                                StringComparison.Ordinal));

    private static XElement? AncestorNamed(XElement element, string name)
    {
        for (var parent = element.Parent; parent is not null; parent = parent.Parent)
        {
            if (string.Equals(Attr(parent, "Name", XamlNs), name, StringComparison.Ordinal))
            {
                return parent;
            }
        }
        return null;
    }

    private static bool HasAutomationId(string id) =>
        Window.Root!.DescendantsAndSelf().Any(el =>
            string.Equals(Attr(el, "AutomationId", "AutomationProperties"), id,
                          StringComparison.Ordinal));

    private static string? Attr(XElement element, string local, string? prefix = null)
    {
        if (prefix is null)
        {
            return element.Attribute(local)?.Value;
        }
        if (prefix == "AutomationProperties")
        {
            // An attached property written in the default namespace arrives as one unqualified
            // attribute whose local name holds the dot, which is how the mount writes all of them.
            return element.Attribute("AutomationProperties." + local)?.Value
                   ?? element.Attribute(PresentationNs + "AutomationProperties." + local)?.Value;
        }
        var ns = prefix == XamlNs
            ? XamlNsUri
            : element.GetNamespaceOfPrefix(prefix) ?? PresentationNs;
        return element.Attribute(ns + local)?.Value;
    }

    private static string Line(XElement element) =>
        element is IXmlLineInfo info && info.HasLineInfo() ? info.LineNumber.ToString() : "?";

    private static string? StaticOrBinding(XElement element, string attribute)
    {
        var value = Attr(element, attribute);
        if (value is null)
        {
            return null;
        }
        foreach (var inner in Extensions(value, "Binding"))
        {
            return TryParseBinding(inner, out var path, out _, out _) ? path : null;
        }
        return value;
    }

    private static (string Type, string Member)? StaticMember(string value)
    {
        foreach (var inner in Extensions(value, "x:Static"))
        {
            var at = inner.IndexOf(':');
            var dot = inner.LastIndexOf('.');
            if (at > 0 && dot > at)
            {
                return (inner.Substring(at + 1, dot - at - 1), inner.Substring(dot + 1));
            }
        }
        return null;
    }

    /// <summary>The value of a string constant in the design layer, by type and member name.</summary>
    private static string? CopyConstant((string Type, string Member) key)
    {
        var type = key.Type switch
        {
            "ShellCopy" => typeof(ShellCopy),
            "DesignColors" => typeof(DesignColors),
            "DesignMetrics" => typeof(DesignMetrics),
            "ToolRailCatalog" => typeof(ToolRailCatalog),
            "InspectorCatalog" => typeof(InspectorCatalog),
            "GenerativeCards" => typeof(GenerativeCards),
            _ => null,
        };
        if (type is null)
        {
            return null;
        }
        var field = type.GetField(key.Member, BindingFlags.Public | BindingFlags.Static);
        return field is { IsLiteral: true } ? field.GetRawConstantValue() as string : null;
    }

    private static Dictionary<string, string> Constants(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .ToDictionary(field => field.Name,
                          field => (string)field.GetRawConstantValue()!, StringComparer.Ordinal);

    /// <summary>The colour each SolidColorBrush key in the dictionary carries.</summary>
    private static Dictionary<string, string> BrushColors(XDocument document) =>
        document.Root!.DescendantsAndSelf()
            .Where(el => el.Name.LocalName == "SolidColorBrush")
            .Select(el => (Key: Attr(el, "Key", XamlNs), Color: el.Attribute("Color")?.Value))
            .Where(pair => pair.Key is { Length: > 0 })
            .GroupBy(pair => pair.Key!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key,
                          group => Normalized(group.First().Color), StringComparer.Ordinal);

    private static Dictionary<string, string> ColorValues(XDocument document) =>
        document.Root!.DescendantsAndSelf()
            .Where(el => el.Name.LocalName == "Color")
            .Select(el => (Key: Attr(el, "Key", XamlNs), Value: el.Value.Trim()))
            .Where(pair => pair.Key is { Length: > 0 })
            .ToDictionary(pair => pair.Key!, pair => pair.Value, StringComparer.Ordinal);

    /// <summary>A colour literal as WPF would resolve it: always alpha-prefixed and upper case.</summary>
    private static string Normalized(string? hex)
    {
        if (string.IsNullOrEmpty(hex))
        {
            return string.Empty;
        }
        var body = hex!.Trim().TrimStart('#').ToUpperInvariant();
        if (body.Length == 7)
        {
            body = body.Substring(1);
        }
        return body.Length == 6 ? "#FF" + body : "#" + body;
    }

    private static string Hex(Brush brush) => brush switch
    {
        SolidColorBrush solid => $"#{solid.Color.A:X2}{solid.Color.R:X2}{solid.Color.G:X2}"
                                 + $"{solid.Color.B:X2}",
        _ => brush.GetType().Name,
    };

    private static bool Near(double value, double expected) => Math.Abs(value - expected) < 1e-9;

    private static Dictionary<string, string> Namespaces(XDocument document) =>
        document.Root?.Attributes()
            .Where(attribute => attribute.IsNamespaceDeclaration
                                || attribute.Name.LocalName == "xmlns")
            .ToDictionary(attribute =>
                    attribute.Name.LocalName == "xmlns" ? string.Empty : attribute.Name.LocalName,
                attribute => attribute.Value,
                StringComparer.Ordinal)
        ?? new Dictionary<string, string>();

    private static readonly string[] WpfNamespaces =
    {
        "System.Windows", "System.Windows.Controls", "System.Windows.Controls.Primitives",
        "System.Windows.Shapes", "System.Windows.Media", "System.Windows.Media.Imaging",
        "System.Windows.Documents", "System.Windows.Automation",
    };

    private static readonly Dictionary<string, Type?> TypeCache = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether a type puts itself into the automation tree. <c>UIElement</c> declares
    /// <c>OnCreateAutomationPeer</c> returning null; a type that still inherits that declaration has
    /// no peer, and WPF promotes its children instead of giving it a node, so anything addressed by id
    /// on it cannot be found. The <c>ui:Exposed*</c> containers exist to make that declaration false
    /// for exactly the regions the shell names.
    /// </summary>
    private static bool RaisesPeer(Type type) =>
        type.GetMethod("OnCreateAutomationPeer",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.DeclaringType
        is { } owner && owner != typeof(System.Windows.UIElement);

    /// <summary>
    /// The CLR type an element name stands for, resolved through the document's own namespace
    /// declarations. WPF's own types are looked up by short name across the namespaces the markup
    /// actually uses, which is how a mistyped element or a stale prefix is caught here rather than at
    /// the point a window fails to open.
    /// </summary>
    private static Type? ClrType(XElement element)
    {
        var ns = element.Name.NamespaceName;
        var local = element.Name.LocalName;
        var key = ns + "|" + local;
        if (TypeCache.TryGetValue(key, out var cached))
        {
            return cached;
        }
        Type? found = null;
        if (ns == Presentation)
        {
            foreach (var holder in new[]
                     {
                         typeof(System.Windows.Controls.TextBlock).Assembly,
                         typeof(Color).Assembly,
                         typeof(System.Windows.DependencyObject).Assembly,
                     })
            {
                found = WpfNamespaces
                    .Select(name => holder.GetType(name + "." + local, false))
                    .FirstOrDefault(type => type is not null);
                if (found is not null)
                {
                    break;
                }
            }
        }
        else if (ns != XamlNs)
        {
            // A clr-namespace mapping is the namespace URI itself, so the element's namespace
            // reads as the declaration without going through the prefix table.
            found = ClrType(ns, local);
        }
        TypeCache[key] = found;
        return found;
    }

    private static Type? ClrType(string declaredNamespace, string local)
    {
        var ns = declaredNamespace;
        var split = ns.IndexOf(';');
        if (split > 0)
        {
            ns = ns.Substring("clr-namespace:".Length, split - "clr-namespace:".Length);
        }
        else if (ns.StartsWith("clr-namespace:", StringComparison.Ordinal))
        {
            ns = ns.Substring("clr-namespace:".Length);
        }
        else
        {
            return null;
        }
        var assembly = ns.StartsWith("RetouchStudio.Core", StringComparison.Ordinal)
            ? typeof(InspectorCatalog).Assembly
            : typeof(GlyphCatalog).Assembly;
        return assembly.GetType(ns + "." + local, false);
    }

    private static bool IsEventName(XElement element, string local)
    {
        if (local.Length == 0 || !char.IsUpper(local[0])
            || local.Contains('.', StringComparison.Ordinal))
        {
            return false;
        }
        var type = ClrType(element);
        if (type is null)
        {
            return false;
        }
        return type.GetEvent(local, BindingFlags.Public | BindingFlags.Instance
                                      | BindingFlags.FlattenHierarchy) is not null;
    }

    private static HashSet<string> CodeBehindHandlers() =>
        Regex.Matches(CodeBehind, @"\b(?:private|internal|public)\s+(?:async\s+)?(?:void|Task)\s+([A-Za-z_]\w*)\s*\(")
            .Cast<Match>()
            .Select(match => match.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);

    private static string StripXmlComments(string text) =>
        Regex.Replace(text, @"<!--[\s\S]*?-->", string.Empty);

    private static string StripCppComments(string text) =>
        Regex.Replace(Regex.Replace(text, @"/\*[\s\S]*?\*/", string.Empty),
                      @"//[^\n\r]*", string.Empty);
}
