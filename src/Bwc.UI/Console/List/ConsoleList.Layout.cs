using Bwc.UI.Theme;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace Bwc.UI.Console.List;

/// <summary>The view modes, the place of an item, and the scroll position.</summary>
public sealed partial class ConsoleList
{
    /// <summary>Scrolls so the item is inside the viewport. Out of range is ignored.</summary>
    public void RevealIndex(int index)
    {
        if (index < 0 || index >= _rows.Count)
        {
            return;
        }

        Rect item = ItemContentRect(index);
        if (_mode == ConsoleListViewMode.List)
        {
            double offset = Body.HorizontalOffset;
            double viewport = Body.ViewportWidth;
            if (viewport <= 0)
            {
                return;
            }

            if (item.Left < offset)
            {
                _ = Body.ChangeView(item.Left, null, null, disableAnimation: true);
            }
            else if (item.Right > offset + viewport)
            {
                _ = Body.ChangeView(item.Right - viewport, null, null, disableAnimation: true);
            }

            return;
        }

        double top = Body.VerticalOffset;
        double height = Body.ViewportHeight;
        if (height <= 0)
        {
            return;
        }

        if (item.Top < top)
        {
            _ = Body.ChangeView(null, item.Top, null, disableAnimation: true);
        }
        else if (item.Bottom > top + height)
        {
            _ = Body.ChangeView(null, item.Bottom - height, null, disableAnimation: true);
        }
    }

    private void ScrollToFocusOrStart()
    {
        if (_focusRow is { Index: >= 0 } row)
        {
            Body.UpdateLayout();
            RevealIndex(row.Index);
        }
        else
        {
            _ = Body.ChangeView(0, 0, null, disableAnimation: true);
        }
    }

