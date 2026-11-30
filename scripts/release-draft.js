#!/usr/bin/env node
/**
 * Creates or reuses one GitHub draft release. Default is a dry run: it validates the
 * local artifact and prints the exact gh api commands without starting gh.
 *
 * --apply creates a draft only. It never publishes.
 *
 * --discard-draft deletes the draft release for the tag, then the local upload inventory and draft-result.json.
 * It never deletes a published release or a git tag, and it runs without a session, preflight or bundle check.
 */
import fs from "node:fs";
import path from "node:path";

import {
  EXIT,
  describeError,
  parseArguments,
  printRefusals,
  relativeTo,
  repoRootFrom,
  sha256FileStream,
  writeJson,
} from "./lib/cli.js";
import {
  assetByName,
  assetBytesMatch,
  createTempDirectory,
  discardDraftRelease,
  displayGh,
  downloadAssetToFile,
  draftBody,
  ghCreateReleaseArgs,
  ghDeleteReleaseArgs,
  ghDownloadAssetArgs,
  ghEditReleaseArgs,
  ghGetReleaseArgs,
  ghListReleasesArgs,
  ghUploadAssetArgs,
  ghDeleteAssetArgs,
  getRelease,
  listReleases,
  removeDirectory,
  resolveRepo,
  runGhJson,
  selectRelease,
  ghRequestDir,
  tagForVersion,
  writeGhBody,
} from "./lib/github-release.js";
import {
  captureUploadInventory,
  expectedAssetNames,
  readUploadInventory,
  unexpectedAssets,
  uploadAssetPaths,
  uploadInventoryPathForDir,
  verifyUploadInventory,
  writeUploadInventory,
} from "./lib/release-bundle.js";
import { artifactDirectory, prepareReleaseContext } from "./lib/release-context.js";
import { git, readPackageVersion } from "./lib/release-policy.js";
import { channelForVersion, tryParseSemVer } from "./lib/semver.js";
import { stableReleaseOverrideProblems } from "./release-policy.js";

const SCRIPT = "scripts/release-draft.js";

/** Upload-run flags that --discard-draft refuses (discard-draft-combined). */
const DISCARD_CONFLICTS = [
  "replace-assets",
  "commit",
  "trusted-key",
  "allow-detached",
  "skip-preflight",
  "skip-session",
  "allow-test-key",
  "max-age-hours",
];

function printHelp() {
  console.log(`Usage:
  node ${SCRIPT} [options] [--dry-run | --apply]

Creates or reuses the single draft release for one version. The default is a dry run.

Options:
  --version <semver>       Default package.json.
  --channel <stable|beta>  Default from the version.
  --dir <path>             D5 artifact directory. Default artifacts/release/<version>.
  --session <path>         Session file. Default artifacts/release/session.json.
  --trusted-key <path>     Public release key. Repeatable.
  --repo <owner/name>      Default GH_REPO, then GH_REPO_OWNER and GH_REPO_NAME, then BurntToasters/better-windows-config.
  --root <dir>             Repository root. Default: the checkout this script is in.
  --commit <rev>           Default HEAD. Any other commit is refused (session-commit-mismatch).
  --replace-assets         Delete an existing same-name asset before upload.
  --allow-detached         Allow a detached HEAD contained in the expected branch.
  --skip-preflight         Dry run only. Print the plan without preflight checks.
  --skip-session           Dry run only. Print the plan without a session.
  --allow-test-key         Dry run only. Accept a DRY-RUN TEST KEY.
  --max-age-hours <n>      Session limit. Default 24.
  --discard-draft          Delete the draft release for the tag, then <channel>-upload-inventory.json and
                           draft-result.json in the artifact folder. Stable and beta. Refuses a published
                           release (draft-published) and upload flags (discard-draft-combined).
  --json                   Print one JSON line.
  --help                   Show this help.

Exit codes: 0 plan printed or draft created, 1 refused, 2 usage, 3 missing input,
4 gh failed. No gh process runs unless --apply is given.`);
}

