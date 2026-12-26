using Microsoft.UI.Xaml.Input;

namespace Bwc.UI.Console.List;

/// <summary>The columns: their definition, widths, order and visibility, and the state a host saves.</summary>
public sealed partial class ConsoleList
{
    /// <summary>
    /// Replaces the columns. The rows keep their cells; a sort by a column that is gone is cleared. Setting the same columns
    /// again (the same ids, headers, alignments and default widths) keeps the widths, the order and the visibility the user
    /// chose, so a page can set its columns on every refresh.
    /// </summary>
    public void SetColumns(IEnumerable<ConsoleListColumn> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        List<ConsoleListColumn> list = columns.ToList();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (ConsoleListColumn column in list)
        {
            if (!seen.Add(column.Id))
            {
                throw new ArgumentException($"The column id '{column.Id}' is used twice.", nameof(columns));
            }
        }

        // Compared before the new indexes are set: a caller may pass the same objects again.
        List<ConsoleListColumn> old = [.. _all];
        bool sameColumns = old.Count == list.Count && old.TrueForAll(column => column.HasSameDefinition(list[column.Index]));
        for (int i = 0; i < list.Count; i++)
        {
            list[i].Index = i;
        }

        _all.Clear();
        _all.AddRange(list);
        if (sameColumns)
        {
            foreach (ConsoleListColumn column in old)
            {
                list[column.Index].SetWidth(column.Width);
                list[column.Index].Visible = column.Visible;
            }

            ReorderColumns(old.Select(column => column.Id));
        }

        RebuildVisible();
        if (CumulativeSort && _sortStack.RemoveAll(key => !seen.Contains(key.ColumnId)) > 0)
        {
            SyncSortFromStack();
            ApplySort();
            Rebind(preserveScroll: true);
        }
        else if (!CumulativeSort && _sortColumnId is not null && !seen.Contains(_sortColumnId))
        {
            _sortColumnId = null;
            _sortDirection = ConsoleListSortDirection.None;
            ApplySort();
            Rebind(preserveScroll: true);
        }

        ColumnsChanged();
    }

