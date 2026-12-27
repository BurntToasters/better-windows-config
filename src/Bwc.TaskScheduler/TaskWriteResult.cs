namespace Bwc.TaskScheduler;

/// <summary>
/// One place where the stored definition is not what was sent. Element is the path below the task, and a missing element is
/// null.
/// </summary>
public sealed record TaskDifference(string Element, string? Sent, string? Stored)
{
    public override string ToString() => $"{Element}: '{Sent}' became '{Stored}'";
}

/// <summary>
/// The task as Windows has it after a save, and what Windows changed in it. When the task could not be read again, it has
/// the error code and no definition (failure mode C15). A warning code other than 0 says that the task was saved but will
/// not start in every case (failure mode C16).
/// </summary>
public sealed record TaskWriteResult(TaskRecord Task, IReadOnlyList<TaskDifference> Differences, int WarningCode = 0)
{
    /// <summary>SCHED_S_SOME_TRIGGERS_FAILED: not every trigger will start the task.</summary>
    public const int SomeTriggersFailed = 0x0004131B;

    /// <summary>SCHED_S_BATCH_LOGON_PROBLEM: the account may not be allowed to sign in as a batch job.</summary>
    public const int BatchLogonProblem = 0x0004131C;
}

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
