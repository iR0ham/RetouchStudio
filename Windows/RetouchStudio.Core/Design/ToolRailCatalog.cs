namespace RetouchStudio.Core.Design;

/// <summary>
/// One tool in the floating bar's pill group.
/// </summary>
/// <param name="Id">The macOS <c>ToolMode</c> case name, so a parity row can cite it.</param>
/// <param name="Title">Bar tooltip title, from <c>Localization.toolTitle</c>.</param>
/// <param name="Subtitle">Bar tooltip second half, from <c>Localization.toolSubtitle</c>.</param>
/// <param name="Icon">Key into the glyph registry. Never a text character.</param>
/// <param name="Shortcut">Digit row key, matching <c>ToolMode.shortcutKeys</c>.</param>
/// <param name="Panel">Inspector section this tool selects, if any.</param>
/// <param name="ShowsPresets">Whether presets apply for this tool (<c>ToolMode.showsPresets</c>).</param>
/// <param name="UnavailableReason">
/// Non-null when this host has no engine behind the tool. The pill still renders - the
/// bar is the map of the product, and hiding six of twelve tools would make the Windows
/// shell look like a different app - but the pill says why its panel is read-only.
/// The text is the sentence a person reads, so it names the feature and no internal id;
/// the citation belongs in <paramref name="ParityRow"/>.
/// </param>
/// <param name="ParityRow">
/// The row of the macOS-to-Windows parity matrix that tracks this engine, or null when the
/// tool needs no engine. Kept out of the displayed reason on purpose: the second window's
/// report (<c>evidence-windows/te-ui-window-run-0517.md</c>) found "parity M30" printed in
/// the UI, where a reader can do nothing with it. The evidence file and the checks cite this
/// field instead, so the traceability survives without the jargon reaching the screen.
/// </param>
public sealed record ToolRailEntry(
    string Id,
    string Title,
    string Subtitle,
    string Icon,
    string Shortcut,
    string? Panel,
    bool ShowsPresets,
    string? UnavailableReason = null,
    string? ParityRow = null)
{
    public bool IsWiredOnWindows => UnavailableReason is null;

    /// <summary>The tooltip grammar of <c>TopBar.swift:83</c>: title, subtitle, key.</summary>
    public string Help => $"{Title} — {Subtitle}  ·  {Shortcut}";
}

/// <summary>
/// The tool rail of the reference shell: twelve modes, in bar order, keys 1 through
/// <c>=</c>, each with the glyph the macOS source names.
///
/// This is deliberately a different catalogue from <c>ShellModeCatalog</c>. That one is
/// the workspace navigation rail - four destinations that scroll the inspector and one
/// canvas toggle - and it is what the S1 checks and the acceptance mode read. This one
/// is the tool selector the reference bar shows. Both stay: the menu and the workspace
/// rail keep working, and the new bar reproduces the screenshot.
/// </summary>
public static class ToolRailCatalog
{
    /// <summary>
    /// What each unwired tool says on the pill, and the parity row that tracks its engine.
    /// Two fields, because the pill is read by a person and the row is read by the evidence
    /// file: putting "parity M21" in the sentence made the panel unreadable, and dropping the
    /// citation would have made the claim untraceable.
    /// </summary>
    public const string NoSkin = "Skin smoothing is not available in this version yet.";
    public const string NoSkinRow = "M21";
    public const string NoHeal = "Healing is not available in this version yet.";
    public const string NoHealRow = "M22";
    public const string NoReshape = "Reshaping is not available in this version yet.";
    public const string NoReshapeRow = "M23";
    public const string NoDetail = "Eye and teeth work is not available in this version yet.";
    public const string NoDetailRow = "M24";
    public const string NoMakeup = "Makeup is not available in this version yet.";
    public const string NoMakeupRow = "M25";
    public const string NoLooks = "Saved looks are not available in this version yet.";
    public const string NoLooksRow = "M26";
    public const string NoBody = "Body tools are not available in this version yet.";
    public const string NoBodyRow = "M27";
    public const string NoBackground = "Background tools are not available in this version yet.";
    public const string NoBackgroundRow = "M28";
    public const string NoArt = "Stickers are not available in this version yet.";
    public const string NoArtRow = "M29";
    public const string NoAnalysis = "Face analysis is not available in this version yet.";
    public const string NoAnalysisRow = "M31/M32";
    public const string NoSplitTone = "Split toning is not applied to the exported photo yet.";
    public const string NoSplitToneRow = "M18";
    public const string NoPresets = "No look presets are installed.";
    public const string NoPresetsRow = "M30";
    public const string AiUnavailable =
        "AI editing needs the local AI models, which are not enabled in this version.";
    public const string AiUnavailableRow = "S6";

