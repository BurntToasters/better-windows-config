import fs from "node:fs";
import path from "node:path";

import { EXIT, sha256FileStream } from "./cli.js";
import {
  isPlaceholderKeyText,
  loadPublicKeys,
  parsePublicKeyText,
} from "./minisign.js";
import { unsignedReleaseAllowed } from "../release-policy.js";
import { matchEmbeddedKey } from "./trusted-keys.js";
import { validateUrl } from "./url-policy.js";
import { KNOWN_ARCHES, manifestFileName, validateManifestBuffer } from "./update-manifest.js";

export function installerFilesFromManifest(directory, manifest) {
  const files = {};
  const errors = [];
  for (const architecture of KNOWN_ARCHES) {
    const entry = manifest?.installers?.[architecture];
    if (!entry || typeof entry.url !== "string") continue;
    const validated = validateUrl(entry.url, { requireHttps: true });
    if (!validated.ok) {
      errors.push({ reason: "url-rejected", detail: `${architecture}: ${validated.detail}`, exitCode: EXIT.REFUSED });
      continue;
    }
    let name = "";
    try {
      name = decodeURIComponent(new URL(entry.url).pathname.split("/").filter(Boolean).at(-1) ?? "");
    } catch {
      errors.push({ reason: "url-rejected", detail: `${architecture}: URL has no file name`, exitCode: EXIT.REFUSED });
      continue;
    }
    if (!name || name === "." || name === ".." || /[\\/]/.test(name)) {
      errors.push({ reason: "url-rejected", detail: `${architecture}: URL has an unsafe file name`, exitCode: EXIT.REFUSED });
      continue;
    }
    files[architecture] = path.join(directory, name);
  }
  return { files, errors };
}

/**
 * Describes each trusted key. A key is a test key when it is not one of the embedded keys. Without
 * the embedded list every key counts as a test key, so the caller refuses it for a release.
 */
function keySummary(loadedPaths, texts, embeddedTexts) {
  return texts.map((text, index) => {
    const parsed = parsePublicKeyText(text);
    return {
      path: loadedPaths[index] ?? null,
      keyId: parsed.ok ? parsed.keyIdHex : null,
      fingerprint: parsed.ok ? parsed.fingerprint : null,
      testKey: !Array.isArray(embeddedTexts) || !matchEmbeddedKey(text, embeddedTexts).ok,
      placeholder: isPlaceholderKeyText(text),
      ok: parsed.ok,
      detail: parsed.ok ? "" : parsed.detail,
    };
  });
}

/** Assets written by assembly that will be uploaded, before detached GPG signatures are added. */
export function expectedBaseAssetNames(bundle) {
  const primary = [path.basename(bundle.manifestPath), ...bundle.installers.map((installer) => installer.fileName)];
  return [...new Set([path.basename(bundle.signaturePath), ...primary.flatMap((name) => [name, `${name}.minisig`, `${name}.sig`])])];
}

/** Every public asset and its detached signature is required in a release. */
export function expectedAssetNames(bundle) {
  const base = expectedBaseAssetNames(bundle);
  return [...base, ...base.map((name) => `${name}.asc`)];
}

/** The local path of each public file by its asset name, without the detached signatures. */
function assetPathsByName(bundle) {
  const files = [bundle.manifestPath, bundle.signaturePath, `${bundle.manifestPath}.sig`];
  for (const installer of bundle.installers) {
    files.push(installer.file, `${installer.file}.minisig`, `${installer.file}.sig`);
  }
  return new Map(files.map((file) => [path.basename(file), path.resolve(file)]));
}

/**
 * The files that a release uploads: the manifest and the installers, the .minisig and .sig of each, and the GPG .asc of
 * every one of those (written by release:sign:gpg). Internal files such as assembly.json are never uploaded.
 */
export function uploadAssetPaths(bundle) {
  const byName = assetPathsByName(bundle);
  return expectedAssetNames(bundle).map((name) => {
    const detached = name.endsWith(".asc");
    const baseName = detached ? name.slice(0, -4) : name;
    const basePath = byName.get(baseName);
    if (!basePath) throw new Error(`release bundle has no local path for ${name}`);
    return detached ? `${basePath}.asc` : basePath;
  });
}

/** Assets outside the complete frozen set (including every expected detached `.asc`) are refused. */
export function unexpectedAssets(release, expectedNames) {
  const allowed = new Set(expectedNames);
  return (release?.assets ?? []).filter((asset) => typeof asset?.name !== "string" || !allowed.has(asset.name));
}

