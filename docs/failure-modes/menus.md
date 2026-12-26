# Menu failure modes

Scope: the menu bar (File, Edit, View, Favorites, Help), its popups and submenus, the mnemonic
underlines, the keyboard model that opens and navigates them, and the window edge that sits beside
the client area. The menu table is built in `src/Bwc.Regedit/Commands/RegeditMenu.cs`. The
chrome and keyboard live in `src/Bwc.UI/Themes/Dense.xaml`, `src/Bwc.UI/Shell/ClassicWindowShell.xaml(.cs)`,
`src/Bwc.UI/Menu/`. The oracle is `docs/parity/oracle/regedit-metrics.json` (menu bar and top-level
rectangles) and `docs/parity/oracle/regedit-menu-metrics.json` (popup metrics measured from classic
regedit for this package).

## Menu bar geometry

### Text clipped by a forced height

The classic bar is 19 DIP at 200 percent (38 px). The default MenuBarItem template keeps its own
minimum height and padding, so a 19 DIP bar clips the text unless the item template is replaced.
The bar height and the item height both come from `DenseMetrics.MenuBarHeight`. A font size change
recomputes both through `ApplyMetrics`. A check must read the text rectangle and see no clipped
glyph rows at 100, 125, 150, 175, 200, 225, 250, and 300 percent.

### Item width drifts from the oracle

Each top-level rectangle in the oracle is the text width plus a fixed padding on each side. If the
padding is set per item by guess, File, Edit, View, Favorites, and Help drift apart. The padding
is one value for all items, derived from the oracle widths and the Segoe UI 12 DIP text widths,
and the E2E check compares each item rectangle with the oracle within one DIP at the window DPI.

### Mnemonic text width differs from the oracle

The oracle widths include the mnemonic letter. The WinUI item must render the same text with the
ampersand removed. A menu that shows a literal ampersand fails the width check.

## Popup geometry

### Fluent chrome instead of classic chrome

The default MenuFlyoutPresenter has rounded corners, a shadow, and Fluent item padding. Each item is
the classic item height from the measurement. The presenter and item templates are replaced, not
patched with individual setters, because the corner radius and item hover shape come from template
parts and theme resources.

### Corner shape disagrees between captures

`regedit-menu-metrics.json` says "Square popup corners". A read-only capture of classic regedit for
this package (File popup, 548 by 410 px at 192 DPI) shows a curved 1 px border: the border line
starts about 8 device px from each corner, so the radius is about 8 px, which is 4 DIP. The
presenter uses 4 DIP. A square presenter fails the corner check in `MenuTests.cs`, and a radius of
8 DIP (16 device px) would round the corners more than the capture does.

### Shadow missing

Classic popups have a soft shadow. The capture shows the edge darkening over about 12 device px
below and to the right of the popup, lightening toward the background. The presenter casts a
ThemeShadow from its border. A presenter with no shadow reads as flat against the window.

### Popup width drifts from classic

Classic popups size to the widest label plus the accelerator column, with a fixed gap. The formula
that reproduces the measured widths at 192 DPI is, in device px, 66 (text left) + widest label +
44 (gap) + widest accelerator + 45 (right inset). It gives File 542 px and Edit 392 px for the item
rectangles (popups are 548 and 398 px, 3 px each side more), and it also gives View 401 px, Help
395 px, and Edit > New 411 px. A WinUI popup sized by its content is narrower, because a label
column with no reserved gap ends at the accelerator. Each leaf and submenu item takes the classic
width as its MinWidth. The label widths are GDI widths of the menu font, as the bar uses.

### Keyboard focus frame

The classic keyboard focus is a 1 px black rounded frame inside the item, and the fill does not change
(`#F9F9F9` in the light capture, the same as the unfocused items). The package matches that: a
0.5 DIP frame in the window text color, no fill change. A fill on the keyboard-focused item, or no
frame, fails the focus check in `MenuTests.cs`.

### Item height depends on the template

An item whose MinHeight is zero but whose template keeps a fixed Fluent row height is taller than
the measured classic height. The E2E check reads each item's UIA bounding rectangle and compares its
height with the measured item height.

### Separators are invisible

`MenuFlyoutSeparator` draws a line that uses a theme brush that is the same as the popup background
in the light palette. A separator must be a 1 px line of the classic shadow color, sampled from the
capture, and it must have the classic separator height, not Fluent's 1 px with 4 px margins.

### Flyout animation

The Fluent entrance transition runs on every open. Classic menus appear at once. The presenter
style clears the transitions when the platform allows it. A failure here is cosmetic, so the check
is a capture comparison and not a timing check.

### Submenu item left as default

`BuildFlyoutItem` styles leaf items with `BwcMenuFlyoutItemStyle` but builds `MenuFlyoutSubItem`
(New) without the style, so New keeps the Fluent chrome. Every MenuFlyoutSubItem must receive the
same item style as a leaf, and the submenu arrow must sit in the right gutter.

