# Registry editing failure modes

Scope: the modal dialog layer in `src/Bwc.UI/Dialogs`, the New, Delete, and Rename commands
in `src/Bwc.Regedit/Controllers` and `src/Bwc.Regedit/Commands/RegeditMenu.cs`,
the typed value editors, and the Editing E2E suite. The registry writer, codec, and store remain
the only types that mutate the registry. This document lists what can go wrong and the action the
implementation takes.

## Modal dialogs

### Owner, focus, and a disabled owner

A dialog is a separate top level window, not a XAML overlay. It is created with
`OverlappedPresenter.CreateForDialog`, the presenter is marked `IsModal`, and the Win32 owner is
set with `SetWindowLongPtr(GWLP_HWNDPARENT)`. `IsModal` alone does not disable the owner in the
WinAppSDK version used here, so the owner HWND is disabled with `EnableWindow(owner, 0)` before
the dialog activates. On `Closed` the owner is enabled again, `SetActiveWindow` restores focus,
and the result task completes exactly once.

If the owner handle is zero, for example because a command fired before `AttachWindow`, the
command logs a warning and returns without creating a window. A dialog that cannot activate is
closed and completes with a cancel result so the owner is never left disabled.

### Keys into an owned error box

The error box for an invalid key name is an owned top level window of the app and is the foreground
window while it is open. The E2E guard accepts only the main window or its own input site, so
`ControlTestSupport.SendKeys` refuses to send Enter to the box and the check fails with "The app's own
window ... had the foreground". The dismissal is sent to the foreground window directly, as the box
is the input target, and the check still requires the message text to clear and the dialog to close.

### Escape and Enter

Escape always cancels and closes with a false result. Enter invokes the primary action. Both are
handled on the dialog root so they work while a text box has focus. A multi-line editor opts out
of Enter submit because Enter inserts a newline there; Escape still cancels. The close button in
the title bar counts as cancel. Validation failures keep the window open and show a message.

### Duplicate names

New Key and New Value choose a free name themselves (see "New Key: a free name"). Rename key and rename value
reject a target name that another key or value has. A rename that changes only the case is allowed, because it
denotes the same registry object. The duplicate check reads the registry before the write, so the operation is not
attempted.

Failure: the rename asked .NET whether two names differ only in case. .NET folds some letters that the registry keeps
apart, such as U+03C2 and U+03A3. The two values can exist side by side, and a rename of one to the name of the other
skipped the check and overwrote it. Every compare of key and value names in the app uses `RegistryNameComparer`, which
has the rules of the registry. Check: `Editing_RenameRefusesANameThatOnlyDotNetFolds`.

### Empty and invalid input

Key names are validated with the same rules as `RegistryPath.Append`: non-empty, at most 255
characters, no separator, no NUL, and not `.` or `..`. Value names are allowed to be empty because
an empty name is the default value, but a name longer than 16383 characters or containing NUL is
rejected. Invalid input shows a message box, and the name stays as it was.

### DWORD and QWORD overflow

The numeric editors accept decimal digits or a `0x` hexadecimal prefix. The value is parsed as an
unsigned 64 bit integer first, then range checked against the 32 bit or 64 bit target. Overflow,
a sign character, a malformed prefix, or trailing characters produce an error while the dialog
remains open. The written data is always exactly 4 bytes for DWORD and 8 bytes for QWORD through
the codec.

### Embedded NUL in text

A raw registry string can contain an embedded NUL. The classic Data column stops at the first NUL.
The text editor therefore cannot represent the bytes after that NUL. Editing such a value would
silently discard the hidden tail, so Modify writes nothing when nothing was edited
(see the next section). New text is encoded as UTF-16LE
with exactly one terminator, including for the empty string. Embedded NUL characters pasted into
the editor are written as part of the UTF-16 data; the display layer still shows text only up to
the first NUL.

### OK without an edit

