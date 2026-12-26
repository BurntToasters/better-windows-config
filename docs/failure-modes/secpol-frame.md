# Security Policy frame failure modes

Scope: the WinUI vertical slice in `Bwc.Secpol` and `Bwc.Secpol.App`. It reuses the BWC
console shell and tree/list controls, embeds the 38 path labels captured by
`artifacts/oracle/secpol/inventory/20261203T062220Z-c7919c71.json` in their observed order,
reads the two Account Policy families and the Firewall and Connection Security families through
`Bwc.SecurityPolicy`. The capture contains failures and is partial. These labels are a navigation
seed, not evidence that the Windows console inventory is complete. The app never loads the
artifact at runtime. The Account Policy provider uses typed local-template overrides only for
approved mappings; unproven values stay unknown or read-only. Edits of firewall profiles and
firewall rules go through the provider, and [secpol-firewall.md](secpol-firewall.md) has the rules
for them. E2E builds can inject a file-backed fixture under the run data root; fixture injection and files are
absent from shipping builds. The view never writes native security state during navigation or
requests elevation.

The owning model contract is [security-policy-engine.md](../contracts/security-policy-engine.md).
E2E acceptance cases live in `tests/Bwc.E2E/Secpol/` and use the existing GUI mutex and
per-run outcome artifact.

## A. Captured tree and folder navigation

- **A1. A label is missing, duplicated, reparented or reordered.** Build the navigation tree
  from the exact 38 captured path labels in preorder. Preserve each label's captured spelling
  and sibling order. A missing parent or duplicate path fails tree construction rather than
  moving a child to a guessed location.
- **A2. Runtime behavior depends on the capture artifact.** Compile the copied path labels
  with the product. Do not open a repo artifact or search the machine for a capture at startup.
- **A3. The partial capture is presented as full Windows scope.** The start page says that Windows
  can have more policy areas than this window. It says it in plain words, without the capture (F102).
  Do not claim an absent candidate is unavailable in Windows or infer completeness from 38 entries.
- **A4. A folder list differs from its tree children.** Selecting a folder shows its direct
  children in captured order. Activating a child navigates to that same node and synchronizes
  the tree selection. Never synthesize a folder child to fill an empty list.
- **A5. Leaf and folder are confused.** A node with captured children displays those children.
  A leaf is dispatched to its family provider or shown as unavailable. A captured empty leaf
  is not silently turned into a folder.
- **A6. Selecting a list item writes policy.** Selection only navigates. Activating a typed policy
  row opens Properties; it does not write. Apply is sent through `ISecurityPolicyProvider` only
  after the user edits a supported typed value and chooses Apply or OK.
- **A7. Selection changes while an asynchronous read is in flight.** Cancel the previous
  request and bind a result to the node, family and request that created it. A late result
  must not replace the selected page.
- **A8. Back or Forward selects a hidden node.** History navigation checks that the target is
  still in the current tree, then selects it and restores the corresponding folder or page.

## B. Account Policy snapshots

- **B1. A provider is constructed for the wrong family.** `Password Policy` uses
  `SecurityPolicyFamily.AccountPassword`; `Account Lockout Policy` uses
  `SecurityPolicyFamily.AccountLockout`. The provider receives a local-machine read request.
- **B2. Captions are guessed or use stable IDs as user text.** Display labels come from
  `AccountPolicyProvider.GetDisplayName(entryId)` for the captured row IDs. An unknown ID is
  rendered as a typed unavailable row or read error; it is not converted to an internal key.
- **B3. Configured and effective values are merged.** Show them in separate columns with
  their own state. Account configured cells name the source as `Local GPO override`; a missing
  account override reads `No local GPO override`, while the effective policy remains separate.
  `Unknown`, `Denied`, `NotApplicable`, and an explicit configured default remain distinguishable.
- **B4. A native indefinite duration is shown as an invalid numeric value.** Render the
  model's indefinite duration as `Forever`. Do not coerce it to zero or a guessed maximum.
