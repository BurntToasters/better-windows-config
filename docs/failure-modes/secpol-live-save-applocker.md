# Elevated Security Policy live save: AppLocker

## Scope

One case of the 0.4.0 Local Security Policy editor's AppLocker area. It drives the shipping `BwcSecpol.exe`
published under `publish/win-x64` and creates one real AppLocker rule in the machine's local security policy, then
removes it again through the same editor. The case is restored in `finally` on every path.

1. **AppLocker, the Script Rules collection, the New AppLocker rule editor.** The editor creates one Allow rule for
   Everyone (`S-1-1-0`), condition Path with value `*`, named `BWC-E2E-<run-id>`.
2. **The same rule's properties sheet.** The case selects the rule and removes it, confirming the sheet's own
   confirmation step.

This family is not a GPO template write. The shipping application persists AppLocker through the inbox
`Set-AppLockerPolicy` cmdlet, which writes the rule collection into the machine `Registry.pol` (a PReg file, record
key path `...\SrpV2\Script\<guid>`) and mirrors it in `HKLM\SOFTWARE\Policies\Microsoft\Windows\SrpV2`. The
`GptTmpl.inf` and `audit.csv` files of the real policy folder must therefore keep their exact bytes, and the proof of
the write is the test's own `PolFileReader` over `Registry.pol` plus the test's own registry read. No product code
proves the write.

Why the case is harmless when it is applied:

- A collection with rules is enforced only once the Application Identity service (`AppIDSvc`) runs. The case never
  starts it, and it records the service state before and after; a start by the shipping save is a failed check, not
  something the case repairs.
- The rule is an Allow rule for Everyone with condition Path `*`, which keeps every script allowed whether or not the
  collection is enforced.
- The rule is removed by the case itself through the editor's Remove command with its confirmation, so no rule
  outlives the run. The registry and the policy file are compared afterwards, and the file is restored from bytes held
  in memory.
- The case writes no registry value, no policy file apart from the snapshot restore, and runs no policy tool. It asks
  Windows to apply the machine's own current policy through the product's public refresher (`UserenvPolicyRefresher`)
  after the save, after the removal, and after the byte restore, because the registry mirror of `Registry.pol` lags
  until a refresh. A machine refresh applies only the policy the machine really holds, so it adds nothing of its own.

The launch gates, the whole-folder snapshot with byte-exact restore, and the per-case artifact writer come from
`tests/Bwc.E2E/Secpol/SecpolLiveCaseSupport.cs`. The `Registry.pol` reader is the shared support's own `PolFileReader`;
the AppLocker registry reader, the service reader, and the record comparison are this family's own. Windows' own
cmdlet decides what lands in `Registry.pol`, so the expectations below describe its native output, not a BWC choice.
No policy file and no registry value is read, and no application is started, until every gate passed. Out of scope:
the executable, Windows Installer and packaged app collections, enforcement modes, rule conditions other than Path, and
every rule the case does not create.

## Failure cases

1. **Wrong test host or wrong executable.** The elevated host or the ship folder mixes E2E and ship assemblies, or
   `BwcSecpol.exe` is missing. Detection: `LiveCaseGates` checks `HostFlavorProblem` and `ShipFlavorProblem` for
   `BwcSecpol.dll`, `Bwc.Secpol.dll`, `Bwc.SecurityPolicy.dll`, `Bwc.Gpo.dll`, `Bwc.UI.dll`, and `Bwc.Core.dll`, each
   of which must declare exactly `BwcFlavor=ship`. Containment: the gates stop the case before anything is read, and
   the case ends Inconclusive with the gate's own sentence.
2. **Not elevated, or the marker is missing.** A normal token or a missing `real-save.marker` must never count as an
   authorized save. Detection: `LiveCaseGates` checks the current process token and the marker's existence, and never
   reads the marker's contents. Containment: Inconclusive with the reason, no policy file read, no app started, no
   machine write. A failed gate is a note, never a failed check, because an unauthorized machine is not a product
   defect.
3. **A fixture selector is present, or the runner guard is not held.** An inherited `BWC_E2E_SECPOL_*` variable could
   make a differently built app show synthetic data, and two live cases at once could interleave their restores.
   Detection: the environment scan and `GuiGate.IsHeld` inside `LiveCaseGates`. Containment: refuse to launch and end
   Inconclusive with the variable names or the guard sentence.
4. **The policy folder snapshot is incomplete.** A file is locked while it is read, a folder cannot be listed, or a
   reparse point sits below the root. Detection: `LiveGpoTreeSnapshot` keeps every unreadable entry and every
   unfollowed reparse point as a problem, and the case requires `Complete` and an existing root. Containment:
   Inconclusive before any edit, with the problems in the artifact, so no restore is attempted from a snapshot that is
   known to be partial.
