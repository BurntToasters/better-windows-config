using System.Text;
using Bwc.UI.List;
using Bwc.UI.Theme;
using Microsoft.UI.Xaml;
#if BWC_E2E
using Microsoft.UI.Xaml.Automation;
#endif
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Bwc.UI.Tree;

/// <summary>Selection changed to a different visible node.</summary>
public sealed class TreeNodeEventArgs : EventArgs
{
    public TreeNodeEventArgs(TreeNode node)
    {
        Node = node;
    }

    public TreeNode Node { get; }
}

/// <summary>F2 rename committed. The host decides whether the name is written anywhere.</summary>
public sealed class TreeRenameRequestedEventArgs : EventArgs
{
    public TreeRenameRequestedEventArgs(TreeNode node, string newName)
    {
        Node = node;
        NewName = newName;
    }

    public TreeNode Node { get; }

    public string NewName { get; }
}

/// <summary>A child load failed during expand. The node was collapsed again and no rows were added.</summary>
public sealed class TreeNodeErrorEventArgs : EventArgs
{
    public TreeNodeErrorEventArgs(TreeNode node, Exception exception)
    {
        Node = node;
        Exception = exception;
    }

    public TreeNode Node { get; }

    public Exception Exception { get; }
}

/// <summary>A right-click or menu key request for one tree row.</summary>
public sealed class TreeNodeContextRequestedEventArgs : EventArgs
{
    public TreeNodeContextRequestedEventArgs(TreeNode node, FrameworkElement element, Point point)
    {
        Node = node;
        Element = element;
        Point = point;
    }

    public TreeNode Node { get; }

    public FrameworkElement Element { get; }

    public Point Point { get; }
}

/// <summary>
/// Dense classic tree. The visible nodes live in one flat list; ItemsRepeater with StackLayout
/// virtualizes that list inside a ScrollViewer. Expanding a large node inserts rows in chunks over
/// several dispatcher turns and a collapse cancels the remaining chunks.
/// </summary>
public sealed partial class DenseTree : UserControl
{
    private const int ExpandChunkSize = 500;
#if BWC_E2E
    private const string E2ETreeExpandChunkDelayVariable = "BWC_E2E_TREE_EXPAND_CHUNK_DELAY_MS";
#endif
    private const long TypeAheadWindowMs = 1000;
    private const int MaxTypeAheadLength = 32;
    private const double MinimumLabelVisibleDip = 40;
    private const double LeftRevealMarginDip = 8;

    private readonly FlatNodeList _rows = new();
    private readonly List<TreeNode> _roots = new();
    private readonly HashSet<TreeRowElement> _realized = new();
    private readonly Dictionary<TreeNode, CancellationTokenSource> _expandTokens = new();
    private readonly StringBuilder _typeAhead = new();
    private readonly InlineRenameBox<TreeNode> _rename;
    private readonly RowSelectionEvents<TreeNode> _selectionEvents;
    private long _typeAheadTick;

    // When the selected key became selected, in ClickTiming ticks. A slow second click is measured from it.
    private long _selectedAtTick;

    // A slow click starts the rename after the double-click time, unless other input comes first (BEH-010).
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _renameTimer;
    private TreeNode? _pendingRenameNode;
    private TreeNode? _pressNode;
    private bool _pressQualifies;
    private long _lastPressAt;
    private bool _metricsSubscribed;

    public DenseTree()
    {
        InitializeComponent();

        Repeater.ItemsSource = _rows;
        Repeater.ElementPrepared += OnElementPrepared;
        Repeater.ElementClearing += OnElementClearing;

        KeyDown += OnKeyDown;
        LosingFocus += OnTreeLosingFocus;
        CharacterReceived += OnCharacterReceived;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += OnActualThemeChanged;

        _rename = new InlineRenameBox<TreeNode>(
            RenameBox,
            this,
            PlaceRenameBox,
            (node, newName) => RenameRequested?.Invoke(this, new TreeRenameRequestedEventArgs(node, newName)));
        _selectionEvents = new RowSelectionEvents<TreeNode>(this, RealizedRow);
        LostFocus += (_, _) => CancelPendingRename();
        UpdateHelpText();
    }

    /// <summary>The current roots, in display order.</summary>
    public IReadOnlyList<TreeNode> Roots => _roots;

    /// <summary>Applies the window fill and persistent classic edge used by trees hosted in classic dialogs.</summary>
    internal void UseClassicDialogSurface()
    {
        SurfaceGrid.Background = BwcBrushes.Window;
        SurfaceGrid.BorderBrush = BwcBrushes.Shadow;
        SurfaceGrid.BorderThickness = new Thickness(1);
    }

