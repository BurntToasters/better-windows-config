using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace Bwc.UI.Hex;

/// <summary>
/// Selection by dragging the mouse (docs/failure-modes/hex-editor.md, "A drag selects nothing"). The editor captures the
/// pointer and not the row, because a scroll gives the row element to other bytes.
/// </summary>
public sealed partial class HexEditor
{
    private static readonly TimeSpan DragScrollInterval = TimeSpan.FromMilliseconds(50);

    private DispatcherQueueTimer? _dragScrollTimer;
    private uint? _dragPointer;
    private Point _dragPoint;

    /// <summary>Starts a drag after a press on a byte. A finger scrolls the editor, so touch does not select.</summary>
    internal void BeginDrag(PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch || !CapturePointer(e.Pointer))
        {
            return;
        }

        _dragPointer = e.Pointer.PointerId;
    }

    private void OnDragMoved(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId != _dragPointer)
        {
            return;
        }

        _dragPoint = e.GetCurrentPoint(_scroll).Position;
        ExtendToDragPoint();
        if (_dragPoint.Y >= 0 && _dragPoint.Y < _scroll.ViewportHeight)
        {
            _dragScrollTimer?.Stop();
            return;
        }

        // The pointer sends nothing while it rests outside, so a timer goes on with the scroll.
        if (_dragScrollTimer is null)
        {
            _dragScrollTimer = DispatcherQueue.CreateTimer();
            _dragScrollTimer.Interval = DragScrollInterval;
            _dragScrollTimer.Tick += (_, _) => ExtendToDragPoint();
        }

        _dragScrollTimer.Start();
    }

    private void OnDragEnded(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId == _dragPointer)
        {
            EndDrag();
        }
    }

    private void EndDrag()
    {
        _dragScrollTimer?.Stop();
        if (_dragPointer is not null)
        {
            _dragPointer = null;
            ReleasePointerCaptures();
        }
    }

    /// <summary>
    /// Extends the selection to the byte under the pointer, or to the nearest one. The column stays the one of the press.
    /// </summary>
    private void ExtendToDragPoint()
    {
        if (_length == 0)
        {
            return;
        }

        double y = _dragPoint.Y + _scroll.VerticalOffset;
        long row = Math.Clamp((long)Math.Floor(y / ArrangedRow()), 0, _rowCount - 1);
        long target = (row * BytesPerRow) + ColumnAt(_dragPoint.X + _scroll.HorizontalOffset, _editAscii);
        if (Math.Min(target, _length - 1) != _caret && !(target >= _length && _caret == _length))
        {
            MoveCaret(target, extend: true);
        }
    }
}
