import { spawn, spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { pipeline } from "node:stream/promises";

import { EXIT, describeError, formatCommand, writeJson } from "./cli.js";

export const DEFAULT_REPO_OWNER = "BurntToasters";
export const DEFAULT_REPO_NAME = "better-windows-config";

/**
 * The repository the release tooling targets: --repo, then GH_REPO, then GH_REPO_OWNER and
 * GH_REPO_NAME (either one overrides its part), then the BWC default. Empty values count as unset.
 * The git origin remote is never read, so a fork cannot redirect a release.
 */
export function resolveRepo(explicit, env = process.env) {
  const raw =
    explicit ||
    env.GH_REPO ||
    `${env.GH_REPO_OWNER || DEFAULT_REPO_OWNER}/${env.GH_REPO_NAME || DEFAULT_REPO_NAME}`;
  const match = raw.match(/^([A-Za-z0-9_.-]+)\/([A-Za-z0-9_.-]+)$/);
  if (!match) {
    const failure = new Error(`repository must be owner/name; received ${raw}`);
    failure.reason = "repo-invalid";
    failure.exitCode = 2;
    throw failure;
  }
  return { owner: match[1], name: match[2], slug: `${match[1]}/${match[2]}`, api: `/repos/${match[1]}/${match[2]}` };
}

/**
 * True only when a draft asset's SHA-256 is known and equals the local file's. Size is never used:
 * two files of the same size can differ. A missing remote hash is a mismatch, and the caller
 * downloads the asset and hashes it before deciding.
 */
export function assetBytesMatch({ remoteSha256, localSha256 }) {
  return typeof remoteSha256 === "string" && remoteSha256.length === 64 && remoteSha256 === localSha256;
}

export function tagForVersion(version) {
  return `v${version}`;
}

export function isPrereleaseVersion(version) {
  return /-beta\.\d+$/.test(String(version || ""));
}

export function ghListReleasesArgs(repo) {
  return ["api", "--paginate", "--slurp", `${repo.api}/releases?per_page=100`];
}

export function ghCreateReleaseArgs(repo, bodyFile) {
  return ["api", "--method", "POST", `${repo.api}/releases`, "--input", bodyFile];
}

export function ghEditReleaseArgs(repo, releaseId, bodyFile) {
  return ["api", "--method", "PATCH", `${repo.api}/releases/${releaseId}`, "--input", bodyFile];
}

export function ghGetReleaseArgs(repo, releaseId) {
  return ["api", `${repo.api}/releases/${releaseId}`];
}

/**
 * The upload endpoint of a release. Assets upload to uploads.github.com, not to the API host (which answers 404).
 * The release's own upload_url is used when present (as Zinnia does) and must be https on uploads.github.com;
 * otherwise the endpoint is built from the repository and the release id.
 */
export function releaseUploadUrl(repo, release) {
  const raw = typeof release?.upload_url === "string" && release.upload_url.length > 0
    ? release.upload_url.replace(/\{\?[^}]*\}$/, "")
    : `https://uploads.github.com${repo.api}/releases/${release?.id}/assets`;
  if (String(release?.id).startsWith("<")) {
    return raw;
  }
  const url = new URL(raw);
  if (url.protocol !== "https:" || url.hostname !== "uploads.github.com") {
    throw new Error(`refusing an unexpected GitHub upload URL: ${raw}`);
  }
  return url.toString();
}

export function ghUploadAssetArgs(repo, release, filePath) {
  const name = path.basename(filePath);
  const contentType = /\.(asc|json|txt)$/i.test(name) ? "text/plain" : "application/octet-stream";
  return [
    "api",
    "--method",
    "POST",
    "-H",
    "Accept: application/vnd.github+json",
    "-H",
    `Content-Type: ${contentType}`,
    "--input",
    filePath,
    `${releaseUploadUrl(repo, release)}?name=${encodeURIComponent(name)}`,
  ];
}

export function ghDeleteAssetArgs(repo, assetId) {
  return ["api", "--method", "DELETE", `${repo.api}/releases/assets/${assetId}`];
}

