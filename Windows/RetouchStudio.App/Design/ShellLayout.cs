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
}
