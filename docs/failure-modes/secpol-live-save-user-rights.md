# Elevated Security Policy live save: User Rights Assignment

## Scope

One family of the 0.4.0 Local Security Policy editor: User Rights Assignment, the row `Modify firmware environment
values`, and the right `SeSystemEnvironmentPrivilege`. The case drives the shipping `BwcSecpol.exe` published under
`publish/win-x64`: it opens the row, invokes Add, types `Administrators` into the real Windows object picker, confirms,
and applies. The save writes `SeSystemEnvironmentPrivilege = *S-1-5-32-544` in the `[Privilege Rights]` section of
`Machine\Microsoft\Windows NT\SecEdit\GptTmpl.inf` under `%SystemRoot%\System32\GroupPolicy`, and bumps `gpt.ini`.

The case is effect neutral: the saved override equals the effective list read immediately before the edit, so a
background Group Policy refresh changes no right on the machine. It never clears an override, replaces another record,
runs `gpupdate`, `secedit`, `auditpol`, or any other policy tool, and changes no service, scheduled task, or registry
value. It runs only inside the already authorized Elevated E2E runner, and only after the administrator marker
`%ProgramData%\BwcElevatedRunner\real-save.marker` exists. The shipping executable ignores every `BWC_E2E_SECPOL_*`
picker variable, so the real object picker is driven and no synthetic selection path is used.

The launch gates, the folder snapshot with byte-exact restore, and the per-case artifact writer come from
`tests/Bwc.E2E/Secpol/SecpolLiveCaseSupport.cs`. The file and INI readers are the test project's own, so a product bug
cannot hide in its own reader. No policy file and no registry value is read, and no application is started, until every
gate passed. Out of scope: every other user right, every other family, and any write other than the one named above.
`docs/failure-modes/secpol-live-save.md` keeps describing the account and audit families.

## Failure cases

1. **Wrong test host or wrong executable.** The elevated host or the ship folder mixes E2E and ship assemblies, or
   `BwcSecpol.exe` is missing. Detection: `LiveCaseGates` checks `HostFlavorProblem` and `ShipFlavorProblem` for
   `BwcSecpol.dll`, `Bwc.Secpol.dll`, `Bwc.SecurityPolicy.dll`, `Bwc.Gpo.dll`, `Bwc.UI.dll`, and `Bwc.Core.dll`, each
   of which must declare exactly `BwcFlavor=ship`. Containment: the gates stop the case before anything is read, and the
   case ends Inconclusive with the gate's own sentence.
2. **Not elevated, or the marker is missing.** A normal token or a missing `real-save.marker` must never count as an
   authorized save. Detection: `LiveCaseGates` checks the current process token and the marker's existence, and never
   reads the marker's contents. Containment: Inconclusive with the reason, no policy file read, no app started, no
   write. A failed gate is a note, never a failed check, because an unauthorized machine is not a product defect.
3. **A fixture selector is present, or the runner guard is not held.** An inherited `BWC_E2E_SECPOL_*` variable could
   make a differently built app show synthetic data, and two live cases at once could interleave their restores.
   Detection: the environment scan and `GuiGate.IsHeld` inside `LiveCaseGates`. Containment: refuse to launch and end
   Inconclusive with the variable names or the guard sentence.
4. **The GPO tree snapshot is incomplete.** A file is locked while it is read, a folder cannot be listed, or a reparse
   point sits below the root. Detection: `LiveGpoTreeSnapshot` keeps every unreadable entry and every unfollowed
   reparse point as a problem, and the case requires `Complete` and an existing root. Containment: Inconclusive before
   any edit, with the problems in the artifact, so no restore is attempted from a snapshot that is known to be partial.
5. **`gpt.ini` is absent before the save.** Without it the version bump cannot be proven. Detection: the snapshot's own
   file list must contain `gpt.ini`. Containment: Inconclusive before any edit and before the app is started.
6. **The effective right is not exactly `Administrators`.** Another principal holds `SeSystemEnvironmentPrivilege`, or
   the read fails. Detection: `LsaEnumerateAccountsWithUserRight` through `LsaOpenPolicy`, called by the test itself
   before the edit, must return exactly one account whose SID is `S-1-5-32-544`. Containment: Inconclusive, no edit,
   and the observed list or the native status is recorded, because the case must not define an override that would
   replace a real assignment.
7. **The local GPO already overrides the right.** `SeSystemEnvironmentPrivilege` is already a key of
   `[Privilege Rights]`. Detection: the test's own INI reader over the snapshotted bytes. Containment: Inconclusive, no
   edit, and the existing value is recorded, because replacing a user value is not a clean first definition.