### Check mark and gutter

View > Address Bar is a toggle, so its item needs a check mark when the address bar is visible. The
check mark sits in a left gutter that exists on every item, so text does not move when the check
appears. The check mark is drawn from the item template and not from `IsChecked` on a ToggleMenuFlyoutItem,
because the command table uses MenuFlyoutItem and the id contract must not change.

### Accelerator text alignment

The oracle text after a tab is an accelerator such as Ctrl+P. It is right aligned in the right gutter,
not appended to the label. `KeyboardAcceleratorTextOverride` carries the text. A label that is
too long must not push the accelerator out of the popup. The popup width is the widest label plus
the two gutters.

## Mnemonics

### Underline visibility

Classic Windows underlines the mnemonic letter when the menu is opened from the keyboard (Alt, F10,
or a letter on the bar) and hides the underline for pointer use. The menu keeps one mode flag:
keyboard mode shows underlines on the bar and in every open popup, and a left or right button press
clears it. Showing underlines for pointer opening was the other allowed choice; this implementation
uses the keyboard-only choice.

### Underline on the wrong letter

The mnemonic letter is the one after the ampersand in the resource text. A search for the first
matching letter gives the wrong character for labels such as `F&avorites` (the first `a` is the
mnemonic only by luck) and `Sp&lit`. The underline index is the first character equal to the access key, with its case, in the visible
text. The parsed access key keeps the case of the resource mnemonic, so "Connect &Network" underlines
the N of Network and not the n of Connect. A case-insensitive match is only the fallback. The
resource table does not store the ampersand position, so an access key that appears in exact case
earlier in a label would still be chosen; no current label has that shape, and the bar and popup
checks cover File, Edit, View, and New.

### Access key without underline

WinUI's AccessKey shows a KeyTip box, not an underline. A KeyTip is not the classic look and it
must not be the only mnemonic cue. The underline is drawn by the item template.

## Keyboard model

### Letter inside an open popup

With a popup open, pressing a mnemonic letter invokes the matching leaf command or opens the
matching submenu. The match is case insensitive, only among enabled items, and the item must be in
the open popup (not the bar). Separators and disabled items are skipped. When a submenu is open, the
only the innermost open popup is searched, as in a Win32 menu, so a letter that matches a parent item while a submenu is open does nothing.

Failure mode (0.2.0 audit): `ClassicMenuBuilder.SetCommandVisible` hides a context-sensitive command by
collapsing the item and leaves it enabled. A letter then still matched the collapsed item, so a command the
user cannot see ran: in the Local Group Policy Editor, Alt+H then N opened the snap-in About box on nodes where
it is not in the Help menu, and Alt+V then O opened Filter Options on nodes without filter commands. Guard: a
collapsed item takes no part in the match (and so cannot make a visible item ambiguous either).

### Letter while no popup is open

A letter with the bar active opens the top-level item (existing behavior, see `TryMnemonic`).
A letter with the bar idle and no Alt does nothing, so ordinary typing in the tree is not stolen.

### Escape closes one level

Escape in a submenu closes the submenu and returns to the parent popup. Escape in a top-level popup
returns to the bar. Escape on the bar deactivates the menu and restores the focus that was active
before activation.

### Invoke through automation

A leaf is invoked through `IInvokeProvider` on the item's automation peer, so the same command
path runs as a click. A submenu is expanded through `IExpandCollapseProvider`. Calling `Click`
directly would skip the flyout close and leave the popup open.

Failure seen in the Edit E2E: `MenuCommand_516` (Edit > New) was on screen in the open Edit flyout,
but Invoke did not expand it, so `MenuCommand_663` (New Key) never appeared. The driver must call
`ExpandCollapse.Expand` on a `MenuFlyoutSubItem` and use Invoke only for leaves and bar items. A
missing command now reports the `MenuCommand_` ids that are on screen, so this case shows at once.

## Window edge

### Black strip on the right and bottom edges

The window client area can be a pixel or two larger than the XAML content when the size is
rounded at a fractional scale. The area outside the root content is the island background, which is
not the face color. The shell paints its full area with the face brush and fills the root grid, so
the only gap left is outside the content. A capture sampled at the last two columns and rows must
match the face color.

## Accelerator tooltips

### Shortcut hints do not float as tooltips

A menu item with a shortcut carries it as `KeyboardAcceleratorTextOverride`, so the text "Ctrl+X"
is part of the item. WinUI would also show an accelerator ToolTip for the same shortcut when the
owner's placement mode is Auto, which puts a second "Ctrl+X" box over the menu or the title bar.
Rule: each menu item created from a command with accelerator text has
`KeyboardAcceleratorPlacementMode` set to Hidden (`RegeditMenu.BuildFlyoutItem`). The shell root and the
menu bar are hidden in `ClassicWindowShell`. Check: `Shell_CtrlLShowsNoAcceleratorTooltip` in
`docs/failure-modes/shell.md` searches the app windows for ToolTip elements after Ctrl+L.
The menu items are covered by the rule above and by code review, not by a UIA check.

