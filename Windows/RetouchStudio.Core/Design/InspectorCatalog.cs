namespace RetouchStudio.Core.Design;

/// <summary>What a row in the inspector is, which decides the chrome around it.</summary>
public enum InspectorRowKind
{
    /// <summary>Label, slider, tabular value, reset affordance - the standard row.</summary>
    Slider,

    /// <summary>A colour well with its own label, as the lens row is.</summary>
    ColorWell,

    /// <summary>A read-out the host computes, like the histogram.</summary>
    Readout,

    /// <summary>A sentence of scope, never a control.</summary>
    Note,
}

/// <summary>
/// One row of the inspector.
/// </summary>
/// <param name="Id">macOS property name, so a later slice can bind it to an engine.</param>
/// <param name="Title">The display label, exactly as <c>Localization</c> spells it.</param>
/// <param name="Minimum">Lower bound from the Swift <c>ParameterRow</c> call site.</param>
/// <param name="Maximum">Upper bound from the same call site.</param>
/// <param name="Neutral">
/// The value the row sits at when nothing is applied. A bipolar row's neutral is zero in
/// the middle of the track; a one-sided row's neutral is its minimum.
/// </param>
/// <param name="Kind">Row chrome; only <see cref="InspectorRowKind.Slider"/> needs a range.</param>
/// <param name="WiredKey">
/// Non-null when this host has a live property behind the row - the key of the
/// <c>AdjustmentItem</c> it writes - which is what makes it editable rather than a display.
/// </param>
/// <param name="UnavailableReason">Why a row is read-only, shown rather than guessed at.</param>
public sealed record InspectorRow(
    string Id,
    string Title,
    double Minimum = 0,
    double Maximum = 100,
    double Neutral = 0,
    InspectorRowKind Kind = InspectorRowKind.Slider,
    string? WiredKey = null,
    string? UnavailableReason = null)
{
    public bool IsWired => WiredKey is not null;

    /// <summary>True when the track runs from negative to positive through a middle zero.</summary>
    public bool IsBipolar => Minimum < 0;
}

/// <summary>
/// One section of the inspector accordion.
/// </summary>
/// <param name="Id">macOS <c>Panel</c> raw value, or a windows-only id.</param>
/// <param name="AutomationId">
/// The identity the acceptance checks read. The three S1 sections keep their existing
/// ids so the workspace navigation contract does not move.
/// </param>
/// <param name="Title">Section title from <c>Localization.panelTitle</c>.</param>
/// <param name="Hint">One-line tooltip, from the tool subtitle it drives.</param>
/// <param name="Tool">The tool whose pill selects this section.</param>
/// <param name="Rows">Rows in source order.</param>
/// <param name="Note">Scope sentence below the rows, if the macOS panel shows one.</param>
/// <param name="UnavailableReason">
/// Null when the rows are live. A section with no engine on this host is still listed -
/// the accordion is the feature map - but it opens read-only and says so.
/// </param>
public sealed record InspectorSection(
    string Id,
    string AutomationId,
    string Title,
    string Hint,
    string? Tool,
    IReadOnlyList<InspectorRow> Rows,
    string? Note = null,
    string? UnavailableReason = null)
{
    public bool IsWiredOnWindows => UnavailableReason is null;

    public bool HasPresets { get; init; }

    /// <summary>
    /// True when this section's body is a control the host already has rather than a
    /// list of catalogue rows. The two Windows sections are like this: crop and export
    /// have real interaction on this host and no macOS inspector equivalent, so their
    /// markup is their own and the catalogues only name and order them.
    /// </summary>
    public bool HasHostBody { get; init; }
}

/// <summary>
/// The inspector of the reference shell: eleven sections in <c>InspectorView.Panel</c>
/// order, every row with the label and range its Swift call site gives it, and the two
/// Windows sections that carry features this host has and the macOS inspector does not.
///
/// This is the single source for the accordion. The view builds itself from here, and
/// the checks read the same list, so the section order, the slider names and the ranges
/// cannot drift from the macOS source without a check failing.
/// </summary>
public static class InspectorCatalog
{
    /// <summary>Range the macOS source uses when a <c>ParameterRow</c> names none.</summary>
    public const double BipolarMin = -100;
    public const double BipolarMax = 100;

    public const string SkinSection = "inspector.skin";
    public const string ShapeSection = "inspector.shape";
    public const string EyesSection = "inspector.eyes";
    public const string MakeupSection = "inspector.makeup";
    public const string LooksSection = "inspector.looks";
    public const string BodySection = "inspector.body";
    public const string BackgroundSection = "inspector.background";
    public const string ArtSection = "inspector.art";
    public const string AnalysisSection = "inspector.analysis";
    public const string PresetsSection = "inspector.presets";
    public const string ToneSection = "inspector.tone";
    public const string CropSection = "inspector.crop";
    public const string ExportSection = "inspector.export";

