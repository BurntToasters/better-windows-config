# Elevated Security Policy live save: Security Options and Basic Audit

## Scope

Two families of the 0.4.0 Local Security Policy editor, one case each. Both drive the shipping `BwcSecpol.exe`
published under `publish/win-x64`, both write the real local Group Policy folder `%SystemRoot%\System32\GroupPolicy`,
and both are restored byte for byte in `finally`.

1. **Security Options, the row `Recovery console: Allow floppy copy and access to all drives and all folders`.** The
   override is `MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Setup\RecoveryConsole\SetCommand` in the
   `[Registry Values]` section of `Machine\Microsoft\Windows NT\SecEdit\GptTmpl.inf`, stored as a DWORD. The effective
   value is read by the test itself from
   `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Setup\RecoveryConsole\SetCommand` through the 64-bit view, with
   the value kind kept next to the data.
2. **Basic Audit, the row `Audit directory service access`.** The override is `AuditDSAccess` in the `[Event Audit]`
   section of the same template, stored as an integer from 0 through 3. The effective flags are read by the test itself
   with `AuditQuerySystemPolicy` for all four DS Access subcategories: Directory Service Access
   `{0CCE923B-69AE-11D9-BED3-505054503030}`, Directory Service Changes `{0CCE923C-69AE-11D9-BED3-505054503030}`,
   Directory Service Replication `{0CCE923D-69AE-11D9-BED3-505054503030}`, and Detailed Directory Service Replication
   `{0CCE923E-69AE-11D9-BED3-505054503030}`. The legacy setting applies to the whole DS Access category, so the case
   requires the four subcategories to agree before it writes anything.

Why each case is harmless when it is applied:

- The Recovery Console does not exist on Windows 11. The pair
  `RecoveryConsole\SecurityLevel` and `RecoveryConsole\SetCommand` is vestigial, and the final override equals the value
  the machine already carries, so a background Group Policy refresh writes the same value back. When the value was
  absent before the case the sheet's Boolean draft is its default `False`, the final override equals that default, and a
  refresh can leave the value behind where it did not exist. That leftover is repaired and recorded, see case 18.
- The Basic Audit override equals the effective flags of all four DS Access subcategories, so a refresh of
  `[Event Audit]` writes the same audit policy the subcategories already report, and nothing else changes.

The Security Options sheet cannot save a value equal to the effective one in one step, because its Apply button only
enables when the draft differs from the value the sheet loaded. The case therefore saves the opposite value first,
verifies that write, and then saves the original value and verifies it, so the final override equals the original. The
opposite value the first step writes is the only write in either case that does not match the value the case read
before the edit, and it lasts for one Apply cycle.

The Basic Audit sheet shows the same property: Apply enables only when the draft changes. Its draft starts at the value
under test, so the case selects one other allowed value first and stages the value under test again. The intermediate
selection is a draft only and writes nothing, and the value that is applied is still the value under test.

The launch gates, the folder snapshot with byte-exact restore, one registry value's snapshot and repair, and the
per-case artifact writer come from `tests/Bwc.E2E/Secpol/SecpolLiveCaseSupport.cs`. The file and INI readers are the
test project's own, so a product bug cannot hide in its own reader. No policy file and no registry value is read, and no
application is started, until every gate passed. Out of scope: every other Security Options row, every other Basic
Audit row, and any write other than the records named above. `docs/failure-modes/secpol-live-save.md` keeps describing
the account and advanced audit families, and `docs/failure-modes/secpol-live-save-user-rights.md` the user rights
family.

## Failure cases

1. **Wrong test host or wrong executable.** The elevated host or the ship folder mixes E2E and ship assemblies, or
   `BwcSecpol.exe` is missing. Detection: `LiveCaseGates` checks `HostFlavorProblem` and `ShipFlavorProblem` for
   `BwcSecpol.dll`, `Bwc.Secpol.dll`, `Bwc.SecurityPolicy.dll`, `Bwc.Gpo.dll`, `Bwc.UI.dll`, and `Bwc.Core.dll`, each of
   which must declare exactly `BwcFlavor=ship`. Containment: the gates stop the case before anything is read, and the
   case ends Inconclusive with the gate's own sentence.