const SHA256 = /^[0-9a-f]{64}$/;

function inventoryError(reason, detail) {
  return { ok: false, errors: [{ reason, detail }] };
}

/**
 * Why the assembled files must not leave this computer, or null. assembly.json names the commit the installers were built
 * from and says that they are signed. A beta may be unsigned, but only while signing is switched off in this run too.
 */
function assemblySourceProblem(assembly, { channel, commit }) {
  if (assembly.commit !== commit) {
    return inventoryError(
      "assembly-commit-mismatch",
      `assembly.json is for commit ${assembly.commit ?? "(none)"}, not HEAD ${commit}; build and assemble again at HEAD`,
    );
  }
  if (assembly.signed !== true && !unsignedReleaseAllowed(channel)) {
    return inventoryError(
      "assembly-not-signed",
      "assembly.json does not record signed installers; build with signing on, then assemble again",
    );
  }
  return null;
}

/** Builds the exact upload inventory from assembly's frozen file list plus every required detached signature. */
export async function captureUploadInventory(bundle, { version, channel, tag, commit }) {
  if (!bundle?.artifactDir || !version || !channel || !tag || !commit) {
    return inventoryError("asset-inventory-invalid", "bundle, version, channel, tag, and commit are required");
  }
  const assemblyPath = path.join(bundle.artifactDir, "assembly.json");
  let assembly;
  try {
    const stat = fs.lstatSync(assemblyPath);
    if (!stat.isFile() || stat.isSymbolicLink()) throw new Error("assembly.json is not a regular file");
    assembly = JSON.parse(fs.readFileSync(assemblyPath, "utf8"));
  } catch (error) {
    return inventoryError("asset-inventory-invalid", `assembly.json cannot be read: ${error instanceof Error ? error.message : String(error)}`);
  }
  if (assembly.ok !== true || assembly.version !== version || assembly.channel !== channel) {
    return inventoryError("asset-inventory-invalid", "assembly.json does not describe this successful version and channel");
  }
  const sourceProblem = assemblySourceProblem(assembly, { channel, commit });
  if (sourceProblem) return sourceProblem;
  const baseNames = expectedBaseAssetNames(bundle).sort();
  if (!Array.isArray(assembly.publicAssets) || assembly.publicAssets.length !== baseNames.length) {
    return inventoryError("asset-inventory-invalid", "assembly.json does not contain the complete public asset list");
  }
  const declaredByName = new Map();
  for (const entry of assembly.publicAssets) {
    if (
      !entry || typeof entry.name !== "string" || !Number.isSafeInteger(entry.size) || entry.size < 0 ||
      typeof entry.sha256 !== "string" || !SHA256.test(entry.sha256) || declaredByName.has(entry.name)
    ) {
      return inventoryError("asset-inventory-invalid", "assembly.json contains a malformed or duplicate public asset entry");
    }
    declaredByName.set(entry.name, entry);
  }
  if (baseNames.some((name) => !declaredByName.has(name)) || [...declaredByName.keys()].some((name) => !baseNames.includes(name))) {
    return inventoryError("asset-inventory-invalid", "assembly.json public asset names differ from the required release bundle");
  }

  const paths = assetPathsByName(bundle);
  const assets = [];
  for (const name of baseNames) {
    const file = paths.get(name);
    const declared = declaredByName.get(name);
    try {
      const stat = fs.lstatSync(file);
      if (!stat.isFile() || stat.isSymbolicLink()) throw new Error("not a regular file");
      const sha256 = await sha256FileStream(file);
      if (stat.size !== declared.size || sha256 !== declared.sha256) {
        return inventoryError("assembly-asset-mismatch", `${name} differs from the size or SHA-256 frozen at assembly`);
      }
      assets.push({ name, size: stat.size, sha256 });
    } catch (error) {
      return inventoryError("asset-missing", `${name} is missing or unreadable: ${error instanceof Error ? error.message : String(error)}`);
    }
  }
  for (const name of baseNames) {
    const detachedName = `${name}.asc`;
    const file = `${paths.get(name)}.asc`;
    try {
      const stat = fs.lstatSync(file);
      if (!stat.isFile() || stat.isSymbolicLink() || stat.size === 0) throw new Error("not a nonempty regular file");
      assets.push({ name: detachedName, size: stat.size, sha256: await sha256FileStream(file) });
    } catch (error) {
      return inventoryError("asset-missing", `${detachedName} is missing or unreadable: ${error instanceof Error ? error.message : String(error)}`);
    }
  }
  assets.sort((left, right) => (left.name < right.name ? -1 : left.name > right.name ? 1 : 0));
  return {
    ok: true,
    inventory: {
      schema: 1,
      tag,
      version,
      channel,
      assemblySha256: await sha256FileStream(assemblyPath),
      assets,
    },
    errors: [],
  };
}

