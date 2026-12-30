using Bwc.Core;
using Bwc.TaskScheduler;
using Bwc.UI.Dialogs;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Bwc.Taskschd.Pages.PageLayout;
using EventTrigger = Bwc.TaskScheduler.EventTrigger;

namespace Bwc.Taskschd.Editor;

/// <summary>
/// Create Basic Task: a name, one trigger and one program. All pages work on one set of controls, so Back loses nothing
/// (docs/failure-modes/taskschd-editor.md, F1 to F6).
/// </summary>
internal sealed class BasicTaskWizard : EditorDialog
{
    private const int BackCommand = 60;
    private const int NextCommand = 61;
    private const int StepLabels = 6;
    private static readonly EditorLayout Layout = new("Wizard");
    private static readonly EditorLayout Schedule = new("Schedule");
    private static readonly string[] StartControls = ["ScheduleStartLabel", "ScheduleStartDate", "ScheduleStartChoose", "ScheduleStartTime", "ScheduleSynchronize"];
    private static readonly (string Key, WizardPage? Page)[] TriggerChoices =
    [
        ("Daily", WizardPage.Daily),
        ("Weekly", WizardPage.Weekly),
        ("Monthly", WizardPage.Monthly),
        ("OneTime", WizardPage.OneTime),
        ("Startup", null),
        ("Logon", null),
        ("Event", WizardPage.Event),
    ];

    private readonly ITaskManager _manager;
    private readonly string _folder;
    private readonly string _currentUser = Environment.UserDomainName + "\\" + Environment.UserName;
    private readonly ScheduleFields _schedule;
    private readonly EventFields _event;
    private readonly ProgramFields _program;
    private WizardPage _page;
    private TaskDocument? _document;
    private bool _isBusy;

    internal BasicTaskWizard(ITaskManager manager, string folder)
        : base(Frame())
    {
        _manager = manager;
        _folder = folder;
        FrameControlsBeforePage = StartControls.Length;
        foreach ((WizardPage page, ClassicControlDefinition[] controls) in Pages())
        {
            // The start time stands above the schedule pages. A page that is too high would cover the buttons.
            int top = IsSchedule(page) ? 122 : 84;
            AddPage(Form(page.ToString(), "WinForms CreateTaskWizard " + page, 500, 410 - top, controls), X(188), Y(top), page.ToString());
        }

        HideTabStrip();
        _schedule = new ScheduleFields(this);
        _event = new EventFields(this, ask: null);
        _event.Load(string.Empty);
        _program = new ProgramFields(this);
        SetOn("WizardDaily", true);
        SetOn("WizardProgram", true);
        ShowPage(WizardPage.General);
        foreach ((string key, _) in TriggerChoices)
        {
            RequireControl<RadioButton>("Wizard" + key).Checked += (_, _) => ShowSteps();
        }
    }

    private enum WizardPage
    {
        General,
        Trigger,
        OneTime,
        Daily,
        Weekly,
        Monthly,
        Event,
        Action,
        Program,
        Final,
    }

    /// <summary>The new task, or null when none was made.</summary>
    internal TaskRecord? Saved { get; private set; }

    /// <summary>True when the user wants to see the properties of the new task.</summary>
    internal bool OpensProperties => Saved is { ErrorCode: 0 } && IsOn("WizardOpenProperties");

    protected override bool EscapeIsRefused => _isBusy;

    private (string Key, WizardPage? Page) Choice => TriggerChoices.First(choice => IsOn("Wizard" + choice.Key));

    private WizardPage[] Path => [WizardPage.General, WizardPage.Trigger, .. Choice.Page is { } page ? [page] : Array.Empty<WizardPage>(), WizardPage.Action, WizardPage.Program, WizardPage.Final];

    protected override void OnDialogLoaded()
    {
        base.OnDialogLoaded();
        _ = RequireControl<TextBox>("WizardTaskName").Focus(FocusState.Programmatic);
    }