## Measurement and E2E

### Classic regedit not found

The classic metrics run starts `C:\Windows\regedit.exe` with `__COMPAT_LAYER=RunAsInvoker` on the
child only. A launch without that variable can raise UAC and block the desktop. If the window class
`RegEdit_RegEdit` does not appear within the timeout, the measurement stops and the JSON is not
written with guessed numbers.

### Popup not in the main window capture

A popup is a separate top-level window of class `#32768`. A PrintWindow capture of the main window
does not include it. The popup is captured from its own rectangle, read from UI Automation, and
the screen is copied for that rectangle after it is foreground.

### Shared GUI mutex

Classic regedit and the BWC menu tests drive the desktop. Every run holds `Local\BwcGuiTestLock`
for the whole drive, so a parallel GUI test cannot move focus or close a popup in the middle of a
keyboard sequence.

### Screen DPI and rounding

The oracle is at 192 DPI. Checks use `OracleMetrics.DevicePixels` at the window DPI with a
tolerance of one DIP in device pixels. A 1 px rounding error at 125 percent is inside the tolerance.

## 0.2.0: tool-neutral menu builder (piece U1a)

Scope: the generic half of `RegeditMenu` moves to `src/Bwc.UI/Menu/ClassicMenuBuilder.cs` so the Local Group Policy
Editor and Local Security Policy can build the same classic bar and popups from their own command tables. The model
is `ClassicCommand` plus `ClassicCommandKind` (normal, check, radio) and an optional radio group name. `RegeditMenu`
keeps the regedit table, the Edit value items and the theme ids, and its old public and internal entry points stay as
thin forwarders so the controllers that call them are not edited. The regedit menu, context menu and keyboard suites
are the acceptance: the moved builder must produce the same controls, in the same order, with the same properties.

### Check and radio items were chosen by command id

Failure mode: the old builder made View > Address Bar a toggle and the three theme items radios by comparing the
command id with constants. A builder that is tool-neutral cannot know those ids. If the move drops the id test and the
table does not declare the kind, Address Bar becomes a plain item with no check glyph, and the theme items lose their
radio group, so more than one bullet can show or none.

Rule: the kind and radio group are declared on the `ClassicCommand` in the tool's table. `RegeditMenu` declares
Address Bar as `Check` and the three theme items as `Radio` in group `BwcTheme`. The builder never looks at an id.
Check: the existing Menus tests that read the Address Bar check state and the theme radio state, unchanged.

### Mnemonic and accelerator text changes in transit

Failure mode: the parse of `&File` and `Ctrl+P` text moves with the builder. A change in how `&&`, a trailing `&`, the
oracle TAB, or the older literal backslash-t is handled shifts a menu width, loses an access key, or shows a literal
ampersand.

Rule: `ParseMenuText` moves unchanged and `RegeditMenu.ParseMenuText` forwards to it. Two items in one menu with the
same access key are legal, as they are in classic; the builder does not rewrite them. Check: the existing menu width
check against `regedit-metrics.json`, and the accelerator text check, which read the built controls.

### Order, separators and submenus

Failure mode: the builder adds children in a different order, skips the separator style, or builds a submenu as a
leaf. The Edit value items are addressed by index (the first three entries), so a reorder makes
`SetValueCommandsVisible` hide the wrong rows.

Rule: children are added in table order, a separator is always a `MenuFlyoutSeparator` with the separator style, and a
command with children is always a `MenuFlyoutSubItem` with the submenu style. The three value items stay first in the
regedit Edit table. Check: the existing Edit menu order and value-item visibility checks.

### Enabled, visible and checked state after the move

Failure mode: a state setter walks only one level, so a command in a submenu (the New subtree, the theme radios) keeps a
stale state. A state kept outside the control is lost when the popup is rebuilt.

Rule: enable, visibility and check changes are by command id through the whole tree of items and submenus, and the
state lives on the control (`IsEnabled`, `Visibility`, `IsChecked`), so a popup that opens later shows it. Disabled
items stay in the keyboard walk the way they did (see the keyboard section above); the builder does not drop them.

### Keyboard navigation and Alt handling

Failure mode: `ClassicMenuKeyboard` finds items by control type and by `MenuItemActions` registration, not by the
builder. If the moved builder stops calling `MenuItemActions.Register` for a leaf with an action, a mnemonic or Enter
runs nothing, and a UI Automation Invoke does nothing. If `AccessKey` is no longer set on the bar and the items, Alt
plus a letter stops opening the menu.

Rule: the builder sets `AccessKey`, the `Click` handler and `MenuItemActions.Register` for every command with an action,
as before, and sets `KeyboardAcceleratorPlacementMode` to Hidden whenever accelerator text is shown so no tooltip
appears. Check: the existing keyboard menu tests (Alt, F10, arrows, mnemonic, Escape) and the Ctrl+L tooltip check.

