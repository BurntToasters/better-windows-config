using System.Diagnostics;
using System.Drawing;
using Bwc.E2E.AppServices;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Hub;

/// <summary>
/// The size and the place of the Hub window, the About window, the status line for a screen reader, the settings file that
/// could not be read, and the update result that reaches a running Hub (docs/failure-modes/hub.md, "Download, result,
/// settings and window faults").
/// </summary>
public sealed partial class HubTests
{
    private const string MinimizedScope = "hub-minimized";
    private const string SizeScope = "hub-size";
    private const string LiveScope = "hub-live";
    private const string UnreadScope = "hub-settings-unread";
    private const string RunningResultScope = "hub-result-running";
    private const string AboutKeysScope = "hub-about-keys";
    private const string NoticesFile = "THIRD-PARTY-NOTICES.txt";
    private const string TextScaleVariable = "BWC_E2E_TEXT_SCALE";
    private const string InvalidResultCode = "Not-A-Code";
    private const string SettingsUnreadText =
        "The settings could not be saved: the settings file could not be read when Better Windows Config started, so it was " +
        "not changed. Close Better Windows Config, open it again, and change the settings there.";
    private const string ZeroSizeJson = "{\n  \"CheckForUpdatesOnStartup\": false,\n  \"SettingsVersion\": 2," +
        "\n  \"WindowBounds\": { \"X\": 120, \"Y\": 140, \"Width\": 0, \"Height\": 0 }\n}";
    private const double DefaultWidthDip = 600;

    /// <summary>
    /// The rows of the Hub in their order. Full row ids: a bare "regedit" literal reads as a launch of the classic tool to
    /// the registry-writer scan.
    /// </summary>
    private static readonly string[] ToolRowIds =
        ["ToolRow_regedit", "ToolRow_gpedit", "ToolRow_services", "ToolRow_secpol", "ToolRow_taskschd"];

    private const uint SystemCommandMessage = 0x0112;
    private const int CloseCommand = 0xF060;

    /// <summary>
    /// A window without a saved place is as tall as its list: every row is whole, and no empty band is left. Checked at the
    /// normal text size, at 150 percent, and with a saved place that cannot be used.
    /// </summary>
    [TestMethod]
    [TestCategory("Hub")]
    [TestCategory("E2EOnly")]
    public void Hub_DefaultSize_ShowsEveryRow()
    {
        _checkStart = E2EResults.CheckCount;
        var config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        EnsureExecutables(config);

        CheckDefaultSize(config, "hub.size.text100", "1.0", VersionTwoOffJson);
        CheckDefaultSize(config, "hub.size.text150", "1.5", VersionTwoOffJson);
        CheckDefaultSize(config, "hub.size.unusable", "1.0", ZeroSizeJson);

        AssertNoFailures("Hub default size checks");
    }

    /// <summary>A Hub that was moved, minimized and then closed saves the place it had before it was minimized.</summary>
    [TestMethod]
    [TestCategory("Hub")]
    public void Hub_ClosedMinimized_SavesTheMovedPlace()
    {
        _checkStart = E2EResults.CheckCount;
        var config = GuiGate.Config;
        EnsureExecutables(config);
        const string json = "{\n  \"CheckForUpdatesOnStartup\": false,\n  \"SettingsVersion\": 2," +
            "\n  \"WindowBounds\": { \"X\": 120, \"Y\": 140, \"Width\": 720, \"Height\": 520 }\n}";
        var moved = new Rectangle(210, 230, 660, 500);

        using (var hub = new AppSession(config, config.HubExePath, environment: Environment(config, MinimizedScope, null, settingsJson: json)))
        {
            E2EResults.CurrentSession = hub;
            _ = WaitFor(hub, "HubRoot");
            HubUi.PlaceWindow(hub.MainHwnd, moved);
            AppServicesSupport.Minimize(hub.MainHwnd);
            bool minimized = ControlTestSupport.WaitUntil(() => AppServicesSupport.IsMinimized(hub.MainHwnd), ElementTimeout);
            E2EResults.Record("hub.minimized.state", minimized, $"The Hub was moved and then minimized: {minimized}.");
            hub.Close();
        }

        string path = SettingsPath(config, MinimizedScope);
        E2EResults.Record(
            "hub.minimized.saved",
            SavedBoundsAre(ReadSettingsRoot(path), moved),
            $"The file must hold {moved.Left},{moved.Top} {moved.Width}x{moved.Height}; it holds {File.ReadAllText(path)}.");
        AssertNoFailures("Hub minimized close checks");
    }

