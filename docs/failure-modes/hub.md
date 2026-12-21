# Hub failure modes

Scope: `src/Bwc.Hub` startup, the launcher window, the menu bar and tool list, tool launching,
the About dialog, the update check and install, settings, single instance activation, and the Hub
E2E checks. This document describes how each failure is detected and what the Hub does about it.

## Startup and identity

The Hub manifest keeps `requestedExecutionLevel` at `asInvoker`, so launching the Hub never raises
a UAC prompt. `AppIdentity.SetCurrentProcessAppUserModelId` runs before the first window and keeps
the existing `BetterWindowsConfig.Hub` id. A failed identity call is traced in ship builds and does
not stop startup.

`CrashHandler.Install("hub", showDialog: true)` runs first, then the single-instance gate, and
`Log.Initialize("hub")` runs only in the first instance, after the gate. A second instance never opens
the shared daily log file, so its messages (the activation handoff and its failures) go to `Trace`
through the safe trace helper. A startup log entry records that the Hub opened. If the log directory
cannot be created, logging falls back to `Trace` and startup continues. The window icon is `bwc.ico`
beside the executable, and the exe carries the same icon through `ApplicationIcon`. A missing icon
file leaves the default window icon and does not stop startup.

## Tool registry and tool icons

`ToolCatalog.Tools` (in `Bwc.Core`) is the registry: id, display name, executable name, and
description. The Hub keeps no second list. The tool icon is not stored in the registry. It is read
at run time from the tool's icon file beside the exe. When that file is missing, the shell thumbnail API of
the exe supplies the icon at the row icon size, 16 DIP scaled to the window. When the
executable is missing or the shell returns nothing, the row shows no icon and the name and
description still show.

The Status column shows `Installed` when the executable exists beside the Hub and `Not installed`
otherwise. The status is read when the window opens and again before each launch. A missing
executable never removes the row, so the list has the same shape on every machine.

## Tool icon scale (0.4.1)

Written before the code of the 0.4.1 Hub piece (P16), per AGENTS.md. The row icon is shown at 16 DIP, so it is
decoded in logical pixels and the bitmap follows the window's scale.

| ID | Failure | What the user sees | Detection (check id) |
|----|---------|--------------------|----------------------|
| IC1 | The icon is decoded at 16 physical pixels, so it is scaled up above 100 percent | Soft tool icons at 125, 150 and 200 percent | Code review: `HubTools.LoadIconAsync` sets `DecodePixelType.Logical` on each `BitmapImage` it creates |
| IC2 | The shell thumbnail fallback asks for 16 physical pixels, so the fallback icon is scaled up above 100 percent | Soft fallback icons for tools with no icon file, at 125, 150 and 200 percent | Code review: `HubTools.LoadIconAsync` requests the thumbnail at the row size times the window scale, in physical pixels |

## Menu bar and keyboard

The menu bar is built from `Strings/en-US/Resources.resw`. Each mnemonic is an ampersand in the
resource text. The menu bar and its items use the shared Dense styles (`BwcMenuBarStyle`,
`BwcMenuBarItemStyle`, `BwcMenuFlyoutItemStyle`), looked up through the merged theme dictionaries.
Each leaf registers its action with `Bwc.UI.Menu.MenuItemActions`, so a mnemonic letter runs the
same action as a click. A menu command that throws is logged and the window stays open, because a
fire-and-forget task would otherwise drop the exception. The menu router is
`Bwc.UI.Menu.ClassicMenuKeyboard`, created when the window root loads and disposed when the window closes. Alt followed by a mnemonic opens a top level menu (Alt+H
opens Help), Alt alone or F10 activates the bar, Left and Right move between top level items, Down
opens the flyout, and Escape closes the flyout and restores the previous focus.

The tool list is a `ListView` in single selection mode. Enter and a double click launch the
selected row. The Launch button launches the same row. The list is the first tab stop when the
window opens. Tab moves to the Launch button and then the status line, so every command is reachable
without a pointer.

If the menu router cannot be created (the window handle is not available), the menu bar still
works with a pointer, the Hub writes a warning to the log, and only the Alt mnemonics are lost.

## Tools menu access keys (0.4.1)

Written before the code of the 0.4.1 Hub piece (P16), per AGENTS.md. Each tool item takes its access key from the
first letter of its name that no earlier tool item uses. The names come from the tool catalog, not from
`Strings/en-US/Resources.resw`.

| ID | Failure | What the user sees | Detection (check id) |
|----|---------|--------------------|----------------------|
| MK1 | Local Group Policy Editor and Local Security Policy both take L, so Alt+T then L runs one item and the other has no key | Local Security Policy has the key P ("Local Security &Policy") | Code review: `BuildMenuBar` passes the keys already in use to `WithMnemonic`; the Tools items are R, L, S and P |

## Missing tool executable

The launch path is always `<publish directory>\<Tool.ExeName>`, where the publish directory is
`AppContext.BaseDirectory`. Before starting anything the Hub checks `File.Exists`. When the file is
missing, `HubStatus` shows a message that names the expected full path, the failure is logged with
`Log.Warn`, and no process is started. The rest of the tool list stays usable.

## Launch failure

`Process.Start` uses `UseShellExecute = true` so Windows applies the target executable's own
manifest, exactly as Explorer would. The working directory is `AppContext.BaseDirectory`, and the
returned `Process` object is disposed immediately because the Hub does not manage the child
lifetime. No `--elevated` argument is passed.

A `Win32Exception` is caught and its message, which includes the Win32 error text, is written to
`HubStatus`. The exception is also logged with `Log.Exception`. Other unexpected start failures use
the same status path with the exception message. A successful start clears the error and shows a
short launched message. Startup and launch errors never open a MessageBox.