### A second tool gets default Fluent menus

Failure mode: the style keys (`BwcMenuBarItemStyle` and the others) are resolved from `Application.Current.Resources`.
A tool whose `App.xaml` does not merge `Dense.xaml` gets default Fluent menus without an error.

Rule: the builder applies nothing when a style is missing, as before, and the Gpedit head merges the shared theme in
its own App.xaml (manager-owned). The gpedit E2E menu checks catch a missing style by the item height.

## 0.2.0: action lookup by item identity (found in the console list work)

Scope: `MenuItemActions` in `src/Bwc.UI/Menu/`, the registry that the menu keyboard uses to run a leaf's command for a
mnemonic letter, and the focus after such a command. Every host is affected (regedit, the hub, the console host), so the
fix is in the shared code.

### The managed wrapper of a menu item is not the object the menu hands out later

Failure mode: the registry keyed each action by the `MenuFlyoutItem` in a `ConditionalWeakTable`. A WinUI item has a
managed wrapper and a native object; the popup's item collection owns the native one. The keyboard finds an item by
walking `flyout.Items`, which returns whatever wrapper the projection holds for the native item at that moment. When that
is not the object that registered, the table finds no action, and the access key closes the popup and runs nothing. A
click still works because the `Click` handler is held by the native event source. The console host saw it with radio items
and worked around it by keeping every item in a list.

Measured (menu5 run, before the fix, `BWC_E2E_MENU_GC`): after a forced `GC.Collect`, `GC.WaitForPendingFinalizers` and
`GC.Collect`, 3 of 10 enabled leaves still found their action by the lookup the keyboard uses, although all 10 wrappers
that had registered an action were still alive (a weak reference to each said so). So the failure is an identity
mismatch between the wrapper that registered and the wrapper the menu returns later, which a collection of the first one
(the original diagnosis) would also cause. Which three resolved was not recorded; the three check items, which are a
managed subclass, are the likely ones (not measured).

- Handling: the action is stored on the item itself as the value of an attached dependency property (`MenuItemActions.
  ActionProperty`), in a small holder object. The value lives in the native object's property store, so any wrapper of the
  item reads it, whatever wrapper registered it and whether or not that wrapper is still alive. No managed table is keyed
  by a wrapper. `Tag` is not used because the builder keeps the command id there.
- Detector: `Menus_ActionLookupSurvivesWrapperCollection` (tests/Bwc.E2E/Menus) starts the console host with
  `BWC_E2E_MENU_GC` (e2e flavor only), which adds a View entry and a File entry. The View entry removes the List radio,
  inserts the same item again 400 ms later (a removed item stays the child of its popup until the popup has closed), runs
  the collection above, and writes into the status bar how many leaves resolve their action before and after, and how many
  registering wrappers were collected (`MenuItemActions.E2EWrapperCounts`, e2e flavor only). The test requires every
  enabled leaf to resolve after the collection, then drives every view mode through Alt+V and its access key and checks
  each mode was set. It was run against the old table first and failed (3 of 10 resolved, the view modes did not change);
  it passes with the property.

### Item removed and added again

Failure mode: a leaf is removed from a popup (a dynamic list entry, a theme item) and inserted again, in the same popup or
another. A registry keyed by the control and cleaned on removal would lose the action; a registry keyed by a command id or
the text would run the action of another item.

- Handling: the action is a property of the item, never keyed by id or text, and nothing removes it when the item leaves a
  popup. Removing and inserting the same item keeps its action; a new item has none until it registers. A second
  registration replaces the first (the last one wins, as `AddOrUpdate` did).
- Detector: the same test removes and re-inserts the List radio during the collection and presses its access key after.

### Two menus share an item text

Failure mode: File and View each have an item with the text `S&mall Icons` (in the host seam). An access key search by text
or one shared per-text table runs the action of the other menu.

- Handling: the lookup is by the item the key resolved in the open popup, which is per control; two controls with the same
  text hold two holders. The mnemonic search itself already looks only at the open popup (see the keyboard section).
- Detector: the same test presses File, then M, and View, then M, and checks the File entry wrote its own status text and did
  not change the view mode, and the View one changed the mode and did not write the File text.

### Focus after a mnemonic command stays on the menu bar

Failure mode: `ClassicMenuKeyboard.InvokeLeaf` ended menu mode and dropped the element that had the focus before the
bar was activated. Escape restores that element (`Deactivate`); a command did not, so after Alt+V and an access key the
focus stayed on the View menu bar item and the arrow keys moved between menus instead of acting on the list or tree.
Win32 gives the focus back to the window that had it before the menu was entered, for a command and for Escape alike.

