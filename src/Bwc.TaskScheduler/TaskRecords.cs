namespace Bwc.TaskScheduler;

/// <summary>The state of a task with the numbers of Windows. A number that is not listed stays as it is.</summary>
public enum TaskRunState
{
    Unknown = 0,
    Disabled = 1,
    Queued = 2,
    Ready = 3,
    Running = 4,
}

/// <summary>One folder and the folders below it. ErrorCode is set when its content could not be read.</summary>
public sealed record TaskFolderRecord(string Path, IReadOnlyList<TaskFolderRecord> Folders, int ErrorCode = 0)
{
    public string Name => TaskPaths.NameOf(Path);
}

/// <summary>
/// A snapshot of one task. All times are local times of this computer, and "never" is null. ErrorCode is set when the task
/// was listed but could not be read.
/// </summary>
public sealed record TaskRecord(string Path)
{
    public string Name => TaskPaths.NameOf(Path);

    public TaskRunState State { get; init; }

    public bool IsEnabled { get; init; }

    public bool IsHidden { get; init; }

    public DateTime? LastRun { get; init; }

    public DateTime? NextRun { get; init; }

    public int LastResult { get; init; }

    public int MissedRuns { get; init; }

    /// <summary>The definition as Windows stores it.</summary>
    public string Xml { get; init; } = string.Empty;

    public int ErrorCode { get; init; }
}

/// <summary>
/// One running instance. Started is the last run time of its task, because Windows has no time per instance.
/// </summary>
public sealed record RunningTaskRecord(Guid InstanceId, string Path)
{
    public string Name => TaskPaths.NameOf(Path);

    public TaskRunState State { get; init; }

    public string CurrentAction { get; init; } = string.Empty;

    public DateTime? Started { get; init; }
}
