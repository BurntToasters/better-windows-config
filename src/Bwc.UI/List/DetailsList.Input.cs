using Bwc.UI.Theme;
using Bwc.UI.Tree;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.System;
using static Bwc.UI.List.ListInput;

namespace Bwc.UI.List;

/// <summary>The mouse, the keyboard and type-ahead.</summary>
public sealed partial class DetailsList
{
    /// <summary>
    /// Left press on a row. Plain press selects the row alone. Ctrl toggles it, Shift extends from the
    /// anchor, and Shift with Ctrl adds the range. Right and middle presses change nothing here; a
    /// right click is handled by <see cref="RowRightTapped"/>, which keeps a multi-selection.
    /// </summary>
    internal void RowPressed(DetailsRowElement row, PointerRoutedEventArgs e)
    {
        // The focus is read before this press moves it. A slow click needs the list to have had the focus.
        bool hadFocus = ClickTiming.HasFocusWithin(this);
        CancelPendingRename();
        long now = ClickTiming.Now();
        bool quiet = now - _lastPressAt >= ClickTiming.DoubleClickMilliseconds();
        _lastPressAt = now;
        _ = Focus(FocusState.Pointer);
        e.Handled = true;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        E2ERowPressed();
        int index = row.Index;
        if (index < 0 || index >= _rows.Count)
        {
            return;
        }

        bool shift = IsShiftDown();
        bool control = IsKeyDown(VirtualKey.Control);

        // BEH-010: a click on the only selected row that had the focus starts the rename after the double-click time.
        bool slow = quiet && hadFocus && !shift && !control && _selected.Count == 1 && _selected.Contains(index) &&
            ClickTiming.IsSlowSecondClick(_selectedAtTick);
        if (shift && _anchor >= 0)
        {
            SelectRange(_anchor, index, add: control);
        }
        else if (control)
        {
            ToggleSelection(index);
        }
        else
        {
            SetSingle(index);
        }

        _focus = index;
        RefreshRealizedRows();
        if (slow)
        {
            ArmRename(index);
        }
    }

    /// <summary>
    /// Right click on a row. A row that is already selected keeps the whole selection, so the
    /// context menu applies to it. Any other row becomes the only selection.
    /// </summary>
    internal void RowRightTapped(DetailsRowElement row, RightTappedRoutedEventArgs e)
    {
        int index = row.Index;
        if (_rename.IsOpen || index < 0 || index >= _rows.Count)
        {
            return;
        }

        if (!_selected.Contains(index))
        {
            SetSingle(index);
        }

        _focus = index;
        RefreshRealizedRows();
        _ = Focus(FocusState.Pointer);
        ContextRequested?.Invoke(
            this,
            new DetailsRowContextRequestedEventArgs(_rows[index], row, e.GetPosition(row)));
    }

    /// <summary>
    /// Called by a row element on double tap. PointerPressed has already applied the selection,
    /// so the event sees the row as selected. Multi-selection and rename are ignored.
    /// </summary>
    internal void RowDoubleTapped(DetailsRowElement row, DoubleTappedRoutedEventArgs e)
    {
        CancelPendingRename();
        int index = row.Index;
        if (_rename.IsOpen || index < 0 || index >= _rows.Count)
        {
            E2EDoubleTap(_rename.IsOpen ? "renaming" : "stale-index");
            return;
        }

        if (_selected.Count != 1 || !_selected.Contains(index))
        {
            E2EDoubleTap($"not-single-selected({_selected.Count})");
            return;
        }

        E2EDoubleTap("activated");
        _focus = index;
        e.Handled = true;
        RowActivated?.Invoke(this, new DetailsRowActivatedEventArgs(_rows[index]));
    }

    // E2E-only trace of the row presses and double taps, shown in the UIA help text of the list. In the ship flavor the
    // methods have no body, and the compiler leaves the calls out.
    partial void E2ERowPressed();

    partial void E2EDoubleTap(string outcome);

#if BWC_E2E
    partial void E2ERowPressed()
    {
        _e2eRowPresses++;
        UpdateHelpText();
    }

    partial void E2EDoubleTap(string outcome)
    {
        _e2eDoubleTaps++;
        _e2eDoubleTapResult = outcome;
        UpdateHelpText();
    }
#endif

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        CancelPendingRename();
        if (_rename.IsOpen)
        {
            return;
        }

        // Alt with an arrow key belongs to the window, for example Alt+Up for the parent key (command 698).
        if (e.Key is VirtualKey.Up or VirtualKey.Down or VirtualKey.Left or VirtualKey.Right && IsKeyDown(VirtualKey.Menu))
        {
            return;
        }

        bool shift = IsShiftDown();
        bool control = IsKeyDown(VirtualKey.Control);
#if BWC_E2E
        _e2ePrevKey = _e2eLastKey;
        _e2eLastKey = e.Key.ToString();
        _e2eShift = shift;
        UpdateHelpText();
#endif
        int page = Math.Max(1, (int)(Body.ViewportHeight / ArrangedRow()));

