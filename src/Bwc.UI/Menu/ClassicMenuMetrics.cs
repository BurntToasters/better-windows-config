using System.Runtime.InteropServices;
using Bwc.UI.Theme;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Bwc.UI.Menu;

/// <summary>
/// Sizes the classic menu bar items from GDI, the way the classic menu bar does. WinUI's DirectWrite
/// text is wider than the GDI text the oracle was measured with, so a WinUI-measured width drifts from
/// the oracle rectangles. The width here is the GDI width of the label in the system menu font at the
/// window DPI, plus the classic padding on each side of the text. The popups are sized the same way.
/// </summary>
public static class ClassicMenuMetrics
{
    /// <summary>Classic padding on each side of a top-level label, in DIPs (14 px at 192 DPI).</summary>
    public const double BarItemPaddingDip = 7;

    private const double Measured144DpiScale = 1.5;
    private const double MeasuredPopupItemHeightPx = 35;
    private const double PopupItemHeightDip = 22; // BwcMenuItemHeight in Themes/Dense.xaml
    private const double MeasuredPopupChromeWidthPx = 9.5;

    private const uint SpiGetNonClientMetrics = 0x0029;
    private const int LfFaceSize = 32;

    /// <summary>
    /// The width in DIPs of a top-level item for the label (no mnemonic marker) at the given scale.
    /// Returns 0 when the font or the device context cannot be created, so the item keeps its own width.
    /// </summary>
    public static double BarItemWidthDip(string label, double scale)
    {
        if (string.IsNullOrEmpty(label) || scale <= 0)
        {
            return 0;
        }

        double labelPx = MaxTextWidthPx([label], scale);
        if (labelPx < 0)
        {
            return 0;
        }

        // The GDI width is in the system menu font, which the Windows text size does not change. The XAML label
        // grows with the text size, so the measured width and its padding grow by the same factor.
        int paddingPxPerSide = (int)Math.Round(BarItemPaddingDip * scale, MidpointRounding.AwayFromZero);
        return ((labelPx + (2 * paddingPxPerSide)) * BwcTextScale.Factor) / scale;
    }

    /// <summary>
    /// Sizes a menu bar and its top-level items: the given height, the current font, and for each item the GDI width of
    /// its label at the window scale, so the bar matches the oracle metrics.
    /// </summary>
    public static void SizeBar(MenuBar bar, double height, double scale)
    {
        ArgumentNullException.ThrowIfNull(bar);
        bar.Height = height;
        bar.FontSize = DenseMetrics.FontSize;
        bar.FontFamily = DenseMetrics.FontFamily;
        foreach (MenuBarItem item in bar.Items.OfType<MenuBarItem>())
        {
            item.Height = height;
            FitBarItemContent(item);
            item.FontSize = DenseMetrics.FontSize;
            item.FontFamily = DenseMetrics.FontFamily;
            double width = BarItemWidthDip(item.Title, scale);
            if (width > 0)
            {
                item.Width = width;
            }
        }
    }

    /// <summary>
    /// Makes Left and Right wrap through the top-level items. Up and Down point at the item itself, so XAML does not move
    /// the focus away; Down is handled by <see cref="ClassicMenuKeyboard.HandleKeyFromXaml"/>.
    /// </summary>
    public static void LinkArrowRing(IReadOnlyList<MenuBarItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        for (int i = 0; i < items.Count; i++)
        {
            MenuBarItem item = items[i];
            item.XYFocusLeft = items[(i + items.Count - 1) % items.Count];
            item.XYFocusRight = items[(i + 1) % items.Count];
            item.XYFocusUp = item;
            item.XYFocusDown = item;
        }
    }

    /// <summary>
    /// Lets the content button of a top-level bar item fill the item, and sizes the popup of the item each time it opens.
    /// The shared item template pins that button to the one-line bar height (BwcMenuBarHeight in Themes/Dense.xaml), so a
    /// label taller than 19 DIP is clipped at the top and the bottom whatever the item height is. The button is set to
    /// Auto, so it stretches to the item, and the item height already follows the text scale. This runs on each template
    /// load, so it also covers a template built later.
    /// </summary>
    public static void FitBarItemContent(MenuBarItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.Loaded -= OnBarItemLoaded;
        item.Loaded += OnBarItemLoaded;
        if (item.IsLoaded)
        {
            FitContentButton(item);
        }
    }

