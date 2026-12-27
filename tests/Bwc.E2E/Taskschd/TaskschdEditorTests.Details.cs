using System.Text.Json;
using System.Xml.Linq;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using Bwc.TaskScheduler.Tests;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Taskschd;

/// <summary>
/// Stored values that a box shows in another way, the question for the program box, and the tasks of classic.
/// </summary>
public sealed partial class TaskschdEditorTests
{
    private const string MissingProgram = "%SystemRoot%\\System32\\bwc-no-such-program.exe";
    private static readonly string[] Replaced = ["Date", "Author", "URI", "UserId", "StartBoundary", "EndBoundary"];

    /// <summary>Failure modes A3, A3a, B5b, C15, E4a, and C6 of the engine.</summary>
    [TestMethod]
    [TestCategory("Taskschd")]
    [TestCategory("E2EOnly")]
    public void TaskschdEditor_ValuesThatABoxShowsInAnotherWayStay()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        const string Lines = "<Exec><Command>%SystemRoot%\\System32\\bwc-no-such-program.exe</Command><Arguments>-Command \"one\ntwo\"</Arguments></Exec>";
        const string Off = "<LogonTrigger><Enabled>false</Enabled><UserId>{0}</UserId></LogonTrigger>";
        using RealTasks tasks = RealTasks.Create();
        tasks.Add("Idle", RealTasks.Xml(actions: Lines, settings: "<RunOnlyIfIdle>true</RunOnlyIfIdle>"));
        tasks.Add("Short", RealTasks.Xml(string.Format(null, Off, Me), settings: "<RunOnlyIfIdle>true</RunOnlyIfIdle><IdleSettings><Duration>PT1S</Duration></IdleSettings>"));
        string idle = tasks.Get("Idle").Xml;
        string shortened = tasks.Get("Short").Xml;
        using TaskschdRun run = TaskschdRun.Open("taskschd-editor-details", tasks.RunId);
        using var driver = new EditingDriver(run.Session);
        var editor = new TaskEditorDriver(driver);
        _ = run.SelectTreeItem(tasks.Folder[1..]);

        _ = OpenProperties(run, editor, "Idle") && editor.Page(2);
        _ = run.SelectRow(0, "EditorActions");
        editor.Press("EditorEditAction");
        _ = editor.WaitFor("ActionProgramPath");
        string shown = editor.TextOf("ActionArgumentsText");
        _ = E2EResults.CaptureScreenshot("taskschd.editor.lines", run.Session);
        editor.Press("ActionOk");
        _ = editor.WaitForClosed("ActionProgramPath");
        editor.Press("EditorOk");
        bool isKept = editor.WaitForClosed("EditorOk") && (string)tasks.Get("Idle").Xml == idle;
        E2EResults.Record("taskschd.editor.lines", isKept && shown.Contains("two", StringComparison.Ordinal), $"All lines of the arguments show ('{shown.ReplaceLineEndings("|")}'), and OK changes nothing. {editor.Problems} {driver.TextOf(ProblemText)} {Difference(idle, tasks.Get("Idle").Xml)}");
        driver.CloseDialogs();

        // An idle time below the limit of the box does not block another change.
        _ = OpenProperties(run, editor, "Short");
        editor.Type("EditorTaskDescription", "a\u0001b");
        CheckProblem(driver, editor, "character", "EditorOk", "The text has a character that cannot be stored");
        editor.Type("EditorTaskDescription", "Changed");
        _ = editor.Page(1);
        _ = run.SelectRow(0, "EditorTriggers");
        editor.Press("EditorEditTrigger");
        _ = editor.WaitFor("TriggerKind");
        editor.Check("TriggerEnabled");
        editor.Press("TriggerOk");
        _ = editor.WaitForClosed("TriggerKind");
        _ = editor.Page(4);
        editor.Type("EditorTimeLimitTime", "0 minutes");
        CheckProblem(driver, editor, "limit-zero", "EditorOk", "Enter a duration that is longer than zero.");
        editor.Type("EditorTimeLimitTime", "3 days");
        editor.Press("EditorOk");
        bool isSaved = editor.WaitForClosed("EditorOk") && run.WaitForStatus("was saved");
        string message = driver.TextOf(ProblemText);
        string[] gone = [.. shortened.Split('\n').Except(((string)tasks.Get("Short").Xml).Split('\n')).Select(line => line.Trim())];
        string[] made = [.. ((string)tasks.Get("Short").Xml).Split('\n').Except(shortened.Split('\n')).Select(line => line.Trim())];
        E2EResults.Record(
            "taskschd.editor.short-idle",
            isSaved && message.Length == 0 && gone is ["<Enabled>false</Enabled>"] && made is ["<Description>Changed</Description>"],
            $"Only the two changes are saved, without a warning: '{message}'. Gone: {string.Join(" ", gone)} New: {string.Join(" ", made)} {editor.Problems}");
        driver.CloseDialogs();

