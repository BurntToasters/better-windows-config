# Real SCM fixture failure modes

The elevated real-SCM contract fixture owns only local, run-prefixed test services. It is not a
general service installer. The service contract suite runs only from the E2E flavor with the
`Elevated` category. The fixture never launches a process itself; the SCM launches the one fixed,
self-contained `BwcScmTestService.exe` staged in a protected directory, under
`NT AUTHORITY\LocalService`. The executable is built from the runner's already-trusted checkout;
the fixture protects the staged copy and its manifest against later weaker writers, but does not
claim to authenticate an untrusted source checkout.

## Failure modes

| ID | Failure | Required response |
| --- | --- | --- |
| SF-001 | The caller supplies a malformed run id, RID, service name, executable, command, credential, remote computer, or arbitrary service arguments. | Do not expose those values as fixture inputs. Validate the run id and RID, derive every service name from the run id and a fixed sequence, and use fixed typed fixture behaviors. Open only the local SCM. |
| SF-002 | The fixed source executable or any staging ancestor is missing, a reparse point, writable by a weaker principal, or cannot be inspected. | Refuse before SCM writes. Copy only the fixed published executable from the trusted runner checkout into the exact protected staging root. Apply and verify a protected DACL on the run directory and executable; only SYSTEM and Administrators may write or replace them, while `LocalService` receives read and execute only. |
| SF-003 | The staged executable changes, its canonical path differs from the recorded path, or its arguments do not name the one exact fixture service. | Refuse to start, stop, or delete that service. Verify the complete canonical image path and exact service-name argument against the protected owned manifest before any control or deletion. |
| SF-004 | A fixture name already exists before the fixture creates it, or service creation fails partway through the fixed set. | Treat an existing name as ambiguous. Track only successful `CreateServiceW` results in memory and the protected manifest. On setup failure, independently attempt cleanup only for services confirmed created by this setup; report every cleanup error with the service name and Win32 code. |
| SF-005 | The fixture service runs under an unexpected account, has altered configuration, or has an unexpected binary path. | Do not stop or delete it. Keep the manifest and staged files for investigation, and report the observed mismatch. |
| SF-006 | Stopping does not reach `Stopped` within the bounded transition wait, or the service cannot be opened for cleanup. | Do not force-kill a process. Do not delete the service or manifest. Return a bounded, actionable failure and retain ownership evidence for a later retry. |
| SF-007 | `DeleteService` fails, or the service remains present after deletion. | Preserve the owned manifest and staging directory. Verify absence through the read-only manager and require Win32 error 1060 before declaring cleanup complete. |
| SF-008 | A prior manifest is absent, malformed, has an unsupported version, records an in-progress creation, or disagrees with the service configuration. | Refuse stale cleanup. Never sweep by service-name pattern alone, and never remove an item without a valid protected manifest and matching service identity. |
| SF-009 | Manifest or DACL writes fail during setup or cleanup. | Stop further fixture creation. Clean up only services already confirmed created in this invocation; retain the manifest when ownership or removal is uncertain. |
| SF-010 | The test is run outside the E2E/elevated runner or a contract assertion fails. | The class metadata excludes normal and ship E2E runs. The elevated suite leaves a repeatable result artifact through the existing elevated runner; it does not alter scheduled-task configuration itself. |
| SF-011 | The fixed system-profile path or an OS-owned ancestor is missing, a reparse point, or grants a weaker principal rights to create the fixture root. | Refuse before SCM writes. Require the existing `SystemProfile/AppData/Local` chain; inspect its owner and DACL without changing it. Preserve existing OS ownership such as TrustedInstaller. Create and protect only the dedicated `BwcE2E/Scm` tree beneath it. |
| SF-012 | A fixture directory tree is accidentally nested, or the current interactive user is granted direct staging write access. | Refuse before SCM writes. Keep `manifests` and `runs` as sibling directories under `BwcE2E/Scm`. Do not add the runner's individual user SID to fixture DACLs or treat it as trusted for write/ownership checks. |
| SF-013 | Service configuration verification encounters an arbitrary image command line, account, or dependency list. | Refuse before stop or deletion, and report only the mismatched field names. Do not copy arbitrary observed values into logs or exceptions. |
| SF-014 | An existing OS directory uses safe child-creation or inherit-only template ACEs, such as the standard drive-root rules, and a generic file-rights mask is read as a current-directory write. | Inspect each existing directory independently. Ignore inherit-only permissions when evaluating an OS ancestor's current object; interpret directory creation rights as child rights, not file append rights. Reject rights that can replace, delete, retag, or take ownership of the current trusted component. Require the exact immediate parent to prevent weaker child creation before the protected fixture root is created. Managed directories reject weaker direct writers and inherit-only write templates; managed files reject weaker writers and must allow LocalService read/execute. |
| SF-015 | An existing OS ancestor is owned by the local TrustedInstaller service SID, but a stale hard-coded SID does not match. | Resolve `NT SERVICE\TrustedInstaller` locally to its SID and accept it as an existing OS-ancestor owner and trusted writer. Refuse if local SID resolution fails. Never change that ancestor's owner or DACL. |
| SF-016 | The running-status expectation omits `PauseContinue` even though the explicitly defined running fixture accepts pause; the contract reports `Stop, PauseContinue` while expected reports only `Stop`. | Derive the expected accepted controls from fixture #2's fixed `AcceptsPause: true` behavior. Keep fixture #4's separately defined no-pause contract unchanged and retain the shared `ScmContractTests` assertions. |
| SF-017 | The fixture services always report a hint, moving checkpoints and a pending state at once, so the contract passes on Windows while the engine gives up on ordinary services. | Service 8 gives no hint, keeps checkpoint 0 and needs two seconds for each transition. Service 9 reports the pending state one second after its control handler returned. The shared contract starts, pauses, resumes, restarts and stops both. They are not started during setup, so the other tests do not wait for them. |
| SF-018 | A new fixture option changes the command line of an existing service, so a manifest of an older run no longer matches and its services stay behind. | New options are written only for the services that use them. The command lines of services 1 to 7 stay as they were. |

