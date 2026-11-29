using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Bwc.UI.Theme;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Bwc.UI.Dialogs;

/// <summary>
/// The classic editable list of the policy "Show Contents" dialog: one column (Value) or two (Value name, Value). The grid
/// always ends with one empty row. Typing into it makes it a real row and adds a new empty row. A cell is read-only until
/// F2, a double click, or a printable key starts an edit. Enter commits and moves to the next column, Escape reverts,
/// Delete on a cell that is not being edited removes the row, the arrows move between cells, and Tab leaves the grid.
/// Only viewport rows have controls; their automation ids (<c>id.R0C1</c>) and names ("Value name, row 1") follow the
/// current row when ItemsRepeater recycles a control.
/// </summary>
public sealed class ClassicEditableGrid : ContentControl, IClassicFocusHost
{
    private readonly IReadOnlyList<string> _columns;
    private readonly ClassicFontSpec _font;
    private readonly ResourceDictionary _styles;
    private readonly RowCollection _rows = new();
    private readonly ItemsRepeater _repeater;
    private readonly ScrollViewer _scroller;
    private readonly double _rowHeight;
    private string _id = string.Empty;
    private int _currentRow;
    private int _currentColumn;
    private TextBox? _editing;
    private string _editOriginal = string.Empty;
    private bool _suspend;
    private int _lastRemoved = -1;

    /// <param name="columns">The column titles. One or two.</param>
    /// <param name="font">The dialog font.</param>
    /// <param name="styles">The classic dialog styles.</param>
    public ClassicEditableGrid(IReadOnlyList<string> columns, ClassicFontSpec font, ResourceDictionary styles)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(styles);
        if (columns.Count is not (1 or 2))
        {
            throw new ArgumentOutOfRangeException(nameof(columns), columns.Count, "An editable grid has one or two columns.");
        }

        _columns = columns;
        _font = font;
        _styles = styles;
        _rowHeight = Math.Max(20, Math.Ceiling(font.DipSize * 1.75));

        var header = new Grid { Background = BwcBrushes.Face };
        for (int i = 0; i < columns.Count; i++)
        {
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var title = new TextBlock
            {
                Text = columns[i],
                Margin = new Thickness(3, 1, 3, 1),
                FontFamily = new FontFamily(font.Face),
                FontSize = font.DipSize,
                Foreground = BwcBrushes.WindowText,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Grid.SetColumn(title, i);
            header.Children.Add(title);
        }

        var headerLine = new Border { BorderBrush = BwcBrushes.Shadow, BorderThickness = new Thickness(0, 0, 0, 1), Child = header };

        _repeater = new ItemsRepeater
        {
            ItemTemplate = new EditableRowFactory(this),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top,
            ItemsSource = _rows,
        };
        _repeater.Layout = new StackLayout
        {
            Orientation = Orientation.Vertical,
            Spacing = 0,
        };
        _repeater.ElementPrepared += OnElementPrepared;
        _repeater.ElementClearing += OnElementClearing;
        _repeater.ElementIndexChanged += OnElementIndexChanged;

        _scroller = new ScrollViewer
        {
            Content = _repeater,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsTabStop = false,
            Padding = new Thickness(0),
            VerticalScrollMode = ScrollMode.Enabled,
            ZoomMode = ZoomMode.Disabled,
        };

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(headerLine, 0);
        Grid.SetRow(_scroller, 1);
        layout.Children.Add(headerLine);
        layout.Children.Add(_scroller);

        Content = new Border
        {
            BorderThickness = new Thickness(1),
            BorderBrush = BwcBrushes.WindowText,
            Background = BwcBrushes.Window,
            Child = layout,
        };
        Padding = new Thickness(0);
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        IsTabStop = false;

        _rows.Add(new Row(_columns.Count, isNew: true, []));
    }

    /// <summary>Number of columns, 1 or 2.</summary>
    public int ColumnCount => _columns.Count;

    /// <summary>Number of real rows. The trailing empty row is not counted.</summary>
    public int RowCount => _rows.Count - 1;

    /// <summary>The cell texts of the real rows, as they are now (an edit in progress is included).</summary>
    public IReadOnlyList<IReadOnlyList<string>> Rows =>
        _rows.Take(_rows.Count - 1).Select(row => (IReadOnlyList<string>)row.Cells.ToArray()).ToArray();

