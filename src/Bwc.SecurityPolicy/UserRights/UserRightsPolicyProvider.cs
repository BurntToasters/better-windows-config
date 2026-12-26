using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Bwc.Gpo.SecurityTemplates;
using Bwc.Gpo.Store;

namespace Bwc.SecurityPolicy.UserRights;

/// <summary>Reads direct local LSA assignments and edits only captured Local GPO Privilege Rights overrides.</summary>
public sealed class UserRightsPolicyProvider : ISecurityPolicyProvider
{
    private const uint PolicyLookupNames = 0x00000800;
    private const uint PolicyViewLocalInformation = 0x00000001;
    private const uint StatusSuccess = 0x00000000;
    private const uint StatusNoMoreEntries = 0x8000001A;
    private const int MaximumAccountsPerRight = 16384;

    private static readonly ImmutableArray<RightSetting> Rights =
    [
        new("SeTrustedCredManAccessPrivilege", "Access Credential Manager as a trusted caller", "UserRights_SeTrustedCredManAccessPrivilege"),
        new("SeNetworkLogonRight", "Access this computer from the network", "UserRights_SeNetworkLogonRight"),
        new("SeTcbPrivilege", "Act as part of the operating system", "UserRights_SeTcbPrivilege"),
        new("SeMachineAccountPrivilege", "Add workstations to domain", "UserRights_SeMachineAccountPrivilege"),
        new("SeIncreaseQuotaPrivilege", "Adjust memory quotas for a process", "UserRights_SeIncreaseQuotaPrivilege"),
        new("SeInteractiveLogonRight", "Allow log on locally", "UserRights_SeInteractiveLogonRight"),
        new("SeRemoteInteractiveLogonRight", "Allow log on through Remote Desktop Services", "UserRights_SeRemoteInteractiveLogonRight"),
        new("SeBackupPrivilege", "Back up files and directories", "UserRights_SeBackupPrivilege"),
        new("SeChangeNotifyPrivilege", "Bypass traverse checking", "UserRights_SeChangeNotifyPrivilege"),
        new("SeSystemtimePrivilege", "Change the system time", "UserRights_SeSystemtimePrivilege"),
        new("SeTimeZonePrivilege", "Change the time zone", "UserRights_SeTimeZonePrivilege"),
        new("SeCreatePagefilePrivilege", "Create a pagefile", "UserRights_SeCreatePagefilePrivilege"),
        new("SeCreateTokenPrivilege", "Create a token object", "UserRights_SeCreateTokenPrivilege"),
        new("SeCreateGlobalPrivilege", "Create global objects", "UserRights_SeCreateGlobalPrivilege"),
        new("SeCreatePermanentPrivilege", "Create permanent shared objects", "UserRights_SeCreatePermanentPrivilege"),
        new("SeCreateSymbolicLinkPrivilege", "Create symbolic links", "UserRights_SeCreateSymbolicLinkPrivilege"),
        new("SeDebugPrivilege", "Debug programs", "UserRights_SeDebugPrivilege"),
        new("SeDenyNetworkLogonRight", "Deny access to this computer from the network", "UserRights_SeDenyNetworkLogonRight"),
        new("SeDenyBatchLogonRight", "Deny log on as a batch job", "UserRights_SeDenyBatchLogonRight"),
        new("SeDenyServiceLogonRight", "Deny log on as a service", "UserRights_SeDenyServiceLogonRight"),
        new("SeDenyInteractiveLogonRight", "Deny log on locally", "UserRights_SeDenyInteractiveLogonRight"),
        new("SeDenyRemoteInteractiveLogonRight", "Deny log on through Remote Desktop Services", "UserRights_SeDenyRemoteInteractiveLogonRight"),
        new("SeEnableDelegationPrivilege", "Enable computer and user accounts to be trusted for delegation", "UserRights_SeEnableDelegationPrivilege"),
        new("SeRemoteShutdownPrivilege", "Force shutdown from a remote system", "UserRights_SeRemoteShutdownPrivilege"),
        new("SeAuditPrivilege", "Generate security audits", "UserRights_SeAuditPrivilege"),
        new("SeImpersonatePrivilege", "Impersonate a client after authentication", "UserRights_SeImpersonatePrivilege"),
        new("SeIncreaseWorkingSetPrivilege", "Increase a process working set", "UserRights_SeIncreaseWorkingSetPrivilege"),
        new("SeIncreaseBasePriorityPrivilege", "Increase scheduling priority", "UserRights_SeIncreaseBasePriorityPrivilege"),
        new("SeLoadDriverPrivilege", "Load and unload device drivers", "UserRights_SeLoadDriverPrivilege"),
        new("SeLockMemoryPrivilege", "Lock pages in memory", "UserRights_SeLockMemoryPrivilege"),
        new("SeBatchLogonRight", "Log on as a batch job", "UserRights_SeBatchLogonRight"),
        new("SeServiceLogonRight", "Log on as a service", "UserRights_SeServiceLogonRight"),
        new("SeSecurityPrivilege", "Manage auditing and security log", "UserRights_SeSecurityPrivilege"),
        new("SeRelabelPrivilege", "Modify an object label", "UserRights_SeRelabelPrivilege"),
        new("SeSystemEnvironmentPrivilege", "Modify firmware environment values", "UserRights_SeSystemEnvironmentPrivilege"),
        new("SeDelegateSessionUserImpersonatePrivilege", "Obtain an impersonation token for another user in the same session", "UserRights_SeDelegateSessionUserImpersonatePrivilege"),
        new("SeManageVolumePrivilege", "Perform volume maintenance tasks", "UserRights_SeManageVolumePrivilege"),
        new("SeProfileSingleProcessPrivilege", "Profile single process", "UserRights_SeProfileSingleProcessPrivilege"),
        new("SeSystemProfilePrivilege", "Profile system performance", "UserRights_SeSystemProfilePrivilege"),
        new("SeUndockPrivilege", "Remove computer from docking station", "UserRights_SeUndockPrivilege"),
        new("SeAssignPrimaryTokenPrivilege", "Replace a process level token", "UserRights_SeAssignPrimaryTokenPrivilege"),
        new("SeRestorePrivilege", "Restore files and directories", "UserRights_SeRestorePrivilege"),
        new("SeShutdownPrivilege", "Shut down the system", "UserRights_SeShutdownPrivilege"),
        new("SeSyncAgentPrivilege", "Synchronize directory service data", "UserRights_SeSyncAgentPrivilege"),
        new("SeTakeOwnershipPrivilege", "Take ownership of files or other objects", "UserRights_SeTakeOwnershipPrivilege"),
    ];

