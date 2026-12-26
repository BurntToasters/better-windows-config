# Build script failure modes

Scope: `scripts/dotnet-build.js`, `scripts/run-app.js`, `scripts/sync-version.js`,
`scripts/sync-version-helpers.js`, `scripts/validate-changelog-version.js`,
`scripts/generate-nuget-licenses.js`, `scripts/strip-coauthor-trailers.js`, and
`scripts/direct-execution.mjs`.

## Architecture and toolchain

### Wrong architecture or emulated shell

`PROCESSOR_ARCHITECTURE` describes the shell, not the machine. On Windows 11 ARM64 a
32-bit or x64 PowerShell reports `AMD64` while `process.arch` reports `arm64`. Using the
environment variable would publish an x64 build and label it native.

Checks and behavior:

- `run-app.js` derives the default RID only from `process.arch`: `arm64` maps to
  `win-arm64`, `x64` maps to `win-x64`, and any other value asks for an explicit `--rid`.
- `dotnet-build.js` rejects any RID other than `win-x64` or `win-arm64` with exit code 2.
- The platform property is derived from the RID, never from the shell.
- A published x64 app still runs on ARM64 under emulation, so a smoke test that only
  checks "the window opens" cannot detect this mistake. Compare the artifact RID with
  `process.arch` in the build log.

### dotnet missing

The script spawns `dotnet` from `PATH`. A GUI-launched terminal, a fresh shell, or a
machine without the SDK reports `ENOENT`. The script retries once with
`C:\Program Files\dotnet\dotnet.exe`, which is where the Windows installer places the
host. If both attempts fail, the project record has a `null` exit code and the build
artifact is written with `pass: false` and an error string.

A missing SDK can also appear as a normal nonzero exit with `dotnet: command not found`
on a POSIX shell. The exit code path handles that as an ordinary failure.

### Warnings are failures

`TreatWarningsAsErrors` is enabled for the projects, but SDK, NuGet, XAML, and ReadyToRun
steps can still emit warnings that do not fail the build. The script scans every output
line for the word `warning` (case-insensitive). Any hit fails the build. The MSBuild
summary line `0 Warning(s)` is informational and is excluded so a clean build can pass.

The first 20 warning lines are reported. Remaining warnings are counted but not printed.
The artifact records the warnings per project.

### Publish drops `.pri` when `EnableMsixTooling` is off

Without `EnableMsixTooling=true` the publish folder can miss the app's `.pri` and compiled
XAML. The app then crashes at startup inside `Microsoft.UI.Xaml.dll` with `0xC000027B`.
The ordinary `bin` build is unaffected, so this only shows up after publish.

The script cannot infer this from exit codes. Mitigations:

- `Directory.Build.props` and the app projects keep `EnableMsixTooling=true`.
- The E2E harness launches the published app and fails when the window never appears.
- The file snapshot records `resources.pri` and app `.pri` files so a missing file is
  visible in the artifact.

### Different bytes at the same relative path

Hub, Regedit.App, and Update publish into one folder. A shared dependency can be copied
twice with different bytes, for example a stale project reference or a mismatched
runtime pack. The last writer silently wins.

The script hashes every file after each publish. If a later project writes an existing
relative path with a different SHA-256, the build fails and names both projects and the
file. Identical bytes are allowed because that is normal for shared runtime files.

### Partial publish leaves a mixed folder

If project two fails, the output folder contains project one plus whatever project two
wrote before failing. A later run that skips the delete would mix versions.

The script deletes the output folder before the first publish, so every run starts clean.
On failure it leaves the partial folder for diagnosis but writes `pass: false` in the
artifact. Consumers must check the artifact or the exit code, not merely the folder's
existence.

### Stale output hides a collision

Files from an earlier publish can survive if only project two is rerun. The snapshot then
compares new files against old files and can report a false collision, or worse, an old
file can make a broken build look complete.

The output folder is removed before the first publish. The artifact also records the
start timestamp and duration so a stale artifact is recognizable.

### ReadyToRun failure

`PublishReadyToRun=true` runs the crossgen step after compilation. It can fail on an
unsupported runtime pack, a mismatched SDK, or a locked output file. The failure is a
normal nonzero exit and is reported per project. There is no silent fallback to a
non-ReadyToRun publish, because that would hide a release-mode difference.

### E2E flavor leaking into a release