    /// <summary>Raised when a row is added, removed, or a cell edit is committed.</summary>
    public event EventHandler? RowsChanged;

    /// <summary>The cell that takes focus: the one that had it last, or the first.</summary>
    FrameworkElement IClassicFocusHost.FocusTarget => TryGetCell(_currentRow, _currentColumn) is { } target ? target : this;

    /// <summary>The text box of a visible cell. Offscreen cells are created only after they are scrolled into view.</summary>
    public TextBox CellAt(int row, int column)
    {
        int r = Math.Clamp(row, 0, _rows.Count - 1);
        int c = Math.Clamp(column, 0, _columns.Count - 1);
        return TryGetCell(r, c) ?? throw new InvalidOperationException($"Grid cell {r},{c} is not currently realized.");
    }

    /// <summary>Moves a cell into the viewport, waits for virtualization to realize it, and focuses it.</summary>
    public async Task FocusCellAsync(int row, int column, FocusState state)
    {
        if (_rows.Count == 0)
        {
            _ = Focus(state);
            return;
        }

        int r = Math.Clamp(row, 0, _rows.Count - 1);
        int c = Math.Clamp(column, 0, _columns.Count - 1);
        RevealRow(r);
        for (int attempt = 0; attempt < 12; attempt++)
        {
            if (TryGetCell(r, c) is { } cell)
            {
                _ = cell.Focus(state);
                return;
            }

            await Task.Delay(16);
        }

        // A UI layout can be delayed while the dialog is opening. Leave the grid focused so a subsequent
        // keyboard action can still reach the row when it is realized.
        _ = Focus(state);
    }

    /// <summary>Replaces the rows. Missing texts are empty. The empty row stays last.</summary>
    public void SetRows(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        EndEdit(commit: false);
        var replacement = new List<Row>(rows.Count + 1);
        foreach (IReadOnlyList<string> row in rows)
        {
            replacement.Add(new Row(_columns.Count, isNew: false, row));
        }

        replacement.Add(new Row(_columns.Count, isNew: true, []));
        _rows.ReplaceAll(replacement);
        _currentRow = 0;
        _currentColumn = 0;
    }

    /// <summary>Sets the automation id and name of the grid. The cells take ids from the grid id.</summary>
    internal void SetIdentity(string automationId, string name)
    {
        _id = automationId;
        AutomationProperties.SetAutomationId(this, automationId);
        AutomationProperties.SetName(this, name);
        RenumberRealized();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    private TextBox? TryGetCell(int row, int column)
    {
        try
        {
            return (_repeater.TryGetElement(row) as EditableRowElement)?.CellAt(column);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private TextBox CreateCell(EditableRowElement owner, int column)
    {
        var cell = new TextBox
        {
            Style = ClassicControlFactory.StyleOf(_styles, "BwcClassicBareTextBoxStyle"),
            FontFamily = new FontFamily(_font.Face),
            FontSize = _font.DipSize,
            IsSpellCheckEnabled = false,
            IsTextPredictionEnabled = false,
            TextWrapping = TextWrapping.NoWrap,
            IsTabStop = true,
            Tag = new CellAddress(owner, column),
        };
        ApplyVisual(cell, focused: false);
        Bwc.UI.Menu.TextEditMenu.Attach(cell);
        cell.PreviewKeyDown += OnCellKeyDown;
        cell.GotFocus += OnCellGotFocus;
        cell.LostFocus += OnCellLostFocus;
        cell.TextChanged += OnCellTextChanged;
        cell.DoubleTapped += OnCellDoubleTapped;
        return cell;
    }

    private void OnElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is EditableRowElement row && args.Index >= 0 && args.Index < _rows.Count)
        {
            row.Attach(this, args.Index, _rows[args.Index]);
        }
    }

    private void OnElementClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        if (args.Element is EditableRowElement row)
        {
            if (_editing is { } cell && ReferenceEquals(((CellAddress)cell.Tag).Owner, row))
            {
                EndEdit(commit: true);
            }

            row.Detach();
        }
    }

