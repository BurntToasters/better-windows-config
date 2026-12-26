# Core component failure modes

Scope: `AppPaths`, `Log`, `CrashHandler`, `SettingsStore<T>`, `SingleInstance`, and the Hub
startup wiring that uses them. This document lists how each component can fail, how the failure
is detected, and what the component does about it.

## AppPaths

### Data root environment override

`BWC_DATA_ROOT` is read on every lookup. If the value is blank, relative, malformed, or cannot
be converted to a full path, the component ignores it and falls back to
`%LOCALAPPDATA%\BetterWindowsConfig`. A bad override therefore never produces a relative data
directory. The per-user fallback comes from `Environment.GetFolderPath`. If the operating system
returns an empty or relative value for `LocalApplicationData`, the base is
`Path.GetTempPath()\BetterWindowsConfig` instead. `GetTempPath` is under the same user profile
(`%LOCALAPPDATA%\Temp`), so the fallback stays per user and never returns a relative path. If
`GetTempPath` is also empty, `BaseDirectory` throws `InvalidOperationException` with a clear message;
`Log.Initialize` and `SettingsStore` callers already handle that case as a failed start.

### Tool id traversal

`ForTool`, `SettingsFile`, `LogDirectory`, and `Combine` validate the tool id against
`^[a-z0-9][a-z0-9-]*$`. Uppercase letters, underscores, empty strings, leading hyphens, slashes,
backslashes, colons, and `..` segments are rejected with `ArgumentException`. Concatenation is
never used, so a rejected id cannot escape the base directory. Lookup creates no directory: a
tool that has never written anything leaves the filesystem untouched.

### Shared base directory and elevation

All data is per tool under the base directory. When a tool runs elevated as the same user, it
finds the same files. When a tool runs as a different user, `LocalApplicationData` resolves to
that user's profile, so it gets a separate tree instead of an access-denied error. A shared
machine-wide override of `BWC_DATA_ROOT` deliberately opts out of that separation.

### Elevated data folder and links (CORE-1)

The Registry Editor and the Local Group Policy Editor run elevated, and a non-elevated process of the
same user controls both `BWC_DATA_ROOT` (inherited through the consent prompt) and the default folder
`%LOCALAPPDATA%\BetterWindowsConfig`. It could plant a junction, symlink, or hard link there and aim an
elevated append, move, or delete at another file. Two decisions are pure functions (`DataPathPolicy`) so
that no test needs an elevated process. Elevation comes from the process token (elevated or high
integrity); a token that cannot be read counts as elevated.

| Case | Behavior |
| --- | --- |
| Ship flavor, elevated, `BWC_DATA_ROOT` set | The variable is ignored and the per-user default is used. |
| Ship flavor, not elevated, `BWC_DATA_ROOT` set | Honored as before (the ship E2E suite relies on it). |
| E2E flavor, elevated, `BWC_DATA_ROOT` set | Honored (the elevated test runner needs its sandbox); the link rules below still apply. |
| Elevation cannot be determined (token query fails) | Treated as elevated. |
| Not elevated, any flavor | No link checks and no change from the behavior before this fix. |
| Elevated, a folder from the data root down to the log or settings folder is a junction or symlink | No file log is opened and settings live in memory only. Nothing is created, written, moved, or deleted, and the link target is untouched. |
| Elevated, the tool folder is replaced by a junction after start | The folders are opened once and held without delete sharing for the process lifetime, so they cannot be renamed, deleted, or replaced by another folder while held. A replacement before the open is the junction case above. |
| Elevated, a held folder is empty and a non-elevated process sets a mount point on it in place | Holding the folder does not prevent this: Windows accepts `FSCTL_SET_REPARSE_POINT` on an empty folder through a handle that asks only for `FILE_WRITE_ATTRIBUTES`. A path through that folder then leads into the target, and an open that creates the file leaves an empty file there before the final path check refuses it. So every file, and every child folder, is opened relative to the held folder handle (`NtCreateFile` with `RootDirectory`), never through a path. Nothing is created, written, or deleted in the target. The entry is refused, or it goes into the held folder itself. Test: `HeldFolderTurnedIntoAMountPointWritesNothingInTheTarget`. |
| Elevated, the final path of a folder handle is not the expected path | Treated as unsafe, same as a junction. The expected path is the final path of the parent plus the folder name, so a profile relocated by a junction above the data root still works. |
| Elevated, an ancestor junction is retargeted after the data root is held | Requested-path I/O can create a file (`OpenAlways`, including append) or child (`OpenHeld` via `OpenChild`) in the redirect target before final-path validation refuses, and `Names` enumerates that target. Use the held folder `FinalPath` for file and enumeration I/O and `expectedFinal` for child open/create; operations continue in the original resolved tree and leave the redirected target untouched. A profile junction above the root remains supported when opened before retargeting. |
| Elevated, the log file (daily or part) is a hard link (link count above 1) or a symlink | That file is not appended to and not deleted; logging stops for the process. |
| Elevated, the settings file is a hard link or a symlink | The store stops using disk: load returns defaults, save keeps the value in memory, and the file is not read, written, moved, or deleted. |
| Elevated, the log directory given in `LogOptions` is outside the data root | Treated as unsafe; no file log. |
| Elevated, a file handle's final path is not the expected file in the held folder | Treated as unsafe, same as a link. |
| Elevated, a file's last write time is outside the range `DateTime` can represent | The time is treated as missing (`default`), as a refused query already is. The file stays usable; a log retention delete then counts it as older than the cutoff. No test: an out-of-range file time cannot be produced without a new seam, so this is covered by source review only. |

