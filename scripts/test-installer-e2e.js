#!/usr/bin/env node
/**
 * Proves the real in-app update with the real NSIS installer (not the stand-in).
 *
 * Builds two unsigned E2E-flavor installers: A at the package.json version, and B at the next patch version. B's
 * payload is published with the higher version into publish/<rid>-e2e-next, so package.json and the tracked version
 * files are never changed. Then runs the Installer tests (tests/Bwc.E2E/Installer) with the paths in the environment.
 * Those tests install A silently, press Download and Install in the Hub, and check the update.
 *
 * Four earlier layouts are also installed and updated directly to A: the two-tool 0.1.x layout (R1), a two-tool 0.2.x
 * layout before Services, a three-tool 0.3.0 layout before Secpol, and a four-tool 0.4.2 layout before Task Scheduler. Each
 * exercises rollback before a successful retry.
 * Their payloads and NSIS source copies live under artifacts/ and are never visible to the release build. The separate
 * ordinary A-to-B update and rollback cases continue to use synthetic next-patch B.
 *
 * Usage: node scripts/test-installer-e2e.js --rid win-arm64|win-x64 [--prepare]
 *
 * --prepare builds A and B the same way and stops: it writes artifacts/e2e/installer-inputs.json (paths, versions,
 * sizes, SHA-256, rid) for the Elevated machine-mode tests (docs/elevated-runner.md) and runs no test. Those tests read
 * the file and report NOT RUN when it is missing, stale, or for another rid.
 *
 * Output: artifacts/e2e/installer-update.json is the human-facing summary alias. Each invocation writes a distinct
 * artifacts/e2e/installer-update-runs/<rid>-<runId>.json first. Exit 0 only when the owned result matches this invocation
 * and every required proof and child status passes. Failure modes:
 * docs/failure-modes/installer-e2e.md. Needs NSIS (makensis) and must run unelevated.
 */
import { spawnSync } from "node:child_process";
import { createHash, randomBytes } from "node:crypto";
import { existsSync, mkdirSync, readFileSync, rmSync, statSync, writeFileSync } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { isDirectExecutionOf } from "./direct-execution.mjs";
import { elevationState } from "./elevated-runner/elevation.mjs";
import {
  auditNsisSource,
  findMakensis,
  isNsisTooOld,
  listPublishFiles,
  makensisArgs,
  readNsisVersion,
  REQUIRED_PUBLISH_FILES as BUILD_REQUIRED_PUBLISH_FILES,
  SIGNING_DEFINE_NAMES,
  validatePayload,
  buildPayloadNsh,
} from "./build-installer.js";
import { generateNugetNotices } from "./generate-nuget-licenses.js";
import { checkPublishFlavor, checkSetupManifestLevel, formatFlavorReport } from "./flavor-metadata.js";
import { buildEnvironment } from "./lib/build-environment.js";
import { e2eHostEnvironment } from "./lib/test-run.js";
import { BWC_UPDATE, TOOLS } from "./lib/tools.js";
import { installUpdateOutputs, removeStaleFileLists, updateStagingDir } from "./lib/update-publish.js";
import { parsePackageVersion } from "./sync-version-helpers.js";

