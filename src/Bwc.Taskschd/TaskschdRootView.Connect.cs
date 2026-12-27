using System.Globalization;
using Bwc.Core;
using Bwc.TaskScheduler;
using Bwc.UI.Dialogs;

namespace Bwc.Taskschd;

/// <summary>Connect to Another Computer, to view its tasks (docs/failure-modes/taskschd-view.md, E).</summary>
public sealed partial class TaskschdRootView
{
    private const int ConnectCommand = 63019;
#if BWC_E2E
    /// <summary>The name under which a test shows this computer as another one.</summary>
    private const string StandInVariable = "BWC_E2E_TASKSCHD_STAND_IN";
#endif

    private CancellationTokenSource? _connectCancellation;

    private string RootName => _manager.ComputerName is { } name ? Get("RootRemote", name) : TaskschdStrings.Get("RootLocal");

    private void StartConnect() => StartChange(ConnectAsync);

    private async Task ConnectAsync(nint owner)
    {
        var dialog = new ComputerChooserDialog("TaskschdConnect", ChooserTexts());
        if (!await dialog.ShowAsync(owner) || _closed)
        {
            return;
        }

        try
        {
            TaskManager candidate = Open(dialog.ComputerName);
            if (string.Equals(candidate.ComputerName, _manager.ComputerName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // The old computer stays until the new one has answered (failure mode E3).
            TaskFolderRecord? folders = await ReadFoldersAsync(owner, candidate);
            if (folders is not null && !_closed)
            {
                ShowComputer(candidate, folders);
            }
        }
        catch (TaskSchedulerException error)
        {
            await ShowProblemAsync(owner, Get("ConnectFailed", dialog.ComputerName ?? TaskschdStrings.Get("RootLocal"), TaskErrorText.Describe(error)));
        }
        catch (ArgumentException)
        {
            await ShowProblemAsync(owner, TaskschdStrings.Get("ConnectNameInvalid"));
        }
    }

    /// <summary>Another computer is always read-only. Every name of this computer opens this computer.</summary>
    private static TaskManager Open(string? name)
    {
#if BWC_E2E
        if (name is not null && name == Environment.GetEnvironmentVariable(StandInVariable))
        {
            return TaskManager.CreateStandIn(name);
        }
#endif
        var remote = new TaskManager(name, new DenyAllTaskWritePolicy());
        return remote.IsRemote ? remote : new TaskManager(null, TaskschdWritePolicy.Create());
    }

    private async Task<TaskFolderRecord?> ReadFoldersAsync(nint owner, TaskManager candidate)
    {
        using var cancellation = new CancellationTokenSource();
        _connectCancellation = cancellation;
        try
        {
            var texts = new CancellableReadTexts(
                TaskschdStrings.Get("ConnectTitle"),
                TaskschdStrings.Get("ConnectReading"),
                TaskschdStrings.Editor("Cancel"),
                Get("ConnectStatus", candidate.ComputerName ?? TaskschdStrings.Get("RootLocal")));
            return await CancellableRead.RunAsync(owner, texts, cancellation, candidate.GetFolders);
        }
        finally
        {
            _connectCancellation = null;
        }
    }

    /// <summary>
    /// Shows the start page of a computer. Both computers can have the same folders and tasks, so nothing of the old one stays.
    /// </summary>
    private void ShowComputer(TaskManager manager, TaskFolderRecord folders)
    {
        _treeLoad.Cancel();
        _listLoad.Cancel();
        _manager = manager;
        _folders = folders;
        _isHistoryEnabled = false;
        _selectedFolder = null;
        _loadedFolder = null;
        _pendingSelection = null;
        _listError = string.Empty;
        _tasks.Clear();
        _rows = [];
        _list.SetRows([]);
        _preview.Show(null, null);
        _home.Clear();
        Shell.TreeContent.SetRoots([]);
        ShowFolders(folders);
        ShowTreeError(string.Empty);
        ShowResultPane();
        _notice = manager.ComputerName is { } name ? Get("Connected", name) : string.Empty;
        StartRefresh();
        Log.Info(manager.IsRemote ? "Task Scheduler shows another computer, read-only." : "Task Scheduler shows this computer.");
    }

    private static ComputerChooserTexts ChooserTexts() => new(
        TaskschdStrings.Get("ConnectTitle"),
        TaskschdStrings.Get("ConnectPrompt"),
        TaskschdStrings.Get("ConnectLocal"),
        TaskschdStrings.Get("ConnectAnother"),
        TaskschdStrings.Get("ConnectComputer"),
        TaskschdStrings.Get("ConnectBrowse"),
        TaskschdStrings.Editor("Ok"),
        TaskschdStrings.Editor("Cancel"),
        TaskschdStrings.Get("ConnectNameRequired"),
        TaskschdStrings.Get("ConnectNameInvalid"));

    private static string Get(string key, params object[] values) => string.Format(CultureInfo.CurrentCulture, TaskschdStrings.Get(key), values);
}
