using System.Collections;
using System.Globalization;
using System.Text;
using Bwc.Core;
using Bwc.UI.Theme;
using Bwc.UI.Tree;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace Bwc.UI.Hex;

/// <summary>
/// Virtualized hex editor. One row shows eight bytes as a four digit offset (more digits past 64 KiB),
/// eight two digit hex cells, and eight ASCII cells. Only rows near the viewport are created; the data is
/// stored once as a <see cref="ReadOnlyMemory{T}"/> and rows are addressed by index.
/// </summary>
public sealed partial class HexEditor : UserControl
{
    /// <summary>Bytes shown on one row. Classic Edit Binary Value shows eight, with offsets 0000, 0008, and so on.</summary>
    public const int BytesPerRow = 8;
    /// <summary>The fewest offset digits, as classic shows them (0000).</summary>
    public const int MinimumOffsetDigits = 4;

    /// <summary>
    /// The row height in DIPs: 16 at text scale 1.0, times the Windows text size, rounded once. XAML scales the glyphs
    /// itself, and the column widths are measured from them.
    /// </summary>
    public static double RowHeight => Math.Round(16 * BwcTextScale.Factor, MidpointRounding.AwayFromZero);

    /// <summary>The height the layout gives a row. Every step between a row number and an offset uses it.</summary>
    private double ArrangedRow() => ArrangedRowHeight.For(this, RowHeight);

    private const double FontSizeDip = 12;
    private const double ColumnGap = 8;
    private const double ByteGap = 2;
    private const int GridColumnCount = BytesPerRow + 2;

    private readonly ScrollViewer _scroll;
    private readonly ItemsRepeater _repeater;
    private readonly Border _appendCaret;
    private readonly HashSet<HexRowElement> _realized = new();
    private readonly FontFamily _fontFamily;
    private double _charWidth;
    private double _offsetWidth;
    private double _hexLeft;
    private double _byteStep;
    private double _asciiLeft;
    private double _contentWidth;
    private int _offsetDigits = MinimumOffsetDigits;

    private byte[] _bytes = Array.Empty<byte>();
    private int _length;
    private int _rowCount;
    private long _anchor = -1;
    private long _caret = -1;
    private long _selectionStart;
    private int _selectionLength;
    private int _nibble;
    private byte _halfByteOriginal;
    private bool _halfByteInserted;
    private bool _editAscii;
    private bool _insertMode;
    private bool _isReadOnly = true;
    private string? _clipboardIssue;
    private bool _textScaleSubscribed;
    private double _builtRowHeight;
    private int _announcedRow = -1;

