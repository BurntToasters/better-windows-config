# Native Service Control Manager failure modes

This inventory covers the local and remote Windows SCM adapter and its sole native writer. The
public `ServiceManager` keeps argument validation and policy evaluation in front of native calls.
Native calls are synchronous, receive the caller's cancellation token, and preserve the Win32 error
code in `ScmException`.

## A. Handle and query failures

- **A1. SCM open failure is reported as an empty list.** A failed `OpenSCManagerW` or service
  enumeration is reported with the failing operation and captured Win32 code. Enumeration is not
  converted to an empty result.
- **A2. One service query blocks browsing.** Enumeration data is returned as a snapshot. Status,
  configuration, recovery, and dependent queries open the requested service with only the access
  bits needed for that query. A missing or inaccessible service reports its own error and does not
  invalidate a previously returned list or later query.
- **A3. A handle leaks or closes the wrong native object.** SCM and service handles use safe handles,
  with `CloseServiceHandle` as their only release path. Partial opens and exceptions still release
  every acquired handle.
- **A4. `GetLastError` is read after another native call.** Each failed Win32 call captures its
  error immediately before cleanup, formatting, or another P/Invoke can overwrite it.
- **A5. Cancellation is ignored or misreported.** A pre-cancelled token is checked before every
  native dispatch and during buffer retries. Cancellation remains `OperationCanceledException`;
  it is not wrapped as `ScmException`. A synchronous Win32 call already in flight cannot be
  interrupted, so cancellation is observed again as soon as it returns.
- **A6. Driver services appear in the Services list.** Enumeration requests only
  `SERVICE_WIN32` (own-process and shared-process) services. Kernel and file-system drivers are not
  included in the public Services snapshot.
- **A7. One missing localized description hides otherwise readable service details.** The base
  configuration, start mode, account, dependencies, triggers, and status remain readable when the
  description query fails because a service MUI resource is absent (`ERROR_FILE_NOT_FOUND` or
  `ERROR_MUI_FILE_NOT_FOUND`). That optional description becomes empty. Access-denied and other
  description failures remain explicit.

## B. Native buffers and projections

- **B1. A size race truncates the result.** Variable-size enumeration and `QueryServiceConfig2W`
  calls retry when Windows reports an insufficient buffer. Returned byte counts, retry counts, and
  allocation sizes are bounded; arithmetic overflow and non-progressing sizes fail explicitly.
- **B2. Native pointers escape their buffer.** Every structure, pointer, string, array count, and
  variable-length payload is checked against the returned buffer range before it is read. Returned
  records contain managed copies only.
- **B3. UTF-16 and multi-string termination are malformed.** Null pointers map to the contract's
  empty or nullable value as appropriate. A non-null dependency multi-string is parsed through its
  double terminator, preserving order and group dependency markers. Missing terminators and
  out-of-range pointers fail the affected query instead of reading beyond the allocation.
- **B4. Configuration is incomplete or shifted.** Start type and service status values are mapped
  explicitly. Delayed start, description, triggers and their data, recovery actions, reset period,
  reboot message, command, and the non-crash failure flag are read from their corresponding
  configuration levels without silently dropping fields.
- **B5. Unknown native enum values become valid unrelated options.** Unknown status and start
  values map to the contract's explicit `Unknown` values. Trigger type, trigger action, and trigger
  data type remain raw numbers. Native recovery action type 4 is the Windows-owned restart action;
  it is preserved in the model, fake, and native projection for round trips, but is not a new
  user-selectable action. Other unknown recovery actions fail the service's recovery query with
  invalid-data instead of becoming a different recovery action.
- **B6. Null means clear when Windows means preserve.** A null `ChangeServiceConfigW` field means
  that field is unchanged. A null `ChangeServiceConfig2W` information pointer means that information
  level is unchanged. In a supplied failure-actions structure, null reboot-message and command
  pointers leave their stored values unchanged, while empty strings clear those values. An action
  count of zero clears the reset period and action list only when the array pointer is non-null. The
  backend sends explicit empty strings and a non-null sentinel pointer for full replacement. Empty
  dependencies read as an empty list. The backend does not expose unmodeled path or service-install
  configuration changes.
- **B7. Account password is cleared when the caller means unchanged.**
  `PasswordIsSpecified=false` passes a null pointer to `ChangeServiceConfigW`, preserving the
  current password; a specified empty value passes an empty string. Managed and virtual service
  accounts require a null password pointer. The writer sends what the caller says and has no rule of
  its own for LocalSystem, LocalService and NetworkService. Microsoft documents an empty string for
  them. The Log On page does not specify a password, so Windows gets a null pointer, and it accepts a
  new account name with one (elevated run of 2026-12-25). Password memory is transient, redacted in
  both flavors, and never retained by the manager, fake, journal, or error.

## C. Writes and account handling

- **C1. A mutation bypasses `ServiceManager` policy.** The native writer checks the manager-issued
  ticket for every start, control, configuration, recovery, and logon-right operation. No other
  production source calls native SCM mutation APIs or LSA account-right APIs.
