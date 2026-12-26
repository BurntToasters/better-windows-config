# Security Policy firewall provider failure modes

Scope: the local Local Group Policy Object view of Windows Firewall and connection
security for BWC 0.4.0. The provider uses the Windows `NetSecurity` CIM provider in
`root/StandardCimv2` and the `localhost` policy store. `ActiveStore` is an effective
merged view and is never a substitute for that configured store. This inventory is
written before provider implementation; it defines failures the implementation and
read-only check must avoid.

## Read and identity failures

- **F1. Active policy is presented as local configuration.** Read configured values
  only from the explicit local `localhost` policy store. Read `ActiveStore` separately
  for effective profile values; never fall back to it for configured state. Do not use
  COM effective firewall state or a merged rule enumeration after a provider error.
- **F2. A local not-configured profile is shown as disabled or permissive.** Preserve
  `NotConfigured` as configured absence for each profile property; never coerce it to
  false, allow, or block.
- **F3. A profile's values are attributed to the wrong network category.** Keep
  Domain, Private and Public in stable identifiers and independently bind every read
  and write to one of those native profile identities.
- **F4. A localized rule name is used as the edit key.** Use the provider's native
  stable `InstanceID`/rule identity. Captions are labels only. Refuse duplicate or
  missing native identities rather than selecting the first match.
- **F5. Firewall and connection-security rules are mixed.** Enumerate the matching
  native rule class for each family. Do not reclassify a firewall filter as an IPsec
  connection-security rule or vice versa.
- **F6. Direction is missing, localized, or misread.** Preserve the native direction
  enum and stable rule reference. Unsupported native enum values remain visible as
  unsupported outcomes; they are not mapped to Inbound or Outbound.
- **F7. Enumeration failure is reported as an empty policy.** Return typed failed
  entry outcomes and the original provider operation/code. Empty is valid only after
  successful enumeration of the selected local store.
- **F8. A partial profile read creates a complete snapshot.** Read each profile and
  supported property independently; retain per-entry errors and do not synthesize
  defaults for unread properties.
- **F9. A provider API changes or is unavailable.** Keep the local CIM namespace,
  class, property, method and return-code failures observable. Do not invoke
  PowerShell, shell commands, UI automation or a different provider in the shipping
  implementation.

## Edit and verification failures

- **F10. A change targets another profile or family.** Validate the provider family,
  local target, entry ID and profile ID before native dispatch. Reject malformed or
  unknown IDs without writing.
- **F11. A stale profile edit overwrites an outside administrator change.** Build a
  deterministic revision from the complete local-GPO profile values and rule
  identities/directions used by this provider, reread immediately before mutation,
  and refuse when the revision differs.
- **F12. NotConfigured is confused with setting a native default.** Model removal of
  an explicit local profile value as `SecurityPolicyRemoveValueChange`; set only a
  supported, explicit value. Preserve each untouched property.
- **F13. A rule edit or removal matches a similar caption.** A rule operation uses
  only its unambiguous native identity and the expected revision. If the API surface
  does not expose a complete typed representation for the rule fields being edited,
  refuse that operation instead of rewriting or deleting a whole rule.
- **F14. An invalid member of a change set follows a valid write.** Validate every
  requested profile edit, value type, allowed enum and identity before the first
  write. An unsupported operation refuses the entire set before dispatch.
- **F15. An accepted profile write is reported as rolled back after cancellation.**
  Check cancellation between independent provider calls; once a native write is
  accepted, record it and report possible partial state instead of claiming undo.
- **F16. A write is reported successful without reread.** Reread the exact local
  profile values through the independent supported provider path after each accepted
  edit. A write followed by readback failure is partial failure.
- **F17. A profile write replaces unrelated settings.** Send only explicitly changed
  fields for one profile. Do not serialize a full profile snapshot as a replacement
  or write an entire policy store.
- **F18. A live check changes the workstation firewall.** The default verification
  script is read-only and compares configured values against `Get-NetFirewallProfile
  -PolicyStore localhost`, effective profile values against `Get-NetFirewallProfile
  -PolicyStore ActiveStore`, and configured rule identities against the local rule
  cmdlets. It never changes firewall profiles, rules, IPsec policy, service state,
  security defaults or remote stores.
- **F19. Effective rules conceal configured absence.** The reference host has zero
  local-GPO firewall rules and zero local-GPO IPsec rules while its active firewall
  has hundreds of rules. The check records both stores independently and never asserts
  that those active rules are locally configured.
- **F20. A changed rule or profile cannot be independently restored.** Any future live
  edit E2E must capture native presence and full owned values first, change only its
  owned object, independently restore it, and prove exact readback. The read-only
  comparison is not write or restore proof.
- **F21. Repeated reads leak CIM objects or native handles.** The session owns every
  returned profile and rule instance and disposes them after the snapshot is materialized
  or the apply operation finishes. Dispose the successful `ModifyInstance` result too.
  MMI may defer release of its native MI handle graph until wrapper finalization, so the
  focused read check samples process handles after finalization across two equal warmed
  batches; those samples are diagnostic and have no fixed numeric acceptance threshold.
- **F22. A query fails midway and leaks earlier rows.** Track each returned CIM
  instance as it is enumerated, so session disposal still releases partial results
  when a later row or provider callback fails.
- **F23. A profile update serializes untouched properties.** Send a sparse native
  profile instance containing only its stable key and the explicitly requested fields.
  Refuse dispatch if the outgoing property names differ from that allowlist.
- **F24. A rule display label or partial key redirects a rule edit.** Rule edits use
  the family, explicit `localhost` policy store, native class, and complete native key
  tuple from the selected snapshot. Require exactly one re-read match immediately
  before dispatch; never edit by display name, group, wildcard, or encoded label.
- **F25. A parent rule changes while one of its linked filters remains stale.** Read
  and fingerprint the rule plus every linked address, application, service, protocol/
  port, interface/type, and security filter exposed by the NetSecurity association.
  Refuse a change if a filter is missing, duplicated, or cannot be read completely.
- **F26. A sparse property edit drops untouched filter values.** Translate only the
  explicitly changed typed fields into the corresponding rule or associated-filter
  inputs. Unknown provider properties, unknown enum values, and unrelated filters are
  retained; if the native operation cannot preserve them, refuse before the first write.
- **F27. A protocol or endpoint value reaches Windows in a lossy form.** Validate
  protocol, port/range, ICMP, address, profile, interface, application/service and
  IPsec authentication values against their documented type and cross-field rules.
  Preserve list ordering and exact values; do not convert unsupported filter fields to
  `Any`, zero, or an empty list.
- **F28. A multi-instance rule operation is mistaken for an atomic write.** Native
  rule and filter operations can partially succeed. Journal each completed native
  operation, stop on the first error or cancellation, and either remove only objects
  created by this call or report a partial result with the exact objects that may
  remain. Never claim rollback without independent reread of every owned object.
- **F29. Rule creation overwrites an existing rule or leaves orphan filters.** Check
  the proposed stable native name/identity for collisions in the configured store,
  validate the complete rule before dispatch, and on failure clean up only the new
  rule and filters whose identities this operation recorded. Reread to prove both the
  rule and created filter set are absent before reporting clean failure.
- **F30. A wizard writes before the user completes it.** Keep wizard values in a
  local draft. Cancel, Back, closing, picker cancellation, invalid input, and stale
  state do not write. The Finish command submits one validated create change set and
  then refreshes through the local provider.
- **F31. A connection-security edit silently drops authentication-set references.**
  Read the rule and its referenced main-mode, quick-mode, phase-1 and phase-2
  authentication/crypto objects as one typed snapshot. Preserve references that are
  not edited; refuse edits when referenced set data is unavailable or ambiguous.
