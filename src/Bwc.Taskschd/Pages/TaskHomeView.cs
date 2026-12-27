using System.Globalization;
using Bwc.Core;
using Bwc.TaskScheduler;
using Bwc.TaskScheduler.History;
using Bwc.UI.Console.List;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Bwc.Taskschd.Pages.PageLayout;

namespace Bwc.Taskschd.Pages;

/// <summary>
/// The start page: what the tool is for, the runs of a period, and the tasks that will start. Its two reads are
/// independent, so an error of one leaves the other (failure modes D1 to D3).
/// </summary>
internal sealed class TaskHomeView : UserControl
{
    private const int RefreshCommand = 101;
    private static readonly TimeSpan[] Periods = [TimeSpan.FromHours(1), TimeSpan.FromDays(1), TimeSpan.FromDays(7), TimeSpan.FromDays(30)];
    private readonly ClassicPageView _page;
    private readonly LoadSlot _runsLoad = new();
    private readonly LoadSlot _activeLoad = new();
    private readonly ConsoleList _runs;
    private readonly ConsoleList _active;
    private readonly ComboBox _period;
    private Dictionary<string, TaskRow> _activeTasks = new(StringComparer.OrdinalIgnoreCase);
    private ITaskManager? _manager;
    private bool _showsHidden;

    internal TaskHomeView()
    {
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        _page = new ClassicPageView("TaskschdHome", Text("Title"), [CreateTemplate()], OnCommand);
        Content = _page;

        _runs = _page.PageControl<ClassicDetailList>("HomeRuns").List;
        _runs.HasIcons = false;
        _runs.SetColumns(
        [
            new ConsoleListColumn("task", Text("ColumnTask"), 200),
            new ConsoleListColumn("result", Text("ColumnResult"), 130),
            new ConsoleListColumn("start", Text("ColumnStart"), 150, comparer: RunOrder(run => run.Time)),
            new ConsoleListColumn("end", Text("ColumnEnd"), 150, comparer: RunOrder(run => run.Ended)),
            new ConsoleListColumn("trigger", Text("ColumnTriggeredBy"), 150),
        ]);
        _runs.Sort("start", ConsoleListSortDirection.Descending);
        _active = _page.PageControl<ClassicDetailList>("HomeActive").List;
        _active.SetColumns(
        [
            new ConsoleListColumn("task", Text("ColumnTask"), 200),
            new ConsoleListColumn("next", Text("ColumnNextRun"), 150, comparer: Comparer<ConsoleListRow>.Create((left, right) => Nullable.Compare(NextRun(left), NextRun(right)))),
            new ConsoleListColumn("triggers", Text("ColumnTriggers"), 230),
            new ConsoleListColumn("location", Text("ColumnLocation"), 200),
        ]);
        _active.ItemActivated += (_, args) => TaskActivated?.Invoke(this, (string)args.Row.Tag!);
        _runs.ItemActivated += (_, args) => TaskActivated?.Invoke(this, ((TaskRunHistoryRecord)args.Row.Tag!).Path);

        _period = _page.PageControl<ComboBox>("HomePeriod");
        foreach (string key in (string[])["PeriodHour", "PeriodDay", "PeriodWeek", "PeriodMonth"])
        {
            _period.Items.Add(Text(key));
        }

        _period.SelectedIndex = 1;
        _period.SelectionChanged += (_, _) => StartRuns();
    }

    /// <summary>Raised with the path of a task that the user opened.</summary>
    internal event EventHandler<string>? TaskActivated;

    internal IReadOnlyList<Control> FocusStops() => _page.FocusStops();

    internal void Refresh(ITaskManager manager, bool showsHidden)
    {
        _manager = manager;
        _showsHidden = showsHidden;
        StartRuns();
        ReadActiveAsync(manager).Forget("Task Scheduler active tasks");
    }

    /// <summary>Removes everything that was read, before another computer shows.</summary>
    internal void Clear()
    {
        Stop();
        _runs.SetRows([]);
        _active.SetRows([]);
        _activeTasks = [];
        SetText("HomeRefreshed", " ");
    }

    internal void Stop()
    {
        _runsLoad.Cancel();
        _activeLoad.Cancel();
    }