- Handling: `InvokeLeaf` keeps the saved focus element, collapses the popup as before, and queues one task that first
  focuses the saved element (programmatic focus, as `Deactivate` does) and then runs the action, so a command that sets its
  own focus (a dialog, the address bar) still wins. A saved element that left the tree or cannot take the focus is left
  alone (`Focus` returns false; the existing section 9 of `ui-shell.md` applies). A menu opened with the mouse is in "The focus
  stays on the menu bar after a menu opened with the mouse" below. The registry menu tests do not read the focus after a mnemonic command; the full regedit
  E2E suite is the check that nothing else moved.
- Detector: `Menus_ActionLookupSurvivesWrapperCollection` also reads the focused pane after each view mode command (it must
  be the result pane, where the focus was before Alt+V), which the console list tests used to get from a host workaround
  that is removed with this change.

### A late pointer press closes a popup the keyboard opened

Failure mode: `Console_Shell_MenuKeyboard` failed intermittently at `altFOpensFile` ("File expand state after Alt+F=Collapsed").
The test clicked a tree row and then pressed Alt+F within about a second. `ClassicMenuKeyboard` sees the key in the window
hook at once, opens the File popup and the automation peer reports Expanded; the mouse click, sent a moment earlier, reaches
the XAML input pipeline later and light-dismisses the popup. No message reaches the hooked windows when it closes, the
bar stays in menu mode (mnemonic underlines stay visible) and a second Alt+F opens the popup normally.

Measured (a 12 to 40 iteration loop of Alt+V, Esc, Esc, click the tree row, Alt+F in one running window, with a temporary
message trace in the hook that is removed): without the click, 0 of 7 Alt+F presses failed; with the click, between 1 of 6
and 25 of 40 failed, depending on the delay between the click and the key. The same loop run on a copy of the tree before
this batch (HEAD 661e0f7, built separately) failed in the same way, so the race is not caused by the Extended view, the
attached-property lookup or the focus return in `InvokeLeaf` (none of them is on this path; the loop also fails with the
Standard tab). The exact owner of the late dismissal inside XAML was not isolated; the click being the trigger was.

- Handling: a user cannot send a click and a chord a few milliseconds apart, and a popup opened by the keyboard after a
  completed click stays open. The test no longer clicks: Escape already returns the focus to the tree, so it waits for the
  tree focus and only clicks (then waits two seconds) when the focus is somewhere else. Since 0.4.2 menu mode also ends
  when a popup is closed this way (see "Menu mode stays on after a menu command").
- Detector: `Console_Shell_MenuKeyboard` (`altFOpensFile`) run five times in a row with the filter
  `Console_Shell|Console_Extended` and once inside the full suite.

## 0.4.1: keyboard state and key routing (piece P18)

Scope: the state of `ClassicMenuKeyboard` (the Alt flags, the mode, the open item) and how it routes Alt, Escape, Tab,
F6 and the letters. The router is shared by the Registry Editor, the Hub, the Services shell and the Local Group Policy
Editor, so the fix is in the shared code.

### Alt state survives deactivation

Failure mode: the Alt flag stays set when the window loses activation during an Alt chord (Alt+Tab, another app or a
dialog). The Alt key-up goes to the window that gained the focus, so the router never clears the flag. A later plain
letter then opens a menu, and the next letter runs a command: in Services, "as" ran Action > Start.

Rule: a deactivation of the top-level window (WM_ACTIVATE with the low word of wParam equal to WA_INACTIVE) clears the
Alt flag, the Alt chord flag and the flag that suppresses the next system character. The Alt branch checks the real key
state (GetKeyState with VK_MENU) first and drops the flag when Alt is not down. An Alt key-up that had no key-down in
this window does nothing.

Detector: `Menus_AltStateClearedAfterDeactivation` (tests/Bwc.E2E/Menus). It holds Alt, moves the focus to another
window of the test with Alt+Tab, releases Alt, activates the app again and types a plain letter: no menu opens.

### A letter runs an item of the closed menu

Failure mode: the stored index names the bar item that was last focused or opened by the keyboard. Right, Left or a
pointer hover can open another top-level menu, so the stored index names the closed one, and a letter searched and ran
an item of that menu.

Rule: the open top-level item is read from the UI Automation expand state of the bar items before a letter is matched
or a popup is closed. The stored index is only the focus index.

Detector: `Menus_LetterAfterRightRunsItemOfNewMenu` (tests/Bwc.E2E/Menus). Alt+F opens File from the keyboard, Right
opens Edit, and N expands Edit > New.

### Escape in a submenu leaves the menu mode

Failure mode: Escape in an open submenu switched the router to bar mode, although only the submenu closed and the
parent popup was still open. The next letter then went to the bar, not to the popup.

Rule: Escape while a submenu of the open popup is expanded is passed on, so XAML closes the submenu, and the router
stays in popup mode. Escape in a top-level popup still returns to the bar, and Escape on the bar still deactivates.

Detector: `Menus_EscapeInSubmenuKeepsParentPopup` (tests/Bwc.E2E/Menus). Alt+E, N, Escape: Edit stays open and N
expands New again.

