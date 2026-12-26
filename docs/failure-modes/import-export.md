# Import and export failure modes

This document covers `RegFileExporter`, `RegFileImporter`, the shared Registry Editor write
policy factory, and the `/s`, `/e`, `/a`, and `/m` command line switches. The parser and writer
rules stay in `reg-files.md`; this document adds the behavior that only appears when a document
touches the registry or a command line writes a file.

## 1. Export order

`RegFileExporter.Export` walks the start key depth-first in pre-order: the start key, its values,
then each subkey in registry enumeration order, recursively. It uses `RegistryReader`, so the
order is `RegEnumKeyEx` and `RegEnumValue` order, not the linguistic order the tree shows and not
a sorted order. The exporter never sorts, merges, or deduplicates.

Each key becomes exactly one `RegFileKey`, including a key with no values. An empty key section
is therefore present in the document even though it carries no value lines. A value keeps its
raw `uint` type and raw bytes, including the default value whose name is the empty string.

Key paths are written without the virtual `Computer\` prefix, for example
`HKEY_CURRENT_USER\Software\BWC-E2E\run`. The writer also removes that prefix if a caller hands
it one.

## 2. Access denied during export

An unreadable subkey is skipped together with its whole subtree. Its parent, its siblings, and
everything already emitted remain in the document. The skip is deliberate: one protected key
under `HKEY_LOCAL_MACHINE` must not abort an export of the rest of the tree, and classic regedit
continues after reporting the problem.

The start key is different. If the caller cannot read the key they asked to export, the export
throws `RegistryOperationException` with the Win32 code `ERROR_ACCESS_DENIED` (5) and the full
path. An empty file is not a useful answer for a request that could not read its root. Other
read failures, such as a start key that no longer exists, also throw and are not treated as a
skip.

The engine has no logger and no user interface, so it returns the number of skipped keys in
`RegistryExportSummary.KeysSkipped`. An export that passes over keys without a word is a backup that the user
trusts and that is not complete. The window therefore shows a warning with the number of keys after the export,
and the log has a warning in both cases. The command line has no message for a complete export and none here, and it
still exits 0, because the file holds everything that could be read and classic does the same. A whole-registry
export without administrator rights nearly always skips keys (`HKLM\SAM`, `HKLM\SECURITY`), so the warning is normal
there. Check: `ExportDialogs_SkippedKeyIsReported`.

## 3. Huge trees and cancellation

The document is built in memory. A very large tree uses memory proportional to its keys, value
names, and raw value bytes, and the text writer then adds its own copy. There is no fixed size
cap in the exporter.

Export checks the cancellation token before every key, before reading that key's values, and
before every value is added. Cancellation throws `OperationCanceledException` and returns no
partial document. The command line streams to a temp file beside the target and moves it over the
target only after the whole export succeeded, so a canceled or failed export leaves the output path
alone (`export.md`, "Command line: named-key export and walk depth").

Import checks cancellation between complete key sections, not inside one. The contract says an
import stops between two `.reg` entries, never inside one. A section that has already started is
finished, including all of its values, before cancellation is observed again.

## 4. Import order and partial writes

`RegFileImporter.Apply` applies key sections in document order. For each section:

1. If the section is a delete, `DeleteKey` runs with `recursive: true`, and
   `ERROR_FILE_NOT_FOUND` (2) is ignored. Any value lines attached to a delete section are
   ignored, matching the rule that a delete section only deletes.
2. Otherwise `CreateKey` runs. `RegCreateKeyEx` succeeds when the key already exists, so an
   existing key is reused and its other values are left alone.
3. Value lines in that section are applied in order. A delete value line calls `DeleteValue`
   and ignores only `ERROR_FILE_NOT_FOUND`. A normal line calls `SetValue` with the raw type and
   bytes.

An import is not transactional, and it does not stop at the first problem. A rejected write is
recorded in `RegFileImportResult.Failures` as a `WriteFailed` failure with its file line, key
path, value name, and Win32 error. The importer then continues with the next line, as classic
regedit does. A section whose key cannot be created or opened has its value lines skipped, and
the import continues with the next section. Writes that already succeeded stay applied. The write
policy runs before the native call, so a rejected entry causes no write.

`ApplyFile` reads the file with `RegFileReader.ParseFileLenient`. A line the grammar rejects is
skipped and recorded as a `MalformedLine` failure, and the rest of the file is applied. Only a
file-level problem refuses the whole file, and a refused file writes nothing. The refusal is a
`RegFileRefusal` code: `NotRegistryFile` for a missing or wrong header or an undecodable byte
order, `BinaryHive` for a registry hive file, and `ReadFailed` for a file that cannot be opened or read. A key
line with an unknown root or a bad segment is a malformed line, and its section is skipped. A document
constructed by hand is not re-validated against
the file grammar, but every key path still goes through `RegistryPath.Parse`. A path that is not
an absolute registry path raises `ArgumentException` out of `Apply`, and the window and the
command line report it as a failed import.

Deleting a key that does not exist, deleting a value that does not exist, and creating a key
that already exists are all normal idempotent outcomes. Deleting a predefined root is rejected
by `RegistryWriter` as an argument error; a `.reg` file cannot contain that operation in a
successful import.

## 5. Delete lines

A key section `[-HKEY_CURRENT_USER\...]` deletes the key and everything below it. A value line
`@=-` or `"name"=-` deletes that value. Missing targets are ignored only for the two
file-not-found cases above. Access denied, a read-only key, or a policy denial is recorded as a
`WriteFailed` failure, and the import continues with the next line.

A value line that follows a delete key section is parsed but not applied. Classic files do not
produce that shape, and treating the section as a pure delete keeps the behavior predictable.

## 6. Missing keys and values

The importer creates every missing ancestor of a section's key before the section, top down, as
classic regedit does. A file that creates `HKCU\Software\A\B` without a section for
`HKCU\Software\A` therefore still imports. A predefined root always exists and is never created.
An ancestor that a concurrent writer creates first is not an error.

A value line under a key that the same file deleted earlier applies to the recreated key only if
a later section recreates it. Order matters and is preserved.

## 7. Write policy and sandbox denial

The Registry Editor and the command line share `RegeditWritePolicy.CreateStore`. In a shipping
build the policy is `ShippingWritePolicy`. In an E2E build it is `SandboxWritePolicy` rooted at
`BWC_E2E_SANDBOX_ROOT` when that variable holds a valid path under `HKCU\Software\BWC-E2E`, and
a deny-all root otherwise.

A `/s` file that names a key outside the sandbox is rejected by the policy before the native
call. The command line exits 1, logs the error, and writes a message to standard error when a
standard error handle exists. Earlier sections of the same file may already be applied, as
described in section 4. The E2E test proves the denied outside key does not exist.

## 8. File write failures

The window and the command line write through `ExportFile`: a temporary file next to the target, moved over the target
when it is complete. A registry read failure, a full disk, a quota, or a share violation therefore never truncates an
existing file, and no partial file stays behind. The process reports the error and exits 1. Export does not modify the
registry.

## 9. Encoding

The v5 formats, including `/e`, are UTF-16LE with a `FF FE` byte order mark and a CRLF header
`Windows Registry Editor Version 5.00`. REGEDIT4, including `/a`, has no byte order mark and is
encoded in the system ANSI code page from `GetACP()`.

Characters the ANSI code page cannot represent become `?` in a REGEDIT4 export. This is the
documented lossy behavior of classic regedit and is covered by `reg-files.md`. The v5 path keeps
the UTF-16 text.

The importer detects the format from the BOM and the first line. A file with no recognized
header, an odd UTF-16LE byte count, or a big-endian UTF-16 BOM is a refused file and applies
nothing. The window reports it with string 133, and the command line exits 1.

## 10. Unknown switches and arguments

Unknown switches, a missing file operand, extra positional arguments, and two operations in one
command line print the usage text to standard error and exit 2. No window is created and no
registry or file operation runs. A standard error handle may not exist for a GUI subsystem
process launched without redirection; the usage is still written to the log when logging is
available.

## 11. `/m`

`/m` opens a separate window. A launch with `/m` never joins the single-instance gate, so it does
not activate a window that is already running. A launch without `/m` activates the running window
instead of opening a second one, and a `.reg` path on that launch asks to import the file in the
running window. `/m` by itself continues to the normal window with the usual LastKey, shell, and
settings behavior. `/m` may appear before or after another switch; it does not change that
operation's exit code.

## 12. No window, exit codes, and flushing

`/s`, `/e`, and `/a` route before any `Window` is constructed. They do not create a XAML window,
do not activate one, and call `Environment.Exit` with the result. The normal launch path is
unchanged.

| Result | Exit code |
| --- | --- |
| Silent import succeeded, or skipped only malformed lines | 0 |
| Export succeeded, also when keys that could not be read were passed over (section 2) | 0 |
| Normal window launched, including `/m` alone | process stays alive |
| Silent import refused (not a registry file, a hive file, unreadable file) | 1 |
| Silent import with at least one rejected write, including a policy denial | 1 |
| Export failed | 1 |
| Unknown switch or bad argument shape | 2 |

The oracle (`docs/parity/oracle/import-behavior.json`) records exit 0 for every file it could run,
including a file with a malformed line. It has no captured exit code for a refused file, a rejected
write, or a file it refused before running, so the exit 1 rows are BWC decisions. A future oracle
capture can confirm or change them.

In the window, a refused file shows a classic text with the file path: string 133 for a file that is not a registry
script, 123 for a hive file, 129 when the file cannot be opened, and 130 when it opens and cannot be read. A rejected write
shows string 132 after the rest of the file has been applied. A file that imports with only skipped
lines shows string 228. The window does not show a message for a skipped line.

The import progress window (DLG-019) has a caption, the `File:` label, the file name, and a progress bar.
It has no Cancel button and no default button. It is a native Win32 dialog built from an in-memory
`DLGTEMPLATEEX` with the classic style `0x90C001C4`, so it has no `WS_SYSMENU` and no Close box, as the oracle
has (see `classic-dialog.md` 4.7). The user cannot close the window while the import runs: Alt+F4 and the
window close requests are ignored, and the owner stays disabled. The host re-enables and activates the owner,
then destroys the window, when the import ends. The importer
still stops between sections when a caller passes a canceled token, but the window passes none, so a
window import always runs to the end and shows string 228, 132, or 133 for its result.

Errors go to the log through `Bwc.Core.Log` and to standard error when that handle is available.
The log writer flushes each entry itself; standard error is flushed before `Environment.Exit`
so a redirected parent sees the message.

## 13. Test cleanup

`tests/Bwc.Registry.Tests` uses `SandboxWritePolicy` and a unique run key under
`HKCU\Software\BWC-E2E`. Every test deletes that run key in a `finally` block. Tests never touch
the shipping registry and never export `HKEY_CURRENT_USER` or another live root.

`tests/Bwc.E2E/CommandLine` seeds values through `SandboxRegistry`, keeps temporary `.reg` files
under the E2E artifacts folder, and removes them in a `finally` block. The outside path used to
prove policy denial is `HKCU\Software\BWC-CLI-Outside`; the test asserts it does not exist and
removes it only if a failed run somehow created it. The E2E assembly cleanup removes the run
sandbox, and the test kills any `BwcRegedit` process that does not exit within its timeout.

## 14. The classic import and export dialogs

The window exports through the system `IFileSaveDialog`; it is never replaced by a custom window.
`IFileDialogCustomize` adds one visual group, "Export range", with two radio buttons, "&All" and
"S&elected branch" (oracle DLG-001). "Selected branch" is selected by default and exports the
selected key with `RegistryExportScope.Selection`. "All" selects
`RegistryExportScope.WholeRegistry`, which calls `RegFileExporter.ExportWholeRegistry` and writes
every classic root in root order. When the tree selection is the virtual Computer node, "All" is
selected and enabled, and "Selected branch" is visible but disabled, because Computer has no
registry path of its own. The shell cannot disable one item of an option group and keep the other
interactive, so Computer uses two single-item option groups inside the same visual group; the
branch group is disabled with `SetControlState`. The command also ignores the branch choice
whenever no key is selected, so a Computer export is always the whole registry. Selecting any key
uses one option group with both choices enabled and Selected branch selected by default. File >
Export stays enabled on Computer for this reason; for a remote machine node, which has neither a
local path nor a whole-registry meaning, the command keeps the existing selection message.

The save dialog registers the five filters of string 305, in this order:

| Name | Pattern | Format |
| --- | --- | --- |
| `Registration Files (*.reg)` | `*.reg` | v5, UTF-16LE with BOM |
| `Registry Hive Files (*.*)` | `*.` | hive file, saved by the system (`export.md`, section 8) |
| `Text Files (*.txt)` | `*.txt` | `RegistryTextExporter`, UTF-16LE with BOM |
| `Win9x/NT4 Registration Files (*.reg)` | `*.reg` | `REGEDIT4`, ANSI |
| `All Files` | `*.*` | v5, UTF-16LE with BOM |

The first filter is selected when the dialog opens. The filter that is selected when the user
accepts the dialog chooses the writer. The open dialog has the three filters of string 302: Registration Files,
Registry Hive Files, and All Files. The hive filter restores the file onto the selected key. The other two parse whatever
path the user types, so a non-registry file is refused with string 133 rather than blocked by the dialog. Check:
`FileDialogs_TitleAndFiltersMatchClassicStrings`.

Classic regedit shows no success message after an export, and the oracle has no export success
string. BWC keeps that behavior: a complete export closes the progress dialog and shows no
message. An export that passed over keys shows the warning of section 2. The import result messages stay the oracle
strings: 228 for success, 132 for a rejected write, 133 for a file that is not a registry file, 123 for a hive file, 129 for
a file that cannot be opened, and 130 for a file that cannot be read. String 125 belongs to the restore of a hive file, and
128 is the success text of an import into a connected computer.

The export progress dialog has a Cancel button. The import progress dialog (DLG-019) has no Cancel
button and no default button, as the oracle shows. Both run the registry work on the thread pool and
marshal progress back to the UI thread, so the window keeps painting and responding while a large
file is applied or exported. The import dialog reports completed key sections out of the total and is
driven by `IProgress<ImportProgress>`. The export dialog is driven by `IProgress<ExportProgress>` and
reports running key and value counts; Cancel requests the export token, which the engine checks before
each key, value, and subkey.

Export always writes to a temporary file in the destination folder and moves it into place only
after the writer finished. A canceled or failed export deletes that temporary file, so the
destination is absent or still has its previous contents; an existing destination is never
truncated by a canceled export. Import has no temporary file and no rollback: the completed writes of
an import stay applied, which is the classic behavior described in section 4.

In an E2E build with `BWC_E2E_SANDBOX_ROOT` set, "All" still calls
`RegFileExporter.ExportWholeRegistry`, but the source exposes the five classic roots with the
`HKEY_CURRENT_USER` subtree mapped to the run sandbox and the other roots empty. This keeps a GUI
test from reading the developer's whole registry into a test artifact and keeps the export bounded.
The production build uses the live reader and exports the real registry.

## 15. Import behind the write gate

File > Import of a .reg file, and a .reg file named on the command line or sent by a second launch,
apply the file under the write gate (`RunRegistryWriteAsync`). The gate disables the owner window and
holds a close request until the write ends, and the close then runs. Earlier builds ran the import as a
plain read on the thread pool, so closing the window during a large import let the process exit with
part of the file written.

Rule: a close during an import waits for the last key and value, and then for the message about the result. The import is not
cancelled, because the DLG-019 progress window has no Cancel. A second launch that names another .reg file during the
import is queued (app-services.md, regedit file.reg).

Failure: the held close ran as soon as the write ended, before the result was shown. The window was gone, and an import
that was refused in part looked like a complete one. Guard: the close runs when the window is idle
(`RegeditRootView.BecameIdle`), after the message was dismissed.

Check: `ImportWriteGateTests.Import_CloseDuringImportWaitsForEveryKey` imports a 2000-key file whose last key refuses the
write, asks the window to close as soon as the import starts, and checks that string 132 is shown, that the process exits
after it is dismissed, and that every other key is in the sandbox. The file is inside the run's artifact folder and writes
only under the sandbox.

## 16. Hive import, progress, and text

| Way it could fail | Expected behavior |
| --- | --- |
| Import with the hive filter when the process is not elevated | Refused with string 126, `Cannot import {0}: Insufficient privileges.`, and no restore runs. Registry Editor never self-elevates |
| Import with the hive filter on a remote node or on Computer | Refused with the same invalid-key text (string 125) or the read-only text; nothing is written |
| Import with the hive filter on a key that is not the one the user selected | The restore runs on the selected key only, after the classic confirmation (strings 55 and 56) |
| Restore confirmation is declined | No restore; the key is unchanged |
| Import progress shows a Cancel button | Classic DLG-019 has no Cancel button and no default button, so the import cannot be cancelled from the progress window |
| Import progress caption has a Close box, or Alt+F4 closes the window | Classic DLG-019 (style `0x90C001C4`, no `WS_SYSMENU`) has neither. The native window has neither, and its close requests are ignored until the host destroys it. E2E: `importprogress.style`, `importprogress.no-close-button`, `importprogress.altf4` |
| Import progress is a WinUI window, so the style is changed by WinUI | DLG-019 is a native dialog (`#32770`) from the classic template. E2E: `importprogress.class`, `importprogress.size` (240 x 59 DLU at the window DPI, within 1 px per edge) |
| Import progress in dark mode shows a light caption, face, or text | The caption uses the immersive dark attribute, and the face and text use the BWC dark palette. E2E: `importprogress.dark.caption`, `importprogress.dark.face` |
| Import progress window stays open or the main window stays disabled after the import | The owner is re-enabled and activated before the window is destroyed. E2E: `importprogress.main-enabled` |
| Alt+F4 or a title-bar close during an import closes the progress window or re-enables the main window | The close is refused while the import runs; the window stays open and the main window stays disabled. The host closes the window when the import ends |
| Import progress caption is the product name | Caption is string 300, `Import Registry File`, and the label is `File:` |
| Status texts are hard-coded in code | All status and caption text comes from `Resources.resw` |
| Export progress and import progress texts are inline | Moved to `Resources.resw` with the same wording |
| E2E finds the import progress window by the title `Registry Editor` | The import progress caption is `Import Registry File`. The lookup finds the import window by its native class (`#32770`) and its `msctls_progress32` child (id 101); the export window is still found by its `ProgressBar` automation id |
| E2E export cancel runs against a branch that finishes in about two seconds | The cancel branch seeds 5000 keys and the E2E-only pause `BWC_E2E_SLOW_EXPORT_MS=2` (per key) keeps the export running until Cancel |
| E2E pause variables are read in the ship build | `BWC_E2E_SLOW_EXPORT_MS` and `BWC_E2E_SLOW_IMPORT_MS` are read only under `#if BWC_E2E`; the ship build never reads them and runs at full speed |
| E2E pause variable is not a number, is negative, or is too large | Non-numeric or negative values mean no pause; values above 1000 are clamped to 1000 ms per key or section |
| Cancel arrives during the export pause | The pause waits on the cancellation token, so Cancel ends the wait at once; the export stops and the partial file is deleted |
| An E2E seed grows the user's `NTUSER.DAT` without a bound | Test seeds are capped at 5000 keys; the import file has 1000 sections and the export branch has 5000 keys |
| E2E import test checks the cancel controls | Replaced: the test checks the classic window (caption `Import Registry File`; no push button in the body; Alt+F4 refused with the main window still disabled; progress bar read at least twice with a strict increase while the window is open; main window disabled while it runs; completion message; imported keys; the native class, size, and style). The caption Close box and `GWL_STYLE` are plain checks, not known gaps |
| E2E progress check passes on the first partial value | The bar is read until two readings in the range 0 to maximum show an increase, so one reading at 1 of 1000 is not enough. The E2E pause is 10 ms per section, so the 1000-section import runs for about 10 s and stays open long enough to read |
| Yes is pressed on the confirmation before it is under the pointer | The E2E harness presses only when the confirmation is foreground, its button is enabled and stable, and the window at the pointer is the confirmation; see `classic-dialog.md` 1.10 |

