namespace Bwc.TaskScheduler;

/// <summary>A call to the Task Scheduler that Windows refused. The view makes the text for the user.</summary>
public sealed class TaskSchedulerException : Exception
{
    public TaskSchedulerException(string operation, int errorCode, Exception? innerException = null)
        : base($"Task Scheduler operation {operation} failed with error 0x{errorCode:X8}.", innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        Operation = operation;
        ErrorCode = errorCode;
    }

    public string Operation { get; }

    /// <summary>The HRESULT of Windows.</summary>
    public int ErrorCode { get; }

    /// <summary>The XML element that Windows named in a refused definition.</summary>
    public string? Element { get; init; }

    /// <summary>The value that Windows named in a refused definition.</summary>
    public string? Value { get; init; }
}
