# Elevated Security Policy live save: Windows Firewall

## Scope

One case of the 0.4.0 Local Security Policy editor's Windows Firewall area. It drives the shipping `BwcSecpol.exe`
published under `publish/win-x64` and creates, edits, and deletes one real rule in the machine's local firewall store.
The case is restored in `finally` on every path.

1. **Firewall, the Inbound Rules page, the New Rule wizard.** The wizard creates a Program rule for
   `%SystemDrive%\BWC-E2E-<run-id>\absent.exe`, action Block, named `BWC-E2E-<run-id>`.
2. **The same rule's Properties sheet.** The case stages one description, the remote address `10.0.0.0/8`, the same
   program written with the variable `%SystemDrive%`, and the service `Dnscache`, and applies them together.
3. **The same rule's toolbar Delete command.** The case confirms the deletion in the real confirmation dialog.

This family is a local Group Policy object write. The shipping application persists a firewall rule through the
NetSecurity CIM provider (`MSFT_NetFirewallRule` with `PolicyStore=localhost`), and that store is the local Group Policy
object's own firewall store: Windows persists it in `Machine\Registry.pol` under
`SOFTWARE\Policies\Microsoft\WindowsFirewall`, with each rule as one value under
`SOFTWARE\Policies\Microsoft\WindowsFirewall\FirewallRules` named by the rule's identity, and bumps `gpt.ini`. Classic
secpol.msc edits the same object, so the product is right and the first draft of this case, which required every file of
the policy folder to keep its exact bytes, was wrong (elevated run 4: the product created, edited, and deleted the rule
correctly and only the byte checks failed). The proof of the write is still the firewall store, read by the test through
the same class with the same policy store. The proof of containment is now exact and record level: after each step only
`Machine\Registry.pol` and `gpt.ini` may differ from the snapshot; `gpt.ini` may differ only in its version line (plus
extension names Windows itself adds, see case 15); and every `Registry.pol` record added, changed, or removed must sit at
or below `SOFTWARE\Policies\Microsoft\WindowsFirewall`, with the one new rule value and its description edit proven
by content. After the whole case the byte restore must make the folder equal to the baseline again.

Why the case is harmless when it is applied:

- The wizard always creates an enabled rule, but a Block rule whose program does not exist blocks nothing. The program
  path is under the system drive and is never created by the case, by its restore, or by anything else it runs, and the
  path is checked as absent before the edit.
- The edit gives the rule a program and a service. Windows blocks only what matches both, and the program still does not
  exist, so the rule still blocks nothing.
- The rule is removed by the case itself, through the shipping application's Delete command with its confirmation, so
  no rule outlives the run. A rule the case cannot prove it created is never deleted; the case stops Inconclusive
  instead.
- The rule lives in the local Group Policy object, and the application asks for a policy refresh after each save, so
  the rule is in the active store for the time of the case. That changes nothing about the harm: it is still a Block
  rule for a program that does not exist, it is enabled only between the create and the delete the case performs itself,
  and the case deletes it again. The restore asks for one more refresh and waits until the applied policy is back.

The wizard gets the expanded path and the sheet gets the path with the variable, so both forms are saved once. Both name
the same file in a folder the case never creates, and the check that it is absent uses the expanded path.

The launch gates, the whole-folder snapshot with byte-exact restore, and the per-case artifact writer come from
`tests/Bwc.E2E/Secpol/SecpolLiveCaseSupport.cs`. The firewall store reader is the test project's own, and the rule set
digest comes from the read-only capture of
`tests/Bwc.E2E/Secpol/FirewallRealSaveReadOnlyPreflight.cs`; no product code is called to prove the write. The restore
calls the public policy refresher of the product, like the AppLocker case, because the application is closed
then. No policy file and no firewall rule is read, and no application is started, until every gate passed. Out of scope: the firewall
overview and profile pages, outbound rules, connection security rules, every rule the case does not create, and any
write other than the one rule named above.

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
4. **The policy folder snapshot is incomplete.** A file is locked while it is read, a folder cannot be listed, or a
   reparse point sits below the root. Detection: `LiveGpoTreeSnapshot` keeps every unreadable entry and every unfollowed
   reparse point as a problem, and the case requires `Complete` and an existing root. Containment: Inconclusive before
   any edit, with the problems in the artifact, so no restore is attempted from a snapshot that is known to be partial.
   A missing `gpt.ini` or a missing `Machine\Registry.pol` is not a precondition of this family, because the write may
   create them: an absent `Registry.pol` reads as an empty record set, and an absent `gpt.ini` may appear with a
   parseable version. A baseline `Registry.pol` that does not parse stops the case Inconclusive before any edit, because
   no record comparison could be made.
