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

The design uses font glyphs in the toolbar and native controls for the Extended pane.
Taskpads, Favorites, the action pane, and New Window from Here fall outside the Services scope.
