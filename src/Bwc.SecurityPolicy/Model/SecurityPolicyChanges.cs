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
    ImmutableArray<SecurityPolicyEntryChange> Changes);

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

public sealed record SecurityPolicyValidationError(
    SecurityPolicyValidationErrorCode Code,
    string? EntryId = null);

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
