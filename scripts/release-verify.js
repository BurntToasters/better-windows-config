#!/usr/bin/env node
/**
 * Verifies that a GitHub draft release holds the exact signed artifact from the local D5 run.
 * Default is a dry run: it prints the gh api commands and verifies the local artifact only.
 *
 * --apply reads the draft inventory and downloads every required asset through gh, then
 * re-validates the downloaded manifest, signature, sizes, and hashes. No publish.
 */
import path from "node:path";

import { EXIT, printRefusals, refuse, relativeTo, runScript, sha256FileStream, writeJson } from "./lib/cli.js";
import {
  assetByName,
  createTempDirectory,
  displayGh,
  downloadAssetToFile,
  ghDownloadAssetArgs,
  ghGetReleaseArgs,
  ghListReleasesArgs,
  ghMatchingTagsArgs,
  listReleases,
  removeDirectory,
  resolveTag,
  runGhStep,
  selectRelease,
  tagProblem,
} from "./lib/github-release.js";
import {
  expectedAssetNames,
  loadReleaseBundle,
  unexpectedAssets,
  uploadAssetPaths,
  verifyUploadInventory,
} from "./lib/release-bundle.js";
import {
  inventoryOptions,
  loadFrozenInventory,
  parseReleaseOptions,
  prepareReleaseContext,
  releaseMismatch,
} from "./lib/release-context.js";
import { readTrustedKeysFile } from "./lib/trusted-keys.js";

const SCRIPT = "scripts/release-verify.js";

function printHelp() {
  console.log(`Usage:
  node ${SCRIPT} [options] [--dry-run | --apply]

Verifies the local D5 artifact and, with --apply, the matching GitHub draft assets.

Options:
  --version <semver>       Default package.json.
  --channel <stable|beta>  Default from the version.
  --dir <path>             D5 artifact directory. Default artifacts/release/<version>.
  --session <path>         Session file. Default artifacts/release/session.json.
  --trusted-key <path>     Public release key. Repeatable. Default: the keys embedded in TrustedKeys.cs.
  --repo <owner/name>      Default GH_REPO, then GH_REPO_OWNER and GH_REPO_NAME, then BurntToasters/better-windows-config.
  --commit <rev>           Default HEAD.
  --root <dir>             Repository root. Default: the checkout this script is in.
  --allow-detached         Allow a detached HEAD contained in the expected branch.
  --allow-published        With --apply: compare the assets of an already published release (rerun of publish).
  --skip-preflight         Dry run only.
  --skip-session           Dry run only.
  --max-age-hours <n>      A shorter session limit than the one stored in the session.
  --json                   Print one JSON line.
  --help                   Show this help.

Exit codes: 0 verified or plan printed, 1 refused, 2 usage, 3 missing input,
4 gh failed. No gh process runs unless --apply is given.`);
}

function parseOptions(argv) {
  const options = parseReleaseOptions(argv, { flags: ["allow-published"] });
  // Set by release-publish.js on a rerun: the published release's assets are compared, not refused.
  return options.help ? options : { ...options, allowPublished: options.parsed.has("allow-published") };
}

function verificationCommands(context) {
  if (!context.repo) return [];
  const commands = [
    ghListReleasesArgs(context.repo),
    ghGetReleaseArgs(context.repo, "<draft-id>"),
    ghMatchingTagsArgs(context.repo, context.tag),
  ];
  const assets = context.uploadInventory?.inventory.assets.map((entry) => entry.name) ??
    (context.bundle ? expectedAssetNames(context.bundle) : []);
  for (const asset of assets) {
    commands.push(ghDownloadAssetArgs(context.repo, "<asset-id>"));
  }
  return commands;
}

function printPlan(context) {
  console.log(`${SCRIPT}: DRY RUN, no gh process started`);
  console.log(`  tag: ${context.tag}`);
  console.log(`  repo: ${context.repo.slug}`);
  console.log(`  artifact: ${relativeTo(context.root, context.dir)}`);
  for (const warning of context.warnings) {
    console.log(`  WARNING [${warning.reason}]: ${warning.detail}`);
  }
  console.log("verify plan:");
  for (const command of verificationCommands(context)) {
    console.log(`  ${displayGh(command)}`);
  }
  console.log("  # the script writes each asset stream to a temporary folder, then re-validates it");
}

