using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using RetouchStudio.App.Workspace;
using RetouchStudio.Core.Design;

namespace RetouchStudio.App.Design;

/// <summary>
/// Draws one glyph from <see cref="GlyphCatalog"/> as a vector mark.
///
/// This is the Windows equivalent of the reference app's <c>Icon</c> view: a square of
/// the requested size, the glyph stroked on the 24-unit grid with the shared weight rule,
/// round caps and joins, and the filled parts laid under the line work. No text is
/// involved, so a glyph cannot shift with the font or the locale.
/// </summary>
public sealed class Glyph : FrameworkElement
{
    /// <summary>
    /// The glyph key. Called <c>Icon</c> rather than <c>Name</c> because FrameworkElement
    /// already owns a Name property for namescope registration, and a mark whose key is
    /// also its XAML name would make the two disagree about what a setter means.
    /// </summary>
    public static readonly DependencyProperty IconProperty =
        DependencyProperty.Register(nameof(Icon), typeof(string), typeof(Glyph),
            new FrameworkPropertyMetadata(string.Empty,
                FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SizeProperty =
        DependencyProperty.Register(nameof(Size), typeof(double), typeof(Glyph),
            new FrameworkPropertyMetadata(15.0,
                FrameworkPropertyMetadataOptions.AffectsMeasure
                | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty EmphasisedProperty =
        DependencyProperty.Register(nameof(Emphasised), typeof(bool), typeof(Glyph),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Ink of the mark. Inherits so a card can set one colour for its icons.</summary>
    public static readonly DependencyProperty InkProperty =
        DependencyProperty.Register(nameof(Ink), typeof(Brush), typeof(Glyph),
            new FrameworkPropertyMetadata(ShellTheme.Text,
                FrameworkPropertyMetadataOptions.AffectsRender
                | FrameworkPropertyMetadataOptions.Inherits));

    public string Icon
    {
        get => (string)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public bool Emphasised
    {
        get => (bool)GetValue(EmphasisedProperty);
        set => SetValue(EmphasisedProperty, value);
    }

    public Brush Ink
    {
        get => (Brush)GetValue(InkProperty);
        set => SetValue(InkProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    protected override void OnRender(DrawingContext drawingContext)
    {
        var art = GlyphCatalog.Build(Icon, Size);
        if (art is null)
        {
            // A name with no drawing is a defect, not a reason to fall back to a
            // character. Draw an obvious empty frame so the gap is visible on screen and
            // in a screenshot instead of being filled with a letter nobody asked for.
            var inset = Size * 0.18;
            drawingContext.DrawRoundedRectangle(Brushes.Transparent,
                new Pen(ShellTheme.Faint, 1) { DashStyle = DashStyles.Dash },
                new Rect(inset, inset, Size - inset * 2, Size - inset * 2), 2, 2);
            return;
        }

        var weight = GlyphCatalog.StrokeWeight(Size, Emphasised);
        var pen = new Pen(Ink, weight)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        pen.Freeze();

        if (art.Value.Fill is { } fill)
        {
            drawingContext.DrawGeometry(Ink, null, fill);
        }

        drawingContext.DrawGeometry(null, pen, art.Value.Stroke);
    }
}

/// <summary>
/// Frozen brushes for the reference palette, created from the same hex strings the Core
/// catalogue publishes. XAML uses the resource keys in <c>Themes/Shell.xaml</c>, which
/// carry the identical values; this class exists so code-behind and the checks can ask for
/// a token by name rather than repeating a literal.
/// </summary>
public static class ShellTheme
{
    private static Brush Make(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    public static readonly Brush Bone = Make(DesignColors.Bone);
    public static readonly Brush Background = Make(DesignColors.Background);
    public static readonly Brush Panel = Make(DesignColors.Panel);
    public static readonly Brush Inset = Make(DesignColors.Inset);
    public static readonly Brush Raised = Make(DesignColors.Raised);
    public static readonly Brush Text = Make(DesignColors.Text);
    public static readonly Brush Muted = Make(DesignColors.Muted);
    public static readonly Brush Faint = Make(DesignColors.Faint);
    public static readonly Brush Accent = Make(DesignColors.Accent);
    public static readonly Brush AccentBright = Make(DesignColors.AccentBright);
    public static readonly Brush AccentInk = Make(DesignColors.AccentInk);
    public static readonly Brush AccentSoft = Make(DesignColors.AccentSoft);
    public static readonly Brush Sky = Make(DesignColors.Sky);
    public static readonly Brush SkyInk = Make(DesignColors.SkyInk);
    public static readonly Brush SkySoft = Make(DesignColors.SkySoft);
    public static readonly Brush Positive = Make(DesignColors.Positive);
    public static readonly Brush Warning = Make(DesignColors.Warning);
    public static readonly Brush Stroke = Make(DesignColors.Stroke);

    /// <summary>The card border at its hovered weight, which the reference lifts on pointer-over.</summary>
    public static readonly Brush StrokeHover = Make(DesignColors.StrokeHover);
    public static readonly Brush Hairline = Make(DesignColors.Hairline);
    public static readonly Brush Track = Make(DesignColors.Track);
    public static readonly Brush ZeroTick = Make(DesignColors.ZeroTick);

    /// <summary>The window colour, which an active tool pill uses as its ink.</summary>
    public static readonly Brush Window = Make(DesignColors.Background);

    /// <summary>Semi-transparent fills that need their own key rather than an opacity.</summary>
    public static readonly Brush WindowBackground = Make("#FF1D1D1D");
    public static readonly Brush BarBackground = Make("#F2242424");
    public static readonly Brush AccentFill = Make("#B8DFF57A");
    public static readonly Brush SkyFill = Make("#B88FC8F8");
    public static readonly Brush Bullet = Make("#DFF6F6F6");
    public static readonly Brush EyeOverlay = Make(DesignColors.OverlayEye);
    public static readonly Brush LipOverlay = Make(DesignColors.OverlayLip);

    /// <summary>
    /// The flat surfaces as the reference screenshot measures them. A check asserts both
    /// families: the Theme.swift constants in <see cref="DesignColors"/> and these blended
    /// results, so the two cannot drift apart without a failing line.
    /// </summary>
    public static readonly Brush ShellSurface = Make(DesignSurfaces.Shell);
    public static readonly Brush BarSurface = Make(DesignSurfaces.Bar);
    public static readonly Brush CardSurface = Make(DesignSurfaces.Card);
    public static readonly Brush CanvasSurface = Make(DesignSurfaces.Canvas);
    public static readonly Brush Separator = Make(DesignSurfaces.Separator);
    public static readonly Brush Scrim = Make(DesignSurfaces.Scrim);

    /// <summary>Every token by name, so a check can prove the layer is complete.</summary>
    public static IReadOnlyDictionary<string, Brush> Tokens { get; } =
        new Dictionary<string, Brush>(StringComparer.Ordinal)
        {
            ["bone"] = Bone, ["background"] = Background, ["panel"] = Panel,
            ["inset"] = Inset, ["raised"] = Raised, ["text"] = Text, ["muted"] = Muted,
            ["faint"] = Faint, ["accent"] = Accent, ["accentBright"] = AccentBright,
            ["accentInk"] = AccentInk, ["accentSoft"] = AccentSoft, ["sky"] = Sky,
            ["skyInk"] = SkyInk, ["skySoft"] = SkySoft, ["positive"] = Positive,
            ["warning"] = Warning, ["stroke"] = Stroke, ["strokeHover"] = StrokeHover,
            ["hairline"] = Hairline,
            ["track"] = Track, ["zeroTick"] = ZeroTick,
            ["window"] = Window, ["accentFill"] = AccentFill, ["skyFill"] = SkyFill,
            ["bullet"] = Bullet, ["eyeOverlay"] = EyeOverlay, ["lipOverlay"] = LipOverlay,
            ["shellSurface"] = ShellSurface, ["barSurface"] = BarSurface,
            ["cardSurface"] = CardSurface, ["canvasSurface"] = CanvasSurface,
            ["separator"] = Separator, ["scrim"] = Scrim,
        };
}

/// <summary>
/// Places the filled part of a slider track and its knob.
///
/// The reference slider fills from the row's neutral value to the current one, which is
/// why a bipolar row grows outward from the middle and a one-sided row from the left.
/// Doing that in a template needs the pixel width of the groove, so the converter reads
/// the control's own width instead of having the layout arithmetic written twice.
/// </summary>
public sealed class SliderGeometryConverter : IMultiValueConverter
{
    /// <summary>
    /// Parameter picks the output: <c>fill</c> is the margin-and-width pair of the painted
    /// part, <c>knob</c> the left margin of the handle, <c>zero</c> the left offset of the
    /// neutral tick.
    /// </summary>
    public object Convert(object[] values, Type targetType, object parameter,
        CultureInfo culture)
    {
        var kind = parameter as string ?? "fill";
        if (values.Length < 4 || values[0] is not double width || values[1] is not double min
            || values[2] is not double max || values[3] is not double value)
        {
            return new Thickness(0, 0, 0, 0);
        }

        var span = Math.Max(max - min, 1e-6);
        var neutral = values.Length > 4 ? AsNeutral(values[4]) ?? 0.0 : 0.0;
        var knob = DesignMetrics.SliderKnob;
        // The knob centre travels the groove minus its own width, so a handle at either
        // end stays inside the card rather than being clipped. Both the handle and the
        // neutral tick are clamped into that travel, which is what keeps a host row whose
        // range does not include zero - export quality starts at 0.4 - inside the groove.
        var travel = Math.Max(width - knob, 1.0);
        var first = knob / 2;
        var last = travel + knob / 2;
        var at = Math.Clamp((value - min) / span * travel + first, first, last);
        var home = Math.Clamp((neutral - min) / span * travel + first, first, last);

        return kind switch
        {
            "knob" => new Thickness(Math.Round(at - knob / 2, 2), 0, 0, 0),
            "zero" => new Thickness(Math.Round(home, 2), 0, 0, 0),
            _ => new Thickness(Math.Round(Math.Min(at, home), 2), 0,
                Math.Round(Math.Max(last - Math.Max(at, home), 0), 2), 0),
        };
    }

    /// <summary>
    /// Reads the neutral value a caller passed. A markup-written neutral arrives as a string,
    /// because Slider.Tag is typed object and XAML does not convert for an object property -
    /// reading only a boxed double would place every host row's neutral at zero, which for a
    /// range that starts at 0.4 is off the groove. The name says what it returns; a value that
    /// is not a number returns null and the caller keeps its own default.
    /// </summary>
    private static double? AsNeutral(object? value) => value switch
    {
        double d => d,
        string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture,
            out var parsed) => parsed,
        int i => i,
        _ => null,
    };

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter,
        CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// Maps the shell's boolean states onto the things a template needs: an ink colour that
/// flips with selection, a visibility that flips with emptiness.
/// </summary>
public sealed class ShellStateConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter,
        CultureInfo culture)
    {
        var flag = value is bool b && b;
        var invert = (parameter as string)?.StartsWith("!", StringComparison.Ordinal) == true;
        if (invert)
        {
            flag = !flag;
        }

        if (targetType == typeof(Visibility))
        {
            return flag ? Visibility.Visible : Visibility.Collapsed;
        }

        if (targetType == typeof(Brush))
        {
            // The rule from TopBar.swift:76 - an active tool takes the window's own
            // background as its ink, an inactive one the faint tone.
            return flag ? ShellTheme.Background : ShellTheme.Faint;
        }

        return flag;
    }

    public object ConvertBack(object value, Type targetType, object parameter,
        CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// The stage-width gate on the status pill's second half. The reference appends the image
/// dimensions only while the stage is wide enough to carry them without crowding the dock
/// (<c>CompareCanvas.swift:490</c>: <c>model.canvasSize.width &gt; 980</c>), so on a narrow
/// canvas the pill is the status sentence alone and cannot reach the zoom cluster. Window #6
/// measured the two overlapping at the minimum client size (D7); this is the reference's own
/// answer, transcribed: the bound value is the stage's <c>ActualWidth</c>, and the pill's
/// dimension half shows only above the reference's threshold.
/// </summary>
public sealed class CanvasWidthConverter : IValueConverter
{
    /// <summary>The reference's threshold, in points (<c>CompareCanvas.swift:490</c>).</summary>
    public const double MinimumWideStage = 980;

    public object Convert(object value, Type targetType, object parameter,
        CultureInfo culture)
    {
        var width = value is double measured ? measured : 0d;
        var wide = width > MinimumWideStage;
        if (targetType == typeof(Visibility))
        {
            return wide ? Visibility.Visible : Visibility.Collapsed;
        }
        return wide;
    }

    public object ConvertBack(object value, Type targetType, object parameter,
        CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// Picks the row template by the row's own kind, so an inspector section is one
/// <c>ItemsControl</c> rather than four data triggers repeated per section.
///
/// A row whose kind has no template returns null: WPF then renders nothing for it, which is
/// a visible gap in a screenshot, instead of falling back to a slider that claims the host
/// can adjust something it cannot. The completeness of the four templates is a headless
/// check, so the gap cannot be created silently.
/// </summary>
public sealed class InspectorRowTemplateSelector : DataTemplateSelector
{
    public DataTemplate? Slider { get; set; }
    public DataTemplate? Note { get; set; }
    public DataTemplate? ColorWell { get; set; }
    public DataTemplate? Readout { get; set; }

    /// <summary>
    /// The template a kind needs. Read through this rather than a cached table: the four
    /// properties are set by markup after construction, so anything built in a field
    /// initializer would freeze the empties.
    /// </summary>
    public DataTemplate? TemplateFor(InspectorRowKind kind) => kind switch
    {
        InspectorRowKind.Slider => Slider,
        InspectorRowKind.ColorWell => ColorWell,
        InspectorRowKind.Readout => Readout,
        InspectorRowKind.Note => Note,
        _ => null,
    };

    public override DataTemplate? SelectTemplate(object? item, DependencyObject container)
    {
        if (item is not InspectorRowVm row)
        {
            return null;
        }

        return TemplateFor(row.Kind);
    }
}
