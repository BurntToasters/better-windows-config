using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.System;
using static Bwc.UI.List.ListInput;

namespace Bwc.UI.Console.List;

/// <summary>The mouse, the keyboard and type-ahead.</summary>
public sealed partial class ConsoleList
{
    /// <summary>
    /// Raises <see cref="ItemActivated"/> for the focused row, or for the single selected row. Nothing
    /// without one.
    /// </summary>
    public void ActivateFocused()
    {
        ConsoleListRow? row = _focusRow;
        if (row is null && _selected.Count == 1)
        {
            row = _selected.First();
        }

        if (row is not null)
        {
            ActivateIndex(row.Index);
        }
    }

    /// <summary>
    /// Raises <see cref="ContextMenuRequested"/> for the focused row (the single selected row when none is focused), or
    /// for the background when there is none. The position is where a menu of the keyboard should appear.
    /// </summary>
    public void RaiseContextAtFocus()
    {
        ConsoleListRow? row = _focusRow;
        if (row is null && _selected.Count == 1)
        {
            row = _selected.First();
        }

        if (row is null || row.Index < 0)
        {
            ContextMenuRequested?.Invoke(
                this,
                new ConsoleListContextEventArgs(ConsoleListContextArea.Background, null, new Point(24, HeaderTop() + 4), fromKeyboard: true));
            return;
        }

        ContextMenuRequested?.Invoke(
            this,
            new ConsoleListContextEventArgs(ConsoleListContextArea.Item, row, ItemPosition(row.Index), fromKeyboard: true));
    }

    internal void ActivateIndex(int index)
    {
        if (index >= 0 && index < _rows.Count)
        {
            _focusRow = _rows[index];
            ItemActivated?.Invoke(this, new ConsoleListItemEventArgs(_rows[index]));
        }
    }

    /// <summary>
    /// Left press on an item. A plain press selects it alone. Ctrl toggles it, Shift extends from the anchor and
    /// Shift with Ctrl adds the range. A right press changes nothing here: the right tap decides.
    /// </summary>
    internal void ItemPressed(ConsoleListItemElement item, PointerRoutedEventArgs e)
    {
        _ = Focus(FocusState.Pointer);
        e.Handled = true;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        int index = item.Index;
        if (index < 0 || index >= _rows.Count)
        {
            return;
        }

        ConsoleListRow row = _rows[index];
        bool shift = MultiSelect && IsShiftDown();
        bool control = MultiSelect && IsKeyDown(VirtualKey.Control);
        if (shift && _anchorRow is { Index: >= 0 } anchor)
        {
            SelectRange(anchor.Index, index, add: control);
        }
        else if (control)
        {
            ToggleSelection(row);
        }
        else
        {
            SetSingle(row);
        }

        _focusRow = row;
        RefreshRealized();
        UpdateHelpText();
    }

    internal void ItemDoubleTapped(ConsoleListItemElement item, DoubleTappedRoutedEventArgs e)
    {
        int index = item.Index;
        if (index < 0 || index >= _rows.Count || _selected.Count != 1 || !_selected.Contains(_rows[index]))
        {
            return;
        }

        e.Handled = true;
        ActivateIndex(index);
    }

    /// <summary>A right click on a selected row keeps the whole selection; any other row becomes the only selection.</summary>
    internal void ItemRightTapped(ConsoleListItemElement item, RightTappedRoutedEventArgs e)
    {
        int index = item.Index;
        if (index < 0 || index >= _rows.Count)
        {
            return;
        }

        ConsoleListRow row = _rows[index];
        if (!_selected.Contains(row))
        {
            SetSingle(row);
        }

        _focusRow = row;
        RefreshRealized();
        _ = Focus(FocusState.Pointer);
        UpdateHelpText();
        ContextMenuRequested?.Invoke(
            this,
            new ConsoleListContextEventArgs(ConsoleListContextArea.Item, row, e.GetPosition(this), fromKeyboard: false));
    }