Native error 1223 (`ERROR_CANCELLED`) means the user canceled the UAC consent prompt of a tool that
requests elevation. It is a quiet cancel: `HubStatus` shows "Launch was canceled.", the event is
logged at Info (not as an exception), and no error dialog is shown. The rest of the list stays usable.

## Launch triggers

Enter on the list launches the selected tool once per press. Key auto-repeat (a held Enter) is
ignored, so holding the key does not start a process per repeat. A double tap launches only when the
tap lands on a tool row. A tap on the column header, on the empty area under the last row, or on the
scroll bar does nothing. The row under the double tap becomes the selected row before it launches.
The Launch button always launches the selected row.

## UAC and elevation

The Hub stays at medium integrity. Because `UseShellExecute` is true, the child's manifest decides
whether it elevates. If the tool requests `highestAvailable` and the user is an administrator, the
child runs at high integrity after the normal consent prompt. The Hub does not wait for the child
and does not try to elevate itself. If the user cancels the consent prompt, `Process.Start` fails
with the cancelled error and that text appears in `HubStatus`. E2E runs set `__COMPAT_LAYER` to
`RunAsInvoker` so the same code path is tested without a prompt.

The update helper (`BwcUpdate.exe`) is started with `UseShellExecute = false` and
`CreateNoWindow = true`. Its manifest is `asInvoker`, so it never raises a prompt. The Hub does not set
`__COMPAT_LAYER` on the helper, and the helper removes it from its own environment before it starts the
installer or the Hub, so the compatibility layer does not leak into them.

## About dialog

About is a classic dialog (`ClassicDialog`, owned by the Hub window, which is disabled while it is
open) with the product name, the short version, the copyright, and the license (MPL-2.0 with its
URL). Every update message is a `ClassicMessageBox` or the update dialogs in `Dialogs/UpdateDialogs.cs`. The short version is the display version without build metadata:
`0.1.0`, plus the prerelease label when one is set (`0.1.0-beta.1`), plus ` (commit abc1234)` when
the build recorded a full commit hash. The full 40-character hash is never shown. A missing or
non-hexadecimal commit omits the commit part.

The About and update dialogs paint the palette face and palette text through `ClassicDialog`, so
their text is readable in light and dark. A dialog that paints its text without its face (black
text on the window backing) passes UI Automation text checks, so the E2E checks also read the
client-area pixels: the most common color must be the palette face, and each static text control
must have strong contrast against it. A failure names the dialog and the text rectangle.

When `THIRD-PARTY-NOTICES.txt` is in the install folder, About shows a second button that opens
that file with the shell. When the file is absent, the button is not shown and the text says that
no notices file is included. A failure to open the file is logged and the About dialog stays open.

## Window size and position

The window restores its saved bounds (physical pixels, clamped to the work area and to the minimum
size) from the Hub settings, and saves them when it closes. The display is chosen from the saved
rectangle with `DisplayArea.GetFromRect(saved, Nearest)`, the same rule Regedit uses, so a window saved
on a second monitor returns to that monitor and not to the primary display. A saved rectangle on a
display that is gone resolves to the nearest remaining display and is clamped into its work area.

While the window is maximized, the saved bounds are the restored (normal) rectangle, read from
`GetWindowPlacement`, and not the maximized rectangle. The settings file also records
`WindowMaximized`. A later start restores the normal rectangle and then maximizes when that flag is
set. A minimized window still saves nothing. On the first run there are no saved
bounds, so the window is sized to fit the tool list: the list is as tall as its header and rows, with
no empty band under the last row. The width is 600 DIP, and the height is measured from the layout
after the first pass, so the client area matches the content at the current DPI.

## Window close from File > Exit and the update install (0.4.1)

Written before the test and the code of the 0.4.1 Hub piece (P16), per AGENTS.md. File > Exit and the close before an
update install post `WM_CLOSE` to the window, as the Local Group Policy Editor does. The close then runs through
`AppWindow.Closing`, which saves the window settings once, as the close button does. `Window.Close` skips that event.

| ID | Failure | What the user sees | Detection (check id) |
|----|---------|--------------------|----------------------|
| WC1 | File > Exit closes with `Window.Close`, which skips the closing handler, so the saved rectangle is not updated | After Exit and a new start, the window is back at its old place | `Hub_FileExit_SavesWindowBounds` (`hub.fileExit.menu`, `hub.fileExit.exited`, `hub.fileExit.saved`, `hub.fileExit.restored`) |
| WC2 | The update install closes the Hub with `Window.Close`, so the session's bounds are not saved before the installer runs | After an update the Hub opens at an older rectangle | Code review: `InstallAsync` requests the close with `RequestClose`, and the save is in `OnAppWindowClosing` only |
| WC3 | A second close request saves the settings again, or a close request reaches a window that is already gone | A second write of the same file, or a failed post | Code review: `RequestClose` does nothing once `IsClosed` is set; a `WM_CLOSE` queued behind the first is dropped when the window is destroyed |

## Update check

Help > Check for Updates runs `BwcUpdate.exe --check --manifest-url <url> --signature-url <url>
--channel <stable|beta> --current-version <version>` on a worker task. The check verifies the signed
manifest only, so it downloads no installer and stages nothing. The UI thread never waits for it. The
progress dialog has one Cancel button. Cancel kills the helper's process tree and reports nothing, so no
result dialog follows a cancel. The check never blocks the window. The Hub kills a check that runs longer
than 3 minutes (two manifest reads of at most 60 seconds each, with a margin).

Each channel has its own manifest URL in the build (`UpdateSources.BuildStableManifestUrl` and
`BuildBetaManifestUrl`). A URL set in Hub settings applies to the channel that is selected.

