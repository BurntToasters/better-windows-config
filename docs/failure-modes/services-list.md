# Services list failure modes

This covers V1 of the Services view. The static resource inventory establishes the five fields and the two view tabs,
but live column widths, sorting defaults, and the exact description-link text remain open. Those details stay provisional
until a classic console capture records them.

| Failure | User-visible handling | Evidence |
| --- | --- | --- |
| SCM enumeration fails or is canceled while the window closes | Keep the local tree and console shell usable. Show an error only for a current, non-canceled request. Refresh can retry. | Services list E2E checks the journal and error surface. |
| Reading one service's configuration or status fails | Keep its enumerated row. Retain the enumerated state, leave unavailable configuration cells empty, and expose the failure in the description pane and command capability state. Do not discard other rows. | A seed with one configuration failure and one status failure; assert both rows remain and the journal contains both reads. |
| Refresh finishes after a newer refresh or after unload | Ignore the stale result; never replace a newer list or touch an unloaded view. | Refresh overlap and close-during-load E2E scenarios. |
| A user sorts, changes tabs, or resizes the tree | Keep selection tied to its service name; persist sort, visible column widths/order, tab and tree width through the shared binder. | Settings round-trip E2E with a fresh seeded run and a repeatable result artifact. |
| Saved settings contain unknown columns, invalid widths, sort ids, or tab values | Let the shared list and binder ignore invalid values; keep all five defined fields available and the shell operable. | Corrupt-settings E2E scenario. |
| Display name or description is empty, or text is too long | Render empty text as empty and clip long text in its cell. Do not use a service name as fabricated description evidence. | Seeded empty and long strings; compare visible cells and description pane. |

The row order initially follows SCM enumeration. Type-ahead uses the shared list's first-column search. Column and tab
settings use `ConsoleViewStateBinder` and `ConsoleSortStacks`; no Services-specific serializer format is introduced.

E2E-only fixture behavior may assign `queryConfigError` or `queryStatusError` to an individual service. The fake journals
the failed per-service read and still returns that service from `EnumerateServices`, so these cases prove that a row-level
error does not become an enumeration failure. Both fields default to zero for existing fixtures.
