using System.Drawing;
using System.Globalization;
using Bwc.E2E.ContextMenus;
using Bwc.E2E.Harness;
using Bwc.E2E.List;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace Bwc.E2E.Controls;

/// <summary>
/// Checks where the selected row of the tree or the value list is on the screen. A row that is realized can be out of
/// view, so the rectangles are compared. The controls compute the place of a row from its number, and a row does not
/// always have a whole number of pixels before layout, so the error grows with the row number. Failure modes: the 0.4.2
/// sections of docs/failure-modes/tree.md and docs/failure-modes/list.md.
/// </summary>
internal sealed class RowPlaceChecks
{
    private const ushort F10 = 0x79;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(4);

    private readonly AppSession _session;
    private readonly string _controlId;
    private readonly ControlType _rowType;
    private readonly string _rowPrefix;
    private readonly string _checkPrefix;
    private readonly string? _headerId;
    private readonly double _scale;
    private readonly int _fullHeight;

    internal RowPlaceChecks(
        AppSession session,
        string controlId,
        ControlType rowType,
        string rowPrefix,
        double rowDip,
        string checkPrefix,
        string? headerId = null)
    {
        _session = session;
        _controlId = controlId;
        _rowType = rowType;
        _rowPrefix = rowPrefix;
        _checkPrefix = checkPrefix;
        _headerId = headerId;
        _scale = ControlTestSupport.WindowDpi(session) / 96.0;
        _fullHeight = (int)Math.Floor(rowDip * _scale);
    }

    /// <summary>The whole selected row must be inside the area of the rows. A name is compared when the row is known.</summary>
    internal void RecordInView(string step, string? expectedName = null)
    {
        string seen = "no selected row exists";
        bool inView = ControlTestSupport.WaitUntil(
            () =>
            {
                AutomationElement? row = SelectedRow();
                if (row is null)
                {
                    seen = "no selected row exists";
                    return false;
                }

                Rectangle area = RowArea();
                Rectangle place = row.BoundingRectangle;
                string name = ControlTestSupport.SafeName(row);
                seen = $"'{name}' is at {place.Top} to {place.Bottom}, the rows at {area.Top} to {area.Bottom}, off screen={row.IsOffscreen}";
                return (expectedName is null || name == expectedName) &&
                    !row.IsOffscreen &&
                    place.Height >= _fullHeight &&
                    place.Top >= area.Top - 1 &&
                    place.Bottom <= area.Bottom + 1;
            },
            Timeout);
        Record(step, inView, $"Selected row in view={inView}: {seen}; expected name='{expectedName ?? "any"}'.");
    }

    /// <summary>
    /// One PageDown from the first row must not go past the rows that were in view, so no row is skipped unseen. The tree
    /// also keeps one row of the old page in view.
    /// </summary>
    internal void RecordPageLength(string step, bool keepsOneRow)
    {
        AutomationElement? row = SelectedRow();
        int height = BoundsOf(row).Height;
        int visible = height > 0 ? RowArea().Height / height : 0;
        string id = ControlTestSupport.SafeId(row);
        int moved = id.StartsWith(_rowPrefix, StringComparison.Ordinal) &&
            int.TryParse(id.AsSpan(_rowPrefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out int index)
            ? index
            : -1;
        Record(
            step,
            moved > 0 && moved <= (keepsOneRow ? visible - 1 : visible),
            $"PageDown from the first row went to row {moved}; {visible} whole rows fit, one row of the old page stays={keepsOneRow}.");
    }

    /// <summary>
    /// The open rename box covers the selected row. The box is a little taller than the row, so on the last row in view it
    /// scrolls the content when it opens. The two places are read one after the other, so they are read until they agree.
    /// </summary>
    internal void RecordRenameBox(string step, string boxId)
    {
        Rectangle box = Rectangle.Empty;
        Rectangle row = Rectangle.Empty;
        bool covers = ControlTestSupport.WaitUntil(
            () =>
            {
                box = BoundsOf(_session.Find(boxId));
                row = BoundsOf(SelectedRow());
                return !box.IsEmpty && !row.IsEmpty && Math.Abs(box.Top - row.Top) <= 2;
            },
            Timeout);
        Record(
            step,
            covers,
            $"Rename box top={box.Top}, row top={row.Top}, row height={row.Height} px (at most 2 px apart).");
    }

    /// <summary>
    /// Shift+F10 opens the menu at the middle of the selected row, and it goes down, or up when the screen ends. The first
    /// or the last entry is therefore next to the row.
    /// </summary>
    internal void RecordKeyboardMenu(string step)
    {
        using var menus = new ContextMenuDriver(_session);
        Rectangle row = BoundsOf(SelectedRow());
        _ = ControlTestSupport.EnsureForeground(_session);
        RawKeyboard.WithHeld(RawKeyboard.Shift, () => RawKeyboard.Tap(F10));
        MenuSnapshot? menu = menus.WaitForMenu(TimeSpan.FromSeconds(5));
        Rectangle[] entries = menu?.Entries.Select(entry => entry.Element.BoundingRectangle).Where(bounds => !bounds.IsEmpty).ToArray() ?? [];
        int margin = (int)Math.Round(10 * _scale);
        int top = entries.Length > 0 ? entries.Min(bounds => bounds.Top) : 0;
        int bottom = entries.Length > 0 ? entries.Max(bounds => bounds.Bottom) : 0;
        bool below = top >= row.Top && top <= row.Bottom + margin;
        bool above = bottom <= row.Bottom && bottom >= row.Top - margin;
        Record(
            step,
            entries.Length > 0 && !row.IsEmpty && (below || above),
            $"Menu entries are at {top} to {bottom}, the selected row at {row.Top} to {row.Bottom}, allowed gap {margin} px.");
        ControlTestSupport.SendKeys(_session, "ESCAPE");
        _ = menus.WaitForNoMenu();
    }

    private AutomationElement? SelectedRow() =>
        ControlTestSupport.Rows(_session, _controlId, _rowType).FirstOrDefault(ControlTestSupport.IsSelected);

    /// <summary>The control without its column header.</summary>
    private Rectangle RowArea()
    {
        Rectangle area = BoundsOf(_session.Find(_controlId));
        int top = _headerId is null ? area.Top : BoundsOf(_session.Find(_headerId)).Bottom;
        return Rectangle.FromLTRB(area.Left, top, area.Right, area.Bottom);
    }

    private static Rectangle BoundsOf(AutomationElement? element) => element?.BoundingRectangle ?? Rectangle.Empty;

    private void Record(string step, bool pass, string notes) => E2EResults.Record(_checkPrefix + "." + step, pass, notes);
}
