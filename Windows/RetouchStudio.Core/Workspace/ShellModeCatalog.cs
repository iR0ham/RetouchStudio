namespace RetouchStudio.Core.Workspace;

/// <summary>
/// One entry in the left rail. A rail entry is a destination, not a feature
/// claim: <see cref="TargetSection"/> names the inspector area the entry brings
/// into view, and a Toggle entry acts on the canvas instead of scrolling.
/// </summary>
public sealed record ShellMode
{
    public required string Id { get; init; }

    /// <summary>The label in the rail. Kept short so the rail needs no icon set.</summary>
    public required string Title { get; init; }

    /// <summary>What a person is told the entry does.</summary>
    public required string Description { get; init; }

    /// <summary>AutomationId of the inspector section this entry navigates to.</summary>
    public string? TargetSection { get; init; }

    /// <summary>True for an entry that switches a canvas state on and off.</summary>
    public bool IsToggle { get; init; }

    /// <summary>Flags the editor must have for the entry to be enabled.</summary>
    public EditorFlags Required { get; init; } = EditorFlags.None;

    /// <summary>
    /// Non-null for a mode this version cannot back yet. The rail never shows such an entry - see
    /// <see cref="ShellModeCatalog.VisibleModes"/> - and the reason is recorded so a later slice can
    /// turn it on deliberately.
    /// </summary>
    public string? UnavailableReason { get; init; }

    /// <summary>
    /// The parity matrix row that tracks the missing feature, held apart from
    /// <see cref="UnavailableReason"/> the same way the tool rail and the menu hold theirs: the reason
    /// is a sentence, this is a citation. See <c>ToolRailEntry.ParityRow</c>.
    /// </summary>
    public string? ParityRow { get; init; }

    public bool IsVisibleOnWindows => UnavailableReason is null;

    /// <summary>The macOS <c>ToolMode</c> this entry corresponds to, if any.</summary>
    public string? AppleMode { get; init; }
}

/// <summary>
/// The workspace navigation rail.
///
/// macOS has twelve tool modes (<c>ToolMode.swift</c>, keys 1 through <c>=</c>).
/// The parity matrix says the Windows rail exposes "modes that exist on Windows
/// first" (row M04), so this catalog lists the whole macOS set with what backs it
/// here: the four entries whose features are already in the inspector are
/// visible, and the eight whose features are absent are recorded as deferred
/// rather than rendered as buttons that do nothing. A rail entry that opened an
/// empty panel would be the dead control the acceptance rule forbids.
///
/// Keeping the list here means the rail in XAML is generated from the same
/// catalogue the tests read, so adding a mode is one entry plus its handler.
/// </summary>
public static class ShellModeCatalog
{
    public const string SectionTone = "inspector.tone";
    public const string SectionCrop = "inspector.crop";
    public const string SectionExport = "inspector.export";

    /// <summary>
    /// Why a deferred entry is not on the rail, in the words a person would read if the entry were ever
    /// shown. The matrix row that tracks the feature lives in <see cref="ShellMode.ParityRow"/>, not in
    /// this sentence: an internal row id printed inside a user-facing string is what the second window
    /// found in a tooltip, and it tells the reader nothing they can act on.
    /// </summary>
    private static string NotInThisVersion(string feature) =>
        $"{feature} is not in this version yet.";