    private static readonly ToolRailEntry[] All =
    {
        new("skin", "Skin", "Texture, tone and blemishes", "sparkles", "1", "skin", true,
            NoSkin, NoSkinRow),
        new("heal", "Healing", "Stamp out blemishes by hand", "bandage", "2", null, true,
            NoHeal, NoHealRow),
        new("reshape", "Reshape", "Shape facial features", "face.smiling", "3", "shape", true,
            NoReshape, NoReshapeRow),
        new("detail", "Eyes & Teeth", "Whiten teeth and brighten eyes", "eye", "4", "eyes", true,
            NoDetail, NoDetailRow),
        new("makeup", "Makeup", "Lips, cheeks and brows", "paintpalette", "5", "makeup", false,
            NoMakeup, NoMakeupRow),
        new("color", "Color & Light", "Exposure, color and light", "camera.filters", "6", "color", true),
        new("look", "Looks", "Film grades and grain", "film", "7", "looks", false,
            NoLooks, NoLooksRow),
        new("crop", "Crop", "Reframe the photo", "crop", "8", "crop", false),
        new("body", "Body", "Smooth, tone and slim the figure", "figure.stand", "9", "body", false,
            NoBody, NoBodyRow),
        new("background", "Background", "Blur and grade what is behind the subject",
            "person.and.background.dotted", "0", "background", false, NoBackground, NoBackgroundRow),
        new("art", "Stickers", "Place stickers and art on the photo", "star.circle", "-", "art", false,
            NoArt, NoArtRow),
        new("analysis", "Face Analysis", "Landmarks, shapes and leader lines — no text",
            "viewfinder", "=", "analysis", false, NoAnalysis, NoAnalysisRow),
    };

    /// <summary>All twelve, in the order the bar draws them.</summary>
    public static IReadOnlyList<ToolRailEntry> Entries => All;

    public static ToolRailEntry? Find(string? id) =>
        All.FirstOrDefault(entry => string.Equals(entry.Id, id, StringComparison.Ordinal));

    /// <summary>Keys in bar order, for the checks that assert the shortcut mapping.</summary>
    public static IReadOnlyList<string> ShortcutKeys =>
        All.Select(entry => entry.Shortcut).ToArray();

    /// <summary>Every glyph key the bar needs, so the registry can be checked against it.</summary>
    public static IReadOnlyList<string> IconKeys =>
        All.Select(entry => entry.Icon).ToArray();
}

/// <summary>
/// The fixed copy of the reference shell, with the two places a Windows host must not
/// repeat the macOS wording.
///
/// Strings the reference uses verbatim stay verbatim - that is what "same shape, same
/// features" means for a screenshot. Where a macOS sentence would be false here, the
/// Windows spelling is recorded and the deviation is called out in the evidence file
/// rather than hidden in a resource.
/// </summary>
public static class ShellCopy
{
    // Bar.
    public const string NoImageOpen = "No image open";
    public const string Export = "Export";
    public const string ExportHelp = "Save the retouched image (Ctrl+E)";
    public const string UndoHelp = "Undo (Ctrl+Z)";
    public const string RedoHelp = "Redo (Ctrl+Shift+Z)";
    public const string HelpButton = "Show the guided tour";

    /// <summary>
    /// Why the bar's help mark is switched off. The reference tours the panels on first launch;
    /// this build has no tour, so the button states that plainly instead of opening nothing.
    /// </summary>
    public const string HelpDisabled = "This version has no guided tour to show yet.";
    public const string Edited = "Edited";

    // Smart Analyze card.
    public const string SmartAnalyze = "Smart Analyze";
    public const string SmartSubtitle = "Reads the face, then proposes the fixes.";
    public const string AutoRetouch = "Auto Retouch";
    public const string AutoColorLight = "Auto Color & Light";
    public const string Analyze = "Analyze";
    /// <summary>
    /// What the Smart Analyze card says while its button cannot act. The two strength rows on the
    /// card are the reference's own defaults, so the card reads as a proposal the user can see;
    /// only the analysis step is missing, and this line is where that is stated.
    /// </summary>
    public const string SmartDisabled =
        "Smart Analyze needs the face and skin models, which are not installed in this version.";

