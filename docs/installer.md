# Installer

Better Windows Config ships as one per-machine setup EXE per architecture (since 0.1.2). The EXE is built with NSIS from the published app folder and asks for
administrator rights. The failure modes and the intended behavior of every step are in
`docs/failure-modes/installer.md`, and the section "Per-machine install (0.1.2)" there
lists every case of the per-machine layout.

## Install NSIS (once)

NSIS 3.10 or newer is needed. It is not installed by this repository, and the build never
downloads it.

1. Install NSIS from https://nsis.sourceforge.io with the default options.
2. Rerun the build. The build finds `makensis.exe` in this order: the `NSIS_HOME` folder (if set),
   `PATH`, `%ProgramFiles(x86)%\NSIS`, and `%ProgramFiles%\NSIS`.

If none of these has it, the build prints the searched folders and exits with code `3`.

## Build an installer

```powershell
npm run build:win:x64          # optional: publish first (the installer also publishes when needed)
npm run installer:x64          # artifacts/installer/BetterWindowsConfig-<version>-win-x64-setup.exe
npm run installer:arm64        # artifacts/installer/BetterWindowsConfig-<version>-win-arm64-setup.exe
```

Options for `scripts/build-installer.js`:

| Option | Meaning |
| --- | --- |
| `--rid win-x64\|win-arm64` | Required. Selects the publish folder and the architecture check. |
| `--flavor ship\|e2e` | Default `ship`. `e2e` builds the test variant (see below). |
| `--version <semver>` | Default: `package.json` version. Accepts `X.Y.Z` or `X.Y.Z-beta.N`. |
| `--dry-run` | Checks the NSIS source (includes and defines), prints the signing plan and the exact `makensis` command line, and exits `0`. NSIS is not needed. |

A real run does these steps in order: it checks for NSIS, removes the previous result, checks the
signing variables and the Artifact Signing Client Tools (unless `SKIP_WIN_CODESIGN=1`), reuses
`publish/<rid>` only when its build record proves a passing publish for the current version, RID,
flavor, and exact HEAD commit with a clean worktree at both build start and finish. A legacy record
without that proof, a dirty or changed source state, or any mismatch triggers
`scripts/dotnet-build.js` again. The installer then requires
`BetterWindowsConfig.exe`, `BwcRegedit.exe`, `BwcGpedit.exe`, `BwcServices.exe`, `BwcSecpol.exe`, `BwcTaskschd.exe`, `BwcUpdate.exe`, and `bwc.ico` in the
publish folder, signs the BWC binaries in that folder, generates the notices, writes the payload include, checks the NSIS source,
runs `makensis` (which signs the setup EXE and the uninstaller), audits the manifest level of the built
EXE (below), verifies every signed file, and writes a JSON record next to the EXE. The record holds the
size, the SHA-256 of the EXE and of the notices, the payload file count, the NSIS version, the manifest
level (`manifestLevel`), and the list of signed files. Signing is described in "Signing and what remains"
below and in `docs/RELEASE.md`.

**`BwcUpdate.exe` is NativeAOT.** The publish folder holds `BwcUpdate.exe` and nothing else of the helper: no
`BwcUpdate.dll`, `BwcUpdate.deps.json`, `BwcUpdate.runtimeconfig.json`, and no `BwcUpdate.pdb` (the 30 MB native symbols stay
in `obj`). The helper is published into its own folder (`publish/<rid>[-e2e]-bwcupdate-aot`) and only `BwcUpdate.exe` is copied into the shared
publish folder: publishing it straight into that folder made MSBuild delete the Hub's runtime files (update-elevation.md HN25), and every
publish audit now refuses a folder without `hostfxr.dll`, `hostpolicy.dll`, `coreclr.dll`, `System.Private.CoreLib.dll`, or
`BetterWindowsConfig.runtimeconfig.json` (HN26). The payload list (`installed-files.txt` and the NSIS include) is built from the files in the folder, so it
names only the exe for the helper. The exe is a standalone file: the staged copy that runs the close step needs nothing
beside it. `REQUIRED_PUBLISH_FILES` still names `BwcUpdate.exe`. The publish audit refuses a folder where the exe is not
NativeAOT or has the other flavor (`scripts/flavor-metadata.js`, update-elevation.md HN13 to HN15), and the Authenticode
signing list covers the exe like any other `Bwc*` exe. Building it needs the C++ x64 and ARM64 build tools of Visual Studio;
`scripts/dotnet-build.js` puts the Visual Studio installer folder (`vswhere.exe`) on the PATH of the build process only.