### Tab or F6 from the bar leaves the menu mode on

Failure mode: Tab and F6 from the menu bar moved the focus out of the bar, but the router stayed in bar mode, so a
plain letter opened a menu.

Rule: on Tab or F6 in bar mode the router goes idle and hides the mnemonic underlines. It does not restore the saved
focus, and the key does its normal work. XAML handles Tab before a window message exists, so the router also goes idle
when the focus has left the bar items and no popup is open.

Detector: `Menus_TabOrF6FromBarGoesIdle` (tests/Bwc.E2E/Menus). Alt tap, then Tab, then Alt tap, then F6, each followed
by a plain letter: no menu opens.

### AltGr is taken as Alt

Failure mode: AltGr arrives as Ctrl+Alt. The Alt key-down set the Alt flag, so the Alt key-up toggled the menu bar, and a
letter that follows opened a menu.

Rule: an Alt key-down while Ctrl is down does not set the Alt flag, and a key with Ctrl down is not an Alt chord.

Detector: `Menus_AltGrDoesNotActivateMenuBar` (tests/Bwc.E2E/Menus). Ctrl+Alt tap, then a plain letter: no menu opens.

### Deactivation by minimize and the suppressed system character

Failure mode: the deactivation test compared the whole wParam with 0, so a deactivation by minimize (the high word
is set) kept the Alt state. Separately, the flag that suppresses the next WM_SYSCHAR was also set for a WM_KEYDOWN,
which has no WM_SYSCHAR after it, so the flag stayed set for the next system character.

A minimize that is restored at once can send no WM_ACTIVATE with WA_INACTIVE to the top-level window. The window
then gets only WM_SIZE with SIZE_MINIMIZED (wParam 1), then WM_SIZE with SIZE_RESTORED (wParam 0), then WM_ACTIVATE
active, as a trace of the hook showed. The bar stayed in menu mode, so a plain F after the restore opened File
through `TryMnemonic`. A slower restore sends WM_ACTIVATE inactive first, so the outcome depends on timing.

Rule: the low word of wParam is compared with WA_INACTIVE. The suppress flag is set only for WM_SYSKEYDOWN. WM_SIZE
with SIZE_MINIMIZED on the top-level window ends the Alt state and menu mode, as a deactivation does. That WM_SIZE
is not consumed.

Detector: `Menus_MinimizeClearsAltState` (tests/Bwc.E2E/Menus) runs the same steps twice in one session. Alt alone
focuses File, ShowWindow sets SW_MINIMIZE and SW_RESTORE, then a plain F must open no menu. The first pass restores
as soon as the window is minimized, so the restore can come before the deactivation message. Its check ids are
`menus.minimize.barActive`, `menus.minimize.minimized`, `menus.minimize.restored` and `menus.minimize.noMenu`. The
second pass waits until the window is no longer foreground before the restore, so the deactivation path is
exercised. Its check ids are `menus.minimize.deactivated.barActive`, `menus.minimize.deactivated.minimized`,
`menus.minimize.deactivated.inactive`, `menus.minimize.deactivated.restored` and
`menus.minimize.deactivated.noMenu`. The suppress-flag half has no E2E detector; it is checked by code review of
`ClassicMenuKeyboard.Handle`.

Before the fix, the fast restore kept the bar focused, so the plain F opened File and `menus.minimize.noMenu` fails
in the first pass.

## 0.4.1: access keys unique within a menu

Scope: the access keys of the items in each top-level menu of the five applications (Hub, Registry Editor, Local Group
Policy Editor, Services, Local Security Policy). A key that two items of one menu share is reached by one item only.

### Two Hub tools share a mnemonic

Failure mode: the Hub Tools menu gave each tool without an ampersand its first letter or digit, with no record of the keys
of the other tools. Two tools whose names start with L both got L (audit B4), so the letter reached only the first of
them and the second could not be reached by its key.

Rule: `WithMnemonic` records each key it picks in a set shared by the whole menu. It takes the first word initial that no
earlier tool uses, then any letter that no earlier tool uses. A name with no free letter gets no key.

Detector: `Menus_AccessKeysUniqueInEveryTopMenu` (tests/Bwc.E2E/Menus), check ids
`menus.accessKeys.hub.Tools.unique` and `menus.accessKeys.hub.Tools.keysRead`.

### Services Action commands share an access key

Failure mode: `ServicesCommands.resw` gave Stop and Restart the same key T (`S&top`, `Restar&t`), so the T of the Action
menu reached only one of them (audit V6).

Rule: each Action command has its own key: `St&op` (O), `Resu&me` (M) and `R&estart` (E). Start, Pause, Refresh and All
Tasks keep S, P, R and T.

Detector: `Menus_AccessKeysUniqueInEveryTopMenu` (tests/Bwc.E2E/Menus), check ids
`menus.accessKeys.services.Action.unique` and `menus.accessKeys.services.Action.keysRead`. Before the fix the Action
menu holds two items with T, so `unique` fails.

