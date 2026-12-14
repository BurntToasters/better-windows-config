# Security Policy parity inventory

The target is the standalone BWC Security Policy console compared with the locally reachable
`secpol.msc` behavior on the reference machine. The 2026-12-14 classic inventory and read-only
properties batch are summarized below; the [0.4.0 audit](../audits/0.4.0.md) holds the full build
identities and limitations. They establish node, row, cell and sheet coverage on this VM, not
full family parity or value equality. No row claims full parity, and candidate families do not
assert that a node is present on the local installation.

Reference environment supplied for the 0.4.0 plan: Windows 11 Enterprise 25H2 x64, build
26200.9974, en-US, workgroup, active console, ordinary shell. The 2026-12-14 comparison ran on
Windows 11 Enterprise 25H2 x64 build 26200.10251, en-US workgroup, with `mmc.exe`
10.0.26100.10068; oracle and console hashes are in the audit.

Elevated live-save evidence: on commit `8a6b7a3` the elevated runner (shipping providers, real-save
marker, via `scripts/elevated-runner`) passed 1026 of 1026 checks on 2026-12-12 under runner
runId `20261212-070453-2d4d2fce`. Its live-save case folder is
`artifacts/e2e/0.4.0-rc/elevated-8a6b7a3/secpol-live-save/20261212T070453Z-fbf87861/`. It holds
nine case artifacts, all with outcome `pass`: `account`, `audit`,
`basic-audit-directory-service-access`, `user-rights-firmware-environment`,
`security-options-recovery-console`, `firewall-inert-block-rule`, `applocker-script-rule`,
`efs-recovery-agent` and `software-restriction-undefined`. Eight cases saved the original state,
edited only an owned target through the shipping UI, restored it and compared an independent
reread. The `software-restriction-undefined` case is read-only: the shipping editor cannot
create that policy, so it proves only the no-policy state and the default level "Unrestricted".
A separate snapshot of the GroupPolicy tree and the touched HKLM keys was equal before and
after the run. Two full x64 gates also passed 41 of 41 steps on `8a6b7a3` (step 40: 606 passed, 0 failed, 32 skipped
of 638), with gate runIds `20261212T091730Z-ff5eabf6` and `20261212T104202Z-03591f7e` in
`artifacts/e2e/0.4.0-rc/gate-1/` and `gate-2/`. The per-user installer E2E passed 321 of 321
checks. The read-only inventory and properties batch passed on 2026-12-14 in an elevated
maximized console. Both inventory runs verified 38 selections, 264 rows and 109 headers, and
matched 29 of 29 native list counts. The first pass at `e60cdb0` captured 380 of 522 cells; the
`1bdf60d` repeat captured 504. The properties batch at `e60cdb0` opened and cancelled 235 of
235 supported sheets. No classic editor field values were compared. No policy value was changed and no family
is claimed fully parity-tested; the 2026-12-14 section of the audit has the identities and limits.

Static resource evidence: `node scripts/oracle.js --tool secpol --only resources` passed.
All requested module and MUI inputs were present, and each reported `errors0`. The oracle
selftest passed. Artifacts are under `artifacts/oracle/secpol`. This confirms
resource extraction only; it does not establish tree visibility, page behavior or live parity.

Shallow live frame evidence: the elevated command `node scripts/oracle.js --tool secpol
--only capture --skip-build` passed in 0.3 seconds and wrote
`artifacts/oracle/secpol/live/20261203T061030Z-353c3a58.json`. The artifact is truncated at
depth 4. It records `Window Local Security Policy > Workspace > Security Settings > Console
Embedded Window`, including `Tree Console Embedded Scope SysTreeView32` and `List Console
Embedded Window Results SysListView32`. The observed frame menus are File, Action, View and
Help. The toolbar commands are Back, Forward, Show/Hide Console Tree, Delete, Export List,
Help and Show/Hide Action Pane. The frame capture ends above the policy rows.

The 2026-12-03 elevated inventory verified selection on 38 tree nodes and observed 264 rows.
It restored the original selection and every expansion it changed. One deeply nested
Firewall overview reached the visible-control depth limit. The capture records repeated
observations after selection. Per-cell values and dialog behavior needed separate checks.
See `artifacts/oracle/secpol/inventory/20261203T074652Z-7f78d221.json`.

