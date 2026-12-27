using System.Text.Json.Nodes;
using System.Windows.Automation;
using System.Xml.Linq;
using Bwc.Oracle.Capture.Gpedit;
using Bwc.Oracle.Capture.Gpedit.Driver;
using Bwc.Oracle.Capture.Gpedit.Probe;

namespace Bwc.Oracle.Capture.Taskschd;

/// Reads the menus and the dialogs of classic taskschd.msc and lets it make two tasks in the folder of the run
/// (docs/failure-modes/oracle-taskschd.md, section 3). Everything goes to artifacts/oracle/taskschd/capture, which is not
/// tracked, because it holds texts of Microsoft and pictures. The definitions of the tasks that classic made are tracked, as
/// references for the tests.
internal static class CaptureCommand
{
    private const char ActionKey = 'A';
    private const char ViewKey = 'V';
    private const string Library = "Task Scheduler Library";
    private const string Program = @"%SystemRoot%\System32\bwc-no-such-program.exe";
    private static readonly TimeSpan SaveTime = TimeSpan.FromSeconds(15);

    /// With names of steps, only these run, and the output goes to a folder of its own.
    internal static int Run(RepoPaths repo, string[] only)
    {
        GpeditDpi.Ensure();
        string outDir = Path.Combine(repo.Root, "artifacts", "oracle", "taskschd", only.Length == 0 ? "capture" : "capture-part");
        if (Directory.Exists(outDir))
        {
            Directory.Delete(outDir, recursive: true);
        }

        Directory.CreateDirectory(outDir);
        string references = Path.Combine(repo.OracleDocs, "taskschd", "classic-tasks.json");
        return GuiLock.Run(() => Capture(outDir, references, only));
    }

    private static int Capture(string outDir, string references, string[] only)
    {
        using OwnedTaskFolder tasks = OwnedTaskFolder.Create(Console.WriteLine);
        const string Future = "<TimeTrigger><StartBoundary>2099-01-01T08:00:00</StartBoundary></TimeTrigger>";
        _ = tasks.RegisterXml("One", TaskXml.Build(triggers: Future, enabled: true), OwnedTaskFolder.LogonInteractive);
        _ = tasks.RegisterXml("Two", TaskXml.Build(triggers: Future + Future, enabled: true), OwnedTaskFolder.LogonInteractive);
        tasks.SetEnabled("Two", false);
        string folder = tasks.Path[1..];
        var steps = new JsonObject();
        int failed = 0;
        try
        {
            using ClassicConsole console = ClassicConsole.Start(outDir, Console.WriteLine);
            void Step(string id, Func<JsonNode?> body)
            {
                if (only.Length > 0 && !only.Contains(id))
                {
                    return;
                }

                try
                {
                    steps[id] = body();
                    Console.WriteLine($"ok      {id}");
                }
                catch (Exception error) when (error is not (OutOfMemoryException or DriverException { Fatal: true }))
                {
                    failed++;
                    steps[id] = new JsonObject { ["failed"] = error.Message, ["shot"] = console.Shot(console.Main, "failed-" + id) };
                    Console.WriteLine($"FAILED  {id}: {error.Message}");
                }
                finally
                {
                    console.CloseDialogs();
                }
            }

            Step("start-page", () => Window(console, console.Main, "start-page"));
            Step("menu-action-root", () => console.ReadTopMenu(ActionKey, "menu-action-root"));
            Step("menu-view-root", () => console.ReadTopMenu(ViewKey, "menu-view-root"));
            Step("library", () => Select(console, "library", Library));
            Step("menu-action-library", () => console.ReadTopMenu(ActionKey, "menu-action-library"));
            Step("folder", () => Select(console, "folder", Library, folder));
            Step("menu-action-folder", () => console.ReadTopMenu(ActionKey, "menu-action-folder"));
            Step("menu-view-folder", () => console.ReadTopMenu(ViewKey, "menu-view-folder"));
            foreach (string task in new[] { "One", "Two" })
            {
                Step("task-" + task, () => SelectTask(console, task));
                Step("context-task-" + task, () => console.ReadContextMenu("context-task-" + task));
            }

            Step("properties", () => ReadProperties(console));
            Step("create-task", () => ReadCreateTask(console, folder));
            Step("task-by-dialog", () => MakeByDialog(console, tasks, folder));
            Step("task-with-options", () => MakeWithOptions(console, tasks, folder));
            Step("arguments-in-program", () => AskAboutArguments(console, folder));
            foreach (string kind in new[] { "Daily", "Weekly", "One time", "When I log on" })
            {
                Step("wizard-" + kind, () => MakeByWizard(console, tasks, folder, kind));
            }

            Step("export", () => Export(console, folder, Path.Combine(outDir, "exported.xml")));
            Step("import-existing-name", () => Import(console, folder, Path.Combine(outDir, "exported.xml")));
        }
        finally
        {
            Report.WriteJson(Path.Combine(outDir, "capture.json"), new JsonObject { ["os"] = Report.OsInfo(), ["steps"] = steps });
            WriteReferences(references, steps);
        }

        Console.WriteLine($"taskschd capture: {steps.Count - failed} of {steps.Count} steps, {outDir}");
        return failed == 0 ? 0 : 1;
    }