async function applyVerify(context, options) {
  const localInventory = await verifyUploadInventory(context.bundle, context.uploadInventory?.inventory, inventoryOptions(context));
  if (!localInventory.ok) {
    for (const error of localInventory.errors) console.error(`${SCRIPT}: REFUSED [${error.reason}]: ${error.detail}`);
    return EXIT.REFUSED;
  }
  const releases = listReleases(context.repo, { cwd: context.root });
  const selected = selectRelease(releases, context.tag);
  if (!selected.ok) {
    console.error(`${SCRIPT}: REFUSED [${selected.reason}]: ${selected.detail}`);
    return EXIT.REFUSED;
  }
  if (selected.kind === "none") {
    console.error(`${SCRIPT}: REFUSED [draft-missing]: no draft exists for ${context.tag}`);
    return EXIT.REFUSED;
  }
  if (selected.kind === "published" && !options.allowPublished) {
    console.error(`${SCRIPT}: REFUSED [already-published]: ${context.tag} is published, not a draft`);
    return EXIT.REFUSED;
  }

  const release = selected.release;
  const mismatch = releaseMismatch(release, context, selected.kind);
  if (mismatch) return refuse(SCRIPT, mismatch);
  const tagMismatch = tagProblem(resolveTag(context.repo, context.tag, { cwd: context.root }), {
    tag: context.tag,
    commit: context.commit,
    required: selected.kind === "published",
  });
  if (tagMismatch) return refuse(SCRIPT, tagMismatch);

  const filesByName = new Map(uploadAssetPaths(context.bundle).map((file) => [path.basename(file), file]));
  const expected = context.uploadInventory.inventory.assets.map((entry) => ({
    ...entry,
    file: filesByName.get(entry.name),
  }));
  const unmapped = expected.filter((entry) => !entry.file);
  if (unmapped.length > 0) {
    for (const entry of unmapped) console.error(`${SCRIPT}: REFUSED [asset-inventory-invalid]: no local file path for ${entry.name}`);
    return EXIT.REFUSED;
  }
  const missing = expected.filter((entry) => !assetByName(release, entry.name));
  if (missing.length > 0) {
    for (const entry of missing) {
      console.error(`${SCRIPT}: REFUSED [asset-missing]: draft has no ${entry.name}`);
    }
    return EXIT.REFUSED;
  }

  // An asset outside the expected set is refused (release.md LF1), such as a stray old-name feed file.
  const unexpected = unexpectedAssets(release, expected.map((entry) => entry.name));
  if (unexpected.length > 0) {
    for (const asset of unexpected) {
      console.error(`${SCRIPT}: REFUSED [asset-unexpected]: the release holds ${asset?.name ?? "(unnamed)"}, which is not part of this bundle`);
    }
    return EXIT.REFUSED;
  }

  const errors = [];
  for (const entry of expected) {
    const asset = assetByName(release, entry.name);
    if (typeof asset.size !== "number" || asset.size !== entry.size) {
      errors.push({
        reason: "asset-size-mismatch",
        detail: `${entry.name}: draft is ${asset.size ?? "unknown"} bytes, inventory is ${entry.size}`,
      });
    }
    if (asset.state !== "uploaded") {
      errors.push({ reason: "asset-incomplete", detail: `${entry.name}: draft asset state is ${asset.state ?? "unknown"}` });
    }
    if (typeof asset.digest === "string" && asset.digest.startsWith("sha256:") && asset.digest.slice(7) !== entry.sha256) {
      errors.push({ reason: "asset-hash-mismatch", detail: `${entry.name}: draft metadata digest does not match the frozen inventory` });
    }
  }
  if (errors.length > 0) {
    printRefusals("release-verify", errors);
    return EXIT.REFUSED;
  }

  const temporary = createTempDirectory("bwc-draft-verify-");
  try {
    for (const entry of expected) {
      const asset = assetByName(release, entry.name);
      const destination = path.join(temporary, entry.name);
      const args = ghDownloadAssetArgs(context.repo, asset.id);
      console.log(`release-verify: running ${displayGh(args)}  # ${entry.name}`);
      await downloadAssetToFile(args, destination);
      const remoteHash = await sha256FileStream(destination);
      const localHash = await sha256FileStream(entry.file);
      if (remoteHash !== entry.sha256 || localHash !== entry.sha256) {
        errors.push({
          reason: "asset-hash-mismatch",
          detail: `${entry.name}: draft SHA-256 ${remoteHash}, local ${localHash}, inventory ${entry.sha256}`,
        });
      }
    }
    if (errors.length > 0) {
      printRefusals("release-verify", errors);
      return EXIT.REFUSED;
    }

    const afterDownload = await verifyUploadInventory(context.bundle, context.uploadInventory.inventory, inventoryOptions(context));
    if (!afterDownload.ok) {
      for (const error of afterDownload.errors) console.error(`${SCRIPT}: REFUSED [${error.reason}]: ${error.detail}`);
      return EXIT.REFUSED;
    }

    const embedded = readTrustedKeysFile(context.root);
    const downloaded = await loadReleaseBundle({
      dir: temporary,
      version: context.version,
      channel: context.channel,
      trustedKeys: context.trustedKeys,
      embeddedKeys: embedded.ok ? embedded.embedded : undefined,
      requireArches: ["win-x64", "win-arm64"],
    });
    if (!downloaded.ok) {
      printRefusals("release-verify", downloaded.errors);
      writeJson(path.join(context.dir, "draft-verification.json"), {
        schema: 1,
        tool: SCRIPT,
        ok: false,
        tag: context.tag,
        version: context.version,
        channel: context.channel,
        commit: context.commit,
        releaseId: release.id,
        errors: downloaded.errors,
        checks: downloaded.checks,
        completedUtc: new Date().toISOString(),
      });
      return EXIT.REFUSED;
    }

    writeJson(path.join(context.dir, "draft-verification.json"), {
      schema: 1,
      tool: SCRIPT,
      ok: true,
      tag: context.tag,
      version: context.version,
      channel: context.channel,
      commit: context.commit,
      releaseId: release.id,
      assets: expected.map((entry) => assetByName(release, entry.name)?.name),
      checks: downloaded.checks,
      completedUtc: new Date().toISOString(),
    });
    console.log(
      `release-verify: PASS ${selected.kind} ${context.tag} id ${release.id} (${expected.length} assets, ` +
        `HEAD ${String(context.commit).slice(0, 12)})`,
    );
    return EXIT.OK;
  } finally {
    removeDirectory(temporary);
  }
}

