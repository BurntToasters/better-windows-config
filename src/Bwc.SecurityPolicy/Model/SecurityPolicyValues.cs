using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Bwc.SecurityPolicy;

public enum SecurityPolicyValueKind
{
    Boolean,
    Integer,
    Duration,
    String,
    Enum,
    StringList,
    PrincipalList,
    RuleReference,
    CertificateReference,
    CertificateReferenceList
}

public abstract record SecurityPolicyValue;

public sealed record SecurityPolicyBooleanValue(bool Value) : SecurityPolicyValue;

public sealed record SecurityPolicyIntegerValue(long Value) : SecurityPolicyValue;

public sealed record SecurityPolicyDurationValue(TimeSpan Value) : SecurityPolicyValue;

public sealed record SecurityPolicyIndefiniteDurationValue : SecurityPolicyValue;

public sealed record SecurityPolicyStringValue(string Value) : SecurityPolicyValue;

public sealed record SecurityPolicyEnumValue(string ValueId) : SecurityPolicyValue;

/// <summary>An ordered list of exact strings, including empty items when the source format permits them.</summary>
public sealed record SecurityPolicyStringListValue : SecurityPolicyValue
{
    public ImmutableArray<string> Values { get; }

    public SecurityPolicyStringListValue(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        Values = values.ToImmutableArray();
        if (Values.IsDefault || Values.Any(value => value is null))
        {
            throw new ArgumentException("A string list cannot contain null values.", nameof(values));
        }
    }
}

/// <summary>A principal identity; labels are display metadata and never define identity.</summary>
public sealed record SecurityPolicyPrincipal(string Sid)
{
    /// <summary>The best available account label, when one can be resolved without using it as identity.</summary>
    public string? DisplayName { get; init; }

    /// <summary>The exact unresolved principal name preserved from a native security template.</summary>
    public string? UnresolvedName { get; init; }
}

public sealed record SecurityPolicyPrincipalListValue(ImmutableArray<SecurityPolicyPrincipal> Principals)
    : SecurityPolicyValue;

public sealed record SecurityPolicyRuleReferenceValue(string RuleId) : SecurityPolicyValue;

public sealed record SecurityPolicyCertificateReferenceValue(string StoreId, string CertificateId)
    : SecurityPolicyValue;

/// <summary>A certificate identity and its public DER encoding, with optional presentation metadata.</summary>
public sealed record SecurityPolicyCertificateReference
{
    public string StoreId { get; }

    public string CertificateId { get; }

    public ImmutableArray<byte> EncodedCertificate { get; }

    public string? DisplayName { get; }

    public SecurityPolicyCertificateReference(
        string storeId,
        string certificateId,
        ImmutableArray<byte> encodedCertificate,
        string? displayName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(certificateId);
        if (certificateId.Length != 40 || !certificateId.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("A certificate identity must be a 40-character SHA-1 hexadecimal value.", nameof(certificateId));
        }

        if (encodedCertificate.IsDefaultOrEmpty)
        {
            throw new ArgumentException("A certificate reference requires its public DER encoding.", nameof(encodedCertificate));
        }

        string encodedCertificateId;
        try
        {
            using X509Certificate2 certificate = X509CertificateLoader.LoadCertificate(encodedCertificate.AsSpan());
            if (!certificate.RawData.AsSpan().SequenceEqual(encodedCertificate.AsSpan()))
            {
                throw new ArgumentException("A certificate reference must contain exactly one public DER certificate.", nameof(encodedCertificate));
            }

            encodedCertificateId = certificate.GetCertHashString(HashAlgorithmName.SHA1);
        }
        catch (CryptographicException error)
        {
            throw new ArgumentException("A certificate reference must contain a valid public DER certificate.", nameof(encodedCertificate), error);
        }

        if (!string.Equals(certificateId, encodedCertificateId, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The certificate identity must match the encoded certificate's SHA-1 identity.", nameof(certificateId));
        }

        StoreId = storeId;
        CertificateId = certificateId.ToUpperInvariant();
        EncodedCertificate = encodedCertificate;
        DisplayName = displayName;
    }
}

/// <summary>An ordered immutable certificate-reference list.</summary>
public sealed record SecurityPolicyCertificateReferenceListValue : SecurityPolicyValue
{
    public ImmutableArray<SecurityPolicyCertificateReference> Certificates { get; }

    public SecurityPolicyCertificateReferenceListValue(ImmutableArray<SecurityPolicyCertificateReference> certificates)
    {
        if (certificates.IsDefault || certificates.Any(certificate => certificate is null))
        {
            throw new ArgumentException("A certificate-reference list must be initialized and cannot contain null entries.", nameof(certificates));
        }

        Certificates = certificates;
    }
}

public abstract record SecurityPolicyValueConstraint;

public sealed record SecurityPolicyUnknownValueConstraint : SecurityPolicyValueConstraint
{
    public static SecurityPolicyUnknownValueConstraint Instance { get; } = new();

