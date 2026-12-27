using System.Globalization;
using Bwc.Core;
using Bwc.TaskScheduler;
using Bwc.UI.Console.Host;
using Bwc.UI.Console.List;
using Bwc.UI.Console.Shell;
using Bwc.UI.Dialogs;
using Bwc.UI.Menu;
using Microsoft.UI.Xaml;
using Windows.Foundation;

namespace Bwc.Taskschd;

/// <summary>The commands that change something (docs/failure-modes/taskschd-view.md, C).</summary>
public sealed partial class TaskschdRootView
{
    private const int RunCommand = 63005;
    private const int EndCommand = 63006;
    private const int EnableCommand = 63007;
    private const int DisableCommand = 63008;
    private const int ExportCommand = 63009;
    private const int DeleteCommand = 63011;
    private const int NewFolderCommand = 63012;
    private const int DeleteFolderCommand = 63013;
    private const int EnableHistoryCommand = 63014;
    private const int DisableHistoryCommand = 63015;
    private const int MaxFailureLines = 15;

    private static readonly (TaskCommand Command, int Id)[] TaskCommandIds =
    [
        (TaskCommand.Run, RunCommand),
        (TaskCommand.End, EndCommand),
        (TaskCommand.Enable, EnableCommand),
        (TaskCommand.Disable, DisableCommand),
        (TaskCommand.Export, ExportCommand),
        (TaskCommand.Properties, PropertiesCommand),
        (TaskCommand.Delete, DeleteCommand),
    ];

    private readonly ConsoleContextMenu _contextMenu = new();

    /// <summary>The pane that was used last. The Action menu shows its commands, as in the classic console.</summary>
    private ConsolePane _activePane = ConsolePane.Tree;
    private bool _isHistoryEnabled;
    private bool _isChanging;

    private bool CanChange => !_isChanging && !_manager.IsRemote;

    private bool CanDeleteFolder => CanChange && _selectedFolder is not (null or TaskPaths.Root);

    private void InitializeCommands()
    {
        _list.SelectionChanged += (_, _) => SyncCommands();
        _list.GotFocus += (_, _) => SetActivePane(ConsolePane.Result);
        _list.ContextMenuRequested += OnListContextMenuRequested;
        _list.ItemActivated += (_, _) => StartTaskCommand(TaskCommand.Properties);
        Shell.TreeContent.GotFocus += (_, _) => SetActivePane(ConsolePane.Tree);
        Shell.TreeContent.DeleteRequested += (_, _) => StartDeleteFolder();
        Shell.ContextMenuRequested += OnContextMenuRequested;
        SyncCommands();
    }

    private void SetActivePane(ConsolePane pane)
    {
        if (_activePane != pane)
        {
            _activePane = pane;
            SyncCommands();
        }
    }

    private List<TaskRecord> SelectedTasks() =>
        [.. _list.SelectedRows.Select(row => _tasks.GetValueOrDefault((string)row.Tag!)?.Task).OfType<TaskRecord>()];

    private TaskRecord[] Targets(TaskCommand command) => _isChanging ? [] : TaskCommands.Targets(command, SelectedTasks(), _manager.IsRemote);

    private List<ClassicCommandItem> CreateTaskItems() =>
    [
        .. TaskCommandIds.Select(item => (ClassicCommandItem)ClassicMenuBuilder.Command(
            TaskschdStrings.Commands(item.Command.ToString()) + (item.Command == TaskCommand.Delete ? "\tDel" : string.Empty),
            item.Id,
            Targets(item.Command).Length > 0,
            invoke: () => StartTaskCommand(item.Command))),
    ];

    private List<ClassicCommandItem> CreateFolderItems() =>
    [
        ClassicMenuBuilder.Command(TaskschdStrings.Commands("Connect"), ConnectCommand, !_isChanging, invoke: StartConnect),
        .. CreateNewTaskItems(),
        ClassicMenuBuilder.Command(TaskschdStrings.Commands("RunningTasks"), RunningTasksCommand, true, invoke: ShowRunningTasks),
        ClassicMenuBuilder.Command(TaskschdStrings.Commands("EnableHistory"), EnableHistoryCommand, CanChange, invoke: () => StartSetHistory(true)),
        ClassicMenuBuilder.Command(TaskschdStrings.Commands("DisableHistory"), DisableHistoryCommand, CanChange, invoke: () => StartSetHistory(false)),
        ClassicCommandItem.Separator,
        ClassicMenuBuilder.Command(TaskschdStrings.Commands("NewFolder"), NewFolderCommand, CanChange, invoke: StartNewFolder),
        ClassicMenuBuilder.Command(TaskschdStrings.Commands("DeleteFolder"), DeleteFolderCommand, CanDeleteFolder, invoke: StartDeleteFolder),
    ];