Every elevated write, move, and delete goes through a handle that was opened with
`FILE_FLAG_OPEN_REPARSE_POINT` and checked (not a reparse point, one hard link, expected final path), and
a rename or delete is applied to that handle, not to a path.

## Log

### Relative or invalid directory override

`LogOptions.Directory` is a diagnostic and test seam. When it is null or blank, the per-tool
directory under `AppPaths.BaseDirectory` is used. A relative override is rejected because it would
write against the process working directory, which can be outside the data root. An override that
is not a valid absolute path falls back the same way. A failed `Initialize` clears `Directory` and
`CurrentFile` so a later crash report says the log path is unavailable instead of naming a path the
logger never opened.

### Initialization failure

`Initialize` never throws. If the directory cannot be created, the path is an existing file, or
the daily file cannot be opened for append, the logger records the failure with the internal safe
trace helper, leaves itself without a destination file, and every later write goes to that helper.
This keeps a logger failure from turning a diagnostic path into a second crash.

### Entry larger than the file limit

Files are rolled when the next complete entry, including its prefix and trailing newline, would
exceed `MaxFileBytes`. A single entry larger than the limit is still written to an empty file so
the message is not lost. The next entry triggers the roll. Part files are named
`log-YYYYMMDD.1.txt`, `.2`, and so on; an existing part is never overwritten. A part created by
another process between the existence check and the open is skipped by retrying the next index.

### Daily cap

A runaway writer (a loop that logs on every frame) must not fill the disk. `LogOptions.MaxFilesPerDay`
(default 10, which is 50 MB with the default part size) limits the files for one UTC day, counting the
daily file as the first. When the next part would be index `MaxFilesPerDay` or higher, the logger writes
one final WARN line ("Log cap reached ...") to the current file, even if that file is over its size, and
then drops every later entry for that day. The flag resets when the UTC day changes. A process restarted on
a capped day sees the full part list, reaches the cap on its first write, and drops entries the same way.
It repeats the final line once. Drops are silent by design: the final line says so, and no entry is written
through `Trace`.

### Second start on a day with part files

A start must continue the newest part of the day, not the daily file. If it selects the daily file, and that file is
full, its first entry takes the next free part. Each start then uses up one part for a few lines, and logging stops
after `MaxFilesPerDay` minus one starts, far below the daily cap. So a start, and a day change, select the last part
that exists in the unbroken row of part numbers, and the daily file when there is none. The next free part is used only
when the selected file has no room for the entry. Tests: `LaterStartContinuesTheNewestPartOfTheDay` and
`LaterElevatedStartContinuesTheNewestPartOfTheDay`.

### Retention