const SCRIPT = "scripts/test-installer-e2e.js";
const REPO_ROOT = path.dirname(path.dirname(fileURLToPath(import.meta.url)));
const RID_PLATFORMS = new Map([
  ["win-x64", "x64"],
  ["win-arm64", "ARM64"],
]);
const RID_ARCH = new Map([
  ["win-x64", "x64"],
  ["win-arm64", "arm64"],
]);
const PUBLISH_PROJECTS = [...TOOLS, BWC_UPDATE].map((tool) => tool.projectFile);
const UPDATE_PROJECT = BWC_UPDATE.projectFile;
const REQUIRED_PUBLISH_FILES = ["BetterWindowsConfig.dll", ...BUILD_REQUIRED_PUBLISH_FILES];
const NSIS_SCRIPT = path.join(REPO_ROOT, "installer", "bwc.nsi");
// The 0.1.x layout (R1): a fixed version below the 0.2.x release line.
const OLD_LAYOUT_VERSION = "0.1.99";
// The pre-Services 0.2.x layout has Hub + Regedit + Gpedit, with no Services app or SCM engine.
const TWO_TOOL_LAYOUT_VERSION = "0.2.99";
const THREE_TOOL_LAYOUT_VERSION = "0.3.0";
const FOUR_TOOL_LAYOUT_VERSION = "0.4.2";
const TASKSCHD_FILES = "BwcTaskschd|Bwc\\.Taskschd|Bwc\\.TaskScheduler";
const OLDER_TOOL_FILES = `BwcSecpol|Bwc\\.Secpol|Bwc\\.SecurityPolicy|${TASKSCHD_FILES}`;
const TASKSCHD_OUTPUTS = ["BwcTaskschd.exe", "BwcTaskschd.dll", "Bwc.Taskschd.dll", "Bwc.TaskScheduler.dll"];
const OLD_LAYOUT_DROPPED_FILE = new RegExp(`(?:^|[\\\\/])(?:BwcGpedit\\.|BwcServices\\.|Bwc\\.Services\\.|Bwc\\.Scm\\.|${OLDER_TOOL_FILES}\\.)`, "i");
const TWO_TOOL_LAYOUT_DROPPED_FILE = new RegExp(`(?:^|[\\\\/])(?:BwcServices\\.|Bwc\\.Services\\.|Bwc\\.Scm\\.|${OLDER_TOOL_FILES}\\.)`, "i");
const THREE_TOOL_LAYOUT_DROPPED_FILE = new RegExp(`(?:^|[\\\\/])(?:${OLDER_TOOL_FILES}\\.)`, "i");
const FOUR_TOOL_LAYOUT_DROPPED_FILE = new RegExp(`(?:^|[\\\\/])(?:(?:${TASKSCHD_FILES})\\.|bwc-taskschd\\.)`, "i");
const OLD_LAYOUT_KEPT_EXES = ["BetterWindowsConfig.exe", "BwcRegedit.exe", "BwcUpdate.exe"];
const TWO_TOOL_LAYOUT_KEPT_EXES = ["BetterWindowsConfig.exe", "BwcRegedit.exe", "BwcGpedit.exe", "BwcUpdate.exe"];
const THREE_TOOL_LAYOUT_KEPT_EXES = [...TWO_TOOL_LAYOUT_KEPT_EXES, "BwcServices.exe"];
const FOUR_TOOL_LAYOUT_KEPT_EXES = [...THREE_TOOL_LAYOUT_KEPT_EXES, "BwcSecpol.exe"];
// Checks the result must hold and pass, so a run where a required case was skipped or filtered out cannot pass (121, 125 to 140).
const REQUIRED_PROOF_CHECKS = [
  "old.a.noGpeditExe",
  "old.a.noServicesExe",
  "old.a.servicesShortcutAbsent",
  "old.a.noSecpolExe",
  "old.a.secpolShortcutAbsent",
  "old.rollback.payloadRestored",
  "old.rollback.shortcutsRestored",
  "old.rollback.userData",
  "old.installer.ran",
  "old.installed.version",
  "old.after.hub.version",
  "old.after.regedit.version",
  "old.after.shortcuts",
  "old.after.gpedit.starts",
  "old.after.services.starts",
  "old.after.services.version",
  "old.after.secpol.version",
  "old.after.secpol.starts",
  "old.after.taskschd.version",
  "old.after.taskschd.starts",
  "old.after.userData",
  "old.uninstall.payload",
  "old.uninstall.registration",
  "old.uninstall.shortcuts",
  "old.uninstall.userData",
  "old02.before.serviceAbsent",
  "old02.before.shortcutAbsent",
  "old02.before.secpolAbsent",
  "old02.before.secpolShortcutAbsent",
  "old02.before.shortcuts",
  "old02.before.manifest",
  "old02.before.hubVersion",
  "old02.before.hubStatus",
  "old02.before.hub.secpolStatus",
  "old02.rollback.payloadRestored",
  "old02.rollback.shortcutsRestored",
  "old02.rollback.userData",
  "old02.after.setup",
  "old02.after.shortcuts",
  "old02.after.targets",
  "old02.after.icons",
  "old02.after.aumid",
  "old02.after.hub.version",
  "old02.after.regedit.version",
  "old02.after.gpedit.version",
  "old02.after.services.version",
  "old02.after.secpol.version",
  "old02.after.taskschd.version",
  "old02.after.manifest",
  "old02.after.userData",
  "old02.after.hub.serviceStatus",
  "old02.after.services.starts",
  "old02.after.hub.secpolStatus",
  "old02.after.secpol.starts",
  "old02.after.hub.taskschdStatus",
  "old02.after.taskschd.starts",
  "old02.uninstall.payload",
  "old02.uninstall.registration",
  "old02.uninstall.shortcuts",
  "old02.uninstall.userData",
  "old03.before.secpolAbsent",
  "old03.before.secpolShortcutAbsent",
  "old03.before.taskschdAbsent",
  "old03.before.taskschdShortcutAbsent",
  "old03.before.shortcuts",
  "old03.before.manifest",
  "old03.before.hubVersion",
  "old03.before.hub.secpolStatus",
  "old03.before.hub.taskschdStatus",
  "old03.rollback.payloadRestored",
  "old03.rollback.shortcutsRestored",
  "old03.rollback.userData",
  "old03.after.setup",
  "old03.after.shortcuts",
  "old03.after.targets",
  "old03.after.icons",
  "old03.after.aumid",
  "old03.after.hub.version",
  "old03.after.regedit.version",
  "old03.after.gpedit.version",
  "old03.after.services.version",
  "old03.after.secpol.version",
  "old03.after.taskschd.version",
  "old03.after.manifest",
  "old03.after.userData",
  "old03.after.hub.serviceStatus",
  "old03.after.hub.secpolStatus",
  "old03.after.services.starts",
  "old03.after.secpol.starts",
  "old03.after.hub.taskschdStatus",
  "old03.after.taskschd.starts",
  "old03.uninstall.payload",
  "old03.uninstall.registration",
  "old03.uninstall.shortcuts",
  "old03.uninstall.userData",
  "old04.before.taskschdAbsent",
  "old04.before.taskschdShortcutAbsent",
  "old04.before.shortcuts",
  "old04.before.manifest",
  "old04.before.hubVersion",
  "old04.before.hub.taskschdStatus",
  "old04.rollback.payloadRestored",
  "old04.rollback.shortcutsRestored",
  "old04.rollback.userData",
  "old04.after.setup",
  "old04.after.shortcuts",
  "old04.after.targets",
  "old04.after.icons",
  "old04.after.aumid",
  "old04.after.hub.version",
  "old04.after.regedit.version",
  "old04.after.gpedit.version",
  "old04.after.services.version",
  "old04.after.secpol.version",
  "old04.after.taskschd.version",
  "old04.after.manifest",
  "old04.after.userData",
  "old04.after.hub.serviceStatus",
  "old04.after.hub.secpolStatus",
  "old04.after.services.starts",
  "old04.after.secpol.starts",
  "old04.after.hub.taskschdStatus",
  "old04.after.taskschd.starts",
  "old04.uninstall.payload",
  "old04.uninstall.registration",
  "old04.uninstall.shortcuts",
  "old04.uninstall.userData",
  "upfail.filesRestored",
  "upfail.heldFileInPlace",
  "upfail.rolledBack",
  "latefail.registrationRestored",
  "latefail.shortcutsRestored",
  "latefailsub.filesRestored",
  "latefailsub.userFileKept",
  "serialize.payloadMatchesB",
  "serialize.complete",
  "upstale.staleFileGone",
  "uninstallBackup.oldRemoved",
  "cutswap.payload",
  "cutmoveout.payload",
  "cutfirst.payload",
  "cutlate.payload",
  "cutuninst.payload",
  "cutswap.cutVersionGone",
  "cutswap.userFileKept",
  "cutheld.backupKept",
  "cutheld.othersBack",
  "cutheld.rerun.payload",
  "cutreal.cut",
  "cutreal.state",
  "cutreal.payload",
  "cutrollback.cut",
  "cutrollback.state",
  "cutrollback.payload",
  "cutforeign.refused",
  "cutforeign.unchanged",
  "refused.quiet.hub",
  "refused.newer.hub",
  "refused.parentPid.hub",
  "stageheld.refused",
  "stageheld.noSwap",
  "stageheld.rerun.payload",
  "stagefail.first.stagingGone",
  "stagefail.first.nothingInstalled",
  "stagefail.upgrade.stagingGone",
  "stagefail.upgrade.unchanged",
  "regedit.hub.refusesWhileToolsOpen",
  "regedit.hub.installsNothing",
];
const LICENSE_FILE = path.join(REPO_ROOT, "LICENSE");
const ICON_FILE = path.join(REPO_ROOT, "resources", "bwc.ico");
const INSTALLER_DIR = path.join(REPO_ROOT, "artifacts", "installer");
const E2E_DIR = path.join(REPO_ROOT, "artifacts", "e2e");
const RESULT_ALIAS_PATH = path.join(E2E_DIR, "installer-update.json");
const INPUTS_PATH = path.join(E2E_DIR, "installer-inputs.json");
const INPUTS_SCHEMA = 1;
const DOTNET_FALLBACK = "C:\\Program Files\\dotnet\\dotnet.exe";
const NSIS_X86_HOME = path.join(process.env["ProgramFiles(x86)"] ?? "", "NSIS");
const EXIT_USAGE = 2;
const EXIT_NSIS_MISSING = 3;

