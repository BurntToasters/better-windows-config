using Bwc.Core;
using Bwc.TaskScheduler;
using Bwc.Taskschd.Editor;
using Bwc.UI.Dialogs;
using Bwc.UI.Menu;

namespace Bwc.Taskschd;

/// <summary>Create Task, Create Basic Task, Import Task and Properties (docs/failure-modes/taskschd-editor.md).</summary>
public sealed partial class TaskschdRootView
{
    private const int PropertiesCommand = 63010;
    private const int CreateBasicTaskCommand = 63016;
    private const int CreateTaskCommand = 63017;
    private const int ImportTaskCommand = 63018;

    private List<ClassicCommandItem> CreateNewTaskItems() =>
    [
        ClassicMenuBuilder.Command(TaskschdStrings.Commands("CreateBasicTask"), CreateBasicTaskCommand, CanChange, invoke: () => StartEditor(RunWizardAsync)),
        ClassicMenuBuilder.Command(TaskschdStrings.Commands("CreateTask"), CreateTaskCommand, CanChange, invoke: () => StartEditor(CreateTaskAsync)),
        ClassicMenuBuilder.Command(TaskschdStrings.Commands("ImportTask"), ImportTaskCommand, CanChange, invoke: () => StartEditor(ImportTaskAsync)),
    ];

    /// <summary>A new task goes into the open folder. The start page makes it in the library, as classic does.</summary>
    private void StartEditor(Func<nint, string, Task> open)
    {
        if (CanChange)
        {
            string folder = _selectedFolder ?? TaskPaths.Root;
            StartChange(owner => open(owner, folder));
        }
    }

    private async Task RunWizardAsync(nint owner, string folder)
    {
        var wizard = new BasicTaskWizard(_manager, folder);
        _ = await wizard.ShowAsync(owner);
        if (wizard.Saved is { } task)
        {
            ShowSaved("DoneCreate", task);
            if (wizard.OpensProperties)
            {
                await EditTaskAsync(owner, task.Path);
            }
        }
    }

    private Task CreateTaskAsync(nint owner, string folder) =>
        ShowEditorAsync(owner, new TaskEditorRequest(_manager, folder, TaskDocument.CreateNew()));

    private async Task ImportTaskAsync(nint owner, string folder)
    {
        string? path = CommonFileDialogs.ShowOpen(
            owner,
            TaskschdStrings.Editor("ImportTitle"),
            [(TaskschdStrings.Commands("FilterXml"), "*.xml"), (TaskschdStrings.Commands("FilterAll"), "*.*")]);
        if (path is null)
        {
            return;
        }

        TaskDocument document;
        try
        {
            document = await Task.Run(() =>
            {
                TaskDocument read = TaskFile.Read(path);
                TaskText.LoadAccounts(read);
                return read;
            });
        }
        catch (Exception error) when (error is TaskSchedulerException or IOException or UnauthorizedAccessException)
        {
            await ShowProblemAsync(owner, $"{TaskschdStrings.Editor("FailedImport")} {DescribeChangeError(error)}");
            return;
        }

        await ShowEditorAsync(owner, new TaskEditorRequest(_manager, folder, document) { Name = Path.GetFileNameWithoutExtension(path) });
    }

    /// <summary>Opens the properties. The task is read again, so the window never shows an old state.</summary>
    private async Task EditTaskAsync(nint owner, string path)
    {
        ITaskManager manager = _manager;
        TaskEditorRequest request;
        try
        {
            request = await Task.Run(() =>
            {
                TaskRecord task = manager.GetTask(path);
                TaskDocument document = TaskDocument.Parse(task.Xml);
                TaskText.LoadAccounts(document);
                return new TaskEditorRequest(manager, TaskPaths.ParentOf(path), document) { Task = task };
            });
        }
        catch (TaskSchedulerException error)
        {
            await ShowProblemAsync(owner, $"{TaskschdStrings.Editor("FailedOpen")} {TaskErrorText.Describe(error)}");
            return;
        }

        await ShowEditorAsync(owner, request);
    }

    private async Task ShowEditorAsync(nint owner, TaskEditorRequest request)
    {
        var editor = new TaskEditorDialog(request);
        _ = await editor.ShowAsync(owner);
        if (editor.Saved is { } task)
        {
            ShowSaved(request.Task is null ? "DoneCreate" : "DoneSave", task);
        }
    }

    /// <summary>Reads the list again and selects the task, unless it is hidden and hidden tasks do not show.</summary>
    private void ShowSaved(string notice, TaskRecord task)
    {
        _notice = Format(notice, task.Name);
        bool isListed = _selectedFolder is not null && (_settings.ShowHiddenTasks || !task.IsHidden);
        _pendingSelection = isListed ? task.Path : null;
        StartResult();
    }
}
