# Quality gate failure modes

## Service enumeration on the SSH release VM

- An unelevated SSH test process may connect to the local service manager but lack enumeration rights. Check the exact read-only access mask independently in that process. Require the product to return the same OpenSCManager error 5 before marking the three snapshot tests unavailable.
- A desktop run, a plain quick run or a full run must never inherit this exception. Scope it to the two SCM steps of a quick release gate launched from SSH.
- When Windows grants access, run every snapshot assertion. A different operation, error, disagreement with Windows, missing result or stale result must fail. The missing-service, cancellation, credential and fake contract tests remain mandatory.
- Report enumeration coverage separately for each flavor in the gate log and result. The desktop gate remains responsible for positive read coverage on releases from a restricted VM.

The quality gate is `node scripts/test-all.js`. It runs the guards and self-tests
first (`node scripts/test-all.js --help` lists every step), then the builds, the
test projects and, in a full gate, the publish and E2E steps. This page lists the
ways the gate can lie, hang, or produce artifacts that look better than the tree
they describe.

## Em dash scan false positives

- **Binary files decoded as text.** A DLL, icon, or `.pri` resource can contain
  the bytes for U+2014. The scanner skips known binary extensions and any file
  containing a NUL byte.
- **UTF-16 text.** UTF-16 encoded source has NUL bytes, so the scanner treats it
  as binary and does not report an em dash inside it. Convert the file to UTF-8
  if it must be checked.
- **Minified or generated text.** A generated bundle may contain punctuation the
  author never typed. The gate walks the working tree (`--root`), so untracked
  text is scanned too. Generated output belongs in a skipped folder: `artifacts`,
  `bin`, `obj`, `publish`, `TestResults`, or `node_modules`.
- **Self-test coverage.** `--self-test` creates a temporary tree with one clean
  line and one em dash line, runs the same scanner, and requires exit 1 plus the
  expected `path:line:column`. It never writes inside the repository.

## Changelog heading missing or duplicated

`scripts/validate-changelog-version.js` requires exactly one non-empty section
``## Changes in `v<package version>:` `` in `CHANGELOG.md`, with no sync-version
placeholder, download links for that version only, and the Beta build callout on
betas only (rules in `scripts/sync-version-helpers.js`). A missing section means
release notes were not updated. A duplicate section means a merge or a version
bump copied an old section. Dates are optional; the gate does not parse them.

## TODO markers in strings and XML docs

The comment linter only parses comments. `TODO` inside a normal string, verbatim
string, raw string, or character literal is ignored. Interpolated string holes
are skipped with the surrounding string, so a comment inside `{...}` is not
checked. XML doc comments (`///`) are parsed as comments, so a marker there does
fail. If a marker is legitimate, remove it or rephrase the comment; the linter
does not support suppression attributes.

## Git is not available

The em dash scanner prefers `git ls-files` so ignored build output is not read.
When git is missing or the directory is not a checkout, the scanner walks the
tree and applies the same skip rules. `--root` always uses the walk path, which
keeps the self-test independent of the caller's repository state.

## dotnet is missing

`scripts/test-all.js` starts `dotnet` from PATH. If the process cannot start
with `ENOENT`, it retries `C:\Program Files\dotnet\dotnet.exe`. If both fail, the
step is recorded as failed with a summary, and later steps are not attempted.
The script never installs a toolchain.

## Wrong architecture

The default RID comes from `process.arch`, never from `PROCESSOR_ARCHITECTURE`.
Under x64 emulation on an ARM64 machine, the environment variable can describe
the emulated process rather than the host. Pass `--rid` explicitly when the host
and the target differ. Cross builds are allowed; running ARM64 test binaries on
an x64 host is not.

## Test project is missing

Each `dotnet test` step checks that its project file exists before spawning. A
renamed or deleted project fails the step with `test project not found` instead
of producing a confusing MSBuild error.

## E2E flakiness

The E2E and publish steps are excluded from `--quick` so local iteration and the
CI unit gate stay deterministic. Full runs keep them as real blocking steps and
exercise both flavors: the ship run proves the released binary still works, and
the e2e run proves the sandbox fail-closed path. Failures are uploaded as
artifacts; do not mark the step `continue-on-error` to hide a flake. Fix the
harness or quarantine the specific check.

## Release gate proof integrity

`scripts/lib/release-policy.js` accepts a quality-gate artifact as release proof
only when it records the exact commit and an explicit clean-tree result. For a
full gate, every required E2E result must also report a positive safe-integer
total, all checks passed, and zero failures. Missing or malformed evidence is
treated as an E2E step that did not run.

| ID | Case | Risk | Required result |
|----|------|------|-----------------|
| G1 | `git.dirty` is missing, null, or not `false` | The artifact cannot prove that the gate ran on a clean checkout of HEAD | Refuse with `gate-dirty-tree`; require `git.dirty: false`. |
| G2 | A full-gate E2E result has a missing, malformed, null, zero, negative, or unsafe `total`, `passed` differs from `total`, or `failed` is not zero | Empty or incomplete E2E evidence can be recorded as passing | Refuse with `gate-e2e-not-run`; require a positive safe-integer total, `passed === total`, and `failed === 0` for each required result. |
| G3 | The checkout is dirty, unavailable, or changes commit between the start and end of `test-all.js` | Passing steps may describe different or uncommitted source than the artifact's single starting commit | Record both source identities and use `sameCleanSourceState` for release proof. A dirty developer quick run may finish its steps, but cannot certify release proof. |
| G4 | `test-scm` or `test-scm-e2e` is missing from the quick gate | Ship and E2E SCM flavors can regress without the ordinary gate running the SCM test project | Run both `tests/Bwc.Scm.Tests` flavors as ordinary steps; a clean quick plan has 36 steps. |
| G5 | Every selected E2E test is skipped or inconclusive while `dotnet test` exits 0, or Microsoft.Testing.Platform exits 8 with no run result because the filter selected zero tests | Passing setup checks can make an E2E artifact look successful even though no selected test ran; stale aliases can be mistaken for this invocation | Read `test.<class>.<method>.outcome` entries only from the identity-validated run result: a failed outcome or ordinary nonzero process remains failure; require at least one passed outcome for exit 0; all-skipped, all-inconclusive, or zero-outcome runs exit 3 as NOT RUN. MTP exit 8 is NOT RUN only when this run has no result file; an unexpected run file is refused, and prior aliases are never used. A real pass mixed with skips passes. |

