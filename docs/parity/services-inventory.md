# Services parity inventory

The reference console is `services.msc`. Each row stays open until a resource index, live
capture, or repeatable test establishes the behavior. Keep resource text and screenshots
in local artifacts. Track identifiers and observations in the inventory.

| ID | Behavior | Evidence needed | Status |
| --- | --- | --- | --- |
| MENU-001 | Frame and Action menus | Static resources and list capture | Open |
| CTX-001 | Root and selected-service context menus | List and enablement captures | Open |
| TOOL-001 | Start, Stop, Pause and Restart availability | Enabled controls across service states | Open |
| DLG-001 | General, Log On, Recovery and Dependencies pages | Resource templates and local page captures; remote caption remains inferred | Partial |
| DLG-002 | Control progress and stop-dependents confirmation | Message and operation captures | Open |
| DLG-003 | Connect to another computer | Connect captures | Open |
| ACC-001 | Menu keys, tab order and property-sheet navigation | Keyboard and UI automation | Open |
| MSG-001 | Errors, restart notices and logon-right messages | Message identifiers and fake call evidence | Open |
| VIEW-001 | Five list columns, Extended and Standard views | Exact headers captured; compare complete rows and view behavior | Partial |
| BEH-001 | Start, stop, restart, pause and resume progress | Measured operation timing and timeout evidence | Open |
| SCM-001 | Enumeration, per-service errors and configuration | Shipping GUI matched 298 localized names. Complete classic-to-shipping row comparison remains open | Partial |
| SCM-002 | Dependency traversal and writes | Fake contract and first-run cleanup verified. Administrator rerun after `f374a26` remains open | Partial (rerun pending) |

## Static findings

The local extraction identifies ten modules and parses all ten without a resource error.
The tracked resource index preserves the identifiers and control order for this Windows build.

- MENU-001 and TOOL-001. The MMC executable contains menu templates 128, 129, 157, 162,
  192 and 194. The snap-in defines the five service command labels and descriptions in
  `filemgmt.dll.mui` strings 32875 through 32884. Their visible order and availability
  still require a running console.
- DLG-001. In `filemgmt.dll.mui`, templates 211, 212 and 213 describe General, Log On and
  Recovery. Template 214 contains restart options and 220 is a second Recovery layout.
  The Service Dependencies extension in `services.msc` uses CLSID
  `{BD95BA60-2E26-AAD1-AD99-00AA00B8E05A}`. Its registered in-process server is
  `System32/wbem/ServDeps.dll`. The English `System32/wbem/en-US/ServDeps.dll.mui` contains the
  Dependencies page at template 101 with controls 1006, 1003, 1005, 1004, 1007 and
  1009 in that order. On Dec 2, the read-only local Windows Event Log Properties sheet was checked across all four tabs with repaired observer `088fa36`; the empty Font Cache dependency branches appeared inert on visual review. Other page layout and lazy tree behavior remain open.
- DLG-002. Templates 215 and 219 describe the dependent-services confirmation and progress
  dialogs respectively. DLG-003 has two candidate computer selectors, 970 and 5000.
  Live captures must identify the one Services opens.
- MSG-001. Strings 32887 through 32889 distinguish failure to determine a logon right,
  failure to grant it, and a successful grant.
- VIEW-001. The snap-in contains no RT_HTML. Shared MMC modules contain RT_HTML type 23,
  including `VIEWS.HTM`. At `f710c12`, the Dec 2 classic capture recorded headers `Name`, `Description`, `Status`, `Startup Type`, and `Log On As`. It counted 298 ordinary and 299 elevated rows, matching shipping-engine counts under the same token. Shipping names were independently matched to WMI. No full row-by-row classic-to-shipping comparison was collected. The static evidence does not identify the active Extended template.

The design uses font glyphs in the toolbar and native controls for the Extended pane.
Taskpads, Favorites, the action pane, and New Window from Here fall outside the Services scope.

## Live oracle session

Open one local `services.msc` window and leave the service list visible. Run the following from an interactive PowerShell at the repository root. When prompted, open one service's Properties sheet in that console, select the tab for this run, and press Enter in PowerShell. Close the sheet with Cancel after capture. Capture one selected tab per run.

```powershell
dotnet run --project tools/Bwc.Oracle.Capture/Bwc.Oracle.Capture.csproj -c Release -p:Platform=x64 -- services capture --groups L,E,P
```

Group L records the five UI Automation column headers and Win32 row and header counts. The Properties observation records the selected tab and structural metadata for its controls. Each run writes a separate JSON file under `artifacts/oracle/services/live/`. The fixture-dependent effects for E, P, M, A and C remain unmeasured. The standalone observer leaves service state and Windows account rights untouched. The [session failure modes](../failure-modes/oracle-services-session.md) describe capture limits and the sandbox selftest.
