using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using Bwc.TaskScheduler.Tests;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Taskschd;

/// <summary>
/// The read side of the window on real tasks in an own folder: list, preview, refresh, start page and running tasks
/// (docs/failure-modes/taskschd-view.md, A, B and D).
/// </summary>
[TestClass]
public sealed class TaskschdReadTests
{
    private const int ActionMenu = 59002;
    private const int ViewMenu = 59003;
    private const int RefreshCommand = 63001;
    private const int RunningCommand = 63002;
    private const int PreviewCommand = 63003;
    private const int HiddenCommand = 63004;
    private const string HistoryLog = "Microsoft-Windows-TaskScheduler/Operational";
    private const string Daily = "<CalendarTrigger><StartBoundary>2099-03-04T05:06:07</StartBoundary><ScheduleByDay><DaysInterval>3</DaysInterval></ScheduleByDay></CalendarTrigger>";
    private const string Once = "<TimeTrigger><StartBoundary>2098-03-04T05:06:07</StartBoundary></TimeTrigger>";
    private const string Changed = "<RegistrationTrigger><Enabled>false</Enabled></RegistrationTrigger>";

    [TestMethod]
    [TestCategory("Taskschd")]
    [TestCategory("E2EOnly")]
    public void TaskschdRead_ShowsTasksPreviewAndHiddenOnes()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        using RealTasks tasks = RealTasks.Create();
        tasks.Add("Alpha", RealTasks.Xml(
            Daily,
            settings: "<Hidden>false</Hidden><RunOnlyIfIdle>true</RunOnlyIfIdle><WakeToRun>true</WakeToRun><ExecutionTimeLimit>PT90M</ExecutionTimeLimit><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>",
            info: "<Date>2020-01-02T03:04:05</Date><Author>BWC &amp; tests</Author><Description>First line\nSecond line</Description>"));
        tasks.Add("Beta", RealTasks.Xml(Once + Changed));
        tasks.Add("Gamma", RealTasks.Xml(settings: "<Hidden>true</Hidden>"));
        tasks.Add("Delta", RealTasks.Xml(settings: "<Enabled>false</Enabled>"));
        string daily = $"At {new DateTime(2099, 3, 4, 5, 6, 7).ToString("t", CultureInfo.CurrentCulture)} every 3 days";

        using TaskschdRun run = TaskschdRun.Open("taskschd-read");
        bool isFirst = run.SelectTreeItem(tasks.Folder[1..]) && run.WaitForRows(["Alpha", "Beta", "Delta", "Gamma"]);
        E2EResults.Record("taskschd.read.first-start", isFirst, $"Hidden tasks show at the first start, as in classic: [{string.Join(", ", run.RowNames())}].");
        bool isOpen = run.RunCommand(ViewMenu, HiddenCommand) && run.WaitForRows(["Alpha", "Beta", "Delta"]);
        E2EResults.Record("taskschd.read.rows", isOpen, $"Rows by name without the hidden task: [{string.Join(", ", run.RowNames())}].");
        E2EResults.Record("taskschd.read.hidden-count", run.StatusText().Contains("not shown: 1", StringComparison.Ordinal), $"The status line is '{run.StatusText()}'.");

        string next = new DateTime(2099, 3, 4, 5, 6, 7).ToString("G", CultureInfo.CurrentCulture);
        string created = new DateTime(2020, 1, 2, 3, 4, 5).ToString("G", CultureInfo.CurrentCulture);
        string[] cells = run.Cells("Alpha", 8);
        bool sameCells = cells is [_, "Ready", _, _, "", var result, "BWC & tests", _]
            && cells[2] == daily && cells[3] == next && cells[7] == created && result.EndsWith("(0x41303)", StringComparison.Ordinal);
        E2EResults.Record("taskschd.read.cells", sameCells, $"The row of Alpha is [{string.Join(" | ", cells)}].");
        E2EResults.Record("taskschd.read.many-triggers", run.Cells("Beta", 3) is [_, _, "Multiple triggers defined"], $"Beta: [{string.Join(" | ", run.Cells("Beta", 3))}].");
        E2EResults.Record("taskschd.read.disabled", run.Cells("Delta", 2) is [_, "Disabled"], $"Delta: [{string.Join(" | ", run.Cells("Delta", 2))}].");

