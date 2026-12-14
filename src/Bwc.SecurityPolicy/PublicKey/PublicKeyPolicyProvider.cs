using System.Collections.Immutable;
using System.Globalization;
using System.Security;
using System.Security.Cryptography;
using Bwc.Gpo.Pol;
using Bwc.Gpo.Store;
using Microsoft.Win32;

namespace Bwc.SecurityPolicy.PublicKey;

/// <summary>Reads Public Key Policies from the Machine Local GPO and independent PKIClient/effective sources.</summary>
public sealed class PublicKeyPolicyProvider : ISecurityPolicyProvider
{
    public const string EfsRecoveryAgentsEntryId = "public-key.efs.recovery-agents";
    public const string DataProtectionRecoveryAgentsEntryId = "public-key.data-protection.recovery-agents";
    public const string BitLockerRecoveryAgentsEntryId = "public-key.bitlocker.recovery-agents";
    public const string EnrollmentPolicyServersEntryId = "public-key.enrollment-policy.servers";
    public const string PathValidationOptionsEntryId = "public-key.path-validation.options";
    public const string AutoEnrollmentPolicyStateEntryId = "public-key.auto-enrollment.policy-state";
    public const string AutoEnrollmentManageMyStoreEntryId = "public-key.auto-enrollment.my-store-management";
    public const string AutoEnrollmentTemplateCheckEntryId = "public-key.auto-enrollment.template-check";
    public const string AutoEnrollmentBalloonNotificationsEntryId = "public-key.auto-enrollment.balloon-notifications";
    public const string AutoEnrollmentExpirationPercentageEntryId = "public-key.auto-enrollment.expiry-percentage";
    public const string AutoEnrollmentStoreNamesEntryId = "public-key.auto-enrollment.store-names";

    public const string AutoEnrollmentPolicyKey = @"Software\Policies\Microsoft\Cryptography\AutoEnrollment";
    public const string EnrollmentPolicyServersKey = @"Software\Policies\Microsoft\Cryptography\PolicyServers";
    public const string PathValidationOptionsKey = @"Software\Policies\Microsoft\SystemCertificates\ChainEngine\Config";

    private static readonly ImmutableArray<string> RootIds =
    [
        EfsRecoveryAgentsEntryId,
        DataProtectionRecoveryAgentsEntryId,
        BitLockerRecoveryAgentsEntryId,
        EnrollmentPolicyServersEntryId,
        PathValidationOptionsEntryId,
        AutoEnrollmentPolicyStateEntryId,
    ];

    private static readonly ImmutableArray<string> AllIds =
    [
        .. RootIds,
        AutoEnrollmentManageMyStoreEntryId,
        AutoEnrollmentTemplateCheckEntryId,
        AutoEnrollmentBalloonNotificationsEntryId,
        AutoEnrollmentExpirationPercentageEntryId,
        AutoEnrollmentStoreNamesEntryId,
    ];

    private static readonly ImmutableDictionary<string, PublicKeyEntrySpec> Entries =
        new PublicKeyEntrySpec[]
        {
            new(EfsRecoveryAgentsEntryId, "Encrypting File System", "EfsRecoveryAgents", SecurityPolicyValueKind.CertificateReferenceList,
                new SecurityPolicyCertificateReferenceListConstraint(1, 1024)),
            new(DataProtectionRecoveryAgentsEntryId, "Data Protection", "DataProtectionRecoveryAgents", SecurityPolicyValueKind.CertificateReferenceList,
                SecurityPolicyUnknownValueConstraint.Instance),
            new(BitLockerRecoveryAgentsEntryId, "BitLocker Drive Encryption", "BitLockerRecoveryAgents", SecurityPolicyValueKind.CertificateReferenceList,
                SecurityPolicyUnknownValueConstraint.Instance),
            new(EnrollmentPolicyServersEntryId, "Certificate Services Client - Certificate Enrollment Policy", "EnrollmentPolicyServers", SecurityPolicyValueKind.StringList,
                SecurityPolicyUnconstrainedValue.Instance),
            new(PathValidationOptionsEntryId, "Certificate Path Validation Settings", "PathValidationOptions", SecurityPolicyValueKind.Integer,
                IntegerConstraint(0, uint.MaxValue)),
            new(AutoEnrollmentPolicyStateEntryId, "Certificate Services Client - Auto-Enrollment", "AutoEnrollmentPolicyState", SecurityPolicyValueKind.Enum,
                new SecurityPolicyEnumConstraint(["not-configured", "enabled", "disabled"])),
            new(AutoEnrollmentManageMyStoreEntryId, "Manage certificates in the user's certificate store", "AutoEnrollmentManageMyStore", SecurityPolicyValueKind.Boolean,
                SecurityPolicyUnconstrainedValue.Instance),
            new(AutoEnrollmentTemplateCheckEntryId, "Update certificates that use certificate templates", "AutoEnrollmentTemplateCheck", SecurityPolicyValueKind.Boolean,
                SecurityPolicyUnconstrainedValue.Instance),
            new(AutoEnrollmentBalloonNotificationsEntryId, "Display enrollment notifications", "AutoEnrollmentBalloonNotifications", SecurityPolicyValueKind.Boolean,
                SecurityPolicyUnconstrainedValue.Instance),
            new(AutoEnrollmentExpirationPercentageEntryId, "Expiration notification percentage", "AutoEnrollmentExpirationPercentage", SecurityPolicyValueKind.Integer,
                IntegerConstraint(0, 100)),
            new(AutoEnrollmentStoreNamesEntryId, "Additional certificate stores", "AutoEnrollmentStoreNames", SecurityPolicyValueKind.StringList,
                new SecurityPolicyStringListConstraint(0, 128)),
        }.ToImmutableDictionary(entry => entry.Id, StringComparer.Ordinal);

