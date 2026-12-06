# Public Key Auto-Enrollment Properties failure modes

## Failure inventory before implementation

- **A1. Five auto-enrollment values remain unreachable.** The ordinary Public Key Policies page exposes one `Certificate Services Client - Auto-Enrollment` row, while the provider reports six stable entries. Opening Properties on that row must show all six values in the native dialog's field order.
- **A2. Display order follows provider order instead of the native dialog.** Preserve the captured sequence: Configuration Model; Manage certificates in the user's certificate store; Update certificates that use certificate templates; Expiration notification percentage; Additional certificate stores; Display enrollment notifications.
- **A3. Configured and effective values are merged or copied.** Show the Local GPO configured outcome separately from its independent effective outcome for each field. A missing override must remain Not configured; effective Not applicable, Unknown, and Access denied must remain explicit.
- **A4. A field is silently omitted when its value is empty or unavailable.** Keep all six labels visible even when a configured value is absent, an ordered store list is empty, or an effective query is Unknown/Denied/Not applicable. Do not coerce these outcomes into false, zero, or an empty successful value.
- **A5. The added sheet changes existing authoring behavior.** The auto-enrollment Properties sheet is read-only in this slice. Apply stays disabled, no settings are persisted, and the existing EFS recovery-agent sheet remains the route for the EFS row.
- **A6. Cancel or Escape changes selection, focus, or the sandbox.** Both dismissal paths must close only the owned properties sheet, restore the Secpol owner and selected auto-enrollment row, and leave the sandbox `Registry.pol` hash unchanged.
- **A7. The fixed layout clips fields or cannot be navigated by keyboard.** Use a keyboard-focusable scrollable list and verify that navigation reaches the final field while retaining each field's accessible name and both values.
- **A8. Resource lookup exposes internal IDs or missing labels.** Use localized field captions and accessible IDs tied to stable provider entry IDs; the unrelated EFS Properties sheet must retain its current title, controls, and behavior.
- **A9. Configured/effective values do not align with their headers.** A per-row intrinsic-width stack can place the Effective value at a different horizontal position for every caption, while the sheet header remains elsewhere. Size each row to the list viewport, align both value columns with their headers, wrap long values within those columns, and verify all six rows for clipping and overlap at the active DPI scale.

## Acceptance cases

- Open Security Settings > Public Key Policies through the normal application path, select the auto-enrollment row, and open Properties.
- Show exactly six unique, localized fields in the captured native order. Each field exposes separate Configured and Effective values, including literal unavailable outcomes.
- Keyboard navigation reaches the last field; automation can identify each row and its configured/effective text by stable IDs and accessible names.
- Cancel and a separately guarded Escape close the sheet, re-enable the owner, preserve row selection, and leave the sandbox policy digest unchanged.
- Selecting Encrypting File System afterward still opens the existing recovery-agent sheet rather than the auto-enrollment sheet.
- No Apply operation or native policy edit is offered by this UI.
