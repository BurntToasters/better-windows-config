# Dense tree classic behavior failure modes

Scope: `src/Bwc.UI/Tree` (`DenseTree`, `TreeRowElement`, `TreeNode`, `FlatNodeList`) and the
E2E coverage in `tests/Bwc.E2E/Tree/TreeBehaviorTests.cs` and `tests/Bwc.E2E/Controls/TreeTests.cs`.
This document lists how each classic TreeView behavior (package UF5) can fail, so the tests are
written against the failure list and not against the happy path only. The geometry notes in
`tree-list.md` (row height, chevron, icon, indent) still apply and are not changed here.

Reference behavior is the Win32 TreeView used by classic regedit. Items marked "spec" were given
by the package and not yet confirmed on the classic oracle; the report for the package lists which
ones were checked on classic regedit.

## Double-click

- A double-click on the label toggles expand state once. Two single taps must still only select.
- A double-click on the chevron toggles once, not twice. The chevron handles its own double-tap so
  the row handler does not run a second toggle on the same gesture.
- A double-click on a leaf does nothing and does not move the selection away from the clicked row.
- A double-click on an unselected row selects that row first, then toggles it.
- A double-click while a chunked expand is still inserting rows cancels nothing unexpected: a
  second toggle collapses through the normal collapse path and cancels the pending chunks.
- A pointer press on a row moves XAML focus from the tree to a ScrollViewer: an outer one that wraps
  the tree, or the tree's own. The move happens after the double-tap is handled, so a double-click
  expand or collapse ends with the ScrollViewer focused. UI Automation does not expose it, so the
  tree reads as unfocused (UIA showed an InputSiteWindowClass pane) and type-ahead and arrow keys
  looked dead. Observed on the E2E run: focus was on the tree after the first double-click and on
  the ScrollViewer after the second. A keyboard collapse or expand never moved it. Fix:
  `DenseTree` answers `LosingFocus` by keeping focus on the tree when the new owner is a ScrollViewer
  that contains the tree or sits inside it. The rename box is excluded; it takes focus on purpose.

## Numpad keys (+, -, *)

- Numpad `+` (VK_ADD) expands the selected node when it has children and is collapsed. It is a
  no-op on an expanded node and on a leaf. It must not expand siblings.
- Numpad `-` (VK_SUBTRACT) collapses the selected node when it is expanded. It is a no-op on a
  collapsed node. A collapse with the selection inside moves the selection to the node.
- Numpad `*` (VK_MULTIPLY, spec: classic TreeView "expand all below") expands the selected node and
  every descendant that has children. Each level loads children lazily through the normal loader.
  It must stop cleanly when a load fails, must not leave a node expanded with no children, and must
  not block the UI thread while it walks a large subtree (chunked inserts still apply).
- The old behavior (expand every sibling of the selection) is removed. A test that presses `*` on a
  node with collapsed siblings must see those siblings stay collapsed.

## Right and Left

- Right on a collapsed node with children expands it and keeps the selection on it.
- Right on an expanded node with children moves to its first child.
- Right on an expanded node with no visible child, or on a leaf, does nothing. It must not jump to
  the next sibling, which is what the old code did when the expanded node had no visible rows.
- Left on an expanded node collapses it and keeps the selection on it.
- Left on a collapsed node or a leaf moves to the parent. Left on a root with no parent does nothing.
- Left and Right with no selection select the first row and do not throw.

## Type-ahead

- A letter selects the next visible row whose name starts with the typed prefix, searching from
  the row after the current one. Matching is case-insensitive.
- Quick typing extends the prefix ("So" then "f" selects "Software"). The buffer resets after a
  pause of 1000 ms (spec: classic incremental search timeout is about one second; measured on the
  control, not from source). A key pressed after the pause starts a new prefix.
- Typing the same letter again (and again) cycles through the rows that start with that letter.
  A repeated-letter buffer ("aa") must cycle, not match the literal "aa" prefix.
