using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Services;

/// <summary>V8 remote target selection, stale identity clearing, error retention, and read-only fake browsing.</summary>
[TestClass]
public sealed class ServicesConnectTests
{
    private const int ActionMenuId = 59002;
    private const int ConnectCommandId = 62008;
    private const string RemoteComputer = "bwc-e2e-services-host";
    private static readonly string[] ConnectDialogControlIds =
    [
        "DialogRoot",
        "ServicesConnectPrompt",
        "ServicesConnectLocal",
        "ServicesConnectAnother",
        "ServicesConnectComputer",
        "ServicesConnectBrowse",
        "DialogPrimary",
        "DialogSecondary",
    ];

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesConnect_BindsEveryReadToSelectedTargetAndReturnsToLocal()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string sharedServiceName = $"BwcE2E-{GuiGate.Config.RunId}-Shared";
        ServicesSandbox sandbox = ServicesSandbox.CreateWithRemote(
            "connect-targets",
            [new ServicesFixture("Local only service") { ServiceNameOverride = sharedServiceName }],
            new ServicesRemoteComputerFixture(
                RemoteComputer,
                [new ServicesFixture("Remote only service") { ServiceNameOverride = sharedServiceName }]));

        using (ServicesRun run = ServicesRun.Open("connect-targets", sandbox, RemoteComputer))
        using (var driver = new EditingDriver(run.Session))
        {
            bool localLoaded = HasNames(run, "Local only service") && HasRoot(run, ServicesRun.LocalRootName);
            E2EResults.Record("services.connect.initial-local-target", localLoaded, "The app starts on the local SCM before any connection is accepted.");

            bool localSelected = run.SelectService("Local only service");
            bool rootContext = HasRootContextCommand(run, driver, out string rootContextStages);
            E2EResults.Record("services.connect.root-context-command", rootContext, rootContextStages);

            bool actionCommand = HasActionCommand(run, driver);
            E2EResults.Record("services.connect.action-command", actionCommand, "Action exposes Connect to Another Computer.");

            bool dialogOpened = actionCommand && OpenConnectDialog(run, driver);
            IntPtr remoteDialogWindow = dialogOpened ? OwnedConnectDialogWindow(driver) : IntPtr.Zero;
            bool remoteDialogOwned = remoteDialogWindow != IntPtr.Zero;
            bool browsePresent = remoteDialogOwned
                && driver.FindElementInWindow(remoteDialogWindow, "ServicesConnectBrowse") is not null;
            bool remoteChoiceSelected = remoteDialogOwned && SelectConnectChoice(driver, "ServicesConnectAnother");
            bool remoteChoiceState = remoteChoiceSelected && WaitForConnectChoiceState(driver, anotherSelected: true);
            bool remoteTargetReady = remoteChoiceState && ControlTestSupport.WaitUntil(
                () => string.Equals(ConnectDialogText(driver, "ServicesConnectComputer"), RemoteComputer, StringComparison.Ordinal),
                TimeSpan.FromSeconds(3));
            E2EResults.Record(
                "services.connect.remote-dialog-selection",
                remoteTargetReady,
                $"opened={dialogOpened}, owned exact dialog={remoteDialogOwned}, Another selected={remoteChoiceSelected}, field enabled={remoteChoiceState}, seeded target exact={remoteTargetReady}.");
            bool remoteAccepted = remoteTargetReady
                && InvokeConnectDialogAccept(driver)
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(10));
            E2EResults.Record(
                "services.connect.remote-dialog-accepted",
                remoteAccepted,
                $"Dialog state ready={remoteTargetReady}, accepted and closed={remoteAccepted}.");
            bool remoteLoaded = remoteAccepted && ControlTestSupport.WaitUntil(
                () => HasNames(run, "Remote only service") && HasRoot(run, @"Services (\\" + RemoteComputer + ")"),
                TimeSpan.FromSeconds(10));
            string remoteRoot = @"Services (\\" + RemoteComputer + ")";
            bool remoteIdentity = remoteLoaded
                && run.SelectedServiceName().Length == 0
                && run.Session.Window.Name.Contains(remoteRoot, StringComparison.Ordinal)
                && run.SelectService("Remote only service")
                && !run.ToolbarEnabled("ServicesStart");
            E2EResults.Record(
                "services.connect.remote-root-title-and-read-only",
                remoteIdentity,
                $"The accepted target is shown in the root and window title, stale selection is cleared, and remote controls stay disabled; root='{remoteRoot}', title='{run.Session.Window.Name}'.");
            E2EResults.Record("services.connect.browse-control", browsePresent, "Browse is available in the connection dialog; E2E target injection avoids the machine's domain picker.");

