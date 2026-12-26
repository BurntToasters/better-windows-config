using System.Diagnostics;
using System.Globalization;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Hub;

/// <summary>
/// The faults of an update between the offer and the start of the installer (docs/failure-modes/hub.md, "Download, result,
/// settings and window faults"). The fixture server holds the installer back at half, so the test decides what happens in
/// the middle of a download. Nothing reaches the network, and the only installer is the stand-in.
/// </summary>
public sealed partial class HubTests
{
    private const string StoppedScope = "hub-download-stopped";
    private const string CloseInstallerScope = "hub-download-close";
    private const string LateCancelScope = "hub-download-latecancel";
    private const string FailureScope = "hub-failure-text";
    private const string BlockedScope = "hub-blocked";
    private const string HoldResultVariable = "BWC_E2E_UPDATE_HOLD_RESULT_MS";
    private const int HoldResultMilliseconds = 6_000;
    private const int CloseRounds = 5;
    private const string DownloadCanceledStatus = "The update download was canceled. Nothing was installed.";
    private const string ConnectionFailedText =
        "The connection to the update server failed or was interrupted. Check your internet connection and try again.";
    private const string DiskFailedText =
        "The update could not be saved on this computer. Check that there is enough free disk space, and try again. " +
        "Your installed tools have not been changed.";

    [TestMethod]
    [TestCategory("Hub")]
    [TestCategory("E2EOnly")]
    public void Hub_DownloadHelperStopped_LeavesNoFiles()
    {
        _checkStart = E2EResults.CheckCount;
        var config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        EnsureExecutables(config);
        DateTime testStartUtc = DateTime.UtcNow;
        string root = InstallEvidence.StagingRoot(config, StoppedScope);
        HashSet<string> before = InstallEvidence.StagingFolders(root);

        using var server = new UpdateFixtureServer();
        using var fixture = UpdateFixture.Create(config);
        OfferNewer(server, fixture);
        server.HoldInstallerAtHalf();
        using var hub = new AppSession(config, config.HubExePath, environment: Environment(config, StoppedScope, null, server, fixture));
        E2EResults.CurrentSession = hub;
        using var automation = new UIA3Automation();
        try
        {
            // The second manifest request belongs to the download. It waits until the test listens for the progress texts.
            AutomationElement? progress = StartDownload(hub, automation, server, "hub.download.stopped", holdManifest: true);
            using (var live = new LiveRegionRecorder(progress!))
            {
                server.ReleaseManifest();
                bool half = server.WaitForHeldInstaller(DialogTimeout);
                AutomationElement? line = HubUi.WaitWithin(progress, "UpdateProgressText", DialogTimeout);
                bool percent = half && line is not null && ControlTestSupport.WaitUntil(() => PercentOf(HubUi.TextOf(line)) is >= 25 and < 100, DialogTimeout);
                E2EResults.Record(
                    "hub.download.stopped.percent",
                    percent,
                    $"With half of the installer sent, the progress window shows '{(line is null ? string.Empty : HubUi.TextOf(line))}'. It must show a percentage.");

                // The helper has reported at least eight steps by now. A screen reader gets one for each 25 percent.
                string[] announced = live.Take(atLeast: 1);
                E2EResults.Record(
                    "hub.live.progress",
                    announced.Length is >= 1 and <= 3,
                    $"Up to half of the download, {announced.Length} progress texts were announced ({string.Join(" | ", announced)}); expected 1 to 3.");
            }

            E2EResults.Record(
                "hub.download.stopped.partial",
                InstallEvidence.StagingFoldersSince(root, before).Count == 1,
                "The helper has one staging folder with a part of the installer before it is stopped.");

            Process? helper = InstallEvidence.WaitForStartedProcess(UpdateProcessName, Path.Combine(config.PublishDir, HelperExeName), exceptPid: 0, testStartUtc, DialogTimeout);
            Assert.IsNotNull(helper, "The download helper of this Hub was not found.");
            using (helper)
            {
                // The test ends the helper as a crash would, so the helper cannot clean up.
                helper.Kill();
                _ = helper.WaitForExit(TimeSpan.FromSeconds(5));
            }

            AutomationElement? failed = HubUi.FindWindowWithChild(automation, hub.ProcessId, DownloadFailedTitle, "DialogMessage", DialogTimeout);
            E2EResults.Record(
                "hub.download.stopped.message",
                failed is not null,
                $"The Hub says that the download failed: '{MessageText(failed)}'.");
            E2EResults.Record(
                "hub.download.stopped.noFiles",
                ControlTestSupport.WaitUntil(() => InstallEvidence.StagingFoldersSince(root, before).Count == 0, ElementTimeout),
                $"No staging folder is left after the helper was stopped; found {InstallEvidence.StagingFoldersSince(root, before).Count}.");
            PressOk(automation, hub.ProcessId, failed);
        }
        finally
        {
            server.ReleaseManifest();
            server.ReleaseInstaller();
            hub.Close();
            InstallEvidence.RemoveStagingSince(root, before);
        }

        AssertNoFailures("Hub stopped download helper checks");
    }

