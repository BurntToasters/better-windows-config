using System.Drawing;
using System.Globalization;
using Bwc.E2E.Accessibility;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Bwc.E2E.List;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Tree;

/// <summary>
/// The place of a row, the rename box, an expand that is cancelled, Alt with an arrow key, and the selection events.
/// Failure modes: the 0.4.2 sections of docs/failure-modes/tree.md and docs/failure-modes/accessibility.md 1.5.
/// </summary>
public sealed partial class TreeBehaviorTests
{
    private const string ManyKey = "Many";
    private const int ManyCount = 300;
    private const int LongMove = 120;
    private const string RenameBoxId = "TreeRenameBox";
    private const double TreeRowDip = 17;
    private const ushort Left = 0x25;
    private const ushort Right = 0x27;

    // A registry key name can hold a line break. The rename box is a single line and shows only the part before it.
    private const string BreakKey = "Zeta\nEnd";
    private const string BreakKeyCut = "Zeta";

    /// <summary>
    /// A row that is realized can be out of view, so the rectangle of the selected row is compared with the tree after
    /// each long move. At 125, 150 and 175 percent a row does not have a whole number of pixels before layout.
    /// </summary>
    [TestMethod]
    [TestCategory("Controls")]
    [TestCategory("E2EOnly")]
    public void Tree_SelectedRowStaysInViewAtTheEndOfALongMove()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        RunScenario(
            "tree-row-place",
            (config, session, sandbox) =>
            {
                if (!OpenManyKey(session, config, sandbox, "tree.place"))
                {
                    return;
                }

                var place = new RowPlaceChecks(session, TreeControl, ControlType.TreeItem, ControlTestSupport.TreeRowPrefix, TreeRowDip, "tree.place");
                _ = ControlTestSupport.EnsureForeground(session);
                for (int step = 0; step < LongMove; step++)
                {
                    RawKeyboard.Tap(RawKeyboard.Down);
                }

                place.RecordInView("down", ManyName(LongMove));
                SaveCapture(session, "row-place-down");

                Key(session, "END");
                place.RecordInView("end");
                Key(session, "PRIOR");
                place.RecordInView("page-up");

                Key(session, "HOME");
                place.RecordInView("home", "Computer");
                Key(session, "NEXT");
                place.RecordInView("page-down");
                place.RecordPageLength("page-length", keepsOneRow: true);

                // The rename box and the keyboard menu belong on their row.
                TypeAhead(session, ManyName(200));
                place.RecordInView("type-ahead", ManyName(200));
                StartRename(session);
                place.RecordRenameBox("rename-box", RenameBoxId);
                SaveCapture(session, "row-place-rename");
                Key(session, "ESCAPE");
                _ = ControlTestSupport.WaitUntil(() => session.Find(RenameBoxId) is null, TimeSpan.FromSeconds(5));
                place.RecordKeyboardMenu("menu");
            },
            SeedMany);
    }

    [TestMethod]
    [TestCategory("Controls")]
    [TestCategory("Mutating")]
    [TestCategory("E2EOnly")]
    public void Tree_RenameBoxLeavesAnUnchangedNameAlone()
    {
        E2EGuards.RequireMutatingFlavor(GuiGate.Config);
        RunScenario(
            "tree-rename-unchanged",
            (config, session, sandbox) =>
            {
                NavigateTo(session, config, sandbox, null, "tree.unchanged.navigate");
                Key(session, "ADD");
                bool shown = WaitForRowPresent(session, BreakKey);
                TypeAhead(session, BreakKeyCut);
                bool selected = shown && WaitForSelected(session, BreakKey);
                E2EGuards.RequireSandboxSelection(session, sandbox, "tree.unchanged.guard");
                E2EResults.Record("tree.unchanged.select", selected, $"The key with a line break in its name is shown={shown} and selected={selected}.");
                if (!selected)
                {
                    return;
                }

                StartRename(session);
                bool open = session.Find(RenameBoxId) is not null;
                Key(session, "RETURN");
                RecordUntouched(session, sandbox, "tree.unchanged.enter", open);
                E2EResults.Record(
                    "tree.unchanged.enter-focus",
                    ControlTestSupport.IsTreeKeyboardFocused(session, BreakKey),
                    "Enter gives the keyboard focus back to the tree.");

                StartRename(session);
                open = session.Find(RenameBoxId) is not null;
                ClickRow(session, "Prefix-Beta", RunChildDepth);
                RecordUntouched(session, sandbox, "tree.unchanged.click-elsewhere", open);

                // The next real change must still reach the registry.
                TypeAhead(session, BreakKeyCut);
                _ = WaitForSelected(session, BreakKey);
                E2EGuards.RequireSandboxSelection(session, sandbox, "tree.unchanged.guard-change");
                StartRename(session);
                Type(session, "ZetaChanged");
                Key(session, "RETURN");
                bool changed = ControlTestSupport.WaitUntil(
                    () => sandbox.Exists("ZetaChanged") && !sandbox.Exists(BreakKey),
                    TimeSpan.FromSeconds(10));
                E2EResults.Record("tree.unchanged.real-change", changed, $"A typed name still renames the key={changed}.");
            },
            sandbox => CreateKey(sandbox, BreakKey));
    }

    [TestMethod]
    [TestCategory("Controls")]
    [TestCategory("Mutating")]
    [TestCategory("E2EOnly")]
    public void Tree_RenameBoxStaysOpenWhileItsMenuIsOpen()
    {
        E2EGuards.RequireMutatingFlavor(GuiGate.Config);
        RunScenario("tree-rename-menu", (config, session, sandbox) =>
        {
            NavigateTo(session, config, sandbox, null, "tree.rename-menu.navigate");
            Key(session, "ADD");
            _ = WaitForRowPresent(session, "RenameSource");
            TypeAhead(session, "RenameSource");
            bool selected = WaitForSelected(session, "RenameSource");
            E2EGuards.RequireSandboxSelection(session, sandbox, "tree.rename-menu.guard");
            if (!selected)
            {
                E2EResults.Record("tree.rename-menu.select", false, "RenameSource was not selected.");
                return;
            }

            StartRename(session);
            Type(session, "Half");
            RenameBoxMenu.Check(
                session,
                RenameBoxId,
                "tree.rename-menu",
                () => sandbox.Exists("RenameSource") && !sandbox.Exists("Half"),
                "MenuDone",
                () => sandbox.Exists("MenuDone") && !sandbox.Exists("RenameSource"));
        });
    }

    /// <summary>The address bar sets the roots again while a level is still loading, which cancels the load.</summary>
    [TestMethod]
    [TestCategory("Controls")]
    [TestCategory("E2EOnly")]
    public void Tree_ExpandCancelledByNavigationIsCollapsedAgain()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        RunScenario(
            "tree-expand-cancelled",
            (config, session, sandbox) =>
            {
                NavigateTo(session, config, sandbox, null, "tree.cancelled.navigate");
                Key(session, "ADD");
                _ = WaitForRowPresent(session, "Sibling");
                TypeAhead(session, "Sibling");
                bool selected = WaitForSelected(session, "Sibling");
                Key(session, "RIGHT");
                bool loading = WaitForState(session, "Sibling", "Expanded") && Row(session, "SibChild") is null;
                E2EResults.Record(
                    "tree.cancelled.loading",
                    selected && loading,
                    $"Sibling selected={selected}; it is marked expanded while its children load={loading}.");

                NavigateTo(session, config, sandbox, "Tree", "tree.cancelled.navigate-away");
                bool collapsed = WaitForState(session, "Sibling", "Collapsed");
                E2EResults.Record(
                    "tree.cancelled.collapsed",
                    collapsed && Row(session, "SibChild") is null,
                    $"After the navigation the state of Sibling is {ControlTestSupport.StateOf(Row(session, "Sibling"))}.");

                TypeAhead(session, "Sibling");
                _ = WaitForSelected(session, "Sibling");
                Key(session, "RIGHT");
                bool reopened = ControlTestSupport.WaitUntil(() => Row(session, "SibChild") is not null, TimeSpan.FromSeconds(20));
                E2EResults.Record("tree.cancelled.reopen", reopened, $"One Right opens the key again={reopened}.");
            },
            extraEnvironment: new Dictionary<string, string> { ["BWC_E2E_TREE_SLOW_LOAD_NAMES"] = "Sibling=8000" });
    }

    [TestMethod]
    [TestCategory("Controls")]
    [TestCategory("E2EOnly")]
    public void Tree_AltWithAnArrowKeyChangesNothing()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        RunScenario("tree-alt-arrow", (config, session, sandbox) =>
        {
            NavigateTo(session, config, sandbox, "Tree", "tree.alt-arrow.navigate");
            if (ControlTestSupport.StateOf(Row(session, "Tree")) != "Expanded")
            {
                Key(session, "RIGHT");
            }

            bool ready = WaitForRowPresent(session, "Level1") && WaitForSelected(session, "Tree");
            E2EResults.Record("tree.alt-arrow.ready", ready, $"Tree is selected and expanded={ready}.");
            RecordAltArrow(session, RawKeyboard.Down, "down", "Tree", "Expanded");
            RecordAltArrow(session, Left, "left", "Tree", "Expanded");
            RecordAltArrow(session, Right, "right", "Tree", "Expanded");

            Key(session, "LEFT");
            bool collapsed = WaitForState(session, "Tree", "Collapsed");
            E2EResults.Record("tree.alt-arrow.collapse", collapsed, $"Left without Alt still collapses the key={collapsed}.");
            RecordAltArrow(session, Left, "left-collapsed", "Tree", "Collapsed");
            RecordAltArrow(session, Right, "right-collapsed", "Tree", "Collapsed");
        });
    }

    [TestMethod]
    [TestCategory("Accessibility")]
    [TestCategory("E2EOnly")]
    public void Tree_SelectionEventsFollowTheSelection()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        RunScenario(
            "tree-selection-events",
            (config, session, sandbox) =>
            {
                if (!OpenManyKey(session, config, sandbox, "tree.events"))
                {
                    return;
                }

                AutomationElement tree = session.Find(TreeControl) ?? throw new InvalidOperationException("TreeControl is missing.");
                using var events = new SelectionEventRecorder(tree);
                _ = ControlTestSupport.EnsureForeground(session);
                for (int step = 0; step < 3; step++)
                {
                    RawKeyboard.Tap(RawKeyboard.Down);
                    Thread.Sleep(150);
                }

                RecordEvents("tree.events.down", events.Take(3), "Selected:" + ManyName(1), "Selected:" + ManyName(2), "Selected:" + ManyName(3));

                // The wheel takes the selected row out of view and back. Its element is filled again, and nothing was selected.
                Rectangle bounds = tree.BoundingRectangle;
                Mouse.Position = new Point(bounds.Left + (bounds.Width / 2), bounds.Top + (bounds.Height / 2));
                Mouse.Scroll(-60);
                Thread.Sleep(600);
                Mouse.Scroll(60);
                Thread.Sleep(600);
                RecordEvents("tree.events.scroll", events.Take(0));

                Key(session, "END");
                string last = WaitForLastRowSelected(session);
                RecordEvents("tree.events.end", events.Take(1), "Selected:" + last);
                Key(session, "HOME");
                RecordEvents("tree.events.home", events.Take(1), "Selected:Computer");
            },
            SeedMany);
    }

    private static void SeedMany(SandboxRegistry sandbox) =>
        ControlTestSupport.SeedKeys(sandbox, Enumerable.Range(1, ManyCount).Select(number => ManyKey + @"\" + ManyName(number)));

    private static string ManyName(int number) => ManyKey + number.ToString("D3", CultureInfo.InvariantCulture);

    /// <summary>Goes to the key with 300 children and opens it. The key stays selected.</summary>
    private static bool OpenManyKey(AppSession session, E2EConfig config, SandboxRegistry sandbox, string checkId)
    {
        NavigateTo(session, config, sandbox, ManyKey, checkId + ".navigate");
        if (ControlTestSupport.StateOf(Row(session, ManyKey)) != "Expanded")
        {
            int before = ControlTestSupport.RowCountFromHelpText(session, TreeControl);
            Key(session, "RIGHT");
            _ = ControlTestSupport.WaitUntil(
                () => ControlTestSupport.RowCountFromHelpText(session, TreeControl) >= before + ManyCount,
                ControlTestSupport.ExpandTimeout);
        }

        bool ready = WaitForRowPresent(session, ManyName(1)) && WaitForSelected(session, ManyKey);
        E2EResults.Record(checkId + ".open", ready, $"The key with {ManyCount} children is open and selected={ready}.");
        return ready;
    }

    private static void RecordUntouched(AppSession session, SandboxRegistry sandbox, string checkId, bool open)
    {
        bool closed = ControlTestSupport.WaitUntil(() => session.Find(RenameBoxId) is null, TimeSpan.FromSeconds(5));

        // The rename runs off the UI thread, so a wrong one needs a moment to arrive.
        Thread.Sleep(1200);
        bool kept = sandbox.Exists(BreakKey);
        bool cut = sandbox.Exists(BreakKeyCut);
        E2EResults.Record(
            checkId,
            open && closed && kept && !cut && session.IsEnabled,
            $"Box opened={open} and closed={closed}; the key kept its name={kept}; a key with the cut off name exists={cut}; no message box={session.IsEnabled}.");
    }

    private static void RecordAltArrow(AppSession session, ushort key, string label, string name, string state)
    {
        int rows = ControlTestSupport.RowCountFromHelpText(session, TreeControl);
        _ = ControlTestSupport.EnsureForeground(session);
        RawKeyboard.WithHeld(RawKeyboard.Alt, () => RawKeyboard.Tap(key));
        Thread.Sleep(500);
        string? selected = SelectedRowName(session);
        string stateNow = ControlTestSupport.StateOf(Row(session, name));
        int rowsNow = ControlTestSupport.RowCountFromHelpText(session, TreeControl);
        E2EResults.Record(
            "tree.alt-arrow." + label,
            selected == name && stateNow == state && rowsNow == rows,
            $"After Alt with the arrow '{selected}' is selected and {stateNow}, rows {rows} to {rowsNow}; expected '{name}' and {state}.");
    }

    private static string WaitForLastRowSelected(AppSession session)
    {
        string last = string.Empty;
        _ = ControlTestSupport.WaitUntil(
            () =>
            {
                string[] names = RowNames(session);
                last = names.Length > 0 ? names[^1] : string.Empty;
                return last.Length > 0 && SelectedRowName(session) == last && last != ManyName(3);
            },
            TimeSpan.FromSeconds(5));
        return last;
    }

    private static void RecordEvents(string checkId, string[] seen, params string[] expected) =>
        E2EResults.Record(
            checkId,
            seen.SequenceEqual(expected, StringComparer.Ordinal),
            $"Events: [{string.Join(", ", seen)}]; expected [{string.Join(", ", expected)}].");
}
