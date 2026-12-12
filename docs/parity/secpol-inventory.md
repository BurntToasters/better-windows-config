# Security Policy parity inventory

The target is the standalone BWC Security Policy console compared with the locally reachable
`secpol.msc` behavior on the reference machine. Frame and partial tree evidence are
recorded below. No row claims family parity, and candidate families do not assert that a node
is present on the local installation.

Reference environment supplied for the 0.4.0 plan: Windows 11 Enterprise 25H2 x64, build
26200.9974, en-US, workgroup, active console, ordinary shell.

Elevated live-save evidence: on commit `8a6b7a3` the elevated runner (shipping providers, real-save
marker, via `scripts/elevated-runner`) passed 1026 of 1026 checks on 2026-12-12 under runner
runId `20261212-070453-2d4d2fce`. Its live-save case folder is
`artifacts/e2e/0.4.0-rc/elevated-8a6b7a3/secpol-live-save/20261212T070453Z-fbf87861/`. It holds
nine case artifacts, all with outcome `pass`: `account`, `audit`,
`basic-audit-directory-service-access`, `user-rights-firmware-environment`,
`security-options-recovery-console`, `firewall-inert-block-rule`, `applocker-script-rule`,
`efs-recovery-agent` and `software-restriction-undefined`. Each case saved the original state,
edited only an owned target through the shipping UI, restored it and compared an independent
reread. A separate snapshot of the GroupPolicy tree and the touched HKLM keys was equal before and after the run.
The Software Restriction Policies case is read-only: the shipping editor cannot create that
policy, so it proves only the no-policy state and the default level "Unrestricted". Two full
x64 gates also passed 41 of 41 steps on `8a6b7a3` (step 40: 606 passed, 0 failed, 32 skipped
of 638), with gate runIds `20261212T091730Z-ff5eabf6` and `20261212T104202Z-03591f7e` in
`artifacts/e2e/0.4.0-rc/gate-1/` and `gate-2/`. The per-user installer E2E passed 321 of 321
checks. The classic MMC oracle comparison for Local Security Policy has not been run on this
commit (`node scripts/oracle.js --tool secpol --only inventory --skip-build` and `--only
properties-batch --allow-elevated-reader --skip-build`), so no row below claims classic parity.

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

The latest elevated inventory verified selection on 38 tree nodes and observed 264 rows.
It restored the original selection and every expansion it changed. One deeply nested
Firewall overview reached the visible-control depth limit. The capture records repeated
observations after selection. Per-cell values and dialog behavior need separate checks.
See `artifacts/oracle/secpol/inventory/20261203T074652Z-7f78d221.json`.
The [implementation audit](../audits/0.4.0.md) identifies the machine references for
account policies, user rights, security options, audit subcategories and firewall stores.

