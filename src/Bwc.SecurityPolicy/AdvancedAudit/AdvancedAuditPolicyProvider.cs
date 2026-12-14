using System.Collections.Immutable;
using System.ComponentModel;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text;
using Bwc.Gpo.AuditPolicies;
using Bwc.Gpo.Store;

namespace Bwc.SecurityPolicy.AdvancedAudit;

/// <summary>Reads and authors local Machine GPO advanced audit subcategory overrides.</summary>
public sealed class AdvancedAuditPolicyProvider : ISecurityPolicyProvider
{
    private readonly AdvancedAuditFamilyProviderCore _core;

#if BWC_E2E
    /// <summary>Creates an observer with no configured-store writer for the E2E flavor.</summary>
    public AdvancedAuditPolicyProvider()
        : this(null, new WindowsAuditPolicyNativeReader())
    {
    }

    /// <summary>Creates a provider bound only to the supplied sandbox policy in the E2E flavor.</summary>
    public AdvancedAuditPolicyProvider(
        SandboxGpoStorePolicy sandboxPolicy,
        GpoStoreOptions? storeOptions = null,
        IAdvancedAuditNativeReaderForE2E? testReader = null)
        : this(
            new AdvancedAuditPolicyStore(sandboxPolicy ?? throw new ArgumentNullException(nameof(sandboxPolicy)), storeOptions),
            new DelegateAuditPolicyNativeReader(new WindowsAuditPolicyNativeReader(), testReader))
    {
    }
#else
    /// <summary>Creates a provider for the local Machine Group Policy authoring store.</summary>
    public AdvancedAuditPolicyProvider()
        : this(new AdvancedAuditPolicyStore(new SystemGpoStorePolicy()), new WindowsAuditPolicyNativeReader())
    {
    }
#endif

    private AdvancedAuditPolicyProvider(AdvancedAuditPolicyStore? store, IAuditPolicyNativeReader nativeReader)
    {
        _core = new AdvancedAuditFamilyProviderCore(SecurityPolicyFamily.AdvancedAudit, store, nativeReader);
    }

    /// <inheritdoc />
    public SecurityPolicyFamily Family => SecurityPolicyFamily.AdvancedAudit;

    /// <summary>Gets the stable provider entry ID for one captured system subcategory GUID.</summary>
    public static string GetEntryId(string subcategoryGuid) => AdvancedAuditFamilyProviderCore.GetSystemEntryId(subcategoryGuid);

    /// <summary>Gets the classic audit policy caption from the captured 60-row catalog.</summary>
    public static string GetDisplayName(string entryId) => AdvancedAuditFamilyProviderCore.GetSystemDisplayName(entryId);

    /// <summary>Gets the captured category grouping for one entry.</summary>
    public static string GetGroupName(string entryId) => AdvancedAuditFamilyProviderCore.GetSystemGroupName(entryId);

    /// <summary>Gets the resource lookup key derived from the captured subcategory GUID.</summary>
    public static string GetDisplayNameResourceKey(string entryId) => AdvancedAuditFamilyProviderCore.GetSystemResourceKey(entryId);

    /// <summary>Returns whether an entry ID belongs to the captured 60-row advanced audit catalog.</summary>
    public static bool IsPolicyEntry(string entryId) => AdvancedAuditFamilyProviderCore.TryGetSystemKey(entryId, out _);

    /// <inheritdoc />
    public Task<SecurityPolicyFamilySnapshot> ReadAsync(SecurityPolicyReadRequest request, CancellationToken cancellationToken) =>
        _core.ReadAsync(request, cancellationToken);

    /// <inheritdoc />
    public Task<SecurityPolicyApplyResult> ApplyAsync(SecurityPolicyChangeSet changes, CancellationToken cancellationToken) =>
        _core.ApplyAsync(changes, cancellationToken);
}

#if BWC_E2E
/// <summary>A managed native policy row used only by the E2E provider seam.</summary>
public sealed record AdvancedAuditNativePolicyEntry(Guid SubcategoryGuid, uint AuditingInformation);

/// <summary>A native error-code carrier used only by the E2E provider seam.</summary>
public sealed class AdvancedAuditNativeWin32Exception : Exception
{
    /// <summary>Creates the test exception with no specific Win32 value.</summary>
    public AdvancedAuditNativeWin32Exception()
        : this(0)
    {
    }

    /// <summary>Creates the test exception with the exact Win32 value.</summary>
    public AdvancedAuditNativeWin32Exception(int nativeErrorCode)
        : base("Injected native audit API error.")
    {
        NativeErrorCode = nativeErrorCode;
    }

    /// <summary>Creates the test exception with a message.</summary>
    public AdvancedAuditNativeWin32Exception(string? message)
        : base(message)
    {
    }

    /// <summary>Creates the test exception with a message and inner exception.</summary>
    public AdvancedAuditNativeWin32Exception(string? message, Exception? innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The exact Win32 value injected into the read seam.</summary>
    public int NativeErrorCode { get; }
}
#endif

internal sealed class AdvancedAuditFamilyProviderCore
{
    private static readonly ImmutableArray<string> SystemEnumValues = ["unchanged", "success", "failure", "success-and-failure", "none"];
    private static readonly ImmutableDictionary<string, string> ClassicCaptionAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["{0CCE9248-69AE-11D9-BED3-505054503030}"] = "Audit PNP Activity",
        ["{0CCE924A-69AE-11D9-BED3-505054503030}"] = "Audit Token Right Adjusted",
        ["{0CCE9246-69AE-11D9-BED3-505054503030}"] = "Audit Central Access Policy Staging",
    }.ToImmutableDictionary(StringComparer.OrdinalIgnoreCase);
    private static readonly byte[] RevisionDomain = Encoding.UTF8.GetBytes("Bwc.SecurityPolicy.AdvancedAuditProvider.v1\0");