The E2E flavor passes `-p:BwcFlavor=E2E`, which defines `BWC_E2E` and enables the
registry sandbox switch. Publishing that binary as a release would ship a test switch.

- E2E output goes to `publish/<rid>-e2e`, never `publish/<rid>`.
- The artifact records `flavor`, and the file name includes `-e2e`.
- `run-app.js` uses the same suffix when it launches or builds.
- Release steps must read the artifact and refuse `flavor: "e2e"`.

### Version drift

`package.json`, `Directory.Build.props`, and `CHANGELOG.md` can disagree. The build then
stamps a version that does not match the release notes or the tag.

`sync-version.js` treats `package.json` as the source of truth. It updates `Version` and
`FileVersion` in the main `PropertyGroup` and ensures a matching CHANGELOG section.
`--check` fails when a rewrite would be needed, so CI can reject drift without writing.

### Prerelease FileVersion mapping

Windows file versions need four numeric fields. A SemVer prerelease cannot be copied
directly. `0.2.0-beta.3` maps to `0.2.0.3`; stable `0.2.0` maps to `0.2.0.0`.
Only `X.Y.Z` and `X.Y.Z-beta.N` with `N >= 0` are accepted. Anything else, including
`rc`, build metadata, and leading zeroes, exits 1 before any file is touched.

### F19 app.manifest version drift

Every `src/*/app.manifest` carried `<assemblyIdentity version="1.0.0.0">` while the product
was 0.2.0, so the manifest version disagreed with the FileVersion the build stamps.

`sync-version.js` writes the four-part FileVersion into the `version` attribute of each
`src/*/app.manifest` (`0.2.0` becomes `0.2.0.0`, `0.2.0-beta.3` becomes `0.2.0.3`). Only that
attribute value changes; the rest of the file stays byte-identical. `--check` reports an
out-of-step manifest and exits 1. A manifest with no `<assemblyIdentity>`, or with more than
one, is an error, not a silent skip.

Check: `node scripts/sync-version.js --self-test` covers a manifest at 1.0.0.0 reported by
`--check`, a matching manifest passing, the prerelease mapping, a missing `<assemblyIdentity>`,
and a byte-exact write.

### Non-idempotent sync

A second run that rewrites formatting, duplicates a CHANGELOG heading, or appends another
blank line creates noisy diffs and makes `--check` useless.

The helpers compare the finished text with the input and return the original string when
nothing needs to change. A second run prints `in sync` and leaves every byte identical.
The acceptance run hashes the fixture after run one and run two.

### CRLF loss

`Directory.Build.props` and `CHANGELOG.md` are checked out with either LF or CRLF
depending on Git configuration. Rebuilding the file from split lines can silently convert
all line endings and produce a whole-file diff.

Both helpers detect the existing newline style, insert with that style, and never run a
global newline conversion. The original text is sliced, not re-serialized. The sync
script verifies the written file by reading it back.

### Corrupt XML after a props write

A bad insertion can duplicate a closing tag, nest a `PropertyGroup`, or leave
`<FileVersion>` outside the main group. MSBuild then fails with an opaque XML error.

The helper only replaces text inside the first unconditional `PropertyGroup`, requires
exactly one `<Version>`, rejects more than one `<FileVersion>`, and checks tag balance
before writing. After writing, the script re-reads the file and confirms both values. A
mismatch exits 1.

### `--root` path traversal

`--root` exists for temporary fixtures. A relative path with `..` or an absolute path can
point anywhere the user can write.

The script resolves the path to an absolute directory and refuses a missing directory or
one without `package.json`, `Directory.Build.props`, and `CHANGELOG.md`. It never takes a
file name from the caller: all writes are fixed joins under the resolved root. The flag is
documented as a test seam, not a sandbox escape.

### Missing or malformed source files

A missing `package.json`, invalid JSON, a missing `# ⬇️ Downloads` heading, or a props file
without a `<Version>` element stops the run with exit 1 before writing. The error names
the file and the missing structure. `--check` follows the same validation and never
writes a partial result.

### Download links of the release notes

`CHANGELOG.md` is the release body on GitHub. The table at its top links to both setup EXE files, and people
download from there. `validate-changelog-version.js` (a step of `npm run validate`) refuses each of these:

- One architecture has no link, for example after a row was edited by hand. `sync-version.js` changes only the
  links that exist, so it does not bring a deleted one back.