    // AI Edit card.
    public const string AiSection = "AI Edit";
    public const string AiQuickEdit = "Quick Edit";
    public const string AiRemoveObject = "Remove object";
    public const string AiHealArea = "Heal small area";
    public const string AiReimagine = "Reimagine";
    public const string AiMaskPoint = "Point";
    public const string AiMaskBrush = "Brush";
    public const string AiMaskBox = "Box";
    public const string AiLocalNote = "Runs on this PC. Nothing is uploaded.";

    /// <summary>The macOS sentence, kept only so a check can prove it is not displayed.</summary>
    public const string AppleLocalNote = "Runs on this Mac. Nothing is uploaded.";

    // Status card.
    public const string NoImageSelected = "No image selected";
    public const string DropHint = "Drop a photo here, or click Open.";

    /// <summary>
    /// The same card's line once a photo is open. The invitation above is stale the moment a
    /// document loads - window #6 measured it still reading "Drop a photo here" over an open F01 -
    /// and what the button and the drop target do next is replace the open photo.
    /// </summary>
    public const string DropHintOpen = "Drop another photo here, or click Open.";
    public const string Open = "Open";
    public const string Reset = "Reset";
    public const string ResetHelp = "Reset all adjustments (Ctrl+R)";

    /// <summary>
    /// The formats this build reads, as one list: the name the copy uses, the extension the open
    /// dialog filters on.
    ///
    /// The empty state used to name four formats while the picker offered six, and the second
    /// window's report counted that as a copy defect. This list is the picker's truth - the
    /// patterns concatenated are the filter - and <see cref="PromiseFormats"/> is the sentence's,
    /// which must be a subset of it; <c>ShellSurfaceTests.Formats</c> proves both directions.
    ///
    /// HEIC is a measured exception, not an assumption. This machine decodes it
    /// (<c>evidence-windows/u3-harness.txt</c>: "probe HEIC decode: kept (256x256)"), because the
    /// HEIF component is installed; the <c>windows-2025</c> CI runner has no decoder and fails the
    /// same probe with <c>0x88982F8B</c> (<c>Windows/README.md:226-229</c>). Offering it is
    /// therefore honest about the common case and, when the component is absent, produces the
    /// plain "the photo could not be opened" report rather than a silent no-op.
    /// </summary>
    public static readonly IReadOnlyList<(string Name, string Pattern)> OpenFormats =
        new (string, string)[]
        {
            ("JPEG", "*.jpg"),
            ("JPEG", "*.jpeg"),
            ("PNG", "*.png"),
            ("HEIC", "*.heic"),
            ("TIFF", "*.tif"),
            ("TIFF", "*.tiff"),
            ("BMP", "*.bmp"),
        };

    /// <summary>The distinct display names, in list order, for a sentence.</summary>
    public static string OpenFormatNames
    {
        get
        {
            var names = OpenFormats.Select(format => format.Name)
                .Distinct(StringComparer.Ordinal).ToArray();
            return names.Length < 2
                ? names[0]
                : string.Join(", ", names[..^1]) + " and " + names[^1];
        }
    }

    /// <summary>The open-dialog filter built from <see cref="OpenFormats"/>.</summary>
    public static string OpenFileFilter =>
        "Images|" + string.Join(";", OpenFormats.Select(f => f.Pattern)) + "|All files|*.*";

    /// <summary>
    /// The formats this build writes. The export panel's own choices
    /// (<c>MainWindow.xaml</c>, <c>export.format</c>) and
    /// <c>WindowsImageCodec</c>'s encoder switch agree with this list, and it deliberately excludes
    /// HEIC: <c>WindowsImageCodec.cs:295-296</c> throws for it, because the HEIF codec is an
    /// optional system component. So HEIC opens here and is never an export format - which is why
    /// the two sentences name different sets.
    /// </summary>
    public static readonly IReadOnlyList<string> ExportFormatNames =
        new[] { "JPEG", "PNG", "TIFF" };

