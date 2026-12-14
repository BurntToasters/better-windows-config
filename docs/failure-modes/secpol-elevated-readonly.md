# Elevated Security Policy read-only preflight

## Scope

This preflight starts the shipping `BwcSecpol.exe` inside the already authorized Elevated E2E runner. It reads local
password and lockout policy through `NetUserModalsGet`, compares values that the native API actually returns with the
shipping page, and records the runner's real Group Policy digest before and after. It does not call an apply method,
create or inspect the administrator marker, create or alter a scheduled task, request elevation, or use an E2E policy
fixture. The runner's existing `GpoGuard` remains active for the full suite; this test takes two additional read-only
snapshots through the same guard implementation so its own report contains the before/after digest.

## Failure cases

1. **Wrong application flavor or executable.** An E2E app, mixed publish, missing binary, or test-host publish is used
   in place of the real ship folder. Verify the normal E2E host with its existing flavor guard, resolve the ship folder
   with the Gpedit interop `InteropShip.PublishDir()` helper, and require `BwcSecpol.dll`, `Bwc.Secpol.dll`,
   `Bwc.SecurityPolicy.dll`, `Bwc.Gpo.dll`, `Bwc.UI.dll`, and `Bwc.Core.dll` to declare exactly `BwcFlavor=ship`
   before launch.
2. **Fixture leakage.** Any inherited `BWC_E2E_SECPOL_*` variable could make the app display synthetic values. Refuse the
   case if any such variable is present; the shipping application is started with an isolated data root and no fixture
   selector is supplied.
3. **Not actually elevated.** A normal token must not count as a successful Elevated preflight. Report Inconclusive
   before launching the app when the current process token is not elevated; do not attempt to elevate it.
4. **Effective and configured values are conflated.** The comparison reads only the page's `Effective` column. Local
   GPO override values are captured separately for the report and never used as a substitute for native SAM values.
5. **Partial or failed NetAPI reads.** A native error is stored with its exact numeric status. Access denied is
   accepted only when both the independent API result and all supported visible account rows report typed denial;
   another failure is reported as unavailable and is not compared as a numeric value.
6. **Incorrect value or unit mapping.** The independently returned level-0 and level-3 DWORDs are mapped to their
   matching stable UI captions. Integer values compare numerically as rendered decimal; finite ages compare using the
   provider's `TimeSpan.FromSeconds(...).ToString("g", current culture)` representation; the documented maximum-age
   and zero/forever sentinels compare to `Forever`.
7. **Asynchronous or wrong page capture.** Wait for each exact page title, expected row, and terminal effective value
   before sampling. Empty, stale, `Unknown`, or `Unavailable` values cannot pass a numeric comparison.
8. **Concurrent policy change or unrelated write.** Capture the real Group Policy tree before and after with
   `GpoGuard.Capture`; any digest difference, unreadable entry, missing root transition, or capture error fails the
   case. The assembly-level `gpo.real-unchanged` check still runs independently at cleanup.
9. **An accidental write path.** The case contains no provider `Apply` call, no editable-dialog action, no registry or
   policy file write, no marker read, and no task operation. The report records `policyWriteAttempts: 0` and
   `elevationAttempts: 0`; review can verify those remain literals in the test implementation.
10. **Missing evidence.** The per-run JSON report must identify the exact ship path and flavor metadata, token state,
    API levels and statuses, every compared row and result, the write/elevation counters, and both real GPO digests.
    A report serialization or write failure is itself an E2E failure.

## Acceptance artifact

Each executed case writes `artifacts/e2e/secpol-elevated-readonly/<run-id>.json`. The standard E2E result artifact
also contains per-check comparisons and the assembly-level `gpo.real-unchanged` result. The artifact is generated only
when the authorized Elevated runner executes the case; ordinary builds and the present non-elevated development pass
do not launch the shipping application.
