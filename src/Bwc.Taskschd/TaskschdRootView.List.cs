using System.Globalization;
using Bwc.Core;
using Bwc.TaskScheduler;
using Bwc.UI.Console.List;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Bwc.Taskschd;

/// <summary>The tasks of the selected folder and the preview below them.</summary>
public sealed partial class TaskschdRootView
{
    private static readonly TimeSpan RunningPollInterval = TimeSpan.FromSeconds(3);
    private readonly LoadSlot _listLoad = new();
    private readonly TextBlock _errorText = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 4, 6, 4) };
    private readonly Border _errorBar = new() { Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer _runningPoll = new() { Interval = RunningPollInterval };
    private readonly Dictionary<string, TaskRow> _tasks = new(StringComparer.OrdinalIgnoreCase);
    private List<TaskRow> _rows = [];
    private string? _loadedFolder;
    private string? _pendingSelection;
    private string _treeError = string.Empty;
    private string _listError = string.Empty;

    /// <summary>A text that the next summary of the list starts with.</summary>
    private string _notice = string.Empty;

    private IEnumerable<ConsoleListColumn> CreateColumns() =>
    [
        new ConsoleListColumn("name", TaskschdStrings.List("ColumnName"), 220),
        new ConsoleListColumn("status", TaskschdStrings.List("ColumnStatus"), 80),
        new ConsoleListColumn("triggers", TaskschdStrings.List("ColumnTriggers"), 240),
        new ConsoleListColumn("nextRun", TaskschdStrings.List("ColumnNextRun"), 140, comparer: ByValue(row => row.Task.NextRun)),
        new ConsoleListColumn("lastRun", TaskschdStrings.List("ColumnLastRun"), 140, comparer: ByValue(row => row.Task.LastRun)),
        new ConsoleListColumn("lastResult", TaskschdStrings.List("ColumnLastResult"), 200, comparer: ByValue(row => (uint?)row.Task.LastResult)),
        new ConsoleListColumn("author", TaskschdStrings.List("ColumnAuthor"), 140),
        new ConsoleListColumn("created", TaskschdStrings.List("ColumnCreated"), 140, comparer: ByValue(row => row.Created?.Local)),
    ];

    private void InitializeList()
    {
        _list.SetColumns(CreateColumns());
        _errorText.Foreground = (Brush)Application.Current.Resources["BwcWindowTextBrush"];
        AutomationProperties.SetAutomationId(_errorText, "TaskschdError");
        AutomationProperties.SetLiveSetting(_errorText, AutomationLiveSetting.Assertive);
        _errorBar.Child = _errorText;
        _errorBar.Background = (Brush)Application.Current.Resources["BwcFaceBrush"];
        _errorBar.BorderBrush = (Brush)Application.Current.Resources["BwcShadowBrush"];
        _errorBar.BorderThickness = new Thickness(0, 0, 0, 1);
        _list.SelectionChanged += (_, _) => ShowPreviewOfSelection();
        _runningPoll.Tick += (_, _) => StartList(isPoll: true);
    }

    /// <summary>Shows a folder, or the start page for null.</summary>
    private void SelectFolder(string? path)
    {
        if (path is not null && string.Equals(path, _loadedFolder, StringComparison.OrdinalIgnoreCase) && _selectedFolder is not null)
        {
            return;
        }

        _selectedFolder = path;
        _loadedFolder = null;
        _listError = string.Empty;
        _tasks.Clear();
        _list.SetRows([]);
        ShowErrors();
        ShowResultPane();
        StartResult();
    }

    /// <summary>Selects a task in its folder, for example from the start page.</summary>
    private void OpenTask(string path)
    {
        string folder = TaskPaths.ParentOf(path);
        _pendingSelection = path;
        if (string.Equals(folder, _loadedFolder, StringComparison.OrdinalIgnoreCase))
        {
            SelectPendingTask();
        }
        else
        {
            RevealFolder(folder);
        }

        _list.FocusList();
    }

    private void StartResult()
    {
        if (_selectedFolder is null)
        {
            _listLoad.Cancel();
            _runningPoll.Stop();
            Shell.StatusText = _notice;
            _notice = string.Empty;
            _home.Refresh(_manager, _settings.ShowHiddenTasks);
        }
        else
        {
            StartList(isPoll: false);
        }
    }

    private void StartList(bool isPoll)
    {
        if (_selectedFolder is { } folder && !_closed && !(isPoll && _listLoad.IsLoading))
        {
            RefreshListAsync(folder, isPoll).Forget("Task Scheduler list");
        }
    }

    private async Task RefreshListAsync(string folder, bool isPoll)
    {
        CancellationToken token = _listLoad.Begin();
        ITaskManager manager = _manager;
        if (!isPoll)
        {
            Shell.StatusText = TaskschdStrings.List("Loading");
        }

        try
        {
            List<TaskRow> rows = await Task.Run(() => manager.GetTasks(folder, token).Select(TaskRow.Read).ToList(), CancellationToken.None);
            bool isSame = isPoll && rows.SequenceEqual(_rows);
            if (!token.IsCancellationRequested && !_closed && !isSame)
            {
                ShowTasks(folder, rows);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or TaskSchedulerException)
        {
            // The rows of an earlier read stay below the error (failure mode A5).
            if (!token.IsCancellationRequested && !_closed)
            {
                _runningPoll.Stop();
                _listError = string.Format(
                    CultureInfo.CurrentCulture,
                    TaskschdStrings.List(_loadedFolder is null ? "Failed" : "FailedOldRows"),
                    TaskErrorText.Describe(error));
                ShowErrors();
                Shell.StatusText = string.Empty;
            }
        }
        finally
        {
            _listLoad.End(token);
        }
    }

    private void ShowTasks(string folder, List<TaskRow> rows)
    {
        _rows = rows;
        _tasks.Clear();
        foreach (TaskRow row in rows.Where(row => _settings.ShowHiddenTasks || !row.Task.IsHidden))
        {
            _tasks[row.Task.Path] = row;
        }

        bool isRefresh = _loadedFolder is not null;
        _loadedFolder = folder;
        _listError = string.Empty;
        ShowErrors();
        _list.SetRows(_tasks.Values.OrderBy(row => row.Task.Name, StringComparer.CurrentCultureIgnoreCase).Select(row => row.ToListRow()), keepSelectionByTag: isRefresh);
        SelectPendingTask();
        ShowPreviewOfSelection();
        SyncCommands();

        int hidden = rows.Count - _tasks.Count;
        string summary = string.Format(CultureInfo.CurrentCulture, TaskschdStrings.List(hidden > 0 ? "CountWithHidden" : "Count"), _tasks.Count, hidden);
        Shell.StatusText = _notice.Length > 0 ? $"{_notice} {summary}" : summary;
        _notice = string.Empty;
        if (_tasks.Values.Any(row => row.Task.State is TaskRunState.Running or TaskRunState.Queued))
        {
            _runningPoll.Start();
        }
        else
        {
            _runningPoll.Stop();
        }
    }

    private void SelectPendingTask()
    {
        string? path = _pendingSelection;
        _pendingSelection = null;
        ConsoleListRow? row = path is null ? null : _list.Rows.FirstOrDefault(row => string.Equals((string)row.Tag!, path, StringComparison.OrdinalIgnoreCase));
        if (row is not null)
        {
            _list.SelectIndex(_list.Rows.ToList().IndexOf(row), focus: true);
        }
        else if (path is not null)
        {
            _notice = string.Format(CultureInfo.CurrentCulture, TaskschdStrings.List("TaskGone"), TaskPaths.NameOf(path));
        }
    }

    private void ShowPreviewOfSelection()
    {
        TaskRow? row = _settings.ShowPreview && _list.SelectedRows is [{ Tag: string path }] ? _tasks.GetValueOrDefault(path) : null;
        _preview.Show(row is null ? null : _manager, row?.Task);
    }

    private void ShowTreeError(string text)
    {
        _treeError = text;
        ShowErrors();
    }

    private void ShowErrors()
    {
        string text = string.Join(Environment.NewLine, new[] { _treeError, _listError }.Where(part => part.Length > 0));
        _errorText.Text = text;
        AutomationProperties.SetName(_errorText, text);
        _errorBar.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Sorts by a value. A task without the value comes first, and equal ones stay in the order of their names (B3).
    /// </summary>
    private Comparer<ConsoleListRow> ByValue<T>(Func<TaskRow, T?> value)
        where T : struct => Comparer<ConsoleListRow>.Create((left, right) => Nullable.Compare(Value(left, value), Value(right, value)));

    private T? Value<T>(ConsoleListRow row, Func<TaskRow, T?> value)
        where T : struct => _tasks.TryGetValue((string)row.Tag!, out TaskRow? task) ? value(task) : null;
}
