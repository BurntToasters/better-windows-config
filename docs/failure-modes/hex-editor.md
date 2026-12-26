# Hex editor failure modes

Scope: the editable `HexEditor` in `src/Bwc.UI/Hex`, the new `HexEditorDialog` in
`src/Bwc.UI/Dialogs/HexEditorDialog.cs`, the `DetailsList.RowActivated` event, and the
double-click value editing wiring in `src/Bwc.Regedit`. The read-only viewer is another control:
`hex-viewer.md` is about `HexViewerDialog`; this document covers the edit path and the
places where it can disagree with the user's intent.

## Read-only versus edit

### Default state

`HexEditor.IsReadOnly` defaults to true: no key, paste, delete, or character input changes the
snapshot. `HexEditorDialog.SetValue` sets `IsReadOnly` to false before the data and is the only host.
View > Display Binary Data uses its own list and not this control (`hex-viewer.md`).

### Edit path does not reach the registry by itself

The editor owns a private copy of the bytes. Every accepted change changes only that copy. The registry is
written by the host after the dialog returns `Accepted == true`, using `RegistryStore.SetValue` with the
original raw type. Canceling, Escape, closing the window, or losing focus to another application leaves the
registry untouched.

### Oversized or zero-length values

`SetData` copies the incoming memory into one `byte[]`, so memory stays O(n). A zero-length value
has zero rows but one append position at offset 0. Typing a hex pair or an ASCII character there
appends the byte, as classic regedit does. Delete does nothing. A value that is not
a multiple of eight has a short final row; cells past the length are never selectable and edits
clamp to the last real byte.

## Selection and nibbles

### Selection is byte based

Selection is one contiguous range of byte offsets. Clicking the hex or ASCII column selects one
byte. Shift click extends from the anchor. Arrows move one byte, Up and Down move eight bytes (one row),
Page Up and Page Down move one visible page, Home and End move to the start and end of the current
row, and Ctrl+Home and Ctrl+End move to the first byte and to the end. Space moves one byte forward in the
hex column. Ctrl+A selects every byte. A selection that is longer than the data is clamped. The caret can
also stand behind the last byte, see "The caret never gets behind the last byte" below.

### Nibble state

The editor does not paint a separate nibble selection. Instead it tracks whether the next typed
hex digit belongs to the high or low nibble of the selected byte. The first digit replaces the high
nibble and clears the low nibble, and the second digit writes the low nibble and advances to the
next byte. Moving the selection, clicking, deleting, pasting, and `SetData` reset that state to the
high nibble. This is why typing `AA` at offset 0 produces `AA` and leaves the caret on byte 1,
not a shifted or partially updated byte.

### Editing a multi-byte selection

A digit or a character typed over a range of two or more bytes removes the range and puts one new byte in its place, in
both modes, as classic does. The nibble rules apply to the new byte. One selected byte is the caret of BWC and not a range,
so typing there follows the mode. See "Typing over a selection keeps the rest" below.

### Column focus determines the character meaning

A click in the hex column puts character input in hex mode. A click in the ASCII column puts
character input in ASCII mode. In hex mode only `0` to `9`, `a` to `f`, and `A` to `F` are accepted.
In ASCII mode characters 32 through 126 are written as one byte; other characters are ignored. The
same physical key can therefore mean `0x0A` or the letter `A` depending on where the user clicked.

## Insert and delete

### Overwrite versus insert

Overwrite is the default. Insert mode inserts a zero byte before applying the high nibble, or
inserts the ASCII byte, which grows the buffer and shifts the remainder right. The Insert key
toggles the mode when editable and no Ctrl, Shift, or Alt is down. Insert mode is kept by `SetData`.
A new dialog creates a new editor, which starts in Overwrite. Typing into an empty buffer or past the
last byte appends in both modes.

### Append position

Completing a byte on the last offset moves the caret to the append position: offset equal to the
length, with no selection. Typing there appends a byte. The keys and a click reach it too, see "The caret
never gets behind the last byte" below.