/** The result path owned by one driver invocation, never the shared summary alias. */
export function installerResultPath(outputDirectory, rid, runId) {
  if (!RID_PLATFORMS.has(rid)) {
    throw new Error(`installer-e2e: unsupported result rid ${rid}`);
  }
  if (typeof runId !== "string" || !/^[A-Za-z0-9_-]{1,64}$/.test(runId)) {
    throw new Error("installer-e2e: result run id must contain 1 to 64 letters, digits, hyphens, or underscores");
  }
  return path.join(outputDirectory, "installer-update-runs", `${rid}-${runId}.json`);
}

/** Problems that make an installer E2E artifact invalid for a particular child invocation. */
export function installerResultProblems(document, expected, childStatus, requiredChecks) {
  const problems = [];
  const record = document !== null && typeof document === "object" && !Array.isArray(document) ? document : {};
  if (record.schema !== 1) problems.push(`result schema is ${JSON.stringify(record.schema)}, expected 1`);
  for (const key of ["rid", "flavor", "runId"]) {
    if (record[key] !== expected[key]) problems.push(`${key} is ${JSON.stringify(record[key])}, expected ${JSON.stringify(expected[key])}`);
  }
  const versions = record.versions !== null && typeof record.versions === "object" && !Array.isArray(record.versions) ? record.versions : {};
  for (const key of Object.keys(expected.versions ?? {})) {
    if (versions[key] !== expected.versions[key]) {
      problems.push(`versions.${key} is ${JSON.stringify(versions[key])}, expected ${JSON.stringify(expected.versions[key])}`);
    }
  }
  if (record.pass !== true) problems.push(`result pass is ${JSON.stringify(record.pass)}, expected true`);

  const checks = Array.isArray(record.checks) ? record.checks : [];
  if (checks.length === 0) problems.push("result checks are missing or empty");
  const failed = checks.filter((check) => check === null || typeof check !== "object" || check.pass !== true);
  if (failed.length > 0) problems.push(`${failed.length} result check(s) are not passed`);
  if (!Array.isArray(requiredChecks) || requiredChecks.length === 0) {
    problems.push("required proof checks are missing");
  } else {
    for (const id of requiredChecks) {
      if (!checks.some((check) => check !== null && typeof check === "object" && check.id === id && check.pass === true)) {
        problems.push(`required proof check ${id} is missing or not passed`);
      }
    }
  }
  if (childStatus !== 0) problems.push(`child test status is ${JSON.stringify(childStatus)}, expected 0`);
  return problems;
}

const usage = `Usage: node ${SCRIPT} --rid win-arm64|win-x64 [--prepare]

Builds unsigned E2E installers A (package.json version) and B (next patch), plus 0.1.99, 0.2.99, and 0.3.0 historical
layouts. Each historical layout is upgraded to A with a failed attempt and rollback followed by a successful retry. It also
runs the ordinary in-app update from A to synthetic B through the Hub, a case with BwcRegedit and BwcGpedit open, an uninstall,
the refusal to install over a newer version, and the refusal of the E2E /MACHINE switch without an elevated token. The E2E installer is the
per-user sandbox, so everything here runs unelevated; the per-machine proof is the elevated runner (docs/installer.md).

Options:
  --rid win-x64|win-arm64   Required. The app runtime identifier.
  --prepare                 Build A and B (not the old layout), write artifacts/e2e/installer-inputs.json, run no test. Run this
                            (unelevated) right before the elevated runner: the Elevated installer tests read the file.
  --help                    Show this help.

Output: artifacts/e2e/installer-update.json (--prepare: artifacts/e2e/installer-inputs.json)
Exit codes: 0 pass, 1 fail, 2 usage or environment error, ${EXIT_NSIS_MISSING} NSIS (makensis) missing.
`;

function parseArgs(argv) {
  const options = { rid: undefined, help: false, prepare: false };
  for (let index = 0; index < argv.length; index += 1) {
    const arg = argv[index];
    if (arg === "--help" || arg === "-h") {
      options.help = true;
      continue;
    }
    if (arg === "--prepare") {
      options.prepare = true;
      continue;
    }
    if (arg === "--rid") {
      const value = argv[index + 1];
      if (value === undefined || value.startsWith("--")) {
        throw new Error("--rid requires win-x64 or win-arm64.");
      }
      options.rid = value;
      index += 1;
      continue;
    }
    throw new Error(`Unknown argument '${arg}'.`);
  }
  return options;
}

/** The next patch version, for example 0.1.0 -> 0.1.1. Prerelease versions are refused. */
export function nextPatchVersion(version) {
  parsePackageVersion(version);
  if (version.includes("-")) {
    throw new Error(`The installer E2E needs a plain X.Y.Z version; package.json has ${version}.`);
  }
  const [major, minor, patch] = version.split(".").map(Number);
  return `${major}.${minor}.${patch + 1}`;
}

