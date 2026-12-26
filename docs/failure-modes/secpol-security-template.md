# Security Policy security-template failure modes

Scope: the BWC-owned authoring bridge for the local Machine-side `GptTmpl.inf` security
template. This is a pre-implementation inventory for the `Bwc.Gpo` typed API and its
sandbox E2E check. It does not claim that a local security database export describes which
settings are configured in the local GPO; the export is an independent effective/reference
observation only. The template path and syntax follow the Microsoft [MS-GPSB update
policy](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-gpsb/a600273b-75fc-4ce7-a1a3-ae221e102e91),
[message syntax](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-gpsb/fa15485d-ae9f-456e-a08f-81f2e5725a7e),
and [security extension GUID assignments](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-gpsb/55bb803e-b35f-4ce8-b558-4c1e92ad77a4).

## Scope, identity and value failures

- **F1. A template edit targets the wrong GPO root or side.** The path is fixed to
  `Machine\Microsoft\Windows NT\SecEdit\GptTmpl.inf` under an injected `IGpoStorePolicy`.
  No public API accepts an arbitrary path, remote target, User-side template or environment
  selected root. E2E uses an explicit `SandboxGpoStorePolicy`.
- **F2. An absent template override is shown as an effective database default.** Keep
  template-file presence separate from each allowlisted setting's override presence and
  typed value. Absence is not zero, false, an empty list, or proof about the security
  database.
- **F3. A zero value is confused with an absent key.** Preserve explicit zero for account,
  audit and DWORD values. A Remove operation deletes the specific key and restores absence.
- **F4. A caller supplies arbitrary sections, keys or raw INF lines.** Accept only closed
  section enums and captured key definitions. Do not expose raw-line or target-path writes.
  Validate native text against control characters, quoting, delimiters, value type and
  documented bounds before any disk operation.
- **F5. Registry Values are interpreted as a nearby type.** Carry the native SecEdit
  registry kind and typed payload (string, expand string, DWORD, binary or multi-string).
  Reject mismatched or unsupported kinds and preserve unknown entries opaquely.
- **F6. A user-right assignment drops unresolved names or changes order.** Model each
  principal as an exact SID or original unresolved name, preserve list order, and refuse
  invalid identities rather than resolving to a different account.
- **F7. A duplicate key is read as the first matching value.** Mark duplicate known keys
  ambiguous and refuse an edit to that entry; never select or silently delete one duplicate.
- **F8. A malformed known value becomes a default.** Return Failed or Unsupported for that
  entry, retain the source bytes, and block its mutation until the malformed value is
  understood. An unreadable/malformed file is not an absent template.

## Preservation and format failures

- **F9. UTF-16LE template bytes are rewritten in a different encoding.** Emit the required
  UTF-16LE BOM and preserve the original encoding/BOM when editing an existing valid file.
- **F10. Existing line endings, comments, whitespace or unrelated settings are lost.** Keep
  untouched lines, section order, comments, unknown sections, unknown keys and line endings
  byte-equivalent through a scoped edit. Change only the selected assignment lines.
- **F11. A removed setting deletes its section or neighboring comments.** Remove only the
  exact known assignment line; leave headers, surrounding comments and unrelated lines.
- **F12. A new key is inserted in an invalid section or with invalid grammar.** Add it only
  inside its fixed section using the Windows template syntax, required CRLF line endings and
  safe typed formatting. Reject a template whose structure cannot be edited without
  guessing.
- **F13. A new file omits the required preamble.** Create an absent template using the
  MS-GPSB UTF-16LE BOM, `[Unicode] Unicode=yes`, `[Version] signature="$CHICAGO$"` and
  `Revision=1` format.
- **F14. The machine version half, user half or extension list is overwritten.** Bump only
  the low 16-bit machine half; preserve the user half, comments, foreign extension pairs and
  the `gPCUserExtensionNames` line. Add the Security CSE/tool pair once to
  `gPCMachineExtensionNames` using the identifiers assigned by MS-GPSB.

## Stale, concurrent and failure-recovery cases

- **F15. A stale UI edit overwrites an outside GPO change.** Hash template presence and
  exact bytes plus `gpt.ini` bytes into the revision, then compare again under the shared
  GPO write lock before any mutation.
- **F16. A multi-edit set partially validates.** Resolve every key through the closed
  catalog and validate every typed value, duplicate and operation before the first write.
- **F17. An ordinary no-op creates a template, backup or version bump.** If the serialized
  target bytes and registration are unchanged, return NoOp without backup, version bump or
  refresh.
- **F18. Two BWC writers race.** Use the same protected `WriteLock` and path/reparse checks
  as `GpoStore`; reread after lock acquisition and reject stale state before mutation.
- **F19. A write escapes the protected root or follows a reparse point.** Route each
  template, `gpt.ini`, backup and rollback operation through `GpoFileWriter` and the
  injected write policy; never derive a destination from untrusted input.
- **F20. A second file fails after the template write.** Report every completed path and
  use the store's recovery state to finish/restore the machine template + `gpt.ini` pair.
  Do not claim atomicity across two files without a verified recovery path.
- **F21. Cancellation is called rollback after the first file was accepted.** Check
  cancellation before acquiring writes and immediately before the first write. Once the
  write sequence starts, complete its recovery/readback boundary and report partial state
  honestly.
