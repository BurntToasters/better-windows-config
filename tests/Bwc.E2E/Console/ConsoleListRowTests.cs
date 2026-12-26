using System.Drawing;
using System.Globalization;
using System.Xml.Linq;
using Bwc.E2E.Accessibility;
using Bwc.E2E.Controls;
using Bwc.E2E.Gpedit;
using Bwc.E2E.Harness;
using Bwc.E2E.List;
using Bwc.E2E.Secpol;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.ConsoleFrame;

/// <summary>
/// The focus rectangle, the cell of a distant row, the selection events, the scroll position of a new list and the column
/// widths after a refresh. Failure modes: sections 21 to 25 of docs/failure-modes/console-list.md.
/// </summary>
[TestClass]
public sealed class ConsoleListRowTests
{
    private const ushort F5 = 0x74;
    private const int CategoryRows = 80;

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("Console")]
    [TestCategory("E2EOnly")]
    public void Console_List_FocusRectangleSpansTheRow()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var checks = new ShellChecks("focus-rectangle", "list");
        using ListRun run = ListRun.Open("focus-rectangle", 40);
        run.FocusList();
        run.Shell.Tap(ListKeys.Home);
        run.Shell.Tap(ListKeys.Down);

        // The columns have 650 DIP together. The window is first wider than them and then narrower.
        RecordFocusRectangle(run, checks, "narrow-columns", leftEnd: true, rightEnd: true);
        run.WriteArtifacts("console-list-focus-rectangle.png");

        run.Shell.PlaceWindow(20, 20, (int)Math.Round(560 * run.Scale), 700);
        Thread.Sleep(700);
        RecordFocusRectangle(run, checks, "wide-columns-left", leftEnd: true, rightEnd: false);
        for (int step = 0; step < 45; step++)
        {
            RawKeyboard.Tap(ListKeys.Right);
        }

        Thread.Sleep(500);
        RecordFocusRectangle(run, checks, "wide-columns-right", leftEnd: false, rightEnd: true);
        checks.AssertAllPassed();
    }

    [TestMethod]
    [TestCategory("Console")]
    [TestCategory("E2EOnly")]
    public void Console_List_GetItemOfADistantRowIsNull()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var checks = new ShellChecks("distant-cell", "list");
        using ListRun run = ListRun.Open("distant-cell", 3000);
        checks.Record("on-screen", CellAt(run, 0, 0) == ListRun.RowName(0, 3000), $"the cell of row 0 is '{CellAt(run, 0, 0)}'.");
        checks.Record("distant", CellAt(run, 2999, 0) == NoCell, $"the cell of row 2999, which is not on screen, is '{CellAt(run, 2999, 0)}'.");
        checks.Record("column-past-the-end", CellAt(run, 0, 3) == NoCell, $"the cell in a column that does not exist is '{CellAt(run, 0, 3)}'.");
        checks.AssertAllPassed();
    }

    [TestMethod]
    [TestCategory("Console")]
    [TestCategory("Accessibility")]
    [TestCategory("E2EOnly")]
    public void Console_List_SelectionEventsFollowTheKeyboard()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var checks = new ShellChecks("selection-events", "list");
        const int rows = 300;
        using ListRun run = ListRun.Open("selection-events", rows);
        run.FocusList();
        run.Shell.Tap(ListKeys.Home);
        AutomationElement list = run.Element ?? throw new InvalidOperationException("The console list is missing.");
        using var events = new SelectionEventRecorder(list);
        string Row(int index) => ListRun.RowName(index, rows) + ListRun.NameSuffix;
        void Expect(string id, params string[] expected)
        {
            string[] seen = events.Take(expected.Length);
            checks.Record(id, seen.SequenceEqual(expected, StringComparer.Ordinal), $"events [{string.Join(", ", seen.Take(8))}], expected [{string.Join(", ", expected)}].");
        }

        for (int step = 0; step < 3; step++)
        {
            run.Shell.Tap(ListKeys.Down);
        }

        Expect("down", "Selected:" + Row(1), "Selected:" + Row(2), "Selected:" + Row(3));
        run.Shell.Chord(RawKeyboard.Shift, ListKeys.Down);
        Expect("shift-down", "Added:" + Row(4));
        run.Shell.Chord(RawKeyboard.Shift, ListKeys.Down);
        Expect("shift-down-again", "Added:" + Row(5));
        run.Shell.Chord(RawKeyboard.Shift, ListKeys.Up);
        Expect("shift-up", "Removed:" + Row(5));

        // One row is left. The guidelines want the event of a single selection here, not one more removed row.
        run.Shell.Chord(RawKeyboard.Shift, ListKeys.Up);
        Expect("one-left", "Selected:" + Row(3));

        // The wheel takes the selected row out of view and back. Its element is filled again, and nothing was selected.
        Rectangle bounds = list.BoundingRectangle;
        Mouse.Position = new Point(bounds.Left + (bounds.Width / 2), bounds.Top + (bounds.Height / 2));
        Mouse.Scroll(-60);
        Thread.Sleep(600);
        string[] scrolledAway = [.. SelectionOf(list)];
        checks.Record("selection-off-screen", scrolledAway.SequenceEqual([Row(3)]), $"while the selected row is scrolled away the Selection pattern gives [{string.Join(", ", scrolledAway)}].");
        Mouse.Scroll(60);
        Thread.Sleep(600);
        Expect("scroll");

        // The target of End has no element before the key.
        run.Shell.Tap(ListKeys.End);
        Expect("end", "Selected:" + Row(rows - 1));
        run.Shell.Chord(RawKeyboard.Control, ListKeys.A);
        string[] all = events.Take(1);
        checks.Record(
            "select-all",
            all.Length == 1 && all[0].StartsWith(SelectionEventRecorder.Invalidated, StringComparison.Ordinal),
            $"{all.Length} events for Ctrl+A on {rows} rows: [{string.Join(", ", all.Take(5))}].");
        run.Shell.Tap(ListKeys.Home);
        Expect("home", "Selected:" + Row(0));
        checks.AssertAllPassed();
    }

    [TestMethod]
    [TestCategory("Gpedit")]
    [TestCategory("E2EOnly")]
    public void Gpedit_List_NewNodeStartsAtTheTop()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var checks = new GpeditChecks("list", "new-node-top");
        GpeditSandbox sandbox = GpeditSandbox.Create("gpedit-list-new-node");
        sandbox.SeedStandard();
        sandbox.UseTemplatesWithBadCases();
        AddCategories(sandbox, "First", "Second");
        using GpeditRun run = GpeditRun.Open("gpedit-list-new-node", sandbox);
        run.GoTo(GpeditRun.RootName, "Computer Configuration", "Administrative Templates", "BWC Oracle", CategoryName("First"));
        double Offset() => double.TryParse(
            BlindOffset(run.Shell.HelpTextOf(GpeditRun.ListId)),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out double value)
            ? value
            : double.NaN;

        run.ListElement?.Focus();
        run.Shell.Tap(ListKeys.End);
        bool scrolled = ShellRun.WaitUntil(() => Offset() > 100, TimeSpan.FromSeconds(5));
        double before = Offset();
        checks.Record("scrolled", scrolled, $"End scrolled the list of the first node to {before:0.#} DIP.");

        // The nodes are siblings, so the second one is reached without the short list of their parent in between.
        ControlTestSupport.FindRowByName(run.Shell.Session, ShellRun.TreeControlId, ControlType.TreeItem, CategoryName("Second"))
            ?.Patterns.SelectionItem.Pattern.Select();
        bool opened = ShellRun.WaitUntil(() => run.NodePath().LastOrDefault() == CategoryName("Second") && run.Int("Rows") == CategoryRows, TimeSpan.FromSeconds(8));
        Thread.Sleep(500);
        Rectangle? first = run.Rect("ConsoleListRow_0");
        Rectangle? header = run.Rect("ConsoleListHeader_setting");
        checks.Record(
            "top",
            opened && Offset() == 0 && first is not null && header is not null && Math.Abs(first.Value.Top - header.Value.Bottom) <= 3,
            $"the second node opened={opened} at {Offset():0.#} DIP; its first row is at {first?.Top.ToString(CultureInfo.InvariantCulture) ?? "no place"}, the header ends at {header?.Bottom.ToString(CultureInfo.InvariantCulture) ?? "no place"}.");
        run.WriteArtifacts("gpedit-list-new-node.png");

        // A refresh of the node that is shown keeps the place. No row is selected, so nothing else could bring it back.
        Rectangle area = run.Rect(GpeditRun.ListId) ?? Rectangle.Empty;
        Mouse.Position = new Point(area.Left + (area.Width / 2), area.Top + (area.Height / 2));
        Mouse.Scroll(-5);
        _ = ShellRun.WaitUntil(() => Offset() > 50, TimeSpan.FromSeconds(5));
        Thread.Sleep(500);
        before = Offset();
        int refreshes = run.Int("Refreshes");
        run.Shell.Tap(F5);
        bool refreshed = ShellRun.WaitUntil(() => run.Int("Refreshes") == refreshes + 1, TimeSpan.FromSeconds(30));
        Thread.Sleep(500);
        checks.Record(
            "refresh-keeps-place",
            refreshed && before > 50 && Math.Abs(Offset() - before) <= 1,
            $"F5 ran={refreshed}; the list was at {before:0.#} DIP and is at {Offset():0.#} DIP.");
        checks.AssertAllPassed();
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void Secpol_List_ColumnWidthsSurviveARefresh()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var checks = new ShellChecks("secpol-widths", "list");
        using SecpolRun run = SecpolRun.Open();
        bool opened = run.OpenPasswordPolicy() && run.WaitForRowsContaining("Enforce password history", TimeSpan.FromSeconds(8));
        checks.Record("open", opened, $"Password Policy is open={opened}.");
        Rectangle Header() => run.Session.Find("ConsoleListHeader_policy")?.BoundingRectangle ?? Rectangle.Empty;
        AutomationElement? divider = run.Session.Find("ConsoleListDivider_policy");
        int before = Header().Width;
        if (divider is not null)
        {
            Rectangle grip = divider.BoundingRectangle;
            _ = ControlTestSupport.EnsureForeground(run.Session);
            ShellRun.DragStart(new Point(grip.Left + (grip.Width / 2), grip.Top + (grip.Height / 2)), 90);
            ShellRun.DragEnd();
        }

        int dragged = Header().Width;
        checks.Record("drag", Math.Abs(dragged - before - 90) <= 3, $"the first column was dragged from {before} to {dragged} px.");
        AutomationElement? refresh = run.Session.Find("ConsoleToolbar_Refresh");
        refresh?.Patterns.Invoke.Pattern.Invoke();
        Thread.Sleep(1500);
        bool loaded = run.WaitForRowsContaining("Enforce password history", TimeSpan.FromSeconds(8));
        checks.Record("refresh-keeps-width", refresh is not null && loaded && Math.Abs(Header().Width - dragged) <= 1, $"after Refresh (rows loaded={loaded}) the column is {Header().Width} px wide, set to {dragged} px.");
        checks.AssertAllPassed();
    }

    private const string NoCell = "(none)";

    /// <summary>The name of the cell the Grid pattern gives, or a marker when it gives none.</summary>
    private static string CellAt(ListRun run, int row, int column)
    {
        try
        {
            AutomationElement? cell = run.Element?.Patterns.Grid.Pattern.GetItem(row, column);
            return cell is null ? NoCell : cell.Name;
        }
        catch (Exception ex) when (ex is ArgumentException or NullReferenceException or System.Runtime.InteropServices.COMException)
        {
            return NoCell;
        }
    }

    private static IEnumerable<string> SelectionOf(AutomationElement list) =>
        (list.Patterns.Selection.PatternOrDefault?.Selection.ValueOrDefault ?? []).Select(ShellRun.SafeName);

    private static string CategoryName(string name) => "Aaa " + name + " long node";

    private static string BlindOffset(string help)
    {
        const string marker = ";Offset=";
        int at = help.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0)
        {
            return string.Empty;
        }

        string pair = help[(at + marker.Length)..];
        int end = pair.IndexOf(';', StringComparison.Ordinal);
        string[] offsets = (end < 0 ? pair : pair[..end]).Split(',');
        return offsets.Length == 2 ? offsets[1] : string.Empty;
    }

    /// <summary>Adds categories below BWC Oracle, each with more policies than the list can show.</summary>
    private static void AddCategories(GpeditSandbox sandbox, params string[] names)
    {
        string path = Path.Combine(sandbox.TemplateRoot, "BwcOracle.admx");
        XDocument admx = XDocument.Load(path);
        XElement root = admx.Root ?? throw new InvalidDataException($"The template has no root element: {path}.");
        XNamespace ns = root.Name.Namespace;
        XElement categories = root.Element(ns + "categories") ?? throw new InvalidDataException("The template has no categories element.");
        XElement policies = root.Element(ns + "policies") ?? throw new InvalidDataException("The template has no policies element.");
        foreach (string name in names)
        {
            string category = "RowTests" + name;
            categories.Add(new XElement(
                ns + "category",
                new XAttribute("name", category),
                new XAttribute("displayName", CategoryName(name)),
                new XElement(ns + "parentCategory", new XAttribute("ref", "bwcbase:BwcOracle"))));
            for (int index = 0; index < CategoryRows; index++)
            {
                string policy = $"{category}Policy{index:D3}";
                policies.Add(new XElement(
                    ns + "policy",
                    new XAttribute("name", policy),
                    new XAttribute("class", "Machine"),
                    new XAttribute("displayName", $"{name} policy {index:D3}"),
                    new XAttribute("key", @"Software\Policies\BWC-Oracle"),
                    new XAttribute("valueName", policy),
                    new XElement(ns + "parentCategory", new XAttribute("ref", category))));
            }
        }

        admx.Save(path, SaveOptions.DisableFormatting);
    }

    /// <summary>
    /// Finds the dotted line below the top edge of the focused row in a picture: pixels that differ from both neighbors
    /// and equal the pixel after the next. No text reaches these lines, and the fill of the row has one color.
    /// </summary>
    private static void RecordFocusRectangle(ListRun run, ShellChecks checks, string id, bool leftEnd, bool rightEnd)
    {
        Rectangle row = run.ItemElement(run.Focus)?.BoundingRectangle ?? Rectangle.Empty;
        Rectangle list = run.ListRect() ?? Rectangle.Empty;
        Rectangle visible = Rectangle.Intersect(row, list);
        int first = int.MaxValue;
        int last = int.MinValue;
        int dots = 0;
        bool found = ShellRun.WaitUntil(
            () =>
            {
                using Bitmap? picture = run.Shell.CaptureClient(out Point origin);
                if (picture is null || visible.Width < 50)
                {
                    return false;
                }

                (first, last, dots) = Dots(picture, new Rectangle(visible.X - origin.X, visible.Y - origin.Y, visible.Width, visible.Height));
                return (!leftEnd || first <= 4) && (!rightEnd || last >= visible.Width - 5) && dots >= visible.Width * 8 / 10;
            },
            TimeSpan.FromSeconds(4));
        checks.Record(
            id,
            found,
            $"the dotted line runs from {first} to {last} of {visible.Width} px of the row in view, {dots} px are part of the pattern (row {row.Left} to {row.Right}, list {list.Left} to {list.Right}).");
    }

    private static (int First, int Last, int Dots) Dots(Bitmap picture, Rectangle row)
    {
        (int First, int Last, int Dots) best = (int.MaxValue, int.MinValue, 0);
        for (int y = Math.Max(0, row.Top); y <= Math.Min(picture.Height - 1, row.Top + 3); y++)
        {
            int first = int.MaxValue;
            int last = int.MinValue;
            int dots = 0;
            int right = Math.Min(picture.Width, row.Right);
            for (int x = Math.Max(1, row.Left + 1); x < right - 2; x++)
            {
                if (Distance(picture.GetPixel(x, y), picture.GetPixel(x + 1, y)) > 90 &&
                    Distance(picture.GetPixel(x, y), picture.GetPixel(x - 1, y)) > 90 &&
                    Distance(picture.GetPixel(x, y), picture.GetPixel(x + 2, y)) < 30)
                {
                    dots++;
                    first = Math.Min(first, x - row.Left);
                    last = Math.Max(last, x - row.Left);
                }
            }

            if (dots > best.Dots)
            {
                best = (first, last, dots);
            }
        }

        return best;
    }

    private static int Distance(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
}
