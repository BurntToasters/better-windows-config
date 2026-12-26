using System.Drawing;
using System.Runtime.InteropServices;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Favorites;
using Bwc.E2E.Harness;
using Bwc.E2E.List;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Menus;

/// <summary>
/// The end of menu mode, the size of a popup that is taller than the screen or whose items change, the button press during
/// Alt, and the edit menu of a rename box. The failure modes are in docs/failure-modes/menus.md ("0.4.2") and
/// docs/failure-modes/keyboard.md ("The edit menu ends the edit it belongs to").
/// </summary>
public sealed partial class MenuTests
{
    private const string TreeRenameBoxId = "TreeRenameBox";
    private const string SplitterElementId = "Splitter";
    private const string TreeElementId = "TreeControl";
    private const string ListElementId = "ListControl";
    private const int MenuFavoritesId = 517;
    private const int MenuFavoritesAddId = 1281;
    private const int MenuFavoritesRemoveId = 1280;
    private const int TallPopupFavorites = 60;

    private const ushort KeyEnter = 0x0D;
    private const ushort KeyEscape = 0x1B;
    private const ushort KeyUp = 0x26;
    private const ushort KeyDown = 0x28;
    private const ushort KeyV = 0x56;
    private const ushort KeyX = 0x58;

    // GUITHREADINFO.flags: the thread is in the menu loop of a Win32 menu.
    private const uint GuiInMenuMode = 0x4;

    [TestMethod]
    [TestCategory("Menus")]
    public void Menus_ModeEndsAfterCommandByArrowsAndEnter()
    {
        var config = GuiGate.Config;
        var checks = new Checks("menus.modeEnd.enter");
        using var session = OpenBwc(config, "menus-mode-enter");
        FocusTree(session, checks, "start");

        // View > Address Bar opens no window and does not move the focus, so the focus must be back in the tree.
        bool before = AddressBarVisible(session);
        OpenByKeyboard(session, checks, "view", KeyV, "View");
        bool reached = MoveToItem("Address Bar");
        checks.Record("item", reached, $"Down reached '{FocusedName()}'; expected Address Bar.");
        RawKeyboard.Tap(KeyEnter);
        bool toggled = WaitUntil(() => AddressBarVisible(session) != before, MenuTimeout);
        checks.Record("commandRan", toggled, $"Enter on Address Bar: the bar was visible={before} and is visible={AddressBarVisible(session)}.");
        CheckMenuModeEnded(session, checks, "command", TreeElementId);

        // View > Split puts the focus on the splitter. The end of menu mode must leave it there.
        OpenByKeyboard(session, checks, "split", KeyV, "View");
        bool atSplit = MoveToItem("Split");
        RawKeyboard.Tap(KeyEnter);
        Thread.Sleep(PopupSettle);
        string onSplit = FocusedChain();
        checks.Record("splitKeepsFocus", atSplit && onSplit.Contains(SplitterElementId, StringComparison.Ordinal), $"after View > Split the focus is on '{onSplit}'; expected the splitter.");
        RawKeyboard.Tap(KeyEscape);
        CheckMenuModeEnded(session, checks, "split", TreeElementId);

        Remember("modeEnd.enter", $"command ran={toggled}, focus after View > Split='{onSplit}'.");
        CloseBwcMenus(session);
        checks.AssertAllPassed();
    }