2. **Not elevated, or the marker is missing.** A normal token or a missing `real-save.marker` must never count as an
   authorized save. Detection: `LiveCaseGates` checks the current process token and the marker's existence, and never
   reads the marker's contents. Containment: Inconclusive with the reason, no policy file read, no app started, no
   write. A failed gate is a note, never a failed check, because an unauthorized machine is not a product defect.
3. **A fixture selector is present, or the runner guard is not held.** An inherited `BWC_E2E_SECPOL_*` variable could
   make a differently built app show synthetic data, and two live cases at once could interleave their restores.
   Detection: the environment scan and `GuiGate.IsHeld` inside `LiveCaseGates`. Containment: refuse to launch and end
   Inconclusive with the variable names or the guard sentence.
4. **The GPO tree snapshot is incomplete, or `gpt.ini` is absent.** A file is locked while it is read, a folder cannot
   be listed, a reparse point sits below the root, or there is no version file to bump. Detection:
   `LiveGpoTreeSnapshot` keeps every unreadable entry and every unfollowed reparse point as a problem, the case requires
   `Complete` and an existing root, and `gpt.ini` must be in the snapshot's own file list. Containment: Inconclusive
   before any edit, with the problems in the artifact, so no restore is attempted from a snapshot that is known to be
   partial.
5. **The Security Options native value cannot be read or decoded, or its key is absent.** The registry read fails, the
   value is present with a kind the Boolean editor cannot decode, or the containing key does not exist so a leftover
   could not be removed. Detection: `LiveRegistryState.Capture` must report no error, the containing key must exist, and
   a present value must be a DWORD of 0 or 1. A stock Windows 11 install carries that key with a DWORD 0. Containment:
   Inconclusive, no edit, and the observed kind and data are recorded, because the case must not guess the value the
   sheet will start from.
6. **The target record is already configured locally.** `[Registry Values]` already holds the `RecoveryConsole\SetCommand`
   key, or `[Event Audit]` already holds `AuditDSAccess`. Detection: the test's own INI reader over the snapshotted
   bytes. Containment: Inconclusive, no edit, and the existing value is recorded, because replacing a user value is not
   a clean first definition.
7. **The row, the page, or the editor is refused.** A row is missing or not selectable, the properties sheet never
   opens, or the editor a case plans to use is absent. Detection: every step has a bounded wait and the sheet status is
   read. Containment: the case fails before any write and records the status text; a refused input is a finding, never
   a reason to write another way.
8. **The sheet does not start at the effective value.** The Boolean editor is disabled, or its state differs from the
   value read from the registry, or the Basic Audit combo and its effective text do not show the flags the test read.
   Detection: the sheet's own controls are read before anything is staged. Containment: Inconclusive with the observed
   draft, because the case cannot prove that a save of this draft is effect neutral.
9. **Apply is not enabled for the planned draft, or reports another status.** Detection: the Apply enabled state is
   read after each draft is staged, and the configured value must read back as the value that was staged, with the
   status `Applied and verified`. Containment: the case fails before a write is claimed, the artifact records the
   attempted input and the observed status, and no other apply path is used.
10. **The two step save does not return to the original value.** The second Apply is refused, the readback keeps the
    opposite value, the sheet reports a stale revision, or the app exits between the steps. Detection: the second step
    repeats the enabled check, the readback and the status check, and the final file is compared with the snapshot.
    Containment: the case fails and the restore still runs, because the record that was written is compared either way.
11. **The save writes another record, changes an existing one, or another file changes.** The expected entry is missing,
    a second entry appears, an existing record disappears, or a path outside the template and `gpt.ini` changes.
    Detection: the test's own INI reader compares every entry before and after, every line the file held before the save
    must still occur unchanged, `audit.csv` must keep its bytes, and the tree comparison allows a change to the template
    and `gpt.ini` only, plus the folders the save created. Containment: the case fails, restore runs in `finally` from
    the in-memory bytes, and the added and removed entries are listed in the artifact.
