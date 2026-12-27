using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using Bwc.TaskScheduler.Tests;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Taskschd;

/// <summary>
/// Another computer (docs/failure-modes/taskschd-view.md, E). In the test build this computer can stand in for another one,
/// so the read-only window shows real tasks. A real second computer is a check by hand.
/// </summary>
[TestClass]
public sealed class TaskschdRemoteTests
{
    private const int ActionMenu = 59002;
    private const int ConnectId = 63019;
    private const int RunningTasksId = 63002;
    private const int PropertiesId = 63010;
    private const int ExportId = 63009;
    private const string StandIn = "OTHER-PC";
    private const string RemoteRoot = "Task Scheduler (" + StandIn + ")";
    private const string TargetVariable = "BWC_E2E_CONNECT_TARGET";
    private static readonly int[] FolderChanges = [63016, 63017, 63018, 63012, 63013];
    private static readonly int[] TaskChanges = [63005, 63006, 63008, 63011];
    private static readonly TimeSpan DialogTime = TimeSpan.FromSeconds(10);

    [TestMethod]
    [TestCategory("Taskschd")]
    [TestCategory("E2EOnly")]
    public void TaskschdRemote_AnotherComputerCanBeReadButNotChanged()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        using RealTasks tasks = RealTasks.Create();
        tasks.Add("Shown", RealTasks.Xml("<TimeTrigger><StartBoundary>2099-01-01T08:00:00</StartBoundary></TimeTrigger>"));
        string before = tasks.Get("Shown").Xml;
        string folder = tasks.Folder[1..];
        using TaskschdRun run = TaskschdRun.Open("taskschd-remote", tasks.RunId, (TargetVariable, StandIn), ("BWC_E2E_TASKSCHD_STAND_IN", StandIn));
        using var driver = new EditingDriver(run.Session);
        var editor = new TaskEditorDriver(driver);

        bool isOffered = run.SelectTreeItem(folder) && run.FocusTree(folder) && run.ShownActions(ConnectId).Length == 0;
        isOffered &= OpenConnect(run, editor);
        _ = E2EResults.CaptureScreenshot("taskschd.remote.connect", run.Session);
        E2EResults.Record("taskschd.remote.offered", isOffered, $"Only the root offers the connection. {editor.Problems}");
        editor.Press("DialogPrimary");
        bool isShown = ControlTestSupport.WaitUntil(() => run.HasTreeItem(RemoteRoot), DialogTime) && !run.HasTreeItem(TaskschdRun.LocalRootName);
        bool isNamed = ControlTestSupport.WaitUntil(() => Win32.TitleOf(run.Session.MainHwnd) == RemoteRoot, DialogTime) && run.WaitForStatus("can be viewed but not changed");
        _ = E2EResults.CaptureScreenshot("taskschd.remote.start-page", run.Session);
        E2EResults.Record("taskschd.remote.connected", isShown && isNamed, $"Tree, title and status name the computer: '{Win32.TitleOf(run.Session.MainHwnd)}', '{run.StatusText()}'.");

        _ = run.SelectTreeItem(folder) && run.FocusTree(folder);
        bool isList = run.WaitForRows(["Shown"]);
        int[] enabled = [.. FolderChanges.Where(id => run.IsCommandEnabled(ActionMenu, id))];
        _ = run.FocusRow("Shown");
        int[] enabledForTask = [.. TaskChanges.Where(id => run.IsCommandEnabled(ActionMenu, id))];
        bool canRead = run.IsCommandEnabled(ActionMenu, ExportId) && run.IsCommandEnabled(ActionMenu, PropertiesId);
        E2EResults.Record("taskschd.remote.commands", isList && canRead && enabled.Length + enabledForTask.Length == 0, $"Every change is off (on: {string.Join(", ", enabled.Concat(enabledForTask))}), Export and Properties are on.");