    protected override void OnCommand(int id, string automationId)
    {
        if (_isBusy)
        {
            return;
        }

        switch (id)
        {
            case BackCommand:
                Move(-1);
                break;
            case NextCommand:
                NextAsync().Forget("Task Scheduler wizard");
                break;
            case ScheduleTemplates.BrowseCommand:
                _ = DispatcherQueue.TryEnqueue(() => _program.Browse(DialogWindowHandle));
                break;
            default:
                base.OnCommand(id, automationId);
                break;
        }
    }

    private static ClassicDialogDefinition Frame() => Form(
        Text("WizardTitle"),
        "WinForms CreateTaskWizard",
        694,
        456,
        [
            Schedule.Caption("Start", 192, 92, 44),
            .. Schedule.DateTime("Start", "StartDate", "StartTime", 240, 88, 236),
            Schedule.Check("Synchronize", 486, 90, 200),
            Label("WizardPageTitle", " ", 50, 28, 555),
            .. Enumerable.Range(0, StepLabels).Select(step => Label("WizardStep" + step, " ", 9, 86 + (step * 24), 168)),
            Button(BackCommand, "WizardBack", Text("WizardBack"), 442, 420, 84),
            Button(NextCommand, "WizardNext", Text("WizardNext"), 528, 420, 76) with { IsDefault = true },
            Layout.Push(2, "Cancel", 612, 420, 74),
        ]);

    private static IEnumerable<(WizardPage Page, ClassicControlDefinition[] Controls)> Pages()
    {
        yield return (WizardPage.General,
        [
            Label("WizardGeneralText", Text("WizardGeneralText"), 4, 0, 490, 40),
            Label("WizardNameLabel", Text("WizardName"), 4, 53, 74) with { LiteralText = false },
            Layout.Box("TaskName", "TaskName", 84, 48, 404),
            Layout.Caption("Description", 4, 82, 78),
            Layout.Box("TaskDescription", "DescriptionName", 84, 78, 404, 161),
        ]);
        yield return (WizardPage.Trigger,
        [
            Label("WizardWhen", Text("WizardWhen"), 4, 0, 455),
            .. TriggerChoices.Select((choice, index) => Control(ClassicControlKind.RadioButton, 0, "Wizard" + choice.Key, Text("Wizard" + choice.Key), 4, 26 + (index * 25), 400, 19)),
        ]);
        yield return (WizardPage.OneTime, []);
        yield return (WizardPage.Daily, ScheduleTemplates.Daily(Schedule));
        yield return (WizardPage.Weekly, ScheduleTemplates.Weekly(Schedule));
        yield return (WizardPage.Monthly, ScheduleTemplates.Monthly(Schedule));
        yield return (WizardPage.Event, ScheduleTemplates.Event(new EditorLayout("Event"), hasCustom: false));
        yield return (WizardPage.Action,
        [
            Label("WizardWhat", Text("WizardWhat"), 4, 0, 480),
            Control(ClassicControlKind.RadioButton, 0, "WizardProgram", Text("WizardProgram"), 4, 26, 400, 19),
        ]);
        yield return (WizardPage.Program, ScheduleTemplates.Program(new EditorLayout("Action")));
        yield return (WizardPage.Final,
        [
            Label("WizardSummaryNameLabel", Text("WizardSummaryName"), 4, 5, 74),
            Reading("WizardSummaryName", Text("TaskName"), 84, 2, 404),
            Label("WizardSummaryDescriptionLabel", Text("WizardSummaryDescription"), 4, 35, 78),
            Reading("WizardSummaryDescription", Text("DescriptionName"), 84, 32, 404, 130),
            Label("WizardSummaryTriggerLabel", Text("WizardSummaryTrigger"), 4, 173, 74),
            Reading("WizardSummaryTrigger", Text("ColumnTrigger"), 84, 170, 404),
            Label("WizardSummaryActionLabel", Text("WizardSummaryAction"), 4, 203, 74),
            Reading("WizardSummaryAction", Text("ColumnAction"), 84, 200, 404),
            Control(ClassicControlKind.CheckBox, 0, "WizardOpenProperties", Text("WizardOpenProperties"), 4, 236, 480, 19) with { TabStop = true },
            Label("WizardFinalText", Text("WizardFinalText"), 4, 264, 480),
        ]);
    }