| ID | Candidate behavior | Evidence required | Status |
| --- | --- | --- | --- |
| SCP-001 | Full console tree, node order, expansion, unavailable nodes and visible extensions | Local classic tree capture at every level, edition and token recorded | Partial. Selection verified on 38 observed nodes. Extension and pane coverage unresolved. |
| SCP-002 | Frame, Action, View, Help and context menus; commands and enablement | Menu text, order, selection state and command outcome captures | Partial: frame menu and toolbar labels captured; complete menus and behavior pending |
| SCP-003 | Account Policies, password policy | Page structure, labels, values, validation, apply/cancel behavior and classic errors | Eight rows observed and mapped. Isolated override editing verified. Four effective values checked. A live save and restore of the password history size passed in the `account` case of the elevated live-save folder. Classic comparison pending. |
| SCP-004 | Account Policies, account lockout policy | Threshold, duration, reset fields, defaults and cross-field validation captures | Four rows observed and mapped. Isolated edits and cross-field validation verified. Three effective values checked. The elevated `account` case edited only the password history size, so a live lockout save and restore remains open, as does the classic comparison. |
| SCP-005 | Local Policies, Audit Policy | Every locally visible category, success/failure flags, defaults and save behavior | Nine rows mapped and exported. Sandbox store edits and BWC GUI checked. Live save, restore and independent reread passed in the `basic-audit-directory-service-access` case of the elevated live-save folder. Classic dialog comparison pending. |
| SCP-006 | Local Policies, User Rights Assignment | Rights list, account/SID picker, add/remove flows, unresolved principals and errors | [45 classic rows](oracle/secpol/user-rights.json). The provider matched all 45 native access outcomes on this VM and passed 21 sandbox checks, including explicit-empty assignments. Sandbox GUI add, remove, undo and reopen passed. The native account picker canceled with Escape, leaving Apply disabled and the file unchanged. Live save and restoration passed in the `user-rights-firmware-environment` case of the elevated live-save folder. Classic comparison remains open. |
| SCP-007 | Local Policies, Security Options | Visible option identities, value types, configured/effective behavior and validation | The shipping reader matched [106 ordered classic rows](oracle/secpol/security-options.json) and obtained 63 effective values. Two reads were denied and 41 values were unknown. All local overrides were absent. Four sandbox GUI scenarios passed, covering typed edits, independent ACLs and stale-value handling. See `artifacts/e2e/secpol-overnight/93891792-options-srp.json`. Live save and restore passed in the `security-options-recovery-console` case of the elevated live-save folder. Classic dialog comparison remains open. |
| SCP-008 | Advanced Audit Policy Configuration | Visible subcategories, policy values, precedence and unavailable states | [60 captured rows and native GUIDs](oracle/secpol/audit-subcategories.json) across nine categories. Configured edits passed sandbox checks. The ordinary-token shipping reader preserved native denial. A live advanced audit save and restore passed in the `audit` case of the elevated live-save folder. Classic precedence comparison remains open. |
| SCP-009 | Global Object Access Auditing | Visible global SACL policy pages, object types, values and apply behavior | File and registry SACLs passed sandbox set, reread and removal. The detached Windows auditing dialog added failure auditing to the seeded ACE. Shipping effective reads returned Windows error 1314 for both. The packaged BWC modal flow passed 13 checks covering native navigation, staging, cancellation and sandbox persistence. Classic comparison and live edits remain open. |
| SCP-010 | Windows Firewall with Advanced Security | Profile settings, inbound/outbound rules, properties, context commands and effective state | Native reader matched configured and effective values for nine profile fields. Local store had zero rules. The packaged sandbox passed 14 firewall scenarios and all 59 checks, including rule properties and creation. An inert block rule written through the local GPO store, then restored, passed in the `firewall-inert-block-rule` case of the elevated live-save folder. Classic comparison remains open. |
| SCP-011 | Connection Security Rules | Rule types, endpoints, authentication, profile scope, creation/edit and errors | Windows returned zero local rules and zero sets for each of the four authentication and crypto set queries. The five ActiveStore queries each returned Windows error 5. The shipping reader matched the local rule count and preserved active-store denial with no count. Three packaged GUI scenarios verified configured fields, a unique effective match, and the distinction between a denied query and an empty store. See `artifacts/e2e/secpol-overnight/92c2ddc8-connection-and-rehearsal.json`. The native reader, detached description payload and write-error handling passed 41 checks in `artifacts/oracle/secpol/reference/20261203T181446Z-firewall-provider-check.json`. Rule authoring and live save/restore remain open. |
| SCP-012 | IP Security Policies on Local Computer | Legacy policy inventory, assignment, properties, policy store and action behavior | Classic showed four headers. The ordinary-token page matched the Windows store-open failure and corroborating registry access denial in all eight GUI checks. Policy count and assignment remain unverified. |
| SCP-013 | Software Restriction Policies | Node visibility, enforcement, security levels, rules, properties and picker flows | Classic offered to create the absent local policy. The shipping reader matched all seven effective SAFER values. Three packaged SRP cases passed on `93f7627e`, covering sparse creation, separate local and effective values, rule editing and preservation of unknown records. See `artifacts/e2e/secpol-overnight/93f7627e-srp-accessibility.json`. The `software-restriction-undefined` case of the elevated live-save folder is read-only: it proves only the no-policy state and the default level "Unrestricted", because the shipping editor cannot create Software Restriction Policies. Classic picker comparison and a live edit on a machine that has the policy defined remain open. |
| SCP-014 | AppLocker | Collections, enforcement modes, rules, properties, validation and save outcomes | Four collection nodes visible. Local and effective XML matched Windows on this VM. Two packaged sandbox GUI scenarios passed all 18 checks, including create, edit, delete, cancellation and sibling preservation. Windows independently evaluated eight policy decisions. A live script rule save and restore passed in the `applocker-script-rule` case of the elevated live-save folder. Classic comparison remains open. |
| SCP-015 | Network List Manager Policies | Profile identities, location/category options, permissions and effective state | Classic showed Network Name and Description and exposed zero accessible rows. An independent Windows SDK reader matched all nine typed properties for one connected public network. The ordinary-account shipping GUI native comparison and all three sandbox Network List tests passed on `897ff99b`. See `artifacts/e2e/secpol-overnight/897ff99b-full-ship.json` and `897ff99b-focused-secpol.json` in the same folder. An independent parser read all 10 records in the local machine Registry.pol and found zero under the signature policy path extracted from nlmgp.dll. See `artifacts/oracle/secpol/reference/network-list-gpo-20261203T180558Z.json`. Two standard-account reads from the shipping engine matched that zero count, reported one runtime network and returned the same revision. See `artifacts/oracle/secpol/reference/network-list-gpo-shipping-compare-20261203T184837Z.json`. Configured editing and the classic native item count remain open. |
| SCP-016 | Public Key Policies | Visible certificate policies, Windows picker behavior, store scope and cancellation | The GUI reproduced all six root rows in order and saved matching public DER in both sandbox EFS records. The installed classic wizard offers Browse Directory and Browse Folders, with a `.cer` filter. Four packaged EFS scenarios passed all 39 checks. The GUI opened a real certificate file, rejected expired and future-dated input, canceled both dialogs and preserved unrelated sandbox policy. See `artifacts/e2e/secpol-overnight/a84ea1f0-efs-picker.json`. A live EFS recovery agent save and restore passed in the `efs-recovery-agent` case of the elevated live-save folder. Other property sheets, domain directory selection and classic comparison remain open. |
| SCP-017 | Wired Network (IEEE 802.3) Policies, if visible | Tree/page capture, profile properties, authentication, picker and effective state | Absent among the nine direct children observed under Security Settings. Confirm on the complete reference run. |
| SCP-018 | Wireless Network (IEEE 802.11) Policies, if visible | Tree/page capture, profile order, authentication, secret handling and picker | Absent among the nine direct children observed under Security Settings. Confirm on the complete reference run. |
| SCP-019 | Windows-native file, account, rule and certificate pickers | Dialog identity, filter, initial location, selection, cancel, invalid input and errors | Pending |
| SCP-020 | Configured versus effective values, apply, refresh and access denial | Before/after captures under ordinary and elevated tokens; exact native state comparison | Pending |
| SCP-021 | Keyboard, accessibility, focus, text scale, BWC theme and high contrast | Keyboard/mnemonic order, accessible names, focus sequence, theme and scale captures | The packaged Password Policy page passed F6 and Shift+F6 navigation, Escape from Properties, selection and focus restoration, accessible names, and process-isolated high contrast and 150% text scaling. See `artifacts/e2e/secpol-overnight/7859e540-accessibility-measurements.json`. Other pages and manual keyboard and theme comparison remain open. |
| SCP-022 | Partial failures, cancellation, stale data and recovery | Repeatable classic outcomes for each reachable multi-step family operation | Pending |

The full local capture determines the final family list. Add any visible node as a new
pending row before implementing that family; mark a candidate absent only with a capture
showing the reference environment and token. Record stable IDs, classic captions, evidence
artifact paths, and exact steps without adding inferred behavior. This evidence gate applies
to that family's semantics; it does not block independent work on a family whose evidence is
sufficient. Do not publish a node count, row count, completed family, or shipping parity claim
until the capture establishes it. The prior 15-second UI Automation timeout and MMC
process-verification refusal remain in the [0.4.0 audit](../audits/0.4.0.md); the shallow
frame pass does not resolve them for family-level capture.

The [security policy engine contract](../contracts/security-policy-engine.md) fixes provider
boundaries and state semantics. The [failure-mode inventory](../failure-modes/secpol.md)
records implementation risks that must be addressed before code is written. The [0.4.0
audit](../audits/0.4.0.md) tracks the release gates and remaining evidence.