    [TestMethod]
    [TestCategory("Hub")]
    [TestCategory("E2EOnly")]
    public void Hub_CloseDuringDownload_LeavesNoFiles()
    {
        _checkStart = E2EResults.CheckCount;
        var config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        EnsureExecutables(config);
        DateTime testStartUtc = DateTime.UtcNow;
        string root = InstallEvidence.StagingRoot(config, CloseInstallerScope);
        HashSet<string> before = InstallEvidence.StagingFolders(root);

        using var server = new UpdateFixtureServer();
        using var fixture = UpdateFixture.Create(config);
        OfferNewer(server, fixture);
        try
        {
            // The removal has to be faster than the end of the process, so one good close would prove little.
            for (int round = 1; round <= CloseRounds; round++)
            {
                CloseDuringDownload(config, server, fixture, root, before, testStartUtc, round);
            }
        }
        finally
        {
            server.ReleaseInstaller();
            InstallEvidence.RemoveStagingSince(root, before);
        }

        AssertNoFailures("Hub close during the installer download checks");
    }

    [TestMethod]
    [TestCategory("Hub")]
    [TestCategory("E2EOnly")]
    public void Hub_CancelAtTheEndOfTheDownload_DoesNotInstall()
    {
        _checkStart = E2EResults.CheckCount;
        var config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        EnsureExecutables(config);
        DateTime testStartUtc = DateTime.UtcNow;
        string dataRoot = config.DataRootFor(LateCancelScope);
        string recordPath = Path.Combine(dataRoot, InstallEvidence.RecordFileName);
        string root = InstallEvidence.StagingRoot(config, LateCancelScope);
        HashSet<string> before = InstallEvidence.StagingFolders(root);

        using var server = new UpdateFixtureServer();
        using var fixture = UpdateFixture.Create(config);
        OfferNewer(server, fixture);
        Dictionary<string, string> environment = Environment(config, LateCancelScope, null, server, fixture, recordPath);
        environment[HoldResultVariable] = HoldResultMilliseconds.ToString(CultureInfo.InvariantCulture);
        using var hub = new AppSession(config, config.HubExePath, environment: environment);
        E2EResults.CurrentSession = hub;
        using var automation = new UIA3Automation();
        try
        {
            AutomationElement? progress = StartDownload(hub, automation, server, "hub.download.lateCancel");

            // The receipt is the last thing that the helper writes. From here on the Hub holds a good result.
            bool staged = ControlTestSupport.WaitUntil(() => InstallEvidence.AnyReceiptSince(root, before), DialogTimeout) &&
                WaitForNoHelper(testStartUtc, DialogTimeout);
            AutomationElement? cancel = HubUi.WaitWithin(progress, "DialogPrimary", TimeSpan.FromSeconds(2));
            bool pressed = staged && cancel is not null && HubUi.ClickDialogButton(cancel, progress!);
            E2EResults.Record(
                "hub.download.lateCancel.pressed",
                pressed,
                $"The verified installer was staged and the helper had ended: {staged}. Cancel was pressed after that: {pressed}.");

            // Long enough for the held result to arrive and for an install to start.
            Thread.Sleep(TimeSpan.FromMilliseconds(HoldResultMilliseconds) + NoRunWindow);
            bool running = IsRunning(hub.ProcessId);
            string status = running ? WaitForText(hub, "HubStatus") : "the Hub has ended";
            E2EResults.Record(
                "hub.download.lateCancel.status",
                running && string.Equals(status, DownloadCanceledStatus, StringComparison.Ordinal),
                $"Hub running: {running}; status: '{status}'.");
            E2EResults.Record(
                "hub.download.lateCancel.noInstall",
                !File.Exists(recordPath) && InstallEvidence.HelperPidFromHubLog(dataRoot) == 0,
                "The canceled update did not start the helper for the install, and the stand-in installer never ran.");
        }
        finally
        {
            hub.Close();
            _ = InstallEvidence.StopStartedProcesses(HubProcessName, config.HubExePath, testStartUtc);
            InstallEvidence.RemoveStagingSince(root, before);
        }

        AssertNoFailures("Hub late cancel checks");
    }

