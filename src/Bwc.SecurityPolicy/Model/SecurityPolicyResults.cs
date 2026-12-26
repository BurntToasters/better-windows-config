using System.Collections.Immutable;

namespace Bwc.SecurityPolicy;

public enum SecurityPolicyApplyStatus
{
    Complete,
    NoOp,
    ValidationRefused,
    StaleRevision,
    Cancelled,
    AccessDenied,
    PartialFailure
}

public enum SecurityPolicyNativeErrorKind
{
    Win32,
    HResult,
    Provider
}

public sealed record SecurityPolicyNativeErrorCode(
    SecurityPolicyNativeErrorKind Kind,
    string Code);

public sealed class SecurityPolicyException : Exception
{
    public SecurityPolicyFamily Family { get; }

    public string Operation { get; }

    public string? EntryId { get; }

    public SecurityPolicyNativeErrorCode? NativeErrorCode { get; }

    public SecurityPolicyException(
        SecurityPolicyFamily family,
        string operation,
        string? entryId,
        SecurityPolicyNativeErrorCode? nativeErrorCode,
        string message,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Family = family;
        Operation = operation;
        EntryId = entryId;
        NativeErrorCode = nativeErrorCode;
    }
}

public enum SecurityPolicyOperationStatus
{
    Completed,
    Failed,
    NotStarted
}

public sealed record SecurityPolicyApplyOperation(
    string Operation,
    ImmutableArray<string> EntryIds,
    SecurityPolicyOperationStatus Status,
    SecurityPolicyNativeErrorCode? NativeErrorCode = null);

public sealed record SecurityPolicyApplyResult(
    SecurityPolicyFamily Family,
    SecurityPolicyTarget Target,
    SecurityPolicyApplyStatus Status,
    bool Wrote,
    SecurityPolicyValidationResult? Validation = null,
    ImmutableArray<SecurityPolicyApplyOperation> Operations = default,
    ImmutableArray<SecurityPolicyFamilySnapshot> RefreshedSnapshots = default,
    SecurityPolicyException? Error = null)
{
    /// <summary>The save failed and the old files are back. The status is a partial failure.</summary>
    public bool RolledBack { get; init; }
}