Retention runs at initialization and when the UTC day changes. It enumerates only files matching
`log-*.txt` directly in the log directory and deletes those whose last write time is older than
`RetainDays`. Non-matching files such as `notes.txt`, settings, and crash reports are left alone.
The daily file currently being written has a fresh timestamp and is therefore not deleted. A
deletion failure goes to the safe trace helper and does not stop logging.

### Concurrent writes and date changes

A single lock serializes initialization, shutdown, day changes, rolls, and writes. Concurrent
callers cannot interleave a prefix with another entry. Each entry is written through a
short-lived append handle that is flushed and closed before the public call returns. This lets
tests and diagnostic tools read `CurrentFile` with an ordinary file read instead of hitting a
sharing violation. The UTC day is checked before every entry; the first entry after midnight
creates the new day's file and runs retention. A system clock moving backwards can reopen an
earlier day's file, which is acceptable because files are append-only.

### Two processes write one log file

The lock works only inside one process. Two Registry Editor windows with `/m`, or two copies of a tool that has no single
instance, write the same daily file. A writer that looks up the end of the file and then writes there can overwrite an
entry that another process added in between, and that entry is lost. So the file is opened with append access only
(`FILE_APPEND_DATA` without `FILE_WRITE_DATA`), and each entry is one write. Windows then puts the write at the end of the
file as one step. This holds for the elevated path (`SafeDataFolder.Append`) and for the normal path. Entries of the two
processes can alternate, and no entry is lost. Two processes can both see room in a full file, so a file can pass its
size by one entry for each process. Tests: `TwoWritersOfOneFileLoseNoEntry` and `TwoElevatedWritersOfOneFileLoseNoEntry`.

### Day change after a failed open

The day is recorded only after the new day's daily file opens. If that open fails (for example,
another process holds the file with no sharing), the entry is dropped to the safe trace helper, the
recorded day stays on the old value, and the next entry retries the day change and the open. Before
this rule, the day was recorded first, so a failed open was never retried and later entries went to
the previous day's file. Test: `DayChangeRetriesAfterFailedOpenOfTheNewDay` (it sets the private day
and file fields by reflection, so no new seam is needed).

### Shutdown and reinitialization

`Shutdown` stops the logger under the lock. It never throws. Tests and tools can call
`Initialize` again afterwards. `CurrentFile` and `Directory` keep pointing at the last path so
diagnostics can report where the log went even after shutdown. No file handle is held between
entries, so shutdown does not need to drain a buffer. A write after shutdown falls through to the
safe trace helper instead of touching the filesystem.

### Disk and handle failures

A full disk, a revoked handle, a deleted directory, or an antivirus lock can make a write fail.
Every public method catches the failure, writes to the safe trace helper, and returns. Logging
never propagates an exception to the caller. Exceptions passed to `Exception` are expanded with
their type, message, and stack trace on following lines.

### Trace listener failure

`Trace.WriteLine` is not guaranteed to be quiet: a registered `TraceListener` can throw. Every
trace call in this assembly goes through `SafeTrace`, which catches listener failures. A broken
listener therefore cannot escape `Log`, `CrashHandler`, or `SingleInstance`, including while a
process is shutting down.

## CrashHandler

### Exception while reporting

`Report` writes the log entry first, on every call, including a nested one. Only the dialog is
guarded by an atomic flag. A dialog that pumps messages can dispatch a second unhandled exception on
the same thread; that nested report is still logged, but it sees the flag and skips its dialog instead
of recursing. All work is wrapped, so a failing logger or a failing `MessageBoxW` cannot throw out of
the crash path. Trace fallback calls use `SafeTrace`, so even a throwing trace listener cannot escape
during shutdown.

### Unobserved task exception

`TaskScheduler.UnobservedTaskException` can fire on the finalizer thread, where a modal dialog would
block the finalizer. Its handler reports with dialogs disabled: the exception is logged and nothing is
shown. The `AppDomain` handler is fatal and keeps its dialog.

### Owner window

`CrashHandler.SetOwnerWindow(hwnd)` records the main window handle. The dialog uses it as the owner
so it appears over that window. A zero handle (the default, and what the Hub sets when its window
closes) means the MessageBox is unowned, as before. The owner is read when the dialog is shown, so a
stale handle after close is cleared by the caller and never used for a later report.

