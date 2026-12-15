using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Management.Infrastructure;

namespace Bwc.SecurityPolicy.Firewall;

/// <summary>
/// Reads local Windows Firewall and connection-security policy from the NetSecurity
/// provider's explicit local GPO policy store.
/// </summary>
public sealed class FirewallPolicyProvider : ISecurityPolicyProvider
{
    private const string DomainProfileName = "Domain";
    private const string PrivateProfileName = "Private";
    private const string PublicProfileName = "Public";
    public const string ConnectionSecurityActiveRuleEnumerationEntryId = "connection-security.active-rules.enumeration";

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

    public FirewallPolicyProvider(SecurityPolicyFamily family)
    {
        if (family is not (SecurityPolicyFamily.Firewall or SecurityPolicyFamily.ConnectionSecurity))
        {
            throw new ArgumentOutOfRangeException(
                nameof(family),
                family,
                "The firewall provider supports only Windows Firewall or connection-security policy.");
        }

        Family = family;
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

    /// <summary>Gets the captured static profile label; rule labels are supplied by their native display-name entry.</summary>
    public static string GetDisplayName(string entryId) => entryId switch
    {
        "firewall.profile.domain.enabled" => "Domain profile enabled",
        "firewall.profile.domain.default-inbound-action" => "Domain profile default inbound action",
        "firewall.profile.domain.default-outbound-action" => "Domain profile default outbound action",
        "firewall.profile.private.enabled" => "Private profile enabled",
        "firewall.profile.private.default-inbound-action" => "Private profile default inbound action",
        "firewall.profile.private.default-outbound-action" => "Private profile default outbound action",
        "firewall.profile.public.enabled" => "Public profile enabled",
        "firewall.profile.public.default-inbound-action" => "Public profile default inbound action",
        "firewall.profile.public.default-outbound-action" => "Public profile default outbound action",
        "firewall.rules.enumeration" => "Configured firewall rule enumeration",
        "connection-security.rules.enumeration" => "Configured connection-security rule enumeration",
        ConnectionSecurityActiveRuleEnumerationEntryId => "ActiveStore connection-security rule enumeration",
        _ => throw new KeyNotFoundException($"No fixed firewall resource key is mapped for entry '{entryId}'.")
    };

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
                using var session = new LocalNetSecurityCimSession();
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
            return Task.FromResult(new SecurityPolicyApplyResult(
                Family,
                changes.Target,
                changes.Changes.IsDefault
                    ? SecurityPolicyApplyStatus.ValidationRefused
                    : SecurityPolicyApplyStatus.NoOp,
                Wrote: false,
                Validation: changes.Changes.IsDefault
                    ? SecurityPolicyValidationResult.Invalid(
                        ImmutableArray.Create(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue)))
                    : null,
                Operations: ImmutableArray<SecurityPolicyApplyOperation>.Empty,
                RefreshedSnapshots: ImmutableArray<SecurityPolicyFamilySnapshot>.Empty));
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(CancelledBeforeWrite(changes));
        }

        return Task.FromResult(ValidationRefusal(
            changes,
            SecurityPolicyValidationResult.Invalid(
                ImmutableArray.Create(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue)))));