/** Compares two plain X.Y.Z versions: negative, zero, or positive like a - b. */
function compareVersions(a, b) {
  const left = a.split(".").map(Number);
  const right = b.split(".").map(Number);
  for (let index = 0; index < 3; index += 1) {
    if (left[index] !== right[index]) {
      return left[index] - right[index];
    }
  }
  return 0;
}

function stamp(date) {
  return date.toISOString().replace(/[-:]/g, "").replace(/\.\d{3}Z$/, "Z");
}

function readPackageVersion() {
  return JSON.parse(readFileSync(path.join(REPO_ROOT, "package.json"), "utf8")).version;
}

function dotnetCommand() {
  if (existsSync(DOTNET_FALLBACK)) {
    const probe = spawnSync("dotnet", ["--version"], { encoding: "utf8", windowsHide: true });
    if (probe.error && probe.error.code === "ENOENT") {
      return DOTNET_FALLBACK;
    }
  }
  return "dotnet";
}

/** Finds makensis on PATH, through NSIS_HOME, or in the 32-bit Program Files folder where the NSIS installer puts it. */
function locateMakensis() {
  let found = findMakensis();
  if (!found.path && existsSync(path.join(NSIS_X86_HOME, "makensis.exe"))) {
    process.env.NSIS_HOME = NSIS_X86_HOME;
    found = findMakensis();
  }
  return found;
}

function runOrFail(command, args, options, label) {
  const result = spawnSync(command, args, { windowsHide: true, ...options });
  if (result.error || result.status !== 0) {
    const detail = result.error ? result.error.message : `exit code ${result.status}`;
    throw new Error(`${label} failed: ${detail}`);
  }
  return result;
}

/** Builds A with the repository's own installer script (publish reused or made by dotnet-build.js). */
function buildInstallerA(rid) {
  console.log(`installer-e2e: building installer A (${rid}, e2e) with scripts/build-installer.js`);
  runOrFail(
    process.execPath,
    [path.join(REPO_ROOT, "scripts", "build-installer.js"), "--rid", rid, "--flavor", "e2e"],
    { cwd: REPO_ROOT, stdio: "inherit", env: { ...process.env, SKIP_WIN_CODESIGN: "1" } },
    "building installer A",
  );
}

/**
 * Publishes B's payload with the next version, into publish/<rid>-e2e-next. The same projects and flags as
 * dotnet-build.js, with -p:Version and -p:FileVersion on the command line, so no tracked file changes.
 */
function publishB(rid, version, outDir) {
  const platform = RID_PLATFORMS.get(rid);
  const fileVersion = parsePackageVersion(version).fileVersion;
  rmSync(outDir, { recursive: true, force: true });
  const dotnet = dotnetCommand();
  for (const project of PUBLISH_PROJECTS) {
    console.log(`installer-e2e: publishing ${project} as ${version} into ${path.relative(REPO_ROOT, outDir)}`);
    // The NativeAOT helper is published away from the shared folder: a publish with -o set to it deletes the runtime
    // files of the Hub that an earlier CoreCLR publish of the helper had written (update-elevation.md HN25).
    const staged = project === UPDATE_PROJECT;
    const target = staged ? updateStagingDir(outDir) : outDir;
    if (staged) {
      rmSync(target, { recursive: true, force: true });
      removeStaleFileLists({
        projectDir: path.dirname(path.join(REPO_ROOT, project)),
        projectFile: path.basename(project),
        platform,
        rid,
        flavor: "e2e",
      });
    }
    runOrFail(
      dotnet,
      [
        "publish",
        path.join(REPO_ROOT, project),
        "-c",
        "Release",
        "-r",
        rid,
        `-p:Platform=${platform}`,
        "-p:PublishReadyToRun=true",
        "-p:BwcFlavor=E2E",
        `-p:Version=${version}`,
        `-p:FileVersion=${fileVersion}`,
        "-o",
        target,
        "--nologo",
      ],
      {
        cwd: REPO_ROOT,
        stdio: "inherit",
        // vswhere.exe on PATH, for the NativeAOT link of BwcUpdate (update-elevation.md HN23).
        env: { ...buildEnvironment(process.env), MSBUILDDISABLENODEREUSE: "1", DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER: "1" },
      },
      `publishing ${project}`,
    );
    if (staged) {
      installUpdateOutputs(target, outDir);
      rmSync(target, { recursive: true, force: true });
    }
  }

  const flavor = checkPublishFlavor(outDir, "e2e");
  for (const line of formatFlavorReport(flavor)) {
    console.log(line);
  }
  if (!flavor.ok) {
    throw new Error(`flavor check failed for ${path.basename(outDir)}: ${flavor.problems[0]}`);
  }
  for (const name of REQUIRED_PUBLISH_FILES) {
    if (!existsSync(path.join(outDir, name))) {
      throw new Error(`the publish folder is missing ${name}`);
    }
  }
  const dllVersion = productVersionOf(path.join(outDir, "BetterWindowsConfig.dll"));
  if (dllVersion !== version) {
    throw new Error(`the ${path.basename(outDir)} payload reports version ${dllVersion}, expected ${version}`);
  }
}

/** The ProductVersion of a file, read with PowerShell (no native reader in Node). */
function productVersionOf(filePath) {
  const script = `(Get-Item -LiteralPath '${filePath.replace(/'/g, "''")}').VersionInfo.ProductVersion`;
  const result = spawnSync("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", script], {
    encoding: "utf8",
    windowsHide: true,
  });
  const text = String(result.stdout ?? "").trim();
  return text.split("+")[0].trim();
}

/**
 * A historical NSIS source copy without the shortcut and AUMID statements for the omitted tools, and with BWC_ROOT pointing
 * at the real installer folder (the copy lives elsewhere). Every expected source statement must occur once, so an edit that
 * changes the installer cannot silently turn a two-tool fixture into a four-shortcut setup. The source file is never written.
 */
