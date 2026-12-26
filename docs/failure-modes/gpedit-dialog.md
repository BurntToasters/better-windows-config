# Local Group Policy Editor setting dialog failure modes

Scope: piece G3a of release 0.2.0. The policy-setting dialog frame in `src/Bwc.Gpedit.Editor/Dialog`: the title and header row,
Previous Setting and Next Setting, the three state radio buttons, the Comment box, the Supported on box, an empty and correctly
sized Options pane (piece G3b fills it), the Help pane, and OK, Cancel and Apply. In `src/Bwc.Gpedit`: the wiring of the result
list's edit request (`GpeditRootView.Editor.cs`) and the in-memory apply seam. Nothing is written to disk: save wiring is piece
G4, which replaces the one apply seam named in section 8.

Evidence (untracked, local): `docs/parity/oracle/gpedit/gpedit-forms.json` (the Editor form of the WinForms assembly: the client
size, the minimum size, the anchors, the tab indexes, the control texts) and `artifacts/oracle/gpedit/probe.json` (steps
`options-dialog` and `byteorder-*`, classic at 192 DPI, so every pixel value is halved to DIPs). Facts used:

- The client is 684 x 604 DIP. The minimum window size is 700 x 640 DIP, which is a client of 684 x 601 (the frame is 16 x 39).
  The form has a sizing border and a maximize box and no minimize box. BWC keeps its dialog frame without a maximize box
  (declared difference, section 4).
- The header row holds a 16 x 16 icon, the policy name, and the Previous Setting and Next Setting buttons. The name label is 340
  DIP wide and the buttons follow it (they do not move when the form grows).
- Below it: the three radio buttons Not Configured, Enabled and Disabled (access keys C, E, D) in a column, then the Comment
  label with a multi-line box (4095 characters at most) and the Supported on label with a read-only multi-line box.
- Below that a split container: Options (a scrolling pane that holds the option controls) left, Help (read-only text) right,
  split 301 | 5 | 372 DIP at the default size. Both panes grow with the form.
- OK, Cancel and Apply sit at the bottom right. Apply starts disabled. The probe tab order is Previous Setting, Next Setting,
  the selected radio button, Comment, Supported on, Help, OK, Cancel (a disabled control is skipped). Focus starts on
  Previous Setting.

Declared differences from classic (the audit lists them): no maximize box; the Options pane is empty until G3b; the three radio
buttons are each a tab stop (the shared dialog base gives every control a fixed tab stop, classic stops only on the selected
radio button); the 16 x 16 icon is the module icon of a policy setting or the glyph that stands in for it.

Unknown (recorded, not guessed):

- OQ-D1: what classic does with unsaved changes when Previous Setting or Next Setting is pressed. The probe never pressed them
  with a change pending and the forms data holds no message for it. Until oracle group C settles it, BWC applies the pending
  change to the in-memory file exactly like Apply, moves on, and if the change does not validate stays on the current
  policy with the message (section 9). No prompt is shown. This loses nothing and asks nothing.
- OQ-D2: whether Previous Setting is disabled on the first policy and Next Setting on the last, or whether they wrap. BWC
  disables them.
- OQ-D3: the title label for a name longer than 340 DIP. BWC trims with an ellipsis and keeps the full name in the UIA name.
- OQ-D4: whether OK with nothing changed counts as a change for the version. BWC applies nothing and writes nothing, as the
  oracle driver document records for classic ("An OK with no change writes nothing").

This file was written before the code. Each section lists how a behavior can fail, the design choice that prevents it and the
E2E check that catches it. Every `Gpedit_Dialog_*` test writes its checks to the E2E result artifact under the ids
`gpedit.dialog.<test>.<check>` and a JSON measurement file with a picture under `artifacts/e2e/visual/gpedit/`
(`gpedit-<test>.json`, `gpedit-<test>.png`). The host is `BwcGpedit.exe` of the E2E flavor over the fixture templates
(`BWC_E2E_ADMX_ROOT`) and a sandbox policy object (`BWC_E2E_GPO_ROOT`), seeded by `GpeditSandbox.SeedStandard` as the list
tests do. Two seams, compiled only under `BWC_E2E`:

| Variable | Meaning |
| --- | --- |
| `BWC_E2E_GPEDIT_NO_DIALOG` | `1` makes the edit request only raise the event and count (the G1 list test relies on it); the support code sets it unless a test asks for the dialog |
| `BWC_E2E_GPEDIT_READONLY` | `1` makes the in-memory store report read-only, to exercise the read-only path before G4 detects it |

The dialog publishes its state in the E2E flavor as the UIA help text of `DialogRoot` (`Key=Value;` pairs: `Policy`, `Side`,
`State`, `Dirty`, `Index`, `Count`, `ReadOnly`, `Applies`), the way the main view does. The ship flavor sets none of it.

## 1. Wrong initial state

