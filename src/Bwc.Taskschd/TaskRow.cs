using Bwc.TaskScheduler;
using Bwc.UI.Console.List;
using Bwc.UI.Icons;

namespace Bwc.Taskschd;

/// <summary>One task with the texts of its row. It is made on a worker thread.</summary>
internal sealed record TaskRow(TaskRecord Task)
{
    private const int ClockIcon = 600;

    /// <summary>The clock of the classic console, read from the installed file.</summary>
    internal static readonly IconReference Icon = IconReference.FromModule(ModuleIcon.ById("miguiresource.dll", ClockIcon));

    internal string Triggers { get; private init; } = string.Empty;

    internal string Author { get; private init; } = string.Empty;

    internal TaskTime? Created { get; private init; }

    /// <summary>True when a trigger can still start the task (failure mode D3).</summary>
    internal bool IsActive { get; private init; }

    internal static TaskRow Read(TaskRecord task)
    {
        if (task.ErrorCode != 0)
        {
            return new TaskRow(task) { Triggers = TaskErrorText.Describe(task.ErrorCode) };
        }

        try
        {
            TaskDocument document = TaskDocument.Parse(task.Xml);
            return new TaskRow(task)
            {
                Triggers = TaskText.Triggers(document.Triggers),
                Author = document.Registration.AuthorText,
                Created = document.Registration.Created,
                IsActive = task.IsEnabled && document.Triggers.Any(trigger => CanStart(trigger, task.NextRun)),
            };
        }
        catch (TaskSchedulerException error)
        {
            return new TaskRow(task) { Triggers = TaskErrorText.Describe(error) };
        }
    }

    internal ConsoleListRow ToListRow() => new(
        TaskPaths.IsUnknown(Task.Path) ? TaskschdStrings.List("UnknownTask") : Task.Name,
        Task.ErrorCode == 0 ? TaskText.State(Task.State) : string.Empty,
        Triggers,
        TaskText.Time(Task.NextRun),
        TaskText.Time(Task.LastRun),
        Task.ErrorCode == 0 ? TaskText.Result(Task.LastResult) : string.Empty,
        Author,
        TaskText.Time(Created))
    {
        Tag = Task.Path,
        SmallIcon = Icon,
    };

    private static bool CanStart(TaskTrigger trigger, DateTime? nextRun)
    {
        bool isExpired = trigger.End?.Local is { } end && end < DateTime.Now;
        return trigger.IsEnabled && !isExpired && (trigger is not (TimeTrigger or CalendarTrigger) || nextRun is not null);
    }
}
