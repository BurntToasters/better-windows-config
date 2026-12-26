# Software Restriction Policies failure inventory

This inventory is written before the provider, editor, and UI changes. Software Restriction Policies (SRP) is deprecated on current Windows releases. The editor must say that plainly and keep its effective view read-only.

## F1. Local and effective policy get conflated

The local machine GPO has no SRP records on the reference VM, while Windows still returns effective SAFER values. A provider could copy effective state into the configured column or mistake the unrelated `AuthenticodeEnabled` registry value for a complete local SRP definition. Keep the local `Registry.pol` read independent from native effective observations, and report each source's error separately.

## F2. A write escapes the sandbox

The E2E build could instantiate the system GPO policy or write a real SAFER registry key. Require a fixed, direct child sandbox path under the current E2E data root, reject reparse points, and use the existing `GpoStore` with `SandboxGpoStorePolicy`. Disable live apply in the E2E flavor. Never call SAFER setters.

## F3. Unrelated Registry.pol records are lost

A whole-document rewrite, stale pre-read, duplicate-key collapse, or convenience serializer could discard policy records unrelated to SRP or unknown fields within a rule. Edit only the requested named `PolDocument` records from the fresh under-lock document. Preserve unknown records and verify bytes/readback.

## F4. Sparse rule edits rewrite more than the selected rule

Rule identity is the level, rule type, and GUID. Deleting by display caption, duplicate GUID, malformed path, or broad subtree deletion can remove another rule or overwrite a rule in another level. Derive stable IDs from all identity components; validate before save and remove only the selected value records.

## F5. A rule record is typed incorrectly

The documented SRP layouts use a GUID child under a level's `Paths`, `Hashes`, or `UrlZones` key. Path `ItemData` may be `REG_SZ` or `REG_EXPAND_SZ`; hash data is binary with independent length and algorithm fields; zone `ItemData` is a DWORD. The Microsoft page on the registry layout says `REG_BINARY` for the zone, but the Safer functions of Windows write a DWORD and leave a zone rule with `REG_BINARY` data out of their rule list (F40), so that form stays unsupported and read-only. Wrong type, invalid UTF-16, empty GUID, impossible hash length, or an unknown level must be visible and read-only rather than coerced.

## F6. Unknown rule layouts are silently dropped or misread

Microsoft's archived registry-format reference documents path, hash, URL-zone, and certificate-rule locations; it predates current Windows and does not establish current defaults. Win11 machine-store evidence shows certificate blobs use `SerializedCert`, which is not byte-equivalent to DER. Preserve existing certificate and unknown values byte-for-byte; create only parsed formats supported by the documented mapping and native serializer. Surface any other shape as unsupported/read-only rather than guessing from native API structure layouts.

## F7. A malformed or partial GPO appears empty

Missing `Registry.pol` means no local override; an unreadable or malformed file does not. Preserve the distinction, prevent apply when the configured source cannot be read, and retain the original error code and phase.

## F8. Native errors become false defaults

`SaferGetPolicyInformation` returns effective settings independently of local overrides. A failed class query or short/invalid native buffer cannot be converted to false, level zero, or an empty list. Keep the native status code; show unavailable when the source cannot establish a value.

## F9. Unknown native level values are normalized away

The current reference reports levels `0`, `0x20000`, and `0x40000`, but Windows may expose additional values. Preserve unknown DWORDs and render them numerically. Only allow creation from IDs whose meaning is established by the Windows SDK.

## F10. Invalid list encoding changes file-type behavior

Designated file types are ordered `REG_MULTI_SZ` policy data. A malformed `REG_MULTI_SZ`, duplicate item, or item with an invalid extension cannot be silently normalized. Preserve the source representation and refuse that row's edit unless the value can be losslessly round-tripped. Do not substitute the archived Windows XP default list for current effective or local state.

## F11. A stale editor overwrites a concurrent GPO update

Another process may change `Registry.pol` after the page loads. Revision the full local file and native observations as two separate parts; compare the local part of the expected revision under the normal store lock and return stale rather than replaying the editor's old snapshot. A policy refresh changes only the native part and must not refuse the next edit (AC21 in `secpol-account-policies.md`).

## F12. A completed write is reported as success without readback

An I/O failure, refresh failure, or unsupported source layout can leave a partial operation. Save through the existing GPO transaction, reread the local store, compare the requested change and preserved siblings, and report verified completion only after readback. Keep backup and recovery paths intact.

## F13. The E2E fixture leaks machine state or omits its evidence