    [TestMethod]
    [TestCategory("Hub")]
    [TestCategory("E2EOnly")]
    public void Hub_UpdateFailures_SayWhatFailed()
    {
        _checkStart = E2EResults.CheckCount;
        var config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        EnsureExecutables(config);
        string root = InstallEvidence.StagingRoot(config, FailureScope);

        using var server = new UpdateFixtureServer();
        using var fixture = UpdateFixture.Create(config);
        OfferNewer(server, fixture);
        server.ManifestError = "503 Service Unavailable";
        using var hub = new AppSession(config, config.HubExePath, environment: Environment(config, FailureScope, null, server, fixture));
        E2EResults.CurrentSession = hub;
        using var automation = new UIA3Automation();
        try
        {
            RunCheck(hub, automation);
            AutomationElement? failed = HubUi.FindWindowWithChild(automation, hub.ProcessId, FailedTitle, "DialogMessage", DialogTimeout);
            string text = MessageText(failed);
            E2EResults.Record(
                "hub.failure.http",
                string.Equals(text, ConnectionFailedText, StringComparison.Ordinal),
                $"For HTTP 503 the Hub shows '{text}'; expected '{ConnectionFailedText}'.");
            PressOk(automation, hub.ProcessId, failed);

            // A file in the place of the staging folder: the helper cannot create its folder.
            server.ManifestError = null;
            Assert.IsFalse(Directory.Exists(root), "The staging root of this test must not exist yet.");
            File.WriteAllText(root, "This file stands in the way of the staging folder.");
            _ = StartDownload(hub, automation, server, "hub.failure.io", needProgress: false);
            AutomationElement? notSaved = HubUi.FindWindowWithChild(automation, hub.ProcessId, DownloadFailedTitle, "DialogMessage", DialogTimeout);
            text = MessageText(notSaved);
            E2EResults.Record(
                "hub.failure.io",
                string.Equals(text, DiskFailedText, StringComparison.Ordinal),
                $"For a folder that cannot be created the Hub shows '{text}'; expected '{DiskFailedText}'.");
            PressOk(automation, hub.ProcessId, notSaved);
        }
        finally
        {
            hub.Close();
            File.Delete(root);
        }

        AssertNoFailures("Hub update failure text checks");
    }

    [TestMethod]
    [TestCategory("Hub")]
    [TestCategory("E2EOnly")]
    public void Hub_UpdateIsBlockedWhileAToolIsOpen()
    {
        _checkStart = E2EResults.CheckCount;
        var config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        EnsureExecutables(config);

        using var server = new UpdateFixtureServer();
        using var fixture = UpdateFixture.Create(config);
        OfferNewer(server, fixture);
        using var hub = new AppSession(config, config.HubExePath, environment: Environment(config, BlockedScope, null, server, fixture));
        E2EResults.CurrentSession = hub;
        using var automation = new UIA3Automation();
        using (var regedit = new AppSession(config, config.RegeditExePath, environment: config.DataRootEnvironment(BlockedScope)))
        {
            E2EResults.Record("hub.blocked.tool", regedit.MainHwnd != IntPtr.Zero, "The Registry Editor runs from the folder of the Hub.");
            _ = StartDownload(hub, automation, server, "hub.blocked", needProgress: false);
            AutomationElement? blocked = HubUi.FindWindowWithChild(automation, hub.ProcessId, CheckTitle, "DialogMessage", DialogTimeout);
            string text = MessageText(blocked);
            E2EResults.Record(
                "hub.blocked.message",
                text.Contains(RegeditTitle, StringComparison.Ordinal) && text.StartsWith("Close these running tools", StringComparison.Ordinal),
                $"The Hub shows '{text}'. It must ask to close the Registry Editor.");
            E2EResults.Record(
                "hub.blocked.noDownload",
                server.ManifestRequestCount == 1,
                $"Manifest requests: {server.ManifestRequestCount}; only the check may ask for it, and no download starts.");
            PressOk(automation, hub.ProcessId, blocked);
        }

        hub.Close();
        AssertNoFailures("Hub blocked update checks");
    }

