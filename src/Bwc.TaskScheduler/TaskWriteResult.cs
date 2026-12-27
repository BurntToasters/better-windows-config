namespace Bwc.TaskScheduler;

/// <summary>
/// One place where the stored definition is not what was sent. Element is the path below the task, and a missing element is
/// null.
/// </summary>
public sealed record TaskDifference(string Element, string? Sent, string? Stored)
{
    public override string ToString() => $"{Element}: '{Sent}' became '{Stored}'";
}

/// <summary>The task as Windows has it after a save, and what Windows changed in it.</summary>
public sealed record TaskWriteResult(TaskRecord Task, IReadOnlyList<TaskDifference> Differences);

/// <summary>Another program changed the task after it was opened. Nothing was written.</summary>
public sealed class TaskConflictException(TaskRecord current) : Exception("The task was changed by another program.")
{
    public TaskRecord Current { get; } = current;
}

/// <summary>The task runs with a stored password, so a save needs the password. Nothing was written.</summary>
public sealed class TaskCredentialRequiredException(string account) : Exception("The password of the account is needed.")
{
    public string Account { get; } = account;
}