The harness only touches what it started. The test host gets a filtered environment (`BWC_E2E_*`, `BWC_DATA_ROOT`,
`NODE_OPTIONS` from the parent shell are dropped), it only kills or adopts a Registry Editor from the publish folder
under test that started after the run began, and the e2e flavor is read from the app binaries. See
`e2e-harness.md` sections 29 to 36. `scripts/check-registry-writer.js` also scans `tools/` and `scripts/`, so a
PowerShell or Node helper cannot write the registry unseen (section 37).

## Artifact overwrite

Every run rewrites `artifacts/gate/result.json`, and the full gate also rewrites
`artifacts/e2e/result-<rid>-<flavor>.json` and the publish folder. Two concurrent runs can
overwrite each other. CI uses a per-ref concurrency group with cancel-in-progress.
Local runs should be serialized by the operator.

## CI npm without a lockfile

The repository has no `package-lock.json`, so CI uses
`npm install --no-audit --no-fund`. `npm ci` would fail immediately. The
`prepare` script installs the git hooks; on CI that only sets configuration and
does not affect the build.

## CI branch triggers

The workflow runs on `main`, `next-*`, and `experimental`. `experimental` is the beta release branch (`RELEASE_BRANCHES.beta` in `scripts/lib/release-policy.js`), so a beta push must be gated too.

| ID | Case | Risk | Required result |
|----|------|------|-----------------|
| T1 | `experimental` is missing from the push or pull_request branch list | A beta release branch is not gated | Keep `experimental` in both lists. |
| T2 | `cancel-in-progress` is true for `main` | A newer push cancels a release gate run on main | `cancel-in-progress` is `github.ref != 'refs/heads/main'`. |

## CI GUI E2E on a hosted runner

A `windows-latest` runner has a 1024x768 Server desktop where screen captures come back black and
the clipboard and window placement differ from a real desktop. The first CI run that reached the GUI
suite (0.1.1) failed 14 pixel, theme, placement, and clipboard checks there that pass on a real desktop,
and then hung until the 60 minute job limit.

| ID | Case | Risk | Required result |
|----|------|------|-----------------|
| H1 | A test leaves an app running that inherited the dotnet output pipes | `test-e2e.js` waits on 'close' forever | It settles on 'exit' and cuts the pipes after a 10 s drain. |
| H2 | GUI E2E fails on the hosted desktop | CI is always red and hides a real quick-gate failure | The quick gate blocks. The GUI and installer E2E steps run with `continue-on-error` and their own `timeout-minutes`, and upload their result. The local `node scripts/test-all.js --rid all` on a real desktop is the release gate. |
| H3 | The hosted runner shell is elevated | The installer E2E refuses to start (the Hub must run asInvoker) | Expected on CI; the step reports it and does not block. Run it locally with `node scripts/test-installer-e2e.js`. |

## Elevated runner environment (`scripts/elevated-runner/run-elevated.ps1`)

The scheduled task runs elevated and inherits the environment of the task definition. The runner has
no parameters, so nothing it runs may take a path or a setting from that environment.

| ID | Case | Risk | Required result |
|----|------|------|-----------------|
| E1 | `NODE_OPTIONS` or `NODE_PATH` is set for the task | Node loads code from outside the repository in an elevated run | Both are removed before any node process starts. |
| E2 | `BWC_PUBLISH_DIR` is set for the task | The E2E publish folder is redirected to another folder | Removed. The runner never sets it, so `scripts/test-e2e.js` uses `publish/<rid>-e2e`. |
| E3 | Any other `BWC_*` variable is set for the task | A variable changes the elevated test run | All `BWC_*` variables are removed before node starts. |
| E4 | The installed copy in `%ProgramData%` predates this change | The fix is not in effect | Run `scripts/elevated-runner/install.ps1` again. The copy is not updated automatically. |
| E5 | The task disables itself at the end before `last-run.txt` has the final record. `run.js` sees the state leave Running while the fresh record still says `running`, concludes "the task stopped without writing a final result", and reports NOT RUN for a run that passed (run 20261124-070514-917cdec9: `status=pass` in `last-run.txt`, NOT RUN in the console) | A passing elevated run is reported as not run, and the artifact is ignored | `run.js` waits a 60 s grace from the first poll that sees the task stopped, re-reads `last-run.txt` at the end of the grace, and reports the final record. A record that still says `running` after the grace is NOT RUN. |
| E6 | A test that saves the real policy runs from a developer shell, or the administrator opt-in is missing | The real Local Group Policy files are written without an explicit administrator decision | `tests/Bwc.E2E/Gpedit/Interop` checks `%ProgramData%\BwcElevatedRunner\real-save.marker` after elevation and reports Inconclusive with the `install.ps1 -Marker` command. `install.ps1` writes the empty file with the same protected runner ACL, an install without `-Marker` removes it, and `uninstall.ps1` removes it. |
| E7 | `Disable-RunnerTask` fails, or startup state/log writing fails before the disable routine is available | A one-shot elevated task stays enabled, and a successful test could be reported as `pass` | Make disable/finalization available before startup writes, attempt disable after startup errors when possible, mark disable failure as `fail`, and let `run.js` accept `status=pass` only with `taskDisabled=yes`. |

## Workflow permissions

The workflow declares `contents: read` and uses no secrets, signing keys, or
publish credentials. Adding a release or signing step requires a separate
workflow with reviewed permissions; do not widen this gate.

## Parallel runs and shared obj/bin folders