/** Recomputes all local bytes and compares them with a previously saved upload inventory. */
export async function verifyUploadInventory(bundle, inventory, options) {
  if (
    !inventory || inventory.schema !== 1 || inventory.version !== options.version || inventory.channel !== options.channel ||
    inventory.tag !== options.tag || !SHA256.test(inventory.assemblySha256 ?? "") || !Array.isArray(inventory.assets)
  ) {
    return inventoryError("asset-inventory-invalid", "saved upload inventory is malformed or belongs to another release");
  }
  const current = await captureUploadInventory(bundle, options);
  if (!current.ok) return current;
  const recorded = inventory.assets;
  const actual = current.inventory.assets;
  const valid = recorded.length === actual.length && recorded.every((entry, index) =>
    entry && typeof entry.name === "string" && Number.isSafeInteger(entry.size) && entry.size >= 0 &&
    typeof entry.sha256 === "string" && SHA256.test(entry.sha256) &&
    entry.name === actual[index].name && entry.size === actual[index].size && entry.sha256 === actual[index].sha256,
  );
  if (!valid || inventory.assemblySha256 !== current.inventory.assemblySha256) {
    return inventoryError("asset-inventory-changed", inventoryChangedDetail(uploadInventoryPath(bundle), options));
  }
  return { ok: true, inventory, errors: [] };
}

/**
 * The asset-inventory-changed detail with the remedy for the channel. A stable release never replaces an uploaded
 * asset, so its remedy is --discard-draft, which deletes the draft and this inventory file. A beta keeps the
 * --replace-assets advice for a draft that holds the old assets.
 */
export function inventoryChangedDetail(file, { version, channel }) {
  const changed = `a frozen release asset or assembly record changed after the upload inventory ${file} was written.`;
  if (channel === "stable") {
    return `${changed} If the rebuild or re-sign was intended and no draft holds the old assets, delete ${file} ` +
      "to freeze the new bytes. If a draft release already holds the old assets, run " +
      `node scripts/release-draft.js --version ${version} --discard-draft --apply ` +
      `(it deletes that draft and ${file}), then run the draft step again.`;
  }
  return `${changed} If the rebuild or re-sign was intended, delete ${file} to freeze the new bytes. ` +
    "If a draft release already holds the old assets, also rerun the draft with --replace-assets.";
}

/** The upload inventory beside an artifact folder: <channel>-upload-inventory.json for artifacts/release/<version>/<channel>. */
export function uploadInventoryPathForDir(artifactDir) {
  return path.join(path.dirname(artifactDir), `${path.basename(artifactDir)}-upload-inventory.json`);
}

export function uploadInventoryPath(bundle) {
  return uploadInventoryPathForDir(bundle.artifactDir);
}

export function readUploadInventory(bundle) {
  const file = uploadInventoryPath(bundle);
  if (!fs.existsSync(file)) return { exists: false, file, inventory: null, errors: [] };
  try {
    return { exists: true, file, inventory: JSON.parse(fs.readFileSync(file, "utf8")), errors: [] };
  } catch (error) {
    return {
      exists: true,
      file,
      inventory: null,
      errors: [{ reason: "asset-inventory-invalid", detail: `saved upload inventory cannot be read: ${error instanceof Error ? error.message : String(error)}` }],
    };
  }
}

/** Creates the persisted inventory only once; a later draft run must verify the existing snapshot. */
export function writeUploadInventory(bundle, inventory) {
  const file = uploadInventoryPath(bundle);
  fs.mkdirSync(path.dirname(file), { recursive: true });
  fs.writeFileSync(file, `${JSON.stringify(inventory, null, 2)}\n`, { encoding: "utf8", flag: "wx" });
  return file;
}

/**
 * Loads a D5 artifact folder and validates it with the D4 validator. It never contacts
 * the network. The caller decides whether a dry-run test key or stand-in installer is
 * acceptable for the operation.
 */