5. **The local firewall store cannot be read.** The CIM session fails, the namespace or class is unavailable, or a
   query is denied. Detection: `CaptureLocalFirewallState` reports the exception type, and the test's own row read
   reports its own error, so neither an empty store nor an unreadable store is mistaken for the other. Containment:
   Inconclusive, no edit, and both errors are recorded, because a baseline that was not read cannot prove a restore.
6. **The program path already exists.** A file at `%SystemDrive%\BWC-E2E-<run-id>\absent.exe` would make the Block
   rule block a real program. Detection: the test checks the expanded path with `File.Exists` before the edit.
   Containment: Inconclusive, no edit, and the path is recorded.
7. **A rule named `BWC-E2E-*` already exists.** A previous run could have left a rule behind, or a user could have
   created one. Detection: the test's own row read over the local store, compared by name prefix before anything is
   staged. Containment: Inconclusive with the observed names, no edit, and no deletion, because the case never deletes a
   rule it did not create.
8. **The page, the row, or the wizard is refused.** Inbound Rules is missing, the New Rule command stays disabled, the
   wizard never opens, or a planned input is refused: the type, the program path, the action, or the name. Detection:
   every step has a bounded wait, and the wizard status is read after the steps are staged. Containment: the case fails
   before any write and records the status text; a refused input is a finding, never a reason to write a different way.
   Cancel closes the wizard when it is still open.
9. **Finish does not report the created status.** Detection: the wizard status must contain `Created and verified`
   within the bounded wait. Containment: the case fails, the firewall store is reread, and the restore removes a rule
   the case can attribute to itself. No second create path is used.
10. **The store does not hold exactly one new rule with the expected fields.** Detection: the rule set before and after
    the create is compared by rule identity, and exactly one identity may be added and none removed; the added rule's
    display name must be `BWC-E2E-<run-id>`, its direction inbound, its action block, its enabled state true, its
    description empty, and its linked application filter program equal to the expanded path. Containment: the case
    fails with every observed value, and the restore still runs.
11. **The create changes another rule, or another rule appears.** Detection: the whole rule set digest from the shared
    read-only capture, plus its rule count and its rule identity list, are compared before and after the create and
    after the description edit, and the row reader reports whether any other rule carrying the run name prefix exists.
    Containment: the case fails, and no other rule is touched, deleted, or repaired.
12. **A file other than `Machine\Registry.pol` or `gpt.ini` changed, or a file or folder was added or removed.** Detection:
    the snapshotted tree is captured again after the create, after the description edit, and after the delete, and
    compared path by path with presence and bytes. Only `Machine\Registry.pol` and `gpt.ini` may differ; any other
    differing file, any added or removed file, and any added or removed folder fails the step. The note lists every file
    that differed with its sizes and hashes. Containment: the case fails with every added, removed, and changed path,
    and the restore writes the snapshot bytes back.
13. **`Registry.pol` changed outside the firewall key, or the rule value is not the proven one.** Detection: the test's
    own `PolFileReader` parses the snapshot's `Machine\Registry.pol` and the file read again after each step, and a
    parse failure is a failed check, never a pass. Records added, changed (same key and value name, other type or
    data), and removed against the snapshot must all be at or below `SOFTWARE\Policies\Microsoft\WindowsFirewall`.
    After the create exactly one value under `SOFTWARE\Policies\Microsoft\WindowsFirewall\FirewallRules` is new and none
    there is changed or removed, and its data text contains the unique name `BWC-E2E-<run-id>` and the absent program
    path. After the edit the only difference under `FirewallRules` is that same value (same value name, changed data),
    and its data text contains the new description and program and still the name. Containment: the case fails and the
    note lists every added, changed, and removed record by key, value name, type, and data size, and the restore writes
    the snapshot bytes back.