- An architecture has two links.
- A link has the right file name and version but goes to a fork, another account, another host, or `http`. The
  updater files would be right and the first install would come from somewhere else.
- A link is for another version. This was the only check before.

Only the exact address
`https://github.com/BurntToasters/better-windows-config/releases/download/v<version>/BetterWindowsConfig-<version>-<rid>-setup.exe`
passes, once for `win-x64` and once for `win-arm64`. The cases run in `node scripts/sync-version.js --self-test`.

### Third-party notices leave out a shipped file

`generate-nuget-licenses.js` lists a package when `project.assets.json` gives it runtime files. Some packages ship
in another way, and their notice was missing:

- The Windows SDK projection (`Microsoft.Windows.SDK.NET.dll`, `WinRT.Runtime.dll`) is a pack that the SDK
  downloads. It is no library of the project.
- `Microsoft.WindowsAppSDK.DWrite` holds `DWriteCore.dll` in a folder that only the self-contained build reads.
- The NativeAOT runtime is linked into `BwcUpdate.exe`, so no file name shows it.

Rules:

- Every `.dll`, `.exe`, and `.winmd` of the publish folder that is not BWC's own must be a file of a listed
  package. A restored package that holds the file is added. When no restored package holds it, the build fails and
  names the file.
- When `BwcUpdate.exe` is published, the NativeAOT runtime package of that architecture must be in the assets.
  Without it the build fails.
- A package that names its license only by a URL is listed with that URL. A package that names no license still
  fails the build.

`artifact-signing-selftest.js` runs these cases on a fixture. `build-installer.js` runs the check before NSIS.

### Signing tool setup runs a file that another program can replace

`setup-windows-artifact-signing.ps1` runs as Administrator. When winget fails, it downloads Microsoft's MSI, checks
the signature, and starts `msiexec` with the path of the MSI.

- The MSI was in `%TEMP%`. A program of the same user without administrator rights can replace a file there between
  the check and the start, and the replaced package runs as administrator. The MSI now goes to a new folder inside
  Program Files, which only administrators and the system can change. The folder is removed at the end, also after a
  failure.
- `msiexec.exe` was found on `PATH`. It is now started from the system folder. Both folders come from Windows and
  not from environment variables, because a user can set those.
- Not covered: winget is still found on `PATH`, and the script itself is in a checkout that the user can change. Run
  the setup only from a checkout you trust.

There is no test. The script needs administrator rights and installs software, so the self-tests never run it.

### Setup EXE left after a failed signature check

`build-installer.js` checks the Authenticode signature of the setup EXE and its uninstaller
copy after NSIS writes them. A failed check leaves the EXE in `artifacts/installer`, where a
later step can pick it up as a signed installer.

- A failed signature check deletes the setup EXE before the run exits 1, as the manifest audit
  already does for a wrong execution level.
- The failure record names the check, and `pass` is `false`, so the setup record is not reusable.
- A run starts by removing the previous setup EXE and record, so a failed run never leaves an old setup that looks new.

### Installer version label

`--version` labels the setup EXE file name, the FileVersion, and the setup record. A ship build
that names another version than `package.json` would stamp the old binaries with the new label.

- A ship build (the default flavor) refuses `--version` when it differs from `package.json`,
  before any publish or NSIS work. Exit 2.
- An e2e build may use `--version` to build the installer the E2E run needs. Its file name carries
  `-e2e`, so it cannot be mistaken for a ship installer.

## Tool lists

The exe heads of the suite are listed once, in `scripts/lib/tools.js`. The build, flavor, icon, launch and
installer scripts read that list. The C# catalog (`src/Bwc.Core/ToolCatalog.cs`) keeps its own rows because the
runtime reads them. Four other copies are written by hand: the flavor-isolated condition in
`Directory.Build.props`, the exe constants in `tests/Bwc.E2E/Harness/E2EConfig.cs`, `BWC_ROOT_APPS` in
`scripts/release-policy.js`, and the NSIS `BWC_*_EXE` defines in `installer/include/bwc-common.nsh`.

`artifact-signing-selftest.js` reads each copy and fails, naming the list, when a copy disagrees with
`tools.js` (the check "tools: the tool lists agree"). It compares sets, so it reports a missing or extra
entry. The table names each way the lists can drift.

