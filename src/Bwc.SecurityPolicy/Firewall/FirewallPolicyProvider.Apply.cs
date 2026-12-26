#if !BWC_E2E
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Bwc.Gpo.Refresh;
using Bwc.Gpo.Store;

namespace Bwc.SecurityPolicy.Firewall;

/// <content>The frame of every apply: check, open, compare the revision, write, refresh. Not in the E2E build.</content>
public sealed partial class FirewallPolicyProvider
{
    private readonly IPolicyRefresher _refresher;

    /// <summary>For the engine tests: another native store and another refresher.</summary>
    internal FirewallPolicyProvider(
        SecurityPolicyFamily family,
        Func<NetSecuritySession> openSession,
        IPolicyRefresher refresher)
    {
        Family = CheckFamily(family);
        _openSession = openSession ?? throw new ArgumentNullException(nameof(openSession));
        _refresher = refresher ?? throw new ArgumentNullException(nameof(refresher));
    }

    /// <summary>
    /// Asks Windows to use the saved policy now, because the NetSecurity provider only saves it. This runs once for an
    /// apply, after its last write and reread. An apply that saved only a part needs it too.
    /// </summary>
    private SecurityPolicyApplyResult RefreshAfterWrite(SecurityPolicyChangeSet changes, SecurityPolicyApplyResult result)
    {
        if (!result.Wrote)
        {
            return result;
        }

        try
        {
            _refresher.Refresh(GpoSide.Machine);
            return result with
            {
                Operations = result.Operations.Add(new SecurityPolicyApplyOperation(
                    RefreshOperation, ChangedIds(changes), SecurityPolicyOperationStatus.Completed)),
            };
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            SecurityPolicyException failure = ToRefreshException(error);
            return result with
            {
                Status = result.Status == SecurityPolicyApplyStatus.Complete ? SecurityPolicyApplyStatus.PartialFailure : result.Status,
                Operations = result.Operations.Add(new SecurityPolicyApplyOperation(
                    RefreshOperation, ChangedIds(changes), SecurityPolicyOperationStatus.Failed, failure.NativeErrorCode)),
                Error = result.Error ?? failure,
            };
        }
    }

