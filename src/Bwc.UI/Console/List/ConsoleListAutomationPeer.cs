using Bwc.UI.List;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.UI.Console.List;

/// <summary>
/// UIA peer of the console list. The probed classic list is a List with the Scroll, Grid and Table patterns; this one
/// adds Selection (multiple). RowCount is the number of rows and ColumnCount the number of visible columns. Items are
/// realized only near the viewport, so GetItem returns null for a distant row, as the grid contract wants. A selected row
/// that is scrolled away is still in the selection.
/// </summary>
internal sealed class ConsoleListAutomationPeer :
    FrameworkElementAutomationPeer,
    ITableProvider,
    IGridProvider,
    ISelectionProvider,
    IScrollProvider
{
    private const double NoScroll = -1;
    private readonly ConsoleList _list;

    public ConsoleListAutomationPeer(ConsoleList list)
        : base(list)
    {
        _list = list;
    }

    public int RowCount => _list.Count;

    public int ColumnCount => _list.VisibleColumns.Count;

    public RowOrColumnMajor RowOrColumnMajor => RowOrColumnMajor.RowMajor;

    public bool CanSelectMultiple => _list.MultiSelect;

    public bool IsSelectionRequired => false;

    public double HorizontalScrollPercent => Percent(_list.ScrollHost.HorizontalOffset, _list.ScrollHost.ScrollableWidth);

    public double VerticalScrollPercent => Percent(_list.ScrollHost.VerticalOffset, _list.ScrollHost.ScrollableHeight);

    public double HorizontalViewSize => ViewSize(_list.ScrollHost.ViewportWidth, _list.ScrollHost.ExtentWidth);

    public double VerticalViewSize => ViewSize(_list.ScrollHost.ViewportHeight, _list.ScrollHost.ExtentHeight);

    public bool HorizontallyScrollable => _list.ScrollHost.ScrollableWidth > 0;

    public bool VerticallyScrollable => _list.ScrollHost.ScrollableHeight > 0;

    public IRawElementProviderSimple GetItem(int row, int column)
    {
        if (_list.RealizedItem(row)?.Row is not { } shown || column < 0 || column >= ColumnCount)
        {
            return null!;
        }

        string text = shown.CellText(_list.VisibleColumns[column].Index);
        return ProviderFromPeer(new ListCellAutomationPeer(this, "ConsoleListCell", row, column, text));
    }

    public IRawElementProviderSimple[] GetColumnHeaders()
    {
        var headers = new IRawElementProviderSimple[ColumnCount];
        for (int column = 0; column < headers.Length; column++)
        {
            // The header is built with the columns. The list stands in for a title that has no peer.
            headers[column] = ProviderFromPeer(
                _list.HeaderPanel.ItemAt(column) is { } title && RowPeers.For(title) is { } peer ? peer : this);
        }

        return headers;
    }

    public IRawElementProviderSimple[] GetRowHeaders() => [];

    public IRawElementProviderSimple[] GetSelection() =>
        [.. _list.SelectedRows.Take(RowPeers.MaxSelection).Select(row => ProviderFromPeer(
            _list.RealizedItem(row.Index) is { } item && RowPeers.For(item) is { } peer
                ? peer
                : new OffscreenRowAutomationPeer(this, new OffscreenItem(_list, row))))];

    public void Scroll(ScrollAmount horizontalAmount, ScrollAmount verticalAmount)
    {
        ScrollViewer host = _list.ScrollHost;
        double x = host.HorizontalOffset + Delta(horizontalAmount, host.ViewportWidth);
        double y = host.VerticalOffset + Delta(verticalAmount, host.ViewportHeight);
        _ = host.ChangeView(Math.Clamp(x, 0, host.ScrollableWidth), Math.Clamp(y, 0, host.ScrollableHeight), null, disableAnimation: true);
    }

    public void SetScrollPercent(double horizontalPercent, double verticalPercent)
    {
        ScrollViewer host = _list.ScrollHost;
        double? x = horizontalPercent < 0 ? null : Math.Clamp(horizontalPercent, 0, 100) / 100 * host.ScrollableWidth;
        double? y = verticalPercent < 0 ? null : Math.Clamp(verticalPercent, 0, 100) / 100 * host.ScrollableHeight;
        _ = host.ChangeView(x, y, null, disableAnimation: true);
    }

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.List;

    protected override string GetClassNameCore() => "ConsoleList";

    protected override bool IsControlElementCore() => true;

    protected override bool IsContentElementCore() => true;

    protected override object? GetPatternCore(PatternInterface patternInterface) => patternInterface switch
    {
        PatternInterface.Table => this,
        PatternInterface.Grid => this,
        PatternInterface.Selection => this,
        PatternInterface.Scroll => this,
        _ => base.GetPatternCore(patternInterface),
    };

    private static double Percent(double offset, double scrollable) => scrollable > 0 ? offset / scrollable * 100 : NoScroll;

    private static double ViewSize(double viewport, double extent) => extent > 0 ? Math.Min(100, viewport / extent * 100) : 100;

    private static double Delta(ScrollAmount amount, double viewport) => amount switch
    {
        ScrollAmount.LargeDecrement => -viewport,
        ScrollAmount.SmallDecrement => -ConsoleListMetrics.RowHeight,
        ScrollAmount.LargeIncrement => viewport,
        ScrollAmount.SmallIncrement => ConsoleListMetrics.RowHeight,
        _ => 0,
    };

    /// <summary>A selected row while its item is scrolled away.</summary>
    private sealed class OffscreenItem(ConsoleList list, ConsoleListRow row) : IOffscreenRow
    {
        public string ClassName => ConsoleListItemAutomationPeer.ItemClassName;

        public AutomationControlType ControlType => AutomationControlType.ListItem;

        public string Name => list.ItemAutomationName(row);

        public string AutomationId => ConsoleListItemAutomationPeer.IdFor(row.Index);

        public bool IsSelected => list.IsRowSelected(row.Index);

        public void Select() => list.SelectIndex(row.Index, focus: true);

        public void AddToSelection() => list.AddIndexToSelection(row.Index);

        public void RemoveFromSelection() => list.RemoveIndexFromSelection(row.Index);

        public void Reveal() => list.RevealIndex(row.Index);
    }
}