- **F32. A rule from ActiveStore is edited as though locally configured.** Expose
  configured rule details only from `localhost`. Effective rule details, when read,
  are a separate `ActiveStore` observation keyed only when an unambiguous match can be
  established. A local absent rule remains absent even if a similarly named active
  rule exists.
- **F33. An E2E writer reaches the machine policy store.** The E2E flavor must have
  no path to native mutation. Sandbox writes require an explicitly injected fixture
  store below the test run's isolated data root; the fake store rejects `localhost`,
  `ActiveStore`, arbitrary paths, and every target outside its own fixture. The
  read-only live comparison remains separate and hashes native stores before/after.
- **F34. Connection-security properties are rendered as firewall filters.** A
  connection-security rule has authentication levels, mode, tunnel endpoints, and
  linked authentication/crypto-set references rather than firewall direction and
  port filters. Route it to a dedicated typed details view; show each read or failure
  explicitly and read effective values from `ActiveStore` only for a unique complete
  native identity match.
- **F35. A writable CIM object is assumed to make every CIM property writable.**
  Inspect the installed class metadata before composing an update. In the local
  NetSecurity class, `MSFT_NetFirewallRule.Enabled` is read-only for sparse edits;
  existing-rule enable/disable uses the rule methods. Rule creation omits this field,
  then invokes `Enable` and verifies its UInt32 return code plus the reread. A failure
  after the create has been accepted is a partial result naming the create and enable
  steps; never report rollback unless the native provider confirms it.
- **F36. A dialog template violates its host's button invariants.** Property sheets
  require an initially disabled Apply button, and a classic dialog may have only one
  default button. Keep template defaults valid before opening the native-style UI;
  switch the wizard's default action when the active page changes. An exception while
  constructing a dialog must leave the page usable and expose its diagnostic in the
  isolated E2E log.
- **F37. A CIM method response omits its return code.** `Enable` and
  `Disable` may answer with no `ReturnValue` (failures arrive as `CimException`). An
  absent value is an indeterminate native result, neither success nor failure: the
  provider continues, performs the independent reread, and fails the apply unless the
  reread proves the requested enabled state (see F73 to F76). A non-zero value fails.
- **F38. Editing a firewall IPsec filter loses or guesses its authentication
  semantics.** Keep `Authentication` and `Encryption` as their separate documented
  `UInt16` enums, preserve the rest of the linked security filter through sparse
  updates, and refuse unknown numeric values. Keep raw local-user, remote-user and
  remote-machine security descriptors read-only until a native picker/parser can
  round-trip them exactly.
- **F39. Delete confirmation identifies a rule only by its abbreviated fingerprint.**
  The confirmation names the captured rule display name and may include its stable
  fingerprint. The operation still resolves and removes the captured native identity;
  the user must be able to distinguish the object they are confirming.
- **F40. A wizard renders a localization resource key as a button caption.**
  Use an existing localized resource for each visible wizard action and verify the
  accessible caption. Do not display internal resource keys such as `WizardNext`.
- **F41. Text input is treated like an enum selection.** The rule protocol field is a
  text box and must be set and validated as text. E2E invalid-input and create paths
  must verify every stage so a failed control operation cannot silently short-circuit
  the scenario.
- **F42. A denied ActiveStore read becomes an empty effective policy.** Enumerate
  `connection-security.rules.enumeration` from `localhost` and expose the separate
  `connection-security.active-rules.enumeration` from `ActiveStore`. A denied or failed
  active query carries no zero count; local configured rows and counts remain intact.
- **F43. ActiveStore rules are copied into Local GPO when local enumeration is empty.**
  Keep the two counts and their source labels separate. An ActiveStore rule, including
  one with the same display name, never creates a configured identity or enables local
  editing.
- **F44. An effective connection-security field is attached through a duplicate or
  partial key.** Map a local rule to ActiveStore only when the complete native
  four-property rule identity occurs exactly once in both enumerations. Missing,
  incomplete, duplicate or non-matching identities leave effective fields unknown;
  a denied ActiveStore enumeration marks effective data denied without changing local
  configured outcomes.
- **F45. The empty Local GPO page hides the ActiveStore result.** The normal
  Connection Security Rules page reports the local enumeration result and the
  independent ActiveStore count, denied status or unknown status. It never describes
  an unavailable effective count as zero.

- **F73. `Enable` or `Disable` returns no status and the apply is failed or trusted blindly.** The
  NetSecurity rule methods can answer through a `CimException` and return no `ReturnValue` when they
  succeed, so an absent status is not a failure by itself and not a success either. The provider treats
  an absent status as unknown, continues, and lets the post-write reread decide: the create path needs
  `enabled=true` on the reread rule, and an enable or disable edit needs the requested `enabled` value.
  Detection: the apply result is Complete only when `RuleChangesMatchSnapshot` passes; an absent status
  never marks a step Completed on its own authority.
- **F74. `Enable` or `Disable` returns a non-zero status.** A non-zero `UInt32` is a native refusal.
  Throw `SetLocalFirewallRuleEnabled` with `EnableReturn:<n>` or `DisableReturn:<n>` and the
  reread follows as a partial result; a non-zero status is never overridden by the reread.
- **F75. The create succeeds but the reread does not show the rule.** The create may have been accepted
  while the enumeration omits the identity or a field differs. `RuleChangesMatchSnapshot` requires the
  created identity entry to be `Read` and every drafted field to match; otherwise the apply is a
  `PartialFailure` named `VerifyLocalFirewallRuleEdit` with `ReadbackMismatch`, `Wrote` stays true, and
  the refreshed snapshot is returned so the page shows the rule that exists.
- **F76. The reread shows the rule disabled after an absent or zero enable status.** The status is not
  evidence of the state. The expected `enabled=true` (create) or requested value (edit) is compared on
  the reread, a disabled rule fails the apply with `ReadbackMismatch`, and no step reports success from
  the method call alone.
- **F77. A firewall apply fails and the product log has no line.** The wizard and the properties sheet
  showed only the native code, and a raw exception type name could not locate its throw site. The UI
  layer writes one `Log.Warn` per failed apply with the failed operation name (`SecurityPolicyException.Operation`),
  the result status, whether anything was written, the native error kind and code, and the type and
  message of the innermost provider exception. It writes no rule name, program path, address, or other
  draft value; the provider's own messages are fixed text.
- **F78. Writing the diagnostic changes the apply result.** Building the line could throw (a message
  getter or an odd exception) and `Log` has its own fallback. The helper catches every failure of its own
  formatting and writes nothing in that case; the apply result, the status text, and the refreshed
  snapshot are produced before and independently of the log call.
- **F79. A rule created with an empty Description fails its own reread.** The NetSecurity provider answers
  a rule that was created with `Description=""` with a NULL `Description` property, and the firewall read
  mapped a NULL text property to a failed `description` entry, so `RuleChangesMatchSnapshot` never saw a
  configured value and the apply was `ReadbackMismatch` for a rule that is correct. A NULL Description on a
  firewall rule is the same native state as an empty one (the property is optional and unset), so the firewall
  read maps a Description property that exists with a NULL value to the configured empty string. A
  Description property that is missing from the instance, or that is not a string, stays a failed entry, and
  `display-name` keeps its strict mapping. Detection: the create reread compares the drafted empty
  description with an observed configured empty string. Containment: only the firewall family changes; the
  connection-security Description keeps its strict null handling.
- **F80. Profile tokens are compared as an ordered list.** A rule created for Domain, Private and Public
  can be read back as the native `Any` profile (value 0), and a user can type the same profiles in another
  order, so an ordinal sequence comparison reports a mismatch for the same native state. The verification
  compares `profiles` as a set of Domain, Private and Public, where `any` stands for all three, because those
  are the same applicability. A strict subset never equals `any`, a missing profile never matches, and the
  read mapping itself is unchanged (an unsupported bit pattern still reads as unsupported). Detection: the
  create reread and a profiles edit reread compare the normalized sets. Containment: the equivalence applies
  to the `profiles` token only. F87 and F102 describe how the other lists are compared.
