# Registry Editor app services failure modes

Scope: the Registry Editor startup path in `src/Bwc.Regedit.App` (`App`, `MainWindow`), the
command line in `RegeditCommandLine`, and the services it wires up: `Log`, `CrashHandler`,
`SingleInstance`, window placement, View > Font, View > Theme, Help > About, `regedit file.reg`
import, and the Load Hive and Unload Hive enable rules. This document was written before the code.
Each entry says how the failure is detected and what the app does about it.

Settings are stored in `AppPaths.SettingsFile("regedit")`, which is `settings.json` under the BWC
data root (`BWC_DATA_ROOT` when set, otherwise `%LOCALAPPDATA%\BetterWindowsConfig\regedit`). The
application never writes classic regedit's `HKCU\Software\Microsoft\Windows\CurrentVersion\Applets\Regedit`
key.

## Startup and command line

### Console operations never open a window

`/s`, `/e`, and `/a` run in `RegeditCommandLine.TryRun` and return an exit code. The GUI services
below are not started on that path: no `CrashHandler`, no `SingleInstance`, no window. A console
operation with a bad switch returns exit code 2 and writes the usage text to standard error.

### Positional .reg path selects the GUI import path

A single positional argument that ends in `.reg` (case insensitive) is not a console operation. The
GUI path starts, and the window asks to import it (see the import section). A `.reg` path combined
with `/s`, `/e`, or `/a`, a switch without its file, or a second positional argument returns the
usage error with exit code 2. A `.reg` path that does not exist is reported by the import
confirmation path, not by a usage error.

### Positional path that is not a .reg file

Any positional argument is an import file, not only a path ending in `.reg`. Classic regedit offers
to import any file it is given, so a file with another extension opens the same confirmation as a
`.reg` file. The usage error (exit 2) is kept for a second positional path, a switch without its
file, and `/s`, `/e`, or `/a` combined with a positional path. A GUI launch writes nothing to
standard error, so a usage error there was invisible to the user.

Check: no automated check. The E2E launcher does not pass a file argument to the window; the command line
checks cover the exit codes of the console path.

### Whole-registry export on the command line

`/e file` and `/a file` without a key export every root classic regedit shows under Computer, in
tree order, through `RegistryExportScope.WholeRegistry`. The earlier build exported HKEY_CURRENT_USER
only. With a key, the export covers that key and its descendants, as before. A root or subkey that
cannot be read is skipped with its subtree, and the other roots are written.

Check: `RobustnessTests.Robustness_WholeRegistryExportWritesEveryRoot` runs `/e` with no key on the
e2e flavor, where HKCU maps to the run sandbox and the other roots are empty, and checks that the file
has `[HKEY_LOCAL_MACHINE` and `[HKEY_CURRENT_USER` headers.

### DisableRegistryTools policy

Classic regedit honors `HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\System\DisableRegistryTools`
and the same value under HKLM. The larger of the two values counts. A value of 1 or 2 means registry
editing is disabled: the window is not opened. The application shows the classic message (RT_STRING
40, `Registry editing has been disabled by your administrator.`) in a message box with the caption
`Registry Editor`, and exits with code 1. A value of 2 also refuses a silent import with `/s`: the
message goes to standard error and the exit code is 1, and no key is written. `/e` and `/a` are not
affected by the policy. The application only reads the policy and never writes it.

For E2E only, the `BWC_E2E_DISABLE_REGISTRY_TOOLS` environment variable (1 or 2) replaces the policy
value. The variable is read only in E2E builds, so the ship build never honors it. Tests never set
the real policy values.

Check: `RobustnessTests.Robustness_PolicyOverrideShowsRegistryEditingDisabled` launches the window with the
override set to 1 and checks the message box text, that no window is created, and the exit code 1.
`RobustnessTests.Robustness_PolicyLevelTwoRefusesSilentImport` runs `/s` with the override set to 2 and
checks the refusal text, exit code 1, and that nothing is written.

### Unhandled exception in a window handler

