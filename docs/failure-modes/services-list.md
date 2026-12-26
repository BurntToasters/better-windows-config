# Services list failure modes

This covers V1 of the Services view. The static resource inventory establishes the five fields and the two view tabs,
but live column widths, sorting defaults, and the exact description-link text remain open. Those details stay provisional
until a classic console capture records them.

| Failure | User-visible handling | Evidence |
| --- | --- | --- |
| SCM enumeration fails or is canceled while the window closes | Keep the local tree and console shell usable. Show an error only for a current, non-canceled request. Refresh can retry. | Services list E2E checks the journal and error surface. |
| Reading one service's configuration or status fails | Keep its enumerated row. Retain the enumerated state, leave unavailable configuration cells empty, and expose the failure in the description pane and command capability state. Do not discard other rows. | A seed with one configuration failure and one status failure; assert both rows remain and the journal contains both reads. |
| Refresh finishes after a newer refresh or after unload | Ignore the stale result; never replace a newer list or touch an unloaded view. | `ServicesList_RefreshOverlapAndCloseDuringLoadKeepTheShellUsable`: a second refresh during a slow one, and a close during a read. |
| A user sorts, changes tabs, or resizes the tree | Keep selection tied to its service name; persist sort, visible column widths/order, tab and tree width through the shared binder. | Settings round-trip E2E with a fresh seeded run and a repeatable result artifact. |
| Saved settings contain unknown columns, invalid widths, sort ids, or tab values | Let the shared list and binder ignore invalid values; keep all five defined fields available and the shell operable. | `ServicesList_BadSettingsAndEdgeTextsKeepTheListUsable` starts with an unknown column, a negative width, an unknown sort id and an unknown tab. |
| Display name or description is empty, or text is too long | Render empty text as empty and clip long text in its cell. Do not use a service name as fabricated description evidence. | The same test has a service without a description and one with a very long name and description, and reads the cells and the description pane. |
| The account or the startup type has another text than classic: `LocalSystem`, `NT AUTHORITY\LocalService`, or no sign that a trigger starts the service | Show "Local System", "Local Service" and "Network Service" (`filemgmt.dll` strings 160 to 162), and "(Trigger Start)" in the forms of strings 976 to 978. Other accounts, and an empty account of a per-user service, are shown as they are stored. The live rows of classic are not captured yet (VIEW-001). | `ServicesList_AccountsAndTriggersHaveTheClassicTexts`. |

The rows are first in the order of the engine, which sorts by display name. Type-ahead uses the shared list's first-column search. Column and tab
settings use `ConsoleViewStateBinder` and `ConsoleSortStacks`; no Services-specific serializer format is introduced.

E2E-only fixture behavior may assign `queryConfigError` or `queryStatusError` to an individual service. The fake journals
the failed per-service read and still returns that service from `EnumerateServices`, so these cases prove that a row-level
error does not become an enumeration failure. Both fields default to zero for existing fixtures.
