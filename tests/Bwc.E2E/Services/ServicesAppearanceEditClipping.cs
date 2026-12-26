using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;

namespace Bwc.E2E.Services;

/// <summary>Checks edit text and frames in the PNGs already captured by ServicesAppearanceTests.</summary>
internal static class ServicesAppearanceEditClipping
{
    private const double MinimumFrameContrast = 24;
    private const int MinimumDescenderInk = 2;
    private const int MinimumVisibleTextInk = 12;
    private const int MinimumBottomClearPixels = 2;

    internal static void CheckPage(
        string checkId,
        string pageId,
        EditingDriver driver,
        string screenshotPath,
        IntPtr windowHandle,
        string expectedServiceName,
        string expectedDisplayName,
        string expectedBinaryPath)
    {
        bool pngAvailable = File.Exists(screenshotPath) && new FileInfo(screenshotPath).Length > 0;
        Win32.NativeRect windowRect = default;
        bool windowAvailable = windowHandle != IntPtr.Zero && Win32.GetWindowRect(windowHandle, out windowRect);
        if (!pngAvailable || !windowAvailable)
        {
            RecordFailure(checkId, pageId, $"PNG available={pngAvailable}, window bounds available={windowAvailable}.");
            return;
        }

        using var image = new Bitmap(screenshotPath);
        Rectangle windowBounds = Rectangle.FromLTRB(windowRect.Left, windowRect.Top, windowRect.Right, windowRect.Bottom);
        if (image.Width != windowBounds.Width || image.Height != windowBounds.Height)
        {
            RecordFailure(checkId, pageId, $"PNG size={image.Width}x{image.Height}, native window={windowBounds.Width}x{windowBounds.Height}.");
            return;
        }

        switch (pageId)
        {
            case "general":
                CheckTextField(checkId + ".service-name", driver, image, windowBounds, "ServicesGeneralServiceName", expectedServiceName);
                CheckTextField(checkId + ".display-name", driver, image, windowBounds, "ServicesGeneralDisplayName", expectedDisplayName);
                CheckTextField(checkId + ".binary-path", driver, image, windowBounds, "ServicesGeneralBinaryPath", expectedBinaryPath);
                CheckFrame(checkId + ".start-parameters", driver, image, windowBounds, "ServicesGeneralStartParameters", checkPasswordMask: false);
                CheckStartParametersFocusStates(checkId, driver, windowHandle);
                break;

            case "log-on":
                CheckFrame(checkId + ".password", driver, image, windowBounds, "ServicesLogOnPassword", checkPasswordMask: true);
                break;

            case "recovery":
                CheckFrame(checkId + ".recovery-program", driver, image, windowBounds, "ServicesRecoveryProgram", checkPasswordMask: false);
                break;
        }
    }

    private static void CheckTextField(
        string checkId,
        EditingDriver driver,
        Bitmap image,
        Rectangle windowBounds,
        string automationId,
        string expectedText)
    {
        AutomationElement? control = driver.WaitForElement(automationId, TimeSpan.FromMilliseconds(500));
        string text = control is null ? string.Empty : driver.TextOf(automationId);
        bool fullValueMatches = string.Equals(text, expectedText, StringComparison.Ordinal);
        bool hasDescender = text.Any(character => "gjpqy".Contains(char.ToLowerInvariant(character)));
        bool inPng = TryLocalBounds(control, image, windowBounds, out Rectangle localBounds);
        TextSample sample = inPng ? MeasureText(image, localBounds) : default;
        bool passed = inPng && fullValueMatches && hasDescender
            && sample.VisibleInkPixels >= MinimumVisibleTextInk
            && sample.LowerInkPixels >= MinimumDescenderInk
            && sample.BottomClearPixels >= MinimumBottomClearPixels;
        E2EResults.Record(
            checkId,
            passed,
            $"Full-page PNG exact UIA value={fullValueMatches}, descender present={hasDescender}, visible glyph pixels={sample.VisibleInkPixels}, lower descender pixels={sample.LowerInkPixels}, clear rows below final glyph={sample.BottomClearPixels}; field bounds in PNG={inPng}.");
    }

