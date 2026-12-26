using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace Bwc.UI.List;

/// <summary>The column widths: saved ones, the dividers, and the last column that fills the list.</summary>
public sealed partial class DetailsList
{
    /// <summary>
    /// True after the user changed a column width or the host set a saved one. The last column fills the list until then, so
    /// its width is not a choice and there is nothing to save.
    /// </summary>
    public bool HasSetColumnWidths { get; private set; }

    /// <summary>Sum of all column widths in DIPs.</summary>
    public double ColumnsTotalWidth
    {
        get
        {
            double total = 0;
            foreach (var column in _columns)
            {
                total += column.Width;
            }

            return total;
        }
    }

    /// <summary>
    /// Sets a saved column width, clamped to the 40 DIP minimum. The last column does not fill the list any more, see
    /// <see cref="HasSetColumnWidths"/>. A width that is not a number is ignored.
    /// </summary>
    public void SetColumnWidth(string columnKey, double width)
    {
        int index = FindColumnIndex(columnKey);
        if (index >= 0 && double.IsFinite(width))
        {
            _ = ChangeColumnWidth(index, width);
            HasSetColumnWidths = true;
        }
    }

    /// <summary>Double click on a divider: the column gets the width of its longest text.</summary>
    internal void AutoSizeColumn(int index)
    {
        if (index < 0 || index >= _columns.Count)
        {
            return;
        }

        double width = MeasureText(_columns[index].Header) + 8 + 12;

        // Measuring 200,000 rows on the UI thread would stall input. A bounded prefix plus the
        // realized rows is representative and keeps the resize responsive.
        int sample = Math.Min(_rows.Count, AutoSizeSampleRows);
        for (var i = 0; i < sample; i++)
        {
            width = Math.Max(width, CellWidth(_rows[i], index));
        }

        foreach (var row in _realized)
        {
            if (row.Row is { } details)
            {
                width = Math.Max(width, CellWidth(details, index));
            }
        }

        SetUserColumnWidth(index, Math.Ceiling(width));
    }

    /// <summary>
    /// The column width that shows the whole text of a cell. The layout rounds the text and the edges of the cell to device
    /// pixels, and 1 DIP more keeps the ellipsis away.
    /// </summary>
    private double CellWidth(DetailsRow row, int column) =>
        DetailsRowElement.CellInset(column) + MeasureText(row.CellText(column)) + DetailsRowElement.CellRightPad + 1;

    /// <summary>
    /// Press on a divider grip starts a drag. The list takes the pointer, so the moves and the release
    /// reach the list for the whole drag, not only while the pointer stays over the 4 DIP grip.
    /// </summary>
    internal void OnDividerPressed(int index, PointerRoutedEventArgs e)
    {
#if BWC_E2E
        _e2ePresses++;
        UpdateHelpText();
#endif
        _dragColumn = index;
        _dragStartX = e.GetCurrentPoint(this).Position.X;
        _dragStartWidth = _columns[index].Width;
        bool captured = CapturePointer(e.Pointer);
#if BWC_E2E
        _e2eCaptured = captured;
        UpdateHelpText();
#endif
        e.Handled = true;
    }

    private void OnListPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_dragColumn < 0)
        {
            return;
        }

#if BWC_E2E
        _e2eMoves++;
        UpdateHelpText();
#endif
        double x = e.GetCurrentPoint(this).Position.X;
        SetUserColumnWidth(_dragColumn, _dragStartWidth + (x - _dragStartX));
        e.Handled = true;
    }

    private void OnListPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_dragColumn < 0)
        {
            return;
        }

#if BWC_E2E
        _e2eReleases++;
        UpdateHelpText();
#endif
        _dragColumn = -1;
        ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    /// <summary>Capture was taken away (for example by a dialog). The drag ends.</summary>
    private void OnListCaptureLost(object sender, PointerRoutedEventArgs e)
    {
#if BWC_E2E
        _e2eLost++;
        UpdateHelpText();
#endif
        _dragColumn = -1;
    }

    private int FindColumnIndex(string key)
    {
        for (var i = 0; i < _columns.Count; i++)
        {
            if (string.Equals(_columns[i].Key, key, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>A width the user gives a column. A click on a divider that moves nothing is not a choice.</summary>
    private void SetUserColumnWidth(int index, double width)
    {
        if (ChangeColumnWidth(index, width))
        {
            HasSetColumnWidths = true;
        }
    }

    /// <summary>
    /// Changes a width inside the classic range, so a corrupt setting cannot make a column unreadable or huge. False when
    /// the column has that width already.
    /// </summary>
    private bool ChangeColumnWidth(int index, double width)
    {
        double clamped = Math.Clamp(Math.Round(width), MinColumnWidth, MaxColumnWidth);
        if (Math.Abs(_columns[index].Width - clamped) < 0.01)
        {
            return false;
        }

        _columns[index].Width = clamped;
        Header.NotifyColumnWidthsChanged();
        foreach (var row in _realized)
        {
            row.InvalidateMeasure();
            row.InvalidateArrange();
        }

        return true;
    }

    /// <summary>
    /// The last column takes the rest of the list until a width is set. After that no size change moves a column.
    /// </summary>
    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0)
        {
            return;
        }

        // Rounded down: a column that is a part of a DIP wider than the list brings up a scroll bar.
        double rest = Math.Max(MinColumnWidth, Math.Floor(e.NewSize.Width - ColumnsTotalWidth + _columns[^1].Width));
        if (HasSetColumnWidths && !_firstLayoutDone && AreFilledDefaults(rest))
        {
            HasSetColumnWidths = false;
        }

        if (!HasSetColumnWidths)
        {
            _ = ChangeColumnWidth(_columns.Count - 1, rest);
        }
    }

    /// <summary>
    /// Settings of older versions always hold a width for the last column, the one it was filled to. Such widths look like
    /// this at the first layout: the others have their defaults and the last one ends at the edge of the list.
    /// </summary>
    private bool AreFilledDefaults(double rest) =>
        _columns.SkipLast(1).All(column => column.Width == column.DefaultWidth) && Math.Abs(_columns[^1].Width - rest) <= 1;

    private double MeasureText(string text)
    {
        _probe.Text = text;
        _probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return _probe.DesiredSize.Width;
    }
}
