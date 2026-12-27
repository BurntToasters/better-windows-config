using System.Globalization;
using Bwc.Core;
using Bwc.TaskScheduler;
using Bwc.TaskScheduler.History;
using Bwc.UI.Console.List;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Taskschd.Pages;

/// <summary>
/// The events of one task, the newest first, and the text of the selected one. The preview and the property sheet use it.
/// The events are read in parts, and nothing is read until <see cref="Show"/> (docs/failure-modes/taskschd-history.md).
/// </summary>
internal sealed class TaskHistoryPage
{
    private const int EventsPerRead = 100;
    private const int MaxEvents = 1000;
    private readonly LoadSlot _load = new();
    private readonly IClassicPageHost _host;
    private readonly string _statusId;
    private readonly ConsoleList _list;
    private readonly TextBox _event;
    private string? _path;

    internal TaskHistoryPage(IClassicPageHost host, string listId, string statusId, string eventId)
    {
        _host = host;
        _statusId = statusId;
        _event = host.PageControl<TextBox>(eventId);
        _list = host.PageControl<ClassicDetailList>(listId).List;
        _list.HasIcons = false;
        _list.SetColumns(
        [
            new ConsoleListColumn("level", TaskschdStrings.Page("ColumnLevel"), 90),
            new ConsoleListColumn("time", TaskschdStrings.Page("ColumnTime"), 150, comparer: EventOrder(item => item.RecordId)),
            new ConsoleListColumn("id", TaskschdStrings.Page("ColumnEventId"), 60, comparer: EventOrder(item => item.EventId)),
            new ConsoleListColumn("category", TaskschdStrings.Page("ColumnCategory"), 170),
            new ConsoleListColumn("opcode", TaskschdStrings.Page("ColumnOpcode"), 110),
            new ConsoleListColumn("correlation", TaskschdStrings.Page("ColumnCorrelation"), 250),
        ]);
        _list.SelectionChanged += (_, _) => ShowEvent();
    }

    /// <summary>Raised after the state of the log was read: on or off.</summary>
    internal event EventHandler<bool>? StateRead;

    /// <summary>Reads the events of a task, unless they are there already.</summary>
    internal void Show(ITaskManager manager, string path)
    {
        if (_path != path)
        {
            _path = path;
            ReadAsync(manager, path).Forget("Task Scheduler history");
        }
    }

    /// <summary>Lets the next <see cref="Show"/> read again.</summary>
    internal void Forget() => _path = null;

    internal void Clear()
    {
        _load.Cancel();
        _path = null;
        _list.SetRows([]);
        SetStatus(" ");
        ShowEvent();
    }

    internal void Stop() => _load.Cancel();

    private static Comparer<ConsoleListRow> EventOrder(Func<TaskEventRecord, long> key) =>
        Comparer<ConsoleListRow>.Create((left, right) => key(((EventTag)left.Tag!).Record).CompareTo(key(((EventTag)right.Tag!).Record)));

    private static ConsoleListRow CreateRow(TaskEventRecord item) => new(
        item.LevelText.Length > 0 ? item.LevelText : item.Level.ToString(CultureInfo.CurrentCulture),
        TaskText.Time(item.Time),
        item.EventId.ToString(CultureInfo.CurrentCulture),
        item.Category,
        item.OpcodeText,
        item.ActivityId?.ToString() ?? string.Empty)
    {
        Tag = new EventTag(item.RecordId, item),
    };

    private async Task ReadAsync(ITaskManager manager, string path)
    {
        CancellationToken token = _load.Begin();
        ITaskHistory? history = null;
        var events = new List<TaskEventRecord>();
        SetStatus(TaskschdStrings.Page("HistoryLoading"));
        try
        {
            (history, bool isEnabled) = await Task.Run(() => (manager.OpenHistory(path), manager.IsHistoryEnabled()), CancellationToken.None);
            bool isEnd = false;
            while (!token.IsCancellationRequested && !isEnd && events.Count < MaxEvents)
            {
                ITaskHistory open = history;
                IReadOnlyList<TaskEventRecord> next = await Task.Run(() => open.ReadNext(EventsPerRead, token), CancellationToken.None);
                if (token.IsCancellationRequested)
                {
                    return;
                }

                isEnd = next.Count < EventsPerRead;
                events.AddRange(next);
                _list.SetRows(events.Select(CreateRow), keepSelectionByTag: true);
                StateRead?.Invoke(this, isEnabled);
                SetStatus(Summary(events.Count, isEnabled, isEnd));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (TaskSchedulerException error) when (!token.IsCancellationRequested)
        {
            _path = null;
            SetStatus(string.Format(CultureInfo.CurrentCulture, TaskschdStrings.Page("HistoryFailed"), TaskErrorText.Describe(error)));
        }
        catch (TaskSchedulerException)
        {
            // The user is already at another task.
        }
        finally
        {
            _load.End(token);
            if (history is { } open)
            {
                await Task.Run(open.Dispose, CancellationToken.None);
            }
        }
    }

    private static string Summary(int count, bool isEnabled, bool isEnd)
    {
        string text = string.Format(CultureInfo.CurrentCulture, TaskschdStrings.Page(isEnd ? "HistoryCount" : "HistoryNewest"), count);
        return isEnabled ? text : $"{TaskschdStrings.Page("HistoryOff")} {text}";
    }

    private void SetStatus(string text) => _host.SetPageText(_statusId, text);

    private void ShowEvent() => _event.Text = _list.SelectedRows is [{ Tag: EventTag tag }, ..] ? EventText(tag.Record) : string.Empty;

    // The message, or the values of the event when Windows has no message for it (taskschd-history.md, B5).
    private static string EventText(TaskEventRecord item) => item.Message.Length > 0
        ? item.Message
        : string.Join(Environment.NewLine, item.Fields.Select(field => $"{field.Key}: {field.Value}"));

    /// <summary>Two rows are the same event when their number in the log is the same.</summary>
    private sealed record EventTag(long RecordId, TaskEventRecord Record)
    {
        public bool Equals(EventTag? other) => other?.RecordId == RecordId;

        public override int GetHashCode() => RecordId.GetHashCode();

        public override string ToString() => RecordId.ToString(CultureInfo.InvariantCulture);
    }
}
