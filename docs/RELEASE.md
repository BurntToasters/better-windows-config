# Release

This document covers the release tooling: the minisign signer, the manifest validator, the
offline dry run, the release session and preflight, the GitHub draft, verify, and publish
commands, and the Windows release VM flow (`npm run release:win`) that builds, signs, and uploads
the stable release. Releases go out on the stable channel, with no beta. The release ships six apps (the Hub, the Registry Editor, the Local Group Policy Editor, Services, Local Security Policy, and Task Scheduler) in one setup EXE per architecture, plus the BwcUpdate helper.

The update format is fixed by [contracts/update-manifest.md](contracts/update-manifest.md).
The release failure cases are in [failure-modes/release.md](failure-modes/release.md).

## Release VM runbook

Run these steps on the Windows release VM, in order. The sections after this one give the
detail and the refusal reasons.

### 1. One-time VM setup

1. Install Node 26.13.1 or newer (the `engines` value in `package.json`), the .NET SDK selected by
   `global.json` (currently 10.0.404 with `rollForward: latestFeature`), NSIS 3.10 or newer
   (`makensis.exe` on PATH, or `NSIS_HOME` set), and GnuPG 2.4 or newer with the release signing
   key imported. Install Visual Studio Build Tools with the MSVC C++ x64 and ARM64 toolsets and
   a native Windows SDK. The NativeAOT `BwcUpdate.exe` publish needs these native tools for both
   RIDs; the repository does not pin a minimum Windows SDK version, and the full Visual Studio IDE
   is optional.
2. Run `gh auth login` for the account that can create releases in `BurntToasters/better-windows-config`.
3. In an Administrator PowerShell, from the repository root, run `npm run setup:win:artifact-signing`.
   It installs the Artifact Signing client tools (see "Windows code signing" below).
4. Copy Zinnia's `.env` to this checkout's `.env`. Its signing variables are `TAURI_SIGNING_PRIVATE_KEY`,
   `TAURI_SIGNING_PRIVATE_KEY_PASSWORD`, `GPG_KEY_ID`, `GPG_PASSPHRASE`, and the `AZURE_*` values.
   Nothing else is needed. The release flow reads only variables that Zinnia's `.env` has. The trusted
   public key comes from `src/Bwc.Update/Signing/TrustedKeys.cs` (user step 2 below), not from `.env`.
   `GH_REPO_OWNER` and `GH_REPO_NAME` may stay unset.

### 1a. Release update key (once per key)

The update key signs `bwc-stable-v2.json` and each setup EXE; installed copies trust only the public
keys compiled into `src/Bwc.Update/Signing/TrustedKeys.cs`. Use a key of BWC's own, not Zinnia's.

1. On a trusted machine: `npx @tauri-apps/cli signer generate -w C:\keys\bwc-updater.key` and set a
   password. Keep `bwc-updater.key` and the password in your password manager.
2. In the release VM's `.env`: `TAURI_SIGNING_PRIVATE_KEY` = the contents of `bwc-updater.key`,
   `TAURI_SIGNING_PRIVATE_KEY_PASSWORD` = the password.
3. In a dev checkout on a branch: `npm run release:embed-key -- --pub C:\keys\bwc-updater.key.pub`
   (or `npm run release:embed-key -- --from-env` with that `.env`, which derives the public key from
   the private key so the two cannot differ). It rewrites `TrustedKeys.cs` with `IsPlaceholder =
   false`, reads it back, and prints the key id. Commit it and merge to `main`.
4. Rotation later: `--rotate` keeps the old key beside the new one for one release, so installed
   copies can verify the release that switches keys; drop the old key with `--replace` afterwards.

The release flow signs each manifest with a one-year expiry (`RELEASE_EXPIRES_HOURS` in
`scripts/run-release.js`). Installed copies refuse an expired feed, so publish a release (or re-sign
the feed) at least once a year.

### 2. Release branch

Stable releases come from `main`. Merge the release branch into `main` through the normal review, then:

```powershell
git switch main
git pull --ff-only origin main
```

`package.json`, `Directory.Build.props`, and the `CHANGELOG.md` section for the version being released must agree.
The preflight checks this, and a dirty tree is refused.

### 3. Build, gate, sign, and upload the draft

Run the GUI E2E suite locally on interactive desktop machines before releasing (`node scripts/test-all.js --rid all` on ARM64, or `--rid win-x64` on x64). A full run that passes writes `artifacts/gate/e2e-proof.json`, the GUI E2E proof for that commit. A stable release needs it, because the release VM's quick gate skips GUI E2E. Copy that file to the release machine at the same path (`artifacts/gate/e2e-proof.json`), from a checkout of the release commit. A beta release does not need it. Then on the Windows release VM, run:

```powershell
npm run release:win
```

`release:win:continue` resumes the same flow, and `release:win:upload` starts at `release:draft`. None of them takes a feed option.

This runs, in order:

1. The stable policy (no beta overrides, no non-canonical GitHub target).
2. `release:preflight --require-trusted-key`. Before anything is built, it checks the update key (decrypts, and is embedded in `TrustedKeys.cs`), the GPG key (a probe file is signed in a temporary folder), `AFTER_PACK_LOC` (exists, is writable, is outside the repository), the Azure variables and SignTool, `makensis.exe`, the Node version, that HEAD is pushed to `origin/main`, `gh auth status`, that no published release exists for the tag, that the version is newer than the latest published release, and that the tag `v<version>` is not on GitHub yet or is already at HEAD. Every local failure is listed in one run. The reasons are RP1 to RP26 in [failure-modes/release.md](failure-modes/release.md).
3. The VM quality gate (`node scripts/test-all.js --quick --release-gate --rid all`). It runs all static checks and self-tests, builds the solution for both architectures, runs the non-GUI `dotnet test` projects once on the host architecture, and runs `test-policy-release-gate` last on the host architecture (automatically de-elevated through `scripts/run-restricted.ps1` when called from an elevated OpenSSH shell). GUI E2E steps are skipped here because they run locally before releasing. The gate stops at the first failure and writes `artifacts/gate/result.json`. Its steps run in this order:
   - Shared steps, run once: `sync-version`, `sync-version-selftest`, `registry-writer`, `registry-writer-selftest`, `policy-writer`,
     `policy-writer-selftest`, `scm-writer`, `scm-writer-selftest`, `task-writer`, `task-writer-selftest`,
     `no-em-dash`, `no-em-dash-selftest`, `regedit-strings`, `regedit-strings-selftest`, `tracked-paths-selftest`, `tracked-paths`, `oracle-json-selftest`, `oracle-json`,
     `oracle-selftest`, `e2e-timing-selftest`, `changelog-version`, `comment-lint`, `release-selftest`, `release-flow-selftest`,
     `release-assets-selftest`, `embed-key-selftest`, and `signing-selftest`.
   - Builds and test projects, run once: `build-arm64`, `build-x64`, `test-core`, `test-gpo`, `test-policy`,
     `test-registry-e2e`, `test-registry-shipping`, `test-update`, `test-update-e2e`, `test-scm`, `test-scm-e2e`,
     `test-taskschd`, and `test-taskschd-e2e`.
   - `test-policy-release-gate`, last. It runs the tests tagged `ReleaseGate` in `tests/Bwc.Policy.Tests` and fails while a capture case still awaits a recapture. `qualityGateProof` refuses `gate-release-step-not-run` when it is missing or did not pass.
