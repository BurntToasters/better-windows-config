# Security Policy accessibility E2E failure modes

Scope: package-level checks for the Local Security Policy frame in the E2E build. The tests use only
UIA reads and foreground-guarded keyboard navigation. They do not open menus or edit policy. The
appearance checks launch the published E2E app with `BWC_E2E_HIGH_CONTRAST=1` or
`BWC_E2E_TEXT_SCALE=1.5`; these launch-only overrides do not change Windows settings.

## Failure cases

- **A1. Keyboard input reaches another window.** Use the existing `AppSession.SendKeys` guard for
  F6 and Shift+F6 on the main frame. Modal Escape uses the separate owned-dialog guard in A12;
  do not retry a failed focus/foreground check by sending keys globally.
- **A2. Focus appears to move while UIA still reports the old pane.** Wait for the tree or result
  list (or its selected row) to report keyboard focus. A timeout is a failed focus assertion; do not
  substitute a selection change for keyboard focus.
- **A3. Pane cycling works in only one direction.** From the tree, F6 must put focus in the result
  pane; Shift+F6 must return it to the tree while the selected item remains visible.
- **A4. Escape closes the wrong window or leaves Properties open.** Open the account Properties
  sheet through the standard toolbar action, verify its configured/effective fields, typed editor,
  named buttons, idle Apply state, and modal owner state. A blank status label is valid before any
  action. Send Escape through the modal-target guard in A12, then require the sheet to close and the
  owner window to resume. The selected policy row and its keyboard focus must return.
- **A5. Accessible names are empty or unstable.** Check the root, tree, result pane/list, page
  title, toolbar Properties button, visible row, and headers by stable AutomationIds and non-empty
  names. A present control with a missing name does not pass.
- **A6. The E2E high-contrast palette does not reach the Secpol page.** Read `SPI_GETHIGHCONTRAST`
  before and after. In the override launch, select a visible result row and sample its interior
  selection fill from a valid, unobscured PNG; compare it with the fixed E2E `COLOR_HIGHLIGHT`
  value. Do not use `SPI_SETHIGHCONTRAST` or alter user settings.
- **A7. Text scale does not reach Secpol metrics or clips a page row.** Launch independent default
  and 1.5 sessions with separate E2E data roots. Measure the same tree row, list row, and list header
  in device pixels; record DPI, override, ratios, and valid screenshots. Normalize the 17-DIP tree
  row, 19-DIP result row, and 24-DIP result header by each window's DPI. Require each measurement
  under the 1.5 process override to be within one DIP of the rounded base metric times 1.5. Measure
  an unoverridden launch both before and after the overridden launch, using separate data roots, and
  require identical default metrics and DPI. The override is process-local and the E2E code calls no
  system setting setter.
- **A8. Screenshot evidence is invalid.** The window must belong to the launched Secpol process,
  be unobscured for the capture, have positive dimensions, and produce a non-empty PNG that can be
  decoded. A failed or inconclusive capture cannot satisfy a palette/scale assertion.
- **A9. An appearance check changes policy or persistent Windows settings.** Tests never click
  Apply, invoke a policy command, call a setting setter, or use a live policy fixture. The only
  persistent output is the per-run E2E measurement JSON and screenshots beneath the configured
  artifact root.
- **A10. A stale list-name expectation masks the actual accessible control.** The result list is
  intentionally named `Policy area`; `Console Embedded Window Results` is the surrounding pane.
  Assert both controls against their own AutomationIds so a pane name cannot stand in for the list.
- **A11. An untouched editable sheet is reported inaccessible because its optional status is blank.**
  Before any action, require the configured/effective value fields, their accessible names, the typed
  editor, and the Cancel/Apply buttons. Apply must be disabled while the sheet is idle. The status
  control may have an empty name until a validation or apply result exists; do not require feedback
  that no operation should have produced.
- **A12. Escape is sent to the disabled main window instead of its modal sheet.** Resolve the
  visible, enabled top-level sheet containing the Apply control. Before Escape, verify its HWND is
  the foreground HWND, belongs to the launched process, and is directly owned by the Secpol main
  HWND. Establish and verify keyboard focus in the result pane before opening the sheet, while
  checking the selected row independently; this list does not report keyboard focus on its selected
  row. If any HWND check differs, record failure and send no key. Recheck foreground immediately
  before sending real Escape, then require the sheet to disappear, the owner to resume, the original
  row to stay selected, and keyboard focus to return to the result pane.
- **F102. Measurements from one run overwrite the file of another run.** `WriteMeasurements` wrote one
  `measurements.json` for every run, so a later run replaced the evidence of an earlier one. The file is now
  `measurements-<run id>.json`. Detection: the `secpol.accessibility.measurements-artifact` check records the
  path, which contains the run id. Containment: `WriteMeasurements` only.

## Acceptance

The E2E suite records independently named checks for keyboard focus in both panes, Escape return
from Properties, configured/effective/editor names, fixed high-contrast selection color,
default-versus-1.5 metrics, system-setting invariance, and screenshot validity. Measured palette/scale values and screenshot
paths are written to `artifacts/e2e/secpol-accessibility/measurements-<run id>.json`. Any missing name,
unknown focus, invalid capture, unchanged scaled metric, or changed system setting remains a failed
check; the report does not infer success from a successful app launch.
