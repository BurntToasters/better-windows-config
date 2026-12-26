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
  unchanged and keeps the template bytes identical. An editor of Windows that does not open fails the
  test. It was accepted before 0.4.2, so the test proved nothing on such a computer.

### The Windows permission editor and the auditing editor

Both editors show a stored string in the editor of Windows (`EditSecurity` in `aclui.dll`) and give back a string.
Nothing is written before Apply on the sheet. The constants below are from `aclui.h` and `winnt.h`. One file holds
them, so the two editors cannot disagree.

- **F130. OK in the permission editor always fails.** The editor of Windows submits only the part it edited: the
  information flags say "DACL", and the descriptor has no owner, no group and no SACL. BWC compared those three with
  the original string, found them "changed" and refused every submission, so no permission could be changed. The
  submitted DACL is now merged with the owner, group, SACL and unrelated control flags of the original. A submission that
  asks to change anything other than the DACL is still refused. Detection: `secpol.acl-editor.dacl-accepted` and
  `secpol.acl-editor.dacl-stored`.
- **F131. The permission editor offers to change the owner, and shows every right as "Special permissions".** The
  object flag 0x1 is SI_EDIT_OWNER and not "edit permissions" (that is 0x0), so the Advanced page had a Change link for
  an owner that BWC then refused to store. The flag 0x1 on a right has no meaning in ACLUI. Without SI_ACCESS_GENERAL the
  first page does not list the right, so it showed only "Special permissions", which cannot be changed there. Detection:
  `secpol.acl-editor.dacl-rights-listed` and `secpol.acl-editor.dacl-no-owner-change`.
- **F132. The names in the permission editor are internal.** A right was "Observed access mask 0x00000007". The
  internal id of the policy was given as the page title; Windows ignored it only because the flag for a title was
  missing. A right now has the name that classic uses for that policy, and an unknown mask is "Access rights
  0x00000007". No page title is given, so the page is "Security" as everywhere in Windows. Detection:
  `secpol.acl-editor.dacl-rights-listed`.
- **F133. A flag that ACLUI adds is stored as if the user had set it.** ACLUI always submits the DACL with "auto inherit
  requested" (`AR` in SDDL). That is a request to the function that stores a descriptor on an object with a parent. A
  policy string has no parent, and the classic strings have no such flag. It is stored only if the original string had
  it. Detection: the exact text in `secpol.acl-editor.dacl-accepted`.
- **F134. "Disable inheritance" in the auditing editor is refused.** PROTECTED_SACL_SECURITY_INFORMATION is 0x40000000. BWC
  accepted 0x20000000 in its place, which is UNPROTECTED_DACL, so a submission with the right flag would be refused. Windows
  10.0.26200 sends no such flag here and marks the descriptor itself (`S:P`), so the wrong value was not visible. Detection:
  `secpol.acl-editor.sacl-protected` holds the behavior. The value itself is checked only by reading `winnt.h`.

Known limits, on purpose:

- The rights list has only the masks that the string already uses (F30). A mask with several rights is one line, and a
  part of it cannot be taken away. When a smaller mask of the string is a part of it, ACLUI clears both lines together.
- The owner and the group are shown and cannot be changed.

