# Elevated E2E runner

Some E2E and registry tests need an administrator token, for example a hive save and restore
through `SeBackupPrivilege` and `SeRestorePrivilege`. Those tests are tagged
`[TestCategory("Elevated")]`. Normal runs (`scripts/test-e2e.js`, `scripts/test-all.js`) skip them,
so ordinary development never needs admin and never shows a UAC prompt.

The elevated runner is an opt-in way to run only the Elevated tests. A scheduled task,
"BWC Elevated E2E", runs them in an elevated process for your user. Agents and developers start the
task with `scripts/elevated-runner/run.js`, which does not elevate and does not show a UAC prompt.

## Security trade-off

Read this before you install it.

- The task runs elevated code from this checkout. `test-e2e.js` runs `dotnet test` on the test
  projects and runs the app publish, and both come from this repo. Anything that can change files in
  this checkout (an agent, a dependency update, an edited script or test) can get code run as
  administrator the next time the task runs.
- Residual risk, in plain words: the runner protects only itself. Its copy in
  `%ProgramData%\BwcElevatedRunner` can be changed only by Administrators and SYSTEM, and
  `install.ps1` refuses to reuse a folder that a link or a non-administrator owns. It does not
  protect the checkout that the runner builds and tests. Whatever is in that checkout runs as
  administrator when the task runs.
- The task is disabled as the first step of every run, before any check or repository code runs, and
  again at the end, including a refused run. You must enable it again for each run. A forgotten enable
  is not a risk; a left-on task is, so the runner turns itself off.
- The runner uses only the machine PATH plus `System32`. It does not use the user PATH, because a
  user-writable folder on that PATH could supply a tool to the elevated run.
- Prefer a disposable Windows VM with a copy of the repo for this. Use the runner on your
  everyday machine only if you accept the risk above.
- The task runs only for your user, only when you are logged on at the desktop, and only when
  started. It has no triggers.

## What it does

`install.ps1` (run once, elevated) does these things:

- refuses to run unless the PowerShell is already elevated, and never elevates itself;
- refuses to reuse an existing `%ProgramData%\BwcElevatedRunner` (or its files) that is a link or
  junction, or that is owned by anything other than Administrators or SYSTEM. It stops and changes
  nothing; run `uninstall.ps1` from an elevated shell, then install again;
- refuses a `node.exe` that is not under `%ProgramFiles%`, `%ProgramFiles(x86)%`, or `%SystemRoot%`,
  because the task runs node elevated and a normal user must not be able to replace it;
- copies `run-elevated.ps1` to `%ProgramData%\BwcElevatedRunner\run-elevated.ps1`, with the owner set
  to Administrators and an ACL that only Administrators and SYSTEM can modify (your user gets read
  access);
- records this checkout and the `node` path in `%ProgramData%\BwcElevatedRunner\config.json`;
- registers the task "BWC Elevated E2E" for the current user, interactive, with "Run with highest
  privileges". The action is a fixed command: PowerShell runs the copied runner with no arguments.
  The task has no triggers and is disabled unless you pass `-Enable`.
- with `-Marker`, writes the empty `%ProgramData%\BwcElevatedRunner\real-save.marker` with the same
  Administrators-only ACL. An install without `-Marker` removes an existing marker.

When the task runs, `run-elevated.ps1` does only this:

1. limits `PSModulePath` to the module folders of Windows, so no command loads a module from the user
   profile, then disables the scheduled task "BWC Elevated E2E" before any other step. If that fails,
   it stops before running anything and records `status=fail` with `taskDisabled=no`;
2. checks that it is elevated and that it takes no arguments;
3. reads the repo and node paths from `config.json`, checks that the repo is a real folder (not a
   link or junction) and a BWC checkout, and checks that the node file exists;
4. sets the PATH to `System32` and the machine PATH only, removes `NODE_OPTIONS`, `NODE_PATH`,
   `BWC_*`, `DOTNET_*`, `MSBuild*`, `COMPlus_*`, `CORECLR_*` and `TESTINGPLATFORM_*` from its environment
   before any node, dotnet or test process starts, then maps the node architecture to the host RID (`win-arm64` or
   `win-x64`);