Outcomes, in the order the Hub checks them:

1. No manifest URL is configured for the selected channel (none in the build, none in settings, no E2E
   override). The Hub shows the "not configured" message and starts no process.
2. The helper is not in the Hub folder. The Hub shows the expected path and starts no process.
3. The helper cannot be started. The Win32 message is shown and logged.
4. The helper does not finish within 3 minutes. Its process tree is killed and the Hub shows a
   timeout message.
5. The helper prints no JSON line with an `ok` field, or the line is not the expected shape. The Hub
   shows the exit code and that no result was returned.
6. `TrustedKeysNotConfigured` (the release key is still the placeholder). The Hub shows the same
   deliberate "not configured" message as case 1, not an error, because the build has no release key
   yet.
7. `TrustedKeysInvalid` (a key list that is set but malformed). The Hub shows a distinct message that
   the update key list is invalid. It is not "not configured".
8. `ChannelMismatch`: the server's manifest is for the other channel. The Hub shows a message to check
   the update channel in Update Settings.
9. `ManifestExpired`: the signed manifest has passed its expiry. The Hub shows that and suggests trying again later.
10. `SameVersion`, `Downgrade`, or `PrereleaseOnStable`: nothing newer is offered for this channel.
   The Hub shows "up to date".
11. `ok: true`: an update is offered by the verified manifest. The Hub shows the version, the
   release notes link from the manifest (only the https URL the helper validated), and the buttons
   "Download and Install" and "Later".
12. Any other failure (URL rejected, signature invalid, and so on): the Hub shows a plain sentence that the
   update could not be verified and was not installed. The failure name and the helper's detail go to the log
   only. A manual check shows the sentence; the startup check logs it.

Each failure in 6 to 9 and 12 has its own plain sentence in `Strings/en-US/Resources.resw`, and the code name never
reaches the dialog. A manual check that is clicked while the startup check runs waits for that check and shows its
result (see "Settings version and startup check").

## Update install

Download and Install first refuses while a tool process runs from the Hub folder (the Hub shows a message
that names it and stops; the installer would refuse too, after the Hub had closed).

Then the download step runs: `BwcUpdate.exe --download` with the same arguments as the check. It
re-verifies the manifest, reuses a verified staged installer for the same version and SHA-256 when one
exists, or downloads and verifies the installer. A progress window with Cancel is shown, and it shows the
percentage from the helper's progress lines (the status line shows it too). A failed download is titled
"Update Download Failed"; a canceled download says so and changes nothing. The download is killed after 35 minutes
(the manifest pair's 2 minutes plus the helper's 30 minute installer limit, with a 3 minute margin). A cancel or a timeout
kills the helper, and the Hub then removes any staging folder without a receipt. A failure shows the
helper's failure name and detail.

When the download finishes, the Hub checks that the staged version is still the offered version
(otherwise "The update server now offers a different version. Check for updates again."). It then
starts `BwcUpdate.exe --apply <installer.exe> --receipt <receipt.json> --current-version <version>
--install-dir <Hub folder> --wait-pid <Hub pid>`, closes its window, and exits, so the installer can
replace files. The Hub does not wait for the helper and does not elevate. The installer starts the Hub
again when it finishes. The installer is started with `/S /RELAUNCH /PARENTPID=<helper pid> /D=<install dir>`.
`/RELAUNCH` tells the installer to start the new Hub. A stand-in must do the same only when the switch is present.

If the helper refuses before the installer starts (the path, receipt, downgrade, processes still running,
an elevated helper, and so on), it starts the Hub again with `--update-result <failure>`. The Hub then
shows a window titled "Update Not Installed". "Apps still running" and "elevated" have their own sentences.
`InstallerFailed` (the installer did not finish) says that the update did not install and that the current
version is still in place. Every other code gets a generic sentence that says the same thing. The failure name
goes to the log only. Each message names the current version, so the user can see what is still installed.

### Install from the Hub: failure modes (written before the E2E test)

The GUI path is covered by `Hub_UpdateAvailable_InstallRunsVerifiedInstaller` and
`Hub_UpdateAvailable_TamperedInstallerIsRefused` (`tests/Bwc.E2E/Hub/HubTests.cs`). Both start the E2E
Hub against the loopback fixture server, open Help > Check for Updates and press "Download and Install"
with real mouse clicks, and read the evidence below. The installer is the stand-in
`tests/Bwc.E2E.FakeInstaller`. It writes one record file, starts the Hub again from the `/D=` folder (the
installer does that per the update contract), and exits. The fixture signs the stand-in's real bytes.

