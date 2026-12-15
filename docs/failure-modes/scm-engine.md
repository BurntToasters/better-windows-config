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
- **B4. Pending state does not converge.** A control may remain pending, time out, stop progressing,
  or fail with a service exit code. Polling uses wait hints and checkpoints; the operation reports
  its Win32 operation and preserves both service exit codes. Time budgets remain tied to oracle
  BEH-001 until captured.
- **B5. Control is sent to the wrong state or service.** The requested target state and service
  identity are checked during polling. A status transition for a different service, an unrelated
  state, or a stale computer does not satisfy the operation.
- **B6. Restart is treated as an indivisible native command.** Restart is Stop followed by Start
  with state verification between phases. Failure or cancellation after Stop may leave the service
  stopped and is reported without pretending the sequence was atomic.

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
  restart reports a failed or cancelled Stop phase before attempting Start. Until BEH-001 is
  captured, the operation cap is a provisional two minutes, the fallback wait hint is one second,
  and the wait-hint/10 poll interval is clamped to 50 ms through one second. These values are not
  classic-parity claims and must be replaced or confirmed by the live capture.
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
  paths appears once. A dependency cycle terminates and never returns the queried service itself. The
  list places each dependent before the services it depends on.
