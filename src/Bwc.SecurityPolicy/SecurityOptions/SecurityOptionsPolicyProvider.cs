using System.Collections.Immutable;
using System.ComponentModel;
using System.Globalization;
using System.Security;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Bwc.Gpo.SecurityTemplates;
using Bwc.Gpo.Store;

namespace Bwc.SecurityPolicy.SecurityOptions;

/// <summary>A read or failure from an independent native effective-value source.</summary>
public sealed record SecurityOptionsEffectiveObservation(
    SecurityPolicyEffectiveValue Value,
    SecurityPolicyException? Error = null);

#if BWC_E2E
/// <summary>Explicit E2E-only native-value substitution for a sandbox-backed Security Options provider.</summary>
public interface ISecurityOptionsEffectiveReaderForE2E
{
    SecurityOptionsEffectiveObservation Read(SecurityOptionsSetting setting, CancellationToken cancellationToken);
}
#endif

/// <summary>Reads all captured Security Options and edits only their local Machine GPO template overrides.</summary>
public sealed class SecurityOptionsPolicyProvider : ISecurityPolicyProvider
{
    private static readonly ImmutableArray<SecurityOptionsSetting> Settings = SecurityOptionsCatalog.Load();
    private static readonly ImmutableDictionary<string, SecurityOptionsSetting> SettingsById =
        Settings.ToImmutableDictionary(setting => setting.EntryId, StringComparer.OrdinalIgnoreCase);
    private readonly SecurityTemplateStore? _templateStore;
    private readonly SecurityOptionsNativeReader _nativeReader = new();
#if BWC_E2E
    private readonly ISecurityOptionsEffectiveReaderForE2E? _effectiveReaderForE2E;

    /// <summary>Creates a native-read provider without a local GPO write store.</summary>
    public SecurityOptionsPolicyProvider()
    {
    }

    /// <summary>Creates a provider whose template writes are confined to an explicit sandbox GPO policy.</summary>
    public SecurityOptionsPolicyProvider(
        SandboxGpoStorePolicy sandboxPolicy,
        GpoStoreOptions? options = null,
        ISecurityOptionsEffectiveReaderForE2E? effectiveReader = null)
    {
        ArgumentNullException.ThrowIfNull(sandboxPolicy);
        _templateStore = new SecurityTemplateStore(sandboxPolicy, options);
        _effectiveReaderForE2E = effectiveReader;
    }
#else
    /// <summary>Creates a provider for the local Machine GPO and independent native effective sources.</summary>
    public SecurityOptionsPolicyProvider()
    {
        _templateStore = new SecurityTemplateStore(new SystemGpoStorePolicy());
    }
#endif

    /// <inheritdoc />
    public SecurityPolicyFamily Family => SecurityPolicyFamily.SecurityOptions;

    /// <summary>The captured 100 Registry Values and 6 System Access rows in classic order.</summary>
    public static ImmutableArray<SecurityOptionsSetting> SupportedSettings => Settings;

    /// <summary>Returns whether an entry ID is one of the 106 captured rows.</summary>
    public static bool IsPolicyEntry(string entryId) => SettingsById.ContainsKey(entryId);

    /// <summary>Gets a captured row by its stable entry ID.</summary>
    public static SecurityOptionsSetting GetSetting(string entryId) => SettingsById.TryGetValue(entryId, out SecurityOptionsSetting? setting)
        ? setting
        : throw new KeyNotFoundException($"No captured Security Options row maps entry ID '{entryId}'.");

    /// <summary>Gets the stable entry ID for one captured subsection and native key.</summary>
    public static string GetEntryId(SecurityTemplateSection section, string nativeName)
    {
        SecurityTemplateSettingKey key = section switch
        {
            SecurityTemplateSection.RegistryValues => SecurityTemplateSettingKey.RegistryValue(nativeName.Replace('/', '\\')),
            SecurityTemplateSection.SystemAccess => SecurityTemplateSettingKey.SystemAccess(nativeName),
            _ => throw new ArgumentOutOfRangeException(nameof(section), section, "Security Options only uses Registry Values and System Access."),
        };
        if (!SettingsById.ContainsKey(key.EntryId))
        {
            throw new KeyNotFoundException($"The setting '{nativeName}' is outside the captured Security Options rows.");
        }

        return key.EntryId;
    }

    /// <summary>Gets the captured English fallback caption for a row.</summary>
    public static string GetDisplayName(string entryId) => GetSetting(entryId).Caption;

    /// <summary>Gets the runtime resource key for a row caption.</summary>
    public static string GetDisplayNameResourceKey(string entryId) => GetSetting(entryId).CaptionResourceKey;

