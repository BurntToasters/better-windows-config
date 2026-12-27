using System.Globalization;
using Bwc.Core;
using Bwc.Taskschd.Pages;
using Bwc.TaskScheduler;
using Bwc.UI.Console.List;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Bwc.Taskschd.Pages.PageLayout;

namespace Bwc.Taskschd;

/// <summary>"All Running Tasks": the instances that Windows shows to this user (failure mode D4).</summary>
internal sealed class RunningTasksDialog : ClassicDialog
{
    private const int CloseCommand = 2;
    private const int RefreshCommand = 101;
    private const int EndCommand = 102;
    private readonly ITaskManager _manager;
    private readonly LoadSlot _load = new();
    private readonly ConsoleList _list;
    private readonly TextBlock _status;
    private bool _isEnding;

    internal RunningTasksDialog(ITaskManager manager)
        : base(Template())
    {
        _manager = manager;
        _status = RequireControl<TextBlock>("RunningStatus");
        _list = RequireControl<ClassicDetailList>("RunningTasks").List;
        _list.SelectionChanged += (_, _) => SyncEnd();
        _list.SetColumns(
        [
            new ConsoleListColumn("task", Text("ColumnTask"), 150),
            new ConsoleListColumn("started", Text("ColumnStarted"), 130, comparer: ByStart(1)),
            new ConsoleListColumn("duration", Text("ColumnDuration"), 80, comparer: ByStart(-1)),
            new ConsoleListColumn("action", Text("ColumnCurrentAction"), 110),
            new ConsoleListColumn("folder", Text("ColumnFolder"), 150),
        ]);
    }

    protected override void OnDialogLoaded()
    {
        _ = _list.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        SyncEnd();
        RefreshAsync().Forget("Task Scheduler running tasks");
    }

    protected override void OnDialogWindowClosed()
    {
        _load.Cancel();
        base.OnDialogWindowClosed();
    }

    protected override void OnCommand(int id, string automationId)
    {
        if (id == RefreshCommand)
        {
            RefreshAsync().Forget("Task Scheduler running tasks");
            return;
        }

        if (id == EndCommand)
        {
            EndSelectedAsync().Forget("Task Scheduler end of instances");
            return;
        }

        base.OnCommand(id, automationId);
    }

    private static ClassicDialogDefinition Template() => Form(
        Text("Title"),
        "WinForms TaskInstancesDialog",
        561,
        419,
        List("RunningTasks", Text("Title"), 12, 12, 537, 315),
        Label("RunningStatus", " ", 12, 340, 440),
        Button(EndCommand, "RunningEnd", TaskschdStrings.Text("RunningEnd"), 312, 380, 75, 26),
        Button(RefreshCommand, "RunningRefresh", TaskschdStrings.Text("RunningRefresh"), 393, 380, 75, 26),
        Button(CloseCommand, "RunningClose", TaskschdStrings.Text("RunningClose"), 474, 380, 75, 26));

    private static string Text(string key) => TaskschdStrings.Text("Running" + key);

    private static Comparer<ConsoleListRow> ByStart(int direction) => Comparer<ConsoleListRow>.Create(
        (left, right) => direction * Nullable.Compare(((InstanceTag)left.Tag!).Task.Started, ((InstanceTag)right.Tag!).Task.Started));

    private static ConsoleListRow CreateRow(RunningTaskRecord task, DateTime now) => new(
        task.Name,
        TaskText.Time(task.Started),
        task.Started is { } started && started <= now ? Elapsed(now - started) : string.Empty,
        task.CurrentAction,
        TaskPaths.ParentOf(task.Path))
    {
        Tag = new InstanceTag(task.InstanceId, task),
        SmallIcon = TaskRow.Icon,
    };

    private static string Elapsed(TimeSpan time) => time.ToString(time.Days > 0 ? @"d\.hh\:mm\:ss" : @"hh\:mm\:ss", CultureInfo.InvariantCulture);

    private async Task RefreshAsync()
    {
        CancellationToken token = _load.Begin();
        try
        {
            IReadOnlyList<RunningTaskRecord> tasks = await Task.Run(() => _manager.GetRunningTasks(token), CancellationToken.None);
            if (!token.IsCancellationRequested)
            {
                DateTime now = DateTime.Now;
                _list.SetRows(tasks.OrderBy(task => task.Name, StringComparer.CurrentCultureIgnoreCase).Select(task => CreateRow(task, now)), keepSelectionByTag: true);
                SetStatus(string.Format(CultureInfo.CurrentCulture, Text("Count"), tasks.Count));
            }
        }
        catch (Exception error) when (error is OperationCanceledException or TaskSchedulerException)
        {
            if (!token.IsCancellationRequested)
            {
                SetStatus(TaskErrorText.Describe(error));
            }
        }
        finally
        {
            _load.End(token);
        }
    }

    private void SyncEnd() => SetControlEnabled("RunningEnd", !_isEnding && !_manager.IsRemote && _list.SelectedRows.Count > 0);

    private async Task EndSelectedAsync()
    {
        RunningTaskRecord[] tasks = [.. _list.SelectedRows.Select(row => ((InstanceTag)row.Tag!).Task)];
        if (_isEnding || tasks.Length == 0)
        {
            return;
        }

        _isEnding = true;
        SyncEnd();
        try
        {
            string question = tasks.Length == 1
                ? string.Format(CultureInfo.CurrentCulture, TaskschdStrings.Commands("QuestionEndInstance"), tasks[0].Name)
                : string.Format(CultureInfo.CurrentCulture, TaskschdStrings.Commands("QuestionEndInstances"), tasks.Length);
            var box = new ClassicMessageBox(Title, question, ClassicMessageIcon.Warning, ClassicMessageButtons.YesNo, textAutomationId: "TaskschdQuestionText", isSecondaryDefault: true);
            _ = await box.ShowAsync(DialogWindowHandle);
            if (box.Result == ClassicMessageResult.Yes)
            {
                string[] problems = await Task.Run(() => tasks.Select(End).OfType<string>().ToArray());
                await RefreshAsync();
                if (problems.Length > 0)
                {
                    var message = new ClassicMessageBox(Title, string.Join(Environment.NewLine, problems), ClassicMessageIcon.Error, ClassicMessageButtons.Ok, textAutomationId: "TaskschdOperationErrorText");
                    _ = await message.ShowAsync(DialogWindowHandle);
                }
            }
        }
        finally
        {
            _isEnding = false;
            SyncEnd();
        }
    }

    /// <summary>Ends one instance and returns the problem, or null when it ended.</summary>
    private string? End(RunningTaskRecord task)
    {
        try
        {
            return _manager.StopInstance(task.InstanceId) ? null : $"{task.Name}: {TaskschdStrings.Commands("StillRunning")}";
        }
        catch (TaskSchedulerException error)
        {
            return $"{task.Name}: {TaskErrorText.Describe(error)}";
        }
    }

    private void SetStatus(string text) => SetStaticText(_status, text);

    /// <summary>Two rows are the same instance when their id is the same.</summary>
    private sealed record InstanceTag(Guid Id, RunningTaskRecord Task)
    {
        public bool Equals(InstanceTag? other) => other?.Id == Id;

        public override int GetHashCode() => Id.GetHashCode();

        public override string ToString() => Id.ToString();
    }
}
