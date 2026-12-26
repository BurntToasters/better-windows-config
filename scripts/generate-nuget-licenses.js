#!/usr/bin/env node
/**
 * Writes THIRD-PARTY-NOTICES.txt for the NuGet packages that ship in the published apps.
 *
 * Inputs: each product exe project's project.assets.json (written by restore or build).
 * Every product project under src uses only the assets for the selected flavor. A package ships when its target for
 * the chosen RID has runtime, native, resource, or runtimeTargets assets. Build-only and compile-only packages are left out.
 * Some packages ship in another way: a downloaded pack, or files that a build target copies. So each library in the
 * publish folder is looked up as well. One that belongs to no restored package stops the run.
 *
 * License text: read from the local NuGet package cache (NUGET_PACKAGES if set, otherwise
 * %USERPROFILE%\.nuget\packages). The nuspec <license> element names the expression or the file.
 * License files in the package root are added when present. A package with only a license URL is listed with it.
 * No network access.
 *
 * Output is deterministic: packages sort by lowercase id, then by version. The file has no
 * timestamp and no local paths.
 */
import { createHash } from "node:crypto";
import { existsSync, mkdirSync, readFileSync, readdirSync, statSync, writeFileSync } from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { isDirectExecutionOf } from "./direct-execution.mjs";
import { BWC_UPDATE, TOOLS } from "./lib/tools.js";

const SCRIPT = "scripts/generate-nuget-licenses.js";
const REPO_ROOT = path.dirname(path.dirname(fileURLToPath(import.meta.url)));
const DEFAULT_OUTPUT = path.join(REPO_ROOT, "artifacts", "notices", "THIRD-PARTY-NOTICES.txt");
const RID_VALUES = ["win-x64", "win-arm64"];
const FLAVOR_VALUES = ["ship", "e2e"];
const PROJECTS = [
  ...TOOLS.map((tool) => ({ name: tool.project, dir: tool.projectDir, flavorIsolated: tool.flavorIsolated })),
  { name: BWC_UPDATE.project, dir: BWC_UPDATE.projectDir, flavorIsolated: BWC_UPDATE.flavorIsolated },
];
const LIBRARY_FILE_PATTERN = /\.(?:dll|exe|winmd)$/i;
const OWN_FILE_PATTERN = /^(?:Bwc|BetterWindowsConfig)/;
const LICENSE_FILE_PATTERN = /^(licen[cs]e|copying|notice|third[-_ ]?party)/i;
const RULE = "-".repeat(80);

function printHelp() {
  console.log(`Usage:
  node ${SCRIPT} [--rid win-x64|win-arm64] [--out <file>] [--help]

Reads project.assets.json of ${PROJECTS.map((p) => p.name).join(", ")} and writes the
third-party notices for the packages that ship in the published app folder.

Options:
  --rid <rid>     Only packages that ship for this RID. Default: packages for both RIDs.
  --out <file>    Output file. Default: artifacts/notices/THIRD-PARTY-NOTICES.txt.
  --help          Show this help.

Standalone use selects the ship build assets and publish folders. The installer and E2E installer fixture supply
their selected flavor and publish directory.

Exit codes: 0 written, 1 missing assets or license data, 2 argument error.`);
}

export function parseArgs(argv) {
  const options = { rid: null, out: null, help: false };
  const args = argv.slice(2);
  for (let index = 0; index < args.length; index += 1) {
    const arg = args[index];
    if (arg === "--help" || arg === "-h") {
      options.help = true;
      continue;
    }
    if (arg === "--rid" || arg === "--out") {
      if (index + 1 >= args.length || args[index + 1].startsWith("--")) {
        throw new Error(`${arg} requires a value`);
      }
      options[arg.slice(2)] = args[index + 1];
      index += 1;
      continue;
    }
    throw new Error(`unrecognized argument: ${arg}`);
  }
  if (options.rid !== null && !RID_VALUES.includes(options.rid)) {
    throw new Error(`--rid must be one of ${RID_VALUES.join(", ")}; received ${options.rid}`);
  }
  return options;
}