### Logging was never initialized

If `Log.Initialize` failed, did not run, or already shut down, `Log.Exception` falls back to the
safe trace helper. The report still reaches a debugger or trace listener. The dialog text reports
that the log path is unavailable instead of failing.

### Dialog in a non-interactive session

`showDialog` is a choice made by the host. Tools that run unattended pass false. The Hub passes
true. When true and no interactive desktop exists, `MessageBoxW` returns an error code or
immediately; it is not used for flow control. Closing the dialog cannot resume a process that is
already terminating.

### Handler lifetime

`Install` subscribes to `AppDomain.CurrentDomain.UnhandledException` and
`TaskScheduler.UnobservedTaskException`. Repeated installs update the tool id and dialog choice
without adding duplicate handlers. `Uninstall` removes both handlers and is safe to call when
nothing is installed. A handler that outlives its intended scope keeps reporting under the last
installed tool id.

### Fatal versus handled exceptions

`AppDomain.UnhandledException` is notification only. `Report` logs and optionally shows a
dialog, but it cannot mark the exception handled. The Hub's `Application.UnhandledException`
handler also deliberately leaves `Handled` false, so a fatal error still terminates after the
report is written.

## SettingsStore

### Missing file

A missing settings file is not an error. `Load` returns a fresh `T` with default values. The
directory is not created by a load.

### Corrupt or wrongly shaped JSON

Invalid JSON, a JSON null root, or a document whose shape does not match `T` is treated as
corruption. The original file is moved, never deleted, to
`<file>.bad-<yyyyMMddTHHmmssZ>` in the same directory. If a file with that exact name already
exists, a numeric suffix is added so the older corrupt copy is preserved. The original bytes are
unchanged by the move. `Load` then returns a fresh `T`.

### Many corrupt copies kept (CORE-3)

Each corrupt file is kept as `<file>.bad-*`, and a settings file that keeps corrupting would fill the
folder. After a file is moved aside, only the newest 5 `<file>.bad-*` files are kept and the oldest are
deleted first. Only names that match exactly what the store creates
(`<file>.bad-<yyyyMMddTHHmmssZ>` with an optional `-<n>` suffix) are counted or deleted; other files,
including `.tmp-*` and look-alike names, are left alone. A delete failure goes to the safe trace helper
and does not fail the load. Exactly 5 or fewer copies are all kept. When elevated, the delete goes through
a checked handle like every other elevated delete (see the elevated data folder section).

### Oversized file

`Load` checks the file length before allocating the read buffer. The documented cap is
`SettingsStore<T>.MaxFileBytes`, 1 MiB. A file larger than the cap is treated as corruption: it
is moved aside to `<file>.bad-<stamp>`, the original bytes and length are preserved, and a fresh
`T` is returned. The oversized content is never read into memory. The length check and the read
happen through one `FileStream` opened with `FileShare.Read`, so a writer cannot grow the file
between the check and the read.

### IO errors during load

Errors other than malformed JSON or an oversized file, such as a sharing violation, access
denial, or a failed move, are wrapped in an `IOException` that names the settings path and keeps
the original exception as the inner exception. They are not silently converted into defaults,
because doing so could hide a permissions problem and later overwrite a file the user cannot
read.

### Save after a failed load

When `Load` throws, the store remembers that the settings file could not be read. From then on,
`Save` on that same instance writes nothing: no temporary file, no move, and the user's bytes are
unchanged. It logs one WARN line for the first refused save, not one per call. The line goes to the log
file, and to the safe trace helper when there is no log file, because the user cannot see a refused save
in any other place. `Save` does not throw, so a save at close needs no change. It returns `false` when
nothing was written to disk: after a failed load, and when an elevated store keeps its values in memory
only. It returns `true` after the file was replaced. A dialog that saves a choice of the user must check the
result and say that the choice was not saved. The store does not load the file again by itself in `Save`:
the caller's values are defaults at that point, and they would replace the user's real settings.
The state clears when a later `Load` succeeds, and then `Save` writes again. A `Load` of a missing
file is a success, so it never blocks `Save`. A `Load` of corrupt JSON also succeeds: the file is
moved aside as described above and `Save` writes the defaults at the path. The state is per store
instance, and it applies to elevated stores too. Tests: `FailedLoadKeepsTheUnreadableFileAndBlocksSave`,
`RefusedSaveReturnsFalseAndIsWrittenToTheLogFile`, `SaveWritesAgainOnceALaterLoadSucceeds`,
`MissingFileLoadDoesNotBlockSave`, `MissingFileLoadAfterFailedLoadUnblocksSave`, and, for elevated stores,
`ElevatedSaveAfterAFailedLoadIsRefused` and `MemoryOnlySaveReturnsFalse`.

