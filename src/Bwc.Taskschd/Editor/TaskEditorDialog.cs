using Bwc.Core;
using Bwc.TaskScheduler;
using Bwc.Taskschd.Pages;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Taskschd.Editor;

/// <summary>What the editor opens: a task that exists, or the definition of a new one in a folder.</summary>
internal sealed record TaskEditorRequest(ITaskManager Manager, string Folder, TaskDocument Document)
{
    /// <summary>The task as it was read, or null for a new one.</summary>
    public TaskRecord? Task { get; init; }

    /// <summary>The name that a new task starts with, for example that of an imported file.</summary>
    public string Name { get; init; } = string.Empty;
}

/// <summary>
/// Create Task and the properties of a task. All pages edit a copy, and OK saves it. After an error the window stays
/// open with all input (docs/failure-modes/taskschd-editor.md).
/// </summary>
internal sealed partial class TaskEditorDialog : EditorDialog
{
    private const int FileNotFound = unchecked((int)0x80070002);
    private const int PathNotFound = unchecked((int)0x80070003);
    private readonly ITaskManager _manager;
    private readonly TaskEditorRequest _request;
    private readonly string _currentUser;
    private readonly TaskHistoryPage? _history;
    private TaskRecord? _task;
    private TaskDocument _document;
    private bool _isBusy;

    internal TaskEditorDialog(TaskEditorRequest request)
        : base(TaskEditorTemplate.Frame(TitleOf(request)))
    {
        _request = request;
        _manager = request.Manager;
        _task = request.Task;
        _document = request.Document.Clone();
        _currentUser = Environment.UserDomainName + "\\" + Environment.UserName;
        foreach (ClassicPropertySheetPageDefinition page in TaskEditorTemplate.Pages(IsNew))
        {
            AddPage(page.Template, page.X, page.Y, page.Title);
        }

        CreateGeneral();
        CreateItems();
        CreateConditions();
        CreateSettings();
        if (!IsNew)
        {
            _history = new TaskHistoryPage(this, "EditorHistory", "EditorHistoryStatus", "EditorEvent");
        }

        LoadPages();
        if (IsReadOnly)
        {
            MakeReadOnly();
        }
    }

    /// <summary>The task as it was saved, or null when nothing was saved.</summary>
    internal TaskRecord? Saved { get; private set; }

    protected override bool EscapeIsRefused => _isBusy;

    private bool IsNew => _task is null;

    private bool IsReadOnly => _manager.IsRemote;

    protected override void OnDialogLoaded()
    {
        base.OnDialogLoaded();
        if (IsNew)
        {
            TextBox name = RequireControl<TextBox>("EditorTaskName");
            _ = name.Focus(FocusState.Programmatic);
            name.SelectAll();
        }

        if (IsReadOnly)
        {
            _ = RequireControl<Button>("EditorCancel").Focus(FocusState.Programmatic);
        }
        else if (_document.Actions.Any(IsDeprecated))
        {
            _ = DispatcherQueue.TryEnqueue(() => ShowMessageAsync(Text("ProblemDeprecated"), ClassicMessageIcon.Warning).Forget("Task Scheduler editor"));
        }
    }

    protected override void OnDialogWindowClosed()
    {
        _history?.Stop();
        base.OnDialogWindowClosed();
    }

    protected override void OnActivePageChanged(int pageIndex)
    {
        base.OnActivePageChanged(pageIndex);
        if (pageIndex == TaskEditorTemplate.HistoryPage && _task is { } task)
        {
            _history?.Show(_manager, task.Path);
        }
    }

    protected override void OnCommand(int id, string automationId)
    {
        if (_isBusy || (IsReadOnly && id is not (1 or 2)))
        {
            return;
        }

        switch (IsReadOnly ? 2 : id)
        {
            case 1:
                SaveAsync().Forget("Task Scheduler save");
                break;
            case TaskEditorTemplate.AccountCommand:
                Later(ChooseAccountAsync);
                break;
            case TaskEditorTemplate.NewTriggerCommand:
                Later(NewTriggerAsync);
                break;
            case TaskEditorTemplate.EditTriggerCommand:
                Later(EditTriggerAsync);
                break;
            case TaskEditorTemplate.DeleteTriggerCommand:
                DeleteTrigger();
                break;
            case TaskEditorTemplate.NewActionCommand:
                Later(NewActionAsync);
                break;
            case TaskEditorTemplate.EditActionCommand:
                Later(EditActionAsync);
                break;
            case TaskEditorTemplate.DeleteActionCommand:
                DeleteAction();
                break;
            case TaskEditorTemplate.MoveUpCommand:
                MoveAction(-1);
                break;
            case TaskEditorTemplate.MoveDownCommand:
                MoveAction(1);
                break;
            default:
                base.OnCommand(IsReadOnly ? 2 : id, automationId);
                break;
        }
    }

    private static string TitleOf(TaskEditorRequest request) =>
        request.Task is not { } task ? Text("CreateTitle")
        : request.Manager.ComputerName is { } computer ? Format("PropertiesTitleRemote", task.Name, computer)
        : Format("PropertiesTitle", task.Name);