### Paste in overwrite mode

Overwrite-mode paste writes the pasted bytes over the bytes starting at the caret and grows the
buffer past the end when needed. A range of two or more bytes is replaced by the pasted bytes in both modes. Insert-mode
paste also replaces the one byte of the caret. The caret goes behind the pasted bytes, and nothing stays selected.

### Delete and Backspace

Delete removes the selected bytes. With no selection, Delete removes the byte at the caret.
Backspace with a single selected byte, the normal caret state, removes the byte before the caret,
as classic regedit does. Backspace with a multi-byte selection removes the selection. Backspace at
the append position removes the last byte. Removing the last remaining byte leaves an empty buffer
and a cleared selection. Every deletion clamps the caret to the new length.

### Row count changes

Overwrite edits keep the row count stable. Insert and delete can change the row count, so the
repeater source is rebuilt with the new row index count. Realized row elements are detached first
so a recycled row cannot show bytes that belong to the old length. The rebuilt rows still read
from the same single buffer, so memory remains O(n) and no element is created per byte.

## Clipboard

### Copy format

Ctrl+C copies the selected bytes as uppercase hexadecimal pairs separated by one space, for
example `00 01 02`. The text is the single clipboard format in this batch; a separate binary
stream format is not provided. Copy does not change the selection or the data. If another process
holds the clipboard, the failure is caught and reported through the help text of the E2E build, and the
selection remains usable.

### Paste format

Ctrl+V accepts hexadecimal text with optional spaces and commas. Every remaining character must be
a hex digit; otherwise the paste is ignored and the help text records an invalid clipboard. If
overwrite mode writes the bytes over the buffer from the selection start or caret and appends past
the end when necessary. Insert mode removes any selection and inserts the bytes, shifting the
remainder right. The digits must come in pairs: an odd count is refused with no change, as other
invalid text is.

## Registry integration

### Type preservation

The host reads the raw value, keeps `RegistryValueInfo.Type`, and writes with
`RegistryStore.SetValue(key, rawName, originalType, data)`. It does not call `SetBinary`, so a
REG_NONE value stays REG_NONE and an unknown type keeps its numeric type even though the editor
shows only bytes. Accepting without changing a byte writes the same bytes back with the same type.

### Double-click target

`DetailsList.RowActivated` is raised by a double tap on a realized details row, after the row has
become the single selection. Header clicks, the rename box, and multi-selection gestures do not
raise it. The registry host ignores the event when not exactly one value row is selected. String,
expandable string, DWORD, QWORD, and multi-string values open their own editors. REG_BINARY, REG_NONE,
DWORD big endian, link, and unknown raw types open the hex editor. The three resource types open their
read-only viewers (`resource-values.md`).

### Value deleted under the dialog

The dialog owns a snapshot. If another process deletes the value while the dialog is open, the
snapshot stays editable and accepting writes the value back with the original type, recreating it.
If the value is already missing when the host reads it, the host shows the standard QueryValue
error with Win32 error 2 and opens no dialog. The list is not changed by a failed read.

### Save failure and access denied

Reading or writing can fail with `RegistryOperationException`, including access denied. The host
catches it around the background read and around the write, shows the standard registry error
dialog with operation, path, and Win32 code, and does not refresh the list. A write that fails
after the dialog closes cannot be undone from the dialog; the user sees the error and the old
registry value remains. The host never writes partially and never falls back to REG_BINARY.

### Modal owner and focus

`HexEditorDialog` is a `ClassicDialog`, so it disables the owner, centers over it, and
restores it on close. If the owner handle is missing or another modal is already open, the host
logs and returns without showing a window. Escape cancels. Enter presses OK, also from the hex area: OK is the
default button of RT_DIALOG 103, and the hex editor does not use the Enter key. A held Enter that opened the dialog
presses nothing. Focus returns to the details list after the dialog closes only when the host actually showed it.