            int localEnumerationsBeforeRestore = CountLocalEnumerations(sandbox);
            bool localDialogOpened = OpenConnectDialog(run, driver);
            IntPtr localDialogWindow = localDialogOpened ? OwnedConnectDialogWindow(driver) : IntPtr.Zero;
            bool localDialogOwned = localDialogWindow != IntPtr.Zero;
            bool localChoiceSelected = localDialogOwned && SelectConnectChoice(driver, "ServicesConnectLocal");
            bool localDialogState = localChoiceSelected && WaitForConnectChoiceState(driver, anotherSelected: false);
            E2EResults.Record(
                "services.connect.local-dialog-selection",
                localDialogState,
                $"opened={localDialogOpened}, owned exact dialog={localDialogOwned}, Local selected={localChoiceSelected}, computer field disabled={localDialogState}.");
            bool localAcceptInvoked = localDialogState && InvokeConnectDialogAccept(driver);
            bool localDialogClosed = localAcceptInvoked && driver.WaitForNoDialog(TimeSpan.FromSeconds(10));
            E2EResults.Record(
                "services.connect.local-dialog-accepted",
                localDialogClosed,
                $"state ready={localDialogState}, UIA Invoke succeeded or started={localAcceptInvoked}, closed={localDialogClosed}.");
            bool localReenumerated = localDialogClosed && ControlTestSupport.WaitUntil(
                () => CountLocalEnumerations(sandbox) > localEnumerationsBeforeRestore,
                TimeSpan.FromSeconds(10));
            E2EResults.Record(
                "services.connect.local-fresh-enumeration",
                localReenumerated,
                $"dialog closed={localDialogClosed}, local EnumerateServices count before={localEnumerationsBeforeRestore}, after={CountLocalEnumerations(sandbox)}.");
            bool localRestored = localReenumerated && ControlTestSupport.WaitUntil(
                () => HasNames(run, "Local only service")
                    && HasRoot(run, ServicesRun.LocalRootName)
                    && run.SelectedServiceName().Length == 0
                    && string.Equals(run.Session.Window.Name, "Services", StringComparison.Ordinal),
                TimeSpan.FromSeconds(10));
            E2EResults.Record(
                "services.connect.local-selection-restores-target",
                localRestored,
                $"local rows/root/empty selection/title settled together={localRestored}.");
            E2EResults.Record("services.connect.local-selection-was-made", localSelected, "The local service could be selected before connecting.");
        }

        IReadOnlyList<ServicesJournalCall> calls = sandbox.JournalCalls();
        bool readOnly = calls.Count > 0 && calls.All(call => IsReadOperation(call.Operation));
        bool exactTargets = calls.Any(call => call.ComputerName is null && call.Operation == "EnumerateServices")
            && calls.Any(call => string.Equals(call.ComputerName, RemoteComputer, StringComparison.Ordinal)
                && call.ServiceName == sharedServiceName)
            && calls.Where(call => call.ComputerName is not null)
                .All(call => string.Equals(call.ComputerName, RemoteComputer, StringComparison.Ordinal));
        E2EResults.Record(
            "services.connect.target-bound-read-journal",
            readOnly && exactTargets,
            $"All {calls.Count} calls are reads; local calls use a null target and every remote call uses '{RemoteComputer}' with the overlapping service identity.");

        string evidence = sandbox.PublishEvidence("connect-targets");
        E2EResults.Record("services.connect.target-evidence", Directory.Exists(evidence), $"The repeatable remote seed and read journal are saved at {evidence}.");
        AssertNoFailures(checkStart, "Services target binding checks failed");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesConnect_CancelRejectedAndUnreachablePreserveLocalView()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create("connect-failures", new ServicesFixture("Local service"));

        using (ServicesRun run = ServicesRun.Open("connect-failures", sandbox, "bwc-e2e-unreachable.invalid"))
        using (var driver = new EditingDriver(run.Session))
        {
            bool selected = run.SelectService("Local service");
            int beforeCancel = sandbox.JournalCalls().Count;
            bool canceled = OpenConnectDialog(run, driver)
                && driver.Invoke("DialogSecondary")
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(10));
            bool cancelKeptView = canceled
                && HasRoot(run, ServicesRun.LocalRootName)
                && HasNames(run, "Local service")
                && run.SelectedServiceName() == "Local service"
                && sandbox.JournalCalls().Count == beforeCancel;
            E2EResults.Record(
                "services.connect.cancel-preserves-selection",
                selected && cancelKeptView,
                $"Cancel kept the local root, row selection, and journal unchanged; calls before={beforeCancel}, after={sandbox.JournalCalls().Count}.");

            bool invalidDialog = OpenConnectDialog(run, driver)
                && driver.Invoke("ServicesConnectAnother")
                && driver.SetText("ServicesConnectComputer", "bad/name")
                && driver.Invoke("DialogPrimary");
            bool invalidRejected = invalidDialog
                && driver.WaitForElement("ServicesConnectValidationError", TimeSpan.FromSeconds(3)) is not null
                && driver.WaitForElement("DialogRoot", TimeSpan.FromSeconds(1)) is not null
                && sandbox.JournalCalls().Count == beforeCancel;
            E2EResults.Record(
                "services.connect.invalid-name-rejected-before-scm",
                invalidRejected,
                "A path-shaped computer name is rejected in the dialog without an SCM call.");
            _ = driver.Invoke("DialogSecondary");
            _ = driver.WaitForNoDialog(TimeSpan.FromSeconds(10));

            bool retryDialog = OpenConnectDialog(run, driver)
                && driver.Invoke("ServicesConnectAnother")
                && string.Equals(driver.TextOf("ServicesConnectComputer"), "bwc-e2e-unreachable.invalid", StringComparison.Ordinal);
            bool attempted = retryDialog && driver.Invoke("DialogPrimary") && driver.WaitForNoDialog(TimeSpan.FromSeconds(10));
            bool errorReturned = attempted && ControlTestSupport.WaitUntil(
                () => run.Session.Find("ServicesLoadError")?.Name.Contains("1722", StringComparison.Ordinal) == true,
                TimeSpan.FromSeconds(10));
            bool localViewRetained = errorReturned
                && HasRoot(run, ServicesRun.LocalRootName)
                && HasNames(run, "Local service")
                && run.SelectedServiceName() == "Local service";
            _ = E2EResults.CaptureScreenshot("services.connect.unreachable-error", run.Session);
            E2EResults.Record(
                "services.connect.unreachable-error-retains-local",
                localViewRetained,
                $"The unseeded target reports RPC server unavailable (1722) while retaining local target, rows, and selection; error='{run.Session.Find("ServicesLoadError")?.Name}'.");
        }

        IReadOnlyList<ServicesJournalCall> calls = sandbox.JournalCalls();
        bool noWrites = calls.All(call => IsReadOperation(call.Operation));
        bool rejectedExactTarget = calls.Count(call => call.ComputerName is not null) == 1
            && calls.Any(call => call.ComputerName == "bwc-e2e-unreachable.invalid" && call.Operation == "EnumerateServices");
        E2EResults.Record(
            "services.connect.failure-journal",
            noWrites && rejectedExactTarget,
            $"Only the explicit unreachable target was queried, exactly once, and all journal calls are reads: [{string.Join(", ", calls.Select(call => call.Operation + "@" + (call.ComputerName ?? "local")))}].");

        string evidence = sandbox.PublishEvidence("connect-failures");
        E2EResults.Record("services.connect.failure-evidence", Directory.Exists(evidence), $"The repeatable failure seed and journal are saved at {evidence}.");
        AssertNoFailures(checkStart, "Services connection failure checks failed");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesConnect_LoopbackIsAnExactReadOnlyTarget()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create("connect-loopback", new ServicesFixture("Loopback local service"));

        using (ServicesRun run = ServicesRun.Open("connect-loopback", sandbox, "127.0.0.1"))
        using (var driver = new EditingDriver(run.Session))
        {
            bool dialog = OpenConnectDialog(run, driver)
                && driver.Invoke("ServicesConnectAnother")
                && string.Equals(driver.TextOf("ServicesConnectComputer"), "127.0.0.1", StringComparison.Ordinal);
            bool accepted = dialog && driver.Invoke("DialogPrimary") && driver.WaitForNoDialog(TimeSpan.FromSeconds(10));
            string loopbackRoot = @"Services (\\127.0.0.1)";
            bool loopbackLoaded = accepted && ControlTestSupport.WaitUntil(
                () => HasRoot(run, loopbackRoot) && HasNames(run, "Loopback local service"),
                TimeSpan.FromSeconds(10));
            bool remoteActionsDisabled = loopbackLoaded
                && run.SelectService("Loopback local service")
                && !run.ToolbarEnabled("ServicesStart")
                && run.Session.Window.Name.Contains(loopbackRoot, StringComparison.Ordinal);
            E2EResults.Record(
                "services.connect.loopback-target-read-only",
                remoteActionsDisabled,
                $"Loopback resolves through the fake local seed while retaining the explicit target identity and disabled controls; title='{run.Session.Window.Name}'.");
        }

        IReadOnlyList<ServicesJournalCall> calls = sandbox.JournalCalls();
        int firstLoopbackCall = Array.FindIndex(
            calls.ToArray(),
            call => string.Equals(call.ComputerName, "127.0.0.1", StringComparison.Ordinal));
        bool exactLoopbackReads = firstLoopbackCall > 0
            && calls.Take(firstLoopbackCall).Any(call => call.ComputerName is null && call.Operation == "EnumerateServices")
            && calls[firstLoopbackCall].Operation == "EnumerateServices"
            && calls.Skip(firstLoopbackCall).All(call =>
                string.Equals(call.ComputerName, "127.0.0.1", StringComparison.Ordinal) && IsReadOperation(call.Operation));
        E2EResults.Record(
            "services.connect.loopback-journal",
            exactLoopbackReads,
            $"Initial local reads precede the exact loopback enumeration, and subsequent calls stay read-only and target-bound; calls={calls.Count}, loopbackIndex={firstLoopbackCall}, targets=[{string.Join(", ", calls.Select(call => call.ComputerName ?? "local").Distinct())}].");

        string evidence = sandbox.PublishEvidence("connect-loopback");
        E2EResults.Record("services.connect.loopback-evidence", Directory.Exists(evidence), $"The repeatable loopback seed and journal are saved at {evidence}.");
        AssertNoFailures(checkStart, "Services loopback checks failed");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesConnect_SlowComputerShowsProgressAndCanBeCanceled()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        const string slowComputer = "bwc-e2e-slow";
        ServicesSandbox sandbox = ServicesSandbox.CreateWithRemote(
            "connect-slow",
            [new ServicesFixture("Local service")],
            new ServicesRemoteComputerFixture(slowComputer, [new ServicesFixture("Slow remote service")]) { EnumerateMs = 6000 });

        using (ServicesRun run = ServicesRun.Open("connect-slow", sandbox, slowComputer))
        using (var driver = new EditingDriver(run.Session))
        {
            bool selected = run.SelectService("Local service");
            string statusBefore = run.Session.Find("StatusBar.Pane0")?.Name ?? string.Empty;
            bool accepted = OpenConnectDialog(run, driver) && SelectConnectChoice(driver, "ServicesConnectAnother")
                && InvokeConnectDialogAccept(driver);
            bool progressShown = accepted && ControlTestSupport.WaitUntil(
                () => driver.TextOf("ProgressStatus").Contains(slowComputer, StringComparison.Ordinal),
                TimeSpan.FromSeconds(4));
            DateTime answerAt = DateTime.UtcNow + TimeSpan.FromSeconds(7);
            bool canceled = progressShown && driver.Invoke("DialogSecondary") && driver.WaitForNoDialog(TimeSpan.FromSeconds(3));
            bool beforeAnswer = DateTime.UtcNow < answerAt - TimeSpan.FromSeconds(3);
            E2EResults.Record(
                "services.connect.slow-computer-cancel",
                selected && progressShown && canceled && beforeAnswer,
                $"The progress window names the computer, and Cancel closes it before the computer answers; shown={progressShown}, closed={canceled}, before the answer={beforeAnswer}.");

            bool usable = canceled && run.ToolbarEnabled("Properties") && run.InvokeToolbar("Properties")
                && driver.WaitForElement("ServicesGeneralServiceName", TimeSpan.FromSeconds(3)) is not null;
            bool propertiesClosed = usable && driver.Invoke("ServicesPropertySheetCancel") && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            TimeSpan untilAnswer = answerAt - DateTime.UtcNow;
            if (untilAnswer > TimeSpan.Zero)
            {
                Thread.Sleep(untilAnswer);
            }

            bool localKept = HasRoot(run, ServicesRun.LocalRootName)
                && HasNames(run, "Local service")
                && run.SelectedServiceName() == "Local service"
                && run.Session.Find("ServicesLoadError") is null
                && (run.Session.Find("StatusBar.Pane0")?.Name ?? string.Empty) == statusBefore;
            E2EResults.Record(
                "services.connect.late-answer-ignored",
                propertiesClosed && localKept,
                $"Properties works right after Cancel, and the late answer does not change the target; Properties={usable}/{propertiesClosed}, local view kept={localKept}, status before='{statusBefore}'.");

            bool connected = OpenConnectDialog(run, driver) && SelectConnectChoice(driver, "ServicesConnectAnother")
                && InvokeConnectDialogAccept(driver)
                && ControlTestSupport.WaitUntil(() => HasNames(run, "Slow remote service"), TimeSpan.FromSeconds(20))
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(3));
            E2EResults.Record(
                "services.connect.slow-computer-connects",
                connected && HasRoot(run, @"Services (\\" + slowComputer + ")"),
                $"The same computer connects when the user waits; connected={connected}.");
        }

        // Properties of the local service was opened, which reads two more things.
        bool readsOnly = sandbox.JournalCalls().All(call =>
            IsReadOperation(call.Operation) || call.Operation is "QueryServiceFailureActions" or "QueryServiceAccess");
        E2EResults.Record("services.connect.slow-computer-reads-only", readsOnly, "All calls are reads.");
        string evidence = sandbox.PublishEvidence("connect-slow");
        E2EResults.Record("services.connect.slow-evidence", Directory.Exists(evidence), $"Seed and journal evidence: {evidence}.");
        AssertNoFailures(checkStart, "Services slow connection checks failed");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesList_RefreshOverlapAndCloseDuringLoadKeepTheShellUsable()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        const string computer = "bwc-e2e-refresh";
        ServicesSandbox sandbox = ServicesSandbox.CreateWithRemote(
            "list-refresh-overlap",
            [new ServicesFixture("Local service")],
            new ServicesRemoteComputerFixture(computer, [new ServicesFixture("Remote service")]) { EnumerateMs = 2500 });

        using (ServicesRun run = ServicesRun.Open("list-refresh-overlap", sandbox, computer))
        using (var driver = new EditingDriver(run.Session))
        {
            bool connected = OpenConnectDialog(run, driver) && SelectConnectChoice(driver, "ServicesConnectAnother")
                && InvokeConnectDialogAccept(driver)
                && ControlTestSupport.WaitUntil(() => HasNames(run, "Remote service"), TimeSpan.FromSeconds(15))
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(3));
            bool rowSelected = connected && run.SelectService("Remote service");
            int before = RemoteEnumerations(sandbox);
            bool refreshedTwice = rowSelected && run.InvokeToolbar("Refresh") && run.InvokeToolbar("Refresh");
            bool bothStarted = refreshedTwice && ControlTestSupport.WaitUntil(
                () => RemoteEnumerations(sandbox) == before + 2,
                TimeSpan.FromSeconds(12));
            Thread.Sleep(3000);
            bool kept = HasNames(run, "Remote service") && run.SelectedServiceName() == "Remote service"
                && run.Session.Find("ServicesLoadError") is null;
            E2EResults.Record(
                "services.list.refresh-overlap",
                bothStarted && kept,
                $"A second refresh during the first leaves one complete list and the selection; connected={connected}, enumerations before/after={before}/{RemoteEnumerations(sandbox)}, list kept={kept}.");

            // The session ends here with a read in progress. A crash on the way out fails the session check.
            bool started = run.InvokeToolbar("Refresh");
            E2EResults.Record("services.list.close-during-load", started, "The window closes while the list is being read; the session check reports a crash.");
        }

        string evidence = sandbox.PublishEvidence("list-refresh-overlap");
        E2EResults.Record("services.list.refresh-overlap-evidence", Directory.Exists(evidence), $"Seed and journal evidence: {evidence}.");
        AssertNoFailures(checkStart, "Services refresh overlap checks failed");
    }

    private static int RemoteEnumerations(ServicesSandbox sandbox) =>
        sandbox.JournalCalls().Count(call => call.Operation == "EnumerateServices" && call.ComputerName is not null);

    private static bool OpenConnectDialog(ServicesRun run, EditingDriver driver)
    {
        if (!run.Session.EnsureForeground(TimeSpan.FromSeconds(3)) || !IsServicesMainForeground(run))
        {
            return false;
        }

        try
        {
            driver.OpenMenu(ActionMenuId, ConnectCommandId);
            bool opened = driver.WaitForElement("DialogRoot", TimeSpan.FromSeconds(5)) is not null;
            if (!opened)
            {
                DismissOwnedServicesMenu(run, driver, "MenuCommand_" + ConnectCommandId);
            }

            return opened;
        }
        catch (InvalidOperationException)
        {
            DismissOwnedServicesMenu(run, driver, "MenuCommand_" + ConnectCommandId);
            return false;
        }
    }

    private static bool HasActionCommand(ServicesRun run, EditingDriver driver)
    {
        if (!run.Session.EnsureForeground(TimeSpan.FromSeconds(3)) || !IsServicesMainForeground(run))
        {
            return false;
        }

        bool commandVisible = false;
        try
        {
            driver.OpenMenu(ActionMenuId);
            commandVisible = driver.WaitForElement("MenuCommand_" + ConnectCommandId, TimeSpan.FromSeconds(3)) is not null;
            return commandVisible && IsOwnedServicesForeground(run);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        finally
        {
            if (commandVisible)
            {
                DismissOwnedServicesMenu(run, driver, "MenuCommand_" + ConnectCommandId);
            }
        }
    }

    private static bool HasRootContextCommand(ServicesRun run, EditingDriver driver, out string stageBooleans)
    {
        AutomationElement? root = ControlTestSupport.FindRowByName(
            run.Session,
            ControlTestSupport.TreeControl,
            ControlType.TreeItem,
            ServicesRun.LocalRootName);
        bool rootFound = root is not null;
        bool selectionPattern = root?.Patterns.SelectionItem.IsSupported == true;
        bool selected = false;
        bool foreground = false;
        bool geometrySettled = false;
        bool rootStillSelected = false;
        bool clickablePoint = false;
        bool pointInBounds = false;
        bool pointHitsServices = false;
        bool rightClickSent = false;
        bool commandVisible = false;
        bool ownedMenu = false;

        if (selectionPattern)
        {
            try
            {
                root!.Patterns.SelectionItem.Pattern.Select();
                selected = ControlTestSupport.WaitForTreeSelection(
                    run.Session,
                    ServicesRun.LocalRootName,
                    TimeSpan.FromSeconds(3));
            }
            catch (Exception)
            {
                selected = false;
            }
        }

        if (selected)
        {
            foreground = run.Session.EnsureForeground(TimeSpan.FromSeconds(3)) && IsServicesMainForeground(run);
        }

        System.Drawing.Rectangle? priorRootBounds = null;
        System.Drawing.Rectangle? priorVisibleBounds = null;
        int stableSamples = 0;
        if (foreground)
        {
            geometrySettled = ControlTestSupport.WaitUntil(() =>
            {
                if (!IsServicesMainForeground(run)
                    || !TryGetVisibleRootBounds(run, out AutomationElement? currentRoot, out System.Drawing.Rectangle rootBounds, out System.Drawing.Rectangle visibleBounds)
                    || !ControlTestSupport.IsSelected(currentRoot))
                {
                    stableSamples = 0;
                    return false;
                }

                if (priorRootBounds == rootBounds && priorVisibleBounds == visibleBounds)
                {
                    stableSamples++;
                }
                else
                {
                    priorRootBounds = rootBounds;
                    priorVisibleBounds = visibleBounds;
                    stableSamples = 1;
                }

                return stableSamples >= 2;
            }, TimeSpan.FromSeconds(3));
        }

        System.Drawing.Rectangle finalRootBounds = System.Drawing.Rectangle.Empty;
        System.Drawing.Rectangle finalVisibleBounds = System.Drawing.Rectangle.Empty;
        if (geometrySettled
            && TryGetVisibleRootBounds(run, out root, out finalRootBounds, out finalVisibleBounds))
        {
            rootStillSelected = ControlTestSupport.IsSelected(root);
            bool sameSettledGeometry = priorRootBounds == finalRootBounds && priorVisibleBounds == finalVisibleBounds;
            System.Drawing.Point point = default;
            if (rootStillSelected && sameSettledGeometry)
            {
                try
                {
                    clickablePoint = root!.TryGetClickablePoint(out point);
                }
                catch (Exception)
                {
                    clickablePoint = false;
                }

                pointInBounds = clickablePoint
                    && finalRootBounds.Contains(point)
                    && finalVisibleBounds.Contains(point);
            }

            foreground = foreground && IsServicesMainForeground(run);
            if (rootStillSelected && sameSettledGeometry && clickablePoint && pointInBounds && foreground)
            {
                IntPtr hit = Win32.WindowFromPoint(new Win32.NativePoint(point.X, point.Y));
                IntPtr hitRoot = Win32.RootWindowOf(hit);
                pointHitsServices = hit != IntPtr.Zero
                    && Win32.ProcessIdOf(hit) == unchecked((uint)run.Session.ProcessId)
                    && hitRoot == run.Session.MainHwnd
                    && Win32.ProcessIdOf(hitRoot) == unchecked((uint)run.Session.ProcessId);
                if (pointHitsServices && IsServicesMainForeground(run))
                {
                    try
                    {
                        Mouse.RightClick(point);
                        rightClickSent = true;
                    }
                    catch (Exception)
                    {
                        rightClickSent = false;
                    }
                }
            }
        }

        string commandId = "ContextMenuCommand_" + ConnectCommandId;
        commandVisible = rightClickSent && driver.WaitForElement(commandId, TimeSpan.FromSeconds(3)) is not null;
        ownedMenu = commandVisible && IsOwnedServicesForeground(run);
        bool stableGeometry = geometrySettled && priorRootBounds == finalRootBounds && priorVisibleBounds == finalVisibleBounds;
        stageBooleans = $"root found={rootFound}, SelectionItem={selectionPattern}, selected={selected}, foreground={foreground}, stable geometry={stableGeometry}, root still selected={rootStillSelected}, clickable point={clickablePoint}, in bounds={pointInBounds}, point hits Services main={pointHitsServices}, right-click sent={rightClickSent}, command visible={commandVisible}, owned={ownedMenu}.";
        if (ownedMenu)
        {
            DismissOwnedServicesMenu(run, driver, commandId);
        }

        return ownedMenu;
    }

    private static bool TryGetVisibleRootBounds(
        ServicesRun run,
        out AutomationElement? root,
        out System.Drawing.Rectangle rootBounds,
        out System.Drawing.Rectangle visibleBounds)
    {
        root = ControlTestSupport.FindRowByName(
            run.Session,
            ControlTestSupport.TreeControl,
            ControlType.TreeItem,
            ServicesRun.LocalRootName);
        rootBounds = System.Drawing.Rectangle.Empty;
        visibleBounds = System.Drawing.Rectangle.Empty;
        AutomationElement? tree = run.Session.Find(ControlTestSupport.TreeControl);
        if (root is null || tree is null || !Win32.GetWindowRect(run.Session.MainHwnd, out Win32.NativeRect window))
        {
            return false;
        }

        rootBounds = root.BoundingRectangle;
        System.Drawing.Rectangle windowBounds = System.Drawing.Rectangle.FromLTRB(window.Left, window.Top, window.Right, window.Bottom);
        visibleBounds = System.Drawing.Rectangle.Intersect(rootBounds, tree.BoundingRectangle);
        visibleBounds = System.Drawing.Rectangle.Intersect(visibleBounds, windowBounds);
        return rootBounds.Width >= 8
            && rootBounds.Height >= 6
            && visibleBounds.Width >= 8
            && visibleBounds.Height >= 6;
    }

    private static IntPtr OwnedConnectDialogWindow(EditingDriver driver)
    {
        if (!driver.IsForegroundOwnedDialog())
        {
            return IntPtr.Zero;
        }

        IntPtr dialogWindow = Win32.RootWindowOf(Win32.GetForegroundWindow());
        if (dialogWindow == IntPtr.Zero
            || ConnectDialogControlIds.Any(id => driver.FindElementInWindow(dialogWindow, id) is null))
        {
            return IntPtr.Zero;
        }

        return dialogWindow;
    }

    private static bool SelectConnectChoice(EditingDriver driver, string automationId)
    {
        IntPtr dialogWindow = OwnedConnectDialogWindow(driver);
        AutomationElement? choice = dialogWindow == IntPtr.Zero
            ? null
            : driver.FindElementInWindow(dialogWindow, automationId);
        if (choice?.Patterns.SelectionItem.IsSupported != true)
        {
            return false;
        }

        try
        {
            choice.Patterns.SelectionItem.Pattern.Select();
        }
        catch (Exception)
        {
            return false;
        }

        return WaitForConnectChoiceState(driver, string.Equals(automationId, "ServicesConnectAnother", StringComparison.Ordinal));
    }

    private static bool WaitForConnectChoiceState(EditingDriver driver, bool anotherSelected)
    {
        return ControlTestSupport.WaitUntil(() =>
        {
            IntPtr dialogWindow = OwnedConnectDialogWindow(driver);
            if (dialogWindow == IntPtr.Zero)
            {
                return false;
            }

            AutomationElement? local = driver.FindElementInWindow(dialogWindow, "ServicesConnectLocal");
            AutomationElement? another = driver.FindElementInWindow(dialogWindow, "ServicesConnectAnother");
            AutomationElement? computer = driver.FindElementInWindow(dialogWindow, "ServicesConnectComputer");
            AutomationElement? browse = driver.FindElementInWindow(dialogWindow, "ServicesConnectBrowse");
            return IsSelected(local, expected: !anotherSelected)
                && IsSelected(another, expected: anotherSelected)
                && computer?.IsEnabled == anotherSelected
                && browse?.IsEnabled == anotherSelected;
        }, TimeSpan.FromSeconds(3));
    }

    private static bool IsSelected(AutomationElement? element, bool expected) =>
        element?.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == expected;

    private static string ConnectDialogText(EditingDriver driver, string automationId)
    {
        IntPtr dialogWindow = OwnedConnectDialogWindow(driver);
        AutomationElement? element = dialogWindow == IntPtr.Zero
            ? null
            : driver.FindElementInWindow(dialogWindow, automationId);
        try
        {
            return element?.AsTextBox().Text ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static bool InvokeConnectDialogAccept(EditingDriver driver)
    {
        IntPtr dialogWindow = OwnedConnectDialogWindow(driver);
        AutomationElement? accept = dialogWindow == IntPtr.Zero
            ? null
            : driver.FindElementInWindow(dialogWindow, "DialogPrimary");
        if (accept?.Patterns.Invoke.IsSupported != true)
        {
            return false;
        }

        try
        {
            Task invocation = Task.Run(() => accept.Patterns.Invoke.Pattern.Invoke());
            if (invocation.Wait(TimeSpan.FromSeconds(5)))
            {
                return invocation.Status == TaskStatus.RanToCompletion;
            }

            _ = invocation.ContinueWith(static finished => _ = finished.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsOwnedServicesForeground(ServicesRun run)
    {
        IntPtr foreground = Win32.GetForegroundWindow();
        IntPtr foregroundRoot = Win32.RootWindowOf(foreground);
        return foreground != IntPtr.Zero
            && Win32.ProcessIdOf(foreground) == unchecked((uint)run.Session.ProcessId)
            && (foregroundRoot == run.Session.MainHwnd || Win32.HasOwner(foregroundRoot, run.Session.MainHwnd));
    }

    private static bool IsServicesMainForeground(ServicesRun run)
    {
        IntPtr foreground = Win32.GetForegroundWindow();
        return foreground != IntPtr.Zero
            && Win32.ProcessIdOf(foreground) == unchecked((uint)run.Session.ProcessId)
            && Win32.RootWindowOf(foreground) == run.Session.MainHwnd;
    }

    private static void DismissOwnedServicesMenu(ServicesRun run, EditingDriver driver, string commandAutomationId)
    {
        bool commandVisible = driver.WaitForElement(commandAutomationId, TimeSpan.FromMilliseconds(250)) is not null;
        if (!commandVisible || !IsOwnedServicesForeground(run))
        {
            return;
        }

        if (driver.TypeKeys("ESCAPE"))
        {
            _ = ControlTestSupport.WaitUntil(
                () => driver.WaitForElement(commandAutomationId, TimeSpan.FromMilliseconds(100)) is null,
                TimeSpan.FromSeconds(2));
        }
    }

    private static bool HasRoot(ServicesRun run, string name) =>
        ControlTestSupport.FindRowByName(run.Session, ControlTestSupport.TreeControl, ControlType.TreeItem, name) is not null;

    private static bool HasNames(ServicesRun run, params string[] expected) =>
        run.ServiceNames().Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal), StringComparer.Ordinal);

    private static bool IsReadOperation(string operation) =>
        operation is "EnumerateServices" or "QueryServiceConfig" or "QueryServiceStatus";

    private static int CountLocalEnumerations(ServicesSandbox sandbox) =>
        sandbox.JournalCalls().Count(call => call.ComputerName is null && call.Operation == "EnumerateServices");

    private static void AssertNoFailures(int checkStart, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"{message}:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
