using Bwc.Core;
using Bwc.SecurityPolicy;

namespace Bwc.Secpol;

internal static class SecpolConfiguredReadback
{
    public static SecurityPolicyFamilySnapshot? FindRefreshedSnapshot(SecurityPolicyApplyResult result) =>
        result.RefreshedSnapshots.IsDefaultOrEmpty
            ? null
            : result.RefreshedSnapshots.FirstOrDefault(snapshot =>
                snapshot.Family == result.Family && snapshot.Target == result.Target);

    /// <summary>The row of an entry. A row that is gone counts as unknown, so the sheet shows no old value for it.</summary>
    public static SecurityPolicyEntryReadOutcome FindOutcome(SecurityPolicyFamilySnapshot snapshot, string entryId) =>
        snapshot.Entries.FirstOrDefault(item => string.Equals(item.EntryId, entryId, StringComparison.Ordinal))
        ?? new SecurityPolicyEntryReadOutcome(entryId, SecurityPolicyEntryReadStatus.Unknown);

    /// <summary>Reads the policy again after a save. The snapshot is null when that failed.</summary>
    public static async Task<(SecurityPolicyFamilySnapshot? Snapshot, SecurityPolicyNativeErrorCode? Error)> TryReadLatestAsync(
        ISecurityPolicyProvider provider,
        SecurityPolicyFamily family,
        SecurityPolicyTarget target)
    {
        try
        {
            return (await provider.ReadAsync(new SecurityPolicyReadRequest(family, target), CancellationToken.None), null);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"The {family} policy could not be read again ({error.GetType().Name}).");
            return (null, (error as SecurityPolicyException)?.NativeErrorCode);
        }
    }

    public static bool TryFindConfiguredEntry(
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyChangeSet changes,
        SecurityPolicyEntryChange change,
        out SecurityPolicyEntryReadOutcome? match)
    {
        match = null;
        if (snapshot.Family != changes.Family || snapshot.Target != changes.Target ||
            snapshot.Entries.IsDefaultOrEmpty)
        {
            return false;
        }

        foreach (SecurityPolicyEntryReadOutcome candidate in snapshot.Entries)
        {
            if (!string.Equals(candidate.EntryId, change.EntryId, StringComparison.Ordinal))
            {
                continue;
            }

            if (match is not null)
            {
                match = null;
                return false;
            }

            match = candidate;
        }

        SecurityPolicyEntrySnapshot? entry = match?.Entry;
        if (entry?.Definition is null ||
            !string.Equals(entry.Definition.Id, change.EntryId, StringComparison.Ordinal))
        {
            return false;
        }

        if (change is SecurityPolicyRemoveValueChange)
        {
            return entry.Configured.Status == SecurityPolicyConfiguredValueStatus.NotConfigured &&
                entry.Configured.Value is null;
        }

        if (change is not SecurityPolicySetValueChange setValue ||
            entry.Configured.Status != SecurityPolicyConfiguredValueStatus.Configured ||
            entry.Configured.Value is null ||
            entry.Configured.Value.GetType() != setValue.Value.GetType())
        {
            return false;
        }

        return true;
    }
}
