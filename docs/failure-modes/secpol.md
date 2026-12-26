# Security Policy failure modes

Scope: planned 0.4.0 `Bwc.SecurityPolicy`, the `Bwc.Secpol` view and the standalone
`Bwc.Secpol.App` head. This list is a pre-implementation design gate. It names failure cases
before engine and UI code exists. The [engine contract](../contracts/security-policy-engine.md)
defines the intended response. The [parity inventory](../parity/secpol-inventory.md) identifies
the locally reachable classic behaviors that still need capture. No behavior below is claimed
as already tested or observed.

## A. Discovery and navigation

- **A1. A candidate node is assumed present without capture.** Inventory candidates remain
  `Pending` until the local `secpol.msc` tree and its reachable pages are captured. Do not
  claim complete parity, node counts or available actions from the candidate list alone.
- **A2. A visible node or extension is omitted.** Compare the full tree and expansion paths
  with the local console, including Network List Manager, Public Key, Wired and Wireless
  nodes where visible. Add each discovered family to the inventory before implementation.
- **A3. A hidden or unavailable node is fabricated.** Do not render a family the console
  cannot reach on the reference installation as if it were present. Record edition,
  privilege, service or policy restrictions separately from absence.
- **A4. A late result lands on another selection.** Bind every asynchronous result to its
  family, entry ID, request and local target. Changing family, selection or closing the view
  cancels prior work; discard any late result whose identity no longer matches.
- **A5. UI resource text is mistaken for native identity.** Stable provider IDs are not
  localized labels. Missing or duplicate resource keys must fail a resource check rather than
  change which native setting a row edits.
- **A6. Theme or high contrast hides state.** Pending edits, configured values, effective
  values, errors and unavailable states remain distinguishable in BWC themes and supported
  text scale. This is a shipping UI walkthrough item, not an invented classic observation.

## B. Snapshot, model and read outcomes

- **B1. One family fails and clears all other data.** Return successful family snapshots and
  typed errors independently. A permission error for User Rights must not erase an already
  read Account Policy snapshot.
- **B2. A failed enumeration is reported as an empty policy.** Preserve the native error and
  operation. Empty, absent, unsupported, denied and not-yet-read are distinct states.
- **B3. Configured and effective values are conflated.** Preserve both with independent
  availability. A configured value that is overridden, ignored or not effective remains
  configured and is not represented as the effective result.
- **B4. Missing and explicit default values compare equal.** Retain presence information so
  an absent native value is distinct from an explicitly written false, empty, zero or default
  value.
- **B5. Unknown native data is dropped or normalized.** Preserve unknown values, SIDs, rules,
  policy entries and order in the read snapshot. Do not rewrite them through an edit to an
  unrelated entry.
- **B6. Read access errors are hidden by stale cached data.** A denied or failed current read
  cannot be represented as a successful current snapshot. If the UI keeps an older snapshot
  visible, mark its age and prevent saving against it.
- **B7. Partial read produces a whole-family success.** Report per-entry and per-family
  outcomes; inaccessible entries remain explicit and are not defaulted.
- **B8. Provider reports a revision that cannot detect outside edits.** The revision must
  cover the native fields that the provider edits. Re-read before applying and refuse stale
  changes where a conflict can be detected. Unknown revision support must be reported rather
  than treated as an unconditional match.
- **B9. Cancellation becomes an empty result.** Cancellation remains
  `OperationCanceledException` or an explicit cancelled outcome; it is not converted to an
  empty snapshot or native error code.
- **B10. Results cross machine or family boundaries.** Requests and snapshots carry explicit
  target and family identity. Local-only providers reject remote or mismatched targets before
  dispatch.

## C. Validation, writes and cancellation

- **C1. A page writes while opening or browsing.** Reads, selection, sorting, filtering,
  opening a picker and cancelling a picker have no policy writes.
- **C2. An unchanged draft triggers a write.** A no-op returns `Wrote == false` (or equivalent)
  and does not refresh or mutate native state.
