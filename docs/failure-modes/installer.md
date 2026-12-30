# Installer failure modes

Scope: `installer/bwc.nsi`, `installer/include/*.nsh`,
`scripts/build-installer.js`, and `scripts/generate-nuget-licenses.js`. Written before the
code, per AGENTS.md. Each entry states the failure and the intended behavior. The E2E flavor
compiles with NSIS 3.13 and was installed, reinstalled over, upgraded from a leftover backup, and
uninstalled silently on Windows 11 ARM64 (unsigned build). The signing hook is not covered by that run.

Exit codes for `scripts/build-installer.js`: `0` success, `1` build or compile failure,
`2` bad arguments, `3` NSIS not found or too old.

Exit codes for `BwcUpdate.exe --close-running`, which the installer calls: `0` no BWC
process runs from the install folder, `3` a process is still running, `2` bad arguments.
Any other code is treated as a failure of the close step.

## Build script

### NSIS missing

`makensis.exe` is not on PATH, not under `NSIS_HOME`, and not under
`%ProgramFiles(x86)%\NSIS` or `%ProgramFiles%\NSIS`.

- Intended: the script checks for NSIS before it publishes or generates anything, prints
  the searched locations and "Install NSIS 3.10+ from https://nsis.sourceforge.io and
  rerun", and exits `3`. It never downloads or installs NSIS.
- `--dry-run` does not need NSIS. It prints the exact `makensis` command line, and exits `0`
  with `makensis.exe` shown as a placeholder when NSIS is absent.

### NSIS source is internally inconsistent

A file named by `!include` is missing, a `${BWC_...}` define is used but no file or command
line defines it, or a macro is inserted that is not defined.

- Intended: `scripts/build-installer.js` runs a static check of `installer/bwc.nsi` and its
  includes before it prints the dry-run command and before a real run calls makensis. Any
  problem is printed with its file and line, and the script exits `1`. The check does not
  need NSIS.
- Required files are checked too: `BwcUpdate.exe` must be in the publish folder, because the
  installer extracts it to run the close step. A missing one exits `1` before makensis.

### NSIS too old or ANSI-only

Scripts use `Unicode true`, `__FILEDIR__`, and `/WX`. Older NSIS builds, or an ANSI-only
makensis, fail at compile time.

- Intended: the script reads `makensis /VERSION`. It exits `3` when the version is below
  3.10. A compile error exits `1` with the last makensis lines printed.

### Publish folder missing, stale, or from a failed run

`publish/<rid>` may be absent, may come from a build that failed, or may be from another
flavor.

- Intended: the script reuses the folder only when `artifacts/build/<name>.json` says
  `pass: true` with the same flavor and the main EXE exists. Otherwise it runs
  `scripts/dotnet-build.js`. A build failure exits `1` and no installer is written.

### Version that cannot map to a Windows file version

`--version` or `package.json` has a prerelease other than `-beta.N`, build metadata, or a
leading zero.

- Intended: exit `2` before any work. The version rules are the ones in
  `scripts/sync-version-helpers.js`, which also produces the four-part `VIProductVersion`.

### Output name collision and stale installer

An old installer from a previous run may still exist, or it may be open in another program.

- Intended: the script deletes the old `setup.exe` and its record before makensis runs, so a
  failed build never leaves a stale file that looks new. If the file is locked, the delete
  fails and the script exits `1` with the path.

### Publish path or repo path with spaces

- Intended: arguments go to `spawnSync` as an array with no shell. Defines are passed as
  single `/D` arguments. The displayed dry-run line quotes any argument with a space.

### Install path too long

`%LOCALAPPDATA%\Programs\Better Windows Config\` plus the longest payload path can exceed the
classic 260-character limit.

- Intended: each payload path relative to the install folder must be at most 140 characters.
  A longer one exits `1` at build time with the file name, so the problem never reaches a user
  machine. The 140 characters leave room for a typical per-user profile path. The upgrade
  staging folder `<install folder>.new` is one character longer than the install folder, so
  the same budget covers it.

### Reserved payload names

The publish folder contains a file named `LICENSE`, `THIRD-PARTY-NOTICES.txt`,
`installed-files.txt`, `Uninstall.exe`, or `upgrade-cleanup-pending`. Or a payload file
name contains `"`, `$`, or a line break.

- Intended: exit `1` before makensis runs. The name would collide with an installer-owned
  file, or it would break the generated NSIS string.

### Notices generation fails

`obj/project.assets.json` is missing (no restore or build yet), a package is not in the local
cache, or a package has no license expression and no license file.

- Intended: the generator exits `1` and names the package. The installer is not built,
  because the About dialog and the license obligation depend on the notices. A package that
  declares a license expression but ships no license file is listed with its expression and
  URL, and the summary counts it.
- `build-installer.js` and `test-installer-e2e.js` pass the selected flavor and exact publish directory to the generator.
  Every product project's assets come from `obj/ship` for ship builds or `obj/E2E` for E2E builds. The runtime package
  version comes from the chosen publish directory. If a
  selected E2E asset or runtimeconfig is missing while a ship counterpart exists, the build fails naming the missing
  E2E path instead of mixing flavors. Running the notice generator directly keeps the ship default and reads both RID
  targets and the corresponding `publish/<rid>` runtimeconfigs.

## Installer runtime

### Install folder is a drive root or share root

`/D=C:\`, `/D=D:\`, or `/D=\\server\share`. A trailing `\` is removed first, so `C:\` is checked as `C:`.

- Intended: refused before any change, with a nonzero exit code and a message that names the folder. The
  check runs in `.onInit`, in silent and interactive runs. There is no directory page.
- NSIS drops a root given to `/D=` (`/D=C:\`, `/D=C:`) before `.onInit` and installs to the default
  folder instead. So `.onInit` also reads the raw `/D=` value from the command line and refuses a root
  there, in both modes. An empty `/D=` is not refused.
- A `\\server` with no share is refused the same way.

### Install folder is in use by something else

The folder exists and is a file, or it is a folder that is not empty and does not contain
`installed-files.txt`. Either way it is not a Better Windows Config install, so it may hold the user's
own files.

- Intended: refused before any change, with a message that names the folder. An empty folder, a
  folder that does not exist yet, and a folder with `installed-files.txt` (an earlier install of this
  product) are accepted. The uninstall step never removes a folder that is not empty, so a refused
  folder is never touched.
- An earlier install from before the manifest existed has no `installed-files.txt`. It is refused, and
  the user must choose another folder or remove the old files by hand.

### Staging folder `<install folder>.new` belongs to something else

A sibling folder named `<folder>.new` already exists, for example a user folder or another program's
folder. The staging step removes `<install folder>.new` with `RMDir /r`, so an unrelated folder would be
lost.

- Intended: the install refuses before any change and names the folder, when the folder is a file, or
  when it holds a file and does not contain `installed-files.txt`. A `<install folder>.new` without any
  file (empty, or only empty subfolders, which a setup leaves when it is cut off at its end) and one that
  holds this product's staging manifest are removed and reused as before.
- The same check runs in `.onInit` (silent and interactive), before the section starts.
- `.onInstFailed` removes `<install folder>.new` only when this run passed the check, so a folder that
  was refused is never removed by the failure path.

### Manifest line names a path outside the install folder

`installed-files.txt` from the previous version (moved out during an upgrade) or from the new staging
folder. A line can hold a `..` segment (`a\..\..\x`), a `/`, or a `:` (an alternate data stream or a
drive). Those would move a file outside the install folder.

- Intended: every walk over a manifest skips the line, without a log line. Empty,
  leading `\`, drive-colon, and `..` lines were already skipped. The rule is now: a line that contains
  `..` anywhere, a `/`, or a `:` is skipped. Build-time payload names never contain these characters,
  so this rule only affects a damaged or hand-edited manifest.

### Uninstall key belongs to another folder

`HKCU\...\Uninstall\BetterWindowsConfig` has an `InstallLocation` that is not the folder being
uninstalled. A user who moved an install, or a second copy in another folder, has a different key.

- Intended: the uninstaller removes the uninstall key only when `InstallLocation` equals its own
  `$INSTDIR`, compared without case. Otherwise the key is kept and the log says why. The files are still
  removed. A missing key is not an error.

### Trailing backslash in the install folder

`$INSTDIR` ending in `\` would make the quoted `--install-dir "C:\folder\"` argument break the
command line, because `\"` escapes the quote.

