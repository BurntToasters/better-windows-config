namespace Bwc.Scm;

public sealed class ScmException : Exception
{
    public ScmException(string operation, int nativeErrorCode, Exception? innerException = null)
        : base($"SCM operation {operation} failed with Win32 error {nativeErrorCode}.", innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        Operation = operation;
        NativeErrorCode = nativeErrorCode;
    }

    public string Operation { get; }

    public int NativeErrorCode { get; }

    /// <summary>Set only when the service ended by itself during the operation.</summary>
    public ServiceExit? Exit { get; init; }
}