    private static readonly ShellMode[] All =
    {
        new()
        {
            Id = "tone", Title = "Light & Color", AppleMode = "color",
            // The panel shows ten sliders and a histogram, of which nine write the exported photo;
            // counting them in the tooltip was a claim the screenshot could contradict, so the
            // sentence says what the section is for instead.
            Description = "The colour and light sliders that change the exported photo, and the histogram",
            TargetSection = SectionTone, Required = EditorFlags.HasDocument,
        },
        new()
        {
            Id = "crop", Title = "Crop & Orientation", AppleMode = "crop",
            Description = "Straighten, aspect presets and the interactive crop frame",
            TargetSection = SectionCrop, Required = EditorFlags.HasDocument,
        },
        new()
        {
            Id = "compare", Title = "Compare",
            Description = "Show the untouched photo left of the split",
            IsToggle = true, Required = EditorFlags.HasDocument,
        },
        new()
        {
            Id = "export", Title = "Export & Batch",
            Description = "Format, long edge, quality and metadata for one photo or a folder",
            TargetSection = SectionExport, Required = EditorFlags.HasDocument,
        },

        // Every remaining macOS mode, recorded so the rail can grow without
        // anyone having to re-read the Swift source. None of these is rendered.
        new() { Id = "skin", Title = "Skin", AppleMode = "skin",
                Description = "Smoothing and retouch strength", UnavailableReason = NotInThisVersion("Skin smoothing"), ParityRow = "M21" },
        new() { Id = "heal", Title = "Heal", AppleMode = "heal",
                Description = "Spot removal and patch healing", UnavailableReason = NotInThisVersion("Spot healing"), ParityRow = "M22" },
        new() { Id = "reshape", Title = "Reshape", AppleMode = "reshape",
                Description = "Liquify-style reshaping", UnavailableReason = NotInThisVersion("Reshaping"), ParityRow = "M23" },
        new() { Id = "detail", Title = "Detail", AppleMode = "detail",
                Description = "Clarity, texture and sharpening", UnavailableReason = NotInThisVersion("Detail work on eyes and teeth"), ParityRow = "M24" },
        new() { Id = "makeup", Title = "Makeup", AppleMode = "makeup",
                Description = "Face-aware makeup", UnavailableReason = NotInThisVersion("Makeup"), ParityRow = "M25" },
        new() { Id = "look", Title = "Looks", AppleMode = "look",
                Description = "Saved look presets", UnavailableReason = NotInThisVersion("Saved looks"), ParityRow = "M26" },
        new() { Id = "body", Title = "Body", AppleMode = "body",
                Description = "Body reshaping", UnavailableReason = NotInThisVersion("Body reshaping"), ParityRow = "M27" },
        new() { Id = "background", Title = "Background", AppleMode = "background",
                Description = "Background separation", UnavailableReason = NotInThisVersion("Background separation"), ParityRow = "M28" },
        new() { Id = "art", Title = "Art", AppleMode = "art",
                Description = "Painting and sticker tools", UnavailableReason = NotInThisVersion("Stickers and art"), ParityRow = "M29" },
        new() { Id = "analysis", Title = "Analysis", AppleMode = "analysis",
                Description = "Image analysis read-outs", UnavailableReason = NotInThisVersion("Face analysis"), ParityRow = "M31/M32" },
    };

    /// <summary>Everything catalogued, visible and deferred, in rail order.</summary>
    public static IReadOnlyList<ShellMode> Modes => All;

    /// <summary>What the rail renders: only entries this host can back.</summary>
    public static IReadOnlyList<ShellMode> VisibleModes() =>
        All.Where(mode => mode.IsVisibleOnWindows).ToArray();

    /// <summary>What the rail must not render, with the parity row that explains it.</summary>
    public static IReadOnlyList<ShellMode> DeferredModes() =>
        All.Where(mode => !mode.IsVisibleOnWindows).ToArray();

    public static ShellMode? Find(string id) =>
        All.FirstOrDefault(mode => string.Equals(mode.Id, id, StringComparison.Ordinal));

    /// <summary>
    /// Whether a rail entry is enabled for the current editor state. A toggle
    /// entry is enabled while its feature is reachable; a navigation entry needs
    /// the inspector section it names, which means a document must be open.
    /// </summary>
    public static bool IsEnabled(ShellMode mode, EditorFlags state) =>
        mode.IsVisibleOnWindows && (mode.Required & ~state) == EditorFlags.None;
}