4. A release session that records the gate. A beta quick gate records `mode: "quick"`, both rids, and `e2e: "skipped"`. A stable quick gate also needs `artifacts/gate/e2e-proof.json` for HEAD. The session is refused with `gate-e2e-not-run` when the proof is missing, from another commit, from a quick run, or lacks a passing `e2e-ship` and `e2e-flavor` for `win-x64` or `win-arm64`. The session it writes records `mode: "quick"`, `e2e: "passed"`, `e2eRids` (for example `["win-x64"]`), and `e2eSource: "artifacts/gate/e2e-proof.json"`. A full gate records `mode: "full"` and `e2e: "passed"` and needs no proof file. Failure reasons are Q17 to Q22 in [failure-modes/release.md](failure-modes/release.md).
5. A clean `artifacts/release/<version>/` folder, then `npm run release:win:continue`.

The continuation starts with the same gate (policy, preflight, session verify). It then builds both
RIDs (ship flavor), builds the two signed setup EXEs, assembles and signs the bundle (only from signed
installers that were built from HEAD), adds GPG signatures, checks Authenticode, creates or reuses the single draft and uploads its assets, verifies
the draft, and runs `release:mirror`, which copies the release folder to `AFTER_PACK_LOC`. **The automatic
flow ends at the mirror. No step runs a git command.** Publishing and cleanup are separate steps
(section 5).

### Recovery: resume, do not re-sign

The quick release gate supports OpenSSH on the signing VM. Both SCM test processes
check local enumeration rights independently of the app. If Windows grants access,
all live reads run. Only matching Windows and app refusals at OpenSCManager (error 5)
allow the three snapshot tests to skip. Each step reports its coverage in
`artifacts/gate/result.json` and its log. The other tests still run. The full
desktop gate requires the real snapshots. No administrator launch or SCM permission
change is needed for these checks.

A shell can also inherit the redirection trust policy of Windows, for example in an SSH session.
Windows then refuses to follow a junction that a standard user made (error 448), and three tests of
`test-core` skip. The gate accepts these skips only after it has made a junction itself and got the
same error. The full desktop gate runs the three tests, so do not take the E2E proof from a computer
where `result.json` shows the condition `no-junction-traversal` as true.

Windows lets only administrators and users at the desktop read the event logs. The test steps over SSH
are neither, so seven tests of `test-taskschd` and `test-taskschd-e2e` skip. The gate accepts that only
when Windows refuses it one event of the System log with access denied (error 5), which `result.json`
shows as the condition `no-event-log-access`. Three other tests of these steps start a task that runs only
while its user is signed in, so stay signed in at the desktop of the signing VM during the gate.

Read the refusal reason, fix its cause, then resume from the failed step. Do not restart signing
after a draft exists: re-signed bytes do not match the draft, and a stable draft is never replaced.

| Failed after | Run | What it does |
|--------------|-----|--------------|
| Upload or draft verification, or the mirror | `npm run release:win:upload` | The gate, then `release:draft`, `release:verify:draft`, `release:mirror`. Keeps the signed files. |
| Signing, or anything before the draft exists | `npm run release:win:continue -- --from <step>` | The gate, then the listed steps from `<step>`. Valid names: `release:policy`, `release:preflight`, `release:session:verify`, `build:win:x64`, `build:win:arm64`, `release:rehearse:client`, `installer:x64`, `installer:arm64`, `release:assemble`, `release:sign:gpg`, `release:authenticode`, `release:draft`, `release:verify:draft`, `release:mirror`. |
| Gate, session, or policy, or the session is older than 24 hours | `npm run release:win` | Records a new gate, cleans `artifacts/release/<version>/`, and runs the whole flow. |

A wrong `--from` step is refused with exit 2 and the valid names, before any step runs. `--from`
without `--continue` is refused with exit 2.

A resume works only while HEAD is the commit the installers were built from. After a new commit, the assembler
refuses the old installers (`setup-record-mismatch`) and the draft step refuses the old bundle
(`assembly-commit-mismatch`), also when the version did not change. Run `npm run release:win` then.

### The tag is on another commit

GitHub ignores the commit of a release when the tag exists already, so the release would carry the source of the
old tag. Preflight, draft, verify, and publish refuse `tag-commit-mismatch` and name both commits. No script
deletes or moves a tag.

- Before the publish: look at the tag on GitHub. If it is left over from a deleted release, delete it by hand and run
  the step again. If it belongs to a real release, raise the version.
- After the publish (`release:publish` reads the tag again and writes no `publish-result.json`): the release is
  public but points at the wrong source. Installed copies update normally, because the signed files are right. To correct
  it, delete the wrong tag by hand, make sure the release is a draft again (GitHub may do that itself), and run
  `npm run release:publish` again. The download links do not work in between.

### Discard a draft

When the public bytes change after the draft was made (`asset-inventory-changed`), a stable draft
cannot be repaired with `--replace-assets`, so discard it and draft again. The discard works for
stable and beta:

```powershell
node scripts/release-draft.js --discard-draft            # dry run: prints the plan, changes nothing
node scripts/release-draft.js --discard-draft --apply    # deletes the draft, then the local upload inventory and draft-result.json
```

With `--apply`, the draft release for the tag is deleted, then `<channel>-upload-inventory.json` and
`draft-result.json` in the release folder are removed (a missing file is not an error). The discard
never deletes a published release (`draft-published`), never deletes the git tag, and refuses to
run with `--replace-assets` or another upload flag (`discard-draft-combined`). If the delete fails,
the local files are kept. After the discard, run the draft step again with
`npm run release:win:continue -- --from release:draft`, or with `node scripts/release-draft.js --apply`.

### 4. Packaged-artifact QA

On a clean x64 VM, install the signed setup EXE from `artifacts/release/<version>/stable/`, then test
the update path, then uninstall. Check that each installed file is signed, that the Hub's update check
finds the published feed, and that the shell integration registers and removes cleanly. Do not
publish a draft that has not passed.

### 5. Publish, verify the live feed, then clean up

```powershell
npm run release:publish
npm run release:verify:published
npm run release:cleanup
```

`release:publish` downloads the draft's assets, verifies them against the local signed files, and
then flips the draft to published. If the release is already published and its assets match, a rerun
exits 0 with "no-op" and rewrites `artifacts/release/<version>/<channel>/publish-result.json`.
`release:verify:published` then proves the live updater feed and the signatures for the version. It also runs the built
ship client (`publish/<rid>/BwcUpdate.exe`) with `--check` and `--download` against the feed. The continue flow runs
`release:rehearse:client` after both builds and before any paid signing; it checks the latest published version.

