using System.Security;
using System.Xml.Linq;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using Bwc.E2E.ImportExport;
using Bwc.TaskScheduler.Tests;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Taskschd;

/// <summary>
/// The task editor with real tasks (docs/failure-modes/taskschd-editor.md). Each expected definition is also saved by
/// Windows without the app, and both tasks must then have the same text.
/// </summary>
[TestClass]
public sealed partial class TaskschdEditorTests
{
    private const int ActionMenu = 59002;
    private const int PropertiesId = 63010;
    private const int BasicTaskId = 63016;
    private const int CreateTaskId = 63017;
    private const int ImportTaskId = 63018;
    private const string ProblemText = "TaskschdOperationErrorText";
    private const string QuestionText = "TaskschdQuestionText";
    private static readonly TimeSpan DialogTime = TimeSpan.FromSeconds(10);
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    private static readonly DateTime Start = new(2099, 1, 1, 8, 0, 0);
    private static readonly string Me = SecurityElement.Escape(Environment.UserDomainName + "\\" + Environment.UserName);

    [TestMethod]
    [TestCategory("Taskschd")]
    [TestCategory("E2EOnly")]
    public void TaskschdEditor_EveryKindOfTriggerEqualsTheDefinitionOfWindows()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        using RealTasks tasks = RealTasks.Create();
        using TaskschdRun run = TaskschdRun.Open("taskschd-editor-triggers", tasks.RunId);
        using var driver = new EditingDriver(run.Session);
        var editor = new TaskEditorDriver(driver);
        bool isOpen = OpenNew(run, editor, tasks);
        _ = E2EResults.CaptureScreenshot("taskschd.editor.general", run.Session);
        E2EResults.Record("taskschd.editor.open", isOpen && editor.TextOf("EditorTaskLocation") == tasks.Folder, "Create Task opens for the selected folder.");

        editor.Type("EditorTaskName", "Triggers");
        _ = editor.Page(1);
        (string Name, string Expected, Action Set)[] triggers = Triggers(editor);
        foreach ((string name, _, Action set) in triggers)
        {
            editor.Press("EditorNewTrigger");
            if (editor.WaitFor("TriggerKind"))
            {
                set();
                _ = E2EResults.CaptureScreenshot("taskschd.editor.trigger-" + name, run.Session);
                editor.Press("TriggerOk");
                if (!editor.WaitForClosed("TriggerKind"))
                {
                    E2EResults.Record("taskschd.editor.trigger." + name, false, $"The window does not close: '{driver.TextOf(ProblemText)}'. {editor.Problems}");
                    driver.CloseDialogs();
                    return;
                }
            }
        }

        _ = E2EResults.CaptureScreenshot("taskschd.editor.triggers", run.Session);
        _ = editor.Page(2);
        AddProgram(editor);
        _ = E2EResults.CaptureScreenshot("taskschd.editor.actions", run.Session);
        editor.Press("EditorOk");
        bool isSaved = editor.WaitForClosed("EditorOk") && run.WaitForStatus("was created");
        E2EResults.Record("taskschd.editor.created", isSaved && tasks.Exists("Triggers"), $"OK creates the task: '{driver.TextOf(ProblemText)}', '{run.StatusText()}'. {editor.Problems}");
        driver.CloseDialogs();

        tasks.Add("Expected", RealTasks.Xml(string.Concat(triggers.Select(trigger => trigger.Expected))));
        XElement[] made = tasks.Exists("Triggers") ? Elements(tasks, "Triggers", "Triggers") : [];
        XElement[] expected = Elements(tasks, "Expected", "Triggers");
        for (int index = 0; index < triggers.Length; index++)
        {
            string actual = index < made.Length ? Plain(made[index]) : "(missing)";
            E2EResults.Record($"taskschd.editor.trigger.{triggers[index].Name}", actual == Plain(expected[index]), $"Made: {actual} Expected: {Plain(expected[index])}");
        }

        // Each window shows the values of its trigger, and OK without a change writes the same values.
        string before = tasks.Get("Triggers").Xml;
        bool isShown = OpenProperties(run, editor, "Triggers") && editor.Page(1);
        for (int index = 0; index < triggers.Length; index++)
        {
            isShown &= run.SelectRow(index, "EditorTriggers");
            editor.Press("EditorEditTrigger");
            isShown &= editor.WaitFor("TriggerKind");
            editor.Press("TriggerOk");
            isShown &= editor.WaitForClosed("TriggerKind");
        }