Both architecture builds use the same projects, so two gate runs can collide on
`obj/` and `bin/` locks. The script runs steps sequentially and never spawns
commands concurrently. If MSBuild reports MSB3021 or MSB3027, wait for the other
run to finish rather than deleting its output.

## Path separators

Reports use `path.join` for filesystem access and forward slashes for artifact
paths. A Windows path printed into JSON stays readable in CI logs and in the
artifact viewer. Do not compare raw paths across platforms.

## Live updater client rehearsal (`scripts/updater-client-live.js`)

`npm run release:rehearse:client` runs the built ship `publish/<rid>/BwcUpdate.exe` with `--check`
and then `--download` against the live stable feed. It writes
`artifacts/release/client-live/result.json`. Written before the code, per AGENTS.md.

`release:win:continue` leaves this step out for `FIRST_V2_FEED_VERSION` (0.1.2) only. It is the first release that
publishes `bwc-stable-v2.json`, so before it ships the live feed returns 404 (C4) and there is nothing to check. Run
`npm run release:rehearse:client` by hand once that release is published. Every later version runs the step as usual.

| ID | Case | Risk | Required result |
|----|------|------|-----------------|
| C1 | `publish/<rid>/BwcUpdate.exe` missing | A rehearsal passes on a tree that was never built | Refuse `binary-missing` before any network call. Exit 3. |
| C2 | `--rid` not win-x64 or win-arm64, or the host arch is neither | Wrong binary is tested | Usage error naming the valid RIDs. Exit 2. |
| C3 | `--url-base` not https, and not loopback http | Feed traffic goes over plain HTTP | Refuse `base-url-refused`. Exit 2. |
| C4 | Expected version not given and the manifest cannot be fetched or parsed | A stale or missing feed is accepted | Refuse `expect-unavailable`. Exit 4. |
| C5 | `--expect-version` is not SemVer or is a prerelease | The stable feed is compared with the wrong version | Usage error `version-invalid`. Exit 2. |
| C6 | Client exits nonzero (network, signature, policy, or a crash) | A refused update looks like success | Refuse `client-failed` with the exit code and a stderr tail. Exit 1. |
| C7 | Client exits 0 but prints no final JSON line with a boolean `ok` | Progress lines are mistaken for a verdict | Refuse `output-unparsed`. Exit 1. |
| C8 | Final JSON has `ok:false` | Client refusal hidden by exit 0 | Refuse `client-refused` and name `failure`. Exit 1. |
| C9 | Final JSON `version` differs from the expected version | Stale CDN copy or a wrong release served | Refuse `version-mismatch`. Exit 1. |
| C10 | `--download` final JSON lacks `stagingFolder`, or the folder is absent | Download claimed but nothing was staged | Refuse `staging-missing`. Exit 1. |
| C11 | `stagingFolder` is not directly under `%TEMP%\BWC-Update` with a GUID name | The script deletes an arbitrary folder | Refuse `staging-path-refused`. Never delete. Exit 1. |
| C12 | The staging folder already existed before the run | The script deletes a folder it did not create | Keep it, and record `staging-preexisting` in the result. |
| C13 | Child hangs | The release VM stalls forever | Kill only the child this script started after 5 min. Refuse `timeout`. Exit 4. |
| C14 | Staging folder cannot be removed (file lock, permissions) | Leftover update payloads accumulate silently | Refuse `cleanup-failed`. Exit 1. |
| C15 | `result.json` cannot be written | The run passes with no artifact | Report `artifact-write-failed`. Exit 4. |
| C16 | Progress line (`progress` key) is the only JSON with `ok` absent | Progress mistaken for the final line | Only the last line with a boolean `ok` counts. Covered by C7. |
| C17 | `--rid` omitted on x64 Node under ARM64 Windows emulation | Node reports x64 and the x64 exe is tested | Document: pass `--rid` explicitly on a mixed host. |
| C18 | Exe cannot start (wrong architecture, missing runtime) | Spawn error reads as a feed problem | Refuse `client-failed` with the spawn error text. Exit 4. |
| C19 | `--download` exits nonzero or prints no verdict after it created a staging folder | A failed download leaves update payloads in the BWC-Update folder under TEMP | Remove the folder this run created, with the C11 and C12 guards. Record `staging.cleanup` in the result. Exit as the failure says. |
| C20 | Client exits nonzero and also prints a final JSON verdict on stdout (for one, `RunningElevated` from an elevated shell) | The refusal shows only an empty stderr tail, so the reason is lost | Refuse `client-failed` with the exit code, the verdict's `failure` and `detail`, and the stderr tail. Exit 1. |
| C21 | The release shell is elevated (the build VM is reached over SSH, which gives an administrator the full token) | The client refuses `RunningElevated`, so the rehearsal cannot run where releases are built | Every client run goes through `scripts/run-restricted.ps1`: a restricted copy of the caller's token (`LUA_TOKEN`, `DISABLE_MAX_PRIVILEGE`, Administrators deny-only) at medium integrity, started with `CreateProcessAsUser`. No desktop shell, password, or scheduled task is used, and the shipped client gets no bypass. The result records `launch: restricted-token`. |
| C22 | The restricted token cannot be made, or the child cannot be started | The rehearsal falls back to an elevated client and the check means nothing | Refuse `deelevate-failed` with the step and the Win32 error. Exit 4. Never start the client any other way. |
| C23 | The started child is still elevated or at high integrity (the token call silently kept a right) | The client runs elevated after all | The child starts suspended. Its token is read before it runs: `TokenElevation` must be 0 and the integrity below high. Otherwise it is terminated before it runs a single instruction, and the run is refused `deelevate-failed`. |
| C24 | The child hangs | The wrapper waits forever, and killing the wrapper leaves the client running | The wrapper terminates the child after the timeout and reports it, and the script refuses `timeout` (C13). The script also kills the wrapper after the timeout plus a margin. |
| C25 | Client arguments carry spaces, quotes, or trailing backslashes | The client gets different arguments than the script passed | Each argument goes to the wrapper as base64 of its UTF-8 bytes, comma separated, and the wrapper rebuilds the command line with quoting for the CommandLineToArgvW rules. |
| C26 | The wrapper cannot write the child's output files or its result file | A run with no verdict looks like an unparsed output | Refuse `deelevate-failed` naming the missing result. Exit 4. |
| C27 | The restricted child cannot open the window station or desktop it starts on. Over SSH, Windows makes the session's station (`Service-0x0-<logon id>$`) from the elevated token's default DACL, which grants Administrators and SYSTEM, and the child holds Administrators as deny-only | Every client run dies at start with 0xC0000142 (STATUS_DLL_INIT_FAILED) and prints nothing | The child starts on a private window station and desktop whose DACL grants only the current user and SYSTEM, labeled medium, with `DETACHED_PROCESS` so no console host is needed. The station is created with `CWF_CREATE_ONLY`, unnamed first and then with a GUID name, so an existing station is never reused. Only an unelevated caller may fall back to its own desktop, which its medium child can already open. An elevated caller with no private station is refused `deelevate-failed` naming both Win32 errors. The result records the desktop used. An exit of 0xC0000142 is `deelevate-failed`, not a client verdict. |
| C28 | An elevated token's `TokenDefaultDacl` grants only `BUILTIN\Administrators` and `SYSTEM`, and `CreateRestrictedToken(..., LUA_TOKEN, ...)` marks `Administrators` deny-only without updating `TokenDefaultDacl` | Any grandchild started by the restricted process with default security or `CREATE_NO_WINDOW` (such as `conhost.exe`, MSBuild out-of-proc nodes, or test child processes) gets kernel objects that deny the restricted token and dies at startup with `0xC0000142` | `scripts/run-restricted.ps1` sets `TokenOwner` to the current user SID and `TokenDefaultDacl` to `D:(A;;GA;;;<userSid>)(A;;GA;;;SY)` before `CreateProcessAsUserW`, failing closed (`deelevate-failed`) if either `SetTokenInformation` call fails. |