    private static readonly ImmutableDictionary<string, RightSetting> RightsById =
        Rights.ToImmutableDictionary(setting => setting.EntryId, StringComparer.Ordinal);
    private static readonly ImmutableDictionary<string, RightSetting> RightsByName =
        Rights.ToImmutableDictionary(setting => setting.NativeName, StringComparer.Ordinal);

    private readonly SecurityTemplateStore? _templateStore;
#if BWC_E2E
    private readonly IUserRightsNativeReaderForE2E? _testReader;

    /// <summary>Creates a native-read provider without any write policy.</summary>
    public UserRightsPolicyProvider()
        : this(templateStore: null, testReader: null)
    {
    }

    /// <summary>Creates a provider whose GPO writes are confined to an explicit sandbox policy.</summary>
    public UserRightsPolicyProvider(SandboxGpoStorePolicy sandboxPolicy)
        : this(new SecurityTemplateStore(sandboxPolicy ?? throw new ArgumentNullException(nameof(sandboxPolicy))), null)
    {
    }

    /// <summary>Creates a sandbox provider with a deterministic E2E native enumeration reader.</summary>
    public UserRightsPolicyProvider(
        SandboxGpoStorePolicy sandboxPolicy,
        GpoStoreOptions? options,
        IUserRightsNativeReaderForE2E? testReader)
        : this(new SecurityTemplateStore(sandboxPolicy ?? throw new ArgumentNullException(nameof(sandboxPolicy)), options), testReader)
    {
    }
#else
    /// <summary>Creates a provider for this machine's Local Group Policy Object.</summary>
    public UserRightsPolicyProvider()
        : this(new SecurityTemplateStore(new SystemGpoStorePolicy()))
    {
    }
#endif

#if BWC_E2E
    private UserRightsPolicyProvider(SecurityTemplateStore? templateStore, IUserRightsNativeReaderForE2E? testReader)
    {
        _templateStore = templateStore;
        _testReader = testReader;
    }
#else
    private UserRightsPolicyProvider(SecurityTemplateStore? templateStore) => _templateStore = templateStore;
#endif

    /// <inheritdoc />
    public SecurityPolicyFamily Family => SecurityPolicyFamily.UserRights;

    /// <summary>Returns whether an entry ID is one of the 45 captured User Rights rows.</summary>
    public static bool IsPolicyEntry(string entryId) => RightsById.ContainsKey(entryId);

    /// <summary>Returns the stable entry ID for a captured native right name.</summary>
    public static string GetEntryId(string rightName) => RightsByName.TryGetValue(rightName, out RightSetting? setting)
        ? setting.EntryId
        : throw new KeyNotFoundException($"No captured User Rights entry maps native name '{rightName}'.");

    /// <summary>Returns the native name for a captured entry ID.</summary>
    public static string GetRightName(string entryId) => RightsById.TryGetValue(entryId, out RightSetting? setting)
        ? setting.NativeName
        : throw new KeyNotFoundException($"No captured User Rights entry maps ID '{entryId}'.");

    /// <summary>Returns the captured classic English caption for a policy row.</summary>
    public static string GetDisplayName(string entryId) => RightsById.TryGetValue(entryId, out RightSetting? setting)
        ? setting.Caption
        : throw new KeyNotFoundException($"No captured User Rights caption maps ID '{entryId}'.");

    /// <summary>Returns the localized resource key for a policy row.</summary>
    public static string GetDisplayNameResourceKey(string entryId) => RightsById.TryGetValue(entryId, out RightSetting? setting)
        ? setting.ResourceKey
        : throw new KeyNotFoundException($"No captured User Rights resource key maps ID '{entryId}'.");