    /// <summary>The selected node, or null when nothing is selected.</summary>
    public TreeNode? SelectedNode { get; private set; }

    /// <summary>Number of visible flattened rows.</summary>
    public int VisibleRowCount => _rows.Count;

    /// <summary>Raised after the selected node changes.</summary>
    public event EventHandler<TreeNodeEventArgs>? SelectionChanged;

    /// <summary>
    /// Raised when a rename is committed with Enter or by a click elsewhere, and the user changed the name in the box.
    /// </summary>
    public event EventHandler<TreeRenameRequestedEventArgs>? RenameRequested;

    /// <summary>
    /// Raised for a right-click on a row or a keyboard menu request. The row is selected before
    /// the event fires. The member hides the UIElement event of the same name because the payload
    /// is row specific.
    /// </summary>
    public new event EventHandler<TreeNodeContextRequestedEventArgs>? ContextRequested;

    /// <summary>
    /// Raised when a child load fails during expand (for example access denied). The host shows the
    /// error. The tree has already collapsed the node, so no spinner or partial children remain.
    /// </summary>
    public event EventHandler<TreeNodeErrorEventArgs>? ExpandFailed;

    /// <summary>Raised when Delete is pressed with a selected node.</summary>
    public event EventHandler? DeleteRequested;

    /// <summary>Raised when Ctrl+C is pressed with a selected node.</summary>
    public event EventHandler? CopyKeyNameRequested;

    /// <summary>
    /// Replaces the roots. A root that was already expanded before the call is shown with its
    /// visible descendants, so a host can open the first level at startup without a load event.
    /// </summary>
    public void SetRoots(IReadOnlyList<TreeNode> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);
        CancelAllPendingExpands();
        _rename.Close();

        _roots.Clear();
        _roots.AddRange(roots);
        SelectedNode = null;
        _selectionEvents.Reset();

        var visible = new List<TreeNode>();
        for (var i = 0; i < _roots.Count; i++)
        {
            TreeNode root = _roots[i];
            root.RebaseDepth(0, parent: null);
            root.SiblingIndex = i;
            visible.Add(root);
            if (root.IsExpanded)
            {
                CollectVisible(root, visible);
            }
        }