Failure mode: the dialog shows Not Configured for an Enabled policy, reads the wrong side for a class Both policy, shows the
comment of another policy, or shows a state for a file that could not be read.

- Handling: the state is `PolicyStateReader.Read(policy, document)` over the document of the side the request names
  (`GpeditPolicyEditEventArgs.Side`), never over the other side. The comment is `CmtxDocument.GetComment(namespace, name)` of
  the same side. A side whose policy file could not be read (a null document) opens the dialog read-only with Not Configured
  selected and no radio changeable (section 10), because classic does not open in that case and BWC must not invent a state.
  A state that the reader cannot compute is treated the same way.
- E2E: `Gpedit_Dialog_InitialStates` opens a policy of each state (Enabled, Disabled, Not Configured) and a class Both policy on
  both sides (Enabled with a comment on the computer side, Disabled with no comment on the user side) and checks the radio
  buttons, the comment text and that Apply is disabled.

## 2. Header texts

Failure mode: the title bar and the name label disagree, the name is not the policy display name, a long name pushes the
buttons away, the Supported on text or the Help text is blank, or the Help text is the category text.

- Handling: the window title and the name label are `PolicyDefinition.DisplayName`; the Supported on box is
  `SupportedOnText`; the Help box is `ExplainText`. The name label has a fixed width (340 DIP) and trims with an ellipsis;
  its UIA name is the whole text.
- E2E: `Gpedit_Dialog_Frame` checks the window title, the label, the Supported on box and the Help box against the fixture
  strings of `Pol_Class_Machine`.

## 3. An ampersand becomes a mnemonic

Failure mode: the policy "Research & Development flag" shows as "Research  Development flag" or underlines a letter, or a
second dialog text with the same letter makes the dialog throw "The mnemonic ... is used by both".

- Handling: every control that shows template text (the name label) is declared with `LiteralText`. The window title, the Help
  box and the Supported on box are plain text and never parsed. The fixed texts of the dialog (Previous Setting, Not
  Configured and the rest) are parsed as classic does, with distinct letters (P, N, C, E, D, A).
- E2E: `Gpedit_Dialog_Literal` opens the ampersand policy and checks the title, the name label and the UIA name keep the `&`
  exactly, and that Alt+E still selects Enabled (the real access key works).

## 4. Layout and resize drift from the forms data

Failure mode: the client size is not 684 x 604 DIP at the default, a control sits in another place, the panes do not grow with
the window, the buttons do not stay at the bottom right, the dialog can be dragged below its minimum, or the layout is off at 150
or 200 percent because it was built from dialog units instead of DIPs.

- Handling: the layout is computed in DIPs from the form (header fixed, radio column fixed, Comment and Supported on boxes
  stretch to the right edge, split height and width follow the client, the split keeps the 301 : 5 : 372 proportion, OK, Cancel
  and Apply are anchored to the bottom right), in `OnClientResized`, so it is exact at every DPI. The client is sized to
  684 x 604 DIP after the template size, and the minimum client is 684 x 601 DIP. The dialog is `Resizable` and keeps no
  maximize or minimize box.
- E2E: `Gpedit_Dialog_Frame` compares every control rectangle with the forms data (tolerance 2 DIP) and the client size.
  `Gpedit_Dialog_Resize` grows the window by a fixed amount and checks the anchored controls, then shrinks it far below the
  minimum and checks the client stops at 684 x 601 DIP and the controls are still where the form puts them.

## 5. Focus, tab order and keys

Failure mode: focus starts on OK or on the radio buttons, Tab skips Comment, the Comment box eats Enter so OK never runs (or
Enter in the Comment box closes the dialog and loses the line break), Escape does not cancel, Alt+letter does not reach the
buttons, an access key is used twice.

- Handling: the template order is Previous Setting, Next Setting, the three radio buttons, Comment, Supported on, Help, OK,
  Cancel, Apply, and the first control takes the focus. OK is the default button and Cancel is id 2. Comment is multi-line, so
  Enter inserts a line break there and presses the default button elsewhere (the shared base does both).
- E2E: `Gpedit_Dialog_Frame` reads the UIA focus at open (Previous Setting) and after each Tab and compares the order with the
  list above, with Apply disabled and so skipped; it checks the control names (UIA names without the marker).

## 6. Apply enabled when nothing changed

Failure mode: Apply is enabled at open, stays enabled after Apply, is disabled after the user changed a state, ignores a
comment-only change, or stays enabled when the user changed the state and changed it back.

- Handling: the dialog keeps a baseline (the state and the comment as last applied or read). Dirty is "the selected state or the
  comment differs from the baseline" (plus the Options pane through `MarkDirty`, for G3b). Apply is enabled exactly when dirty
  and the dialog is not read-only. A successful Apply or a move to another policy sets the baseline to the new values.
- E2E: `Gpedit_Dialog_ApplyOk` checks Apply disabled at open, enabled after a radio click, disabled after clicking back to the
  start state, enabled after typing a comment, disabled after Apply.

