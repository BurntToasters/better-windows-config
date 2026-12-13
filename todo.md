# Open checks

Checks that no release so far has evidence for. Each one needs a machine or a person that the
automated gate does not have. Record the result, the commit, and the machine in the release
candidate notes when one is done, then remove its line here.

- Native ARM64 execution of the shipped apps and the installer on a real Arm64 device.
- On Windows 10 version 2004 (build 19041) or later, install and upgrade 0.3.0 and open each of the four tools and the Hub.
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
  exited by itself about 15 s after start, with no crash event or dump. It passed 10 of 10 isolated
  reruns and the two later gates. Add diagnostics (exit code and a kept product log on unexpected
  exit) so a recurrence can be explained. Evidence: `artifacts/e2e/0.4.0-rc/gate-1-fail-1/`.
- The classic MMC comparison (oracle) for Local Security Policy, from an Administrator PowerShell with
  Local Security Policy open, in two separate commands:
  `node scripts/oracle.js --tool secpol --only inventory --skip-build`
  `node scripts/oracle.js --tool secpol --only properties-batch --allow-elevated-reader --skip-build`
  On 2026-12-13 the classic console crashed on this VM at the first inventory read, twice:
  `mmc.exe` fail-fast 0xc0000409, sub-code 0xa, Application Error events at 07:51:31Z and
  07:55:04Z. `mmc.exe` was replaced by the December 9 updates (KB5137282, KB5135565); the
  December 3 runs, before those updates, did not crash it. Partial artifacts:
  `artifacts/oracle/secpol/inventory/20261213T075132Z-928dd586.json` and `20261213T075505Z-cf683c18.json`.
  The properties batch refused both times because the console was not the foreground window.
  Run again after a Windows fix, or on a machine without these updates.
- The Local Security Policy icon at Start menu and taskbar sizes. The tool uses the shared `bwc.ico` until a dedicated icon is approved. Record the approved icon with the release candidate.
