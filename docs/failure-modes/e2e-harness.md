# E2E harness failure modes

The E2E harness launches the Hub and the Registry Editor from a publish folder, drives them
with UI Automation, writes sandbox state under `HKCU\Software\BWC-E2E\<runId>`, and writes
`artifacts/e2e/result-<rid>-<flavor>.json`. `scripts/test-e2e.js` is the entry point. This document lists the
ways the harness can fail, how the failure is detected, and what the harness does about it.

## 1. Mutex abandoned or deadlocked

`Local\BwcGuiTestLock` serializes GUI tests across test assemblies. The gate is acquired once in
assembly initialize on a dedicated thread and released from that same thread in assembly
cleanup, because Windows mutex ownership is thread affine.

- An abandoned mutex means a previous holder exited without releasing it. `AbandonedMutexException`
  is treated as acquisition, and the run continues.
- A live holder that never releases causes a 15 minute wait, then a failed `gate.acquire` check
  and a hard assembly initialization failure. The result artifact still records the failure if
  assembly cleanup runs.
- Releasing from the wrong thread would throw `ApplicationException`. The dedicated gate thread
  prevents that.
- Disposing the mutex while it is still owned leaves the next waiter with an abandoned mutex.
  Cleanup always signals the gate thread and joins it before disposing.

## 2. Another GUI test running

The mutex is the only coordination mechanism. A second test assembly waits up to 15 minutes. It
does not poll for windows, click anything, or kill processes while it waits. If the wait times
out, the second assembly fails with an explicit gate timeout instead of interacting with the
first assembly's windows. Tests inside one assembly are marked `DoNotParallelize` so they cannot
race each other even before the gate is acquired.

## 3. UAC prompt from a highestAvailable executable

`BwcRegedit.exe` is marked `highestAvailable`. Launching it directly on an administrator account
raises a UAC prompt, which blocks the test and can change the desktop. Every process launch sets
`__COMPAT_LAYER=RunAsInvoker` and uses `UseShellExecute=false`. The compatibility layer keeps the
process at the current integrity level and the harness never asks for elevation. If a prompt
still appears, the window poll times out and the test fails without clicking the prompt.

## 4. Wrong architecture or publish folder

`BWC_RID` selects `win-x64` or `win-arm64`, and `BWC_PUBLISH_DIR` selects the folder. The test
host and the app are separate. `scripts/test-e2e.js` builds and runs the test project for the host
architecture (`process.arch`), and `--rid` only picks the app and its publish folder. The rule is
that the app rid must be runnable on this machine: `win-x64` runs on x64 and ARM64 Windows (ARM64
runs it under emulation), and `win-arm64` runs only on ARM64 Windows. `E2EConfig` checks this with
`RuntimeInformation.OSArchitecture`, not the process architecture, so an x64 test host on an ARM64
machine still accepts `win-x64`. An unrunnable rid fails assembly initialization, before any test
runs and before the artifact is opened, so no artifact is written and `scripts/test-e2e.js` reports
the missing artifact with the test output tail. If the folder belongs to another rid, the executables
are missing or cannot start. `E2EConfig` validates the rid
and flavor, resolves relative publish paths against the repository root, and `EnsureExecutablesExist`
fails with the exact publish command to run. The executable check is recorded as a failed check, so `result-<rid>-<flavor>.json` is written
with `pass: false` instead of the assembly crashing before the artifact exists.

## 5. Stale publish folder missing .pri files

A partially copied publish folder can contain the executables but omit `BetterWindowsConfig.pri`,
`BwcRegedit.pri`, or the WinUI runtime files. The process may start and then show no window, show
an empty window, or exit with a WinUI activation error. The harness treats a missing main window
within 30 seconds as a failure and includes the process exit code when the process has already
exited. Republishing with `node scripts/dotnet-build.js --rid <rid> --flavor <flavor>` is the
remedy. The harness does not copy files into the publish folder.

## 6. Window not foreground so keys go elsewhere

Synthetic keyboard input goes to the foreground window, not to a chosen HWND. Every keystroke batch
and every click aimed at the app or one of its dialogs goes through `ForegroundGuard.Ensure`
(`Harness/ForegroundGuard.cs`). The guard reads the foreground window first and decides from its
owner process, never from a forced topmost flag:

- The foreground is the target: nothing is sent and nothing is recorded.
- The foreground is a child control of the target (its root window, `GA_ROOT`, is the target). A
  system dialog such as Advanced Security Settings can report one of its own check boxes as the
  foreground. Input still goes to the target, so this counts as the target.
- The foreground belongs to the app under test (any window of its process, including its own popups
  and dialogs) but is not the target: no re-assert. This is a product focus bug, so the guard records
  a failed check and the caller does not retry. Keys are not sent to the wrong window.
- The foreground belongs to another process (a chat app, for example): the guard records the note
  `harness.foreign-foreground` with the foreign process name, re-asserts the target through the
  attached-thread path in `Win32.ForceForeground`, and waits up to the timeout. If the target still
  is not foreground, the guard records a failed check. A foreign foreground never fails a product
  check by itself.
- The foreground is the desktop or no window (zero handle): treated as foreign, with the name `none`.

`AppSession.SendKeys` uses the guard for `gui.foreground.<exe>`. The guard also counts foreign
foreground events, so retry helpers can tell a foreign event from a product failure (section 21).

The harness never raises the app's windows above other applications. There is no topmost flag and no
watchdog thread, so a dialog that opens behind the main window, or behind another app, stays where
the product put it and the z-order checks (section 20) see it.

## 7. UIA stale elements after a modal

UI Automation element references can become stale after a window closes, a modal opens, or the
app rebuilds its visual tree. `AppSession.Find` rebuilds the window element from `MainHwnd` on
every call and only then looks up the automation id. `WaitForElement` retries with a deadline and
reports the last UIA error when it times out. Calls do not reuse a cached descendant element.

## 8. Killing the wrong process

`AppSession` only holds the `Process` object returned by its own `Process.Start`. Close first
calls `CloseMainWindow` and waits 10 seconds. Only if that fails does it call
`Kill(entireProcessTree: true)` on that same process. The harness never enumerates processes by
name and never kills a process it did not start, so an older Hub or Registry Editor window
belonging to the developer is left alone. A kill in this place is a failed check (section 64).

## 9. Sandbox escaping HKCU

All test registry writes must stay under `HKCU\Software\BWC-E2E\<runId>`. `SandboxRegistry`
rejects rooted paths, drive letters, colon characters, empty segments, `.` segments, and `..`
segments before opening a key. Production settings are never touched. If an operation still
throws, the test records a failed check and assembly cleanup removes only the run subtree.

## 10. Stale sweep deleting a live run

`SweepStale` enumerates only direct children of `HKCU\Software\BWC-E2E` whose names match
`^\d{8}T\d{6}Z-[0-9a-f]{8}$`. It skips the current run id, skips every non matching name, and
deletes only matching keys whose last write time is at least 24 hours old. A live run that is
older than 24 hours is not protected by the age rule, so long running sessions must refresh the
run key or avoid running longer than the sweep threshold. The sweep never recurses into
`HKCU\Software` and never touches keys outside the harness parent.

The first test of this rule could not fail: it put its key below the run key, where the sweep never looks. The key was
also new, so its age kept it. What the test must show, each on direct children of the parent that is swept:

- A key that is old enough and has a run id name is removed. Without this case a sweep that removes nothing passes.
- A key that is old enough and has another name stays, also when the name only starts or ends like a run id.
- A key with the current run id stays at any age. A key with a run id name that is younger than the age stays.
- The test must not sweep the real parent with a zero age. That would delete the sandbox of an engine test or of another
  worktree that runs at the same time. `SweepStale` takes the parent path, and the test gives a parent inside its own run key.

## 11. Cleanup failure leaving keys

Assembly cleanup calls `SandboxRegistry.Cleanup`, which deletes only the current run subtree and
ignores a missing key. If deletion fails (for example because a handle is still open), the
failure is recorded as `sandbox.cleanup` and the artifact is still written. A failed cleanup is
visible in `result-<rid>-<flavor>.json` and the run is not considered clean. The next run's stale sweep can
remove an old matching key after 24 hours. A harness self-test verifies the create, read, delete
round trip.

## 12. Result artifact missing or partial when the test host crashes

The artifact is written in assembly cleanup, after all tests, and is not streamed incrementally.
If the test host is killed or crashes hard, no artifact or a partial artifact remains.
`scripts/test-e2e.js` deletes the previous `result-<rid>-<flavor>.json` before starting the test host, then
requires both a zero test process exit code and a parseable artifact with `pass: true`. A missing
or malformed artifact prints the tail of the test output and exits 1. This prevents an old
successful artifact from masking a crashed run.

## 13. Screenshot failure

Failed checks capture only a live window verified to belong to the current `AppSession`. A missing,
disposed, closed, or mismatched session means no screen sampling and no PNG; the check note says
that the screenshot was unavailable and why. If the screenshot folder cannot be written, that
error is appended beside the original failure. Screenshot handling never replaces the original
failure message, and the test still fails for the original reason.

| Failure | Guard |
| --- | --- |
| A test fails after its `AppSession` has been disposed, and an automatic screenshot would otherwise capture the unrelated foreground desktop | Automatic failure capture requires a current session and a live main HWND whose process id matches that session. A foreground window is selected only when it belongs to that process and is the main window or owned by it; otherwise the verified main window is used. With no verified target, the harness neither samples the screen nor creates a PNG and appends an unavailable reason beside the original failure. The harness E2E requests an explicit screenshot without a session and verifies refusal with no file, while the existing owned-window test verifies the positive path. |
| An HWND closes or is reused between session creation and failure recording | The capture path rechecks `IsWindow` and the owning process id immediately before selecting the target. A stale or foreign HWND is refused before the screenshot directory or PNG path is created. |

Captures come from `WindowCapture` (`Harness/WindowCapture.cs`). `PrintWindow` was tried first and
does not paint WinUI 3 content reliably on this host (it returned false for the main window, and
the pixel reads came back black), so it is not used. A capture is a screen copy of the window
rectangle, and it is taken only after the area is verified:

- A grid of points inside the area is sampled with `WindowFromPoint`. Every point must belong to the
  app process, so the app's popups, flyouts and dialogs count as the app.
- A point covered by another process records the note `harness.foreign-foreground`, re-asserts the
  app window once with `ForegroundGuard.ReassertForCapture`, and checks again. The verification is
  repeated after the copy, because a window can move during it.
- If the area is still covered, the capture is not judged. It throws `WindowCapture.NotJudgedException`,
  which derives from MSTest's `AssertInconclusiveException`. A pixel check is never run on an
  unverified capture, and a covered area is never recorded as a pass or a failure.
- Artifact-only captures call `WindowCapture.SaveArtifact`. A capture that is not judged is a note,
  and the test goes on.

A capture never raises, topmosts or activates a window except for that single re-assert.

### DPI-virtualized screen coordinates

`GetWindowRect`, `WindowFromPoint`, and `CopyFromScreen` must use the same physical-pixel coordinate basis. If
PerMonitorV2 is prepared only in a class initializer, a test or cleanup can run on another thread: the rectangle and
ownership probes can then be virtualized while the screen copy uses physical pixels. A displaced crop is not evidence
that the app window was captured, even when the sampled points happen to land inside it.

- Intended: every test thread prepares PerMonitorV2, and each capture re-establishes and verifies it before measuring
  `GetWindowRect`, probing ownership, or copying screen pixels. If the context cannot be verified, capture is not
  judged and no PNG is written.
