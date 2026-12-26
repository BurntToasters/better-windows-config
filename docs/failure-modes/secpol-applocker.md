# AppLocker provider and editor failure cases

Write failures and the isolated acceptance path before adding the AppLocker provider/UI.

## Failure cases

- **AL1. AppLocker local and effective policy are conflated.** Read the local GPO store and effective
  Windows policy independently. A CSP policy is not visible to `Get-AppLockerPolicy`; label that
  limitation and do not infer a policy from the `AppIDSvc` state.
- **AL2. An absent collection is rendered as an explicit disabled collection.** Distinguish missing
  local collection, explicit `NotConfigured`, `AuditOnly`, and enforced modes. Keep effective values
  separate even when no local collection exists.
- **AL3. AppLocker read fails or the PowerShell module is unavailable.** Preserve exact process/native
  error data and return a failed or denied outcome. Never turn an error into an empty policy or start
  Application Identity as a side effect.
- **AL4. XML is malformed, has an unsupported schema version, or contains duplicate collection/rule
  identities.** Parse and validate the entire policy before exposing editable values. Refuse the full
  change set when identity is ambiguous or the collection/rule cannot be safely preserved.
- **AL5. A publisher, path or hash rule loses native condition data.** Preserve rule GUID, action,
  trustee SID, name, description, complete condition attributes, version range, hash algorithm, hash
  bytes, source filename/length and every exception. Unsupported rule shapes remain visible as
  unsupported and block edits when the affected policy cannot be parsed safely. The sandbox
  roundtrip verifies preservation of unrelated XML data; live cmdlet preservation of unknown
  extensions is not claimed without native setter evidence.
- **AL6. A rule is moved to a collection with incompatible condition types.** Enforce the captured
  collection-specific condition matrix before writing; packaged-app rules use their native condition
  type, and unsupported DLL or extension data is preserved even when no classic node is present.
- **AL7. An exception is treated as an allow rule or detached from its parent condition.** Keep each
  exception attached to the exact typed condition. Refuse incomplete or mismatched exception data.
- **AL8. A principal label is used as identity.** Store and validate the native SID. Name resolution is
  presentation metadata only and may fail without changing the principal identity.
- **AL9. A policy edit replaces unrelated AppLocker state.** Apply a complete validated AppLocker
  XML document through the Windows `Set-AppLockerPolicy` API. Preserve unrelated parsed rules and
  collection observations in the request; never reconstruct `Registry.pol` records. The sandbox
  store preserves unrelated and opaque XML, while unknown extension preservation through the live
  native cmdlet remains unverified.
- **AL10. A rule-removal operation clears its collection.** Remove the selected rule's stable value
  only. Verify all other rule values, enforcement modes and collections independently.
- **AL11. `Set-AppLockerPolicy` or policy refresh is assumed to have succeeded.** Validate before the
  first write, stage XML in the canonical local Machine GPO AppLocker folder, call the inbox
  `Set-AppLockerPolicy` cmdlet, and reread local and effective sources independently. Do not force a
  Group Policy refresh. Report the setter result and each readback separately; live authoring has not
  been exercised on this host.
- **AL12. A stale UI snapshot overwrites a policy changed elsewhere.** Compare the expected revision
  under the GPO store's shared write lock; refuse stale edits without writes.
- **AL12a. A Group Policy refresh that only changes the effective policy refuses the next local edit.**
  Applying the local rule just saved (a manual or background refresh) changes the effective policy and
  nothing in the local GPO, and the editor then refused the next apply as stale. Staleness of a local edit
  is decided by the local GPO revision only, because the write target is the local store. The effective
  policy stays display data: the snapshot revision still changes when it changes, so the view reloads, but
  an apply whose expected revision carries the current local part proceeds. A missing or empty local part
  in the expected revision is refused as stale, and a changed local revision still refuses (AL12).
- **AL13. A failed native save or rollback is reported as clean success.** Surface the native setter
  error, saved/verified state, backup location and rollback/partial outcome. Do not claim a native
  refresh or exact changed-file list when the cmdlet does not report it.
