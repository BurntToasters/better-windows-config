using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using Bwc.Gpo.SecurityTemplates;
using Bwc.Gpo.Store;
using Microsoft.Win32;

namespace Bwc.SecurityPolicy.BasicAudit;

/// <summary>Reads local legacy audit flags from LSA and edits only local Event Audit authoring overrides.</summary>
public sealed class BasicAuditPolicyProvider : ISecurityPolicyProvider
{
    public const string AuditingModeEntryId = "basic-audit.status.auditing-mode";
    public const string LegacyPolicyOverrideEntryId = "basic-audit.status.legacy-policy-override";

    private const int PolicyAuditEventsInformation = 2;
    private const uint PolicyViewAuditInformation = 0x00000002;
    private const int MaximumAuditEventCount = 1000;
    private const string LegacyPolicyOverrideRegistryName =
        @"MACHINE\System\CurrentControlSet\Control\Lsa\SCENoApplyLegacyAuditPolicy";
    private const string LegacyPolicyOverrideRegistryPath =
        @"SYSTEM\CurrentControlSet\Control\Lsa";
    private const string LegacyPolicyOverrideRegistryValue = "SCENoApplyLegacyAuditPolicy";

    private static readonly ImmutableArray<AuditSetting> Settings =
    [
        new("basic-audit.account-logon", "AuditAccountLogon", 8, "Audit account logon events", "BasicAuditAccountLogon"),
        new("basic-audit.account-management", "AuditAccountManage", 6, "Audit account management", "BasicAuditAccountManagement"),
        new("basic-audit.directory-service-access", "AuditDSAccess", 7, "Audit directory service access", "BasicAuditDirectoryServiceAccess"),
        new("basic-audit.logon-events", "AuditLogonEvents", 1, "Audit logon events", "BasicAuditLogonEvents"),
        new("basic-audit.object-access", "AuditObjectAccess", 2, "Audit object access", "BasicAuditObjectAccess"),
        new("basic-audit.policy-change", "AuditPolicyChange", 5, "Audit policy change", "BasicAuditPolicyChange"),
        new("basic-audit.privilege-use", "AuditPrivilegeUse", 3, "Audit privilege use", "BasicAuditPrivilegeUse"),
        new("basic-audit.process-tracking", "AuditProcessTracking", 4, "Audit process tracking", "BasicAuditProcessTracking"),
        new("basic-audit.system-events", "AuditSystemEvents", 0, "Audit system events", "BasicAuditSystemEvents"),
    ];

    private static readonly ImmutableDictionary<string, AuditSetting> SettingsById =
        Settings.ToImmutableDictionary(setting => setting.Id, StringComparer.Ordinal);

    private static readonly ImmutableArray<string> AllowedValues = ["none", "success", "failure", "both"];
    private readonly SecurityTemplateStore? _templateStore;

#if BWC_E2E
    /// <summary>Creates an observer provider whose Apply method always refuses.</summary>
    public BasicAuditPolicyProvider()
        : this(templateStore: null)
    {
    }

    /// <summary>Creates a provider whose authoring writes are confined to an explicit sandbox store.</summary>
    public BasicAuditPolicyProvider(SandboxGpoStorePolicy sandboxPolicy)
        : this(new SecurityTemplateStore(sandboxPolicy ?? throw new ArgumentNullException(nameof(sandboxPolicy))))
    {
    }
#else
    /// <summary>Creates a provider for this machine's local Group Policy authoring store.</summary>
    public BasicAuditPolicyProvider()
        : this(new SecurityTemplateStore(new SystemGpoStorePolicy()))
    {
    }
#endif

    private BasicAuditPolicyProvider(SecurityTemplateStore? templateStore)
    {
        _templateStore = templateStore;
    }

    /// <inheritdoc />
    public SecurityPolicyFamily Family => SecurityPolicyFamily.BasicAudit;

    /// <summary>Gets the classic English caption for a captured policy ID.</summary>
    public static string GetDisplayName(string entryId) => SettingsById.TryGetValue(entryId, out AuditSetting? setting)
        ? setting.ClassicCaption
        : throw new KeyNotFoundException($"No captured Basic Audit caption is mapped for entry '{entryId}'.");

    /// <summary>Gets the localized resource key for a captured row caption.</summary>
    public static string GetDisplayNameResourceKey(string entryId) => SettingsById.TryGetValue(entryId, out AuditSetting? setting)
        ? setting.ResourceKey
        : throw new KeyNotFoundException($"No captured Basic Audit caption is mapped for entry '{entryId}'.");

    /// <summary>Returns whether an entry is one of the nine visible classic policy rows.</summary>
    public static bool IsPolicyEntry(string entryId) => SettingsById.ContainsKey(entryId);

    /// <inheritdoc />
    public Task<SecurityPolicyFamilySnapshot> ReadAsync(
        SecurityPolicyReadRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateRequest(request);
        return Task.Run(() => ReadState(cancellationToken).Snapshot, cancellationToken);
    }

