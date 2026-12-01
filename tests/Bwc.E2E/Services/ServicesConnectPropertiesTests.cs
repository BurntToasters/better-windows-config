using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Services;

/// <summary>Proves Services Properties stays target-bound when V8 connects to a read-only remote fake.</summary>
[TestClass]
public sealed class ServicesConnectPropertiesTests
{
    private const int ActionMenuId = 59002;
    private const int ConnectCommandId = 62008;
    private const int PropertiesCommandId = 62009;
    private const string RemoteComputer = "bwc-e2e-properties-host";

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesConnect_PropertiesStayBoundToLocalAndRemoteTargets()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string sharedServiceName = $"BwcE2E-{GuiGate.Config.RunId}-1";
        const string localDisplayName = "Local Properties Fixture";
        const string remoteDisplayName = "Remote Properties Fixture";
        ServicesSandbox sandbox = ServicesSandbox.CreateWithRemote(
            "connect-properties",
            [new ServicesFixture(localDisplayName)
            {
                ServiceNameOverride = sharedServiceName,
                Description = "Local properties description",
                BinaryPath = "local-properties-service.exe",
                StartMode = "Manual",
                State = "Stopped",
            }],
            new ServicesRemoteComputerFixture(
                RemoteComputer,
                [new ServicesFixture(remoteDisplayName)
                {
                    ServiceNameOverride = sharedServiceName,
                    Description = "Remote properties description",
                    BinaryPath = "remote-properties-service.exe",
                    StartMode = "Manual",
                    State = "Stopped",
                }]));

        using (ServicesRun run = ServicesRun.Open("connect-properties", sandbox, RemoteComputer))
        using (var driver = new EditingDriver(run.Session))
        {
            bool actionConnect = HasActionConnectCommand(driver);
            bool rootContextConnect = HasRootContextConnectCommand(run, driver);
            bool commandIdsDistinct = ConnectCommandId != PropertiesCommandId;
            E2EResults.Record(
                "services.connect-properties.command-routes-distinct",
                actionConnect && rootContextConnect && commandIdsDistinct,
                $"Action and root-context Connect use {ConnectCommandId}; selected-service context Properties uses distinct id {PropertiesCommandId}.");

            bool localOpened = ServicesPropertiesTests.OpenPropertiesFromContextMenu(run, driver, localDisplayName);
            bool localData = localOpened
                && driver.IsForegroundOwnedDialog()
                && driver.TextOf("ServicesGeneralServiceName") == sharedServiceName
                && driver.TextOf("ServicesGeneralDisplayName") == localDisplayName
                && driver.TextOf("ServicesGeneralDescription") == "Local properties description"
                && driver.TextOf("ServicesGeneralBinaryPath") == "local-properties-service.exe";
            bool localWritable = localData
                && driver.WaitForElement("ServicesGeneralStartupType")?.IsEnabled == true
                && driver.WaitForElement("ServicesGeneralStartParameters")?.IsEnabled == true
                && driver.WaitForElement("ServicesPropertySheetApply")?.IsEnabled == false;
            bool localChoice = localWritable && ChooseStartupType(driver, "Automatic");
            bool localApplyEnabled = localChoice && WaitUntil(
                () => driver.WaitForElement("ServicesPropertySheetApply", TimeSpan.FromMilliseconds(100))?.IsEnabled == true,
                TimeSpan.FromSeconds(3));
            bool localApplied = localApplyEnabled && driver.Invoke("ServicesPropertySheetApply");
            bool localApplyCleared = localApplied && WaitUntil(
                () => driver.WaitForElement("ServicesPropertySheetApply", TimeSpan.FromMilliseconds(100))?.IsEnabled == false,
                TimeSpan.FromSeconds(3));
            bool localWriteRecorded = sandbox.JournalCalls().Any(call =>
                call.Operation == "ChangeServiceConfig"
                && call.ComputerName is null
                && string.Equals(call.ServiceName, sharedServiceName, StringComparison.Ordinal));
            bool localCanceled = localApplyCleared
                && driver.Invoke("ServicesPropertySheetCancel")
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "services.connect-properties.local-general-remains-writable",
                localWritable && localChoice && localApplyEnabled && localWriteRecorded && localCanceled,
                $"Local data={localData}, writable controls={localWritable}, choice/apply={localChoice}/{localApplyEnabled}, local write recorded={localWriteRecorded}, Cancel closed the sheet={localCanceled}.");