- **B5. Unknown constraints are displayed as unconstrained.** An unknown constraint is
  explicitly unknown. It is not represented as no limit and does not enable an edit control.
- **B6. A read failure becomes a default policy.** Preserve the typed family or entry error
  and show an unavailable/error status. Do not fabricate an empty successful snapshot.
- **B7. Snapshot rows are reordered by display text.** Preserve provider/capture order. Do not
  sort captions alphabetically or use the localized caption as identity.
- **B8. A value from the previous selected family remains visible.** Clear or replace rows
  while loading and display a loading state. Apply a snapshot only after checking selection
  identity and cancellation.
- **B9. A read snapshot is treated as proof that every write is supported.** The account provider
  enables only its approved typed local-template mappings. Effective-only fields and unproven
  constraints remain read-only; no arbitrary row ID is sent to a writer.
- **B10. The current value is not configured, so the editor invents a value.** Keep configured
  and effective state separate. Initialize an edit from a configured value when present, or from
  the effective value only when it is available. Do not infer zero, false, or Forever.
- **B11. Indefinite duration becomes zero or a large sentinel.** Show an explicit Forever choice
  only when the provider's value or constraint supports it. Serialize the typed indefinite value,
  never a numeric sentinel invented by the view.

## C. Unsupported families and errors

- **C1. A missing provider is shown as an empty policy.** Display a clear unavailable status
  that says this build has no reader for the selected family. Do not claim that Windows has no
  setting or that the real policy is empty.
- **C2. A captured folder with an unsupported child has no navigation.** Folder child lists
  remain usable even when none of their children has an implemented provider.
- **C3. Native access denial is mistaken for unsupported behavior.** Show the typed denial
  and original code separately from the product's not-implemented status.
- **C4. A family failure blocks every other family.** Read each selected page independently;
  one provider failure does not clear or relabel unrelated tree nodes.
- **C5. Error text leaks a secret or machine-specific path.** UI text uses safe native error
  codes and localized operation labels. It never displays secret values or raw capture paths.
- **C6. The app prompts to run as administrator.** It does not call `runas`, spawn an
  elevated child, or retry under another token. Shipping manifest policy and E2E `asInvoker`
  remain separate build choices.

## D. Policy properties and provider-backed writes

- **D1. Unknown constraints enable editing.** Unknown, unsupported, denied, or failed entries
  show read-only properties. Apply remains disabled unless the entry has a recognized value kind
  and a known compatible constraint.
- **D2. A control produces the wrong model value.** Boolean, integer, duration, and indefinite
  duration controls produce their matching `SecurityPolicyValue` subtype. The view does not cast
  or serialize model values to a provider-specific format.
- **D3. A typed input is invalid or outside its limits.** Parse and validate against the captured
  definition before calling the provider. Keep the dialog open, show a localized error, and make
  no Apply call after a local validation failure. Duration input accepts only plain non-negative
  whole seconds; reject grouping, decimal or fractional notation, signs, overflow, and values
  outside the captured range.
- **D4. Cancel or close applies an edit.** Only an explicit Apply or OK routes a
  `SecurityPolicyChangeSet` to `ISecurityPolicyProvider.ApplyAsync`. Cancel and title-bar close
  discard staged input and make no provider call.
- **D5. The view writes native state directly.** All writes go through the provider interface
  with the captured revision. Only provider-supported account template mappings and Firewall
  profile values may be edited. No P/Invoke, registry or GPO writer is called from the view or
  dialog.
- **D6. A stale revision overwrites an external change.** Preserve the provider's
  `StaleRevision` result, re-read the family, show stale feedback and update the displayed state.
  Do not retry the old change set automatically.
- **D7. A refused, denied, cancelled or partial apply looks successful.** Show status and typed
  validation or error codes. After any result that reports a write, read back through the provider
  before presenting the new state. If readback fails, keep the committed change unverified, mark
  the configured and effective values unknown, and do not present stale values as current. A
  returned snapshot verifies the edit only when it has the requested family and target, exactly
  one matching entry, that entry's definition and identity match, and its configured source status
  is readable for the intended set or removal. Effective or aggregate status cannot substitute
  for the configured source, and account-policy scalar values must match the intended value.
