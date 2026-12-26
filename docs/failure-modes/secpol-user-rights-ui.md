# User Rights Assignment sheet failure modes

Scope: the properties sheet of one user right (`SecpolUserRightsPropertiesSheet`). The provider and its data are in
`secpol-user-rights-provider.md`. A saved list replaces the whole list in Windows, so what the sheet starts with decides
who keeps the right.

- **UR1. Adding one account takes the right from everybody who has it now.** A right without a local override opened with
  an empty list, and Add then saved a list with only the new account. After the next policy refresh nobody else could
  sign in. The sheet now starts with the accounts that `UserRightsPolicyProvider.GetAssignment` gives: the local list, or
  the accounts that have the right now when the local policy does not define it. The page stays clean until the user
  edits. Test: `SecpolUserRights_AddKeepsAccountsThatHaveTheRightNow`.
- **UR2. The accounts that have the right now are not known, and the sheet saves a short list without a word.** When
  Windows gave no list or refused it, the sheet says so, and the first save asks. "No" saves nothing and keeps the draft.
  The question comes only for a right that the local policy does not define yet, because the list of a defined right is
  known. Test: `SecpolUserRights_UnknownHoldersAskBeforeFirstSave`.
- **UR3. A right cannot be defined for nobody.** Security baselines ask for rights that no account has. The sheet
  compared two empty lists and found no change. "Define this policy setting" is now a part of the draft: ticking it is a
  change of its own, and an empty list can be saved. Clearing the box goes back to the state without a change. An edit of
  the list ticks the box. Test: `SecpolUserRights_DefineForNobodyIsSavedAsEmptyList`.
- **UR4. "Defined for nobody" looks like "not defined".** The box shows which one it is, before and after the save. When
  the policy already defines the right, the box is ticked and "Remove local override" takes the definition away. Test:
  the same.
- **UR5. The local policy of a right cannot be read, and the sheet offers an empty list to save.** The sheet is read-only
  then and says why.
- **UR6. One picked name without a SID leaves the others in the draft, unseen.** The good account was in the draft but not
  in the list, and the next save wrote it. Now either every picked account is added or none, and the text names the
  account that has no SID. The same rule holds for the account list in Security Options. Test:
  `SecpolUserRights_PickedNameWithoutSidAddsNothing` and `SecpolSecurityOptions_PickedNameWithoutSidAddsNothing`.
- **UR7. A failed save shows an internal name.** The status showed "AccessDenied" or the name of an operation. Every sheet
  now takes the sentence from `SecpolSaveText` (see SV1 to SV4 in `secpol-account-policies.md`). Tests:
  `SecpolUserRights_NoWriteAccessDeniedKeepsDraftAndApplyRetry` checks the sentence.
- **UR8. Undo leaves a part of the draft.** Undo, or clearing "Define this policy setting", brings back the state of the
  last read: the list, the box and a clean page. Test: the test of UR1 undoes its first edit.
- **UR9. An account gets the right while the page is open, and the save takes it away again.** The page and the sheet
  hold the holders of the last read. Apply sends them with the list, the provider refuses the save when they changed (F36
  in `secpol-user-rights-provider.md`), and the sheet then shows the new holders and says that the policy changed. The
  next edit and save keep the new account. Test: `SecpolUserRights_NewHolderIsNotLostBySave`.