5. checks the E2E publish folder `publish/<rid>-e2e` and the ship publish folder `publish/<rid>`
   with `scripts/flavor-metadata.js`. The E2E folder must be flavor E2E, with `asInvoker` in every
   exe head, and the ship folder must be flavor ship. The gpedit interop tests start the ship
   editor from that folder;
6. runs `node scripts/test-e2e.js --rid <rid> --flavor e2e --filter "TestCategory=Elevated"` from
   that repo, and nothing else;
7. disables the scheduled task again on every path, including startup errors when possible, and
   records `taskDisabled=yes` (or `no`) in `last-run.txt`. If disabling fails at the end, a passing
   test is finalized as `fail`;
8. writes its log to `%ProgramData%\BwcElevatedRunner\logs\<runId>.log` and its state to
   `%ProgramData%\BwcElevatedRunner\last-run.txt`, then exits.

`run.js` (non-elevated) does this:

1. checks that the task exists and is enabled. If not, it prints the install or enable command and
   exits 2. If the task is already running, it refuses with exit 2 and starts nothing, so two runs
   never share a checkout;
2. checks that the recorded checkout is the one `run.js` is in. If not, it refuses, so results never
   come from a different tree. Re-run `install.ps1` from the other checkout to switch;
3. checks the E2E publish folder and the ship publish folder, and asks for a build if either is
   missing or wrong;
4. starts the task with `schtasks /Run /TN "BWC Elevated E2E"`, polls the task state and
   `last-run.txt`, and stops after 60 minutes. The task disables itself before it writes its final
   record, so a stop is followed by a 60 second wait for that record before the run counts as
   NOT RUN. A `pass` record is accepted only when `taskDisabled=yes`; missing or `no` is a failure;
5. prints the result and the artifact summary from `artifacts/e2e/result-<rid>-e2e.json`.

## Commands

Run the install, enable, and disable commands from an elevated PowerShell in the checkout. The
others run from a normal shell.

```powershell
# Once: install the task, disabled. Elevated.
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\elevated-runner\install.ps1

# Before a run: enable the task. Elevated. The runner disables it first, and again when it finishes.
# Without the marker, 13 tests of the real policy are skipped and the run ends with exit 1 (see Results).
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\elevated-runner\install.ps1 -Enable

# Once: authorize the real policy save by the gpedit interop tests, and enable the task. Elevated.
# An install without -Marker removes the marker, so include it in the enable command for this run.
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\elevated-runner\install.ps1 -Marker -Enable

# Build the E2E publish the runner tests and the ship publish the interop tests start. Normal shell.
node scripts/dotnet-build.js --rid win-arm64 --flavor e2e
node scripts/dotnet-build.js --rid win-arm64 --flavor ship

# Before the first run, and again after any rebuild of the installers: write the installer inputs. Normal shell.
# It builds the two E2E setups (versions A and B) and records them in artifacts/e2e/installer-inputs.json.
node scripts/test-installer-e2e.js --prepare --rid win-arm64

# Run the Elevated tests and wait for the result. Normal shell. Never needs UAC.
node scripts/elevated-runner/run.js

# After a run that was stopped early, or to be sure: disable the task. Elevated.
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\elevated-runner\install.ps1 -Disable

# Remove the task and %ProgramData%\BwcElevatedRunner. Elevated.
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\elevated-runner\uninstall.ps1
```

The runner starts the tests with no arguments and no environment, so it cannot build the installers or pass their
paths. `--prepare` is that step. It runs unelevated and writes `artifacts/e2e/installer-inputs.json` (rid, and for each
setup its path, version, size, and SHA-256). Without the file, or when it is for another rid or a setup was rebuilt
since, the eight installer tests below report Inconclusive (not run) with the command to run. Run `--prepare` last,
after the E2E publish build, so the recorded setups match what the runner tests.

`install.ps1 -Enable` and `-Disable` both need an elevated shell. A later `install.ps1` without
a switch registers the task again and leaves it disabled. The marker is separate: `-Marker` writes
it, and any install without `-Marker` removes it. The marker folder is owned by Administrators, and
only Administrators and SYSTEM can write it, so only an elevated install can create the marker.

## Results

`run.js` exits with one of these codes:

| Exit | Meaning |
|---|---|
| 0 | Every selected test ran and passed, all recorded checks passed, and the task disabled itself. |
| 1 | An Elevated test failed or was skipped, or the runner failed after it started (for example, the task could not be disabled). A test is skipped when its prerequisite is missing: the marker for the 13 tests of the real policy, or `--prepare` for the installer tests. `testRun` in the result artifact has the number of failed tests and the name of each skipped one. |
| 2 | Not set up, or the runner refused before any test ran. The message says what to do. |
| 3 | NOT RUN. The task did not start, stopped without a final result, or timed out, or no Elevated test ran. |

An Elevated run that is not elevated never reports PASS. `test-e2e.js --filter TestCategory=Elevated`
run from a normal shell exits 3 with NOT RUN.

## Which tests are Elevated

The runner selects tests tagged `[TestCategory("Elevated")]`. Its preflight checks elevation before starting the test host. Individual tests also check the privileges and fixtures they require.

The E2E tests (`tests/Bwc.E2E`) are run by `run.js` through `test-e2e.js --filter "TestCategory=Elevated"`.
That filter selects 39 cases: 29 tagged test methods, and the ten shared SCM contract cases that
`RealScmContractTests` inherits. The list below names them by file:

- `Services/RealScmContractTests.cs` runs ten shared contract cases. They read service configuration and dependencies, exercise start/pause/continue/stop (also for a service that gives no wait hint or reports its pending state late), change and restore the start mode and the recovery actions, verify Win32 error codes, and check cancellation before dispatch. Each case creates run-owned services under LocalService and checks their removal on disposal. To verify Services, look for ten passing `test.RealScmContractTests.*.outcome` entries in the run-specific JSON. The unelevated fixture-policy tests cover directory and permission checks separately. See the [fixture contract](failure-modes/scm-fixture.md).
- `Permissions/PermissionsTests.cs`: `Permissions_ElevatedAddAndRemoveAudit` (adds and removes an audit entry on
  a sandbox key; SeSecurityPrivilege) and `Permissions_ElevatedOwnerToAdministratorsAndBack` (owner to
  Administrators and back; SeRestorePrivilege and SeTakeOwnershipPrivilege).
- `Hives/HiveMountTests.cs`: `Hives_ElevatedLoadAndUnloadRoundTripThroughTheMenu`. It exports a sandbox key as a hive
  file, loads it with File > Load Hive under `HKEY_USERS\BWC-E2E-<run-id>`, checks the Key Name prompt against the
  classic layout (RT_DIALOG 104), checks the mounted values, unloads it with File > Unload Hive, and checks that the
  mount is gone. Its `finally` unloads a mount that is left and deletes the hive file. It needs SeBackupPrivilege and
  SeRestorePrivilege. Failure modes: `docs/failure-modes/hives.md` section 14.

- `Installer/InstallerMachineTests.cs`: nine tests that run the E2E `/MACHINE` setup (it needs the elevated token the
  task has, and never prompts). They need `--prepare` (above). Failure modes: `docs/failure-modes/installer-e2e.md`,
  43 to 81, 152 and 153. Each test uses its own run id and writes only the names below; `finally` removes them.
  - `InstallerMachine_FreshInstallOfB`: installs B. Checks the files, the HKLM key (64-bit view, nothing under
    WOW6432Node), the `_?=` uninstall strings, the six all-users shortcuts and their AppUserModelIDs, and that the
    folder inherits from Program Files with no write access for Users.
  - `InstallerMachine_RawDirNamingAnotherFolderIsIgnored`: B is installed per machine with `/D=` naming a folder the
    test owns inside its run folder. B goes to Program Files and that folder is unchanged.
  - `InstallerMachine_ElevatedUpdateThroughHelperChain`: the real `BwcUpdate.exe --apply-elevated` starts a signed
    stand-in installer from `<install dir>.upd<32 hex>`. Checks the hash, the command line, the elevated token, TEMP
    and TMP in the copy, the protected ACLs (SYSTEM and Administrators only), and the removal of stale copies.
  - `InstallerMachine_LaunchHubStartsAtMediumIntegrity`: `--launch-hub` from the elevated test starts the (stand-in)
    Hub at medium integrity through the desktop shell.
  - `InstallerMachine_CloseRunningClosesElevatedRegedit`: `--close-running` closes an elevated Registry Editor of the
    test install (the shortcut checks of the other tests read all six product shortcuts and their AUMIDs),
    and the helper's token shows SeDebugPrivilege enabled while it scans.
  - `InstallerMachine_UninstallThroughTheUninstallString`: the QuietUninstallString (in place, `_?=`) removes the key,
    shortcuts, files, and `.upd`. Only `Uninstall.exe` may be left, queued for the restart.
  - `InstallerMachine_DowngradeIsRefusedAndSameVersionRepairs`: A over B is refused with no change, and B over B
    repairs.
  - `InstallerMachine_SystemFoldersDoNotFollowTheEnvironment`: installs and uninstalls B with planted `ProgramData`,
    `ALLUSERSPROFILE`, and `SystemDrive` values. The shortcuts must be in the real all-users Start menu, and the planted
    folder stays empty.
  - `InstallerMachine_UninstallerRefusesAnotherFolder`: an uninstaller started with `_?=` that names another
    folder stops.
  The tests write only these paths, all named for the run id: `%ProgramFiles%\BWC-E2E<id>` and its siblings
  `<id>.new`, `<id>.old`, and `<id>.upd`; `HKLM\Software\BWC-E2E<id>` (64-bit view); the all-users Start menu folder
  `BWC-E2E-<id>`; and the per-user sandbox in the upgrade test (HKCU, a folder in %TEMP%, and its own Start menu folder). The in-place uninstaller
  may add entries for `Uninstall.exe` and the run folder to `PendingFileRenameOperations` under
  `HKLM\SYSTEM\CurrentControlSet\Control\Session Manager`. The test cannot remove them; they delete the leftover at
  the next restart and are recorded in the artifact. Results: `artifacts/e2e/installer-machine.json` (every check, plus
  the icacls and SDDL text of the folders). A stray key under `HKLM\Software\WOW6432Node\BWC-E2E` is reported, not deleted.