- **F81. A readback mismatch names no field.** `ReadbackMismatch` could only say that one of thirteen
  fields differed, so a failed elevated run could not be fixed without another elevated run. When
  `RuleChangesMatchSnapshot` fails for a create, a rule edit (including the enabled edit), or a delete, the
  provider builds one fixed-format detail string and carries it as the inner exception of the failure:
  `firewall-readback-mismatch fields=<n>; <token> expected=<kind>(<value>) observed=<status>[/<configured>]:<kind>(<value>) [error=<code>]`.
  The shipping UI writes it as its own `Log.Warn` line next to the failed-apply line. `display-name` and
  `description` log only their lengths; every other field logs its value, clipped to 120 characters with
  control characters replaced. Detection: the line lists every mismatched field token, including a missing
  identity, a duplicate entry, a failed or unknown read, and an unsupported value.
- **F82. Building or writing the mismatch detail changes the apply result.** The detail is formatted after
  the comparison has produced its answer, a formatting problem is caught and replaced by a fixed
  `detail-unavailable` marker for that field, the status, the operations, and the refreshed snapshot are
  unchanged, and the UI helper catches its own logging failure like F78.
- **F83. A rule with Any address, port, or service filters fails its own reread.** The NetSecurity filter
  classes report the Any state as a property that is present on the filter instance with a NULL value (flags
  `Property, NotModified, NullValue`); PowerShell only displays it as `Any`. The firewall read mapped a NULL
  `LocalAddress`, `RemoteAddress`, `LocalPort`, `RemotePort`, or `ServiceName` to an unknown entry, so the
  wizard's expected `Any` could never match and a correct inert block rule ended in `ReadbackMismatch`. The
  firewall read now maps one of those five properties, present on the filter instance with a NULL value, to
  the configured `Any` (a one element list for the four list fields, the text `Any` for the service), which
  is the value the wizard drafts and compares. A non-null value is read unchanged. A property that is absent
  from the instance, or whose value has the wrong type, still reads as unknown or failed exactly as before.
  Detection: the create reread compares the drafted `Any` with the observed configured `Any`. Containment:
  only the firewall family and only these five fields change; the package, protocol, icmp-type,
  interface, and security filter fields keep their null handling, and connection security rules, which share
  the read helpers, keep theirs. The program field (`AppPath`) follows F84.
- **F84. A rule for any program fails its reread on a NULL `AppPath`.** The NetSecurity application filter
  reports Any as a present `AppPath` property with a NULL value; 88 of 576 application filters on the
  reference host do. The create reread of a Port or Custom rule with Program `Any` therefore compared
  `program` with an unknown entry and reported `ReadbackMismatch` for a rule that exists. The firewall read
  maps a present NULL `AppPath` to the configured `Any`, under the rule of F83; a missing property or a
  non-string value keeps its current result. Detection: the create reread compares the drafted `Any` with
  the observed `Any`. Containment: only the firewall `program` field changes. Existing E2E: none reads a NULL
  `AppPath` from CIM. `SecpolFirewall_ProgramAndCustomWizardsCreateTypedLinkedFilters` uses a fixture that
  stores the text `Any`, so it does not cover the NULL case.
- **F85. A NULL `Protocol` is read as Any.** The protocol-port filter reports Any as the text `Any`. Of the
  first 400 rules on the reference host, read through their associated port filters, 17 filters reported
  `Any` and none reported a NULL protocol. The protocol field therefore keeps its text read, and a NULL
  protocol stays Unknown. The class metadata allows NULL for `Protocol`, but no observed state needs it.
  Existing E2E: none; the port-wizard test drafts `TCP`, not `Any`.
- **F86. Connection-security Mode uses the wrong native values.** `NetSecurity.IPsecMode` in the installed
  `NetIPsecRule` CDXML is None 0, Tunnel 2 and Transport 3. The provider maps 0 to `none`, 2 to `tunnel`
  and 3 to `transport`; a value outside the map keeps its Unsupported read with the native number. The
  provider has no label-to-native direction for Mode, because only the Description of a connection-security rule can be
  edited, so the map is read-only. Existing E2E: `SecpolFirewall_ConnectionSecurityRowsShowConfiguredDetailsAndUnknownEffectiveValues`
  checks the `Mode: Tunnel` label from a fixture that stores `tunnel`; none reads a native Mode number.
- **F87. A string-list field is compared in Windows order and case.** Windows may return the members of an
  address, port or interface list in another order or case, so an ordinal sequence compare reported a
  mismatch for the same set. The readback compares each string-list field as a set with case-insensitive
  members (addresses and ports by value, see F102). Scalar fields keep their exact comparison except `protocol` and
  `program`, `profiles` keeps the set rule of F80, and the integer `interface-types` field is a scalar and stays exact. Containment: a missing or extra member still
  mismatches. Existing E2E: none; the port-wizard and Program/Custom wizard tests read fixtures that keep the
  drafted order.
- **F88. A rule delete is confirmed by a failed rule read.** The delete check treated a snapshot without rule
  entries as proof of removal. A failed rule enumeration (`firewall.rules.enumeration` Failed, which the rule
  read and the session failure both produce) has no rule entries, so a failed re-read was reported as removed.
  The delete check now accepts absence only when that enumeration entry is Read; otherwise it reports
  `ReadbackMismatch` with `observed=unverified` and the apply is PartialFailure. Existing E2E:
  `SecpolFirewall_EnableDisableAndDeleteTargetOneSelectedRule` covers a successful delete readback only; none
  forces a failed re-read.
- **F89. Enter on a focused Cancel button advances or creates the rule.** The wizard's key hook took Enter on
  every page as Next or Finish, so with Cancel focused the wizard moved on, and on the last page it could write.
  Enter on a focused button presses that button, as `ClassicDialog` does for every dialog, and Enter in a field
  still presses Next or Finish. Detection: Enter with Cancel focused closes the wizard and the fixture is
  unchanged. Containment: only the wizard's Enter hook changes; the Cancel, Next and Finish commands are as before.
  Existing E2E: none presses Enter on a focused button; the wizard tests use `ClickDialogButton`. Added:
  `SecpolFirewall_WizardEnterOnCancelClosesWithoutWrite`. The wizard has no Back button, so no Back check exists.
- **F90. A late firewall render writes into a page the user has left.** `ApplyFirewallRuleChangesAsync` wrote the
  status and rendered the snapshot after its awaits without checking that the view, the current node and the
  current provider were still those the command started with. The open-wizard failure path had the same gap.
  Each await that precedes a UI write now returns, or skips the write, when the view is closed
  or the page has changed. Detection: the guard is the same condition the modal slot already uses. Containment:
  only the firewall command and open paths of `SecpolRootView.Firewall.cs` change. Existing E2E: none leaves a page while a command is pending.
- **F91. A refused rule save wipes the properties draft.** A stale or failed apply reloaded the whole sheet from
  the latest snapshot, so the values the user had typed were replaced by the configured values. The sheet now
  keeps the draft, updates the snapshot and revision, and reloads only after a success or when the rule is gone.
  Detection: a stale apply shows the message and the staged action is still Block. Containment: only the save
  paths of `FirewallRulePropertiesSheet` change; a successful save still reloads. Existing E2E:
  `SecpolFirewall_StaleRuleEditIsRefusedBeforeWrite` checks the status and that nothing was written, not the draft.
  Added: `SecpolFirewall_RefusedRuleSaveKeepsDraftSelection`.
