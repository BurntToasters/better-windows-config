# Local Group Policy Editor Options pane failure modes

Scope: piece G3b of release 0.2.0. The Options pane of the policy-setting dialog (`src/Bwc.Gpedit.Editor/Options`, hosted by
`src/Bwc.Gpedit.Editor/Dialog/PolicySettingDialog.cs` of piece G3a, see `docs/failure-modes/gpedit-dialog.md`): one control per
presentation element, the "Show Contents" list dialog, and the validation messages of Apply and OK. Nothing is written to disk
here: the dialog reads the values with `PolicyOptionsView.ReadValues` and saves them (`gpedit-dialog.md`, section 15).

Evidence (untracked, local): `docs/parity/oracle/gpedit/gpedit-forms.json` (the Editor form and the `ListBoxDialog` form of the
WinForms assembly, and the message resources of the assembly) and `artifacts/oracle/gpedit/probe.json` (step `options-dialog`,
classic at 192 DPI, so every pixel value is halved to DIPs; the probed policy was Not Configured, so every option control was
disabled). Facts used:

- The pane is `flowLayoutPanelDynamic`: a top-down flow panel that scrolls (298 x 329 DIP at the default size). Every element is
  one row. Inline kinds (decimal, drop-down, list) put the label on the left and the control after it; a text box puts its label
  above it; a check box is alone. The probe rectangles at 100 percent, relative to the pane: decimal label 90 x 26, number box
  120 x 23 with a 16 wide spin column, gap label to control 6; text box 220 x 23 below a 26 high label; drop-down 143 x 24
  after a label 6 away; check box 119 x 22 at x 4; list button "Show..." 58 x 28 after its label. Rows are 29 (decimal),
  55 (text), 29 (drop-down), 28 (check box) and 34 (list) high and start 1 DIP from the pane edge.
- The automation ids of the probe are the classic control name: kind prefix plus the label (`labelDecimal option:`,
  `textBoxText option:`, `dropDownListDrop-down option:`, `checkBoxCheck box option`, `buttonList option:`). The UIA name of a
  field is its label. BWC uses the same ids (a number box with spin buttons is `numericUpDown<label>`, an editable combo is
  `comboBox<label>`, a multi-line box with no label is `multiTextBox<element id>`).
- Every option control of the probe was disabled while the policy was Not Configured.
- The Editor form tab indexes: the split container holds the Options pane in Panel1 and Help in Panel2, so the option controls
  come after Supported on and before Help.
- The "Show Contents" form (`ListBoxDialog`): client 494 x 304 DIP, a label above a data grid (12,20 and 12,47, anchored on all
  sides), OK and Cancel at the bottom right (`&OK`, `&Cancel`). Tab indexes: label 0, the button table 1, the grid 3.
  Column titles are "Value name" and "Value".
- The message texts are `SettingControl.Validate` (required), `NumericControl.Validate` (minimum, maximum),
  `MultiTextBoxControl.Validate` (count, length, empty), `ListBoxControl.Validate` (no entries) and `ListBoxDialog.Validate`
  (empty name, empty value, duplicate name, duplicate value) of the forms resources. They are copied into
  `Strings/en-US/Options.resw` through the resource accessor, never into code.

Declared differences from classic (the audit lists them): no UIA pane per element row (the controls sit directly in the
pane); the option controls are laid out by code in DIPs, so they are exact at every DPI; the check box and label text wraps at
the pane width where classic scrolls sideways (OQ-O6).

Unknown (recorded, not guessed). Each has the BWC choice that is made until the oracle settles it:

- OQ-O1: whether a drop-down list is sorted by display name unless `noSort` is true. BWC sorts (culture, ignore case) and keeps
  the original item index as the value; the ADMX schema says items are alphabetized unless `noSort`.
- OQ-O2: settled. A drop-down without `defaultItem` selects nothing (`policy-defaults.md` F7), and OK is refused until an item is
  chosen.
- OQ-O3: settled for an empty box (section 19). An empty box of a required number is refused with the message of a required field
  (`E/Decimal_Required_Empty`, `E/LongDecimal_Required_Empty`). An empty box of any other number saves the number the box had
  before the edit (`E/Decimal_Empty` saves the default 25), never the last key press. BWC accepts only digits and validates at
  Apply, OK and a move, not when the box loses the focus. The "has been reset" messages of classic say the number is reset, so
  BWC resets it to the limit, shows the message, puts the focus on the field and applies nothing. Not captured: a required number
  with spin buttons. By the code of the classic form it takes the last number back when the box loses the focus; BWC refuses it
  like the plain box, so what is saved is always what the box shows.