## Test contracts

- The concrete real-SCM class is tagged `Elevated` and `E2EOnly`, is non-parallel, verifies the
  E2E flavor and an elevated token before setup, and links the same abstract `ScmContractTests`
  source used by the fake backend.
- The unelevated fixture-policy tests exercise the fixed path layout and the in-memory descriptor
  policy. They do not create directories, change ACLs, inspect or control SCM services, launch a
  process, or require a GUI or elevated token.
- Run them with `dotnet test tests/Bwc.E2E/Bwc.E2E.csproj -c Release -p:Platform=x64 -p:BwcFlavor=E2E --filter TestCategory=ScmFixturePolicy`.
- Existing OS-owned ancestors are inspected only. The fixture never creates or rewrites ACLs on
  `SystemProfile`, `AppData`, or `Local`; new managed descendants have protected DACLs with write
  access limited to SYSTEM and Administrators, and read/execute access for `LocalService`.
- The policy checks include in-memory direct, inherited, and inherit-only ACE shapes, plus a
  read-only inspection of `C:\`, `C:\Windows`, and `C:\Windows\System32`. These checks do not
  change ACLs or create files or directories.
- The real fixture exposes only the contract's fixed service names and expected values. A strict
  run-id plus sequence produces names `BwcE2E-<runId>-<n>`; the missing-service case uses a reserved
  sequence that is never created.
- Setup rejects any pre-existing owned name, creates the fixed local services under LocalService,
  and starts only the fixed dependency graph. Start, pause, continue, stop, disabled-service,
  missing-service, unsupported-pause, and active-dependent assertions exercise the same contract
  methods as the fake.
- Before stop or delete, the fixture compares service name, account, full staged binary path, exact
  fixed command line, and manifest ownership. Cleanup stops dependents first, polls only to the
  fixed deadline, deletes each owned service, then verifies `GetStatus` returns error 1060.
- Stale cleanup considers only older valid manifests below the protected manifest directory. It
  never infers ownership from a name prefix or sweeps SCM enumeration results. Any ambiguous record
  aborts cleanup without touching that service.
- Service-control failure paths are source-reviewed and exercised by the elevated contract run
  only. The unelevated policy tests cover only path layout and in-memory descriptors. A build or
  static guard run does not register, start, stop, or delete a Windows service.
