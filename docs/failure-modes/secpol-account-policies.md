# Account Policy provider: failure cases and reader check

This design gate applies to the first `Bwc.SecurityPolicy.AccountPolicies` provider slice.
The only captured source used for captions is
[`20261203T062220Z-c7919c71.json`](../../artifacts/oracle/secpol/inventory/20261203T062220Z-c7919c71.json).
That capture records the Password Policy and Account Lockout Policy rows, but its result is
partial and row-content freshness is unverified. It does not capture property pages, value
types, constraints, configured source, or writes. Captions stay mapped from that capture. The
provider reads effective values only from the APIs below and configured overrides from the
approved template store described later in this document.

## Failure cases to preserve

- An effective `PasswordComplexity` or `ClearTextPassword` value is inferred from a
  missing template row, a configured override, or a default. Read only
  `DOMAIN_PASSWORD_INFORMATION.PasswordProperties` from the local account SAM and map
  `0x00000001` to password complexity and `0x00000010` to reversible encryption. Do not
  treat `0x00000008` or any unrecognized bit as either value. Other unsupported settings
  remain unknown.
- `lockout.allow-administrator-lockout` is inferred from a zero `PasswordProperties` bit on an
  OS that predates the policy. Microsoft added `DOMAIN_LOCKOUT_ADMINS` (`0x00000008`) in the
  October 11, 2022 cumulative updates, so read that bit only when a read-only local build/UBR
  check establishes that the corresponding update baseline is present. On a known older build,
  retain the configured override but report the effective value as unknown/unsupported; on an
  unrecognized build or unreadable build metadata, report unknown. Do not query the SAM just for
  this setting unless the capability check is positive, and never turn an unsupported zero bit
  into `false`. This check is independent of the existing level 3 `NetUserModalsGet` values and
  their errors. Include capability classification and any SAM flags/error in the lockout
  revision, but do not add Windows version data to the password-family revision unless it was
  actually used there.
- The SAM query reads another machine or a domain controller. Retain the family and
  `LocalMachine` request checks, refuse domain controllers before dispatch, pass a null
  system name for local NetAPI/SAM calls, and obtain the account-domain SID from local
  `NetUserModalsGet(level 2)`. Never discover or contact a remote domain controller.
- A SAM call requests broader access than needed. Use only
  `SAM_SERVER_CONNECT | SAM_SERVER_LOOKUP_DOMAIN` for `SamConnect` and
  `DOMAIN_READ_PASSWORD_PARAMETERS` for `SamOpenDomain`; apply System32-only DLL search.
- The account-domain SID pointer outlives its NetAPI allocation or the SAM handles leak.
  Keep the level-2 NetAPI buffer alive through `SamOpenDomain`, then release every
  non-null query buffer, domain/server handle, and NetAPI buffer on success and failure.
  Report a cleanup failure rather than claiming a complete read.
- `DOMAIN_PASSWORD_INFORMATION` is decoded with an incorrect native layout. Verify the
  24-byte structure with `MinPasswordLength` at 0, `PasswordHistoryLength` at 2,
  `PasswordProperties` at 4, `MaxPasswordAge` at 8, and `MinPasswordAge` at 16 before
  reading the two supported flags.
- A SAM failure hides the existing seven numeric effective readings, or a numeric
  `NetUserModalsGet` failure hides successful SAM flags. Read these sources independently;
  keep their typed per-source errors and preserve whichever source succeeded. Report an
  exact access-denied SAM status as denied and retain its original NTSTATUS in the error.
- A provider revision ignores a successful SAM flag change or a change in either source's
  failure status. Include the raw `PasswordProperties` word or the stable SAM operation,
  error kind, and original status in the password-family revision, independently of the
  existing NetUserModals fields and error.
- A read path adds a SAM setter or uses the write-capable domain right. Import only the
  local query/close/free APIs for this read; never call `SamSetInformationDomain` or alter
  password policy during observation.