- OQ-O4: whether a plain (one column) list rejects equal values when the list has a value prefix. BWC rejects them in every
  plain list.
- OQ-O5: where the focus goes after a validation message. BWC puts it on the offending control (the cell for a list entry), as
  a WinForms validation does.
- OQ-O6: how a label longer than the pane is shown. BWC wraps it.
- OQ-O7: the first focus of the Show Contents dialog. The tab indexes put the buttons before the grid, so BWC focuses OK.
- OQ-O8: the text of the label above the Show Contents grid (the form has no text). BWC shows the label of the list element.
- OQ-O9: whether a number box with `spin="false"` and a long decimal box have spin buttons. BWC gives spin buttons to a
  decimal (or long decimal) box whose presentation says `spin` is not false, and a plain text box otherwise.
- OQ-O10: the height of a multi-line box (`defaultHeight` lines). BWC uses `defaultHeight` (3 when absent) lines of 15 DIP
  plus 8. An empty line inside the box is not an open question: classic refuses it with a message and this product drops it
  (`policy-state.md` 3.4), which is a declared difference.
- OQ-O11: settled. The length limit of a multi-text element is per line: under a limit of 20, two lines of 15 characters are
  saved and one line of 25 is refused.

This file was written before the code. Each section lists how a behavior can fail, the design choice that prevents it and the
E2E check that catches it. Every `Gpedit_Options_*` test writes its checks to the E2E result artifact under the ids
`gpedit.options.<test>.<check>` and a JSON measurement file with a picture under `artifacts/e2e/visual/gpedit/`. The host is the
same as for the dialog tests (the fixture templates and a sandbox policy object, `GpeditSandbox.SeedStandard`). One E2E-only
readout is added: the help text of `flowLayoutPanelDynamic` holds `Enabled`, one `V.<element id>` per element (the value that
Apply would write, as a compact JSON string, percent-escaped) and one `I.<element id>` per drop-down or combo box (the items in
display order). The ship flavor sets none of it.

## 1. A control missing, extra, or in the wrong order

Failure mode: an element has no control, a control appears for a static text that has no element, the controls follow the ADMX
element order instead of the presentation order, the pane shows the controls of the previous policy after Previous or Next, a
presentation control whose `refId` finds no element crashes the dialog, a control of the wrong kind is made for an element
(a text box for a list), or a policy that has elements and no presentation shows nothing and then loses its values on Apply.

- Handling: the pane is built from `PolicyDefinition.Presentation.Controls` in document order, one control for each. A `text`
  control is a label. A control whose element is null or of a kind that does not fit is skipped and logged (never thrown).
  An element that has no control keeps the value that was read for it, so Apply does not delete a value the user cannot see. The
  pane is cleared and rebuilt on every load (open, Previous, Next).
- E2E: `Gpedit_Options_Elements` opens the policy of every element kind and checks the controls in order by their automation
  ids (`Pol_Amp_LabelSingle`: a text box, a check box, a number box, a drop-down; `Pol_MultiText_Basic`: a label then a
  multi-line box; `Pol_Bool_TwoChecksReverseOrder`: Zeta before Alpha, the reverse of their names), checks a policy with no
  elements shows an empty pane, and moves with Next and Previous to see the controls replaced.

## 2. A wrong default

Failure mode: a number box shows 0 where the presentation says `defaultValue`, the default is outside the range and is shown
anyway, a check box ignores `defaultChecked`, a text box or combo box ignores its default, `defaultItem` is ignored or is
taken as an index into the sorted list, a long decimal default above 32 bits is cut, a default with an ampersand loses it.

- Handling: when the policy is not Enabled, or the Enabled policy has no stored value for the element, the control shows the
  presentation default: `DefaultValue` (number: clamped into the minimum and maximum of the element; text and combo box: as
  given), `DefaultChecked` (false when absent), `DefaultItem` as the zero-based index in the element's item order (nothing is
  selected when absent). A number box without a default shows 1, clamped into the range of the element
  (`policy-defaults.md` F2). A stored value always wins.