    private readonly SecurityPolicyFamily _family;
    private readonly AdvancedAuditPolicyStore? _store;
    private readonly IAuditPolicyNativeReader _nativeReader;

    internal AdvancedAuditFamilyProviderCore(SecurityPolicyFamily family, AdvancedAuditPolicyStore? store, IAuditPolicyNativeReader nativeReader)
    {
        if (family is not (SecurityPolicyFamily.AdvancedAudit or SecurityPolicyFamily.GlobalObjectAccessAudit))
        {
            throw new ArgumentOutOfRangeException(nameof(family));
        }

        _family = family;
        _store = store;
        _nativeReader = nativeReader ?? throw new ArgumentNullException(nameof(nativeReader));
    }

    internal static string GetSystemEntryId(string subcategoryGuid)
    {
        AdvancedAuditSettingKey key = AdvancedAuditSettingKey.System(subcategoryGuid);
        return $"advanced-audit.{Guid.Parse(key.SubcategoryGuid!).ToString("D").ToLowerInvariant()}";
    }

    internal static string GetSystemDisplayName(string entryId)
    {
        if (!TryGetSystemKey(entryId, out AdvancedAuditSettingKey? key))
        {
            throw new KeyNotFoundException($"No captured advanced-audit caption is mapped for entry '{entryId}'.");
        }

        return ClassicCaptionAliases.TryGetValue(key!.SubcategoryGuid!, out string? alias)
            ? alias
            : "Audit " + key.DisplayName;
    }

    internal static string GetSystemGroupName(string entryId) =>
        TryGetSystemKey(entryId, out AdvancedAuditSettingKey? key)
            ? key!.Category
            : throw new KeyNotFoundException($"No captured advanced-audit category is mapped for entry '{entryId}'.");

    internal static string GetSystemResourceKey(string entryId) =>
        TryGetSystemKey(entryId, out AdvancedAuditSettingKey? key)
            ? "AdvancedAudit." + key!.SubcategoryGuid![1..^1].Replace('-', '_')
            : throw new KeyNotFoundException($"No captured advanced-audit resource key is mapped for entry '{entryId}'.");

