using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Bwc.E2E.Dialogs;

/// <summary>
/// Pixel contrast checks for the classic dialogs. UI Automation reads the text of a control, not what is
/// drawn, so a dialog whose text is painted in its own background color passes every text check. These
/// checks capture the client area of the dialog and read its pixels:
/// (a) the most common color of the whole client area is the palette dialog face, within
///     <see cref="FaceTolerance"/> on each channel;
/// (b) each visible static text control has at least <see cref="MinimumContrastPixels"/> pixels inside its
///     rectangle whose luminance differs from the text background by more than
///     <see cref="MinimumLuminanceDifference"/> of full scale. Named labels use the full ink threshold; a single
///     punctuation or symbol grapheme uses a positive DPI-scaled ink floor. The text background is the most common
///     color inside that rectangle.
/// Invisible text fails (b). A dialog painted in the wrong color fails (a).
/// </summary>
internal static class DialogContrast
{
    internal const int MinimumContrastPixels = 12;
    internal const double MinimumLuminanceDifference = 0.40;
    internal const int FaceTolerance = 6;
    private const int SymbolInkPixelsAt96Dpi = 2;

    /// <summary>No line of text is lower than this. A lower one is a row that the edge of a list cuts.</summary>
    private const double LowestTextDip = 8;

    /// <summary>COLOR_3DFACE, the classic dialog face on the light palette.</summary>
    private const int Color3DFace = 15;

    /// <summary>The dialog face of the computed dark palette (BwcSystemColors.DarkFace).</summary>
    private static readonly Color DarkFace = Color.FromArgb(0xFF, 0x2B, 0x2B, 0x2B);

    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    /// <summary>The dialog face the palette paints: the dark face, or the system 3D face on the light palette.</summary>
    internal static Color FaceFor(bool dark) => dark ? DarkFace : SystemFace();

    /// <summary>The window-fill color used by the selected test palette.</summary>
    internal static Color WindowFor(bool dark) => dark ? DarkWindow : SystemWindow();

    /// <summary>The persistent edge color used by the selected test palette.</summary>
    internal static Color ShadowFor(bool dark) => dark ? DarkShadow : SystemShadow();

    /// <summary>The face for a run with no theme override, which follows the Windows app mode.</summary>
    internal static Color FaceForSystem() => FaceFor(AppsUseDarkTheme());

    /// <summary>
    /// Captures the client area of <paramref name="hwnd"/> and records two checks: "{checkId}.background" for (a) and
    /// "{checkId}.text-contrast" for (b). <paramref name="window"/> is the UI Automation element of the same window.
    /// The capture is a verified, settled screen copy of the dialog (see <see cref="WindowCapture"/>), so a window that
    /// covers the dialog makes the check not judged instead of changing the sample, and nothing is raised or activated for it.
    /// </summary>
    internal static void Check(
        string checkId,
        AutomationElement window,
        IntPtr hwnd,
        Color expectedFace,
        Color? expectedWindow = null,
        IReadOnlyList<string>? faceExclusionAutomationIds = null)
    {
        if (!GetClientRect(hwnd, out Win32.NativeRect client) || client.Right <= 0 || client.Bottom <= 0)
        {
            E2EResults.Record(checkId + ".background", false, "The dialog has no client area to capture.");
            E2EResults.Record(checkId + ".text-contrast", false, "The dialog has no client area to capture.");
            return;
        }

        var origin = new Point(0, 0);
        if (!ClientToScreen(hwnd, ref origin))
        {
            E2EResults.Record(checkId + ".background", false, "ClientToScreen failed for the dialog.");
            E2EResults.Record(checkId + ".text-contrast", false, "ClientToScreen failed for the dialog.");
            return;
        }

        int width = client.Right;
        int height = client.Bottom;
        int[] pixels;
        try
        {
            pixels = Capture(hwnd, origin, width, height);
        }
        catch (WindowCapture.NotJudgedException ex)
        {
            // A capture that cannot be judged is never a pass. A dialog that is on screen fails its checks, because its
            // pixels were not read. A dialog that is not visible makes the test inconclusive, with the reason.
            if (Win32.IsVisible(hwnd))
            {
                const string reason = "the capture was not judged while the dialog was visible: ";
                _ = E2EResults.Record(checkId + ".background", false, reason + ex.Message);
                _ = E2EResults.Record(checkId + ".text-contrast", false, reason + ex.Message);
                return;
            }

            Assert.Inconclusive("The contrast capture was not judged and the dialog is not visible: " + ex.Message);
            return;
        }

        List<Rectangle> edits = EditRectangles(window, origin, width, height);
        List<Rectangle> faceExclusions = [.. edits, .. ControlRectangles(window, origin, width, height, faceExclusionAutomationIds)];
        CheckFace(checkId, pixels, width, height, expectedFace, faceExclusions);
        CheckEdits(checkId, pixels, width, edits, expectedFace, expectedWindow);
        CheckText(checkId, window, pixels, width, height, origin, GetDpiForWindow(hwnd));
    }