8. **The row, the sheet, or Add is refused.** The `Modify firmware environment values` row is missing or not
   selectable, the properties sheet never opens, Add is disabled, or the status says the picker is unavailable.
   Detection: every step waits with a bounded timeout and the sheet status is read. Containment: the case fails before
   any write and records the status text; a refused input is a finding, never a reason to write another way.
9. **The object picker is not the owned modal of the sheet.** Another dialog could appear, or the one that appeared
   could belong to another process. Detection: the picker must be a visible, enabled `#32770` of the app's process,
   owned through the properties sheet, and its handle must be re-observed and matched immediately before any message is
   sent. Containment: no message is sent, and the case fails with the window classes, titles, and owner chain.
10. **The picker has no single name box, or the typed name does not read back.** Different Windows builds can reshape
    the picker, and a message can be dropped. Detection: exactly one visible, enabled, writable `Edit` or `RichEdit*`
    descendant must exist (see cases 30 and 31 for what counts as writable and for the class match);
    `WM_SETTEXT` is followed by `WM_GETTEXT` and the text must equal `Administrators`. Both messages are understood by
    `Edit` and `RichEdit` controls alike, so one typing path serves either class. Containment: nothing is clicked
    and the case fails with the control ids and classes it saw, zero or more than one candidate included, so a wrong
    edit is never typed into.
11. **Confirm does not close the picker, or resolves another principal.** The picker can reject the name, keep a
    message box, or resolve a different SID. Detection: `BM_CLICK` goes to the validated `IDOK` button only, the
    picker window must disappear, the status must say that one duplicate was ignored, the row
    `SecpolUserRightsPrincipal_S_1_5_32_544` must be there, and the list must hold exactly one principal. The list starts
    with the accounts that have the right now (UR1 in `secpol-user-rights-ui.md`), so Administrators are in it before Add,
    and only the status proves what the picker returned. Containment: the case fails before any write with the picker title and the sheet
    status.
12. **Apply is not enabled for the effect-neutral draft, or reports another status.** The picked account changes nothing
    in the list, so the case ticks "Define this policy setting", which makes the same list an override. Detection: the
    Apply enabled state is read after that, and the status must read `Applied and verified`. Containment: the case
    fails before a write is claimed, the artifact records the attempted input and the observed status, and no other
    apply path is used.
13. **The save writes another value, extra records, or another file.** The override is not
    `*S-1-5-32-544`, a second key appears, an existing record disappears, or a file outside the expected pair changes.
    Detection: the test's own INI reader compares every entry before and after (exactly one addition, nothing removed,
    nothing else added except `[Unicode]` and `[Version]` when the file was absent), every line the file held before
    the save must still occur unchanged, and the tree comparison allows a change to `GptTmpl.inf` and `gpt.ini` only,
    plus the folders the save created. Containment: the case fails, restore
    runs in `finally` from the in-memory bytes, and the added and removed entries are listed in the artifact.
14. **`gpt.ini` is not bumped, or the security extension is missing.** Detection: the test parses `gpt.ini` and
    requires `Version` to increase numerically and `gPCMachineExtensionNames` to contain
    `{827D319E-6EAC-11D2-A4EA-00C04F79F83A}`, compared without case. Containment: the case fails and restore still
    runs; both versions are recorded.
15. **The effective right changes after the save.** The save must change the override only. Detection: the LSA read
    runs again after the save and must equal the list read before. Containment: the case fails with both lists, and the
    restore still runs.
16. **Restore fails, or a created folder stays behind.** A file cannot be written back, or the save created `Machine`,
    `Microsoft`, `Windows NT`, or `SecEdit` and one of them stays. Detection: `LiveGpoTreeSnapshot.Restore` returns one
    action per path, writes the snapshot's own bytes, deletes a file the snapshot did not have, and removes a created
    folder only when it is empty. Containment: every failure is a `FAILED` action with the path and exception type, a
    non-empty created folder is reported and never deleted, and the case fails with the action list. This case includes
    no product-side removal step, so restore starts with the byte restore; that is recorded in the artifact.
17. **Restore is proven by the call result only.** Detection: after restore the tree is reread and compared path by
    path with presence and SHA-256, and the `gpt.ini` and `GptTmpl.inf` bytes are compared with the snapshot. The
    containment: a difference fails the case with both sizes and both hashes.
