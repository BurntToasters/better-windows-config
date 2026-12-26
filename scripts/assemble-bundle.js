#!/usr/bin/env node
/**
 * Assembles one channel's update bundle: copies each installer, signs it, writes the manifest,
 * signs the manifest, and validates the result with the same validator the updater uses.
 *
 * Output: <out>/<channel>/ holds bwc-<channel>-v2.json and bwc-<channel>-v2.json.minisig (the GitHub
 * asset names; stable is bwc-stable-v2.json), bwc-<channel>-v2.json.sig (the base64 envelope), each
 * installer with its .minisig and .sig, and assembly.json (a summary with no secret material).
 * One manifest per channel: the channel is part of the folder, the file name, and the signed comment.
 *
 * Signed comments (exact):
 *   manifest:  version:<semver> channel:<stable|beta> expires:<yyyy-MM-ddTHH:mm:ssZ>
 *   installer: version:<semver> arch:<win-x64|win-arm64>
 *
 * The signing key is --secret-key <path>, else TAURI_SIGNING_PRIVATE_KEY (see sign-update-manifest.js).
 * It must be one of the keys embedded in src/Bwc.Update/Signing/TrustedKeys.cs, matched by key id and
 * key bytes. --dry-run lifts that rule for a test key and labels the output.
 *
 * Every installer must be a signed ship build of HEAD, as its build record says. assembly.json records that commit, and
 * the draft, verify, and publish steps compare it with HEAD again.
 */
import fs from "node:fs";
import path from "node:path";

import { isDirectExecutionOf } from "./direct-execution.mjs";
import {
  EXIT,
  describeError,
  exitCodeForErrors,
  parseArguments,
  printRefusals,
  refuse,
  relativeTo,
  repoRootFrom,
  runScript,
  sha256FileStream,
  writeJson,
} from "./lib/cli.js";
import { checkSetupManifestLevel } from "./flavor-metadata.js";
import { envelope, isPlaceholderKeyText, parseSecretKeyText, publicKeyFingerprint, signFile } from "./lib/minisign.js";
import { resolveRepo } from "./lib/github-release.js";
import { currentCommit } from "./lib/release-policy.js";
import { PASSWORD_ARGUMENT, passwordArgumentGiven } from "./lib/secret-input.js";
import { channelForVersion } from "./lib/semver.js";
import {
  buildManifest,
  manifestFileName,
  installerTrustedComment,
  manifestTrustedComment,
  serializeManifest,
  validateManifestBuffer,
} from "./lib/update-manifest.js";
import { matchEmbeddedKey, readTrustedKeysFile } from "./lib/trusted-keys.js";
import { validateUrl } from "./lib/url-policy.js";
import { unsignedReleaseAllowed } from "./release-policy.js";
import { parsePackageVersion } from "./sync-version-helpers.js";
import { resolveKeyPassword, resolveSigningKey } from "./sign-update-manifest.js";

const SCRIPT = "scripts/assemble-bundle.js";
const REPO_ROOT = repoRootFrom(import.meta.url);
const DEFAULT_EXPIRES_HOURS = 168;
const MAX_EXPIRES_HOURS = 87600;
const PUBDATE_PATTERN = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{3})?Z$/;
const RID_ARCH = [
  ["win-x64", "--installer-win-x64"],
  ["win-arm64", "--installer-win-arm64"],
];

