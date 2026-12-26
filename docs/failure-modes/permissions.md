# Permissions failure modes

This document covers the B10 security descriptor engine in `src/Bwc.Registry` and the R11
permissions dialog in `src/Bwc.Regedit`. Permissions changes are safety-critical: a bad DACL,
owner, or control flag can lock a user out of a key or grant access to the wrong principal.

## 1. Wrong key or selection

The dialog always receives an explicit `RegistryPath` parsed from the selected tree node. It never
reads the list selection and never falls back to a previous key. When no tree key is selected, the
command is disabled instead of opening a dialog for an unrelated path.

A value row selection is not a key selection. Edit > Permissions is disabled while value rows are
selected, and the value context menu never contains a Permissions command.

## 2. Predefined roots

`RegistryPath` roots are valid paths, so the command may be enabled for HKEY_CURRENT_USER or
HKEY_LOCAL_MACHINE. Opening the dialog is allowed, but the write policy or the operating system may
reject the final write. The error is reported with the HRESULT and Win32 code. Roots are never
silently rewritten to a child path. HKEY_CLASSES_ROOT is not a stored key, so it stands for
`HKEY_LOCAL_MACHINE\Software\Classes`, whose security Windows gives for it (section 49).

## 3. Access denied

Reading a descriptor needs `READ_CONTROL`; writing one needs `WRITE_DAC`, and changing the owner
needs `WRITE_OWNER`. A key that grants none of these produces `ERROR_ACCESS_DENIED` (5). The engine
maps it to `RegistryOperationException` with operation `GetKeySecurity` or `SetKeySecurity` and the
full path. The UI catches the exception and shows an error dialog instead of leaving a partially
open security editor.

## 4. SACL and SeSecurityPrivilege

Reading or writing a SACL needs `ACCESS_SYSTEM_SECURITY` on the handle, which the system grants only to a token that holds
`SeSecurityPrivilege` (enabled). A normal user process does not hold it. The engine opens a key for a SACL read or write
with `ACCESS_SYSTEM_SECURITY` and, when the token has the privilege (an elevated one), enables it for the call only and
restores the state after (section 42). It never elevates and never prompts. Without the privilege the open fails with
`ERROR_ACCESS_DENIED` (5), not `ERROR_PRIVILEGE_NOT_HELD` (1314); measured, section 37. `GetSecurity` returns the HRESULT of
the failed read and does not retry without the SACL, so the SACL is never dropped silently. aclui then shows "You do not
have permission to view or edit this object's audit settings." and does not crash.

## 5. Owner, group, DACL, and protected flags

The requested flags are passed to `RegGetKeySecurity` and `RegSetKeySecurity` exactly as aclui
supplies them, translated to the Win32 `OBJECT_SECURITY_INFORMATION` values. Owner and group are
separate from the DACL. `ProtectedDacl` and `UnprotectedDacl` change inheritance behavior; they are
not access rights and must not be treated as ACE masks. Setting an owner to an account the caller
cannot assign fails with the native error.

## 6. Invalid descriptor length

`RegistrySecurityDescriptor.Validate` requires a non-empty buffer, `IsValidSecurityDescriptor` to
return true, a non-zero `GetSecurityDescriptorLength`, and a declared length that fits in the
buffer. `SetKeySecurity` additionally requires the declared length to equal the span length, so
trailing bytes cannot hide a second descriptor. Invalid input is rejected before a key handle is
opened or any write occurs. A descriptor returned by the registry that fails validation is reported
as `ERROR_INVALID_SECURITY_DESCR` (1338), not accepted.

## 7. Native descriptor ownership and double free

`GetSecurity` copies the managed descriptor into a `LocalAlloc` buffer because aclui releases the
pointer with `LocalFree`. The buffer is never freed by managed code after a successful return: aclui
owns it. `Dispose` frees only the COM access-right names, the access-right array, and the object
name. A double free here would corrupt the process heap and can crash on exit. The engine's own
`byte[]` is a separate copy and is not handed to aclui.

## 8. aclui owner and focus

`EditSecurity` receives the main window handle as its owner. aclui creates the modal property sheet
and disables the owner for the duration of the dialog. If the owner handle is zero, `Show` throws an
`ArgumentException` instead of creating an orphan dialog. The dialog is created on the UI thread;
the menu handler does not pump messages itself.

## 9. Cancel, OK, and partial saves

Cancel discards changes. OK calls `SetSecurity`, which validates the descriptor, calls the write
policy, and then calls `RegSetKeySecurity`. If the write fails, the dialog says so and
remains open (section 48); the UI does not claim success. If aclui writes some pages and then fails on
another page, the registry can be partially updated. The engine cannot roll that back without
reading and restoring every descriptor first, so the error is surfaced and no automatic rollback is
attempted.

## 10. Policy denial

`RegistryWriter.SetKeySecurity` calls `IRegistryWritePolicy.EnsureWriteAllowed` before opening a
handle. Under a `SandboxWritePolicy`, a security write to any path outside the sandbox root fails
with `ERROR_ACCESS_DENIED` and operation `SetKeySecurity`. The check uses component comparison, so
`...\run1` does not authorize `...\run10`. A sandbox test may change the DACL of its own run key,
but never a key outside it.

## 11. Locking out the user

A DACL that removes the current user's own access does not lock the owner out. A registry key's owner
always has implicit `READ_CONTROL` and `WRITE_DAC` (no `OWNER RIGHTS` ACE is present), so the owner can
open the key with `WRITE_DAC` alone and write a new DACL, without elevation. Classic regedit allows the
same change. The engine does not silently add an administrator ACE or rewrite the owner. Recovery is
described in section 26. Tests grant full control to the current user and restore the original
descriptor in a `finally` block. The UI test cancels the dialog and never presses OK or Apply, so a UI
failure cannot change an ACL.

## 12. Inheritance

A protected DACL stops inheriting from the parent; an unprotected DACL resumes inheritance. aclui
may present both. A plain `SetKeySecurity` call changes only the named key, as `RegSetKeySecurity` does.
A change made in the editor uses `ApplyKeySecurity`, which also brings the existing subkeys in line with
their parent (section 46), or replaces their entries when the user asked for that (section 15).

## 13. E2E cleanup

E2E tests create a disposable key under `HKCU\Software\BWC-E2E\<run-id>` and delete the run root in
`finally`. They also remove the empty parent when possible and terminate every launched Regedit
process. A failed restore is a test failure, not a warning, because a changed ACL can outlive the
run. The engine tests delete their run trees through the shared walk described in section 26, which
restores the owner's full control on each key before its subkeys are listed, so a key left with no
entries for the current user is still removed. The UI tests open the dialog and either cancel it, or press OK or
Apply on a sandbox key and read the DACL or the owner back (PermissionsTests: the Allow box, owner recursion,
child replace, and the remote Apply).

## 14. Native calls and allocations

Read path: `RegOpenKeyEx` with `READ_CONTROL | KEY_WOW64_64KEY`, then `RegGetKeySecurity` twice (size
query and fill, retrying on `ERROR_INSUFFICIENT_BUFFER`), then `RegCloseKey` through the safe handle.
Write path: policy check, `RegOpenKeyEx` with `WRITE_DAC | WRITE_OWNER | READ_CONTROL |
KEY_WOW64_64KEY`, `RegSetKeySecurity`, then `RegCloseKey`. The only security descriptor allocation is
the `LocalAlloc` buffer returned to aclui; aclui frees it with `LocalFree`. No other native
allocation is made by the engine.

## 15. Propagation to subkeys (engine API)

The engine offers `RegistryWriter.SetKeySecurity(path, descriptor, information, propagateToSubkeys,
...)` for the "Replace all child object permission entries" check box. The walk, the per-key policy
check, the sandbox link refusal, cancellation, and progress are described in
`registry-writer.md` section I. Summary for the dialog owner:

- The key receives the descriptor exactly as given. Each descendant then receives only the entries
  it inherits from its parent: explicit entries are removed, the protected state is cleared, and
  inherited entries carry `INHERITED_ACE`. The inherited set is computed from the parent's DACL by
  the rules in `RegistrySecurityInheritance` (section 18), not by copying the parent's descriptor.
- The walk lists each key's subkeys before that key's DACL changes, so a key whose new DACL denies the
  current user enumeration is still walked. A key whose inherited entries give the current user no
  access stays readable only to its owner (section 26). The propagation does not refuse that case.
- Owner and group are copied to descendants only when the caller asks for them in `information`.
  SACL propagation is refused with `ArgumentException` (section 22).
- A failed key is recorded and the walk continues with the keys after it (section 33). At the end,
  `RegistrySecurityWalkException` lists the failed keys. Keys already changed stay changed, with no rollback.
- The sandbox refuses a propagation whose subtree contains a link, before any key changes.
- Cancelling stops between keys and throws `OperationCanceledException`. Progress is reported
  after each key, including the root.

## 16. aclui flags for the Permissions dialog

The dialog passes `SI_EDIT_ALL | SI_ADVANCED | SI_CONTAINER | SI_RESET_DACL_TREE | SI_OWNER_RECURSE` in
`GetObjectInformation` (section 32 gives the reason for `SI_OWNER_RECURSE`). `SI_CONTAINER` makes the Permission Entry page offer the inheritance
choices and makes new ACEs container-inheritable. `SI_ADVANCED` opens the Advanced page with the
inheritance list. `SI_RESET_DACL_TREE` adds the "Replace all child object permission entries"
check box, which the classic MSG-176 text names. Without `SI_CONTAINER`, a new ACE is not inherited
by subkeys, which is the defect this section fixes.

- `SI_RESET_SACL_TREE` (classic MSG-177, audit replace) is not offered. The engine does not
  propagate SACLs (section 22), so the check box would have nothing to do.
- `SI_OWNER_RECURSE` adds "Replace owner on subcontainers and objects" (sections 32 and 35).
- Test: `PermissionsTests` opens Advanced on the sandbox key and checks the inheritance
  list and the replace check box exist.