    /// A picture of a window and its controls with their ids, states and values.
    private static JsonObject Window(ClassicConsole console, IntPtr window, string name)
    {
        UiaProbe.Tree tree = UiaProbe.Walk(window);
        return new JsonObject
        {
            ["shot"] = console.Shot(window, name),
            ["truncated"] = tree.Truncated,
            ["controls"] = new JsonArray([.. tree.Elements.Select(element => (JsonNode?)string.Join(
                " | ",
                new string(' ', element.Depth) + element.ControlType["ControlType.".Length..],
                element.AutomationId,
                element.Name,
                element.Enabled ? "on" : "off",
                element.Toggled ?? element.Selected,
                element.Value))]),
        };
    }

    private static JsonNode Select(ClassicConsole console, string name, params string[] path)
    {
        console.SelectNode(path);
        Thread.Sleep(1000);
        return Window(console, console.Main, name);
    }

    private static JsonNode SelectTask(ClassicConsole console, string task)
    {
        console.SelectTask(task);
        return Window(console, console.Main, "task-" + task);
    }

    /// Every tab page of a dialog, and the items of its lists of choices.
    private static JsonObject ReadPages(ClassicConsole console, IntPtr dialog, string name)
    {
        var pages = new JsonObject();
        List<AutomationElement> tabs = ProbeUia.OfType(AutomationElement.FromHandle(dialog), ControlType.TabItem);
        if (tabs.Count == 0)
        {
            pages["window"] = Window(console, dialog, name);
            pages["choices"] = ReadChoices(dialog);
        }

        foreach (AutomationElement tab in tabs)
        {
            string title = ProbeUia.NameOf(tab);
            _ = ProbeUia.Select(tab);
            Thread.Sleep(700);
            JsonObject page = Window(console, dialog, $"{name}-{title}");
            page["choices"] = ReadChoices(dialog);
            pages[title] = page;
        }

        return pages;
    }

    private static JsonObject ReadChoices(IntPtr dialog)
    {
        var choices = new JsonObject();
        foreach (AutomationElement box in ProbeUia.OfType(AutomationElement.FromHandle(dialog), ControlType.ComboBox))
        {
            // The lists of durations share one name, so the name of their owner goes before it.
            string id = $"{TreeWalker.ControlViewWalker.GetParent(box)?.Current.AutomationId}/{box.Current.AutomationId}";
            if (box.Current.IsOffscreen || choices.ContainsKey(id))
            {
                continue;
            }

            choices[id] = new JsonArray([.. DriverNative.ComboItems(Handle(box)).Select(item => (JsonNode?)item)]);
        }

        return choices;
    }

    private static JsonNode ReadProperties(ClassicConsole console)
    {
        console.SelectTask("One");
        return ReadPages(console, console.OpenByContextMenu('p'), "properties");
    }