| ID | Failure | What the user sees | Detection (check id) |
|----|---------|--------------------|----------------------|
| HI1 | The install press is dropped, or the Available window stays open | Nothing happens after Download and Install | `hub.install.available.closed`, `hub.install.hubClosed` (Hub still running after 60 s) |
| HI2 | The helper started is not the publish copy (wrong or stale `BwcUpdate.exe`) | The update does not run from this build | `hub.install.helperPath`: a `BwcUpdate.exe` from the publish folder is seen, and its pid is the pid the Hub logged |
| HI3 | The helper starts the installer while the Hub still runs (files replaced under a live Hub) | Locked files, half-installed tools | `hub.install.hubExitedFirst`: the Hub pid has exited when the record appears |
| HI4 | The installer command line is not `/S /RELAUNCH /PARENTPID=<helper pid> /D=<install dir>` (a switch missing or extra, `/D=` quoted or not last, the parent pid not a positive number) | Silent install with wrong options, or no relaunch | `hub.install.commandLine`: the record holds exactly four arguments in that order; `/PARENTPID=` is followed by a positive integer, and `/D=<publish folder>` is unquoted. `hub.install.parentPid`: the parent pid is the helper pid the Hub logged |
| HI4a | The stand-in starts the Hub without `/RELAUNCH` in its command line, or does not start it when `/RELAUNCH` is present | The Hub does not come back after an install, or comes back when it should not | `hub.install.relaunched`: a Hub starts from the publish folder when the record has `/RELAUNCH`; `hub.refuse.noRelaunch` for the refusal |
| HI5 | The bytes that run are not the signed bytes (staged file changed after verify, or a tampered download) | Code that was never signed runs | `hub.install.signedBytes`: the record's SHA-256 equals the signed SHA-256 |
| HI6 | A tampered installer is downloaded and the helper refuses, but the Hub shows nothing useful | The user sees no reason | `hub.refuse.message`: the message says the downloaded update did not match the signed release, in plain words |
| HI7 | The refused installer runs anyway | Unverified code runs | `hub.refuse.neverRan`: no record file exists, and no install process starts |
| HI8 | After a successful install the Hub is not started again | The user is left with no app | `hub.install.relaunched`: a new Hub from the publish folder shows its main window |
| HI9 | The Hub's window stays after a refused install or closes early on a refusal | Confusing state | `hub.refuse.hubStays`, and the message box is dismissed |
| HI10 | A staged installer that failed verification is kept in staging | Staged bytes stay around | `hub.refuse.staging`: no staging folder created by the test holds a receipt |
| HI11 | The "updating" toast is shown when `UpdateService.StartInstall` failed, or before it runs | The user is told the update is starting while the error dialog says it could not start | Code review: `UpdateNotice.ShowUpdating` is called only after the try/catch around `StartInstall` in `MainWindow.Updates.cs` (a failed start returns early). The log line `Update notification shown.` must not follow `Update install could not start.` |
| HI12 | The toast API throws (no Start menu shortcut carries the AppUserModelID in dev or E2E builds, or notifications are off) and the exception stops the install | The update does not run, or the Hub stays open after the press | `hub.install.hubClosed` and `hub.install.relaunched` still pass in E2E builds, where no shortcut exists. `UpdateNotice.ShowUpdating` catches every exception and logs a warning, and `Hub closing so the update can install.` still follows it. Code review of the catch |
| HI13 | The toast has a button or an activation handler, so a click reaches a Hub that is already exiting | A button that does nothing, or a Hub that is restarted by a stray click | Code review: the toast XML has no `action` or `actions` element and no `Activated` handler is attached. The Hub exits right after it shows the toast |

Not covered by these two tests (each is covered elsewhere or is a documented limit):

- A tool running from the install folder blocks the install before the download (`UpdateInstallBlocked`).
  It is a separate Hub check, not part of the handoff.
- An elevated helper. The E2E run is never elevated, and the helper refuses `RunningElevated`
  (`update-verifier.md` H and N).
- A staged installer from an earlier run that was signed by another key. `UpdateChecker.TryReuse` checks the
  signature again before reuse (`update-verifier.md` M). The tests use a fresh key pair per run.
- Installer signature failure by a key the helper does not trust. The update-verifier tests cover it.

Test-side failure modes, so a red run is not blamed on the product:

- The helper runs for well under a second. The test samples process lists every 10 ms, and it cross-checks the
  helper pid that the Hub logged. A miss is reported as `hub.install.helperPath`, not as a pass.
- Logs and the record file are read from the test's own data root, so an old run cannot satisfy a check.
- Staging folders are removed only when the test created them (the folder set is compared before and after).
- The record file is opened with `CreateNew`. A second stand-in run fails rather than overwrite the first.

The E2E test adds no product seam. The install folder is the publish folder, and it passes the install
folder rules in `InstallDirectory.Validate` (absolute, no trailing separator, no quote). The stand-in reads
`BWC_E2E_INSTALLER_RECORD`, which only a test sets, and it starts the Hub only when its command line has
`/RELAUNCH`. A ship build reads neither.

## Download time limit (0.4.1)

Written before the code of the 0.4.1 Hub piece (P16), per AGENTS.md. The helper's own limits for a download are the
manifest pair (2 minutes) and the installer (30 minutes). The Hub's limit must be longer than their sum, so the Hub
only kills a helper that has stopped responding.

| ID | Failure | What the user sees | Detection (check id) |
|----|---------|--------------------|----------------------|
| TL1 | The Hub limit is 32 minutes, the same as the helper's total, so a download that finishes at its limit is killed | A slow download fails with the timeout message | Code review: `UpdateService.DownloadTimeout` is 35 minutes, and its comment gives the arithmetic |

## Update settings

Help > Update Settings... stores the startup check flag (default on) and, when a beta manifest URL is
built in, the channel (`stable` or `beta`). An unknown channel value loads as `stable`. Cancel changes
nothing. A save failure is shown in the dialog and logged.

While `UpdateSources.BuildBetaManifestUrl` is empty, the dialog does not offer Beta (no channel group is
shown), and a saved `beta` channel is treated as `stable` when it is read. Saving the dialog writes `stable`.

When the startup check is on, the Hub starts a check after the window opens. See "Settings version and
startup check" below for what the user sees.

## Settings version and startup check (0.1.1)

`HubSettings.SettingsVersion` is 2 for settings written by 0.1.1. A settings file without it was written by
0.1.0, which always saved `CheckForUpdatesOnStartup: false` because that was the default and not a choice.
On load, a file below version 2 gets `CheckForUpdatesOnStartup = true` and `SettingsVersion = 2`, and the
file is saved once. A new install (no file) starts with the startup check on and version 2 in memory. A user
who later turns the check off keeps it off, because the migration runs only once per file.