## 7. Apply and OK

Failure mode: OK with no change still applies (changes the document, or the version later), OK with a change does not apply,
Apply closes the dialog, OK leaves the dialog open, the list keeps the old State or Comment, a validation problem is applied
anyway, or the apply throws into the UI thread.

- Handling: Apply builds a `PolicyEdit` from the selected state (the Options pane supplies the element values, none until G3b),
  checks it with `PolicyEditValidator` and applies it to the in-memory document of the side with `PolicyStateWriter.Apply`; the
  comment goes to the side's `CmtxDocument`. Nothing is applied when the edit has a problem. After a success the host rebuilds the
  State and Comment cells (the list is rebuilt with its selection kept by tag). OK applies when dirty and then closes; with no
  change it closes and applies nothing. Cancel, Escape and the caption close box never apply. An exception from the engine (a
  template that the document refuses) is caught, logged, shown as a message and leaves the dialog open and the document as the
  engine left it.
- E2E: `Gpedit_Dialog_ApplyOk` sets Disabled and a comment on `Pol_Class_Machine`, presses Apply (the dialog stays, Apply goes
  disabled, the list behind shows Disabled and Yes), presses OK (the dialog closes), reopens the policy and checks the state and
  the comment stayed in memory. `Gpedit_Dialog_Cancel` changes a state, presses Cancel and checks the list is unchanged.

## 8. A write to disk by accident

Failure mode: Apply or OK writes the policy file, the version file or the comment file, or calls a refresh; the real policy of
the machine changes in a test.

- Handling: `Bwc.Gpedit.Editor` names no file API (the writer guard `scripts/check-policy-writer.js` scans it). The dialog calls one
  interface, `IPolicyEditStore.Apply`. In G3a its only implementation changed the models of the loaded snapshot; from piece G4 on
  it is `PolicySaveStore` (`src/Bwc.Gpedit/Save`), which saves through `PolicySave.Save` (section 15). The harness hashes the real
  policy folder around every unelevated run (`gpo.real-unchanged`).
- E2E: G3a hashed the sandbox files around an Apply and OK and required them equal. G4 changed the test and renamed it
  `Gpedit_Dialog_OkSaves`: the hashes must differ afterwards, the list shows the saved state, and the saved bytes stay after the
  editor exits. The run artifact holds `gpo.real-unchanged`.

## 9. Previous Setting and Next Setting

Failure mode: they move through the wrong list (all policies instead of the shown list, or the sorted order ignored), include
the folder rows, do not stop at the ends, move a class Both policy to the other side, lose the typed comment, lose or silently
drop the pending state change, leave the title and the other texts of the old policy, or leave the list selection on the first
policy.

- Handling: when the dialog opens, the host gives the dialog the policy rows of the shown list in display order (folder rows are
  left out) and the position of the opened one. Each row carries its side, so a class Both policy stays on the side of its list.
  Previous Setting is disabled at the first policy and Next Setting at the last. A move first applies a pending change as Apply
  does (OQ-D1); if that fails validation the dialog stays on the policy with the message and nothing moves. A move then reads
  the new policy exactly as at open: the title, the radio buttons, the comment, the Supported on box, the Help box, a clean
  baseline and Apply disabled. When the dialog closes the host selects the row of the last policy shown and gives the list the
  focus.
- E2E: `Gpedit_Dialog_PreviousNext` opens the third row of Basics, checks Next goes to the fourth policy by title, Previous
  comes back, the first policy has Previous disabled and the last has Next disabled; it changes the comment, presses Next and
  Previous and checks the comment is back and the list shows Yes; a category with one policy and folders (the BWC Oracle user
  node) has both disabled; after closing, the selected list row is the last policy shown.

## 10. Read-only mode

Failure mode: in a read-only store the radio buttons still change, Apply or OK writes, or the dialog looks the same and the user
cannot tell why nothing happens.

- Handling: `IPolicyEditStore.IsReadOnly` (false in G3a, G4 fills it from the access check and the Windows edition) and an
  unreadable side both put the dialog in read-only mode: the radio buttons are disabled, the Comment box is read-only, Apply is
  disabled, OK closes the dialog without applying, and Previous and Next still move. The notice text itself is G4's.
- E2E: `Gpedit_Dialog_ReadOnly` starts with `BWC_E2E_GPEDIT_READONLY=1` and checks the radio buttons are disabled, the comment is
  read-only, Apply is disabled, OK closes the dialog and the state of the list row did not change.

## 11. Validation problems

Failure mode: an Enabled edit that the engine refuses (an empty required element) is applied, the message is missing or has no
field name, the dialog closes after the message, or the dirty state is lost.