- Intended: every trailing `\` is removed from `$INSTDIR` in `.onInit`, before the check. The drive-root
  refusal then covers `C:\`.

### Host architecture

The ARM64 installer runs on an x64 host, or the x64 installer runs on ARM64.

- ARM64 installer on a non-ARM64 host: refused before any file changes, with the message to
  download the x64 installer.
- x64 installer on ARM64: allowed. The app is x64 and runs under emulation, as the
  architecture notes in `docs/failure-modes/build-scripts.md` describe.
- The check uses `IsWow64Process2` and reads the native machine (`43620` ARM64, `34404` AMD64).
  `GetNativeSystemInfo` is not used: on an ARM64 PC it reports AMD64 to the emulated 32-bit setup
  stub, which refused every install. If the call fails, the installer aborts rather than guessing.

### Windows build below the minimum, or unreadable

`CurrentBuildNumber` is missing or not a number, or it is below 19041
(`TargetPlatformMinVersion`).

- Intended: the installer aborts before any change, with the required version in the
  message. An unreadable value is read as 0, which is below the minimum, so it refuses.
- The comparison is `IntCmp <build> 19041 continue-label refuse-label continue-label`. NSIS takes
  the labels as equal, less, greater, so a build of 19041 or newer goes on and an older one refuses.
  (The labels were once in the wrong order: every supported Windows, such as 26200, was refused.)

### Running processes in the install folder

`BetterWindowsConfig.exe`, `BwcRegedit.exe`, or `BwcUpdate.exe` runs from the target folder.
Replacing a running EXE fails.

- Intended: the new payload is staged first (see "Staging the new payload"). The close step then
  runs the `BwcUpdate.exe` in `<install folder>.new`, which is the version being installed. It is a
  standalone NativeAOT exe, so it needs no .NET runtime beside it. It is run as
  `BwcUpdate.exe --close-running --install-dir "<folder>" [--exclude-pid <pid>] --timeout-seconds 30`.
  No PowerShell and no WOW64 path are involved, so a 32-bit installer reaches 64-bit and
  ARM64 processes. The helper posts `WM_CLOSE` to visible windows and waits up to 30 seconds.
- The helper is not extracted to `$PLUGINSDIR`. The close step runs the staged copy, which is the
  version being installed.
- An earlier install is detected by `<folder>\installed-files.txt` existing (the manifest that
  `BwcCheckInstDir` accepts). A first install has nothing to close, and the step is skipped.
- `/PARENTPID=<n>` (passed by the updater) runs first: `BwcUpdate.exe --wait-pid <n>` waits up to
  30 seconds for the updater to exit, so no file is replaced while it still runs. Exit `3` is
  handled like the close step's exit `3`. Then `--exclude-pid <n>` keeps the updater out of the
  close step. `n` must be 1 to 10 decimal digits. Any other value aborts before any change.
- Interactive: exit `3` offers Retry or Cancel. Retry runs the step again. Cancel aborts.
- Silent (`/S`): exit `3` aborts with installer exit code `2` and changes nothing.
- Any other exit code (including `2`, bad arguments, or a helper that cannot start) aborts with
  the code in the log. The install folder is untouched; `.onInstFailed` removes the staging folder.
  The installer never skips the close step.

### Process cannot be closed

Causes: a save-changes prompt the app keeps open, a process at a higher integrity level
(elevated `BwcRegedit`, where `PostMessage` is blocked by UIPI), a process with no visible
window (`BwcUpdate` in a hidden state), or an executable whose path cannot be read.

- Intended: the installer aborts before it changes any file. Unreadable paths count as still
  running, so the installer fails closed rather than overwriting a file it cannot see in use.
- The message names the folder. Nothing is rolled back because nothing was changed yet.

### Staging the new payload

Copying the new files could fail (disk full, a locked staging path, antivirus).

- Intended: the new payload, the manifest, `LICENSE`, and `THIRD-PARTY-NOTICES.txt` are written
  to `<install folder>.new` first, before the close step. The install folder is not touched during
  staging. A failure here removes `<install folder>.new` (through `.onInstFailed`, M91) and leaves the
  previous version working. The staging copy needs about the payload size in extra disk space,
  roughly 330 MB for the current build.
- A leftover `<install folder>.new` from an earlier failed run is removed before staging. It is
  only ever staging data. When a file in it is held open and stays, the setup stops with the folder's
  name and changes nothing (M89).
- `AllowSkipFiles` is off, so a file that cannot be written stops the setup in every mode. With the NSIS
  default a silent setup skips the file and goes on with an incomplete version (M89).

### Leftover backup folder

`<install folder>.old` is kept during an upgrade. Its only copies of the previous version's
files are there until the upgrade succeeds, so it is never deleted blindly.

- Finished upgrade: the finish step (see "Commit and rollback") writes the marker file
  `<install folder>\upgrade-cleanup-pending` before it removes `<install folder>.old`, and deletes
  the marker once `.old` is gone. If `.old` and the marker are both present at the start of a run,
  the upgrade had finished. The installer removes `.old` and the marker, then continues. This runs
  before the close step, so the run may still abort later with nothing else changed.
- If `.old` cannot be removed by that cleanup (a file is still locked), the installer aborts before
  the close step and names the folder. Nothing else changed. Close the program that holds the file,
  then run the installer again.
- Cut-off upgrade: the setup process ended (power loss, a stopped process, a full restart) before it
  could finish or roll back, so `<install folder>.old` exists without the marker. The next run goes on
  from there (M83 to M87). It decides only from what is on disk, and it changes nothing before the user
  starts the install. A cut in the middle of the swap puts the previous files back first; a cut after
  the new files are in place keeps them and removes the backup. The upgrade then runs as usual.
- Any other `<install folder>.old` without the marker (for example a copy that the user made) is not
  touched. The installer aborts before any change and names the folder. The user moves it and runs the
  installer again.
- The uninstaller deletes the marker. The marker is not in `installed-files.txt`.

### Commit and rollback

After the close step succeeds, the installer swaps the files in three steps.

1. Move every file that the previous manifest lists into `<install folder>.old`, keeping its
   relative path. The previous manifest moves too. A line that is empty, absolute, contains `..`,
   or contains `/` or `:` is skipped with a log line. A missing previous manifest moves nothing. A folder
   that the move empties is removed, except the install folder itself.
2. Move each new file from `<install folder>.new` into the install folder, creating its folder
   first. Any existing file with the same name is removed first.
3. Registry, shortcuts, and AUMIDs are written. Then the finish step writes the marker, removes
   `<install folder>.old` and `<install folder>.new`, and deletes the marker.

- A failure in step 1 or step 2 runs the rollback: the new files that were moved in are
  deleted, the payload folders that the move-in created are removed when they are empty, every file in
  `<install folder>.old` is moved back to its old place, and both staging folders are removed. The
  installer aborts with the message "The upgrade was rolled back. The previous version is still
  installed." The previous version keeps running. With `/RELAUNCH`, the previous Hub is started again
  (see "`/RELAUNCH` and the updater"). A first install that fails after the move-in also removes the
  then-empty install folder and aborts with its own text, which does not claim a previous version
  (M60, M61).
- If the rollback itself fails (for example, a file is locked again), the installer stops, keeps
  both folders, and its message names `<install folder>.old` and says to close the programs that use the
  files and to run the installer again, which puts the files back (M83). It never deletes
  `<install folder>.old` while it may still hold the only copy of a file.
- The rollback first moves the new manifest back to `<install folder>.new`, and it restores the previous
  manifest as its last step. A rollback that is cut off therefore looks like a swap that was cut off, and
  the next run finishes it (M86).
- If the finish step cannot remove `<install folder>.old` (a locked file), the upgrade is still
  complete: the new version is installed and the shortcuts and uninstall entry are written. The
  installer logs a warning and keeps the marker. The next run removes the folder (see "Leftover
  backup folder"). The installer does not roll back after the swap has finished.
- If the finish step cannot write the marker, it does not remove `.old` and logs a warning. The
  saved shortcuts and registration in `.old\rollback-state` show the next run that the new files are in
  place, so it removes the folder (M85).
- Files that an older version put in the folder and did not list stay where they are.

### Previous payload removal

`installed-files.txt` from the previous version lists files that the new version no longer
ships. Lines can be missing, empty, or malicious.

- Intended: the installer moves only listed relative paths, and only the ones that exist.
  Lines that are empty, absolute, contain `..` anywhere, or contain `/` or `:` are skipped with a log
  line. A missing manifest (first install, or a folder copied by hand) moves nothing, and stale files
  stay. Files the user added stay.

### Shortcut AUMID not written

`BwcUpdate.exe --set-aumid` (M45) cannot set `System.AppUserModel.ID` on the new `.lnk` (for example, the
COM call fails, the shortcut is locked, or the command refuses the path, update-elevation.md SA).

- Intended: non-fatal. The shortcut is still created and the installer logs a warning. The
  running apps still set their own AUMIDs at startup, so only taskbar grouping of a pinned
  shortcut can differ.
- There is no PowerShell and no script any more: the earlier `installer/scripts/bwc-set-aumid.ps1` ran in an elevated
  PowerShell that loads the user modules and compiles in `%TEMP%` (M45).

### E2E environment fallback for the run id and shortcut folder

The `-DBWC_E2E` build reads `BWC_E2E_INSTALLER_RUNID` and `BWC_E2E_INSTALLER_SHORTCUTS` only when
`/RUNID=` or `/SHORTCUTS=` is absent. The helper starts the installer with neither switch, so an
in-app update of an E2E install needs the variables. Command-line switches always win.

- Intended: the fallback applies the same rules as the switches (`<id>` is 1 to 64 letters, digits,
  `-`, `_`; the shortcut folder is non-empty). An empty or invalid variable counts as missing, and the
  installer aborts before changing anything.
- Intended: the release build (no `BWC_E2E`) never reads either variable, so its logic is unchanged.
- Intended: the uninstaller reads the same variable for `/RUNID=` only.
- Risk: a variable set in a shell that runs the E2E installer by hand points it at that run's key.
  Only the test sets these variables, with a unique id per run, and it removes that key afterwards.
- Risk: the helper or the Hub does not pass the environment to the installer. Then the installer
  aborts as before, and the update test reports that the installer did not run.

### Installer lookup of an invalid switch

`/PARENTPID=` is not digits, or `/RUNID=` contains a character outside letters, digits, `-`,
and `_`.

- Intended: the E2E installer aborts before changing anything. The release installer ignores
  `/RUNID` and `/SHORTCUTS`. A non-numeric `/PARENTPID` aborts in both flavors.

### E2E variant without its switches

The `-DBWC_E2E` build needs `/RUNID=` and `/SHORTCUTS=`. A missing switch would write to the
real Start menu or the real Uninstall key.

- Intended: the E2E installer aborts when either switch is missing. The uninstall key goes
  under `HKCU\Software\BWC-E2E\<RUNID>\Uninstall\BetterWindowsConfig` and shortcuts go to the
  given folder. The release build never reads these switches.
- `/RUNID=` is limited to 1 to 64 letters, digits, `-`, and `_`. The E2E uninstaller applies
  the same rule.
- The E2E build never reads the real uninstall key for a default folder (`InstallDirRegKey` is
  compiled only into the release flavor), so an E2E run without `/D=` cannot pick up a real
  install.
- The uninstaller reads the shortcut folder from the uninstall key, so it removes the same
  shortcuts it created.
- It does not remove `%TEMP%\BWC-Update`. That folder belongs to the real updater, and the E2E
  flavor never writes to real places. The release uninstaller does not remove it either.

### `/RELAUNCH` and the updater

- Intended: the updater (`docs/contracts/update-manifest.md`) starts this installer with
  `/S /RELAUNCH /PARENTPID=<its pid> /D=<folder>` and does not start the Hub itself. The installer
  starts the Hub, so there is one Hub start per run.
- On success with `/RELAUNCH`, the installed `BetterWindowsConfig.exe` is started with no
  arguments. A failed launch is logged and does not change the exit code.
- On failure with `/RELAUNCH` (any abort after the installer starts its section, including the
  close step and the rollback), the Hub that is still installed is started with
  `--update-result InstallerFailed`, if `BetterWindowsConfig.exe` exists in the install folder. The
  Hub reports the failed update. If the rollback could not finish, the Hub may be missing or
  incomplete, and the launch is skipped or fails without changing the exit code.
- Without `/RELAUNCH`, no Hub is started, on success or failure.
- A refusal before the installer section exits before `.onInstFailed` runs. With `/RELAUNCH`, a refusal
  that comes after the install folder is known (host, architecture, folder rules, a newer version, a bad
  `/PARENTPID=`, a pending restart) starts the installed Hub in the same way (M88). A refusal before that
  point (not elevated, a root in `/D=`, a bad E2E switch) starts nothing, because the setup does not know
  yet which folder to trust.
- When a silent close step finds the Hub still running (exit `3`), the failure path starts a second
  Hub with `--update-result InstallerFailed`. The second Hub hands the result to the running one and
  ends, and the running one shows the message (`Hub_UpdateResult_ReachesTheRunningHub`).

### Install folder recorded for the next run

An older install wrote `InstallLocation`, or a user cleared it.

- Intended: the release installer reads `InstallLocation` from the HKLM uninstall key (64-bit view), so a
  reinstall with no `/D=` lands in the same folder when the value is a plain path inside
  `%ProgramFiles%`. A missing or invalid value falls back to `%ProgramFiles%\Better Windows Config`. There is
  no `InstallDirRegKey` and no per-user folder in the ship install (see "Per-machine install (0.1.2)").

### Uninstall

- The uninstaller closes running BWC processes with the `BwcUpdate.exe` in the install folder,
  using the same exit-code rules as the installer. It has no PowerShell step.
- If `BwcUpdate.exe` is missing, the uninstall stops before anything is removed. Reinstall, then
  uninstall. The same holds when the close step does not finish (a running app, another session, or
  any other failure of `--close-running`).
- It deletes the payload files listed at build time (generated `BWC_PAYLOAD_DELETE`), the five
  all-users shortcuts (the E2E flavor reads their folder from the uninstall key), `LICENSE`,
  `THIRD-PARTY-NOTICES.txt`, `installed-files.txt`, `upgrade-cleanup-pending`, and `Uninstall.exe`. It removes a
  folder only when it is empty, so user files in the folder stay. A finished upgrade's
  `<install folder>.old` goes too, but only when `upgrade-cleanup-pending` exists and `.old` is a plain
  folder (never a link or junction).
- It also removes the imported policy templates (`*.admx` in `%ProgramData%\BetterWindowsConfig\PolicyDefinitions`,
  `*.adml` in its language folders), the empty folders they leave, and `%ProgramData%\BetterWindowsConfig` when it is
  then empty. The policy backups in `gpedit\backup` stay. Any link on that path skips the step (M62 to M65). The uninstall key is removed last, and only when its
  `InstallLocation` is this folder.
- The DLLs that `BwcUpdate.exe` loaded for the close step can stay locked for a moment after it exits.
  This was seen with the x64 build under emulation on ARM64, where the files stayed and the folder with
  them. The file deletes are retried every 500 ms for up to 10 s. A file still locked after that stays,
  and the folder stays with it. Covered by the installer E2E uninstall case on both RIDs.
- It does not remove `%TEMP%\BWC-Update`. An elevated recursive delete in a folder that a standard user
  writes is not safe, and the Hub prunes its own staging.
- Files from an older version that the upgrade already removed are gone. A file that an older
  version left behind and that the manifest does not list is not removed by the uninstaller.

### Uninstall key missing or stale

An old version wrote a different uninstall key, or a user deleted the key by hand.

- Intended: the installer always writes the current key. Upgrades overwrite it. Removing the
  key only hides the app from Apps and Features; the installed files still run.
- A key whose `InstallLocation` is another folder is kept by the uninstaller (see "Uninstall key
  belongs to another folder" above). A missing key is skipped.

## Notices and licenses

### Notices name a user path

Writing the local NuGet cache path into the notices would leak the user's profile path into
a shipped file.

- Intended: the generator writes package ids, versions, licenses, and source URLs only.
  Output contains no timestamp and no absolute path, so two runs produce identical bytes.

### Ordering and nondeterminism

- Intended: packages are sorted by lowercase id, then by version. Line endings are LF. The
  summary line has a fixed format.

## Authenticode signing

Scope: `scripts/windows-artifact-sign.ps1`, `scripts/verify-windows-authenticode.ps1`,
`scripts/setup-windows-artifact-signing.ps1`, `scripts/artifact-signing-tools.ps1`,
`scripts/release-policy.js`, the signing steps of `scripts/build-installer.js`, and the
`!finalize` and `!uninstfinalize` lines of `installer/bwc.nsi`. Written before the code, per
AGENTS.md. The signing path has not run against Azure on this machine: no client tools and no
certificate. `scripts/artifact-signing-selftest.js` covers the parts that run offline.

Signing is on unless `SKIP_WIN_CODESIGN` is exactly `1`. Exit codes follow the build script
(`0` success, `1` failure). The setup script exits `1` when it refuses.

### Signing policy

`SKIP_WIN_CODESIGN` is unset, `0`, or any value other than `1`.

- Intended: signing is enforced. Only the exact value `1` skips signing. A value such as `true`,
  `yes`, or ` 1` (with spaces) enforces signing and prints a warning that names the value, so a
  typo fails closed.

`SKIP_WIN_CODESIGN=1` on a build meant for release.

- Intended: the build leaves BWC binaries, the setup EXE, and the uninstaller unsigned, prints
  `SKIP_WIN_CODESIGN=1; ...` with what was skipped, and records `signed: false` in the installer
  record. The verify step is skipped with the same message.

A required variable is missing or whitespace only.

- Intended: the build exits `1` before publish or NSIS. The message lists every missing name
  (`AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_CLIENT_SECRET`, `AZURE_ARTIFACT_SIGNING_ENDPOINT`,
  `AZURE_ARTIFACT_SIGNING_ACCOUNT`, `AZURE_ARTIFACT_SIGNING_PROFILE`,
  `AZURE_ARTIFACT_SIGNING_PUBLISHER`, `AZURE_ARTIFACT_SIGNING_PUBLISHER_DN`). Values are never
  printed. The installer record is written with `pass: false`.
- `AZURE_SUBSCRIPTION_ID` may be in the copied `.env`. Signing does not use it, so it is not
  required.

A variable is set to a placeholder value.

- Intended: the build cannot detect a placeholder by itself. The signing step fails at SignTool or
  at the identity check (publisher or subject mismatch), before a release is written.

### Client tools

Microsoft Artifact Signing Client Tools (`Azure.CodeSigning.Dlib.dll` and `signtool.exe`) are not
installed.

- Intended: the build exits `1` before publish and before NSIS. The message says
  `Artifact Signing Client Tools were not found. Run npm run setup:win:artifact-signing first.`
  The check is `windows-artifact-sign.ps1 -CheckOnly`, which only resolves the tools. It signs
  nothing and reads no secret.

`AZURE_ARTIFACT_SIGNING_SIGNTOOL_PATH` or `AZURE_ARTIFACT_SIGNING_DLIB_PATH` names a file that does
not exist.

- Intended: the check fails with `Configured SignTool was not found: <path>` or `Configured Artifact
  Signing dlib was not found: <path>`. An override is never ignored in favor of a search.

The override pair has different architectures (x64 SignTool with an x86 dlib, or the reverse).

- Intended: refused with `SignTool and Artifact Signing dlib architectures do not match`.

Only the Windows SDK SignTool is present (`C:\Program Files (x86)\Windows Kits\10\bin`), and the
dlib is missing.

- Intended: the SDK SignTool is used only in the search when no client-tools SignTool exists. A
  missing dlib still refuses with the setup hint. The SDK copy never signs alone.

`npm run setup:win:artifact-signing` runs from a session that is not elevated.

- Intended: it refuses before any download or install, with the message that it must run once as
  Administrator. It does not start UAC. When the tools are already installed, it exits `0` before
  the administrator check.

winget is missing, or its install fails.

- Intended: the setup falls back to the Microsoft MSI from `download.microsoft.com`. The MSI goes to
  a new folder inside Program Files, which only administrators can change. Its Authenticode signature must be `Valid`
  and name `O=Microsoft Corporation`, and the folder is removed in `finally`. A wrong signer refuses before msiexec runs.

msiexec returns `3010` or `1641` (restart required).

- Intended: a warning that a restart is needed. The setup then checks for the tools again. If they
  resolve, it exits `0`. If they do not yet resolve, it exits `1` with the setup hint, and a build run
  before the restart fails with the same hint.

The download is blocked (offline VM, proxy).

- Intended: the setup fails with the web request error, and the folder with the MSI is removed. Nothing is
  installed.

### Signing one file

`windows-artifact-sign.ps1 -FilePath <file>` runs SignTool with `/fd SHA256`,
`/tr http://timestamp.acs.microsoft.com`, `/td SHA256`, `/dlib`, and `/dmdf <metadata>`.