**Execution level by flavor.** `installer/bwc.nsi` sets `RequestExecutionLevel admin` for the ship flavor
and `user` for the E2E flavor (`BWC_E2E`), so no test or dev build can show a UAC prompt. After
`makensis`, the build reads the embedded manifest of the setup EXE (`checkSetupManifestLevel` in
`scripts/flavor-metadata.js`, which uses `readRequestedLevels`) and fails when ship is not
`requireAdministrator` or E2E is not `asInvoker`. The failed EXE is removed. `--dry-run` also checks that
`bwc.nsi` picks the level with that rule. The E2E check helper `scripts/test-installer-e2e.js` applies the
same audit to its second installer.

Exit codes: `0` built, `1` build or compile failure, `2` bad arguments, `3` NSIS not found or
older than 3.10.

To test the command without NSIS:

```powershell
node scripts/build-installer.js --rid win-arm64 --dry-run
```

## Third-party notices

`scripts/generate-nuget-licenses.js` reads the selected flavor's `obj/<flavor>/project.assets.json` for `Bwc.Hub`,
`Bwc.Regedit.App`, `Bwc.Gpedit.App`, `Bwc.Services.App`, `Bwc.Secpol.App`, `Bwc.Taskschd.App`, and `Bwc.Update`. Every product project under `src/` uses
flavor-specific intermediate and output roots; the legacy unflavored `obj/project.assets.json` files are not read. It keeps
the NuGet packages that ship for the chosen RID
(runtime, native, resource, or runtime-target assets) and reads each license from the local NuGet
cache. Two shipped components are not library entries in the assets, so they are added explicitly:
the .NET runtime pack (version from `publish/<rid>/BetterWindowsConfig.runtimeconfig.json`) and
`Microsoft.WindowsAppSDK.Runtime` (version from the Windows App SDK packages). Every published `.dll`, `.exe` and `.winmd`
that is not BWC's own must belong to a listed component, or the build stops and names the file. A RID whose publish
folder does not exist is skipped with a note when no `--rid` is given, and it is an error when one
is given. The output is `artifacts/notices/THIRD-PARTY-NOTICES.txt`, sorted and without timestamps,
so two runs produce identical bytes.

```powershell
node scripts/generate-nuget-licenses.js                  # packages for both RIDs
node scripts/generate-nuget-licenses.js --rid win-arm64  # packages for one RID
```

The installer copies this file into the install folder. The Hub's Help > About dialog opens it.
The generator makes no network calls. It needs the packages in the NuGet cache, so run a restore
or a build first.

## What the installer does

- Per machine. The setup asks for administrator rights (the manifest says `requireAdministrator`, so
  Windows shows the consent prompt after the user starts it). Standard users need an administrator to
  install and to update. It installs into `%ProgramFiles%\Better Windows Config` (the 64-bit Program
  Files folder) for both architectures. Every HKLM access uses the 64-bit registry view
  (`SetRegView 64`).
- The folder is not a choice, and there is no directory page. `InstallDirRegKey` is gone. In
  `.onInit` the setup reads HKLM `InstallLocation`: when it is a plain absolute path (`X:\...`, no
  `..`, no `/`, no quote) strictly inside `%ProgramFiles%`, that is the folder (so a reinstall lands
  where the last one did); when it is missing, invalid, or outside Program Files, the default folder
  is used. `/D=` is never the target. A `/D=` that differs from the target is ignored and logged (the
  updater passes the install folder, so `/D=` is still accepted). Nothing is closed or changed in that
  folder. A custom folder is not supported in 0.1.2.