- Handling: the problems come from the validator. The first problem is shown in a classic message box owned by the dialog
  (caption "Group Policy"); a required element uses the "Field ... is required" caption with the field label of the
  presentation (or the element id). The other kinds use a neutral text until G3b maps every kind. The dialog stays open, keeps
  the selected state and the typed comment and stays dirty. Until G3b adds the Options pane an Enabled policy that has a
  required element cannot be applied, and the message says so.
- E2E: `Gpedit_Dialog_Validation` opens `Pol_Text_Required`, selects Enabled and presses OK; the message box appears with the field
  caption, Enter dismisses it, the dialog is still open with Enabled selected and Apply enabled, the list State is unchanged.

## 12. Closing and focus

Failure mode: the owner stays disabled, focus is lost to another window, the list loses the selected row, a second dialog opens
over the first (Enter twice, a double click that arrives twice), or the process is left with a hidden window.

- Handling: the base dialog restores the owner on every close path. The view keeps one dialog at a time: a request while one is
  open is ignored. After the dialog closes, the list is selected on the last policy shown and has the focus. A dialog that fails
  to build or show is logged and the owner is restored by the base.
- E2E: `Gpedit_Dialog_Frame` closes with Escape and checks the owner window is enabled, the list holds the focus and the same
  row is selected; `Gpedit_Dialog_InitialStates` opens the dialog repeatedly by Enter and a double click.

## 13. Strings

Failure mode: a resource entry is missing and the control shows the key name or nothing; text copied from classic beyond the
control labels.

- Handling: the dialog accessor (`DialogStrings`) returns the key when an entry is missing, so a blank control cannot pass
  review. `Strings/en-US/Dialog.resw` holds only the control labels of the form and the two messages above; the checker
  `npm run validate` compares the texts with `string-parity.json`.
- E2E: the frame test compares the UIA names of the controls with the expected labels.

## 14. Findings of the first E2E runs

1. Before the product code existed, all 10 `Gpedit_Dialog_*` tests failed (5 checks passed, 27 failed); every `.opens` check failed
   because no dialog appeared.
2. With the dialog, 8 of 10 passed. The Frame and Resize tests failed only on the icon (`pictureBox`) and the Options pane
   (`flowLayoutPanelDynamic`), which were missing: the two extra parts were added to the surface by way of the parent of the OK
   button, which is not the surface. They are now added to the canvas that the dialog base builds, and the dialog throws when it
   cannot find that canvas, so this cannot fail silently again. All other rectangles matched the expected layout.
3. The final run of the 10 tests passed (145 checks passed, 0 failed).
4. For piece G3b: the Options pane (`OptionsPane`) is outside the tab order of the dialog base, which follows the template controls
   only. G3b must either add its controls to the template or extend the tab order.
5. For piece G4: replace `InMemoryPolicyEditStore` with a store that saves; `PolicySettingDialog` and the wiring in
   `GpeditRootView.Editor.cs` need no other change.

## 15. Saving from the dialog (piece G4)

This section was written before the code (dispatch T). It replaces what sections 7, 8 and 10 say about writing: from G4 on, OK
and Apply save the local policy object byte for byte as classic `gpedit.msc` does, through `PolicySave.SaveWithBaseline` and one
`GpoStore.Save` (`docs/failure-modes/policy-save.md`). The tests are in `tests/Bwc.E2E/Gpedit/Replay`
(`Gpedit_Replay_*`, `Gpedit_Save_*`, `Gpedit_Dialog_Defaults`, `Gpedit_Dialog_ConcurrentFieldConflicts`,
`Gpedit_Options_List_EmptyRefused`, `Gpedit_ReadOnly_Notice`) and
write their checks under the ids `gpedit.replay.*`, `gpedit.save.*`, `gpedit.dialog.defaults.*`, `gpedit.options.listemptyrefused.*`
and `gpedit.readonly.notice.*`. The replay tests also write `artifacts/e2e/visual/gpedit/gpedit-replay-<name>.json`: the size and
SHA-256 of every file of every step as classic captured it and as the editor saved it. It holds no time, so a second run with the
same code writes the same bytes.

The contract the code must meet (the names are the ones the tests look for):

1. The store seam. `IPolicyEditStore` has one implementation in the ship build: a store over `SystemGpoStorePolicy` that calls
   `PolicySave.Save`. `InMemoryPolicyEditStore` exists only under `#if BWC_E2E`. The E2E flavor uses a sandbox store over
   `BWC_E2E_GPO_ROOT`, and a deny-all policy when the variable is unset.
2. The side is the side of the request (`PolicyRef.Side`), one `PolicySave.Save` per side. It is never derived from the policy class.
3. After a successful save the host replaces the loaded model with a snapshot read back from disk and rebuilds the list rows. The
   dialog baseline (state, comment, option values) becomes what was saved.