`release:cleanup` resets this checkout to its upstream (`git reset --hard` and `git clean -fd`). It is
the only step that runs git reset, and it refuses (nothing is reset) when:

- the working tree is dirty (git-ignored `artifacts/` does not count),
- `publish-result.json` does not record v`<version>` as published,
- the current branch has no upstream, or `git fetch` of its remote fails,
- HEAD has commits that the upstream does not contain.

Run it only after a successful publish, on this disposable release VM. Git-ignored `artifacts/` survives.

## Status

- The release tooling (D4 to D7) and the Windows release VM flow are implemented as scripts. Nothing
  is published until the VM runbook above runs with `--apply` (`release:publish`).
- The real update key is embedded in `src/Bwc.Update/Signing/TrustedKeys.cs` (`IsPlaceholder = false`),
  and the 0.1.x releases shipped with it. Preflight, draft, verify, and publish still refuse a
  placeholder key, so a checkout that carries the placeholder cannot release.
- The dry-run harness uses an ephemeral test key and a `.dry-run.json` installer stand-in
  when NSIS has not produced a real setup EXE. `--apply` refuses both.
- On the release VM, `build-installer.js` runs NSIS and `gpg-sign.js` runs GnuPG. A dry run calls
  neither. `release:draft`, `release:verify`, and `release:publish` call `gh` only with `--apply`.
- The stable policy is `scripts/release-policy.js`. Only the release entry points call it, so local
  dev builds may still set `SKIP_WIN_CODESIGN=1`.

## Prerequisites

| Tool | Why |
|------|-----|
| Node 26.13.1 or newer | All scripts (`package.json` `engines`). |
| .NET SDK selected by `global.json` (currently 10.0.404; `rollForward: latestFeature`) | Non-dry-run release builds and publishes use it. |
| Visual Studio Build Tools with MSVC C++ x64 and ARM64 toolsets, plus a native Windows SDK | Required to publish the NativeAOT `BwcUpdate.exe` for both release RIDs; the repository does not pin a minimum Windows SDK version, and the full Visual Studio IDE is optional. |
| NSIS 3.10+ | A real setup EXE. The dry run does not need it. |
| GnuPG 2.4+ | Detached signatures of the release folder (`scripts/gpg-sign.js`). Used on the release VM only. |
| GitHub CLI, authenticated | Only `--apply` for draft, verify, and publish. Dry runs never start `gh`. |
| The real minisign release key | Already created and embedded. Its private half is in the release VM's `.env`. |

Refresh PATH in PowerShell before a build or release command:

```powershell
$env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';' + [Environment]::GetEnvironmentVariable('Path','User')
```

## User-owned steps

The release VM runbook above covers the day-to-day flow. These are the one-time duties the
scripts do not do for you. Steps 1 and 2 are done for the current key; they stay here for a rotation or a
new VM.

1. Create a minisign release key (done for the current key). Keep the secret key off the repository and off the
   release VM image history, and encrypt it with a password you keep in a password manager
   (`minisign -G`, or `tauri signer generate`, which writes the same format). The keygen in
   `scripts/sign-update-manifest.js` writes test keys only; never use one for a release. Check the
   encrypted-key path once with the real key (see 2a). Put the key in `.env` as
   `TAURI_SIGNING_PRIVATE_KEY` (base64 of the key file, the form `tauri signer generate` prints) and
   its password in `TAURI_SIGNING_PRIVATE_KEY_PASSWORD`.
2. Put the public key in `src/Bwc.Update/Signing/TrustedKeys.cs`, in the `Embedded` list, and
   set `IsPlaceholder = false` (done for the current key). The release tooling trusts exactly the keys in that list, matched by
   key id and key bytes. Rotation lists the old and new key during the overlap.
