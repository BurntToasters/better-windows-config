using System.Text;
using Bwc.Core;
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

namespace Bwc.UI.List;

/// <summary>F2 rename committed on a details row. The host decides what to do with the new name.</summary>
public sealed class ListRenameRequestedEventArgs : EventArgs
{
    public ListRenameRequestedEventArgs(DetailsRow row, string newName)
    {
        Row = row;
        NewName = newName;
    }

    public DetailsRow Row { get; }

    public string NewName { get; }
}

/// <summary>A row was double tapped after it became the single selection.</summary>
public sealed class DetailsRowActivatedEventArgs : EventArgs
{
    public DetailsRowActivatedEventArgs(DetailsRow row)
    {
        Row = row;
    }

    public DetailsRow Row { get; }
}

/// <summary>A right-click or menu key request for a details row or the empty list body.</summary>
public sealed class DetailsRowContextRequestedEventArgs : EventArgs
{
    public DetailsRowContextRequestedEventArgs(DetailsRow? row, FrameworkElement element, Point point)
    {
        Row = row;
        Element = element;
        Point = point;
    }

    /// <summary>The row under the pointer, or null when the request came from the empty body.</summary>
    public DetailsRow? Row { get; }

    public FrameworkElement Element { get; }

    public Point Point { get; }
}

/// <summary>
/// Classic details list. A fixed header row sits above a virtualized ItemsRepeater inside a
/// ScrollViewer. Rows are 18 DIP, columns resize with a shared width model, and rows are kept in
/// the classic name order (native collation, default value first). Header clicks do not reorder.
/// Selection and keyboard focus are separate: the focus rectangle belongs to the focused row, which
/// may be unselected. Large lists sort on the thread pool before the result is applied on the UI
/// thread.
/// </summary>
public sealed partial class DetailsList : UserControl
{
    private const double MinColumnWidth = 40;
    private const double MaxColumnWidth = 4096;
    private const int BackgroundSortThreshold = 10_000;
    private const int AutoSizeSampleRows = 200;

    // Windows incremental search: a pause longer than this starts a new type-ahead buffer.
    private const long TypeAheadTimeoutMs = 1000;

    private readonly List<DetailsColumn> _columns = new();
    private readonly HashSet<DetailsRowElement> _realized = new();
    private readonly HashSet<int> _selected = new();
    private readonly TranslateTransform _headerOffset = new();
    private readonly TextBlock _probe;
    private readonly StringBuilder _typeAhead = new();
    private readonly InlineRenameBox<DetailsRow> _rename;
    private readonly RowSelectionEvents<int> _selectionEvents;

    private List<DetailsRow> _rows = new();
    private int _anchor = -1;
    private int _focus = -1;

    // When the selection last changed to a single row, in ClickTiming ticks. A slow second click is measured from it.
    private long _selectedAtTick;

    // A slow click starts the rename after the double-click time, unless other input comes first (BEH-010).
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _renameTimer;
    private int _pendingRenameIndex = -1;
    private long _lastPressAt;
    private bool _listFocused;
    private bool _metricsSubscribed;

    // The first sizes are over. Widths the host set before are the user's from now on, whatever they add up to.
    private bool _firstLayoutDone;
    private int _sortVersion;
    private long _typeAheadTick;
    private int _dragColumn = -1;
    private double _dragStartX;
    private double _dragStartWidth;
#if BWC_E2E
    // E2E-only trace in the UIA help text: divider pointer events, the last key, and Shift as seen by KeyDown.
    private int _e2ePresses;
    private int _e2eMoves;
    private int _e2eReleases;
    private int _e2eLost;
    private bool _e2eCaptured;
    private string _e2eLastKey = "none";
    private string _e2ePrevKey = "none";
    private bool _e2eShift;
    private int _e2eRowPresses;
    private int _e2eDoubleTaps;
    private int _e2eRebuilds;
    private string _e2eDoubleTapResult = "none";
#endif