| Drift | How it happens | Detector |
| --- | --- | --- |
| Tool ids differ between catalog and tools.js | A tool is added or removed in one list only | Set compare of the catalog ids with the tools.js rows that have an icon |
| Exe name differs | A rename or a stale name in one list | Set compare of the exe names in ToolCatalog.cs, E2EConfig.cs, BWC_ROOT_APPS, and the NSIS `_EXE` defines |
| Icon file missing or mismatched | The catalog `IconFile` is not under `resources/`, or differs from the `.ico` in tools.js | Each catalog icon must exist under `resources/`; the icon names must equal the tools.js icon names |
| Flavor-isolated set differs | A tool becomes flavor isolated in tools.js but not in the `Directory.Build.props` condition, so its obj and bin roots are shared | Set compare of the `MSBuildProjectName` names in the condition with the tools.js rows marked `flavorIsolated` |
| BwcUpdate missing from a root list | BWC_ROOT_APPS or the NSIS defines omit BwcUpdate, so its exe is not signed or not checked | The expected exe set adds BwcUpdate from tools.js, and both lists must match it |
| Hub missing from a list | The Hub is a tool head with no catalog row, so a list can omit it while the catalog still agrees | The exe set compare includes the Hub exe for E2EConfig.cs, BWC_ROOT_APPS, and the NSIS defines |
| Duplicate id or exe name | A second row reuses an id or exe name | `tools.js` throws when it loads with a repeated id, exe name, or project. The guard names any repeated entry in a copy, since a set compare alone would miss it |
| Order differs | A script prints or publishes in its list order, and the order changes | Not a set property, so the guard does not see it. Each script keeps its historic order in its own code, and the output of `--help` and the publish logs must not change |
| Level differs from the manifest | The requested level in tools.js disagrees with `app.manifest` | Not detected by this guard. `flavor-metadata.js` compares each built exe with its source manifest in ship, and with asInvoker in E2E, after every publish |
| Project file path wrong | A tools.js row names a csproj that does not exist | Not detected by this guard. The publish of that project fails |

## Commit trailer policy

### Human trailer deleted

The hook must keep a human co-author who writes `<!human@example.com>`. A broad regular
expression that removes every `Co-authored-by` line would delete that person.

The parser keeps `Co-authored-by` lines whose email is prefixed with `!`, removes the
`!`, and drops all other emailed trailers. Non-email trailers such as a URL are left
untouched.

### Agent trailer kept

Agent addresses must be dropped even when prefixed with `!`. The deny list covers
`@cursor.com`, `noreply@anthropic.com`, `copilot@github.com`, and
`*+copilot@users.noreply.github.com`.

### Newline and trailing newline changes

Commit message files use LF or CRLF. Rewriting with a fixed newline changes the message.
The stripper detects the existing style, preserves it, and preserves the original
trailing-newline behavior by trimming only trailing blank lines it would otherwise
accumulate.

### Git hooks run under sh on Windows

Git for Windows runs hooks with `sh`, which may not see the same `PATH` as PowerShell.
`.githooks/strip-coauthor-trailers.sh` routes through `cmd.exe` when `%OS%` is
`Windows_NT` and converts paths with `cygpath` when available. If node is still missing,
the hook exits 1 and the commit is blocked rather than committed with unwanted trailers.

`scripts/direct-execution.mjs` compares real paths so a script run through a symlink or a
Windows short path still executes `main()` instead of silently exiting 0.

### `--check-range` false negatives

The range check reads `git log --format` and looks for leftover `<!email>` markers or
agent addresses. A wrong range, an empty range, or a shallow clone can produce no commits
and therefore no hits. The script reports git failures with exit 1; callers must pass the
exact range they intend to police.

## Runtime launch

### Accidental elevation

Launching a WinUI app with a manifest that requests elevation triggers UAC on every run.
Development launches must not prompt.

The default path sets `__COMPAT_LAYER=RunAsInvoker` and spawns detached with ignored
stdio. `--elevated` is a separate manual path that uses PowerShell `Start-Process -Verb
RunAs` and deliberately does not set the compatibility layer. Automated runs never use
it.

### Missing executable

A launch before a build, or after a failed publish, finds no exe. The script prints the
full expected path and exits 1 instead of starting an unrelated binary or silently
succeeding.

### Node missing

All scripts are plain Node files with built-in modules only. If `node` is absent, npm is
absent too. The git hook wraps its node call and reports the missing runtime.