- E2E: `Gpedit_Options_Defaults` opens policies that are Not Configured and checks the readout: `MinMaxNumber` 25 (default and
  range), `RequiredNumber` 1, `LongNumber` 123456789012, `PlainText` "plain default", `ComboText` "Oslo", `StringCheck`
  checked, `UnsortedChoice` item 1, `AmpText` "Fish & Chips".

## 3. The current value is not shown

Failure mode: an Enabled policy shows the defaults instead of the stored values, an element that has no stored value (a
partial file) shows a stale value of another policy, the stored values are lost after an Apply and a reopen, a stored value of
another kind is shown as a number.

- Handling: the values come from `PolicyStateReader.Read` (`Elements`, by element id) of the side of the dialog. After a
  successful Apply the snapshot is read again and becomes the base of the list entries (section 10).
- E2E: `Gpedit_Options_Roundtrip` sets values of every kind in the dialog, presses Apply, closes and reopens the policy and
  checks the controls show what was entered.

## 4. Enabled in the wrong state

Failure mode: the controls are enabled in Not Configured or Disabled, stay disabled after the user selects Enabled, stay enabled
after the user selects Disabled again, a read-only dialog lets the user type, the "Show..." button works while the policy is not
Enabled.

- Handling: `Enabled = (selected state is Enabled) and not read-only`, set on every radio change and every load. The controls keep the
  values the user typed while they are disabled.
- E2E: `Gpedit_Options_Defaults` checks every option control is disabled at Not Configured and Disabled, enabled at Enabled,
  disabled again after Disabled is selected and that the typed value survives; `Gpedit_Options_List` checks the "Show..."
  button.

## 5. Number boxes

Failure mode: the spin step is 1 where `spinStep` says 5, Up passes the maximum or Down passes the minimum, the step is a
multiple of the step instead of a step from the current value, the box has spin buttons when `spin` is false, or a signed
spinner's existing range or automation behavior changes. A spin-enabled long decimal above `long.MaxValue` can also be accepted
as text and then replaced by an unrelated prior signed value when Up or Down is pressed; a bound or step above `long.MaxValue`
can be clipped before the spinner sees it. Other failures include a letter typed, a number above the declared range accepted,
soft ranges treated as soft, a thousands separator shown, or a typed or pasted number above `ulong.MaxValue` silently read as
`_last`. An overstrict guard can reject `ulong.MaxValue` or a blank intermediate edit.

- Handling: a decimal or long decimal box whose control says `spin` is not false is a `ClassicSpinBox`; it keeps the complete
  unsigned element bounds and `spinStep` for numeric policy controls. Decimal defaults to 0..2^32-1 and long decimal to
  0..`ulong.MaxValue`; an explicit element range narrows those bounds. Stepping uses a wide intermediate and clamps to that full
  range. Other classic spinner callers retain their signed `long` range and automation behavior. Without spin buttons the field is
  a plain text box with the same digit filter. Proposed text is at most 20 ASCII digits; nonempty text must parse as an invariant
  `ulong`, while blank text remains allowed during editing (section 19 says what it saves). The text is the plain invariant
  number. `soft` does not change the range (the engine ignores it, `E/Decimal_Soft_OutOfRange`).
- E2E: `Gpedit_Options_Numbers` checks range and step boundaries; `Gpedit_Options_UnsignedLongDecimalSpinner` checks the
  real policy field above `long.MaxValue`, at `ulong.MaxValue`, and with a full-width step. `Additions_UnsignedSpinnerFullRange`
  checks unsigned bounds and clamping, while `Additions_SpinnerRangeKeysAndText` keeps covering signed keys, buttons and
  automation. `Pol_Decimal_Required` (`spin="false"`) has no spin buttons; letters typed are ignored.

## 6. Text, combo box and multi-line boxes

Failure mode: the text box is longer than `maxLength`, the combo box is not editable, its suggestions are unsorted when they
should be sorted or sorted when `noSort` is set, the typed text is lost when a suggestion list opens, a multi-line box joins
its lines, an empty line stays in the value, an ampersand in a default disappears.

- Handling: a text box has `MaxLength = maxLength` (1023 when absent). An editable combo box applies the same `maxLength`
  (1023 when absent) to its inner text box, matching `TextBoxField`. A combo box is editable, its items are the suggestions
  sorted by culture ignore case unless `noSort`, its text is the value. A multi-line box accepts Enter, its value is its lines
  (empty lines are dropped by the engine). Text is never parsed for access keys.
