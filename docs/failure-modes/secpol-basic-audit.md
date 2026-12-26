# Basic Audit failure modes

Scope: the nine captured rows under `Security Settings > Local Policies > Audit Policy`.
Their stable mapping comes from `artifacts/oracle/secpol/reference/basic-audit-20261203T091358Z.json`:
classic row caption, Event Audit template key, `POLICY_AUDIT_EVENT_TYPE` index, native category
and GUID. Runtime code embeds the approved mapping and never reads the oracle artifact. The
authoring source is the local Security Template `[Event Audit]` override. The native category
state is read independently with `LsaQueryInformationPolicy(PolicyAuditEventsInformation)`.
The provider writes only the captured Event Audit entries through `SecurityTemplateStore`; it
never calls `LsaSetInformationPolicy` or writes the LSA registry value. There are no inferred
subcategory aggregates.

The owner contract is [security-policy-engine.md](../contracts/security-policy-engine.md).
The scoped sandbox E2E is `scripts/e2e/check-secpol-basic-audit-template.ps1`, which the gate runs through
`scripts/secpol-checks.js`; GUI acceptance
cases live in `tests/Bwc.E2E/Secpol/` and use the existing GUI gate and per-run result artifact.

## Read and source failures

- **BA1. Captured rows or native indexes are guessed.** Keep the nine classic rows in captured
  order and use the exact explicit mapping artifact. A missing mapping is a typed unsupported
  outcome; never derive an Event Audit key, category index, or caption from a display string.
- **BA2. Local configured and native values are merged.** Show Event Audit template overrides
  separately from LSA category values. Absence of a local override is `NotConfigured`, never
  `None`, and does not replace the native LSA value. Label each source in the view and Properties.
- **BA3. `none` is treated as removal.** The editable enum values are `none`, `success`,
  `failure`, and `both`. `none` writes the explicit numeric zero. “Remove Local Group Policy
  override” is a separate operation that removes the template key; it never serializes `none`.
- **BA4. LSA returns a different or truncated event count.** Read `MaximumAuditEventCount`
  from `POLICY_AUDIT_EVENTS_INFO`, reject unreasonable counts or invalid buffers, and map only
  indexes present in the native array. A missing mapped index is `Unknown` or `Unsupported`; do
  not index beyond the returned count or assume that the enum has nine entries forever.
- **BA5. A native LSA call fails or returns malformed data.** Preserve the NTSTATUS and mapped
  Win32 diagnostic code with the family and operation. Validate the returned structure, mode,
  count and event pointer. Free every successful LSA information buffer with `LsaFreeMemory`
  and close every opened policy handle with `LsaClose`, including decode and cancellation paths.
- **BA6. LSA access denial is reported as an empty policy.** Return per-entry denied outcomes
  with the native error code. Do not show zero or a default. Local template entries may still be
  readable and remain independently visible.
- **BA7. One source fails and erases the other.** Keep each configured Event Audit result and
  each LSA result independent. A failed template read does not erase native observations; a
  failed LSA read does not erase a successfully read local override. Preserve partial outcomes.
- **BA8. Auditing mode is disabled or the legacy policy is superseded.** Report the exact LSA
  `AuditingMode` alongside native event options. Read `SCENoApplyLegacyAuditPolicy` independently
  and visibly warn when category-level policy may be ignored by advanced audit subcategories.
  Never modify this value, force advanced-audit settings, or infer a merged effective value.
- **BA9. The advanced-audit override key is missing, malformed or unreadable.** Distinguish a
  missing DWORD (no value observed), an explicit zero, an explicit nonzero value, and a read
  error. Do not silently treat access denial or malformed registry data as disabled.
- **BA10. A configured Event Audit value is malformed or unsupported.** Only exact integer
  values 0 through 3 map to the four enum choices. Preserve unsupported or failed template
  outcomes as read-only; never clamp or coerce the value.
- **BA11. A native value is not recognized.** Map only LSA option values 0 through 3 and only
  known audit indexes. Preserve unknown raw options as a typed failed/unknown result rather than
  treating unknown bits as success, failure, or both.
- **BA12. A caller requests a remote target, wrong family or an unknown entry.** Reject before
  reading or writing. The provider supports only `BasicAudit` on the local machine and the nine
  captured entry IDs.

## Apply and UI failures

- **BA13. A view edit writes native LSA state.** The provider's only writer is the existing
  `SecurityTemplateStore` over the closed Event Audit catalog. No view code invokes native LSA,
  registry, secedit, gpupdate or another policy writer.
- **BA14. Local validation accepts an out-of-set enum or a malformed edit.** Validate the typed
  enum against the four allowed values and reject duplicate, unknown, missing, wrong-family or
  wrong-target edits before calling the store. A rejected change performs no write.
