#if BWC_E2E
using System.Globalization;
#endif
using System.Text;
using Bwc.UI.Console.Shell;
using Bwc.UI.List;
using Bwc.UI.Theme;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Bwc.UI.Console.List;

/// <summary>
/// The result list of the console frame. Columns and rows come from the caller; the list owns the view mode, the
/// sort, the column widths, the selection and the focus. Items are virtualized in every view mode, so a list of
/// thousands of rows has a few dozen elements. Selection, focus and anchor are held as rows, never as indexes, so a
/// sort, a view switch or a row replacement cannot move them to other rows. Failure modes:
/// docs/failure-modes/console-list.md.
/// </summary>
public sealed partial class ConsoleList : UserControl
{
    /// <summary>
    /// The narrowest a column can be made, in DIPs. A BWC choice: a zero width column cannot be grabbed
    /// again.
    /// </summary>
    public const double MinColumnWidth = 12;

    /// <summary>The widest a column can be made, in DIPs.</summary>
    public const double MaxColumnWidth = 4096;

    private const double DefaultColumnWidth = 120;
    private const int LabelSampleRows = 500;
    private const int AutoFitFirstRows = 200;
    private const int AutoFitLongestRows = 100;
    private const long TypeAheadTimeoutMs = 1000;
    private const double HorizontalKeyStep = 16;

    private readonly List<ConsoleListColumn> _all = [];
    private readonly List<ConsoleListColumn> _visible = [];
    private readonly HashSet<ConsoleListItemElement> _realized = [];
    private readonly HashSet<ConsoleListRow> _selected = [];
    private readonly TranslateTransform _headerOffset = new();
    private readonly TextBlock _probe;
    private readonly StringBuilder _typeAhead = new();
    private readonly RowSelectionEvents<ConsoleListRow> _selectionEvents;

    private List<ConsoleListRow> _source = [];
    private List<ConsoleListRow> _rows = [];
    private ConsoleListRow? _focusRow;
    private ConsoleListRow? _anchorRow;
    private ConsoleListViewMode _mode = ConsoleListViewMode.Detail;
    private readonly List<ConsoleListSortKey> _sortStack = [];
    private string? _sortColumnId;
    private ConsoleListSortDirection _sortDirection = ConsoleListSortDirection.None;
    private double _labelItemWidth = 120;
    private bool _listFocused;
    private long _typeAheadTick;
    private ConsoleListColumn? _dragColumn;
    private double _dragStartX;
    private double _dragStartWidth;
    private XamlRoot? _observedRoot;
    private double _observedScale;
    private bool _metricsSubscribed;
#if BWC_E2E
    private int _e2eSelectionChanges;
#endif

