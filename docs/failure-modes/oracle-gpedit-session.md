# Oracle gpedit capture session failure modes

The gpedit captures (`tools/Bwc.Oracle.Capture/Gpedit`) drive classic `gpedit.msc` on a resettable VM
and let it save into the machine's real local group policy. This document lists every way such a
capture can damage the machine or leave state behind, and what the session code does about each.
It was written before the session, the probe and the dispatcher. Every later gpedit capture command
runs inside `GpeditSession.Run`, so the rules below hold for all of them.

Commands: `gpedit probe [--dry-run]`, `gpedit ops <file.json> [--dry-run]`, `gpedit matrix` (its own document,
`oracle-gpedit-matrix.md`), `gpedit restore`, `gpedit status`, `gpedit selftest`.
Output folder: `artifacts/oracle/gpedit/` (git-ignored). The backup lives in
`artifacts/oracle/gpedit/backup/` and the manifest is `backup/manifest.json`.

What a session may change, and nothing else:

- `%SystemRoot%\System32\GroupPolicy` (the local GPO folder, hidden): classic writes here on OK.
- `%APPDATA%\Microsoft\MMC\gpedit`: MMC saved console state (a file, or a folder; both handled).
- `%SystemRoot%\PolicyDefinitions\<our files>` and `...\en-US\<our files>`: capture templates.
- Registry keys `HKLM\Software\Policies\BWC-Oracle`, `HKCU\Software\Policies\BWC-Oracle`,
  `HKLM\Software\BWC-Oracle-Gpedit`, `HKCU\Software\BWC-Oracle-Gpedit`.
- Files under `artifacts/oracle/gpedit/`.

The VM snapshot taken by the user before the run is the final backstop for everything not listed. The tool cannot tell
a VM from another computer and does not ask. That the captures belong on a VM is advice in the usage text and here.

## 1. Crash of the tool mid-run

An unhandled exception, an out-of-memory, or a bug skips the normal flow.

- The session body runs inside `try`/`finally`; the `finally` runs the full restore.
- A fault before the manifest exists changes nothing outside `artifacts/` (the live folders are only
  read until the manifest is written), so there is nothing to restore.
- A fault after the manifest exists leaves the manifest in place by design. The next `gpedit
  restore` (or any gpedit command that starts a session, which refuses and says so) undoes it.

## 2. Ctrl+C, Ctrl+Break, console window closed, logoff, shutdown

- One handler, set with `SetConsoleCtrlHandler`, gets all of these events. For Ctrl+C and Ctrl+Break it sets a
  cancellation flag and returns, and the process goes on. The session checks the flag between steps and unwinds into
  the `finally` restore.
- CLOSE, LOGOFF and SHUTDOWN cannot be cancelled. The
  handler runs the same restore directly, under the restore lock, so the main thread's `finally` and
  the handler never restore at the same time. Windows allows only a few seconds there; if the
  process is killed first the manifest remains and case 3 applies.
- The main thread goes on while the handler restores, so its next step could change the folders that were just
  restored. If that came after the manifest was deleted, `gpedit restore` would find nothing to do, and the next session
  would delete the backup. Every step of the main thread that changes a live folder or starts mmc.exe (the template
  copy, the matrix reset before a case, the start of classic) therefore takes the restore lock. Inside the lock it
  first checks the cancellation flag and that the manifest still exists, and changes nothing otherwise. The reset also
  checks the flag between its deletes, so the handler does not wait for a whole reset. The self test starts a restore
  in the middle of a reset and compares the folder with the backup.
- `Stop-Process` or Task Manager gives the tool no chance to run anything. Case 3 applies.

## 3. Power loss, kill, blue screen, VM reset (the process dies with no restore)

- The manifest was written before anything outside `artifacts/` changed, and it records every hash
  and every template copy it planned. After a restart, `gpedit status` shows the backup and `gpedit
  restore` undoes everything, whatever step the run had reached.
- The manifest is written with a temp file, flush to disk, then an atomic replace, so a crash during
  the write leaves either no manifest or a complete one, never half of one. A stale
  `manifest.json.tmp` is ignored and removed.
- A crash while the backup is being copied leaves a partial `backup/` folder and no manifest. The live
  folders were untouched. The next run deletes the partial folder and starts again.
- `gpedit restore` is idempotent, so a crash during restore is repaired by running it again.

## 4. MMC left open, holding files

An mmc.exe from a failed run can keep `Registry.pol` open or recreate state when it exits.

- Restore closes only the mmc.exe processes the session started. Each is recorded in the manifest as
  pid plus process start time, so a pid that was reused by another program is never touched.