- **D8. The dialog closes before validation or readback completes.** Keep its controls disabled
  while Apply is in flight. Leave it open on validation, stale or provider errors. Close only on
  an accepted OK or Cancel path. After a write whose readback fails, lock editing, removal and
  Apply for that sheet until Cancel, and keep them disabled even after the frame restores its
  normal control state. When a locked sheet is dismissed, do not reuse the parent's stale
  snapshot: if the same node and provider are still current, reload that page through
  `DisplayNodeAsync` so the next view reflects an independent read.
- **D9. E2E fixture editing reaches real policy state.** The file-backed provider exists only
  under `BWC_E2E`; it requires an explicit fixture path inside the run's data root and refuses
  missing, malformed or out-of-root fixtures. The shipping provider factory ignores the E2E
  environment variable.
- **D10. A fixture write disappears after the first read or app restart.** Persist changes
  durably, re-read them after Apply, and reopen a new app process against the same run fixture to
  verify the saved configured and effective values.
- **D11. Fixture state leaks between tests or into shipping files.** Each E2E case owns a unique
  run-data path. It writes no native policy, Group Policy, registry policy or installer payload.
  Shipping builds do not compile the fixture provider or its environment-variable hook.
- **D12. A fixture change commits without its operation evidence.** Store operation IDs, entry IDs
  and status in the same serialized fixture document as the changed values. Replace the document
  atomically so a journal serialization or file-write failure leaves both policy data and journal
  unchanged. Never place configured or effective secret values in the journal.
- **D13. A committed fixture change is reported as not written when readback fails.** Once the
  atomic fixture replacement succeeds, any following readback failure returns `Wrote=true` with
  `PartialFailure`. Keep the failure visible, preserve its native diagnostic code, and let the UI
  avoid claiming verified success. The open sheet marks configured and effective unknown and
  locks its editor, override removal and Apply until Cancel. Dismissing the locked sheet reloads
  the current page from the live provider rather than reusing the pre-write parent snapshot.

## E. E2E acceptance boundaries

- **E1. The frame check passes without checking the observed order.** UIA verifies the root's
  direct child list in capture order and that Account Policies opens its two captured children.
- **E2. UIA selects text that is not a policy page.** The Account Policy check follows a real
  tree/list selection to a leaf and confirms the provider-backed snapshot is shown.
- **E3. Configured/effective display looks correct only when values happen to match.** UIA
  verifies separate `Configured` and `Effective` headers and a row name from the provider.
- **E4. Unsupported coverage is mistaken for successful loading.** UIA opens a captured
  unsupported policy leaf and verifies the explicit unavailable state.
- **E5. An account editor treats effective state as a configured override.** UIA verifies the
  fixture-free E2E provider's unknown local override state remains distinct from its available
  effective value and a typed editor. Apply remains disabled until an edit is staged, and the
  fixture-free provider boundary refuses writes.
- **E6. Cancel changes the fixture.** UIA stages an edit, chooses Cancel, and compares the
  durable fixture bytes before and after.
- **E7. Apply bypasses provider validation.** UIA submits an out-of-range integer, checks the
  dialog feedback and unchanged fixture, then applies a valid value and observes readback.
- **E8. The dialog edits only one value type.** UIA exercises boolean, integer and duration
  editors, including Forever, through the same provider-backed dialog.
- **E9. A saved fixture is only cached in the app process.** Close and reopen the app against
  the same run fixture and verify the changed state from UIA and the fixture file.
- **E10. A stale edit overwrites newer fixture data.** Change the fixture revision while the
  dialog is open, apply the old revision, and verify stale feedback plus preserved external data.
- **E11. The E2E seam is shipped or escapes its sandbox.** The fixture path must be below the
  per-run data root, and the separate shipping build must omit the fixture provider and hook.
