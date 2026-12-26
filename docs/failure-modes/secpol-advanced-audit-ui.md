# Advanced Audit and Global Object Access UI failure modes

Scope: the nine captured system audit groups (60 subcategories) and the two Global Object
Access Auditing rows. Provider input comes from `AdvancedAuditPolicyProvider` and
`GlobalObjectAccessAuditPolicyProvider`. The UI filters the fixed catalog by the selected
classic group and keeps local Machine GPO overrides separate from native effective state.

## Before-write failures

- **UI1. Group navigation displays the entire catalog or a neighboring category.** For each
  classic group, render only rows whose captured `classicCategory` matches that group. Keep
  the captured row order and the nine groups: Account Logon, Account Management, Detailed
  Tracking, DS Access, Logon/Logoff, Object Access, Policy Change, Privilege Use and System.
- **UI2. A translated caption becomes a stable identifier.** Use the provider's stable GUID
  entry ID for changes and its localized resource key for captions. Keep the three captured
  classic aliases exactly: `Audit PNP Activity`, `Audit Token Right Adjusted` and `Audit Central
  Access Policy Staging`.
- **UI3. Configured and effective values look like one source.** Show local GPO override and
  effective audit-policy columns independently. Preserve access-denied, unknown and failed
  states on either side; never replace one source with the other.
- **UI4. Value 0, value 4 and a missing row are mixed up.** Classic reads 0 as "No Auditing" and 4 as "Not
  Configured" (F3a and F3b in `secpol-advanced-audit-store.md`). So `none` is explicit no auditing, and a row with 4 or
  no row is not configured. There is no value "Unchanged": an earlier version offered it, and saving it turned auditing
  off. The list has the four real choices, and "Remove Local Group Policy override" is the way back to not configured.
  Keep the effective `none` apart from the configured one. Tests:
  `SecpolAdvancedAudit_NineGroupsKeepCapturedRowsAndDualSourceStates` and `SecpolAdvancedAudit_ChoicesAreTheFourOfWindows`.
- **UI5. A narrow category change edits another subcategory.** Stage a single row change in the
  Properties sheet. Verify the row's stable GUID is used and every other fixture row retains its
  exact configured and effective value after save and process reopen.
- **UI6. Clear override changes effective native state.** Keep the remove-override checkbox
  separate from selecting explicit `none`. Clearing removes only the selected local GPO row;
  the independently sourced effective value remains unchanged.
- **UI7. Cancel, undo or stale state is reported as saved.** Cancel and Undo discard only the
  staged value. A stale revision refreshes the displayed source values without overwriting the
  concurrent fixture update. The final Apply status and readback must agree with the stored
  fixture.
- **UI8. A Global Object Access row edits a live file or registry object.** Open the Windows
  Auditing security picker against a detached descriptor in memory. `SetSecurity` updates only
  the dialog's staged SDDL; it must never receive a registry key, file handle, policy writer or
  object path. The Security Policy provider is the only commit path.
- **UI9. A SACL edit loses ACE details or crosses File and Registry.** Preserve the complete
  returned SACL SDDL, including trustee, success/failure audit flags, access mask, inheritance,
  object ACE fields and callback ACE syntax accepted by the provider. File System and Registry
  remain separate stable entries.
- **UI10. Nested picker cancel or outer sheet cancel commits an edit.** Closing the picker
  without accepting changes keeps the staged preview unchanged. Canceling the outer Properties
  sheet makes no provider call. Undo restores the original descriptor without deleting the
  configured override.
- **UI11. Denied native access erases readable configured data.** Show a configured local GPO
  override even if `AuditQuerySystemPolicy` or one `AuditQueryGlobalSaclW` call is denied. Label
  only the effective value for the denied source and preserve the exact native error code.
- **UI12. Save, refresh or readback failure appears successful.** Preserve typed access denied,
  stale, cancelled and partial results. If a write was confirmed, say it was written even when
  independent readback failed; refresh/reopen must show the current state.
- **UI13. An absolute ACLUI descriptor is read as contiguous bytes.** `SetSecurity` may receive
  either absolute or self-relative form. Convert it with a Windows descriptor API while requesting
  only SACL information; never copy a guessed length from an absolute descriptor. `GetSecurity`
  must return the most recently applied in-memory edit for repeated ACLUI callbacks. Bound and free
  the converted string buffer before updating the detached staged value.
- **UI14. The detached editor opens a permissions page instead of auditing.** Use the SDK's
  `SI_EDIT_AUDITS` flag and prove the native dialog exposes auditing entries. A successful dialog
  open alone does not prove that it can edit SACLs.
