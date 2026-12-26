# Print failure modes

Scope: File > Print in `src/Bwc.Regedit`, the `RegistryPrinter` in `src/Bwc.Regedit/Printing`, and
the Print E2E suite. This batch implements the R14 subset of MENU-009 (id 660), BEH-027, and DLG-016.
The parity inventory leaves much of the classic layout open in OQ-44, so this document records the
decisions taken and the failure behavior. The report is the classic text layout of `export.md`,
section 2, which the golden `docs/parity/oracle/exports/bwc-oracle-text.txt` pins, so print and
File > Export write the same text. The E2E tests never send a job to a physical printer. The E2E guard
refuses every device except Microsoft Print to PDF, and the PDF test is the only test that produces output
(see "E2E guard, progress window, and PDF test" below).

## Print range and report content

### Chosen range

The command prints the selected branch at a key and the whole registry at Computer. It does not
implement the classic All and Selected branch radio panel from DLG-016, and it does not offer a page range. The Windows print dialog is
therefore opened with `PD_NOSELECTION`, `PD_NOPAGENUMS`, `PD_RETURNDC`,
`PD_USEDEVMODECOPIESANDCOLLATE`, and `PD_HIDEPRINTTOFILE`. The Print to File check box is hidden
because the implementation prints through the device context that `PrintDlgExW` returns.

The range panel (template 108, DLG-016) is not passed to the dialog. See "Print dialog: PrintDlgEx, range, and
remote names" below for the decision and the measurement. The progress window (template 105) is implemented.

## Print dialog: PrintDlgEx, range, and remote names

The dialog is `PrintDlgExW`, which classic uses. Its `PRINTDLGEXW` struct (Windows SDK 10.0.28000.0, commdlg.h)
has `hInstance` and `lpPrintTemplateName` for an application template, and no template handle. The handle form
(`PD_ENABLEPRINTTEMPLATEHANDLE`) exists only on the legacy `PRINTDLGW`, and that form replaces the whole dialog.
So the template 108 panel cannot be built in memory and passed to `PrintDlgExW`. The template would have to be
a `RT_DIALOG` resource in a module, and BWC has none.

| Way it could fail | Expected behavior |
| --- | --- |
| The panel is passed as a handle that PrintDlgEx ignores, and the range is silently wrong | No handle is passed. The range is decided by BWC: Selected branch at a key, All at Computer. The panel is not shown |
| BWC's dialog differs from classic's | Classic on this build opens the system print host, which has no range radios (`regedit-print.json`, `printDialog`). E2E check `print.dialog.uia` asserts that the dialog has no radio buttons and is not the main window. Its UIA control-type counts are compared with the oracle as a note only: the first walk returned main-window elements (MenuBar, Pane), so the exact comparison is not valid yet and stays open |
| The range panel is absent, so the range is unclear | The OS host shows no range panel, as in classic. The range used is Selected branch at a key and All at Computer; the Selected branch radio is not visible |
| The dialog is accepted and a job starts | Not possible in tests: they only Cancel. A PrintDlgEx result of `PD_RESULT_PRINT` (1) starts the job; the E2E guard refuses it outside the PDF path |
| Cancel is reported as an error | `S_FALSE`, or `S_OK` with `dwResultAction` `PD_RESULT_CANCEL` (0), is Cancelled. Nothing is shown |
| A failed PrintDlgEx (for example no printer) | The HRESULT is the failure code. No device context exists, so no job starts |
| A remote key's Key Name lines show the local path (`HKEY_USERS\...`) | The classic remote form `\\127.0.0.1\HKEY_USERS\...` comes from the connection's display prefix (`KeyLocation.DisplayOf`, `RemoteRegistryTreeSource.DisplayPathOf`). E2E: `Print_RemoteReportUsesClassicRemoteKeyName` |
| The remote report is read from the local store | The report reads the connection's store (`KeyLocation.Reader`). E2E: the same test. If the RemoteRegistry service is stopped the check records "not run" and does not start or stop the service |
| Ctrl+P from the address bar does nothing, or prints without a dialog | Ctrl+P is window-wide. E2E: `Print_CtrlPFromAddressBarOpensOwnedDialog`, which Cancels the dialog and never presses Print |