- **E12. Test evidence is lost or runs share the desktop.** Use the existing `GuiGate` mutex
  and write each outcome through `E2EResults` to its normal run-specific artifact.

## F. Firewall profile overview and rules

The evidence used for this vertical slice is deliberately scoped. The captured live inventory
`artifacts/oracle/secpol/inventory/20261203T074652Z-7f78d221.json` is truncated overall, but its
Inbound Rules, Outbound Rules and Connection Security Rules leaves each have a captured empty
list with their native headers. The provider reference check
`artifacts/oracle/secpol/reference/20261203T080213Z-firewall-provider-check.json` reports nine
Local Group Policy profile settings as `NotConfigured`, separate ActiveStore effective profile
values, and zero Local Group Policy firewall and connection-security rules. Its 583 ActiveStore
firewall rules are diagnostic only and never populate the configured rule list.

- **F1. A folder node with children hides profile settings.** The Local Group Policy Object page
  shows the nine provider profile outcomes in a separate overview list and retains its three
  direct child rows in the normal navigation list. Selecting Inbound Rules, Outbound Rules or
  Connection Security Rules replaces the overview with that child's own list.
- **F2. Configured and effective profile states are merged.** Use the nine actual profile entry
  IDs in provider order. Preserve `NotConfigured`, `Denied` and `Unknown` configured states and
  the separate ActiveStore effective outcome. Never copy effective values into configured cells.
- **F3. A read from ActiveStore is mistaken for Local Group Policy rule data.** Firewall rule
  lists use only `firewall.rule.*` outcomes returned from Local Group Policy. ActiveStore rules
  remain excluded even when their count is nonzero. Connection-security lists use only
  `connection-security.rule.*` outcomes.
- **F4. Direction filtering moves a rule into the wrong list.** Inbound and Outbound views use
  the provider's `.direction` value. A readable inbound rule appears only in Inbound Rules; an
  outbound rule appears only in Outbound Rules. An unknown or failed direction remains an
  explicit row error and is never guessed into either direction.
- **F5. A rule row invents fields absent from the provider snapshot.** Show the provider's
  display name, stable identity, and the configured enabled state and action. A state or action that
  was not read is `Unknown` and never a guess. The page title already names the direction, so the list
  has no column for it. The stable identity is
  displayed in a non-reversible short form and is also retained as the row's identity.
- **F6. An empty list masks a provider failure.** Show a credible empty state only when the
  corresponding enumeration outcome is `Read` with a value of zero and no rule identities are
  present. Denied, failed, unsupported or inconsistent enumeration gets an error status instead.
- **F7. One failed rule field blanks the whole family.** Preserve each identity and field status.
  Render the rule with available fields, an explicit unknown/unavailable value, and the native
  error code. A missing name may use a safe stable-key label, never a fabricated native value.
- **F8. A configured rule is represented as an effective rule.** Rule effective values remain
  `Unknown` when the provider reports no ActiveStore rule mapping. Keep that status visible in the
  list; do not correlate by display name or substitute a similarly named ActiveStore rule.
- **F9. A rule row exposes profile mutation commands.** A rule has its own editor and its own
  commands, and none of them can reset a profile value. Of the profile values, only the
  three kinds accepted by `FirewallPolicyProvider` are editable; reset uses
  `SecurityPolicyRemoveValueChange` and is offered only for a configured profile override. (Until
  0.4.2 this entry said that rules are read-only. They can be created, edited, switched and deleted.)
- **F10. Reset changes effective state or writes on navigation.** Reset only removes the local
  profile override on explicit Apply or OK. The provider readback must show configured
  `NotConfigured`; the effective value remains whatever the provider reports. Cancel and all
  tree/list navigation make no apply call.
- **F11. An E2E build without a fixture reaches a native writer.** If no explicit fixture is
  selected, wrap the observer provider with an E2E-only provider whose Apply always refuses
  before calling its inner provider. A fixture path that is malformed, missing or invalid must
  fail closed and must never fall through to the native provider or a test writer.