14. **The delete leaves the rule or something else behind in `Registry.pol`.** Detection: after the delete no record
    anywhere in the file contains the run name in its key path, value name, or data text, and no value record at or
    below `FirewallRules` differs from the snapshot. Any remaining difference from the snapshot is native residue and
    must be limited to keys and values under `SOFTWARE\Policies\Microsoft\WindowsFirewall` that are not under
    `FirewallRules`, plus key-only records (empty value name, no data) whose key is exactly
    `SOFTWARE\Policies\Microsoft\WindowsFirewall\FirewallRules`, which Windows leaves when the last rule is removed, as
    does a `PolicyVersion` value under the firewall key (the case hard-codes no residue size or content). Windows rewrites the file on every firewall policy change, so
    the residue is observed, never assumed: the note records each residue record by key, value name, type, and size,
    and the artifact carries the same lines. The residue is not accepted past the restore: the byte restore writes the
    snapshot back, and case 16 checks the whole folder. Containment: the case fails with the offending records, and
    the restore still runs.
15. **`gpt.ini` changed in more than its version, or the version did not increase.** Detection: both texts are split
    into non-empty trimmed lines and compared line by line. The `Version=` line may differ and must increase
    numerically. The `gPCMachineExtensionNames=` line may differ only by gaining well formed `{GUID}` tokens while every
    token it had stays in the same order, because the firewall write registers its own extension with the local
    policy (the run 4 growth of 38 bytes is exactly one braced GUID). Every other line must be equal and the line count
    must be equal. Containment: the case fails with both versions and every differing line, and the restore writes the
    snapshot bytes back.
16. **The restore does not make the whole folder equal to the baseline.** Detection: after the product-side removal and
    the byte restore, `LiveGpoTreeSnapshot` is reread and compared path by path, and `GpoGuard.Capture` is compared with
    the run baseline digest (checks `restore.bytes` and `gpo-tree`). Containment: a difference fails the case with every
    added, removed, and changed path. The mid case comparison (`gpo-tree.midcase`) applies the residue rule of case 14
    instead of the byte equality, because the residue is expected until the restore.
17. **The Properties sheet is refused.** Detection: the sheet must open for the created rule, the description editor
    must be enabled, Apply must enable after the draft is staged, and the status must contain `Applied and verified`.
    Containment: the case fails and records the status, the draft, and the Apply state; no other edit path is used.
18. **The edit changes another field or another rule.** Detection: the row read after the edit must report the new
    description, address, program and service, and the same display name, direction, action, and enabled state as the
    read after the create, the rule identity list must be unchanged, and the delete step proves the rule set digest still carries no
    other difference. Containment: the case fails with both row values, and the restore still runs.
19. **The delete confirmation does not name the rule.** Detection: the confirmation text is read and must contain the
    run name. Containment: the case fails without clicking the confirming button, closes the dialog with its cancel
    button, and the restore removes only the rule carrying the run name through the CIM store.
20. **The delete does not return the rule set to the baseline.** Detection: the rule set digest from the shared capture
    is polled for up to 30 seconds after the confirmation and must equal the baseline digest, and the test's own row read
    must report no rule carrying the run name. Containment: the case fails with both digests and both row lists, and the
    restore repeats the removal and the comparison.
21. **Restore fails, or a folder it created stays behind.** The product-side removal cannot delete the rule, a
    snapshotted file cannot be written back, or a folder the case created is not empty. Detection:
    `LiveGpoTreeSnapshot.Restore` returns one action per path, writes the snapshot's own bytes, deletes a file the
    snapshot did not have, and removes a created folder only when it is empty; the CIM removal returns its own result.
    Containment: every failure is a `FAILED` action with the path and exception type, a non-empty created folder is
    reported and never deleted, and the case fails with the action list.
22. **A rule carrying the run name is still in the store after the restore.** Detection: after the product-side removal
    and the byte restore, the digest from the shared capture is polled for up to 30 seconds and must equal the baseline,
    and the row read lists every rule carrying the run name. Containment: one repair deletes only the one rule whose
    name, display name, or instance identity is exactly `BWC-E2E-<run-id>`, the repair is recorded in the artifact, and
    the case fails only if the digest still differs after the repair. A rule the case cannot attribute is left in place,
    and a name shared by more than one rule is refused rather than guessed.
23. **Restore is proven by the call result only.** Detection: after the restore the tree is reread and compared path by
    path with presence and SHA-256, and the firewall store is compared by digest again. Containment: a difference fails
    the case with both sizes and both hashes, or both digests.