4. A failure of the store becomes a message box owned by the dialog whose text has the automation id `DialogSaveError.<Kind>`:
   `ReadOnlyFile` (`ReadOnlyTarget`), `Malformed`, `LockTimeout` (and `LockUnavailable`), `InUse`, `Partial` (a save that wrote some
   files before it failed: `GpoStoreException.WrittenFiles` is not empty), `OutputTooLarge`, `RefreshFailed`, and `Failed` for the rest (`Io`,
   `BackupFailed`, `PolicyDenied`). Each kind has its own text. The dialog stays open, keeps the pending change and stays dirty.
5. A read-only store (`GpoAccess.Check`: not elevated, no write access, Home) shows the notice `GpeditReadOnlyNotice` in the
   window and `DialogReadOnlyNotice` in the setting dialog. In read-only mode OK and Apply are disabled or show the notice; OK
   never closes the dialog without saying why.
6. The option controls load the values of `PolicyDefaults.For(policy)` when Enabled is chosen on a policy that was not Enabled.
7. A same-field edit that diverged after the dialog opened shows `DialogSaveConflict`, keeps the pending controls dirty, and writes
   nothing. The user can review the current policy, then retry the edit. The store reads the files again on a conflict and the host
   replaces its model when the setting dialog closes, so the next dialog opens on the current values (W21).