    private readonly GpoStore _store;
    private readonly bool _canWrite;
#if BWC_E2E
    private readonly IPublicKeyEffectiveReaderForE2E? _effectiveReader;

    /// <summary>Creates an E2E observer. Its Apply method is always refused without an explicit sandbox store.</summary>
    public PublicKeyPolicyProvider()
        : this(new GpoStore(new SystemGpoStorePolicy()), canWrite: false, effectiveReader: null)
    {
    }

    /// <summary>Creates a provider whose authoring path is confined to the explicit sandbox Local GPO.</summary>
    public PublicKeyPolicyProvider(
        SandboxGpoStorePolicy sandboxPolicy,
        GpoStoreOptions? options = null,
        IPublicKeyEffectiveReaderForE2E? effectiveReader = null)
        : this(new GpoStore(sandboxPolicy ?? throw new ArgumentNullException(nameof(sandboxPolicy)), options), canWrite: true, effectiveReader)
    {
    }
#else
    /// <summary>Creates a provider for the local Machine Group Policy Object.</summary>
    public PublicKeyPolicyProvider()
        : this(new GpoStore(new SystemGpoStorePolicy()), canWrite: true, effectiveReader: null)
    {
    }
#endif

    private PublicKeyPolicyProvider(
        GpoStore store,
        bool canWrite,
#if BWC_E2E
        IPublicKeyEffectiveReaderForE2E? effectiveReader
#else
        object? effectiveReader
#endif
        )
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _canWrite = canWrite;
#if BWC_E2E
        _effectiveReader = effectiveReader;
#endif
    }

    /// <inheritdoc />
    public SecurityPolicyFamily Family => SecurityPolicyFamily.PublicKey;

    /// <summary>The six Public Key Policies root rows in captured classic order.</summary>
    public static ImmutableArray<string> RootEntryIds => RootIds;

    /// <summary>Returns whether an entry belongs to the captured Public Key Policies row catalog.</summary>
    public static bool IsPolicyEntry(string entryId) => Entries.ContainsKey(entryId);

    /// <summary>Returns whether an entry is one of the six rows shown at the Public Key Policies root.</summary>
    public static bool IsRootEntry(string entryId) => RootIds.Contains(entryId, StringComparer.Ordinal);

    /// <summary>Returns whether a captured entry belongs to a classic Public Key Policies page name.</summary>
    public static bool IsEntryForNode(string entryId, string nodeName)
    {
        if (!Entries.ContainsKey(entryId) || string.IsNullOrWhiteSpace(nodeName)) return false;
        return nodeName switch
        {
            "Public Key Policies" => IsRootEntry(entryId),
            "Encrypting File System" => entryId == EfsRecoveryAgentsEntryId,
            "Data Protection" => entryId == DataProtectionRecoveryAgentsEntryId,
            "BitLocker Drive Encryption" => entryId == BitLockerRecoveryAgentsEntryId,
            "Certificate Services Client - Certificate Enrollment Policy" => entryId == EnrollmentPolicyServersEntryId,
            "Certificate Path Validation Settings" => entryId == PathValidationOptionsEntryId,
            "Certificate Services Client - Auto-Enrollment" => entryId.StartsWith("public-key.auto-enrollment.", StringComparison.Ordinal),
            _ => false,
        };
    }

    /// <summary>Returns the English captured classic caption for a policy row.</summary>
    public static string GetDisplayName(string entryId) => Entries.TryGetValue(entryId, out PublicKeyEntrySpec? entry)
        ? entry.Caption
        : throw new KeyNotFoundException($"No Public Key Policies entry maps '{entryId}'.");

    /// <summary>Returns the resource key for a captured policy row.</summary>
    public static string GetDisplayNameResourceKey(string entryId) => Entries.TryGetValue(entryId, out PublicKeyEntrySpec? entry)
        ? entry.ResourceKey
        : throw new KeyNotFoundException($"No Public Key Policies resource maps '{entryId}'.");

    /// <summary>Returns the classic folder grouping for an entry.</summary>
    public static string GetGroupName(string entryId) => entryId switch
    {
        EfsRecoveryAgentsEntryId => "Encrypting File System",
        DataProtectionRecoveryAgentsEntryId => "Data Protection",
        BitLockerRecoveryAgentsEntryId => "BitLocker Drive Encryption",
        EnrollmentPolicyServersEntryId => "Certificate Services Client - Certificate Enrollment Policy",
        PathValidationOptionsEntryId => "Certificate Path Validation Settings",
        _ when entryId.StartsWith("public-key.auto-enrollment.", StringComparison.Ordinal) => "Certificate Services Client - Auto-Enrollment",
        _ => throw new KeyNotFoundException($"No Public Key Policies group maps '{entryId}'."),
    };

    /// <summary>Returns true only for the verified EFS recovery-agent collection.</summary>
    public static bool IsEditableEntry(string entryId) => entryId == EfsRecoveryAgentsEntryId;

    /// <inheritdoc />
    public Task<SecurityPolicyFamilySnapshot> ReadAsync(
        SecurityPolicyReadRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Family != Family || request.Target != SecurityPolicyTarget.LocalMachine)
        {
            throw PolicyError("Read", null, "InvalidTarget", "Public Key Policies only supports the local machine target.");
        }

        return Task.Run(() => ReadSnapshot(cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public Task<SecurityPolicyApplyResult> ApplyAsync(
        SecurityPolicyChangeSet changes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(Result(changes, SecurityPolicyApplyStatus.Cancelled, wrote: false));
        }

        if (!_canWrite)
        {
            return Task.FromResult(Refused(changes, null, "E2ESandboxRequired", "Public Key policy writes require an explicit sandbox GPO."));
        }
        return Task.Run(() => ApplyCore(changes, cancellationToken), cancellationToken);
    }

    private SecurityPolicyFamilySnapshot ReadSnapshot(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset observed = DateTimeOffset.UtcNow;
        GpoSnapshot? gpo = null;
        Exception? localReadFailure = null;
        try
        {
            gpo = _store.Open(cancellationToken);
            if (gpo.Machine.Pol is null)
            {
                localReadFailure = gpo.Machine.PolFailure ?? new InvalidDataException("Machine Registry.pol is unavailable.");
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException) { localReadFailure = error; }

        cancellationToken.ThrowIfCancellationRequested();
        PublicKeyPkiReadSnapshot pki = ReadPki(cancellationToken);
        PolDocument? pol = gpo?.Machine.Pol;
        string revision = ComputeRevision(pol, localReadFailure is null);
        var outcomes = ImmutableArray.CreateBuilder<SecurityPolicyEntryReadOutcome>(AllIds.Length);
        foreach (string id in AllIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            outcomes.Add(id switch
            {
                EfsRecoveryAgentsEntryId => ReadEfsEntry(id, pol, localReadFailure),
                DataProtectionRecoveryAgentsEntryId or BitLockerRecoveryAgentsEntryId => Unsupported(id, "Recovery-agent storage for this folder has not been independently mapped."),
                EnrollmentPolicyServersEntryId => ReadEnrollmentServers(pol, localReadFailure, pki),
                PathValidationOptionsEntryId => ReadPathValidation(pol, localReadFailure),
                AutoEnrollmentPolicyStateEntryId or AutoEnrollmentManageMyStoreEntryId or AutoEnrollmentTemplateCheckEntryId or
                    AutoEnrollmentBalloonNotificationsEntryId or AutoEnrollmentExpirationPercentageEntryId or AutoEnrollmentStoreNamesEntryId =>
                    ReadAutoEnrollment(id, pol, localReadFailure, pki),
                _ => throw new InvalidOperationException("The Public Key catalog contains an unknown entry."),
            });
        }

        return new SecurityPolicyFamilySnapshot(Family, SecurityPolicyTarget.LocalMachine, revision, observed, outcomes.ToImmutable());
    }

    private PublicKeyPkiReadSnapshot ReadPki(CancellationToken cancellationToken)
    {
#if BWC_E2E
        if (_effectiveReader is not null)
        {
            return _effectiveReader.Read(cancellationToken);
        }
#endif
        return new PkiClientNativeReader().Read(cancellationToken);
    }

    private SecurityPolicyEntryReadOutcome ReadEfsEntry(string id, PolDocument? pol, Exception? localFailure)
    {
        PublicKeyEntrySpec spec = Entries[id];
        if (localFailure is not null || pol is null)
        {
            SecurityPolicyException error = ToPolicyException("ReadMachineRegistryPol", id, localFailure ?? new IOException());
            return Outcome(spec, SecurityPolicyEntryReadStatus.Failed, SecurityPolicyConfiguredValue.Unknown, ReadEffectiveEfs(), error);
        }

        EfsRecoveryPolicyCodec.ReadResult local = EfsRecoveryPolicyCodec.ReadLocal(pol);
        SecurityPolicyConfiguredValue configured = local.IsAbsent
            ? SecurityPolicyConfiguredValue.NotConfigured
            : local.Policy is null
                ? SecurityPolicyConfiguredValue.Unknown
                : SecurityPolicyConfiguredValue.Configured(ToCertificateList(local.Policy));
        SecurityPolicyEffectiveValue effective = ReadEffectiveEfs();
        SecurityPolicyException? failure = local.Policy is null && !local.IsAbsent
            ? PolicyError("ReadLocalEfsPolicy", id, local.FailureCode ?? "EfsPolicyInvalid", local.FailureMessage ?? "The local EFS policy is invalid.")
            : null;
        SecurityPolicyEntryReadStatus status = failure is not null ? SecurityPolicyEntryReadStatus.Failed : SecurityPolicyEntryReadStatus.Read;
        return Outcome(spec, status, configured, effective, failure);
    }

    private static SecurityPolicyEffectiveValue ReadEffectiveEfs()
    {
        EfsRecoveryPolicyCodec.ReadResult result = EfsRecoveryPolicyCodec.ReadEffectiveRegistry();
        if (result.Policy is not null)
        {
            return SecurityPolicyEffectiveValue.Available(ToCertificateList(result.Policy));
        }

        if (result.IsAbsent)
        {
            return SecurityPolicyEffectiveValue.Available(new SecurityPolicyCertificateReferenceListValue([]));
        }

        if (result.FailureCode == "5")
        {
            return SecurityPolicyEffectiveValue.Denied;
        }

        return SecurityPolicyEffectiveValue.Unknown;
    }

    private SecurityPolicyEntryReadOutcome ReadEnrollmentServers(
        PolDocument? pol,
        Exception? localFailure,
        PublicKeyPkiReadSnapshot pki)
    {
        PublicKeyEntrySpec spec = Entries[EnrollmentPolicyServersEntryId];
        if (localFailure is not null || pol is null)
        {
            return Outcome(spec, SecurityPolicyEntryReadStatus.Failed, SecurityPolicyConfiguredValue.Unknown,
                EffectiveServers(pki.AppliedServers), ToPolicyException("ReadMachineRegistryPol", spec.Id, localFailure ?? new IOException()));
        }

        bool localRecords = KeysAtOrBelow(pol, EnrollmentPolicyServersKey).Any();
        SecurityPolicyConfiguredValue configured = localRecords
            ? SecurityPolicyConfiguredValue.Unknown
            : SecurityPolicyConfiguredValue.NotConfigured;
        PublicKeyEnrollmentPolicyServerScopeRead applied = pki.AppliedServers;
        SecurityPolicyEffectiveValue effective = EffectiveServers(applied);
        if (!applied.Succeeded)
        {
            SecurityPolicyException error = PkiError("ReadEnrollmentPolicyServersApplied", spec.Id, applied.Failure);
            return Outcome(spec, MapFailureStatus(error), configured, effective, error);
        }

        if (localRecords)
        {
            return Unsupported(spec.Id, "Local enrollment policy-server Registry.pol records exist, but their mapping is not validated.", configured, effective);
        }

        return Outcome(spec, SecurityPolicyEntryReadStatus.Read, configured, effective);
    }

    private SecurityPolicyEntryReadOutcome ReadPathValidation(PolDocument? pol, Exception? localFailure)
    {
        PublicKeyEntrySpec spec = Entries[PathValidationOptionsEntryId];
        SecurityPolicyEffectiveValue effective = ReadEffectivePathOptions();
        if (localFailure is not null || pol is null)
        {
            return Outcome(spec, SecurityPolicyEntryReadStatus.Failed, SecurityPolicyConfiguredValue.Unknown, effective,
                ToPolicyException("ReadMachineRegistryPol", spec.Id, localFailure ?? new IOException()));
        }

        IReadOnlyList<string> keys = KeysAtOrBelow(pol, PathValidationOptionsKey).ToArray();
        PolRecord? options = pol.GetValue(PathValidationOptionsKey, "Options");
        if (options is null)
        {
            SecurityPolicyConfiguredValue configured = keys.Count == 0
                ? SecurityPolicyConfiguredValue.NotConfigured
                : SecurityPolicyConfiguredValue.Unknown;
            return keys.Count == 0
                ? Outcome(spec, SecurityPolicyEntryReadStatus.Read, configured, effective)
                : Unsupported(spec.Id, "Local certificate-path Registry.pol settings exist beyond the verified Options value.", configured, effective);
        }

        if (options.Type != (uint)PolValueType.DWord || options.Data.Length != sizeof(uint))
        {
            return Unsupported(spec.Id, "The local certificate-path Options record has an unsupported type or size.",
                SecurityPolicyConfiguredValue.Unknown, effective);
        }

        long configuredValue = BitConverter.ToUInt32(options.Data.Span);
        return Outcome(spec, SecurityPolicyEntryReadStatus.Read,
            SecurityPolicyConfiguredValue.Configured(new SecurityPolicyIntegerValue(configuredValue)), effective);
    }

    private SecurityPolicyEntryReadOutcome ReadAutoEnrollment(
        string id,
        PolDocument? pol,
        Exception? localFailure,
        PublicKeyPkiReadSnapshot pki)
    {
        PublicKeyEntrySpec spec = Entries[id];
        PublicKeyAutoEnrollmentScopeRead local = pki.LocalAutoEnrollment;
        PublicKeyAutoEnrollmentScopeRead applied = pki.AppliedAutoEnrollment;

        SecurityPolicyConfiguredValue configured;
        if (_store.Policy is SandboxGpoStorePolicy)
        {
            if (localFailure is not null || pol is null)
            {
                SecurityPolicyException error = ToPolicyException("ReadMachineRegistryPol", id, localFailure ?? new IOException());
                return Outcome(spec, SecurityPolicyEntryReadStatus.Failed, SecurityPolicyConfiguredValue.Unknown,
                    EffectiveAutoValue(id, applied), error);
            }

            bool hasRecords = KeysAtOrBelow(pol, AutoEnrollmentPolicyKey).Any();
            configured = hasRecords ? SecurityPolicyConfiguredValue.Unknown : SecurityPolicyConfiguredValue.NotConfigured;
            if (hasRecords)
            {
                return Unsupported(id, "Sandbox auto-enrollment Registry.pol records are not rewritten from an unverified encoding.",
                    configured, EffectiveAutoValue(id, applied));
            }
        }
        else if (!local.Succeeded)
        {
            SecurityPolicyException error = PkiError("ReadAutoEnrollmentLocal", id, local.Failure);
            SecurityPolicyConfiguredValue deniedConfigured = IsDenied(local.Failure)
                ? SecurityPolicyConfiguredValue.Denied
                : SecurityPolicyConfiguredValue.Unknown;
            return Outcome(spec, MapFailureStatus(error), deniedConfigured,
                EffectiveAutoValue(id, applied), error);
        }
        else
        {
            configured = ConfiguredAutoValue(id, local);
        }

        SecurityPolicyEffectiveValue effective = EffectiveAutoValue(id, applied);
        if (!applied.Succeeded)
        {
            SecurityPolicyException error = PkiError("ReadAutoEnrollmentApplied", id, applied.Failure);
            return Outcome(spec, MapFailureStatus(error), configured, effective, error);
        }

        return Outcome(spec, SecurityPolicyEntryReadStatus.Read, configured, effective);
    }

    private static SecurityPolicyConfiguredValue ConfiguredAutoValue(string id, PublicKeyAutoEnrollmentScopeRead scope)
    {
        if (string.Equals(scope.PolicyState, "NotConfigured", StringComparison.Ordinal))
        {
            return SecurityPolicyConfiguredValue.NotConfigured;
        }

        SecurityPolicyValue? value = AutoValue(id, scope);
        return value is null ? SecurityPolicyConfiguredValue.Unknown : SecurityPolicyConfiguredValue.Configured(value);
    }

    private static SecurityPolicyEffectiveValue EffectiveAutoValue(string id, PublicKeyAutoEnrollmentScopeRead scope)
    {
        if (!scope.Succeeded) return EffectiveFromFailure(scope.Failure);
        if (id != AutoEnrollmentPolicyStateEntryId && string.Equals(scope.PolicyState, "NotConfigured", StringComparison.Ordinal))
        {
            return SecurityPolicyEffectiveValue.NotApplicable;
        }

        SecurityPolicyValue? value = AutoValue(id, scope);
        return value is null ? SecurityPolicyEffectiveValue.Unknown : SecurityPolicyEffectiveValue.Available(value);
    }

    private static SecurityPolicyValue? AutoValue(string id, PublicKeyAutoEnrollmentScopeRead scope) => id switch
    {
        AutoEnrollmentPolicyStateEntryId => new SecurityPolicyEnumValue(scope.PolicyState switch
        {
            "NotConfigured" => "not-configured",
            "Enabled" => "enabled",
            "Disabled" => "disabled",
            _ => string.Empty,
        }),
        AutoEnrollmentManageMyStoreEntryId when scope.ManageMyStore.HasValue => new SecurityPolicyBooleanValue(scope.ManageMyStore.Value),
        AutoEnrollmentTemplateCheckEntryId when scope.TemplateCheck.HasValue => new SecurityPolicyBooleanValue(scope.TemplateCheck.Value),
        AutoEnrollmentBalloonNotificationsEntryId when scope.BalloonNotifications.HasValue => new SecurityPolicyBooleanValue(scope.BalloonNotifications.Value),
        AutoEnrollmentExpirationPercentageEntryId when scope.ExpirationPercentage.HasValue => new SecurityPolicyIntegerValue(scope.ExpirationPercentage.Value),
        AutoEnrollmentStoreNamesEntryId when !scope.StoreNames.IsDefault => new SecurityPolicyStringListValue(scope.StoreNames),
        _ => null,
    };

    private static SecurityPolicyEffectiveValue EffectiveServers(PublicKeyEnrollmentPolicyServerScopeRead read) =>
        read.Succeeded
            ? SecurityPolicyEffectiveValue.Available(new SecurityPolicyStringListValue(read.Urls.IsDefault ? [] : read.Urls))
            : EffectiveFromFailure(read.Failure);

    private static SecurityPolicyEffectiveValue EffectiveFromFailure(PublicKeyNativeFailure? failure) =>
        failure is not null && IsDenied(failure)
            ? SecurityPolicyEffectiveValue.Denied
            : SecurityPolicyEffectiveValue.Unknown;

    private static SecurityPolicyCertificateReferenceListValue ToCertificateList(EfsRecoveryPolicyCodec.Policy policy) =>
        new(policy.Agents.Select(agent => agent.Reference).ToImmutableArray());

    private SecurityPolicyApplyResult ApplyCore(SecurityPolicyChangeSet changes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (changes.Family != Family || changes.Target != SecurityPolicyTarget.LocalMachine || changes.Changes.IsDefault)
        {
            return Refused(changes, null, "InvalidChangeSet", "The Public Key change set is malformed or targets another family.");
        }

        if (changes.Changes.IsEmpty)
        {
            return Result(changes, SecurityPolicyApplyStatus.NoOp, wrote: false, validation: SecurityPolicyValidationResult.Valid);
        }

        if (changes.Changes.Length != 1 || changes.Changes[0].EntryId != EfsRecoveryAgentsEntryId)
        {
            return Refused(changes, null, "UnsupportedEntry", "Only the verified EFS recovery-agent collection can be authored.");
        }

        SecurityPolicyEntryChange change = changes.Changes[0];
        SecurityPolicyCertificateReferenceListValue? desired = null;
        if (change is SecurityPolicySetValueChange set)
        {
            if (set.Value is not SecurityPolicyCertificateReferenceListValue list)
            {
                return ValidationRefused(changes, EfsRecoveryAgentsEntryId, SecurityPolicyValidationErrorCode.ValueTypeMismatch,
                    "The EFS recovery-agent setting requires a typed certificate-reference list.");
            }

            try
            {
                EfsRecoveryPolicyCodec.ValidateSelectedList(list);
            }
            catch (EfsRecoveryPolicyCodec.EfsFormatException error)
            {
                return ValidationRefused(changes, EfsRecoveryAgentsEntryId, SecurityPolicyValidationErrorCode.ConstraintViolation, error.Message, error.Code);
            }

            desired = list;
        }
        else if (change is not SecurityPolicyRemoveValueChange)
        {
            return Refused(changes, EfsRecoveryAgentsEntryId, "UnsupportedChange", "The requested EFS recovery-agent operation is not supported.");
        }

        SecurityPolicyFamilySnapshot current;
        try
        {
            current = ReadSnapshot(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return Result(changes, SecurityPolicyApplyStatus.Cancelled, wrote: false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return Failed(changes, "ReadBeforeApply", EfsRecoveryAgentsEntryId, error, wrote: false);
        }

        if (!string.Equals(current.Revision, changes.ExpectedRevision, StringComparison.Ordinal))
        {
            return Result(changes, SecurityPolicyApplyStatus.StaleRevision, wrote: false, refreshed: current);
        }

        SecurityPolicyEntryReadOutcome localEfs = current.Entries.Single(entry => entry.EntryId == EfsRecoveryAgentsEntryId);
        if (localEfs.Status != SecurityPolicyEntryReadStatus.Read)
        {
            return Refused(changes, EfsRecoveryAgentsEntryId, "EfsPolicyNotEditable", "The current Local GPO EFS state is incomplete or unsupported.");
        }

        if (desired is not null)
        {
            SecurityPolicyCertificateReferenceListValue? existingAgents =
                localEfs.Entry?.Configured.Value as SecurityPolicyCertificateReferenceListValue;
            try
            {
                EfsRecoveryPolicyCodec.ValidateNewAdmissions(desired, existingAgents, DateTime.UtcNow);
            }
            catch (EfsRecoveryPolicyCodec.EfsFormatException error)
            {
                return ValidationRefused(
                    changes,
                    EfsRecoveryAgentsEntryId,
                    SecurityPolicyValidationErrorCode.ConstraintViolation,
                    error.Message,
                    error.Code);
            }
        }

        if (change is SecurityPolicyRemoveValueChange && localEfs.Entry?.Configured.Status == SecurityPolicyConfiguredValueStatus.NotConfigured)
        {
            return Result(changes, SecurityPolicyApplyStatus.NoOp, wrote: false, validation: SecurityPolicyValidationResult.Valid, refreshed: current);
        }

        if (desired is not null && localEfs.Entry?.Configured.Value is SecurityPolicyCertificateReferenceListValue currentList &&
            CertificateListsEqual(currentList, desired))
        {
            return Result(changes, SecurityPolicyApplyStatus.NoOp, wrote: false, validation: SecurityPolicyValidationResult.Valid, refreshed: current);
        }

        bool stale = false;
        bool changed = false;
        GpoSaveResult? save = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            save = _store.Save(GpoSide.Machine, edit =>
            {
                string lockedRevision = ComputeRevision(edit.Pol, localReadSucceeded: true);
                if (!string.Equals(lockedRevision, changes.ExpectedRevision, StringComparison.Ordinal))
                {
                    stale = true;
                    return;
                }

                EfsRecoveryPolicyCodec.ValidateForEdit(edit.Pol);
                if (desired is not null)
                {
                    EfsRecoveryPolicyCodec.SetPolicy(edit.Pol, desired);
                }
                else
                {
                    EfsRecoveryPolicyCodec.RemovePolicy(edit.Pol);
                }

                changed = true;
            }, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return Result(changes, SecurityPolicyApplyStatus.Cancelled, wrote: false);
        }
        catch (EfsRecoveryPolicyCodec.EfsFormatException error)
        {
            return ValidationRefused(changes, EfsRecoveryAgentsEntryId, SecurityPolicyValidationErrorCode.UnsupportedValue, error.Message, error.Code);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return Failed(changes, "WriteEfsRecoveryPolicy", EfsRecoveryAgentsEntryId, error, wrote: save?.Wrote ?? changed);
        }

        if (stale)
        {
            SecurityPolicyFamilySnapshot latest = ReadSnapshot(CancellationToken.None);
            return Result(changes, SecurityPolicyApplyStatus.StaleRevision, wrote: false, refreshed: latest);
        }

        if (save is null || !save.Wrote)
        {
            SecurityPolicyFamilySnapshot latest = ReadSnapshot(CancellationToken.None);
            return Result(changes, SecurityPolicyApplyStatus.NoOp, wrote: false, validation: SecurityPolicyValidationResult.Valid, refreshed: latest);
        }

        SecurityPolicyFamilySnapshot readback;
        try
        {
            readback = ReadSnapshot(CancellationToken.None);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return Failed(changes, "ReadBackEfsRecoveryPolicy", EfsRecoveryAgentsEntryId, error, wrote: true);
        }

        SecurityPolicyEntryReadOutcome readbackEfs = readback.Entries.Single(entry => entry.EntryId == EfsRecoveryAgentsEntryId);
        bool matches = desired is null
            ? readbackEfs.Entry?.Configured.Status == SecurityPolicyConfiguredValueStatus.NotConfigured
            : readbackEfs.Entry?.Configured.Value is SecurityPolicyCertificateReferenceListValue actual && CertificateListsEqual(actual, desired);
        if (!matches)
        {
            SecurityPolicyException error = PolicyError("ReadBackEfsRecoveryPolicy", EfsRecoveryAgentsEntryId, "ReadbackMismatch", "The saved EFS recovery policy did not match its requested certificate list.");
            return Result(changes, SecurityPolicyApplyStatus.PartialFailure, wrote: true, validation: SecurityPolicyValidationResult.Valid,
                operations: [Operation(EfsRecoveryAgentsEntryId, SecurityPolicyOperationStatus.Completed), Operation(EfsRecoveryAgentsEntryId, SecurityPolicyOperationStatus.Failed, error.NativeErrorCode)],
                error: error, refreshed: readback);
        }

        if (save.RefreshFailure is not null)
        {
            SecurityPolicyException refreshError = ToPolicyException("RefreshMachinePolicy", EfsRecoveryAgentsEntryId, save.RefreshFailure);
            return Result(changes, SecurityPolicyApplyStatus.PartialFailure, wrote: true, validation: SecurityPolicyValidationResult.Valid,
                operations: [Operation(EfsRecoveryAgentsEntryId, SecurityPolicyOperationStatus.Completed), Operation(EfsRecoveryAgentsEntryId, SecurityPolicyOperationStatus.Failed, refreshError.NativeErrorCode)],
                error: refreshError, refreshed: readback);
        }

        return Result(changes, SecurityPolicyApplyStatus.Complete, wrote: true, validation: SecurityPolicyValidationResult.Valid,
            operations: [Operation(EfsRecoveryAgentsEntryId, SecurityPolicyOperationStatus.Completed)], refreshed: readback);
    }

    private static SecurityPolicyEntryReadOutcome Unsupported(
        string id,
        string message,
        SecurityPolicyConfiguredValue? configured = null,
        SecurityPolicyEffectiveValue? effective = null)
    {
        SecurityPolicyException error = PolicyError("ReadUnsupportedPublicKeySetting", id, "Unsupported", message);
        return Outcome(Entries[id], SecurityPolicyEntryReadStatus.Unsupported,
            configured ?? SecurityPolicyConfiguredValue.Unknown,
            effective ?? SecurityPolicyEffectiveValue.Unknown,
            error);
    }

    private static SecurityPolicyEntryReadOutcome Outcome(
        PublicKeyEntrySpec spec,
        SecurityPolicyEntryReadStatus status,
        SecurityPolicyConfiguredValue configured,
        SecurityPolicyEffectiveValue effective,
        SecurityPolicyException? error = null) =>
        new(spec.Id, status,
            new SecurityPolicyEntrySnapshot(
                new SecurityPolicyEntryDefinition(spec.Id, spec.Kind, spec.Constraint),
                configured,
                effective),
            error);

    private static IEnumerable<string> KeysAtOrBelow(PolDocument pol, string key) => pol.GetKeys().Where(candidate =>
        string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase) ||
        candidate.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase));

    private static SecurityPolicyEffectiveValue ReadEffectivePathOptions()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Policies\Microsoft\SystemCertificates\ChainEngine\Config",
                writable: false);
            object? raw = key?.GetValue("Options", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (raw is null) return SecurityPolicyEffectiveValue.Unknown;
            if (key!.GetValueKind("Options") != RegistryValueKind.DWord || raw is not int number)
            {
                return SecurityPolicyEffectiveValue.Unknown;
            }

            return SecurityPolicyEffectiveValue.Available(new SecurityPolicyIntegerValue(unchecked((uint)number)));
        }
        catch (UnauthorizedAccessException)
        {
            return SecurityPolicyEffectiveValue.Denied;
        }
        catch (SecurityException)
        {
            return SecurityPolicyEffectiveValue.Denied;
        }
        catch (IOException)
        {
            return SecurityPolicyEffectiveValue.Unknown;
        }
    }

    private static bool CertificateListsEqual(
        SecurityPolicyCertificateReferenceListValue first,
        SecurityPolicyCertificateReferenceListValue second) =>
        first.Certificates.Length == second.Certificates.Length &&
        first.Certificates.Zip(second.Certificates).All(pair =>
            string.Equals(pair.First.CertificateId, pair.Second.CertificateId, StringComparison.OrdinalIgnoreCase) &&
            pair.First.EncodedCertificate.AsSpan().SequenceEqual(pair.Second.EncodedCertificate.AsSpan()));

    private static SecurityPolicyException PkiError(string operation, string entryId, PublicKeyNativeFailure? failure) =>
        PolicyError(operation, entryId, failure?.Code ?? "PkiClientFailed", failure?.Message ?? "The PKIClient scope read failed.", failure?.Kind);

    private static SecurityPolicyException PolicyError(
        string operation,
        string? entryId,
        string code,
        string message,
        string? kind = null) =>
        new(SecurityPolicyFamily.PublicKey, operation, entryId, NativeError(code, kind), message);

    private static SecurityPolicyNativeErrorCode? NativeError(string code, string? kind = null)
    {
        if (Enum.TryParse(kind, ignoreCase: true, out SecurityPolicyNativeErrorKind errorKind))
        {
            return new SecurityPolicyNativeErrorCode(errorKind, code);
        }

        return new SecurityPolicyNativeErrorCode(
            string.IsNullOrWhiteSpace(kind) && code == "5"
                ? SecurityPolicyNativeErrorKind.Win32
                : SecurityPolicyNativeErrorKind.Provider,
            code);
    }

    private static SecurityPolicyEntryReadStatus MapFailureStatus(SecurityPolicyException error) =>
        IsDenied(error.NativeErrorCode)
            ? SecurityPolicyEntryReadStatus.Denied
            : SecurityPolicyEntryReadStatus.Failed;

    private static bool IsDenied(PublicKeyNativeFailure? failure) =>
        failure is not null && Enum.TryParse(failure.Kind, ignoreCase: true, out SecurityPolicyNativeErrorKind kind) &&
        IsAccessDenied(kind, failure.Code);

    private static bool IsDenied(SecurityPolicyNativeErrorCode? error) =>
        error is not null && IsAccessDenied(error.Kind, error.Code);

    private static bool IsAccessDenied(SecurityPolicyNativeErrorKind kind, string code) => kind switch
    {
        SecurityPolicyNativeErrorKind.Win32 => code is "5" or "1314",
        SecurityPolicyNativeErrorKind.HResult => code.Equals("0x80070005", StringComparison.OrdinalIgnoreCase) ||
            code.Equals("0x80070522", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    private static SecurityPolicyException ToPolicyException(string operation, string? entryId, Exception error)
    {
        string code = error switch
        {
            GpoStoreException gpo => gpo.Win32Error.ToString(CultureInfo.InvariantCulture),
            UnauthorizedAccessException => "5",
            SecurityException => "5",
            _ => error.GetType().Name,
        };
        string? kind = error is GpoStoreException ? "Win32" : null;
        return PolicyError(operation, entryId, code, "The Public Key policy source could not be read.", kind);
    }

    private static string ComputeRevision(PolDocument? pol, bool localReadSucceeded)
    {
        byte[] bytes = pol?.ToBytes() ?? [];
        byte[] data = new byte[bytes.Length + 1];
        data[0] = localReadSucceeded ? (byte)1 : (byte)0;
        bytes.CopyTo(data, 1);
        return Convert.ToHexString(SHA256.HashData(data));
    }

    private static SecurityPolicyApplyResult ValidationRefused(
        SecurityPolicyChangeSet changes,
        string entryId,
        SecurityPolicyValidationErrorCode code,
        string message,
        string nativeCode = "ValidationFailed")
    {
        var validation = SecurityPolicyValidationResult.Invalid([new SecurityPolicyValidationError(code, entryId)]);
        SecurityPolicyException error = PolicyError("ValidateEfsRecoveryPolicy", entryId, nativeCode, message);
        return Result(changes, SecurityPolicyApplyStatus.ValidationRefused, wrote: false, validation: validation,
            operations: [Operation(entryId, SecurityPolicyOperationStatus.Failed, error.NativeErrorCode)], error: error);
    }

    private static SecurityPolicyApplyResult Refused(SecurityPolicyChangeSet changes, string? entryId, string code, string message)
    {
        SecurityPolicyException error = PolicyError("ValidateChangeSet", entryId, code, message);
        return Result(changes, SecurityPolicyApplyStatus.ValidationRefused, wrote: false,
            validation: SecurityPolicyValidationResult.Invalid([new SecurityPolicyValidationError(
                entryId is null ? SecurityPolicyValidationErrorCode.InvalidEntryId : SecurityPolicyValidationErrorCode.UnsupportedValue,
                entryId)]),
            operations: [Operation(entryId ?? string.Empty, SecurityPolicyOperationStatus.Failed, error.NativeErrorCode)], error: error);
    }

    private static SecurityPolicyApplyResult Failed(SecurityPolicyChangeSet changes, string operation, string entryId, Exception error, bool wrote)
    {
        SecurityPolicyException policyError = error as SecurityPolicyException ?? ToPolicyException(operation, entryId, error);
        SecurityPolicyApplyStatus status = policyError.NativeErrorCode?.Code == "5"
            ? SecurityPolicyApplyStatus.AccessDenied
            : wrote ? SecurityPolicyApplyStatus.PartialFailure : SecurityPolicyApplyStatus.ValidationRefused;
        return Result(changes, status, wrote, validation: SecurityPolicyValidationResult.Valid,
            operations: [Operation(entryId, wrote ? SecurityPolicyOperationStatus.Completed : SecurityPolicyOperationStatus.Failed, policyError.NativeErrorCode)],
            error: policyError);
    }

    private static SecurityPolicyApplyOperation Operation(
        string entryId,
        SecurityPolicyOperationStatus status,
        SecurityPolicyNativeErrorCode? code = null) =>
        new("ApplyEfsRecoveryAgents", [entryId], status, code);

    private static SecurityPolicyApplyResult Result(
        SecurityPolicyChangeSet changes,
        SecurityPolicyApplyStatus status,
        bool wrote,
        SecurityPolicyValidationResult? validation = null,
        ImmutableArray<SecurityPolicyApplyOperation> operations = default,
        SecurityPolicyFamilySnapshot? refreshed = null,
        SecurityPolicyException? error = null) =>
        new(SecurityPolicyFamily.PublicKey, changes.Target, status, wrote, validation, operations,
            refreshed is null ? ImmutableArray<SecurityPolicyFamilySnapshot>.Empty : [refreshed], error);

    private static SecurityPolicyException PolicyError(string operation, string? entryId, string code, string message) =>
        new(SecurityPolicyFamily.PublicKey, operation, entryId,
            code == "5" ? new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Win32, code) :
                new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, code),
            message);

    private static SecurityPolicyIntegerConstraint IntegerConstraint(long min, long max) => new(min, max);

    private sealed record PublicKeyEntrySpec(
        string Id,
        string Caption,
        string ResourceKey,
        SecurityPolicyValueKind Kind,
        SecurityPolicyValueConstraint Constraint);
}