    private void OnElementIndexChanged(ItemsRepeater sender, ItemsRepeaterElementIndexChangedEventArgs args)
    {
        if (args.Element is EditableRowElement row)
        {
            row.SetIndex(args.NewIndex);
        }
    }

    private void OnCellGotFocus(object sender, RoutedEventArgs e)
    {
        var cell = (TextBox)sender;
        if (TryLocate(cell, out int row, out int column))
        {
            _currentRow = row;
            _currentColumn = column;
        }

        ApplyVisual(cell, focused: true);
        cell.StartBringIntoView();
    }

    private void OnCellLostFocus(object sender, RoutedEventArgs e)
    {
        var cell = (TextBox)sender;
        if (ReferenceEquals(_editing, cell))
        {
            EndEdit(commit: true);
        }

        ApplyVisual(cell, focused: false);
    }

    private void OnCellDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        var cell = (TextBox)sender;
        if (cell.IsReadOnly)
        {
            BeginEdit(cell, selectAll: true);
        }
    }

    /// <summary>The first character in the empty row makes it a real row and adds a new empty row.</summary>
    private void OnCellTextChanged(object sender, TextChangedEventArgs e)
    {
        var cell = (TextBox)sender;
        if (_suspend || !TryLocate(cell, out int index, out int column))
        {
            return;
        }

        Row row = _rows[index];
        row.Cells[column] = cell.Text ?? string.Empty;
        if (!row.IsNew || string.IsNullOrEmpty(cell.Text))
        {
            return;
        }

        row.IsNew = false;
        _editing = cell;
        _editOriginal = string.Empty;
        EditableRowElement element = ((CellAddress)cell.Tag).Owner;
        for (int i = 0; i < element.Cells.Length; i++)
        {
            TextBox other = element.Cells[i];
            other.IsReadOnly = !ReferenceEquals(other, cell);
            SetCellIdentity(element, index, i);
            ApplyVisual(other, focused: ReferenceEquals(other, cell) && other.FocusState != FocusState.Unfocused);
        }

        _rows.Add(new Row(_columns.Count, isNew: true, []));
        RowsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnCellKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var cell = (TextBox)sender;
        if (!TryLocate(cell, out int rowIndex, out int column))
        {
            return;
        }

        Row row = _rows[rowIndex];
        bool activeEdit = ReferenceEquals(_editing, cell);
        bool editing = activeEdit || row.IsNew; // The trailing row accepts text without an active edit.
        bool ctrlOrAlt = IsDown(VirtualKey.Control) || IsDown(VirtualKey.Menu);

        switch (e.Key)
        {
            case VirtualKey.Up when !ctrlOrAlt:
                e.Handled = true;
                MoveTo(rowIndex - 1, column);
                return;

            case VirtualKey.Down when !ctrlOrAlt:
                e.Handled = true;
                MoveTo(rowIndex + 1, column);
                return;

            case VirtualKey.Left when !ctrlOrAlt && (!editing || (cell.SelectionStart == 0 && cell.SelectionLength == 0)):
                if (column > 0)
                {
                    e.Handled = true;
                    MoveTo(rowIndex, column - 1);
                }

                return;

            case VirtualKey.Right when !ctrlOrAlt &&
                (!editing || (cell.SelectionStart == cell.Text.Length && cell.SelectionLength == 0)):
                if (column < _columns.Count - 1)
                {
                    e.Handled = true;
                    MoveTo(rowIndex, column + 1);
                }

                return;

            case VirtualKey.Delete when !editing:
                // A real row that is not being edited goes. In an edit and on the empty row Delete deletes a character.
                e.Handled = true;
                RemoveRow(rowIndex, column);
                return;

            case VirtualKey.F2:
                e.Handled = true;
                if (!editing)
                {
                    BeginEdit(cell, selectAll: true);
                }

                return;

            case VirtualKey.Enter when activeEdit:
                e.Handled = true;
                EndEdit(commit: true);
                if (column < _columns.Count - 1 && TryLocate(cell, out _, out _))
                {
                    MoveTo(rowIndex, column + 1);
                }

                return;

            case VirtualKey.Escape when activeEdit:
                // Consumed only when it ends an edit. Otherwise it reaches the dialog and cancels it.
                e.Handled = true;
                EndEdit(commit: false);
                return;
        }

        if (!editing && !ctrlOrAlt && IsPrintable(e.Key))
        {
            // The key that starts the edit is also the first character: the text is selected, so it replaces the old text.
            BeginEdit(cell, selectAll: true);
        }
    }

    private void BeginEdit(TextBox cell, bool selectAll)
    {
        if (ReferenceEquals(_editing, cell))
        {
            return;
        }

        EndEdit(commit: true);
        if (!TryLocate(cell, out _, out _))
        {
            return;
        }

        _editing = cell;
        _editOriginal = cell.Text ?? string.Empty;
        cell.IsReadOnly = false;
        ApplyVisual(cell, focused: true);
        if (selectAll)
        {
            cell.SelectAll();
        }
    }

    /// <summary>
    /// Ends the edit in progress. A commit keeps the text; a revert restores the text from before the edit. A real row with
    /// no text left in any cell is removed.
    /// </summary>
    private void EndEdit(bool commit)
    {
        TextBox? cell = _editing;
        if (cell is null)
        {
            return;
        }

        _editing = null;
        if (!commit)
        {
            _suspend = true;
            cell.Text = _editOriginal;
            if (TryLocate(cell, out int changedRow, out int changedColumn))
            {
                _rows[changedRow].Cells[changedColumn] = _editOriginal;
            }

            _suspend = false;
        }

        cell.IsReadOnly = true;
        ApplyVisual(cell, focused: cell.FocusState != FocusState.Unfocused);

        if (TryLocate(cell, out int index, out int column) && !_rows[index].IsNew && _rows[index].Cells.All(string.IsNullOrEmpty))
        {
            // The focus follows only when this cell still has it (a click elsewhere must not pull it back).
            RemoveRow(index, column, refocus: cell.FocusState != FocusState.Unfocused);
            return;
        }

        RowsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void MoveTo(int row, int column)
    {
        int before = _rows.Count;
        _lastRemoved = -1;
        EndEdit(commit: true);
        if (_rows.Count < before && _lastRemoved >= 0 && _lastRemoved < row)
        {
            // The edited row was removed (all cells empty), so the rows below it moved up by one.
            row--;
        }

        int r = Math.Clamp(row, 0, _rows.Count - 1);
        int c = Math.Clamp(column, 0, _columns.Count - 1);
        _ = FocusCellAsync(r, c, FocusState.Keyboard);
    }

    private void RemoveRow(int index, int column, bool refocus = true)
    {
        if (index < 0 || index >= _rows.Count - 1)
        {
            return;
        }

        if (_editing is { } editing && TryLocate(editing, out int editingRow, out _) && editingRow == index)
        {
            _editing = null;
        }

        _rows.RemoveAt(index);
        _lastRemoved = index;
        RowsChanged?.Invoke(this, EventArgs.Empty);

        // The focus goes to the same index: the next row, or the empty row when the last real row was removed.
        if (refocus)
        {
            _ = FocusCellAsync(index, column, FocusState.Keyboard);
        }
    }

    private bool TryLocate(TextBox cell, out int row, out int column)
    {
        if (cell.Tag is CellAddress address && address.Owner.Index >= 0 &&
            address.Owner.Index < _rows.Count && ReferenceEquals(address.Owner.OwnerGrid, this))
        {
            row = address.Owner.Index;
            column = address.Column;
            return true;
        }

        row = -1;
        column = -1;
        return false;
    }

    private void RevealRow(int index)
    {
        double top = index * _rowHeight;
        double bottom = top + _rowHeight;
        double offset = _scroller.VerticalOffset;
        double viewport = _scroller.ViewportHeight;
        if (viewport <= 0)
        {
            // On the first focus, ensure the layout has a viewport; the next dispatcher pass will realize row zero.
            return;
        }

        if (top < offset)
        {
            _scroller.ChangeView(null, top, null, disableAnimation: true);
        }
        else if (bottom > offset + viewport)
        {
            _scroller.ChangeView(null, bottom - viewport, null, disableAnimation: true);
        }
    }

    private void RenumberRealized()
    {
        for (int row = 0; row < _rows.Count; row++)
        {
            if (_repeater.TryGetElement(row) is EditableRowElement element)
            {
                element.SetIndex(row);
            }
        }
    }

    private void SetCellIdentity(EditableRowElement row, int rowIndex, int column)
    {
        TextBox cell = row.Cells[column];
        AutomationProperties.SetAutomationId(cell, $"{_id}.R{rowIndex}C{column}");
        AutomationProperties.SetName(cell, row.Model?.IsNew == true ? $"{_columns[column]}, new row" : $"{_columns[column]}, row {rowIndex + 1}");
    }

    /// <summary>A read-only cell with focus is drawn selected, like a list row. Other cells use the window colors.</summary>
    private static void ApplyVisual(TextBox cell, bool focused)
    {
        bool selected = focused && cell.IsReadOnly;
        cell.Background = selected ? BwcBrushes.Selection : BwcBrushes.Window;
        cell.Foreground = selected ? BwcBrushes.SelectionText : BwcBrushes.WindowText;
    }

    private static bool IsDown(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private static bool IsPrintable(VirtualKey key)
    {
        int code = (int)key;
        return key == VirtualKey.Space ||
            code is >= 0x30 and <= 0x39 ||
            code is >= 0x41 and <= 0x5A ||
            code is >= 0x60 and <= 0x6F ||
            code is >= 0xBA and <= 0xC0 ||
            code is >= 0xDB and <= 0xDF;
    }

    private sealed class RowCollection : ObservableCollection<Row>
    {
        internal void ReplaceAll(IReadOnlyList<Row> rows)
        {
            CheckReentrancy();
            Items.Clear();
            foreach (Row row in rows)
            {
                Items.Add(row);
            }

            OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }

    private sealed class Row
    {
        internal Row(int columns, bool isNew, IReadOnlyList<string> cells)
        {
            Cells = new string[columns];
            Array.Fill(Cells, string.Empty);
            for (int column = 0; column < columns && column < cells.Count; column++)
            {
                Cells[column] = cells[column] ?? string.Empty;
            }

            IsNew = isNew;
        }

        internal string[] Cells { get; }

        internal bool IsNew { get; set; }
    }

    private sealed record CellAddress(EditableRowElement Owner, int Column);

    private sealed class EditableRowElement : Grid
    {
        private readonly TextBox[] _cells;

        internal EditableRowElement(ClassicEditableGrid owner)
        {
            OwnerGrid = owner;
            Height = owner._rowHeight;
            _cells = new TextBox[owner._columns.Count];
            for (int column = 0; column < _cells.Length; column++)
            {
                ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                TextBox cell = owner.CreateCell(this, column);
                Microsoft.UI.Xaml.Controls.Grid.SetColumn(cell, column);
                Children.Add(cell);
                _cells[column] = cell;
            }
        }

        internal ClassicEditableGrid OwnerGrid { get; }

        internal Row? Model { get; private set; }

        internal int Index { get; private set; } = -1;

        internal TextBox[] Cells => _cells;

        internal void Attach(ClassicEditableGrid owner, int index, Row model)
        {
            Model = model;
            SetIndex(index);
            owner._suspend = true;
            for (int column = 0; column < _cells.Length; column++)
            {
                TextBox cell = _cells[column];
                if (!ReferenceEquals(owner._editing, cell))
                {
                    cell.Text = model.Cells[column];
                }

                cell.IsReadOnly = !model.IsNew && !ReferenceEquals(owner._editing, cell);
                ApplyVisual(cell, focused: cell.FocusState != FocusState.Unfocused);
                owner.SetCellIdentity(this, index, column);
            }

            owner._suspend = false;
        }

        internal void SetIndex(int index)
        {
            Index = index;
            for (int column = 0; column < _cells.Length; column++)
            {
                OwnerGrid.SetCellIdentity(this, index, column);
            }
        }

        internal TextBox CellAt(int column) => _cells[column];

        internal void Detach()
        {
            Model = null;
            Index = -1;
        }
    }

    private sealed class EditableRowFactory : IElementFactory
    {
        private readonly ClassicEditableGrid _owner;

        internal EditableRowFactory(ClassicEditableGrid owner) => _owner = owner;

        public UIElement GetElement(ElementFactoryGetArgs args) => new EditableRowElement(_owner);

        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
            if (args.Element is EditableRowElement row)
            {
                row.Detach();
            }
        }
    }
}
