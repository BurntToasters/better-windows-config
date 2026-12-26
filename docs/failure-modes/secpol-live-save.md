# Elevated Security Policy live save and restore

## Scope

This case writes the real local Group Policy files through the shipping `BwcSecpol.exe`, then restores them. It runs only
inside the already authorized Elevated E2E runner, after the administrator marker
`%ProgramData%\BwcElevatedRunner\real-save.marker` exists. It covers two families and nothing else:

1. **Account Policies, Enforce password history.** The override `PasswordHistorySize` in `[System Access]` of
   `Machine\Microsoft\Windows NT\SecEdit\GptTmpl.inf` under `%SystemRoot%\System32\GroupPolicy`. The effective value
   comes from `NetUserModalsGet` level 0, `usrmod0_password_hist_len`.
2. **Advanced Audit Policy Configuration, Audit Credential Validation** (subcategory GUID
   `{0CCE923F-69AE-11D9-BED3-505054503030}`, group Account Logon). The override goes to
   `Machine\Microsoft\Windows NT\Audit\audit.csv`. The effective value comes from `AuditQuerySystemPolicy` for that GUID,
   called directly by the test. No `auditpol.exe` or other policy tool is launched.

Both families are effect-neutral: the saved override equals the effective value read immediately before the edit, so a
background Group Policy refresh changes no setting on the machine. The case never clears an override, replaces an
unrelated key or row, runs `gpupdate`, `secedit`, `auditpol`, or any other policy tool, and changes no service or
scheduled task.

Out of scope for this case, and still open: live saves for Windows Defender Firewall, AppLocker, EFS, user rights,
and security options. None of those families has a live case at this commit, so all of them stay sandbox-only. The shared
support they will use now exists (`tests/Bwc.E2E/Secpol/SecpolLiveCaseSupport.cs`, section "Shared support" below). The
per-family cases are being added one at a time, and each new family documents its own failure modes in its own file, so
this file keeps describing the two families above.

## Failure cases

1. **Wrong flavor or executable.** A test host or ship folder mixes E2E and ship assemblies, or `BwcSecpol.exe` is
   missing. Detection: the E2E host guard (`E2EGuards.RequireE2EOnlyFlavor`), the host flavor check, and the ship flavor
   check of `BwcSecpol.dll`, `Bwc.Secpol.dll`, `Bwc.SecurityPolicy.dll`, `Bwc.Gpo.dll`, `Bwc.UI.dll`, and `Bwc.Core.dll`
   (each must declare exactly `BwcFlavor=ship`). Containment: the app is not launched; the case fails and records the
   exact assembly metadata.
2. **Fixture leakage.** An inherited `BWC_E2E_SECPOL_*` variable could make the app show or save synthetic data.
   Detection: the environment scan before launch. Containment: refuse launch and fail; the app receives only the
   isolated data root from `E2EConfig.DataRootFor`.
3. **Not elevated, or marker missing.** A normal token or a missing `real-save.marker` must not count as an authorized
   save. Detection: `MachineNative.IsCurrentProcessElevated()` and a file-exists check on the marker. Containment:
   `Assert.Inconclusive` before any file is read for a snapshot, before the app starts, and before any write. Nothing is
   launched and no file is changed. The marker's contents are not read.
4. **Effective value unreadable.** `NetUserModalsGet` fails or returns a shape the test cannot decode, or AuditQuerySystemPolicy
   fails or returns an unmapped flag value. Detection: the effective-value read happens before the edit and must succeed.
   Containment: no edit is attempted, the app is not used to write, the case fails with the native status or flag
   value, and the GPO snapshot still runs.
5. **Key already configured locally.** The setting file already has `PasswordHistorySize` in `[System Access]`, or
   `audit.csv` already has a row for the Credential Validation GUID. Replacing it would not be a clean first definition, and
   the test must not clear or merge a user's existing override. Containment: no edit; the case ends Inconclusive with the
   reason recorded in the artifact and the check notes. The file bytes are unchanged and restore is still compared.
6. **Save writes a different value or extra keys.** The override the app writes is not the effective value, or the save
   adds or changes keys, sections, or audit rows beyond the one expected line or row. Detection: the test's own parser
   (not product code) compares the whole file before and after: exactly one new line or row, with the expected key,
   section, GUID, and value. Containment: the case fails; restore runs in `finally` from the in-memory original bytes.