    [TestMethod]
    [TestCategory("Menus")]
    [TestCategory("Mutating")]
    [TestCategory("E2EOnly")]
    public void Menus_NewKeyByArrowsAndEnterKeepsTheRenameBox()
    {
        var config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        var checks = new Checks("menus.modeEnd.newKey");
        var sandbox = new SandboxRegistry(config);
        try
        {
            sandbox.Cleanup();
            sandbox.CreateKey("Start");
            using var session = OpenBwcSandbox(config, sandbox, "menus-mode-newkey");
            bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config);
            E2EGuards.RequireSandboxNavigation(session, sandbox, navigated, "menus.modeEnd.newKey.navigate");

            // Edit > New > Key opens the rename box of the new key. The command moves the focus, so it must stay there.
            OpenByKeyboard(session, checks, "edit", KeyE, "Edit");
            SendRaw("n");
            bool submenu = WaitUntil(() => StateOf(FindMenuItem(session, "New")) == ExpandCollapseState.Expanded, MenuTimeout);
            bool atKey = submenu && MoveToItem("Key");
            checks.Record("item", atKey, $"New expanded={submenu}, focused item='{FocusedName()}'; expected Key.");
            RawKeyboard.Tap(KeyEnter);
            bool open = WaitUntil(() => RenameBoxVisible(session) && FocusedChain().Contains(TreeRenameBoxId, StringComparison.Ordinal), MenuTimeout);
            Thread.Sleep(PopupSettle);
            bool stays = RenameBoxVisible(session) && FocusedChain().Contains(TreeRenameBoxId, StringComparison.Ordinal);
            checks.Record("renameBox", open && stays, $"rename box opened with the focus={open}, still open after the menu closed={stays}, focus='{FocusedChain()}'.");

            RawKeyboard.Tap(KeyEscape);
            _ = WaitUntil(() => !RenameBoxVisible(session), MenuTimeout);
            CheckMenuModeEnded(session, checks, "afterEscape", TreeElementId);
            CloseBwcMenus(session);
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
        }