24. **The GPO tree differs after restore, or the run level guard later fails.** Detection: `GpoGuard.Capture` is taken
    before the case and again after the restore, and `GpoGuard.Compare` lists every added, removed, or changed path; the
    assembly level `gpo.real-unchanged` check reports the same tree at the end of the run. Containment: the case fails
    with the difference list, and unexpected files are reported, never deleted, because the case cannot tell which files
    it did not create.
25. **The artifact escapes its folder, or the case stops before it is written.** A slug or a run id could resolve
    outside `artifacts/e2e/secpol-live-save/<run-id>`, a second write could replace the first artifact, or an exception
    could skip the write. Detection: `LiveCaseArtifacts.Refuse` resolves the full path before a write, the file opens
    with `FileMode.CreateNew`, and the evidence is written in `finally`. Containment: a refused or failed write is a
    failed check on the artifact only, the state reached so far is kept, and the in-memory snapshot is still used for
    restore.
26. **The case touches state it does not own.** It could write a policy file itself, write the registry, run a policy tool,
    delete a rule other than its own, or leave a dialog open. Detection: the only writes are the one rule the shipping
    wizard creates, the four fields that rule's sheet applies, the deletion of that same rule,
    the snapshot restore of the two files the firewall write changes, the data root passed through
    `E2EConfig.DataRootFor`, and the artifact writer; the case calls no file-write API of its own, reads the registry and
    never writes it, asks for a policy refresh only in the restore, runs no policy tool, and every dialog step has a
    bounded wait. Containment: the case fails with the observed status, and nothing outside those paths is created,
    changed, or deleted.
27. **The case runs in an ordinary build or in an unelevated shell.** Detection: the test method starts with
    `E2EGuards.RequireE2EOnlyFlavor`, and the first gate requires an elevated token. Containment: an unelevated test run
    is Inconclusive and writes no live artifact; an ordinary build never compiles the case into a ship suite.
28. **Finish fails with only a native code and the product log is silent.** The status could name only an exception
    type, so the throw site was unknown. Detection: the shipping wizard writes one `Log.Warn` line for every failed
    apply with the operation name, the apply status, the native error code, and the type and message of the underlying
    provider exception, and no rule name, path, or other draft value; the failing case reads
    `%LOCALAPPDATA%\BetterWindowsConfig\secpol\logs` by hand. Containment: the log write never changes the apply
    result or the status text, and a method that returns no status is no longer a failure by itself, because the reread
    must show the rule enabled before the wizard reports `Created and verified`.
29. **Finish reports a readback mismatch for a rule that exists, and the field is unknown.** The create reread
    failed `VerifyLocalFirewallRuleEdit` with `ReadbackMismatch` after the rule was written. Two native shapes
    were not equivalent to the draft: a rule created with an empty Description reads back with a NULL Description,
    and the full Domain, Private, Public profile set can read back as `Any` or in another order (F79 and F80 in
    `secpol-firewall.md`). Detection: the shipping wizard writes a second `Log.Warn` line that names each mismatched
    field token with the expected and the observed kind and value (lengths only for the display name and the
    description), so a still failing run is diagnosed from `%LOCALAPPDATA%\BetterWindowsConfig\secpol\logs` without
    another guess. Containment: the log never changes the apply result, and an equivalent native shape is accepted
    only where it is the same native state; a value that differs in effect still fails the create.
30. **Finish still reports a readback mismatch on the address, port, and service fields.** The run 3 log line was
    `firewall-readback-mismatch fields=5; local-ports expected=list[1](Any) observed=Unknown/Unknown; remote-ports
    expected=list[1](Any) observed=Unknown/Unknown; local-addresses expected=list[1](Any) observed=Unknown/Unknown;
    remote-addresses expected=list[1](Any) observed=Unknown/Unknown; service expected=string(Any) observed=Unknown/Unknown`.
    The native filters report Any as a present property with a NULL value, which the read treated as unknown (F83 in
    `secpol-firewall.md`). Detection: the same mismatch line on a rule the case just wrote, listing only those five
    tokens. Containment: only a present NULL value in those five firewall filter fields reads as `Any`; an absent
    property, a wrong type, or a different value still fails the create, and the case still deletes the rule it made.
