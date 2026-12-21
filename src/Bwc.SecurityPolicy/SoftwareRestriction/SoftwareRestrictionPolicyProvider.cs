using System.Collections.Immutable;
using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Bwc.Gpo.Pol;
using Bwc.Gpo.Store;

namespace Bwc.SecurityPolicy.SoftwareRestriction;

public enum SoftwareRestrictionRuleKind
{
    Path,
    Hash,
    Zone,
    Certificate,
    Unsupported,
}

public sealed record SoftwareRestrictionPolicyRawValue(string Name, uint Type, ImmutableArray<byte> Data);

/// <summary>A parsed SRP rule. Raw values and unrecognized fields remain available so sparse edits preserve them.</summary>
public sealed record SoftwareRestrictionPolicyRuleValue : SecurityPolicyValue
{
    public SoftwareRestrictionRuleKind Kind { get; init; }
    public string NativeKey { get; init; }
    public uint LevelId { get; init; }
    public Guid RuleGuid { get; init; }
    public string Description { get; init; }
    public string ItemData { get; init; }
    public uint ItemDataType { get; init; }
    public string FriendlyName { get; init; }
    public ulong ItemSize { get; init; }
    public uint HashAlgorithm { get; init; }
    public uint? ZoneId { get; init; }
    public string CertificateStore { get; init; }
    public string CertificateThumbprint { get; init; }
    public ImmutableArray<SoftwareRestrictionPolicyRawValue> RawValues { get; init; }
    public bool CanEdit { get; init; }
    public bool CanRemove { get; init; }

    public SoftwareRestrictionPolicyRuleValue(
        SoftwareRestrictionRuleKind kind,
        string nativeKey,
        uint levelId,
        Guid ruleGuid,
        string description,
        string itemData = "",
        uint itemDataType = (uint)PolValueType.ExpandString,
        string friendlyName = "",
        ulong itemSize = 0,
        uint hashAlgorithm = 0,
        uint? zoneId = null,
        string certificateStore = "",
        string certificateThumbprint = "",
        ImmutableArray<SoftwareRestrictionPolicyRawValue> rawValues = default,
        bool canEdit = false)
    {
        Kind = kind;
        NativeKey = nativeKey ?? string.Empty;
        LevelId = levelId;
        RuleGuid = ruleGuid;
        Description = description ?? string.Empty;
        ItemData = itemData ?? string.Empty;
        ItemDataType = itemDataType;
        FriendlyName = friendlyName ?? string.Empty;
        ItemSize = itemSize;
        HashAlgorithm = hashAlgorithm;
        ZoneId = zoneId;
        CertificateStore = certificateStore ?? string.Empty;
        CertificateThumbprint = certificateThumbprint ?? string.Empty;
        RawValues = rawValues.IsDefault ? ImmutableArray<SoftwareRestrictionPolicyRawValue>.Empty : rawValues;
        CanEdit = canEdit;
    }
}

public sealed record SoftwareRestrictionPolicyNativeFailure(string Operation, int? Win32ErrorCode, string? ProviderCode = null);

/// <summary>One independent read of the seven machine-scope SAFER policy information classes.</summary>
public sealed record SoftwareRestrictionPolicyNativeSnapshot(
    ImmutableArray<uint>? Levels,
    bool? TransparentEnforcement,
    uint? DefaultLevel,
    bool? EvaluateUserScope,
    uint? ScopeFlags,
    uint? DefaultLevelFlags,
    bool? AuthenticodeEnabled,
    ImmutableDictionary<string, SoftwareRestrictionPolicyNativeFailure> Failures);

#if BWC_E2E
/// <summary>Explicit native-source substitution used only by a sandbox-backed E2E provider.</summary>
public interface ISoftwareRestrictionEffectiveReaderForE2E
{
    SoftwareRestrictionPolicyNativeSnapshot Read(CancellationToken cancellationToken);
}
#endif

/// <summary>Reads local Software Restriction Policy records and effective SAFER state as independent sources.</summary>
public sealed class SoftwareRestrictionPolicyProvider : ISecurityPolicyProvider
{
    public const string DefaultLevelEntryId = "software-restriction.default-level";
    public const string LevelsEntryId = "software-restriction.levels";
    public const string TransparentEnforcementEntryId = "software-restriction.transparent-enforcement";
    public const string PolicyScopeEntryId = "software-restriction.policy-scope";
    public const string AuthenticodeEntryId = "software-restriction.authenticode-enabled";
    public const string DesignatedFileTypesEntryId = "software-restriction.designated-file-types";
    public const string EvaluateUserScopeEntryId = "software-restriction.evaluate-user-scope";
    public const string ScopeFlagsEntryId = "software-restriction.scope-flags";
    public const string DefaultLevelFlagsEntryId = "software-restriction.default-level-flags";
    public const string SaferKey = @"Software\Policies\Microsoft\Windows\Safer\CodeIdentifiers";

    private const uint HashAlgorithmMd5 = 32771;
    private const uint HashAlgorithmSha1 = 32772;
    private const int ErrorAccessDenied = 5;
    private static readonly ImmutableArray<string> SettingEntryIds =
    [
        DefaultLevelEntryId,
        LevelsEntryId,
        TransparentEnforcementEntryId,
        PolicyScopeEntryId,
        AuthenticodeEntryId,
        DesignatedFileTypesEntryId,
        EvaluateUserScopeEntryId,
        ScopeFlagsEntryId,
        DefaultLevelFlagsEntryId,
    ];

    private readonly GpoStore _store;
#if BWC_E2E
    private readonly bool _sandboxed;
#endif
    private readonly ConcurrentDictionary<string, string> _localHashesByRevision = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (bool Readable, bool Defined)> _localPolicyStatesByRevision = new(StringComparer.Ordinal);
#if BWC_E2E
    private readonly ISoftwareRestrictionEffectiveReaderForE2E? _effectiveReader;

    /// <summary>Creates an E2E native reader whose apply path is always refused without an explicit sandbox.</summary>
    public SoftwareRestrictionPolicyProvider()
    {
        _store = new GpoStore(new SystemGpoStorePolicy());
    }

    /// <summary>Creates an isolated provider that writes only through the supplied sandbox GPO.</summary>
    public SoftwareRestrictionPolicyProvider(
        SandboxGpoStorePolicy sandboxPolicy,
        GpoStoreOptions? options = null,
        ISoftwareRestrictionEffectiveReaderForE2E? effectiveReader = null)
    {
        ArgumentNullException.ThrowIfNull(sandboxPolicy);
        _store = new GpoStore(sandboxPolicy, options);
        _sandboxed = true;
        _effectiveReader = effectiveReader;
    }
#else
    /// <summary>Creates the shipping provider for the local Machine GPO and native effective SAFER state.</summary>
    public SoftwareRestrictionPolicyProvider()
    {
        _store = new GpoStore(new SystemGpoStorePolicy());
    }
#endif

    public SecurityPolicyFamily Family => SecurityPolicyFamily.SoftwareRestriction;

    /// <summary>Only an explicit sandbox may exercise the partial, documented SRP creation baseline.</summary>
    public bool CanCreateFromKnownDefaults
    {
        get
        {
#if BWC_E2E
            return _sandboxed;
#else
            return false;
#endif
        }
    }

    public bool IsLocalPolicyKnown(SecurityPolicyFamilySnapshot snapshot) =>
        snapshot.Family == Family &&
        _localPolicyStatesByRevision.TryGetValue(snapshot.Revision, out var state) && state.Readable;

    public bool IsLocalPolicyDefined(SecurityPolicyFamilySnapshot snapshot) =>
        snapshot.Family == Family &&
        _localPolicyStatesByRevision.TryGetValue(snapshot.Revision, out var state) &&
        state.Readable && state.Defined;