- **AL14. A sandbox path reaches the live local GPO.** Ship uses only the fixed system policy source;
  E2E writes require an explicit `SandboxGpoStorePolicy` strictly below the run data root. Tests never
  import, refresh or otherwise change live AppLocker policy or service state.
- **AL15. The native setter reports an error, or the rollback fails, after the requested XML is already live.**
  The apply reads the live XML again before it returns. When that read shows the requested XML, the write reached
  the local policy, so the result reports `wrote: true` on every early return: the reread before rollback is
  missing, the rollback write throws an AppLocker error, and the rollback throws a GPO store error. Reporting
  `wrote: false` there tells the caller that nothing changed when the local policy did change. Test:
  `AppLockerPolicyStoreNativeTests`.
- **AL16. OK on the rule sheet is treated as Cancel, so staged edits are lost.** OK runs the same path
  as Apply. The sheet closes when the apply succeeded or when nothing changed. A refused or failed apply,
  including invalid input, keeps the sheet open with its message and its staged edits. Cancel drops the
  edits, and a second OK while an apply runs does nothing. Tests:
  `SecpolAppLocker_OkAppliesEditAndClosesSheet` and `SecpolAppLocker_OkWithInvalidInputKeepsSheetOpen`.
- **AL17. Add Exception overwrites the primary condition.** The exception is entered in its own prompt,
  validated with the same rules as the primary condition, and staged in the exception list. The primary
  condition fields keep their values, and Apply writes the primary condition and every staged exception.
  Test: `SecpolAppLocker_AddExceptionKeepsPrimaryConditionAndStoresException`.
- **AL18. A rollback that is refused after the requested XML is live reports nothing written.** When the
  reread before rollback no longer shows the requested XML, the rollback is refused and no overwrite is
  attempted. The requested XML had already reached the local policy, so the refused result reports
  `wrote: true`, the same rule AL15 applies to the other early returns. The refusal keeps its status and
  error: Failed when the original XML is back, PartialFailure otherwise. Test:
  `AppLockerPolicyStoreNativeTests`.
- **AL19. The PowerShell child loads a module that the user's own files provide.** Windows PowerShell searches
  `Documents\WindowsPowerShell\Modules` before the System32 module folder, and `Join-Path` and `Test-Path` are
  loaded by that search. A program without administrator rights can put a module named
  `Microsoft.PowerShell.Management` there, and an elevated AppLocker page would run it with the administrator token.
  The first statement of every script sets `PSModulePath` to the module folder of the real system directory. The
  value comes from the script side, because powershell.exe adds the Documents folder itself, so a value that the
  parent sets is not enough. The folder comes from `[Environment]::SystemDirectory` and not from `SystemRoot`,
  because a user variable can change `SystemRoot`. The path checks before the module import use .NET calls and no
  command. Test: `AppLockerModuleSearchTests` puts a marker module first in the search path and reads the local and
  the effective policy through the shipping process code. A computer without a saved local policy refuses the local
  read to a standard user (seen on the CI computer, `0x80070005`). The test accepts that refusal from the script and
  still checks that the marker module was not loaded. The setter gets the same first statement from the same
  place in the code. It is not run by a test, because it writes the real local policy.

## E2E acceptance written before product code

- Open the ordinary Secpol entry and verify all four captured collection nodes and row captions.
- Compare the local/effective empty policy against the captured Windows observation while preserving
  the stopped/manual `AppIDSvc` state and the original local GPO digest.
- In the sandbox GPO, round-trip all three offline native condition samples (publisher, path, SHA-256
  hash), including a SID principal, version bounds, exceptions and the exact serialized rule XML.
- Exercise each supported collection enforcement mode and invalid collection/condition combinations.
- Create a rule, edit only its name/action/condition, reopen the app, then delete that one rule.
  Independently parse the sandbox AppLocker XML after each operation and prove unrelated rules,
  unknown XML, and independently supplied effective fixture values are unchanged. Do not use the
  sandbox result as proof that the live `Set-AppLockerPolicy` path preserves unknown extensions.
- Exercise cancellation, no-op, stale revision, validation refusal, access denied, readback failure,
  and GPO partial-save result reporting. A failed operation must not claim that it wrote nothing when
  the store reports completed writes.