An exception thrown by a synchronous XAML handler reaches `Application.UnhandledException`. The
handler reports it through `CrashHandler.Report`, which logs it first and then shows the classic error
box that names the log file. The exception is not marked handled, so the process ends after the report,
as the Hub does (`Hub.UnhandledException` leaves `Handled` false). Earlier builds marked every exception
handled, which kept a window with possibly corrupt state running after a failure.

Check: no automated check. A forced XAML handler exception needs a test-only hook in the window, which
this change does not add. The log entry and the process exit are the evidence.

### Log initialization failure

`Log.Initialize("regedit")` never throws. If the data root cannot be created or the daily file
cannot be opened for append, the logger writes to `Trace` and every later entry goes there too.
The window still opens. The Registry Editor does not show an error for a logging failure.

### Crash reporting

`CrashHandler.Install("regedit", showDialog: true)` runs once in the GUI path, before the window is
created. An unhandled exception is logged with its stack, then shown in one message box that names
the log file. A second exception raised while the message box is open is skipped by the reentry
guard and written to `Trace` only. Console operations do not install the handler, so a failed
export still reports through its exit code and standard error.

## Single instance

### Second launch activates the running window

The first GUI launch creates `SingleInstance.Create("regedit")`, which owns the mutex
`Local\Bwc.regedit.<sid-hash>.<folder-hash>.<integrity>` and the pipe `Bwc.regedit.<sid-hash>.<folder-hash>.<integrity>`. A second
launch without `/m` sends one message and exits with code 0 without creating a window. The message is
`activate` when the command line names no file, or `import:<path>` when it names a `.reg` file. The
running instance restores the window when it is minimized, brings it to the front, and performs the
import when a path is given.

### Message delivery fails

`SendMessage` returns false when the pipe cannot be reached within three seconds, when the first
instance has exited between the mutex check and the connect, or when the message is over 64 KB. The
second launch then continues as a normal window. It never exits silently, so a launch always
produces either a window or an activation.

### Stale mutex after a crash

A crashed first instance abandons its mutex. Windows gives the mutex to the next caller, which then
becomes the first instance and owns the pipe. A stale pipe name is not an error.

### Message arrives before the window exists

The pipe listener starts before the window. A message that arrives while the window is still
loading is posted to the UI dispatcher and handled once the window is created. A message that
arrives after the window closed is dropped, because the process is exiting.

### Multiple instances on purpose

`/m` skips `SingleInstance` entirely: the process neither takes the mutex nor listens on the pipe,
and it always opens its own window. A later launch without `/m` can still become the first instance
while a `/m` process is running. This matches classic regedit, where `/m` allows several copies.

### Relative .reg path is resolved in the second launch

The second launch sends `import:<path>` with the path made absolute by `Path.GetFullPath` in the
second process. A relative name such as `rel.reg` therefore means the file in the folder the second
launch was started from. Earlier builds forwarded the raw argument, and the running instance resolved
it against its own folder, so a file the user named was reported as missing.

Check: `AppServices_SecondLaunchResolvesRelativeRegFileInItsOwnFolder` starts the first instance in the
publish folder, runs the second launch from a folder that holds `rel.reg`, and checks that the
confirmation shows the full path of that file. It answers No, so nothing is written.

### Forwarded .reg file waits for an open dialog or write

A second launch that names a .reg file while a modal dialog, a file dialog, or a registry write is open
is queued, not dropped. The queue runs one file at a time when the window is idle: no dialog is open and
no write is running. Each queued file gets its own confirmation, so a file is never imported without a
question. Earlier builds refused the command while a dialog or write was open and logged it, so the file
vanished without a message.

Check: `AppServices_ForwardedRegFileWaitsForOpenDialogInsteadOfBeingDropped` leaves the first confirmation
open, forwards a second file, answers No to the first, and checks that the second confirmation appears
with its full path. It answers No again.

### Activation grants foreground rights

Before it sends the message, the second process calls `AllowSetForegroundWindow(ASFW_ANY)`, as the Hub
does, so the running window may take the foreground. `SingleInstance` does not expose the first
instance's process id, so the grant is not limited to that pid. A failed call is logged, and the message
is still sent.