The startup check is silent. It shows a dialog only when it finds an update, and then it shows the normal
Update Available window. "Up to date", "not configured", and every failure go to the log only, and the status
line is not changed. A check that was started by the menu is never silent.

A manual Help > Check for Updates that is clicked while the startup check is still running does not start a
second check. It shows the progress window and waits for the running check, then shows that check's result. The
startup check's result is shown once: the waiting manual check handles it, so there is never a second window.

| ID | Failure | What the user sees | Detection (check id) |
|----|---------|--------------------|----------------------|
| SS1 | A 0.1.0 settings file keeps the startup check off after the upgrade | Updates are never checked at startup | `hub.settings.migrate.on`: after launch the file has `CheckForUpdatesOnStartup` true and `SettingsVersion` 2 |
| SS2 | The migration runs on every launch and turns a later "off" back on | The user's choice is lost | `hub.settings.migrate.keepsOff`: a version 2 file with `false` is still `false` after launch |
| SS3 | A new install (no file) does not check at startup | Startup check silently absent | `hub.startup.default`: with no settings file the check runs (the log says it finished) |
| SS4 | The startup check shows a dialog for up to date, not configured, or a failure | A popup on every launch | `hub.startup.noDialog`: after the check finished (log), no Check for Updates or Update Check Failed window of the Hub exists |
| SS5 | A manual check during the startup check does nothing, or shows two results | The click seems ignored, or two windows | Not covered by E2E (timing). Code review only: `_pendingCheck` and `_waiterAttached` in `MainWindow.Updates.cs` |
| SS6 | A saved `beta` channel with no beta manifest fails the check | The check reports a channel error | `hub.settings.betaIsStable`: a file with `UpdateChannel` `beta` is saved as `stable` after OK |

## Update messages (0.1.1)

Every update message is text from `Strings/en-US/Resources.resw`. The helper's failure name (for example
`InstallerHashMismatch`) is written to the Hub log only. A dialog shows one plain sentence per known failure,
and an unknown failure shows a generic sentence. The download and the check have separate titles.

| ID | Failure | What the user sees | Detection (check id) |
|----|---------|--------------------|----------------------|
| MS1 | A failed download is reported as "Update Check Failed" | The user thinks the check failed | `hub.refuse.title`: the window title is "Update Download Failed", and the status is "Update download failed." |
| MS2 | The dialog shows the failure name (`InstallerHashMismatch`) | Technical text for the user | `hub.refuse.message`: the text has the plain sentence and not the failure name |
| MS3 | The progress window has no percentage (the percentage is only in the status line behind the modal) | No sign of progress | Not covered by E2E (the fixture has no slow installer). Code review: `UpdateProgressDialog.SetProgress` |
| MS4 | The expired-manifest message is unclear or names the code | Confusing message | Not covered by E2E. Code review: `UpdateManifestExpired` text in `Resources.resw` |
| MS5 | `--update-result InstallerFailed` shows nothing, or a code name, or says the install worked | The user does not know the update did not install | `hub.updateResult.installerFailed`: the dialog says the update did not install and names the current version, and it does not show `InstallerFailed` |
| MS6 | The Hub with `--update-result` opens without its main window | No way to see the message | `hub.updateResult.window`: the Hub main window and the message both show |
| MS7 | A cancel reads as an error | Cancel looks like a failure | `hub.update.cancel.status` (existing check) reads the cancel wording, not a failure |
| MS8 | `--update-result Unexpected` or a check/download failure with code `Unexpected` shows the generic sentence, or the code name | The user gets a vague message with no hint of an internal error | `hub.updateResult.unexpected`: the dialog says the update did not install because of an unexpected error, names the current version, and does not show `Unexpected` |

## Update dialog and result texts (0.1.2)

Written before the tests and the code of the Hub piece (I3), per AGENTS.md. The 0.1.2 install is per machine, so the
in-app update asks Windows for permission (a consent prompt) after the user presses Download and Install. The Hub says
so before the click, and it has a plain sentence for each new failure code of `update-elevation.md`.

