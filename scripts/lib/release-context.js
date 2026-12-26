import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

import { EXIT, parseArguments } from "./cli.js";
import { draftTargetCommit, isPrereleaseVersion, resolveRepo, tagForVersion } from "./github-release.js";
import { loadReleaseBundle, readUploadInventory, verifyUploadInventory } from "./release-bundle.js";
import {
  currentCommit,
  embeddedReleaseKeys,
  git,
  readChangelogSection,
  readPackageVersion,
  runPreflight,
  sessionPath,
  verifySessionFile,
} from "./release-policy.js";
import { stableReleaseOverrideProblems, stableRepositoryProblem } from "../release-policy.js";
import { readTrustedKeysFile } from "./trusted-keys.js";
import { channelForVersion, tryParseSemVer } from "./semver.js";

const DEFAULT_MANIFEST_HOURS = 24;
const DEFAULT_ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..");

/** One manifest per channel: artifacts/release/<version>/<channel>/. */
export function artifactDirectory(root, version, channel) {
  return path.join(root, "artifacts", "release", version, channel);
}

function resolveUnder(root, value) {
  return value ? path.resolve(root, value) : null;
}

/**
 * Resolves --commit to a full SHA. Without --commit the commit is HEAD. A resolved commit that is
 * not HEAD is returned as-is and refused by the caller, so a release never targets another tree.
 */
function resolveCommit(root, value) {
  if (!value) return currentCommit(root);
  if (/^[0-9a-f]{40}$/i.test(value)) return value.toLowerCase();
  const resolved = git(root, ["rev-parse", `${value}^{commit}`], { allowFailure: true });
  if (!resolved || !/^[0-9a-f]{40}$/i.test(resolved)) {
    return null;
  }
  return resolved.toLowerCase();
}

/**
 * The refusals of a run with --apply that the environment and --repo cause for a stable version. A beta may use another
 * repository.
 */
export function stableOverrideErrors(version, repo) {
  const problems = stableReleaseOverrideProblems(process.env, version);
  const target = repo ? stableRepositoryProblem(repo, version) : null;
  if (target) problems.push(target);
  return problems.map((detail) => ({ reason: "stable-override", detail, exitCode: EXIT.REFUSED }));
}

/** The installer entries of a manifest whose URL is not the download address of that file in this release. */
function installerUrlErrors(manifest, { repo, tag }) {
  const folder = `https://github.com/${repo.slug}/releases/download/${tag}/`;
  return Object.entries(manifest?.installers ?? {})
    .filter(([, entry]) => {
      const name = String(entry?.url ?? "").split("/").at(-1);
      return !name || entry.url !== `${folder}${name}`;
    })
    .map(([architecture, entry]) => ({
      reason: "installer-url-mismatch",
      detail: `${architecture}: the signed manifest names ${entry?.url ?? "no URL"}, which is not in ${folder}; assemble the bundle again`,
      exitCode: EXIT.REFUSED,
    }));
}

/**
 * The options that draft, verify, and publish share, with the flags of one script added. A plan-only flag together with
 * --apply is a usage error. The result has every shared option and `parsed` for the rest.
 */
export function parseReleaseOptions(argv, { flags = [], planOnly = [] } = {}) {
  const planOnlyFlags = ["skip-preflight", "skip-session", ...planOnly];
  const parsed = parseArguments(argv, {
    values: ["root", "version", "channel", "dir", "session", { name: "trusted-key", multi: true }, "repo", "commit", "max-age-hours"],
    flags: ["apply", "dry-run", ...planOnlyFlags, "allow-detached", ...flags, "json", "help"],
  });
  if (parsed.has("help")) return { help: true };
  if (parsed.positionals.length > 0) throw new Error(`unexpected argument: ${parsed.positionals[0]}`);
  const apply = parsed.has("apply");
  if (apply && parsed.has("dry-run")) throw new Error("--apply and --dry-run cannot be combined");
  for (const flag of planOnlyFlags) {
    if (apply && parsed.has(flag)) throw new Error(`--${flag} is dry-run only`);
  }
  const channel = parsed.get("channel");
  if (channel !== undefined && channel !== "stable" && channel !== "beta") {
    throw new Error("--channel must be stable or beta");
  }
  const maxAgeHours = parsed.get("max-age-hours");
  if (maxAgeHours !== undefined && (!Number.isFinite(Number(maxAgeHours)) || Number(maxAgeHours) <= 0)) {
    throw new Error("--max-age-hours must be a positive number");
  }
  return {
    parsed,
    root: parsed.get("root"),
    version: parsed.get("version"),
    channel,
    dir: parsed.get("dir"),
    session: parsed.get("session"),
    trustedKeys: parsed.all("trusted-key"),
    repo: parsed.get("repo"),
    commit: parsed.get("commit"),
    maxAgeHours: maxAgeHours === undefined ? undefined : Number(maxAgeHours),
    apply,
    skipPreflight: parsed.has("skip-preflight"),
    skipSession: parsed.has("skip-session"),
    allowDetached: parsed.has("allow-detached"),
    json: parsed.has("json"),
  };
}