The test opens every top-level menu of each application, reads the access key of each item (UI Automation AccessKey,
the letter after the last plus sign), and fails on any key that two items of one menu share. `keysRead` fails when a
menu shows no access key at all, so an unreadable property cannot pass as unique. The bar itself is not checked.

## 0.4.2: the end of menu mode, the size of a popup, and the button press during Alt

Scope: `ClassicMenuKeyboard` (when menu mode ends), the popup presenter in `Themes/Dense.xaml` (a popup taller than the
screen), and `ClassicMenuMetrics` (one sizing helper for every bar popup and context menu). All five applications use
this code.

### Menu mode stays on after a menu command

Failure mode: only Escape, a letter that ran a command, a button press seen by the window hook, and a deactivation ended
menu mode. The router was not told about these three ways a popup closes:

- A command is run with the arrow keys and Enter (Alt, V, Down, Enter). XAML runs the item and closes the popup.
- A command is run with the mouse in a popup that the keyboard opened. The popup is a window of its own, so its button
  press does not reach the hooked windows.
- The popup is closed by a click outside it.

The router then stayed in popup mode with no popup open, and the focus stayed on the menu bar item. Typed letters did
nothing, Down opened the menu again, Left and Right moved along the bar, and Escape had to be pressed twice. A Win32 menu
gives the focus back to the window that had it before the menu.

Rule: when the popup of a top-level item closes, the router waits until the work that is already queued has run, and then
looks at the state. If it is still in popup mode and no top-level popup is open, menu mode ends and the underlines go
away. If the focus is still on the bar (or nowhere), it goes back to the element that had it before the bar was entered.

The ways this rule can go wrong, each with its guard:

- Left and Right close one popup and open the next. The check runs after both, so it finds the next popup open and does
  nothing (`Menus_LetterAfterRightRunsItemOfNewMenu`).
- Escape closes the popup but must leave the bar active. The hook sets bar mode when it sees the Escape, so the check
  finds bar mode and does nothing. Escape in a submenu closes only the submenu, which has no part in the check
  (`Menus_EscapeInSubmenuKeepsParentPopup`).
- A command moves the focus itself (the rename box, the splitter in View > Split, the address bar) or opens a dialog. The
  focus is then not on the bar, so it is left where it is. View > Split focuses the splitter in a queued task of the same
  low priority that was queued earlier, so it runs first.
- XAML opens the popup itself (Enter on a bar item that the hook did not see, or a pointer while the bar is active). The
  router goes to popup mode when the popup opens, not only when it opened the popup itself.
- A key arrives between the close of the popup and the queued check. Escape must not put the router in bar mode when no
  popup is open: it ends menu mode.
- The saved element has left the tree (a command replaced the list rows). `Focus` returns false and the focus stays where
  it is. Menu mode has still ended, so the letters go to the window.
- The template of a bar item is built after the router. The popup is looked up when the item is loaded, not only when the
  router is created, and the subscriptions are removed when the router is disposed.
- The popup is not found, so nothing is subscribed: menu mode never ends and no popup is sized. `MenuBarItem` has no
  public property for its popup. WinUI sets it as the `ContextFlyout` of the template part `ContentButton`; the `Flyout` of
  that button stays empty. Both features depend on it, so the popup size checks and the menu mode checks fail together
  when a later WinUI version keeps the popup somewhere else.

Detector: `Menus_ModeEndsAfterCommandByArrowsAndEnter`, `Menus_ModeEndsAfterClickOutsidePopup` and
`Menus_ModeEndsAfterClickOnItem` (tests/Bwc.E2E/Menus), and `Console_Shell_MenuCommandByArrowsReturnsFocus`
(tests/Bwc.E2E/Console). Each looks at the focused element after the command and then types a letter that opens a menu when
menu mode is still on.

### The focus stays on the menu bar after a menu opened with the mouse

Failure mode: when the popup of View opens, WinUI puts the focus on the View item of the bar, and it goes back to that item
when the popup closes. Menu mode was never on, so no element was saved, and after a command, a click outside or an access key the arrow keys
and typed letters went to the bar and not to the tree. A Win32 menu never takes the focus from the pane.

Rule: when the focus moves onto a bar item outside menu mode and not with Tab, the element that had it is saved
(`OnItemGettingFocus`). The end of the menu gives it back, by the same code as after the keyboard.

Ways the change itself can fail:

- The popup gives the focus back to the bar item before the end of the menu is seen, and the popup item is saved in place of
  the pane. Only the first element is saved, and never an item of a menu.
- A command sets the focus itself (Address Bar, Rename, a dialog) and loses it. The focus goes back only when it is still on
  the bar or nowhere.
- WinUI names the move "programmatic", also when the mouse opened the popup. A rule for moves by the pointer alone saves
  nothing (seen in the first form of this change).
