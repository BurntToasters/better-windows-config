# Service Control Manager engine failure modes

This inventory covers the `Bwc.Scm` public contract, write policies, and the static write guard. The
engine is synchronous and every public operation accepts a `CancellationToken`; the Services view runs
calls on a worker thread. The selected computer and service name are explicit inputs to the engine.
The UI owns presentation, confirmation, and display strings.

## A. Read operations and snapshots

- **A1. Enumeration fails globally.** Opening the selected SCM or enumerating services can fail. The
  engine reports the original Win32 code and operation through `ScmException`; it does not turn a
  failed enumeration into an empty list.
- **A2. One service cannot be queried.** A service may disappear or deny access after enumeration.
  Status and configuration requests report that service's error without poisoning later requests or
  the caller's already returned enumeration snapshot.
- **A3. Enumeration data is mistaken for live state.** A returned service record is a snapshot. A
  caller that needs current status or configuration requests it separately for that service.
- **A4. Configuration leaks unrequested or secret data.** Configuration contains only the service
  fields in the contract: executable path, account, dependencies, description, start mode, delayed
  start, trigger information, and the interact-with-desktop setting. A read record never contains an
  account password. Password input is transient and must not be copied into records, settings,
  exception messages, test seeds, or journals.
- **A5. Interactive desktop setting is lost.** Configuration reads expose whether the service is
  configured to interact with the desktop. An account-change request can explicitly set or preserve
  that bit; omitting the optional update keeps existing callers from accidentally clearing it.
- **A6. Recovery actions are reordered or dropped.** Recovery reads and changes preserve action
  order, reset period, command, reboot message, and the non-crash failure flag. Unknown action kinds
  must not silently become another action.
- **A7. Invalid or empty identities reach native code.** Null, empty, whitespace-only, or malformed
  service names and computer targets are rejected before dispatch. Service names are not display
  names. The application surface does not install arbitrary services or accept a service binary
  path change.
- **A8. Data escapes its target computer.** Every result belongs to the computer and request that
  produced it. Changing computers cancels prior work; a late result must not be applied to the new
  computer's view.

## B. Cancellation and control operations

- **B1. Cancellation before dispatch is ignored.** Every operation observes an already-cancelled
  token before native dispatch and throws `OperationCanceledException` without starting a control or
  configuration mutation.
- **B2. Cancellation is misreported as an SCM error.** Cancellation remains
  `OperationCanceledException`; it is not wrapped in `ScmException` and does not fabricate a Win32
  code.
- **B3. Cancellation is assumed to undo an accepted control.** Windows may accept Start, Stop,
  Pause, or Continue before cancellation is observed. The engine stops polling and reports
  cancellation, but does not claim that the accepted control was recalled or roll it back.
- **B4. Pending state does not converge.** A control may remain pending until the operation limit, or
  the service may end with an exit code. The operation reports its Win32 operation and preserves both
  service exit codes. The wait hint only sets how often the state is read, see section H.
- **B5. Control is sent to the wrong state or service.** The requested target state and service
  identity are checked during polling. A status of a different service or a stale computer does not
  satisfy the operation. Any state other than the requested one keeps the operation waiting, except a
  state from which the service cannot reach it: Stopped while waiting for Running or Paused, and
  Paused after a Start.
- **B6. Restart is treated as an indivisible native command.** Restart is Stop followed by Start
  with state verification between phases. Failure or cancellation after Stop may leave the service
  stopped and is reported without pretending the sequence was atomic. The engine has no restart of its
  own: the caller sends both, because the dependents stop before and start after.

## C. Write policy and sandbox boundaries

- **C1. A mutation skips policy evaluation.** Every ServiceManager mutation must call its write
  policy before native dispatch. Reads do not invoke a write policy. No other production class is a
  public manager or a native writer.
- **C2. DenyAll allows a mutation.** `DenyAllScmWritePolicy` refuses every write with the policy's
  own `ScmException` and access-denied Win32 code. It does not depend on machine elevation.