    /// <summary>About with its notices button closes with Escape and with the close box, not only with its buttons.</summary>
    [TestMethod]
    [TestCategory("Hub")]
    public void Hub_About_ClosesWithEscapeAndCloseBox()
    {
        _checkStart = E2EResults.CheckCount;
        var config = GuiGate.Config;
        EnsureExecutables(config);

        // The notices button exists only beside the notices file, which the installer brings and a publish does not.
        string notices = Path.Combine(config.PublishDir, NoticesFile);
        bool created = !File.Exists(notices);
        if (created)
        {
            File.WriteAllText(notices, "Placeholder of the Hub test. The real file is part of the installer.");
        }

        try
        {
            using var hub = new AppSession(config, config.HubExePath, environment: Environment(config, AboutKeysScope, null));
            E2EResults.CurrentSession = hub;
            using var automation = new UIA3Automation();
            foreach (bool escape in new[] { true, false })
            {
                string checkId = escape ? "hub.about.escape" : "hub.about.closeBox";
                HubUi.OpenHelpMenuByMouse(hub, automation);
                HubUi.ClickMenuItem(HubUi.FindInProcess(automation, hub.ProcessId, "MenuItem_About", ElementTimeout));
                AutomationElement? about = HubUi.FindWindowInProcess(automation, hub.ProcessId, AboutTitle, DialogTimeout);
                bool withNotices = HubUi.WaitWithin(about, "AboutNotices", ElementTimeout) is not null;
                IntPtr dialog = about is null ? IntPtr.Zero : (IntPtr)about.Properties.NativeWindowHandle.ValueOrDefault;
                if (escape)
                {
                    _ = HubUi.RaiseDialog(dialog, TimeSpan.FromSeconds(3));
                    Keyboard.Press(VirtualKeyShort.ESCAPE);
                    Keyboard.Release(VirtualKeyShort.ESCAPE);
                }
                else
                {
                    _ = PostMessageW(dialog, SystemCommandMessage, CloseCommand, IntPtr.Zero);
                }

                bool closed = HubUi.WaitForWindowGone(automation, hub.ProcessId, AboutTitle, TimeSpan.FromSeconds(5));
                E2EResults.Record(
                    checkId,
                    withNotices && closed,
                    $"About with the notices button: {withNotices}. Closed by {(escape ? "Escape" : "the close box")}: {closed}.");
                if (!closed)
                {
                    HubUi.InvokeButton(HubUi.WaitWithin(about, "AboutOk", ElementTimeout));
                    _ = HubUi.WaitForWindowGone(automation, hub.ProcessId, AboutTitle, DialogTimeout);
                }
            }

            hub.Close();
        }
        finally
        {
            if (created)
            {
                File.Delete(notices);
            }
        }

        AssertNoFailures("Hub About close checks");
    }

    /// <summary>
    /// The status line never has the focus, so it must be a live region and raise the event for each new text. The test
    /// sees what Windows gives to a screen reader. It does not run one.
    /// </summary>
    [TestMethod]
    [TestCategory("Hub")]
    [TestCategory("E2EOnly")]
    public void Hub_StatusChangesAreAnnounced()
    {
        _checkStart = E2EResults.CheckCount;
        var config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        EnsureExecutables(config);

        using var hub = new AppSession(config, config.HubExePath, environment: Environment(config, LiveScope, null));
        E2EResults.CurrentSession = hub;
        using var automation = new UIA3Automation();
        AutomationElement? status = WaitFor(hub, "HubStatus");
        LiveSetting setting = status?.Properties.LiveSetting.ValueOrDefault ?? LiveSetting.Off;
        E2EResults.Record("hub.live.status.setting", setting == LiveSetting.Polite, $"The status line has the live setting {setting}; expected Polite.");

        using (var live = new LiveRegionRecorder(hub.Window))
        {
            RunCheck(hub, automation);
            AutomationElement? message = HubUi.FindWindowWithChild(automation, hub.ProcessId, CheckTitle, "DialogMessage", DialogTimeout);
            string text = WaitForText(hub, "HubStatus");
            string[] announced = live.Take(atLeast: 1);
            E2EResults.Record(
                "hub.live.status.event",
                text.Length > 0 && announced.Contains(text),
                $"The status line shows '{text}'; announced: '{string.Join("' | '", announced)}'.");
            PressOk(automation, hub.ProcessId, message);
        }

        hub.Close();
        AssertNoFailures("Hub status announcement checks");
    }