- The search wraps from the end of the list to the start.
- A prefix with no match leaves the selection where it is and does not throw.
- Control characters (Enter, Tab, Escape, Backspace) do not start or extend a prefix.
- The buffer is bounded (32 characters) so a held key cannot grow it without limit.
- While the rename box is open, typed characters go to the box and never to type-ahead.

## Horizontal scrolling

- A row whose indent plus text is wider than the viewport makes a horizontal scrollbar appear
  inside the tree. The bar must not appear when every row fits.
- The row background and the selection fill span the full content width, not the viewport width,
  so a scrolled selection is not cut off at the right edge.
- Scrolling horizontally moves the labels and the rename box together. The rename box is positioned
  in content coordinates.
- The content width is the widest row that has been realized. A row that is virtualized away does
  not hold the width; this is accepted and is what the E2E test sees for a deep path that is kept
  in the viewport.

## Rename (F2)

- F2 opens the rename box over the selected row with the whole name selected.
- Enter commits: `RenameRequested` fires once with the typed name, and the box closes.
- Escape cancels: no `RenameRequested`, and the box closes with focus back on the tree.
- Focus loss commits (classic behavior: clicking elsewhere applies the rename). It must not cancel.
- Enter followed by the focus loss that the close causes must not raise `RenameRequested` twice.
  The first commit clears the rename state before the event, so the focus loss is a no-op.
- A structural change (SetRoots, a collapse that removes the node) while renaming ends the rename
  without raising a rename for a node that is no longer visible.
- A name the user did not change raises no `RenameRequested` (see "Rename box: what counts as a change").
- An empty name is passed through; the host decides what to say.

## Expand errors

- A load that throws (access denied, a deleted key) must not crash the app and must not escape as an
  unobserved task exception.
- The failed node is collapsed again (`IsExpanded` false), its chevron shows the collapsed state, and
  no rows are inserted for it.
- `ExpandFailed` is raised with the node and the exception so the host can tell the user. A
  cancelled load (collapse during load) is not a failure and raises nothing.
- A failed load leaves `HasChildren` true, so a later Right or `+` retries the load.
- The loading state never stays on a node after the load returns, whether it succeeded, failed, or
  was cancelled.

## Performance and lookups

- Every node-to-row lookup (selection, reveal, UIA index, collapse, rename position) is O(1) through
  an index that is updated with every range insert, range remove, and reset. A linear `IndexOf` on
  the flat list is a failure.
- A node with 10,000 children expands in chunks of 500. The first page is visible within the budget
  in `TreeBehaviorTests` (2 s from the expand key to the first chunk, measured on this machine).
- Index maintenance after a chunk insert is linear in the number of rows after the insert point, and
  never re-walks the subtree.

## UI Automation

- Tree items expose `ExpandCollapse`, `SelectionItem`, and `ScrollItem`. `ExpandCollapseState` is
  `LeafNode` for a node without children, `Collapsed` or `Expanded` otherwise.
- Expanding or collapsing raises a property-changed event for `ExpandCollapseState` on the row
  peer. Selecting raises one for `SelectionItem.IsSelected` on the new row and on the old row.
- The tree control itself exposes a `Tree` control type (`DenseTreeAutomationPeer`) and the Selection
  pattern (see "What a screen reader is told about a row").
- Automation ids and names used by tests are kept: `TreeControl`, `TreeRow_<index>`, the node name
  as the item name, and `TreeRenameBox` for the rename box. A recycled row never reports the index
  it had before an insert, collapse, or scroll.
- The help text row count (`Rows=<n>;Selected=<name>`) is kept for tests. It is E2E-only.

## Keyboard navigation extremes

- Home selects the first visible row and End the last visible row.
- PageUp and PageDown move by the page size computed from the live viewport and row height. They
  clamp at both ends and do not throw on an empty tree.
- No keyboard path moves the selection while the rename box has focus.

## Enumeration errors other than access denied

Failure mode: the local tree listed no children when a key's subkeys could not be enumerated with a
Win32 error other than access denied (5) or privilege not held (1314). The remote tree reported every
code. A local node that failed in that way looked empty and had no error.

