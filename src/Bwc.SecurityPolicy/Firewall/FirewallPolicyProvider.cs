using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
#if !BWC_E2E
using Bwc.Gpo.Refresh;
#endif
using Microsoft.Management.Infrastructure;

namespace Bwc.SecurityPolicy.Firewall;

/// <summary>
/// Reads local Windows Firewall and connection-security policy from the NetSecurity
/// provider's explicit local GPO policy store.
/// </summary>
public sealed partial class FirewallPolicyProvider : ISecurityPolicyProvider
{
    private const string DomainProfileName = "Domain";
    private const string PrivateProfileName = "Private";
    private const string PublicProfileName = "Public";
    public const string ConnectionSecurityActiveRuleEnumerationEntryId = "connection-security.active-rules.enumeration";

    /// <summary>The step of an apply that asks Windows to use the saved policy.</summary>
    private const string RefreshOperation = "RefreshLocalPolicy";

    private static readonly ImmutableArray<string> ProfileNames =
    [
        DomainProfileName,
        PrivateProfileName,
        PublicProfileName
    ];

    private static readonly ImmutableArray<ProfileField> ProfileFields =
    [
        new("enabled", "Enabled", SecurityPolicyValueKind.Boolean, SecurityPolicyUnconstrainedValue.Instance),
        new(
            "default-inbound-action",
            "DefaultInboundAction",
            SecurityPolicyValueKind.Enum,
            new SecurityPolicyEnumConstraint(["allow", "block"])),
        new(
            "default-outbound-action",
            "DefaultOutboundAction",
            SecurityPolicyValueKind.Enum,
            new SecurityPolicyEnumConstraint(["allow", "block"]))
    ];

    public SecurityPolicyFamily Family { get; }

    private readonly Func<NetSecuritySession> _openSession;

    public FirewallPolicyProvider(SecurityPolicyFamily family)
#if !BWC_E2E
        : this(family, static () => new LocalNetSecurityCimSession(), new UserenvPolicyRefresher())
    {
    }
#else
    {
        Family = CheckFamily(family);
        _openSession = static () => new LocalNetSecurityCimSession();
    }
#endif

    private static SecurityPolicyFamily CheckFamily(SecurityPolicyFamily family) =>
        family is SecurityPolicyFamily.Firewall or SecurityPolicyFamily.ConnectionSecurity
            ? family
            : throw new ArgumentOutOfRangeException(
                nameof(family),
                family,
                "The firewall provider supports only Windows Firewall or connection-security policy.");

    /// <summary>
    /// Says whether everything was saved and verified, and only the policy refresh after it failed. Windows then uses the
    /// change at its next own refresh. A page must show this as saved and not as a failed save.
    /// </summary>
    public static bool IsSavedButNotRefreshed(SecurityPolicyApplyResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result is { Status: SecurityPolicyApplyStatus.PartialFailure, Wrote: true, Error.Operation: RefreshOperation };
    }

    /// <summary>Gets a stable profile entry ID for use by the view and change-set builder.</summary>
    public static string GetProfileEntryId(string profileName, string field)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        var canonicalProfile = ProfileNames.FirstOrDefault(
            candidate => string.Equals(candidate, profileName, StringComparison.OrdinalIgnoreCase));
        var profileField = ProfileFields.FirstOrDefault(
            candidate => string.Equals(candidate.Token, field, StringComparison.OrdinalIgnoreCase));
        if (canonicalProfile is null || profileField is null)
        {
            throw new ArgumentOutOfRangeException(nameof(profileName), "The profile or profile field is not supported.");
        }

        return CreateProfileEntryId(canonicalProfile, profileField);
    }

    /// <summary>Gets the stable entry ID that contains a native rule identity.</summary>
    public static string GetRuleIdentityEntryId(SecurityPolicyFamily family, string nativeRuleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nativeRuleId);
        return $"{GetRulePrefix(family)}.{EncodeIdentity(nativeRuleId)}.identity";
    }

    public Task<SecurityPolicyFamilySnapshot> ReadAsync(
        SecurityPolicyReadRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateRequest(request);
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var observedAt = DateTimeOffset.UtcNow;
            try
            {
                using NetSecuritySession session = _openSession();
                return ReadState(session, cancellationToken).Snapshot;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                return CreateFailedSnapshot(ToProviderException("OpenLocalNetSecurityCimSession", null, error), observedAt);
            }
        }, cancellationToken);
    }

    public Task<SecurityPolicyApplyResult> ApplyAsync(
        SecurityPolicyChangeSet changes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);
