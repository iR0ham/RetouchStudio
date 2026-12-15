using System.Windows;
using RetouchStudio.Core.Design;

namespace RetouchStudio.App.Design;

/// <summary>
/// The reference metrics in the shape the window's properties actually take.
///
/// <c>ColumnDefinition.Width</c> is a <see cref="GridLength"/>, and <c>x:Static</c> hands the
/// member value straight to <c>SetValue</c> without running a type converter, so pointing the
/// markup at <c>DesignMetrics.LeftPanel</c> puts a raw <see cref="double"/> into a GridLength
/// property and the load throws "'292' is not a valid value for property 'Width'". That is how
/// the window died inside <c>Application.DoStartup</c> on 2026-12-15: the build compiled, the
/// 823 headless checks passed, and nothing until a window was opened read the property.
///
/// A string literal in the markup would have converted, but it would also have copied a number
/// out of <c>Theme.swift</c> a second time, which is the drift the token layer exists to prevent.
/// So the number stays in <c>RetouchStudio.Core</c>, where it is platform-neutral, and this class
/// is where it meets the WindowsBase type - which is why the bridge lives in the app layer and
/// not next to the metric.
/// </summary>
public static class ShellLayout
{
    /// <summary>The left column's width (<c>Theme.Metrics.leftPanel</c>), as a GridLength.</summary>
    public static GridLength LeftPanel { get; } = new(DesignMetrics.LeftPanel);

    /// <summary>The inspector column's width (<c>Theme.Metrics.rightPanel</c>), as a GridLength.</summary>
    public static GridLength RightPanel { get; } = new(DesignMetrics.RightPanel);

    /// <summary>
    /// The bar's inset from the window edges: the gutter at the sides, <c>topGutter</c> above it, and
    /// nothing below. The three numbers are the shell's outer padding (<c>EditorView.swift:20-22</c>:
    /// <c>.padding(.top, Theme.Metrics.topGutter)</c> then <c>.padding(.horizontal, gutter)</c>), and
    /// the space that separates the bar from the columns under it is the outer <c>VStack</c>'s spacing
    /// (<c>EditorView.swift:11</c>, <c>spacing: Theme.Metrics.gutter</c>) - which the mounted markup
    /// gives the body grid's own top margin, so writing a bottom inset here too would count the 14
    /// twice. The bar's inner padding is a separate number (<c>TopBar.swift:37</c>,
    /// <c>.padding(.horizontal, 8)</c>) and lives on the style.
    /// </summary>
    public static Thickness BarInset { get; } =
        new(DesignMetrics.Gutter, DesignMetrics.TopGutter, DesignMetrics.Gutter, 0);

    /// <summary>
    /// The inset the three columns take from the window edges - <c>gutter</c> on all four sides
    /// (<c>EditorView.swift:21-22</c>, whose trailing and bottom padding are both
    /// <c>Theme.Metrics.gutter</c>). It is equal on every side in the reference, which is the reason
    /// this is one token rather than four numbers: the markup had <c>14,14,14,10</c> there, and the
    /// 10 was a guess that shortened the columns by 4 px against the target.
    /// </summary>
    public static Thickness BodyInset { get; } = new(DesignMetrics.Gutter);

    /// <summary>The box the reference gives its content (<c>DesignMetrics.ContentWidth/Height</c>).</summary>
    public static Size ReferenceContent { get; } = new(DesignMetrics.ContentWidth, DesignMetrics.ContentHeight);

    /// <summary>
    /// The window frame that leaves <paramref name="content"/> of room for the shell.
    ///
    /// <c>Window.Width</c> and <c>Window.Height</c> are the outer bounds, and a standard Windows
    /// window spends part of them on the caption and the border, so a window declared 1320x860 renders
    /// its content smaller than the reference's by that frame. The first pixel window measured it:
    /// the tree's own bounds ran 1264 wide inside a 1280-wide window, and the first content row began
    /// 31 px below the top of the frame (<c>evidence-windows/ui-visual/V01-empty-1280x840.uia.tsv</c>:
    /// <c>menu.bar</c> at l=328 for a window that starts at 320, TitleBar bottom 131 against content top
    /// 131) - 16 px across and 39 px down of frame overhead, which is what
    /// <see cref="SystemParameters.WindowNonClientFrameThickness" /> is for.
    ///
    /// Growing the window is the half of the fix that costs nothing; the other half - the caption
    /// itself, which the reference does not have - is a window-chrome change and is deliberately not
    /// attempted here. When the frame would not fit <paramref name="available"/>, the compensation is
    /// dropped rather than pushed off screen, and the minimum is the reference's own
    /// (<c>EditorView.swift:23</c>).
    /// </summary>
    public static Size WindowSizeFor(Size content, Thickness frame, Size available)
    {
        var width = content.Width + frame.Left + frame.Right;
        var height = content.Height + frame.Top + frame.Bottom;

        if (available.Width > 0 && width > available.Width)
        {
            width = Math.Max(DesignMetrics.MinWidth, Math.Min(content.Width, available.Width));
        }

        if (available.Height > 0 && height > available.Height)
        {
            height = Math.Max(DesignMetrics.MinHeight, Math.Min(content.Height, available.Height));
        }

        return new Size(width, height);
    }

    /// <summary>
    /// <see cref="WindowSizeFor" /> with this machine's frame and work area. Both are system metrics in
    /// device-independent units and neither needs a window handle, so this runs headlessly and a check
    /// can assert the arithmetic it performs.
    /// </summary>
    public static Size WindowSize() => WindowSizeFor(
        ReferenceContent,
        SystemParameters.WindowNonClientFrameThickness,
        new Size(SystemParameters.WorkArea.Width, SystemParameters.WorkArea.Height));
}