- E2E: `Gpedit_Options_Choices` reads `I.ComboText` (sorted: Cairo, Lima, Oslo, Paris; the document order is Paris, Oslo, Lima,
  Cairo) and `I.ComboNoSortText` (Large, Medium, Small). Gap: the fixture lists the `noSort` combo box suggestions in
  alphabetic order already, so this check cannot tell a sorted list from an unsorted one. The `noSort` drop-down list
  (`Pol_Enum_NoSortDefaultItem`, Zulu, Alpha, Mike) does tell, and both kinds share the sorting code. The fixture is not
  changed in this piece (recorded for the audit). `Gpedit_Options_Numbers` types 13
  characters into `ShortText` (maxLength 12) and sees 12. `Gpedit_Options_Roundtrip` types two lines into `MultiLines`.

## 7. Drop-down lists

Failure mode: `defaultItem` is ignored, the sorted list changes which item is stored (the value is the displayed index instead
of the item), a sorted list is shown in document order, `noSort` is ignored, a required list has no selection.

- Handling: the control holds the display strings sorted unless `noSort`, with the original item index as the tag. The stored
  value is `ChoiceValue(original index)`. The default is `DefaultItem`, or nothing selected (OQ-O2).
- E2E: `Gpedit_Options_Choices` on `Pol_Enum_NoSortDefaultItem` (Zulu, Alpha, Mike; noSort; defaultItem 1): items in document
  order, selected item Alpha (index 1); on `Pol_Enum_DecimalItems` (Zero, One, Two, Three) the items are sorted (One, Three,
  Two, Zero) and choosing "Two" stores index 2.

## 8. Check boxes

Failure mode: the check box ignores `defaultChecked`, a boolean with no false value is stored as a number, the label is
parsed for an access key, a long label is clipped.

- Handling: a check box is a `BooleanValue`; the label is literal text (section 11).
- E2E: `Gpedit_Options_Defaults` (`StringCheck` is checked by default), `Gpedit_Options_Roundtrip` (toggle and reopen).

## 9. List elements and the Show Contents dialog

Failure mode: the "Show..." button is missing or does nothing, it opens an empty grid for a list that has entries, the plain
list shows two columns or the explicit list shows one, the columns are swapped (value first), a new row cannot be added
(the grid always ends with an empty row), a row cannot be edited or deleted, Cancel keeps the changes, OK drops the changes,
a plain-list empty value or an explicit-list empty name is accepted, an explicit row with a nonempty name and empty data is
refused, a duplicate is accepted, a message appears without moving the focus to the row, an untouched trailing row swallows
Enter or Escape so the dialog cannot accept or cancel, Enter after clearing a two-column row advances to the following row's
other column, the entered order is lost, the dialog does not block the policy dialog, or the policy dialog is not marked
changed after OK.

- Handling: the "Show..." button opens `ShowContentsDialog` (a classic dialog over `ClassicEditableGrid`): columns "Value" for a
  plain list, "Value name" and "Value" for an `explicitValue` list, the rows of the current list. OK rejects an empty plain-list
  value and an empty explicit-list name, but accepts empty data for an explicit row with a nonempty name. It still rejects the
  same explicit name twice (`DuplicateName`) and the same value twice in a plain list (`DuplicateValue`), keeping focus on the
  offending cell. Cancel changes nothing. OK with a changed list raises the change event of the pane. A list that is not changed is not
  marked.
- E2E: `Gpedit_Options_List` on `Pol_List_Plain`, `Pol_List_ExplicitValue`: columns and names, add rows by typing, delete
  one, OK, Apply, reopen and see the rows; Cancel keeps the old list; duplicate names still show the message and focus the cell;
  a plain empty value and an explicit empty name are refused; an explicit name-only row is accepted and shown again when Show
  Contents reopens. Enter on the untouched trailing row accepts a valid list and Escape cancels.

