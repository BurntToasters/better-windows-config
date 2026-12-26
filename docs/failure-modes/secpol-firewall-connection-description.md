# Connection-security rule description edit failure modes

Scope: a single typed `SecurityPolicySetValueChange` for an existing local
connection-security rule's `description` entry. No rule authoring, deletion,
authentication changes, filter updates, or ActiveStore writes are in scope.

## Failure cases

- **F1. A firewall or arbitrary entry ID reaches the connection-security writer.**
  Accept only one connection-security rule `.description` entry with a typed string
  value. Refuse mixed changes, removals, profile entries, malformed IDs, and other
  families before opening a write path.
- **F2. Empty and null descriptions are conflated.** Preserve an explicit empty
  string as a valid value; reject null and non-string values. Validate control
  characters and the provider's documented string length limit.
- **F3. A stale snapshot overwrites a concurrent edit.** Read the Local GPO
  connection-security store, compare the supplied revision, and refuse a mismatch
  before calling `ModifyInstance`.
- **F4. The local store or target is unreadable, missing, unsupported, or
  ambiguous.** Require a successful local enumeration, exactly one readable identity
  outcome and description outcome, and one native match with the exact four-key
  `MSFT_NetConSecRule` identity. Denied/unknown ActiveStore state alone does not
  block a safe local edit.
- **F5. The submitted CIM object contains sibling fields or a wrong class.** Submit
  only the four schema key properties and `Description`, on class
  `MSFT_NetConSecRule`, with exact key types/flags and the requested text. Keep the
  target fixed to `localhost`; never use ActiveStore.
- **F6. Identical text still causes a native write.** Return `NoOp` with `Wrote=false`
  when the validated local description already equals the requested value.
- **F7. Cancellation or a native failure is reported as success.** Honor cancellation
  before the write, preserve the native failure outcome, and reread after a write to
  verify the exact configured description. A failed or mismatched reread is partial
  failure, never successful completion.
- **F8. E2E can mutate the workstation.** Keep the compile-time E2E apply denial and
  test only the in-memory payload planner plus read-only local metadata/contract.
- **F9. A native modify throws after dispatch but committed.** A timeout or transport
  failure can leave the native result uncertain. Reread the local description; if the
  requested value is visible after it differed in the prewrite snapshot, report
  `PartialFailure` with `Wrote=true` and preserve the original CIM error.
- **F10. A typed rejection is mislabeled as a write or loses its error.** For
  deterministic predispatch/typed rejection such as access denied, keep the native
  status and code, report `Wrote=false`, and include a fresh snapshot when available.
- **F11. The dispatched failure readback is unavailable or shows another value.**
  Preserve both modify and reread native diagnostics, return `PartialFailure`, and
  report `Wrote=true` only if the fresh local description confirms the requested
  value. A readable unchanged/other value means `Wrote=false`; unavailable state is
  still uncertain and must not be reported as success.
- **F12. Detached outcome checks are mistaken for native proof.** Exercise success,
  definitive rejection, ambiguous requested-value readback, unchanged readback, and
  unreadable readback using only synthetic result values. Never send a fabricated
  CIM identity or payload to the Windows provider.

## The properties dialog

- **F13. A refused save throws away the text of the user.** The dialog loaded the latest rule over the draft, so the user
  had to type the description again. The latest rule is now shown in the details, the typed text stays in its box and
  stays unsaved, and the status says so. When the typed text is the same as the latest one, nothing is left to save.
  When the rule or its description can no longer be edited, the dialog shows the latest state and is read-only. A text
  that is typed while a save runs stays in the box and stays unsaved as well. Test:
  `SecpolConnectionSecurity_RefusedDescriptionKeepsTheDraft`. The older case
  `SecpolConnectionSecurity_DescriptionStaleDeniedAndPartialOutcomesStayVisible` still holds: nothing is written.
- **F14. A line break makes an unchanged description look edited.** The box returns CR where the rule holds CR LF. After
  one key press the dialog never became clean again, also not after Undo, and Apply wrote the other line end. The dialog
  now uses the shared text helper. Undo and typing the old text make it clean, and an edit keeps the line ends that were
  not touched. Test: `SecpolConnectionSecurity_DescriptionKeepsItsLineBreaks`.
- **F15. A saved change is reported as uncertain.** When only the policy refresh fails after a verified save, the provider
  returns a partial failure. The dialog must treat it as saved and say that Windows uses the change at its next policy
  refresh. An uncertain save stays uncertain.
- **F16. Internal names and fixed English words.** A failed save showed the name of a status or an operation, and field
  names and values were words in the code. Each failure now has a sentence with the Windows error number when there is
  one. The words come from the string resources, and a field that could not be read completely says so.

## Evidence and acceptance

`artifacts/oracle/secpol/reference/connection-security-description-contract-20261203T174520Z.json`
records the installed `NetIPsecRule.cmdletDefinition.cdxml` contract: native class
`MSFT_NetConSecRule`, four identity keys, string `Description`, and
`cim:ModifyInstance`. The repeatable read-only verifier checks that the compiled
payload has exactly those four keys plus `Description`, preserves empty key values,
distinguishes empty from null descriptions, refuses malformed key/class inputs, and
does not include `InstanceID` or sibling fields. It makes no policy writes.
