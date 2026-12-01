# Services command failure modes

This covers V2 command routing and enablement. The inventory has static menu templates and command labels, but the
live placement and enablement table are not captured yet. The initial capability rules are an implementation inference
from `ServiceState`, `ServiceAcceptedControls`, and the start mode. They are provisional, not classic-console evidence.

| Failure | User-visible handling | Evidence |
| --- | --- | --- |
| No service is selected, selection is lost on refresh, or the selected node is the root | Service-specific Action and context commands are disabled. Refresh, Export List, Options, Help, and About remain reachable in their applicable frame menus. | E2E inspects Action, root and row menus and standard toolbar state. |
| Status or configuration could not be read | Disable operations whose capability cannot be established. Keep the row visible, show the read failure, and permit refresh. | Per-service failure seed; assert no write operation is journaled. |
| A menu or toolbar invocation races a refresh, dialog, or close | Recheck the selected service and its capabilities at dispatch time. Ignore stale commands and release any modal reservation. | E2E invokes commands during refresh and closes after a dialog command. |
| A command is disabled in the UI but invoked through keyboard or automation | The command handler repeats the same capability check and does not issue an SCM write. | Journal assertions for unsupported states and accepted-control flags. |
| Menu construction or an optional frame dialog fails | Keep the main shell open, log the error, and leave other commands available. No placeholder command reports success. | E2E menu command routes and supported shared frame dialog routes. |

Provisional service command rules:

| State and capability | Start | Stop | Pause | Resume | Restart |
| --- | --- | --- | --- | --- | --- |
| Stopped, configuration known, not Disabled | Enabled | Disabled | Disabled | Disabled | Disabled |
| Stopped, Disabled or configuration unavailable | Disabled | Disabled | Disabled | Disabled | Disabled |
| Running and accepts Stop | Disabled | Enabled | Only if PauseContinue is accepted | Disabled | Enabled |
| Paused and accepts Stop | Disabled | Enabled | Disabled | Only if PauseContinue is accepted | Enabled |
| Any pending or Unknown state | Disabled | Disabled | Disabled | Disabled | Disabled |
| Running or Paused without accepted Stop | Disabled | Disabled | Pause/Resume still follow PauseContinue | Pause/Resume still follow PauseContinue | Disabled |

The selected row's status and configuration are re-read before a write. The manager's Win32 error is shown if the state
changed after the menu was drawn. Classic's exact distinctions and label wording need live capture (TOOL-001, CTX-001).
