namespace Bwc.TaskScheduler.History;

/// <summary>
/// The events of one task, newest first. All pages come from one result set, so nothing is missing or doubled between two
/// pages. After an error or a cancelled read the object cannot be used again.
/// </summary>
public interface ITaskHistory : IDisposable
{
    /// <summary>The next events, or an empty list after the last one.</summary>
    IReadOnlyList<TaskEventRecord> ReadNext(int count, CancellationToken cancellationToken = default);
}
