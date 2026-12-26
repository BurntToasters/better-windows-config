namespace Bwc.UI.Console.List;

/// <summary>The selected rows and the ways to change them.</summary>
public sealed partial class ConsoleList
{
    /// <summary>Selects one row and optionally gives it the focus. Out of range is ignored.</summary>
    public void SelectIndex(int index, bool focus)
    {
        if (index < 0 || index >= _rows.Count)
        {
            return;
        }

        SetSingle(_rows[index]);
        _focusRow = _rows[index];
        RefreshRealized();
        if (focus)
        {
            FocusList();
        }

        RevealIndex(index);
        UpdateHelpText();
    }

    internal bool IsRowSelected(int index) => index >= 0 && index < _rows.Count && _selected.Contains(_rows[index]);

    internal void AddIndexToSelection(int index)
    {
        if (!MultiSelect)
        {
            if (index >= 0 && index < _rows.Count)
            {
                SetSingle(_rows[index]);
            }

            return;
        }

        if (index >= 0 && index < _rows.Count && !_selected.Contains(_rows[index]))
        {
            _anchorRow = _rows[index];
            ChangeSelection(() => _selected.Add(_rows[index]));
        }
    }

    internal void RemoveIndexFromSelection(int index)
    {
        if (IsRowSelected(index))
        {
            ChangeSelection(() => _selected.Remove(_rows[index]));
        }
    }

    private void RefreshRealized()
    {
        foreach (ConsoleListItemElement item in _realized)
        {
            if (item.Row is { } row)
            {
                item.SetState(_selected.Contains(row), IsFocusedRow(item.Index));
            }
        }
    }

    private void SetSingle(ConsoleListRow row)
    {
        _anchorRow = row;
        if (_selected.Count == 1 && _selected.Contains(row))
        {
            return;
        }

        ChangeSelection(() =>
        {
            _selected.Clear();
            _ = _selected.Add(row);
        });
    }

    /// <summary>
    /// Changes the set of selected rows, then tells the items on screen, the screen readers and the host. Every change of the
    /// set by the user goes through here.
    /// </summary>
    private void ChangeSelection(Action change)
    {
        HashSet<ConsoleListRow>? before = _selectionEvents.Before(_selected);
        change();
        RefreshRealized();
        _selectionEvents.Raise(before, _selected);
        RaiseSelectionChanged();
    }

    private void ToggleSelection(ConsoleListRow row)
    {
        if (!MultiSelect)
        {
            SetSingle(row);
            _focusRow = row;
            RefreshRealized();
            UpdateHelpText();
            return;
        }

        _anchorRow = row;
        ChangeSelection(() =>
        {
            if (!_selected.Remove(row))
            {
                _ = _selected.Add(row);
            }
        });
    }

    private void SelectRange(int from, int to, bool add)
    {
        int low = Math.Max(0, Math.Min(from, to));
        int high = Math.Min(_rows.Count - 1, Math.Max(from, to));
        ChangeSelection(() =>
        {
            if (!add)
            {
                _selected.Clear();
            }

            for (int i = low; i <= high; i++)
            {
                _ = _selected.Add(_rows[i]);
            }
        });
    }

    private void SelectAllRows()
    {
        if (_rows.Count == 0 || !MultiSelect)
        {
            return;
        }

        _focusRow ??= _rows[0];
        _anchorRow ??= _focusRow;
        SelectRange(0, _rows.Count - 1, add: false);
    }

    private void RaiseSelectionChanged()
    {
#if BWC_E2E
        _e2eSelectionChanges++;
#endif
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        UpdateHelpText();
    }
}