- **C3. One invalid entry follows earlier writes.** Validate the complete requested change set
  before the first native write. If validation requires native information, collect it first
  and return a typed refusal without partial changes.
- **C4. A stale draft overwrites an administrator's change.** Compare the current revision to
  the snapshot revision; return a stale/conflict outcome before dispatch when it differs.
- **C5. A control value is silently clamped, truncated or remapped.** Apply only classic
  behavior established in a capture. Otherwise validate and show the precise refusal; never
  silently choose a neighboring enum, account, rule or certificate.
- **C6. Access denied is shown as success or generic validation.** Preserve the original
  Win32, HRESULT or provider code and operation in the typed error and per-run artifact.
- **C7. Cancellation is ignored before dispatch.** Check the token immediately before the
  first native mutation and do not start a cancelled change set.
- **C8. Cancellation claims to undo an accepted write.** Once Windows accepts a mutation,
  cancellation stops later safe steps but reports completed work and possible remaining
  changes. It does not claim rollback.
- **C9. A later operation fails after earlier entries changed.** Return a partial result with
  every attempted and completed operation. Re-read affected configured and effective values;
  do not report whole-change success.
- **C10. Readback fails after a successful native write.** Report the write and the failed
  verification as separate facts. Do not discard the change or tell the user that the system
  remained unchanged.
- **C11. A provider refreshes too broadly.** Refresh only the affected family or object where
  supported. Never invoke a whole-machine reset to make the UI appear current.
- **C12. Error detail leaks private data.** Exceptions, resource text, telemetry and outcome
  artifacts omit passwords, private key bytes and secret credential inputs.
- **C13. Restored files are reported as a saved change.** When the second file of a save cannot be written, the store
  restores the first one. The result only said "partial failure" and "wrote", so a sheet told the user that the change
  was written. The result now also says that the old files are back, and only when the store compared them after the
  restore. A restore that is not exact, a failed policy refresh after it and a normal save do not set this. The status
  stays a partial failure, so nothing treats it as a success. A sheet can keep the draft and say that the old values
  were restored. Test: `SecpolProvider_RestoredFilesAreReported`.

## D. Writer boundary and fixture isolation

- **D1. A UI page writes a native store directly.** All mutations pass through the owning
  family provider and its validation and result handling.
- **D2. A security policy operation bypasses the GPO writer boundary.** `Bwc.Gpo` is the
  only direct Group Policy file writer. Where the classic oracle identifies a security
  extension as GPO-backed, delegate authoring through its approved `Bwc.Gpo` API and preserve
  unrelated records, comments, versions and extension registrations. The security-policy
  project must not directly mutate protected GPO paths or duplicate the GPO writer.
- **D3. A second provider writes the same store.** Each family/store has one named native
  writer and one policy boundary. Shared low-level helpers do not become alternate writers.
- **D4. E2E fixtures leak into ship.** Fake providers, fixture loaders, fixture environment
  variables and fixture selection factories compile only into the E2E flavor. Shipping
  binaries contain none of them and cannot fall back to fixture data.
- **D5. Invalid fixture data is partly accepted.** Missing, malformed or wrong-kind fixture
  inputs expose no partial state and select deny-all writes. There is no fallback to real
  Windows when the fixture cannot load.
- **D6. A write succeeds but its journal entry is missing.** Fixture journaling is one
  complete record per operation. If an append fails, that fixture operation does not execute.
- **D7. The shipping provider is mistaken for its fixture.** Live interop uses the shipping
  provider through the existing elevated runner. The existing live-test harness requires the
  explicit real-save marker before it executes a live write; this is a harness prerequisite,
  not a statement about user authorization.
- **D8. A live test changes more than its snapshot owns.** Capture the full touched-family
  starting state and object presence. Limit writes and cleanup to the owned object set.
- **D9. A live test omits original absence.** Record absent objects as absent, not as an
  empty default. Restoration must remove a newly created object and prove absence afterward.