## Policy writer guard and the policy test projects (release 0.2.0)

Three steps were added to `scripts/test-all.js`. They run in `--quick` mode too. The step logs and the
`artifacts/gate/result.json` entries follow the same format as every other step. Every case for the guard is in
`policy-writer.md`.

| Step | Command | What it guards |
|------|---------|----------------|
| `policy-writer` | `node scripts/check-policy-writer.js`, right after `registry-writer` | No file write reaches the real `%SystemRoot%\System32\GroupPolicy`, a `PolicyDefinitions` folder, or the BWC import store except through `src/Bwc.Gpo/Store/GpoFileWriter.cs` and `src/Bwc.Policy/Store/TemplateStoreWriter.cs`. `RefreshPolicy*`, the critical section calls, and `IGroupPolicyObject` appear only in `src/Bwc.Gpo/Refresh/PolicyRefresh.cs`. `gpupdate`, `secedit`, `gpedit.msc`, and `mmc` are launched only by `tools/Bwc.Oracle.Capture/Gpedit/**`. |
| `test-gpo` | `dotnet test tests/Bwc.Gpo.Tests/Bwc.Gpo.Tests.csproj -c Release -p:Platform=<host> --nologo --filter TestCategory!=Elevated` | The `Registry.pol` codec and, later, the GPO folder store, with the same filter, platform, and project check as `test-core`. |
| `test-policy` | `dotnet test tests/Bwc.Policy.Tests/Bwc.Policy.Tests.csproj -c Release -p:Platform=<host> --nologo --filter TestCategory!=Elevated` | The ADMX and ADML loader and, later, the template store. |

| ID | Case | Risk | Required result |
|----|------|------|-----------------|
| P1 | A new file in `src/Bwc.Gpo`, `Bwc.Policy`, `Bwc.Gpedit`, `Bwc.Gpedit.Editor`, or `Bwc.Gpedit.App` calls a file-write API | A second writer bypasses the write policy | `policy-writer` fails with `protected-write`. Route the write through the named writer. |
| P2 | A test or script names `GroupPolicy`, `PolicyDefinitions`, `Registry.pol`, `gpt.ini`, or `comment.cmtx` next to a write | A test run changes this machine's policy | `policy-writer` fails with `policy-path-write` unless the file is allowlisted with a reason. |
| P3 | `RefreshPolicyEx` or `gpupdate` appears outside the named files | A policy refresh runs from a test or a second code path | `policy-writer` fails with `refresh-name` or `policy-process-launch`. |
| P4 | The guard itself stops matching (a refactor breaks a pattern) | A rule passes everything | `--self-test` holds a fixture for every rule and every pass case, and fails on any miss. Run it with `node scripts/check-policy-writer.js --self-test`. |
| P5 | `tests/Bwc.Gpo.Tests` or `tests/Bwc.Policy.Tests` is renamed or deleted | The step runs nothing | Like every `dotnet test` step, it fails with `test project not found` before spawning. |
| P6 | A `.pol` file (binary `Registry.pol` fixtures) is scanned for U+2014 | A false positive from bytes that are not text | `.pol` is in the em dash scanner's binary extensions, so it is skipped like `.dll`. `.admx` and `.adml` are XML text and stay scanned. |
| P7 | The gate passes while the real GroupPolicy folder changed | A test wrote to the real folder through a path the guard cannot see | The E2E harness hashes the real folder before and after every unelevated run (`gpo.real-unchanged`, a later piece). The guard stops the code that could write; the hash proves nothing did. |

## Audit fixes AF3: gate steps, ship elevation, update E2E branch, tracked paths, CI pins

Written before the code, per AGENTS.md. Each row names what goes wrong and how the gate now detects it.