Rule: the local and remote trees treat every enumeration error the same. The load throws, the node
collapses, `ExpandFailed` raises the classic "cannot be opened" message (`MsgOpenKeyFailed`, with the
Win32 text as details), and the log line names the key and the code. The next expand retries.

Check: `Tree_EnumerationDeniedShowsCannotOpenKey` in `tests/Bwc.E2E/Editing/TreeEnumerationErrorTests.cs`
denies enumeration on a sandbox key for the current user (error 5) and checks the message and the
collapsed node. No sandbox ACE produces any other code, so the non-5 path has no automated check. It is
reviewed in `RegistryTreeSource.LoadChildren`, which now has one catch for every registry error.

## Key names "." and ".."

Failure mode: the registry lists keys named `.` and `..`. Child paths were built with
`RegistryPath.Append`, which refuses those names. The remote tree hid them. The local tree listed them
with no commands and an empty value list, because the display path of the node did not parse back to a
`RegistryPath`.

Rule: tree child paths are built with `RegistryPath.AppendEnumeratedName`, and a node's display path is
parsed back with `RegistryTreeSource.TryParseNodePath`, which also uses `AppendEnumeratedName`. A `.` or
`..` key is listed, selects, shows its values, and has the same commands as any key, locally and remotely.
User-typed paths keep using `Append`, which still refuses those names.

Check: `Editing_DotNamedKeyShowsItsValue` in `tests/Bwc.E2E/Editing/DotNamedKeyTests.cs` writes a key named
`.` with one value under a sandbox key, then checks that the tree lists `.` and the value list shows the
value after the node is selected. Remote `.` keys have no automated check. They use the same child path
and parse code, which is reviewed in `RemoteRegistryTreeSource`.

## 0.2.0: node icon, tag and CanRename (piece U1a)