- **F92. The wizard cannot create the rule after a stale revision.** The wizard kept the revision it read when it
  opened, so every Finish after a policy change returned a stale result. After a stale result the wizard now reads
  the current snapshot, keeps it for the next Finish, and says that the policy changed. Detection: the status
  names the change and the second Finish creates the rule once. Containment: only the create path in the wizard
  changes; a failed reread leaves the wizard open with the same message. Existing E2E: none forces a stale create.
  Added: `SecpolFirewall_WizardStaleRevisionRereadsAndFinishSucceeds`, using `AdvanceFirewallRuleRevision`.
- **F93. The outbound rule wizard is titled as an inbound rule.** The wizard caption was a single string, so an
  outbound rule created from the Outbound Rules page showed "New Inbound Rule". The caption now follows the
  direction the wizard was opened with. Detection: the window title is checked on both pages. Containment: only
  the caption and its string change. Existing E2E: `SecpolFirewall_ProgramAndCustomWizardsCreateTypedLinkedFilters`
  creates an outbound rule but does not read the title. Added: `SecpolFirewall_WizardTitleFollowsRuleDirection`.
- **F94. The E2E fixture stores the "Any" program as a real value.** Replaced by F125: since F84 the engine returns `Any` for
  a rule without a program. A Port or Custom wizard rule with no
  program sends `Program` = "Any", and the fixture echoed it as configured text, so the readback looked like
  a stored program. Windows stores no value there (NULL `AppPath`). The fixture now stores an absent program
  as `NotConfigured`, so the readback shows an unset program. Detection: the Custom wizard case checks that the
  `program` entry status is `NotConfigured`. Containment: only `AddFirewallRule` in
  `E2ESecpolFixtureProvider.cs` changes. The engine still passes the literal "Any" on create
  (`FirewallPolicyProvider.CreateNativeValues`); that is outside this piece and is reported, not changed.
  Corrected: `SecpolFirewall_ProgramAndCustomWizardsCreateTypedLinkedFilters`.
- **F95. The E2E fixture refuses a second rule with an existing display name.** Windows allows two rules with
  one display name, each with its own internal name. The fixture took the native identity from the display name
  and refused the create when a rule had that name, so a valid create was reported as a validation refusal. The
  fixture now gives each created rule a generated native key and no longer checks names; the identity check on
  the request entry ID stays. Detection: `SecpolFirewall_WizardCreatesRuleWithDuplicateDisplayName` creates a
  rule named like the sample and reads two entries with that name. Containment: `ValidateChanges`,
  `HasFirewallRuleName` and the key in `AddFirewallRule` only.

- **F96. A saved change is not in force.** The NetSecurity provider writes the local Group Policy object and asks for
  no policy refresh: three elevated runs created, edited and deleted a rule and no Group Policy event followed. The app
  said "Created and verified" while Windows still used the old rules until the next periodic refresh. After an apply
  that wrote something, the engine now asks for the same refresh as the other policy families
  (`IPolicyRefresher.Refresh(GpoSide.Machine)`, the only place that names the native call is `Bwc.Gpo`). Profiles,
  rules and connection-security descriptions share one place that does this. Detection:
  `SecpolFirewallEngine_WriteRequestsOneRefresh`; the live case waits until the rule is in `ActiveStore`.
- **F97. A failed refresh is reported as a failed save.** The rule is saved and verified, only the request to use it at
  once failed. Such a result keeps `Wrote=true`, the completed write and verify steps, the fresh snapshot and
  `Validation` valid, and adds a failed step `RefreshLocalPolicy` with the Win32 code, the shape of the other families.
  `FirewallPolicyProvider.IsSavedButNotRefreshed` tells the callers this case, so that they can say "saved, not in use
  yet". An error of the write itself stays the primary error. Detection: `SecpolFirewallEngine_RefreshFailureKeepsTheSave`.
- **F98. The refresh runs without a write, more than once, or before the write is finished.** A refused, stale,
  unchanged or cancelled apply that wrote nothing must not refresh. An apply with many steps refreshes once, after the
  last step and its reread. An apply that failed or was cancelled after its first write refreshes too, because that
  part is saved. The E2E flavor compiles the refresh out together with the native writes. Detection:
  `SecpolFirewallEngine_NoWriteRequestsNoRefresh`, `SecpolFirewallEngine_PartialWriteStillRefreshesOnce`.
- **F99. Closing the CIM session loses the result.** `Dispose` rethrew the first error of closing a native object. After
  a finished write that error replaced the apply result, so a saved change looked failed and no refresh followed. Closing
  is cleanup: it now never throws. Detection: `SecpolFirewallEngine_SessionCloseErrorKeepsTheResult`.
- **F100. The own refresh makes the next edit stale.** The revision contained the effective values from `ActiveStore`
  and the errors of reading them. The refresh is asynchronous and changes them a moment after the save, so the next Apply
  on the same page was refused as "changed since it was read". The revision now holds only what the local store says:
  configured values, native identities, and read errors of the local store. A change of a configured value, a failed
  local read, and an added or removed rule still change it. Detection:
  `SecpolFirewallEngine_EffectiveValuesDoNotMakeAnEditStale`, `SecpolFirewallEngine_ConfiguredChangeMakesAnEditStale`.
- **F101. A second rule with an existing name is refused by the engine.** Windows allows it (128 names on the reference
  host belong to more than one rule), and F95 fixed only the fixture. The engine still compared display names before a
  create. The identity is the generated native name, so the check is removed. Detection:
  `SecpolFirewallEngine_SecondRuleWithTheSameNameIsCreated`.
- **F102. Windows returns the same value in another form and the reread calls it a mismatch.** Windows returns
  `10.0.0.0/8` as `10.0.0.0/255.0.0.0`, `10.1.2.3/8` as `10.0.0.0/255.0.0.0`, `10.0.0.1-10.0.0.1` as `10.0.0.1`, a port
  range `80-80` as `80`, protocol 6 as `TCP`, the order of a list as it likes, and IPv6 texts in short form. The compare
  was by text, so a correct save ended as `ReadbackMismatch`. A rule that covers one address family comes back with
  `LocalSubnet4` or `LocalSubnet6`: both are valid texts, and only the two together mean the same as `LocalSubnet`.
  Addresses are now compared by family, first and last address, ports by first and last number, protocols by number, and
  words without case. Detection: `SecpolFirewallEngine_AddressFormsOfWindowsAreVerified`,
  `SecpolFirewallValidator_SameValue`.
- **F103. The value compare becomes too loose and hides a real mismatch.** Another mask, another range end, a missing or
  extra member, IPv4 against IPv6, `LocalSubnet` against only `LocalSubnet4`, TCP against UDP, and `Any` against a list
  must stay different. A text that the parser does not know is compared as text. Detection: the unequal rows of
  `SecpolFirewallValidator_SameValue`, `SecpolFirewallEngine_WrongAddressReadbackIsAMismatch`.
- **F104. An address text that Windows refuses or reads as another address is accepted.** `IPAddress.TryParse` takes `10`
  as `0.0.0.10`, `192.168.1` as `192.168.0.1`, and `010.0.0.1` as an octal number. The wizard took `10.0.0.0/abc`.
  An IPv4 address now needs four decimal parts without leading zeros. A mask must be contiguous, a prefix must fit the
  family, a range needs two addresses of one family in rising order, and a zone (`fe80::1%5`) is refused. Accepted are
  the forms that Microsoft documents for the firewall cmdlets: single address, prefix, IPv4 mask, range, and words. The
  prefix 0 is accepted for both families and left to Windows: its firewall API takes `::/0` and refuses `0.0.0.0/0`.
  Detection: `SecpolFirewallValidator_Addresses`.