- Checks the folder before any change (see "Install folder rules" below), and refuses to install over
  a newer version recorded in HKLM `DisplayVersion` (semantic order, `0.1.2` newer than `0.1.2-beta.3`).
  The same version is a repair and installs again. A recorded version that is not `X.Y.Z` or
  `X.Y.Z-beta.N` never blocks.
- Copies the whole published folder, plus `LICENSE`, `THIRD-PARTY-NOTICES.txt`, and the uninstaller.
- Writes six all-users Start menu shortcuts (`SetShellVarContext all`), each with the icon of its own exe (index 0):
  - `Better Windows Config` runs `BetterWindowsConfig.exe`.
  - `Registry Editor (BWC)` runs `BwcRegedit.exe`.
  - `Local Group Policy Editor (BWC)` runs `BwcGpedit.exe` and shows the gpedit icon (`resources/bwc-gpo.ico`, embedded in the exe).
  - `Services (BWC)` runs `BwcServices.exe` and shows the Services icon (`resources/bwc-services.ico`, embedded in the exe).
  - `Local Security Policy (BWC)` runs `BwcSecpol.exe` and shows the Local Security Policy icon (`resources/bwc-secpol.ico`, embedded in the exe).
  - `Task Scheduler (BWC)` runs `BwcTaskschd.exe` and shows the Task Scheduler icon (`resources/bwc-taskschd.ico`, embedded in the exe).
  The shortcuts carry the AppUserModelIDs the apps set at startup (`BetterWindowsConfig.Hub`,
  `BetterWindowsConfig.Regedit`, `BetterWindowsConfig.Gpedit`, `BetterWindowsConfig.Services`, `BetterWindowsConfig.Secpol`, and `BetterWindowsConfig.Taskschd`). Failing to write the AppUserModelID is a logged warning. Failing to
  write a shortcut is an error: the install rolls back. The AppUserModelIDs are written by the installed
  `BwcUpdate.exe --set-aumid`, never by a script, because the setup is elevated.
- Finds the all-users Start menu and `%ProgramData%` without the environment. Windows resolves both through the
  variables `SystemDrive`, `ProgramData`, and `ALLUSERSPROFILE`, which a user can set in `HKCU\Environment`, so
  the setup and the uninstaller first set the three from the Windows folder.
- Registers an uninstall entry under
  `HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\BetterWindowsConfig` (64-bit view), with
  `DisplayName`, `DisplayVersion`, `Publisher`, `DisplayIcon`, `InstallLocation`,
  `UninstallString`, `QuietUninstallString`, `EstimatedSize`, `NoModify`, and `NoRepair`. There is no
  `ShortcutDir` in ship: the uninstaller knows the all-users folder. `UninstallString` is
  `"<install folder>\Uninstall.exe" _?=<install folder>` and `QuietUninstallString` adds `/S`, so the uninstaller runs in
  place from the admin-only install folder and not from a copy in `%TEMP%`. A uninstaller that runs in place cannot delete
  itself or its folder, so it asks Windows to remove them at the next restart (`/REBOOTOK`) when it cannot do so itself.
  The NSIS plugins folder of any setup or uninstaller still unpacks into `%TEMP%` (open risk, installer.md M39).
- Refuses an ARM64 installer on a non-ARM64 PC, and any PC older than Windows 10 build 19041 (or
  one whose build number cannot be read). It also refuses a token that is not elevated (for example
  `__COMPAT_LAYER=RunAsInvoker`), before any change.
- Never starts the Hub itself. After an install the Hub is started through
  `"<install folder>\BwcUpdate.exe" --launch-hub` (see "Update in place"), which starts it at the
  shell's integrity level, so an elevated setup never leaves an elevated Hub.

Command line:

