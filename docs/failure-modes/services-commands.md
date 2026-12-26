# Services command failure modes

This covers V2 command routing and enablement. The inventory has static menu templates and command labels, but the
live placement and enablement table are not captured yet. The initial capability rules are an implementation inference
from `ServiceState`, `ServiceAcceptedControls`, and the start mode. They are provisional, not classic-console evidence.

| Failure | User-visible handling | Evidence |
| --- | --- | --- |
| No service is selected, selection is lost on refresh, or the selected node is the root | Service-specific Action and context commands are disabled. Refresh, Export List, Options, Help, and About remain reachable in their applicable frame menus. | E2E inspects Action, root and row menus and standard toolbar state. |
| Status or configuration could not be read | Disable operations whose capability cannot be established. Keep the row visible, show the read failure, and permit refresh. | Per-service failure seed; assert no write operation is journaled. |
| A menu or toolbar invocation races a refresh, dialog, or close | Recheck the selected service and its capabilities at dispatch time. Ignore stale commands and release any modal reservation. | `ServicesList_RefreshOverlapAndCloseDuringLoadKeepTheShellUsable` sends a second refresh and closes the window during a slow read. A service command during a refresh is not tested. |
| A command is disabled in the UI but invoked through keyboard or automation | The command handler repeats the same capability check and does not issue an SCM write. | Journal assertions for unsupported states and accepted-control flags. |
| Two commands in one menu share an access key, so the key only moves between them instead of running one | Stop, Resume and Restart use the classic letters (`St&op`, `Resu&me`, `R&estart`), which are unique in the menu. | Review of `ServicesCommands.resw`. No automated test presses these letters yet. |
| Help Topics or the project site opens the browser while the app runs as administrator, as it does for most users | The desktop shell starts the browser, so it runs without administrator rights. The app waits for the shell on a worker thread. When the shell cannot do it, nothing is opened and the message "The requested help page could not be opened" is shown. There is no start from the app itself in that case. | Code review only. The E2E build does not open links, and the E2E run has no administrator rights. The shell start is the one of the updater. |
| Menu construction or an optional frame dialog fails | Keep the main shell open, log the error, and leave other commands available. No placeholder command reports success. | E2E menu command routes and supported shared frame dialog routes. |
| Foreground is a Services desktop-child HWND, or UIA selection does not leave native tree keyboard focus on the root | Accept foreground only when the HWND belongs to the Services process and `GetAncestor(GA_ROOT)` is the exact main HWND. After ensuring foreground, call `Focus` on the selected root and wait for the re-resolved selected root or tree to report keyboard focus. Repeat the selected/focused/foreground checks immediately before Shift+F10. Do not send keys or dismiss a menu when another top-level window is foreground. | Diagnostics record raw foreground HWND, window class, whether it is a child, root handle, process, root selection, keyboard focus, Shift+F10, and root menu results. The route remains Shift+F10 with no alternate menu path. |
| A root menu remains open when the row context check begins, or a helper right-clicks the first row instead of the expected selected service | Verify the root menu has closed, foreground Services through the same process-and-main-root check, select the expected service with `run.SelectService`, and re-resolve it by exact display name and selected state before sending a guarded right-click to its visible row. Require the point hit to resolve to the Services process and exact main root window. | Stage diagnostics record dismissal, exact row lookup and selection, raw foreground HWND/class/child state, point and hit ownership, right-click dispatch, and the requested command's visibility. |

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