- **C3. Shipping changes effective permissions.** Shipping policy relies on the caller's current
  Windows permissions. It never enables privileges, elevates, prompts for elevation, or retries
  with another identity.
- **C4. Sandbox accepts a remote target.** `SandboxScmWritePolicy` is compiled only in the E2E
  flavor. It accepts only local-computer spellings and refuses any remote computer before dispatch.
- **C5. Sandbox accepts a service from another run.** A sandbox write is allowed only for a service
  name matching `BwcE2E-<current-run-id>-<decimal-sequence>` in the current run. A prefix match,
  another run ID, malformed sequence, suffix, trailing newline, non-ASCII digit, or unowned service
  is refused. Both the run ID and full service name use whole-string ASCII patterns.
- **C6. Sandbox grants Log On As A Service.** Granting an account logon right is always refused by
  the sandbox, including for a correctly named fixture service. It is never included as an allowed
  sandbox operation.
- **C7. Sandbox leaks into ship.** The fake backend and sandbox policy are absent from the ship
  compilation. A source-only E2E seam, environment switch, or conditional that defaults open is not
  sufficient isolation.
- **C8. A service binary path is changed indirectly.** The application write request has no service
  binary path field and has no service-install operation. Read-only configuration may report that
  path; changing recovery command data is a separate, explicitly requested recovery setting.
- **C9. An account password is retained or emitted.** A password is only an in-memory input to one
  account change. It is never serialized, placed in exception text, included in `ToString`, or
  recorded by the fake journal. Sandbox policy denial happens before a password can reach native
  dispatch.
- **C10. A policy denial is hidden.** A denied write is returned to the caller with its own
  operation and Win32 code. It is not translated to success or a generic service-state result.

## D. Static SCM writer guard

`scripts/check-scm-writer.js` scans production and test source under `src/`, `tests/`, `tools/`, and
`scripts/`. It skips generated `bin/`, `obj/`, and `node_modules/` trees. The only production source
allowed to name or issue SCM mutations is `src/Bwc.Scm/Native/ScmWriter.cs`, which must require a
ticket creatable only by `ServiceManager`. Three test files have counted exceptions. In
`tests/Bwc.Scm.TestService/Program.cs` the test service reports its own state through one
`SetServiceStatus` call and its native declaration. In `tests/Bwc.E2E/Services/RealScmSandbox.cs`,
the owned-service creation and verified cleanup methods each have one permitted native call.
`RealScmNativeMethods.cs` in the same folder contains the matching create and delete declarations.
The scanner checks the containing method and count for each exception.

- **D1. Managed SCM write bypass.** ServiceController mutation methods, service install/uninstall
  methods, or other managed service mutation APIs appear outside the writer. The guard reports the
  source path and rule.
- **D2. Native mutation bypass.** SCM-changing P/Invoke names, generated native method declarations,
  or exact EntryPoint strings appear outside the writer. The guard recognizes common A/W/Ex suffixes
  and `NativeMethods.txt` declarations.
- **D3. SCM registry bypass.** A managed C# or PowerShell registry write appears in a file that
  names the `SYSTEM\CurrentControlSet\Services` store. This guard checks those service-specific
  paths and operations. Native registry write APIs are checked throughout the repository by
  `scripts/check-registry-writer.js`; that checker owns universal native registry API detection.
  Service configuration is never edited by writing the SCM's registry keys directly.
- **D4. Alternative native interface bypass.** LSA account-right grant APIs, WMI service mutations,
  and command-line service management writes appear outside the single writer. The fixture
  allowances cover only the status, create and delete calls and declarations described above.
- **D5. Source hides an operation in comments or prose.** Comments and non-code string contents are
  stripped before code matching; exact native EntryPoint literals and native method list entries
  remain detectable.
- **D6. Writer calls from another production file.** A test of file names alone would miss a helper
  that invokes the writer. Code outside `ServiceManager` cannot construct the writer ticket, and the
  static guard rejects native mutation names outside the writer file.