    private ClassicCommandItem CreateRefreshItem() =>
        ClassicMenuBuilder.Command(TaskschdStrings.Commands("Refresh") + "\tF5", RefreshCommand, true, invoke: StartRefresh);

    /// <summary>Sets what the Action menu shows and what of it can be used.</summary>
    private void SyncCommands()
    {
        bool isTaskMenu = _activePane == ConsolePane.Result && _selectedFolder is not null && _list.SelectedRows.Count > 0;
        foreach ((TaskCommand command, int id) in TaskCommandIds)
        {
            ClassicMenuBuilder.SetCommandEnabled(Shell.MenuBar, id, Targets(command).Length > 0);
            ClassicMenuBuilder.SetCommandVisible(Shell.MenuBar, id, isTaskMenu && IsShown(id));
        }

        ClassicMenuBuilder.SetCommandVisible(Shell.MenuBar, RunningTasksCommand, !isTaskMenu);
        ClassicMenuBuilder.SetCommandEnabled(Shell.MenuBar, ConnectCommand, !_isChanging);
        ClassicMenuBuilder.SetCommandVisible(Shell.MenuBar, ConnectCommand, !isTaskMenu && IsShown(ConnectCommand));
        foreach (int id in new[] { CreateBasicTaskCommand, CreateTaskCommand, ImportTaskCommand, EnableHistoryCommand, DisableHistoryCommand, NewFolderCommand, DeleteFolderCommand })
        {
            ClassicMenuBuilder.SetCommandEnabled(Shell.MenuBar, id, id == DeleteFolderCommand ? CanDeleteFolder : CanChange);
            ClassicMenuBuilder.SetCommandVisible(Shell.MenuBar, id, !isTaskMenu && IsShown(id));
        }

        ClassicMenuBuilder.HideExtraSeparators(Shell.MenuBar, ConsoleCommandIds.ActionMenu);
    }

    /// <summary>
    /// Of Enable and Disable only the one that applies is shown, and a disabled task has no Run and End. The start
    /// page has no folder commands.
    /// </summary>
    private bool IsShown(int id) => id switch
    {
        RunCommand or EndCommand => SelectedTasks().Any(TaskCommands.CanRunOrEnd),
        EnableCommand => SelectedTasks().Any(task => !task.IsEnabled),
        DisableCommand => SelectedTasks().Any(task => task.IsEnabled),
        ConnectCommand => _selectedFolder is null,
        EnableHistoryCommand => !_isHistoryEnabled,
        DisableHistoryCommand => _isHistoryEnabled,
        NewFolderCommand => _selectedFolder is not null,
        DeleteFolderCommand => _selectedFolder is not (null or TaskPaths.Root),
        _ => true,
    };

    private void OnContextMenuRequested(object? sender, ConsoleContextMenuEventArgs args)
    {
        if (args.Pane == ConsolePane.Tree)
        {
            FrameworkElement target = args.Position is null ? Shell.TreeContent : Shell;
            ShowContextMenu([.. CreateFolderItems(), ClassicCommandItem.Separator, CreateRefreshItem()], target, args.Position ?? new Point(24, 24));
        }
        else if (args.Pane == ConsolePane.Result && args.FromKeyboard && _activePane == ConsolePane.Result && _selectedFolder is not null)
        {
            _list.RaiseContextAtFocus();
        }
    }

    private void OnListContextMenuRequested(object? sender, ConsoleListContextEventArgs args)
    {
        List<ClassicCommandItem> items = _list.SelectedRows.Count > 0
            ? CreateTaskItems()
            : [.. CreateFolderItems(), ClassicCommandItem.Separator, CreateRefreshItem()];
        ShowContextMenu(items, _list, args.Position ?? new Point(8, 8));
    }

    private void ShowContextMenu(List<ClassicCommandItem> items, FrameworkElement target, Point position)
    {
        _ = _contextMenu.Show(
            [.. items.Where(item => item is not ClassicCommand command || IsShown(command.Id))],
            target,
            position,
            target.XamlRoot,
            _ => { },
            Log.Warn);
    }