The test drives the real editors over the owned sandbox fixture:
`SecpolDetachedAclEditors_StoreWhatTheWindowsEditorSubmits`. It has no picker fixture, closes every dialog that
it opened, and compares the template bytes before Apply.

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
  reports "Name Not Found".** `SecpolAccountPicker.Scopes()` must set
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
  template directory denies file creation; the status must say that access was denied and end with `(error 5)`, and must
  not hold `GpoStoreException`. The sheet showed the message of the store before, which is an internal text, see SV1 in
  `secpol-account-policies.md`) and `secpol.security-options.save-access-denied-no-write` (template bytes and hash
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

### Ranges, defaults and results of the provider

- **F100. A number outside the documented range is saved.** Every number accepted 0 to 4294967295. Six settings have a
  documented range on their Microsoft page: cached logons 0 to 50, machine account password age 1 to 999 days, machine
  inactivity limit 0 to 599940 seconds, machine account lockout threshold 0 to 999, password expiry prompt 0 to 999 days
  and server idle time 0 to 99999 minutes. The catalog holds the range, the row's constraint gives it to the sheet, and a
  save outside it is refused without a write. Reading keeps the wide range, so an odd value that is already in the
  template or the registry stays visible and can be removed. Every other number keeps the wide range. Test:
  `SecpolProvider_SecurityOptionRangesAreDocumentedOnes`.
- **F101. A row with a security descriptor cannot be defined for the first time.** With no value in Windows there was
  nothing to open in the editor. The provider now gives the documented default descriptor of a row. Only "Restrict
  clients allowed to make remote calls to SAM" has one on its Microsoft page. The two allow lists for domain
  controllers have no documented default, so the provider gives none and does not make one up; the sheet can offer an
  empty descriptor for them only as a choice of the user. A default is never written without an edit and never shown as
  the effective value. Test: `SecpolProvider_SecurityOptionDefaultDescriptorIsDocumented`.
- **F102. A failed release of native memory replaces the value that was read.** `NetApiBufferFree` raised an exception
  from a `finally` block. The value is already copied by then, so a failed release now goes to the row as an error next
  to the value, and an earlier exception is not hidden. The reader of the built-in accounts raised nothing, but it
  dropped the value; it does the same now. Test: none, the call cannot be made to fail from outside.
- **F103. A failed reread after a save that wrote nothing is reported as a partial save.** When the template already held
  the value and only the reread failed, the result now keeps the status of the save and carries the reread error. A
  failed reread after a real write is still a partial failure. Test: none, the reread cannot be made to fail alone.
- **F104. A list, a permission list or a set of options in force changes before it is defined locally.** The editor
  starts from the value in force, for example the shares that anonymous users can open, and saves all of it. An item
  that another program added after the read would be lost. The change carries the value that the editor started from,
  and Apply refuses it as stale when the value in force is another one now. The same holds for a message of several
  lines. A number, a choice, a yes or no and a text of one line are not compared, because the user sees and saves the
  whole value. A row that is defined locally is not compared (AC21 in `secpol-account-policies.md`). Tests:
  `SecpolProvider_ChangedListInForceRefusesSave`, `SecpolSecurityOptions_ChangedOptionsInForceRefuseSave`.

### The sheet: first definition, ranges and texts

- **F140. "Define" on a yes or no setting without a known value does nothing.** The value box was empty, which looks
  like "Disabled", and Apply stayed off. To save "Disabled" the user had to tick the value and clear it again. A row
  without a known value now has a list with "True" and "False" and no choice made. Ticking "Define" asks for the
  choice. Every edit of a value ticks "Define", and clearing the box takes the edit back. An editor that shows a list, a
  text or options shows empty ones, and that is a value of its own: ticking "Define" is enough to save it, as security
  baselines ask for the shares of anonymous users. Tests:
  `SecpolSecurityOptions_UnknownEffectiveValueIsNotPreselected` and `SecpolSecurityOptions_DefineWithoutKnownValue`.
- **F141. "Edit Security" is off when Windows has no value.** The editor now opens with the documented default of the row
  (F101). Opening it is not an edit: Cancel or OK without a change leaves the row not defined and Apply off, and the
  default is not shown as a value of this computer. Only ticking "Define" puts the default in the box, where the user
  sees it before the save. The two allow lists for domain controllers have no documented default
  and no known right to offer, so the button stays off and the sheet says why. Test:
  `SecpolSecurityOptions_DefineWithoutKnownValue`.
- **F142. A number outside the range is refused without the range.** The sheet now checks the documented range (F100)
  before the save and names it. A number that is already outside stays visible and can be removed. Test:
  `SecpolSecurityOptions_NumberOutsideRangeNamesTheRange`.
- **F143. Text that the sheet fills in counts as an edit of the user.** See AC25 in `secpol-account-policies.md`. The
  text boxes here use the same class, which also keeps the stored line ends of a message that was not edited.
- **F144. The sheet shows words that only the developers know.** "Editor type: DaclSecurityDescriptor" is gone, and a
  failed save shows a sentence instead of the message of the store (SV1).
