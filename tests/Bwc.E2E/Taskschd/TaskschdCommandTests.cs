using System.Diagnostics.Eventing.Reader;
using System.Text;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using Bwc.E2E.ImportExport;
using Bwc.TaskScheduler.Tests;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Taskschd;

/// <summary>
/// The commands of the window on real tasks in an own folder. Each result is read back from the Task Scheduler of Windows
/// and not from the window (docs/failure-modes/taskschd-view.md, C and D4).
/// </summary>
[TestClass]
public sealed class TaskschdCommandTests
{
    private const int ActionMenu = 59002;
    private const int ViewMenu = 59003;
    private const int RunningCommand = 63002;
    private const int HiddenCommand = 63004;
    private const int RunId = 63005;
    private const int EndId = 63006;
    private const int EnableId = 63007;
    private const int DisableId = 63008;
    private const int ExportId = 63009;
    private const int NewFolderId = 63012;
    private const int DeleteFolderId = 63013;
    private const int EnableHistoryId = 63014;
    private const int DisableHistoryId = 63015;
    private const int Ready = 3;
    private const int Running = 4;
    private const string QuestionText = "TaskschdQuestionText";
    private const string ProblemText = "TaskschdOperationErrorText";
    private const string HistoryLog = "Microsoft-Windows-TaskScheduler/Operational";
    private static readonly TimeSpan DialogTime = TimeSpan.FromSeconds(10);

    [TestMethod]
    [TestCategory("Taskschd")]
    [TestCategory("E2EOnly")]
    public void TaskschdCommands_RunEndEnableDisableAndDelete()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        using RealTasks tasks = RealTasks.Create();
        tasks.Add("Long", RealTasks.Xml(actions: RealTasks.Wait));
        tasks.Add("Other", RealTasks.Xml());
        tasks.Add("Secret", RealTasks.Xml(settings: "<Hidden>true</Hidden>"));

        using TaskschdRun run = TaskschdRun.Open("taskschd-commands", tasks.RunId);
        using var driver = new EditingDriver(run.Session);
        _ = run.SelectTreeItem(tasks.Folder[1..]) && run.WaitForRows(["Long", "Other", "Secret"]) && run.RunCommand(ViewMenu, HiddenCommand);
        bool isOpen = run.WaitForRows(["Long", "Other"]) && run.FocusRow("Long");
        E2EResults.Record("taskschd.commands.menu", isOpen && run.ShownActions(RunId, EndId, DisableId, ExportId).Length == 4, "The Action menu has the commands of the selected task.");
        E2EResults.Record("taskschd.commands.menu-hidden", run.ShownActions(EnableId, NewFolderId, DeleteFolderId).Length == 0, "It has no Enable for an enabled task and no commands of the folder.");

        bool isStarted = run.RunCommand(ActionMenu, RunId) && RealTasks.WaitUntil(() => (int)tasks.Get("Long").State == Running);
        bool hasNotice = run.WaitForStatus("\"Long\" was started");
        E2EResults.Record("taskschd.commands.run", isStarted && hasNotice && run.WaitForCell("Long", 1, "Running"), $"Run starts the task: '{run.StatusText()}'.");

        bool isRefused = run.RunCommand(ActionMenu, RunId) && driver.WaitForDialog(DialogTime) && driver.TextOf(ProblemText).Contains("runs already", StringComparison.Ordinal);
        E2EResults.Record("taskschd.commands.run-again", isRefused, $"A second start is reported as none: '{driver.TextOf(ProblemText)}'.");
        _ = driver.Invoke("DialogPrimary") && driver.WaitForNoDialog();

        bool isAsked = run.RunCommand(ActionMenu, EndId) && driver.WaitForDialog(DialogTime);
        string question = driver.TextOf(QuestionText);
        bool isNoDefault = ControlTestSupport.WaitUntil(() => driver.HasKeyboardFocus("DialogSecondary"), TimeSpan.FromSeconds(3));
        _ = PressInDialog(driver, VirtualKeyShort.ESCAPE);
        bool isKept = driver.WaitForNoDialog() && (int)tasks.Get("Long").State == Running;
        E2EResults.Record("taskschd.commands.end-question", isAsked && isNoDefault && isKept && question.Contains("\"Long\"", StringComparison.Ordinal), $"'{question}', No is the default: {isNoDefault}. Escape ends nothing: {isKept}.");