#else
        if (changes.Family != Family)
        {
            return Task.FromResult(ValidationRefusal(
                changes,
                SecurityPolicyValidationResult.Invalid(
                    ImmutableArray.Create(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidEntryId)))));
        }

        if (changes.Target != SecurityPolicyTarget.LocalMachine)
        {
            return Task.FromResult(ValidationRefusal(
                changes,
                SecurityPolicyValidationResult.Invalid(
                    ImmutableArray.Create(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidTarget)))));
        }

        if (changes.Changes.IsDefaultOrEmpty)
        {
            return Task.FromResult(new SecurityPolicyApplyResult(
                Family,
                changes.Target,
                changes.Changes.IsDefault
                    ? SecurityPolicyApplyStatus.ValidationRefused
                    : SecurityPolicyApplyStatus.NoOp,
                Wrote: false,
                Validation: changes.Changes.IsDefault
                    ? SecurityPolicyValidationResult.Invalid(
                        ImmutableArray.Create(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue)))
                    : null,
                Operations: ImmutableArray<SecurityPolicyApplyOperation>.Empty,
                RefreshedSnapshots: ImmutableArray<SecurityPolicyFamilySnapshot>.Empty));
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
            () => ContainsConnectionSecurityDescriptionChanges(changes)
                ? ApplyConnectionSecurityDescriptionCore(changes, cancellationToken)
                : ContainsFirewallRuleChanges(changes)
                    ? ApplyFirewallRuleCore(changes, cancellationToken)
                    : ApplyCore(changes, cancellationToken),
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

    private static bool ContainsFirewallRuleChanges(SecurityPolicyChangeSet changes) =>
        changes.Changes.Any(change => change is FirewallRuleCreateChange ||
            TryParseRuleFieldEntryId(change.EntryId, out _, out _) ||
            TryParseRuleIdentityEntryId(change.EntryId, out _, out _));

    private static bool ContainsConnectionSecurityDescriptionChanges(SecurityPolicyChangeSet changes) =>
        changes.Changes.Any(change => TryParseConnectionSecurityDescriptionEntryId(change.EntryId, out _));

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

    private NativeReadState ReadState(LocalNetSecurityCimSession session, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var observedAt = DateTimeOffset.UtcNow;
        var entries = ImmutableArray.CreateBuilder<SecurityPolicyEntryReadOutcome>();
        var nativeProfiles = new Dictionary<string, CimInstance>(StringComparer.OrdinalIgnoreCase);
        var activeProfiles = new Dictionary<string, CimInstance>(StringComparer.OrdinalIgnoreCase);
        var activeProfileErrors = new Dictionary<string, SecurityPolicyException>(StringComparer.OrdinalIgnoreCase);
        if (Family == SecurityPolicyFamily.Firewall)
        {
            ImmutableArray<CimInstance> localProfiles = ImmutableArray<CimInstance>.Empty;
            SecurityPolicyException? localProfileError = null;
            try
            {
                localProfiles = session.ReadProfiles();
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                localProfileError = ToProviderException("ReadLocalFirewallProfiles", null, error);
            }

            ImmutableArray<CimInstance> effectiveProfiles = ImmutableArray<CimInstance>.Empty;
            try
            {
                effectiveProfiles = session.ReadActiveProfiles();
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                var activeError = ToProviderException("ReadActiveFirewallProfiles", null, error);
                foreach (var profileName in ProfileNames)
                {
                    activeProfileErrors[profileName] = activeError;
                }
            }

            if (!effectiveProfiles.IsDefaultOrEmpty)
            {
                IndexActiveProfiles(effectiveProfiles, activeProfiles, activeProfileErrors);
            }
            else if (activeProfileErrors.Count == 0)
            {
                foreach (var profileName in ProfileNames)
                {
                    activeProfileErrors[profileName] = ProviderFailure(
                        "ReadActiveFirewallProfiles",
                        $"ActiveProfileMissing:{profileName}",
                        null);
                }
            }

            if (localProfileError is not null)
            {
                AppendFailedProfileEntries(entries, localProfileError, activeProfiles, activeProfileErrors);
            }
            else if (localProfiles.IsDefaultOrEmpty)
            {
                AppendFailedProfileEntries(
                    entries,
                    ProviderFailure("ReadLocalFirewallProfiles", "NoProfilesReturned", null),
                    activeProfiles,
                    activeProfileErrors);
            }
            else
            {
                AppendProfileEntries(localProfiles, entries, nativeProfiles, activeProfiles, activeProfileErrors);
            }
        }

        ImmutableArray<CimInstance> rules;
        try
        {
            rules = Family == SecurityPolicyFamily.Firewall
                ? session.ReadFirewallRules()
                : session.ReadConnectionSecurityRules();
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            entries.Add(FailedOutcome(
                GetRuleEnumerationEntryId(),
                SecurityPolicyValueKind.Integer,
                ToProviderException("ReadLocalPolicyRules", null, error)));
            rules = ImmutableArray<CimInstance>.Empty;
        }

        ImmutableArray<CimInstance> activeConnectionRules = ImmutableArray<CimInstance>.Empty;
        SecurityPolicyException? activeConnectionRuleError = null;
        if (Family == SecurityPolicyFamily.ConnectionSecurity)
        {
            try
            {
                activeConnectionRules = session.ReadActiveConnectionSecurityRules();
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                activeConnectionRuleError = ToProviderException("ReadActiveConnectionSecurityRules", null, error);
            }

            entries.Add(CreateActiveConnectionSecurityEnumeration(activeConnectionRules, activeConnectionRuleError));
        }

        if (!entries.Any(entry => entry.EntryId == GetRuleEnumerationEntryId()))
        {
            AppendRuleEntries(session, rules, entries, cancellationToken, activeConnectionRules, activeConnectionRuleError);
        }

        var revision = CreateRevision(Family, entries, nativeProfiles);
        var snapshot = new SecurityPolicyFamilySnapshot(
            Family,
            SecurityPolicyTarget.LocalMachine,
            revision,
            observedAt,
            entries.ToImmutable());
        return new NativeReadState(snapshot, nativeProfiles, rules);
    }

    private void AppendProfileEntries(
        ImmutableArray<CimInstance> profiles,
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        IDictionary<string, CimInstance> nativeProfiles,
        IReadOnlyDictionary<string, CimInstance> activeProfiles,
        IReadOnlyDictionary<string, SecurityPolicyException> activeProfileErrors)
    {
        var known = new Dictionary<string, List<CimInstance>>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in profiles)
        {
            var name = GetString(profile, "Name");
            if (string.IsNullOrWhiteSpace(name))
            {
                entries.Add(FailedOutcome(
                    "firewall.profile.unknown.identity",
                    SecurityPolicyValueKind.String,
                    ProviderFailure("ReadLocalFirewallProfiles", "ProfileNameUnavailable", null)));
                continue;
            }

            if (!known.TryGetValue(name, out var matches))
            {
                matches = [];
                known.Add(name, matches);
            }

            matches.Add(profile);
        }

        foreach (var profileName in ProfileNames)
        {
            if (!known.TryGetValue(profileName, out var matches) || matches.Count == 0)
            {
                var error = ProviderFailure("ReadLocalFirewallProfiles", $"ProfileMissing:{profileName}", null);
                AppendFailedProfileEntries(entries, error, activeProfiles, activeProfileErrors, profileName);
                continue;
            }

            if (matches.Count != 1)
            {
                var error = ProviderFailure("ReadLocalFirewallProfiles", $"ProfileIdentityAmbiguous:{profileName}", null);
                AppendFailedProfileEntries(entries, error, activeProfiles, activeProfileErrors, profileName);
                continue;
            }

            var profile = matches[0];
            nativeProfiles.Add(profileName, profile);
            foreach (var field in ProfileFields)
            {
                activeProfiles.TryGetValue(profileName, out var activeProfile);
                activeProfileErrors.TryGetValue(profileName, out var activeError);
                entries.Add(ReadProfileField(profileName, field, profile, activeProfile, activeError));
            }
        }

        foreach (var (name, matches) in known)
        {
            if (ProfileNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var profile in matches)
            {
                var identity = GetString(profile, "InstanceID") ?? name;
                entries.Add(new SecurityPolicyEntryReadOutcome(
                    $"firewall.profile.unmapped.{EncodeIdentity(identity)}.identity",
                    SecurityPolicyEntryReadStatus.Unsupported,
                    new SecurityPolicyEntrySnapshot(
                        new SecurityPolicyEntryDefinition(
                            $"firewall.profile.unmapped.{EncodeIdentity(identity)}.identity",
                            SecurityPolicyValueKind.String,
                            SecurityPolicyUnknownValueConstraint.Instance),
                        SecurityPolicyConfiguredValue.Configured(new SecurityPolicyStringValue(identity)),
                        SecurityPolicyEffectiveValue.Unknown),
                    ProviderFailure("ReadLocalFirewallProfiles", "UnknownProfileName", null)));
            }
        }
    }

    private static void IndexActiveProfiles(
        ImmutableArray<CimInstance> profiles,
        IDictionary<string, CimInstance> activeProfiles,
        IDictionary<string, SecurityPolicyException> activeProfileErrors)
    {
        var known = new Dictionary<string, List<CimInstance>>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in profiles)
        {
            var name = GetString(profile, "Name");
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            if (!known.TryGetValue(name, out var matches))
            {
                matches = [];
                known.Add(name, matches);
            }

            matches.Add(profile);
        }

        foreach (var profileName in ProfileNames)
        {
            if (!known.TryGetValue(profileName, out var matches) || matches.Count == 0)
            {
                activeProfileErrors[profileName] = new SecurityPolicyException(
                    SecurityPolicyFamily.Firewall,
                    "ReadActiveFirewallProfiles",
                    null,
                    new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, $"ActiveProfileMissing:{profileName}"),
                    "The active firewall provider did not return the requested profile.");
            }
            else if (matches.Count != 1)
            {
                activeProfileErrors[profileName] = new SecurityPolicyException(
                    SecurityPolicyFamily.Firewall,
                    "ReadActiveFirewallProfiles",
                    null,
                    new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, $"ActiveProfileAmbiguous:{profileName}"),
                    "The active firewall provider returned an ambiguous profile identity.");
            }
            else
            {
                activeProfiles[profileName] = matches[0];
                activeProfileErrors.Remove(profileName);
            }
        }
    }

    private void AppendFailedProfileEntries(
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        SecurityPolicyException error,
        IReadOnlyDictionary<string, CimInstance> activeProfiles,
        IReadOnlyDictionary<string, SecurityPolicyException> activeProfileErrors,
        string? profileName = null)
    {
        IEnumerable<string> profiles = profileName is null ? ProfileNames : [profileName];
        foreach (var name in profiles)
        {
            foreach (var field in ProfileFields)
            {
                var entryId = CreateProfileEntryId(name, field);
                activeProfiles.TryGetValue(name, out var activeProfile);
                activeProfileErrors.TryGetValue(name, out var activeError);
                var effective = ReadEffectiveProfileField(name, field, activeProfile, activeError, entryId);
                var localError = new SecurityPolicyException(
                    error.Family,
                    error.Operation,
                    entryId,
                    error.NativeErrorCode,
                    error.Message,
                    error.InnerException);
                entries.Add(new SecurityPolicyEntryReadOutcome(
                    entryId,
                    SecurityPolicyEntryReadStatus.Failed,
                    CreateEntry(
                        entryId,
                        field.Kind,
                        field.Constraint,
                        IsAccessDenied(localError)
                            ? SecurityPolicyConfiguredValue.Denied
                            : SecurityPolicyConfiguredValue.Unknown,
                        effective.Value),
                    localError));
            }
        }
    }

    private static SecurityPolicyEntryReadOutcome ReadProfileField(
        string profileName,
        ProfileField field,
        CimInstance profile,
        CimInstance? activeProfile,
        SecurityPolicyException? activeError)
    {
        var entryId = CreateProfileEntryId(profileName, field);
        var effective = ReadEffectiveProfileField(profileName, field, activeProfile, activeError, entryId);
        var propertyValue = GetCimValue(profile, field.NativeProperty);
        if (propertyValue is null)
        {
            return new SecurityPolicyEntryReadOutcome(
                entryId,
                SecurityPolicyEntryReadStatus.Failed,
                CreateEntry(
                    entryId,
                    field.Kind,
                    field.Constraint,
                    SecurityPolicyConfiguredValue.Unknown,
                    effective.Value),
                new SecurityPolicyException(
                    SecurityPolicyFamily.Firewall,
                    "ReadLocalFirewallProfiles",
                    entryId,
                    new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, "PropertyUnavailable"),
                    "The local firewall provider did not return a profile property."));
        }

        ushort raw;
        try
        {
            raw = Convert.ToUInt16(propertyValue, CultureInfo.InvariantCulture);
        }
        catch (Exception error) when (error is FormatException or InvalidCastException or OverflowException)
        {
            return new SecurityPolicyEntryReadOutcome(
                entryId,
                SecurityPolicyEntryReadStatus.Failed,
                CreateEntry(
                    entryId,
                    field.Kind,
                    field.Constraint,
                    SecurityPolicyConfiguredValue.Unknown,
                    effective.Value),
                new SecurityPolicyException(
                    SecurityPolicyFamily.Firewall,
                    "ReadLocalFirewallProfiles",
                    entryId,
                    new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, "ProfileValueDecodeFailed"),
                    "The local firewall provider returned a profile value with an unsupported representation.",
                    error));
        }
        SecurityPolicyConfiguredValue configured;
        if (field.NativeProperty == "Enabled")
        {
            configured = raw switch
            {
                0 => SecurityPolicyConfiguredValue.Configured(new SecurityPolicyBooleanValue(false)),
                1 => SecurityPolicyConfiguredValue.Configured(new SecurityPolicyBooleanValue(true)),
                2 => SecurityPolicyConfiguredValue.NotConfigured,
                _ => SecurityPolicyConfiguredValue.Unknown
            };
        }
        else
        {
            configured = raw switch
            {
                0 => SecurityPolicyConfiguredValue.NotConfigured,
                2 => SecurityPolicyConfiguredValue.Configured(new SecurityPolicyEnumValue("allow")),
                4 => SecurityPolicyConfiguredValue.Configured(new SecurityPolicyEnumValue("block")),
                _ => SecurityPolicyConfiguredValue.Unknown
            };
        }

        if (configured.Status == SecurityPolicyConfiguredValueStatus.Unknown)
        {
            return new SecurityPolicyEntryReadOutcome(
                entryId,
                SecurityPolicyEntryReadStatus.Unsupported,
                new SecurityPolicyEntrySnapshot(
                    new SecurityPolicyEntryDefinition(
                        entryId,
                        field.Kind,
                        SecurityPolicyUnknownValueConstraint.Instance),
                    configured,
                    effective.Value),
                new SecurityPolicyException(
                    SecurityPolicyFamily.Firewall,
                    "ReadLocalFirewallProfiles",
                    entryId,
                    new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, $"UnsupportedNativeValue:{raw}"),
                    "The local firewall provider returned a profile value that this provider does not interpret."));
        }

        return new SecurityPolicyEntryReadOutcome(
            entryId,
            SecurityPolicyEntryReadStatus.Read,
            new SecurityPolicyEntrySnapshot(
                new SecurityPolicyEntryDefinition(entryId, field.Kind, field.Constraint),
                configured,
                effective.Value),
            effective.Error);
    }

    private static (SecurityPolicyEffectiveValue Value, SecurityPolicyException? Error) ReadEffectiveProfileField(
        string profileName,
        ProfileField field,
        CimInstance? activeProfile,
        SecurityPolicyException? activeError,
        string entryId)
    {
        if (activeError is not null)
        {
            var error = new SecurityPolicyException(
                SecurityPolicyFamily.Firewall,
                activeError.Operation,
                entryId,
                activeError.NativeErrorCode,
                activeError.Message,
                activeError.InnerException);
            return (IsAccessDenied(activeError)
                ? SecurityPolicyEffectiveValue.Denied
                : SecurityPolicyEffectiveValue.Unknown, error);
        }

        if (activeProfile is null)
        {
            return (SecurityPolicyEffectiveValue.Unknown, new SecurityPolicyException(
                SecurityPolicyFamily.Firewall,
                "ReadActiveFirewallProfiles",
                entryId,
                new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, $"ActiveProfileMissing:{profileName}"),
                "The active firewall provider did not return the requested profile."));
        }

        var rawValue = GetCimValue(activeProfile, field.NativeProperty);
        if (rawValue is null)
        {
            return (SecurityPolicyEffectiveValue.Unknown, new SecurityPolicyException(
                SecurityPolicyFamily.Firewall,
                "ReadActiveFirewallProfiles",
                entryId,
                new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, "ActiveProfilePropertyUnavailable"),
                "The active firewall provider did not return the requested profile property."));
        }

        ushort raw;
        try
        {
            raw = Convert.ToUInt16(rawValue, CultureInfo.InvariantCulture);
        }
        catch (Exception error) when (error is FormatException or InvalidCastException or OverflowException)
        {
            return (SecurityPolicyEffectiveValue.Unknown, new SecurityPolicyException(
                SecurityPolicyFamily.Firewall,
                "ReadActiveFirewallProfiles",
                entryId,
                new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, "ActiveProfileValueDecodeFailed"),
                "The active firewall provider returned a profile value with an unsupported representation.",
                error));
        }

        SecurityPolicyValue? value = field.NativeProperty switch
        {
            "Enabled" when raw == 0 => new SecurityPolicyBooleanValue(false),
            "Enabled" when raw == 1 => new SecurityPolicyBooleanValue(true),
            "DefaultInboundAction" or "DefaultOutboundAction" when raw == 2 => new SecurityPolicyEnumValue("allow"),
            "DefaultInboundAction" or "DefaultOutboundAction" when raw == 4 => new SecurityPolicyEnumValue("block"),
            _ => null
        };
        return value is null
            ? (SecurityPolicyEffectiveValue.Unknown, new SecurityPolicyException(
                SecurityPolicyFamily.Firewall,
                "ReadActiveFirewallProfiles",
                entryId,
                new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, $"UnsupportedActiveValue:{raw}"),
                "The active firewall provider returned a profile value that this provider does not interpret."))
            : (SecurityPolicyEffectiveValue.Available(value), null);
    }

    private void AppendRuleEntries(
        LocalNetSecurityCimSession session,
        ImmutableArray<CimInstance> rules,
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        CancellationToken cancellationToken,
        ImmutableArray<CimInstance> activeConnectionRules,
        SecurityPolicyException? activeConnectionRuleError)
    {
        var enumerationId = GetRuleEnumerationEntryId();
        entries.Add(ReadOutcome(
            enumerationId,
            SecurityPolicyValueKind.Integer,
            SecurityPolicyUnconstrainedValue.Instance,
            SecurityPolicyConfiguredValue.Configured(new SecurityPolicyIntegerValue(rules.Length))));

        var identities = rules
            .Select(rule => (Rule: rule, Identity: GetNativeRuleIdentity(rule)))
            .ToImmutableArray();
        var duplicateIdentities = identities
            .GroupBy(pair => pair.Identity, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var pair in identities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var identity = pair.Identity;
            var encoded = EncodeIdentity(identity);
            var prefix = $"{GetRulePrefix(Family)}.{encoded}";
            var identityEntryId = $"{prefix}.identity";
            var identityValue = new SecurityPolicyRuleReferenceValue(identity);
            if (duplicateIdentities.Contains(identity) || identity.StartsWith("unsupported-native-identity:", StringComparison.Ordinal))
            {
                var errorCode = duplicateIdentities.Contains(identity)
                    ? "DuplicateNativeIdentity"
                    : "StableNativeIdentityUnavailable";
                entries.Add(new SecurityPolicyEntryReadOutcome(
                    identityEntryId,
                    SecurityPolicyEntryReadStatus.Unsupported,
                    CreateEntry(identityEntryId, SecurityPolicyValueKind.RuleReference, SecurityPolicyUnknownValueConstraint.Instance,
                        SecurityPolicyConfiguredValue.Configured(identityValue)),
                    ProviderFailure("ReadLocalPolicyRules", errorCode, null)));
            }
            else
            {
                entries.Add(ReadOutcome(
                    identityEntryId,
                    SecurityPolicyValueKind.RuleReference,
                    SecurityPolicyUnknownValueConstraint.Instance,
                    SecurityPolicyConfiguredValue.Configured(identityValue)));
            }

            AddNativeRuleText(entries, $"{prefix}.display-name", pair.Rule, "DisplayName");
            // A firewall rule created with an empty Description reads back with a NULL one: the same native state.
            AddNativeRuleText(entries, $"{prefix}.description", pair.Rule, "Description",
                nullIsEmpty: Family == SecurityPolicyFamily.Firewall);

            if (Family == SecurityPolicyFamily.Firewall)
            {
                AddFirewallDirection(entries, $"{prefix}.direction", pair.Rule);
                AddFirewallRuleFields(pair.Rule, prefix, entries);
                AppendFirewallRuleFilters(session, pair.Rule, prefix, entries, cancellationToken);
            }
            else
            {
                AddConnectionSecurityField(entries, $"{prefix}.inbound-security", pair.Rule, "InboundSecurity");
                AddConnectionSecurityField(entries, $"{prefix}.outbound-security", pair.Rule, "OutboundSecurity");
                AddConnectionSecurityFields(pair.Rule, prefix, entries);
            }
        }

        if (Family == SecurityPolicyFamily.ConnectionSecurity)
        {
            ApplyActiveConnectionSecurityValues(rules, activeConnectionRules, activeConnectionRuleError, entries);
        }
    }

    private SecurityPolicyEntryReadOutcome CreateActiveConnectionSecurityEnumeration(
        ImmutableArray<CimInstance> activeRules,
        SecurityPolicyException? error)
    {
        SecurityPolicyEntryDefinition definition = new(
            ConnectionSecurityActiveRuleEnumerationEntryId,
            SecurityPolicyValueKind.Integer,
            SecurityPolicyUnconstrainedValue.Instance);
        if (error is null)
        {
            return new SecurityPolicyEntryReadOutcome(
                ConnectionSecurityActiveRuleEnumerationEntryId,
                SecurityPolicyEntryReadStatus.Read,
                new SecurityPolicyEntrySnapshot(
                    definition,
                    SecurityPolicyConfiguredValue.NotApplicable,
                    SecurityPolicyEffectiveValue.Available(new SecurityPolicyIntegerValue(activeRules.Length))));
        }

        bool denied = IsActiveConnectionSecurityDenied(error);
        var entryError = new SecurityPolicyException(
            Family,
            error.Operation,
            ConnectionSecurityActiveRuleEnumerationEntryId,
            error.NativeErrorCode,
            error.Message,
            error.InnerException ?? error);
        return new SecurityPolicyEntryReadOutcome(
            ConnectionSecurityActiveRuleEnumerationEntryId,
            denied ? SecurityPolicyEntryReadStatus.Denied : SecurityPolicyEntryReadStatus.Failed,
            new SecurityPolicyEntrySnapshot(
                definition,
                SecurityPolicyConfiguredValue.NotApplicable,
                denied ? SecurityPolicyEffectiveValue.Denied : SecurityPolicyEffectiveValue.Unknown),
            entryError);
    }

    private void ApplyActiveConnectionSecurityValues(
        ImmutableArray<CimInstance> localRules,
        ImmutableArray<CimInstance> activeRules,
        SecurityPolicyException? activeError,
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries)
    {
        if (activeError is not null)
        {
            if (IsActiveConnectionSecurityDenied(activeError))
            {
                for (int index = 0; index < entries.Count; index++)
                {
                    SecurityPolicyEntryReadOutcome local = entries[index];
                    if (local.EntryId.StartsWith("connection-security.rule.", StringComparison.Ordinal) &&
                        !local.EntryId.EndsWith(".identity", StringComparison.Ordinal) &&
                        !local.EntryId.EndsWith(".display-name", StringComparison.Ordinal) &&
                        !local.EntryId.EndsWith(".description", StringComparison.Ordinal) &&
                        local.Status == SecurityPolicyEntryReadStatus.Read && local.Entry is not null)
                    {
                        entries[index] = local with
                        {
                            Entry = local.Entry with { Effective = SecurityPolicyEffectiveValue.Denied },
                        };
                    }
                }
            }

            return;
        }

        var localByIdentity = localRules
            .Select(rule => (Rule: rule, Identity: GetNativeRuleIdentity(rule)))
            .Where(pair => pair.Identity.StartsWith("key:", StringComparison.Ordinal))
            .GroupBy(pair => pair.Identity, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single().Rule, StringComparer.Ordinal);
        var activeByIdentity = activeRules
            .Select(rule => (Rule: rule, Identity: GetNativeRuleIdentity(rule)))
            .Where(pair => pair.Identity.StartsWith("key:", StringComparison.Ordinal))
            .GroupBy(pair => pair.Identity, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single().Rule, StringComparer.Ordinal);

        foreach ((string identity, CimInstance localRule) in localByIdentity)
        {
            if (!activeByIdentity.TryGetValue(identity, out CimInstance? activeRule))
            {
                continue;
            }

            string prefix = $"{GetRulePrefix(SecurityPolicyFamily.ConnectionSecurity)}.{EncodeIdentity(identity)}";
            var activeFields = ImmutableArray.CreateBuilder<SecurityPolicyEntryReadOutcome>();
            try
            {
                AddConnectionSecurityField(activeFields, prefix + ".inbound-security", activeRule, "InboundSecurity");
                AddConnectionSecurityField(activeFields, prefix + ".outbound-security", activeRule, "OutboundSecurity");
                AddConnectionSecurityFields(activeRule, prefix, activeFields);
            }
            catch (Exception error) when (error is InvalidCastException or FormatException or OverflowException or ArgumentException)
            {
                // Keep the successfully read Local GPO snapshot available if one active
                // rule exposes a value that this provider cannot safely interpret.
                continue;
            }

            foreach (SecurityPolicyEntryReadOutcome activeField in activeFields)
            {
                if (activeField.Status != SecurityPolicyEntryReadStatus.Read ||
                    activeField.Entry?.Configured is not { Status: SecurityPolicyConfiguredValueStatus.Configured, Value: { } value })
                {
                    continue;
                }

                SetConnectionSecurityEffectiveValue(entries, activeField.EntryId, value);
            }
        }
    }

    private static bool IsActiveConnectionSecurityDenied(SecurityPolicyException error) =>
        error.InnerException is UnauthorizedAccessException or System.Security.SecurityException ||
        error.InnerException is CimException
        {
            NativeErrorCode: Microsoft.Management.Infrastructure.NativeErrorCode.AccessDenied
        } ||
        error.NativeErrorCode?.Code.Contains("CIM=AccessDenied", StringComparison.OrdinalIgnoreCase) == true;

    private static void SetConnectionSecurityEffectiveValue(
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        string entryId,
        SecurityPolicyValue value)
    {
        int match = -1;
        for (int index = 0; index < entries.Count; index++)
        {
            if (!string.Equals(entries[index].EntryId, entryId, StringComparison.Ordinal))
            {
                continue;
            }

            if (match >= 0)
            {
                return;
            }

            match = index;
        }

        if (match < 0 || entries[match].Status != SecurityPolicyEntryReadStatus.Read || entries[match].Entry is null)
        {
            return;
        }

        SecurityPolicyEntryReadOutcome local = entries[match];
        entries[match] = local with
        {
            Entry = local.Entry! with { Effective = SecurityPolicyEffectiveValue.Available(value) },
        };
    }

    private void AddFirewallRuleFields(
        CimInstance rule,
        string prefix,
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries)
    {
        AddMappedEnum(entries, prefix + ".action", rule, "Action", "ReadLocalFirewallRules",
            (2, "allow"), (3, "allow-bypass"), (4, "block"));
        AddMappedEnum(entries, prefix + ".edge-traversal", rule, "EdgeTraversalPolicy", "ReadLocalFirewallRules",
            (0, "block"), (1, "allow"), (2, "defer-to-user"), (3, "defer-to-app"));
        AddNativeBoolean(entries, prefix + ".loose-source-mapping", rule, "LooseSourceMapping", "ReadLocalFirewallRules");
        AddNativeBoolean(entries, prefix + ".local-only-mapping", rule, "LocalOnlyMapping", "ReadLocalFirewallRules");
        AddNativeText(entries, prefix + ".rule-group", rule, "RuleGroup", SecurityPolicyValueKind.String);
        AddNativeStringList(entries, prefix + ".platforms", rule, "Platforms");
        AddNativeText(entries, prefix + ".owner", rule, "Owner", SecurityPolicyValueKind.String);
        AddNativeText(entries, prefix + ".package-family", rule, "PackageFamilyName", SecurityPolicyValueKind.String);
        AddNativeText(entries, prefix + ".policy-app-id", rule, "PolicyAppId", SecurityPolicyValueKind.String);
        AddNativeStringList(entries, prefix + ".remote-dynamic-keywords", rule, "RemoteDynamicKeywordAddresses");

        var enabledValue = GetCimValue(rule, "Enabled");
        if (enabledValue is null)
        {
            entries.Add(FailedOutcome(
                prefix + ".enabled",
                SecurityPolicyValueKind.Boolean,
                ProviderFailure("ReadLocalFirewallRules", "EnabledUnavailable", null)));
        }
        else
        {
            ushort raw = Convert.ToUInt16(enabledValue, CultureInfo.InvariantCulture);
            if (raw is not (1 or 2))
            {
                var entryId = prefix + ".enabled";
                entries.Add(new SecurityPolicyEntryReadOutcome(
                    entryId,
                    SecurityPolicyEntryReadStatus.Unsupported,
                    CreateEntry(entryId, SecurityPolicyValueKind.Boolean, SecurityPolicyUnknownValueConstraint.Instance,
                        SecurityPolicyConfiguredValue.Unknown),
                    ProviderFailure("ReadLocalFirewallRules", $"UnsupportedEnabled:{raw}", null)));
            }
            else
            {
                entries.Add(ReadOutcome(
                    prefix + ".enabled",
                    SecurityPolicyValueKind.Boolean,
                    SecurityPolicyUnconstrainedValue.Instance,
                    SecurityPolicyConfiguredValue.Configured(new SecurityPolicyBooleanValue(raw == 1))));
            }
        }

        AddNativeProfileSelection(entries, prefix + ".profiles", rule, "Profiles");
    }

    private void AppendFirewallRuleFilters(
        LocalNetSecurityCimSession session,
        CimInstance rule,
        string prefix,
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        CancellationToken cancellationToken)
    {
        var cache = new Dictionary<string, FilterReadResult>(StringComparer.Ordinal);
        FilterReadResult Read(string associationClass, string resultClass)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string key = associationClass + "|" + resultClass;
            if (cache.TryGetValue(key, out FilterReadResult? cached))
            {
                return cached;
            }

            try
            {
                var result = new FilterReadResult(session.ReadAssociatedInstances(rule, associationClass, resultClass), null);
                cache.Add(key, result);
                return result;
            }
            catch (Exception error)
            {
                var result = new FilterReadResult([], ToProviderException("ReadLocalFirewallRuleFilter", null, error));
                cache.Add(key, result);
                return result;
            }
        }

        var address = Read("MSFT_NetFirewallRuleFilterByAddress", "MSFT_NetAddressFilter");
        var application = Read("MSFT_NetFirewallRuleFilterByApplication", "MSFT_NetApplicationFilter");
        var service = Read("MSFT_NetFirewallRuleFilterByService", "MSFT_NetServiceFilter");
        var protocolPort = Read("MSFT_NetFirewallRuleFilterByProtocolPort", "MSFT_NetProtocolPortFilter");
        var @interface = Read("MSFT_NetFirewallRuleFilterByInterface", "MSFT_NetInterfaceFilter");
        var interfaceType = Read("MSFT_NetFirewallRuleFilterByInterfaceType", "MSFT_NetInterfaceTypeFilter");
        var security = Read("MSFT_NetFirewallRuleFilterBySecurity", "MSFT_NetNetworkLayerSecurityFilter");

        AddAssociatedFilterField(prefix, entries, address, "firewall.filter.address", "LocalAddress", "local-addresses", SecurityPolicyValueKind.StringList);
        AddAssociatedFilterField(prefix, entries, address, "firewall.filter.address", "RemoteAddress", "remote-addresses", SecurityPolicyValueKind.StringList);
        AddAssociatedFilterField(prefix, entries, application, "firewall.filter.application", "AppPath", "program", SecurityPolicyValueKind.String);
        AddAssociatedFilterField(prefix, entries, application, "firewall.filter.application", "Package", "package", SecurityPolicyValueKind.String);
        AddAssociatedFilterField(prefix, entries, service, "firewall.filter.service", "ServiceName", "service", SecurityPolicyValueKind.String);
        AddAssociatedFilterField(prefix, entries, protocolPort, "firewall.filter.protocol-port", "Protocol", "protocol", SecurityPolicyValueKind.String);
        AddAssociatedFilterField(prefix, entries, protocolPort, "firewall.filter.protocol-port", "LocalPort", "local-ports", SecurityPolicyValueKind.StringList);
        AddAssociatedFilterField(prefix, entries, protocolPort, "firewall.filter.protocol-port", "RemotePort", "remote-ports", SecurityPolicyValueKind.StringList);
        AddAssociatedFilterField(prefix, entries, protocolPort, "firewall.filter.protocol-port", "IcmpType", "icmp-type", SecurityPolicyValueKind.StringList);
        AddAssociatedFilterField(prefix, entries, @interface, "firewall.filter.interface", "InterfaceAlias", "interfaces", SecurityPolicyValueKind.StringList);
        AddAssociatedFilterField(prefix, entries, interfaceType, "firewall.filter.interface-type", "InterfaceType", "interface-types", SecurityPolicyValueKind.Integer);
        if (security.Error is not null || security.Instances.Length != 1)
        {
            AddAssociatedFilterField(prefix, entries, security, "firewall.filter.security", "Authentication", "authentication", SecurityPolicyValueKind.Enum);
            AddAssociatedFilterField(prefix, entries, security, "firewall.filter.security", "Encryption", "encryption", SecurityPolicyValueKind.Enum);
        }
        else
        {
            CimInstance securityFilter = security.Instances[0];
            AddMappedEnum(entries, prefix + ".authentication", securityFilter, "Authentication", "ReadLocalFirewallRuleFilter",
                (0, "not-required"), (1, "required"), (2, "no-encap"));
            AddMappedEnum(entries, prefix + ".encryption", securityFilter, "Encryption", "ReadLocalFirewallRuleFilter",
                (0, "not-required"), (1, "required"), (2, "dynamic"));
        }
        AddAssociatedFilterField(prefix, entries, security, "firewall.filter.security", "LocalUsers", "local-users", SecurityPolicyValueKind.String);
        AddAssociatedFilterField(prefix, entries, security, "firewall.filter.security", "RemoteUsers", "remote-users", SecurityPolicyValueKind.String);
        AddAssociatedFilterField(prefix, entries, security, "firewall.filter.security", "RemoteMachines", "remote-machines", SecurityPolicyValueKind.String);
        AddAssociatedFilterField(prefix, entries, security, "firewall.filter.security", "OverrideBlockRules", "override-block-rules", SecurityPolicyValueKind.Boolean);
    }

    private const string AnyFilterValue = "Any";

    private static readonly ImmutableHashSet<string> NullMeansAnyFilterProperties = ImmutableHashSet.Create(
        StringComparer.OrdinalIgnoreCase, "LocalAddress", "RemoteAddress", "LocalPort", "RemotePort", "ServiceName", "AppPath");

    private void AddAssociatedFilterField(
        string prefix,
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        FilterReadResult filters,
        string association,
        string propertyName,
        string token,
        SecurityPolicyValueKind kind)
    {
        var entryId = prefix + "." + token;
        if (filters.Error is not null)
        {
            entries.Add(FailedOutcome(entryId, kind, WithEntryId(filters.Error, entryId)));
            return;
        }

        if (filters.Instances.Length != 1)
        {
            entries.Add(new SecurityPolicyEntryReadOutcome(
                entryId,
                SecurityPolicyEntryReadStatus.Failed,
                Error: WithEntryId(ProviderFailure("ReadLocalFirewallRuleFilter", $"{association}Count:{filters.Instances.Length}", null), entryId)));
            return;
        }

        CimInstance filter = filters.Instances[0];
        if (Family == SecurityPolicyFamily.Firewall && NullMeansAnyFilterProperties.Contains(propertyName) &&
            kind is SecurityPolicyValueKind.String or SecurityPolicyValueKind.StringList &&
            GetCimValue(filter, propertyName) is null &&
            filter.CimInstanceProperties.Any(property => string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase)))
        {
            // The property exists and is NULL, which is how the native filter reports Any.
            // A missing property or a wrong type stays as before.
            entries.Add(kind == SecurityPolicyValueKind.String
                ? ReadOutcome(
                    entryId,
                    kind,
                    new SecurityPolicyStringConstraint(0, 32768),
                    SecurityPolicyConfiguredValue.Configured(new SecurityPolicyStringValue(AnyFilterValue)))
                : ReadOutcome(
                    entryId,
                    kind,
                    new SecurityPolicyStringListConstraint(0, 256),
                    SecurityPolicyConfiguredValue.Configured(new SecurityPolicyStringListValue([AnyFilterValue]))));
            return;
        }

        switch (kind)
        {
            case SecurityPolicyValueKind.String:
                AddNativeText(entries, entryId, filter, propertyName, kind);
                break;
            case SecurityPolicyValueKind.StringList:
                AddNativeStringList(entries, entryId, filter, propertyName);
                break;
            case SecurityPolicyValueKind.Boolean:
                AddNativeBoolean(entries, entryId, filter, propertyName, "ReadLocalFirewallRuleFilter");
                break;
            case SecurityPolicyValueKind.Integer:
                AddNativeInteger(entries, entryId, filter, propertyName, "ReadLocalFirewallRuleFilter");
                break;
            default:
                entries.Add(FailedOutcome(entryId, kind, ProviderFailure("ReadLocalFirewallRuleFilter", "UnsupportedFilterValueKind", null)));
                break;
        }
    }

    private void AddConnectionSecurityFields(
        CimInstance rule,
        string prefix,
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries)
    {
        AddMappedEnum(entries, prefix + ".mode", rule, "Mode", "ReadLocalConnectionSecurityRules",
            (0, "none"), (2, "tunnel"), (3, "transport"));
        AddNativeProfileSelection(entries, prefix + ".profiles", rule, "Profiles");
        AddNativeInteger(entries, prefix + ".tunnel-type", rule, "TunnelType", "ReadLocalConnectionSecurityRules");
        AddNativeBoolean(entries, prefix + ".require-authorization", rule, "RequireAuthorization", "ReadLocalConnectionSecurityRules");
        AddNativeBoolean(entries, prefix + ".bypass-tunnel-if-encrypted", rule, "BypassTunnelIfEncrypted", "ReadLocalConnectionSecurityRules");
        AddNativeBoolean(entries, prefix + ".allow-set-key", rule, "AllowSetKey", "ReadLocalConnectionSecurityRules");
        AddNativeBoolean(entries, prefix + ".allow-watch-key", rule, "AllowWatchKey", "ReadLocalConnectionSecurityRules");
        AddNativeText(entries, prefix + ".users", rule, "Users", SecurityPolicyValueKind.String);
        AddNativeText(entries, prefix + ".machines", rule, "Machines", SecurityPolicyValueKind.String);
        AddNativeStringList(entries, prefix + ".local-tunnel-endpoints", rule, "LocalTunnelEndpoint");
        AddNativeStringList(entries, prefix + ".remote-tunnel-endpoints", rule, "RemoteTunnelEndpoint");
        AddNativeText(entries, prefix + ".remote-tunnel-endpoint-dns", rule, "RemoteTunnelEndpointDNSName", SecurityPolicyValueKind.String);
        AddNativeInteger(entries, prefix + ".max-return-path-lifetime", rule, "MaxReturnPathLifetimeSeconds", "ReadLocalConnectionSecurityRules");
        AddNativeText(entries, prefix + ".main-mode-crypto-set", rule, "MainModeCryptoSet", SecurityPolicyValueKind.String);
        AddNativeText(entries, prefix + ".quick-mode-crypto-set", rule, "QuickModeCryptoSet", SecurityPolicyValueKind.String);
        AddNativeText(entries, prefix + ".phase1-auth-set", rule, "Phase1AuthSet", SecurityPolicyValueKind.String);
        AddNativeText(entries, prefix + ".phase2-auth-set", rule, "Phase2AuthSet", SecurityPolicyValueKind.String);
        AddNativeStringList(entries, prefix + ".platforms", rule, "Platforms");
        AddNativeText(entries, prefix + ".rule-group", rule, "RuleGroup", SecurityPolicyValueKind.String);
    }

    private void AddMappedEnum(
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        string entryId,
        CimInstance instance,
        string propertyName,
        string operation,
        params (ushort NativeValue, string ValueId)[] values)
    {
        var rawValue = GetCimValue(instance, propertyName);
        if (rawValue is null)
        {
            entries.Add(FailedOutcome(entryId, SecurityPolicyValueKind.Enum, ProviderFailure(operation, $"{propertyName}Unavailable", null)));
            return;
        }

        ushort raw;
        try
        {
            raw = Convert.ToUInt16(rawValue, CultureInfo.InvariantCulture);
        }
        catch (Exception error) when (error is InvalidCastException or FormatException or OverflowException)
        {
            entries.Add(FailedOutcome(entryId, SecurityPolicyValueKind.Enum, ToProviderException(operation, entryId, error)));
            return;
        }

        string? valueId = values.Where(pair => pair.NativeValue == raw).Select(pair => pair.ValueId).FirstOrDefault();
        if (valueId is null)
        {
            entries.Add(UnsupportedNativeEnum(entryId, SecurityPolicyValueKind.Enum, $"native-{raw}",
                ProviderFailure(operation, $"Unsupported{propertyName}:{raw}", null)));
            return;
        }

        entries.Add(ReadOutcome(
            entryId,
            SecurityPolicyValueKind.Enum,
            new SecurityPolicyEnumConstraint(values.Select(pair => pair.ValueId).ToImmutableArray()),
            SecurityPolicyConfiguredValue.Configured(new SecurityPolicyEnumValue(valueId))));
    }

    private void AddNativeBoolean(
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        string entryId,
        CimInstance instance,
        string propertyName,
        string operation)
    {
        var value = GetCimValue(instance, propertyName);
        if (value is null)
        {
            entries.Add(FailedOutcome(entryId, SecurityPolicyValueKind.Boolean, ProviderFailure(operation, $"{propertyName}Unavailable", null)));
            return;
        }

        try
        {
            entries.Add(ReadOutcome(
                entryId,
                SecurityPolicyValueKind.Boolean,
                SecurityPolicyUnconstrainedValue.Instance,
                SecurityPolicyConfiguredValue.Configured(new SecurityPolicyBooleanValue(Convert.ToBoolean(value, CultureInfo.InvariantCulture)))));
        }
        catch (Exception error) when (error is InvalidCastException or FormatException or OverflowException)
        {
            entries.Add(FailedOutcome(entryId, SecurityPolicyValueKind.Boolean, ToProviderException(operation, entryId, error)));
        }
    }

    private void AddNativeInteger(
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        string entryId,
        CimInstance instance,
        string propertyName,
        string operation)
    {
        var value = GetCimValue(instance, propertyName);
        if (value is null)
        {
            entries.Add(new SecurityPolicyEntryReadOutcome(
                entryId,
                SecurityPolicyEntryReadStatus.Unknown,
                CreateEntry(entryId, SecurityPolicyValueKind.Integer, SecurityPolicyUnknownValueConstraint.Instance,
                    SecurityPolicyConfiguredValue.Unknown)));
            return;
        }

        try
        {
            entries.Add(ReadOutcome(
                entryId,
                SecurityPolicyValueKind.Integer,
                SecurityPolicyUnknownValueConstraint.Instance,
                SecurityPolicyConfiguredValue.Configured(new SecurityPolicyIntegerValue(Convert.ToInt64(value, CultureInfo.InvariantCulture)))));
        }
        catch (Exception error) when (error is InvalidCastException or FormatException or OverflowException)
        {
            entries.Add(FailedOutcome(entryId, SecurityPolicyValueKind.Integer, ToProviderException(operation, entryId, error)));
        }
    }

    private void AddNativeText(
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        string entryId,
        CimInstance instance,
        string propertyName,
        SecurityPolicyValueKind kind)
    {
        var value = GetCimValue(instance, propertyName);
        if (value is null)
        {
            entries.Add(new SecurityPolicyEntryReadOutcome(
                entryId,
                SecurityPolicyEntryReadStatus.Unknown,
                CreateEntry(entryId, kind, SecurityPolicyUnknownValueConstraint.Instance,
                    SecurityPolicyConfiguredValue.Unknown)));
            return;
        }

        if (value is not string text)
        {
            entries.Add(FailedOutcome(entryId, kind, ProviderFailure("ReadLocalPolicyRuleText", $"{propertyName}TypeMismatch", null)));
            return;
        }

        entries.Add(ReadOutcome(
            entryId,
            kind,
            new SecurityPolicyStringConstraint(0, 32768),
            SecurityPolicyConfiguredValue.Configured(new SecurityPolicyStringValue(text))));
    }

    private void AddNativeStringList(
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        string entryId,
        CimInstance instance,
        string propertyName)
    {
        var value = GetCimValue(instance, propertyName);
        if (value is null)
        {
            entries.Add(new SecurityPolicyEntryReadOutcome(
                entryId,
                SecurityPolicyEntryReadStatus.Unknown,
                CreateEntry(entryId, SecurityPolicyValueKind.StringList, SecurityPolicyUnknownValueConstraint.Instance,
                    SecurityPolicyConfiguredValue.Unknown)));
            return;
        }

        if (value is not IEnumerable<string> values)
        {
            entries.Add(FailedOutcome(entryId, SecurityPolicyValueKind.StringList, ProviderFailure("ReadLocalPolicyRuleList", $"{propertyName}TypeMismatch", null)));
            return;
        }

        string[] exact = values.ToArray();
        entries.Add(ReadOutcome(
            entryId,
            SecurityPolicyValueKind.StringList,
            new SecurityPolicyStringListConstraint(0, 256),
            SecurityPolicyConfiguredValue.Configured(new SecurityPolicyStringListValue(exact))));
    }

    private void AddNativeProfileSelection(
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        string entryId,
        CimInstance instance,
        string propertyName)
    {
        var value = GetCimValue(instance, propertyName);
        if (value is null)
        {
            entries.Add(FailedOutcome(entryId, SecurityPolicyValueKind.StringList, ProviderFailure("ReadLocalPolicyRules", $"{propertyName}Unavailable", null)));
            return;
        }

        ushort raw;
        try
        {
            raw = Convert.ToUInt16(value, CultureInfo.InvariantCulture);
        }
        catch (Exception error) when (error is InvalidCastException or FormatException or OverflowException)
        {
            entries.Add(FailedOutcome(entryId, SecurityPolicyValueKind.StringList, ToProviderException("ReadLocalPolicyRules", entryId, error)));
            return;
        }

        if ((raw & ~0x7) != 0)
        {
            entries.Add(new SecurityPolicyEntryReadOutcome(
                entryId,
                SecurityPolicyEntryReadStatus.Unsupported,
                CreateEntry(entryId, SecurityPolicyValueKind.StringList, SecurityPolicyUnknownValueConstraint.Instance,
                    SecurityPolicyConfiguredValue.Configured(new SecurityPolicyStringListValue([$"native-{raw}"]))),
                ProviderFailure("ReadLocalPolicyRules", $"Unsupported{propertyName}:{raw}", null)));
            return;
        }

        ImmutableArray<string> profiles;
        if (raw == 0)
        {
            profiles = ["any"];
        }
        else
        {
            var builder = ImmutableArray.CreateBuilder<string>();
            if ((raw & 0x1) != 0) builder.Add("domain");
            if ((raw & 0x2) != 0) builder.Add("private");
            if ((raw & 0x4) != 0) builder.Add("public");
            profiles = builder.ToImmutable();
        }
        entries.Add(ReadOutcome(
            entryId,
            SecurityPolicyValueKind.StringList,
            new SecurityPolicyStringListConstraint(1, 3),
            SecurityPolicyConfiguredValue.Configured(new SecurityPolicyStringListValue(profiles))));
    }

    private SecurityPolicyEntryReadOutcome UnsupportedNativeEnum(
        string entryId,
        SecurityPolicyValueKind kind,
        string valueId,
        SecurityPolicyException error) =>
        new(
            entryId,
            SecurityPolicyEntryReadStatus.Unsupported,
            CreateEntry(entryId, kind, SecurityPolicyUnknownValueConstraint.Instance,
                SecurityPolicyConfiguredValue.Configured(new SecurityPolicyEnumValue(valueId))),
            WithEntryId(error, entryId));

    private static SecurityPolicyException WithEntryId(SecurityPolicyException error, string entryId) =>
        string.Equals(error.EntryId, entryId, StringComparison.Ordinal)
            ? error
            : new SecurityPolicyException(error.Family, error.Operation, entryId, error.NativeErrorCode, error.Message, error.InnerException);

    private void AddFirewallDirection(
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        string entryId,
        CimInstance rule)
    {
        var value = GetCimValue(rule, "Direction");
        if (value is null)
        {
            entries.Add(FailedOutcome(
                entryId,
                SecurityPolicyValueKind.Enum,
                ProviderFailure("ReadLocalFirewallRules", "DirectionUnavailable", null)));
            return;
        }

            var raw = Convert.ToUInt16(value, CultureInfo.InvariantCulture);
        var direction = raw switch
        {
            1 => "inbound",
            2 => "outbound",
            _ => null
        };
        if (direction is null)
        {
            entries.Add(new SecurityPolicyEntryReadOutcome(
                entryId,
                SecurityPolicyEntryReadStatus.Unsupported,
                CreateEntry(
                    entryId,
                    SecurityPolicyValueKind.Enum,
                    SecurityPolicyUnknownValueConstraint.Instance,
                    SecurityPolicyConfiguredValue.Configured(new SecurityPolicyEnumValue($"native-{raw}"))),
                ProviderFailure("ReadLocalFirewallRules", $"UnsupportedDirection:{raw}", null)));
            return;
        }

        entries.Add(ReadOutcome(
            entryId,
            SecurityPolicyValueKind.Enum,
            SecurityPolicyUnknownValueConstraint.Instance,
            SecurityPolicyConfiguredValue.Configured(new SecurityPolicyEnumValue(direction))));
    }

    private void AddConnectionSecurityField(
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        string entryId,
        CimInstance rule,
        string propertyName)
    {
        var value = GetCimValue(rule, propertyName);
        if (value is null)
        {
            entries.Add(FailedOutcome(
                entryId,
                SecurityPolicyValueKind.Enum,
                ProviderFailure("ReadLocalConnectionSecurityRules", $"{propertyName}Unavailable", null)));
            return;
        }

        var raw = Convert.ToUInt16(value, CultureInfo.InvariantCulture);
        var security = raw switch
        {
            0 => "none",
            1 => "request",
            2 => "require",
            _ => $"native-{raw}"
        };
        entries.Add(new SecurityPolicyEntryReadOutcome(
            entryId,
            raw <= 2 ? SecurityPolicyEntryReadStatus.Read : SecurityPolicyEntryReadStatus.Unsupported,
            CreateEntry(
                entryId,
                SecurityPolicyValueKind.Enum,
                SecurityPolicyUnknownValueConstraint.Instance,
                SecurityPolicyConfiguredValue.Configured(new SecurityPolicyEnumValue(security))),
            raw <= 2 ? null : ProviderFailure("ReadLocalConnectionSecurityRules", $"Unsupported{propertyName}:{raw}", null)));
    }

    private void AddNativeRuleText(
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        string entryId,
        CimInstance rule,
        string propertyName,
        bool nullIsEmpty = false)
    {
        var value = GetString(rule, propertyName);
        if (value is null && nullIsEmpty && GetCimValue(rule, propertyName) is null &&
            rule.CimInstanceProperties.Any(property => string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase)))
        {
            // The property exists and is NULL (unset); a property that is missing or not a string stays a failed entry.
            value = string.Empty;
        }

        if (value is null)
        {
            entries.Add(FailedOutcome(
                entryId,
                SecurityPolicyValueKind.String,
                new SecurityPolicyException(
                    Family,
                    "ReadLocalPolicyRules",
                    entryId,
                    new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, $"{propertyName}Unavailable"),
                    "The local rule provider did not return the requested text property.")));
            return;
        }

        entries.Add(ReadOutcome(
            entryId,
            SecurityPolicyValueKind.String,
            SecurityPolicyUnknownValueConstraint.Instance,
            SecurityPolicyConfiguredValue.Configured(new SecurityPolicyStringValue(value))));
    }

    private string GetRuleEnumerationEntryId() => Family switch
    {
        SecurityPolicyFamily.Firewall => "firewall.rules.enumeration",
        SecurityPolicyFamily.ConnectionSecurity => "connection-security.rules.enumeration",
        _ => throw new ArgumentOutOfRangeException(nameof(Family), Family, "The family is not a rule family.")
    };

    private static string GetNativeRuleIdentity(CimInstance rule)
        => FirewallNativeRuleKeySchema.GetIdentity(rule);

    private static object? GetCimValue(CimInstance instance, string propertyName) =>
        instance.CimInstanceProperties.FirstOrDefault(
            property => string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))?.Value;

    private static string? GetString(CimInstance instance, string propertyName)
    {
        var value = GetCimValue(instance, propertyName);
        return value as string;
    }

    private static SecurityPolicyEntryReadOutcome ReadOutcome(
        string entryId,
        SecurityPolicyValueKind kind,
        SecurityPolicyValueConstraint constraint,
        SecurityPolicyConfiguredValue configured) =>
        new(
            entryId,
            SecurityPolicyEntryReadStatus.Read,
            CreateEntry(entryId, kind, constraint, configured));

    private static SecurityPolicyEntryReadOutcome FailedOutcome(
        string entryId,
        SecurityPolicyValueKind kind,
        SecurityPolicyException error)
    {
        var entryError = string.Equals(error.EntryId, entryId, StringComparison.Ordinal)
            ? error
            : new SecurityPolicyException(
                error.Family,
                error.Operation,
                entryId,
                error.NativeErrorCode,
                error.Message,
                error.InnerException);
        return new SecurityPolicyEntryReadOutcome(entryId, SecurityPolicyEntryReadStatus.Failed, Error: entryError);
    }

    private static SecurityPolicyEntrySnapshot CreateEntry(
        string entryId,
        SecurityPolicyValueKind kind,
        SecurityPolicyValueConstraint constraint,
        SecurityPolicyConfiguredValue configured,
        SecurityPolicyEffectiveValue? effective = null) =>
        new(
            new SecurityPolicyEntryDefinition(entryId, kind, constraint),
            configured,
            effective ?? SecurityPolicyEffectiveValue.Unknown);

    private SecurityPolicyFamilySnapshot CreateFailedSnapshot(SecurityPolicyException error, DateTimeOffset observedAt)
    {
        var entries = ImmutableArray.CreateBuilder<SecurityPolicyEntryReadOutcome>();
        if (Family == SecurityPolicyFamily.Firewall)
        {
            AppendFailedProfileEntries(
                entries,
                error,
                new Dictionary<string, CimInstance>(StringComparer.OrdinalIgnoreCase),
                new Dictionary<string, SecurityPolicyException>(StringComparer.OrdinalIgnoreCase));
        }

        entries.Add(FailedOutcome(GetRuleEnumerationEntryId(), SecurityPolicyValueKind.Integer, error));
        if (Family == SecurityPolicyFamily.ConnectionSecurity)
        {
            entries.Add(CreateActiveConnectionSecurityEnumeration([], error));
        }

        return new SecurityPolicyFamilySnapshot(
            Family,
            SecurityPolicyTarget.LocalMachine,
            CreateRevision(Family, entries),
            observedAt,
            entries.ToImmutable());
    }