12. **`gpt.ini` is not bumped, or the security extension is missing.** Detection: the test parses `gpt.ini` and requires
    `Version` to increase numerically above the value it held before the save, and above the value the first step left
    for the two step case, plus `gPCMachineExtensionNames` containing `{827D319E-6EAC-11D2-A4EA-00C04F79F83A}`. A
    `gpt.ini` that is missing before the save is a precondition failure (case 4). Containment: the case fails and
    restore still runs; both versions are recorded.
13. **The Security Options registry value moves after a save.** A background refresh can apply the opposite value the
    first step wrote. Detection: the value's presence, kind, and data are read before, after each save, and after the
    restore, and a difference is recorded as a note with both states. Containment: the case itself writes no registry
    value before the restore; the final compare waits up to 30 seconds, and only a leftover this case can attribute is
    repaired (case 18).
14. **A DS Access subcategory does not share one flag value, or the value cannot be mapped.** Detection:
    `AuditQuerySystemPolicy` is called for all four subcategories before the edit, every call must succeed, all four
    values must be equal, and the value must map to one of `none`, `success`, `failure`, or `both`, the only choices the
    legacy template accepts. The read state `0` (unchanged) and `4` (no auditing) both map to `none`, which the sheet's
    own effective value must then confirm. Containment: Inconclusive, no edit, and every raw value is recorded, because
    a legacy override over a category whose subcategories disagree would change real audit policy.
15. **The audit flags change after the save.** Detection: `AuditQuerySystemPolicy` runs again for all four subcategories
    after the save and must return the snapshot values; any change is a failed check and is restored with
    `AuditSetSystemPolicy` from the snapshot. Containment: the restore is recorded as an action with its result, and the
    case still restores the file bytes.
16. **The audit flags still differ after the restore.** Detection: the four reads are repeated for up to 30 seconds and
    must equal the snapshot. Containment: nothing is written, because the override carried exactly the flags the query
    already reported, so no difference is attributable to this case's own edit. The reads and the attribution sentence
    are recorded, and the case fails only if the state still differs.
17. **Restore fails, or a created folder stays behind.** A file cannot be written back, or the save created `Machine`,
    `Microsoft`, `Windows NT`, or `SecEdit` and one of them stays. Detection: `LiveGpoTreeSnapshot.Restore` returns one
    action per path, writes the snapshot's own bytes, deletes a file the snapshot did not have, and removes a created
    folder only when it is empty. Containment: every failure is a `FAILED` action with the path and exception type, a
    non-empty created folder is reported and never deleted, and the case fails with the action list. Neither case
    includes a product-side removal step, so restore starts with the byte restore; the artifact says so.
18. **A leftover registry value where none existed stays behind.** A refresh can apply the final override, whose value
    equals the original, so a value can appear where the snapshot had none. Detection: the 30 second compare after the
    restore still finds a difference. Containment: a repair is attempted only when this case saved at least once, so a
    run that stopped before its first save writes nothing. Before one more repair, the case records the edit it is
    willing to attribute, and only when the current value is a DWORD of 0 or 1 that the snapshot either lacked or held
    with the other Boolean value. `LiveRegistryState.Repair` then writes the snapshot value back, or deletes a value
    that was absent, and only when the current value still matches that edit. A value changed by anything else is left
    in place, the repair or the refusal is recorded in the artifact, and the case fails only if the state still differs.
19. **Restore is proven by the call result only.** Detection: after restore the tree is reread and compared path by path
    with presence and SHA-256, including `GptTmpl.inf`, `gpt.ini`, and `audit.csv`. Containment: a difference fails the
    case with both sizes and both hashes.
20. **The GPO tree differs after restore, or the run level guard later fails.** Detection: `GpoGuard.Capture` is taken
    before the case and again after restore, and `GpoGuard.Compare` lists every added, removed, or changed path; the
    assembly level `gpo.real-unchanged` check reports the same tree at the end of the run. Containment: the case fails
    with the difference list, and unexpected files are reported, never deleted, because the case cannot tell which files
    it did not create.
