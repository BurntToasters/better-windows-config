# Classic property sheet failure modes

This document covers the new classic controls and the shared classic property sheet in
`src/Bwc.UI/Dialogs/`. The controls are exercised by
`tests/Bwc.E2E/Dialogs/ClassicControlKindsTests.cs`; the sheet is exercised by
`tests/Bwc.E2E/Dialogs/ClassicPropertySheetTests.cs`. Both use the E2E-only `E2EDialogHost` and
leave their JSON reports and run evidence under `artifacts/e2e/`.

## 1. Additional classic controls (A2)

| Way it could fail | Expected behavior |
| --- | --- |
| Password text is rendered as ordinary edit text or UI Automation exposes its value | PasswordEdit displays the fixed bullet mask, reports `IsPassword`, and exposes only an empty/unavailable Value or one mask glyph per character, never the seeded plaintext; the owning dialog can still read the password |
| A classic tree definition creates a generic tree or its rows are missing from UI Automation | Tree wraps `DenseTree`, exposes the tree and its tree-item peers, and retains the definition's automation id and name |
| Progress or icon controls are unnamed, absent from UI Automation, or use unstable ids | ProgressBar and Icon each expose the definition's stable automation id and accessible name; progress reports its value and the icon is visible |
| The new controls use the app's unrelated Fluent palette or ignore their template rectangles | The controls use the dialog's palette styles, font and DPI-converted template rectangles |

## 2. Shared property sheet (A3)

| Way it could fail | Expected behavior |
| --- | --- |
| Tabs have no UI Automation Tab/TabItem providers or cannot be selected by UIA | The strip is a Tab with named TabItems and Selection/SelectionItem providers; selecting a tab activates its page |
| Page controls collide with frame or other page automation ids | The sheet rejects duplicate automation ids across the frame and every page before it is shown |
| Inactive page controls remain visible, focusable or available in UI Automation | Only the active page is visible and exposed; inactive page surfaces are collapsed |
| Tab, Ctrl+Tab, Ctrl+PageUp or Ctrl+PageDown changes the wrong surface or loses focus | The intended page becomes active, the dialog keeps keyboard focus inside its active surface, and each page keeps its own insertion and tab order |
| A page mnemonic collides with a frame mnemonic or Alt+letter targets the wrong control | Page mnemonics are unique within each page, cannot collide with frame mnemonics, and the active page is checked before the frame |
| Selecting a radio button on one page clears a checked button on another | Each page uses `BwcClassicGroup_P{n}`; all standalone dialogs retain `BwcClassicGroup` |
| Apply is enabled while clean, stays enabled after apply, or skips a dirty page | Apply starts disabled, is enabled by dirty pages, invokes the apply hook for each dirty page, and returns to disabled after a successful apply |
| OK, Cancel or Apply bypasses the property sheet's frame hooks or returns the wrong result | Frame commands use their Win32 ids, invoke the corresponding hooks once, and close only when the hook allows it |
| Sheet keyboard handling changes existing standalone behavior | Standalone dialogs keep their current Enter, Escape, Tab, mnemonic and focus behavior, including Find dialogs |

| The last tab loses its right border, because each tab is rounded up to a whole pixel and the sum is wider than the strip (seen at a text size of 150 percent) | The tab edges are whole pixels that add up to the width of the strip. E2E: `ClassicPropertySheet_TabsFillTheStrip` at text sizes 100, 150 and 200 percent |

## 3. Apply holds and dirty state (X2, X8)

| Way it could fail | Expected behavior |
| --- | --- |
| A control the apply disables or enables is put back to its state from before the apply, which undoes the apply | While the pages are held, `SetControlEnabled` records the apply's request and applies it on release. A state that changed while the controls were held (a control enabled since the hold) is kept. E2E: `sheet-apply-disables` keeps the radio disabled by the apply and restores the other radio |
| `SetPageDirty` enables Apply while a page apply runs, so the user can start a second apply | `SetPageDirty` leaves Apply alone while `_isApplying` is set. The apply refreshes Apply from the dirty pages when it ends |
| A page apply that throws is only logged, so the user sees no failure and the page stays dirty with no message | The sheet selects the failing page, shows an `ErrorDialog` with the exception message, and stays open. Its pages are enabled again before the message is shown. E2E: `classic-dialog.sheet.apply-throw-shows-error` (the `DialogErrorText` message carries the exception text) and `classic-dialog.sheet.apply-throw-selects-page` (the second tab is selected when the message appears) |

## 4. Focus while a page applies

The sheet disables its pages, the tabs, and its buttons while it applies. The control that has the focus is disabled
too, so WinUI moves the focus away, and after a refused or failed apply the keyboard was on nothing or on another
control.

| Way it could fail | Expected behavior |
| --- | --- |
| Apply or OK ends with the sheet open, and the control the user was in has lost the focus | The control has the focus again. E2E: `ClassicPropertySheet_FocusComesBackAfterApply` with a page that takes one second (`sheet-slow` and `sheet-slow-refuses`) |
| The focus was on Apply, which is disabled after the apply | The focus is on OK |
| The apply disabled or hid the control that had the focus | The focus is on OK |
| The focus is put back after `OnApplyCompleted` and overrides the focus that the sheet set there | The focus is put back before `OnApplyCompleted` runs |
| A failed apply selects another page | The first control of that page has the focus, as after each change of the page |