#if BWC_E2E
        if (changes.Changes.IsDefaultOrEmpty)
        {
            return Task.FromResult(NothingToApply(changes));
        }

        return Task.FromResult(cancellationToken.IsCancellationRequested
            ? CancelledBeforeWrite(changes)
            : ValidationRefusal(changes, SecurityPolicyValidationErrorCode.UnsupportedValue));
#else
        if (changes.Family != Family)
        {
            return Task.FromResult(ValidationRefusal(changes, SecurityPolicyValidationErrorCode.InvalidEntryId));
        }

        if (changes.Target != SecurityPolicyTarget.LocalMachine)
        {
            return Task.FromResult(ValidationRefusal(changes, SecurityPolicyValidationErrorCode.InvalidTarget));
        }

        if (changes.Changes.IsDefaultOrEmpty)
        {
            return Task.FromResult(NothingToApply(changes));
        }

        var validation = ValidateChanges(changes);
        if (!validation.IsValid)
        {
            return Task.FromResult(ValidationRefusal(changes, validation));
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(CancelledBeforeWrite(changes));
        }

        return Task.Run(
            () => RefreshAfterWrite(changes, ContainsConnectionSecurityDescriptionChanges(changes)
                ? ApplyConnectionSecurityDescriptionCore(changes, cancellationToken)
                : ContainsFirewallRuleChanges(changes)
                    ? ApplyFirewallRuleCore(changes, cancellationToken)
                    : ApplyCore(changes, cancellationToken)),
            cancellationToken);
