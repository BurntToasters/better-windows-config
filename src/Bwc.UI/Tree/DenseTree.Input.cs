using Bwc.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.System;
using static Bwc.UI.List.ListInput;

namespace Bwc.UI.Tree;

/// <summary>The mouse, the keyboard and type-ahead.</summary>
public sealed partial class DenseTree
{
    internal void RowTapped(TreeRowElement row)
    {
        if (row.Node is not { } node)
        {
            return;
        }

        // BEH-010: the press qualified as a slow click. The rename starts only after the double-click time.
        bool slow = _pressQualifies && ReferenceEquals(_pressNode, node) && ReferenceEquals(SelectedNode, node);
        _pressQualifies = false;
        SelectNode(node, scroll: false);
        _ = Focus(FocusState.Pointer);
        if (slow)
        {
            ArmRename(node);
        }
    }

    /// <summary>
    /// A left press on a row. It cancels a pending rename. The press qualifies for a slow click when the key was the
    /// only selection, the tree had the focus before the press, no Shift or Ctrl is held, the key was selected for the
    /// double-click time, and the previous press was more than that time ago.
    /// </summary>
    internal void RowLeftPressed(TreeRowElement row)
    {
        CancelPendingRename();
        long now = ClickTiming.Now();
        bool quiet = now - _lastPressAt >= ClickTiming.DoubleClickMilliseconds();
        _lastPressAt = now;
        bool modified = IsKeyDown(VirtualKey.Shift) || IsKeyDown(VirtualKey.Control);
        _pressNode = row.Node;
        _pressQualifies = quiet && !modified && row.Node is { } node && ReferenceEquals(SelectedNode, node) &&
            ClickTiming.HasFocusWithin(this) && ClickTiming.IsSlowSecondClick(_selectedAtTick);
    }

    /// <summary>
    /// A double-click on a row's label toggles the node. A double-click on a leaf does nothing, and
    /// the row is selected first, as a classic TreeView does.
    /// </summary>
    internal void RowDoubleTapped(TreeRowElement row)
    {
        CancelPendingRename();
        if (row.Node is not { HasChildren: true } node)
        {
            return;
        }

        SelectNode(node, scroll: false);
        _ = Focus(FocusState.Pointer);
        ToggleNode(node);
    }

    internal void ChevronTapped(TreeRowElement row)
    {
        if (row.Node is not { HasChildren: true } node)
        {
            return;
        }

        SelectNode(node, scroll: false);
        ToggleNode(node);
    }

    /// <summary>Selects the parent of the selected key (Alt+Up and Backspace). The root has no parent.</summary>
    public void GoToParentOfSelected() => GoToParent();

    internal void RowRightPressed(TreeRowElement row)
    {
        if (row.Node is not { } node)
        {
            return;
        }

        SelectNode(node, scroll: false);
        _ = Focus(FocusState.Pointer);
    }

    internal void RowRightTapped(TreeRowElement row, RightTappedRoutedEventArgs e)
    {
        if (row.Node is not { } node)
        {
            return;
        }

        SelectNode(node, scroll: false);
        _ = Focus(FocusState.Pointer);
        ContextRequested?.Invoke(
            this,
            new TreeNodeContextRequestedEventArgs(node, row, e.GetPosition(row)));
    }

    private void MoveTo(int index)
    {
        if (_rows.Count == 0)
        {
            return;
        }

        index = Math.Clamp(index, 0, _rows.Count - 1);
        SelectNode(_rows[index]);
    }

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

        int page = Math.Max(1, (int)(Scroller.ViewportHeight / RowHeight()) - 1);
        int current = SelectedNode is null ? -1 : _rows.IndexOfNode(SelectedNode);
        bool shift = IsKeyDown(VirtualKey.Shift);
        bool control = IsKeyDown(VirtualKey.Control);

