using Bwc.UI.Theme;
using Bwc.UI.Tree;

namespace Bwc.UI.List;

/// <summary>The inline rename: F2, the slow second click, and the place of the box.</summary>
public sealed partial class DetailsList
{
    /// <summary>Starts the inline rename box for the focused or single selected row. F2 uses the same path.</summary>
    public void BeginRenameSelected() => BeginRename();

    /// <summary>
    /// Commits a rename in progress now, as focus loss would. The host calls it before it rebinds the list
    /// to another key, so the rename reaches the row it started on. Does nothing when no rename is open.
    /// </summary>
    public void CommitPendingRename() => _rename.Commit();

    /// <summary>Starts the inline rename of this row when the double-click time passes with no other input.</summary>
    private void ArmRename(int index)
    {
        _pendingRenameIndex = index;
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
        _pendingRenameIndex = -1;
        _renameTimer?.Stop();
    }

    private void OnRenameTimerTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        int pending = _pendingRenameIndex;
        _pendingRenameIndex = -1;
        if (pending >= 0 && !_rename.IsOpen && pending == _focus && _selected.Count == 1 && _selected.Contains(pending) &&
            ClickTiming.HasFocusWithin(this))
        {
            BeginRename();
        }
    }

    private void BeginRename()
    {
        int index = _focus;
        if (index < 0 && _selected.Count == 1)
        {
            index = _selected.First();
        }

        if (index < 0 || index >= _rows.Count || !_rows[index].Renameable)
        {
            return;
        }

        _rename.Open(_rows[index], _rows[index].Name);
    }

    /// <summary>Puts the rename box over the name of the row, and at most as wide as the name column.</summary>
    private void PlaceRenameBox(DetailsRow row)
    {
        int index = _rows.IndexOf(row);
        if (index < 0)
        {
            return;
        }

        double left = DetailsRowElement.CellInset(0);
        _rename.Place(row.Name, left, index * ArrangedRow(), DenseMetrics.ListRowHeight, Math.Max(0, _columns[0].Width - left - 1));
    }
}
