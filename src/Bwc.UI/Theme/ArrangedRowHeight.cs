using Microsoft.UI.Xaml;

namespace Bwc.UI.Theme;

/// <summary>
/// The height a stacked row gets from the layout. Layout rounding puts the measured height on whole device pixels (half a
/// pixel goes up), and a StackLayout places the rows one after the other at that height. A place computed from the metric
/// alone is off by up to half a pixel for each row above it, which is more than a view after some hundred rows at 125, 150
/// or 175 percent.
/// </summary>
internal static class ArrangedRowHeight
{
    /// <summary>
    /// The arranged height in DIPs of a row that asks for <paramref name="rowHeight"/>. Read it at each use: the scale
    /// changes when the window moves to another monitor.
    /// </summary>
    public static double For(UIElement owner, double rowHeight)
    {
        double scale = owner.XamlRoot?.RasterizationScale ?? 1.0;
        return double.IsFinite(scale) && scale > 0
            ? Math.Round(rowHeight * scale, MidpointRounding.AwayFromZero) / scale
            : rowHeight;
    }
}