Large Show Contents grids have additional failure modes: a 4,000-row list eagerly creates every Grid and TextBox before the
modal is shown, blocking the editor; recycling a visible row can leave another row's text, read-only state, focus color, or UIA
id/name on the control; a cell edit can be lost if its row is recycled; row insertion/deletion can leave realized cell indexes
stale; `Rows` can accidentally return only visible rows and drop offscreen data on OK; the trailing new row can be duplicated or
lost; keyboard movement can stop at the viewport edge; and validation of a duplicate offscreen row can fail to scroll its cell
into view and focus it. Keep the full row data in the grid model, virtualize only the cell controls, refresh every recycled cell
from its row model and current index, and route keyboard moves and validation focus through the logical row indexes. The E2E
large-list case confirms the 4,000-row data, a bounded number of realized UIA cells, successful Show Contents opening,
editing/deletion, Apply, and a full 3,999-row reopen within measured time bounds.

The 4,000-row GUI subsection passed at 144 DPI (scale 1.5): Show Contents opened in 305 ms with 20 realized edit
controls; deleting the middle row produced 3,999 entries and Apply completed in 295 ms; reopening retained the expected
first, shifted, and final values. The measurements are recorded in `artifacts/e2e/visual/gpedit/gpedit-gpedit-options-list.json`.
All checks for `Gpedit_Options_List` passed in filtered run `20261128T100733Z-2abd448d`, recorded in
`artifacts/e2e/result-win-x64-e2e-20261128T100733Z-2abd448d.json`.

## 10. Removed entries of an additive list

Failure mode: `ListValue.Removed` is empty, so the engine cannot remove the entry the user deleted from an additive list and the
policy file keeps it; or it holds every entry; or it holds an entry that the user only edited; or it holds entries of another
policy. An implicit prefixed list can also leave a stale value when deleting or reordering shifts later generated names: old
`Item1=alpha`, `Item2=bravo`, `Item3=charlie`, then final `Item1=alpha`, `Item2=charlie` must remove both old `Item2` and old
`Item3`. Comparing only row data considers `charlie` kept and lets stale `Item3` survive. Duplicate data can hide this shift.
Treating an empty `valuePrefix` as absent also picks the wrong duplicate comparer in Show Contents.

- Handling: the base of a list is the list of the snapshot (`PolicyStateSnapshot.Elements`, with the stored value names).
  `PolicyListEntryRemoval.FindRemoved` supplies one pure removal calculation to callers. For `explicitValue`, it matches names case-insensitively;
  for an implicit list with `valuePrefix` present, even empty, an old row is kept only if a final row has the same generated
  name (`PolicyRules.ListEntryName`) and data; for an implicit list without a prefix, it preserves the existing data comparison.
  `ShowContentsDialog` uses the prefix-presence check when choosing its duplicate comparer. The writer still removes an old value
  only if its current data matches the old row, so a concurrent edit is retained. After a successful Apply the base is the new
  snapshot, so a second Apply is stable.
- E2E: `Gpedit_Options_List` seeds `Pol_List_Additive` Enabled with three entries, reorders and cancels, then deletes the
  middle row, presses Apply, and reopens with the removed value gone. It also seeds 4,000 User-side `Pol_List_ValuePrefix`
  rows, opens Show Contents, deletes a row, applies, and reopens with the remaining 3,999 rows. `PolicyListInstructionTests`
  additionally checks first and middle deletion, reorder, duplicate data, empty prefix, explicit and unprefixed compatibility,
  concurrent modification, repeated Apply, and a Registry.pol roundtrip.

Large-list removal has additional failure modes: keeping the old nested scan leaves removal quadratic, so 4,000 rows allocate
hundreds of megabytes and stall the dialog; indexing only one side can still make membership quadratic; using a single
case-sensitive comparer changes explicit names and prefixed stored names; folding data case changes the exact data check;
including data in explicit identity removes entries whose names still exist but whose values were edited; omitting data from
prefixed identity retains an old row after its value changed; deriving a prefixed old name for a non-null stored name changes
the identity of a row; failing to derive the old name only when it is null changes fallback behavior; treating null and empty
explicit names as equal changes the existing `string.Equals` result; and returning indexed rows instead of old snapshot rows
changes removal order and can lose the original name casing. The regression covers those identities and measures the actual
current `Bwc.Policy.dll` from the test host's output for the selected platform (x64 or ARM64), loading the
`Pol_List_ValuePrefix` fixture and measuring identical `ItemN=value-N` snapshot and final rows at 100, 1,000, 2,000 and 4,000
entries. The current assembly's semantic and allocation checks always run. Setting `BWC_POLICY_BASELINE_DLL` to a prior policy
assembly adds the optional old-versus-current allocation comparison. `artifacts/policy-list-0.2.1/list-benchmark.json` records
the measured row inputs, their hashes, assembly hashes and results.

