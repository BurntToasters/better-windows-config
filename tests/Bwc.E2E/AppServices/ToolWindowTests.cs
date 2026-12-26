using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using Bwc.E2E.ConsoleFrame;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Bwc.E2E.Services;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.AppServices;

/// <summary>
/// The window code that the application heads share: a view change is saved while the window is open, the end of the
/// Windows session saves the place of the window, a minimized Hub saves it at the close, and a second launch of the Hub
/// brings the running one to the front.
/// The failure modes are in docs/failure-modes/app-services.md. The end of the session is one message to a window that
/// the test started; the real session is not touched.
/// </summary>
[TestClass]
public sealed class ToolWindowTests
{
    private const uint WmEndSession = 0x0016;
    private const uint EndSessionLogoff = 0x80000000;
    private const uint SmtoAbortIfHung = 0x0002;
    private const string SplitterElementId = "ConsoleSplitter";
    private const string HubSettingsJson = "{\n  \"CheckForUpdatesOnStartup\": false,\n  \"SettingsVersion\": 2\n}";
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SaveTimeout = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan ForegroundTimeout = TimeSpan.FromSeconds(5);

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("AppServices")]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void AppServices_ViewChangeIsSavedBeforeTheWindowCloses_Services() => CheckViewChangeIsSaved(ServicesHead("viewsave-services"));

    [TestMethod]
    [TestCategory("AppServices")]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void AppServices_ViewChangeIsSavedBeforeTheWindowCloses_Secpol() => CheckViewChangeIsSaved(SecpolHead("viewsave-secpol"));

    [TestMethod]
    [TestCategory("AppServices")]
    [TestCategory("Gpedit")]
    [TestCategory("E2EOnly")]
    public void AppServices_ViewChangeIsSavedBeforeTheWindowCloses_Gpedit() => CheckViewChangeIsSaved(GpeditHead("viewsave-gpedit"));

    [TestMethod]
    [TestCategory("AppServices")]
    [TestCategory("E2EOnly")]
    public void AppServices_SessionEndSavesTheWindowPlace_Regedit() => CheckSessionEndSavesThePlace(RegeditHead("sessionend-regedit"));

    [TestMethod]
    [TestCategory("AppServices")]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void AppServices_SessionEndSavesTheWindowPlace_Services() => CheckSessionEndSavesThePlace(ServicesHead("sessionend-services"));

    [TestMethod]
    [TestCategory("AppServices")]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void AppServices_SessionEndSavesTheWindowPlace_Secpol() => CheckSessionEndSavesThePlace(SecpolHead("sessionend-secpol"));

    [TestMethod]
    [TestCategory("AppServices")]
    [TestCategory("Gpedit")]
    [TestCategory("E2EOnly")]
    public void AppServices_SessionEndSavesTheWindowPlace_Gpedit() => CheckSessionEndSavesThePlace(GpeditHead("sessionend-gpedit"));

    [TestMethod]
    [TestCategory("AppServices")]
    [TestCategory("Hub")]
    [TestCategory("E2EOnly")]
    public void AppServices_SessionEndSavesTheWindowPlace_Hub() => CheckSessionEndSavesThePlace(HubHead("sessionend-hub"));

    [TestMethod]
    [TestCategory("AppServices")]
    [TestCategory("Hub")]
    public void AppServices_SecondLaunchBringsTheHubToForeground()
    {
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        ToolHead hub = HubHead("fghub");
        using AppSession first = hub.Start();
        _ = first.WaitForElement(hub.ReadyElementId, StartTimeout);

        // The Registry Editor stands for any other application that is in front.
        using RegeditProcess other = RegeditProcess.Start(config, AppServicesSupport.FreshDataRoot(config, "fghub-other"), Array.Empty<string>());
        foreach (bool minimized in new[] { false, true })
        {
            string state = minimized ? "minimized" : "behind";
            if (minimized)
            {
                AppServicesSupport.Minimize(first.MainHwnd);
                Thread.Sleep(500);
            }

            bool covered = other.Focus() && !AppServicesSupport.IsForeground(first.MainHwnd);
            using Process second = hub.StartSecond();
            bool exited = second.WaitForExit(15000);
            bool foreground = AppServicesSupport.WaitUntil(() => AppServicesSupport.IsForeground(first.MainHwnd), ForegroundTimeout);
            E2EResults.Record("appsvc.fg.hub." + state + ".exited", covered && exited, $"Hub {state}: another window was in front={covered}, the second launch ended={exited}.");
            E2EResults.Record(
                "appsvc.fg.hub." + state,
                foreground && !AppServicesSupport.IsMinimized(first.MainHwnd),
                $"Hub {state}: in front after the second launch={foreground}, minimized={AppServicesSupport.IsMinimized(first.MainHwnd)}.");
        }

        FailIfNeeded(checkStart);
    }

    [TestMethod]
    [TestCategory("AppServices")]
    [TestCategory("Hub")]
    [TestCategory("E2EOnly")]
    public void AppServices_MinimizedCloseSavesTheWindowPlace_Hub()
    {
        int checkStart = E2EResults.CheckCount;
        ToolHead hub = HubHead("minclose-hub");
        string expected;
        bool minimized;
        using (AppSession session = hub.Start())
        {
            expected = MoveWindow(hub, session);
            AppServicesSupport.Minimize(session.MainHwnd);
            minimized = AppServicesSupport.WaitUntil(() => AppServicesSupport.IsMinimized(session.MainHwnd), ForegroundTimeout);
        }

        // The end of the block has closed the minimized window.
        string saved = ReadPlace(hub.SettingsPath);
        E2EResults.Record("appsvc.minclose.hub", minimized && saved == expected, $"hub: minimized={minimized}, place in the file='{saved}', place before it was minimized='{expected}'.");
        FailIfNeeded(checkStart);
    }

    /// <summary>Moves the window when it is ready, and returns its new place as "x,y WxH".</summary>
    private static string MoveWindow(ToolHead head, AppSession session)
    {
        _ = session.WaitForElement(head.ReadyElementId, StartTimeout);

        // The first layout may still apply the default size.
        Thread.Sleep(1500);
        AppServicesSupport.MoveAndResize(session.MainHwnd, 160, 130, 1010, 710);
        Thread.Sleep(300);
        var place = AppServicesSupport.RectOf(session.MainHwnd);
        return $"{place.Left},{place.Top} {place.Right - place.Left}x{place.Bottom - place.Top}";
    }

    /// <summary>Drags the divider of the console tree. The new width must be in the file while the window is open.</summary>
    private static void CheckViewChangeIsSaved(ToolHead head)
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        using (AppSession session = head.Start())
        {
            Rectangle splitter = session.WaitForElement(SplitterElementId, StartTimeout).BoundingRectangle;
            bool foreground = ControlTestSupport.EnsureForeground(session);
            if (foreground)
            {
                int distance = (int)Math.Round(72 * ControlTestSupport.WindowDpi(session) / 96.0);
                ShellRun.DragStart(new Point(splitter.Left + (splitter.Width / 2), splitter.Top + (splitter.Height / 2)), distance);
                ShellRun.DragEnd();
            }

            bool saved = AppServicesSupport.WaitUntil(() => ReadNumber(head.SettingsPath, "TreePaneWidth") is > 200, SaveTimeout);
            E2EResults.Record(
                "appsvc.viewsave." + head.Name,
                foreground && saved,
                $"{head.Name}: foreground={foreground}, the tree width in the settings file is {ReadNumber(head.SettingsPath, "TreePaneWidth")} DIP while the window is open; expected more than 200.");
        }

        FailIfNeeded(checkStart);
    }

    /// <summary>Moves the window and sends it the end of the session. The new place must be in the file at once.</summary>
    private static void CheckSessionEndSavesThePlace(ToolHead head)
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        using (AppSession session = head.Start())
        {
            string expected = MoveWindow(head, session);

            // A sign-out that another application stopped sends a false wParam. Nothing is written then.
            string before = ReadPlace(head.SettingsPath);
            _ = SendMessageTimeout(session.MainHwnd, WmEndSession, 0, unchecked((nint)EndSessionLogoff), SmtoAbortIfHung, 5000, out _);
            Thread.Sleep(300);
            string cancelled = ReadPlace(head.SettingsPath);
            E2EResults.Record("appsvc.sessionend.cancelled." + head.Name, cancelled == before, $"{head.Name}: place in the file before='{before}', after a cancelled sign-out='{cancelled}'.");

            session.ExpectExit();
            nint answered = SendMessageTimeout(session.MainHwnd, WmEndSession, 1, unchecked((nint)EndSessionLogoff), SmtoAbortIfHung, 5000, out _);
            string saved = ReadPlace(head.SettingsPath);
            E2EResults.Record(
                "appsvc.sessionend.saved." + head.Name,
                answered != 0 && saved == expected,
                $"{head.Name}: message answered={answered != 0}, place in the file='{saved}', place of the window='{expected}'.");
        }

        FailIfNeeded(checkStart);
    }

    /// <summary>Services with its own list of test services.</summary>
    private static ToolHead ServicesHead(string scope)
    {
        ServicesSandbox services = ServicesSandbox.Create(scope, new ServicesFixture("Alpha Display"));
        return new ToolHead(
            GuiGate.Config,
            "services",
            GuiGate.Config.ServicesExePath,
            new Dictionary<string, string>(services.Environment(null), StringComparer.Ordinal),
            services.SettingsPath,
            SplitterElementId);
    }

    private static ToolHead SecpolHead(string scope) =>
        PlainHead("secpol", Path.Combine(GuiGate.Config.PublishDir, "BwcSecpol.exe"), scope, SplitterElementId);

    private static ToolHead GpeditHead(string scope) => PlainHead("gpedit", GuiGate.Config.GpeditExePath, scope, SplitterElementId);

    private static ToolHead RegeditHead(string scope) => PlainHead(AppServicesPaths.ToolFolder, GuiGate.Config.RegeditExePath, scope, "Splitter");

    private static ToolHead PlainHead(string tool, string exePath, string scope, string readyElementId)
    {
        string dataRoot = AppServicesSupport.FreshDataRoot(GuiGate.Config, scope);
        return new ToolHead(
            GuiGate.Config,
            tool,
            exePath,
            new Dictionary<string, string>(StringComparer.Ordinal) { [E2EConfig.DataRootEnvironmentVariable] = dataRoot },
            Path.Combine(dataRoot, tool, "settings.json"),
            readyElementId);
    }

    /// <summary>The Hub with the update check at startup off, so that the test reaches no server.</summary>
    private static ToolHead HubHead(string scope)
    {
        ToolHead hub = PlainHead("hub", GuiGate.Config.HubExePath, scope, "MenuCommand_File");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(hub.SettingsPath)!);
        File.WriteAllText(hub.SettingsPath, HubSettingsJson);
        return hub;
    }

    /// <summary>The place in a settings file as "x,y WxH", or an empty text when none is saved.</summary>
    private static string ReadPlace(string path)
    {
        if (ReadRoot(path) is not { } root)
        {
            return string.Empty;
        }

        if (root.TryGetProperty("WindowBounds", out JsonElement bounds))
        {
            return bounds.ValueKind == JsonValueKind.Object ? Describe(bounds, string.Empty) : string.Empty;
        }

        return root.TryGetProperty("WindowX", out JsonElement x) && x.ValueKind == JsonValueKind.Number ? Describe(root, "Window") : string.Empty;

        static string Describe(JsonElement element, string prefix) =>
            $"{element.GetProperty(prefix + "X").GetInt32()},{element.GetProperty(prefix + "Y").GetInt32()} " +
            $"{element.GetProperty(prefix + "Width").GetInt32()}x{element.GetProperty(prefix + "Height").GetInt32()}";
    }

    private static double? ReadNumber(string path, string property) =>
        ReadRoot(path) is { } root && root.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : null;

    private static JsonElement? ReadRoot(string path)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.Clone();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // No file yet, or the application is replacing it at this moment.
            return null;
        }
    }

    private static void FailIfNeeded(int startIndex)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(startIndex);
        if (failures.Count > 0)
        {
            Assert.Fail($"Checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint SendMessageTimeout(nint hwnd, uint message, nint wParam, nint lParam, uint flags, uint timeout, out nint result);

    /// <summary>One application with its own data folder, and the element that shows that its window is ready.</summary>
    private sealed record ToolHead(
        E2EConfig Config,
        string Name,
        string ExePath,
        IReadOnlyDictionary<string, string> Environment,
        string SettingsPath,
        string ReadyElementId)
    {
        internal AppSession Start() => new(Config, ExePath, environment: Environment);

        /// <summary>A second launch with the same data folder. It hands over to the running one and ends.</summary>
        internal Process StartSecond()
        {
            var startInfo = new ProcessStartInfo(ExePath) { UseShellExecute = false, WorkingDirectory = Config.PublishDir };
            startInfo.Environment["__COMPAT_LAYER"] = "RunAsInvoker";
            foreach (KeyValuePair<string, string> pair in Environment)
            {
                startInfo.Environment[pair.Key] = pair.Value;
            }

            return Process.Start(startInfo) ?? throw new InvalidOperationException($"Process.Start returned no process for '{ExePath}'.");
        }
    }
}