7. **gpt.ini not bumped, or extension pair missing.** The save writes the setting file without updating the GPO version,
   or without the client-side extension GUID in the machine extension names list. Detection: the test parses `gpt.ini`
   and requires `Version` to increase numerically and the names list to contain the family CSE GUID
   (`{827D319E-6EAC-11D2-A4EA-00C04F79F83A}` or `{F3CCC681-B74C-4060-9F26-CD84525DCA2A}`, compared case-insensitively).
   A missing `gpt.ini` before the save is a precondition failure (Inconclusive, no launch), because the case cannot prove
   the bump without it. Containment: the case fails; restore still runs.
8. **Effective value changes after save.** The save changes the effective policy instead of only the override.
   Detection: the effective value is read again after the save and after the app closes, and must equal the value
   read before. Containment: the case fails and records both values. Restore runs; a restored file that is written back
   while the effective value is still different is reported, not hidden.
9. **App crash, or a dialog left open.** The app exits during the save, a modal dialog stays open, or Apply never reports a
   status. Detection: the wait for the Apply status (`Applied and verified`) and for the Properties sheet to close;
   `SecpolRun.Dispose` in `finally` closes the app. Containment: the case fails with the last visible status text. A
   leftover owned dialog is recorded; the test does not force-kill the app, so the app's own shutdown path is part of
   the evidence.
10. **Restore fails, or leaves a created folder.** A file cannot be restored, or the save created a parent folder
    (`Machine`, `Microsoft`, `Windows NT`, `SecEdit`, or `Audit`) that stays behind. Detection: each restore action
    returns a result; the parent folders that were absent in the snapshot are checked and removed only when empty.
    Containment: restore failures are recorded as failed checks with the path and exception type. Non-empty created
    folders are reported, never deleted.
11. **Restore proven by call result only.** A restore that returns without an error is not evidence that the bytes are
    back. Detection: after restore, the test rereads each file and compares SHA-256 and byte length with the snapshot,
    and compares presence for absent files. Containment: a mismatch fails the case with both hashes.
12. **GpoGuard run-level check fails after the case.** The per-case snapshot of the real GPO tree before and after
    differs, or the assembly-level `gpo.real-unchanged` check later fails. Detection: `GpoGuard.Capture` is taken before
    the case and after restore, and the tree digests and entry lists are compared. Containment: the case fails with the
    list of differences (added, removed, changed paths). Unexpected files are reported, not deleted, because the case
    cannot tell which files it did not create.
13. **Partial artifact on exception.** The test throws after the save, or the JSON write fails. Detection: the artifact
    is written in `finally` with the state reached so far, and each field is `null` when the step did not run. Containment:
    a write failure is recorded as a failed check; the in-memory snapshot is still used for restore.
14. **Ambiguous audit flag mapping.** `AuditQuerySystemPolicy` returns a value outside 0 to 4, or the read value 0 is taken
    to mean something other than "no auditing". Detection: the raw value is stored in the artifact and must map to one
    of the documented settings. Containment: an unmapped value is an effective-value failure (case 4); no edit is made.
    The file has its own numbers: "no auditing" is saved as 0, as classic saves it, also when Windows answers 4. The case
    expected 4 in the file before 0.4.2, which classic reads as not configured.
15. **Apply not enabled for an effect-neutral draft.** The sheet does not enable Apply for a draft that equals the
    effective value, so no write is attempted. Detection: the Apply enabled state is checked after the draft is set.
    Containment: the case fails before any write with the observed enabled state; the artifact records `observedWrite:
    false`. This is a product finding, not a reason to write another way. Since 0.4.2 a sheet that was only opened has no
    change (AC25 in `secpol-account-policies.md`), and its box already shows the effective value. So the case stages
    another allowed value first, waits for Apply, and stages the effective value again. Only the last one is applied.

## Shared support

`tests/Bwc.E2E/Secpol/SecpolLiveCaseSupport.cs` holds the pieces every live case uses: the launch gates, a whole-folder
snapshot with byte-exact restore, a test-side `Registry.pol` reader, one registry value's snapshot and repair, and the
per-case artifact writer. Its self-test is `SecpolLiveCaseSupportTests.cs` and records `secpol.livecase.support.<case>`.
The cases below cover the support itself, not the families that use it.

16. **A launch gate passes before it is evaluated, or a failed gate is recorded as a check.** A case reads a policy file,
    reads a registry value, or starts the application after elevation, the real-save marker, the host or ship flavor, the
    fixture environment, or the runner guard has failed. Detection: `LiveCaseGates.Evaluate` returns every gate in order
    and is called before the case touches anything, and `LiveCaseGates.Record` records only the passing gates as checks
    and the first failure as a note. Containment: the case ends Inconclusive with the gate's own reason, writes its
    artifact with `outcome: "inconclusive"`, and reads no policy file, reads no registry value, and starts no app.