        editor.Press("EditorOk");
        isShown &= editor.WaitForClosed("EditorOk");
        string after = tasks.Get("Triggers").Xml;
        E2EResults.Record("taskschd.editor.triggers-unchanged", isShown && after == before, $"Edit and OK change nothing. {editor.Problems} {driver.TextOf(ProblemText)} {Difference(before, after)}");
        driver.CloseDialogs();
        Finish(checkStart);
    }

    [TestMethod]
    [TestCategory("Taskschd")]
    [TestCategory("E2EOnly")]
    public void TaskschdEditor_OptionsAreSavedAndWrongInputIsRefused()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        using RealTasks tasks = RealTasks.Create();
        using TaskschdRun run = TaskschdRun.Open("taskschd-editor-options", tasks.RunId);
        using var driver = new EditingDriver(run.Session);
        var editor = new TaskEditorDriver(driver);
        _ = OpenNew(run, editor, tasks);

        CheckProblem(driver, editor, "no-name", "EditorOk", "Enter a name for the task.");
        editor.Type("EditorTaskName", "a/b");
        CheckProblem(driver, editor, "bad-name", "EditorOk", "A name cannot have these characters");
        editor.Type("EditorTaskName", "Options");
        editor.Type("EditorTaskDescription", "First line & more");
        editor.Check("EditorHidden");
        CheckProblem(driver, editor, "no-action", "EditorOk", "The task has no action.");
        CheckActionsAndOrder(run, driver, editor);

        _ = editor.Page(3);
        editor.Check("EditorIdleFor");
        editor.Type("EditorIdleDuration", "soon");
        CheckProblem(driver, editor, "bad-duration", "EditorOk", "This is not a duration: \"soon\".");
        editor.Type("EditorIdleDuration", "20 minutes");
        editor.Type("EditorIdleWaitTime", "2 hours");
        editor.Check("EditorIdleRestart");
        editor.Check("EditorMainsPower", false);
        editor.Check("EditorWake");
        editor.Check("EditorNetwork");
        _ = E2EResults.CaptureScreenshot("taskschd.editor.conditions", run.Session);

        _ = editor.Page(4);
        editor.Check("EditorDemandStart", false);
        editor.Check("EditorStartWhenAvailable");
        editor.Check("EditorRestart");
        editor.Type("EditorRestartInterval", "10 seconds");
        CheckProblem(driver, editor, "restart-short", "EditorOk", "Enter a duration of at least 1 minute.");
        editor.Type("EditorRestartInterval", "5 minutes");
        editor.Type("EditorRestartNumber", "0");
        CheckProblem(driver, editor, "restart-count", "EditorOk", "Enter a number of attempts from 1 to 999.");
        editor.Type("EditorRestartNumber", "7");
        editor.Type("EditorTimeLimitTime", "4 hours");
        editor.Check("EditorHardTerminate", false);
        editor.Pick("EditorPolicyChoice", "Queue a new instance");
        editor.Check("EditorDeleteExpired");
        CheckProblem(driver, editor, "delete-without-end", "EditorOk", "A task can be deleted after it expires only when it expires.");
        _ = E2EResults.CaptureScreenshot("taskschd.editor.settings", run.Session);

        _ = editor.Page(1);
        editor.Press("EditorNewTrigger");
        _ = editor.WaitFor("TriggerKind");
        editor.Moment("ScheduleStart", Start);
        editor.Check("TriggerExpire");
        editor.Moment("TriggerExpire", Start.AddDays(-1));
        CheckProblem(driver, editor, "end-before-start", "TriggerOk", "The trigger expires before it starts.");
        editor.Moment("TriggerExpire", Start.AddDays(1));
        editor.Press("TriggerOk");
        _ = editor.WaitForClosed("TriggerKind");
        editor.Press("EditorOk");
        bool isSaved = editor.WaitForClosed("EditorOk") && run.WaitForStatus("was created");
        E2EResults.Record("taskschd.editor.options-created", isSaved, $"OK creates the task: '{driver.TextOf(ProblemText)}', '{run.StatusText()}'. {editor.Problems}");
        driver.CloseDialogs();

        const string Settings = "<MultipleInstancesPolicy>Queue</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>"
            + "<StopIfGoingOnBatteries>true</StopIfGoingOnBatteries><AllowHardTerminate>false</AllowHardTerminate><StartWhenAvailable>true</StartWhenAvailable>"
            + "<RunOnlyIfNetworkAvailable>true</RunOnlyIfNetworkAvailable><IdleSettings><Duration>PT20M</Duration><WaitTimeout>PT2H</WaitTimeout><StopOnIdleEnd>true</StopOnIdleEnd><RestartOnIdle>true</RestartOnIdle></IdleSettings>"
            + "<AllowStartOnDemand>false</AllowStartOnDemand><Enabled>true</Enabled><Hidden>true</Hidden><RunOnlyIfIdle>true</RunOnlyIfIdle><WakeToRun>true</WakeToRun>"
            + "<ExecutionTimeLimit>PT4H</ExecutionTimeLimit><DeleteExpiredTaskAfter>P30D</DeleteExpiredTaskAfter><Priority>7</Priority><RestartOnFailure><Interval>PT5M</Interval><Count>7</Count></RestartOnFailure>";
        tasks.Add("Expected", RealTasks.Xml($"<TimeTrigger><StartBoundary>2099-01-01T08:00:00</StartBoundary><EndBoundary>2099-01-02T08:00:00</EndBoundary><Enabled>true</Enabled></TimeTrigger>", settings: Settings));
        string[] made = tasks.Exists("Options") ? SortedText(Elements(tasks, "Options", "Settings")) : [];
        string[] expected = SortedText(Elements(tasks, "Expected", "Settings"));
        E2EResults.Record("taskschd.editor.options", made.SequenceEqual(expected), $"Made: {string.Join(" ", made.Except(expected))} Expected: {string.Join(" ", expected.Except(made))}");
        string[] info = tasks.Exists("Options") ? SortedText(Elements(tasks, "Options", "RegistrationInfo")) : [];
        E2EResults.Record("taskschd.editor.info", info.Contains("<Description>First line &amp; more</Description>") && info.Any(item => item == $"<Author>{Me}</Author>"), string.Join(" ", info));
        Finish(checkStart);
    }

    /// <summary>
    /// Another program, for example a voice control, sets the text of a box with a list that has the focus. The text must
    /// stay when the focus leaves, once and again (failure mode A3c).
    /// </summary>
    [TestMethod]
    [TestCategory("Taskschd")]
    [TestCategory("E2EOnly")]
    public void TaskschdEditor_TextFromAnotherProgramStaysInABoxWithAList()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        using RealTasks tasks = RealTasks.Create();
        using TaskschdRun run = TaskschdRun.Open("taskschd-editor-text", tasks.RunId);
        using var driver = new EditingDriver(run.Session);
        var editor = new TaskEditorDriver(driver);
        _ = OpenNew(run, editor, tasks);
        editor.Type("EditorTaskName", "Text");
        _ = editor.Page(2);
        AddProgram(editor);
        _ = editor.Page(3);
        editor.Check("EditorIdleFor");

        // The fault is in the first visit of a box, so each case has its own box, and Tab does not go to one of the others.
        // Two texts are in the list and two are not.
        CheckTextStays(driver, editor, "EditorIdleWaitTime", "2 hours");
        CheckTextStays(driver, editor, "EditorIdleDuration", "7 minutes", next: "EditorWake");
        _ = editor.Page(4);
        editor.Check("EditorRestart");
        CheckTextStays(driver, editor, "EditorRestartInterval", "9 minutes");
        CheckTextStays(driver, editor, "EditorTimeLimitTime", "4 hours", next: "EditorHardTerminate");

        Visit(driver, editor, "EditorRestartInterval", "11 minutes");
        editor.Pick("EditorRestartInterval", "30 minutes");
        Visit(driver, editor, "EditorRestartInterval");
        E2EResults.Record("taskschd.editor.text-choice", editor.TextOf("EditorRestartInterval") == "30 minutes", $"A choice from the list replaces the text: '{editor.TextOf("EditorRestartInterval")}'. {editor.Problems}");
        editor.Press("EditorOk");
        bool isSaved = editor.WaitForClosed("EditorOk") && run.WaitForStatus("was created");
        driver.CloseDialogs();
        string settings = isSaved ? string.Join(" ", Elements(tasks, "Text", "Settings").Select(Plain)) : driver.TextOf(ProblemText);
        bool isRight = new[] { "<Duration>PT7M<", "<WaitTimeout>PT2H<", "<ExecutionTimeLimit>PT4H<", "<Interval>PT30M<" }.All(part => settings.Contains(part, StringComparison.Ordinal));
        E2EResults.Record("taskschd.editor.text-saved", isRight, $"The task has the texts of the boxes: {settings} {editor.Problems}");
        Finish(checkStart);
    }

    [TestMethod]
    [TestCategory("Taskschd")]
    [TestCategory("E2EOnly")]
    public void TaskschdEditor_ChangesOnlyWhatTheUserChangesAndSeesOtherPrograms()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        const string Odd = "<TimeTrigger id=\"mine\"><StartBoundary>2099-01-01T08:00:07</StartBoundary><ExecutionTimeLimit>PT61M</ExecutionTimeLimit><Enabled>true</Enabled></TimeTrigger>";
        const string Handler = "<ComHandler><ClassId>{00000000-0000-0000-0000-000000000001}</ClassId><Data>x</Data></ComHandler>";
        using RealTasks tasks = RealTasks.Create();
        tasks.Add("Odd", RealTasks.Xml(Odd, RealTasks.Missing + Handler, "<Priority>5</Priority><IdleSettings><Duration>PT11M</Duration></IdleSettings>", version: "1.3"));
        string before = tasks.Get("Odd").Xml;
        using TaskschdRun run = TaskschdRun.Open("taskschd-editor-edit", tasks.RunId);
        using var driver = new EditingDriver(run.Session);
        var editor = new TaskEditorDriver(driver);
        _ = run.SelectTreeItem(tasks.Folder[1..]);

        bool isOpen = OpenProperties(run, editor, "Odd");
        bool isSame = isOpen;
        for (int page = 0; page < 6; page++)
        {
            isSame &= editor.Page(page);
        }

        _ = E2EResults.CaptureScreenshot("taskschd.editor.history", run.Session);
        editor.Press("EditorOk");
        isSame &= editor.WaitForClosed("EditorOk") && (string)tasks.Get("Odd").Xml == before;
        E2EResults.Record("taskschd.editor.unchanged", isSame, $"All pages and OK change nothing. {editor.Problems}");

        // One edit of the trigger keeps its id, its seconds and its unusual time limit.
        _ = OpenProperties(run, editor, "Odd") && editor.Page(1);
        _ = run.SelectRow("One time", "EditorTriggers");
        editor.Press("EditorEditTrigger");
        _ = editor.WaitFor("TriggerKind");
        editor.Check("TriggerEnabled", false);
        editor.Press("TriggerOk");
        _ = editor.WaitForClosed("TriggerKind");
        editor.Press("EditorOk");
        _ = editor.WaitForClosed("EditorOk") && run.WaitForStatus("was saved");
        // Windows does not write a state that is on, so the change is one new line.
        string edited = tasks.Get("Odd").Xml;
        bool isOneLine = edited.Split('\n').Where(line => line.Trim() != "<Enabled>false</Enabled>").SequenceEqual(before.Split('\n')) && edited != before;
        E2EResults.Record("taskschd.editor.one-edit", isOneLine, $"Only the state of the trigger is new. {editor.Problems} {driver.TextOf(ProblemText)} {Difference(before, edited)}");

        // Another program changes the task while the window is open.
        _ = OpenProperties(run, editor, "Odd");
        editor.Type("EditorTaskDescription", "Mine");
        tasks.Add("Odd", RealTasks.Xml(Odd, info: "<Description>Theirs</Description>"));
        editor.Press("EditorOk");
        string question = driver.WaitForElement(QuestionText, DialogTime) is null ? string.Empty : driver.TextOf(QuestionText);
        bool isKept = question.Contains("Another program changed the task", StringComparison.Ordinal) && driver.Invoke("DialogSecondary") && editor.WaitForClosed(QuestionText)
            && editor.TextOf("EditorTaskDescription") == "Mine";
        E2EResults.Record("taskschd.editor.conflict-no", isKept, $"'{question}' No keeps the window with the input: '{editor.TextOf("EditorTaskDescription")}'.");
        editor.Press("EditorOk");
        bool isLoaded = driver.WaitForElement(QuestionText, DialogTime) is not null && driver.Invoke("DialogPrimary") && editor.WaitForClosed(QuestionText)
            && ControlTestSupport.WaitUntil(() => editor.TextOf("EditorTaskDescription") == "Theirs", DialogTime);
        E2EResults.Record("taskschd.editor.conflict-yes", isLoaded, $"Yes loads the current version: '{editor.TextOf("EditorTaskDescription")}'.");
        editor.Type("EditorTaskDescription", "Mine again");
        editor.Press("EditorOk");
        bool isSaved = editor.WaitForClosed("EditorOk") && ((string)tasks.Get("Odd").Xml).Contains("<Description>Mine again</Description>", StringComparison.Ordinal);
        E2EResults.Record("taskschd.editor.conflict-saved", isSaved, $"After that the change can be saved. {driver.TextOf(ProblemText)}");

        _ = OpenProperties(run, editor, "Odd");
        tasks.Delete("Odd");
        editor.Type("EditorTaskDescription", "Late");
        editor.Press("EditorOk");
        _ = driver.WaitForElement(ProblemText, DialogTime);
        E2EResults.Record("taskschd.editor.gone", driver.TextOf(ProblemText).Contains("does not exist any more", StringComparison.Ordinal), driver.TextOf(ProblemText));
        driver.CloseDialogs();
        Finish(checkStart);
    }

    [TestMethod]
    [TestCategory("Taskschd")]
    [TestCategory("E2EOnly")]
    public void TaskschdEditor_WizardAndImportMakeTasks()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        using RealTasks tasks = RealTasks.Create();
        using TaskschdRun run = TaskschdRun.Open("taskschd-editor-wizard", tasks.RunId);
        using var driver = new EditingDriver(run.Session);
        var editor = new TaskEditorDriver(driver);
        _ = run.SelectTreeItem(tasks.Folder[1..]);

        bool isOpen = run.FocusTree(tasks.Folder[1..]) && run.RunCommand(ActionMenu, BasicTaskId) && editor.WaitFor("WizardTaskName");
        CheckProblem(driver, editor, "wizard-no-name", "WizardNext", "Enter a name for the task.");
        editor.Type("WizardTaskName", "Basic");
        editor.Type("WizardTaskDescription", "Made by the wizard");
        _ = E2EResults.CaptureScreenshot("taskschd.wizard.general", run.Session);
        editor.Press("WizardNext");
        editor.Choose("WizardWeekly");
        E2EResults.Record("taskschd.wizard.steps", editor.TextOf("WizardStep2").Trim() == "Weekly", $"The list of steps follows the choice: '{editor.TextOf("WizardStep2")}'.");
        _ = E2EResults.CaptureScreenshot("taskschd.wizard.trigger", run.Session);
        editor.Press("WizardNext");
        editor.Moment("ScheduleStart", Start);
        CheckProblem(driver, editor, "wizard-no-day", "WizardNext", "Choose at least one day of the week.");
        editor.Check("ScheduleWednesday");
        _ = E2EResults.CaptureScreenshot("taskschd.wizard.weekly", run.Session);
        editor.Press("WizardNext");
        editor.Press("WizardNext");
        CheckProblem(driver, editor, "wizard-no-program", "WizardNext", "Enter a program or script.");
        editor.Type("ActionProgramPath", "%SystemRoot%\\System32\\bwc-no-such-program.exe");
        editor.Type("ActionArgumentsText", "a");
        editor.Press("WizardBack");
        editor.Press("WizardBack");
        bool isInputKept = driver.WaitForElement("ScheduleWednesday", DialogTime) is not null;
        editor.Press("WizardNext");
        editor.Press("WizardNext");
        isInputKept &= editor.TextOf("ActionArgumentsText") == "a";
        editor.Press("WizardNext");
        string summary = editor.TextOf("WizardSummaryTrigger");
        _ = E2EResults.CaptureScreenshot("taskschd.wizard.final", run.Session);
        E2EResults.Record("taskschd.wizard.summary", isOpen && isInputKept && summary.Contains("Wednesday", StringComparison.Ordinal), $"Back keeps the input, and the summary shows the trigger: '{summary}'. {editor.Problems}");
        editor.Check("WizardOpenProperties");
        editor.Press("WizardNext");
        bool isSheet = editor.WaitFor("EditorOk") && editor.TextOf("EditorTaskName") == "Basic";
        E2EResults.Record("taskschd.wizard.properties", isSheet, $"The properties of the new task open. '{driver.TextOf(ProblemText)}'");
        driver.CloseDialogs();
        string text = RealTasks.Xml("<CalendarTrigger><StartBoundary>2099-01-01T08:00:00</StartBoundary><Enabled>true</Enabled><ScheduleByWeek><WeeksInterval>1</WeeksInterval><DaysOfWeek><Wednesday /></DaysOfWeek></ScheduleByWeek></CalendarTrigger>");
        tasks.Add("Expected", text);
        string made = tasks.Exists("Basic") ? string.Concat(Elements(tasks, "Basic", "Triggers").Concat(Elements(tasks, "Basic", "Actions")).Select(Plain)) : string.Empty;
        string expected = string.Concat(Elements(tasks, "Expected", "Triggers").Concat(Elements(tasks, "Expected", "Actions")).Select(Plain));
        E2EResults.Record("taskschd.wizard.result", made == expected, $"Made: {made} Expected: {expected}");

        CheckImport(run, driver, editor, tasks, text);
        Finish(checkStart);
    }

    /// <summary>
    /// The rest of the account options needs administrator rights (inventory API-002). Here Windows or the policy of the test
    /// build refuses them, and the window must keep the input.
    /// </summary>
    [TestMethod]
    [TestCategory("Taskschd")]
    [TestCategory("E2EOnly")]
    public void TaskschdEditor_AccountsAndPasswordsAreRefusedWithoutALoss()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        const string Secret = "not-a-real-password-7431";
        using RealTasks tasks = RealTasks.Create();
        tasks.Add("Used", RealTasks.Xml());
        using TaskschdRun run = TaskschdRun.Open("taskschd-editor-accounts", tasks.RunId, ("BWC_E2E_TASKSCHD_ACCOUNT", "SYSTEM"));
        using var driver = new EditingDriver(run.Session);
        var editor = new TaskEditorDriver(driver);
        _ = OpenNew(run, editor, tasks);
        editor.Type("EditorTaskName", "used");
        _ = editor.Page(2);
        AddProgram(editor);
        CheckProblem(driver, editor, "name-exists", "EditorOk", "The task could not be created. The name is used already.");
        _ = editor.Page(0);
        editor.Type("EditorTaskName", "Accounts");

        editor.Choose("EditorAnyLogon");
        editor.Press("EditorOk");
        _ = editor.WaitFor("PasswordInput");
        string user = editor.TextOf("PasswordUserText");
        _ = E2EResults.CaptureScreenshot("taskschd.editor.password", run.Session);
        editor.Press("PasswordCancel");
        bool isBack = editor.WaitForClosed("PasswordInput") && driver.WaitForElement("EditorOk") is not null && !tasks.Exists("Accounts");
        E2EResults.Record("taskschd.editor.password-cancel", isBack && user.Equals(Environment.UserDomainName + "\\" + Environment.UserName, StringComparison.OrdinalIgnoreCase), $"Cancel saves nothing. User: '{user}'.");
        editor.Press("EditorOk");
        _ = editor.WaitFor("PasswordInput");
        editor.TypeSecret("PasswordInput", Secret);
        CheckProblem(driver, editor, "password-refused", "PasswordOk", "The task could not be created.", stays: "EditorOk");
        string logs = string.Concat(Directory.EnumerateFiles(GuiGate.Config.DataRootFor("taskschd-editor-accounts"), "*", SearchOption.AllDirectories).Select(ReadShared));
        E2EResults.Record("taskschd.editor.password-secret", logs.Length > 0 && !logs.Contains(Secret, StringComparison.Ordinal), $"The password is in no file of the app ({logs.Length} characters).");

        editor.Check("EditorNoPassword");
        CheckProblem(driver, editor, "s4u-refused", "EditorOk", "The task could not be created. ");
        editor.Choose("EditorLoggedOn");
        editor.Press("EditorChangeAccount");
        bool isSystem = ControlTestSupport.WaitUntil(() => editor.TextOf("EditorAccount").EndsWith("SYSTEM", StringComparison.Ordinal), DialogTime);
        bool isFixed = driver.WaitForElement("EditorLoggedOn")?.IsEnabled == false && driver.WaitForElement("EditorAnyLogon")?.IsEnabled == false;
        E2EResults.Record("taskschd.editor.system", isSystem && isFixed, $"SYSTEM has no choice for the log on: '{editor.TextOf("EditorAccount")}'.");
        _ = E2EResults.CaptureScreenshot("taskschd.editor.system-account", run.Session);
        CheckProblem(driver, editor, "system-refused", "EditorOk", "The task could not be created. ");
        E2EResults.Record("taskschd.editor.accounts-kept", editor.TextOf("EditorTaskName") == "Accounts" && !tasks.Exists("Accounts"), $"The input is still there. {editor.Problems}");
        driver.CloseDialogs();
        Finish(checkStart);
    }

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static void CheckImport(TaskschdRun run, EditingDriver driver, TaskEditorDriver editor, RealTasks tasks, string text)
    {
        // The file is not in the form that Windows stores, for example with the state of a trigger that is on.
        string source = Path.Combine(GuiGate.Config.DataRootFor("taskschd-import"), "Imported.xml");
        File.WriteAllText(source, text, System.Text.Encoding.Unicode);
        ImportFile(run, "dialog", source, tasks);
        bool isFilled = editor.WaitFor("EditorTaskName") && editor.TextOf("EditorTaskName") == "Imported";
        E2EResults.Record("taskschd.import.filled", isFilled, "Create Task opens with the name of the file.");
        editor.Press("EditorOk");
        bool isSaved = editor.WaitForClosed("EditorOk") && run.WaitForStatus("was created") && tasks.Exists("Imported");
        string made = isSaved ? string.Concat(new[] { "Triggers", "Settings", "Principals", "Actions" }.SelectMany(part => Elements(tasks, "Imported", part)).Select(Plain)) : driver.TextOf(ProblemText);
        string expected = string.Concat(new[] { "Triggers", "Settings", "Principals", "Actions" }.SelectMany(part => Elements(tasks, "Expected", part)).Select(Plain));
        E2EResults.Record("taskschd.import.result", made == expected, $"Made: {made} Expected: {expected}");
        driver.CloseDialogs();
    }

    private static void ImportFile(TaskschdRun run, string id, string source, RealTasks tasks)
    {
        _ = run.FocusTree(tasks.Folder[1..]) && run.RunCommand(ActionMenu, ImportTaskId);
        using var pickers = new SystemFileDialogDriver(run.Session);
        string notes = string.Empty;
        IntPtr dialog = pickers.WaitForDialog(DialogTime);
        bool isAccepted = dialog != IntPtr.Zero && pickers.TrySetFileName(dialog, source, out notes) && pickers.TryAccept(dialog, "Open", out notes);
        if (!isAccepted && dialog != IntPtr.Zero)
        {
            _ = pickers.TryCancel(dialog);
        }

        E2EResults.Record("taskschd.import." + id, isAccepted, notes);
    }

    private static bool OpenNew(TaskschdRun run, TaskEditorDriver editor, RealTasks tasks) =>
        run.SelectTreeItem(tasks.Folder[1..]) && run.FocusTree(tasks.Folder[1..]) && run.RunCommand(ActionMenu, CreateTaskId) && editor.WaitFor("EditorTaskName");

    private static bool OpenProperties(TaskschdRun run, TaskEditorDriver editor, string name) =>
        ControlTestSupport.WaitUntil(() => run.RowNames().Contains(name), DialogTime) && run.FocusRow(name) && run.RunCommand(ActionMenu, PropertiesId) && editor.WaitFor("EditorOk");

    /// <summary>Presses a button and expects one message. It closes the message, and the window must still be there.</summary>
    private static void CheckProblem(EditingDriver driver, TaskEditorDriver editor, string id, string button, string expected, string? stays = null)
    {
        editor.Press(button);
        string text = driver.WaitForElement(ProblemText, DialogTime) is null ? "(no message)" : driver.TextOf(ProblemText);
        bool isClosed = driver.Invoke("DialogPrimary") && editor.WaitForClosed(ProblemText);
        E2EResults.Record("taskschd.editor.problem." + id, isClosed && text.StartsWith(expected, StringComparison.Ordinal) && driver.WaitForElement(stays ?? button) is not null, $"'{text}', focus on '{driver.FocusedAutomationId()}'");
    }

    private static void CheckActionsAndOrder(TaskschdRun run, EditingDriver driver, TaskEditorDriver editor)
    {
        AddProgram(editor);
        editor.Press("EditorNewAction");
        _ = editor.WaitFor("ActionProgramPath");
        CheckProblem(driver, editor, "no-program", "ActionOk", "Enter a program or script.");
        editor.Type("ActionProgramPath", "second.exe");
        editor.Type("ActionStartInText", "\"C:\\Windows\"");
        CheckProblem(driver, editor, "quoted-folder", "ActionOk", "The folder in \"Start in\"");
        editor.Type("ActionStartInText", "C:\\Windows");
        _ = E2EResults.CaptureScreenshot("taskschd.editor.action", run.Session);
        editor.Press("ActionOk");
        _ = editor.WaitForClosed("ActionProgramPath");
        bool isLast = driver.WaitForElement("EditorMoveDown")?.IsEnabled == false;
        editor.Press("EditorMoveUp");
        bool isMoved = ControlTestSupport.WaitUntil(() => driver.WaitForElement("EditorMoveUp")?.IsEnabled == false, TimeSpan.FromSeconds(3));
        editor.Press("EditorDeleteAction");
        E2EResults.Record("taskschd.editor.action-order", isLast && isMoved, "A new action is the last one, and Move up makes it the first.");
    }

    private static string[] SortedText(XElement[] elements) => [.. elements.Select(Plain).Order(StringComparer.Ordinal)];

    private static (string Name, string Expected, Action Set)[] Triggers(TaskEditorDriver editor)
    {
        const string From = "<StartBoundary>2099-01-01T08:00:00</StartBoundary>";
        const string On = "<Enabled>true</Enabled>";
        string user = $"<UserId>{Me}</UserId>";
        return
        [
            ("one-time", $"<TimeTrigger>{From}{On}<RandomDelay>PT1H</RandomDelay></TimeTrigger>", () =>
            {
                editor.Moment("ScheduleStart", Start);
                editor.Check("TriggerRandomDelay");
            }),
            ("daily", "<CalendarTrigger><Repetition><Interval>PT15M</Interval><Duration>PT12H</Duration><StopAtDurationEnd>true</StopAtDurationEnd></Repetition>"
                + $"{From}<EndBoundary>2099-12-31T20:15:30</EndBoundary><ExecutionTimeLimit>PT1H30M</ExecutionTimeLimit>{On}<ScheduleByDay><DaysInterval>3</DaysInterval></ScheduleByDay></CalendarTrigger>", () =>
            {
                editor.Choose("ScheduleDaily");
                editor.Moment("ScheduleStart", Start);
                editor.Type("ScheduleDaysInterval", "3");
                editor.Check("TriggerRepeat");
                editor.Type("TriggerRepeatInterval", "15 minutes");
                editor.Type("TriggerRepeatDuration", "12 hours");
                editor.Check("TriggerStopAtEnd");
                editor.Check("TriggerLimit");
                editor.Type("TriggerLimitTime", "1 hour 30 min");
                editor.Check("TriggerExpire");
                editor.Moment("TriggerExpire", new DateTime(2099, 12, 31, 20, 15, 30));
            }),
            ("weekly", $"<CalendarTrigger>{From}{On}<ScheduleByWeek><WeeksInterval>2</WeeksInterval><DaysOfWeek><Monday /><Friday /></DaysOfWeek></ScheduleByWeek></CalendarTrigger>", () =>
            {
                editor.Choose("ScheduleWeekly");
                editor.Moment("ScheduleStart", Start);
                editor.Type("ScheduleWeeksInterval", "2");
                editor.Check("ScheduleMonday");
                editor.Check("ScheduleFriday");
            }),
            ("monthly", $"<CalendarTrigger>{From}{On}<ScheduleByMonth><Months><January /><July /></Months><DaysOfMonth><Day>1</Day><Day>15</Day><Day>Last</Day></DaysOfMonth></ScheduleByMonth></CalendarTrigger>", () =>
            {
                editor.Choose("ScheduleMonthly");
                editor.Moment("ScheduleStart", Start);
                editor.CheckItems("ScheduleMonthList", 0, 6);
                editor.CheckItems("ScheduleDayList", 0, 14, 31);
            }),
            ("monthly-weekday", $"<CalendarTrigger>{From}{On}<ScheduleByMonthDayOfWeek><Weeks><Week>1</Week><Week>Last</Week></Weeks><DaysOfWeek><Tuesday /></DaysOfWeek><Months><March /></Months></ScheduleByMonthDayOfWeek></CalendarTrigger>", () =>
            {
                editor.Choose("ScheduleMonthly");
                editor.Moment("ScheduleStart", Start);
                editor.CheckItems("ScheduleMonthList", 2);
                editor.CheckItems("ScheduleWeekList", 0, 4);
                editor.CheckItems("ScheduleWeekdayList", 2);
            }),
            ("logon", $"<LogonTrigger><Enabled>false</Enabled>{user}<Delay>PT30S</Delay></LogonTrigger>", () =>
            {
                editor.Pick("TriggerKind", "At log on");
                editor.Choose("SessionSpecificUser");
                editor.Check("TriggerDelay");
                editor.Type("TriggerDelayTime", "30 seconds");
                editor.Check("TriggerEnabled", false);
            }),
            ("idle", $"<IdleTrigger>{On}</IdleTrigger>", () => editor.Pick("TriggerKind", "On idle")),
            ("event", $"<EventTrigger>{On}<Subscription>{SecurityElement.Escape("<QueryList><Query Id=\"0\" Path=\"System\"><Select Path=\"System\">*[System[Provider[@Name='Microsoft-Windows-Kernel-General'] and EventID=12]]</Select></Query></QueryList>")}</Subscription></EventTrigger>", () =>
            {
                editor.Pick("TriggerKind", "On an event");
                editor.Type("EventLogName", "System");
                editor.Type("EventSourceName", "Microsoft-Windows-Kernel-General");
                editor.Type("EventNumber", "12");
            }),
            ("event-custom", $"<EventTrigger>{On}<Subscription>{SecurityElement.Escape("<QueryList><Query Id=\"0\" Path=\"System\"><Select Path=\"System\">*[System[(Level=1 or Level=2)]]</Select></Query></QueryList>")}</Subscription></EventTrigger>", () =>
            {
                editor.Pick("TriggerKind", "On an event");
                editor.Choose("EventCustom");
                editor.Type("EventQueryText", "<QueryList><Query Id=\"0\" Path=\"System\"><Select Path=\"System\">*[System[(Level=1 or Level=2)]]</Select></Query></QueryList>");
            }),
            ("registration", $"<RegistrationTrigger>{From}<Enabled>false</Enabled></RegistrationTrigger>", () =>
            {
                editor.Pick("TriggerKind", "At task creation/modification");
                editor.Check("TriggerActivate");
                editor.Moment("TriggerActivate", Start);
                editor.Check("TriggerEnabled", false);
            }),
            ("connect", $"<SessionStateChangeTrigger>{On}<StateChange>RemoteConnect</StateChange>{user}</SessionStateChangeTrigger>", () =>
            {
                editor.Pick("TriggerKind", "On connection to user session");
                editor.Choose("ConnectSpecificUser");
            }),
            ("disconnect", $"<SessionStateChangeTrigger>{On}<StateChange>ConsoleDisconnect</StateChange>{user}</SessionStateChangeTrigger>", () =>
            {
                editor.Pick("TriggerKind", "On disconnect from user session");
                editor.Choose("DisconnectSpecificUser");
                editor.Choose("DisconnectLocalDisconnect");
            }),
            ("lock", $"<SessionStateChangeTrigger>{On}<StateChange>SessionLock</StateChange>{user}</SessionStateChangeTrigger>", () =>
            {
                editor.Pick("TriggerKind", "On workstation lock");
                editor.Choose("SessionSpecificUser");
            }),
            ("unlock", $"<SessionStateChangeTrigger>{On}<StateChange>SessionUnlock</StateChange>{user}</SessionStateChangeTrigger>", () =>
            {
                editor.Pick("TriggerKind", "On workstation unlock");
                editor.Choose("SessionSpecificUser");
            }),
        ];
    }

    private static void CheckTextStays(EditingDriver driver, TaskEditorDriver editor, string id, string text, string? next = null)
    {
        Visit(driver, editor, id, text, next);
        string first = editor.TextOf(id);
        Visit(driver, editor, id, next: next);
        string second = editor.TextOf(id);
        E2EResults.Record($"taskschd.editor.text-stays.{id}", first == text && second == text, $"'{text}' after the focus left: '{first}', after one more visit: '{second}'. {editor.Problems}");
    }

    /// <summary>
    /// Gives a box the focus, sets its text as another program does, and leaves with Tab or to the next control. The pauses
    /// let the combo box handle each step before the next one, because its fault needs the focus to be there before the text.
    /// </summary>
    private static void Visit(EditingDriver driver, TaskEditorDriver editor, string id, string? text = null, string? next = null)
    {
        const string InnerBox = "EditableText";
        TimeSpan pause = TimeSpan.FromMilliseconds(250);
        driver.WaitForElement(id)?.FindFirstDescendant(cf => cf.ByAutomationId(InnerBox))?.Focus();
        bool isInside = ControlTestSupport.WaitUntil(() => driver.FocusedAutomationId() == InnerBox, DialogTime);
        Thread.Sleep(pause);
        if (text is not null)
        {
            editor.Type(id, text);
            Thread.Sleep(pause);
        }

        if (next is null)
        {
            _ = editor.Key(id, FlaUI.Core.WindowsAPI.VirtualKeyShort.TAB);
        }
        else
        {
            driver.WaitForElement(next)?.Focus();
        }

        bool isOutside = ControlTestSupport.WaitUntil(() => driver.FocusedAutomationId() != InnerBox, DialogTime);
        Thread.Sleep(pause);
        E2EResults.Note("taskschd.editor.visit", $"{id} '{text}': focus came {isInside}, focus left {isOutside}");
    }

    private static void AddProgram(TaskEditorDriver editor, string arguments = "a")
    {
        editor.Press("EditorNewAction");
        if (editor.WaitFor("ActionProgramPath"))
        {
            editor.Type("ActionProgramPath", MissingProgram);
            editor.Type("ActionArgumentsText", arguments);
            editor.Press("ActionOk");
            _ = editor.WaitForClosed("ActionProgramPath");
        }
    }

    /// <summary>The elements of one part of a task, in the text that Windows returns.</summary>
    private static XElement[] Elements(RealTasks tasks, string name, string part) =>
        [.. XElement.Parse((string)tasks.Get(name).Xml).Element(Ns + part)?.Elements() ?? []];

    private static string Difference(string before, string after) =>
        $"Gone: {string.Join(" ", before.Split('\n').Except(after.Split('\n')))} New: {string.Join(" ", after.Split('\n').Except(before.Split('\n')))}";

    private static string Plain(XElement element) =>
        element.ToString(SaveOptions.DisableFormatting).Replace($" xmlns=\"{Ns}\"", string.Empty, StringComparison.Ordinal);

    private static void Finish(int checkStart)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
    }
}
