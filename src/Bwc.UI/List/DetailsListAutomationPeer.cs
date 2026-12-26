using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;

namespace Bwc.UI.List;

/// <summary>
/// UIA peer for the details list. The list is a Table: RowCount is the number of values, ColumnCount
/// is the number of columns, and GetColumnHeaders returns the header items in column order. The Grid
/// pattern is the same object, so a client that reads only Grid sees the same counts. Rows are not
/// realized until they scroll into view, so GetItem returns null for a distant row, as the grid contract wants.
/// The Selection pattern names every selected row, also one that is scrolled away.
/// </summary>
internal sealed class DetailsListAutomationPeer : FrameworkElementAutomationPeer, ITableProvider, IGridProvider, ISelectionProvider
{
    private readonly DetailsList _list;

    public DetailsListAutomationPeer(DetailsList list)
        : base(list)
    {
        _list = list;
    }

    public int RowCount => _list.Count;

    public int ColumnCount => _list.Columns.Count;

    public RowOrColumnMajor RowOrColumnMajor => RowOrColumnMajor.RowMajor;

    public bool CanSelectMultiple => true;

    public bool IsSelectionRequired => false;

    public IRawElementProviderSimple[] GetSelection() =>
        [.. _list.SelectedIndexes.Take(RowPeers.MaxSelection).Select(index => ProviderFromPeer(
            _list.RealizedRow(index) is { } element && RowPeers.For(element) is { } peer
                ? peer
                : new OffscreenRowAutomationPeer(this, new OffscreenRow(_list, _list.RowAt(index)))))];

    /// <summary>
    /// The cell at a grid position. A realized row gives its cell text (Name, Type, or Data for the column), so the
    /// name cell carries the value name and the data cell carries the data. A row that is not realized, or a column
    /// that does not exist, gives null: no item was found.
    /// </summary>
    public IRawElementProviderSimple GetItem(int row, int column)
    {
        if (_list.RealizedRow(row)?.Row is not { } details || column < 0 || column >= ColumnCount)
        {
            return null!;
        }

        return ProviderFromPeer(new ListCellAutomationPeer(this, "DetailsListCell", row, column, details.CellText(column)));
    }

    public IRawElementProviderSimple[] GetColumnHeaders()
    {
        var headers = new IRawElementProviderSimple[ColumnCount];
        for (var column = 0; column < headers.Length; column++)
        {
            // The header is built with the list. The list stands in for a title that has no peer.
            headers[column] = ProviderFromPeer(
                _list.HeaderTitleAt(column) is { } title && RowPeers.For(title) is { } peer ? peer : this);
        }

        return headers;
    }

    public IRawElementProviderSimple[] GetRowHeaders() => Array.Empty<IRawElementProviderSimple>();

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Table;

    protected override string GetClassNameCore() => "DetailsList";

    protected override bool IsControlElementCore() => true;

    protected override bool IsContentElementCore() => true;

    protected override object? GetPatternCore(PatternInterface patternInterface)
    {
        return patternInterface switch
        {
            PatternInterface.Table => this,
            PatternInterface.Grid => this,
            PatternInterface.Selection => this,
            _ => base.GetPatternCore(patternInterface),
        };
    }

    /// <summary>A selected value while its row is scrolled away.</summary>
    private sealed class OffscreenRow(DetailsList list, DetailsRow row) : IOffscreenRow
    {
        public string ClassName => DetailsRowAutomationPeer.RowClassName;

        public AutomationControlType ControlType => AutomationControlType.DataItem;

        public string Name => row.Name;

        public string AutomationId => DetailsRowAutomationPeer.IdFor(Index);

        public bool IsSelected => list.IsRowSelected(Index);

        private int Index => list.DisplayIndexOf(row);

        public void Select() => list.SelectRow(Index, focus: true);

        public void AddToSelection() => list.AddRowToSelection(Index);

        public void RemoveFromSelection() => list.RemoveRowFromSelection(Index);

        public void Reveal() => list.RevealIndex(Index);
    }
}