        checks.AssertAllPassed();
    }

    [TestMethod]
    [TestCategory("Menus")]
    public void Menus_ModeEndsAfterClickOutsidePopup()
    {
        var config = GuiGate.Config;
        var checks = new Checks("menus.modeEnd.outside");
        using var session = OpenBwc(config, "menus-mode-outside");
        FocusTree(session, checks, "start");
        OpenByKeyboard(session, checks, "file", KeyF, "File");

        // The lower part of the list pane is outside the File popup and holds no row.
        AutomationElement? list = session.Find(ListElementId);
        Rectangle pane = list?.BoundingRectangle ?? Rectangle.Empty;
        Mouse.Click(new Point(pane.Right - (pane.Width / 4), pane.Bottom - (pane.Height / 4)));
        bool closed = WaitUntil(() => FlyoutItems(session).Length == 0, MenuTimeout);
        checks.Record("popupClosed", closed, $"a click in the list pane {pane} closed the popup={closed}.");
        CheckMenuModeEnded(session, checks, "click", expectedFocus: null);
        CloseBwcMenus(session);
        checks.AssertAllPassed();
    }

    [TestMethod]
    [TestCategory("Menus")]
    public void Menus_ModeEndsAfterClickOnItem()
    {
        var config = GuiGate.Config;
        var checks = new Checks("menus.modeEnd.item");
        using var session = OpenBwc(config, "menus-mode-item");
        FocusTree(session, checks, "start");

        // The menu is opened with the keyboard and the item is clicked.
        bool before = AddressBarVisible(session);
        OpenByKeyboard(session, checks, "view", KeyV, "View");
        FindMenuItem(session, "Address Bar")?.Click();
        bool toggled = WaitUntil(() => AddressBarVisible(session) != before, MenuTimeout);
        checks.Record("commandRan", toggled, $"a click on Address Bar toggled the bar={toggled}.");
        CheckMenuModeEnded(session, checks, "keyboardOpen", TreeElementId);

        // The menu is opened and the item is clicked with the mouse only. The focus was in the tree and must be there again.
        FocusTree(session, checks, "second");
        before = AddressBarVisible(session);
        TopLevelNamed(session, "View")?.Click();
        bool opened = WaitUntil(() => StateOf(TopLevelNamed(session, "View")) == ExpandCollapseState.Expanded, MenuTimeout);

        // The mouse moves onto the item, as a hand does it. Without a movement WinUI ignores the press (menus.md).
        Thread.Sleep(PopupSettle);
        Rectangle item = FindMenuItem(session, "Address Bar")?.BoundingRectangle ?? Rectangle.Empty;
        if (!item.IsEmpty)
        {
            RealMouse.Click(new Point(item.X + (item.Width / 2), item.Y + (item.Height / 2)));
        }

        bool toggledAgain = WaitUntil(() => AddressBarVisible(session) != before, MenuTimeout);
        checks.Record("mouseCommandRan", opened && toggledAgain, $"View opened by a click={opened}, a click on Address Bar toggled the bar={toggledAgain}.");
        CheckMenuModeEnded(session, checks, "mouseOnly", TreeElementId);
        CloseBwcMenus(session);
        checks.AssertAllPassed();
    }

    [TestMethod]
    [TestCategory("Menus")]
    public void Menus_ClickDuringAltDoesNotActivateBar()
    {
        var config = GuiGate.Config;
        var checks = new Checks("menus.altClick");

        // The rule is measured first: Alt down, a click on the root row, Alt up in the classic Registry Editor.
        bool classicAltAlone;
        bool classicAltClick;
        using (var classic = OpenClassic(config, "menus-altclick-classic"))
        {
            Point row = ClassicRootRow(classic);
            RawKeyboard.Tap(RawKeyboard.Alt);
            Thread.Sleep(PopupSettle);
            classicAltAlone = InMenuMode(classic.MainHwnd);
            RawKeyboard.Tap(KeyEscape);
            Thread.Sleep(PopupSettle);
            RawKeyboard.WithHeld(RawKeyboard.Alt, () => Mouse.Click(row));
            Thread.Sleep(PopupSettle);
            classicAltClick = InMenuMode(classic.MainHwnd);
            RawKeyboard.Tap(KeyEscape);
        }

        checks.Record("classic.altAlone", classicAltAlone, "Alt alone put the classic Registry Editor in menu mode, so the reading works.");
        checks.Record("classic.altClick", !classicAltClick, $"Alt with a click in the classic Registry Editor: menu mode={classicAltClick}.");

        using var session = OpenBwc(config, "menus-altclick");
        FocusTree(session, checks, "start");

        // Not the selected row: a second click on it starts a rename.
        AutomationElement? hive = ControlTestSupport.FindRowByName(session, TreeElementId, ControlType.TreeItem, "HKEY_CURRENT_USER");
        Point target = CenterOf(hive);
        _ = ControlTestSupport.EnsureForeground(session);
        RawKeyboard.WithHeld(RawKeyboard.Alt, () => Mouse.Click(target));
        Thread.Sleep(PopupSettle);
        checks.Record("noBar", !BarHasFocus(session), $"after Alt with a click on the HKEY_CURRENT_USER row the focus is on '{FocusedChain()}'; expected no menu bar item.");
        CheckMenuModeEnded(session, checks, "altClick", TreeElementId);

        // Alt alone still works after it.
        RawKeyboard.Tap(RawKeyboard.Alt);
        bool barActive = WaitUntil(() => HasKeyboardFocus(TopLevelNamed(session, "File")), MenuTimeout);
        checks.Record("altStillWorks", barActive, $"Alt alone focused File={barActive}.");
        Remember("altClick", $"classic menu mode after Alt={classicAltAlone}, after Alt with a click={classicAltClick}.");
        CloseBwcMenus(session);
        checks.AssertAllPassed();
    }

    [TestMethod]
    [TestCategory("Menus")]
    [TestCategory("Mutating")]
    [TestCategory("E2EOnly")]
    public void Menus_TallPopupScrollsToTheLastItem()
    {
        var config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        var checks = new Checks("menus.tall");
        var sandbox = new SandboxRegistry(config);
        try
        {
            sandbox.Cleanup();
            string target = @"Computer\" + sandbox.RunRootDisplayPath;
            for (int i = 1; i <= TallPopupFavorites; i++)
            {
                sandbox.SetString("Favorites", TallFavoriteName(i), target);
            }

            using var session = OpenBwcSandbox(config, sandbox, "menus-tall");
            Rectangle screen = Win32Screen(session.MainHwnd);
            FocusTree(session, checks, "start");
            TopLevelNamed(session, "Favorites")?.Patterns.ExpandCollapse.Pattern.Expand();
            bool open = WaitUntil(() => FindMenuItem(session, TallFavoriteName(1)) is not null, MenuTimeout);
            Thread.Sleep(PopupSettle);
            int content = (int)Math.Round((TallPopupFavorites + 2) * 22 * ControlTestSupport.WindowDpi(session) / 96.0);
            checks.Record("precondition", open && content > screen.Height, $"popup open={open}; {TallPopupFavorites + 2} rows need {content} px and the screen has {screen.Height} px.");

            Rectangle first = RectOf(FindMenuItem(session, "Add to Favorites..."));
            checks.Record("firstInView", ShownInside(first, screen), $"the first item is at {first} when the popup opens; the screen is {screen}.");
            checks.Record("popupOnScreen", PopupFits(session, screen, out Rectangle popup), $"the popup window is {popup}; the screen is {screen}.");

            // Up on the first item goes round to the last one, as in a classic menu.
            RawKeyboard.Tap(KeyUp);
            Thread.Sleep(PopupSettle);
            string last = FocusedName();
            Rectangle lastRect = RectOf(FindMenuItem(session, TallFavoriteName(TallPopupFavorites)));
            checks.Record(
                "upShowsLast",
                last == TallFavoriteName(TallPopupFavorites) && ShownInside(lastRect, screen),
                $"Up focused '{last}' at {lastRect}; expected {TallFavoriteName(TallPopupFavorites)} inside {screen}.");
            SaveScreenPicture(config, "bwc-popup-tall-last.png", popup);

            RawKeyboard.Tap(KeyDown);
            Thread.Sleep(PopupSettle);
            Rectangle again = RectOf(FindMenuItem(session, "Add to Favorites..."));
            checks.Record("downShowsFirst", ShownInside(again, screen), $"Down focused '{FocusedName()}', and the first item is at {again}.");
            Remember("tall", $"popup {popup}, screen {screen}, last item after Up {lastRect}, first item after Down {again}.");
            CloseBwcMenus(session);
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
        }

        checks.AssertAllPassed();
    }

    [TestMethod]
    [TestCategory("Menus")]
    [TestCategory("Mutating")]
    [TestCategory("E2EOnly")]
    public void Menus_FavoritesPopupFollowsItsItems()
    {
        const string longName = "A favorite with a long name that is wider than every other item";
        const string shortName = "Short";
        var config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        var checks = new Checks("menus.favorites");
        var sandbox = new SandboxRegistry(config);
        try
        {
            sandbox.Cleanup();
            sandbox.CreateKey("Start");
            using var session = OpenBwcSandbox(config, sandbox, "menus-favorites");
            using var driver = new EditingDriver(session);
            bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config);
            E2EGuards.RequireSandboxNavigation(session, sandbox, navigated, "menus.favorites.navigate");

            Rectangle[] empty = FavoritesRects(session);
            bool added = AddFavorite(driver, longName) && AddFavorite(driver, shortName);
            checks.Record("added", added, "two favorites were added with Favorites > Add to Favorites.");
            Rectangle[] two = FavoritesRects(session);
            checks.Record("sameRowsAfterAdd", two.Length == 4 && SameSize(two), $"item rectangles after two favorites were added: {Describe(two)}; every row must have one width and one height.");
            checks.Record("widerAfterAdd", WidthOf(two) > WidthOf(empty), $"popup width {WidthOf(empty)} px without favorites and {WidthOf(two)} px with the long one.");

            bool removed = RemoveFavorite(driver, longName);
            Rectangle[] one = FavoritesRects(session);
            checks.Record("removed", removed && one.Length == 3, $"the long favorite was removed={removed}, items now={one.Length}.");
            checks.Record("sameRowsAfterRemove", SameSize(one), $"item rectangles after the removal: {Describe(one)}.");
            checks.Record("narrowerAfterRemove", WidthOf(one) == WidthOf(empty), $"popup width {WidthOf(one)} px after the removal; {WidthOf(empty)} px without favorites.");
            Remember("favorites", $"empty={Describe(empty)}; two={Describe(two)}; one={Describe(one)}.");
            CloseBwcMenus(session);
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
        }

        checks.AssertAllPassed();
    }

    [TestMethod]
    [TestCategory("Menus")]
    [TestCategory("Mutating")]
    [TestCategory("E2EOnly")]
    public void Menus_EditMenuKeepsTheRenameOpen()
    {
        const string source = "Start";
        const string pasted = "PastedName";
        const string second = "SecondName";
        var config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        var checks = new Checks("menus.editMenu");
        var sandbox = new SandboxRegistry(config);
        try
        {
            sandbox.Cleanup();
            sandbox.CreateKey(source);
            sandbox.CreateKey("Other");
            using var session = OpenBwcSandbox(config, sandbox, "menus-editmenu");
            bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config, source);
            E2EGuards.RequireSandboxNavigation(session, sandbox, navigated, "menus.editMenu.navigate");

            // The new name is typed and cut with the keyboard, so it is on the clipboard and the box is empty.
            SendRaw("F2");
            bool boxOpen = WaitUntil(() => RenameBoxVisible(session), MenuTimeout);
            Keyboard.Type(pasted);
            RawKeyboard.WithHeld(RawKeyboard.Control, () => RawKeyboard.Tap(RawKeyboard.A));
            RawKeyboard.WithHeld(RawKeyboard.Control, () => RawKeyboard.Tap(KeyX));
            ClipboardProbe.Reading cut = ClipboardProbe.WaitForText(pasted, MenuTimeout);
            checks.Record("cut", boxOpen && cut.Text == pasted && RenameText(session).Length == 0, $"rename box open={boxOpen}, clipboard='{cut.Text}', box text='{RenameText(session)}'.");
            Mouse.RightClick(CenterOf(session.Find(TreeRenameBoxId)));
            bool menuOpen = WaitUntil(() => FindMenuItem(session, "Paste") is not null, MenuTimeout);
            Thread.Sleep(PopupSettle);
            bool boxStays = RenameBoxVisible(session);
            checks.Record("boxOpenUnderMenu", boxOpen && menuOpen && boxStays, $"rename box open={boxOpen}, edit menu open={menuOpen}, box still open under the menu={boxStays}.");
            FindMenuItem(session, "Paste")?.Click();
            bool hasText = WaitUntil(() => RenameText(session) == pasted, MenuTimeout);
            checks.Record("pasted", hasText, $"the box holds '{RenameText(session)}' after Paste; expected '{pasted}'.");
            checks.Record("focusBack", FocusedChain().Contains(TreeRenameBoxId, StringComparison.Ordinal), $"after the menu the focus is on '{FocusedChain()}'.");
            RawKeyboard.Tap(KeyEnter);
            bool renamed = WaitUntil(() => sandbox.Exists(pasted) && !sandbox.Exists(source), MenuTimeout);
            checks.Record("enterRenames", renamed, $"'{pasted}' exists={sandbox.Exists(pasted)}, '{source}' exists={sandbox.Exists(source)}.");

            // The menu closes because the user clicks another row: the edit has then really lost the focus and is applied.
            E2EGuards.RequireSandboxSelection(session, sandbox, "menus.editMenu.second");
            SendRaw("F2");
            _ = WaitUntil(() => RenameBoxVisible(session), MenuTimeout);
            Keyboard.Type(second);
            Mouse.RightClick(CenterOf(session.Find(TreeRenameBoxId)));
            _ = WaitUntil(() => FindMenuItem(session, "Paste") is not null, MenuTimeout);
            Point other = CenterOf(ControlTestSupport.FindRowByName(session, TreeElementId, ControlType.TreeItem, "Other"));
            Mouse.Click(other);
            _ = WaitUntil(() => FlyoutItems(session).Length == 0, MenuTimeout);
            Mouse.Click(other);
            bool applied = WaitUntil(() => sandbox.Exists(second), MenuTimeout);
            checks.Record("clickElsewhereApplies", applied && !RenameBoxVisible(session), $"'{second}' exists={applied}, box still open={RenameBoxVisible(session)}.");
            Remember("editMenu", $"box open under the menu={boxStays}, text after Paste='{pasted}'={hasText}, renamed={renamed}, applied by a click elsewhere={applied}.");
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
        }

        checks.AssertAllPassed();
    }

    // ---- helpers of this file ----------------------------------------------------------------------

    private static AppSession OpenBwcSandbox(E2EConfig config, SandboxRegistry sandbox, string scope)
    {
        config.EnsureExecutablesExist();
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> pair in config.DataRootEnvironment(scope))
        {
            environment[pair.Key] = pair.Value;
        }

        environment["BWC_E2E_SANDBOX_ROOT"] = sandbox.RunRootDisplayPath;
        environment["BWC_E2E_FAVORITES_ROOT"] = sandbox.RunRootDisplayPath + @"\Favorites";
        var session = new AppSession(config, config.RegeditExePath, SessionTimeout, environment);
        _ = ControlTestSupport.EnsureForeground(session);
        return session;
    }

    /// <summary>Puts the keyboard focus in the tree with a click on the root row, and records it.</summary>
    private static void FocusTree(AppSession session, Checks checks, string id)
    {
        bool foreground = ControlTestSupport.EnsureForeground(session);
        if (!FocusedChain().Contains(TreeElementId, StringComparison.Ordinal))
        {
            // A click on a row that has the focus already starts its rename, so the row is clicked only when it is needed.
            AutomationElement? root = null;
            _ = WaitUntil(() => (root = ControlTestSupport.FindRowByName(session, TreeElementId, ControlType.TreeItem, "Computer")) is not null, SessionTimeout);
            Mouse.Click(CenterOf(root));
            Thread.Sleep(PopupSettle);
        }

        // The first key after a click moves the UI Automation focus into the pane; Home keeps the root row.
        SendRaw("HOME");
        bool inTree = WaitUntil(() => FocusedChain().Contains(TreeElementId, StringComparison.Ordinal), MenuTimeout);
        checks.Record(id + ".treeFocused", foreground && inTree, $"foreground={foreground}, focus='{FocusedChain()}'; expected the tree.");
    }

    /// <summary>Opens a top-level menu with Alt and its letter, and records that it opened.</summary>
    private static void OpenByKeyboard(AppSession session, Checks checks, string id, ushort letter, string name)
    {
        RawKeyboard.WithHeld(RawKeyboard.Alt, () => RawKeyboard.Tap(letter));
        bool open = WaitUntil(() => StateOf(TopLevelNamed(session, name)) == ExpandCollapseState.Expanded, MenuTimeout);
        checks.Record(id + ".opened", open, $"Alt and its letter opened {name}={open}.");
        Thread.Sleep(PopupSettle);
    }

    /// <summary>Presses Down until the focused menu item has the name. The names have no accelerator text.</summary>
    private static bool MoveToItem(string name)
    {
        for (int i = 0; i < 14; i++)
        {
            if (string.Equals(FocusedName(), name, StringComparison.Ordinal))
            {
                return true;
            }

            RawKeyboard.Tap(RawKeyboard.Down);
            Thread.Sleep(150);
        }

        return string.Equals(FocusedName(), name, StringComparison.Ordinal);
    }

    /// <summary>
    /// Menu mode is over: no popup is open, no menu bar item has the focus, the expected pane has it, and a plain F and E,
    /// the letters of File and Edit, open nothing.
    /// </summary>
    private static void CheckMenuModeEnded(AppSession session, Checks checks, string id, string? expectedFocus)
    {
        Thread.Sleep(PopupSettle);
        string focus = FocusedChain();
        checks.Record(id + ".focusLeftBar", !BarHasFocus(session), $"the focus is on '{focus}'; expected no menu bar item.");
        if (expectedFocus is not null)
        {
            checks.Record(id + ".focusBack", focus.Contains(expectedFocus, StringComparison.Ordinal), $"the focus is on '{focus}'; expected {expectedFocus}.");
        }

        foreach (string letter in new[] { "f", "e" })
        {
            SendRaw(letter);
            Thread.Sleep(PopupSettle);
            int items = FlyoutItems(session).Length;
            checks.Record($"{id}.letter.{letter}", items == 0, $"a plain {letter} showed {items} menu items; expected none.");
        }

        // One Escape is enough to be sure that a menu which did open is not left for the next step.
        if (FlyoutItems(session).Length > 0 || BarHasFocus(session))
        {
            CloseBwcMenus(session);
        }

        RawKeyboard.WithHeld(RawKeyboard.Alt, () => RawKeyboard.Tap(KeyF));
        bool file = WaitUntil(() => StateOf(TopLevelNamed(session, "File")) == ExpandCollapseState.Expanded, MenuTimeout);
        checks.Record($"{id}.altStillOpens", file, $"Alt+F opened File={file}, so the keys of this check reached the window.");
        SendRaw("ESCAPE");
        Thread.Sleep(PopupSettle);
        SendRaw("ESCAPE");
        Thread.Sleep(PopupSettle);
    }

    private static bool BarHasFocus(AppSession session) => TopLevelItems(session).Any(HasKeyboardFocus);

    private static string FocusedName()
    {
        try
        {
            return SafeName(Automation.FocusedElement());
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    /// <summary>The automation ids from the focused element up to the window, so a row and its pane are both named.</summary>
    private static string FocusedChain()
    {
        try
        {
            var parts = new List<string>();
            AutomationElement? current = Automation.FocusedElement();
            for (int depth = 0; current is not null && depth < 8; depth++)
            {
                parts.Add(ControlTestSupport.SafeId(current));
                current = current.Parent;
            }

            return string.Join(" < ", parts);
        }
        catch (Exception ex)
        {
            return "(unreadable: " + ex.GetType().Name + ")";
        }
    }

    private static bool RenameBoxVisible(AppSession session)
    {
        AutomationElement? box = session.Find(TreeRenameBoxId);
        return box is not null && !SafeOffscreen(box) && RectOf(box).Height > 1;
    }

    private static string RenameText(AppSession session)
    {
        try
        {
            return session.Find(TreeRenameBoxId)?.Patterns.Value.Pattern.Value.Value ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static Rectangle RectOf(AutomationElement? element)
    {
        try
        {
            return element?.BoundingRectangle ?? Rectangle.Empty;
        }
        catch (Exception)
        {
            return Rectangle.Empty;
        }
    }

    private static Point CenterOf(AutomationElement? element)
    {
        Rectangle rect = RectOf(element);
        if (rect.IsEmpty)
        {
            throw new InvalidOperationException("The element to click is not on the screen.");
        }

        return new Point(rect.Left + (rect.Width / 2), rect.Top + (rect.Height / 2));
    }

    private static string TallFavoriteName(int index) => $"Favorite {index:D2}";

    private static bool ShownInside(Rectangle rect, Rectangle area) => rect.Height > 1 && rect.Width > 1 && area.Contains(rect);

    /// <summary>The smallest rectangle around the menu items that are on the screen, which must fit the screen.</summary>
    private static bool PopupFits(AppSession session, Rectangle screen, out Rectangle popup)
    {
        popup = Union(FlyoutItems(session).Select(RectOf).Where(r => r.Height > 1));
        return screen.Contains(popup);
    }

    private static Rectangle[] FavoritesRects(AppSession session)
    {
        TopLevelNamed(session, "Favorites")?.Patterns.ExpandCollapse.Pattern.Expand();
        _ = WaitForFlyoutItems(session, 2);
        Thread.Sleep(PopupSettle);
        Rectangle[] rects = FlyoutItems(session).Select(RectOf).ToArray();
        CloseBwcMenus(session);
        return rects;
    }

    private static bool AddFavorite(EditingDriver driver, string name) =>
        FavoritesTests.TryOpenMenu(driver, MenuFavoritesId, MenuFavoritesAddId)
        && driver.WaitForDialog()
        && driver.SetText("DialogTextInput", name)
        && driver.Invoke("DialogPrimary")
        && driver.WaitForNoDialog();

    private static bool RemoveFavorite(EditingDriver driver, string name)
    {
        if (!FavoritesTests.TryOpenMenu(driver, MenuFavoritesId, MenuFavoritesRemoveId) || !driver.WaitForDialog())
        {
            return false;
        }

        AutomationElement? list = driver.WaitForElement("FavoritesList");
        AutomationElement? entry = list?.FindAllDescendants().FirstOrDefault(e => SafeName(e) == name && e.Patterns.SelectionItem.IsSupported);
        entry?.Patterns.SelectionItem.Pattern.Select();
        return entry is not null && driver.Invoke("DialogPrimary") && driver.WaitForNoDialog();
    }

    private static bool SameSize(Rectangle[] rects) =>
        rects.Length > 0 && rects.All(r => r.Width == rects[0].Width && Math.Abs(r.Height - rects[0].Height) <= 1);

    private static int WidthOf(Rectangle[] rects) => rects.Length == 0 ? 0 : rects.Max(r => r.Width);

    private static string Describe(Rectangle[] rects) => string.Join(", ", rects.Select(r => $"{r.Width}x{r.Height}"));

    /// <summary>True while the thread of the window is in the menu loop of a Win32 menu.</summary>
    private static bool InMenuMode(IntPtr hwnd)
    {
        uint thread = GetWindowThreadProcessId(hwnd, out _);
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        return GetGUIThreadInfo(thread, ref info) && (info.Flags & GuiInMenuMode) != 0;
    }

    /// <summary>A point on the root row of the classic tree: the first visible row of the SysTreeView32 child.</summary>
    private static Point ClassicRootRow(AppSession classic)
    {
        AutomationElement? row = classic.Window.FindFirstDescendant(cf => cf.ByControlType(ControlType.TreeItem));
        return CenterOf(row);
    }

    private static void SaveScreenPicture(E2EConfig config, string fileName, Rectangle area)
    {
        if (area.Width <= 0 || area.Height <= 0)
        {
            return;
        }

        string path = Path.Combine(VisualDir(config), fileName);
        _ = Directory.CreateDirectory(VisualDir(config));
        using Bitmap picture = CaptureScreen(area);
        picture.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    private static Rectangle Win32Screen(IntPtr hwnd)
    {
        IntPtr monitor = MonitorFromWindow(hwnd, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        _ = GetMonitorInfoW(monitor, ref info);
        return Rectangle.FromLTRB(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size;
        public uint Flags;
        public IntPtr Active;
        public IntPtr Focus;
        public IntPtr Capture;
        public IntPtr MenuOwner;
        public IntPtr MoveSize;
        public IntPtr Caret;
        public Win32.NativeRect CaretRect;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Win32.NativeRect Monitor;
        public Win32.NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);
}