- **D7. Checker pattern is broken or overbroad.** `--self-test` builds a temporary source tree with
  one violation for every rule family, plus permitted writer calls, safe reads, comments, prose, and
  similarly named non-mutating APIs. It requires exactly the expected findings and cleans up the
  temporary tree.
- **D8. Test fixture allowance expands.** Any future exception is an exact file path and a reason
  tied to an owned current-run fixture. No directory-wide test exemption is accepted.
- **D9. A service utility launch hides its operation in a `ProcessStartInfo` binding.** A scan that
  only examines text immediately following the executable literal can miss C# that assigns
  `FileName` and `Arguments` on separate statements, or mistake a query on another object for
  authorization. Track each process-start object independently; accept only a statically proven
  read-only `sc` verb and report unknown or mutating operations. Inert checker fixtures cover direct
  queries, split assignments, unrelated launches, and a query object beside an unsafe object.
- **D10. A later assignment or expression branch hides an unsafe `sc` operation.** Checking only
  the last `Arguments` value can miss a launch made before a later reassignment, and accepting the
  first string in a conditional or interpolated expression can overlook another first token. Retain
  every operation assigned to the same process-start object and prove the first token across the
  complete expression; otherwise report it. Inert fixtures cover reassignment, conditional and
  interpolated arguments, plus a query whose dynamic service name follows a literal delimiter.

## E. Static guard limits

The guard is a source scan, not a proof against reflection, dynamically assembled API names, native
code in third-party binaries, generated code outside the scanned roots, or an unrecognized wrapper
around a native API. The access boundary is also enforced in code: one internal native writer,
private construction ticket, and policy evaluation in the sole `ServiceManager`. The checker
self-test and source review cover the known API families. The fake contract checks write policy
and service operations using seeded data. A separate elevated contract exercises an owned fixture.
Its execution status is tracked in the [Services parity audit](../parity/services-audit.md).

## F. E2E fake and operation evidence

- **F1. E2E fake leaks into shipping code.** The fake backend, seed loader, journal writer, sandbox
  policy, and E2E construction seams exist only in the `BWC_E2E` compilation. Shipping cannot select
  the fake through environment variables, reflection-friendly public factories, or a fallback path.
- **F2. A malformed seed is partly trusted.** The E2E seed is parsed as one document. If it is
  malformed, invalid, or cannot be read, the fake exposes an empty service set and all writes are
  denied; it does not retain a valid prefix, continue with defaults, or fall through to a real SCM.
- **F3. Fake data crosses a target or run boundary.** Seeded remote-computer data is visible only to
  a manager explicitly constructed for that target. Sandbox writes require the current run's full
  service-name pattern and local-computer target; similarly prefixed names, another run, invalid
  suffixes, and non-ASCII digits do not dispatch.
- **F4. Journal or projection retains a credential.** The journal records observable operation
  inputs and results without password characters, credential-bearing request objects, or seed
  internals. Configuration projections never contain a password, and rendering account-change
  input for diagnostics redacts it.
- **F5. Journal output is not repeatable evidence.** Each fake call is one complete JSON-lines record;
  concurrent calls cannot interleave records. If the journal cannot accept a record, the fake does
  not execute that operation, so a successful mutation cannot be missing from its evidence.
- **F6. A rejected write reaches the fake backend.** `ServiceManager` validates identities and
  observes cancellation, then evaluates policy before backend dispatch. A policy denial preserves
  its own operation and access-denied code and has no fake journal entry or state change.