    private static ClassicPropertySheetPageDefinition CreateTemplate() => Page(
        Text("Title"),
        "WinForms TaskHomeMainControl",
        600,
        566,
        Label("HomeTitle", Text("Title"), 9, 8, 480) with { GrowsInWidth = true },
        Group("HomeOverviewGroup", Text("OverviewTitle"), 9, 32, 582, 118) with { GrowsInWidth = true },
        Label("HomeOverview", Text("Overview"), 20, 50, 560, 94) with { GrowsInWidth = true },
        Group("HomeRunsGroup", Text("RunsTitle"), 9, 156, 582, 200) with { GrowsInWidth = true },
        Label("HomePeriodLabel", Text("RunsPeriod"), 20, 178, 380),
        Control(ClassicControlKind.ComboBox, 0, "HomePeriod", Text("RunsPeriod"), 410, 174, 170, 23) with { TabStop = true },
        Label("HomeRunsStatus", " ", 20, 202, 560) with { GrowsInWidth = true },
        List("HomeRuns", Text("RunsTitle"), 20, 224, 560, 122) with { GrowsInWidth = true },
        Group("HomeActiveGroup", Text("ActiveTitle"), 9, 362, 582, 160) with { GrowsInWidth = true, GrowsInHeight = true },
        Label("HomeActiveText", Text("ActiveText"), 20, 380, 560) with { GrowsInWidth = true },
        Label("HomeActiveStatus", " ", 20, 398, 560) with { GrowsInWidth = true },
        List("HomeActive", Text("ActiveTitle"), 20, 418, 560, 94) with { GrowsInWidth = true, GrowsInHeight = true },
        Label("HomeRefreshed", " ", 9, 538, 460),
        Button(RefreshCommand, "HomeRefresh", Text("Refresh"), 506, 532, 85));

    private static Comparer<ConsoleListRow> RunOrder(Func<TaskRunHistoryRecord, DateTime?> key) =>
        Comparer<ConsoleListRow>.Create((left, right) => Nullable.Compare(key((TaskRunHistoryRecord)left.Tag!), key((TaskRunHistoryRecord)right.Tag!)));

    private static string Text(string key) => TaskschdStrings.Home(key);

    private static string Format(string key, params object[] values) => string.Format(CultureInfo.CurrentCulture, Text(key), values);

    private static ConsoleListRow CreateRow(TaskRunHistoryRecord run) =>
        new(TaskPaths.NameOf(run.Path), TaskText.Outcome(run), TaskText.Time(run.Time), TaskText.Time(run.Ended), TaskText.TriggeredBy(run.TriggerEventId)) { Tag = run };

    private DateTime? NextRun(ConsoleListRow row) => _activeTasks.GetValueOrDefault((string)row.Tag!)?.Task.NextRun;

    private void OnCommand(int id)
    {
        if (id == RefreshCommand && _manager is { } manager)
        {
            Refresh(manager, _showsHidden);
        }
    }

    private void StartRuns()
    {
        if (_manager is { } manager)
        {
            ReadRunsAsync(manager, Periods[Math.Max(0, _period.SelectedIndex)]).Forget("Task Scheduler task status");
        }
    }

    private async Task ReadRunsAsync(ITaskManager manager, TimeSpan period)
    {
        CancellationToken token = _runsLoad.Begin();
        SetText("HomeRunsStatus", Text("Loading"));
        try
        {
            (TaskRunHistory history, bool isEnabled) = await Task.Run(() => (manager.GetRunHistory(period, token), manager.IsHistoryEnabled()), CancellationToken.None);
            if (token.IsCancellationRequested)
            {
                return;
            }

            _runs.SetRows(history.Runs.Select(CreateRow), keepSelectionByTag: true);
            SetText("HomeRunsStatus", RunsSummary(history, isEnabled, DateTime.Now - period));
            SetText("HomeRefreshed", Format("Refreshed", TaskText.Time(DateTime.Now)));
        }
        catch (Exception error) when (error is OperationCanceledException or TaskSchedulerException)
        {
            if (!token.IsCancellationRequested)
            {
                _runs.SetRows([]);
                SetText("HomeRunsStatus", Format("RunsFailed", TaskErrorText.Describe(error)));
            }
        }
        finally
        {
            _runsLoad.End(token);
        }
    }

