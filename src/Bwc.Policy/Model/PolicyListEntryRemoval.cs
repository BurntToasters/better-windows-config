using Bwc.Policy.Admx;

namespace Bwc.Policy.Model;

/// <summary>Computes which snapshot rows are no longer represented by an edited list.</summary>
public static class PolicyListEntryRemoval
{
    /// <summary>Returns the old entries that are not represented in the final list.</summary>
    /// <param name="list">The list definition.</param>
    /// <param name="oldEntries">The entries from the loaded policy snapshot, including their stored names.</param>
    /// <param name="finalEntries">The rows after editing.</param>
    /// <returns>The old entries to put in <see cref="ListValue.Removed"/>.</returns>
    public static IReadOnlyList<ListEntry> FindRemoved(
        ListElement list,
        IReadOnlyList<ListEntry> oldEntries,
        IReadOnlyList<ListEntry> finalEntries)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(oldEntries);
        ArgumentNullException.ThrowIfNull(finalEntries);

        if (list.ExplicitValue)
        {
            var keptNames = new HashSet<string?>(finalEntries.Count, StringComparer.OrdinalIgnoreCase);
            for (var finalIndex = 0; finalIndex < finalEntries.Count; finalIndex++)
            {
                keptNames.Add(finalEntries[finalIndex].Name);
            }

            var removed = new List<ListEntry>();
            for (var oldIndex = 0; oldIndex < oldEntries.Count; oldIndex++)
            {
                var old = oldEntries[oldIndex];
                if (!keptNames.Contains(old.Name))
                {
                    removed.Add(old);
                }
            }

            return removed;
        }

        if (list.ValuePrefix is not null)
        {
            var keptEntries = new HashSet<PrefixedEntry>(finalEntries.Count, PrefixedEntryComparer.Instance);
            for (var finalIndex = 0; finalIndex < finalEntries.Count; finalIndex++)
            {
                var final = finalEntries[finalIndex];
                var finalName = PolicyRules.ListEntryName(list, finalIndex, final);
                keptEntries.Add(new PrefixedEntry(finalName, final.Data));
            }

            var removed = new List<ListEntry>();
            for (var oldIndex = 0; oldIndex < oldEntries.Count; oldIndex++)
            {
                var old = oldEntries[oldIndex];
                var oldName = old.Name ?? PolicyRules.ListEntryName(list, oldIndex, old);
                if (!keptEntries.Contains(new PrefixedEntry(oldName, old.Data)))
                {
                    removed.Add(old);
                }
            }

            return removed;
        }

        var keptData = new HashSet<string>(finalEntries.Count, StringComparer.Ordinal);
        for (var finalIndex = 0; finalIndex < finalEntries.Count; finalIndex++)
        {
            keptData.Add(finalEntries[finalIndex].Data);
        }

        var plainRemoved = new List<ListEntry>();
        for (var oldIndex = 0; oldIndex < oldEntries.Count; oldIndex++)
        {
            var old = oldEntries[oldIndex];
            if (!keptData.Contains(old.Data))
            {
                plainRemoved.Add(old);
            }
        }

        return plainRemoved;
    }

    private readonly record struct PrefixedEntry(string Name, string Data);

    private sealed class PrefixedEntryComparer : IEqualityComparer<PrefixedEntry>
    {
        public static PrefixedEntryComparer Instance { get; } = new();

        public bool Equals(PrefixedEntry left, PrefixedEntry right) =>
            StringComparer.OrdinalIgnoreCase.Equals(left.Name, right.Name)
            && StringComparer.Ordinal.Equals(left.Data, right.Data);

        public int GetHashCode(PrefixedEntry entry) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(entry.Name),
                StringComparer.Ordinal.GetHashCode(entry.Data));
    }
}