- **UI15. A SACL-only descriptor makes ACLUI reject its default DACL page.** ACLUI can query the
  DACL and owner/group pages even when the detached editor only accepts SACL changes. Serve valid
  detached descriptors for those read-only page requests, tolerate additional security-information
  flags, preserve the staged SACL separately, and continue refusing every non-SACL write in
  `SetSecurity`.
- **UI16. UI Automation times out after the native picker closes.** Distinguish a blocked app
  dispatcher from a test query that cannot enumerate an owned native window. Verify the picker and
  owner state with Win32, check that the owner is enabled and responds to a bounded message, then
  read the outer Properties sheet without traversing stale native windows.
- **UI17. ACLUI accepts an edit but the detached properties preview does not change.** Exercise a
  real audit-entry edit in the detached picker, accept the entry and picker dialogs, and verify that
  the staged SDDL reaches only the outer preview. Cancel or close the outer sheet before Apply and
  prove the sandbox template and live policy remain unchanged.
- **UI18. An empty E2E reset value is mistaken for an edited descriptor.** Treat an unset or empty
  picker-result environment variable as no simulation, so the real detached ACLUI opens. Only a
  non-empty explicit test result may bypass it. Before any native selection, require the outer
  preview to equal the seeded SDDL exactly. The User Rights picker follows the same empty-means-no-
  simulation rule.

- **UI24. A denied read of the effective value locks the row.** Reading the audit policy that is in force needs
  administrator rights, reading and saving the local policy may not. The sheet decides by the local policy, as AC28 in
  `secpol-account-policies.md` says.

## Native dialog activation and cleanup failures

- **UI19. ACLUI button lookup is confused with activation or transition.** Wait for the
  Advanced button to be present, visible, and enabled on the exact ACLUI top-level
  window owned by the expected Secpol PID. Record discovery separately from the single
  activation attempt and from the advanced-window transition; do not infer a click
  from a one-time lookup or a posted message.
- **UI20. The wrong window receives the Advanced action.** Before dispatch, verify
  the ACLUI PID, ownership, foreground/modal identity, and enabled state. Activate
  only that specific visible ACLUI window, dispatch the button once through its owned
  control, and verify that Advanced Security Settings appears under the same process
  and owner. Do not use unguarded global keyboard input or timing sleeps. A guarded
  fallback must revalidate the exact advanced HWND, owner chain, PID, visible/enabled
  state, foreground, and current permissions page immediately before one Ctrl+Tab,
  then verify that the auditing list is visible and enabled.
- **UI21. Failed transition cleanup leaves ACLUI blocking the Properties owner.** On
  every failure path, close only nested ACLUI windows belonging to the Secpol process,
  from the advanced child outward to the basic dialog. Verify the outer app window
  resumes and remains owned by the expected process before reading or closing the
  properties sheet.
- **UI22. UI Automation cannot select the Auditing tab and the guarded transition is
  silently omitted.** When the validated Advanced dialog is still foreground on its
  permissions page, allow one guarded Ctrl+Tab fallback. Confirm the same ACLUI window
  switched to an enabled audit list; a posted key or stale control lookup is not proof
  of a tab transition.
- **UI23. Modal ACLUI disables its Properties owner, so the picker is mistaken for an
  unowned window.** Validate the exact Properties owner by title, visibility, process,
  and owner chain while allowing the modal-disabled state. Require the owner to become
  enabled and responsive after owned ACLUI dialogs close.

## E2E acceptance

- Open the ordinary app entry, expand Advanced Audit Policy Configuration, and navigate each
  of the nine groups. Compare every visible row against the dated audit-subcategories oracle:
  4/6/6/4/12/14/6/3/5 rows respectively, in captured order.
- Exercise explicit `none`, absent override and a separately available or
  denied effective value. Check that the choice list has no "Unchanged". Verify source headings, localized captions and the properties toolbar.
- Change one subcategory, reopen the app, verify persistence and one-setting isolation, then
  clear only that override. Exercise cancellation, Undo, stale revision, access-denied and
  post-write readback-failure fixtures.
- Open File System and Registry Global Object Access properties. Verify a detached ACLUI
  auditing picker opens, can be canceled, and does not change the fixture or any live object.
  Stage an E2E-only SDDL result, Undo it, then stage and commit one changed descriptor through
  the provider; reopen and clear it while preserving the other global row.
- Accept a real ACLUI change in the detached picker and verify it updates only the properties
  preview before the outer provider Apply; separately cancel the outer sheet and verify no write.
- Run a shipping read-only smoke against the unseeded normal constructor. Confirm the same
  two-source labels, all captured row groups, native available/denied states and no policy
  mutation.

Live ACLUI option names and access-mask presentation remain dependent on the native Windows
properties-page behavior. The shipping check records the observed picker, while fixture tests
prove that only a detached SDDL value reaches Apply.