### Dialog state

The classic dialog has no status line, and BWC adds none. The E2E build writes the length, the selection,
the mode and the clipboard state to the UIA help text of the editor. A ship build writes no
help text, because a screen reader would read it aloud. `SetData` clears the selection.

## UIA and recycling

### Row peers

The editor peer exposes Grid with one row per eight bytes and ten columns: the offset, eight byte cells, and the
ASCII cell. Its Value is all bytes as hex text. Only realized rows have row peers, row automation ids are
recomputed from the element index on prepare, and the row name is the current row text. An edit refreshes the
realized row text in place. Insert or delete rebuilds the row source, which detaches the old elements, so a
stale row cannot keep the old offset or bytes. The E2E help text keeps the
`Length=...;SelectedOffset=...;SelectedLength=...` prefix and adds `Mode=...` and `ReadOnly=...` for tests.

### Focus during edits

The editor keeps focus while typing. Rebuilding the repeater on insert or delete does not move
focus to another control. Clicking a row still focuses the editor before applying the selection,
so the first typed character after a click is not lost.

## Classic layout (UF7)

Classic Edit Binary Value (RT_DIALOG 103) shows eight bytes per row. The offset column shows four
hex digits (`0000`, `0008`, ...), and each row is the hex pairs followed by the ASCII column.

### Offset column clipped

The offset column is sized for four hex digits, and the text is `X4`. An offset above `FFFF` needs
more digits, so the column grows to fit the digits the current length needs and is never clipped.
Test: none by name. `UpdateColumns` holds the rule; no E2E check reads an offset above `FFFF`.

### Row width not eight bytes

`BytesPerRow` is 8. A 16-byte row would make the offsets and the ASCII column disagree with the
classic dialog. Test: none. `hexedit.dialog.content` checks only the start of row 0, not the width.

### Append at the end

Typing or pasting at the end of the buffer appends. In overwrite mode the caret after the last byte
is not an overwrite target, so the append inserts; in insert mode it inserts too. Test:
`HexEditingFixes_TypeBackspaceAndPasteUseRealKeys` (check `hexfix.append`).

### Editing an empty value

An empty value has no row. Typing a hex pair into an empty value appends one byte, and paste
appends too. Failure mode: the first typed digit is dropped, so the user cannot enter any byte
without a clipboard. Test: `hexfix.empty` in `HexEditingFixes_TypeBackspaceAndPasteUseRealKeys`.

### Typing past the last byte

Failure mode: after the last byte is completed, the caret clamps to that byte, so the next typed
pair overwrites it and the value can never grow by typing. Test: `hexfix.append` in
`HexEditingFixes_TypeBackspaceAndPasteUseRealKeys`.

### Backspace removes the byte under the caret

Failure mode: a single selected byte was treated as a selection, so Backspace removed the byte
under the caret instead of the byte before it. Test: `hexfix.backspace` in
`HexEditingFixes_TypeBackspaceAndPasteUseRealKeys`.

### Paste in overwrite mode inserts

Failure mode: overwrite-mode paste removed the selection and inserted, so the bytes after the
caret shifted right instead of being replaced. Test: `hexfix.paste` in
`HexEditingFixes_TypeBackspaceAndPasteUseRealKeys`.

### Shift selection and mouse selection

Shift+Left, Shift+Right, Shift+Up, Shift+Down, and a shift-click extend the selection from the
anchor. A drag and a shift-click select the same range. The rule is held by `OnKeyDown`, `HandleBytePressed` and
`HexEditor.Drag.cs`. Tests: `hexfix.replace` sends Shift+Right, `hexfix.shiftleft` and `hexfix.shiftend` the other keys, and
the drag cases are in "A drag selects nothing" below. No test sends a shift-click.

### Copy and paste of hex text

