using System.Text.Json;
using Bwc.E2E.AppServices;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>
/// Sizes the Security Policy window, exits through File > Exit, starts the app again on the same data root, and
/// checks that the window comes back at the size it had. Window.Close skips AppWindow.Closing, which is where the
/// window settings are saved, so the exit must post WM_CLOSE. The size is changed directly, because a font or
/// theme choice saves on its own.
/// </summary>
[TestClass]
public sealed class SecpolExitWindowSettingsTests
{
    private const string ExeName = "BwcSecpol.exe";
    private const string FileAccelerator = "ALT+KEY_F";
    private const int CommandFileExit = 57665;
    private const int TargetWidth = 812;
    private const int TargetHeight = 590;
    private const int SizeTolerancePixels = 4;
    private static readonly TimeSpan UiTimeout = TimeSpan.FromSeconds(15);

    private static int _checkStart;

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolExitThroughFileMenuSavesWindowSize()
    {
        _checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        string exePath = Path.Combine(config.PublishDir, ExeName);
        if (!File.Exists(exePath))
        {
            Record(
                "secpol.exit.publish",
                false,
                $"The Security Policy executable was not found at '{exePath}'. Publish it before this E2E case.");
            FailIfNeeded();
            return;
        }

        string dataRoot = AppServicesSupport.FreshDataRoot(config, "secpol-exitwindow");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
        };

        try
        {
            int sizedWidth;
            int sizedHeight;
            using (var session = new AppSession(config, exePath, environment: environment))
            {
                (int left, int top, _, _) = AppServicesSupport.RectOf(session.MainHwnd);
                AppServicesSupport.MoveAndResize(session.MainHwnd, left, top, TargetWidth, TargetHeight);
                bool resized = AppServicesSupport.WaitUntil(
                    () => SizeMatches(session.MainHwnd, TargetWidth, TargetHeight),
                    UiTimeout);
                (sizedWidth, sizedHeight) = SizeOf(session.MainHwnd);
                Record(
                    "secpol.exit.window-resize",
                    resized,
                    $"window resized to {sizedWidth}x{sizedHeight} (requested {TargetWidth}x{TargetHeight}).");

                bool exitSent = ExitThroughFileMenu(session);
                bool exited = exitSent && AppServicesSupport.WaitUntil(
                    () => session.ExitCodeIfExited is not null,
                    UiTimeout);
                Record("secpol.exit.file-exit", exited, $"File > Exit was sent={exitSent}, the process ended={exited}.");
            }

            bool saved = ReadSavedWindowSize(dataRoot);
            Record(
                "secpol.exit.window-saved",
                saved,
                $"the settings file holds WindowWidth and WindowHeight after File > Exit={saved}.");

            using (var session = new AppSession(config, exePath, environment: environment))
            {
                (int restoredWidth, int restoredHeight) = SizeOf(session.MainHwnd);
                bool restored = Math.Abs(restoredWidth - sizedWidth) <= SizeTolerancePixels &&
                    Math.Abs(restoredHeight - sizedHeight) <= SizeTolerancePixels;
                Record(
                    "secpol.exit.window-restored",
                    restored,
                    $"after restart the window is {restoredWidth}x{restoredHeight}, before the exit it was " +
                    $"{sizedWidth}x{sizedHeight}.");
            }
        }
        finally
        {
            if (Directory.Exists(dataRoot))
            {
                Directory.Delete(dataRoot, recursive: true);
            }
        }

        FailIfNeeded();
    }

    /// <summary>Opens File with its accelerator and invokes Exit. Returns false when the Exit item never shows.</summary>
    private static bool ExitThroughFileMenu(AppSession session)
    {
        ControlTestSupport.SendKeys(session, FileAccelerator);
        bool shown = AppServicesSupport.WaitUntil(() => IsExitShown(session), TimeSpan.FromSeconds(3));
        if (!shown)
        {
            return false;
        }

        // A mouse click this soon after the menu opens can be ignored (e2e-harness.md, section 63).
        using var driver = new EditingDriver(session);
        driver.OpenMenu(CommandFileExit);
        return true;
    }

    private static bool IsExitShown(AppSession session) =>
        session.Find("MenuCommand_" + CommandFileExit) is { } item && !item.Properties.IsOffscreen.ValueOrDefault;

    private static bool SizeMatches(IntPtr hwnd, int width, int height)
    {
        (int actualWidth, int actualHeight) = SizeOf(hwnd);
        return Math.Abs(actualWidth - width) <= SizeTolerancePixels && Math.Abs(actualHeight - height) <= SizeTolerancePixels;
    }

    /// <summary>The outer size of a window in physical pixels.</summary>
    private static (int Width, int Height) SizeOf(IntPtr hwnd)
    {
        (int left, int top, int right, int bottom) = AppServicesSupport.RectOf(hwnd);
        return (right - left, bottom - top);
    }

    /// <summary>True when the settings file under the data root holds a numeric WindowWidth and WindowHeight.</summary>
    private static bool ReadSavedWindowSize(string dataRoot)
    {
        string? file = Directory.Exists(dataRoot)
            ? Directory.EnumerateFiles(dataRoot, "settings.json", SearchOption.AllDirectories).FirstOrDefault()
            : null;
        if (file is null)
        {
            return false;
        }

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(file));
        JsonElement root = document.RootElement;
        return root.TryGetProperty("WindowWidth", out JsonElement width) &&
            width.ValueKind == JsonValueKind.Number &&
            root.TryGetProperty("WindowHeight", out JsonElement height) &&
            height.ValueKind == JsonValueKind.Number;
    }

    private static void Record(string id, bool pass, string notes) =>
        _ = E2EResults.Record(id, pass, notes);

    private static void FailIfNeeded()
    {
        var failures = E2EResults.FailedChecksSince(_checkStart);
        Assert.AreEqual(
            0,
            failures.Count,
            $"Security Policy exit window settings checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