| Id | Way it fails | Expected | E2E check |
|---|---|---|---|
| W1 | A class Both policy saved under one root writes the files of the other side, or the dialog derives the side from the policy class. | Only the side of the request changes; every file of the other side stays absent or as it was. | `Gpedit_Replay_GroupA`: `A/Both_UnderComputer_Enabled`, `A/Both_UnderUser_Enabled`, `A/Both_Computer_Then_User`, `A/Both_UnderComputer_CommentOnly`, `A/Both_UnderUser_CommentOnly` |
| W2 | The dialog or the store writes although the edit has a validation problem (an empty required text, an Enabled list with no rows). | A message box, the dialog stays open and dirty, no file locked or changed, no refresh. | `Gpedit_Options_List_EmptyRefused` (hashes of the five files); `Gpedit_Replay_GroupB_ElementKinds`: `B/Pol_Enum_StringItems` and `B/Pol_List_Plain` operation 0 |
| W3 | Another process holds the write lock file. The save waits for ever, hangs the window, or reports a generic failure. | After the lock timeout (15 s) the message `DialogSaveError.LockTimeout` appears; the window does not stay unresponsive; the dialog stays open; nothing is written; OK saves once the lock is free. | `Gpedit_Save_Errors_LockHeld` |
| W4 | `Registry.pol` has the read-only attribute and the save clears it, writes the other files first, or shows a generic text. | `DialogSaveError.ReadOnlyFile`, the attribute is kept, no file of the five changed (the store checks every target before its first write), OK saves once the attribute is gone. | `Gpedit_Save_Errors_ReadOnlyFile` |
| W5 | `Registry.pol` turned malformed between open and save and the save overwrites it, or works from the model of open time. | The store reads under the lock, finds the malformed file and throws `Malformed`; `DialogSaveError.Malformed`; the bad file is left as it is; nothing else is written. | `Gpedit_Save_Errors_MalformedAtSave` |
| W6 | A save writes some files and then fails (a comment before `Registry.pol`, or `Registry.pol` before `gpt.ini`) and the dialog says "not saved", keeps the old model, or drops the pending edit. | The store does not roll back. It reads the snapshot again and rethrows the original partial failure with its `WrittenFiles`; the dialog says which files were written (`DialogSaveError.Partial`), updates the host model/list from disk, rebases state, comment, and option comparisons to that disk snapshot, and preserves the user's controls. An explicit recovery-dirty flag keeps Apply and OK from silently skipping incomplete store work. A failure before any write leaves the snapshot and host untouched. A failed reread is logged and does not replace the original save error. While saving, mouse input cannot change radios, comment or options. | Adapter: `tests/Bwc.Policy.Tests/Golden/PolicySaveStoreTests.cs` (both partial-write orders, zero-write failure, retry and reread failure). Engine: `tests/Bwc.Gpo.Tests/GpoSaveTests.cs` (`WriteObserver`, `WrittenFiles`). The message mapping is covered by `Gpedit_Save_Errors_TextsDiffer` for the three kinds a user can cause |
| W7 | The refresh after a write fails and the dialog treats the save as failed (the user saves again and the version rises twice), or hides the failure. | `RefreshFailed` is a notice, not an error: the files are on disk, the model is replaced, the baseline is clean, and the message `DialogSaveError.RefreshFailed` says the change takes effect at the next policy refresh. | none through the window (the sandbox refresher only records). Engine: `GpoSaveTests` |
| W8 | The loaded model is not replaced by the saved result: the list shows the memory edit, F5 shows something else, or the dialog reopens with the pre-save state. | After OK the list shows the saved state and comment; the dialog reopens clean with the saved values; after F5 the same; F5 writes nothing. | `Gpedit_Save_ModelReplaced` |
| W9 | Cancel after Apply reverts the change, saves again or writes a version bump; OK after Apply writes again. | Apply writes the files of the capture; Cancel changes nothing; OK after Apply (nothing pending) writes nothing. | `Gpedit_Replay_GroupA`: `A/Machine_Apply_Cancel`, `A/Machine_Apply_OK` |
| W10 | Previous Setting or Next Setting drops a pending change, or moves on and leaves it unsaved while the list claims it is saved. | The pending change is saved (OQ-D1), then the dialog moves; if the save fails the dialog stays on the policy with the message. The policy left behind shows its saved state, and returning to it shows the saved values with Apply disabled. | `Gpedit_Save_PreviousNextSavesPending` |
| W11 | In read-only mode OK closes the dialog with no word and the user believes it was saved; or the window shows no sign that it cannot save. | `GpeditReadOnlyNotice` in the window, `DialogReadOnlyNotice` in the dialog or OK and Apply disabled. The test never presses OK or Apply on the real policy. | `Gpedit_ReadOnly_Notice` (ship flavor, not elevated, real policy object); `Gpedit_Dialog_ReadOnly` (sandbox, flag) |
| W12 | The defaults of the option controls differ from classic: a number with no `defaultValue` shows 0 or the minimum instead of 1, an enum with no `defaultItem` selects its first item instead of nothing, a text or check box default is lost. | The values of `PolicyDefaults.For`: number 1 (clamped to its range) or its `defaultValue`, text and combo box the default text, check box `defaultChecked`, enum the `defaultItem` or nothing, multi-text and list nothing. | `Gpedit_Dialog_Defaults` (`B/Pol_Decimal_Required`, `B/Pol_Enum_StringItems`, `B/Pol_Value_NoValueName_ElementsOnly`); the "Enabled, defaults" steps of every replayed B case |
| W13 | The ship build wires `InMemoryPolicyEditStore`: OK and Apply change memory only and the change is lost on exit (GPE-1). | The class is named only under `#if BWC_E2E` or in tests. | `node scripts/check-policy-writer.js --self-test` (rule `in-memory-store`, cases (a) to (f)); `Gpedit_ReadOnly_Notice` runs the ship app on the real object and finds it read-only |
| W14 | The E2E flavor with no `BWC_E2E_GPO_ROOT` falls back to the real policy folder. | A deny-all policy: nothing is written. | `Gpedit_ReadOnly_Notice` (E2E flavor part), `gpo.real-unchanged` of every run |
| W15 | One generic text covers every failure, so the user cannot tell a read-only file from a held lock. | One text and one automation id per kind (item 4); the texts differ. | `Gpedit_Save_Errors_TextsDiffer`, and the `notOther` checks of the three `Gpedit_Save_Errors_*` tests |
| W16 | A save differs from classic in any byte, a file that must be absent exists, or a file the capture does not know appears in the policy folder. | Every file of every step equals the capture byte for byte; an absent file is absent; the folder holds the five files only (and the refresh record of the sandbox). | `Gpedit_Replay_GroupA` (all 19 cases), `Gpedit_Replay_GroupB_ElementKinds` (one case per element kind: check box, text box, combo box, number box, long number box, drop-down list, multi-line text, list) |
| W17 | A partial save writes a comment to disk, then the user restores the comment control to its value from before the save. The dialog compares against its pre-failure baseline and can become clean while disk still has the partial comment. | After a partial write, state, comment, and option comparisons use the snapshot actually read from disk. The controls keep their pending values. An explicit recovery-dirty flag keeps OK and Apply from silently skipping incomplete store work even when all controls happen to match the partial snapshot. A successful retry clears that flag. | tests/Bwc.Policy.Tests/Golden/PolicySaveStoreTests.cs; the dirty comparison is factored into a UI-free helper for the partial-baseline case. |
| W18 | The window cached a read-only GpoStore, the folder ACL changes, and Refresh loads a writable model for the same root. | The cached store receives the latest access decision before a new dialog uses it. Reusing the store keeps its one-session backup guarantee. | tests/Bwc.Gpo.Tests/GpoSaveTests.cs (same store instance changes from read-only to writable and still makes one backup). |
| W19 | `Registry.pol` cannot be read and the dialog or list presents that unknown state as Not Configured; an error is hidden in template diagnostics; the healthy side is blocked. | The list says `Unknown`; the dialog leaves the state radios unselected, says which side's `Registry.pol` is unreadable, and disables editing. The editor names the affected side/file while the other side stays browsable. | `Gpedit_List_UnreadablePolicyFile` |
| W20 | A stale dialog overwrites another editor's change to the same comment or state/options field, or reports a conflict after clearing the user's pending controls. | Under the GPO lock, compare baseline, current and desired values for each touched field. Apply if current matches baseline or desired; otherwise name the conflict, leave all files unchanged, and keep the pending controls and original baseline. | `Gpedit_Dialog_ConcurrentFieldConflicts`: comments and state/options, both save orders. |
| W21 | A conflict leaves the window on the snapshot from before the conflict. Closing and reopening the setting shows the stale values, the same conflict comes back, and the message tells the user to save again, which cannot work until F5. | `PolicySaveStore` reads the files again before it returns the conflict, and the host replaces its model and rebuilds the rows when the setting dialog closes. The reopened dialog shows the value the other editor saved. The message says that nothing was saved, the pending edits are still open, and the setting must be closed and opened again. Re-entering the pending value and pressing Apply then saves it. | `Gpedit_Dialog_ConcurrentFieldConflicts`: `gpedit.dialog.conflicts.<case>.reopenShowsCurrent` and `.retrySaved` for `comment-a-first`, `comment-b-first`, `options-a-first` and `options-b-first`. |
| W22 | A comment-only Apply reads the policy again and rebases the option baseline to that new snapshot, so an option change another program saved before the comment Apply is no longer a conflict, and the next option Apply overwrites it with no message. | A comment-only Apply writes the comment and updates only the base comment. The option baseline stays at the snapshot the dialog opened with. The next state or option Apply reports `DialogSaveConflict`, writes nothing, keeps the pending controls and keeps the other program's option value. Only an Apply that saved the state reads the policy again and rebases the options. | `Gpedit_Dialog_ConcurrentFieldConflicts`: `gpedit.dialog.conflicts.options-after-comment-apply.conflictReported`, `.firstValuePreserved`, `.reopenShowsCurrent` and `.retrySaved`, with the outside option change made before the comment Apply. |
| W23 | Apply stays enabled after the user goes back to Not Configured or Disabled while an option was touched in Enabled. The state and the comment are the saved ones and the options do not apply in that state, so nothing is dirty. | Apply is disabled and OK closes the dialog without a save. Choosing Enabled again makes the state a change, so Apply is enabled then. The dirty comparison ignores the option flag in a state other than Enabled. | E2E `gpedit.dialog.w23.not-configured-apply-disabled` and `gpedit.dialog.w23.enabled-again-apply-enabled` in `GpeditOptionDirtyTests` (`PolicyEditDirtyState.IsDirty` and the Apply intent in `PolicySettingDialog.ApplyAsync`). |
| W24 | An `Applied` handler throws after a save has finished, so the finished save looks failed: the dialog reports an error, stays dirty and the user saves again. | The exception of the handler is logged through `UiDiagnostics.Warn`. The save counts as applied: the dialog is clean, OK closes it and the list shows the saved state. | none in piece P22. |
| W25 | F1 does nothing before the first model load, while the same key opens Help after the load. | F1 before the load runs the same command as after it: the Help request is counted in the E2E flavor, and the About box opens in the ship flavor. | Not testable here: no seam delays the first model load (`GpeditModel.Load` does not call `GpeditTemplateStore.ReadRows`, the only place the E2E read delay applies), so F1 cannot be pressed before the load in E2E. Containment: `GpeditRootView.Modals.cs` reserves the modal slot only after the load. |
| W26 | A save writes the wrong record (another key, value name, type or data), and a test passes because the file hash changed. | The test reads the sandbox policy file with its own parser (`GpeditSandbox.ReadRecords`, which does not use the product parser) and checks the exact record. A Disabled class flag is `**del.MachineFlag` (REG_SZ, data `" "` and its terminator) under `Software\Policies\BWC-Oracle\Basics`; an Enabled one is `MachineFlag` (REG_DWORD 1) under the same key. | `Gpedit_Dialog_OkSaves` (`machineFlagRecord`), `Gpedit_Save_ModelReplaced` (`machineRecord`), `Gpedit_Save_PreviousNextSavesPending` (`pendingRecord`). `GpeditInterop_BwcWrites_ClassicReads` (`bwc.applied.enabled`, `bwc.applied.removed`) checks the live ModeNumber value, which the real folder does not expose to the sandbox parser. |
| W27 | `comment.cmtx` of a side cannot be read (empty, cut off, not XML) and the dialog shows an empty comment box that takes text. The user believes that there is no comment, types one, and every save is refused; or a save of the state alone is refused or sends the empty comment. | The comment box is read-only, `DialogReadOnlyNotice` names the comment file of the side (`Machine\comment.cmtx`) on up to two lines, so the text is not cut at the buttons, and the state and the options can still be changed. Such a save sends the state only, and the damaged file keeps its bytes. The comment of the other side can be edited as usual, also after Previous Setting and Next Setting. A comment file that becomes unreadable or readable with a save is seen after that save. | `Gpedit_Integrity_DamagedCommentFile` |
| W28 | A comment holds a character that the comment file cannot hold (a pasted control character such as U+0001, or half of a surrogate pair). The save fails and the message blames the policy template. | A message that names the comment, before anything is written. The focus goes to the comment box, the text and the pending state stay, and the save works once the character is gone. | `Gpedit_Dialog_CommentCharacter` |
| W29 | A save of the state also sends the comment that nobody touched: the comment of another program is overwritten, or a comment with LF or CR line ends is written again with other line ends. | The save sends only what the user changed (`State: true, Comment: false`). The dialog opens clean on a comment with any line ends or line separators, and the comment file keeps its bytes. The comment box shows the comment of another program after the save. An edited comment is written with CR LF, as classic writes it (`C/Comment_MultiLine`). | `Gpedit_Dialog_StoredCommentLineBreaks` |
| W30 | The user presses Alt and the policy name or the notice disappears, because a text that changes while the window is open keeps an access key layout of its own. | Both texts are set through `ClassicDialog.SetStaticText`. | `Gpedit_Dialog_AltKeepsLabels` |