    private static void CheckFrame(
        string checkId,
        EditingDriver driver,
        Bitmap image,
        Rectangle windowBounds,
        string automationId,
        bool checkPasswordMask)
    {
        AutomationElement? control = driver.WaitForElement(automationId, TimeSpan.FromMilliseconds(500));
        bool masked = !checkPasswordMask || control?.Properties.IsPassword.ValueOrDefault == true;
        bool inPng = TryLocalBounds(control, image, windowBounds, out Rectangle localBounds);
        PixelSample sample = inPng ? MeasureFrame(image, localBounds) : default;
        bool passed = inPng && masked && sample.BorderContrast >= MinimumFrameContrast;
        E2EResults.Record(
            checkId,
            passed,
            $"Existing full-page PNG field bounds captured={inPng}, password masking retained={masked}, bottom-frame contrast={sample.BorderContrast:0.0}; no password or program value was read.");
    }

    private static void CheckStartParametersFocusStates(string checkId, EditingDriver driver, IntPtr windowHandle)
    {
        const string automationId = "ServicesGeneralStartParameters";
        AutomationElement? field = driver.WaitForElement(automationId, TimeSpan.FromSeconds(1));
        AutomationElement? cancel = driver.WaitForElement("ServicesPropertySheetCancel", TimeSpan.FromSeconds(1));
        if (field is null || cancel is null || !driver.IsForegroundOwnedDialog())
        {
            E2EResults.Record(checkId + ".start-parameters-focus-frames", false, "The editable field, Cancel button, or owned foreground sheet was unavailable.");
            return;
        }

        cancel.Focus();
        bool unfocusedReady = ControlTestSupport.WaitUntil(
            () => driver.HasKeyboardFocus("ServicesPropertySheetCancel") && !driver.HasKeyboardFocus(automationId),
            TimeSpan.FromSeconds(2));
        string? unfocusedPath = unfocusedReady ? CaptureFieldPng(checkId, driver, windowHandle, automationId, "unfocused") : null;
        PixelSample unfocused = unfocusedPath is null ? default : InspectFieldPng(unfocusedPath);

        field.Focus();
        bool focusedReady = ControlTestSupport.WaitUntil(
            () => driver.HasKeyboardFocus(automationId),
            TimeSpan.FromSeconds(2));
        string? focusedPath = focusedReady ? CaptureFieldPng(checkId, driver, windowHandle, automationId, "focused") : null;
        PixelSample focused = focusedPath is null ? default : InspectFieldPng(focusedPath);
        bool visibleBoth = focusedPath is not null && unfocusedPath is not null
            && focused.BorderContrast >= MinimumFrameContrast
            && unfocused.BorderContrast >= MinimumFrameContrast;
        E2EResults.Record(
            checkId + ".start-parameters-focus-frames",
            visibleBoth,
            $"Empty edit bottom frame is visible unfocused/focused={unfocused.BorderContrast:0.0}/{focused.BorderContrast:0.0}; PNGs='{Path.GetFileName(unfocusedPath ?? string.Empty)}'/'{Path.GetFileName(focusedPath ?? string.Empty)}'; focus observed={unfocusedReady}/{focusedReady}.");
    }

    private static string CaptureFieldPng(
        string checkId,
        EditingDriver driver,
        IntPtr windowHandle,
        string automationId,
        string state)
    {
        if (!driver.IsForegroundOwnedDialog()
            || Win32.RootWindowOf(Win32.GetForegroundWindow()) != windowHandle)
        {
            throw new InvalidOperationException($"The {state} {automationId} crop did not have its expected Properties window in the foreground.");
        }

        AutomationElement control = driver.WaitForElement(automationId, TimeSpan.FromSeconds(1))
            ?? throw new InvalidOperationException($"Control '{automationId}' disappeared before the {state} crop.");
        Rectangle bounds = control.BoundingRectangle;
        if (bounds.Width < 8 || bounds.Height < 6)
        {
            throw new InvalidOperationException($"Control '{automationId}' has unusable {state} crop bounds {bounds}.");
        }

        string safeCheckId = string.Concat(checkId.Select(character => char.IsLetterOrDigit(character) ? character : '-'));
        string stamp = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture);
        string path = Path.Combine(
            GuiGate.Config.ScreenshotsDir,
            $"{safeCheckId}-start-parameters-{state}-{stamp}.png");
        Directory.CreateDirectory(GuiGate.Config.ScreenshotsDir);
        using Bitmap capture = WindowCapture.CaptureRegion(windowHandle, bounds.Location, bounds.Width, bounds.Height);
        capture.Save(path, ImageFormat.Png);
        if (!File.Exists(path) || new FileInfo(path).Length == 0)
        {
            throw new InvalidOperationException($"The {state} {automationId} PNG was not saved.");
        }