## 17. Export range branch path (DLG-001, DLG-002, BEH-021, K1b)

The Export save dialog has an edit (classic control 1282) under the "Export range" group that holds
the branch path. It is added with `IFileDialogCustomize.AddEditBox`. Tests: `ExportDialogs_BranchPathEditRefusesMissingKey`
and `ExportDialogs_BranchPathEditExportsTheTypedKey` in `tests/Bwc.E2E/ImportExport/ExportBranchPathTests.cs`.

### Branch edit prefilled with the long display form

Failure mode: the edit shows `ComputerHKEY_CURRENT_USERSoftware`. Classic starts the edit with the selected
key in the classic form, `HKEY_CURRENT_USERSoftware` (oracle export-range, initial text, read with WM_GETTEXT).
BWC prefills the same form, so the prefill is not the long display form.

### Branch edit filled at Computer

Failure mode: at the Computer node the edit holds text. The edit is empty at Computer, because
Computer has no branch path, and All is selected.

### Branch edit enabled while All is selected (measured)

Measured on classic regedit (oracle capture `export-range`, `docs/parity/oracle/regedit-export-range.json`, runs
with identical output): control 1282 is enabled with Selected branch chosen, stays enabled after All is chosen, and
is enabled again after Selected branch is chosen. BWC does the same: the edit is enabled whatever radio is chosen
when a key is selected. At Computer, where there is no branch, BWC keeps the edit disabled. Classic at Computer is
not measured.