    /// <summary>
    /// A section or row that only displays: the engine exists on macOS, not here. Kept as one
    /// sentence per section so the shell never shows a control that does nothing.
    ///
    /// The sentence is deliberately plain - "the Mac version", not "the macOS host" or a parity row
    /// - because it is read off the screen by a person deciding what they can do here. The matrix
    /// citation lives in <c>ToolRailEntry.ParityRow</c> and in the evidence file.
    /// </summary>
    private static string Unavailable(string feature) =>
        $"{feature} happens on the Mac version: this version shows the value, but cannot "
        + "change it yet.";

    private static InspectorRow Slider(string id, string title, double min, double max,
                                      double neutral = 0, string? wired = null,
                                      string? reason = null) =>
        new(id, title, min, max, neutral, InspectorRowKind.Slider, wired, reason);

    private static InspectorRow[] SkinRows =
    {
        Slider("skinSmoothing", "Skin Smoothing", 0, 100),
        Slider("texturePreserve", "Texture Preserve", 0, 100),
        Slider("blemishRemoval", "Blemish Removal", 0, 100),
        Slider("wrinkleReduction", "Wrinkle Reduction", 0, 100),
        Slider("skinTone", "Even Skin Tone", 0, 100),
        Slider("darkCircles", "Dark Circles", 0, 100),
        Slider("skinBrightness", "Skin Brightness", 0, 100),
        // The reference passes no range here, so this is the default bipolar range and
        // the handle sits mid-track on an untouched photo.
        Slider("skinFinish", "Skin Finish", BipolarMin, BipolarMax, 0),
        Slider("shine", "Shine Control", 0, 100),
    };

    private static InspectorRow[] ShapeRows =
    {
        Slider("eyeSize", "Eye Size", BipolarMin, BipolarMax, 0),
        Slider("noseSize", "Nose Width", BipolarMin, BipolarMax, 0),
        Slider("noseTip", "Nose Tip", BipolarMin, BipolarMax, 0),
        Slider("lipSize", "Lip Size", BipolarMin, BipolarMax, 0),
        Slider("cheekSize", "Cheeks", BipolarMin, BipolarMax, 0),
        Slider("jawWidth", "Jawline", BipolarMin, BipolarMax, 0),
        Slider("chinLength", "Chin", BipolarMin, BipolarMax, 0),
        Slider("faceWidth", "Face Width", BipolarMin, BipolarMax, 0),
        Slider("faceLength", "Face Length", BipolarMin, BipolarMax, 0),
    };

    private static InspectorRow[] EyesRows =
    {
        Slider("teethWhitening", "Teeth Whitening", 0, 100),
        // The reference label is "Eye Brightness"; the id is the Swift property name.
        Slider("eyeBrightness", "Eye Brightness", 0, 100),
        Slider("eyeSharpen", "Eye Sharpen", 0, 100),
        Slider("irisEnhance", "Iris Detail", 0, 100),
        Slider("lashDarken", "Lash Depth", 0, 100),
        Slider("teethAlign", "Teeth Alignment", 0, 100),
        new("lensColor", "Lens Color", Kind: InspectorRowKind.ColorWell,
            UnavailableReason: Unavailable("Contact-lens tinting")),
        Slider("lensTint", "Contact Lens", 0, 100),
    };

    private static InspectorRow[] MakeupRows =
    {
        Slider("hue", "Hue", 0, 360),
        Slider("saturation", "Saturation", 0, 100),
        Slider("opacity", "Opacity", 0, 100),
        Slider("lipGloss", "Lip Gloss", 0, 100),
        Slider("hairShine", "Hair Shine", 0, 100),
        Slider("hairVolume", "Hair Volume", 0, 100),
    };

    private static InspectorRow[] ColorRows =
    {
        Slider("exposure", "Exposure", BipolarMin, BipolarMax, 0, wired: "exposure"),
        Slider("contrast", "Contrast", BipolarMin, BipolarMax, 0, wired: "contrast"),
        Slider("blacks", "Blacks", BipolarMin, BipolarMax, 0, wired: "blacks"),
        Slider("whites", "Whites", BipolarMin, BipolarMax, 0, wired: "whites"),
        Slider("saturation", "Saturation", BipolarMin, BipolarMax, 0, wired: "saturation"),
        Slider("vibrance", "Vibrance", BipolarMin, BipolarMax, 0, wired: "vibrance"),
        Slider("warmth", "Warmth", BipolarMin, BipolarMax, 0, wired: "warmth"),
        Slider("clarity", "Clarity", BipolarMin, BipolarMax, 0, wired: "clarity"),
        Slider("splitTone", "Split Tone", BipolarMin, BipolarMax, 0,
               reason: ToolRailCatalog.NoSplitTone),
        Slider("vignette", "Vignette", 0, 100, 0, wired: "vignette"),
        new("histogram", "Histogram", Kind: InspectorRowKind.Readout, WiredKey: "histogram"),
        new("colorScope", "The curve editor and HSL tools live in this panel on the Mac version "
            + "and are not in this one yet.", Kind: InspectorRowKind.Note),
    };

