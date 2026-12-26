using System.Collections.Immutable;
using System.Globalization;
using Microsoft.Management.Infrastructure;

namespace Bwc.SecurityPolicy.Firewall;

public sealed partial class FirewallPolicyProvider
{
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

#if !BWC_E2E
    private SecurityPolicyApplyResult ApplyConnectionSecurityDescriptionCore(
        SecurityPolicyChangeSet changes,
        CancellationToken cancellationToken) =>
        ApplyOnCurrentState(
            changes,
            "ReadBeforeConnectionSecurityDescriptionEdit",
            "CheckConnectionSecurityRuleRevision",
            cancellationToken,
            (session, before) => WriteConnectionSecurityDescription(session, before, changes, cancellationToken));

    private SecurityPolicyApplyResult WriteConnectionSecurityDescription(
        NetSecuritySession session,
        NativeReadState before,
        SecurityPolicyChangeSet changes,
        CancellationToken cancellationToken)
    {
        ImmutableArray<string> changedIds = ChangedIds(changes);
        var operations = ImmutableArray.CreateBuilder<SecurityPolicyApplyOperation>();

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
#endif
}