function layoutNsisSource(text, installerDir, omittedTools) {
  const root = /^\s*!define\s+BWC_ROOT\s+"\$\{__FILEDIR__\}"\s*$/;
  const statements = omittedTools.flatMap((tool) => [
    { name: `the ${tool} shortcut`, pattern: new RegExp(`^\\s*CreateShortCut\\b.*\\$\\{BWC_${tool.toUpperCase()}_SHORTCUT\\}`) },
    { name: `the ${tool} AppUserModelID`, pattern: new RegExp(`^\\s*!insertmacro\\s+BWC_SET_AUMID_BODY\\b.*\\$\\{BWC_${tool.toUpperCase()}_AUMID\\}`) },
  ]);
  const lines = text.split("\n");
  for (const { name, pattern } of [...statements, { name: "the BWC_ROOT define", pattern: root }]) {
    const hits = lines.filter((line) => pattern.test(line)).length;
    if (hits !== 1) {
      throw new Error(`the requested layout statements were not found in bwc.nsi: ${name} matched ${hits} line(s), expected 1`);
    }
  }
  const kept = [];
  for (const line of lines) {
    if (statements.some(({ pattern }) => pattern.test(line))) {
      continue;
    }
    kept.push(root.test(line) ? `!define BWC_ROOT "${installerDir}"${line.endsWith("\r") ? "\r" : ""}` : line);
  }
  return kept.join("\n");
}

/** The old 0.1.x layout omits all tools introduced after it. */
export function oldLayoutNsisSource(text, installerDir) {
  return layoutNsisSource(text, installerDir, ["gpedit", "services", "secpol", "taskschd"]);
}

/** The pre-Services 0.2.x layout keeps Gpedit and omits the tools after it. */
export function twoToolLayoutNsisSource(text, installerDir) {
  return layoutNsisSource(text, installerDir, ["services", "secpol", "taskschd"]);
}

/** The legacy 0.3.0 layout keeps the three existing tools and omits Secpol and Task Scheduler. */
export function threeToolLayoutNsisSource(text, installerDir) {
  return layoutNsisSource(text, installerDir, ["secpol", "taskschd"]);
}

/** The 0.4.2 layout keeps the four existing tools and omits only Task Scheduler. */
export function fourToolLayoutNsisSource(text, installerDir) {
  return layoutNsisSource(text, installerDir, ["taskschd"]);
}

/**
 * The 0.1.x payload list: no later tool or SCM output, while retaining the Hub, Registry Editor, and updater.
 */
export function oldLayoutFiles(files) {
  const kept = files.filter((file) => !OLD_LAYOUT_DROPPED_FILE.test(file.rel));
  if (kept.length === files.length) {
    throw new Error("the 0.1.x layout drops no tool files: the publish folder has no Gpedit or Services output");
  }
  for (const name of ["BwcGpedit.exe", "BwcServices.exe", "Bwc.Services.dll", "Bwc.Scm.dll", "BwcSecpol.exe", "BwcSecpol.dll", "Bwc.Secpol.dll", "Bwc.SecurityPolicy.dll", ...TASKSCHD_OUTPUTS]) {
    if (kept.some((file) => file.rel.toLowerCase() === name.toLowerCase())) {
      throw new Error(`the 0.1.x layout still lists ${name}`);
    }
  }
  for (const name of OLD_LAYOUT_KEPT_EXES) {
    if (!kept.some((file) => file.rel === name)) {
      throw new Error(`the old layout lost ${name}`);
    }
  }
  return kept;
}

/** The real 0.2.x layout keeps Gpedit, omits Services/SCM/Secpol outputs, and retains the older exes. */
export function twoToolLayoutFiles(files) {
  const kept = files.filter((file) => !TWO_TOOL_LAYOUT_DROPPED_FILE.test(file.rel));
  if (kept.length === files.length) {
    throw new Error("the 0.2.x layout drops no file: the publish folder has no Services or SCM output");
  }
  for (const name of ["BwcServices.exe", "Bwc.Services.dll", "Bwc.Scm.dll", "BwcSecpol.exe", "BwcSecpol.dll", "Bwc.Secpol.dll", "Bwc.SecurityPolicy.dll", ...TASKSCHD_OUTPUTS]) {
    if (kept.some((file) => file.rel.toLowerCase() === name.toLowerCase())) {
      throw new Error(`the 0.2.x layout still lists ${name}`);
    }
  }
  for (const name of TWO_TOOL_LAYOUT_KEPT_EXES) {
    if (!kept.some((file) => file.rel === name)) {
      throw new Error(`the 0.2.x layout lost ${name}`);
    }
  }
  return kept;
}

/** The legacy 0.3.0 layout keeps Hub, Regedit, Gpedit, and Services; Secpol is new in the next payload. */
export function threeToolLayoutFiles(files) {
  const kept = files.filter((file) => !THREE_TOOL_LAYOUT_DROPPED_FILE.test(file.rel));
  if (kept.length === files.length) {
    throw new Error("the 0.3.0 layout drops no file: the publish folder has no Secpol output");
  }
  for (const name of ["BwcSecpol.exe", "BwcSecpol.dll", "Bwc.Secpol.dll", "Bwc.SecurityPolicy.dll", ...TASKSCHD_OUTPUTS]) {
    if (kept.some((file) => file.rel.toLowerCase() === name.toLowerCase())) {
      throw new Error(`the 0.3.0 layout still lists ${name}`);
    }
  }
  for (const name of THREE_TOOL_LAYOUT_KEPT_EXES) {
    if (!kept.some((file) => file.rel === name)) {
      throw new Error(`the 0.3.0 layout lost ${name}`);
    }
  }
  if (!kept.some((file) => file.rel === "bwc.ico")) {
    throw new Error("the 0.3.0 layout lost the shared suite icon bwc.ico");
  }
  return kept;
}

/** The 0.4.2 layout keeps the Hub and four tools; Task Scheduler is new in the next payload. */
export function fourToolLayoutFiles(files) {
  const kept = files.filter((file) => !FOUR_TOOL_LAYOUT_DROPPED_FILE.test(file.rel));
  if (kept.length === files.length) {
    throw new Error("the 0.4.2 layout drops no file: the publish folder has no Task Scheduler output");
  }
  for (const name of TASKSCHD_OUTPUTS) {
    if (kept.some((file) => file.rel.toLowerCase() === name.toLowerCase())) {
      throw new Error(`the 0.4.2 layout still lists ${name}`);
    }
  }
  for (const name of [...FOUR_TOOL_LAYOUT_KEPT_EXES, "bwc.ico"]) {
    if (!kept.some((file) => file.rel === name)) {
      throw new Error(`the 0.4.2 layout lost ${name}`);
    }
  }
  return kept;
}