export async function loadReleaseBundle(options) {
  const artifactDir = path.resolve(options.dir);
  const errors = [];
  const checks = [];
  const manifestPath = path.join(artifactDir, manifestFileName(options.channel));
  const signaturePath = `${manifestPath}.minisig`;

  const missing = (reason, detail) => ({
    ok: false,
    errors: [{ reason, detail, exitCode: EXIT.MISSING }],
    checks,
    artifactDir,
    manifestPath,
    signaturePath,
    manifest: null,
    installers: [],
    trustedKeys: [],
    dryRun: false,
    testKey: false,
  });
  if (!fs.existsSync(artifactDir) || !fs.statSync(artifactDir).isDirectory()) {
    return missing("missing-artifact", `artifact directory is missing: ${artifactDir}`);
  }
  if (!fs.existsSync(manifestPath) || !fs.statSync(manifestPath).isFile()) {
    return missing("missing-artifact", `manifest is missing: ${manifestPath}`);
  }
  if (!fs.existsSync(signaturePath) || !fs.statSync(signaturePath).isFile()) {
    return missing("signature-missing", `manifest signature is missing: ${signaturePath}`);
  }

  const trustedKeyValues = options.trustedKeys ?? [];
  let trustedTexts = [];
  let trustedPaths = [];
  if (trustedKeyValues.length === 0) {
    errors.push({
      reason: "trusted-key-missing",
      detail: "no trusted key: pass --trusted-key, or embed the release key in TrustedKeys.cs (docs/RELEASE.md, User-owned steps)",
      exitCode: EXIT.REFUSED,
    });
  } else {
    const loaded = loadPublicKeys(trustedKeyValues);
    if (!loaded.ok) {
      errors.push({ reason: loaded.reason, detail: loaded.detail, exitCode: EXIT.MISSING });
    } else {
      trustedTexts = loaded.texts;
      trustedPaths = loaded.paths;
    }
  }

  const bytes = fs.readFileSync(manifestPath);
  let manifest = null;
  try {
    manifest = JSON.parse(bytes.toString("utf8"));
  } catch {
    // The D4 validator reports the exact JSON reason below.
  }

  const mapped = installerFilesFromManifest(artifactDir, manifest ?? {});
  errors.push(...mapped.errors);
  const existingInstallers = {};
  for (const [architecture, filePath] of Object.entries(mapped.files)) {
    if (fs.existsSync(filePath) && fs.statSync(filePath).isFile()) {
      existingInstallers[architecture] = filePath;
    } else {
      errors.push({
        reason: "asset-missing",
        detail: `${architecture}: installer asset is missing: ${path.basename(filePath)}`,
        exitCode: EXIT.MISSING,
      });
    }
  }

  const validation = await validateManifestBuffer(bytes, {
    signature: fs.readFileSync(signaturePath, "utf8"),
    trustedKeys: trustedTexts,
    channel: options.channel,
    version: options.version,
    requireArches: options.requireArches ?? KNOWN_ARCHES,
    currentVersion: options.currentVersion,
    maxAgeHours: options.maxAgeHours,
    installers: existingInstallers,
  });
  errors.push(...validation.errors);
  checks.push(...validation.checks);

  const installers = [];
  for (const [architecture, filePath] of Object.entries(existingInstallers)) {
    installers.push({
      rid: architecture,
      file: filePath,
      fileName: path.basename(filePath),
      size: fs.statSync(filePath).size,
      sha256: await sha256FileStream(filePath),
      dryRun: path.basename(filePath).endsWith(".dry-run.json"),
    });
  }
  installers.sort((left, right) => (left.rid < right.rid ? -1 : left.rid > right.rid ? 1 : 0));

  const trustedKeys = keySummary(trustedPaths, trustedTexts, options.embeddedKeys);
  const testKey = trustedKeys.some((key) => key.testKey);
  const placeholder = trustedKeys.some((key) => key.placeholder);
  if (placeholder) {
    errors.push({ reason: "placeholder-key", detail: "a trusted key is a placeholder", exitCode: EXIT.REFUSED });
  }
  if (testKey) {
    checks.push({ name: "test-key", pass: true, detail: "dry-run test key" });
  }

  const dryRun = installers.some((installer) => installer.dryRun);
  const requiredAssets = [
    path.basename(manifestPath),
    path.basename(signaturePath),
    ...installers.map((installer) => installer.fileName),
  ];

  return {
    ok: errors.length === 0,
    errors,
    checks,
    artifactDir,
    manifestPath,
    signaturePath,
    manifest,
    manifestBytes: bytes,
    signatureText: fs.readFileSync(signaturePath, "utf8"),
    installers,
    trustedKeys,
    testKey,
    placeholder,
    dryRun,
    requiredAssets,
  };
}