            bool connectDialog = actionConnect && OpenConnectDialog(driver);
            bool remoteChosen = connectDialog
                && driver.Invoke("ServicesConnectAnother")
                && string.Equals(driver.TextOf("ServicesConnectComputer"), RemoteComputer, StringComparison.Ordinal);
            bool remoteAccepted = remoteChosen
                && driver.Invoke("DialogPrimary")
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(10));
            string remoteRoot = $"Services (\\\\{RemoteComputer})";
            bool remoteView = remoteAccepted && ControlTestSupport.WaitUntil(
                () => HasRoot(run, remoteRoot)
                    && run.ServiceNames().Contains(remoteDisplayName, StringComparer.Ordinal)
                    && run.Session.Window.Name.Contains(remoteRoot, StringComparison.Ordinal),
                TimeSpan.FromSeconds(10));
            E2EResults.Record(
                "services.connect-properties.remote-target-shown",
                remoteView,
                $"The explicit target is committed before Properties opens; root='{remoteRoot}', title='{run.Session.Window.Name}'.");

            int writesBeforeRemoteProperties = sandbox.JournalCalls().Count(IsWriteOperation);
            bool remoteOpened = remoteView
                && ServicesPropertiesTests.OpenPropertiesFromContextMenu(run, driver, remoteDisplayName);
            bool remoteData = remoteOpened
                && driver.IsForegroundOwnedDialog()
                && driver.TextOf("ServicesGeneralServiceName") == sharedServiceName
                && driver.TextOf("ServicesGeneralDisplayName") == remoteDisplayName
                && driver.TextOf("ServicesGeneralDescription") == "Remote properties description"
                && driver.TextOf("ServicesGeneralBinaryPath") == "remote-properties-service.exe"
                && driver.TextOf("ServicesGeneralStatus") == "Stopped";
            bool remoteCommandsDisabled = remoteData
                && driver.WaitForElement("ServicesGeneralStartupType")?.IsEnabled == false
                && driver.WaitForElement("ServicesGeneralStartParameters")?.IsEnabled == false
                && driver.WaitForElement("ServicesGeneralStart")?.IsEnabled == false
                && driver.WaitForElement("ServicesGeneralStop")?.IsEnabled == false
                && driver.WaitForElement("ServicesGeneralPause")?.IsEnabled == false
                && driver.WaitForElement("ServicesGeneralResume")?.IsEnabled == false
                && driver.WaitForElement("ServicesPropertySheetApply")?.IsEnabled == false;
            bool remoteCancelReachable = remoteData
                && driver.WaitForElement("ServicesPropertySheetCancel")?.IsEnabled == true;
            bool remoteCanceled = remoteCancelReachable
                && driver.Invoke("ServicesPropertySheetCancel")
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            int writesAfterRemoteProperties = sandbox.JournalCalls().Count(IsWriteOperation);
            bool remoteViewRetained = remoteCanceled
                && HasRoot(run, remoteRoot)
                && run.ServiceNames().Contains(remoteDisplayName, StringComparer.Ordinal)
                && run.SelectedServiceName() == remoteDisplayName;
            E2EResults.Record(
                "services.connect-properties.remote-general-is-readable-and-read-only",
                remoteData && remoteCommandsDisabled && remoteCancelReachable,
                $"Target data={remoteData}, edit/action/Apply controls disabled={remoteCommandsDisabled}, Cancel enabled={remoteCancelReachable}.");
            E2EResults.Record(
                "services.connect-properties.remote-cancel-keeps-target",
                remoteCanceled && remoteViewRetained && writesAfterRemoteProperties == writesBeforeRemoteProperties,
                $"Cancel closed the remote sheet and retained its selected target={remoteViewRetained}; write count before/after={writesBeforeRemoteProperties}/{writesAfterRemoteProperties}.");
        }

        IReadOnlyList<ServicesJournalCall> calls = sandbox.JournalCalls();
        int firstRemoteCall = Array.FindIndex(
            calls.ToArray(),
            call => string.Equals(call.ComputerName, RemoteComputer, StringComparison.Ordinal));
        bool localGeneralWriteOnly = calls.Any(call =>
                call.Operation == "ChangeServiceConfig"
                && call.ComputerName is null
                && string.Equals(call.ServiceName, sharedServiceName, StringComparison.Ordinal))
            && calls.All(call => IsReadOperation(call.Operation)
                || call.Operation == "ChangeServiceConfig"
                    && call.ComputerName is null
                    && string.Equals(call.ServiceName, sharedServiceName, StringComparison.Ordinal));
        bool targetBoundReads = firstRemoteCall > 0
            && calls.Take(firstRemoteCall).Any(call => call.ComputerName is null && call.Operation == "EnumerateServices")
            && calls.Skip(firstRemoteCall).All(call =>
                string.Equals(call.ComputerName, RemoteComputer, StringComparison.Ordinal)
                && IsReadOperation(call.Operation)
                && (call.Operation == "EnumerateServices"
                    ? call.ServiceName is null
                    : string.Equals(call.ServiceName, sharedServiceName, StringComparison.Ordinal)));
        E2EResults.Record(
            "services.connect-properties.journal-target-bound-no-remote-write",
            localGeneralWriteOnly && targetBoundReads,
            $"Local General made the only allowed configuration write; all post-switch reads target '{RemoteComputer}' and the overlapping service identity. remoteIndex={firstRemoteCall}, operations=[{string.Join(", ", calls.Select(call => $"{call.Operation}@{call.ComputerName ?? "local"}"))}].");

        string evidence = sandbox.PublishEvidence("connect-properties");
        E2EResults.Record(
            "services.connect-properties.evidence",
            Directory.Exists(evidence),
            $"Local/remote seeds and exact-target journal are saved at {evidence}.");
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Connect and Properties checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private static bool HasActionConnectCommand(EditingDriver driver)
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

    private static bool HasRootContextConnectCommand(ServicesRun run, EditingDriver driver)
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

    private static bool HasRoot(ServicesRun run, string name) =>
        ControlTestSupport.FindRowByName(run.Session, ControlTestSupport.TreeControl, ControlType.TreeItem, name) is not null;

    private static bool ChooseStartupType(EditingDriver driver, string choice)
    {
        try
        {
            AutomationElement? control = driver.WaitForElement("ServicesGeneralStartupType");
            control?.AsComboBox().Select(choice);
            return control?.AsComboBox().SelectedItem?.Name == choice;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        do
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(100);
        }
        while (DateTime.UtcNow < deadline);

        return condition();
    }

    private static bool IsReadOperation(string operation) =>
        operation is "EnumerateServices" or "QueryServiceConfig" or "QueryServiceStatus";

    private static bool IsWriteOperation(ServicesJournalCall call) => !IsReadOperation(call.Operation);
}