## 17. Inherit types (`GetInheritTypes`)

`GetInheritTypes` returned `E_NOTIMPL`, so the inheritance list in the permission editor had no
entries. The list is now three entries, with ACE flags from `RegistryInheritanceModes`:

- "This key only": no inheritance flags.
- "This key and subkeys": `CONTAINER_INHERIT_ACE`.
- "Subkeys only": `CONTAINER_INHERIT_ACE | INHERIT_ONLY_ACE`.

Failure: a flag value that does not match the ACE constants gives an ACE that a subkey does not
inherit, or that applies to the key itself when only subkeys were chosen. Test:
`InheritModesUseTheWin32AceFlags`. The `GetInheritTypes` COM method returns `S_OK` with
the same three entries. Test: `PermissionsTests` checks the Advanced page lists them.

## 18. Propagation semantics (classic "Replace all child object permission entries")

Failure: copying the parent's descriptor to every child gives each child the parent's explicit
entries and its protection state, so a child that was never meant to change gets explicit ACEs
and loses its own. The walk now computes each child's DACL from the parent's effective DACL.

- The explicit ACEs on a child are removed and replaced by the inherited ACEs of its parent.
- Rules, applied to each parent ACE in order: an ACE is passed down only with `CONTAINER_INHERIT_ACE`
  (keys have no object children, so an `OBJECT_INHERIT_ACE`-only entry does not apply). The copy is
  marked `INHERITED_ACE`. `INHERIT_ONLY_ACE` is cleared on the copy, because the child applies it.
  An ACE with generic rights gives two copies, one for the child and an inherit-only one (section 46).
  `NO_PROPAGATE_INHERIT_ACE` clears the inheritance flags on the copy, so the grandchildren do not
  receive it. The child's DACL is unprotected.
- A child can end with no entries for the current user, when the parent grants that user access only
  to the key itself (no `CONTAINER_INHERIT_ACE`). The propagation is not refused for that reason. The
  owner recovers the child with `WRITE_DAC` (section 26).
- Tests: `PropagationGivesEveryDescendantOnlyInheritedEntries`,
  `PropagationClearsTheProtectedStateOfChildren`,
  `PropagationRemovesTheUsersOwnAccessAndTheOwnerRecoversIt`. The cancellation and progress tests in
  `RegistryWriterHardeningTests` use an inheritable entry for the current user.

## 19. Propagation refused by the link guard

Under the sandbox, a propagation whose subtree contains a symbolic link is refused before the root
or any child is changed. Test: `SetKeySecurityPropagationRefusesLinkedSubtreeAndChangesNothing`.

## 20. Propagation fails part way

When a child fails (for example `WRITE_DAC` denied, or the system refuses the computed DACL), the child
is recorded with its path and Win32 code, the keys below it are not changed, and the walk continues with
the next sibling. The walk then throws `RegistrySecurityWalkException`, and the keys already changed keep
their new entries. There is no rollback because a rollback could undo a change the user made after the
dialog opened. The dialog names the subkeys (section 48). Test:
`PropagationContinuesPastAChildThatRefusesWriteDac`.

## 21. Computing inherited entries fails

The inherited DACL is built in managed code, so a malformed parent or child descriptor fails with
`ArgumentException` from `RegistrySecurityDescriptor.Validate`. The engine maps it to
`RegistryOperationException` with the child path and `ERROR_INVALID_SECURITY_DESCR` (1338), and nothing
is written for that child. No automated test: the parent descriptor is always one the engine read
back from the registry, so a malformed parent cannot be produced through the public API.

An earlier version used `ConvertToAutoInheritPrivateObjectSecurity`. For a parent with an inheritable
entry it returned an empty, protected DACL with no inherited entries, so it was replaced and is not
used.

## 22. SACL and audit propagation

Propagating a SACL needs `SeSecurityPrivilege`, which a normal user process does not hold, and
audit entries are not inherited the same way. Passing `Sacl` together with a propagation is refused
with `ArgumentException` before any change. The dialog does not use this call: `ApplyKeySecurity` handles
both lists (section 46). Test: `PropagationRefusesSaclBeforeAnyChange`.

## 23. Absolute descriptors from aclui

`RegistrySecurityDescriptor.CopyFromNative` assumed a self-relative descriptor. aclui can pass an
absolute one. The copy now converts an absolute descriptor with `MakeSelfRelativeSD` before the
length check, and a descriptor that cannot be converted is rejected with `ArgumentException`.
Tests: `CopyFromNativeConvertsAnAbsoluteDescriptor`, `CopyFromNativeRejectsANullPointer`.

## 24. Background write and reentrancy

The dialog runs the write on a thread-pool thread and waits on the UI thread while it pumps window
messages, so the window keeps painting during a long walk. Mouse and keyboard input for the aclui window
is not taken from the queue in that time, and the progress window disables it (section 48), so the user cannot
start a second write. A program can. aclui then calls `SetSecurity` again while the first call is still pumping.
The second call returns `E_PENDING` and changes nothing. No automated test: aclui cannot be driven reentrantly.
Reviewed in `RegistryKeySecurityInformation.Write.cs`.

## 25. Classic error text

The Permissions dialog maps its failures to the classic regedit texts in `Resources.resw` through
`MessageCatalog`. Oracle ids are from `docs/parity/oracle/regedit-resources.md`; inventory ids are from
`docs/parity/regedit-inventory.md`.

- The save and partial-propagation texts are the table in section 33 (oracle 7070 to 7076). `ERROR_ACCESS_DENIED`
  on the root shows 7070 (MSG-184). Any other root failure shows 7072 (MSG-186), owner failures 7073.
  `SaveMessageKey` in `RegistryPermissionsDialog.cs` chooses the key.
- A failed retrieval keeps MSG-181 to MSG-183 (oracle 7050 to 7052).
- The "Replace all child object permission entries" check box is drawn by aclui, not by the Registry
  Editor. On this machine aclui labels it "Replace all child object permission entries", so the
  classic MSG-176 text (oracle 7015, "R&eplace Permission on Existing Subkeys") is not shown by any
  control the Registry Editor owns. It is not added to the resources.
- The confirmation before a propagation shows MSG-178 (oracle 7017) with the key path. Section 27.
- Test: the E2E `Permissions_AdvancedReplaceChildEntriesGivesChildrenOnlyInheritedEntries` answers the
  confirmation with Yes and records `permissions.propagation.replace-confirm`.

## 26. Propagation removes the user's own access (owner recovery)

Failure: the parent grants the current user access only to itself (for example `D:(A;;KA;;;<user>)`).
Propagating that DACL leaves each child with no entries, so the current user can no longer enumerate
the child's subkeys or query its values. A walk that lists a child's subkeys after changing the child
fails on that child, so the walk lists the subkeys first.

Recovery: the owner opens the child with `WRITE_DAC` alone and writes a DACL that grants the user access
again. Verified on this machine without elevation: keys whose DACL denied the user everything were opened
by the owner with `WRITE_DAC`, their DACL reset, and then deleted. Earlier failures came from opening a
key with broader access (enumerate or query) than `WRITE_DAC` alone.

Under the sandbox policy the engine cannot do this recovery. Its single-key `SetKeySecurity` opens the
key through the link guard, which asks the last key for `KEY_QUERY_VALUE` and `KEY_ENUMERATE_SUB_KEYS` as
well as `WRITE_DAC` and `READ_CONTROL`, and an emptied key denies those. The shipping policy opens the key
with `WRITE_DAC | READ_CONTROL` and no guard, and was not run on this machine. The test performs the
`WRITE_DAC`-only open through `RegistryLinkFixture.RestoreKeyOrRemoveLink`.

Test: `PropagationRemovesTheUsersOwnAccessAndTheOwnerRecoversIt` checks that the children are left with
no entries, that enumeration is denied to the user, and that a `WRITE_DAC` write restores enumeration.
The children in that test are leaves. Under the sandbox policy the link guard opens every ancestor of a
key with `KEY_READ` before it opens the key, so once the walk has emptied a child, a key below that child
cannot be opened and the propagation stops there with access denied (`ERROR_ACCESS_DENIED`). Keys already
changed keep their new entries (registry-writer.md I3). The shipping policy has no link guard and opens
the key by its path directly. That path is expected to reach the key, because the access check applies to the
key that is opened, but the shipping path is not exercised by these tests and was not verified here. The
sandbox limit could be removed by opening each child relative to its parent's handle; that is not done.

Test: `CleanupRemovesNestedKeysThatDenyTheCurrentUser` covers the cleanup of a nested key whose DACL is
empty, below a key that grants the user access only to itself.

Test cleanup: `SandboxRunCleanup.RemoveRunTree` walks a run tree depth-first. The run root's DACL is set
through the engine. Each child is then opened with `REG_OPTION_OPEN_LINK` and `WRITE_DAC` alone
(`RegistryLinkFixture.RestoreKeyOrRemoveLink`), given a DACL that grants the current user full control with
`CONTAINER_INHERIT_ACE`, and removed instead if it is a link node. Its subkeys are listed only after that,
and the walk recurses. The run root is deleted through the engine. The walk refuses any run id that is not
a single segment under `HKCU\Software\BWC-E2E`.

## 27. Replace confirmation (classic MSG-178)

Failure: the propagation runs without a confirmation, so one click replaces the permissions of every
subkey.

When the "Replace all child object permission entries" check box is set, the dialog asks the classic
MSG-178 question with the key path, with Yes and No buttons and No as the default. Answering No changes
nothing and returns `S_FALSE` to aclui (section 48). The question is shown on the UI thread from inside
`SetSecurity`, with a native `MessageBoxW` owned by the active aclui window (section 42, item I), because
aclui calls back on the UI thread and cannot wait for a ContentDialog. The text is `MsgReplaceSubkeysConfirm`; the caption is
`MsgCaptionRegistryEditor`. Test: the E2E permissions test records `permissions.propagation.replace-confirm`.
The same test answers No first and expects no other message.