    /// <inheritdoc />
    public Task<SecurityPolicyApplyResult> ApplyAsync(
        SecurityPolicyChangeSet changes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);
        return Task.Run(() => ApplyCore(changes, cancellationToken));
    }

    private ProviderState ReadState(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset observedAt = DateTimeOffset.UtcNow;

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
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                templateError = ToStoreException("ReadEventAuditOverrides", null, error);
            }
        }

        LsaAuditState? lsa = null;
        SecurityPolicyException? lsaError = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            lsa = ReadLsaAuditState(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            lsaError = error as SecurityPolicyException ?? ProviderError(
                "ReadLsaAuditEvents",
                null,
                "LsaReadFailed",
                "The local LSA audit state could not be read.",
                error);
        }

        LegacyOverrideState legacyOverride = ReadLegacyPolicyOverride();
        string revision = CreateRevision(template, templateError, lsa, lsaError, legacyOverride);
        ImmutableArray<SecurityPolicyEntryReadOutcome> outcomes = Settings
            .Select(setting => CreatePolicyOutcome(setting, template, templateError, lsa, lsaError))
            .Append(CreateAuditingModeOutcome(lsa, lsaError))
            .Append(CreateLegacyOverrideOutcome(template, templateError, legacyOverride))
            .ToImmutableArray();

        var snapshot = new SecurityPolicyFamilySnapshot(
            Family,
            SecurityPolicyTarget.LocalMachine,
            revision,
            observedAt,
            outcomes);
        return new ProviderState(template, templateError, lsa, lsaError, legacyOverride, snapshot);
    }

    private SecurityPolicyApplyResult ApplyCore(SecurityPolicyChangeSet changes, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Result(changes, SecurityPolicyApplyStatus.Cancelled, wrote: false);
        }

        SecurityPolicyValidationResult requestValidation = ValidateRequest(changes);
        if (!requestValidation.IsValid)
        {
            return Result(changes, SecurityPolicyApplyStatus.ValidationRefused, false, requestValidation);
        }

        if (changes.Changes.IsEmpty)
        {
            return Result(changes, SecurityPolicyApplyStatus.NoOp, wrote: false);
        }

        if (_templateStore is null)
        {
            return Result(
                changes,
                SecurityPolicyApplyStatus.ValidationRefused,
                wrote: false,
                SecurityPolicyValidationResult.Invalid(changes.Changes.Select(change => new SecurityPolicyValidationError(
                    SecurityPolicyValidationErrorCode.UnsupportedValue,
                    change.EntryId)).ToImmutableArray()),
                ProviderError("ApplyEventAuditOverrides", null, "E2EWriteDisabled", "This E2E provider has no write policy."));
        }

        ProviderState current;
        try
        {
            current = ReadState(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Result(changes, SecurityPolicyApplyStatus.Cancelled, wrote: false);
        }
        catch (SecurityPolicyException error)
        {
            return Result(changes, IsAccessDenied(error) ? SecurityPolicyApplyStatus.AccessDenied : SecurityPolicyApplyStatus.PartialFailure,
                wrote: false, error: error);
        }

        if (!string.Equals(changes.ExpectedRevision, current.Snapshot.Revision, StringComparison.Ordinal))
        {
            return Result(changes, SecurityPolicyApplyStatus.StaleRevision, false,
                snapshot: current.Snapshot,
                error: ProviderError("ApplyEventAuditOverrides", null, "StaleRevision", "The policy changed after it was read."));
        }

        if (current.Template is null || current.TemplateError is not null)
        {
            SecurityPolicyException error = current.TemplateError ?? ProviderError(
                "ReadEventAuditOverrides",
                null,
                "TemplateUnavailable",
                "The local security-template override source could not be read.");
            return Result(changes, IsAccessDenied(error) ? SecurityPolicyApplyStatus.AccessDenied : SecurityPolicyApplyStatus.ValidationRefused,
                false,
                SecurityPolicyValidationResult.Invalid(MissingEntryValidation(changes)),
                error,
                current.Snapshot);
        }

        SecurityPolicyValidationResult validation = ValidateChanges(changes, current.Template);
        if (!validation.IsValid)
        {
            return Result(changes, SecurityPolicyApplyStatus.ValidationRefused, false, validation,
                ProviderError("ValidateEventAuditOverrides", null, "InvalidChangeSet", "One or more audit changes are invalid."),
                current.Snapshot);
        }

        var storeChanges = changes.Changes.Select(change => change switch
        {
            SecurityPolicySetValueChange set when SettingsById.TryGetValue(set.EntryId, out AuditSetting? setting) &&
                set.Value is SecurityPolicyEnumValue enumValue => (SecurityTemplateChange)new SecurityTemplateSetValueChange(
                    setting.TemplateKey,
                    new SecurityTemplateIntegerValue(ToTemplateValue(enumValue.ValueId))),
            SecurityPolicyRemoveValueChange remove when SettingsById.TryGetValue(remove.EntryId, out AuditSetting? setting) =>
                new SecurityTemplateRemoveValueChange(setting.TemplateKey),
            _ => throw new InvalidOperationException("Validated Basic Audit change could not be mapped to the template catalog."),
        }).ToImmutableArray();

        SecurityTemplateApplyResult storeResult;
        try
        {
            storeResult = _templateStore.Apply(
                new SecurityTemplateChangeSet(current.Template.Revision, storeChanges),
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Result(changes, SecurityPolicyApplyStatus.Cancelled, wrote: false, validation,
                ProviderError("ApplyEventAuditOverrides", null, "Cancelled", "The policy save was cancelled before it completed."),
                current.Snapshot);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            SecurityPolicyException typed = ToStoreException("ApplyEventAuditOverrides", null, error);
            return Result(changes, IsAccessDenied(typed) ? SecurityPolicyApplyStatus.AccessDenied : SecurityPolicyApplyStatus.PartialFailure,
                wrote: false, validation, typed, current.Snapshot);
        }

        SecurityPolicyApplyStatus status = MapApplyStatus(storeResult.Status);
        SecurityPolicyException? storeError = storeResult.Error is null
            ? null
            : ToStoreException("ApplyEventAuditOverrides", null, storeResult.Error);

        if (storeResult.Status is SecurityTemplateApplyStatus.Stale)
        {
            ProviderState refreshedStale = TryReadState(cancellationToken, current);
            return Result(changes, SecurityPolicyApplyStatus.StaleRevision, false, validation, storeError, refreshedStale.Snapshot);
        }

        if (!storeResult.Wrote && status is not (SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp))
        {
            return Result(changes, status, false, validation, storeError, storeResult.Snapshot is null ? current.Snapshot : null);
        }

        try
        {
            ProviderState refreshed = ReadState(cancellationToken);
            if (status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp)
            {
                SecurityPolicyException? readbackMismatch = VerifyReadback(changes, refreshed.Snapshot);
                if (readbackMismatch is not null)
                {
                    return Result(changes, SecurityPolicyApplyStatus.PartialFailure, storeResult.Wrote,
                        validation, CombineErrors(storeError, readbackMismatch), refreshed.Snapshot);
                }

                return Result(changes, status, storeResult.Wrote, validation, storeError, refreshed.Snapshot);
            }

            return Result(changes, SecurityPolicyApplyStatus.PartialFailure, storeResult.Wrote, validation, storeError, refreshed.Snapshot);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SecurityPolicyException error = ProviderError("ReadBackEventAuditOverrides", null, "ReadbackCancelled",
                "The save completed but its independent readback was cancelled.");
            return Result(changes, storeResult.Wrote ? SecurityPolicyApplyStatus.PartialFailure : SecurityPolicyApplyStatus.Cancelled,
                storeResult.Wrote, validation, CombineErrors(storeError, error), snapshot: null);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            SecurityPolicyException typed = error as SecurityPolicyException ?? ProviderError(
                "ReadBackEventAuditOverrides", null, "ReadbackFailed", "The saved policy could not be read back.", error);
            return Result(changes, storeResult.Wrote ? SecurityPolicyApplyStatus.PartialFailure : status,
                storeResult.Wrote, validation, CombineErrors(storeError, typed), snapshot: null);
        }
    }

    private static SecurityPolicyEntryReadOutcome CreatePolicyOutcome(
        AuditSetting setting,
        SecurityTemplateSnapshot? template,
        SecurityPolicyException? templateError,
        LsaAuditState? lsa,
        SecurityPolicyException? lsaError)
    {
        SecurityPolicyConfiguredValue configured;
        SecurityPolicyException? configuredError = null;
        SecurityPolicyEntryReadStatus? configuredStatus = null;
        if (templateError is not null || template is null)
        {
            configuredError = templateError ?? ProviderError("ReadEventAuditOverrides", setting.Id,
                "TemplateUnavailable", "The local template source is unavailable.");
            configured = IsAccessDenied(configuredError) ? SecurityPolicyConfiguredValue.Denied : SecurityPolicyConfiguredValue.Unknown;
            configuredStatus = IsAccessDenied(configuredError) ? SecurityPolicyEntryReadStatus.Denied : SecurityPolicyEntryReadStatus.Failed;
        }
        else
        {
            SecurityTemplateEntry entry = template.Get(setting.TemplateKey);
            if (entry.ReadStatus == SecurityTemplateReadStatus.Failed)
            {
                configuredError = ToStoreException("ReadEventAuditOverride", setting.Id, entry.Error ?? new InvalidDataException("The Event Audit entry failed to read."));
                configured = IsAccessDenied(configuredError) ? SecurityPolicyConfiguredValue.Denied : SecurityPolicyConfiguredValue.Unknown;
                configuredStatus = IsAccessDenied(configuredError) ? SecurityPolicyEntryReadStatus.Denied : SecurityPolicyEntryReadStatus.Failed;
            }
            else if (entry.ReadStatus == SecurityTemplateReadStatus.Unsupported)
            {
                configuredError = ProviderError("ReadEventAuditOverride", setting.Id, "UnsupportedTemplateValue",
                    "The local template value has an unsupported encoding.");
                configured = SecurityPolicyConfiguredValue.Unknown;
                configuredStatus = SecurityPolicyEntryReadStatus.Unsupported;
            }
            else if (!entry.OverridePresent)
            {
                configured = SecurityPolicyConfiguredValue.NotConfigured;
            }
            else if (entry.Value is SecurityTemplateIntegerValue integer && TryFromTemplateValue(integer.Value, out string? valueId))
            {
                configured = SecurityPolicyConfiguredValue.Configured(new SecurityPolicyEnumValue(valueId!));
            }
            else
            {
                configuredError = ProviderError("DecodeEventAuditOverride", setting.Id, "UnknownEventAuditValue",
                    "The local Event Audit value is not one of the four supported choices.");
                configured = SecurityPolicyConfiguredValue.Unknown;
                configuredStatus = SecurityPolicyEntryReadStatus.Unsupported;
            }
        }

        SecurityPolicyEffectiveValue effective;
        SecurityPolicyEntryReadStatus? effectiveStatus = null;
        SecurityPolicyException? effectiveError = lsaError;
        if (lsaError is not null || lsa is null)
        {
            effective = lsaError is not null && IsAccessDenied(lsaError)
                ? SecurityPolicyEffectiveValue.Denied
                : SecurityPolicyEffectiveValue.Unknown;
            effectiveStatus = lsaError is not null && IsAccessDenied(lsaError)
                ? SecurityPolicyEntryReadStatus.Denied
                : SecurityPolicyEntryReadStatus.Failed;
        }
        else if (setting.LsaIndex >= lsa.EventOptions.Length)
        {
            effective = SecurityPolicyEffectiveValue.Unknown;
            effectiveError = ProviderError("MapLsaAuditEvent", setting.Id, "AuditEventIndexUnavailable",
                "The local LSA information did not include this captured audit event index.");
            effectiveStatus = SecurityPolicyEntryReadStatus.Unknown;
        }
        else if (!TryFromLsaValue(lsa.EventOptions[setting.LsaIndex], out string? effectiveId))
        {
            effective = SecurityPolicyEffectiveValue.Unknown;
            effectiveError = ProviderError("MapLsaAuditEvent", setting.Id, "UnknownLsaAuditOption",
                "The local LSA information returned an unsupported audit option value.");
            effectiveStatus = SecurityPolicyEntryReadStatus.Unknown;
        }
        else
        {
            effective = SecurityPolicyEffectiveValue.Available(new SecurityPolicyEnumValue(effectiveId!));
        }

        SecurityPolicyException? error = CombineErrors(configuredError, effectiveError);
        SecurityPolicyEntryReadStatus status = CombineStatus(configuredStatus, effectiveStatus);
        var definition = new SecurityPolicyEntryDefinition(
            setting.Id,
            SecurityPolicyValueKind.Enum,
            new SecurityPolicyEnumConstraint(AllowedValues));
        var entrySnapshot = new SecurityPolicyEntrySnapshot(definition, configured, effective);
        return new SecurityPolicyEntryReadOutcome(setting.Id, status, entrySnapshot, error);
    }

    private static SecurityPolicyEntryReadOutcome CreateAuditingModeOutcome(LsaAuditState? lsa, SecurityPolicyException? lsaError)
    {
        SecurityPolicyEffectiveValue effective = lsa is not null
            ? SecurityPolicyEffectiveValue.Available(new SecurityPolicyBooleanValue(lsa.AuditingMode))
            : lsaError is not null && IsAccessDenied(lsaError)
                ? SecurityPolicyEffectiveValue.Denied
                : SecurityPolicyEffectiveValue.Unknown;
        SecurityPolicyEntryReadStatus status = lsa is not null
            ? SecurityPolicyEntryReadStatus.Read
            : lsaError is not null && IsAccessDenied(lsaError)
                ? SecurityPolicyEntryReadStatus.Denied
                : SecurityPolicyEntryReadStatus.Failed;
        SecurityPolicyException? warning = lsa is { AuditingMode: false }
            ? ProviderError("AuditModeDisabled", AuditingModeEntryId, "AuditingModeDisabled",
                "LSA reports that auditing is disabled; the event options below are reported as native values.")
            : lsaError;
        return MetadataOutcome(
            AuditingModeEntryId,
            SecurityPolicyValueKind.Boolean,
            SecurityPolicyConfiguredValue.NotApplicable,
            effective,
            status,
            warning);
    }

    private static SecurityPolicyEntryReadOutcome CreateLegacyOverrideOutcome(
        SecurityTemplateSnapshot? template,
        SecurityPolicyException? templateError,
        LegacyOverrideState native)
    {
        SecurityPolicyConfiguredValue configured;
        SecurityPolicyException? configuredError = null;
        if (templateError is not null || template is null)
        {
            configuredError = templateError ?? ProviderError("ReadLegacyAuditOverride", LegacyPolicyOverrideEntryId,
                "TemplateUnavailable", "The local template source is unavailable.");
            configured = IsAccessDenied(configuredError) ? SecurityPolicyConfiguredValue.Denied : SecurityPolicyConfiguredValue.Unknown;
        }
        else
        {
            SecurityTemplateEntry entry = template.Get(SecurityTemplateSettingKey.RegistryValue(LegacyPolicyOverrideRegistryName));
            if (entry.ReadStatus == SecurityTemplateReadStatus.Failed)
            {
                configuredError = ToStoreException("ReadLegacyAuditOverride", LegacyPolicyOverrideEntryId,
                    entry.Error ?? new InvalidDataException("The template registry entry failed to read."));
                configured = IsAccessDenied(configuredError) ? SecurityPolicyConfiguredValue.Denied : SecurityPolicyConfiguredValue.Unknown;
            }
            else if (!entry.OverridePresent)
            {
                configured = SecurityPolicyConfiguredValue.NotConfigured;
            }
            else if (entry.Value is SecurityTemplateRegistryValue { Kind: SecurityTemplateRegistryValueKind.Dword, DwordValue: uint value })
            {
                configured = SecurityPolicyConfiguredValue.Configured(new SecurityPolicyBooleanValue(value != 0));
            }
            else
            {
                configuredError = ProviderError("DecodeLegacyAuditOverride", LegacyPolicyOverrideEntryId,
                    "UnsupportedTemplateValue", "The local legacy-audit override has an unsupported value.");
                configured = SecurityPolicyConfiguredValue.Unknown;
            }
        }

        SecurityPolicyEffectiveValue effective = native.Error is not null
            ? IsAccessDenied(native.Error) ? SecurityPolicyEffectiveValue.Denied : SecurityPolicyEffectiveValue.Unknown
            : native.ValuePresent
                ? SecurityPolicyEffectiveValue.Available(new SecurityPolicyBooleanValue(native.Value != 0))
                : SecurityPolicyEffectiveValue.Unknown;
        SecurityPolicyEntryReadStatus status = native.Error is not null
            ? IsAccessDenied(native.Error) ? SecurityPolicyEntryReadStatus.Denied : SecurityPolicyEntryReadStatus.Failed
            : native.ValuePresent ? SecurityPolicyEntryReadStatus.Read : SecurityPolicyEntryReadStatus.Unknown;
        SecurityPolicyException? effectiveError = native.Error ?? (!native.ValuePresent
            ? ProviderError("ReadLegacyAuditOverride", LegacyPolicyOverrideEntryId, "RegistryValueAbsent",
                "The local registry value is absent; no explicit native override value was observed.")
            : native.Value != 0
                ? ProviderError("LegacyAuditPolicyIgnored", LegacyPolicyOverrideEntryId, "LegacyAuditPolicyIgnored",
                    "SCENoApplyLegacyAuditPolicy is nonzero; advanced audit subcategories may supersede these legacy category values.")
                : null);

        return MetadataOutcome(
            LegacyPolicyOverrideEntryId,
            SecurityPolicyValueKind.Boolean,
            configured,
            effective,
            CombineStatus(
                configured.Status == SecurityPolicyConfiguredValueStatus.Denied ? SecurityPolicyEntryReadStatus.Denied :
                configured.Status == SecurityPolicyConfiguredValueStatus.Unknown ? SecurityPolicyEntryReadStatus.Failed : null,
                status),
            CombineErrors(configuredError, effectiveError));
    }

    private static SecurityPolicyEntryReadOutcome MetadataOutcome(
        string id,
        SecurityPolicyValueKind kind,
        SecurityPolicyConfiguredValue configured,
        SecurityPolicyEffectiveValue effective,
        SecurityPolicyEntryReadStatus status,
        SecurityPolicyException? error) => new(
            id,
            status,
            new SecurityPolicyEntrySnapshot(
                new SecurityPolicyEntryDefinition(id, kind, SecurityPolicyUnconstrainedValue.Instance),
                configured,
                effective),
            error);

    private SecurityPolicyApplyResult Result(
        SecurityPolicyChangeSet changes,
        SecurityPolicyApplyStatus status,
        bool wrote,
        SecurityPolicyValidationResult? validation = null,
        SecurityPolicyException? error = null,
        SecurityPolicyFamilySnapshot? snapshot = null)
    {
        ImmutableArray<string> entryIds = changes.Changes.IsDefault
            ? ImmutableArray<string>.Empty
            : changes.Changes.Select(change => change.EntryId).ToImmutableArray();
        SecurityPolicyOperationStatus operationStatus = status switch
        {
            SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp => SecurityPolicyOperationStatus.Completed,
            SecurityPolicyApplyStatus.Cancelled or SecurityPolicyApplyStatus.ValidationRefused or
                SecurityPolicyApplyStatus.StaleRevision or SecurityPolicyApplyStatus.AccessDenied => SecurityPolicyOperationStatus.NotStarted,
            _ => SecurityPolicyOperationStatus.Failed,
        };
        var operations = entryIds.IsEmpty && status == SecurityPolicyApplyStatus.NoOp
            ? ImmutableArray<SecurityPolicyApplyOperation>.Empty
            : ImmutableArray.Create(new SecurityPolicyApplyOperation(
                "ApplyEventAuditOverrides",
                entryIds,
                operationStatus,
                error?.NativeErrorCode));
        return new SecurityPolicyApplyResult(
            Family,
            changes.Target,
            status,
            wrote,
            validation,
            operations,
            snapshot is null ? ImmutableArray<SecurityPolicyFamilySnapshot>.Empty : ImmutableArray.Create(snapshot),
            error);
    }

    private SecurityPolicyValidationResult ValidateRequest(SecurityPolicyChangeSet changes)
    {
        var errors = ImmutableArray.CreateBuilder<SecurityPolicyValidationError>();
        if (changes.Family != Family)
        {
            errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidEntryId));
        }

        if (changes.Target != SecurityPolicyTarget.LocalMachine)
        {
            errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidTarget));
        }

        if (string.IsNullOrWhiteSpace(changes.ExpectedRevision) || changes.Changes.IsDefault)
        {
            errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidRevision));
        }

        return errors.Count == 0 ? SecurityPolicyValidationResult.Valid : SecurityPolicyValidationResult.Invalid(errors.ToImmutable());
    }

    private static SecurityPolicyValidationResult ValidateChanges(
        SecurityPolicyChangeSet changes,
        SecurityTemplateSnapshot template)
    {
        var errors = ImmutableArray.CreateBuilder<SecurityPolicyValidationError>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (SecurityPolicyEntryChange change in changes.Changes)
        {
            if (change is null)
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.MissingEntry));
                continue;
            }

            if (!seen.Add(change.EntryId))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.DuplicateEntry, change.EntryId));
                continue;
            }

            if (!SettingsById.TryGetValue(change.EntryId, out AuditSetting? setting))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidEntryId, change.EntryId));
                continue;
            }

            SecurityTemplateEntry templateEntry = template.Get(setting.TemplateKey);
            if (templateEntry.ReadStatus != SecurityTemplateReadStatus.Read)
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, change.EntryId));
                continue;
            }

            if (change is SecurityPolicyRemoveValueChange)
            {
                continue;
            }

            if (change is not SecurityPolicySetValueChange set || set.Value is not SecurityPolicyEnumValue choice)
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ValueTypeMismatch, change.EntryId));
                continue;
            }

            if (!AllowedValues.Contains(choice.ValueId, StringComparer.Ordinal))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ConstraintViolation, change.EntryId));
            }
        }

        return errors.Count == 0 ? SecurityPolicyValidationResult.Valid : SecurityPolicyValidationResult.Invalid(errors.ToImmutable());
    }

    private ProviderState TryReadState(CancellationToken cancellationToken, ProviderState fallback)
    {
        try
        {
            return ReadState(cancellationToken);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            SecurityPolicyException typed = error as SecurityPolicyException ?? ProviderError(
                "ReadBackEventAuditOverrides", null, "ReadbackFailed", "The policy could not be refreshed after the stale result.", error);
            return fallback with { Snapshot = FailedSnapshot(typed) };
        }
    }

    private SecurityPolicyFamilySnapshot FailedSnapshot(SecurityPolicyException error)
    {
        ImmutableArray<SecurityPolicyEntryReadOutcome> outcomes = Settings.Select(setting => new SecurityPolicyEntryReadOutcome(
                setting.Id,
                IsAccessDenied(error) ? SecurityPolicyEntryReadStatus.Denied : SecurityPolicyEntryReadStatus.Failed,
                Error: error))
            .ToImmutableArray();
        return new SecurityPolicyFamilySnapshot(Family, SecurityPolicyTarget.LocalMachine,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(error.Operation + error.NativeErrorCode?.Code))),
            DateTimeOffset.UtcNow,
            outcomes);
    }

    private static ImmutableArray<SecurityPolicyValidationError> MissingEntryValidation(SecurityPolicyChangeSet changes) =>
        changes.Changes.Select(change => new SecurityPolicyValidationError(
            SecurityPolicyValidationErrorCode.MissingEntry,
            change.EntryId)).ToImmutableArray();

    private static SecurityPolicyException? VerifyReadback(
        SecurityPolicyChangeSet changes,
        SecurityPolicyFamilySnapshot snapshot)
    {
        foreach (SecurityPolicyEntryChange change in changes.Changes)
        {
            SecurityPolicyEntryReadOutcome? outcome = snapshot.Entries.FirstOrDefault(item =>
                string.Equals(item.EntryId, change.EntryId, StringComparison.Ordinal));
            bool matches = outcome?.Entry is { } entry && change switch
            {
                SecurityPolicySetValueChange { Value: SecurityPolicyEnumValue desired } =>
                    entry.Configured.Status == SecurityPolicyConfiguredValueStatus.Configured &&
                    entry.Configured.Value is SecurityPolicyEnumValue actual &&
                    string.Equals(actual.ValueId, desired.ValueId, StringComparison.Ordinal),
                SecurityPolicyRemoveValueChange => entry.Configured.Status == SecurityPolicyConfiguredValueStatus.NotConfigured,
                _ => false,
            };
            if (!matches)
            {
                return ProviderError(
                    "VerifyEventAuditOverrideReadback",
                    change.EntryId,
                    "ReadbackMismatch",
                    "The local Event Audit override did not match the requested change after the save.");
            }
        }

        return null;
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
        if (first is null)
        {
            return second;
        }

        if (second is null)
        {
            return first;
        }

        SecurityPolicyException primary = IsAccessDenied(first)
            ? first
            : IsAccessDenied(second)
                ? second
                : first;

        return new SecurityPolicyException(
            SecurityPolicyFamily.BasicAudit,
            "ReadBasicAuditSources",
            primary.EntryId ?? first.EntryId ?? second.EntryId,
            primary.NativeErrorCode ?? first.NativeErrorCode ?? second.NativeErrorCode,
            "The configured and native Basic Audit sources returned separate outcomes.",
            new AggregateException(first, second));
    }

    private static bool IsAccessDenied(SecurityPolicyException error)
    {
        if (error.NativeErrorCode is { Kind: SecurityPolicyNativeErrorKind.Win32, Code: var win32Code } &&
            uint.TryParse(win32Code, NumberStyles.None, CultureInfo.InvariantCulture, out uint code) &&
            code is 5 or 1314)
        {
            return true;
        }

        if (error.InnerException is LsaNativeStatusException { NtStatus: 0xC0000022 or 0xC0000061 } nativeStatus)
        {
            return nativeStatus.Win32Error is 5 or 1314;
        }

        return error.NativeErrorCode is { Kind: SecurityPolicyNativeErrorKind.Provider, Code: "AccessDenied" } ||
            error.InnerException is UnauthorizedAccessException or SecurityException;
    }

    private static SecurityPolicyException ToStoreException(string operation, string? entryId, Exception error)
    {
        if (error is SecurityPolicyException policyError)
        {
            return new SecurityPolicyException(SecurityPolicyFamily.BasicAudit, policyError.Operation, entryId ?? policyError.EntryId,
                policyError.NativeErrorCode, policyError.Message, policyError.InnerException ?? policyError);
        }

        (SecurityPolicyNativeErrorKind kind, string code) = error switch
        {
            GpoStoreException { Win32Error: not 0 } storeError =>
                (SecurityPolicyNativeErrorKind.Win32, storeError.Win32Error.ToString(CultureInfo.InvariantCulture)),
            GpoStoreException storeError => (SecurityPolicyNativeErrorKind.Provider, storeError.Reason.ToString()),
            UnauthorizedAccessException => (SecurityPolicyNativeErrorKind.Win32, "5"),
            SecurityException => (SecurityPolicyNativeErrorKind.Win32, "5"),
            _ => (SecurityPolicyNativeErrorKind.HResult, error.HResult.ToString("X8", CultureInfo.InvariantCulture)),
        };
        return new SecurityPolicyException(SecurityPolicyFamily.BasicAudit, operation, entryId,
            new SecurityPolicyNativeErrorCode(kind, code),
            $"{operation} failed.", error);
    }

    private static SecurityPolicyException ProviderError(
        string operation,
        string? entryId,
        string code,
        string message,
        Exception? inner = null) =>
        new(SecurityPolicyFamily.BasicAudit, operation, entryId,
            new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, code), message, inner);

    private static SecurityPolicyException LsaError(string operation, uint status, string message, string? entryId = null)
    {
        uint win32 = LsaNtStatusToWinError(status);
        return new SecurityPolicyException(
            SecurityPolicyFamily.BasicAudit,
            operation,
            entryId,
            new SecurityPolicyNativeErrorCode(
                SecurityPolicyNativeErrorKind.Win32,
                win32.ToString(CultureInfo.InvariantCulture)),
            message,
            new LsaNativeStatusException(status, win32));
    }

    private static void ValidateRequest(SecurityPolicyReadRequest request)
    {
        if (request.Family != SecurityPolicyFamily.BasicAudit)
        {
            throw ProviderError("ValidateReadRequest", null, "FamilyMismatch", "The read request family does not match Basic Audit.");
        }

        if (request.Target != SecurityPolicyTarget.LocalMachine)
        {
            throw ProviderError("ValidateReadRequest", null, "TargetNotSupported", "Basic Audit supports only the local machine.");
        }
    }

    private static LsaAuditState ReadLsaAuditState(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var attributes = new LsaObjectAttributes { Length = (uint)Marshal.SizeOf<LsaObjectAttributes>() };
        IntPtr policyHandle = IntPtr.Zero;
        IntPtr information = IntPtr.Zero;
        LsaAuditState? result = null;
        Exception? failure = null;

        try
        {
            uint status = LsaOpenPolicy(IntPtr.Zero, ref attributes, PolicyViewAuditInformation, out policyHandle);
            if (status != 0)
            {
                throw LsaError("LsaOpenPolicy", status, "Opening the local LSA policy for audit read failed.");
            }

            if (policyHandle == IntPtr.Zero)
            {
                throw ProviderError("LsaOpenPolicy", null, "UnexpectedNullHandle", "LsaOpenPolicy succeeded without a policy handle.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            status = LsaQueryInformationPolicy(policyHandle, PolicyAuditEventsInformation, out information);
            if (status != 0)
            {
                throw LsaError("LsaQueryInformationPolicy", status, "Reading local LSA audit events failed.");
            }

            if (information == IntPtr.Zero)
            {
                throw ProviderError("LsaQueryInformationPolicy", null, "UnexpectedNullBuffer", "The LSA query returned no information buffer.");
            }

            PolicyAuditEventsInfo native = Marshal.PtrToStructure<PolicyAuditEventsInfo>(information);
            if (native.MaximumAuditEventCount > MaximumAuditEventCount)
            {
                throw ProviderError("DecodeLsaAuditEvents", null, "InvalidAuditEventCount", "The LSA audit event count exceeds the supported read bound.");
            }

            if (native.MaximumAuditEventCount > 0 && native.EventAuditingOptions == IntPtr.Zero)
            {
                throw ProviderError("DecodeLsaAuditEvents", null, "UnexpectedNullOptions", "The LSA audit event array is missing.");
            }

            var options = ImmutableArray.CreateBuilder<uint>((int)native.MaximumAuditEventCount);
            for (int index = 0; index < native.MaximumAuditEventCount; index++)
            {
                options.Add(unchecked((uint)Marshal.ReadInt32(native.EventAuditingOptions, index * sizeof(uint))));
            }

            result = new LsaAuditState(native.AuditingMode != 0, options.ToImmutable());
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            failure = error;
        }
        finally
        {
            if (information != IntPtr.Zero)
            {
                uint freeStatus = LsaFreeMemory(information);
                if (freeStatus != 0)
                {
                    failure = CombineNativeCleanupFailure(failure,
                        LsaError("LsaFreeMemory", freeStatus, "Freeing the LSA audit information failed."));
                }
            }

            if (policyHandle != IntPtr.Zero)
            {
                uint closeStatus = LsaClose(policyHandle);
                if (closeStatus != 0)
                {
                    failure = CombineNativeCleanupFailure(failure,
                        LsaError("LsaClose", closeStatus, "Closing the local LSA policy handle failed."));
                }
            }
        }

        if (failure is not null)
        {
            throw failure;
        }

        return result ?? throw ProviderError("LsaQueryInformationPolicy", null, "UnexpectedNullResult", "The LSA audit query returned no decoded result.");
    }

    private static Exception CombineNativeCleanupFailure(Exception? prior, SecurityPolicyException cleanup)
    {
        if (prior is null)
        {
            return cleanup;
        }

        return new SecurityPolicyException(
            SecurityPolicyFamily.BasicAudit,
            "ReleaseLsaAuditResources",
            null,
            prior is SecurityPolicyException priorPolicy ? priorPolicy.NativeErrorCode : cleanup.NativeErrorCode,
            "The LSA read and native resource release both failed.",
            new AggregateException(prior, cleanup));
    }

    private static LegacyOverrideState ReadLegacyPolicyOverride()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(LegacyPolicyOverrideRegistryPath, writable: false);
            if (key is null || !key.GetValueNames().Any(name =>
                    string.Equals(name, LegacyPolicyOverrideRegistryValue, StringComparison.OrdinalIgnoreCase)))
            {
                return new LegacyOverrideState(false, 0, null);
            }

            if (key.GetValueKind(LegacyPolicyOverrideRegistryValue) != RegistryValueKind.DWord ||
                key.GetValue(LegacyPolicyOverrideRegistryValue, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not int value)
            {
                return new LegacyOverrideState(false, 0, ProviderError(
                    "ReadLegacyAuditOverride",
                    LegacyPolicyOverrideEntryId,
                    "InvalidRegistryValue",
                    "SCENoApplyLegacyAuditPolicy is present but is not a DWORD."));
            }

            return new LegacyOverrideState(true, unchecked((uint)value), null);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return new LegacyOverrideState(false, 0, ProviderError(
                "ReadLegacyAuditOverride",
                LegacyPolicyOverrideEntryId,
                error is UnauthorizedAccessException or SecurityException ? "AccessDenied" : "RegistryReadFailed",
                "The local SCENoApplyLegacyAuditPolicy value could not be read.",
                error));
        }
    }

    private static string CreateRevision(
        SecurityTemplateSnapshot? template,
        SecurityPolicyException? templateError,
        LsaAuditState? lsa,
        SecurityPolicyException? lsaError,
        LegacyOverrideState legacyOverride)
    {
        var fields = new List<string>
        {
            template?.Revision ?? "template-unavailable",
            templateError?.Operation ?? string.Empty,
            templateError?.NativeErrorCode?.Code ?? string.Empty,
            lsa?.AuditingMode.ToString(CultureInfo.InvariantCulture) ?? "lsa-unavailable",
            legacyOverride.ValuePresent ? "legacy-present" : "legacy-absent",
            legacyOverride.Value.ToString(CultureInfo.InvariantCulture),
            legacyOverride.Error?.Operation ?? string.Empty,
            legacyOverride.Error?.NativeErrorCode?.Code ?? string.Empty,
            lsaError?.Operation ?? string.Empty,
            lsaError?.NativeErrorCode?.Code ?? string.Empty,
        };
        if (lsa is not null)
        {
            fields.AddRange(lsa.EventOptions.Select(value => value.ToString(CultureInfo.InvariantCulture)));
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("|", fields))));
    }

    private static bool TryFromTemplateValue(ulong value, out string? choice)
    {
        choice = value switch
        {
            0 => "none",
            1 => "success",
            2 => "failure",
            3 => "both",
            _ => null,
        };
        return choice is not null;
    }

    private static bool TryFromLsaValue(uint value, out string? choice)
    {
        choice = value switch
        {
            0 => "none",
            1 => "success",
            2 => "failure",
            3 => "both",
            _ => null,
        };
        return choice is not null;
    }

    private static ulong ToTemplateValue(string choice) => choice switch
    {
        "none" => 0,
        "success" => 1,
        "failure" => 2,
        "both" => 3,
        _ => throw new ArgumentOutOfRangeException(nameof(choice)),
    };

    private sealed record AuditSetting(
        string Id,
        string TemplateName,
        int LsaIndex,
        string ClassicCaption,
        string ResourceKey)
    {
        public SecurityTemplateSettingKey TemplateKey { get; } = SecurityTemplateSettingKey.EventAudit(TemplateName);
    }

    private sealed record LsaAuditState(bool AuditingMode, ImmutableArray<uint> EventOptions);

    private sealed record LegacyOverrideState(bool ValuePresent, uint Value, SecurityPolicyException? Error);

    private sealed class LsaNativeStatusException(uint ntStatus, uint win32Error)
        : Exception($"LSA returned NTSTATUS 0x{ntStatus:X8} (Win32 {win32Error.ToString(CultureInfo.InvariantCulture)}).")
    {
        public uint NtStatus { get; } = ntStatus;

        public uint Win32Error { get; } = win32Error;
    }

    private sealed record ProviderState(
        SecurityTemplateSnapshot? Template,
        SecurityPolicyException? TemplateError,
        LsaAuditState? Lsa,
        SecurityPolicyException? LsaError,
        LegacyOverrideState LegacyOverride,
        SecurityPolicyFamilySnapshot Snapshot);

    [StructLayout(LayoutKind.Sequential)]
    private struct LsaObjectAttributes
    {
        public uint Length;
        public IntPtr RootDirectory;
        public IntPtr ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor;
        public IntPtr SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PolicyAuditEventsInfo
    {
        public byte AuditingMode;
        public IntPtr EventAuditingOptions;
        public uint MaximumAuditEventCount;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint LsaOpenPolicy(
        IntPtr systemName,
        ref LsaObjectAttributes objectAttributes,
        uint desiredAccess,
        out IntPtr policyHandle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint LsaQueryInformationPolicy(
        IntPtr policyHandle,
        int informationClass,
        out IntPtr buffer);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint LsaFreeMemory(IntPtr buffer);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint LsaClose(IntPtr policyHandle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint LsaNtStatusToWinError(uint status);
}