    /// <summary>Sets a column width, clamped to the limits. Raises <see cref="ColumnStateChanged"/>.</summary>
    public void SetColumnWidth(string columnId, double width)
    {
        ConsoleListColumn? column = FindColumn(columnId);
        if (column is not null && SetWidthCore(column, width))
        {
            ColumnStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Shows or hides a column. Hiding the sort column clears the sort.</summary>
    public void SetColumnVisible(string columnId, bool visible)
    {
        ConsoleListColumn? column = FindColumn(columnId);
        if (column is null || column.Visible == visible)
        {
            return;
        }

        column.Visible = visible;
        RebuildVisible();
        bool sortCleared = ClearSortIfHidden();
        ColumnsChanged();
        if (sortCleared)
        {
            SortChanged?.Invoke(this, EventArgs.Empty);
        }

        ColumnStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Sets the display order of the columns. Ids that are unknown or repeated are ignored; columns that are not named
    /// follow in their current order.
    /// </summary>
    public void SetColumnOrder(IEnumerable<string> columnIds)
    {
        ArgumentNullException.ThrowIfNull(columnIds);
        ReorderColumns(columnIds);
        RebuildVisible();
        ColumnsChanged();
        ColumnStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Fits a column to its header and to the widest of the first rows, the longest rows and the realized
    /// rows.
    /// </summary>
    public void AutoFitColumn(string columnId)
    {
        ConsoleListColumn? column = FindColumn(columnId);
        if (column is null)
        {
            return;
        }

        bool first = _visible.Count > 0 && ReferenceEquals(_visible[0], column);
        double inset = first && _mode == ConsoleListViewMode.Detail ? ConsoleListMetrics.LabelLeft : ConsoleListMetrics.CellPad;
        double width = MeasureText(column.Header) + (ConsoleListMetrics.CellPad * 2);

        // Measuring every row of a large list on the UI thread would stall input. The first rows, the longest texts
        // (the widest text of a proportional font is nearly always one of them) and the realized rows are measured.
        var candidates = new HashSet<ConsoleListRow>(_rows.Take(AutoFitFirstRows));
        if (_rows.Count > AutoFitFirstRows)
        {
            foreach (ConsoleListRow row in _rows.OrderByDescending(r => r.CellText(column.Index).Length).Take(AutoFitLongestRows))
            {
                _ = candidates.Add(row);
            }
        }

        foreach (ConsoleListItemElement item in _realized)
        {
            if (item.Row is { } realizedRow)
            {
                _ = candidates.Add(realizedRow);
            }
        }

        foreach (ConsoleListRow row in candidates)
        {
            width = Math.Max(width, MeasureText(row.CellText(column.Index)) + inset + ConsoleListMetrics.CellPad + 2);
        }

        if (SetWidthCore(column, width))
        {
            ColumnStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The state a caller persists: the columns in display order, the sort and the view mode.</summary>
    public ConsoleListState GetState() => new(
        _all.Select(column => new ConsoleListColumnState(column.Id, column.Width, column.Visible)).ToList(),
        SortColumnId,
        _sortDirection,
        _mode);

    /// <summary>
    /// Applies a persisted state. A column the list does not define, a repeated id, a width that is not a number and a
    /// sort by an unknown or hidden column are ignored; columns the state does not name keep their place after the
    /// named ones. Raises <see cref="SortChanged"/> and <see cref="ViewModeChanged"/> when those changed, but not
    /// <see cref="ColumnStateChanged"/>: the caller made the change.
    /// </summary>
    public void ApplyState(ConsoleListState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        ReorderColumns(state.Columns.Select(column => column.Id));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (ConsoleListColumnState entry in state.Columns)
        {
            if (!seen.Add(entry.Id) || FindColumn(entry.Id) is not { } column)
            {
                continue;
            }

            _ = SetWidthCore(column, entry.Width);
            column.Visible = entry.Visible;
        }

        RebuildVisible();
        string? previousSort = SortColumnId;
        ConsoleListSortDirection previousDirection = _sortDirection;
        ConsoleListColumn? sortColumn = state.SortColumnId is null ? null : FindColumn(state.SortColumnId);
        if (sortColumn is { Visible: true } && state.SortDirection != ConsoleListSortDirection.None)
        {
            _sortColumnId = sortColumn.Id;
            _sortDirection = state.SortDirection;
        }
        else
        {
            _sortColumnId = null;
            _sortDirection = ConsoleListSortDirection.None;
        }

        if (CumulativeSort)
        {
            _sortStack.Clear();
            if (_sortColumnId is not null)
            {
                _sortStack.Add(new ConsoleListSortKey(_sortColumnId, _sortDirection));
            }
        }

        bool sortChanged = previousSort != SortColumnId || previousDirection != _sortDirection;
        ApplySort();
        ColumnsChanged();
        if (sortChanged)
        {
            SortChanged?.Invoke(this, EventArgs.Empty);
        }

        if (Enum.IsDefined(state.ViewMode))
        {
            SetViewMode(state.ViewMode);
        }
    }

    internal static double ClampWidth(double width) =>
        double.IsFinite(width) ? Math.Clamp(Math.Round(width), MinColumnWidth, MaxColumnWidth) : DefaultColumnWidth;

    private ConsoleListColumn? FindColumn(string id) => _all.FirstOrDefault(column => string.Equals(column.Id, id, StringComparison.Ordinal));

    private void RebuildVisible()
    {
        _visible.Clear();
        _visible.AddRange(_all.Where(column => column.Visible));
    }

    private void ReorderColumns(IEnumerable<string> ids)
    {
        var ordered = new List<ConsoleListColumn>(_all.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in ids)
        {
            if (FindColumn(id) is { } column && seen.Add(id))
            {
                ordered.Add(column);
            }
        }

        foreach (ConsoleListColumn column in _all)
        {
            if (seen.Add(column.Id))
            {
                ordered.Add(column);
            }
        }

        _all.Clear();
        _all.AddRange(ordered);
    }

    private bool SetWidthCore(ConsoleListColumn column, double width)
    {
        // A value that is not a number is ignored, so a corrupt state cannot make a column unreadable or huge.
        if (!double.IsFinite(width))
        {
            return false;
        }

        double clamped = ClampWidth(width);
        if (Math.Abs(column.Width - clamped) < 0.01)
        {
            return false;
        }

        column.SetWidth(clamped);
        Header.NotifyWidthsChanged();
        foreach (ConsoleListItemElement item in _realized)
        {
            item.InvalidateMeasure();
            item.InvalidateArrange();
        }

        UpdateHelpText();
        return true;
    }

    /// <summary>The columns changed: headers, cells, label width and the repeater are rebuilt.</summary>
    private void ColumnsChanged()
    {
        Header.Rebuild();
        RecomputeLabelWidth();
        foreach (ConsoleListItemElement item in _realized)
        {
            item.Refresh();
        }

        Rebind(preserveScroll: true);
    }

    internal void HeaderRightTapped(RightTappedRoutedEventArgs e)
    {
        ContextMenuRequested?.Invoke(
            this,
            new ConsoleListContextEventArgs(ConsoleListContextArea.Header, null, e.GetPosition(this), fromKeyboard: false));
    }

    internal void DividerPressed(ConsoleListColumn column, PointerRoutedEventArgs e)
    {
        _dragColumn = column;
        _dragStartX = e.GetCurrentPoint(this).Position.X;
        _dragStartWidth = column.Width;
        _ = CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnListPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_dragColumn is null)
        {
            return;
        }

        double x = e.GetCurrentPoint(this).Position.X;
        _ = SetWidthCore(_dragColumn, _dragStartWidth + (x - _dragStartX));
        e.Handled = true;
    }

    private void OnListPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_dragColumn is null)
        {
            return;
        }

        bool moved = Math.Abs(_dragColumn.Width - _dragStartWidth) > 0.01;
        _dragColumn = null;
        ReleasePointerCapture(e.Pointer);
        e.Handled = true;
        if (moved)
        {
            ColumnStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Capture was taken away (for example by a dialog). The drag ends.</summary>
    private void OnListCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        bool moved = _dragColumn is not null && Math.Abs(_dragColumn.Width - _dragStartWidth) > 0.01;
        _dragColumn = null;
        if (moved)
        {
            ColumnStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
