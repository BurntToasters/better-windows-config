# Services oracle observation modes

The standalone `services` command is read-only with respect to SCM and MMC. It has no C5 writer
reference, fixture lifecycle command, elevation flow, process launcher, or privileged manifest
reader. It may inspect one already-open local Services console and write a redacted observation
artifact below `artifacts/oracle/services/`. It never starts, stops, configures, deletes, selects in,
opens, or closes a service or MMC window.

The original C5 elevated contract fixture remains in the E2E test project. The standalone oracle
does not link that fixture or treat its artifacts as authority. `services status` explicitly says
that protected C5 recovery state was not inspected.

The E2E runner builds the fixed SCM test service from the trusted test checkout and publishes it
under its fixed RID-specific artifact path. C5 separately copies that fixed binary into protected
runtime staging, checks the staged file's protection and hash, then verifies it before service
registration. Trust in the build checkout does not replace protection of the staged executable.
The standalone oracle performs none of those build, staging, registration, or recovery steps.

| ID | Failure | Risk | Required result |
|---|---|---|---|
| S1 | A standalone command reaches an SCM create/start/stop/configure/delete or restore API | An observation tool could mutate services or adopt a real service | Keep SCM writer references and lifecycle operations out of the standalone oracle. `capture`, `status`, and `selftest` perform no service control. |
| S2 | A command accepts a service id, executable, arguments, account, credentials, remote name, or manifest path | Caller input could redirect service access or expose secrets | The CLI accepts only the fixed group codes L/E/P/M/A/C. No target or behavior is accepted. |
| S3 | No Services window exists, several candidates exist, or window enumeration is ambiguous | An observation could be attached to the wrong MMC console | Require exactly one visible top-level Services window for live reads. Otherwise refuse L or write requested groups as unmeasured without guessing. |
| S4 | A candidate is not the system `mmc.exe`, its PID changes, or a control belongs to another process | A lookalike window or reused handle could supply false evidence | Verify the canonical Windows image and owner PID for each window/control before reading it. Never launch or terminate a process. |
| S5 | UI Automation or Win32 cannot read the Services list, headers, or required columns | A partial list could be reported as a complete measurement | Refuse the L observation when required list/header data is missing or times out. Keep only bounded diagnostics; do not retry through UI actions. |
| S6 | A Properties sheet cannot be uniquely tied to the observed MMC process | A sheet from another process or service could be presented as fixture evidence | Read only one visible Properties sheet owned by the verified Services window. Record generic page controls with `fixtureBinding: none`; keep E/P effects unmeasured. |
| S7 | A captured control contains an input value, service identity, executable path, or command | The artifact could expose private data or untrusted service configuration | Withhold UIA value fields, Properties window titles, and connect-dialog text. Do not persist command lines or infer a fixture identity from display text. |
| S8 | E enablement observations are taken from an ordinary service without a verified fixture | Generic button states could be mistaken for behavior across controlled service states | Always label E/EnablementByState unmeasured in this standalone oracle. A generic Properties tree does not establish fixture effects. |
| S9 | The Properties sheet does not expose four page tabs or a selected active page | A partial tab set could be reported as a complete page measurement | Record the visible tab count, fixed allowlisted page labels, and selected known page. State explicitly when the exact four-page set is incomplete; never select a tab. |
| S10 | A start failure, timeout, dependent removal, or access-denied condition is triggered to populate M | The oracle could change service state, block, or alter rights | M stays unmeasured. It may record controls from an already-open owned MMC window only; it never invokes a service action or changes ACLs. |
| S11 | Apply/OK is pressed to populate A | A read-only capture could commit a service change | A stays unmeasured. Existing dialog controls may be observed, but the tool never presses buttons or applies configuration. |
| S12 | A connect dialog is used to reach another computer | The oracle could disclose credentials or contact a remote system | C stays unmeasured. No target, credential, or network request is accepted; input values, text, and window title are withheld. |
| S13 | The operator skips a prompt, input is redirected, or UI Automation times out | An incomplete observation could be presented as a result or hang indefinitely | Use a two-minute manual-input deadline and bounded UI Automation reads. Record the case as unmeasured and leave MMC unchanged. |
| S14 | `capture --list`, `status`, or `selftest` is described as a live capture | A plan or sandbox run could be mistaken for measured Windows behavior | `capture --list` prints the catalog, `status` reports observer capabilities, and `selftest` exercises sandbox data only. None inspects or changes live SCM/MMC state. |
| S15 | An artifact already exists or a path is redirected outside the repository artifact root | A capture could overwrite user data | Generate the output name internally and atomically create a new artifact below `artifacts/oracle/services/`. Never accept an output path from the CLI. |
| S16 | The user expects `services status` or `restore` to inspect or recover C5 state | A read-only oracle could be mistaken for an elevated recovery tool | `status` checks only whether the fixed legacy manifest path exists. `restore` reports manual recovery is required and never reads the manifest or changes SCM/MMC state. |
| S17 | Process identity inspection is mistaken for process control | The oracle could be assumed to start or close MMC | The observer uses process metadata and window ownership only. It has no `Process.Start`, termination, selection, or close operation. |
| S18 | A UI artifact is mistaken for a measured service effect | Ordinary Properties sheets can resemble fixture evidence | Report UI-only page/control observations separately from E/P/M/A/C effects. Effects remain unmeasured without a verified fixture. |
| S19 | The sandbox command selftest falls through to live window enumeration | Running `selftest` could inspect a real console or block on user input | Route the synthetic selftest through the production parser with an internal sandbox mode that skips all UI/SCM access and writes only below the fixed selftest directory. |
| S20 | The parser accepts extra or unknown arguments | A hidden output path, service id, or remote target could be smuggled into the command | Accept only `capture --list` or exactly `capture --groups <known-codes>`. Reject all extra arguments before observation. |
| S21 | The sandbox artifact omits one of the E/P/M/A/C unmeasured statuses | A missing case could be mistaken for a pass or unsupported behavior | The command selftest must parse the artifact from the production path and assert every requested group case is present, unmeasured, and has no live action. |
| S22 | A generic page layout is attributed to a service fixture | UI appearance alone cannot prove fixture identity or state | Persist fixed page/control labels and flat structure only as observations of an ordinary sheet, with no service name/title and `fixtureBinding: none`. |
| S23 | A visible window belongs to the same MMC PID but its owner chain reaches a different console or never reaches the chosen main HWND | A second console in the same process could be attributed to the observed console | Require the verified owner chain to reach the exact chosen main HWND, verify every owner has the same PID, and reject multiple matching windows. Synthetic owner-chain cases cover direct, nested, unrelated, foreign-process, cyclic, and ambiguous windows. |
| S24 | Unbound UIA observation reads or persists dynamic control names, values, paths, accounts, list/tree items, or remote targets | A manual observation could expose secrets or service identity | The unbound page/dialog reader must not query `ValuePattern`. Persist structural fields and a fixed allowlist of classic page/control labels only; omit dynamic names and all values. Synthetic metadata checks prove filtering. |
| S25 | Four arbitrary tabs are counted as the four classic Services pages | A coincidental page set could be called complete | Set `allFourVisiblePageNamesObserved` only when the visible names are exactly `General`, `Log On`, `Recovery`, and `Dependencies`, without duplicates. A sandbox case supplies four unrelated labels and must fail the check. |
| S26 | A Properties observation entry failed or was ambiguous but its presence is reported as a successful observation | A failed read could be mistaken for measured page controls | Summarize successful and unavailable entries separately. A no-live selftest covers success-only, unavailable-only, and mixed result arrays. |
| S27 | L serializes a whole MMC or list UIA tree, including service rows or input values | A list observation could disclose dynamic service data without contributing to the fixed case | Keep L output to fixed window structure, five fixed column headers, and row/header counts. Do not serialize a general UIA tree or list items. |
| S28 | Any Services observation calls the general UIA tree helper or `ValuePattern` | A page or dialog capture could query dynamic values before redaction | Use only bounded fixed-control metadata and allowlisted labels for manual pages/dialogs; no Services group may call `ProbeUia.Tree` or query `ValuePattern`. The command-level sandbox L case checks the artifact shape without MMC access. |
| S29 | Compatibility status/restore parses an old manifest or treats it as authority | Untrusted backup content could be used for service, process, or MMC writes | Restrict compatibility commands to `File.Exists` on the fixed legacy manifest path. Status reports presence only; restore refuses to act and directs manual review. A sandbox command case retains malformed content unchanged. |
| S30 | A classic Properties sheet is owned by the hidden `MMCDataWindow`, whose owner chain does not reach the visible main frame | A real local Properties sheet can be missed, or a same-process dialog from another console can be misattributed | Keep the existing direct-main owner-chain route. For the manual Properties page observer only, allow the verified fallback when the original main frame and exactly one hidden unowned `MMCDataWindow` are uniquely identified in the same verified PID, exactly one visible bounded `#32770` is directly owned by that data window, and its tabs are exactly the four known classic pages. Reject competing visible sheets and recheck the live main, data, and sheet HWND/PID/class/visibility/owner before and after the read. Record the data-window association separately; omit `ownerChainVerified` for it. |