Check: `AppServices_SecondLaunchBringsFirstWindowToForeground` checks that the first window is the
foreground window after a plain second launch.

## Window placement

### No saved placement

When `settings.json` has no window fields, the window uses the 1000 by 700 DIP default scaled to the
monitor, as before. Only the first window placement with saved values replaces that default.

### Saved rectangle is off every display

Placement is fitted before the window is shown. The saved rectangle is compared with the work area of
the display it overlaps most (`DisplayArea.GetFromRect` with nearest fallback). The window is moved so
that the whole rectangle lies inside that work area, and a size larger than the work area is reduced
to it. A monitor that was unplugged therefore falls back to a fully visible window on a remaining
display.

### Invalid saved values

A width or height that is zero, negative, or above 32767 is ignored and the default size is used. A
missing `WindowX` or `WindowY` centers the window on the work area. Fields that do not parse are
handled by `SettingsStore`, which moves the damaged file aside as `settings.json.bad-<stamp>` and
starts from defaults.

### Maximized window

The restored rectangle is the last rectangle seen while the window was not maximized, from
`AppWindow.Changed`. A maximized window saves `WindowMaximized: true` and keeps the restored
rectangle, so restoring from the saved state returns to the normal size and then maximizes. A
minimized window never overwrites the saved rectangle.

### Closed maximized or minimized before a normal rectangle was tracked

The normal rectangle is seeded when tracking starts. A window that is already restored gives its current
rectangle. A window that is maximized or minimized gives its restore rectangle (`GetWindowPlacement`), or keeps
the loaded settings when that rectangle is not usable. Earlier builds had no seed: a window closed maximized
without a move or resize saved the maximized rectangle, and a window closed minimized saved its `-32000,-32000`
position with the minimized size. A restore then opened at that size.

Rule: the seed never takes the rectangle of a maximized or minimized window, and a minimized window never
overwrites the normal rectangle.

Check: `AppServicesTests.AppServices_MaximizedCloseWithoutMoveKeepsNormalSize` and
`AppServicesTests.AppServices_MinimizedCloseWithoutMoveKeepsNormalSize` close the editor in that state on a fresh
data root, restart it, restore it, and check that the normal size is the size measured before the change and that
the window is on the work area.

### DPI change between sessions

The saved rectangle is in physical pixels, the unit `AppWindow.MoveAndResize` uses. A window moved to
a monitor with a different scale keeps its physical size, which is the same behavior Windows applies
to a moved window. The DIP default is still scaled from the XamlRoot scale when nothing is saved.

## Splitter and columns

### Column widths

Column widths are saved under their column keys in `ListColumnWidths`. A saved width that is not finite
or not positive is ignored by `ViewCommands.ApplyColumnWidths`. A key that no longer matches a
column is ignored. The width the list enforces with its 40 DIP minimum still applies.

### Splitter position

The tree pane width is saved from `ClassicWindowShell.TreePaneWidth` when settings are captured, and it is set
there again at the next start. A saved value below 120 or above 600 is clamped by the shell's own limits.
Nothing saved means the 216 DIP default.

## View > Font

### Dialog cancel

The ChooseFont dialog returns false on Cancel and on Escape. Nothing changes, nothing is saved, and
the metrics keep their previous values.

### Chosen size

The chosen size in points is converted to DIPs (points times 96 divided by 72) and applied through
`DenseMetrics.ApplyFont`. The default 9 point face is 12 DIP, the oracle size. Sizes outside the
6 to 72 point range that ChooseFont enforces with `CF_LIMITSIZE` are not produced. A non-finite or
non-positive size is rejected by `DenseMetrics.ApplyFont` with `ArgumentOutOfRangeException`, which
the command reports as a command failure and logs.

### Saved size

`FontSize` is saved in DIPs. A saved value that is not finite or not positive is replaced by 12 on
load. The size applies at startup before the shell is created, so the first layout uses it.

### Face name