    /// <summary>
    /// Writes only the documented install-time default level and DLL-exclusion mode, and only through the isolated
    /// E2E sandbox. MMC's complete initial value set has not been captured, so shipping creation remains disabled.
    /// </summary>
    public Task<SecurityPolicyApplyResult> CreateKnownDefaultsAsync(
        SecurityPolicyFamilySnapshot snapshot,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var changes = new SecurityPolicyChangeSet(
            Family,
            SecurityPolicyTarget.LocalMachine,
            snapshot.Revision,
            [
                new SecurityPolicySetValueChange(DefaultLevelEntryId, new SecurityPolicyEnumValue("unrestricted")),
                new SecurityPolicySetValueChange(TransparentEnforcementEntryId, new SecurityPolicyEnumValue("skip-dlls")),
            ]);

        if (!CanCreateFromKnownDefaults)
        {
            return Task.FromResult(Refused(changes, null, "SrpCreateUnverified",
                "The complete MMC Software Restriction Policy creation defaults are unverified."));
        }

        if (!IsLocalPolicyKnown(snapshot))
        {
            return Task.FromResult(Refused(changes, null, "SrpLocalStateUnavailable",
                "The local Software Restriction Policy state could not be read safely."));
        }

        if (IsLocalPolicyDefined(snapshot))
        {
            return Task.FromResult(Result(changes, SecurityPolicyApplyStatus.NoOp, false));
        }

        return ApplyAsync(changes, cancellationToken);
    }

    public static bool IsPolicyEntry(string entryId) =>
        SettingEntryIds.Contains(entryId, StringComparer.Ordinal) ||
        entryId.StartsWith("software-restriction.rule.unsupported.", StringComparison.Ordinal) ||
        TryParseRuleEntryId(entryId, out _, out _, out _);

    public static string GetRuleEntryId(SoftwareRestrictionRuleKind kind, uint levelId, Guid ruleGuid)
    {
        if (kind is not (SoftwareRestrictionRuleKind.Path or SoftwareRestrictionRuleKind.Hash or SoftwareRestrictionRuleKind.Zone) ||
            ruleGuid == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(nameof(kind), "Only verified path, hash, and URL-zone rule IDs can be authored.");
        }

        return $"software-restriction.rule.{RuleToken(kind)}.{levelId:X8}.{ruleGuid:D}".ToLowerInvariant();
    }

    public static string GetDisplayName(string entryId, SecurityPolicyEntrySnapshot? entry = null)
    {
        if (entryId == DefaultLevelEntryId) return "Default security level";
        if (entryId == LevelsEntryId) return "Available security levels";
        if (entryId == TransparentEnforcementEntryId) return "Transparent enforcement";
        if (entryId == PolicyScopeEntryId) return "Policy scope";
        if (entryId == AuthenticodeEntryId) return "Authenticode rules";
        if (entryId == DesignatedFileTypesEntryId) return "Designated file types";
        if (entryId == EvaluateUserScopeEntryId) return "Evaluate user scope";
        if (entryId == ScopeFlagsEntryId) return "Scope flags";
        if (entryId == DefaultLevelFlagsEntryId) return "Default security level flags";
        if (entry?.Configured.Value is SoftwareRestrictionPolicyRuleValue rule)
        {
            if (!string.IsNullOrWhiteSpace(rule.Description)) return rule.Description;
            return rule.Kind switch
            {
                SoftwareRestrictionRuleKind.Path => $"Path rule {ShortRuleId(rule.RuleGuid)}",
                SoftwareRestrictionRuleKind.Hash => $"Hash rule {ShortRuleId(rule.RuleGuid)}",
                SoftwareRestrictionRuleKind.Zone => $"Internet zone rule {ShortRuleId(rule.RuleGuid)}",
                SoftwareRestrictionRuleKind.Certificate => $"{rule.CertificateStore} certificate {rule.CertificateThumbprint[..Math.Min(8, rule.CertificateThumbprint.Length)]}",
                _ => $"Unsupported software restriction rule {ShortRuleId(rule.RuleGuid)}",
            };
        }

        if (TryParseRuleEntryId(entryId, out SoftwareRestrictionRuleKind kind, out _, out Guid guid))
        {
            return $"{RuleToken(kind)} rule {ShortRuleId(guid)}";
        }

        throw new KeyNotFoundException($"No Software Restriction Policy row maps entry ID '{entryId}'.");
    }

    public static string GetValueDisplayName(string entryId, SecurityPolicyValue value)
    {
        if (value is SoftwareRestrictionPolicyRuleValue rule)
        {
            string kind = rule.Kind switch
            {
                SoftwareRestrictionRuleKind.Path => "Path",
                SoftwareRestrictionRuleKind.Hash => "Hash",
                SoftwareRestrictionRuleKind.Zone => "Internet zone",
                SoftwareRestrictionRuleKind.Certificate => rule.CertificateStore,
                _ => "Unsupported",
            };
            string data = rule.Kind switch
            {
                SoftwareRestrictionRuleKind.Hash => rule.ItemData,
                SoftwareRestrictionRuleKind.Certificate => rule.CertificateThumbprint,
                _ => rule.ItemData,
            };
            return string.IsNullOrWhiteSpace(data) ? kind : $"{kind}: {data}";
        }

        if (value is SecurityPolicyEnumValue choice)
        {
            if (entryId == DefaultLevelEntryId)
            {
                return choice.ValueId switch
                {
                    "disallowed" => "Disallowed",
                    "normal-user" => "Basic User",
                    "unrestricted" => "Unrestricted",
                    "enabled" => "Enabled",
                    "disabled" => "Disabled",
                    "skip-dlls" => "Skip DLLs",
                    "all-files" => "All files",
                    "all-users" => "All users",
                    "skip-administrators" => "Skip administrators",
                    _ => choice.ValueId,
                };
            }

            if (entryId == TransparentEnforcementEntryId)
            {
                return choice.ValueId switch
                {
                    "disabled" => "Disabled",
                    "enabled" => "Enabled",
                    "skip-dlls" => "Skip DLLs",
                    "all-files" => "All files",
                    _ => choice.ValueId,
                };
            }

            if (entryId == PolicyScopeEntryId)
            {
                return choice.ValueId switch
                {
                    "all-users" => "All users",
                    "skip-administrators" => "Skip administrators",
                    _ => choice.ValueId,
                };
            }
        }

        return value switch
        {
            SecurityPolicyBooleanValue boolean => boolean.Value ? "Enabled" : "Disabled",
            SecurityPolicyIntegerValue number => number.Value.ToString(CultureInfo.InvariantCulture),
            SecurityPolicyStringListValue strings => string.Join(", ", strings.Values),
            SecurityPolicyStringValue text => text.Value,
            _ => "Unknown",
        };
    }

    public Task<SecurityPolicyFamilySnapshot> ReadAsync(SecurityPolicyReadRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Family != Family || request.Target != SecurityPolicyTarget.LocalMachine)
        {
            throw PolicyError("Read", null, "InvalidTarget", "Software Restriction Policies only support the local machine target.");
        }

        return Task.Run(() => ReadSnapshot(cancellationToken), cancellationToken);
    }

    public Task<SecurityPolicyApplyResult> ApplyAsync(SecurityPolicyChangeSet changes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);
#if BWC_E2E
        if (!_sandboxed)
        {
            return Task.FromResult(Refused(changes, null, "E2EFixtureRequired", "SRP writes require an explicit run-scoped sandbox GPO."));
        }