    private static void CloseDuringDownload(
        E2EConfig config,
        UpdateFixtureServer server,
        UpdateFixture fixture,
        string root,
        HashSet<string> before,
        DateTime testStartUtc,
        int round)
    {
        string checkPrefix = "hub.download.close.round" + round.ToString(CultureInfo.InvariantCulture);
        server.HoldInstallerAtHalf();
        using var hub = new AppSession(config, config.HubExePath, environment: Environment(config, CloseInstallerScope, null, server, fixture));
        E2EResults.CurrentSession = hub;
        using var automation = new UIA3Automation();
        _ = StartDownload(hub, automation, server, checkPrefix);
        bool half = server.WaitForHeldInstaller(DialogTimeout);
        E2EResults.Record(
            checkPrefix + ".partial",
            half && InstallEvidence.StagingFoldersSince(root, before).Count == 1,
            "Half of the installer was sent, and one staging folder exists before the close.");

        using Process hubProcess = Process.GetProcessById(hub.ProcessId);
        _ = PostMessageW(hub.MainHwnd, WindowCloseMessage, IntPtr.Zero, IntPtr.Zero);
        bool exited = hubProcess.WaitForExit((int)DialogTimeout.TotalMilliseconds);
        E2EResults.Record(
            checkPrefix + ".exited",
            exited && hub.ExitCodeIfExited == 0,
            $"The Hub ended after the close: {exited}, exit code {hub.ExitCodeIfExited?.ToString(CultureInfo.InvariantCulture) ?? "none"}.");
        E2EResults.Record(
            checkPrefix + ".helperStopped",
            WaitForNoHelper(testStartUtc, DialogTimeout),
            "No download helper is left after the close.");
        int left = InstallEvidence.StagingFoldersSince(root, before).Count;
        E2EResults.Record(
            checkPrefix + ".noFiles",
            left == 0,
            $"Staging folders left after the Hub closed during a download: {left}; expected 0.");
    }

    private static void OfferNewer(UpdateFixtureServer server, UpdateFixture fixture)
    {
        (byte[] manifest, byte[] signature) = fixture.BuildManifest(UpdateFixture.NewerVersion, server.BaseUrl);
        server.Offer(manifest, signature, fixture.InstallerFor(UpdateFixture.ArchX64), fixture.InstallerFor(UpdateFixture.ArchArm64));
    }

    /// <summary>
    /// Checks for updates and presses Download and Install on the offer. With <paramref name="holdManifest"/> the download
    /// waits for its manifest until the test releases it. Returns the progress window. The test ends when a step did not
    /// work, because nothing after it can be judged.
    /// </summary>
    private static AutomationElement? StartDownload(
        AppSession hub,
        UIA3Automation automation,
        UpdateFixtureServer server,
        string checkPrefix,
        bool holdManifest = false,
        bool needProgress = true)
    {
        AutomationElement? progress = null;
        RunCheck(hub, automation);
        AutomationElement? available = HubUi.FindWindowInProcess(automation, hub.ProcessId, AvailableTitle, DialogTimeout);
        AutomationElement? install = HubUi.WaitWithin(available, "UpdateInstall", DialogTimeout);
        if (holdManifest)
        {
            server.HoldManifest();
        }

        bool pressed = install is not null && HubUi.ClickDialogButton(install, available!);
        if (pressed && needProgress)
        {
            progress = HubUi.FindWindowWithChild(automation, hub.ProcessId, CheckTitle, "UpdateProgressText", DialogTimeout);
        }

        string steps = $"Offer shown: {available is not null}, Download and Install pressed: {pressed}, progress window: {progress is not null}.";
        Assert.IsTrue(E2EResults.Record(checkPrefix + ".started", pressed && (progress is not null || !needProgress), steps), steps);
        return progress;
    }

    /// <summary>Presses OK in a message window and waits until the window has gone.</summary>
    private static void PressOk(UIA3Automation automation, int processId, AutomationElement? window)
    {
        if (HubUi.WaitWithin(window, "DialogPrimary", DialogTimeout) is { } ok)
        {
            string title = HubUi.SafeName(window!);
            HubUi.InvokeButton(ok);
            _ = HubUi.WaitForWindowGone(automation, processId, title, DialogTimeout);
        }
    }

    /// <summary>The number before the percent sign, or -1 when the text has none.</summary>
    private static int PercentOf(string text)
    {
        int end = text.IndexOf('%', StringComparison.Ordinal);
        int start = end;
        while (start > 0 && char.IsAsciiDigit(text[start - 1]))
        {
            start--;
        }

        return end > start && start >= 0 ? int.Parse(text.AsSpan(start, end - start), NumberStyles.None, CultureInfo.InvariantCulture) : -1;
    }
}
