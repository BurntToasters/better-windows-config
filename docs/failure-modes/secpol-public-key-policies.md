# Security Policy: Public Key Policies failure modes

## Failure inventory before implementation

- **P1. Effective machine state is shown as the local GPO value.** Keep the six classic
  root rows in captured order. Read local `Registry.pol` overrides separately from
  PKI/APPLIED observations; a missing local override is `NotConfigured`, not a copy of
  the applied value.
- **P2. Auto-enrollment scopes are mixed.** Use the documented Machine context and
  query the local and applied policy scopes independently. Preserve each native error
  and every typed field; a failed applied read must not erase local configured data.
- **P3. Enrollment policy server scopes are mixed.** Keep `ConfiguredByYou`, `Applied`
  and aggregate reads distinct for Machine context. An empty returned collection is
  different from denied, unsupported, or failed enumeration.
- **P4. Path validation values are guessed from effective state.** Keep policy-root
  `Registry.pol` values distinct from chain-engine runtime observations. Unknown keys or
  types remain visible and read-only until a native mapping is captured.
- **P5. A recovery-agent certificate is identified by its subject.** Key certificates by
  the exact SHA-1 thumbprint used by the GPO representation. Show subject and issuer only
  as labels; preserve the ordered collection and public DER as typed data.
- **P6. The EFS folder and aggregate are updated separately.** Persist the per-certificate
  `Certificates\\<thumbprint>\\Blob` records and the aggregate `EfsBlob` together through
  the approved machine-side `Registry.pol` writer. Require the three `Certificates`,
  `CRLs`, and `CTLs` subkeys; CRLs and CTLs remain empty. Refuse duplicate, mismatched,
  malformed or unsupported pairs before a write.
- **P7. Existing certificate bytes change during a sparse edit.** Retain untouched
  serialized certificate registry values byte-for-byte. Use the exact public DER only
  for the certificate being added and never copy private key material.
- **P8. A zero-key EFS aggregate is written as an empty recovery policy.** The protocol
  requires a positive key count in `EfsBlob`; removing the final recovery agent must
  remove the local override, not emit an invalid zero-count aggregate. Keep absent policy
  distinct from malformed/explicit-empty native data.
- **P9. Recovery-agent wizard cancellation changes the editor.** Canceling the native
  `.cer` Open dialog must leave the wizard on its selection page with no agent added.
  Canceling the wizard after selecting a file must leave the outer editor's draft,
  Apply state and journal unchanged. Only Finish transfers the validated certificate
  reference into the outer draft; only Apply writes policy.
- **P10. Recovery-agent authoring imports private material or writes too early.** The
  Local GPO wizard opens only `Certificate Files (*.cer)` and consumes public DER from
  the selected certificate. It never imports a certificate or reads a private key.
  Verify exact thumbprint/DER, require File Recovery EKU, keep Finish as staging, and
  keep Apply as the only policy write.
- **P11. A stale or concurrent GPO edit is overwritten.** Recheck the `Registry.pol`
  revision under the approved GPO lock, preserve unrelated records, verify the exact
  serialized output, refresh through the GPO writer and independently reopen before
  reporting completion. Keep partial status if refresh/readback fails.
- **P12. The three empty recovery folders show fabricated policy state.** Render the
  captured classic order and exact empty-agent text only when the relevant supported
  store confirms absence. A failed or unknown store read remains a failure/unknown row.
- **P13. Data Protection or BitLocker is treated as EFS.** Keep their collection IDs and
  store mappings separate. Until the local mapping and positive fixture are proven, show
  the observed empty-state text only for a verified absent store and refuse authoring.
- **P14. E2E reaches a live machine store.** E2E builds must fail closed without an
  explicitly injected sandbox GPO root; every file write must remain within that root.
  No live certificate, trust, enrollment, machine policy or active chain setting is
  changed by a test.
- **P15. The policy-writer gate mistakes fixture seeding for direct file I/O.** The one
  Public Key E2E seed helper may save through a `GpoStore` constructed from its typed
  `SandboxGpoStorePolicy` parameter. Recognize only that exact receiver and one
  Machine-side save callback in this fixture file. A system/default store, another
  receiver, additional save, or direct file write remains forbidden.
- **P16. A product transaction bypasses sparse-write safeguards.** Applying EFS recovery
  agent changes may use only the provider's typed `GpoStore` receiver for one
  Machine-side transaction after the fresh revision check. Other receivers and direct
  file writes in that provider remain forbidden.
- **P17. A registry snapshot's in-memory model is mistaken for a registry write.** The
  effective-value reader must declare the temporary as an explicit `PolDocument` before
  using the model's typed four-argument `SetValue`. Do not infer the model type through
  arbitrary factories; unknown receivers and real registry APIs remain guarded.