5. **The machine `Registry.pol` is missing or does not parse.** The reader refuses a bad header, an unterminated name,
   a data size longer than the file, or a record that does not close. Detection: `PolFileReader` returns the parse
   problem instead of a plausible record list, and the case requires a valid parse before it edits anything.
   Containment: Inconclusive with the problem, no edit, because a baseline that did not parse cannot prove that every
   other record kept its bytes.
6. **The AppLocker registry key cannot be read.** The 64-bit view fails, the key is denied, or a rule key cannot be
   opened. Detection: the family's own registry read reports the exception type, so an absent key is never mistaken
   for an unreadable one. Containment: Inconclusive, no edit, because a baseline that was not read cannot prove the
   registry after the restore.
7. **The Application Identity service state cannot be read.** Detection: the family's own state read through the
   service control manager reports the Win32 error. Containment: Inconclusive, no edit, because a service state that
   was not read cannot prove that the save left the service stopped.
8. **The machine already holds an AppLocker collection.** A previous run, an administrator, or a user could have
   configured AppLocker. Detection: no `SrpV2` record at all in the machine `Registry.pol`, read by the test's own
   reader, and no rule key under `HKLM\SOFTWARE\Policies\Microsoft\Windows\SrpV2`, read through the 64-bit view.
   Containment: Inconclusive, no edit, with both observations in the artifact. An empty collection key that holds no
   rule is not a rule collection and is tolerated.
9. **The page, the row, or the New rule command is refused.** Script Rules is missing, the New AppLocker rule command
   stays disabled, or the editor never opens. Detection: every step has a bounded wait. Containment: the case fails
   with the page status and the rows it saw, and no write is attempted.
10. **The editor refuses a planned input.** The name, the `S-1-1-0` SID, the Allow action, the Path condition, or the
    `*` path value is refused or read back differently. Detection: each staged value is read back, and the sheet
    status is recorded. Containment: the case fails before any write and records the status text; a refused input is a
    finding, never a reason to write a different way. Cancel closes the editor when it is still open.
11. **Apply does not report the applied status.** Detection: the sheet status must contain
    `AppLocker rule applied and verified` within the bounded wait, which allows the two PowerShell round trips the
    cmdlet and the readback need. Containment: the case fails, the policy file and the registry are reread, and the
    restore removes a rule it can attribute to itself. No second save path is used.
12. **The save does not add the expected `SrpV2` records.** Detection: the records before and after the save are
    compared by key path, value name, type, and exact data bytes. Exactly one rule record
    (`SrpV2\Script\<guid>`, value `Value`) may be added. Only when the Script collection key held no record before
    the case, exactly one native collection record (`SrpV2\Script`, value `AllowWindows`, REG_DWORD, 4 bytes) may be
    added with it, because Windows' own cmdlet writes it on the first save into a collection. Its data is recorded in
    the artifact. No other record may be added, and none removed or changed. Containment: the case fails with every
    added and removed record.
13. **The added rule record is not the Script rule.** Detection: the key path must be
    `Software\Policies\Microsoft\Windows\SrpV2\Script\<guid>`, the value name must be `Value`, the value must be
    REG_SZ, and its text must name `BWC-E2E-<run-id>` and `S-1-1-0`. Containment: the case fails with the record's key
    path, type, length, and the decoded text.
14. **A policy file other than `Registry.pol` and `gpt.ini` changed, or a file appeared.** Detection: the
    snapshotted tree is captured again after the save and after the removal, and every difference whose path is not
    one of those two files fails the case. An added folder is tolerated only while it holds no file, because the
    cmdlet stages its input below the canonical AppLocker folder; the empty folder is recorded and the restore removes
    it. Containment: the case fails with every added, removed, and changed path, and the restore writes the snapshot
    bytes back.
15. **`gpt.ini` changed without a version increase.** Detection: the `Version` value is read before and after, and a
    changed file whose version did not increase fails the case. Containment: the case fails with both versions, and
    the byte restore puts the original file back.
16. **The registry does not gain exactly one Script rule.** Detection: the case first refreshes machine policy and
    records that it did and when (case 30), then polls for up to 60 seconds until the rule key with the id found in
    `Registry.pol` exists. The rule keys and every value below `HKLM\SOFTWARE\Policies\Microsoft\Windows\SrpV2` are
    then snapshotted and compared, exactly one Script rule key may be added, its id must equal the one in
    `Registry.pol`, and its text must name the rule. Containment: the case fails with both snapshots.