    public DetailsList()
    {
        InitializeComponent();

        _columns.Add(new DetailsColumn("Name", "Name", 120));
        _columns.Add(new DetailsColumn("Type", "Type", 120));
        _columns.Add(new DetailsColumn("Data", "Data", 380));

        Header.Attach(this);
        Header.RenderTransform = _headerOffset;
        Repeater.ItemTemplate = (DataTemplate)Resources["RowTemplate"];
        Repeater.ItemsSource = _rows;
        Repeater.ElementPrepared += OnElementPrepared;
        Repeater.ElementClearing += OnElementClearing;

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

        HeaderClip.SizeChanged += OnHeaderClipSizeChanged;
        Body.ViewChanged += OnBodyViewChanged;
        SizeChanged += OnSizeChanged;
        KeyDown += OnKeyDown;
        CharacterReceived += OnCharacterReceived;
        GotFocus += OnListGotFocus;
        LostFocus += OnListLostFocus;
        RightTapped += OnBackgroundRightTapped;
        AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnListPointerMoved), handledEventsToo: true);
        AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnListPointerReleased), handledEventsToo: true);
        AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnListCaptureLost), handledEventsToo: true);
        Body.PointerPressed += OnBodyPressed;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += OnActualThemeChanged;
        _rename = new InlineRenameBox<DetailsRow>(
            RenameBox,
            this,
            PlaceRenameBox,
            (row, newName) => RenameRequested?.Invoke(this, new ListRenameRequestedEventArgs(row, newName)));
        _selectionEvents = new RowSelectionEvents<int>(this, RealizedRow);
        LostFocus += (_, _) => CancelPendingRename();
        // The column header is the classic button face (COLOR_BTNFACE), not a Fluent layer color, so it follows the palette.
        HeaderHost.Background = BwcBrushes.Face;

        ApplyMetrics();
        UpdateHelpText();
    }

    /// <summary>Column model. Widths change through <see cref="SetColumnWidth(string, double)"/>.</summary>
    public IReadOnlyList<DetailsColumn> Columns => _columns;

    /// <summary>Number of rows.</summary>
    public int Count => _rows.Count;

    /// <summary>Current row height in DIPs.</summary>
    public double RowHeight => DenseMetrics.ListRowHeight;

    /// <summary>Current header height in DIPs.</summary>
    public double HeaderHeight => DenseMetrics.HeaderHeight;

    /// <summary>Raised after the selected index set changes.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>
    /// Raised when a rename is committed with Enter or by a click elsewhere, and the user changed the name in the box.
    /// </summary>
    public event EventHandler<ListRenameRequestedEventArgs>? RenameRequested;

    /// <summary>
    /// Raised when a row is double tapped. The row is the single selection at that point; header
    /// clicks, the rename box, and multi-selection gestures do not raise it.
    /// </summary>
    public event EventHandler<DetailsRowActivatedEventArgs>? RowActivated;

    /// <summary>
    /// Raised for a right-click on a row or on the empty list body, and for a keyboard menu
    /// request. A row request carries the row; a background request carries null. The member
    /// hides the UIElement event of the same name because the payload is list specific.
    /// </summary>
    public new event EventHandler<DetailsRowContextRequestedEventArgs>? ContextRequested;

    /// <summary>Raised when Delete is pressed with at least one selected value.</summary>
    public event EventHandler? DeleteRequested;

    /// <summary>
    /// Replaces the rows and clears selection, focus, and the type-ahead buffer. The rows are put in
    /// the classic name order. Above 10,000 rows the order is applied when the background sort ends.
    /// </summary>
    public void SetRows(IEnumerable<DetailsRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        int version = ++_sortVersion;
        var list = rows.ToList();
        if (list.Count > BackgroundSortThreshold)
        {
            ResetRows(list);
            SortInBackgroundAsync(version, list).Forget("details list background sort");
            return;
        }

        ResetRows(SortRows(list));
    }

    /// <summary>Reapplies the current DenseMetrics values.</summary>
    public void ApplyMetrics()
    {
        HeaderHost.Height = DenseMetrics.HeaderHeight;
        _probe.FontSize = DenseMetrics.FontSize;
        _probe.FontFamily = DenseMetrics.FontFamily;
        Header.ApplyMetrics();

        foreach (var row in _realized.ToArray())
        {
            row.ApplyMetrics();
        }

        _rename.Refresh();
    }

    /// <summary>The position of a row as displayed (after sorting), or -1 when the row is not in the list.</summary>
    public int DisplayIndexOf(DetailsRow row) => _rows.IndexOf(row);

    internal DetailsRow RowAt(int index) => _rows[index];

    /// <summary>True when the row owns the focus rectangle: the list has keyboard focus and this row is focused.</summary>
    internal bool IsFocusedRow(int index) => _listFocused && index == _focus;

    internal DetailsRowElement? RealizedRow(int index)
    {
        foreach (var row in _realized)
        {
            if (row.Index == index)
            {
                return row;
            }
        }

        return null;
    }

    internal HeaderTitle? HeaderTitleAt(int column) => Header.TitleAt(column);

    internal void RevealIndex(int index)
    {
        if (index < 0 || index >= _rows.Count)
        {
            return;
        }

        double rowHeight = ArrangedRow();
        double top = index * rowHeight;
        double bottom = top + rowHeight;
        double offset = Body.VerticalOffset;
        double viewport = Body.ViewportHeight;
        if (viewport <= 0)
        {
            return;
        }

        if (top < offset)
        {
            Body.ChangeView(null, top, null, disableAnimation: true);
        }
        else if (bottom > offset + viewport)
        {
            Body.ChangeView(null, bottom - viewport, null, disableAnimation: true);
        }
    }

    /// <summary>The height a row takes on screen. Every step from a row number to an offset uses it.</summary>
    private double ArrangedRow() => ArrangedRowHeight.For(this, DenseMetrics.ListRowHeight);

    private void OnElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is not DetailsRowElement row || args.Index < 0 || args.Index >= _rows.Count)
        {
            return;
        }

        row.Attach(this, args.Index, _rows[args.Index], _selected.Contains(args.Index), IsFocusedRow(args.Index));
        _realized.Add(row);
        _selectionEvents.Prepared(args.Index);
    }

    private void OnElementClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        if (args.Element is DetailsRowElement row)
        {
            _realized.Remove(row);
            row.Detach();
        }
    }

    /// <summary>Replaces the rows. Selection, focus, anchor, and the type-ahead buffer are reset.</summary>
    private void ResetRows(List<DetailsRow> rows)
    {
        _rows = rows;
        _selected.Clear();
        _anchor = -1;
        _focus = -1;
        _typeAhead.Clear();
        _selectionEvents.Reset();
        _rename.Close();
#if BWC_E2E
        _e2eRebuilds++;
#endif
        Repeater.ItemsSource = null;
        Repeater.ItemsSource = _rows;
        RaiseSelectionChanged();
    }

    private async Task SortInBackgroundAsync(int version, List<DetailsRow> rows)
    {
        var sorted = await Task.Run(() => SortRows(rows));
        if (version != _sortVersion)
        {
            return;
        }

        ApplySortedRows(sorted);
    }

    /// <summary>
    /// Puts the background-sorted rows in place without changing what the user or the caller sees. The
    /// selection, focus, anchor, and an open rename are kept by row name, so a caller that selected a row
    /// (new value, rename, F5, find) still has it selected when the sort ends.
    /// </summary>
    private void ApplySortedRows(List<DetailsRow> sorted)
    {
        bool InRange(int index) => index >= 0 && index < _rows.Count;

        // Rows map by identity: two rows can show one name (the default value and a literal (Default)).
        List<DetailsRow> selectedRows = _selected.Where(InRange).Select(index => _rows[index]).ToList();
        DetailsRow? focusRow = InRange(_focus) ? _rows[_focus] : null;
        DetailsRow? anchorRow = InRange(_anchor) ? _rows[_anchor] : null;

        var indexByRow = new Dictionary<DetailsRow, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < sorted.Count; i++)
        {
            _ = indexByRow.TryAdd(sorted[i], i);
        }

        _rows = sorted;
        _selected.Clear();
        foreach (DetailsRow row in selectedRows)
        {
            if (indexByRow.TryGetValue(row, out int index))
            {
                _ = _selected.Add(index);
            }
        }

        _focus = focusRow is not null && indexByRow.TryGetValue(focusRow, out int focus) ? focus : -1;
        _anchor = anchorRow is not null && indexByRow.TryGetValue(anchorRow, out int anchor) ? anchor : -1;
        _typeAhead.Clear();
        _selectionEvents.Reset();
        Repeater.ItemsSource = null;
        Repeater.ItemsSource = _rows;
        _rename.Refresh();
        RaiseSelectionChanged();
    }

    /// <summary>
    /// Classic name order, the only sort of the list: the default row first (by IsDefault, not by its text), then the
    /// native collation of the display names. OrderBy is stable, so equal names keep their order.
    /// </summary>
    private static List<DetailsRow> SortRows(IEnumerable<DetailsRow> rows)
    {
        return rows
            .OrderBy(row => row.IsDefault ? 0 : 1)
            .ThenBy(row => row.Name, ListCollation.Comparer)
            .ToList();
    }

    private void OnHeaderClipSizeChanged(object sender, SizeChangedEventArgs e)
    {
        HeaderClip.Clip = new RectangleGeometry
        {
            Rect = new Rect(0, 0, Math.Max(0, e.NewSize.Width), Math.Max(0, e.NewSize.Height)),
        };
    }

    private void OnBodyViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        _headerOffset.X = -Body.HorizontalOffset;
    }

    private void UpdateHelpText()
    {
#if BWC_E2E
        // E2E-only: debug counts in UIA help text would be announced by screen readers in ship builds.
        AutomationProperties.SetHelpText(
            this,
            $"Rows={_rows.Count};Selected={_selected.Count};Focus={_focus};Anchor={_anchor};" +
            $"Presses={_e2ePresses};Captured={_e2eCaptured};Moves={_e2eMoves};Releases={_e2eReleases};Lost={_e2eLost};" +
            $"Key={_e2eLastKey};PrevKey={_e2ePrevKey};Shift={_e2eShift};Width0={_columns[0].Width};" +
            $"RowPresses={_e2eRowPresses};DoubleTaps={_e2eDoubleTaps};TapResult={_e2eDoubleTapResult};" +
            $"Rebuilds={_e2eRebuilds}");
#endif
    }

    private void OnListGotFocus(object sender, RoutedEventArgs e)
    {
        _listFocused = true;
        RefreshRealizedRows();
    }

    private void OnListLostFocus(object sender, RoutedEventArgs e)
    {
        _listFocused = false;
        RefreshRealizedRows();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // A move in the visual tree can raise Loaded twice with no Unloaded between.
        if (!_metricsSubscribed)
        {
            _metricsSubscribed = true;
            DenseMetrics.Changed += OnMetricsChanged;
        }

        ApplyMetrics();
        _ = DispatcherQueue.TryEnqueue(
            Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            () => _firstLayoutDone = true);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _sortVersion++;
        DenseMetrics.Changed -= OnMetricsChanged;
        _metricsSubscribed = false;
        _rename.Close();
    }

    private void OnMetricsChanged(object? sender, EventArgs e)
    {
        ApplyMetrics();
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        Header.RefreshTheme();
        foreach (var row in _realized)
        {
            row.ApplyTheme();
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new DetailsListAutomationPeer(this);
}