- Intended: the metadata JSON holds the endpoint, account, profile, and the same
  `ExcludeCredentials` list that Zinnia uses (managed identity, workload identity, shared token
  cache, Visual Studio, VS Code, Azure CLI, Azure PowerShell, azd, and interactive browser). A
  developer's logged-in credentials can therefore never sign a release. The client secret stays in
  the environment and is not written to the metadata.
- The metadata file is removed in `finally`, even when SignTool fails.

The file does not exist.

- Intended: the script throws before SignTool runs, and names the path.

The timestamp server is unreachable, or SignTool exits non-zero.

- Intended: the script exits non-zero with the SignTool exit code. A file is never accepted without
  a timestamp, so there is no unsigned fallback. The build exits `1`.

SignTool succeeds, but the signature is not `Valid` (for example `UnknownError`, `HashMismatch`, or
`NotTrusted`).

- Intended: refused with the status and the status message.

The signer is valid, but the publisher simple name differs from `AZURE_ARTIFACT_SIGNING_PUBLISHER`.

- Intended: refused with the expected and the actual name.

The subject differs from `AZURE_ARTIFACT_SIGNING_PUBLISHER_DN` (the trimmed full subject is compared).

- Intended: refused. Read the value with `(Get-AuthenticodeSignature <file>).SignerCertificate.Subject`
  on a file signed by the release certificate, as `docs/installer.md` describes.

The signature has no RFC 3161 timestamp (`TimeStamperCertificate` is empty).

- Intended: refused with `Missing RFC3161 timestamp`.

The file is already signed (a rebuild of the same publish folder).

- Intended: SignTool replaces the signature, because `/as` is not used. The verify step checks the
  result, so a stale signature cannot pass.

`-CopyTo <path>` is set.

- Intended: the copy happens only after the signature check passes. The build creates the work
  folder before NSIS runs, so the copy target exists in a normal run.