31. **The real-save preflight passes on constants it sets itself.** `LiveWriteBlocked`,
    `PolicyWriteAttempts` and `ShippingAppLaunches` were literals in the preflight record, so the no-write
    check compared constants with themselves. Those fields are removed. The no-write check now requires the
    observed GPO and localhost rule snapshots to be unchanged, and the reason stays as a note. Detection:
    `secpol.firewall.real-save.preflight-no-policy-write` depends on the GPO and rule digests and the candidate
    absence. Containment: `FirewallRealSaveReadOnlyPreflight.cs` and its check in `SecpolFirewallRealSaveTests.cs`.
32. **The application reports a save, and Windows does not use it.** The NetSecurity provider writes the policy files only,
    so without a policy refresh the created rule is not in force (F96 in `secpol-firewall.md`). Detection: after the
    create the test reads the active store (`PolicyStore=ActiveStore`) with its own CIM query and waits up to 60 seconds
    for a rule with the run name; after the delete it waits the same time until no such rule is there (checks
    `write.in-use-after-create` and `write.in-use-after-delete`). The test itself requests no refresh before both checks,
    so a pass can only come from the application or from a periodic refresh of Windows, which runs every 90 to 120
    minutes. Containment: a timeout fails the case and the restore still runs.
33. **A correct address is reported as not saved.** Windows returns `10.0.0.0/8` as `10.0.0.0/255.0.0.0` (F102 in
    `secpol-firewall.md`). Detection: the sheet must report `Applied and verified` for the edit with that address, and
    the test's own read of the rule's address filter must return exactly one remote address that is one of the two
    forms (check `write.remote-address`). Containment: the case fails with the status text and the returned addresses.
34. **The applied policy keeps something of the case.** The refresh after the create copies the rule to
    `HKLM\SOFTWARE\Policies\Microsoft\WindowsFirewall`. Detection: every value at or below that key is read before
    anything else, a key that cannot be read stops the case Inconclusive before any edit, and after the byte restore the
    case requests a machine policy refresh and waits up to 60 seconds until the values are equal again and the active
    store has no rule with the run name (`restore.refresh`, `restore.applied-policy`). An empty key that Windows leaves
    behind holds no policy and is reported, not compared. Containment: the case only reads this key and never repairs it,
    because the policy files are the source; a difference fails the case with every differing value.
35. **Windows refuses a program with a variable, or a program together with a service.** The application takes both
    (F106 and F107 in `secpol-firewall.md`), and only a real save shows that the local store does too. Detection: the
    sheet must report `Applied and verified`, and the test's own read must return the program with the variable as it was
    typed and the service (check `write.program-and-service`). Containment: the case fails with the returned values, and
    the restore still runs.
36. **The restore stops before the policy refresh.** An application that does not close, a rule that cannot be removed or
    a file that cannot be written back must not skip it. Detection: each restore step records its own check and the
    refresh runs after them in the same `finally`. Containment: the refresh applies only what the policy files hold at
    that time, so it is safe after a failed step, and the failed step keeps the case failed.

## Acceptance artifact

The case writes `artifacts/e2e/secpol-live-save/<run-id>/firewall-inert-block-rule.json` through `LiveCaseEvidence` in
`finally`, so a run that stops early still leaves what it reached. The artifact records: every launch gate with its
sentence, the snapshotted tree digest and file count, the policy folder digest from `GpoGuard`, the firewall store
digest with its rule count before the case, the identity change the create made, the expanded program path and the run
name that were planned, the wizard status when the draft was staged and when the create finished, the row read after the
create, after the description edit, and after the delete, the delete confirmation text, the per-path restore actions with
their results, the CIM removal result, the reread comparison of the tree, after each step the files that differed, the `Registry.pol` records
added, changed, and removed (key, value name, type, data size), the native residue after the delete, and the `gpt.ini`
version and line comparison (`PolFileRecords` and `GpoTreeActions`), the `GpoGuard` digest before and after with
every difference, the native comparison with its 30 second wait and any repair, and the attempted and accepted artifact
writes. The standard E2E result artifact carries each `secpol.live-save.firewall.*` check and the assembly level
`gpo.real-unchanged` result. The artifact is written only when the authorized Elevated runner executes the case; a build
or an unelevated pass writes nothing and starts no shipping application.