        bool isEnded = run.RunCommand(ActionMenu, EndId) && driver.WaitForDialog(DialogTime) && driver.Invoke("DialogPrimary") && driver.WaitForNoDialog()
            && RealTasks.WaitUntil(() => (int)tasks.Get("Long").State == Ready) && run.WaitForCell("Long", 1, "Ready");
        E2EResults.Record("taskschd.commands.end", isEnded, $"Yes ends the task: '{run.StatusText()}'.");

        bool isDisabled = run.RunCommand(ActionMenu, DisableId) && RealTasks.WaitUntil(() => !(bool)tasks.Get("Long").Enabled) && run.WaitForCell("Long", 1, "Disabled");
        E2EResults.Record("taskschd.commands.disable", isDisabled && (bool)tasks.Get("Other").Enabled, "Disable changes the selected task only and asks nothing.");
        bool isSwitched = run.ShownActions(RunId, EndId, EnableId, DisableId) is [EnableId];
        E2EResults.Record("taskschd.commands.disabled-menu", isSwitched, "A disabled task has Enable, and no Run, End and Disable.");
        bool isEnabled = run.RunCommand(ActionMenu, EnableId) && RealTasks.WaitUntil(() => (bool)tasks.Get("Long").Enabled) && run.WaitForCell("Long", 1, "Ready");
        E2EResults.Record("taskschd.commands.enable", isEnabled, "Enable turns it on again.");
        bool isEndHarmless = run.RunCommand(ActionMenu, EndId) && driver.WaitForDialog(DialogTime) && driver.Invoke("DialogPrimary") && driver.WaitForNoDialog() && run.WaitForStatus("no running instance");
        E2EResults.Record("taskschd.commands.end-idle", isEndHarmless, $"End of a task that does not run is no error: '{run.StatusText()}'.");

        _ = run.FocusRow("Long");
        _ = driver.TypeKeys("CONTROL+KEY_A");
        bool areBothOff = run.RunCommand(ActionMenu, DisableId) && RealTasks.WaitUntil(() => !(bool)tasks.Get("Long").Enabled && !(bool)tasks.Get("Other").Enabled);
        E2EResults.Record("taskschd.commands.several", areBothOff && run.WaitForStatus("2 of 2 tasks were disabled"), $"Two selected tasks: '{run.StatusText()}'.");

        _ = run.FocusRow("Other");
        run.Session.SendKeys("DELETE");
        bool isDeleteAsked = driver.WaitForDialog(DialogTime) && driver.TextOf(QuestionText).Contains("\"Other\"", StringComparison.Ordinal);
        _ = PressInDialog(driver, VirtualKeyShort.RETURN);
        bool isStillThere = driver.WaitForNoDialog() && run.RowNames().Contains("Other");
        run.Session.SendKeys("DELETE");
        bool isDeleted = driver.WaitForDialog(DialogTime) && driver.Invoke("DialogPrimary") && driver.WaitForNoDialog() && run.WaitForRows(["Long"]);
        E2EResults.Record("taskschd.commands.delete", isDeleteAsked && isStillThere && isDeleted && !tasks.Exists("Other"), $"Delete asks, Enter means No, Yes deletes: '{run.StatusText()}'.");

        tasks.Add("Goes on", RealTasks.Xml(actions: RealTasks.Wait.Replace("-n 60", "-n 20", StringComparison.Ordinal)));
        tasks.Run("Goes on");
        _ = RealTasks.WaitUntil(() => (int)tasks.Get("Goes on").State == Running);
        run.Session.SendKeys("F5");
        _ = run.WaitForRows(["Goes on", "Long"]) && run.FocusRow("Goes on");
        run.Session.SendKeys("DELETE");
        bool isGoing = driver.WaitForDialog(DialogTime) && driver.Invoke("DialogPrimary") && driver.WaitForNoDialog() && run.WaitForStatus("goes on");
        E2EResults.Record("taskschd.commands.delete-running", isGoing && !tasks.Exists("Goes on"), $"Delete tells that the program goes on: '{run.StatusText()}'.");

