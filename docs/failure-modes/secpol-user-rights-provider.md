# User Rights Assignment provider failure modes

Scope: all 45 locally captured rights under `Security Settings > Local Policies > User Rights
Assignment`, their configured Local Group Policy overrides, and effective direct account
assignments returned by LSA. The catalog comes from
[`lsa-rights-20261203T080401Z.json`](../../artifacts/oracle/secpol/reference/lsa-rights-20261203T080401Z.json).
The local native read evidence is
[`lsa-effective-right-counts-20261203T095412Z.json`](../../artifacts/oracle/secpol/reference/lsa-effective-right-counts-20261203T095412Z.json).

Native contracts: [LsaEnumerateAccountsWithUserRight](https://learn.microsoft.com/en-us/windows/win32/api/ntsecapi/nf-ntsecapi-lsaenumerateaccountswithuserright),
[LsaOpenPolicy](https://learn.microsoft.com/en-us/windows/win32/api/ntsecapi/nf-ntsecapi-lsaopenpolicy),
[LsaFreeMemory](https://learn.microsoft.com/en-us/windows/win32/api/ntsecapi/nf-ntsecapi-lsafreememory),
[LsaClose](https://learn.microsoft.com/en-us/windows/win32/api/ntsecapi/nf-ntsecapi-lsaclose),
[LookupAccountSidW](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-lookupaccountsidsw),
and [MS-GPSB Privilege Rights syntax](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-gpsb/3413b381-a445-4d17-b77e-5bbfadda253b).

## Failure inventory

- **F1. A right is omitted or mapped to a different caption.** Define exactly the 45 captured
  native right names, including all ten account-logon rights. Keep the stable ID based on the
  native right name and validate every ID and caption against the artifact.
- **F2. An effective right is inferred from group membership.** Use only
  `LsaEnumerateAccountsWithUserRight` direct assignments. Do not calculate group inheritance
  or claim the returned list is a complete authorization decision.
- **F3. Local GPO and effective assignments are conflated.** Read configured overrides from
  the typed `SecurityTemplateStore` and effective assignments from LSA. A missing GPO row is
  `NotConfigured`; an effective empty list is an available empty `PrincipalList` value.
- **F4. No assignments are mistaken for a failed query.** Treat only
  `STATUS_NO_MORE_ENTRIES` as a known empty result. Preserve other NTSTATUS and mapped Win32
  errors per right.
- **F5. LSA cannot be opened with the requested rights.** Open only the local Policy object
  with `POLICY_LOOKUP_NAMES | POLICY_VIEW_LOCAL_INFORMATION`. Keep each effective row
  denied/unknown with the exact error; never elevate or retry under another identity.
- **F6. One right fails while others succeed.** Query the 45 fixed names independently after
  opening one local handle. Keep successful and empty results when another query fails.
- **F7. An LSA output buffer is leaked or read after release.** Copy every SID into a managed
  validated string before calling `LsaFreeMemory`, free each enumeration buffer in `finally`,
  and close the policy handle in `finally`.
- **F8. LSA returns an invalid count, pointer, or SID.** Validate null/count combinations,
  SID structure and right identity before exposing a result. Report malformed native data as
  a per-entry failure without dereferencing a bad pointer again.
- **F9. A SID cannot be resolved to an account label.** Keep the original valid SID as the
  identity and display fallback. A failed account-name lookup never removes, replaces, or
  equates identities by display name.
- **F10. Equal display names are merged.** Identify principals only by canonical SID. A domain
  and local account can share the same display name and must remain separate rows.
- **F11. The template contains a name-form principal.** Keep the exact validated native name
  in typed metadata and display it as unsupported for SID-only edits on that row. Edits to a
  different right must preserve the original name-form and mixed name/SID rows exactly.
- **F12. A configured list loses its original ordering or unrelated principals.** Preserve
  ordered template principals. Add/remove edits operate on exact SIDs, preserve remaining
  order, and never rewrite other rights.
- **F13. A change contains an invalid or duplicate SID.** Validate the full list before
  writing; reject invalid SIDs and canonical duplicates. Never resolve or compare by account
  display name alone.
- **F14. Explicit empty, absent override, and unsupported template syntax are conflated.**
  Keep configured status separate from effective value. Windows' own `defltbase.inf` and
  `defltwk.inf` explicitly define empty Privilege Rights values, while `defltrdsh.inf`
  defines twelve. The native reference counted 10 explicit empties in each of the first two
  files and 12 in the third. Preserve a right such as `SeCreatePermanentPrivilege =` as
  `Configured(empty list)`; setting the final principal to empty keeps that override, while
  Remove Override deletes the key and yields `NotConfigured`. The source paths, line numbers,
  and hashes are in `artifacts/oracle/secpol/reference/empty-privilege-rights-20261203T111701Z.json`.
  Direct LSA enumeration remains an independent effective observation; do not infer how an
  explicit empty template line affects the security database after policy refresh until that
  behavior is verified during supervised restoration.
- **F15. A stale editor overwrites a newer GPO observation.** Include the security template
  revision and all effective lists/error codes in the provider revision, as two separate parts.
  Re-read before Apply, compare only the template part (AC21 in `secpol-account-policies.md`), and
  honor the store's under-lock stale check. A right that is not defined has one more check (F36).
- **F16. Cancellation or refresh/readback failure is reported as complete.** Check
  cancellation between independent native queries and before store writes. Preserve completed
  store steps and independently reread changed configured values after a save.
- **F17. An LSA setter slips into the provider.** Import enumeration and lookup APIs only;
  never import `LsaAddAccountRights` or `LsaRemoveAccountRights`. All writes go through the
  approved sandboxable GPO store.
- **F18. E2E reaches the real machine Group Policy directory.** The E2E default provider has
  no store. The sandbox constructor requires `SandboxGpoStorePolicy`; the script pins the
  repository and artifact roots, rejects reparse points and `%WINDIR%\System32\GroupPolicy`,
  and calls `EnsureWriteAllowed` for only `GptTmpl.inf` and `gpt.ini`.
- **F19. A picker cancellation changes the list.** A cancelled or unavailable directory
  object picker leaves the pending list and provider revision untouched. Only a confirmed
  selection creates an edit.
- **F20. Multi-select only consumes the first selected account.** Keep the current single
  selection API compatible while adding a multi-selection result for User Rights. Parse and
  validate every selected SID; duplicate SIDs are ignored/reported without merging account
  names.
- **F21. UI reopen hides a save failure or changes not yet committed.** Stage selections in a
  dialog, save through the provider on explicit Apply, and reopen from an independent provider
  read. Preserve cancellation, stale, denied and partial statuses in the UI and artifact.
- **F22. A test fixture or access failure masquerades as live policy.** Compile native-reader
  seams and writable fixture constructors only into E2E. E2E verifies all 45 catalog entries,
  successful/empty/denied results, SID lookup fallback, template roundtrip, stale and rollback
  behavior, picker cancellation, GUI reopen and unchanged machine policy hashes.
- **F23. Editing the last SID deletes the override.** Allow an explicit empty configured list
  and serialize the existing key with an empty value. Test this separately from Remove Override,
  which deletes the line and restores the absent-override state.
- **F24. One unresolved name disables unrelated rights.** Preserve a mixed name/SID value in
  its original order and text when another right is changed. Keep the name-containing right
  individually unsupported for SID-only edits until name-to-SID resolution can preserve its
  semantics without rewriting the source.
- **F25. Equal account labels make the selected removal ambiguous.** Keep distinct SID rows
  separate even when their display names match. Append each SID to a colliding label in both
  the list and accessible name, and verify removing one row leaves the other SID untouched.
- **F26. The provider returns all 45 rows in an order different from the classic console.**
  A 0.4.0 shipping Export List capture showed all User Rights Assignment captions but placed
  the ten logon rights after the 35 privileges. The captured classic page interleaves them
  alphabetically by displayed policy name. Keep every existing native ID, caption, resource
  key, and source mapping unchanged while explicitly ordering provider outcomes to the 45
  captured rows in
  [`20261203T074652Z-7f78d221.json`](../../artifacts/oracle/secpol/inventory/20261203T074652Z-7f78d221.json).
  Extend the read-only provider comparison to map that captured row sequence to stable entry
  IDs and compare the complete ordered ID list; keep the independent per-right LSA checks.

- **F27. A nested account picker is owned by the main window instead of its Properties sheet.**
  Resolve the currently mounted sheet HWND when Add is invoked and pass it as the object picker's
  owner. While the native picker is open, the sheet must be disabled and the main application
  remains modal; after cancellation, the sheet is re-enabled with the same staged principals and
  unchanged sandbox bytes. The native E2E validates the picker’s HWND owner chain through that
  exact sheet, then verifies the sheet and main-window enablement before and after close.
- **F28. UIA reports NativeWindowHandle=0 for the sheet’s status control, or blocks while the
  native picker is active.** Resolve the containing top-level Properties HWND from the status
  marker before invoking Add; validate process, visibility, and owner chain then. Pass that
  captured handle into the native-only wait/observation. Do not query the marker through UIA
  until the picker has closed. A visible same-process native dialog with a bad or ambiguous
  owner is a test failure, never “picker unavailable.”

- **F29. The picker does not preselect groups, so a typed group name reports "Name Not Found".**
  The User Rights Add picker (`SecpolAccountPicker.Scopes()`) must preselect users, groups, and
  service accounts, like the classic "Select Users, Service Accounts, or Groups" picker. Every scope sets
  `DSOP_SCOPE_FLAG_DEFAULT_FILTER_USERS` (0x40), `_GROUPS` (0x80), and `_SERVICE_ACCOUNTS` (0x400) next to the starting
  scope flag. Without a default filter the picker preselects only users and well-known principals, and a valid group
  name such as `Administrators` is refused with a modal "Name Not Found" until the user changes Object Types by hand.
  The live User Rights case types `Administrators` with no Object Types change, so it fails on this gap.

- **F30. A committed write with unreadable or incomplete readback is presented as verified and
  remains editable.** After an apply that reports a write, accept success only when the refreshed
  snapshot matches the requested family and target, contains exactly one matching entry with the
  same definition identity and principal-list value kind, and its configured source confirms the
  intended set or removal. A
  failed, missing or mismatched readback keeps the committed change unverified: preserve the
  native diagnostic code, set configured and effective to unknown, clear the staged principal
  rows, and disable Add, Remove, Undo, Remove local override, Apply and the principal list until
  Cancel. Keep them disabled after the property frame restores its normal control state, and do
  not resubmit the change.
- **F31. Set, empty set and Remove local override are confused during verification.** Verify a
  set change only from configured status `Configured` with the intended principal identities
  compared by canonical SID; display names are labels, and an empty staged list verifies a
  configured empty set. Verify Remove local override only from `NotConfigured` with no value.
  Effective or aggregate status never substitutes for the configured source.
- **F32. A no-write denial or stale revision takes the post-write lockout, or a verified partial
  write leaves stale controls.** AccessDenied, ValidationRefused, Cancelled and PartialFailure
  with `Wrote=false` keep the draft, native code, Apply retry and Cancel without locking.
  StaleRevision reloads and displays the latest values. A partial result that did write and whose
  refreshed snapshot verifies the configured target updates the controls from that snapshot
  instead of leaving pre-write values. Dismissing a locked sheet reloads the current page through
  `DisplayNodeAsync` only when the same node and provider are still current, and never issues
  another write.

### Post-write verification E2E acceptance

- Apply a staged removal with `BWC_E2E_SECPOL_FIXTURE_FAIL_READBACK_AFTER_WRITE=1`. Require the
  native `FixtureReadbackFailed` code, no verified success, unknown configured and effective
  values, cleared principal rows, disabled edit and Apply controls after frame completion,
  enabled Cancel, exactly one persisted edit, and a freshly read same-process page after
  dismissal.
- Repeat with `BWC_E2E_SECPOL_FIXTURE_OMIT_CHANGED_ENTRY_AFTER_WRITE=1`; a complete result that
  omits the changed entry must not verify and must take the same lockout.
- Confirm a no-write access denial keeps the draft, native code and Apply retry available and
  does not lock the sheet.

### Nested native picker E2E acceptance

- Open User Rights Assignment from the ordinary Security Policy tree, select the existing
  network-logon row, and open Properties.
- Capture the containing top-level Properties HWND from its UIA marker before opening the native picker, and require a
  visible same-process `#32770` dialog whose owner is that exact HWND. Verify the sheet is
  disabled while the picker is active and the main window remains disabled by the outer modal.
- Cancel the native picker. Require the same sheet HWND to remain open and enabled, the main
  window to remain modal until Properties closes, the staged principal rows and Apply state to
  remain unchanged, and the sandbox template hash to match its pre-open value.
- A picker that does not open fails the test, and so does a visible picker with an unexpected owner. The first was
  accepted before 0.4.2, so the test proved nothing on such a computer.
- While the native picker is open, use only the captured HWND and Win32 observations; do not
  rediscover the marker through UIA.

### Canonical SID write E2E acceptance (A4)

- **F-A4. A principal SID string that is not canonical is written as given.** The write now stores
  `new SecurityIdentifier(principal.Sid).Value`, so the template holds the canonical form. Detection: not testable
  here. The Secpol UI passes SIDs from the principal picker, which are already canonical, and the E2E write boundary
  refuses writes without the generic fixture, which does not run this provider. Containment: the principal write in
  `UserRightsPolicyProvider.cs` only.

### Accounts that hold a right now

- **F33. A right without a local override opens as an empty list.** The configured value alone cannot say who holds
  the right now, so a sheet that starts from it writes a list with only the new account, and Windows then takes the
  right from everybody else. The provider now has one call that gives a sheet both facts: whether the right is
  defined, and the accounts to start from. A right that is not defined starts from the effective list. When that
  list is denied or unknown, the call says so and gives no list, and the sheet must ask before the first save. An
  empty effective list is a known empty list, not a missing one. Test:
  `SecpolProvider_UserRightTellsDefinedEmptyFromNotDefined`.
- **F34. "Defined with no accounts" is mixed up with "not defined".** `SeXxx =` in the template is a real policy that
  gives the right to nobody. The call returns the definition state on its own, so an empty list never stands for "not
  defined". A definition that could not be read is a third state. Test: the same.
- **F35. Configured accounts are shown as raw SIDs.** Only the effective list looked up account names. Both lists now
  use the same lookup, and one read looks up each SID once. A SID that no longer resolves keeps the SID and gets no
  name, a name in the template stays as typed, and a failed lookup never fails the row. The save still writes SIDs only.
  Test: `SecpolProvider_ConfiguredUserRightsHaveAccountNames`.
- **F36. The holders of a right that is not defined change between the read of the page and the save.** An installer
  gives the right to a service account while the page is open. The template stays the same, so the check of F15 finds
  nothing. The sheet sends the old holders and the added account, and at the next policy refresh the service account
  loses the right. The change now carries what was in force when the editor started (`StartedFrom`). For a right that is
  not defined, Apply compares it with the holders that it has just read. When they differ, it writes nothing and returns
  `StaleRevision` with the new snapshot. Ways to get this wrong:
  - The check also runs for a right that is defined. Its list starts from the template, so a policy refresh would refuse
    the edit again (AC21).
  - Holders of another right change, and this edit is refused. Only the changed row is compared.
  - The same holders in another order, a SID in another case or a new account name is taken for a change.
  - Holders that were unknown are known now, and the save does not see it. That is a change, because the sheet can now
    show them. Unknown and denied are the same: both mean that nobody knows the holders.
  - The snapshot of the refusal holds the old holders, so the next save is refused again.
  - A caller sends no start. The value then does not come from the one in force, and nothing is compared.
  There is no lock on the rights of Windows. A change in the moment between the last read and the write is not seen.
  Tests: `SecpolProvider_NewHolderOfUndefinedRightRefusesSave`, `SecpolProvider_UndefinedRightComparesHoldersByAccount`.
