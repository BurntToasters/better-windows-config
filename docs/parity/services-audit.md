# Services parity audit for 0.3.0

The shipping engine enumerated the same 298 Win32 service names as `Win32_Service` on the x64 development machine. The count varies by installation. The read-only checks also exercised configuration reads, missing-service errors, and a service whose recovery action is `OwnRestart`. Live classic-console comparisons and elevated mutation checks are still open.

| Inventory row | Evidence on this revision | Remaining check |
| --- | --- | --- |
| MENU-001 | The static resource index identifies the classic command strings. | Compare the frame and Action menus in a running console. |
| CTX-001 | No live capture yet. | Compare root and selected-service context menus. |
| TOOL-001 | The snap-in supplies five command labels and descriptions. | Measure actual enablement for each service state. |
| DLG-001 | The static resources identify all four pages, including Dependencies in `ServDeps.dll.mui`. | Compare the rendered pages and Apply behavior. |
| DLG-002 | The resource index identifies templates 215 and 219. In `filemgmt.dll.mui`, strings 133 and 134 distinguish stopping dependents from restarting them with the selected service. | Exercise both confirmations and verify the resulting state of every dependent. |
| DLG-003 | The static inventory records two candidate computer selectors. | Identify the dialog actually opened and compare the connection outcomes. |
| ACC-001 | Shared property-sheet E2E covers tab navigation, Apply, masked password input and hidden pages. | Verify navigation and accessible names on the actual Services pages. |
| MSG-001 | The inventory identifies three distinct logon-right messages. | Match UI text and error codes to the captured paths. |
| VIEW-001 | `ServicesScaffold_ShowsSeededNamesAndPersistsPlacement` verifies the list opens, shows the seeded names, restores placement and leaves service configuration unchanged. | Compare the five columns, sorting, Extended pane and Standard view. |
| BEH-001 | The shared contract exercises pending states with a deterministic clock. | Measure the classic progress dialog and timeout on an owned fixture. |
| SCM-001 | Native read-only tests and an independent Windows enumeration agree on the Win32 service set. Missing descriptions retain the rest of the configuration. | Compare the shipping GUI list to the independent enumeration. |
| SCM-002 | The fake contract exercises dependency reads and rejects unauthorized writes. | Run the elevated contract against owned test services and verify cleanup. |

## Reproduce the recorded checks

Run these commands from the repository root on Windows x64. The two contract runs write separate TRX reports. The GUI runner prints the path of its run-specific JSON, which records each assertion, test outcome and configuration guard.

```powershell
npm run oracle -- --tool services --only resources
dotnet test tests/Bwc.Scm.Tests/Bwc.Scm.Tests.csproj -c Release -p:Platform=x64 --report-trx --results-directory artifacts/scm-audit/ship
dotnet test tests/Bwc.Scm.Tests/Bwc.Scm.Tests.csproj -c Release -p:Platform=x64 -p:BwcFlavor=E2E --report-trx --results-directory artifacts/scm-audit/e2e
node scripts/dotnet-build.js --rid win-x64 --flavor e2e
node scripts/test-e2e.js --rid win-x64 --flavor e2e --filter FullyQualifiedName~ServicesScaffold
```

The [parity inventory](services-inventory.md) records module names, template identifiers and the limits of the static extraction. The [engine contract](../contracts/service-engine.md) describes the fake and native configuration paths.
