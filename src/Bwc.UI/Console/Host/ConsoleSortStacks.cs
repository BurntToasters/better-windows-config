using Bwc.UI.Console.List;

namespace Bwc.UI.Console.Host;

/// <summary>Reads, applies and saves the ordered sort keys shared by console lists.</summary>
public sealed class ConsoleSortStacks
{
    private readonly Dictionary<string, List<ConsoleListSortKey>> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<ConsoleListSortKey>> _legacyEntries = new(StringComparer.Ordinal);

    /// <summary>Current and unresolved legacy sort stacks, keyed by their saved node key.</summary>
    public IReadOnlyDictionary<string, List<ConsoleListSortKey>> Entries => _entries;

    /// <summary>Legacy sort keys that the owning tool may resolve after it loads its model.</summary>
    public IReadOnlyDictionary<string, List<ConsoleListSortKey>> LegacyEntries => _legacyEntries;

    /// <summary>Reads each valid stack and leaves unresolved legacy values available for round-tripping.</summary>
    public void Load(Dictionary<string, List<string>>? saved, Func<string, bool> isCurrentKey)
    {
        ArgumentNullException.ThrowIfNull(isCurrentKey);
        _entries.Clear();
        _legacyEntries.Clear();
        foreach (KeyValuePair<string, List<string>> pair in saved ?? [])
        {
            var stack = new List<ConsoleListSortKey>();
            foreach (string? entry in pair.Value ?? [])
            {
                if (entry is null)
                {
                    continue;
                }

                int at = entry.LastIndexOf(':');
                if (at > 0
                    && Enum.TryParse(entry[(at + 1)..], ignoreCase: false, out ConsoleListSortDirection direction)
                    && direction != ConsoleListSortDirection.None
                    && Enum.IsDefined(direction))
                {
                    stack.Add(new ConsoleListSortKey(entry[..at], direction));
                }
            }

            if (stack.Count > 0)
            {
                if (isCurrentKey(pair.Key))
                {
                    _entries[pair.Key] = stack;
                }
                else
                {
                    _legacyEntries[pair.Key] = stack;
                    // Keep an unresolved legacy entry round-trippable until its owner resolves it.
                    _entries[pair.Key] = stack;
                }
            }
        }
    }

    /// <summary>Applies a key's stack to the shown list, or clears its sort when none is saved.</summary>
    public void ApplyTo(ConsoleList list, string key)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(key);
        list.SetSortStack(_entries.TryGetValue(key, out List<ConsoleListSortKey>? stack) ? stack : []);
    }

    public void Set(string key, List<ConsoleListSortKey> stack)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(stack);
        _entries[key] = stack;
    }

    public bool Remove(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _entries.Remove(key);
    }

    /// <summary>Resolves or drops an old key after the owner has checked it against its model.</summary>
    public void ResolveLegacy(string oldKey, string? newKey)
    {
        ArgumentNullException.ThrowIfNull(oldKey);
        if (!_legacyEntries.TryGetValue(oldKey, out List<ConsoleListSortKey>? stack))
        {
            return;
        }

        if (newKey is not null)
        {
            _entries.TryAdd(newKey, stack);
        }

        _ = _entries.Remove(oldKey);
        _ = _legacyEntries.Remove(oldKey);
    }

    /// <summary>Serializes stacks in the existing columnId:Direction format.</summary>
    public Dictionary<string, List<string>> ToSettings()
    {
        var saved = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, List<ConsoleListSortKey>> pair in _entries)
        {
            saved[pair.Key] = pair.Value.Select(key => $"{key.ColumnId}:{key.Direction}").ToList();
        }

        return saved;
    }
}