    private static string StepName(WizardPage page) => page switch
    {
        WizardPage.General => Text("WizardGeneral"),
        WizardPage.Trigger => Text("WizardTrigger"),
        WizardPage.Action => Text("WizardAction"),
        WizardPage.Final => Text("WizardFinal"),
        WizardPage.Event => Text("WizardEventTitle"),
        WizardPage.Program => TaskschdStrings.Text("ActionProgram"),
        _ => Plain(Text(page.ToString())),
    };

    private static string PageTitle(WizardPage page) => page switch
    {
        WizardPage.Trigger => Text("WizardTriggerTitle"),
        WizardPage.Final => Text("WizardFinalTitle"),
        _ => StepName(page),
    };

    private static string Plain(string text) => text.Replace("&", string.Empty, StringComparison.Ordinal);

    private void Move(int offset)
    {
        WizardPage[] path = Path;
        int index = Array.IndexOf(path, _page) + offset;
        if (index >= 0 && index < path.Length)
        {
            ShowPage(path[index]);
        }
    }

    private static bool IsSchedule(WizardPage page) => page is WizardPage.OneTime or WizardPage.Daily or WizardPage.Weekly or WizardPage.Monthly;

    private void ShowSteps()
    {
        WizardPage[] path = Path;
        for (int step = 0; step < StepLabels; step++)
        {
            bool isPart = step < path.Length && path[step] is not (WizardPage.General or WizardPage.Trigger or WizardPage.Action or WizardPage.Final);
            SetTitle("WizardStep" + step, step < path.Length ? (isPart ? "    " : string.Empty) + StepName(path[step]) : " ", step < path.Length && path[step] == _page);
        }
    }

