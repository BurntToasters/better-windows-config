# Advanced Audit and Global Object Access provider failure modes

Scope: typed `ISecurityPolicyProvider` adapters for the 60 captured system advanced-audit
subcategories and the two fixed global object-access SACLs. Configured state comes only from
the approved `Bwc.Gpo.AuditPolicies.AdvancedAuditPolicyStore` local Machine GPO store.
Effective state comes only from the current process's native `AuditQuerySystemPolicy` and
`AuditQueryGlobalSaclW` calls. Neither source is substituted for the other.

The catalog and captions are anchored to
[`audit-subcategories-20261203T073946Z.json`](../../artifacts/oracle/secpol/reference/audit-subcategories-20261203T073946Z.json).
Native contracts: [AuditQuerySystemPolicy](https://learn.microsoft.com/en-us/windows/win32/api/ntsecapi/nf-ntsecapi-auditquerysystempolicy),
[AUDIT_POLICY_INFORMATION](https://learn.microsoft.com/en-us/windows/desktop/api/ntsecapi/ns-ntsecapi-audit_policy_information),
[AuditFree](https://learn.microsoft.com/en-us/windows/win32/api/ntsecapi/nf-ntsecapi-auditfree),
[AuditQueryGlobalSaclW](https://learn.microsoft.com/en-us/windows/win32/api/ntsecapi/nf-ntsecapi-auditqueryglobalsaclw),
and [LocalFree](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-localfree).

## Failure inventory

- **F1. An E2E caller reaches a live GPO writer.** The E2E default constructors have no store;
  only an explicitly supplied `SandboxGpoStorePolicy` may author. The shipping constructors
  alone bind `SystemGpoStorePolicy`. E2E proves a non-empty default Apply is refused without a
  write and that a sandbox instance can save through the typed GPO store.
- **F2. A caller requests a different family or target.** Reject family or target mismatch
  before native dispatch or file access. Only `LocalMachine` is supported.
- **F3. A GUID, group or caption drifts from the capture.** Build the 60 rows from the fixed
  captured catalog and compare every GUID, category and classic caption in E2E. Keep native
  names in the GPO CSV; the provider exposes the captured classic captions separately and
  checks all three alias pairs. Unknown IDs and mismatched family prefixes are refused.
- **F4. An absent GPO row, protocol zero, and explicit no-audit are conflated.** Report no row
  as `NotConfigured`. Protocol value 0 is explicit "No Auditing" (`none`), and protocol value 4 is
  `NotConfigured`, the same as no row. The classic editor shows a file with these two values that way,
  and a policy refresh with value 0 turned a subcategory off (elevated run of 2026-12-25). The
  protocol text has 0 as "unchanged" and 4 as "none", and an earlier version followed it. An edit to
  `none` writes 0. `unchanged` is no longer a value that can be set or read. Native
  `POLICY_AUDIT_EVENT_NONE` (4) and `POLICY_AUDIT_EVENT_UNCHANGED` (0) are flags of another
  interface: both say that the subcategory does not audit, so the effective value is `none`. Do not
  translate between the configured protocol's values and native flags by numeric coincidence. Test:
  `SecpolProvider_NoAuditingIsValueZero`.
- **F5. Native auditing flags include unknown bits or an unsupported combination.** Preserve
  the configured result and mark only effective state `Unknown` for that entry. Never mask
  the bits into a nearby enum value.
- **F6. The caller lacks `SeSecurityPrivilege` or audit-policy query access.** Return the
  original Win32 error as a string code, including 5 (`ERROR_ACCESS_DENIED`) and 1314
  (`ERROR_PRIVILEGE_NOT_HELD`), and expose effective state as `Denied`. Configured GPO reads
  remain available.
- **F7. One native query fails while the other source succeeds.** Keep configured rows and
  successful effective entries intact. An `AuditQuerySystemPolicy` failure affects only the
  60 effective values; each global SACL is queried separately, so one failure cannot erase
  the other global result.
- **F8. Native output is null, truncated, oversized, or contains an unexpected GUID.** Validate
  the returned pointer, exact count, structure bounds and requested GUID identity before
  creating effective values. Report malformed native output as `Unknown`/`Failed` and do not
  read past or retain native memory.
- **F9. A native buffer is released through the wrong allocator or escapes its owner.** Release
  the system policy buffer with `AuditFree` and global ACL buffers with `LocalFree` in `finally`
  blocks. Copy/parse native bytes before release; never expose unmanaged pointers to callers.
- **F10. A global SACL is reduced to a lossy ACE summary.** Preserve the complete ACL in
  Windows SDDL form, including audit flags, masks, trustee, object GUIDs, inheritance and
  callback/object ACE syntax supported by the native ACL parser. Keep File and Registry as
  separate keys and pass `File` or `Key` to the native API.
- **F11. No global ACL is confused with an empty ACL or a read failure.** Represent a null
  native ACL as an available empty SDDL value; represent a present zero-ACE ACL as `S:`; report
  native failure as `Denied` or `Unknown` with no value. Configured override absence remains
  `NotConfigured`.
- **F12. A stale editor writes after the local policy changed.** Include the GPO revision and the
  effective native values or their error codes in the provider revision, as two separate parts.
  Re-read before Apply, and compare only the GPO part: a policy refresh changes the effective
  values and nothing in the file that is written (AC21 in `secpol-account-policies.md`). Then let the
  GPO store recheck its own file revision under its lock. Return `StaleRevision` without a write
  when the GPO part differs, is missing or is empty.
- **F13. A duplicate or malformed known GPO row is edited as if absent.** Surface the store's
  ambiguous/failed per-entry state and refuse edits to that entry. Do not append a second row
  or erase unrelated records.
- **F14. A wrong value type, unsupported enum, invalid SDDL or duplicate edit reaches disk.**
  Validate the entire change set before calling the store. Allow only the five documented
  system enum values, fixed global SACL keys, valid SACL-only SDDL, and one edit per entry.
- **F15. Cancellation, no-op, store denial or rollback is reported as success.** Map every
  `AdvancedAuditApplyStatus` explicitly. Preserve whether a file write occurred, the store's
  error and written paths. Cancellation before the first write stays cancelled; an accepted
  write followed by a failure is partial or rolled back only when the store proves that state.
- **F16. The provider trusts the store's in-memory response.** Perform a fresh store read after
  a completed save and compare only requested configured values and removals. Return
  `PartialFailure` on failed or mismatched readback. Keep effective values separate because a
  local GPO override may not equal current effective policy.
- **F17. An incomplete GPO or refresh failure is hidden.** Keep file-level errors and the
  store's backup, refresh, write and rollback results in the Apply outcome. Never claim a
  completed save if independent reread or policy refresh failed.
- **F18. A sandbox fixture reaches the machine policy tree.** Pin the script repository and
  artifact roots, create a unique fixture below the approved artifact directory, reject
  reparse points, reject `%WINDIR%\System32\GroupPolicy`, call
  `SandboxGpoStorePolicy.EnsureWriteAllowed` for the fixed audit.csv and gpt.ini, and forbid
  `SystemGpoStorePolicy` in E2E script text.
- **F19. The E2E native seam hides real pointer or error handling defects.** Keep the fake seam
  E2E-only; exercise all 60 GUIDs, both global query kinds, all native flag combinations,
  unknown flags, null and empty ACLs, and injected Win32 errors 5 and 1314. Production remains
  bound to Advapi32 and contains no native setter.
- **F20. A narrow edit mutates other audit rows or machine state.** Seed all 60 settings and
  both global settings plus opaque rows in an isolated GPO fixture, change one setting, and
  verify every unrelated row and the other global ACL byte-for-byte. Include stale, invalid,
  rollback and denied outcomes in the JSON artifact; do not run live policy writes.

- **F21. A write that committed with a failed readback returned the pre-write snapshot.** The provider returned
  `current.Snapshot` on the error paths after a write, so the sheet could keep showing the old configured value. It
  now returns no snapshot after a write, and the caller rereads the store. Detection: not testable here. The
  difference appears only when the store readback fails after a committed write. The E2E readback seam
  (`BWC_E2E_SECPOL_FIXTURE_FAIL_READBACK_AFTER_WRITE`) belongs to the generic fixture, which does not run this
  provider. Containment: the `snapshot: null` returns in `AdvancedAuditPolicyProvider.cs`.

- **F22. A failed effective read blocks a save of the local policy.** Apply refused an edit when the row had any
  error, also when only `AuditQuerySystemPolicy` or the global ACL query failed and the file was readable. The
  file is the only source that a save needs. Apply now checks only the state of the file and of the configured
  row. A broken, duplicate or unreadable row of the file is still refused, and the result still shows the
  effective error of the reread. Test: `SecpolProvider_FailedEffectiveReadDoesNotBlockSave`.

- **F23. The audit list in force changes while a list that is not defined locally is edited.** The editor of Global
  Object Access starts from the audit list in force when the file has none, and Windows replaces the whole list with the
  saved one. An entry that another tool added after the read would be lost. The change carries the list that the editor
  started from, and Apply refuses it as stale when the list in force is another one now. A list that the file defines is
  not compared, and the 60 subcategories are not either, because each one is a single choice. Tests:
  `SecpolProvider_ChangedGlobalAuditListRefusesSave`, `SecpolGlobalObjectAccess_ChangedListInForceRefusesSave`.