21. **The artifact escapes its folder, or the case stops before it is written.** A slug or a run id could resolve
    outside `artifacts/e2e/secpol-live-save/<run-id>`, a second write could replace the first artifact, or an exception
    could skip the write. Detection: `LiveCaseArtifacts.Refuse` resolves the full path before a write, the file opens
    with `FileMode.CreateNew`, and the evidence is written in `finally`. Containment: a refused or failed write is a
    failed check on the artifact only, the state reached so far is kept, and the in-memory snapshot is still used for
    restore.
22. **The case touches state it does not own.** It could write outside the local GPO tree and the run data root, run a
    policy tool, or leave a dialog open. Detection: the only write paths are the two GPO files restored from the
    snapshot, the one registry value the repair may restore, the audit flags `AuditSetSystemPolicy` may restore from the
    snapshot after the save, the data root passed through `E2EConfig.DataRootFor`, and the artifact writer; every dialog
    step has a bounded wait and Cancel closes the sheet when it is still open. Containment: the case fails with the
    observed status, and nothing outside those paths is created, changed, or deleted.
23. **The case runs in an ordinary build or in an unelevated shell.** Detection: each test method starts with
    `E2EGuards.RequireE2EOnlyFlavor`, and the first gate requires an elevated token. Containment: an unelevated test run
    is Inconclusive and writes no live artifact; an ordinary build never compiles the cases into a ship suite.
24. **The Audit Policy row is not listed yet when the case looks for it.** The page title changes before the list is
    filled, because the rows come from the live audit query, so a lookup right after the page opens can find an empty
    list and read it as a missing row. Detection: the Basic Audit case waits up to 20 seconds for a list row containing
    `Audit directory service access` before it selects anything, and the check note records whether the row was listed.
    Containment: a row that never appears fails `app.sheet-open` before any write, with the listed flag false; the case
    never selects by position and never writes another way.
25. **The row is listed but the selection does not take.** The row exists as a list item, but the selection pattern is
    missing, the click lands while the list is still rebinding, or the Properties command does not enable. Detection:
    the case repeats the exact name match and the selection for up to 8 seconds and requires the Properties command to
    enable, and the note records the selected flag apart from the listed flag. Containment: a selection that never takes
    fails `app.sheet-open` before any write.
26. **The audit editor does not open after the selection.** Properties is invoked but the enum editor never appears.
    Detection: a bounded wait for the `SecpolPropertyEnumValue` control, with the sheet status in the note. Containment:
    the case fails before any write, and the sheet is cancelled when it is partly open.
27. **A different row is selected.** A prefix or partial match could pick another Audit Policy row, such as
    `Audit directory service access` against a longer caption, and the case would then save the wrong setting.
    Detection: the match is an exact, ordinal compare of the row name, and the editor's effective value must equal the
    DS Access caption derived from the four subcategories before anything is staged (case 8). Containment: a mismatch
    ends the case Inconclusive with the observed draft and no edit.

## Acceptance artifact

Each case writes `artifacts/e2e/secpol-live-save/<run-id>/security-options-recovery-console.json` and
`artifacts/e2e/secpol-live-save/<run-id>/basic-audit-directory-service-access.json` through `LiveCaseEvidence` in
`finally`, so a run that stops early still leaves what it reached. Each artifact records: every launch gate with its
sentence, the snapshotted tree digest and file count, the effective value or flags before the save, after each save of
the two step case, and after the restore, the planned input with the observed Apply state and status, the entry the
test's own INI reader found added with the removed entry list, the `gpt.ini` version before and after with whether the
security extension is present, the `audit.csv` comparison of the Basic Audit case, the per-path restore actions with
their results, the reread comparison, the `GpoGuard` digest before and after with every difference, the registry
snapshot, write and repair actions of the Security Options case, the attribution sentence of either native compare, and
the attempted and accepted artifact writes. The standard E2E result artifact carries each
`secpol.live-save.security-options.*` and `secpol.live-save.basic-audit.*` check and the assembly level
`gpo.real-unchanged` result. The artifacts are written only when the authorized Elevated runner executes the cases; a
build or an unelevated pass writes nothing and starts no shipping application.
