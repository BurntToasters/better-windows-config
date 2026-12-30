namespace Bwc.TaskScheduler;

/// <summary>The calls to Windows behind <see cref="TaskManager"/>.</summary>
internal interface ITaskBackend
{
    TaskFolderRecord GetFolders(CancellationToken cancellationToken);

    IReadOnlyList<TaskRecord> GetTasks(string folderPath, CancellationToken cancellationToken);

    TaskRecord GetTask(string path);

    IReadOnlyList<RunningTaskRecord> GetRunningTasks(CancellationToken cancellationToken);
}