Ctrl+C copies the selection as hex pairs separated by spaces. Ctrl+V reads hex pairs from the
clipboard and ignores separators. Text that is not hex is not pasted, and the clipboard issue is
reported in the status, not in the value. Test: the copy format is checked by
`HexEditing_EditsCancelsAndCopies` (`hexedit.clipboard.original`, `hexedit.clipboard.afteredit`);
the paste by `hexfix.paste`.

### Backspace and Delete

Delete and Backspace follow the rules in "Delete and Backspace" above, with the offset column
kept at its width. Test: `HexEditing_EditsCancelsAndCopies` (check `hexedit.insert.delete`).

## Edit fixes (0.4.1)

### Delete of the last byte

Failure mode: Delete or Backspace removed the last byte, and the caret clamped to the new last byte,
so the next typed pair overwrote that byte instead of appending. When the removed range ends at the
end of the value, the caret now goes to the append position; otherwise it goes to the start of the
range. Test: `HexEditingFixes_TypeBackspaceAndPasteUseRealKeys` (check `hexfix.delete`).

### Cut when the copy fails

Failure mode: Cut deleted the selection even when the copy to the clipboard failed, for example when
another process held the clipboard, so the bytes were lost and nothing was copied. Cut now deletes
only after the copy succeeds, and the selection stays when the copy fails. Test: `hexcut.blocked` and
`hexcut.free` in `HexCutTests`. The test process holds the clipboard open with `OpenClipboard`, so the
editor's copy fails and the help text reports `Clipboard=unavailable`; the bytes must then equal the
original on OK. A second dialog with the clipboard free proves that Cut still removes and copies.

### Insert-mode paste of a block

Failure mode: an insert-mode paste inserted one byte at a time, and each insert copied the whole
buffer, so a large paste was quadratic and blocked the UI. The block is now inserted with one resize
and one shift, with the same bytes and the same caret. Test: `hexfix.insertpaste` in
`HexEditingFixes_TypeBackspaceAndPasteUseRealKeys`.

### Backspace on a half-typed byte

Failure mode: after the high digit of a byte was typed, Backspace removed the byte before the caret,
so a byte the user did not touch was lost, and the half-typed byte stayed changed. Backspace now
drops the typed digit and restores the byte's value from before the first digit. A byte that the digit
itself added goes away again, see "Backspace on a half-typed byte that the digit added" below. Test:
`hexfix.halfbyte` in `HexEditingFixes_TypeBackspaceAndPasteUseRealKeys`.

### Odd number of digits in a paste

Failure mode: a paste of an odd number of hex digits, such as `ABC`, dropped the last digit without a
word. The whole paste is now refused with no change, and the help text records `Clipboard=invalid`.
A trailing zero nibble was rejected: it would be a value the user did not type. Test: `hexfix.oddpaste`
in `HexEditingFixes_TypeBackspaceAndPasteUseRealKeys`.

### Insert key with a modifier

Failure mode: Ctrl+Insert, Shift+Insert, and Alt+Insert toggled Insert mode, so a copy shortcut
switched the editor into insert mode. Insert now toggles the mode only when no Ctrl, Shift, or Alt is
down. Test: `hexfix.insertkey` in `HexEditingFixes_TypeBackspaceAndPasteUseRealKeys`.

### Hex grid GetItem for a missing cell

Failure mode: `HexEditorAutomationPeer.GetItem` returned the grid peer itself for a row or column that
does not exist, where the grid contract wants null, so a client read the grid as a cell. It returns
null now, as `DetailsListAutomationPeer.GetItem` does (`list.md`, section 12). A row in range still
returns a cell, realized or not. Test: none; no E2E check calls `GetItem` with an out of range index.

## Classic measurement (0.4.2)

Measured on classic regedit 10.0.26100 with real keys, one registry value per row, the caret read with
`GetGUIThreadInfo`, and the value read back after OK. The caret stands between two bytes in classic. `^` marks it.