    private void SetViewMode(ConsoleListViewMode mode)
    {
        if (!Enum.IsDefined(mode) || mode == _mode)
        {
            return;
        }

        _mode = mode;
        ApplyLayout();
        RecomputeLabelWidth();
        Rebind(preserveScroll: false);
        _ = Body.ChangeView(0, 0, null, disableAnimation: true);
        Body.UpdateLayout();
        ConsoleListRow? target = _focusRow ?? _selected.OrderBy(row => row.Index).FirstOrDefault();
        if (target is not null)
        {
            RevealIndex(target.Index);
            _ = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (target.Index >= 0)
                {
                    RevealIndex(target.Index);
                }

                UpdateHelpText();
            });
        }

        ViewModeChanged?.Invoke(this, EventArgs.Empty);
        UpdateHelpText();
    }

    /// <summary>
    /// Lays the items out on the grid of the current view mode again (the Line Up Icons command). The items have no free
    /// placement, so the grid is always the item order; this makes a new layout object and keeps the mode, the scroll
    /// position, the selection and the focus.
    /// </summary>
    public void LineUpItems()
    {
        ApplyLayout();
        Body.UpdateLayout();
    }

    private void ApplyLayout()
    {
        double itemWidth = _mode == ConsoleListViewMode.LargeIcons ? ConsoleListMetrics.LargeCellWidth : _labelItemWidth;
        double itemHeight = _mode == ConsoleListViewMode.LargeIcons ? ConsoleListMetrics.LargeCellHeight : ConsoleListMetrics.RowHeight;
        switch (_mode)
        {
            case ConsoleListViewMode.Detail:
                Repeater.Layout = new StackLayout { Orientation = Orientation.Vertical, Spacing = 0 };
                Body.HorizontalScrollMode = ScrollMode.Enabled;
                Body.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
                Body.VerticalScrollMode = ScrollMode.Enabled;
                Body.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                Repeater.HorizontalAlignment = HorizontalAlignment.Stretch;
                Repeater.VerticalAlignment = VerticalAlignment.Top;
                HeaderHost.Visibility = Visibility.Visible;
                break;
            case ConsoleListViewMode.List:
                Repeater.Layout = GridLayout(Orientation.Vertical, itemWidth, itemHeight);
                Body.HorizontalScrollMode = ScrollMode.Enabled;
                Body.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
                Body.VerticalScrollMode = ScrollMode.Disabled;
                Body.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                Repeater.HorizontalAlignment = HorizontalAlignment.Left;
                Repeater.VerticalAlignment = VerticalAlignment.Stretch;
                HeaderHost.Visibility = Visibility.Collapsed;
                break;
            default:
                Repeater.Layout = GridLayout(Orientation.Horizontal, itemWidth, itemHeight);
                Body.HorizontalScrollMode = ScrollMode.Disabled;
                Body.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                Body.VerticalScrollMode = ScrollMode.Enabled;
                Body.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                Repeater.HorizontalAlignment = HorizontalAlignment.Stretch;
                Repeater.VerticalAlignment = VerticalAlignment.Top;
                HeaderHost.Visibility = Visibility.Collapsed;
                break;
        }
    }

    private static UniformGridLayout GridLayout(Orientation orientation, double itemWidth, double itemHeight) => new()
    {
        Orientation = orientation,
        MinItemWidth = itemWidth,
        MinItemHeight = itemHeight,
        MinRowSpacing = 0,
        MinColumnSpacing = 0,
        ItemsStretch = UniformGridLayoutItemsStretch.None,
        ItemsJustification = UniformGridLayoutItemsJustification.Start,
    };

    /// <summary>
    /// The size of one item in the current view mode, in DIPs. Only the StackLayout of Detail puts the height on whole device
    /// pixels; the grid of the other modes places items by the size it is given.
    /// </summary>
    private Size ItemSize() => _mode switch
    {
        ConsoleListViewMode.Detail => new Size(Math.Max(ColumnsTotalWidth, 1), ArrangedRowHeight.For(this, ConsoleListMetrics.RowHeight)),
        ConsoleListViewMode.LargeIcons => new Size(ConsoleListMetrics.LargeCellWidth, ConsoleListMetrics.LargeCellHeight),
        _ => new Size(_labelItemWidth, ConsoleListMetrics.RowHeight),
    };

    /// <summary>
    /// How many items sit on a line: across in the icon modes, down a column in List, one in Detail. Read from the
    /// size the repeater was given, which is what the layout wraps by.
    /// </summary>
    private int PerLine()
    {
        Size item = ItemSize();
        switch (_mode)
        {
            case ConsoleListViewMode.LargeIcons:
            case ConsoleListViewMode.SmallIcons:
            {
                double available = Repeater.ActualWidth > 0 ? Repeater.ActualWidth : Body.ViewportWidth;
                return Math.Max(1, (int)Math.Floor(available / item.Width));
            }

            case ConsoleListViewMode.List:
            {
                double available = Repeater.ActualHeight > 0 ? Repeater.ActualHeight : Body.ViewportHeight;
                return Math.Max(1, (int)Math.Floor(available / item.Height));
            }

            default:
                return 1;
        }
    }

    /// <summary>The rectangle of an item in the content of the scroll viewer (not the viewport), in DIPs.</summary>
    private Rect ItemContentRect(int index)
    {
        Size item = ItemSize();
        int perLine = PerLine();
        return _mode switch
        {
            ConsoleListViewMode.Detail => new Rect(0, index * item.Height, item.Width, item.Height),
            ConsoleListViewMode.List => new Rect((index / perLine) * item.Width, (index % perLine) * item.Height, item.Width, item.Height),
            _ => new Rect((index % perLine) * item.Width, (index / perLine) * item.Height, item.Width, item.Height),
        };
    }

    private double HeaderTop() => _mode == ConsoleListViewMode.Detail ? ConsoleListMetrics.HeaderHeight : 0;

    /// <summary>Where a keyboard context menu of an item appears, in the coordinates of the list.</summary>
    private Point ItemPosition(int index)
    {
        Rect item = ItemContentRect(index);
        double x = Math.Clamp((_mode == ConsoleListViewMode.Detail ? 24 : item.X + (item.Width / 2)) - Body.HorizontalOffset, 0, Math.Max(0, ActualWidth - 4));
        double y = HeaderTop() + item.Y + (item.Height / 2) - Body.VerticalOffset;
        double minimum = HeaderTop() + 4;
        return new Point(x, Math.Clamp(y, minimum, Math.Max(minimum, ActualHeight - 4)));
    }

    private void RecomputeLabelWidth()
    {
        double widest = 0;
        int count = Math.Min(_source.Count, LabelSampleRows);
        for (int i = 0; i < count; i++)
        {
            widest = Math.Max(widest, MeasureText(_source[i].Text));
        }

        double width = Math.Clamp(
            Math.Ceiling(widest) + ConsoleListMetrics.LabelLeft + 6,
            ConsoleListMetrics.MinLabelItemWidth,
            ConsoleListMetrics.MaxLabelItemWidth);
        if (Math.Abs(width - _labelItemWidth) > 0.01)
        {
            _labelItemWidth = width;
            if (_mode is ConsoleListViewMode.SmallIcons or ConsoleListViewMode.List)
            {
                ApplyLayout();
            }
        }
    }

    /// <summary>Binds the repeater to the displayed rows again. The scroll position is kept (clamped) or reset.</summary>
    private void Rebind(bool preserveScroll)
    {
        double horizontal = Body.HorizontalOffset;
        double vertical = Body.VerticalOffset;
        Repeater.ItemsSource = null;
        Repeater.ItemsSource = _rows;
        if (preserveScroll)
        {
            Body.UpdateLayout();
            _ = Body.ChangeView(
                Math.Min(horizontal, Body.ScrollableWidth),
                Math.Min(vertical, Body.ScrollableHeight),
                null,
                disableAnimation: true);
        }

        UpdateHelpText();
    }

    private void OnBodyViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        _headerOffset.X = -Body.HorizontalOffset;
        UpdateHelpText();
    }

    /// <summary>The mouse wheel scrolls across in List, where the list scrolls only that way.</summary>
    private void OnBodyWheel(object sender, PointerRoutedEventArgs e)
    {
        if (_mode != ConsoleListViewMode.List)
        {
            return;
        }

        int delta = e.GetCurrentPoint(Body).Properties.MouseWheelDelta;
        double step = Math.Max(ItemSize().Width, 1);
        _ = Body.ChangeView(Math.Clamp(Body.HorizontalOffset - (delta / 120.0 * step), 0, Body.ScrollableWidth), null, null, disableAnimation: true);
        e.Handled = true;
    }
}