- **P18. An ordinary EFS encryption certificate is accepted as a recovery agent.** Require
  the File Recovery EKU `1.3.6.1.4.1.311.10.3.4.1`; the adjacent
  `1.3.6.1.4.1.311.10.3.4` EKU identifies ordinary EFS encryption. Reject the latter
  before writing, accept a recovery certificate's public DER, and never import it into a
  certificate store.
- **P19. Recovery-agent wizard steps drift from the classic resource.** Preserve the
  captured RT_DIALOG flow: 104 Welcome, 103 Select Recovery Agents (1003 Browse
  Directory, 1004 Browse Folders, 1005 selected-agent list), then 102 Completion.
  Back, Next, Finish and Cancel must match the current step. The Local GPO editor uses
  the file route; Active Directory selection is unavailable in the captured workgroup
  environment and must not silently query or author a directory user.
- **P20. The file dialog accepts a path outside the certificate file flow.** Use the
  Windows common Open dialog with the captured `Certificate Files (*.cer)|*.cer||`
  filter. Cancellation is a no-op. Refuse missing, reparse-point, oversized, unreadable,
  malformed, wrong-EKU, duplicate or private-key-containing inputs before staging.
- **P21. A certificate selection is staged before wizard Finish.** The selection page
  and Completion page are preview only. Back retains the same selected public
  certificate; Cancel discards it. Finish returns one typed certificate reference to
  the outer editor, which still remains dirty only in memory until Apply.
- **P22. A newly admitted recovery certificate is outside its validity period.** Refuse
  certificates whose `NotBefore` is in the future or whose `NotAfter` is past, both in
  the wizard with a specific visible reason and in the provider before any write. A
  valid self-signed certificate remains stageable; do not require trust-chain validation
  or import a root for this local policy editor.
- **P23. Existing expired recovery agents become uneditable.** Read and display valid
  stored DER even if the certificate has since expired. Date checks apply only to newly
  admitted thumbprints; an existing expired agent may be kept unchanged or removed. Do
  not remove it automatically or rewrite its certificate bytes during an unrelated edit.
- **P24. The EFS test attaches to an unrelated same-process dialog.** Discover only a visible,
  enabled `#32770` owned by the current recovery-agent wizard and containing the native file-name
  control. Check its PID, HWND class/title, immediate owner and file-name control before typing.
  An earlier same-PID `#32770`, including a hidden or unowned one, is not the Open dialog.
- **P25. UIA's empty filter value prevents a real certificate path from being typed.** The captured
  Open dialog exposes native ComboBox 1136 as the file-type selector and 1148 as the file-name
  selector. Read ComboBox 1136 with bounded native messages after checking its class and process:
  require one item, selected index zero, and the observed `Certificate Files (*.cer)` text. Never
  infer the filter from the test filename, caption, or absence of a control.
- **P26. A file-dialog failure loses the evidence needed to distinguish shell layouts.** Before
  typing or canceling, retain a screenshot and a bounded native snapshot of the discovered HWND's
  class, title, owner, process, child-control IDs/classes/text/selection, and native filter
  count/index/text. Persist that evidence under the E2E artifact root while the dialog is still
  open, before requesting a UIA tree that may stall. If the required native selector is missing
  or differs, leave the path untyped and fail with the captured evidence.
- **P27. The file-name control is rejected because it is nested.** Native control 1148 can be a
  ComboBox descendant under a `ComboBoxEx32` host, so direct `GetDlgItem(dialog, 1148)` may return
  zero. Enumerate a bounded number of native descendants and accept exactly one visible/enabled
  process-matching ComboBox with ID 1148 beneath `ComboBoxEx32` and rooted in the expected dialog.
- **P28. A recognition failure blocks before useful evidence or leaves the Open dialog stranded.**
  Enumerate visible same-process `#32770` windows before inspecting child controls. Capture native
  window/control metadata and PNG, and persist that report before any UIA tree read. If recognition
  or input fails after capture, cancel only the exact visible Open HWND directly owned by the
  captured wizard and return a diagnostic immediately.
- **P29. The modern shell file-name edit is invisible to UIA descendant lookup.** In the observed
  Open dialog, visible Edit control 1148 is nested under ComboBox 1148 and ComboBoxEx32. Find that
  exact PID/root-owned native edit with a bounded descendant walk. Click it only after rechecking
  the foreground owner, verify `GetGUIThreadInfo` reports that HWND focused, type the real path,
  and read back the exact text before invoking direct visible/enabled Button 1 (`&Open`).