    internal static bool TryGetSystemKey(string? entryId, out AdvancedAuditSettingKey? key)
    {
        key = null;
        const string prefix = "advanced-audit.";
        if (entryId is null || !entryId.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var guidText = entryId[prefix.Length..];
        if (!Guid.TryParse(guidText, out var guid))
        {
            return false;
        }

        try
        {
            key = AdvancedAuditSettingKey.System(guid.ToString("B"));
            return string.Equals(GetSystemEntryId(key.SubcategoryGuid!), entryId, StringComparison.Ordinal);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    internal Task<SecurityPolicyFamilySnapshot> ReadAsync(SecurityPolicyReadRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateRequest(request);
        return Task.Run(() => ReadState(cancellationToken).Snapshot, cancellationToken);
    }

    internal Task<SecurityPolicyApplyResult> ApplyAsync(SecurityPolicyChangeSet changes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);
        return Task.Run(() => ApplyCore(changes, cancellationToken));
    }

    private SecurityPolicyApplyResult ApplyCore(SecurityPolicyChangeSet changes, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Result(changes, SecurityPolicyApplyStatus.Cancelled, false);
        }

        SecurityPolicyValidationResult validation = ValidateChangeSet(changes);
        if (!validation.IsValid)
        {
            return Result(changes, SecurityPolicyApplyStatus.ValidationRefused, false, validation);
        }

        if (changes.Changes.IsEmpty)
        {
            return Result(changes, SecurityPolicyApplyStatus.NoOp, false);
        }

        if (_store is null)
        {
            SecurityPolicyValidationResult unavailable = SecurityPolicyValidationResult.Invalid(
                changes.Changes.Select(change => new SecurityPolicyValidationError(
                    SecurityPolicyValidationErrorCode.UnsupportedValue,
                    change.EntryId)).ToImmutableArray());
            return Result(changes, SecurityPolicyApplyStatus.ValidationRefused, false, unavailable,
                ProviderError("ApplyAdvancedAuditGpo", null, "E2EWriteDisabled", "The E2E provider has no configured-store writer."));
        }

        ProviderState current;
        try
        {
            current = ReadState(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Result(changes, SecurityPolicyApplyStatus.Cancelled, false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            SecurityPolicyException typed = ToPolicyException("ReadAdvancedAuditBeforeApply", null, error);
            return Result(changes, IsAccessDenied(typed) ? SecurityPolicyApplyStatus.AccessDenied : SecurityPolicyApplyStatus.PartialFailure,
                false, validation, typed);
        }

        if (!string.Equals(changes.ExpectedRevision, current.Snapshot.Revision, StringComparison.Ordinal))
        {
            return Result(changes, SecurityPolicyApplyStatus.StaleRevision, false, validation,
                ProviderError("ApplyAdvancedAuditGpo", null, "StaleRevision", "Configured or effective advanced audit state changed after the snapshot was read."),
                current.Snapshot);
        }

        if (current.StoreSnapshot is null || current.StoreError is not null ||
            current.StoreSnapshot.AuditCsvError is not null || current.StoreSnapshot.GptIniError is not null)
        {
            SecurityPolicyException error = current.StoreError ?? ToPolicyException(
                "ReadAdvancedAuditGpo",
                null,
                current.StoreSnapshot?.AuditCsvError ?? current.StoreSnapshot?.GptIniError ??
                new InvalidDataException("The configured advanced-audit GPO store is unavailable."));
            return Result(changes, IsAccessDenied(error) ? SecurityPolicyApplyStatus.AccessDenied : SecurityPolicyApplyStatus.ValidationRefused,
                false, validation, error, current.Snapshot);
        }

        foreach (SecurityPolicyEntryChange change in changes.Changes)
        {
            SecurityPolicyEntryReadOutcome? outcome = FindOutcome(current.Snapshot, change.EntryId);
            if (outcome?.Entry is null || outcome.Status is SecurityPolicyEntryReadStatus.Failed or SecurityPolicyEntryReadStatus.Unsupported or SecurityPolicyEntryReadStatus.Denied)
            {
                SecurityPolicyValidationResult unreadable = SecurityPolicyValidationResult.Invalid(
                    [new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, change.EntryId)]);
                return Result(changes, SecurityPolicyApplyStatus.ValidationRefused, false, unreadable,
                    outcome?.Error ?? ProviderError("ValidateAdvancedAuditTarget", change.EntryId, "EntryUnreadable", "The selected setting is not safe to edit."),
                    current.Snapshot);
            }
        }

        ImmutableArray<AdvancedAuditChange> storeChanges = changes.Changes.Select(ToStoreChange).ToImmutableArray();
        AdvancedAuditApplyResult storeResult;
        try
        {
            storeResult = _store.Apply(new AdvancedAuditChangeSet(current.StoreSnapshot.Revision, storeChanges), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Result(changes, SecurityPolicyApplyStatus.Cancelled, false, validation,
                ProviderError("ApplyAdvancedAuditGpo", null, "Cancelled", "The GPO save was cancelled before its transaction completed."),
                current.Snapshot);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            SecurityPolicyException typed = ToPolicyException("ApplyAdvancedAuditGpo", null, error);
            return Result(changes, IsAccessDenied(typed) ? SecurityPolicyApplyStatus.AccessDenied : SecurityPolicyApplyStatus.PartialFailure,
                false, validation, typed, current.Snapshot);
        }

        SecurityPolicyApplyStatus status = MapApplyStatus(storeResult.Status);
        SecurityPolicyException? storeError = storeResult.Error is null
            ? null
            : ToPolicyException("ApplyAdvancedAuditGpo", null, storeResult.Error);

        if (storeResult.Status == AdvancedAuditApplyStatus.Stale)
        {
            ProviderState stale = TryReadState(cancellationToken, current);
            return Result(changes, SecurityPolicyApplyStatus.StaleRevision, false, validation, storeError, stale.Snapshot);
        }

        if (status is not (SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp) && !storeResult.Wrote)
        {
            return Result(changes, status, false, validation, storeError, storeResult.Snapshot is null ? current.Snapshot : null);
        }

        try
        {
            ProviderState after = ReadState(cancellationToken);
            SecurityPolicyException? mismatch = VerifyReadback(changes, after.Snapshot);
            if (mismatch is not null)
            {
                return Result(changes, SecurityPolicyApplyStatus.PartialFailure, storeResult.Wrote, validation,
                    CombineErrors(storeError, mismatch), after.Snapshot);
            }

            if (status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp)
            {
                return Result(changes, status, storeResult.Wrote, validation, storeError, after.Snapshot);
            }

            return Result(changes, SecurityPolicyApplyStatus.PartialFailure, storeResult.Wrote, validation, storeError, after.Snapshot);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SecurityPolicyException error = ProviderError("ReadBackAdvancedAuditGpo", null, "ReadbackCancelled", "The GPO save completed but its independent readback was cancelled.");
            return Result(changes, storeResult.Wrote ? SecurityPolicyApplyStatus.PartialFailure : SecurityPolicyApplyStatus.Cancelled,
                storeResult.Wrote, validation, CombineErrors(storeError, error), current.Snapshot);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            SecurityPolicyException typed = ToPolicyException("ReadBackAdvancedAuditGpo", null, error);
            return Result(changes, storeResult.Wrote ? SecurityPolicyApplyStatus.PartialFailure : status,
                storeResult.Wrote, validation, CombineErrors(storeError, typed), current.Snapshot);
        }
    }

    private ProviderState ReadState(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset observedAt = DateTimeOffset.UtcNow;
        AdvancedAuditPolicySnapshot? configured = null;
        SecurityPolicyException? storeError = null;
        if (_store is null)
        {
            storeError = ProviderError("ReadAdvancedAuditGpo", null, "E2EConfiguredStoreDisabled", "This E2E observer has no configured-store reader.");
        }
        else
        {
            try
            {
                configured = _store.Read(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                storeError = ToPolicyException("ReadAdvancedAuditGpo", null, error);
            }
        }

        var systemEffective = new Dictionary<Guid, uint>();
        SecurityPolicyException? systemEffectiveError = null;
        var globalEffective = new Dictionary<AdvancedAuditGlobalSaclKind, string?>();
        var globalEffectiveErrors = new Dictionary<AdvancedAuditGlobalSaclKind, SecurityPolicyException>();
        if (_family == SecurityPolicyFamily.AdvancedAudit)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                Guid[] guids = AdvancedAuditSettingKey.SupportedSystemSettings
                    .Select(key => Guid.Parse(key.SubcategoryGuid!))
                    .ToArray();
                NativeAuditPolicyInformation[] result = _nativeReader.QuerySystemPolicy(guids);
                if (result is null || result.Length != guids.Length)
                {
                    throw new InvalidDataException("The native audit policy result count did not match the requested subcategory count.");
                }

                var requested = guids.ToHashSet();
                foreach (NativeAuditPolicyInformation value in result)
                {
                    if (!requested.Contains(value.SubcategoryGuid) || !systemEffective.TryAdd(value.SubcategoryGuid, value.AuditingInformation))
                    {
                        throw new InvalidDataException("The native audit policy returned an unexpected or duplicate subcategory GUID.");
                    }
                }

                if (systemEffective.Count != requested.Count)
                {
                    throw new InvalidDataException("The native audit policy omitted one or more requested subcategories.");
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                systemEffectiveError = ToPolicyException("AuditQuerySystemPolicy", null, error);
                systemEffective.Clear();
            }
        }
        else
        {
            foreach (AdvancedAuditGlobalSaclKind kind in Enum.GetValues<AdvancedAuditGlobalSaclKind>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    byte[]? acl = _nativeReader.QueryGlobalSacl(kind);
                    globalEffective.Add(kind, ConvertAclToSddl(acl));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    globalEffectiveErrors.Add(kind, ToPolicyException("AuditQueryGlobalSaclW", GetGlobalEntryId(kind), error));
                }
            }
        }

        ImmutableArray<SecurityPolicyEntryReadOutcome> outcomes = _family == SecurityPolicyFamily.AdvancedAudit
            ? AdvancedAuditSettingKey.SupportedSystemSettings
                .Select(key => CreateSystemOutcome(key, configured, storeError, systemEffective, systemEffectiveError))
                .ToImmutableArray()
            : Enum.GetValues<AdvancedAuditGlobalSaclKind>()
                .Select(kind => CreateGlobalOutcome(kind, configured, storeError, globalEffective, globalEffectiveErrors))
                .ToImmutableArray();

        string revision = CreateRevision(configured, storeError, outcomes);
        var snapshot = new SecurityPolicyFamilySnapshot(_family, SecurityPolicyTarget.LocalMachine, revision, observedAt, outcomes);
        return new ProviderState(configured, storeError, snapshot);
    }

    private SecurityPolicyEntryReadOutcome CreateSystemOutcome(
        AdvancedAuditSettingKey key,
        AdvancedAuditPolicySnapshot? configured,
        SecurityPolicyException? storeError,
        IReadOnlyDictionary<Guid, uint> native,
        SecurityPolicyException? nativeError)
    {
        var entryId = GetSystemEntryId(key.SubcategoryGuid!);
        (SecurityPolicyConfiguredValue configuredValue, SecurityPolicyEntryReadStatus? configuredStatus, SecurityPolicyException? configuredError) =
            ReadConfiguredValue(key, entryId, configured, storeError);
        SecurityPolicyEffectiveValue effectiveValue;
        SecurityPolicyEntryReadStatus? effectiveStatus = null;
        SecurityPolicyException? effectiveError = nativeError;
        var guid = Guid.Parse(key.SubcategoryGuid!);
        if (nativeError is not null || !native.TryGetValue(guid, out uint flags))
        {
            effectiveValue = nativeError is not null && IsAccessDenied(nativeError)
                ? SecurityPolicyEffectiveValue.Denied
                : SecurityPolicyEffectiveValue.Unknown;
            effectiveStatus = nativeError is not null && IsAccessDenied(nativeError)
                ? SecurityPolicyEntryReadStatus.Denied
                : SecurityPolicyEntryReadStatus.Failed;
            effectiveError ??= ProviderError("MapAuditQuerySystemPolicy", entryId, "NativeEntryMissing", "The native system audit result omitted this catalog subcategory.");
        }
        else if (!TryMapSystemFlags(flags, out string? nativeValue))
        {
            effectiveValue = SecurityPolicyEffectiveValue.Unknown;
            effectiveError = ProviderError("DecodeAuditQuerySystemPolicy", entryId, "UnknownAuditFlags", "The native audit-policy flags are outside the documented value set.");
            effectiveStatus = SecurityPolicyEntryReadStatus.Unknown;
        }
        else
        {
            effectiveValue = SecurityPolicyEffectiveValue.Available(new SecurityPolicyEnumValue(nativeValue!));
        }

        var definition = new SecurityPolicyEntryDefinition(
            entryId,
            SecurityPolicyValueKind.Enum,
            new SecurityPolicyEnumConstraint(SystemEnumValues));
        var entry = new SecurityPolicyEntrySnapshot(definition, configuredValue, effectiveValue);
        SecurityPolicyException? combined = CombineErrors(configuredError, effectiveError);
        return new SecurityPolicyEntryReadOutcome(entryId, CombineStatus(configuredStatus, effectiveStatus), entry, combined);
    }

    private SecurityPolicyEntryReadOutcome CreateGlobalOutcome(
        AdvancedAuditGlobalSaclKind kind,
        AdvancedAuditPolicySnapshot? configured,
        SecurityPolicyException? storeError,
        IReadOnlyDictionary<AdvancedAuditGlobalSaclKind, string?> native,
        IReadOnlyDictionary<AdvancedAuditGlobalSaclKind, SecurityPolicyException> nativeErrors)
    {
        AdvancedAuditSettingKey key = AdvancedAuditSettingKey.GlobalSacl(kind);
        string entryId = GetGlobalEntryId(kind);
        (SecurityPolicyConfiguredValue configuredValue, SecurityPolicyEntryReadStatus? configuredStatus, SecurityPolicyException? configuredError) =
            ReadConfiguredValue(key, entryId, configured, storeError);
        SecurityPolicyEffectiveValue effectiveValue;
        SecurityPolicyEntryReadStatus? effectiveStatus = null;
        SecurityPolicyException? effectiveError = null;
        if (nativeErrors.TryGetValue(kind, out SecurityPolicyException? nativeError))
        {
            effectiveError = nativeError;
            effectiveValue = IsAccessDenied(nativeError) ? SecurityPolicyEffectiveValue.Denied : SecurityPolicyEffectiveValue.Unknown;
            effectiveStatus = IsAccessDenied(nativeError) ? SecurityPolicyEntryReadStatus.Denied : SecurityPolicyEntryReadStatus.Failed;
        }
        else if (native.TryGetValue(kind, out string? sddl))
        {
            effectiveValue = SecurityPolicyEffectiveValue.Available(new SecurityPolicyStringValue(sddl ?? string.Empty));
        }
        else
        {
            effectiveValue = SecurityPolicyEffectiveValue.Unknown;
            effectiveError = ProviderError("MapAuditQueryGlobalSaclW", entryId, "NativeEntryMissing", "The native global SACL result omitted this resource type.");
            effectiveStatus = SecurityPolicyEntryReadStatus.Failed;
        }

        var definition = new SecurityPolicyEntryDefinition(
            entryId,
            SecurityPolicyValueKind.String,
            new SecurityPolicyStringConstraint(0, 32768));
        var entry = new SecurityPolicyEntrySnapshot(definition, configuredValue, effectiveValue);
        SecurityPolicyException? combined = CombineErrors(configuredError, effectiveError);
        return new SecurityPolicyEntryReadOutcome(entryId, CombineStatus(configuredStatus, effectiveStatus), entry, combined);
    }

    private (SecurityPolicyConfiguredValue Value, SecurityPolicyEntryReadStatus? Status, SecurityPolicyException? Error) ReadConfiguredValue(
        AdvancedAuditSettingKey key,
        string entryId,
        AdvancedAuditPolicySnapshot? snapshot,
        SecurityPolicyException? storeError)
    {
        if (storeError is not null || snapshot is null)
        {
            SecurityPolicyException error = storeError ?? ProviderError("ReadAdvancedAuditGpo", entryId, "ConfiguredStoreUnavailable", "The configured local GPO source is unavailable.");
            return (IsAccessDenied(error) ? SecurityPolicyConfiguredValue.Denied : SecurityPolicyConfiguredValue.Unknown,
                IsAccessDenied(error) ? SecurityPolicyEntryReadStatus.Denied : SecurityPolicyEntryReadStatus.Failed,
                error);
        }

        AdvancedAuditEntry entry = snapshot.Get(key);
        if (entry.ReadStatus is not AdvancedAuditReadStatus.Read)
        {
            SecurityPolicyException error = ToPolicyException(
                "ReadAdvancedAuditGpoEntry",
                entryId,
                entry.Error ?? new InvalidDataException("The configured GPO entry is ambiguous or unsupported."));
            SecurityPolicyEntryReadStatus status = entry.ReadStatus == AdvancedAuditReadStatus.Unsupported
                ? SecurityPolicyEntryReadStatus.Unsupported
                : IsAccessDenied(error) ? SecurityPolicyEntryReadStatus.Denied : SecurityPolicyEntryReadStatus.Failed;
            SecurityPolicyConfiguredValue value = IsAccessDenied(error)
                ? SecurityPolicyConfiguredValue.Denied
                : SecurityPolicyConfiguredValue.Unknown;
            return (value, status, error);
        }

        if (!entry.OverridePresent)
        {
            return (SecurityPolicyConfiguredValue.NotConfigured, null, null);
        }

        if (key.Kind == AdvancedAuditSettingKind.SystemSubcategory && entry.Value is AdvancedAuditSystemValue system)
        {
            return (SecurityPolicyConfiguredValue.Configured(new SecurityPolicyEnumValue(MapConfiguredSystemValue(system.Setting))), null, null);
        }

        if (key.Kind == AdvancedAuditSettingKind.GlobalSacl && entry.Value is AdvancedAuditSddlValue sddl)
        {
            return (SecurityPolicyConfiguredValue.Configured(new SecurityPolicyStringValue(sddl.Sddl)), null, null);
        }

        return (SecurityPolicyConfiguredValue.Unknown, SecurityPolicyEntryReadStatus.Unsupported,
            ProviderError("DecodeAdvancedAuditGpoEntry", entryId, "UnsupportedConfiguredValue", "The configured audit entry has an unexpected typed value."));
    }

    private SecurityPolicyValidationResult ValidateChangeSet(SecurityPolicyChangeSet changes)
    {
        var errors = ImmutableArray.CreateBuilder<SecurityPolicyValidationError>();
        if (changes.Family != _family)
        {
            errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidEntryId));
        }

        if (changes.Target != SecurityPolicyTarget.LocalMachine)
        {
            errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidTarget));
        }

        if (string.IsNullOrWhiteSpace(changes.ExpectedRevision))
        {
            errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidRevision));
        }

        if (changes.Changes.IsDefault)
        {
            errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue));
            return SecurityPolicyValidationResult.Invalid(errors.ToImmutable());
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (SecurityPolicyEntryChange? change in changes.Changes)
        {
            if (change is null)
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.MissingEntry));
                continue;
            }

            if (!TryGetKey(change.EntryId, out AdvancedAuditSettingKey? key))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidEntryId, change.EntryId));
                continue;
            }

            if (!seen.Add(change.EntryId))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.DuplicateEntry, change.EntryId));
                continue;
            }

            if (change is SecurityPolicyRemoveValueChange)
            {
                continue;
            }

            if (key!.Kind == AdvancedAuditSettingKind.SystemSubcategory &&
                change is SecurityPolicySetValueChange { Value: SecurityPolicyEnumValue systemValue } &&
                SystemEnumValues.Contains(systemValue.ValueId, StringComparer.Ordinal))
            {
                continue;
            }

            if (key!.Kind == AdvancedAuditSettingKind.GlobalSacl &&
                change is SecurityPolicySetValueChange { Value: SecurityPolicyStringValue sddlValue } &&
                TryValidateSddl(sddlValue.Value))
            {
                continue;
            }

            errors.Add(new SecurityPolicyValidationError(
                change is SecurityPolicySetValueChange ? SecurityPolicyValidationErrorCode.ValueTypeMismatch : SecurityPolicyValidationErrorCode.UnsupportedValue,
                change.EntryId));
        }

        return errors.Count == 0 ? SecurityPolicyValidationResult.Valid : SecurityPolicyValidationResult.Invalid(errors.ToImmutable());
    }

    private bool TryGetKey(string entryId, out AdvancedAuditSettingKey? key)
    {
        key = null;
        if (_family == SecurityPolicyFamily.AdvancedAudit)
        {
            if (!TryGetSystemKey(entryId, out key)) return false;
            return true;
        }

        key = entryId switch
        {
            "global-object-access-audit.file" => AdvancedAuditSettingKey.FileGlobalSacl,
            "global-object-access-audit.registry" => AdvancedAuditSettingKey.RegistryGlobalSacl,
            _ => null,
        };
        return key is not null;
    }

    private static bool TryValidateSddl(string sddl)
    {
        if (sddl is null)
        {
            return false;
        }

        if (sddl.Length > 32768 || sddl.Any(character => character < 0x20 || character > 0x7E))
        {
            return false;
        }

        try
        {
            if (sddl.Length == 0)
            {
                return true;
            }

            var descriptor = new RawSecurityDescriptor(sddl);
            if (descriptor.Owner is not null || descriptor.Group is not null || descriptor.DiscretionaryAcl is not null || descriptor.SystemAcl is null)
            {
                return false;
            }

            for (var index = 0; index < descriptor.SystemAcl.Count; index++)
            {
                if (descriptor.SystemAcl[index] is not QualifiedAce ace || ace.AceQualifier != AceQualifier.SystemAudit ||
                    (ace.AceFlags & (AceFlags.SuccessfulAccess | AceFlags.FailedAccess)) == 0)
                {
                    return false;
                }
            }

            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static AdvancedAuditChange ToStoreChange(SecurityPolicyEntryChange change)
    {
        if (TryGetSystemKey(change.EntryId, out AdvancedAuditSettingKey? systemKey))
        {
            return change switch
            {
                SecurityPolicySetValueChange { Value: SecurityPolicyEnumValue value } => new AdvancedAuditSetSystemChange(
                    systemKey!,
                    new AdvancedAuditSystemValue(ParseConfiguredSystemValue(value.ValueId))),
                SecurityPolicyRemoveValueChange => new AdvancedAuditRemoveChange(systemKey!),
                _ => throw new InvalidOperationException("Validated advanced audit edit could not be converted to the typed GPO store."),
            };
        }

        AdvancedAuditSettingKey globalKey = change.EntryId switch
        {
            "global-object-access-audit.file" => AdvancedAuditSettingKey.FileGlobalSacl,
            "global-object-access-audit.registry" => AdvancedAuditSettingKey.RegistryGlobalSacl,
            _ => throw new InvalidOperationException("Validated global object-access edit was not found in the fixed catalog."),
        };
        return change switch
        {
            SecurityPolicySetValueChange { Value: SecurityPolicyStringValue value } => new AdvancedAuditSetSaclChange(globalKey, new AdvancedAuditSddlValue(value.Value)),
            SecurityPolicyRemoveValueChange => new AdvancedAuditRemoveChange(globalKey),
            _ => throw new InvalidOperationException("Validated global SACL edit could not be converted to the typed GPO store."),
        };
    }

    private SecurityPolicyException? VerifyReadback(SecurityPolicyChangeSet changes, SecurityPolicyFamilySnapshot snapshot)
    {
        foreach (SecurityPolicyEntryChange change in changes.Changes)
        {
            SecurityPolicyEntryReadOutcome? outcome = FindOutcome(snapshot, change.EntryId);
            bool matches = outcome?.Entry is { } entry && change switch
            {
                SecurityPolicySetValueChange { Value: SecurityPolicyEnumValue expected } =>
                    entry.Configured.Status == SecurityPolicyConfiguredValueStatus.Configured &&
                    entry.Configured.Value is SecurityPolicyEnumValue actual &&
                    string.Equals(expected.ValueId, actual.ValueId, StringComparison.Ordinal),
                SecurityPolicySetValueChange { Value: SecurityPolicyStringValue expected } =>
                    entry.Configured.Status == SecurityPolicyConfiguredValueStatus.Configured &&
                    entry.Configured.Value is SecurityPolicyStringValue actual &&
                    string.Equals(expected.Value, actual.Value, StringComparison.Ordinal),
                SecurityPolicyRemoveValueChange => entry.Configured.Status == SecurityPolicyConfiguredValueStatus.NotConfigured,
                _ => false,
            };
            if (!matches)
            {
                return ProviderError("VerifyAdvancedAuditGpoReadback", change.EntryId, "ReadbackMismatch", "The configured value did not match the requested change after an independent GPO read.");
            }
        }

        return null;
    }

    private static string? ConvertAclToSddl(byte[]? bytes)
    {
        if (bytes is null)
        {
            return string.Empty;
        }

        if (bytes.Length < 8 || bytes.Length > ushort.MaxValue)
        {
            throw new InvalidDataException("The global SACL ACL byte length is outside the Windows ACL bounds.");
        }

        var acl = new RawAcl(bytes, 0);
        if (acl.BinaryLength != bytes.Length)
        {
            throw new InvalidDataException("The global SACL ACL length does not match its encoded header.");
        }

        var descriptor = new RawSecurityDescriptor(ControlFlags.SystemAclPresent, null, null, acl, null);
        return descriptor.GetSddlForm(AccessControlSections.Audit);
    }

    private string CreateRevision(
        AdvancedAuditPolicySnapshot? configured,
        SecurityPolicyException? storeError,
        ImmutableArray<SecurityPolicyEntryReadOutcome> entries)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(RevisionDomain);
        hash.AppendData(Encoding.UTF8.GetBytes(_family.GetStableId()));
        hash.AppendData([0]);
        hash.AppendData(Encoding.UTF8.GetBytes(configured?.Revision ?? "no-store"));
        hash.AppendData([0]);
        AppendError(hash, storeError);
        foreach (SecurityPolicyEntryReadOutcome outcome in entries)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(outcome.EntryId));
            hash.AppendData([0]);
            hash.AppendData(Encoding.UTF8.GetBytes(outcome.Status.ToString()));
            hash.AppendData([0]);
            AppendValue(hash, outcome.Entry?.Configured.Status.ToString(), outcome.Entry?.Configured.Value);
            AppendValue(hash, outcome.Entry?.Effective.Availability.ToString(), outcome.Entry?.Effective.Value);
            AppendError(hash, outcome.Error);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void AppendError(IncrementalHash hash, SecurityPolicyException? error)
    {
        hash.AppendData(Encoding.UTF8.GetBytes(error?.NativeErrorCode?.Kind.ToString() ?? string.Empty));
        hash.AppendData([0]);
        hash.AppendData(Encoding.UTF8.GetBytes(error?.NativeErrorCode?.Code ?? string.Empty));
        hash.AppendData([0]);
    }

    private static void AppendValue(IncrementalHash hash, string? status, SecurityPolicyValue? value)
    {
        hash.AppendData(Encoding.UTF8.GetBytes(status ?? string.Empty));
        hash.AppendData([0]);
        hash.AppendData(Encoding.UTF8.GetBytes(value switch
        {
            SecurityPolicyEnumValue enumValue => enumValue.ValueId,
            SecurityPolicyStringValue stringValue => stringValue.Value,
            SecurityPolicyIntegerValue integerValue => integerValue.Value.ToString(CultureInfo.InvariantCulture),
            SecurityPolicyBooleanValue booleanValue => booleanValue.Value ? "true" : "false",
            _ => string.Empty,
        }));
        hash.AppendData([0]);
    }

    private static string MapConfiguredSystemValue(AdvancedAuditSystemSetting value) => value switch
    {
        AdvancedAuditSystemSetting.Unchanged => "unchanged",
        AdvancedAuditSystemSetting.Success => "success",
        AdvancedAuditSystemSetting.Failure => "failure",
        AdvancedAuditSystemSetting.SuccessAndFailure => "success-and-failure",
        AdvancedAuditSystemSetting.None => "none",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    private static AdvancedAuditSystemSetting ParseConfiguredSystemValue(string valueId) => valueId switch
    {
        "unchanged" => AdvancedAuditSystemSetting.Unchanged,
        "success" => AdvancedAuditSystemSetting.Success,
        "failure" => AdvancedAuditSystemSetting.Failure,
        "success-and-failure" => AdvancedAuditSystemSetting.SuccessAndFailure,
        "none" => AdvancedAuditSystemSetting.None,
        _ => throw new ArgumentOutOfRangeException(nameof(valueId)),
    };

    private static bool TryMapSystemFlags(uint flags, out string? value) => flags switch
    {
        0 => Set("unchanged", out value),
        1 => Set("success", out value),
        2 => Set("failure", out value),
        3 => Set("success-and-failure", out value),
        4 => Set("none", out value),
        _ => Set(null, out value),
    };

    private static bool Set(string? candidate, out string? value)
    {
        value = candidate;
        return candidate is not null;
    }

    private static string GetGlobalEntryId(AdvancedAuditGlobalSaclKind kind) => kind switch
    {
        AdvancedAuditGlobalSaclKind.File => "global-object-access-audit.file",
        AdvancedAuditGlobalSaclKind.Registry => "global-object-access-audit.registry",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private void ValidateRequest(SecurityPolicyReadRequest request)
    {
        if (request.Family != _family)
        {
            throw ProviderError("ValidateReadRequest", null, "FamilyMismatch", "The read request family does not match this provider.");
        }

        if (request.Target != SecurityPolicyTarget.LocalMachine)
        {
            throw ProviderError("ValidateReadRequest", null, "TargetNotSupported", "Only the local machine target is supported.");
        }
    }

    private static SecurityPolicyApplyStatus MapApplyStatus(AdvancedAuditApplyStatus status) => status switch
    {
        AdvancedAuditApplyStatus.Applied => SecurityPolicyApplyStatus.Complete,
        AdvancedAuditApplyStatus.NoOp => SecurityPolicyApplyStatus.NoOp,
        AdvancedAuditApplyStatus.ValidationRefused => SecurityPolicyApplyStatus.ValidationRefused,
        AdvancedAuditApplyStatus.Stale => SecurityPolicyApplyStatus.StaleRevision,
        AdvancedAuditApplyStatus.Cancelled => SecurityPolicyApplyStatus.Cancelled,
        AdvancedAuditApplyStatus.AccessDenied => SecurityPolicyApplyStatus.AccessDenied,
        AdvancedAuditApplyStatus.RolledBack or AdvancedAuditApplyStatus.PartialFailure or AdvancedAuditApplyStatus.Failed => SecurityPolicyApplyStatus.PartialFailure,
        _ => SecurityPolicyApplyStatus.PartialFailure,
    };

    private static SecurityPolicyEntryReadStatus CombineStatus(
        SecurityPolicyEntryReadStatus? configured,
        SecurityPolicyEntryReadStatus? effective)
    {
        if (configured == SecurityPolicyEntryReadStatus.Denied || effective == SecurityPolicyEntryReadStatus.Denied)
        {
            return SecurityPolicyEntryReadStatus.Denied;
        }

        if (configured is SecurityPolicyEntryReadStatus.Failed or SecurityPolicyEntryReadStatus.Unsupported ||
            effective is SecurityPolicyEntryReadStatus.Failed or SecurityPolicyEntryReadStatus.Unsupported)
        {
            return SecurityPolicyEntryReadStatus.Failed;
        }

        if (configured == SecurityPolicyEntryReadStatus.Unknown || effective == SecurityPolicyEntryReadStatus.Unknown)
        {
            return SecurityPolicyEntryReadStatus.Unknown;
        }

        return SecurityPolicyEntryReadStatus.Read;
    }

    private static SecurityPolicyException? CombineErrors(SecurityPolicyException? first, SecurityPolicyException? second)
    {
        if (first is null) return second;
        if (second is null) return first;
        SecurityPolicyException primary = IsAccessDenied(first) ? first : IsAccessDenied(second) ? second : first;
        var family = primary.Family;
        return new SecurityPolicyException(
            family,
            "ReadAdvancedAuditSources",
            primary.EntryId ?? first.EntryId ?? second.EntryId,
            primary.NativeErrorCode ?? first.NativeErrorCode ?? second.NativeErrorCode,
            "The configured and effective audit sources returned separate outcomes.",
            new AggregateException(first, second));
    }

    private static bool IsAccessDenied(SecurityPolicyException error) =>
        error.NativeErrorCode is { Kind: SecurityPolicyNativeErrorKind.Win32, Code: var code } && code is ("5" or "1314");

    private SecurityPolicyException ToPolicyException(string operation, string? entryId, Exception error)
    {
        if (error is SecurityPolicyException policyError)
        {
            return new SecurityPolicyException(_family, policyError.Operation, entryId ?? policyError.EntryId,
                policyError.NativeErrorCode, policyError.Message, policyError.InnerException ?? policyError);
        }

        (SecurityPolicyNativeErrorKind kind, string code) = error switch
        {
#if BWC_E2E
            AdvancedAuditNativeWin32Exception nativeError =>
                (SecurityPolicyNativeErrorKind.Win32, nativeError.NativeErrorCode.ToString(CultureInfo.InvariantCulture)),
#endif
            Win32Exception nativeError when nativeError.NativeErrorCode is > 0 =>
                (SecurityPolicyNativeErrorKind.Win32, nativeError.NativeErrorCode.ToString(CultureInfo.InvariantCulture)),
            GpoStoreException { Win32Error: not 0 } storeError =>
                (SecurityPolicyNativeErrorKind.Win32, storeError.Win32Error.ToString(CultureInfo.InvariantCulture)),
            UnauthorizedAccessException => (SecurityPolicyNativeErrorKind.Win32, "5"),
            GpoStoreException storeError => (SecurityPolicyNativeErrorKind.Provider, storeError.Reason.ToString()),
            _ => (SecurityPolicyNativeErrorKind.HResult, error.HResult.ToString("X8", CultureInfo.InvariantCulture)),
        };

        return new SecurityPolicyException(_family, operation, entryId,
            new SecurityPolicyNativeErrorCode(kind, code), $"{operation} failed.", error);
    }

    private SecurityPolicyException ProviderError(string operation, string? entryId, string code, string message, Exception? inner = null) =>
        new(_family, operation, entryId, new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, code), message, inner);

    private static SecurityPolicyEntryReadOutcome? FindOutcome(SecurityPolicyFamilySnapshot snapshot, string entryId) =>
        snapshot.Entries.FirstOrDefault(outcome => string.Equals(outcome.EntryId, entryId, StringComparison.Ordinal));

    private static SecurityPolicyApplyResult Result(
        SecurityPolicyChangeSet changes,
        SecurityPolicyApplyStatus status,
        bool wrote,
        SecurityPolicyValidationResult? validation = null,
        SecurityPolicyException? error = null,
        SecurityPolicyFamilySnapshot? snapshot = null)
    {
        SecurityPolicyOperationStatus operationStatus = status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp
            ? SecurityPolicyOperationStatus.Completed
            : status is SecurityPolicyApplyStatus.ValidationRefused or SecurityPolicyApplyStatus.StaleRevision or SecurityPolicyApplyStatus.Cancelled or SecurityPolicyApplyStatus.AccessDenied
                ? SecurityPolicyOperationStatus.NotStarted
                : SecurityPolicyOperationStatus.Failed;
        var operations = changes.Changes.IsDefaultOrEmpty
            ? ImmutableArray<SecurityPolicyApplyOperation>.Empty
            : ImmutableArray.Create(new SecurityPolicyApplyOperation(
                "WriteLocalAdvancedAuditGpo",
                changes.Changes.Select(change => change.EntryId).ToImmutableArray(),
                operationStatus,
                error?.NativeErrorCode));
        return new SecurityPolicyApplyResult(
            changes.Family,
            changes.Target,
            status,
            wrote,
            validation,
            operations,
            snapshot is null ? ImmutableArray<SecurityPolicyFamilySnapshot>.Empty : ImmutableArray.Create(snapshot),
            error);
    }

    private ProviderState TryReadState(CancellationToken cancellationToken, ProviderState fallback)
    {
        try { return ReadState(cancellationToken); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            SecurityPolicyException typed = ToPolicyException("RefreshAdvancedAuditSnapshot", null, error);
            return fallback with { Snapshot = CreateFailedSnapshot(typed) };
        }
    }

    private SecurityPolicyFamilySnapshot CreateFailedSnapshot(SecurityPolicyException error)
    {
        var status = IsAccessDenied(error) ? SecurityPolicyEntryReadStatus.Denied : SecurityPolicyEntryReadStatus.Failed;
        ImmutableArray<SecurityPolicyEntryReadOutcome> outcomes = GetKeys()
            .Select(key => new SecurityPolicyEntryReadOutcome(GetEntryId(key), status, Error: error))
            .ToImmutableArray();
        string revision = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(error.Operation + error.NativeErrorCode?.Code)));
        return new SecurityPolicyFamilySnapshot(_family, SecurityPolicyTarget.LocalMachine, revision, DateTimeOffset.UtcNow, outcomes);
    }

    private ImmutableArray<AdvancedAuditSettingKey> GetKeys() => _family == SecurityPolicyFamily.AdvancedAudit
        ? AdvancedAuditSettingKey.SupportedSystemSettings
        : [AdvancedAuditSettingKey.FileGlobalSacl, AdvancedAuditSettingKey.RegistryGlobalSacl];

    private static string GetEntryId(AdvancedAuditSettingKey key) => key.Kind == AdvancedAuditSettingKind.SystemSubcategory
        ? GetSystemEntryId(key.SubcategoryGuid!)
        : GetGlobalEntryId(key.EntryId.Equals("FileGlobalSacl", StringComparison.Ordinal) ? AdvancedAuditGlobalSaclKind.File : AdvancedAuditGlobalSaclKind.Registry);

    private sealed record ProviderState(
        AdvancedAuditPolicySnapshot? StoreSnapshot,
        SecurityPolicyException? StoreError,
        SecurityPolicyFamilySnapshot Snapshot);
}
