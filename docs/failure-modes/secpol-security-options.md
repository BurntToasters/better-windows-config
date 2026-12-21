# Security Options failure modes

Scope: the 106 Local Policies > Security Options rows in BWC 0.4.0. The captured
classic row inventory and its order are in `docs/parity/oracle/secpol/security-options.json`.
Security Options use the closed `Bwc.Gpo.SecurityTemplates` catalog and the existing
local Machine GPO store. This inventory is written before the provider, editor, or
E2E implementation; it defines the behaviors that the isolated checks must reject.

## Inventory, identity, and source failures

- **F1. A row is omitted, duplicated, reordered, or placed in the wrong subsection.**
  Show the 100 Registry Values rows followed by the 6 System Access rows in the
  captured classic order; use the native key as the stable entry identity.
- **F2. A caption is treated as a key or a localized label changes identity.** Keep
  stable native setting keys separate from classic captions and localized resource
  keys. Unknown IDs are unavailable, never redirected to a similar caption.
- **F3. SecEdit metadata is mistaken for actual Windows storage type.** Treat the
  registration's `ValueType`/`DisplayType` as editor/display metadata only. Use the
  independently established Registry Values or System Access storage type when
  reading or authoring the Local GPO template. In particular, do not store either
  domain-controller SDDL allowlist as a DWORD because its registered metadata says 4.
- **F4. Effective state is copied from configured local GPO state.** Read each
  documented effective source independently. Keep unavailable sources unavailable;
  do not infer an effective value from an override, the security database export,
  or a different native API.
- **F5. The builtin account probe uses a localized account name or wrong RID.**
  Identify the builtin Administrator and Guest by their invariant RIDs and keep the
  account-enabled state distinct from account renames and local GPO values.
- **F6. SAM and SMB logoff observations are conflated.** Preserve the SAM
  `TIMEQ_FOREVER` result and the separately queried SMB `EnableForcedLogoff` result;
  never derive one setting from the other or from `ForceLogoffWhenHourExpire`.
- **F7. A native access failure is converted into a value or dropped.** Preserve the
  original numeric Win32/NTSTATUS/HRESULT code and operation for each source. Partial
  reads remain visible at the affected rows; an inaccessible source is not zero,
  false, empty, or a successful page.

## Typed value and editor failures

- **F8. A sparse enum is expanded into a contiguous range or unknown values are
  overwritten on open.** Present only registered choices and preserve their raw
  numeric values, including holes such as 0, 1, and 3.
- **F9. A flag editor treats listed masks as exclusive enum values.** Combine only
  selected masks, keep unrecognized bits in the value, and require an explicit edit
  before removing unknown bits.
- **F10. A binary Boolean is treated as a DWORD or as display text.** Preserve its
  binary registry kind and distinguish absent, malformed, and explicit true/false.
- **F11. A displayed number or enum is assumed to be a numeric registry value.**
  Preserve string-backed numeric and enum values as strings when the template catalog
  says they are strings.
- **F12. A unit is omitted, guessed, or applied to the wrong setting.** Bind the six
  captured unit labels to their own setting and retain the native unit during parsing
  and formatting. Do not convert a day, minute, second, logon count, or invalid-logon
  attempt into another unit without an explicit safe conversion.
- **F13. A literal empty value is collapsed into absence.** Keep a present empty
  string or empty list distinct from a missing override, and make Remove Override an
  explicit action.
- **F14. Multiline text is normalized, reordered, or split incorrectly.** Preserve
  line order, exact content, and multi-string item order; reject unsupported syntax
  rather than silently rewriting it.
- **F15. A principal editor loses identity or uses its display name as identity.**
  Preserve SID and unresolved native name separately, maintain item order, and use the
  captured picker variant appropriate to each setting.