function parseOptions(argv) {
  const parsed = parseArguments(argv, {
    values: [
      "root",
      "version",
      "channel",
      "dir",
      "session",
      { name: "trusted-key", multi: true },
      "repo",
      "commit",
      "max-age-hours",
    ],
    flags: [
      "apply",
      "dry-run",
      "skip-preflight",
      "skip-session",
      "allow-test-key",
      "replace-assets",
      "allow-detached",
      "discard-draft",
      "json",
      "help",
    ],
  });
  if (parsed.has("help")) return { help: true };
  if (parsed.positionals.length > 0) throw new Error(`unexpected argument: ${parsed.positionals[0]}`);
  const apply = parsed.has("apply");
  if (apply && parsed.has("dry-run")) throw new Error("--apply and --dry-run cannot be combined");
  if (apply && parsed.has("skip-preflight")) throw new Error("--skip-preflight is dry-run only");
  if (apply && parsed.has("skip-session")) throw new Error("--skip-session is dry-run only");
  if (apply && parsed.has("allow-test-key")) throw new Error("--allow-test-key is dry-run only");
  const channel = parsed.get("channel");
  if (channel !== undefined && channel !== "stable" && channel !== "beta") {
    throw new Error("--channel must be stable or beta");
  }
  const maxAgeHours = parsed.get("max-age-hours");
  if (maxAgeHours !== undefined && (!Number.isFinite(Number(maxAgeHours)) || Number(maxAgeHours) <= 0)) {
    throw new Error("--max-age-hours must be a positive number");
  }
  return {
    root: parsed.get("root"),
    version: parsed.get("version"),
    channel,
    dir: parsed.get("dir"),
    session: parsed.get("session"),
    trustedKeys: parsed.all("trusted-key"),
    repo: parsed.get("repo"),
    commit: parsed.get("commit"),
    maxAgeHours: maxAgeHours === undefined ? 24 : Number(maxAgeHours),
    apply,
    skipPreflight: parsed.has("skip-preflight"),
    skipSession: parsed.has("skip-session"),
    allowTestKey: parsed.has("allow-test-key"),
    replaceAssets: parsed.has("replace-assets"),
    allowDetached: parsed.has("allow-detached"),
    discardDraft: parsed.has("discard-draft"),
    discardConflicts: DISCARD_CONFLICTS.filter((flag) => parsed.has(flag)),
    json: parsed.has("json"),
  };
}

/** SHA-256 of a draft asset's bytes, from a fresh download into a temporary folder. */
async function downloadedSha256(context, asset) {
  const temporary = createTempDirectory("bwc-draft-compare-");
  try {
    const destination = path.join(temporary, "asset");
    await downloadAssetToFile(ghDownloadAssetArgs(context.repo, asset.id), destination);
    return await sha256FileStream(destination);
  } finally {
    removeDirectory(temporary);
  }
}

function resolveCommitish(root, value) {
  if (typeof value !== "string" || value.length === 0) return null;
  if (/^[0-9a-f]{40}$/i.test(value)) return value.toLowerCase();
  const resolved = git(root, ["rev-parse", `${value}^{commit}`], { allowFailure: true });
  return resolved && /^[0-9a-f]{40}$/i.test(resolved) ? resolved.toLowerCase() : null;
}

/**
 * The public release assets: the manifest and the installers, each one's .minisig and .sig beside it when present,
 * and the GPG .asc of every one of those (written by release:sign:gpg). Internal files such as assembly.json and
 * the dry-run reports are never uploaded.
 */
function uniqueAssetPaths(bundle) {
  return uploadAssetPaths(bundle);
}

function commandsForPlan(context, options, bodyFiles) {
  if (!context.repo) {
    return { list: [], create: [], edit: [], upload: [] };
  }
  const assetPaths = context.bundle ? uniqueAssetPaths(context.bundle) : [];
  return {
    list: ghListReleasesArgs(context.repo),
    create: ghCreateReleaseArgs(context.repo, bodyFiles.create),
    edit: ghEditReleaseArgs(context.repo, "<draft-id>", bodyFiles.edit),
    upload: assetPaths.map((file) => ghUploadAssetArgs(context.repo, { id: "<draft-id>" }, file)),
  };
}

