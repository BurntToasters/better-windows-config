using System.Xml.Linq;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using Bwc.E2E.Installer;
using Bwc.TaskScheduler.Tests;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Taskschd;

/// <summary>The options that need administrator rights (docs/failure-modes/taskschd-elevated.md).</summary>
public sealed partial class TaskschdEditorTests
{
    private const int LogonS4U = 2;
    private const int LogonServiceAccount = 5;
    private static readonly string[] ComparedParts = ["Triggers", "Principals", "Actions"];

    [TestMethod]
    [TestCategory("Taskschd")]
    [TestCategory("Elevated")]
    [TestCategory("E2EOnly")]
    public void TaskschdElevated_OptionsOfAdministratorsAreSaved()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        if (!MachineNative.IsCurrentProcessElevated())
        {
            Assert.Inconclusive(TaskschdElevatedTests.NotElevated);
        }

        int checkStart = E2EResults.CheckCount;
        using RealTasks tasks = RealTasks.Create();
        using TaskschdRun run = TaskschdRun.Open("taskschd-elevated", tasks.RunId, ("BWC_E2E_TASKSCHD_ACCOUNT", "SYSTEM"));
        using var driver = new EditingDriver(run.Session);
        var editor = new TaskEditorDriver(driver);

        _ = OpenNew(run, editor, tasks);
        editor.Type("EditorTaskName", "Startup");
        editor.Choose("EditorAnyLogon");
        editor.Check("EditorNoPassword");
        editor.Check("EditorHighest");
        _ = editor.Page(1);
        AddTrigger(editor, "At startup", () =>
        {
            editor.Check("TriggerDelay");
            editor.Type("TriggerDelayTime", "30 seconds");
        });
        AddTrigger(editor, "At log on", () => editor.Choose("SessionAnyUser"));
        _ = editor.Page(2);
        AddProgram(editor);
        tasks.Add(
            "Startup expected",
            WithPrincipal(
                RealTasks.Xml("<BootTrigger><Enabled>true</Enabled><Delay>PT30S</Delay></BootTrigger><LogonTrigger><Enabled>true</Enabled></LogonTrigger>"),
                principal => principal.Add(new XElement(Ns + "RunLevel", "HighestAvailable")),
                "S4U"),
            LogonS4U);
        CheckSaved(run, driver, editor, tasks, "Startup");

        _ = OpenNew(run, editor, tasks);
        editor.Type("EditorTaskName", "System");
        editor.Press("EditorChangeAccount");
        _ = editor.Page(2);
        AddProgram(editor);
        tasks.Add("System expected", WithPrincipal(RealTasks.Xml(), principal => principal.Element(Ns + "UserId")!.Value = "S-1-5-18", null), LogonServiceAccount);
        CheckSaved(run, driver, editor, tasks, "System");

        CheckEditOfSystemTask(run, driver, editor, tasks);
        Finish(checkStart);
    }

    /// <summary>Failure mode B5: only the description changes, and no password is asked for.</summary>
    private static void CheckEditOfSystemTask(TaskschdRun run, EditingDriver driver, TaskEditorDriver editor, RealTasks tasks)
    {
        if (!tasks.Exists("System"))
        {
            return;
        }

        string before = WithoutDescription(tasks.Get("System").Xml);
        bool isOpen = OpenProperties(run, editor, "System");
        editor.Type("EditorTaskDescription", "Changed");
        editor.Press("EditorOk");
        bool isClosed = editor.WaitForClosed("EditorOk") && driver.WaitForElement("PasswordInput", TimeSpan.FromSeconds(1)) is null;
        string after = tasks.Get("System").Xml;
        E2EResults.Record(
            "taskschd.elevated.edit-system",
            isOpen && isClosed && after.Contains("<Description>Changed</Description>", StringComparison.Ordinal) && WithoutDescription(after) == before,
            $"'{driver.TextOf(ProblemText)}' {Difference(before, WithoutDescription(after))} {editor.Problems}");
        driver.CloseDialogs();
    }

    private static void AddTrigger(TaskEditorDriver editor, string kind, Action set)
    {
        editor.Press("EditorNewTrigger");
        _ = editor.WaitFor("TriggerKind");
        editor.Pick("TriggerKind", kind);
        set();
        editor.Press("TriggerOk");
        _ = editor.WaitForClosed("TriggerKind");
    }

    private static void CheckSaved(TaskschdRun run, EditingDriver driver, TaskEditorDriver editor, RealTasks tasks, string name)
    {
        _ = editor.Page(0);
        _ = E2EResults.CaptureScreenshot("taskschd.elevated." + name, run.Session);
        editor.Press("EditorOk");
        bool isSaved = editor.WaitForClosed("EditorOk") && tasks.Exists(name);
        string made = isSaved ? Compared(tasks, name) : driver.TextOf(ProblemText);
        string expected = Compared(tasks, name + " expected");
        E2EResults.Record("taskschd.elevated.create-" + name, made == expected, $"Made: {made} Expected: {expected} {editor.Problems}");
        driver.CloseDialogs();
    }

    private static string Compared(RealTasks tasks, string name) =>
        string.Concat(ComparedParts.SelectMany(part => Elements(tasks, name, part)).Select(Plain));

    private static string WithoutDescription(string xml)
    {
        XElement task = XElement.Parse(xml);
        task.Element(Ns + "RegistrationInfo")?.Element(Ns + "Description")?.Remove();
        return task.ToString();
    }

    private static string WithPrincipal(string xml, Action<XElement> change, string? logonType)
    {
        XElement task = XElement.Parse(xml);
        XElement principal = task.Element(Ns + "Principals")!.Element(Ns + "Principal")!;
        principal.Element(Ns + "LogonType")!.Remove();
        if (logonType is not null)
        {
            principal.Add(new XElement(Ns + "LogonType", logonType));
        }

        change(principal);
        return task.ToString();
    }
}