| Switch | Effect |
| --- | --- |
| `/S` | Silent install or uninstall. |
| `/D=<dir>` | Never the install folder in ship. Ignored when it names another folder (see above). Must be last and unquoted (an NSIS rule). A drive or share root is still refused. |
| `/RELAUNCH` | Start the Hub when the run ends, through `BwcUpdate.exe --launch-hub`. On success it starts the new Hub. On failure it starts the Hub that is still installed with `--launch-hub --update-result InstallerFailed`. Without this switch no Hub starts. The updater passes it. |
| `/PARENTPID=<n>` | The updater process that started this setup (the elevated helper). The setup waits for it to exit, then never asks it to close. Digits only. The updater passes it. |

Uninstall runs from **Apps > Installed apps** or `Uninstall.exe` in the install folder. It asks for
administrator rights too, removes what the install placed, and leaves files the user added.

0.1.2 does not remove a 0.1.1 install (0.1.1 installed per user). Neither the setup nor the Hub detects, closes,
or uninstalls it, so uninstall 0.1.1 from Settings (Apps > Installed apps) first. The setup never reads HKCU.
User settings and data live in the data root, not in the install folder.

## Install folder rules

The install folder is checked before any file changes.

- Refused: a drive root (`C:\`, `D:`), a network share root (`\\server\share`), a file, and a folder
  that holds a file and has no `installed-files.txt` (it is not a BWC install). A trailing `\` is
  removed first. A refused folder is never changed, and a silent run exits with code `2`.
- Accepted: a folder that does not exist yet, a folder without any file, a folder with
  `installed-files.txt` from an earlier install of this product, and a folder that a setup left when it was
  cut off in the swap (see "A setup that was cut off").
- `<install folder>.new` must also be absent, without any file, or a leftover staging folder of this product
  (it has `installed-files.txt`). Any other folder with that name is refused, and it is never removed.
- `<install folder>.old` must be absent, or be the backup of a finished or cut-off upgrade. Any other folder
  with that name is refused, and it is never removed.
- A line in `installed-files.txt` that contains `..`, `/`, or `:`, or that starts with `\`, is never
  moved or restored. Such a line is skipped.
- A refusal during an in-app update (`/RELAUNCH`) starts the installed Hub again, because the Hub closed
  itself for the update.

## Update in place

Running the new installer over an existing install is the update path. Nothing is removed until the
new version is complete on disk, and a failure puts the old version back.

1. **Stage.** The new files, the manifest (`installed-files.txt`), `LICENSE`,
   `THIRD-PARTY-NOTICES.txt`, and `Uninstall.exe` are written to `<install folder>.new`. The install
   folder is not touched in this step. A failure here removes the staging folder (only if this run
   confirmed it is ours). A file that cannot be written ends the setup, also in a silent run. A leftover
   `<install folder>.new` that cannot be removed completely, because a file in it is in use, stops the install
   before the first new file is written.
2. **Close.** The installer runs the copy of `BwcUpdate.exe` in the staging folder. The helper is
   NativeAOT, a standalone exe, so that copy starts there with nothing beside it. With `/PARENTPID=` first it runs
   `BwcUpdate.exe --wait-pid <PARENTPID> --timeout-seconds 30`, so the updater that launched the setup
   has exited before any file is replaced. When the install folder holds `installed-files.txt` (an
   earlier version), it then runs
   `BwcUpdate.exe --close-running --install-dir <folder> [--exclude-pid <PARENTPID>] --timeout-seconds 30`.
   That closes every BWC process that runs from the folder (`WM_CLOSE` to its windows) and waits up
   to 30 seconds. The step runs elevated, so it reaches an elevated Registry Editor or Local Group Policy Editor too. `/D=` plays no
   part in the close step (ship ignores it). Exit `0` continues. Exit `3` (a process stays open or the
   updater still runs) offers Retry or Cancel in an interactive run, and a silent run aborts with exit
   code `2`. Exit `4` (`RunningInOtherSession`: a BWC process of the folder runs in another Windows
   session) aborts at once, in an interactive run with a message that names the reason, in a silent run
   with exit code `4`; the helper's output lines above it name the session. Any other result aborts.
   Nothing installed has changed yet. No PowerShell runs in this step, so a 32-bit installer reaches
   64-bit and ARM64 processes.
3. **Swap.** The folder `<install folder>.old\rollback-state` is created first. It marks `.old` as the work of a
   setup. The previous manifest and the files that it lists are moved to `<install folder>.old`, and the
   new files are moved in from `<install folder>.new`, the new manifest after all other files. A failed move puts every old file back, removes
   the new files that were moved in (and the folders the move-in created, when empty), and ends with "The upgrade was
   rolled back". A first install that fails here also removes its empty install folder and ends with "The first install
   failed and was rolled back". If the restore itself fails, both folders are kept, and the message says to close the
   programs that use the files and to run the installer again, which puts them back first.
4. **Finish.** The all-users shortcuts, the uninstall entry, and AppUserModelIDs are written (a shortcut or
   entry that cannot be written rolls the install back as a whole; a first install then leaves neither).
   Then the finish step
   writes the marker file `<install folder>\upgrade-cleanup-pending`, removes `<install folder>.old` and
   `<install folder>.new`, and deletes the marker. If `.old` cannot be removed, the install still
   succeeds, a warning is logged, and the marker stays. The next run removes `.old` and the marker
   before it does anything else. The marker is not in `installed-files.txt`; the uninstaller deletes it.

### A setup that was cut off

When the setup process ends in the middle of the swap (power loss, a stopped process), no failure path runs. The
install folder then holds a mix of old and new files, or nothing. The next run of any setup repairs this before
it installs, and nothing has to be moved by hand:

- **No `installed-files.txt` in the install folder:** the swap did not end. The files of the previous version go
  back from `.old`, `Uninstall.exe` and the manifest last. The new files that were already moved in are added to that
  manifest, so the upgrade that follows removes them too. When a file is in use, the setup stops, keeps `.old`,
  and can run again after the program is closed.
- **`installed-files.txt` is there:** the new version is complete, and the setup was cut off while it wrote the
  shortcuts or the uninstall entry. The backup is removed.

The setup does this only when `.old` is known to come from a setup: it has `rollback-state`, or no file except
`Uninstall.exe`, or the staging folder of the cut-off setup is still beside it (setups up to 0.4.1 made
`rollback-state` later). Any other `.old` stops the install before any change, because it may hold the only copy of
somebody's files.

With `/RELAUNCH`, the installer ends by starting the Hub through
`"<install folder>\BwcUpdate.exe" --launch-hub` (the helper starts `BetterWindowsConfig.exe` beside it at the
shell's integrity level; see `docs/contracts/update-cli.md`): the new Hub after a success, or the installed one
with `--launch-hub --update-result InstallerFailed` after a failure (only if that exe and the Hub still exist).
The setup never starts the Hub itself, so a setup that runs elevated never leaves an elevated Hub. When the
setup is not elevated (the E2E flavor), the same call is a normal start. The helper's exit code is not read: a
failed launch is not an installer failure. The finish page option "Start Better Windows Config" makes the
same call. Without `/RELAUNCH` it starts nothing. The close step runs from the staging folder, which is under Program Files in
a per-machine install, so only an administrator can write it. After the swap the setup's working directory is
`%WINDIR%`, so the `--launch-hub` helper never inherits a folder that a standard user can write.

Before step 0 a per-machine run removes what a crashed update left in `<install folder>.upd`, the protected
folder of the elevated updater (`<install folder>.upd\<32 hex>\installer.exe`): only direct subfolders named with
32 hex digits, only folders that hold plain files, never through a link or junction, and never the folder
the setup itself runs from (an update runs the installer from there).

Disk space: the staging step needs about the payload size again while both versions exist (roughly
330 MB for the current build).

The updater (`BwcUpdate.exe`, `docs/contracts/update-manifest.md`, `docs/contracts/update-cli.md`) starts this
installer through its elevated step with `/S /RELAUNCH /PARENTPID=<elevated helper pid> /D=<install-dir>`, from
`<install folder>.upd\<32 hex>\installer.exe`. The installer waits for that helper to exit, closes the apps, and
starts the Hub through the helper. The updater does not start the Hub.

## Uninstall

The uninstaller closes running BWC processes with the `BwcUpdate.exe` in the install folder, with the
same exit-code rules. If that copy is missing, the uninstall stops and changes nothing.

It deletes the installed files listed at build time, the six all-users shortcuts (the Hub, Registry Editor, Local Group Policy Editor, Services, Local Security Policy, and Task Scheduler), `LICENSE`,
`THIRD-PARTY-NOTICES.txt`, `installed-files.txt`, `upgrade-cleanup-pending`, and `Uninstall.exe`. A backup left by a finished
upgrade, `<install folder>.old`, is removed too, but only when `upgrade-cleanup-pending` exists and `.old` is a plain folder (never a
link or junction). It removes folders only when they are empty. It removes the
protected folder of the elevated updater, `<install folder>.upd`: only the `<32 hex>` folders in it, never
through a link or junction, then the folder itself when it is empty. It no longer removes `%TEMP%\BWC-Update`
(an elevated recursive delete in a folder that a standard user writes; the Hub prunes its own staging), and it
never touches a user's data folder (`%LOCALAPPDATA%\BetterWindowsConfig`). It does remove the policy templates that the
Local Group Policy Editor imported (`*.admx` in `%ProgramData%\BetterWindowsConfig\PolicyDefinitions`, `*.adml` in its
language folders), the folders that leaves empty, and `%ProgramData%\BetterWindowsConfig` when it is then empty. The policy
backups in `gpedit\backup` stay, and a link (junction or symbolic link) anywhere on that path skips the step. The uninstall entry is removed last.
The entry is removed only when its `InstallLocation` is the folder being uninstalled (compared without case).
An entry that names another folder is kept, and the log says why. The files are still removed.

`Uninstall.exe` runs in place and cannot delete itself, so it and the folder are removed at the next restart. An
interactive uninstall says so at the end, because a new install is refused until that restart.

## E2E variant

```powershell
node scripts/build-installer.js --rid win-arm64 --flavor e2e
```

The `e2e` flavor is compiled with `-DBWC_E2E`, and its output is named
`BetterWindowsConfig-<version>-<rid>-e2e-setup.exe`. It requests `asInvoker`, never elevation, so no test
or dev build can show a prompt (the build audit checks this). It never writes to the real places:

- It requires `/RUNID=<id>` and `/SHORTCUTS=<dir>` (the latter not with `/MACHINE`), and aborts before
  changing anything without them. `<id>` is 1 to 64 letters, digits, `-`, or `_`. When a switch is absent,
  the setup reads `BWC_E2E_INSTALLER_RUNID` or `BWC_E2E_INSTALLER_SHORTCUTS` from the environment instead,
  so an in-app update (the helper starts the setup without the switches) can use the same run. A switch
  on the command line always wins. The release build never reads these variables.
- The default (per-user sandbox) puts the uninstall entry in
  `HKCU\Software\BWC-E2E\<id>\Uninstall\BetterWindowsConfig`, the shortcuts in `<dir>`, and the files in `/D=`.
  It writes `ShortcutDir` into the entry (E2E only), and removes the empty `Uninstall` and `<id>` keys on
  uninstall. Refusing to install over a newer version works here too, against this sandbox entry.
- `/MACHINE` is the per-machine layout in a sandbox, for the elevated runner tests (I4): files in
  `%ProgramFiles%\BWC-E2E\<id>`, entry in `HKLM\Software\BWC-E2E\<id>\Uninstall\BetterWindowsConfig` (64-bit
  view), shortcuts in the all-users Start menu folder `BWC-E2E-<id>`, `<install folder>.upd` as in ship.
  `/D=` is never the target, as in ship. It needs a token that is already elevated and **never asks for
  elevation**: without one, `.onInit` aborts with a non-zero exit before anything is written. The uninstaller
  takes `/MACHINE` too, with the same rule. Only the elevated runner runs it to the end.
- The uninstaller requires `/RUNID=<id>` to find the same entry, and applies the same `<id>` rule.
- It does not read the real uninstall key to choose a folder, so an E2E run without `/D=` cannot
  reach a real install.

Never publish the E2E installer. It is for tests only.

### What the unelevated E2E covers, and what it cannot

`node scripts/test-installer-e2e.js --rid <rid>` (unelevated) builds E2E installers A and B and runs, in the
per-user sandbox: the in-app update from A to B through the Hub (the protected copy of the installer is placed
under the run's temp folder with `BWC_E2E_UPDATE_PROTECTED_ROOT`, and the relaunch goes through
`BwcUpdate.exe --launch-hub`), the same with Registry Editor and Local Group Policy Editor open (the Hub refuses), an uninstall, the refusal of an older setup over
a newer one and the repair by the same version, upgrades over the state of a setup that was cut off, a held staging
file, the Hub start after a refused update, and the refusal of `/MACHINE` without an elevated token
(nothing written). It cannot run the per-machine paths: Program Files and HKLM writes, all-users shortcuts, the
64-bit registry view, `<install folder>.upd` cleanup, the elevated close step, the de-elevated Hub start, and the
elevated uninstall. Those are proved by the `Elevated` tests of the elevated runner (I4).

## Signing and what remains

The installer is Authenticode-signed when signing is enforced (the default). The BWC binaries, the setup
EXE, and the uninstaller are signed with Azure Artifact Signing, and every one is verified after the
build. Without signing, Windows SmartScreen warns on the download. The one-time client tools setup and
the variables are in `docs/RELEASE.md`, "Windows code signing (Azure Artifact Signing)".

`SKIP_WIN_CODESIGN=1` (exactly) builds an unsigned installer for testing. A build for release must not
set it. The record then shows `signed: false`.

Status and what remains. NSIS 3.13 is installed on this machine. The E2E flavor compiles. The repeatable
installer suite is `node scripts/test-installer-e2e.js --rid win-x64|win-arm64`; it writes a run-owned result and a stable
summary alias under `artifacts/e2e/`. The steps below need signing or an elevated/disposable machine.

1. Compile the signed flavor (`BWC_SIGN` defined). Only the unsigned build (`SKIP_WIN_CODESIGN=1`)
   has been compiled, so the `!finalize` and `!uninstfinalize` lines of the signing hook are not
   yet checked by NSIS (see "Authenticode signing" in `docs/failure-modes/installer.md`).
2. Check that the Start menu AUMID write works on this machine. `BwcUpdate.exe --set-aumid` reads the value
   back and exits `4` on a mismatch or a COM failure. Either case only logs a warning. After an in-app update the
   installer runs with the updater's TEMP override, so the shortcut-folder rule must not depend on TEMP
   (E2E flavor: `docs/failure-modes/installer-e2e.md` 124).
3. Test the upgrade rollback on a disposable machine: make one file in the new payload unwritable
   during the swap and confirm that the previous version runs again.
4. The unelevated run is automated by `node scripts/test-installer-e2e.js --rid win-x64|win-arm64`; its owned result and summary
   alias are documented in `docs/failure-modes/installer-e2e.md`. The failure relaunch path still needs a focused run because it
   starts the previously installed Hub after rollback.
5. Run the Authenticode signing once on the release VM (`npm run setup:win:artifact-signing`, as
   Administrator), then build a signed installer and confirm the verify step passes. The minisign
   signatures of the manifest and the installer are separate (D8, `docs/RELEASE.md`).
6. Run the per-machine installer on a disposable VM by hand once (docs/RELEASE.md checklist): the real
   consent prompt, an install and an update as a standard user over the shoulder.
7. The unelevated suite exercises the updater against a real E2E installer, including an app that stays open. Run the per-machine
   updater path through the elevated runner before release.
