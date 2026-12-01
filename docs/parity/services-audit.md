# Services parity audit for 0.3.0

The shipping engine enumerated the same 298 Win32 service names as `Win32_Service` on the x64 development machine. The count varies by installation. The read-only checks also exercised configuration reads, missing-service errors, and a service whose recovery action is `OwnRestart`. Live classic-console comparisons and elevated mutation checks are still open.

| Inventory row | Evidence on this revision | Remaining check |
| --- | --- | --- |
| MENU-001 | The static index identifies the classic command strings. GUI tests open the Action menu for five seeded service configurations, open File → Options, and verify the Help entries. | Compare the frame and Action menus with a running classic console. |
| CTX-001 | GUI tests open the root and selected-service context menus and inspect All Tasks. | Compare their contents and ordering with the classic console. |
| TOOL-001 | GUI tests check all five toolbar buttons across stopped, disabled, running, running without accepted controls, and paused fixtures. | Measure classic enablement for each service state, including transitions. |
| DLG-001 | The static resources identify all four pages, including Dependencies in `ServDeps.dll.mui`. GUI tests open Properties by double-click, toolbar, and context menu. On local fixtures they check startup-type changes, service controls, credentials, recovery actions and dependency groups. All four pages opened on the real Windows Event Log service and on a read-only remote fixture. | Compare each rendered page and its Apply behavior with the classic console. |
| DLG-002 | The static index identifies templates 215 and 219. Fake-backed GUI tests exercise both confirmations. A restart restores previously active dependents in dependency order and leaves an originally stopped dependent alone. Failure and cancellation report partial completion. | Compare classic dialog captions, body text and layout. The BWC confirmation captions at `8d1b71b` both read “Services.” |
| DLG-003 | The BWC dialog handles a seeded remote computer, loopback, an invalid name, an unreachable target, cancellation and return to Local. Switching targets clears the previous selection and binds reads to the accepted computer. Remote targets are read-only. | Identify the classic selector and compare real connection outcomes on a second machine. |
| ACC-001 | On the Services Log On page, the keyboard test selected This account and reached the masked password field with Tab and the confirmation field with Alt+F. Applying mismatched passwords showed an error and kept the edit pending without another configuration write. The shipping run checked visible page names and labels on all four tabs. | Compare Services mnemonic order, accessible names and focus with the classic console. |
| MSG-001 | Log On shows the restart notice. Its account lookup failure, grant refusal and success paths have distinct messages. The static scan at `cdbfd98` found no exact shipping text match for classic IDs 32887–32889 in either `filemgmt.dll` or its MUI. The fake-backed test observed a denied grant. | Verify the lookup and success paths and compare the classic messages on a user-owned service. The sandbox refuses account-right changes. |
| VIEW-001 | GUI tests verify the five columns, continued browsing after an individual read fails, Extended and Standard views, and persistence of sort, tab, column and tree width. | Compare these views side by side with the classic console. |
| BEH-001 | The shared contract exercises pending states with a deterministic clock. Fake-backed GUI tests exercise progress, cancellation, dependent refusal, a dependency cycle, and a restart that fails partway through restoring dependents. | Measure classic progress and timeout on an owned fixture. |
| SCM-001 | Native reads matched the local Win32 service set. A real shipping GUI run collected every grid row by index and matched all 298 localized display names, including their multiplicities. | Repeat on a second Windows installation and compare its classic console side by side. |
| SCM-002 | The fake contract exercises dependency reads and rejects unauthorized writes. | Run the elevated contract against owned test services and verify cleanup. |

## Reproduce the recorded checks

Run these commands from the repository root on Windows x64. The two contract runs write separate TRX reports. The GUI runner prints the path of its run-specific JSON, which records each assertion, test outcome and configuration guard. At the V1–V3 checkpoint, run `20261201T130549Z-41705e2d` passed 14 tests and 128 checks. The service-configuration guard found the same hashes for all 799 services before and after the run.

```powershell
npm run oracle -- --tool services --only resources
dotnet test tests/Bwc.Scm.Tests/Bwc.Scm.Tests.csproj -c Release -p:Platform=x64 --report-trx --results-directory artifacts/scm-audit/ship
dotnet test tests/Bwc.Scm.Tests/Bwc.Scm.Tests.csproj -c Release -p:Platform=x64 -p:BwcFlavor=E2E --report-trx --results-directory artifacts/scm-audit/e2e
node scripts/dotnet-build.js --rid win-x64 --flavor e2e
node scripts/test-e2e.js --rid win-x64 --flavor e2e --filter 'TestCategory=Services|FullyQualifiedName~CategoryGuardTests'
node scripts/dotnet-build.js --rid win-x64 --flavor ship
node scripts/test-e2e.js --rid win-x64 --flavor ship --filter 'FullyQualifiedName~ServicesShipReadOnlyTests|FullyQualifiedName~CategoryGuardTests'
```

The [parity inventory](services-inventory.md) records module names, template identifiers and the limits of the static extraction. The [engine contract](../contracts/service-engine.md) describes the fake and native configuration paths.

At `f10cafa`, repeating the Services GUI filter passed all 22 tests and 186 checks. The test opened a local and a remote fixture with the same internal service name. Only the local fixture received a configuration change. All 799 real service configuration hashes matched before and after run `20261201T144533Z-ed2dca0a`.

Shipping run `20261201T155754Z-40f7d77f` compared exact `Win32_Service` membership with localized display names from `Get-Service`. Four raw WMI labels differed from their localized names. Every Windows service joined by its internal name, all 298 UI rows matched, and all 799 configuration hashes stayed unchanged. The run opened Windows Event Log Properties, checked its caption and controls, saved a screenshot and closed with Cancel. All three tests and 23 checks passed.

The repeat run `20261201T161339Z-422ce80b` read all 298 indexed rows in 5.5 seconds using 11 overlapping viewports. The previous one-row scroll took 51.4 seconds on the same desktop. Both runs checked every row and its localized display name.

Shipping run `20261201T171859Z-ae3fcae9` opened the four Properties tabs of Windows Event Log, checked their localized captions and labels, returned to General, and closed with Cancel. All 27 checks passed. All 298 rows matched and the before-and-after configuration hashes agreed for all 799 services. At 144 DPI, the General help sentence wrapped in full.

At `19d0399`, shipping run `20261201T192954Z-faeaca45` repeated the four-page Windows Event Log check and passed all 27 assertions. Fake-backed run `20261201T192724Z-d41bbe16` verified that cancelling Browse kept the draft, manual entry wrote only after Apply, and the owned refusal dialog showed the access-denied code without exposing the entered credentials. That run also identified appearance-test sampling errors. Native selection of a real account and a successful rights grant remain open.

Appearance run `20261201T193714Z-c8886821` passed all 113 checks. It captured all four pages in Light, Dark and the 1.5 text-scale override, checked the General fields for clipped glyphs, and measured both empty dependency trees after moving focus to Cancel. The 12 page images also received visual review in the preceding run. The scale override changes layout metrics within the test process. A real Windows Text size change remains on the open-check list.

The four-page [static string comparison](oracle/services/string-parity.json) covers 2,212 module-qualified IDs. It found 186 text matches, 50 format templates, and 1,976 absent IDs, up from 174 matches at the General-only checkpoint. These totals include shared MMC resources for other snap-ins. A text match alone cannot establish where or when a string appears on screen. Regenerate the report with `node scripts/check-regedit-strings.js --tool services` after generating the Services resources above.