/** NuGet package cache root. NUGET_PACKAGES wins when set, as NuGet itself does. */
export function packagesRoot(env = process.env, homeDir = os.homedir()) {
  const override = typeof env.NUGET_PACKAGES === "string" ? env.NUGET_PACKAGES.trim() : "";
  return override ? path.resolve(override) : path.join(homeDir, ".nuget", "packages");
}

function hasRuntimeAssets(entry) {
  const nonEmpty = (value) => value && typeof value === "object" && Object.keys(value).length > 0;
  return (
    nonEmpty(entry.runtime) ||
    nonEmpty(entry.native) ||
    nonEmpty(entry.resource) ||
    nonEmpty(entry.runtimeTargets)
  );
}

/** Every package a restore put in the cache for a project: its libraries, and the packs the SDK downloads. */
function restoredPackages(assets) {
  const found = [];
  for (const [libraryKey, library] of Object.entries(assets?.libraries ?? {})) {
    const slash = libraryKey.indexOf("/");
    if (library?.type === "package" && slash > 0) found.push({ id: libraryKey.slice(0, slash), version: libraryKey.slice(slash + 1) });
  }
  for (const framework of Object.values(assets?.project?.frameworks ?? {})) {
    for (const pack of framework?.downloadDependencies ?? []) {
      // The SDK pins a pack to one version, written as the range [x, x].
      const exact = String(pack?.version ?? "").match(/^\[([^,\]\s]+)(?:,\s*([^,\]\s]+))?\]$/);
      if (exact && (exact[2] === undefined || exact[2] === exact[1])) found.push({ id: pack.name, version: exact[1] });
    }
  }
  return found;
}

/** Relative paths of all files under a folder. Empty when it does not exist. */
function filesUnder(dir) {
  if (!existsSync(dir)) return [];
  return readdirSync(dir, { recursive: true, withFileTypes: true })
    .filter((entry) => entry.isFile())
    .map((entry) => path.relative(dir, path.join(entry.parentPath, entry.name)).split(path.sep).join("/"))
    .sort(compareStrings);
}

/** The published libraries that are not built from this repository. */
function thirdPartyFiles(publishDir) {
  return filesUnder(publishDir).filter(
    (file) => LIBRARY_FILE_PATTERN.test(file) && !OWN_FILE_PATTERN.test(path.posix.basename(file)),
  );
}

/**
 * Packages that ship for one RID, read from a project.assets.json object.
 * Returns [{ id, version, dirName }] in the assets' own spelling of the id.
 */
export function shippedPackages(assets, rid) {
  const libraries = assets?.libraries ?? {};
  const targets = assets?.targets ?? {};
  const suffix = `/${rid}`;
  const found = new Map();
  for (const [targetKey, entries] of Object.entries(targets)) {
    if (!targetKey.endsWith(suffix)) continue;
    for (const [libraryKey, entry] of Object.entries(entries ?? {})) {
      if (!entry || typeof entry !== "object" || !hasRuntimeAssets(entry)) continue;
      const library = libraries[libraryKey];
      if (!library || library.type !== "package") continue;
      const slash = libraryKey.indexOf("/");
      if (slash <= 0) continue;
      const id = libraryKey.slice(0, slash);
      const version = libraryKey.slice(slash + 1);
      found.set(libraryKey, { id, version });
    }
  }
  return [...found.values()];
}

function decodeXml(text) {
  return text
    .replace(/&lt;/g, "<")
    .replace(/&gt;/g, ">")
    .replace(/&quot;/g, '"')
    .replace(/&apos;/g, "'")
    .replace(/&amp;/g, "&");
}

function xmlText(xml, tag) {
  const match = xml.match(new RegExp(`<${tag}>\\s*([\\s\\S]*?)\\s*</${tag}>`, "i"));
  return match ? decodeXml(match[1].trim()) : null;
}