- **F16. A Security Descriptor Definition Language (SDDL) editor rewrites a DACL
  using the global-auditing SACL picker.** Both the computer-account-reuse and
  vulnerable-Netlogon allowlists use their own DACL/account-picker variant. Preserve
  the full descriptor, owner/group, control flags, ACE order, inheritance, and unknown
  ACEs unless the user explicitly changes supported entries.
- **F17. A metadata/display type selects a mismatched control.** Each supported row
  gets its scoped editor from captured metadata plus the independently established
  underlying value encoding; unsupported editor combinations remain read-only.

## Apply, rollback, and isolation failures

- **F18. The editor writes while it opens or a user cancels.** Opening properties,
  changing a control, navigating away, or cancelling must not modify the template.
- **F19. A shipped E2E build can write without a fixture.** Its default write boundary
  refuses before delegating to the native provider. A writable E2E provider must be
  explicitly bound to a sandbox below the current run data root.
- **F20. A stale snapshot overwrites an outside template edit.** Re-read under the
  existing GPO store lock, compare the exact source revision, and refuse stale edits
  before the first write.
- **F21. An invalid or unsupported member writes alongside a valid member.** Validate
  the complete change set and every row's value type, raw encoding, allowed choice,
  path, and identity before writing any row.
- **F22. A field edit rewrites unrelated options or loses unknown data.** Apply only
  explicit changes through `SecurityTemplateStore`; preserve unrelated rows and
  unsupported original syntax byte-for-byte where the store supports it.
- **F23. A partial GPO save is reported as success or leaves one file modified.**
  Use the existing paired template/gpt.ini transaction and prove exact restoration
  of both files after an injected failure.
- **F24. A write succeeds without independent readback.** Re-open the sandbox
  template and verify presence, native value kind, exact bytes/lines and untouched
  rows. A readback error is a partial failure, not success.
- **F25. A security option E2E changes live Windows policy.** All write acceptance
  tests use an explicit isolated sandbox. Native reference checks are read-only and
  never create/delete registry values, change local policy, or alter accounts,
  services, shares, or security descriptors on the host.
- **F26. A rollback test accepts semantic similarity instead of exact restoration.**
  Compare original file presence and complete bytes after cancellation, stale refusal,
  injected failure and rollback. Verify the transaction journal does not contain
  secret or policy value content.
- **F27. A missing effective registry value is reported as an access error or blocks a local override.** Represent observed native absence as unknown with no fabricated Win32 code, keep access-denied and other native failures numeric, and allow an explicit local GPO override to be edited and verified independently.
- **F28. Repeated SMB effective reads leak native handles.** Compare concurrent and sequential reads against the reference VM and confirm that handle use plateaus. Use the verified static `GetConfiguration` WMI invocation, dispose every returned object, keep a finite method timeout, preserve WMI status, and honor cancellation before and after the bounded call. Save repeatable handle evidence; do not change Windows configuration.

F29. Missing DCOM policy values hide effective machine limits. When DCOM launch/access restriction values are absent, query the COM machine defaults with CoGetSystemSecurityPermissions, preserve the full detached security descriptors, original HRESULT, and native allocation ownership, and keep those values independent from local GPO overrides.

F30. The detached DACL editor edits the SACL, rewrites owner/group, reorders ACEs, drops descriptor control flags, or treats an absolute descriptor as self-relative. Restrict submissions to DACL-only fields; normalize either Windows descriptor layout; keep original owner/group/SACL and unrelated control flags; preserve unknown ACEs; expose only rights masks observed in that specific policy descriptor.

F31. The native reference probe writes outside its repeatable artifact area or alters live policy while collecting evidence. Pin the repository to the script's own checkout, constrain artifact output below the dedicated repository artifact root, reject reparse points before and after each exact artifact write, and compare the live Group Policy template and gpt.ini bytes before and after. Permit exactly one artifact-directory creation and one artifact JSON write; all machine-policy access stays read-only.