/** The historical layouts by the name that their work folder, setup file and NSIS copy get. */
const LAYOUTS = {
  old: { label: "0.1.x", files: oldLayoutFiles, source: oldLayoutNsisSource },
  "two-tool": { label: "0.2.x", files: twoToolLayoutFiles, source: twoToolLayoutNsisSource },
  "three-tool": { label: "0.3.0", files: threeToolLayoutFiles, source: threeToolLayoutNsisSource },
  "four-tool": { label: "0.4.2", files: fourToolLayoutFiles, source: fourToolLayoutNsisSource },
};

/**
 * Builds an E2E setup with the same NSIS source and defines as build-installer.js, from a payload folder, unsigned. The
 * historical layout fixtures compile a patched copy of bwc.nsi and publish a filtered payload; current A/B take neither path.
 */
function buildInstallerB(rid, version, publishDir, makensis, layoutId = null) {
  const layout = layoutId === null ? null : LAYOUTS[layoutId];
  const label = layout === null ? "B" : `the ${layout.label} layout`;
  const suffix = layout === null ? "" : `-${layoutId}-layout`;
  const base = `BetterWindowsConfig-${version}-${rid}-e2e${suffix}`;
  const setup = path.join(INSTALLER_DIR, `${base}-setup.exe`);
  const work = path.join(INSTALLER_DIR, "work", base);
  rmSync(setup, { force: true });
  mkdirSync(work, { recursive: true });

  const noticesPath = path.join(work, "THIRD-PARTY-NOTICES.txt");
  generateNugetNotices({ rid, flavor: "e2e", publishDir, outPath: noticesPath });
  const allFiles = listPublishFiles(publishDir);
  const files = layout === null ? allFiles : layout.files(allFiles);
  validatePayload(files);
  const payloadText = buildPayloadNsh(files, { rid, flavor: "e2e" });
  const payloadPath = path.join(work, "payload.nsh");
  writeFileSync(payloadPath, payloadText, "utf8");

  const payloadBytes = files.reduce((sum, file) => sum + file.size, 0);
  const estimatedKb = Math.ceil((payloadBytes + statSync(noticesPath).size + statSync(LICENSE_FILE).size) / 1024);
  const defines = [
    ["BWC_VERSION", version],
    ["BWC_FILE_VERSION", parsePackageVersion(version).fileVersion],
    ["BWC_RID", rid],
    ["BWC_ARCH", RID_ARCH.get(rid)],
    ["BWC_OUTPUT", setup],
    ["BWC_PAYLOAD_NSH", payloadPath],
    ["BWC_UPDATER_SRC", path.join(publishDir, "BwcUpdate.exe")],
    ["BWC_LICENSE", LICENSE_FILE],
    ["BWC_NOTICES", noticesPath],
    ["BWC_ICON", ICON_FILE],
    ["BWC_ESTIMATED_KB", String(estimatedKb)],
    ["BWC_E2E", true],
  ];

  let scriptPath = NSIS_SCRIPT;
  if (layout !== null) {
    scriptPath = path.join(work, `bwc-${layoutId}-layout.nsi`);
    writeFileSync(scriptPath, layout.source(readFileSync(NSIS_SCRIPT, "utf8"), path.dirname(NSIS_SCRIPT)), "utf8");
  }

  const problems = auditNsisSource({
    scriptPath,
    installerDir: path.dirname(NSIS_SCRIPT),
    defines: [...defines.map(([name]) => name), ...SIGNING_DEFINE_NAMES],
    payloadText,
  });
  if (problems.length > 0) {
    throw new Error(`the NSIS source is not internally consistent: ${problems.join("; ")}`);
  }

  console.log(`installer-e2e: building installer ${label} (${version}, ${rid}, e2e) with ${path.basename(makensis.path)}`);
  const result = spawnSync(makensis.path, makensisArgs({ defines, scriptPath }), {
    cwd: REPO_ROOT,
    encoding: "utf8",
    maxBuffer: 64 * 1024 * 1024,
    windowsHide: true,
  });
  if (result.error || result.status !== 0 || !existsSync(setup)) {
    const output = `${result.stdout ?? ""}\n${result.stderr ?? ""}`.split(/\r?\n/).slice(-40).join("\n");
    throw new Error(`makensis failed for installer ${label}: ${result.error?.message ?? `exit ${result.status}`}\n${output}`);
  }
  // B and the historical layouts are E2E setups like A, so they must never ask for elevation.
  const manifest = checkSetupManifestLevel(readFileSync(setup), "e2e");
  if (!manifest.ok) {
    rmSync(setup, { force: true });
    throw new Error(`installer ${label}: ${manifest.problem}`);
  }
  return setup;
}

/** Runs the Installer tests. Each child writes only to the result path owned by this invocation. */
function runInstallerTests({ rid, publishA, publishB, setupA, setupB, setupOld, setupOldTwoTool, setupOldThreeTool, setupOldFourTool, versionA, versionB, versionOld, versionOldTwoTool, versionOldThreeTool, versionOldFourTool, runId, resultPath }) {
  const dotnet = dotnetCommand();
  const args = [
    "test",
    "tests/Bwc.E2E/Bwc.E2E.csproj",
    "-c",
    "Release",
    `-p:Platform=${process.arch === "arm64" ? "ARM64" : "x64"}`,
    "-p:BwcFlavor=E2E",
    "--filter",
    "TestCategory=Installer",
    "--nologo",
  ];
  const env = {
    ...e2eHostEnvironment(process.env),
    BWC_PUBLISH_DIR: publishA,
    BWC_RID: rid,
    BWC_FLAVOR: "e2e",
    BWC_RUN_ID: runId,
    BWC_INSTALLER_TEST: "1",
    BWC_INSTALLER_A: setupA,
    BWC_INSTALLER_B: setupB,
    BWC_INSTALLER_VERSION_A: versionA,
    BWC_INSTALLER_VERSION_B: versionB,
    BWC_INSTALLER_PUBLISH_B: publishB,
    BWC_INSTALLER_OLD: setupOld,
    BWC_INSTALLER_VERSION_OLD: versionOld,
    BWC_INSTALLER_OLD_TWO_TOOL: setupOldTwoTool,
    BWC_INSTALLER_VERSION_OLD_TWO_TOOL: versionOldTwoTool,
    BWC_INSTALLER_OLD_THREE_TOOL: setupOldThreeTool,
    BWC_INSTALLER_VERSION_OLD_THREE_TOOL: versionOldThreeTool,
    BWC_INSTALLER_OLD_FOUR_TOOL: setupOldFourTool,
    BWC_INSTALLER_VERSION_OLD_FOUR_TOOL: versionOldFourTool,
    BWC_INSTALLER_RESULT: resultPath,
    BWC_INSTALLER_RESULT_RUN_ID: runId,
  };
  console.log(`installer-e2e: ${dotnet} ${args.join(" ")}`);
  const result = spawnSync(dotnet, args, { cwd: REPO_ROOT, env, stdio: "inherit", windowsHide: true });
  return { status: result.status, error: result.error ?? null, signal: result.signal ?? null };
}