    private SecurityPolicyException ToRefreshException(Exception error)
    {
        SecurityPolicyNativeErrorCode native = error is GpoStoreException store
            ? new SecurityPolicyNativeErrorCode(
                SecurityPolicyNativeErrorKind.Win32, store.Win32Error.ToString(CultureInfo.InvariantCulture))
            : new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, error.GetType().Name);
        return new SecurityPolicyException(
            Family,
            RefreshOperation,
            null,
            native,
            $"The local firewall policy is saved, but Windows did not refresh its policy ({native.Code}).",
            error);
    }

    /// <summary>
    /// Opens the local store, reads it and compares the revision, so that <paramref name="write"/> only runs on the state
    /// that the caller saw. Every other outcome is returned as the finished result.
    /// </summary>
    private SecurityPolicyApplyResult ApplyOnCurrentState(
        SecurityPolicyChangeSet changes,
        string readOperation,
        string revisionOperation,
        CancellationToken cancellationToken,
        Func<NetSecuritySession, NativeReadState, SecurityPolicyApplyResult> write)
    {
        NetSecuritySession session;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            session = _openSession();
        }
        catch (OperationCanceledException)
        {
            return CancelledBeforeWrite(changes);
        }
        catch (Exception error)
        {
            return FailedBeforeWrite(changes, "OpenLocalNetSecurityCimSession", error);
        }

        using (session)
        {
            NativeReadState before;
            try
            {
                before = ReadState(session, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return CancelledBeforeWrite(changes);
            }
            catch (Exception error)
            {
                return FailedBeforeWrite(changes, readOperation, error);
            }

            if (!string.Equals(changes.ExpectedRevision, before.Snapshot.Revision, StringComparison.Ordinal))
            {
                SecurityPolicyException stale = ProviderFailure(revisionOperation, "StaleRevision", null);
                return ApplyFailure(
                    changes,
                    SecurityPolicyApplyStatus.StaleRevision,
                    stale,
                    [new SecurityPolicyApplyOperation(
                        revisionOperation, ChangedIds(changes), SecurityPolicyOperationStatus.NotStarted, stale.NativeErrorCode)],
                    false,
                    [before.Snapshot]);
            }

            return write(session, before);
        }
    }

    private static ImmutableArray<string> ChangedIds(SecurityPolicyChangeSet changes) =>
        changes.Changes.Select(change => change.EntryId).ToImmutableArray();

    private SecurityPolicyApplyResult FailedBeforeWrite(SecurityPolicyChangeSet changes, string operation, Exception error)
    {
        SecurityPolicyException failure = ToProviderException(operation, null, error);
        return ApplyFailure(
            changes,
            GetFailureStatus(failure),
            failure,
            [new SecurityPolicyApplyOperation(
                operation, ChangedIds(changes), SecurityPolicyOperationStatus.Failed, failure.NativeErrorCode)],
            false,
            []);
    }

    private (SecurityPolicyFamilySnapshot? Snapshot, SecurityPolicyException? Error) TryReadAfterWrite(
        NetSecuritySession session,
        ImmutableArray<SecurityPolicyApplyOperation>.Builder operations,
        ImmutableArray<string> entryIds)
    {
        try
        {
            var readback = ReadState(session, CancellationToken.None).Snapshot;
            return (readback, null);
        }
        catch (Exception error)
        {
            var failure = ToProviderException("ReadBackLocalFirewallPolicy", entryIds.FirstOrDefault(), error);
            operations.Add(new SecurityPolicyApplyOperation(
                "ReadBackLocalFirewallPolicy",
                entryIds,
                SecurityPolicyOperationStatus.Failed,
                failure.NativeErrorCode));
            return (null, failure);
        }
    }

    private SecurityPolicyApplyResult ApplyFailure(
        SecurityPolicyChangeSet changes,
        SecurityPolicyApplyStatus status,
        SecurityPolicyException error,
        ImmutableArray<SecurityPolicyApplyOperation> operations,
        bool wrote,
        ImmutableArray<SecurityPolicyFamilySnapshot> snapshots) =>
        new(
            Family,
            changes.Target,
            status,
            wrote,
            Validation: status == SecurityPolicyApplyStatus.ValidationRefused
                ? SecurityPolicyValidationResult.Invalid(
                    changes.Changes.Select(change => new SecurityPolicyValidationError(
                        SecurityPolicyValidationErrorCode.UnsupportedValue,
                        change.EntryId)).ToImmutableArray())
                : null,
            Operations: operations,
            RefreshedSnapshots: snapshots,
            Error: error);

    private static SecurityPolicyApplyStatus GetFailureStatus(SecurityPolicyException error) =>
        IsAccessDenied(error)
            ? SecurityPolicyApplyStatus.AccessDenied
            : SecurityPolicyApplyStatus.PartialFailure;

    private static bool ContainsFirewallRuleChanges(SecurityPolicyChangeSet changes) =>
        changes.Changes.Any(change => change is FirewallRuleCreateChange ||
            TryParseRuleFieldEntryId(change.EntryId, out _, out _) ||
            TryParseRuleIdentityEntryId(change.EntryId, out _));

    private static bool ContainsConnectionSecurityDescriptionChanges(SecurityPolicyChangeSet changes) =>
        changes.Changes.Any(change => TryParseConnectionSecurityDescriptionEntryId(change.EntryId, out _));

    private SecurityPolicyValidationResult ValidateChanges(SecurityPolicyChangeSet changes)
    {
        var errors = ImmutableArray.CreateBuilder<SecurityPolicyValidationError>();
        if (changes.Target != SecurityPolicyTarget.LocalMachine)
        {
            errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidTarget));
        }

        if (string.IsNullOrWhiteSpace(changes.ExpectedRevision))
        {
            errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidRevision));
        }

        bool hasConnectionDescriptionChanges = ContainsConnectionSecurityDescriptionChanges(changes);
        if (hasConnectionDescriptionChanges)
        {
            if (Family != SecurityPolicyFamily.ConnectionSecurity)
            {
                errors.AddRange(changes.Changes.Select(change => new SecurityPolicyValidationError(
                    SecurityPolicyValidationErrorCode.UnsupportedValue,
                    change.EntryId)));
                return SecurityPolicyValidationResult.Invalid(errors.ToImmutable());
            }

            if (changes.Changes.Length != 1 ||
                changes.Changes[0] is not SecurityPolicySetValueChange descriptionChange ||
                !TryParseConnectionSecurityDescriptionEntryId(descriptionChange.EntryId, out _))
            {
                errors.AddRange(changes.Changes.Select(change => new SecurityPolicyValidationError(
                    SecurityPolicyValidationErrorCode.UnsupportedValue,
                    change.EntryId)));
            }
            else if (FirewallRuleValidator.CheckField("description", descriptionChange.Value) is { } descriptionProblem)
            {
                errors.Add(new SecurityPolicyValidationError(ToErrorCode(descriptionProblem), descriptionChange.EntryId));
            }

            return errors.Count == 0
                ? SecurityPolicyValidationResult.Valid
                : SecurityPolicyValidationResult.Invalid(errors.Distinct().ToImmutableArray());
        }

        bool hasRuleChanges = ContainsFirewallRuleChanges(changes);
        if (hasRuleChanges && Family != SecurityPolicyFamily.Firewall)
        {
            errors.AddRange(changes.Changes.Select(change => new SecurityPolicyValidationError(
                SecurityPolicyValidationErrorCode.UnsupportedValue,
                change.EntryId)));
            return SecurityPolicyValidationResult.Invalid(errors.ToImmutable());
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var change in changes.Changes)
        {
            if (!seen.Add(change.EntryId))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.DuplicateEntry, change.EntryId));
                continue;
            }

            if (change is FirewallRuleCreateChange create)
            {
                if (Family != SecurityPolicyFamily.Firewall || !hasRuleChanges)
                {
                    errors.Add(new SecurityPolicyValidationError(
                        SecurityPolicyValidationErrorCode.UnsupportedValue,
                        change.EntryId));
                }
                else if (FirewallRuleValidator.CheckDraft(create.Draft) is [var draftProblem, ..])
                {
                    errors.Add(new SecurityPolicyValidationError(ToErrorCode(draftProblem), change.EntryId));
                }

                continue;
            }

            if (hasRuleChanges)
            {
                if (FindProfileField(change.EntryId) is not null)
                {
                    errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, change.EntryId));
                    continue;
                }

                if (TryParseRuleFieldEntryId(change.EntryId, out _, out FirewallRuleField? ruleField))
                {
                    if (change is SecurityPolicySetValueChange setRuleValue)
                    {
                        if (FirewallRuleValidator.CheckField(ruleField!.Token, setRuleValue.Value) is { } problem)
                        {
                            errors.Add(new SecurityPolicyValidationError(ToErrorCode(problem), change.EntryId));
                        }
                    }
                    else
                    {
                        errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, change.EntryId));
                    }

                    continue;
                }

                if (TryParseRuleIdentityEntryId(change.EntryId, out _) && change is SecurityPolicyRemoveValueChange)
                {
                    continue;
                }

                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidEntryId, change.EntryId));
                continue;
            }

            var field = FindProfileField(change.EntryId);
            if (field is null)
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidEntryId, change.EntryId));
                continue;
            }

            if (change is SecurityPolicySetValueChange set)
            {
                var validationError = ValidateSetValue(field, set.Value);
                if (validationError is not null)
                {
                    errors.Add(new SecurityPolicyValidationError(validationError.Value, change.EntryId));
                }
            }
            else if (change is not SecurityPolicyRemoveValueChange)
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, change.EntryId));
            }
        }

        return errors.Count == 0
            ? SecurityPolicyValidationResult.Valid
            : SecurityPolicyValidationResult.Invalid(errors.Distinct().ToImmutableArray());
    }

    private static SecurityPolicyValidationErrorCode ToErrorCode(FirewallRuleProblem problem) => problem.Kind switch
    {
        FirewallRuleProblemKind.Missing => SecurityPolicyValidationErrorCode.MissingValue,
        FirewallRuleProblemKind.WrongType => SecurityPolicyValidationErrorCode.ValueTypeMismatch,
        _ => SecurityPolicyValidationErrorCode.ConstraintViolation,
    };

    private static bool TryParseRuleFieldEntryId(string entryId, out string nativeRuleId, out FirewallRuleField? field)
    {
        nativeRuleId = string.Empty;
        field = null;
        const string prefix = "firewall.rule.";
        if (!entryId.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        int separator = entryId.IndexOf('.', prefix.Length);
        if (separator < 0 || !TryDecodeIdentity(entryId[prefix.Length..separator], out string identity))
        {
            return false;
        }

        field = FindFirewallRuleField(entryId[(separator + 1)..]);
        if (field is null)
        {
            return false;
        }

        nativeRuleId = identity;
        return true;
    }

    private static bool TryParseConnectionSecurityDescriptionEntryId(string entryId, out string nativeRuleId) =>
        TryParseEntryId(entryId, "connection-security.rule.", ".description", out nativeRuleId);

    private static bool TryParseRuleIdentityEntryId(string entryId, out string nativeRuleId) =>
        TryParseEntryId(entryId, "firewall.rule.", ".identity", out nativeRuleId);

    private static bool TryParseEntryId(string entryId, string prefix, string suffix, out string nativeRuleId)
    {
        nativeRuleId = string.Empty;
        return entryId.Length > prefix.Length + suffix.Length &&
            entryId.StartsWith(prefix, StringComparison.Ordinal) && entryId.EndsWith(suffix, StringComparison.Ordinal) &&
            TryDecodeIdentity(entryId[prefix.Length..^suffix.Length], out nativeRuleId);
    }

    /// <summary>Reads what <see cref="EncodeIdentity"/> wrote and accepts no other spelling of the same bytes.</summary>
    private static bool TryDecodeIdentity(string encoded, out string nativeRuleId)
    {
        nativeRuleId = string.Empty;
        if (!encoded.StartsWith("b64-", StringComparison.Ordinal))
        {
            return false;
        }

        string base64 = encoded[4..].Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + ((4 - base64.Length % 4) % 4), '=');
        string decoded;
        try
        {
            decoded = Encoding.UTF8.GetString(Convert.FromBase64String(base64));
        }
        catch (FormatException)
        {
            return false;
        }

        if (decoded.Length == 0 || !string.Equals(EncodeIdentity(decoded), encoded, StringComparison.Ordinal))
        {
            return false;
        }

        nativeRuleId = decoded;
        return true;
    }
}
#endif