The question is raised by the Advanced OK (section 30), not by the sheet OK. The test answers it while the
Advanced window is still open.

## 28. Edit > Permissions activation in the E2E path

The Edit > Permissions item is enabled when a key is the target, and it runs `Permissions()` when
activated. These are the ways the E2E path can fail before the aclui dialog exists:

- The item is found and enabled, but a raw mouse click at the center of its bounding rectangle lands
  on a separator or on padding while the flyout is still opening. The command does not run, the flyout
  stays open, and no dialog appears. The E2E test clicks the item with the real mouse 0 ms after the flyout opens;
  that press does not activate the item. Measured: a 300 ms or 1000 ms settle before the same click passes.
- The command runs while a value row is selected in the list. Section 1 applies: the list target is
  refused with the classic "no selection" message and no aclui dialog opens.
- The command runs while another modal is open or the window handle is zero. `PermissionsAsync` logs
  and returns, so no dialog opens.
- The aclui dialog opens but is not owned by the main window, is not a #32770 window, or is not visible.
  The E2E finder accepts only a visible #32770 window of the Regedit process owned by the main window.
- The dialog opens after the 10 second wait. The E2E records it as missing.
- The Advanced sheet or the replace confirmation is not found. The child then keeps its explicit entry,
  so the child check fails as a consequence of the missing sheet. The propagation itself did not run.

## 29. Input during the flyout's opening (E2E settle)

WinUI drops a press that arrives while a menu flyout is still opening: the flyout stays open and the item
does not run. Classic menus accept a press at once. Measured on this machine with a real mouse click on
Edit > Permissions: a press 0 ms after the flyout opens did nothing; a press after 300 ms or 1000 ms opened
the dialog. The item's bounding rectangle was identical at 0 ms and 1000 ms. The WinUI cause was not
diagnosed. The E2E waits until the item is enabled and its bounds hold across two reads 150 ms apart
(at least 300 ms, at most 5 s) before the real mouse click. A press inside that window is lost to the user.
Test: `permissions.editmenu.settled` and `permissions.propagation.settled`.

## 30. Applies-to label for container and object inherit entries

Registry entries that HKCU inherits carry `CONTAINER_INHERIT_ACE | OBJECT_INHERIT_ACE` (flags 0x3). The
inherit table aclui uses has three entries, and classic regedit's table is the same as BWC's (measured in
`docs/parity/oracle/permissions-inherit.json`): "This key only" 0x0, "This key and subkeys" 0x2, "Subkeys only" 0xA.
The measured labels per flag set are: 0x0 and 0x1 "This key only", 0x2 and 0x3 "This key and subkeys", 0xA and 0xB
"Subkeys only", 0x9 "Special". Those labels match a table lookup that ignores OBJECT_INHERIT_ACE (0x1).

BWC showed "Special" for 0x3 with the same table, so aclui's lookup was not the difference. The difference is
`ISecurityInformation::MapGeneric`, which aclui calls with a pointer to the ACE flags. BWC left the flags alone.
`MapGeneric` now clears OBJECT_INHERIT_ACE, which a key cannot use. This explains the measured labels, and the E2E
check `permissions.propagation.advanced.container-controls` now passes. The inference is from the labels; classic's
`MapGeneric` was not read. The other flag sets (0x1, 0x9, 0xB) were not re-measured against BWC. Status: fixed; see
section 31 for the write-back question that is not measured.

Replace flow: pressing Advanced OK with the replace box checked makes aclui ask its own question, a `#32770`
window titled "Windows Security" owned by the Advanced window. The test answers it with Yes. BWC's `SetSecurity`
runs inside that OK, so the classic MSG-178 question is shown next, while the Advanced window is still open. It is
a message box owned by that window (section 42, item I), and it takes the foreground. Its text matches oracle string 178
(`Do you want to replace the permission on all existing subkeys within %1?`, `docs/parity/regedit-inventory.md`
MSG-178). The test answers it with Yes before it waits for the Advanced window to close, then presses the sheet OK.
Failure before this fix: the test waited for MSG-178 after the sheet OK, so the foreground check failed and the
Advanced window never closed.

## 31. MapGeneric clears OBJECT_INHERIT_ACE on write-back (not measured)

aclui may call `MapGeneric` with the ACE flags it is about to display or write. If aclui writes the cleared
flags back on OK, an explicit ACE with 0x1, 0x3 or 0xB would be saved as 0x0, 0x2 or 0xA. The oracle cannot
show this, because the oracle never presses OK (every window is cancelled). Classic's labels show the same
clearing, so classic probably behaves the same, but this is not measured. Before shipping the change to a
user's own ACLs, measure it on a scratch key under `HKCU\Software\BWC-E2E` in a sandbox test: an explicit 0x3
ACE, Advanced OK or sheet OK, then read the raw flags. Status: open.


## Logging on the security callbacks (fix 7)

- `RegistryPermissionsDialog` catches specific types (`InvalidOperationException`, `COMException`,
  `InvalidCastException`, `IOException`, `ArgumentException`) and logs them with `Log` before returning the HRESULT.
- **E2E status.** A forced failure is not reproducible through aclui. No new E2E.

## 32. Sheet and Advanced controls match classic (oracle)

Classic is measured in `docs/parity/oracle/regedit-security.json` (tab count, class, id, visibility, enabled state of
every control). BWC's sheet and Advanced window are captured the same way by
`Permissions_SheetMatchesClassicOracle`, which compares the multisets and records each difference by name.

Flags in `GetObjectInformation`: `SI_EDIT_ALL` (owner `0x1` and audits `0x2`), `SI_ADVANCED`, `SI_CONTAINER`,
`SI_RESET_DACL_TREE`, `SI_OWNER_RECURSE` (`0x100`) and `SI_EDIT_EFFECTIVE` (`0x20000`, section 38). `SI_OWNER_RECURSE` adds
"Replace owner on subcontainers and objects", which classic has (oracle control text). `SI_RESET_SACL_TREE` is not set
(section 36). Values checked against `aclui.h` of Windows SDK 10.0.26100.0.

Sheet rows. Failure: the basic page listed all 13 access rights, one row each (Full Control, Read, Write, Query Value, ...),
where classic shows Full Control, Read and "Special permissions". Cause: `GetAccessRights` ignored its `dwFlags` argument and
returned the whole table on every call. aclui asks three times (logged on this machine: `0`, `SI_ADVANCED` (`0x10`), `0`).
It lists what the basic call returns, whatever the `SI_ACCESS_GENERAL` bit says: with only Full Control and Read marked
GENERAL the page still showed 13 rows (measured at the old flags and at one GENERAL entry fewer). Fix: the call without
`SI_ADVANCED` returns the first two entries (Full Control, Read, default Read); the `SI_ADVANCED` call returns all 13.
Full Control also carries `SI_ACCESS_SPECIFIC` so the Permission Entry page lists it. "Special permissions" is added by
aclui. Status: measured. `permissions.oracle.sheet.controls` passes (34 controls, same multiset as classic) in run 20261115T221624Z. SI_ACCESS is `{pguid, mask, pszName, dwFlags}`: 32 bytes on x64 and Arm64 (8, 4 + 4 pad, 8, 4 + 4 pad), which matches
the C# struct, and the names read back correctly.

Selected entry. The oracle JSON does not record which list entry was selected, but its control text names it:
"Permissions for RESTRICTED" (control 1008), and BWC also selects RESTRICTED (the entry aclui lists last of the inherited
four). The one remaining difference was the enabled state of "Allow Read" (`Button|5`): classic disables it because the
RESTRICTED entry is inherited. BWC did not tell aclui the entries were inherited (section 41). With the inherited marks
presented, the multiset equals classic. The sheet is also captured only after it has finished loading (Advanced enabled,
loading indicator 6024 hidden); an earlier capture sees a transient state.

Advanced: the hidden controls of classic's Effective Access page (five `CtrlNotifySink`, two hidden `Edit`, two `ScrollBar`,
one hidden disabled `Button`) were missing. They appear once `SI_EDIT_EFFECTIVE` is set and the `IEffectivePermission`
IID is right (section 38). Measured: `permissions.oracle.advanced.controls` passed (run 20261115T202755Z).

## 33. Save and retrieve messages (oracle 7050 to 7076)

Failure: a save or propagation failure shows a text that does not match the classic one, or a failure that classic
reports is shown as the generic 7072 text.

- Retrieve (7050, 7051, 7052): the texts have a space before the line break (`information. \n`), as in the oracle.
- Save of the root key (7070 denied, 7071 key marked for deletion, 7072 other). Owner set on the root that fails
  with a non-denied error shows 7073.
- Partial propagation (the root was written, some subkeys were not). The walk continues past a failed subkey and
  reports the failed subkeys: 7074 when any subkey was denied (`ERROR_ACCESS_DENIED`), 7075 when a subkey was marked
  for deletion (`ERROR_KEY_DELETED`), 7076 for any other failed subkey. Owner recursion with a failed subkey shows 7073.
- `RegistrySecurityWalkException` carries the list of failed subkeys after the walk ends.

The texts are generated from the oracle table, and the choice is `RegistryPermissionsDialog.SaveMessageKey`.
Tests: partial DACL propagation is `PropagationContinuesPastAChildThatRefusesWriteDac` (unelevated, section 39). Its
child refuses `WRITE_DAC` to its owner, so the walk records that one subkey and still changes the sibling. The elevated
`PropagationOverAnAdministratorsOwnedChild` proves the guarded refusal and the owner override instead.
Partial owner recursion is `OwnerRecursionContinuesPastADeniedChild` (unelevated). The message for a denied subkey is under
`Permissions_RefusedSubkeyIsNamed` (section 48). The other choices are reviewed.

## 34. Remote keys pass the computer name to aclui