OK in a value editor writes only when the user changed something. The editor can show less than the stored data holds,
and the write would then drop the rest. All of them are in `src/Bwc.Regedit/Controllers/ValueCommands.cs`.

| Way it could fail | Intended behavior | Test |
| --- | --- | --- |
| A String or Expandable String holds a NUL. The editor shows the text before it, and OK writes that | Nothing is written | `Editing_ModifyWithoutChangeKeepsEmbeddedNulBytes` |
| A String holds a line break, and the box returns the first line or other line ends | Nothing is written. The editor says whether the user changed the text (`classic-dialog.md` 5.6) | `StringLineBreak_ModifyWithoutEditKeepsTheBytes` |
| A Multi-String has a line break inside one of its strings. The editor shows two lines, and OK writes two strings | Nothing is written. An edit still turns it into two strings, because the editor has one line for each string | `Editing_OkWithoutAnEditWritesNothing` |
| Another program changes the value while the editor is open, and OK puts the old data back | Nothing is written, so the new data stays. This holds for all editors, also DWORD, QWORD and binary | same |
| OK on the `(Default)` row that has no value does nothing | It creates the empty default value, as classic does. There is no stored data to lose | `Dialogs` tests of the default value |

The raw bytes are read with `RegGetValue`, because the managed string read stops at the NUL.

### Binary odd length and non-hex input

The binary editor ignores spaces, tabs, commas, and line breaks. Every remaining character must be
a hex digit. An odd digit count or a non-hex character shows an error in the dialog and blocks the
save. Zero remaining digits is valid and writes a zero length binary value. A successful parse
shows the byte count.

### Multi-string empty strings

The multi-string editor treats each line as one string. Interior empty lines and a trailing newline
create empty entries. The dialog shows the classic warning and removes the empty strings
(`classic-dialog.md` 9.1). An entirely empty editor maps to an empty list and
encodes the double NUL terminator through the codec.

### Odd trailing byte in a multi-string

A `REG_MULTI_SZ` whose byte count is odd has a stray final byte that the codec ignores. The
terminator must be decided on the even-length prefix. If the stray byte takes part in that check,
a list that ends in a double NUL is not seen as double-terminated when the stray byte is not zero,
so the decode adds an empty string and the save writes it back. Every string before the stray byte
must be kept, and only the terminator is decided on the prefix. Saving the unchanged strings returns
the original bytes, and saving edited strings keeps the stray byte after the new terminator. Check:
`MultiStringWithOddTrailingByteKeepsEveryString` and `EncodeMultiStringKeepsTheOddByteAfterAnEdit`
in `tests/Bwc.Registry.Tests/RegistryValueCodecTests.cs`.

## Registry operations

### Access denied

Every write goes through `RegistryStore`, which throws `RegistryOperationException` with the
operation, full path, and Win32 code. The UI catches it, closes the editor that was already
accepted, and shows the error dialog with the operation, path, code, and system message. The
application does not crash and the tree or list is left at its previous state.

### Key deleted under the selection

A key can disappear between selection and a write, or between the value prompt and the save. The
reader returns a file-not-found error, the operation is reported through the error dialog, and a
tree refresh removes the stale node. The selection falls back to Computer when the path no longer
resolves. A missing value during rename is reported the same way.

### Rename of Computer and of a root key

Failure: `Computer`, the root keys such as `HKEY_CURRENT_USER`, and a connected computer are not keys that can get another
name. Edit > Rename is off for them, but F2 or a second click opened the rename box, and a new name ended in "Select a key
or value first.". Guard: these tree nodes have `CanRename = false`, so no input opens the box. Check:
`Editing_ComputerAndRootKeysGetNoRenameBox`.

### Rename of the default value

The list displays the default value name as `(Default)`. The raw name is the empty string, and
renaming it is not allowed because the rename sequence copies then deletes by name. The F2 path
does not start for that row and the Edit command reports the reason if it is invoked anyway.
Each row carries its raw name (`DetailsRow.RawName`), so a name is never read back from the display text.

