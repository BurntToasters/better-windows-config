# Open checks

Checks that no release so far has evidence for. Each one needs a machine or a person that the
automated gate does not have. Record the result, the commit, and the machine in the release
candidate notes when one is done, then remove its line here.

- Native ARM64 execution of the shipped apps and the installer on a real Arm64 device.
- On Windows 10 version 2004 (build 19041) or later, install 0.4.0 or later, upgrade from an earlier version, and open each of the five apps.
- Reboot path: the installer's restart-first refusal, then a reinstall after the restart.
- Live remote registry: a rename that collides with a key another writer creates on the remote
  computer during the rename.
- A real system high-contrast theme switch while every app is open (the E2E only uses the
  `BWC_E2E_HIGH_CONTRAST` override).
- The Windows "Text size" setting at 150% and above with every app open (the E2E only uses the
  `BWC_E2E_TEXT_SCALE` override).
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
- The Local Security Policy icon at Start menu and taskbar sizes. The tool uses the shared `bwc.ico` until a dedicated icon is approved. Record the approved icon with the release candidate.

## Added by the 0.4.1 audit

Details are in [the 0.4.1 audit](docs/audits/0.4.1.md#open-after-041) and its "Not fixed in 0.4.1" list.

- The black Hub window: if the first Hub start shows a title bar and a black body, record the time, the
  foreground window, and whether a resize or a minimize and restore paints it.
- An elevated run of `node scripts/elevated-runner/run.js` after the 0.4.1 runner changes. It also covers
  the real service contract tests and the AppLocker and Group Policy interop cases.
- The GUI remote registry tests with the RemoteRegistry service started (14 tests, see
  `tests/Bwc.E2E/expected-skips.e2e.txt`).
- One classic capture with the changed `tools/Bwc.Oracle.Capture`, on a desktop with another `mmc.exe` open.
- Classic Registry Editor: a multi-line string and a hex continuation in a .reg file, short root names in
  sections, and Find on "Straße". Classic Group Policy: the bytes of an edited list row and multiText order.
- Registry permissions under a parent with a NULL DACL, and a delete that only the parent key allows.
- The installer lock held by another process, a locked file at uninstall, and a move of each app between
  two monitors with different DPI.
- Services: the reboot recovery action without the shutdown privilege, a built-in account with no password,
  a three-part path from the object picker, and Manual with delayed start.
- Local Security Policy: AppLocker under PowerShell Constrained Language Mode and its 30 second limit, and
  the form in which Windows returns firewall addresses.
- `File.Replace` errors 1176 and 1177 in the policy file writer.
- Decision: should a stable release need a GUI E2E result? Today `scripts/lib/release-policy.js` accepts a
  quick gate without one.