### Atomic save

`Save` creates the parent directory, serializes with the source-generated `JsonTypeInfo<T>`, and
writes to `<file>.tmp-<guid>` in the same directory. The stream is flushed to disk, closed, and
the temporary file is moved over the destination with overwrite enabled. Same-directory rename
keeps the replacement atomic on NTFS. A failure deletes the temporary file and rethrows. No
temporary file remains after success or after a handled failure.

### Process termination during save

A hard kill between creating the temporary file and the move can leave a `.tmp-<guid>` file.
Normal failures and normal exits clean it up. Leftover temporary files are ignored by `Load` and
are not treated as settings. Two processes saving at the same time do not corrupt the
destination, but the last successful move wins.

### Trimming and AOT

Only the supplied `JsonTypeInfo<T>` is used. There is no reflection-based serializer call, so
trimming and Native AOT cannot remove members that the serializer needs at runtime.

## SingleInstance

### Identity key construction

The instance key contains the tool id, a short hash of the current user's SID, a short hash of the
install folder (the full path of the application base directory, case-insensitive), the normalized
effective `AppPaths.BaseDirectory`, and the process integrity level. The effective root is normalized
the same way as the install folder, after `AppPaths` has applied its invalid, relative, flavor, and
elevation rules. Thus an unset root, an ignored relative value, and an explicit default root share one
scope when they resolve to the same directory. Two accepted data roots remain separate. Ship builds
running elevated scope the data directory they actually use, even if `BWC_DATA_ROOT` was inherited and
ignored. Copies installed in different folders, or runs with different effective data roots, never
forward to each other. If the SID cannot be read, the user name is hashed instead so creation still
succeeds. If the integrity level query fails, the token `unknown` is used. A failure to query the
integrity level never makes `Create` throw, and it cannot make two different integrity levels
share a pipe by accident beyond the explicit `unknown` fallback.

| ID | Failure case | Required result | Probe |
|----|--------------|-----------------|-------|
| SI4a | Unset `BWC_DATA_ROOT`, an ignored relative value, or the explicit effective default | Same install folder and effective data root produce the same instance name and scope hash | `SingleInstanceTests.EffectiveDefaultAndIgnoredRootsShareScope` |
| SI4b | Two different fully qualified roots accepted by `AppPaths` | Their scope hashes and instance names differ | `SingleInstanceTests.DifferentEffectiveRootsHaveDifferentScopesAndEquivalentRootsShare` |
| SI4c | An elevated ship process inherits a root that `AppPaths` ignores | It shares the per-user effective default scope with an unset root, not a hash of the ignored text | Source review only (the elevated check was not executed) |
| SI4d | Root normalization changes install-folder, user, integrity, or session boundaries | Install folder, SID, integrity level, and session remain independent identity inputs | Source review of `BuildIdentitySuffix` and the session-suffixed pipe name; existing pipe-name checks |

### Mutex ownership

The first instance creates the named mutex with initial ownership. A second instance opens the
same mutex, sees `createdNew == false`, and starts no server when the existing instance answers on the pipe
(see "Client integrity level and a squatted mutex"). Disposal releases the mutex only
when this object owns it and disposal happens on the creating thread, because Windows mutex
ownership is thread affine. Closing the handle from another thread still releases the kernel
object; it simply skips `ReleaseMutex` to avoid `ApplicationException`.

### Pipe protocol abuse

The server reads a four-byte little-endian length, rejects negative lengths and lengths above
64 KiB with `ArgumentException`, and only then allocates the payload. A client that announces a
larger message is disconnected without the server reading the announced bytes into memory. The
client rejects messages whose UTF-8 encoding exceeds 64 KiB before connecting. Zero-length
messages are legal and raise an empty string.