- **F22. Backup or refresh failure is mistaken for save success.** Preflight all targets,
  preserve original bytes or absence in the backup, report backup failure before mutation,
  and return a partial result if refresh fails after file writes. The refresh runs after the
  write lock is released, also after a rollback.
- **F23. Readback only trusts the in-memory edited model, or a good save is blamed for the
  save of another editor.** Reopen the fixed template and `gpt.ini` independently after the
  write; compare edited values, unrelated bytes and machine registration. A readback failure is
  partial failure. The reread runs while the write lock is still held and before the refresh, so
  a BWC save that follows cannot change the bytes that are compared.
- **F24. Rollback reports success without restoring original absence and bytes.** Sandbox
  E2E snapshots both target files' presence and complete bytes, forces a mid-sequence
  failure, performs recovery, then independently compares both files byte-for-byte,
  including absent files, and verifies the refresh record. A verified rollback stays
  `RolledBack` when the policy refresh after it fails: `Refreshed` is false, the error holds
  both failures, and the next save runs the refresh again. The engine tests in
  `GpoFilePairStoreTests` run F22 to F24 for this store and for the advanced audit store.
- **F25. E2E touches the workstation's real Group Policy folder.** The check builds an
  isolated root under a temporary run directory and injects `SandboxGpoStorePolicy`; it
  never constructs `SystemGpoStorePolicy`, calls `secedit`, invokes MMC, refreshes machine
  policy, elevates or writes outside its artifact/sandbox directory.
- **F26. A protected writer bypass is added.** Only `GpoFileWriter` performs file writes,
  backup copies, replacements, deletions and rollback. `SecurityTemplateStore` orchestrates
  typed changes and never calls filesystem write APIs directly.
- **F27. A MultiString semicolon is treated as an inline comment.** The template assignment
  comment splitter recognizes quoted fields. Quote an accepted item containing `;` so its text
  and following items survive both BWC parse and independent reopen. Emit ordinary item text
  without extra quoting to preserve existing bytes and no-op behavior.
- **F28. MultiString trimming merges distinct BWC values.** Unquoted list parsing trims field
  edges, so serialize an item with leading/trailing whitespace or an empty item as a quoted whole
  field. Keep BWC's empty collection `7,` distinct from a one-item blank collection `7,""` in
  save/read identity. SetupAPI's lexical evidence returns the same tokens for both encodings, so
  this is a BWC file/edit distinction and does not prove distinct applied native `REG_MULTI_SZ`
  values.
- **F29. Unverified MultiString quoting expands the accepted input boundary.** Continue refusing
  embedded quotes, comma-containing items, and control characters. Do not add a new escape
  grammar; if one of those values is requested, refuse the update before writing and preserve the
  original template and other policy data.
- **F30. A final MultiString backslash consumes the next assignment.** Windows INF treats a
  terminal backslash on an unquoted physical line as a continuation marker. Quote the final list
  item when it ends with `\` so the item retains its trailing character and the next Registry
  Values assignment stays independent. Leave non-final items and all other ordinary value bytes
  unchanged.
- **F31. The "never" value `-1` in MaximumPasswordAge or LockoutDuration is read as malformed.** The literal `-1`
  is a forever value for these two native System Access names only: it reads as the forever value and is written
  back as `-1`, so a template written with `-1` stays editable. Every other key still refuses `-1`, and
  `4294967295` stays an ordinary integer, not forever. Test: `SecurityTemplateForeverTests`.
- **F32. A forever value is written to a key that does not accept it, or an existing `0` is read as forever.** A
  forever value given to any other key is an `ArgumentException` before the template changes. An existing `0` for
  these two keys still reads as the integer 0 and is never converted to forever.

## Supported boundary

The first API is restricted to captured `System Access`, `Event Audit`, `Privilege Rights`
and approved `Registry Values` keys. Unknown sections and keys remain opaque and intact.
No raw INF editing, arbitrary registry path, service/file security, Group Membership,
Kerberos or User-side template authoring is exposed. The reference `secedit` export records
effective database values; it does not prove that a `GptTmpl.inf` override exists. Live
machine editing and account-provider integration are separate acceptance work.

## Registry MultiString serialization acceptance

- An accepted value `["Notice; full text", "Second line"]` survives template write, BWC
  parse, independent reopen and restore. The semicolon remains part of the first item and the
  second item remains separate.
- Leading/trailing spaces in an item and a one-item blank value survive BWC write/read. An empty
  collection remains distinct from one blank item in BWC's typed value and serialized file.
- Ordinary items retain the previous unquoted line bytes. Setting the same typed value is a NoOp
  and leaves original bytes unchanged.
- Embedded quotes, comma-containing MultiString items, and control characters remain refused
  before mutation; an existing multi-setting template remains byte-identical after refusal.
- A final MultiString item ending in a literal backslash is quoted and retains that backslash in
  BWC readback and independent Windows SetupAPI readback. Its following assignment remains
  independently readable; non-final trailing-backslash items retain ordinary encoding.
- Independent SetupAPI lexical token equality for `7,` and `7,""` remains an explicit
  evidence limit. Do not state that their applied native multi-string values differ without a
  separate native value comparison.
