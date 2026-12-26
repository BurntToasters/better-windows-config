using System.Collections.Immutable;

namespace Bwc.SecurityPolicy.AppLocker;

public enum AppLockerCollectionKind
{
    Executable,
    WindowsInstaller,
    Script,
    PackagedApp,
    Dll,
}

public enum AppLockerRuleAction
{
    Allow,
    Deny,
}

public abstract record AppLockerRuleCondition;

public sealed record AppLockerPublisherCondition(
    string PublisherName,
    string ProductName,
    string BinaryName,
    string? LowVersion,
    string? HighVersion) : AppLockerRuleCondition;

public sealed record AppLockerPathCondition(string Path) : AppLockerRuleCondition;

/// <summary>The hash of one file.</summary>
public sealed record AppLockerFileHash(string Algorithm, string Data, string SourceFileName, long SourceFileLength);

/// <summary>A condition on the hashes of one or more files. The main members are the first file.</summary>
public sealed record AppLockerHashCondition(
    string Algorithm,
    string Data,
    string SourceFileName,
    long SourceFileLength) : AppLockerRuleCondition
{
    /// <summary>
    /// The other files of the condition. The default value says nothing about them, and a save then keeps the ones that
    /// are stored. A given list, also an empty one, replaces them.
    /// </summary>
    public ImmutableArray<AppLockerFileHash> AdditionalHashes { get; init; }

    /// <summary>The number of files, with the first one.</summary>
    public int HashCount => 1 + Others.Length;

    private ReadOnlySpan<AppLockerFileHash> Others => AdditionalHashes.IsDefault ? [] : AdditionalHashes.AsSpan();

    public bool Equals(AppLockerHashCondition? other) =>
        other is not null && Algorithm == other.Algorithm && Data == other.Data && SourceFileName == other.SourceFileName &&
        SourceFileLength == other.SourceFileLength && Others.SequenceEqual(other.Others);

    public override int GetHashCode() => HashCode.Combine(Algorithm, Data, SourceFileName, SourceFileLength, HashCount);
}

/// <summary>A fully typed AppLocker rule. Exceptions remain attached to the rule's native condition.</summary>
public sealed record AppLockerRulePolicyValue : SecurityPolicyValue
{
    public Guid RuleId { get; }

    public AppLockerCollectionKind Collection { get; }

    public string Name { get; }

    public string Description { get; }

    public string UserOrGroupSid { get; }

    public AppLockerRuleAction Action { get; }

    public ImmutableArray<AppLockerRuleCondition> Conditions { get; }

    public ImmutableArray<AppLockerRuleCondition> Exceptions { get; }

    public AppLockerRulePolicyValue(
        Guid ruleId,
        AppLockerCollectionKind collection,
        string name,
        string description,
        string userOrGroupSid,
        AppLockerRuleAction action,
        IEnumerable<AppLockerRuleCondition> conditions,
        IEnumerable<AppLockerRuleCondition>? exceptions = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(description);
        ArgumentException.ThrowIfNullOrWhiteSpace(userOrGroupSid);
        ArgumentNullException.ThrowIfNull(conditions);
        RuleId = ruleId;
        Collection = collection;
        Name = name;
        Description = description;
        UserOrGroupSid = userOrGroupSid;
        Action = action;
        Conditions = conditions.ToImmutableArray();
        Exceptions = exceptions?.ToImmutableArray() ?? ImmutableArray<AppLockerRuleCondition>.Empty;
    }
}

/// <summary>Effective-source presence for a rule ID. False means the rule is absent from that source.</summary>
public sealed record AppLockerRulePresenceValue(Guid RuleId, bool Present, string? Name = null) : SecurityPolicyValue;

/// <summary>The collection and condition kinds accepted by one AppLocker rule entry.</summary>
public sealed record AppLockerRuleValueConstraint(
    AppLockerCollectionKind Collection,
    ImmutableArray<string> AllowedConditionKinds) : SecurityPolicyValueConstraint;