- **F7. A timed-out or cancelled operation is reported as success.** The runner distinguishes target
  convergence, timeout, and cancellation. A cancelled accepted control is not claimed to be undone;
  restart reports a failed or cancelled Stop phase before attempting Start. The operation limit is
  125 seconds. Microsoft documents that value for a stop from the classic Services console ("Service
  Control Handler Function"). The time that classic waits for a start, a pause or a resume is not
  captured (BEH-001), so the same limit is used for them. The poll interval is a tenth of the wait
  hint, at least 50 ms and at most one second. A service that gives no hint is read every 100 ms.
- **F8. Shared contract tests encode a fake's fixture values.** Assertions about status,
  configuration, accepted controls, recovery actions, and dependency names come from the fixture contract. The same
  inherited suite can then validate the E2E fake and a safely staged real service without assuming
  a particular account, executable path, desktop bit, or recovery setup.
- **F9. A wrong JSON value kind escapes fail-closed seed loading.** Numeric fields are checked for
  JSON number kind before numeric conversion. A string, boolean, object, or array where a number is
  required invalidates the entire seed, exposes no services, and selects DenyAll.
- **F10. Concurrent fake controls both accept the same initial state.** Each backend action is
  serialized together with its journal append and status refresh. Poll delays remain outside that
  lock, and cancellation is rechecked before dispatch after waiting for the lock.
- **F11. Shipping metadata hides an E2E string from the isolation check.** The ship-flavor check
  searches the compiled assembly as UTF-8 and UTF-16LE, which covers ordinary strings and .NET's
  UTF-16 user-string metadata.

## G. Configuration round trips and dependents

- **G1. A configuration change is accepted but not read back.** Start mode, delayed automatic start,
  and recovery action count, delays, and reset period are each changed and then read back equal. The
  shared contract runs these on the fake and on the owned real service. A change that writes another
  value, or a case that never reads it back, passes without evidence. Each case restores the original
  value in a `finally` block, because the real fixture refuses to delete a service whose start mode
  changed.
- **G2. A configuration change clears a field it was not asked to change.** A start-mode change keeps
  the description, display name, binary path, dependencies, and desktop bit. An account change with no
  password keeps the desktop bit when the desktop option is omitted and does not treat the omitted
  password as an empty one. The account case runs only on the fake, because the owned real service
  cannot change account safely in this fixture; its name says so.
- **G3. A dependent query returns only direct dependents.** `GetDependents` returns every direct and
  indirect dependent, as the native `EnumDependentServices` call does for all service states. A
  dependency chain that drops its last link yields an incomplete stop plan or Services page tree.
- **G4. A dependent query repeats a service or loops.** A service reachable through two dependency
  paths appears once. A dependency cycle terminates and never returns the queried service itself.
- **G5. A caller takes the dependent list for a stop order.** The native back end sorts the list by
  display name, as the enumeration does. Until 0.4.2 the fake listed each dependent before the
  services it depends on, and a test asserted that. A caller that relied on it would have passed on
  the fake and failed on Windows with error 1051. Both back ends now sort by display name, and the
  test asserts that. A caller that stops dependents builds its own order from the dependencies.
- **G6. Writing the same start mode again is reported as a partial update.** Windows ignores the
  delayed flag of a service that does not start automatically, but keeps it. Several Windows services
  are Manual with the flag set. A change that names the start mode the service already has must leave
  the flag alone and must not expect it to be cleared. A real change to another mode clears it, as
  before. The native writer and the fake use the same rule.

## H. Services that are slow, silent or change by themselves

Microsoft documents that `ControlService` and `QueryServiceStatusEx` return the status that the service
reported last, that `StartServiceW` itself sets Start Pending with checkpoint 0 and a wait hint of two
seconds, and that a service may leave both values at 0. Every .NET service does (`ServiceBase`).

- **H1. A service without a wait hint is given up.** The service reports hint 0 and a checkpoint that
  never moves, and needs longer than a second. The operation must wait for the state, not report error
  1053 while the service stops or starts normally. This covers Stop, Start, Pause and Resume.
- **H2. Restart leaves such a service stopped.** The Stop phase fails too early, so Start is never sent.
- **H3. The hint or the checkpoint moves the limit.** A short hint must not end the wait before the
  operation limit, and a checkpoint that keeps moving must not extend it. A service that hangs ends
  with error 1053 at the limit, not earlier and not much later. Cancel works at any time before.
- **H4. The accepted control is not visible yet.** The control handler returns before the service
  reports its pending state, so the first reads still say Running (or Paused for Resume). That is not
  error 1061. The operation goes on until the state changes or the limit is reached.
- **H5. The service ends while it should start, pause or resume.** The wait ends at once with the exit
  codes that the service reported. A service that is in Stop Pending on the way there is read until it
  is Stopped, or its exit code would be lost.
- **H6. "Started and then stopped" looks like an error of the user.** A service that has nothing to do
  ends with exit code 0. Error 1062 ("The service has not been started") is not the cause. The caller
  must be able to tell this case from a real failure, without reading the text of an exception.
- **H7. A service-specific code is lost or invented.** Error 1066 says only that the service has a code
  of its own. `ScmException` carries both codes. The service-specific code counts only when the Win32
  code is 1066, as Microsoft documents. A stale number beside exit code 0 is not a failure.
- **H8. A dependent is already stopping or stops by itself.** A stop plan can hold a service that is in
  Stop Pending, or that stops between the plan and its turn. Sending Stop then gives error 1061 or
  1062, although the goal is reached. The engine offers a wait for the end of any pending state
  and a stop that accepts a service which is already on its way.
- **H9. The wait for a stable state never ends or writes.** It has the same limit, reports error 1053,
  observes cancellation, and sends no control. A service that disappears gives its own error 1060.
- **H10. A stop that accepts a stopped service hides a real failure.** Only error 1061 and 1062 from the
  control are not reported at once. The state is read again: Stopped is the goal, and a service that
  still runs gets the control again until the limit. Every other error is reported.
- **H11. A service refuses after it accepted.** It reports the pending state and then its old state again.
  This must end with error 1061 at once and not after two minutes. The old state counts only after the
  expected pending state was seen, or H4 comes back.

## I. What the fake must be able to show

The fake is the only back end of the GUI tests. A state it cannot produce is a state no test can see.
Every option is off when a seed does not name it, and the default stays as it was.

- **I1. The seed cannot say "no hint".** `waitHintMs: 0` was read as one second. It reports 0, and
  `fixedCheckpoint` keeps the checkpoint at 0 during the whole transition.
- **I2. A control is always visible at once.** `reportDelayMs` keeps the state from before a Stop, Pause
  or Continue for that time. Start is not affected, because Windows sets Start Pending itself.
- **I3. No service changes without a control.** `changesItself` names a state and a time. The time counts
  from the first dependent query that lists the service, because a stop plan is built with that query. A
  time from the start of the app would depend on how fast the app opens.
- **I4. Accepted controls do not follow the state.** A stopped, starting or stopping service accepts
  nothing. The table in the documentation of `ControlService` gives the errors: 1062 for Stopped, 1061
  for Stop Pending, and 1061 for Pause and Continue in Start Pending.
- **I5. A service-specific exit code arrives without error 1066.** Windows ignores such a code. The fake
  reports 1066 with it, and `endsOnStart` ends a start with exit code 0.
- **I6. Start leaves the prerequisites stopped.** Windows starts them first. A disabled or failing one
  gives error 1068, a missing one 1075. A load order group (`+name`) is not a service.
- **I7. An account is always accepted and kept as typed.** Windows stores an account of the computer
  itself as `.\name`. `unknownAccounts` lists names that give error 1057.
- **I8. A write is never applied in part.** `partialUpdateError` applies the first native call of a
  configuration or recovery change and fails the second with that code and the native operation names.
- **I9. The right to change a service cannot be missing.** `changeDenied` refuses configuration and
  recovery writes and answers the question whether they are possible, while Start and Stop still work.
- **I10. The logon right is never granted.** `grantLogonRight` lets the grant through to the fake for
  that seeded service. The name and computer rules of the sandbox still apply, and the native E2E
  manager still refuses every grant.
- **I11. A computer always answers at once.** `enumerateMs` of a remote computer delays its service list
  and does not react to cancellation, like the native call.
- **I12. No service goes back to its old state.** `refuses` lists the controls that end that way.
- **I13. A wrong option value is ignored.** Every option is checked like the others: a wrong kind, a
  negative number or an unknown state makes the whole seed invalid.