/** Reads one run-owned result file, or null when it is missing or unreadable. */
function readVerdict(resultPath) {
  let document;
  try {
    document = JSON.parse(readFileSync(resultPath, "utf8"));
  } catch (error) {
    console.error(`installer-e2e: no readable result at ${path.relative(REPO_ROOT, resultPath)}: ${error.message}`);
    return null;
  }
  return document;
}

/** Writes the stable user-facing alias only after checking the run-owned document. */
function writeResultAlias({ verdict, expected, child, resultPath, problems }) {
  const checks = verdict && Array.isArray(verdict.checks) ? verdict.checks : [];
  const document = {
    schema: 1,
    product: verdict?.product ?? "Better Windows Config",
    pass: problems.length === 0,
    rid: expected.rid,
    flavor: expected.flavor,
    runId: expected.runId,
    versions: expected.versions,
    startedUtc: verdict?.startedUtc ?? null,
    durationMs: verdict?.durationMs ?? null,
    checks,
    durationsMs: verdict?.durationsMs ?? {},
    ownedResult: path.relative(REPO_ROOT, resultPath),
    childStatus: child.status,
    childSignal: child.signal,
    validationProblems: problems,
    observedIdentity: verdict === null
      ? null
      : { rid: verdict.rid, flavor: verdict.flavor, runId: verdict.runId, versions: verdict.versions, pass: verdict.pass },
  };
  mkdirSync(path.dirname(RESULT_ALIAS_PATH), { recursive: true });
  writeFileSync(RESULT_ALIAS_PATH, `${JSON.stringify(document, null, 2)}\n`, "utf8");
  return document;
}

/** Size and SHA-256 of one setup, for the inputs file. */
function describeSetup(file, version) {
  const bytes = readFileSync(file);
  return {
    path: file,
    version,
    size: bytes.length,
    sha256: createHash("sha256").update(bytes).digest("hex"),
  };
}

/**
 * Writes artifacts/e2e/installer-inputs.json for the Elevated tests. It is written last, after both builds passed, and
 * the old file is removed before the build starts, so a failed prepare never leaves inputs that look current.
 */
function writeInputs({ rid, setupA, setupB, versionA, versionB }) {
  const document = {
    schema: INPUTS_SCHEMA,
    rid,
    createdUtc: new Date().toISOString(),
    installerA: describeSetup(setupA, versionA),
    installerB: describeSetup(setupB, versionB),
  };
  mkdirSync(E2E_DIR, { recursive: true });
  writeFileSync(INPUTS_PATH, `${JSON.stringify(document, null, 2)}
`, "utf8");
  return document;
}