| Value | Keys | Caret | Value after OK |
| --- | --- | --- | --- |
| `11 33` | End, Right, `44` | `11 33 ^` after End, Right does not move it | `11 33 44` |
| `11 33` | Ctrl+End, `44` | `11 33 ^` | `11 33 44` |
| `11 33` | Right, Right, `4`, Backspace | `11 33 ^` | `11 33` |
| `11 33` | Right, Right, `4`, Backspace, Backspace | `11 ^` | `11` |
| `11 33` | `4`, Backspace | `^ 11 33` | `11 33` |
| empty | `5`, Backspace | `^` | empty |
| `11 33` | Ctrl+End, Delete | `11 33 ^` | `11 33` |
| `11 33` | Ctrl+End, Backspace | `11 ^` | `11` |
| `11 33 55` | Ctrl+End, Shift+Left, `44` | `55` selected | `11 33 44` |
| eight bytes | Down, `44` | behind the eighth byte | nine bytes, `44` last |
| ten bytes | Down, Down, `44` | in front of the ninth byte, the second Down does nothing | `44` in front of the ninth |
| ten bytes | Right five times, Down, `44` | behind the tenth byte | `44` last |
| `11 33` | click right of `33`, `44` | `11 33 ^` | `11 33 44` |
| `11 33` | `44` | in front of `11` | `44 11 33` |

Two differences stay:

- Classic always inserts and has no Insert key (last row). BWC opens in overwrite mode, see "Overwrite versus insert". The
  caret of BWC is a selected byte, and typing overwrites that byte.
- Classic opens with the caret in front of the first byte, so the first Right passes that byte. BWC opens with no byte
  selected, and the first Right selects the first byte. Typing right after the dialog opens goes to the first byte in both.

### The caret never gets behind the last byte

Failure mode: the keys and the mouse stopped at the last byte, so a byte could be added there only by typing the
last byte again. In insert mode the new byte went in front of the last one. Classic reaches that place (table
above). When the editor is editable:

- End on the last row, Ctrl+End, Right from the last byte, Page Down, and a click behind the last byte put the
  caret at the append position. End on another row stays on the last byte of that row.
- Down goes to the same column of the next row, to the append position when that row is too short, and nowhere when
  there is no next row. A full last row has the append position as its next row.
- Shift with a key never selects past the last byte. Shift+Left from the append position selects the last byte.
- Delete at the append position does nothing. Backspace removes the last byte.
- A read-only editor stops at the last byte, because nothing can be added there.

Ways the change itself can fail: the caret at the append position is invisible, because no byte is selected (a thin
line shows it, also after a full row and in an empty value); the scroll target is a row that does not exist; Shift
with a key selects a byte past the end.

Tests: `hexfix.ctrlend`, `hexfix.endkeys`, `hexfix.rightkey`, `hexfix.downkey`, `hexfix.fullrow`, `hexfix.homefromend`,
`hexfix.shiftleft`, `hexfix.shiftend`, `hexfix.clickbehind`, `hexfix.appenddelete` and `hexfix.caretline` in
`HexEditingFixes_TypeBackspaceAndPasteUseRealKeys`. Four older cases pressed Ctrl+End to reach the last byte
and asserted the old stop: `hexfix.append`, `hexfix.backspace`, `hexfix.delete` and `hexfix.halfbyte`. They press Left
after Ctrl+End now, and their expected bytes stay the same.

### A click on a byte does nothing

Failure mode: a row has no background, its cells have none either, and its texts ignore the mouse. XAML then finds
nothing under the pointer, so a click on a byte that is not selected never reaches the row. The rows of the lists have a
transparent background for this reason. Tests: `hexfix.clickbyte`, `hexfix.clickcharacter` and `hexfix.clickbehindtext`
in `HexEditingFixes_TypeBackspaceAndPasteUseRealKeys`.

### Backspace on a half-typed byte that the digit added