    /// Create Task with every kind of trigger. Nothing is saved.
    private static JsonNode ReadCreateTask(ClassicConsole console, string folder)
    {
        console.SelectNode(Library, folder);
        IntPtr dialog = console.OpenByMenu(ActionKey, "Create Task");
        var result = new JsonObject { ["pages"] = ReadPages(console, dialog, "create-task") };
        SelectPage(dialog, "Triggers");
        IntPtr trigger = console.OpenByButton(dialog, "New");
        AutomationElement kind = ProbeUia.OfType(AutomationElement.FromHandle(trigger), ControlType.ComboBox).First(box => box.Current.AutomationId == "comboBoxTask");
        List<string> kinds = DriverNative.ComboItems(Handle(kind));
        var triggers = new JsonObject();
        foreach (string name in kinds)
        {
            Choose(kind, name);
            triggers[name] = ReadPages(console, trigger, "trigger-" + name.Replace('/', '-'));
        }

        Choose(kind, kinds[0]);
        foreach (string schedule in new[] { "Daily", "Weekly", "Monthly" })
        {
            AutomationElement? radio = ProbeUia.ByName(AutomationElement.FromHandle(trigger), ControlType.RadioButton, schedule, prefix: false);
            if (radio is not null)
            {
                _ = ProbeUia.Select(radio);
                Thread.Sleep(400);
                triggers[schedule] = Window(console, trigger, "schedule-" + schedule);
            }
        }

        result["triggers"] = triggers;
        console.Press(trigger, "Cancel");
        _ = console.WaitClosed(trigger);
        SelectPage(dialog, "Actions");
        IntPtr action = console.OpenByButton(dialog, "New");
        result["action"] = ReadPages(console, action, "action");
        return result;
    }

    /// The defaults of classic: a task with a name, one trigger that is one time in the future by default, and one program.
    private static JsonNode MakeByDialog(ClassicConsole console, OwnedTaskFolder tasks, string folder)
    {
        console.SelectNode(Library, folder);
        IntPtr dialog = console.OpenByMenu(ActionKey, "Create Task");
        SetText(dialog, "textBoxName", "ByDialog", "Name");
        SelectPage(dialog, "Triggers");
        IntPtr trigger = console.OpenByButton(dialog, "New");
        JsonNode defaults = Window(console, trigger, "dialog-trigger");
        console.Press(trigger, "OK");
        _ = console.WaitClosed(trigger);
        SelectPage(dialog, "Actions");
        IntPtr action = console.OpenByButton(dialog, "New");
        SetText(action, "textBoxProgramPath", Program, "Program");
        console.Press(action, "OK");
        _ = console.WaitClosed(action);
        console.Press(dialog, "OK");
        return Made(console, tasks, "ByDialog", defaults);
    }

    /// Texts for the program box that show when classic takes a part of them for arguments. None of the tasks is saved.
    private static readonly string[] ProgramTexts =
    [
        Program,
        Program + " /one /two",
        @"%SystemRoot%\System32\cmd.exe /c exit 0",
        @"C:\Windows\System32\cmd.exe /c exit 0",
        "notepad.exe file.txt",
        "notepad file.txt",
        @"C:\Program Files\Windows Defender\MpCmdRun.exe",
        @"C:\Program Files\Windows Defender\MpCmdRun.exe -h",
        @"C:\no such folder\no program.exe",
        @"C:\no such folder\no program.exe -x",
        "\"C:\\no such folder\\no program.exe\"",
        "\"C:\\no such folder\\no program.exe\" -x \"a b\"",
    ];

    /// A program with arguments in its box: classic asks before it splits them. The answer is No.
    private static JsonNode AskAboutArguments(ClassicConsole console, string folder)
    {
        console.SelectNode(Library, folder);
        IntPtr dialog = console.OpenByMenu(ActionKey, "Create Task");
        SelectPage(dialog, "Actions");
        var answers = new JsonArray();
        foreach (string text in ProgramTexts)
        {
            IntPtr action = console.OpenByButton(dialog, "New");
            SetText(action, "textBoxProgramPath", text, "Program");
            HashSet<IntPtr> known = [.. console.Dialogs.Select(window => window.Hwnd)];
            console.Press(action, "OK");
            Thread.Sleep(1000);
            WinInfo? question = console.Dialogs.FirstOrDefault(window => !known.Contains(window.Hwnd));
            var answer = new JsonObject { ["program"] = text, ["question"] = question is null ? null : Window(console, question.Hwnd, "arguments") };
            if (question is not null)
            {
                console.Press(question.Hwnd, "No");
                Thread.Sleep(500);
            }

            answer["closedAfterNo"] = console.Dialogs.All(window => window.Hwnd != action);
            answers.Add(answer);
            if (console.Dialogs.Any(window => window.Hwnd == action))
            {
                console.Press(action, "Cancel");
                _ = console.WaitClosed(action);
            }
        }

        return new JsonObject { ["answers"] = answers, ["list"] = Window(console, dialog, "actions-after") };
    }

