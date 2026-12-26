using Bwc.UI.Theme;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace Bwc.UI.List;

/// <summary>
/// Places the focus rectangle and the selection border of a list row. They get no fixed size: a row can be arranged wider
/// than it was measured, and the layout would put a rectangle of the measured width in the middle of the row.
/// </summary>
internal static class RowOverlay
{
    /// <summary>Measures the overlay. The stroke is one device pixel of the monitor the row is on.</summary>
    public static void Measure(Rectangle overlay, UIElement row, Size area)
    {
        overlay.StrokeThickness = BwcFocusRect.DevicePixel(row);
        overlay.Measure(area);
    }

    /// <summary>
    /// Puts the overlay half a device pixel inside the area. The dashes of <see cref="BwcFocusRect"/> start on a device pixel
    /// there, so they stay sharp.
    /// </summary>
    public static void Arrange(Rectangle overlay, UIElement row, Rect area)
    {
        double pixel = BwcFocusRect.DevicePixel(row);
        overlay.Arrange(new Rect(
            area.X + (pixel / 2),
            area.Y + (pixel / 2),
            Math.Max(0, area.Width - pixel),
            Math.Max(0, area.Height - pixel)));
    }
}