    /// <summary>
    /// Says whether the local policy defines a right and which accounts an editor starts from. A saved list replaces the
    /// whole list, so an editor that starts from an empty list takes the right from everybody who has it now.
    /// </summary>
    public static UserRightAssignment GetAssignment(SecurityPolicyEntrySnapshot entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ImmutableArray<SecurityPolicyPrincipal>? holders = entry.Effective.Value is SecurityPolicyPrincipalListValue effective
            ? effective.Principals
            : null;
        return entry.Configured switch
        {
            { Status: SecurityPolicyConfiguredValueStatus.NotConfigured } => new(UserRightDefinition.NotDefined, holders, holders),
            { Value: SecurityPolicyPrincipalListValue configured } => new(UserRightDefinition.Defined, holders, configured.Principals),
            _ => new(UserRightDefinition.Unknown, holders, null),
        };
    }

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
                templateError = StoreError("SecurityTemplateStore.Read", null, error);
            }
        }

        // An account has many rights, and a SID of a domain that does not answer is slow to look up.
        var names = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        ImmutableDictionary<string, NativeRightResult> nativeResults = ReadNativeRights(names, cancellationToken);
        var entries = ImmutableArray.CreateBuilder<SecurityPolicyEntryReadOutcome>(Rights.Length);
        foreach (RightSetting setting in Rights)
        {
            cancellationToken.ThrowIfCancellationRequested();
            entries.Add(CreateOutcome(setting, template, templateError, nativeResults[setting.NativeName], names));
        }

        string revision = CreateRevision(template, nativeResults);
        var snapshot = new SecurityPolicyFamilySnapshot(
            Family,
            SecurityPolicyTarget.LocalMachine,
            revision,
            observedAt,
            entries.ToImmutable());
        return new ProviderState(template, templateError, nativeResults, snapshot);
    }

    private SecurityPolicyEntryReadOutcome CreateOutcome(
        RightSetting setting,
        SecurityTemplateSnapshot? template,
        SecurityPolicyException? templateError,
        NativeRightResult native,
        Dictionary<string, string?> names)
    {
        SecurityPolicyConfiguredValue configured;
        SecurityPolicyException? configuredError = null;
        bool unresolvedName = false;
        bool unsupportedTemplate = false;
        if (_templateStore is null)
        {
            configured = SecurityPolicyConfiguredValue.Unknown;
        }
        else if (template is null)
        {
            configured = IsAccessDenied(templateError) ? SecurityPolicyConfiguredValue.Denied : SecurityPolicyConfiguredValue.Unknown;
            configuredError = WithEntryId(templateError, setting.EntryId);
        }
        else
        {
            SecurityTemplateEntry templateEntry = template.Get(setting.TemplateKey);
            if (templateEntry.ReadStatus == SecurityTemplateReadStatus.Unsupported)
            {
                unsupportedTemplate = true;
                configured = SecurityPolicyConfiguredValue.Unknown;
                configuredError = ProviderError("ReadPrivilegeRightOverride", setting.EntryId, "UnsupportedTemplateValue", "The local template row has unsupported syntax and is preserved unchanged.");
            }
            else if (templateEntry.ReadStatus == SecurityTemplateReadStatus.Failed)
            {
                configuredError = StoreError("ReadPrivilegeRightOverride", setting.EntryId, templateEntry.Error ?? new InvalidDataException("The template row could not be read."));
                configured = IsAccessDenied(configuredError) ? SecurityPolicyConfiguredValue.Denied : SecurityPolicyConfiguredValue.Unknown;
            }
            else if (!templateEntry.OverridePresent)
            {
                configured = SecurityPolicyConfiguredValue.NotConfigured;
            }
            else if (templateEntry.Value is not SecurityTemplatePrincipalListValue list)
            {
                configured = SecurityPolicyConfiguredValue.Unknown;
                configuredError = ProviderError("DecodePrivilegeRightOverride", setting.EntryId, "UnexpectedTemplateValue", "The local template row is not a typed principal list.");
            }
            else
            {
                SecurityPolicyPrincipal[] principals = list.Principals.Select(principal => principal.Kind switch
                {
                    SecurityTemplatePrincipalKind.Sid => new SecurityPolicyPrincipal(principal.Value)
                    {
                        DisplayName = LookupDisplayName(new SecurityIdentifier(principal.Value), names),
                    },
                    SecurityTemplatePrincipalKind.Name => new SecurityPolicyPrincipal(string.Empty)
                    {
                        DisplayName = principal.Value,
                        UnresolvedName = principal.Value,
                    },
                    _ => throw new InvalidDataException("The template principal kind is unsupported."),
                }).ToArray();
                unresolvedName = list.Principals.Any(principal => principal.Kind == SecurityTemplatePrincipalKind.Name);
                configured = SecurityPolicyConfiguredValue.Configured(new SecurityPolicyPrincipalListValue(principals.ToImmutableArray()));
                if (unresolvedName)
                {
                    configuredError = ProviderError("DecodePrivilegeRightOverride", setting.EntryId, "UnresolvedPrincipalName", "The configured list contains a name-form principal and is preserved as unsupported for SID editing.");
                }
            }
        }

        SecurityPolicyEffectiveValue effective;
        SecurityPolicyException? effectiveError = native.Error is null ? null : NativeError(setting.EntryId, native);
        if (native.IsKnownEmpty)
        {
            effective = SecurityPolicyEffectiveValue.Available(new SecurityPolicyPrincipalListValue(ImmutableArray<SecurityPolicyPrincipal>.Empty));
        }
        else if (native.Error is null)
        {
            effective = SecurityPolicyEffectiveValue.Available(new SecurityPolicyPrincipalListValue(
                native.Accounts.Select(account => new SecurityPolicyPrincipal(account.Sid) { DisplayName = account.DisplayName }).ToImmutableArray()));
        }
        else if (IsAccessDenied(native.Error))
        {
            effective = SecurityPolicyEffectiveValue.Denied;
        }
        else
        {
            effective = SecurityPolicyEffectiveValue.Unknown;
        }

        var definition = new SecurityPolicyEntryDefinition(
            setting.EntryId,
            SecurityPolicyValueKind.PrincipalList,
            new SecurityPolicyPrincipalListConstraint(0, null));
        var entry = new SecurityPolicyEntrySnapshot(definition, configured, effective);
        SecurityPolicyException? error = CombineErrors(setting.EntryId, configuredError, effectiveError);
        SecurityPolicyEntryReadStatus status = unresolvedName
            || unsupportedTemplate
            ? SecurityPolicyEntryReadStatus.Unsupported
            : configuredError is not null && configured.Status is SecurityPolicyConfiguredValueStatus.Unknown or SecurityPolicyConfiguredValueStatus.Denied
                ? (IsAccessDenied(configuredError) ? SecurityPolicyEntryReadStatus.Denied : SecurityPolicyEntryReadStatus.Failed)
                : effectiveError is not null
                    ? (IsAccessDenied(effectiveError) ? SecurityPolicyEntryReadStatus.Denied : SecurityPolicyEntryReadStatus.Failed)
                    : SecurityPolicyEntryReadStatus.Read;
        return new SecurityPolicyEntryReadOutcome(setting.EntryId, status, entry, error);
    }

    private SecurityPolicyApplyResult ApplyCore(SecurityPolicyChangeSet changes, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Result(changes, SecurityPolicyApplyStatus.Cancelled, wrote: false);
        }

        SecurityPolicyValidationResult validation = ValidateChangeSet(changes);
        if (!validation.IsValid)
        {
            return Result(changes, SecurityPolicyApplyStatus.ValidationRefused, false, validation);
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
                false,
                SecurityPolicyValidationResult.Invalid(changes.Changes.Select(change => new SecurityPolicyValidationError(
                    SecurityPolicyValidationErrorCode.UnsupportedValue,
                    change.EntryId)).ToImmutableArray()),
                ProviderError("ApplyPrivilegeRightOverrides", null, "E2EWriteDisabled", "This E2E provider has no writable GPO policy."));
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
            SecurityPolicyException wrapped = error as SecurityPolicyException ?? ProviderError("ReadBeforeApply", null, "ReadFailed", "The local rights could not be re-read before Apply.", error);
            return Result(changes, IsAccessDenied(wrapped) ? SecurityPolicyApplyStatus.AccessDenied : SecurityPolicyApplyStatus.PartialFailure, false, error: wrapped);
        }

        // An account that got an undefined right after the read is in no list of the editor, so the save would take the
        // right away from it.
        if (!SecurityPolicyRevision.HasSameLocalPart(changes.ExpectedRevision, current.Snapshot.Revision) ||
            changes.StartedFromOtherValue(current.Snapshot))
        {
            return Result(changes, SecurityPolicyApplyStatus.StaleRevision, false, snapshot: current.Snapshot,
                error: ProviderError("ApplyPrivilegeRightOverrides", null, "StaleRevision", "The policy changed after it was read."));
        }

        if (current.Template is null || current.TemplateError is not null)
        {
            SecurityPolicyException error = current.TemplateError ?? ProviderError("ReadBeforeApply", null, "TemplateUnavailable", "The local security template cannot be edited.");
            return Result(changes, IsAccessDenied(error) ? SecurityPolicyApplyStatus.AccessDenied : SecurityPolicyApplyStatus.ValidationRefused,
                false, SecurityPolicyValidationResult.Invalid(changes.Changes.Select(change => new SecurityPolicyValidationError(
                    SecurityPolicyValidationErrorCode.UnsupportedValue, change.EntryId)).ToImmutableArray()), error, current.Snapshot);
        }

        validation = ValidateAgainstTemplate(changes, current.Template);
        if (!validation.IsValid)
        {
            return Result(changes, SecurityPolicyApplyStatus.ValidationRefused, false, validation,
                ProviderError("ValidatePrivilegeRightOverrides", null, "InvalidChangeSet", "One or more rights changes are invalid."), current.Snapshot);
        }

        ImmutableArray<SecurityTemplateChange> storeChanges = changes.Changes.Select<SecurityPolicyEntryChange, SecurityTemplateChange>(change => change switch
        {
            SecurityPolicySetValueChange set when RightsById.TryGetValue(set.EntryId, out RightSetting? setting) &&
                set.Value is SecurityPolicyPrincipalListValue list => new SecurityTemplateSetValueChange(
                    setting.TemplateKey,
                    new SecurityTemplatePrincipalListValue(list.Principals.Select(principal =>
                        SecurityTemplatePrincipal.Sid(new SecurityIdentifier(principal.Sid).Value)))),
            SecurityPolicyRemoveValueChange remove when RightsById.TryGetValue(remove.EntryId, out RightSetting? setting) =>
                new SecurityTemplateRemoveValueChange(setting.TemplateKey),
            _ => throw new InvalidOperationException("Validated User Rights change could not be mapped to the security-template catalog."),
        }).ToImmutableArray();

        SecurityTemplateApplyResult storeResult;
        try
        {
            storeResult = _templateStore.Apply(new SecurityTemplateChangeSet(current.Template.Revision, storeChanges), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Result(changes, SecurityPolicyApplyStatus.Cancelled, false, snapshot: current.Snapshot);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            SecurityPolicyException wrapped = StoreError("SecurityTemplateStore.Apply", null, error);
            return Result(changes, IsAccessDenied(wrapped) ? SecurityPolicyApplyStatus.AccessDenied : SecurityPolicyApplyStatus.PartialFailure,
                false, error: wrapped, snapshot: TryReadSnapshot(cancellationToken));
        }

        ImmutableArray<SecurityPolicyApplyOperation> operations = ImmutableArray.Create(new SecurityPolicyApplyOperation(
            "ApplyLocalGpoPrivilegeRightOverrides",
            changes.Changes.Select(change => change.EntryId).ToImmutableArray(),
            storeResult.Status is SecurityTemplateApplyStatus.Applied or SecurityTemplateApplyStatus.NoOp
                ? SecurityPolicyOperationStatus.Completed
                : storeResult.Wrote ? SecurityPolicyOperationStatus.Failed : SecurityPolicyOperationStatus.NotStarted,
            storeResult.Error is null ? null : ToNativeError(storeResult.Error)));

        if (storeResult.Status is not (SecurityTemplateApplyStatus.Applied or SecurityTemplateApplyStatus.NoOp))
        {
            return Result(changes, MapStoreStatus(storeResult.Status), storeResult.Wrote,
                storeResult.Status == SecurityTemplateApplyStatus.ValidationRefused ?
                    SecurityPolicyValidationResult.Invalid(storeResult.ValidationErrors.Select(error => new SecurityPolicyValidationError(
                        SecurityPolicyValidationErrorCode.UnsupportedValue, error.EntryId)).ToImmutableArray()) : null,
                storeResult.Error is null ? null : StoreError("SecurityTemplateStore.Apply", null, storeResult.Error),
                storeResult.Snapshot is null ? TryReadSnapshot(cancellationToken) : BuildSnapshot(storeResult.Snapshot, current.NativeRights), operations)
                with { RolledBack = storeResult.Status == SecurityTemplateApplyStatus.RolledBack };
        }

        ProviderState? refreshed;
        try
        {
            refreshed = ReadState(CancellationToken.None);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            SecurityPolicyException wrapped = error as SecurityPolicyException ?? ProviderError("ReadbackPrivilegeRightOverrides", null, "ReadbackFailed", "The rights changed but the independent readback failed.", error);
            return Result(changes, SecurityPolicyApplyStatus.PartialFailure, storeResult.Wrote, validation, wrapped,
                operations: operations.Select(operation => operation with { Status = SecurityPolicyOperationStatus.Failed }).ToImmutableArray());
        }

        if (!ChangesMatchSnapshot(changes, refreshed.Snapshot))
        {
            return Result(changes, SecurityPolicyApplyStatus.PartialFailure, storeResult.Wrote, validation,
                ProviderError("ReadbackPrivilegeRightOverrides", null, "ReadbackMismatch", "The saved User Rights override did not match the requested principal list."),
                refreshed.Snapshot,
                operations.Select(operation => operation with { Status = SecurityPolicyOperationStatus.Failed }).ToImmutableArray());
        }

        SecurityPolicyApplyStatus status = storeResult.Status == SecurityTemplateApplyStatus.NoOp
            ? SecurityPolicyApplyStatus.NoOp
            : SecurityPolicyApplyStatus.Complete;
        return Result(changes, status, storeResult.Wrote, validation, storeResult.Error is null ? null : StoreError("SecurityTemplateStore.Apply", null, storeResult.Error), refreshed.Snapshot, operations);
    }

    private SecurityPolicyValidationResult ValidateChangeSet(SecurityPolicyChangeSet changes)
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

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (SecurityPolicyEntryChange change in changes.Changes)
        {
            if (!RightsById.TryGetValue(change.EntryId, out _))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidEntryId, change.EntryId));
                continue;
            }

            if (!seen.Add(change.EntryId))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.DuplicateEntry, change.EntryId));
                continue;
            }

            if (change is SecurityPolicySetValueChange set)
            {
                if (set.Value is not SecurityPolicyPrincipalListValue list)
                {
                    errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ValueTypeMismatch, change.EntryId));
                    continue;
                }

                var sidKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool invalid = list.Principals.IsDefault;
                foreach (SecurityPolicyPrincipal principal in list.Principals)
                {
                    if (principal is null || string.IsNullOrWhiteSpace(principal.Sid) || !string.IsNullOrEmpty(principal.UnresolvedName))
                    {
                        invalid = true;
                        continue;
                    }

                    try
                    {
                        string canonicalSid = new SecurityIdentifier(principal.Sid).Value;
                        if (!sidKeys.Add(canonicalSid))
                        {
                            errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ConstraintViolation, change.EntryId));
                        }
                    }
                    catch (ArgumentException)
                    {
                        invalid = true;
                    }
                }

                if (invalid)
                {
                    errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ConstraintViolation, change.EntryId));
                }
            }
            else if (change is not SecurityPolicyRemoveValueChange)
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, change.EntryId));
            }
        }

        return errors.Count == 0 ? SecurityPolicyValidationResult.Valid : SecurityPolicyValidationResult.Invalid(errors.ToImmutable());
    }

    private SecurityPolicyValidationResult ValidateAgainstTemplate(SecurityPolicyChangeSet changes, SecurityTemplateSnapshot template)
    {
        var validation = ValidateChangeSet(changes);
        if (!validation.IsValid)
        {
            return validation;
        }

        var errors = ImmutableArray.CreateBuilder<SecurityPolicyValidationError>();
        foreach (SecurityPolicyEntryChange change in changes.Changes)
        {
            SecurityTemplateEntry entry = template.Get(RightsById[change.EntryId].TemplateKey);
            if (entry.ReadStatus != SecurityTemplateReadStatus.Read)
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, change.EntryId));
                continue;
            }

            if (change is SecurityPolicySetValueChange && entry.Value is SecurityTemplatePrincipalListValue existing &&
                existing.Principals.Any(principal => principal.Kind == SecurityTemplatePrincipalKind.Name))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, change.EntryId));
            }
        }

        return errors.Count == 0 ? SecurityPolicyValidationResult.Valid : SecurityPolicyValidationResult.Invalid(errors.ToImmutable());
    }

    private static bool ChangesMatchSnapshot(SecurityPolicyChangeSet changes, SecurityPolicyFamilySnapshot snapshot)
    {
        foreach (SecurityPolicyEntryChange change in changes.Changes)
        {
            SecurityPolicyEntryReadOutcome? outcome = snapshot.Entries.FirstOrDefault(entry => entry.EntryId == change.EntryId);
            if (outcome?.Entry is null)
            {
                return false;
            }

            if (change is SecurityPolicyRemoveValueChange)
            {
                if (outcome.Entry.Configured.Status != SecurityPolicyConfiguredValueStatus.NotConfigured)
                {
                    return false;
                }

                continue;
            }

            if (change is not SecurityPolicySetValueChange { Value: SecurityPolicyPrincipalListValue requested } ||
                outcome.Entry.Configured is not { Status: SecurityPolicyConfiguredValueStatus.Configured, Value: SecurityPolicyPrincipalListValue actual } ||
                !requested.Principals.Select(principal => CanonicalSid(principal.Sid))
                    .SequenceEqual(actual.Principals.Select(principal => CanonicalSid(principal.Sid)), StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static string CanonicalSid(string sid) => new SecurityIdentifier(sid).Value;

    private ImmutableDictionary<string, NativeRightResult> ReadNativeRights(Dictionary<string, string?> names, CancellationToken cancellationToken)
    {
#if BWC_E2E
        if (_testReader is not null)
        {
            var injected = ImmutableDictionary.CreateBuilder<string, NativeRightResult>(StringComparer.Ordinal);
            foreach (RightSetting setting in Rights)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    UserRightsNativeEnumerationResult result = _testReader.EnumerateAccountsWithUserRight(setting.NativeName);
                    injected[setting.NativeName] = ConvertInjectedResult(setting, result);
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    injected[setting.NativeName] = NativeRightResult.Failure(ProviderError("LsaEnumerateAccountsWithUserRight", setting.EntryId, "NativeReaderFailed", "The injected native reader failed.", error));
                }
            }

            return injected.ToImmutable();
        }
#endif

        LsaReadSession? session = null;
        SecurityPolicyException? openError = null;
        try
        {
            session = LsaReadSession.Open();
        }
        catch (LsaStatusException error)
        {
            openError = LsaError("LsaOpenPolicy", error.NtStatus, null, "Opening the local LSA policy for User Rights read failed.", error);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            openError = ProviderError("LsaOpenPolicy", null, "LsaOpenFailed", "Opening the local LSA policy for User Rights read failed.", error);
        }

        if (session is null)
        {
            var results = ImmutableDictionary.CreateBuilder<string, NativeRightResult>(StringComparer.Ordinal);
            foreach (RightSetting setting in Rights)
            {
                results[setting.NativeName] = NativeRightResult.Failure(WithEntryId(openError!, setting.EntryId)!);
            }

            return results.ToImmutable();
        }

        var nativeResults = ImmutableDictionary.CreateBuilder<string, NativeRightResult>(StringComparer.Ordinal);
        try
        {
            foreach (RightSetting setting in Rights)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    nativeResults[setting.NativeName] = session.Enumerate(setting, names);
                }
                catch (LsaStatusException error)
                {
                    nativeResults[setting.NativeName] = NativeRightResult.Failure(LsaError("LsaEnumerateAccountsWithUserRight", error.NtStatus, setting.EntryId, "LSA could not enumerate accounts for this User Right.", error));
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    nativeResults[setting.NativeName] = NativeRightResult.Failure(ProviderError("LsaEnumerateAccountsWithUserRight", setting.EntryId, "NativeEnumerationFailed", "The local LSA enumeration result could not be decoded.", error));
                }
            }
        }
        finally
        {
            try
            {
                session.Dispose();
            }
            catch (LsaStatusException error)
            {
                SecurityPolicyException closeError = LsaError("LsaClose", error.NtStatus, null, "Closing the local LSA policy handle failed.", error);
                foreach (RightSetting setting in Rights)
                {
                    nativeResults[setting.NativeName] = NativeRightResult.Failure(WithEntryId(closeError, setting.EntryId)!);
                }
            }
        }

        return nativeResults.ToImmutable();
    }