- The SAM API returns `STATUS_ACCESS_DENIED`, but the provider returns an empty or default
  Boolean. Keep the original NTSTATUS in an entry-specific error and mark only the affected
  effective value denied. Other failures stay unknown with their original operation and
  status.
- A request names a different family or non-local target. Reject it before native dispatch;
  never let a family provider read a different family or a remote machine.
- The local machine is a domain controller. `NetUserModalsGet` may read Active Directory on a
  domain controller, so refuse this provider slice there rather than call it and claim local SAM
  state. Do not discover or query a remote domain controller.
- The process is not on Windows, or the required NetAPI entry point is unavailable. Return a
  provider error; never synthesize empty/default policy values.
- `NetUserModalsGet` returns a failure code or a null buffer. Preserve the original code and
  operation; do not convert the failure to a zero or a successful empty snapshot.
- The returned memory layout or level is wrong. Marshal only the documented DWORD fields for
  `USER_MODALS_INFO_0` and `USER_MODALS_INFO_3`; a layout/decoding failure must fail the read.
- A NetAPI buffer is allocated but not freed, or buffer release fails. Free every non-null
  buffer in a `finally` path and surface a release failure rather than claiming a clean read.
- A cancellation is already requested before dispatch or arrives between safe calls. Do not
  start a cancelled read; propagate `OperationCanceledException`. A synchronous native call
  cannot be interrupted after dispatch and must not be described as cancelled before completion.
- `TIMEQ_FOREVER` is rendered as a large finite duration. Represent the native sentinel with an
  explicit indefinite-duration value; never convert it to an arbitrary number of seconds.
- A zero or missing value is mistaken for an absent configured setting. Keep SAM effective
  readings separate from configured presence. The template store's explicit `OverridePresent`
  field determines whether a local authoring override exists.
- A setting outside levels 0 and 3 is guessed from a neighboring API, display caption, or
  default. Keep the effective value unknown unless an independent source proves it.
- An unknown validation bound is treated as unconstrained. Use an explicit unknown-constraint
  model value; do not permit an edit based on the absence of captured bounds.
- A revision omits configured or effective inputs used to validate edits. Include the exact
  template store revision and the raw SAM fields in the family revision, as two separate parts, so
  that the page can see both kinds of change; keep Password and Lockout revisions separate. Only the
  template part decides if an edit is stale (AC21).
- An account-policy edit reaches `NetUserModalsSet` or bypasses the scoped template store. Route
  writes only through `SecurityTemplateStore`; never call `NetUserModalsSet` or edit files directly.
- A read failure, output-parser change, localized `net accounts` label, missing field, or
  provider mismatch is treated as a passing check. The independent reader check fails explicitly
  on every missing or incomparable field and retains both raw outputs in its artifact.
- A check overwrites earlier evidence or emits sensitive data. Write a unique UTC/GUID artifact
  per run; include no credentials or security-sensitive machine data beyond the policy values
  needed for comparison.