### Missing branch path accepted

Failure mode: OK with Selected branch and a path that does not exist closes the dialog and exports
the tree selection, or nothing. Classic shows RT_STRING 148, "The selected branch does not exist.
Make sure that the correct path is given.", and keeps the dialog open. The dialog stays open through
`IFileDialogEvents.OnFileOk` returning S_FALSE. The message box caption is RT_STRING 301
("Export Registry File"). The classic caption is measured as the same text (oracle export-range, local text file). Its text is not measured: the static text read returns empty, so the 148 text is the brief's, not confirmed from classic.

### Typed path ignored in favor of the tree selection

Failure mode: the export writes the key selected in the tree, not the key typed in the edit. The
typed key is the one exported. A typed key that exists is exported with `RegistryExportScope.Selection`
rooted at that key.

### Empty branch path with Selected branch

Failure mode: an empty path with Selected branch exports the tree selection. An empty path is a
path that does not exist, so it gets the same message and the dialog stays open. This is a
declared choice. Classic's behavior for an empty edit is not in the oracle.

### Event sink leaked after the dialog closes

Failure mode: the `IFileDialogEvents` sink is not unadvised after Show, so the dialog keeps a
reference to a sink that runs after the owner is gone. The sink is unadvised in a `finally`.

### Path parsing and case