function printHelp() {
  console.log(`Usage:
  node ${SCRIPT} --version <semver> --installer-win-x64 <file> [--installer-win-arm64 <file>]
                 [--secret-key <dir|file>] [--password-env <NAME>] [--root <repo>] [--out <dir>]
                 [--pub-date <utc>] [--expires-hours <n>] [--download-base-url <url>]
                 [--notes-url <url>] [--dry-run] [--json]

Options:
  --version <semver>           Required. X.Y.Z or X.Y.Z-beta.N. The channel follows from it.
  --installer-win-x64 <file>   Setup EXE for win-x64. At least one installer option is required.
  --installer-win-arm64 <file> Setup EXE for win-arm64.
  --secret-key <dir|file>      minisign secret key file or folder. Without it, the key comes from
                               TAURI_SIGNING_PRIVATE_KEY (base64 of the key file, the raw text, or a path).
                               Key text is never a command-line argument.
  --password-env <NAME>        Environment variable with the key password. Never an argument. For an
                               environment key, TAURI_SIGNING_PRIVATE_KEY_PASSWORD is used by default.
  --root <repo>                Repository whose src/Bwc.Update/Signing/TrustedKeys.cs lists the keys, and whose HEAD
                               is the commit the installers must be built from. Default: this checkout.
  --out <dir>                  Output root. Default: artifacts/release/<version>.
  --pub-date <utc>             Default now, or SOURCE_DATE_EPOCH. Normalized UTC ending in Z.
  --expires-hours <n>          Signed expiry after the publish time. Default ${DEFAULT_EXPIRES_HOURS}, at most ${MAX_EXPIRES_HOURS}.
  --download-base-url <url>    Directory that holds the installer assets. Must be https. Default
                               https://github.com/<owner>/<repo>/releases/download/v<version>, with the
                               repository from GH_REPO, GH_REPO_OWNER, and GH_REPO_NAME (see resolveRepo).
  --notes-url <url>            Release notes page. Must be https. Default
                               https://github.com/<owner>/<repo>/releases/tag/v<version>.
  --dry-run                    Allow a key that is not embedded (a test key), and an installer that is unsigned or of
                               another commit. The output is labelled and cannot be released.
  --json                       Print one JSON line.
  --help                       Show this help.

Exit codes: 0 assembled and validated, 1 refused, 2 usage, 3 input missing, 4 external failure.`);
}

/** The default installer directory for a version: the GitHub release download page for v<version>. */
export function defaultDownloadBaseUrl(version) {
  return `https://github.com/${resolveRepo().slug}/releases/download/v${version}`;
}

/** The default notes page for a version: the GitHub release tag page. */
export function defaultNotesUrl(version) {
  return `https://github.com/${resolveRepo().slug}/releases/tag/v${version}`;
}

export function normalizePubDate(value) {
  if (!value) {
    const epoch = process.env.SOURCE_DATE_EPOCH;
    if (epoch !== undefined && /^\d+$/.test(epoch)) {
      return new Date(Number(epoch) * 1000).toISOString().replace(/\.\d{3}Z$/, "Z");
    }
    return new Date(Math.floor(Date.now() / 1000) * 1000).toISOString().replace(/\.\d{3}Z$/, "Z");
  }
  if (!PUBDATE_PATTERN.test(value)) {
    throw new Error("--pub-date must be a UTC ISO-8601 timestamp ending in Z");
  }
  if (Number.isNaN(new Date(value).getTime())) {
    throw new Error("--pub-date is not a real timestamp");
  }
  return value.replace(/\.\d{3}Z$/, "Z");
}

/** The signed expiry: the publish time plus the hours, as whole UTC seconds. */
export function expiresFor(pubDate, hours) {
  return new Date(Date.parse(pubDate) + hours * 3600 * 1000).toISOString().replace(/\.\d{3}Z$/, "Z");
}

/** The public key text for a secret key, built from its key id and public bytes. */
function publicKeyTextFor(keyId, publicBytes, label) {
  return (
    `untrusted comment: ${label} ${Buffer.from(keyId).reverse().toString("hex").toUpperCase()}\n` +
    `${Buffer.concat([Buffer.from("Ed"), keyId, publicBytes]).toString("base64")}\n`
  );
}

function fail(errors, reason, detail, exitCode = EXIT.REFUSED) {
  errors.push({ reason, detail, exitCode });
}

/**
 * Only a setup EXE that build-installer.js built for the ship flavor is signed as a release installer (release.md D15 to
 * D19). The build record beside it (the same name with .json) must agree on the flavor, rid, version, commit, and the
 * SHA-256 of the bytes, and the EXE must request requireAdministrator and be signed. A dry run has no commit to compare
 * (`commit` is null). It may sign its .dry-run.json stand-in, which is labelled and signed with the test key only.
 */