- **C2. A write proceeds after cancellation or invalid input.** The writer validates its ticket,
  arguments, enums, durations, arrays, and cancellation token before dispatch. It checks cancellation
  between the independent calls needed for an update and reports a partial failure if an earlier
  native call succeeded before a later call failed or cancellation was observed.
- **C3. A partial update is reported as complete.** Multi-call configuration updates stop at the
  first failure and report which native phase failed. Applied state is read back after a successful
  update where the operation is composed of more than one native change; readback failure is
  reported rather than hidden.
- **C4. Account password is retained or exposed.** Password characters are copied into a temporary
  unmanaged buffer only for the `ChangeServiceConfigW` call, never included in a record,
  exception, `ToString`, or journal, and the temporary buffer is cleared after dispatch. No
  password is retained by the manager or backend.
- **C5. Logon-right flow changes a remote or arbitrary account.** The local logon-right operation
  accepts only the service manager's local target, resolves the requested account to a SID, and
  assigns only `SeServiceLogonRight`. The E2E sandbox always refuses the grant. No credential is
  requested or retained by the LSA call.
- **C6. Generic execution changes a service indirectly.** The writer has no service creation,
  deletion, binary-path, registry, command, or arbitrary native execution operation. Recovery
  command data is only a service recovery setting.
- **C7. E2E native writes gain an arbitrary target or open policy.** The E2E native factory takes
  only a validated run ID, always selects the local SCM, and constructs `SandboxScmWritePolicy`
  internally. The local read-only factory uses `DenyAllScmWritePolicy`; callers cannot replace its
  policy or select a target.
- **C8. A new LSA account has no right object.** The fixed local service-logon-right operation opens
  policy with both `POLICY_LOOKUP_NAMES` and `POLICY_CREATE_ACCOUNT` so it can grant only the
  requested `SeServiceLogonRight` for a SID that does not yet have an LSA account object. It does
  not enable privileges or change the caller's token.
- **C9. A local-machine account prefix fails the SID lookup.** An account typed as `.\user` makes
  `LookupAccountNameW` fail because `.` is not a name it resolves. `ResolveLookupName` rewrites a
  leading `.\` to the local machine name before the lookup. The account name kept for the service
  write and any message stays the spelling the user typed.
- **C10. Windows stores another spelling of the account and the write looks failed.** Windows stores
  `COMPUTER\Guest` as `.\Guest` (elevated run of 2026-12-25). A text comparison after the write then
  reports a partial update with error 13, although the account was changed, and the caller does not go
  on to the logon right. The names are equal when their text is equal after `.\` is replaced by the
  computer name, or when both resolve to the same SID. Ways this can go wrong:
  - Another account is taken for the same one, for example a domain user with the name of a local user.
    The computer or domain part is always compared, only `.` stands for the computer.
  - The names of the LocalSystem account (`LocalSystem`, `.\LocalSystem`, `COMPUTER\LocalSystem`,
    `NT AUTHORITY\SYSTEM`) are not equal, because Windows cannot resolve the first three to a SID.
  - A name that cannot be resolved is taken as equal. It is not: the partial update is reported.
  - The lookup asks this computer about an account of another computer. It asks the target.
  - The lookup slows down or fails a write whose text is already equal. It is not made then.
- **C11. The logon right is added for an account that does not need it.** LocalSystem, LocalService and
  NetworkService (S-1-5-18, 19, 20) and virtual accounts (S-1-5-80-*) log on without an entry of their
  own. They can be typed in several spellings and in the language of Windows, so the decision is made by
  SID. `NT SERVICE\name` counts by its prefix, because Windows cannot resolve it for a service that does
  not exist yet. A name that cannot be resolved needs the right, so that the caller still makes the
  grant call and shows its lookup error.
- **C12. A user without the right to change a service can edit and then only gets error 5.**
  `CanChangeConfiguration` opens the service with `SERVICE_CHANGE_CONFIG` and closes it again. Nothing is
  written. Error 5 for the service means no. Every other error, and error 5 from opening the service
  manager, is reported, because it says nothing about this service.

## D. Native read-only checks

`NativeReadOnlyTests` opens the machine SCM through the fixed local read-only factory, checks real
service snapshots against an independent local `Win32_Service` query, checks status and
configuration, and reads recovery data. Trigger and native-only recovery action checks use services
that expose those settings on the host rather than assuming a particular service exists. It attempts
a dependent query and verifies that an access-denied result remains local to that service by querying
status again. It also checks the original error code for a nonexistent service. It does not control
or reconfigure a service, register a fixture, or require elevation. The test report is retained under
the requested SCM test-results directory.

- **D1. A comparison passes with no service checked.** The optional-description test skips each named
  service that is absent from the host. When none of them exists, the test must fail rather than pass
  with zero assertions.
- **D2. The CIM comparison races a service state change.** A service that starts, stops, or is
  created between the `Win32_Service` read and a single native snapshot makes the name comparison
  fail or pass by timing. The test takes a native snapshot before and after the CIM read, compares
  only services whose native state did not change between them, and fails when none remain.
- **D3. A test category implies a filter that does not exist.** `E2EOnly` is attached to read-only
  tests, but this project's runner selects tests only by the Elevated and ReleaseGate categories. The
  label misleads a reader into thinking these tests run only in the E2E flavor.