- `Taskschd/TaskschdElevatedTests.cs`: `TaskschdElevated_HistoryIsTurnedOnAndOffAndSetBack` switches the event log of
  the task history of this computer twice, so it ends as it was, and reads the state from Windows after each step.
- `Taskschd/TaskschdEditorTests.Elevated.cs`: `TaskschdElevated_OptionsOfAdministratorsAreSaved` makes two tasks in the
  folder `\BwcE2E-<run-id>` of the real Task Scheduler with the E2E app: one with a startup trigger, a sign-in trigger
  for any user and highest privileges, and one that runs as SYSTEM. The program they name does not exist. The folder is
  deleted at the end. Failure modes of both: `docs/failure-modes/taskschd-elevated.md`.

- `Gpedit/Interop/GpeditInteropTests.cs`: four tests that start the ship editor from `publish/<rid>` and drive the real
  Local Group Policy Editor in classic. They need the administrator marker
  `%ProgramData%\BwcElevatedRunner\real-save.marker`, which `install.ps1 -Marker` writes; without it they report
  Inconclusive. Tests 1 to 3 install the fixture templates (BwcOracle.admx, BwcOracleBase.admx and their ADML) into
  `%SystemRoot%\PolicyDefinitions`, back up any file they replace, and remove or restore them in `finally`. They back
  up the five real policy files (`gpt.ini`, `Machine\Registry.pol`, `Machine\comment.cmtx`, `User\Registry.pol`,
  `User\comment.cmtx`) and restore them byte for byte. They write only the BWC-Oracle fixture registry values. Test 4
  only starts the editor and asks the updater to close it.
  - `GpeditInterop_BwcWrites_ClassicReads`: the ship editor enables the fixture policy and presses OK, classic
    `gpedit.msc` shows Enabled, BWC sets Not Configured and presses OK, classic shows Not Configured.
  - `GpeditInterop_ClassicWrites_BwcReadsByFileCopy`: copies the classic-written step of golden
    `B/Pol_Value_Decimal` into the real policy folder, opens the dialog in the ship editor, and requires its state and
    shown options to equal the golden `before` read. It presses only Cancel, then restores the files.
  - `GpeditInterop_GroupG_LiveRegistryReplay`: replays all 29 cases of `goldens/G` through the ship editor
    (Machine, User, Class Both, OK, Apply+Cancel, Disabled, Not Configured, comment-only, Outside, Enabled/Disabled
    values, and all 7 element-type policies), comparing the five policy files byte for byte and comparing the four
    `BWC-Oracle` registry roots at 0, 4, and 8 s (with the documented `RP_FORCE` expectation on the 8 classic
    version-collision cases). Writes `artifacts/e2e/visual/gpedit/gpedit-interop-groupg.json`.
  - `GpeditInterop_UpdateClosesElevatedEditor`: starts the ship Local Group Policy Editor elevated, and the ship
    `BwcUpdate.exe --close-running --install-dir publish/<rid>` must close it.
  Failure modes: `docs/failure-modes/e2e-harness.md`, section 49.