async function checkInstallerSource({ architecture, resolved, version, channel, commit, dryRun }) {
  if (dryRun && resolved.endsWith(".dry-run.json")) {
    return { ok: true, standIn: true, signed: false };
  }
  const recordPath = `${resolved.replace(/\.exe$/i, "")}.json`;
  if (!fs.existsSync(recordPath)) {
    return {
      ok: false,
      reason: "setup-record-missing",
      detail: `${architecture}: no build record ${recordPath}; only a setup EXE from build-installer.js is signed`,
      exitCode: EXIT.MISSING,
    };
  }
  let record;
  try {
    record = JSON.parse(fs.readFileSync(recordPath, "utf8"));
  } catch {
    return { ok: false, reason: "setup-record-mismatch", detail: `${architecture}: the build record is not JSON: ${recordPath}` };
  }
  const digest = await sha256FileStream(resolved);
  const problems = [];
  if (record.pass !== true) problems.push("pass is not true");
  if (record.flavor !== "ship") problems.push(`flavor is ${record.flavor}, not ship`);
  if (record.rid !== architecture) problems.push(`rid is ${record.rid}, not ${architecture}`);
  if (record.version !== version) problems.push(`version is ${record.version}, not ${version}`);
  if (record.sha256 !== digest) problems.push("sha256 is not the sha256 of the installer bytes");
  if (!dryRun) {
    if (record.commit !== commit) problems.push(`commit is ${record.commit ?? "not recorded"}, not HEAD ${commit}`);
    if (record.clean !== true) problems.push("it was not built from a clean tree");
  }
  if (problems.length > 0) {
    return { ok: false, reason: "setup-record-mismatch", detail: `${architecture}: ${problems.join("; ")} (${recordPath})` };
  }
  const signed = record.signed === true;
  if (!dryRun && !signed && !unsignedReleaseAllowed(channel)) {
    return {
      ok: false,
      reason: "setup-not-signed",
      detail: `${architecture}: the installer was built without Authenticode signing (${recordPath}); build it again with signing on`,
    };
  }
  const level = checkSetupManifestLevel(fs.readFileSync(resolved), "ship");
  if (!level.ok) {
    return { ok: false, reason: "setup-level-mismatch", detail: `${architecture}: ${level.problem}` };
  }
  return { ok: true, standIn: false, signed };
}

/** Writes the two forms of a minisign signature, and removes the GPG signature that belonged to the bytes before. */
function writeSignatures(file, signatureText) {
  const signatures = { [`${file}.minisig`]: signatureText, [`${file}.sig`]: envelope(signatureText) };
  for (const [name, text] of Object.entries(signatures)) fs.writeFileSync(name, text, "utf8");
  for (const name of [file, ...Object.keys(signatures)]) fs.rmSync(`${name}.asc`, { force: true });
}

/**
 * Assembles and validates one channel's bundle. Returns { ok, errors, checks, ... }. Nothing is
 * published here; the caller decides what to do with the folder.
 */