Failure mode: a typed path with a trailing backslash, in another case, or a predefined root alone
(HKEY_CURRENT_USER) is not found. The leading `Computer\` prefix and the trailing backslashes are removed, and the rest is parsed
with `RegistryPath.TryParse`. The comparison ignores case, as the tree does.

### Branch path that exists but cannot be read

Failure mode: a typed branch path that names an existing key the user cannot read (access denied on
the key, error 5) made the existence check throw. `OnFileOk` caught the exception, returned S_FALSE, and
logged a line. The dialog stayed open with no message, so OK seemed to do nothing.

Rule: an unreadable typed key shows the classic "cannot be opened" box for that key, with the Win32
text as details (`MsgOpenKeyFailed` / `MsgOpenKeyFailedDetails`, the same text the tree shows for an
unreadable key). The dialog stays open, nothing is written, and the branch path is not approved. A
missing key still shows RT_STRING 148 as before.

Check: `ExportDialogs_BranchPathEditReportsAnUnreadableKey` in `tests/Bwc.E2E/ImportExport/ExportBranchPathTests.cs`.
It denies query-values on a sandbox child key for the current user (so KEY_READ fails with access denied, and
READ_CONTROL stays open for the restore), types its path, presses Save, and checks the
box text and that the file dialog stays open with no file. The ACE is restored in a finally block.

## 18. Text export format (Text Files *.txt) and print

`RegistryTextExporter` writes the text format for File > Export with the *Text Files (\*.txt)* filter, and
print writes the same text (`print.md`, "Report shape"). The layout is `export.md` section 2, pinned by the
golden `docs/parity/oracle/exports/bwc-oracle-text.txt`. The table lists how the format can fail.

| Way it could fail | Expected behavior |
| --- | --- |
| The file differs from classic regedit's Text Files output | `RegistryTextGoldenTests` compares the bytes, with the BOM and CRLF, after masking `Last Write Time:` and rewriting the sandbox path. A mismatch names the first differing line and both lines |
| A `Data Size:` line is written | Not written. The golden has none. Classic has the label (string 8107) and does not print it |
| A long string or binary value is cut or wrapped | Not cut. A string is one line, and a binary value is complete hex rows. A 5000-character REG_SZ and a 4 KB REG_BINARY are complete in the file and in the print report |
| The export has a size cap | No cap. Text is streamed key by key to the TextWriter, with the cancellation token checked before each key, value, and subkey |
| A backslash, tab, or NUL in a name or string is escaped | Not escaped. The golden writes names and strings as stored |
| A REG_MULTI_SZ shows its terminators or loses empty items | Trailing empty strings are dropped. An empty middle string is a line of 19 spaces (golden) |
| A REG_DWORD prints as `0x00001388 (5000)` or a DWORD as a number with a unit | `0x1388` in C `%#x` form, `0` for zero (golden). A short DWORD is zero-extended (golden: `01 02 03` is `0x30201`) |
| A REG_QWORD, REG_LINK, REG_NONE, REG_BINARY, or REG_DWORD_BIG_ENDIAN prints as a number or a comma list | A hex dump with the classic row layout (golden). Type 5 prints as `REG_UNKNOWN` (golden) |
| A resource value does not parse | The whole value prints as a hex dump. Not measured (`export.md` section 2, open point 4) |
| The Last Write Time is UTC or ISO format | Local time as the short date, ` - `, and the short time of the current culture (en-US `11/14/2026 - 7:25 PM`). Not measured outside en-US (`export.md` section 2, open point 1) |
| An unreadable subkey stops the file | It is skipped with its subtree, as in section 2. The file has no marker line for it, and the window gives the number of skipped keys |
| The file is written as UTF-8 or with a different line ending | UTF-16LE with a BOM and CRLF through `RegistryExportService.ExportTextFile(Stream)`, as the golden is. Print writes the same text as UTF-8 without a BOM, and the E2E check compares them after that normalization |
| Labels follow the Windows UI language | The labels are text constants with the en-US wording of the golden. The text format is not localized |