        switch (e.Key)
        {
            case VirtualKey.Up:
                Navigate(_focus < 0 ? 0 : _focus - 1, shift, control);
                e.Handled = true;
                break;
            case VirtualKey.Down:
                Navigate(_focus < 0 ? 0 : _focus + 1, shift, control);
                e.Handled = true;
                break;
            case VirtualKey.PageUp:
                Navigate((_focus < 0 ? 0 : _focus) - page, shift, control);
                e.Handled = true;
                break;
            case VirtualKey.PageDown:
                Navigate((_focus < 0 ? 0 : _focus) + page, shift, control);
                e.Handled = true;
                break;
            case VirtualKey.Home:
                Navigate(0, shift, control);
                e.Handled = true;
                break;
            case VirtualKey.End:
                Navigate(_rows.Count - 1, shift, control);
                e.Handled = true;
                break;
            case VirtualKey.Space when control:
                if (_focus >= 0)
                {
                    ToggleSelection(_focus);
                }

                e.Handled = true;
                break;
            case VirtualKey.A when control:
                SelectAllRows();
                e.Handled = true;
                break;
            case VirtualKey.F2:
                BeginRename();
                e.Handled = true;
                break;
            case VirtualKey.Delete:
                if (_selected.Count > 0)
                {
                    DeleteRequested?.Invoke(this, EventArgs.Empty);
                    e.Handled = true;
                }

                break;
            case VirtualKey.Enter:
                if (_selected.Count == 1)
                {
                    int index = _selected.First();
                    if (index >= 0 && index < _rows.Count)
                    {
                        _focus = index;
                        RowActivated?.Invoke(this, new DetailsRowActivatedEventArgs(_rows[index]));
                        e.Handled = true;
                    }
                }

                break;
            case VirtualKey.F10 when shift:
            case VirtualKey.Application:
                RaiseContextAtSelection();
                e.Handled = true;
                break;
        }
    }

    /// <summary>
    /// Windows incremental search. Printable characters form a buffer that resets after a one second
    /// pause. A buffer of one repeated character cycles through the values that start with it, from
    /// the value after the focus. Any other buffer selects the first value that starts with it,
    /// starting at the focused value. Ctrl and Alt combinations are not search input.
    /// </summary>
    private void OnCharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (_rename.IsOpen || _rows.Count == 0)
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
            _typeAhead.Clear();
        }

        _typeAheadTick = now;
        _typeAhead.Append(character);
        string buffer = _typeAhead.ToString();
        bool repeated = IsRepeatedCharacter(buffer);
        string prefix = repeated ? buffer[..1] : buffer;
        int start = _focus < 0 ? 0 : (repeated ? _focus + 1 : _focus);
        int match = FindPrefix(prefix, start);
        if (match >= 0)
        {
            SetSingle(match);
            _focus = match;
            RevealIndex(match);
            RefreshRealizedRows();
        }

        e.Handled = true;
    }

    /// <summary>First row at or after <paramref name="start"/> (wrapping) whose name starts with the prefix.</summary>
    private int FindPrefix(string prefix, int start)
    {
        int count = _rows.Count;
        for (var step = 0; step < count; step++)
        {
            int index = (start + step) % count;
            if (_rows[index].Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return -1;
    }

    private void RaiseContextAtSelection()
    {
        int index = _focus;
        if (index < 0 && _selected.Count == 1)
        {
            index = _selected.First();
        }

        if (index < 0 || index >= _rows.Count)
        {
            // Nothing is selected, so the menu is the list background menu (measured for Shift+F10).
            ContextRequested?.Invoke(
                this,
                new DetailsRowContextRequestedEventArgs(null, this, new Point(24, DenseMetrics.HeaderHeight + 4)));
            return;
        }

        double rowHeight = ArrangedRow();
        double y = DenseMetrics.HeaderHeight + (index * rowHeight) - Body.VerticalOffset + (rowHeight / 2);
        double minimum = DenseMetrics.HeaderHeight + 4;
        var point = new Point(
            24,
            Math.Clamp(y, minimum, Math.Max(minimum, ActualHeight - 4)));
        ContextRequested?.Invoke(
            this,
            new DetailsRowContextRequestedEventArgs(_rows[index], this, point));
    }

    /// <summary>
    /// A press that no row handled, on the scroll viewer, is a press on the empty area below the rows
    /// (or beside them). Presses on a scroll bar belong to the bar and are ignored here.
    /// </summary>
    private void OnBodyPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.Handled || IsWithinScrollBar(e.OriginalSource, Body))
        {
            return;
        }

        _ = Focus(FocusState.Pointer);
        e.Handled = true;
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            ClearSelection();
        }
    }

    private void OnBackgroundRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (e.Handled || _rename.IsOpen ||
            IsWithin(e.OriginalSource, HeaderHost) ||
            IsWithin(e.OriginalSource, RenameBox))
        {
            return;
        }

        _ = Focus(FocusState.Pointer);
        ContextRequested?.Invoke(
            this,
            new DetailsRowContextRequestedEventArgs(null, this, e.GetPosition(this)));
        e.Handled = true;
    }

    /// <summary>
    /// Keyboard navigation. Plain moves select only the target. Ctrl moves the focus and leaves the
    /// selection alone. Shift extends from the anchor, replacing the selection; Shift with Ctrl adds
    /// the range to it.
    /// </summary>
    private void Navigate(int target, bool shift, bool control)
    {
        if (_rows.Count == 0)
        {
            return;
        }

        target = Math.Clamp(target, 0, _rows.Count - 1);
        if (shift)
        {
            int anchor = _anchor >= 0 ? _anchor : (_focus >= 0 ? _focus : target);
            SelectRange(anchor, target, add: control);
            _anchor = anchor;
        }
        else if (!control)
        {
            SetSingle(target);
        }

        _focus = target;
        RevealIndex(target);
        RefreshRealizedRows();
    }
}
