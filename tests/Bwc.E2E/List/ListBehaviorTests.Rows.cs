using System.Drawing;
using System.Drawing.Text;
using System.Globalization;
using Bwc.E2E.Accessibility;
using Bwc.E2E.AppServices;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.List;

/// <summary>
/// The place of a row, the rename box, the widths the user sets, Alt with an arrow key, and the selection events.
/// Failure modes: sections 13 to 18 of docs/failure-modes/list.md and docs/failure-modes/accessibility.md 2.3.
/// </summary>
public sealed partial class ListBehaviorTests
{
    private const string ManyKey = "Many";
    private const int ManyCount = 300;
    private const int LongMove = 120;
    private const string RenameBoxId = "ListRenameBox";
    private const string DataHeader = "HeaderData";
    private const double ListRowDip = 18;
    private const ushort Left = 0x25;
    private const ushort Right = 0x27;

    // A value name can hold a line break. The rename box is a single line and shows only the part before it.
    private const string BreakName = "Zeta\r\nEnd";
    private const string BreakNameCut = "Zeta";
    private static readonly Dictionary<string, string> NoVariables = [];

    /// <summary>
    /// A text scale of 1.5 gives a row of 27 DIP, which is 40.5 pixels at 150 percent. At 100 percent a row has 27 whole
    /// pixels, so there the test cannot fail.
    /// </summary>
    [TestMethod]
    [TestCategory("Controls")]
    [TestCategory("Mutating")]
    [TestCategory("E2EOnly")]
    public void List_SelectedRowStaysInViewWhenRowsHaveNoWholePixels()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int start = E2EResults.CheckCount;
        const double textScale = 1.5;
        WithSession(
            ManyKey,
            null,
            "list-row-place",
            SeedMany,
            new Dictionary<string, string> { ["BWC_E2E_TEXT_SCALE"] = textScale.ToString(CultureInfo.InvariantCulture) },
            (session, _, _) =>
            {
                var place = new RowPlaceChecks(
                    session,
                    ControlTestSupport.ListControl,
                    ControlType.DataItem,
                    ControlTestSupport.ListRowPrefix,
                    ListRowDip * textScale,
                    "list.place",
                    NameHeader);
                ClickRow(session, 0);
                for (int step = 0; step < LongMove; step++)
                {
                    RawKeyboard.Tap(RawKeyboard.Down);
                }

                // Row 0 is the default value, and the seed adds the values One and Two after the numbered ones.
                place.RecordInView("down", ManyName(LongMove));
                ControlTestSupport.SendKeys(session, "END");
                place.RecordInView("end", "Two");
                ControlTestSupport.SendKeys(session, "PRIOR");
                place.RecordInView("page-up");
                ControlTestSupport.SendKeys(session, "HOME");
                place.RecordInView("home", "(Default)");
                ControlTestSupport.SendKeys(session, "NEXT");
                place.RecordInView("page-down");
                place.RecordPageLength("page-length", keepsOneRow: false);

                Thread.Sleep(1200);
                Keyboard.Type(ManyName(200));
                place.RecordInView("type-ahead", ManyName(200));
                ControlTestSupport.SendKeys(session, "F2");
                _ = WaitUntilTrue(() => session.Find(RenameBoxId) is not null);
                place.RecordRenameBox("rename-box", RenameBoxId);
                ControlTestSupport.SendKeys(session, "ESCAPE");
                _ = WaitUntilTrue(() => session.Find(RenameBoxId) is null);
                place.RecordKeyboardMenu("menu");
            });
        FailIfNeeded(start);
    }

    [TestMethod]
    [TestCategory("Controls")]
    [TestCategory("Mutating")]
    public void List_RenameBoxLeavesAnUnchangedNameAlone()
    {
        int start = E2EResults.CheckCount;
        WithSession(
            ChildKey,
            null,
            "list-rename-unchanged",
            sandbox => sandbox.SetString(ChildKey, BreakName, "kept"),
            NoVariables,
            (session, config, sandbox) =>
            {
                if (!SelectForRename(session, sandbox, BreakName, "list.unchanged"))
                {
                    return;
                }

                bool open = OpenRename(session);
                ControlTestSupport.SendKeys(session, "RETURN");
                RecordUntouched(session, sandbox, "list.unchanged.enter", open);
                Record(
                    "list.unchanged.enter-focus",
                    ControlTestSupport.HasKeyboardFocus(session.Find(ControlTestSupport.ListControl)),
                    "Enter gives the keyboard focus back to the list.");

                open = OpenRename(session);
                ControlTestSupport.FindRowByName(session, ControlTestSupport.ListControl, ControlType.DataItem, "One")?.Click();
                RecordUntouched(session, sandbox, "list.unchanged.click-elsewhere", open);

                // The next real change must still reach the registry.
                if (!SelectForRename(session, sandbox, BreakName, "list.unchanged.again"))
                {
                    return;
                }

                _ = OpenRename(session);
                Keyboard.Type("ZetaChanged");
                ControlTestSupport.SendKeys(session, "RETURN");
                bool changed = ControlTestSupport.WaitUntil(
                    () => sandbox.ReadString(ChildKey, "ZetaChanged") == "kept" && sandbox.ReadString(ChildKey, BreakName) is null,
                    TimeSpan.FromSeconds(10));
                Record("list.unchanged.real-change", changed, $"A typed name still renames the value={changed}.");
            });
        FailIfNeeded(start);
    }

    [TestMethod]
    [TestCategory("Controls")]
    [TestCategory("Mutating")]
    public void List_RenameBoxStaysOpenWhileItsMenuIsOpen()
    {
        int start = E2EResults.CheckCount;
        WithSession(ChildKey, null, "list-rename-menu", _ => { }, NoVariables, (session, config, sandbox) =>
        {
            if (!SelectForRename(session, sandbox, "One", "list.rename-menu") || !OpenRename(session))
            {
                Record("list.rename-menu.open", false, "The rename box did not open.");
                return;
            }

            Keyboard.Type("Half");
            RenameBoxMenu.Check(
                session,
                RenameBoxId,
                "list.rename-menu",
                () => sandbox.ReadString(ChildKey, "One") == "1" && sandbox.ReadString(ChildKey, "Half") is null,
                "MenuDone",
                () => sandbox.ReadString(ChildKey, "MenuDone") == "1" && sandbox.ReadString(ChildKey, "One") is null);
        });
        FailIfNeeded(start);
    }

    /// <summary>
    /// The Data column fills the list until a width is set. The second start reads the settings of the first one, which
    /// hold no width of the user, and the third start reads the widths the user set.
    /// </summary>
    [TestMethod]
    [TestCategory("Controls")]
    [TestCategory("Mutating")]
    public void List_ColumnWidthsStayAfterTheUserSetOne()
    {
        int start = E2EResults.CheckCount;
        var artifact = new Artifact("list-column-widths");
        double name = 0;
        double data = 0;
        void Run(string step, Action<AppSession, double> body) =>
            WithSession(ChildKey, null, "list-widths", _ => { }, NoVariables, (session, _, _) =>
            {
                body(session, ControlTestSupport.WindowDpi(session) / 96.0);
                artifact.Set(step, ListHelpText(session));
            });

        Run("first", (session, scale) =>
        {
            ResizeWindow(session, 760, scale);
            RecordFills(session, "list.widths.first-narrow");
            ResizeWindow(session, 960, scale);
            RecordFills(session, "list.widths.first-wide");
        });

        Run("second", (session, scale) =>
        {
            ResizeWindow(session, 820, scale);
            RecordFills(session, "list.widths.second-narrow");
            ResizeWindow(session, 960, scale);
            RecordFills(session, "list.widths.second-wide");

            // A narrower Name column leaves room, so the whole Data column stays in view and can be measured.
            double before = NameColumnWidth(session);
            DragDivider(session, -30 * scale);
            name = WaitForWidth(session, before - (30 * scale) - 2, before - (30 * scale) + 2);
            data = HeaderBounds(session, DataHeader).Width;
            Record("list.widths.drag", Math.Abs(before - name - (30 * scale)) <= 2, $"Name dragged from {before:0} to {name:0} px; Data is {data:0} px.");
            ResizeWindow(session, 1060, scale);
            RecordKept(session, "list.widths.second-after-drag", name, data);
        });

        Run("third", (session, scale) =>
        {
            RecordKept(session, "list.widths.third-start", name, data);
            ResizeWindow(session, 1120, scale);
            RecordKept(session, "list.widths.third-wide", name, data);
            SaveCapture(session, artifact, "column-widths-kept");
        });

        artifact.Write(GuiGate.Config);
        FailIfNeeded(start);
    }

    [TestMethod]
    [TestCategory("Controls")]
    [TestCategory("Mutating")]
    public void List_AltWithAnArrowKeyChangesNothing()
    {
        int start = E2EResults.CheckCount;
        WithSession(null, null, (session, config) =>
        {
            ClickRow(session, 3);
            string before = SelectedRowName(session);
            foreach ((string label, ushort key) in new[] { ("down", RawKeyboard.Down), ("left", Left), ("right", Right) })
            {
                _ = ControlTestSupport.EnsureForeground(session);
                RawKeyboard.WithHeld(RawKeyboard.Alt, () => RawKeyboard.Tap(key));
                Thread.Sleep(500);
                string after = SelectedRowName(session);
                Record(
                    "list.alt-arrow." + label,
                    before.Length > 0 && after == before && SelectedCount(session) == 1,
                    $"After Alt with the arrow '{after}' is selected; before it was '{before}'.");
            }
        });
        FailIfNeeded(start);
    }

    [TestMethod]
    [TestCategory("Accessibility")]
    [TestCategory("Mutating")]
    public void List_SelectionEventsFollowTheKeyboard()
    {
        int start = E2EResults.CheckCount;
        WithSession(ManyKey, null, "list-selection-events", SeedMany, NoVariables, (session, _, _) =>
        {
            ClickRow(session, 0);
            AutomationElement list = session.Find(ControlTestSupport.ListControl)
                ?? throw new InvalidOperationException("ListControl is missing.");
            using var events = new SelectionEventRecorder(list);
            for (int step = 0; step < 3; step++)
            {
                RawKeyboard.Tap(RawKeyboard.Down);
                Thread.Sleep(150);
            }

            RecordEvents("list.events.down", events.Take(3), "Selected:" + ManyName(1), "Selected:" + ManyName(2), "Selected:" + ManyName(3));

            RawKeyboard.WithHeld(RawKeyboard.Shift, () => RawKeyboard.Tap(RawKeyboard.Down));
            RecordEvents("list.events.shift-down", events.Take(1), "Added:" + ManyName(4));
            RawKeyboard.WithHeld(RawKeyboard.Shift, () => RawKeyboard.Tap(RawKeyboard.Down));
            RecordEvents("list.events.shift-down-again", events.Take(1), "Added:" + ManyName(5));
            RawKeyboard.WithHeld(RawKeyboard.Shift, () => RawKeyboard.Tap(0x26));
            RecordEvents("list.events.shift-up", events.Take(1), "Removed:" + ManyName(5));

            // One row is left. The guidelines want the event of a single selection here, not one more removed row.
            RawKeyboard.WithHeld(RawKeyboard.Shift, () => RawKeyboard.Tap(0x26));
            RecordEvents("list.events.one-left", events.Take(1), "Selected:" + ManyName(3));

            // The wheel takes the selected row out of view and back. Its element is filled again, and nothing was selected.
            Rectangle bounds = list.BoundingRectangle;
            Mouse.Position = new Point(bounds.Left + (bounds.Width / 2), bounds.Top + (bounds.Height / 2));
            Mouse.Scroll(-60);
            Thread.Sleep(600);
            Mouse.Scroll(60);
            Thread.Sleep(600);
            RecordEvents("list.events.scroll", events.Take(0));

            // The target of End has no element before the key.
            ControlTestSupport.SendKeys(session, "END");
            RecordEvents("list.events.end", events.Take(1), "Selected:Two");
            AutomationElement[] chosen = list.Patterns.Selection.PatternOrDefault?.Selection.ValueOrDefault ?? [];
            Record(
                "list.events.selection-pattern",
                chosen.Length == 1 && ControlTestSupport.SafeName(chosen[0]) == "Two",
                $"The Selection pattern of the list gives [{string.Join(", ", chosen.Select(ControlTestSupport.SafeName))}].");

            // One event for the list and not one for each of the rows.
            CtrlKey(session, RawKeyboard.A);
            string[] all = events.Take(1);
            Record(
                "list.events.select-all",
                all.Length == 1 && all[0].StartsWith(SelectionEventRecorder.Invalidated, StringComparison.Ordinal),
                $"{all.Length} events for Ctrl+A on {ManyCount} rows: [{string.Join(", ", all.Take(5))}].");
            ControlTestSupport.SendKeys(session, "HOME");
            RecordEvents("list.events.home", events.Take(1), "Selected:(Default)");
        });
        FailIfNeeded(start);
    }

    private static void SeedMany(SandboxRegistry sandbox) =>
        ControlTestSupport.SeedValues(sandbox, ManyKey, Enumerable.Range(1, ManyCount).Select(ManyName));

    private static string ManyName(int number) => ManyKey + number.ToString("D3", CultureInfo.InvariantCulture);

    private static bool SelectForRename(AppSession session, SandboxRegistry sandbox, string name, string checkId)
    {
        AutomationElement? row = null;
        _ = WaitUntilTrue(() => (row = ControlTestSupport.FindRowByName(session, ControlTestSupport.ListControl, ControlType.DataItem, name)) is not null);
        ControlTestSupport.Select(row);
        bool selected = WaitUntilTrue(() => SelectedRowName(session) == name);
        E2EGuards.RequireSandboxSelection(session, sandbox, checkId + ".guard");
        Record(checkId + ".select", selected, $"The value is in the list={row is not null} and selected={selected}.");
        return selected;
    }

    private static bool OpenRename(AppSession session)
    {
        ControlTestSupport.SendKeys(session, "F2");
        return WaitUntilTrue(() => session.Find(RenameBoxId) is not null);
    }

    private static void RecordUntouched(AppSession session, SandboxRegistry sandbox, string checkId, bool open)
    {
        bool closed = WaitUntilTrue(() => session.Find(RenameBoxId) is null);

        // The rename runs off the UI thread, so a wrong one needs a moment to arrive.
        Thread.Sleep(1200);
        bool kept = sandbox.ReadString(ChildKey, BreakName) == "kept";
        bool cut = sandbox.ReadString(ChildKey, BreakNameCut) is not null;
        Record(
            checkId,
            open && closed && kept && !cut && session.IsEnabled,
            $"Box opened={open} and closed={closed}; the value kept its name={kept}; a value with the cut off name exists={cut}; no message box={session.IsEnabled}.");
    }

    private static void ResizeWindow(AppSession session, int widthDip, double scale)
    {
        AppServicesSupport.MoveAndResize(session.MainHwnd, 60, 60, (int)Math.Round(widthDip * scale), (int)Math.Round(520 * scale));
        Thread.Sleep(700);
    }

    /// <summary>The Data column ends where the list ends. Its title ends 4 DIP before the column does.</summary>
    private static void RecordFills(AppSession session, string checkId)
    {
        int inset = (int)Math.Round(4 * ControlTestSupport.WindowDpi(session) / 96.0);
        Rectangle list = session.Find(ControlTestSupport.ListControl)?.BoundingRectangle ?? Rectangle.Empty;
        Rectangle data = Rectangle.Empty;
        bool fills = WaitUntilTrue(() => Math.Abs((data = HeaderBounds(session, DataHeader)).Right + inset - list.Right) <= 2);
        Record(checkId, fills, $"The Data title is at {data.Left} to {data.Right}, {inset} px inside its column; the list ends at {list.Right}.");
    }

    private static void RecordKept(AppSession session, string checkId, double name, double data)
    {
        bool kept = WaitUntilTrue(() =>
            Math.Abs(NameColumnWidth(session) - name) <= 2 && Math.Abs(HeaderBounds(session, DataHeader).Width - data) <= 2);
        Record(
            checkId,
            kept,
            $"Name={NameColumnWidth(session):0} px (set to {name:0}), Data={HeaderBounds(session, DataHeader).Width} px (was {data:0}).");
    }

    private static void RecordEvents(string checkId, string[] seen, params string[] expected) =>
        Record(
            checkId,
            seen.SequenceEqual(expected, StringComparer.Ordinal),
            $"Events: [{string.Join(", ", seen)}]; expected [{string.Join(", ", expected)}].");

    /// <summary>
    /// The width of a text in the list font (Segoe UI, 12 DIP), measured outside the app. It is measured at 100 times the
    /// size, where the rounding of glyph widths does not matter.
    /// </summary>
    private static double MeasureTextDip(string text)
    {
        using var bitmap = new Bitmap(1, 1);
        using Graphics graphics = Graphics.FromImage(bitmap);
        graphics.TextRenderingHint = TextRenderingHint.AntiAlias;
        using var font = new Font("Segoe UI", 1200, FontStyle.Regular, GraphicsUnit.Pixel);
        return graphics.MeasureString(text, font, PointF.Empty, StringFormat.GenericTypographic).Width / 100.0;
    }
}