/** Deletes one release by id. The tag is not part of the request, so the git tag is never deleted. */
export function ghDeleteReleaseArgs(repo, releaseId) {
  return ["api", "--method", "DELETE", `${repo.api}/releases/${releaseId}`];
}

export function ghDownloadAssetArgs(repo, assetId) {
  return ["api", "-H", "Accept: application/octet-stream", `${repo.api}/releases/assets/${assetId}`];
}

export function displayGh(args) {
  return formatCommand("gh", args);
}

export function draftBody({ tag, version, commit, notesBody, prerelease }) {
  return {
    tag_name: tag,
    target_commitish: commit,
    name: version,
    body: notesBody,
    draft: true,
    prerelease: Boolean(prerelease),
  };
}

export function publishBody({ prerelease }) {
  return { draft: false, prerelease: Boolean(prerelease) };
}

/**
 * The commit a draft targets, as lower-case 40-hex text, or null. A branch name, a short SHA, or any other text is
 * null: git would resolve a moving name, so a draft is accepted only when it names the commit itself.
 */
export function draftTargetCommit(value) {
  if (typeof value !== "string") return null;
  return /^[0-9a-f]{40}$/i.test(value) ? value.toLowerCase() : null;
}

/** The folder name earlier runs wrote gh request bodies to inside the release folder. Readers skip it. */
export const LEGACY_GH_REQUEST_DIR = "gh";

/**
 * Where the gh request bodies for a release folder go: a sibling folder (artifacts/release/<v>/gh-requests/<channel>),
 * never inside the release folder, so the release folder holds only flat release assets for GPG and the mirror.
 */
export function ghRequestDir(releaseDir) {
  return path.join(path.dirname(releaseDir), "gh-requests", path.basename(releaseDir));
}

/** gh runs on its own keyring login only, as on Zinnia's release VMs; token variables are dropped. */
export function ghEnvironment(environment = process.env) {
  const child = { ...environment };
  delete child.GH_TOKEN;
  delete child.GITHUB_TOKEN;
  return child;
}

export function writeGhBody(filePath, body) {
  writeJson(filePath, body);
  return filePath;
}

export function selectRelease(releases, tag) {
  const matching = (releases ?? []).filter((release) => release && release.tag_name === tag);
  const drafts = matching.filter((release) => release.draft);
  if (drafts.length > 1) {
    return {
      ok: false,
      reason: "duplicate-drafts",
      detail: `${drafts.length} draft releases exist for ${tag}`,
    };
  }
  if (drafts.length === 1) {
    return { ok: true, kind: "draft", release: drafts[0] };
  }
  if (matching.length > 0) {
    return { ok: true, kind: "published", release: matching[0] };
  }
  return { ok: true, kind: "none", release: null };
}

function ghError(args, error) {
  if (error?.code === "ENOENT") {
    const failure = new Error(`gh was not found on PATH (${displayGh(args)})`);
    failure.reason = "gh-missing";
    failure.exitCode = 4;
    return failure;
  }
  const text = String(error?.stderr || error?.stdout || error?.message || error).trim();
  const failure = new Error(`gh failed (${displayGh(args)}): ${text}`);
  failure.reason = "gh-failed";
  failure.exitCode = 4;
  return failure;
}

export function runGhJson(args, { cwd } = {}) {
  const result = spawnSync("gh", args, {
    cwd,
    encoding: "utf8",
    maxBuffer: 64 * 1024 * 1024,
    windowsHide: true,
    env: ghEnvironment(),
  });
  if (result.error) throw ghError(args, result.error);
  if (result.status !== 0) {
    throw ghError(args, { stderr: result.stderr, stdout: result.stdout });
  }
  const text = String(result.stdout || "").trim();
  if (!text) return null;
  try {
    return JSON.parse(text);
  } catch (error) {
    const failure = new Error(`gh returned invalid JSON (${displayGh(args)}): ${error.message}`);
    failure.reason = "gh-failed";
    failure.exitCode = 4;
    throw failure;
  }
}

export function listReleases(repo, { cwd } = {}) {
  const pages = runGhJson(ghListReleasesArgs(repo), { cwd });
  if (!Array.isArray(pages)) return [];
  return pages.flatMap((page) => (Array.isArray(page) ? page : [page]));
}