    /// A task with many options that are not the defaults: the values that classic stores for its fixed choices.
    private static JsonNode MakeWithOptions(ClassicConsole console, OwnedTaskFolder tasks, string folder)
    {
        console.SelectNode(Library, folder);
        IntPtr dialog = console.OpenByMenu(ActionKey, "Create Task");
        SetText(dialog, "textBoxName", "WithOptions", "Name");
        Turn(dialog, "checkBoxHidden");
        Choose(dialog, "comboBoxVersion", "Windows 10");
        SelectPage(dialog, "Triggers");
        IntPtr trigger = console.OpenByButton(dialog, "New");
        Turn(trigger, "checkBoxDelayTaskRandomly");
        Choose(trigger, "timeSpanPickerRandomDelay", "30 minutes");
        Turn(trigger, "checkBoxRepetitionInterval");
        Choose(trigger, "timeSpanPickerRepetitionInterval", "15 minutes");
        Choose(trigger, "timeSpanPickerRepetitionDuration", "Indefinitely");
        Turn(trigger, "checkBoxExecutionLimit");
        Choose(trigger, "timeSpanPickerExecutionLimit", "2 hours");
        Turn(trigger, "checkBoxExpire");
        JsonNode seen = Window(console, trigger, "options-trigger");
        console.Press(trigger, "OK");
        _ = console.WaitClosed(trigger);
        SelectPage(dialog, "Actions");
        IntPtr action = console.OpenByButton(dialog, "New");
        SetText(action, "textBoxProgramPath", Program, "Program");
        SetText(action, "textBoxProgramArguments", "/one", "Add arguments");
        console.Press(action, "OK");
        _ = console.WaitClosed(action);
        SelectPage(dialog, "Conditions");
        Turn(dialog, "checkBoxComputerIdleFor");
        Choose(dialog, "timeSpanPickerIdleDuration", "5 minutes");
        Choose(dialog, "timeSpanPickerIdleWaitTimeOut", "Do not wait");
        Turn(dialog, "checkBoxIdleRestartOnIdle");
        Turn(dialog, "checkBoxWakeToRun");
        SelectPage(dialog, "Settings");
        Turn(dialog, "checkBoxStartWhenAvailable", "Run task as soon as possible");
        Turn(dialog, "checkBoxRestart", "If the task fails");
        Choose(dialog, "timeSpanPickerRestartInterval", "5 minutes");
        Turn(dialog, "checkBoxDeleteExpiredTask", "If the task is not scheduled");
        Choose(dialog, "timeSpanPickerDeleteExpiredTaskAfter", "Immediately");
        Choose(dialog, "comboboxPolicy", "Stop the existing instance");
        console.Press(dialog, "OK");
        return Made(console, tasks, "WithOptions", seen);
    }