- **F105. An address word is refused or used where Windows does not allow it.** The remote address words are Any,
  LocalSubnet, DNS, DHCP, WINS, DefaultGateway, Internet, Intranet, IntranetRemoteAccess, PlayToDevice and CaptivePortal,
  all but Any also with a 4 or 6 at the end. Windows itself returns `LocalSubnet4` and `LocalSubnet6`, so refusing them
  blocked every edit of such a rule's addresses. A local address takes only Any and literal addresses (MS-FASP: the
  keywords of `LocalAddresses` MUST be 0), so a word there is refused before the write and not by a native error after
  it. `Any` stands alone. Detection: `SecpolFirewallValidator_Addresses`.
- **F106. A program path with a variable, or the program System, is refused.** 257 of 579 rules on the reference host
  start with a variable such as `%SystemRoot%`, and 137 have the program `System`. The path check looked at the raw text.
  It now looks at the expanded path and sends the text as typed, so that Windows keeps the variable. A path that is not
  absolute after expansion, a variable that does not exist, an empty text, and characters that Windows forbids
  (`/ * ? " < > |`) stay refused. Detection: `SecpolFirewallValidator_Programs`,
  `SecpolFirewallEngine_ProgramWithVariableAndServiceIsCreated`.
- **F107. A rule with a program and a service is refused.** 171 rules on the reference host have both; a service that
  runs in `svchost.exe` needs both. The check is removed. Detection:
  `SecpolFirewallEngine_ProgramWithVariableAndServiceIsCreated`.
- **F108. The port words of Windows are refused, or accepted where they cannot work.** `RPC` and `RPCEPMap` (24 and 17
  rules on the reference host), `IPHTTPSIn`, `Teredo` and `PlayToDiscovery` are local ports of inbound rules, the first
  three for TCP, the last two for UDP; `IPHTTPSOut` is a remote port of an outbound TCP rule. The word itself is checked
  per field. A draft is also checked for its protocol and direction, because all of them are known there. For an edit of
  one field Windows decides, its refusal is reported, and nothing is written. Port 0 is a documented port and is
  accepted. Detection: `SecpolFirewallValidator_Ports`, `SecpolFirewallValidator_Drafts`,
  `SecpolFirewallEngine_PortWordsAreSavedAndKept`.
- **F109. The engine, the wizard, the sheet and the fixture check the same field differently.** The wizard refused
  `10.0.0.1-10.0.0.9`, protocol 47 and the lower-case `tcp` that the engine or Windows takes, and accepted
  `10.0.0.0/abc`, which failed only at Finish. `FirewallRuleValidator` is now the one check. It names the field, the
  reason and the refused item, so that each caller can show its own message. The engine uses it for every rule change.
  Detection: `SecpolFirewallValidator_*` and `SecpolFirewallEngine_RefusedValueWritesNothing`.
- **F110. A word is sent to Windows in the case the user typed.** `tcp`, `any` or `localsubnet` now pass the check, and
  Windows is only known to take its own spelling. Words are sent in the spelling of Windows; paths, names and numbers
  are sent as typed. Detection: `SecpolFirewallEngine_WordsAreSentInTheSpellingOfWindows`.
- **F111. A protocol number above 255 is accepted, or 6 and TCP count as different protocols.** The number range is 0 to
  255. Ports are allowed for 6 and 17 like for TCP and UDP. Detection: `SecpolFirewallValidator_Protocols`.