`RegistryPermissionsDialog.Show` passes the connection's `ComputerName` in `SI_OBJECT_INFO.pszServerName` for a
remote key, and the descriptor is read and written through the key's store (`KeyLocation.Reader`, `Store`). The single-key
write merges the inherited entries (section 40) through the same remote handle: the parent is opened through the
connection's root.

Test: `Permissions_RemoteKeyApplyChangesTheDaclThroughTheConnection` (categories Permissions, Remote, Mutating). It connects to
127.0.0.1 through File > Connect, navigates to `\\127.0.0.1\HKEY_USERS\<SID>\Software\BWC-E2E\<run-id>`, opens Edit >
Permissions, removes the Everyone Read entry with Apply, and reads the DACL back through the local registry API (the same
key). It asserts that the user's allow rules are unchanged, then restores the original descriptor in `finally`. UI helpers
live in `PermissionsRemoteSupport.cs` (copies of the private helpers of `RemoteCommandTests`; no registry writes).
Failure modes:
- The RemoteRegistry service is stopped or refuses the connection: the test records the note
  `permissions.remote.not-run` ("not run: service stopped ...") and returns without a failure. It never starts or configures
  the service.
- The address bar does not show the sandbox key after navigation: the test stops before any input (same guard as the
  local tests).
- The sheet opens but Apply does not reach the key: `permissions.remote.dacl-changed` fails.
- The restore opens the key with `ReadWriteSubTree` and the rights `READ_CONTROL | WRITE_DAC`. A read-only open made
  `SetAccessControl` throw `UnauthorizedAccessException` in the first run.
Measured (run 20261115T221624Z): connect, navigate, sheet, toggle, `dacl-changed` and `user-entries-kept` pass, RemoteRegistry
was running, no key is left under `HKCU\Software\BWC-E2E`.

## 35. Owner recursion (SI_OWNER_RECURSE)

Failure: owner changes made with "Replace owner on subcontainers and objects" stay on the root key only, or the walk
stops at a child it cannot change.

When `SetSecurity` receives `OWNER_SECURITY_INFORMATION` with `SI_OWNER_RECURSE`, it calls `ApplyKeySecurity` with
`ReplaceSubkeyOwner`. The engine sets the owner of the key, then walks every subkey with `WRITE_OWNER` alone and
`RegSetKeySecurity(OWNER)`. When the permissions change in the same call, section 47 has the order. A child that fails is recorded and the walk continues below it and with its siblings.

Tests:
- `OwnerRecursionContinuesPastADeniedChild` (engine, unelevated). A child with a deny entry for WRITE_OWNER fails, and the
  walk still reaches its child and its sibling (progress reports).
- `Permissions_OwnerRecursionSetsTheOwnerOfEverySubkey` (E2E, unelevated). Sandbox tree of the root plus `OwnerA`,
  `OwnerA\OwnerB` and `OwnerC`. The test opens Advanced, checks "Replace owner on subcontainers and objects", presses OK on
  Advanced and the sheet, then asserts that every key's owner is the current user and that no error window appeared. The
  app log line `Registry permissions SetSecurity ... ownerRecurse=True` proves that aclui sent the owner with the recurse
  request. Each owner is restored in `finally`.
- The test first presses "Change" next to the owner and types the current user in aclui's "Select User or Group" dialog
  (keyboard input into the dialog that has the foreground, then OK), because aclui shows "Replace owner on subcontainers
  and objects" only after an owner was chosen. Checks `permissions.owner.change`, `recurse-checked` and `recurse-sent`
  pass in run 20261115T221624Z.
- Limit: an unelevated user can only assign itself as owner (`whoami /groups` shows no group with the owner attribute), so
  no key changes hands in this test. It shows that the request reaches the engine, that no key ends with another owner and
  that no error is shown; the change to a different owner is the elevated `Permissions_ElevatedOwnerToAdministratorsAndBack`.
  The owner picker only ever receives the current user's own name.

## 36. Declared differences from classic string ids

These classic strings are not shown by BWC, because aclui draws the control and the modern dialog never asks for the text:

- 7013 "Special Access...": aclui's Permission Entry shows "Special permissions" from its own resources. The oracle
  control text list has no "Special Access...", so it is not shown.