- **P30. One signed PKIClient HRESULT erases every independent scope result.** Windows PowerShell
  5.1 exposes `Exception.HResult` as a signed `Int32`; casting a negative HRESULT directly to
  `UInt32` can throw while serializing a denial. Format the signed integer with eight hexadecimal
  digits so that the HRESULT retains its two's-complement bits. Each of the five reads must remain
  independently represented when one scope fails.
- **P31. An absent native Boolean is displayed as false.** Do not cast a nullable PKIClient property
  to `[bool]` before checking for `$null`. Serialize `null` as JSON null and preserve it as a
  nullable Boolean in the typed snapshot. A missing native value is not an explicit disabled value.
- **P32. Access-denied HRESULTs do not map to denied state, or their kind is rewritten.** Recognize
  only Win32 `5` and `1314`, and the exact `HRESULT_FROM_WIN32` values `0x80070005` and `0x80070522`,
  with their matching `Win32` or `HResult` kind. Preserve the original kind and code in the returned
  error. For local-scope denial, configured is Denied while a successful applied scope remains
  available. For applied-scope denial, successful configured state remains intact while effective
  state is Denied.
- **P33. A hexadecimal suffix is mistaken for access denied.** Do not classify arbitrary facilities
  by suffix. `HResult` `0x80040005`, `0x80040522`, and a `Provider` error with code `5` remain ordinary
  failures with Unknown state; keep their original error kind and code.
- **P34. The shipping auto-enrollment sheet is compared to itself or to a seeded fixture.** Under a
  standard account, query Windows PowerShell 5.1 with a fixed no-profile, read-only script for the
  `Local` and `Applied` Machine scopes. Translate the six typed native outcomes independently and
  compare them with the six fully prefixed `SecpolPublicKeyAutoEnrollment` configured/effective
  controls. Do not use the product provider as the expected-value source, hardcode current policy
  values, skip because the policy is absent or configured, or invoke any setter.
- **P35. Internal policy identifiers leak into localized presentation.** Compare the displayed
  policy-state labels to `Enabled`, `Disabled`, or `Not configured`; do not expect raw enum ids such
  as `not-configured`. Keep null Boolean values Unknown, preserve empty store lists as the observed
  empty-list presentation, and include the percentage unit only for a native integer value.
- **P36. The native comparison leaves the modal open or changes its owner selection.** Open the
  exact captured `Certificate Services Client - Auto-Enrollment` row, verify the actual owned sheet,
  dismiss it through its guarded modal helper, and confirm the same app window is enabled with the
  same row selected. The suite's real-GPO guard must report the before/after tree unchanged.
- **P37. The acceptance case silently runs elevated or against a fixture.** Require the shipping
  flavor and a standard process token. Launch the actual shipping executable with no fixture path
  and compare live read-only native values. Any native command, process, or UI harness failure is
  recorded as an acceptance failure with its evidence; it is not skipped because a value is
  NotConfigured, Unknown, or present.
- **P38. The page title arrives before native rows are selectable.** `OpenPublicKeyPolicies` can
  observe the page title while its asynchronous PKIClient-backed row load is still running. Wait a
  bounded interval for the six captured Public Key rows, then wait for the exact auto-enrollment
  row to be selectable and selected before opening Properties. If readiness times out, retain the
  observed row names and page status and report the single blocked UI prerequisite instead of
  comparing six controls from a sheet that never opened.
- **P39. A failed EFS recovery-policy save reports a write when nothing was written.** The result took
  `wrote` from `save?.Wrote ?? changed`. `save` is never assigned when `Save` throws, and `changed` is set
  inside the edit callback before the store commits, so a save that failed before any file was written
  returned `wrote: true` and PartialFailure. The result now takes `wrote` from
  `error is GpoStoreException { WrittenFiles.Count: > 0 }`, the same test the Software Restriction save
  uses, so a save that failed with no file written is reported as not written. Existing E2E: none; the
  Public Key provider test seeds fixtures and does not force a save failure.

## Acceptance cases

- The root result rows exactly match the six captured entries and their order:
  Encrypting File System, Data Protection, BitLocker Drive Encryption, Certificate
  Services Client - Certificate Enrollment Policy, Certificate Path Validation Settings,
  and Certificate Services Client - Auto-Enrollment.
- Each of the three recovery-folder pages displays its captured warning text when the
  supported configured store is verified absent; errors do not render as empty.
- Machine `Local`/`ConfiguredByYou` values and `Applied` values remain separate, including
  NotConfigured versus disabled/empty and native denial.
- Adding a selected certificate creates the required EFS per-certificate record and
  aggregate from the same ordered typed list. Removing one agent leaves all other
  certificate records byte-for-byte unchanged. Removing the last agent removes the
  override instead of emitting a zero-key aggregate.