    public HexEditor()
    {
        AutomationProperties.SetAutomationId(this, "HexEditor");
        AutomationProperties.SetName(this, BwcStrings.Get("HexEditorName"));
#if BWC_E2E
        // E2E-only: the debug state string is UIA help text that screen readers must not announce in ship.
        AutomationProperties.SetHelpText(this, "Length=0;SelectedOffset=-1;SelectedLength=0");
#endif
        IsTabStop = true;
        UseSystemFocusVisuals = true;

        _fontFamily = ResolveMonospaceFont();
        _ = MeasureCharacters();
        UpdateColumns();

        _repeater = new ItemsRepeater
        {
            ItemTemplate = new HexRowFactory(),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        _repeater.Layout = new StackLayout
        {
            Orientation = Orientation.Vertical,
            Spacing = 0,
        };
        _repeater.ElementPrepared += OnElementPrepared;
        _repeater.ElementClearing += OnElementClearing;

        // No byte is selected at the append position, so a line shows where the next byte goes.
        _appendCaret = new Border
        {
            Background = DenseTheme.Text,
            HorizontalAlignment = HorizontalAlignment.Left,
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed,
            Width = 1,
        };

        var content = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        content.Children.Add(_repeater);
        content.Children.Add(_appendCaret);

        _scroll = new ScrollViewer
        {
            Content = content,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Enabled,
            IsTabStop = false,
            Padding = new Thickness(0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Enabled,
            ZoomMode = ZoomMode.Disabled,
        };

        Content = _scroll;
        KeyDown += OnKeyDown;
        RightTapped += OnHexRightTapped;
        CharacterReceived += OnCharacterReceived;
        PointerMoved += OnDragMoved;
        PointerReleased += OnDragEnded;
        PointerCanceled += OnDragEnded;
        PointerCaptureLost += OnDragEnded;
        ActualThemeChanged += OnActualThemeChanged;
        Loaded += OnHexLoaded;
        Unloaded += OnHexUnloaded;
    }

    /// <summary>
    /// True while the snapshot is view only. The viewer keeps the default; the edit dialog sets
    /// false before the data is assigned.
    /// </summary>
    public bool IsReadOnly
    {
        get => _isReadOnly;
        set
        {
            if (_isReadOnly == value)
            {
                return;
            }

            _isReadOnly = value;
            UpdateAppendCaret();
            UpdateHelpText();
        }
    }

    /// <summary>Insert mode inserts typed bytes instead of replacing them. Toggled by Insert.</summary>
    public bool InsertMode
    {
        get => _insertMode;
        set
        {
            if (_insertMode == value)
            {
                return;
            }

            _insertMode = value;
            UpdateHelpText();
        }
    }

    /// <summary>Current edit mode name for a status line.</summary>
    public string Mode => _insertMode ? "Insert" : "Overwrite";

    /// <summary>A copy of the current bytes. The host writes these after the dialog accepts.</summary>
    public byte[] GetBytes() => _bytes.AsSpan(0, _length).ToArray();

    /// <summary>First selected byte offset, or -1 when nothing is selected.</summary>
    public long SelectedOffset => _selectionLength > 0 ? _selectionStart : -1;

    internal int RowCount => _rowCount;

    internal int SelectionStart => checked((int)_selectionStart);

    internal ReadOnlyMemory<byte> Data => _bytes.AsMemory(0, _length);

    internal FontFamily MonospaceFont => _fontFamily;

    internal double MonospaceFontSize => FontSizeDip;

    internal double CharWidth => _charWidth;

    internal double OffsetWidth => _offsetWidth;

    /// <summary>Hex digits in the offset column for the current length. Never fewer than four.</summary>
    internal int OffsetDigits => _offsetDigits;

    internal double HexLeft => _hexLeft;

    internal double ByteStep => _byteStep;

    internal double AsciiLeft => _asciiLeft;

    internal double ContentWidth => _contentWidth;

    internal int GridColumnCountValue => GridColumnCount;

    /// <summary>
    /// Replaces the displayed bytes and clears the selection. The edit mode and read-only state are
    /// preserved. The snapshot is copied so later edits never mutate the caller's array.
    /// </summary>
    public void SetData(ReadOnlyMemory<byte> data)
    {
        _bytes = data.ToArray();
        _length = _bytes.Length;
        _rowCount = (_length + BytesPerRow - 1) / BytesPerRow;
        _anchor = -1;
        _caret = -1;
        _selectionStart = 0;
        _selectionLength = 0;
        _nibble = 0;
        _announcedRow = -1;

        ResetRows();
        _clipboardIssue = null;
        UpdateHelpText();
    }

    internal bool IsByteSelected(long offset)
    {
        if (_selectionLength <= 0 || offset < _selectionStart)
        {
            return false;
        }

        return offset < _selectionStart + _selectionLength;
    }

    internal bool IsRowSelected(int index)
    {
        if (index < 0 || index >= _rowCount || _selectionLength <= 0)
        {
            return false;
        }

        long rowStart = (long)index * BytesPerRow;
        long rowEnd = rowStart + RowByteCount(index);
        long selectionEnd = _selectionStart + _selectionLength;
        return _selectionStart < rowEnd && selectionEnd > rowStart;
    }

    internal int RowByteCount(int index)
    {
        if (index < 0 || index >= _rowCount)
        {
            return 0;
        }

        int offset = index * BytesPerRow;
        return Math.Min(BytesPerRow, _length - offset);
    }

    internal void SelectRow(int index)
    {
        if (index < 0 || index >= _rowCount)
        {
            return;
        }

        long offset = (long)index * BytesPerRow;
        _anchor = offset;
        _caret = offset;
        _nibble = 0;
        SetSelection(offset, 1);
        RevealRow(index);
        AnnounceCaret();
        FocusEditor();
    }

    internal void ClearSelection()
    {
        _anchor = -1;
        _caret = -1;
        _nibble = 0;
        SetSelection(0, 0);
    }

    internal void HandleBytePressed(int index, int byteInRow, bool shift, bool ascii)
    {
        if (index < 0 || index >= _rowCount || byteInRow < 0)
        {
            return;
        }

        // Only the last row can be shorter than the click, and the place there is the one behind the last byte.
        _editAscii = ascii;
        MoveCaret(Math.Min(((long)index * BytesPerRow) + byteInRow, _length), shift);
        UpdateAppendCaret();
        FocusEditor();
    }

    internal void FocusEditor()
    {
        _ = Focus(FocusState.Programmatic);
    }

    internal void RevealRow(int index)
    {
        if (index < 0 || index >= _rowCount)
        {
            return;
        }

        double rowHeight = ArrangedRow();
        double top = index * rowHeight;
        double bottom = top + rowHeight;
        double offset = _scroll.VerticalOffset;
        double viewport = _scroll.ViewportHeight;
        if (viewport <= 0)
        {
            return;
        }

        if (top < offset)
        {
            _scroll.ChangeView(null, top, null, disableAnimation: true);
        }
        else if (bottom > offset + viewport)
        {
            _scroll.ChangeView(null, bottom - viewport, null, disableAnimation: true);
        }
    }

    internal int HitTestByte(double x)
    {
        if (x >= _hexLeft)
        {
            return ColumnAt(x, ascii: x >= _asciiLeft);
        }

        return x >= 0 && x < _contentWidth ? 0 : -1;
    }

    /// <summary>The byte of a row that is nearest to a place in the hex column or in the character column.</summary>
    private int ColumnAt(double x, bool ascii) => ascii
        ? Math.Clamp((int)((x - _asciiLeft) / _charWidth), 0, BytesPerRow - 1)
        : Math.Clamp((int)((x - _hexLeft) / _byteStep), 0, BytesPerRow - 1);

    protected override AutomationPeer OnCreateAutomationPeer() => new HexEditorAutomationPeer(this);

    private static FontFamily ResolveMonospaceFont()
    {
        var cascadia = new FontFamily("Cascadia Mono");
        var probe = new TextBlock
        {
            FontFamily = cascadia,
            FontSize = FontSizeDip,
            Text = "iiiiiiii",
            TextWrapping = TextWrapping.NoWrap,
        };

        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double narrow = probe.DesiredSize.Width;
        probe.Text = "WWWWWWWW";
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double wide = probe.DesiredSize.Width;

        // A missing family falls back to the proportional UI font. Measuring two scripts is a
        // cheap way to confirm the family really is monospace before using fixed column widths.
        return Math.Abs(narrow - wide) < 0.1 ? cascadia : new FontFamily("Consolas");
    }

    private Size MeasureText(string text)
    {
        var probe = new TextBlock
        {
            FontFamily = _fontFamily,
            FontSize = FontSizeDip,
            Text = text,
            TextWrapping = TextWrapping.NoWrap,
        };

        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return probe.DesiredSize;
    }

    /// <summary>
    /// Measures one character and returns true when its width changed. XAML text grows with the Windows text size, so
    /// the width is not a constant.
    /// </summary>
    private bool MeasureCharacters()
    {
        double width = MeasureText("00000000").Width / 8.0;
        if (width == _charWidth)
        {
            return false;
        }

        _charWidth = width;
        _byteStep = (width * 2) + ByteGap;
        return true;
    }

    private void OnElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is not HexRowElement row || args.Index < 0 || args.Index >= _rowCount)
        {
            return;
        }

        row.Attach(this, args.Index);
        _realized.Add(row);
    }

