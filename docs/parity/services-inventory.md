# Services parity inventory

The reference console is `services.msc`. Each row stays open until a resource index, live
capture, or repeatable test establishes the behavior. Keep resource text and screenshots
in local artifacts. Track identifiers and observations in the inventory.

| ID | Behavior | Evidence needed | Status |
| --- | --- | --- | --- |
| MENU-001 | Frame and Action menus | Static resources and list capture | Open |
| CTX-001 | Root and selected-service context menus | List and enablement captures | Open |
| TOOL-001 | Start, Stop, Pause and Restart availability | Enabled controls across service states | Open |
| DLG-001 | General, Log On, Recovery and Dependencies pages | Resource templates and page captures | Open |
| DLG-002 | Control progress and stop-dependents confirmation | Message and operation captures | Open |
| DLG-003 | Connect to another computer | Connect captures | Open |
| ACC-001 | Menu keys, tab order and property-sheet navigation | Keyboard and UI automation | Open |
| MSG-001 | Errors, restart notices and logon-right messages | Message identifiers and fake call evidence | Open |
| VIEW-001 | Five list columns, Extended and Standard views | List capture and persisted settings | Open |
| BEH-001 | Start, stop, restart, pause and resume progress | Measured operation timing and timeout evidence | Open |
| SCM-001 | Enumeration, per-service errors and configuration | Fake and native contract runs | Open |
| SCM-002 | Dependency traversal and writes | Owned-service contract runs | Open |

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
  1009 in that order. The live page layout and lazy tree behavior still need capture.
- DLG-002. Templates 215 and 219 describe the dependent-services confirmation and progress
  dialogs respectively. DLG-003 has two candidate computer selectors, 970 and 5000.
  Live captures must identify the one Services opens.
- MSG-001. Strings 32887 through 32889 distinguish failure to determine a logon right,
  failure to grant it, and a successful grant.
- VIEW-001. The snap-in contains no RT_HTML. Shared MMC modules contain RT_HTML type 23,
  including `VIEWS.HTM`. The static evidence does not identify the active Extended template.

The design uses font glyphs in the toolbar and native controls for the Extended pane.
Taskpads, Favorites, the action pane, and New Window from Here fall outside the Services scope.

## Live oracle session

The safe observation boundary is tracked in `docs/failure-modes/oracle-services-session.md`. Its
executable selftest uses a sandbox backend and does not claim live parity. Group L reads one already
open Services console and records its five UI Automation headers, Win32 list/header counts and UIA
list tree without starting or controlling MMC. Group E remains blocked until it is bound through the
protected C5 fixture adapter. `capture --list` reports that status and does not count E as measured.
