using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using Bwc.Gpo.SecurityTemplates;
using Bwc.Gpo.Store;
using Microsoft.Win32;

namespace Bwc.SecurityPolicy.AccountPolicies;

/// <summary>Reads effective account policy from the local SAM and edits local authoring overrides.</summary>
public sealed class AccountPolicyProvider : ISecurityPolicyProvider
{
    private const uint PasswordInformationLevel = 0;
    private const uint LockoutInformationLevel = 3;
    private const uint TimeQForever = uint.MaxValue;
    private const string MinimumPasswordLengthAuditRegistryName =
        @"MACHINE\System\CurrentControlSet\Control\SAM\MinimumPasswordLengthAudit";
    private const string RelaxMinimumPasswordLengthLimitsRegistryName =
        @"MACHINE\System\CurrentControlSet\Control\SAM\RelaxMinimumPasswordLengthLimits";

    private static readonly ImmutableArray<AccountSetting> Settings =
    [
        new(
            "password.enforce-history",
            SecurityTemplateSettingKey.SystemAccess("PasswordHistorySize"),
            SecurityPolicyFamily.AccountPassword,
            AccountSettingKind.Integer,
            0,
            24),
        new(
            "password.maximum-age",
            SecurityTemplateSettingKey.SystemAccess("MaximumPasswordAge"),
            SecurityPolicyFamily.AccountPassword,
            AccountSettingKind.DurationDays,
            1,
            999),
        new(
            "password.minimum-age",
            SecurityTemplateSettingKey.SystemAccess("MinimumPasswordAge"),
            SecurityPolicyFamily.AccountPassword,
            AccountSettingKind.DurationDays,
            0,
            998),
        new(
            "password.minimum-length",
            SecurityTemplateSettingKey.SystemAccess("MinimumPasswordLength"),
            SecurityPolicyFamily.AccountPassword,
            AccountSettingKind.Integer,
            0,
            128),
        new(
            "password.minimum-length-audit",
            SecurityTemplateSettingKey.RegistryValue(MinimumPasswordLengthAuditRegistryName),
            SecurityPolicyFamily.AccountPassword,
            AccountSettingKind.Integer,
            1,
            128),
        new(
            "password.complexity",
            SecurityTemplateSettingKey.SystemAccess("PasswordComplexity"),
            SecurityPolicyFamily.AccountPassword,
            AccountSettingKind.SystemBoolean,
            null,
            null),
        new(
            "password.relax-minimum-length-limits",
            SecurityTemplateSettingKey.RegistryValue(RelaxMinimumPasswordLengthLimitsRegistryName),
            SecurityPolicyFamily.AccountPassword,
            AccountSettingKind.RegistryBoolean,
            null,
            null),
        new(
            "password.reversible-encryption",
            SecurityTemplateSettingKey.SystemAccess("ClearTextPassword"),
            SecurityPolicyFamily.AccountPassword,
            AccountSettingKind.SystemBoolean,
            null,
            null),
        new(
            "lockout.duration",
            SecurityTemplateSettingKey.SystemAccess("LockoutDuration"),
            SecurityPolicyFamily.AccountLockout,
            AccountSettingKind.DurationMinutes,
            1,
            99999),
        new(
            "lockout.threshold",
            SecurityTemplateSettingKey.SystemAccess("LockoutBadCount"),
            SecurityPolicyFamily.AccountLockout,
            AccountSettingKind.Integer,
            0,
            999),
        new(
            "lockout.allow-administrator-lockout",
            SecurityTemplateSettingKey.SystemAccess("AllowAdministratorLockout"),
            SecurityPolicyFamily.AccountLockout,
            AccountSettingKind.SystemBoolean,
            null,
            null),
        new(
            "lockout.reset-counter-after",
            SecurityTemplateSettingKey.SystemAccess("ResetLockoutCount"),
            SecurityPolicyFamily.AccountLockout,
            AccountSettingKind.DurationMinutes,
            1,
            99999),
    ];

    private readonly SecurityTemplateStore? _templateStore;

#if BWC_E2E
    /// <summary>Creates a read-only provider. This constructor has no write policy in E2E builds.</summary>
    public AccountPolicyProvider(SecurityPolicyFamily family)
        : this(family, templateStore: null)
    {
    }

    /// <summary>Creates a provider whose writes are confined to the validated E2E sandbox.</summary>
    public AccountPolicyProvider(SecurityPolicyFamily family, SandboxGpoStorePolicy sandboxPolicy)
        : this(family, new SecurityTemplateStore(sandboxPolicy ?? throw new ArgumentNullException(nameof(sandboxPolicy))))
    {
    }
#else
    /// <summary>Creates a provider for this machine's local Group Policy store.</summary>
    public AccountPolicyProvider(SecurityPolicyFamily family)
        : this(family, new SecurityTemplateStore(new SystemGpoStorePolicy()))
    {
    }
#endif

    private AccountPolicyProvider(SecurityPolicyFamily family, SecurityTemplateStore? templateStore)
    {
        if (family is not (SecurityPolicyFamily.AccountPassword or SecurityPolicyFamily.AccountLockout))
        {
            throw new ArgumentOutOfRangeException(
                nameof(family),
                family,
                "The account policy provider supports only password and lockout policy families.");
        }

        Family = family;
        _templateStore = templateStore;
    }

    /// <inheritdoc />
    public SecurityPolicyFamily Family { get; }

    /// <summary>Gets whether the exact account setting supports an explicit indefinite duration.</summary>
    public static bool AllowsIndefiniteDuration(SecurityPolicyFamily family, string entryId) => family switch
    {
        SecurityPolicyFamily.AccountPassword => string.Equals(entryId, "password.maximum-age", StringComparison.Ordinal),
        SecurityPolicyFamily.AccountLockout => string.Equals(entryId, "lockout.duration", StringComparison.Ordinal),
        _ => false,
    };

    /// <summary>Gets the captured classic Control Panel caption for an account-policy entry.</summary>
    public static string GetDisplayName(string entryId) => entryId switch
    {
        "password.enforce-history" => "Enforce password history",
        "password.maximum-age" => "Maximum password age",
        "password.minimum-age" => "Minimum password age",
        "password.minimum-length" => "Minimum password length",
        "password.minimum-length-audit" => "Minimum password length audit",
        "password.complexity" => "Password must meet complexity requirements",
        "password.relax-minimum-length-limits" => "Relax minimum password length limits",
        "password.reversible-encryption" => "Store passwords using reversible encryption",
        "lockout.duration" => "Account lockout duration",
        "lockout.threshold" => "Account lockout threshold",
        "lockout.allow-administrator-lockout" => "Allow Administrator account lockout",
        "lockout.reset-counter-after" => "Reset account lockout counter after",
        _ => throw new KeyNotFoundException($"No captured account policy caption is mapped for entry '{entryId}'.")
    };

    /// <inheritdoc />
    public Task<SecurityPolicyFamilySnapshot> ReadAsync(
        SecurityPolicyReadRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(() => ReadState(request, cancellationToken).Snapshot, cancellationToken);
    }