- **D10. Restore is assumed from the restore call's exit code.** Independently reread every
  family and compare values, order, identities and original presence. A mismatch or failed
  reread fails the run and remains in the artifact.
- **D11. A family restore hides another family's change.** Save and verify a separate
  snapshot for every family. Restore and compare each one independently.
- **D12. Test outcomes cannot be repeated or attributed.** Keep the existing FlaUI desktop
  mutex, isolate each run's evidence, and record each assertion outcome plus the per-family
  before/write/restore/after artifact. Never overwrite a prior run's evidence.

## E. Account policy and lockout

- **E1. Password policy bounds or relationships are wrong.** Capture classic's displayed
  ranges, defaults, validation and cross-field rules. Reject unsupported or inconsistent
  combinations before writing; do not infer classic limits from a native type width.
- **E2. Lockout threshold, duration and reset values are mixed.** Keep the three settings and
  their effective values distinct. Preserve the classic behavior for disabled or zero states
  only after capture.
- **E3. A policy source is mistaken for the local value.** Identify local configured values
  separately from a domain-provided or effective value wherever the provider can establish
  source and precedence.
- **E4. A write changes more account settings than the user edited.** Submit only explicitly
  changed fields and reread all affected fields after the native operation.
- **E5. Restore proof does not cover a setting that was initially absent.** Capture value
  presence, exact values and effective state for every edited account or lockout field.

## F. Basic audit, advanced audit and global access auditing

- **F1. Basic and advanced audit policy disagree.** Preserve their separate representations
  and capture the classic precedence behavior. Do not combine or overwrite them silently.
- **F2. Advanced subcategory is missing, renamed or unsupported.** Keep the native identity
  separate from localized captions; report unsupported reads rather than mapping by text.
- **F3. Force-subcategory configuration is confused with an audit setting.** Model the
  controlling option separately and show its effect only when established by readback.
- **F4. Audit category flags are lost.** Preserve success and failure bits independently,
  including `No Auditing` and unknown native combinations.
- **F5. Global access auditing is treated as ordinary audit policy.** Capture its object and
  SACL-specific scope, order and configured/effective distinction independently.
- **F6. Security privilege is missing.** Preserve the access-denied code and required
  operation; do not report no auditing or an empty list.
- **F7. A multi-step audit edit partially applies.** Report completed subcategories and
  verify each one. Restore the original state per family in live E2E.
- **F8. Effective audit state is inferred from configured state.** Read it independently or
  mark it unknown. Do not claim event generation was verified unless the test collected that
  evidence.

## G. User Rights Assignment

- **G1. A displayed account resolves to the wrong SID.** Store and compare SIDs as identity;
  display names are labels. Do not replace a SID from a failed name lookup.
- **G2. Unresolved or deleted account entries disappear on save.** Preserve the original SID
  entries and order while editing unrelated principals.
- **G3. Built-in, service or group identities are normalized incorrectly.** Keep exact native
  identities and distinguish a group from an individual account.
- **G4. Removing a logon right blocks the active user or service.** The UI must show the
  captured impact and confirmation requirements before applying. E2E fixtures do not grant
  or remove real account rights by default.
- **G5. A privilege failure becomes an empty assignment.** Return a typed access failure;
  never show a blank editable list as authoritative.
- **G6. The entire right assignment is replaced with only visible entries.** Preserve
  unrecognized principals and write only the explicit user change.
- **G7. A live write cannot be restored.** Before editing, record every SID and its order,
  including an originally absent right; restore that single right and prove exact comparison.

## H. Security Options

- **H1. A display label maps to the wrong registry, LSA or system value.** Bind every option
  to a captured native identifier and source. A missing source mapping blocks editing.
- **H2. Missing, empty, false and default are collapsed.** Preserve presence and native type
  alongside the rendered value.
- **H3. Registry kind or string encoding changes during an unrelated save.** Keep the original
  kind and untouched value bytes; do not rewrite unknown values through a page edit.
