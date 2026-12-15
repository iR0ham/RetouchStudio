namespace RetouchStudio.Core.Design;

/// <summary>
/// The colour tokens of the macOS reference shell, written down as the hex strings
/// WPF needs.
///
/// Every value here is read off <c>Sources/RetouchStudio/Views/Theme.swift</c>: that
/// file builds its colours from RGB fractions, and the fraction has been converted
/// once, here, so the XAML and the checks agree on one number instead of each
/// inventing a near-match. Alpha is written into the ARGB hex (WPF has no separate
/// opacity channel on a frozen brush) and the percent it came from is kept beside it
/// because the checks assert both.
/// </summary>
public static class DesignColors
{
    /// <summary>Anything that must read as paper-white ink on a dark surface.</summary>
    public const string Bone = "#F6F6F6";

    /// <summary>The window behind everything (Theme.swift: <c>background</c>).</summary>
    public const string Background = "#1D1D1D";

    /// <summary>Card and bar fill (<c>panel</c>).</summary>
    public const string Panel = "#242424";

    /// <summary>Recessed fill: tracks, disabled buttons, wells (<c>inset</c>).</summary>
    public const string Inset = "#2E2E2E";

    /// <summary>Raised fill: hovered chips, pressed chrome (<c>raised</c>).</summary>
    public const string Raised = "#383838";

    public const string Text = "#F2F2F2";
    public const string Muted = "#A3A3A3";
    public const string Faint = "#969696";

    /// <summary>The chartreuse accent that carries every primary action.</summary>
    public const string Accent = "#DFF57A";
    public const string AccentBright = "#EFF9AE";
    public const string AccentDeep = "#A8D33C";
    /// <summary>Ink on the accent fill; a light accent needs a dark glyph.</summary>
    public const string AccentInk = "#1B2105";
    /// <summary>Accent at 13 percent, used behind an active bar button.</summary>
    public const string AccentSoft = "#21DFF57A";

    public const string Sky = "#8FC8F8";
    public const string SkyDeep = "#4A95E2";
    public const string SkyInk = "#061F32";
    public const string SkySoft = "#218FC8F8";

    public const string Positive = "#8BC9A8";
    public const string Warning = "#D9AD70";

    /// <summary>Canvas overlay tints for the eye and lip markers.</summary>
    public const string OverlayEye = "#90BED0";
    public const string OverlayLip = "#DA9894";

    /// <summary>Card hairline: bone at 8.5 percent, stroked 0.75 wide.</summary>
    public const string Stroke = "#16F6F6F6";

    /// <summary>Inner separator: bone at 7.5 percent, one pixel tall.</summary>
    public const string Hairline = "#13F6F6F6";

    /// <summary>Card hairline while the pointer is over the card: bone at 12 percent.</summary>
    public const string StrokeHover = "#1FF6F6F6";

    /// <summary>The slider groove: bone at 14 percent.</summary>
    public const string Track = "#24F6F6F6";

    /// <summary>The tick that marks zero on a bipolar slider: bone at 22 percent.</summary>
    public const string ZeroTick = "#38F6F6F6";

    /// <summary>Card drop shadow: black at 30 percent.</summary>
    public const string Shadow = "#4D000000";

    /// <summary>
    /// Alpha percentages the Swift source applies with <c>.opacity</c>, kept as names
    /// so a check can assert the layering rule rather than a hex string alone.
    /// </summary>
    public const double AlphaHairline = 0.075;
    public const double AlphaStroke = 0.085;
    public const double AlphaStrokeHover = 0.12;
    public const double AlphaSoftTint = 0.13;
    public const double AlphaTileTint = 0.14;
    public const double AlphaTrack = 0.14;
    public const double AlphaZeroTick = 0.22;
    public const double AlphaChipNeutral = 0.15;
    public const double AlphaFillLead = 0.72;
    public const double AlphaDisabledInk = 0.5;
    public const double AlphaShadow = 0.30;
}