#if BWC_E2E
    private static NativeRightResult ConvertInjectedResult(RightSetting setting, UserRightsNativeEnumerationResult result)
    {
        if (result.NtStatus == StatusNoMoreEntries)
        {
            return NativeRightResult.Empty;
        }

        if (result.NtStatus != StatusSuccess)
        {
            return NativeRightResult.Failure(LsaError("LsaEnumerateAccountsWithUserRight", result.NtStatus, setting.EntryId, "LSA could not enumerate accounts for this User Right."));
        }

        var accounts = ImmutableArray.CreateBuilder<NativeAccount>(result.Accounts.Length);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (UserRightsNativeAccount account in result.Accounts)
        {
            string sid;
            try
            {
                sid = new SecurityIdentifier(account.Sid).Value;
            }
            catch (Exception error) when (error is ArgumentException or NullReferenceException)
            {
                return NativeRightResult.Failure(ProviderError("DecodeLsaAccountsWithUserRight", setting.EntryId, "InvalidNativeSid", "LSA returned an invalid SID.", error));
            }

            if (!seen.Add(sid))
            {
                return NativeRightResult.Failure(ProviderError("DecodeLsaAccountsWithUserRight", setting.EntryId, "DuplicateNativeSid", "LSA returned a duplicate SID for one right."));
            }

            accounts.Add(new NativeAccount(sid, string.IsNullOrWhiteSpace(account.DisplayName) ? null : account.DisplayName));
        }

        return NativeRightResult.Success(accounts.ToImmutable());
    }