Use independent seeded configured and effective values, point every product write at the sandbox, verify the untouched outside record and policy input after edit/create/remove, and let the existing E2E harness record a repeatable JSON artifact with check names and failures.

## F14. Typed hash and URL-zone edits corrupt native Registry.pol values

Hash ItemData is binary and has separate ItemSize and HashAlg values; URL-zone ItemData is a DWORD. Before implementing these editors, require E2E to change description and data fields through the product UI and verify the exact bytes, types, algorithm, and size after readback. Retain all unmentioned metadata.

## F15. Existing serialized certificate bytes are normalized during an unrelated edit

The physical stores use SerializedCert blobs, and reserialization did not reproduce the original bytes in the reference probe. The sandbox E2E edit of path, hash, and zone rules must preserve the publisher certificate Blob exactly. Certificate layouts without a verified local-policy authoring sample remain visible and read-only.

## F16. The registry writer gate confuses Registry.pol model edits with live registry writes

SRP edits call the four-argument setter on a bare local or parameter typed as the real `Bwc.Gpo.Pol.PolDocument`, which changes only the in-memory Registry.pol model before the existing GPO store writes its sandboxed file. The gate must accept that exact call even when the same source also names `Microsoft.Win32.Registry`; a real registry setter in that source must still fail. Reject aliases to a different `PolDocument`, dotted member receivers, and other overloads. Do not add a file allowlist or exempt a source merely because it mentions `PolDocument`.

## F17. The policy writer gate mistakes the SRP GPO transaction for direct file I/O

The provider's single `GpoStore.Save` transaction is the authorized local GPO mutation path. The gate may recognize only the declared `Bwc.Gpo.Store.GpoStore` receiver and its exact machine-side Save call, with a one-call bound. Direct file writes in the same provider and Save calls on other receivers must remain violations; do not exempt the provider file or `Registry.pol` literal.

## F18. An absent local policy looks editable or inherits native values into the GPO