- Closing is `CloseMainWindow`, a wait of 5 seconds, then `Kill` of that one process, then a wait for
  exit before any file is touched. The matrix closes a stray console with the same code and a wait of 3 seconds.
  An mmc.exe the user started by hand is never closed. If it holds a file, restore fails on that file with a clear
  message (case 6) and the manifest stays.
- MMC writes its console state on exit. Restore closes MMC first and restores the console state
  after, so the state it writes while closing is also undone.

## 5. Backup incomplete or wrong

- Each file is hashed (SHA-256) before the copy, copied, hashed in the copy, and hashed again at the
  source. A difference at any point (the policy service wrote the file during the copy) aborts the
  session before the manifest exists.
- The manifest records, for the GroupPolicy folder and for the MMC state: whether it existed, every
  file and folder as a path relative to the root, size, hash and attributes, and the last write time.
- A reparse point (symlink, junction) at the root or inside is refused, never followed.
- An empty folder is recorded as a folder. A file that cannot be opened (sharing violation) fails the
  backup. Nothing is skipped silently.
- The manifest is written last, after every hash in it has been verified against the copy.
- Not captured: ACLs and timestamps of folders. Restore recreates missing items with inherited
  security. The VM snapshot covers this.

## 6. Restore partial

- Restore makes the folder equal to the manifest: files not in the manifest are deleted, files whose
  hash differs are rewritten from the backup, missing files and folders are recreated, and the folder
  is removed when it did not exist at the start. Attributes (hidden, system) are set back.
- Every step is attempted even if an earlier one failed, and all failures are collected and printed.
- After the steps, the session scans again and compares every hash, every path and the four registry
  keys against the manifest. Only a clean comparison deletes the manifest.
- Any failure keeps the manifest and exits with code 1. The message names each path that could not be
  restored. Run `gpedit restore` again after fixing the cause (for example close the program that
  holds the file).
- A template file whose hash no longer matches what the session copied is not ours any more. It is
  left in place and counts as a failure, so a person decides. After deleting it by hand, restore
  succeeds.

## 7. Re-run while a backup exists

A second run would back up the changed state and hide the original.

- Every session command refuses with exit code 2 when `backup/manifest.json` exists, and says to run
  `gpedit restore`. The check is made before the GUI mutex and again inside it.
- `gpedit status` prints whether the manifest exists, when it was written, the command that wrote
  it, and what it holds (file counts, template files, started processes).

## 8. Capture templates left in PolicyDefinitions

- Each file name and hash is in the manifest before the file is copied, so even a copy cut short is
  recognized by restore.
- Restore deletes a file only when its hash matches the recorded hash (case 6 for a mismatch).
- Only files the session's own template set names are ever created or deleted. Other files in the
  folder are never listed, moved or touched.
- If a file with the same name already exists before the copy, the session refuses (exit code 2).
  It cannot tell whether that file is a leftover or the user's, so it never overwrites or deletes it.
- The folders `PolicyDefinitions` and `PolicyDefinitions\en-US` must already exist. If not, the
  session refuses instead of creating folders it would then have to remove.

## 9. Applied registry values left behind

Classic gpedit may apply a saved policy to the live registry through a policy refresh, and the
capture templates write only below `Software\Policies\BWC-Oracle` (a key nothing reads).

- Restore deletes exactly four keys with `DeleteSubKeyTree`: `HKLM` and `HKCU` `Software\Policies\BWC-Oracle`
  and `HKLM` and `HKCU` `Software\BWC-Oracle-Gpedit`. A guard compares each path against that
  list before any delete. No other key is ever deleted or written.
- After deleting, it opens each key again and fails the restore if one still exists.
- Not touched: the policy engine's own bookkeeping (for example the Group Policy `History` and `State`
  keys under `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Group Policy`). A refresh may add entries
  there that name the probe. They are harmless and the snapshot revert removes them.

## 10. MMC console state changed

MMC saves per-user console changes (column widths, tree width, view mode, last selection) to
`%APPDATA%\Microsoft\MMC\gpedit` when it closes, and the probe changes the selected tab and node.

- The file or folder is backed up and restored like the GroupPolicy folder. A file that did not exist
  is deleted. The parent `MMC` folder is left in place if MMC created it (an empty folder is
  harmless).

## 11. Refresh applying the probe policy to the live registry

- The session never calls `gpupdate`, `RefreshPolicyEx`, or any refresh API. Classic may refresh on its
  own after OK; the probe records, after each OK, whether `HKLM\Software\Policies\BWC-Oracle\Probe`
  appeared (this answers matrix group G). Restore deletes the keys (case 9).
- The templates write only to `BWC-Oracle`, never to a key a program reads, so what a capture adds cannot change
  machine behavior in the meantime.
