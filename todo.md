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