- Verify production construction is read-only in E2E and that writes reach only the recognized
  sandbox root. Run the shipping read-only smoke under an ordinary token and compare the live local
  and effective Windows reads with the checked-in capture. Keep native writes, forced refresh, and
  AppIDSvc changes untested and unclaimed.

The captured environment had empty local/effective AppLocker collections and a stopped/manual
Application Identity service. UI behavior that requires administration or a live policy change
remains pending until it can be captured without altering this host.

## Rules of several files, and the first rule of a collection

- **AL20. A hash rule of several files is shown as unsupported.** The classic wizard writes one hash condition with one
  `FileHash` element for each file. The reader accepted exactly one, so the rule was read-only and could not be renamed
  or removed. All hashes are now read, in their order, and the condition gives their count. One bad hash still makes the
  whole rule unsupported, and an exception can hold several hashes too. An edit of a rule that is unsupported is
  refused, because it would drop the part that the reader does not know; the provider wrote it before.
- **AL21. An edit of a rule of several files loses hashes.** A sheet that shows one hash builds a condition with one hash.
  A condition that says nothing about more hashes keeps the ones that are stored, also when its first hash changed.
  A condition that gives a list, also an empty one, replaces them. An exception keeps its stored hashes in the same
  way when its first hash is the same. Tests for both:
  `SecpolProvider_AppLockerRuleKeepsSeveralHashes` and `SecpolProvider_AppLockerExceptionKeepsSeveralHashes`.
- **AL22. Extra settings of a collection are called a rule.** `RuleCollectionExtensions` is not a rule. It has its own error
  code and text now, stays read-only and stays in the XML. It does not count as a rule in AL23.
- **AL23. The first rule of a collection blocks every other program.** A collection with rules is enforced when it is
  enforced or not configured, so one new allow rule blocks everything else, also Windows. The classic console asks and
  offers its default rules. The provider now answers whether a new rule would be the first one there. The answer is no
  for "Audit only", no when the collection has any rule, also one that cannot be edited, and no answer when the local
  policy could not be read. Only the local policy counts, as in the classic console.
- **AL24. The default rules differ from the ones that classic makes.** The provider returns the default rules of each
  collection with the ids, names, paths, publisher and accounts of the classic console. They are ordinary rules that the
  sheet saves in the same change set as the new rule. The ids are fixed, so a second save cannot add copies. Test for
  the last three: `SecpolProvider_AppLockerFirstRuleAndDefaultRules`.

## The rule sheet

- **AL25. A changed kind of condition is stored under the old element name.** A path rule that was edited to a hash was
  saved as `FilePathRule` with a hash condition, and the save reported success. The rule was unsupported after that. The
  store now gives the stored element the name that belongs to its condition and keeps the id. Tests:
  `SecpolProvider_AppLockerRuleChangesItsKind` (store), `SecpolAppLocker_ChangedConditionKindIsStoredAsThatKind` (sheet).
- **AL26. A save writes values that the user did not change.** The sheet sent every box. After a refused save the boxes
  still held the old values, so the second Apply took back the change of the other administrator, although the text said
  that the latest values were loaded. The sheet now keeps the rule that it was filled from and sends the difference: a box
  that was not edited gives the stored value, also when the box cannot show it as it is stored. The condition is one
  value. An exception that the user added or removed is added or removed, and the other ones stay. After a refused save
  the sheet reads the latest rule, shows it in every box that was not edited, and keeps the edited ones. The same field
  changed on both sides keeps the edit of the user, who sees it and must choose Apply again. A text that is typed while a
  save runs is an edit too: it stays in the box as not saved, and OK does not close the sheet then. Test:
  `SecpolAppLocker_RefusedSaveKeepsTheChangeOfTheOtherAdministrator`.
- **AL27. Apply or OK without an edit writes the rule again.** An unchanged rule is not sent. OK closes the sheet, and
  Apply says that there is nothing to save. The check must not refuse a stored rule that the sheet itself would not
  accept as new, for example one with an empty version bound. Test: the same.