- `Secpol/SecpolElevatedReadOnlyTests.cs`: `SecpolElevated_ReadOnlyShippingAccountPolicyMatchesNative` reads the
  shipping account-policy page and compares it, read only, with the local SAM values.
- `Secpol/SecpolFirewallRealSaveTests.cs`: `SecpolFirewallRealSave_ReadOnlyPreflightCapturesEvidenceAndKeepsWritesBlocked`
  is a read-only preflight that captures evidence and keeps writes blocked. Its other test is not Elevated.
- `Secpol/SecpolLiveSaveTests.cs`: two tests that save the shipping `BwcSecpol.exe` into the real local Group Policy
  folder and restore it. Each saves an override equal to the effective value read just before, so a background refresh
  changes nothing. `SecpolLiveSave_AccountPasswordHistoryEffectNeutralSaveAndRestore` writes `PasswordHistorySize` in
  `[System Access]` of `Machine\Microsoft\Windows NT\SecEdit\GptTmpl.inf`. `SecpolLiveSave_AuditCredentialValidationEffectNeutralSaveAndRestore`
  writes one row for Audit Credential Validation to `Machine\Microsoft\Windows NT\Audit\audit.csv`. Both read the
  effective value without any policy tool (NetUserModalsGet, AuditQuerySystemPolicy). They need the administrator marker
  `real-save.marker`, which `install.ps1 -Marker` writes; without it they report Inconclusive and launch nothing. If the
  setting is already configured locally, or `gpt.ini` is absent, they report Inconclusive before any edit. In `finally`
  they restore the two files and any folder the save created from bytes held in memory, then compare bytes, presence
  and the real GPO tree with the snapshot. Each writes `artifacts/e2e/secpol-live-save/<run-id>/<account|audit>.json`.
  Failure modes: `docs/failure-modes/secpol-live-save.md`.
- `Secpol/SecpolLiveSaveUserRightsTests.cs`: `SecpolLiveSave_UserRightsFirmwareEnvironmentEffectNeutralSaveAndRestore`
  adds Administrators to Modify firmware environment values through the real Windows object picker, and saves an
  override equal to the effective list read just before the edit, so a background refresh changes no right. Failure
  modes: `docs/failure-modes/secpol-live-save-user-rights.md`.
- `Secpol/SecpolLiveSaveTemplateTests.cs`: two tests.
  `SecpolLiveSave_SecurityOptionsRecoveryConsoleTwoStepSaveAndRestore` saves the opposite value of the Security Options
  Recovery console row and proves that record, then saves the original value again.
  `SecpolLiveSave_BasicAuditDirectoryServiceAccessEffectNeutralSaveAndRestore` requires all four DS Access subcategories
  to report the same flags, and saves a Basic Audit override for the Audit directory service access row equal to them.
  Failure modes: `docs/failure-modes/secpol-live-save-template.md`.
- `Secpol/SecpolLiveSaveFirewallTests.cs`: `SecpolLiveSave_FirewallInertBlockRuleCreateEditDeleteAndRestore` creates one
  inert Block rule for a program that never exists, edits its description, and deletes it. It proves each step in the
  local firewall store through the NetSecurity CIM provider (`MSFT_NetFirewallRule`), and `finally` removes any rule
  that still carries its name. Failure modes: `docs/failure-modes/secpol-live-save-firewall.md`.
- `Secpol/SecpolLiveSaveAppLockerTests.cs`: `SecpolLiveSave_AppLockerAllowAllScriptRuleCreateRemoveAndRestore` adds one
  Allow rule for Everyone with path `*` under Script Rules through the shipping page, then removes it. It proves the
  write in the machine `Registry.pol` records and the `SrpV2` registry key, and the Application Identity service must
  stay stopped. Failure modes: `docs/failure-modes/secpol-live-save-applocker.md`.