Failure mode: a digit typed at the append position, into an empty value, or in insert mode adds a byte.
Backspace took the digit back and left the added byte as `00`. The next Backspace then removed the byte before
it, which the user had not typed. With `11 33`, the keys `4`, Backspace, Backspace gave `11 00`, and OK saved
it. Backspace now removes the byte that the digit added, and the caret returns to where it was. Tests:
`hexfix.halfappend`, `hexfix.halfappend2`, `hexfix.halfempty` and `hexfix.halfinsert` in
`HexEditingFixes_TypeBackspaceAndPasteUseRealKeys`.

### Typing over a selection keeps the rest

Failure mode: a digit typed over several selected bytes changed only the first of them, and an overwrite-mode paste wrote over
as many bytes as the clipboard had. The other selected bytes stayed in the value, and OK saved them. Every Windows edit field
and classic (table above, `55` selected) replace the selection. The range is now removed before the new byte goes in.

Ways the change itself can fail: the whole value is selected and the buffer is empty for a moment; Backspace after the first
digit brings the replaced bytes back or leaves a `00`; the row count changes and the rows are not rebuilt; the pasted bytes
stay selected, so the next digit replaces them. The last one was the state after a paste before this change.

Tests: `hexfix.replace`, `hexfix.replaceinsert`, `hexfix.replaceall`, `hexfix.replacehalf`, `hexfix.replacepaste` and
`hexfix.replacetext` in `HexEditingFixes_TypeBackspaceAndPasteUseRealKeys`.

### A drag selects nothing

Failure mode: a press selected one byte and the movement of the mouse was ignored, so a range could be selected only with
Shift. The editor now captures the mouse at the press and extends the selection to the byte under the pointer. The column of
the press decides whether bytes or characters are selected. A pointer above or below the editor scrolls it, also while the
mouse rests. A finger scrolls the editor and selects nothing.

Ways the change itself can fail: the row that got the press is recycled by the scroll and the drag ends; the button is
released outside the window and the next movement goes on with the selection; the dialog closes during a drag and the timer
goes on; a click with a small movement in the same byte selects a range; a drag past the end selects a byte that is not there.