- 7014 "Registry &Key": the "Apply to" name for the key in aclui's Permission Entry dialog. aclui owns the text.
- 7015 "R&eplace Permission on Existing Subkeys": aclui shows its own check box text ("Replace all child object permission
  entries with inheritable permission entries from this object"). See section 25.
- 7016 "Audit Permission on Existing Subkeys" and 7018 "Do you want to audit all existing subkeys within %1?": the audit
  replace check box needs `SI_RESET_SACL_TREE`, which BWC does not offer, because the oracle Advanced window has no audit
  replace check box.
- 7017 is shown (section 27), and 7050 to 7052 and 7070 to 7076 are shown (section 33).

## 37. Auditing without SeSecurityPrivilege

Failure: the SACL is dropped silently when the user has no `SeSecurityPrivilege`, or the editor crashes.

`GetSecurity` returns the HRESULT of the failed read for a request that includes the SACL. It does not retry without it,
and it logs `Registry permissions could not read the security descriptor (requested 0x00000008, Win32 error 5)`. Measured:
the registry answers `ERROR_ACCESS_DENIED` (5) here, not `ERROR_PRIVILEGE_NOT_HELD` (1314), because the key is opened for
`READ_CONTROL` only and the SACL needs `ACCESS_SYSTEM_SECURITY`.

Test: `Permissions_AuditingTabWithoutSecurityPrivilegeShowsTheSystemState` (unelevated; Inconclusive when elevated). It
opens Advanced, clicks the "Auditing" tab, records the visible text of the tab or of the message box the system shows
(note `permissions.audit.state` and a screenshot), checks that the Advanced window is still open and the app responds,
and checks that the tab shows the system text "You do not have permission to view or edit this object's audit settings."
(check `permissions.audit.no-permission-text`; measured, passes). The app log lines are recorded as a note. It never presses
a Continue button, because that asks for elevation.
Unreachable: the SACL write error. aclui sends no SACL it could not read, so an unelevated session cannot reach the write
path. The engine refuses a SACL on propagation (section 22), tested in `PropagationRefusesSaclBeforeAnyChange`.

## 38. Effective access

Classic's Advanced window has the Effective Access page ("View effective access" in the oracle). Two defects kept it away
from BWC:
- `IEffectivePermission` was declared with IID `3853DC76-9F35-407c-88A1-D19EFCCAB3A3`, written from memory. `aclui.h` (Windows
  SDK 10.0.26100.0) gives `3853DC76-9F35-407c-88A1-D19344365FBC`. aclui's `QueryInterface` for the real IID failed, so the
  page never existed. Fixed.
- `SI_EDIT_EFFECTIVE` (`0x00020000`) was not set. Added to `GetObjectInformation`. `SI_VIEW_ONLY` is `0x00400000`; it is not
  used, because the editor must stay editable.

`ISecurityObjectTypeInfo` and `IEffectivePermission2` are not needed: with the flag and the right IID the Advanced window shows
the classic control set (`permissions.oracle.advanced.controls` passed, run 20261115T202755Z). `GetEffectivePermission`
computes the mask from the DACL in order, counting the owner's READ_CONTROL and WRITE_DAC, entries for the SID and for
Everyone, and the current user's groups. It is a managed approximation of what `AuthzAccessCheck` returns; groups of a
SID other than the current user are not resolved.

## 39. Elevated tests

Three tests need an administrator token and are tagged `TestCategory("Elevated")`. They compile in the normal build,
and they report Inconclusive when the process is not elevated, so `scripts/test-e2e.js` never runs them as failures:

- `Permissions_ElevatedAddAndRemoveAudit` (E2E): adds and removes an audit entry on a sandbox key (SeSecurityPrivilege).
- `Permissions_ElevatedOwnerToAdministratorsAndBack` (E2E): owner to Administrators and back (SeRestore and SeTakeOwnership).
- `PropagationOverAnAdministratorsOwnedChild` (registry tests): a child owned by Administrators with an empty DACL. The
  guarded sandbox writer refuses the propagation and changes no key; a writer that follows links, as shipping does,
  changes the child and its sibling, because the elevated token holds the owner. Formerly
  `PropagationContinuesPastAChildOwnedByAdministrators`.

They were compiled but not run in this change, because the elevated runner is started by the user.

Cleanup of the Administrators-owned child (defect in the test, found in the elevated run of 2026-11-30 at e6854ad).
The test gave `Tree\A` the owner Administrators and an empty DACL, then put the owner back in `finally` through
`RegistryWriter.SetKeySecurity`. The sandbox policy rejects links, so the guarded open asks for query and enumerate
rights on the final key as well as `WRITE_OWNER`. An empty DACL grants neither, so the owner restore failed with
Win32 error 5. That exception replaced the test's own result. The run tree was still removed. Required: the cleanup must not need
any right that the empty DACL refuses, and a cleanup failure must not hide the test result. The owner restore is
removed. `SandboxRunCleanup.RemoveRunTree` opens each child with `WRITE_DAC` alone and does not follow links. The
elevated token holds Administrators, the owner, so that open succeeds. The cleanup then grants the current user full
control and deletes the tree.

With the cleanup fixed, the hidden result showed a second test defect. The propagation ran through the sandbox policy,
which sets `RejectsSymbolicLinks`. Before any key changes, that policy walks the subtree to look for links. It cannot
open the Administrators-owned child, so it refuses the whole propagation with Win32 error 5. That refusal is correct:
a subtree that cannot be inspected is not proved free of links, and no key changes. But it is not the behavior the test
was written for. The shipping policy does not reject links (`ShippingAssemblyTests`), so the shipping propagation
skips that check. A writer with the sandbox's path checks that follows links showed the third defect, in the test's
premise. The child is owned by Administrators, the elevated token holds Administrators, and the owner always gets
`WRITE_DAC`. The shipping walk changed the child, so the partial failure the test named never happens under the
elevation that the test needs to set that owner. Required: the test asserts what happens. The guarded sandbox writer
refuses with error 5 and leaves the sibling's DACL unchanged. The writer that follows links changes the child and the
sibling, each to the one inherited entry. The test is renamed `PropagationOverAnAdministratorsOwnedChild`. A failed
subkey in a DACL propagation has an unelevated proof, `PropagationContinuesPastAChildThatRefusesWriteDac`, described
below. Owner recursion keeps its unelevated proof, `OwnerRecursionContinuesPastADeniedChild`. The run tree is made by the
test and holds no links. Proof: the elevated registry run reports the test as passed, and no `propagation-*` key is left
under `HKCU\Software\BWC-E2E`.

`PropagationContinuesPastAChildThatRefusesWriteDac` (unelevated; it reports Inconclusive when elevated, because an
elevated token holds the owner's override). The run tree `Tree` has two children, `A` (no children) and `C`. `Tree\A` is
owned by the current user and has the protected DACL `D:P(D;;WD;;;<user>)(A;;KR;;;OW)(A;;KA;;;<user>)`. The explicit
deny removes `WRITE_DAC` from the user, and the OWNER RIGHTS allow removes the owner's implicit `WRITE_DAC`. Read and
full control remain, so the walk can list and open `A`. Propagating an unprotected parent DACL from `Tree` must record
exactly one failure, `Tree\A` with error 5, must give `Tree\C` its one inherited entry, and must leave `A`'s DACL as it
was. The cleanup deletes `A` first, because `SandboxRunCleanup.RemoveRunTree` opens each child with `WRITE_DAC` and the
deny refuses that open. The deletion needs only `DELETE`, which the full-control allow grants. Ways this test can fail:

- The owner still gets `WRITE_DAC` on `A`: the walk changes `A`, records no failure, and the walk-exception assertion fails.
- The link pre-check refuses the walk before any key changes: the test sees a `RegistryOperationException` instead of
  `RegistrySecurityWalkException`, and `C` is unchanged.
- The walk stops at `A` instead of continuing: `C` keeps its explicit entry and the count assertion on `C` fails.
- The failure is recorded on the wrong key (`Tree` or `C`) or with the wrong code: the path or error assertion fails.
- `A` changes despite the refusal: the SDDL before and after the propagation differs.
- The cleanup does not remove `A`, or the run cleanup throws on `A`: the run tree stays under `HKCU\Software\BWC-E2E`
  (the grep check finds it), or the cleanup error is reported.
- A cleanup exception replaces the test's own failure: the test records cleanup errors only when its body has already
  failed, and then it keeps the body's exception. A cleanup error after a passing body is reported as the test's failure.

## 40. Apply drops the inherited entries of a key (defect, fixed in 0.1.2)

Evidence, from `Permissions_AllowBoxChangeAppliesAndRestores` (run 20261115T101414Z), recorded by the check
`permissions.allow.sddl`. Before Apply the DACL is `D:AI(A;;KR;;;WD)(A;OICIID;KA;;;<user>)(A;OICIID;KA;;;SY)(A;OICIID;KA;;;BA)(A;OICIID;KR;;;RC)`.
After Apply it is `D:AI(A;;KR;;;WD)`. Every inherited entry (`ID` flag) is gone, including the current user's own
Full Control. This shipped in 0.1.1.

Cause: the dialog's root write goes through `RegistryWriter.SetKeySecurity`, which calls `RegSetKeySecurity` with the
descriptor aclui returns. aclui returns only the explicit entries (plus `SE_DACL_AUTO_INHERIT_REQ`). `RegSetKeySecurity`
stores the descriptor as given and does not derive inherited entries from the parent, so the inherited entries are lost.

Failure modes the fix has to cover (each has an engine test in `RegistrySecurityPropagationTests`):

- Unprotected DACL write (`DACL` with `UNPROTECTED_DACL`, or a descriptor with `SE_DACL_AUTO_INHERIT_REQ`, which is what
  aclui sends on Apply): the stored DACL must be the explicit entries of the request followed by the entries inherited from
  the parent (the rules of section 18). The parent's DACL is read at write time, so a parent change between dialog open and
  Apply is honored. Measured: aclui's Apply arrives as information `0x4` (DACL only) with the descriptor `D:ARAI(...)`, so the
  auto-inherit bit, not the `UNPROTECTED` flag, is what identifies it.
- Protected DACL write (`DACL | PROTECTED_DACL`, or a descriptor with `SE_DACL_PROTECTED` and no `UNPROTECTED_DACL`): the stored DACL
  is exactly what aclui sent, with no inherited entries. The protected flag is kept.
- A request that carries entries already marked `INHERITED_ACE`: they are stale copies from the time the dialog opened,
  so they are dropped and recomputed from the parent. They are never stored twice.
- A key with no parent (a hive root): there is nothing to inherit, and the request is stored as given.
- The parent cannot be read (`READ_CONTROL` denied): the write fails with the native error. It never falls back to the
  explicit-only write, because that is the defect. No automated test: the owner of a sandbox parent always holds
  `READ_CONTROL`.
- A DACL write with neither the unprotected flag nor the auto-inherit bit is stored as given. The engine's own setup,
  recovery and copy writes (`RemoteCopy` writes a descriptor read from another key) rely on this.
  Test: `PlainDaclWriteIsStoredAsGiven`. Writes that do not touch the DACL (owner, group, SACL only) are unchanged.
- Remote keys use the same merge, through the remote handle for the key and its parent.
- Propagation (section 15) is unchanged: the root write now also merges, and the children are then recomputed.

Why a managed merge and not `SetSecurityInfo(SE_REGISTRY_KEY)` or `CreatePrivateObjectSecurityEx`: `SetSecurityInfo` is a
second native write path that the write policy and the remote handles do not cover, and `CreatePrivateObjectSecurityEx`
needs an object-type mapping and a token. The managed merge reuses `RegistrySecurityInheritance` (section 18), is tested
on its own, and works on a remote handle.

The E2E `Permissions_AllowBoxChangeAppliesAndRestores` checks that the user's own allow rules are the same after Apply
(`permissions.allow.user-entries-kept`) and that the Everyone Read toggle took effect (`permissions.allow.dacl-changed`).
It restores the original DACL in its finally block.

Everyone Read toggle (`permissions.allow.dacl-changed`). With the fix the user's entries survive (`user-entries-kept` passes,
run 20261115T202755Z). The toggle did not take effect at first. Cause: with the 13-row layout, Read (`KEY_READ`) overlapped Query Value, Enumerate
and Notify, so clearing "Allow Read" left the other rows checked and the Everyone Read entry stayed in the request
(`D:ARAI(A;;KR;;;WD)`). On the two-row layout of section 32 Read is one row. Status: fixed and measured, `dacl-changed` and
`user-entries-kept` pass (run 20261115T221624Z). The sheet now also presents the inherited marks (section 41), so aclui
sends only the explicit entries and the merge here puts the parent's entries back without duplicates.

## 41. The registry stores no inherited marks, so aclui sees every entry as explicit

Evidence: run 20261115T213929Z and a raw probe. The sheet matched classic except one control, the Allow Read check box of
the selected entry (RESTRICTED), which was enabled in BWC and disabled in classic. The Advanced window showed
"Inherited from: None" where classic shows `CURRENT_USER\Software` (`docs/parity/oracle/permissions-inherit.json`).

Cause: `RegGetKeySecurity` returns the entries a key inherited as plain copies (ACE flags 0x03, no `INHERITED_ACE`, no
`SE_DACL_AUTO_INHERITED`). The system security API that classic uses (and .NET `GetAccessControl`) recomputes the marks
(`OICIID`). BWC passed the raw descriptor to aclui, which then treated every entry as explicit: no "Inherited from" text,
the check boxes of inherited entries stayed enabled, and Apply sent all four entries as explicit.

Failure modes of the fix (`RegistrySecurityPresentation.MarkInheritedEntries`, used by `GetSecurity`, plus
`ISecurityObjectTypeInfo::GetInheritSource` in `RegistryKeySecurityInformation.Effective.cs`):
- An entry is marked only when it equals an entry the parent passes down (type, trustee, mask, flags without
  `INHERITED_ACE`). Each parent entry marks at most one key entry, so two identical explicit entries are not both marked.
- A protected DACL is returned unchanged. A key whose DACL has no match is returned unchanged, without the auto-inherit bit.
- A parent that cannot be read (`READ_CONTROL` denied) leaves the descriptor as stored. The sheet still opens.
- `GetInheritSource` returns one `INHERITED_FROM` per entry, in order, in one `LocalAlloc` block that aclui frees. An
  explicit entry has gap 0 and no name. The source of an inherited entry is the nearest ancestor that holds the same entry
  as an explicit one; when none does, the parent is named (gap 1). The name is the root without `HKEY_` and the path.
- Any failure there returns `E_FAIL` and aclui shows "None". It never throws into aclui.
- Apply still sends only explicit entries; the engine merge of section 40 puts the parent's entries back.
Test: `permissions.oracle.sheet.controls` (control states, selected entry as in the oracle) and `permissions.inherit.source`
(the Advanced window shows `CURRENT_USER\Software`) in `Permissions_SheetMatchesClassicOracle`. Both pass.

## 42. Audit findings (inherited marks, creator entries, order, access mask, privileges, aclui contracts)

Each item names the failure first. Items marked "measured" were confirmed on this machine before the fix.

A. Inherited entries stored twice. Failure: `RegGetKeySecurity` returns the entries a key inherited as plain copies (flags
0x03, no `INHERITED_ACE`, no `SE_DACL_AUTO_INHERITED`; measured with a raw probe), so aclui sent them back as explicit and
the merge of section 40 appended the parent's set again: every inherited entry stored twice, once explicit and frozen. Fix
(section 41): the dialog presents the marks, `MarkInheritedEntries` matches an entry to an entry of the inherited set by type,
trustee, mask after generic mapping and flags without `INHERITED_ACE`, and sets `SE_DACL_AUTO_INHERITED`. It works on remote
handles because it only uses descriptors. The matching covers both forms of a creator entry (item B). Test (engine, written
before the code): `ApplyOfThePresentedDescriptorStoresNoDuplicates` reads a freshly created key, marks it, sends only the
explicit entries with `SE_DACL_AUTO_INHERIT_REQ`, and expects the stored DACL to equal the parent's inherited set with no
explicit copies. E2E: `permissions.allow.user-entries-kept`.

B. CREATOR OWNER (S-1-3-0) and CREATOR GROUP (S-1-3-1). Failure: `InheritedAcl` copied `(A;CIIO;GA;;;CO)` as
`(A;CIID;GA;;;CO)`: the creator SID is never replaced by the child's owner, and the copy is no longer inherit-only. Windows
gives a container child two entries: an effective entry `(A;ID;<mask mapped to key rights>;;;<child owner>)` (group for CG),
with no inheritance flags, and the inheritable copy `(A;CIIOID;GA;;;CO)` that keeps the original `CI`/`OI` and adds
`INHERIT_ONLY`. With `NO_PROPAGATE_INHERIT_ACE` only the effective entry is produced. Fix: `InheritedAcl` takes the child's
owner and group; the merge, `ComputeChildDescriptor` (propagation) and the marking use the same list. If the child owner is
unknown the creator entry is copied as it was (still inherit-only). Tests (engine): `InheritedEntriesReplaceCreatorOwner`,
`PropagationReplacesCreatorOwner`.

C. Order. Failure: the editor ran the owner walk before the DACL propagation although the comment says the owner goes
last; an owner that is not the current user removes the user's implicit `WRITE_DAC`, so the propagation then fails. Fix:
root DACL and group, then the propagation, then the owner walk. Covered by the engine tests of section 35 and the elevated
owner test. That order is right only for another owner. The engine chooses it since section 47.

D. Access mask. Failure: `SetKeySecurity` always opened with `WRITE_DAC | READ_CONTROL`, so taking ownership of a key that
grants only `WRITE_OWNER` failed on the open. Fix: Owner or Group asks `WRITE_OWNER`, Dacl asks `WRITE_DAC`, Sacl asks
`ACCESS_SYSTEM_SECURITY`; nothing else. The merge reads the parent with its own `READ_CONTROL` handle. Test (engine):
`OwnerChangeNeedsOnlyWriteOwner`, a key whose DACL grants the user only `WRITE_OWNER`.

E. Privileges. Failure: SACL access and take-ownership failed for a token that holds `SeSecurityPrivilege` or
`SeTakeOwnershipPrivilege` but has it disabled. Fix: `OptionalPrivilegeScope` enables the privileges the token already has
for the one call (SACL read or write: `SeSecurityPrivilege`; owner: `SeTakeOwnershipPrivilege`) and restores each to its
previous state in `Dispose`. A privilege the token lacks is skipped: nothing is added or elevated and no prompt is shown. The
SACL read opens with `ACCESS_SYSTEM_SECURITY`. Unelevated the open fails with 5 (section 37). E2E: `permissions.audit.*`.

F. Effective access. Failure: `EffectiveMask` counted `INHERIT_ONLY_ACE` entries, which do not apply to the key itself (the
creator entry of item B is one). Fix: skip them. E2E: the Effective Access controls stay green.

G. `GetEffectivePermission`. aclui frees the granted-access list with `LocalFree`, so `AllocCoTaskMem` was a mismatch. The
`OBJECT_TYPE_LIST` was allocated on every call, never freed, and its object type was NULL. Fix: the granted-access list comes
from `LocalAlloc`; the object type list is one static block that points at a static zero GUID and is never freed.

H. Control bits. Failure: a merged or propagated descriptor lacked `SE_DACL_AUTO_INHERIT_REQ | SE_DACL_AUTO_INHERITED`, and
the `ProtectedDacl` / `UnprotectedDacl` information bits did not change `SE_DACL_PROTECTED` in the stored descriptor.
Fix: merge results and child descriptors carry both bits; `ProtectedDacl` sets and `UnprotectedDacl` clears the protected bit.
Tests (engine): `MergeResultCarriesTheAutoInheritBits`, `UnprotectedInformationClearsTheProtectedBit`,
`ProtectedInformationSetsTheProtectedBit`.

I. Message box owner. Failure: the Replace confirmation was owned by the main window while the aclui dialog was active, so it
could appear behind the editor. Fix: it is owned by the active window of the UI thread (the aclui dialog), or by the last
active window of the editor if there is none.

J. `EditSecurity` returns a `BOOL`, not an `HRESULT`. Failure: the zero return (failure) was read as success and the error
path in `HiveRemoteCommands` was dead. Fix: the import returns `bool` with `SetLastError`; `Show` returns `0` on success
and `HRESULT_FROM_WIN32(error)` on failure.

K. Owner recursion test. The auditor's screenshots predate the picker step. The check box "Replace owner on subcontainers and
objects" does appear once the owner was chosen in the picker, even for the same user (measured: `permissions.owner.recurse-checked`
and `recurse-sent` pass in run 20261115T221624Z), so the unelevated GUI test stays. `SetCheckBox` now reports "not found"
separately from "not checked" in the check note. The engine keeps the unelevated `SetKeyOwnerTree` coverage.