    /// <summary>
    /// The properties on another computer: every page can be read, and nothing can be changed (taskschd-view.md, E1).
    /// </summary>
    private void MakeReadOnly()
    {
        foreach (ClassicControlDefinition control in TaskEditorTemplate.Pages(IsNew).Take(TaskEditorTemplate.HistoryPage).SelectMany(page => page.Template.Controls))
        {
            switch (control.Kind)
            {
                case ClassicControlKind.Edit:
                    RequireControl<TextBox>(control.AutomationId).IsReadOnly = true;
                    break;
                case ClassicControlKind.CheckBox or ClassicControlKind.RadioButton or ClassicControlKind.ComboBox or ClassicControlKind.Button:
                    SetControlEnabled(control.AutomationId, false);
                    break;
            }
        }

        SetShown(false, "EditorOk");
        Button close = RequireControl<Button>("EditorCancel");
        close.Content = Text("Close");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, Text("Close"));
    }

    private static bool IsDeprecated(TaskAction action) => action.ElementName is "SendEmail" or "ShowMessage";

    // The command returns first, so an Invoke of UI Automation is not held until the other window closes.
    private void Later(Func<Task> action) => _ = DispatcherQueue.TryEnqueue(() => action().Forget("Task Scheduler editor"));

    private void LoadPages()
    {
        LoadGeneral();
        LoadTriggers();
        LoadActions();
        LoadConditions();
        LoadSettings();
    }

    /// <summary>
    /// Puts the values of the pages into a copy of the model. The problem of the first wrong field comes back.
    /// </summary>
    private EditProblem? TryBuild(out TaskDocument document)
    {
        document = _document.Clone();
        return (ApplyGeneral(document) is { } general ? general with { Page = TaskEditorTemplate.GeneralPage } : null)
            ?? CheckItems(document)
            ?? (ApplyConditions(document) is { } conditions ? conditions with { Page = TaskEditorTemplate.ConditionsPage } : null)
            ?? (ApplySettings(document) is { } settings ? settings with { Page = TaskEditorTemplate.SettingsPage } : null);
    }

    private async Task SaveAsync()
    {
        if (TryBuild(out TaskDocument document) is { } problem)
        {
            await ShowProblemAsync(problem);
            return;
        }

        // Without a change nothing is written, and no password is asked for (failure mode A1).
        if (_task is { } task && document.ToXml() == task.Xml)
        {
            Accept();
            return;
        }

        SetBusy(true);
        try
        {
            if (await WriteAsync(document) is { } result)
            {
                Saved = result.Task;
                if (result.Differences.Count > 0)
                {
                    await ShowMessageAsync(Format("Differences", string.Join(Environment.NewLine, result.Differences)), ClassicMessageIcon.Warning);
                }

                Accept();
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>Saves, and asks for a password when Windows needs one. Null means that the window stays open.</summary>
    private async Task<TaskWriteResult?> WriteAsync(TaskDocument document)
    {
        string name = RequireControl<TextBox>("EditorTaskName").Text.Trim();
        bool isPasswordNeeded = false;
        while (true)
        {
            TaskCredential? credential = null;
            try
            {
                if (isPasswordNeeded)
                {
                    credential = await PasswordDialog.AskAsync(DialogWindowHandle, document.Principal.UserId);
                    if (credential is null)
                    {
                        return null;
                    }
                }

                return await Task.Run(() => _task is { } task
                    ? _manager.Save(task.Path, task.Xml, document, credential)
                    : _manager.Create(_request.Folder, name, document, credential));
            }
            catch (TaskCredentialRequiredException) when (credential is null)
            {
                isPasswordNeeded = true;
            }
            catch (TaskConflictException conflict)
            {
                await ResolveConflictAsync(conflict.Current);
                return null;
            }
            catch (TaskSchedulerException error) when (credential is not null && TaskErrorText.IsWrongPassword(error))
            {
                await ShowMessageAsync(Text("PasswordWrong"));
            }
            catch (TaskSchedulerException error)
            {
                await ShowMessageAsync(DescribeFailure(error));
                return null;
            }
            finally
            {
                credential?.Dispose();
            }
        }
    }

    private string DescribeFailure(Exception error)
    {
        if (_task is { } task && error is TaskSchedulerException { ErrorCode: FileNotFound or PathNotFound })
        {
            return Format("Gone", task.Name);
        }

        string text = $"{Text(IsNew ? "FailedCreate" : "FailedSave")} {TaskErrorText.Describe(error)}";
        return TaskErrorText.NeedsAdministrator(error)
            ? $"{text}{Environment.NewLine}{Environment.NewLine}{TaskschdStrings.Commands("NeedsAdministrator")}"
            : text;
    }

    /// <summary>Another program changed the task. Overwriting it is not offered (failure mode A7).</summary>
    private async Task ResolveConflictAsync(TaskRecord current)
    {
        if (await AskAsync(Format("Conflict", current.Name)))
        {
            _task = current;
            _document = TaskDocument.Parse(current.Xml);
            LoadPages();
        }
    }

    private void SetBusy(bool isBusy)
    {
        _isBusy = isBusy;
        SetPagesEnabled(!isBusy);
        SetControlEnabled("EditorOk", !isBusy);
        SetControlEnabled("EditorCancel", !isBusy);
    }
}