    private void OnElementClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        if (args.Element is HexRowElement row)
        {
            _realized.Remove(row);
            row.Detach();
        }
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool shift = IsDown(VirtualKey.Shift);
        bool control = IsDown(VirtualKey.Control);
        bool alt = IsDown(VirtualKey.Menu);

        switch (e.Key)
        {
            case VirtualKey.Left:
                MoveCaret((_caret < 0 ? 0 : _caret) - 1, shift);
                e.Handled = true;
                break;
            case VirtualKey.Right:
                MoveCaret((_caret < 0 ? -1 : _caret) + 1, shift);
                e.Handled = true;
                break;
            case VirtualKey.Up:
                MoveCaret((_caret < 0 ? 0 : _caret) - BytesPerRow, shift);
                e.Handled = true;
                break;
            case VirtualKey.Down:
                MoveCaret(OffsetBelowCaret(), shift);
                e.Handled = true;
                break;
            case VirtualKey.PageUp:
                MoveCaret((_caret < 0 ? 0 : _caret) - PageBytes(), shift);
                e.Handled = true;
                break;
            case VirtualKey.PageDown:
                MoveCaret((_caret < 0 ? 0 : _caret) + PageBytes(), shift);
                e.Handled = true;
                break;
            case VirtualKey.Home:
                MoveCaret(control ? 0 : RowStart(_caret), shift);
                e.Handled = true;
                break;
            case VirtualKey.End:
                MoveCaret(control ? LastCaretOffset : RowEnd(_caret), shift);
                e.Handled = true;
                break;
            case VirtualKey.Space when !_editAscii:
                MoveCaret((_caret < 0 ? 0 : _caret) + 1, shift);
                e.Handled = true;
                break;
            case VirtualKey.Application:
            case VirtualKey.F10 when shift:
                ShowEditMenuAtCaret();
                e.Handled = true;
                break;
            case VirtualKey.A when control:
                SelectAll();
                e.Handled = true;
                break;
            case VirtualKey.C when control:
                CopySelection();
                e.Handled = true;
                break;
            case VirtualKey.V when control && !_isReadOnly:
                PasteFromClipboard();
                e.Handled = true;
                break;
            case VirtualKey.Insert when !_isReadOnly && !shift && !control && !alt:
                InsertMode = !InsertMode;
                e.Handled = true;
                break;
            case VirtualKey.Delete when !_isReadOnly:
                DeleteSelectionOrCaret(backspace: false);
                e.Handled = true;
                break;
            case VirtualKey.Back when !_isReadOnly:
                DeleteSelectionOrCaret(backspace: true);
                e.Handled = true;
                break;
        }
    }

    private long RowStart(long offset)
    {
        if (_length == 0)
        {
            return 0;
        }

        long start = Math.Clamp(offset, 0, _length - 1);
        return start - (start % BytesPerRow);
    }

    /// <summary>
    /// The last place of the caret. In an editable value it is behind the last byte, where typing appends, as in classic.
    /// </summary>
    private long LastCaretOffset => _isReadOnly ? Math.Max(0, _length - 1) : _length;

    /// <summary>The last byte of a row, or the last place of the caret when no row follows.</summary>
    private long RowEnd(long offset)
    {
        long next = RowStart(offset) + BytesPerRow;
        return next < _length ? next - 1 : LastCaretOffset;
    }

    /// <summary>
    /// The same column one row down. A row that is too short gives the last place of the caret, and without a next row the
    /// caret stays.
    /// </summary>
    private long OffsetBelowCaret()
    {
        long caret = Math.Max(0, _caret);
        return caret / BytesPerRow < LastCaretOffset / BytesPerRow
            ? Math.Min(caret + BytesPerRow, LastCaretOffset)
            : caret;
    }

    private int PageBytes()
    {
        double viewport = _scroll.ViewportHeight;
        int rows = viewport > 0 ? Math.Max(1, (int)(viewport / ArrangedRow())) : 1;
        return rows * BytesPerRow;
    }

    private void MoveCaret(long target, bool extend)
    {
        if (_length == 0)
        {
            return;
        }

        _nibble = 0;
        long caret;
        if (extend && _anchor >= 0)
        {
            if (_anchor == _length && target >= _length)
            {
                return;
            }

            // A selection holds bytes only, so it never starts or ends behind the last byte.
            caret = Math.Clamp(target, 0, _length - 1);
            _anchor = Math.Min(_anchor, _length - 1);
            _caret = caret;
            long start = Math.Min(_anchor, caret);
            long end = Math.Max(_anchor, caret);
            SetSelection(start, checked((int)(end - start + 1)));
        }
        else
        {
            caret = Math.Clamp(target, 0, LastCaretOffset);
            PlaceCaret(checked((int)caret));
        }

        RevealRow(CaretRow);
        AnnounceCaret();
    }

    private void SelectAll()
    {
        if (_length == 0)
        {
            return;
        }

        _anchor = 0;
        _caret = _length - 1;
        _nibble = 0;
        SetSelection(0, _length);
        RevealRow(0);
        AnnounceCaret();
    }

    private void SetSelection(long start, int length)
    {
        if (length < 0)
        {
            length = 0;
        }

        if (start < 0)
        {
            start = 0;
            length = 0;
        }
        else if (start > _length)
        {
            start = _length;
            length = 0;
        }

        if (start + length > _length)
        {
            length = checked((int)(_length - start));
        }

        if (_selectionStart == start && _selectionLength == length)
        {
            return;
        }

        _selectionStart = start;
        _selectionLength = length;
        ApplySelectionToRealized();
        UpdateAppendCaret();
        UpdateHelpText();
    }

    /// <summary>The row of the caret. Behind a full last row there is no next row, so it is the last one.</summary>
    private int CaretRow => (int)(Math.Clamp(_caret, 0, Math.Max(0, _length - 1)) / BytesPerRow);

    /// <summary>Shows the line at the append position, and only there: a selected byte shows every other position.</summary>
    private void UpdateAppendCaret()
    {
        bool visible = !_isReadOnly && _selectionLength == 0 && (_length == 0 || _caret == _length);
        _appendCaret.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible)
        {
            return;
        }

        int row = Math.Max(0, _rowCount - 1);
        int column = _length - (row * BytesPerRow);
        double left = _editAscii ? _asciiLeft + (column * _charWidth) : _hexLeft + (column * _byteStep);
        double rowHeight = ArrangedRow();
        _appendCaret.Height = rowHeight;
        _appendCaret.Margin = new Thickness(left, row * rowHeight, 0, 0);
    }

    /// <summary>
    /// Tells a screen reader where the caret is and which byte is there. The focus stays on the editor while the caret
    /// moves, so nothing else would be read. Nothing happens when no client has asked for the peer of the editor.
    /// </summary>
    private void AnnounceCaret()
    {
        if (_selectionLength > 1)
        {
            Announce(() => $"{OffsetText(_selectionStart)}-{OffsetText(_selectionStart + _selectionLength - 1)}");
        }
        else
        {
            AnnounceByte(Math.Max(0, _caret));
        }

        int row = CaretRow;
        if (row == _announcedRow || !IsRowSelected(row) ||
            FrameworkElementAutomationPeer.FromElement(this) is null ||
            _realized.FirstOrDefault(element => element.Index == row) is not { } current)
        {
            return;
        }

        _announcedRow = row;
        FrameworkElementAutomationPeer.CreatePeerForElement(current)
            .RaiseAutomationEvent(AutomationEvents.SelectionItemPatternOnElementSelected);
    }

    /// <summary>The append position has no byte, so only its offset is read.</summary>
    private void AnnounceByte(long offset) => Announce(() => offset < _length
        ? $"{OffsetText(offset)}, {_bytes[offset].ToString("X2", CultureInfo.InvariantCulture)}"
        : OffsetText(offset));

    private void Announce(Func<string> text) =>
        FrameworkElementAutomationPeer.FromElement(this)?.RaiseNotificationEvent(
            AutomationNotificationKind.Other,
            AutomationNotificationProcessing.MostRecent,
            text(),
            "HexEditorCaret");

    private string OffsetText(long offset) =>
        offset.ToString("X" + _offsetDigits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private void ApplySelectionToRealized()
    {
        foreach (HexRowElement row in _realized)
        {
            row.ApplySelection();
        }
    }

    /// <summary>Copies the selected bytes as hex text. Returns false when the clipboard refused the copy.</summary>
    private bool CopySelection()
    {
        if (_selectionLength <= 0)
        {
            return false;
        }

        var builder = new StringBuilder(_selectionLength * 3);
        ReadOnlySpan<byte> bytes = _bytes.AsSpan(SelectionStart, _selectionLength);
        for (var index = 0; index < bytes.Length; index++)
        {
            if (index > 0)
            {
                builder.Append(' ');
            }

            builder.Append(bytes[index].ToString("X2", CultureInfo.InvariantCulture));
        }

        _clipboardIssue = null;
        bool copied = true;
        try
        {
            var package = new DataPackage();
            package.SetText(builder.ToString());
            Clipboard.SetContent(package);
        }
        catch (Exception)
        {
            // Another process can hold the clipboard open. The selection and viewer stay usable.
            _clipboardIssue = "unavailable";
            copied = false;
        }

        UpdateHelpText();
        return copied;
    }

    private void OnCharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (_isReadOnly || e.Handled || IsDown(VirtualKey.Control))
        {
            return;
        }

        char character = e.Character;
        if (character is '\0' or '\r' or '\n' or '\t')
        {
            return;
        }

        if (_editAscii)
        {
            if (character is >= (char)32 and <= (char)126)
            {
                ApplyAsciiByte((byte)character);
                e.Handled = true;
            }

            return;
        }

        int digit = HexDigit(character);
        if (digit >= 0)
        {
            ApplyHexDigit(digit);
            e.Handled = true;
        }
    }

    private static int HexDigit(char character) => character switch
    {
        >= '0' and <= '9' => character - '0',
        >= 'a' and <= 'f' => character - 'a' + 10,
        >= 'A' and <= 'F' => character - 'A' + 10,
        _ => -1,
    };

    /// <summary>
    /// The offset an edit writes to. An empty value has one position, the append position at offset 0.
    /// The caret may sit at the length, the append position after the last byte.
    /// </summary>
    private int CurrentEditOffset()
    {
        if (_length == 0)
        {
            return 0;
        }

        if (_selectionLength > 0)
        {
            return checked((int)_selectionStart);
        }

        return _caret >= 0 ? checked((int)Math.Min(_caret, _length)) : 0;
    }

    /// <summary>Moves the caret to an offset. The offset equal to the length is the append position.</summary>
    private void PlaceCaret(int offset)
    {
        _anchor = offset;
        _caret = offset;
        if (offset < _length)
        {
            SetSelection(offset, 1);
        }
        else
        {
            SetSelection(_length, 0);
        }
    }

    /// <summary>
    /// Applies one hex digit. The first digit of a byte replaces the high nibble and clears the
    /// low nibble; the second writes the low nibble and advances. In insert mode the high nibble
    /// inserts a zero byte first so the rest of the buffer shifts right.
    /// </summary>
    private void ApplyHexDigit(int digit)
    {
        int offset = CurrentEditOffset();
        if (offset < 0)
        {
            return;
        }

        // A byte that replaces a selection is inserted in its place, and so is one at the append position, in either mode.
        bool appending = RemoveSelectedRange() || offset == _length;
        bool inserted = false;
        if (appending)
        {
            InsertByteAt(offset, 0);
            inserted = true;
        }

        if (_selectionLength != 1 || _selectionStart != offset)
        {
            _anchor = offset;
            _caret = offset;
            SetSelection(offset, 1);
        }

        if (!appending && _insertMode && _nibble == 0)
        {
            InsertByteAt(offset, 0);
            inserted = true;
        }

        if (_nibble == 0)
        {
            _halfByteOriginal = _bytes[offset];
            _halfByteInserted = inserted;
            _bytes[offset] = (byte)(digit << 4);
            _nibble = 1;
            AfterEdit(offset, inserted);
            AnnounceByte(offset);
            return;
        }

        _bytes[offset] = (byte)((_bytes[offset] & 0xF0) | digit);
        _nibble = 0;
        int next = offset + 1;
        PlaceCaret(next);
        AfterEdit(Math.Min(next, _length - 1), inserted);
        AnnounceByte(offset);
    }

    private void ApplyAsciiByte(byte value)
    {
        int offset = CurrentEditOffset();
        if (offset < 0)
        {
            return;
        }

        bool appending = RemoveSelectedRange() || offset == _length;
        bool rowsChanged = false;
        if (appending)
        {
            InsertByteAt(offset, value);
            rowsChanged = true;
        }
        else
        {
            if (_selectionLength != 1 || _selectionStart != offset)
            {
                _anchor = offset;
                _caret = offset;
                SetSelection(offset, 1);
            }

            if (_insertMode)
            {
                InsertByteAt(offset, value);
                rowsChanged = true;
            }
            else
            {
                _bytes[offset] = value;
            }
        }

        _nibble = 0;
        int next = offset + 1;
        PlaceCaret(next);
        AfterEdit(Math.Min(next, _length - 1), rowsChanged);
        AnnounceByte(offset);
    }

    /// <summary>
    /// Takes the selected bytes out before typed or pasted bytes go in their place. One selected byte is the caret, not a
    /// selection. Returns false when nothing was selected.
    /// </summary>
    private bool RemoveSelectedRange()
    {
        if (_selectionLength <= 1)
        {
            return false;
        }

        int start = SelectionStart;
        RemoveRange(start, _selectionLength);
        _nibble = 0;
        _anchor = start;
        _caret = start;
        SetSelection(start, 0);
        return true;
    }

    private void DeleteSelectionOrCaret(bool backspace)
    {
        // A byte with only its high digit typed: Backspace drops that digit. A byte that the digit added goes away again,
        // any other byte gets the value from before the digit.
        if (backspace && _nibble == 1 && _selectionLength == 1)
        {
            int half = SelectionStart;
            _nibble = 0;
            if (_halfByteInserted)
            {
                RemoveRange(half, 1);
                PlaceCaret(half);
            }
            else
            {
                _bytes[half] = _halfByteOriginal;
            }

            AfterEdit(half, rowsChanged: _halfByteInserted);
            AnnounceCaret();
            return;
        }

        int start;
        int count;

        // A single selected byte is the caret position, so Backspace removes the byte before it.
        if (_selectionLength > 1 || (_selectionLength == 1 && !backspace))
        {
            start = SelectionStart;
            count = _selectionLength;
        }
        else if (backspace)
        {
            if (_caret <= 0)
            {
                return;
            }

            start = checked((int)_caret - 1);
            count = 1;
        }
        else
        {
            if (_caret < 0 || _caret >= _length)
            {
                return;
            }

            start = checked((int)_caret);
            count = 1;
        }

        RemoveRange(start, count);
        _nibble = 0;

        if (_length == 0)
        {
            _anchor = -1;
            _caret = -1;
            SetSelection(0, 0);
        }
        else if (start >= _length)
        {
            // The range ended at the end of the value, so the caret goes to the append position.
            PlaceCaret(_length);
        }
        else
        {
            PlaceCaret(start);
        }

        AfterEdit(_length == 0 ? 0 : SelectionStart, rowsChanged: true);
        AnnounceCaret();
    }

    private void InsertByteAt(int index, byte value)
    {
        int oldLength = _length;
        Array.Resize(ref _bytes, oldLength + 1);
        if (index < oldLength)
        {
            Array.Copy(_bytes, index, _bytes, index + 1, oldLength - index);
        }

        _bytes[index] = value;
        _length = oldLength + 1;
        _rowCount = (_length + BytesPerRow - 1) / BytesPerRow;
    }

    /// <summary>
    /// Inserts a block at one index with one resize and one shift. Inserting byte by byte copies the buffer per byte.
    /// </summary>
    private void InsertBytesAt(int index, byte[] values)
    {
        int oldLength = _length;
        int newLength = oldLength + values.Length;
        Array.Resize(ref _bytes, newLength);
        if (index < oldLength)
        {
            Array.Copy(_bytes, index, _bytes, index + values.Length, oldLength - index);
        }

        Array.Copy(values, 0, _bytes, index, values.Length);
        _length = newLength;
        _rowCount = (_length + BytesPerRow - 1) / BytesPerRow;
    }

    private void RemoveRange(int start, int count)
    {
        if (start < 0 || count <= 0 || start + count > _length)
        {
            return;
        }

        int tail = _length - (start + count);
        if (tail > 0)
        {
            Array.Copy(_bytes, start + count, _bytes, start, tail);
        }

        _length -= count;
        Array.Resize(ref _bytes, _length);
        _rowCount = (_length + BytesPerRow - 1) / BytesPerRow;
    }

    private void AfterEdit(int revealOffset, bool rowsChanged)
    {
        if (rowsChanged)
        {
            ResetRows();
        }
        else
        {
            RefreshRealizedRows();
        }

        UpdateHelpText();
        if (_length > 0)
        {
            RevealRow(checked((int)(Math.Clamp(revealOffset, 0, _length - 1) / BytesPerRow)));
        }
    }

    /// <summary>
    /// Sizes the columns for the offset digits the current length needs. The offset column is never
    /// narrower than the digits it shows, so an offset above FFFF is not clipped.
    /// </summary>
    private void UpdateColumns()
    {
        int largest = Math.Max(0, _length - 1);
        int digits = Math.Max(MinimumOffsetDigits, largest.ToString("X", CultureInfo.InvariantCulture).Length);
        _offsetDigits = digits;
        _offsetWidth = _charWidth * digits;
        _hexLeft = _offsetWidth + ColumnGap;
        _asciiLeft = _hexLeft + (BytesPerRow * _byteStep) + ColumnGap;
        _contentWidth = _asciiLeft + (BytesPerRow * _charWidth) + 2;
    }

    private void ResetRows()
    {
        UpdateColumns();
        _builtRowHeight = RowHeight;
        _repeater.ItemsSource = null;
        foreach (HexRowElement row in _realized)
        {
            row.Detach();
        }

        _realized.Clear();
        _repeater.ItemsSource = new RowIndexList(_rowCount);
        UpdateAppendCaret();
    }

    private void RefreshRealizedRows()
    {
        foreach (HexRowElement row in _realized)
        {
            row.Refresh();
        }
    }

    private void PasteFromClipboard() => PasteFromClipboardAsync().Forget("hex editor paste");

    private async Task PasteFromClipboardAsync()
    {
        if (_isReadOnly)
        {
            return;
        }

        string text;
        try
        {
            DataPackageView content = Clipboard.GetContent();
            if (!content.Contains(StandardDataFormats.Text))
            {
                _clipboardIssue = "no-text";
                UpdateHelpText();
                return;
            }

            text = await content.GetTextAsync();
        }
        catch (Exception)
        {
            _clipboardIssue = "unavailable";
            UpdateHelpText();
            return;
        }

        byte[] pasted = ParseHexText(text);
        if (pasted.Length == 0)
        {
            _clipboardIssue = "invalid";
            UpdateHelpText();
            return;
        }

        _clipboardIssue = null;
        ApplyPaste(pasted);
    }

    /// <summary>
    /// Accepts hex digits with optional spaces, tabs, line breaks, and commas. The digits must pair up: an odd count
    /// is refused, so no digit is dropped and no byte is invented.
    /// </summary>
    private static byte[] ParseHexText(string text)
    {
        var digits = new StringBuilder(text.Length);
        foreach (char character in text)
        {
            if (character is ' ' or '\t' or '\r' or '\n' or ',')
            {
                continue;
            }

            if (HexDigit(character) < 0)
            {
                return Array.Empty<byte>();
            }

            digits.Append(character);
        }

        if (digits.Length < 2 || digits.Length % 2 != 0)
        {
            return Array.Empty<byte>();
        }

        var result = new byte[digits.Length / 2];
        for (var index = 0; index < result.Length; index++)
        {
            result[index] = (byte)((HexDigit(digits[index * 2]) << 4) | HexDigit(digits[(index * 2) + 1]));
        }

        return result;
    }

    private void ApplyPaste(byte[] pasted)
    {
        int start = CurrentEditOffset();
        if (start < 0)
        {
            start = 0;
        }

        // The pasted bytes replace a selection in either mode. Without one, overwrite mode writes over the bytes from the
        // caret on, and insert mode replaces the byte of the caret.
        bool rowsChanged = RemoveSelectedRange();
        if (!rowsChanged && _insertMode && _selectionLength == 1)
        {
            RemoveRange(start, 1);
            rowsChanged = true;
        }

        if (rowsChanged || _insertMode || _length == 0)
        {
            InsertBytesAt(start, pasted);
            rowsChanged = true;
        }
        else
        {
            int needed = start + pasted.Length;
            if (needed > _length)
            {
                Array.Resize(ref _bytes, needed);
                _length = needed;
                _rowCount = (_length + BytesPerRow - 1) / BytesPerRow;
                rowsChanged = true;
            }

            Array.Copy(pasted, 0, _bytes, start, pasted.Length);
        }

        // The caret goes behind the pasted bytes. With the bytes selected, the next digit would replace them.
        _nibble = 0;
        int end = start + pasted.Length;
        PlaceCaret(end);
        AfterEdit(Math.Min(end, _length - 1), rowsChanged);
        AnnounceCaret();
    }

    // E2E-only: debug state as UIA help text. Conditional drops it from ship without leaving _clipboardIssue unread.
    [System.Diagnostics.Conditional("BWC_E2E")]
    private void UpdateHelpText()
    {
        string text =
            $"Length={_length};SelectedOffset={SelectedOffset};SelectedLength={_selectionLength};Mode={Mode};ReadOnly={_isReadOnly}";
        if (_clipboardIssue is not null)
        {
            text += ";Clipboard=" + _clipboardIssue;
        }

        AutomationProperties.SetHelpText(this, text);
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        _appendCaret.Background = DenseTheme.Text;
        ApplySelectionToRealized();
    }

    private void OnHexLoaded(object sender, RoutedEventArgs e)
    {
        if (!_textScaleSubscribed)
        {
            BwcTextScale.Changed += OnTextScaleChanged;
            _textScaleSubscribed = true;
        }

        // A change while the editor was out of the tree was not seen, so the rows are rebuilt once here.
        if (MeasureCharacters() || (_builtRowHeight > 0 && _builtRowHeight != RowHeight))
        {
            ResetRows();
        }
    }

    private void OnHexUnloaded(object sender, RoutedEventArgs e)
    {
        if (_textScaleSubscribed)
        {
            BwcTextScale.Changed -= OnTextScaleChanged;
            _textScaleSubscribed = false;
        }

        EndDrag();
    }

    /// <summary>
    /// Rows are measured with <see cref="RowHeight"/> and the character width, so a new text size needs new row elements.
    /// XAML gives its text the new size on its own schedule, so the width is measured again after the pending work.
    /// </summary>
    private void OnTextScaleChanged(object? sender, EventArgs e)
    {
        _ = MeasureCharacters();
        ResetRows();
        _ = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (MeasureCharacters())
            {
                ResetRows();
            }
        });
    }

    private static bool IsDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down)
        == CoreVirtualKeyStates.Down;

    private sealed class HexRowFactory : IElementFactory
    {
        public UIElement GetElement(ElementFactoryGetArgs args) => new HexRowElement();

        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
            if (args.Element is HexRowElement row)
            {
                row.Detach();
            }
        }
    }

    /// <summary>
    /// A row source that does not allocate one object per row. The item is the row index, which is
    /// all a realized row needs to slice the data.
    /// </summary>
    private sealed class RowIndexList : IReadOnlyList<int>
    {
        private readonly int _count;

        public RowIndexList(int count)
        {
            _count = count;
        }

        public int Count => _count;

        public int this[int index] => index >= 0 && index < _count
            ? index
            : throw new ArgumentOutOfRangeException(nameof(index));

        public IEnumerator<int> GetEnumerator()
        {
            for (var index = 0; index < _count; index++)
            {
                yield return index;
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