#endif
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(Result(changes, SecurityPolicyApplyStatus.Cancelled, false));
        }

        return Task.Run(() => ApplyCore(changes, cancellationToken), cancellationToken);
    }

    private SecurityPolicyFamilySnapshot ReadSnapshot(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        GpoSnapshot? gpo = null;
        Exception? localFailure = null;
        try
        {
            gpo = _store.Open(cancellationToken);
            if (gpo.Machine.Pol is null)
            {
                localFailure = gpo.Machine.PolFailure ?? new InvalidDataException("The local machine Registry.pol is unavailable.");
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException) { localFailure = error; }

        SoftwareRestrictionPolicyNativeSnapshot native = ReadEffective(cancellationToken);
        PolDocument? pol = gpo?.Machine.Pol;
        var outcomes = ImmutableArray.CreateBuilder<SecurityPolicyEntryReadOutcome>();
        foreach (string entryId in SettingEntryIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            outcomes.Add(ReadSetting(entryId, pol, localFailure, native));
        }

        if (pol is not null)
        {
            foreach (SecurityPolicyEntryReadOutcome rule in ReadRules(pol))
            {
                outcomes.Add(rule);
            }
        }

        string revision = ComputeRevision(pol?.ToBytes() ?? [], localFailure is null, native);
        _localHashesByRevision[revision] = pol is null ? string.Empty : HashPol(pol);
        _localPolicyStatesByRevision[revision] = (
            localFailure is null && pol is not null,
            pol is not null && pol.EnumerateRecords().Any(record => IsSameOrBelow(record.Key, SaferKey)));
        return new SecurityPolicyFamilySnapshot(Family, SecurityPolicyTarget.LocalMachine, revision, DateTimeOffset.UtcNow, outcomes.ToImmutable());
    }

    private SecurityPolicyEntryReadOutcome ReadSetting(
        string entryId,
        PolDocument? pol,
        Exception? localFailure,
        SoftwareRestrictionPolicyNativeSnapshot native)
    {
        SecurityPolicyValueKind kind = entryId switch
        {
            DefaultLevelEntryId or TransparentEnforcementEntryId or PolicyScopeEntryId => SecurityPolicyValueKind.Enum,
            AuthenticodeEntryId or EvaluateUserScopeEntryId => SecurityPolicyValueKind.Boolean,
            DesignatedFileTypesEntryId or LevelsEntryId => SecurityPolicyValueKind.StringList,
            _ => SecurityPolicyValueKind.Integer,
        };
        SecurityPolicyValueConstraint constraint = entryId switch
        {
            DefaultLevelEntryId => new SecurityPolicyEnumConstraint(["disallowed", "normal-user", "unrestricted"]),
            TransparentEnforcementEntryId => new SecurityPolicyEnumConstraint(["disabled", "skip-dlls", "all-files"]),
            PolicyScopeEntryId => new SecurityPolicyEnumConstraint(["all-users", "skip-administrators"]),
            DesignatedFileTypesEntryId => new SecurityPolicyStringListConstraint(0, 4096),
            LevelsEntryId => new SecurityPolicyStringListConstraint(0, 4096),
            ScopeFlagsEntryId or DefaultLevelFlagsEntryId => new SecurityPolicyIntegerConstraint(0, uint.MaxValue),
            _ => SecurityPolicyUnconstrainedValue.Instance,
        };
        var definition = new SecurityPolicyEntryDefinition(entryId, kind, constraint);
        if (localFailure is not null)
        {
            SecurityPolicyException error = Translate(localFailure, "ReadLocalRegistryPol", entryId);
            return new SecurityPolicyEntryReadOutcome(entryId,
                error.NativeErrorCode?.Code == "5" ? SecurityPolicyEntryReadStatus.Denied : SecurityPolicyEntryReadStatus.Failed,
                new SecurityPolicyEntrySnapshot(definition,
                    error.NativeErrorCode?.Code == "5" ? SecurityPolicyConfiguredValue.Denied : SecurityPolicyConfiguredValue.Unknown,
                    Effective(entryId, native, out _)), error);
        }

        (SecurityPolicyConfiguredValue configured, SecurityPolicyEntryReadStatus? localStatus, SecurityPolicyException? localError) =
            ReadConfiguredSetting(entryId, pol!);
        SecurityPolicyEffectiveValue effective = Effective(entryId, native, out SecurityPolicyException? effectiveError);
        SecurityPolicyEntryReadStatus status = localStatus ?? (effective.Availability switch
        {
            SecurityPolicyEffectiveValueAvailability.Available or SecurityPolicyEffectiveValueAvailability.NotApplicable => SecurityPolicyEntryReadStatus.Read,
            SecurityPolicyEffectiveValueAvailability.Denied => SecurityPolicyEntryReadStatus.Denied,
            _ => SecurityPolicyEntryReadStatus.Unknown,
        });
        return new SecurityPolicyEntryReadOutcome(entryId, status,
            new SecurityPolicyEntrySnapshot(definition, configured, effective), localError ?? effectiveError);
    }

    private static (SecurityPolicyConfiguredValue Value, SecurityPolicyEntryReadStatus? Status, SecurityPolicyException? Error) ReadConfiguredSetting(
        string entryId,
        PolDocument pol)
    {
        string valueName = entryId switch
        {
            DefaultLevelEntryId => "DefaultLevel",
            TransparentEnforcementEntryId => "TransparentEnabled",
            PolicyScopeEntryId => "PolicyScope",
            AuthenticodeEntryId => "AuthenticodeEnabled",
            DesignatedFileTypesEntryId => "ExecutableTypes",
            _ => string.Empty,
        };
        if (valueName.Length == 0)
        {
            return (SecurityPolicyConfiguredValue.NotConfigured, null, null);
        }

        PolRecord? record = pol.GetValue(SaferKey, valueName);
        if (record is null)
        {
            return (SecurityPolicyConfiguredValue.NotConfigured, null, null);
        }

        SecurityPolicyValue? value = entryId switch
        {
            DefaultLevelEntryId when TryReadDword(record, out uint level) => LevelValue(level),
            TransparentEnforcementEntryId when TryReadDword(record, out uint mode) && mode <= 2 => new SecurityPolicyEnumValue(mode switch
            {
                0 => "disabled",
                1 => "skip-dlls",
                _ => "all-files",
            }),
            PolicyScopeEntryId when TryReadDword(record, out uint scope) && scope <= 1 => new SecurityPolicyEnumValue(scope == 0 ? "all-users" : "skip-administrators"),
            AuthenticodeEntryId when TryReadDword(record, out uint enabled) && enabled <= 1 => new SecurityPolicyBooleanValue(enabled != 0),
            DesignatedFileTypesEntryId when record.Type == (uint)PolValueType.MultiString && TryReadMultiString(record, out ImmutableArray<string> extensions) =>
                new SecurityPolicyStringListValue(extensions),
            _ => null,
        };
        return value is null
            ? (SecurityPolicyConfiguredValue.Unknown, SecurityPolicyEntryReadStatus.Unsupported,
                PolicyError("DecodeLocalSetting", entryId, "UnsupportedRegistryPolValue", $"'{valueName}' has a Registry.pol type or shape this editor does not support."))
            : (SecurityPolicyConfiguredValue.Configured(value), null, null);
    }

    private static IEnumerable<SecurityPolicyEntryReadOutcome> ReadRules(PolDocument pol)
    {
        string[] keys = pol.EnumerateRecords().Where(record => !record.IsInstruction)
            .Select(record => record.Key).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (string key in keys)
        {
            if (!TryClassifyRuleKey(key, out SoftwareRestrictionRuleKind kind, out uint levelId, out Guid guid, out string store, out string thumbprint))
            {
                continue;
            }

            ImmutableArray<SoftwareRestrictionPolicyRawValue> raw = pol.GetRecords(key)
                .Where(record => !record.IsInstruction)
                .Select(record => new SoftwareRestrictionPolicyRawValue(record.ValueName, record.Type, ImmutableArray.Create(record.Data.ToArray())))
                .ToImmutableArray();
            bool supported = TryParseRule(kind, key, levelId, guid, store, thumbprint, raw, out SoftwareRestrictionPolicyRuleValue? rule);
            rule ??= new SoftwareRestrictionPolicyRuleValue(kind, key, levelId, guid, string.Empty,
                certificateStore: store, certificateThumbprint: thumbprint, rawValues: raw);
            if (supported)
            {
                rule = rule with { CanRemove = CanRemoveRule(kind, key, pol) };
            }

            string entryId = kind is SoftwareRestrictionRuleKind.Certificate or SoftwareRestrictionRuleKind.Unsupported
                ? UnsupportedRuleEntryId(key)
                : GetRuleEntryId(kind, levelId, guid);
            var definition = new SecurityPolicyEntryDefinition(entryId, SecurityPolicyValueKind.RuleReference, SecurityPolicyUnconstrainedValue.Instance);
            var entry = new SecurityPolicyEntrySnapshot(definition, supported
                ? SecurityPolicyConfiguredValue.Configured(rule)
                : SecurityPolicyConfiguredValue.Unknown, SecurityPolicyEffectiveValue.NotApplicable);
            SecurityPolicyException? error = supported
                ? null
                : PolicyError("ReadLocalRule", entryId, "UnsupportedRuleLayout", "This rule record does not match a verified SRP Registry.pol layout and remains read-only.");
            SecurityPolicyEntryReadStatus status = error is null ? SecurityPolicyEntryReadStatus.Read : SecurityPolicyEntryReadStatus.Unsupported;
            yield return new SecurityPolicyEntryReadOutcome(entryId, status, entry, error);
        }
    }

    private static bool IsSameOrBelow(string candidate, string root) =>
        candidate.Equals(root, StringComparison.OrdinalIgnoreCase) ||
        candidate.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);

    private static bool TryClassifyRuleKey(
        string key,
        out SoftwareRestrictionRuleKind kind,
        out uint levelId,
        out Guid guid,
        out string store,
        out string thumbprint)
    {
        kind = SoftwareRestrictionRuleKind.Unsupported;
        levelId = 0;
        guid = Guid.Empty;
        store = string.Empty;
        thumbprint = string.Empty;
        string prefix = SaferKey + "\\";
        if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            string[] parts = key[prefix.Length..].Split('\\', StringSplitOptions.None);
            if (parts.Length == 3 && uint.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out levelId) &&
                Guid.TryParse(parts[2].Trim('{', '}'), out guid) && guid != Guid.Empty)
            {
                kind = parts[1].Equals("Paths", StringComparison.OrdinalIgnoreCase) ? SoftwareRestrictionRuleKind.Path :
                    parts[1].Equals("Hashes", StringComparison.OrdinalIgnoreCase) ? SoftwareRestrictionRuleKind.Hash :
                    parts[1].Equals("UrlZones", StringComparison.OrdinalIgnoreCase) ? SoftwareRestrictionRuleKind.Zone :
                    SoftwareRestrictionRuleKind.Unsupported;
                return true;
            }

            if (parts.Length >= 2 && (parts[1].Equals("Paths", StringComparison.OrdinalIgnoreCase) ||
                parts[1].Equals("Hashes", StringComparison.OrdinalIgnoreCase) ||
                parts[1].Equals("UrlZones", StringComparison.OrdinalIgnoreCase)))
            {
                kind = SoftwareRestrictionRuleKind.Unsupported;
                return true;
            }

            if (parts.Length >= 2 && parts.Skip(1).Any(part => part.Equals("UnknownRules", StringComparison.OrdinalIgnoreCase)))
            {
                kind = SoftwareRestrictionRuleKind.Unsupported;
                return true;
            }
        }

        foreach ((string storeName, SoftwareRestrictionRuleKind ruleKind) in new[]
        {
            ("TrustedPublisher", SoftwareRestrictionRuleKind.Certificate),
            ("Disallowed", SoftwareRestrictionRuleKind.Certificate),
        })
        {
            string certPrefix = $@"Software\Policies\Microsoft\SystemCertificates\{storeName}\Certificates\";
            if (key.StartsWith(certPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string candidate = key[certPrefix.Length..].Split('\\')[0];
                if (candidate.Length > 0)
                {
                    kind = ruleKind;
                    store = storeName;
                    thumbprint = candidate;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryParseRule(
        SoftwareRestrictionRuleKind kind,
        string key,
        uint level,
        Guid guid,
        string store,
        string thumbprint,
        ImmutableArray<SoftwareRestrictionPolicyRawValue> raw,
        out SoftwareRestrictionPolicyRuleValue? value)
    {
        value = null;
        if (kind == SoftwareRestrictionRuleKind.Certificate)
        {
            SoftwareRestrictionPolicyRawValue? blob = FindRaw(raw, "Blob");
            if (blob is null || blob.Type != (uint)PolValueType.Binary || blob.Data.IsDefaultOrEmpty)
            {
                return false;
            }

            value = new SoftwareRestrictionPolicyRuleValue(kind, key, level, guid, thumbprint,
                itemData: Convert.ToHexString(blob.Data.AsSpan()), certificateStore: store,
                certificateThumbprint: thumbprint, rawValues: raw, canEdit: false);
            return true;
        }

        string description = ReadStringValue(FindRaw(raw, "Description"), out bool descriptionValid) ?? string.Empty;
        if (!descriptionValid)
        {
            return false;
        }

        if (kind == SoftwareRestrictionRuleKind.Path)
        {
            SoftwareRestrictionPolicyRawValue? item = FindRaw(raw, "ItemData");
            string? path = ReadStringValue(item, out bool pathValid);
            if (item is null || !pathValid || item!.Type is not ((uint)PolValueType.String) and not ((uint)PolValueType.ExpandString) ||
                string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            value = new SoftwareRestrictionPolicyRuleValue(kind, key, level, guid, description, path!, item.Type,
                rawValues: raw, canEdit: true);
            return true;
        }

        if (kind == SoftwareRestrictionRuleKind.Hash)
        {
            SoftwareRestrictionPolicyRawValue? item = FindRaw(raw, "ItemData");
            SoftwareRestrictionPolicyRawValue? alg = FindRaw(raw, "HashAlg");
            SoftwareRestrictionPolicyRawValue? size = FindRaw(raw, "ItemSize");
            SoftwareRestrictionPolicyRawValue? friendly = FindRaw(raw, "FriendlyName");
            string? friendlyName = string.Empty;
            bool friendlyValidResult = true;
            if (friendly is not null)
            {
                friendlyName = ReadStringValue(friendly, out friendlyValidResult);
            }

            if (item is null || item.Type != (uint)PolValueType.Binary || item.Data.IsDefaultOrEmpty ||
                alg is null || !TryReadDword(alg, out uint algorithm) ||
                algorithm is not HashAlgorithmMd5 and not HashAlgorithmSha1 ||
                size is null || !TryReadQword(size, out ulong itemSize) || !friendlyValidResult ||
                algorithm == HashAlgorithmMd5 && item.Data.Length != 16 || algorithm == HashAlgorithmSha1 && item.Data.Length != 20)
            {
                return false;
            }

            value = new SoftwareRestrictionPolicyRuleValue(kind, key, level, guid, description,
                Convert.ToHexString(item.Data.AsSpan()), friendlyName: friendlyName ?? string.Empty,
                itemSize: itemSize, hashAlgorithm: algorithm, rawValues: raw, canEdit: true);
            return true;
        }

        if (kind == SoftwareRestrictionRuleKind.Zone)
        {
            SoftwareRestrictionPolicyRawValue? item = FindRaw(raw, "ItemData");
            if (item is null || !TryReadDword(item, out uint zoneId) || zoneId > 4)
            {
                return false;
            }

            value = new SoftwareRestrictionPolicyRuleValue(kind, key, level, guid, description,
                zoneId: zoneId, rawValues: raw, canEdit: true);
            return true;
        }

        return false;
    }

    private static SecurityPolicyEffectiveValue Effective(
        string entryId,
        SoftwareRestrictionPolicyNativeSnapshot native,
        out SecurityPolicyException? error)
    {
        error = null;
        string field = entryId switch
        {
            LevelsEntryId => "Levels",
            DefaultLevelEntryId => "DefaultLevel",
            TransparentEnforcementEntryId => "TransparentEnforcement",
            EvaluateUserScopeEntryId => "EvaluateUserScope",
            ScopeFlagsEntryId => "ScopeFlags",
            DefaultLevelFlagsEntryId => "DefaultLevelFlags",
            AuthenticodeEntryId => "AuthenticodeEnabled",
            _ => string.Empty,
        };
        if (field.Length == 0)
        {
            return entryId == PolicyScopeEntryId || entryId == DesignatedFileTypesEntryId
                ? SecurityPolicyEffectiveValue.NotApplicable
                : SecurityPolicyEffectiveValue.Unknown;
        }

        bool hasValue = field switch
        {
            "Levels" => native.Levels.HasValue,
            "DefaultLevel" => native.DefaultLevel.HasValue,
            "TransparentEnforcement" => native.TransparentEnforcement.HasValue,
            "EvaluateUserScope" => native.EvaluateUserScope.HasValue,
            "ScopeFlags" => native.ScopeFlags.HasValue,
            "DefaultLevelFlags" => native.DefaultLevelFlags.HasValue,
            "AuthenticodeEnabled" => native.AuthenticodeEnabled.HasValue,
            _ => false,
        };
        if (!hasValue)
        {
            if (native.Failures.TryGetValue(field, out SoftwareRestrictionPolicyNativeFailure? failure))
            {
                error = new SecurityPolicyException(SecurityPolicyFamily.SoftwareRestriction, failure.Operation, entryId,
                    failure.Win32ErrorCode is { } code
                        ? new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Win32, code.ToString(CultureInfo.InvariantCulture))
                        : new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, failure.ProviderCode ?? "ReadFailed"),
                    $"The effective Software Restriction Policy read failed ({failure.Win32ErrorCode?.ToString(CultureInfo.InvariantCulture) ?? failure.ProviderCode}).");
                return failure.Win32ErrorCode == ErrorAccessDenied ? SecurityPolicyEffectiveValue.Denied : SecurityPolicyEffectiveValue.Unknown;
            }

            return SecurityPolicyEffectiveValue.Unknown;
        }

        SecurityPolicyValue value = field switch
        {
            "Levels" => new SecurityPolicyStringListValue(native.Levels!.Value.Select(level => $"0x{level:X8}")),
            "DefaultLevel" => LevelValue(native.DefaultLevel!.Value),
            "TransparentEnforcement" => new SecurityPolicyEnumValue(native.TransparentEnforcement!.Value ? "enabled" : "disabled"),
            "EvaluateUserScope" => new SecurityPolicyBooleanValue(native.EvaluateUserScope!.Value),
            "ScopeFlags" => new SecurityPolicyIntegerValue(native.ScopeFlags!.Value),
            "DefaultLevelFlags" => new SecurityPolicyIntegerValue(native.DefaultLevelFlags!.Value),
            "AuthenticodeEnabled" => new SecurityPolicyBooleanValue(native.AuthenticodeEnabled!.Value),
            _ => throw new InvalidOperationException("Unknown SAFER policy field."),
        };
        return SecurityPolicyEffectiveValue.Available(value);
    }

    private SoftwareRestrictionPolicyNativeSnapshot ReadEffective(CancellationToken cancellationToken)
    {
#if BWC_E2E
        if (_effectiveReader is not null)
        {
            try { return _effectiveReader.Read(cancellationToken); }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                return FailedNative("E2EFixtureRead", "EffectiveFixtureReadFailed");
            }
        }
#endif
        return SoftwareRestrictionNativeReader.Read(cancellationToken);
    }

    private SecurityPolicyApplyResult ApplyCore(SecurityPolicyChangeSet changes, CancellationToken cancellationToken)
    {
        if (changes.Family != Family || changes.Target != SecurityPolicyTarget.LocalMachine || changes.Changes.IsDefault ||
            string.IsNullOrWhiteSpace(changes.ExpectedRevision))
        {
            return Refused(changes, null, "InvalidChangeSet", "The software restriction change set is invalid.");
        }

        if (changes.Changes.IsEmpty)
        {
            return Result(changes, SecurityPolicyApplyStatus.NoOp, false);
        }

        SecurityPolicyFamilySnapshot current = ReadSnapshot(cancellationToken);
        if (!string.Equals(changes.ExpectedRevision, current.Revision, StringComparison.Ordinal))
        {
            return new SecurityPolicyApplyResult(Family, changes.Target, SecurityPolicyApplyStatus.StaleRevision, false,
                RefreshedSnapshots: ImmutableArray.Create(current));
        }

        ImmutableArray<SecurityPolicyValidationError> errors = ValidateChanges(changes, current);
        if (!errors.IsEmpty)
        {
            return new SecurityPolicyApplyResult(Family, changes.Target, SecurityPolicyApplyStatus.ValidationRefused, false,
                SecurityPolicyValidationResult.Invalid(errors));
        }

        string expectedLocal = LocalRevision(current);
        if (expectedLocal.Length == 0)
        {
            SecurityPolicyException error = PolicyError("ReadBeforeApply", changes.Changes[0].EntryId,
                "LocalRegistryPolUnavailable", "The local Registry.pol could not be revisioned safely.");
            return new SecurityPolicyApplyResult(Family, changes.Target, SecurityPolicyApplyStatus.PartialFailure, false, Error: error);
        }
        GpoSaveResult saved;
        try
        {
            saved = _store.Save(GpoSide.Machine, session =>
            {
                PolDocument pol = session.Pol;
                if (!string.Equals(HashPol(pol), expectedLocal, StringComparison.Ordinal))
                {
                    throw new SoftwareRestrictionStaleWriteException();
                }

                foreach (SecurityPolicyEntryChange change in changes.Changes)
                {
                    ApplyChange(pol, change, current);
                }
            }, cancellationToken);
        }
        catch (OperationCanceledException error) when (cancellationToken.IsCancellationRequested)
        {
            return CancelledSaveResult(changes, expectedLocal, error);
        }
        catch (SoftwareRestrictionStaleWriteException)
        {
            return new SecurityPolicyApplyResult(Family, changes.Target, SecurityPolicyApplyStatus.StaleRevision, false,
                RefreshedSnapshots: ImmutableArray.Create(ReadSnapshot(cancellationToken)));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            SecurityPolicyException wrapped = Translate(error, "SaveLocalRegistryPol", changes.Changes[0].EntryId);
            bool wroteBeforeFailure = error is GpoStoreException { WrittenFiles.Count: > 0 };
            SecurityPolicyFamilySnapshot afterFailure = ReadSnapshot(CancellationToken.None);
            return new SecurityPolicyApplyResult(Family, changes.Target, StatusFor(wrapped, wroteBeforeFailure), wroteBeforeFailure,
                Error: wrapped, RefreshedSnapshots: ImmutableArray.Create(afterFailure));
        }

        // The readback uses no token so that a cancel after the finished write cannot hide its result.
        SecurityPolicyFamilySnapshot refreshed = ReadSnapshot(CancellationToken.None);
        bool verified = ChangesMatch(changes, refreshed);
        SecurityPolicyApplyStatus status = !saved.Wrote ? SecurityPolicyApplyStatus.NoOp :
            saved.RefreshFailure is not null || !verified ? SecurityPolicyApplyStatus.PartialFailure : SecurityPolicyApplyStatus.Complete;
        SecurityPolicyException? applyError = saved.RefreshFailure is not null
            ? Translate(saved.RefreshFailure, "RefreshLocalPolicy", changes.Changes[0].EntryId)
            : !verified ? PolicyError("ReadbackAfterApply", changes.Changes[0].EntryId, "ReadbackMismatch", "The local Registry.pol readback did not match the requested sparse edit.") : null;
        var operation = new SecurityPolicyApplyOperation("GpoStore.Save.Registry.pol",
            changes.Changes.Select(change => change.EntryId).ToImmutableArray(),
            status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp ? SecurityPolicyOperationStatus.Completed : SecurityPolicyOperationStatus.Failed,
            saved.RefreshFailure is null ? null : new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Win32, saved.RefreshFailure.Win32Error.ToString(CultureInfo.InvariantCulture)));
        return new SecurityPolicyApplyResult(Family, changes.Target, status, saved.Wrote, SecurityPolicyValidationResult.Valid,
            ImmutableArray.Create(operation), ImmutableArray.Create(refreshed), applyError);
    }

    private static ImmutableArray<SecurityPolicyValidationError> ValidateChanges(SecurityPolicyChangeSet changes, SecurityPolicyFamilySnapshot snapshot)
    {
        var errors = ImmutableArray.CreateBuilder<SecurityPolicyValidationError>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (SecurityPolicyEntryChange change in changes.Changes)
        {
            if (!seen.Add(change.EntryId))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.DuplicateEntry, change.EntryId));
                continue;
            }

            if (SettingEntryIds.Contains(change.EntryId, StringComparer.Ordinal))
            {
                if (change is SecurityPolicyRemoveValueChange)
                {
                    if (snapshot.Entries.FirstOrDefault(item => item.EntryId == change.EntryId)?.Entry?.Configured.Status != SecurityPolicyConfiguredValueStatus.Configured)
                    {
                        errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.MissingValue, change.EntryId));
                    }
                }
                else if (!ValidSettingValue(change.EntryId, ((SecurityPolicySetValueChange)change).Value))
                {
                    errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ValueTypeMismatch, change.EntryId));
                }

                continue;
            }

            if (!TryParseRuleEntryId(change.EntryId, out SoftwareRestrictionRuleKind kind, out uint level, out Guid guid) ||
                kind is SoftwareRestrictionRuleKind.Certificate or SoftwareRestrictionRuleKind.Unsupported)
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidEntryId, change.EntryId));
                continue;
            }

            if (change is SecurityPolicyRemoveValueChange)
            {
                SecurityPolicyEntryReadOutcome? existing = snapshot.Entries.FirstOrDefault(item => item.EntryId == change.EntryId);
                if (existing?.Entry?.Configured.Value is not SoftwareRestrictionPolicyRuleValue { CanEdit: true, CanRemove: true })
                {
                    errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, change.EntryId));
                }
            }
            else if (change is SecurityPolicySetValueChange { Value: SoftwareRestrictionPolicyRuleValue rule })
            {
                if (!rule.CanEdit || rule.Kind != kind || rule.LevelId != level || rule.RuleGuid != guid || !ValidRule(rule))
                {
                    errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ConstraintViolation, change.EntryId));
                }
            }
            else
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ValueTypeMismatch, change.EntryId));
            }
        }

        return errors.ToImmutable();
    }

    private static bool ValidSettingValue(string entryId, SecurityPolicyValue value) => entryId switch
    {
        DefaultLevelEntryId => value is SecurityPolicyEnumValue { ValueId: "disallowed" or "normal-user" or "unrestricted" },
        TransparentEnforcementEntryId => value is SecurityPolicyEnumValue { ValueId: "disabled" or "skip-dlls" or "all-files" },
        PolicyScopeEntryId => value is SecurityPolicyEnumValue { ValueId: "all-users" or "skip-administrators" },
        AuthenticodeEntryId => value is SecurityPolicyBooleanValue,
        DesignatedFileTypesEntryId => value is SecurityPolicyStringListValue strings && strings.Values.Length <= 4096 &&
            strings.Values.All(item => item.Length is > 0 and <= 64 && item[0] == '.' && !item.Any(char.IsControl)),
        _ => false,
    };

    private static bool ValidRule(SoftwareRestrictionPolicyRuleValue rule) => rule switch
    {
        { Kind: SoftwareRestrictionRuleKind.Path } => rule.RuleGuid != Guid.Empty && rule.ItemData.Length is > 0 and <= 4096 &&
            rule.Description.Length <= 1024 && !rule.ItemData.Contains('\0') && !rule.Description.Contains('\0') &&
            rule.ItemDataType is (uint)PolValueType.String or (uint)PolValueType.ExpandString,
        { Kind: SoftwareRestrictionRuleKind.Hash } => rule.RuleGuid != Guid.Empty && rule.Description.Length <= 1024 &&
            rule.FriendlyName.Length <= 1024 && rule.ItemSize <= long.MaxValue && IsValidHash(rule.ItemData, rule.HashAlgorithm),
        { Kind: SoftwareRestrictionRuleKind.Zone } => rule.RuleGuid != Guid.Empty && rule.Description.Length <= 1024 && rule.ZoneId is <= 4,
        _ => false,
    };

    private static void ApplyChange(PolDocument pol, SecurityPolicyEntryChange change, SecurityPolicyFamilySnapshot snapshot)
    {
        if (change is SecurityPolicyRemoveValueChange)
        {
            if (SettingEntryIds.Contains(change.EntryId, StringComparer.Ordinal))
            {
                pol.RemoveValue(SaferKey, SettingValueName(change.EntryId));
            }
            else
            {
                SoftwareRestrictionPolicyRuleValue existing = snapshot.Entries.First(item => item.EntryId == change.EntryId)
                    .Entry!.Configured.Value as SoftwareRestrictionPolicyRuleValue
                    ?? throw new InvalidOperationException("The selected SRP rule is no longer parsed as an editable rule.");
                pol.RemoveKey(existing.NativeKey);
            }

            return;
        }

        SecurityPolicyValue value = ((SecurityPolicySetValueChange)change).Value;
        if (SettingEntryIds.Contains(change.EntryId, StringComparer.Ordinal))
        {
            ApplySetting(pol, change.EntryId, value);
        }
        else if (value is SoftwareRestrictionPolicyRuleValue rule)
        {
            ApplyRule(pol, rule);
        }
    }

    private static bool CanRemoveRule(SoftwareRestrictionRuleKind kind, string key, PolDocument pol)
    {
        IReadOnlyList<PolRecord> records = pol.GetRecords(key);
        if (records.Count == 0 || records.Any(record => record.IsInstruction)) return false;
        if (pol.EnumerateRecords().Any(record => record.Key.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase))) return false;
        string[] knownValues = kind switch
        {
            SoftwareRestrictionRuleKind.Path => ["Description", "ItemData", "SaferFlags", "LastModified"],
            SoftwareRestrictionRuleKind.Hash => ["Description", "FriendlyName", "ItemData", "ItemSize", "HashAlg", "SaferFlags", "LastModified"],
            SoftwareRestrictionRuleKind.Zone => ["Description", "ItemData", "SaferFlags", "LastModified"],
            _ => [],
        };
        return knownValues.Length > 0 && records.All(record => knownValues.Contains(record.ValueName, StringComparer.OrdinalIgnoreCase));
    }

    private static void ApplySetting(PolDocument pol, string entryId, SecurityPolicyValue value)
    {
        string name = SettingValueName(entryId);
        switch (entryId)
        {
            case DefaultLevelEntryId when value is SecurityPolicyEnumValue level:
                SetDword(pol, SaferKey, name, level.ValueId switch { "disallowed" => 0u, "normal-user" => 0x20000u, _ => 0x40000u });
                break;
            case TransparentEnforcementEntryId when value is SecurityPolicyEnumValue mode:
                SetDword(pol, SaferKey, name, mode.ValueId switch { "disabled" => 0u, "skip-dlls" => 1u, _ => 2u });
                break;
            case PolicyScopeEntryId when value is SecurityPolicyEnumValue scope:
                SetDword(pol, SaferKey, name, scope.ValueId == "all-users" ? 0u : 1u);
                break;
            case AuthenticodeEntryId when value is SecurityPolicyBooleanValue enabled:
                SetDword(pol, SaferKey, name, enabled.Value ? 1u : 0u);
                break;
            case DesignatedFileTypesEntryId when value is SecurityPolicyStringListValue extensions:
                pol.SetValue(SaferKey, name, PolValueType.MultiString, EncodeMultiString(extensions.Values));
                break;
        }
    }

    private static void ApplyRule(PolDocument pol, SoftwareRestrictionPolicyRuleValue rule)
    {
        string key = string.IsNullOrWhiteSpace(rule.NativeKey)
            ? CreateRuleKey(rule.Kind, rule.LevelId, rule.RuleGuid)
            : rule.NativeKey;
        switch (rule.Kind)
        {
            case SoftwareRestrictionRuleKind.Path:
                pol.SetValue(key, "Description", PolValueType.String, EncodeString(rule.Description));
                pol.SetValue(key, "ItemData", (PolValueType)rule.ItemDataType, EncodeString(rule.ItemData));
                EnsureRuleMetadata(pol, key);
                break;
            case SoftwareRestrictionRuleKind.Hash:
                pol.SetValue(key, "Description", PolValueType.String, EncodeString(rule.Description));
                pol.SetValue(key, "FriendlyName", PolValueType.String, EncodeString(rule.FriendlyName));
                pol.SetValue(key, "ItemData", PolValueType.Binary, Convert.FromHexString(rule.ItemData));
                pol.SetValue(key, "ItemSize", PolValueType.QWord, BitConverter.GetBytes(rule.ItemSize));
                SetDword(pol, key, "HashAlg", rule.HashAlgorithm);
                EnsureRuleMetadata(pol, key);
                break;
            case SoftwareRestrictionRuleKind.Zone:
                pol.SetValue(key, "Description", PolValueType.String, EncodeString(rule.Description));
                SetDword(pol, key, "ItemData", rule.ZoneId!.Value);
                EnsureRuleMetadata(pol, key);
                break;
        }
    }

    private static void EnsureRuleMetadata(PolDocument pol, string key)
    {
        if (pol.GetValue(key, "SaferFlags") is null) SetDword(pol, key, "SaferFlags", 0);
        if (pol.GetValue(key, "LastModified") is null)
        {
            long fileTime = DateTime.UtcNow.ToFileTimeUtc();
            pol.SetValue(key, "LastModified", PolValueType.QWord, BitConverter.GetBytes(fileTime));
        }
    }

    private static bool ChangesMatch(SecurityPolicyChangeSet changes, SecurityPolicyFamilySnapshot snapshot)
    {
        foreach (SecurityPolicyEntryChange change in changes.Changes)
        {
            SecurityPolicyEntryReadOutcome? outcome = snapshot.Entries.FirstOrDefault(item => item.EntryId == change.EntryId);
            if (change is SecurityPolicyRemoveValueChange)
            {
                if (outcome?.Entry?.Configured.Status == SecurityPolicyConfiguredValueStatus.Configured) return false;
            }
            else if (change is SecurityPolicySetValueChange set)
            {
                if (outcome?.Entry?.Configured.Value is not { } actual || !Equivalent(actual, set.Value)) return false;
            }
        }

        return true;
    }

    private static bool Equivalent(SecurityPolicyValue left, SecurityPolicyValue right)
    {
        if (left is SoftwareRestrictionPolicyRuleValue a && right is SoftwareRestrictionPolicyRuleValue b)
        {
            return a.Kind == b.Kind && (string.IsNullOrWhiteSpace(a.NativeKey) || string.IsNullOrWhiteSpace(b.NativeKey) ||
                a.NativeKey.Equals(b.NativeKey, StringComparison.OrdinalIgnoreCase)) &&
                a.LevelId == b.LevelId && a.RuleGuid == b.RuleGuid && a.Description == b.Description &&
                a.ItemData == b.ItemData && a.ItemDataType == b.ItemDataType && a.FriendlyName == b.FriendlyName &&
                a.ItemSize == b.ItemSize && a.HashAlgorithm == b.HashAlgorithm && a.ZoneId == b.ZoneId;
        }

        return Equals(left, right);
    }

    private static string ComputeRevision(byte[] localBytes, bool localReadable, SoftwareRestrictionPolicyNativeSnapshot native)
    {
        var source = new StringBuilder();
        source.Append(localReadable ? '1' : '0').Append('|').Append(Convert.ToHexString(SHA256.HashData(localBytes))).Append('|');
        source.Append(native.Levels is { } levels ? string.Join(',', levels) : "?").Append('|')
            .Append(native.TransparentEnforcement?.ToString() ?? "?").Append('|')
            .Append(native.DefaultLevel?.ToString(CultureInfo.InvariantCulture) ?? "?").Append('|')
            .Append(native.EvaluateUserScope?.ToString() ?? "?").Append('|')
            .Append(native.ScopeFlags?.ToString(CultureInfo.InvariantCulture) ?? "?").Append('|')
            .Append(native.DefaultLevelFlags?.ToString(CultureInfo.InvariantCulture) ?? "?").Append('|')
            .Append(native.AuthenticodeEnabled?.ToString() ?? "?");
        foreach ((string key, SoftwareRestrictionPolicyNativeFailure failure) in native.Failures.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            source.Append('|').Append(key).Append(':').Append(failure.Win32ErrorCode?.ToString(CultureInfo.InvariantCulture) ?? failure.ProviderCode);
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.ToString()))).ToLowerInvariant();
    }

    private string LocalRevision(SecurityPolicyFamilySnapshot current)
    {
        return _localHashesByRevision.TryGetValue(current.Revision, out string? hash) ? hash : string.Empty;
    }

    private static string HashPol(PolDocument pol) => Convert.ToHexString(SHA256.HashData(pol.ToBytes())).ToLowerInvariant();

    private static string SettingValueName(string entryId) => entryId switch
    {
        DefaultLevelEntryId => "DefaultLevel",
        TransparentEnforcementEntryId => "TransparentEnabled",
        PolicyScopeEntryId => "PolicyScope",
        AuthenticodeEntryId => "AuthenticodeEnabled",
        DesignatedFileTypesEntryId => "ExecutableTypes",
        _ => throw new ArgumentOutOfRangeException(nameof(entryId)),
    };

    private static string CreateRuleKey(SoftwareRestrictionRuleKind kind, uint levelId, Guid guid) =>
        $@"{SaferKey}\{levelId.ToString(CultureInfo.InvariantCulture)}\{kind switch
        {
            SoftwareRestrictionRuleKind.Path => "Paths",
            SoftwareRestrictionRuleKind.Hash => "Hashes",
            SoftwareRestrictionRuleKind.Zone => "UrlZones",
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        }}\{{{guid:D}}}";

    private static bool TryParseRuleEntryId(string entryId, out SoftwareRestrictionRuleKind kind, out uint level, out Guid guid)
    {
        kind = default;
        level = 0;
        guid = Guid.Empty;
        string[] parts = entryId.Split('.', StringSplitOptions.None);
        if (parts.Length != 5 || parts[0] != "software-restriction" || parts[1] != "rule" ||
            !uint.TryParse(parts[3], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out level) ||
            !Guid.TryParse(parts[4], out guid))
        {
            return false;
        }

        kind = parts[2] switch
        {
            "path" => SoftwareRestrictionRuleKind.Path,
            "hash" => SoftwareRestrictionRuleKind.Hash,
            "zone" => SoftwareRestrictionRuleKind.Zone,
            _ => SoftwareRestrictionRuleKind.Unsupported,
        };
        return (kind is SoftwareRestrictionRuleKind.Path or SoftwareRestrictionRuleKind.Hash or SoftwareRestrictionRuleKind.Zone) && guid != Guid.Empty;
    }

    private static string RuleToken(SoftwareRestrictionRuleKind kind) => kind switch
    {
        SoftwareRestrictionRuleKind.Path => "path",
        SoftwareRestrictionRuleKind.Hash => "hash",
        SoftwareRestrictionRuleKind.Zone => "zone",
        SoftwareRestrictionRuleKind.Certificate => "certificate",
        _ => "unsupported",
    };

    private static string UnsupportedRuleEntryId(string key) =>
        "software-restriction.rule.unsupported." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToUpperInvariant()))).ToLowerInvariant()[..16];

    private static string ShortRuleId(Guid guid) => guid == Guid.Empty ? "unknown" : guid.ToString("N")[..8];

    private static SecurityPolicyValue LevelValue(uint level) => level switch
    {
        0 => new SecurityPolicyEnumValue("disallowed"),
        0x20000 => new SecurityPolicyEnumValue("normal-user"),
        0x40000 => new SecurityPolicyEnumValue("unrestricted"),
        _ => new SecurityPolicyIntegerValue(level),
    };

    private static bool IsValidHash(string data, uint algorithm)
    {
        if (algorithm is not HashAlgorithmMd5 and not HashAlgorithmSha1 || data.Length % 2 != 0 || data.Length == 0 ||
            data.Any(character => !Uri.IsHexDigit(character)))
        {
            return false;
        }

        return data.Length == (algorithm == HashAlgorithmMd5 ? 32 : 40);
    }

    private static SoftwareRestrictionPolicyRawValue? FindRaw(ImmutableArray<SoftwareRestrictionPolicyRawValue> values, string name) =>
        values.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));

    private static string? ReadStringValue(SoftwareRestrictionPolicyRawValue? value, out bool valid)
    {
        valid = true;
        if (value is null) return null;
        if (value.Type is not ((uint)PolValueType.String) and not ((uint)PolValueType.ExpandString) ||
            value.Data.Length < 2 || (value.Data.Length & 1) != 0)
        {
            valid = false;
            return null;
        }

        string decoded = Encoding.Unicode.GetString(value.Data.AsSpan());
        if (!decoded.EndsWith('\0') || decoded[..^1].Contains('\0'))
        {
            valid = false;
            return null;
        }

        return decoded[..^1];
    }

    private static bool TryReadDword(PolRecord record, out uint value)
    {
        if (record.Type == (uint)PolValueType.DWord) return TryReadDword(record.Data.Span, out value);
        value = 0;
        return false;
    }

    private static bool TryReadDword(SoftwareRestrictionPolicyRawValue record, out uint value)
    {
        if (record.Type == (uint)PolValueType.DWord) return TryReadDword(record.Data.AsSpan(), out value);
        value = 0;
        return false;
    }

    private static bool TryReadDword(ReadOnlySpan<byte> bytes, out uint value)
    {
        if (bytes.Length == sizeof(uint))
        {
            value = BitConverter.ToUInt32(bytes);
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryReadQword(SoftwareRestrictionPolicyRawValue record, out ulong value)
    {
        if (record.Type == (uint)PolValueType.QWord && record.Data.Length == sizeof(ulong))
        {
            value = BitConverter.ToUInt64(record.Data.AsSpan());
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryReadMultiString(PolRecord record, out ImmutableArray<string> values)
    {
        values = ImmutableArray<string>.Empty;
        ReadOnlySpan<byte> data = record.Data.Span;
        if (data.Length < 4 || (data.Length & 1) != 0) return false;
        string decoded = Encoding.Unicode.GetString(data);
        if (!decoded.EndsWith("\0\0", StringComparison.Ordinal)) return false;
        string content = decoded[..^2];
        if (content.Length == 0) return true;
        string[] entries = content.Split('\0');
        if (entries.Any(value => value.Length == 0)) return false;
        values = entries.ToImmutableArray();
        return true;
    }

    private static byte[] EncodeString(string value) => Encoding.Unicode.GetBytes(value + "\0");

    private static byte[] EncodeMultiString(ImmutableArray<string> values) =>
        Encoding.Unicode.GetBytes(values.IsEmpty ? "\0\0" : string.Join('\0', values) + "\0\0");

    private static void SetDword(PolDocument pol, string key, string valueName, uint value) =>
        pol.SetValue(key, valueName, PolValueType.DWord, BitConverter.GetBytes(value));

    private static bool TryParseRuleKey(string key, out string[] parts)
    {
        string prefix = SaferKey + "\\";
        parts = key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? key[prefix.Length..].Split('\\', StringSplitOptions.None)
            : [];
        return parts.Length == 3;
    }

    private static SoftwareRestrictionPolicyNativeSnapshot FailedNative(string operation, string code) => new(
        null, null, null, null, null, null, null,
        ImmutableDictionary<string, SoftwareRestrictionPolicyNativeFailure>.Empty.WithComparers(StringComparer.Ordinal)
            .Add("Levels", new(operation, null, code))
            .Add("TransparentEnforcement", new(operation, null, code))
            .Add("DefaultLevel", new(operation, null, code))
            .Add("EvaluateUserScope", new(operation, null, code))
            .Add("ScopeFlags", new(operation, null, code))
            .Add("DefaultLevelFlags", new(operation, null, code))
            .Add("AuthenticodeEnabled", new(operation, null, code)));

    /// <summary>
    /// A cancel caught after the save began. The store does not report which files it wrote, so the local revision
    /// decides: a changed Registry.pol means the write reached disk and gets the partial-write result of F34.
    /// </summary>
    private SecurityPolicyApplyResult CancelledSaveResult(
        SecurityPolicyChangeSet changes,
        string expectedLocal,
        OperationCanceledException error)
    {
        SecurityPolicyFamilySnapshot afterCancel = ReadSnapshot(CancellationToken.None);
        if (string.Equals(LocalRevision(afterCancel), expectedLocal, StringComparison.Ordinal))
        {
            return Result(changes, SecurityPolicyApplyStatus.Cancelled, false);
        }

        SecurityPolicyException wrapped = Translate(error, "SaveLocalRegistryPol", changes.Changes[0].EntryId);
        return new SecurityPolicyApplyResult(Family, changes.Target, StatusFor(wrapped, true), true,
            Error: wrapped, RefreshedSnapshots: ImmutableArray.Create(afterCancel));
    }

    private static SecurityPolicyException PolicyError(string operation, string? entryId, string code, string message, Exception? inner = null) =>
        new(SecurityPolicyFamily.SoftwareRestriction, operation, entryId,
            new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, code), message, inner);

    private static SecurityPolicyException Translate(Exception error, string operation, string? entryId)
    {
        int nativeCode = error is GpoStoreException storeError ? storeError.Win32Error : error is UnauthorizedAccessException ? ErrorAccessDenied : 0;
        return new SecurityPolicyException(SecurityPolicyFamily.SoftwareRestriction, operation, entryId,
            nativeCode != 0 ? new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Win32, nativeCode.ToString(CultureInfo.InvariantCulture))
                : new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, error.GetType().Name),
            error.Message, error);
    }

    private static SecurityPolicyApplyStatus StatusFor(SecurityPolicyException error, bool wrote) =>
        error.NativeErrorCode?.Code == "5" ? SecurityPolicyApplyStatus.AccessDenied : wrote ? SecurityPolicyApplyStatus.PartialFailure : SecurityPolicyApplyStatus.ValidationRefused;

    private static SecurityPolicyApplyResult Refused(SecurityPolicyChangeSet changes, string? entryId, string code, string message) =>
        new(SecurityPolicyFamily.SoftwareRestriction, changes.Target, SecurityPolicyApplyStatus.ValidationRefused, false,
            SecurityPolicyValidationResult.Invalid(ImmutableArray.Create(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, entryId))),
            Error: PolicyError("Apply", entryId, code, message));

    private static SecurityPolicyApplyResult Result(SecurityPolicyChangeSet changes, SecurityPolicyApplyStatus status, bool wrote) =>
        new(SecurityPolicyFamily.SoftwareRestriction, changes.Target, status, wrote);

    private sealed class SoftwareRestrictionStaleWriteException : Exception { }
}