## 18A. Command line switch without its filename (MSG-022, F2a)

`/s`, `/e` and `/a` each take a filename. Classic regedit reports a switch with no filename with string 43,
"Command line argument requires a filename and none was specified." BWC writes that text to standard
error with the usage line and exits 2, as it does for every bad argument shape. The text is the classic string
exactly, and the exit code is unchanged.

### 18A.1 Missing filename prints only the usage line

Failure mode: `BwcRegedit.exe /s` prints the usage line alone, so the classic text never reaches the user.
Guard: `RegeditCommandLine` names the switch and writes string 43 before the usage line. E2E:
`CommandLine_SwitchWithoutFilenameReportsStringFortyThree` runs `/s`, `/e` and `/a` alone.

### 18A.2 Missing filename changes exit code or writes a file

Failure mode: a switch with no filename exits 0 or 1, or creates an empty export file in the working directory.
Guard: the refusal is taken before any file is opened or any registry read starts. Exit 2. E2E: `CommandLine_SwitchWithoutFilenameReportsStringFortyThree` checks the exit code is 2 for each switch alone.

### 18A.3 Missing filename after a valid operation

Failure mode: `/e file.reg /s` (a second operation after a valid one) is read as a silent import of a file named
`/s` and the export runs. Guard: a second operation switch is a usage error (exit 2, usage only, string 43 not
used), as before. E2E: the same test checks that the exit code is 2 and the export file is not written.

