# Security Policy frame command-state inventory failure modes

Scope: passively observe the visible command state of the already verified Local Security Policy MMC
frame after each verified tree selection. The inventory may read UI Automation toolbar controls and
the attached Win32 menu tree. It must not open a menu, invoke a command, synthesize input, or inspect a
different window. Dynamic menus and context menus remain unknown unless Windows exposes them in the
already materialized frame.

## C1–C8

- **C1. State is attributed to a stale selection.** A list repaint or callback can change the unique
  selected TreeItem between the selection check and command sampling. Reacquire and verify the same
  path immediately before and after the passive read; discard state and mark it incomplete on any
  mismatch.
- **C2. Missing controls are recorded as absent commands.** UIA can omit a toolbar or a native menu
  handle can be unavailable. Record `unknown` with a reason; do not serialize an empty command set as
  proof of no frame commands.
- **C3. Enabled or checked state is inferred from a label or missing pattern.** Read `IsEnabled`
  directly. Read check state only from `TogglePattern` or the native menu state flags. If that source
  is missing, retain an explicit unknown state.
- **C4. Observation accidentally activates a menu.** Use only `GetMenu`, `GetSubMenu`, `GetMenuItemCount`,
  `GetMenuItemID`, `GetMenuState`, and `GetMenuString` (or equivalent read-only UIA). Never open a menu,
  invoke an item, press keys, click, or post a command.
- **C5. An unopened dynamic submenu is mistaken for complete.** Capture attached static submenu
  handles without displaying them. Mark dynamic submenu population and all context menus that were not
  materialized as unknown; never dispatch a command to make them appear.
- **C6. A command, submenu, or toolbar exceeds the read bound.** Enforce item, nesting, UIA element,
  toolbar, and deadline limits. Report the exact truncation and keep command-state completeness
  partial.
- **C7. IDs or captions collide across menus.** Preserve the menu path, sibling position, command ID,
  label, and source. Do not deduplicate by caption alone.
- **C8. Synthetic UI behavior is treated as live MMC evidence.** Keep offline fixture results marked
  synthetic. The fixture must change menu/toolbar state with selection and also exercise a selection
  mismatch that remains unknown/incomplete.

## Offline E2E acceptance

The standard-integrity fixture uses a real Win32 window with a passive HMENU and a UIA toolbar. Its
root and leaf nodes expose different enabled and checked states. Assert that the selected path in each
observation is verified, the menu and toolbar state changes across those nodes, no menu item was
activated, unopened context/dynamic menus are unknown, and restoration still succeeds. Run an injected
selection mismatch before command sampling and require that command values are absent, the status is
unknown/incomplete, and the inventory does not mark command-state completeness as captured. Preserve a
repeatable artifact under `artifacts/oracle/secpol/fixture-e2e/`; it must label the window synthetic and
record that no live MMC or policy state was read or changed.