- **H4. A policy source overrides the local option.** Report configured and effective
  separately where known and never label a policy-controlled value editable without proof.
- **H5. A dangerous option is applied without captured confirmation.** Match the classic
  confirmation and validation behavior from the inventory; do not invent extra defaults.
- **H6. One option write changes a neighboring option.** Snapshot and compare the owning
  native objects, including neighboring values, after the edit and restore.

## I. Windows Firewall and connection security

- **I1. Firewall profile settings are applied to the wrong profile.** Keep Domain, Private
  and Public profile identities separate and bind each rule to its actual profile scope.
- **I2. A firewall rule edits or deletes a similarly named rule.** Use stable native rule
  identity, preserve unknown conditions and order where meaningful, and detect ambiguous
  matches before a write.
- **I3. Effective policy is mistaken for local rule configuration.** Separate local,
  policy-sourced and active/effective views. Do not overwrite a centrally managed rule.
- **I4. Firewall service or provider is unavailable.** Return the original typed failure;
  do not report an empty rule set or change another provider.
- **I5. Rule collections are replaced wholesale.** Apply only explicit rule edits; preserve
  unrelated rules and their native identities.
- **I6. A connection-security rule confuses authentication, endpoint and profile fields.**
  Validate the complete captured rule shape before dispatch and keep connection rules distinct
  from firewall filters.
- **I7. A change cuts off the management session or connectivity.** Show the captured impact
  and confirmation behavior. Live tests use an owned reversible rule and must preserve the
  active console connection.
- **I8. Partial rule creation is mistaken for success.** Read back the exact created or
  modified identity and report each completed native operation.
- **I9. Restore deletes unrelated firewall state.** Snapshot only the owned rule or profile
  fields, preserve concurrent unrelated rules, and compare the original target independently.

## J. Legacy IP Security Policies

- **J1. A policy is attached to the wrong store or computer.** Capture assignment and store
  identity; refuse ambiguous or remote targets.
- **J2. A legacy policy is converted into a newer connection-security rule.** Keep legacy
  IPsec and Windows Firewall connection security as separate families and preserve native
  identifiers and semantics.
- **J3. Policy filters, actions or authentication sets are reordered or normalized.** Preserve
  captured order, unknown fields and exact associations during unrelated edits.
- **J4. Policy is active through another source.** Distinguish assigned, configured and
  effective policy; do not remove a policy based only on its display name.
- **J5. A native IPsec interface is unavailable or requires a privilege.** Return typed
  failure without falling back to an unrelated API or a successful empty policy.
- **J6. Restore removes another policy with the same caption.** Use stable native identity
  and independently verify the restored assignment and policy contents.

## K. Software Restriction Policies and AppLocker

- **K1. A restriction rule is matched by caption or path text alone.** Use captured native
  rule identity, rule type and scope. Detect ambiguous or unsupported rules before edit.
- **K2. Hash, certificate, path, network-zone or publisher data is lost.** Preserve every
  condition and its native representation; an unrelated edit must not simplify the rule.
- **K3. Default level or enforcement mode changes unintentionally.** Model default action,
  collection mode and enforcement separately, and write only fields the user changed.
- **K4. AppLocker audit mode is treated as enforced mode, or vice versa.** Show configured
  and effective collection mode separately where available.
- **K5. Invalid XML or schema is partially trusted.** Parse the full policy before writes;
  refuse the complete change set on malformed or unsupported input.
- **K6. A test rule blocks the app, shell or recovery tool.** Live edits must not affect the
  test host's execution path and require a captured, reversible target plus explicit marker.
- **K7. A whole policy export removes rules owned by another tool.** Merge only supported
  explicit edits, preserving unrelated and unknown entries. Never replace the entire store as
  cleanup.
- **K8. Effective enforcement is assumed from the policy file.** Reread the active policy
  state; do not claim enforcement or successful execution without separate evidence.