/** Parses the fields the notice needs from a nuspec. Returns null when there is no nuspec. */
export function parseNuspec(xml) {
  const licenseMatch = xml.match(/<license\b([^>]*)>([\s\S]*?)<\/license>/i);
  let license = null;
  if (licenseMatch) {
    const type = (licenseMatch[1].match(/\btype\s*=\s*"([^"]+)"/i) ?? [])[1] ?? "";
    const value = decodeXml(licenseMatch[2].trim());
    if (type.toLowerCase() === "expression" && value) {
      license = { expression: value, file: null };
    } else if (type.toLowerCase() === "file" && value) {
      license = { expression: null, file: value };
    }
  }
  return {
    license,
    licenseUrl: xmlText(xml, "licenseUrl"),
    projectUrl: xmlText(xml, "projectUrl"),
    authors: xmlText(xml, "authors"),
  };
}

function findNuspec(dir, id) {
  const preferred = path.join(dir, `${id.toLowerCase()}.nuspec`);
  if (existsSync(preferred)) return preferred;
  const other = readdirSync(dir).filter((name) => name.toLowerCase().endsWith(".nuspec")).sort();
  return other.length > 0 ? path.join(dir, other[0]) : null;
}

/** License text from files in the package root. Returns null when none exist. */
function readLicenseFiles(dir, declaredFile) {
  const names = new Set(
    readdirSync(dir).filter((name) => {
      const full = path.join(dir, name);
      return LICENSE_FILE_PATTERN.test(name) && statSync(full).isFile();
    }),
  );
  if (declaredFile) {
    const normalized = path.basename(declaredFile.replace(/\\/g, "/"));
    if (normalized === declaredFile.replace(/\\/g, "/") && existsSync(path.join(dir, normalized))) {
      names.add(normalized);
    }
  }
  const sections = [];
  for (const name of [...names].sort()) {
    const text = readFileSync(path.join(dir, name), "utf8").replace(/\r\n?/g, "\n").trim();
    if (text) sections.push({ name, text });
  }
  return sections.length > 0 ? sections : null;
}

/**
 * Reads one package from the cache. Throws when the package is missing or names no license
 * (expression, file, or URL), because a shipped notice cannot be complete without one.
 */
export function readPackageLicense(cacheRoot, id, version) {
  const dir = path.join(cacheRoot, id.toLowerCase(), version);
  if (!existsSync(dir)) {
    throw new Error(
      `package ${id} ${version} is not in the NuGet cache (${id.toLowerCase()}\\${version}). Restore the solution first.`,
    );
  }
  const nuspecPath = findNuspec(dir, id);
  if (!nuspecPath) {
    throw new Error(`package ${id} ${version} has no .nuspec in the NuGet cache`);
  }
  const meta = parseNuspec(readFileSync(nuspecPath, "utf8"));
  if (!meta.license && !meta.licenseUrl) {
    throw new Error(
      `package ${id} ${version} declares no license expression, file, or URL in its nuspec`,
    );
  }
  const files = readLicenseFiles(dir, meta.license?.file);
  if (meta.license?.file && !files) {
    throw new Error(
      `package ${id} ${version} declares license file ${meta.license.file}, which is not in the cache`,
    );
  }
  return {
    id,
    version,
    expression: meta.license?.expression ?? null,
    licenseUrl: meta.licenseUrl,
    projectUrl: meta.projectUrl,
    authors: meta.authors,
    files,
  };
}

function compareStrings(a, b) {
  if (a < b) return -1;
  if (a > b) return 1;
  return 0;
}