    // Empty canvas state. The promise is the reference's own sentence
    // (<c>Localization.swift:467-468</c>: "Or use the button below — JPEG, PNG, HEIC and TIFF are
    // supported"), so it is generated from <see cref="PromiseFormats"/> instead of being retyped,
    // and every promised name must stand behind a pattern the picker really filters on. The picker
    // keeps BMP - this build opens it through WIC - but does not advertise it, because a sentence
    // that named five formats would no longer be the reference's; the export half of the truth
    // lives in <see cref="HostScopeNote"/>.
    public const string DropTitle = "Drop a portrait here";

    /// <summary>
    /// The formats the empty state promises, in the reference's order
    /// (<c>Localization.swift:468</c>). Each is genuinely openable here: JPEG, PNG and TIFF through
    /// WIC's own codecs, HEIC through the measured decode probe
    /// (<c>evidence-windows/u3-harness.txt</c>: "probe HEIC decode: kept (256x256)"). BMP is also
    /// openable and deliberately not promised - <see cref="OpenFormats"/> stays the picker's truth.
    /// </summary>
    public static readonly IReadOnlyList<string> PromiseFormats =
        new[] { "JPEG", "PNG", "HEIC", "TIFF" };

    /// <summary>The promised names joined the way the reference joins them.</summary>
    public static string PromiseFormatNames
    {
        get
        {
            var names = PromiseFormats;
            return names.Count < 2
                ? names[0]
                : string.Join(", ", names.Take(names.Count - 1)) + " and "
                    + names[names.Count - 1];
        }
    }

    public static string DropSubtitle =>
        $"Or use the button below — {PromiseFormatNames} are supported";
    public const string OpenImage = "Open Image";
    public const string FeatureSmooth = "Smooth skin without blurring eyes or lips";
    public const string FeatureBlemish = "Remove blemishes, brighten skin";
    public const string FeatureTeeth = "Whiten teeth, brighten eyes";
    public const string FeatureColor = "Full control of color, light, clarity and vignette";

    /// <summary>
    /// The reference says "Drag to move the photo, pinch or ⌘-scroll to zoom"
    /// (Localization.swift:475). This host pans by drag and zooms with the control wheel
    /// (MainWindow.PreviewHost_MouseWheel), and its canvas offers no pinch gesture, so the
    /// sentence keeps the reference's shape - drag, then the zoom gesture - with the two
    /// substitutions window #7's P3 records as irreducible on this platform: ⌘ becomes Ctrl,
    /// and the pinch half is dropped rather than promised.
    /// </summary>
    public const string FeatureZoom = "Drag to move the photo, or Ctrl-scroll to zoom";

    /// <summary>Bullet lines in canvas order, with the glyph each one carries.</summary>
    public static readonly IReadOnlyList<(string Icon, string Text)> FeatureBullets =
        new (string, string)[]
        {
            ("wand.and.stars", FeatureSmooth),
            ("wand.and.rays", FeatureBlemish),
            ("mouth", FeatureTeeth),
            ("camera.filters", FeatureColor),
            ("hand.draw", FeatureZoom),
        };

    /// <summary>
    /// The shell's own scope sentence, which the accordion prints under its sections: what this
    /// version writes, what it carries over from a Mac project, and what it cannot do. It is
    /// catalogued with the shell's other words so the markup quotes a constant instead of carrying
    /// a sentence nobody can check.
    ///
    /// The measured facts behind it, none of them invented: the export format list is the panel's
    /// own three choices (<see cref="ExportFormatNames"/>); the nine sliders it names are the nine
    /// rows in Color &amp; Light that carry a real <c>AdjustmentItem</c> key
    /// (<c>InspectorCatalog.cs</c>, proven by <c>ShellLiveTests</c>), which is a different nine from
    /// the nine rows in the Skin section - those are read-only and each says so; a Mac project opens
    /// and its unwritable edits survive in the file (<c>EditorViewModel.cs:308-314</c>,
    /// <c>MainWindow.xaml.cs:1253-1269</c>); camera metadata is opt-in because the kept tags carry
    /// the camera model and ISO (<c>Windows/README.md:220-225</c>).
    /// </summary>
    public const string HostScopeNote =
        "This version writes JPEG, PNG and TIFF, applies the nine colour and light sliders, and "
        + "the crop and orientation you set. A project saved on the Mac opens here, and edits this "
        + "version cannot show stay in the project file. Exported photos keep their resolution; "
        + "camera metadata, which carries the camera model and ISO, is dropped unless you choose "
        + "to keep it. AI tools, healing and stickers are not in this version yet.";

