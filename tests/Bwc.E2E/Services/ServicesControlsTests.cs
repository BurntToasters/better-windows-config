using Bwc.E2E.Editing;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Services;

/// <summary>V3 SCM control operations, progress, errors, dependent ordering, and cancellation.</summary>
[TestClass]
public sealed class ServicesControlsTests
{
    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesControls_StartStopPauseResumeRestartAndPreserveErrors()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "controls-main",
            new ServicesFixture("Control service")
            {
                State = "Stopped",
                StartMode = "Manual",
                Accepts = ["Stop", "PauseContinue"],
            },
            new ServicesFixture("Start failure service")
            {
                State = "Stopped",
                StartMode = "Manual",
                Accepts = ["Stop"],
                StartError = 5,
            });

        using (ServicesRun run = ServicesRun.Open("controls-main", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            string service = sandbox.DisplayNames[0];
            bool started = run.SelectService(service)
                && run.InvokeToolbar("ServicesStart")
                && run.WaitForCell(service, 2, "Running", TimeSpan.FromSeconds(10));
            E2EResults.Record("services.controls.start", started, $"Start reaches Running; status='{run.CellTextFor(service, 2)}'.");

            bool paused = started
                && run.InvokeToolbar("ServicesPause")
                && run.WaitForCell(service, 2, "Paused", TimeSpan.FromSeconds(10));
            E2EResults.Record("services.controls.pause", paused, $"Pause reaches Paused; status='{run.CellTextFor(service, 2)}'.");

            bool resumed = paused
                && run.InvokeToolbar("ServicesResume")
                && run.WaitForCell(service, 2, "Running", TimeSpan.FromSeconds(10));
            E2EResults.Record("services.controls.resume", resumed, $"Resume reaches Running; status='{run.CellTextFor(service, 2)}'.");

            bool restarted = resumed
                && run.InvokeToolbar("ServicesRestart")
                && run.WaitForCell(service, 2, "Running", TimeSpan.FromSeconds(10));
            E2EResults.Record("services.controls.restart", restarted, $"Restart completes its stop and start phases; status='{run.CellTextFor(service, 2)}'.");

            bool stopped = restarted
                && run.InvokeToolbar("ServicesStop")
                && run.WaitForCell(service, 2, "Stopped", TimeSpan.FromSeconds(10));
            E2EResults.Record("services.controls.stop", stopped, $"Stop reaches Stopped; status='{run.CellTextFor(service, 2)}'.");

            string failureService = sandbox.DisplayNames[1];
            bool failureSelected = run.SelectService(failureService);
            bool failureCommand = failureSelected && run.InvokeToolbar("ServicesStart");
            AutomationElement? error = failureCommand ? driver.WaitForElement("ServicesOperationErrorText", TimeSpan.FromSeconds(15)) : null;
            string errorText = driver.TextOf("ServicesOperationErrorText");
            bool errorKept = error is not null && NamesFailure(errorText, "start", failureService, 5);
            E2EResults.Record(
                "services.controls.start-error-preserved",
                errorKept,
                $"The SCM start failure is shown with its Win32 code; message='{errorText}'.");
            if (errorKept)
            {
                _ = driver.Invoke("DialogPrimary");
            }

            bool errorDismissed = errorKept && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            bool failedStartStillStopped = run.WaitForCell(failureService, 2, "Stopped", TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "services.controls.failed-start-state",
                errorDismissed && failedStartStillStopped,
                $"The refusal closes without success and the row remains Stopped; status='{run.CellTextFor(failureService, 2)}'.");

            bool failedServiceSelected = failedStartStillStopped && run.SelectService(failureService);
            bool propertiesOpenedAfterFailure = failedServiceSelected
                && run.InvokeToolbar("Properties")
                && driver.WaitForElement("ServicesGeneralServiceName", TimeSpan.FromSeconds(10)) is not null;
            bool propertiesClosedAfterFailure = propertiesOpenedAfterFailure
                && driver.Invoke("ServicesPropertySheetCancel")
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "services.controls.failed-start-releases-modal",
                propertiesOpenedAfterFailure && propertiesClosedAfterFailure,
                $"After dismissing the failed root Start, Properties opens for that same service and closes; opened={propertiesOpenedAfterFailure}, closed={propertiesClosedAfterFailure}.");
        }

        IReadOnlyList<ServicesJournalCall> calls = sandbox.JournalCalls();
        string[] firstOperations = calls.Where(call => call.ServiceName == sandbox.ServiceNames[0]).Select(call => call.Operation).ToArray();
        bool writesPresent = firstOperations.Count(operation => operation == "StartService") == 2
            && firstOperations.Count(operation => operation == "ControlService") == 4;
        E2EResults.Record(
            "services.controls.operation-journal",
            writesPresent && calls.Any(call => call.Operation == "StartService" && call.ServiceName == sandbox.ServiceNames[1]),
            $"The fake journal records start, pause, resume, restart phases, stop, and the refused start; writes=[{string.Join(", ", calls.Where(call => call.Operation is "StartService" or "ControlService").Select(call => call.Operation + ":" + call.ServiceName))}].");

        string evidence = sandbox.PublishEvidence("controls-main");
        E2EResults.Record("services.controls.main-evidence", Directory.Exists(evidence), $"Seed and journal evidence: {evidence}.");
        AssertNoFailures(checkStart, "Services control operation checks failed");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesControls_CancelProgressStopsFurtherWork()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "controls-cancel",
            new ServicesFixture("Slow service")
            {
                State = "Stopped",
                StartMode = "Manual",
                Accepts = ["Stop"],
                StartMs = 5000,
                WaitHintMs = 1000,
            });

        using (ServicesRun run = ServicesRun.Open("controls-cancel", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            string service = sandbox.DisplayNames[0];
            bool startedCommand = run.SelectService(service) && run.InvokeToolbar("ServicesStart");
            AutomationElement? title = startedCommand ? driver.WaitForElement("ProgressTitle", TimeSpan.FromSeconds(10)) : null;
            bool progressShown = title is not null && driver.WaitForElement("ProgressStatus", TimeSpan.FromSeconds(2)) is not null;
            bool canceled = progressShown && driver.Invoke("DialogSecondary");
            AutomationElement? cancellationMessage = canceled ? driver.WaitForElement("ServicesOperationErrorText", TimeSpan.FromSeconds(5)) : null;
            string cancellationText = driver.TextOf("ServicesOperationErrorText");
            bool reportedCanceled = cancellationMessage is not null && cancellationText.Contains("canceled", StringComparison.OrdinalIgnoreCase);
            if (reportedCanceled)
            {
                _ = driver.Invoke("DialogPrimary");
            }

            bool closed = reportedCanceled && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "services.controls.cancel-progress",
                startedCommand && progressShown && reportedCanceled && closed,
                $"Cancel closes progress, reports that SCM work may still finish, then closes the message; shown={progressShown}, reported={reportedCanceled}, closed={closed}.");

            bool rowStillBrowsable = run.WaitForRows(1, TimeSpan.FromSeconds(5))
                && run.CellTextFor(service, 2) is "Start Pending" or "Running";
            E2EResults.Record(
                "services.controls.cancel-refreshes-row",
                rowStillBrowsable,
                $"Cancellation leaves the service row visible with its observed state '{run.CellTextFor(service, 2)}'.");
        }

        IReadOnlyList<ServicesJournalCall> calls = sandbox.JournalCalls();
        bool oneWrite = calls.Count(call => call.Operation == "StartService" && call.ServiceName == sandbox.ServiceNames[0]) == 1
            && calls.All(call => call.Operation is "EnumerateServices" or "QueryServiceConfig" or "QueryServiceStatus" or "StartService");
        E2EResults.Record(
            "services.controls.cancel-no-repeat-write",
            oneWrite,
            $"Cancellation issued no duplicate or follow-up write; operations=[{string.Join(", ", calls.Select(call => call.Operation))}].");
        string evidence = sandbox.PublishEvidence("controls-cancel");
        E2EResults.Record("services.controls.cancel-evidence", Directory.Exists(evidence), $"Seed and journal evidence: {evidence}.");
        AssertNoFailures(checkStart, "Services progress cancellation checks failed");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesControls_StopsDependentsInOrderAfterConfirmation()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        // SCM edges point from a dependent to the service it requires.
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "controls-dependents",
            new ServicesFixture("Core service")
            {
                State = "Running",
                StartMode = "Automatic",
                Accepts = ["Stop"],
                StopMs = 250,
            },
            new ServicesFixture("Middle worker")
            {
                State = "Running",
                StartMode = "Automatic",
                Accepts = ["Stop"],
                DependsOn = [$"BwcE2E-{GuiGate.Config.RunId}-1"],
                StopMs = 250,
            },
            new ServicesFixture("Leaf worker")
            {
                State = "Running",
                StartMode = "Automatic",
                Accepts = ["Stop"],
                DependsOn = [$"BwcE2E-{GuiGate.Config.RunId}-2"],
                StopMs = 250,
            });

        using (ServicesRun run = ServicesRun.Open("controls-dependents", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            string root = sandbox.DisplayNames[0];
            bool selected = run.SelectService(root);
            bool menuStop = selected && run.InvokeToolbar("ServicesStop");
            AutomationElement? prompt = menuStop ? driver.WaitForElement("ServicesStopDependentsText", TimeSpan.FromSeconds(10)) : null;
            string promptText = driver.TextOf("ServicesStopDependentsText");
            int leafAt = promptText.IndexOf("Leaf worker", StringComparison.Ordinal);
            int middleAt = promptText.IndexOf("Middle worker", StringComparison.Ordinal);
            bool promptOrder = prompt is not null && leafAt >= 0 && middleAt > leafAt;
            E2EResults.Record(
                "services.controls.dependent-confirmation-order",
                promptOrder,
                $"The confirmation lists active dependents deepest first; message='{promptText}'.");

            bool declined = promptOrder && driver.Invoke("DialogSecondary") && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            IReadOnlyList<ServicesJournalCall> afterDecline = sandbox.JournalCalls();
            bool noWritesOnDecline = !afterDecline.Any(call => call.Operation is "StartService" or "ControlService");
            E2EResults.Record(
                "services.controls.dependent-decline",
                declined && noWritesOnDecline,
                $"No issues a confirmation refusal before any ControlService call; declined={declined}, writes={afterDecline.Count(call => call.Operation == "ControlService")}.");

            bool promptAgain = run.InvokeToolbar("ServicesStop");
            AutomationElement? secondPrompt = promptAgain ? driver.WaitForElement("ServicesStopDependentsText", TimeSpan.FromSeconds(10)) : null;
            bool accepted = secondPrompt is not null && driver.Invoke("DialogPrimary");
            AutomationElement? progress = accepted ? driver.WaitForElement("ProgressTitle", TimeSpan.FromSeconds(5)) : null;
            bool progressCompleted = progress is not null && driver.WaitForNoDialog(TimeSpan.FromSeconds(15));
            bool allStopped = progressCompleted
                && run.WaitForCell(sandbox.DisplayNames[2], 2, "Stopped", TimeSpan.FromSeconds(10))
                && run.WaitForCell(sandbox.DisplayNames[1], 2, "Stopped", TimeSpan.FromSeconds(10))
                && run.WaitForCell(sandbox.DisplayNames[0], 2, "Stopped", TimeSpan.FromSeconds(10));
            E2EResults.Record(
                "services.controls.dependent-stop-order",
                accepted && allStopped,
                $"Yes runs the post-order stop plan and refreshes each row; states=[{string.Join(",", sandbox.DisplayNames.Select(name => run.CellTextFor(name, 2)))}].");
        }

        IReadOnlyList<string> stoppedNames = sandbox.JournalCalls()
            .Where(call => call.Operation == "ControlService")
            .Select(call => call.ServiceName ?? string.Empty)
            .ToArray();
        bool deepestFirst = stoppedNames.SequenceEqual([sandbox.ServiceNames[2], sandbox.ServiceNames[1], sandbox.ServiceNames[0]], StringComparer.Ordinal);
        E2EResults.Record(
            "services.controls.dependent-journal-order",
            deepestFirst,
            $"ControlService journal order=[{string.Join(", ", stoppedNames)}].");
        string evidence = sandbox.PublishEvidence("controls-dependents");
        E2EResults.Record("services.controls.dependent-evidence", Directory.Exists(evidence), $"Seed and journal evidence: {evidence}.");
        AssertNoFailures(checkStart, "Services dependent control checks failed");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesControls_RestartRestoresOnlyActiveDependentsInDependencyOrder()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "controls-restart-dependents",
            new ServicesFixture("Core service")
            {
                State = "Running",
                StartMode = "Automatic",
                Accepts = ["Stop"],
            },
            new ServicesFixture("Middle worker")
            {
                State = "Running",
                StartMode = "Automatic",
                Accepts = ["Stop"],
                DependsOn = [$"BwcE2E-{GuiGate.Config.RunId}-1"],
            },
            new ServicesFixture("Leaf worker")
            {
                State = "Running",
                StartMode = "Automatic",
                Accepts = ["Stop"],
                DependsOn = [$"BwcE2E-{GuiGate.Config.RunId}-2"],
            },
            new ServicesFixture("Pre-stopped dependent")
            {
                State = "Stopped",
                StartMode = "Automatic",
                DependsOn = [$"BwcE2E-{GuiGate.Config.RunId}-1"],
            });

        using (ServicesRun run = ServicesRun.Open("controls-restart-dependents", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            string root = sandbox.DisplayNames[0];
            bool invoked = run.SelectService(root) && run.InvokeToolbar("ServicesRestart");
            AutomationElement? prompt = invoked ? driver.WaitForElement("ServicesRestartDependentsText", TimeSpan.FromSeconds(10)) : null;
            string promptText = driver.TextOf("ServicesRestartDependentsText");
            int leafAt = promptText.IndexOf("Leaf worker", StringComparison.Ordinal);
            int middleAt = promptText.IndexOf("Middle worker", StringComparison.Ordinal);
            bool distinctPrompt = prompt is not null
                && promptText.Contains("restart", StringComparison.OrdinalIgnoreCase)
                && leafAt >= 0
                && middleAt > leafAt
                && !promptText.Contains("Pre-stopped dependent", StringComparison.Ordinal);
            E2EResults.Record(
                "services.controls.restart-dependent-confirmation",
                distinctPrompt,
                $"Restart has its own prompt listing only active dependents leaf-first; message='{promptText}'.");

            bool declined = distinctPrompt && driver.Invoke("DialogSecondary") && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            bool noWritesOnDecline = !sandbox.JournalCalls().Any(call => call.Operation is "StartService" or "ControlService");
            E2EResults.Record(
                "services.controls.restart-dependent-decline",
                declined && noWritesOnDecline,
                $"Declining restart confirmation issues no write; declined={declined}, writes={sandbox.JournalCalls().Count(call => call.Operation is "StartService" or "ControlService")}.");

            bool secondInvoke = run.InvokeToolbar("ServicesRestart");
            AutomationElement? secondPrompt = secondInvoke ? driver.WaitForElement("ServicesRestartDependentsText", TimeSpan.FromSeconds(10)) : null;
            bool accepted = secondPrompt is not null && driver.Invoke("DialogPrimary");
            bool completed = accepted && driver.WaitForNoDialog(TimeSpan.FromSeconds(20));
            bool statesRestored = completed
                && run.WaitForCell(sandbox.DisplayNames[0], 2, "Running", TimeSpan.FromSeconds(10))
                && run.WaitForCell(sandbox.DisplayNames[1], 2, "Running", TimeSpan.FromSeconds(10))
                && run.WaitForCell(sandbox.DisplayNames[2], 2, "Running", TimeSpan.FromSeconds(10))
                && run.WaitForCell(sandbox.DisplayNames[3], 2, "Stopped", TimeSpan.FromSeconds(10));
            E2EResults.Record(
                "services.controls.restart-dependent-final-states",
                accepted && statesRestored,
                $"The active graph returns to Running while the pre-stopped dependent stays Stopped; states=[{string.Join(",", sandbox.DisplayNames.Select(name => run.CellTextFor(name, 2)))}].");
        }

        string[] writes = sandbox.JournalCalls()
            .Where(call => call.Operation is "StartService" or "ControlService")
            .Select(call => call.Operation + ":" + call.ServiceName)
            .ToArray();
        string[] expectedWrites =
        [
            "ControlService:" + sandbox.ServiceNames[2],
            "ControlService:" + sandbox.ServiceNames[1],
            "ControlService:" + sandbox.ServiceNames[0],
            "StartService:" + sandbox.ServiceNames[0],
            "StartService:" + sandbox.ServiceNames[1],
            "StartService:" + sandbox.ServiceNames[2],
        ];
        E2EResults.Record(
            "services.controls.restart-dependent-journal-order",
            writes.SequenceEqual(expectedWrites, StringComparer.Ordinal),
            $"Restart stops leaf-first, starts root-first, and never starts the pre-stopped dependent; writes=[{string.Join(", ", writes)}].");
        string evidence = sandbox.PublishEvidence("controls-restart-dependents");
        E2EResults.Record("services.controls.restart-dependent-evidence", Directory.Exists(evidence), $"Seed and journal evidence: {evidence}.");
        AssertNoFailures(checkStart, "Services dependent restart checks failed");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesControls_RestartDependentFailureReportsPartialResultAndStopsPlan()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "controls-restart-dependent-failure",
            new ServicesFixture("Core service")
            {
                State = "Running",
                StartMode = "Automatic",
                Accepts = ["Stop"],
            },
            new ServicesFixture("Failing worker")
            {
                State = "Running",
                StartMode = "Automatic",
                Accepts = ["Stop"],
                DependsOn = [$"BwcE2E-{GuiGate.Config.RunId}-1"],
                StartError = 5,
            },
            new ServicesFixture("Not-reached worker")
            {
                State = "Running",
                StartMode = "Automatic",
                Accepts = ["Stop"],
                DependsOn = [$"BwcE2E-{GuiGate.Config.RunId}-2"],
            });

        using (ServicesRun run = ServicesRun.Open("controls-restart-dependent-failure", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool selected = run.SelectService(sandbox.DisplayNames[0]);
            bool invoked = selected && run.InvokeToolbar("ServicesRestart");
            bool prompt = invoked && driver.WaitForElement("ServicesRestartDependentsText", TimeSpan.FromSeconds(10)) is not null;
            bool accepted = prompt && driver.Invoke("DialogPrimary");
            _ = accepted && driver.WaitForElement("ProgressTitle", TimeSpan.FromSeconds(5)) is not null;
            AutomationElement? error = accepted ? driver.WaitForElement("ServicesOperationErrorText", TimeSpan.FromSeconds(15)) : null;
            string errorText = driver.TextOf("ServicesOperationErrorText");
            bool preserved = error is not null
                && NamesFailure(errorText, "start", sandbox.DisplayNames[1], 5)
                && ListsNotRunning(errorText, sandbox.DisplayNames[1], sandbox.DisplayNames[2]);
            E2EResults.Record(
                "services.controls.restart-dependent-error",
                preserved,
                $"A dependent start refusal preserves its Win32 error; message='{errorText}'.");

            if (preserved)
            {
                _ = driver.Invoke("DialogPrimary");
            }

            bool closed = preserved && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            bool partialStates = closed
                && run.WaitForCell(sandbox.DisplayNames[0], 2, "Running", TimeSpan.FromSeconds(10))
                && run.WaitForCell(sandbox.DisplayNames[1], 2, "Stopped", TimeSpan.FromSeconds(10))
                && run.WaitForCell(sandbox.DisplayNames[2], 2, "Stopped", TimeSpan.FromSeconds(10));
            E2EResults.Record(
                "services.controls.restart-dependent-partial-states",
                accepted && partialStates,
                $"The root remains Running; the failed worker and later worker remain Stopped; states=[{string.Join(",", sandbox.DisplayNames.Select(name => run.CellTextFor(name, 2)))}].");
        }

        string[] starts = sandbox.JournalCalls()
            .Where(call => call.Operation == "StartService")
            .Select(call => call.ServiceName ?? string.Empty)
            .ToArray();
        bool stoppedLaterRestoration = starts.SequenceEqual([sandbox.ServiceNames[0], sandbox.ServiceNames[1]], StringComparer.Ordinal);
        E2EResults.Record(
            "services.controls.restart-dependent-no-later-start",
            stoppedLaterRestoration,
            $"The restoration plan stops after the failed worker start; starts=[{string.Join(", ", starts)}].");
        string evidence = sandbox.PublishEvidence("controls-restart-dependent-failure");
        E2EResults.Record("services.controls.restart-dependent-failure-evidence", Directory.Exists(evidence), $"Seed and journal evidence: {evidence}.");
        AssertNoFailures(checkStart, "Services partial dependent restart checks failed");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesControls_CancelDuringDependentRestoreReportsPartialState()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "controls-restart-cancel-restore",
            new ServicesFixture("Core service")
            {
                State = "Running",
                StartMode = "Automatic",
                Accepts = ["Stop"],
            },
            new ServicesFixture("Slow middle worker")
            {
                State = "Running",
                StartMode = "Automatic",
                Accepts = ["Stop"],
                DependsOn = [$"BwcE2E-{GuiGate.Config.RunId}-1"],
                StartMs = 15000,
                WaitHintMs = 20000,
            },
            new ServicesFixture("Leaf worker")
            {
                State = "Running",
                StartMode = "Automatic",
                Accepts = ["Stop"],
                DependsOn = [$"BwcE2E-{GuiGate.Config.RunId}-2"],
            });

        using (ServicesRun run = ServicesRun.Open("controls-restart-cancel-restore", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool selected = run.SelectService(sandbox.DisplayNames[0]);
            bool invoked = selected && run.InvokeToolbar("ServicesRestart");
            bool prompt = invoked && driver.WaitForElement("ServicesRestartDependentsText", TimeSpan.FromSeconds(10)) is not null;
            bool accepted = prompt && driver.Invoke("DialogPrimary");
            bool restorationStarted = accepted && ControlTestSupport.WaitUntil(
                () => driver.TextOf("ProgressStatus").Contains("Slow middle worker", StringComparison.Ordinal),
                TimeSpan.FromSeconds(15));
            bool canceled = restorationStarted && driver.Invoke("DialogSecondary");
            AutomationElement? message = canceled ? driver.WaitForElement("ServicesOperationErrorText", TimeSpan.FromSeconds(10)) : null;
            string text = driver.TextOf("ServicesOperationErrorText");
            bool honest = message is not null
                && text.Contains("canceled", StringComparison.OrdinalIgnoreCase)
                && ListsNotRunning(text, sandbox.DisplayNames[1], sandbox.DisplayNames[2]);
            E2EResults.Record(
                "services.controls.restart-cancel-partial-message",
                honest,
                $"Cancel during dependent restoration reports the incomplete graph honestly; message='{text}'.");

            if (honest)
            {
                _ = driver.Invoke("DialogPrimary");
            }

            bool closed = honest && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            bool rowsRefreshed = closed
                && run.WaitForCell(sandbox.DisplayNames[0], 2, "Running", TimeSpan.FromSeconds(5))
                && run.WaitForCell(sandbox.DisplayNames[1], 2, "Start Pending", TimeSpan.FromSeconds(5))
                && run.WaitForCell(sandbox.DisplayNames[2], 2, "Stopped", TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "services.controls.restart-cancel-partial-rows",
                accepted && rowsRefreshed,
                $"Refresh shows the selected service Running, the in-flight dependent Start Pending, and the later dependent Stopped; states=[{string.Join(",", sandbox.DisplayNames.Select(name => run.CellTextFor(name, 2)))}].");
        }

        string[] writes = sandbox.JournalCalls()
            .Where(call => call.Operation is "StartService" or "ControlService")
            .Select(call => call.Operation + ":" + call.ServiceName)
            .ToArray();
        string[] expectedWrites =
        [
            "ControlService:" + sandbox.ServiceNames[2],
            "ControlService:" + sandbox.ServiceNames[1],
            "ControlService:" + sandbox.ServiceNames[0],
            "StartService:" + sandbox.ServiceNames[0],
            "StartService:" + sandbox.ServiceNames[1],
        ];
        E2EResults.Record(
            "services.controls.restart-cancel-stops-later-work",
            writes.SequenceEqual(expectedWrites, StringComparer.Ordinal),
            $"Cancellation issues no later dependent start; writes=[{string.Join(", ", writes)}].");
        string evidence = sandbox.PublishEvidence("controls-restart-cancel-restore");
        E2EResults.Record("services.controls.restart-cancel-evidence", Directory.Exists(evidence), $"Seed and journal evidence: {evidence}.");
        AssertNoFailures(checkStart, "Services dependent restart cancellation checks failed");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesControls_RefusedDependentAndDependencyCycleDoNotReportSuccess()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox refused = ServicesSandbox.Create(
            "controls-dependent-refused",
            new ServicesFixture("Protected core")
            {
                State = "Running",
                StartMode = "Automatic",
                Accepts = ["Stop"],
            },
            new ServicesFixture("Denied dependent")
            {
                State = "Running",
                StartMode = "Automatic",
                Accepts = ["Stop"],
                DependsOn = [$"BwcE2E-{GuiGate.Config.RunId}-1"],
                Denied = true,
            });

        using (ServicesRun run = ServicesRun.Open("controls-dependent-refused", refused))
        using (var driver = new EditingDriver(run.Session))
        {
            bool openedPrompt = run.SelectService(refused.DisplayNames[0]) && run.InvokeToolbar("ServicesStop")
                && driver.WaitForElement("ServicesStopDependentsText", TimeSpan.FromSeconds(10)) is not null;
            bool accepted = openedPrompt && driver.Invoke("DialogPrimary");
            _ = accepted && driver.WaitForElement("ProgressTitle", TimeSpan.FromSeconds(5)) is not null;
            AutomationElement? error = accepted ? driver.WaitForElement("ServicesOperationErrorText", TimeSpan.FromSeconds(15)) : null;
            string text = driver.TextOf("ServicesOperationErrorText");
            E2EResults.Record(
                "services.controls.dependent-error-preserved",
                error is not null && NamesFailure(text, "stop", refused.DisplayNames[1], 5),
                $"The refused dependent stop shows its SCM error; message='{text}'.");
            if (error is not null)
            {
                _ = driver.Invoke("DialogPrimary");
            }

            bool rootNotStopped = run.WaitForCell(refused.DisplayNames[0], 2, "Running", TimeSpan.FromSeconds(5));
            bool refusalClosed = error is not null && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "services.controls.dependent-refusal-stops-plan",
                refusalClosed && rootNotStopped,
                $"The root stays Running after a dependent refusal; state='{run.CellTextFor(refused.DisplayNames[0], 2)}'.");
        }

        IReadOnlyList<string> refusalWrites = refused.JournalCalls()
            .Where(call => call.Operation == "ControlService")
            .Select(call => call.ServiceName ?? string.Empty)
            .ToArray();
        bool didNotStopRoot = refusalWrites.SequenceEqual([refused.ServiceNames[1]], StringComparer.Ordinal);
        E2EResults.Record(
            "services.controls.dependent-refusal-journal",
            didNotStopRoot,
            $"Only the denied dependent received a control request; names=[{string.Join(", ", refusalWrites)}].");

        ServicesSandbox cycle = ServicesSandbox.Create(
            "controls-cycle",
            new ServicesFixture("Cycle root")
            {
                State = "Running",
                StartMode = "Automatic",
                Accepts = ["Stop"],
                DependsOn = [$"BwcE2E-{GuiGate.Config.RunId}-3"],
            },
            new ServicesFixture("Cycle middle")
            {
                State = "Running",
                StartMode = "Automatic",
                Accepts = ["Stop"],
                DependsOn = [$"BwcE2E-{GuiGate.Config.RunId}-1"],
            },
            new ServicesFixture("Cycle leaf")
            {
                State = "Running",
                StartMode = "Automatic",
                Accepts = ["Stop"],
                DependsOn = [$"BwcE2E-{GuiGate.Config.RunId}-2"],
            });

        using (ServicesRun run = ServicesRun.Open("controls-cycle", cycle))
        using (var driver = new EditingDriver(run.Session))
        {
            bool selected = run.SelectService(cycle.DisplayNames[0]);
            bool invoked = selected && run.InvokeToolbar("ServicesStop");
            AutomationElement? cycleMessage = invoked ? driver.WaitForElement("ServicesDependencyCycleText", TimeSpan.FromSeconds(10)) : null;
            string message = driver.TextOf("ServicesDependencyCycleText");
            if (cycleMessage is not null)
            {
                _ = driver.Invoke("DialogPrimary");
            }

            bool messageClosed = cycleMessage is not null && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            bool noWrites = !cycle.JournalCalls().Any(call => call.Operation == "ControlService");
            E2EResults.Record(
                "services.controls.dependency-cycle-refused",
                selected && message.Contains("cycle", StringComparison.OrdinalIgnoreCase) && messageClosed && noWrites,
                $"The cycle is reported before prompting or writing; message='{message}', writes={cycle.JournalCalls().Count(call => call.Operation == "ControlService")}.");
        }

        string refusedEvidence = refused.PublishEvidence("controls-dependent-refused");
        string cycleEvidence = cycle.PublishEvidence("controls-cycle");
        E2EResults.Record(
            "services.controls.refusal-evidence",
            Directory.Exists(refusedEvidence) && Directory.Exists(cycleEvidence),
            $"Refusal and cycle seeds/journals: {refusedEvidence}; {cycleEvidence}.");
        AssertNoFailures(checkStart, "Services dependent refusal and cycle checks failed");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesControls_FailureTextsNameServiceActionAndStoppedServices()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string core = $"BwcE2E-{GuiGate.Config.RunId}-4";
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "controls-texts",
            new ServicesFixture("Ending") { EndsOnStart = true },
            new ServicesFixture("Coded") { StartExitCode = 42 },
            new ServicesFixture("Quiet")
            {
                State = "Running",
                Accepts = ["Stop"],
                WaitHintMs = 0,
                FixedCheckpoint = true,
                ReportDelayMs = 500,
                StopMs = 1500,
                StartMs = 1500,
            },
            new ServicesFixture("Core") { State = "Running", Accepts = ["Stop"] },
            new ServicesFixture("First worker") { State = "Running", Accepts = ["Stop"], DependsOn = [core] },
            new ServicesFixture("Refusing worker") { State = "Running", Accepts = ["Stop"], DependsOn = [core], Denied = true },
            new ServicesFixture("Lonely") { State = "Running", Accepts = ["Stop"], StartError = 5 });

        using (ServicesRun run = ServicesRun.Open("controls-texts", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            string ending = RunAndReadError(run, driver, "Ending", "ServicesStart", acceptPrompt: false);
            E2EResults.Record(
                "services.controls.text-started-then-stopped",
                ending.Contains("The Ending service on Local Computer started and then stopped.", StringComparison.Ordinal)
                    && !ending.Contains("1062", StringComparison.Ordinal),
                $"A service that ends by itself without an error is told in the words of classic; message='{ending}'.");

            string coded = RunAndReadError(run, driver, "Coded", "ServicesStart", acceptPrompt: false);
            E2EResults.Record(
                "services.controls.text-service-specific-code",
                coded.StartsWith("Windows could not start the Coded service on Local Computer.", StringComparison.Ordinal)
                    && coded.Contains("service-specific error code 42", StringComparison.Ordinal),
                $"The own error code of the service is shown; message='{coded}'.");

            bool restartSent = run.SelectService("Quiet") && run.InvokeToolbar("ServicesRestart");
            bool progressShown = restartSent && driver.WaitForElement("ProgressTitle", TimeSpan.FromSeconds(5)) is not null;
            bool cancelOffered = progressShown && driver.WaitForElement("DialogSecondary", TimeSpan.FromSeconds(2))?.IsEnabled == true;
            bool finished = progressShown && driver.WaitForNoDialog(TimeSpan.FromSeconds(20));
            bool running = finished && run.WaitForCell("Quiet", 2, "Running", TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "services.controls.restart-without-wait-hint",
                progressShown && cancelOffered && running,
                $"A service without a wait hint that reports its state late restarts under the progress window; shown/cancel/finished={progressShown}/{cancelOffered}/{finished}, state='{run.CellTextFor("Quiet", 2)}'.");

            string refusedStop = RunAndReadError(run, driver, "Core", "ServicesStop", acceptPrompt: true);
            E2EResults.Record(
                "services.controls.text-stop-lists-stopped-dependents",
                NamesFailure(refusedStop, "stop", "Refusing worker", 5) && ListsNotRunning(refusedStop, "First worker"),
                $"The message names the worker that refused and the one that is stopped now; message='{refusedStop}'.");

            string lonely = RunAndReadError(run, driver, "Lonely", "ServicesRestart", acceptPrompt: false);
            E2EResults.Record(
                "services.controls.text-restart-without-dependents",
                NamesFailure(lonely, "start", "Lonely", 5) && ListsNotRunning(lonely, "Lonely"),
                $"A failed Restart says that the start failed and that the service is not running; message='{lonely}'.");
        }

        string evidence = sandbox.PublishEvidence("controls-texts");
        E2EResults.Record("services.controls.texts-evidence", Directory.Exists(evidence), $"Seed and journal evidence: {evidence}.");
        AssertNoFailures(checkStart, "Services failure text checks failed");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesControls_DependentsThatStopByThemselvesDoNotEndThePlan()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string core = $"BwcE2E-{GuiGate.Config.RunId}-1";
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "controls-own-stop",
            new ServicesFixture("Core") { State = "Running", Accepts = ["Stop"] },
            new ServicesFixture("Leaving worker")
            {
                State = "Running",
                Accepts = ["Stop"],
                DependsOn = [core],
                ChangesItself = new ServicesOwnChange("Stopped", 500),
            },
            new ServicesFixture("Stopping worker")
            {
                State = "StopPending",
                Accepts = ["Stop"],
                DependsOn = [core],
                ChangesItself = new ServicesOwnChange("Stopped", 5000),
            });

        using (ServicesRun run = ServicesRun.Open("controls-own-stop", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool prompted = run.SelectService("Core") && run.InvokeToolbar("ServicesStop")
                && driver.WaitForElement("ServicesStopDependentsText", TimeSpan.FromSeconds(10)) is not null;
            // The first worker ends by itself while the question is open. The second is still stopping after it.
            Thread.Sleep(1000);
            bool accepted = prompted && driver.Invoke("DialogPrimary");
            bool closed = accepted && driver.WaitForNoDialog(TimeSpan.FromSeconds(20));
            string message = closed ? string.Empty : driver.TextOf("ServicesOperationErrorText");
            bool allStopped = closed && sandbox.DisplayNames.All(name => run.WaitForCell(name, 2, "Stopped", TimeSpan.FromSeconds(5)));
            E2EResults.Record(
                "services.controls.own-stop-is-no-error",
                allStopped,
                $"Stop goes on after a dependent that stopped by itself and one that was stopping; closed={closed}, states=[{string.Join(",", sandbox.DisplayNames.Select(name => run.CellTextFor(name, 2)))}], message='{message}'.");
            if (!closed)
            {
                _ = driver.Invoke("DialogPrimary");
            }
        }

        string evidence = sandbox.PublishEvidence("controls-own-stop");
        E2EResults.Record("services.controls.own-stop-evidence", Directory.Exists(evidence), $"Seed and journal evidence: {evidence}.");
        AssertNoFailures(checkStart, "Services dependents that stop by themselves failed");
    }

    private static string RunAndReadError(ServicesRun run, EditingDriver driver, string service, string toolbar, bool acceptPrompt)
    {
        if (!run.SelectService(service) || !run.InvokeToolbar(toolbar))
        {
            return $"(the command {toolbar} was not available for {service})";
        }

        if (acceptPrompt && (driver.WaitForElement("ServicesStopDependentsText", TimeSpan.FromSeconds(10)) is null || !driver.Invoke("DialogPrimary")))
        {
            return "(the question about the dependents was not shown)";
        }

        bool shown = driver.WaitForElement("ServicesOperationErrorText", TimeSpan.FromSeconds(20)) is not null;
        string text = shown ? driver.TextOf("ServicesOperationErrorText") : "(no message)";
        _ = shown && driver.Invoke("DialogPrimary") && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
        return text;
    }

    private static bool NamesFailure(string text, string action, string service, int code) =>
        text.StartsWith($"Windows could not {action} the {service} service on Local Computer.", StringComparison.Ordinal)
        && text.Contains($"Error {code}: ", StringComparison.Ordinal);

    private static bool ListsNotRunning(string text, params string[] services)
    {
        const string Heading = "not running now";
        int start = text.IndexOf(Heading, StringComparison.Ordinal);
        string[] listed = start < 0
            ? []
            : text[start..].Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(line => line.Trim()).ToArray();
        return services.All(service => listed.Contains(service, StringComparer.Ordinal))
            && listed.Length == services.Length;
    }

    private static void AssertNoFailures(int checkStart, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"{message}:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