Cases that are not replayed through the window, and why: no case is on `awaiting-recapture.txt` now, because the CAP-4 cases (classic did not notice a
number box edit made without key presses) were recaptured; groups C, D, E and K stay engine
replays (`tests/Bwc.Policy.Tests/Golden`), because the window adds no behavior to them beyond what groups A and B show.

Tests written before G4 that the code piece had to change, because they stated the G3a behavior: `Gpedit_Options_List` (two checks,
changed in the tests dispatch to classic's refusal of an empty list), `Gpedit_Dialog_OkWritesNothing` (section 8, now
`Gpedit_Dialog_OkSaves`: OK and Apply write), `Gpedit_Dialog_ReadOnly` (section 10: the dialog now shows `DialogReadOnlyNotice`, so
OK closing without a save is not silent, and a check that OK writes no file was added) and `Gpedit_Options_Defaults`
(`choiceNoDefault.first` expected the first item of an enum with no `defaultItem`; classic selects nothing, W12).

### 15.1 What the code does (piece G4, dispatch C)

- `PolicySaveStore` (`src/Bwc.Gpedit/Save/PolicySaveStore.cs`) implements `IPolicyEditStore`. `Apply` calls
  `PolicySave.SaveWithBaseline(store, target.Side, ...)`, so the side is the side of the node the policy was opened from. When files were
  written it opens the store again, so `PolFor` and `CommentsFor` give what is on disk. If the save throws after writing some
  files, it also reads a fresh snapshot, logs a failed reread, and rethrows the original failure with its `WrittenFiles`. The
  view keeps one `GpoStore` for the window (it makes the backup of the session once), updates its access decision from each
  refreshed model without replacing the session, and, on `Applied`, replaces the loaded model with
  `GpeditModel.WithSnapshot(store.Snapshot)` before it rebuilds the rows.