### Recursive delete confirmation

Deleting a key asks for confirmation with the one classic text, which names the subkeys. The confirmed operation
calls `RegistryStore.DeleteKey(path, recursive: true)`. Cancelling leaves the key and all of its
children untouched.

### Delete that fails part way

`RegistryWriter.DeleteKey(path, recursive: true)` calls `RegDeleteTree`, which removes the subkeys
before it deletes the key itself. A key whose DELETE right is denied therefore ends with its subkeys
gone and the key still present. The error dialog shows the classic delete text for that key.

Before the fix, the command returned after the error dialog without a refresh. The tree still showed
the removed subkeys under the key, so the next click on one of them failed with a stale path.

Rule: after any failed delete, the tree is rebuilt from the registry and the key that failed stays
selected. Its children are read again, so a removed subkey does not stay on screen. The rebuild runs
before the error dialog is shown, so the tree behind the dialog is already correct.

Check: `Editing_DeleteFailureRebuildsTheTree` in `tests/Bwc.E2E/Editing/KeyDeleteFailureTests.cs`. It
expands a sandbox key with two subkeys, denies DELETE on that key for the current user with an ACE that
is not inherited, deletes the key, dismisses the error box, and checks that the tree shows no children
under it while the registry shows none either. The ACL is restored in a finally block before the run
subtree is removed.

### A key that is a symbolic link

The tree shows a link as an ordinary key. The native rename and delete act on the key it points to, which the user did not
select. The engine refuses the rename and removes only the link on a delete (`registry-writer.md` section L).

| Way it could fail | Intended behavior | Test |
| --- | --- | --- |
| The refusal is shown as "Error while renaming key", and the user tries again | The message says that the key, or a key below it, is a symbolic link | reviewed: the write policy of the test build refuses links before this check. Engine: `RenameOfALinkIsRefused` |
| The delete of a link on a remote computer is refused without a reason | The message says so, and that it is about the remote computer | reviewed, for the same reason |

### New Key: a free name

New Key creates `New Key #1`, or the first number that is free.

| Way it could fail | Intended behavior | Test |
| --- | --- | --- |
| A key with that name denies the read, and New Key fails each time | The name counts as taken, and the next number is used | `Editing_NewKeyPassesOverANameItCannotRead` |
| The search fails outside the error handling of the command, and a general message is shown | Search and create are one operation, and a failure shows "Error Creating Key" | reviewed |
| Another program creates the name between the search and the create, and BWC renames that key | The create must make a new key. Otherwise the next number is used | engine: `TryCreateKeyReportsATakenName` |
| The selected key was deleted meanwhile | "Error while opening the key", with the name of the selected key | reviewed |
| Access is denied, and the message names the key that does not exist yet | It names the selected key | reviewed |
| All 9999 names are taken | "Unable to generate a unique name", for a key and for a value | not tested |

### Refresh and stale selection

Mutations rebuild the tree source instead of patching cached children. The target path is resolved
again with `FindPathAsync` so ancestors are expanded, then `SetRoots` replaces the flat rows. A
renamed key selects the new path, a deleted key selects its parent, and a new key selects itself.
Values are reloaded from the reader and the new or edited row is selected by display name. If the
path cannot resolve, Computer is selected and no stale node is shown.

### New key rename on a moved selection

