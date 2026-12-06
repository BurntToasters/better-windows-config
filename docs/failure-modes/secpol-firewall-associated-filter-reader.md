# Firewall associated-filter reader failure modes

Scope: read-only verification of the seven `MSFT_NetFirewallRule` association
queries used by the shipping NetSecurity provider. Written before changing the
production association-role arguments. The source rule is the association's
`GroupComponent`; the linked filter is its `PartComponent`.

## Failure cases

- **F1. Association source and result roles are reversed.** Passing `PartComponent`
  as the source role and `GroupComponent` as the result role returns zero filters for
  these rule-to-filter associations. Correctness requires one linked instance for
  every association that the native cmdlet returns.
- **F2. An empty Local GPO masks the role defect.** The current workstation has no
  `localhost` firewall rules. A zero-row local read cannot prove the association
  query works. The verifier must select a pre-existing `SystemDefaults` rule by
  read-only reflection and use the shipping method's hardcoded Local GPO path only
  for ordinary provider reads.
- **F3. One association is fixed while another remains reversed.** Test address,
  application, interface, interface type, protocol/port, security, and service
  separately against their corresponding `Get-NetFirewall*Filter` cmdlet.
- **F4. The verifier compares counts but not object identity.** A count of one can
  still refer to the wrong filter. Compare the native instance identity returned by
  the compiled association method to the independent cmdlet's linked filter identity.
- **F5. The fixture or host has no suitable pre-existing SystemDefaults rule.** Do
  not create a rule, edit policy, change the production target, or report a pass.
  Record the result as `Unverified` with the missing-rule reason; the provider's
  default empty local store is not evidence for associations.
- **F6. SystemDefaults enumeration or one cmdlet query is denied/unavailable.**
  Preserve the per-association error and report the affected comparison as
  `Unverified` or failed. Do not convert an unavailable query to an empty filter.
- **F7. The acceptance accidentally changes the shipped provider target.** Keep the
  production session and all normal rule/filter reads explicitly bound to
  `localhost`. The `SystemDefaults` store exists only in the reflection-based,
  read-only QA verifier.
- **F8. The acceptance writes while testing reads.** Do not call any create, modify,
  delete, enable, disable, profile, GPO, or policy-store mutation method. No test
  data is seeded into Windows; the only accepted inputs are existing system rules.

## Evidence and acceptance

`artifacts/oracle/secpol/reference/firewall-rule-association-dcom-20261203T171541Z.json`
records seven positive SystemDefaults observations. For each association, the
`GroupComponent` to `PartComponent` query returns one filter whose identity matches
the independent native cmdlet; the reversed roles return zero. The artifact records
zero writes.

The repeatable verifier must load the built Ship assembly, invoke its internal
association reader for one existing `SystemDefaults` rule through narrowly scoped
reflection, and compare all seven returned linked filter identities against the
cmdlets. It must preserve each per-association result and distinguish `Pass`,
`Fail`, and `Unverified`. A machine with no suitable pre-existing rule can only
produce `Unverified`; it must never create a policy rule to make the check pass.

## Native identity and key-only instance failures

The follow-up identity inventory is recorded in
`artifacts/oracle/secpol/reference/firewall-native-key-shapes-20261203T173419Z.json`.
All four inspected Windows rule stores expose exactly these four CIM key properties:
`SystemName`, `SystemCreationClassName`, `CreationClassName`, and `PolicyRuleName`.
Across SystemDefaults (394), PersistentStore (583), StaticServiceStore (177), and
ConfigurableServiceStore (3), the sampled shape has three real empty-string key
values and one populated `CreationClassName`. Read-only DCOM `GetInstance` round trips
using the exact four named keys return the original InstanceID for all 12 samples.
The localhost store is empty and cannot prove this behavior.

- **F9. An empty but present key is treated as absent.** Require the exact four
  schema key names, string CIM types and non-null string values. Preserve actual empty
  strings. Never fall back to InstanceID when one or more valid key values are empty.
- **F10. A valid native rule cannot be edited because its key values are empty.**
  Build sparse key-only instances from the same schema-aware extraction used to form
  read identities. Keep the four key flags and values exact; do not trim or replace
  empty fields.
- **F11. Malformed or wrong-class keys are accepted as rule identity.** Reject the
  wrong CIM class, missing or null keys, duplicate names, unexpected key properties,
  non-string values and a key tuple where every value is empty. These rows stay
  unsupported and cannot be dispatched.
- **F12. Literal delimiters collide in a joined key identity.** Escape percent before
  pipe within individual native key values so only the provider's fixed four
  separators remain structural. Preserve current identity strings for ordinary fully
  populated values without either literal delimiter.
- **F13. Effective connection-security matching drops native keys with empty parts.**
  Match only equal schema-exact identities that are unique in both stores; no
  InstanceID substitute may attach ActiveStore data.
- **F14. A key-only mutation targets another native rule.** Construct the outgoing
  key-only object from the schema-aware tuple and verify its read-only DCOM
  `GetInstance` round trip returns the exact source identity and InstanceID before
  changing the compiled edit path.

The repeatable Ship verifier must cover the native key round-trip for pre-existing
rules in available Windows built-in stores. It reports missing stores or source rules
as `Unverified`, not a pass, and performs no rule, profile or policy writes.
