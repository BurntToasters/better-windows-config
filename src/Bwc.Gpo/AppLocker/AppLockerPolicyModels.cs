using System.Collections.Immutable;

namespace Bwc.Gpo.AppLocker;

/// <summary>The native AppLocker RuleCollection Type values supported by the store.</summary>
public enum AppLockerCollectionType
{
    Executable,
    WindowsInstaller,
    Script,
    PackagedApp,
    Dll,
}

/// <summary>The native enforcement mode on one AppLocker RuleCollection.</summary>
public enum AppLockerEnforcementMode
{
    NotConfigured,
    Enforced,
    AuditOnly,
}

/// <summary>One local AppLocker XML read and its revision token.</summary>
public sealed record AppLockerPolicySnapshot(
    string Revision,
    bool Exists,
    string XmlPolicy,
    DateTimeOffset ObservedAt);

/// <summary>A request to change explicit AppLocker collection or rule entries.</summary>
public sealed record AppLockerPolicyChangeSet
{
    public string ExpectedRevision { get; }

    public ImmutableArray<AppLockerPolicyChange> Changes { get; }

    public AppLockerPolicyChangeSet(string expectedRevision, IEnumerable<AppLockerPolicyChange> changes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedRevision);
        ArgumentNullException.ThrowIfNull(changes);
        ExpectedRevision = expectedRevision;
        Changes = changes.ToImmutableArray();
        if (Changes.IsDefault || Changes.Any(change => change is null))
        {
            throw new ArgumentException("An AppLocker change set cannot contain null changes.", nameof(changes));
        }
    }
}

/// <summary>An explicit local AppLocker policy change.</summary>
public abstract record AppLockerPolicyChange;

/// <summary>Changes only one collection's enforcement setting.</summary>
public sealed record AppLockerSetEnforcementChange(
    AppLockerCollectionType Collection,
    AppLockerEnforcementMode Mode) : AppLockerPolicyChange;

/// <summary>Adds or updates one rule while retaining unmentioned policy XML.</summary>
public sealed record AppLockerSetRuleChange : AppLockerPolicyChange
{
    public AppLockerCollectionType Collection { get; }

    public Guid RuleId { get; }

    /// <summary>The complete serialized native rule node, validated against its collection and rule ID.</summary>
    public string NativeRuleXml { get; }

    public AppLockerSetRuleChange(AppLockerCollectionType collection, Guid ruleId, string nativeRuleXml)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nativeRuleXml);
        Collection = collection;
        RuleId = ruleId;
        NativeRuleXml = nativeRuleXml;
    }
}

/// <summary>Removes only the identified rule from one collection.</summary>
public sealed record AppLockerRemoveRuleChange(
    AppLockerCollectionType Collection,
    Guid RuleId) : AppLockerPolicyChange;

/// <summary>The outcome of one AppLocker XML store operation.</summary>
public enum AppLockerPolicyApplyStatus
{
    Applied,
    NoOp,
    ValidationRefused,
    Stale,
    Cancelled,
    AccessDenied,
    Failed,
    RolledBack,
    PartialFailure,
}

/// <summary>One completed policy-store operation.</summary>
public sealed record AppLockerPolicyCompletedOperation(
    string Operation,
    AppLockerCollectionType? Collection,
    Guid? RuleId);

/// <summary>A sparse AppLocker save result including its independently reread local XML.</summary>
public sealed record AppLockerPolicyApplyResult(
    AppLockerPolicyApplyStatus Status,
    bool Wrote,
    bool LocalReadbackVerified,
    ImmutableArray<AppLockerPolicyCompletedOperation> CompletedOperations,
    ImmutableArray<string> WrittenPaths,
    string? BackupFolder,
    AppLockerPolicySnapshot? Snapshot,
    AppLockerPolicyStoreException? Error,
    ImmutableArray<string> ValidationErrors);

/// <summary>A typed error from a native AppLocker read/write or the confined XML sandbox.</summary>
public sealed class AppLockerPolicyStoreException : Exception
{
    public string Operation { get; }

    public string Code { get; }

    public int? NativeErrorCode { get; }

    public bool AccessDenied { get; }

    public AppLockerPolicyStoreException(
        string operation,
        string code,
        string message,
        int? nativeErrorCode = null,
        bool accessDenied = false,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        Operation = operation;
        Code = code;
        NativeErrorCode = nativeErrorCode;
        AccessDenied = accessDenied;
    }
}
