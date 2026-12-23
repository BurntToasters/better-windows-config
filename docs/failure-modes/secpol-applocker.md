# AppLocker provider and editor failure cases

Write failures and the isolated acceptance path before adding the AppLocker provider/UI.

## Failure cases

- **AL1. AppLocker local and effective policy are conflated.** Read the local GPO store and effective
  Windows policy independently. A CSP policy is not visible to `Get-AppLockerPolicy`; label that
  limitation and do not infer a policy from the `AppIDSvc` state.
- **AL2. An absent collection is rendered as an explicit disabled collection.** Distinguish missing
  local collection, explicit `NotConfigured`, `AuditOnly`, and enforced modes. Keep effective values
  separate even when no local collection exists.
- **AL3. AppLocker read fails or the PowerShell module is unavailable.** Preserve exact process/native
  error data and return a failed or denied outcome. Never turn an error into an empty policy or start
  Application Identity as a side effect.
- **AL4. XML is malformed, has an unsupported schema version, or contains duplicate collection/rule
  identities.** Parse and validate the entire policy before exposing editable values. Refuse the full
  change set when identity is ambiguous or the collection/rule cannot be safely preserved.
- **AL5. A publisher, path or hash rule loses native condition data.** Preserve rule GUID, action,
  trustee SID, name, description, complete condition attributes, version range, hash algorithm, hash
  bytes, source filename/length and every exception. Unsupported rule shapes remain visible as
  unsupported and block edits when the affected policy cannot be parsed safely. The sandbox
  roundtrip verifies preservation of unrelated XML data; live cmdlet preservation of unknown
  extensions is not claimed without native setter evidence.
- **AL6. A rule is moved to a collection with incompatible condition types.** Enforce the captured
  collection-specific condition matrix before writing; packaged-app rules use their native condition
  type, and unsupported DLL or extension data is preserved even when no classic node is present.
- **AL7. An exception is treated as an allow rule or detached from its parent condition.** Keep each
  exception attached to the exact typed condition. Refuse incomplete or mismatched exception data.
- **AL8. A principal label is used as identity.** Store and validate the native SID. Name resolution is
  presentation metadata only and may fail without changing the principal identity.
- **AL9. A policy edit replaces unrelated AppLocker state.** Apply a complete validated AppLocker
  XML document through the Windows `Set-AppLockerPolicy` API. Preserve unrelated parsed rules and
  collection observations in the request; never reconstruct `Registry.pol` records. The sandbox
  store preserves unrelated and opaque XML, while unknown extension preservation through the live
  native cmdlet remains unverified.
- **AL10. A rule-removal operation clears its collection.** Remove the selected rule's stable value
  only. Verify all other rule values, enforcement modes and collections independently.
- **AL11. `Set-AppLockerPolicy` or policy refresh is assumed to have succeeded.** Validate before the
  first write, stage XML in the canonical local Machine GPO AppLocker folder, call the inbox
  `Set-AppLockerPolicy` cmdlet, and reread local and effective sources independently. Do not force a
  Group Policy refresh. Report the setter result and each readback separately; live authoring has not
  been exercised on this host.
- **AL12. A stale UI snapshot overwrites a policy changed elsewhere.** Compare the expected revision
  under the GPO store's shared write lock; refuse stale edits without writes.
- **AL12a. A Group Policy refresh that only changes the effective policy refuses the next local edit.**
  Applying the local rule just saved (a manual or background refresh) changes the effective policy and
  nothing in the local GPO, and the editor then refused the next apply as stale. Staleness of a local edit
  is decided by the local GPO revision only, because the write target is the local store. The effective
  policy stays display data: the snapshot revision still changes when it changes, so the view reloads, but
  an apply whose expected revision carries the current local part proceeds. A missing or empty local part
  in the expected revision is refused as stale, and a changed local revision still refuses (AL12).
- **AL13. A failed native save or rollback is reported as clean success.** Surface the native setter
  error, saved/verified state, backup location and rollback/partial outcome. Do not claim a native
  refresh or exact changed-file list when the cmdlet does not report it.
- **AL14. A sandbox path reaches the live local GPO.** Ship uses only the fixed system policy source;
  E2E writes require an explicit `SandboxGpoStorePolicy` strictly below the run data root. Tests never
  import, refresh or otherwise change live AppLocker policy or service state.
- **AL15. The native setter reports an error, or the rollback fails, after the requested XML is already live.**
  The apply reads the live XML again before it returns. When that read shows the requested XML, the write reached
  the local policy, so the result reports `wrote: true` on every early return: the reread before rollback is
  missing, the rollback write throws an AppLocker error, and the rollback throws a GPO store error. Reporting
  `wrote: false` there tells the caller that nothing changed when the local policy did change. Test:
  `AppLockerPolicyStoreNativeTests`.
- **AL16. OK on the rule sheet is treated as Cancel, so staged edits are lost.** OK runs the same path
  as Apply. The sheet closes when the apply succeeded or when nothing changed. A refused or failed apply,
  including invalid input, keeps the sheet open with its message and its staged edits. Cancel drops the
  edits, and a second OK while an apply runs does nothing. Tests:
  `SecpolAppLocker_OkAppliesEditAndClosesSheet` and `SecpolAppLocker_OkWithInvalidInputKeepsSheetOpen`.
- **AL17. Add Exception overwrites the primary condition.** The exception is entered in its own prompt,
  validated with the same rules as the primary condition, and staged in the exception list. The primary
  condition fields keep their values, and Apply writes the primary condition and every staged exception.
  Test: `SecpolAppLocker_AddExceptionKeepsPrimaryConditionAndStoresException`.
- **AL18. A rollback that is refused after the requested XML is live reports nothing written.** When the
  reread before rollback no longer shows the requested XML, the rollback is refused and no overwrite is
  attempted. The requested XML had already reached the local policy, so the refused result reports
  `wrote: true`, the same rule AL15 applies to the other early returns. The refusal keeps its status and
  error: Failed when the original XML is back, PartialFailure otherwise. Test:
  `AppLockerPolicyStoreNativeTests`.

## E2E acceptance written before product code

- Open the ordinary Secpol entry and verify all four captured collection nodes and row captions.
- Compare the local/effective empty policy against the captured Windows observation while preserving
  the stopped/manual `AppIDSvc` state and the original local GPO digest.
- In the sandbox GPO, round-trip all three offline native condition samples (publisher, path, SHA-256
  hash), including a SID principal, version bounds, exceptions and the exact serialized rule XML.
- Exercise each supported collection enforcement mode and invalid collection/condition combinations.
- Create a rule, edit only its name/action/condition, reopen the app, then delete that one rule.
  Independently parse the sandbox AppLocker XML after each operation and prove unrelated rules,
  unknown XML, and independently supplied effective fixture values are unchanged. Do not use the
  sandbox result as proof that the live `Set-AppLockerPolicy` path preserves unknown extensions.
- Exercise cancellation, no-op, stale revision, validation refusal, access denied, readback failure,
  and GPO partial-save result reporting. A failed operation must not claim that it wrote nothing when
  the store reports completed writes.
- Verify production construction is read-only in E2E and that writes reach only the recognized
  sandbox root. Run the shipping read-only smoke under an ordinary token and compare the live local
  and effective Windows reads with the checked-in capture. Keep native writes, forced refresh, and
  AppIDSvc changes untested and unclaimed.

The captured environment had empty local/effective AppLocker collections and a stopped/manual
Application Identity service. UI behavior that requires administration or a live policy change
remains pending until it can be captured without altering this host.