17. **The Application Identity service changed state during the save.** Detection: the state is read again after the
    save and must equal the state before it. Containment: the case fails with both states; it never stops a service it
    did not start, and a service it cannot attribute is reported.
18. **The Remove command, its confirmation, or the row after it is refused.** Detection: the sheet must open with the
    rule's own name in its name field, the confirmation step must become visible and enabled, the confirmation text
    must be the product's own sentence, and the rule row must disappear within the bounded wait. Containment: the case
    fails with each step and the sheet status, and the restore still removes the rule.
19. **The removal does not remove the record, or changes another record.** Detection: after the removal the policy
    file must hold no `SrpV2` record for the rule, and the remaining records must equal the records from before the
    case by key path, value name, type, and data, plus the native residue of case 29 when the save added it.
    Containment: the case fails with every added and removed record, and the byte restore puts the original policy
    file back.
20. **A rule outlives the case.** The case could stop between the save and the removal. Detection: the restore starts
    with a product-side removal, and the policy file and the registry are reread to decide whether one is needed.
    Containment: the shipping application is opened once, the rule is selected, and Remove with its confirmation is
    driven; a rule the case cannot remove is a failed check and the policy file is still restored byte for byte.
21. **The registry still holds the rule after the product-side removal.** Detection: machine policy is refreshed, then
    the registry is reread and polled for up to 60 seconds, after the removal and after the byte restore (each after
    its own refresh, cases 30 and 31), and compared with the expected state: after the removal the snapshot plus the
    native residue of case 29, after the byte restore the snapshot exactly. Containment: the only
    repair is one more product-side removal above, which removes the rule's own key through the shipping
    application, and it runs before the byte restore so the editor still lists the rule. The case writes no registry
    value itself, so a difference it cannot attribute to that removal is reported with both snapshots and fails the
    case.
22. **Restore fails, or a folder it created stays behind.** A snapshotted file cannot be written back, or a folder the
    case created is not empty. Detection: `LiveGpoTreeSnapshot.Restore` returns one action per path, writes the
    snapshot's own bytes, deletes a file the snapshot did not have, and removes a created folder only when it is
    empty. Containment: every failure is a `FAILED` action with the path and exception type, a non-empty created folder
    is reported and never deleted, and the case fails with the action list.
23. **Restore is proven by the call result only.** Detection: after the restore the tree is reread and compared path by
    path with presence and SHA-256, the policy file is reparsed and compared record by record, and the registry is
    compared again. Containment: a difference fails the case with both sizes and both hashes, or both record lists, or
    both registry snapshots.
24. **The GPO tree differs after restore, or the run level guard later fails.** Detection: `GpoGuard.Capture` is taken
    before the case and again after the restore, and `GpoGuard.Compare` lists every added, removed, or changed path;
    the assembly level `gpo.real-unchanged` check reports the same tree at the end of the run. Containment: the case
    fails with the difference list, and unexpected files are reported, never deleted, because the case cannot tell
    which files it did not create.
25. **The artifact escapes its folder, or the case stops before it is written.** A slug or a run id could resolve
    outside `artifacts/e2e/secpol-live-save/<run-id>`, a second write could replace the first artifact, or an exception
    could skip the write. Detection: `LiveCaseArtifacts.Refuse` resolves the full path before a write, the file opens
    with `FileMode.CreateNew`, and the evidence is written in `finally`. Containment: a refused or failed write is a
    failed check on the artifact only, the state reached so far is kept, and the in-memory snapshot is still used for
    restore.
26. **The case touches state it does not own.** It could write a policy file, write the registry, run a policy tool,
    start a service, delete a rule other than its own, or leave a dialog open. Detection: the only writes are the one
    rule the shipping editor creates, the removal of that same rule, the snapshot restore of a tree the case never
    meant to change, the data root passed through `E2EConfig.DataRootFor`, and the artifact writer; the case calls no
    file-write API of its own, opens the registry read-only, calls no service control API that starts or stops a
    service, invokes no policy tool, and every dialog step has a bounded wait. Containment: the case fails with the
    observed status, and nothing outside those paths is created, changed, or deleted.
27. **The case runs in an ordinary build or in an unelevated shell.** Detection: the test method starts with
    `E2EGuards.RequireE2EOnlyFlavor`, and the first gate requires an elevated token. Containment: an unelevated test
    run is Inconclusive, reads no policy file or registry value, starts no application, and leaves only the
    inconclusive artifact; an ordinary build never compiles the case into a ship suite.