18. **The GPO tree differs after restore, or the run level guard later fails.** Detection: `GpoGuard.Capture` is taken
    before the case and again after restore, and `GpoGuard.Compare` lists every added, removed, or changed path; the
    assembly level `gpo.real-unchanged` check reports the same tree at the end of the run. Containment: the case fails
    with the difference list, and unexpected files are reported, never deleted, because the case cannot tell which files
    it did not create.
19. **The native right still differs after restore.** Detection: the LSA read is repeated for up to 30 seconds and must
    equal the snapshot. Containment: only a difference attributable to this case's own edit would be repaired, and this
    override carries exactly the SID that the effective list already held, so no difference is attributable and no LSA
    account right is granted or revoked by the test. The attribution and the final read are recorded in the artifact,
    and the case fails only if the state still differs.
20. **The artifact escapes its folder, or the case stops before it is written.** A slug or a run id could resolve
    outside `artifacts/e2e/secpol-live-save/<run-id>`, a second write could replace the first artifact, or an exception
    could skip the write. Detection: `LiveCaseArtifacts.Refuse` resolves the full path before a write, the file opens
    with `FileMode.CreateNew`, and the evidence is written in `finally`. Containment: a refused or failed write is a
    failed check on the artifact only, the state reached so far is kept, and the in-memory snapshot is still used for
    restore.
21. **The case touches state it does not own.** It could write outside the local GPO tree and the run data root, run a
    policy tool, or leave a dialog open. Detection: the only write paths are the two GPO files restored from the
    snapshot, the data root passed through `E2EConfig.DataRootFor`, and the artifact writer; every dialog step has a
    bounded wait and Cancel closes the sheet when it is still open. Containment: the case fails with the observed
    status, and nothing outside those paths is created, changed, or deleted.
22. **The case runs in an ordinary build or in an unelevated shell.** Detection: the test method starts with
    `E2EGuards.RequireE2EOnlyFlavor`, and the first gate requires an elevated token. Containment: an unelevated test run
    is Inconclusive and writes no live artifact; an ordinary build never compiles the case into a ship suite.
23. **The native read walks the enumeration buffer with the wrong entry layout.** `LsaEnumerateAccountsWithUserRight`
    returns an array of `LSA_ENUMERATION_INFORMATION`, one `PSID Sid` pointer per entry. Reading it as an array of
    `LSA_UNICODE_STRING` follows a SID pointer as a text buffer, which ends in an `AccessViolationException` that kills
    the test host before the restore can run. Detection: the reader declares its own one pointer entry struct with a
    stride of `IntPtr.Size`, and turns each SID into text with `ConvertSidToStringSidW`, never with a string read.
    Containment: no native read on the path before the edit may fail as a crash; every unexpected condition ends as a
    returned problem in `UserRightRead`, and an exception thrown by a native call is caught and returned the same way,
    so the case ends Inconclusive with the sentence and the restore is never skipped.
24. **No account holds the right.** `LsaEnumerateAccountsWithUserRight` returns `STATUS_NO_MORE_ENTRIES` (0x8000001A)
    or `STATUS_OBJECT_NAME_NOT_FOUND` (0xC0000034) when the list is empty, which is an answer and not a failure.
    Detection: both statuses are matched before the general failure branch. Containment: the read is `Available` with
    an empty list, the buffer is not touched, and the case's own check on row 6 then rejects it as not exactly
    `Administrators`; the policy handle is closed on this path too.
25. **LSA refuses the read when the token is not elevated.** `LsaOpenPolicy` or the enumerate call returns
    `STATUS_ACCESS_DENIED` (0xC0000022). Detection: any status other than success and the two empty statuses is
    reported with the call name, the NTSTATUS, and the Win32 code from `LsaNtStatusToWinError`. Containment: the read is
    not `Available`, the case ends Inconclusive before any edit, and `LsaClose` runs on the policy handle on every path
    that opened one.
26. **An entry holds a null SID pointer.** A damaged or truncated buffer, or a count that exceeds what the buffer holds,
    could give a zero `Sid`. Detection: a zero pointer is checked before any conversion, the count is bounded by
    `MaxAccounts`, a nonzero count with a null buffer is refused, and `IsValidSid` must accept the pointer before it is
    converted. Containment: no SID is dereferenced; the read is not `Available`, names the entry index and the count,
    and the buffer is still released with `LsaFreeMemory`.
27. **SID conversion fails.** `ConvertSidToStringSidW` returns false, or returns an empty string. Detection: the return
    value is checked with `SetLastError`, the string pointer is copied with `PtrToStringUni` on its terminated form,
    and the string is released with `LocalFree` on every path, including a failed copy. Containment: the read is not
    `Available`, records the entry index and the Win32 error, and the case ends Inconclusive before any edit.