function printPlan(context, commands, options) {
  console.log(`${SCRIPT}: DRY RUN, no gh process started`);
  console.log(`  tag: ${context.tag}`);
  console.log(`  repo: ${context.repo.slug}`);
  console.log(`  artifact: ${relativeTo(context.root, context.dir)}`);
  console.log(`  commit: ${context.commit ?? "(unresolved)"}`);
  console.log(`  prerelease: ${context.prerelease}`);
  for (const warning of context.warnings) {
    console.log(`  WARNING [${warning.reason}]: ${warning.detail}`);
  }
  console.log("draft plan:");
  console.log(`  ${displayGh(commands.list)}`);
  console.log("  # if no draft exists:");
  console.log(`  ${displayGh(commands.create)}`);
  console.log("  # if a draft exists, patch it by id:");
  console.log(`  ${displayGh(commands.edit)}`);
  console.log("  # upload only assets that are missing or have another size:");
  for (const upload of commands.upload) {
    console.log(`  ${displayGh(upload)}`);
  }
  if (options.replaceAssets) {
    console.log("  # --replace-assets also deletes a same-name asset before upload");
    for (const assetPath of uniqueAssetPaths(context.bundle)) {
      console.log(`  ${displayGh(ghDeleteAssetArgs(context.repo, "<asset-id>"))}  # ${path.basename(assetPath)}`);
    }
  }
}