    // While history is off there are no totals, because they would be wrong (taskschd-history.md, C5 and C6).
    private static string RunsSummary(TaskRunHistory history, bool isEnabled, DateTime periodStart)
    {
        if (!isEnabled)
        {
            return Text("RunsOff");
        }

        int Count(TaskRunOutcome outcome) => history.Runs.Count(run => run.Outcome == outcome);
        string text = Format(
            "RunsSummary",
            history.Runs.Count,
            Count(TaskRunOutcome.Running),
            Count(TaskRunOutcome.Succeeded),
            Count(TaskRunOutcome.Stopped),
            Count(TaskRunOutcome.Failed));
        return history.OldestEvent is { } oldest && oldest > periodStart ? $"{text} {Format("RunsSince", TaskText.Time(oldest))}" : text;
    }

    private async Task ReadActiveAsync(ITaskManager manager)
    {
        CancellationToken token = _activeLoad.Begin();
        bool showsHidden = _showsHidden;
        SetText("HomeActiveStatus", Text("Loading"));
        try
        {
            (List<TaskRow> rows, int unread) = await Task.Run(() => ReadActive(manager, showsHidden, token), CancellationToken.None);
            if (token.IsCancellationRequested)
            {
                return;
            }

            _activeTasks = rows.ToDictionary(row => row.Task.Path, StringComparer.OrdinalIgnoreCase);
            _active.SetRows(
                rows.Select(row => new ConsoleListRow(row.Task.Name, TaskText.Time(row.Task.NextRun), row.Triggers, TaskPaths.ParentOf(row.Task.Path)) { Tag = row.Task.Path, SmallIcon = TaskRow.Icon }),
                keepSelectionByTag: true);
            string summary = Format("ActiveSummary", rows.Count);
            SetText("HomeActiveStatus", unread == 0 ? summary : $"{summary} {Format("ActiveUnread", unread)}");
            SetText("HomeRefreshed", Format("Refreshed", TaskText.Time(DateTime.Now)));
        }
        catch (Exception error) when (error is OperationCanceledException or TaskSchedulerException)
        {
            if (!token.IsCancellationRequested)
            {
                SetText("HomeActiveStatus", Format("ActiveFailed", TaskErrorText.Describe(error)));
            }
        }
        finally
        {
            _activeLoad.End(token);
        }
    }

    /// <summary>The active tasks, and how many folders and tasks could not be read (failure mode D1a).</summary>
    private static (List<TaskRow> Rows, int Unread) ReadActive(ITaskManager manager, bool showsHidden, CancellationToken token)
    {
        var rows = new List<TaskRow>();
        int unread = 0;
        var open = new Stack<TaskFolderRecord>([manager.GetFolders(token)]);
        while (open.TryPop(out TaskFolderRecord? folder))
        {
            token.ThrowIfCancellationRequested();
            bool isRead = folder.ErrorCode == 0;
            if (ReadFolder(manager, folder.Path, token) is { } tasks)
            {
                unread += tasks.Count(task => task.ErrorCode != 0);
                rows.AddRange(tasks
                    .Where(task => task.IsEnabled && (showsHidden || !task.IsHidden))
                    .Select(TaskRow.Read)
                    .Where(row => row.IsActive));
            }
            else
            {
                isRead = false;
            }

            unread += isRead ? 0 : 1;

            foreach (TaskFolderRecord child in folder.Folders)
            {
                open.Push(child);
            }
        }

        return (rows, unread);
    }

    // Null for a folder that this user may not read. One that was deleted meanwhile has no tasks. Any other error, for
    // example a lost connection, is an error of the whole list.
    private static IReadOnlyList<TaskRecord>? ReadFolder(ITaskManager manager, string path, CancellationToken token)
    {
        try
        {
            return manager.GetTasks(path, token);
        }
        catch (TaskSchedulerException error) when (path != TaskPaths.Root && TaskErrorText.IsAccessDenied(error))
        {
            return null;
        }
        catch (TaskSchedulerException error) when (path != TaskPaths.Root && TaskErrorText.IsNotFound(error))
        {
            return [];
        }
    }

    private void SetText(string id, string text) => _page.SetPageText(id, text);
}