        bool isOpen = run.RunCommand(ActionMenu, PropertiesId) && editor.WaitFor("EditorCancel");
        bool isReadOnly = driver.WaitForElement("EditorOk", TimeSpan.FromSeconds(1)) is null && driver.WaitForElement("EditorHidden")?.IsEnabled == false;
        _ = E2EResults.CaptureScreenshot("taskschd.remote.properties", run.Session);
        isReadOnly &= editor.Page(1) && run.SelectRow(0, "EditorTriggers")
            && new[] { "EditorNewTrigger", "EditorEditTrigger", "EditorDeleteTrigger" }.All(id => driver.WaitForElement(id)?.IsEnabled == false);
        _ = editor.Page(5);
        string status = editor.TextOf("EditorHistoryStatus");
        editor.Press("EditorCancel");
        E2EResults.Record("taskschd.remote.properties", isOpen && isReadOnly && status.Length > 1 && editor.WaitForClosed("EditorCancel"), $"The properties open without OK, and the history is read: '{status}'. {editor.Problems}");

        _ = run.FocusTree(folder) && run.RunCommand(ActionMenu, RunningTasksId);
        bool isRunning = editor.WaitFor("RunningEnd") && driver.WaitForElement("RunningEnd")?.IsEnabled == false;
        driver.CloseDialogs();
        E2EResults.Record("taskschd.remote.running", isRunning, "The window with the running tasks cannot end one.");

        _ = run.SelectTreeItem(RemoteRoot);
        _ = OpenConnect(run, editor, RemoteRoot);
        editor.Choose("TaskschdConnectLocal");
        editor.Press("DialogPrimary");
        bool isBack = ControlTestSupport.WaitUntil(() => run.HasTreeItem(TaskschdRun.LocalRootName), DialogTime) && run.SelectTreeItem(folder) && run.FocusTree(folder)
            && ControlTestSupport.WaitUntil(() => FolderChanges.All(id => run.IsCommandEnabled(ActionMenu, id)), DialogTime);
        E2EResults.Record("taskschd.remote.back", isBack && (string)tasks.Get("Shown").Xml == before, $"This computer can be changed again. {editor.Problems}");
        driver.CloseDialogs();
        Finish(checkStart);
    }

    [TestMethod]
    [TestCategory("Taskschd")]
    [TestCategory("E2EOnly")]
    public void TaskschdRemote_AFailedConnectionKeepsThisComputer()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        const string Unknown = "bwc-no-such-computer.invalid";
        using TaskschdRun run = TaskschdRun.Open("taskschd-remote-failed", null, (TargetVariable, Unknown));
        using var driver = new EditingDriver(run.Session);
        var editor = new TaskEditorDriver(driver);

        _ = OpenConnect(run, editor);
        editor.Type("TaskschdConnectComputer", "two words");
        editor.Press("DialogPrimary");
        _ = editor.WaitFor("TaskschdConnectValidationError");
        string refused = editor.TextOf("TaskschdConnectValidationError");
        E2EResults.Record("taskschd.remote.bad-name", refused == "Enter a valid computer name." && driver.WaitForElement("TaskschdConnectComputer") is not null, $"'{refused}'");

        editor.Type("TaskschdConnectComputer", Environment.MachineName.ToLowerInvariant());
        editor.Press("DialogPrimary");
        bool isLocal = editor.WaitForClosed("TaskschdConnectComputer") && driver.WaitForElement("TaskschdOperationErrorText", TimeSpan.FromSeconds(1)) is null && run.HasTreeItem(TaskschdRun.LocalRootName);
        E2EResults.Record("taskschd.remote.own-name", isLocal, "The own name is this computer.");

        _ = OpenConnect(run, editor);
        editor.Press("DialogPrimary");
        bool isTold = driver.WaitForElement("TaskschdOperationErrorText", TimeSpan.FromSeconds(60)) is not null;
        string text = driver.TextOf("TaskschdOperationErrorText");
        _ = E2EResults.CaptureScreenshot("taskschd.remote.failed", run.Session);
        driver.CloseDialogs();
        E2EResults.Record("taskschd.remote.failed", isTold && text.StartsWith("Could not connect to " + Unknown, StringComparison.Ordinal) && run.HasTreeItem(TaskschdRun.LocalRootName) && Win32.TitleOf(run.Session.MainHwnd) == "Task Scheduler", $"'{text}' {editor.Problems}");
        Finish(checkStart);
    }

    private static bool OpenConnect(TaskschdRun run, TaskEditorDriver editor, string root = TaskschdRun.LocalRootName) =>
        run.SelectTreeItem(root) && run.FocusTree(root) && run.RunCommand(ActionMenu, ConnectId) && editor.WaitFor("TaskschdConnectComputer");

    private static void Finish(int checkStart)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
    }
}
