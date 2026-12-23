namespace Bwc.UI.Console.Host;

/// <summary>Bounded back and forward history for a console tree.</summary>
public sealed class ConsoleNavigationHistory<T> where T : class
{
    private readonly List<T> _entries = [];
    private readonly int _limit;

    public ConsoleNavigationHistory(int limit = 100)
    {
        if (limit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        _limit = limit;
    }

    /// <summary>The current entries in navigation order.</summary>
    public IReadOnlyList<T> Entries => _entries;

    /// <summary>The selected history position, or -1 when empty.</summary>
    public int Index { get; private set; } = -1;

    /// <summary>Whether a selection change is part of history navigation or tree replacement.</summary>
    public bool IsNavigating { get; private set; }

    public bool CanGoBack => Index > 0;

    public bool CanGoForward => Index >= 0 && Index < _entries.Count - 1;

    /// <summary>Records a user selection, dropping forward entries and retaining only the most recent limit.</summary>
    public void RecordSelection(T entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (IsNavigating)
        {
            return;
        }

        if (Index < _entries.Count - 1)
        {
            _entries.RemoveRange(Index + 1, _entries.Count - Index - 1);
        }

        _entries.Add(entry);
        if (_entries.Count > _limit)
        {
            _entries.RemoveRange(0, _entries.Count - _limit);
        }

        Index = _entries.Count - 1;
    }

    /// <summary>Selects a history entry and drops it if the owner cannot show it.</summary>
    public bool Navigate(int index, Func<T?> getSelection, Action<T> select, Action<T, T?>? onNotShown = null)
    {
        ArgumentNullException.ThrowIfNull(getSelection);
        ArgumentNullException.ThrowIfNull(select);
        T target = _entries[index];
        T? before = getSelection();
        RunWithoutRecording(() => select(target));
        if (ReferenceEquals(getSelection(), target))
        {
            Index = index;
            return true;
        }

        _entries.RemoveAt(index);
        Index = index < Index ? Index - 1 : Math.Min(Index, _entries.Count - 1);
        MergeDuplicateAt(index);
        onNotShown?.Invoke(target, before);
        return false;
    }

    /// <summary>
    /// Drops the entry at <paramref name="at"/> when it equals the entry before it, which a removal can leave behind. The
    /// selected position moves back with it, so it stays on the same entry.
    /// </summary>
    private void MergeDuplicateAt(int at)
    {
        if (at <= 0 || at >= _entries.Count || !EqualityComparer<T>.Default.Equals(_entries[at - 1], _entries[at]))
        {
            return;
        }

        _entries.RemoveAt(at);
        if (Index >= at)
        {
            Index--;
        }
    }

    /// <summary>Runs a tree change without recording its selection event.</summary>
    public void RunWithoutRecording(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        bool wasNavigating = IsNavigating;
        IsNavigating = true;
        try
        {
            action();
        }
        finally
        {
            IsNavigating = wasNavigating;
        }
    }

    /// <summary>Replaces entries after a tree reload, retaining the selected index and the history limit.</summary>
    public void Replace(IEnumerable<T> entries, int index)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _entries.Clear();
        _entries.AddRange(entries);
        if (_entries.Count > _limit)
        {
            int excess = _entries.Count - _limit;
            _entries.RemoveRange(0, excess);
            index = Math.Max(0, index - excess);
        }

        Index = _entries.Count == 0 ? -1 : Math.Clamp(index, 0, _entries.Count - 1);
    }
}