    /// <summary>
    /// Another program holds the settings file while the Hub starts, so the Hub has not read it and must not replace it.
    /// Update Settings then has to say that the choice was not saved.
    /// </summary>
    [TestMethod]
    [TestCategory("Hub")]
    [TestCategory("E2EOnly")]
    public void Hub_UpdateSettings_UnreadableFileIsReported()
    {
        _checkStart = E2EResults.CheckCount;
        var config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        EnsureExecutables(config);
        Dictionary<string, string> environment = Environment(config, UnreadScope, null);
        string path = SettingsPath(config, UnreadScope);

        AppSession hub;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            hub = new AppSession(config, config.HubExePath, environment: environment);
            bool unread = WaitForHubLog(config.DataRootFor(UnreadScope), "Hub settings could not be loaded", DialogTimeout);
            E2EResults.Record("hub.settings.unread.start", unread, $"The Hub started while its settings file was held: {unread}.");
        }

        using (hub)
        {
            E2EResults.CurrentSession = hub;
            using var automation = new UIA3Automation();
            HubUi.OpenHelpMenuByMouse(hub, automation);
            HubUi.ClickMenuItem(HubUi.FindInProcess(automation, hub.ProcessId, "MenuItem_UpdateSettings", ElementTimeout));
            AutomationElement? dialog = HubUi.FindWindowWithChild(automation, hub.ProcessId, SettingsTitle, "UpdateStartupCheck", DialogTimeout);
            if (HubUi.WaitWithin(dialog, "UpdateStartupCheck", DialogTimeout) is { } startup)
            {
                startup.Patterns.Toggle.Pattern.Toggle();
            }

            HubUi.InvokeButton(HubUi.WaitWithin(dialog, "UpdateSettingsOk", DialogTimeout));
            AutomationElement? message = HubUi.FindWindowWithChild(automation, hub.ProcessId, SettingsTitle, "DialogMessage", TimeSpan.FromSeconds(8));
            string text = MessageText(message);
            E2EResults.Record(
                "hub.settings.unread.message",
                string.Equals(text, SettingsUnreadText, StringComparison.Ordinal),
                $"After OK in Update Settings the Hub shows '{text}'; expected '{SettingsUnreadText}'.");
            PressOk(automation, hub.ProcessId, message);
            hub.Close();
        }