L. Test restores. `SetSecurityDescriptorBinaryForm` with the full descriptor includes the SACL and fails unelevated: the
restores use `AccessControlSections.Access`. `RestoreOwner` and the elevated owner restore open the key with the rights that
`SetAccessControl` needs (`ReadWriteSubTree`, plus `TakeOwnership` where the owner is set).

Open. Entries on the basic page carry no `CONTAINER_INHERIT_ACE` in `AccessRights`. The oracle does not record what classic
sets for a principal added from the basic page, so this is not changed. Run the Add flow in classic and record the ACE flags
before changing it.

## 43. Permission prompts 7013 to 7018 and effective access (S1b, BEH-026)

Each classic string id is either shown on the page that shows it, or declared here with the measured
reason it is not shown. The measured classic texts are in `docs/parity/oracle/local/security-text.json`
(the sheet and the Advanced window, cancelled, unelevated). The string texts are in
`docs/parity/oracle/regedit-resources.md` (oracle 7013 to 7018).

Failure modes this section covers:

- A classic string that no measured classic control shows is added to BWC as a visible label. BWC then
  shows a control that classic does not. Rule: a string is shown only when a measured classic control has
  the same text.
- A prompt that aclui already shows is duplicated by a BWC-owned prompt. The Advanced check box and the
  Special permissions labels are aclui controls, so a second label would show the same thing twice.
- A propagation option is offered that the engine cannot honor. The audit replace check box needs
  `SI_RESET_SACL_TREE`; with it, aclui sends a SACL change that the engine refuses (section 22).
- Effective access is missing or answers the wrong SID (section 38), or the E2E test reads a page that
  is not the Effective Access page.

Declarations (`Resources.resw` holds none of these texts, because BWC never shows them):

- 7013 "Special Access..." (MSG-174, declared). Not on the measured sheet or the Advanced window. aclui
  draws "Special permissions" from its own resources (control text "Special permissions", measured on the
  sheet, and "Allow Special permissions" and "Deny Special permissions"). BWC shows the same aclui controls
  (`GetAccessRights`, section 32), so the text is not duplicated.
- 7015 "R&eplace Permission on Existing Subkeys" (MSG-176, declared). The classic check box on the Advanced
  window is aclui's own text, "Replace all child object permission entries with inheritable permission
  entries from this object" (measured). BWC shows that same check box (section 16). 7015 is not shown by
  classic on any measured page, so BWC does not show it either.
- 7016 "Audit Permission on Existing Subkeys" (MSG-177, declared) and 7018 "Do you want to audit all existing
  subkeys within %1?" (MSG-179, declared). Both belong to an audit replace check box and its question. That
  check box needs `SI_RESET_SACL_TREE`, and BWC does not set it: the engine refuses SACL propagation
  (section 22), so the check box would change nothing. The Auditing tab cannot be read unelevated (section
  37), so the classic text for this check box was not measured. Test that the refusal holds:
  `PropagationRefusesSaclBeforeAnyChange`. The elevated classic text is open until an elevated oracle run.
- 7014 "Registry &Key" (MSG-175, open). It is the apply-to name on the Permission Entry page. That page is
  reached through Add or Edit, and the oracle captures only the sheet and the Advanced window. No measured
  classic control shows the text, so this row stays a gap. It is tied to the open item of section 42.
- 7017 "Do you want to replace the permission on all existing subkeys within %1?" is shown (MSG-178,
  section 27).

Effective access (BEH-026):

- `SI_EDIT_EFFECTIVE` (`0x00020000`) is set in `GetObjectInformation` (section 38), and `IEffectivePermission` is
  answered by `RegistryPermissionsDialog.GetEffectivePermission`. The E2E test
  `Permissions_EffectiveAccessShowsResultsForTheCurrentUser` (unelevated, cancel only) opens Advanced on a sandbox key,
  selects the Effective Access tab, picks the current user with "Select a user" (the same picker the owner test uses),
  clicks "View effective access", and checks three things: the user is named in the User/ Group field, at least one
  Effective access row reads "Allowed", and the tab and the button were found (their checks come first).
- Failure: the flag is cleared, so the Effective Access tab has no "View effective access" control. The test fails at the
  button check, and the note lists the controls it found.
- Failure: the page names another user, or no user. The test fails at the user check.
- Failure: the page has no Allowed row. The sandbox key grants the current user at least one right through the entries
  it inherits from `HKCU\Software` (on the test machine, Full Control), so an empty result means the page did not answer.