        _ = run.RunCommand(ViewMenu, HiddenCommand) && run.WaitForRows(["Long", "Secret"]) && run.FocusRow("Secret");
        run.Session.SendKeys("DELETE");
        bool isHiddenKept = driver.WaitForDialog(DialogTime) && driver.TextOf(ProblemText).Contains("Hidden check box", StringComparison.Ordinal);
        _ = driver.Invoke("DialogPrimary") && driver.WaitForNoDialog();
        E2EResults.Record("taskschd.commands.delete-hidden", isHiddenKept && tasks.Exists("Secret"), "A hidden task is not deleted, and the message says what to do.");
        driver.CloseDialogs();
        Finish(checkStart);
    }

    [TestMethod]
    [TestCategory("Taskschd")]
    [TestCategory("E2EOnly")]
    public void TaskschdCommands_FoldersAndHistory()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        using RealTasks tasks = RealTasks.Create();
        using TaskschdRun run = TaskschdRun.Open("taskschd-folders", tasks.RunId);
        using var driver = new EditingDriver(run.Session);
        string folder = tasks.Folder[1..];
        bool isOpen = run.SelectTreeItem(folder) && run.WaitForStatus("0") && run.RunCommand(ActionMenu, NewFolderId) && driver.WaitForDialog(DialogTime);
        bool isEmptyOff = driver.WaitForElement("NewFolderOk")?.IsEnabled == false;
        E2EResults.Record("taskschd.folder.new", isOpen && isEmptyOff, "New Folder asks for a name, and OK is off without one.");

        _ = driver.SetText("NewFolderName", "a/b") && driver.Invoke("NewFolderOk");
        bool isNamed = driver.WaitForElement(ProblemText, DialogTime) is not null && driver.TextOf(ProblemText).Contains("cannot have", StringComparison.Ordinal);
        E2EResults.Record("taskschd.folder.invalid", isNamed, $"'{driver.TextOf(ProblemText)}'");
        _ = PressInDialog(driver, VirtualKeyShort.RETURN) && ControlTestSupport.WaitUntil(() => driver.TextOf(ProblemText).Length == 0, DialogTime);
        bool isCreated = driver.TextOf("NewFolderName") == "a/b" && driver.SetText("NewFolderName", "Inner") && driver.Invoke("NewFolderOk") && driver.WaitForNoDialog();
        bool isInTree = isCreated && ControlTestSupport.WaitUntil(() => run.HasTreeItem("Inner"), ControlTestSupport.UiTimeout);
        E2EResults.Record("taskschd.folder.created", isInTree && tasks.FolderExists("Inner"), "The window stays open after a wrong name, and then the folder is in the tree.");

        _ = run.RunCommand(ActionMenu, NewFolderId) && driver.WaitForDialog(DialogTime) && driver.SetText("NewFolderName", "INNER") && driver.Invoke("NewFolderOk");
        bool isUsed = driver.WaitForElement(ProblemText, DialogTime) is not null && driver.TextOf(ProblemText).Contains("used already", StringComparison.Ordinal);
        E2EResults.Record("taskschd.folder.exists", isUsed, $"'{driver.TextOf(ProblemText)}'");
        driver.CloseDialogs();

        tasks.Add(@"Inner\Task", RealTasks.Xml());
        _ = run.SelectTreeItem("Inner") && run.WaitForRows(["Task"]);
        bool isRefused = run.RunCommand(ActionMenu, DeleteFolderId) && driver.WaitForDialog(DialogTime) && driver.Invoke("DialogPrimary")
            && driver.WaitForElement(ProblemText, DialogTime) is not null && driver.TextOf(ProblemText).Contains("not empty", StringComparison.Ordinal);
        E2EResults.Record("taskschd.folder.not-empty", isRefused && tasks.FolderExists("Inner"), $"'{driver.TextOf(ProblemText)}'");
        driver.CloseDialogs();

        tasks.Delete(@"Inner\Task");
        bool isDeleted = run.RunCommand(ActionMenu, DeleteFolderId) && driver.WaitForDialog(DialogTime) && driver.Invoke("DialogPrimary") && driver.WaitForNoDialog()
            && ControlTestSupport.WaitUntil(() => !run.HasTreeItem("Inner"), ControlTestSupport.UiTimeout);
        E2EResults.Record("taskschd.folder.deleted", isDeleted && !tasks.FolderExists("Inner"), $"'{run.StatusText()}'");
        E2EResults.Record("taskschd.folder.library", run.SelectTreeItem(TaskschdRun.LibraryName) && run.ShownActions(NewFolderId, DeleteFolderId) is [NewFolderId], "The library cannot be deleted.");

        // The policy of the E2E build refuses this one, as Windows does without administrator rights.
        using var log = new EventLogConfiguration(HistoryLog);
        bool wasOn = log.IsEnabled;
        bool isHistoryRefused = run.RunCommand(ActionMenu, wasOn ? DisableHistoryId : EnableHistoryId) && driver.WaitForDialog(DialogTime);
        string text = driver.TextOf(ProblemText);
        driver.CloseDialogs();
        using var after = new EventLogConfiguration(HistoryLog);
        E2EResults.Record(
            "taskschd.history.refused",
            isHistoryRefused && after.IsEnabled == wasOn && (Environment.IsPrivilegedProcess || text.Contains("needs administrator rights", StringComparison.Ordinal)),
            $"'{text.ReplaceLineEndings(" ")}'");
        Finish(checkStart);
    }

    [TestMethod]
    [TestCategory("Taskschd")]
    [TestCategory("E2EOnly")]
    public void TaskschdCommands_ExportAndEndOfOneInstance()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        using RealTasks tasks = RealTasks.Create();
        string name = "Two " + tasks.RunId[^8..];
        tasks.Add(name, RealTasks.Xml(actions: RealTasks.Wait, settings: "<MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy>", info: "<Description>ünï &amp; 日本</Description>"));
        using TaskschdRun run = TaskschdRun.Open("taskschd-export", tasks.RunId);
        using var driver = new EditingDriver(run.Session);
        _ = run.SelectTreeItem(tasks.Folder[1..]) && run.WaitForRows([name]) && run.FocusRow(name);

        string target = Path.Combine(GuiGate.Config.DataRootFor("taskschd-export"), "exported.xml");
        using (var pickers = new SystemFileDialogDriver(run.Session))
        {
            // A dialog that stays open would block every later step.
            _ = run.RunCommand(ActionMenu, ExportId);
            IntPtr dialog = pickers.WaitForDialog(TimeSpan.FromSeconds(15));
            bool isAccepted = pickers.TrySetFileName(dialog, target, out string notes) && pickers.TryAccept(dialog, "Save", out notes) && pickers.WaitGone(dialog, DialogTime);
            if (!isAccepted && dialog != IntPtr.Zero)
            {
                _ = pickers.TryCancel(dialog);
            }

            E2EResults.Record("taskschd.export.dialog", isAccepted, $"The save dialog takes the name. {notes}");
        }

        bool isWritten = run.WaitForStatus("was exported") && File.Exists(target);
        byte[] bytes = isWritten ? File.ReadAllBytes(target) : [];
        bool isSame = bytes is [0xFF, 0xFE, ..] && Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2) == (string)tasks.Get(name).Xml;
        E2EResults.Record("taskschd.export.content", isSame, $"The file holds the text of Windows as UTF-16 ({bytes.Length} bytes).");

        tasks.Run(name);
        tasks.Run(name);
        _ = RealTasks.WaitUntil(() => tasks.InstanceCount(name) == 2);
        bool isShown = run.FocusTree(tasks.Folder[1..]) && run.RunCommand(ActionMenu, RunningCommand) && driver.WaitForDialog(DialogTime);
        AutomationElement? list = driver.WaitForElement("RunningTasks", TimeSpan.FromSeconds(5));
        bool hasBoth = isShown && ControlTestSupport.WaitUntil(() => list?.FindAllDescendants(cf => cf.ByName(name)).Length >= 2, ControlTestSupport.UiTimeout);
        E2EResults.Record("taskschd.running.two", hasBoth && driver.WaitForElement("RunningEnd")?.IsEnabled == false, $"Both instances show, and End Task is off without a selection: '{driver.TextOf("RunningStatus")}'.");
        ControlTestSupport.Select(list?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem)).FirstOrDefault(row => row.Name == name));
        bool isEnded = ControlTestSupport.WaitUntil(() => driver.WaitForElement("RunningEnd")?.IsEnabled == true, TimeSpan.FromSeconds(3))
            && driver.Invoke("RunningEnd") && driver.WaitForElement(QuestionText, DialogTime) is not null && driver.Invoke("DialogPrimary")
            && RealTasks.WaitUntil(() => tasks.InstanceCount(name) == 1);
        E2EResults.Record("taskschd.running.end-one", isEnded, $"End Task ends one of two instances: {tasks.InstanceCount(name)} left.");
        driver.CloseDialogs();
        Finish(checkStart);
    }

    /// <summary>Sends a key only when a dialog of the app has the foreground.</summary>
    private static bool PressInDialog(EditingDriver driver, VirtualKeyShort key)
    {
        bool isReady = ControlTestSupport.WaitUntil(() => driver.FocusedAutomationId().Length > 0 && !driver.HasKeyboardFocus(TaskschdRun.ListId), TimeSpan.FromSeconds(3));
        if (isReady)
        {
            Keyboard.Type(key);
        }

        return isReady;
    }

    private static void Finish(int checkStart)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
    }
}