export async function assembleBundle(options) {
  const errors = [];
  const checks = [];
  const result = { ok: false, errors, checks };

  let version;
  try {
    version = options.version;
    parsePackageVersion(version);
  } catch (error) {
    fail(errors, "version-invalid", describeError(error), EXIT.USAGE);
    return result;
  }
  const channel = channelForVersion(version);
  if (channel !== "stable" && channel !== "beta") {
    fail(errors, "channel-invalid", `${version} has no supported channel`, EXIT.USAGE);
    return result;
  }
  if (options.channel && options.channel !== channel) {
    fail(errors, "channel-mismatch", `version ${version} is ${channel}, not ${options.channel}`, EXIT.USAGE);
    return result;
  }

  const arches = Object.keys(options.installers ?? {});
  if (arches.length === 0) {
    fail(errors, "usage", "at least one installer is required", EXIT.USAGE);
    return result;
  }
  const hours = options.expiresHours ?? DEFAULT_EXPIRES_HOURS;
  if (!Number.isInteger(hours) || hours < 1 || hours > MAX_EXPIRES_HOURS) {
    fail(errors, "usage", `--expires-hours must be 1 to ${MAX_EXPIRES_HOURS}`, EXIT.USAGE);
    return result;
  }

  const pubDate = options.pubDate;
  const expires = expiresFor(pubDate, hours);
  const outRoot = path.resolve(options.out);
  const channelDir = path.join(outRoot, channel);
  const baseUrl = options.baseUrl;
  const keyText = options.keyText;

  if (typeof keyText !== "string" || keyText.length === 0) {
    fail(errors, "key-missing", "no secret key text was given", EXIT.USAGE);
    return result;
  }
  if (isPlaceholderKeyText(keyText)) {
    fail(errors, "placeholder-key", "the secret key is a placeholder");
    return result;
  }

  let parsedKey;
  try {
    parsedKey = parseSecretKeyText(keyText, { password: options.password });
  } catch (error) {
    fail(errors, error.reason ?? "malformed-secret-key", describeError(error), error.exitCode ?? EXIT.REFUSED);
    return result;
  }
  const publicText = publicKeyTextFor(parsedKey.keyId, parsedKey.publicBytes, options.dryRun ? "BWC DRY-RUN TEST KEY" : "BWC RELEASE KEY");
  const keyIdHex = Buffer.from(parsedKey.keyId).reverse().toString("hex").toUpperCase();
  const fingerprint = publicKeyFingerprint(publicText);

  // The embedded list decides whether this key may sign. A dry run may use a key outside it.
  const source = readTrustedKeysFile(options.root);
  let testKey = true;
  if (source.ok) {
    const matched = matchEmbeddedKey(publicText, source.embedded);
    testKey = !matched.ok;
    if (!matched.ok && !options.dryRun) {
      fail(errors, matched.reason, `${matched.detail}; the signing key must be one of the keys in ${source.file}`);
      return result;
    }
    if (matched.ok) checks.push({ name: "embedded-key", pass: true, detail: keyIdHex });
  } else if (!options.dryRun) {
    fail(errors, source.reason, source.detail ?? source.file, EXIT.MISSING);
    return result;
  }
  if (testKey) {
    checks.push({ name: "test-key", pass: true, detail: "not an embedded key; dry run only" });
  }

  // The commit every installer must come from. A dry run describes whatever installers it was given.
  let commit = null;
  if (!options.dryRun) {
    try {
      commit = currentCommit(options.root);
    } catch (error) {
      fail(errors, "source-commit-unknown", `HEAD of ${options.root} cannot be read: ${describeError(error)}`);
      return result;
    }
  }

  // Every installer is checked before the first one is copied, so a refusal leaves the release folder as it was.
  let signed = !options.dryRun;
  const sources = {};
  for (const [architecture, sourcePath] of Object.entries(options.installers)) {
    const resolved = path.resolve(sourcePath);
    if (!fs.existsSync(resolved) || !fs.statSync(resolved).isFile()) {
      fail(errors, "installer-missing", `${architecture}: installer is missing: ${resolved}`, EXIT.MISSING);
      return result;
    }
    const source = await checkInstallerSource({ architecture, resolved, version, channel, commit, dryRun: Boolean(options.dryRun) });
    if (!source.ok) {
      fail(errors, source.reason, source.detail, source.exitCode);
      return result;
    }
    signed &&= source.signed;
    checks.push({ name: "setup-record", pass: true, detail: `${architecture}: ${source.standIn ? "dry-run stand-in" : "ship setup record agrees"}` });
    sources[architecture] = resolved;
  }

  fs.mkdirSync(channelDir, { recursive: true });
  const installers = {};
  for (const [architecture, resolved] of Object.entries(sources)) {
    const fileName = path.basename(resolved);
    const target = path.join(channelDir, fileName);
    if (path.resolve(target) !== resolved) {
      fs.copyFileSync(resolved, target);
    }
    const signatureText = await signFile(target, keyText, installerTrustedComment({ version, architecture, channel }), {
      password: options.password,
    });
    writeSignatures(target, signatureText);
    installers[architecture] = {
      file: target,
      fileName,
      url: `${baseUrl}/${encodeURIComponent(fileName)}`,
      size: fs.statSync(target).size,
      sha256: await sha256FileStream(target),
      signature: envelope(signatureText),
    };
  }

  const manifest = buildManifest({
    version,
    channel,
    pubDate,
    notesUrl: options.notesUrl,
    installers: Object.fromEntries(
      Object.entries(installers).map(([architecture, entry]) => [
        architecture,
        { url: entry.url, size: entry.size, sha256: entry.sha256, signature: entry.signature },
      ]),
    ),
  });
  const manifestBytes = serializeManifest(manifest);
  const manifestPath = path.join(channelDir, manifestFileName(channel));
  fs.writeFileSync(manifestPath, manifestBytes);
  const manifestSignature = await signFile(
    manifestPath,
    keyText,
    manifestTrustedComment({ version, channel, expires }),
    { password: options.password },
  );
  writeSignatures(manifestPath, manifestSignature);

  // The bundle must pass the validator the updater's contract describes, with the signing key only.
  const validation = await validateManifestBuffer(manifestBytes, {
    signature: manifestSignature,
    trustedKeys: [publicText],
    channel,
    version,
    requireArches: arches,
    currentVersion: options.currentVersion,
    maxAgeHours: options.maxAgeHours,
    installers: Object.fromEntries(Object.entries(installers).map(([architecture, entry]) => [architecture, entry.file])),
  });
  checks.push(...validation.checks);
  if (!validation.ok) {
    errors.push(...validation.errors);
  }

  const publicFiles = [manifestPath, `${manifestPath}.minisig`, `${manifestPath}.sig`];
  for (const installer of Object.values(installers)) {
    publicFiles.push(installer.file, `${installer.file}.minisig`, `${installer.file}.sig`);
  }
  const publicAssets = [];
  for (const file of publicFiles) {
    publicAssets.push({
      name: path.basename(file),
      size: fs.statSync(file).size,
      sha256: await sha256FileStream(file),
    });
  }
  publicAssets.sort((left, right) => (left.name < right.name ? -1 : left.name > right.name ? 1 : 0));

  const summary = {
    schema: 1,
    tool: SCRIPT,
    version,
    channel,
    commit,
    signed,
    pubDate,
    expires,
    arches,
    key: { keyId: keyIdHex, fingerprint, testKey },
    dryRun: Boolean(options.dryRun),
    network: "none",
    manifest: relativeTo(REPO_ROOT, manifestPath),
    installers: Object.fromEntries(
      Object.entries(installers).map(([architecture, entry]) => [
        architecture,
        { file: entry.fileName, size: entry.size, sha256: entry.sha256 },
      ]),
    ),
    publicAssets,
    ok: validation.ok && errors.length === 0,
  };
  writeJson(path.join(channelDir, "assembly.json"), summary);

  result.ok = errors.length === 0;
  result.channel = channel;
  result.version = version;
  result.expires = expires;
  result.outDir = channelDir;
  result.manifestPath = manifestPath;
  result.signaturePath = `${manifestPath}.minisig`;
  result.installers = installers;
  result.testKey = testKey;
  result.keyIdHex = keyIdHex;
  result.fingerprint = fingerprint;
  return result;
}