17. **The folder snapshot misses a file or a folder.** A file is locked while it is read, a reparse point is followed, a
    folder cannot be listed, or the root does not exist. Detection: every entry is read with read, write and delete
    sharing, and every unreadable entry, every reparse point and every failed listing is kept in the snapshot as a
    problem; the case requires the snapshot to be complete before the save. Containment: an incomplete snapshot ends the
    case Inconclusive before any edit, with the problems listed in the artifact, and the case does not restore from that
    snapshot (case 25); `Restore` itself refuses an incomplete snapshot, so a partial snapshot never deletes a file.
18. **The PReg reader misreads a record.** The header is not `PReg` version 1, a name is not null-terminated, a declared
    size runs past the end of the file, the closing `]` is missing, or trailing bytes follow the last record. Detection:
    `PolFileReader` checks the header, both name terminators, the declared size against the bytes that remain, the
    closing bracket, and the end of the data, and returns a problem instead of a plausible record list. Containment: a
    problem fails the check that read the file and the case treats the file as unreadable; it never compares or restores
    from a partially parsed file, and the bytes it did read are reported.
19. **The restore writes the wrong bytes.** A restore re-encodes a file, writes a file that was absent, removes a folder
    that existed before the save, or removes a folder the save filled. Detection: `LiveGpoTreeSnapshot.Restore` writes
    the snapshot's own bytes and never a re-serialized form, and returns one action per path; a reread compares presence
    and bytes per file. Containment: a created folder is removed only when the snapshot did not have it and it is empty;
    every other difference fails the case with the per-file report, which names each added, removed or changed path with
    both sizes and both SHA-256 values.
20. **The tree cannot be restored from the snapshot.** The case throws before the save, or one file cannot be written
    back. Detection: the snapshot is held in memory, `Restore` runs in `finally` on every path, and each action carries
    its own result. Containment: the remaining paths are still restored, a failure is kept as a `FAILED` action with the
    exception type, the artifact records what was and was not restored, and a failed restore is a failed check.
21. **The artifact writer writes outside the artifacts root, or overwrites an artifact.** A slug or run id resolves to
    another folder, or a second write of the same case would replace the first artifact. Detection:
    `LiveCaseArtifacts.Refuse` resolves the full path and requires it below
    `artifacts/e2e/secpol-live-save/<run-id>`, and the file is opened with `FileMode.CreateNew`. Containment: the write is
    refused and the path and reason are recorded in `attemptedWrites`; an existing artifact is left untouched and the
    refusal is a failed check for the artifact only.
22. **The registry repair touches state it did not cause.** The value differs from the snapshot but was not written by
    this case, or the containing key no longer exists. Detection: `LiveRegistryState` records the edit it performed or
    observed, and restores only when the current value matches that edit exactly, so the change is attributed before any
    write. Containment: an unattributed value is left in place and recorded as not attributable; the action list names
    what was skipped, and no key is created or deleted to force a restore.
23. **The registry snapshot reads the wrong view or the wrong data.** The value is read through the 32-bit view, read
    expanded (`REG_EXPAND_SZ`), or compared by its display text. Detection: `LiveRegistryState` opens
    `RegistryView.Registry64` explicitly, reads with `DoNotExpandEnvironmentNames`, and keeps the kind next to the data.
    Containment: a value that cannot be read carries an error instead of an empty value, which ends the case Inconclusive
    before the save; two values are compared by their canonical bytes and kind, never by formatted text.
24. **The support self-test touches real state.** The self-test writes the real policy folder, an HKLM value, or a
    window. Detection: every path it builds is below `E2EConfig.DataRootFor`, the registry cases use only a sandbox key
    under `HKCU\Software\BWC-E2E`, and it launches no application and asks no Elevated runner. Containment: each case
    records `secpol.livecase.support.<case>`, the sandbox folder and key are removed at the end, and a failure leaves a
    failed check instead of a changed machine.
25. **A restore runs from a partial snapshot or when the case never edited anything.** A file that was unreadable
    during the capture (locked by the policy service, say) becomes readable at restore time and is deleted because the
    snapshot does not list it, or a case that stopped at a precondition runs product-side removal, registry repair and
    native comparisons for an edit it never made, which can turn an Inconclusive case into a failed one or throw on a
    baseline that was never taken. Detection: `LiveGpoTreeSnapshot.Restore` checks `Complete` first, and each case sets
    `_editStarted` immediately before it first launches the shipping application, so the flag proves an edit may have
    happened. Containment: an incomplete snapshot makes `Restore` write and delete nothing and return one action that
    says it refused and FAILED, which fails a case that reaches it; a case whose `_editStarted` is false records
    `not-run: the case stopped before the shipping application was launched, so nothing was edited` for the restore
    actions and result, runs no byte restore, product-side removal, registry repair or native comparison, and records
    no failed check; when the snapshot was complete it may only reread the tree and note the result. When
    `_editStarted` is true, a missing baseline is a failed check that names it, never an exception out of `finally`.
