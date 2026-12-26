using System.Collections.Immutable;
using System.Globalization;
using Microsoft.Management.Infrastructure;

namespace Bwc.SecurityPolicy.Firewall;

public sealed partial class FirewallPolicyProvider
{
    private void AppendProfileEntries(
        ImmutableArray<CimInstance> profiles,
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        IDictionary<string, CimInstance> nativeProfiles,
        IReadOnlyDictionary<string, CimInstance> activeProfiles,
        IReadOnlyDictionary<string, SecurityPolicyException> activeProfileErrors)
    {
        foreach (var _ in profiles.Where(profile => string.IsNullOrWhiteSpace(GetString(profile, "Name"))))
        {
            entries.Add(FailedOutcome(
                "firewall.profile.unknown.identity",
                ProviderFailure("ReadLocalFirewallProfiles", "ProfileNameUnavailable", null)));
        }

        var known = GroupByName(profiles);
        foreach (var profileName in ProfileNames)
        {
            if (!known.TryGetValue(profileName, out var matches))
            {
                var error = ProviderFailure("ReadLocalFirewallProfiles", $"ProfileMissing:{profileName}", null);
                AppendFailedProfileEntries(entries, error, activeProfiles, activeProfileErrors, profileName);
                continue;
            }

            if (matches.Length != 1)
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
        var known = GroupByName(profiles);
        foreach (var profileName in ProfileNames)
        {
            if (!known.TryGetValue(profileName, out var matches))
            {
                activeProfileErrors[profileName] = new SecurityPolicyException(
                    SecurityPolicyFamily.Firewall,
                    "ReadActiveFirewallProfiles",
                    null,
                    new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, $"ActiveProfileMissing:{profileName}"),
                    "The active firewall provider did not return the requested profile.");
            }
            else if (matches.Length != 1)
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

    private static Dictionary<string, CimInstance[]> GroupByName(ImmutableArray<CimInstance> profiles) =>
        profiles
            .Where(profile => !string.IsNullOrWhiteSpace(GetString(profile, "Name")))
            .GroupBy(profile => GetString(profile, "Name")!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);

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
            return Unreadable("PropertyUnavailable", "The local firewall provider did not return a profile property.");
        }

        ushort raw;
        try
        {
            raw = Convert.ToUInt16(propertyValue, CultureInfo.InvariantCulture);
        }
        catch (Exception error) when (error is FormatException or InvalidCastException or OverflowException)
        {
            return Unreadable(
                "ProfileValueDecodeFailed",
                "The local firewall provider returned a profile value with an unsupported representation.",
                error);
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

        SecurityPolicyEntryReadOutcome Unreadable(string code, string message, Exception? inner = null) =>
            new(
                entryId,
                SecurityPolicyEntryReadStatus.Failed,
                CreateEntry(entryId, field.Kind, field.Constraint, SecurityPolicyConfiguredValue.Unknown, effective.Value),
                new SecurityPolicyException(
                    SecurityPolicyFamily.Firewall,
                    "ReadLocalFirewallProfiles",
                    entryId,
                    new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, code),
                    message,
                    inner));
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

#if !BWC_E2E
    private SecurityPolicyApplyResult ApplyCore(SecurityPolicyChangeSet changes, CancellationToken cancellationToken) =>
        ApplyOnCurrentState(
            changes,
            "ReadBeforeFirewallProfileEdit",
            "CheckFirewallRevision",
            cancellationToken,
            (session, before) => WriteFirewallProfiles(session, before, changes, cancellationToken));

    private SecurityPolicyApplyResult WriteFirewallProfiles(
        NetSecuritySession session,
        NativeReadState before,
        SecurityPolicyChangeSet changes,
        CancellationToken cancellationToken)
    {
        var operations = ImmutableArray.CreateBuilder<SecurityPolicyApplyOperation>();
        var affectedEntryIds = ChangedIds(changes);
        var wrote = false;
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
                return CancelledProfileEdit(session, changes, operations, ids, wrote);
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
                return CancelledProfileEdit(session, changes, operations, ids, wrote);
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

    /// <summary>The result of a cancel between two profiles: what is written stays and must match the reread.</summary>
    private SecurityPolicyApplyResult CancelledProfileEdit(
        NetSecuritySession session,
        SecurityPolicyChangeSet changes,
        ImmutableArray<SecurityPolicyApplyOperation>.Builder operations,
        ImmutableArray<string> ids,
        bool wrote)
    {
        var reread = TryReadAfterWrite(session, operations, ids);
        SecurityPolicyException? failure = reread.Error;
        var completedIds = GetCompletedEntryIds(operations);
        if (failure is null && wrote && (reread.Snapshot is null || !ChangesMatchSnapshot(changes, reread.Snapshot, completedIds)))
        {
            failure = ProviderFailure("VerifyLocalFirewallProfileEdit", "ReadbackMismatch", null);
            operations.Add(new SecurityPolicyApplyOperation(
                "VerifyLocalFirewallProfileEdit",
                completedIds,
                SecurityPolicyOperationStatus.Failed,
                failure.NativeErrorCode));
        }

        ImmutableArray<SecurityPolicyFamilySnapshot> snapshots = reread.Snapshot is null ? [] : [reread.Snapshot];
        return failure is not null
            ? ApplyFailure(changes, SecurityPolicyApplyStatus.PartialFailure, failure, operations.ToImmutable(), wrote, snapshots)
            : new SecurityPolicyApplyResult(
                Family,
                changes.Target,
                SecurityPolicyApplyStatus.Cancelled,
                wrote,
                Operations: operations.ToImmutable(),
                RefreshedSnapshots: snapshots);
    }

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

    private sealed record EffectiveChange(ProfileField Field, SecurityPolicyEntryChange Change);
#endif
}