/** Renders the notices text. Pure: the same input always gives the same bytes. */
export function renderNotices(packages, { rids }) {
  const lines = [];
  lines.push("Better Windows Config - third-party notices");
  lines.push("==========================================");
  lines.push("");
  lines.push(
    `This file lists the NuGet packages that ship in the published application folder (${rids.join(", ")}).`,
  );
  lines.push(
    "Better Windows Config is licensed under the Mozilla Public License 2.0 (see LICENSE).",
  );
  lines.push(
    "Each package below keeps its own license. The text is copied from the package, or the",
  );
  lines.push("declared license is listed when the package ships no license file.");
  lines.push("");
  lines.push(`Packages: ${packages.length}`);
  lines.push("");
  for (const pkg of packages) {
    lines.push(RULE);
    lines.push(`Package: ${pkg.id} ${pkg.version}`);
    lines.push(`License: ${pkg.expression ?? (pkg.files ? "see license text below" : "see license URL")}`);
    if (pkg.licenseUrl) lines.push(`License URL: ${pkg.licenseUrl}`);
    if (pkg.projectUrl) lines.push(`Project URL: ${pkg.projectUrl}`);
    if (pkg.authors) lines.push(`Authors: ${pkg.authors}`);
    lines.push(`Used by: ${pkg.usedBy.join(", ")}`);
    lines.push("");
    if (pkg.files) {
      for (const section of pkg.files) {
        if (pkg.files.length > 1) {
          lines.push(`--- ${section.name} ---`);
        }
        lines.push(section.text);
        lines.push("");
      }
    } else {
      lines.push(
        `No license file ships in this package. The ${pkg.expression ? "declared license expression" : "license at the URL"} above applies.`,
      );
      lines.push("");
    }
  }
  return `${lines.join("\n").replace(/\n+$/, "")}\n`;
}

/** The default publish folder for one flavor and RID. */
function defaultPublishDirectory(root, rid, flavor) {
  const folder = flavor === "e2e" ? `${rid}-e2e` : rid;
  return path.join(root, "publish", folder);
}

/** The .NET runtime version the published app ships, from its runtimeconfig. Null when not published. */
export function publishedRuntimeVersion(root, rid, publishDir = null, flavor = "ship") {
  const configDirectory = publishDir ?? defaultPublishDirectory(root, rid, flavor);
  const configPath = path.join(configDirectory, "BetterWindowsConfig.runtimeconfig.json");
  if (!existsSync(configPath)) return null;
  const config = JSON.parse(readFileSync(configPath, "utf8"));
  const frameworks = config?.runtimeOptions?.includedFrameworks ?? [];
  const netcore = frameworks.find((framework) => framework?.name === "Microsoft.NETCore.App");
  return typeof netcore?.version === "string" ? netcore.version : null;
}

/**
 * Adds the packages that ship but have no runtime assets in project.assets.json: each restored package that holds a
 * published library of no listed package, and the NativeAOT runtime that is linked into the updater. Throws when a
 * published library belongs to no restored package, because its notice would be missing.
 */
function addRemainingPackages({ publishDir, rid, cacheRoot, restored, byKey, addEntry }) {
  const addPackage = ({ id, version, users }) => {
    for (const user of users) addEntry(id, version, user);
  };
  const otherRids = RID_VALUES.filter((value) => value !== rid);
  const forRid = ({ id }) => !otherRids.some((other) => id.toLowerCase().endsWith(`.${other}`));
  const libraryNames = ({ id, version }) =>
    new Set(filesUnder(path.join(cacheRoot, id.toLowerCase(), version)).map((file) => path.posix.basename(file).toLowerCase()));

  if (existsSync(path.join(publishDir, BWC_UPDATE.exe))) {
    const id = `Microsoft.NETCore.App.Runtime.NativeAOT.${rid}`;
    const runtime = [...restored.values()].find((pkg) => pkg.id.toLowerCase() === id.toLowerCase());
    if (!runtime) {
      throw new Error(`${BWC_UPDATE.exe} is published, but ${id} is in no project.assets.json. Restore with --runtime ${rid}.`);
    }
    addPackage(runtime);
  }

  const listed = new Set();
  for (const pkg of [...byKey.values()].filter(forRid)) {
    for (const name of libraryNames(pkg)) listed.add(name);
  }
  const open = thirdPartyFiles(publishDir).filter((file) => !listed.has(path.posix.basename(file).toLowerCase()));
  if (open.length === 0) return;
  const candidates = [...restored.values()].filter(forRid).map((pkg) => ({ pkg, names: libraryNames(pkg) }));
  const unknown = [];
  for (const file of open) {
    const holders = candidates.filter(({ names }) => names.has(path.posix.basename(file).toLowerCase()));
    if (holders.length === 0) unknown.push(file);
    for (const { pkg } of holders) addPackage(pkg);
  }
  if (unknown.length > 0) {
    throw new Error(`these published files belong to no restored package, so their notices would be missing: ${unknown.join(", ")}`);
  }
}

