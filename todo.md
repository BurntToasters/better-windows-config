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
- The first elevated run of the live-save cases on this branch. Account Policies, basic and advanced
  Audit Policy, User Rights Assignment, Security Options, Windows Defender Firewall rules, AppLocker
  rules, and Encrypting File System recovery agents have elevated live save and restore cases.
  Software Restriction Policies has a read-only elevated case only, because the shipping editor cannot
  create SRP; a live SRP edit stays open for a machine that already has SRP defined.
- The classic MMC comparison (oracle) for Local Security Policy, from an Administrator PowerShell with
  Local Security Policy open, in two separate commands:
  `node scripts/oracle.js --tool secpol --only inventory --skip-build`
  `node scripts/oracle.js --tool secpol --only properties-batch --allow-elevated-reader --skip-build`
- The Local Security Policy icon at Start menu and taskbar sizes. The tool uses the shared `bwc.ico` until a dedicated icon is approved. Record the approved icon with the release candidate.
