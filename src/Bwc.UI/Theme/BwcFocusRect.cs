using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Bwc.UI.Theme;

/// <summary>
/// The classic DrawFocusRect look: a one device pixel dotted rectangle inside the row. The dash starts half a dash unit
/// later, so every dash edge falls on a device pixel boundary. Without that, anti-aliasing blends each dash into a solid
/// half-tone line. The brush decides whether the rectangle is visible, so a row never needs to be re-applied on a focus
/// change.
/// </summary>
internal static class BwcFocusRect
{
    /// <summary>
    /// Creates the overlay. It hit-tests nothing. Rows set its stroke to the transparent brush when
    /// they are not the focused row, so a selection change never toggles layout.
    /// </summary>
    public static Rectangle Create(Brush stroke) => new()
    {
        IsHitTestVisible = false,
        Fill = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        StrokeDashArray = new DoubleCollection { 1, 1 },
        StrokeDashOffset = 0.5,
        Stroke = stroke,
    };

    /// <summary>
    /// Creates a selection border: a solid one device pixel rectangle in the same place as the focus rectangle.
    /// </summary>
    public static Rectangle CreateBorder(Brush stroke) => new()
    {
        IsHitTestVisible = false,
        Fill = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        Stroke = stroke,
    };

    /// <summary>One device pixel in DIPs for the element's monitor. Falls back to 1 before loading.</summary>
    public static double DevicePixel(UIElement owner)
    {
        double scale = owner.XamlRoot?.RasterizationScale ?? 1.0;
        return scale > 0 ? 1.0 / scale : 1.0;
    }
}