| ID | Failure | What the user sees | Detection (check id) |
|----|---------|--------------------|----------------------|
| UD1 | The Update Available text does not warn about the Windows permission prompt | The prompt after Download and Install is a surprise, and a Cancel reads as a failure | `hub.update.available.permission`: the text says that Windows will ask for permission to install |
| UD2 | `--update-result ElevationDeclined` shows the generic "did not install" text, or the code name | The user thinks something broke after pressing Cancel on the prompt | `hub.updateResult.elevationDeclined`: the message says the update was canceled and that the installed tools were not changed, names the current version, and does not show `ElevationDeclined` |
| UD3 | `--update-result NotElevated` | A vague text | `hub.updateResult.notElevated`: says the update did not install because it did not get administrator rights, names the current version, no code name |
| UD4 | `--update-result RunningInOtherSession` | The user does not know why a closed Hub blocks the update | `hub.updateResult.otherSession`: says Better Windows Config is open in another Windows session, to close it there, names the current version, no code name |
| UD5 | `--update-result DeElevationFailed` (the helper could not start the Hub at the user's level; in practice the Hub is not started at all in that case, so this text is a safety net) | A vague text | `hub.updateResult.deElevation`: says the Hub could not be started again after the update and to open it from the Start menu, no code name |
| UD6 | A check or download that fails with one of the four codes shows the generic "could not be verified" sentence | A misleading reason | `FriendlyFailureKey` maps the four codes to their own `UpdateFail*` sentences. Code review of the switch and the resource keys (only the apply path produces these codes, so no check or download run reaches them) |
| UD7 | Any other unknown code | A blank or technical text | Unchanged: the generic sentence (`UpdateResultNotInstalled`, `UpdateFailGeneric`) |

## Release notes link (UPD-1)

The Update Available window opens the manifest's release notes link with the shell when the user presses the notes
button. Before the shell is called, `ManifestLocation.IsOpenableNotesUrl` (`src/Bwc.Update/Manifest/ManifestLocation.cs`,
compiled into the Hub) accepts only a plain absolute https URL with a host and no user information. The unit tests are
`ManifestLocationTests` in `tests/Bwc.Update.Tests`, and they never open a browser.

| ID | Failure | What the user sees | Detection (check id) |
|----|---------|--------------------|----------------------|
| UPD-1 | The manifest's notes link is `http`, `javascript:`, `file:`, relative, empty, has spaces or control characters, or carries user information, and the shell would open it | Nothing opens, or a local file or script runs from the Hub's notes button | `ManifestLocationTests.Notes_Url_*`: each refused text returns false. `UpdateDialogs.OpenNotes` then writes one WARN line ("Release notes link refused ...") and returns without calling `Process.Start` |

## Hub modal serialization and close lifecycle (A6, A8)

Every Hub owned dialog shares one reservation, including About, Update Settings, progress, confirmation,
message, update available, and `--update-result` windows. A background result waits until the current
dialog closes. A caller releases its reservation as soon as that dialog closes, before it starts a child
dialog such as download progress or a save-error message. This keeps the startup/manual-check handover
single-result behavior while preventing either dialog from re-enabling the owner under another dialog.

| ID | Failure case | Required result | Artifact-based E2E check |
|----|--------------|-----------------|--------------------------|
| HM1 | Startup update offer completes while About or Update Settings is open | The existing window remains the only Hub modal; the offer appears once after it closes | `Hub_StartupOfferWaitsForAboutAndSettings` (`hub.modal.*`) |
| HM2 | `--update-result` arrives while another Hub modal is reserved, or the startup offer is pending | The result waits in order, appears once, and the owner stays disabled until the last dialog closes | `Hub_UpdateResultWaitsForExistingModal` (`hub.modal.result.*`) |
| HM3 | Startup check completes while a manual check waits on it | Manual progress then one result appear; the startup result is not duplicated and the result can acquire its modal slot after progress closes | `Hub_StartupManualHandoverShowsOneResultAfterProgress` (`hub.modal.handover.*`) |
| HM4 | A dialog action starts another dialog (install progress followed by a download failure message) | The progress reservation is released before the child message is shown; each dialog completes without deadlock | `Hub_UpdateAvailable_TamperedInstallerIsRefused` (existing artifact-based E2E) |
| HC1 | Hub closes while a startup check is active | The active check and its helper are canceled, the token source lives until its waiter ends, and no late continuation touches closed controls | `Hub_CloseCancelsStartupCheck` (`hub.close.check.*`) |
| HC2 | Hub closes during download progress | Download cancellation stops helper work and suppresses late progress/result UI after close | `Hub_CloseCancelsDownloadWork` (`hub.close.download.*`) |
| HC3 | The accepted install handoff closes the Hub after starting the helper | Shutdown cleanup does not cancel the install helper that was already accepted | `Hub_UpdateAvailable_InstallRunsVerifiedInstaller` (`hub.install.*`) |

## Single instance race

The first Hub instance creates the named mutex and starts the pipe server. A second instance opens
the same mutex, sees that it is not the owner, sends `activate`, disposes its own gate, and exits
without creating a window. The mutex creation is atomic, so two simultaneous starts cannot both
become first.

`SendActivate` retries three times with a 200 ms pause, which covers the small window where the
first instance owns the mutex but has not created its pipe yet. If every attempt fails, the second
instance logs a warning and exits. It never shows a dialog and never creates a second window. If
the first instance exits during the handoff, the second instance still exits, and the next start
becomes first because the kernel objects are gone.

Before the handoff the second instance calls `AllowSetForegroundWindow(ASFW_ANY)`. Windows only lets the
first instance take the foreground for a process that holds that permission, and the second instance is
the process the user just started, so it grants it. A failed call is traced and the handoff still runs;
the first instance then shows its window without the foreground rights.

## Activation restore

The first instance receives `activate` on the thread pool and marshals the work through
`DispatcherQueue.TryEnqueue`. It calls `Activate` and restores the window when the presenter is
minimized. An unknown message is ignored. If the window reference is not assigned yet, the message
is dropped without crashing. If the window has already closed, the dispatcher queue no longer
accepts the work and nothing happens. `Window.Closed` calls `App.Shutdown`, which unsubscribes the
message handler and disposes the gate so a later start is a clean first instance.

## Duplicate launch

Every launch (button, Enter, or double click) starts a new child process. The Hub does not
serialize launches or keep a child handle, so two launches produce two processes. Whether the
second process becomes another window or activates an existing one is up to the tool. The status
line reflects the most recent launch.

## Settings corruption

Window bounds and update settings load from `AppPaths.SettingsFile("hub")` through the
source-generated `HubSettingsContext`. `SettingsStore` moves malformed JSON aside to a
`.bad-<timestamp>` file and returns default settings. An IO error is logged and the Hub opens with
default settings. Bounds are clamped to the current display work area, with a minimum size where
space allows, so a saved position from a removed monitor cannot put the window off screen. Saving
during close is best effort: a failure is logged and does not block the close, and a minimized
window does not overwrite the last normal bounds. The settings file lives under `BWC_DATA_ROOT`
when that variable is set.

## Crash handler

`Application.UnhandledException` reports through `CrashHandler` and deliberately leaves `Handled`
false, so a fatal error still terminates after the log entry. `AppDomain.UnhandledException` and
`TaskScheduler.UnobservedTaskException` remain installed for the process lifetime. The crash
handler is the only Hub code path that shows a MessageBox. The MessageBox is owned by the Hub
window while that window exists (`CrashHandler.SetOwnerWindow`), and is unowned otherwise. The Hub
clears the owner when its window closes. An unobserved task exception can arrive on the finalizer
thread, so it is logged only and never shows a dialog. `App.Shutdown` does not uninstall it,
because the process is already shutting down and a late failure should still be reported.

## Logging failure

Every `Log` call is non-throwing. If initialization failed, or the disk, permissions, or an
antivirus lock blocks a write, entries go to `Trace` instead. Startup, launch errors, settings
warnings, update results, and shutdown still run; only the file destination is lost. `Log.Shutdown`
runs after the window closes and is safe to call more than once.

## System theme change

The Hub pins `RequestedTheme` on its root so Fluent controls follow the palette override, and a pinned
element never changes its own `ActualTheme` when Windows switches theme. The Hub therefore keeps a
zero-size probe in the window root, outside the pinned `HubRoot`, with no pinned theme. The probe's
`ActualThemeChanged` calls `BwcTheme.RefreshSystem`. A refused WinRT settings subscription then costs
nothing: the probe still reports the change. A change with no palette difference does nothing.

Failure modes: the probe is inside `HubRoot` by mistake (then the handler never fires), or the window
root is pinned (same result). Code review only: E2E cannot switch the system theme without writing
per-user Personalize settings outside `HKCU\Software\BWC-E2E`.

## High contrast and DPI

The window uses 12 DIP Segoe UI text and the shared `Bwc.UI` Dense theme resources. The palette
comes from `BwcTheme`, so light, dark, and high contrast follow Windows, and the window's
`RequestedTheme` follows `BwcTheme.Changed`. The manifest declares PerMonitorV2 awareness, and
layout uses auto and star columns with wrapping text, so 200 percent scale and a narrow work area
keep the name, description, and status readable. Window bounds are clamped to the display work area
on restore.

## Stale process matching in E2E

The Hub test snapshots `BwcRegedit` process ids immediately before it presses Enter on the Registry
Editor row, and then only considers ids that did not exist before and whose start time is not older
than the test start. This prevents the test from closing a Registry Editor window that the user or
another test opened. If no matching process appears within 15 seconds, the test records a failed
check and closes nothing. A matched child is closed with `CloseMainWindow` first; a kill is only
used on that specific new pid and only after the graceful close times out. The Hub itself is closed
through its `AppSession`.

## E2E-only seams

These seams are compiled only in the E2E flavor (`BWC_E2E`). A ship build ignores the variables
and never reads them.

- `BWC_E2E_UPDATE_MANIFEST_URL` (Hub): replaces the configured manifest URL. The signature URL is
  the same URL with `.minisig` appended. The value must be an http or https URL on loopback.
- `BWC_E2E_UPDATE_TRUSTED_KEY` (BwcUpdate, E2E builds only): base64 of a minisign public key text.
  When set, the check trusts only this key instead of the placeholder list.
- `BWC_E2E_UPDATE_ALLOW_HTTP` (BwcUpdate, E2E builds only): when `1`, the check and the download accept
  http URLs. The apply command honors it too, so the E2E installer's `/RUNID=` and `/SHORTCUTS=` switches
  can be passed; the ship build never reads it.

The E2E test generates the key pair, the signed manifests, and the signed installer files in a
temporary folder at run time, serves them from a loopback listener in the test process, and
removes the folder afterwards. No private key is committed.

## Dialog text width

The Update Available and About dialogs put their paragraph in a wrapping `TextBlock`. With no maximum width the
paragraph is measured at its full length, so it stays on one line and the window grows to match (1827 px wide at 150%
scale before the fix). The paragraph is bounded at 420 DIP. The window stays between the 380 DIP minimum and the bound
plus padding and frame, and the paragraph grows in height instead.

| ID | Failure | What the user sees | Detection (check id) |
|----|---------|--------------------|----------------------|
| HW1 | The paragraph has no maximum width, so the window is wider than its text needs | A dialog wider than the screen, the text on one line | `hub.update.available.width`: the Update Available window is no wider than 420 DIP plus padding and frame, at the window's DPI |
| HW2 | The bound is set, but the paragraph is clipped or overlaps the controls below it instead of growing | Cut-off text, or text drawn over the notes link | `hub.update.available.wrap`: the paragraph is taller than its explicit lines at one notes-link height each (the notes link is one line of the same font), so a wrapped line adds height. `hub.update.available.fits`: the paragraph lies inside the window and ends above the notes link |
| HW3 | The About paragraph has no maximum width | A wide About window | `hub.about.width`: the About window is no wider than 420 DIP plus padding and frame, at the window's DPI |
| HW4 | A saved window height from a smaller Windows text size is restored at a larger one, so the list shows a clipped header and part of one row | Header text cut at the top, the second tool hidden | `ApplyDefaultSizeIfNone` grows a restored, not maximized window to the header plus every row; it never shrinks it or changes its width. Checked by hand at the real 150% setting (`artifacts/e2e/visual/text-scale-real/BetterWindowsConfig-150.png`); the E2E text-scale override starts the Hub without saved bounds |

## Verification

`Hub_UpdateResult_UnexpectedSaysNotInstalled` covers MS8 (`hub.updateResult.unexpected`), the same way as MS5.
`Hub_WindowBounds_RestoresMaximizedNormalRect` covers the maximized saved state (`hub.bounds.*`): a saved
normal rectangle plus `WindowMaximized` restores maximized, and closing it again keeps the normal rectangle.
Launch triggers, the 1223 quiet cancel, the crash owner, and the theme probe are code review only; they need an
interactive shell or a system theme change that the E2E harness cannot make.

`tests/Bwc.E2E/Hub/HubTests.cs` covers: the window title, the stable automation ids, the version
text (short form, no 40-character hash), the tool list with Registry Editor, Enter on the tool row
launching BwcRegedit and the child window title, the Launch button, the About text and its notices
button state, Alt+H opening Help, the "not configured" check result, the "update available" result
for a higher version, the "up to date" result for the same version, and cleanup of the child and
the Hub, and the update settings save. The test process is per-monitor DPI aware, and the Hub's
windows are found by enumerating the visible windows of the Hub's process, because the dialogs are
owned windows that the UIA desktop list can miss. A mouse click on a flyout item hovers the item first
and is repeated while the item is still showing, because a click that arrives with the first pointer
move was sometimes dropped. The interactive check's progress window has the same title as its result
message, so the result lookup waits for the window that holds the message text. The progress window is held
open by the fixture: the manifest response waits until the test has checked and captured the window, then it
is released (`UpdateFixtureServer.HoldManifest` and `ReleaseManifest`, bounded at 60 seconds). A window that
closes before its capture fails the contrast checks with "no client area" (`e2e-harness.md` section 27).
`Hub_UpdateAvailable_InstallRunsVerifiedInstaller` and `Hub_UpdateAvailable_TamperedInstallerIsRefused` cover the
install handoff from the Hub (section "Install from the Hub"): the mouse press, the helper from the publish folder,
the stand-in's record (the exact `/S /RELAUNCH /PARENTPID=<n> /D=` command line, the signed hash, the staging path, the Hub exit before the
run), the Hub started again, and the refusal of a tampered download.
The 0.1.1 checks are in `HubTests.cs` too: `Hub_SettingsMigration_LegacyStartupCheckTurnsOnOnce` (SS1),
`Hub_SettingsVersionTwo_StartupCheckOffStaysOff` (SS2), `Hub_StartupCheck_NoUpdateShowsNoDialog` (SS3, SS4),
and `Hub_UpdateResult_InstallerFailedSaysNotInstalled` (MS5, MS6). The settings test covers SS6 and the Beta
absence (BE). Every E2E launch writes its own settings file first (version 2, startup check off) through the
shared `Environment` helper, so no test reaches the feed through the startup check. Only the startup and
migration tests change that, and the startup test opts in with no file. A cancel shows "canceled" as soon as
Cancel is pressed; the helper stop that follows does not delay the status. The E2E stand-in installer starts the Hub only when the command line has `/RELAUNCH`.
Captures go to
`artifacts/e2e/visual/hub/`: each capture is the window's visible frame read from the screen, so the
whole window is in the image. The captures are the main window in light and dark, About in light and
dark, the progress dialog, and the update dialogs. Every dialog check also runs `DialogContrast` on the
client area (see the About section). `Hub_DarkTheme_DialogsAreReadable` covers About and the
not-configured message in the dark palette. The loopback update checks
run in light only. Release builds with `-p:Platform=ARM64` must have zero
warnings. Run the checks with:

| ID | Failure | Required result | Artifact-based E2E check |
|----|---------|-----------------|--------------------------|
| HV1 | A foreign popup briefly covers the Hub during the main-window capture, and the test sends an empty path to a pixel reader | Before capture, the test parks the pointer in the Hub's bottom status surface and waits for hover UI to settle. The existing capture ownership check still rejects foreign coverage and records its diagnostic. An empty path becomes a failed screenshot assertion and the pixel checks are skipped; no foreign window is hidden, closed, or ignored | `Hub_DarkTheme_MainWindowCapture` (`hub.main.dark.capture`, `hub.capture.notjudged`, `harness.foreign-foreground`) |
| HV2 | A DPI-virtualized `GetWindowRect` is mixed with physical screen pixels, so the saved crop starts outside the visible Hub | The capture thread establishes and verifies PerMonitorV2 before reading the window rectangle, checking ownership, and copying pixels. The Hub geometry case pairs UIA bounds with the physical Win32 rectangle and checks the saved PNG on a scaled monitor. An unverifiable coordinate context makes capture inconclusive and writes no image | `HarnessTests.ScreenshotHelperWritesAPng` (`harness.screenshot`, `harness.screenshot.dpi`) |


```
node scripts/dotnet-build.js --rid win-arm64 --flavor e2e
node scripts/test-e2e.js --rid win-arm64 --flavor e2e --filter Hub
```