    private SecurityPolicyUnknownValueConstraint()
    {
    }
}

public sealed record SecurityPolicyUnconstrainedValue : SecurityPolicyValueConstraint
{
    public static SecurityPolicyUnconstrainedValue Instance { get; } = new();

    private SecurityPolicyUnconstrainedValue()
    {
    }
}

public sealed record SecurityPolicyIntegerConstraint(long? Minimum, long? Maximum)
    : SecurityPolicyValueConstraint;

public enum SecurityPolicyDurationUnit
{
    Days,
    Minutes,
}

public sealed record SecurityPolicyDurationConstraint(TimeSpan? Minimum, TimeSpan? Maximum)
    : SecurityPolicyValueConstraint
{
    /// <summary>The whole unit that Windows stores, or null when it is not known.</summary>
    public SecurityPolicyDurationUnit? Unit { get; init; }
}

public sealed record SecurityPolicyStringConstraint(int? MinimumLength, int? MaximumLength)
    : SecurityPolicyValueConstraint;

public sealed record SecurityPolicyEnumConstraint(ImmutableArray<string> AllowedValueIds)
    : SecurityPolicyValueConstraint;

public sealed record SecurityPolicyPrincipalListConstraint(int? MinimumCount, int? MaximumCount)
    : SecurityPolicyValueConstraint;

public sealed record SecurityPolicyStringListConstraint(int? MinimumCount, int? MaximumCount)
    : SecurityPolicyValueConstraint;

public sealed record SecurityPolicyCertificateReferenceListConstraint(int? MinimumCount, int? MaximumCount)
    : SecurityPolicyValueConstraint;



public sealed record SecurityPolicyEntryDefinition(
    string Id,
    SecurityPolicyValueKind ValueKind,
    SecurityPolicyValueConstraint Constraint);

public enum SecurityPolicyConfiguredValueStatus
{
    Configured,
    NotConfigured,
    Unknown,
    Denied,
    NotApplicable
}

public sealed record SecurityPolicyConfiguredValue
{
    public SecurityPolicyConfiguredValueStatus Status { get; }

    public SecurityPolicyValue? Value { get; }

    private SecurityPolicyConfiguredValue(SecurityPolicyConfiguredValueStatus status, SecurityPolicyValue? value)
    {
        Status = status;
        Value = value;
    }

    public static SecurityPolicyConfiguredValue Configured(SecurityPolicyValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(SecurityPolicyConfiguredValueStatus.Configured, value);
    }

    public static SecurityPolicyConfiguredValue NotConfigured { get; } =
        new(SecurityPolicyConfiguredValueStatus.NotConfigured, null);

    public static SecurityPolicyConfiguredValue Unknown { get; } =
        new(SecurityPolicyConfiguredValueStatus.Unknown, null);

    public static SecurityPolicyConfiguredValue Denied { get; } =
        new(SecurityPolicyConfiguredValueStatus.Denied, null);

    public static SecurityPolicyConfiguredValue NotApplicable { get; } =
        new(SecurityPolicyConfiguredValueStatus.NotApplicable, null);
}

public enum SecurityPolicyEffectiveValueAvailability
{
    Available,
    Unknown,
    Denied,
    NotApplicable
}

public sealed record SecurityPolicyEffectiveValue
{
    public SecurityPolicyEffectiveValueAvailability Availability { get; }

    public SecurityPolicyValue? Value { get; }

    private SecurityPolicyEffectiveValue(SecurityPolicyEffectiveValueAvailability availability, SecurityPolicyValue? value)
    {
        Availability = availability;
        Value = value;
    }

    public static SecurityPolicyEffectiveValue Available(SecurityPolicyValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(SecurityPolicyEffectiveValueAvailability.Available, value);
    }

    public static SecurityPolicyEffectiveValue Unknown { get; } =
        new(SecurityPolicyEffectiveValueAvailability.Unknown, null);

    public static SecurityPolicyEffectiveValue Denied { get; } =
        new(SecurityPolicyEffectiveValueAvailability.Denied, null);

    public static SecurityPolicyEffectiveValue NotApplicable { get; } =
        new(SecurityPolicyEffectiveValueAvailability.NotApplicable, null);
}

public sealed record SecurityPolicyEntrySnapshot(
    SecurityPolicyEntryDefinition Definition,
    SecurityPolicyConfiguredValue Configured,
    SecurityPolicyEffectiveValue Effective);

public enum SecurityPolicyEntryReadStatus
{
    Read,
    Unknown,
    Unsupported,
    Denied,
    Failed
}

public sealed record SecurityPolicyEntryReadOutcome(
    string EntryId,
    SecurityPolicyEntryReadStatus Status,
    SecurityPolicyEntrySnapshot? Entry = null,
    SecurityPolicyException? Error = null);

public sealed record SecurityPolicyFamilySnapshot(
    SecurityPolicyFamily Family,
    SecurityPolicyTarget Target,
    string Revision,
    DateTimeOffset ObservedAt,
    ImmutableArray<SecurityPolicyEntryReadOutcome> Entries)
{
    public string FamilyId => Family.GetStableId();
}