26. **The PReg reader reads the delimiters as one byte.** In the real format (MS-GPREG) `[`, `;` and `]` are UTF-16LE
    characters of two bytes each (`5B 00`, `3B 00`, `5D 00`). A reader that takes one byte rejects the real machine file
    (the record at offset 8: the byte at offset 125 is not ';') and stops three elevated cases Inconclusive, and a fixture
    that writes one-byte delimiters passes the self-test on the same wrong reader. Detection: the reader compares each
    delimiter as a two-byte pair, the fixture `PolBytes` writes every delimiter as `Encoding.Unicode` text, and the
    self-test parses a one-byte-delimiter file and requires a problem. Containment: the self-test also parses the real
    `Machine\Registry.pol` read-only when it exists and requires every record to parse and the reader to end exactly at
    the end of the file, so a reader and a fixture can no longer agree on a format Windows does not write.
27. **A name is scanned across a character boundary.** The scan advances one byte at a time and finds a `00 00` pair
    that straddles two characters (the high zero byte of one character and the low zero byte of the next), which cuts a
    name short. Because data of an odd length is allowed, the next record can begin at an odd file offset, so alignment
    is measured from the first byte of the name, not from the start of the file. Detection: the scan advances by 2 from
    the first byte of the name and the terminator is a `00 00` pair at a character boundary of that name; a file whose
    name ends with an odd byte left is reported as unterminated. Containment: the record is not kept and the problem
    names the record offset.
28. **A name is not terminated.** The file ends, or a record ends, before the `00 00` that closes a key path or a value
    name, or the key path is empty. Detection: the scan stops at the last whole character and reports the missing
    terminator. Containment: the problem names the record offset and which name it was, and only the records before it
    are kept.
29. **The type or the size is truncated.** Fewer than four bytes remain for the DWORD, or the delimiter after it is
    missing. Detection: each number is read only when four bytes remain, and each delimiter is checked as a whole pair.
    Containment: the problem names the record offset and the field.
30. **The declared size runs past the end of the file.** The size DWORD is larger than the bytes that remain, or is so
    large that an unsigned-to-signed conversion turns it negative. Detection: the size is compared as an unsigned value
    against the bytes that remain before any copy. Containment: the problem names the declared size and the bytes left,
    and no data is copied.
31. **The closing bracket is missing, or only half of it is present.** The data is followed by one byte of the `]` pair,
    by another character, or by the end of the file. Detection: the reader requires both bytes of `5D 00` at the end of
    the data. Containment: the problem names the record offset, and the record is not kept.
32. **The header is wrong.** The first four bytes are not `PReg`, the version is not 1, or the file is shorter than the
    eight header bytes. Detection: the header is checked before any record is read. Containment: no record is returned and
    the problem names the header.
33. **A file with only the header, or a stray byte after the last record, is misjudged.** A file that holds the header
    and no record is a valid empty file, and one stray byte after the last record is not. Detection: the reader accepts
    the first and reports a record that does not start with `[` for the second, so a file is valid only when the reader
    ends exactly at its end. Containment: a case that reads such a file treats the second as unreadable and never
    compares or restores from it.

## Acceptance artifact

Each executed family writes `artifacts/e2e/secpol-live-save/<run-id>/<family>.json`, through a writer that refuses paths
outside the E2E artifacts root. The JSON records: the snapshot SHA-256 and byte length of the setting file and of
`gpt.ini`, each parent folder's presence, the effective values before and after the save (raw and displayed), the
attempted edit (the target value and the draft Apply state), the observed write (the parsed line or row and `gpt.ini`
version before and after), each restore action with its result, the final byte and presence comparisons, the per-case
GPO tree comparison, and the run result. It never contains password data; only counts and audit flags are recorded.
The standard E2E result artifact also carries each `secpol.live-save.<family>.*` check and the assembly-level
`gpo.real-unchanged` result.

The artifact is produced only when the authorized Elevated runner executes these tests. An ordinary build, or a
non-elevated pass, writes no live-save artifact and launches no shipping application.

The shared support writes the same shape of artifact for its own self-test:
`artifacts/e2e/secpol-live-save/<run-id>/secpol-livecase-support.json`. It records the attempted artifact writes with
the path rule each one was checked against, the accepted write, the snapshot and restore actions of the sandbox tree,
the parsed `Registry.pol` records, the registry snapshot and repair result, and the self-test outcome. It is written
unelevated, under the run data root only, and it launches nothing.
