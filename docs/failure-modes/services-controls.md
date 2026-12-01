# Services control failure modes

This covers V3 Start, Stop, Pause, Resume, and Restart. Static resources identify the five controls and the progress and
dependent-service dialogs. Wait timing, exact enablement, dialog wording, and dependent order still need live captures;
any inferred behavior below remains provisional.

| Failure | User-visible handling | Evidence |
| --- | --- | --- |
| The service disappears or changes state after enablement | Re-read status, let the SCM operation runner decide, display the native error code and system text, then refresh the row. | Fake seed removes the service or returns a conflicting state; assert journal and row refresh. |
| Start or a control is refused, times out, or reports a service exit code | Preserve the `ScmException` code and show `Error N: text`; do not show success. Refresh state after the failed operation. | Seed access denied, not active, disabled, timeout, and nonzero start exit-code scenarios. |
| Stop has active dependents | Traverse the dependent graph with a case-insensitive visited set, report each running dependent once in leaf-first stop order, and ask before any write. Cancel makes no write. | Multi-level graph; assert confirmation order and no writes on cancel. |
| Restart has active dependents | Use the distinct restart confirmation. Snapshot the active dependent set before writes, stop active dependents leaf-first, restart the selected service, then restart only the snapshotted dependents in dependency order. Previously stopped dependents remain stopped. | Three-level fake graph plus a stopped dependent; assert separate prompt, stop/start order and the final states. |
| The dependent graph contains a cycle | Detect the back-edge and refuse the plan before the confirmation or any SCM write. Show a specific cycle error; do not claim that a stop succeeded. | Cyclic fake dependency fixture; assert one bounded error and no `ControlService` call. |
| A dependent stop is refused | Stop processing immediately, keep the selected service running, show the failing dependent's error, and refresh every service already attempted. | Dependent access-denied fixture; assert the root stop is not journaled. |
| User cancels the progress dialog | Cancel the operation token and stop issuing further writes. Refresh all services already attempted and report cancellation without claiming rollback. | Delayed operations with cancel during stop and during dependent restoration after restart. |
| Restart stops successfully but a root or dependent Start fails or is canceled | Preserve the failing service and Win32 error. Do not claim every dependent restarted; stop the remaining restoration plan, refresh rows and report the partial state. | Root and dependent start-error fixtures; assert no later dependent start and exact row states. |
| Two control requests overlap | Serialize controls per service and reject duplicate dispatch while the first request is active. Always release the busy state on error, cancellation, or close. | Rapid repeated toolbar/menu invocations and journal count assertions. |

No E2E scenario calls the native Windows SCM. The Services fake seed and JSONL journal are the evidence for every V3
write. E2E scenario setup removes only its own data directory and uses a run-specific service-name prefix.

The extracted static resources distinguish the restart caption (132), Stop confirmation (133), and Restart confirmation
(134). The separate prompts are static evidence; restart order and partial-failure handling remain implementation choices
until a live console capture confirms them.