#if !BWC_E2E
    private SecurityPolicyApplyResult ApplyFirewallRuleCore(SecurityPolicyChangeSet changes, CancellationToken cancellationToken)
    {
        var operations = ImmutableArray.CreateBuilder<SecurityPolicyApplyOperation>();
        ImmutableArray<string> changedIds = changes.Changes.Select(change => change.EntryId).ToImmutableArray();
        bool wrote = false;
        LocalNetSecurityCimSession session;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            session = new LocalNetSecurityCimSession();
        }
        catch (OperationCanceledException)
        {
            return CancelledBeforeWrite(changes);
        }
        catch (Exception error)
        {
            SecurityPolicyException failure = ToProviderException("OpenLocalNetSecurityCimSession", null, error);
            operations.Add(new SecurityPolicyApplyOperation(
                "OpenLocalNetSecurityCimSession",
                changedIds,
                SecurityPolicyOperationStatus.Failed,
                failure.NativeErrorCode));
            return ApplyFailure(changes, GetFailureStatus(failure), failure, operations.ToImmutable(), false, []);
        }

        using (session)
        {
            NativeReadState before;
            try
            {
                before = ReadState(session, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return CancelledBeforeWrite(changes);
            }
            catch (Exception error)
            {
                SecurityPolicyException failure = ToProviderException("ReadBeforeFirewallRuleEdit", null, error);
                operations.Add(new SecurityPolicyApplyOperation(
                    "ReadBeforeFirewallRuleEdit",
                    changedIds,
                    SecurityPolicyOperationStatus.Failed,
                    failure.NativeErrorCode));
                return ApplyFailure(changes, GetFailureStatus(failure), failure, operations.ToImmutable(), false, []);
            }

            if (!string.Equals(changes.ExpectedRevision, before.Snapshot.Revision, StringComparison.Ordinal))
            {
                return ApplyFailure(
                    changes,
                    SecurityPolicyApplyStatus.StaleRevision,
                    ProviderFailure("CheckFirewallRuleRevision", "StaleRevision", null),
                    [new SecurityPolicyApplyOperation("CheckFirewallRuleRevision", changedIds, SecurityPolicyOperationStatus.NotStarted)],
                    false,
                    [before.Snapshot]);
            }

            if (!TryValidateRuleOperations(changes, before, out SecurityPolicyValidationResult? ruleValidation))
            {
                return ValidationRefusal(changes, ruleValidation!, [before.Snapshot]);
            }

            var createdIdentities = new Dictionary<string, string>(StringComparer.Ordinal);
            var groups = changes.Changes
                .GroupBy(change => RuleOperationGroupKey(change))
                .ToArray();
            foreach (var group in groups)
            {
                ImmutableArray<string> ids = group.Select(change => change.EntryId).ToImmutableArray();
                if (cancellationToken.IsCancellationRequested)
                {
                    AddNotStartedRuleGroups(operations, groups, group, includeCurrent: true);
                    var reread = TryReadAfterWrite(session, operations, changedIds);
                    if (reread.Error is not null)
                    {
                        return ApplyFailure(changes, SecurityPolicyApplyStatus.PartialFailure, reread.Error,
                            operations.ToImmutable(), wrote, reread.Snapshot is null ? [] : [reread.Snapshot]);
                    }

                    return new SecurityPolicyApplyResult(
                        Family,
                        changes.Target,
                        SecurityPolicyApplyStatus.Cancelled,
                        wrote,
                        Operations: operations.ToImmutable(),
                        RefreshedSnapshots: reread.Snapshot is null ? [] : [reread.Snapshot]);
                }

                try
                {
                    if (group.First() is FirewallRuleCreateChange create)
                    {
                        if (before.NativeRules.Any(rule => string.Equals(
                            GetString(rule, "DisplayName") ?? GetString(rule, "ElementName"),
                            create.Draft.DisplayName,
                            StringComparison.OrdinalIgnoreCase)))
                        {
                            SecurityPolicyValidationResult duplicate = SecurityPolicyValidationResult.Invalid(
                                [new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ConstraintViolation, create.EntryId)]);
                            return ValidationRefusal(changes, duplicate, [before.Snapshot]);
                        }

                        string nativeName = "BWC-" + Guid.NewGuid().ToString("N");
                        (IReadOnlyCollection<FirewallNativeValue> nativeFields, IReadOnlyCollection<FirewallNativeValue> filterFields) =
                            CreateNativeValues(create.Draft);
                        CimInstance created = session.CreateFirewallRule(nativeName, nativeFields, filterFields);
                        wrote = true;
                        operations.Add(new SecurityPolicyApplyOperation(
                            "CreateLocalFirewallRule",
                            ids,
                            SecurityPolicyOperationStatus.Completed));
                        string identity = GetNativeRuleIdentity(created);
                        if (identity.StartsWith("unsupported-native-identity:", StringComparison.Ordinal))
                        {
                            throw ProviderFailure("CreateLocalFirewallRule", "CreatedIdentityUnavailable", null);
                        }

                        createdIdentities.Add(create.EntryId, identity);
                        // An absent status is unknown, not a failure; the reread must show the rule enabled.
                        uint? enableResult = session.InvokeRuleMethod(created, "Enable");
                        if (enableResult is not (null or 0))
                        {
                            throw ProviderFailure("SetLocalFirewallRuleEnabled", $"EnableReturn:{enableResult}", null);
                        }

                        operations.Add(new SecurityPolicyApplyOperation(
                            "SetLocalFirewallRuleEnabled",
                            ids,
                            SecurityPolicyOperationStatus.Completed));
                    }
                    else
                    {
                        string nativeIdentity = GetRuleIdentityForGroup(group);
                        CimInstance rule = FindUniqueNativeRule(before.NativeRules, nativeIdentity, out string identityError)
                            ?? throw ProviderFailure("ResolveLocalFirewallRule", identityError, null);
                        SecurityPolicyRemoveValueChange? delete = group.OfType<SecurityPolicyRemoveValueChange>().SingleOrDefault();
                        if (delete is not null)
                        {
                            session.DeleteRule(rule);
                            wrote = true;
                            operations.Add(new SecurityPolicyApplyOperation(
                                "DeleteLocalFirewallRule",
                                ids,
                                SecurityPolicyOperationStatus.Completed));
                            continue;
                        }

                        var ruleChanges = new List<FirewallNativeValue>();
                        var filterChanges = new List<FirewallNativeValue>();
                        foreach (SecurityPolicySetValueChange set in group.Cast<SecurityPolicySetValueChange>())
                        {
                            _ = TryParseRuleFieldEntryId(set.EntryId, out _, out FirewallRuleField? field);
                            if (field!.Token == "enabled")
                            {
                                string method = ((SecurityPolicyBooleanValue)set.Value).Value ? "Enable" : "Disable";
                                uint? methodResult = session.InvokeRuleMethod(rule, method);
                                if (methodResult is not (null or 0))
                                {
                                    throw ProviderFailure("SetLocalFirewallRuleEnabled", $"{method}Return:{methodResult}", null);
                                }

                                wrote = true;
                                operations.Add(new SecurityPolicyApplyOperation(
                                    "SetLocalFirewallRuleEnabled",
                                    [set.EntryId],
                                    SecurityPolicyOperationStatus.Completed));
                                continue;
                            }

                            FirewallNativeValue nativeValue = ToNativeValue(field!, set.Value);
                            if (field.FilterOption is null)
                            {
                                ruleChanges.Add(nativeValue);
                            }
                            else
                            {
                                filterChanges.Add(nativeValue);
                            }
                        }

                        if (ruleChanges.Count != 0 || filterChanges.Count != 0)
                        {
                            session.ModifyFirewallRule(rule, ruleChanges, filterChanges);
                            wrote = true;
                            operations.Add(new SecurityPolicyApplyOperation(
                                "ModifyLocalFirewallRule",
                                ids.Where(id => !operations.Any(existing => existing.EntryIds.Contains(id))).ToImmutableArray(),
                                SecurityPolicyOperationStatus.Completed));
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    AddNotStartedRuleGroups(operations, groups, group, includeCurrent: true);
                    var reread = TryReadAfterWrite(session, operations, changedIds);
                    return new SecurityPolicyApplyResult(
                        Family,
                        changes.Target,
                        wrote ? SecurityPolicyApplyStatus.PartialFailure : SecurityPolicyApplyStatus.Cancelled,
                        wrote,
                        Operations: operations.ToImmutable(),
                        RefreshedSnapshots: reread.Snapshot is null ? [] : [reread.Snapshot],
                        Error: reread.Error ?? (wrote ? ProviderFailure("ApplyLocalFirewallRule", "CancelledAfterWrite", null) : null));
                }
                catch (Exception error)
                {
                    SecurityPolicyException failure = error as SecurityPolicyException ??
                        ToProviderException("ApplyLocalFirewallRule", ids.FirstOrDefault(), error);
                    operations.Add(new SecurityPolicyApplyOperation(
                        failure.Operation,
                        ids,
                        SecurityPolicyOperationStatus.Failed,
                        failure.NativeErrorCode));
                    AddNotStartedRuleGroups(operations, groups, group, includeCurrent: false);
                    var reread = TryReadAfterWrite(session, operations, changedIds);
                    return ApplyFailure(
                        changes,
                        GetFailureStatus(failure) == SecurityPolicyApplyStatus.AccessDenied
                            ? SecurityPolicyApplyStatus.AccessDenied
                            : SecurityPolicyApplyStatus.PartialFailure,
                        failure,
                        operations.ToImmutable(),
                        wrote,
                        reread.Snapshot is null ? [] : [reread.Snapshot]);
                }
            }

            var readback = TryReadAfterWrite(session, operations, changedIds);
            if (readback.Error is not null)
            {
                return ApplyFailure(changes, SecurityPolicyApplyStatus.PartialFailure, readback.Error,
                    operations.ToImmutable(), wrote, readback.Snapshot is null ? [] : [readback.Snapshot]);
            }

            string mismatchDetail = string.Empty;
            if (readback.Snapshot is null || !RuleChangesMatchSnapshot(changes, readback.Snapshot, createdIdentities, out mismatchDetail))
            {
                // The detail only travels with the failure so the UI can log it; it never decides the result.
                SecurityPolicyException mismatch = ProviderFailure(
                    "VerifyLocalFirewallRuleEdit",
                    "ReadbackMismatch",
                    mismatchDetail.Length == 0 ? null : new System.IO.InvalidDataException(mismatchDetail));
                operations.Add(new SecurityPolicyApplyOperation(
                    "VerifyLocalFirewallRuleEdit",
                    changedIds,
                    SecurityPolicyOperationStatus.Failed,
                    mismatch.NativeErrorCode));
                return ApplyFailure(changes, SecurityPolicyApplyStatus.PartialFailure, mismatch,
                    operations.ToImmutable(), wrote, readback.Snapshot is null ? [] : [readback.Snapshot]);
            }

            operations.Add(new SecurityPolicyApplyOperation(
                "VerifyLocalFirewallRuleEdit",
                changedIds,
                SecurityPolicyOperationStatus.Completed));
            return new SecurityPolicyApplyResult(
                Family,
                changes.Target,
                SecurityPolicyApplyStatus.Complete,
                wrote,
                Validation: SecurityPolicyValidationResult.Valid,
                Operations: operations.ToImmutable(),
                RefreshedSnapshots: [readback.Snapshot]);
        }
    }

    private SecurityPolicyApplyResult ApplyConnectionSecurityDescriptionCore(
        SecurityPolicyChangeSet changes,
        CancellationToken cancellationToken)
    {
        ImmutableArray<string> changedIds = changes.Changes.Select(change => change.EntryId).ToImmutableArray();
        var operations = ImmutableArray.CreateBuilder<SecurityPolicyApplyOperation>();
        LocalNetSecurityCimSession session;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            session = new LocalNetSecurityCimSession();
        }
        catch (OperationCanceledException)
        {
            return CancelledBeforeWrite(changes);
        }
        catch (Exception error)
        {
            SecurityPolicyException failure = ToProviderException("OpenLocalNetSecurityCimSession", changedIds[0], error);
            operations.Add(new SecurityPolicyApplyOperation(
                failure.Operation,
                changedIds,
                SecurityPolicyOperationStatus.Failed,
                failure.NativeErrorCode));
            return ApplyFailure(changes, GetFailureStatus(failure), failure, operations.ToImmutable(), false, []);
        }

        using (session)
        {
            NativeReadState before;
            try
            {
                before = ReadState(session, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return CancelledBeforeWrite(changes);
            }
            catch (Exception error)
            {
                SecurityPolicyException failure = ToProviderException(
                    "ReadBeforeConnectionSecurityDescriptionEdit",
                    changedIds[0],
                    error);
                operations.Add(new SecurityPolicyApplyOperation(
                    failure.Operation,
                    changedIds,
                    SecurityPolicyOperationStatus.Failed,
                    failure.NativeErrorCode));
                return ApplyFailure(changes, GetFailureStatus(failure), failure, operations.ToImmutable(), false, []);
            }

            if (!string.Equals(changes.ExpectedRevision, before.Snapshot.Revision, StringComparison.Ordinal))
            {
                SecurityPolicyException stale = ProviderFailure("CheckConnectionSecurityRuleRevision", "StaleRevision", null);
                operations.Add(new SecurityPolicyApplyOperation(
                    stale.Operation,
                    changedIds,
                    SecurityPolicyOperationStatus.NotStarted,
                    stale.NativeErrorCode));
                return ApplyFailure(
                    changes,
                    SecurityPolicyApplyStatus.StaleRevision,
                    stale,
                    operations.ToImmutable(),
                    false,
                    [before.Snapshot]);
            }

            SecurityPolicyEntryReadOutcome[] enumerations = before.Snapshot.Entries
                .Where(entry => string.Equals(entry.EntryId, "connection-security.rules.enumeration", StringComparison.Ordinal))
                .Take(2)
                .ToArray();
            if (enumerations.Length != 1 ||
                enumerations[0].Status != SecurityPolicyEntryReadStatus.Read ||
                enumerations[0].Entry?.Configured is not
                    { Status: SecurityPolicyConfiguredValueStatus.Configured, Value: SecurityPolicyIntegerValue })
            {
                SecurityPolicyException failure = enumerations.Length == 1 && enumerations[0].Error is { } nativeError
                    ? nativeError
                    : ProviderFailure("ReadLocalConnectionSecurityRules", "EnumerationUnavailable", null);
                operations.Add(new SecurityPolicyApplyOperation(
                    failure.Operation,
                    changedIds,
                    SecurityPolicyOperationStatus.Failed,
                    failure.NativeErrorCode));
                return ApplyFailure(
                    changes,
                    GetFailureStatus(failure),
                    failure,
                    operations.ToImmutable(),
                    false,
                    [before.Snapshot]);
            }

            if (!TryParseConnectionSecurityDescriptionEntryId(changedIds[0], out string nativeIdentity))
            {
                SecurityPolicyValidationResult invalid = SecurityPolicyValidationResult.Invalid(
                    [new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidEntryId, changedIds[0])]);
                return ConnectionSecurityDescriptionValidationRefusal(changes, invalid, before.Snapshot);
            }

            CimInstance? rule = FindUniqueNativeRule(before.NativeRules, nativeIdentity, out string identityError);
            if (rule is null)
            {
                SecurityPolicyValidationErrorCode errorCode = identityError == "DuplicateNativeIdentity"
                    ? SecurityPolicyValidationErrorCode.DuplicateEntry
                    : SecurityPolicyValidationErrorCode.MissingEntry;
                SecurityPolicyValidationResult invalid = SecurityPolicyValidationResult.Invalid(
                    [new SecurityPolicyValidationError(errorCode, changedIds[0])]);
                return ConnectionSecurityDescriptionValidationRefusal(changes, invalid, before.Snapshot);
            }

            if (!TryReadConnectionSecurityDescription(
                before.Snapshot,
                nativeIdentity,
                out string currentDescription,
                out SecurityPolicyException? descriptionReadError))
            {
                SecurityPolicyValidationResult invalid = SecurityPolicyValidationResult.Invalid(
                    [new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.MissingEntry, changedIds[0])]);
                return ConnectionSecurityDescriptionValidationRefusal(changes, invalid, before.Snapshot, descriptionReadError);
            }

            var set = (SecurityPolicySetValueChange)changes.Changes[0];
            string requestedDescription = ((SecurityPolicyStringValue)set.Value).Value;
            if (string.Equals(currentDescription, requestedDescription, StringComparison.Ordinal))
            {
                return new SecurityPolicyApplyResult(
                    Family,
                    changes.Target,
                    SecurityPolicyApplyStatus.NoOp,
                    Wrote: false,
                    Validation: SecurityPolicyValidationResult.Valid,
                    Operations: ImmutableArray<SecurityPolicyApplyOperation>.Empty,
                    RefreshedSnapshots: [before.Snapshot]);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                operations.Add(new SecurityPolicyApplyOperation(
                    "ModifyLocalConnectionSecurityRuleDescription",
                    changedIds,
                    SecurityPolicyOperationStatus.NotStarted));
                return new SecurityPolicyApplyResult(
                    Family,
                    changes.Target,
                    SecurityPolicyApplyStatus.Cancelled,
                    Wrote: false,
                    Operations: operations.ToImmutable(),
                    RefreshedSnapshots: [before.Snapshot]);
            }

            try
            {
                session.ModifyConnectionSecurityRuleDescription(rule, requestedDescription);
            }
            catch (Exception error)
            {
                SecurityPolicyException failure = ToProviderException(
                    "ModifyLocalConnectionSecurityRuleDescription",
                    changedIds[0],
                    error);
                operations.Add(new SecurityPolicyApplyOperation(
                    failure.Operation,
                    changedIds,
                    SecurityPolicyOperationStatus.Failed,
                    failure.NativeErrorCode));
                var failedReadback = TryReadAfterWrite(session, operations, changedIds);
                string observedDescription = string.Empty;
                SecurityPolicyException? descriptionReadbackError = null;
                bool readbackAvailable = failedReadback.Snapshot is not null &&
                    TryReadConnectionSecurityDescription(
                        failedReadback.Snapshot,
                        nativeIdentity,
                        out observedDescription,
                        out descriptionReadbackError);
                SecurityPolicyException? followupError = failedReadback.Error ??
                    (readbackAvailable ? null : descriptionReadbackError);
                if (failedReadback.Snapshot is not null && readbackAvailable)
                {
                    operations.Add(new SecurityPolicyApplyOperation(
                        "ObserveLocalConnectionSecurityRuleDescription",
                        changedIds,
                        SecurityPolicyOperationStatus.Completed));
                }
                else if (failedReadback.Snapshot is not null)
                {
                    SecurityPolicyException observeError = descriptionReadbackError ?? ProviderFailure(
                        "ReadBackLocalConnectionSecurityRuleDescription",
                        "DescriptionUnavailable",
                        null);
                    operations.Add(new SecurityPolicyApplyOperation(
                        observeError.Operation,
                        changedIds,
                        SecurityPolicyOperationStatus.Failed,
                        observeError.NativeErrorCode));
                }

                var resolution = ResolveConnectionSecurityDescriptionFailure(
                    IsDefinitiveConnectionSecurityDescriptionRejection(error),
                    GetFailureStatus(failure),
                    readbackAvailable,
                    readbackAvailable ? observedDescription : null,
                    currentDescription,
                    requestedDescription);
                SecurityPolicyException resultError = CombineFailureWithReadback(failure, followupError);
                return ApplyFailure(
                    changes,
                    resolution.Status,
                    resultError,
                    operations.ToImmutable(),
                    resolution.Wrote,
                    failedReadback.Snapshot is null ? [] : [failedReadback.Snapshot]);
            }

            operations.Add(new SecurityPolicyApplyOperation(
                "ModifyLocalConnectionSecurityRuleDescription",
                changedIds,
                SecurityPolicyOperationStatus.Completed));
            var readback = TryReadAfterWrite(session, operations, changedIds);
            if (readback.Error is not null)
            {
                return ApplyFailure(
                    changes,
                    SecurityPolicyApplyStatus.PartialFailure,
                    readback.Error,
                    operations.ToImmutable(),
                    true,
                    readback.Snapshot is null ? [] : [readback.Snapshot]);
            }

            if (readback.Snapshot is null ||
                !TryReadConnectionSecurityDescription(readback.Snapshot, nativeIdentity, out string verifiedDescription, out _) ||
                !string.Equals(verifiedDescription, requestedDescription, StringComparison.Ordinal))
            {
                SecurityPolicyException mismatch = ProviderFailure(
                    "VerifyLocalConnectionSecurityRuleDescription",
                    "ReadbackMismatch",
                    null);
                operations.Add(new SecurityPolicyApplyOperation(
                    mismatch.Operation,
                    changedIds,
                    SecurityPolicyOperationStatus.Failed,
                    mismatch.NativeErrorCode));
                return ApplyFailure(
                    changes,
                    SecurityPolicyApplyStatus.PartialFailure,
                    mismatch,
                    operations.ToImmutable(),
                    true,
                    readback.Snapshot is null ? [] : [readback.Snapshot]);
            }

            operations.Add(new SecurityPolicyApplyOperation(
                "VerifyLocalConnectionSecurityRuleDescription",
                changedIds,
                SecurityPolicyOperationStatus.Completed));
            return new SecurityPolicyApplyResult(
                Family,
                changes.Target,
                SecurityPolicyApplyStatus.Complete,
                Wrote: true,
                Validation: SecurityPolicyValidationResult.Valid,
                Operations: operations.ToImmutable(),
                RefreshedSnapshots: [readback.Snapshot]);
        }
    }

    private SecurityPolicyApplyResult ConnectionSecurityDescriptionValidationRefusal(
        SecurityPolicyChangeSet changes,
        SecurityPolicyValidationResult validation,
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyException? error = null) =>
        new(
            Family,
            changes.Target,
            SecurityPolicyApplyStatus.ValidationRefused,
            Wrote: false,
            Validation: validation,
            Operations: [new SecurityPolicyApplyOperation(
                "ValidateConnectionSecurityRuleDescription",
                changes.Changes.Select(change => change.EntryId).ToImmutableArray(),
                SecurityPolicyOperationStatus.NotStarted)],
            RefreshedSnapshots: [snapshot],
            Error: error);

    private bool TryReadConnectionSecurityDescription(
        SecurityPolicyFamilySnapshot snapshot,
        string nativeIdentity,
        out string description,
        out SecurityPolicyException? error)
    {
        description = string.Empty;
        error = null;
        string prefix = $"{GetRulePrefix(SecurityPolicyFamily.ConnectionSecurity)}.{EncodeIdentity(nativeIdentity)}";
        SecurityPolicyEntryReadOutcome[] identityOutcomes = snapshot.Entries
            .Where(entry => string.Equals(entry.EntryId, prefix + ".identity", StringComparison.Ordinal))
            .Take(2)
            .ToArray();
        SecurityPolicyEntryReadOutcome[] descriptionOutcomes = snapshot.Entries
            .Where(entry => string.Equals(entry.EntryId, prefix + ".description", StringComparison.Ordinal))
            .Take(2)
            .ToArray();
        if (identityOutcomes.Length != 1)
        {
            error = ProviderFailure("ReadLocalConnectionSecurityRules", $"IdentityOutcomeCount:{identityOutcomes.Length}", null);
            return false;
        }

        if (identityOutcomes[0].Status != SecurityPolicyEntryReadStatus.Read)
        {
            error = identityOutcomes[0].Error ?? ProviderFailure(
                "ReadLocalConnectionSecurityRules",
                $"IdentityStatus:{identityOutcomes[0].Status}",
                null);
            return false;
        }

        if (identityOutcomes[0].Entry?.Configured is not
            { Status: SecurityPolicyConfiguredValueStatus.Configured, Value: SecurityPolicyRuleReferenceValue identity } ||
            !string.Equals(identity.RuleId, nativeIdentity, StringComparison.Ordinal))
        {
            error = ProviderFailure("ReadLocalConnectionSecurityRules", "IdentityValueUnavailable", null);
            return false;
        }

        if (descriptionOutcomes.Length != 1)
        {
            error = ProviderFailure("ReadLocalConnectionSecurityRules", $"DescriptionOutcomeCount:{descriptionOutcomes.Length}", null);
            return false;
        }

        if (descriptionOutcomes[0].Status != SecurityPolicyEntryReadStatus.Read)
        {
            error = descriptionOutcomes[0].Error ?? ProviderFailure(
                "ReadLocalConnectionSecurityRules",
                $"DescriptionStatus:{descriptionOutcomes[0].Status}",
                null);
            return false;
        }

        if (descriptionOutcomes[0].Entry?.Configured is not
            { Status: SecurityPolicyConfiguredValueStatus.Configured, Value: SecurityPolicyStringValue text })
        {
            error = ProviderFailure("ReadLocalConnectionSecurityRules", "DescriptionValueUnavailable", null);
            return false;
        }

        description = text.Value;
        return true;
    }

    private static (SecurityPolicyApplyStatus Status, bool Wrote) ResolveConnectionSecurityDescriptionFailure(
        bool definitiveNoWriteRejection,
        SecurityPolicyApplyStatus rejectionStatus,
        bool readbackAvailable,
        string? readbackValue,
        string previousValue,
        string requestedValue)
    {
        if (definitiveNoWriteRejection)
        {
            return (rejectionStatus, false);
        }

        bool requestedValueObserved = readbackAvailable &&
            !string.Equals(previousValue, requestedValue, StringComparison.Ordinal) &&
            string.Equals(readbackValue, requestedValue, StringComparison.Ordinal);
        return (SecurityPolicyApplyStatus.PartialFailure, requestedValueObserved);
    }

    private static bool IsDefinitiveConnectionSecurityDescriptionRejection(Exception error)
    {
        if (IsAccessDenied(error))
        {
            return true;
        }

        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            if (current is ArgumentException or InvalidOperationException or NotSupportedException)
            {
                return true;
            }

            if (current is CimException cim && cim.NativeErrorCode is
                Microsoft.Management.Infrastructure.NativeErrorCode.InvalidNamespace or
                Microsoft.Management.Infrastructure.NativeErrorCode.InvalidParameter or
                Microsoft.Management.Infrastructure.NativeErrorCode.InvalidClass or
                Microsoft.Management.Infrastructure.NativeErrorCode.NotFound or
                Microsoft.Management.Infrastructure.NativeErrorCode.NotSupported or
                Microsoft.Management.Infrastructure.NativeErrorCode.NoSuchProperty or
                Microsoft.Management.Infrastructure.NativeErrorCode.TypeMismatch or
                Microsoft.Management.Infrastructure.NativeErrorCode.MethodNotAvailable or
                Microsoft.Management.Infrastructure.NativeErrorCode.MethodNotFound)
            {
                return true;
            }
        }

        return false;
    }

    private SecurityPolicyException CombineFailureWithReadback(
        SecurityPolicyException primary,
        SecurityPolicyException? readback)
    {
        if (readback is null)
        {
            return primary;
        }

        string readbackCode = readback.NativeErrorCode is { } native
            ? $"{native.Kind}:{native.Code}"
            : "Unavailable";
        return new SecurityPolicyException(
            Family,
            primary.Operation,
            primary.EntryId,
            primary.NativeErrorCode,
            $"{primary.Message} A fresh local readback also failed ({readbackCode}).",
            new AggregateException(primary, readback));
    }

    private bool TryValidateRuleOperations(
        SecurityPolicyChangeSet changes,
        NativeReadState before,
        out SecurityPolicyValidationResult? validation)
    {
        var errors = ImmutableArray.CreateBuilder<SecurityPolicyValidationError>();
        foreach (var group in changes.Changes.GroupBy(RuleOperationGroupKey))
        {
            bool create = group.First() is FirewallRuleCreateChange;
            if (create)
            {
                if (group.Count() != 1)
                {
                    errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.DuplicateEntry, group.First().EntryId));
                }

                continue;
            }

            if (group.Any(change => change is SecurityPolicyRemoveValueChange) && group.Count() != 1)
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, group.First().EntryId));
                continue;
            }

            string identity = GetRuleIdentityForGroup(group);
            if (FindUniqueNativeRule(before.NativeRules, identity, out string error) is null)
            {
                errors.Add(new SecurityPolicyValidationError(
                    error == "DuplicateNativeIdentity" ? SecurityPolicyValidationErrorCode.DuplicateEntry : SecurityPolicyValidationErrorCode.MissingEntry,
                    group.First().EntryId));
            }
        }

        validation = errors.Count == 0 ? null : SecurityPolicyValidationResult.Invalid(errors.ToImmutable());
        return errors.Count == 0;
    }

    private static string RuleOperationGroupKey(SecurityPolicyEntryChange change) =>
        change is FirewallRuleCreateChange
            ? change.EntryId
            : TryParseRuleFieldEntryId(change.EntryId, out string fieldIdentity, out _)
                ? fieldIdentity
                : TryParseRuleIdentityEntryId(change.EntryId, out string identity, out _)
                    ? identity
                    : string.Empty;

    private static string GetRuleIdentityForGroup(IEnumerable<SecurityPolicyEntryChange> group)
    {
        SecurityPolicyEntryChange first = group.First();
        if (TryParseRuleFieldEntryId(first.EntryId, out string fieldIdentity, out _) ||
            TryParseRuleIdentityEntryId(first.EntryId, out fieldIdentity, out _))
        {
            return fieldIdentity;
        }

        throw new InvalidOperationException("The firewall rule change set has no stable rule identity.");
    }

    private static CimInstance? FindUniqueNativeRule(ImmutableArray<CimInstance> rules, string identity, out string error)
    {
        CimInstance[] matches = rules.Where(rule => string.Equals(GetNativeRuleIdentity(rule), identity, StringComparison.Ordinal)).Take(2).ToArray();
        if (matches.Length == 1)
        {
            error = string.Empty;
            return matches[0];
        }

        error = matches.Length == 0 ? "NativeRuleMissing" : "DuplicateNativeIdentity";
        return null;
    }

    private static (IReadOnlyCollection<FirewallNativeValue> Rule, IReadOnlyCollection<FirewallNativeValue> Filters) CreateNativeValues(
        FirewallRuleDraft draft)
    {
        var values = new Dictionary<string, SecurityPolicyValue>(StringComparer.Ordinal)
        {
            ["display-name"] = new SecurityPolicyStringValue(draft.DisplayName),
            ["description"] = new SecurityPolicyStringValue(draft.Description),
            ["direction"] = new SecurityPolicyEnumValue(draft.Direction),
            ["action"] = new SecurityPolicyEnumValue(draft.Action),
            ["profiles"] = new SecurityPolicyStringListValue(draft.Profiles),
            ["protocol"] = new SecurityPolicyStringValue(draft.Protocol),
            ["local-ports"] = new SecurityPolicyStringListValue(draft.LocalPorts),
            ["remote-ports"] = new SecurityPolicyStringListValue(draft.RemotePorts),
            ["local-addresses"] = new SecurityPolicyStringListValue(draft.LocalAddresses),
            ["remote-addresses"] = new SecurityPolicyStringListValue(draft.RemoteAddresses),
            ["program"] = new SecurityPolicyStringValue(draft.Program),
            ["service"] = new SecurityPolicyStringValue(draft.Service),
        };
        var main = new List<FirewallNativeValue>();
        var filters = new List<FirewallNativeValue>();
        foreach ((string token, SecurityPolicyValue value) in values)
        {
            FirewallRuleField field = FindFirewallRuleField(token)!;
            FirewallNativeValue native = ToNativeValue(field, value);
            if (field.FilterOption is null)
            {
                main.Add(native);
            }
            else
            {
                filters.Add(native);
            }
        }

        return (main, filters);
    }

    private static FirewallNativeValue ToNativeValue(FirewallRuleField field, SecurityPolicyValue value)
    {
        object native = (field.Token, value) switch
        {
            ("direction", SecurityPolicyEnumValue { ValueId: "inbound" }) => (ushort)1,
            ("direction", SecurityPolicyEnumValue { ValueId: "outbound" }) => (ushort)2,
            ("action", SecurityPolicyEnumValue { ValueId: "allow" }) => (ushort)2,
            ("action", SecurityPolicyEnumValue { ValueId: "allow-bypass" }) => (ushort)3,
            ("action", SecurityPolicyEnumValue { ValueId: "block" }) => (ushort)4,
            ("edge-traversal", SecurityPolicyEnumValue { ValueId: "block" }) => (ushort)0,
            ("edge-traversal", SecurityPolicyEnumValue { ValueId: "allow" }) => (ushort)1,
            ("edge-traversal", SecurityPolicyEnumValue { ValueId: "defer-to-user" }) => (ushort)2,
            ("edge-traversal", SecurityPolicyEnumValue { ValueId: "defer-to-app" }) => (ushort)3,
            ("authentication", SecurityPolicyEnumValue { ValueId: "not-required" }) => (ushort)0,
            ("authentication", SecurityPolicyEnumValue { ValueId: "required" }) => (ushort)1,
            ("authentication", SecurityPolicyEnumValue { ValueId: "no-encap" }) => (ushort)2,
            ("encryption", SecurityPolicyEnumValue { ValueId: "not-required" }) => (ushort)0,
            ("encryption", SecurityPolicyEnumValue { ValueId: "required" }) => (ushort)1,
            ("encryption", SecurityPolicyEnumValue { ValueId: "dynamic" }) => (ushort)2,
            ("profiles", SecurityPolicyStringListValue profiles) => ToNativeProfiles(profiles.Values),
            ("interface-types", SecurityPolicyIntegerValue integer) => checked((uint)integer.Value),
            (_, SecurityPolicyBooleanValue boolean) => boolean.Value,
            (_, SecurityPolicyIntegerValue integer) when field.Kind == SecurityPolicyValueKind.Integer => integer.Value,
            (_, SecurityPolicyStringValue text) => text.Value,
            (_, SecurityPolicyStringListValue strings) => strings.Values.ToArray(),
            _ => throw new ArgumentException($"Value is incompatible with firewall field '{field.Token}'.", nameof(value)),
        };
        return new FirewallNativeValue(field.FilterOption ?? field.NativeProperty!, native, field.NativeType);
    }

    private static ushort ToNativeProfiles(ImmutableArray<string> profiles)
    {
        if (profiles.Length == 1 && profiles[0].Equals("any", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        ushort result = 0;
        foreach (string profile in profiles)
        {
            result |= profile.ToLowerInvariant() switch
            {
                "domain" => 1,
                "private" => 2,
                "public" => 4,
                _ => throw new ArgumentOutOfRangeException(nameof(profiles)),
            };
        }

        return result;
    }

    private static bool RuleChangesMatchSnapshot(
        SecurityPolicyChangeSet changes,
        SecurityPolicyFamilySnapshot snapshot,
        IReadOnlyDictionary<string, string> createdIdentities,
        out string detail)
    {
        // Every field is compared even after the first mismatch so the detail names all of them; the answer is the
        // comparison alone and the detail text never feeds back into it.
        var mismatches = new List<string>();
        foreach (SecurityPolicyEntryChange change in changes.Changes)
        {
            if (change is FirewallRuleCreateChange create)
            {
                if (!createdIdentities.TryGetValue(create.EntryId, out string? identity))
                {
                    mismatches.Add("identity expected=created observed=none");
                    continue;
                }

                string identityEntryId = GetRuleIdentityEntryId(SecurityPolicyFamily.Firewall, identity);
                if (!snapshot.Entries.Any(entry => entry.EntryId == identityEntryId && entry.Status == SecurityPolicyEntryReadStatus.Read))
                {
                    mismatches.Add(DescribeMismatch(snapshot, identityEntryId, "identity", new SecurityPolicyRuleReferenceValue(identity)));
                    continue;
                }

                var expectedValues = new Dictionary<string, SecurityPolicyValue>(StringComparer.Ordinal)
                {
                    ["display-name"] = new SecurityPolicyStringValue(create.Draft.DisplayName),
                    ["description"] = new SecurityPolicyStringValue(create.Draft.Description),
                    ["direction"] = new SecurityPolicyEnumValue(create.Draft.Direction),
                    ["action"] = new SecurityPolicyEnumValue(create.Draft.Action),
                    ["enabled"] = new SecurityPolicyBooleanValue(true),
                    ["profiles"] = new SecurityPolicyStringListValue(create.Draft.Profiles),
                    ["protocol"] = new SecurityPolicyStringValue(create.Draft.Protocol),
                    ["local-ports"] = new SecurityPolicyStringListValue(create.Draft.LocalPorts),
                    ["remote-ports"] = new SecurityPolicyStringListValue(create.Draft.RemotePorts),
                    ["local-addresses"] = new SecurityPolicyStringListValue(create.Draft.LocalAddresses),
                    ["remote-addresses"] = new SecurityPolicyStringListValue(create.Draft.RemoteAddresses),
                    ["program"] = new SecurityPolicyStringValue(create.Draft.Program),
                    ["service"] = new SecurityPolicyStringValue(create.Draft.Service),
                };
                foreach ((string token, SecurityPolicyValue expectedValue) in expectedValues)
                {
                    string fieldEntryId = GetRuleFieldEntryId(SecurityPolicyFamily.Firewall, identity, token);
                    if (!SnapshotHasConfiguredValue(snapshot, fieldEntryId, token, expectedValue))
                    {
                        mismatches.Add(DescribeMismatch(snapshot, fieldEntryId, token, expectedValue));
                    }
                }

                continue;
            }

            if (TryParseRuleIdentityEntryId(change.EntryId, out string deletedIdentity, out _))
            {
                // Absence is proven only by a read rule enumeration; a failed one carries no rule entries at all.
                bool enumerated = snapshot.Entries.Any(entry =>
                    entry.EntryId == "firewall.rules.enumeration" && entry.Status == SecurityPolicyEntryReadStatus.Read);
                if (change is not SecurityPolicyRemoveValueChange || !enumerated ||
                    snapshot.Entries.Any(entry => entry.EntryId == GetRuleIdentityEntryId(SecurityPolicyFamily.Firewall, deletedIdentity)))
                {
                    mismatches.Add(enumerated ? "rule expected=removed observed=present" : "rule expected=removed observed=unverified");
                }

                continue;
            }

            string editToken = TryParseRuleFieldEntryId(change.EntryId, out _, out FirewallRuleField? editField)
                ? editField!.Token
                : "unknown-field";
            if (change is not SecurityPolicySetValueChange set)
            {
                mismatches.Add($"{editToken} expected=set observed=unsupported-change");
            }
            else if (!SnapshotHasConfiguredValue(snapshot, change.EntryId, editToken, set.Value))
            {
                mismatches.Add(DescribeMismatch(snapshot, change.EntryId, editToken, set.Value));
            }
        }

        detail = mismatches.Count == 0
            ? string.Empty
            : $"{ReadbackMismatchDetailPrefix}fields={mismatches.Count}; " + string.Join("; ", mismatches);
        return mismatches.Count == 0;
    }

    /// <summary>Marks the inner exception of a readback mismatch that carries the per-field detail for the UI log.</summary>
    private const string ReadbackMismatchDetailPrefix = "firewall-readback-mismatch ";

    private static bool SnapshotHasConfiguredValue(
        SecurityPolicyFamilySnapshot snapshot,
        string entryId,
        string token,
        SecurityPolicyValue expected)
    {
        SecurityPolicyEntryReadOutcome[] matches = snapshot.Entries.Where(entry => entry.EntryId == entryId).Take(2).ToArray();
        if (matches.Length != 1 || matches[0].Status != SecurityPolicyEntryReadStatus.Read ||
            matches[0].Entry?.Configured is not { Status: SecurityPolicyConfiguredValueStatus.Configured, Value: { } actual })
        {
            return false;
        }

        if (token == "profiles" && actual is SecurityPolicyStringListValue actualProfiles &&
            expected is SecurityPolicyStringListValue expectedProfiles)
        {
            // Profiles are a set of Domain, Private and Public, and Any applies to all three.
            ImmutableHashSet<string> actualSet = ToProfileSet(actualProfiles.Values);
            return actualSet.Count != 0 && actualSet.SetEquals(ToProfileSet(expectedProfiles.Values));
        }

        return actual is SecurityPolicyStringListValue actualList && expected is SecurityPolicyStringListValue expectedList
            ? new HashSet<string>(actualList.Values, StringComparer.OrdinalIgnoreCase).SetEquals(expectedList.Values)
            : Equals(actual, expected);
    }

    private static ImmutableHashSet<string> ToProfileSet(ImmutableArray<string> profiles)
    {
        var set = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        foreach (string profile in profiles)
        {
            string token = profile.ToLowerInvariant();
            if (token == "any")
            {
                return ImmutableHashSet.Create(StringComparer.Ordinal, "domain", "private", "public");
            }

            set.Add(token);
        }

        return set.ToImmutable();
    }

    private static string DescribeMismatch(
        SecurityPolicyFamilySnapshot snapshot,
        string entryId,
        string token,
        SecurityPolicyValue expected)
    {
        try
        {
            SecurityPolicyEntryReadOutcome[] matches = snapshot.Entries.Where(entry => entry.EntryId == entryId).Take(3).ToArray();
            string observed;
            if (matches.Length == 0)
            {
                observed = "absent";
            }
            else if (matches.Length > 1)
            {
                observed = "duplicate";
            }
            else
            {
                SecurityPolicyEntryReadOutcome outcome = matches[0];
                observed = outcome.Status.ToString();
                if (outcome.Entry?.Configured is { } configured)
                {
                    observed += "/" + configured.Status;
                    if (configured.Value is { } actual)
                    {
                        observed += ":" + FormatMismatchValue(token, actual);
                    }
                }

                if (outcome.Error?.NativeErrorCode is { } native)
                {
                    observed += $" error={ClipMismatchText(native.Code)}";
                }
            }

            return $"{token} expected={FormatMismatchValue(token, expected)} observed={observed}";
        }
        catch (Exception)
        {
            // A formatting problem must not change the apply result.
            return $"{token} detail-unavailable";
        }
    }

    private static string FormatMismatchValue(string token, SecurityPolicyValue value) => value switch
    {
        SecurityPolicyStringValue text when token is "display-name" or "description" => $"string(length={text.Value.Length})",
        SecurityPolicyStringValue text => $"string({ClipMismatchText(text.Value)})",
        SecurityPolicyEnumValue enumValue => $"enum({ClipMismatchText(enumValue.ValueId)})",
        SecurityPolicyBooleanValue boolean => $"boolean({boolean.Value})",
        SecurityPolicyIntegerValue integer => $"integer({integer.Value})",
        SecurityPolicyRuleReferenceValue => "rule-reference",
        SecurityPolicyStringListValue list =>
            $"list[{list.Values.Length}]({string.Join("|", list.Values.Select(ClipMismatchText))})",
        _ => value.GetType().Name,
    };

    private static string ClipMismatchText(string text)
    {
        string clean = new(text.Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray());
        return clean.Length <= 120 ? clean : clean[..120];
    }

    private static void AddNotStartedRuleGroups(
        ImmutableArray<SecurityPolicyApplyOperation>.Builder operations,
        IReadOnlyList<IGrouping<string, SecurityPolicyEntryChange>> groups,
        IGrouping<string, SecurityPolicyEntryChange> currentGroup,
        bool includeCurrent)
    {
        int index = -1;
        for (int candidate = 0; candidate < groups.Count; candidate++)
        {
            if (ReferenceEquals(groups[candidate], currentGroup))
            {
                index = candidate;
                break;
            }
        }

        if (index < 0)
        {
            return;
        }

        for (int groupIndex = index + (includeCurrent ? 0 : 1); groupIndex < groups.Count; groupIndex++)
        {
            operations.Add(new SecurityPolicyApplyOperation(
                "ApplyLocalFirewallRule",
                groups[groupIndex].Select(change => change.EntryId).ToImmutableArray(),
                SecurityPolicyOperationStatus.NotStarted));
        }
    }

    private SecurityPolicyApplyResult ApplyCore(SecurityPolicyChangeSet changes, CancellationToken cancellationToken)
    {
        var operations = ImmutableArray.CreateBuilder<SecurityPolicyApplyOperation>();
        var wrote = false;
        var affectedEntryIds = changes.Changes.Select(change => change.EntryId).ToImmutableArray();
        LocalNetSecurityCimSession session;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            session = new LocalNetSecurityCimSession();
        }
        catch (OperationCanceledException)
        {
            return CancelledBeforeWrite(changes);
        }
        catch (Exception error)
        {
            var failure = ToProviderException("OpenLocalNetSecurityCimSession", null, error);
            operations.Add(new SecurityPolicyApplyOperation(
                "OpenLocalNetSecurityCimSession",
                affectedEntryIds,
                SecurityPolicyOperationStatus.Failed,
                failure.NativeErrorCode));
            return ApplyFailure(
                changes,
                GetFailureStatus(failure),
                failure,
                operations.ToImmutable(),
                wrote,
                ImmutableArray<SecurityPolicyFamilySnapshot>.Empty);
        }

        using (session)
        {
            NativeReadState before;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                before = ReadState(session, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return CancelledBeforeWrite(changes);
            }
            catch (Exception error)
            {
                var failure = ToProviderException("ReadBeforeFirewallProfileEdit", null, error);
                operations.Add(new SecurityPolicyApplyOperation(
                    "ReadBeforeFirewallProfileEdit",
                    affectedEntryIds,
                    SecurityPolicyOperationStatus.Failed,
                    failure.NativeErrorCode));
                return ApplyFailure(
                    changes,
                    GetFailureStatus(failure),
                    failure,
                    operations.ToImmutable(),
                    wrote,
                    ImmutableArray<SecurityPolicyFamilySnapshot>.Empty);
            }

            if (!string.Equals(changes.ExpectedRevision, before.Snapshot.Revision, StringComparison.Ordinal))
            {
                return ApplyFailure(
                    changes,
                    SecurityPolicyApplyStatus.StaleRevision,
                    ProviderFailure("CheckFirewallRevision", "StaleRevision", null),
                    [new SecurityPolicyApplyOperation(
                        "CheckFirewallRevision",
                        affectedEntryIds,
                        SecurityPolicyOperationStatus.NotStarted)],
                    false,
                    [before.Snapshot]);
            }

            var changed = FindEffectiveChanges(changes, before.Snapshot);
            if (changed.Validation is not null)
            {
                return ValidationRefusal(changes, changed.Validation, [before.Snapshot]);
            }

            if (changed.Changes.IsEmpty)
            {
                return new SecurityPolicyApplyResult(
                    Family,
                    changes.Target,
                    SecurityPolicyApplyStatus.NoOp,
                    Wrote: false,
                    Operations: ImmutableArray<SecurityPolicyApplyOperation>.Empty,
                    RefreshedSnapshots: [before.Snapshot]);
            }

            var groups = changed.Changes
                .GroupBy(item => item.Field.ProfileName, StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => Array.IndexOf(ProfileNames.ToArray(), group.Key), Comparer<int>.Default)
                .ToImmutableArray();

            foreach (var group in groups)
            {
                var ids = group.Select(item => item.Change.EntryId).ToImmutableArray();
                if (cancellationToken.IsCancellationRequested)
                {
                    AddNotStartedGroups(operations, groups, group, includeCurrent: true);
                    var reread = TryReadAfterWrite(session, operations, ids);
                    if (reread.Error is not null)
                    {
                        return ApplyFailure(
                            changes,
                            SecurityPolicyApplyStatus.PartialFailure,
                            reread.Error,
                            operations.ToImmutable(),
                            wrote,
                            reread.Snapshot is null ? [] : [reread.Snapshot]);
                    }

                    var completedIds = GetCompletedEntryIds(operations);
                    if (wrote && (reread.Snapshot is null || !ChangesMatchSnapshot(changes, reread.Snapshot, completedIds)))
                    {
                        var error = ProviderFailure("VerifyLocalFirewallProfileEdit", "ReadbackMismatch", null);
                        operations.Add(new SecurityPolicyApplyOperation(
                            "VerifyLocalFirewallProfileEdit",
                            completedIds,
                            SecurityPolicyOperationStatus.Failed,
                            error.NativeErrorCode));
                        return ApplyFailure(
                            changes,
                            SecurityPolicyApplyStatus.PartialFailure,
                            error,
                            operations.ToImmutable(),
                            wrote,
                            reread.Snapshot is null ? [] : [reread.Snapshot]);
                    }

                    return new SecurityPolicyApplyResult(
                        Family,
                        changes.Target,
                        SecurityPolicyApplyStatus.Cancelled,
                        wrote,
                        Operations: operations.ToImmutable(),
                        RefreshedSnapshots: reread.Snapshot is null ? [] : [reread.Snapshot],
                        Error: reread.Error);
                }

                if (!before.NativeProfiles.TryGetValue(group.Key, out var nativeProfile))
                {
                    var missing = ProviderFailure("ModifyLocalFirewallProfile", $"ProfileMissing:{group.Key}", null);
                    operations.Add(new SecurityPolicyApplyOperation(
                        "ModifyLocalFirewallProfile",
                        ids,
                        SecurityPolicyOperationStatus.Failed,
                        missing.NativeErrorCode));
                    AddNotStartedGroups(operations, groups, group, includeCurrent: false);
                    var reread = TryReadAfterWrite(session, operations, ids);
                    return ApplyFailure(
                        changes,
                        SecurityPolicyApplyStatus.PartialFailure,
                        missing,
                        operations.ToImmutable(),
                        wrote,
                        reread.Snapshot is null ? [] : [reread.Snapshot]);
                }

                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var propertyChanges = group
                        .Select(item => new ProfilePropertyChange(item.Field.NativeProperty, ToNativeValue(item.Field, item.Change)))
                        .ToArray();
                    session.ModifyFirewallProfile(nativeProfile, propertyChanges);
                    wrote = true;
                    operations.Add(new SecurityPolicyApplyOperation(
                        "ModifyLocalFirewallProfile",
                        ids,
                        SecurityPolicyOperationStatus.Completed));
                }
                catch (OperationCanceledException)
                {
                    AddNotStartedGroups(operations, groups, group, includeCurrent: true);
                    var reread = TryReadAfterWrite(session, operations, ids);
                    if (reread.Error is not null)
                    {
                        return ApplyFailure(
                            changes,
                            SecurityPolicyApplyStatus.PartialFailure,
                            reread.Error,
                            operations.ToImmutable(),
                            wrote,
                            reread.Snapshot is null ? [] : [reread.Snapshot]);
                    }

                    var completedIds = GetCompletedEntryIds(operations);
                    if (wrote && (reread.Snapshot is null || !ChangesMatchSnapshot(changes, reread.Snapshot, completedIds)))
                    {
                        var error = ProviderFailure("VerifyLocalFirewallProfileEdit", "ReadbackMismatch", null);
                        operations.Add(new SecurityPolicyApplyOperation(
                            "VerifyLocalFirewallProfileEdit",
                            completedIds,
                            SecurityPolicyOperationStatus.Failed,
                            error.NativeErrorCode));
                        return ApplyFailure(
                            changes,
                            SecurityPolicyApplyStatus.PartialFailure,
                            error,
                            operations.ToImmutable(),
                            wrote,
                            reread.Snapshot is null ? [] : [reread.Snapshot]);
                    }

                    return new SecurityPolicyApplyResult(
                        Family,
                        changes.Target,
                        SecurityPolicyApplyStatus.Cancelled,
                        wrote,
                        Operations: operations.ToImmutable(),
                        RefreshedSnapshots: reread.Snapshot is null ? [] : [reread.Snapshot],
                        Error: reread.Error);
                }
                catch (Exception error)
                {
                    var failure = ToProviderException("ModifyLocalFirewallProfile", ids.FirstOrDefault(), error);
                    operations.Add(new SecurityPolicyApplyOperation(
                        "ModifyLocalFirewallProfile",
                        ids,
                        SecurityPolicyOperationStatus.Failed,
                        failure.NativeErrorCode));
                    AddNotStartedGroups(operations, groups, group, includeCurrent: false);
                    var reread = TryReadAfterWrite(session, operations, ids);
                    return ApplyFailure(
                        changes,
                        GetFailureStatus(failure) == SecurityPolicyApplyStatus.AccessDenied
                            ? SecurityPolicyApplyStatus.AccessDenied
                            : SecurityPolicyApplyStatus.PartialFailure,
                        failure,
                        operations.ToImmutable(),
                        wrote,
                        reread.Snapshot is null ? [] : [reread.Snapshot]);
                }
            }

            var readback = TryReadAfterWrite(session, operations, affectedEntryIds);
            if (readback.Error is not null)
            {
                return ApplyFailure(
                    changes,
                    SecurityPolicyApplyStatus.PartialFailure,
                    readback.Error,
                    operations.ToImmutable(),
                    wrote,
                    readback.Snapshot is null ? [] : [readback.Snapshot]);
            }

            if (readback.Snapshot is null || !ChangesMatchSnapshot(changes, readback.Snapshot))
            {
                var error = ProviderFailure("VerifyLocalFirewallProfileEdit", "ReadbackMismatch", null);
                operations.Add(new SecurityPolicyApplyOperation(
                    "VerifyLocalFirewallProfileEdit",
                    affectedEntryIds,
                    SecurityPolicyOperationStatus.Failed,
                    error.NativeErrorCode));
                return ApplyFailure(
                    changes,
                    SecurityPolicyApplyStatus.PartialFailure,
                    error,
                    operations.ToImmutable(),
                    wrote,
                    readback.Snapshot is null ? [] : [readback.Snapshot]);
            }

            operations.Add(new SecurityPolicyApplyOperation(
                "VerifyLocalFirewallProfileEdit",
                affectedEntryIds,
                SecurityPolicyOperationStatus.Completed));
            return new SecurityPolicyApplyResult(
                Family,
                changes.Target,
                SecurityPolicyApplyStatus.Complete,
                wrote,
                Validation: SecurityPolicyValidationResult.Valid,
                Operations: operations.ToImmutable(),
                RefreshedSnapshots: [readback.Snapshot]);
        }
    }