### Connection failures, timeouts, and named result

`TrySendMessage` connects with a three-second timeout and returns a named
`SingleInstanceSendResult`: `Sent`, `ServerUnavailable`, `TimedOut`, `AccessDenied`, `Disposed`, or
`Failed`. A missing or non-accepting server ends as `TimedOut`, a rejected ACL as `AccessDenied`,
and a broken pipe as `ServerUnavailable`. Every failure therefore has a name, throws no
exception, and has no retry loop of its own. `SendMessage` remains as a compatibility wrapper
that returns true only for `Sent`. The Hub retries its message three times with 200 ms gaps. A
server that is between accept iterations has a small window where a client waits inside
`Connect`; the timeout and retries cover it.

### Current-user-only client

The client always uses the local machine name `.` and the pipe name. It never tries the
global pipe namespace, a remote server name, or an impersonation token. The client also passes
`PipeOptions.CurrentUserOnly` (0.1.1 audit), so Windows refuses a server that another user owns:
the client checks the owner before it sends. The constructed name contains no path separators,
and the server and client both use the same identity suffix.

### Session-scoped pipe name (0.1.1 audit)

The pipe name ends with the id of the Windows session that created the instance, for example
`Bwc.<tool>.<identity suffix>.s<session id>`. The mutex keeps its own name. Two sessions of one
user therefore never share a pipe name, and a process in another session cannot take the name
that this session's server needs. Rows:

| ID | Case | Risk | Required result | Test |
|----|------|------|-----------------|------|
| SI1 | Second launch in the same session | Second copy runs | Activates the first; message delivered | `Second_Instance_Message_Reaches_First` (Bwc.Update.Tests) |
| SI2 | Client connects to a server owned by another user | Message to a squatter | Refused by the client (`CurrentUserOnly`); result `AccessDenied` | `Doc` (needs a second account) |
| SI3 | Two sessions of one user | Shared pipe, one session's activation lands in the other | Different pipe names; no cross-session delivery | `Doc` (needs a second session) |

### Accept loop backoff

A pipe name can be taken while the mutex says this process is first, for example when a stale
process still holds the pipe or another component uses the same name. Creating the server then
fails repeatedly. The accept loop applies exponential backoff from 50 ms to 1000 ms and stops
retrying when disposal cancels it. The loop therefore cannot spin at 100 percent CPU while the
name is unavailable. A client that connects and then disconnects without a complete message is
treated as an abnormal client: the server disposes that connection and waits 25 ms before
listening again, so a fast connect-disconnect stream cannot drive an unbounded tight loop.

### Server read timeout

After accepting a connection the server allows 1.5 seconds for the complete four-byte length and
payload. A client that connects and stalls is disconnected when the timeout expires. The next
client is accepted normally. The timeout uses a cancellable `WaitAsync` over the asynchronous
read, and the connection is disposed on every path, so an abandoned read cannot hold the pipe.

### Same-user ACL

The server uses `PipeOptions.CurrentUserOnly`, which asks Windows for a DACL that grants access
only to the current user SID. A different user cannot send activation messages even if it guesses
the pipe name. Because the key also includes the integrity level, a medium-integrity process and
an elevated high-integrity process of the same user use different instances rather than fighting
over one pipe.

### Client integrity level and a squatted mutex (AF7, CORE-2 and CORE-3)

The pipe ACL only separates users. A non-elevated process of the same user can compute the "high"
pipe name of an elevated tool and connect to it. The message can carry a `.reg` path, which opens the
import confirmation in the elevated window with no UAC prompt. After a client connects, the server
reads the client process id (`GetNamedPipeClientProcessId`), opens that process and reads its token
integrity level. `IntegrityPolicy.Accepts(serverLevel, clientLevel)` is the pure rule: a client below
the server's own level is refused, a client whose process or level cannot be read is refused, and a
client at the same level or higher is accepted. A server whose own level is unknown refuses every
client (fail closed). A refused client is disconnected, nothing is delivered, and one line is logged.
The client may still see `Sent` (the pipe is one way) or a broken pipe; the refusal is the server's decision.