/**
 * Collects the shipped packages across the product app projects, reads their licenses, and writes the
 * notices file. Returns the summary. Throws with a message a user can act on.
 */
export function generateNugetNotices({
  root = REPO_ROOT,
  rid = null,
  outPath = DEFAULT_OUTPUT,
  cacheRoot = packagesRoot(),
  flavor = "ship",
  publishDir = null,
} = {}) {
  if (!FLAVOR_VALUES.includes(flavor)) {
    throw new Error(`flavor must be one of ${FLAVOR_VALUES.join(", ")}; received ${flavor}`);
  }
  if (publishDir !== null && (!rid || typeof publishDir !== "string" || !publishDir.trim())) {
    throw new Error("publishDir requires a nonempty rid and directory");
  }
  const rids = rid ? [rid] : RID_VALUES;
  const byKey = new Map();
  const windowsAppSdkVersions = new Map();
  // Restored packages by "id/version", each with the projects that use it.
  const restored = new Map();
  const addEntry = (id, version, usedBy) => {
    const key = `${id.toLowerCase()}/${version}`;
    const existing = byKey.get(key) ?? { id, version, usedBy: new Set() };
    existing.usedBy.add(usedBy);
    byKey.set(key, existing);
  };
  for (const project of PROJECTS) {
    const flavorDirectory = project.flavorIsolated ? (flavor === "e2e" ? "E2E" : "ship") : null;
    const assetsPath = path.join(
      root,
      project.dir,
      "obj",
      ...(flavorDirectory ? [flavorDirectory] : []),
      "project.assets.json",
    );
    if (!existsSync(assetsPath)) {
      const restoreHint = rid
        ? `Run node scripts/dotnet-build.js --rid ${rid} --flavor ${flavor} first, or dotnet restore.`
        : `Restore both RIDs, or run node scripts/dotnet-build.js separately for each RID with --flavor ${flavor}.`;
      throw new Error(
        `${project.name}: ${path.relative(root, assetsPath)} is missing for ${flavor} flavor. ${restoreHint}`,
      );
    }
    const assets = JSON.parse(readFileSync(assetsPath, "utf8"));
    for (const pkg of restoredPackages(assets)) {
      const key = `${pkg.id.toLowerCase()}/${pkg.version}`;
      const entry = restored.get(key) ?? { ...pkg, users: new Set() };
      entry.users.add(project.name);
      restored.set(key, entry);
    }
    for (const libraryKey of Object.keys(assets.libraries ?? {})) {
      const match = libraryKey.match(/^Microsoft\.WindowsAppSDK\/(.+)$/);
      if (match) {
        const users = windowsAppSdkVersions.get(match[1]) ?? new Set();
        users.add(project.name);
        windowsAppSdkVersions.set(match[1], users);
      }
    }
    for (const targetRid of rids) {
      const packages = shippedPackages(assets, targetRid);
      if (packages.length === 0 && !Object.keys(assets.targets ?? {}).some((key) => key.endsWith(`/${targetRid}`))) {
        throw new Error(
          `${project.name}: no ${targetRid} target in ${path.relative(root, assetsPath)}. Restore with --runtime ${targetRid}.`,
        );
      }
      for (const pkg of packages) {
        addEntry(pkg.id, pkg.version, project.name);
      }
    }
  }

  // Shipped but not library entries in project.assets.json. The Windows App SDK runtime package
  // only contributes build targets, and the self-contained .NET runtime pack is a known framework
  // that the SDK applies at publish time. Their versions come from the shipped output instead.
  for (const [version, users] of windowsAppSdkVersions) {
    addEntry("Microsoft.WindowsAppSDK.Runtime", version, [...users].sort(compareStrings).join(", "));
  }
  const runtimePackNotes = [];
  const runtimeVersions = new Map();
  for (const targetRid of rids) {
    const selectedPublishDir = publishDir ?? defaultPublishDirectory(root, targetRid, flavor);
    const runtimeConfigPath = path.join(selectedPublishDir, "BetterWindowsConfig.runtimeconfig.json");
    const version = publishedRuntimeVersion(root, targetRid, selectedPublishDir, flavor);
    runtimeVersions.set(targetRid, version);
    if (version) {
      addEntry(`Microsoft.NETCore.App.Runtime.${targetRid}`, version, `${targetRid} published output`);
    } else if (rid) {
      const reason = existsSync(runtimeConfigPath)
        ? "does not include Microsoft.NETCore.App"
        : "is missing";
      throw new Error(
        `${path.relative(root, runtimeConfigPath)} ${reason}, so the ${flavor} .NET runtime version is unknown. Run node scripts/dotnet-build.js --rid ${targetRid} --flavor ${flavor} first.`,
      );
    } else {
      runtimePackNotes.push(`${targetRid}: .NET runtime pack skipped (${path.relative(root, runtimeConfigPath)} not built)`);
    }
  }

  for (const targetRid of rids) {
    if (runtimeVersions.get(targetRid)) {
      addRemainingPackages({ publishDir: publishDir ?? defaultPublishDirectory(root, targetRid, flavor), rid: targetRid, cacheRoot, restored, byKey, addEntry });
    }
  }

  const packages = [...byKey.values()]
    .sort((a, b) => compareStrings(a.id.toLowerCase(), b.id.toLowerCase()) || compareStrings(a.version, b.version))
    .map((entry) => ({
      ...readPackageLicense(cacheRoot, entry.id, entry.version),
      usedBy: [...entry.usedBy].sort(compareStrings),
    }));

  const publishedRids = rids.filter((targetRid) => runtimeVersions.get(targetRid));
  const text = renderNotices(packages, { rids: publishedRids.length > 0 ? publishedRids : rids });
  mkdirSync(path.dirname(outPath), { recursive: true });
  writeFileSync(outPath, text, "utf8");
  return {
    outPath,
    runtimePackNotes,
    packageCount: packages.length,
    withoutLicenseFile: packages.filter((pkg) => !pkg.files).map((pkg) => `${pkg.id} ${pkg.version}`),
    sha256: createHash("sha256").update(text, "utf8").digest("hex"),
  };
}