    /// <summary>
    /// Runs one change with the window as its owner. Only one runs at a time, and the commands are off meanwhile (C7). The
    /// command returns first, so an Invoke of UI Automation is not held until a file dialog closes.
    /// </summary>
    private void StartChange(Func<nint, Task> change)
    {
        if (!_isChanging && TryGetOwnerHandle(this, out nint owner) && _modalSlot.TryReserve(() => !_closed)
            && !DispatcherQueue.TryEnqueue(() => RunChangeAsync(owner, change).Forget("Task Scheduler command")))
        {
            _ = _modalSlot.Release();
        }
    }

    private async Task RunChangeAsync(nint owner, Func<nint, Task> change)
    {
        _isChanging = true;
        SyncCommands();
        try
        {
            await change(owner);
        }
        finally
        {
            _isChanging = false;
            _ = _modalSlot.Release();
            SyncCommands();
        }
    }

    private void StartTaskCommand(TaskCommand command)
    {
        TaskRecord[] targets = Targets(command);
        if (targets.Length > 0)
        {
            StartChange(owner => command switch
            {
                TaskCommand.Export => ExportTaskAsync(owner, targets[0]),
                TaskCommand.Properties => EditTaskAsync(owner, targets[0].Path),
                _ => RunTaskCommandAsync(owner, command, targets),
            });
        }
    }

    private async Task RunTaskCommandAsync(nint owner, TaskCommand command, TaskRecord[] tasks)
    {
        if (command == TaskCommand.Delete && tasks.Any(task => task.IsHidden))
        {
            await ShowProblemAsync(owner, TaskschdStrings.Commands("HiddenDelete"));
            return;
        }

        if (command is TaskCommand.End or TaskCommand.Delete && !await ConfirmAsync(owner, $"Question{command}", tasks))
        {
            return;
        }

        ITaskManager manager = _manager;
        TaskOutcome[] outcomes = await Task.Run(() => tasks.Select(task => TaskCommands.Execute(manager, command, task)).ToArray());
        TaskOutcome[] failed = [.. outcomes.Where(outcome => outcome.Problem is not null)];
        if (tasks.Length > 1)
        {
            _notice = Format($"Done{command}Many", tasks.Length - failed.Length, tasks.Length);
        }
        else if (failed.Length == 0)
        {
            _notice = Format($"Done{command}", tasks[0].Name);
        }

        if (outcomes.Any(outcome => outcome.ProgramGoesOn))
        {
            _notice += " " + TaskschdStrings.Commands("DeleteGoesOn");
        }

        StartResult();
        if (failed.Length > 0)
        {
            await ShowProblemAsync(owner, DescribeFailures(command, tasks.Length, failed));
        }
    }

    /// <summary>One message names each failed task with its reason (failure modes C4 and C5).</summary>
    private static string DescribeFailures(TaskCommand command, int count, TaskOutcome[] failed)
    {
        List<string> lines = [count == 1
            ? $"{TaskschdStrings.Commands($"Failed{command}")} {failed[0].Problem}"
            : Format($"Done{command}Many", count - failed.Length, count)];
        if (count > 1)
        {
            lines.Add(string.Empty);
            lines.AddRange(failed.Take(MaxFailureLines).Select(outcome => $"{outcome.Task.Name}: {outcome.Problem}"));
            if (failed.Length > MaxFailureLines)
            {
                lines.Add(Format("FailedMore", failed.Length - MaxFailureLines));
            }
        }

        if (failed.Any(outcome => outcome.NeedsAdministrator))
        {
            lines.Add(string.Empty);
            lines.Add(TaskschdStrings.Commands("NeedsAdministrator"));
        }

        return string.Join(Environment.NewLine, lines);
    }

    private async Task ExportTaskAsync(nint owner, TaskRecord task)
    {
        string? path = CommonFileDialogs.ShowSave(
            owner,
            TaskschdStrings.Commands("ExportTitle"),
            [(TaskschdStrings.Commands("FilterXml"), "*.xml"), (TaskschdStrings.Commands("FilterAll"), "*.*")],
            TaskCommands.FileName(task.Name),
            "xml");
        if (path is null)
        {
            return;
        }

        ITaskManager manager = _manager;
        await TryChangeAsync(owner, "FailedExport", () => TaskFile.Write(path, manager.GetTask(task.Path).Xml), () => ShowNotice(Format("DoneExport", task.Name)));
    }

    private void StartNewFolder()
    {
        if (CanChange && _selectedFolder is { } parent)
        {
            StartChange(owner => CreateFolderAsync(owner, parent));
        }
    }

    private async Task CreateFolderAsync(nint owner, string parent)
    {
        var dialog = new NewFolderDialog(_manager, parent);
        _ = await dialog.ShowAsync(owner);
        if (dialog.CreatedName is { } name)
        {
            _openBranch = parent;
            ShowNotice(Format("DoneNewFolder", name));
            await RefreshTreeAsync();
        }
    }