async function run(options) {
  const context = await prepareReleaseContext({
    ...options,
    requireSession: options.apply,
    allowTestKey: !options.apply,
  });

  if (options.apply && context.errors.length === 0) {
    await loadFrozenInventory(context);
  }

  if (options.json && !options.apply) {
    console.log(
      JSON.stringify({
        schema: 1,
        tool: SCRIPT,
        ok: context.ok,
        apply: false,
        version: context.version,
        channel: context.channel,
        tag: context.tag,
        repo: context.repo?.slug ?? null,
        artifactDir: context.dir,
        errors: context.errors,
        warnings: context.warnings,
        commands: verificationCommands(context),
      }),
    );
  }

  if (!options.apply) {
    if (context.errors.length > 0) {
      printRefusals("release-verify", context.errors);
    }
    if (!options.json && context.repo) {
      printPlan(context);
    }
    return context.ok ? EXIT.OK : EXIT.REFUSED;
  }

  if (context.errors.length > 0) {
    printRefusals("release-verify", context.errors);
    return EXIT.REFUSED;
  }
  if (!context.repo) {
    console.error(`${SCRIPT}: REFUSED [repo-invalid]: no GitHub repository was resolved`);
    return EXIT.USAGE;
  }

  return runGhStep(SCRIPT, () => applyVerify(context, options));
}

process.exitCode = await runScript({
  script: SCRIPT,
  argv: process.argv.slice(2),
  parse: parseOptions,
  help: printHelp,
  run,
});