    /// <summary>
    /// The face is the most common color outside edit boxes and any caller-specified controls excluded from the face
    /// histogram. Edit boxes and excluded controls are checked separately.
    /// </summary>
    private static void CheckFace(string checkId, int[] pixels, int width, int height, Color expectedFace, List<Rectangle> faceExclusions)
    {
        int dominant = MostCommonOutside(pixels, width, height, faceExclusions);
        Color actual = FromRgb(dominant);
        bool matches = Within(actual, expectedFace, FaceTolerance);
        E2EResults.Record(
            checkId + ".background",
            matches,
            $"Most common client color outside excluded controls is {Hex(actual)}, expected the palette face {Hex(expectedFace)} within {FaceTolerance} per channel.");
    }

    /// <summary>Each edit box must be painted in the palette window color (COLOR_WINDOW on the light palette).</summary>
    private static void CheckEdits(string checkId, int[] pixels, int width, List<Rectangle> edits, Color expectedFace, Color? windowOverride)
    {
        Color expectedWindow = windowOverride ?? WindowFor(expectedFace == DarkFace);
        var problems = new List<string>();
        foreach (Rectangle edit in edits)
        {
            Rectangle inner = Rectangle.Inflate(edit, -3, -3);
            if (inner.Width <= 0 || inner.Height <= 0)
            {
                continue;
            }

            Color actual = FromRgb(MostCommon(pixels, width, inner));
            if (!Within(actual, expectedWindow, FaceTolerance))
            {
                problems.Add($"edit {edit.Left},{edit.Top},{edit.Width}x{edit.Height} is {Hex(actual)}");
            }
        }

        E2EResults.Record(
            checkId + ".edit-background",
            problems.Count == 0,
            $"{edits.Count} edit box(es), expected the palette window color {Hex(expectedWindow)}. " +
            (problems.Count == 0 ? "All edit boxes use it." : string.Join("; ", problems)));
    }