    /// Saves the definitions with marks in place of names and times. An entry that this run did not make stays.
    private static void WriteReferences(string path, JsonObject steps)
    {
        JsonObject tasks = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))!["tasks"]!.AsObject() : [];
        foreach ((string id, JsonNode? step) in steps)
        {
            if (step?["xml"] is { } xml)
            {
                tasks[id] = WithoutNames(xml.GetValue<string>());
            }
        }

        var ordered = new JsonObject();
        foreach ((string id, JsonNode? task) in tasks.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            ordered[id] = task?.DeepClone();
        }

        Report.WriteJson(path, new JsonObject { ["schemaVersion"] = 1, ["source"] = "taskschd capture: tasks that the classic console made", ["tasks"] = ordered });
    }

    private static string WithoutNames(string xml)
    {
        XDocument document = XDocument.Parse(xml);
        foreach (XElement element in document.Descendants().Where(element => element.Name.LocalName is "Date" or "Author" or "URI" or "UserId" or "StartBoundary" or "EndBoundary"))
        {
            element.Value = "*";
        }

        return document.Root!.ToString().ReplaceLineEndings("\n");
    }

    private static JsonNode MakeByWizard(ClassicConsole console, OwnedTaskFolder tasks, string folder, string kind)
    {
        string name = "Wizard" + kind.Replace(" ", string.Empty, StringComparison.Ordinal);
        console.SelectNode(Library, folder);
        IntPtr wizard = console.OpenByMenu(ActionKey, "Create Basic Task");
        var pages = new JsonArray { Window(console, wizard, "wizard-name") };
        SetText(wizard, "textBoxName", name, "Name");
        for (int page = 0; page < 6 && !IsShown(wizard, ControlType.Edit, "Program"); page++)
        {
            console.Press(wizard, "Next");
            Turn(wizard, ControlType.RadioButton, kind);
            if (kind == "Weekly")
            {
                Turn(wizard, ControlType.CheckBox, "Wednesday");
            }

            pages.Add(Window(console, wizard, $"{name}-{page + 1}"));
        }

        SetText(wizard, "textBoxProgramPath", Program, "Program");
        console.Press(wizard, "Next");
        pages.Add(Window(console, wizard, name + "-finish"));
        console.Press(wizard, "Finish");
        return Made(console, tasks, name, pages);
    }

    /// The saved task as Windows returns it. A missing task fails the step (failure mode TC-5).
    private static JsonObject Made(ClassicConsole console, OwnedTaskFolder tasks, string name, JsonNode seen)
    {
        string? text = ProbeUia.Wait(() => tasks.Exists(name) ? (string)tasks.Get(name).Xml : null, SaveTime);
        return text is null
            ? throw new DriverException($"classic did not make the task '{name}'. Open windows: {string.Join(", ", console.Dialogs.Select(dialog => dialog.Title))}")
            : new JsonObject { ["xml"] = text, ["seen"] = seen };
    }

    private static JsonNode Export(ClassicConsole console, string folder, string target)
    {
        console.SelectNode(Library, folder);
        console.SelectTask("One");
        IntPtr dialog = console.OpenByContextMenu('x');
        SetFileName(dialog, target);
        console.Press(dialog, "Save");
        _ = ProbeUia.Wait(() => File.Exists(target) && new FileInfo(target).Length > 0 ? "written" : null, SaveTime) ?? throw new DriverException("no exported file");
        Thread.Sleep(500);
        byte[] bytes = File.ReadAllBytes(target);
        string text = System.Text.Encoding.Unicode.GetString(bytes);
        return new JsonObject
        {
            ["length"] = bytes.Length,
            ["firstBytes"] = Convert.ToHexString(bytes.AsSpan(0, Math.Min(16, bytes.Length))),
            ["lastBytes"] = Convert.ToHexString(bytes.AsSpan(Math.Max(0, bytes.Length - 16))),
            ["crlf"] = text.Split("\r\n").Length - 1,
            ["lfAlone"] = text.Replace("\r\n", string.Empty, StringComparison.Ordinal).Count(character => character == '\n'),
        };
    }

    /// Imports the export of "One" again, under the name that exists.
    private static JsonNode Import(ClassicConsole console, string folder, string source)
    {
        console.SelectNode(Library, folder);
        IntPtr dialog = console.OpenByMenu(ActionKey, "Import");
        HashSet<IntPtr> known = [.. console.Dialogs.Select(window => window.Hwnd)];
        SetFileName(dialog, source);
        console.Press(dialog, "Open");
        IntPtr create = console.WaitDialog(known);
        JsonObject result = Window(console, create, "import");
        SetText(create, "textBoxName", "One", "Name");
        known = [.. console.Dialogs.Select(window => window.Hwnd)];
        console.Press(create, "OK");
        IntPtr answer = console.WaitDialog(known);
        result["answer"] = Window(console, answer, "import-existing-name");
        return result;
    }

    /// Turns on a check box by its id, or by the start of its text. It must be there (failure mode TC-12).
    private static void Turn(IntPtr dialog, string id, string? text = null)
    {
        List<AutomationElement> boxes = [.. ProbeUia.OfType(AutomationElement.FromHandle(dialog), ControlType.CheckBox).Where(box => box.Current.IsEnabled)];
        AutomationElement found = boxes.FirstOrDefault(box => string.Equals(box.Current.AutomationId, id, StringComparison.OrdinalIgnoreCase))
            ?? boxes.FirstOrDefault(box => text is not null && ProbeUia.Clean(ProbeUia.NameOf(box)).StartsWith(text, StringComparison.OrdinalIgnoreCase))
            ?? throw new DriverException($"no check box '{id}'. Boxes: {string.Join(", ", boxes.Select(box => box.Current.AutomationId))}");
        var toggle = (TogglePattern)found.GetCurrentPattern(TogglePattern.Pattern);
        if (toggle.Current.ToggleState != ToggleState.On)
        {
            toggle.Toggle();
        }

        Thread.Sleep(300);
    }

    /// Chooses in the combo box with this id, or in the one inside the control with this id.
    private static void Choose(IntPtr dialog, string id, string name)
    {
        AutomationElement found = ProbeUia.OfType(AutomationElement.FromHandle(dialog), ControlType.ComboBox)
            .FirstOrDefault(box => box.Current.AutomationId == id || TreeWalker.ControlViewWalker.GetParent(box)?.Current.AutomationId == id)
            ?? throw new DriverException($"no combo box '{id}'");
        Choose(found, name);
    }

    private static AutomationElement? Shown(IntPtr dialog, ControlType type, string name) =>
        ProbeUia.OfType(AutomationElement.FromHandle(dialog), type)
            .FirstOrDefault(element => !element.Current.IsOffscreen && ProbeUia.Clean(ProbeUia.NameOf(element)).StartsWith(name, StringComparison.OrdinalIgnoreCase));

    private static bool IsShown(IntPtr dialog, ControlType type, string name) => Shown(dialog, type, name) is not null;

    /// Turns on a check box or a radio button, when the page has it.
    private static void Turn(IntPtr dialog, ControlType type, string name)
    {
        AutomationElement? found = Shown(dialog, type, name);
        if (found is null)
        {
            return;
        }

        if (!ProbeUia.Select(found) && ((TogglePattern)found.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState != ToggleState.On)
        {
            ((TogglePattern)found.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
        }

        Thread.Sleep(300);
    }

    private static void SelectPage(IntPtr dialog, string title)
    {
        AutomationElement tab = ProbeUia.ByName(AutomationElement.FromHandle(dialog), ControlType.TabItem, title, prefix: false) ?? throw new DriverException($"no page '{title}'");
        _ = ProbeUia.Select(tab);
        Thread.Sleep(500);
    }

    private static void Choose(AutomationElement box, string name)
    {
        int index = DriverNative.ComboItems(Handle(box)).IndexOf(name);
        if (index < 0)
        {
            throw new DriverException($"no choice '{name}'");
        }

        DriverNative.ComboSelect(Handle(box), index);
        Thread.Sleep(500);
    }

    private static IntPtr Handle(AutomationElement element) => new(element.Current.NativeWindowHandle);

    /// Finds an enabled text box by its id, or by the start of its label, and sets its text.
    private static void SetText(IntPtr dialog, string id, string text, string name)
    {
        List<AutomationElement> boxes = [.. ProbeUia.OfType(AutomationElement.FromHandle(dialog), ControlType.Edit).Where(box => box.Current.IsEnabled && !box.Current.IsOffscreen)];
        AutomationElement found = boxes.FirstOrDefault(box => box.Current.AutomationId == id)
            ?? boxes.FirstOrDefault(box => ProbeUia.Clean(ProbeUia.NameOf(box)).StartsWith(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new DriverException($"no text box '{id}'. Boxes: {string.Join(", ", boxes.Select(box => $"{box.Current.AutomationId}={ProbeUia.NameOf(box)}"))}");
        ((ValuePattern)found.GetCurrentPattern(ValuePattern.Pattern)).SetValue(text);
        Thread.Sleep(300);
    }

    private static void SetFileName(IntPtr dialog, string path)
    {
        AutomationElement box = ProbeUia.OfType(AutomationElement.FromHandle(dialog), ControlType.Edit)
            .FirstOrDefault(edit => edit.Current.AutomationId is "1001" or "1148") ?? throw new DriverException("no file name box");
        ((ValuePattern)box.GetCurrentPattern(ValuePattern.Pattern)).SetValue(path);
        Thread.Sleep(300);
    }
}