On 2026-12-14 two inventory runs repeated the tree read. Both verified selection on 38 nodes
and read 264 rows and 109 headers; all 29 native list counts matched. The first pass at
`e60cdb0` captured 380 of 522 cells; the `1bdf60d` repeat captured 504. Neither inventory failed,
and the original selection and all nine changed expansions were restored. All 38 paths
and ordered row captions matched the 2026-12-03 inventory. The tree and result-pane capture
was not truncated. The earlier Firewall pane depth failure did not recur. Frame command sources
remain incomplete on all 38 nodes, toolbar search was truncated on the local GPO Firewall
overview, AppLocker and System Audit Policies - Local Group Policy Object, and 18 cells remain
unknown. See `artifacts/oracle/secpol/inventory/20261214T060559Z-50c249a4.json` and the
inventory-only rerun `20261214T063314Z-aec0511a.json`.

The read-only properties batch covered 16 scopes in 8 families and verified 235 of 235
sheets: each `#32770` dialog owned by `MMCDataWindow` opened once, its structure and selected
tab were read, and Cancel was sent. No edit, OK, Apply or keyboard and mouse input was used,
and dialogs, tree, expansions and the empty selection were restored. Classic exposed an
unselected "Explain" on 234 sheets, while BWC's source defines only a "Policy" page for the
Security Options, User Rights and general policy sheets. That is an open gap. The single
Public Key Auto-Enrollment sheet selected only "Enrollment Policy Configuration". No classic
editor field values were compared; validation, Apply, pickers and effective or precedence
semantics also remain unexamined.
The [implementation audit](../audits/0.4.0.md) identifies the machine references for
account policies, user rights, security options, audit subcategories and firewall stores.