function parseOptions(argv) {
  const parsed = parseArguments(argv, {
    values: [
      "version",
      "channel",
      "root",
      "secret-key",
      "password-env",
      "pub-date",
      "expires-hours",
      "download-base-url",
      "notes-url",
      "out",
      "installer-win-x64",
      "installer-win-arm64",
    ],
    flags: ["dry-run", "json", "help"],
  });
  if (parsed.has("help")) return { help: true };
  if (parsed.positionals.length > 0) throw new Error(`unexpected argument: ${parsed.positionals[0]}`);
  const version = parsed.get("version");
  if (!version) throw new Error("--version is required");
  try {
    parsePackageVersion(version);
  } catch (error) {
    throw new Error(describeError(error));
  }
  const installers = {};
  for (const [architecture, option] of RID_ARCH) {
    const value = parsed.get(option.slice(2));
    if (value !== undefined) installers[architecture] = value;
  }
  if (Object.keys(installers).length === 0) {
    throw new Error("at least one of --installer-win-x64 or --installer-win-arm64 is required");
  }
  const baseUrlOption = parsed.get("download-base-url");
  const baseUrl = validateUrl(baseUrlOption ?? defaultDownloadBaseUrl(version), { requireHttps: true });
  if (!baseUrl.ok) throw new Error(`--download-base-url is refused: ${baseUrl.detail}`);
  const notesOption = parsed.get("notes-url");
  const notesUrl = validateUrl(notesOption ?? defaultNotesUrl(version), { requireHttps: true });
  if (!notesUrl.ok) throw new Error(`--notes-url is refused: ${notesUrl.detail}`);
  const expiresText = parsed.get("expires-hours");
  const expiresHours = expiresText === undefined ? DEFAULT_EXPIRES_HOURS : Number(expiresText);
  if (!Number.isInteger(expiresHours)) throw new Error("--expires-hours must be a whole number of hours");
  return {
    version,
    channel: parsed.get("channel"),
    root: path.resolve(parsed.get("root") ?? REPO_ROOT),
    secretKey: parsed.get("secret-key"),
    passwordEnv: parsed.get("password-env"),
    pubDate: normalizePubDate(parsed.get("pub-date")),
    expiresHours,
    baseUrl: baseUrl.url.toString().replace(/\/+$/, ""),
    notesUrl: notesUrl.url.toString(),
    out: path.resolve(REPO_ROOT, parsed.get("out") ?? path.join("artifacts", "release", version)),
    installers,
    dryRun: parsed.has("dry-run"),
    json: parsed.has("json"),
  };
}