- `InMemoryPolicyEditStore` was deleted. The guard rule `in-memory-store` (`scripts/check-policy-writer.js`, cases (a) to (f) of
  `--self-test`) stops it from coming back into a ship file.
- Access comes from the one place that chooses the policy object, `GpeditStorePolicy.Choose`. Ship: `GpoAccess.Check` (not
  elevated, no write access, Home). E2E with a sandbox root: writable, or read-only with `BWC_E2E_GPEDIT_READONLY=1`. E2E with no
  sandbox root or an invalid one: read-only, because the deny-all policy refuses every write. The window shows
  `GpeditReadOnlyNotice` under the status bar with the first reason, and the dialog shows `DialogReadOnlyNotice` (or a notice that
  its policy file could not be read) at the left of the buttons. In read-only mode Apply is disabled and OK only closes.
- The save runs on the thread pool: the lock can take 15 seconds, and the window must not freeze. While it runs the dialog is
  busy: OK, Cancel, Apply, Previous, Next, the state radios, Comment and the option controls are disabled, keys are swallowed,
  and a close from the caption is refused. The edit controls are restored according to read-only status and selected state when
  the save ends. OK closes the dialog when the save succeeded. A `GpoStoreException` becomes one message box whose text has the id `DialogSaveError.<Kind>`
  (`SaveErrorMessages`): `ReadOnlyFile`, `Malformed`, `LockTimeout` (also `LockUnavailable`), `InUse`, `Partial` (files written
  before the failure, named in the text), `ReadOnlyMode` and `Failed`. After a partial write the dialog reads the policy model
  again and raises `Applied` so the host rebuilds its model and rows, rebases dirty comparisons to what reached disk, and keeps
  the open controls and an explicit recovery-dirty flag; it does not count the partial save as applied. A refresh failure after a complete write is `RefreshFailed`: a
  notice, the dialog counts the change as saved.
- `PolicyOptionsView.Load` takes the value of a field that has no stored value from `PolicyDefaults.For`. The fields keep no default
  logic of their own any more. An enum with no `defaultItem` loads with nothing selected and reads no value, so the validator
  refuses OK until an item is chosen; an Enabled list with no rows is refused by the same validator.
- Declared difference: OK in a read-only dialog still closes, with the notice visible. Classic's own dialog in that case is not
  captured.