- **F12. The E2E write boundary is only inferred from code review.** A UIA case selects a
  compile-time E2E writable probe with no fixture configured, stages a profile change and checks
  the refusal plus the absent probe marker. A second case supplies a malformed fixture alongside
  the probe and verifies the read error without a marker. Neither case invokes a Windows writer.

Additional E2E cases:

- **E13. Profiles disappear when their node also has tree children.** UIA verifies nine profile
  outcomes and all three child navigation rows on the Local Group Policy Object overview.
- **E14. The overview consumes child navigation.** UIA opens a child from the ordinary child
  list and verifies the overview is replaced by that leaf's provider-backed list and status.
- **E15. The provider's effective defaults masquerade as configured overrides.** UIA verifies a
  `NotConfigured` profile value remains distinct from its effective value before and after
  removal in the isolated E2E fixture.
- **E16. Inbound and outbound rules are mixed or identified only by display name.** UIA opens
  both leaves against an E2E-only fixture with one sample in each direction, checks the visible
  display names, stable short identities, enabled and action cells and read-only effective state.
- **E17. No configured rules is reported as a read failure or hidden rules are imported.** UIA
  opens empty fixture leaves and verifies their explicit empty state; no ActiveStore-only row is
  rendered.
- **E18. A field error is silently dropped or guessed.** UIA verifies an unresolved direction is
  surfaced as an error and is not assigned to the inbound or outbound list.
- **E19. Reset is available on a rule or resets the wrong value.** UIA verifies reset appears
  only on a configured profile property and the fixture reread changes configured state to
  `NotConfigured` while preserving the effective value and all unrelated entries.
- **E20. A fixture-free E2E app can call a native writer.** UIA runs with the fixture variable
  explicitly empty and an E2E-only writable probe selected. Apply must be refused and the probe
  marker must remain absent.
- **E21. An invalid fixture falls back to a writer.** UIA supplies a malformed fixture and the
  writable probe together. The page must report a read error, show no profile rows, and leave
  the probe marker absent.
- **E22. Fixture mutation and its operation journal diverge.** The profile reset flow checks the
  durable operation journal for the changed entry ID and completed status, and verifies that no
  value field is stored in the journal.
- **E23. A post-write fixture readback failure is reported as no write.** UIA injects the
  E2E-only readback fault, confirms partial/readback-failed feedback, and checks that the fixture
  still contains the committed reset and matching journal entry.
- **E24. A missing account override looks like missing effective policy.** UIA opens a fixture
  with `NotConfigured` plus a known effective value, and verifies the `Local GPO override`
  header, `No local GPO override` cell and separate effective value in both the list and
  Properties. It cancels without changing the fixture.
- **F25. A no-write partial failure claims the sheet displayed readback values.** When Apply
  reports `PartialFailure` and `Wrote=false`, keep the draft and Apply retry available, show the
  provider's native error code, and accurately say that the displayed values were not refreshed.
  This no-write path must not take the post-write readback lockout: Cancel, the draft and a retry
  remain available. A normal Account Policy page E2E holds an external sharing lock, checks exact
  template bytes and the retained draft, releases the lock, then retries and verifies a fresh
  persisted value.
- **E26. A known SAM effective Boolean becomes an implicit first definition.** The password
  complexity and reversible-encryption rows can have a readable effective Boolean while their
  local GPO override is absent. Keep the effective value visible, but leave the first-definition
  choice unselected and Apply disabled until the user chooses explicitly. Choosing the same value
  as effective must still write an explicit local override; removing it restores the unselected
  state in the open sheet.
- **F26. A supported SAM read is presented as unknown or denied.** An ordinary-token shipping
  E2E independently reads the local account password flags through SAM and compares both effective
  cells with those values. If the independent read succeeds, a provider refusal or unknown value
  fails the check. If the independent read is denied, the UI must preserve a typed denial instead
  of inventing a Boolean. Other first-definition rows whose effective source remains unknown keep
  their existing explicit-choice behavior. Verify the local machine role first; domain controllers
  and undetermined roles are explicitly unsupported and must not be probed through the local SAM
  account domain or treated as Boolean parity.