When the local `Registry.pol` has no SRP records, the page must identify the missing local policy and expose the creation command. New rule commands remain unavailable until a local policy exists. Effective SAFER values remain independently visible and must not be copied into the local GPO. For the E2E sandbox, create only the documented Unrestricted default level and default DLL exclusion in one GPO transaction, and preserve unrelated records. Microsoft documents those defaults in [Administer Software Restriction Policies](https://learn.microsoft.com/en-us/windows-server/identity/software-restriction-policies/administer-software-restriction-policies). Keep the full native-created default set pending; do not enable shipping creation from a partial or guessed set.

## F19. Dynamic rule status text is visible but stale to UI Automation

Classic controls can pin UI Automation `Name` when constructed. A later text-only update leaves test and assistive clients reading the old status. Route every dynamic rule status through `ClassicDialog.SetStaticText`, then use the existing E2E Apply/readback and failure-status checks to compare the live UIA name.

## F20. A setting property sheet creates an unverified partial policy

When no local SRP policy exists, a visible effective row must not let a Settings property sheet write one field and masquerade as the classic New command. Disable the generic Properties action and guard its direct/double-click route until a local policy exists. Keep the dedicated shipping New command visible but disabled while the complete MMC default set remains unverified.

## Focused GUI replay follow-up

The 2026-12-03 focused replay added these failure cases before further SRP edits:

- **F21. New Rule commands are hidden when no local policy exists.** Keep the
  classic command surface visible but disabled until a known local policy exists;
  Create remains the only eligible sandbox command in the E2E fixture.
- **F22. A no-policy row can still open Properties.** Verify the user can select
  the row while the Properties command stays disabled, and retain the direct route
  guard even when an E2E fixture exposes a sandbox writer.
- **F23. Runtime effective values are mistaken for local overrides.** Use
  intentionally distinct configured and effective level/enforcement values and
  assert the documented labels independently, including the Skip DLLs value.
- **F24. Rule editors stage visible changes but do not commit the intended rule.**
  Verify the chosen path level, hash algorithm/size, and URL zone ID in the saved
  Registry.pol and readback. Combo selection must use the displayed choice while
  preserving its native numeric token.
- **F25. New Path uses a rejected level/value combination.** Capture validation
  error codes for a new rule and prove the accepted UI level token maps to the
  corresponding numeric level before attempting GPO save.
- **F26. Row removal validates the wrong post-edit inventory.** After remove,
  assert the edited identity is absent, the other captured rules remain, and all
  unknown records and certificate bytes are preserved.
- **F27. UI Automation samples a no-policy row before the asynchronous snapshot
  finishes rendering.** Wait for both fixed rows, the terminal no-policy status,
  and a populated configured cell before asserting the initial state.
- **F28. SRP Apply is observed through the Security Options status ID.** Wait on
  the rule sheet's dedicated `SecpolSoftwareRestrictionStatus` UIA name so a
  successful rule save is not reported as a failed check.
- **F29. Remove confirmation is shown while its initially disabled button stays
  disabled.** Recompute the staged dialog command state after revealing the
  confirmation control, then require confirm, verified removal, and exact inventory.
- **F30. Removing a parsed rule deletes vendor-only records in the same key.**
  `Registry.pol` keys can contain fields outside the known SRP rule schema. Keep
  sparse edits lossless, and refuse whole-key deletion when any record,
  instruction, or nested child key is not understood. E2E must edit and retain a vendor-bearing rule,
  remove a separate known-only rule, verify the removed rule's known records are
  gone, and compare the retained rule and unrelated records byte-for-byte.
- **F31. A seeded local/effective snapshot is read before asynchronous rule enumeration finishes.**
  Opening the Software Restriction Policies page confirms only navigation; rows and native values populate later. The
  source-separation E2E must use a bounded condition wait for both fixed settings, every seeded supported rule, the
  certificate thumbprint, the unsupported rule, and the distinct configured/effective values before taking one row
  snapshot. Do not use a fixed sleep, and keep the separate absent-policy/create path unchanged.
- **F32. OK on a rule sheet is treated as Cancel, so staged edits are lost.** OK runs the same path as
  Apply. The sheet closes when the apply succeeded or when nothing changed. A refused or failed apply,
  including invalid input, keeps the sheet open with its message and its staged edits. Test:
  `SecpolSoftwareRestriction_OkStoresEditAndClosesSheet`.
- **F33. Applying a new rule again at another level creates a second rule.** The sheet remembers the rule
  it created. When a later Apply names another level, one change set removes the remembered rule and writes
  the new one, so exactly one rule exists, at the new level. Test:
  `SecpolSoftwareRestriction_CreateThenChangeLevelLeavesOneRule`.
- **F34. A Registry.pol save that wrote some files and then failed is reported as nothing written.** The
  save failure path set `wrote` to false for every exception. It now takes `wrote` from
  `error is GpoStoreException { WrittenFiles.Count: > 0 }`, the test `AccountPolicyProvider` uses, reports
  PartialFailure when files were written, and rereads the local store so the page shows what is on disk.
  Existing E2E: none; no Software Restriction E2E forces a store failure between file writes.
- **F35. A finished Registry.pol write is hidden by a cancel during its readback.** The readback after a
  saved edit, and the reread after a failed save of F34, used the caller's token, so a cancel that arrived
  after the write threw before the result was built. Both rereads use `CancellationToken.None`. Cancel is
  still honored before the save starts. Existing E2E: none.
- **F36. A save failure that wrote nothing has the partial-failure status.** `StatusFor` returned
  PartialFailure on both sides of its `wrote` test. A failure that wrote nothing now returns
  ValidationRefused, the status `PublicKeyPolicyProvider.Failed` gives the same case; access denied still
  returns AccessDenied. The Model enum has no separate failed status, so this is the value the sibling
  provider uses. Existing E2E: none.
- **F37. A malformed Registry.pol rule key with a lower-case layout segment disappears from the page.** The
  key classifier tested the segment with a case-sensitive pattern (`Paths`, `Hashes`, `UrlZones`) in its
  fallback branch, so a key such as `...\Paths` written as `paths` matched neither branch and was skipped
  with no unsupported row. Registry key names are case-insensitive. The fallback now compares with
  `OrdinalIgnoreCase` and reports Unsupported and read-only, as F5 and F6 require. Existing E2E: none.
- **F38. A save cancelled after a Registry.pol file was written is reported as nothing written.** The cancel
  catch in `ApplyCore` returned Cancelled with `wrote: false` for every `OperationCanceledException`.
  `GpoStore.Save` throws that only before its first write, but a cancellation raised after a write, for
  example from the refresh step, reaches this catch with the file already on disk and no written-file list.
  The catch now rereads the local Registry.pol with `CancellationToken.None` and compares its revision hash
  with the hash before the save. A changed hash reports `wrote: true` with the F34 result shape:
  PartialFailure, the wrapped error, and the reread snapshot. An unchanged hash keeps Cancelled with
  `wrote: false`. Test: none in a non-GUI project; the E2E case belongs in `SecpolSoftwareRestrictionTests`
  and is pending for the manager. Existing E2E: none.
- **F39. An allow rule and a block rule look the same in the list.** The text of a rule had no security level, and a
  zone rule did not name its zone. The text now holds the level and, for a zone rule, the zone. The level names are
  Disallowed (0), Untrusted (0x1000), Constrained (0x10000), Basic User (0x20000) and Unrestricted (0x40000), the
  values of `WinSafer.h`. Any other level is shown as an unknown level with its number, never as Disallowed. A zone
  number outside 0 to 4 is shown as a number. The sheet can use the same two name calls. Test:
  `SecpolProvider_SoftwareRestrictionRuleTextNamesLevelAndZone`.
- **F40. A path with a variable is stored with a type that does not say so.** An edit kept the old type of `ItemData`,
  so `%ProgramFiles%\App` could stay `REG_SZ`. Windows itself writes `REG_EXPAND_SZ` for a path with `%` and
  `REG_SZ` for a path without it, on a new rule and on a change (checked with the Safer functions on a private registry
  key). The provider now does the same and still reads both types. The readback must compare the text and the type that
  was written. A save that does not change the rule keeps the stored type. The zone stays a DWORD, see F5.
  Test: `SecpolProvider_SoftwareRestrictionEditWritesTypeAndTime`.
- **F41. An edited rule keeps its old "last modified" time.** Windows sets `LastModified` on every change of a rule. The
  provider set it only when it was missing, and an E2E case expected the old time after an edit. Every saved change of
  a rule now writes the current UTC time as a file time in a QWORD. Other rules keep their time, and a save that
  changes nothing writes nothing. Test: the same, and
  `SecpolSoftwareRestriction_SparsePathEditCreateRemovePreservesUnknownRecords` now expects the time of the edit.
- **F42. The list of designated file types is refused in the form that Windows uses.** Windows stores `EXE`, but the
  check asked for `.EXE`. Both forms are accepted, and the value is written without the dot. Two items that differ
  only in the dot are duplicates. An empty item, a lone dot, a second dot, a space and a character that a file name
  cannot have are refused, because no file could match. The readback also compared the two lists by reference, so
  every accepted list was reported as a partial save; it now compares the items. Test:
  `SecpolProvider_DesignatedFileTypesHaveNoDot`.

## The rule sheet

- **F43. The sheet does not show whether a hash or a zone rule allows or blocks.** Only a path rule had a level box, and a
  new hash or zone rule was saved as Disallowed without a word. All three kinds show the level now, and a new rule uses
  the shown level. Test: `SecpolSoftwareRestriction_LevelIsShownAndCanBeChangedForEveryKind`.
- **F44. The level of a saved rule cannot be changed.** The level is a part of the registry key. A changed level removes
  the old key and writes the rule under the new level with the same id in one change set, so the policy never has two
  rules or none. A rule with data that the app does not know, or with flags, cannot be moved without a loss, so its level
  box is off and the status says why. Test: the same.
- **F45. A rule with another level is shown as Disallowed.** The sheet knew three levels and showed any other one as
  Disallowed. The box now has the name of the stored level, for example Untrusted, or "Unknown level" with its number, as
  an extra choice. An edit of another field keeps that level. The extra choice is not offered for other rules. Test:
  `SecpolSoftwareRestriction_OtherLevelIsShownByNameAndKept`.
- **F46. A rule that the sheet has just created cannot be removed there.** The right to remove was decided once, when the
  sheet opened. After a save the sheet now holds the saved rule, as if it had been opened with it. Test:
  `SecpolSoftwareRestriction_CreatedRuleCanBeRemovedInTheSameSheet`.
- **F47. A save writes values that the user did not change.** The same fault as AL26 in `secpol-applocker.md`, with the
  same rules: only edited fields are sent, a refused save shows the latest rule in the other fields, a save without an
  edit writes nothing and keeps the "last modified" time, and a rule that is gone is not made again in silence. The rule
  is found by its id, because another administrator can have moved it to another level. Test:
  `SecpolSoftwareRestriction_RefusedSaveKeepsTheChangeOfTheOtherAdministrator`.
- **F48. A failed command, a close during a save, internal names and late events.** AL34 to AL38 in `secpol-applocker.md`
  apply here in the same way. Both sheets share the code for it. The raw details of a read-only rule say "bytes" and
  "type" in texts of the app and not in fixed words.