A second fault was in the first form of the change: the row under the pointer was the offset divided by the height a row asks
for. The layout puts that height on whole pixels (`docs/failure-modes/tree.md`, "the place of a row at a display scale that is
not a whole number"). With a text size of 110 percent at a scale of 125 percent a row asks for 22.5 px and gets 23, so at row
100 a drag selected bytes two rows below the pointer, and at row 500 eleven rows. The line behind the last byte, the scroll to
the caret, PageUp and PageDown, and the menu of Shift+F10 had the same error. All of them use `ArrangedRowHeight` now. No test
sees it: at a text size of 100 percent a row is a whole number of pixels at every scale Windows offers, and the text size of
Windows is not changed by the tests.

Tests: `hexfix.drag`, `hexfix.dragback`, `hexfix.dragrows`, `hexfix.dragtext` and `hexfix.dragscroll` in
`HexEditingFixes_TypeBackspaceAndPasteUseRealKeys`. Not tested: a release outside the window, a pen, and a closed dialog
during a drag.

The test itself can fail to drag: `SetCursorPos`, which the mouse helper of FlaUI uses, moves the cursor and sends no movement
to the window while the button is down, so the editor sees a press and a release in one place. The drag cases use
`RealMouse` (`tests/Bwc.E2E/Harness`), which sends input events.

### A text size change while the dialog is open

Failure mode: the width of a character was measured once, when the editor was created. XAML text grows with the
Windows text size, so after a change the digits were cut or ran into each other, while only the row height
followed. The widths are measured again when the text size changes and when the editor returns to the window.
XAML applies the new size on its own schedule, so the editor measures once more after the pending layout work.
Test: none. The E2E factor changes only the BWC layout and never the XAML text, and the real setting belongs to
the user. Check it by hand: open Edit Binary Value, set the text size to 150 percent, and compare the columns.

### A screen reader hears nothing

Failure mode: the focus stays on one element while the caret moves or a byte changes, and the editor raised no
UI Automation event, so nothing was read. The editor now raises a notification:

- a caret move gives the offset and the byte, for example `0001, 42`; a range gives its first and last offset, `0000-002F`;
  the append position gives its offset only;
- a typed digit or character gives the offset and the new byte;
- the row peer raises the selection event when the caret enters another row.

Nothing is built when no UI Automation client has asked for the editor's peer.

Failure mode: the editor reported its Value as writable (`IsReadOnly` false) while `SetValue` did nothing, so a client got
no error and no change. The Value is reported as read only. The bytes are changed with the keyboard and the menu.

Tests: `a11y.hex.value-readonly`, `a11y.hex.announce-move`, `a11y.hex.announce-range`, `a11y.hex.announce-edit`,
`a11y.hex.announce-append` and `a11y.hex.row-event` in `HexAccessibilityTests`. What Narrator says was not heard.

## Double-click on a selected value row

The double-click path is `DetailsRowElement.OnDoubleTapped`, then `DetailsList.RowDoubleTapped`,
then `ValueCommands.ActivateValue`, which opens the hex editor for a binary value. A user who
double-clicks a selected binary row must get the editor every time. These are the ways it can fail.

### A list rebuild between the two presses

`SetRows` calls `ResetRows`, which clears the selection and recycles every row element
(`ItemsSource` is set to null and back). If a load finishes while the user's two presses are
pending, the second press is hit-tested on a different element. The gesture then does not complete
as a double tap, and the element that took the first press is detached (`Owner` is null) and
ignores the event. Rule: a rebuild that arrives between the presses does not lose the double tap
of the row that is still under the pointer at the second press.

### A double tap that is not a double tap

The second press comes after the system double-click time, or farther from the first press than
the system double-click distance (SM_CXDOUBLECLK, scaled by DPI). A user does not see this, and
the check must not rely on it. FlaUI sends its two presses back to back, so a missed double tap
from a slow input is a test fault, not a product fault.

### The click lands somewhere else

Another window covers the row at the click point, the row has no clickable point because it is
scrolled out, or the cursor is over the title bar. The presses then never reach the row. A check
that reports only "opened=false" hides which of these happened. Rule: the double-click is sent only when the app is foreground and UI Automation finds the row
or one of its children at the click point. The check waits up to five seconds for that. The
result names what was at the click point when the wait ended. The editor must still open after the
double-click; the precondition does not excuse a lost double tap.

### A gate drops the activation

`ValueCommands.ModifyValueAsync` returns without a dialog when another modal is open
(`DialogOpen`), when the window handle is not attached, or when the selection is no longer the
activated row. `StartCommand` drops the command while a registry write runs. A user sees nothing.
Rule: the gates only protect a real modal or a real write. A double-click on a single selected row
with no modal and no write opens the editor.

### Evidence in the check

`hexedit.dialog` records the click target and the list trace from the `BWC_E2E` build: the number of
row presses, the double taps the rows received, the outcome of the last double tap (opened, ignored
with its reason, or detached), and the number of row rebuilds. A failed open names its cause in the
result file.

## E2E and cleanup

### Editing test

The HexEdit test seeds `HKCU\Software\BWC-E2E\<runId>` with a binary value `0x00` through `0x2F`
and a string value, launches the published application with an isolated data root, navigates to
the key, and double-clicks the binary row. It edits the first bytes, accepts, verifies the bytes
and the REG_BINARY type through Win32, then reopens to change the length in insert mode and cancels
to prove the registry is unchanged. It reopens for Ctrl+A and Ctrl+C, and records the clipboard
check as informational when another process holds the clipboard. Escape must return focus to the
list.

### Cleanup

The test removes only the run subtree and its scoped data root, and disposes the application
session in a finally block. The shared assembly cleanup removes the empty `HKCU\Software\BWC-E2E`
parent when possible. No test writes to HKLM or to another user's hive.