        _rows.ResetNotify(visible);
        UpdateHelpText();
    }

    /// <summary>Selects a node that is already visible. The scroll is the minimum needed.</summary>
    public void SelectNode(TreeNode node, bool scroll = true)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (_rows.IndexOfNode(node) < 0)
        {
            return;
        }

        if (!ReferenceEquals(SelectedNode, node))
        {
            CancelPendingRename();
            HashSet<TreeNode>? before = _selectionEvents.Before(SelectedNode is { } old ? [old] : []);
            SelectedNode = node;
            _selectedAtTick = ClickTiming.Now();
            RefreshRealizedSelection();
            _selectionEvents.Raise(before, [node]);
            SelectionChanged?.Invoke(this, new TreeNodeEventArgs(node));
            UpdateHelpText();
        }

        if (scroll)
        {
            RevealNode(node);
        }
    }

    /// <summary>Focuses the tree and selects the first row when there is no selection.</summary>
    public void FocusSelected()
    {
        if (_rows.Count == 0)
        {
            return;
        }

        if (SelectedNode is null)
        {
            SelectNode(_rows[0], scroll: false);
        }

        _ = Focus(FocusState.Keyboard);
        if (SelectedNode is { } selected)
        {
            RevealNode(selected);
        }
    }

    /// <summary>Reapplies the current DenseMetrics values to the control and every realized row.</summary>
    public void ApplyMetrics()
    {
        foreach (var row in _realized.ToArray())
        {
            row.ApplyMetrics();
        }

        _rename.Refresh();
    }

    internal int IndexOfVisibleNode(TreeNode? node) => _rows.IndexOfNode(node);

    /// <summary>
    /// A pointer press in the tree moves XAML focus from the tree to a ScrollViewer: first an outer one that
    /// wraps the tree, then the tree's own. UI Automation does not expose either, so keyboard focus reads as lost
    /// after a double-click collapse. The tree keeps focus when a ScrollViewer would take it. The rename box is
    /// excluded because it takes focus on purpose.
    /// </summary>
    private void OnTreeLosingFocus(object sender, LosingFocusEventArgs args)
    {
        if (_rename.IsOpen || args.NewFocusedElement is not ScrollViewer next)
        {
            return;
        }

        if (IsAncestorOf(next) || IsInsideTree(next))
        {
            _ = args.TrySetNewFocusedElement(this);
        }
    }

    private bool IsAncestorOf(DependencyObject candidate)
    {
        for (DependencyObject? current = VisualTreeHelper.GetParent(this); current is not null;
            current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, candidate))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsInsideTree(DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, this))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when a node is selected and allows an in-place rename. A host can use it for its Rename state.</summary>
    public bool CanRenameSelected => SelectedNode is { CanRename: true };

    internal void RevealNode(TreeNode node)
    {
        var index = _rows.IndexOfNode(node);
        if (index >= 0)
        {
            RevealIndex(index);
            RevealHorizontally(node);
        }
    }

    /// <summary>
    /// Scrolls horizontally only when the selected node's label start is off screen, so a shallow
    /// selection keeps the classic unscrolled geometry. The label start stays a few DIPs in view on
    /// the left, and at least <see cref="MinimumLabelVisibleDip"/> of the label stays visible on the right.
    /// </summary>
    private void RevealHorizontally(TreeNode node)
    {
        double viewport = Scroller.ViewportWidth;
        if (viewport <= 0)
        {
            return;
        }

        double labelStart = TreeRowElement.LabelStartFor(node);
        double offset = Scroller.HorizontalOffset;
        if (labelStart < offset)
        {
            Scroller.ChangeView(Math.Max(0, labelStart - LeftRevealMarginDip), null, null, disableAnimation: true);
        }
        else if (labelStart + MinimumLabelVisibleDip > offset + viewport)
        {
            Scroller.ChangeView(labelStart + MinimumLabelVisibleDip - viewport, null, null, disableAnimation: true);
        }
    }

    private void OnElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is not TreeRowElement row || args.Index < 0 || args.Index >= _rows.Count)
        {
            return;
        }

        var node = _rows[args.Index];
        row.Attach(this, node);
        row.SetSelected(ReferenceEquals(node, SelectedNode));
        _realized.Add(row);
        _selectionEvents.Prepared(node);
    }

    private void OnElementClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        if (args.Element is TreeRowElement row)
        {
            _realized.Remove(row);
            row.Detach();
        }
    }

    private void RefreshRealizedSelection()
    {
        foreach (var row in _realized)
        {
            row.SetSelected(ReferenceEquals(row.Node, SelectedNode));
        }
    }

    private void RevealIndex(int index)
    {
        if (index < 0 || index >= _rows.Count)
        {
            return;
        }

        double rowHeight = RowHeight();
        double top = index * rowHeight;
        double bottom = top + rowHeight;
        double offset = Scroller.VerticalOffset;
        double viewport = Scroller.ViewportHeight;
        if (viewport <= 0)
        {
            return;
        }

        if (top < offset)
        {
            Scroller.ChangeView(null, top, null, disableAnimation: true);
        }
        else if (bottom > offset + viewport)
        {
            Scroller.ChangeView(null, bottom - viewport, null, disableAnimation: true);
        }
    }

    /// <summary>The height a row takes on screen. Every step from a row number to an offset uses it.</summary>
    private double RowHeight() => ArrangedRowHeight.For(this, DenseMetrics.TreeRowHeight);

    /// <summary>The element of a node, or null while its row is not realized.</summary>
    internal TreeRowElement? RealizedRow(TreeNode node)
    {
        foreach (TreeRowElement row in _realized)
        {
            if (ReferenceEquals(row.Node, node))
            {
                return row;
            }
        }

        return null;
    }

    private void UpdateHelpText()
    {
#if BWC_E2E
        // E2E-only: debug counts in UIA help text would be announced by screen readers in ship builds.
        AutomationProperties.SetHelpText(this, $"Rows={_rows.Count};Selected={SelectedNode?.Name ?? string.Empty}");
#endif
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_metricsSubscribed)
        {
            DenseMetrics.Changed += OnMetricsChanged;
            _metricsSubscribed = true;
        }

        ApplyMetrics();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_metricsSubscribed)
        {
            DenseMetrics.Changed -= OnMetricsChanged;
            _metricsSubscribed = false;
        }

        CancelAllPendingExpands();
    }

    private void OnMetricsChanged(object? sender, EventArgs e)
    {
        ApplyMetrics();
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        foreach (var row in _realized)
        {
            row.ApplyTheme();
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new DenseTreeAutomationPeer(this);
}