### Report shape: one source with text export

`RegistryPrinter.WriteReport` calls `RegistryExportService.ExportTextFile` through
`RegistryTextExporter`, the same code that File > Export writes for the *Text Files (\*.txt)* filter.
There is no separate print formatter, and the report is never built as one string. For the same key,
the report and the text export are the same text (see the E2E parity check below). The shape is the
classic text layout of `export.md` section 2: `Key Name:`, `Class Name:`, `Last Write Time:`, then one
`Value n` block per value with `Name:`, `Type:`, and `Data:`, each block followed by a blank line. There
is no `Data Size:` line. Subkeys follow depth first in registry enumeration order. `<NO NAME>` and
`<NO CLASS>` are the empty-name forms.

The layout decisions in this batch are the page margins and font only. There is no footer, page
number, timestamp, or printer name, because OQ-44 leaves those open. Paper size, orientation, and
copies come from the printer's DEVMODE and the print dialog.

### Empty keys and roots

A selected key with no values prints its `Key Name:`, `Class Name:`, and `Last Write Time:` lines and
no `Value n` block. A key with no subkeys has no further key blocks. A predefined root may be
selected and printed; it is a valid `RegistryPath`, so the command is enabled. Computer has no
`RegistryPath`, so it prints with a null start key: the whole registry, every root, through the same
source (`RegistryPrinter.WriteReport`). Print is enabled at Computer, at a hive root, and at a key, local or
remote, as the oracle records (`docs/parity/oracle/regedit-print.json`). A remote key reads through its
connection's store, so the walk reads the remote computer.

## No printer installed

`PrintDlgExW` can fail before showing a usable dialog when no printer is installed or no default
printer exists. Windows may show its own message box first. A failed HRESULT is returned as a failure
with that code. A cancel is not a failure: it produces no output and no error dialog. The view then shows the standard error dialog with the
selected key path and the code. No GDI job is started, so a missing printer cannot leave a partial
document. When the environment has no printer, the E2E test does not pass "no print dialog, no crash, main
window usable". It is Inconclusive with the reason, because a test machine cannot be assumed to have a
printer and the dialog was never shown. A missing dialog with a printer present, or with the main window
no longer usable, is a failed check.

## Dialog ownership, modality, and cancel

### Owner and disabled owner

`PrintDlgExW` receives the main window as `hwndOwner`. Windows disables the owner for the lifetime of
the dialog, which is the same observable behavior as the COM file dialogs and the aclui security
editor. On Windows 11 25H2 with an owner HWND, comdlg32 hands the request to the Windows system
PrintDialog (`PrintDialog.exe`, an `ApplicationFrameWindow`) instead of creating a classic `#32770`
common dialog. That host runs in another process and exposes no `GW_OWNER`, but the caller's window
is still disabled for the duration and `PrintDlgExW` does not return until the host closes. The
implementation does not attempt to bypass the platform dialog. The E2E
test accepts both shapes: a classic `#32770` owned by the main window, or the system
`ApplicationFrameWindow` titled `<app> - Print` while the main window is disabled.

### Cancel

Cancel is not an error. `PrintDlgExW` returns `S_FALSE`, or `S_OK` with `PD_RESULT_CANCEL`. The
method returns `PrintResult` with status `Cancelled`, the view logs nothing beyond the normal
command path, shows no dialog, prints nothing, and returns focus to the tree or list. A second
print request while the dialog is open is ignored by the `DialogOpen` gate of `RegeditContext`. A cancel after the
dialog has already returned cannot happen because no state is kept between requests.

### Reentrancy