3. Hosting is GitHub Releases, the same as Zinnia. The repository is
   `BurntToasters/better-windows-config` unless `.env` sets `GH_REPO_OWNER` and `GH_REPO_NAME`.
   Run `gh auth login` on the release VM. The stable manifest is the `bwc-stable-v2.json` asset of the
   latest stable release (see the Hub's `UpdateSources.cs`), and each installer is an asset of
   `releases/download/v<version>/`. The beta URL stays empty until a beta channel is published.
4. Install NSIS 3.10+ on the release VM. `build-installer.js` compiles `installer/bwc.nsi` with it. A
   dry-run artifact contains a stand-in, not an installer, and a release never uses one.
   Publish reuse requires the complete output inventory (relative path, size, and SHA-256) to match the
   successful build receipt. Before packaging, the installer copies that verified tree to its private work
   folder, checks the copy, and signs only the copy; the reusable `publish/<rid>` files stay unchanged.
5. Authenticode-sign the BWC binaries and the setup EXE with Azure Artifact Signing (see "Windows code
   signing" below). SmartScreen warns on an unsigned download.
6. Releases are stable, with no beta. Build each one from `main` on the release VM (see the
   runbook above).

## Secrets (`.env`)

`.env` is git-ignored. Copy `.env.example` to `.env` and fill it in. Zinnia's `.env` can be copied
unchanged, because the variables BWC does not use are kept in `.env.example`. The release scripts that
need it (`release:win`, `release:win:continue`, `release:win:resume`, `release:policy`,
`release:preflight`, `release:session:*`, `release:assemble`, `release:sign`, `release:sign:gpg`,
`release:mirror`, `release:draft`, `release:verify`, `release:verify:draft`, `release:publish`,
`release:win:upload`, `installer:*`, and `release:dry-run`) load it with `node --env-file-if-exists=.env`.
`release:cleanup` reads no secret and does not load it. The flow needs Node 26.13.1 or newer. Variables already set in the shell win over `.env`. The
PowerShell Authenticode step (`release:authenticode`) reads the environment of the run that loaded
`.env`, so start it through `npm run release:win:continue`, or set the Azure variables in the shell.

The variables this tooling reads are `TAURI_SIGNING_PRIVATE_KEY`, `TAURI_SIGNING_PRIVATE_KEY_PASSWORD`,
`GPG_KEY_ID`, `GPG_PASSPHRASE`, `AFTER_PACK_LOC`, `OVERRIDE_BETA_MIRROR_SKIP`, `GH_REPO`, `GH_REPO_OWNER`, `GH_REPO_NAME`,
and the Azure values (`AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`, `AZURE_CLIENT_SECRET`,
`AZURE_ARTIFACT_SIGNING_ENDPOINT`, `AZURE_ARTIFACT_SIGNING_ACCOUNT`, `AZURE_ARTIFACT_SIGNING_PROFILE`,
`AZURE_ARTIFACT_SIGNING_PUBLISHER`, and `AZURE_ARTIFACT_SIGNING_PUBLISHER_DN`). The trusted public keys are
not read from the environment: when no `--trusted-key` is given, the release tooling trusts exactly the
non-placeholder keys embedded in `TrustedKeys.cs`. A stable release refuses
`SKIP_WIN_CODESIGN`, `FORCE_UPLOAD`, `SKIP_RELEASE_MIRROR`, `ALLOW_ASSET_REPLACE`, and `SKIP_E2E` when
they are truthy, and any GitHub target other than `BurntToasters/better-windows-config` (policy S1 to
S5 in [failure-modes/release.md](failure-modes/release.md)). The signing key is never printed, logged, written
unencrypted, or passed on a command line. `--key` and `--secret-key` accept a path only. The failure
cases are K1 to K13 in [failure-modes/release.md](failure-modes/release.md).

## Version, channel, and branch

A release version is `X.Y.Z` or `X.Y.Z-beta.N`. The installers accept no other prerelease
form.

| Version | Channel | Branch | GitHub prerelease |
|---------|---------|--------|-------------------|
| `X.Y.Z-beta.N` | `beta` | `experimental` | `true` |
| `X.Y.Z` | `stable` | `main` | `false` |

The preflight refuses a version that disagrees with `package.json`,
`Directory.Build.props`, or the `CHANGELOG.md` section for that version. It also refuses a
dirty worktree. A detached HEAD is allowed only with `--allow-detached`, and only when the
commit is contained in the expected branch.

## 1. Test key and signatures (D4)

Create an unencrypted test key (or an encrypted one with `--password-env <NAME>`; `--test-kdf`
lowers the scrypt cost for tests only):

```powershell
node scripts/sign-update-manifest.js keygen --out artifacts/release/test-key --test-key
```

Sign any file (the tool writes `<file>.minisig` and `<file>.sig`):

```powershell
node scripts/sign-update-manifest.js sign artifacts/release/example.bin `
  --key artifacts/release/test-key `
  --trusted-comment "version:0.1.0-beta.1"
```

Verify one file:

```powershell
node scripts/sign-update-manifest.js verify artifacts/release/example.bin `
  --signature artifacts/release/example.bin.minisig `
  --trusted-key artifacts/release/test-key/minisign.pub
```

The algorithm is minisign prehashed `ED`: Ed25519 over BLAKE2b-512 of the file, then an
Ed25519 global signature over the signature bytes and the trusted comment. No
`minisign.exe` is needed.

Validate a manifest, its signature, and optional installer bytes:

```powershell
node scripts/validate-updater-manifest.js `
  --manifest artifacts/release/dry-run/0.1.0-beta.1/beta/bwc-beta-v2.json `
  --signature artifacts/release/dry-run/0.1.0-beta.1/beta/bwc-beta-v2.json.minisig `
  --trusted-key artifacts/release/dry-run/0.1.0-beta.1/beta/ephemeral/minisign.pub `
  --version 0.1.0-beta.1 --channel beta `
  --require-arch win-x64 --require-arch win-arm64 `
  --installer win-x64=artifacts/release/dry-run/0.1.0-beta.1/beta/BetterWindowsConfig-0.1.0-beta.1-win-x64-setup.dry-run.json `
  --installer win-arm64=artifacts/release/dry-run/0.1.0-beta.1/beta/BetterWindowsConfig-0.1.0-beta.1-win-arm64-setup.dry-run.json
```

Add `--current-version <installed>` to refuse `same-version` and `downgrade`. Add
`--max-age-hours <n>` to refuse `expired`. Add `--structure-only` only for a deliberate
structural check without a signature.

## 2. Offline dry run (D5)

The exact acceptance command:

```powershell
node scripts/release-dry-run.js --rid win-arm64 --version 0.1.0-beta.1 --dry-run
```

Both RIDs, for a draft with both installers:

```powershell
node scripts/release-dry-run.js --rid all --version 0.1.0-beta.1 --dry-run
```

Options:

| Option | Meaning |
|--------|---------|
| `--rid win-x64\|win-arm64\|all` | Default `all`. `all` builds or describes both. |
| `--dry-run` | Do not publish. Describe the build commands and use existing artifacts. |
| `--no-build` | Do not build, but do not label the run a dry run. |
| `--pub-date <utc>` | Normalized UTC. Default now, or `SOURCE_DATE_EPOCH`. |
| `--download-base-url <url>` | Installer directory, https. Default `https://github.com/<owner>/<repo>/releases/download/v<version>`. |
| `--notes-url <url>` | Notes page, https. Default `https://github.com/<owner>/<repo>/releases/tag/v<version>`. |
| `--secret-key <dir\|file>` | Sign with this key file or folder instead of the ephemeral test key. The environment key is not read by the dry run. |
| `--installer-<rid> <path>` | Use an explicit installer file for one RID. |
| `--current-version <semver>` | Refuse the bundle unless its version is newer than this one (`downgrade`, `same-version`). |
| `--max-age-hours <n>` | Refuse a manifest whose publish time is older than this (`expired`). Default: no limit, so a run with a fixed `--pub-date` stays repeatable. |
| `--out <dir>` | Output root. Default `artifacts/release/dry-run`. A folder that holds a signed release (`publish-result.json`, `draft-result.json`, `*.asc`, or an `assembly.json` whose key is not a test key) is refused, and nothing is deleted. |

Output is `artifacts/release/dry-run/<version>/<channel>/` (one manifest per channel). The version
folder also holds `publish-<rid>.json`:

| File | Contents |
|------|----------|
| `bwc-<channel>-v2.json` | Schema 1 manifest for the chosen version and channel (`bwc-stable-v2.json` or `bwc-beta-v2.json`). These are the GitHub asset names. |
| `bwc-<channel>-v2.json.minisig` | Raw minisign signature. Its trusted comment is `version:<semver> channel:<channel> expires:<utc>`. |
| `bwc-<channel>-v2.json.sig` | Base64 envelope of the same signature. |
| `BetterWindowsConfig-<version>-<rid>-setup.exe` | Real setup EXE, when a matching installer record exists. |
| `BetterWindowsConfig-<version>-<rid>-setup.dry-run.json` | Stand-in when NSIS has not produced a setup EXE. |
| `<installer>.minisig`, `<installer>.sig` | Installer signature, raw and base64. Its trusted comment is `version:<semver> arch:<win-x64 or win-arm64> product:bwc channel:<stable or beta>`. |
| `assembly.json` | Key id, fingerprint, expiry, arches, whether the key was a test key, the source commit, whether every installer is Authenticode-signed, and the frozen public asset names, sizes, and SHA-256 digests. No secret material. |
| `ephemeral/minisign.pub` | Public key of an ephemeral test key (dry run only). The secret key is never written. |
| `publish-<rid>.json` | Every file in `publish/<rid>` with its size and SHA-256, plus a tree hash. |
| `<channel>-upload-inventory.json` (sibling to the channel folder) | Written once before draft create/edit. Lists every public asset and its detached `.asc` by name, size, and SHA-256, plus the assembly digest. Draft resume, draft verification, and promotion refuse if this snapshot or any local asset changed. |
| `release-plan.json` | Version, channel, RIDs, build commands, artifact sources, and for each publish folder whether it matches HEAD (`matchesHead`). |
| `validation-report.json` | D4 validator result, key fingerprint, sizes, hashes, and errors. |

The signed comments are exact. The manifest comment is
`version:<semver> channel:<stable|beta> expires:<yyyy-MM-ddTHH:mm:ssZ>`. A manifest without a
channel, with another channel, or past its `expires` is refused (`trusted-comment-invalid`,
`channel-mismatch`, `expired`). The expiry defaults to 168 hours after the publish time and is set
with `--expires-hours`.

## 2a. Assemble a bundle with a real key (`scripts/assemble-bundle.js`)

`release-dry-run.js` calls the same assembler. Use it directly to sign a release bundle with the
user's key:

```powershell
node scripts/assemble-bundle.js --version 0.1.0-beta.1 `
  --installer-win-x64 artifacts/installer/BetterWindowsConfig-0.1.0-beta.1-win-x64-setup.exe `
  --installer-win-arm64 artifacts/installer/BetterWindowsConfig-0.1.0-beta.1-win-arm64-setup.exe `
  --secret-key C:\release-keys\bwc-release `
  --password-env BWC_RELEASE_KEY_PASSWORD
```

With `TAURI_SIGNING_PRIVATE_KEY` set in `.env`, leave out `--secret-key` and `--password-env`. The key
comes from that variable, and its password from `TAURI_SIGNING_PRIVATE_KEY_PASSWORD`. Through npm the
same command is `npm run release:assemble -- --version 0.1.0 --installer-win-x64 <setup.exe>`, which
loads `.env`. The bundle is written to `artifacts/release/<version>/<channel>/` with
`bwc-<channel>-v2.json`, `bwc-<channel>-v2.json.minisig`, and `bwc-<channel>-v2.json.sig`. Stable is
`bwc-stable-v2.json`, and beta is `bwc-beta-v2.json`. The installer URLs default to
`https://github.com/<owner>/<repo>/releases/download/v<version>/`, and `--download-base-url` replaces
that directory. `--notes-url` replaces the notes page.

- The signing key's public half must be one of the `Embedded` keys in
  `src/Bwc.Update/Signing/TrustedKeys.cs`, matched by key id and key bytes. A key that is not
  embedded is refused (`embedded-key-mismatch`). Only `--dry-run` allows another key, and then
  the output is labelled `testKey: true`.
- A password is never a command-line argument. `--password-env <NAME>` reads it from that
  environment variable. Without it, an encrypted key asks on a terminal, and in a script it
  refuses (`password-missing`, exit 2). `--password <value>` is refused everywhere
  (`password-argument`).
- The assembler validates its own output with the validator before it reports PASS. A
  wrong password refuses `wrong-password` and writes nothing.

**Key formats.** A key made by `sign-update-manifest.js keygen --test-key` is a test key: it is
unencrypted by default, or encrypted with `--password-env`. The encrypted format follows the
minisign layout: `Ed`, kdf `Sc`, checksum `B2`. Scrypt makes 104 bytes from the password, and they are XORed over
the key id, the secret key, and the checksum. The self-test checks this against keys it creates. Check a real key with
`npm run release:embed-key -- --from-env --check`: it must decrypt and report the embedded key id.
The scrypt cost is the libsodium sensitive setting (about 1 GiB of memory, a few seconds per use).

The key id and the public key bytes are the only things that decide whether a key is trusted. The
comment line of a key file is never used for that decision.

The harness never opens a socket and never publishes. A non-dry run invokes
`scripts/dotnet-build.js` for a missing publish, and for one that is not a clean build of HEAD; that build uses the
local SDK and NuGet cache. A dry run does not build. It describes the publish folder and says when it does not match
HEAD.

## 3. Preflight and session (D6)

Preflight alone:

```powershell
node scripts/release-preflight.js --version 0.1.0-beta.1 --channel beta `
  --trusted-key artifacts/release/dry-run/0.1.0-beta.1/beta/ephemeral/minisign.pub
```

Add `--artifact-dir artifacts/release/dry-run/0.1.0-beta.1` to validate the manifest, signature,
both architectures, and installer hashes as part of preflight. Add `--allow-detached` only
for a CI checkout whose commit is contained in `experimental` or `main`.

Create the session after preflight passes:

```powershell
node scripts/release-session.js create --version 0.1.0-beta.1 --channel beta `
  --trusted-key artifacts/release/dry-run/0.1.0-beta.1/beta/ephemeral/minisign.pub `
  --artifact-dir artifacts/release/dry-run/0.1.0-beta.1
```

Verify or show it:

```powershell
node scripts/release-session.js verify --version 0.1.0-beta.1 --channel beta
node scripts/release-session.js show
```

The session is `artifacts/release/session.json`. It records the version, channel, commit,
branch, package version, changelog heading, trusted key fingerprint, start time, and maximum
age (default 24 hours, or `--max-age-hours` of `create`). The later steps use the smaller of that age and their own
`--max-age-hours`, so a step can shorten the limit but not extend it. It is a local proof, not a signature. The session file is
git-ignored, so creating it does not dirty the worktree.

Create the session with the same key you will use for `--apply`. Preflight now requires the
trusted key to be one of the embedded keys in `TrustedKeys.cs`, so a dry-run test key is refused
(`embedded-key-mismatch`) by preflight, session creation, draft, verify, and publish. A test key
therefore can not produce a session or a draft. Test keys are for the offline bundle checks in
sections 1 and 2 only.

`--commit <rev>` on draft, verify, and publish must resolve to HEAD. Any other commit is refused
(`session-commit-mismatch`). A draft never targets the literal name `HEAD`. The GitHub repository
is `--repo`, then `GH_REPO`, then `GH_REPO_OWNER` and `GH_REPO_NAME`, then the default
`BurntToasters/better-windows-config`. The origin remote is never read (`repo-invalid` for a
malformed name). A stable release goes only to the default repository, also with `--repo` (`stable-override`).
`--root <dir>` selects another checkout on the same commands.

## 4. Draft (D7)

The default is a dry run. It prints the exact commands and starts no `gh` process:

```powershell
node scripts/release-draft.js --version 0.1.0-beta.1 --channel beta `
  --dir artifacts/release/dry-run/0.1.0-beta.1 `
  --trusted-key artifacts/release/dry-run/0.1.0-beta.1/beta/ephemeral/minisign.pub
```

A dry run accepts a test key only with `--allow-test-key`, and accepts a `.dry-run.json`
stand-in only as a plan warning. `--apply` refuses both. A draft plan without a refusal writes these files (a refused
run writes nothing):

- `artifacts/release/<version>/gh-requests/<channel>/create-draft.json`
- `artifacts/release/<version>/gh-requests/<channel>/edit-draft.json`
- `release-notes.md` in the channel folder

The release notes are the whole `CHANGELOG.md`, which is written as a BCLS `binary` release body
(downloads table, signing callout, `## Changes in \`vX.Y.Z:\`` sections, and Release Info). The
draft needs exactly one non-empty `## Changes in` section for the version, without the
sync-version placeholder.

Apply, on the release VM, with the real key:

```powershell
node scripts/release-draft.js --version 0.1.0-beta.1 --channel beta `
  --dir artifacts/release/0.1.0-beta.1 `
  --trusted-key C:\release-keys\bwc-release.pub `
  --apply
```

The draft path is idempotent. If one draft exists, it is patched with the current notes and
body. If two drafts exist for the tag, it refuses `duplicate-drafts`. If a published
release exists, it refuses `already-published`. Assets are uploaded only when the name is
absent; an asset with the same SHA-256 is skipped, and a same-name asset with other bytes refuses
`asset-conflict` unless `--replace-assets` is given. A stable release refuses that option, so discard the draft
instead (see "Discard a draft"). With `--replace-assets`, a same-name asset is
deleted and uploaded again without downloading the old bytes. Each step of the release flow gets only
the credentials it reads (`STEP_ENV` in `scripts/run-release.js`); a draft step gets none.

## 5. Verify (D7)

Dry run:

```powershell
node scripts/release-verify.js --version 0.1.0-beta.1 --channel beta `
  --dir artifacts/release/dry-run/0.1.0-beta.1 `
  --trusted-key artifacts/release/dry-run/0.1.0-beta.1/beta/ephemeral/minisign.pub
```

Apply, against the draft:

```powershell
node scripts/release-verify.js --version 0.1.0-beta.1 --channel beta `
  --dir artifacts/release/0.1.0-beta.1 `
  --trusted-key C:\release-keys\bwc-release.pub `
  --apply
```

`--apply` lists the releases, selects the single draft for `v<version>`, checks the target
commit and prerelease flag, and downloads every required asset through
`gh api -H "Accept: application/octet-stream" /repos/.../releases/assets/<id>`. It writes
each stream to a temporary folder, compares its SHA-256 with the local artifact, and runs
the D4 validator again on the downloaded bytes. The result is
`artifacts/release/<version>/<channel>/draft-verification.json`.

A draft is required. A published release refuses `already-published`. A missing draft
refuses `draft-missing`. A missing asset refuses `asset-missing`.

## 6. Publish (D7)

Dry run:

```powershell
node scripts/release-publish.js --version 0.1.0-beta.1 --channel beta `
  --dir artifacts/release/dry-run/0.1.0-beta.1 `
  --trusted-key artifacts/release/dry-run/0.1.0-beta.1/beta/ephemeral/minisign.pub
```

Apply:

```powershell
node scripts/release-publish.js --version 0.1.0-beta.1 --channel beta `
  --dir artifacts/release/0.1.0-beta.1 `
  --trusted-key C:\release-keys\bwc-release.pub `
  --apply
```

`--apply` first runs `release-verify.js --apply` against the draft. Only if every
downloaded asset matches the local signed artifact does it send the PATCH body
`{"draft":false,"prerelease":true|false}`. It then reads the tag that GitHub made and refuses when it is missing or not at
HEAD (see "The tag is on another commit"). If the release is already published, the target commit
and prerelease flag must match HEAD and the channel, and the assets must match the local files
(`release-verify.js --allow-published`). Then it prints a no-op, writes `publish-result.json`
with `noop: true`, and exits 0. It never creates a draft.

## GitHub CLI commands

All commands use `gh api`, so they work with a draft that has no git tag yet. Replace
`<owner>/<repo>` with the repository resolved from `--repo`, `GH_REPO`, `GH_REPO_OWNER` and
`GH_REPO_NAME`, or the default `BurntToasters/better-windows-config`.

List releases:

```
gh api --paginate --slurp /repos/<owner>/<repo>/releases?per_page=100
```

Create a draft:

```
gh api --method POST /repos/<owner>/<repo>/releases --input artifacts/release/<version>/gh-requests/<channel>/create-draft.json
```

Patch an existing draft:

```
gh api --method PATCH /repos/<owner>/<repo>/releases/<draft-id> --input artifacts/release/<version>/gh-requests/<channel>/edit-draft.json
```

Delete a draft (only `--discard-draft` does this, and only for a draft, never a published release; the tag is not touched):

```
gh api --method DELETE /repos/<owner>/<repo>/releases/<draft-id>
```

Upload an asset:

```
gh api --method POST -H "Content-Type: application/octet-stream" --input <asset> "https://uploads.github.com/repos/<owner>/<repo>/releases/<draft-id>/assets?name=<url-encoded-name>"
```

Look up the tag (an annotated tag is followed to its commit):

```
gh api /repos/<owner>/<repo>/git/matching-refs/tags/v<version>
gh api /repos/<owner>/<repo>/git/tags/<tag-object-sha>
```

Download an asset:

```
gh api -H "Accept: application/octet-stream" /repos/<owner>/<repo>/releases/assets/<asset-id>
```

Publish:

```
gh api --method PATCH /repos/<owner>/<repo>/releases/<draft-id> --input artifacts/release/<version>/gh-requests/<channel>/publish.json
```

## Exit codes

| Code | Meaning |
|------|---------|
| 0 | Pass, draft created, publish no-op, or dry-run plan printed with no refusal. |
| 1 | Refused by policy or validation. The line names a reason in brackets. |
| 2 | Bad arguments or usage. |
| 3 | A required input, session, manifest, or artifact is missing. |
| 4 | An external command failed under `--apply` or a requested build. |

A dry run that finds a refusal still prints the plan and exits 1.

## Refusal reasons

| Reason | Meaning |
|--------|---------|
| `dirty-tree` | Modified or untracked files. |
| `version-mismatch` | package.json, Directory.Build.props, changelog, or the requested version disagree. |
| `changelog-missing`, `changelog-empty` | No usable notes for the version. |
| `branch-mismatch`, `detached-head` | Wrong branch or an unverified detached HEAD. |
| `placeholder-key` | The built-in key, a key file, or a manifest key is a placeholder. |
| `missing-trusted-key` | No public release key was given. |
| `wrong-key` | The signature key id is not in the trusted list. |
| `malformed-key` | A trusted key does not parse. The whole check fails. |
| `signature-missing`, `signature-format`, `signature-invalid` | Unsigned, malformed, or altered manifest. |
| `trusted-comment-invalid`, `version-mismatch`, `wrong-arch` | The signed comment disagrees with the manifest or installer. |
| `manifest-missing`, `manifest-invalid`, `unsupported-schema` | Missing or unreadable manifest. |
| `bom`, `invalid-json`, `duplicate-key`, `trailing-data`, `too-deep` | Strict JSON refused. |
| `version-invalid`, `channel-invalid`, `channel-mismatch`, `prerelease-on-stable` | Version or channel policy. |
| `pubdate-invalid`, `pubdate-future`, `expired` | Freshness policy. |
| `downgrade`, `same-version` | Version is not newer than `--current-version`. |
| `url-rejected` | http, user info, fragment, dot segment, encoded traversal, or bad characters. |
| `missing-architecture` | A required RID has no installer entry. |
| `installer-missing`, `asset-missing` | Required bytes are absent. |
| `installer-size-mismatch`, `installer-hash-mismatch` | Installer bytes differ from the manifest. |
| `installer-signature-invalid`, `installer-version-mismatch` | Installer signature or signed version is wrong. |
| `missing-session`, `session-expired`, `session-mismatch`, `session-commit-mismatch`, `session-exists` | Session proof is absent, already present, or stale. |
| `missing-artifact`, `missing-trusted-key-source` | The D5 artifact folder, its manifest, or the key source is absent. |
| `test-key`, `dry-run-artifact` | A dry-run key or stand-in cannot be published. |
| `already-published`, `draft-missing`, `duplicate-drafts` | Release state is not the expected draft. |
| `draft-target-mismatch`, `prerelease-mismatch` | Draft metadata is not for this commit or channel. |
| `tag-commit-mismatch`, `tag-missing` | The tag `v<version>` is on another commit, or a published release has no tag. See "The tag is on another commit". |
| `setup-record-mismatch`, `source-commit-unknown` | The build record of a setup EXE names another commit, version, architecture, or hash, or a tree that was not clean; or HEAD cannot be read. Build the installer again. |
| `setup-not-signed`, `assembly-not-signed` | An installer was built without Authenticode. A stable release always refuses it. A beta accepts it only while `SKIP_WIN_CODESIGN` is exactly `1` in the same run. |
| `assembly-commit-mismatch` | The bundle was assembled for another commit. Run `npm run release:win`. |
| `installer-url-mismatch` | The signed manifest names an installer that is not an asset of this release in this repository. Assemble again without `--download-base-url`. |
| `asset-conflict`, `asset-size-mismatch`, `asset-hash-mismatch` | Remote asset differs from the local artifact. |
| `gh-missing`, `gh-failed`, `repo-invalid` | `gh` is absent or failed, or the repository is not owner/name. |
| `build-failed`, `verification-failed` | A requested publish failed, or the pre-publish verify refused. |
| `key-missing`, `key-unreadable`, `key-malformed` | No key source, a key given as text on the command line, or an environment value that is neither minisign key text, a key path, nor base64 of one. The value is never printed. |
| `stable-override` | A stable release set a beta override (`SKIP_WIN_CODESIGN`, `FORCE_UPLOAD`, `SKIP_RELEASE_MIRROR`, `ALLOW_ASSET_REPLACE`, `SKIP_E2E`) or a non-canonical GitHub target. Exit 1. |
| `asset-replace-stable` | `--replace-assets` was given for a stable release. Exit 1. |
| `asset-inventory-changed` | A public file or the assembly record changed after `<channel>-upload-inventory.json` was written, so draft, verify, and publish refuse. A resume with `release:win:continue --from` (for example from `release:sign:gpg`) does this, because it re-signs the `.asc` files. The message names the inventory file and the remedy for the channel. On stable: if a draft holds the old assets, run `node scripts/release-draft.js --discard-draft --apply`, then run the draft step again (see "Discard a draft" above); otherwise delete the inventory file to freeze the new bytes. On beta: delete that file to freeze the new bytes, then resume at the draft step, and if a draft holds the old assets, also rerun the draft with `--replace-assets`. Exit 1. |
| `draft-published` | `--discard-draft` found a published release for the tag. A published release is never deleted, and no local file is removed. Exit 1. |
| `discard-draft-combined` | `--discard-draft` was given with `--replace-assets` or another upload-only flag (`--commit`, `--trusted-key`, `--allow-detached`, `--skip-preflight`, `--skip-session`, `--allow-test-key`, `--max-age-hours`). Nothing is contacted or removed. Exit 1. |
| `local-remove-failed` | `--discard-draft` deleted the draft, but a local file (the upload inventory or draft-result.json) could not be removed. The message names the file. Exit 1. |
| `gate-missing`, `gate-failed`, `gate-commit-mismatch`, `gate-dirty-tree`, `gate-quick`, `gate-rid-missing`, `gate-e2e-not-run`, `gate-release-step-not-run` | `release-session.js create` found no passing quality gate for HEAD: none, a failed step, another commit, a dirty tree, missing `quick` boolean, a full run missing a rid or E2E step, a stable quick gate whose `artifacts/gate/e2e-proof.json` is missing, from another commit, dirty, from a quick run, or without a passing E2E pair, or a missing/failed `test-policy-release-gate` step. The gate is required by default. Exit 1, no session written. |
| `missing-quality-gate` | `release-session.js verify` (and the draft, verify, and publish checks) found a session with no recorded gate. Exit 1. |
| `asset-incomplete` | A draft asset is not in the `uploaded` state. Pass `--replace-assets` to delete and re-upload it. Exit 1. |
| `asset-url-malformed` | A manifest installer URL has a malformed percent escape. Exit 1. |
| `key-missing`, `password-missing`, `malformed-secret-key`, `embedded-key-mismatch` | Readiness (RP1 to RP4): the update key is absent, encrypted without its password, malformed, or not embedded. |
| `key-id-missing`, `key-id-invalid`, `passphrase-missing`, `gpg-missing`, `key-not-found`, `key-mismatch`, `sign-failed` | Readiness (RP5 to RP9): the GPG key, passphrase, or probe signature. The passphrase is never printed. |
| `after-pack-loc-missing`, `after-pack-loc-invalid`, `after-pack-loc-unavailable`, `after-pack-loc-unwritable` | Readiness (RP10 to RP13): `AFTER_PACK_LOC` is unset, relative, a drive root, inside the repository, on an unmapped drive, or not writable. |
| `signing-env-missing`, `signing-tools-missing`, `makensis-missing` | Readiness (RP14 to RP16). The message names variables, never their values. |
| `node-version` | The running Node does not satisfy `package.json` `engines.node` (RP17). |
| `head-not-pushed`, `remote-branch-missing` | HEAD is not in `origin/main` (stable) or `origin/experimental` (beta), or that ref is absent. Run `git fetch origin` first (RP18, RP19). |
| `gh-missing`, `gh-auth-missing`, `release-published`, `version-not-newer`, `duplicate-drafts` | Readiness (RP20 to RP23): gh is absent or not logged in, the tag is already published, or the version is not newer than the latest published release. |
| `after-pack-loc-invalid` (mirror) | `scripts/finalize-release-assets.js` refuses an unreachable `AFTER_PACK_LOC` with the same reason; it never throws. |
| `dirty-tree`, `not-published`, `no-upstream`, `fetch-failed`, `head-not-upstream` | `release:cleanup` refusals (C1 to C5). Nothing is reset. |
| `version-invalid` | `package.json` version is not SemVer (`release:cleanup`, exit 2). |

## Self-test

The executable self-test creates temporary keys, manifests, and a temporary git repository.
It proves the signer, the named validation refusals, preflight, and session creation:

```powershell
node scripts/release-selftest.js
```

The release VM flow has its own self-test, with no network, no `gh`, and no build:

```powershell
node scripts/run-release-selftest.js
```

It checks the stable policy refusals, the exact step lists of `release:win` and `release:win:continue`
(the gate, the mirror as the last step, and no git step), `--from` resume and its refusals, the
quality-gate proof, the trusted-key default, the package.json entry points, and `release:cleanup` in
temporary git repositories (dirty, untracked, unpublished, unpushed, no-upstream, and fetch-failed trees
are refused, and nothing is reset). The signing readiness checks (RP1 to RP26) run with injected fakes
in `scripts/release-selftest.js`, which also covers the publish rerun decision, the
`--require-trusted-key` CLI, and the absence of any legacy feed: a stable run takes no feed option and writes one manifest
only, and a stray extra asset on a draft is refused (LF1).

Result: `artifacts/release/selftest/result.json`. It covers wrong key, bad hash, size
mismatch, wrong channel, placeholder key, malformed JSON, wrong architecture, installer
architecture mismatch, expired manifest, downgrade, dirty tree, version mismatch, missing
artifact, wrong branch, and a successful preflight and session in a clean temporary repo.
It also covers `TAURI_SIGNING_PRIVATE_KEY` (base64 form, folder path, wrong, empty, and malformed
values, and a check that a failing run prints neither the key nor the password), the embedded-key
refusal for an environment key, and the default repository. The draft, verify, and publish steps run against a stand-in
for `gh` that keeps its state in a file, so the tag, commit, signature, and repository refusals are proven from start to
end. No network and no real `gh` call.

## Windows code signing (Azure Artifact Signing)

The installer's Windows files are Authenticode-signed with Azure Artifact Signing, the same way
Zinnia signs them. The build signs these files in a verified staging copy, and nothing else:

- The BWC binaries copied from the publish folder root: `BetterWindowsConfig.exe`, `BwcRegedit.exe`, `BwcGpedit.exe`, `BwcServices.exe`, `BwcSecpol.exe`, `BwcTaskschd.exe`,
  `BwcUpdate.exe` (NativeAOT, so there is no `BwcUpdate.dll`), `BetterWindowsConfig.dll`, `BwcRegedit.dll`, `BwcGpedit.dll`, `BwcServices.dll`, `BwcSecpol.dll`, `BwcTaskschd.dll`, and `Bwc.*.dll`.
  Microsoft and third-party runtime files are not touched.
- The setup EXE (NSIS `!finalize`) and the uninstaller (NSIS `!uninstfinalize`, signed before it is
  embedded, so the setup signature covers it).

After signing, `scripts/verify-windows-authenticode.ps1` checks each of these files: a Valid
signature, the publisher name, the full subject, and an RFC 3161 timestamp. The failure modes are in
`docs/failure-modes/installer.md` ("Authenticode signing").

### One-time setup on the release VM

Run this once, in a PowerShell opened as Administrator, from the repository root:

```powershell
npm run setup:win:artifact-signing
```

It installs the Microsoft Artifact Signing Client Tools (SignTool and the Artifact Signing dlib) with
winget, or from Microsoft's MSI when winget fails. The MSI must carry a valid Microsoft signature. It is kept in a
temporary folder inside Program Files, so only an administrator can change it before it runs.
The script refuses to run in a session that is not elevated, and it changes nothing when the tools are
already installed. If Windows asks for a restart, restart before the first signed build. The build
never runs this setup itself and never starts UAC.

### Variables

The variables have the same names as in Zinnia's `.env`. Copy that file. The `installer:x64` and
`installer:arm64` scripts load it with `node --env-file-if-exists=.env`, so `npm run installer:x64`
needs no extra setup. A direct run of `scripts/build-installer.js` reads the environment only, so load
`.env` first in that case.

| Variable | Use |
| --- | --- |
| `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_CLIENT_SECRET` | The service principal that signs. The secret is never written to a file or printed. |
| `AZURE_ARTIFACT_SIGNING_ENDPOINT` | The regional endpoint of the signing account. |
| `AZURE_ARTIFACT_SIGNING_ACCOUNT`, `AZURE_ARTIFACT_SIGNING_PROFILE` | The code signing account and its certificate profile. |
| `AZURE_ARTIFACT_SIGNING_PUBLISHER` | The publisher simple name the signature must carry (checked after each signature). |
| `AZURE_ARTIFACT_SIGNING_PUBLISHER_DN` | The full certificate subject the signature must carry (checked after each signature). |
| `AZURE_SUBSCRIPTION_ID` | Accepted in the `.env`. Signing does not use it. |
| `SKIP_WIN_CODESIGN` | Only the exact value `1` skips signing and verification. Unset, `0`, or any other value enforces signing. Use `1` only for an unsigned test build. A stable release refuses the variable and every installer it made. A beta can go out unsigned as a recovery, with the variable set in the same run. |
| `AZURE_ARTIFACT_SIGNING_SIGNTOOL_PATH`, `AZURE_ARTIFACT_SIGNING_DLIB_PATH` | Optional. Use these paths instead of the installed client tools. A path that does not exist fails the build. |

A variable that is missing or blank stops the build before publish and before NSIS. The message lists
each missing name, not the values. The client tools are checked the same way, before any file is
signed.

### Read the publisher name and subject

Run this on a setup EXE signed with the release certificate to get the two values for the `.env`:

```powershell
$sig = Get-AuthenticodeSignature .\artifacts\installer\BetterWindowsConfig-<version>-win-x64-setup.exe
$sig.SignerCertificate.GetNameInfo([System.Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false)
$sig.SignerCertificate.Subject
```

The first line is `AZURE_ARTIFACT_SIGNING_PUBLISHER`, and the second is `AZURE_ARTIFACT_SIGNING_PUBLISHER_DN`.

### Build and check

```powershell
npm run installer:x64        # signs, builds, signs the setup EXE, then verifies everything
node scripts/artifact-signing-selftest.js   # offline checks of the signing scripts (no Azure needed)
```

Verify one file by hand: `powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/verify-windows-authenticode.ps1 -Files <path>`.

## What remains

- The `0.4.2` stable run on the release VM (runbook above), with a real `gh` login.

### Decided

The owner decided these two points on 2026-12-25, for 0.4.2.

- No lock files for the NuGet packages. The package versions are fixed in
  `Directory.Packages.props`, but the packages those need are chosen at restore time, and nothing records their hashes.
  - With lock files (`RestorePackagesWithLockFile`, and `--locked-mode` in the release build), a release proves its exact
    packages, and a changed package on the server fails the build.
  - The cost: one `packages.lock.json` for each project, a change in each of them for every package or SDK update, and
    entries for both architectures and both flavors, so a restore for one of them can report a difference.
  - The notices file of each installer lists the packages that ship, with their versions. If the hashes are wanted
    later, make lock files a change of their own.
- The installer E2E accepts only a plain `X.Y.Z` version and stops with an error on a prerelease version. Releases
  are stable only. Change this before a first beta.