- **K9. Restore uses an incomplete policy snapshot.** Capture all fields of the owned policy
  object and compare the restored state independently, including original absence.

## L. Network List Manager

- **L1. A network is identified by its current display name only.** Bind a policy to stable
  native profile identity and detect a profile that changed between snapshot and save.
- **L2. A category or location rule is applied to a different network.** Preserve profile
  identity, category, permissions and configured/effective status separately.
- **L3. The active network changes during an edit.** Revalidate target identity immediately
  before dispatch; refuse a stale change rather than applying it to the newly active network.
- **L4. Policy-controlled state appears locally editable.** Surface source or unknown
  precedence and preserve centrally controlled fields.
- **L5. A read failure looks like an unclassified network.** Keep access failure distinct
  from an actual public, private or unidentified category.
- **L6. Restore affects another network profile.** Save and restore one stable profile at a
  time and prove other profiles were not changed.

## M. Public Key Policies

- **M1. A certificate is selected by subject text alone.** Use store, thumbprint and full
  certificate identity; distinguish duplicate subjects.
- **M2. A native picker cancellation changes the draft.** Cancellation leaves the pending
  value unchanged and performs no native write.
- **M3. A picker imports or exports private material unexpectedly.** Preserve Windows
  picker's native scope, do not copy private key bytes into app state or artifacts, and use
  only the captured operation.
- **M4. An expired, untrusted or unavailable certificate is silently substituted.** Keep
  certificate status visible and refuse substitution without explicit user choice.
- **M5. Encrypting File System recovery agents are reordered or dropped.** Preserve each
  identity, certificate and order while changing a different item.
- **M6. Certificate store changes use the wrong scope.** Record machine versus user store
  and provider access explicitly; refuse an ambiguous target.
- **M7. Restore cannot prove certificate policy equivalence.** Compare certificate
  thumbprints, native store and recovery-agent membership; never claim private-key restore
  from a public policy snapshot.

## N. Wired and Wireless extensions

- **N1. A wireless policy is confused with a wired policy.** Keep IEEE 802.11 and IEEE
  802.3 families, profile identities and policy sources separate.
- **N2. A WLAN profile is selected by SSID text only.** Use stable profile identity and
  preserve network type, authentication, cipher and EAP configuration as distinct fields.
- **N3. Secret material is read into labels or artifacts.** Do not emit wireless keys,
  passwords, EAP secrets or credential-bearing XML in errors, journals or snapshots.
- **N4. A profile is deleted or reordered while another is edited.** Preserve unrelated
  profiles and detect outside edits before dispatch.
- **N5. Wired authentication or machine/user scope is lost.** Retain the captured 802.1X
  identity, scope and unknown settings; do not reduce the profile to a display name.
- **N6. Wireless or wired service is unavailable.** Return an access/provider error, not an
  empty policy collection.
- **N7. A live profile edit disconnects the machine or test session.** Do not use the active
  management path as a test target. Require a separate owned profile and reversible snapshot.
- **N8. The reference machine exposes neither extension.** Keep the candidate inventory row
  pending until capture proves absence; do not implement invented pages or declare full
  parity from a different Windows edition.

## O. Installer, platform and completion claims

- **O1. A stale installation layout omits the standalone app or shortcut.** Installer E2E
  covers previous layouts, the 0.4.0 upgrade and rollback, including independent cleanup of
  every new app file and shortcut.
- **O2. Two gate runs use different source revisions.** Both x64 gates must start and finish
  on the same clean commit and keep separate repeatable outcome artifacts.
- **O3. ARM64 cross-publish is called native verification.** Record cross-publish separately;
  native ARM64 remains open until run on ARM64 hardware or VM.
- **O4. Windows 10 or domain behavior is generalized from the reference system.** Keep
  separate coverage gaps until those configurations are exercised.
- **O5. Documentation or compile success is called completed parity.** Keep release and
  inventory statuses pending until captures, gates, installer cases, elevated edit/restore
  proof and manual shipping walkthrough are all recorded.