### Publish folder binaries

`scripts/build-installer.js` signs the BWC-built files in the publish folder root before the payload
is listed: the app exes `BetterWindowsConfig.exe`, `BwcRegedit.exe`, `BwcGpedit.exe`, `BwcServices.exe`,
`BwcSecpol.exe`, `BwcTaskschd.exe`, and `BwcUpdate.exe`, the DLLs of the same apps (`BetterWindowsConfig.dll`, `BwcRegedit.dll`, and so on),
and `Bwc.*.dll` (`BwcUpdate` is NativeAOT: its exe is the only file). The match is case-insensitive, root only, and
limited to `.dll` and `.exe`.

- Intended: no other file is signed. Microsoft and third-party runtime files (for example
  `Microsoft.*.dll`, `hostfxr.dll`, and `coreclr.dll`)
  and any file in a subfolder keep their original signature or none. The self-test checks the exact
  list for a fixture folder.

The publish folder has no BWC binaries (dotnet-build did not run).

- Intended: the build reuses or publishes the folder first, as before. The required-file check
  (the six app exes above and `bwc.ico`) still exits `1` when one is missing.

A signing step fails for one file in the middle of the list.

- Intended: the build exits `1` with the file name and the SignTool output tail, and writes the
  failure record. The files already signed stay signed. The next run signs every file again.

The payload is listed before signing and again after it.

- Intended: the payload sizes and the `BWC_ESTIMATED_KB` value come from the second listing, so they
  match the signed files. The first listing only checks names and required files.

### NSIS signing hooks

`!finalize` signs the setup EXE after makensis writes it. `!uninstfinalize` signs the uninstaller
that NSIS builds before it embeds it. Both need `BWC_SIGN`, which is passed only when signing is
enforced. The commands run `powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File
"<windows-artifact-sign.ps1>" -FilePath "%1"`. The uninstaller command adds `-CopyTo` with a file in
the work folder.

- Intended: the embedded uninstaller is already signed when the setup EXE is signed, so the setup
  signature covers it. The uninstaller copy in the work folder is what the verify step checks.
- `!uninstfinalize` needs NSIS 3.08 or newer. The build requires 3.10, so it is available.
- Expected (NSIS behavior, to be confirmed on the first compile): a `!finalize` or `!uninstfinalize`
  command that exits non-zero fails makensis. The build then exits `1`, and no setup EXE is recorded
  as passing. The build also checks the setup file after makensis, so a missing file fails too.
- The NSIS source audit (`auditNsisSource`) treats `BWC_SIGN`, `BWC_SIGN_SCRIPT`, and
  `BWC_SIGN_UNINST_COPY` as defined in both signing modes, so the unsigned build is not refused by the
  static check.
- A path with `"`, `'`, `$`, `%`, a backtick, or a line break cannot be placed safely in the NSIS
  string. It is refused before NSIS with exit `1`.
- The first compile must confirm that NSIS expands `${BWC_SIGN_SCRIPT}` inside `!finalize`, and that
  `%1` is the output path. This is not verified yet: the signed flavor (`BWC_SIGN`) has not been compiled.

The uninstaller copy is missing after makensis (the `!uninstfinalize` line did not run).

- Intended: the verify step fails on the missing file, and the build exits `1`.

### Verify step

After makensis, with signing enforced, `scripts/verify-windows-authenticode.ps1 -Files` checks the
signed BWC binaries in the publish folder, the setup EXE, and the uninstaller copy.

- Intended: each file must have a `Valid` signature, the publisher and subject from the environment,
  and an RFC 3161 timestamp. The first failure exits `1`, and the installer record is written with
  `pass: false`.
- An empty `-Files` list is refused. The verify step never passes with nothing checked.
- A missing file is refused with its path.
- `SKIP_WIN_CODESIGN=1` makes the verify script print `SKIP_WIN_CODESIGN=1; skipping Authenticode
  verification` and exit `0`.
- An unsigned file (for example, a fresh `dotnet publish` output) is refused with `Invalid or missing
  Authenticode signature`.

### Dry run

`node scripts/build-installer.js --rid <rid> --dry-run` does not need NSIS or the client tools.

- Intended: it prints the signing plan. The plan has the policy (enforced or skipped), the publish
  files it would sign (or that the publish folder is missing), the setup EXE, and the uninstaller
  copy. When signing is enforced and a variable is missing, it prints the names and says a real run
  stops. It exits `0`, because the dry run checks the source and not the environment. It never runs
  SignTool, PowerShell, or a secret read, and it writes no file.

### Self-test

`scripts/artifact-signing-selftest.js` checks the policy, the variable list, the target list, the
PowerShell refusals, the override paths, the dry-run exit codes, and the verify refusals.

- Intended: no network, no Azure, no certificate, and no store change. Each check prints PASS or
  FAIL. The result is written to `artifacts/signing-selftest.json`.
- The PowerShell checks run only on Windows. On other systems they are reported as skipped, and a
  skip does not count as a pass.
- The "no client tools" check runs only when the tools are absent. On a machine that has them, it is
  reported as skipped, because the refusal it checks cannot happen there.
- The unsigned-exe check uses a BWC-built file from `publish/<rid>` when one exists. Otherwise it
  uses a minimal unsigned PE image that the self-test writes to its temp folder, and the result says
  which one it used.

## Per-machine install (0.1.2)

From 0.1.2 the ship installer is per machine: it asks for administrator rights (`RequestExecutionLevel admin`), installs
into `%ProgramFiles%\Better Windows Config`, writes its uninstall entry to HKLM (64-bit view), and puts its shortcuts
(five since 0.4.0) in the all-users Start menu. The design is in the Fable audit `install-design.md` (items M1 to M30 below are its failure
list) and the user's decisions: all-users shortcuts and option B for the in-app update (protected copy in
`<install dir>.upd`). 0.1.x carries no migration code: the setup never detects, closes, or removes a 0.1.1 install.
M9 and M13 to M17 (and the Hub rows M41 to M44) were migration rows and are gone; the numbers are not reused.
Written before the code, per AGENTS.md.

This section replaces the older text above where it describes a per-user ship install: the HKCU uninstall key, the
default `%LOCALAPPDATA%\Programs` folder, `InstallDirRegKey`, the directory page, `/D=` as the install folder,
`ShortcutDir`, `RMDir /r "$TEMP\BWC-Update"`, and `/RELAUNCH` starting the Hub with `Exec`. The E2E per-user sandbox
still follows the older text, except that it too starts the Hub through `BwcUpdate.exe --launch-hub`, has no
directory page, refuses to go over a newer version, and removes the empty sandbox keys on uninstall.

What the decisions change in the original list:

- The updater still passes `/D=<install dir>`, so `/D=` is accepted on the command line, but it is never the target
  (M5, M6). A `/D=` that names another folder is ignored with one log line.
- `<install dir>.upd` is the protected root of the elevated helper (`docs/contracts/update-cli.md`). The installer runs
  from `<install dir>.upd\<32 hex>\installer.exe` during an update, so it must never remove the folder it runs from.

Flavors. Ship is per machine only. The E2E flavor keeps today's per-user sandbox (`HKCU\Software\BWC-E2E\<RUNID>\Uninstall`,
a temp folder, `/SHORTCUTS=`), manifest level `asInvoker`, so no test build can prompt. It adds an E2E-only `/MACHINE` switch
that uses the machine layout in a sandbox: `%ProgramFiles%\BWC-E2E\<RUNID>`, `HKLM\Software\BWC-E2E\<RUNID>\Uninstall\...`
(64-bit view), all-users shortcuts in a `BWC-E2E-<RUNID>` folder of the Start menu. It needs a token that is already
elevated and never asks for elevation. Only the elevated runner (I4) runs it to the end.

Proof column: **E2E** = the unelevated installer E2E (`scripts/test-installer-e2e.js`, user flavor, or the `/MACHINE`
refusal); **Build** = `scripts/build-installer.js`; **Elevated** = the elevated runner tests of I4 (never run by the
build or by the unelevated E2E); **Hub** = the Hub piece (I3); **Doc** = a documented duty that only a person or a VM run shows.