| ID | Candidate behavior | Evidence required | Status |
| --- | --- | --- | --- |
| SCP-001 | Full console tree, node order, expansion, unavailable nodes and visible extensions | Local classic tree capture at every level, edition and token recorded | Partial. Both 2026-12-14 inventories verified selection on 38 nodes, 264 rows, 109 headers and 29 of 29 native counts. The first pass at `e60cdb0` captured 380 of 522 cells; the `1bdf60d` repeat captured 504. 18 cells, frame command sources and three truncated toolbar searches remain open. |
| SCP-002 | Frame, Action, View, Help and context menus; commands and enablement | Menu text, order, selection state and command outcome captures | Partial: frame menu and toolbar labels captured; 2026-12-14 found no attached HMENU on 38 nodes and left dynamic and context menus unopened; toolbar search truncated on the local GPO Firewall overview, AppLocker and System Audit Policies - Local Group Policy Object. |
| SCP-003 | Account Policies, password policy | Page structure, labels, values, validation, apply/cancel behavior and classic errors | 8 password sheets opened and cancelled on 2026-12-14, each selecting Local Security Setting. Eight rows were mapped, isolated override editing passed and four effective values were checked. Live password history save passed in the `account` case of the elevated live-save folder. Classic values, validation, Apply and Explain comparison remain open. |
| SCP-004 | Account Policies, account lockout policy | Threshold, duration, reset fields, defaults and cross-field validation captures | 4 lockout sheets opened and cancelled on 2026-12-14, each selecting Local Security Setting. Four rows were mapped, isolated edits and cross-field validation passed, and three effective values were checked. The elevated `account` case edited only the password history size, so live lockout save and classic value, validation and Apply comparison remain open. |
| SCP-005 | Local Policies, Audit Policy | Every locally visible category, success/failure flags, defaults and save behavior | 9 basic audit sheets opened and cancelled on 2026-12-14, each selecting Local Security Setting. Nine rows were mapped and exported, sandbox store edits and BWC GUI flows passed, and live save passed in the `basic-audit-directory-service-access` case of the elevated live-save folder. Classic dialog values and save behavior remain open. |
| SCP-006 | Local Policies, User Rights Assignment | Rights list, account/SID picker, add/remove flows, unresolved principals and errors | [45 classic rows](oracle/secpol/user-rights.json) opened and cancelled on 2026-12-14, each selecting Local Security Setting. Twelve unread cells are rows 1, 3, 4, 13, 15, 19, 20, 22, 23, 30, 34 and 44. All 45 native access outcomes matched; 21 sandbox checks including explicit-empty assignments, sandbox GUI add, remove, undo and reopen, and a native picker cancel with Escape, Apply disabled and the file unchanged passed. Live save passed in the `user-rights-firmware-environment` case of the elevated live-save folder. Classic picker and add/remove comparison remain open. |
| SCP-007 | Local Policies, Security Options | Visible option identities, value types, configured/effective behavior and validation | 106 Security Options sheets opened and cancelled: 92 Local Security Setting, 5 Template Security Policy Setting, 9 Local Policy Setting. All exposed an unselected Explain; BWC defines one Policy page, so Explain is an open gap. Unread cells are rows 38, 39, 59 and 91. The shipping reader matched [106 ordered rows](oracle/secpol/security-options.json), obtained 63 effective values, preserved two denials and reported 41 unknowns, with all local overrides absent. Four sandbox GUI scenarios passed. See `artifacts/e2e/secpol-overnight/93891792-options-srp.json`. Live save passed in the `security-options-recovery-console` case of the elevated live-save folder. Values and effective behavior remain open. |
| SCP-008 | Advanced Audit Policy Configuration | Visible subcategories, policy values, precedence and unavailable states | 60 advanced audit sheets opened and cancelled on 2026-12-14, each selecting Policy; inventory cells showed Not Configured for the 60 rows. [60 captured rows and native GUIDs](oracle/secpol/audit-subcategories.json) span nine categories; configured edits passed sandbox checks and the ordinary-token reader preserved native denial. Live save passed in the `audit` case of the elevated live-save folder. Precedence and value comparison remain open. |
| SCP-009 | Global Object Access Auditing | Visible global SACL policy pages, object types, values and apply behavior | 2 Global Object Access Auditing sheets opened and cancelled on 2026-12-14, each selecting Policy; inventory cells showed Not configured. File and registry SACLs passed sandbox set, reread and removal; the detached Windows auditing dialog added failure auditing to the seeded ACE, shipping effective reads returned Windows error 1314, and the packaged BWC modal flow passed 13 checks. Classic values and live edits remain open. |
| SCP-010 | Windows Firewall with Advanced Security | Profile settings, inbound/outbound rules, properties, context commands and effective state | 2026-12-14 observed zero native rows in each inbound, outbound and connection list; the earlier Firewall pane depth failure did not recur. Native reader matched nine profile fields, the local store had zero rules, 14 sandbox scenarios passed all 59 checks, and the live inert block rule save and restore passed in the `firewall-inert-block-rule` case of the elevated live-save folder. Classic values, properties and effective display remain open. |
| SCP-011 | Connection Security Rules | Rule types, endpoints, authentication, profile scope, creation/edit and errors | The connection security list had zero native rows on 2026-12-14; the classic wizard was not opened. Windows returned zero local rules and zero sets for the four authentication and crypto queries, and five ActiveStore queries returned Windows error 5. The shipping reader matched the local count and preserved active-store denial; three packaged GUI scenarios and 41 provider checks passed. See `artifacts/e2e/secpol-overnight/92c2ddc8-connection-and-rehearsal.json` and `artifacts/oracle/secpol/reference/20261203T181446Z-firewall-provider-check.json`. Rule authoring and live save/restore remain open. |
| SCP-012 | IP Security Policies on Local Computer | Legacy policy inventory, assignment, properties, policy store and action behavior | The elevated classic list count was zero on 2026-12-14; independent store enumeration and assignment remain unverified. Classic showed four headers, and the ordinary-token page matched the Windows store-open failure and registry access denial in all eight GUI checks. |
| SCP-013 | Software Restriction Policies | Node visibility, enforcement, security levels, rules, properties and picker flows | The Software Restriction Policies node had no result list; its visible-content-only page displayed "Warning. No Software Restriction Policies Defined." The missing Security Settings Description row 6 belongs to the root and is one of the 18 unread cells. Classic offered to create the absent local policy. The shipping reader matched all seven effective SAFER values, three packaged cases passed on `93f7627e` with sparse creation, local/effective values, rule editing and unknown-record preservation, and the `software-restriction-undefined` case is read-only and proves only the no-policy state and Unrestricted default. See `artifacts/e2e/secpol-overnight/93f7627e-srp-accessibility.json`. Classic pickers and a live edit with SRP defined remain open. |
| SCP-014 | AppLocker | Collections, enforcement modes, rules, properties, validation and save outcomes | All four AppLocker collection lists had zero native rows on 2026-12-14; the four collection nodes were visible. Local and effective XML matched, two sandbox GUI scenarios passed all 18 checks, Windows evaluated eight decisions, and the live script rule save passed in the `applocker-script-rule` case of the elevated live-save folder. Classic rule wizard and enforcement display remain open. |
| SCP-015 | Network List Manager Policies | Profile identities, location/category options, permissions and effective state | The Network List Manager list had zero native rows, confirming its earlier empty page; its count was verified with the other 28. Classic showed Network Name and Description and zero accessible rows; an SDK reader matched all nine typed properties for one connected public network. The ordinary-account shipping native comparison and three sandbox tests passed on `897ff99b`; see `artifacts/e2e/secpol-overnight/897ff99b-full-ship.json` and `897ff99b-focused-secpol.json` in the same folder. Two shipping reads reported one runtime network and the same revision. A parser read 10 local Registry.pol records with zero under the policy path. See `artifacts/oracle/secpol/reference/network-list-gpo-20261203T180558Z.json` and `network-list-gpo-shipping-compare-20261203T184837Z.json` in the same folder. Configured editing and effective display remain open. |
| SCP-016 | Public Key Policies | Visible certificate policies, Windows picker behavior, store scope and cancellation | Five Public Key siblings were excluded by the batch allowlist; the Auto-Enrollment sheet selected only Enrollment Policy Configuration. Security Settings Description row 5 is unread. The GUI reproduced six root rows and saved matching public DER in both sandbox EFS records; the classic wizard offers Browse Directory and Browse Folders with a `.cer` filter. Four EFS scenarios passed 39 checks: the GUI opened a real certificate file, rejected expired and future-dated input, canceled both dialogs and preserved unrelated sandbox policy. The live save passed in the `efs-recovery-agent` case of the elevated live-save folder. See `artifacts/e2e/secpol-overnight/a84ea1f0-efs-picker.json`. Sibling sheets and domain directory selection remain open. |
| SCP-017 | Wired Network (IEEE 802.3) Policies, if visible | Tree/page capture, profile properties, authentication, picker and effective state | Absent among the nine root children in both classic inventories on this VM and token. Confirm on another edition or token; this is not a general absence claim. |
| SCP-018 | Wireless Network (IEEE 802.11) Policies, if visible | Tree/page capture, profile order, authentication, secret handling and picker | Absent among the nine root children in both classic inventories on this VM and token. Confirm on another edition or token; this is not a general absence claim. |
| SCP-019 | Windows-native file, account, rule and certificate pickers | Dialog identity, filter, initial location, selection, cancel, invalid input and errors | The read-only properties batch opened no pickers. Earlier EFS and User Rights picker evidence stands. Classic picker comparison remains open. |
| SCP-020 | Configured versus effective values, apply, refresh and access denial | Before/after captures under ordinary and elevated tokens; exact native state comparison | The 2026-12-14 batch compared no configured or effective values. Elevated run 6 save and restore evidence stands. Classic value comparison remains open. |
| SCP-021 | Keyboard, accessibility, focus, text scale, BWC theme and high contrast | Keyboard/mnemonic order, accessible names, focus sequence, theme and scale captures | The packaged Password Policy page passed F6 and Shift+F6 navigation, Escape from Properties, selection and focus restoration, accessible names, and process-isolated high contrast and 150% text scaling. See `artifacts/e2e/secpol-overnight/7859e540-accessibility-measurements.json`. Other pages and manual keyboard and theme comparison remain open. |
| SCP-022 | Partial failures, cancellation, stale data and recovery | Repeatable classic outcomes for each reachable multi-step family operation | Open. |

The 2026-12-14 capture establishes the 38-node, 264-row and 109-header counts for this VM and
token. Do not extend those counts to another edition or token, and do not publish a completed
family or full shipping parity claim. Add any visible node as a new open row before
implementing that family; mark a candidate absent only with a capture showing the reference
environment and token. Record stable IDs, classic captions, evidence artifact paths, and exact
steps without adding inferred behavior. This evidence gate applies to that family's semantics;
it does not block independent work on a family whose evidence is sufficient. The prior
15-second UI Automation timeout and MMC process-verification refusal remain in the [0.4.0
audit](../audits/0.4.0.md) as history; the 2026-12-14 runs did not reproduce them.

The [security policy engine contract](../contracts/security-policy-engine.md) fixes provider
boundaries and state semantics. The [failure-mode inventory](../failure-modes/secpol.md)
records implementation risks that must be addressed before code is written. The [0.4.0
audit](../audits/0.4.0.md) tracks the release gates and remaining evidence.