        switch (e.Key)
        {
            case VirtualKey.Up:
                MoveTo(current < 0 ? 0 : current - 1);
                e.Handled = true;
                break;
            case VirtualKey.Down:
                MoveTo(current < 0 ? 0 : current + 1);
                e.Handled = true;
                break;
            case VirtualKey.PageUp:
                MoveTo(current < 0 ? 0 : current - page);
                e.Handled = true;
                break;
            case VirtualKey.PageDown:
                MoveTo(current < 0 ? 0 : current + page);
                e.Handled = true;
                break;
            case VirtualKey.Home:
                MoveTo(0);
                e.Handled = true;
                break;
            case VirtualKey.End:
                MoveTo(_rows.Count - 1);
                e.Handled = true;
                break;
            case VirtualKey.Left:
                CollapseOrGoToParent();
                e.Handled = true;
                break;
            case VirtualKey.Right:
                ExpandOrGoToChild();
                e.Handled = true;
                break;
            case VirtualKey.Back:
                // ACC-025: Backspace selects the parent key. It does not collapse the selected key.
                GoToParent();
                e.Handled = true;
                break;
            case VirtualKey.Add:
                ExpandSelected();
                e.Handled = true;
                break;
            case VirtualKey.Subtract:
                CollapseSelected();
                e.Handled = true;
                break;
            case VirtualKey.Multiply:
                ExpandSubtreeSelectedAsync().Forget("dense tree expand subtree");
                e.Handled = true;
                break;
            case VirtualKey.F2:
                BeginRename();
                e.Handled = true;
                break;
            case VirtualKey.Delete:
                if (SelectedNode is not null)
                {
                    DeleteRequested?.Invoke(this, EventArgs.Empty);
                    e.Handled = true;
                }

                break;
            case VirtualKey.C when control:
                if (SelectedNode is not null)
                {
                    CopyKeyNameRequested?.Invoke(this, EventArgs.Empty);
                    e.Handled = true;
                }

                break;
            case VirtualKey.F10 when shift:
            case VirtualKey.Application:
                RaiseContextAtSelection();
                e.Handled = true;
                break;
        }
    }

    private void RaiseContextAtSelection()
    {
        if (SelectedNode is not { } node)
        {
            return;
        }

        int index = _rows.IndexOfNode(node);
        if (index < 0)
        {
            return;
        }

        double rowHeight = RowHeight();
        double y = (index * rowHeight) - Scroller.VerticalOffset + (rowHeight / 2);
        var point = new Point(24, Math.Clamp(y, 4, Math.Max(4, ActualHeight - 4)));
        ContextRequested?.Invoke(
            this,
            new TreeNodeContextRequestedEventArgs(node, this, point));
    }

    private void CollapseOrGoToParent()
    {
        var node = SelectedNode;
        if (node is null)
        {
            MoveTo(0);
            return;
        }

        if (node.IsExpanded)
        {
            CollapseNode(node);
            return;
        }

        GoToParent();
    }

    /// <summary>Selects the parent of the selected key. The root has no parent, so nothing changes there.</summary>
    private void GoToParent()
    {
        if (SelectedNode?.Parent is { } parent)
        {
            MoveTo(_rows.IndexOfNode(parent));
        }
    }

    private void ExpandOrGoToChild()
    {
        var node = SelectedNode;
        if (node is null)
        {
            MoveTo(0);
            return;
        }

        if (node.HasChildren && !node.IsExpanded)
        {
            _ = ExpandNodeAsync(node);
            return;
        }

        // An expanded node moves to its first child. A node with no visible child stays put, so the
        // next row (a sibling) is never selected by Right.
        if (node.IsExpanded)
        {
            int next = _rows.IndexOfNode(node) + 1;
            if (next < _rows.Count && _rows[next].Depth > node.Depth)
            {
                MoveTo(next);
            }
        }
    }

    private void OnCharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (_rename.IsOpen)
        {
            return;
        }

        char character = e.Character;
        if (char.IsControl(character) || _rows.Count == 0)
        {
            return;
        }

        long now = Environment.TickCount64;
        if (now - _typeAheadTick > TypeAheadWindowMs)
        {
            _typeAhead.Clear();
        }

        _typeAheadTick = now;
        if (_typeAhead.Length >= MaxTypeAheadLength)
        {
            _typeAhead.Remove(0, _typeAhead.Length - MaxTypeAheadLength + 1);
        }

        _typeAhead.Append(character);
        string prefix = _typeAhead.ToString();
        int current = SelectedNode is null ? -1 : _rows.IndexOfNode(SelectedNode);

        // One letter repeated (or a single letter) cycles through the rows that start with it, from the
        // row after the selection. Any other prefix is matched from the selected row, inclusive, so a
        // longer prefix keeps the row the shorter prefix already selected.
        bool cycle = IsRepeatedCharacter(prefix);
        string search = cycle ? prefix[..1] : prefix;
        int start = cycle ? current + 1 : Math.Max(0, current);

        for (var step = 0; step < _rows.Count; step++)
        {
            int index = (start + step) % _rows.Count;
            if (_rows[index].Name.StartsWith(search, StringComparison.OrdinalIgnoreCase))
            {
                MoveTo(index);
                break;
            }
        }

        e.Handled = true;
    }

    /// <summary>The tree ignores case here, so "aA" cycles too.</summary>
    private static bool IsRepeatedCharacter(string text)
    {
        for (var i = 1; i < text.Length; i++)
        {
            if (char.ToUpperInvariant(text[i]) != char.ToUpperInvariant(text[0]))
            {
                return false;
            }
        }

        return true;
    }
}
