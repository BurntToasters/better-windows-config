using Bwc.TaskScheduler;

namespace Bwc.Taskschd.Editor;

/// <summary>The durations that the lists of the editor offer. Every other one can be typed.</summary>
internal static class EditorPresets
{
    internal static readonly TimeSpan[] Delays = [Seconds(30), Minutes(1), Minutes(30), Hours(1), Hours(8), Days(1)];
    internal static readonly TimeSpan[] Intervals = [Minutes(5), Minutes(10), Minutes(15), Minutes(30), Hours(1)];
    internal static readonly TimeSpan[] Repetitions = [Minutes(15), Minutes(30), Hours(1), Hours(12), Days(1)];
    internal static readonly TimeSpan[] TriggerLimits = [Minutes(30), Hours(1), Hours(2), Hours(4), Hours(8), Hours(12), Days(1), Days(3)];
    internal static readonly TimeSpan[] TaskLimits = [Hours(1), Hours(2), Hours(4), Hours(8), Hours(12), Days(1), Days(3)];
    internal static readonly TimeSpan[] IdleTimes = [Minutes(1), Minutes(5), Minutes(10), Minutes(15), Minutes(30), Hours(1)];
    internal static readonly TimeSpan[] IdleWaits = [Minutes(1), Minutes(5), Minutes(10), Minutes(15), Minutes(30), Hours(1), Hours(2)];
    internal static readonly TimeSpan[] Restarts = [Minutes(1), Minutes(5), Minutes(10), Minutes(15), Minutes(30), Hours(1), Hours(2)];
    internal static readonly TimeSpan[] Deletions = [Days(30), Days(90), Days(180), Days(365)];

    internal static TaskDuration Of(TimeSpan time) => TaskDuration.From(time);

    internal static TimeSpan Seconds(int count) => TimeSpan.FromSeconds(count);

    internal static TimeSpan Minutes(int count) => TimeSpan.FromMinutes(count);

    internal static TimeSpan Hours(int count) => TimeSpan.FromHours(count);

    internal static TimeSpan Days(int count) => TimeSpan.FromDays(count);
}