- **AL28. A rule that was removed elsewhere comes back in silence.** The second Apply after a refused save made the rule
  again. The sheet now says that the rule is gone and that Apply creates it again with the shown values. It is a new rule
  from then on, so Remove is off and AL33 applies. A rule that can no longer be edited makes the sheet read-only. Test:
  `SecpolAppLocker_RuleRemovedElsewhereIsNotRecreatedInSilence`.
- **AL29. A removal is confirmed for a rule that has changed since.** After a refused removal the sheet shows the latest
  rule, and the removal must be confirmed again.
- **AL30. A line break in a description is changed by the edit box.** The box returns a line end in another form, so the
  text looked edited, and the save changed it. The sheet compares and saves with the shared text helper. A line end that
  the user did not touch stays as it was stored. Test: AL26.
- **AL31. The account is only a number.** The sheet took a typed SID and did not show the name. A "Select..." button opens
  the account picker that User Rights uses, and the name is shown beside the SID. Ways to fail: the picker is canceled
  (nothing changes), it cannot be opened (the sheet says so), several accounts are picked (a rule holds one, so nothing
  changes and the sheet says so), an account has no SID, a SID has no name (the sheet shows none), the name of an earlier
  SID arrives late and stands beside another SID, or a slow name lookup blocks the window. Test:
  `SecpolAppLocker_SelectButtonFillsTheAccount`.
- **AL32. A rule of several files shows one of them.** The sheet lists the other files of the condition, with algorithm,
  hash and length, read-only below the first one. A summary of a condition gives the number of files. An edit of the name
  or of the first file keeps the other files, and an exception of several files stays as it is stored. The sheet cannot
  add or remove a single file; the classic console can. Test: `SecpolAppLocker_RuleOfSeveralFilesKeepsAll`.
- **AL33. The sheet saves the first rule of a collection without a word about the default rules.** Before it saves a new
  rule, the sheet asks the provider the question of AL23. When the rule would be the first one, it shows the question of
  the classic console and says in plain words that everything without a rule is blocked from then on. "Yes" saves the
  default rules and the new rule in one change set, so there is no moment with the new rule alone. "No" saves only the new
  rule. "Cancel", Escape and the caption X save nothing, and the sheet keeps what the user entered. Ways to fail: the
  question comes for "Audit only", for a collection that has rules, or for an edit of a saved rule; it does not come
  after the last rule was removed by someone else while the sheet is open; or it uses an old view, so the check runs
  again with the values of a refused save. When the local policy cannot be read, nobody can say whether the rule would be
  the first one, so the sheet refuses the new rule and says why. Tests: `SecpolAppLocker_FirstRuleOffersTheDefaultRules`,
  `SecpolAppLocker_NoQuestionWhenTheRuleBlocksNothingNew`.
- **AL34. An unexpected error leaves the sheet dead.** Only the save call was guarded. An error in the read, in the list
  update or in the exception prompt left the sheet busy, and no button worked. One guard now runs every command, frees the
  buttons in every case and shows that the command failed.
- **AL35. The sheet closes in the middle of a save.** An AppLocker save takes seconds. The caption X and Alt+F4 closed the
  sheet, and nobody saw a failure. The sheet refuses to close until the save has ended, as Escape and Cancel do.
- **AL36. A failed save shows an internal name.** The status showed a status, an operation or an exception type. Each
  result now has a sentence, and a Windows error adds its number. A save that failed and was taken back says that the old
  values are there again, and it keeps the edits.
- **AL37. A late event of an edit box replaces the status.** The box reports a change after the program filled it, so
  "Changes are staged" could replace the text about a refused save. The sheet compares what the boxes hold with what it
  last knew and ignores an event without a difference.
- **AL38. The policy cannot be read after a save, and the next save says "no changes".** The boxes are measured against the
  rule from before the save. When the user puts the first value back, nothing looks edited, although the policy can hold the
  value that was sent. After such a save the sheet sends the rule again until the policy was read once. A rule that
  changed is then refused as stale and shown. Software Restriction uses the same code. Test: none, the read after the
  save cannot be made to fail alone.