- What a capture takes away can. The matrix empties the GroupPolicy folder before every case (matrix document, section 6).
  A refresh in that time drops the policies of the machine from the live registry. The restore puts the files back but
  runs no refresh, so those policies are applied again only by the next one. On a computer that has local policies of
  its own, run `gpupdate /force` after a matrix run, or go back to the VM snapshot.

## 12. Run unelevated

Classic refuses to open without administrator rights, and GroupPolicy cannot be backed up for restore
without write access.

- Without elevation, every session command except `status`, `probe --dry-run` and `selftest` refuses
  with exit code 2 and a message that tells the user to start the tool from an administrator
  terminal. A filtered token is not elevated. `restore` with no manifest only reports that there is
  nothing to restore; with a manifest it refuses unless elevated.
- The tool never self-elevates, never uses the `runas` verb and never shows a UAC prompt. The mmc.exe
  child is started with `UseShellExecute = false`, so it inherits this process's elevation.
- The check is made before the GUI mutex, before reading the manifest, and before any backup.

## 13. Run over SSH or on a non-interactive desktop

- The session refuses (exit code 2) when `Environment.UserInteractive` is false, when the process runs
  in session 0, when the window station is not `WinSta0`, or when `SSH_CONNECTION`, `SSH_CLIENT` or
  `SSH_TTY` is set. UI Automation and key input need the interactive desktop.
- A locked workstation or secure desktop makes UI Automation return nothing; the probe steps that
  need a window time out and record the failure (case 17). The restore still runs.

## 14. GUI mutex held by another run

- The session takes `Local\BwcGuiTestLock` through the existing `GuiLock`, waits up to 15 minutes and
  then fails before any change. The backup is made after the mutex is held, so an E2E run that holds
  the mutex cannot interleave with it. `GuiLock` handles an abandoned mutex.
- The mutex is process-wide for the user's session. The elevated tool and an unelevated E2E run share
  it only when they run in the same logon session, which is the case on the VM.

## 15. Two sessions at the same time

- The second command sees the mutex held and waits, then finds the manifest the first one wrote and
  refuses. `gpedit restore` takes the mutex too, so it cannot run while a capture is active. It
  never closes a process it did not record.
- A shared restore lock inside the process stops the Ctrl handler and `finally` from running restore
  at the same time, and the steps of the body from changing a live folder during or after a restore (case 2).

## 16. Classic UI differs from expectations

The tree, the tabs, the dialog and the menus are located through UI Automation by name and control
type, with Windows version and language differences possible.

- Every probe step is wrapped: the step records success or the exception, a screenshot is taken where
  a window exists, and the run continues when it is safe. A step that needs a dialog closed first
  checks that no dialog of the mmc process is open and skips otherwise.
- A step never clicks or invokes anything it did not identify by exact role and name. Menus are only
  expanded and collapsed, never invoked, except File > Exit at the end.
- Output goes to `probe.json` after every step, so a hang or a crash keeps all earlier results.
- Probe policies (Zeta, Alpha) are set by name; if a name is not found the step fails and no other
  policy is touched. The restore deletes whatever was saved.
- An unexpected modal dialog from MMC (an error, a "save console settings" question) is recorded with
  its text and buttons and a screenshot. The probe does not answer it. The restore closes MMC.

## 17. Timeouts and hangs

- Every wait is bounded (window start 90 seconds, tree population 30 seconds, dialog open 15 seconds,
  file change 5 seconds). On a timeout the step fails and the run continues or ends.
- A hung MMC does not block the restore: restore kills only the recorded mmc.exe after the 5 second
  wait (case 4).
- A hung UI Automation call blocks the tool thread. The user ends the tool with Ctrl+C (case 2) or
  closes the terminal; the restore handler runs, or `gpedit restore` repairs it afterwards.

## 18. Probe-specific state

- Probe policies are saved by classic into `Machine\Registry.pol`, `gpt.ini` and possibly
  `comment.cmtx`. All three are inside the backed up folder and are restored (case 6).
- The last probe steps return both probe policies to Not Configured, but the session does not rely on
  that: the folder is restored from the backup anyway.
- Probe output files (`probe.json`, `probe/*.png`, `*.hex` text inside the JSON) hold Microsoft UI text
  and local state. They stay under `artifacts/` and are never tracked. The JSON writer redacts the
  user's SID and the machine name.

## 19. Self test

- `gpedit selftest` runs the same session code against a sandbox folder under
  `artifacts/oracle/gpedit/selftest/` (fake GroupPolicy, PolicyDefinitions and MMC state) and one
  registry key, `HKCU\Software\BWC-E2E\oracle-gpedit-selftest`. It never reads or writes the real
  folders, never starts mmc.exe, and needs no elevation. It mutates the sandbox in each way listed
  above (edit, delete, add, template collision, leftover registry value, re-run with a manifest,
  crash simulated by skipping the restore, then `restore`, a restore during a matrix reset) and writes
  `artifacts/oracle/gpedit/selftest.json` with a pass or fail line per case.
