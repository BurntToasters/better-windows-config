# Binary Data viewer failure modes

Scope: `HexViewerDialog` in `src/Bwc.UI/Dialogs/HexViewerDialog.cs` (Binary Data, RT_DIALOG 2021), the View > Display
Binary Data command in `src/Bwc.Regedit`, and the tests `HexViewerTests` and `BinaryViewerTests`. The viewer never writes
to the registry. It is a list of text lines and does not use the `HexEditor` control. Edit Binary Value, which uses it, is in
`hex-editor.md`. Until 0.4.2 this document described an earlier viewer that was built on that control.

## Rows and formats

### A row does not match classic

A line holds an offset of at least four hex digits, two spaces, and 16 bytes. The Byte, Word, Dword and Qword buttons group
the bytes, little endian and padded with zeros to the width of the group. Classic opens in the Byte format. Tests:
`hex.binary.byte`, `hex.binary.word`, `hex.binary.dword` and `hex.binary.qword` compare every line of a 300 byte value.

### Partial final row

The number of lines is `(length + 15) / 16`. The last line can be shorter. A group that runs past the end of the data
shows its bytes one by one, in the order in which they are stored. No byte is invented and none is left out.

### Zero-length value

A value without data gives an empty list. The value type and the OK button stay. The command does not refuse it.

### Large value

The list holds one string per 16 bytes, and a change of the format builds all of them again on the UI thread. A value of
one megabyte has 65,536 lines. The time for that was not measured.

### A format button does nothing or loses the place

A click on the format that is already chosen does not build the lines again. Another format does, so the list starts at
the top again. Alt with the letter of a button chooses it.

## Registry views

### Command state

View > Display Binary Data is enabled only when exactly one value row is selected. The state is
recomputed after every list selection change and after a value refresh. A key selection, an empty
list, or a multi-row selection disables the command. Invoking the command anyway shows a message
and opens no dialog.

### Large value read on the UI thread

Reading a large value in the command handler would block input. The command reads the raw value on the thread pool and
shows the result on the UI thread. The registry reader opens and closes its own handle for each call, so a background read
is safe.

### Empty or missing value

`RegistryReader.ReadValue` returns null when the value no longer exists. The command does not open
the dialog in that case. It shows the registry error dialog with operation `QueryValue`, the key
path, Win32 error 2, and the raw value name. The list is left unchanged and the value is not
recreated.

### Value deleted while the dialog is open

The dialog owns a snapshot of the bytes read before it opened. Deleting the value from another
process, or from the same application after the dialog closes, does not change the snapshot and
cannot make the dialog read freed state. Closing the dialog does not refresh or mutate the list.
The next value refresh reflects the registry.

### Access denied

If opening the key or reading the value is denied, the reader throws
`RegistryOperationException`. The command catches it and shows the standard error dialog with the
operation, path, Win32 code, and system message. No dialog is opened and no partial data is shown.

### Raw name mapping

The row carries the raw registry name of its value (`DetailsRow.RawName`) next to the display name. The empty raw name for the default
value is preserved. The command never parses display text to recover a registry name.

### Every type is shown as raw bytes

The command reads with `RegistryReader.ReadValue` only. It does not write a terminator and does not change the bytes. A
string is shown as its UTF-16 bytes with the terminating null. Test: `hex.string.viewer`.

## Window and focus

### Modal owner

The viewer derives from `ClassicDialog`, so it uses the same modal path with a disabled owner as the other dialogs. If the
window handle is not attached or another modal is already open, the command logs and returns without creating a window.
Escape and OK both close the viewer. Neither changes the value. Focus returns to the values list. Tests: `hex.binary.ok`,
`hex.string.close` and `binary.escape`.

### Size and font

The size, the font and the place of each control come from the classic template (440 x 161 DLU). Test:
`BinaryViewer_FollowsTheClassicLayoutAndFormats` compares every rectangle.

## UIA and tests

### A client cannot read the bytes

Each line is a list item whose name is the whole line. The name of the list is the name of the value. The lines become list
items only when they are shown, so a check right after the dialog opens can find only the first one. The tests wait for the
expected number of lines and then compare all of them.

### Contrast of the viewer's text

`HexViewer_ClassicBinaryDataFollowsTheFormats` runs `DialogContrast` on the viewer's client pixels. The
ways this can fail:

- A text or document element of the viewer does not expose a UIA name. Reading `Name` threw
  `PropertyNotSupportedException` and aborted the test before any row was checked. The check must skip
  such an element (`e2e-harness.md` section 28), not fail on the exception.
- The viewer's text is painted in the dialog face, so the text contrast check finds fewer than twelve strong
  pixels in a text rectangle. That is a product failure: the row text must use the window text color.
- The capture is read before the viewer's paint settles. The settle rule of `e2e-harness.md` section 26 applies,
  and the check is not judged from a changing copy.
- Every text rectangle is skipped. The check then reports "No visible static text control was found", so an
  empty viewer cannot pass by having no text.

### Cleanup

The tests seed only `HKCU\Software\BWC-E2E\<runId>`, launches the published application
with an isolated `BWC_DATA_ROOT` and `BWC_E2E_SANDBOX_ROOT`, and disposes the process session in a
finally block. It removes the run subtree and the scoped data root, and the shared assembly cleanup
removes the empty `HKCU\Software\BWC-E2E` parent when possible. No test targets HKLM or another
user hive.

## Resource values

REG_RESOURCE_LIST, REG_FULL_RESOURCE_DESCRIPTOR, and REG_RESOURCE_REQUIREMENTS_LIST no longer open in the hex viewer
when they are activated (Enter, double-click, or Modify Binary Data). They open their classic viewers, which are described in
`resource-values.md` section 7. View > Display Binary Data still opens this hex viewer for every type, including the three
resource types, as the oracle measured in `regedit-binary.json`.
