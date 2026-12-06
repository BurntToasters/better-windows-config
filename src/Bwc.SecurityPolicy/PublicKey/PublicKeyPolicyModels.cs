using System.Collections.Immutable;

namespace Bwc.SecurityPolicy.PublicKey;

/// <summary>A source-specific PKIClient native error without credential or private-key material.</summary>
public sealed record PublicKeyNativeFailure(string Kind, string Code, string Message);

/// <summary>One typed result from a documented machine-context auto-enrollment policy scope.</summary>
public sealed record PublicKeyAutoEnrollmentScopeRead(
    string Scope,
    bool Succeeded,
    string? PolicyState = null,
    bool? ManageMyStore = null,
    bool? TemplateCheck = null,
    bool? BalloonNotifications = null,
    int? ExpirationPercentage = null,
    ImmutableArray<string> StoreNames = default,
    PublicKeyNativeFailure? Failure = null);

/// <summary>One read of certificate enrollment policy URLs from an exact PKIClient scope.</summary>
public sealed record PublicKeyEnrollmentPolicyServerScopeRead(
    string Scope,
    bool Succeeded,
    ImmutableArray<string> Urls = default,
    PublicKeyNativeFailure? Failure = null);

/// <summary>Independent Machine-context PKIClient results. Scope names remain part of the result.</summary>
public sealed record PublicKeyPkiReadSnapshot(
    PublicKeyAutoEnrollmentScopeRead LocalAutoEnrollment,
    PublicKeyAutoEnrollmentScopeRead AppliedAutoEnrollment,
    PublicKeyEnrollmentPolicyServerScopeRead ConfiguredByYouServers,
    PublicKeyEnrollmentPolicyServerScopeRead AppliedServers,
    PublicKeyEnrollmentPolicyServerScopeRead AllServers);

#if BWC_E2E
/// <summary>A deterministic read seam for E2E fixtures; it never writes PKI or certificate state.</summary>
public interface IPublicKeyEffectiveReaderForE2E
{
    PublicKeyPkiReadSnapshot Read(CancellationToken cancellationToken);
}
#endif