The same user can also create the mutex name first, which made the real tool believe another instance
runs. When the mutex already exists, `Create` now connects to the pipe (no message) with the
three-second timeout. Only when the existing instance answers is this launch a later instance
(`IsFirstInstance` is false, and the caller sends its message and exits, as before). When nobody
answers, the launch starts as the first instance: it serves the pipe without owning the mutex, and
logs that the mutex was held without an answering instance. Disposal then does not release a mutex it
never owned.

The name can also be taken in a way that makes the mutex itself unusable: another kind of object (an
event, a semaphore) has the name, or a mutex with an access list that denies this user. `new Mutex` then
throws `WaitHandleCannotBeOpenedException` or `UnauthorizedAccessException`. That must not end the start
with a crash report. The launch goes on without a mutex, asks the pipe as above, and is the first instance
when nobody answers.

| ID | Case | Risk | Required result | Test |
|----|------|------|-----------------|------|
| SI-I1 | Client integrity level below the server's | Non-elevated process drives the elevated window | Refused: disconnected, no message delivered, one log line | `ClientBelowServerLevelIsRefusedAndNothingIsDelivered`, `Accepts_ClientBelowServer_IsRefused` |
| SI-I2 | Client process or level cannot be read | Unverifiable client treated as trusted | Refused | `ClientWithUnknownLevelIsRefused`, `Accepts_UnknownClient_IsRefused`, `Accepts_UnknownServer_IsRefused` |
| SI-I3 | Client at the same level, or higher | Legitimate second launch refused | Accepted and delivered, as today | `ClientAtOrAboveServerLevelIsAccepted`, `Accepts_ClientAtOrAboveServer_IsAccepted`, `MessageRoundTripsToTheFirstInstance` |
| SI-M1 | Mutex held by a process that serves no pipe | Real tool refuses to start | Starts as the first instance after the connect timeout; logs the held mutex | `MutexHeldWithoutAnswerDoesNotBlockTheStart` |
| SI-M2 | Real second instance (mutex held, pipe answers) | Two windows | Not first; message delivered; the caller exits | `MutexHeldWithoutAnswerDoesNotBlockTheStart` (third start), `MessageRoundTripsToTheFirstInstance` |
| SI-M3 | An event or a semaphore has the mutex name | The start ends in the crash report | Starts as the first instance without a mutex; logs a warning; a later launch finds the pipe and is a second instance | `NameTakenByAnEventDoesNotBlockTheStart` |
| SI-M4 | A mutex with the name denies this user | The start ends in the crash report | Same as SI-M3 | `MutexThatDeniesTheUserDoesNotBlockTheStart` |

### Dispose while accepting

`Dispose` cancels the accept loop, disposes the active server to break a pending
`WaitForConnectionAsync` or read, briefly waits for the loop, and then closes the mutex. It is
idempotent and every cleanup step is wrapped, so disposal cannot throw. If the loop does not
finish within the brief wait, the process can still exit because the loop runs on a background
task. A message handler that throws is caught and traced; it cannot kill the accept loop. A
retry delay is cancellable, so disposal does not wait for a full backoff interval.

### Accept attempts bound (replaces the CPU sample)

The old test sampled the process CPU time for 1.5 seconds and failed above 900 ms. JIT, GC, and other
threads of the test host count toward that number, so the test flaked without any loop defect. The
check now counts accept attempts. `SingleInstance.AcceptAttempts` (internal, visible to
`Bwc.Core.Tests`) increments once per attempt to create the server, successful or not.

The schedule is fixed by the constants: the first retry waits 50 ms, then 100, 200, 400, 800, and 1000
ms (capped). Attempts therefore fall at 0, 50, 150, 350, 750, and 1550 ms. In a 1.5 second window at most
five fall inside it, and one more can fall in with timer slack. The test allows seven and requires at least
two, so a loop that spins fails at once, and a loop that never retries fails too.