- `HarnessTests.ScreenshotHelperWritesAPng` launches the published Hub, pairs its Services row's UIA bounds with a
  PerMonitorV2 `GetWindowRect`, then deliberately switches to an unaware thread context before capture. It checks that
  the capture used the physical rectangle and that the saved image's dimensions and mapped UIA row agree with it. Run
  this case on a scaled monitor for the regression check. A mismatched or unverified area fails closed.

Writing a screenshot is not a pass or fail claim about the product. Every "screenshot written"
check is a `Note` that names the path, and the PNG stays as an artifact under
`artifacts/e2e/visual` or `artifacts/e2e/screenshots`. `HarnessTests` still checks the capture helper
against a live window and deletes the PNG, as a harness self-test that is also recorded as a note.

## 14. dotnet missing

`scripts/test-e2e.js` looks for `dotnet` on `PATH` and falls back to
`C:\Program Files\dotnet\dotnet.exe`. If neither exists, it prints an actionable message and
exits nonzero before writing any artifact. A test host that cannot start never produces
`result-<rid>-<flavor>.json`, so the script reports the missing artifact and the output tail.

## 15. Filter matching zero tests

A filter that matches no tests can make the test host exit successfully without running assembly
initialize. The harness treats this as a failure: `result-<rid>-<flavor>.json` is missing or has zero checks,
and `E2EResults` marks `pass` false whenever no checks were recorded. `scripts/test-e2e.js`
exits 0 only when the test process succeeded and the artifact says `pass: true`, so a filter
matching zero tests exits nonzero.

## 16. Parallel test assemblies racing

Two assemblies can start at the same time, each with its own run id. The named mutex serializes
GUI work, and the run id isolates the registry sandboxes. The stale sweep skips the current run
id and only deletes old matching keys, so one assembly cannot delete the other's live sandbox.
Artifacts are written to the same path by design, which means the last assembly to finish wins.
Run one E2E assembly at a time in CI if both artifact and registry history matter.

## 17. A passing check that proves nothing

A check is a pass or fail claim about an observed product or environment state. It is recorded
with `E2EResults.Record(id, pass, notes)`. Three things are not checks, and the harness keeps
them out of the pass count:

- `E2EResults.Note(id, text)` records information only: a value that was read for the record,
  a manual step that was not run, a bookkeeping step that succeeded (keys sent, the executable
  found, the session launched), or an informational measurement. A note never affects `pass`.
  A bookkeeping step that fails still records a failed check, so the run fails.
- `E2EResults.KnownGap(id, workPackage, expectedOracleBehavior, observed)` records a difference
  from classic Registry Editor that the parity plan already tracks. `workPackage` must be a name in
  `E2EResults.KnownGapWorkPackages`. Only `RF1` is left, and any other value throws. A known gap never counts as
  a pass and never fails the run. It names the oracle behavior and the value observed, so the
  artifact shows the difference instead of hiding it behind a pass.
- `E2EResults.RecordOrKnownGap(id, matchesOracle, ...)` records a pass when the observed value
  matches the oracle and a known gap when it does not. Use it for a difference the plan already
  owns. When the product is fixed, the same check turns into a pass without a code change.

A literal `true` is never a check. A check whose pass value is fixed by earlier code, such as
a record after an early return, is rewritten so the value is computed at the record point, or it
becomes a note. The artifact keeps the schema 1 `checks` array shape `{id, pass, notes}` for
`scripts/test-all.js`, and adds `notes` (`{id, text}`) and `knownGaps`
(`{id, workPackage, expectedOracleBehavior, observed}`).

## 18. Density checks drift with the window DPI

Menu, tree, list, address bar, and splitter geometry is compared with
`docs/parity/oracle/regedit-metrics.json`. `OracleMetrics` reads that file. Its pixel values are
device pixels at `dpi.window` (192, which is 200 percent), so a value converts to device pixels at
window DPI `d` as `value * d / 192`. The tolerance is one DIP in device pixels, rounded and never
below one pixel: 2 px at 200 percent and 1 px at 100 percent. The header label height has no oracle
measurement, so its 12 DIP minimum is kept and scaled. The development machine runs at 200
percent, so only that scale was run. The 100 percent expectations follow from the same formula
but were not exercised here.

## 19. Save and export writing outside artifacts

Every file the suite writes goes under `artifacts/e2e`. Three guards cover the failure seen with
a stray `<run-id>.reg` file in Documents:

- The Save dialog only accepts after the file name box reads back the full path. The keyboard
  fallback is checked the same way. A dialog accepted with its default name would save to the
  dialog's default folder, which is Documents. Accepting with an unverified name is what produced
  the stray file.
- After an export the test waits up to 10 seconds until the file exists and keeps the same size
  across two reads 250 ms apart. The application writes the file on a background task.
- `files.outside-artifacts` fails the run when a `.reg` file in Documents, Desktop, the repository
  root, or the publish folder was created or changed during the run. It does not count older files.

Clipboard checks clear the clipboard before each copy, poll until the expected text appears, and
compare the full hex text. A mismatch is a failed check with the observed clipboard prefix and
length (section 56). An unreadable clipboard is a failed check too, because that is an environment problem.

## 20. Dialogs that open behind their owner or another app

The harness used to force every window of the app topmost on a watchdog thread, so a dialog that
opened behind the main window or behind another app was lifted before any check saw it. That hid
z-order and activation bugs. The watchdog, the topmost flags, and the forced activation before
captures are gone. Each owned window that the harness waits for now gets two real checks, made
without any harness help, when it appears (`WaitForOwnedWindow`, `WaitForOwnedWindowText`, and
`DismissMessage` in `AppServicesSupport`):

- `dialog.zorder.<title>`: the window is above its owner in the z order. The check walks
  `GW_HWNDPREV` upward from the owner and expects the dialog in that chain.
- `dialog.foreground.<title>`: within 1.5 seconds the dialog is the foreground window. If the
  foreground belongs to the app but is another window, the check fails and names that window. If
  the foreground belongs to another process, the check is not judged: the note
  `harness.foreign-foreground` records the foreign process name, and the z-order check still decides
  the product question.

A check is never made true by a re-assert. The attached-thread path is used only for input.

## 21. Retries are counted and bounded

`AppServicesSupport.ClickButton` and `AppServicesSupport.DismissMessage` are the helpers that retry
a product input. The rules are:

- The first attempt that fails while the foreground belonged to the app is a failed check
  (`gui.foreground.*` or `dialog.foreground.*`). It is not retried, because a retry would hide the
  focus bug.
- A retry happens only after a foreign-foreground event (`ForegroundGuard.ForeignEvents` changed
  during the attempt). The retry count is bounded at three attempts.
- Any helper that retries records the attempt count in a `Note` with the helper name and the target
  button or message.
- `ClickButton` throws when the dialog is still open after the bounded attempts, so the caller fails
  with the button name. It no longer returns silently.

## 22. Harness state and screenshots are notes