async function applyDraft(context, options, bodyFiles) {
  const inventoryOptions = { version: context.version, channel: context.channel, tag: context.tag };
  const startingInventory = await verifyUploadInventory(context.bundle, context.uploadInventory?.inventory, inventoryOptions);
  if (!startingInventory.ok) {
    for (const error of startingInventory.errors) console.error(`${SCRIPT}: REFUSED [${error.reason}]: ${error.detail}`);
    return EXIT.REFUSED;
  }
  const attempts = 2;
  for (let attempt = 1; attempt <= attempts; attempt += 1) {
    const releases = listReleases(context.repo, { cwd: context.root });
    const selected = selectRelease(releases, context.tag);
    if (!selected.ok) {
      console.error(`${SCRIPT}: REFUSED [${selected.reason}]: ${selected.detail}`);
      return EXIT.REFUSED;
    }

    let release = selected.release;
    if (selected.kind === "published") {
      console.error(`${SCRIPT}: REFUSED [already-published]: ${context.tag} is already published`);
      return EXIT.REFUSED;
    }

    if (selected.kind === "draft") {
      const target = resolveCommitish(context.root, release.target_commitish);
      if (target !== context.commit) {
        console.error(
          `${SCRIPT}: REFUSED [draft-target-mismatch]: draft targets ${release.target_commitish ?? "(unknown)"}, ` +
            `not HEAD ${context.commit}`,
        );
        return EXIT.REFUSED;
      }
      if (Boolean(release.prerelease) !== context.prerelease) {
        console.error(
          `${SCRIPT}: REFUSED [prerelease-mismatch]: draft prerelease=${release.prerelease}, expected ${context.prerelease}`,
        );
        return EXIT.REFUSED;
      }
      const editArgs = ghEditReleaseArgs(context.repo, release.id, bodyFiles.edit);
      console.log(`release-draft: running ${displayGh(editArgs)}`);
      release = runGhJson(editArgs, { cwd: context.root });
      console.log(`release-draft: reused draft ${release.id} (${context.tag})`);
    } else {
      const createArgs = ghCreateReleaseArgs(context.repo, bodyFiles.create);
      console.log(`release-draft: running ${displayGh(createArgs)}`);
      try {
        release = runGhJson(createArgs, { cwd: context.root });
        console.log(`release-draft: created draft ${release.id} (${context.tag})`);
      } catch (error) {
        if (attempt < attempts && /422|already_exists|already exists/i.test(String(error.message))) {
          console.log("release-draft: create raced another run; re-reading the draft list");
          continue;
        }
        throw error;
      }
    }

    const fresh = getRelease(context.repo, release.id, { cwd: context.root });
    // An asset outside the bundle (a stray file from an earlier run, for one) is refused and left for the user.
    const unexpected = unexpectedAssets(fresh, expectedAssetNames(context.bundle));
    if (unexpected.length > 0) {
      for (const asset of unexpected) {
        console.error(`${SCRIPT}: REFUSED [asset-unexpected]: the draft holds ${asset?.name ?? "(unnamed)"}, which is not part of this bundle`);
      }
      console.error("release-draft: remove those assets from the draft by hand, then run the step again.");
      return EXIT.REFUSED;
    }

    const assetPaths = uniqueAssetPaths(context.bundle);
    const frozenByName = new Map(context.uploadInventory.inventory.assets.map((asset) => [asset.name, asset]));
    const localByName = new Map();
    for (const assetPath of assetPaths) {
      const frozen = frozenByName.get(path.basename(assetPath));
      if (!frozen) {
        console.error(`${SCRIPT}: REFUSED [asset-inventory-invalid]: ${path.basename(assetPath)} is absent from the frozen inventory`);
        return EXIT.REFUSED;
      }
      localByName.set(path.basename(assetPath), {
        path: assetPath,
        size: frozen.size,
        sha256: frozen.sha256,
      });
    }
    const conflicts = [];
    const existingByName = new Map(
      (fresh.assets ?? []).map((asset) => [asset.name, asset]),
    );

    for (const assetPath of assetPaths) {
      const name = path.basename(assetPath);
      const local = localByName.get(name);
      const existing = existingByName.get(name) ?? assetByName(fresh, name);
      if (!existing) continue;
      const removeAsset = () => {
        const deleteArgs = ghDeleteAssetArgs(context.repo, existing.id);
        console.log(`release-draft: running ${displayGh(deleteArgs)}  # ${name}`);
        runGhJson(deleteArgs, { cwd: context.root });
        existingByName.delete(name);
      };
      // A draft asset whose upload never finished cannot be downloaded. It is broken, not a SHA-256 mismatch.
      if (existing.state !== "uploaded") {
        if (!options.replaceAssets) {
          conflicts.push({
            name,
            reason: "asset-incomplete",
            detail: `draft asset state is ${existing.state ?? "unknown"}, not uploaded`,
          });
          continue;
        }
        removeAsset();
        continue;
      }
      // --replace-assets deletes the same-name asset and uploads the local file. The old bytes are not downloaded.
      if (options.replaceAssets) {
        removeAsset();
        continue;
      }
      // Compared by the SHA-256 of the downloaded draft asset. Size alone never decides a match.
      const remoteSha256 = await downloadedSha256(context, existing);
      const sameBytes = assetBytesMatch({ remoteSha256, localSha256: local.sha256 });
      if (sameBytes) {
        console.log(`release-draft: asset ${name} already matches (SHA-256); skipping`);
        continue;
      }
      conflicts.push({
        name,
        reason: "asset-conflict",
        detail: `existing asset SHA-256 ${remoteSha256 ?? "unknown"} differs from local ${local.sha256}`,
      });
    }

    if (conflicts.length > 0) {
      for (const conflict of conflicts) {
        console.error(`${SCRIPT}: REFUSED [${conflict.reason}]: ${conflict.name}: ${conflict.detail}`);
      }
      console.error("release-draft: pass --replace-assets to delete and re-upload those assets.");
      return EXIT.REFUSED;
    }

    const finalInventory = await verifyUploadInventory(context.bundle, context.uploadInventory.inventory, inventoryOptions);
    if (!finalInventory.ok) {
      for (const error of finalInventory.errors) console.error(`${SCRIPT}: REFUSED [${error.reason}]: ${error.detail}`);
      return EXIT.REFUSED;
    }

    let uploaded = 0;
    for (const assetPath of assetPaths) {
      const name = path.basename(assetPath);
      if (existingByName.has(name)) continue;
      const uploadArgs = ghUploadAssetArgs(context.repo, release, assetPath);
      console.log(`release-draft: running ${displayGh(uploadArgs)}`);
      runGhJson(uploadArgs, { cwd: context.root });
      uploaded += 1;
    }

    const result = {
      schema: 1,
      tool: SCRIPT,
      ok: true,
      tag: context.tag,
      version: context.version,
      channel: context.channel,
      prerelease: context.prerelease,
      commit: context.commit,
      releaseId: release.id,
      htmlUrl: release.html_url ?? null,
      draft: true,
      uploaded,
      assets: assetPaths.map((file) => path.basename(file)),
      inventory: context.uploadInventory.file,
      completedUtc: new Date().toISOString(),
    };
    writeJson(path.join(context.dir, "draft-result.json"), result);
    console.log(
      `release-draft: PASS draft ${context.tag} id ${release.id} (${uploaded} uploaded, ` +
        `${assetPaths.length - uploaded} already present)`,
    );
    return EXIT.OK;
  }

  console.error(`${SCRIPT}: REFUSED [gh-failed]: draft create did not settle after a retry`);
  return EXIT.EXTERNAL;
}

