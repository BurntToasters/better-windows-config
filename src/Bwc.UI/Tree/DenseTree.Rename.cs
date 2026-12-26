using Bwc.UI.Theme;

namespace Bwc.UI.Tree;

/// <summary>The inline rename: F2, the slow second click, and the place of the box.</summary>
public sealed partial class DenseTree
{
    /// <summary>Starts the inline rename of this node when the double-click time passes with no other input.</summary>
    private void ArmRename(TreeNode node)
    {
        if (!node.CanRename)
        {
            return;
        }

        _pendingRenameNode = node;
        _renameTimer ??= CreateRenameTimer();
        _renameTimer.Interval = TimeSpan.FromMilliseconds(ClickTiming.DoubleClickMilliseconds());
        _renameTimer.Start();
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer CreateRenameTimer()
    {
        Microsoft.UI.Dispatching.DispatcherQueueTimer timer = DispatcherQueue.CreateTimer();
        timer.IsRepeating = false;
        timer.Tick += OnRenameTimerTick;
        return timer;
    }

    private void CancelPendingRename()
    {
        _pendingRenameNode = null;
        _renameTimer?.Stop();
    }

    private void OnRenameTimerTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        TreeNode? pending = _pendingRenameNode;
        _pendingRenameNode = null;
        if (pending is not null && !_rename.IsOpen && ReferenceEquals(pending, SelectedNode) && ClickTiming.HasFocusWithin(this))
        {
            BeginRename();
        }
    }

    /// <summary>
    /// Starts the inline rename box for the selected node. F2 uses the same path. Nothing happens when no node is
    /// selected or the selected node has <see cref="TreeNode.CanRename"/> false.
    /// </summary>
    public void BeginRenameSelected() => BeginRename();

    private void BeginRename()
    {
        if (SelectedNode is { CanRename: true } node)
        {
            _rename.Open(node, node.Name);
        }
    }

    /// <summary>Puts the rename box over the label of the node, and at most as wide as the part of the row in view.</summary>
    private void PlaceRenameBox(TreeNode node)
    {
        int index = _rows.IndexOfNode(node);
        if (index < 0)
        {
            return;
        }

        double left = TreeRowElement.LabelStartFor(node);
        double viewport = Scroller.ViewportWidth > 0 ? Scroller.ViewportWidth : ActualWidth;
        _rename.Place(node.Name, left, index * RowHeight(), DenseMetrics.TreeRowHeight, Math.Max(0, viewport - left - 1));
    }
}