### 18A.4 A switch taken as the filename

Failure mode: `/e /m` takes the next switch as the file name, so `/m` becomes the export target `C:\m` and the whole
registry is exported there. Guard: when the argument where a filename is expected starts with `/` or `-` and is not a
file (18A.5), `RegeditCommandLine` reports string 43 and exits 2 before any file is opened. A quoted or relative path
still works. E2E: `CommandLine_SwitchFollowedBySwitchReportsStringFortyThree` runs `/s`, `/e` and `/a` each followed by
`/m`, and checks the exit code is 2, string 43 is on standard error, and the sandbox value is unchanged.

### 18A.5 A file name with a leading dash taken as a switch

Failure mode: `BwcRegedit.exe /s -x.reg` takes `-x.reg` for a switch, prints string 43 with the usage line, and exits 2
without importing the file. Guard: where a filename is expected, an argument is a file when it ends in `.reg`
(case-insensitive) or names an existing file, even if it starts with `/` or `-`. Other `/` and `-` arguments stay
switches. A file that does not exist and does not end in `.reg` is still a switch. E2E:
`CommandLine_SilentImportAcceptsDashedRegFileName` runs `/s -x.reg` from the folder that holds `-x.reg`, and checks exit
0, the sandbox value written, and that standard error has neither string 43 nor the usage line.