    /// <summary>
    /// A press on the empty area (not an item, not a scroll bar) clears the selection and keeps the focus
    /// row.
    /// </summary>
    private void OnBodyPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.Handled || IsWithinScrollBar(e.OriginalSource, Body))
        {
            return;
        }

        _ = Focus(FocusState.Pointer);
        e.Handled = true;
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && _selected.Count > 0)
        {
            _anchorRow = null;
            ChangeSelection(_selected.Clear);
        }
    }

    private void OnBackgroundRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (e.Handled || IsWithin(e.OriginalSource, HeaderHost))
        {
            return;
        }

        _ = Focus(FocusState.Pointer);
        e.Handled = true;
        ContextMenuRequested?.Invoke(
            this,
            new ConsoleListContextEventArgs(ConsoleListContextArea.Background, null, e.GetPosition(this), fromKeyboard: false));
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool shift = IsShiftDown();
        bool control = IsKeyDown(VirtualKey.Control);
        bool alt = IsKeyDown(VirtualKey.Menu);
        if (alt && e.Key is VirtualKey.Up or VirtualKey.Down or VirtualKey.Left or VirtualKey.Right)
        {
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Up:
            case VirtualKey.Down:
            case VirtualKey.Left:
            case VirtualKey.Right:
            case VirtualKey.PageUp:
            case VirtualKey.PageDown:
            case VirtualKey.Home:
            case VirtualKey.End:
                e.Handled = true;
                MoveFocus(e.Key, shift, control);
                break;
            case VirtualKey.Space when control:
                if (_focusRow is not null)
                {
                    ToggleSelection(_focusRow);
                }

                e.Handled = true;
                break;
            case VirtualKey.A when control:
                SelectAllRows();
                e.Handled = true;
                break;
            case VirtualKey.Enter:
                ActivateFocused();
                e.Handled = _focusRow is not null || _selected.Count == 1;
                break;
            case VirtualKey.F10 when shift:
            case VirtualKey.Application:
                RaiseContextAtFocus();
                e.Handled = true;
                break;
        }
    }

    /// <summary>The index a navigation key leads to from the focus, or -1 when the key does nothing in this mode.</summary>
    private int TargetFor(VirtualKey key, int current)
    {
        int count = _rows.Count;
        if (key == VirtualKey.Home)
        {
            return 0;
        }

        if (key == VirtualKey.End)
        {
            return count - 1;
        }

        if (current < 0)
        {
            return 0;
        }

        int perLine = PerLine();
        Size item = ItemSize();
        switch (_mode)
        {
            case ConsoleListViewMode.Detail:
                int page = Math.Max(1, (int)(Body.ViewportHeight / item.Height));
                return key switch
                {
                    VirtualKey.Up => Math.Max(0, current - 1),
                    VirtualKey.Down => Math.Min(count - 1, current + 1),
                    VirtualKey.PageUp => Math.Max(0, current - page),
                    VirtualKey.PageDown => Math.Min(count - 1, current + page),
                    _ => -1,
                };
            case ConsoleListViewMode.List:
            {
                int columns = Math.Max(1, (int)(Body.ViewportWidth / item.Width));
                return key switch
                {
                    VirtualKey.Up => Math.Max(0, current - 1),
                    VirtualKey.Down => Math.Min(count - 1, current + 1),
                    VirtualKey.Left => Stride(current, -perLine, perLine),
                    VirtualKey.Right => Stride(current, perLine, perLine),
                    VirtualKey.PageUp => Math.Max(0, current - (columns * perLine)),
                    VirtualKey.PageDown => Math.Min(count - 1, current + (columns * perLine)),
                    _ => -1,
                };
            }

            default:
            {
                int lines = Math.Max(1, (int)(Body.ViewportHeight / item.Height));
                return key switch
                {
                    VirtualKey.Left => Math.Max(0, current - 1),
                    VirtualKey.Right => Math.Min(count - 1, current + 1),
                    VirtualKey.Up => Stride(current, -perLine, perLine),
                    VirtualKey.Down => Stride(current, perLine, perLine),
                    VirtualKey.PageUp => Math.Max(0, current - (lines * perLine)),
                    VirtualKey.PageDown => Math.Min(count - 1, current + (lines * perLine)),
                    _ => -1,
                };
            }
        }
    }

    /// <summary>
    /// A move by one line. Past the start the focus stays; past the end it goes to the last item when the focus is not
    /// on the last line yet (that line is shorter), otherwise it stays.
    /// </summary>
    private int Stride(int current, int delta, int perLine)
    {
        int target = current + delta;
        if (target < 0)
        {
            return current;
        }

        if (target > _rows.Count - 1)
        {
            return current / perLine < (_rows.Count - 1) / perLine ? _rows.Count - 1 : current;
        }

        return target;
    }

    private void MoveFocus(VirtualKey key, bool shift, bool control)
    {
        if (_rows.Count == 0)
        {
            return;
        }

        int current = _focusRow?.Index ?? -1;
        if (_mode == ConsoleListViewMode.Detail && key is VirtualKey.Left or VirtualKey.Right)
        {
            double delta = key == VirtualKey.Left ? -HorizontalKeyStep : HorizontalKeyStep;
            _ = Body.ChangeView(Math.Clamp(Body.HorizontalOffset + delta, 0, Body.ScrollableWidth), null, null, disableAnimation: true);
            return;
        }

        int target = TargetFor(key, current);
        if (target < 0)
        {
            return;
        }

        target = Math.Clamp(target, 0, _rows.Count - 1);
        ConsoleListRow row = _rows[target];
        if (!MultiSelect)
        {
            shift = false;
            control = false;
        }

        if (shift)
        {
            ConsoleListRow anchor = _anchorRow is { Index: >= 0 } ? _anchorRow : (_focusRow ?? row);
            SelectRange(anchor.Index, target, add: control);
            _anchorRow = anchor;
        }
        else if (!control)
        {
            SetSingle(row);
        }

        _focusRow = row;
        RevealIndex(target);
        RefreshRealized();
        UpdateHelpText();
    }

    /// <summary>
    /// Incremental search on the label. Printable characters form a buffer that restarts after one second. One repeated
    /// character cycles through the rows that start with it, from the row after the focus; any other buffer selects the
    /// first row that starts with it, from the focus. Ctrl and Alt combinations are not search input.
    /// </summary>
    private void OnCharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (_rows.Count == 0)
        {
            return;
        }

        char character = e.Character;
        if (char.IsControl(character) || IsKeyDown(VirtualKey.Control) || IsKeyDown(VirtualKey.Menu))
        {
            return;
        }

        long now = Environment.TickCount64;
        if (_typeAhead.Length == 0 || now - _typeAheadTick > TypeAheadTimeoutMs)
        {
            _ = _typeAhead.Clear();
        }

        _typeAheadTick = now;
        _ = _typeAhead.Append(character);
        e.Handled = true;

        // The first half of a surrogate pair cannot be searched for; the second half completes it.
        if (char.IsHighSurrogate(character))
        {
            return;
        }

        string buffer = _typeAhead.ToString();
        bool repeated = IsRepeatedCharacter(buffer);
        string prefix = repeated ? buffer[..1] : buffer;
        int current = _focusRow?.Index ?? -1;
        int start = current < 0 ? 0 : (repeated ? current + 1 : current);
        int match = FindPrefix(prefix, start);
        if (match >= 0)
        {
            ConsoleListRow row = _rows[match];
            SetSingle(row);
            _focusRow = row;
            RevealIndex(match);
            RefreshRealized();
            UpdateHelpText();
        }
    }

    private int FindPrefix(string prefix, int start)
    {
        int count = _rows.Count;
        for (int step = 0; step < count; step++)
        {
            int index = (start + step) % count;
            if (_rows[index].Text.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase))
            {
                return index;
            }
        }

        return -1;
    }
}