The print command holds `DialogOpen` for the print dialog and for the background GDI job. Menu
commands, keyboard commands, context menus, and other modal dialogs that already check
`DialogOpen` therefore cannot start a second print, a Find, or a file dialog while the job is in
progress. The WinUI window remains responsive because the GDI work runs on the thread pool after
the native dialog returns; only the dialog itself runs on the UI thread, which is required for an
owned modal dialog.

## Ctrl+P and command state

File > Print is enabled when the tree selection is Computer or resolves to a key, local or remote
(`RegeditContext.UpdateCommandStates`). Ctrl+P is window-wide in the root key handler, so it also prints
from the address bar. The state is recomputed on every tree and list selection
change and after refreshes, like the other selection-dependent commands. Ctrl+F, F3,
and F5 keep their existing order and behavior. After the dialog closes, focus returns to the list when the list had focus before
the command, otherwise to the selected tree row.

## GDI failures and handle ownership

### Checked calls

Every GDI call is checked. The device context comes from `PrintDlgExW` with `PD_RETURNDC`. A
`Consolas` 9 point font is created for the device's vertical DPI with `CreateFontW` and selected
with `SelectObject`. `GetDeviceCaps` supplies `HORZRES`, `VERTRES`, `LOGPIXELSX`, and
`LOGPIXELSY`. `GetTextExtentPoint32W` measures `Ag` for the line height, and `GetTextExtentExPointW` gives the number of
characters of a line that fit, so the layout follows the printer's actual font metrics rather
than hard-coded pixels. A zero or negative page size, an unmeasurable font, or a failed
`CreateFontW` returns a failure before `StartDoc`.

`StartDocW` must succeed before any page is started. A failure at `StartPage`, `TextOutW`,
`EndPage`, or `EndDoc` aborts the job with `AbortDoc` when `StartDoc` had succeeded. The result
carries the stage name and the last Win32 error. A failure after `StartDoc` therefore does not leave
a half-open document. If `AbortDoc` itself fails, that fact is logged but the original failure is
returned so the user sees the actionable error.

### Handle cleanup

The device context is deleted with `DeleteDC` exactly once by `PrintDevice.Dispose`. The selected
old font is restored before the created font is deleted. The DEVMODE and DEVNAMES handles returned
by `PrintDlgExW` are freed with `GlobalFree` even when the dialog succeeds, fails, or the job throws.
The E2E test checks that the process is still alive after cancel, which catches an obvious crash
from a double free; it does not attempt to measure GDI handle counts, because a short-lived test
process cannot prove a leak rate.

### Page width and wrapping

Margins are 0.75 inch on each side. The printable width is `HORZRES` minus the two margins. A longer line is wrapped at the
character boundary, not at a word boundary, so a long registry value keeps every character and the report
stays aligned. The line height is the measured text height plus one fifth of that height, and a new
page starts before a line that would cross the bottom margin. A page that fits no line fails
with a clear error rather than printing an empty document forever.

Failure: the line was cut after a fixed number of characters, from the width of a digit. The print font has no Chinese,
Japanese, or Korean characters, so GDI takes them from another font where each one is nearly twice as wide. The end of such
a line was outside the page, and the text there was lost. Guard: each line is measured with its own text. A line gets at least
one character, so a character that is wider than the page cannot loop, and the two halves of a surrogate pair stay together.
Check: `Print_WideCharactersStayInsideThePage`, which reads the ends of the lines from the PDF.

## Huge subtrees, cancellation, and size

### Streamed, no size cap

The report has no character cap and no per-value cut. A 5000-character string is one complete line, and
a 4 KB binary value is 256 complete hex rows. The shared exporter writes into a page writer that draws
each line on the device and starts a new page when the next line would cross the bottom margin. Only
the current line is held in memory, so memory does not grow with the size of the subtree. Time still
grows with the size of the subtree.