    private static InspectorRow[] LooksRows =
    {
        Slider("lookStrength", "Strength", 0, 100),
        Slider("grain", "Grain", 0, 100),
    };

    private static InspectorRow[] BodyRows =
    {
        Slider("bodySmoothing", "Body Smoothing", 0, 100),
        Slider("bodyBrightness", "Body Brightness", BipolarMin, BipolarMax, 0),
        Slider("bodySlim", "Body Slim", BipolarMin, BipolarMax, 0),
        Slider("bodyWaist", "Waist", BipolarMin, BipolarMax, 0),
        Slider("bodyArms", "Arms", BipolarMin, BipolarMax, 0),
        Slider("bodyLegs", "Legs", BipolarMin, BipolarMax, 0),
    };

    private static InspectorRow[] BackgroundRows =
    {
        Slider("backgroundBlur", "Background Blur", 0, 100),
        Slider("backgroundTone", "Background Tone", BipolarMin, BipolarMax, 0),
        Slider("backgroundSaturation", "Background Saturation", BipolarMin, BipolarMax, 0),
        Slider("backgroundFill", "Background Fill", 0, 100),
        Slider("backdropStrength", "Backdrop Strength", 0, 100),
    };

    private static InspectorRow[] ArtRows =
    {
        Slider("artSize", "Size", 2, 60, 0),
        Slider("artRotation", "Rotation", -180, 180, 0),
        Slider("opacity", "Opacity", 0, 100),
    };

    private static InspectorRow[] AnalysisRows =
    {
        Slider("analysisWeight", "Line weight", 60, 240, 0),
        Slider("analysisStrength", "Line strength", 5, 100, 0),
    };

    private static readonly InspectorSection[] All =
    {
        new("presets", PresetsSection, "Presets",
            "Starting points for skin, shape and color", null,
            Array.Empty<InspectorRow>(),
            ToolRailCatalog.NoPresets)
        {
            HasPresets = true,
        },
        new("skin", SkinSection, "Skin", "Texture, tone and blemishes", "skin",
            SkinRows, Unavailable("Skin retouching")),
        new("shape", ShapeSection, "Shape", "Shape facial features", "reshape",
            ShapeRows, "Shapes facial features only. " + Unavailable("Reshaping")),
        new("eyes", EyesSection, "Eyes & Teeth", "Whiten teeth and brighten eyes", "detail",
            EyesRows, Unavailable("Eye and teeth detail")),
        new("makeup", MakeupSection, "Makeup", "Lips, cheeks and brows", "makeup",
            MakeupRows, Unavailable("Makeup")),
        new("color", ToneSection, "Color & Light", "Exposure, color and light", "color",
            ColorRows),
        new("looks", LooksSection, "Looks", "Film grades and grain", "look",
            LooksRows, Unavailable("Film looks")),
        new("body", BodySection, "Body", "Smooth, tone and slim the figure", "body",
            BodyRows, Unavailable("Body reshaping")),
        new("background", BackgroundSection, "Background",
            "Blur and grade what is behind the subject", "background",
            BackgroundRows, Unavailable("Background separation")),
        new("art", ArtSection, "Stickers", "Place stickers and art on the photo", "art",
            ArtRows, Unavailable("Stickers")),
        new("analysis", AnalysisSection, "Face Analysis",
            "Landmarks, shapes and leader lines — no text", "analysis",
            AnalysisRows, Unavailable("Face analysis")),

        // Beyond the macOS list: this host has a crop interaction and an export panel
        // that the macOS inspector does not carry, and the S1 navigation contract names
        // both sections. They come last so the reference order reads first. Their bodies
        // are the host's own controls, kept exactly as S1 shipped them.
        new("crop", CropSection, "Crop & Orientation", "Reframe the photo", "crop",
            Array.Empty<InspectorRow>())
        {
            HasHostBody = true,
        },
        new("export", ExportSection, "Export & Batch",
            "Format, long edge, quality and metadata", null,
            Array.Empty<InspectorRow>())
        {
            HasHostBody = true,
        },
    };

    /// <summary>Sections in accordion order.</summary>
    public static IReadOnlyList<InspectorSection> Sections => All;

    /// <summary>The eleven sections the reference inspector has, in source order.</summary>
    public static IReadOnlyList<InspectorSection> AppleSections =>
        All.Take(11).ToArray();

    public static InspectorSection? Find(string? id) =>
        All.FirstOrDefault(section => string.Equals(section.Id, id, StringComparison.Ordinal));

    /// <summary>Every row title the accordion can display, for the label checks.</summary>
    public static IReadOnlyList<string> AllRowTitles =>
        All.SelectMany(section => section.Rows).Select(row => row.Title).ToArray();

    /// <summary>
    /// The section the given tool opens, or null when the tool has no inspector panel -
    /// healing works on the canvas, so macOS gives it no panel.
    /// </summary>
    public static InspectorSection? ForTool(string? toolId) =>
        toolId is null ? null : All.FirstOrDefault(s => s.Tool == toolId);
}