- Failure: the picker does not take the current user. The picker code of the owner test reports the cause in its notes.
- Failure: UIA cannot reach the page. The test then fails at the first check it cannot make; it is not reported as a
  pass. The engine call (IEffectivePermission) lives in `RegistryKeySecurityInformation.Effective.cs`, which the test projects cannot
  reference, so the proof of that call is this E2E test and the review of section 38.
- Limit: the mask BWC computes comes from the DACL. It does not resolve groups of SIDs other than the current user
  (section 38), so the check covers the current user only.

## 44. Subkey names with a NUL in a security walk (R7)

The registry can hold a subkey whose name has an embedded NUL. `EnumerateSubKeyNames` returns it, and
`RegistryPath.AppendEnumeratedName` refuses it with `ArgumentException`. The propagation walk and the
owner walk built the child path before their `try`, so the exception aborted the walk with the keys
after that child unchanged. Intended behavior: the child path is built inside the guarded part, the
key is recorded as a failure with error 123 (`ERROR_INVALID_NAME`), and the walk goes on with its
siblings. The walk then throws `RegistrySecurityWalkException`, which lists the failure, so the
result is not reported as complete. The keys that changed keep their new descriptor, as in section 33.

| Way it could fail | Expected behavior |
| --- | --- |
| A NUL-named child aborts propagation, and its later siblings keep the old DACL | The child is listed with error 123, the siblings are changed, and the exception lists the child |
| A NUL-named child aborts the owner walk | The same as propagation, for the owner |
| The failure is reported as an `ArgumentException` | It is a `RegistryOperationException` with error 123 and the parent path |
| The walk is reported as complete when a child was skipped | `RegistrySecurityWalkException` is thrown after the walk |

Tests: `PropagationRecordsAnInvalidNameAndGoesOn` and `OwnerWalkRecordsAnInvalidNameAndGoesOn` in
`RegistryDotNamedKeyTests`, with the NUL-named key created by `RegistryLinkFixture.CreateKeyWithCountedName`
(the native `NtCreateKey` takes a counted name, and the managed API does not).

## 45. Descriptor size between the two reads (R8)

`ReadSecurityDescriptor` asks for the size, then reads into a buffer of that size. The second call can
return a smaller descriptor when the key's security changed between the calls, and the second call
reports the size it used. Before this change the reader returned the whole buffer, so the result had
trailing bytes that the declared length did not cover, and the self-relative check failed on a key that
was valid. Intended behavior: the descriptor is the first `size` bytes that the second call returned,
and the declared length must match that count. The size comes from the call's `ref` argument, as
`RegistryReader.GetKeySecurity` does. The read takes its native call as
a delegate, so `ReadSecurityDescriptorReturnsTheSizeTheSecondCallReported` can make the second call
report a smaller size without a real key. Test: `ReadSecurityDescriptorReturnsTheSizeTheSecondCallReported`.

## 46. A permission change reaches the subkeys that exist (P1)

Failure: only the selected key changed. A new entry for "This key and subkeys" did not reach the existing subkeys, and a
removed entry stayed on every subkey that had inherited it, so access that was taken away for a branch was still there
below its first key. No message said so. Measured in classic Registry Editor (two equal trees, an inheritable entry removed
from the parent with OK): the subkeys follow the parent. `SetSecurityInfo` does the same.

`ApplyKeySecurity` writes the key and then walks its subkeys. In each subkey the inherited part is computed again from the
parent, and the entries that belong to the subkey itself stay as they are.

| Way it could fail | Intended behavior | Test |
| --- | --- | --- |
| A new inheritable entry stays on the selected key | Each unprotected subkey gets it, marked as inherited | `ApplyMatchesTheSystemSecurityApi` |
| A removed entry stays on the subkeys | It is removed from each unprotected subkey | same |
| The registry stores the inherited entries of a new key without marks (section 41), so the walk takes them for the key's own entries: a removed entry stays, a kept one is stored twice | In a DACL that is not marked as auto-inherited, an entry that equals one the old parent passed down counts as inherited. Each entry of the parent takes one entry of the subkey | same |
| The old DACL of the selected key cannot be read | The new one is compared instead, so no entry is stored twice | `SubkeyEntriesAreNotDoubledWhenTheOldParentIsUnknown` |
| The subkey has an own entry that equals an inherited one, and is marked as auto-inherited | Only the marked one is replaced | `ApplyMatchesTheSystemSecurityApi` |
| An own entry of a subkey is lost, or moves behind the inherited ones | Own entries keep their order and come first | same |
| A protected subkey changes, or a key below it | The walk stops at a protected subkey | same |
| A subkey with no DACL at all (full access for everyone) gets an empty one | It is left alone, with its subkeys | `SubkeyWithoutADaclIsLeftAlone` |
| CREATOR OWNER and CREATOR GROUP entries | As in section 42 item B, with the owner and group of each subkey | `ApplyMatchesTheSystemSecurityApi` |
| An entry with generic rights (`HKLM\SOFTWARE\Classes` has them for all subkeys). Windows stores two entries for it on a new subkey: one for the subkey itself with the rights of a key, and one for the keys below with the generic rights. A walk that expects one entry takes both for the subkey's own, so a removed entry stays | The inherited entries have the same two parts | `ApplyMatchesTheSystemSecurityApi` |
| An entry for CREATOR OWNER has a condition, and the entry made from it for the owner has none, so it gives more access than the parent says | The condition is copied | `ConditionOfACreatorEntryIsKept` |
| An entry for the direct subkeys only (`NP`) reaches the next level, or a removed one stays there | It ends at the first level | same |
| Inheritance is switched off for the selected key, with a copy or without | The subkeys follow what the key passes down afterwards | same |
| The new entries take away the right to list a subkey | The names are listed before the subkey changes | `ApplyReachesTheKeysBelowASubkeyThatLosesTheListRight` |
| One subkey refuses the change | It is listed in `RegistrySecurityWalkException`, the keys below it are left alone, because they inherit from it, and the walk goes on | `ApplyReportsTheSubkeyThatRefusesTheChange` |
| A subkey that cannot be read is reported although nothing the parent passes down has changed | It is not reported | `ApplyThatPassesNothingDownWritesNoSubkey` |
| Every subkey is written although its entries stay the same | A subkey is written only when an entry changes. The marks alone are no reason, because the editor adds them (section 41) | same |
| A leftover entry of an older version stays for ever | The walk reads every subkey, also when the parent passes down the same entries, so a marked entry that the parent no longer has is removed | `ApplyRemovesALeftoverInheritedEntry` |
| The walk follows a link out of the branch | Section L of `registry-writer.md` | `SecurityWalksDoNotFollowLinks` |
| Cancel in the middle | The keys that changed stay changed. `OperationCanceledException` | `ApplyCanBeCancelledBetweenSubkeys` |
| A name that the path cannot hold | As in section 44 | tests of section 44 |
| Audit entries: the same faults, and a subkey without an audit list does not get one | The same walk over the SACL, also when both lists change in one call | `AuditEntriesFollowTheParent`; the registry part needs administrator rights: `ApplyPassesAuditEntriesDown` |
| The walk is slow for a large branch | One open and one read for each subkey. Progress is reported after each changed key, and the walk runs on the caller's worker thread | measured by hand on 4000 subkeys: 0.6 to 0.9 s when each one changes, 0.3 s when none does |

Difference from `SetSecurityInfo`: when the parent passes the same right down twice, for example to Administrators and, through
CREATOR OWNER, to a key that Administrators own, `SetSecurityInfo` leaves out the part of the later entry that an earlier one
gives already. The engine writes both entries in full, as Windows does when it creates a key. The access is the same.
`ApplyMatchesTheSystemSecurityApi` compares the lists without such repeats.

Open: the editor shows the inherited audit entries of a key without marks, because `MarkInheritedEntries` covers the DACL
only. An audit change on a subkey then stores them as its own entries, as before.

`MarkInheritedEntries` had the same doubling fault in the other direction: with one marked and one own entry that are equal,
it marked the own entry as well, and the next change dropped it. An entry that is marked already now takes its place first.
Test: `MarkingKeepsAnOwnEntryNextToAnEqualInheritedOne`.

## 47. Owner and permissions in one change

Failure, first form: with "Replace owner on subcontainers and objects" and "Replace all child object permission entries", the
owner is written last. When one subkey refuses the new permissions, the walk throws before the owner walk, so no key gets
the new owner, and the ownership is what would have made the change possible. Second form: the owner and one new entry, no
check boxes, on a key that refuses `WRITE_DAC`. Both rights are asked for in one open. The take-ownership privilege gives
only the first, so the open fails with error 5.

Measured with `Permissions_OwnerAndReplaceReachASubkeyThatRefusedThePermissions` on Windows 11 (the calls are in the run
artifact): with a new owner and both boxes, aclui sends two calls, the owner first and then the permissions. The first call
opens each key with `WRITE_OWNER` alone, and the second one finds the user as the owner. So the first form does not come from
this window on that Windows version. The second form was not run; with two calls it cannot happen either. The order in the
engine counts for a caller that sends both parts at once.

Two limits stay, because the first call cannot know that a second one follows. Both are read in the code. The write policy
of the test build refuses a branch that it cannot list, so no app test reaches the first one.

- A subkey that the user cannot list ends the owner walk below it. The first call then fails, and the message names that
  subkey. The new owner is written on it, so the user can go on with the permissions box alone, and with the owner box after
  that. The engine does both in one walk only when one call has both parts.
- The ownership goes to somebody else, and only the ownership gave the user `WRITE_DAC`. The second call is refused then,
  and the message says so. The new owner stays.