## G. Export List frame command

- **G1. Export List is hidden or absent from Action.** Keep the classic Export List toolbar
  button visible and route Action > Export List through the same command implementation on
  the Security Settings root and provider-backed result pages. Do not add unrelated MMC
  commands to fill the menu.
- **G2. Export writes a different view than the user sees.** Use the visible columns in
  their present order and every visible row in the displayed order. A selected row does
  not narrow the export, and export leaves selection, sort, columns and navigation intact.
- **G3. The profile overview and result list are confused.** Export the list that owns the
  command invocation/focus, using its current columns and rows. Never concatenate separate
  visible lists or export hidden rows.
- **G4. A canceled Save dialog creates or replaces a file.** A canceled common Save dialog
  is a no-op; retain the existing target byte-for-byte and release the modal slot so another
  frame command can run.
- **G5. A save error is reported as success or leaves a partial target.** Reuse the shared
  exporter and common-dialog formats. Show its typed user-facing failure, remove only its
  temporary file, restore the owner window and modal state, and leave the selected list and
  policy fixture unchanged.
- **G6. The save dialog has the wrong owner or blocks the UI command invocation.** Reserve
  modal ownership before dispatch, open the dialog for the Secpol window, return from menu
  or toolbar Invoke promptly, and release the reservation on cancel, failure, close or
  completion.
- **G7. Export changes a security policy while reading or writing the file.** Export is a
  read-only frame action. A sandbox UI check compares the provider fixture bytes before and
  after successful exports and cancellation; no GPO writer is called.
- **G8. The Export List route passes only one page kind.** The E2E case checks Action and
  toolbar on the root and a populated result page, saves visible rows, cancels both routes,
  verifies file bytes and modal release, and records its run artifact.
- **F99. File > Exit skips the window settings save.** The app's exit handler called `Window.Close`,
  which does not raise `AppWindow.Closing`, so the saved size and position were not written on File > Exit.
  The handler now posts WM_CLOSE to the window, as the Services app does, so the close path saves once.
  Detection: `SecpolExitThroughFileMenuSavesWindowSize` resizes the window, exits through File > Exit, and
  checks the saved `WindowWidth` and `WindowHeight` and the size after a restart. Containment:
  `Bwc.Secpol.App/MainWindow.xaml.cs`, and the shared app id constant in `App.xaml.cs`.
- **F100. A "disabled" check passes when its control is missing.** The E2E helpers answered a disabled
  check with the negation of "enabled", so a missing Apply, Remove override or Properties control counted as
  disabled. `DialogControlDisabled` is true only when the control exists and is disabled, and every negated
  disabled check in `tests/Bwc.E2E/Secpol` uses it. Detection: the existing checks now fail on a missing control.
  Existing E2E: none forces a missing control; the change is corrected by inspection of each call.
- **F101. A policy row without a resource caption shows its raw native ID.** `GetDisplayName` returned the
  entry ID when no caption resource existed, so the Properties caption showed an identifier such as
  `firewall.rule...`. The fallback is now the readable string `PolicyEntryNameUnavailable`. Detection: the
  fallback text is a string resource, not an ID. Existing E2E: `secpol.frame.caption-fallback-not-raw-id`
  (`SecpolCaptionFallbackTests`) adds a password policy entry with no caption to the fixture (the list shows it as
  `Unavailable`) and checks that the
  Properties title is the fallback text and does not contain the raw ID.

## H. Frame commands, page ids and closing

- **F102. A page speaks to its developers.** The start page said "This view shows captured policy paths",
  and other pages named the provider, the snapshot or the enumeration. Page texts say what the user sees and
  what can be done here. Detection: `SecpolFrame_StartPageSpeaksToTheUser` reads the start page.