- An offline multi-certificate EFS fixture validates both representations, exact SHA-1
  keys, DER, preserved unrelated blobs and mandatory empty CRL/CTL subkeys. Invalid
  offsets, counts, thumbprints, mismatched aggregate membership and duplicate records
  are refused before save.
- Native `.cer` Open-dialog cancellation, wizard cancellation after selection, stale
  revision, no-op, post-write readback failure,
  refresh failure and rollback paths are recorded in a repeatable sandbox artifact.
- Future and expired `.cer` files are rejected before staging, direct provider writes
  are refused without touching `Registry.pol`, and a seeded expired agent remains
  readable/removable while its original certificate blob is preserved until removal.
- The E2E app cannot mutate `localhost` or a real Windows certificate store; the live
  comparison is read-only and records its source scopes and exact errors.
- A Windows PowerShell 5.1 failure payload preserves each of the five scope outcomes, formats a
  signed HRESULT as eight hexadecimal digits, and keeps absent Boolean properties null while
  retaining non-null sibling flags.
- Exact Win32 and HRESULT access-denied codes map to Denied only with the matching native kind.
  Local configured denial does not erase successful Applied values, and Applied denial does not
  erase successful configured values. Foreign HRESULT facilities and Provider-kind code `5`
  remain Failed with Unknown state and preserve the original kind/code.
- The standard-account shipping acceptance obtains independent Local and Applied Machine values
  from the read-only PKI cmdlet and compares both configured/effective displays for all six sheet
  fields, including explicit unavailable, denied, NotConfigured, null Boolean, and empty-list states.
- The modal is the owned sheet opened from the exact captured Auto-Enrollment root row. Guarded
  dismissal closes it, re-enables the same app window, and preserves the selected row. The run's
  suite guard reports the real Group Policy tree unchanged.
- A slow native read cannot race row selection: the shipping acceptance waits for all six captured
  root rows and a selectable selected Auto-Enrollment row within a bounded timeout. A timeout
  reports the actual rows and page status and does not produce follow-on field-comparison failures.

## The PowerShell child that reads the client policy

- **P40. The elevated child loads code from a folder that the user can write.** Windows PowerShell adds
  `Documents\WindowsPowerShell\Modules` in front of the System32 module folder, also when the parent sets
  `PSModulePath`. A program that runs without elevation can put a `PKI` module, or a module with the name of a
  basic command, in that folder. The first statement of the script sets `$env:PSModulePath` to the module folder
  below the real system directory, before any command that PowerShell looks up by module. The script imports PKI by
  its full path, and powershell.exe is started from the same system directory. The way it can still fail: a command
  runs before that statement, the system directory comes from an environment variable that the user can set, or PKI no
  longer loads because a module that it needs is outside System32. Test:
  `SecpolProvider_CertificateReaderLoadsOnlySystemModules` (marker modules first in `PSModulePath`, no marker file
  after a read, and the read still returns the PKI cmdlet's answer).
- **P41. Text that is not plain ASCII is damaged.** Windows PowerShell writes with the OEM code page and the app read
  with another one, so a letter with an accent became a control character and other scripts became question marks.
  Both sides now use UTF-8, as the AppLocker reader does. This changes error messages and store names only. A byte
  order mark at the start of the output must not break the JSON parser. Test:
  `SecpolProvider_CertificateReaderKeepsNonAsciiText`.
- **P42. An unknown auto-enrollment state looks like a value.** A state name other than `NotConfigured`, `Enabled`
  and `Disabled` gave an available value with an empty id. It is now `Unknown`, the same rule as P31. The native
  reader refuses such a scope before this point, so the rule protects against a later change of that reader. Test:
  `SecpolProvider_UnknownAutoEnrollmentStateStaysUnknown`.

## The recovery agent sheet and its wizard

- **P43. Enter does nothing on the last page of the wizard.** Next stayed the default button although it is hidden there,
  and its command wrote a text into a hidden label. Finish is the default button on the last page, and Next on the other
  pages, also after Back. Enter must press Finish only there: on the page with the certificates it must not end the
  wizard. The control with the focus is hidden when the last page comes, and the focus then went to Back, so Enter went
  one page back. Finish takes the focus on the last page. Test: `PublicKeyUi_EnterPressesTheDefaultButtonOfEachWizardPage`.
- **P44. A refusal gives a reason that does not fit.** A failed save used the text for firewall rules. A certificate path
  that is a link was called "not a valid EFS recovery agent". Each case has its own sentence: the save failed (with the
  Windows error number when there is one), the file is a link, the file is empty or too large, and the certificate has no
  File Recovery purpose. Test for the link: none, because a test account cannot always make one.