The face, the weight and the italic style are applied and saved with the size. The rules are in "View > Font: face,
style, and size (fix 1)" below.

## View > Theme

### Override values

The Theme submenu has three radio items, System, Light, and Dark (command ids 9101 to 9103 under
the 9100 Theme submenu, which are BWC additions outside the oracle ids). Each calls
`BwcTheme.SetOverride`. A saved value that is not one of the three names falls back to System.

### Radio state

The check mark follows the effective override. It is set when the menu is built and after each
selection. A change made by the system theme does not change the radio state, because the override
is independent of the system theme.

### Persistence

The override is saved when the window closes, with the other view state. A crash before close keeps
the previous value. The override applies before the shell is created, so the first paint uses it.

## Help > About

### Native About box

Help > About calls `ShellAboutW` with the product name, the version, and the copyright, and the icon
from the running executable. This is what classic regedit does, and the oracle has no RT_DIALOG for
it (inventory OQ-07). A `ShellAboutW` return of zero is logged as a warning and does not show an
error. Another modal open skips the call, as the other commands do.

### Version text

The version comes from the assembly's informational version (`0.1.0` or `0.1.0-beta.1`), the same
source the Hub uses. An assembly with no informational version shows the file version
`major.minor.build`. A build with neither shows `unknown`.

## regedit file.reg

### Confirmation

The confirmation uses RT_STRING 304 with `%1` replaced by the full file path, the caption from
RT_STRING 16 (Registry Editor), and Yes and No buttons. Yes is the default. Escape and No leave the
registry unchanged.

### Import result

After Yes, the file is imported through `RegFileImporter.ApplyFile` on a worker thread. A success
shows RT_STRING 228 with the path, caption Registry Editor. A parse, IO, or access failure shows the
existing file error text from `MessageCatalog.ForFileError`, and the engine detail is logged.

### Missing file

A path that does not exist shows RT_STRING 235 (`Cannot import %1: The file specified does not
exist.`) and does not ask for confirmation.

### Writes limited to the path given

The import writes only the keys the file names. The file itself is not modified. The E2E tests use
a file inside the run's artifact folder whose keys sit under the sandbox run root.

## Window close and settings save

### Settings save on each font or theme change

Every View > Font or View > Theme change wrote `settings.json` with a flush on the UI thread. A burst
of changes, such as a theme change followed by a font step, wrote the file once per change.

Rule: a change schedules one save 500 ms later on the UI thread. A later change in that window
restarts the delay, so a burst writes once. Closing the window writes at once, so the last change is
never lost.

Check: no automated check; the close save is the evidence in the settings file after a run.

### Close during a registry write

A recursive delete can run for seconds. Closing the window while it ran tore the window and its
remote connections down under the write.

Rule: a close request during a registry write is held. The window is not closed, the settings are not
saved yet, and the close runs when the write ends. The write is not cancelled.

Check: `RobustnessTests.Robustness_BusyGateDisablesWindowDuringRecursiveDelete` posts a close request during a
recursive delete and checks that the window closes after the delete finished.

## Favorites name

### Failure: a favorite name loses its trailing space

`FavoritesStore.Add` trimmed the name before the duplicate check and the write. Classic regedit keeps
the name as typed, so `Name ` and `Name` were one favorite, and the stored name was not the one typed.

Rule: `Add` writes the name as given. The name must not be empty and must be at most the value name
limit, with no NUL character. The duplicate check is case-insensitive on the name as given.

Check: no automated check. The favorites key is the classic applet store, which the E2E sandbox does not
redirect, so the test does not write it.

## Load Hive and Unload Hive

### Load Hive enable rule

Load Hive is enabled only when the tree selection is the root of HKEY_LOCAL_MACHINE or HKEY_USERS.
It is disabled at the Computer node, at HKEY_CURRENT_USER and its subkeys, at remote computer roots,
and at any other key. The oracle rule is in BEH-022.

### Load Hive target

The hive loads under the selected root. The name prompt validates a single component, and the
target is `HKEY_LOCAL_MACHINE\<name>` or `HKEY_USERS\<name>` accordingly. A name that already exists
is refused by the existing check, which runs against the same root.