## 19. Binary registry file on the silent import (MSG-062, MSG-071, F2a)

A binary registry hive ("regf" signature at offset 0) is not a registry script. Classic regedit text 123 is "Cannot
import %1: The specified file is not a registry script. You can only import binary registry files from within the
registry editor." BWC reports a hive file given to `/s` with string 123 on standard error and exits 1, and it refuses
the file before any write. A text file without the header keeps string 133 (MSG-071). The spec for the choice is the
text of string 123: a binary file is imported from within the editor, not as a script. This is spec-based, because the
`regedit /s` route in the oracle is silent and records no message.

### 19.1 A hive file on /s reports string 133

Failure mode: a hive passed to `/s` reports "not a registry file", which is the text for an unknown header. Guard:
`RegFileReader` checks the four bytes "regf" first and raises `RegFileRefusal.BinaryHive`; `RegFileImportReport` maps it
to `MsgImportBinaryFile` (string 123). E2E: `CommandLine_BinaryHiveRefusedWithStringOneTwentyThree` checks exit 1, the
text with the file name, and that the sandbox is unchanged.

### 19.2 Case of the signature

Failure mode: a text file whose first bytes read "REGF" or "regf" text is treated as a hive, or a hive written with
a different case is treated as text. Guard: the comparison is byte-exact against the lowercase "regf" and runs before
the text decoding. A `.reg` file must start with its header, and a header is never "regf". E2E: only the lowercase
signature is driven (19.1); the uppercase case is not driven.

### 19.3 Hive refused in the window with the registration filter

Failure mode: the window's Import with the "Registration Files" filter and a hive file shows string 133, or it runs
the hive restore without the hive filter. Guard: with the registration filter the file goes through the `.reg` reader,
which refuses it as 123 (same `RegFileRefusal.BinaryHive`). The hive filter still restores through `RestoreHiveAsync`.
E2E: not driven. The window route needs the system file dialog and is not in the test set; 19.1 checks the same text.

## 20. Hive export errors (MSG-109, MSG-110, MSG-111, F2a)

The hive format of File > Export runs `RegistryWriter.SaveKey` (RegSaveKey) to a temporary file beside the destination and
moves it over the destination at the end (`ImportExportCommands.ExportToFile`). Classic reports its failures with the
save-subtree texts: 213 for a value that cannot be read, 214 for a write error, 215 for a file that cannot be opened.
BWC reports every hive failure with the `.reg` export texts (138 and 141), which is a known difference, declared in
`regedit-audit.md` for MSG-109, MSG-110 and MSG-111. The reason is below.

### 20.1 Hive save needs SeBackupPrivilege, and the unelevated run is refused first

Failure mode: `SaveKey` enables the hive privileges (`EnableHivePrivileges`) before it saves. Without SeBackupPrivilege the
save is refused with `ErrorPrivilegeNotHeld`, and the export shows the privilege text (142) before any temporary file is
written. The unelevated E2E run does not hold the privilege, so the save-subtree failures (213 to 215) cannot be produced
unelevated, and the test runner never elevates (Registry Editor never self-elevates; the elevated runner is opt-in).