The additional effective password flags use the local account-domain query proven in the
read-only reference artifact
[`local-password-flags-20261204T070117Z.json`](../../artifacts/e2e/secpol-overnight/local-password-flags-20261204T070117Z.json).
The flag mapping follows Microsoft's [MS-GPSB Password Policies](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-gpsb/b1306ea4-6860-4da6-811e-1fe1d1815832)
and [`DOMAIN_PASSWORD_INFORMATION`](https://learn.microsoft.com/en-us/windows/win32/api/ntsecapi/ns-ntsecapi-domain_password_information):
`PasswordComplexity` is bit `0x1`, and `ClearTextPassword` is bit `0x10`.

The local administrator-lockout observation is recorded in
[`c1e9b304-admin-lockout-observation-20261204T085641Z.json`](../../artifacts/e2e/secpol-overnight/c1e9b304-admin-lockout-observation-20261204T085641Z.json): the ordinary-token local SAM read returned `PasswordProperties=8`, matching a separate supervised `secedit` export with `AllowAdministratorLockout=1`. Microsoft documents that the setting and `DOMAIN_LOCKOUT_ADMINS` mask `0x8` require an October 11, 2022 or later cumulative update in [KB5020282](https://support.microsoft.com/en-us/servicing/os/windows/2022/10/kb5020282-account-lockout-available-for-built-in-local-administrators). The reader will establish support from local build and UBR metadata only for baselines documented by Microsoft: Windows 11 build 22000 UBR 1098, build 22621 UBR 674 and later Windows 11 builds; Windows 10 builds 19042 through 19045 at UBR 2130 or later; and Windows Server 2022 build 20348 UBR 1129 or later. Those thresholds correspond to [KB5018418](https://support.microsoft.com/en-us/servicing/os/windows-11/2022/10/october-11-2022-kb5018418-os-build-22000-1098), [KB5018427](https://support.microsoft.com/en-us/servicing/os/windows-11/2022/10/october-11-2022-kb5018427-os-build-22621-674), [KB5018410](https://support.microsoft.com/en-us/servicing/os/windows-10/2022/10/october-11-2022-kb5018410-os-builds-19042-2130-19043-2130-and-19044-2130-expired), and [KB5018421](https://support.microsoft.com/en-us/servicing/os/windows-server/2022/10/october-11-2022-kb5018421-os-build-20348-1129). A known listed build below its threshold, or any legacy/unlisted release whose servicing baseline is not implemented, must not report a false effective value. Unlisted builds and unavailable version metadata remain unknown; the SAM flags query for this row runs only after a positive capability result. These checks do not expand the reader beyond local SAM, and the existing domain-controller refusal remains in force.

## Independent reader check designed before implementation

`scripts/e2e/check-secpol-account-policy-reader.ps1` will be a read-only local Windows check.
It will invoke the normal `net accounts` command independently, read both family snapshots
through the compiled `AccountPolicyProvider`, and compare fields supported by the API:

| Family | Provider entry | `net accounts` field | Conversion |
| --- | --- | --- | --- |
| Password | `password.minimum-length` | Minimum password length | integer |
| Password | `password.maximum-age` | Maximum password age (days) | seconds to exact days, or `Never` to indefinite |
| Password | `password.minimum-age` | Minimum password age (days) | seconds to exact days |
| Password | `password.enforce-history` | Length of password history maintained | `None` to zero, otherwise integer |
| Lockout | `lockout.threshold` | Lockout threshold | integer |
| Lockout | `lockout.duration` | Lockout duration (minutes) | seconds to exact minutes |
| Lockout | `lockout.reset-counter-after` | Lockout observation window (minutes) | seconds to exact minutes |

The check will read configured overrides independently through `SecurityTemplateStore`, compare
their presence and typed values with the provider's configured fields, and assert that the provider
never falls back from effective to configured state. It will fail if `net accounts` exits
unsuccessfully, if the current localized output cannot be parsed, if a required provider entry is
missing or has the wrong typed value, or if the effective values differ.
The artifact will contain the command, raw command output, machine architecture, capture time,
typed provider values/outcomes, each comparison and its result, and a unique output path under
`artifacts/e2e/secpol-account-policy-reader/`. This check performs no writes and uses no new
accounts. On non-English output it records a parser failure instead of silently skipping the
comparisons.

The native field meanings and memory contract are based on Microsoft's
[`NetUserModalsGet`](https://learn.microsoft.com/en-us/windows/win32/api/lmaccess/nf-lmaccess-netusermodalsget),
[`USER_MODALS_INFO_0`](https://learn.microsoft.com/en-us/windows/win32/api/lmaccess/ns-lmaccess-user_modals_info_0),
and [`USER_MODALS_INFO_3`](https://learn.microsoft.com/en-us/windows/win32/api/lmaccess/ns-lmaccess-user_modals_info_3)
documentation. `servername = NULL` selects the local computer; the API's documented domain
controller behavior is why the provider refuses domain controllers in this slice.

## Template override reads and edits: failure cases

This design gate supersedes the original read-only-write refusal only after the provider uses
the approved `Bwc.Gpo.SecurityTemplates.SecurityTemplateStore`. It does not authorize a live
save, UAC flow, `gpupdate`, or local policy refresh during this work.

- A zero, false value, or missing template is mistaken for a configured override. A missing
  `GptTmpl.inf` and an absent key both mean no local template override; preserve `TemplateExists`
  and per-key `OverridePresent` separately. An explicit zero or false is still present.
- A local template override is mistaken for the effective SAM or local security database value.
  `SecurityTemplateStore` reports authoring overrides only. Keep configured and effective fields
  separate; never substitute the SAM result for an absent local override or the override for an
  effective result. `NotConfigured` does not mean that the effective setting is false or zero.
- A template read failure or unsupported key is represented as absence. Keep per-key
  `Failed`/`Unsupported` results, preserve the store error, and do not apply a change set when a
  setting needed for validation cannot be read.
- An override is edited through direct INF or GPO file access. All account edits must use the
  approved `SecurityTemplateStore` key factories and its expected revision, scoped lock, writer,
  refresh result, and reread. The provider must not edit files or call `NetUserModalsSet`.
- A shipping constructor accepts a caller-controlled root or store. Ship construction uses the
  fixed `SystemGpoStorePolicy`; only the E2E build exposes a constructor that requires an explicit
  validated `SandboxGpoStorePolicy`. The E2E default constructor still denies writes.
- One invalid field is discovered after another field was saved. Validate every explicit edit,
  all relevant ranges and cross-field conditions before the first call to `SecurityTemplateStore.Apply`.
  Refuse the entire set if any value is invalid or a required configured/effective baseline is
  unknown.
- Native units are mixed with UI units. Represent all observed and edited durations as exact
  `TimeSpan` values. Template ages are encoded in days and lockout values in minutes;
  `NetUserModalsGet` reports seconds. Convert at the mapping boundary, preserve sub-day and
  sub-minute observations, and reject edits that are not an exact number of the template's native
  unit.
- A bounded duration constraint is treated as proof that indefinite is unsupported. For
  `password.maximum-age` and `lockout.duration`, the template value `-1` (the only valid "never")
  is the indefinite value even though the finite constraint has a maximum. The editor must keep
  the indefinite choice available and allow switching between `-1` and finite values. Zero
  remains a finite duration for every other account setting, including `password.minimum-age`
  and `lockout.reset-counter-after`.
- A "never" value is written as `0`, which is not a valid security-template value for these keys,
  or an existing `0` from 0.4.0 is rejected as malformed. On `password.maximum-age` and
  `lockout.duration` only, read both `-1` and an existing `0` as indefinite so files written by
  0.4.0 stay editable. A save that sets "never" writes `-1`, never `0`. The post-save readback
  must show the indefinite value; a file that still holds `0` after a "never" save is a failed write.
- A malformed template duration is converted without a guarded native-unit bound. Large days such
  as `uint.MaxValue` for `MaximumPasswordAge` must fail only that entry as unreadable, with its
  typed decode error, while readable sibling entries remain intact. Never map any other template
  value, such as `-2`, to indefinite.
- An infinite age or administrator-held lockout is coerced to zero or a huge finite duration.
  Write `-1` for an indefinite maximum password age or lockout duration, and never write `0` or a
  huge finite duration. Preserve configured override presence independently. Render the meaning
  using the entry ID (`Forever` for password age, administrator unlock for lockout duration).
- Maximum password length is validated without the related relax-limits state. Accept values
  through 14 unless the local template has an explicit enabled relax-limits override; only then
  permit values through 128. If the override is absent, failed, or being removed, do not infer its
  effective state from a Windows default.
- A registry-backed row is assigned a guessed store key. The VM registration in
  `%SystemRoot%\inf\sceregvl.inf` confirms DWORD entries at
  `MACHINE\System\CurrentControlSet\Control\SAM\MinimumPasswordLengthAudit` and
  `MACHINE\System\CurrentControlSet\Control\SAM\RelaxMinimumPasswordLengthLimits`. The
  provider may expose configured overrides only after the store catalog allowlists these exact
  names. Their effective value remains `Unknown` until a separate effective source is proven.
- Minimum and maximum password ages, or the three lockout values, become inconsistent. Validate
  finite maximum age against minimum age; validate lockout duration against reset-counter time
  when threshold is positive. Do not use a missing local override as zero; use only an explicitly
  read effective baseline for validation, and refuse if that baseline is unavailable.
- A stale UI draft replaces a concurrent local template update. Compare the template part of the
  provider revision before validation and pass the exact template-store revision into `Apply`; the
  store's under-lock stale check remains authoritative. Return the refreshed snapshot with a stale
  result.
- A cancellation is reported as no change after the store has written. Honor cancellation before
  the first store write and at the store's documented safe boundary. If it arrives after the
  store accepted a write, return its actual applied/partial result; never claim rollback.
- Refresh or readback fails after a template save. Return a partial result with the store's write
  facts and error, reread where possible, and do not claim that the local setting became effective.
- A multi-setting edit is treated as atomic because it is one user action. Preserve the store's
  actual applied/partial status and list of operations; do not imply rollback or atomicity beyond
  the store contract.
- A real local save or Group Policy refresh is run as part of verification. Do not run a live
  save, UAC flow, `gpupdate`, local policy refresh, or real-machine restoration in this batch.
  Production apply code is wired to the approved store, but its behavior is not declared
  live-verified until a separately authorized real-save run exists.

## Updated reader check design

The read-only reader script (`scripts/e2e/check-secpol-account-policy-reader.ps1`) compares supported local-SAM
effective values with `net accounts` at all times, and with a captured
[local security database export](../../artifacts/oracle/secpol/reference/20261203T074657Z-secedit/reference.json)
only when `-ReferencePath` names one. The gate runs it through `scripts/secpol-checks.js`.
Only fields directly supported by the native API are asserted; the other System Access values
remain `Unknown` as effective observations. It fails if `net accounts` exits unsuccessfully,
the localized output cannot be parsed, a field of the given export is missing, an entry has the wrong type,
or either comparison differs. It never uses the local export as a configured override or
compares it to `SecurityTemplateStore`. The artifact records both source values, typed outcomes,
each comparison, and a unique path under `artifacts/e2e/secpol-account-policy-reader/`. This
check performs no writes, refresh, or privilege elevation and creates no accounts.

## Sandbox authoring check designed before implementation

`scripts/e2e/check-secpol-account-policy-template.ps1` requires the `BwcFlavor=E2E` assembly
and uses an E2E-only provider constructor requiring an explicit `SandboxGpoStorePolicy`. It
creates a unique run root under `artifacts/e2e/secpol-account-policy-template/`, verifies the
canonical sandbox and GPO paths remain below that root, and accepts no caller-selected live
path. It seeds the ten captured `System Access` settings and the two registered account DWORDs
through the same provider, tests valid saves and range/cross-field validation refusals, edits one
entry while comparing every untouched catalog entry, tests stale-revision refusal, then removes
only the overrides it created and proves their absence by rereading. It records snapshots,
revisions, operation results, relevant GPO
file hashes and the sandbox refresh journal in a unique JSON artifact. A failure keeps the run
root and evidence; cleanup never targets paths outside that root. The check uses no live
`SystemGpoStorePolicy`, real-save marker, UAC, `gpupdate`, or local policy refresh.

The first ten authoring mappings are the keys observed in the captured `System Access`
section: `MinimumPasswordAge`, `MaximumPasswordAge`, `MinimumPasswordLength`,
`PasswordComplexity`, `PasswordHistorySize`, `LockoutBadCount`, `ResetLockoutCount`,
`LockoutDuration`, `AllowAdministratorLockout`, and `ClearTextPassword`. The other two Password
Policy rows use the exact registered DWORDs above. They expose configured overrides through
`SecurityTemplateStore`; effective values stay unknown because the registry registration does
not establish an effective read path.

Bounds and relationships follow Windows security-policy references, while never-expiring
password age is represented explicitly. The audit threshold is constrained to 1–128. The relax
setting is a boolean DWORD. Minimum lengths above 14 require the relax override to be explicitly
enabled in the local template or in the submitted set; with no such configured value, only 0–14
is allowed. Microsoft documents the audit range and conditional 0–128 length range in
[`Minimum Password Length auditing and enforcement on certain versions of Windows`](https://support.microsoft.com/en-us/servicing/os/windows/2020/08/minimum-password-length-auditing-and-enforcement-on-certain-versions-of-windows).
Other sources are Microsoft's
[`Password Policies` protocol specification](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-gpsb/0b40db09-d95d-40a6-8467-32aedec8140c),
[`Account Lockout Policies` protocol specification](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-gpsb/2cd39c97-97cd-4859-a7b4-1229dad5f53d),
and the Windows pages for [maximum password age](https://learn.microsoft.com/en-us/windows/security/threat-protection/security-policy-settings/maximum-password-age),
[minimum password age](https://learn.microsoft.com/en-us/windows/security/threat-protection/security-policy-settings/minimum-password-age),
[password history](https://learn.microsoft.com/en-us/windows/security/threat-protection/security-policy-settings/enforce-password-history),
[lockout threshold](https://learn.microsoft.com/en-us/windows/security/threat-protection/security-policy-settings/account-lockout-threshold),
[lockout duration](https://learn.microsoft.com/en-us/windows/security/threat-protection/security-policy-settings/account-lockout-duration), and
[reset counter after](https://learn.microsoft.com/en-us/windows/security/threat-protection/security-policy-settings/reset-account-lockout-counter-after).

## Apply failure reporting

- **AC14. A sharing violation with no completed write is shown as refreshed state.** If the GPO store reports `PartialFailure` with `Wrote=false`, do not put the pre-apply snapshot in `RefreshedSnapshots`. Keep the sheet draft dirty and retryable, preserve the native error (including Win32 32), and tell the user that no write was reported and the displayed values were not refreshed. After releasing the external file lock, retry and verify a genuinely reread value.
- **AC15. Account post-apply readback throws or is cancelled.** Return only snapshots actually read after the store operation. A readback exception adds its typed error and leaves `RefreshedSnapshots` empty; it must not disguise the old input snapshot as current. Preserve `Wrote` and the partial status without claiming rollback.

- **AC16. A supported first-definition account setting appears read-only.** For the five
  captured mappings `password.complexity`, `password.reversible-encryption`,
  `password.relax-minimum-length-limits`, `password.minimum-length-audit`, and
  `lockout.allow-administrator-lockout`, permit a first local value only after a successful
  provider read with configured `NotConfigured`, effective `Unknown`, and an exact compatible
  constraint. Do not enable denied, failed, unsupported, not-applicable, malformed, or unrelated
  entries.
- **AC17. An absent Boolean silently becomes false.** A missing supported Boolean must begin
  with no selected choice and disabled Apply. Require an explicit True or False selection before
  Apply or OK can write. Preserve the separate configured and effective displays.
- **AC18. A blank or out-of-range minimum-length audit value is guessed.** Keep its initial
  integer field blank; reject blank and numbers outside 1–128 without writing. Persist only an
  explicitly selected in-range number through the existing provider mapping.
- **AC19. An explicit false value is confused with an absent setting.** Verify persisted zero
  and one values as configured overrides, retain sibling keys, and remove an override only after
  the user's explicit remove action. On removal, configured state returns to `NotConfigured`
  while effective remains `Unknown`. In the same open sheet, the configured Boolean checkbox must
  transition to an unselected first-value choice; applying False after removal must persist an
  explicit zero, never inherit an unchecked state from the prior editor.
- **AC20. Async Apply restores the previous editor's enabled state.** Keep all page controls
  disabled until the provider operation and readback complete. After thaw, recalculate editor and
  remove-override availability from the refreshed outcome: an absent Boolean has a visible,
  enabled, unselected choice and a visible disabled Remove checkbox. A no-write failure retains
  its draft and error while re-enabling only the controls appropriate to the unchanged outcome.
- **AC21. A policy refresh refuses the next edit.** The revision held a hash of the effective values too.
  Windows applies a saved policy some time after the save, so the effective value and the revision changed
  while the user worked on the next row, and that edit was refused as "changed since it was read" and thrown
  away. An edit is stale only when the local template changed, because the template is the write target. The
  revision still changes with the effective values, so the page can see the change. A missing or empty local
  part of the expected revision is stale. The cross-field rules still read the effective values again before a
  save. The same rule holds for basic audit, user rights, advanced audit, Global Object Access and Software
  Restriction (AppLocker has it as AL12a). Tests: `SecpolProvider_EffectiveChangeKeepsNextLocalEdit` and
  `SecpolProvider_LocalChangeRefusesStaleEdit`, both for every family. There is one exception: a list, an
  audit list, a permission list or a set of options that is not defined locally is edited from the value in force.
  The rest of that value is saved with the edit, so a change of it refuses the save (F36 in
  `secpol-user-rights-provider.md`, F23 in `secpol-advanced-audit-provider.md` and F104 in
  `secpol-security-options.md`). A number, a choice or a yes or no is saved as the user sees it, and no part of
  the old value is carried along. Password, lockout, audit, firewall profile, AppLocker and Software
  Restriction settings are of that kind, so they are not compared.
- **AC22. A refused value does not say which setting conflicts.** The provider returned only a general code. It
  now also returns which rule refused the value and the id of the other setting, so the sheet can name both. The
  code and the entry id stay as they were. Ways to get this wrong: the related id is the same as the refused
  one, a rule without a second setting carries an id, or a plain range error carries a rule. Test:
  `SecpolProvider_CrossFieldRefusalNamesBothSettings`.
- **AC23. A length of time has no unit.** Password ages are whole days and lockout times are whole minutes, but
  the constraint gave only a range, so the sheet asked for seconds. The constraint now names the unit. A row
  without a known unit has none, and the sheet must not guess one. Test:
  `SecpolProvider_DurationRowsNameTheirUnit`.
- **AC24. A broken line in the template is shown as "Unknown" with status "Read".** A value that is not a number,
  or a key that is there twice, gave no reason. The row now fails with the code `UnsupportedTemplateValue` and
  keeps the error of the template store inside, the other rows stay readable, and an edit of the broken row is
  refused as before. Test: `SecpolProvider_BrokenTemplateLineIsAFailedRow`.

### What the sheet does with a draft

- **AC25. "Remove override" is written back by OK.** WinUI raises `TextChanged` after the code that sets the text has
  finished, so the "controls are being filled" flag was already false. The number of the refreshed page counted as an
  edit of the user, the page stayed dirty after "Remove override" and Apply, and OK saved the effective value as a new
  override. A text box now counts as edited only when its text differs from the text that the sheet put there
  (`ClassicEditText`). This holds for the number and the length of time, and for the text boxes of Security Options.
  Test: `SecpolProperties_RemovedOverrideStaysRemovedOnOk`.
- **AC26. Ages and times must be typed in seconds.** 42 days was 3628800. The sheet asks for the unit that the constraint
  names, days or minutes, and shows values, limits and refusals in it. A value that is not a whole number of the unit is
  shown in seconds, never rounded. A row without a known unit keeps seconds. Tests: the days and minutes that the
  account tests type, and `SecpolAccount_RefusedValueNamesTheOtherSetting` for the limits.
- **AC27. A refused value says "ConstraintViolation".** The sheet turns the rule of the provider (AC22) into a sentence
  that names both settings. When the rule could not be checked, it says that one of the two values is not known. Test:
  `SecpolAccount_RefusedValueNamesTheOtherSetting`.
- **AC28. A failed read of the effective value locks a row whose local policy was read.** The row status is then Denied or
  Failed. The sheet now decides by the local policy alone in every family that has two sources. Windows only says what is
  in force; it does not decide what may be edited. A row whose limits are not known stays read-only.

### Texts for a save that did not complete

One helper, `SecpolSaveText`, holds the sentence for each way a save can end. All sheets of Local Security Policy use it,
so that a new status cannot show up as the name of an enum value.

- **SV1. The status shows the name of a state, an operation or an exception type.** For example "ValidationRefused" or
  "ApplyPrivilegeRightOverrides". Each status has a sentence. Only a real Windows error number is added in parentheses. A
  code of our own provider goes to the log, because it means nothing to a user. Tests:
  `SecpolUserRights_NoWriteAccessDeniedKeepsDraftAndApplyRetry`, `SecpolSecurityOptions_SaveAccessDeniedShowsTypedErrorAndNoWrite`
  and the readback tests, which now check that the code of the fixture is not shown.
- **SV2. A save that was rolled back is reported as written.** The template was saved, `gpt.ini` could not be, and the old
  template came back. The result says "wrote", so the sheet looked for the new value, did not find it and locked the row.
  The sheet now looks at `RolledBack` first: it says that the old values were restored, keeps the draft and leaves Apply
  enabled. Test: `SecpolAccount_RolledBackSaveKeepsDraftAndSaysSo` and `SecpolSecurityOptions_RolledBackSaveKeepsDraft`.
- **SV3. A refused save clears the draft.** Only a stale policy or a save that really wrote replaces what the user typed.
  Test: the tests of SV2 and of AC27 save the kept draft after the cause is gone.
- **SV4. A Windows error number gets lost with the text.** Access denied and a sharing violation keep their number. Test:
  `SecpolAccount_SharingViolationKeepsDraftAndRetryable`.

### First-definition UI acceptance

The normal Account Policies page E2E uses the fixed, run-rooted sandbox provider and a real
UTF-16 `GptTmpl.inf`. It opens each of the five eligible rows with no local override, verifies
`No local GPO override`, `Unknown` effective state, an unselected Boolean choice or blank integer
input, and disabled Apply. Cancel preserves exact bytes. It then explicitly writes both Boolean
values (including false/zero), removes one override and writes false again without closing that
sheet, applies the account lockout Boolean, rejects blank and 129 for the
1–128 audit field, and applies a valid value. An independent `SecurityTemplateStore` reopen checks
typed values, exact `GptTmpl.inf` assignments and unchanged sibling settings. It removes one saved
override, verifies the exact key is absent and configured/effective states remain distinct, and
checks the UI retains its existing dirty, selection, Cancel and readback behavior. For both a fresh
missing row and the same-sheet post-removal state, it checks choice visibility and enabled state,
Remove visibility and disabled state, and stepwise navigation to Account Lockout Policy.

### Focused acceptance

The E2E case launches the ordinary Secpol Account Policies page with an explicitly rooted sandbox provider. It holds a read-shared, no-write/delete file handle on the seeded `GptTmpl.inf`, stages a changed minimum password length and applies. The case checks partial failure, `Wrote=false`, Win32 32, unchanged exact bytes, a retained editable draft, and status text that does not claim refreshed values. It releases the handle, retries in the same sheet, and verifies a genuinely reread value in the UI and persisted template. A separate provider-flow check injects post-save cancellation on the sandbox refresher and requires `Wrote=true`, partial failure, the cancellation error, and no `RefreshedSnapshots`.
