# Security Policy parity audit for 0.4.0

At `8a6b7a3`, the shipping Security Policy editor passed an elevated live save and restore run, two full x64 gates and the per-user installer test. The classic `secpol.msc` comparison for the release candidate has not been run, so no row below claims parity with the classic console. The classic captures that exist were taken earlier on this VM and are summarized in the [parity inventory](secpol-inventory.md). The elevated run (`20261212-070453-2d4d2fce`) passed 1026 of 1026 checks, and nine live-save cases passed. Each case saved the original state, edited an owned target, restored it and reread the result. An independent snapshot of the local Group Policy files, the Safer, SrpV2, EFS and RecoveryConsole keys and the firewall rule counts was equal before and after. That proves the live save and restore path. It does not show that the classic console displays or behaves the same way. Software Restriction Policies is read-only in that run because the shipping editor cannot create it. Native ARM64, Windows 10, domain-joined behavior and a machine that already has SRP defined were not checked. Counts vary by installation.

| Inventory row | Evidence on this revision | Remaining check |
| --- | --- | --- |
| SCP-001 | The earlier elevated classic inventory verified selection on 38 tree nodes and observed 264 rows. On the shipping build, all 38 page titles matched that inventory. | Capture the full classic tree at every level and compare node order, expansion and unavailable nodes. The classic oracle comparison has not been run. |
| SCP-002 | The classic frame menu names (File, Action, View, Help) and toolbar labels were captured earlier. No new menu evidence was collected on this revision. | Capture the complete classic menus and context menus, then compare commands and enablement. |
| SCP-003 | The `account` live-save case, which edits the password history size, passed in elevated run 6. Earlier checks mapped eight rows and verified isolated override editing. | Compare password policy page details and Apply behavior with the classic console. |
| SCP-004 | No live-save case covers lockout: the `account` case in elevated run 6 edits only the password history size. Earlier checks mapped four rows and verified cross-field validation in isolation. | Run a live lockout save and restore. Compare lockout page details, validation messages and Apply behavior with the classic console. |
| SCP-005 | The `basic-audit-directory-service-access` live-save case passed in elevated run 6. Earlier sandbox checks covered nine mapped rows. | Compare the classic dialog and its save behavior. |
| SCP-006 | The `user-rights-firmware-environment` live-save case passed in elevated run 6. The picker preselects users, groups and service accounts since `3291555`, and the test no longer blocks on the picker OK. Earlier checks matched all 45 native access outcomes. | Compare the classic account picker and add and remove flows. |
| SCP-007 | The `security-options-recovery-console` live-save case passed in elevated run 6, and the RecoveryConsole keys were equal before and after. The principal picker preselects users and groups since `8a6b7a3`. Earlier checks matched 106 ordered classic rows. | Compare the classic dialogs for each value type and the effective-value behavior. |
| SCP-008 | The `audit` (advanced) live-save case passed in elevated run 6. Earlier checks matched 60 captured subcategories. | Compare the classic precedence behavior and the subcategory dialogs. |
| SCP-009 | No live-save case covers global object access auditing in elevated run 6. The earlier sandbox and packaged GUI checks stand. | Compare the classic global SACL pages and run a supervised live edit with restoration. |
| SCP-010 | The `firewall-inert-block-rule` live-save case passed in elevated run 6. The firewall rule counts were equal before and after, and the save was proven through local Group Policy `Registry.pol` records (`c917c56`). The reader treats null address, port and service filters as Any since `c22dbd0`. | Compare the classic rule properties and effective-state display. |
| SCP-011 | No live-save case covers connection security rules in elevated run 6. Earlier read-only and sandbox checks stand. | Compare the classic wizard and rule properties. Check rule authoring with a live save and restore. |
| SCP-012 | No new evidence on this revision. The earlier ordinary-token store-open failure match stands. | Count and assign legacy policies under an elevated token and compare with the classic console. |
| SCP-013 | The `software-restriction-undefined` case passed in elevated run 6. It is read-only and proves the no-policy state only, because the shipping editor cannot create SRP. The Safer key was equal before and after. | Run a live SRP edit on a machine that already has SRP defined, and compare the classic picker flows. |
| SCP-014 | The `applocker-script-rule` live-save case passed in elevated run 6. Staleness is decided by the local GPO revision only since `c0fe21b`, so a Group Policy refresh that changes the effective policy no longer refuses a removal. The SrpV2 key was equal before and after. | Compare the classic rule wizard and enforcement display. |
| SCP-015 | No live-save case covers Network List Manager policies in elevated run 6. The earlier ordinary-account comparison on `897ff99b` stands. | Compare the classic native item count and check configured editing. |
| SCP-016 | The `efs-recovery-agent` live-save case passed in elevated run 6, and the EFS key was equal before and after. File dialogs are accepted through the Open split button since `d313314`. | Compare the other classic property sheets and domain directory selection. |
| SCP-017 | No new evidence on this revision. The node was absent among the nine direct children observed earlier. | Confirm on the complete classic reference run. |
| SCP-018 | No new evidence on this revision. The node was absent among the nine direct children observed earlier. | Confirm on the complete classic reference run. |
| SCP-019 | Elevated run 6 exercised the real User Rights picker and the Windows file dialog through the Open split button. The Security Options principal picker change in `8a6b7a3` was not exercised live. The earlier EFS picker run stands. | Compare dialog identity, filter, initial location and error outcomes with the classic console. |
| SCP-020 | In elevated run 6, each live-save case saved the original state, edited an owned target, restored it and reread. The independent before and after snapshot was equal. | Compare configured and effective values, refresh and access denial with the classic console under ordinary and elevated tokens. |
| SCP-021 | Full x64 gates 1 and 2 passed 606 of 638 tests, with 32 skipped, on this revision. The earlier Password Policy accessibility run stands. | Do the manual keyboard, theme and high-contrast comparison on the other pages, and a real Windows Text size change. |
| SCP-022 | The inventory still lists this row as pending. In elevated run 6, every restore left the machine equal to the pre-run snapshot. | Repeat classic outcomes for each reachable multi-step operation. |

## Reproduce the recorded checks

Run the classic comparison from an Administrator PowerShell with Local Security Policy open, in two separate commands:

```powershell
node scripts/oracle.js --tool secpol --only inventory --skip-build
node scripts/oracle.js --tool secpol --only properties-batch --allow-elevated-reader --skip-build
```

The full gate and the per-user installer test are run from the repository root on Windows x64:

```powershell
node scripts/test-all.js --rid win-x64
node scripts/test-installer-e2e.js --rid win-x64
```

The local evidence folders are under `artifacts/e2e/0.4.0-rc/` and are git-ignored. The elevated run is in `elevated-8a6b7a3/`, the gates are in `gate-1/` and `gate-2/`, and the installer result is in `installer-8a6b7a3/`.

The [0.4.0 audit](../audits/0.4.0.md) records the failed earlier runs, the gate 1 first attempt and the open checks. The [engine contract](../contracts/security-policy-engine.md) describes the provider boundaries and state semantics.