### Unload Hive enable rule

Unload Hive is enabled only for a direct child of HKEY_LOCAL_MACHINE or HKEY_USERS that is not one
of the system hives that Windows loads at boot. The excluded keys are SAM, SECURITY, SOFTWARE,
SYSTEM, HARDWARE, COMPONENTS, and `.DEFAULT` under HKEY_USERS, plus the service profile keys
`S-1-5-18`, `S-1-5-19`, and `S-1-5-20`. Windows does not expose a documented check for a mounted
hive root, so this list is the rule used. Inventory OQ-21 stays open for the case where a user
profile hive is selected but is in use by the system.

### Unload of a user hive that fails

A user hive that passes the enable rule but still fails to unload, for example because a process
holds a handle to it, reports the existing unload error text, and the tree is refreshed from the
parent key. Nothing is retried.

### Elevation

Loading or unloading a hive needs `SeRestorePrivilege` and `SeBackupPrivilege`. The E2E tests do not
load hives: they check only the enable rules at the four selections, and they never write the
registry outside the sandbox. A non-elevated load fails with the existing privilege message.

Load Hive checks the privilege before it opens the file dialog or the name prompt. A process without
`SeRestorePrivilege` (a standard user, or an administrator's filtered medium-integrity token) gets the
`Cannot Load ...: Insufficient privileges.` message at once, and no file or name is asked for. The
check is `PrivilegeScope.IsAvailable`, which enables nothing. See hives.md section 9.

Check: `Hives_LoadHiveRefusesWithoutPrivilegeBeforeAskingForFile` (Hives E2E) selects HKLM, invokes Load
Hive, and checks that the message appears and no file dialog opens.

## Settings file

### Corrupt file

`SettingsStore` moves a file that does not parse to `settings.json.bad-<stamp>` and starts with the
defaults. The application logs a warning when the file cannot be read at all, and then uses the
defaults for this session.

### Classic LastKey migration

On the first run with no `settings.json`, the application reads classic regedit's `LastKey` value
from `HKCU\Software\Microsoft\Windows\CurrentVersion\Applets\Regedit` read only, and uses it as the
starting key. The read happens only when `BWC_DATA_ROOT` is not set, so isolated test runs never depend
on the developer's classic state. A missing value, a key that no longer resolves, or a read error
leaves Computer selected. The migration never writes classic's key, and it runs once because the
first save creates `settings.json`.


## View > Font: face, style, and size (fix 1)

- The ChooseFont dialog opens on the current face, weight, italic style, and size. All four are applied
  through `DenseMetrics.ApplyFont(size, face, weight, italic)`. The root view inherits face, weight, and
  italic, so rows and labels follow them.
- An empty or 32-character-or-longer face keeps the current face. Weight is clamped to 100 to 900.
- **Persisted.** `RegeditSettings` has `FontFaceName`, `FontWeight`, and `FontItalic` beside `FontSize`.
  `RegeditRootView` writes them after the Font dialog, `PersistenceController` restores them through
  `DenseMetrics.ApplyFont(size, face, weight, italic)` before the first layout, and `CaptureSettings` saves them.
- **E2E status.** `tests/Bwc.E2E/Theme/FontPersistenceTests.cs` `Font_FaceStyleAndSizePersistAcrossRestart`
  chooses Courier New, Bold Italic, 14 pt with the real ChooseFont dialog, closes, checks `settings.json`, starts
  again on the same data root, and checks that the Font dialog opens on the restored face, style, and size.

## Command line: whole-registry export (fix 4)

- `/e file` with no key streams to `.<file>.<guid>.tmp` in the target folder, then `File.Move(overwrite)`
  replaces the target. A failure leaves the old target untouched and the temp file is deleted in a `finally`.
- **E2E status.** `CommandLine_WholeRegistryExportReplacesTheTargetAtomically` runs a whole-registry `/e` with a
  10 minute wait (the sandbox export helper kills after 10 seconds), checks the file is a version 5 `.reg` and
  that no other file is left beside it. Then it holds the target open with `FileShare.None`, runs the export
  again, and checks the run fails, the old content is kept, and no temp file is left.

## Shared startup and window services (ToolAppStartup, ToolWindowPlacement, DebouncedAction, ForegroundGrant)

These rows cover the move of the startup wiring, the saved placement, the 500 ms settings save and the foreground
grant out of `Bwc.Regedit.App` into `Bwc.UI.Shell` and `Bwc.Core`. All five heads use `ToolWindowPlacement` through
`ToolWindow` (see the 0.4.2 section below). A failure is detected only by the check named in its row. "Not detected"
means no E2E check in the suite would fail for it today.

| Way the move could break | What the user would see | Detector |
| --- | --- | --- |
| Crash handler installed late, after a window path can fail | An exception before the handler is up shows no crash box and no crash report | Not detected. `CrashHandlerTests` in `tests/Bwc.Core.Tests` covers the handler itself, not its position in startup |
| AUMID set after the first window | The taskbar splits the pinned shortcut and the running window into two buttons | Not detected for the Registry Editor. The AUMID value is checked only for Local Group Policy Editor (`GpeditSmokeTests`, see gpedit-scaffold.md) |
| Placement applied after the window is shown | The window appears at the default place and then jumps | Not detected for the Registry Editor. `AppServicesTests.AppServices_OffScreenSavedPlacementIsFitted` checks the final rectangle only |
| DIP rescale of the default size lost | On a 200 percent display the default window is 1000 by 700 physical pixels | Not detected. No check opens a scaled display without a saved placement |
| Maximized state lost on restart | A window closed maximized opens restored | `AppServicesTests.AppServices_MaximizedCloseWithoutMoveKeepsNormalSize` for the Registry Editor. `HubTests.Hub_WindowBounds_RestoresMaximizedNormalRect` covers the Hub only |
| Normal size lost when closed maximized or minimized before a move | A window closed maximized or minimized opens at the maximized size or at a minimized size | `AppServicesTests.AppServices_MaximizedCloseWithoutMoveKeepsNormalSize` and `AppServicesTests.AppServices_MinimizedCloseWithoutMoveKeepsNormalSize` |
| Debounce lost, so the file is written on each move or change | More writes than one per burst; no user-visible symptom | Not detected. The save path has no timing check |
| Save skipped at close | Placement or font is not kept after a restart | `AppServicesTests.AppServices_PlacementSplitAndColumnsPersistAcrossRestart` and `FontPersistenceTests.Font_FaceStyleAndSizePersistAcrossRestart` |
| Foreground grant lost, so a second launch does not raise the window | The running window stays behind the dialog or Explorer | `RegFileForwardTests.AppServices_SecondLaunchBringsFirstWindowToForeground` and `AppServicesTests.AppServices_SecondLaunchActivatesFirstWindowAndMultipleSwitchOpensAnother` |
| Foreground grant lost in the Hub | The Hub does not come to the front on a second launch | `AppServices_SecondLaunchBringsTheHubToForeground` |
| Log text changed (startup line, `Warn` text, grant text, crash report name) | Log readers and support notes no longer match | Partly detected. `AppServicesTests.AppServices_StartupCreatesLogFile` checks the log file and the word "starting". Other texts are not checked |

## 0.4.2: one window helper for every application (ToolWindow, WindowActivation)

Scope: `src/Bwc.UI/Shell/ToolWindow.cs` and `src/Bwc.UI/Shell/WindowActivation.cs`. The five application heads each had
their own copy of the code that loads the settings, places the window, saves the settings, closes the window and brings it
to the front. The copies differ, and each difference below was a fault in some of the heads only. The helper holds the code
once. The rows were written before the code.

| Way it can fail | What the user would see | Rule | Detector |
| --- | --- | --- | --- |
| A view change is kept in memory and written only at a normal close (Services, Local Security Policy) | Column widths, sort order and panes are lost when the process ends in another way | `ScheduleSave` writes the file 500 ms after the last change. Close writes at once | `AppServices_ViewChangeIsSavedBeforeTheWindowCloses_*` (one test for each console application) drags the tree divider and reads the settings file while the window is still open |
| Windows signs out or restarts with the window open. `AppWindow.Closing` is not raised then | The last change and the window place are lost | The helper saves when the window gets `WM_ENDSESSION` with a true `wParam`. It never answers `WM_QUERYENDSESSION`, so it cannot stop a sign-out | `AppServices_SessionEndSavesTheWindowPlace_*` (one test for each application) moves the window, sends the message to that window only, and reads the file |
| `WM_ENDSESSION` with a false `wParam` (another application stopped the sign-out) is taken as the end | A write that is not needed. No loss | A false `wParam` does nothing | The same tests send a false `wParam` first and compare the file |
| The save throws something other than an IO error (a COM error from a window that is going away, a JSON error) | The close handler throws, and the crash box appears at close | Every exception of the save is caught and logged. A process that is out of memory still ends | Read in the code |
| Loading the settings fails | The application does not start, or it starts and then replaces the damaged file with defaults | The error is logged and the defaults are used. `SettingsStore` refuses the save after a failed load | `Robustness` and settings checks of the store |
| The window is closed minimized (Hub) | The place is not saved | `ToolWindowPlacement.Capture` gives the last normal rectangle | `AppServices_MinimizedCloseSavesTheWindowPlace_Hub` |
| A saved size is smaller than the smallest size the head supports (Hub: 420 pixels wide) | The window opens too small to use | `ApplySaved` takes a smallest size and raises the saved size to it before the rectangle is fitted into the work area | `HubTests` window bounds checks |
| Close from the File menu calls `Window.Close` | `AppWindow.Closing` does not run, and nothing is saved | `RequestClose` posts `WM_CLOSE`, as the close button does | `AppServices_PlacementSplitAndColumnsPersistAcrossRestart` |
| A write is running when the window is asked to close (Registry Editor) | The window goes away under the write | `HoldClose` is asked first. A held close runs when the head calls `ReleaseHeldClose` | `Robustness_BusyGateDisablesWindowDuringRecursiveDelete` |
| The crash box has no owner window (four heads) | The box can open behind the window | The helper names the window as the owner of the crash box | Read in the code |
| The timer or a hook lives longer than the window | A save of a closed window, or a callback into freed memory | `Dispose` stops the timer, removes the window hook and the caption, and can be called twice | Every close of a test session; a fault ends the process with an error |

### A second launch does not bring the window to the front

Failure mode: the Hub answered a second launch with `Window.Activate` only. Activate raises the window inside its own
process, but Windows does not give the foreground to a process that is not in front, so the Hub stayed behind other
windows (measured in 0.4.2). The Registry Editor had the full order.

Rule: `WindowActivation.BringToFront` restores a minimized window, activates it, and calls `SetForegroundWindow`. The second
launch gives the right to do that with `ForegroundGrant` before it sends its message. A refused foreground request
returns false and is logged, because Windows then flashes the taskbar button.

Detector: `AppServices_SecondLaunchBringsFirstWindowToForeground` for the Registry Editor, and
`AppServices_SecondLaunchBringsTheHubToForeground` for the Hub, behind another window and minimized.

### A maximized window moves by the size of the taskbar at each start

Failure mode: `GetWindowPlacement` gives the restore rectangle in workspace coordinates, which start at the corner of the
work area. `AppWindow` uses screen coordinates. With the taskbar at the top or the left, the saved rectangle was too high or
too far left by the size of the taskbar, and it moved again at each start that opened maximized.

Rule: the offset of the work area from the monitor rectangle is added to the restore rectangle. The offset is zero when the
taskbar is at the bottom or the right. A window with the tool window style has screen coordinates already, and no head has
such a window.

Detector: manual, because the test PC has its taskbar at the bottom. Set the taskbar to the top (Windows 10), close a tool
maximized, start and close it twice, then restore the window. Its top edge must be where it was.