/**
 * --discard-draft. It needs no session, preflight or bundle check, because the draft it removes is often the one
 * whose bundle no longer verifies. A dry run prints the plan and starts no gh process.
 */
function runDiscardDraft(options) {
  const root = path.resolve(options.root ?? repoRootFrom(import.meta.url));
  const errors = options.discardConflicts.map((flag) => ({
    reason: "discard-draft-combined",
    detail: `--discard-draft cannot be combined with --${flag}`,
    exitCode: EXIT.REFUSED,
  }));
  if (errors.length > 0) {
    printRefusals("release-draft", errors);
    return EXIT.REFUSED;
  }

  const version = options.version ?? readPackageVersion(root);
  const semver = tryParseSemVer(version);
  if (!semver) {
    errors.push({ reason: "version-invalid", detail: `release version is not SemVer: ${version}`, exitCode: EXIT.USAGE });
  }
  const derivedChannel = semver ? channelForVersion(version) : null;
  if (semver && options.channel && options.channel !== derivedChannel) {
    errors.push({
      reason: "channel-mismatch",
      detail: `version ${version} is ${derivedChannel}, not ${options.channel}`,
      exitCode: EXIT.REFUSED,
    });
  }
  const channel = options.channel ?? derivedChannel;
  if (channel !== "stable" && channel !== "beta") {
    errors.push({ reason: "channel-invalid", detail: `no supported channel for ${version}`, exitCode: EXIT.REFUSED });
  }
  let repo = null;
  try {
    repo = resolveRepo(options.repo);
  } catch (error) {
    errors.push({ reason: "repo-invalid", detail: describeError(error), exitCode: EXIT.USAGE });
  }
  if (options.apply && semver) {
    for (const problem of stableReleaseOverrideProblems(process.env, version)) {
      errors.push({ reason: "stable-override", detail: problem, exitCode: EXIT.REFUSED });
    }
  }
  if (errors.length > 0) {
    printRefusals("release-draft", errors);
    return errors.some((error) => error.exitCode === EXIT.USAGE) ? EXIT.USAGE : EXIT.REFUSED;
  }

  const tag = tagForVersion(version);
  const dir = options.dir ? path.resolve(root, options.dir) : artifactDirectory(root, version, channel);
  // The same two files the draft writes, found by the helpers the draft uses.
  const localFiles = [uploadInventoryPathForDir(dir), path.join(dir, "draft-result.json")];

  if (!options.apply) {
    console.log(`${SCRIPT}: DRY RUN, no gh process started`);
    console.log(`  tag: ${tag}`);
    console.log(`  repo: ${repo.slug}`);
    console.log(`  channel: ${channel}`);
    console.log(`  artifact: ${relativeTo(root, dir)}`);
    console.log("discard plan:");
    console.log(`  ${displayGh(ghListReleasesArgs(repo))}`);
    console.log("  # if a draft exists for the tag, delete it by id (a published release is refused, nothing is deleted):");
    console.log(`  ${displayGh(ghDeleteReleaseArgs(repo, "<draft-id>"))}`);
    console.log("  # then remove each local file that exists (a missing file is skipped):");
    for (const file of localFiles) {
      console.log(`  ${relativeTo(root, file)}`);
    }
    return EXIT.OK;
  }

  const outcome = discardDraftRelease({ repo, tag, localFiles, cwd: root });
  if (!outcome.ok) {
    console.error(`${SCRIPT}: REFUSED [${outcome.reason}]: ${outcome.detail}`);
    return outcome.exitCode;
  }
  if (outcome.deletedReleaseId === null) {
    console.log(`release-draft: no draft release exists for ${tag}`);
  } else {
    console.log(`release-draft: deleted draft ${outcome.deletedReleaseId} (${tag})`);
  }
  for (const file of outcome.removed) {
    console.log(`release-draft: removed ${relativeTo(root, file)}`);
  }
  for (const file of outcome.absent) {
    console.log(`release-draft: ${relativeTo(root, file)} is absent; nothing to remove`);
  }
  console.log(`release-draft: PASS discarded ${tag} (${outcome.removed.length} local file(s) removed)`);
  return EXIT.OK;
}