#endif

    private static void AddNotStartedGroups(
        ImmutableArray<SecurityPolicyApplyOperation>.Builder operations,
        ImmutableArray<IGrouping<string, EffectiveChange>> groups,
        IGrouping<string, EffectiveChange> currentGroup,
        bool includeCurrent)
    {
        var currentIndex = groups.IndexOf(currentGroup);
        for (var index = currentIndex + (includeCurrent ? 0 : 1); index < groups.Length; index++)
        {
            var ids = groups[index].Select(item => item.Change.EntryId).ToImmutableArray();
            operations.Add(new SecurityPolicyApplyOperation(
                "ModifyLocalFirewallProfile",
                ids,
                SecurityPolicyOperationStatus.NotStarted));
        }
    }

    private (SecurityPolicyFamilySnapshot? Snapshot, SecurityPolicyException? Error) TryReadAfterWrite(
        LocalNetSecurityCimSession session,
        ImmutableArray<SecurityPolicyApplyOperation>.Builder operations,
        ImmutableArray<string> entryIds)
    {
        try
        {
            var readback = ReadState(session, CancellationToken.None).Snapshot;
            return (readback, null);
        }
        catch (Exception error)
        {
            var failure = ToProviderException("ReadBackLocalFirewallPolicy", entryIds.FirstOrDefault(), error);
            operations.Add(new SecurityPolicyApplyOperation(
                "ReadBackLocalFirewallPolicy",
                entryIds,
                SecurityPolicyOperationStatus.Failed,
                failure.NativeErrorCode));
            return (null, failure);
        }
    }

    private (ImmutableArray<EffectiveChange> Changes, SecurityPolicyValidationResult? Validation) FindEffectiveChanges(
        SecurityPolicyChangeSet changes,
        SecurityPolicyFamilySnapshot current)
    {
        var effective = ImmutableArray.CreateBuilder<EffectiveChange>();
        var errors = ImmutableArray.CreateBuilder<SecurityPolicyValidationError>();
        foreach (var change in changes.Changes)
        {
            var descriptor = FindProfileField(change.EntryId);
            var matchingOutcomes = current.Entries
                .Where(outcome => string.Equals(outcome.EntryId, change.EntryId, StringComparison.Ordinal))
                .Take(2)
                .ToArray();
            if (descriptor is null || matchingOutcomes.Length != 1 ||
                matchingOutcomes[0].Status != SecurityPolicyEntryReadStatus.Read || matchingOutcomes[0].Entry is null)
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.MissingEntry, change.EntryId));
                continue;
            }

            var expected = ToConfiguredValue(descriptor, change);
            if (expected is null)
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, change.EntryId));
                continue;
            }

            if (!ConfiguredValuesEqual(expected, matchingOutcomes[0].Entry!.Configured))
            {
                effective.Add(new EffectiveChange(descriptor, change));
            }
        }

        return errors.Count == 0
            ? (effective.ToImmutable(), null)
            : (ImmutableArray<EffectiveChange>.Empty, SecurityPolicyValidationResult.Invalid(errors.ToImmutable()));
    }

    private SecurityPolicyValidationResult ValidateChanges(SecurityPolicyChangeSet changes)
    {
        var errors = ImmutableArray.CreateBuilder<SecurityPolicyValidationError>();
        if (changes.Target != SecurityPolicyTarget.LocalMachine)
        {
            errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidTarget));
        }

        if (string.IsNullOrWhiteSpace(changes.ExpectedRevision))
        {
            errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidRevision));
        }

        bool hasConnectionDescriptionChanges = ContainsConnectionSecurityDescriptionChanges(changes);
        if (hasConnectionDescriptionChanges)
        {
            if (Family != SecurityPolicyFamily.ConnectionSecurity)
            {
                errors.AddRange(changes.Changes.Select(change => new SecurityPolicyValidationError(
                    SecurityPolicyValidationErrorCode.UnsupportedValue,
                    change.EntryId)));
                return SecurityPolicyValidationResult.Invalid(errors.ToImmutable());
            }

            if (changes.Changes.Length != 1 ||
                changes.Changes[0] is not SecurityPolicySetValueChange descriptionChange ||
                !TryParseConnectionSecurityDescriptionEntryId(descriptionChange.EntryId, out _))
            {
                errors.AddRange(changes.Changes.Select(change => new SecurityPolicyValidationError(
                    SecurityPolicyValidationErrorCode.UnsupportedValue,
                    change.EntryId)));
            }
            else if (ValidateRuleFieldValue(FindFirewallRuleField("description")!, descriptionChange.Value) is { } descriptionError)
            {
                errors.Add(new SecurityPolicyValidationError(descriptionError, descriptionChange.EntryId));
            }

            return errors.Count == 0
                ? SecurityPolicyValidationResult.Valid
                : SecurityPolicyValidationResult.Invalid(errors.Distinct().ToImmutableArray());
        }

        bool hasRuleChanges = ContainsFirewallRuleChanges(changes);
        if (hasRuleChanges && Family != SecurityPolicyFamily.Firewall)
        {
            errors.AddRange(changes.Changes.Select(change => new SecurityPolicyValidationError(
                SecurityPolicyValidationErrorCode.UnsupportedValue,
                change.EntryId)));
            return SecurityPolicyValidationResult.Invalid(errors.ToImmutable());
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var change in changes.Changes)
        {
            if (!seen.Add(change.EntryId))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.DuplicateEntry, change.EntryId));
                continue;
            }

            if (change is FirewallRuleCreateChange create)
            {
                if (Family != SecurityPolicyFamily.Firewall || !hasRuleChanges)
                {
                    errors.Add(new SecurityPolicyValidationError(
                        SecurityPolicyValidationErrorCode.UnsupportedValue,
                        change.EntryId));
                }
                else if (!ValidateRuleDraft(create.Draft, out SecurityPolicyValidationErrorCode createError))
                {
                    errors.Add(new SecurityPolicyValidationError(createError, change.EntryId));
                }

                continue;
            }

            if (hasRuleChanges)
            {
                if (FindProfileField(change.EntryId) is not null)
                {
                    errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, change.EntryId));
                    continue;
                }

                if (TryParseRuleFieldEntryId(change.EntryId, out _, out FirewallRuleField? ruleField))
                {
                    if (change is SecurityPolicySetValueChange setRuleValue)
                    {
                        SecurityPolicyValidationErrorCode? valueError = ValidateRuleFieldValue(ruleField!, setRuleValue.Value);
                        if (valueError is { } code)
                        {
                            errors.Add(new SecurityPolicyValidationError(code, change.EntryId));
                        }
                    }
                    else
                    {
                        errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, change.EntryId));
                    }

                    continue;
                }

                if (TryParseRuleIdentityEntryId(change.EntryId, out _, out _) && change is SecurityPolicyRemoveValueChange)
                {
                    continue;
                }

                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidEntryId, change.EntryId));
                continue;
            }

            var field = FindProfileField(change.EntryId);
            if (field is null)
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidEntryId, change.EntryId));
                continue;
            }

            if (change is SecurityPolicySetValueChange set)
            {
                var validationError = ValidateSetValue(field, set.Value);
                if (validationError is not null)
                {
                    errors.Add(new SecurityPolicyValidationError(validationError.Value, change.EntryId));
                }
            }
            else if (change is not SecurityPolicyRemoveValueChange)
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, change.EntryId));
            }
        }

        return errors.Count == 0
            ? SecurityPolicyValidationResult.Valid
            : SecurityPolicyValidationResult.Invalid(errors.Distinct().ToImmutableArray());
    }

    private static bool TryParseRuleFieldEntryId(string entryId, out string nativeRuleId, out FirewallRuleField? field)
    {
        nativeRuleId = string.Empty;
        field = null;
        const string prefix = "firewall.rule.";
        if (!entryId.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        int separator = entryId.IndexOf('.', prefix.Length);
        if (separator < 0 || separator == prefix.Length)
        {
            return false;
        }

        string encoded = entryId[prefix.Length..separator];
        string token = entryId[(separator + 1)..];
        if (!encoded.StartsWith("b64-", StringComparison.Ordinal) ||
            token.Length == 0 || token.Contains('.', StringComparison.Ordinal))
        {
            return false;
        }

        field = FindFirewallRuleField(token);
        if (field is null)
        {
            return false;
        }

        try
        {
            string base64 = encoded[4..].Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + ((4 - base64.Length % 4) % 4), '=');
            nativeRuleId = Encoding.UTF8.GetString(Convert.FromBase64String(base64));
            return nativeRuleId.Length > 0 && string.Equals(EncodeIdentity(nativeRuleId), encoded, StringComparison.Ordinal);
        }
        catch (FormatException)
        {
            field = null;
            nativeRuleId = string.Empty;
            return false;
        }
    }

    private static bool TryParseConnectionSecurityDescriptionEntryId(string entryId, out string nativeRuleId)
    {
        nativeRuleId = string.Empty;
        const string prefix = "connection-security.rule.";
        const string suffix = ".description";
        if (!entryId.StartsWith(prefix, StringComparison.Ordinal) ||
            !entryId.EndsWith(suffix, StringComparison.Ordinal))
        {
            return false;
        }

        string encoded = entryId[prefix.Length..^suffix.Length];
        if (!encoded.StartsWith("b64-", StringComparison.Ordinal) || encoded.Contains('.', StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            string base64 = encoded[4..].Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + ((4 - base64.Length % 4) % 4), '=');
            nativeRuleId = Encoding.UTF8.GetString(Convert.FromBase64String(base64));
            return nativeRuleId.Length > 0 &&
                string.Equals(EncodeIdentity(nativeRuleId), encoded, StringComparison.Ordinal);
        }
        catch (FormatException)
        {
            nativeRuleId = string.Empty;
            return false;
        }
    }

    private static bool TryParseRuleIdentityEntryId(string entryId, out string nativeRuleId, out string prefix)
    {
        nativeRuleId = string.Empty;
        prefix = string.Empty;
        const string familyPrefix = "firewall.rule.";
        const string suffix = ".identity";
        if (!entryId.StartsWith(familyPrefix, StringComparison.Ordinal) || !entryId.EndsWith(suffix, StringComparison.Ordinal))
        {
            return false;
        }

        string encoded = entryId[familyPrefix.Length..^suffix.Length];
        if (!encoded.StartsWith("b64-", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            string base64 = encoded[4..].Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + ((4 - base64.Length % 4) % 4), '=');
            nativeRuleId = Encoding.UTF8.GetString(Convert.FromBase64String(base64));
            if (nativeRuleId.Length == 0 || !string.Equals(EncodeIdentity(nativeRuleId), encoded, StringComparison.Ordinal))
            {
                nativeRuleId = string.Empty;
                return false;
            }

            prefix = "firewall.rule." + encoded;
            return true;
        }
        catch (FormatException)
        {
            nativeRuleId = string.Empty;
            return false;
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

    private static SecurityPolicyValidationErrorCode? ValidateRuleFieldValue(FirewallRuleField field, SecurityPolicyValue value)
    {
        if (field.Kind == SecurityPolicyValueKind.String && value is SecurityPolicyStringValue text)
        {
            if (text.Value.Length > 32768 || text.Value.Any(char.IsControl))
            {
                return SecurityPolicyValidationErrorCode.ConstraintViolation;
            }

            if (field.Token == "display-name" && string.IsNullOrWhiteSpace(text.Value))
            {
                return SecurityPolicyValidationErrorCode.MissingValue;
            }

            if (field.Token == "protocol" && !IsSupportedProtocol(text.Value))
            {
                return SecurityPolicyValidationErrorCode.ConstraintViolation;
            }

            if (field.Token == "program" && text.Value.Length > 0 && text.Value != "Any" && !Path.IsPathFullyQualified(text.Value))
            {
                return SecurityPolicyValidationErrorCode.ConstraintViolation;
            }

            return null;
        }

        if (field.Kind == SecurityPolicyValueKind.Boolean && value is SecurityPolicyBooleanValue)
        {
            return null;
        }

        if (field.Kind == SecurityPolicyValueKind.Integer && value is SecurityPolicyIntegerValue integer)
        {
            return field.Token == "interface-types" && (integer.Value < 0 || integer.Value > 7 || (integer.Value & ~7) != 0)
                ? SecurityPolicyValidationErrorCode.ConstraintViolation
                : null;
        }

        if (field.Kind == SecurityPolicyValueKind.Enum && value is SecurityPolicyEnumValue enumValue)
        {
            bool allowed = field.Token switch
            {
                "direction" => enumValue.ValueId is "inbound" or "outbound",
                "action" => enumValue.ValueId is "allow" or "block" or "allow-bypass",
                "edge-traversal" => enumValue.ValueId is "block" or "allow" or "defer-to-user" or "defer-to-app",
                "authentication" => enumValue.ValueId is "not-required" or "required" or "no-encap",
                "encryption" => enumValue.ValueId is "not-required" or "required" or "dynamic",
                _ => false,
            };
            return allowed ? null : SecurityPolicyValidationErrorCode.ConstraintViolation;
        }

        if (field.Kind == SecurityPolicyValueKind.StringList && value is SecurityPolicyStringListValue list)
        {
            if (list.Values.Length > 256 || list.Values.Any(item => string.IsNullOrWhiteSpace(item) || item.Any(char.IsControl)))
            {
                return SecurityPolicyValidationErrorCode.ConstraintViolation;
            }

            if (list.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != list.Values.Length)
            {
                return SecurityPolicyValidationErrorCode.ConstraintViolation;
            }

            if (field.Token == "profiles")
            {
                string[] allowed = ["any", "domain", "private", "public"];
                return !list.Values.All(item => allowed.Contains(item, StringComparer.OrdinalIgnoreCase)) ||
                    list.Values.Contains("any", StringComparer.OrdinalIgnoreCase) && list.Values.Length != 1 ||
                    list.Values.Length == 0
                    ? SecurityPolicyValidationErrorCode.ConstraintViolation
                    : null;
            }

            if (field.Token is "local-ports" or "remote-ports")
            {
                return list.Values.All(IsValidPortExpression) ? null : SecurityPolicyValidationErrorCode.ConstraintViolation;
            }

            if (field.Token is "local-addresses" or "remote-addresses")
            {
                return list.Values.All(IsValidAddressExpression) ? null : SecurityPolicyValidationErrorCode.ConstraintViolation;
            }

            return null;
        }

        return SecurityPolicyValidationErrorCode.ValueTypeMismatch;
    }

    private static bool IsSupportedProtocol(string protocol) =>
        protocol is "Any" or "TCP" or "UDP" or "ICMPv4" or "ICMPv6" ||
        ushort.TryParse(protocol, NumberStyles.None, CultureInfo.InvariantCulture, out _);

    private static bool IsValidPortExpression(string value)
    {
        if (value.Equals("Any", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string[] parts = value.Split('-', StringSplitOptions.None);
        if (parts.Length == 1)
        {
            return ushort.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out ushort port) && port > 0;
        }

        return parts.Length == 2 &&
            ushort.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out ushort first) &&
            ushort.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out ushort last) &&
            first > 0 && last >= first;
    }

    private static bool IsValidAddressExpression(string value)
    {
        if (value.Equals("Any", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("LocalSubnet", StringComparison.OrdinalIgnoreCase) ||
            value is "DNS" or "DHCP" or "WINS" or "DefaultGateway")
        {
            return true;
        }

        string[] range = value.Split('-', StringSplitOptions.None);
        if (range.Length == 2)
        {
            return System.Net.IPAddress.TryParse(range[0], out var first) &&
                System.Net.IPAddress.TryParse(range[1], out var last) &&
                first.AddressFamily == last.AddressFamily;
        }

        string[] cidr = value.Split('/', StringSplitOptions.None);
        if (cidr.Length is 1 or 2 && System.Net.IPAddress.TryParse(cidr[0], out var address))
        {
            if (cidr.Length == 1)
            {
                return true;
            }

            int maximum = address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
            return int.TryParse(cidr[1], NumberStyles.None, CultureInfo.InvariantCulture, out int prefix) && prefix <= maximum;
        }

        return false;
    }

    private static bool ValidateRuleDraft(FirewallRuleDraft draft, out SecurityPolicyValidationErrorCode error)
    {
        error = SecurityPolicyValidationErrorCode.ConstraintViolation;
        var required = new Dictionary<string, SecurityPolicyValue>(StringComparer.Ordinal)
        {
            ["display-name"] = new SecurityPolicyStringValue(draft.DisplayName),
            ["description"] = new SecurityPolicyStringValue(draft.Description),
            ["direction"] = new SecurityPolicyEnumValue(draft.Direction),
            ["action"] = new SecurityPolicyEnumValue(draft.Action),
            ["protocol"] = new SecurityPolicyStringValue(draft.Protocol),
            ["local-ports"] = new SecurityPolicyStringListValue(draft.LocalPorts),
            ["remote-ports"] = new SecurityPolicyStringListValue(draft.RemotePorts),
            ["local-addresses"] = new SecurityPolicyStringListValue(draft.LocalAddresses),
            ["remote-addresses"] = new SecurityPolicyStringListValue(draft.RemoteAddresses),
            ["program"] = new SecurityPolicyStringValue(draft.Program),
            ["service"] = new SecurityPolicyStringValue(draft.Service),
            ["profiles"] = new SecurityPolicyStringListValue(draft.Profiles),
        };

        foreach ((string token, SecurityPolicyValue value) in required)
        {
            FirewallRuleField field = FindFirewallRuleField(token)!;
            if (ValidateRuleFieldValue(field, value) is { } valueError)
            {
                error = valueError;
                return false;
            }
        }

        bool portProtocol = draft.Protocol is "TCP" or "UDP";
        if (!portProtocol && (draft.LocalPorts.Any(port => port != "Any") || draft.RemotePorts.Any(port => port != "Any")))
        {
            error = SecurityPolicyValidationErrorCode.ConstraintViolation;
            return false;
        }

        if (!string.IsNullOrWhiteSpace(draft.Program) && draft.Program != "Any" && !string.Equals(draft.Service, "Any", StringComparison.OrdinalIgnoreCase))
        {
            error = SecurityPolicyValidationErrorCode.ConstraintViolation;
            return false;
        }

        error = default;
        return true;
    }

    private static SecurityPolicyValidationErrorCode? ValidateSetValue(ProfileField field, SecurityPolicyValue value)
    {
        if (field.Kind == SecurityPolicyValueKind.Boolean && value is SecurityPolicyBooleanValue)
        {
            return null;
        }

        if (field.Kind == SecurityPolicyValueKind.Enum && value is SecurityPolicyEnumValue enumValue &&
            field.Constraint is SecurityPolicyEnumConstraint constraint &&
            constraint.AllowedValueIds.Contains(enumValue.ValueId, StringComparer.Ordinal))
        {
            return null;
        }

        if (field.Kind == SecurityPolicyValueKind.Enum && value is SecurityPolicyEnumValue)
        {
            return SecurityPolicyValidationErrorCode.ConstraintViolation;
        }

        return SecurityPolicyValidationErrorCode.ValueTypeMismatch;
    }

    private static SecurityPolicyConfiguredValue? ToConfiguredValue(ProfileField field, SecurityPolicyEntryChange change)
    {
        if (change is SecurityPolicyRemoveValueChange)
        {
            return SecurityPolicyConfiguredValue.NotConfigured;
        }

        if (change is not SecurityPolicySetValueChange set)
        {
            return null;
        }

        if (field.Kind == SecurityPolicyValueKind.Boolean && set.Value is SecurityPolicyBooleanValue boolean)
        {
            return SecurityPolicyConfiguredValue.Configured(boolean);
        }

        if (field.Kind == SecurityPolicyValueKind.Enum && set.Value is SecurityPolicyEnumValue enumValue &&
            field.Constraint is SecurityPolicyEnumConstraint constraint &&
            constraint.AllowedValueIds.Contains(enumValue.ValueId, StringComparer.Ordinal))
        {
            return SecurityPolicyConfiguredValue.Configured(enumValue);
        }

        return null;
    }

    private static object ToNativeValue(ProfileField field, SecurityPolicyEntryChange change)
    {
        if (change is SecurityPolicyRemoveValueChange)
        {
            return field.NativeProperty switch
            {
                "Enabled" => (ushort)2,
                "DefaultInboundAction" or "DefaultOutboundAction" => (ushort)0,
                _ => throw new ArgumentOutOfRangeException(nameof(field))
            };
        }

        if (change is not SecurityPolicySetValueChange set)
        {
            throw new ArgumentOutOfRangeException(nameof(change));
        }

        return (field.NativeProperty, set.Value) switch
        {
            ("Enabled", SecurityPolicyBooleanValue { Value: false }) => (ushort)0,
            ("Enabled", SecurityPolicyBooleanValue { Value: true }) => (ushort)1,
            ("DefaultInboundAction" or "DefaultOutboundAction", SecurityPolicyEnumValue { ValueId: "allow" }) => (ushort)2,
            ("DefaultInboundAction" or "DefaultOutboundAction", SecurityPolicyEnumValue { ValueId: "block" }) => (ushort)4,
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };
    }

    private static bool ConfiguredValuesEqual(
        SecurityPolicyConfiguredValue expected,
        SecurityPolicyConfiguredValue actual) =>
        expected.Status == actual.Status && Equals(expected.Value, actual.Value);

    private static bool ChangesMatchSnapshot(
        SecurityPolicyChangeSet changes,
        SecurityPolicyFamilySnapshot snapshot,
        ImmutableArray<string> entryIds = default)
    {
        var selectedIds = entryIds.IsDefault
            ? changes.Changes.Select(change => change.EntryId).ToHashSet(StringComparer.Ordinal)
            : entryIds.ToHashSet(StringComparer.Ordinal);
        foreach (var change in changes.Changes)
        {
            if (!selectedIds.Contains(change.EntryId))
            {
                continue;
            }

            var matches = snapshot.Entries.Where(outcome => string.Equals(outcome.EntryId, change.EntryId, StringComparison.Ordinal))
                .Take(2)
                .ToArray();
            if (matches.Length != 1 ||
                matches[0].Status != SecurityPolicyEntryReadStatus.Read ||
                matches[0].Entry is null)
            {
                return false;
            }

            var outcome = matches[0];
            var field = FindProfileField(change.EntryId);
            var expected = field is null ? null : ToConfiguredValue(field, change);
            if (expected is null || !ConfiguredValuesEqual(expected, outcome.Entry!.Configured))
            {
                return false;
            }
        }

        return true;
    }

    private static ImmutableArray<string> GetCompletedEntryIds(
        ImmutableArray<SecurityPolicyApplyOperation>.Builder operations) =>
        operations
            .Where(operation => operation.Operation == "ModifyLocalFirewallProfile" &&
                operation.Status == SecurityPolicyOperationStatus.Completed)
            .SelectMany(operation => operation.EntryIds)
            .ToImmutableArray();

    private static ProfileField? FindProfileField(string entryId)
    {
        foreach (var profileName in ProfileNames)
        {
            foreach (var field in ProfileFields)
            {
                if (string.Equals(entryId, CreateProfileEntryId(profileName, field), StringComparison.Ordinal))
                {
                    return field with { ProfileName = profileName };
                }
            }
        }

        return null;
    }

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

    private SecurityPolicyApplyResult ApplyFailure(
        SecurityPolicyChangeSet changes,
        SecurityPolicyApplyStatus status,
        SecurityPolicyException error,
        ImmutableArray<SecurityPolicyApplyOperation> operations,
        bool wrote,
        ImmutableArray<SecurityPolicyFamilySnapshot> snapshots) =>
        new(
            Family,
            changes.Target,
            status,
            wrote,
            Validation: status == SecurityPolicyApplyStatus.ValidationRefused
                ? SecurityPolicyValidationResult.Invalid(
                    changes.Changes.Select(change => new SecurityPolicyValidationError(
                        SecurityPolicyValidationErrorCode.UnsupportedValue,
                        change.EntryId)).ToImmutableArray())
                : null,
            Operations: operations,
            RefreshedSnapshots: snapshots,
            Error: error);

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

    private static SecurityPolicyApplyStatus GetFailureStatus(SecurityPolicyException error) =>
        IsAccessDenied(error)
            ? SecurityPolicyApplyStatus.AccessDenied
            : SecurityPolicyApplyStatus.PartialFailure;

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

        foreach (var outcome in entries.OrderBy(entry => entry.EntryId, StringComparer.Ordinal))
        {
            canonical.Append('\n').Append(outcome.EntryId)
                .Append('|').Append((int)outcome.Status)
                .Append('|').Append(outcome.Entry?.Definition.ValueKind.ToString() ?? string.Empty)
                .Append('|').Append(outcome.Entry?.Configured.Status.ToString() ?? string.Empty)
                .Append('|').Append(FormatValue(outcome.Entry?.Configured.Value))
                .Append('|').Append(outcome.Entry?.Effective.Availability.ToString() ?? string.Empty)
                .Append('|').Append(FormatValue(outcome.Entry?.Effective.Value))
                .Append('|').Append(outcome.Error?.Operation ?? string.Empty)
                .Append('|').Append(outcome.Error?.NativeErrorCode?.Kind.ToString() ?? string.Empty)
                .Append('|').Append(outcome.Error?.NativeErrorCode?.Code ?? string.Empty);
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

    private sealed record EffectiveChange(ProfileField Field, SecurityPolicyEntryChange Change);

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