#endif
    }

    private static string CreateProfileEntryId(string profileName, ProfileField field) =>
        $"firewall.profile.{profileName.ToLowerInvariant()}.{field.Token}";

    private static string GetRulePrefix(SecurityPolicyFamily family) => family switch
    {
        SecurityPolicyFamily.Firewall => "firewall.rule",
        SecurityPolicyFamily.ConnectionSecurity => "connection-security.rule",
        _ => throw new ArgumentOutOfRangeException(nameof(family), family, "The family is not a firewall rule family.")
    };

    /// <summary>Returns the stable typed entry ID for one supported field on a captured native rule.</summary>
    public static string GetRuleFieldEntryId(SecurityPolicyFamily family, string nativeRuleId, string field)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nativeRuleId);
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        if (family != SecurityPolicyFamily.Firewall || FindFirewallRuleField(field) is null)
        {
            throw new ArgumentOutOfRangeException(nameof(field), "The requested rule field is not editable by this provider.");
        }

        return $"{GetRulePrefix(family)}.{EncodeIdentity(nativeRuleId)}.{field}";
    }

    private static string EncodeIdentity(string identity) =>
        "b64-" + Convert.ToBase64String(Encoding.UTF8.GetBytes(identity))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private void ValidateRequest(SecurityPolicyReadRequest request)
    {
        if (request.Family != Family)
        {
            throw ProviderFailure("ValidateReadRequest", "FamilyMismatch", null);
        }

        if (request.Target != SecurityPolicyTarget.LocalMachine)
        {
            throw ProviderFailure("ValidateReadRequest", "TargetNotSupported", null);
        }
    }

    private static FirewallRuleField? FindFirewallRuleField(string token) => token switch
    {
        "display-name" => new(token, SecurityPolicyValueKind.String, "ElementName", CimType.String, null),
        "description" => new(token, SecurityPolicyValueKind.String, "Description", CimType.String, null),
        "enabled" => new(token, SecurityPolicyValueKind.Boolean, "Enabled", CimType.UInt16, null),
        "direction" => new(token, SecurityPolicyValueKind.Enum, "Direction", CimType.UInt16, null),
        "action" => new(token, SecurityPolicyValueKind.Enum, "Action", CimType.UInt16, null),
        "edge-traversal" => new(token, SecurityPolicyValueKind.Enum, "EdgeTraversalPolicy", CimType.UInt16, null),
        "loose-source-mapping" => new(token, SecurityPolicyValueKind.Boolean, "LooseSourceMapping", CimType.Boolean, null),
        "local-only-mapping" => new(token, SecurityPolicyValueKind.Boolean, "LocalOnlyMapping", CimType.Boolean, null),
        "profiles" => new(token, SecurityPolicyValueKind.StringList, "Profiles", CimType.UInt16, null),
        "rule-group" => new(token, SecurityPolicyValueKind.String, "RuleGroup", CimType.String, null),
        "platforms" => new(token, SecurityPolicyValueKind.StringList, "Platforms", CimType.StringArray, null),
        "owner" => new(token, SecurityPolicyValueKind.String, "Owner", CimType.String, null),
        "package-family" => new(token, SecurityPolicyValueKind.String, "PackageFamilyName", CimType.String, null),
        "policy-app-id" => new(token, SecurityPolicyValueKind.String, "PolicyAppId", CimType.String, null),
        "remote-dynamic-keywords" => new(token, SecurityPolicyValueKind.StringList, "RemoteDynamicKeywordAddresses", CimType.StringArray, null),
        "authentication" => new(token, SecurityPolicyValueKind.Enum, null, CimType.UInt16, "Authentication"),
        "encryption" => new(token, SecurityPolicyValueKind.Enum, null, CimType.UInt16, "Encryption"),
        "override-block-rules" => new(token, SecurityPolicyValueKind.Boolean, null, CimType.Boolean, "OverrideBlockRules"),
        "local-addresses" => new(token, SecurityPolicyValueKind.StringList, null, CimType.StringArray, "LocalAddress"),
        "remote-addresses" => new(token, SecurityPolicyValueKind.StringList, null, CimType.StringArray, "RemoteAddress"),
        "protocol" => new(token, SecurityPolicyValueKind.String, null, CimType.String, "Protocol"),
        "local-ports" => new(token, SecurityPolicyValueKind.StringList, null, CimType.StringArray, "LocalPort"),
        "remote-ports" => new(token, SecurityPolicyValueKind.StringList, null, CimType.StringArray, "RemotePort"),
        "icmp-type" => new(token, SecurityPolicyValueKind.StringList, null, CimType.StringArray, "IcmpType"),
        "program" => new(token, SecurityPolicyValueKind.String, null, CimType.String, "Program"),
        "package" => new(token, SecurityPolicyValueKind.String, null, CimType.String, "Package"),
        "service" => new(token, SecurityPolicyValueKind.String, null, CimType.String, "Service"),
        "interfaces" => new(token, SecurityPolicyValueKind.StringList, null, CimType.StringArray, "InterfaceAlias"),
        "interface-types" => new(token, SecurityPolicyValueKind.Integer, null, CimType.UInt32, "InterfaceType"),
        _ => null,
    };

    /// <summary>The kind of value that a field of a firewall rule holds, or null for an unknown field.</summary>
    internal static SecurityPolicyValueKind? GetRuleFieldKind(string field) => FindFirewallRuleField(field)?.Kind;

    /// <summary>The fields of a new rule with typed values, for the check, the native values and the reread.</summary>
    internal static ImmutableArray<(string Field, SecurityPolicyValue Value)> GetDraftValues(FirewallRuleDraft draft) =>
    [
        ("display-name", new SecurityPolicyStringValue(draft.DisplayName)),
        ("description", new SecurityPolicyStringValue(draft.Description)),
        ("direction", new SecurityPolicyEnumValue(draft.Direction)),
        ("action", new SecurityPolicyEnumValue(draft.Action)),
        ("profiles", new SecurityPolicyStringListValue(draft.Profiles)),
        ("protocol", new SecurityPolicyStringValue(draft.Protocol)),
        ("local-ports", new SecurityPolicyStringListValue(draft.LocalPorts)),
        ("remote-ports", new SecurityPolicyStringListValue(draft.RemotePorts)),
        ("local-addresses", new SecurityPolicyStringListValue(draft.LocalAddresses)),
        ("remote-addresses", new SecurityPolicyStringListValue(draft.RemoteAddresses)),
        ("program", new SecurityPolicyStringValue(draft.Program)),
        ("service", new SecurityPolicyStringValue(draft.Service)),
    ];

    private SecurityPolicyApplyResult NothingToApply(SecurityPolicyChangeSet changes) =>
        new(
            Family,
            changes.Target,
            changes.Changes.IsDefault ? SecurityPolicyApplyStatus.ValidationRefused : SecurityPolicyApplyStatus.NoOp,
            Wrote: false,
            Validation: changes.Changes.IsDefault
                ? SecurityPolicyValidationResult.Invalid([new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue)])
                : null,
            Operations: ImmutableArray<SecurityPolicyApplyOperation>.Empty,
            RefreshedSnapshots: ImmutableArray<SecurityPolicyFamilySnapshot>.Empty);

    private SecurityPolicyApplyResult ValidationRefusal(SecurityPolicyChangeSet changes, SecurityPolicyValidationErrorCode code) =>
        ValidationRefusal(changes, SecurityPolicyValidationResult.Invalid([new SecurityPolicyValidationError(code)]));

    private SecurityPolicyApplyResult ValidationRefusal(
        SecurityPolicyChangeSet changes,
        SecurityPolicyValidationResult validation,
        ImmutableArray<SecurityPolicyFamilySnapshot> refreshed = default) =>
        new(
            Family,
            changes.Target,
            SecurityPolicyApplyStatus.ValidationRefused,
            Wrote: false,
            Validation: validation,
            Operations: [new SecurityPolicyApplyOperation(
                "ValidateLocalFirewallProfileChanges",
                changes.Changes.IsDefault ? [] : changes.Changes.Select(change => change.EntryId).ToImmutableArray(),
                SecurityPolicyOperationStatus.NotStarted)],
            RefreshedSnapshots: refreshed.IsDefault ? [] : refreshed);

    private SecurityPolicyApplyResult CancelledBeforeWrite(SecurityPolicyChangeSet changes) =>
        new(
            Family,
            changes.Target,
            SecurityPolicyApplyStatus.Cancelled,
            Wrote: false,
            Operations: [new SecurityPolicyApplyOperation(
                "ModifyLocalFirewallProfile",
                changes.Changes.IsDefault ? [] : changes.Changes.Select(change => change.EntryId).ToImmutableArray(),
                SecurityPolicyOperationStatus.NotStarted)],
            RefreshedSnapshots: ImmutableArray<SecurityPolicyFamilySnapshot>.Empty);

    private static bool IsAccessDenied(Exception error)
    {
        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            if (current is UnauthorizedAccessException ||
                current.HResult == unchecked((int)0x80070005) ||
                current is CimException cim && cim.NativeErrorCode.ToString().Contains("AccessDenied", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return error is SecurityPolicyException
        {
            NativeErrorCode.Kind: SecurityPolicyNativeErrorKind.HResult,
            NativeErrorCode.Code: var code
        } && code.StartsWith("0x80070005", StringComparison.OrdinalIgnoreCase);
    }

    private SecurityPolicyException ToProviderException(string operation, string? entryId, Exception error)
    {
        var native = error switch
        {
            CimException cim => new SecurityPolicyNativeErrorCode(
                SecurityPolicyNativeErrorKind.HResult,
                $"0x{unchecked((uint)cim.HResult):X8};CIM={cim.NativeErrorCode}"),
            UnauthorizedAccessException => new SecurityPolicyNativeErrorCode(
                SecurityPolicyNativeErrorKind.HResult,
                $"0x{unchecked((uint)error.HResult):X8}"),
            COMException => new SecurityPolicyNativeErrorCode(
                SecurityPolicyNativeErrorKind.HResult,
                $"0x{unchecked((uint)error.HResult):X8}"),
            PlatformNotSupportedException => new SecurityPolicyNativeErrorCode(
                SecurityPolicyNativeErrorKind.Provider,
                "WindowsRequired"),
            _ => new SecurityPolicyNativeErrorCode(
                SecurityPolicyNativeErrorKind.Provider,
                error.GetType().Name)
        };

        return new SecurityPolicyException(
            Family,
            operation,
            entryId,
            native,
            $"{operation} could not read or update the local firewall policy ({native.Code}).",
            error);
    }

    private SecurityPolicyException ProviderFailure(string operation, string code, Exception? inner) =>
        new(
            Family,
            operation,
            null,
            new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, code),
            $"{operation} could not provide local firewall policy ({code}).",
            inner);

    /// <summary>
    /// A digest of what the local store says. Effective values and the errors of reading them are left out: the policy
    /// refresh after a save changes them, and the next edit of the same page would be refused as stale.
    /// </summary>
    private static string CreateRevision(
        SecurityPolicyFamily family,
        IEnumerable<SecurityPolicyEntryReadOutcome> entries,
        IReadOnlyDictionary<string, CimInstance>? nativeProfiles = null)
    {
        var canonical = new StringBuilder(family.GetStableId());
        if (nativeProfiles is not null)
        {
            foreach (var (profileName, profile) in nativeProfiles.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            {
                canonical.Append("\nprofile-key|")
                    .Append(profileName)
                    .Append('|')
                    .Append(GetString(profile, "InstanceID") ?? string.Empty);
            }
        }

        foreach (var outcome in entries
            .Where(entry => entry.EntryId != ConnectionSecurityActiveRuleEnumerationEntryId)
            .OrderBy(entry => entry.EntryId, StringComparer.Ordinal))
        {
            // The error of an entry with a configured value comes from the effective read.
            SecurityPolicyException? error = outcome.Status == SecurityPolicyEntryReadStatus.Read ? null : outcome.Error;
            canonical.Append('\n').Append(outcome.EntryId)
                .Append('|').Append((int)outcome.Status)
                .Append('|').Append(outcome.Entry?.Definition.ValueKind.ToString() ?? string.Empty)
                .Append('|').Append(outcome.Entry?.Configured.Status.ToString() ?? string.Empty)
                .Append('|').Append(FormatValue(outcome.Entry?.Configured.Value))
                .Append('|').Append(error?.Operation ?? string.Empty)
                .Append('|').Append(error?.NativeErrorCode?.Kind.ToString() ?? string.Empty)
                .Append('|').Append(error?.NativeErrorCode?.Code ?? string.Empty);
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString())));
    }

    private static string FormatValue(SecurityPolicyValue? value) => value switch
    {
        null => string.Empty,
        SecurityPolicyBooleanValue boolean => boolean.Value ? "true" : "false",
        SecurityPolicyIntegerValue integer => integer.Value.ToString(CultureInfo.InvariantCulture),
        SecurityPolicyDurationValue duration => duration.Value.Ticks.ToString(CultureInfo.InvariantCulture),
        SecurityPolicyIndefiniteDurationValue => "indefinite",
        SecurityPolicyStringValue text => text.Value,
        SecurityPolicyStringListValue strings => string.Concat(strings.Values.Select(item => item.Length.ToString(CultureInfo.InvariantCulture) + ":" + item)),
        SecurityPolicyEnumValue enumValue => enumValue.ValueId,
        SecurityPolicyRuleReferenceValue rule => rule.RuleId,
        SecurityPolicyCertificateReferenceValue certificate => $"{certificate.StoreId}|{certificate.CertificateId}",
        SecurityPolicyPrincipalListValue principals => string.Join(",", principals.Principals.Select(principal => principal.Sid)),
        _ => value.GetType().Name
    };

    private sealed record ProfileField(
        string Token,
        string NativeProperty,
        SecurityPolicyValueKind Kind,
        SecurityPolicyValueConstraint Constraint,
        string ProfileName = "");

    private sealed record FirewallRuleField(
        string Token,
        SecurityPolicyValueKind Kind,
        string? NativeProperty,
        CimType NativeType,
        string? FilterOption);

    private sealed record FilterReadResult(ImmutableArray<CimInstance> Instances, SecurityPolicyException? Error);

    private sealed record NativeReadState(
        SecurityPolicyFamilySnapshot Snapshot,
        Dictionary<string, CimInstance> NativeProfiles,
        ImmutableArray<CimInstance> NativeRules);
}