- **F112. A name, description or service with a character that Windows forbids is refused only after the write starts.**
  Windows refuses the pipe character in all three, a name of 10,000 or more characters, the name `All`, and `/` or `\`
  in a service name. The validator refuses them first. The description of a connection-security rule has the same
  limits, because Windows stores both kinds of rules as one text with the pipe character between the fields. A stored
  value is never changed by this, because only changed fields are checked. Detection: `SecpolFirewallValidator_Texts`.
- **F113. A read that never returns blocks the page for good.** The CIM reads had no time limit and did not see the
  cancel. Each read operation now has a limit and ends on cancel. Writes have none of both: an abandoned write has an
  unknown result. A read that runs into the limit is a failed read with its native code. A cancel during a filter read
  was recorded as a failed filter, so a cancelled read could return a snapshot with wrong errors. Detection:
  `SecpolFirewallEngine_CancelledReadEndsAsCancelled`. The time limit is not tested, because no local provider hangs on
  demand.
- **F114. A stale or partly written apply returns no current state.** The wizard and the sheet can only show the truth
  after a refused or partial save when the result carries it. Every apply that opened the store returns the snapshot of
  the last read, and `Wrote` says whether something was saved. With `FirewallRuleValidator.SameValue` a page can
  compare its draft with this snapshot and send only the fields that the user changed. Detection:
  `SecpolFirewallEngine_ConfiguredChangeMakesAnEditStale`, `SecpolFirewallEngine_PartialWriteStillRefreshesOnce`.
- **F115. The test store answers in the form that was written.** The fixture of the GUI tests echoes the text of the user,
  so F101 to F107 passed all tests. The in-memory store of the engine tests answers like Windows: masks, short IPv6 texts,
  a NULL for Any, `TCP` for 6. It writes nothing outside the process, and the recording refresher calls nothing native.
- **F116. The check script tests an old build.** `check-secpol-firewall.ps1` took the Debug build when no path was given,
  which can be days older than the source. It now takes the Release build like its sibling, and the artifact records the
  SHA-256 and the write time of both files. `check-secpol-firewall-e2e-no-write.ps1` recorded only the path. It now
  records both values too, before it loads the assembly, and leaves them empty when the file does not exist.

### Pages: wizard, properties, rule list and test fixture

- **F117. A second Finish makes a second rule.** Windows allows two rules with one name, and the engine does too since F101. The
  wizard kept its Finish button active after each result that was not Complete, also when the rule was already written. As soon
  as a result says `Wrote`, or the reread shows a new rule with the name of the draft, Finish, Next and Enter can create nothing
  any more in this window. The fields are locked, Close takes the place of Cancel, and a text says what is known. The lock is set before
  anything else runs, so an exception in the page behind the wizard cannot open Finish again. Detection:
  `SecpolFirewall_WizardPartialCreateCannotRunAgain` (button, Enter and the number of operations).
- **F118. A failed attempt that did write is repeated after the reread.** A native create can fail in a way that leaves the rule
  behind (`Wrote=false`). The next Finish then meets a stale revision, and the one after it creates the second rule. After every
  refused or failed create the wizard compares the rules of the old and the new snapshot. A new rule with the name of the draft
  ends the wizard like F117.
- **F119. The rule list behind the wizard is not updated after a partial create.** The result carries the current snapshot. The
  wizard hands it to the page also when the create did not complete. When no snapshot can be read, the page reads the policy
  again after the wizard closed. Detection: the same test finds the new row while the wizard is still open.
- **F120. A saved change is called a failure, because only the policy refresh failed.** The wizard, the rule properties and the
  rule commands ask `FirewallPolicyProvider.IsSavedButNotRefreshed` first. The snapshot is taken as after a complete save, no
  edit stays open, and the text says that Windows uses the change at its next policy refresh. The wizard stays open with Close,
  because a text that goes away after a moment cannot be read. Detection: `SecpolFirewall_SavedButNotRefreshedIsNoFailure`.
- **F121. Apply after a refused save writes the old values of other fields.** The sheet compared every box with the newest
  snapshot, so a field that another administrator changed looked like an edit of this user, with the old value. The sheet keeps
  the value that filled each box. A field is an edit only when its box means something else than that value. After a refused
  save the boxes without an edit show the new values. Detection: `SecpolFirewall_RefusedSaveDoesNotRevertAnotherChange`.
- **F122. A field is sent although nobody edited it.** Windows returns subnets with a mask, lists in another order and
  descriptions with line ends that a text box changes. The compare uses `FirewallRuleValidator.SameValue`, and the description
  uses `ClassicEditText`. A list with the same members in another order is no edit. Detection:
  `SecpolFirewall_RefusedSaveDoesNotRevertAnotherChange` (one field in the operation), and
  `SecpolFirewall_SameValueInAnotherFormIsNoEdit`.
- **F123. The wizard, the sheet and the fixture check values in their own way.** All three use `FirewallRuleValidator`. The wizard
  checks the fields of a page at Next and the whole draft at Finish. The sheet checks the changed fields before Apply. The text
  names the field and the refused part, because "ValidationRefused" tells nothing. A page whose fields are locked for the
  chosen rule type is not checked for them. Detection: `SecpolFirewall_WizardTakesTheFormsOfWindows`,
  `SecpolFirewall_WizardNamesTheRefusedValue`, `SecpolFirewall_SheetNamesTheRefusedValue`. Interface types are read in any
  case, and from the texts that the box shows.
- **F124. The fixture of the GUI tests returns the text that was typed.** So the faults F101 to F107 passed every GUI test. The
  fixture now stores what Windows returns: an IPv4 subnet with a mask and without host bits, a range of one address or one port
  as one, the protocol numbers 1, 6, 17 and 58 as names, words in the spelling of Windows. The seed uses the same forms.
  Corrected tests: `SecpolFirewall_ProgramAndCustomWizardsCreateTypedLinkedFilters` typed `LocalSubnet` as a local address, which
  Windows does not take, and expected a prefix back. `SecpolFirewall_RulePropertiesShowLinkedFiltersAndEditOnlyTheSelectedField`
  expected the prefix of the old seed in the address box and in the other rule. Both have the mask of Windows now.
- **F125. The fixture stores an absent program as `NotConfigured`.** F94 did this before F84. Since F84 the engine returns the
  configured value `Any` for a rule without a program, so the program box can be edited. The fixture showed a locked box.
  It now returns `Any` too. The Custom case of the wizard test checks the value and no longer the status.
- **F126. The fixture says less than the engine after a stale save.** The engine returns the current snapshot with a stale
  result (F114). The fixture returned none for the two firewall families, so the pages were tested with another path.
- **F127. A failed save shows an internal name.** Without a Windows error code the pages showed the name of a status, an
  operation or an exception type. Each status has its own sentence. A code is shown only when it is a number of Windows; the
  internal name goes to the log. Detection: `SecpolFirewall_FailedCommandShowsASentence`.
- **F128. Escape does nothing in the delete question.** The box had the buttons OK and Cancel but the behavior of Yes and No,
  so Escape and the close box were refused. It is an OK and Cancel box now. Detection:
  `SecpolFirewall_EscapeInDeleteQuestionKeepsTheRule`.
- **F129. A rule command that throws is lost, or says that a refused change was saved.** The delete question ran outside every
  guard, so an exception there was seen by nobody. When a refused command could not read the policy again, the page said that
  the rule was changed. The question runs in the guard of the command now, and the outcome of the write decides the text. Only a
  complete save whose rules cannot be read again gets the text about the failed reread.
- **F130. The rule list does not say if a rule is on and what it does.** The list has the columns Enabled and Action, taken from
  the entries of the rule. The column Direction is gone, because the page is the direction. A field that was not read shows
  Unknown and no guess. Enable is offered only for a disabled rule and Disable only for an enabled one. A rule with an
  unknown state offers both. Detection: `SecpolFirewall_RuleListShowsStateAndOffersOneCommand`.
- **F131. Closing the window ends the process in the middle of a write.** Enable, Disable, Delete and the creation of the
  software restriction policies write without a dialog, so the main window can be closed. The view says while such a write runs,
  and the window waits for the end and closes then. A dialog that writes keeps the window disabled as before. Detection:
  `SecpolFirewall_CloseDuringARuleCommandWaitsForTheWrite` with a slow fixture.
- **F132. Nothing runs the two check scripts of the firewall.** A script that nobody runs breaks without a sign. `node
  scripts/secpol-checks.js` runs both with the builds that it made, and their results have the names that the runner reads: `outcome`,
  `comparisons`, `failures` and `assembly`. A comparison that Windows does not answer without administrator rights stays
  "Unverified" and is no failure. Both scripts only read.
- **F133. A description with a line break is refused, or it is changed on its way.** Both description boxes have several lines, and
  [MS-FASP] FW_RULE forbids only the character | and 10,000 or more characters in a description. The ways to fail:
  - The wizard, the sheet and the fixture refuse the line break. All three ask `FirewallRuleValidator`, which takes CR, LF and tab in
    a description. The fixture has no rule of its own for this text, so it cannot be stricter or looser than the engine.
  - Another control character, or a line break in the name, is taken too. Only the description takes them, and only these three.
  - The box returns CR alone, and that is saved. The wizard passes `ClassicEditText.WithCrLf`, before the check, so the length that is
    checked is the length that is saved. The sheet already keeps the stored line ends (F122).
  - Enter in the description presses Finish and creates the rule too early. The dialog leaves Enter to a box with several lines.
  - The text about a refused description still forbids line breaks. It names the character | and the length.
  Detection: the check `secpol.firewall.wizard-description-keeps-its-lines` in `SecpolFirewall_WizardTakesTheFormsOfWindows`: Enter in
  the description leaves the wizard open, and the stored text has CR LF.
- **F134. After a refused or partial save the way back to the first value is no edit.** F121 measures an edit against the value
  that filled the box. After the save the policy can hold another value, but an edited box kept its old measure. The user
  cleared "Enabled", the save stopped after that change, the user ticked the box again, and OK closed the sheet without a save:
  the box said "on" and the rule was off. Every field now takes the latest value as its measure, and only the text of the user
  stays. Ways to get this wrong:
  - The text of the user is replaced by the latest value.
  - An edit that means the same as the latest value stays an edit, so Apply stays on and sends a field that is already right. Such
    a field shows the latest value.
  - A field without an edit keeps the old value (F121).
  - A field that can no longer be edited keeps its text and says nothing. It shows the latest value and is off.
  - The text of the description loses its stored line ends (F122).
  Detection: `SecpolFirewall_FirstValueAfterARefusedSaveIsAnEdit`, `SecpolFirewall_FirstValueAfterAPartialSaveIsAnEdit`.
- **F135. The policy cannot be read after a save that can have written, and the way back is no edit.** There is no latest value
  then, so nobody knows what the policy holds. A field that was sent counts as an edit until the policy is read again, also with
  its first value. The next save is refused as stale or writes that value, and no box is trusted without a read. Detection:
  `SecpolFirewall_FirstValueAfterAnUnreadSaveIsAnEdit`.

## Rule authoring acceptance cases written before implementation

- A configured firewall rule with one each of application/service, protocol/ports,
  local/remote addresses, profiles, interface alias/type, and security fields opens
  Properties with the exact stable identity and every native linked-filter value.
- A one-field edit changes only its owned native property/filter, preserves every
  unrelated value and rule, rereads the exact result, and returns a new revision.
- A duplicate native identity, missing/duplicate linked filter, unsupported enum,
  invalid port/address, cross-family change, malformed stable ID, or stale rule/filter
  revision is refused before mutation.
- Inbound Program and Port wizard flows submit only on Finish; invalid input and Cancel
  leave the fixture byte-for-byte unchanged. Creation validates identity collisions,
  stores linked filters, and the UI reopens the exact created rule.
- Enable, Disable, and Delete act on one selected stable identity; delete does not
  remove a similarly named sibling, and readback proves exact presence/value or
  absence.
- A forced mid-operation failure preserves unrelated rule/filter bytes and returns a
  partial result unless exact rollback is independently verified.
- Connection-security details retain endpoint, profile, mode, security level,
  authentication/crypto-set references, and unresolved/unsupported values. A
  connection-security wizard cannot emit an incomplete policy when references are
  unavailable.
- Connection-security E2E covers local empty with ActiveStore denied, local empty
  with a successful ActiveStore zero count, and a uniquely matched rule whose
  configured values remain unchanged while distinct effective values appear.
- A no-fixture E2E mutation remains refused; an isolated sandbox E2E run writes only
  under its generated fixture root and records before/after plus independent fixture
  readback in a repeatable artifact.
- The firewall create path never includes read-only `Enabled` in its CIM field set,
  invokes the documented enable method after creation, checks that method's return
  code, and reports a partial outcome if enable or verification fails.
- A missing `Enable`/`Disable` return code is neither success nor failure; the apply
  rereads the target and is Complete only when the reread shows the requested enabled state.
- Editing one authentication or encryption value preserves the other security filter
  fields and every unrelated rule; an unknown native enum stays visible and cannot be
  normalized into a nearby option.

## Current implementation boundary

The provider reads Local Group Policy profile settings and firewall/connection-security
rules from the explicit `localhost` policy store. Active profile values are read
separately from `ActiveStore`; firewall-rule values remain separate from configured
rules. For Connection Security, ActiveStore rule enumeration and uniquely matched
effective fields are also read independently.

Ship builds can edit a captured firewall rule's name, description, direction, action,
enabled state, profile selection, protocol, local/remote ports, local/remote addresses,
program, service, interface aliases and interface types. The Properties page also
edits typed authentication and encryption values and the `OverrideBlockRules` Boolean
on the linked security filter. Raw local-user, remote-user and remote-machine
descriptors stay read-only because no exact descriptor editor/picker is verified.
Enable, Disable and Delete resolve the complete native identity from a fresh local
read. The Program, Port and Custom wizard paths submit one staged `FirewallRuleDraft`
on Finish. There is no Predefined wizard path. The rule list shows the enabled state and the action of
each rule, and Enable or Disable is offered to match. The page, its wizard and its Properties use
`FirewallRuleValidator` for every value (F117 to F133).

Connection-security rules are read with their inbound/outbound security levels, mode,
profiles, endpoints and authentication/crypto-set references. Their Properties dialog
shows each available typed local value. A second read queries connection-security rules
from `ActiveStore`; on the reference VM Windows returns error 5 for this read while the
`localhost` query succeeds with zero rules. The provider keeps these outcomes separate,
reports access denied rather than a zero effective count, and only attaches effective
fields when the complete native identity is unique in both enumerations. The only
connection-security edit is the Description of one existing rule (F57 to F63). The provider
refuses every other connection-security change, because rule and authentication-set authoring
lacks positive readback evidence. No direct Group Policy file writes are permitted;
policy I/O goes through the Windows `NetSecurity` provider.

The rule Properties security controls map the installed
`MSFT_NetNetworkLayerSecurityFilter` `Authentication` and `Encryption` values as
UInt16 enums (`NotRequired`/`Required`/`NoEncap`, and `NotRequired`/`Required`/`Dynamic`)
and preserve them with sparse filter updates. Unknown enum values remain unsupported
and cannot be edited. `OverrideBlockRules` is a typed Boolean. Local CDXML confirms
these parameter names and enum values; the sandbox E2E changes one enum and verifies
that the other enums, descriptors, override flag and sibling rule remain unchanged.

## Provider use

`FirewallPolicyProvider` accepts `SecurityPolicyFamily.Firewall` or
`SecurityPolicyFamily.ConnectionSecurity`. A firewall profile entry ID is obtained
with `GetProfileEntryId("Domain", "enabled")`, replacing `Domain` with `Private` or
`Public` and selecting `default-inbound-action` or `default-outbound-action` for the
action fields. Enabled uses `SecurityPolicyBooleanValue`; actions use
`SecurityPolicyEnumValue("allow")` or `SecurityPolicyEnumValue("block")`. A
`SecurityPolicyRemoveValueChange` means the local value becomes `NotConfigured`.

Edits carry the source snapshot revision:

```csharp
var family = SecurityPolicyFamily.Firewall;
var provider = new FirewallPolicyProvider(family);
var snapshot = await provider.ReadAsync(new SecurityPolicyReadRequest(family), cancellationToken);
var entryId = FirewallPolicyProvider.GetProfileEntryId("Domain", "enabled");
var changes = new SecurityPolicyChangeSet(
    family,
    SecurityPolicyTarget.LocalMachine,
    snapshot.Revision,
    ImmutableArray.Create<SecurityPolicyEntryChange>(
        new SecurityPolicySetValueChange(entryId, new SecurityPolicyBooleanValue(false))));
