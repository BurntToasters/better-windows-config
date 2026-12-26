#if !BWC_E2E
using System.Collections.Immutable;
using Microsoft.Management.Infrastructure;

namespace Bwc.SecurityPolicy.Firewall;

public sealed partial class FirewallPolicyProvider
{
    private SecurityPolicyApplyResult ApplyFirewallRuleCore(SecurityPolicyChangeSet changes, CancellationToken cancellationToken) =>
        ApplyOnCurrentState(
            changes,
            "ReadBeforeFirewallRuleEdit",
            "CheckFirewallRuleRevision",
            cancellationToken,
            (session, before) => WriteFirewallRules(session, before, changes, cancellationToken));

    private SecurityPolicyApplyResult WriteFirewallRules(
        NetSecuritySession session,
        NativeReadState before,
        SecurityPolicyChangeSet changes,
        CancellationToken cancellationToken)
    {
        var operations = ImmutableArray.CreateBuilder<SecurityPolicyApplyOperation>();
        ImmutableArray<string> changedIds = ChangedIds(changes);
        bool wrote = false;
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
                : TryParseRuleIdentityEntryId(change.EntryId, out string identity)
                    ? identity
                    : string.Empty;

    private static string GetRuleIdentityForGroup(IEnumerable<SecurityPolicyEntryChange> group)
    {
        SecurityPolicyEntryChange first = group.First();
        if (TryParseRuleFieldEntryId(first.EntryId, out string fieldIdentity, out _) ||
            TryParseRuleIdentityEntryId(first.EntryId, out fieldIdentity))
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
        var main = new List<FirewallNativeValue>();
        var filters = new List<FirewallNativeValue>();
        foreach ((string token, SecurityPolicyValue value) in GetDraftValues(draft))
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
            (_, SecurityPolicyStringValue text) => FirewallRuleValidator.SpellLikeWindows(field.Token, text.Value),
            (_, SecurityPolicyStringListValue strings) =>
                strings.Values.Select(item => FirewallRuleValidator.SpellLikeWindows(field.Token, item)).ToArray(),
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

                var expectedValues = GetDraftValues(create.Draft).Add(("enabled", new SecurityPolicyBooleanValue(true)));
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

            if (TryParseRuleIdentityEntryId(change.EntryId, out string deletedIdentity))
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

        return FirewallRuleValidator.SameValue(token, expected, actual);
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
}
#endif