The write of a large list can be quadratic too: when the write plan searches all planned writes for every new row, the save of
4,000 rows takes hundreds of milliseconds. The dialog is locked during a save, so an OK that is pressed right after Apply does
nothing and the dialog stays open. `PolicyStateWriter` searches only for a slot that the plan has already. `Gpedit_Options_List`
presses OK as soon as Apply is grey and opens the policy again.

## 11. An ampersand becomes a mnemonic

Failure mode: "Name & address:" shows "Name  address:" with a letter underlined, "Fish && Chips:" collapses to one
ampersand, two labels that share a letter make the dialog throw, Alt+letter focuses an option control, a check box or drop-down
item loses its ampersand.

- Handling: every label, check box text and button text of the pane is created with the literal-text flag; the items of a
  drop-down are plain strings. None of them registers an access key.
- E2E: `Gpedit_Options_Literal` on `Pol_Amp_LabelSingle` and `Pol_Amp_LabelDouble`: the UIA names of the text box, check box,
  number box and drop-down keep the `&`, "Fish && Chips:" keeps both, the dialog does not throw, Alt+N does nothing.

## 12. Apply and dirty wiring

Failure mode: changing an option does not enable Apply, Apply is enabled at open, a typed value is lost by a move, `ReadValues`
returns the values of the previous policy, Apply writes the pane defaults when the policy is switched from Disabled to Enabled
without touching the pane (the defaults must be written), a comment-only change writes the option values, an unchanged OK writes
anything, or a successful Apply of an all-unchecked boolean policy resets the open dialog to Disabled and blocks a following
option edit.

- Handling: every control raises the change event of the pane (not while loading). `PolicyOptionsView.ReadValues` reads the
  controls (an element without a control keeps its read value). Switching to Enabled is a state change, so the values (the
  defaults) are written by Apply. A comment-only change builds no edit (G3a). After a successful Apply, the fresh snapshot is
  used for the stored option values and conflict baseline, while the dialog keeps the state the user submitted as its clean
  editing baseline. This matters because the reader classifies an all-unchecked boolean policy as Disabled; that readback must
  not disable controls before the user can change an option. If the post-save snapshot is unreadable, the dialog clears and
  disables the state controls and shows the unreadable notice.
- E2E: `Gpedit_Options_Roundtrip` checks Apply is disabled at open, enabled after one edit of each control kind, disabled after
  Apply; the dirty readout is 1; its boolean case applies the all-unchecked defaults, checks one box, applies again and reopens
  with the enabled state and value; `Gpedit_Options_Defaults` selects Enabled and applies without touching the pane and the
  reopened controls show the defaults.
- Piece P22 (0.4.1), rows W22 and W23 of `gpedit-dialog.md`: the option baseline is the snapshot the dialog opened with (or the
  last state Apply). A comment-only Apply updates only the comment baseline, so an option change another program saved meanwhile
  is still a conflict on the next option Apply (W22). The options matter only in Enabled: an option touched in Enabled does not
  keep Apply enabled after the user chooses Not Configured or Disabled, when the state and the comment are the saved ones (W23).
  No E2E check of W23 exists yet.

## 13. Validation messages and focus

Failure mode: a required field accepts an empty value, the message names no field, a number out of range is accepted or
silently clamped without a message, the message text is another one than classic's, the dialog closes after the message, the
focus is lost or stays on OK, the dirty state is lost, a second message hides the first.

- Handling: Apply and OK run `PolicyEditValidator` over the edit and show the first problem. Mapping (the caption of an
  element problem names the field: the label without its colon, the element id when it has none):

  | Problem | Message of classic |
  | --- | --- |
  | Required (text, combo box, number) | `SettingControl.Validate`, caption "Field "{0}" is required" |
  | Required (multi-line box) | `MultiTextBoxControl.Validate.Empty` |
  | Required (list) | `ListBoxControl.Validate` caption "Error in field "{0}"" |
  | BelowMinimum, AboveMaximum | `NumericControl.Validate.Min` and `.Max` (the limit, and the entered number); the box is reset to the limit |
  | TooManyLines | `MultiTextBoxControl.Validate.Count` |
  | TooLong (multi-line box) | `MultiTextBoxControl.Validate.Length` |
  | TooLong (text, combo box), InvalidCharacter, EntryEmpty, EntryNameMissing, DuplicateEntry | the matching `ListBoxDialog.Validate` text when a list entry; otherwise the neutral text of G3a |

  The dialog stays open, keeps its state and stays dirty; after the message is closed the focus is on the offending control.
  Classic shows no message for BelowMinimum and AboveMaximum: it writes the limit and closes. The message is a declared
  difference (`policy-save.md` V8).