The start key is read once with `GetKeyInfo` before `StartDocW`. A start key that cannot be read
returns its Win32 code, and no job is started. A registry error that happens later, during the walk,
stops the walk. The job is then aborted with `AbortDoc`, and the Win32 code is returned. Pages already
sent to the spooler are not kept.

### Traversal cost

The service reads only keys reachable from the selected path. It opens each key with `KEY_READ` and
does not write, create, or delete anything. The work runs on the thread pool, so the UI is not
blocked while it runs. Closing the window does not cancel the job; it uses the reader's snapshots
and finishes or fails, then disposes its GDI objects.

## Registry errors during printing

### Access denied on the selected key

If the selected key cannot be read, the start key check fails before `StartDocW`, as the text export
does for its start key. The command returns a failure with the Win32 code and the reader's operation and
path in the message. No print job is started. The log has the path, the code, and the message, and the user sees a classic
text: string 146 when the registry could not be read, 144 when there was not enough memory, and 145 for every other
failure.

### Access denied on a descendant

A descendant that cannot be read with error 2, 5, or 1018 is skipped together with its whole subtree,
as the text export does (`import-export.md`, section 18). The report does not carry a marker line for
it. After the job a warning gives the number of keys that are missing, as after an export, so the user does not take the
report for a complete one. Check: `Print_SkippedKeyIsReported`.

### Key or value deleted under the print job

The job reads the registry as it draws. A subkey deleted before the walk reaches it is skipped with its
subtree when the read fails with error 2, 5, or 1018. Any other read error aborts the job with
`AbortDoc`, as described above. The view never re-creates a missing key.

## E2E behavior and cleanup

The Print test seeds only `HKCU\Software\BWC-E2E\<runId>`, launches the e2e flavor with an isolated
`BWC_DATA_ROOT` and `BWC_E2E_SANDBOX_ROOT`, and navigates to the seeded key. It records
`print.dialog`, `print.owner`, `print.cancel`, and `print.reenabled` and cancels the print dialog
through its Cancel button or Escape. On this build the dialog is the system
`ApplicationFrameWindow` host, so `print.owner` passes when the host has no HWND owner but the main
window is disabled, which is the modality contract the operating system provides. When a classic
`#32770` appears, `print.owner` also checks `GetWindow(GW_OWNER) == main` strictly.
It also records `print.menu.computer-enabled` and `print.menu.key-enabled` for the command state.
It never presses OK, so no spooler job is created and no PDF path is automated even when
"Microsoft Print to PDF" is the default printer. If the dialog does not appear because the machine
has no printer, the test is Inconclusive with the observed state. The application must still be alive with
the main window enabled, or the dialog check fails. The same Inconclusive result applies when the system
dialog host closes itself before a cancel with no default printer. A failed check recorded earlier in the
test still fails it. The session is disposed in a finally
block, the run subtree is removed, and the shared assembly cleanup removes the empty
`HKCU\Software\BWC-E2E` parent when possible. A stuck `BwcRegedit` process is killed by the session
dispose path, and the test never targets HKLM or another user hive.

The report check (`Parity_PrintReport_UsesClassicLabels`) runs the E2E-only seam
`BWC_E2E_PRINT_REPORT_PATH`. The seam writes the report through `RegistryPrinter.WriteReport` to the named
file, and the spooler is skipped. The same test then runs File > Export as the Text Files filter on the
same key and compares the two. The comparison is exact text after one normalization: the export is
UTF-16LE with a byte-order mark and the report is UTF-8 without one. The seeded data includes a
5000-character REG_SZ and a 4 KB REG_BINARY. The string must be complete in both files, and the first and
last hex rows of the binary must be complete in both.

The page layout of `RegistryPrinter.PrintToDevice` (the GDI page writer) is checked only in the PDF tests below.

## E2E guard, progress window, and PDF test