        string after = File.ReadAllText(path);
        E2EResults.Record(
            "hub.settings.unread.unchanged",
            string.Equals(after, VersionTwoOffJson, StringComparison.Ordinal),
            $"The settings file that was not read is unchanged after the Hub closed; it holds: {after}");
        AssertNoFailures("Hub unread settings checks");
    }

    /// <summary>
    /// The update failed, and the user has opened the Hub again before the helper starts its own. The second Hub hands the
    /// result over, and the running one shows it. A code that is no plain name is not shown and not logged.
    /// </summary>
    [TestMethod]
    [TestCategory("Hub")]
    public void Hub_UpdateResult_ReachesTheRunningHub()
    {
        _checkStart = E2EResults.CheckCount;
        var config = GuiGate.Config;
        EnsureExecutables(config);
        Dictionary<string, string> environment = Environment(config, RunningResultScope, null);
        using var hub = new AppSession(config, config.HubExePath, environment: environment);
        E2EResults.CurrentSession = hub;
        using var automation = new UIA3Automation();
        _ = WaitFor(hub, "HubRoot");
        AppServicesSupport.Minimize(hub.MainHwnd);

        bool handedOver = StartSecondHub(config, environment, InstallerFailedCode);
        AutomationElement? result = HubUi.FindWindowWithChild(automation, hub.ProcessId, NotInstalledTitle, "DialogMessage", DialogTimeout);
        string text = MessageText(result);
        E2EResults.Record("hub.updateResult.running.secondEnded", handedOver, $"The second Hub ended by itself: {handedOver}.");
        E2EResults.Record(
            "hub.updateResult.running.message",
            text.Contains("did not install", StringComparison.Ordinal) && text.Contains("still in place", StringComparison.Ordinal) &&
                !text.Contains(InstallerFailedCode, StringComparison.Ordinal),
            $"The running Hub shows '{text}'.");
        E2EResults.Record(
            "hub.updateResult.running.restored",
            !AppServicesSupport.IsMinimized(hub.MainHwnd),
            "The minimized Hub was restored for the message.");
        PressOk(automation, hub.ProcessId, result);

        _ = StartSecondHub(config, environment, InvalidResultCode);
        AutomationElement? wrong = HubUi.FindWindowInProcess(automation, hub.ProcessId, NotInstalledTitle, NoDialogWindow);
        E2EResults.Record(
            "hub.updateResult.invalid",
            wrong is null && !InstallEvidence.HubLogContains(config.DataRootFor(RunningResultScope), InvalidResultCode),
            $"For the code '{InvalidResultCode}' a message opened: {wrong is not null}. The code must not be in the log.");
        PressOk(automation, hub.ProcessId, wrong);

        hub.Close();
        AssertNoFailures("Hub running update result checks");
    }

    /// <summary>Starts a second Hub with an update result. True when it ended by itself, as a second instance does.</summary>
    private static bool StartSecondHub(E2EConfig config, IReadOnlyDictionary<string, string> environment, string code)
    {
        using Process second = StartHubWithArguments(config, environment, UpdateResultArgument, code);
        bool ended = second.WaitForExit(ProcessTimeout);
        if (!ended)
        {
            second.Kill();
        }

        return ended;
    }

    private static void CheckDefaultSize(E2EConfig config, string checkPrefix, string textScale, string settingsJson)
    {
        Dictionary<string, string> environment = Environment(config, SizeScope, null, settingsJson: settingsJson);
        environment[TextScaleVariable] = textScale;
        using var hub = new AppSession(config, config.HubExePath, environment: environment);
        E2EResults.CurrentSession = hub;
        AutomationElement? list = WaitFor(hub, "ToolList");

        // The size is set after the first layout, so the check waits until the window keeps its size.
        Rectangle window = Rectangle.Empty;
        _ = ControlTestSupport.WaitUntil(
            () =>
            {
                Rectangle now = HubUi.WindowRect(hub.MainHwnd);
                bool same = now == window && now.Height > 0;
                window = now;
                Thread.Sleep(300);
                return same;
            },
            ElementTimeout);

        Rectangle frame = list?.BoundingRectangle ?? Rectangle.Empty;
        Rectangle[] rows = list is null
            ? []
            : [.. list.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem)).Select(row => row.BoundingRectangle).OrderBy(row => row.Top)];
        double scale = ControlTestSupport.WindowDpi(hub) / 96.0;
        string measured = $"display scale {scale:0.00}, text scale {textScale}, list {frame}, rows {string.Join(" ", rows)}, window {window}";
        E2EResults.Note(checkPrefix + ".measured", measured);

        // UI Automation cuts a row at the edge of the visible part, so a hidden part shows as a shorter last row. The
        // rectangle of the list itself has no rounded borders: at 150 percent it is up to 2 pixels shorter than on the screen.
        // The cut rectangle is rounded, too: a last row that is whole on the screen can be reported 1 pixel shorter.
        int count = ToolRowIds.Length;
        bool whole = rows.Length == count && rows[0].Height - rows[^1].Height is 0 or 1 && rows[^1].Bottom <= frame.Bottom + 2;
        E2EResults.Record(
            checkPrefix + ".lastRow",
            whole,
            $"The last of {count} rows must be as tall as the first, or 1 pixel less, and end inside the list: {measured}.");
        E2EResults.Record(
            checkPrefix + ".noBand",
            rows.Length == count && frame.Bottom - rows[^1].Bottom <= 2,
            $"At most 2 pixels may be left under the last row: {measured}.");
        int client = WaitFor(hub, "HubRoot")?.BoundingRectangle.Width ?? 0;
        E2EResults.Record(
            checkPrefix + ".width",
            Math.Abs(client - (DefaultWidthDip * scale)) <= 1,
            $"The client width is {client}; expected {DefaultWidthDip * scale:0} at this display scale.");
        hub.Close();
    }
}