| ID | Case | Risk | Required result |
|----|------|------|-----------------|
| GATE-1 | The self-tests of `check-registry-writer.js`, `check-policy-writer.js` and `validate-no-em-dash.js`, and `check-regedit-strings.js`, run in no gate step (the last one only in `npm run validate`) | A guard stops detecting and nothing fails, because the guard's own proof never runs | The quick gate has the steps `registry-writer-selftest`, `policy-writer-selftest`, `no-em-dash-selftest`, `regedit-strings`, `tracked-paths-selftest` and `tracked-paths`. The regedit guard's self-test runs in the step `regedit-strings-selftest` (GS-7). Each runs the script that proves the guard, and a non-zero exit fails the gate. |
| GATE-2 | `scripts/test-e2e.js --flavor ship` runs from an elevated shell, because elevation was checked only for Elevated tests | The ship tools run with an administrator token against the real registry and, later, a writable real policy object | `--flavor ship` checks `elevationState()` before any build or test. An elevated process, or one whose elevation cannot be checked, prints `NOT RUN:` with the reason and exits 3. The e2e flavor stays allowed when elevated, because its apps are sandboxed. `BWC_E2E_FORCE_ELEVATED=1` can only force the refusal, never make an elevated process look unelevated. In `test-all.js` an exit of 3 is not 0, so a NOT RUN of a required step is a failed step. |
| GATE-3 | `tests/Bwc.Update.Tests` runs only in the ship flavor, so the `#else` branch of `#if !BWC_E2E` (`Non_Elevated_With_E2E_Root_Proceeds` in `ElevatedApplierTests.cs`) is in no gate run | A break in the E2E-root path of the elevated applier goes unseen | A `test-update-e2e` step runs the same project with `-p:BwcFlavor=E2E`, right after `test-update`, like `test-registry-e2e`. |
| PRIV-1 | A tracked oracle file holds an absolute path with the Windows account name of the machine that captured it, and a test comment uses the same name as an example | A private account name is published, and the capture cannot be repeated on another machine with the same output | Both captures write the repo root as `<repo>`. `scripts/check-tracked-paths.js` fails on any tracked text file that holds a drive, `:`, `Users`, and a name segment with `\`, `\\` (JSON-escaped) or `/` separators, unless the name is a placeholder (starts with `<`, `%` or `$`), `Public`, `Default`, `All Users`, or one of the explicit neutral example names `user`, `x`, `someone` and `test`. A name outside that list, including an 8.3 short name, fails. It prints each hit as `path:line` and never prints the content. Its `--self-test` plants one path in each separator style and requires a failure, and requires the allowed forms to pass. It runs in the quick gate and in `npm run validate`. |
| CI-1 | `ci.yml` pins actions by tag, installs any NSIS version, and the two `continue-on-error` E2E steps fail with nothing reporting it | A moved tag changes what runs, a new NSIS changes the installer under test, and a red E2E step looks the same as a green one | Actions are pinned by commit with the tag in a comment. NSIS is installed at 3.13.0. Both E2E steps have an `id`, and a last `if: always()` step prints a `::warning::` annotation for each one whose outcome is `failure`. `continue-on-error` stays, so the quick gate still decides the job. |

## GT1: gate hygiene (category of GUI tests, tracked oracle files)

Written before the code, per AGENTS.md. Each row names what goes wrong and how the gate now detects it.

| ID | Case | Risk | Required result |
|----|------|------|-----------------|
| GATE-4 | A GUI test that only works with E2E seams (a readout, a test hook, a private store) has no `E2EOnly` category, so the ship step of the full gate (`TestCategory!=Mutating&TestCategory!=E2EOnly&TestCategory!=Elevated`) selects it and the ship build ignores the seam | The ship step fails or waits for something that never appears, and nobody can tell a product bug from a missing seam. No full gate has run since the tests were added | Every Gpedit and Console test is `E2EOnly` and calls `E2EGuards.RequireE2EOnlyFlavor` first, except a short allowlist of tests that were run in the ship flavor and pass there. `CategoryGuardTests` (category `Harness`) reads the test assembly and fails, naming each test that breaks the rule, so a new file in those folders cannot slip through. |
| GATE-5 | A capture case still awaits a recapture (`tests/Bwc.Policy.Tests/Golden/awaiting-recapture.txt`), and the test that says so (`AwaitingRecaptureListIsEmpty`, category `ReleaseGate`) runs in the quick gate or in no gate at all | The quick gate is red for weeks over a known wait, or the gate is green while a capture is missing and a release goes out | `NORMAL_TEST_FILTER` excludes `ReleaseGate`, so the quick gate stays green. A full gate (without `--quick`) runs the step `test-policy-release-gate`, which runs only the `ReleaseGate` tests of `tests/Bwc.Policy.Tests` and fails until the list is empty. |
| GATE-6 | `test-policy-release-gate` runs before the per-RID steps, and `test-all.js` stops at the first failing step | While a capture case awaits a recapture the step fails, so a full gate never reaches the publish and GUI E2E steps and never collects the GUI evidence | The step is the last of a full gate, after the steps of every RID, and belongs to no RID (`rid` null in `steps`, the `rids` entries and their statuses untouched). It still fails the gate (exit 1, `pass: false`) when it fails. `qualityGateProof` finds it by name, never by position, and refuses a gate where it failed (`gate-failed`) or is missing (`gate-release-step-not-run`). `scripts/release-selftest.js` and `scripts/run-release-selftest.js` cover both refusals. |
| ORA-1 | A tracked JSON file under `docs/parity` does not parse (a regular expression lost its backslashes and the generator wrote single letters as `[]`) | The file is invalid for weeks, and every reader of it fails or reads a wrong value, with no step that notices | `scripts/check-oracle-json.js` parses every git-tracked `*.json` under `docs/parity` with `JSON.parse` and exits 1 on a failure, printing the file and the parser message and never the file content. Its `--self-test` proves a valid file passes and an invalid file fails. It runs in `npm run validate` and in the quick gate as the steps `oracle-json-selftest` and `oracle-json`. |
| ORA-2 | A finished capture folder below `docs/parity/oracle/gpedit/goldens` is never committed because an ignore rule matches it (`*.user` matched the folders `Pol_Class_Both.User` and `Pol_Both_WithElements.User`, since git runs with `core.ignorecase=true`) | The capture exists on disk and passes every local run, but a clean clone lacks it, so a golden comparison reads a missing case and nobody sees the gap in `git status` | `scripts/check-oracle-json.js` walks only the goldens folder and, for each folder that holds a `complete.json` on disk, requires `complete.json` and `case.json` in `git ls-files` and no ignore match (`git check-ignore --no-index`) for the folder or either file. A failing folder prints as its path alone and the step exits 1. `.gitignore` re-includes everything below the goldens folder with `!docs/parity/oracle/gpedit/goldens/**` after `*.user`. |
| ORA-3 | The capture rule goes stale: it checks a folder it should not, misses a folder it should, or walks outside the repository | A capture is accepted untracked, a scratch folder blocks the gate, or the walk reads unrelated files | The `--self-test` builds a temporary git repository with a `*.user` ignore rule and requires: a tracked complete folder passes; an untracked complete folder fails; an ignored complete folder (name ends in `.User`) fails; a folder whose `case.json` is untracked fails; a complete folder added with `git add -f` under an ignore rule fails; a folder with no `complete.json` is not required to be tracked; a complete folder outside the goldens root is not walked. After the failing folders are tracked and the rule is removed, every folder passes. The walk starts at the goldens folder and never leaves it. |
| ORA-4 | `git` is missing or the folder is not a repository when the capture rule runs | The rule reads an empty list and passes every folder | A failed `git ls-files` or `git check-ignore` (any exit other than the documented ones) throws, and the step prints the message and exits 1. A missing goldens folder is the only case with nothing to check. |
| ORA-5 | The repository has no `.gitattributes`, so with `autocrlf` git stores the golden text files (`gpt.ini`, `*.comment.cmtx`) with LF and checks them out with CRLF; a clone with `autocrlf=false` gets LF | The byte-for-byte golden comparison reads different bytes than the capture and fails on a clean clone, or passes only on the machine that made the capture | `.gitattributes` marks everything below `docs/parity/oracle/gpedit/goldens/` and `docs/parity/oracle/gpedit/fixture/` as `-text`, so git never converts those files in either direction. The files already in the index are staged again after the attribute exists. |

## ST0: E2E timing record and report

Written before the code, per AGENTS.md. Each row names what goes wrong and how the gate now detects it.

| ID | Case | Risk | Required result |
|----|------|------|-----------------|
| TIME-1 | `scripts/e2e-timing-report.js` stops ranking in the right order, stops detecting a removed check id, or starts failing on an old result file that has no `timings` | A speed change that deletes or renames a check passes as a speedup, or a comparison with an old file breaks and nobody trusts the report | `node scripts/e2e-timing-report.js --self-test` runs inline cases with no file on disk: ranking order of tests, sessions by exe and wait sites; a removed check id exits 1 and is listed; an added id passes and is listed; an old file without `timings` still compares check ids. It runs in `npm run validate` and in the quick gate as the step `e2e-timing-selftest`. |
| TIME-2 | A result file with `timings` breaks a reader of `artifacts/e2e/result-<rid>-<flavor>.json` | The gate or the elevated runner reads a wrong count or fails on a new field | The new object is added at the top level only. `scripts/test-e2e.js` (schema 2), `scripts/test-all.js` (`readE2eResult`, reads `pass` and `checks`) and `scripts/elevated-runner/run-elevated.ps1` (runs `test-e2e.js`) ignore fields they do not know. `test-e2e.js` prints the timing summary only when `timings` is an object. |

## Elevated shell de-elevation in test-all.js (SSH release VM and CI)

Written before the code, per AGENTS.md. Windows OpenSSH grants administrators an unfiltered High-integrity token, which causes `SafeDataFolder`, `Log.Initialize`, and elevation-sensitive tests in `Bwc.Core.Tests`, `Bwc.Gpo.Tests`, `Bwc.Policy.Tests`, and `Bwc.Registry.Tests` to fail or turn inconclusive. `scripts/test-all.js` reuses `scripts/run-restricted.ps1` through `scripts/lib/run-restricted.js` for non-GUI `dotnet` steps when the caller shell is elevated or has unknown elevation.

| ID | Case | Risk | Required result |
|----|------|------|-----------------|
| D1 | `test-all.js` runs from an elevated shell (Windows OpenSSH admin shell or hosted CI runner) | `Log.Initialize` refuses `%TEMP%` (`SafeDataFolder`) and breaks `test-core`; elevation-sensitive tests become inconclusive; weakening `Log.cs` would weaken ship security | `test-all.js` checks `elevationState()` on Windows; when elevated or unknown (`!known || elevated`), every `dotnet` build/test step (`deelevate: true`) runs through `scripts/run-restricted.ps1` via `scripts/lib/run-restricted.js` (Medium-integrity LUA token, `Administrators` deny-only, private Medium window station/desktop, `TokenElevation == 0` verified before resuming). `Log.cs`, `SafeDataFolder`, and `ElevationProbe` keep their guards unchanged. |
| D2 | `dotnet` passed as a bare name to `CreateProcessAsUserW` inside `run-restricted.ps1` | Fails with Win32 error 2 because `lpApplicationName` does not search `PATH` | `resolveExecutable("dotnet", [DOTNET_FALLBACK])` resolves an absolute `.exe` path first; if missing, returns `ENOENT` and the step fails. |
| D3 | `run-restricted.ps1` fails (`!started`, child still elevated or high integrity, missing result file, or exit `0xC0000142` `STATUS_DLL_INIT_FAILED`) | A fallback spawns `dotnet` elevated and hides the broken confinement | Fail closed with `deelevate-failed` and exit non-zero; never fall back to running `dotnet` elevated. |
| D4 | `e2e-ship` or `e2e-flavor` runs through `run-restricted.ps1` | Bypasses the ship elevation guard (GATE-2) or runs WinUI 3 GUI tests on a non-interactive private window station | `e2e-ship` and `e2e-flavor` must never be wrapped in `run-restricted.ps1`, so GATE-2 refuses an elevated shell and GUI tests run only on an interactive desktop. |
| D5 | `--release-gate` on `test-all.js` is used to run `test-policy-release-gate` during a VM quick gate | Running `--release-gate` without `--quick` is ambiguous, or plain `--quick` starts failing while a capture awaits recapture (GATE-5) | `--release-gate` is valid only with `--quick` (otherwise exit 2). With `--quick --release-gate`, runs all shared steps plus `test-policy-release-gate` (de-elevated when elevated) and writes `artifacts/gate/result.json` with `quick: true` and `releaseGate: true`. Plain `--quick` continues to skip `test-policy-release-gate` (GATE-5). |
| D6 | Full `test-all.js` (without `--quick`) is asked to run `win-arm64` on an `x64` host (`--rid all` or `--rid win-arm64`) | Deletes `artifacts/gate/result.json`, runs 30+ steps, then fails trying to start ARM64 binaries on x64 | Fail fast before step 1 with exit 2 and a clear message pointing to `--rid win-x64` or `--quick` (with optional `--release-gate`). |
| D7 | Restricted child hangs past `STEP_TIMEOUT_MS` | Child outlives the node wrapper and holds locks or orphaned processes | `run-restricted.ps1` terminates the child and reports `timedOut: true`; `runRestrictedSync` returns `timeout` (mapped to `ETIMEDOUT`), with `spawnSync` timeout `timeoutMs + 30_000` as outer backstop. |
| D8 | `dotnet build` or `dotnet test` inside `run-restricted.ps1` spawns MSBuild worker nodes (`NodeLauncher.StartProcessWindows` with `CREATE_NO_WINDOW`) or test child processes (`cmd.exe`, `node.exe`) while `restricted` still carries the elevated caller's `BA+SY`-only `TokenDefaultDacl` | Every worker node or grandchild dies at startup with `0xC0000142` (`Process with an Id of ... is not running`, MSB1025) | `scripts/run-restricted.ps1` sets `TokenOwner` to the current user SID and `TokenDefaultDacl` to `D:(A;;GA;;;<userSid>)(A;;GA;;;SY)` before `CreateProcessAsUserW` (C28), so grandchild processes, pipes, and console objects grant access to the restricted token. |

## Gate script hardening (release 0.4.1, P04)

Written before the code, per AGENTS.md. Each row names what goes wrong and how the gate now detects it.

| ID | Case | Risk | Required result |
|----|------|------|-----------------|
| GS-1 | An E2E test is skipped, either `Assert.Inconclusive` (a `test.<class>.<method>.outcome` note) or `NotExecuted` (no outcome in the run result, for example an `[Ignore]` test), and its fully qualified name is not in `tests/Bwc.E2E/expected-skips.<flavor>.txt` | Every unjudged capture and every skipped test is a silent pass, and one passing test is enough to pass a run | `test-e2e.js` exits 1 and prints `FAIL`. It prints every skipped test name marked `expected` or `unexpected`. The list file has one fully qualified name per line, `#` starts a comment, and a missing file is an empty list. A parameterized test matches by its method name. A listed name that was not skipped is printed as a note only. The rule applies to filtered and full runs. A skip that `dotnet test` counts (`skipped: N` in its summary) but the run result does not name also fails, as an unnamed skip. |
| GS-2 | A `TestCategory=Elevated` run where some selected `SecpolLiveSave*` test is Inconclusive or otherwise not Passed, while the rest pass | The elevated run reports PASS with the live save never proven | Exit 3 (NOT RUN) unless a test failed or a skip is unexpected (exit 1). PASS requires every selected `SecpolLiveSave*` test to have the outcome Passed. |
| GS-3 | A shell leaves `BWC_PUBLISH_DIR`, `BWC_RID`, `BWC_FLAVOR`, `BWC_RUN_ID`, `BWC_RUN_SCOPE` or `BWC_DATA_ROOT` set, and `test-all.js` passes its environment to each step | The ship step reads the E2E publish folder, or a step writes into another run's data | Each step's environment drops these six names, in any letter case. A step that sets one on purpose still can. `node scripts/test-all.js --self-test` proves that the names are dropped, that other variables and the step's own value are kept. |
| GS-4 | `test-e2e.js` is given a publish folder whose BwcFlavor metadata is not the requested flavor (for example a ship folder through `BWC_PUBLISH_DIR` with `--flavor e2e`), or a folder that fails the flavor check | The E2E run drives the ship build, or the ship run drives the E2E build, and a test may write the real registry | Before the classic resource oracle and before `dotnet test`, `test-e2e.js` runs `checkPublishFlavor` on the publish folder. A problem exits 1 with the first problem printed, and no test host starts. |
| GS-5 | A `test-all.js` step runs past `STEP_TIMEOUT_MS` and only its direct child is killed | Grandchildren such as the test host or MSBuild nodes keep running, holding the publish folder and the output pipes | Steps run as asynchronous children. On timeout, on Windows, the script runs `taskkill /PID <pid> /T /F` for the child it started, then `kill()` when taskkill did not succeed. The step fails with `timed out`. |
| GS-6 | A `run-restricted.ps1` run passes its timeout and the restricted child has children | The restricted grandchildren keep running at medium integrity after the gate reports the timeout | On timeout the script runs `taskkill /T /F` on the child's process id before it terminates the child. The script runs under Windows PowerShell 5.1, which has no `Process.Kill(true)`. The result still reports `timedOut: true`. |
| GS-7 | `check-regedit-strings-selftest.js` runs in no gate step | The regedit string guard can stop detecting and nothing fails | The gate has the step `regedit-strings-selftest` after `regedit-strings`. It runs in a temporary repository, with no desktop, no classic tool, and no write outside `artifacts/oracle/`. A non-zero exit fails the gate. |
| GS-8 | `oracle-selftest.js` runs in no gate step | The oracle command selection can change without any step noticing | The gate has the step `oracle-selftest`. It runs with a stub spawn in a temporary folder, with no desktop, no classic tool, and no write outside `artifacts/oracle/`. A non-zero exit fails the gate. |
| GS-9 | A `dotnet test` step passes while it skipped tests, and the gate summary does not show how many | Skipped tests pile up unnoticed across releases | Every `dotnet test` step prints `skipped: N` in the gate summary and stores `skipped` in its entry of `artifacts/gate/result.json`. N is `null` when dotnet printed no count. |
| GS-10 | `run-app.js` cannot start the executable (for example `EACCES` or a file that is not a program) | The script prints the path as if the app started, and exits 0 | The spawn error is printed as `run-app: could not start <path>: <reason>`, and the script exits 1. The path is printed and the script exits 0 only after the child reports `spawn`. |
| GS-11 | `TestCategory=Installer` tests run inside a normal E2E run, because `E2E_FILTER` does not exclude them | The installer tests run without the built installers and the Hub asInvoker check, and a failure reads as an E2E failure | `E2E_FILTER` excludes `TestCategory=Installer`. `scripts/test-installer-e2e.js` keeps its own `TestCategory=Installer` filter and does not reuse `E2E_FILTER`. |

## Guard and hook hardening (release 0.4.1, P05)

Each row names what goes wrong and how the gate now detects it.

| ID | Case | Risk | Required result |
|----|------|------|-----------------|
| H1 | A registry or service write through `using static`, a `global::` or alias-qualified name, a PowerShell `&` launch of `reg` or `regedit`, a reg verb inside a command string literal of a script that starts a process, a `.psm1`, `.cmd` or `.bat` file, `ServiceController.GetServices()[0].Stop()` with no variable, `using static ManagedInstallerClass` with a bare `InstallHelper` call, or `Invoke-CimMethod -MethodName` with a service write method | The guards report these forms as clean, so a registry or service write in that form passes the gate | `check-registry-writer.js` reports `managed-write`, `reg-write-command` or `ps-registry-write`, and `check-scm-writer.js` reports `managed-write` or `process-write`. Each form has a fixture in its `--self-test`. The one new allowlist entry is `tests/Bwc.Core.Tests/LogTests.cs`, reflection on `Log` state, which reaches no registry API. |
| H2 | `.githooks/prepare-commit-msg` and `commit-msg` both run the co-author stripper, and a human `Co-authored-by` line marked `<!email>` is present | `prepare-commit-msg` removes the `!` first, so `commit-msg` drops the human co-author on the first commit | The stripper runs from `commit-msg` only, and `prepare-commit-msg` is deleted. A `<!email>` human trailer is kept as a normal trailer, and agent trailers are removed. |
| H3 | A write in `src/Bwc.SecurityPolicy/` or `src/Bwc.Secpol.App/`, or in a file that names `GptTmpl.inf` or `audit.csv`; a `.githooks/pre-commit` added line that starts with `++`; a tracked file that is missing or is UTF-16; an existing `core.hooksPath` | The writer guard does not cover the Security Policy projects or those names; the em dash check skips `++` lines; the tracked-path scan skips UTF-16 and fails on a missing file with an OS error; `install-git-hooks.js` overwrites `core.hooksPath` | `check-policy-writer.js` protects both projects and names both files. The SRP and Public Key providers keep only their exact `GpoStore` save. `pre-commit` skips only real diff headers. `check-tracked-paths.js` scans UTF-16 text and names a missing file. `install-git-hooks.js` leaves another `core.hooksPath` unchanged, prints it, and exits 0. |
| H4 | `.env.*`, `*.pem`, `*.p12`, `*.snk` and `*.cer` files are not ignored; oracle exports, `.githooks` and `*.sh` files have no fixed line ending | Secret-like files can be committed; oracle exports can be converted in line endings | `.gitignore` ignores the five patterns, with `!.env.example` kept visible. `.gitattributes` marks `docs/parity/oracle/exports/**` as `-text` and `.githooks/*` and `*.sh` as `text eol=lf`. Open item: the `-text` rule makes `bwc-oracle-regedit4.reg` show as modified until its owner renormalizes it. |

## Stable GUI E2E proof (release 0.4.1, P06)

Written before the code, per AGENTS.md. A stable release that gates on a quick run (`--quick --release-gate`, used on the
x64 release VM, which skips GUI E2E) must also present `artifacts/gate/e2e-proof.json`. The file is the result of a full
run that passed. The session check is `e2eProof` in `scripts/lib/release-policy.js`, and it is listed as Q17 to Q22 in
`release.md`.

| ID | Case | Risk | Required result |
|----|------|------|-----------------|
| E2EP-1 | A full `test-all.js` run starts while `artifacts/gate/e2e-proof.json` from an earlier run is still on disk | A run that stops early, or fails, leaves a passing proof that a later stable session accepts | A full run removes `artifacts/gate/e2e-proof.json` with `result.json` before its first step, so a proof exists only after a full run passes. |
| E2EP-2 | A quick run (`--quick`, with or without `--release-gate`) writes, rewrites or deletes `artifacts/gate/e2e-proof.json` | The quick gate, which skips GUI E2E, replaces or removes the proof a stable release needs | A quick run never touches the proof file. Only `result.json` and the logs are removed and rewritten. `writesE2eProof` returns false for a quick run, and `test-all.js --self-test` checks it. |
| E2EP-3 | A full run passes but writes no proof, or a full run that fails writes one | A stable release has no proof after a good run, or a failing run passes as proof | `writeArtifact` writes the proof with the same content as `result.json` only when `quick` is false and `pass` is true. `test-all.js --self-test` covers a quick pass, a full failure and a full pass. |
| E2EP-4 | The proof is copied to the release machine for another commit than HEAD, or from an edited tree | A proof for other code stands for the release | `e2eProof` refuses `gate-commit-mismatch` and `gate-dirty-tree` (Q18), the same checks the gate proof uses. |