async function run(options) {
  if (options.discardDraft) return runDiscardDraft(options);
  const context = await prepareReleaseContext({
    ...options,
    requireSession: true,
  });

  // A stable release never replaces an uploaded asset, even when the flag is given explicitly.
  if (options.apply && options.replaceAssets && context.channel === "stable") {
    context.errors.push({
      reason: "asset-replace-stable",
      detail: "--replace-assets is refused for a stable release",
      exitCode: EXIT.REFUSED,
    });
  }

  if (!context.repo) {
    printRefusals("release-draft", context.errors);
    return EXIT.USAGE;
  }

  if (options.apply && context.errors.length === 0) {
    const inventoryOptions = { version: context.version, channel: context.channel, tag: context.tag };
    const captured = await captureUploadInventory(context.bundle, inventoryOptions);
    if (!captured.ok) {
      context.errors.push(...captured.errors.map((error) => ({ ...error, exitCode: EXIT.REFUSED })));
    } else {
      const saved = readUploadInventory(context.bundle);
      if (saved.exists) {
        if (saved.errors.length > 0) {
          context.errors.push(...saved.errors.map((error) => ({ ...error, exitCode: EXIT.REFUSED })));
        } else {
          const verified = await verifyUploadInventory(context.bundle, saved.inventory, inventoryOptions);
          if (!verified.ok) {
            context.errors.push(...verified.errors.map((error) => ({ ...error, exitCode: EXIT.REFUSED })));
          } else {
            context.uploadInventory = { file: saved.file, inventory: saved.inventory };
          }
        }
      } else {
        try {
          const file = writeUploadInventory(context.bundle, captured.inventory);
          context.uploadInventory = { file, inventory: captured.inventory };
        } catch (error) {
          context.errors.push({
            reason: "asset-inventory-write-failed",
            detail: `could not freeze the upload inventory: ${error instanceof Error ? error.message : String(error)}`,
            exitCode: EXIT.REFUSED,
          });
        }
      }
    }
  }

  fs.mkdirSync(context.dir, { recursive: true });
  const bodyFiles = {
    create: writeGhBody(
      path.join(ghRequestDir(context.dir), "create-draft.json"),
      draftBody({
        tag: context.tag,
        version: context.version,
        commit: context.commit,
        notesBody: context.notes,
        prerelease: context.prerelease,
      }),
    ),
    edit: writeGhBody(
      path.join(ghRequestDir(context.dir), "edit-draft.json"),
      draftBody({
        tag: context.tag,
        version: context.version,
        commit: context.commit,
        notesBody: context.notes,
        prerelease: context.prerelease,
      }),
    ),
  };
  fs.writeFileSync(path.join(context.dir, "release-notes.md"), `${context.notes}\n`, "utf8");

  const commands = commandsForPlan(context, options, bodyFiles);
  if (options.json) {
    console.log(
      JSON.stringify({
        schema: 1,
        tool: SCRIPT,
        ok: context.ok,
        apply: options.apply,
        version: context.version,
        channel: context.channel,
        tag: context.tag,
        repo: context.repo?.slug ?? null,
        artifactDir: context.dir,
        errors: context.errors,
        warnings: context.warnings,
        commands: options.apply
          ? null
          : {
              list: commands.list,
              create: commands.create,
              edit: commands.edit,
              upload: commands.upload,
            },
      }),
    );
  }

  if (!options.apply) {
    if (context.errors.length > 0) {
      printRefusals("release-draft", context.errors);
    }
    if (!options.json) {
      printPlan(context, commands, options);
    }
    return context.ok ? EXIT.OK : EXIT.REFUSED;
  }

  if (context.errors.length > 0) {
    printRefusals("release-draft", context.errors);
    return EXIT.REFUSED;
  }

  try {
    return await applyDraft(context, options, bodyFiles);
  } catch (error) {
    const reason = error?.reason ?? "gh-failed";
    const exitCode = error?.exitCode ?? EXIT.EXTERNAL;
    console.error(`${SCRIPT}: REFUSED [${reason}]: ${describeError(error)}`);
    return exitCode;
  }
}

async function main(argv = process.argv.slice(2)) {
  let options;
  try {
    options = parseOptions(argv);
  } catch (error) {
    console.error(`${SCRIPT}: ${describeError(error)}`);
    console.error(`Try: node ${SCRIPT} --help`);
    return EXIT.USAGE;
  }
  if (options.help) {
    printHelp();
    return EXIT.OK;
  }
  return run(options);
}

process.exitCode = await main();