- `Secpol/SecpolLiveSavePublicKeyTests.cs`: `SecpolLiveSave_EfsThrowawayRecoveryAgentAddRemoveAndRestore` generates one
  throwaway File Recovery recovery agent in the test, adds it through the shipping Encrypting File System page, then
  selects and removes it. No file is encrypted and no certificate store is touched. It proves the machine `Registry.pol`
  records and the EFS policy registry key. Failure modes: `docs/failure-modes/secpol-live-save-registry-pol.md`.
- `Secpol/SecpolLiveSaveSoftwareRestrictionTests.cs`: `SecpolLiveSave_SoftwareRestrictionUndefinedPolicyOffersNoWrite`
  visits the Software Restriction Policies page read only. With no local Software Restriction Policy defined, the page
  must render its undefined state, every command that would author a policy must stay absent or disabled, and the
  policy folder must be unchanged. It makes no edit and restores nothing. Failure modes:
  `docs/failure-modes/secpol-live-save-registry-pol.md`.

The six classes added alongside `SecpolLiveSaveTests` run only through the elevated runner and only when
`real-save.marker` exists; without it they report Inconclusive and launch nothing. Each ends Inconclusive on any unmet
gate, restores the policy folder byte for byte from bytes held in memory in `finally` (the read-only case makes no edit
and restores nothing), proves the restore with its own readers, and writes one JSON artifact under
`artifacts/e2e/secpol-live-save/<run-id>/` named for its case: `user-rights-firmware-environment`,
`security-options-recovery-console`, `basic-audit-directory-service-access`, `firewall-inert-block-rule`,
`applocker-script-rule`, `efs-recovery-agent`, `software-restriction-undefined`.

`Secpol/SecpolLiveCaseSupportTests.cs` is not Elevated: five tests self-test the shared live-case support in the normal
gate, on folders and keys under the run data root, open no window, launch nothing, and record
`secpol.livecase.support.<case>`; the one artifact they write is their own write-once probe,
`artifacts/e2e/secpol-live-save/<run-id>/secpol-livecase-support.json`.

The registry tests (`tests/Bwc.Registry.Tests`) are compiled in the E2E flavor, but `run.js` does not run them. Run
them yourself from an elevated shell, for example
`dotnet test tests/Bwc.Registry.Tests/Bwc.Registry.Tests.csproj -c Release -p:BwcFlavor=E2E --filter TestCategory=Elevated`:

- `RegistryHiveTests.cs`: `ElevatedSaveAndRestoreRoundTripStaysInsideTheSandbox`.
- `RegistryExportHiveTests.cs`: `ElevatedHiveExportReloadsInsideTheSandbox`.
- `RegistrySecurityPropagationTests.cs`: `PropagationOverAnAdministratorsOwnedChild`.
- `RegistrySecurityApplyTests.cs`: `ApplyPassesAuditEntriesDown`, `TakingOwnershipComesBeforeThePermissions`, and
  `ApplyWritesAForeignOwnerLast`.

Their rows in `docs/parity/regedit-audit.md` (MENU-005, MENU-006, DLG-007, DLG-008) cite a recorded elevated run as
their evidence. No runner and no gate step renews that evidence. Run the command above again after a change to the hive
or permission code, and record the date and the result in those rows.

## Files

| Path | Role |
|---|---|
| `scripts/elevated-runner/install.ps1` | Elevated: installs, enables, or disables the task. |
| `scripts/elevated-runner/run-elevated.ps1` | Fixed runner. Installed as a copy in ProgramData. |
| `scripts/elevated-runner/uninstall.ps1` | Elevated: removes the task and the ProgramData folder. |
| `scripts/elevated-runner/run.js` | Non-elevated entry point. Starts the task and waits. |
| `scripts/elevated-runner/elevation.mjs` | Elevation check shared with `test-e2e.js` and the launch helper. |
| `scripts/elevated-runner/selftest.js` | Gate step: checks the first statement and the cleaned names of the three scripts. It runs none of them. |
| `%ProgramData%\BwcElevatedRunner\config.json` | Repo and node paths recorded by `install.ps1`. |
| `%ProgramData%\BwcElevatedRunner\last-run.txt` | Status of the latest run, read by `run.js`. |
| `%ProgramData%\BwcElevatedRunner\real-save.marker` | Empty administrator opt-in for the real policy save; written by `install.ps1 -Marker`. |
| `%ProgramData%\BwcElevatedRunner\logs\` | One log per run. |