The E2E guard (`src/Bwc.Regedit/Printing/PrintE2EGuard.cs`, E2E flavor only) runs before any GDI call in
`RegistryPrinter.PrintJob`, and before CreateDC in `PrintNamedForE2E`. A job starts only when the device name is
exactly "Microsoft Print to PDF" and the DOCINFO output is a file under `BWC_E2E_PRINT_ARTIFACTS_DIR`. Any other
job logs "print refused by E2E guard" and returns a failure with no device context created. The probe seam
(`BWC_E2E_PRINT_GUARD_PROBE`) runs the guarded path for the default printer and the physical printers and writes
one line per name (`PrintGuardTests`). The probe checks `dcCreated=False`, so a refusal happens before CreateDC.

The progress window (template 105, `PrintProgressDialog`) is owned by the main window and shown while the job runs.
Cancel cancels the token. The spooler's abort proc (`SetAbortProc`, installed before StartDoc) returns FALSE when
cancelled, and the walk stops at its next line. The job then calls AbortDoc and returns Cancelled. In E2E builds
`BWC_E2E_PRINT_LINE_DELAY_MS` paces each line so a cancel test has time to press Cancel. Ship builds have no delay.

The PDF test (`PrintPdfTests`) is the only test that produces output. It first checks that "Microsoft Print to PDF"
exists with the "Microsoft Print To PDF" driver (EnumPrinters). If not, it records a "not run" note and the test is Inconclusive. Otherwise
it prints through the guarded path to `artifacts/e2e/print/<run-id>.pdf` and checks the `%PDF-` header. The cancel
test uses the same printer and checks that no complete PDF (no `%%EOF`) and no spooler job remain.

Failure mode: Windows "Let Windows manage my default printer" makes the last printer used the default, so a PDF job
changes the default. Every test that starts a job on "Microsoft Print to PDF" saves the default before the job and
restores it in a finally block with `SetDefaultPrinterW`, only to the saved name, and records
`print.default-printer.before`, `.after-restore`, and fails when they differ. An empty saved name never sets a default.

## Parity package: classic report layout and Computer

| Way it could fail | Expected behavior |
| --- | --- |
| The report uses `Key:` and `Subkey:` text | Each key uses the classic text labels: `Key Name:`, `Class Name:` (or `<NO CLASS>`), `Last Write Time:`, then `Value n` with `Name:`, `Type:`, and `Data:`. No `Data Size:` line. E2E: `Parity_PrintReport_UsesClassicLabels` |
| The report differs from the text export of the same key | Equal text after the encoding normalization above. E2E: `Parity_PrintReport_UsesClassicLabels` |
| The report cuts long data or stops at a size | No cut and no cap. E2E: the 5000-character string is complete in both files, and the first and last rows of the 4 KB binary are complete |
| The report is built as one string before `StartDocW` | It is streamed through the page writer. No automated test (needs a printer device context) |
| A registry error during the walk leaves a half-written job | The job is aborted with `AbortDoc` and the Win32 code is returned. No automated test (needs a printer device context) |
| A start key that cannot be read still starts a job | It is checked with `GetKeyInfo` before `StartDocW`, and no job starts |
| The layout differs from the classic text layout | The printed text is the text export, which is the golden layout in `export.md` section 2. Layouts not in the golden are open points there |
| Print is disabled at Computer | Print is enabled at Computer, a hive root, and a key, local or remote. Computer prints with a null start key (the whole registry). E2E: `Print_OwnedDialogCancelsAndCommandStateFollowsSelection` |
| The labels come from `Resources.resw` | The labels are the text export's constants (`export.md` section 2). Classic's strings 8101 to 8110 have no key in `Resources.resw`, and 8107 (`Data Size:`) is not in the golden |
| The E2E check sends a real job to the spooler | The E2E build writes the report through the shared source to an artifact file when `BWC_E2E_PRINT_REPORT_PATH` is set, and skips the spooler. Microsoft Print to PDF is not used |
