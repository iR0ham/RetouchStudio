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
/// </param>
public sealed record ToolRailEntry(
    string Id,
    string Title,
    string Subtitle,
    string Icon,
    string Shortcut,
    string? Panel,
    bool ShowsPresets,
    string? UnavailableReason = null)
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
    /// <summary>Parity rows for the tools whose engine is not on this host.</summary>
    public const string NoSkin = "parity M21: the skin pipeline is not on Windows yet";
    public const string NoHeal = "parity M22: healing is not on Windows yet";
    public const string NoReshape = "parity M23: reshaping is not on Windows yet";
    public const string NoDetail = "parity M24: the detail pipeline is not on Windows yet";
    public const string NoMakeup = "parity M25: makeup is not on Windows yet";
    public const string NoLooks = "parity M26: looks are not on Windows yet";
    public const string NoBody = "parity M27: body reshaping is not on Windows yet";
    public const string NoBackground = "parity M28: background tools are not on Windows yet";
    public const string NoArt = "parity M29: stickers are not on Windows yet";
    public const string NoAnalysis = "parity M31/M32: face analysis is not on Windows yet";
    public const string NoSplitTone = "parity M18: split toning is not applied by this host";
    public const string NoPresets = "parity M30: no look presets are installed on this host";
    public const string AiOwnerGated =
        "owner-gated: the local AI helper is not enabled for this build, so the "
        + "surface is shown read-only and no weights are fetched";

    private static readonly ToolRailEntry[] All =
    {
        new("skin", "Skin", "Texture, tone and blemishes", "sparkles", "1", "skin", true, NoSkin),
        new("heal", "Healing", "Stamp out blemishes by hand", "bandage", "2", null, true, NoHeal),
        new("reshape", "Reshape", "Shape facial features", "face.smiling", "3", "shape", true, NoReshape),
        new("detail", "Eyes & Teeth", "Whiten teeth and brighten eyes", "eye", "4", "eyes", true, NoDetail),
        new("makeup", "Makeup", "Lips, cheeks and brows", "paintpalette", "5", "makeup", false, NoMakeup),
        new("color", "Color & Light", "Exposure, color and light", "camera.filters", "6", "color", true),
        new("look", "Looks", "Film grades and grain", "film", "7", "looks", false, NoLooks),
        new("crop", "Crop", "Reframe the photo", "crop", "8", "crop", false),
        new("body", "Body", "Smooth, tone and slim the figure", "figure.stand", "9", "body", false, NoBody),
        new("background", "Background", "Blur and grade what is behind the subject",
            "person.and.background.dotted", "0", "background", false, NoBackground),
        new("art", "Stickers", "Place stickers and art on the photo", "star.circle", "-", "art", false, NoArt),
        new("analysis", "Face Analysis", "Landmarks, shapes and leader lines — no text",
            "viewfinder", "=", "analysis", false, NoAnalysis),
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
    /// this host has no tour, so the button states that plainly instead of opening nothing.
    /// </summary>
    public const string HelpDisabled = "parity: this build has no guided tour to show";
    public const string Edited = "Edited";

    // Smart Analyze card.
    public const string SmartAnalyze = "Smart Analyze";
    public const string SmartSubtitle = "Reads the face, then proposes the fixes.";
    public const string AutoRetouch = "Auto Retouch";
    public const string AutoColorLight = "Auto Color & Light";
    public const string Analyze = "Analyze";
    public const string SmartDisabled =
        "Smart Analyze needs the face and skin models, which this build does not run.";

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
    public const string Open = "Open";
    public const string Reset = "Reset";
    public const string ResetHelp = "Reset all adjustments (Ctrl+R)";

    // Empty canvas state. The reference lists HEIC; this host opens JPEG, PNG, TIFF
    // and BMP, so the sentence says what is true here.
    public const string DropTitle = "Drop a portrait here";
    public const string DropSubtitle =
        "Or use the button below — JPEG, PNG, TIFF and BMP are supported";
    public const string OpenImage = "Open Image";
    public const string FeatureSmooth = "Smooth skin without blurring eyes or lips";
    public const string FeatureBlemish = "Remove blemishes, brighten skin";
    public const string FeatureTeeth = "Whiten teeth, brighten eyes";
    public const string FeatureColor = "Full control of color, light, clarity and vignette";

    /// <summary>
    /// The reference says "pinch or ⌘-scroll". This host pans by drag and zooms with
    /// the control wheel, which is what its own status line already promises.
    /// </summary>
    public const string FeatureZoom = "Drag to move the photo, or hold Ctrl and scroll to zoom";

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
    /// The host's own scope sentence, which the accordion prints under its sections. It states what
    /// this build writes and what it cannot do; it is catalogued with the shell's other words so
    /// the markup quotes a constant instead of carrying a sentence nobody can check.
    /// </summary>
    public const string HostScopeNote =
        "The Windows host writes JPEG, and 16-bit PNG and TIFF, applies the nine global sliders, "
        + "crop and orientation, and keeps the project file format shared with macOS. Exports keep "
        + "only the resolution unless you choose to keep camera metadata, which carries the camera "
        + "model and ISO. AI tools, healing and stickers are not part of this host yet.";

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

    /// <summary>Glyph keys the shell references outside the tool rail and the bullets.</summary>
    public static readonly IReadOnlyList<string> ChromeIconKeys =
        new[]
        {
            ExportIcon, UndoIcon, RedoIcon, HelpIcon, ResetIcon, EmptyStateIcon,
            SmartIcon, AiIcon, StatusIdleIcon, StatusGoodIcon, StatusBadIcon,
            "chevron.down", "lock.shield",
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

    public sealed record StrengthRow(string Id, string Title, double Value, string Tint);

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

    /// <summary>What the surfaces say while they are switched off.</summary>
    public const string OwnerGatedReason = ToolRailCatalog.AiOwnerGated;
}