/// <summary>
/// The flat surfaces as they actually land on screen in the owner's macOS capture.
/// </summary>
/// <remarks>
/// <see cref="DesignColors"/> is the conversion of <c>Theme.swift</c>; this class is the
/// median of a 5x5 sample on the reference screenshot, recorded by the visual verification
/// plan (§7.6) and the target spec §0. The two disagree only where SwiftUI composites a
/// translucent fill over the shell ground: a card is <c>panel</c> #242424 drawn over
/// #1D1D1D and samples at #202020, and the canvas is the inset tone sampled at #232323.
/// An opaque WPF surface has to be painted with the colour that results from that
/// compositing, because that is the colour a screenshot comparison reads; the source values
/// stay asserted through <see cref="DesignColors"/> so nobody mistakes the blend for intent.
/// </remarks>
public static class DesignSurfaces
{
    /// <summary>Window ground, sampled at the same value the theme's background is.</summary>
    public const string Shell = "#1D1D1D";

    /// <summary>The floating bar: card fill composited over the ground.</summary>
    public const string Bar = "#1D1D1D";

    /// <summary>Left and right card surfaces: panel composited over the ground.</summary>
    public const string Card = "#202020";

    /// <summary>The canvas surface inside its card.</summary>
    public const string Canvas = "#232323";

    /// <summary>The separator between the shell regions.</summary>
    public const string Separator = "#3A3A3A";

    /// <summary>
    /// A neutral scrim for overlays that sit on a photo. The S1 markup used #0B0D0F, which
    /// carries the same blue cast the palette had; black at a percentage is the neutral form.
    /// </summary>
    public const string Scrim = "#A6000000";
}

/// <summary>
/// The fixed sizes of the reference shell, from <c>Theme.Metrics</c> and the literal
/// frames in the view sources.
/// </summary>
public static class DesignMetrics
{
    /// <summary>Height of the floating top bar (Theme.swift <c>Metrics.bar</c>).</summary>
    public const double Bar = 52;

    /// <summary>Gap between the bar, the columns and the window edge (<c>gutter</c>).</summary>
    public const double Gutter = 14;

    /// <summary>Smaller gap above the bar (<c>topGutter</c>).</summary>
    public const double TopGutter = 8;

    public const double LeftPanel = 292;
    public const double RightPanel = 318;

    /// <summary>
    /// The size the reference window opens at - its <em>content</em> box, from
    /// <c>App.swift:207</c> (<c>.defaultSize(width: 1320, height: 860)</c>) on a scene styled
    /// <c>.windowStyle(.hiddenTitleBar)</c> with <c>.fullSizeContentView</c>
    /// (<c>App.swift:153-156, 205</c>), so the content fills the whole window and 1320x860 is both
    /// the content size and the captured image size (2658x1732 at 2.003 px/pt).
    /// </summary>
    public const double ContentWidth = 1320;
    public const double ContentHeight = 860;

    /// <summary>Inside padding of a card (<c>headerPadding</c>).</summary>
    public const double HeaderPadding = 16;

    /// <summary>Minimum shell size, from <c>EditorView.swift</c>.</summary>
    public const double MinWidth = 1120;
    public const double MinHeight = 700;

    /// <summary>A tool pill in the bar (<c>TopBar.swift:79</c>).</summary>
    public const double ToolPillWidth = 46;
    public const double ToolPillHeight = 34;

    /// <summary>Spacing inside the tool group (<c>TopBar.swift:52</c>).</summary>
    public const double ToolPillGap = 2;

    /// <summary>Icon size on a tool pill (<c>TopBar.swift:75</c>).</summary>
    public const double ToolPillIcon = 19;

    /// <summary>Bar action button, undo and redo and help (<c>TopBar.swift:132</c>).</summary>
    public const double BarButton = 32;
    public const double BarButtonIcon = 16;
    public const double BarButtonRadius = 9;

    /// <summary>Document name column (<c>TopBar.swift:108</c>).</summary>
    public const double DocumentMaxWidth = 190;

    /// <summary>Unsaved dot beside the document name (<c>TopBar.swift:112</c>).</summary>
    public const double UnsavedDot = 5;

    /// <summary>Export pill height (<c>TopBar.swift:156</c>) and its leading icon.</summary>
    public const double ExportPillHeight = 34;
    public const double ExportPillIcon = 14;

    /// <summary>Icon tile behind a card title (<c>Components.swift</c> CardHeader).</summary>
    public const double CardTile = 28;
    public const double CardTileIcon = 15;
    public const double CardTileRadius = 8;