### 20.2 Save-subtree texts are not built

Failure mode: a locked destination, a write error, or a value that cannot be read would have to show 215, 214 or 213.
BWC does not map those failures to the save-subtree texts. No E2E check drives them, and none is claimed. This is the
reason MSG-109, MSG-110 and MSG-111 are declared in the audit, not passed.

### 20.3 A failed hive save leaves a partial destination or a temporary file

Failure mode: after a failed save the destination is replaced, truncated, or a `.bwc-*.tmp` file stays beside it.
Guard: the move happens only after the save completes, and the temporary file is deleted on failure (the existing rule
for every export). E2E: not driven unelevated (20.1); the rule is the same one the `.reg` export tests check.

### 20.4 Privilege failure uses the export privilege text

Failure mode: a hive save that is refused for privileges shows the export privilege text (142). Classic has no
save-subtree privilege text in the dump, so this stays on string 142, and it is the one hive failure BWC shows in an
unelevated run.

### 20.5 Insufficient memory

String 212 (insufficient memory) is a declared difference (MSG-108), not driven.

## 21. E2E teardown while a modal dialog is still open

`AppSession.Dispose` posts a close to the main window and waits 10 s before it kills the process. An
open modal progress or result window blocks that close, so a test that ends while its modal is up
spends the 10 s in the forced teardown. Both archived d31c2ac full gates show that wait in the three
export tests below. The dark import test stops before its result message is dismissed, which is the
same race. The wait is not a product failure; it is a test that stopped before its modal closed.

### 21.1 Export test ends when the destination file appears

Failure mode: the test waits for the destination file and then ends. `ImportExportCommands.ExportAsync`
awaits `Task.WhenAll(exportTask, Task.Delay(ProgressMinimum))` with `ProgressMinimum` at 700 ms, and only
then completes and closes the export progress dialog. `ExportToFile` moves the temporary file over the
destination, so the destination exists before the minimum expires and before the dialog closes. The
file check passes, teardown posts a close, the modal dialog holds it, and the session kills the process
after 10 s. Tests: `ExportDialogs_BranchPathEditExportsTheTypedKey`,
`ExportDialogs_SelectedBranchPreservesTrailingSpaceInSelectedKey`, and
`FileDialogs_ExportDefaultExtensionIsREG`.

Guard: after the file is confirmed and before teardown, wait for
`ExportRangeTests.WaitForExportIdle`: no owned progress window (`ImportExportWindows.FindProgress`) and
the main window enabled. Require the main window live at the same point, and record the wait as its own
check. E2E: `branch.typed.idle` and `branch.exact-name.idle` in
`tests/Bwc.E2E/ImportExport/ExportBranchPathTests.cs`, and `defext.idle` in
`tests/Bwc.E2E/ImportExport/FileDialogStringTests.cs`.

### 21.2 Dark import test ends when the progress window closes

Failure mode: the test stops when the DLG-019 progress window is gone. The host then shows the modal
result message (string 228) owned by the main window. Teardown posts a close, the message holds it, and
the session kills the process after 10 s. A failed import result is modal too. Test:
`ImportProgress_DarkPaletteCaptionAndFace`.

Guard: after the progress window closes, wait for the owned result message with the expected success
text (`ImportExportWindows.WaitForResult`), dismiss it with Enter
(`AppServicesSupport.DismissMessage`), and wait for the main window enabled. Record the message, the
dismissal, and the enabled owner as three distinct checks. E2E: `importprogress.dark.result`,
`importprogress.dark.dismissed`, and `importprogress.dark.main-enabled`.

## 22. Import result icon

The result of a .reg import is shown with `ErrorDialog.ForMessage`, which takes the icon kind. A message that
reports a success is information. A refused file, a rejected write, and a file that cannot be read keep the
error icon, so the kind follows the outcome and not the caller.

### 22.1 A successful import shows the error icon

Failure mode: the message after a successful import (string 228, or the remote success text) is built with the
error icon, so a success looks like a failure. Guard: `ImportExportCommands` shows the message with
`ErrorDialog.ForMessage(caption, message, icon)`. The icon is Information when `RegFileImportReport.IsFailure` is
false and Error when it is true. The missing-file and access messages stay on the error icon. E2E: the
malformed-line test checks that `DialogIcon` is named Information on the success message, and the denied and
refused tests check that it is named Error (`importresult.malformed.icon`, `importresult.denied.icon`,
`importresult.refused.icon`) in `tests/Bwc.E2E/ImportExport/ImportResultTests.cs`.

