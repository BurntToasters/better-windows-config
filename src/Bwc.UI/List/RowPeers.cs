using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;

namespace Bwc.UI.List;

/// <summary>What the UI Automation peers of the tree, the value list and the console list share.</summary>
internal static class RowPeers
{
    /// <summary>
    /// A client that asks for the selection gets a peer for each row. After Ctrl+A in a large key that is work without use
    /// on the UI thread, so the answer ends here.
    /// </summary>
    public const int MaxSelection = 1000;

    /// <summary>The peer of an element, created when it has none yet. The framework gives none for a closed element.</summary>
    public static AutomationPeer? For(UIElement element) =>
        FrameworkElementAutomationPeer.FromElement(element) ?? FrameworkElementAutomationPeer.CreatePeerForElement(element);
}

/// <summary>
/// Stands in for a selected row that has no element because it is scrolled away. It has the name and the automation id of
/// the row, tells the client that it is off screen, and can bring the row into view.
/// </summary>
internal sealed class OffscreenRowAutomationPeer : AutomationPeer, ISelectionItemProvider, IScrollItemProvider
{
    private readonly AutomationPeer _container;
    private readonly IOffscreenRow _row;

    public OffscreenRowAutomationPeer(AutomationPeer container, IOffscreenRow row)
    {
        _container = container;
        _row = row;
    }

    public bool IsSelected => _row.IsSelected;

    public IRawElementProviderSimple SelectionContainer => ProviderFromPeer(_container);

    public void Select() => _row.Select();

    public void AddToSelection() => _row.AddToSelection();

    public void RemoveFromSelection() => _row.RemoveFromSelection();

    public void ScrollIntoView() => _row.Reveal();

    protected override string GetClassNameCore() => _row.ClassName;

    protected override AutomationControlType GetAutomationControlTypeCore() => _row.ControlType;

    protected override string GetNameCore() => _row.Name;

    protected override string GetAutomationIdCore() => _row.AutomationId;

    protected override bool IsOffscreenCore() => true;

    protected override bool IsControlElementCore() => true;

    protected override bool IsContentElementCore() => true;

    protected override object? GetPatternCore(PatternInterface patternInterface) =>
        patternInterface is PatternInterface.SelectionItem or PatternInterface.ScrollItem ? this : null;
}

/// <summary>
/// The row behind an <see cref="OffscreenRowAutomationPeer"/>. It holds the row object, never a row number.
/// </summary>
internal interface IOffscreenRow
{
    string ClassName { get; }

    AutomationControlType ControlType { get; }

    string Name { get; }

    string AutomationId { get; }

    bool IsSelected { get; }

    void Select();

    void AddToSelection();

    void RemoveFromSelection();

    void Reveal();
}

/// <summary>
/// UIA peer of one cell of a list row: a DataItem with the Value and GridItem patterns whose name and value are the cell
/// text. Row and Column are its grid position. The cell is not in the visual tree and is read only.
/// </summary>
internal sealed class ListCellAutomationPeer : AutomationPeer, IValueProvider, IGridItemProvider
{
    private readonly AutomationPeer _grid;
    private readonly string _className;

    public ListCellAutomationPeer(AutomationPeer grid, string className, int row, int column, string text)
    {
        _grid = grid;
        _className = className;
        Row = row;
        Column = column;
        Value = text;
    }

    public string Value { get; }

    public bool IsReadOnly => true;

    public int Row { get; }

    public int Column { get; }

    public int RowSpan => 1;

    public int ColumnSpan => 1;

    public IRawElementProviderSimple ContainingGrid => ProviderFromPeer(_grid);

    /// <summary>A cell is read only, so the value cannot be set through UI Automation.</summary>
    public void SetValue(string value)
    {
    }

    protected override string GetClassNameCore() => _className;

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.DataItem;

    protected override string GetNameCore() => Value;

    protected override object? GetPatternCore(PatternInterface patternInterface) =>
        patternInterface is PatternInterface.Value or PatternInterface.GridItem ? this : null;
}