- **F103. F5 does nothing, or does too much.** F5 reads the shown page again, like the Refresh button. A key
  that is held down reads once. F5 does nothing while a menu or a dialog of this window is open, so a list
  never changes behind an editor. Detection: `SecpolFrame_RefreshKeyReadsThePageAgain` changes the fixture and
  presses F5.
- **F104. A read replaces the columns of a rule page and loses their widths.** While a page loads, the list
  showed the columns of the policy pages, and the rule columns came back with their default widths. The loading
  list has the columns that its rows will get. `ConsoleList.SetColumns` keeps the widths and the order when the
  definition is the same, so the network list page needs nothing more. Detection:
  `SecpolFrame_RefreshKeepsTheColumnWidths` makes a rule column wider and refreshes.
- **F105. A frame command is always disabled.** Help Topics, the web site entry, About, Add/Remove Columns and
  the Help button of the toolbar work as in the Services window, and F1 is Help. Options and Customize View stay
  disabled: both belong to the extended view and to console files, which this window does not have. They are
  listed in `docs/parity/secpol-audit.md`. Detection: `SecpolFrame_HelpCommandsAreAvailable`.
- **F106. Help or the web site opens a browser in a test, or fails without a word.** E2E builds only write the
  request in the status bar. Shipping builds open the fixed https address with the shell, and an address that
  cannot be opened gives an error box. The address never has data of this computer in it.
- **F107. Add/Remove Columns changes the wrong list or is lost by the next read.** The command works on the list
  that had the focus last, like Export List. The choice is one for the window, as in the other consoles, and every
  `SetColumns` of a list is followed by the choice. The first column stays. The choice is saved with the window
  settings. Detection: `SecpolFrame_HiddenColumnStaysHiddenAfterRefresh`.
- **F108. There is no context menu, or it offers what the page cannot do.** A right click, Shift+F10 and the menu key
  open a menu in the tree and in each list. The entries call the same methods as the toolbar and take their enabled
  state from the same place. A right click on a tree node that is not selected would run a command of the shown page
  for another node, so the tree menu first selects the node. It opens after the page is read, or after one and a half
  seconds of a slow read, when a command of the page can still be missing. A click on an empty part of a list has no
  Properties.
  Detection: `SecpolFrame_ContextMenusCarryThePageCommands`.
- **F109. The menu opens twice or in the wrong list.** The shell reports a key in the result pane, and the list
  reports it again after `RaiseContextAtFocus`. Only the list that has the focus opens its menu.
- **F110. A page is found by the text that is shown.** The code compared paths such as "Security Settings > Local
  Policies". A renamed or translated label would have switched off its commands without an error. Each page has a
  `SecpolPage` id. The table in `SecpolTreeCatalog` is the only place with the labels, and a row with an unknown parent
  fails while the window opens. Detection: the existing tree and page tests, which find every page by its label.
- **F111. The window closes in the middle of a write.** Rule commands and the creation of Software Restriction
  Policies write while no dialog is open. The process ended with its background write half done. The window waits:
  a close during such a write runs when the write has ended, also after an error. Detection:
  `SecpolFirewall_CloseDuringARuleCommandWaitsForTheWrite` closes the window during a slow write of the fixture.
- **F112. The hold is never released.** A write that ends with an exception would keep the window open for ever. The
  counter goes down in a `finally`, and the event is raised on the UI thread after the counter changed.
- **F113. An error box fails inside a catch block.** Export List showed its error box from the catch, and a second
  exception left the command as an unobserved task. The box has its own guard, and the modal slot is released in every case.
- **F114. A late error message appears on another page.** The rule editor of AppLocker wrote its error in the status bar
  after the user had left the page or closed the window. Every message checks the page first.
- **F115. "New Rule" stays off after the About box or the box about a failed Help command.** The page was read while the
  box was open. The page commands ask if a dialog is open, so they went off, and closing the box did not ask again. Every place
  that frees the dialog slot now updates the commands, also the place where the About box could not be started. Detection:
  `SecpolFrame_PageCommandsComeBackAfterAbout` opens About during a slow page read. The error box of Help exists only in
  shipping builds, so its case has no test.