| ID | Case | Required result | Proof |
|----|------|-----------------|-------|
| M1 | The user declines the consent prompt (ship setup started by hand or by the elevated helper) | Windows never starts the setup. Nothing changes. The caller sees a launch failure (the helper maps 1223 to `ElevationDeclined`) | Doc |
| M2 | E2E `/MACHINE` without an elevated token (install or uninstall) | `.onInit` aborts: the exit code is not 0, and no folder, key, or shortcut is written. It never asks for elevation | E2E (`Installer_MachineMode_UnelevatedAbortsWithoutChanges`) |
| M3 | A ship setup built `asInvoker`, or an E2E setup built `requireAdministrator` | The build audit reads the manifest level of the built setup EXE and fails (exit 1, the EXE is removed). `--dry-run` also checks that `bwc.nsi` picks the level by flavor | Build |
| M4 | HKLM written through the 32-bit view (the stub is a 32-bit program) | `SetRegView 64` before every HKLM access, in the installer and the uninstaller. The Elevated test reads the native view | Elevated |
| M5 | `/D=` names a folder other than the target | Never the target. The ship target is always the HKLM `InstallLocation` (when valid) or `%ProgramFiles%\Better Windows Config`. The folder that `/D=` names is left unchanged | E2E (`InstallerMachine_RawDirNamingAnotherFolderIsIgnored`), Elevated |
| M6 | `/D=` is not a Better Windows Config install (no `installed-files.txt` or no `BetterWindowsConfig.exe`), is not a plain `X:\...` path, or has `..`, `/` or a quote | The value is ignored, with a log line. Nothing is closed, changed or removed there. A `/D=` that is a drive or share root is still refused, as before | Doc, Elevated |
| M7 | HKLM `InstallLocation` is empty, relative, has `..`, is outside `%ProgramFiles%`, or is `%ProgramFiles%` itself | The default folder is used. Only the folder rules of M8 apply after that | Elevated |
| M8 | The target exists, is not empty and has no `installed-files.txt` | Refuse before any change (`BwcCheckInstDir`), exit 2 when silent. There is no directory page, so the text says to move the folder | E2E (existing rules), Elevated |
| M10 | An elevated Registry Editor is open in this session | The close step runs elevated, so it sees and closes it. A save prompt that keeps it open ends in exit 3: Retry or Cancel, silent exit code 2, nothing changed | Elevated |
| M11 | BWC runs in another Windows session (`--close-running` exit 4) | Abort before any installed file changes, with a message that BWC runs in another session (the helper's lines above it name the session). Silent exit code 4. With `/RELAUNCH` the installed Hub is started with `--update-result InstallerFailed` | Doc, Elevated |
| M12 | The install fails after staging (swap, shortcuts, uninstall entry) | Rollback (`BwcRollback`): the previous version is back, a first install leaves no shortcut and no entry. With `/RELAUNCH` the installed Hub (if any) is started with `--update-result InstallerFailed` through `--launch-hub` | E2E (update path), Elevated |
| M18 | This setup has the same version as HKLM `DisplayVersion` | A repair: it runs as an upgrade over the same version and ends the same way | E2E (`Installer_SameVersion_RepairsAndOlderIsRefused`) |
| M19 | This setup is older than HKLM `DisplayVersion` (semantic order: `0.1.2` is newer than `0.1.2-beta.3`, `0.1.10` is newer than `0.1.9`) | Refuse in `.onInit`, before any change. A version that cannot be read is not "newer" (no refusal) | E2E (`Installer_SameVersion_RepairsAndOlderIsRefused`) |
| M20 | Over-the-shoulder elevation (a standard user types an administrator's credentials) | The setup reads no HKCU and no `%LOCALAPPDATA%`, and writes no per-user Start menu entry. The all-users shortcut and HKLM paths are used. The update hand-off needs the signed-in user to be an administrator (see `update-elevation.md`, EA33) | Doc, Elevated |
| M21 | The Hub cannot be started unelevated (`--launch-hub` exit 8) | No Hub starts. The helper logs why. The install result is not changed | Elevated |
| M22 | The finish page "Start" option | Calls `BwcUpdate.exe --launch-hub`, never the Hub itself, so the Hub never starts elevated. When the setup is not elevated (E2E user flavor) the same call is a normal start | E2E (the update path uses the same call), Elevated |
| M23 | An all-users shortcut cannot be written | The install fails and rolls back (M12). It is not a warning | Elevated |
| M24 | Uninstall | Ship prompts for elevation (the uninstaller has the same level). It removes the HKLM key (only when `InstallLocation` is this folder), the all-users shortcuts, the payload, and `<install dir>.upd` (only 32-hex folders, never through a link). It never touches a user data root or `%TEMP%` (the Hub prunes its own staging), and `%ProgramData%\BetterWindowsConfig` only as M62 to M64 say | E2E (user flavor), Elevated |
| M25 | `<install dir>.upd` left by a crashed update | Removed at install start: only direct subfolders named with 32 hex digits, only plain folders that hold plain files, never through a link or junction, never the folder the setup itself runs from. A folder that holds a subfolder or a link stays | Elevated |
| M26 | The elevated helper meets a link, a junction, an oversize file, or a file that changes during the copy | The helper refuses (see `update-elevation.md`, EA9 to EA12). The installer then does not start | Doc |
| M27 | The elevated helper is the same or an older version than the staged one | The helper refuses whatever the arguments say (EA4, EA5). The installer's own check of M19 is the second line | Doc |
| M28 | The elevated helper writes a file log | It never does (NL1). The installer starts the close and relaunch steps with the same rule (the helper's elevated modes skip the log) | Doc |
| M29 | An x64 setup runs on an Arm64 PC over an Arm64 install | Same folder and key, handled as an upgrade by M19 and M18. The key does not store the architecture is not stored there (the file version and the payload show it) | Doc |
| M30 | A custom install folder | Not supported in 0.1.2. There is no directory page and `/D=` is not the target (M5) | Doc |

Rows added by the implementation:

| ID | Case | Required result | Proof |
|----|------|-----------------|-------|
| M31 | The ship setup runs without an elevated token (`__COMPAT_LAYER=RunAsInvoker`, or an old shell) | `.onInit` checks the token and aborts, nothing written. The E2E `/MACHINE` mode uses the same check (M2) | Elevated, E2E (E2E flavor) |
| M32 | The AUMID helper script runs from `%TEMP%` while elevated | Replaced by M45: there is no script and no PowerShell any more. (First version: the script was written into `<install dir>.new` and run by an elevated PowerShell, which still reads the user's modules and compiles in `%TEMP%`) | Superseded by M45 |
| M33 | An elevated child starts with a user-writable working directory | After the swap the setup moves its working directory to `%WINDIR%`, so `BwcUpdate.exe` (close and launch steps) never inherits `%TEMP%` or the staging folder | Doc |
| M34 | `/RELAUNCH` and the Hub is missing, or `BwcUpdate.exe` is missing (a rollback that did not finish) | The launch is skipped with a log line. The exit code does not change | Doc |
| M35 | The uninstall entry write fails after the swap | Same as M23: rollback, and a first install leaves no key | Elevated |
| M36 | A refusal in `.onInit` (not elevated, newer version installed, bad folder) | The setup exits before `.onInstFailed`. An update can reach this: the Hub has already closed, and the update helper checks its own rules only (EA4, EA5), not the host, the folder rules, or a pending restart. So with `/RELAUNCH` each refusal after the target folder is known starts the installed Hub with the failure result (M88) | E2E (`Installer_RefusedUpdate_StartsTheInstalledHubAgain`) |
| M37 | The uninstaller copies itself to `%TEMP%` and runs from there (the NSIS default) while it is elevated | Replaced in I2b. `UninstallString` is `"$INSTDIR\Uninstall.exe" _?=$INSTDIR` and `QuietUninstallString` is `"$INSTDIR\Uninstall.exe" /S _?=$INSTDIR`, in the ship setup and the E2E `/MACHINE` setup, so the uninstaller runs in place from the admin-only install folder and no copy of it is ever run from a user-writable folder. A run without `_?=` (the E2E per-user sandbox, which starts `Uninstall.exe /S /RUNID=<id>` itself) keeps the copy behavior. The build requires NSIS 3.10 or newer | Build (the strings in the generated key), E2E (per-user sandbox uninstall), Elevated |
| M38 | The uninstaller runs in place, so it cannot delete itself or the folder it runs from | `Delete "$INSTDIR\Uninstall.exe"` and `RMDir "$INSTDIR"` are tried first and are removed when the run was a copy (no `_?=`). When they fail, the same deletes are repeated with `/REBOOTOK`, so Windows removes them at the next restart. Only then. The run then says so (M90). The working directory is moved to `%WINDIR%` before the folder is removed, so the folder is not held by the uninstaller's own current directory. The retry loop for payload files is unchanged | E2E (per-user: files and folder are gone), Elevated (in place: reboot-pending list) |
| M39 | The uninstaller still unpacks its plugins folder (`$PLUGINSDIR`, for the System plugin) in `%TEMP%` while elevated | Not closed, and not closable from the script: NSIS creates that folder before the first script instruction, under a random `ns<hex>.tmp` name, with `CreateDirectory` (it must not exist). Recorded as an open risk for the user. The update path closes it for the installer (update-elevation.md HT1); a setup or uninstaller the user starts by hand does not have that protection. The environment of that hand-run setup is cleared by M48 and M49 records what is still open. When `System.dll` is still held at exit, NSIS queues that folder and the file for deletion at the next restart (seen in the first elevated run). The Elevated uninstall test accepts only `\??\%TEMP%\ns<letter><hex>.tmp` and the files directly in it, and records them as evidence | Doc, Elevated (restart queue) |
| M40 | `_?=$INSTDIR` names a folder other than the one the uninstall entry says | NSIS sets `$INSTDIR` to the `_?=` value. The existing rule applies: the uninstall key is removed only when its `InstallLocation` is this folder (case-insensitive), and the payload lists are the ones built into this uninstaller | Elevated |

Rows added by the second security review (I5). Written before the tests and the code, per AGENTS.md. The cases that need
HKLM or Program Files are proved only by the elevated runner; the rest by `Bwc.Update.Tests`, the release selftests, and the
unelevated installer E2E.

| ID | Case | Required result | Proof |
|----|------|-----------------|-------|
| M45 | The AUMID is written by an elevated PowerShell (finding 1) | PowerShell autoloads modules from the user's `Documents\WindowsPowerShell\Modules` (`PSModulePath`) and `Add-Type` compiles with `csc` in `%TEMP%`: user-writable code in an elevated process. There is no PowerShell and no script in the installer now. After the shortcuts are written the setup runs `"$INSTDIR\BwcUpdate.exe" --set-aumid "<lnk>" <id>` for each shortcut. The updater is the self-contained copy just moved into the admin-only install folder (the same bytes as the staged copy, which the move has emptied), started with the working directory `%WINDIR%` and the cleaned environment of M48. It sets `System.AppUserModel.ID` through `IPropertyStore` (manual COM, as the rest of `BwcUpdate` does COM) and reads it back. Its rules, refusals, and the no-log rule are update-elevation.md SA1 to SA12. `installer/scripts/bwc-set-aumid.ps1` is deleted and the `BWC_SCRIPTS_DIR` define is gone. A failure is still only a warning (the apps set their own AUMID at startup) | Update tests (SA), E2E (the user sandbox shortcuts carry both AUMIDs, `update.install.aumid`), Elevated (`fresh.shortcuts.*Aumid`) |
| M46 | `--set-aumid` fails (a refusal, a locked shortcut, COM failure, a read-back that differs) | The setup logs `WARNING: AppUserModelID ... was not written` with the exit code and goes on. It never fails the install | Doc |
| M47 | The uninstaller is started by hand as `Uninstall.exe _?=<a folder the user can write>` (finding 2) | The uninstaller trusts `_?=` for `$INSTDIR`, then runs `BwcUpdate.exe` from it elevated and deletes the payload names there. `un.onInit` (the ship uninstaller, and the E2E `/MACHINE` uninstaller) aborts, nothing changed, unless `$INSTDIR` is a plain absolute path (`BwcPlainAbsPath`), is inside the machine root (`BwcUnderMachineRoot`: `%ProgramFiles%`, for E2E `%ProgramFiles%\BWC-E2E`), and equals the HKLM `InstallLocation` of this run's key (case-insensitive, trailing backslash ignored). A missing key or value aborts too. The E2E per-user sandbox is not per-machine and keeps its own rules: its `InstallLocation` comes from the sandbox HKCU key, it runs with no `_?=`, and it needs no check | E2E (per-user sandbox uninstall still works), Elevated (`_?=` naming another folder is refused, the install folder and key untouched) |
| M48 | A hand-run setup or uninstaller passes the user's environment to the elevated `BwcUpdate` children (finding 3) | In a per-machine run, before the first child starts (`BwcInitMode` for the setup, `un.onInit` for the uninstaller), the setup enumerates its environment block (`GetEnvironmentStringsW`) and removes every variable whose name starts with `DOTNET_`, `COREHOST_`, `CORECLR_`, or `COMPlus_` (case-insensitive, so `CORECLR_PROFILER*`, `COREHOST_TRACE*`, `DOTNET_STARTUP_HOOKS`, `DOTNET_ADDITIONAL_DEPS`, `DOTNET_SHARED_STORE`, `DOTNET_ROOT*`, `DOTNET_gcServer`, `DOTNET_EnableEventPipe`, `DOTNET_DiagnosticPorts` and their `COMPlus_*` forms are all covered), and `__COMPAT_LAYER`. The same prefix rule as `ChildEnvironment` in `BwcUpdate` (update-elevation.md HE4). The E2E per-user sandbox keeps its environment | Elevated (a variable set before the setup is absent in the children: the stand-in record), Doc |
| M49 | What M48 cannot close | A runtime switch that was honored before the first script instruction stays: the setup's own start (a compatibility layer applies to the setup process itself), and the profiler or host trace of the children only if they are read from somewhere other than the environment. The children run after the clean-up, so they never see the variables. Recorded as the residual of M39 and of update-elevation.md HE5 | Doc |
| M50 | `<install dir>.upd` is never removed after an update (finding 6) | Each copy folder `<32 hex>` holds the verified installer and the installer's own `tmp` folder (HT1), so the "only plain files" rule kept every copy, and the uninstall and the M25 stale cleanup left `<install dir>.upd` behind. The rule now allows exactly one child folder in a copy folder: a plain (non-link) folder named `tmp` whose entries are all plain files. Its files are deleted, then the folder, then the copy folder. A `tmp` that holds a folder, a link, or an unreadable entry, any other folder, a link as `tmp`, and a copy folder that is the folder the setup runs from, all stay | Elevated (test 76 plants a copy with `tmp` and a plain file; the stale-cleanup test plants one too) |
| M51 | A reinstall before the restart that follows an uninstall (finding 7) | The in-place uninstaller queued `Delete /REBOOTOK Uninstall.exe` (M38). A setup run before the restart would put a new `Uninstall.exe` there, and Windows would delete it at the restart. `.onInit` (per machine) reads `PendingFileRenameOperations` (`REG_MULTI_SZ`, 64-bit view) as source/destination pairs, removes the observed `*1` prefix from a source, and aborts before the generic nonempty-folder warning only when a deletion pair names `\??\<install dir>\Uninstall.exe` (case-insensitive). It does not match a rename pair and never edits the system value. An unreadable or malformed value is not a refusal | E2E parser fixture (`unin.pendingParser`); Elevated (the uninstall test runs setup while the queue names the file, and expects the restart-first refusal) |
| M52 | The `--launch-hub` start at the end of the setup (the finish step or `/RELAUNCH`) flashes a console window, because `BwcUpdate.exe` is a console program started by `Exec` | A stray console window appears during an update or a first install | `BwcLaunchHub` starts `BwcUpdate.exe --launch-hub` through `nsExec::Exec`, so the process runs hidden. A failed start is ignored, and it never changes the setup's exit code | Doc (a visible run shows no console window) |

Known limits of the unelevated proof: nothing in this section that writes under Program Files, HKLM, or the all-users
Start menu is run by `scripts/test-installer-e2e.js`. The `Elevated` rows are proved only by the elevated runner
(`tests/Bwc.E2E/Installer`, category `Elevated`, I4), which a person installs and starts.

## Third tool: Local Group Policy Editor (0.2.0)

Release 0.2.0 adds `BwcGpedit.exe` (tool id `gpedit`, AUMID `BetterWindowsConfig.Gpedit`, icon `resources/bwc-gpo.ico`, embedded in the
exe through `ApplicationIcon`). Everything that ships, signs, licenses, installs, closes, updates, and releases `BwcRegedit.exe` now treats
`BwcGpedit.exe` the same way. The elevation, install folder, and update security model do not change. Written before the tests and the
code, per AGENTS.md. Each list of the product's apps lives in one table per script (`BWC_ROOT_APPS` in `scripts/release-policy.js`,
`InstallerRun.ProductShortcuts` in the installer E2E, `ShortcutAumidRules.Shortcuts` in the helper, `ToolCatalog` for the process
names), so a fourth tool is one row in each table and not a hunt through the files.

| ID | Case | Required result | Proof |
|----|------|-----------------|-------|
| M53 | The Start menu shortcut of the third tool | `Local Group Policy Editor (BWC).lnk` is written beside the Hub and Registry Editor shortcuts, in the same folder, with target `$INSTDIR\BwcGpedit.exe` and the icon location `$INSTDIR\BwcGpedit.exe,0` (the exe embeds the gpedit icon, so the shortcut shows it, never the Hub icon). The `(BWC)` suffix follows the Registry Editor shortcut, so the name never collides with the classic tool or the Windows "Edit group policy" entry. A write failure is fatal and rolls back (M23, M12) | E2E (`<case>.a.shortcuts` counts three, `<case>.a.icons`), Elevated (`fresh.shortcuts.*`) |
| M54 | The AUMID of the third tool | After the shortcuts are written the setup runs `BwcUpdate.exe --set-aumid "<lnk>" BetterWindowsConfig.Gpedit` (M45). A failure is a warning only (M46). The app sets the same id at startup (`AppIdentity.GpeditAppUserModelId`) | Update tests (SA13), E2E (`<case>.a.aumid` reads all three), Elevated (`fresh.shortcuts.gpeditAumid`) |
| M55 | Uninstall and rollback of the third shortcut | `BwcWriteFailed` (first install) and the uninstall delete the Gpedit shortcut next to the other two, so no shortcut of the product stays. The shortcut count is 0 after an uninstall | E2E (`uninstall.shortcuts`), Elevated |
| M56 | `BwcGpedit.exe` is running from the install folder during an update or uninstall | The close step names it like the other tools: `ProcessCommands.ProcessNames` is `BetterWindowsConfig` plus every `ToolCatalog` exe, so the process is found by name and by image path (HC3) and closed (exit 0), or blocks with exit 3. The setup texts name "Registry Editor (BWC) or Local Group Policy Editor (BWC)". A copy of the name that runs from another folder never blocks (`RunningImageRule`) | Update tests (`CloseRunning_*` for each tool of the catalog), E2E (the Hub refusal names both open tools) |
| M57 | Signing | `BwcGpedit.exe` and `BwcGpedit.dll` are signed with the other BWC root binaries. The match list is built from `BWC_ROOT_APPS` (`BetterWindowsConfig`, `BwcRegedit`, `BwcGpedit`, `BwcUpdate`) plus `Bwc.*.dll`; nothing else gets a signature. `--dry-run` and the verify step list the new files | Selftest (`artifact-signing-selftest.js`: the target list of the fixture folder) |
| M58 | A publish folder without `BwcGpedit.exe` | The required-file check (`REQUIRED_PUBLISH_FILES`, built from `BWC_ROOT_APPS`) exits `1` and names the file, exactly as for `BwcRegedit.exe`. The installer E2E publish builds `Bwc.Gpedit.App` too, so its installers carry the exe | Build, E2E (`test-installer-e2e.js` publish) |
| M59 | Notices include NuGet packages or a runtime version from another build flavor | Installer builds and E2E fixture builds pass the selected flavor and exact publish directory to `scripts/generate-nuget-licenses.js`. All product project assets use only `obj/ship` or `obj/E2E`; the runtime version uses the selected publish folder. A missing selected file fails even if the other flavor or a legacy unflavored file exists. Standalone notice generation defaults to ship and retains its both-RID mode. Every published `.dll`, `.exe` and `.winmd` that is not BWC's own must belong to a listed package, or the build stops and names the file (`build-scripts.md`, "Third-party notices leave out a shipped file") | Build; `artifact-signing-selftest.js` flavor fixture |

## Audit fixes (0.2.0): first-install rollback and template cleanup on uninstall

Written before the tests and the code, per AGENTS.md. INS-1 is a rollback that left a first install behind. INS-2 is the user's
decision that uninstall removes the imported policy templates and keeps the policy backups. Proof column as above.

| ID | Case | Required result | Proof |
|----|------|-----------------|-------|
| M60 | A first install fails after the move-in (a shortcut or the uninstall entry cannot be written, or a later move fails) | `BwcRollback` deleted the new files only. `BWC_PAYLOAD_MOVE_IN` also creates the payload folders, so the install folder stayed with empty payload folders and no `installed-files.txt`, and the next run refused it in `BwcCheckInstDir` ("not empty and not a Better Windows Config install") until the user deleted it by hand. After the file deletes the rollback now removes the payload folders (`BWC_PAYLOAD_RMDIRS`: `RMDir` without `/r`, deepest first, so a folder with anything else in it stays). It then restores the previous version if there is one. When no previous install is in place afterwards, it removes the install folder itself with `RMDir` (never `/r`, so a folder that still holds a file is never deleted). Nothing of the first install is left: no shortcut, no key, no `.new`, no `.old`. The same setup run again succeeds | E2E (`Installer_FirstInstallFailure_RollsBackAndRerunSucceeds`) |
| M61 | The abort text after a rollback | An upgrade keeps "The upgrade was rolled back. The previous version is still installed. Nothing else was changed." A first install must not claim a previous version: "The first install failed and was rolled back. Nothing was installed and nothing else was changed." The setup tells them apart after the restore step: a first install has no `installed-files.txt` in the install folder (the new one was deleted and none came back from `.old`); an upgrade has the restored one. This is the same fact `BwcWriteFailed` uses (no manifest in `.old`), read at the point where the restore has finished, so a move-out that failed before it moved the manifest still reads as an upgrade. A silent setup shows no abort text, so the text itself is checked by the NSIS source audit (`auditNsisSource`: `BwcRollback` holds both texts and the first-install text does not name a previous version) | Build (audit), Doc |
| M62 | Uninstall and the imported policy templates | The Local Group Policy Editor imports ADMX/ADML files into `%ProgramData%\BetterWindowsConfig\PolicyDefinitions` (and `<language>\*.adml` below it). The uninstaller deletes only `*.admx` files directly in that store folder and `*.adml` files directly in its language folders (the extension is compared in the script, so a short-name match such as `x.admxold` is never deleted). It then removes each language folder and the store folder only when they are empty (`RMDir` without `/r`), then `%ProgramData%\BetterWindowsConfig` only when that is empty. An unrelated file in the store folder or in a language folder stays, and so does the folder that holds it. Failing to delete or remove anything is a log line and never fails the uninstall | E2E (`Installer_Uninstall_RemovesTemplatesKeepsBackupsAndOthers`, `Installer_Uninstall_TemplatesOnlyRemovesTheDataRoot`) |
| M63 | The policy backups | `%ProgramData%\BetterWindowsConfig\gpedit\backup` (`SystemGpoStorePolicy`) is never entered, listed, or deleted by the uninstaller. The data root stays because it holds `gpedit`, so the backups survive byte for byte | E2E (`Installer_Uninstall_RemovesTemplatesKeepsBackupsAndOthers`) |
| M64 | A link on the path | The step is skipped as a whole, with a log line, and nothing is deleted when the data root, the store folder, or any language folder is a reparse point (junction or symbolic link), is a file, or cannot be read. The check is `GetFileAttributesW` with the directory bit and the reparse bit (the same test `BWC_PROTECTED_CLEAN_BODY` uses for `<install dir>.upd`), made for every folder before the first delete, so a link found late never leaves half the work done. There is no `RMDir /r` and no wildcard delete across a folder: each file is deleted by its own name after its attributes show a plain file. A junction target is never touched | E2E (`Installer_Uninstall_LinkedStoreFolderIsNotFollowed`, `Installer_Uninstall_LinkedLanguageFolderSkipsTheStep`) |
| M65 | The E2E flavor and the real `%ProgramData%` | The ship uninstaller takes the data root from the all-users Common AppData folder (`$APPDATA` with the all-users shell context, which is `%ProgramData%`). Windows finds that folder and the all-users Start menu through the variables `SystemDrive` and `ProgramData`, so a per-machine run sets them from the system first (M82). The E2E flavor never reads the real folder: `BWC_E2E_INSTALLER_PROGRAMDATA` names a folder that stands in for `%ProgramData%` (the store is `<that folder>\BetterWindowsConfig\PolicyDefinitions`), set by the test inside its run folder. When it is unset, empty, or not a plain absolute path, the E2E uninstaller skips the step and logs why. The ship build never reads the variable | E2E (`Installer_Uninstall_RemovesFilesShortcutsAndKey` runs without the variable and compares the real folder before and after), Build (the variable appears only under `!ifdef BWC_E2E`) |
| M66 | M24 and the "never touches a data root" lines | They now read: the uninstaller never touches a user's data folder (`%LOCALAPPDATA%\BetterWindowsConfig`) or `%TEMP%`, and touches `%ProgramData%\BetterWindowsConfig` only as M62 to M64 say | Doc |
| M67 | The data root is owned by someone else (audit finding PD-1) | A standard user can create `%ProgramData%\BetterWindowsConfig` and own it, and an owner can swap the store folder for a junction between the link check (M64) and the deletes (an oplock race), so the elevated uninstaller would delete `*.admx` and `*.adml` in a folder of the user's choice, for example `C:\Windows\PolicyDefinitions`. The link check alone does not close that. Before the first delete, the data root, the store folder, and every language folder must be owned by `BUILTIN\Administrators` (S-1-5-32-544) or `LocalSystem` (S-1-5-18), read with `GetNamedSecurityInfoW` (`SE_FILE_OBJECT`, `OWNER_SECURITY_INFORMATION`) and `IsWellKnownSid` (26 and 22). Any other owner, or an owner that cannot be read, skips the whole step with a log line, as a link does, and nothing is deleted. Only the E2E flavor (`!ifdef BWC_E2E`) also accepts the current user's SID (`EqualSid` against the process token), because the unelevated test makes the sandbox folders. The ship build never accepts it. The old ship behavior of a user-owned data root (the Hub made it unelevated) is a skip until PD-1 is fixed in the app | E2E (the positive path: the sandbox folders owned by the current user are cleaned in the E2E flavor), Build (`auditTemplateCleanup`: the ship branch has the owner check and no current-user acceptance and does not read the E2E variable). The refusal of a stranger owner cannot be shown unelevated: an unelevated process can make files owned only by its own user, and handing a folder to another principal needs `SeRestorePrivilege` or `SeTakeOwnershipPrivilege` |
| M68 | Upgrade moves listed files of the previous version to `<install folder>.old` | `installed-files.txt` lines end with CR LF, and NSIS `FileRead` keeps both trailing characters (`$\r$\n`), so stripping `$\r` alone leaves `$\r$\n` and skips every listed file. `BWC_MOVE_OUT_LISTED_BODY` strips `$\n` first and then `$\r`, moves every listed file to `.old`, and removes empty parent folders up to `$INSTDIR`. A file listed in the previous manifest that the new version no longer ships is gone after upgrade; an unlisted user file stays | E2E (`Installer_Upgrade_RemovesStaleManifestFilesAndKeepsUnlisted`) |
| M69 | An upgrade fails after the move-in (shortcut or uninstall entry cannot be written, entering `BwcWriteFailed` -> `BwcRollback`) | `BWC_RESTORE_LISTED_BODY` strips `$\n` first and then `$\r`, moves every listed file of the previous version back from `<install folder>.old`, restores `installed-files.txt` and `Uninstall.exe`, and removes `.new` and `.old`. Every file of the previous version is back byte for byte, `DisplayVersion` stays at the previous version, and a rerun after clearing the blocker succeeds | E2E (`Installer_UpgradeFailure_RollsBackPreviousVersionIntact`) |

## Audit fixes (0.2.1): installer ownership and late shell-state rollback

The E2E scenarios were added before these runtime changes, per AGENTS.md. They run only in the per-user sandbox; they do not
exercise UAC, machine writes, or reboot behavior.

| ID | Case | Required result | Proof |
|----|------|-----------------|-------|
| M70 | Two setup, update, or uninstall processes target one install folder | Setup, updater-launched setup, and uninstaller take a named mutex derived from the case-folded absolute target before staging or mutating files, registration, or shortcuts. A blocked setup has not created `.new` or `.old`. After release, both setups run sequentially and the final payload hashes and inventory match B's published files, the registration and shortcuts describe B, and no staging or backup folder remains. The mutex is created without initial ownership, so the single wait is the only acquisition and the single release frees it | E2E (`Installer_SameTargetSetupsSerializeBeforeStaging`, `serialize.complete`) |
| M71 | A write fails after the new `DisplayVersion` is stored, and a shortcut restore also fails | Before changing registration or shortcuts, setup saves the complete prior uninstall key and product shortcut files under `.old`. A late failure restores the key including unrecognized values and types, then attempts every shortcut even if an earlier copy or removal failed. When a shortcut had no saved copy, the restore checks whether it remains after `Delete`; an already absent shortcut is fine, but a link that remains marks restore failure. `BwcRollback` then retains `.old` for manual recovery | E2E (`Installer_LateUpgradeFailure_RestoresRegistrationAndShortcuts`, `latefail.registrationRestored`, `latefail.shortcutsRestored`, `latefail.filesRestored`); NSIS selftest checks each restore branch |
| M72 | `BwcSaveShellState` and `BwcRestoreShellState` (M71) run `reg.exe export` and `reg.exe import`, a console program, so `ExecWait` flashes a console window during an upgrade or a rollback | Both commands run through `nsExec::Exec` with no window. Only `"0"` is success; any other result (including `error` and `timeout`) takes the existing failure branch | Doc (a visible run shows no console window) |

## Third tool: Services (0.3.0)

Written before the E2E cases and implementation, per AGENTS.md. The new tool joins the shared payload, signing list,
Hub catalog, Start menu shortcuts, AppUserModelIDs, updater allowlist, rollback snapshot and uninstaller. A 0.2.x upgrade
must keep its Hub data and both existing tools while adding Services.

| ID | Case | Required result | Proof |
|----|------|-----------------|-------|
| M73 | The Services shortcut is omitted, points at the wrong exe, or takes the Hub icon | The setup creates `Services (BWC).lnk` beside the Hub and existing tool shortcuts, targets `$INSTDIR\\BwcServices.exe`, and uses that exe at icon index 0. Any shortcut write failure rolls the payload, uninstall entry, and all shortcut bytes back together. Uninstall removes the Services shortcut | E2E (`old02.after.shortcuts`, `.targets`, `.icons`, `.uninstall.shortcuts`); Elevated (`fresh.shortcuts.services`) |
| M74 | Services receives another tool's AppUserModelID, or rollback skips or leaves its shortcut behind | The process identity is `BetterWindowsConfig.Services`, the installer writes that exact id to `Services (BWC).lnk`, and `ShortcutAumidRules` accepts only this name/id pair inside the installer's shortcut folder. Rollback attempts Services even after an earlier shortcut restore fails. If Services was absent before the update, rollback accepts it only when the post-delete path is absent; a remaining link marks rollback failed and keeps `.old` | Update tests (SA); E2E (`old02.after.aumid`, `old02.rollback.shortcutsRestored`); Build (cross-table and restore-flow selftest) |
| M75 | The Services exe is not published, signed, included in notices, or isolated by build flavor | The shared tool table requires and signs `BwcServices.exe`/`BwcServices.dll`, and the Services project assets are included in notices. The Services ship output has its ship manifest and no fake SCM seams; E2E output uses the E2E manifest and build flavor | Build; selftest (`tools: the tool lists agree`); E2E (`scripts/test-installer-e2e.js` publishes Services) |
| M76 | A 0.2.x install is updated to 0.3.0 and loses existing user state or a previous executable/shortcut | The fixture begins with the versioned two-tool 0.2.x layout: Hub, Registry Editor, Local Group Policy Editor, its original three shortcuts, and seeded settings. The update adds Services while preserving the data file byte for byte, replaces the old payload with the new one, and leaves exactly four correct shortcut targets, icons, and AppUserModelIDs. A failed late shell write restores all previous shortcut bytes, including removing `Services (BWC).lnk` if it did not exist before | E2E (`old02.after.*`, `old02.rollback.*`); Elevated (`fresh.shortcuts.*`) |

## Audit fixes (0.4.1): rollback restore, held payload file, uninstall backup, messages

Written before the tests and the fixes, per AGENTS.md. The E2E cases run unelevated in the per-user sandbox (installer-e2e.md 141 to 143).
The NSIS log is not captured by the E2E runner, so the rollback is proved by its end state (see M78).

| ID | Case | Required result | Proof |
|----|------|-----------------|-------|
| M77 | A file under a payload folder cannot be removed during a failed upgrade's rollback (a user file stays in it), so `RMDir` fails and leaves the NSIS error flag set when `BwcRollback` starts the restore walk | The restore walk clears the error flag before it opens the restored manifest, so the walk runs. Every file of the old version is back with its old SHA-256 and version, the user file is unchanged, and no `.new` or `.old` folder remains | E2E (`Installer_LateUpgradeFailure_RestoresSubfolderUserFile`, `latefailsub.filesRestored`, `latefailsub.userFileKept`) |
| M78 | The upgrade fails in the move-out: a payload file of the installed version is held open with `FileShare.Read` and no `FileShare.Delete`, so its rename fails before any new file moves in | `BwcCommit` sends the run to `BwcRollback`, which puts back every file moved out before the held one. The setup exits non-zero, the held file stays in place with its hash, every old file is back with its hash, the Hub version and `DisplayVersion` are the old ones, and no `.new` or `.old` remains. The end state is the proof of the rollback, because only the restore walk can bring back a moved-out manifest and leave no `.old` after a failed move-out | E2E (`Installer_UpgradeFailure_RollsBackPreviousVersionIntact`, `upfail.heldFileInPlace`, `upfail.rolledBack`, `upfail.filesRestored`) |
| M79 | The "running in another Windows session" and "still running" messages name three apps, and the setup window caption has no version | Both messages name every app: Better Windows Config, Registry Editor (BWC), Local Group Policy Editor (BWC), Services (BWC), Local Security Policy (BWC), and Task Scheduler (BWC). The setup caption shows the product name and the version | Doc (silent runs show no message box; check the caption by hand on a visible run) |
| M80 | Uninstall leaves `<install folder>.old` behind after a finished upgrade | The uninstaller removes `<install folder>.old` only when `upgrade-cleanup-pending` exists in the install folder and `.old` is a plain folder (never a link or junction). The finish step writes the marker before it removes `.old`, so the marker says the backup is safe to remove | E2E (`Installer_Uninstall_RemovesFinishedBackupWithMarker`, `uninstallBackup.oldRemoved`) |
| M81 | The setup decides whether earlier apps must be closed by testing for `BwcUpdate.exe` in the install folder | The close step runs when `installed-files.txt` is in the install folder. A non-empty install folder without that manifest is already refused (M8), so every earlier install the setup accepts still gets the close step. A folder with the manifest and no updater also gets the close step, which uses the staged updater | Doc (every E2E upgrade runs the close step; `upstale` and `upfail` cover the path) |

## Audit fixes (0.4.2): cut-off upgrades, system folders, refusals during an update

Written before the tests and the fixes, per AGENTS.md. "Cut off" means that the setup process ended without running its own
failure path: power loss, a stopped process, a crash. The names below: A is the installed version, B the version of the setup
that was cut off, C the setup that runs next (often B again). `.old` and `.new` are `<install folder>.old` and
`<install folder>.new`.

Ways the recovery itself can go wrong, and the rule against each:

- It deletes the only copy of an old file. Nothing is deleted from `.old` before every listed file is back, and a file that the
  walk does not know stops the run instead of being deleted.
- It takes a folder of the user for its own. It acts only on marks that a setup leaves. The swap makes `.old\rollback-state`
  before it moves the first file, so a backup with that folder is the work of a setup. Setups up to 0.4.1 made it only after the
  swap. For them the mark is a `.new` that still has its manifest (cut in the swap) or that has no file except `Uninstall.exe`
  (cut after it), or a `.old` without any file except `Uninstall.exe`. Without a mark the refusal stays (M87).
- It is cut off too. Every step can run again: the manifest of A moves last, so until then the next run sees the same state.
- It leaves files of B that neither A nor C lists. Files of B that were already moved in are added to A's manifest before it goes
  back, so the next move-out takes them away.
- It changes something while the user still reads the first page. `.onInit` only looks; the section makes the changes, and it
  looks again first.

| ID | Case | Required result | Proof |
|----|------|-----------------|-------|
| M82 | A user sets `ProgramData`, `ALLUSERSPROFILE`, or `SystemDrive` in `HKCU\Environment`. Windows builds the environment of the elevated setup and uninstaller from there (update-elevation.md HE2), and it resolves the all-users Start menu and `%ProgramData%` through these variables | A per-machine run sets the three variables of its own process before it uses either folder: `SystemDrive` from `$WINDIR` (not from the environment), then `ProgramData` and `ALLUSERSPROFILE` from the all-users `$APPDATA`, which Windows then resolves with the right drive. The shortcuts, the AUMID step, and the template cleanup use the real folders, and the children inherit the right values. The E2E per-user sandbox keeps its environment, as with M48 | Elevated (`InstallerMachine_SystemFoldersDoNotFollowTheEnvironment`) |
| M83 | B is cut off in the swap: the install folder has no `installed-files.txt`, and `.old` has the one of A. The install folder then holds a mix of A and B or nothing, and the shortcuts lead to missing files | The next setup does not refuse the mixed folder. It adds each file that B had moved in (listed in `.new`, no longer in `.new`, present in the install folder) to A's manifest in `.old`, moves every listed file back, then `Uninstall.exe`, then the manifest. It removes `.old` when no file is left in it. A is then complete, and the upgrade to C runs as usual. When a file cannot be moved back, the setup stops, keeps `.old`, and says to close the programs and run it again | E2E (`Installer_CutOffUpgrade_PutsThePreviousVersionBackAndUpgrades`, and `Installer_StoppedSetup_IsRepaired` with a setup that really ends there) |
| M84 | A first install is cut off in the swap: files are in the install folder, no manifest is there, `.old` holds no file, and `.new` still has B's manifest | The files that B had moved in are listed in a manifest for the install folder, so it counts as an earlier install, and the setup replaces them. A file that `.new` does not list is never touched | E2E (`Installer_CutOffFirstInstall_RunsAgain`) |
| M85 | B is cut off after the new files are in place (while it writes the shortcuts, the uninstall entry, or the AUMIDs): the install folder has a manifest, and `.old` has no marker | The backup is not needed any more. The setup moves a missing `Uninstall.exe` in, writes the marker, and removes `.old` as after a finished upgrade | E2E (`Installer_CutOffAfterTheSwap_FinishesTheUpgrade`) |
| M86 | The rollback of B is cut off | B's manifest leaves the install folder before B's files do, and A's manifest comes back after everything else. Every cut in between is M83, and a cut after the last step is M85. A 0.4.1 rollback that was cut while it deleted B's files still has B's manifest in the install folder and looks like M85. The run then drops the backup and installs a complete version, so nothing is missing at the end | E2E (`Installer_StoppedSetup_IsRepaired`) |
| M87 | `.old` exists and none of the marks of M83 to M85 is there (a copy that the user made, a folder of another program) | The refusal stays: the run stops before any change and names the folder | E2E (`Installer_UnknownBackupFolder_IsKept`) |
| M88 | An update is refused in `.onInit`. The Hub closed itself for the update, and nothing starts it again | With `/RELAUNCH`, every refusal after the target folder is known starts the installed Hub through `BwcUpdate.exe --launch-hub --update-result InstallerFailed`, after the message of an interactive run. A per-machine run knows the folder only after `BwcPickMachineTarget`, so the setup never starts a program from a folder that `/D=` names. Without `/RELAUNCH` nothing starts. The exit code stays the one of the refusal | E2E (`Installer_RefusedUpdate_StartsTheInstalledHubAgain`) |
| M89 | A file in a leftover `.new` is held open, so `RMDir /r` and the later write of that file fail. The NSIS default lets a silent run skip the file | `AllowSkipFiles off`. After the removal of `.new` the setup checks that no file is left, and stops with the folder's name when one is. The installed version is unchanged and still complete | E2E (`Installer_HeldStagingFile_StopsBeforeTheSwap`) |
| M90 | The uninstaller runs in place, so Windows removes `Uninstall.exe` and the folder at the next restart. Nobody tells the user, and a new install is refused until then (M51) | When a delete was queued for the restart, the uninstaller logs it, and an interactive run shows one message: Windows removes the last file at the next restart, and a restart is needed before a new install. A silent run shows nothing | Elevated (the restart queue), Doc (the message on a visible run) |
| M91 | A file cannot be written while the payload goes to `.new` (the disk is full). The setup stops there (M89), and `installed-files.txt` in `.new` is still open, because it is written beside the payload. Windows does not delete an open file | `<install folder>.new` stays with that one file. The next setup removes it, but the uninstaller does not know it, so it stays for good when no setup follows. The open handle has a variable of its own (`$BwcStageManifest`), which is empty while no file is open. `.onInstFailed` closes it before it removes the folder. A register would not do: other functions use all of them, and a second close of a number that is free again can close another handle | E2E (`Installer_StagingWriteFails_RemovesTheStagingFolder`) |

## Fifth tool: Task Scheduler (0.5.0)

Written before the change of the installer, per AGENTS.md. The upgrade cases are in installer-e2e.md 156 to 160.

| ID | Case | Required result | Proof |
|----|------|-----------------|-------|
| M92 | The Task Scheduler shortcut is omitted, points at the wrong exe, or gets the identity of another tool | The setup creates `Task Scheduler (BWC).lnk`, targets `$INSTDIR\BwcTaskschd.exe`, takes icon index 0 of that exe, and writes `BetterWindowsConfig.Taskschd` | E2E (`<case>.after.shortcuts`, `.targets`, `.icons`, `.aumid`); selftest reads the NSIS source |
| M93 | The rollback chain ends at the Local Security Policy shortcut, so a failed upgrade from 0.4.2 leaves the new shortcut behind | The restore step of every shortcut goes on to the next one, and only the last one ends the chain. A shortcut that did not exist before is deleted and checked | E2E (`old04.rollback.shortcutsRestored`); selftest reads the chain |
| M94 | Setup or uninstall runs while Task Scheduler is open and does not see it | The close step of `BwcUpdate.exe` finds processes by their image folder. Both messages name the tool | Update tests (process names); E2E (every upgrade runs the close step) |
| M95 | Uninstall leaves the shortcut or the exe | Both are in the lists that the uninstaller removes | E2E (`<case>.uninstall.payload`, `<case>.uninstall.shortcuts`) |