export function getRelease(repo, releaseId, { cwd } = {}) {
  return runGhJson(ghGetReleaseArgs(repo, releaseId), { cwd });
}

export function deleteRelease(repo, releaseId, { cwd } = {}) {
  return runGhJson(ghDeleteReleaseArgs(repo, releaseId), { cwd });
}

function discardFailure(error, detail) {
  return {
    ok: false,
    reason: error?.reason ?? "gh-failed",
    detail: `${detail}: ${describeError(error)}`,
    exitCode: error?.exitCode ?? EXIT.EXTERNAL,
  };
}

/**
 * The --discard-draft decision for one tag. A published release is refused (draft-published) and nothing is touched.
 * A single draft is deleted by id. With no release for the tag, nothing is deleted. The local files are removed only
 * after the draft delete succeeds, so a failed delete keeps them. A missing local file is reported as absent. The tag
 * is never read for deletion. deps.listReleases and deps.deleteRelease replace gh in the self-test.
 */
export function discardDraftRelease({ repo, tag, localFiles, cwd }, deps = {}) {
  const fetchReleases = deps.listReleases ?? listReleases;
  const removeRelease = deps.deleteRelease ?? deleteRelease;
  let selected;
  try {
    selected = selectRelease(fetchReleases(repo, { cwd }), tag);
  } catch (error) {
    return discardFailure(error, `could not list the releases for ${tag}; nothing was deleted`);
  }
  if (!selected.ok) {
    return { ok: false, reason: selected.reason, detail: selected.detail, exitCode: EXIT.REFUSED };
  }
  if (selected.kind === "published") {
    return {
      ok: false,
      reason: "draft-published",
      detail: `${tag} is published; --discard-draft deletes only a draft, and no local file was removed`,
      exitCode: EXIT.REFUSED,
    };
  }
  let deletedReleaseId = null;
  if (selected.kind === "draft") {
    try {
      removeRelease(repo, selected.release.id, { cwd });
    } catch (error) {
      return discardFailure(error, `draft ${selected.release.id} was not deleted, so no local file was removed`);
    }
    deletedReleaseId = selected.release.id;
  }
  const removed = [];
  const absent = [];
  for (const file of localFiles) {
    if (!fs.existsSync(file)) {
      absent.push(file);
      continue;
    }
    try {
      fs.rmSync(file, { force: true });
    } catch (error) {
      const draftNote = deletedReleaseId === null ? "" : ` The draft ${deletedReleaseId} was already deleted.`;
      return {
        ok: false,
        reason: "local-remove-failed",
        detail: `could not remove ${file}: ${describeError(error)}.${draftNote}`,
        exitCode: EXIT.REFUSED,
      };
    }
    removed.push(file);
  }
  return { ok: true, deletedReleaseId, removed, absent };
}

export async function downloadAssetToFile(args, destination) {
  await fs.promises.mkdir(path.dirname(destination), { recursive: true });
  const child = spawn("gh", args, { stdio: ["ignore", "pipe", "pipe"], windowsHide: true, env: ghEnvironment() });
  let stderr = "";
  child.stderr.on("data", (chunk) => {
    stderr += chunk.toString();
  });
  const finished = pipeline(child.stdout, fs.createWriteStream(destination));
  const exit = new Promise((resolve, reject) => {
    child.on("error", (error) => reject(ghError(args, error)));
    child.on("close", (code) => {
      if (code === 0) resolve();
      else reject(ghError(args, { stderr }));
    });
  });
  await Promise.all([finished, exit]);
}

export function createTempDirectory(prefix = "bwc-release-") {
  return fs.mkdtempSync(path.join(os.tmpdir(), prefix));
}

export function removeDirectory(directory) {
  fs.rmSync(directory, { recursive: true, force: true });
}

export function assetNameFromUrl(url) {
  try {
    return decodeURIComponent(new URL(url).pathname.split("/").filter(Boolean).at(-1) ?? "");
  } catch {
    return "";
  }
}

export function releaseAssetNames(release) {
  return (release?.assets ?? []).map((asset) => asset.name).filter(Boolean);
}

export function assetByName(release, name) {
  return (release?.assets ?? []).find((asset) => asset && asset.name === name) ?? null;
}