Failure mode: New Key creates the key and starts the tree rename on a later dispatcher turn. If the user moves the
selection before that turn, the rename box opens on the node that is now selected, which is not the new key.
Guard: the deferred rename runs only when the selected tree node is the created key, compared by its display path.
Otherwise no box opens and the new key keeps its default name. Check: `editing.newkey.onitem` in
`EditingTests` (the box centre lies on the new key's tree item, which is selected). No E2E check moves the selection
inside that turn, so the refusal on another node is not detected today.

### Dialog reentrancy

`RegeditContext` tracks whether one modal is active. A second command while a modal is open logs
and returns without creating another window. The base class also guards `ShowAsync` so a dialog
instance cannot be shown twice. Because the owner is disabled, a menu or list click cannot start
a second command through the normal path, but a keyboard command that was already queued is still
ignored.

### Progress window closed through the base Close

Failure mode: `CloseQuietly` in `FindController` and `ImportExportCommands` took a `Window`, so the call bound to the
base `Window.Close`, which skips the owner restore of `ModalDialogWindow`. The owner could stay disabled after a
cancelled or failed search or export. Guard: the parameter is typed `ModalDialogWindow`, so the call binds to
`ModalDialogWindow.Close`, which enables the owner and activates it first. Check: none at run time. The type is
checked at build time, and no E2E check cancels a progress window and then reads the owner state.

### Dialog cleanup

`ShowAsync` returns a task that completes on `Closed`, whether the user accepted, cancelled, or
closed the window with the title bar button. The completion source is completed exactly once, the
owner is re-enabled exactly once, and the closed handler is detached by the window lifetime. A
failed activation closes the window and restores the owner. No nested message loop is created.

## Display and path building

### Long data in the Data column

`RegistryValueDisplay.FormatData` cuts the value to the characters the result can show before it
formats it. The Data column never shows more than `maxChars`, so the formatter reads only the first
`maxChars + 1` characters' worth of the value: one extra character tells a value that fits from one
that must be cut. Formatting the whole value for every row made a value of several hundred megabytes
allocate a text several times its size for each visible row. The visible text is unchanged: the
whole text when it fits, otherwise the first `maxChars - 3` characters and `...`. Check:
`FormatDataDoesNotFormatPastTheBudget` in `tests/Bwc.Registry.Tests/RegistryValueDisplayTests.cs`,
which measures the bytes allocated for a 32 MB binary value.

### Building a child path

`RegistryPath.Append` and `AppendEnumeratedName` build the child by passing the current instance as
the parent. Rebuilding the whole parent chain for each new component cost time and memory that grew
with the square of the depth on every step of a deep tree walk. The child's `Parent`, `Components`,
equality, hash, and string form are the same as before. Check: `AppendAndParentWalkThePath` and the
equality tests in `tests/Bwc.Registry.Tests/RegistryPathTests.cs`.

## Test isolation

### Sandbox policy

Ship builds use `ShippingWritePolicy`. E2E builds use `SandboxWritePolicy` when
`BWC_E2E_SANDBOX_ROOT` contains a valid path at or below `HKCU\Software\BWC-E2E`. If the variable
is absent or malformed, the build falls back to a deny-all sandbox root at
`HKCU\Software\BWC-E2E\unset`, so an E2E build cannot write anywhere else. The chosen policy is
logged at startup.

### E2E isolation

Editing tests create a fresh `BWC_DATA_ROOT` scope and seed only
`HKCU\Software\BWC-E2E\<runId>`. They launch the published application with
`__COMPAT_LAYER=RunAsInvoker`, navigate through the live tree, and exercise the real dialog
windows. Every test removes its run subtree and its data root scope in a finally block and disposes
the process session, which closes or kills the application. No test targets HKLM or a user hive.

### Rename geometry capture that cannot be judged

Failure mode: the rename geometry check (`editing.newkey.geometry`, `editing.newvalue.geometry`) reads the pixels
of the rename box through `WindowCapture`. A capture that is not judged throws `NotJudgedException`, which is
inconclusive, so the whole edit and delete test ended and its later checks never ran. Guard: `RecordRenameGeometry`
catches it. While the main window is visible the geometry check fails with the reason, as `DialogContrast.Check`
does. When the window is not visible the check is noted and not failed. In every case the edit and delete steps
still run. Check: `Editing_CreatesRenamesAndDeletesRegistryObjects` in `tests/Bwc.E2E/Editing/EditingTests.cs`.
