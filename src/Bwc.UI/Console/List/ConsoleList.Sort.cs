using Bwc.UI.List;

namespace Bwc.UI.Console.List;

/// <summary>The sort: one column, or the stack of a cumulative list.</summary>
public sealed partial class ConsoleList
{
    /// <summary>
    /// Sorts by a column, or clears the sort when the column is null or the direction is None. The sort is stable:
    /// rows with an equal key keep the caller's order in both directions.
    /// </summary>
    public void Sort(string? columnId, ConsoleListSortDirection direction)
    {
        ConsoleListColumn? column = columnId is null ? null : FindColumn(columnId);
        if (column is null || direction == ConsoleListSortDirection.None)
        {
            columnId = null;
            direction = ConsoleListSortDirection.None;
        }

        if (_sortColumnId == columnId && _sortDirection == direction)
        {
            return;
        }

        _sortColumnId = columnId;
        _sortDirection = direction;
        if (CumulativeSort)
        {
            PushSortKey(columnId, direction);
        }

        ApplySort();
        Rebind(preserveScroll: false);
        Header.RefreshSort();
        ScrollToFocusOrStart();
        SortChanged?.Invoke(this, EventArgs.Empty);
        UpdateHelpText();
    }

    /// <summary>
    /// Replaces the sort stack of a cumulative list (see <see cref="SortStack"/>). A key of a column that is not shown, a
    /// direction of None and a column that repeats (the last entry wins) are dropped. Raises no event: the caller made the
    /// change. The rows are shown in the new order at once.
    /// </summary>
    public void SetSortStack(IEnumerable<ConsoleListSortKey> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var wanted = new List<ConsoleListSortKey>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (ConsoleListSortKey key in keys.Reverse())
        {
            if (key.Direction != ConsoleListSortDirection.None && FindColumn(key.ColumnId) is { Visible: true } && seen.Add(key.ColumnId))
            {
                wanted.Add(key);
            }
        }

        wanted.Reverse();
        if (wanted.SequenceEqual(_sortStack))
        {
            return;
        }

        _sortStack.Clear();
        _sortStack.AddRange(wanted);
        SyncSortFromStack();
        ApplySort();
        Rebind(preserveScroll: true);
        UpdateHelpText();
    }

    private void PushSortKey(string? columnId, ConsoleListSortDirection direction)
    {
        if (columnId is null || direction == ConsoleListSortDirection.None)
        {
            _sortStack.Clear();
            return;
        }

        _ = _sortStack.RemoveAll(key => key.ColumnId == columnId);
        _sortStack.Add(new ConsoleListSortKey(columnId, direction));
    }

    /// <summary>Makes the sort mark the newest entry of the stack, or none when the stack is empty.</summary>
    private void SyncSortFromStack()
    {
        if (_sortStack.Count == 0)
        {
            _sortColumnId = null;
            _sortDirection = ConsoleListSortDirection.None;
        }
        else
        {
            _sortColumnId = _sortStack[^1].ColumnId;
            _sortDirection = _sortStack[^1].Direction;
        }
    }

    private bool ClearSortIfHidden()
    {
        if (_sortColumnId is not null && FindColumn(_sortColumnId) is not { Visible: true })
        {
            _sortColumnId = null;
            _sortDirection = ConsoleListSortDirection.None;
            _sortStack.Clear();
            ApplySort();
            return true;
        }

        return false;
    }

    internal void HeaderClicked(ConsoleListColumn column)
    {
        ConsoleListSortDirection next = SortColumnId == column.Id && _sortDirection == ConsoleListSortDirection.Ascending
            ? ConsoleListSortDirection.Descending
            : ConsoleListSortDirection.Ascending;
        Sort(column.Id, next);
    }

    /// <summary>Builds the displayed order from the caller's order and the sort mark. Stable in both directions.</summary>
    private void ApplySort()
    {
        ConsoleListColumn? column = _sortColumnId is null || _sortDirection == ConsoleListSortDirection.None
            ? null
            : FindColumn(_sortColumnId);
        if (column is null)
        {
            _rows = new List<ConsoleListRow>(_source);
        }
        else
        {
            IComparer<ConsoleListRow> comparer = column.Comparer ?? DefaultComparer(column.Index);
            try
            {
                // A cumulative list replays every key of the stack, oldest first, each a stable sort of the order the earlier
                // ones made; the newest key decides, and a tie keeps the order before it.
                IEnumerable<ConsoleListRow> ordered = _source;
                if (CumulativeSort && _sortStack.Count > 0)
                {
                    foreach (ConsoleListSortKey key in _sortStack)
                    {
                        if (FindColumn(key.ColumnId) is not { } keyColumn || key.Direction == ConsoleListSortDirection.None)
                        {
                            continue;
                        }

                        IComparer<ConsoleListRow> keyComparer = keyColumn.Comparer ?? DefaultComparer(keyColumn.Index);
                        ordered = key.Direction == ConsoleListSortDirection.Ascending
                            ? ordered.OrderBy(row => row, keyComparer)
                            : ordered.OrderByDescending(row => row, keyComparer);
                    }
                }
                else
                {
                    ordered = _sortDirection == ConsoleListSortDirection.Ascending
                        ? _source.OrderBy(row => row, comparer)
                        : _source.OrderByDescending(row => row, comparer);
                }

                _rows = ordered.ToList();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                UiDiagnostics.Warn?.Invoke($"The console list comparer of column '{column.Id}' failed: {ex.Message}");
                _rows = new List<ConsoleListRow>(_source);
                _sortColumnId = null;
                _sortDirection = ConsoleListSortDirection.None;
                _sortStack.Clear();
            }
        }

        for (int i = 0; i < _rows.Count; i++)
        {
            _rows[i].Index = i;
        }

        Header.RefreshSort();
    }

    private static IComparer<ConsoleListRow> DefaultComparer(int columnIndex) =>
        Comparer<ConsoleListRow>.Create((left, right) =>
            Bwc.UI.List.ListCollation.Compare(left.CellText(columnIndex), right.CellText(columnIndex)));
}
