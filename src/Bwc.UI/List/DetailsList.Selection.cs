using Bwc.UI.Tree;
using Microsoft.UI.Xaml;

namespace Bwc.UI.List;

/// <summary>The selected rows and the ways to change them.</summary>
public sealed partial class DetailsList
{
    /// <summary>Rows selected right now, in visible order.</summary>
    public IReadOnlyList<DetailsRow> SelectedRows
    {
        get
        {
            var rows = new List<DetailsRow>(_selected.Count);
            foreach (var index in _selected.OrderBy(i => i))
            {
                if (index >= 0 && index < _rows.Count)
                {
                    rows.Add(_rows[index]);
                }
            }

            return rows;
        }
    }

    /// <summary>The selected row numbers, in visible order. A client of the selection asks for them.</summary>
    internal IEnumerable<int> SelectedIndexes => _selected.Order();

    internal bool IsRowSelected(int index) => index >= 0 && _selected.Contains(index);

    internal void SelectRow(int index, bool focus)
    {
        if (index < 0 || index >= _rows.Count)
        {
            return;
        }

        SetSingle(index);
        _focus = index;
        RefreshRealizedRows();
        if (focus)
        {
            _ = Focus(FocusState.Keyboard);
            RevealIndex(index);
        }
    }

    internal void AddRowToSelection(int index)
    {
        if (index < 0 || index >= _rows.Count)
        {
            return;
        }

        if (!_selected.Contains(index))
        {
            _anchor = index;
            ChangeSelection(() => _selected.Add(index));
        }
    }

    internal void RemoveRowFromSelection(int index)
    {
        if (!_selected.Contains(index))
        {
            return;
        }

        if (_selected.Count == 1)
        {
            _anchor = -1;
        }

        ChangeSelection(() => _selected.Remove(index));
    }

    private void SetSingle(int index)
    {
        _anchor = index;
        if (_selected.Count == 1 && _selected.Contains(index))
        {
            return;
        }

        CancelPendingRename();
        _selectedAtTick = ClickTiming.Now();
        ChangeSelection(() =>
        {
            _selected.Clear();
            _selected.Add(index);
        });
    }

    /// <summary>
    /// Changes the set of selected rows, then tells the rows on screen, the screen readers and the host. Every change of the
    /// set by the user goes through here.
    /// </summary>
    private void ChangeSelection(Action change)
    {
        HashSet<int>? before = _selectionEvents.Before(_selected);
        change();
        RefreshRealizedRows();
        _selectionEvents.Raise(before, _selected);
        RaiseSelectionChanged();
    }

    private void ToggleSelection(int index)
    {
        _anchor = index;
        ChangeSelection(() =>
        {
            if (!_selected.Remove(index))
            {
                _selected.Add(index);
            }
        });
    }

    private void SelectRange(int from, int to, bool add)
    {
        int low = Math.Min(from, to);
        int high = Math.Max(from, to);
        ChangeSelection(() =>
        {
            if (!add)
            {
                _selected.Clear();
            }

            for (var i = low; i <= high; i++)
            {
                _selected.Add(i);
            }
        });
    }

    /// <summary>Ctrl+A selects every row and keeps the focus where it is.</summary>
    private void SelectAllRows()
    {
        if (_rows.Count == 0)
        {
            return;
        }

        if (_focus < 0)
        {
            _focus = 0;
        }

        if (_anchor < 0)
        {
            _anchor = _focus;
        }

        SelectRange(0, _rows.Count - 1, add: false);
    }

    /// <summary>A left press on the empty area below the rows clears the selection and keeps the focus.</summary>
    private void ClearSelection()
    {
        if (_selected.Count == 0)
        {
            return;
        }

        _anchor = -1;
        ChangeSelection(_selected.Clear);
    }

    /// <summary>Pushes the selection and focus state to every realized row.</summary>
    private void RefreshRealizedRows()
    {
        foreach (var row in _realized)
        {
            row.SetState(_selected.Contains(row.Index), IsFocusedRow(row.Index));
        }
    }

    private void RaiseSelectionChanged()
    {
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        UpdateHelpText();
    }
}