- The sandbox is selected only by this command, never by an environment variable or an option of the
  real commands, so a capture cannot be redirected by accident.

## 20. Stale result list picked

MMC keeps one list view window per node it has shown. A list left from an earlier node (for example the
children of Windows Settings) still reports not offscreen through UI Automation, so choosing the first
`SysListView32` that is not offscreen returned the wrong rows: the first elevated run could not find
`Probe Options` and every later step failed.

- The probe lists every `SysListView32` and scores it: the native window is visible (`IsWindowVisible`,
  which includes all parents), its rectangle is non-empty and inside the main window, its header has
  Setting and State, and UI Automation does not report it offscreen. Only a visible, on-screen list is
  used.
- The list is looked up again for each use (after navigation, after each tab switch, after each dialog
  closes). Opening a policy retries every 500 ms for 20 seconds. Hidden lists are searched only after
  10 seconds, and the failure message lists every list with its hwnd, visibility, headers and rows.
- The hwnd of the list that was used is recorded as `listHwnd` in the navigate, result-list,
  options-dialog and byteorder steps, so a wrong choice is visible in `probe.json`.
- Rows are matched by display name containing the policy name (the probe ADML names them
  "Probe Zeta setting" and so on).

## 21. DPI virtualization (coordinates in the wrong place)

The first elevated runs showed screenshots at half size and clicks that missed at a 200% display scale:
a process that is not DPI aware gets virtualized window rectangles and mouse coordinates.

- Every gpedit command calls `GpeditDpi.Ensure()` first, before any UI Automation or window call, and
  sets per-monitor v2 awareness for the process. If the process awareness is already fixed and the call
  fails, it sets the awareness of the current thread, which is the thread that runs the probe.
- The result is written to `probe.json` as `dpiAwareness` (call results, last error, awareness value).
- When this thread is not per-monitor v2 aware after that, every coordinate click is refused (section 23).

## 22. Tabs of the HTML view clicked by coordinates

The Extended and Standard tabs are HTML elements inside the MMC view (an `Internet Explorer_Server`
pane). They offer `InvokePattern` only, and their reported rectangle can be in another coordinate
space. A click on it landed on a tree item and moved the tree selection away from BWC Probe.

- Tabs are switched only with `InvokePattern`. A tab without it is skipped and recorded (`skipped`,
  `reason`); it is never clicked.
- The IE subtree repeats the same tab elements many times, so tabs are de-duplicated by name and
  rectangle before use.
- After the tab test the probe checks that the list shows the probe rows again and, if not, invokes
  Extended and then Standard until it does (`listShownAtEnd`).

## 23. A coordinate click lands on the wrong window

- Every click goes through `ProbeClickGuard`. It refuses unless the thread is per-monitor v2 aware, the
  element belongs to the mmc.exe the probe started, its rectangle is usable, the click point is inside
  the native window rectangle of the element (or of its nearest window ancestor), and `WindowFromPoint`
  at that point is that window or one of its children. A refused click throws, so the step records
  why (`click refused: ...`) and nothing is clicked.
- Patterns and keys come first everywhere. Opening a policy row uses SelectionItem, focus, then Enter;
  a guarded click and a guarded double click are fallbacks. The method that worked is recorded as
  `openedVia`, with the focused element before Enter in `notes`.

## 24. Tree selection moved away from BWC Probe

An earlier step, a stray click, or MMC itself can change the selected node, so the list then shows other
rows.

- Before every policy is opened, the probe checks that the selected tree item is BWC Probe and that the
  visible list holds the probe rows. If not, it navigates again once and records that it had to
  (`notes`: "re-navigated ..."), with the selection and row state before and after.
- If the rows are still missing, the open fails with the list dump from section 20.

## 25. A case reset closes an mmc.exe that the session did not record

The matrix runner closes stray consoles before each case and in its watchdog (matrix document, section 22). That close may only touch a
process that this session started, so it uses the same record as restore (section 4).

- The only source of process ids is the manifest's `Processes` list, exposed as `GpeditContext.StartedProcesses`. Each entry is written to
  the manifest on disk before `StartMmc` returns.
- An entry closes a live process only when pid, process name and start time in UTC ticks all match. A mismatch is skipped, so a pid that
  another program reused is never killed.
- An entry with no usable pid or start time refuses the close. No process is killed, the case fails with a message that names the
  manifest, and the manifest stays, so `gpedit restore` still sees it.
- A console the user opened by hand is not in the manifest and is never closed.