#endif

    private SecurityPolicyFamilySnapshot? TryReadSnapshot(CancellationToken cancellationToken)
    {
        try
        {
            return ReadState(cancellationToken).Snapshot;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return null;
        }
    }

    private SecurityPolicyFamilySnapshot BuildSnapshot(SecurityTemplateSnapshot template, ImmutableDictionary<string, NativeRightResult> nativeRights)
    {
        var names = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var outcomes = Rights.Select(setting => CreateOutcome(setting, template, null, nativeRights[setting.NativeName], names)).ToImmutableArray();
        return new SecurityPolicyFamilySnapshot(Family, SecurityPolicyTarget.LocalMachine, CreateRevision(template, nativeRights), DateTimeOffset.UtcNow, outcomes);
    }

    private static string CreateRevision(SecurityTemplateSnapshot? template, ImmutableDictionary<string, NativeRightResult> nativeRights)
    {
        var builder = new StringBuilder();
        foreach (RightSetting setting in Rights)
        {
            NativeRightResult result = nativeRights[setting.NativeName];
            builder.Append('\n').Append(setting.NativeName).Append(':').Append(result.NtStatus.ToString("X8", CultureInfo.InvariantCulture))
                .Append(':').Append(result.Win32Error.ToString(CultureInfo.InvariantCulture))
                .Append(':').Append(result.Error?.Operation ?? string.Empty)
                .Append(':').Append(result.Error?.NativeErrorCode?.Code ?? string.Empty);
            foreach (NativeAccount account in result.Accounts)
            {
                builder.Append(':').Append(account.Sid);
            }
        }

        return SecurityPolicyRevision.Combine(template?.Revision ?? "template-unavailable", builder.ToString());
    }

    private SecurityPolicyApplyResult Result(
        SecurityPolicyChangeSet changes,
        SecurityPolicyApplyStatus status,
        bool wrote,
        SecurityPolicyValidationResult? validation = null,
        SecurityPolicyException? error = null,
        SecurityPolicyFamilySnapshot? snapshot = null,
        ImmutableArray<SecurityPolicyApplyOperation> operations = default) =>
        new(Family, changes.Target, status, wrote, validation, operations,
            snapshot is null ? ImmutableArray<SecurityPolicyFamilySnapshot>.Empty : ImmutableArray.Create(snapshot), error);

    private static SecurityPolicyApplyStatus MapStoreStatus(SecurityTemplateApplyStatus status) => status switch
    {
        SecurityTemplateApplyStatus.Applied => SecurityPolicyApplyStatus.Complete,
        SecurityTemplateApplyStatus.NoOp => SecurityPolicyApplyStatus.NoOp,
        SecurityTemplateApplyStatus.ValidationRefused => SecurityPolicyApplyStatus.ValidationRefused,
        SecurityTemplateApplyStatus.Stale => SecurityPolicyApplyStatus.StaleRevision,
        SecurityTemplateApplyStatus.Cancelled => SecurityPolicyApplyStatus.Cancelled,
        SecurityTemplateApplyStatus.AccessDenied => SecurityPolicyApplyStatus.AccessDenied,
        _ => SecurityPolicyApplyStatus.PartialFailure,
    };

    private static SecurityPolicyException? CombineErrors(
        string entryId,
        SecurityPolicyException? configured,
        SecurityPolicyException? effective)
    {
        if (configured is null) return WithEntryId(effective, entryId);
        if (effective is null) return WithEntryId(configured, entryId);
        return new SecurityPolicyException(
            SecurityPolicyFamily.UserRights,
            "ReadUserRight",
            entryId,
            effective.NativeErrorCode ?? configured.NativeErrorCode,
            $"Configured and effective values both had read issues: {configured.Message} {effective.Message}",
            new AggregateException(configured, effective));
    }

    private static SecurityPolicyException? WithEntryId(SecurityPolicyException? error, string entryId) => error is null
        ? null
        : new SecurityPolicyException(error.Family, error.Operation, entryId, error.NativeErrorCode, error.Message, error.InnerException ?? error);

    private static SecurityPolicyException StoreError(string operation, string? entryId, Exception error)
    {
        if (error is SecurityPolicyException policyError)
        {
            return new SecurityPolicyException(SecurityPolicyFamily.UserRights, operation, entryId, policyError.NativeErrorCode, policyError.Message, policyError);
        }

        if (error is GpoStoreException storeError && storeError.Win32Error != 0)
        {
            return new SecurityPolicyException(SecurityPolicyFamily.UserRights, operation, entryId,
                new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Win32, storeError.Win32Error.ToString(CultureInfo.InvariantCulture)),
                storeError.Message, storeError);
        }

        return ProviderError(operation, entryId, "SecurityTemplateStoreFailed", "The local security template store failed.", error);
    }

    private static SecurityPolicyException NativeError(string entryId, NativeRightResult result) => result.Error is not null
        ? WithEntryId(result.Error, entryId)!
        : LsaError("LsaEnumerateAccountsWithUserRight", result.NtStatus, entryId, "LSA could not enumerate accounts for this User Right.");

    private static SecurityPolicyException LsaError(string operation, uint status, string? entryId, string message, Exception? inner = null)
    {
        uint win32 = LsaNtStatusToWinError(status);
        return new SecurityPolicyException(
            SecurityPolicyFamily.UserRights,
            operation,
            entryId,
            new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Win32, win32.ToString(CultureInfo.InvariantCulture)),
            message,
            inner ?? new LsaNativeStatusException(status, win32));
    }

    private static SecurityPolicyException ProviderError(string operation, string? entryId, string code, string message, Exception? inner = null) =>
        new(SecurityPolicyFamily.UserRights, operation, entryId,
            new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, code), message, inner);

    private static SecurityPolicyNativeErrorCode? ToNativeError(Exception error) => error is SecurityPolicyException policyError
        ? policyError.NativeErrorCode
        : null;

    private static bool IsAccessDenied(SecurityPolicyException? error) => error?.NativeErrorCode is
        { Kind: SecurityPolicyNativeErrorKind.Win32, Code: "5" or "1314" };

    private static void ValidateRequest(SecurityPolicyReadRequest request)
    {
        if (request.Family != SecurityPolicyFamily.UserRights)
        {
            throw ProviderError("ValidateReadRequest", null, "FamilyMismatch", "The read request family does not match User Rights Assignment.");
        }

        if (request.Target != SecurityPolicyTarget.LocalMachine)
        {
            throw ProviderError("ValidateReadRequest", null, "TargetNotSupported", "User Rights Assignment supports only the local machine.");
        }
    }

    private sealed record RightSetting(string NativeName, string Caption, string ResourceKey)
    {
        public string EntryId { get; } = $"user-rights:{NativeName}";

        public SecurityTemplateSettingKey TemplateKey { get; } = SecurityTemplateSettingKey.PrivilegeRight(NativeName);
    }

    private sealed record NativeRightResult(
        uint NtStatus,
        uint Win32Error,
        ImmutableArray<NativeAccount> Accounts,
        SecurityPolicyException? Error,
        bool IsKnownEmpty)
    {
        public static NativeRightResult Empty { get; } = new(StatusNoMoreEntries, 259, ImmutableArray<NativeAccount>.Empty, null, true);
        public static NativeRightResult Success(ImmutableArray<NativeAccount> accounts) => new(StatusSuccess, 0, accounts, null, accounts.IsEmpty);
        public static NativeRightResult Failure(SecurityPolicyException error) => new(
            error.InnerException switch
            {
                LsaNativeStatusException status => status.NtStatus,
                LsaStatusException status => status.NtStatus,
                _ => 0,
            },
            uint.TryParse(error.NativeErrorCode?.Code, NumberStyles.None, CultureInfo.InvariantCulture, out uint win32) ? win32 : 0,
            ImmutableArray<NativeAccount>.Empty,
            error,
            false);
    }

    private sealed record ProviderState(
        SecurityTemplateSnapshot? Template,
        SecurityPolicyException? TemplateError,
        ImmutableDictionary<string, NativeRightResult> NativeRights,
        SecurityPolicyFamilySnapshot Snapshot);

    private sealed record NativeAccount(string Sid, string? DisplayName);

    private sealed class LsaReadSession : IDisposable
    {
        private IntPtr _policyHandle;

        private LsaReadSession(IntPtr policyHandle) => _policyHandle = policyHandle;

        public static LsaReadSession Open()
        {
            var attributes = new LsaObjectAttributes { Length = (uint)Marshal.SizeOf<LsaObjectAttributes>() };
            uint status = LsaOpenPolicy(IntPtr.Zero, ref attributes, PolicyLookupNames | PolicyViewLocalInformation, out IntPtr handle);
            if (status != StatusSuccess)
            {
                throw new LsaStatusException(status);
            }

            if (handle == IntPtr.Zero)
            {
                throw new InvalidOperationException("LsaOpenPolicy succeeded without returning a handle.");
            }

            return new LsaReadSession(handle);
        }

        public NativeRightResult Enumerate(RightSetting setting, Dictionary<string, string?> names)
        {
            IntPtr rightBuffer = Marshal.StringToHGlobalUni(setting.NativeName);
            IntPtr enumerationBuffer = IntPtr.Zero;
            try
            {
                var right = new LsaUnicodeString
                {
                    Length = checked((ushort)(setting.NativeName.Length * sizeof(char))),
                    MaximumLength = checked((ushort)((setting.NativeName.Length + 1) * sizeof(char))),
                    Buffer = rightBuffer,
                };
                uint status = LsaEnumerateAccountsWithUserRight(_policyHandle, ref right, out enumerationBuffer, out uint count);
                if (status == StatusNoMoreEntries)
                {
                    return NativeRightResult.Empty;
                }

                if (status != StatusSuccess)
                {
                    throw new LsaStatusException(status);
                }

                if (count > MaximumAccountsPerRight || (count > 0 && enumerationBuffer == IntPtr.Zero))
                {
                    throw new InvalidDataException("LSA returned an invalid account count or a null enumeration buffer.");
                }

                var accounts = ImmutableArray.CreateBuilder<NativeAccount>((int)count);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int itemSize = Marshal.SizeOf<LsaEnumerationInformation>();
                for (uint index = 0; index < count; index++)
                {
                    LsaEnumerationInformation information = Marshal.PtrToStructure<LsaEnumerationInformation>(
                        IntPtr.Add(enumerationBuffer, checked((int)index * itemSize)));
                    if (information.Sid == IntPtr.Zero || !IsValidSid(information.Sid))
                    {
                        throw new InvalidDataException("LSA returned a null or invalid SID pointer.");
                    }

                    var sid = new SecurityIdentifier(information.Sid);
                    if (!seen.Add(sid.Value))
                    {
                        throw new InvalidDataException("LSA returned a duplicate SID for one right.");
                    }

                    accounts.Add(new NativeAccount(sid.Value, LookupDisplayName(sid, names)));
                }

                return NativeRightResult.Success(accounts.ToImmutable());
            }
            finally
            {
                if (enumerationBuffer != IntPtr.Zero)
                {
                    _ = LsaFreeMemory(enumerationBuffer);
                }

                Marshal.FreeHGlobal(rightBuffer);
            }
        }

        public void Dispose()
        {
            IntPtr handle = Interlocked.Exchange(ref _policyHandle, IntPtr.Zero);
            if (handle != IntPtr.Zero)
            {
                uint status = LsaClose(handle);
                if (status != StatusSuccess)
                {
                    throw new LsaStatusException(status);
                }
            }
        }
    }

    /// <summary>The account name, or null when Windows does not know the SID. The names are kept for one read.</summary>
    private static string? LookupDisplayName(SecurityIdentifier sid, Dictionary<string, string?> names)
    {
        if (!names.TryGetValue(sid.Value, out string? name))
        {
            byte[] bytes = new byte[sid.BinaryLength];
            sid.GetBinaryForm(bytes, 0);
            name = LookupDisplayName(bytes);
            names[sid.Value] = name;
        }

        return name;
    }

    private static string? LookupDisplayName(byte[] sid)
    {
        uint nameLength = 0;
        uint domainLength = 0;
        _ = LookupAccountSid(null, sid, null, ref nameLength, null, ref domainLength, out _);
        int error = Marshal.GetLastWin32Error();
        if (error != 122 || nameLength == 0)
        {
            return null;
        }

        var name = new StringBuilder(checked((int)nameLength));
        var domain = new StringBuilder(checked((int)Math.Max(domainLength, 1)));
        if (!LookupAccountSid(null, sid, name, ref nameLength, domain, ref domainLength, out _))
        {
            return null;
        }

        string account = name.ToString();
        string domainName = domain.ToString();
        return string.IsNullOrWhiteSpace(domainName) ? account : $"{domainName}\\{account}";
    }

    private sealed class LsaStatusException(uint ntStatus) : Exception($"LSA returned NTSTATUS 0x{ntStatus:X8}.")
    {
        public uint NtStatus { get; } = ntStatus;
    }

    private sealed class LsaNativeStatusException(uint ntStatus, uint win32Error)
        : Exception($"LSA returned NTSTATUS 0x{ntStatus:X8} (Win32 {win32Error.ToString(CultureInfo.InvariantCulture)}).")
    {
        public uint NtStatus { get; } = ntStatus;
        public uint Win32Error { get; } = win32Error;
    }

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
    private struct LsaUnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LsaEnumerationInformation
    {
        public IntPtr Sid;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint LsaOpenPolicy(IntPtr systemName, ref LsaObjectAttributes objectAttributes, uint desiredAccess, out IntPtr policyHandle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint LsaEnumerateAccountsWithUserRight(IntPtr policyHandle, ref LsaUnicodeString userRight, out IntPtr buffer, out uint countReturned);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint LsaFreeMemory(IntPtr buffer);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint LsaClose(IntPtr policyHandle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint LsaNtStatusToWinError(uint status);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsValidSid(IntPtr sid);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupAccountSid(
        string? systemName,
        byte[] sid,
        StringBuilder? name,
        ref uint nameLength,
        StringBuilder? referencedDomainName,
        ref uint referencedDomainNameLength,
        out uint use);
}

/// <summary>Whether the local policy defines a user right.</summary>
public enum UserRightDefinition
{
    /// <summary>The local policy says nothing about the right.</summary>
    NotDefined,

    /// <summary>The local policy has a list for the right. An empty list gives the right to nobody.</summary>
    Defined,

    /// <summary>The local policy could not be read for this right.</summary>
    Unknown,
}

/// <summary>What an editor of one user right needs to know before the first change.</summary>
/// <param name="Definition">Whether the local policy defines the right.</param>
/// <param name="CurrentHolders">The accounts that hold the right now, or null when Windows did not say.</param>
/// <param name="StartingAccounts">
/// The list to edit: the defined list, or the current holders of a right that is not defined. Null when that list is not
/// known. An editor must then ask before it saves, because the saved list replaces the list that nobody can see.
/// </param>
public sealed record UserRightAssignment(
    UserRightDefinition Definition,
    ImmutableArray<SecurityPolicyPrincipal>? CurrentHolders,
    ImmutableArray<SecurityPolicyPrincipal>? StartingAccounts);

#if BWC_E2E
/// <summary>A SID returned by an injected E2E LSA reader.</summary>
public sealed record UserRightsNativeAccount(string Sid, string? DisplayName);

/// <summary>One injected native enumeration outcome, represented by native status and copied SID identities.</summary>
public sealed record UserRightsNativeEnumerationResult(
    uint NtStatus,
    uint Win32Error,
    ImmutableArray<UserRightsNativeAccount> Accounts);

/// <summary>Compile-time E2E seam for deterministic native read outcomes; it has no write operations.</summary>
public interface IUserRightsNativeReaderForE2E
{
    UserRightsNativeEnumerationResult EnumerateAccountsWithUserRight(string rightName);
}
#endif