var result = await provider.ApplyAsync(changes, cancellationToken);
```

The provider reads configured profile properties from the `localhost` store and
effective profile properties separately from `ActiveStore`. If the latter profile read is
denied or unavailable, it preserves each configured result and marks the effective
value as `Denied` or `Unknown`. It does not read `ActiveStore` firewall rules or
present them as locally configured. For Connection Security it also records a distinct
ActiveStore rule enumeration and attaches typed effective rule fields only after a
unique match on the complete four-part native rule identity. Rule identity values are
stable native references; display name, direction and connection-security fields are
separate typed entries.

For a firewall rule, use `GetRuleFieldEntryId` with the exact native identity returned
by its `SecurityPolicyRuleReferenceValue`. The change set must use the same snapshot
revision. For example, a single action edit is:

```csharp
string actionEntry = FirewallPolicyProvider.GetRuleFieldEntryId(
    SecurityPolicyFamily.Firewall,
    nativeRuleId,
    "action");
var changes = new SecurityPolicyChangeSet(
    SecurityPolicyFamily.Firewall,
    SecurityPolicyTarget.LocalMachine,
    snapshot.Revision,
    ImmutableArray.Create<SecurityPolicyEntryChange>(
        new SecurityPolicySetValueChange(actionEntry, new SecurityPolicyEnumValue("block"))));
