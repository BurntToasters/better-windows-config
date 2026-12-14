using Bwc.SecurityPolicy;

namespace Bwc.Secpol;

internal static class SecpolConfiguredReadback
{
    public static SecurityPolicyFamilySnapshot? FindRefreshedSnapshot(SecurityPolicyApplyResult result) =>
        result.RefreshedSnapshots.IsDefaultOrEmpty
            ? null
            : result.RefreshedSnapshots.FirstOrDefault(snapshot =>
                snapshot.Family == result.Family && snapshot.Target == result.Target);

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