28. **An element has no Name during a window or child search.** An empty status label, an unnamed list item, or a
    window of another owner can report no UI Automation `Name`, and FlaUI throws `PropertyNotSupportedException` for
    the bare `Name` read, which ended the case with `execution` before the Add step. Detection: every `Name` read on
    the case path (the sheet status, the principal list, the policy list rows, the page title, and the row search of
    the case) goes through a read that reports a missing `Name` as the empty string. Containment: an element with no
    `Name` is never the target of a search and never equals the wanted caption, status text, or row; the owner
    process, owned modal, and class name checks of the picker stay as strict as before.
29. **An execution failure hides where it was thrown.** The top-level catch of the case recorded only the exception
    type and message, so a bare `PropertyNotSupportedException` left no place to look. Detection: the `execution`
    check and the evidence problems carry the first six lines of the stack trace, joined on one line. Containment:
    the frames are only added to the notes; they change no outcome, and the restore and the artifact still run in
    `finally`.
30. **A read-only Edit box in the picker is taken for the name box.** The real `Select Users or Groups` dialog holds
    `Select this object type:` and `From this location:` as read-only `Edit` controls (the second one shows the computer
    name), so counting every visible, enabled `Edit` found two usable boxes and the case correctly typed nothing.
    Detection: a candidate is usable only when it is visible, enabled, and its window style, read with
    `GetWindowLongPtrW(GWL_STYLE)`, does not carry `ES_READONLY` (0x0800). Containment: a read-only box is listed in the
    notes and never typed into.
31. **The name box is a RichEdit and is not considered, or the match is case sensitive.** The `Enter the object names
    to select` box is a multi-line RichEdit control whose class name can be upper case (for example `RICHEDIT50W`), so an
    ordinal, case sensitive `RichEdit` prefix test skipped it and left no usable box. Detection: a descendant is a
    candidate when its class is `Edit` or starts with `RichEdit`, compared ordinally ignoring case. Exactly one
    writable candidate must remain; zero or several mean no text is typed. Containment: the failure notes list every
    candidate with its id, class, visible, enabled, read-only, and text, so a future change of the dialog can be
    diagnosed from the artifact alone.
32. **A synchronous click that opens a modal hangs the run.** `SendMessage(BM_CLICK)` on the picker's OK button runs the
    button handler inside the call, and the handler shows a modal "Name Not Found" box from the same call, so the call
    never returned and the case hung for an hour. Detection: no click that can open a modal is sent synchronously.
    The picker's OK is clicked with `PostMessage(BM_CLICK)`, and the case then waits, with the dialog timeout, for the
    picker to close or for a dialog owned by the picker to appear. Apply, OK, and Cancel of the sheet go through the
    detached UI Automation invoke that Add already uses, and the case waits for their effect with bounded waits.
    Containment: every wait ends at the timeout and fails the step with the status text; `WM_SETTEXT` and `WM_GETTEXT`
    open no modal and stay synchronous, but go through `SendMessageTimeout` with `SMTO_ABORTIFHUNG` so a hung picker
    cannot block them either.
33. **A name-resolution dialog after OK.** The picker can answer OK with a "Name Not Found" or "Multiple Names Found"
    box instead of closing. Detection: after the posted click, a `#32770` window owned by the picker, found through
    `GW_OWNER`, ends the wait. Containment: the case records the dialog title and its static text in the step notes,
    dismisses it with its Cancel button (control id 2) through `PostMessage`, cancels the picker through `PostMessage`
    on its Cancel button, waits for the picker to close, and fails the step. Nothing is typed anywhere else, Apply is
    never invoked, and the restore in `finally` runs as for any other failure.

## Acceptance artifact

The case writes `artifacts/e2e/secpol-live-save/<run-id>/user-rights-firmware-environment.json` through
`LiveCaseEvidence` in `finally`, so a run that stops early still leaves what it reached. It records every launch gate
with its sentence, the snapshotted tree digest and file count, the effective right list before the save, after the save
and after the restore, the planned input and the observed Apply state and status, the entry the test's own INI reader
found added with the removed entry list, the `gpt.ini` version before and after and whether the security extension is
present, the per-path restore actions with their results, the reread comparison, the `GpoGuard` digest before and after
with every difference, the native attribution sentence, and the attempted and accepted artifact writes. The standard E2E
result artifact carries each `secpol.live-save.user-rights.*` check and the assembly level `gpo.real-unchanged` result.
It is written only when the authorized Elevated runner executes the case; a build or an unelevated pass writes nothing
and starts no shipping application.
