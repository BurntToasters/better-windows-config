# SCM test service failure modes

Scope: C4, `tests/Bwc.Scm.TestService/`. This executable is a local throwaway service fixture for the SCM contract suite and oracle captures. The SCM launches it under a service name matching `^BwcE2E-(\d{8}T\d{6}Z)-[0-9a-f]{8}-[0-9]+$` with ASCII digits; it never registers itself or manages another service.

## Failure modes and handling

1. **Invalid or missing service name and options.** A typo or malformed command line could start an unintended service behavior or leave a service registered but not running. Require `--service-name BwcE2E-...`, reject unknown options, reject duplicate options, and reject numeric values outside the documented bounds before entering the service dispatcher. The fixture does not install or register anything.
2. **The process is launched outside the Service Control Manager.** `StartServiceCtrlDispatcherW` can fail when the executable is run as a console process. Exit with that error; do not offer a console mode or try another launch path.
3. **Dispatcher or handler registration fails.** If the service table cannot connect or `RegisterServiceCtrlHandlerExW` fails, exit without reporting a false running state. Do not retry by attaching to another service.
4. **Status reporting fails.** A failed `SetServiceStatus` call could make SCM observe an incorrect state. Stop processing further transitions and exit; do not claim a state that was not accepted by SCM.
5. **Injected start failure is reported as success.** When configured, send `SERVICE_STOPPED` with the requested Win32 exit code and service-specific exit code. If only a service-specific code is provided, use `ERROR_SERVICE_SPECIFIC_ERROR` as the Win32 code. Never report `SERVICE_RUNNING` for this case.
6. **A normal start delay looks stalled.** During the bounded start delay, report `SERVICE_START_PENDING`, a nonzero wait hint, and increasing checkpoints. Then report `SERVICE_RUNNING` and accept stop and pause/continue controls.
7. **Stop, pause, or continue reaches the wrong state.** Report each pending state first, then its final state after the configured delay. Stop ends the service; pause reports `SERVICE_PAUSED`; continue returns to `SERVICE_RUNNING`. Do not accept pause or continue while another transition is pending.
8. **A delayed callback overwrites a newer transition.** A stop can arrive while pause or continue is pending. Cancel or invalidate the older transition so it cannot publish a stale state after stop begins.
9. **The injected stall advances its checkpoint or completes.** For the selected transition, leave the service in its pending state with the configured wait hint and a stable checkpoint until the test harness terminates this fixture process. Stop remains accepted where SCM permits it.
10. **A delay or wait hint is unbounded.** Accept transition delays only from 0 through 2000 ms. The wait hint is 0 or 100 through 10000 ms. 0 means that the service gives no hint, as .NET services do. Invalid values fail before dispatch; ordinary delays update checkpoints at intervals shorter than the wait hint.
11. **A process or external side effect escapes the fixture.** No code path may create a process, use the network, write files, register a service, open or control a different service, or request elevation. The only native service APIs are dispatcher registration, this service's control handler, and status reporting.
12. **The published artifact is missing or has the wrong name.** The normal project build must publish `BwcScmTestService.exe` under `artifacts/e2e/scm-test-service/<rid>/` for each configured runtime identifier so the SCM harness can stage that exact executable.
13. **The fixture reports better than real services do.** The engine gave up on services without a wait hint and on services that report late, and the fixture could not show either. `--fixed-checkpoint` reports checkpoint 0 during a whole transition. `--report-delay-ms` (0 through 2000) lets the control handler return first and reports the pending state after that time. Without a hint the status is reported again every 250 ms, because a quarter of 0 would report without a pause.
14. **A late report overwrites a newer transition.** A stop that arrives during the report delay of a pause wins. The older transition sees that it is not the current one and reports nothing.

## Acceptance checks

- The project builds as part of `BetterWindowsConfig.slnx`; its `BwcPublishStandIns` target publishes `BwcScmTestService.exe` to the explicit `win-x64` and `win-arm64` artifact folders.
- The SCM contract harness creates a service named `BwcE2E-...` with a staged copy and command line options `--service-name`, `--start-ms`, `--stop-ms`, `--pause-ms`, `--wait-hint-ms`, `--start-error`, `--start-exit-code`, `--hang-on`, `--report-delay-ms`, and `--fixed-checkpoint`. It observes start, pause, continue, and stop transitions. Pending states report the configured wait hint and changing checkpoints during finite delays.
- The harness observes configured Win32 and service-specific start failure codes without a transient running state, plus a stalled transition whose checkpoint stays fixed until cleanup.
- Review of the executable confirms it has no service creation/deletion, process launch, network, file-write, elevation, or other-service control path. Running it outside SCM exits without installing or starting anything.

The manager owns the solution entry and build orchestration. C4 does not run a local service, install one, elevate, or build in parallel with the worker handling this batch.