- E2E: `Gpedit_Options_Validation`: `Pol_Text_Required` (empty: caption and focus on `textBoxRequired text:`), `Pol_Decimal_MinMax`
  (5: minimum message, box shows 10, focus on the number box; 600: maximum message, box shows 500), `Pol_MultiText_Limits`
  (empty: empty message; four lines: count message; one line of 25 characters: length message; two lines of 15 characters: saved,
  because the limit of 20 is per line), `Pol_Text_ComboBoxNoSortRequired` (empty: required). Each refusal checks the
  list State is still Not configured and Apply is still enabled. The fixture has no required list element, so the
  `ListBoxControl` message is not driven (gap, recorded in the audit).

## 14. Tab order drift

Failure mode: Tab skips the option controls, visits them after Help or after OK, visits them in the wrong order, stops on a
label or on the pane, visits a disabled control, enters the grid cells of a list (the list has only its button), Shift+Tab
goes another way, the base order of G3a breaks.

- Handling: the dialog handles Tab itself (tunneling, before the base): previous, next, the three radio buttons, comment,
  supported on, the enabled option controls in presentation order (the text of a number box; the box of a combo box), help, OK,
  Cancel, Apply (when enabled). Shift+Tab is the reverse. A disabled control is skipped.
- E2E: `Gpedit_Options_TabOrder` enables `Pol_Amp_LabelSingle` and checks the focus after each Tab from Supported on:
  the four option controls, then Help, OK, Cancel; Shift+Tab goes back through them; at Not Configured Tab goes from Supported
  on to Help.

## 15. Layout

Failure mode: a control is not where the probe has it, a number box is as wide as the pane, a long label pushes the control out
of the pane, the pane does not scroll when its controls are taller than it, the pane scrolls sideways, a control overlaps another,
the layout is off at 150 or 200 percent.

- Handling: the rows are placed in DIPs from the probe (section above) and re-laid out when the pane is resized. Labels and
  check boxes wrap at the pane width less the scroll bar (OQ-O6). The pane scrolls vertically.
- E2E: `Gpedit_Options_Layout` on `Pol_Amp_LabelSingle` (text box, check box, number box, drop-down): the sizes of the number
  box (120 x 23), the text box (220 x 23), the drop-down (143 x 24) and the check box height (22), the gap from label to
  control (6), and that no two controls overlap, all with a tolerance of 2.5 DIP; the rows follow each other without a gap
  larger than 6 DIP.

## 16. Previous Setting and Next Setting

Failure mode: the pending option change is lost or applied without validation when the user moves, the new policy shows the
values of the old one, the values typed for one policy appear in the next, a validation problem moves anyway.

- Handling: a move applies a pending change exactly like Apply (G3a, OQ-D1), including the option validation; on a problem it stays
  with the message. The pane is rebuilt from the new policy.
- E2E: `Gpedit_Options_Elements` types into the first policy, presses Next, checks the new controls and defaults, presses
  Previous and checks the applied value came back.

## 17. Strings

Failure mode: a resource entry is missing and the message shows the key name; text of classic is copied into code.

- Handling: `OptionsStrings` returns the key name when an entry is missing, so a blank message shows in review. All messages
  are in `Strings/en-US/Options.resw`; `npm run validate` compares the texts with `string-parity.json`.
- E2E: the validation test compares the message caption and text with the expected resource text.

## 18. Findings of the first E2E runs

Run 1 (before any product code, the tests compiled): all 11 `Gpedit_Options_*` tests failed, because the pane had no controls.
Run 2 (first product code): 6 passed (Elements, Defaults, Numbers, Literal, TabOrder, Navigation), 5 failed. Run 3 (after the
fixes below): 11 of 11 passed, 252 checks, none failed. What the runs showed:

- Tab through a tunneling `PreviewKeyDown` on the dialog root works: the base handler does not move the focus a second time.
- Layout: a canvas that is shorter than the scroll viewer is centered in it (the first label was 94 DIP down). The pane canvas is
  aligned top left.
- Dirty at open: a check box and a drop-down report their change synchronously while the pane loads, a text box reports it late.
  A flag set by the controls made Apply enabled at open. The dialog now compares the values with the values taken after the load
  (or the last Apply), so only a real difference enables Apply, and a typed value that is typed back counts as no change.
- An editable combo box handles Enter and Escape itself, so the dialog base never saw them and Escape no longer closed the
  dialog. With a closed list, the dialog takes Enter as OK and Escape as Cancel (as classic does for an edit control).
  Focus given to the combo box by automation is passed on to its text box.
- Additive list: the seed of the first draft stored the entries under the names 1, 2, 3, which no list with no `valuePrefix` does
  (the engine names each entry after its text). The engine then wrote the entries again under their own names. The seed now
  uses the engine's names; the check expects the removed entry as `bravo=bravo`. A list with a `valuePrefix` is not driven
  by an E2E check (no such list in the fixture): recorded as a gap.
- The base dialog lays out every control it has created, once, when it is shown, from the template rectangle. The pane lays itself
  out again in `OnDialogLoaded` and after every resize, so the base layout never remains. The base keeps the controls of earlier
  policies in its list (no tab stops, so no effect except a few kilobytes per move).
- Gaps (no fixture element drives them): a required list (the message of `ListBoxControl.Validate`), a list with a
  `valuePrefix`, a `noSort` combo box whose document order is not alphabetic, and a text box longer than its limit pasted at once.

## 19. An edit that saves something else than the pane shows (0.4.2)

This section was written before the change. The tests are `Gpedit_Options_EmptyNumber`, `Gpedit_Options_StoredLineBreaks` and
`Gpedit_Options_SharedValueName`.

An empty number box. Ways it fails:

- A required number is cleared by keys (100, then Backspace three times). Each key press was kept as the last valid number, so the
  empty box saved 1, a number nobody chose, and the dialog closed. Expected: the message of a required field, the focus on the
  box, nothing written, the dialog open and dirty.
- The stored value of the element is taken for the missing one, so clearing a required number that is stored saves the old
  number without a word. The pane must leave the element out of the edit when the box is empty.
- A number that is not required is cleared and the save writes the rest of the last key press. Expected: the number the box had
  before the edit (the stored one, or the default). Nothing changed then, so Apply is disabled when nothing else was edited.
- After such a save the box stays empty while the file holds a number. Expected: the box shows the saved number again.
- The refusal names no field, or a second try with a typed number is still refused.

A stored text that the box cannot show as it is. A one-line WinUI box cuts a text at its first line break, and a box with
more lines returns CR for every line end. Another program can store a line break in a text (REG_SZ) option, and a comment can hold
LF. Ways it fails:

- The text option of a policy holds two lines. The user changes another option of the same policy, or only opens the policy and
  presses OK: the text is saved cut at the first line break. The same for the inner box of an editable combo box, which exists only
  after the pane has loaded.
- The policy opens with Apply enabled, because the text of the box differs from the stored text.
- An edit at one end of the text rewrites every line end of the rest.
- A line of a multi-line value that holds a line break itself (REG_MULTI_SZ allows it) becomes two lines when something else is
  saved.
- The one-line box takes line breaks for every text, so Enter no longer presses OK. The box may take them only while its stored
  text has one.
- The stored text is longer than the limit of the box, and showing it cuts it.

Handling: the text boxes, the inner box of a combo box and the multi-line box give the stored value back until the user edits
them (`ClassicEditText`). A changed text keeps the stored line ends of the part that was not edited.

A policy that shares its value name with its own option (81 policies of Windows, for example the time of the daily scan of
Microsoft Defender). It read Not configured right after it was saved as Enabled. The rule is the engine's (`policy-state.md`); the
test here is the whole way: Enabled, 120, OK, the list says Enabled, and the policy opens again as Enabled with 120. The number 0
is saved too, but it reads as Disabled, because the file holds one number for both (`policy-state.md`, section 1). Disabled
over any other number removes it.