    /// <summary>
    /// The popup of a top-level item, or null while its template is not built. WinUI keeps it as the context flyout of the
    /// content button.
    /// </summary>
    internal static FlyoutBase? PopupOf(MenuBarItem item) => ContentButtonOf(item)?.ContextFlyout;

    private static void OnBarItemLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is MenuBarItem item)
        {
            FitContentButton(item);
        }
    }

    private static void FitContentButton(MenuBarItem item)
    {
        if (ContentButtonOf(item) is not { } button)
        {
            return;
        }

        button.Height = double.NaN;
        if (button.ContextFlyout is { } popup)
        {
            popup.Opening -= OnBarPopupOpening;
            popup.Opening += OnBarPopupOpening;
        }
    }

    /// <summary>
    /// The items of a popup can change between two opens (a favorite, a command that is hidden for this node), and the
    /// window can move to a monitor with another scale, so the size is taken at each open.
    /// </summary>
    private static void OnBarPopupOpening(object? sender, object e)
    {
        if (sender is MenuFlyout popup && (popup.Target?.XamlRoot ?? popup.XamlRoot) is { } root)
        {
            SizePopup(popup.Items, root.RasterizationScale);
        }
    }

    private static Button? ContentButtonOf(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            Button? found = child is Button { Name: "ContentButton" } button ? button : ContentButtonOf(child);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>Classic popup item layout in DIPs (66, 44, and 45 device px at 192 DPI): the text starts 33 DIP in.</summary>
    public const double PopupTextLeftDip = 33;

    /// <summary>The gap between the widest label and the accelerator column, in DIPs.</summary>
    public const double PopupAcceleratorGapDip = 22;

    /// <summary>The accelerator column's right inset from the item edge, in DIPs (45 px at 192 DPI).</summary>
    public const double PopupAcceleratorInsetDip = 22.5;

    /// <summary>
    /// Sizes a popup and its submenus the way Win32 sizes a menu: as wide as its widest visible item. Every leaf and
    /// submenu item takes that width as its MinWidth, so the flyout presenter takes it too. A collapsed item does not
    /// count, as in the classic menu. The rows get the measured height of the scale.
    /// </summary>
    public static void SizePopup(IList<MenuFlyoutItemBase> items, double scale)
    {
        ArgumentNullException.ThrowIfNull(items);
        var labels = new List<string>();
        var accelerators = new List<string>();
        foreach (MenuFlyoutItemBase entry in items)
        {
            if (entry.Visibility != Visibility.Visible)
            {
                continue;
            }

            if (entry is MenuFlyoutItem leaf)
            {
                labels.Add(leaf.Text ?? string.Empty);
                accelerators.Add(leaf.KeyboardAcceleratorTextOverride ?? string.Empty);
            }
            else if (entry is MenuFlyoutSubItem sub)
            {
                labels.Add(sub.Text ?? string.Empty);
            }
        }

        double width = PopupItemWidthDip(labels, accelerators, scale);
        foreach (MenuFlyoutItemBase entry in items)
        {
            if (entry is not (MenuFlyoutItem or MenuFlyoutSubItem))
            {
                continue;
            }

            if (width > 0)
            {
                entry.MinWidth = width;
            }

            if (IsMeasured144DpiScale(scale))
            {
                entry.Height = MeasuredPopupItemHeightPx / scale * BwcTextScale.Factor;
            }
            else
            {
                ApplyTextScale(entry);
            }

            if (entry is MenuFlyoutSubItem sub)
            {
                SizePopup(sub.Items, scale);
            }
        }
    }

    /// <summary>
    /// Gives a popup row the height of its style times the Windows text size. At the default text size the style decides.
    /// </summary>
    internal static void ApplyTextScale(MenuFlyoutItemBase item)
    {
        double factor = BwcTextScale.Factor;
        if (factor > BwcTextScale.MinFactor)
        {
            item.Height = PopupItemHeightDip * factor;
        }
        else
        {
            item.ClearValue(FrameworkElement.HeightProperty);
        }
    }

    /// <summary>
    /// The width in DIPs of a popup item: the classic text inset, the widest label, the gap, the widest accelerator, and
    /// the right inset. The text is measured with GDI in the menu font at the window scale. It grows with the Windows
    /// text size, which the menu font does not follow, and the insets do not. Returns 0 when the popup has no labels or
    /// the font cannot be measured.
    /// </summary>
    private static double PopupItemWidthDip(IReadOnlyList<string> labels, IReadOnlyList<string> accelerators, double scale)
    {
        if (labels.Count == 0 || scale <= 0)
        {
            return 0;
        }

        double labelPx = MaxTextWidthPx(labels, scale);
        double acceleratorPx = MaxTextWidthPx(accelerators, scale);
        if (labelPx < 0 || acceleratorPx < 0)
        {
            return 0;
        }

        double textWidth = (labelPx + acceleratorPx) / scale * BwcTextScale.Factor;
        double width = PopupTextLeftDip + textWidth + PopupAcceleratorGapDip + PopupAcceleratorInsetDip;
        if (IsMeasured144DpiScale(scale))
        {
            width += MeasuredPopupChromeWidthPx / scale;
        }

        return width;
    }

    private static bool IsMeasured144DpiScale(double scale) =>
        Math.Abs(scale - Measured144DpiScale) < 0.001;

    /// <summary>The widest text in device pixels in the menu font, or -1 when the font cannot be measured.</summary>
    private static double MaxTextWidthPx(IReadOnlyList<string> texts, double scale)
    {
        uint dpi = (uint)Math.Round(scale * 96, MidpointRounding.AwayFromZero);
        var metrics = new NonClientMetrics { cbSize = (uint)Marshal.SizeOf<NonClientMetrics>() };
        if (!SystemParametersInfoForDpi(SpiGetNonClientMetrics, metrics.cbSize, ref metrics, 0, dpi))
        {
            return -1;
        }

        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        if (dc == IntPtr.Zero)
        {
            return -1;
        }

        IntPtr font = IntPtr.Zero;
        IntPtr previous = IntPtr.Zero;
        try
        {
            font = CreateFontIndirectW(ref metrics.lfMenuFont);
            if (font == IntPtr.Zero)
            {
                return -1;
            }

            previous = SelectObject(dc, font);
            double widest = 0;
            foreach (string text in texts)
            {
                if (string.IsNullOrEmpty(text))
                {
                    continue;
                }

                if (!GetTextExtentPoint32W(dc, text, text.Length, out Size size))
                {
                    return -1;
                }

                widest = Math.Max(widest, size.cx);
            }

            return widest;
        }
        finally
        {
            if (previous != IntPtr.Zero)
            {
                _ = SelectObject(dc, previous);
            }

            if (font != IntPtr.Zero)
            {
                _ = DeleteObject(font);
            }

            _ = DeleteDC(dc);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LogFont
    {
        public int lfHeight;
        public int lfWidth;
        public int lfEscapement;
        public int lfOrientation;
        public int lfWeight;
        public byte lfItalic;
        public byte lfUnderline;
        public byte lfStrikeOut;
        public byte lfCharSet;
        public byte lfOutPrecision;
        public byte lfClipPrecision;
        public byte lfQuality;
        public byte lfPitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = LfFaceSize)]
        public string lfFaceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NonClientMetrics
    {
        public uint cbSize;
        public int iBorderWidth;
        public int iScrollWidth;
        public int iScrollHeight;
        public int iCaptionWidth;
        public int iCaptionHeight;
        public LogFont lfCaptionFont;
        public int iSmCaptionWidth;
        public int iSmCaptionHeight;
        public LogFont lfSmCaptionFont;
        public int iMenuWidth;
        public int iMenuHeight;
        public LogFont lfMenuFont;
        public LogFont lfStatusFont;
        public LogFont lfMessageFont;
        public int iPaddedBorderWidth;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Size
    {
        public int cx;
        public int cy;
    }

#pragma warning disable SYSLIB1054 // Small fixed set of GDI calls; LibraryImport plumbing is not needed.
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoForDpi(uint action, uint uiParam, ref NonClientMetrics pvParam, uint fWinIni, uint dpi);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontIndirectW(ref LogFont lplf);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTextExtentPoint32W(IntPtr hdc, string lpString, int c, out Size lpSize);
#pragma warning restore SYSLIB1054
}