- Tab moves the focus onto the bar. Nothing opens and nothing is saved, so the focus stays where Tab put it.
- The mouse goes from one open menu to the next. The menu has not ended, so the first saved element stays.
- The saved element is gone when the menu ends, for example after Refresh. `Focus` returns false and nothing else happens.

Test: `Menus_ModeEndsAfterClickOnItem`, `mouseOnly.focusBack`.

### A test clicks an item and nothing happens

Failure mode of the test, not of the product. WinUI uses one set of event data for the movement onto a menu item and for the
press, and the popup marks the movement as handled. When a press is the first event the item gets, it is taken as handled too
and the item ignores it. That needs a cursor that arrives without a movement: `SetCursorPos`, which FlaUI uses for a click,
sends none. The first opening of a menu in a session works by chance and every later one loses its first click. A mouse always
moves before it presses. Tests that click an item of a menu opened with the mouse go there with `RealMouse`
(`tests/Bwc.E2E/Harness`), which sends movements.

### A popup taller than the screen cannot be scrolled

Failure mode: the presenter template had no scroll viewer, so a popup grew with its items. With 60 favorites it was
1847 px tall, the items below the edge of the screen could not be seen, and Up from the first item moved the focus to an item off the
screen. A Win32 menu of that size gets scroll arrows. An older comment in the template says that a scroll viewer was
removed because it scrolled the first item out of view.

Rule: the items sit in a scroll viewer inside the border. It scrolls only when the popup is taller than the room it has, so
a normal popup looks and measures the same. The first item is in view when a tall popup opens, and the item that gets the
keyboard focus is brought into view.

The ways this can go wrong, each with its guard:

- A normal popup scrolls by a part of a pixel and cuts its first item, because the content is rounded up and the viewport
  is rounded down. The popup metrics and corner checks compare the item rectangles and the pixels of the normal popups.
- The scroll viewer is a tab stop or an element of the automation tree, so a screen reader reports one more level. It is
  not a tab stop, and it is in the raw view only.
- The scroll bar covers the accelerator text. It is shown only while the popup scrolls, and it lies over the right inset.

Detector: `Menus_TallPopupScrollsToTheLastItem` (tests/Bwc.E2E/Menus) opens Favorites with 60 entries. The first item is on
the screen, Up goes round to the last item and brings it on the screen, and Down brings the first one back.

### Three copies of the popup sizing

Failure mode: the Registry Editor shell, the console shell and the console context menu each had their own copy of the
code that gives every item of a popup one width and height. The copies differed: only the first watched items that become
visible or hidden, and none of them sized an item that is added after the menu is built. The Favorites popup kept the
width of its first two items, so a long favorite was cut or made one row wider than the rest, and new rows had the style
height (22 DIP, 33 px) between rows of the measured height (35 px).

Rule: one helper (`ClassicMenuMetrics.SizePopup`) sizes the items of one popup and its submenus. A bar popup is sized each
time it opens, from the items that are visible then. An item that was added, removed, hidden or shown since the last time
is counted correctly, and no visibility callback is kept.

The ways this can go wrong: an item that is added while its popup is open (the Load Hive and favorites commands close the
popup first) keeps its own size until the next open. A popup sized to a narrower width must also shrink, so the width is
set on every item and not only raised.

Detector: `Menus_FavoritesPopupFollowsItsItems` (tests/Bwc.E2E/Menus) adds a long and a short favorite in the application,
compares the rectangles of all items, removes the long one, and expects a narrower popup with equal rows again.

### A button press during Alt

Failure mode: Alt is pressed, a row is clicked, and Alt is released. The router saw no other key during the chord, so the
release activated the menu bar and took the focus from the row that was just clicked. In a Win32 window a button press
while Alt is down cancels the menu activation.

Rule: a button press anywhere in the window counts as a part of the chord, as a letter does.

Second failure mode: the release of Alt then goes on to XAML. XAML does not count a button press as a part of the chord, so
it shows its own access key boxes, and the next plain letter opens a menu or runs a command. The first version of the fix
did that: after Alt with a click, a plain F opened File.

Rule: the release is consumed after a button press, as it is after Alt alone. After Alt with a letter it still goes on,
as before; `Console_Shell_MenuCommandByArrowsReturnsFocus` types a plain letter after such a chord, and no menu opens.

Detector: `Menus_ClickDuringAltDoesNotActivateBar` (tests/Bwc.E2E/Menus). The same steps are run against the classic
Registry Editor first, and the state of its GUI thread (in menu mode or not) is the expected result.

The test clicks a row that is not selected. A second click on the selected row starts its rename after the double-click
time, and the letters that follow go into the rename box and not to the menu bar.

### A test that proves nothing when no key arrives

Failure mode: `Menus_AltGrDoesNotActivateMenuBar` passes when "no menu opens". It also passed when the window was not in
the foreground and no key reached it.

Rule: the test records that the window is in the foreground, and it ends with a plain Alt+F that must open File.
