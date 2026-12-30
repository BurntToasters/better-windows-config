namespace Bwc.TaskScheduler;

/// <summary>The changes that the engine can make.</summary>
public enum TaskWriteOperation
{
    Create,
    Replace,
    Save,
    Validate,
    SetEnabled,
    Run,
    Stop,
    Delete,
    CreateFolder,
    DeleteFolder,
    SetHistory,
}

/// <summary>
/// One change that is about to happen. ComputerName is null for this computer, and Path is the task or folder it changes.
/// </summary>
public sealed record TaskWriteRequest(TaskWriteOperation Operation, string? ComputerName, string Path, bool HasPassword);

/// <summary>Decides about every change before Windows is called. A refusal raises "access denied".</summary>
public interface ITaskWritePolicy
{
    void DemandAllowed(TaskWriteRequest request);
}

/// <summary>Allows what the user may do on this computer, and nothing on another one.</summary>
public sealed class ShippingTaskWritePolicy : ITaskWritePolicy
{
    public void DemandAllowed(TaskWriteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ComputerName is not null || !Enum.IsDefined(request.Operation))
        {
            throw DenyAllTaskWritePolicy.Refuse(request);
        }
    }
}

public sealed class DenyAllTaskWritePolicy : ITaskWritePolicy
{
    private const int AccessDenied = unchecked((int)0x80070005);

    public void DemandAllowed(TaskWriteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        throw Refuse(request);
    }

    internal static TaskSchedulerException Refuse(TaskWriteRequest request) => new(request.Operation.ToString(), AccessDenied);
}