    /// <inheritdoc />
    public Task<SecurityPolicyFamilySnapshot> ReadAsync(
        SecurityPolicyReadRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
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
                templateError = StoreError("SecurityTemplateStore.Read", null, error);
            }
        }

        var outcomes = ImmutableArray.CreateBuilder<SecurityPolicyEntryReadOutcome>(Settings.Length);
        foreach (SecurityOptionsSetting setting in Settings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (SecurityPolicyConfiguredValue configured, SecurityPolicyException? configuredError, SecurityPolicyEntryReadStatus? configuredStatus) =
                ReadConfigured(setting, template, templateError);
            SecurityOptionsEffectiveObservation effective = ReadEffective(setting, cancellationToken);
            SecurityPolicyEntryReadOutcome outcome = CreateOutcome(setting, configured, configuredError, configuredStatus, effective);
            outcomes.Add(outcome);
        }

        string revision = template?.Revision ?? "security-options-read-only";
        var snapshot = new SecurityPolicyFamilySnapshot(
            Family,
            SecurityPolicyTarget.LocalMachine,
            revision,
            DateTimeOffset.UtcNow,
            outcomes.ToImmutable());
        return new ProviderState(template, snapshot);
    }

    private (SecurityPolicyConfiguredValue Configured, SecurityPolicyException? Error, SecurityPolicyEntryReadStatus? Status) ReadConfigured(
        SecurityOptionsSetting setting,
        SecurityTemplateSnapshot? template,
        SecurityPolicyException? templateError)
    {
        if (_templateStore is null)
        {
            return (SecurityPolicyConfiguredValue.Unknown, null, null);
        }

        if (template is null)
        {
            SecurityPolicyException? entryError = ForEntry(templateError, setting.EntryId);
            return (IsAccessDenied(entryError)
                ? SecurityPolicyConfiguredValue.Denied
                : SecurityPolicyConfiguredValue.Unknown, entryError,
                IsAccessDenied(entryError) ? SecurityPolicyEntryReadStatus.Denied : SecurityPolicyEntryReadStatus.Failed);
        }

        SecurityTemplateEntry templateEntry;
        try
        {
            templateEntry = template.Get(setting.TemplateKey);
        }
        catch (Exception error) when (error is KeyNotFoundException or ArgumentException)
        {
            SecurityPolicyException missing = ProviderError("ReadSecurityOption", setting.EntryId, "MissingCatalogEntry", error.Message, error);
            return (SecurityPolicyConfiguredValue.Unknown, missing, SecurityPolicyEntryReadStatus.Failed);
        }

        if (templateEntry.ReadStatus == SecurityTemplateReadStatus.Unsupported)
        {
            return (
                SecurityPolicyConfiguredValue.Unknown,
                ProviderError("ReadSecurityOption", setting.EntryId, "UnsupportedTemplateValue", "The local template value uses syntax outside the typed Security Options editor."),
                SecurityPolicyEntryReadStatus.Unsupported);
        }

        if (templateEntry.ReadStatus == SecurityTemplateReadStatus.Failed)
        {
            SecurityPolicyException error = StoreError("ReadSecurityOption", setting.EntryId,
                templateEntry.Error ?? new InvalidDataException("The local template value could not be read."));
            return (IsAccessDenied(error) ? SecurityPolicyConfiguredValue.Denied : SecurityPolicyConfiguredValue.Unknown,
                error,
                IsAccessDenied(error) ? SecurityPolicyEntryReadStatus.Denied : SecurityPolicyEntryReadStatus.Failed);
        }

        if (!templateEntry.OverridePresent)
        {
            return (SecurityPolicyConfiguredValue.NotConfigured, null, null);
        }

        if (templateEntry.Value is null)
        {
            return (SecurityPolicyConfiguredValue.Unknown,
                ProviderError("ReadSecurityOption", setting.EntryId, "MissingTemplateValue", "The template marks the override present but has no decoded value."),
                SecurityPolicyEntryReadStatus.Failed);
        }

        if (TryDecodeConfigured(setting, templateEntry.Value, out SecurityPolicyValue? value, out string failure))
        {
            return (SecurityPolicyConfiguredValue.Configured(value!), null, null);
        }

        return (SecurityPolicyConfiguredValue.Unknown,
            ProviderError("DecodeSecurityOption", setting.EntryId, "UnsupportedTemplateValue", failure),
            SecurityPolicyEntryReadStatus.Unsupported);
    }

    private SecurityOptionsEffectiveObservation ReadEffective(SecurityOptionsSetting setting, CancellationToken cancellationToken)
    {
#if BWC_E2E
        if (_effectiveReaderForE2E is not null)
        {
            try
            {
                return _effectiveReaderForE2E.Read(setting, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                SecurityPolicyException wrapped = ProviderError(
                    "E2EEffectiveReader.Read",
                    setting.EntryId,
                    "FixtureReadFailed",
                    "The isolated effective-value fixture could not be read.",
                    error);
                return new SecurityOptionsEffectiveObservation(SecurityPolicyEffectiveValue.Unknown, wrapped);
            }
        }
#endif
        return _nativeReader.Read(setting, cancellationToken);
    }

    private SecurityPolicyEntryReadOutcome CreateOutcome(
        SecurityOptionsSetting setting,
        SecurityPolicyConfiguredValue configured,
        SecurityPolicyException? configuredError,
        SecurityPolicyEntryReadStatus? configuredStatus,
        SecurityOptionsEffectiveObservation effective)
    {
        SecurityPolicyEntryReadStatus status = configuredStatus ?? StatusFor(effective);
        SecurityPolicyException? error = configuredError ?? effective.Error;
        var definition = new SecurityPolicyEntryDefinition(
            setting.EntryId,
            ValueKind(setting.EditorKind),
            Constraint(setting));
        var entry = new SecurityPolicyEntrySnapshot(definition, configured, effective.Value);
        return new SecurityPolicyEntryReadOutcome(setting.EntryId, status, entry, error);
    }

    private SecurityPolicyApplyResult ApplyCore(SecurityPolicyChangeSet changes, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Result(changes, SecurityPolicyApplyStatus.Cancelled, wrote: false);
        }

        if (changes.Family != Family)
        {
            return Refused(changes, SecurityPolicyValidationErrorCode.InvalidEntryId);
        }

        if (changes.Target != SecurityPolicyTarget.LocalMachine)
        {
            return Refused(changes, SecurityPolicyValidationErrorCode.InvalidTarget);
        }

        if (changes.Changes.IsDefaultOrEmpty)
        {
            return Result(changes, SecurityPolicyApplyStatus.NoOp, wrote: false);
        }

        if (_templateStore is null)
        {
            var error = ProviderError(
                "ApplySecurityOption",
                changes.Changes[0].EntryId,
                "E2EFixtureRequired",
                "Security Options writes require an explicit sandbox GPO fixture.");
            return new SecurityPolicyApplyResult(
                Family,
                changes.Target,
                SecurityPolicyApplyStatus.ValidationRefused,
                Wrote: false,
                Validation: SecurityPolicyValidationResult.Invalid(
                    changes.Changes.Select(change => new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, change.EntryId)).ToImmutableArray()),
                Error: error);
        }

        ProviderState current;
        try
        {
            current = ReadState(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return Result(changes, SecurityPolicyApplyStatus.Cancelled, wrote: false);
        }

        if (current.Template is null)
        {
            var error = ProviderError("ReadBeforeApply", changes.Changes[0].EntryId, "TemplateUnavailable", "The local GPO security template is unavailable.");
            return new SecurityPolicyApplyResult(Family, changes.Target, SecurityPolicyApplyStatus.AccessDenied, false, Error: error);
        }

        if (!string.Equals(changes.ExpectedRevision, current.Template.Revision, StringComparison.Ordinal))
        {
            return new SecurityPolicyApplyResult(
                Family,
                changes.Target,
                SecurityPolicyApplyStatus.StaleRevision,
                Wrote: false,
                RefreshedSnapshots: ImmutableArray.Create(current.Snapshot));
        }

        ImmutableArray<SecurityPolicyValidationError> validationErrors = ValidateChanges(changes, current.Template);
        if (!validationErrors.IsEmpty)
        {
            return new SecurityPolicyApplyResult(
                Family,
                changes.Target,
                SecurityPolicyApplyStatus.ValidationRefused,
                Wrote: false,
                Validation: SecurityPolicyValidationResult.Invalid(validationErrors));
        }

        var templateChanges = ImmutableArray.CreateBuilder<SecurityTemplateChange>(changes.Changes.Length);
        foreach (SecurityPolicyEntryChange change in changes.Changes)
        {
            SecurityOptionsSetting setting = SettingsById[change.EntryId];
            if (change is SecurityPolicyRemoveValueChange)
            {
                templateChanges.Add(new SecurityTemplateRemoveValueChange(setting.TemplateKey));
            }
            else if (change is SecurityPolicySetValueChange set)
            {
                templateChanges.Add(new SecurityTemplateSetValueChange(setting.TemplateKey, EncodeTemplateValue(setting, set.Value)));
            }
        }

        SecurityTemplateApplyResult applied;
        try
        {
            applied = _templateStore.Apply(
                new SecurityTemplateChangeSet(current.Template.Revision, templateChanges),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return Result(changes, SecurityPolicyApplyStatus.Cancelled, wrote: false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            SecurityPolicyException wrapped = StoreError("SecurityTemplateStore.Apply", changes.Changes[0].EntryId, error);
            return new SecurityPolicyApplyResult(Family, changes.Target, StatusForError(wrapped), false, Error: wrapped);
        }

        SecurityPolicyApplyStatus status = applied.Status switch
        {
            SecurityTemplateApplyStatus.Applied => SecurityPolicyApplyStatus.Complete,
            SecurityTemplateApplyStatus.NoOp => SecurityPolicyApplyStatus.NoOp,
            SecurityTemplateApplyStatus.Stale => SecurityPolicyApplyStatus.StaleRevision,
            SecurityTemplateApplyStatus.Cancelled => SecurityPolicyApplyStatus.Cancelled,
            SecurityTemplateApplyStatus.AccessDenied => SecurityPolicyApplyStatus.AccessDenied,
            SecurityTemplateApplyStatus.ValidationRefused => SecurityPolicyApplyStatus.ValidationRefused,
            _ => SecurityPolicyApplyStatus.PartialFailure,
        };

        var operation = new SecurityPolicyApplyOperation(
            "SecurityTemplateStore.Apply",
            changes.Changes.Select(change => change.EntryId).ToImmutableArray(),
            applied.Status is SecurityTemplateApplyStatus.Applied or SecurityTemplateApplyStatus.NoOp
                ? SecurityPolicyOperationStatus.Completed
                : applied.Wrote ? SecurityPolicyOperationStatus.Failed : SecurityPolicyOperationStatus.NotStarted,
            applied.Error is null ? null : NativeCode(applied.Error));
        SecurityPolicyException? applyError = applied.Error is null
            ? null
            : StoreError("SecurityTemplateStore.Apply", changes.Changes[0].EntryId, applied.Error);
        var validation = applied.ValidationErrors.IsEmpty
            ? SecurityPolicyValidationResult.Valid
            : SecurityPolicyValidationResult.Invalid(applied.ValidationErrors.Select(error =>
                new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, error.EntryId)).ToImmutableArray());

        ImmutableArray<SecurityPolicyFamilySnapshot> refreshed = ImmutableArray<SecurityPolicyFamilySnapshot>.Empty;
        if (applied.Snapshot is not null && applied.Status is SecurityTemplateApplyStatus.Applied or SecurityTemplateApplyStatus.NoOp or SecurityTemplateApplyStatus.Stale)
        {
            try
            {
                refreshed = ImmutableArray.Create(ReadState(cancellationToken).Snapshot);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                applyError = StoreError("ReadbackAfterApply", changes.Changes[0].EntryId, error);
                status = applied.Wrote ? SecurityPolicyApplyStatus.PartialFailure : SecurityPolicyApplyStatus.PartialFailure;
            }
        }

        return new SecurityPolicyApplyResult(
            Family,
            changes.Target,
            status,
            applied.Wrote,
            validation,
            ImmutableArray.Create(operation),
            refreshed,
            applyError);
    }

    private static ImmutableArray<SecurityPolicyValidationError> ValidateChanges(
        SecurityPolicyChangeSet changes,
        SecurityTemplateSnapshot template)
    {
        var errors = ImmutableArray.CreateBuilder<SecurityPolicyValidationError>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (SecurityPolicyEntryChange change in changes.Changes)
        {
            if (!seen.Add(change.EntryId))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.DuplicateEntry, change.EntryId));
                continue;
            }

            if (!SettingsById.TryGetValue(change.EntryId, out SecurityOptionsSetting? setting))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidEntryId, change.EntryId));
                continue;
            }

            if (change is SecurityPolicyRemoveValueChange)
            {
                if (!template.Get(setting.TemplateKey).OverridePresent)
                {
                    errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, change.EntryId));
                }

                continue;
            }

            if (change is not SecurityPolicySetValueChange set)
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, change.EntryId));
                continue;
            }

            if (!ValueMatches(setting, set.Value))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ValueTypeMismatch, change.EntryId));
                continue;
            }

            if (!ValueWithinEncoding(setting, set.Value))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ConstraintViolation, change.EntryId));
            }
        }

        return errors.ToImmutable();
    }

    private static bool ValueMatches(SecurityOptionsSetting setting, SecurityPolicyValue value) => setting.EditorKind switch
    {
        SecurityOptionsEditorKind.Boolean => value is SecurityPolicyBooleanValue,
        SecurityOptionsEditorKind.Integer => value is SecurityPolicyIntegerValue,
        SecurityOptionsEditorKind.Choice => value is SecurityPolicyEnumValue,
        SecurityOptionsEditorKind.Flags => value is SecurityPolicyIntegerValue,
        SecurityOptionsEditorKind.Multiline or SecurityOptionsEditorKind.StringList => value is SecurityPolicyStringListValue,
        SecurityOptionsEditorKind.PrincipalList => value is SecurityPolicyPrincipalListValue,
        SecurityOptionsEditorKind.SecurityDescriptor or SecurityOptionsEditorKind.String => value is SecurityPolicyStringValue,
        _ => false,
    };

    private static bool ValueWithinEncoding(SecurityOptionsSetting setting, SecurityPolicyValue value)
    {
        switch (setting.EditorKind)
        {
            case SecurityOptionsEditorKind.Boolean:
                return true;
            case SecurityOptionsEditorKind.Integer when value is SecurityPolicyIntegerValue integer:
                return integer.Value >= 0 && integer.Value <= uint.MaxValue;
            case SecurityOptionsEditorKind.Choice when value is SecurityPolicyEnumValue choice:
                return setting.Choices.Any(item => string.Equals(item.Value, choice.ValueId, StringComparison.Ordinal));
            case SecurityOptionsEditorKind.Flags when value is SecurityPolicyIntegerValue flags:
                return flags.Value >= 0 && flags.Value <= uint.MaxValue;
            case SecurityOptionsEditorKind.Multiline or SecurityOptionsEditorKind.StringList when value is SecurityPolicyStringListValue strings:
                return strings.Values.All(item => !item.Contains(',', StringComparison.Ordinal));
            case SecurityOptionsEditorKind.PrincipalList when value is SecurityPolicyPrincipalListValue principals:
                return principals.Principals.All(principal =>
                    !string.IsNullOrEmpty(principal.Sid) || !string.IsNullOrEmpty(principal.UnresolvedName)) &&
                    principals.Principals.All(principal =>
                        (principal.UnresolvedName ?? principal.Sid).IndexOf(',') < 0);
            case SecurityOptionsEditorKind.SecurityDescriptor when value is SecurityPolicyStringValue descriptor:
                return IsValidSddl(descriptor.Value);
            case SecurityOptionsEditorKind.String when value is SecurityPolicyStringValue:
                return true;
            default:
                return false;
        }
    }

    private static bool IsValidSddl(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        try
        {
            _ = new RawSecurityDescriptor(value);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (SystemException)
        {
            return false;
        }
    }

    private static SecurityTemplateValue EncodeTemplateValue(SecurityOptionsSetting setting, SecurityPolicyValue value)
    {
        if (setting.TemplateKey.Section == SecurityTemplateSection.SystemAccess)
        {
            if (setting.StorageKind == "SystemAccessString" && value is SecurityPolicyStringValue text)
            {
                return new SecurityTemplateStringValue(text.Value);
            }

            if (setting.StorageKind == "SystemAccessInteger")
            {
                ulong integer = value switch
                {
                    SecurityPolicyBooleanValue boolean => boolean.Value ? 1UL : 0UL,
                    SecurityPolicyIntegerValue number when number.Value >= 0 => checked((ulong)number.Value),
                    _ => throw new InvalidOperationException("A System Access row received an incompatible typed value."),
                };
                return new SecurityTemplateIntegerValue(integer);
            }

            throw new InvalidOperationException("The System Access row has an unsupported storage kind.");
        }

        SecurityTemplateRegistryValueKind registryKind = setting.TemplateKey.RegistryKind
            ?? throw new InvalidOperationException("A Registry Values row has no captured registry kind.");
        return setting.EditorKind switch
        {
            SecurityOptionsEditorKind.Boolean => EncodeBoolean(registryKind, (SecurityPolicyBooleanValue)value),
            SecurityOptionsEditorKind.Integer => EncodeInteger(registryKind, (SecurityPolicyIntegerValue)value),
            SecurityOptionsEditorKind.Choice => EncodeChoice(registryKind, (SecurityPolicyEnumValue)value),
            SecurityOptionsEditorKind.Flags => EncodeFlags(registryKind, (SecurityPolicyIntegerValue)value),
            SecurityOptionsEditorKind.Multiline or SecurityOptionsEditorKind.StringList =>
                SecurityTemplateRegistryValue.MultiString(((SecurityPolicyStringListValue)value).Values),
            SecurityOptionsEditorKind.PrincipalList => EncodePrincipals(registryKind, (SecurityPolicyPrincipalListValue)value),
            SecurityOptionsEditorKind.SecurityDescriptor or SecurityOptionsEditorKind.String =>
                EncodeString(registryKind, (SecurityPolicyStringValue)value),
            _ => throw new InvalidOperationException("The Security Options editor has no template encoder."),
        };
    }

    private static SecurityTemplateRegistryValue EncodeBoolean(SecurityTemplateRegistryValueKind kind, SecurityPolicyBooleanValue value) => kind switch
    {
        SecurityTemplateRegistryValueKind.Dword => SecurityTemplateRegistryValue.Dword(value.Value ? 1u : 0u),
        SecurityTemplateRegistryValueKind.Binary => SecurityTemplateRegistryValue.Binary([value.Value ? (byte)1 : (byte)0]),
        SecurityTemplateRegistryValueKind.String => SecurityTemplateRegistryValue.String(value.Value ? "1" : "0"),
        _ => throw new InvalidOperationException("The captured registry kind cannot encode a Boolean."),
    };

    private static SecurityTemplateRegistryValue EncodeInteger(SecurityTemplateRegistryValueKind kind, SecurityPolicyIntegerValue value) => kind switch
    {
        SecurityTemplateRegistryValueKind.Dword => SecurityTemplateRegistryValue.Dword(checked((uint)value.Value)),
        SecurityTemplateRegistryValueKind.String => SecurityTemplateRegistryValue.String(value.Value.ToString(CultureInfo.InvariantCulture)),
        _ => throw new InvalidOperationException("The captured registry kind cannot encode an integer."),
    };

    private static SecurityTemplateRegistryValue EncodeChoice(SecurityTemplateRegistryValueKind kind, SecurityPolicyEnumValue value) => kind switch
    {
        SecurityTemplateRegistryValueKind.Dword => SecurityTemplateRegistryValue.Dword(uint.Parse(value.ValueId, NumberStyles.None, CultureInfo.InvariantCulture)),
        SecurityTemplateRegistryValueKind.String => SecurityTemplateRegistryValue.String(value.ValueId),
        _ => throw new InvalidOperationException("The captured registry kind cannot encode a choice."),
    };

    private static SecurityTemplateRegistryValue EncodeFlags(SecurityTemplateRegistryValueKind kind, SecurityPolicyIntegerValue value) => kind switch
    {
        SecurityTemplateRegistryValueKind.Dword => SecurityTemplateRegistryValue.Dword(checked((uint)value.Value)),
        _ => throw new InvalidOperationException("The captured registry kind cannot encode a flag mask."),
    };

    private static SecurityTemplateRegistryValue EncodePrincipals(SecurityTemplateRegistryValueKind kind, SecurityPolicyPrincipalListValue value) => kind switch
    {
        SecurityTemplateRegistryValueKind.MultiString => SecurityTemplateRegistryValue.MultiString(value.Principals
            .Select(principal => !string.IsNullOrEmpty(principal.UnresolvedName) ? principal.UnresolvedName : principal.Sid)),
        _ => throw new InvalidOperationException("The captured registry kind cannot encode a principal list."),
    };

    private static SecurityTemplateRegistryValue EncodeString(SecurityTemplateRegistryValueKind kind, SecurityPolicyStringValue value) => kind switch
    {
        SecurityTemplateRegistryValueKind.String => SecurityTemplateRegistryValue.String(value.Value),
        SecurityTemplateRegistryValueKind.ExpandString => SecurityTemplateRegistryValue.ExpandString(value.Value),
        _ => throw new InvalidOperationException("The captured registry kind cannot encode a string."),
    };

    private static bool TryDecodeConfigured(
        SecurityOptionsSetting setting,
        SecurityTemplateValue stored,
        out SecurityPolicyValue? value,
        out string failure)
    {
        value = null;
        failure = "The configured template value does not match the captured typed editor and storage kind.";

        if (setting.TemplateKey.Section == SecurityTemplateSection.SystemAccess)
        {
            if (setting.StorageKind == "SystemAccessString" && stored is SecurityTemplateStringValue text)
            {
                value = new SecurityPolicyStringValue(text.Value);
                return true;
            }

            if (setting.StorageKind == "SystemAccessInteger" && stored is SecurityTemplateIntegerValue integer)
            {
                if (setting.EditorKind == SecurityOptionsEditorKind.Boolean && integer.Value is 0 or 1)
                {
                    value = new SecurityPolicyBooleanValue(integer.Value == 1);
                    return true;
                }

                if (setting.EditorKind == SecurityOptionsEditorKind.Integer && integer.Value <= uint.MaxValue)
                {
                    value = new SecurityPolicyIntegerValue((long)integer.Value);
                    return true;
                }
            }

            failure = "The System Access value uses a different typed format than its captured key.";
            return false;
        }

        if (stored is not SecurityTemplateRegistryValue registry || registry.Kind != setting.TemplateKey.RegistryKind)
        {
            failure = "The Registry Values template uses a different registry kind than the closed catalog.";
            return false;
        }

        switch (setting.EditorKind)
        {
            case SecurityOptionsEditorKind.Boolean:
                if (TryDecodeBoolean(registry, out bool boolean))
                {
                    value = new SecurityPolicyBooleanValue(boolean);
                    return true;
                }

                failure = "The Boolean value is not encoded as a supported binary, DWORD, or string 0/1 value.";
                return false;
            case SecurityOptionsEditorKind.Integer:
                if (TryDecodeInteger(registry, out long number))
                {
                    value = new SecurityPolicyIntegerValue(number);
                    return true;
                }

                failure = "The numeric value is outside the supported DWORD/string decimal encoding.";
                return false;
            case SecurityOptionsEditorKind.Choice:
                if (TryDecodeChoice(registry, out string? choice))
                {
                    value = new SecurityPolicyEnumValue(choice!);
                    return true;
                }

                failure = "The choice value does not match the captured DWORD/string encoding.";
                return false;
            case SecurityOptionsEditorKind.Flags:
                if (registry.Kind == SecurityTemplateRegistryValueKind.Dword)
                {
                    value = new SecurityPolicyIntegerValue(registry.DwordValue!.Value);
                    return true;
                }

                failure = "The flag mask is not encoded as a DWORD.";
                return false;
            case SecurityOptionsEditorKind.Multiline or SecurityOptionsEditorKind.StringList:
                if (registry.Kind == SecurityTemplateRegistryValueKind.MultiString)
                {
                    value = new SecurityPolicyStringListValue(registry.MultiStringValue);
                    return true;
                }

                failure = "The ordered text list is not encoded as a MultiString.";
                return false;
            case SecurityOptionsEditorKind.PrincipalList:
                if (registry.Kind == SecurityTemplateRegistryValueKind.MultiString)
                {
                    value = new SecurityPolicyPrincipalListValue(registry.MultiStringValue.Select(ToPrincipal).ToImmutableArray());
                    return true;
                }

                failure = "The principal list is not encoded as a MultiString.";
                return false;
            case SecurityOptionsEditorKind.SecurityDescriptor or SecurityOptionsEditorKind.String:
                if (registry.Kind is SecurityTemplateRegistryValueKind.String or SecurityTemplateRegistryValueKind.ExpandString)
                {
                    value = new SecurityPolicyStringValue(registry.Text ?? string.Empty);
                    return true;
                }

                failure = "The text or SDDL value is not encoded as a string.";
                return false;
            default:
                failure = "The captured editor has no configured-value decoder.";
                return false;
        }
    }

    private static bool TryDecodeBoolean(SecurityTemplateRegistryValue value, out bool result)
    {
        result = false;
        ulong raw;
        switch (value.Kind)
        {
            case SecurityTemplateRegistryValueKind.Dword:
                raw = value.DwordValue!.Value;
                break;
            case SecurityTemplateRegistryValueKind.Binary when value.BinaryValue.Length == 1:
                raw = value.BinaryValue[0];
                break;
            case SecurityTemplateRegistryValueKind.String when ulong.TryParse(value.Text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong parsed):
                raw = parsed;
                break;
            default:
                return false;
        }

        if (raw > 1)
        {
            return false;
        }

        result = raw == 1;
        return true;
    }

    private static bool TryDecodeInteger(SecurityTemplateRegistryValue value, out long result)
    {
        result = 0;
        switch (value.Kind)
        {
            case SecurityTemplateRegistryValueKind.Dword:
                result = value.DwordValue!.Value;
                return true;
            case SecurityTemplateRegistryValueKind.String when ulong.TryParse(value.Text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong parsed) && parsed <= long.MaxValue:
                result = (long)parsed;
                return true;
            default:
                return false;
        }
    }

    private static bool TryDecodeChoice(SecurityTemplateRegistryValue value, out string? result)
    {
        result = value.Kind switch
        {
            SecurityTemplateRegistryValueKind.Dword => value.DwordValue!.Value.ToString(CultureInfo.InvariantCulture),
            SecurityTemplateRegistryValueKind.String => value.Text,
            _ => null,
        };
        return result is not null;
    }

    private static SecurityPolicyPrincipal ToPrincipal(string value)
    {
        try
        {
            var sid = new SecurityIdentifier(value);
            return new SecurityPolicyPrincipal(sid.Value)
            {
                DisplayName = TryResolvePrincipal(sid),
            };
        }
        catch (ArgumentException)
        {
            return new SecurityPolicyPrincipal(string.Empty)
            {
                DisplayName = value,
                UnresolvedName = value,
            };
        }

    }

    private static string? TryResolvePrincipal(SecurityIdentifier sid)
    {
        try
        {
            return sid.Translate(typeof(NTAccount)).Value;
        }
        catch (Exception error) when (error is IdentityNotMappedException or SystemException)
        {
            return null;
        }
    }

    private static SecurityPolicyValueKind ValueKind(SecurityOptionsEditorKind editorKind) => editorKind switch
    {
        SecurityOptionsEditorKind.Boolean => SecurityPolicyValueKind.Boolean,
        SecurityOptionsEditorKind.Integer or SecurityOptionsEditorKind.Flags => SecurityPolicyValueKind.Integer,
        SecurityOptionsEditorKind.Choice => SecurityPolicyValueKind.Enum,
        SecurityOptionsEditorKind.Multiline or SecurityOptionsEditorKind.StringList => SecurityPolicyValueKind.StringList,
        SecurityOptionsEditorKind.PrincipalList => SecurityPolicyValueKind.PrincipalList,
        SecurityOptionsEditorKind.SecurityDescriptor or SecurityOptionsEditorKind.String => SecurityPolicyValueKind.String,
        _ => throw new ArgumentOutOfRangeException(nameof(editorKind), editorKind, "Unknown Security Options editor."),
    };

    private static SecurityPolicyValueConstraint Constraint(SecurityOptionsSetting setting) => setting.EditorKind switch
    {
        SecurityOptionsEditorKind.Boolean => SecurityPolicyUnconstrainedValue.Instance,
        SecurityOptionsEditorKind.Integer or SecurityOptionsEditorKind.Flags => new SecurityPolicyIntegerConstraint(0, uint.MaxValue),
        SecurityOptionsEditorKind.Choice => new SecurityPolicyEnumConstraint(setting.Choices.Select(choice => choice.Value).ToImmutableArray()),
        SecurityOptionsEditorKind.Multiline or SecurityOptionsEditorKind.StringList => new SecurityPolicyStringListConstraint(null, null),
        SecurityOptionsEditorKind.PrincipalList => new SecurityPolicyPrincipalListConstraint(null, null),
        SecurityOptionsEditorKind.SecurityDescriptor or SecurityOptionsEditorKind.String => new SecurityPolicyStringConstraint(null, null),
        _ => SecurityPolicyUnknownValueConstraint.Instance,
    };

    private static SecurityPolicyEntryReadStatus StatusFor(SecurityOptionsEffectiveObservation effective)
    {
        if (effective.Error is null)
        {
            return effective.Value.Availability == SecurityPolicyEffectiveValueAvailability.Unknown
                ? SecurityPolicyEntryReadStatus.Unknown
                : SecurityPolicyEntryReadStatus.Read;
        }

        return IsAccessDenied(effective.Error) ? SecurityPolicyEntryReadStatus.Denied : SecurityPolicyEntryReadStatus.Failed;
    }

    private static SecurityPolicyValidationResult Invalid(params SecurityPolicyValidationError[] errors) =>
        SecurityPolicyValidationResult.Invalid(errors.ToImmutableArray());

    private static SecurityPolicyApplyResult Refused(SecurityPolicyChangeSet changes, SecurityPolicyValidationErrorCode code)
    {
        ImmutableArray<SecurityPolicyValidationError> errors = changes.Changes.IsDefaultOrEmpty
            ? ImmutableArray.Create(new SecurityPolicyValidationError(code))
            : changes.Changes.Select(change => new SecurityPolicyValidationError(code, change.EntryId)).ToImmutableArray();
        return new SecurityPolicyApplyResult(
            SecurityPolicyFamily.SecurityOptions,
            changes.Target,
            SecurityPolicyApplyStatus.ValidationRefused,
            Wrote: false,
            Validation: SecurityPolicyValidationResult.Invalid(errors));
    }

    private static SecurityPolicyApplyResult Result(SecurityPolicyChangeSet changes, SecurityPolicyApplyStatus status, bool wrote) =>
        new(FamilyStatic(), changes.Target, status, wrote);

    private static SecurityPolicyFamily FamilyStatic() => SecurityPolicyFamily.SecurityOptions;

    private static void ValidateRequest(SecurityPolicyReadRequest request)
    {
        if (request.Family != SecurityPolicyFamily.SecurityOptions)
        {
            throw ProviderError("ValidateRequest", null, "FamilyMismatch", "The read request family does not match the Security Options provider.");
        }

        if (request.Target != SecurityPolicyTarget.LocalMachine)
        {
            throw ProviderError("ValidateRequest", null, "TargetNotSupported", "Security Options supports only the local machine.");
        }
    }

    private static SecurityPolicyException ForEntry(SecurityPolicyException? error, string entryId) => error is null
        ? ProviderError("SecurityTemplateStore.Read", entryId, "TemplateUnavailable", "The local security template could not be read.")
        : new SecurityPolicyException(error.Family, error.Operation, entryId, error.NativeErrorCode, error.Message, error.InnerException);

    private static SecurityPolicyException StoreError(string operation, string? entryId, Exception error) => error switch
    {
        SecurityPolicyException policyError => policyError,
        GpoStoreException { Win32Error: not 0 } storeError => new SecurityPolicyException(
            SecurityPolicyFamily.SecurityOptions,
            operation,
            entryId,
            new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Win32, storeError.Win32Error.ToString(CultureInfo.InvariantCulture)),
            $"{operation} failed: {storeError.Message}",
            storeError),
        _ => ProviderError(operation, entryId, ErrorCode(error), "The local security template operation failed.", error),
    };

    private static string ErrorCode(Exception error) => error switch
    {
        UnauthorizedAccessException or SecurityException => "5",
        Win32Exception win32 => win32.NativeErrorCode.ToString(CultureInfo.InvariantCulture),
        _ => error.GetType().Name,
    };

    private static SecurityPolicyNativeErrorCode? NativeCode(Exception error) => error switch
    {
        Win32Exception win32 => new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Win32, win32.NativeErrorCode.ToString(CultureInfo.InvariantCulture)),
        UnauthorizedAccessException or SecurityException => new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Win32, "5"),
        GpoStoreException { Win32Error: not 0 } storeError => new SecurityPolicyNativeErrorCode(
            SecurityPolicyNativeErrorKind.Win32,
            storeError.Win32Error.ToString(CultureInfo.InvariantCulture)),
        _ => new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, error.GetType().Name),
    };

    private static SecurityPolicyException ProviderError(string operation, string? entryId, string code, string message, Exception? inner = null) =>
        new(
            SecurityPolicyFamily.SecurityOptions,
            operation,
            entryId,
            code == "5"
                ? new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Win32, code)
                : new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, code),
            message,
            inner);

    private static bool IsAccessDenied(SecurityPolicyException? error) =>
        error?.NativeErrorCode?.Code is "5" or "AccessDenied" or "0x80041003" or "0x80070005";

    private static SecurityPolicyApplyStatus StatusForError(SecurityPolicyException error) =>
        IsAccessDenied(error) ? SecurityPolicyApplyStatus.AccessDenied : SecurityPolicyApplyStatus.PartialFailure;

    private sealed record ProviderState(SecurityTemplateSnapshot? Template, SecurityPolicyFamilySnapshot Snapshot);
}