        _ = OpenNew(run, editor, tasks) && editor.Page(1);
        editor.Press("EditorNewTrigger");
        _ = editor.WaitFor("TriggerKind");
        editor.Pick("TriggerKind", "At log on");
        string choice = Environment.IsPrivilegedProcess ? "SessionAnyUser" : "SessionSpecificUser";
        E2EResults.Record("taskschd.editor.logon-user", ControlTestSupport.IsSelected(driver.WaitForElement(choice)), "Without administrator rights a new trigger is for the current user.");
        E2EResults.Record("taskschd.editor.delay-default", editor.TextOf("TriggerDelayTime") == "15 minutes", $"The delay starts with '{editor.TextOf("TriggerDelayTime")}'.");
        driver.CloseDialogs();
        Finish(checkStart);
    }

    /// <summary>Failure mode D1.</summary>
    [TestMethod]
    [TestCategory("Taskschd")]
    [TestCategory("E2EOnly")]
    public void TaskschdEditor_ArgumentsInTheProgramBoxAreAskedAbout()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        const string Cmd = "%SystemRoot%\\System32\\cmd.exe";
        using RealTasks tasks = RealTasks.Create();
        using TaskschdRun run = TaskschdRun.Open("taskschd-editor-program", tasks.RunId);
        using var driver = new EditingDriver(run.Session);
        var editor = new TaskEditorDriver(driver);
        string file = Path.Combine(Directory.CreateDirectory(Path.Combine(GuiGate.Config.TempRootFor("taskschd-editor-program"), "with space")).FullName, "one program.exe");
        File.WriteAllText(file, "This is no program.");
        (string Name, string Typed, string? Answer, string Program, string Arguments)[] cases =
        [
            ("split", $"{Cmd} /c exit", "DialogPrimary", Cmd, "/c exit"),
            ("kept", $"{Cmd} /c exit", "DialogSecondary", $"\"{Cmd} /c exit\"", string.Empty),
            ("quoted", "\"C:\\No Such\\a b.exe\" /x \"y z\"", "DialogPrimary", "\"C:\\No Such\\a b.exe\"", "/x \"y z\""),
            ("extension", "C:\\No Such\\a b.exe /x y.exe", "DialogPrimary", "\"C:\\No Such\\a b.exe\"", "/x y.exe"),
            ("name", "powershell -File C:\\a.bat b", "DialogPrimary", "powershell", "-File C:\\a.bat b"),
            ("exists", file, null, $"\"{file}\"", string.Empty),
            ("exists-more", $"{file} /x", "DialogPrimary", $"\"{file}\"", "/x"),
            ("plain", "\"C:\\No Such\\a b.exe\"", null, "\"C:\\No Such\\a b.exe\"", string.Empty),
        ];
        _ = OpenNew(run, editor, tasks);
        editor.Type("EditorTaskName", "Programs");
        _ = editor.Page(2);
        foreach ((string name, string typed, string? answer, _, _) in cases)
        {
            editor.Press("EditorNewAction");
            _ = editor.WaitFor("ActionProgramPath");
            editor.Type("ActionProgramPath", typed);
            editor.Press("ActionOk");
            if (answer is not null && driver.WaitForElement(QuestionText, DialogTime) is not null)
            {
                if (name == "split")
                {
                    _ = E2EResults.CaptureScreenshot("taskschd.editor.program-question", run.Session);
                    string question = driver.TextOf(QuestionText);
                    _ = driver.Invoke("DialogTertiary") && editor.WaitForClosed(QuestionText);
                    bool isBack = editor.TextOf("ActionProgramPath") == typed && editor.TextOf("ActionArgumentsText").Length == 0;
                    E2EResults.Record("taskschd.editor.program.cancel", isBack && question.Contains(Cmd, StringComparison.Ordinal), $"Cancel changes nothing: '{editor.TextOf("ActionProgramPath")}'. '{question.ReplaceLineEndings("|")}'");
                    editor.Press("ActionOk");
                    _ = driver.WaitForElement(QuestionText, DialogTime);
                }

                _ = driver.Invoke(answer);
            }

            _ = editor.WaitForClosed("ActionProgramPath");
        }

        editor.Press("EditorOk");
        _ = editor.WaitForClosed("EditorOk") && run.WaitForStatus("was created");
        XElement[] actions = tasks.Exists("Programs") ? Elements(tasks, "Programs", "Actions") : [];
        for (int index = 0; index < cases.Length; index++)
        {
            string program = actions.ElementAtOrDefault(index)?.Element(Ns + "Command")?.Value ?? "(missing)";
            string arguments = actions.ElementAtOrDefault(index)?.Element(Ns + "Arguments")?.Value ?? string.Empty;
            E2EResults.Record($"taskschd.editor.program.{cases[index].Name}", program == cases[index].Program && arguments == cases[index].Arguments, $"'{cases[index].Typed}' became [{program}] [{arguments}]. {editor.Problems}");
        }

        driver.CloseDialogs();
        Finish(checkStart);
    }

    /// <summary>
    /// Failure modes A3, C13, D5 and D7: the limits of Windows, and parts that only Windows or old versions make.
    /// </summary>
    [TestMethod]
    [TestCategory("Taskschd")]
    [TestCategory("E2EOnly")]
    public void TaskschdEditor_LimitsAndPartsThatCannotBeEdited()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        const string Internal = "<WnfStateChangeTrigger><StateName>7508BCA3380C960C</StateName><Data>01</Data></WnfStateChangeTrigger>";
        const string Handler = "<ComHandler><ClassId>{00000000-0000-0000-0000-000000000001}</ClassId></ComHandler>";
        const string Message = "<ShowMessage><Title>Old</Title><Body>Text</Body></ShowMessage>";
        string once = "<TimeTrigger><StartBoundary>2099-01-01T08:00:00</StartBoundary></TimeTrigger>";
        using RealTasks tasks = RealTasks.Create();
        tasks.Add("Full", RealTasks.Xml(
            Internal + string.Concat(Enumerable.Repeat(once, 47)),
            Handler + string.Concat(Enumerable.Repeat(RealTasks.Missing, 31)),
            version: "1.4"));
        string before = tasks.Get("Full").Xml;
        using TaskschdRun run = TaskschdRun.Open("taskschd-editor-limits", tasks.RunId);
        using var driver = new EditingDriver(run.Session);
        var editor = new TaskEditorDriver(driver);
        _ = run.SelectTreeItem(tasks.Folder[1..]);
        _ = OpenProperties(run, editor, "Full") && editor.Page(1);
        CheckProblem(driver, editor, "too-many-triggers", "EditorNewTrigger", "A task can have at most 48 triggers.");
        _ = run.SelectRow(0, "EditorTriggers");
        CheckProblem(driver, editor, "internal-trigger", "EditorEditTrigger", "This trigger was made by Windows and cannot be edited.");
        _ = editor.Page(2);
        CheckProblem(driver, editor, "too-many-actions", "EditorNewAction", "A task can have at most 32 actions.");
        _ = run.SelectRow(0, "EditorActions");
        CheckProblem(driver, editor, "handler", "EditorEditAction", "This action cannot be edited here.");
        editor.Press("EditorOk");
        bool isKept = editor.WaitForClosed("EditorOk") && (string)tasks.Get("Full").Xml == before;
        E2EResults.Record("taskschd.editor.full-unchanged", isKept, $"OK keeps all 48 triggers and 32 actions. {driver.TextOf(ProblemText)}");
        driver.CloseDialogs();

        string source = Path.Combine(GuiGate.Config.DataRootFor("taskschd-import"), "Message.xml");
        File.WriteAllText(source, RealTasks.Xml(once, Message), System.Text.Encoding.Unicode);
        ImportFile(run, "message", source, tasks);
        string warning = driver.WaitForElement(ProblemText, DialogTime) is null ? string.Empty : driver.TextOf(ProblemText);
        _ = driver.Invoke("DialogPrimary") && editor.WaitForClosed(ProblemText);
        E2EResults.Record("taskschd.import.deprecated", warning.StartsWith("This task has an action that sends an e-mail or shows a message.", StringComparison.Ordinal), $"The window tells it at the start: '{warning}'.");
        CheckProblem(driver, editor, "deprecated", "EditorOk", "This task has an action that sends an e-mail or shows a message.");
        _ = editor.Page(2);
        _ = run.SelectRow(0, "EditorActions");
        editor.Press("EditorDeleteAction");
        AddProgram(editor);
        editor.Press("EditorOk");
        bool isSaved = editor.WaitForClosed("EditorOk") && run.WaitForStatus("was created") && tasks.Exists("Message");
        E2EResults.Record("taskschd.import.without-message", isSaved, $"Without that action the task is saved. {driver.TextOf(ProblemText)} {editor.Problems}");
        driver.CloseDialogs();
        Finish(checkStart);
    }

    /// <summary>Failure mode F5: the same steps as in classic make the same task.</summary>
    [TestMethod]
    [TestCategory("Taskschd")]
    [TestCategory("E2EOnly")]
    public void TaskschdEditor_TheTasksEqualTheOnesOfClassic()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string file = Path.Combine(GuiGate.Config.RepoRoot, "docs", "parity", "oracle", "taskschd", "classic-tasks.json");
        using JsonDocument references = JsonDocument.Parse(File.ReadAllText(file));
        using RealTasks tasks = RealTasks.Create();
        using TaskschdRun run = TaskschdRun.Open("taskschd-editor-classic", tasks.RunId);
        using var driver = new EditingDriver(run.Session);
        var editor = new TaskEditorDriver(driver);
        foreach ((string name, string choice) in new[] { ("Daily", "Daily"), ("Weekly", "Weekly"), ("One time", "OneTime"), ("When I log on", "Logon") })
        {
            _ = run.SelectTreeItem(tasks.Folder[1..]) && run.FocusTree(tasks.Folder[1..]) && run.RunCommand(ActionMenu, BasicTaskId) && editor.WaitFor("WizardTaskName");
            editor.Type("WizardTaskName", name);
            editor.Press("WizardNext");
            editor.Choose("Wizard" + choice);
            editor.Press("WizardNext");
            if (choice == "Weekly")
            {
                editor.Check("ScheduleWednesday");
            }

            if (choice != "Logon")
            {
                editor.Press("WizardNext");
            }

            editor.Press("WizardNext");
            editor.Type("ActionProgramPath", MissingProgram);
            editor.Press("WizardNext");
            editor.Press("WizardNext");
            _ = editor.WaitForClosed("WizardNext");
            CheckReference(references, tasks, driver, "wizard-" + name, name);
        }

        _ = OpenNew(run, editor, tasks);
        editor.Type("EditorTaskName", "Plain");
        AddTrigger(editor, () => { });
        _ = editor.Page(2);
        AddProgram(editor, arguments: string.Empty);
        editor.Press("EditorOk");
        _ = editor.WaitForClosed("EditorOk");
        CheckReference(references, tasks, driver, "task-by-dialog", "Plain");

        _ = OpenNew(run, editor, tasks);
        editor.Type("EditorTaskName", "WithOptions");
        editor.Check("EditorHidden");
        editor.Pick("EditorTaskVersion", "Windows 10");
        AddTrigger(editor, () =>
        {
            editor.Check("TriggerRandomDelay");
            editor.Type("TriggerRandomDelayTime", "30 minutes");
            editor.Check("TriggerRepeat");
            editor.Type("TriggerRepeatInterval", "15 minutes");
            editor.Type("TriggerRepeatDuration", "Indefinitely");
            editor.Check("TriggerLimit");
            editor.Type("TriggerLimitTime", "2 hours");
            editor.Check("TriggerExpire");
        });
        _ = editor.Page(2);
        AddProgram(editor, arguments: "/one");
        _ = editor.Page(3);
        editor.Check("EditorIdleFor");
        editor.Type("EditorIdleDuration", "5 minutes");
        editor.Type("EditorIdleWaitTime", "Do not wait");
        editor.Check("EditorIdleRestart");
        editor.Check("EditorWake");
        _ = editor.Page(4);
        editor.Check("EditorStartWhenAvailable");
        editor.Check("EditorRestart");
        editor.Type("EditorRestartInterval", "5 minutes");
        editor.Check("EditorDeleteExpired");
        editor.Type("EditorDeleteExpiredTime", "Immediately");
        editor.Pick("EditorPolicyChoice", "Stop the existing instance");
        editor.Press("EditorOk");
        _ = editor.WaitForClosed("EditorOk");
        CheckReference(references, tasks, driver, "task-with-options", "WithOptions");
        E2EResults.Record("taskschd.classic.steps", editor.Problems.Length == 0, $"Controls that were not set: '{editor.Problems}'");
        Finish(checkStart);
    }

    private static void AddTrigger(TaskEditorDriver editor, Action set)
    {
        _ = editor.Page(1);
        editor.Press("EditorNewTrigger");
        _ = editor.WaitFor("TriggerKind");
        set();
        editor.Press("TriggerOk");
        _ = editor.WaitForClosed("TriggerKind");
    }

    private static void CheckReference(JsonDocument references, RealTasks tasks, EditingDriver driver, string id, string name)
    {
        string expected = references.RootElement.GetProperty("tasks").GetProperty(id).GetString()!;
        string made = tasks.Exists(name) ? WithoutNames(tasks.Get(name).Xml) : $"(no task) {driver.TextOf(ProblemText)}";
        E2EResults.Record("taskschd.classic." + id.Replace(' ', '-'), made == expected, $"Equal to the task of classic. {Difference(expected, made)}");
        driver.CloseDialogs();
    }

    /// <summary>The same marks as in the references (WithoutNames in CaptureCommand.cs of Bwc.Oracle.Capture).</summary>
    private static string WithoutNames(string xml)
    {
        XElement root = XElement.Parse(xml);
        foreach (XElement element in root.Descendants().Where(element => Replaced.Contains(element.Name.LocalName)))
        {
            element.Value = "*";
        }

        return root.ToString().ReplaceLineEndings("\n");
    }
}
