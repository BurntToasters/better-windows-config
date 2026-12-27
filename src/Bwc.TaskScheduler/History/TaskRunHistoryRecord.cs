using System.Globalization;

namespace Bwc.TaskScheduler.History;

/// <summary>How a run ended.</summary>
public enum TaskRunOutcome
{
    /// <summary>The log has a start and no end, and Windows does not list the instance.</summary>
    Unknown,
    Running,
    Succeeded,
    Stopped,
    Failed,
}

/// <summary>The runs of a period. OldestEvent is the start of the log, or null when the log is empty.</summary>
public sealed record TaskRunHistory(IReadOnlyList<TaskRunHistoryRecord> Runs, DateTime? OldestEvent);

/// <summary>One run in the history, with the time of its start.</summary>
public sealed record TaskRunHistoryRecord(string Path, TaskRunOutcome Outcome, DateTime Time)
{
    private const int Started = 100;
    private const int StartFailed = 101;
    private const int Completed = 102;
    private const int ActionStartFailed = 103;
    private const int Terminated = 111;

    /// <summary>The events that classic uses for "Task Status".</summary>
    private static readonly int[] RunEvents = [Started, StartFailed, Completed, ActionStartFailed, Terminated];

    // Schedule, event, registration, user, idle, startup, log on, session connect and disconnect, lock and unlock.
    private static readonly int[] TriggerEvents = [107, 108, 109, 110, 117, 118, 119, 120, 121, 122, 123, 124, 125];

    internal static readonly int[] EventIds = [.. RunEvents, .. TriggerEvents];

    public DateTime? Ended { get; init; }

    /// <summary>
    /// The number of the event that says why the task started, for example 107 for a schedule. 0 when it is not known.
    /// </summary>
    public int TriggerEventId { get; init; }

    /// <summary>The code of a failed start, or 0.</summary>
    public int ResultCode { get; init; }

    /// <summary>
    /// Makes one run of all events of an instance, and one of each start that failed without an instance. An instance without
    /// a start began before the period and is left out (taskschd-history.md, C).
    /// </summary>
    internal static IEnumerable<TaskRunHistoryRecord> FromEvents(IEnumerable<TaskEventRecord> events, IReadOnlySet<Guid> running) =>
        events.Where(item => EventIds.Contains(item.EventId))
            .GroupBy(item => Guid.TryParse(item.Field("InstanceId"), out Guid id) ? (id, 0L) : (Guid.Empty, item.RecordId))
            .Where(group => group.Any(item => item.EventId is Started or StartFailed))
            .Select(group => FromInstance([.. group.OrderBy(item => item.Time)], running.Contains(group.Key.Item1)));

    private static TaskRunHistoryRecord FromInstance(TaskEventRecord[] all, bool isRunning)
    {
        TaskEventRecord[] events = [.. all.Where(item => RunEvents.Contains(item.EventId))];
        TaskEventRecord? failure = events.LastOrDefault(item => item.EventId is StartFailed or ActionStartFailed);
        TaskEventRecord? end = events.LastOrDefault(item => item.EventId != Started);
        TaskRunOutcome outcome = true switch
        {
            _ when failure is not null => TaskRunOutcome.Failed,
            _ when events.Any(item => item.EventId == Terminated) => TaskRunOutcome.Stopped,
            _ when end is not null => TaskRunOutcome.Succeeded,
            _ when isRunning => TaskRunOutcome.Running,
            _ => TaskRunOutcome.Unknown,
        };
        TaskEventRecord first = events.FirstOrDefault(item => item.EventId == Started) ?? events[0];
        return new TaskRunHistoryRecord(first.Field("TaskName"), outcome, first.Time)
        {
            Ended = end?.Time,
            ResultCode = ReadCode(failure?.Field("ResultCode")),
            TriggerEventId = all.FirstOrDefault(item => TriggerEvents.Contains(item.EventId))?.EventId ?? 0,
        };
    }

    // Events hold a code as an unsigned number, or as a hexadecimal one.
    private static int ReadCode(string? text)
    {
        text ??= string.Empty;
        bool isHex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return uint.TryParse(isHex ? text[2..] : text, isHex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out uint code) ? unchecked((int)code) : 0;
    }
}