| ID | Case | Risk | Required result | Test |
|----|------|------|-----------------|------|
| SI-B1 | Pipe name held by another server for 1.5 s | Tight retry loop | At most seven attempts, at least two | `PipeNameTakenBacksOffTheAcceptLoop` |
| SI-B2 | Dispose while the loop is backing off | Attempts continue after disposal | The counter does not change after `Dispose` returns | `PipeNameTakenBacksOffTheAcceptLoop` |
| SI-B3 | Dispose while the loop is still running after the 2 s wait | Token disposed under a live loop | The cancellation source is disposed only after the loop task ends, through a continuation | Reviewed in code. A loop that exits on cancellation does not reach this path in a test |

### Dispose ordering of the cancellation source

`Dispose` waits up to 2 seconds for the accept task. Before this change it then disposed the
`CancellationTokenSource` whether or not the task had finished. A loop still running at that point would
keep using a token whose source was disposed. Now the source is disposed right away only when the task has
completed. Otherwise a continuation disposes it when the task ends, so no live loop sees a disposed source.

### Stale state after a crash

Named kernel objects disappear when the last handle closes. A crashed first instance releases its
mutex and pipe handles, so the next start becomes first. An abandoned mutex can only be observed
while another handle keeps the object alive; the next owner treats it as a normal mutex and
proceeds.

## Hub startup wiring

### Logger failure

`Log.Initialize("hub")` runs before any window exists. A failed log directory does not prevent
startup; messages go to the safe trace helper. The crash handler is installed immediately after
logging.

### Second instance

After setting the AppUserModelID the Hub acquires the single-instance key. A second instance
sends `activate`, or `update-result:<code>` when the update helper started it, up to three times,
disposes its own instance object, and calls `Exit` without creating a window. The first instance receives the message on the thread pool, marshals it with
`DispatcherQueue.TryEnqueue`, activates the window, and restores it if it is minimized. Unknown
messages are ignored.

### Settings load and save failures

Window bounds are loaded from `AppPaths.SettingsFile("hub")` using the source-generated
`HubSettingsContext`. A corrupt file is moved aside by `SettingsStore`; an IO error is logged and
the Hub opens with default bounds. Saving during `AppWindow.Closing` is best effort. A window
that is closed while it is minimized saves its last normal rectangle. A failed save is logged and
does not block the close.

### Bounds off screen or too small

Restored bounds are clamped to the work area of the display that contains the window, or of the
nearest display when none does. The width is at least 420 and the height at least 160 times the
Windows text size, and both are at most the work area size. X
and Y are clamped so the window remains fully visible. A work area smaller than the minimum size
wins over the minimum, which avoids an invalid rectangle. The defaults are used if the display
cannot be queried.

### Fatal exceptions

The Hub subscribes to `Application.UnhandledException` and reports through `CrashHandler`.
`Handled` is not set, so the process still terminates after the log entry and optional dialog.
The existing launcher rows, automation ids, and merged resource dictionaries are unchanged.

## Fire-and-forget tasks

### Faulted task that nobody awaits (CORE-4)

A call that returns a `Task` and is started without `await` drops its exception: nothing observes
the task, so the fault reaches `TaskScheduler.UnobservedTaskException` only at a later garbage
collection, with no entry naming the operation that failed. `TaskExtensions.Forget(context)`
attaches a continuation that runs on every outcome. A faulted task logs one ERROR entry through
`Log.Exception` with the context text and the exception type and message, and the continuation then
ends, so the fault counts as observed. A cancelled task and a completed task log nothing. A task
that faults after the call returns is logged when it faults. A null context is logged as
`unnamed task` instead of failing. The continuation itself never throws: the logging call is
guarded, so a logger failure falls back to the safe trace helper and cannot become a new unobserved
fault. A null task is a programming error at the call site and throws `ArgumentNullException`
immediately, before anything is started.

## Verification

`tests/Bwc.Core.Tests` covers path validation, log writing, rolling, retention, failed
initialization, relative log directory fallback, throwing trace listeners, settings round trips,
corrupt file preservation, oversized file rejection without a large allocation, temporary file
cleanup, single instance behavior, message size rejection, named send results, disposal and
recreation, pipe-name conflict backoff with a bound on the attempts, server read timeout, abnormal
client disconnects, and crash report logging after shutdown. The tests use a per-run temporary
folder and unique tool ids, and they clean up files, pipes, and mutexes. Release builds with
`-p:Platform=ARM64` must have zero warnings.