    private void StartDeleteFolder()
    {
        if (CanDeleteFolder)
        {
            string folder = _selectedFolder!;
            StartChange(owner => DeleteFolderAsync(owner, folder));
        }
    }

    private async Task DeleteFolderAsync(nint owner, string folder)
    {
        if (!await AskAsync(owner, Format("QuestionDeleteFolder", TaskPaths.NameOf(folder))))
        {
            return;
        }

        ITaskManager manager = _manager;
        await TryChangeAsync(owner, "FailedDeleteFolder", () => manager.DeleteFolder(folder), () =>
        {
            _notice = Format("DoneDeleteFolder", TaskPaths.NameOf(folder));
            RevealFolder(TaskPaths.ParentOf(folder));
            RefreshTreeAsync().Forget("Task Scheduler folders");
        });
    }

    private void StartSetHistory(bool isEnabled)
    {
        if (CanChange)
        {
            StartChange(owner => SetHistoryAsync(owner, isEnabled));
        }
    }

    // The state is read again in every case, so the menu never shows what was only wanted (failure mode C13).
    private async Task SetHistoryAsync(nint owner, bool isEnabled)
    {
        ITaskManager manager = _manager;
        await TryChangeAsync(owner, "FailedHistory", () => manager.SetHistoryEnabled(isEnabled), () =>
        {
            _notice = TaskschdStrings.Commands(isEnabled ? "DoneEnableHistory" : "DoneDisableHistory");
            StartRefresh();
        });
        await RefreshHistoryStateAsync();
    }

    private async Task RefreshHistoryStateAsync()
    {
        ITaskManager manager = _manager;
        try
        {
            bool isEnabled = await Task.Run(manager.IsHistoryEnabled);
            if (ReferenceEquals(manager, _manager) && !_closed)
            {
                _isHistoryEnabled = isEnabled;
                SyncCommands();
            }
        }
        catch (TaskSchedulerException error)
        {
            Log.Warn($"The state of the task history could not be read (0x{error.ErrorCode:X8}).");
        }
    }

    /// <summary>Runs a change on a worker thread, then either the continuation or a message with the reason.</summary>
    private async Task TryChangeAsync(nint owner, string failedKey, Action change, Action done)
    {
        try
        {
            await Task.Run(change);
        }
        catch (Exception error) when (error is TaskSchedulerException or IOException or UnauthorizedAccessException)
        {
            string text = $"{TaskschdStrings.Commands(failedKey)} {DescribeChangeError(error)}";
            await ShowProblemAsync(owner, TaskErrorText.NeedsAdministrator(error) ? $"{text}{Environment.NewLine}{Environment.NewLine}{TaskschdStrings.Commands("NeedsAdministrator")}" : text);
            return;
        }

        done();
    }

    private static string DescribeChangeError(Exception error) => error switch
    {
        TaskSchedulerException { Operation: "DeleteFolder", ErrorCode: TaskErrorText.DirectoryNotEmpty } => TaskschdStrings.Commands("FolderNotEmpty"),
        TaskSchedulerException => TaskErrorText.Describe(error),
        _ => error.Message,
    };

    private void ShowNotice(string text) => Shell.StatusText = text;

    private Task<bool> ConfirmAsync(nint owner, string key, TaskRecord[] tasks) =>
        AskAsync(owner, tasks.Length == 1 ? Format(key, tasks[0].Name) : Format(key + "Many", tasks.Length));

    /// <summary>A question whose default answer is No (failure mode C2).</summary>
    private async Task<bool> AskAsync(nint owner, string text)
    {
        var question = new ClassicMessageBox(
            WindowTitle,
            text,
            ClassicMessageIcon.Warning,
            ClassicMessageButtons.YesNo,
            textAutomationId: "TaskschdQuestionText",
            isSecondaryDefault: true);
        _ = await question.ShowAsync(owner);
        return question.Result == ClassicMessageResult.Yes;
    }

    private async Task ShowProblemAsync(nint owner, string text)
    {
        var message = new ClassicMessageBox(
            WindowTitle,
            text,
            ClassicMessageIcon.Error,
            ClassicMessageButtons.Ok,
            textAutomationId: "TaskschdOperationErrorText",
            selectableText: true);
        _ = await message.ShowAsync(owner);
    }

    private static string Format(string key, params object[] values) => string.Format(CultureInfo.CurrentCulture, TaskschdStrings.Commands(key), values);
}