function main(argv = process.argv) {
  let options;
  try {
    options = parseArgs(argv);
  } catch (error) {
    console.error(`generate-nuget-licenses: ${error instanceof Error ? error.message : String(error)}`);
    console.error(`Try: node ${SCRIPT} --help`);
    return 2;
  }
  if (options.help) {
    printHelp();
    return 0;
  }
  try {
    const outPath = options.out ? path.resolve(options.out) : DEFAULT_OUTPUT;
    const summary = generateNugetNotices({ rid: options.rid, outPath });
    console.log(
      `generate-nuget-licenses: wrote ${summary.packageCount} package(s) to ${path.relative(REPO_ROOT, summary.outPath) || summary.outPath}`,
    );
    console.log(`generate-nuget-licenses: sha256 ${summary.sha256}`);
    for (const note of summary.runtimePackNotes) {
      console.log(`generate-nuget-licenses: ${note}`);
    }
    if (summary.withoutLicenseFile.length > 0) {
      console.log(
        `generate-nuget-licenses: ${summary.withoutLicenseFile.length} package(s) declare a license but ship no license file: ${summary.withoutLicenseFile.join(", ")}`,
      );
    }
    return 0;
  } catch (error) {
    console.error(`generate-nuget-licenses: FAIL: ${error instanceof Error ? error.message : String(error)}`);
    return 1;
  }
}

if (isDirectExecutionOf(import.meta.url)) {
  process.exitCode = main();
}