/** What identifies the release that an upload inventory belongs to. */
export function inventoryOptions(context) {
  return { version: context.version, channel: context.channel, tag: context.tag, commit: context.commit };
}

/**
 * Loads the inventory that release:draft froze and checks every local file against it. It fills context.uploadInventory,
 * or adds the refusals to context.errors.
 */
export async function loadFrozenInventory(context) {
  const refuse = (errors) => context.errors.push(...errors.map((error) => ({ ...error, exitCode: EXIT.REFUSED })));
  const saved = readUploadInventory(context.bundle);
  if (!saved.exists) {
    refuse([{ reason: "asset-inventory-missing", detail: "release:draft has not frozen the upload inventory" }]);
    return;
  }
  if (saved.errors.length > 0) {
    refuse(saved.errors);
    return;
  }
  const verified = await verifyUploadInventory(context.bundle, saved.inventory, inventoryOptions(context));
  if (!verified.ok) refuse(verified.errors);
  else context.uploadInventory = { file: saved.file, inventory: saved.inventory };
}

/** Why a release on GitHub is not the one this checkout describes (its target commit or its channel flag), or null. */
export function releaseMismatch(release, { commit, prerelease }, kind = "draft") {
  const target = draftTargetCommit(release?.target_commitish);
  if (target === null || target !== commit) {
    return {
      reason: "draft-target-mismatch",
      detail: `${kind} release targets ${release?.target_commitish ?? "(unknown)"}, not HEAD ${commit}`,
    };
  }
  if (Boolean(release.prerelease) !== Boolean(prerelease)) {
    return { reason: "prerelease-mismatch", detail: `${kind} prerelease=${release.prerelease}, expected ${Boolean(prerelease)}` };
  }
  return null;
}

/**
 * Shared D7 preparation: version and channel, preflight, session, bundle validation,
 * and the test-key and dry-run-artifact policy. No network. Callers add gh commands
 * only when --apply is set.
 */