| Way it could fail | Intended behavior | Test |
| --- | --- | --- |
| The user takes the ownership, and the permissions are written first | On each key the owner is written alone and first when the new owner is the user or an enabled group of the token. Then the rest | `TakingOwnershipComesBeforeThePermissions` (administrator rights) |
| The user takes over a branch where no key can be listed. An owner walk before the permissions ends at the first key | One walk does both: owner, permissions, list of the subkeys, for one key after the other | same |
| The permission walk ends at a protected key or at a refusal, and the keys below keep their old owner | The owner walk goes on below that key | `OwnerWalkGoesOnBelowASubkeyThatRefuses` |
| A subkey refuses `WRITE_DAC` to the user, also as its owner (an OWNER RIGHTS entry) | The new owner comes first. Windows switches OWNER RIGHTS entries off when the owner is written, so the owner has `WRITE_DAC` and the subkey gets the permissions | `TakingOwnershipOpensASubkeyThatRefusedThePermissions` |
| The ownership goes to somebody else first, and the user loses `WRITE_DAC` | For any other owner the order stays: permissions, walk, owner | `ApplyWritesAForeignOwnerLast` (administrator rights) |
| A subkey refuses one part, and the other part is skipped for all keys | Both parts always run. The failures are joined, one for each key | `OwnerWalkGoesOnBelowASubkeyThatRefuses` |
| A group in the token that is not enabled counts as the user (Administrators without elevation) | It does not count | reviewed, `WindowsPrincipal.IsInRole` checks the enabled groups |
| The owner is written and the permissions then fail on the selected key | The error is reported. The new owner stays, because putting it back could fail as well | not tested |

## 48. The editor applies a change to the subkeys

Failure: the editor wrote the selected key with the call for one key and only walked the subkeys for the two "Replace" boxes, so
the engine part of section 46 did not reach the user. The editor now makes one call for every change, `ApplyKeySecurity`.
The two boxes are its options. Because that call visits every subkey, each change can take long and can end with subkeys that
refused.

| Way it could fail | Intended behavior | Test |
| --- | --- | --- |
| An entry changed with Apply stays on the existing subkeys | The subkey follows, also through a remote connection | `Permissions_AllowBoxChangeAppliesAndRestores`, `Permissions_RemoteKeyApplyChangesTheDaclThroughTheConnection` |
| A large branch looks like a hang | After 400 ms a small window names the key that was changed last and the number of keys | `Permissions_LongChangeShowsProgressAndCanBeCancelled` |
| The window flashes for a small change | A change that ends earlier shows none | `Permissions_AllowBoxChangeAppliesAndRestores` runs without one, reviewed |
| The change cannot be stopped, or only with the mouse | Cancel, Escape and Enter stop it before the next key | `Permissions_LongChangeShowsProgressAndCanBeCancelled` |
| After Cancel the user takes the old state for granted | A message says how many keys have the new permissions already | same |
| Cancel comes after the last key | The change is complete and is reported as such | reviewed: only an `OperationCanceledException` counts as cancelled |
| Subkeys refuse, and the message does not say which | The classic text of section 33, then the names of the first ten subkeys and the number of the others | `Permissions_RefusedSubkeyIsNamed` |
| The message comes after the editor closed, when the user cannot tell which change it is about | It comes when the change ends, over the window that asked for it | same |
| aclui shows its own message for the same failure as well | `SetSecurity` returns `S_FALSE`. aclui then stays open and shows nothing | same |
| The user answers No to the question of section 27, and aclui reports an error | Also `S_FALSE`: nothing was written, nothing is reported | `Permissions_AdvancedReplaceChildEntriesGivesChildrenOnlyInheritedEntries` answers No first |
| The user clicks in the editor while the change runs, and it closes under the call | Input waits in the queue until the progress window opens. That window disables the editor window | reviewed |
| The progress window cannot be created | The change goes on without it. The failure is logged | not tested |
| Registry Editor is not the active application when the change starts, so there is no active window to own the message | The last active window of the editor owns it | not tested |

## 49. Keys under HKEY_CLASSES_ROOT (P1)

`HKEY_CLASSES_ROOT` is not stored. It is a view of two hives: the classes of the user (`HKEY_CURRENT_USER\Software\Classes`)
and those of the computer (`HKEY_LOCAL_MACHINE\Software\Classes`). A key that both have opens as the key of the user, but its
list of subkeys has the names of both, and a name that only the computer has opens as the key of the computer.

Failure: the walk of section 46 listed the subkeys through the view and took all of them for children of the key it had just
written. Apply on `HKEY_CLASSES_ROOT\CLSID` with administrator rights took the entries that the classes of the computer inherit,
Read for Users among them, away from every key there that is not protected, and gave the user Full Control. Without
administrator rights each Apply ended with a list of keys that refused. The parent had the same fault without any walk: the
parent of a key that only the computer has was read through the view, which can give the key of the user. This was read in the
code and measured with read calls. The write itself was not run.

The rule: before the write policy is asked and before anything is written, the path is replaced by the path of the stored key, and
the whole change runs there: the list of the subkeys, each open, each write, and the read of the parent.

- The user has the key: `HKEY_CURRENT_USER\Software\Classes\<rest>`.
- Else: `HKEY_LOCAL_MACHINE\Software\Classes\<rest>`.
- `HKEY_CLASSES_ROOT` itself: `HKEY_LOCAL_MACHINE\Software\Classes`.

Measured on Windows 11 with read calls only: the 215104 keys that the view lists were opened through the view and by this rule, and
`NtQueryKey` with `KeyNameInformation` gave the same name for both, except for 3 keys that refused both opens with error 5.
`NtQueryKey` alone was not chosen. It needs a key that can be opened, so a key that gives the user no right, which is the case
for taking the ownership, has no answer. For a link it gives the name of the target, and it gives native names that have to be
translated back (`\REGISTRY\USER\<sid>_Classes`).

| Way it could fail | Intended behavior | Test |
| --- | --- | --- |
| The walk visits a subkey that only the other hive has | List, open and write use the path of the stored key | `SecurityWritesStayInOneHive` |
| The parent is read from the other hive, so the key gets entries of the wrong parent | The parent of the stored path is read | same |
| One of the calls that write security keeps the view: the walk of the "Replace" boxes, the owner walk, the write of one key | All four find the stored key first | same |
| The key is looked up after the first write, or for each subkey again, and a key that appears in the meantime changes the hive | It is looked up once, before the write policy is asked. The editor does it when it opens, so what it shows and what it writes are the same key | `SecurityWritesStayInOneHive` for the order and for the same path in both, else reviewed |
| `HKEY_CLASSES_ROOT` itself. The predefined handle has the security of the key of the computer, but an open with an empty name gives the classes of the user (measured), and the list has both | The key of the computer, as the editor always showed it. The classes of the user do not change | `SecurityWriteOfTheRootStaysInTheClassesOfTheComputer`, `StoredPathFollowsTheHives` |
| The user has the key and may not open it. Taking that for "not there" would write the key of the computer | Only "not found" (2 and 3) means that the user does not have the key. With any other answer the key of the user is used, and the write reports the refusal | `StoredPathFollowsTheHives` for the rule; a key like that was not on the computer |
| Registry Editor runs as another user, for example with the password of an administrator | The view and `HKEY_CURRENT_USER` both belong to the account of the process, so it is the hive of that account | reviewed |
| Registry Editor runs as the system account. It has `HKEY_CURRENT_USER\Software\Classes`, but no hive `<sid>_Classes`, and the view is made of that hive and the classes of the computer. A look at `HKEY_CURRENT_USER` would find a key that the view does not show | The look is at `HKEY_USERS\<sid>_Classes`. For every other account that is the target of the link `HKEY_CURRENT_USER\Software\Classes` | `StoredPathFollowsTheHives` for the rule; not run as the system account, read from the names in `kernelbase.dll` |
| The key is a link (`HKEY_CLASSES_ROOT\Wow6432Node\AppID` points to `AppID` of the computer) | As for every selected link: the target is changed, and the links below it are not followed (section L of `registry-writer.md`). The hive is found by the path of the link, not by its target | `SecurityWritesStayInOneHive` compares each stored path with the key that the view opens |
| The 32-bit classes | `Wow6432Node` is an ordinary part of the path. Every open asks for the 64-bit view | reviewed |
| A remote computer | The remote registry has no `HKEY_CLASSES_ROOT`. The path is not changed, and the call is refused with `ArgumentException` before any native call, as before | `StoredPathOfARemoteReaderIsUnchanged` |
| `HKEY_USERS\<sid>_Classes` or `HKEY_CURRENT_CONFIG` has the same fault | They do not: both are one stored key with its own subkeys only (measured). Their paths are not changed | `StoredPathFollowsTheHives` |
| A name in the path that a user could not type (".", or 256 characters) | The names are copied as they are | same |
| The editor marks the inherited entries (section 41) with the parent of the other hive, and Apply then stores them twice, once as own entries | The editor reads the key, its parent and the names for "Inherited from" from the stored path | `Permissions_ClassesRootKeyShowsTheHiveItInheritsFrom` |
| A message names a key that the user cannot find, because the selected path begins with `HKEY_CLASSES_ROOT` | The window and the question of section 27 name the selected path. The progress window and the list of the subkeys that refused name the stored keys: after a change of `HKEY_CLASSES_ROOT` itself the same path in the view can open the key of the user instead. Both forms can be pasted into the address bar, and the stored one says whose key it is | reviewed |

No test writes through this view, because the classes of the user and of the computer are real registry. The tests above stop at
the write policy, which is asked for the stored path before the first write. The walks on a path that is not a view are
the ones of sections 46 and 47.

When both hives have the key, only the key of the user is changed. The subkeys that only the computer has keep their security.
To change those, select the key under `HKEY_LOCAL_MACHINE\Software\Classes`.

Other writes through this view:

- Delete of a branch: the tree shows the subkeys of both hives, and the delete removes what the tree shows. `RegDeleteTree` lists
  and opens the subkeys through the view (read in `kernelbase.dll`), and the look for links before it uses the same calls, so
  both see the same keys. No data moves from one hive to the other. Not changed.
- Rename: `RegRenameKey` changes one key, without a walk. The rename by copy is only for a remote computer, which does not have
  this view.
- Values and new keys: one key for each call, no walk. Windows decides on the hive.
