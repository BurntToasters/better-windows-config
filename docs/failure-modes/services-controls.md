# Services control failure modes

This covers V3 Start, Stop, Pause, Resume, and Restart. Static resources identify the five controls and the progress and
dependent-service dialogs. Wait timing, exact enablement, dialog wording, and dependent order still need live captures;
any inferred behavior below remains provisional.

| Failure | User-visible handling | Evidence |
| --- | --- | --- |
| The service disappears or changes state after enablement | Re-read status, let the SCM operation runner decide, display the native error code and system text, then refresh the row. | Fake seed removes the service or returns a conflicting state; assert journal and row refresh. |
| Start or a control is refused, times out, or reports a service exit code | Say in the words of classic (`filemgmt.dll` strings 1006 to 1009) which action failed for which service on which computer, then `Error N: text`. Do not show success. Refresh state after the failed operation. | Seed access denied, not active, disabled, timeout, and nonzero start exit-code scenarios. |
| Stop has active dependents | Traverse the dependent graph with a case-insensitive visited set, report each running dependent once in leaf-first stop order, and ask before any write. Cancel makes no write. | Multi-level graph; assert confirmation order and no writes on cancel. |
| Restart has active dependents | Use the distinct restart confirmation. Snapshot the active dependent set before writes, stop active dependents leaf-first, restart the selected service, then restart only the snapshotted dependents in dependency order. Previously stopped dependents remain stopped. | Three-level fake graph plus a stopped dependent; assert separate prompt, stop/start order and the final states. |
| The dependent graph contains a cycle | Detect the back-edge and refuse the plan before the confirmation or any SCM write. Show a specific cycle error; do not claim that a stop succeeded. | Cyclic fake dependency fixture; assert one bounded error and no `ControlService` call. |
| A dependent stop is refused | Stop processing immediately, keep the selected service running, show the failing dependent's error, and refresh every service already attempted. | Dependent access-denied fixture; assert the root stop is not journaled. |
| User cancels the progress dialog | Cancel the operation token and stop issuing further writes. Report the cancellation without claiming rollback, and name the services of this Stop or Restart that are not running now. Refresh the rows. | Delayed operations with cancel during stop and during dependent restoration after restart. |
| Restart stops successfully but a root or dependent Start fails or is canceled | Name the service whose Start failed and the Win32 error. Stop the remaining restoration plan, and list every service of the plan that is not running now, also when the service has no dependents. | Root and dependent start-error fixtures; assert no later dependent start and exact row states. |
| Two control requests overlap | Serialize controls per service and reject duplicate dispatch while the first request is active. Always release the busy state on error, cancellation, or close. | Rapid repeated toolbar/menu invocations and journal count assertions. |
| Stop has stopped one dependent, and the next one or the selected service then refuses | The message names the service that refused and lists the dependents that are not running now. | Dependent access-denied fixture with one dependent that was stopped before; read the names in the message. |
| A dependent stops by itself, or is already stopping, between the confirmation and its turn | Wait for its end and go on with the next service. A dependent that is stopped is what the plan wants, so it is no error. | Seeds with `changesItself` and with a dependent in Stop Pending: Stop and Restart end without a message. |
| After a Restart a dependent is already being started, for example by a trigger | Wait until its state is stable, and start it only when it is stopped. | Code review. `WaitForStableStatus` has its own tests in `Bwc.Scm.Tests`. |
| The service reports no wait hint, or reports its pending state late | The progress window with Cancel stays open until the state is reached. No limit in the app is shorter than the 125 seconds of the engine. | Seed with `waitHintMs: 0`, a fixed checkpoint and a late report: Restart ends with a running service and no message. |
| A service starts and then ends by itself without an error | Show the classic text 1010 ("started and then stopped"), not the text of error 1062. | Seed with `endsOnStart`. |
| A service ends with its own error code | Show that code in the words of classic (1030 to 1033), because the text of error 1066 says nothing about it. | Seed with `startExitCode: 42`; the message has 42. |

No E2E scenario calls the native Windows SCM. The Services fake seed and JSONL journal are the evidence for every V3
write. E2E scenario setup removes only its own data directory and uses a run-specific service-name prefix.

The extracted static resources distinguish the restart caption (132), Stop confirmation (133), and Restart confirmation
(134). The separate prompts are static evidence; restart order and partial-failure handling remain implementation choices
until a live console capture confirms them.