export async function prepareReleaseContext(options) {
  const root = path.resolve(options.root ?? DEFAULT_ROOT);
  const errors = [];
  const checks = [];
  const warnings = [];

  let version = options.version ?? readPackageVersion(root);
  const sessionFile = options.session ? resolveUnder(root, options.session) : sessionPath(root);
  // An explicit --trusted-key wins (dry runs and tests). Otherwise the trusted set is the embedded,
  // non-placeholder keys of TrustedKeys.cs. A placeholder list leaves the set empty, and preflight
  // refuses it with a pointer to docs/RELEASE.md.
  let trustedKeySource = "explicit";
  let trustedKeys = [];
  if (options.trustedKeys?.length) {
    trustedKeys = options.trustedKeys.map((value) => {
      const candidate = resolveUnder(root, value);
      return candidate && fs.existsSync(candidate) ? candidate : value;
    });
  } else {
    const embedded = embeddedReleaseKeys(root);
    trustedKeySource = embedded.ok ? "embedded" : "none";
    trustedKeys = embedded.ok ? embedded.keys : [];
  }
  if (!tryParseSemVer(version)) {
    return {
      ok: false,
      errors: [{ reason: "version-invalid", detail: `release version is not SemVer: ${version}`, exitCode: EXIT.USAGE }],
      checks,
      warnings,
      version,
      channel: null,
      tag: null,
      commit: null,
      dir: resolveUnder(root, options.dir),
      session: null,
      sessionFile,
      bundle: null,
      repo: null,
      trustedKeys,
    };
  }

  const channel = options.channel ?? channelForVersion(version);
  if (channel !== "stable" && channel !== "beta") {
    errors.push({ reason: "channel-invalid", detail: `no supported channel for ${version}`, exitCode: EXIT.REFUSED });
  } else if (options.channel && options.channel !== channelForVersion(version)) {
    errors.push({
      reason: "channel-mismatch",
      detail: `version ${version} is ${channelForVersion(version)}, not ${options.channel}`,
      exitCode: EXIT.REFUSED,
    });
  }

  const head = currentCommit(root);
  const commit = resolveCommit(root, options.commit);
  if (!commit) {
    errors.push({ reason: "session-commit-mismatch", detail: `--commit does not resolve to a commit`, exitCode: EXIT.REFUSED });
  } else if (commit !== head) {
    errors.push({
      reason: "session-commit-mismatch",
      detail: `--commit ${commit.slice(0, 12)} is not HEAD ${head.slice(0, 12)}`,
      exitCode: EXIT.REFUSED,
    });
  }

  let repo = null;
  try {
    repo = resolveRepo(options.repo);
  } catch (error) {
    errors.push({ reason: "repo-invalid", detail: error instanceof Error ? error.message : String(error), exitCode: EXIT.USAGE });
  }
  // A stable draft, verify, or publish refuses the beta overrides and non-canonical GitHub targets.
  if (options.apply) errors.push(...stableOverrideErrors(version, repo));

  if (options.skipPreflight) {
    if (options.apply) {
      errors.push({ reason: "preflight-skipped", detail: "--skip-preflight is dry-run only", exitCode: EXIT.USAGE });
    } else {
      warnings.push({ reason: "preflight-skipped", detail: "preflight was skipped by request" });
    }
  } else {
    const preflight = await runPreflight(root, {
      version,
      channel,
      allowDetached: options.allowDetached,
      trustedKey: trustedKeySource === "explicit" ? trustedKeys[0] : undefined,
      requireTrustedKey: true,
    });
    errors.push(...preflight.errors);
    checks.push(...preflight.checks);
    if (preflight.trusted.key?.testKey) {
      warnings.push({ reason: "test-key", detail: "the preflight trusted key is a dry-run test key" });
    }
  }

  let session = null;
  if (options.skipSession) {
    if (options.apply) {
      errors.push({ reason: "missing-session", detail: "--skip-session is dry-run only", exitCode: EXIT.USAGE });
    } else {
      warnings.push({ reason: "session-skipped", detail: "release session was skipped by request" });
    }
  } else {
    const verified = verifySessionFile(root, sessionFile, {
      version,
      channel,
      maxAgeHours: options.maxAgeHours,
    });
    if (!verified.ok && !options.requireSession && !options.apply) {
      warnings.push(...verified.errors);
    } else {
      errors.push(...verified.errors);
      checks.push(...verified.checks);
    }
    session = verified.session;
  }

  let bundle = null;
  if (options.loadBundle !== false) {
    try {
      const embedded = readTrustedKeysFile(root);
      bundle = await loadReleaseBundle({
        dir: resolveUnder(root, options.dir) ?? artifactDirectory(root, version, channel),
        version,
        channel,
        trustedKeys,
        embeddedKeys: embedded.ok ? embedded.embedded : undefined,
        requireArches: options.requireArches ?? ["win-x64", "win-arm64"],
        // The age of the signed manifest, which is not the age of the session.
        maxAgeHours: options.maxAgeHours ?? DEFAULT_MANIFEST_HOURS,
      });
      if (!bundle.ok) {
        errors.push(...bundle.errors);
      } else {
        checks.push(...bundle.checks);
      }
      if (options.apply && repo) errors.push(...installerUrlErrors(bundle.manifest, { repo, tag: tagForVersion(version) }));

      if (bundle.testKey) {
        if (options.apply) {
          errors.push({ reason: "test-key", detail: "a dry-run test key cannot sign a real release", exitCode: EXIT.REFUSED });
        } else if (!options.allowTestKey) {
          errors.push({ reason: "test-key", detail: "pass --allow-test-key to use a dry-run test key in a dry run", exitCode: EXIT.REFUSED });
        } else {
          warnings.push({ reason: "test-key", detail: "dry-run test key accepted because --allow-test-key was given" });
        }
      }
      if (bundle.dryRun) {
        if (options.apply) {
          errors.push({ reason: "dry-run-artifact", detail: "a .dry-run.json installer cannot be published", exitCode: EXIT.REFUSED });
        } else {
          warnings.push({ reason: "dry-run-artifact", detail: "the plan uses a .dry-run.json installer stand-in" });
        }
      }
      if (bundle.placeholder) {
        errors.push({ reason: "placeholder-key", detail: "a placeholder key cannot sign a release", exitCode: EXIT.REFUSED });
      }
    } catch (error) {
      errors.push({
        reason: "missing-artifact",
        detail: error instanceof Error ? error.message : String(error),
        exitCode: EXIT.MISSING,
      });
    }
  }

  const changelog = readChangelogSection(root, version);
  if (!changelog.ok) {
    if (options.apply) {
      errors.push({ reason: changelog.reason, detail: changelog.detail, exitCode: EXIT.REFUSED });
    } else {
      warnings.push({ reason: changelog.reason, detail: changelog.detail });
    }
  }

  return {
    ok: errors.length === 0,
    errors,
    checks,
    warnings,
    root,
    version,
    channel,
    tag: tagForVersion(version),
    prerelease: isPrereleaseVersion(version),
    commit,
    dir: resolveUnder(root, options.dir) ?? artifactDirectory(root, version, channel),
    session,
    sessionFile,
    bundle,
    repo,
    trustedKeys,
    trustedKeySource,
    notes: changelog.ok ? changelog.body : `Release ${version}.`,
    notesMissing: !changelog.ok,
  };
}