        return path;
    }

    private static PixelSample InspectFieldPng(string path)
    {
        using var image = new Bitmap(path);
        return MeasureFrame(image, new Rectangle(0, 0, image.Width, image.Height));
    }

    private static bool TryLocalBounds(AutomationElement? control, Bitmap image, Rectangle windowBounds, out Rectangle local)
    {
        local = Rectangle.Empty;
        if (control is null)
        {
            return false;
        }

        Rectangle screen = control.BoundingRectangle;
        local = new Rectangle(screen.Left - windowBounds.Left, screen.Top - windowBounds.Top, screen.Width, screen.Height);
        return screen.Width >= 8 && screen.Height >= 6
            && new Rectangle(0, 0, image.Width, image.Height).Contains(local);
    }

    private static PixelSample MeasureFrame(Bitmap image, Rectangle bounds)
    {
        int right = bounds.Right - 2;
        int sampleLeft = bounds.Left + (bounds.Width * 7 / 8);
        if (sampleLeft >= right)
        {
            return default;
        }

        var bottom = new Rectangle(sampleLeft, bounds.Bottom - 1, right - sampleLeft, 1);
        var face = new Rectangle(sampleLeft, bounds.Top + bounds.Height / 2, right - sampleLeft, 1);
        return new PixelSample(Math.Abs(AverageLuminance(image, bottom) - AverageLuminance(image, face)));
    }

    private static TextSample MeasureText(Bitmap image, Rectangle bounds)
    {
        Rectangle inner = Rectangle.Inflate(bounds, -2, -1);
        int backgroundLeft = bounds.Left + (bounds.Width * 7 / 8);
        var backgroundArea = Rectangle.FromLTRB(backgroundLeft, inner.Top, inner.Right, inner.Bottom);
        double background = MedianLuminance(image, backgroundArea);
        int visibleInk = 0;
        int firstInkY = -1;
        int lastInkY = -1;
        for (int y = inner.Top; y < inner.Bottom; y++)
        {
            for (int x = inner.Left; x < inner.Right; x++)
            {
                if (Math.Abs(Luminance(image.GetPixel(x, y)) - background) >= 18)
                {
                    visibleInk++;
                    if (firstInkY < 0)
                    {
                        firstInkY = y;
                    }

                    lastInkY = y;
                }
            }
        }

        int lowerInk = 0;
        if (firstInkY >= 0)
        {
            int textBandHeight = lastInkY - firstInkY + 1;
            int lowerStart = firstInkY + (textBandHeight * 2 / 3);
            for (int y = lowerStart; y <= lastInkY; y++)
            {
                for (int x = inner.Left; x < inner.Right; x++)
                {
                    if (Math.Abs(Luminance(image.GetPixel(x, y)) - background) >= 18)
                    {
                        lowerInk++;
                    }
                }
            }
        }

        int bottomClearPixels = lastInkY < 0 ? 0 : (bounds.Bottom - 1) - lastInkY;
        return new TextSample(visibleInk, lowerInk, bottomClearPixels);
    }

    private static double AverageLuminance(Bitmap image, Rectangle bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return 0;
        }

        double total = 0;
        for (int y = bounds.Top; y < bounds.Bottom; y++)
        {
            for (int x = bounds.Left; x < bounds.Right; x++)
            {
                total += Luminance(image.GetPixel(x, y));
            }
        }

        return total / (bounds.Width * bounds.Height);
    }

    /// <summary>The luminance of the background, also when a long text reaches into the area.</summary>
    private static double MedianLuminance(Bitmap image, Rectangle bounds)
    {
        var values = new List<double>();
        for (int y = bounds.Top; y < bounds.Bottom; y++)
        {
            for (int x = bounds.Left; x < bounds.Right; x++)
            {
                values.Add(Luminance(image.GetPixel(x, y)));
            }
        }

        values.Sort();
        return values.Count == 0 ? 0 : values[values.Count / 2];
    }

    private static double Luminance(Color color) => (0.299 * color.R) + (0.587 * color.G) + (0.114 * color.B);

    private static void RecordFailure(string checkId, string pageId, string reason) =>
        E2EResults.Record(checkId + ".edit-clipping", false, $"Could not inspect {pageId} edit pixels: {reason}");

    private readonly record struct PixelSample(double BorderContrast);

    private readonly record struct TextSample(int VisibleInkPixels, int LowerInkPixels, int BottomClearPixels);
}