## Executable acceptance

`services selftest` exercises the sandbox session backend and also runs the real command parser in
an internal observation-only test mode. That path produces an artifact under the fixed selftest
directory and checks all E/P/M/A/C effects are explicitly unmeasured. It does not enumerate MMC
windows, query SCM, start a process, or write outside the selftest artifact tree. Its synthetic UI
cases also exercise exact owner-chain selection, ambiguity refusal, safe-label filtering, exact
four-page recognition, and success/unavailable status summaries without calling UI Automation.
They also exercise the narrowly scoped hidden-`MMCDataWindow` association, its unique main/data/sheet
requirements, exact classic tabs, and rejection of competing sheets; that association is kept distinct
from a verified owner chain to the main frame.
The same production parser is exercised with synthetic L metadata and asserts that no generic tree,
value, window title, or list-row data reaches the artifact.

The L observation measures one already-open Services list: five fixed UIA column headers plus
bounded Win32 row/header counts and fixed window structure. If a user opens a Properties sheet, the observer may record fixed allowlisted tab
and control labels plus flat structural metadata for visible controls. It reports the visible tab
count and claims the four classic pages only when the complete tab set is exactly General, Log On,
Recovery, and Dependencies. Unbound page/dialog observations never query `ValuePattern`; dynamic UIA
names, values, ids, and window titles are omitted. Other pages remain unmeasured because the
observer never selects tabs.

E/P/M/A/C effects remain unmeasured without a fixture binding. For M/A/C, already-open MMC windows
may be recorded as unassigned UI observations; the tool never triggers a message, applies a change,
or connects to another computer. `capture --list`, `status`, and `selftest` perform no live SCM or
MMC observation.
