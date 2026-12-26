using System.Text.Json;
using Bwc.E2E.Dialogs;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Services;

/// <summary>End-to-end checks for the Services Properties sheet and General page.</summary>
[TestClass]
public sealed class ServicesPropertiesTests
{
    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_GeneralAppliesCommandsAndCancelDiscardsEdits()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-general",
            new ServicesFixture("Property Fixture"));
        const string startParameter = "e2e-general-parameter-47";
        WritePropertiesSeed(sandbox);

        using (ServicesRun run = ServicesRun.Open("properties-general", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = OpenProperties(run, driver, "Property Fixture");
            AutomationElement? serviceName = driver.WaitForElement("ServicesGeneralServiceName", TimeSpan.FromSeconds(3));
            E2EResults.Record(
                "services.properties.general-opens-by-double-click",
                opened && serviceName is not null,
                $"double-click opened the General page={serviceName is not null}.");

            bool serviceNameMatches = driver.TextOf("ServicesGeneralServiceName") == sandbox.ServiceNames[0];
            bool displayNameMatches = driver.TextOf("ServicesGeneralDisplayName") == "Property Fixture";
            bool descriptionMatches = driver.TextOf("ServicesGeneralDescription") == "Description for Properties E2E";
            bool binaryPathMatches = driver.TextOf("ServicesGeneralBinaryPath") == "fixture-property-service.exe";
            bool statusMatches = driver.WaitForElement("ServicesGeneralStatus")?.Name == "Stopped";
            bool startupMatches = driver.WaitForElement("ServicesGeneralStartupType")?.AsComboBox().SelectedItem?.Name == "Manual";
            bool fieldsMatch = serviceNameMatches && displayNameMatches && descriptionMatches
                && binaryPathMatches && statusMatches && startupMatches;
            E2EResults.Record(
                "services.properties.general-fields",
                fieldsMatch,
                $"Service/display/description/path/status/startup match={serviceNameMatches}/{displayNameMatches}/{descriptionMatches}/{binaryPathMatches}/{statusMatches}/{startupMatches}.");

            AutomationElement? startHelp = driver.WaitForElement("ServicesGeneralStartHelp");
            AutomationElement? startParametersLabel = driver.WaitForElement("ServicesGeneralStartParametersLabel");
            System.Drawing.Rectangle helpBounds = startHelp?.BoundingRectangle ?? System.Drawing.Rectangle.Empty;
            System.Drawing.Rectangle parameterLabelBounds = startParametersLabel?.BoundingRectangle ?? System.Drawing.Rectangle.Empty;
            bool helpWrapReserved = startHelp is not null
                && driver.TextOf("ServicesGeneralStartHelp") == "You can specify the start parameters that apply when you start the service from here."
                && helpBounds.Height >= 32
                && parameterLabelBounds.Top >= helpBounds.Bottom - 2;
            string generalHelpScreenshot = E2EResults.CaptureScreenshot("services-properties.general-help-wrap-144dpi", run.Session);
            E2EResults.Record(
                "services.properties.general-help-wraps-before-parameters",
                helpWrapReserved && File.Exists(generalHelpScreenshot),
                $"Full help text has a two-line-height area before Start parameters={helpWrapReserved}; settled screenshot={generalHelpScreenshot}.");

            bool applyStartsDisabled = driver.WaitForElement("ServicesPropertySheetApply")?.IsEnabled == false;
            bool startupSelected = Choose(driver, "ServicesGeneralStartupType", "Automatic (Delayed Start)");
            bool applyEnabled = WaitUntil(
                () => driver.WaitForElement("ServicesPropertySheetApply", TimeSpan.FromMilliseconds(100))?.IsEnabled == true,
                TimeSpan.FromSeconds(3));
            E2EResults.Record(
                "services.properties.general-dirty-tracking",
                applyStartsDisabled && startupSelected && applyEnabled,
                $"Apply starts disabled={applyStartsDisabled}, startup choice accepted={startupSelected}, enabled after edit={applyEnabled}.");

            bool applied = driver.Invoke("ServicesPropertySheetApply");
            bool applyCleared = WaitUntil(
                () => driver.WaitForElement("ServicesPropertySheetApply", TimeSpan.FromMilliseconds(100))?.IsEnabled == false,
                TimeSpan.FromSeconds(3));
            bool configurationWrite = WaitUntil(
                () => sandbox.JournalOperations().Contains("ChangeServiceConfig", StringComparer.Ordinal),
                TimeSpan.FromSeconds(3));
            E2EResults.Record(
                "services.properties.general-apply",
                applied && applyCleared && configurationWrite,
                $"Apply invoked={applied}, Apply cleared={applyCleared}, fake configuration write recorded={configurationWrite}.");

            bool parametersEntered = driver.SetText("ServicesGeneralStartParameters", startParameter);
            bool startEnabled = driver.WaitForElement("ServicesGeneralStart")?.IsEnabled == true;
            bool stopInitiallyDisabled = driver.WaitForElement("ServicesGeneralStop")?.IsEnabled == false;
            bool startInvoked = driver.Invoke("ServicesGeneralStart");
            bool running = WaitUntil(
                () => driver.WaitForElement("ServicesGeneralStatus", TimeSpan.FromMilliseconds(100))?.Name == "Running",
                TimeSpan.FromSeconds(10));
            bool parametersCleared = driver.SetText("ServicesGeneralStartParameters", string.Empty);
            E2EResults.Record(
                "services.properties.general-start-parameters",
                parametersEntered && parametersCleared && startEnabled && stopInitiallyDisabled && startInvoked && running
                    && sandbox.JournalOperations().Contains("StartService", StringComparer.Ordinal),
                $"Start parameters entered/cleared={parametersEntered}/{parametersCleared}, Start enabled={startEnabled}, Stop initially disabled={stopInitiallyDisabled}, Start invoked={startInvoked}, status became Running={running}.");

            bool pauseInvoked = driver.Invoke("ServicesGeneralPause");
            bool paused = WaitUntil(
                () => driver.WaitForElement("ServicesGeneralStatus", TimeSpan.FromMilliseconds(100))?.Name == "Paused",
                TimeSpan.FromSeconds(10));
            bool resumeEnabled = driver.WaitForElement("ServicesGeneralResume")?.IsEnabled == true;
            bool resumeInvoked = driver.Invoke("ServicesGeneralResume");
            bool resumed = WaitUntil(
                () => driver.WaitForElement("ServicesGeneralStatus", TimeSpan.FromMilliseconds(100))?.Name == "Running",
                TimeSpan.FromSeconds(10));
            bool stopInvoked = driver.Invoke("ServicesGeneralStop");
            bool stopped = WaitUntil(
                () => driver.WaitForElement("ServicesGeneralStatus", TimeSpan.FromMilliseconds(100))?.Name == "Stopped",
                TimeSpan.FromSeconds(10));
            int controlCalls = sandbox.JournalOperations().Count(operation => operation == "ControlService");
            E2EResults.Record(
                "services.properties.general-control-buttons",
                pauseInvoked && paused && resumeEnabled && resumeInvoked && resumed && stopInvoked && stopped && controlCalls == 3,
                $"Pause={paused}, Resume={resumed}, Stop={stopped}, ControlService calls={controlCalls}.");

            string journal = File.ReadAllText(sandbox.JournalPath);
            E2EResults.Record(
                "services.properties.general-parameter-not-journaled",
                !journal.Contains(startParameter, StringComparison.Ordinal),
                "The fake SCM journal does not serialize the start parameter text.");

            int configurationWritesBeforeCancel = sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig");
            bool sheetOpenForCancel = driver.WaitForElement("ServicesGeneralServiceName") is not null;
            bool canceledEdit = sheetOpenForCancel
                && Choose(driver, "ServicesGeneralStartupType", "Disabled")
                && driver.Invoke("ServicesPropertySheetCancel")
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            int configurationWritesAfterCancel = sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig");
            bool reopenedAfterCancel = canceledEdit && OpenProperties(run, driver, "Property Fixture");
            bool canceledValueNotPersisted = reopenedAfterCancel
                && driver.WaitForElement("ServicesGeneralStartupType")?.AsComboBox().SelectedItem?.Name == "Automatic (Delayed Start)";
            bool reopenedSheetClosed = canceledValueNotPersisted
                && driver.Invoke("ServicesPropertySheetCancel")
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "services.properties.general-cancel-discards",
                sheetOpenForCancel && canceledEdit && configurationWritesAfterCancel == configurationWritesBeforeCancel
                    && canceledValueNotPersisted && reopenedSheetClosed,
                $"sheet open for Cancel={sheetOpenForCancel}, canceled edit={canceledEdit}, configuration writes before/after={configurationWritesBeforeCancel}/{configurationWritesAfterCancel}, prior startup value persisted={canceledValueNotPersisted}, reopened sheet closed={reopenedSheetClosed}.");
        }

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Properties General failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_GeneralStopConfirmsAndStopsDependentsFirst()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-general-stop-dependents",
            new ServicesFixture("Property Root")
            {
                State = "Running",
                StartMode = "Manual",
                Accepts = ["Stop"],
            },
            new ServicesFixture("Property Dependent")
            {
                State = "Running",
                StartMode = "Manual",
                Accepts = ["Stop"],
                DependsOn = [$"BwcE2E-{GuiGate.Config.RunId}-1"],
            });

        using (ServicesRun run = ServicesRun.Open("properties-general-stop-dependents", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = OpenProperties(run, driver, "Property Root");
            bool dirty = opened && Choose(driver, "ServicesGeneralStartupType", "Automatic")
                && WaitUntil(
                    () => driver.WaitForElement("ServicesPropertySheetApply", TimeSpan.FromMilliseconds(100))?.IsEnabled == true,
                    TimeSpan.FromSeconds(3));
            bool invoked = dirty && driver.Invoke("ServicesGeneralStop");
            bool prompt = invoked && driver.WaitForElement("ServicesStopDependentsText", TimeSpan.FromSeconds(10)) is not null;
            bool declined = prompt && driver.Invoke("DialogSecondary")
                && WaitUntil(
                    () => driver.WaitForElement("ServicesStopDependentsText", TimeSpan.FromMilliseconds(100)) is null,
                    TimeSpan.FromSeconds(5));
            IReadOnlyList<ServicesJournalCall> afterDecline = sandbox.JournalCalls();
            bool noWrites = !afterDecline.Any(call => call.Operation == "ControlService");
            bool sheetPreservedAfterDecline = driver.WaitForElement("ServicesGeneralServiceName") is not null
                && driver.WaitForElement("ServicesPropertySheetApply")?.IsEnabled == true;
            E2EResults.Record(
                "services.properties.general-stop-decline-preserves-sheet",
                opened && dirty && prompt && declined && noWrites && sheetPreservedAfterDecline,
                $"Open={opened}, dirty={dirty}, prompt={prompt}, declined={declined}, control writes={afterDecline.Count(call => call.Operation == "ControlService")}, sheet and Apply remain={sheetPreservedAfterDecline}.");

            bool invokedAgain = driver.Invoke("ServicesGeneralStop");
            bool promptAgain = invokedAgain && driver.WaitForElement("ServicesStopDependentsText", TimeSpan.FromSeconds(10)) is not null;
            bool accepted = promptAgain && driver.Invoke("DialogPrimary");
            bool progressCompleted = accepted && WaitUntil(
                () => driver.WaitForElement("ProgressTitle", TimeSpan.FromMilliseconds(100)) is null
                    && driver.WaitForElement("ServicesGeneralStatus", TimeSpan.FromMilliseconds(100))?.Name == "Stopped",
                TimeSpan.FromSeconds(15));
            bool stillOpenAndDirty = driver.WaitForElement("ServicesGeneralServiceName") is not null
                && driver.WaitForElement("ServicesPropertySheetApply")?.IsEnabled == true;
            IReadOnlyList<string> stopped = sandbox.JournalCalls()
                .Where(call => call.Operation == "ControlService")
                .Select(call => call.ServiceName ?? string.Empty)
                .ToArray();
            bool leafFirst = stopped.SequenceEqual([sandbox.ServiceNames[1], sandbox.ServiceNames[0]], StringComparer.Ordinal);
            E2EResults.Record(
                "services.properties.general-stop-accepted-dependent-order",
                progressCompleted && stillOpenAndDirty && leafFirst,
                $"Accepted={accepted}, progress completed={progressCompleted}, sheet and Apply remain={stillOpenAndDirty}, leaf-first={leafFirst}.");
            bool canceledAfterStop = CancelOwnedSheetWithoutWrites(sandbox, driver, out string cancelDetail);
            E2EResults.Record(
                "services.properties.general-stop-cancel-closes-without-writes",
                canceledAfterStop,
                $"The dirty sheet canceled explicitly after the dependent Stop; {cancelDetail}.");
        }

        string evidence = sandbox.PublishEvidence("properties-general-stop-dependents");
        E2EResults.Record(
            "services.properties.general-stop-evidence",
            Directory.Exists(evidence),
            $"Seed and fake SCM journal evidence: {evidence}.");
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Properties dependent Stop failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_OpensFromToolbarAndContextMenu()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-entry-routes",
            new ServicesFixture("Route Fixture"));

        using (ServicesRun run = ServicesRun.Open("properties-entry-routes", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool selected = run.SelectService("Route Fixture");
            bool toolbarEnabled = selected && run.ToolbarEnabled("Properties");
            bool toolbarInvoked = toolbarEnabled && run.InvokeToolbar("Properties");
            bool toolbarOpened = toolbarInvoked
                && driver.WaitForElement("ServicesGeneralServiceName", TimeSpan.FromSeconds(5)) is not null
                && driver.IsForegroundOwnedDialog();
            bool toolbarClosed = toolbarOpened
                && driver.Invoke("ServicesPropertySheetCancel")
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));

            bool contextInvoked = selected && OpenPropertiesFromContextMenu(run, driver, "Route Fixture");
            bool contextOpened = contextInvoked
                && driver.WaitForElement("ServicesGeneralServiceName", TimeSpan.FromSeconds(5)) is not null;
            bool contextClosed = contextOpened
                && driver.Invoke("ServicesPropertySheetCancel")
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "services.properties.entry-routes",
                toolbarOpened && toolbarClosed && contextOpened && contextClosed,
                $"Toolbar opened/closed={toolbarOpened}/{toolbarClosed}, context menu opened/closed={contextOpened}/{contextClosed}.");
        }

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Properties entry routes failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_FailedActionReleasesBusyGuardAndKeepsSheetUsable()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-action-error",
            new ServicesFixture("Action Error Fixture") { StartError = 5 });
        WritePropertiesSeed(sandbox, startError: 5);

        using (ServicesRun run = ServicesRun.Open("properties-action-error", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = OpenProperties(run, driver, "Action Error Fixture");
            bool firstInvoked = opened && driver.Invoke("ServicesGeneralStart");
            bool firstError = firstInvoked && driver.WaitForElement("ServicesOperationErrorText", TimeSpan.FromSeconds(10)) is not null;
            bool firstDismissed = firstError && DismissNestedMessage(driver, "ServicesOperationErrorText");
            bool sheetAfterFirst = firstDismissed && driver.WaitForElement("ServicesGeneralStart") is not null;

            bool secondInvoked = sheetAfterFirst && driver.Invoke("ServicesGeneralStart");
            bool secondError = secondInvoked && driver.WaitForElement("ServicesOperationErrorText", TimeSpan.FromSeconds(10)) is not null;
            bool secondDismissed = secondError && DismissNestedMessage(driver, "ServicesOperationErrorText");
            bool sheetAfterSecond = secondDismissed && driver.WaitForElement("ServicesGeneralStart") is not null;
            int startWrites = sandbox.JournalOperations().Count(operation => operation == "StartService");
            E2EResults.Record(
                "services.properties.action-error-cleans-busy-guard",
                opened && firstInvoked && firstError && firstDismissed && sheetAfterFirst
                    && secondInvoked && secondError && secondDismissed && sheetAfterSecond && startWrites == 2,
                $"First invoked/error/dismissed/sheet={firstInvoked}/{firstError}/{firstDismissed}/{sheetAfterFirst}, " +
                $"second invoked/error/dismissed/sheet={secondInvoked}/{secondError}/{secondDismissed}/{sheetAfterSecond}, " +
                $"start writes={startWrites}.");

            bool canceled = sheetAfterSecond && driver.Invoke("ServicesPropertySheetCancel");
            bool closed = canceled && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            E2EResults.Record("services.properties.action-error-sheet-closes", closed, $"The action-error sheet closes after both failures; closed={closed}.");
        }

        string evidence = sandbox.PublishEvidence("properties-action-error");
        E2EResults.Record("services.properties.action-error-evidence", Directory.Exists(evidence), $"Seed and journal evidence: {evidence}.");
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Properties action error checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_PageMnemonicIsUniqueAndFrameApplyStillWorks()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create("properties-page-mnemonics", new ServicesFixture("Mnemonic Fixture"));
        WritePropertiesSeed(sandbox, account: "LocalSystem");

        using (ServicesRun run = ServicesRun.Open("properties-page-mnemonics", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool selected = run.SelectService("Mnemonic Fixture");
            bool opened = selected && run.InvokeToolbar("Properties")
                && driver.WaitForElement("ServicesGeneralServiceName", TimeSpan.FromSeconds(10)) is not null;
            bool logOnSelected = opened && SelectPropertyPage(driver, 1);
            bool startsUnchecked = IsToggled(driver.WaitForElement("ServicesLogOnInteractDesktop"), expected: false);
            bool foreground = logOnSelected && driver.IsForegroundOwnedDialog();
            bool pageAccessKeySent = foreground && ClassicDialogTests.SendAltLetter('S');
            bool pageAccessKeyWorked = pageAccessKeySent && WaitUntil(
                () => IsToggled(driver.WaitForElement("ServicesLogOnInteractDesktop"), expected: true),
                TimeSpan.FromSeconds(3));
            bool dirtyApplyEnabled = pageAccessKeyWorked && driver.WaitForElement("ServicesPropertySheetApply")?.IsEnabled == true;
            bool frameAccessKeySent = dirtyApplyEnabled && ClassicDialogTests.SendAltLetter('A');
            bool applyCompleted = frameAccessKeySent && WaitUntil(
                () => driver.WaitForElement("ServicesPropertySheetApply", TimeSpan.FromMilliseconds(100))?.IsEnabled == false
                    && sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig") == 1,
                TimeSpan.FromSeconds(5));
            bool checkboxStayedChecked = IsToggled(driver.WaitForElement("ServicesLogOnInteractDesktop"), expected: true);
            E2EResults.Record(
                "services.properties.unique-page-mnemonic-and-frame-apply",
                opened && logOnSelected && startsUnchecked && pageAccessKeyWorked && dirtyApplyEnabled
                    && frameAccessKeySent && applyCompleted && checkboxStayedChecked,
                $"Alt+S toggles the active Log On checkbox, while Alt+A applies that dirty page; foreground={foreground}, page access key={pageAccessKeyWorked}, frame Apply completed={applyCompleted}, checkbox retained={checkboxStayedChecked}.");

            bool canceled = opened && driver.Invoke("ServicesPropertySheetCancel");
            bool closed = canceled && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            E2EResults.Record("services.properties.page-mnemonic-cancel", closed, $"The sheet closes without applying the mnemonic edit; closed={closed}.");
        }

        string evidence = sandbox.PublishEvidence("properties-page-mnemonics");
        E2EResults.Record("services.properties.page-mnemonic-evidence", Directory.Exists(evidence), $"Seed and journal evidence: {evidence}.");
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Properties page mnemonic checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_LogOnBrowsePickerCancellationKeepsDraft()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-logon-picker-cancel",
            new ServicesFixture("Picker Cancel Fixture"));
        const string initialAccount = "NT AUTHORITY\\LocalService";
        WritePropertiesSeed(sandbox, account: initialAccount);

        using (ServicesRun run = ServicesRun.Open(
                   "properties-logon-picker-cancel",
                   sandbox,
                   accountPickerMode: "cancel"))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = OpenPropertiesFromSelectedFakeRow(run, driver, "Picker Cancel Fixture");
            bool selectedPage = opened && SelectPropertyPage(driver, 1);
            int writesBefore = sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig");
            bool browseInvoked = selectedPage && driver.Invoke("ServicesLogOnBrowse");
            bool fallbackStayedClosed = browseInvoked
                && WaitUntil(
                    () => driver.WaitForElement("DialogTextInput", TimeSpan.FromMilliseconds(100)) is null,
                    TimeSpan.FromSeconds(2));
            bool accountUnchanged = driver.TextOf("ServicesLogOnAccount") == initialAccount;
            bool applyRemainsDisabled = driver.WaitForElement("ServicesPropertySheetApply")?.IsEnabled == false;
            int writesAfterBrowse = sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig");
            bool canceled = driver.Invoke("ServicesPropertySheetCancel") && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            int writesAfterClose = sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig");
            E2EResults.Record(
                "services.properties.logon-picker-cancel-no-fallback",
                opened && selectedPage && browseInvoked && fallbackStayedClosed && accountUnchanged && applyRemainsDisabled
                    && writesBefore == 0 && writesAfterBrowse == 0 && canceled && writesAfterClose == 0,
                $"Picker cancel returned to the same sheet without fallback or draft: open/page/browse={opened}/{selectedPage}/{browseInvoked}, prompt stayed closed={fallbackStayedClosed}, account/Apply unchanged={accountUnchanged}/{applyRemainsDisabled}, writes before/after/close={writesBefore}/{writesAfterBrowse}/{writesAfterClose}.");
        }

        _ = sandbox.PublishEvidence("properties-logon-picker-cancel");
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Properties account picker cancellation failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_LogOnBrowseFallbackIsDraftUntilApply()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-logon-picker-fallback",
            new ServicesFixture("Picker Fallback Fixture"));
        const string initialAccount = "NT AUTHORITY\\LocalService";
        WritePropertiesSeed(sandbox, account: initialAccount);

        using (ServicesRun run = ServicesRun.Open(
                   "properties-logon-picker-fallback",
                   sandbox,
                   accountPickerMode: "unavailable"))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = OpenPropertiesFromSelectedFakeRow(run, driver, "Picker Fallback Fixture");
            bool selectedPage = opened && SelectPropertyPage(driver, 1);
            int writesBefore = sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig");

            bool canceledPromptOpened = selectedPage && driver.Invoke("ServicesLogOnBrowse")
                && driver.WaitForElement("DialogTextInput", TimeSpan.FromSeconds(5)) is not null;
            bool canceledPromptTyped = canceledPromptOpened
                && driver.SetText("DialogTextInput", "BWC\\cancelled-picker-account");
            bool promptCanceled = canceledPromptTyped && driver.Invoke("DialogSecondary")
                && WaitUntil(() => driver.WaitForElement("DialogTextInput", TimeSpan.FromMilliseconds(100)) is null, TimeSpan.FromSeconds(5));
            bool promptCancelUnchanged = driver.TextOf("ServicesLogOnAccount") == initialAccount
                && driver.WaitForElement("ServicesPropertySheetApply")?.IsEnabled == false
                && sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig") == writesBefore;

            bool draftPromptOpened = driver.Invoke("ServicesLogOnBrowse")
                && driver.WaitForElement("DialogTextInput", TimeSpan.FromSeconds(5)) is not null;
            bool draftPromptTyped = draftPromptOpened
                && driver.SetText("DialogTextInput", "BWC\\draft-only-account");
            bool draftPromptAccepted = draftPromptTyped && driver.Invoke("DialogPrimary")
                && WaitUntil(() => driver.WaitForElement("DialogTextInput", TimeSpan.FromMilliseconds(100)) is null, TimeSpan.FromSeconds(5));
            bool draftNotWritten = driver.TextOf("ServicesLogOnAccount") == "BWC\\draft-only-account"
                && driver.WaitForElement("ServicesPropertySheetApply")?.IsEnabled == true
                && sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig") == writesBefore;
            bool canceledDraft = draftPromptAccepted && driver.Invoke("ServicesPropertySheetCancel")
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            bool noWriteAfterCancel = sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig") == writesBefore;

            bool reopened = OpenPropertiesFromSelectedFakeRow(run, driver, "Picker Fallback Fixture");
            bool secondPageSelected = reopened && SelectPropertyPage(driver, 1);
            bool applyPromptOpened = secondPageSelected && driver.Invoke("ServicesLogOnBrowse")
                && driver.WaitForElement("DialogTextInput", TimeSpan.FromSeconds(5)) is not null;
            bool applyPromptTyped = applyPromptOpened
                && driver.SetText("DialogTextInput", "NT AUTHORITY\\NetworkService");
            bool applyPromptAccepted = applyPromptTyped && driver.Invoke("DialogPrimary")
                && WaitUntil(() => driver.WaitForElement("DialogTextInput", TimeSpan.FromMilliseconds(100)) is null, TimeSpan.FromSeconds(5));
            bool explicitApply = applyPromptAccepted && driver.Invoke("ServicesPropertySheetApply");
            bool oneWrite = explicitApply && WaitUntil(
                () => sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig") == writesBefore + 1,
                TimeSpan.FromSeconds(5));
            bool restartMessage = oneWrite && WaitForOwnedForegroundMessage(driver, "ServicesLogOnRestartText", TimeSpan.FromSeconds(5));
            bool restartDismissed = restartMessage && DismissNestedMessage(driver, "ServicesLogOnRestartText");
            bool closed = restartDismissed && driver.Invoke("ServicesPropertySheetCancel")
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            int finalWrites = sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig");

            E2EResults.Record(
                "services.properties.logon-picker-fallback-is-explicit-draft",
                opened && selectedPage && canceledPromptOpened && canceledPromptTyped && promptCanceled && promptCancelUnchanged
                    && draftPromptOpened && draftPromptTyped && draftPromptAccepted && draftNotWritten && canceledDraft && noWriteAfterCancel
                    && reopened && secondPageSelected && applyPromptOpened && applyPromptTyped && applyPromptAccepted && explicitApply
                    && oneWrite && restartMessage && restartDismissed && closed && finalWrites == writesBefore + 1,
                $"Unavailable picker prompted; prompt cancel preserved account/Apply/writes={promptCancelUnchanged}; accepted draft had no write and sheet Cancel discarded it={draftNotWritten && canceledDraft && noWriteAfterCancel}; a separate accepted draft wrote only after explicit Apply={explicitApply && oneWrite}, restart message dismissed={restartDismissed}, final write count={finalWrites}.");
        }

        _ = sandbox.PublishEvidence("properties-logon-picker-fallback");
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Properties account picker fallback failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_LogOnValidatesAndMasksCredentials()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-logon",
            new ServicesFixture("Log On Fixture"));
        const string accountName = "BWC\\e2e-service-account";
        const string password = "e2e-property-secret-19";
        WritePropertiesSeed(sandbox, account: "LocalSystem");

        using (ServicesRun run = ServicesRun.Open("properties-logon", sandbox, accountPickerMode: "unavailable"))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = OpenPropertiesFromSelectedFakeRow(run, driver, "Log On Fixture");
            bool selectedPage = opened && SelectPropertyPage(driver, 1);
            AutomationElement? localSystem = driver.WaitForElement("ServicesLogOnLocalSystem");
            AutomationElement? desktop = driver.WaitForElement("ServicesLogOnInteractDesktop");
            bool localSystemSelected = RadioSelected(localSystem, expected: true);
            bool desktopEnabled = desktop?.IsEnabled == true;
            bool desktopChanged = SetToggled(desktop, true);
            bool localSystemApplied = desktopChanged && driver.Invoke("ServicesPropertySheetApply")
                && WaitUntil(
                    () => driver.WaitForElement("ServicesPropertySheetApply", TimeSpan.FromMilliseconds(100))?.IsEnabled == false,
                    TimeSpan.FromSeconds(5));

            int writesBeforeAbandonedDraft = sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig");
            bool draftAccountSelected = localSystemApplied && SelectRadio(driver, "ServicesLogOnThisAccount");
            bool abandonedPasswordEntered = draftAccountSelected
                && TypePassword(driver, "ServicesLogOnPassword", password, out _);
            bool returnedToLocalSystem = abandonedPasswordEntered && SelectRadio(driver, "ServicesLogOnLocalSystem");
            bool abandonedPasswordFieldsDisabled = returnedToLocalSystem
                && driver.WaitForElement("ServicesLogOnPassword")?.IsEnabled == false
                && driver.WaitForElement("ServicesLogOnConfirmPassword")?.IsEnabled == false;
            bool abandonedDraftCleared = returnedToLocalSystem && WaitUntil(
                () => driver.WaitForElement("ServicesPropertySheetApply", TimeSpan.FromMilliseconds(100))?.IsEnabled == false
                    && sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig") == writesBeforeAbandonedDraft,
                TimeSpan.FromSeconds(3));
            int writesAfterAbandonedDraft = sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig");
            bool localSystemInteractionChanged = abandonedDraftCleared
                && SetToggled(driver.WaitForElement("ServicesLogOnInteractDesktop"), false);
            bool localSystemApplyInvoked = localSystemInteractionChanged && driver.Invoke("ServicesPropertySheetApply");
            bool localSystemInteractionApplied = localSystemApplyInvoked && WaitUntil(
                () => driver.WaitForElement("ServicesPropertySheetApply", TimeSpan.FromMilliseconds(100))?.IsEnabled == false
                    && sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig") == writesBeforeAbandonedDraft + 1,
                TimeSpan.FromSeconds(5));
            bool localSystemPasswordError = localSystemApplyInvoked
                && WaitForOwnedForegroundMessage(driver, "ServicesPropertiesErrorText", TimeSpan.FromMilliseconds(200));
            bool localSystemAppliedWithoutPasswordError = localSystemApplyInvoked && !localSystemPasswordError;
            bool unexpectedLocalSystemErrorDismissed = localSystemPasswordError
                && DismissNestedMessage(driver, "ServicesPropertiesErrorText");
            E2EResults.Record(
                "services.properties.logon-abandoned-password-cleared-on-local-system",
                writesBeforeAbandonedDraft == 1 && returnedToLocalSystem && abandonedPasswordFieldsDisabled && abandonedDraftCleared && localSystemInteractionChanged
                    && localSystemInteractionApplied && localSystemAppliedWithoutPasswordError,
                $"Draft password entered/Local System restored={abandonedPasswordEntered}/{returnedToLocalSystem}, fields disabled={abandonedPasswordFieldsDisabled}, Apply disabled and writes unchanged={abandonedDraftCleared}, later checkbox Apply completed without a password error={localSystemInteractionApplied}/{localSystemAppliedWithoutPasswordError}, writes before/after draft={writesBeforeAbandonedDraft}/{writesAfterAbandonedDraft}, unexpected error dismissed for follow-up={unexpectedLocalSystemErrorDismissed}.");

            bool thisAccountSelected = SelectRadio(driver, "ServicesLogOnThisAccount");
            bool accountEntered = driver.SetText("ServicesLogOnAccount", accountName);
            string logOnPageScreenshot = E2EResults.CaptureScreenshot("services.properties.logon-page-before-secret-input", run.Session);
            bool passwordEntered = TypePassword(driver, "ServicesLogOnPassword", password, out string passwordInputEvidence);
            bool passwordMasked = PasswordIsMasked(driver.WaitForElement("ServicesLogOnPassword"), password, out string passwordMaskEvidence);
            bool confirmationIsPassword = driver.WaitForElement("ServicesLogOnConfirmPassword")?.Properties.IsPassword.ValueOrDefault == true;
            int writesBeforeMismatch = sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig");
            bool mismatchApply = driver.Invoke("ServicesPropertySheetApply");
            bool mismatchMessage = WaitForOwnedForegroundMessage(driver, "ServicesPropertiesErrorText", TimeSpan.FromSeconds(5));
            int writesAfterMismatch = sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig");
            string mismatchDismissal = mismatchMessage ? string.Empty : DescribeOwnedPopupAttempt(driver, "ServicesPropertiesErrorText");
            bool mismatchDismissed = mismatchMessage && DismissNestedMessage(driver, "ServicesPropertiesErrorText", out mismatchDismissal);

            // The apply still runs while its message is open, and Apply is off during an apply. It is on again after it.
            bool applyRemainsDirty = WaitUntil(
                () => driver.WaitForElement("ServicesPropertySheetApply")?.IsEnabled == true,
                TimeSpan.FromSeconds(5));

            bool passwordReentered = TypePassword(driver, "ServicesLogOnPassword", password, out string passwordReentryEvidence);
            bool confirmationEntered = TypePassword(driver, "ServicesLogOnConfirmPassword", password, out string confirmationInputEvidence);
            bool accountApply = confirmationEntered && driver.Invoke("ServicesPropertySheetApply");
            bool restartMessage = accountApply && WaitForOwnedForegroundMessage(
                driver,
                "ServicesLogOnRestartText",
                TimeSpan.FromSeconds(5));
            string restartDismissal = restartMessage ? string.Empty : DescribeOwnedPopupAttempt(driver, "ServicesLogOnRestartText");
            bool restartDismissed = restartMessage && DismissNestedMessage(
                driver,
                "ServicesLogOnRestartText",
                out restartDismissal,
                nextAutomationId: "ServicesLogOnRightErrorText");
            bool logonRightMessage = restartDismissed && WaitForOwnedForegroundMessage(
                driver,
                "ServicesLogOnRightErrorText",
                TimeSpan.FromSeconds(5));
            IntPtr rightPopupWindow = logonRightMessage
                ? Win32.RootWindowOf(Win32.GetForegroundWindow())
                : IntPtr.Zero;
            bool rightPopupOwned = logonRightMessage
                && rightPopupWindow != IntPtr.Zero
                && driver.IsForegroundDialogOwnedByElement("ServicesPropertySheetCancel");
            string rightErrorText = rightPopupOwned
                ? driver.FindElementInWindow(rightPopupWindow, "ServicesLogOnRightErrorText")?.Name ?? string.Empty
                : string.Empty;
            bool rightErrorTextPresent = !string.IsNullOrWhiteSpace(rightErrorText);
            bool rightFailureIsSpecific = rightErrorTextPresent
                && rightErrorText.Contains("could not be granted", StringComparison.OrdinalIgnoreCase)
                && rightErrorText.Contains("Error 5:", StringComparison.Ordinal)
                && !rightErrorText.Contains("could not be identified", StringComparison.OrdinalIgnoreCase);
            bool rightSuccessNotShown = rightPopupOwned
                && driver.FindElementInWindow(rightPopupWindow, "ServicesLogOnRightSuccessText") is null;
            bool rightErrorHasNoCredential = !rightErrorText.Contains(password, StringComparison.Ordinal)
                && !rightErrorText.Contains(accountName, StringComparison.Ordinal);
            string rightDismissal = logonRightMessage ? string.Empty : DescribeOwnedPopupAttempt(driver, "ServicesLogOnRightErrorText");
            bool rightMessageDismissed = logonRightMessage && DismissNestedMessage(driver, "ServicesLogOnRightErrorText", out rightDismissal);
            int configurationWrites = sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig");
            int rightGrantAttempts = sandbox.JournalOperations().Count(operation => operation == "GrantLogonRight");
            string rightPopupEvidence = logonRightMessage && rightGrantAttempts == 0
                ? "the owned error popup followed the sandbox policy refusal before backend dispatch"
                : $"logon-right popup/policy evidence={logonRightMessage}/{rightGrantAttempts == 0}";
            string journal = File.ReadAllText(sandbox.JournalPath);
            bool noCredentialData = !journal.Contains(password, StringComparison.Ordinal)
                && !journal.Contains(accountName, StringComparison.Ordinal);
            E2EResults.Record(
                "services.properties.logon-page-before-secret-input",
                File.Exists(logOnPageScreenshot),
                $"The settled Log On page before password input was captured at {logOnPageScreenshot}.");
            E2EResults.Record(
                "services.properties.logon-validation-secrecy-and-rights",
                selectedPage && localSystemSelected && desktopEnabled && localSystemApplied
                    && thisAccountSelected && accountEntered && passwordEntered && passwordMasked && confirmationIsPassword
                    && mismatchApply && mismatchMessage && writesBeforeMismatch == 2 && writesAfterMismatch == 2 && applyRemainsDirty && mismatchDismissed
                    && passwordReentered && confirmationEntered && accountApply && restartMessage && restartDismissed && logonRightMessage && rightMessageDismissed
                    && configurationWrites == 3 && rightGrantAttempts == 0 && rightPopupOwned && rightErrorTextPresent
                    && rightFailureIsSpecific && rightSuccessNotShown
                    && rightErrorHasNoCredential && noCredentialData,
                $"Page/state/desktop={selectedPage}/{localSystemSelected}/{desktopEnabled}/{localSystemApplied}, password entered/masked={passwordEntered}/{passwordMasked} ({passwordInputEvidence}; {passwordMaskEvidence}), confirmation IsPassword={confirmationIsPassword}, mismatch rejected without extra write={mismatchMessage && writesBeforeMismatch == 2 && writesAfterMismatch == 2 && applyRemainsDirty}, restart popup presented/dismissed={restartMessage}/{restartDismissed} ({(mismatchDismissed ? "dismissed" : mismatchDismissal)}; {restartDismissal}), right popup presented/dismissed={logonRightMessage}/{rightMessageDismissed} (owned/nonempty={rightPopupOwned}/{rightErrorTextPresent}; {rightPopupEvidence}; refusal text/code={rightFailureIsSpecific}; success popup absent={rightSuccessNotShown}; message contains no account/password={rightErrorHasNoCredential}; {rightDismissal}), reentry/confirmation typed={passwordReentered}/{confirmationEntered} ({passwordReentryEvidence}; {confirmationInputEvidence}), writes before/after mismatch/final={writesBeforeMismatch}/{writesAfterMismatch}/{configurationWrites}, backend right grants={rightGrantAttempts}, credential-free journal={noCredentialData}.");

            bool browsed = rightMessageDismissed && driver.Invoke("ServicesLogOnBrowse");
            bool browsePrompt = browsed && driver.WaitForElement("DialogTextInput", TimeSpan.FromSeconds(5)) is not null;
            bool browseCanceled = browsePrompt && driver.Invoke("DialogSecondary")
                && WaitUntil(() => driver.WaitForElement("DialogTextInput", TimeSpan.FromMilliseconds(100)) is null, TimeSpan.FromSeconds(5));
            bool browseAccepted = driver.Invoke("ServicesLogOnBrowse")
                && driver.WaitForElement("DialogTextInput", TimeSpan.FromSeconds(5)) is not null
                && driver.SetText("DialogTextInput", "BWC\\picked-service-account")
                && driver.Invoke("DialogPrimary")
                && WaitUntil(() => driver.WaitForElement("DialogTextInput", TimeSpan.FromMilliseconds(100)) is null, TimeSpan.FromSeconds(5));
            bool browseAccountSelected = driver.TextOf("ServicesLogOnAccount") == "BWC\\picked-service-account";
            int beforeCancel = sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig");
            bool canceled = driver.Invoke("ServicesPropertySheetCancel") && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            int afterCancel = sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig");
            E2EResults.Record(
                "services.properties.logon-browse-and-cancel",
                browseCanceled && browseAccepted && browseAccountSelected && canceled && beforeCancel == afterCancel,
                $"Browse cancel/accept={browseCanceled}/{browseAccepted}, account selected={browseAccountSelected}, Cancel discarded browse edit={canceled && beforeCancel == afterCancel}.");
        }

        string evidence = sandbox.PublishEvidence("properties-logon");
        E2EResults.Record("services.properties.logon-evidence", Directory.Exists(evidence), $"Credential-free fake SCM evidence: {evidence}.");
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Properties Log On failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_MultiPageApplyRetainsFailureAndDoesNotRepeatWrites()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-multipage-apply",
            new ServicesFixture("Multi Page Fixture"));
        WritePropertiesSeed(sandbox, configurationChangeMs: 1500, recovery: new
        {
            actions = new[]
            {
                new { kind = "RestartService", delayMs = 60000 },
                new { kind = "None", delayMs = 0 },
                new { kind = "None", delayMs = 0 },
            },
            resetPeriodMs = 3600000,
            command = "fixture-recovery.exe",
            rebootMessage = "Fixture restart message",
            runActionsOnNonCrashFailures = false,
        });

        using (ServicesRun run = ServicesRun.Open("properties-multipage-apply", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = OpenProperties(run, driver, "Multi Page Fixture");
            bool generalDirty = opened && Choose(driver, "ServicesGeneralStartupType", "Automatic");
            bool recoverySelected = generalDirty && SelectPropertyPage(driver, 2);
            bool invalidRecovery = driver.SetText("ServicesRecoveryResetPeriod.Text", "-1");
            AutomationElement? applyButton = driver.WaitForElement("ServicesPropertySheetApply");
            Task? firstApply = invalidRecovery && applyButton is not null
                ? Task.Run(() => InvokeIgnoringDisabled(applyButton))
                : null;
            Task? duplicateApply = invalidRecovery && applyButton is not null
                ? Task.Run(() => InvokeIgnoringDisabled(applyButton))
                : null;
            bool applyStarted = firstApply is not null;
            bool dispatcherResponsiveAndGuarded = applyStarted && WaitUntil(
                () => driver.WaitForElement("ServicesPropertySheetCancel", TimeSpan.FromMilliseconds(100))?.IsEnabled == false
                    && driver.WaitForElement("ClassicDialogTab_0", TimeSpan.FromMilliseconds(100))?.IsEnabled == false,
                TimeSpan.FromSeconds(5));
            bool validationShown = applyStarted && driver.WaitForElement("ServicesPropertiesErrorText", TimeSpan.FromSeconds(5)) is not null;
            int firstConfigWrites = sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig");
            int recoveryWritesAfterFailure = sandbox.JournalOperations().Count(operation => operation == "ChangeServiceFailureActions");
            bool errorDismissed = validationShown && DismissNestedMessage(driver, "ServicesPropertiesErrorText");
            bool applyCallsCompleted = firstApply?.Wait(TimeSpan.FromSeconds(5)) == true
                && duplicateApply?.Wait(TimeSpan.FromSeconds(5)) == true;
            bool failedPageRetained = errorDismissed && applyCallsCompleted
                && driver.WaitForElement("ServicesPropertySheetApply")?.IsEnabled == true;

            bool validRecovery = driver.SetText("ServicesRecoveryResetPeriod.Text", "120");
            bool retry = validRecovery && driver.Invoke("ServicesPropertySheetApply");
            bool applyCompleted = retry && WaitUntil(
                () => driver.WaitForElement("ServicesPropertySheetCancel", TimeSpan.FromMilliseconds(100))?.IsEnabled == true
                    && driver.WaitForElement("ClassicDialogTab_0", TimeSpan.FromMilliseconds(100))?.IsEnabled == true
                    && driver.WaitForElement("ClassicDialogTab_2", TimeSpan.FromMilliseconds(100))?.IsEnabled == true
                    && driver.WaitForElement("ServicesPropertySheetApply", TimeSpan.FromMilliseconds(100))?.IsEnabled == false
                    && driver.WaitForElement("ServicesPropertiesErrorText", TimeSpan.FromMilliseconds(100)) is null
                    && sandbox.JournalOperations().Count(operation => operation == "ChangeServiceFailureActions") == 1,
                TimeSpan.FromSeconds(20));
            IReadOnlyList<ServicesJournalCall> finalJournal = sandbox.JournalCalls();
            int finalConfigWrites = finalJournal.Count(call => call.Operation == "ChangeServiceConfig");
            int finalRecoveryWrites = finalJournal.Count(call => call.Operation == "ChangeServiceFailureActions");
            bool applyCleared = applyCompleted
                && driver.WaitForElement("ServicesPropertySheetApply", TimeSpan.FromMilliseconds(100))?.IsEnabled == false;
            E2EResults.Record(
                "services.properties.multipage-apply-failure-and-retry",
                recoverySelected && applyStarted && dispatcherResponsiveAndGuarded && validationShown
                    && firstConfigWrites == 1 && recoveryWritesAfterFailure == 0 && failedPageRetained
                    && errorDismissed && validRecovery && retry && applyCallsCompleted
                    && applyCompleted && finalConfigWrites == 1 && finalRecoveryWrites == 1 && applyCleared,
                $"Dispatcher responsive with Cancel/tabs guarded={dispatcherResponsiveAndGuarded}, General writes before Recovery validation failure={firstConfigWrites}, recovery writes before retry={recoveryWritesAfterFailure}, failed page stayed dirty={failedPageRetained}, Apply calls completed={applyCallsCompleted}, retry settled with Cancel/tabs enabled, Apply cleared, no error, and Recovery write={applyCompleted}, final writes config/recovery={finalConfigWrites}/{finalRecoveryWrites} from one journal snapshot, Apply cleared={applyCleared}.");
            bool canceledAfterApply = CancelOwnedSheetWithoutWrites(sandbox, driver, out string cancelDetail);
            E2EResults.Record(
                "services.properties.multipage-apply-cancel-closes-without-writes",
                canceledAfterApply,
                $"The sheet canceled explicitly after the completed multi-page Apply; {cancelDetail}.");
        }

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Properties multi-page Apply failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_RecoveryAppliesNativeValuesAndNestedOptions()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-recovery",
            new ServicesFixture("Recovery Fixture"));
        WritePropertiesSeed(sandbox, recovery: new
        {
            actions = new[]
            {
                new { kind = "RestartService", delayMs = 60000 },
                new { kind = "RunCommand", delayMs = 30000 },
                new { kind = "RebootComputer", delayMs = 0 },
            },
            resetPeriodMs = 3600000,
            command = "fixture-recovery.exe",
            rebootMessage = "Fixture restart message",
            runActionsOnNonCrashFailures = true,
        });

        using (ServicesRun run = ServicesRun.Open("properties-recovery", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = OpenProperties(run, driver, "Recovery Fixture");
            bool pageSelected = opened && SelectPropertyPage(driver, 2);
            bool seedValues = driver.WaitForElement("ServicesRecoveryFirstAction")?.AsComboBox().SelectedItem?.Name == "Restart the Service"
                && driver.WaitForElement("ServicesRecoverySecondAction")?.AsComboBox().SelectedItem?.Name == "Run a Program"
                && driver.WaitForElement("ServicesRecoverySubsequentAction")?.AsComboBox().SelectedItem?.Name == "Restart the Computer"
                && driver.WaitForElement("ServicesRecoveryRunOnNonCrash")?.AsCheckBox().IsChecked == true;
            bool optionsOpened = driver.Invoke("ServicesRecoveryComputerOptions");
            bool cancelEdit = optionsOpened
                && driver.SetText("ServicesRecoveryComputerDelay.Text", "27")
                && driver.Invoke("DialogSecondary")
                && WaitUntil(() => driver.WaitForElement("ServicesRecoveryComputerDelay.Text") is null, TimeSpan.FromSeconds(5));
            bool noWriteOnNestedCancel = !sandbox.JournalOperations().Contains("ChangeServiceFailureActions", StringComparer.Ordinal);
            bool optionsReopened = driver.Invoke("ServicesRecoveryComputerOptions");
            bool setOptions = optionsReopened
                && driver.SetText("ServicesRecoveryComputerDelay.Text", "27")
                && driver.SetText("ServicesRecoveryComputerMessage", "Restart the fixture computer")
                && SetCheckBox(driver, "ServicesRecoveryComputerMessageEnabled", true)
                && driver.Invoke("DialogPrimary")
                && WaitUntil(() => driver.WaitForElement("ServicesRecoveryComputerDelay.Text") is null, TimeSpan.FromSeconds(5));
            bool changedRecovery = Choose(driver, "ServicesRecoveryFirstAction", "Run a Program")
                && Choose(driver, "ServicesRecoverySecondAction", "Restart the Service")
                && Choose(driver, "ServicesRecoverySubsequentAction", "Restart the Computer")
                && driver.SetText("ServicesRecoveryResetPeriod.Text", "120")
                && driver.SetText("ServicesRecoveryRestartDelay.Text", "45")
                && driver.SetText("ServicesRecoveryProgram", "fixture-recovery.exe")
                && driver.SetText("ServicesRecoveryParameters", "/failure-count")
                && SetCheckBox(driver, "ServicesRecoveryAppendFailureCount", true)
                && driver.Invoke("ServicesPropertySheetApply");
            bool writeRecorded = WaitUntil(
                () => sandbox.JournalOperations().Count(operation => operation == "ChangeServiceFailureActions") == 1,
                TimeSpan.FromSeconds(5));
            bool applyCleared = WaitUntil(
                () => driver.WaitForElement("ServicesPropertySheetApply", TimeSpan.FromMilliseconds(100))?.IsEnabled == false,
                TimeSpan.FromSeconds(5));
            int writesAfterApply = sandbox.JournalOperations().Count(operation => operation == "ChangeServiceFailureActions");
            bool canceled = driver.Invoke("ServicesPropertySheetCancel") && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            bool reopened = OpenProperties(run, driver, "Recovery Fixture") && SelectPropertyPage(driver, 2);
            bool persisted = reopened
                && driver.WaitForElement("ServicesRecoveryFirstAction")?.AsComboBox().SelectedItem?.Name == "Run a Program"
                && driver.WaitForElement("ServicesRecoverySecondAction")?.AsComboBox().SelectedItem?.Name == "Restart the Service"
                && driver.WaitForElement("ServicesRecoverySubsequentAction")?.AsComboBox().SelectedItem?.Name == "Restart the Computer"
                && driver.TextOf("ServicesRecoveryResetPeriod.Text") == "120"
                && driver.TextOf("ServicesRecoveryRestartDelay.Text") == "45"
                && driver.TextOf("ServicesRecoveryProgram") == "fixture-recovery.exe"
                && driver.TextOf("ServicesRecoveryParameters") == "/failure-count"
                && driver.WaitForElement("ServicesRecoveryAppendFailureCount")?.AsCheckBox().IsChecked == true;
            bool optionsReadBack = persisted && driver.Invoke("ServicesRecoveryComputerOptions")
                && driver.TextOf("ServicesRecoveryComputerDelay.Text") == "27"
                && driver.TextOf("ServicesRecoveryComputerMessage") == "Restart the fixture computer"
                && driver.WaitForElement("ServicesRecoveryComputerMessageEnabled")?.AsCheckBox().IsChecked == true;
            bool optionsReadBackDismissed = optionsReadBack && driver.Invoke("DialogSecondary")
                && WaitUntil(() => driver.WaitForElement("ServicesRecoveryComputerDelay.Text") is null, TimeSpan.FromSeconds(5));
            bool finalCanceled = optionsReadBackDismissed
                && driver.Invoke("ServicesPropertySheetCancel")
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "services.properties.recovery-apply-and-options",
                pageSelected && seedValues && cancelEdit && noWriteOnNestedCancel && setOptions
                    && changedRecovery && writeRecorded && applyCleared && writesAfterApply == 1
                    && canceled && persisted && optionsReadBackDismissed && finalCanceled,
                $"Seed recovery values={seedValues}, nested cancel/no write={cancelEdit && noWriteOnNestedCancel}, options accepted/read back={setOptions}/{optionsReadBack}, Apply writes={writesAfterApply}, action/delay values persisted={persisted}, options dismissed={optionsReadBackDismissed}.");
        }

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Properties Recovery failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_RecoveryUnrelatedEditPreservesShortMixedActions()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-recovery-preserve-short-array",
            new ServicesFixture("Recovery Preservation Fixture"));
        WritePropertiesSeed(sandbox, recovery: new
        {
            actions = new[]
            {
                new { kind = "RestartService", delayMs = 45_321 },
                new { kind = "RunCommand", delayMs = 90_654 },
            },
            resetPeriodMs = 1_234_567,
            command = "preserved-recovery-command.exe",
            rebootMessage = (string?)null,
            runActionsOnNonCrashFailures = false,
        });

        using (ServicesRun run = ServicesRun.Open("properties-recovery-preserve-short-array", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = OpenProperties(run, driver, "Recovery Preservation Fixture");
            bool pageSelected = opened && SelectPropertyPage(driver, 2);
            bool originalSlotsDisplayed = driver.WaitForElement("ServicesRecoveryFirstAction")?.AsComboBox().SelectedItem?.Name == "Restart the Service"
                && driver.WaitForElement("ServicesRecoverySecondAction")?.AsComboBox().SelectedItem?.Name == "Run a Program"
                && driver.WaitForElement("ServicesRecoverySubsequentAction")?.AsComboBox().SelectedItem?.Name == "Run a Program";
            bool unrelatedEdit = SetCheckBox(driver, "ServicesRecoveryRunOnNonCrash", true);
            bool applied = unrelatedEdit && driver.Invoke("ServicesPropertySheetApply");
            bool writeRecorded = WaitUntil(
                () => sandbox.JournalOperations().Count(operation => operation == "ChangeServiceFailureActions") == 1,
                TimeSpan.FromSeconds(5));

            string journalLines = string.Join(",", File.ReadAllLines(sandbox.JournalPath).Where(line => !string.IsNullOrWhiteSpace(line)));
            using JsonDocument journal = JsonDocument.Parse("[" + journalLines + "]");
            JsonElement[] writes = journal.RootElement.EnumerateArray()
                .Where(entry => entry.GetProperty("operation").GetString() == "ChangeServiceFailureActions")
                .ToArray();
            JsonElement? projection = writes.Length == 1 && writes[0].TryGetProperty("recoveryProjection", out JsonElement recovery)
                ? recovery
                : null;
            var projectedActions = projection?.GetProperty("actions").EnumerateArray()
                .Select(action => (Kind: action.GetProperty("kind").GetString(), Delay: action.GetProperty("delayMilliseconds").GetInt64()))
                .ToArray() ?? [];
            bool exactActionsPreserved = projectedActions.SequenceEqual(
            [
                ("RestartService", 45_321L),
                ("RunCommand", 90_654L),
            ]);
            bool otherValuesPreserved = projection?.GetProperty("resetPeriodMilliseconds").GetInt64() == 1_234_567L
                && projection?.GetProperty("runActionsOnNonCrashFailures").GetBoolean() == true;
            int writesAfterApply = sandbox.JournalOperations().Count(operation => operation == "ChangeServiceFailureActions");
            bool closed = applied && driver.Invoke("ServicesPropertySheetCancel") && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "services.properties.recovery-unrelated-edit-preserves-action-array",
                pageSelected && originalSlotsDisplayed && unrelatedEdit && applied && writeRecorded
                    && writes.Length == 1 && exactActionsPreserved && otherValuesPreserved && writesAfterApply == 1 && closed,
                $"Short array slots displayed with last action repeated={originalSlotsDisplayed}; non-crash-only edit={unrelatedEdit}; exact action count/order/kinds/millisecond delays preserved={exactActionsPreserved} (count={projectedActions.Length}); reset period and edited flag preserved={otherValuesPreserved}; writes={writesAfterApply}; sheet closed={closed}.");
        }

        string evidence = sandbox.PublishEvidence("properties-recovery-preserve-short-array");
        E2EResults.Record(
            "services.properties.recovery-preservation-evidence",
            Directory.Exists(evidence),
            $"Short action array seed and sanitized fake journal: {evidence}.");
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Properties Recovery preservation failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_RecoveryChangedFirstSlotWritesThreeShownActions()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-recovery-changed-short-array",
            new ServicesFixture("Recovery Changed Fixture"));
        WritePropertiesSeed(sandbox, recovery: new
        {
            actions = new[]
            {
                new { kind = "RestartService", delayMs = 45_321 },
                new { kind = "RunCommand", delayMs = 90_654 },
            },
            resetPeriodMs = 1_234_567,
            command = "preserved-recovery-command.exe",
            rebootMessage = (string?)null,
            runActionsOnNonCrashFailures = false,
        });

        using (ServicesRun run = ServicesRun.Open("properties-recovery-changed-short-array", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = OpenProperties(run, driver, "Recovery Changed Fixture");
            bool pageSelected = opened && SelectPropertyPage(driver, 2);
            bool firstSlotChanged = pageSelected && Choose(driver, "ServicesRecoveryFirstAction", "Take No Action");
            bool applied = firstSlotChanged && driver.Invoke("ServicesPropertySheetApply");
            bool writeRecorded = WaitUntil(
                () => sandbox.JournalOperations().Count(operation => operation == "ChangeServiceFailureActions") == 1,
                TimeSpan.FromSeconds(5));

            string journalLines = string.Join(",", File.ReadAllLines(sandbox.JournalPath).Where(line => !string.IsNullOrWhiteSpace(line)));
            using JsonDocument journal = JsonDocument.Parse("[" + journalLines + "]");
            JsonElement[] writes = journal.RootElement.EnumerateArray()
                .Where(entry => entry.GetProperty("operation").GetString() == "ChangeServiceFailureActions")
                .ToArray();
            JsonElement? projection = writes.Length == 1 && writes[0].TryGetProperty("recoveryProjection", out JsonElement recovery)
                ? recovery
                : null;
            var projectedActions = projection?.GetProperty("actions").EnumerateArray()
                .Select(action => (Kind: action.GetProperty("kind").GetString(), Delay: action.GetProperty("delayMilliseconds").GetInt64()))
                .ToArray() ?? [];
            bool threeShownActionsWritten = projectedActions.SequenceEqual(
            [
                ("None", 0L),
                ("RunCommand", 90_654L),
                ("RunCommand", 90_654L),
            ]);
            bool otherValuesPreserved = projection?.GetProperty("resetPeriodMilliseconds").GetInt64() == 1_234_567L
                && projection?.GetProperty("runActionsOnNonCrashFailures").GetBoolean() == false;
            bool closed = applied && driver.Invoke("ServicesPropertySheetCancel") && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "services.properties.recovery-changed-slot-writes-three-actions",
                pageSelected && firstSlotChanged && applied && writeRecorded && writes.Length == 1
                    && threeShownActionsWritten && otherValuesPreserved && closed,
                $"First slot changed={firstSlotChanged}; the write holds the three shown actions with the last action's delay={threeShownActionsWritten} (count={projectedActions.Length}); reset period and flag preserved={otherValuesPreserved}; writes={writes.Length}; sheet closed={closed}.");
        }

        string evidence = sandbox.PublishEvidence("properties-recovery-changed-short-array");
        E2EResults.Record(
            "services.properties.recovery-changed-slot-evidence",
            Directory.Exists(evidence),
            $"Short action array seed and sanitized fake journal: {evidence}.");
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Properties Recovery changed-slot write failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_RecoveryPeriodOnlyWritesThreeNoActions()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-recovery-period-no-actions",
            new ServicesFixture("Recovery Period Fixture"));
        WritePropertiesSeed(sandbox, recovery: new
        {
            actions = Array.Empty<object>(),
            resetPeriodMs = 86_400_000,
            command = (string?)null,
            rebootMessage = (string?)null,
            runActionsOnNonCrashFailures = false,
        });

        using (ServicesRun run = ServicesRun.Open("properties-recovery-period-no-actions", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = OpenProperties(run, driver, "Recovery Period Fixture");
            bool pageSelected = opened && SelectPropertyPage(driver, 2);
            bool periodChanged = pageSelected && driver.SetText("ServicesRecoveryResetPeriod.Text", "120");
            bool applied = periodChanged && driver.Invoke("ServicesPropertySheetApply");
            bool writeRecorded = WaitUntil(
                () => sandbox.JournalOperations().Count(operation => operation == "ChangeServiceFailureActions") == 1,
                TimeSpan.FromSeconds(5));
            bool noApplyError = driver.WaitForElement("ServicesPropertiesErrorText", TimeSpan.FromMilliseconds(500)) is null;

            string journalLines = string.Join(",", File.ReadAllLines(sandbox.JournalPath).Where(line => !string.IsNullOrWhiteSpace(line)));
            using JsonDocument journal = JsonDocument.Parse("[" + journalLines + "]");
            JsonElement[] writes = journal.RootElement.EnumerateArray()
                .Where(entry => entry.GetProperty("operation").GetString() == "ChangeServiceFailureActions")
                .ToArray();
            JsonElement? projection = writes.Length == 1 && writes[0].TryGetProperty("recoveryProjection", out JsonElement recovery)
                ? recovery
                : null;
            var projectedActions = projection?.GetProperty("actions").EnumerateArray()
                .Select(action => (Kind: action.GetProperty("kind").GetString(), Delay: action.GetProperty("delayMilliseconds").GetInt64()))
                .ToArray() ?? [];
            bool threeNoActionsWritten = projectedActions.SequenceEqual(
            [
                ("None", 0L),
                ("None", 0L),
                ("None", 0L),
            ]);
            bool periodWritten = projection?.GetProperty("resetPeriodMilliseconds").GetInt64() == 120L * 86_400_000L;
            E2EResults.Record(
                "services.properties.recovery-period-only-writes-three-actions",
                pageSelected && periodChanged && applied && writeRecorded && noApplyError && writes.Length == 1
                    && threeNoActionsWritten && periodWritten,
                $"Period changed={periodChanged}; no apply error={noApplyError}; three Take No Action entries written={threeNoActionsWritten} (count={projectedActions.Length}); period written={periodWritten}; writes={writes.Length}.");
            _ = driver.Invoke("ServicesPropertySheetCancel");
        }

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Properties Recovery period write failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_DependentsRootListsDirectDependentsOnly()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-dependents-direct-root",
            new ServicesFixture("Dependency Root"),
            new ServicesFixture("Direct Dependency"),
            new ServicesFixture("Deep Dependency"),
            new ServicesFixture("Direct Dependent"),
            new ServicesFixture("Dependent Leaf"));
        WritePropertiesSeed(sandbox, dependencyFactory: (seed, index) => index switch
        {
            0 => [seed.ServiceNames[1]],
            1 => [seed.ServiceNames[2]],
            3 => [seed.ServiceNames[0]],
            4 => [seed.ServiceNames[3]],
            _ => [],
        });

        using (ServicesRun run = ServicesRun.Open("properties-dependents-direct-root", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = OpenProperties(run, driver, "Dependency Root");
            bool pageSelected = opened && SelectPropertyPage(driver, 3);
            AutomationElement? dependents = driver.WaitForElement("ServicesDependenciesDependents");
            bool directAtRoot = pageSelected && dependents is not null && WaitUntil(
                () => FindTreeItem(dependents, "Direct Dependent") is not null,
                TimeSpan.FromSeconds(5));
            bool indirectHiddenAtRoot = directAtRoot && FindTreeItem(dependents, "Dependent Leaf") is null;
            AutomationElement? directNode = FindTreeItem(dependents, "Direct Dependent");
            bool indirectUnderParent = indirectHiddenAtRoot && ExpandTreeItem(directNode)
                && WaitUntil(() => FindTreeItem(dependents, "Dependent Leaf") is not null, TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "services.properties.dependents-root-direct-only",
                directAtRoot && indirectHiddenAtRoot && indirectUnderParent,
                $"Direct dependent at root={directAtRoot}; indirect dependent absent at root={indirectHiddenAtRoot}; indirect dependent listed under its parent after expansion={indirectUnderParent}.");
            _ = driver.Invoke("ServicesPropertySheetCancel");
        }

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Properties Dependents failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_DependenciesTreesLoadOnExpand()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-dependencies",
            new ServicesFixture("Dependency Root"),
            new ServicesFixture("Direct Dependency"),
            new ServicesFixture("Deep Dependency"),
            new ServicesFixture("Direct Dependent"),
            new ServicesFixture("Dependent Leaf"));
        WritePropertiesSeed(sandbox, dependencyFactory: (seed, index) => index switch
        {
            0 => [seed.ServiceNames[1]],
            1 => [seed.ServiceNames[2]],
            3 => [seed.ServiceNames[0]],
            4 => [seed.ServiceNames[3]],
            _ => [],
        });

        using (ServicesRun run = ServicesRun.Open("properties-dependencies", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = OpenProperties(run, driver, "Dependency Root");
            bool pageSelected = opened && SelectPropertyPage(driver, 3);
            AutomationElement? overview = driver.WaitForElement("ServicesDependenciesOverview");
            AutomationElement? serviceHeading = driver.WaitForElement("ServicesDependenciesEmptyText");
            System.Drawing.Rectangle overviewBounds = overview?.BoundingRectangle ?? System.Drawing.Rectangle.Empty;
            System.Drawing.Rectangle headingBounds = serviceHeading?.BoundingRectangle ?? System.Drawing.Rectangle.Empty;
            bool headingMatchesService = string.Equals(serviceHeading?.Name, "Dependency Root", StringComparison.Ordinal);
            bool overviewWrapReserved = overview is not null
                && driver.TextOf("ServicesDependenciesOverview").Length > 100
                && overviewBounds.Height >= 32
                && headingBounds.Top >= overviewBounds.Bottom - 2;
            string dependenciesScreenshot = E2EResults.CaptureScreenshot("services-properties.dependencies-overview-wrap-144dpi", run.Session);
            E2EResults.Record(
                "services.properties.dependencies-overview-wraps-before-trees",
                pageSelected && headingMatchesService && overviewWrapReserved && File.Exists(dependenciesScreenshot),
                $"Control 1009 names the service={headingMatchesService}; full overview has a two-line-height area before dependency controls={overviewWrapReserved}; settled screenshot={dependenciesScreenshot}.");
            AutomationElement? dependencies = driver.WaitForElement("ServicesDependenciesPrerequisites");
            AutomationElement? dependents = driver.WaitForElement("ServicesDependenciesDependents");
            bool directNodes = pageSelected && dependencies is not null && dependents is not null
                && WaitUntil(
                    () => FindTreeItem(dependencies, "Direct Dependency") is not null
                        && FindTreeItem(dependents, "Direct Dependent") is not null,
                    TimeSpan.FromSeconds(5));
            bool populatedTreesHaveNoEmptyRow = directNodes
                && FindTreeItem(dependencies, "<No Dependencies>") is null
                && FindTreeItem(dependents, "<No Dependencies>") is null;
            AutomationElement? dependencyNode = FindTreeItem(dependencies, "Direct Dependency");
            AutomationElement? dependentNode = FindTreeItem(dependents, "Direct Dependent");
            int configReadsBeforeExpansion = sandbox.JournalCalls().Count(call => call.Operation == "QueryServiceConfig" && call.ServiceName == sandbox.ServiceNames[1]);
            bool dependencyExpanded = ExpandTreeItem(dependencyNode)
                && WaitUntil(() => FindTreeItem(dependencies, "Deep Dependency") is not null, TimeSpan.FromSeconds(5));
            bool dependentExpanded = ExpandTreeItem(dependentNode)
                && WaitUntil(() => FindTreeItem(dependents, "Dependent Leaf") is not null, TimeSpan.FromSeconds(5));
            int configReadsAfterExpansion = sandbox.JournalCalls().Count(call => call.Operation == "QueryServiceConfig" && call.ServiceName == sandbox.ServiceNames[1]);
            bool lazyConfigRead = configReadsAfterExpansion > configReadsBeforeExpansion;
            bool noWrites = !sandbox.JournalOperations().Any(operation => operation is "ChangeServiceConfig" or "ChangeServiceFailureActions" or "StartService" or "ControlService");
            E2EResults.Record(
                "services.properties.dependencies-lazy-trees",
                directNodes && populatedTreesHaveNoEmptyRow && dependencyExpanded && dependentExpanded && lazyConfigRead && noWrites,
                $"Direct nodes present={directNodes}, populated trees omit empty placeholders={populatedTreesHaveNoEmptyRow}, expanded dependency/dependent trees={dependencyExpanded}/{dependentExpanded}, child config query was lazy={lazyConfigRead}, writes={noWrites}.");
            _ = driver.Invoke("ServicesPropertySheetCancel");
        }

        ServicesSandbox emptySandbox = ServicesSandbox.Create(
            "properties-dependencies-empty",
            new ServicesFixture("Windows Font Cache Service"));
        WritePropertiesSeed(emptySandbox);
        using (ServicesRun emptyRun = ServicesRun.Open("properties-dependencies-empty", emptySandbox))
        using (var emptyDriver = new EditingDriver(emptyRun.Session))
        {
            bool opened = OpenProperties(emptyRun, emptyDriver, "Windows Font Cache Service");
            bool pageSelected = opened && SelectPropertyPage(emptyDriver, 3);
            bool headingMatchesService = WaitUntil(
                () => emptyDriver.WaitForElement("ServicesDependenciesEmptyText", TimeSpan.FromMilliseconds(100))?.Name == "Windows Font Cache Service",
                TimeSpan.FromSeconds(5));
            AutomationElement? emptyPrerequisites = emptyDriver.WaitForElement("ServicesDependenciesPrerequisites");
            AutomationElement? emptyDependents = emptyDriver.WaitForElement("ServicesDependenciesDependents");
            bool bothEmptyPlaceholders = WaitUntil(
                () => HasInertNoDependenciesPlaceholder(emptyPrerequisites)
                    && HasInertNoDependenciesPlaceholder(emptyDependents),
                TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "services.properties.dependencies-empty-state",
                pageSelected && headingMatchesService && bothEmptyPlaceholders,
                $"Empty page selected={pageSelected}, heading matches service={headingMatchesService}, both trees have one inert localized placeholder={bothEmptyPlaceholders}.");
            _ = emptyDriver.Invoke("ServicesPropertySheetCancel");
        }

        ServicesSandbox oneSidedSandbox = ServicesSandbox.Create(
            "properties-dependencies-one-sided-empty",
            new ServicesFixture("Windows Event Log"),
            new ServicesFixture("Event Log Dependent Fixture"));
        WritePropertiesSeed(oneSidedSandbox, dependencyFactory: (seed, index) => index == 1 ? [seed.ServiceNames[0]] : []);
        using (ServicesRun oneSidedRun = ServicesRun.Open("properties-dependencies-one-sided-empty", oneSidedSandbox))
        using (var oneSidedDriver = new EditingDriver(oneSidedRun.Session))
        {
            bool opened = OpenProperties(oneSidedRun, oneSidedDriver, "Windows Event Log");
            bool pageSelected = opened && SelectPropertyPage(oneSidedDriver, 3);
            AutomationElement? heading = oneSidedDriver.WaitForElement("ServicesDependenciesEmptyText");
            AutomationElement? prerequisites = oneSidedDriver.WaitForElement("ServicesDependenciesPrerequisites");
            AutomationElement? dependents = oneSidedDriver.WaitForElement("ServicesDependenciesDependents");
            bool headingMatchesService = string.Equals(heading?.Name, "Windows Event Log", StringComparison.Ordinal);
            bool oneSidedLists = WaitUntil(
                () => HasInertNoDependenciesPlaceholder(prerequisites)
                    && FindTreeItem(dependents, "Event Log Dependent Fixture") is not null
                    && FindTreeItem(dependents, "<No Dependencies>") is null,
                TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "services.properties.dependencies-one-sided-empty-state",
                pageSelected && headingMatchesService && oneSidedLists,
                $"One-sided empty page selected={pageSelected}, heading matches service={headingMatchesService}, prerequisites placeholder/dependents populated={oneSidedLists}.");
            _ = oneSidedDriver.Invoke("ServicesPropertySheetCancel");
        }

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Properties Dependencies failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_DependenciesReadFailureDoesNotInstallPartialNodes()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-dependencies-read-failure",
            new ServicesFixture("Dependency Error Root"),
            new ServicesFixture("Readable Dependency"),
            new ServicesFixture("Denied Dependency"));
        WritePropertiesSeed(
            sandbox,
            dependencyFactory: (seed, index) => index == 0 ? [seed.ServiceNames[1], seed.ServiceNames[2]] : [],
            configurationReadErrorFactory: (_, index) => index == 2 ? 5 : 0);

        using (ServicesRun run = ServicesRun.Open("properties-dependencies-read-failure", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            int childReadsBeforeOpen = sandbox.JournalCalls()
                .Count(call => call.Operation == "QueryServiceConfig" && call.ServiceName != sandbox.ServiceNames[0]);
            bool opened = OpenProperties(run, driver, "Dependency Error Root");
            int dependencyReadsBeforePage = sandbox.JournalCalls()
                .Count(call => call.Operation == "QueryServiceConfig" && call.ServiceName != sandbox.ServiceNames[0]);
            bool generalSelectedInitially = driver.WaitForElement("ClassicDialogTab_0", TimeSpan.FromSeconds(1))?
                .Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true;
            bool dependenciesSelectedInitially = driver.WaitForElement("ClassicDialogTab_3", TimeSpan.FromMilliseconds(100))?
                .Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true;
            bool noErrorBeforePage = driver.WaitForElement("ServicesPropertiesErrorText", TimeSpan.FromMilliseconds(100)) is null;
            bool pageSelected = opened && SelectPropertyPage(driver, 3);
            AutomationElement? tree = driver.WaitForElement("ServicesDependenciesPrerequisites");
            bool errorShown = WaitForOwnedForegroundMessage(driver, "ServicesPropertiesErrorText", TimeSpan.FromSeconds(5));
            bool errorOwned = errorShown && driver.IsForegroundDialogOwnedByElement("ServicesPropertySheetCancel");
            string errorText = errorOwned
                ? driver.FindElementInWindow(Win32.RootWindowOf(Win32.GetForegroundWindow()), "ServicesPropertiesErrorText")?.Name ?? string.Empty
                : string.Empty;
            bool errorNamesService = errorText.Contains(sandbox.ServiceNames[2], StringComparison.Ordinal)
                && errorText.Contains("Error 5:", StringComparison.Ordinal);
            bool noPartialNodes = tree is not null
                && FindTreeItem(tree, "Readable Dependency") is null
                && FindTreeItem(tree, "Denied Dependency") is null
                && FindTreeItem(tree, "<No Dependencies>") is null;
            bool errorDismissed = errorShown && DismissNestedMessage(driver, "ServicesPropertiesErrorText");
            bool laterNavigation = errorDismissed && SelectPropertyPage(driver, 0)
                && driver.WaitForElement("ServicesGeneralServiceName") is not null;
            bool noWrites = !sandbox.JournalOperations().Any(operation => operation is "ChangeServiceConfig" or "ChangeServiceFailureActions" or "StartService" or "ControlService");
            E2EResults.Record(
                "services.properties.dependencies-read-failure-atomicity",
                opened && dependencyReadsBeforePage == childReadsBeforeOpen && generalSelectedInitially
                    && !dependenciesSelectedInitially && noErrorBeforePage && pageSelected && errorShown && errorOwned
                    && noPartialNodes && errorDismissed && laterNavigation && noWrites,
                $"Initial page General/Dependencies={generalSelectedInitially}/{dependenciesSelectedInitially}, child config reads before open/selection={childReadsBeforeOpen}/{dependencyReadsBeforePage}, error shown before selection={noErrorBeforePage == false}; page/error/owned-by-sheet={pageSelected}/{errorShown}/{errorOwned}, partial prerequisite nodes absent={noPartialNodes}, navigation recovered={laterNavigation}, no write operations={noWrites}.");
            bool secondVisit = laterNavigation && SelectPropertyPage(driver, 3);
            bool errorAgain = secondVisit && WaitForOwnedForegroundMessage(driver, "ServicesPropertiesErrorText", TimeSpan.FromSeconds(5));
            bool secondDismissed = errorAgain && DismissNestedMessage(driver, "ServicesPropertiesErrorText")
                && SelectPropertyPage(driver, 0);
            E2EResults.Record(
                "services.properties.dependencies-read-failure-names-service-and-reads-again",
                errorNamesService && errorAgain && secondDismissed,
                $"The message names the service that could not be read, and a second visit reads again; message='{errorText}', shown again={errorAgain}.");
            bool canceledOnGeneral = CancelOwnedSheetWithoutWrites(sandbox, driver, out string cancelDetail);
            E2EResults.Record(
                "services.properties.dependencies-read-failure-cancel-closes-without-writes",
                canceledOnGeneral,
                $"The recovered sheet canceled explicitly on General after the read failure; {cancelDetail}.");
        }

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Properties dependency read failure failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    internal static bool OpenPropertiesFromSelectedFakeRow(ServicesRun run, EditingDriver driver, string serviceName)
    {
        bool selected = run.SelectService(serviceName);
        bool foregrounded = selected && run.Session.EnsureForeground(TimeSpan.FromSeconds(3));
        AutomationElement[] matchingRows = foregrounded
            ? run.Session.Find(ServicesRun.ListId)?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
                .Where(row => string.Equals(row.Name, serviceName, StringComparison.Ordinal))
                .ToArray() ?? []
            : [];
        AutomationElement? selectedRow = matchingRows.Length == 1 ? matchingRows[0] : null;
        bool rowSelected = IsTargetSelected(run, selectedRow, serviceName);
        IntPtr foreground = IntPtr.Zero;
        bool appForeground = foregrounded && IsServicesForeground(run, out foreground);
        bool invokeAvailable = selectedRow?.Patterns.Invoke.IsSupported == true;
        if (!selected || !appForeground || matchingRows.Length != 1 || !rowSelected || !invokeAvailable)
        {
            throw new InvalidOperationException(
                $"Could not invoke the verified selected fake row; selected/foregrounded/appForeground=" +
                $"{selected}/{foregrounded}/{appForeground}, matching rows={matchingRows.Length}, row selected/invoke=" +
                $"{rowSelected}/{invokeAvailable}, foreground=0x{foreground.ToInt64():X}, main=0x{run.Session.MainHwnd.ToInt64():X}.");
        }

        selectedRow!.Patterns.Invoke.Pattern.Invoke();
        bool opened = WaitUntil(
            () => driver.WaitForElement("ServicesGeneralServiceName", TimeSpan.FromMilliseconds(100)) is not null
                && driver.IsForegroundOwnedDialog(),
            TimeSpan.FromSeconds(5));
        if (!opened)
        {
            IntPtr active = Win32.GetForegroundWindow();
            IntPtr activeRoot = Win32.RootWindowOf(active);
            IntPtr owner = Win32.GetWindow(activeRoot, Win32.GvOwner);
            bool sheetVisible = driver.WaitForElement("ServicesGeneralServiceName", TimeSpan.FromMilliseconds(100)) is not null;
            bool owned = driver.IsForegroundOwnedDialog();
            throw new InvalidOperationException(
                $"Verified row Invoke did not open an owned foreground sheet; sheet visible/owned={sheetVisible}/{owned}, " +
                "foreground/root/owner/main=" +
                $"0x{active.ToInt64():X}/0x{activeRoot.ToInt64():X}/0x{owner.ToInt64():X}/0x{run.Session.MainHwnd.ToInt64():X}.");
        }

        return true;
    }

    private static bool OpenProperties(ServicesRun run, EditingDriver driver, string serviceName)
    {
        System.Drawing.Point point = PreparePhysicalNameCell(run, driver, serviceName, "Properties double-click", out IntPtr foregroundBefore);
        Mouse.DoubleClick(point);
        bool opened = driver.WaitForElement("ServicesGeneralServiceName", TimeSpan.FromSeconds(5)) is not null;
        if (!opened || !driver.IsForegroundOwnedDialog())
        {
            IntPtr foreground = Win32.GetForegroundWindow();
            IntPtr owner = Win32.GetWindow(foreground, Win32.GvOwner);
            throw new InvalidOperationException(
                $"The physical Properties double-click did not open an owned foreground sheet for '{serviceName}'. " +
                $"Dialog={opened}, foreground=0x{foreground.ToInt64():X} '{Win32.TitleOf(foreground)}' " +
                $"class='{Win32.ClassNameOf(foreground)}' pid={Win32.ProcessIdOf(foreground)}, " +
                $"owner=0x{owner.ToInt64():X} '{Win32.TitleOf(owner)}' class='{Win32.ClassNameOf(owner)}' " +
                $"pid={Win32.ProcessIdOf(owner)}, main=0x{run.Session.MainHwnd.ToInt64():X}, " +
                $"physical Name-cell point=({point.X},{point.Y}), foreground before=0x{foregroundBefore.ToInt64():X} " +
                $"'{Win32.TitleOf(foregroundBefore)}' class='{Win32.ClassNameOf(foregroundBefore)}'.");
        }

        return true;
    }

    internal static bool OpenPropertiesFromContextMenu(ServicesRun run, EditingDriver driver, string serviceName)
    {
        System.Drawing.Point point = PreparePhysicalNameCell(run, driver, serviceName, "Properties context menu", out _);
        Mouse.RightClick(point);
        bool commandVisible = driver.WaitForElement("ContextMenuCommand_62009", TimeSpan.FromSeconds(3)) is not null;
        if (!commandVisible || !driver.Invoke("ContextMenuCommand_62009"))
        {
            throw new InvalidOperationException("The physical Name-cell context click did not expose and invoke the Properties command.");
        }

        bool opened = driver.WaitForElement("ServicesGeneralServiceName", TimeSpan.FromSeconds(5)) is not null;
        if (!opened || !driver.IsForegroundOwnedDialog())
        {
            throw new InvalidOperationException("The context-menu Properties command did not open an owned foreground sheet.");
        }

        return true;
    }

    private static System.Drawing.Point PreparePhysicalNameCell(
        ServicesRun run,
        EditingDriver driver,
        string serviceName,
        string action,
        out IntPtr foregroundBefore)
    {
        EnsureDetailView(run, driver);
        foregroundBefore = IntPtr.Zero;
        if (!run.SelectService(serviceName))
        {
            throw new InvalidOperationException($"Could not select '{serviceName}' before physical {action}.");
        }

        if (!run.Session.EnsureForeground(TimeSpan.FromSeconds(3)))
        {
            throw new InvalidOperationException($"The Services main window could not be foregrounded before physical {action}.");
        }

        if (!IsServicesForeground(run, out foregroundBefore))
        {
            throw new InvalidOperationException(
                $"The Services main HWND did not own the foreground before physical {action}; " +
                $"foreground=0x{foregroundBefore.ToInt64():X}, main=0x{run.Session.MainHwnd.ToInt64():X}.");
        }

        System.Drawing.Rectangle? previousCellBounds = null;
        System.Drawing.Point lastPoint = default;
        IntPtr lastHit = IntPtr.Zero;
        IntPtr lastRoot = IntPtr.Zero;
        int stableSamples = 0;
        bool geometrySettled = WaitUntil(() =>
        {
            if (!IsServicesForeground(run, out _))
            {
                stableSamples = 0;
                return false;
            }

            AutomationElement? row = FindVisibleNameRow(run, serviceName);
            System.Drawing.Rectangle? cellBounds = row is null ? null : VisibleNameCellBounds(run, row);
            if (!IsTargetSelected(run, row, serviceName)
                || !cellBounds.HasValue || cellBounds.Value.Width < 8 || cellBounds.Value.Height < 6)
            {
                stableSamples = 0;
                return false;
            }

            if (!TryGetVerifiedNameCellHit(run, cellBounds.Value, out lastPoint, out lastHit, out lastRoot))
            {
                stableSamples = 0;
                return false;
            }

            if (previousCellBounds == cellBounds)
            {
                stableSamples++;
            }
            else
            {
                previousCellBounds = cellBounds;
                stableSamples = 1;
            }

            return stableSamples >= 2;
        }, TimeSpan.FromSeconds(3));

        if (!geometrySettled)
        {
            throw new InvalidOperationException(
                $"The selected row, Name-cell geometry, and center hit did not settle before physical {action}; " +
                $"selected='{run.SelectedServiceName()}', cell={previousCellBounds}, " +
                $"point=({lastPoint.X},{lastPoint.Y}), hit=0x{lastHit.ToInt64():X}, root=0x{lastRoot.ToInt64():X}, " +
                $"expectedMain=0x{run.Session.MainHwnd.ToInt64():X}, expectedPid={run.Session.ProcessId}.");
        }

        // Reacquire the row and cell only after foreground and geometry have settled.
        AutomationElement? row = FindVisibleNameRow(run, serviceName);
        if (row is null)
        {
            throw new InvalidOperationException($"The selected service row '{serviceName}' disappeared before physical {action}.");
        }

        System.Drawing.Rectangle? currentBounds = VisibleNameCellBounds(run, row);
        if (!IsTargetSelected(run, row, serviceName)
            || !currentBounds.HasValue
            || !previousCellBounds.HasValue
            || currentBounds.Value != previousCellBounds.Value)
        {
            throw new InvalidOperationException(
                $"The selected target or Name-cell geometry changed before physical {action}; " +
                $"expected='{serviceName}', selected='{run.SelectedServiceName()}', stable={previousCellBounds}, current={currentBounds}.");
        }

        if (!IsServicesForeground(run, out _))
        {
            throw new InvalidOperationException($"The Services main HWND lost the foreground before physical {action}.");
        }

        if (!TryGetVerifiedNameCellHit(run, currentBounds.Value, out System.Drawing.Point point, out IntPtr hit, out IntPtr hitRoot))
        {
            throw new InvalidOperationException(
                $"The verified Name-cell point does not belong to the Services app before physical {action}; " +
                $"point=({point.X},{point.Y}), hit=0x{hit.ToInt64():X}, root=0x{hitRoot.ToInt64():X}, " +
                $"main=0x{run.Session.MainHwnd.ToInt64():X}.");
        }

        return point;
    }

    private static bool TryGetVerifiedNameCellHit(
        ServicesRun run,
        System.Drawing.Rectangle cellBounds,
        out System.Drawing.Point point,
        out IntPtr hit,
        out IntPtr root)
    {
        point = new System.Drawing.Point(
            cellBounds.Left + cellBounds.Width / 2,
            cellBounds.Top + cellBounds.Height / 2);
        hit = Win32.WindowFromPoint(new Win32.NativePoint(point.X, point.Y));
        root = Win32.RootWindowOf(hit);
        return hit != IntPtr.Zero
            && root == run.Session.MainHwnd
            && Win32.ProcessIdOf(root) == unchecked((uint)run.Session.ProcessId);
    }

    private static bool IsServicesForeground(ServicesRun run, out IntPtr foreground)
    {
        foreground = Win32.GetForegroundWindow();
        return foreground != IntPtr.Zero
            && Win32.ProcessIdOf(foreground) == unchecked((uint)run.Session.ProcessId)
            && Win32.RootWindowOf(foreground) == run.Session.MainHwnd;
    }

    private static bool IsTargetSelected(ServicesRun run, AutomationElement? row, string serviceName) =>
        row?.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true
        && string.Equals(run.SelectedServiceName(), serviceName, StringComparison.OrdinalIgnoreCase);

    private static AutomationElement? FindVisibleNameRow(ServicesRun run, string displayName)
    {
        AutomationElement? list = run.Session.Find(ServicesRun.ListId);
        AutomationElement[] rows = list?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem)) ?? [];
        for (int index = 0; index < rows.Length; index++)
        {
            string rowName = rows[index].Name ?? string.Empty;
            string cellName = list?.Patterns.Grid.PatternOrDefault?.GetItem(index, 0)?.Name ?? string.Empty;
            if (string.Equals(rowName, displayName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(cellName, displayName, StringComparison.OrdinalIgnoreCase))
            {
                return rows[index];
            }
        }

        return null;
    }

    private static void EnsureDetailView(ServicesRun run, EditingDriver driver)
    {
        if (run.Session.Find("ConsoleListHeader_name") is not null)
        {
            return;
        }

        driver.OpenMenu(59004);
        if (driver.WaitForElement("MenuCommand_1007", TimeSpan.FromSeconds(3)) is null
            || !driver.Invoke("MenuCommand_1007")
            || !WaitUntil(() => run.Session.Find("ConsoleListHeader_name") is not null, TimeSpan.FromSeconds(3)))
        {
            throw new InvalidOperationException("Could not select the Detail view and verify its Name header before physical row input.");
        }
    }

    private static System.Drawing.Rectangle? VisibleNameCellBounds(ServicesRun run, AutomationElement row)
    {
        AutomationElement? list = run.Session.Find(ServicesRun.ListId);
        AutomationElement? nameHeader = run.Session.Find("ConsoleListHeader_name");
        if (list is null || nameHeader is null || !Win32.GetWindowRect(run.Session.MainHwnd, out Win32.NativeRect window))
        {
            return null;
        }

        AutomationElement[] rows = list.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem));
        int rowIndex = Array.FindIndex(rows, item => string.Equals(item.Name, row.Name, StringComparison.Ordinal));
        AutomationElement? nameCell = rowIndex < 0 ? null : list.Patterns.Grid.PatternOrDefault?.GetItem(rowIndex, 0);
        System.Drawing.Rectangle cellBounds = nameCell?.BoundingRectangle ?? System.Drawing.Rectangle.Empty;
        if (cellBounds.Width <= 0 || cellBounds.Height <= 0)
        {
            cellBounds = row.BoundingRectangle;
        }

        System.Drawing.Rectangle bounds = System.Drawing.Rectangle.Intersect(
            cellBounds,
            row.BoundingRectangle);
        bounds = System.Drawing.Rectangle.Intersect(bounds, list.BoundingRectangle);
        bounds = System.Drawing.Rectangle.Intersect(
            bounds,
            System.Drawing.Rectangle.FromLTRB(window.Left, window.Top, window.Right, window.Bottom));
        bounds = System.Drawing.Rectangle.FromLTRB(
            Math.Max(bounds.Left, nameHeader.BoundingRectangle.Left),
            bounds.Top,
            Math.Min(bounds.Right, nameHeader.BoundingRectangle.Right),
            bounds.Bottom);
        return bounds.IsEmpty ? null : bounds;
    }

    internal static bool Choose(EditingDriver driver, string automationId, string choice)
    {
        try
        {
            driver.WaitForElement(automationId)?.AsComboBox().Select(choice);
            return driver.WaitForElement(automationId)?.AsComboBox().SelectedItem?.Name == choice;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void WritePropertiesSeed(
        ServicesSandbox sandbox,
        string account = "NT AUTHORITY\\LocalService",
        bool interactWithDesktop = false,
        object? recovery = null,
        Func<ServicesSandbox, int, string[]>? dependencyFactory = null,
        int configurationChangeMs = 0,
        Func<ServicesSandbox, int, int>? configurationReadErrorFactory = null,
        int startError = 0)
    {
        object[] services = sandbox.ServiceNames.Select((name, index) => (object)new
        {
            name,
            displayName = sandbox.DisplayNames[index],
            description = "Description for Properties E2E",
            state = "Stopped",
            accepts = new[] { "Stop", "PauseContinue" },
            startMode = "Manual",
            delayed = false,
            account,
            binaryPath = "fixture-property-service.exe",
            interactWithDesktop,
            dependsOn = dependencyFactory?.Invoke(sandbox, index) ?? [],
            recovery,
            behavior = new
            {
                configurationChangeMs,
                startError,
                queryConfigError = configurationReadErrorFactory?.Invoke(sandbox, index) ?? 0,
            },
        }).ToArray();
        File.WriteAllText(sandbox.SeedPath, JsonSerializer.Serialize(new { services }));
    }

    internal static bool SelectPropertyPage(EditingDriver driver, int index)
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

    private static bool IsToggled(AutomationElement? element, bool expected) =>
        element?.Patterns.Toggle.PatternOrDefault?.ToggleState.Value == (expected ? ToggleState.On : ToggleState.Off);

    private static bool RadioSelected(AutomationElement? element, bool expected) =>
        element?.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == expected;

    internal static bool SelectRadio(EditingDriver driver, string automationId)
    {
        AutomationElement? element = driver.WaitForElement(automationId);
        if (element?.Patterns.SelectionItem.IsSupported != true)
        {
            return false;
        }

        try
        {
            if (RadioSelected(element, expected: true))
            {
                return true;
            }

            element.Patterns.SelectionItem.Pattern.Select();
            return WaitUntil(
                () => RadioSelected(driver.WaitForElement(automationId, TimeSpan.FromMilliseconds(100)), expected: true),
                TimeSpan.FromSeconds(3));
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool SetToggled(AutomationElement? element, bool expected)
    {
        FlaUI.Core.Patterns.ITogglePattern? toggle = element?.Patterns.Toggle.PatternOrDefault;
        if (toggle is null)
        {
            return false;
        }

        if ((toggle.ToggleState.Value == ToggleState.On) != expected)
        {
            toggle.Toggle();
        }

        return (toggle.ToggleState.Value == ToggleState.On) == expected;
    }

    private static bool SetCheckBox(EditingDriver driver, string automationId, bool expected) =>
        SetToggled(driver.WaitForElement(automationId), expected);

    internal static bool TypePassword(EditingDriver driver, string automationId, string password, out string evidence)
    {
        AutomationElement? element = driver.WaitForElement(automationId);
        if (element is null || element.IsEnabled != true || !driver.IsForegroundOwnedDialog())
        {
            evidence = "the password control or its owned foreground sheet was unavailable or disabled";
            return false;
        }

        try
        {
            IntPtr elementWindow = Win32.RootWindowOf(Win32.GetForegroundWindow());
            if (elementWindow == IntPtr.Zero || driver.FindElementInWindow(elementWindow, automationId) is null)
            {
                evidence = $"the password control was not in the foreground sheet; root=0x{elementWindow.ToInt64():X}";
                return false;
            }

            System.Drawing.Rectangle bounds = element.BoundingRectangle;
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                evidence = $"the password control had empty bounds {bounds}";
                return false;
            }

            bool focused;
            if (automationId == "ServicesLogOnConfirmPassword")
            {
                Keyboard.TypeSimultaneously(VirtualKeyShort.ALT, VirtualKeyShort.KEY_F);
                focused = WaitUntil(
                    () => driver.FocusedAutomationId() == automationId || driver.HasKeyboardFocus(automationId),
                    TimeSpan.FromSeconds(1));
            }
            else
            {
                AutomationElement? browse = driver.WaitForElement("ServicesLogOnBrowse");
                browse?.Focus();
                bool browseFocused = WaitUntil(
                    () => driver.FocusedAutomationId() == "ServicesLogOnBrowse" || driver.HasKeyboardFocus("ServicesLogOnBrowse"),
                    TimeSpan.FromSeconds(1));
                if (browseFocused)
                {
                    Keyboard.Type(VirtualKeyShort.TAB);
                }

                focused = WaitUntil(
                    () => driver.FocusedAutomationId() == automationId || driver.HasKeyboardFocus(automationId),
                    TimeSpan.FromSeconds(2));
                if (!focused)
                {
                    evidence = $"Tab from Browse did not reach Password; browse focused={browseFocused}, focused={driver.FocusedAutomationId()}, target bounds={bounds}, root=0x{elementWindow.ToInt64():X}";
                    return false;
                }
            }

            if (!focused)
            {
                evidence = $"Alt+F did not reach Confirm password; focused={driver.FocusedAutomationId()}, bounds={bounds}, root=0x{elementWindow.ToInt64():X}";
                return false;
            }

            Keyboard.Type(password);
            bool entered = WaitUntil(
                () => PasswordIsMasked(driver.WaitForElement(automationId, TimeSpan.FromMilliseconds(100)), password, out _),
                TimeSpan.FromSeconds(2));
            evidence = $"focused and typed in {bounds}; post-type masked UIA check={entered}, focused={driver.FocusedAutomationId()}, root=0x{elementWindow.ToInt64():X}";
            return entered;
        }
        catch (Exception)
        {
            evidence = "the password input operation raised an exception";
            return false;
        }
    }

    private static bool PasswordIsMasked(AutomationElement? element, string password, out string evidence)
    {
        if (element?.Properties.IsPassword.ValueOrDefault != true)
        {
            evidence = "UIA IsPassword was false";
            return false;
        }

        string? value = null;
        try
        {
            if (element.Patterns.Value.IsSupported)
            {
                value = element.Patterns.Value.Pattern.Value.Value;
            }
        }
        catch (Exception)
        {
            // Some password peers correctly refuse ValuePattern reads.
        }

        bool onlyMaskCharacters = value is null
            || value.All(character => character is '\u25CF' or '\u2022' or '*');
        bool maskLengthMatches = value is null || value.Length == password.Length;
        evidence = value is null
            ? "UIA ValuePattern was unavailable"
            : $"UIA returned length {value.Length}, only recognized mask characters={onlyMaskCharacters}, expected length={password.Length}";
        return onlyMaskCharacters && maskLengthMatches && (value is null || !value.Contains(password, StringComparison.Ordinal));
    }

    private static string DescribeOwnedPopupAttempt(EditingDriver driver, string automationId)
    {
        IntPtr foreground = Win32.GetForegroundWindow();
        return $"owned '{automationId}' popup was not found; parent ownership check={driver.IsForegroundDialogOwnedByElement("ServicesPropertySheetCancel")}; "
            + $"{driver.DescribeWindow(foreground, "DialogRoot", automationId, "DialogPrimary")}; "
            + $"app windows: {driver.DescribeProcessWindows("DialogRoot", automationId, "DialogPrimary", "ServicesPropertySheetCancel")}";
    }

    internal static bool WaitForOwnedForegroundMessage(EditingDriver driver, string automationId, TimeSpan timeout) =>
        WaitUntil(
            () => driver.IsForegroundDialogOwnedByElement("ServicesPropertySheetCancel")
                && driver.FindElementInWindow(Win32.GetForegroundWindow(), automationId) is not null,
            timeout);

    internal static bool DismissNestedMessage(EditingDriver driver, string automationId) =>
        DismissNestedMessage(driver, automationId, out _);

    internal static bool DismissNestedMessage(
        EditingDriver driver,
        string automationId,
        out string diagnostic,
        string? nextAutomationId = null)
    {
        IntPtr foreground = Win32.GetForegroundWindow();
        IntPtr dialogWindow = Win32.RootWindowOf(foreground);
        IntPtr ownerWindow = Win32.GetWindow(dialogWindow, Win32.GvOwner);
        bool isExpectedChild = driver.IsForegroundDialogOwnedByElement("ServicesPropertySheetCancel");
        bool messageFound = driver.FindElementInWindow(dialogWindow, automationId) is not null;
        bool primaryFound = driver.FindElementInWindow(dialogWindow, "DialogPrimary") is not null;
        string window = driver.DescribeWindow(dialogWindow, "DialogRoot", automationId, "DialogPrimary");
        if (!isExpectedChild || !messageFound || !primaryFound)
        {
            diagnostic = $"popup ownership/message/button={isExpectedChild}/{messageFound}/{primaryFound}; {window}";
            return false;
        }

        if (!driver.InvokeInWindow(dialogWindow, "DialogPrimary"))
        {
            diagnostic = $"the primary button was not invokable; {window}";
            return false;
        }

        bool childClosed = WaitUntil(
            () => !Win32.IsWindow(dialogWindow) || !Win32.IsVisible(dialogWindow),
            TimeSpan.FromSeconds(5));
        bool parentReenabled = ownerWindow != IntPtr.Zero && WaitUntil(
            () => Win32.IsWindowEnabled(ownerWindow)
                && driver.WaitForElement("ServicesPropertySheetCancel", TimeSpan.FromMilliseconds(100))?.IsEnabled == true,
            TimeSpan.FromSeconds(3));
        bool nextPopupOwned = nextAutomationId is not null && childClosed
            && WaitForOwnedForegroundMessage(driver, nextAutomationId, TimeSpan.FromSeconds(3));
        bool transitionComplete = nextAutomationId is null ? parentReenabled : nextPopupOwned;
        diagnostic = nextAutomationId is null
            ? $"popup closed/parent reenabled={childClosed}/{parentReenabled}; {window}"
            : $"popup closed/exact next owned popup '{nextAutomationId}' appeared/parent reenabled={childClosed}/{nextPopupOwned}/{parentReenabled}; {window}";
        return childClosed && transitionComplete;
    }

    internal static AutomationElement? FindTreeItem(AutomationElement? tree, string name) =>
        tree?.FindAllDescendants(cf => cf.ByControlType(ControlType.TreeItem))
            .FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal));

    private static bool HasInertNoDependenciesPlaceholder(AutomationElement? tree)
    {
        AutomationElement[] rows = tree?.FindAllDescendants(cf => cf.ByControlType(ControlType.TreeItem)) ?? [];
        return rows.Length == 1
            && string.Equals(rows[0].Name, "<No Dependencies>", StringComparison.Ordinal)
            && rows[0].Patterns.ExpandCollapse.PatternOrDefault?.ExpandCollapseState.ValueOrDefault == ExpandCollapseState.LeafNode;
    }

    private static bool ExpandTreeItem(AutomationElement? item)
    {
        if (item?.Patterns.ExpandCollapse.IsSupported != true)
        {
            return false;
        }

        try
        {
            item.Patterns.ExpandCollapse.Pattern.Expand();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void InvokeIgnoringDisabled(AutomationElement element)
    {
        try
        {
            if (element.Patterns.Invoke.IsSupported)
            {
                element.Patterns.Invoke.Pattern.Invoke();
            }
        }
        catch (Exception)
        {
            // The Apply button can become disabled between the two concurrent requests.
        }
    }

    private static bool CancelOwnedSheetWithoutWrites(ServicesSandbox sandbox, EditingDriver driver, out string detail)
    {
        static bool IsMutation(ServicesJournalCall call) => call.Operation is "StartService" or "ControlService"
            or "ChangeServiceConfig" or "ChangeServiceFailureActions" or "GrantLogonRight";
        ServicesJournalCall[] writesBefore = sandbox.JournalCalls().Where(IsMutation).ToArray();
        bool sheetOpen = driver.WaitForElement("ServicesPropertySheetCancel", TimeSpan.FromSeconds(1))?.IsEnabled == true;
        bool owned = sheetOpen && driver.IsForegroundOwnedDialog();
        bool invoked = owned && driver.Invoke("ServicesPropertySheetCancel");
        bool closed = invoked && driver.WaitForNoDialog(TimeSpan.FromSeconds(5))
            && driver.WaitForElement("ServicesPropertySheetCancel", TimeSpan.FromMilliseconds(100)) is null;
        ServicesJournalCall[] writesAfter = sandbox.JournalCalls().Where(IsMutation).ToArray();
        bool unchanged = writesBefore.SequenceEqual(writesAfter);
        detail = $"sheet open/owned/invoked/closed={sheetOpen}/{owned}/{invoked}/{closed}, "
            + $"mutation journal count before/after={writesBefore.Length}/{writesAfter.Length}, unchanged={unchanged}";
        return sheetOpen && owned && invoked && closed && unchanged;
    }

    internal static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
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
}