    /// <summary>Slider geometry (<c>Components.swift</c> BipolarSlider).</summary>
    public const double SliderKnob = 12;
    public const double SliderTrack = 4;
    public const double SliderHoverHalo = 22;

    /// <summary>Heights of the button grammar (<c>Components.swift</c>).</summary>
    public const double FilledButtonHeight = 38;
    public const double AccentButtonHeight = 34;
    public const double SecondaryButtonHeight = 34;
    public const double ChipHeight = 28;
    public const double StatusChipIcon = 12;

    /// <summary>Empty-state canvas mark (<c>CompareCanvas.swift:715</c>).</summary>
    public const double EmptyStateIcon = 54;
    public const double FeatureBulletIcon = 14;
    public const double FeatureBulletColumn = 16;
    public const double OpenImagePillHeight = 32;
    public const double OpenImagePillRadius = 8;
}

/// <summary>Corner radii, from <c>Theme.Radius</c> and the literal radii in the views.</summary>
public static class DesignRadii
{
    public const double Card = 18;
    public const double Control = 12;
    public const double Chip = 10;
    public const double Canvas = 16;
    public const double Pill = 999;
    public const double PresetTile = 7;

    /// <summary>The hairline stroke weight that makes a card read as a card.</summary>
    public const double CardStroke = 0.75;

    /// <summary>Card shadow, from <c>Theme.CardBackground</c>.</summary>
    public const double CardShadowRadius = 10;
    public const double CardShadowOffsetY = 4;
}

/// <summary>
/// The type scale. Sizes and weights are the macOS ones; the family is the closest
/// Windows has, because the reference uses the Vazir faces.
/// </summary>
public static class DesignType
{
    /// <summary>
    /// The faces the reference design ships with. Neither is a Windows system font,
    /// so the list is a preference order and the shell must not assume the first one
    /// resolved; the checks assert the order, not the availability.
    /// </summary>
    public static readonly IReadOnlyList<string> PreferredFamilies =
        new[] { "Vazirmatn", "Vazir", "Segoe UI Variable Text", "Segoe UI" };

    /// <summary>Fallback list in WPF syntax, for the XAML to bind to.</summary>
    public static string FamilyList => string.Join(",", PreferredFamilies);

    /// <summary>
    /// Tabular figures: the reference asks for monospaced digits on every read-out so
    /// a value does not jitter as it changes. Segoe UI carries the OpenType feature,
    /// and the shell sets it through Typography.NumeralAlignment.
    /// </summary>
    public const bool TabularValues = true;

    public const double PanelTitle = 15;
    public const double CardTitle = 14.5;
    public const double SectionHeader = 10.5;
    public const double Label = 12;
    public const double Caption = 11;
    public const double Value = 11;
    public const double Button = 12.5;
    public const double DocumentName = 11.5;
    public const double EmptyTitle = 17;
    public const double EmptySubtitle = 11.5;
    public const double ChipFont = 11;

    /// <summary>Letter spacing on an uppercase section header (Swift <c>kerning</c>).</summary>
    public const double SectionTracking = 0.6;

    /// <summary>Minimum width of a value read-out, so the column does not shift.</summary>
    public const double ValueMinWidth = 26;

    public const double WeightRegular = 400;
    public const double WeightMedium = 500;
    public const double WeightSemibold = 600;
}

/// <summary>
/// Motion constants. A Windows build cannot reuse SwiftUI springs, so the duration
/// and the damping are recorded as the intent and mapped onto a WPF easing curve by
/// the shell; the checks read the numbers, not the curve.
/// </summary>
public static class DesignMotion
{
    public const double SnappySeconds = 0.24;
    public const double SnappyDamping = 0.78;
    public const double SmoothSeconds = 0.40;
    public const double SmoothDamping = 0.86;
    public const double SwellSeconds = 0.52;
    public const double SwellDamping = 0.92;
    public const double PressSeconds = 0.20;
    public const double PressDamping = 0.62;

    /// <summary>How far a pressed control dips (PressableButtonStyle defaults).</summary>
    public const double PressDip = 0.965;
    public const double ToolPillDip = 0.93;
    public const double BarButtonDip = 0.90;
    public const double ExportDip = 0.95;
    public const double PressOpacity = 0.88;
}