function main(argv = process.argv.slice(2)) {
  let options;
  try {
    options = parseArgs(argv);
  } catch (error) {
    console.error(error.message);
    console.error(usage);
    return EXIT_USAGE;
  }
  if (options.help) {
    console.log(usage);
    return 0;
  }
  const rid = options.rid;
  if (!RID_PLATFORMS.has(rid)) {
    console.error(`--rid must be win-x64 or win-arm64. Received ${rid ?? "(none)"}.`);
    console.error(usage);
    return EXIT_USAGE;
  }
  rmSync(options.prepare ? INPUTS_PATH : RESULT_ALIAS_PATH, { force: true });

  if (rid === "win-arm64" && process.arch !== "arm64") {
    console.error("An ARM64 app cannot run on this x64 host. Use --rid win-x64.");
    return EXIT_USAGE;
  }

  const elevation = elevationState();
  if (!elevation.known) {
    console.error(`installer-e2e: could not verify that this shell is unelevated: ${elevation.detail}`);
    return EXIT_USAGE;
  }
  if (elevation.elevated) {
    console.error("installer-e2e: run this from an unelevated shell. The Hub must run asInvoker, never elevated.");
    return EXIT_USAGE;
  }

  const makensis = locateMakensis();
  if (!makensis.path) {
    console.error(`installer-e2e: makensis.exe was not found. Install NSIS 3.10 or newer: choco install nsis -y`);
    return EXIT_NSIS_MISSING;
  }
  const nsisVersion = readNsisVersion(makensis.path);
  if (nsisVersion && isNsisTooOld(nsisVersion)) {
    console.error(`installer-e2e: NSIS ${nsisVersion.text} is older than 3.10 at ${makensis.path}.`);
    return EXIT_NSIS_MISSING;
  }

  const versionA = readPackageVersion();
  const versionB = nextPatchVersion(versionA);
  const versionOld = OLD_LAYOUT_VERSION;
  const versionOldTwoTool = TWO_TOOL_LAYOUT_VERSION;
  const versionOldThreeTool = THREE_TOOL_LAYOUT_VERSION;
  const versionOldFourTool = FOUR_TOOL_LAYOUT_VERSION;
  if (compareVersions(versionOld, versionA) >= 0) {
    console.error(`installer-e2e: the old layout version ${versionOld} must be below package.json ${versionA}.`);
    return EXIT_USAGE;
  }
  if (compareVersions(versionOldTwoTool, versionA) >= 0 || compareVersions(versionOld, versionOldTwoTool) >= 0) {
    console.error(`installer-e2e: the 0.2.x layout version ${versionOldTwoTool} must be below ${versionA} and above the 0.1.x layout ${versionOld}.`);
    return EXIT_USAGE;
  }
  if (compareVersions(versionOldThreeTool, versionOldTwoTool) <= 0 || compareVersions(versionOldThreeTool, versionA) >= 0) {
    console.error(`installer-e2e: the 0.3.0 legacy three-tool layout version ${versionOldThreeTool} must be above ${versionOldTwoTool} and below historical target ${versionA}.`);
    return EXIT_USAGE;
  }
  const publishA = path.join(REPO_ROOT, "publish", `${rid}-e2e`);
  const publishNext = path.join(REPO_ROOT, "publish", `${rid}-e2e-next`);
  const publishOld = path.join(REPO_ROOT, "publish", `${rid}-e2e-old`);
  const publishOldTwoTool = path.join(REPO_ROOT, "publish", `${rid}-e2e-old-two-tool`);
  if (compareVersions(versionOldFourTool, versionOldThreeTool) <= 0 || compareVersions(versionOldFourTool, versionA) >= 0) {
    console.error(`installer-e2e: the 0.4.2 four-tool layout version ${versionOldFourTool} must be above ${versionOldThreeTool} and below ${versionA}.`);
    return 2;
  }
  const publishOldThreeTool = path.join(REPO_ROOT, "publish", `${rid}-e2e-old-three-tool`);
  const publishOldFourTool = path.join(REPO_ROOT, "publish", `${rid}-e2e-old-four-tool`);
  const runId = `${stamp(new Date())}-${randomBytes(4).toString("hex")}`;
  const resultPath = installerResultPath(E2E_DIR, rid, runId);
  rmSync(resultPath, { force: true });
  console.log(`installer-e2e: rid=${rid} A=${versionA} B=${versionB} old01=${versionOld} old02=${versionOldTwoTool} old03=${versionOldThreeTool} old04=${versionOldFourTool} runId=${runId}`);

  let setupA;
  let setupB;
  let setupOld;
  let setupOldTwoTool;
  let setupOldThreeTool;
  let setupOldFourTool;
  try {
    buildInstallerA(rid);
    setupA = path.join(INSTALLER_DIR, `BetterWindowsConfig-${versionA}-${rid}-e2e-setup.exe`);
    if (!existsSync(setupA)) {
      throw new Error(`installer A is missing at ${path.relative(REPO_ROOT, setupA)}`);
    }
    publishB(rid, versionB, publishNext);
    setupB = buildInstallerB(rid, versionB, publishNext, makensis);
    if (!options.prepare) {
      publishB(rid, versionOld, publishOld);
      setupOld = buildInstallerB(rid, versionOld, publishOld, makensis, "old");
      publishB(rid, versionOldTwoTool, publishOldTwoTool);
      setupOldTwoTool = buildInstallerB(rid, versionOldTwoTool, publishOldTwoTool, makensis, "two-tool");
      publishB(rid, versionOldThreeTool, publishOldThreeTool);
      setupOldThreeTool = buildInstallerB(rid, versionOldThreeTool, publishOldThreeTool, makensis, "three-tool");
      publishB(rid, versionOldFourTool, publishOldFourTool);
      setupOldFourTool = buildInstallerB(rid, versionOldFourTool, publishOldFourTool, makensis, "four-tool");
    }
  } catch (error) {
    console.error(`installer-e2e: FAIL while building: ${error.message}`);
    return 1;
  }

  if (options.prepare) {
    const written = writeInputs({ rid, setupA, setupB, versionA, versionB });
    console.log(`installer-e2e: prepared ${rid} A=${versionA} B=${versionB}`);
    console.log(`installer-e2e:   A ${written.installerA.size} bytes sha256 ${written.installerA.sha256}`);
    console.log(`installer-e2e:   B ${written.installerB.size} bytes sha256 ${written.installerB.sha256}`);
    console.log(`installer-e2e: inputs ${path.relative(REPO_ROOT, INPUTS_PATH)}`);
    console.log("installer-e2e: run the elevated runner next (docs/elevated-runner.md). A later build makes these inputs stale.");
    return 0;
  }

  mkdirSync(E2E_DIR, { recursive: true });
  const child = runInstallerTests({
    rid,
    publishA,
    publishB: publishNext,
    setupA,
    setupB,
    setupOld,
    setupOldTwoTool,
    setupOldThreeTool,
    setupOldFourTool,
    versionA,
    versionB,
    versionOld,
    versionOldTwoTool,
    versionOldThreeTool,
    versionOldFourTool,
    runId,
    resultPath,
  });
  const verdict = readVerdict(resultPath);
  const expected = {
    rid,
    flavor: "e2e",
    runId,
    versions: { from: versionA, to: versionB, oldLayout: versionOld, oldTwoToolLayout: versionOldTwoTool, oldThreeToolLayout: versionOldThreeTool, oldFourToolLayout: versionOldFourTool },
  };
  const problems = installerResultProblems(verdict, expected, child.status, REQUIRED_PROOF_CHECKS);
  if (child.error) problems.unshift(`dotnet test could not start: ${child.error.message}`);
  const summary = writeResultAlias({ verdict, expected, child, resultPath, problems });

  const checks = summary.checks;
  const failed = checks.filter((check) => check === null || typeof check !== "object" || check.pass !== true);
  const pass = problems.length === 0;
  console.log("");
  console.log(`installer-e2e: ${pass ? "PASS" : "FAIL"} ${rid} ordinary ${versionA} -> ${versionB}; historical ${versionOld}, ${versionOldTwoTool}, ${versionOldThreeTool}, and ${versionOldFourTool} -> ${versionA}`);
  for (const problem of problems) {
    console.log(`  INVALID result: ${problem}`);
  }
  console.log(`installer-e2e: ${checks.length - failed.length} of ${checks.length} checks passed`);
  for (const check of failed) {
    if (check === null || typeof check !== "object") {
      console.log(`  FAILED invalid check: ${JSON.stringify(check)}`);
    } else {
      console.log(`  FAILED ${check.id}: ${check.notes}`);
    }
  }
  console.log(`installer-e2e: owned result ${path.relative(REPO_ROOT, resultPath)}`);
  console.log(`installer-e2e: result alias ${path.relative(REPO_ROOT, RESULT_ALIAS_PATH)}`);
  return pass ? 0 : 1;
}

if (isDirectExecutionOf(import.meta.url)) {
  process.exitCode = main();
}