F32. Exempting the explicitly managed PowerShell directory creation also hides native interop calls written with `::`. Keep static native file-write names detectable after `::`; exclude only `[IO.Directory]::CreateDirectory` and `[System.IO.Directory]::CreateDirectory`, and retain the guarded oracle fixture as a positive case.

F41. A typed multiline LegalNoticeText value is lost by the Registry Values INF encoding. Exercise the normal `SecurityOptionsPolicyProvider.ReadAsync`/`ApplyAsync` path on a genuine UTF-16LE Local GPO template with `LegalNoticeText=7`. Preserve semicolons inside values, later lines, significant leading/trailing spaces, an empty REG_MULTI_SZ versus one blank item, and an item ending in a backslash. Quote values as required so INF comment syntax and line continuation cannot consume text or the following unrelated key. Independently reopen through the provider, inspect the serialized INF field and quote boundaries, and retain an unrelated assignment plus comment sentinel. Also prove identical Apply is a byte/version no-op and an injected transaction failure restores the complete initial template bytes.

F42. A final REG_MULTI_SZ item ending in one backslash absorbs the following INF assignment. Include `C:\Local\Example\` as the final multiline item immediately before a separate Registry Values setting. Independently require the raw neighbor assignment to remain a separate line and the provider to reopen only the intended list. This specifically guards the SetupAPI continuation behavior observed in `artifacts/e2e/secpol-overnight/multiline-fixed-build-inf-multiline-20261203T210422788Z/trailing-backslash/native-backslash-comparison.json`.

F43. The effective LegalNoticeText REG_SZ includes trailing UTF-16 NUL padding as visible text. A captured empty four-byte registry value is a Windows empty string, while .NET `RegistryKey.GetValue` returned one residual NUL and BWC exported it. For this setting only, remove all trailing UTF-16 NUL code units from the read value while preserving every preceding code unit, including interior NULs, line breaks, and significant whitespace. Extend the opt-in native-source check to read raw REG_SZ data independently of the provider and compare the decoded text exactly; keep the existing isolated multiline tests for nonempty text, ordered REG_MULTI_SZ values, and whitespace.

F44. A Security Options native principal or detached DACL editor is owned by the application
window rather than its initiating Properties sheet. Resolve the current mounted sheet HWND at
the button invocation and use it for the child dialog; do not retain the root owner HWND in the
sheet. A native picker/editor must disable the sheet while active, preserve the main window's
modal disablement, and restore the sheet after cancellation without staging data or changing the
sandbox. Existing fixture-driven principal and detached-DACL tests remain in place; any native
acceptance must validate the child HWND's owner chain against the exact Properties HWND and
preserve the existing cancellation and unchanged-fixture assertions.

F45. A child modal blocks UIA while a status control reports no native HWND. Capture the
containing top-level Properties HWND from the marker before launching either native editor,
then use only that saved HWND and bounded Win32 observations until the editor closes. A visible
same-process dialog with a missing, ambiguous, or wrong owner is a failure, not “unavailable.”

F46. A completed Security Options apply is reported as "Applied and verified" when the
refreshed snapshot omits the edited row, repeats or swaps its definition, or holds a different
configured value. Verify only the requested configured target: require the same family and
Local Machine target, exactly one matching entry ID, the captured value kind and constraint,
and equality with the requested set value through the editor's list canonicalization, or an
absent configured value for a removal. Effective-only Unknown or Denied state does not fail
verification, and an absent target is never filled from an effective value. A cancelled or
throwing readback after a write is unverified, not success. If a write
committed but the configured target is absent, ambiguous, or different, lock the sheet: show
unknown configured and effective values, disable every editor and Apply even after the Apply
completion callback, keep Cancel available, and show the readback failure with its native code
when one exists. On dismissal reload the guarded current parent so the independently persisted
change is visible and editable again. A failure before any write keeps the draft and the
existing no-write, denial, and stale-revision behavior, and no path retries a write.

### Nested native editor acceptance

- Keep the existing sandbox principal-picker and detached-DACL fixture cases unchanged.
- Where a native editor is available, capture the initiating Properties HWND, require the
  child dialog to be owned by it, and verify the sheet/main enablement before and after native
  cancellation. The owner check must reject a picker owned only by the application root.
- Resolve the containing top-level HWND before opening the child; the marker control’s own
  `NativeWindowHandle` can be zero. Avoid UIA calls while the native modal is open.
- Verify cancellation leaves the staged principal list or detached descriptor preview
  unchanged and keeps the template bytes identical. A platform-reported native-unavailable
  result remains an explicit supported outcome.

## Focused multiline LegalNoticeText acceptance

- Seed only an owned sandbox `GptTmpl.inf` with valid Unicode and Version headers, the Registry Values `LegalNoticeText` type 7 assignment, a following unrelated Registry Values key, and a comment sentinel.
- Through `SecurityOptionsPolicyProvider`, apply an ordered multiline value with a semicolon-bearing first item, following lines, edge spaces, and a final `C:\Local\Example\` item. Independently parse the emitted INF field and verify exact provider readback, quoting, following key, and comment sentinel.
- Apply an empty collection and then a singleton blank item; prove their typed readbacks and INF encodings differ. Apply ordinary text and verify exact order and readback.
- Reapply an identical value; require `NoOp`, unchanged complete template and `gpt.ini` bytes, and unchanged Machine version.
- Inject a write failure into a separate sandbox transaction and require rollback to restore the exact original template bytes and file presence.

## Focused GUI replay follow-up

The 2026-12-03 focused replay exposed additional acceptance risks before the next
UI/provider corrections:

- **F33. UIA loses row identity while the virtualized 106-row list scrolls.** Keep
  count/order checks over all rows and resolve selections through the row's grid
  index and first cell; do not treat a clipped or stale realized item as the
  requested policy row.
- **F34. A localized caption contains capture line endings.** Preserve the policy
  identity and order while normalizing only terminal line breaks that the UIA text
  control normalizes; do not drop or reorder a policy row.
- **F35. Typed editor controls are present in the catalog but cannot be reached
  through the standard Properties command.** Exercise the binary Boolean and
  multi-string editors through normal row selection, verify the initial encoded
  value and readback, and retain no-write-on-cancel behavior.
- **F36. A DACL edit is called successful because bytes persisted even if the
  native picker or apply status was not observed.** Log and assert picker opened,
  detached descriptor returned, apply status, and exact stored SDDL separately.
- **F37. A correct stale-revision refusal is reported as a test failure because
  the status assertion does not match the user-visible message.** Require the
  latest externally changed value to remain exact and the stale editor not to
  overwrite it; keep the typed status/error visible.
- **F38. A successful missing-value override is mistaken for an incorrect
  configured-state label.** Assert the product's captured “No local GPO override”
  label, Unknown effective state, and the separately persisted local override.
- **F39. A second DACL case starts with the picker result already stored.** Seed a
  distinct valid SDDL, prove the before value differs, observe the picker and Apply
  status, and verify the exact returned SDDL after the transaction.
- **F40. A stale-edit hash serializes a polymorphic value through its abstract
  base type.** Compare typed initial, external, and post-refusal DWORDs; require the
  template hash to change for the external update and keep both Registry.pol and
  gpt.ini hashes unchanged after stale Apply.
- **F41. The principal picker does not preselect groups, so a typed group name
  reports "Name Not Found".** `SecurityOptionsPrincipalPicker.Scopes()` must set
  `DSOP_SCOPE_FLAG_DEFAULT_FILTER_USERS` (0x40) and `_GROUPS` (0x80) on every scope,
  next to the starting scope flag, the same gap as User Rights F29. Without a
  default filter the picker preselects only users, and a valid group such as
  `Administrators` is refused until the user changes Object Types by hand. Service
  accounts are not preselected because this picker's uplevel filter does not offer
  them.
- **F47. A store failure shows the type name "GpoStoreException", and access denied is shown as
  a general failure.** A `GpoStoreException` with a nonzero `Win32Error` maps to a Win32 native
  code and a readable message in the read, apply and readback paths, as the account policy
  provider does. Access denied (Win32 5) is then reported as denied. A zero Win32 error keeps
  the existing provider code.
- **F96. An unknown effective value is shown as a value and can be written.** When there is neither a local
  override nor an available effective value, the sheet used a default (false, the first choice, zero, or an empty
  list) as the current value, so Apply could write that invented value without the user choosing one. The sheet
  now shows no preselected value: the choice, text and list stay empty, and Apply stays disabled until the user
  changes a control. Detection: `SecpolSecurityOptions_UnknownEffectiveValueIsNotPreselected` opens a row with
  `NotConfigured` configured and `Unknown` effective values and checks that Apply is disabled and nothing was
  written. Containment: `CurrentValue`, the loader and the dirty check of `SecpolSecurityOptionsPropertiesSheet.cs`.
- **F97. Defining a setting at the value it already shows cannot be applied.** Apply compared the edited value
  with the initial value only, so a row without a local override could not be defined at its shown value. The
  sheet has a "Define this policy setting" check box (`SecpolPropertyDefineSetting`). It is checked on a row with
  an override, and ticking it on a row without one is a change, so Apply writes the shown value. Detection:
  `SecpolSecurityOptions_DefineSettingWritesShownEffectiveValue` ticks the box on a row whose effective value is
  known and checks that Apply is enabled, then the written value and its readback. Containment: the dirty check,
  the new control and its string; the remove-override path is unchanged.
- **F98. Enable states set during an apply are lost when the sheet releases its controls.** The sheet set
  `IsEnabled` directly while Apply ran, and `ClassicPropertySheet` enables every control again when the apply
  ends, so Apply and the editors could show enabled after a lock or a stale refusal. Both option sheets now
  refresh their command states in `OnApplyCompleted`, as `SecpolUserRightsPropertiesSheet` does. Detection:
  `SecpolSecurityOptions_ApplyReleaseKeepsCommandStates` applies a change and checks Apply and Remove override
  after the release. Containment: `OnApplyCompleted` in `SecpolSecurityOptionsPropertiesSheet.cs` and
  `SecpolPublicKeyRecoveryPropertiesSheet.cs` only.
- **F99. A save refused with access denied shows the store exception name instead of the typed error.**
  `SecurityOptionsPolicyProvider` wrapped a `GpoStoreException` with Win32 error 5 as a provider error whose code
  was the type name, so the status ended with `(error GpoStoreException)`. `StoreError` and `NativeCode` now map a
  `GpoStoreException` with a nonzero Win32 error to that typed code, so the status carries the store message with
  `Win32 5` and ends with `(5)`. Detection: `secpol.security-options.save-access-denied-shows-typed-error` (the sandbox
  template directory denies file creation; the status must hold `Win32 5` and `(5)`, must not hold
  `GpoStoreException`) and `secpol.security-options.save-access-denied-no-write` (template bytes and hash
  unchanged after the refused save). Containment: `StoreError`, `NativeCode` and `StatusForError` in
  `SecurityOptionsPolicyProvider.cs`.

## Required proof

The portable E2E fixture contains all 106 rows in captured order and values covering
every editor class, including sparse choices, combined flags with unknown bits,
binary Boolean, string-backed number and enum, explicit empty versus absent values,
multiline and ordered lists, both SDDL DACL pickers, and the principal picker variants.
The focused UI test opens Security Options through the standalone app's normal tree
and properties commands, exercises each editor class, and compares the fixture before
and after each cancel, apply, stale refusal, and rollback case. A separate
read-only reference check compares registered metadata and direct native observations;
VM-specific account/source assertions are opt-in and remain separate from the
portable fixture. No check writes to the OS.
