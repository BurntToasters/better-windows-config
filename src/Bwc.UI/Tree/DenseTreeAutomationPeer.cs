using Bwc.UI.List;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;

namespace Bwc.UI.Tree;

/// <summary>
/// UIA peer for the tree control itself. It reports the Tree control type so clients treat the rows
/// as tree items, and the Selection pattern with the one selected row. The name and automation id come
/// from the XAML AutomationProperties.
/// </summary>
internal sealed class DenseTreeAutomationPeer : FrameworkElementAutomationPeer, ISelectionProvider
{
    private readonly DenseTree _tree;

    public DenseTreeAutomationPeer(DenseTree owner)
        : base(owner)
    {
        _tree = owner;
    }

    public bool CanSelectMultiple => false;

    public bool IsSelectionRequired => false;

    public IRawElementProviderSimple[] GetSelection()
    {
        if (_tree.SelectedNode is not { } node)
        {
            return [];
        }

        AutomationPeer? row = _tree.RealizedRow(node) is { } element ? RowPeers.For(element) : null;
        return [ProviderFromPeer(row ?? new OffscreenRowAutomationPeer(this, new OffscreenNode(_tree, node)))];
    }

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Tree;

    protected override string GetClassNameCore() => "DenseTree";

    protected override bool IsControlElementCore() => true;

    protected override bool IsContentElementCore() => true;

    protected override object? GetPatternCore(PatternInterface patternInterface) =>
        patternInterface == PatternInterface.Selection ? this : base.GetPatternCore(patternInterface);

    /// <summary>The selected node while its row is scrolled away.</summary>
    private sealed class OffscreenNode(DenseTree tree, TreeNode node) : IOffscreenRow
    {
        public string ClassName => TreeRowAutomationPeer.RowClassName;

        public AutomationControlType ControlType => AutomationControlType.TreeItem;

        public string Name => node.Name;

        public string AutomationId => TreeRowAutomationPeer.IdFor(tree.IndexOfVisibleNode(node));

        public bool IsSelected => ReferenceEquals(tree.SelectedNode, node);

        public void Select()
        {
            tree.SelectNode(node);
            tree.FocusSelected();
        }

        public void AddToSelection() => Select();

        /// <summary>The tree always keeps its selected row, as <see cref="TreeRowAutomationPeer"/> says.</summary>
        public void RemoveFromSelection()
        {
        }

        public void Reveal() => tree.RevealNode(node);
    }
}