- **BA15. A stale edit overwrites a newer local template.** Include both the template revision
  and the native observation/override inputs in the provider revision, as two separate parts. Only
  the template part decides if an edit is stale, because a policy refresh changes the native values
  and nothing in the template (AC21 in `secpol-account-policies.md`). Let the store's scoped
  stale check refuse; do not retry automatically. Return a stale result and refreshed snapshot.
- **BA16. Cancellation is reported as a successful edit.** Honor cancellation before entering
  the store. Once the store has written, preserve its write/partial status and independently
  read back; never claim cancellation rolled back a completed save.
- **BA17. A write, refresh, rollback or readback fails.** Preserve the store's status, completed
  operations, written paths and native error. After any write, re-read the family. A readback
  failure is partial failure with `Wrote=true`, never a verified success.
- **BA18. Unrelated audit entries change with one edit.** Apply only requested Event Audit keys.
  The sandbox E2E compares the complete supported catalog before and after and proves that
  untouched settings, `System Access`, registry entries, and the effective LSA snapshot do not
  change as a side effect of the provider's authoring save.
- **BA19. Removing an override writes explicit `none`.** Verify that clear removes only the
  selected Event Audit key and readback reports `NotConfigured`; the same row's effective LSA
  state remains independently read.
- **BA20. The E2E build reaches a live writer.** A default E2E provider has no store and refuses
  Apply. Only the explicit sandbox constructor accepts an `IGpoStorePolicy`; validate the fixed
  repository sandbox root and template paths before writing. Ship has a normal constructor and
  never reads the E2E fixture-path environment variable.

- **BA31. A denied read of the effective value locks a row whose local policy was read.** The status of the row is then
  Denied, and the sheet refused every edit although only the local template is written. The sheet now decides by the
  local policy alone (AC28 in `secpol-account-policies.md`). Test:
  `SecpolBasicAudit_DeniedEffectiveValueKeepsRowEditable`.

## E2E acceptance

- **BA21. The ordinary app path does not load Basic Audit.** Launch the standalone Secpol
  executable from the normal root, navigate `Local Policies > Audit Policy`, and verify the
  nine rows in captured order, toolbar Properties state, source headers and localized captions.
- **BA22. Properties confuse current value, explicit `none`, and removal.** Open each enum
  editor against the fixture, verify all four choices, stage `none` without enabling the remove
  checkbox, and verify an explicit `none` is saved as a configured value.
- **BA23. Cancel changes the fixture or native effective state.** Stage a different audit
  choice, cancel, and verify the fixture hash and independent local LSA values are unchanged.
- **BA24. Save is cached only in memory.** Apply a fixture edit, close/reopen the app against
  the same run fixture, and verify the configured value and source labels persist while effective
  LSA values remain independently reported.
- **BA25. Clear deletes the wrong state.** Remove one configured override, verify only that
  Event Audit key becomes absent, verify all other template sections and keys are byte/value
  equivalent, and verify the LSA effective value is unchanged.
- **BA26. Access denied, stale or partial status looks successful.** Exercise controlled
  E2E-only fault cases for native read denial, concurrent stale template edits and post-write
  readback failure. Each must show its typed failure/status and preserve the corresponding
  fixture/native readback evidence.
- **BA27. The typed provider is tested only through a fake.** A repeatable sandbox check must
  construct the actual `BasicAuditPolicyProvider` with `SandboxGpoStorePolicy`, write and remove
  one setting on disk, prove the other settings and template sections are preserved, and capture
  an artifact with comparisons and the final snapshot. It must not change native LSA audit state.
- **BA28. A shipping read-only path is skipped.** Publish the normal standalone application and
  run the native read-only smoke with no E2E fixture. Confirm source labels, row ordering,
  Properties, LSA values or a truthful native access error, and unchanged local policy.
- **BA29. Post-write readback failure returns the pre-write snapshot as refreshed.** If cancellation
  or another readback exception occurs after the sandbox store reports a write, preserve
  `Wrote=true`, report `PartialFailure` with the typed readback error, and return no refreshed
  snapshot. Never label `current.Snapshot` as a post-apply observation.
- **BA30. The cancellation path is checked only with a fake writer.** Use the actual
  `BasicAuditPolicyProvider` and `SandboxGpoStorePolicy`; a sandbox refresher cancels the token
  after the store has persisted and reread its own state. Assert that the provider's subsequent
  cancellation produces `PartialFailure`, `Wrote=true`, a readback-cancelled error and an empty
  `RefreshedSnapshots`, while the changed template remains independently readable.

