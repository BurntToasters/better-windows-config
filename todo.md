# Open checks

Checks that no release so far has evidence for. Each one needs a machine or a person that the
automated gate does not have. Record the result, the commit, and the machine in the release
candidate notes when one is done, then remove its line here.

- Native ARM64 execution of the shipped apps and the installer on a real Arm64 device.
- On Windows 10 version 2004 (build 19041) or later, install 0.4.0 or later, upgrade from an earlier version, and open each of the six apps.
- Reboot path: the installer's restart-first refusal, then a reinstall after the restart.
- Live remote registry: a rename that collides with a key another writer creates on the remote
  computer during the rename.
- A real system high-contrast theme switch while every app is open (the E2E only uses the
  `BWC_E2E_HIGH_CONTRAST` override).
- The Windows "Text size" setting at 150% and above with every app open (the E2E only uses the
  `BWC_E2E_TEXT_SCALE` override). Also change it while Edit Binary Value is open: the columns must fit the digits before
  and after the change.
- Browse Services on a second Windows computer. Check the displayed target, service list, read-only Properties, and the message returned when the Windows account lacks read permission.
- A service account change on an owned test service, including the logon-right prompt and the next start under that account.
- Services error reporting on a machine where Defender or Windows Defender Application Control blocks the test service.
- The Services icon at Start menu and taskbar sizes. Record the approved icon with the release candidate.
- Native ARM64 execution of Local Security Policy on a real Arm64 device.
- Local Security Policy on Windows 10 version 2004 (build 19041) or later.
- Local Security Policy on a domain-joined machine: domain policy shows as effective, and local edits stay local.
- A live account lockout save and restore. The elevated `account` case edits only the password
  history size.
- A live Software Restriction Policies edit on a machine that already has SRP defined. The shipping
  editor cannot create SRP, so the elevated case is read-only.
- The Registry Editor silent exit: in full x64 gate 1 attempt 1 on `8a6b7a3`, the relaunched process
  in `FindTests.Find_RestoresOnlyCursorIdentityAfterMatchingLargeData` (check `find.cursor.restart-next`)
  was observed gone by the time of failure; the 15 s `WaitForTreeSelection` timed out. `aliveMs=15464.6`
  measures through disposal, not the precise exit time. No crash event or dump was recorded, and the
  cause is unknown. It passed 10 of 10 isolated reruns, the two later gates and both `f925ca8` gates.
  Diagnostics are implemented in `fcc6243` (PID, exit code when available, bounded isolated log
  retention); inspect any recurrence. Evidence: `artifacts/e2e/0.4.0-rc/gate-1-fail-1/`.
- The classic Security Policy comparison: 18 unknown cells, incomplete frame and menu evidence
  including three truncated toolbar searches, a missing `Explain` tab on 234 BWC counterparts,
  and unverified classic editor behavior, pickers and precedence. The read-only inventory and
  properties batch passed on 2026-12-14, and the earlier `c4d582e` crash attribution to the
  December 9 updates is withdrawn. Details:
  [0.4.0 audit](docs/audits/0.4.0.md#2026-12-14-classic-comparison).

## Added by the 0.4.1 audit

Details are in [the 0.4.1 audit](docs/audits/0.4.1.md#open-after-041) and its "Not fixed in 0.4.1" list.

- Classic Registry Editor: a REGEDIT4 export of `hex(1)` data with a character that the ANSI code page does
  not have. BWC writes `?` for it.
- One classic capture with the changed `tools/Bwc.Oracle.Capture`, on a desktop with another `mmc.exe` open.
- Classic Registry Editor: a multi-line string in a .reg file, short root names in sections, and Find on "Straße". Classic Group Policy: the bytes of an edited list row and multiText order.
- Registry permissions under a parent with a NULL DACL, and a delete that only the parent key allows.
- The installer lock held by another process, a locked file at uninstall, and a move of each app between
  two monitors with different DPI.
- Services: the reboot recovery action without the shutdown privilege, a built-in account with no password,
  and a three-part path from the object picker.
- Local Security Policy: AppLocker under PowerShell Constrained Language Mode and its 30 second limit.
- `File.Replace` errors 1176 and 1177 in the policy file writer.

## Added by the 0.4.2 audit

Details are in [the 0.4.2 audit](docs/audits/0.4.2.md). The ids are those of its findings.

- Windows in another display language: the favorites and the last key of the classic Registry Editor (REG-17), and
  advanced audit rows that the classic editor wrote (GPE-12).
- Two monitors with different scaling: every app opens again where it was closed.
- The taskbar at the top or the left edge: a maximized app that is closed and opened again keeps its normal place
  (UIS-14).
- Sign out of Windows with each app open: the window place and the view settings are there after the next sign-in
  (UIS-13).
- A second signed-in user has a tool open while the first one installs an update: the message names the other session
  (HUB-10).
- Narrator: the selected row in the lists (UIS-05), the hex editor (UIC-21), and progress and result in the Hub (HUB-16).
- The account picker with an object that has no SID (UIC-25), and a double click on the scroll bar of a list with
  columns (UIC-24).
- Classic Services: the text of the Log On As column for a per-user service without an account (SVC-17).
- Classic Local Group Policy Editor: the filter for commented settings with a comment of only spaces (GPE-07).
- An uninstall with a file in use: the message that a restart is needed (HUB-17).
- The Windows "Text size" setting changed to 150 percent while Edit Binary Value is open: the columns still fit (UIC-17).
- The Windows "Text size" setting at 110 or 130 percent with a long binary value: a drag at the end of the value selects
  the bytes under the pointer, and PageDown moves by one page.

## Added by 0.5.0

- Task Scheduler: a task with "Run whether user is logged on or not" and the real Windows password, saved, started while
  nobody is logged on, and then edited again (docs/parity/taskschd-inventory.md, section 8).
- Task Scheduler: Connect to Another Computer with a second Windows computer. Check the title, the tasks, the history, that
  every command which changes something is off, and the message when the account has no rights there.
- Task Scheduler on Windows 10 version 2004 (build 19041) or later, and on a real Arm64 device.
- The Task Scheduler icon at Start menu and taskbar sizes. It is still a copy of the suite icon.