28. **The first save adds the native collection record.** Windows' own `Set-AppLockerPolicy` writes the collection
    level value `SrpV2\Script` ; `AllowWindows` ; REG_DWORD (4 bytes) with the first rule of a collection that has no
    record yet, so the policy file gains two records, not one, and a check for exactly one new record is wrong about the
    platform. Detection: case 12 accepts that record only when the Script collection key held no record before the
    case, only with that value name, type, and a 4 byte length, and records its data. A second collection record, a
    different value, a different type, or another length fails. Containment: the case fails with every added record; it
    never writes or filters the record itself.
29. **The last rule's removal leaves the native residue.** After the product-side removal of the only rule, Windows
    keeps the collection level `AllowWindows` record, so the policy file does not return to its records from before the
    case and the registry shows the Script collection key holding only that value, with no rule key. Detection: the
    expected state after the removal is the records from before the case plus that one record, only when the save added
    it, and the registry snapshot from before the case plus that one value (kind REG_DWORD, same bytes). Any other
    difference fails. The residue is documented evidence, not a leak: the byte restore of the policy folder and the
    refresh of case 31 remove it. Containment: the case fails with both snapshots and never deletes the residue itself.
30. **The registry lags until a refresh, or the refresh fails or times out.** HKLM mirrors `Registry.pol` only after a
    Group Policy refresh, so a read straight after the save sees nothing. Detection: the case calls
    `UserenvPolicyRefresher.Refresh(GpoSide.Machine)` and records the call, its UTC time, and its result, then polls for
    up to 60 seconds. A refresh that throws fails the case with the error and skips the wait; a wait that expires fails
    the case with the last snapshot and the elapsed time. Containment: no second refresh path and no registry write is
    tried; a refresh applies only the machine's real, current policy.
31. **The byte restore leaves a lagging registry.** After `Registry.pol` is put back the registry still shows the
    native residue until policy applies again. Detection: the case refreshes machine policy again, then polls for up to
    60 seconds until the key equals the snapshot from before the case exactly (absent, when it was). Containment: the
    case fails if it still differs after the wait, and never repairs the registry itself.
32. **`AllowWindows` is present before the case.** A previous run's residue or an administrator may have left
    `SrpV2\Script` ; `AllowWindows` in the policy file. Detection: the precondition tolerates that single record (and
    its registry value) and nothing else under `SrpV2`; case 12 then expects exactly one new record, the rule, and
    the expected state after the removal is the records from before the case with no residue added. Containment: any
    other `SrpV2` record is Inconclusive as in case 8, and no edit is made.
33. **A machine Group Policy refresh makes the next editor apply refuse.** In run 5 the case created the Script rule,
    requested a refresh that applied the local GPO to `HKLM\SOFTWARE\Policies\Microsoft\Windows\SrpV2`, and the
    removal then ended with the status 'The AppLocker policy changed elsewhere. The latest values were reloaded;
    review and apply again.' although nothing outside the editor changed the local GPO. Detection: the same case
    passes in runs 3 and 4, and the status line appears only after the refresh. Containment: staleness of a local
    edit is decided by the local GPO revision alone (failure mode AL12a), so the removal applies after the refresh.

34. **The editor asks about the default rules.** The Script collection has no rule on this computer, so the sheet asks
    before the first rule is saved (failure mode AL33), and nothing is written until the question is answered.
    Detection: the case waits for the question and answers No; without the question it fails as `app.rule-applied`.
    Containment: No saves the staged rule alone, which is what case 12 expects.

## Acceptance artifact

The case writes `artifacts/e2e/secpol-live-save/<run-id>/applocker-script-rule.json` through `LiveCaseEvidence` in
`finally`, so a run that stops early still leaves what it reached. The artifact records: every launch gate with its
sentence, the snapshotted tree digest and file count, the policy folder digest from `GpoGuard`, the `Registry.pol`
records before the case, the AppLocker registry snapshot and the Application Identity service state before the save,
the staged rule name, SID, action, condition, and path with the sheet status, the applied status, the rule record the
save added with its key path, type, length, and decoded text, the native collection record with its data (or why none
was expected), every policy refresh the case requested with its UTC time and result, the registry snapshot and the
service state after the save, the records after the removal with the native residue, the per-path restore actions with
their results, the product-side removal result, the reread comparison of the tree and of the record set, both registry
comparisons with their 60 second wait and any product-side repair, the `GpoGuard` digest before and after with every
difference, and the attempted and accepted artifact writes.
The standard E2E result artifact carries each `secpol.live-save.applocker.*` check and the assembly level
`gpo.real-unchanged` result. A run that stops at a gate writes the artifact with outcome `inconclusive` before it
reads any policy state, so the file holds the gate sentence and nothing else; an ordinary build never compiles the
case.