    /// <summary>Bar chrome that has no macOS glyph of its own.</summary>
    public const string ExportIcon = "arrow.down.to.line.compact";
    public const string UndoIcon = "arrow.uturn.backward";
    public const string RedoIcon = "arrow.uturn.forward";
    public const string HelpIcon = "questionmark.circle";
    public const string ResetIcon = "arrow.counterclockwise";
    public const string EmptyStateIcon = "photo.on.rectangle.angled";
    public const string SmartIcon = "sparkles";
    public const string AiIcon = "wand.and.stars";
    public const string StatusIdleIcon = "photo";
    public const string StatusGoodIcon = "checkmark.circle.fill";
    public const string StatusBadIcon = "exclamationmark.triangle.fill";
    /// <summary>The shield mark the reference prints beside the AI card's local note.</summary>
    public const string LockShieldIcon = "lock.shield";

    /// <summary>Glyph keys the shell references outside the tool rail and the bullets.</summary>
    public static readonly IReadOnlyList<string> ChromeIconKeys =
        new[]
        {
            ExportIcon, UndoIcon, RedoIcon, HelpIcon, ResetIcon, EmptyStateIcon,
            SmartIcon, AiIcon, StatusIdleIcon, StatusGoodIcon, StatusBadIcon,
            "chevron.down", LockShieldIcon,
        };
}

/// <summary>
/// The two generative cards above the status card, as the reference lays them out.
///
/// Both are owner-gated on this build: the surfaces render, the controls do not act, and
/// the reason is on screen rather than in a log. The strength defaults are the reference's
/// own (<c>AppSettings.Defaults</c>), so the tracks read as they do in the screenshot.
/// </summary>
public static class GenerativeCards
{
    public const double AutoRetouchDefault = 70;
    public const double AutoColorDefault = 100;

    public sealed record StrengthRow(string Id, string Title, double Value, string Tint)
    {
        /// <summary>
        /// The display form of the title. The reference draws these two labels through
        /// <c>Text(title.uppercased())</c> (ToolPanel.swift:379, the same voice as
        /// SectionHeader/GroupLabel in Components.swift:61,480), so the shell shows the
        /// uppercased form while the id, the automation name and the catalog constant keep
        /// the reference's own title case.
        /// </summary>
        public string UppercaseTitle => Title.ToUpperInvariant();
    }

    /// <summary>Track order and tint, from <c>ToolPanel.swift</c> strengthRow calls.</summary>
    public static readonly IReadOnlyList<StrengthRow> StrengthRows =
        new StrengthRow[]
        {
            new("autoRetouch", ShellCopy.AutoRetouch, AutoRetouchDefault, "sky"),
            new("autoColor", ShellCopy.AutoColorLight, AutoColorDefault, "accent"),
        };

    public sealed record Chip(string Id, string Title, string Instruction);

    /// <summary>Quick Edit presets, in the order the reference lists them.</summary>
    public static readonly IReadOnlyList<Chip> QuickEditChips =
        new Chip[]
        {
            new("removeObject", ShellCopy.AiRemoveObject,
                "Click the object on the photo. The AI rebuilds only that area and leaves "
                + "every other pixel as it was."),
            new("healArea", ShellCopy.AiHealArea,
                "Paint over a small spot. The local inpaint model fills it from the nearby "
                + "texture in under a second."),
            new("reimagine", ShellCopy.AiReimagine,
                "Describe the change. The AI redraws the whole frame from your words - the "
                + "subject stays recognisable, but every pixel is new."),
        };

    /// <summary>Mask input modes, in the reference's order.</summary>
    public static readonly IReadOnlyList<string> MaskTools =
        new[] { ShellCopy.AiMaskPoint, ShellCopy.AiMaskBrush, ShellCopy.AiMaskBox };

    /// <summary>
    /// What the two generative surfaces say while they are switched off. The name says what the
    /// text does - it is the reason shown on the control - and the reason itself is an owner
    /// decision about this build's AI models, recorded in
    /// <c>evidence-windows/WINDOWS_MACOS_PRODUCT_PARITY.md</c>, not something the copy may claim
    /// has been finished.
    /// </summary>
    public const string AiUnavailableReason = ToolRailCatalog.AiUnavailable;
}
