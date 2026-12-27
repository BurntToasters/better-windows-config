using Bwc.TaskScheduler.History;

namespace Bwc.TaskScheduler;

/// <summary>
/// The Task Scheduler of one computer (docs/contracts/task-scheduler-engine.md). All calls are synchronous and can take
/// long, so a window makes them on a worker thread.
/// </summary>
public interface ITaskManager
{
    /// <summary>The name of the other computer, or null for this one.</summary>
    string? ComputerName { get; }

    bool IsRemote { get; }

    /// <summary>All folders, starting at the root.</summary>
    TaskFolderRecord GetFolders(CancellationToken cancellationToken = default);

    /// <summary>The tasks of one folder. Hidden tasks are included and marked.</summary>
    IReadOnlyList<TaskRecord> GetTasks(string folderPath, CancellationToken cancellationToken = default);

    TaskRecord GetTask(string path, CancellationToken cancellationToken = default);

    /// <summary>The running instances that Windows shows to this user.</summary>
    IReadOnlyList<RunningTaskRecord> GetRunningTasks(CancellationToken cancellationToken = default);

    /// <summary>True when Windows records the history of all tasks. A log that is off can still hold old events.</summary>
    bool IsHistoryEnabled();

    /// <summary>Opens the history of one task. The caller disposes it.</summary>
    ITaskHistory OpenHistory(string path);

    /// <summary>The runs of all tasks that started in the last period, in no fixed order.</summary>
    TaskRunHistory GetRunHistory(TimeSpan period, CancellationToken cancellationToken = default);

    /// <summary>Lets Windows check a definition. Nothing is written.</summary>
    void Validate(string path, TaskDocument document);

    /// <summary>Makes a new task in a folder that exists. A name that exists is refused, ignoring case.</summary>
    TaskWriteResult Create(string folderPath, string name, TaskDocument document, TaskCredential? credential = null);

    /// <summary>Overwrites a task that exists, after the user confirmed an import.</summary>
    TaskWriteResult Replace(string path, TaskDocument document, TaskCredential? credential = null);

    /// <summary>
    /// Saves an edited task. When its text is no longer the original one, <see cref="TaskConflictException"/> is raised and
    /// nothing is written.
    /// </summary>
    TaskWriteResult Save(string path, string original, TaskDocument document, TaskCredential? credential = null);

    TaskRecord SetEnabled(string path, bool isEnabled);

    /// <summary>Starts a task. False means that Windows accepted the call but started no new instance.</summary>
    bool Run(string path);

    /// <summary>Ends all instances of a task. False means that it still runs after ten seconds.</summary>
    bool Stop(string path);

    /// <summary>Ends one instance. False means that it still runs after ten seconds.</summary>
    bool StopInstance(Guid instanceId);

    /// <summary>Deletes a task and returns whether it was running.</summary>
    bool Delete(string path);

    void CreateFolder(string parentPath, string name);

    /// <summary>Deletes an empty folder. Windows refuses a folder with content, and the root is never deleted.</summary>
    void DeleteFolder(string path);

    /// <summary>Turns the history of all tasks on or off. Needs administrator rights.</summary>
    void SetHistoryEnabled(bool isEnabled);
}