    public ConsoleList()
    {
        InitializeComponent();
        AutomationProperties.SetName(this, ConsoleStrings.Get("ConsoleListName"));
        AutomationProperties.SetName(HeaderHost, ConsoleStrings.Get("ConsoleListHeaderName"));

        Header.Attach(this);
        Header.RenderTransform = _headerOffset;
        HeaderHost.Background = BwcBrushes.Face;
        Repeater.ElementPrepared += OnElementPrepared;
        Repeater.ElementClearing += OnElementClearing;
        Repeater.ItemsSource = _rows;

        _probe = new TextBlock
        {
            Opacity = 0,
            IsHitTestVisible = false,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = DenseMetrics.FontFamily,
            FontSize = DenseMetrics.FontSize,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        HeaderClip.Children.Add(_probe);
        _selectionEvents = new RowSelectionEvents<ConsoleListRow>(this, row => RealizedItem(row.Index));

        HeaderClip.SizeChanged += OnHeaderClipSizeChanged;
        Body.ViewChanged += OnBodyViewChanged;
        Body.PointerWheelChanged += OnBodyWheel;
        Body.PointerPressed += OnBodyPressed;
        SizeChanged += (_, _) => UpdateHelpText();
        KeyDown += OnKeyDown;
        CharacterReceived += OnCharacterReceived;
        GotFocus += OnListGotFocus;
        LostFocus += OnListLostFocus;
        RightTapped += OnBackgroundRightTapped;
        AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnListPointerMoved), handledEventsToo: true);
        AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnListPointerReleased), handledEventsToo: true);
        AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnListCaptureLost), handledEventsToo: true);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) => RefreshTheme();

        ApplyMetrics();
        ApplyLayout();
        UpdateHelpText();
    }

    /// <summary>Raised after the set of selected rows changed.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>Raised for Enter, a double click on a row and UI Automation Invoke. The row is the focused one.</summary>
    public event EventHandler<ConsoleListItemEventArgs>? ItemActivated;

    /// <summary>
    /// Raised once for a right click on a row, the empty area or a header, and for Shift+F10 and the context-menu key
    /// when the list gets the key. Inside the console shell the shell sees the keys first and the host calls
    /// <see cref="RaiseContextAtFocus"/>.
    /// </summary>
    public event EventHandler<ConsoleListContextEventArgs>? ContextMenuRequested;

    /// <summary>Raised after the sort mark changed (a header click, <see cref="Sort"/>, a hidden sort column).</summary>
    public event EventHandler? SortChanged;

    /// <summary>Raised after the view mode changed.</summary>
    public event EventHandler? ViewModeChanged;

    /// <summary>
    /// Raised after a column width, visibility or order was changed by the user or by a setter, not by
    /// ApplyState.
    /// </summary>
    public event EventHandler? ColumnStateChanged;

    /// <summary>All columns, hidden ones included, in display order.</summary>
    public IReadOnlyList<ConsoleListColumn> Columns => _all;

    /// <summary>The visible columns in display order.</summary>
    public IReadOnlyList<ConsoleListColumn> VisibleColumns => _visible;

    /// <summary>The number of rows.</summary>
    public int Count => _rows.Count;

    /// <summary>The rows as displayed (after the sort).</summary>
    public IReadOnlyList<ConsoleListRow> Rows => _rows;

    /// <summary>The selected rows in display order.</summary>
    public IReadOnlyList<ConsoleListRow> SelectedRows => _selected.OrderBy(row => row.Index).ToList();

    /// <summary>The focused row (the one with the dotted rectangle), or null.</summary>
    public ConsoleListRow? FocusedRow => _focusRow;

    /// <summary>The display index of the focused row, or -1.</summary>
    public int FocusedIndex => _focusRow?.Index ?? -1;

    /// <summary>The sorted column, or null while the caller's order is shown.</summary>
    public string? SortColumnId => _sortDirection == ConsoleListSortDirection.None ? null : _sortColumnId;

    /// <summary>The direction of the sort.</summary>
    public ConsoleListSortDirection SortDirection => _sortDirection;

    /// <summary>
    /// False (the default): a sort is by one column, stable against the caller's order. True: a sort sorts the order shown
    /// now, so a tie keeps the order the earlier sorts made (<see cref="SortStack"/>). The Local Group Policy Editor sets it.
    /// </summary>
    public bool CumulativeSort { get; set; }

    /// <summary>
    /// The columns sorted so far, oldest first, one entry per column with its last direction. Empty unless
    /// <see cref="CumulativeSort"/> is set. The last entry is the sort mark. Replaying the entries in order over the caller's
    /// order gives the order shown, so the stack is all a caller needs to keep or restore.
    /// </summary>
    public IReadOnlyList<ConsoleListSortKey> SortStack => _sortStack.ToArray();

    /// <summary>The view mode. A change keeps the selection and the focus and reveals the focused row.</summary>
    public ConsoleListViewMode ViewMode
    {
        get => _mode;
        set => SetViewMode(value);
    }

    /// <summary>The accessible name of the list. The default is the internal caption the classic list carries.</summary>
    public string ListName
    {
        get => AutomationProperties.GetName(this);
        set => AutomationProperties.SetName(this, value ?? string.Empty);
    }

    /// <summary>
    /// The UIA name of an item. The default is the label (the first cell). The Local Group Policy host appends the word
    /// the classic host appends; this control adds nothing itself.
    /// </summary>
    public Func<ConsoleListRow, string>? ItemNameFormatter { get; set; }

    /// <summary>
    /// True (the default) lets the list hold several selected rows. False keeps one: Ctrl+A does nothing, and Ctrl+Space,
    /// Ctrl+click, Shift+click and Shift+arrow select only the row they reach.
    /// </summary>
    public bool MultiSelect { get; set; } = true;

    /// <summary>False for a list whose rows never have an icon. The first column then starts below its header text.</summary>
    public bool HasIcons { get; set; } = true;

    internal double FirstColumnInset => HasIcons ? ConsoleListMetrics.LabelLeft : ConsoleListMetrics.CellPad;

    /// <summary>The sum of the visible column widths in DIPs.</summary>
    public double ColumnsTotalWidth => _visible.Sum(column => column.Width);

    internal double LabelItemWidth => _labelItemWidth;

    internal ScrollViewer ScrollHost => Body;

    internal ConsoleListHeader HeaderPanel => Header;

    /// <summary>Row height in DIPs in Detail, Small Icons and List.</summary>
    public double RowHeight => ConsoleListMetrics.RowHeight;

    /// <summary>Header height in DIPs.</summary>
    public double HeaderHeight => ConsoleListMetrics.HeaderHeight;

    /// <summary>
    /// Replaces the rows. The rows are shown in the current sort. The default is another list: it starts at the top with no
    /// selection, no focus and no anchor. A refresh of the list that is shown must say so, or the view jumps to the top.
    /// </summary>
    /// <param name="rows">The new rows.</param>
    /// <param name="keepSelectionByTag">
    /// A refresh. The rows whose tag equals the tag of a selected, focused or anchor row of the old list take their place, the
    /// others are dropped, and the scroll position stays.
    /// </param>
    /// <param name="keepScroll">A refresh that clears the selection and keeps only the scroll position.</param>
    public void SetRows(IEnumerable<ConsoleListRow> rows, bool keepSelectionByTag = false, bool keepScroll = false)
    {
        ArgumentNullException.ThrowIfNull(rows);
        List<ConsoleListRow> list = rows.ToList();
        if (list.Any(row => row is null))
        {
            throw new ArgumentException("A row is null.", nameof(rows));
        }

        List<object> selectedTags = [];
        object? focusTag = null;
        object? anchorTag = null;
        if (keepSelectionByTag)
        {
            selectedTags = _selected.Select(row => row.Tag).Where(tag => tag is not null).Cast<object>().ToList();
            focusTag = _focusRow?.Tag;
            anchorTag = _anchorRow?.Tag;
        }

        bool hadSelection = _selected.Count > 0;
        foreach (ConsoleListRow old in _source)
        {
            old.Index = -1;
        }

        _source = list;
        _selected.Clear();
        _focusRow = null;
        _anchorRow = null;
        _typeAhead.Clear();
        _selectionEvents.Reset();
        ApplySort();

        if (keepSelectionByTag && (selectedTags.Count > 0 || focusTag is not null))
        {
            var byTag = new Dictionary<object, ConsoleListRow>();
            foreach (ConsoleListRow row in _rows)
            {
                if (row.Tag is { } tag)
                {
                    _ = byTag.TryAdd(tag, row);
                }
            }

            foreach (object tag in selectedTags)
            {
                if (byTag.TryGetValue(tag, out ConsoleListRow? row))
                {
                    _ = _selected.Add(row);
                }
            }

            _focusRow = focusTag is not null && byTag.TryGetValue(focusTag, out ConsoleListRow? focus) ? focus : null;
            _anchorRow = anchorTag is not null && byTag.TryGetValue(anchorTag, out ConsoleListRow? anchor) ? anchor : null;
        }

        RecomputeLabelWidth();
        bool refresh = keepSelectionByTag || keepScroll;
        Rebind(preserveScroll: refresh);
        if (!refresh)
        {
            _ = Body.ChangeView(0, 0, null, disableAnimation: true);
        }

        if (hadSelection || _selected.Count > 0)
        {
            RaiseSelectionChanged();
        }
        else
        {
            UpdateHelpText();
        }
    }

    /// <summary>Puts the keyboard focus in the list.</summary>
    public void FocusList() => _ = Focus(FocusState.Keyboard);

    internal string ItemAutomationName(ConsoleListRow row) => ItemNameFormatter?.Invoke(row) ?? row.Text;

    internal ConsoleListItemElement? RealizedItem(int index)
    {
        foreach (ConsoleListItemElement item in _realized)
        {
            if (item.Index == index)
            {
                return item;
            }
        }

        return null;
    }

    /// <summary>Re-reads the dense metrics: heights, fonts and item sizes.</summary>
    public void ApplyMetrics()
    {
        HeaderHost.Height = ConsoleListMetrics.HeaderHeight;
        _probe.FontSize = DenseMetrics.FontSize;
        _probe.FontFamily = DenseMetrics.FontFamily;
        Header.ApplyMetrics();
        foreach (ConsoleListItemElement item in _realized.ToArray())
        {
            item.ApplyMetrics();
        }

        if (_source.Count > 0)
        {
            RecomputeLabelWidth();
        }

        ApplyLayout();
    }

    private void RefreshTheme()
    {
        HeaderHost.Background = BwcBrushes.Face;
        Header.RefreshTheme();
        foreach (ConsoleListItemElement item in _realized)
        {
            item.ApplyTheme();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_metricsSubscribed)
        {
            DenseMetrics.Changed += OnMetricsChanged;
            _metricsSubscribed = true;
        }

        if (XamlRoot is { } root && !ReferenceEquals(_observedRoot, root))
        {
            if (_observedRoot is not null)
            {
                _observedRoot.Changed -= OnXamlRootChanged;
            }

            _observedRoot = root;
            _observedScale = root.RasterizationScale;
            root.Changed += OnXamlRootChanged;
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

        if (_observedRoot is not null)
        {
            _observedRoot.Changed -= OnXamlRootChanged;
            _observedRoot = null;
        }
    }

    private void OnMetricsChanged(object? sender, EventArgs e) => ApplyMetrics();

    /// <summary>A new rasterization scale (the window moved to another monitor) needs the icons again.</summary>
    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (Math.Abs(sender.RasterizationScale - _observedScale) < 0.001)
        {
            return;
        }

        _observedScale = sender.RasterizationScale;
        foreach (ConsoleListItemElement item in _realized)
        {
            item.ApplyIcon();
        }
    }

    private void OnHeaderClipSizeChanged(object sender, SizeChangedEventArgs e)
    {
        HeaderClip.Clip = new RectangleGeometry
        {
            Rect = new Rect(0, 0, Math.Max(0, e.NewSize.Width), Math.Max(0, e.NewSize.Height)),
        };
    }

    private void OnElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is not ConsoleListItemElement item || args.Index < 0 || args.Index >= _rows.Count)
        {
            return;
        }

        ConsoleListRow row = _rows[args.Index];
        item.Attach(this, args.Index, row, _selected.Contains(row), IsFocusedRow(args.Index));
        _ = _realized.Add(item);
        _selectionEvents.Prepared(row);
    }

    private void OnElementClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        if (args.Element is ConsoleListItemElement item)
        {
            _ = _realized.Remove(item);
            item.Detach();
        }
    }

    private bool IsFocusedRow(int index) => _listFocused && _focusRow is not null && _focusRow.Index == index;

    private void OnListGotFocus(object sender, RoutedEventArgs e)
    {
        _listFocused = true;
        RefreshRealized();
    }

    private void OnListLostFocus(object sender, RoutedEventArgs e)
    {
        _listFocused = false;
        RefreshRealized();
    }

    private double MeasureText(string text)
    {
        _probe.Text = text;
        _probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return _probe.DesiredSize.Width;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ConsoleListAutomationPeer(this);

    private void UpdateHelpText()
    {
#if BWC_E2E
        // E2E only: the state of the list as UIA help text, because counts would be announced by screen readers.
        CultureInfo c = CultureInfo.InvariantCulture;
        Size item = ItemSize();
        string selectedIdx = string.Join(",", _selected.Select(row => row.Index).OrderBy(i => i).Take(64));
        string selectedTags = string.Join(",", _selected.OrderBy(row => row.Index).Take(64).Select(row => row.Tag?.ToString() ?? string.Empty));
        string widths = string.Join(",", _visible.Select(column => column.Width.ToString("0.##", c)));
        string order = string.Join(",", _visible.Select(column => column.Id));
        string hidden = string.Join(",", _all.Where(column => !column.Visible).Select(column => column.Id));
        string text = string.Create(
            c,
            $"Rows={_rows.Count};Selected={_selected.Count};SelectedIdx={selectedIdx};SelectedTags={selectedTags};" +
            $"Focus={_focusRow?.Index ?? -1};FocusTag={_focusRow?.Tag};Anchor={_anchorRow?.Index ?? -1};Mode={_mode};" +
            $"Sort={SortColumnId ?? "none"};SortDir={_sortDirection};Realized={_realized.Count};PerLine={PerLine()};" +
            $"ItemSize={item.Width:0.##},{item.Height:0.##};Viewport={Body.ViewportWidth:0.##},{Body.ViewportHeight:0.##};" +
            $"Offset={Body.HorizontalOffset:0.##},{Body.VerticalOffset:0.##};Widths={widths};Order={order};Hidden={hidden};" +
            $"SelEvents={_e2eSelectionChanges}");
        AutomationProperties.SetHelpText(this, text);
#endif
    }
}