Scope: `TreeNode` gains `Icon` (an `IconReference`, not limited to regedit's `IconKind`), `Tag` (an `object?` for the
tool's own model) and `CanRename` (default true). `DenseTree` consults `CanRename` before it starts an in-place rename.
Regedit sets none of the three, so its behavior must not change.

### The slow second click renames a node that cannot be renamed

Failure mode: BEH-010 arms a timer on a slow second click and starts the rename when it fires. Checking `CanRename` only
when the timer is armed misses a node whose flag turns false during the double-click time, and checking only when the
timer fires leaves a pending timer that other code treats as live.

Rule: the slow click does not arm the timer for a node that cannot be renamed, and `BeginRename` checks again when the
timer fires. Regedit nodes always pass.

### F2 and the menu start a rename the slow click would refuse

Failure mode: F2, `BeginRenameSelected` (used by Edit > Rename and the context menu) and the slow click each reach
`BeginRename`. A guard on the click path only lets F2 open the box.

Rule: the guard is inside `BeginRename`, so every path is covered, and it returns before it touches `_renaming`,
`_renameNode` or the rename box. F2 on a node with `CanRename == false` is handled (the key does not bubble) and does
nothing. Check: `Tree_CanRenameFalseIgnoresF2AndSlowClick` presses F2 and slow-clicks a node that the E2E flavor marks
as not renamable and requires that no `TreeRenameBox` appears, then does the same on a normal sibling and requires the
box, so the test cannot pass because rename is broken everywhere.

### Edit > Rename stays enabled for a node that cannot be renamed

Failure mode: the tree guard stops the box, but a host that enables Rename only from "a key is selected" shows an
enabled command that does nothing.

Rule: `DenseTree.CanRenameSelected` exposes the check. A tool whose nodes can set `CanRename` to false includes it in
its Rename enable state. The Registry Editor sets no such node, so `RegeditContext.UpdateCommandStates` is not edited in
this piece. The gpedit command piece (G2) owns that use.

### The E2E hook leaks into the ship build

Failure mode: the regedit tree never produces a node that cannot be renamed, so a black-box test needs a hook. A hook
that compiles into the ship flavor is a hidden switch for users.

Rule: the hook is inside `#if BWC_E2E` in `src/Bwc.UI/Tree/TreeNode.cs` and reads `BWC_E2E_TREE_NO_RENAME_NAMES`, a
semicolon list of node names compared case-insensitively. The constructor applies it to the real `CanRename` property,
so the test exercises the production guard. The ship flavor does not compile it. The ship build is a required check of
this piece.

### Icon and Tag on a node

Failure mode: `Icon` is a reference, not a bitmap. A node that holds an `ImageSource` ties the model to a DPI and a
thread. A `Tag` that holds a UI object keeps it alive after the node is dropped.

Rule: `Icon` is an `IconReference` (an `IconKind` or a `ModuleIcon`). `TreeRowElement` resolves it to an image at the
row's rasterization scale through `IconProvider`, so a DPI change reloads it. A null `Icon` keeps the old rule
(Computer root, then closed folder). `Tag` is never read by `DenseTree`. Check: the existing Icons and Tree suites read
the regedit icons and rows through the same path.

## 0.4.2: the place of a row at a display scale that is not a whole number

Failure mode: the tree computed the place of row i as i times the metric height (17 DIP). The layout does not place rows
there. `StackLayout` stacks the desired size of each row, and layout rounding puts that size on whole device pixels: 17
DIP is 25.5 px at 150 percent, so a row takes 26 px. The error is a third of a DIP for each row above, so it grows with
the row number.

- Down past the bottom of the pane selects a row that is completely below the pane from about row 52 on.
- Going to a key far down in a large key (row 5,000) ends about 96 rows away from it, with no selected row in view.
- The rename box covers the key above, so the user sees another key being renamed.
- The keyboard context menu opens at another row.
- At 125 percent (21 px for 21.25) the error goes the other way.
- PageUp and PageDown move one row too many and skip a row.

Rule: every step from a row number to an offset uses `ArrangedRowHeight` (`src/Bwc.UI/Theme`), the height the layout gives a
row at the scale of the window. The tree, the details list and the console list all use it. `DenseMetrics` keeps the
unrounded height, because a row must still ask for the height of the metric.

Failure mode of the rule itself: the height is computed before the control has a XamlRoot, or for the scale of the old
monitor. It is computed at each use from the current `RasterizationScale`, and nothing keeps it.

Check: `Tree_SelectedRowStaysInViewAtTheEndOfALongMove` presses Down 120 times in a key with 300 children, then End,
PageUp and PageDown, and compares the rectangle of the selected row with the rectangle of the tree after each step.
Then it opens the rename box and the keyboard menu and compares their place with the row. It works at any scale and proves
the rule at 125, 150 and 175 percent; at 100 and 200 percent a row has whole pixels and the check passes either way.
`Tree_*` checks that read only the name of the selected row are not enough: a realized row can be off screen.

## 0.4.2: Rename box: what counts as a change

Failure mode: the commit raised `RenameRequested` for every close of the box, and the host compared the text of the box
with the stored name. The box is a single-line text box, which cannot hold a line break: for a key named `a`, line break,
`b` it holds only `a`. F2 and Enter, or a slow second click and a click elsewhere, renamed that key to `a`, although the
user typed nothing. A name that starts with a line break gave the "name is empty" message.

Rule: the box keeps the text it holds right after it was filled. A commit raises `RenameRequested` only when the text is
different from that copy. The comparison is ordinal, so a change of case is a change.

Failure modes of the rule: the copy is taken from the node name and not from the box, so the comparison fails for the same
names again; the copy of an earlier rename is kept, so the next real rename is dropped; a commit that raises nothing leaves
the box open or the keyboard focus nowhere. The box closes and gives the focus back in the same way for both outcomes.

Check: `Tree_RenameBoxLeavesAnUnchangedNameAlone` (a key with a line break in its name, F2 and Enter, then F2 and a click
elsewhere; the key keeps its name; then a real rename of another key still works).

### The right-click menu of the rename box commits the name

Failure mode: focus loss commits the rename, and the edit menu of the box takes the focus when it opens. A right click in
the box to use Paste renames the key to the half typed text before a menu item is chosen.

Rule: the focus loss is ignored while the edit menu of the box is open. When the menu closes, the box has the focus again
and the edit goes on. When the focus went somewhere else, the name is committed then.

Check: `Tree_RenameBoxStaysOpenWhileItsMenuIsOpen`.

## 0.4.2: a key that another program created after the level was read

Failure mode: `TreeNode` reads its children once. A key created later is not in the list, so the address bar, a favorite
and Find cannot reach it although it exists.

Rule: `TreeNode.ReadMissingChildAsync` looks for a child by name and reads the level again once when it is missing. Ways
this can go wrong, and the rule for each:

- The reload replaces the node objects. Expanded branches, the selection and the rename box point at nodes that are no longer
  in the tree. Loaded nodes stay the same objects; only new names are added, in the order the loader gives.
- A key that was deleted meanwhile is dropped from the level while its row is on screen, so rows and nodes disagree. A
  loaded node is never removed. F5 does that.
- Every miss costs a full read of a large level. The level is read only when the name is missing, once for a call.
- The loader fails or is cancelled in the middle. The level stays as it was and the error goes to the caller.
- A node with no child so far had no chevron. When a child is found, `HasChildren` turns true.
- The new child shows in a list of visible rows that was built before. The rows are built from the nodes at the next
  `SetRoots` or expand; the caller that goes to the key calls `SetRoots` already.

Check: the address bar test of the Registry Editor (load the parent, create the key from the test, type the path).

## 0.4.2: an expand that is still loading when the roots are set again

Failure mode: an expand marks the node expanded before its children are read. `SetRoots` (the address bar, Find, F5) cancels
the load, and the node stays marked expanded: an open chevron with nothing below it, and Right does nothing.

Rule: a node whose load is cancelled before it has children is collapsed again. A node whose children are loaded and whose
rows were still being inserted stays expanded, because `SetRoots` shows all of its children.

Failure modes of the rule: a node the user collapsed and expanded again in the meantime is collapsed by the end of the first
load. The state is set when the load is cancelled, not when it ends.

The same picture with another cause: the chevron was drawn when the key had a subkey, the subkey was deleted, and the load
ends with no children. The node loses its chevron and is not expanded.

Check: `Tree_ExpandCancelledByNavigationIsCollapsedAgain` with `BWC_E2E_TREE_SLOW_LOAD_NAMES`, an E2E-only list of
`name=milliseconds` that delays the child load of a node. The ship flavor does not compile it.

## 0.4.2: Alt with an arrow key

Failure mode: the tree handled Left, Right and Down also with Alt down. Alt+Left with nothing to go back to is not used by
the window, reaches the tree, and collapses the node or selects its parent.

Rule: the tree ignores every arrow key while Alt is down and does not mark it handled, so the window can still use it. The
details list has the same rule.

Check: `Tree_AltWithAnArrowKeyChangesNothing`, `List_AltWithAnArrowKeyChangesNothing`.

## 0.4.2: what a screen reader is told about a row

- A row named no container, so a client could not go from the row to the tree. It names the tree now, and the tree has the
  Selection pattern: one selected item, also when its row is scrolled out of view.
- A row gave no level, position or size of its set, so a screen reader could not say how deep a key is. The level starts at
  1 for the root. The position and the size come from the children of the parent node, not from the rows on screen: a key
  with 10,000 children has 10,000 rows of which about 50 exist. The position is stored in the node, because a search in the
  parent for each row would make a scroll through a large key slow.
- The selection event was raised when a row element was filled, so scrolling the selected row out of view and back told the
  client that it was selected again. It is raised only when the selection changes. A row that does not exist yet when it is
  selected (End, PageDown) raises it as soon as it is on screen.

Check: `Tree_ExposesExpandSelectionScrollNamesAndHives`, `Tree_SelectionEventsFollowTheSelection`
(`docs/failure-modes/accessibility.md` section 1.5).