async function run(options) {
  // The key and password are resolved here, never from argv text. Refusals print no key material.
  const key = resolveSigningKey({ keyPath: options.secretKey });
  if (!key.ok) return refuse(SCRIPT, key);
  const passwordResult = await resolveKeyPassword({
    text: key.text,
    source: key.source,
    passwordEnv: options.passwordEnv,
  });
  if (!passwordResult.ok) return refuse(SCRIPT, { ...passwordResult, exitCode: EXIT.USAGE });

  let result;
  try {
    result = await assembleBundle({ ...options, keyText: key.text, password: passwordResult.password });
  } catch (error) {
    console.error(`${SCRIPT}: ${describeError(error)}`);
    return EXIT.EXTERNAL;
  }
  if (!result.ok) {
    printRefusals(SCRIPT, result.errors);
    return exitCodeForErrors(result.errors);
  }
  if (options.json) {
    console.log(JSON.stringify({ schema: 1, tool: SCRIPT, ok: true, channel: result.channel, outDir: relativeTo(REPO_ROOT, result.outDir), testKey: result.testKey }));
  } else {
    console.log(`${SCRIPT}: PASS ${result.version} (${result.channel}) signed by ${result.keyIdHex}${result.testKey ? " (TEST KEY, dry run)" : ""}`);
    console.log(`  manifest: ${relativeTo(REPO_ROOT, result.manifestPath)}`);
    console.log(`  expires: ${result.expires}`);
    for (const architecture of Object.keys(result.installers)) {
      console.log(`  ${architecture}: ${result.installers[architecture].fileName} (${result.installers[architecture].size} bytes)`);
    }
  }
  return EXIT.OK;
}

if (isDirectExecutionOf(import.meta.url)) {
  const argv = process.argv.slice(2);
  process.exitCode = passwordArgumentGiven(argv)
    ? refuse(SCRIPT, PASSWORD_ARGUMENT)
    : await runScript({ script: SCRIPT, argv, parse: parseOptions, help: printHelp, run });
}