        run.Session.Find("ConsoleListHeader_nextRun")?.Click();
        E2EResults.Record("taskschd.read.sort-by-value", run.WaitForRows(["Delta", "Beta", "Alpha"]), $"Sorted by the next run, never first: [{string.Join(", ", run.RowNames())}].");

        E2EResults.Record("taskschd.read.preview-empty", run.Session.Find("PreviewName") is null, "The preview is empty without a selected task.");
        CheckPreview(run, tasks, daily);

        bool isShown = run.RunCommand(ViewMenu, HiddenCommand) && ControlTestSupport.WaitUntil(() => run.RowNames().Contains("Gamma"), ControlTestSupport.UiTimeout);
        E2EResults.Record("taskschd.read.show-hidden", isShown, $"Show Hidden Tasks: [{string.Join(", ", run.RowNames())}], '{run.StatusText()}'.");
        E2EResults.Record("taskschd.read.selection-kept", run.TextOf("PreviewName") == "Alpha", $"After the refresh the preview shows '{run.TextOf("PreviewName")}'.");

        bool isHidden = run.RunCommand(ViewMenu, PreviewCommand) && ControlTestSupport.WaitUntil(() => run.Session.Find("TaskschdPreview") is null, ControlTestSupport.UiTimeout);
        E2EResults.Record("taskschd.read.preview-off", isHidden, "Show Preview Pane hides the preview.");
        Finish(checkStart);
    }

    [TestMethod]
    [TestCategory("Taskschd")]
    [TestCategory("E2EOnly")]
    public void TaskschdRead_RefreshKeepsThePlaceAndLeavesADeletedFolder()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        using RealTasks tasks = RealTasks.Create();
        tasks.AddFolder("Inner");
        tasks.Add(@"Inner\One", RealTasks.Xml(Once));
        tasks.Add(@"Inner\Two", RealTasks.Xml(Once));

        using TaskschdRun run = TaskschdRun.Open("taskschd-refresh");
        _ = run.SelectTreeItem(tasks.Folder[1..]);
        _ = ControlTestSupport.Expand(run.Session.Window.FindFirstDescendant(cf => cf.ByName(tasks.Folder[1..])));
        bool isOpen = run.SelectTreeItem("Inner") && run.WaitForRows(["One", "Two"]) && run.SelectRow("Two") && run.WaitForText("PreviewName", text => text == "Two");
        E2EResults.Record("taskschd.refresh.opened", isOpen, $"The inner folder shows [{string.Join(", ", run.RowNames())}].");

        tasks.Add(@"Inner\Three", RealTasks.Xml(Once));
        bool isAdded = run.RunCommand(ActionMenu, RefreshCommand) && run.WaitForRows(["One", "Three", "Two"]);
        E2EResults.Record("taskschd.refresh.added", isAdded && run.TextOf("PreviewName") == "Two", $"Rows: [{string.Join(", ", run.RowNames())}], selected: '{run.TextOf("PreviewName")}'.");

        tasks.Delete(@"Inner\Two");
        bool isGone = run.RunCommand(ActionMenu, RefreshCommand) && run.WaitForRows(["One", "Three"]);
        bool isEmpty = ControlTestSupport.WaitUntil(() => run.Session.Find("PreviewName") is null, ControlTestSupport.UiTimeout);
        E2EResults.Record("taskschd.refresh.deleted", isGone && isEmpty, $"Rows: [{string.Join(", ", run.RowNames())}]. Nothing is selected: {isEmpty}.");

        tasks.DeleteFolder("Inner");
        bool isAbove = run.RunCommand(ActionMenu, RefreshCommand)
            && ControlTestSupport.WaitUntil(() => run.StatusText().Contains(@"\Inner no longer exists", StringComparison.Ordinal), ControlTestSupport.UiTimeout);
        E2EResults.Record("taskschd.refresh.folder-deleted", isAbove && !run.HasTreeItem("Inner") && run.HasTreeItem(tasks.Folder[1..]), $"The status line is '{run.StatusText()}'.");
        Finish(checkStart);
    }

    [TestMethod]
    [TestCategory("Taskschd")]
    [TestCategory("E2EOnly")]
    public void TaskschdRead_StartPageOpensATaskAndTheWindowShowsRunningOnes()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        using RealTasks tasks = RealTasks.Create();
        string name = "Active " + tasks.RunId[^8..];
        tasks.Add(name, RealTasks.Xml(Once, RealTasks.Wait));
        tasks.Add("Expired", RealTasks.Xml("<TimeTrigger><StartBoundary>2001-01-01T00:00:00</StartBoundary></TimeTrigger>"));

        using TaskschdRun run = TaskschdRun.Open("taskschd-home");
        bool isRead = run.WaitForText("HomeActiveStatus", text => text.StartsWith("Summary:", StringComparison.Ordinal));
        E2EResults.Record("taskschd.home.active", isRead, $"Active Tasks: '{run.TextOf("HomeActiveStatus")}'.");
        bool isLogOn = IsHistoryOn();
        bool hasState = run.WaitForText("HomeRunsStatus", text => text.StartsWith(isLogOn ? "Summary:" : "Task history is disabled", StringComparison.Ordinal));
        E2EResults.Record("taskschd.home.runs", hasState, $"The history log is {(isLogOn ? "on" : "off")}, Task Status: '{run.TextOf("HomeRunsStatus")}'.");
        E2EResults.Record("taskschd.home.expired", !run.RowNames("HomeActive").Contains("Expired"), "A task that cannot start any more is not active.");

        run.Session.Find("HomeActive")?.Focus();
        ControlTestSupport.TypeAhead(run.Session, name);
        run.Session.SendKeys("ENTER");
        bool isOpened = run.WaitForText("PreviewName", text => text == name);
        E2EResults.Record("taskschd.home.open-task", isOpened && run.RowNames().Contains(name), $"Enter on an active task opens it in the library: '{run.TextOf("PreviewName")}'.");

        tasks.Run(name);
        _ = RealTasks.WaitUntil(() => (int)tasks.Get(name).State == 4);
        bool isRunning = run.RunCommand(ActionMenu, RefreshCommand) && ControlTestSupport.WaitUntil(() => run.Cells(name, 2) is [_, "Running"], ControlTestSupport.UiTimeout);
        E2EResults.Record("taskschd.running.row", isRunning, $"The row of the task that runs: [{string.Join(" | ", run.Cells(name, 2))}].");

        using (var driver = new EditingDriver(run.Session))
        {
            bool isShown = run.FocusTree(tasks.Folder[1..]) && run.RunCommand(ActionMenu, RunningCommand) && driver.WaitForDialog(TimeSpan.FromSeconds(10));
            AutomationElement? list = driver.WaitForElement("RunningTasks", TimeSpan.FromSeconds(5));
            bool hasRow = isShown && ControlTestSupport.WaitUntil(() => list?.FindFirstDescendant(cf => cf.ByName(name)) is not null, ControlTestSupport.UiTimeout);
            E2EResults.Record("taskschd.running.window", hasRow, $"All Running Tasks shows the task: {hasRow}, '{driver.TextOf("RunningStatus")}'.");
            _ = driver.Invoke("RunningClose");
            E2EResults.Record("taskschd.running.closed", driver.WaitForNoDialog(TimeSpan.FromSeconds(5)), "Close closes the window.");
        }

        tasks.Stop(name);
        bool isEnded = ControlTestSupport.WaitUntil(() => run.Cells(name, 2) is [_, "Ready"], TimeSpan.FromSeconds(20));
        E2EResults.Record("taskschd.running.followed", isEnded, $"The row follows the task to its end without a refresh: [{string.Join(" | ", run.Cells(name, 2))}].");
        Finish(checkStart);
    }

    private static void CheckPreview(TaskschdRun run, RealTasks tasks, string daily)
    {
        bool isShown = run.SelectRow("Alpha") && run.WaitForText("PreviewName", text => text == "Alpha");
        string description = run.TextOf("PreviewDescription").ReplaceLineEndings("\n");
        E2EResults.Record(
            "taskschd.preview.general",
            isShown && run.TextOf("PreviewLocation") == tasks.Folder && run.TextOf("PreviewAuthor") == "BWC & tests" && description == "First line\nSecond line"
                && run.IsChecked("PreviewLoggedOn") && !run.IsChecked("PreviewAnyLogon") && !run.IsChecked("PreviewHidden"),
            $"'{run.TextOf("PreviewLocation")}', '{run.TextOf("PreviewAuthor")}', '{description}', account '{run.TextOf("PreviewAccount")}'.");
        E2EResults.Record(
            "taskschd.preview.account",
            run.TextOf("PreviewAccount").EndsWith(@"\" + Environment.UserName, StringComparison.OrdinalIgnoreCase),
            "The account has its name and not a SID.");

        bool hasTriggers = run.SelectPage("Triggers") && run.WaitForRows(["Daily"], "PreviewTriggers");
        string[] trigger = run.Cells("Daily", 3, "PreviewTriggers");
        E2EResults.Record("taskschd.preview.triggers", hasTriggers && trigger is [_, var details, "Enabled"] && details == daily, $"[{string.Join(" | ", trigger)}]");

        bool hasActions = run.SelectPage("Actions") && run.WaitForRows(["Start a program"], "PreviewActions");
        string[] action = run.Cells("Start a program", 2, "PreviewActions");
        E2EResults.Record("taskschd.preview.actions", hasActions && action is [_, @"%SystemRoot%\System32\bwc-no-such-program.exe a"], $"[{string.Join(" | ", action)}]");

        bool hasConditions = run.SelectPage("Conditions") && ControlTestSupport.WaitUntil(() => run.Session.Find("PreviewWake") is not null, ControlTestSupport.UiTimeout);
        E2EResults.Record(
            "taskschd.preview.conditions",
            hasConditions && run.IsChecked("PreviewIdleFor") && run.IsChecked("PreviewWake") && !run.IsChecked("PreviewMainsPower") && run.IsChecked("PreviewStopOnBattery") && !run.IsChecked("PreviewNetwork"),
            "Idle, wake and stop on battery are on; mains power only and network are off.");

        bool hasSettings = run.SelectPage("Settings") && run.WaitForText("PreviewTimeLimit", text => text == "1 hour 30 minutes");
        E2EResults.Record("taskschd.preview.settings", hasSettings && run.TextOf("PreviewPolicy") == "Do not start a new instance", $"Time limit '{run.TextOf("PreviewTimeLimit")}', rule '{run.TextOf("PreviewPolicy")}'.");

        bool isLogOn = IsHistoryOn();
        bool hasHistory = run.SelectPage("History") && run.WaitForText("PreviewHistoryStatus", text => text.Contains("events: ", StringComparison.Ordinal));
        E2EResults.Record(
            "taskschd.preview.history",
            hasHistory && run.PageTitle(5) == (isLogOn ? "History" : "History (disabled)"),
            $"The log is {(isLogOn ? "on" : "off")}, the page is '{run.PageTitle(5)}': '{run.TextOf("PreviewHistoryStatus")}'.");
        _ = run.SelectPage("General");
    }

    private static bool IsHistoryOn()
    {
        using var log = new EventLogConfiguration(HistoryLog);
        return log.IsEnabled;
    }

    private static void Finish(int checkStart)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
    }
}