## Third tool: Services (0.3.0)

Written before the Hub E2E and catalog changes, per AGENTS.md. The Hub still renders the one `ToolCatalog.Tools` list in order;
Services is the third row, uses the `BwcServices.exe` icon at run time, and launches that exe from the publish folder.

| ID | Failure | Required result | Artifact-based E2E check |
|----|---------|-----------------|--------------------------|
| HS1 | Services is missing from the Hub or appears in the wrong order | The Hub shows Registry Editor, Local Group Policy Editor, Services, then Local Security Policy. The Services row has its display name, description, and installed status; its icon is visible in light and dark captures | `Hub_ListsFourToolsInCatalogOrder` (`hub.rows.order`, `hub.rows.services.name`, `.description`, `.status`); light/dark capture (`hub.main.*.icon.services`) |
| HS2 | The Services row launches another tool or no process | Enter on the Services row starts a new `BwcServices` process from the publish directory and finds its Services window; the test closes only that child process | `Hub_LaunchesServicesFromItsRow` (`hub.services.toolRow`, `.enter.precondition`, `.process`, `.window`, `.title`, `.hubClosed`) |
| HS3 | Services is installed but shown as absent | The row reports `Installed` when `BwcServices.exe` is beside the Hub | `Hub_ListsFourToolsInCatalogOrder` (`hub.rows.services.status`) |
