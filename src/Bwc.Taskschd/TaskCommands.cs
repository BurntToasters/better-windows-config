using Bwc.TaskScheduler;

namespace Bwc.Taskschd;

/// <summary>What can be done with selected tasks. The names are the keys of their texts.</summary>
internal enum TaskCommand
{
    Run,
    End,
    Enable,
    Disable,
    Export,
    Properties,
    Delete,
}

/// <summary>
/// The one place that decides which command works for a selection. Menu, context menu and keyboard use it
/// (failure mode C1).
/// </summary>
internal static class TaskCommands
{
    /// <summary>The tasks of the selection that a command applies to. None means that the command is not available.</summary>
    internal static TaskRecord[] Targets(TaskCommand command, IReadOnlyList<TaskRecord> selected, bool isReadOnly) => command switch
    {
        TaskCommand.Export => selected is [{ ErrorCode: 0 } single] ? [single] : [],
        // On another computer the properties open without OK.
        TaskCommand.Properties => selected is [{ ErrorCode: 0 } single] ? [single] : [],
        _ when isReadOnly => [],
        TaskCommand.Delete => [.. selected.Where(task => !TaskPaths.IsUnknown(task.Path))],
        TaskCommand.Run => [.. selected.Where(task => task is { ErrorCode: 0, IsEnabled: true })],
        TaskCommand.End => [.. selected.Where(CanRunOrEnd)],
        TaskCommand.Enable => [.. selected.Where(task => task is { ErrorCode: 0, IsEnabled: false })],
        TaskCommand.Disable => [.. selected.Where(task => task is { ErrorCode: 0, IsEnabled: true })],
        _ => throw new ArgumentOutOfRangeException(nameof(command)),
    };

    /// <summary>
    /// True for a task that is enabled or runs. The state in the list can be old, so End does not depend on it alone
    /// (failure mode C15).
    /// </summary>
    internal static bool CanRunOrEnd(TaskRecord task) =>
        task is { ErrorCode: 0, IsEnabled: true } or { ErrorCode: 0, State: TaskRunState.Running or TaskRunState.Queued };

    /// <summary>Runs a command for one task on a worker thread. Problem is null when it worked.</summary>
    internal static TaskOutcome Execute(ITaskManager manager, TaskCommand command, TaskRecord task)
    {
        try
        {
            switch (command)
            {
                case TaskCommand.Run:
                    return new TaskOutcome(task, manager.Run(task.Path) ? null : TaskschdStrings.Commands("NotStarted"));
                case TaskCommand.End:
                    return new TaskOutcome(task, manager.Stop(task.Path) ? null : TaskschdStrings.Commands("StillRunning"));
                case TaskCommand.Enable or TaskCommand.Disable:
                    _ = manager.SetEnabled(task.Path, command == TaskCommand.Enable);
                    return new TaskOutcome(task, null);
                case TaskCommand.Delete:
                    return new TaskOutcome(task, null) { ProgramGoesOn = manager.Delete(task.Path) };
                default:
                    throw new ArgumentOutOfRangeException(nameof(command));
            }
        }
        catch (TaskSchedulerException error)
        {
            return new TaskOutcome(task, TaskErrorText.Describe(error), TaskErrorText.NeedsAdministrator(error));
        }
    }

    /// <summary>A file name for a task. A task can have names that a file cannot have (failure mode C9).</summary>
    internal static string FileName(string taskName)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string name = string.Concat(taskName.Select(character => invalid.Contains(character) ? '_' : character)).TrimEnd('.', ' ');
        string first = name.Split('.')[0].TrimEnd();
        bool isDevice = first.ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL"
            || (first.Length == 4 && char.IsDigit(first[3]) && first[..3].ToUpperInvariant() is "COM" or "LPT");
        return name.Length == 0 || isDevice ? "_" + name : name;
    }
}

/// <summary>What a command did with one task.</summary>
internal sealed record TaskOutcome(TaskRecord Task, string? Problem, bool NeedsAdministrator = false)
{
    /// <summary>True when a deleted task was running (failure mode C8a).</summary>
    public bool ProgramGoesOn { get; init; }
}
