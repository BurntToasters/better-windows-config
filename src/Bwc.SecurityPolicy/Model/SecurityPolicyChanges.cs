using System.Collections.Immutable;

namespace Bwc.SecurityPolicy;

public abstract record SecurityPolicyEntryChange
{
    public string EntryId { get; }

    private protected SecurityPolicyEntryChange(string entryId)
    {
        EntryId = entryId;
    }
}

public sealed record SecurityPolicySetValueChange : SecurityPolicyEntryChange
{
    public SecurityPolicyValue Value { get; }

    public SecurityPolicySetValueChange(string entryId, SecurityPolicyValue value)
        : base(entryId)
    {
        ArgumentNullException.ThrowIfNull(value);
        Value = value;
    }

    /// <summary>
    /// The value in force that the editor started from. Give it for a value made of parts, such as a list of accounts,
    /// because the parts that the user did not touch are saved too. It counts only while the local policy does not
    /// define the entry (see <see cref="SecurityPolicyChangeSet.StartedFromOtherValue"/>). Null when the new value does
    /// not come from the one in force.
    /// </summary>
    public SecurityPolicyEffectiveValue? StartedFrom { get; init; }
}

public sealed record SecurityPolicyRemoveValueChange : SecurityPolicyEntryChange
{
    public SecurityPolicyRemoveValueChange(string entryId)
        : base(entryId)
    {
    }
}

public sealed record SecurityPolicyChangeSet(
    SecurityPolicyFamily Family,
    SecurityPolicyTarget Target,
    string ExpectedRevision,
    ImmutableArray<SecurityPolicyEntryChange> Changes)
{
    /// <summary>
    /// True when an entry was edited from another value in force than the one it has in <paramref name="current"/>. A save
    /// would then write the old parts of that value back. An entry that the local policy defines does not count, because
    /// its editor started from the local value.
    /// </summary>
    public bool StartedFromOtherValue(SecurityPolicyFamilySnapshot current)
    {
        ArgumentNullException.ThrowIfNull(current);
        return Changes.OfType<SecurityPolicySetValueChange>().Any(change =>
            change.StartedFrom is { } started &&
            current.Entries.FirstOrDefault(outcome => string.Equals(outcome.EntryId, change.EntryId, StringComparison.Ordinal))?.Entry is
            { Configured.Status: SecurityPolicyConfiguredValueStatus.NotConfigured } entry &&
            !IsSameValue(started.Value, entry.Effective.Value));
    }

    // An unknown value and one that nobody may read are both null, because both say nothing about its parts.
    private static bool IsSameValue(SecurityPolicyValue? started, SecurityPolicyValue? current) => (started, current) switch
    {
        (SecurityPolicyPrincipalListValue first, SecurityPolicyPrincipalListValue second) => Accounts(first).SetEquals(Accounts(second)),
        (SecurityPolicyStringListValue first, SecurityPolicyStringListValue second) =>
            first.Values.SequenceEqual(second.Values, StringComparer.Ordinal),
        _ => Equals(started, current),
    };

    // Windows gives the accounts in any order, and their names are only for display.
    private static HashSet<string> Accounts(SecurityPolicyPrincipalListValue list) =>
        list.Principals.Select(principal => principal.UnresolvedName ?? principal.Sid).ToHashSet(StringComparer.OrdinalIgnoreCase);
}

public enum SecurityPolicyValidationErrorCode
{
    InvalidEntryId,
    DuplicateEntry,
    MissingEntry,
    MissingValue,
    ValueTypeMismatch,
    ConstraintViolation,
    UnsupportedValue,
    InvalidTarget,
    InvalidRevision
}

/// <summary>A rule between two account settings.</summary>
public enum SecurityPolicyCrossFieldRule
{
    /// <summary>The minimum password age must be less than the maximum password age.</summary>
    MinimumPasswordAgeBelowMaximum,

    /// <summary>A minimum password length above 14 needs "Relax minimum password length limits".</summary>
    LongPasswordNeedsRelaxedLimit,

    /// <summary>The account lockout duration cannot be less than the time after which the counter is reset.</summary>
    LockoutDurationNotBelowResetTime,

    /// <summary>The two lockout times have a meaning only with a known account lockout threshold.</summary>
    LockoutTimesNeedThreshold,
}

public sealed record SecurityPolicyValidationError(
    SecurityPolicyValidationErrorCode Code,
    string? EntryId = null)
{
    /// <summary>
    /// The rule that refused the value, or null when the value alone is wrong. With
    /// <see cref="SecurityPolicyValidationErrorCode.MissingEntry"/> the rule could not be checked, because one of its
    /// two settings has no known value.
    /// </summary>
    public SecurityPolicyCrossFieldRule? Rule { get; init; }

    /// <summary>The other setting of <see cref="Rule"/>.</summary>
    public string? RelatedEntryId { get; init; }
}

public sealed record SecurityPolicyValidationResult
{
    public bool IsValid { get; }

    public ImmutableArray<SecurityPolicyValidationError> Errors { get; }

    private SecurityPolicyValidationResult(bool isValid, ImmutableArray<SecurityPolicyValidationError> errors)
    {
        IsValid = isValid;
        Errors = errors;
    }

    public static SecurityPolicyValidationResult Valid { get; } =
        new(true, ImmutableArray<SecurityPolicyValidationError>.Empty);

    public static SecurityPolicyValidationResult Invalid(ImmutableArray<SecurityPolicyValidationError> errors) =>
        new(false, errors);
}