SecurityPolicyApplyResult result = await provider.ApplyAsync(changes, cancellationToken);
```

Delete uses `SecurityPolicyRemoveValueChange` with
`GetRuleIdentityEntryId(SecurityPolicyFamily.Firewall, nativeRuleId)`. Creation uses
`FirewallRuleCreateChange` with a canonical request GUID and a typed `FirewallRuleDraft`
containing the rule and linked filter values. `FirewallRuleValidator.CheckDraft` and `CheckField`
give the same answer as the engine before the apply, and `SameValue` compares two values like the
readback does. Ship applies use sparse CIM edits against the explicit `localhost` provider, are
followed by an independent provider reread, and then ask Windows once to refresh its policy;
stale revisions, ambiguous identities, unsupported values and mismatched readback are
reported without claiming completion. The E2E assembly compiles out all native profile
and rule mutators, and its apply surface refuses nonempty changes.

## Supervised live-save interoperability boundary

The first live-save case is deliberately blocked until the native store and a bounded
restore strategy are independently proven. Its intended operation is one description
edit on a unique, disabled inbound block rule created only in the local policy store.
The sandbox rehearsal and read-only preflight do not authorize a real write.

- **F42b. A live edit mutates an unbounded or unidentified native store.** Capture the
  complete Group Policy tree, including missing directories, file bytes, and sibling
  content before any future real write. Also capture the native rule and every linked
  filter from the explicit `localhost` store. If the NetSecurity provider's backing
  files or side effects cannot be mapped and restored exactly, stop before creating a
  rule; copying guessed files or deleting a whole firewall family is not a restore.
- **F43b. A local rule is mistaken for effective state.** The fixture and all independent
  rule/filter reads must use `localhost`; never use `ActiveStore` as a creation target,
  baseline, or cleanup mechanism. The candidate is disabled and remains disabled for
  its entire lifetime.
- **F44b. The fixture collides with an existing rule or cleanup targets the wrong rule.**
  Generate a cryptographically random native identity, verify it is absent in the full
  local enumeration before creation, and match by complete native identity afterward.
  If identity is missing, duplicated, or ambiguous, do not edit or remove anything.
- **F45b. The test creates an unsafe rule.** The only permitted future fixture shape is
  an inbound Block rule that is disabled, scoped to loopback addresses and TCP, with no
  broad program, service, interface, or remote-address scope. Any unexpected enabled
  state or wider filter is a hard failure and requires immediate bounded recovery.
- **F46. The UI changes more than Description.** The shipping UI operation must use the
  verified rule identity and change only its description. Independently reread rule
  identity, direction, action, enabled state, profiles, and all linked filter fields.
  Refuse success if any unrelated field, sibling, or filter changes.
- **F47. Readback accepts the wrong rule or incomplete filter state.** A successful
  result requires exactly one local rule with the fixture's complete identity and an
  independent native read of every linked filter. A display-name match or partial
  field comparison is insufficient.
- **F48. Restore overwrites another administrator's change.** Before restoration,
  compare the current native rule and linked filters with the exact expected post-edit
  snapshot. Restore only if they still match. If an external edit or unexpected value
  is observed, preserve it and stop for supervised recovery; never force an overwrite.
- **F49. Cleanup loses original bytes, presence, or siblings.** A future live run needs
  a durable recovery record containing original file and directory presence, exact
  bytes/digests for every bounded touched path, the native rule/filter baseline, the
  expected post-edit state, and a recovery decision before the first write. A finally
  block alone is not durable recovery. Verify restored bytes, presence, siblings, and
  native digests before reporting success.
- **F50. Failure or cancellation leaves an unrecorded partial write.** Persist the
  recovery record before native mutation and retain it after process failure. Do not
  launch the edit unless both preflight and recovery material are complete. On any
  uncertain apply or readback, stop ordinary cleanup and use compare-before-restore.
- **F51. The opt-in gate targets the wrong process or is fabricated by the test.** A
  future real run must already be elevated, observe the existing
  `%ProgramData%\BwcElevatedRunner\real-save.marker`, verify the shipping app flavor
  and executable path, and hold the serialized runner guard. The test never creates a
  marker, requests elevation, or substitutes an E2E binary.
- **F52. Sandbox evidence is treated as native restore proof.** Sandbox rehearsal may
  prove compare-before-restore logic on disposable bytes and reject divergent state; it
  cannot prove NetSecurity provider backing-store behavior. The live mutation remains
  disabled until the exact native persistence footprint and bounded restoration are
  independently established.
- **F53. A failed native baseline is reported as an empty firewall.** If the direct
  local CIM read fails, preserve unavailable rule and per-filter counts as null. Zero is
  valid only after every `localhost` rule and linked-filter query completed.
- **F54. Preflight findings are hidden in notes and the test still passes.** Elevation,
  runner guard, ship flavor metadata, fixture-environment contamination, and complete
  unchanged GPO/native snapshots are attributable MSTest failures. Marker absence is
  recorded as an observation only because this preflight is read-only and never enables
  a live write.
- **F55. Evidence disappears with temporary test data or exposes machine identifiers.**
  Write structured preflight, sandbox result, and journal proof under a run-specific
  artifacts directory outside the auto-cleaned data root. Store relative paths, stable
  result fields and digests; omit host names, native rule names, user paths, and other
  machine identifiers that are unnecessary to prove the result.
- **F56. Filter totals are serialized as an object label.** Report each linked native
  filter class and its count explicitly, sorted by class name. Never interpolate the
  dictionary object itself or substitute zero counts when the native snapshot is
  unavailable.
- **F57. Connection Security Description authoring widens to unrelated rule fields.**
  The new edit path submits only the selected existing rule's `<prefix>.description`
  string entry with the captured family, local target, and revision. Name, endpoints,
  security levels, authentication sets, profiles, filters, and sibling rules remain
  read-only.
- **F58. An uncertain native identity or Description becomes editable.** Require one
  readable `localhost` rule identity and one readable configured string Description.
  Missing, duplicate, non-native, unknown, denied, unsupported, or failed identity/value
  outcomes retain the source-aware read-only details view.
- **F59. A stale dialog overwrites a changed rule.** Apply with the original snapshot
  revision. On stale refusal, show the typed status, consume the refreshed snapshot,
  preserve the selected rule, and never submit the old Description again automatically.
- **F60. No-op, Cancel, or Undo reaches the provider.** Compare the staged string with
  the exact captured value; identical text is a no-op. Cancel and Undo discard staged
  text. These paths must create zero provider operations and preserve the selected rule,
  siblings, and independently sourced effective values.
- **F61. Partial write or mismatched readback appears successful.** Treat AccessDenied,
  validation refusal, cancellation, partial failure, and failed/mismatched configured
  reread as distinct outcomes. Report success only after the selected rule's configured
  Description exactly matches the staged text in the refreshed snapshot.
- **F62. The E2E fixture's Connection Security write escape hatch broadens.** Permit
  only a single Description set on one unique readable local fixture rule. Preserve
  existing no-write behavior for all other Connection Security fields and for denied,
  duplicate, missing, or non-native identities. Read-only detail viewing still logs no
  operation.
- **F63. A partial provider result with `Wrote=false` is treated as proof no change
  occurred.** A native call can have an indeterminate outcome even when the provider
  cannot confirm a write. Re-read the exact configured Description before enabling a
  later Apply, display the fresh value when available, and keep editing unavailable if
  the readback also fails.
- **F64. A details-only Cancel automation id is used after the Connection Security
  route becomes a property sheet.** Require the current Cancel button to be invoked,
  wait for the properties page to close, and prove the fixture hash and operation
  journal remain unchanged.
- **F65. The description caption resource key is missing or is shown as its raw key.**
  Require the normal properties flow to expose the localized visible caption and the
  same accessible Name; never accept a resource identifier as user-facing text.
- **F66. The E2E fixture's description constraint differs from the shipping provider.**
  Seed a configured description with the same string type and length bounds as a native
  rule so the fixture validates the real editor value through the normal apply path.
- **F67. A deferred TextChanged event from snapshot loading overwrites terminal stale
  feedback.** Ignore programmatic text notifications after the loaded value is recorded;
  keep stale status until the user actually edits the description.
- **F68. A failed or refused partial-result check throws while logging an empty journal.**
  Make diagnostics safe for zero operations so the E2E report records the real refusal
  and preserves its notes instead of replacing them with a lookup exception.
- **F69. JSON whitespace, property order, or default serialization fields are mistaken
  for Local GPO data loss.** Preserve raw before/after JSON as evidence, but compare the
  typed values and relevant metadata by field; fail on any semantic change, including
  effective values, siblings, IDs, constraints, statuses, and operation targets.
- **F70. Row selection is checked while the properties modal still owns focus.** Close
  the sheet, wait for the owner to resume, then verify the selected identity and enabled
  Properties command. Reopen that exact row and confirm the accepted Description.
- **F71. A description edit loses a separate connection-security rule or its typed
  fields.** Seed an unrelated sibling rule, compare every entry's kind, constraint,
  configured and effective values by typed semantics, and reopen the selected rule to
  verify the accepted description after the owner regains control.
- **F72. A configured string edit gains effective-only metadata in the E2E DTO.** Copy
  the existing configured value and change only its text for the Connection Security
  description operation. Keep availability metadata absent on the configured side;
  verify the complete before/after payload rather than relaxing the comparison.