    /// <inheritdoc />
    public Task<SecurityPolicyApplyResult> ApplyAsync(
        SecurityPolicyChangeSet changes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);
        return Task.Run(() => ApplyCore(changes, cancellationToken));
    }

    private ProviderState ReadState(SecurityPolicyReadRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Family != Family)
        {
            throw ProviderFailure("ValidateRequest", "FamilyMismatch", null, "The read request family does not match this provider.");
        }

        if (request.Target != SecurityPolicyTarget.LocalMachine)
        {
            throw ProviderFailure("ValidateRequest", "TargetNotSupported", null, "The account policy provider supports only the local machine.");
        }

        SecurityTemplateSnapshot? template = null;
        SecurityPolicyException? templateError = null;
        if (_templateStore is not null)
        {
            try
            {
                template = _templateStore.Read(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                templateError = WrapStoreError("SecurityTemplateStore.Read", null, error);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        ImmutableArray<uint>? nativeValues = null;
        SecurityPolicyException? nativeError = null;
        uint? passwordProperties = null;
        SecurityPolicyException? passwordPropertiesError = null;
        var administratorLockoutCapability = Family == SecurityPolicyFamily.AccountLockout
            ? ReadAdministratorLockoutCapability()
            : new AdministratorLockoutCapabilityRead(
                AdministratorLockoutCapability.NotApplicable,
                "not-applicable",
                null);
        SecurityPolicyException? roleError = null;
        try
        {
            EnsureLocalMachineIsNotDomainController();
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SecurityPolicyException error)
        {
            roleError = error;
        }

        if (roleError is null)
        {
            try
            {
                nativeValues = Family == SecurityPolicyFamily.AccountPassword
                    ? ReadModals(PasswordInformationLevel, "NetUserModalsGet(level 0)", fieldCount: 5)
                    : ReadModals(LockoutInformationLevel, "NetUserModalsGet(level 3)", fieldCount: 3);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (SecurityPolicyException error)
            {
                nativeError = error;
            }
            catch (DllNotFoundException error)
            {
                nativeError = ProviderFailure("NetUserModalsGet", "Netapi32Unavailable", null, error.Message, error);
            }
            catch (EntryPointNotFoundException error)
            {
                nativeError = ProviderFailure("NetUserModalsGet", "EntryPointUnavailable", null, error.Message, error);
            }

            if (Family == SecurityPolicyFamily.AccountPassword ||
                administratorLockoutCapability.Capability == AdministratorLockoutCapability.Supported)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    passwordProperties = LocalSamPasswordPolicyReader.ReadPasswordProperties(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (SecurityPolicyException error)
                {
                    passwordPropertiesError = error;
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    passwordPropertiesError = ProviderFailure(
                        "ReadLocalSamPasswordPolicy",
                        error.GetType().Name,
                        null,
                        "The local SAM password-policy query failed.",
                        error);
                }
            }
        }
        else
        {
            nativeError = roleError;
            if (Family == SecurityPolicyFamily.AccountPassword ||
                administratorLockoutCapability.Capability == AdministratorLockoutCapability.Supported)
            {
                passwordPropertiesError = roleError;
            }

            if (Family == SecurityPolicyFamily.AccountLockout && administratorLockoutCapability.Error is null)
            {
                administratorLockoutCapability = administratorLockoutCapability with { Error = roleError };
            }
        }

        var observedAt = DateTimeOffset.UtcNow;
        var state = new ProviderState(
            template,
            templateError,
            nativeValues,
            nativeError,
            passwordProperties,
            passwordPropertiesError,
            administratorLockoutCapability,
            observedAt);
        return state with { Snapshot = CreateSnapshot(state) };
    }

    private SecurityPolicyFamilySnapshot CreateSnapshot(ProviderState state)
    {
        var entries = ImmutableArray.CreateBuilder<SecurityPolicyEntryReadOutcome>();
        foreach (var setting in Settings.Where(setting => setting.Family == Family))
        {
            entries.Add(CreateEntryOutcome(setting, state));
        }

        return new SecurityPolicyFamilySnapshot(
            Family,
            SecurityPolicyTarget.LocalMachine,
            CreateRevision(state),
            state.ObservedAt,
            entries.ToImmutable());
    }

    private SecurityPolicyEntryReadOutcome CreateEntryOutcome(AccountSetting setting, ProviderState state)
    {
        var (configured, configuredError, configuredFailed) = ReadConfigured(setting, state);
        var isAdministratorLockoutSetting = setting.Id == "lockout.allow-administrator-lockout";
        var effectiveValue = GetEffectiveValue(
            setting,
            state.NativeValues,
            state.PasswordProperties,
            state.AdministratorLockoutCapability.Capability == AdministratorLockoutCapability.Supported);
        var effectiveSupported = IsEffectiveSupported(setting.Id, state);
        SecurityPolicyException? sourceError = IsSamPasswordPropertyFlag(setting.Id) ||
            isAdministratorLockoutSetting && state.AdministratorLockoutCapability.Capability == AdministratorLockoutCapability.Supported
                ? state.PasswordPropertiesError
                : isAdministratorLockoutSetting
                    ? state.AdministratorLockoutCapability.Error
                    : state.NativeError;
        var effectiveError = effectiveSupported || isAdministratorLockoutSetting
            ? WithEntryId(sourceError, setting.Id)
            : null;

        var availability = effectiveValue is not null
            ? SecurityPolicyEffectiveValue.Available(effectiveValue)
            : effectiveError is not null && IsAccessDenied(effectiveError)
                ? SecurityPolicyEffectiveValue.Denied
                : SecurityPolicyEffectiveValue.Unknown;
        var definition = new SecurityPolicyEntryDefinition(
            setting.Id,
            ToValueKind(setting.Kind),
            GetConstraint(setting, state.Template));
        var entry = new SecurityPolicyEntrySnapshot(definition, configured, availability);
        var error = CombineReadErrors(setting.Id, configuredError, effectiveError);
        var failed = configuredFailed || effectiveError is not null;
        var status = failed
            ? SecurityPolicyEntryReadStatus.Failed
            : isAdministratorLockoutSetting && state.AdministratorLockoutCapability.Capability == AdministratorLockoutCapability.Unsupported
                ? SecurityPolicyEntryReadStatus.Unsupported
                : isAdministratorLockoutSetting && state.AdministratorLockoutCapability.Capability == AdministratorLockoutCapability.Unknown
                    ? SecurityPolicyEntryReadStatus.Unknown
                    : state.Template is null && effectiveValue is null
                        ? SecurityPolicyEntryReadStatus.Unknown
                        : SecurityPolicyEntryReadStatus.Read;

        return new SecurityPolicyEntryReadOutcome(setting.Id, status, entry, error);
    }

    private (SecurityPolicyConfiguredValue Value, SecurityPolicyException? Error, bool Failed) ReadConfigured(
        AccountSetting setting,
        ProviderState state)
    {
        if (_templateStore is null)
        {
            return (SecurityPolicyConfiguredValue.Unknown, null, false);
        }

        if (state.Template is null)
        {
            return (
                IsAccessDenied(state.TemplateError) ? SecurityPolicyConfiguredValue.Denied : SecurityPolicyConfiguredValue.Unknown,
                WithEntryId(state.TemplateError, setting.Id),
                state.TemplateError is not null);
        }

        SecurityTemplateEntry templateEntry;
        try
        {
            templateEntry = state.Template.Get(setting.Key);
        }
        catch (Exception error)
        {
            return (
                SecurityPolicyConfiguredValue.Unknown,
                WrapStoreError("SecurityTemplateStore.Get", setting.Id, error),
                true);
        }

        if (templateEntry.ReadStatus == SecurityTemplateReadStatus.Unsupported)
        {
            return (
                SecurityPolicyConfiguredValue.Unknown,
                ProviderFailure(
                    "SecurityTemplateStore.Read",
                    "UnsupportedTemplateValue",
                    setting.Id,
                    "The template line of this setting cannot be used. " + templateEntry.Error?.Message,
                    templateEntry.Error),
                true);
        }

        if (templateEntry.ReadStatus == SecurityTemplateReadStatus.Failed)
        {
            var error = templateEntry.Error is null
                ? ProviderFailure("SecurityTemplateStore.Read", "SettingReadFailed", setting.Id, "The template setting could not be read.")
                : WrapStoreError("SecurityTemplateStore.Read", setting.Id, templateEntry.Error);
            return (
                IsAccessDenied(error) ? SecurityPolicyConfiguredValue.Denied : SecurityPolicyConfiguredValue.Unknown,
                error,
                true);
        }

        if (!templateEntry.OverridePresent)
        {
            return (SecurityPolicyConfiguredValue.NotConfigured, null, false);
        }

        if (templateEntry.Value is null || !TryConvertTemplateValue(setting, templateEntry.Value, out var value))
        {
            return (
                SecurityPolicyConfiguredValue.Unknown,
                ProviderFailure(
                    "DecodeSecurityTemplateValue",
                    "UnexpectedValue",
                    setting.Id,
                    "The stored account-policy override does not match its registered type or value range."),
                true);
        }

        return (SecurityPolicyConfiguredValue.Configured(value), null, false);
    }

    private static bool TryConvertTemplateValue(AccountSetting setting, SecurityTemplateValue templateValue, out SecurityPolicyValue value)
    {
        value = null!;
        ulong raw;
        if (setting.Key.Section == SecurityTemplateSection.RegistryValues)
        {
            if (templateValue is not SecurityTemplateRegistryValue { Kind: SecurityTemplateRegistryValueKind.Dword, DwordValue: not null } registryValue)
            {
                return false;
            }

            raw = registryValue.DwordValue.Value;
        }
        else
        {
            if (templateValue is SecurityTemplateForeverValue)
            {
                if (!AllowsIndefiniteDuration(setting.Family, setting.Id))
                {
                    return false;
                }

                value = new SecurityPolicyIndefiniteDurationValue();
                return true;
            }

            if (templateValue is not SecurityTemplateIntegerValue integerValue)
            {
                return false;
            }

            raw = integerValue.Value;
        }

        switch (setting.Kind)
        {
            case AccountSettingKind.SystemBoolean:
            case AccountSettingKind.RegistryBoolean:
                if (raw > 1)
                {
                    return false;
                }

                value = new SecurityPolicyBooleanValue(raw == 1);
                return true;
            case AccountSettingKind.Integer:
                if (raw > long.MaxValue)
                {
                    return false;
                }

                value = new SecurityPolicyIntegerValue((long)raw);
                return true;
            case AccountSettingKind.DurationDays:
                if (raw == 0 && AllowsIndefiniteDuration(setting.Family, setting.Id))
                {
                    value = new SecurityPolicyIndefiniteDurationValue();
                    return true;
                }

                if (!TryCreateDuration(raw, TimeSpan.TicksPerDay, out TimeSpan days))
                {
                    return false;
                }

                value = new SecurityPolicyDurationValue(days);
                return true;
            case AccountSettingKind.DurationMinutes:
                if (raw == 0 && AllowsIndefiniteDuration(setting.Family, setting.Id))
                {
                    value = new SecurityPolicyIndefiniteDurationValue();
                    return true;
                }

                if (!TryCreateDuration(raw, TimeSpan.TicksPerMinute, out TimeSpan minutes))
                {
                    return false;
                }

                value = new SecurityPolicyDurationValue(minutes);
                return true;
            default:
                return false;
        }
    }

    private static bool TryCreateDuration(ulong units, long ticksPerUnit, out TimeSpan duration)
    {
        duration = default;
        if (units > (ulong)(TimeSpan.MaxValue.Ticks / ticksPerUnit))
        {
            return false;
        }

        duration = TimeSpan.FromTicks((long)units * ticksPerUnit);
        return true;
    }

    private static SecurityPolicyValue? GetEffectiveValue(
        AccountSetting setting,
        ImmutableArray<uint>? nativeValues,
        uint? passwordProperties,
        bool administratorLockoutSupported)
    {
        if (IsSamPasswordPropertyFlag(setting.Id) || setting.Id == "lockout.allow-administrator-lockout")
        {
            if (passwordProperties is not { } properties)
            {
                return null;
            }

            return setting.Id switch
            {
                "password.complexity" => new SecurityPolicyBooleanValue((properties & 0x00000001) != 0),
                "password.reversible-encryption" => new SecurityPolicyBooleanValue((properties & 0x00000010) != 0),
                "lockout.allow-administrator-lockout" when administratorLockoutSupported =>
                    new SecurityPolicyBooleanValue((properties & 0x00000008) != 0),
                _ => null,
            };
        }

        if (nativeValues is null || !TryGetNativeIndex(setting.Id, out var index))
        {
            return null;
        }

        var raw = nativeValues.Value[index];
        return setting.Id switch
        {
            "password.minimum-length" or "password.enforce-history" or "lockout.threshold" =>
                new SecurityPolicyIntegerValue(raw),
            "password.maximum-age" when raw == TimeQForever =>
                new SecurityPolicyIndefiniteDurationValue(),
            "password.maximum-age" or "password.minimum-age" =>
                new SecurityPolicyDurationValue(TimeSpan.FromSeconds(raw)),
            "lockout.duration" when raw is 0 or TimeQForever =>
                new SecurityPolicyIndefiniteDurationValue(),
            "lockout.duration" or "lockout.reset-counter-after" =>
                new SecurityPolicyDurationValue(TimeSpan.FromSeconds(raw)),
            _ => null,
        };
    }

    private static SecurityPolicyValueConstraint GetConstraint(AccountSetting setting, SecurityTemplateSnapshot? template)
    {
        if (setting.Kind is AccountSettingKind.SystemBoolean or AccountSettingKind.RegistryBoolean)
        {
            return SecurityPolicyUnconstrainedValue.Instance;
        }

        var minimum = setting.Minimum;
        var maximum = setting.Maximum;
        if (setting.Id == "password.minimum-length" && !IsRelaxOverrideEnabled(template))
        {
            maximum = 14;
        }

        if (setting.Kind == AccountSettingKind.Integer)
        {
            return new SecurityPolicyIntegerConstraint(minimum, maximum);
        }

        return setting.Kind switch
        {
            AccountSettingKind.DurationDays => new SecurityPolicyDurationConstraint(
                TimeSpan.FromDays(minimum!.Value),
                TimeSpan.FromDays(maximum!.Value))
            { Unit = SecurityPolicyDurationUnit.Days },
            AccountSettingKind.DurationMinutes => new SecurityPolicyDurationConstraint(
                TimeSpan.FromMinutes(minimum!.Value),
                TimeSpan.FromMinutes(maximum!.Value))
            { Unit = SecurityPolicyDurationUnit.Minutes },
            _ => SecurityPolicyUnknownValueConstraint.Instance,
        };
    }

    private static SecurityPolicyValueKind ToValueKind(AccountSettingKind kind) => kind switch
    {
        AccountSettingKind.SystemBoolean or AccountSettingKind.RegistryBoolean => SecurityPolicyValueKind.Boolean,
        AccountSettingKind.Integer => SecurityPolicyValueKind.Integer,
        AccountSettingKind.DurationDays or AccountSettingKind.DurationMinutes => SecurityPolicyValueKind.Duration,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private SecurityPolicyApplyResult ApplyCore(SecurityPolicyChangeSet changes, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return CreateApplyResult(changes, SecurityPolicyApplyStatus.Cancelled, wrote: false);
        }

        if (changes.Family != Family)
        {
            return ValidationRefused(
                changes,
                [new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidEntryId)],
                "FamilyMismatch",
                "The change set family does not match this provider.");
        }

        if (changes.Target != SecurityPolicyTarget.LocalMachine)
        {
            return ValidationRefused(
                changes,
                [new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidTarget)],
                "TargetNotSupported",
                "The account policy provider supports only the local machine.");
        }

        if (changes.Changes.IsDefaultOrEmpty)
        {
            return CreateApplyResult(changes, SecurityPolicyApplyStatus.NoOp, wrote: false);
        }

        if (string.IsNullOrWhiteSpace(changes.ExpectedRevision))
        {
            return ValidationRefused(
                changes,
                [new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidRevision)],
                "InvalidRevision",
                "The change set requires a snapshot revision.");
        }

        if (_templateStore is null)
        {
            return ValidationRefused(
                changes,
                changes.Changes.Select(change => new SecurityPolicyValidationError(
                    SecurityPolicyValidationErrorCode.UnsupportedValue,
                    change.EntryId)).ToImmutableArray(),
                "SandboxStoreRequired",
                "This E2E provider has no write policy; pass an explicit validated sandbox store.");
        }

        ProviderState state;
        try
        {
            state = ReadState(new SecurityPolicyReadRequest(Family), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return CreateApplyResult(changes, SecurityPolicyApplyStatus.Cancelled, wrote: false);
        }
        catch (SecurityPolicyException error)
        {
            return CreateReadFailureResult(changes, error);
        }

        if (state.Template is null)
        {
            var error = state.TemplateError ?? ProviderFailure(
                "SecurityTemplateStore.Read",
                "SnapshotUnavailable",
                null,
                "The local security-template snapshot is unavailable.");
            return ReadFailureRefused(changes, error, state.Snapshot);
        }

        if (!SecurityPolicyRevision.HasSameLocalPart(changes.ExpectedRevision, state.Snapshot.Revision))
        {
            return CreateApplyResult(
                changes,
                SecurityPolicyApplyStatus.StaleRevision,
                wrote: false,
                error: ProviderFailure("Apply", "StaleRevision", null, "The account-policy snapshot changed before the edit was applied."),
                snapshots: [state.Snapshot]);
        }

        if (state.Template.TemplateError is not null || state.Template.GptIniError is not null)
        {
            var templateException = state.Template.TemplateError ?? state.Template.GptIniError!;
            return ReadFailureRefused(
                changes,
                WrapStoreError("SecurityTemplateStore.Read", null, templateException),
                state.Snapshot);
        }

        var validationErrors = ImmutableArray.CreateBuilder<SecurityPolicyValidationError>();
        var requested = new Dictionary<string, RequestedEdit>(StringComparer.OrdinalIgnoreCase);
        var storeChanges = ImmutableArray.CreateBuilder<SecurityTemplateChange>();

        foreach (var change in changes.Changes)
        {
            var setting = Settings.FirstOrDefault(candidate =>
                candidate.Family == Family && string.Equals(candidate.Id, change.EntryId, StringComparison.OrdinalIgnoreCase));
            if (setting is null)
            {
                validationErrors.Add(new SecurityPolicyValidationError(
                    SecurityPolicyValidationErrorCode.InvalidEntryId,
                    change.EntryId));
                continue;
            }

            if (requested.ContainsKey(setting.Id))
            {
                validationErrors.Add(new SecurityPolicyValidationError(
                    SecurityPolicyValidationErrorCode.DuplicateEntry,
                    setting.Id));
                continue;
            }

            var (configured, configuredError, configuredFailed) = ReadConfigured(setting, state);
            if (configuredFailed)
            {
                return ReadFailureRefused(
                    changes,
                    configuredError ?? ProviderFailure(
                        "SecurityTemplateStore.Read",
                        "SettingReadFailed",
                        setting.Id,
                        "The edited template override could not be read."),
                    state.Snapshot);
            }

            switch (change)
            {
                case SecurityPolicySetValueChange set:
                    if (!TryConvertChange(setting, set.Value, out var templateValue, out var conversionError))
                    {
                        validationErrors.Add(conversionError!);
                        continue;
                    }

                    requested.Add(setting.Id, new RequestedEdit(set.Value, Remove: false));
                    storeChanges.Add(new SecurityTemplateSetValueChange(setting.Key, templateValue!));
                    break;
                case SecurityPolicyRemoveValueChange:
                    requested.Add(setting.Id, new RequestedEdit(null, Remove: true));
                    storeChanges.Add(new SecurityTemplateRemoveValueChange(setting.Key));
                    break;
                default:
                    validationErrors.Add(new SecurityPolicyValidationError(
                        SecurityPolicyValidationErrorCode.UnsupportedValue,
                        setting.Id));
                    break;
            }
        }

        ValidateCrossFieldChanges(state, requested, validationErrors);
        if (validationErrors.Count > 0)
        {
            return ValidationRefused(
                changes,
                validationErrors.ToImmutable(),
                "ValidationRefused",
                "One or more account-policy edits failed validation.",
                [state.Snapshot]);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return CreateApplyResult(
                changes,
                SecurityPolicyApplyStatus.Cancelled,
                wrote: false,
                snapshots: [state.Snapshot]);
        }
        SecurityTemplateApplyResult storeResult;
        try
        {
            storeResult = _templateStore.Apply(
                new SecurityTemplateChangeSet(state.Template.Revision, storeChanges),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return CreateApplyResult(
                changes,
                SecurityPolicyApplyStatus.Cancelled,
                wrote: false,
                snapshots: [state.Snapshot]);
        }
        catch (Exception error)
        {
            var securityError = WrapStoreError("SecurityTemplateStore.Apply", null, error);
            var wrote = error is GpoStoreException { WrittenFiles.Count: > 0 };
            var (snapshotAfterFailure, readbackError) = ReadSnapshotAfterApply();
            return CreateApplyResult(
                changes,
                wrote ? SecurityPolicyApplyStatus.PartialFailure : MapFailureStatus(securityError),
                wrote,
                error: CombineApplyErrors(securityError, readbackError),
                snapshots: snapshotAfterFailure is null
                    ? ImmutableArray<SecurityPolicyFamilySnapshot>.Empty
                    : [snapshotAfterFailure]);
        }

        var (refreshedSnapshot, readbackFailure) = ReadSnapshotAfterApply();
        var status = MapApplyStatus(storeResult.Status);
        var errorResult = storeResult.Error is null
            ? null
            : WrapStoreError("SecurityTemplateStore.Apply", null, storeResult.Error);
        if (readbackFailure is not null)
        {
            status = SecurityPolicyApplyStatus.PartialFailure;
            errorResult = CombineApplyErrors(errorResult, readbackFailure);
        }
        var storeValidation = storeResult.ValidationErrors.IsDefaultOrEmpty
            ? null
            : SecurityPolicyValidationResult.Invalid(storeResult.ValidationErrors
                .Select(validation => new SecurityPolicyValidationError(
                    SecurityPolicyValidationErrorCode.ConstraintViolation,
                    Settings.FirstOrDefault(setting =>
                        string.Equals(setting.Key.EntryId, validation.EntryId, StringComparison.OrdinalIgnoreCase))?.Id ??
                    validation.EntryId))
                .ToImmutableArray());
        var operationStatus = status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp
            ? SecurityPolicyOperationStatus.Completed
            : storeResult.Wrote
                ? SecurityPolicyOperationStatus.Failed
                : SecurityPolicyOperationStatus.NotStarted;
        var operation = new SecurityPolicyApplyOperation(
            "SecurityTemplateStore.Apply",
            changes.Changes.Select(change => change.EntryId).ToImmutableArray(),
            operationStatus,
            errorResult?.NativeErrorCode);

        return new SecurityPolicyApplyResult(
            Family,
            changes.Target,
            status,
            storeResult.Wrote,
            storeValidation,
            ImmutableArray.Create(operation),
            refreshedSnapshot is null
                ? ImmutableArray<SecurityPolicyFamilySnapshot>.Empty
                : ImmutableArray.Create(refreshedSnapshot),
            errorResult)
        {
            RolledBack = storeResult.Status == SecurityTemplateApplyStatus.RolledBack,
        };
    }

    private static bool TryConvertChange(
        AccountSetting setting,
        SecurityPolicyValue value,
        out SecurityTemplateValue? templateValue,
        out SecurityPolicyValidationError? error)
    {
        templateValue = null;
        error = null;
        if (setting.Kind is AccountSettingKind.SystemBoolean or AccountSettingKind.RegistryBoolean)
        {
            if (value is not SecurityPolicyBooleanValue boolean)
            {
                error = new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ValueTypeMismatch, setting.Id);
                return false;
            }

            templateValue = setting.Kind == AccountSettingKind.RegistryBoolean
                ? SecurityTemplateRegistryValue.Dword(boolean.Value ? 1u : 0u)
                : new SecurityTemplateIntegerValue(boolean.Value ? 1u : 0u);
            return true;
        }

        if (setting.Kind == AccountSettingKind.Integer)
        {
            if (value is not SecurityPolicyIntegerValue integer)
            {
                error = new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ValueTypeMismatch, setting.Id);
                return false;
            }

            if (integer.Value < setting.Minimum || integer.Value > setting.Maximum)
            {
                error = new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ConstraintViolation, setting.Id);
                return false;
            }

            templateValue = setting.Key.Section == SecurityTemplateSection.RegistryValues
                ? SecurityTemplateRegistryValue.Dword((uint)integer.Value)
                : new SecurityTemplateIntegerValue((ulong)integer.Value);
            return true;
        }

        if (value is SecurityPolicyIndefiniteDurationValue)
        {
            if (!AllowsIndefiniteDuration(setting.Family, setting.Id))
            {
                error = new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ConstraintViolation, setting.Id);
                return false;
            }

            templateValue = new SecurityTemplateForeverValue();
            return true;
        }

        if (value is not SecurityPolicyDurationValue duration)
        {
            error = new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ValueTypeMismatch, setting.Id);
            return false;
        }

        var unitTicks = setting.Kind == AccountSettingKind.DurationDays
            ? TimeSpan.TicksPerDay
            : TimeSpan.TicksPerMinute;
        if (duration.Value.Ticks < 0 || duration.Value.Ticks % unitTicks != 0)
        {
            error = new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ConstraintViolation, setting.Id);
            return false;
        }

        var units = duration.Value.Ticks / unitTicks;
        if (units < setting.Minimum || units > setting.Maximum ||
            setting.Id == "password.maximum-age" && units == 0)
        {
            error = new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ConstraintViolation, setting.Id);
            return false;
        }

        templateValue = new SecurityTemplateIntegerValue((ulong)units);
        return true;
    }

    private void ValidateCrossFieldChanges(
        ProviderState state,
        IReadOnlyDictionary<string, RequestedEdit> requested,
        ImmutableArray<SecurityPolicyValidationError>.Builder errors)
    {
        if (requested.ContainsKey("password.minimum-age") || requested.ContainsKey("password.maximum-age"))
        {
            var minimum = GetDesiredValue("password.minimum-age", state, requested);
            var maximum = GetDesiredValue("password.maximum-age", state, requested);
            if (minimum is not SecurityPolicyDurationValue minimumAge ||
                maximum is not (SecurityPolicyDurationValue or SecurityPolicyIndefiniteDurationValue))
            {
                errors.Add(CrossFieldError(
                    SecurityPolicyValidationErrorCode.MissingEntry,
                    SecurityPolicyCrossFieldRule.MinimumPasswordAgeBelowMaximum,
                    "password.minimum-age",
                    "password.maximum-age"));
            }
            else if (maximum is SecurityPolicyDurationValue maximumAge && minimumAge.Value >= maximumAge.Value)
            {
                errors.Add(CrossFieldError(
                    SecurityPolicyValidationErrorCode.ConstraintViolation,
                    SecurityPolicyCrossFieldRule.MinimumPasswordAgeBelowMaximum,
                    "password.maximum-age",
                    "password.minimum-age"));
            }
        }

        if (requested.ContainsKey("password.minimum-length") || requested.ContainsKey("password.relax-minimum-length-limits"))
        {
            var relaxed = GetDesiredRelaxValue(state, requested);
            if (GetDesiredValue("password.minimum-length", state, requested) is SecurityPolicyIntegerValue minimumLength)
            {
                if (minimumLength.Value > 14 && relaxed != true)
                {
                    errors.Add(CrossFieldError(
                        SecurityPolicyValidationErrorCode.ConstraintViolation,
                        SecurityPolicyCrossFieldRule.LongPasswordNeedsRelaxedLimit,
                        "password.minimum-length",
                        "password.relax-minimum-length-limits"));
                }
            }
            else if (requested.ContainsKey("password.relax-minimum-length-limits") &&
                requested["password.relax-minimum-length-limits"].Value is SecurityPolicyBooleanValue { Value: false })
            {
                errors.Add(CrossFieldError(
                    SecurityPolicyValidationErrorCode.MissingEntry,
                    SecurityPolicyCrossFieldRule.LongPasswordNeedsRelaxedLimit,
                    "password.minimum-length",
                    "password.relax-minimum-length-limits"));
            }
        }

        if (requested.ContainsKey("lockout.duration") ||
            requested.ContainsKey("lockout.threshold") ||
            requested.ContainsKey("lockout.reset-counter-after"))
        {
            var threshold = GetDesiredValue("lockout.threshold", state, requested);
            if (threshold is not SecurityPolicyIntegerValue thresholdValue)
            {
                errors.Add(CrossFieldError(
                    SecurityPolicyValidationErrorCode.MissingEntry,
                    SecurityPolicyCrossFieldRule.LockoutTimesNeedThreshold,
                    "lockout.threshold",
                    requested.ContainsKey("lockout.reset-counter-after") && !requested.ContainsKey("lockout.duration")
                        ? "lockout.reset-counter-after"
                        : "lockout.duration"));
            }
            else if (thresholdValue.Value > 0)
            {
                var duration = GetDesiredValue("lockout.duration", state, requested);
                var reset = GetDesiredValue("lockout.reset-counter-after", state, requested);
                if (duration is not (SecurityPolicyDurationValue or SecurityPolicyIndefiniteDurationValue) ||
                    reset is not SecurityPolicyDurationValue resetDuration)
                {
                    errors.Add(CrossFieldError(
                        SecurityPolicyValidationErrorCode.MissingEntry,
                        SecurityPolicyCrossFieldRule.LockoutDurationNotBelowResetTime,
                        "lockout.duration",
                        "lockout.reset-counter-after"));
                }
                else if (duration is SecurityPolicyDurationValue finiteDuration &&
                    finiteDuration.Value < resetDuration.Value)
                {
                    errors.Add(CrossFieldError(
                        SecurityPolicyValidationErrorCode.ConstraintViolation,
                        SecurityPolicyCrossFieldRule.LockoutDurationNotBelowResetTime,
                        "lockout.duration",
                        "lockout.reset-counter-after"));
                }
            }
        }
    }

    private static SecurityPolicyValidationError CrossFieldError(
        SecurityPolicyValidationErrorCode code,
        SecurityPolicyCrossFieldRule rule,
        string entryId,
        string relatedEntryId) =>
        new(code, entryId) { Rule = rule, RelatedEntryId = relatedEntryId };

    private static SecurityPolicyValue? GetDesiredValue(
        string entryId,
        ProviderState state,
        IReadOnlyDictionary<string, RequestedEdit> requested)
    {
        if (requested.TryGetValue(entryId, out var edit))
        {
            if (!edit.Remove)
            {
                return edit.Value;
            }

            return GetEffectiveBaseline(entryId, state.Snapshot);
        }

        var outcome = state.Snapshot.Entries.FirstOrDefault(item =>
            string.Equals(item.EntryId, entryId, StringComparison.OrdinalIgnoreCase));
        if (outcome?.Entry is null)
        {
            return null;
        }

        return outcome.Entry.Configured.Status switch
        {
            SecurityPolicyConfiguredValueStatus.Configured => outcome.Entry.Configured.Value,
            SecurityPolicyConfiguredValueStatus.NotConfigured => outcome.Entry.Effective.Availability ==
                SecurityPolicyEffectiveValueAvailability.Available
                    ? outcome.Entry.Effective.Value
                    : null,
            _ => null,
        };
    }

    private static SecurityPolicyValue? GetEffectiveBaseline(string entryId, SecurityPolicyFamilySnapshot snapshot)
    {
        var outcome = snapshot.Entries.FirstOrDefault(item =>
            string.Equals(item.EntryId, entryId, StringComparison.OrdinalIgnoreCase));
        return outcome?.Entry?.Effective.Availability == SecurityPolicyEffectiveValueAvailability.Available
            ? outcome.Entry.Effective.Value
            : null;
    }

    private static bool? GetDesiredRelaxValue(
        ProviderState state,
        IReadOnlyDictionary<string, RequestedEdit> requested)
    {
        const string entryId = "password.relax-minimum-length-limits";
        if (requested.TryGetValue(entryId, out var edit))
        {
            if (edit.Remove)
            {
                return false;
            }

            return edit.Value is SecurityPolicyBooleanValue boolean ? boolean.Value : null;
        }

        var outcome = state.Snapshot.Entries.FirstOrDefault(item => item.EntryId == entryId);
        return outcome?.Entry?.Configured.Status switch
        {
            SecurityPolicyConfiguredValueStatus.Configured =>
                outcome.Entry.Configured.Value is SecurityPolicyBooleanValue boolean ? boolean.Value : null,
            SecurityPolicyConfiguredValueStatus.NotConfigured => false,
            _ => null,
        };
    }

    private static bool IsRelaxOverrideEnabled(SecurityTemplateSnapshot? template)
    {
        if (template is null)
        {
            return false;
        }

        try
        {
            var entry = template.Get(SecurityTemplateSettingKey.RegistryValue(RelaxMinimumPasswordLengthLimitsRegistryName));
            return entry.ReadStatus == SecurityTemplateReadStatus.Read &&
                entry.OverridePresent &&
                entry.Value is SecurityTemplateRegistryValue
                {
                    Kind: SecurityTemplateRegistryValueKind.Dword,
                    DwordValue: 1
                };
        }
        catch (Exception)
        {
            return false;
        }
    }

    private (SecurityPolicyFamilySnapshot? Snapshot, SecurityPolicyException? Error) ReadSnapshotAfterApply()
    {
        try
        {
            return (ReadState(new SecurityPolicyReadRequest(Family), CancellationToken.None).Snapshot, null);
        }
        catch (Exception error)
        {
            return (
                null,
                ProviderFailure(
                    "ReadAccountPolicyAfterApply",
                    "ReadbackFailed",
                    null,
                    "The account-policy result could not be independently read back.",
                    error));
        }
    }

    private SecurityPolicyException? CombineApplyErrors(
        SecurityPolicyException? applyError,
        SecurityPolicyException? readbackError)
    {
        if (applyError is null)
        {
            return readbackError;
        }

        if (readbackError is null)
        {
            return applyError;
        }

        return new SecurityPolicyException(
            Family,
            "ApplyAndReadBack",
            null,
            applyError.NativeErrorCode ?? readbackError.NativeErrorCode,
            "The account-policy apply and post-apply readback both failed.",
            new AggregateException(applyError, readbackError));
    }

    private static SecurityPolicyApplyStatus MapApplyStatus(SecurityTemplateApplyStatus status) => status switch
    {
        SecurityTemplateApplyStatus.Applied => SecurityPolicyApplyStatus.Complete,
        SecurityTemplateApplyStatus.NoOp => SecurityPolicyApplyStatus.NoOp,
        SecurityTemplateApplyStatus.ValidationRefused => SecurityPolicyApplyStatus.ValidationRefused,
        SecurityTemplateApplyStatus.Stale => SecurityPolicyApplyStatus.StaleRevision,
        SecurityTemplateApplyStatus.Cancelled => SecurityPolicyApplyStatus.Cancelled,
        SecurityTemplateApplyStatus.AccessDenied => SecurityPolicyApplyStatus.AccessDenied,
        _ => SecurityPolicyApplyStatus.PartialFailure,
    };

    private static SecurityPolicyApplyStatus MapFailureStatus(SecurityPolicyException error) =>
        IsAccessDenied(error) ? SecurityPolicyApplyStatus.AccessDenied : SecurityPolicyApplyStatus.PartialFailure;

    private SecurityPolicyApplyResult ValidationRefused(
        SecurityPolicyChangeSet changes,
        ImmutableArray<SecurityPolicyValidationError> errors,
        string code,
        string message,
        ImmutableArray<SecurityPolicyFamilySnapshot> snapshots = default)
    {
        var error = ProviderFailure("ValidateAccountPolicyChanges", code, null, message);
        return CreateApplyResult(
            changes,
            SecurityPolicyApplyStatus.ValidationRefused,
            wrote: false,
            validation: SecurityPolicyValidationResult.Invalid(errors),
            error: error,
            snapshots: snapshots);
    }

    private SecurityPolicyApplyResult ReadFailureRefused(
        SecurityPolicyChangeSet changes,
        SecurityPolicyException error,
        SecurityPolicyFamilySnapshot snapshot) =>
        CreateApplyResult(
            changes,
            IsAccessDenied(error) ? SecurityPolicyApplyStatus.AccessDenied : SecurityPolicyApplyStatus.ValidationRefused,
            wrote: false,
            validation: SecurityPolicyValidationResult.Invalid(
                changes.Changes.Select(change => new SecurityPolicyValidationError(
                    SecurityPolicyValidationErrorCode.MissingEntry,
                    change.EntryId)).ToImmutableArray()),
            error: error,
            snapshots: [snapshot]);

    private SecurityPolicyApplyResult CreateReadFailureResult(
        SecurityPolicyChangeSet changes,
        SecurityPolicyException error) =>
        CreateApplyResult(
            changes,
            IsAccessDenied(error) ? SecurityPolicyApplyStatus.AccessDenied : SecurityPolicyApplyStatus.PartialFailure,
            wrote: false,
            error: error);

    private SecurityPolicyApplyResult CreateApplyResult(
        SecurityPolicyChangeSet changes,
        SecurityPolicyApplyStatus status,
        bool wrote,
        SecurityPolicyValidationResult? validation = null,
        SecurityPolicyException? error = null,
        ImmutableArray<SecurityPolicyFamilySnapshot> snapshots = default)
    {
        var entryIds = changes.Changes.IsDefaultOrEmpty
            ? ImmutableArray<string>.Empty
            : changes.Changes.Select(change => change.EntryId).ToImmutableArray();
        var operationStatus = status switch
        {
            SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp => SecurityPolicyOperationStatus.Completed,
            SecurityPolicyApplyStatus.Cancelled or SecurityPolicyApplyStatus.StaleRevision or SecurityPolicyApplyStatus.ValidationRefused or SecurityPolicyApplyStatus.AccessDenied =>
                SecurityPolicyOperationStatus.NotStarted,
            _ => wrote ? SecurityPolicyOperationStatus.Failed : SecurityPolicyOperationStatus.NotStarted,
        };
        var operation = new SecurityPolicyApplyOperation(
            "ApplyAccountPolicyChanges",
            entryIds,
            operationStatus,
            error?.NativeErrorCode);
        var operations = entryIds.IsEmpty && status == SecurityPolicyApplyStatus.NoOp
            ? ImmutableArray<SecurityPolicyApplyOperation>.Empty
            : ImmutableArray.Create(operation);

        return new SecurityPolicyApplyResult(
            Family,
            changes.Target,
            status,
            wrote,
            validation,
            operations,
            snapshots.IsDefault ? ImmutableArray<SecurityPolicyFamilySnapshot>.Empty : snapshots,
            error);
    }

    private ImmutableArray<uint> ReadModals(uint level, string operation, int fieldCount)
    {
        var status = NetUserModalsGet(null, level, out var buffer);
        if (status != 0)
        {
            var nativeError = new SecurityPolicyNativeErrorCode(
                SecurityPolicyNativeErrorKind.Win32,
                status.ToString(CultureInfo.InvariantCulture));
            var error = new SecurityPolicyException(
                Family,
                operation,
                null,
                nativeError,
                $"{operation} failed with Win32 code {status}.");

            if (buffer != IntPtr.Zero)
            {
                var freeStatus = NetApiBufferFree(buffer);
                if (freeStatus != 0)
                {
                    throw new SecurityPolicyException(
                        Family,
                        "NetApiBufferFree",
                        null,
                        new SecurityPolicyNativeErrorCode(
                            SecurityPolicyNativeErrorKind.Win32,
                            freeStatus.ToString(CultureInfo.InvariantCulture)),
                        "Releasing the failed NetAPI result buffer failed.",
                        error);
                }
            }

            throw error;
        }

        if (buffer == IntPtr.Zero)
        {
            throw new SecurityPolicyException(
                Family,
                operation,
                null,
                new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, "UnexpectedNullBuffer"),
                $"{operation} succeeded without returning a result buffer.");
        }

        var values = ImmutableArray.CreateBuilder<uint>(fieldCount);
        Exception? decodeFailure = null;
        try
        {
            for (var index = 0; index < fieldCount; index++)
            {
                values.Add(unchecked((uint)Marshal.ReadInt32(buffer, index * sizeof(uint))));
            }
        }
        catch (Exception error)
        {
            decodeFailure = error;
        }

        var releaseStatus = NetApiBufferFree(buffer);
        if (releaseStatus != 0)
        {
            throw new SecurityPolicyException(
                Family,
                "NetApiBufferFree",
                null,
                new SecurityPolicyNativeErrorCode(
                    SecurityPolicyNativeErrorKind.Win32,
                    releaseStatus.ToString(CultureInfo.InvariantCulture)),
                "Releasing the NetAPI result buffer failed.",
                decodeFailure);
        }

        if (decodeFailure is not null)
        {
            throw new SecurityPolicyException(
                Family,
                operation,
                null,
                new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, "StructureDecodeFailed"),
                $"{operation} returned data that could not be decoded.",
                decodeFailure);
        }

        return values.ToImmutable();
    }

    private void EnsureLocalMachineIsNotDomainController()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw ProviderFailure("CheckLocalMachineRole", "WindowsRequired", null, "This provider requires Windows.");
        }

        string? productType;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\ProductOptions",
                writable: false);
            productType = key?.GetValue("ProductType") as string;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or SecurityException or IOException)
        {
            throw ProviderFailure(
                "CheckLocalMachineRole",
                "ProductTypeUnavailable",
                null,
                "The local machine role could not be determined.",
                error);
        }

        if (string.Equals(productType, "LanmanNT", StringComparison.OrdinalIgnoreCase))
        {
            throw ProviderFailure(
                "CheckLocalMachineRole",
                "DomainControllerNotSupported",
                null,
                "NetUserModalsGet reads Active Directory on a domain controller.");
        }

        if (productType is not ("WinNT" or "ServerNT"))
        {
            throw ProviderFailure(
                "CheckLocalMachineRole",
                "UnknownProductType",
                null,
                "The local machine role is unknown.");
        }
    }

    private AdministratorLockoutCapabilityRead ReadAdministratorLockoutCapability()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new AdministratorLockoutCapabilityRead(
                AdministratorLockoutCapability.Unknown,
                "unknown:not-windows",
                null);
        }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion",
                writable: false);
            var buildValue = key?.GetValue("CurrentBuildNumber", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (!TryReadBuildNumber(buildValue, out var build))
            {
                return new AdministratorLockoutCapabilityRead(
                    AdministratorLockoutCapability.Unknown,
                    "unknown:build-metadata-unavailable",
                    ProviderFailure(
                        "ReadAdministratorLockoutCapability",
                        "BuildMetadataUnavailable",
                        "lockout.allow-administrator-lockout",
                        "The local Windows build could not be determined."));
            }

            var updateRevisionValue = key?.GetValue("UBR", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (!TryReadBuildNumber(updateRevisionValue, out var updateRevision))
            {
                if (!TryGetAdministratorLockoutBaseline(build, out _))
                {
                    return new AdministratorLockoutCapabilityRead(
                        AdministratorLockoutCapability.Unknown,
                        $"unknown:build={build}:ubr=unavailable",
                        null);
                }

                return new AdministratorLockoutCapabilityRead(
                    AdministratorLockoutCapability.Unknown,
                    $"unknown:build={build}:ubr=unavailable",
                    ProviderFailure(
                        "ReadAdministratorLockoutCapability",
                        "UpdateRevisionUnavailable",
                        "lockout.allow-administrator-lockout",
                        "The local Windows update revision could not be determined."));
            }

            if (!TryGetAdministratorLockoutBaseline(build, out var requiredUpdateRevision))
            {
                return new AdministratorLockoutCapabilityRead(
                    AdministratorLockoutCapability.Unknown,
                    $"unknown:build={build}:ubr={updateRevision}",
                    null);
            }

            var capability = requiredUpdateRevision is null || updateRevision >= requiredUpdateRevision.Value
                ? AdministratorLockoutCapability.Supported
                : AdministratorLockoutCapability.Unsupported;
            return new AdministratorLockoutCapabilityRead(
                capability,
                $"{capability}:build={build}:ubr={updateRevision}",
                null);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or SecurityException or IOException)
        {
            var wrapped = ProviderFailure(
                "ReadAdministratorLockoutCapability",
                error.GetType().Name,
                "lockout.allow-administrator-lockout",
                "The local Windows build metadata could not be read.",
                error);
            return new AdministratorLockoutCapabilityRead(
                AdministratorLockoutCapability.Unknown,
                $"unknown:{wrapped.NativeErrorCode?.Code}",
                wrapped);
        }
    }

    private static bool TryGetAdministratorLockoutBaseline(int build, out int? minimumUpdateRevision)
    {
        switch (build)
        {
            case 22000:
                minimumUpdateRevision = 1098;
                return true;
            case 22621:
                minimumUpdateRevision = 674;
                return true;
            case >= 22631:
                minimumUpdateRevision = null;
                return true;
            case >= 19042 and <= 19045:
                minimumUpdateRevision = 2130;
                return true;
            case 20348:
                minimumUpdateRevision = 1129;
                return true;
            default:
                minimumUpdateRevision = null;
                return false;
        }
    }

    private static bool TryReadBuildNumber(object? value, out int number)
    {
        switch (value)
        {
            case int integer when integer >= 0:
                number = integer;
                return true;
            case uint unsigned when unsigned <= int.MaxValue:
                number = (int)unsigned;
                return true;
            case long longInteger when longInteger is >= 0 and <= int.MaxValue:
                number = (int)longInteger;
                return true;
            case string text when int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed):
                number = parsed;
                return true;
            default:
                number = 0;
                return false;
        }
    }

    private string CreateRevision(ProviderState state)
    {
        string local = Family.GetStableId() + "|" + (state.Template?.Revision ?? "template-unavailable");
        var fields = new List<string> { "NetUserModals" };
        if (state.NativeValues is { } nativeValues)
        {
            fields.AddRange(nativeValues.Select(value => value.ToString(CultureInfo.InvariantCulture)));
        }
        else
        {
            fields.Add("effective-unavailable");
            fields.Add(state.NativeError?.Operation ?? string.Empty);
            fields.Add(state.NativeError?.NativeErrorCode?.Kind.ToString() ?? string.Empty);
            fields.Add(state.NativeError?.NativeErrorCode?.Code ?? string.Empty);
        }

        if (Family == SecurityPolicyFamily.AccountPassword)
        {
            fields.Add("SamPasswordProperties");
            AddPasswordPropertiesRevisionFields(fields, state);
        }
        else if (state.AdministratorLockoutCapability.Capability == AdministratorLockoutCapability.Supported)
        {
            fields.Add("AdministratorLockoutCapability");
            fields.Add(state.AdministratorLockoutCapability.Revision);
            fields.Add("SamPasswordProperties");
            AddPasswordPropertiesRevisionFields(fields, state);
        }
        else
        {
            fields.Add("AdministratorLockoutCapability");
            fields.Add(state.AdministratorLockoutCapability.Revision);
            fields.Add(state.AdministratorLockoutCapability.Error?.Operation ?? string.Empty);
            fields.Add(state.AdministratorLockoutCapability.Error?.NativeErrorCode?.Kind.ToString() ?? string.Empty);
            fields.Add(state.AdministratorLockoutCapability.Error?.NativeErrorCode?.Code ?? string.Empty);
        }

        return SecurityPolicyRevision.Combine(local, string.Join('|', fields));
    }

    private static void AddPasswordPropertiesRevisionFields(List<string> fields, ProviderState state)
    {
        if (state.PasswordProperties is { } passwordProperties)
        {
            fields.Add(passwordProperties.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            fields.Add("unavailable");
            fields.Add(state.PasswordPropertiesError?.Operation ?? string.Empty);
            fields.Add(state.PasswordPropertiesError?.NativeErrorCode?.Kind.ToString() ?? string.Empty);
            fields.Add(state.PasswordPropertiesError?.NativeErrorCode?.Code ?? string.Empty);
        }
    }

    private static bool TryGetNativeIndex(string entryId, out int index)
    {
        index = entryId switch
        {
            "password.minimum-length" => 0,
            "password.maximum-age" => 1,
            "password.minimum-age" => 2,
            "password.enforce-history" => 4,
            "lockout.duration" => 0,
            "lockout.reset-counter-after" => 1,
            "lockout.threshold" => 2,
            _ => -1,
        };
        return index >= 0;
    }

    private bool IsEffectiveSupported(string entryId, ProviderState state) =>
        Family == SecurityPolicyFamily.AccountPassword
            ? entryId is "password.minimum-length" or "password.maximum-age" or "password.minimum-age" or "password.enforce-history" or "password.complexity" or "password.reversible-encryption"
            : entryId is "lockout.duration" or "lockout.reset-counter-after" or "lockout.threshold" ||
              entryId == "lockout.allow-administrator-lockout" &&
              state.AdministratorLockoutCapability.Capability == AdministratorLockoutCapability.Supported;

    private static bool IsSamPasswordPropertyFlag(string entryId) =>
        entryId is "password.complexity" or "password.reversible-encryption";

    private SecurityPolicyException? CombineReadErrors(
        string entryId,
        SecurityPolicyException? configuredError,
        SecurityPolicyException? effectiveError)
    {
        if (configuredError is null)
        {
            return effectiveError;
        }

        if (effectiveError is null)
        {
            return configuredError;
        }

        return new SecurityPolicyException(
            Family,
            "ReadAccountPolicyEntry",
            entryId,
            effectiveError.NativeErrorCode ?? configuredError.NativeErrorCode,
            "Both configured override and effective-value reads failed.",
            new AggregateException(configuredError, effectiveError));
    }

    private SecurityPolicyException WrapStoreError(string operation, string? entryId, Exception error)
    {
        var (kind, code) = error switch
        {
            GpoStoreException storeError when storeError.Win32Error != 0 =>
                (SecurityPolicyNativeErrorKind.Win32, storeError.Win32Error.ToString(CultureInfo.InvariantCulture)),
            GpoStoreException storeError =>
                (SecurityPolicyNativeErrorKind.Provider, storeError.Reason.ToString()),
            _ => (SecurityPolicyNativeErrorKind.HResult, error.HResult.ToString("X8", CultureInfo.InvariantCulture)),
        };
        return new SecurityPolicyException(
            Family,
            operation,
            entryId,
            new SecurityPolicyNativeErrorCode(kind, code),
            $"{operation} failed: {error.Message}",
            error);
    }

    private SecurityPolicyException? WithEntryId(SecurityPolicyException? error, string entryId) =>
        error is null
            ? null
            : new SecurityPolicyException(
                Family,
                error.Operation,
                entryId,
                error.NativeErrorCode,
                error.Message,
                error.InnerException ?? error);

    private static bool IsAccessDenied(Exception? error) =>
        error is UnauthorizedAccessException or SecurityException ||
        error is GpoStoreException { Win32Error: 5 } ||
        error is SecurityPolicyException { NativeErrorCode: { Kind: SecurityPolicyNativeErrorKind.Win32, Code: "5" } } ||
        error is SecurityPolicyException { NativeErrorCode: { Kind: SecurityPolicyNativeErrorKind.Provider, Code: "NTSTATUS:0xC0000022" } } ||
        error is SecurityPolicyException { NativeErrorCode: { Kind: SecurityPolicyNativeErrorKind.Provider, Code: "AccessDenied" } };

    private SecurityPolicyException ProviderFailure(
        string operation,
        string code,
        string? entryId,
        string message,
        Exception? inner = null) =>
        new(
            Family,
            operation,
            entryId,
            new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, code),
            message,
            inner);

    private enum AccountSettingKind
    {
        SystemBoolean,
        RegistryBoolean,
        Integer,
        DurationDays,
        DurationMinutes,
    }

    private sealed record AccountSetting(
        string Id,
        SecurityTemplateSettingKey Key,
        SecurityPolicyFamily Family,
        AccountSettingKind Kind,
        long? Minimum,
        long? Maximum);

    private sealed record RequestedEdit(SecurityPolicyValue? Value, bool Remove);

    private enum AdministratorLockoutCapability
    {
        NotApplicable,
        Supported,
        Unsupported,
        Unknown,
    }

    private sealed record AdministratorLockoutCapabilityRead(
        AdministratorLockoutCapability Capability,
        string Revision,
        SecurityPolicyException? Error);

    private sealed record ProviderState(
        SecurityTemplateSnapshot? Template,
        SecurityPolicyException? TemplateError,
        ImmutableArray<uint>? NativeValues,
        SecurityPolicyException? NativeError,
        uint? PasswordProperties,
        SecurityPolicyException? PasswordPropertiesError,
        AdministratorLockoutCapabilityRead AdministratorLockoutCapability,
        DateTimeOffset ObservedAt)
    {
        public SecurityPolicyFamilySnapshot Snapshot { get; init; } = null!;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint NetUserModalsGet(string? serverName, uint level, out IntPtr buffer);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("netapi32.dll", ExactSpelling = true)]
    private static extern uint NetApiBufferFree(IntPtr buffer);
}
