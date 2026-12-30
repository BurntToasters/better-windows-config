# 0002: File ownership during parallel work

Workers run in parallel lanes. Each lane owns a directory; only the manager edits shared files.
A worker that needs a change to a shared file reports it instead of making it.

## Manager-owned shared files

- `BetterWindowsConfig.slnx`, `global.json`, `nuget.config`
- `Directory.Build.props`, `Directory.Build.targets`, `Directory.Packages.props`,
  `build/*.props`
- `package.json` (a scripts-lane worker may be granted the `scripts` block for one batch)
- `src/Bwc.Registry/NativeMethods.txt`, every other `NativeMethods.txt`
- `src/*/App.xaml` of exe heads
- `src/Bwc.UI/Themes/Dense.xaml` (theme metrics; package U1 owns it for its batch)
- The command table of each tool (menu and accelerator definitions)
- Every `Strings/*/Resources.resw`
- `AGENTS.md`, `docs/contracts/**`, `docs/decisions/**`

Features register through new files (a new command class, a new dialog file, a new `.resw`
under the feature's own folder) so parallel packages do not collide.

## Lanes

| Lane | Owns | Packages |
|---|---|---|
| Scripts | `scripts/`, `.github/` | F2, F5, D4 to D9 |
| Tests | `tests/` | F4 |
| Core and Hub | `src/Bwc.Core/`, `src/Bwc.Hub/` | H1, H2 |
| UI controls | `src/Bwc.UI/` | U1 to U11 |
| Registry engine | `src/Bwc.Registry/` | B1 to B11 |
| Registry Editor | `src/Bwc.Regedit/`, `src/Bwc.Regedit.App/` | R1 to R14 |
| Distribution | `installer/`, `src/Bwc.Update/` | D1 to D3 |

Inside a lane, two workers may run at once only if the manager splits the lane's directory
between them by subfolder for that batch.

## 0.2.0 additions (Local Group Policy Editor)

The rules above still apply. Release 0.2.0 adds the lanes and shared files below. The plan with the
full piece table is the manager's; the ids here match it.

### New manager-owned shared files

- `src/Bwc.Gpedit.App/App.xaml` (the exe head, like every other `src/*/App.xaml`)
- The `NativeMethods.txt` of each new project: `src/Bwc.Gpo/`, `src/Bwc.Policy/`,
  `src/Bwc.Gpedit/`, `src/Bwc.Gpedit.Editor/`, and `src/Bwc.Gpedit.App/`
- `docs/contracts/policy-engine.md` (covered by `docs/contracts/**`)

### New lanes

| Lane | Owns | Pieces |
| --- | --- | --- |
| Docs foundation | `docs/contracts/policy-engine.md`, `docs/decisions/0002-file-ownership.md`, `docs/parity/gpedit-inventory.md`, version files | M0 |
| Fixtures | `docs/parity/oracle/gpedit/fixture/` | F1 |
| Oracle | `tools/Bwc.Oracle.Resources/`, `scripts/oracle.js`, `scripts/check-regedit-strings.js`, `.gitignore` (O1); `tools/Bwc.Oracle.Capture/Gpedit/Session/` (O2), `.../Driver/` (O3a), `.../Matrix/` (O3b); goldens in `docs/parity/oracle/gpedit/` | O1, O2, O3a, O3b |
| Scaffold | new `src/` projects, `src/Bwc.Core/`, `src/Bwc.Hub/`, the build and flavor scripts, `BetterWindowsConfig.slnx` | S1a |
| Distribution | `installer/`, `src/Bwc.Update/` and its tests, release scripts | S1b |
| Guards | `scripts/check-policy-writer.js`, gate steps, `tests/Bwc.E2E/Harness/GpoGuard.cs`, `docs/failure-modes/quality-gate.md` | G0 |
| Gpo engine | `src/Bwc.Gpo/Pol/` and `tests/Bwc.Gpo.Tests/Pol*` (E1); `src/Bwc.Gpo/{Store,Comments,Refresh}/` (E3) | E1, E3 |
| Policy engine | `src/Bwc.Policy/Admx/` (E2); `src/Bwc.Policy/Model/` (E4); `src/Bwc.Policy/{Filter,Store}/` (E5) | E2, E4, E5 |
| Console frame | `src/Bwc.UI/Console/Shell/` (U2a), `.../List/` (U2b), `.../Extended/` (U2c), `.../Frame/` (U3a), `.../Favorites/` and `.../Options/` (U3b) | U2a to U3b |
| UI controls (shared additions) | `src/Bwc.UI/{Menu,Tree,Icons}` and `src/Bwc.Regedit/Commands/RegeditMenu.cs` (U1a); `src/Bwc.UI/Dialogs/` (U1b) | U1a, U1b |
| Editor | `src/Bwc.Gpedit.Editor/Dialog/` (G3a), `.../Options/` (G3b) | G3a, G3b |
| Gpedit | `src/Bwc.Gpedit/{Tree,List,Policy}` (G1), `Commands` (G2), `Save` (G4), `Filter` (G5), `Templates` (G6) | G1, G2, G4 to G6 |
| Elevated interop | `tests/Bwc.E2E/Gpedit/Interop/`, `scripts/elevated-runner/` | A2 |

Inside a lane, the same one-worker-per-subfolder rule as above applies. Engine tests live under
`tests/Bwc.Gpo.Tests/` and `tests/Bwc.Policy.Tests/` and belong to the piece that owns the code they
cover. GUI tests live under `tests/Bwc.E2E/Gpedit/` and `tests/Bwc.E2E/Console/` and belong to the
piece that holds the token.

### Rules that matter for parallel batches

- **Token.** `publish/<rid>-e2e` and `tests/Bwc.E2E` are shared. In one batch, only one piece
  publishes `publish/<rid>-e2e` and runs GUI tests. Pieces marked `T` in the plan hold the token;
  the manager gives it to one of them per batch.
- **Builds.** No two workers build the same project at once. A worker builds its own project with
  `--no-dependencies`. The manager does the full build at the start of each batch. The public API
  of an upstream project changes only between batches.
- **Strings.** Each piece owns its own `.resw` file inside its own project (for example
  `Strings/en-US/Filter.resw`). Workers do not edit a shared `Resources.resw` and never share one
  `.resw` file.
- **Commits.** Workers never commit. The manager commits a checkpoint after each accepted batch.

## 0.3.0 additions (Services)

| Lane | Owns | Pieces |
| --- | --- | --- |
| Services oracle | Resource extraction, the Services capture session and its evidence | D1 to D5 |
| Shared dialogs | Classic dialog control sets, tab navigation and property sheets | A1 to A3 |
| Console host | Shared modal, navigation, frame and view settings behavior | B1 to B4 |
| SCM engine | `src/Bwc.Scm`, SCM contract tests, test service and writer guard | C1 to C5 |
| Scaffold and distribution | Services head, Hub catalog, installer, shortcuts and build inventory | S1, S2 |
| Services UI | List, commands, operations, Properties pages and computer selection | V1 to V8 |

The manager owns solution membership, version files, gate wiring, the service-engine contract,
the Services app resources and native method list. Each UI piece owns its own resource file and
E2E cases. One piece at a time owns the shared publish folder and desktop.

## 0.4.0 additions (Local Security Policy)

The 0.4.0 goal is a standalone `BwcSecpol.exe` with classic parity for the locally reachable
`secpol.msc` surface, BWC-themed pages and Windows-native pickers. The local tree inventory
decides family scope; candidate nodes do not count as captured or implemented behavior. The
contract is `docs/contracts/security-policy-engine.md`; the pre-implementation failure list is
`docs/failure-modes/secpol.md`.

### Manager-owned shared files and boundaries

- `BetterWindowsConfig.slnx`, build metadata, version files, installer wiring, gate wiring and
  shared publish layout.
- The `App.xaml` and native method lists for `src/Bwc.Secpol.App` and other new projects.
- `docs/contracts/security-policy-engine.md`, this file and the release audit. The docs lane
  owns the parity inventory and failure-mode list until its handoff.
- The standalone app command table and any shared Hub catalog or shortcut registration.
- `Bwc.Gpo` remains the only direct Group Policy file writer. Where the classic oracle
  identifies a security extension as GPO-backed, Security Policy delegates authoring through
  the approved `Bwc.Gpo` API and preserves unrelated GPO data. It does not write protected
  files directly or route writes through the Group Policy editor UI.
- The manager grants the one-at-a-time desktop token for FlaUI tests and live elevated runs.
  The existing live-write harness requires its explicit real-save marker; this harness
  prerequisite is not a statement about user authorization.

### New lanes

| Lane | Owns | Work |
| --- | --- | --- |
| Docs foundation | `docs/contracts/security-policy-engine.md`, `docs/failure-modes/secpol.md`, `docs/parity/secpol-inventory.md`, `docs/audits/0.4.0.md`, this addition | 0.4.0 contract and evidence plan |
| Security Policy engine | `src/Bwc.SecurityPolicy/` by provider subfolder | Snapshot model, typed provider errors, validation, native reads and family-owned writes |
| Security Policy view | `src/Bwc.Secpol/` by page or family subfolder | BWC-themed pages, navigation, Windows pickers, localized presentation and cancellation |
| Standalone app head | `src/Bwc.Secpol.App/` except manager-owned `App.xaml` and native method list | Executable composition and launch integration |
| Oracle and capture | `tools/Bwc.Oracle.Capture/Secpol/` and its owned capture resources | Local classic inventory and repeatable capture artifacts |
| E2E and live interop | `tests/Bwc.E2E/Secpol/` by family; the manager assigns the shared elevated-runner batch | Compile-only fixture seams and guarded shipping-provider checks with independent per-family restore proof |
| Distribution | `installer/`, publish/release files and owned installer E2E cases | New executable packaging, old-layout upgrade and rollback |

Each family provider has one named native writer. Before a provider is implemented, the
manager assigns its exact subfolder and native method list. A UI worker owns only its page and
page-local resources; shared shell or resource files require a manager handoff. The E2E lane
preserves the existing FlaUI process mutex and writes separate, repeatable outcome artifacts.
Live tests snapshot original presence as well as value, restore each family independently and
prove restoration by rereading native state.

The acceptance token is serialized: two full x64 gates must run on the same clean commit,
installer coverage must include previous layouts, upgrades and rollback, elevated shipping
edits must restore with independent proof, and a manual shipping walkthrough must be recorded.
ARM64 cross-publishing, native ARM64, Windows 10 and domain-joined coverage remain separate
items in the audit. Workers do not commit; the manager owns accepted checkpoints.

## 0.4.1 additions (fix and polish)

0.4.1 fixes the findings in [the 0.4.1 audit](../audits/0.4.1.md). The rules above still apply.
Pieces in one batch never share a project. The manager owns the version files, the contracts, this
file, the audit, every shared `Resources.resw`, and all GUI test runs. Workers write GUI tests but do
not build or run `tests/Bwc.E2E`.

| Piece | Batch | Area | Owns |
| --- | --- | --- | --- |
| P01 | 1 | Core | `src/Bwc.Core/`, `tests/Bwc.Core.Tests/`, `docs/failure-modes/core.md` |
| P02 | 1 | Release scripts | `scripts/release-*.js`, `scripts/run-release*.js`, `scripts/lib/{release-context,release-policy,github-release,update-manifest}.js`, `scripts/sign-update-manifest.js`, `scripts/assemble-bundle.js`, `scripts/build-installer.js`, `scripts/*-selftest.js` for release, `docs/failure-modes/{release,build-scripts}.md` |
| P03 | 1 | Elevated runner and E2E check scripts | `scripts/elevated-runner/`, `scripts/e2e/`, `docs/elevated-runner.md` |
| P04 | 1 | Gate scripts | `scripts/test-all.js`, `scripts/test-e2e.js`, `scripts/run-app.js`, `scripts/run-restricted.ps1`, `docs/failure-modes/quality-gate.md` |
| P05 | 1 | Guards and hooks | `scripts/check-*.js`, `scripts/strip-coauthor-trailers.js`, `scripts/install-git-hooks.js`, `scripts/validate-no-em-dash.js`, `scripts/lint-comments.mjs`, `.githooks/`, `.gitignore`, `.gitattributes` |
| P06 | 1 | Installer | `installer/`, `tests/Bwc.E2E/Installer/`, `scripts/test-installer-e2e.js`, `docs/installer.md`, `docs/failure-modes/{installer,installer-e2e,publish-flavor-isolation}.md` |
| P07 | 1 | Docs | `README.md`, `CHANGELOG.md`, `todo.md`, `.env.example`, `docs/build-setup.md`, `docs/RELEASE.md`, `docs/failure-modes/{hub,app-services,minisign,favorites,tree-list,policy-writer,list}.md` |
| P08 | 2 | Registry engine, part 1 | `src/Bwc.Registry/RegFile/`, `RegistryValueCodec.cs`, `RegistryValueDisplay.cs`, `RegistryPath.cs`, `tests/Bwc.Registry.Tests/`, `docs/failure-modes/{reg-files,editing}.md` |
| P09 | 2 | SCM engine | `src/Bwc.Scm/`, `tests/Bwc.Scm.Tests/`, `tests/Bwc.E2E/Services/RealScmSandbox.cs`, `docs/failure-modes/{scm-engine,scm-native}.md` |
| P10 | 2 | Updater | `src/Bwc.Update/`, `tests/Bwc.Update.Tests/`, `docs/failure-modes/{update-elevation,update-verifier}.md` |
| P11 | 2 | GPO engine | `src/Bwc.Gpo/`, `tests/Bwc.Gpo.Tests/`, `docs/failure-modes/{gpo-store,secpol-applocker}.md` |
| P12 | 2 | Oracle capture tool | `tools/Bwc.Oracle.Capture/` |
| P13 | 3 | Policy engine | `src/Bwc.Policy/`, `tests/Bwc.Policy.Tests/`, `docs/failure-modes/{policy-state,policy-admx,template-store,policy-filter}.md` |
| P14 | 3 | Security policy engine, template group | `src/Bwc.SecurityPolicy/{AccountPolicies,SecurityOptions,AdvancedAudit,UserRights}/`, `tests/Bwc.E2E/Secpol/SecpolApplyReadbackTests.cs`, `docs/failure-modes/secpol-account-policies.md` |
| P15 | 3 | Shared dialogs | `src/Bwc.UI/Dialogs/`, `tests/Bwc.E2E/Dialogs/`, `docs/failure-modes/{classic-dialog,classic-property-sheet,messages}.md` |
| P16 | 3 | Hub | `src/Bwc.Hub/`, `tests/Bwc.E2E/Hub/` |
| P17 | 3 | Registry engine, part 2 | the rest of `src/Bwc.Registry/` (not the P08 files, not `NativeMethods.txt`), `tests/Bwc.Registry.Tests/`, `tests/Bwc.Registry.Shipping.Tests/`, `docs/failure-modes/{registry-reader,registry-store,permissions,find}.md` |
| P18 | 4 | Menu keyboard | `src/Bwc.UI/Menu/`, `tests/Bwc.E2E/Menus/`, `docs/failure-modes/menus.md` |
| P19 | 4 | Security policy engine, firewall group | `src/Bwc.SecurityPolicy/{Firewall,SoftwareRestriction,PublicKey}/` |
| P20 | 4 | Services | `src/Bwc.Services/`, `src/Bwc.Services.App/` (not `App.xaml`), `tests/Bwc.E2E/Services/` (not `RealScmSandbox.cs`), `docs/failure-modes/{services-recovery,services-logon}.md` |
| P21 | 4 | Registry Editor, part 1 | `src/Bwc.Regedit/CommandLine/`, `Controllers/{KeyCommands,ValueCommands,FindController,ImportExportCommands}.cs`, `tests/Bwc.E2E/{CommandLine,ImportExport,Editing}/` |
| P22 | 4 | Group Policy editor | `src/Bwc.Gpedit.Editor/`, `src/Bwc.Gpedit/`, `tests/Bwc.E2E/Gpedit/`, `docs/failure-modes/{gpedit-dialog,gpedit-options}.md` |
| P24 | 4 | Security policy view, rule sheets | `src/Bwc.Secpol/AppLockerRulePropertiesSheet.cs`, `SoftwareRestrictionRulePropertiesSheet.cs`, `tests/Bwc.E2E/Secpol/{SecpolAppLockerTests,SecpolSoftwareRestrictionTests,SecpolRun.AppLocker}.cs` |
| P23 | 5 | Hex, tree and list controls | `src/Bwc.UI/{Hex,Tree,List}/`, `tests/Bwc.E2E/{Hex,Tree,Theme}/`, `tests/Bwc.E2E/List/ListRenameFocusTests.cs`, `docs/failure-modes/hex-editor.md` |
| P25 | 5 | Security policy view, firewall | `src/Bwc.Secpol/FirewallRuleWizard.cs`, `FirewallRulePropertiesSheet.cs`, `ConnectionSecurityRulePropertiesDialog.cs`, `SecpolRootView.Firewall.cs`, `tests/Bwc.E2E/Secpol/SecpolFirewall*.cs`, `docs/failure-modes/secpol-firewall.md` |
| P27 | 5 | Registry Editor, part 2 | `src/Bwc.Regedit/` except the P21 files, `src/Bwc.Regedit.App/` (not `App.xaml`), `tests/Bwc.E2E/{Navigation,Favorites}/`, `tests/Bwc.E2E/List/ListKeyIdentityTests.cs` |
| P26 | 5 | E2E harness | `tests/Bwc.E2E/Harness/`, `tests/Bwc.E2E/SmokeTests.cs`, `tests/Bwc.E2E/Hub/InstallEvidence.cs`, `docs/failure-modes/e2e-harness.md` |
| P28 | 6 | Shell and console frame | `src/Bwc.UI/{Shell,Console}/`, `tests/Bwc.E2E/{AppServices,Console}/`, `docs/failure-modes/{app-services,console-frame,console-list,console-extended}.md` |
| P29 | 6 | Security policy view, option sheets and fixture | the rest of `src/Bwc.Secpol/`, `src/Bwc.Secpol.App/` (not `App.xaml`), the rest of `tests/Bwc.E2E/Secpol/` |
| P30 | 6 | E2E suites | `tests/Bwc.E2E/{ValueDisplay,Icons,Shell,Print}/`, `tests/Bwc.E2E/CommandLine/CommandLineTests.cs` |

## 0.5.0 additions (Task Scheduler)

The rules above still apply. The contract is `docs/contracts/task-scheduler-engine.md`, and the failure lists are
`docs/failure-modes/taskschd-*.md` and `docs/failure-modes/oracle-taskschd.md`.

| Lane | Owns | Work |
| --- | --- | --- |
| Task Scheduler oracle | `tools/Bwc.Oracle.Capture/Taskschd/`, `docs/parity/oracle/taskschd/`, `docs/parity/taskschd-inventory.md` | Resources, the interface probe and the capture of the classic console |
| Task Scheduler engine | `src/Bwc.TaskScheduler/`, `tests/Bwc.TaskScheduler.Tests/`, `scripts/check-task-writer.js` | Reads, the task document, the history reader and the one writer, `Native/TaskWriter.cs` |
| Task Scheduler view | `src/Bwc.Taskschd/`, `src/Bwc.Taskschd.App/`, `tests/Bwc.E2E/Taskschd/` | Console, preview pages, commands, editor, wizard and the read-only connection |
| Shared dialogs | `src/Bwc.UI/Dialogs/ComputerChooserDialog.cs`, `src/Bwc.UI/Dialogs/CancellableRead.cs` | The connect window that Services and Task Scheduler share |

Tests that change tasks work on the real Task Scheduler, and only below a folder with the name of their own run.