internal static class SoftwareRestrictionNativeReader
{
    private const uint MachineScope = 1;
    private const int MaximumBufferBytes = 64 * 1024;

    internal static SoftwareRestrictionPolicyNativeSnapshot Read(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            return Failed("SaferGetPolicyInformation", "WindowsRequired");
        }

        var failures = ImmutableDictionary.CreateBuilder<string, SoftwareRestrictionPolicyNativeFailure>(StringComparer.Ordinal);
        NativeValue levels = Query(1, cancellationToken);
        NativeValue transparent = Query(2, cancellationToken);
        NativeValue defaultLevel = Query(3, cancellationToken);
        NativeValue evaluateScope = Query(4, cancellationToken);
        NativeValue scopeFlags = Query(5, cancellationToken);
        NativeValue defaultFlags = Query(6, cancellationToken);
        NativeValue authenticode = Query(7, cancellationToken);
        AddFailure(failures, "Levels", levels);
        AddFailure(failures, "TransparentEnforcement", transparent);
        AddFailure(failures, "DefaultLevel", defaultLevel);
        AddFailure(failures, "EvaluateUserScope", evaluateScope);
        AddFailure(failures, "ScopeFlags", scopeFlags);
        AddFailure(failures, "DefaultLevelFlags", defaultFlags);
        AddFailure(failures, "AuthenticodeEnabled", authenticode);
        return new SoftwareRestrictionPolicyNativeSnapshot(
            levels.Values is { Length: > 0 } list ? list.ToImmutableArray() : null,
            ReadBoolean(transparent),
            ReadDword(defaultLevel),
            ReadBoolean(evaluateScope),
            ReadDword(scopeFlags),
            ReadDword(defaultFlags),
            ReadBoolean(authenticode),
            failures.ToImmutable());
    }

    private static NativeValue Query(uint informationClass, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        nint buffer = Marshal.AllocHGlobal(MaximumBufferBytes);
        try
        {
            if (!SaferGetPolicyInformation(MachineScope, informationClass, MaximumBufferBytes, buffer, out uint returned, 0))
            {
                return new NativeValue(null, Marshal.GetLastWin32Error());
            }

            if (returned is 0 or > MaximumBufferBytes || (returned & 3) != 0)
            {
                return new NativeValue(null, null, "InvalidNativeBuffer");
            }

            byte[] bytes = new byte[checked((int)returned)];
            Marshal.Copy(buffer, bytes, 0, bytes.Length);
            uint[] values = new uint[bytes.Length / sizeof(uint)];
            for (int index = 0; index < values.Length; index++) values[index] = BitConverter.ToUInt32(bytes, index * sizeof(uint));
            if (informationClass != 1 && values.Length != 1)
            {
                return new NativeValue(null, null, "UnexpectedNativeValueCount");
            }

            if (informationClass is 2 or 4 or 7 && values[0] > 1)
            {
                return new NativeValue(null, null, "InvalidNativeBoolean");
            }

            return new NativeValue(values, null);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static bool? ReadBoolean(NativeValue value) => value.Values is { Length: 1 } values ? values[0] != 0 : null;
    private static uint? ReadDword(NativeValue value) => value.Values is { Length: 1 } values ? values[0] : null;

    private static void AddFailure(ImmutableDictionary<string, SoftwareRestrictionPolicyNativeFailure>.Builder failures, string field, NativeValue value)
    {
        if (value.Values is null) failures[field] = new("SaferGetPolicyInformation", value.Win32Error, value.ProviderCode);
    }

    private static SoftwareRestrictionPolicyNativeSnapshot Failed(string operation, string code) => new(
        null, null, null, null, null, null, null,
        ImmutableDictionary<string, SoftwareRestrictionPolicyNativeFailure>.Empty.WithComparers(StringComparer.Ordinal)
            .Add("Levels", new(operation, null, code))
            .Add("TransparentEnforcement", new(operation, null, code))
            .Add("DefaultLevel", new(operation, null, code))
            .Add("EvaluateUserScope", new(operation, null, code))
            .Add("ScopeFlags", new(operation, null, code))
            .Add("DefaultLevelFlags", new(operation, null, code))
            .Add("AuthenticodeEnabled", new(operation, null, code)));

    [DllImport("advapi32.dll", SetLastError = true, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SaferGetPolicyInformation(uint scopeId, uint informationClass, uint bufferSize, nint buffer, out uint returnedBytes, nint reserved);

    private sealed record NativeValue(uint[]? Values, int? Win32Error = null, string? ProviderCode = null);
}