    /// <summary>The edit boxes of the window as client rectangles, clipped to the client area.</summary>
    private static List<Rectangle> EditRectangles(AutomationElement window, Point origin, int width, int height)
    {
        var result = new List<Rectangle>();
        foreach (AutomationElement edit in window.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Edit)))
        {
            if (TryClientRectangle(edit.BoundingRectangle, origin, width, height, out Rectangle local))
            {
                result.Add(local);
            }
        }

        return result;
    }

    /// <summary>Caller-selected control bounds to omit from the page-face histogram.</summary>
    private static List<Rectangle> ControlRectangles(
        AutomationElement window,
        Point origin,
        int width,
        int height,
        IReadOnlyList<string>? automationIds)
    {
        if (automationIds is null || automationIds.Count == 0)
        {
            return [];
        }

        var result = new List<Rectangle>();
        foreach (string automationId in automationIds)
        {
            AutomationElement? control = window.FindFirstDescendant(cf => cf.ByAutomationId(automationId));
            if (control is null)
            {
                continue;
            }

            if (TryClientRectangle(control.BoundingRectangle, origin, width, height, out Rectangle local))
            {
                result.Add(local);
            }
        }

        return result;
    }

    private static bool TryClientRectangle(Rectangle screen, Point origin, int width, int height, out Rectangle local)
    {
        if (screen.Width <= 0 || screen.Height <= 0)
        {
            local = Rectangle.Empty;
            return false;
        }

        local = Rectangle.Intersect(
            new Rectangle(screen.Left - origin.X, screen.Top - origin.Y, screen.Width, screen.Height),
            new Rectangle(0, 0, width, height));
        return local.Width > 0 && local.Height > 0;
    }

    private static int MostCommonOutside(int[] pixels, int width, int height, List<Rectangle> excluded)
    {
        var counts = new Dictionary<int, int>();
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (excluded.Any(rect => rect.Contains(x, y)))
                {
                    continue;
                }

                int value = pixels[(y * width) + x];
                counts[value] = counts.TryGetValue(value, out int seen) ? seen + 1 : 1;
            }
        }

        int best = 0;
        int bestCount = -1;
        foreach (KeyValuePair<int, int> pair in counts)
        {
            if (pair.Value > bestCount)
            {
                best = pair.Key;
                bestCount = pair.Value;
            }
        }

        return best;
    }

    private static void CheckText(
        string checkId,
        AutomationElement window,
        int[] pixels,
        int width,
        int height,
        Point origin,
        uint dpi)
    {
        List<VisibleTextPeer> texts = VisibleTextRectangles(window, LowestTextDip * (dpi == 0 ? 96 : dpi) / 96.0);
        if (texts.Count == 0)
        {
            E2EResults.Record(checkId + ".text-contrast", false, "No visible static text control was found in the dialog.");
            return;
        }

        var problems = new List<string>();
        int leastCount = int.MaxValue;
        double dpiScale = (dpi == 0 ? 96 : dpi) / 96.0;
        foreach (VisibleTextPeer peer in texts)
        {
            int minimum = MinimumInkPixels(peer.Name, dpiScale);
            Rectangle screen = peer.Bounds;
            Rectangle local = Rectangle.Intersect(
                new Rectangle(screen.Left - origin.X, screen.Top - origin.Y, screen.Width, screen.Height),
                new Rectangle(0, 0, width, height));
            if (local.Width <= 0 || local.Height <= 0)
            {
                problems.Add($"text peer '{peer.Name}' rectangle {screen} lies outside the client area; ink not sampled, minimum {minimum}");
                leastCount = 0;
                continue;
            }

            int background = MostCommon(pixels, width, local);
            int count = CountStrongPixels(pixels, width, local, background);
            leastCount = Math.Min(leastCount, count);
            if (count < minimum)
            {
                problems.Add(
                    $"text peer '{peer.Name}' rectangle {local.Left},{local.Top},{local.Width}x{local.Height} has {count} strong pixels " +
                    $"(minimum {minimum}) on {Hex(FromRgb(background))}");
            }
        }

        E2EResults.Record(
            checkId + ".text-contrast",
            problems.Count == 0,
            $"{texts.Count} static text controls at {dpiScale * 96:0} DPI, least strong-contrast pixel count {leastCount} " +
            $"(named labels need {MinimumContrastPixels}; punctuation/symbol graphemes need a positive scaled floor; " +
            $"luminance difference over {MinimumLuminanceDifference:0.00}). " +
            (problems.Count == 0 ? "All text is readable." : string.Join("; ", problems)));
    }

    private static int MinimumInkPixels(string name, double dpiScale) =>
        IsSinglePunctuationOrSymbolGrapheme(name)
            ? Math.Max(1, (int)Math.Ceiling(SymbolInkPixelsAt96Dpi * dpiScale * dpiScale))
            : MinimumContrastPixels;

    private static bool IsSinglePunctuationOrSymbolGrapheme(string text)
    {
        if (StringInfo.ParseCombiningCharacters(text).Length != 1)
        {
            return false;
        }

        foreach (Rune rune in text.EnumerateRunes())
        {
            if (Rune.IsPunctuation(rune) || Rune.IsSymbol(rune))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The visible static text peers of a window, in screen pixels. Hidden or empty controls skip, and so does a row that
    /// the edge of its list cuts to less than <paramref name="lowest"/> pixels.
    /// </summary>
    private static List<VisibleTextPeer> VisibleTextRectangles(AutomationElement window, double lowest)
    {
        var rectangles = new List<VisibleTextPeer>();
        AutomationElement[] elements = window.FindAllDescendants(
            cf => cf.ByControlType(ControlType.Text).Or(cf.ByControlType(ControlType.Document)));
        foreach (AutomationElement element in elements)
        {
            try
            {
                // Name is not supported by every text or document peer. Such an element has no name to report, so it is
                // skipped, and the pixels of the rectangles that remain are still judged.
                if (element.Properties.IsOffscreen.ValueOrDefault ||
                    !element.Properties.Name.TryGetValue(out string? name) ||
                    string.IsNullOrEmpty(name))
                {
                    continue;
                }

                Rectangle bounds = element.BoundingRectangle;
                if (bounds.Width > 0 && bounds.Height > 0 && (bounds.Height >= lowest || !IsInListRow(element)))
                {
                    rectangles.Add(new VisibleTextPeer(bounds, name));
                }
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                // The control left the tree while it was read.
            }
        }

        return rectangles;
    }

    private static bool IsInListRow(AutomationElement element)
    {
        for (AutomationElement? parent = element.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent.ControlType == ControlType.ListItem)
            {
                return true;
            }

            if (parent.ControlType == ControlType.Window)
            {
                break;
            }
        }

        return false;
    }

    private readonly record struct VisibleTextPeer(Rectangle Bounds, string Name);

    /// <summary>Copies the screen rectangle into an array of 0xRRGGBB values, row by row.</summary>
    private static int[] Capture(IntPtr hwnd, Point origin, int width, int height)
    {
        using var bitmap = WindowCapture.CaptureRegion(hwnd, origin, width, height);

        Rectangle all = new(0, 0, width, height);
        BitmapData data = bitmap.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            byte[] raw = new byte[data.Stride * height];
            Marshal.Copy(data.Scan0, raw, 0, raw.Length);
            var pixels = new int[width * height];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int offset = (y * data.Stride) + (x * 4);
                    pixels[(y * width) + x] = (raw[offset + 2] << 16) | (raw[offset + 1] << 8) | raw[offset];
                }
            }

            return pixels;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    /// <summary>The most common 0xRRGGBB value inside a rectangle of the pixel array.</summary>
    private static int MostCommon(int[] pixels, int width, Rectangle area)
    {
        var counts = new Dictionary<int, int>();
        for (int y = area.Top; y < area.Bottom; y++)
        {
            for (int x = area.Left; x < area.Right; x++)
            {
                int value = pixels[(y * width) + x];
                counts[value] = counts.TryGetValue(value, out int seen) ? seen + 1 : 1;
            }
        }

        int best = 0;
        int bestCount = -1;
        foreach (KeyValuePair<int, int> pair in counts)
        {
            if (pair.Value > bestCount)
            {
                best = pair.Key;
                bestCount = pair.Value;
            }
        }

        return best;
    }

    /// <summary>Counts the pixels in a rectangle whose luminance differs from the background by over the threshold.</summary>
    private static int CountStrongPixels(int[] pixels, int width, Rectangle area, int background)
    {
        double backgroundLuma = Luma(background);
        int count = 0;
        for (int y = area.Top; y < area.Bottom; y++)
        {
            for (int x = area.Left; x < area.Right; x++)
            {
                double difference = Math.Abs(Luma(pixels[(y * width) + x]) - backgroundLuma) / 255.0;
                if (difference > MinimumLuminanceDifference)
                {
                    count++;
                }
            }
        }

        return count;
    }

    /// <summary>Perceived luminance on a 0 to 255 scale.</summary>
    private static double Luma(int rgb)
    {
        int red = (rgb >> 16) & 0xFF;
        int green = (rgb >> 8) & 0xFF;
        int blue = rgb & 0xFF;
        return (0.299 * red) + (0.587 * green) + (0.114 * blue);
    }

    private static Color SystemFace()
    {
        uint colorRef = GetSysColor(Color3DFace);
        return Color.FromArgb(0xFF, (int)(colorRef & 0xFF), (int)((colorRef >> 8) & 0xFF), (int)((colorRef >> 16) & 0xFF));
    }

    /// <summary>The palette window color of the dark palette (BwcSystemColors.DarkWindow).</summary>
    private static readonly Color DarkWindow = Color.FromArgb(0xFF, 0x1E, 0x1E, 0x1E);

    /// <summary>The palette shadow color of the dark palette (BwcSystemColors.DarkShadow).</summary>
    private static readonly Color DarkShadow = Color.FromArgb(0xFF, 0x4A, 0x4A, 0x4A);

    /// <summary>COLOR_WINDOW, the edit box color on the light palette.</summary>
    private const int ColorWindow = 5;

    /// <summary>COLOR_3DSHADOW, the classic control edge on the light palette.</summary>
    private const int Color3DShadow = 16;

    private static Color SystemWindow()
    {
        uint colorRef = GetSysColor(ColorWindow);
        return Color.FromArgb(0xFF, (int)(colorRef & 0xFF), (int)((colorRef >> 8) & 0xFF), (int)((colorRef >> 16) & 0xFF));
    }

    private static Color SystemShadow()
    {
        uint colorRef = GetSysColor(Color3DShadow);
        return Color.FromArgb(0xFF, (int)(colorRef & 0xFF), (int)((colorRef >> 8) & 0xFF), (int)((colorRef >> 16) & 0xFF));
    }

    private static bool AppsUseDarkTheme()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
        return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
    }

    internal static bool Within(Color actual, Color expected, int tolerance) =>
        Math.Abs(actual.R - expected.R) <= tolerance &&
        Math.Abs(actual.G - expected.G) <= tolerance &&
        Math.Abs(actual.B - expected.B) <= tolerance;

    private static Color FromRgb(int rgb) =>
        Color.FromArgb(0xFF, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);

    private static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

#pragma warning disable SYSLIB1054 // The helper uses plain DllImport like the rest of the harness.
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hWnd, out Win32.NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr hWnd, ref Point point);

    [DllImport("user32.dll")]
    private static extern uint GetSysColor(int index);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);
#pragma warning restore SYSLIB1054
}