A check that reads only the harness state is information, not a product claim, so it is a note:
for example `appsvc.font.window.ready` (the harness's own foreground read), `find.keys.foreground`,
and `icons.capture.foreground`. The product claims that used to hide in those checks are real
checks now: the font dialog closing re-enables the main window (`appsvc.font.window.enabled`), and
the main window regains focus after it (`appsvc.font.focus.returns`, which is a note when the foreign
process holds the foreground). Every "screenshot written" check is a note with the path, and the PNG
is the artifact.

## 23. Inline editor geometry comes from the screen

The rename box geometry used to be read from the `HelpText` the app wrote about itself. It is now
measured from UI Automation and screen pixels:

- The box bounds are `BoundingRectangle` of the UI Automation element. The box must have a
  positive size and lie inside the window rectangle.
- The row that holds the box is found from the UI Automation tree (the tree item or list item
  that contains the box's vertical center). The box must start inside that row.
- The window is captured as a verified screen copy (section 13), and the box interior is scanned for text ink. The
  text must be visible inside the box and must not be clipped by its right edge.

A rename box whose bounds or ink are missing fails the check. `HelpText` is no longer read.

## 24. Edit > Find through the menu

The menu command id 662 (Edit > Find) is exercised with real keyboard input in
`Find_EditMenuFindRunsFromTheKeyboard`. Alt+E opens the Edit menu, `find.menu.item` checks that the
`MenuCommand_662` item is in it, the F mnemonic opens Find (`find.menu.mnemonic`), and the seeded
sandbox value is searched and its row selected (`find.menu.hit`). The check fails when the menu item
is missing or the Find dialog does not open from the mnemonic, so a menu that loses the command or
its mnemonic cannot pass. Only UI Automation reads are used for the checks; the keys are real input.

## 25. Non-finite measurements are failed checks, never JSON

A row or edge measurement that finds no edge is NaN, and a division by a zero extent is infinity.
JSON cannot carry either, and `System.Text.Json` throws on them, which used to abort the whole icon
test after its checks had run. `IconTests.WriteSummary` now records `icons.measure.finite` as a failed
check that names every non-finite measurement, and it writes only the finite values.

## 26. Pixels read before the paint settles

A WinUI 3 window is black on its first frames, then shows its background, then its text. A screen
copy taken as soon as a window, menu, or dialog appears reads that paint in progress. The failures
this caused were a dialog background read as `#000000` (expected `#2B2B2B`), icon ink of zero,
a tree or list selection color of `#000000`, a popup separator that was not found, and an artifact
PNG that was entirely black. The product was correct each time; the sample was early.

- Every capture that is judged or saved goes through `WindowCapture.CaptureArea`. It copies the
  verified area again every 200 ms until five consecutive copies, a quiet period of about 1 second, are
  identical and the area is not unpainted. Only then is the bitmap returned. A capture is never
  judged from a copy that is still changing.
- A copy is unpainted when more than 40 percent of its pixels are pure `#000000` (R, G and B all
  zero). No BWC palette (light, dark, high contrast) uses a pure black background, so a black
  majority means WinUI has not painted yet. Identical black frames never settle.
- The wait is bounded at 10 seconds. When the bound passes while the last copy is still unpainted or
  still changing, the capture is not judged: the note `harness.capture.unsettled` records the area
  and the reason, and `NotJudgedException` is thrown, so the test is inconclusive. No pixel check is
  ever made on a copy that has not settled. A partly painted dialog (chrome drawn, labels missing)
  is a changing copy, so it is never judged.
- A legitimately uniform area that is not black (for example a one pixel background sample) settles
  as soon as five copies match. It does not wait for the bound.
- A window that is not painted because another app holds the foreground is not judged in this
  mode, and the harness does not raise or activate the window to change that.
- Every copy is verified by the foreign-window rule of section 13 after it is taken. A foreign
  window that covers the area during the wait still throws `NotJudgedException`. The settle wait
  adds no topmost flag, watchdog, or extra activation.
- Animated content, such as a classic menu fading in, uses the same rule. A popup is scanned only
  after its frames have been identical for the quiet period, so the separate fade wait in the menu tests is gone.
- A capture that is not judged left no picture, so a blank window could not be told from a slow one.
  The last copy is now saved under `artifacts/e2e/unsettled/<runId>/`, and the note names the file.
- A pixel check that fails after an unsettled note is still a real check. Open the PNG from the
  same capture (`artifacts/e2e/visual` or `artifacts/e2e/screenshots`), which is taken through the
  same rule, to see what the product showed. Setting `BWC_E2E_DUMP_JUDGED=1` also writes the last
  judged copy of each area to `artifacts/e2e/judged/`, which is the exact bitmap a check read. `scripts/test-e2e.js`
  drops inherited `BWC_E2E_*` names (section 36), so this setting works only with a direct `dotnet test` of
  `tests/Bwc.E2E`, with `BWC_PUBLISH_DIR` and `BWC_RID` set by hand.

## 27. A window that closes before its capture

A dialog that is finished by a fixture (a manifest the Hub waits for) can close while the test is still
reaching it. The test then holds the handle of a destroyed window, `GetClientRect` fails, and the contrast
check records "The dialog has no client area to capture." The product did its job; the test was late.
The failures this caused in `Hub_CheckForUpdates_LocalManifest_UpToDateAvailableAndCancel` were the progress
window's background and text contrast, while the screenshot showed the next window (Update Available).

- A timed delay (2 seconds) is not enough: the progress window is found, raised, and settled (about 1 second
  of settle wait) before its capture, and on a slow VM the delay ends first. Timing alone is not a fix.
- The fixture holds the manifest response until the test releases it (`UpdateFixtureServer.HoldManifest` and
  `ReleaseManifest`). The release happens after the progress window is checked and captured. The hold is
  bounded (60 seconds), so a test that fails before the release still lets the Hub finish, and the Hub's own
  3 minute limit still applies.
- A held response that is never released is a test failure, not a skipped check. The progress window check
  (`hub.update.progress.dialog`) and both contrast checks still run and are judged.
- A window found by title can belong to another window with the same title. The progress window and the
  message box share "Check for Updates", so the lookup for the progress window must run before the release.

## 28. UIA properties that a control does not support

FlaUI's `AutomationElement.Name` (and any `Properties.X.Value`) throws `PropertyNotSupportedException` when the
control does not expose that property. A text or document peer with no name hits this, and the exception is
not one of the COM or invalid-operation types a caller usually catches, so it aborts the whole check.

- Read a property that may be unsupported through `Properties.Name.TryGetValue` or `ValueOrDefault`, never
  through the plain property, when the control type is not known to expose it.
- An element whose name is unsupported or empty is skipped by the text contrast check, because it has no
  text the check can identify. The check still fails when no visible text is left at all
  ("No visible static text control was found").
- A row of a scrolled list that is cut by the edge of the list has a rectangle of a few pixels, and those pixels hold no
  letters. A text in a list row that is lower than 8 DIPs is skipped. The rows that are seen whole are judged. A label
  outside a list is judged at any height, so a label that is cut fails.
- A skipped element is not a pass. The check that reads the pixels still decides the contrast of every
  text rectangle that was found.

## 29. Closing or adopting a Registry Editor the test did not start

Name matching is not ownership. `Process.GetProcessesByName("BwcRegedit")` returns the developer's own
Registry Editor, a Registry Editor from the ship folder, and a Registry Editor from an earlier run. The Hub
test used to close every one of them before its launch check, and it adopted the first new one it found.

- A process is the test's only when its image is the `BwcRegedit.exe` in the publish folder under test
  (`InstallEvidence.HasImage`) and it started after this test run began (`E2EConfig.StartedUtc`).
- `CloseRegeditLeftovers` closes only processes that meet both rules. Each close is a note that names the pid.
- `WaitForNewRegedit` adopts only a process that meets both rules and started after the launch check began.
- A Registry Editor from another folder or another user is never closed, adopted, or waited for.

## 30. Enter on the Hub tool row does not reach the launch path

`hub.regedit.process` failed in the full suite and passed when the run was filtered to the Hub tests. The Hub
log for that run had no launch line, the screenshot showed the Hub with the Registry Editor row selected and the
status line still "Ready.", and no leftover Registry Editor was running when the check started
(`hub.regedit.leftover` was never noted, and the About check recorded `bwcRegeditRunning=0`). The launch check
therefore did not fail because a process was forwarded to an older instance.

- The Hub's launch runs only from `OnToolListKeyDown` when the Enter reaches the tool list, and the Hub ignores
  a key-down with `KeyStatus.WasKeyDown` set. A key that is still held from an earlier step makes the next
  Enter look like a repeat.
- Before the Enter, the check records the foreground window, the focused element, and whether VK_RETURN is still
  down (`hub.regedit.preenter`). A held Enter is released and the check waits for it to come up before sending a key.
- The Enter is sent only after the row is verified selected and the Hub is foreground. If the Hub log then has
  no launch line, the check fails with the status text and the recorded foreground window.

## 31. Flavor read from the binary, not from configuration

The e2e flavor guard used to read the `BWC_FLAVOR` value, which the harness itself sets. An e2e test could run
against a ship folder when the environment said e2e. `RequireE2EFlavor` now reads the `BwcFlavor`
`AssemblyMetadata` attribute from the assemblies in the
publish folder with `System.Reflection.Metadata`. The assemblies are never loaded or executed. `BwcUpdate.exe` is
NativeAOT and has no assembly, so its flavor is the marker string `BwcUpdateFlavor=<value>` that the exe uses,
read from the file bytes as UTF-16LE or UTF-8 (update-elevation.md HN14). A missing
attribute, a missing assembly or exe, a missing marker, or a value other than `E2E` fails the mutating or E2E-only test.

The guard kept its own list of four app assemblies. Local Security Policy, the fifth app, was not on it, so a folder with
a shipping `BwcSecpol.dll` passed and the tests would have driven the shipping app on the real policy. A list by hand
also said nothing about the libraries, and the sandbox code is in the libraries.

| Failure | Guard |
| --- | --- |
| A new app is added and nobody adds it to the guard | The guard reads the names from the publish folder: every `Bwc*.dll` and `BetterWindowsConfig*.dll`, the apps and the libraries, must declare `E2E`. |
| An app is missing from the folder, so there is nothing to read and the guard passes | `E2EConfig.AppExeNames` names every app. Each needs its exe and its assembly in the folder. `EnsureExecutablesExist` uses the same list. |
| Another app is published and the list stays as it is | `HarnessTests` compares the list with the apps in the publish folder (an exe with a managed assembly of the same name beside it). |
| A shipping library is mixed into an e2e folder. The app says `E2E`, and the library works on the real machine | The libraries are part of the first rule. |
| A ship run points at a folder that holds one e2e app. The e2e guard refuses the mix, and the ship guard read that refusal as "not e2e" | The ship guard asks another question: `FlavorMetadata.FirstE2EFile` names the first file that declares `E2E`, and one is enough to refuse (section 55). |
| The proof of the guard needs a mixed publish folder that nobody has | `HarnessTests` writes small assemblies with the attribute into a temporary folder and changes one app at a time. |

## 32. Classic Registry Editor state changed by a test

`C:\Windows\regedit.exe` saves its state (LastKey, View, FindFlags, window placement) under
`HKCU\...\Applets\Regedit` when it exits. Tests that start it, and the classic oracle script, changed the
developer's state.

- `AppletState` captures the whole `Applets\Regedit` tree before a classic run: subkeys, value names, and
  exact `RegistryValueKind` with the data read without environment expansion. Restore writes every value
  back with its kind, deletes values and subkeys that were not in the snapshot, and deletes the key when it
  did not exist. Restore runs in `finally`, and a mismatch after restore fails the check.
- `classic-selection-oracle.ps1` starts its own `regedit.exe` and uses only the process object it got from
  `Start-Process`. It refuses to run when another regedit is already running, instead of attaching to it, and it
  restores `Applets\Regedit` the same way. Its header states that the applet state is restored.

## 33. Probe key outside the sandbox left behind

The command-line test probes `HKCU\Software\BWC-CLI-Outside` to show the write policy refuses it. A fixed name
can collide with another run or a developer key. The probe key name now includes the run id
(`Software\BWC-E2E-Outside-<run-id>`), which is still outside `Software\BWC-E2E\<run-id>`. The cleanup deletes it
only when this test saw the app create it (`commandline.import.outside.denied` observed the key). It is not
expected to exist, so a found key is a failed check.

## 34. Seeds above the 5000 entry limit

A test seed is at most 5000 keys and values in total, counting the root key. `LargeListSelectionTests` seeded
10,001 values; it now seeds 4,999 values plus the root. The product sorts in the background only above 10,000
rows, so that path cannot be seeded under the limit. It is recorded as the known gap `list.large.backgroundSort`.
`ExportRangeTests` seeded 5,002 keys; it now seeds 4,997 keys under `CancelExport`, plus that key and the root.

## 35. Test data and staging folders left behind

- `artifacts/e2e/data/<run-id>` is deleted at the end of every run. It is kept only when the run failed and
  `BWC_E2E_KEEP_DATA=1` is set, so a failure can be inspected.
- The `<run-id>` parent folders made by the AppServices and ImportResult tests are deleted with the test.
- The Hub's update helper stages to `%TEMP%\BWC-Update`, which is shared with the developer's own installs.
  The Hub under test gets a per-run `TEMP` and `TMP` inside its data root, so its staging folders are created
  there. Only a staging folder the test can prove it made (the snapshot diff in `InstallEvidence`, and a
  receipt that names the fixture version) is removed from the shared root.

## 36. Inherited environment reaching the test host

`scripts/test-e2e.js` used to pass the whole parent environment to `dotnet test`. A shell that had
`BWC_DATA_ROOT`, `BWC_E2E_*`, or `NODE_OPTIONS` set could redirect the test's data or change how Node ran.
The test host now receives a filtered environment. `BWC_E2E_*`, `BWC_PUBLISH_DIR`, `BWC_DATA_ROOT`, and
`NODE_OPTIONS` are dropped from the inherited set. `BWC_PUBLISH_DIR` is read once, then the runner sets
`BWC_PUBLISH_DIR`, `BWC_RID`, `BWC_FLAVOR`, and `BWC_RUN_ID` itself. A run id of `.` or `..` is refused, because
it would name the parent of the sandbox.

## 37. Registry writes outside the scanned C# files

`scripts/check-registry-writer.js` scanned only C# files, so a PowerShell or JavaScript helper could write the
registry without being seen. The checker now also scans `tools/`, `scripts/`, `.ps1`, `.js`, and `.mjs` files for
`reg add|delete|import` (in code, not only in literals), `Set-ItemProperty`, `New-Item`, and the other registry
cmdlets on `HKCU:` or `HKLM:` paths, and `RegSetValueEx` or `NtSetValueKey`. A `CreateSubKey(` or `SetValue(`
call in a file that does not name a registry type is flagged, unless the file is on the allowlist with a reason.
Each allowlist entry names the sandbox the file writes into or why the call is not a registry write.

## 38. Fixed sleeps before a negative check

A check that a dialog or a sort does not appear used `Thread.Sleep` and then looked once. A slow machine can
show the dialog after the sleep, and a fast one wastes the sleep. Negative checks now poll for the whole window
(`DialogsThatAppear` in the Hub test, and a loop in the AppServices test), and the wait for the re-sort polls until
the realized rows are in name order.

## 39. A test exception outside a Record call leaves a clean artifact

`pass` used to come only from the recorded checks. A test that threw before its first `Record`, or
between two of them, added nothing, so the artifact could say `pass: true` while `dotnet test`
exited 2. The exception was visible only in the console.

Guard: `GuiGate` has a `[GlobalTestCleanup]` method. MSTest runs it after every test method in the
assembly, and it reads `TestContext.CurrentTestOutcome` and `TestContext.TestException`. Each test that
ran records `test.<ClassName>.<Method>.outcome`. A passed test records a passing check. A failed or
errored test records a failing check whose notes are the exception type and message. A test that
reported Inconclusive records a note, not a check, because it neither passed nor failed. The artifact
`pass` is therefore false whenever dotnet reports a failed test. `scripts/test-e2e.js` prints an
explicit line when the dotnet exit code and the artifact disagree, and exits 1.

Residual: a test that is ignored or excluded by the filter has no outcome check. A full-run artifact
has one outcome entry for every test that ran.

## 40. A filtered run overwrites the full-run artifact

Every run wrote `result-<rid>-<flavor>.json`, so a run with `--filter` replaced the artifact of the
last full run. A later reader could not tell which evidence it held.

Guard: the harness writes three files. `result-<rid>-<flavor>.json` keeps the existing name, because
`scripts/test-all.js`, `elevated-runner/run-elevated.ps1` and this document read it. Each run also
writes `result-<rid>-<flavor>-<runId>.json`, a copy that names the run. A run with no user `--filter`
also writes `result-<rid>-<flavor>-full.json`. `scripts/test-e2e.js` passes the scope to the test host
in `BWC_RUN_SCOPE` (`full` or `filtered`). A host started without it is treated as filtered, so it never
claims a full run. The `-full.json` file is written only for `full`.

## 41. Keys left logically down

`Keyboard.Press` sends key-down only. Twenty-eight call sites in 15 files pressed Enter, Escape, Insert,
Delete, Back, Right, Home or Down and never released them. The key stays down in the system keyboard state until something releases it, so later input in the
same run sees a held key: auto-repeat starts, and a held modifier changes what the next key does.

Guard: every `Keyboard.Press` pairs with `Keyboard.Release` in the same `finally`, or uses
`Keyboard.Type` (down and up). `ValueEnter_TwoFastPressesOpenOneEditor` keeps its two fast presses and
releases both keys. No test may leave a key down when it returns. `Keyboard.Pressing` in a `using`
block is the only scoped hold.

## 42. Remote suite turns any error into "not run"

`RemoteCommandTests` and `RemoteConnectImportTests` treated any error dialog after Connect as "the
RemoteRegistry service is stopped", so a real connect failure was not run, not failed. The not-run
result was recorded as a passing check `print.remote.not-run`. The PDF print test had the same
pattern for a missing "Microsoft Print to PDF" printer.

Guard: the tests read the `RemoteRegistry` service state with `QueryServiceStatus` (read only; the
harness never starts, stops or configures it). "Not run" is allowed only when the service is not
`Running`. With the service running, a connect error is a failed check. "Not run" is recorded with
`E2EResults.Note`, never as a check. The same rule applies to the PDF printer-missing path.

## 43. Build collision in the shared publish folder

`scripts/dotnet-build.js` publishes Bwc.Hub, Bwc.Regedit.App and Bwc.Update into one folder. After each
publish it compares every file with the earlier publishes, and it fails the build with
`file collision: Bwc.UI.dll differs between Bwc.Hub and Regedit.App` when two copies differ.

Cause (verified on the build tree): Bwc.UI.dll is copied into each app's bin folder by copy-local, and copy-local
skips a file whose size and timestamp match. Before the flavor roots were expanded to every product project, a
Bwc.UI.dll from an earlier ship build (`BwcFlavor` ship) could survive in `src/Bwc.Hub/bin/<platform>/Release/<tfm>/<rid>`
while the E2E build of the same source carried `BwcFlavor` E2E. The stale ReadyToRun intermediates were already
removed before each publish, but the copy-local output was not, so app publishes could disagree on a shared file.

Guard: every product project under `src/` now has flavor-specific `obj` and `bin` roots from the start of MSBuild
path resolution. Before each direct project publishes, `dotnet-build.js` also deletes that flavor's RID-specific
copy-local folder (`bin/<flavor>/<platform>/Release/<tfm>/<rid>`) and logs it. The publish copies every referenced
assembly again, and the result records `staleCopyLocalRemoved` for each project. The shared-folder check and flavor
check are unchanged. The optional concurrent publish-flavor proof exercises the shared-dependency race directly.

## 44. The real Local Group Policy store changed during a run (G0b)

The Local Group Policy Editor of 0.2.0 writes `%SystemRoot%\System32\GroupPolicy` when a user runs it elevated.
The E2E flavor is `asInvoker` and every GPO test is meant to use a private store, but a wrong path in a
test, a default store location, or a refresh call that reaches the real machine would write the developer's
real policy and no check would say so. `GpoGuard` hashes the real folder before the first test and after the last,
and the run fails when the two differ. It only reads.

What counts as a change:

- Each file and each directory under the folder is one entry: relative path, a kind (file, directory, reparse
  point, unreadable), and for a file its size and SHA-256. A file added, removed, resized, or with different
  bytes is a change. A directory added or removed is a change, because an empty `Machine\Scripts` folder is a
  write. A time stamp alone is not a change, because the content is the policy and a read can touch times.
- A folder that does not exist is a valid state with no entries. Missing before and missing after is a pass.
  Missing before and present after (or the reverse) is a change.
- The path is compared without case. Entries are sorted by ordinal ignore-case path, so enumeration order never
  produces a difference.

Failure modes and guards:

| Failure | Guard |
| --- | --- |
| The hash reads through WOW64 redirection and sees `SysWOW64`, which has no GroupPolicy folder, so a real change is invisible | A 32-bit process on a 64-bit OS reads `%SystemRoot%\Sysnative`. The root actually read is recorded in the check notes. |
| The guard writes: opens with write access, touches times, or creates a snapshot file in the folder | Files open with `FileAccess.Read` and `FileShare` read, write and delete. Nothing is created or deleted below the root. The guard self-test captures a folder twice and asserts that no entry, size, or last write time changed. The snapshot lives in memory only. |
| A reparse point under the folder leads the walk outside it, or in a loop | A directory or file with `FileAttributes.ReparsePoint` is recorded as one `reparse` entry with its attributes and is never followed or hashed. |
| One unreadable file or folder aborts the guard, or hides a change | Each entry is read in its own try block, retried 3 times 100 ms apart for a sharing violation. A still unreadable entry becomes `unreadable:<ExceptionType>` and takes part in the comparison. A file that is unreadable only in one of the two snapshots is a change and says so. |
| Windows or a management agent refreshes policy during the run and changes `gpt.ini` or `Registry.pol`, so the guard blames BWC | The check fails, because the run cannot prove it did not write. The notes list every changed path with before and after size and hash prefix, so the cause can be read. Rerun on a quiet machine. This is accepted: a false failure is visible, a false pass is not. |
| The baseline fails (the walk throws) and the run ends "unchanged" because both sides are empty | A baseline that could not be captured is a failed `gpo.real-unchanged` check with the exception, never a pass. The final capture failing is the same. |
| The guard runs only on a full run, or only when a test touches policy | `GuiGate.AssemblyInit` takes the baseline and `GuiGate.AssemblyCleanup` takes the final snapshot, so every run, including a filtered one, records the check. |
| The check is recorded after `E2EResults.Finish`, so it never reaches the artifact | `GpoGuard.Finish` runs in assembly cleanup before `Finish`, in its own try block, so an exception in the guard cannot stop the artifact from being written. |
| A passing check that proves nothing (the root is wrong, so zero entries both times) | The notes carry the root, the entry count, and a digest of the whole snapshot. A root that exists with entries and a count of zero is impossible by construction; a missing root is stated as "missing" in the notes. |

Self test: `GpoGuardTests` (category Harness, under `tests/Bwc.E2E/Harness`) runs `GpoGuard.Capture` and
`GpoGuard.Compare` against folders it builds under the run data root. Cases: both missing; missing then created;
file added; file removed; same size with different bytes; time stamp only; empty directory added; nested file
changed; a file held open with `FileShare.None` in one snapshot only; a capture that leaves the folder
byte-identical with the same last write times. The check in the real run is named `gpo.real-unchanged`.

## 45. Category guard, policy editor stand-in, Hub launch of the policy editor (GT1)

The Gpedit and Console tests drive seams that only the E2E flavor has, and they carried no `E2EOnly` category,
so the ship step selected them. The Services and Security Policy tests belong to the same group: the lists of the guard
named Services but not Security Policy, so a new Security Policy test without `E2EOnly` was not seen. The fake installer had no stand-in for the policy editor, and no test started the
policy editor from the Hub.

| Failure | Guard |
| --- | --- |
| A new test file in `tests/Bwc.E2E/Gpedit` (Blind included), `Services`, `Secpol` or `Console` has no `E2EOnly` category, and the ship step selects it | `CategoryGuardTests` (category `Harness`, under `tests/Bwc.E2E/Harness`) walks every `[TestMethod]` of the test assembly. A test belongs to the group when its class lives in one of these four folders of the test project (the namespace and the source folder both count) or it carries the category of one of them. The check fails and names each method that has no `E2EOnly` and is not on the allowlist. |
| A test class outside those folders opens a console seam run (`ListRun`, `ShellRun`, `GpeditRun`, `ServicesRun` or `SecpolRun`, each with `.Open`) and has no `E2EOnly` category. `Menus_ActionLookupSurvivesWrapperCollection` did this, and the ship step timed out waiting for a readout that the ship build never shows | The group of `CategoryGuardTests` also holds every test class anywhere under `tests/Bwc.E2E` whose source file text calls one of these `Open` methods, so the same two checks apply to it. The category of that test (for example `Menus`) stays. |
| An `E2EOnly` test in those folders forgets `E2EGuards.RequireE2EOnlyFlavor`, so a ship run reaches the seam and fails with a confusing message | The same test reads the source file of each such method and fails naming the method when the body does not start with the call. Only reads of the run's settings may stand before it, and a test that is one call of a scenario method is judged by that method. One elevated Security Policy test compares an e2e folder with a ship folder and checks both flavors itself, so it is named as the exception. |
| The allowlist grows without proof that the test passes in the ship flavor | The allowlist is a short list of names in the test source and each one was run in the ship flavor, with the date beside it. `Gpedit_ReadOnly_Notice` is on it because it is written for the ship flavor: it opens the real policy object without elevation, presses only Cancel, and compares the real policy folder before and after. A test that cannot pass in ship because it needs a seam becomes `E2EOnly` and leaves the list. |
| A test inside `#if !BWC_E2E` is compiled only into the shipping test build, where it is meant to run, and the guard fails it there because it has no `E2EOnly` category | The guard reads the `#if`, `#else` and `#endif` lines above the method. A test that only the shipping build has needs neither the category nor a line in the allowlist. A test that both builds have, or one below another condition, is judged as before |
| A test belongs to the group by its category, and its file is outside the folders. The guard does not find the source and reports a missing flavor call that is there (`ToolWindowTests`) | The source of a test is looked up in all files of the project |
| The Hub or the installer payload names a policy editor that the stand-in installer does not provide, so an install, update or launch test ends in a missing file | `tests/Bwc.E2E.FakeInstaller` has a stand-in named `BwcGpedit` next to `BetterWindowsConfig` and `BwcRegedit`. It is used for the payload, the shortcut and every other place the Registry Editor stand-in appears. Existing install and update tests stay green. |
| No test starts the policy editor from the Hub, so a wrong catalog entry, executable name or launch argument goes unseen | A Hub test starts the policy editor from its tool row, like the Registry Editor test, and checks that a window of the policy editor appears. It never runs where the launch would prompt for elevation: a launch that would show a UAC prompt is `E2EOnly` and runs against the E2E publish, which is `asInvoker`. |

## 46. Timing record of the run (ST0)

The full E2E flavor run takes about 45 minutes and nothing measured a test, an app start, an app close or a wait, so a
speed fix would have been a guess. The result file now has one more top-level object, `timings`, beside the existing
fields (schema stays 2, no existing field changes). It has `tests` (class, method, duration, outcome and the session ids
a test started), `sessions` (id, exe, test, ms to the main window, ms in `Close`, whether it had to kill, ms alive),
`sessionsNotClosed`, `waits` (one row per call site: file relative to `tests/Bwc.E2E`, line, calls, total ms, max ms,
timeouts) and `totals`. Recording is measurement only: no test, timeout, interval, check id or outcome changes.

| Failure | Guard |
| --- | --- |
| The timing recorder throws into a test (a null, a lock, a bad key, a serializer error) and a passing test fails because of the measurement | Every public entry point of `E2ETimings` is one try block that swallows the exception and adds one entry to an internal problem list. The list is written as `timings.problems` and as the note `timings.problem`, so a broken recorder is visible and never fatal. When the object cannot be built, `Finish` leaves `timings` out, still writes the artifact, and notes each problem as `timings.problem`. A Harness test makes the recorder throw on purpose and asserts that nothing escapes. |
| A wait site is attributed to the wrong line because a helper wraps `WaitUntil` (for example `AppServicesSupport.WaitUntil` or `WaitForTreeRow` call `ControlTestSupport.WaitUntil`), so the site is the helper line and many tests share it | Accepted and stated: the caller file and line come from `[CallerFilePath]` and `[CallerLineNumber]`, so a wrapper is the site. The row is still true (the total time of that helper), and a reader who wants the test reads the `tests` list. The report prints the file and line so the wrapper is easy to find. No test is edited to hide the wrapper. Private `WaitUntil` copies in `MenuTests`, `ShellTests`, `ShellKeyboardTests`, `KeyboardParityTests` and `InstallerRun` are not timed in this piece. Since ST0b the largest wrappers pass the caller on (see below). |
| The caller parameters bind to a positional argument of an existing call and change its meaning | They are trailing optional parameters after `timeout`, so a call with the old argument count compiles to the same call. No call passes a third positional argument, and no method group of these methods is converted to a delegate (both were searched before the change). The build and the whole E2E project compile unchanged. |
| A session is never closed through `Close` (the test only disposes it, or the test throws first) and its close time is missing | `Dispose` calls `Close`, so the time is still measured there. A session whose `Close` was never called by the test is counted in `sessionsNotClosed` (disposed only) and its row has `closedViaClose: false`. A session never disposed at all has no end time: the row has `aliveMs` `null` and is counted in `sessionsNeverDisposed` at `Finish`. |
| The clock is not started for a test (`GlobalTestInitialize` did not run, a test is skipped, or two tests run at once) | The clock is keyed by class and method name, not by thread. A cleanup with no start is recorded with `durationMs` `null` and counted in `testsWithoutStart`, never as zero and never as a throw. The sum of test time ignores those rows. A session or wait that happens with no current test is attributed to `(none)`. |
| The result file grows too large (one row per wait call instead of per site, a session list with no end) | Waits aggregate per site, so the count is the number of call sites (a few hundred), not the number of calls. Tests and sessions have one row each. A size guard in `Finish` writes the `timings` object only when the serialized part is at most 2 MB and otherwise writes the counts and totals with `truncated: true`, plus a problem entry that appears as the note `timings.problem`. |
| The report treats an old result file (no `timings`) as broken | `scripts/test-e2e.js` prints nothing extra and exits as before. `scripts/e2e-timing-report.js` prints that the file has no timings, still compares the check id sets of two files, and the exit code depends only on removed check ids. Its `--self-test` has a case with an old file. |
| A rename or removal of a check slips in with a speed change | `node scripts/e2e-timing-report.js <before.json> <after.json>` exits 1 when a check id of the first file is missing in the second and lists those ids. New ids are listed and allowed. |

ST0b shows where the rest of the time goes, again with no change to what any test does. Wait helpers in the test
project pass the caller of the helper on to `WaitUntil`, so the site is the test line. Each `tests` row gets `waitMs`,
`sessionMs`, `captureMs` and `untimedMs` (duration minus those). `waits` count only the outermost wait of a thread and
report the rest as `nestedCalls` and `nestedMs`. `capture` has one row per caller site of a screenshot call, and
`lookups` counts the element lookups that enumerate every desktop window.

| Failure | Guard |
| --- | --- |
| A wrapper passes the wrong line: a helper gets the caller attributes but a forwarding call inside it does not pass them on, or a helper has them and a second helper that calls it does not, so the site is still a wrapper line (or the line of the attributes themselves) | The inner call always passes `callerFile` and `callerLine` as named arguments, so a missing pass-through is a compile-visible difference in the diff. A helper with a `params` array cannot take trailing optional parameters and is left alone and listed in the piece report, never changed to another signature. Helpers that call a changed helper without being listed keep their own line as the site, which is still a real file and line. The Harness test of the caller line goes through the real helpers. |
| One wait is counted twice because a timed wait runs inside another timed wait (a condition that calls `WaitForElement`, or a helper that waits twice in a row inside a wrapper wait), so the wait total is larger than the time spent | The recorder keeps a thread-static depth. `BeginWait` raises it and `EndWait` lowers it in a `finally`, so a throwing condition cannot leave it raised. Only the outermost wait adds to the site totals and to the test `waitMs`. A nested wait adds to `nestedCalls` and `nestedMs` of its site, so nothing disappears. A wait that was never begun (the private shell `WaitUntil` copy) counts as nested when it runs inside a begun wait, and does not open a scope of its own. A Harness test nests two waits and checks both counts. |
| The residual `untimedMs` is negative because the pieces do not add up: the session and capture clocks run beside the test clock and the rounding of each part is 0.1 ms, or a session started in a test is closed after the test row ended | The value is clamped at 0. A residual below minus one millisecond also sets `untimedClamped` on the row, counts it in `totals.untimedClamped` and adds one problem entry, so a real overlap is visible and a rounding difference is not. A capture that runs inside a timed wait is in `capture` and in the wait time, so it is left out of the test `captureMs` and is not subtracted twice. |
| The counters slow a hot path (`FindElement` runs about 1700 times a run and enumerates every desktop window, a capture copies the screen five times) and the measurement changes the speed it measures | A counter is a timestamp at the start and one short lock at the end, no allocation per call and no logging. The lookup itself is untouched: the existing body is called as it was and only wrapped. A Harness test records a large number of waits and lookups and asserts that the recorder cost per call stays far below a millisecond. |

Self test: the `Harness` tests in `E2ETimingsTests.cs` exercise the recorder without a window: a wait that times out is
counted, two calls from one line aggregate, a recorder failure does not escape, the JSON has the documented fields, a
nested wait is counted once, and the residual adds up and is never negative.
`node scripts/e2e-timing-report.js --self-test` covers the report.

## 47. Waits that never see their state, and blocking invokes (ST2)

The ST0 timing record showed waits that always run to their timeout in a passing run, because the condition cannot be
true, and one test that spends a minute inside a single UI Automation call. ST2 fixes the conditions and the call.
No timeout of a wait for something to appear is shortened, no wait that proves an absence is touched, and no check
id or check order changes.

| Failure | Guard |
| --- | --- |
| A fixed wait condition passes early on a stale value, or never passes because it compares with a form the app does not show (the address bar shows `Computer\HKEY_...`, the test waits for `HKEY_...`; a menu of an expanded key is waited for with the names of a collapsed key; a tree row that is scrolled out of the realized rows is waited for by id; a row count of the whole list is waited for against the realized rows only) | The condition is changed to the state the app really reaches, with the same timeout and the same step after it. The old form is not dropped when the new one cannot be mistaken for an older state: the address wait accepts only the full `Computer\` form of the same path, which the initial `Computer` text cannot match. A wait that is a deliberate probe for an absent cell, row or element keeps its length. |
| A non-blocking invoke returns before the command ran, and the caller reads the state at once | `EditingDriver.Invoke` still calls the UI Automation Invoke pattern, now on a background task, and waits for it up to a grace period (5 s). A command that returns inside the grace period behaves as before, including the click fallback when the invoke throws. Only a call that is still inside the command after the grace period (a command that shows a native modal window and does not return until it closes) is reported as invoked, and the callers of such a command already wait for the window they expect with their own timeout. |
| The background invoke throws after the grace period and nobody sees it, or it blocks a pool thread for a long time | The task catches every exception, so it never becomes an unobserved task exception. A thread that is stuck in a modal call is released when the window closes or the process ends. |
| A speed change in a drag test makes the drag less real, so a test that proves nothing happened passes without a drag | Only the approach to the start point is changed (the cursor is placed there instead of animated across the screen). The button press, the stepped move and the release are unchanged. |
| A focus test never gets the focus it checks, because its key went in before the window took keyboard focus, and it checks the unfocused control after a full timeout | The test puts the focus in the tree pane first, as the sibling tests do, then sends the key. The check text is unchanged. |

## 48. Address bar value set and window lookup scoped to the app process (ST2c, ST1)

Two speed pieces. The address bar helper of the Registry Editor tests set the path by typing it (about 43 ms per
character, about 3 s per navigation), and `EditingDriver.FindElement` asked UI Automation for every top-level window
of the desktop on each poll (about 47 ms a call, 2322 calls in a run). The path is now set through the value of the
address bar text box, and the window scans that already filter by the app process id read the windows of that process
through `ProcessWindows`. No timeout, fixed sleep, check id, check order or check text changes.

| Failure | Guard |
| --- | --- |
| The value set does not raise the text change that the product listens to, so the box shows the new path but the product still holds the old one and Enter navigates to a stale path | The helper keeps the read-back wait, then Enter, then the arrival wait that needs the address text and the selected tree row of the same path. A navigation to a stale path ends in a failed arrival wait, and the existing retries (the type-ahead route and the second attempt from the root) still run. The arrival wait is unchanged and never accepts the starting text. |
| A test asks the helper for a key more than one level below the run key, and the helper waits for a tree row whose name is the whole path, which never exists | A row shows only the last part of a path, so `NavigateToSandboxKey` waits for that part and checks the full path in the address bar. Seen in `Remote_DisconnectDialogRemovesComputer` (2026-12-25). |
| The read-back passes on a stale value: the box already held the wanted path from an earlier step, so the wait is true before the set took effect | The text box is cleared first and the read-back must see the full path, as before. When the set throws or the read-back wait fails, the helper falls back once to the old keyboard route (clear, type, the same read-back wait) before it returns false, so a run is never less reliable than the typed route. |
| `EnumWindows` misses a window that the desktop scan found: an owned popup, a window that is not visible yet when the poll runs, or a window of a type the UIA window condition did not list | `ProcessWindows` keeps the visible filter of the desktop scan, because a hidden window is not in the UIA desktop list either and a hidden leftover must not satisfy a lookup. A WinUI flyout is a separate visible top-level window of the same process, which `EnumWindows` lists (the Hub tests and `MenuOpen` already rely on this). A lookup that falls back to the desktop tree (`EditingDriver.FindElement`, `SystemFileDialogDriver.FindProcessElement`) still does so when no window of the process was listed or `FromHandle` skipped one, so a window the scoped scan could not read is still found by the wider search. With every visible window read, that search can only repeat the scoped scan and costs about 60 ms a miss, so it is not run. A poll that misses a window that is about to appear is repeated by the wait around it. |
| A scan that collects every match (the menu items of `MenuTests` and `ContextMenuDriver`) counts a popup item twice, because the popup is reached from its own handle and again below its owner, and a menu then shows twice its items | The collected elements go through `ProcessWindows.Distinct`, which keeps one element for each automation id, class, name and rectangle. First-match scans are not affected. The first run of this change failed seven menu tests for this reason before the dedupe was added. |
| A window closes between `EnumWindows` and `FromHandle`, or UIA cannot reach it yet | The lookup of one handle is in a try block that skips only that window (COM error, invalid operation, element not available). The other windows of the process are still returned, and the next poll tries again. |
| A faster dialog wait hands a one-shot lookup a dialog whose controls are not all in the UIA tree yet. Seen once after this change: the export dialog was found, the Selected branch edit was on screen, and `FindBranchEdit` returned nothing, so four checks of `ExportDialogs_BranchPathEditReportsAnUnreadableKey` failed | The export branch tests look up the branch edit through a wait of 5 s that ends as soon as the edit is found. The checks after it are unchanged, and a missing edit still fails them after the wait. |
| A scan that must see windows of other processes is narrowed by mistake (a system file dialog hosted elsewhere, classic regedit) | Only scans that already compared the process id of each window with the app process id use `ProcessWindows`. A scan with another process or no process filter is left as it was and is listed in the piece report. |

## 49. Elevated interop with the classic Local Group Policy Editor (A2)

The four tests in `tests/Bwc.E2E/Gpedit/Interop` run only through the elevated runner and start
`BwcGpedit.exe` from the ship publish `publish/<rid>`, the real product on the real policy folder.
Every test calls `RequireE2EOnlyFlavor` first, then checks elevation and the administrator marker
`%ProgramData%\BwcElevatedRunner\real-save.marker`. Tests 1 to 3 install the fixture templates in the system
PolicyDefinitions folder and back up each file they replace, and they back up the five real policy
files before they change any. The cleanup runs in `finally` on every path, including a refused dialog.
Test 4 only starts the editor and closes it through the updater. The ship publish is checked by the
runner before any test starts (`docs/elevated-runner.md`); each test checks the marker itself.

| Failure | Guard |
| --- | --- |
| The test runs from a normal shell and saves the real policy without an administrator decision | The elevation gate reports Inconclusive with `node scripts/elevated-runner/run.js`; the marker gate reports Inconclusive with `install.ps1 -Marker`. No file or registry write happens before both pass. |
| `GpeditInterop_BwcWrites_ClassicReads`: BWC saves Enabled but classic reads a stale file or a cached state, or BWC's Not Configured still shows Enabled | Classic is started after each BWC save and reads the dialog of the same policy. The test requires Enabled after the first save and Not Configured after the second. The live registry is read after each OK, so the save and its refresh have completed before the policy files are restored. |
| `GpeditInterop_ClassicWrites_BwcReadsByFileCopy`: the copied golden step does not reach the dialog, or the dialog shows a different state or options | The five-file copy is compared with the golden before the editor starts. The dialog state and the options pane are compared with the golden `before.state` and `before.options`; only Cancel is pressed. `finally` restores the original five files byte for byte and the test records `cleanup.policyFiles`. |
| `GpeditInterop_GroupG_LiveRegistryReplay`: runs all 29 Group G capture cases through the ship editor on the real policy folder and compares the 5 GPO files byte for byte and the 4 `BWC-Oracle` registry roots at 0, 4 and 8 s | Before each case, the 5 policy files in `GroupPolicy` are cleared and the 4 `BWC-Oracle` registry roots (`HKLM`/`HKCU` `Software\Policies\BWC-Oracle` and `Software\BWC-Oracle-Gpedit`) are deleted and verified absent. Files are checked byte for byte at each step snapshot; the live registry is settled up to 6 s after each step and read verbatim at 0, 4 and 8 s. On the 8 classic version-collision cases (`*_Apply` x4 and `*_Disabled` x4, where classic's 2026-11-21 capture left `gpsvc` at `v=1` from `*_Ok` and omitted `RP_FORCE`), BWC intentionally passes `RP_FORCE` and therefore asserts the applied value on step 1 (`Flag=1` at 0/4/8 s) and its removal on `*_Disabled` step 2. Writes `artifacts/e2e/visual/gpedit/gpedit-interop-groupg.json`. |
| `GpeditInterop_UpdateClosesElevatedEditor`: the helper scans another folder or closes an editor the test did not start | The helper gets `--install-dir publish/<rid>`, and the test keeps the process handle of the one editor it started. It requires that process to be at high integrity before the call and to exit after exit code 0. |
| A template or policy file or registry key is left changed after a crash in the test body | The template, policy, and 4-key `BWC-Oracle` backups are in memory, so a hard process crash leaves the files or `BWC-Oracle` keys changed. `GpoGuard` fails the run at assembly cleanup (`gpo.real-unchanged`) for the policy files; the four fixture template names are fixed (BwcOracle.admx, BwcOracleBase.admx and their en-US ADML) and can be removed by hand. A normal failure, including an assertion or a timeout, still runs the `finally` restore and records the cleanup checks. |
| A test writes a policy file, a template file, or a registry key that is not the fixture | `scripts/check-policy-writer.js` and `scripts/check-registry-writer.js` allow only `GpeditInteropSupport.cs`, with the reason that it writes only the five policy files, the four fixture templates, and the four fixed `BWC-Oracle` registry keys through `AssertAllowed`. Every other file write or registry write in the test project still fails the guard. |

## 50. A click on an open menu item is lost while the popup settles

`Font_FaceStyleAndSizePersistAcrossRestart` failed once in a full E2E flavor run of 638 tests: after the restart the
Font dialog was never found (`font.persist.restored` read `(no dialog)`). The screenshot showed the View menu still
open with the Font item on screen. The first session of the same test opened the dialog without trouble. The helper
saw the item, sent one mouse click, and waited the whole 10 seconds with no second try. The click landed while the
popup was still settling and the menu did not take it. The product was correct; the harness had one chance.

| Failure | Guard |
| --- | --- |
| The one click on `MenuCommand_699` is lost, the menu stays open, and no dialog appears | `FontPersistenceTests.OpenFontDialog` waits 3 seconds for the owned `#32770` "Font" window after each activation and tries again, three attempts in all. The first two attempts click with the mouse, which is the documented way the test opens the item. The third attempt presses the F mnemonic inside the open View popup. Before each retry the helper reads the screen again: a menu item still on screen is activated again, and a menu that closed is reopened with Alt+V and the helper waits for the item. |
| A retry hides a real product failure, or the check reports the dialog as shown when it is not | The helper returns true only when `WaitForOwnedWindow` returned a real window handle. A dialog that never appears after the three attempts is a failed `font.persist.open` or `font.persist.restored` check. The attempt count is returned and written into the notes of both checks (`attempts=1` is the normal run), so a retry is visible in the artifact and a test that always needs three tries can be seen. The face, style and size comparisons of `font.persist.restored` are unchanged. |
| The retry opens a second Font dialog, because the first click was slow and not lost | Each retry first looks for the Font window for half a second, and a window found there is the one used. The menu item is activated again only when no Font window exists. The three attempts keep the worst case near the former wait: 3 seconds each, with the 10 second dialog timeout kept for the last attempt. |

## 51. The file name list is open and the accept click lands on its dropdown button

`HiveMountTests.Hives_ElevatedLoadAndUnloadRoundTripThroughTheMenu` failed in an elevated run at
`hives.elevated.load.file`. The path was typed and read back correctly, the driver reported the accept button as
`id='DropDown' name='Close'` clicked, and the Open dialog was still there. The screenshot showed the File name
autocomplete history list open under the box, with the real Open and Cancel buttons visible at the bottom right.
Typing a full path opens that list, and the history grows with every earlier run. The File name ComboBox has its own
dropdown button that is named "Open" while the list is closed and "Close" while it is open, so the name match for
"Open" could pick it. That click only toggled the list. The product was correct; the driver clicked the wrong button.

| Failure | Guard |
| --- | --- |
| A ComboBox dropdown button named "Open" or "Close" is chosen as the accept button | `SystemFileDialogDriver.FindAcceptButton` never returns a button whose AutomationId is `DropDown` or that sits below a ComboBox. Each skipped candidate is kept with its id, name and reason, and `TryAccept` writes the list into its notes. |
| The real accept button is missed. The Open button is a split button (control type SplitButton, AutomationId `1`), and an open list can also hide it for a moment | Before the accept click, `TryAccept` finds the File name ComboBox and collapses its list through the ExpandCollapse pattern, then waits briefly until it reads collapsed. It never sends Escape, because Escape with no list open cancels the whole dialog. The button with id `1` is looked for again for up to 1.5 seconds. The search covers both Button and SplitButton controls. The name match runs only after that, and with the ComboBox exclusion. |
| The accept click is reported as done, but the dialog did not close | After the click `TryAccept` waits for the dialog window to go away. If it is still open and the list is open again, the click only dismissed the list: the list is collapsed and the accept step runs once more. The notes end with `closed=True` or `closed=False`, so a click that only toggled something can be seen in the artifact. The return value still means the click was sent, so a caller that expects a follow-up prompt on the same dialog is not changed. |
| A later reader cannot tell which button was pressed | The notes name the chosen button by id, name and control type, say whether the list was open and collapsed first (`listCollapsed`), and list the skipped candidates. |

## 52. Find cursor restart exit evidence

`FindTests.Find_RestoresOnlyCursorIdentityAfterMatchingLargeData` failed once in full x64 gate 1
attempt 1 at `find.cursor.restart-next`. The relaunched Registry Editor lost its window before the
tree restore and exited about 15 seconds after it started. No crash event or dump was recorded and
the cause is not known. The test's `finally` deleted its data root, so the product log was gone and
the failed check did not report the process exit code. The diagnostics below are scoped to this test
and do not change its checks, waits, retries or cleanup.

| Failure | Guard |
| --- | --- |
| A check fails after the process exited or while it is still running, and the failure text does not say which | The test records through one local helper. On a failed check it reads `AppSession.ProcessId` and `AppSession.ExitCodeIfExited` before `Close` or `Dispose` and appends `phase=<phase>, pid=<pid>, exit=<state>` to the check notes. The state is `running`, the exit code as `0xXXXXXXXX` including `0x00000000`, or `unknown (<exception>)` when the process state cannot be read. The same text is a `find.cursor.diagnostic` note, so it survives even when the test never reaches its final assertion. |
| A failure or exception bypasses the normal `Record` calls | Each session block catches exceptions while its `AppSession` is still undisposed, samples the process state and rethrows the original exception. A `find.cursor.exception` note holds only the exception type, phase and process state; the exception message is never copied. The `finally` retains the log after the session has closed. The original failure is never caught as a pass or replaced. |
| `DeleteDataRoot` removes the only product log before anyone can read it | Before the data root is deleted, the helper retains one most recent nonempty regular product log named `log-yyyyMMdd[.part].txt` at or under 5 MiB. It rejects a reparse point on the file or on the `dataRoot`, `regedit` or `logs` directory, and copies in bounded chunks into `artifacts/e2e/find-cursor-logs/<runId>/<guid>-<phase>/`. Unrelated log-shaped files are never copied. The cursor test calls it only after a failure. A `find.cursor.log-retained` note names the file relative to the repository root, or states why the log is unavailable. Log contents are never written to the result. |
| A retained log folder from an earlier attempt is overwritten | The destination is a new GUID folder with `FileMode.CreateNew`; there is no suffix loop and no existing file is replaced. |
| An ordinary passing run leaves failure logs behind | The cursor test retains only after a check failed or an exception was caught. A successful `Find_RestoresOnlyCursorIdentityAfterMatchingLargeData` run records no `find.cursor.log-retained` note and copies nothing. |
| A diagnostic read or copy throws and hides the original failure | Every sample and copy is in its own try block. A sample that cannot be read becomes `unknown (<exception type>)` and a log that cannot be copied becomes `log unavailable: <exception type>` in the notes. The original check result, the original exception rethrow and the cleanup still run. |

Regression evidence: `FindTests.Find_CursorDiagnosticsReportAnExitedProcessAndRetainStartupLog` is
a real GUI `Find`/`E2EOnly` test. It starts one Registry Editor through `AppSession` with a fresh
data root and the sandbox root, closes it with a normal `AppSession.Close` (no kill), and reads the
same process helper while the session is still undisposed. It checks that the formatted state has
the true PID and `exit=0x00000000`, not only that `ExitCodeIfExited` is zero. It then adds a decoy
`log-unrelated.txt` sentinel beside the real log, retains through the same helper, deletes the
original data root, and streams the retained file. It checks that the product log survived cleanup,
is the only retained file, has the startup line, and contains neither the decoy nor the settings
sentinel. All of its checks pass in a normal run and it records no failed check on purpose.

## 53. Secpol modal dialogs left open at session close

Both 0.4.0 full x64 gates on `8a6b7a3` show 9 `BwcSecpol.exe` sessions that needed a kill after the
10 second `AppSession.Close` wait. Targeted run `20261214T094301Z-048e9855` reproduced 3 kills:
session ids 2 and 3 in `SecpolAdvancedAudit_SaveReopenAndClearOneOverride` after
Apply, and id 8 in `SecpolFirewall_ReadbackFailureReportsCommittedPartialWrite`. The other six are the
same pattern in `SecpolGlobalObjectAccess_UsesDetachedPickerAndCommitsOnlySelectedSddl` (3),
`SecpolFirewall_PortRuleWizardCreatesOnFinishAndCancelDoesNotWrite` (1), and
`SecpolFirewall_ProgramAndCustomWizardsCreateTypedLinkedFilters` (2).

The tests finished while a known modal dialog was still open. `AppSession.Close` sends a close to the
main window, which the modal owner has disabled, so the wait expires and the session is killed. The
applied cases had committed their writes. The Firewall readback test injects a post-write readback
failure, so its readback did not succeed; the committed partial write was visible. The first Global
Object Access session only inspected the detached picker. The test, not the product, left the modal
open.

Properties sheets and the invalid-port wizard page are dismissed explicitly with Cancel. A successful
Finish is different: `FirewallRuleWizard.cs` lines 280-282 set the created status, wait 750 ms and call
`Accept`, so the test waits for the common wizard marker to disappear and sends no Cancel.

| Failure | Guard |
| --- | --- |
| A properties sheet or invalid wizard page is left open, so session close kills the process | After the original checks, the test clicks the dialog's Cancel and waits for the same marker to disappear with `WaitForDialogGone`. The check passes only when the click succeeded, the marker is gone and the fixture hash is unchanged. |
| A successful Finish leaves the wizard in its post-status busy window when the session closes | No Cancel is sent. The test waits for the common `SecpolFirewallWizardCancel` marker to disappear and checks that the fixture hash is unchanged. |
| A dismissal check passes without a real close, or Cancel changes fixture bytes | Explicit Cancel requires clicked, dismissed and unchanged. The auto-close path requires the common marker gone and the hash unchanged. |
| A retry, fixed sleep or general teardown change hides the open dialog | Explicit Cancel makes one click and one WaitForDialogGone. Auto-close makes one WaitForDialogGone. No retry or sleep is added, and `AppSession` teardown is not changed. |

The original check ids, pass expressions and timeouts are unchanged. Each dismissal adds its own
check id and failure detail.

## 54. An app that crashes on close still passes

Before this section the harness never read the exit code of an app it closed, so a crash during close
passed. The 0.4.0 audit recorded a Hub access violation with a passing count. `SessionExit` judges each
ended `AppSession` (in `AppSession.Close` and `Dispose`) and `InstallEvidence.StopProcess` does the same
for the processes it stops. The check id is `session.exit.<exe name without extension>`.

| Failure | Guard |
| --- | --- |
| An app crashes during close with an access violation or another NTSTATUS error, and the test still passes | An exit code of `0xC0000000` or above, read as unsigned, records a failed `session.exit.<exe>` check with the code in hex. |
| An app dies in the middle of a test (before the harness asks it to close), and the later close looks normal | A process that had already exited when the first close started records a failed check. Exit code 0 in that case is only a note, until the tests that end the app themselves call `ExpectExit()`. |
| A test that ends the app on purpose (File > Exit, a second instance that hands over, a test kill) is judged as a crash | `AppSession.ExpectExit()` makes the end silent. The tests that need it are listed in the report of the piece that added the rule. The exit code of a kill by the harness is not judged, because `TerminateProcess` gives an arbitrary code; the kill itself is (section 64). Known limit: an expected end does not judge the code, so a crash during an intended File > Exit is not seen by that test. |
| A normal close is counted as a check and changes the pass count of every test | A close with exit code 0 records nothing. A nonzero code that is not a crash code during a close is a note. |
| The decision is spread across two call sites and cannot be tested without a desktop app | `SessionExit.Judge` is one pure function from the exit code, the early-exit flag and the expected flag to silent, note or fail. `HarnessTests` checks it against a table of codes, including `0xBFFFFFFF`, `0xC0000000`, `0xC0000005` and `0xFFFFFFFF`. |
| Evidence for a crash is lost when the run data is deleted, or writing it fails the test | Each ended session writes one JSON file (exe, pid, exit code in hex, seconds alive, expected, early exit, verdict, test name) to `artifacts/e2e/exits/<runId>/`. The folder is created on the first write. A failed session also copies the `*.txt` files in every `logs` folder of its data root beside it. A write error is the note `session.exit.evidence` and never fails a test. |

## 55. Two runs disturb each other, or a ship run uses an e2e publish folder

`GuiGate.AssemblyInit` took the machine baselines (GPO and SCM) and swept the old sandbox keys before
`AcquireGate()`. A second run could change the policy or the sandbox while the first was reading them.

| Failure | Guard |
| --- | --- |
| Two runs read or sweep the same machine state at once | The baselines and the sandbox sweep run after `AcquireGate()`. The sweep note lists the keys it removed and the keys it left (section 58). |
| A run with `BWC_FLAVOR=ship` points at a publish folder of the e2e flavor, or at a folder with one e2e file in it, so ship tests run against the stand-in build | `GuiGate.ShipFolderProblem` asks `FlavorMetadata.FirstE2EFile` for the first BWC assembly or `BwcUpdate.exe` that declares `E2E`. It runs before the gate is waited for, records `guard.flavor.ship` as failed, writes the artifact and fails the assembly with the publish folder and that file. A folder with no such file records the same check as a pass. |

## 56. A broken hex Copy is recorded as a known gap

`ClipboardProbe.RecordCopy` recorded any mismatch as a known gap for UF7. The hex editor copy is measured
on the BWC side only (no classic oracle exists for it), so a broken copy was never a failure.

| Failure | Guard |
| --- | --- |
| A Ctrl+C in the hex editor copies the wrong bytes, and the run stays green | `RecordCopy` records a failed check. It has no known gap path any more: nobody used it, and no copy was measured on the classic Registry Editor. |
| An unreadable clipboard is reported as a product difference | Unchanged: an unavailable clipboard is a failed check, because it is an environment problem. |

## 57. Classic Registry Editor started next to another one

`AppSession` could only start an app without arguments. A classic Registry Editor started while another
one runs hands its work to the running instance and exits, so the test saw an early exit.

| Failure | Guard |
| --- | --- |
| A classic `regedit.exe` started while another regedit runs attaches to it, and the test sees the wrong window | `AppSession` takes an optional `arguments` string, passed to the process unchanged. Callers that start classic regedit pass `-m` (multiple instances). The callers that need it are listed in the report of the piece that added the parameter. |
| An argument list changes the environment of the other callers | The parameter is optional and defaults to no arguments, so every existing `new AppSession(config, exe)` call starts the same process as before. |

## 58. Smoke, sweep and foreground judged on their own checks

| Failure | Guard |
| --- | --- |
| `SmokeTests` fails because of a failed check from an earlier test in the same run, or passes while a later check failed | It judges `E2EResults.FailedChecksSince(start)`, the checks recorded by its own test, like the other tests. |
| The sweep removes or skips keys silently, so a key that is stuck in use is never seen | `SandboxRegistry.SweepStale` returns a `SweepResult` with the count removed and each matching key left in place with its reason (unreadable timestamp, in use, or not opened). `SandboxRegistry.DescribeSweep` turns it into the note `sandbox.sweep`. Keys that do not match a run id are not reported, because they are not the sweep's candidates. |
| A foreground that never comes back records one failed check per re-assert attempt, so one fault looks like several | `ForegroundGuard.Ensure` makes up to three re-assert attempts and records the failed `checkId` once, after the last attempt. A target that becomes foreground on a later attempt records nothing. |

## 59. The path is typed into the search box of the file dialog

`FileDialogStringTests.FileDialogs_ExportDefaultExtensionIsREG` failed once in a full e2e run. The screenshot showed
the whole path in the search box of the Save dialog, and the file name box still held its default name. The driver
takes the lowest edit when no edit looks like the file name box. While the dialog is still building its controls, the
search box can be the only edit, so the fallback chose it.

| Failure | Guard |
| --- | --- |
| The search box exists before the file name box and is taken for it | `TrySetFileName` waits for an edit that is identified as the file name box. The lowest edit is used only when that wait ends without one. |
| The dialog moves its controls between the lookup and the click, so the click lands on another control | The edit must report keyboard focus before any key is sent. If it does not, the edit is looked up and clicked again, three times at most, and then the step fails with a note and nothing typed. |

## 60. A window that stays black is recorded with its state

The first Hub window of a run sometimes showed its title bar and a pure black body for more than ten seconds, while
its controls already existed for UI Automation. The cause is in section 61. The unsettled note alone cannot tell a
hidden, cloaked, minimized or background window from one that is shown and not painted.

| Failure | Guard |
| --- | --- |
| An unpainted capture gives no window state, so the cause cannot be narrowed | When a capture ends unpainted, `WindowCapture` records the note `harness.capture.unpainted-state` with the target window handle, `IsIconic`, `IsWindowVisible`, the DWM cloak value (`DWMWA_CLOAKED`), the window and client rectangles, and the foreground window with its process id. A call that fails is written as failed in the note; the verdict does not change. |

## 61. The display is asleep when the first window opens

Windows turns the display off after a time without input (5 minutes on the test machine). A publish before the suite
is often longer than that. WinUI does not draw while the display is off, so the first window stayed black until the
first synthetic input of a later test turned the display on. Proof from 2026-12-22: the display went off at 01:40:49
(Kernel-Power event 566), a run of `HarnessTests` started at 01:40:59, and its Hub capture stayed black.

| Failure | Guard |
| --- | --- |
| The display is off when the run starts, so captures are black | `DisplayWake.Begin` runs in `GuiGate.AssemblyInit` after the gate is held. It sends one mouse move of one pixel and one move back through `SendInput`, which turns the display on, and waits two seconds. |
| The display turns off during a long step without input | `DisplayWake.Begin` holds a `PowerRequestDisplayRequired` request for the test host. Windows drops it when the process ends, so the power plan of the machine does not change. |
| A call fails and the run still looks normal | The note `harness.display` says what was done, or names the call that failed with its Win32 code. A black window then still fails: `HarnessTests.ScreenshotHelperWritesAPng` is not in the expected skips, so an unjudged capture there fails the run. |
| The guard is not proven, because the display was on anyway | Check by hand: leave the machine without input until the display is off, then run `node scripts/test-e2e.js --rid <rid> --flavor ship --filter "FullyQualifiedName~HarnessTests"`. All tests must pass with none skipped. |

## 62. The right-click target is not in the automation tree yet

`ContextMenuDriver.RightClickForMenu` read its target row once. In the gate run of 2026-12-22 the read came right
after a dialog closed and returned no row, so no click was sent and `contextmenu.value.rename` failed. The rows were
on the screen, and the next right click on the same row worked.

| Failure | Guard |
| --- | --- |
| The one read of the target returns nothing, and no click is sent | The driver waits up to five seconds for the target. A late target is recorded in the note `context-menu.target-late`. |
| The wait hides a menu that needs two clicks | Only the lookup repeats. The driver still sends one right click, and a click that opens no menu fails the check. |
| The row never comes back | The wait ends, the note `context-menu.first-click` says that the target was not found, and the check fails. |

## 63. A click right after a menu opens is ignored

`SecpolExitThroughFileMenuSavesWindowSize` failed in the gate run of 2026-12-22: File was open, the test clicked Exit,
and the menu stayed open. A diagnostic repeated the open and the click 120 times. In all 15 misses the test had found
the item within 63 ms of Alt+F and the click ended within 190 ms. All 105 clicks after a later find worked. The item
did not move, its popup window was already under the pointer, and a second click at the same point worked each time.
The cause was found in 0.4.2 with a log of the pointer events. `SetCursorPos`, which FlaUI uses for a click, moves the cursor
without an input event. When the press is the first event the item gets, WinUI uses one set of event data for the arrival of
the pointer and for the press. The popup has marked the arrival as handled, so the press counts as handled and the item
ignores it. Windows adds a movement by itself when its input queue is idle, which is why a later click worked. A mouse always
moves before it presses, so a user does not meet this.

The same helper has a second effect: a move with a button down reaches the app only when the queue is idle, so a drag can be a
press and a release in one place. The hex editor drag of 0.4.2 failed for that reason in the test and works by hand.

| Failure | Guard |
| --- | --- |
| A test clicks a menu item as soon as automation shows it, and the click is lost | The two exit tests (Registry Editor and Security Policy) run Exit with the Invoke pattern through `EditingDriver.OpenMenu`, as the other menu tests do. Invoke runs the same command as a click (`menus.md`, Invoke through automation). A test that must click an item uses `RealMouse.Click`. |
| A test drags with the mouse helper of FlaUI, and the drag is a click | `RealMouse.Drag`, `Press` and `Glide` send input events. They replace four copies of the same code in the tests of the splitters, the columns and the hex editor. |
| A helper repeats the click until the menu closes, and a product that loses the first click passes | `HubUi.ClickMenuItem` clicks once. |

## 64. An app that hangs when it closes passes

`AppSession` waited 10 seconds after the close message, killed the process and recorded nothing. The only trace was
`killed: true` in the timing part of the result file, which nothing reads as a verdict. Nine such kills in the 0.4.0
gates were found by hand (section 53).

| Failure | Guard |
| --- | --- |
| A product defect keeps the process alive after its window got the close message, and the test passes | A kill at close is a failed check, `session.close.<exe name without extension>`. The text names the test. The result file is red even when the test method itself passed, like a crash at close (section 54). |
| A test leaves a dialog open. The main window is disabled, `Process.CloseMainWindow` sends nothing to a disabled window, and the kill looks like a hang of the product | The text says which of the two it was: the close message was sent and the app stayed, or the main window was disabled the whole time, so an open dialog kept it. Both fail. The text lists the open windows of the app with title and class. |
| The test presses OK and closes the session at once. The dialog is still closing, so the main window is disabled for a moment, the one close message is not sent, and a healthy app is killed | The harness tries again until the message is sent. The whole wait stays 10 seconds. |
| After the kill nothing shows what was on the screen | A picture is taken before the kill. A picture that cannot be taken is a sentence in the check and never stops the kill. |
| The question to a hung window blocks the harness | Only `EnumWindows`, `GetWindowText` and `GetClassName` are used. They do not send a message to another process. UI Automation is not asked. |
| A test that wants the kill is red | `AppSession.ExpectKill(reason)` before the close. It records the reason as a note. `ExpectExit()` is not enough: it says that the app ends by itself, so an app that then stays is the defect. |
| The kill gives an exit code of `0xFFFFFFFF`, which is also judged as a crash, and one fault gives two failed checks | A killed session is judged for the kill only. |
| The rule itself is never seen failing, because a healthy app always closes | `HarnessTests` starts a small window that refuses to close (`Harness/stubborn-window.ps1`), once with an open modal window and once without, and reads the check that would be recorded. The session of that test gets its own recorder, so the check does not fail the run. |

Only `AppSession` applies this rule. A test helper that starts an app by itself must call `AppClose.CloseOrKill` too and
record its result. A `Process.Kill` after a timeout with no check hides the same fault.

## 65. A label is drawn wrong while its automation name is right

UI Automation gives the name of a label and not what is drawn. One press of Alt drew every dialog label again from the
text it was created with. The policy title was gone from the screen, its name was still right, and every test passed.
`AltKeyLabelCheck.Run` takes a picture of a window, presses and releases Alt, takes a second picture and compares the
drawn text of each label.

| Failure | Guard |
| --- | --- |
| A label with a name is empty on the screen after Alt | The label must keep its ink: at least 90 percent of the text pixels of the first picture are still text pixels in the second, apart from the few neighboring rows that may hold the access key line, and at least half of them with those rows. |
| A label shows another text after Alt (the text of the template) | The same rule. Two different texts in the same place share only a part of their pixels. |
| A label that was empty shows a text after Alt | A label without a name that had no ink must have none in the second picture. |
| A label is already empty before Alt, so nothing is lost and the comparison passes | `<id>.labels-drawn` fails for a named label with fewer than 12 text pixels before Alt. A name that is one mark, such as a colon, needs one. |
| The underline of the access key comes or goes, and the check calls that a change | Added ink in a named label is allowed. A line that is lost is allowed too: the neighboring rows that lost the most (two at 100 percent scale, three at 200) are left out of the 90 percent. |
| Windows of another process cover the dialog, or the picture never settles | `WindowCapture` does not judge such a picture. The check is recorded as failed, because the pixels of the labels were not read. |
| Alt goes to another window | `ForegroundGuard.Ensure` first. No key is sent when the dialog does not have the foreground. |
| Alt stays down after a failure | The key goes up in `finally`. |
| A label really changes at that moment (a clock, a progress text) | The caller names its automation id in `ignore`. A label whose name changed between the pictures fails and the text says so. |
| The check finds no label and passes | No visible label is a failure. |
| The comparison itself is wrong and nobody sees it | `HarnessTests` draws pictures with the same text, the same text with an underline, no text, another text and a new text, and reads the verdict of each. |

The pictures are `<id>-before-alt.png` and `<id>-after-alt.png` in the folder the caller names.

## 66. The result pane has no rectangle for a moment, and no click is sent

`Gpedit_ContextMenu_Layout_NodeKinds` failed in the gate run of 2026-12-26 at one of its 14 nodes: no context menu
opened. The helper read the rectangle of the list once, right after the list was rebuilt, and skipped the click without a
word when it got none. A diagnostic repeated the step on the same build. In 3 of 92 rounds the read returned nothing, and
in the round that was timed the rectangle was back within 15 ms. The app opened the menu for each of the 236 right clicks
that were sent.

| Failure | Guard |
| --- | --- |
| The one read of the rectangle returns nothing, and no click is sent | `GpeditRun.WaitResultArea` waits up to five seconds for the list or the placeholder page. A late rectangle is recorded in the note `gpedit.result-area-late`. |
| The wait hides a menu that needs two clicks | Only the lookup repeats. The test still sends one right click, and a click that opens no menu fails the check. |
| The click is not sent, and the failure blames the app | The note `gpedit.contextlayout.click` says that no click was sent. |
| The submenu is empty, and "every entry is enabled" passes | `arrange.enabled` needs at least one entry. |

## 67. A window has no name yet, and the lookup throws

`Hub_UpdateFailures_SayWhatFailed` failed once in a full run on 2026-12-28. The test looks for a message by its title. It
met a window that was just opening, and UI Automation said that the name is not supported. FlaUI has its own exception
for this, and the lookup did not expect it. The message was open and right, so the app had no fault.

| Failure | Guard |
| --- | --- |
| The name of a window cannot be read for a moment, and the test ends | `HubUi.SafeName` gives an empty name for every error, as the same helper of the other tests does. The lookup then tries again until its time is over. |
| Another read of `HubUi` meets such a window | Its waits treat every exception of FlaUI as "not there yet". A window that never comes still fails the check. |

## 68. Keys go to another program

A key goes to the window in front. The tests of the task editor sent Tab and Escape without a check, so with the terminal
in front the key went there, and the check then failed for the wrong reason.

| Failure | Guard |
| --- | --- |
| The editor is behind another window | `TaskEditorDriver.Key` asks `ForegroundGuard` first. It sends nothing when the editor cannot come to the front, and names it in `Problems`. |

## 69. A click that is lost makes a check pass

`ClassicInput_ColumnListActivatesRowsOnly` passed for a defect that was there. Its first click came right after the window
opened and was lost, so no row was selected and nothing could open. On 2026-12-28 the click arrived and the check failed.

| Failure | Guard |
| --- | --- |
| A check that "nothing happens" passes because the state before it is missing | The test records the state first (`input.columns.selected`). It clicks again when the first click was lost. |

## 70. One lookup misses an element that is there

`ContextMenus_OpenAndInvokeCommands` failed once in a full run on 2026-12-28 with "ListControl was not found", right after
a dialog closed. The screenshot shows the list, and the next check used it. More than 100 places in the tests look up an
element only once.

| Failure | Guard |
| --- | --- |
| UI Automation finds nothing, or throws, for a moment | `AppSession.Find` looks three times within about 200 ms before it says that an element is missing. |
| The longer lookup hides an element that should be gone | "Missing" now needs three misses in a row, so a check for a missing element became stricter. |

## 71. A test looks at a state once, right after a page changed

Two tests failed once in a full run on 2026-12-28. `SecpolFirewall_WizardTakesTheFormsOfWindows` pressed Next and looked
once for the next page. `TaskschdEditor_ValuesThatABoxShowsInAnotherWayStay` opened a page and looked once for the text box
inside a combo box. Both pages came a moment later, as the screenshot and the wait record of the run show. A control of a
page that is not shown yet is not in the automation tree.

| Failure | Guard |
| --- | --- |
| A button is not enabled yet | `ControlTestSupport.InvokeWhenReady` waits up to two seconds. The toolbar and dialog helpers of Services, policy, security policy and the console use it. |
| A control is not visible, enabled, disabled or writable yet | `SecpolRun.DialogControlVisible`, `DialogControlEnabled`, `DialogControlDisabled` and `SetDialogValue` wait for the state that they are named after. |
| The inner text box of a combo box is not there yet | `TaskEditorDriver.TextBoxOf` waits for it. |
| The longer wait hides a control that should not be visible | `!DialogControlVisible` is true only when the control stayed away for the whole time, so this check became stricter. |

## Verification artifact

A successful harness run leaves `artifacts/e2e/result-<rid>-<flavor>.json` with schema 2, the run
id, `rid` and `appRid` (the app rid, the same value), flavor, publish folder, timestamps, OS and
architecture details (`osArchitecture` is the machine, and `processArchitecture` is the test host
process, which is Arm64 on an ARM64 machine even when `appRid` is `win-x64`), every recorded check,
the `notes` array, and the `knownGaps` array (sections 17 to 19 describe each array).
`pass` is true only when at least one check ran and every check passed. Known gaps and notes do
not affect `pass`. A failed run leaves the same artifact with `pass: false`, failed check ids,
notes, and screenshots under `artifacts/e2e/screenshots` when capture succeeded.
`scripts/test-e2e.js` prints passed, failed, and total checks, the known gaps grouped by work
package, and the notes count. It requires schema 2 and at least one check. Since ST0 the file also has
the `timings` object (section 46), and `scripts/test-e2e.js` prints the slowest tests, session totals and
slowest wait sites from it when it exists.