    private void ShowPage(WizardPage page)
    {
        _page = page;
        SetShown(IsSchedule(page), StartControls);
        ActivePageIndex = (int)page;
        SetTitle("WizardPageTitle", PageTitle(page), isCurrent: true);
        ShowSteps();
        SetControlEnabled("WizardBack", page != WizardPage.General);
        RequireControl<Button>("WizardNext").Content = Plain(Text(page == WizardPage.Final ? "WizardFinish" : "WizardNext"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(RequireControl<Button>("WizardNext"), Plain(Text(page == WizardPage.Final ? "WizardFinish" : "WizardNext")).TrimEnd('>', ' '));
        if (page == WizardPage.Event)
        {
            _event.FillLogsAsync().Forget("Task Scheduler event logs");
        }
    }

    private void SetTitle(string id, string text, bool isCurrent)
    {
        FrameworkElement label = RequireControl<FrameworkElement>(id);
        SetStaticText(label, text);
        if (label is TextBlock block)
        {
            block.FontWeight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private async Task NextAsync()
    {
        if (_page == WizardPage.Final)
        {
            await FinishAsync();
        }
        else if (Check(_page) is { } problem)
        {
            await ShowProblemAsync(problem);
        }
        else if (_page == WizardPage.Program)
        {
            if (!await SeparateArgumentsAsync())
            {
                return;
            }

            if (TryBuild(out TaskDocument document) is { } wrong)
            {
                await ShowProblemAsync(wrong);
                return;
            }

            ShowSummary(document);
            Move(1);
        }
        else
        {
            Move(1);
        }
    }

    private async Task<bool> SeparateArgumentsAsync()
    {
        _isBusy = true;
        try
        {
            return await _program.SeparateArgumentsAsync(ChooseAsync);
        }
        finally
        {
            _isBusy = false;
        }
    }

    private EditProblem? Check(WizardPage page)
    {
        switch (page)
        {
            case WizardPage.General:
                TextBox box = RequireControl<TextBox>("WizardTaskName");
                TextBox description = RequireControl<TextBox>("WizardTaskDescription");
                string name = box.Text.Trim();
                return name.Length == 0 ? EditProblem.From("ProblemName", box)
                    : !TaskPaths.IsValidName(name) ? EditProblem.From("ProblemNameInvalid", box, string.Join(" ", TaskPaths.ForbiddenCharacters.ToCharArray()))
                    : EditProblem.ForCharacters(description.Text, description);
            case WizardPage.OneTime or WizardPage.Daily or WizardPage.Weekly or WizardPage.Monthly or WizardPage.Event:
                return TryBuildTrigger(out _);
            case WizardPage.Program:
                ExecAction? action = null;
                return _program.TryApply(ref action);
            default:
                return null;
        }
    }

    private EditProblem? TryBuildTrigger(out TaskTrigger? trigger)
    {
        trigger = null;
        switch (Choice.Page)
        {
            case null:
                trigger = Choice.Key == "Startup" ? new BootTrigger() : new LogonTrigger { UserId = _currentUser };
                return null;
            case WizardPage.Event:
                EditProblem? wrong = _event.TryRead(out string query);
                trigger = wrong is null ? new EventTrigger(query) : null;
                return wrong;
            case { } page:
                ScheduleKind kind = page switch
                {
                    WizardPage.Daily => ScheduleKind.Daily,
                    WizardPage.Weekly => ScheduleKind.Weekly,
                    WizardPage.Monthly => ScheduleKind.Monthly,
                    _ => ScheduleKind.OneTime,
                };
                EditProblem? problem = _schedule.TryRead(kind, out TaskTime start, out TaskSchedule? schedule);
                trigger = problem is not null ? null : schedule is null ? new TimeTrigger(start) : new CalendarTrigger(start, schedule);
                return problem;
        }
    }

    private EditProblem? TryBuild(out TaskDocument document)
    {
        document = TaskDocument.CreateNew();
        ExecAction? action = null;
        if ((TryBuildTrigger(out TaskTrigger? trigger) ?? _program.TryApply(ref action)) is { } problem)
        {
            return problem;
        }

        document.Registration.SetAuthor(_currentUser);
        document.Registration.SetCreated(TaskTime.FromLocal(DateTime.Now));
        string description = RequireControl<TextBox>("WizardTaskDescription").Text;
        if (description.Length > 0)
        {
            document.Registration.SetDescription(description.ReplaceLineEndings(Environment.NewLine));
        }

        // Classic stores these two times, although the task does not wait for an idle computer.
        document.Settings.IdleDuration = EditorPresets.Of(EditorPresets.Minutes(10));
        document.Settings.IdleWaitTimeout = EditorPresets.Of(EditorPresets.Hours(1));
        document.Principal.SetUser(_currentUser, TaskLogonType.InteractiveToken);
        document.AddTrigger(trigger!);
        document.AddAction(action!);
        return null;
    }

    /// <summary>The summary comes from the model that is saved (failure mode F3).</summary>
    private void ShowSummary(TaskDocument document)
    {
        _document = document;
        RequireControl<TextBox>("WizardSummaryName").Text = RequireControl<TextBox>("WizardTaskName").Text.Trim();
        RequireControl<TextBox>("WizardSummaryDescription").Text = document.Registration.DescriptionText.ReplaceLineEndings("\r");
        RequireControl<TextBox>("WizardSummaryTrigger").Text = $"{TaskText.TriggerKind(document.Triggers[0])}; {TaskText.TriggerDetails(document.Triggers[0])}";
        RequireControl<TextBox>("WizardSummaryAction").Text = $"{TaskText.ActionKind(document.Actions[0])}; {TaskText.ActionDetails(document.Actions[0])}";
    }

    private async Task FinishAsync()
    {
        if (_document is not { } document)
        {
            return;
        }

        string name = RequireControl<TextBox>("WizardTaskName").Text.Trim();
        SetBusy(true);
        try
        {
            TaskWriteResult result = await Task.Run(() => _manager.Create(_folder, name, document));
            Saved = result.Task;
            await ShowNotesAsync(result);
            Accept();
        }
        catch (TaskSchedulerException error)
        {
            string text = $"{Text("FailedCreate")} {TaskErrorText.Describe(error)}";
            await ShowMessageAsync(TaskErrorText.NeedsAdministrator(error)
                ? $"{text}{Environment.NewLine}{Environment.NewLine}{TaskschdStrings.Commands("NeedsAdministrator")}"
                : text);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool isBusy)
    {
        _isBusy = isBusy;
        foreach (string id in new[] { "WizardBack", "WizardNext", "WizardCancel" })
        {
            SetControlEnabled(id, !isBusy);
        }
    }
}
