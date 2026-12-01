using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Services;

/// <summary>V8 remote target selection, stale identity clearing, error retention, and read-only fake browsing.</summary>
[TestClass]
public sealed class ServicesConnectTests
{
    private const int ActionMenuId = 59002;
    private const int ConnectCommandId = 62008;
    private const string RemoteComputer = "bwc-e2e-services-host";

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
            bool rootContext = HasRootContextCommand(run, driver);
            E2EResults.Record("services.connect.root-context-command", rootContext, "The root context menu exposes Connect to Another Computer.");

            bool actionCommand = HasActionCommand(driver);
            E2EResults.Record("services.connect.action-command", actionCommand, "Action exposes Connect to Another Computer.");

            bool dialogOpened = actionCommand && OpenConnectDialog(driver);
            bool browsePresent = dialogOpened && driver.WaitForElement("ServicesConnectBrowse", TimeSpan.FromSeconds(3)) is not null;
            bool injectedTargetReady = dialogOpened
                && driver.Invoke("ServicesConnectAnother")
                && string.Equals(driver.TextOf("ServicesConnectComputer"), RemoteComputer, StringComparison.Ordinal);
            bool remoteAccepted = injectedTargetReady
                && driver.Invoke("DialogPrimary")
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(10));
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

            bool localDialog = OpenConnectDialog(driver)
                && driver.Invoke("ServicesConnectLocal")
                && driver.Invoke("DialogPrimary")
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(10));
            bool localRestored = localDialog && ControlTestSupport.WaitUntil(
                () => HasNames(run, "Local only service") && HasRoot(run, ServicesRun.LocalRootName),
                TimeSpan.FromSeconds(10));
            E2EResults.Record(
                "services.connect.local-selection-restores-target",
                localRestored && run.SelectedServiceName().Length == 0 && run.Session.Window.Name == "Services",
                $"Selecting Local restores the local SCM, title, rows, and empty selection; title='{run.Session.Window.Name}'.");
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
            bool canceled = OpenConnectDialog(driver)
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

            bool invalidDialog = OpenConnectDialog(driver)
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

            bool retryDialog = OpenConnectDialog(driver)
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
            bool dialog = OpenConnectDialog(driver)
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

    private static bool OpenConnectDialog(EditingDriver driver)
    {
        try
        {
            driver.OpenMenu(ActionMenuId, ConnectCommandId);
            return driver.WaitForElement("ServicesConnectAnother", TimeSpan.FromSeconds(5)) is not null;
        }
        catch (InvalidOperationException)
        {
            _ = driver.TypeKeys("ESCAPE");
            return false;
        }
    }

    private static bool HasActionCommand(EditingDriver driver)
    {
        try
        {
            driver.OpenMenu(ActionMenuId);
            return driver.WaitForElement("MenuCommand_" + ConnectCommandId, TimeSpan.FromSeconds(3)) is not null;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        finally
        {
            _ = driver.TypeKeys("ESCAPE");
        }
    }

    private static bool HasRootContextCommand(ServicesRun run, EditingDriver driver)
    {
        AutomationElement? root = ControlTestSupport.FindRowByName(
            run.Session,
            ControlTestSupport.TreeControl,
            ControlType.TreeItem,
            ServicesRun.LocalRootName);
        if (root is null)
        {
            return false;
        }

        try
        {
            root.RightClick();
            return driver.WaitForElement("ContextMenuCommand_" + ConnectCommandId, TimeSpan.FromSeconds(3)) is not null;
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            _ = driver.TypeKeys("ESCAPE");
        }
    }

    private static bool HasRoot(ServicesRun run, string name) =>
        ControlTestSupport.FindRowByName(run.Session, ControlTestSupport.TreeControl, ControlType.TreeItem, name) is not null;

    private static bool HasNames(ServicesRun run, params string[] expected) =>
        run.ServiceNames().Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal), StringComparer.Ordinal);

    private static bool IsReadOperation(string operation) =>
        operation is "EnumerateServices" or "QueryServiceConfig" or "QueryServiceStatus";

    private static void AssertNoFailures(int checkStart, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"{message}:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
