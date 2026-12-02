using System.Text.Json.Nodes;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Services;

/// <summary>Proves Services Properties stays target-bound when a read-only remote fake is selected.</summary>
[TestClass]
public sealed class ServicesConnectPropertiesTests
{
    private const int ActionMenuId = 59002;
    private const int ConnectCommandId = 62008;
    private const int PropertiesCommandId = 62009;
    private const string RemoteComputer = "bwc-e2e-properties-host";
    private const string RemoteDependencyDisplayName = "Remote-Only Dependency Fixture";
    private static readonly string[] ObsoleteLogOnControlIds =
    [
        "ServicesLogOnProfilesHelp",
        "ServicesLogOnProfiles",
        "ServicesLogOnProfilesUnavailable",
        "ServicesLogOnEnable",
        "ServicesLogOnDisable",
    ];

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesConnect_PropertiesStayBoundToLocalAndRemoteTargets()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string sharedServiceName = $"BwcE2E-{GuiGate.Config.RunId}-1";
        string remoteDependencyServiceName = $"BwcE2E-{GuiGate.Config.RunId}-remote-dependency";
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
                    DependsOn = [remoteDependencyServiceName],
                },
                new ServicesFixture(RemoteDependencyDisplayName)
                {
                    ServiceNameOverride = remoteDependencyServiceName,
                    Description = "Remote-only dependency description",
                    BinaryPath = "remote-dependency-service.exe",
                    StartMode = "Manual",
                    State = "Stopped",
                }]));
        SeedRemoteRecovery(sandbox);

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
            string expectedRemoteCaption = $"{remoteDisplayName} Properties ({RemoteComputer})";
            string remoteCaption = remoteOpened ? Win32.TitleOf(Win32.GetForegroundWindow()) : string.Empty;
            bool remoteCaptionMatches = remoteOpened
                && driver.IsForegroundOwnedDialog()
                && string.Equals(remoteCaption, expectedRemoteCaption, StringComparison.Ordinal);
            E2EResults.Record(
                "services.connect-properties.remote-caption-target-bound",
                remoteCaptionMatches,
                $"Owned remote Properties caption='{remoteCaption}', expected target-aware caption='{expectedRemoteCaption}'.");
            bool remoteData = remoteOpened
                && remoteCaptionMatches
                && driver.IsForegroundOwnedDialog()
                && driver.TextOf("ServicesGeneralServiceName") == sharedServiceName
                && driver.TextOf("ServicesGeneralDisplayName") == remoteDisplayName
                && driver.TextOf("ServicesGeneralDescription") == "Remote properties description"
                && driver.TextOf("ServicesGeneralBinaryPath") == "remote-properties-service.exe"
                && driver.TextOf("ServicesGeneralStatus") == "Stopped"
                && driver.WaitForElement("ServicesGeneralStartupType")?.AsComboBox().SelectedItem?.Name == "Manual";
            bool remoteCommandsDisabled = remoteData
                && driver.WaitForElement("ServicesGeneralStartupType")?.IsEnabled == false
                && driver.WaitForElement("ServicesGeneralStartParameters")?.IsEnabled == false
                && driver.WaitForElement("ServicesGeneralStart")?.IsEnabled == false
                && driver.WaitForElement("ServicesGeneralStop")?.IsEnabled == false
                && driver.WaitForElement("ServicesGeneralPause")?.IsEnabled == false
                && driver.WaitForElement("ServicesGeneralResume")?.IsEnabled == false
                && driver.WaitForElement("ServicesPropertySheetApply")?.IsEnabled == false;
            E2EResults.Record(
                "services.connect-properties.remote-general-is-readable-and-read-only",
                remoteData && remoteCommandsDisabled,
                $"Target data={remoteData}, the same-named remote service remains Manual after the local edit, and edit/action/Apply controls disabled={remoteCommandsDisabled}.");

            bool remoteLogOnSelected = remoteData && SelectPropertyPage(driver, 1);
            string[] logOnControlIds =
            [
                "ServicesLogOnLocalSystem",
                "ServicesLogOnThisAccount",
                "ServicesLogOnInteractDesktop",
                "ServicesLogOnAccount",
                "ServicesLogOnBrowse",
                "ServicesLogOnPassword",
                "ServicesLogOnConfirmPassword",
            ];
            bool remoteLogOnObsoleteControlsAbsent = remoteLogOnSelected
                && ObsoleteLogOnControlIds.All(id => driver.WaitForElement(id, TimeSpan.FromMilliseconds(100)) is null);
            bool remoteLogOnReadOnly = remoteLogOnSelected
                && remoteLogOnObsoleteControlsAbsent
                && logOnControlIds.All(id => driver.WaitForElement(id)?.IsEnabled == false)
                && IsSelected(driver.WaitForElement("ServicesLogOnThisAccount"), expected: true)
                && driver.TextOf("ServicesLogOnAccount") == @"NT AUTHORITY\LocalService"
                && driver.WaitForElement("ServicesPropertySheetApply")?.IsEnabled == false;
            E2EResults.Record(
                "services.connect-properties.remote-logon-obsolete-controls-absent",
                remoteLogOnObsoleteControlsAbsent,
                $"Selected remote Log On page={remoteLogOnSelected}, hardware-profile and Enable/Disable controls absent={remoteLogOnObsoleteControlsAbsent}.");
            E2EResults.Record(
                "services.connect-properties.remote-logon-is-readable-and-read-only",
                remoteLogOnReadOnly,
                $"Log On selected={remoteLogOnSelected}, seeded service identity visible and controls disabled={remoteLogOnReadOnly}, Apply remains disabled={driver.WaitForElement("ServicesPropertySheetApply")?.IsEnabled == false}.");

            bool remoteRecoverySelected = remoteLogOnReadOnly && SelectPropertyPage(driver, 2);
            string[] recoveryControlIds =
            [
                "ServicesRecoveryFirstAction",
                "ServicesRecoverySecondAction",
                "ServicesRecoverySubsequentAction",
                "ServicesRecoveryResetPeriod.Text",
                "ServicesRecoveryRestartDelay.Text",
                "ServicesRecoveryRunOnNonCrash",
                "ServicesRecoveryComputerOptions",
                "ServicesRecoveryProgram",
                "ServicesRecoveryBrowse",
                "ServicesRecoveryParameters",
                "ServicesRecoveryAppendFailureCount",
            ];
            bool remoteRecoveryValuesVisible = remoteRecoverySelected
                && driver.WaitForElement("ServicesRecoveryFirstAction")?.AsComboBox().SelectedItem?.Name == "Restart the Service"
                && driver.WaitForElement("ServicesRecoverySecondAction")?.AsComboBox().SelectedItem?.Name == "Run a Program"
                && driver.WaitForElement("ServicesRecoverySubsequentAction")?.AsComboBox().SelectedItem?.Name == "Take No Action"
                && driver.TextOf("ServicesRecoveryResetPeriod.Text") == "1"
                && driver.TextOf("ServicesRecoveryRestartDelay.Text") == "1"
                && driver.TextOf("ServicesRecoveryProgram") == "remote-recovery-fixture.exe"
                && driver.TextOf("ServicesRecoveryParameters") == "/remote-read-only"
                && driver.WaitForElement("ServicesRecoveryRunOnNonCrash")?.AsCheckBox().IsChecked == true;
            bool remoteRecoveryReadOnly = remoteRecoveryValuesVisible
                && recoveryControlIds.All(id => driver.WaitForElement(id)?.IsEnabled == false)
                && driver.WaitForElement("ServicesPropertySheetApply")?.IsEnabled == false;
            E2EResults.Record(
                "services.connect-properties.remote-recovery-is-readable-and-read-only",
                remoteRecoveryReadOnly,
                $"Seeded recovery values visible={remoteRecoveryValuesVisible}, all recovery controls and Apply disabled={remoteRecoveryReadOnly}.");

            IReadOnlyList<ServicesJournalCall> callsBeforeDependencies = sandbox.JournalCalls();
            bool remoteDependenciesSelected = remoteRecoveryReadOnly && SelectPropertyPage(driver, 3);
            AutomationElement? prerequisites = driver.WaitForElement("ServicesDependenciesPrerequisites", TimeSpan.FromSeconds(5));
            bool remoteOnlyDependencyVisible = remoteDependenciesSelected && WaitUntil(
                () => FindTreeItem(prerequisites, RemoteDependencyDisplayName) is not null,
                TimeSpan.FromSeconds(5));
            IReadOnlyList<ServicesJournalCall> callsAfterDependencies = sandbox.JournalCalls();
            ServicesJournalCall[] dependencyDelta = callsAfterDependencies.Skip(callsBeforeDependencies.Count).ToArray();
            bool dependencyReadsBoundToRemote = dependencyDelta.Length >= 2
                && dependencyDelta.All(call =>
                    string.Equals(call.ComputerName, RemoteComputer, StringComparison.Ordinal)
                    && IsReadOperation(call.Operation)
                    && (string.Equals(call.ServiceName, sharedServiceName, StringComparison.Ordinal)
                        || string.Equals(call.ServiceName, remoteDependencyServiceName, StringComparison.Ordinal)))
                && dependencyDelta.Any(call => call.Operation == "EnumDependentServices"
                    && string.Equals(call.ServiceName, sharedServiceName, StringComparison.Ordinal))
                && dependencyDelta.Any(call => call.Operation == "QueryServiceConfig"
                    && string.Equals(call.ServiceName, remoteDependencyServiceName, StringComparison.Ordinal));
            E2EResults.Record(
                "services.connect-properties.remote-dependencies-read-selected-target",
                remoteDependenciesSelected && remoteOnlyDependencyVisible && dependencyReadsBoundToRemote,
                $"Dependencies selected={remoteDependenciesSelected}, remote-only label visible={remoteOnlyDependencyVisible}, fresh page reads target-bound={dependencyReadsBoundToRemote}, delta=[{string.Join(", ", dependencyDelta.Select(call => $"{call.Operation}:{call.ServiceName}@{call.ComputerName ?? "local"}"))}].");

            bool remoteCancelReachable = driver.WaitForElement("ServicesPropertySheetCancel")?.IsEnabled == true;
            bool remoteCanceled = remoteCancelReachable
                && driver.Invoke("ServicesPropertySheetCancel")
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            int writesAfterRemoteProperties = sandbox.JournalCalls().Count(IsWriteOperation);
            bool remoteViewRetained = remoteCanceled
                && HasRoot(run, remoteRoot)
                && run.ServiceNames().Contains(remoteDisplayName, StringComparer.Ordinal)
                && run.SelectedServiceName() == remoteDisplayName;
            E2EResults.Record(
                "services.connect-properties.remote-cancel-keeps-target",
                remoteCancelReachable && remoteCanceled && remoteViewRetained && writesAfterRemoteProperties == writesBeforeRemoteProperties,
                $"Cancel enabled={remoteCancelReachable}, closed the remote sheet and retained its selected target={remoteViewRetained}; write count before/after={writesBeforeRemoteProperties}/{writesAfterRemoteProperties}.");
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
                    : string.Equals(call.ServiceName, sharedServiceName, StringComparison.Ordinal)
                        || string.Equals(call.ServiceName, remoteDependencyServiceName, StringComparison.Ordinal)));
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

    private static void SeedRemoteRecovery(ServicesSandbox sandbox)
    {
        JsonObject seed = JsonNode.Parse(File.ReadAllText(sandbox.SeedPath))?.AsObject()
            ?? throw new InvalidDataException("The Services fixture seed did not contain a JSON object.");
        JsonObject remoteComputers = seed["remoteComputers"]?.AsObject()
            ?? throw new InvalidDataException("The Services fixture seed did not contain remote computers.");
        JsonObject remoteComputer = remoteComputers[RemoteComputer]?.AsObject()
            ?? throw new InvalidDataException("The Services fixture seed did not contain the selected remote computer.");
        JsonArray services = remoteComputer["services"]?.AsArray()
            ?? throw new InvalidDataException("The remote Services fixture seed did not contain services.");
        JsonObject selectedService = services[0]?.AsObject()
            ?? throw new InvalidDataException("The selected remote Services fixture was not an object.");
        selectedService["recovery"] = new JsonObject
        {
            ["actions"] = new JsonArray(
                new JsonObject { ["kind"] = "RestartService", ["delayMs"] = 60_000 },
                new JsonObject { ["kind"] = "RunCommand", ["delayMs"] = 0 },
                new JsonObject { ["kind"] = "None", ["delayMs"] = 0 }),
            ["resetPeriodMs"] = 86_400_000,
            ["command"] = "remote-recovery-fixture.exe /remote-read-only",
            ["rebootMessage"] = "Remote recovery fixture message",
            ["runActionsOnNonCrashFailures"] = true,
        };
        File.WriteAllText(sandbox.SeedPath, seed.ToJsonString());
    }

    private static AutomationElement? FindTreeItem(AutomationElement? tree, string name) =>
        tree?.FindAllDescendants(cf => cf.ByControlType(ControlType.TreeItem))
            .FirstOrDefault(element => string.Equals(element.Name, name, StringComparison.Ordinal));

    private static bool IsSelected(AutomationElement? element, bool expected) =>
        element?.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == expected;

    private static bool SelectPropertyPage(EditingDriver driver, int index)
    {
        AutomationElement? tab = driver.WaitForElement("ClassicDialogTab_" + index, TimeSpan.FromSeconds(3));
        if (tab?.Patterns.SelectionItem.IsSupported != true)
        {
            return false;
        }

        try
        {
            tab.Patterns.SelectionItem.Pattern.Select();
            return WaitUntil(
                () => driver.WaitForElement("ClassicDialogTab_" + index, TimeSpan.FromMilliseconds(100))?
                    .Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true,
                TimeSpan.FromSeconds(3));
        }
        catch (Exception)
        {
            return false;
        }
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
        operation is "EnumerateServices" or "QueryServiceConfig" or "QueryServiceStatus" or "QueryServiceFailureActions" or "EnumDependentServices";

    private static bool IsWriteOperation(ServicesJournalCall call) => !IsReadOperation(call.Operation);
}
