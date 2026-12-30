#!/usr/bin/env node
/**
 * Offline self-test for Authenticode signing. It needs no network, no Azure account, no certificate,
 * and it changes no certificate store. The PowerShell checks run only on Windows.
 *
 * Checks the signing policy, the variable list, the signing target list, the tool lists (scripts/lib/tools.js
 * against the catalog and the other copies), the NSIS defines, the dry run, and the refusals of the PowerShell
 * scripts (missing variables, tool overrides, verification).
 *
 * Run: node scripts/artifact-signing-selftest.js
 * Writes artifacts/signing-selftest.json. Exit 0 when no check fails (skips are printed), 1 otherwise.
 */
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import {
  auditNsisSource,
  buildPayloadNsh,
  parseArgs,
  publishSigningTargets,
  REQUIRED_PUBLISH_FILES,
  removeFileOnFailure,
  SIGNING_DEFINE_NAMES,
  signingDefines,
  signingPathProblem,
} from "./build-installer.js";
import {
  BWC_ROOT_APPS,
  bwcSigningTargets,
  isBwcSigningTarget,
  missingSigningVariables,
  signingPolicy,
  SIGNING_REQUIRED_VARIABLES,
} from "./release-policy.js";
import { BWC_UPDATE, TOOLS } from "./lib/tools.js";
import {
  installerResultPath,
  installerResultProblems,
  fourToolLayoutFiles,
  fourToolLayoutNsisSource,
  oldLayoutFiles,
  oldLayoutNsisSource,
  threeToolLayoutFiles,
  threeToolLayoutNsisSource,
  twoToolLayoutFiles,
  twoToolLayoutNsisSource,
} from "./test-installer-e2e.js";
import { generateNugetNotices } from "./generate-nuget-licenses.js";

const REPO_ROOT = path.dirname(path.dirname(fileURLToPath(import.meta.url)));
const SCRIPTS = path.join(REPO_ROOT, "scripts");
const SIGN_PS1 = path.join(SCRIPTS, "windows-artifact-sign.ps1");
const VERIFY_PS1 = path.join(SCRIPTS, "verify-windows-authenticode.ps1");
const BUILD_INSTALLER = path.join(SCRIPTS, "build-installer.js");
const NSIS_SCRIPT = path.join(REPO_ROOT, "installer", "bwc.nsi");
const RESULT_FILE = path.join(REPO_ROOT, "artifacts", "signing-selftest.json");
const SETUP_HINT = "npm run setup:win:artifact-signing";
const SKIP_MESSAGE = "SKIP_WIN_CODESIGN=1; leaving Windows artifact unsigned";
const VERIFY_SKIP_MESSAGE = "SKIP_WIN_CODESIGN=1; skipping Authenticode verification";
const DUMMY_VALUES = {
  AZURE_CLIENT_ID: "00000000-0000-0000-0000-000000000001",
  AZURE_TENANT_ID: "00000000-0000-0000-0000-000000000002",
  AZURE_CLIENT_SECRET: "selftest-not-a-secret",
  AZURE_ARTIFACT_SIGNING_ENDPOINT: "https://example.invalid/",
  AZURE_ARTIFACT_SIGNING_ACCOUNT: "selftest-account",
  AZURE_ARTIFACT_SIGNING_PROFILE: "selftest-profile",
  AZURE_ARTIFACT_SIGNING_PUBLISHER: "Selftest Publisher",
  AZURE_ARTIFACT_SIGNING_PUBLISHER_DN: "CN=Selftest Publisher, O=Selftest, C=US",
};
// The root-level BWC binaries of a publish folder, as dotnet-build produces them. BwcUpdate is NativeAOT: an exe, no
// dll.
const PUBLISH_FIXTURE = [
  "BetterWindowsConfig.exe",
  "BetterWindowsConfig.dll",
  "BetterWindowsConfig.deps.json",
  "BetterWindowsConfig.runtimeconfig.json",
  "BwcRegedit.exe",
  "BwcRegedit.dll",
  "BwcGpedit.exe",
  "BwcGpedit.dll",
  "BwcGpedit.pdb",
  "BwcGpeditOther.exe",
  "BwcServices.exe",
  "BwcServices.dll",
  "BwcServices.pdb",
  "BwcSecpol.exe",
  "BwcSecpol.dll",
  "BwcSecpol.pdb",
  "Bwc.Secpol.dll",
  "Bwc.SecurityPolicy.dll",
  "BwcTaskschd.exe",
  "BwcTaskschd.dll",
  "BwcTaskschd.pdb",
  "Bwc.Taskschd.dll",
  "Bwc.TaskScheduler.dll",
  "bwc.ico",
  "BwcUpdate.exe",
  "Bwc.Core.dll",
  "Bwc.Registry.dll",
  "Bwc.Regedit.dll",
  "Bwc.Gpo.dll",
  "Bwc.Services.dll",
  "Bwc.Scm.dll",
  "Bwc.UI.dll",
  "Microsoft.UI.Xaml.dll",
  "Microsoft.WindowsAppRuntime.Bootstrap.dll",
  "hostfxr.dll",
  "coreclr.dll",
  "System.Text.Json.dll",
  "Newtonsoft.Json.dll",
];
const EXPECTED_TARGETS = [
  "BetterWindowsConfig.dll",
  "BetterWindowsConfig.exe",
  "Bwc.Core.dll",
  "Bwc.Gpo.dll",
  "Bwc.Regedit.dll",
  "Bwc.Registry.dll",
  "Bwc.Scm.dll",
  "Bwc.Secpol.dll",
  "Bwc.SecurityPolicy.dll",
  "Bwc.Services.dll",
  "Bwc.TaskScheduler.dll",
  "Bwc.Taskschd.dll",
  "Bwc.UI.dll",
  "BwcGpedit.dll",
  "BwcGpedit.exe",
  "BwcRegedit.dll",
  "BwcRegedit.exe",
  "BwcSecpol.dll",
  "BwcSecpol.exe",
  "BwcServices.dll",
  "BwcServices.exe",
  "BwcTaskschd.dll",
  "BwcTaskschd.exe",
  "BwcUpdate.exe",
];
const NSIS_REQUIRED_DEFINES = [
  "BWC_VERSION", "BWC_FILE_VERSION", "BWC_RID", "BWC_ARCH", "BWC_OUTPUT", "BWC_PAYLOAD_NSH",
  "BWC_UPDATER_SRC", "BWC_LICENSE", "BWC_NOTICES", "BWC_ICON", "BWC_ESTIMATED_KB",
];

const results = [];

function pass(name, detail) {
  results.push({ name, status: "pass", detail });
}

function fail(name, detail) {
  results.push({ name, status: "fail", detail });
}

function skip(name, detail) {
  results.push({ name, status: "skip", detail });
}

/** A copy of the environment with every AZURE_* variable and SKIP_WIN_CODESIGN removed. */
function cleanEnv(overrides = {}) {
  const env = { ...process.env };
  for (const key of Object.keys(env)) {
    if (key.startsWith("AZURE_") || key === "SKIP_WIN_CODESIGN") delete env[key];
  }
  return { ...env, ...overrides };
}

function fullAzureEnv(extra = {}) {
  return cleanEnv({ ...DUMMY_VALUES, ...extra });
}

function runPowerShell(script, args, env) {
  const result = spawnSync(
    "powershell.exe",
    ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, ...args],
    { encoding: "utf8", windowsHide: true, env, timeout: 180_000 },
  );
  return {
    status: result.status,
    output: `${result.stdout ?? ""}${result.stderr ?? ""}`,
    error: result.error ?? null,
  };
}

function runNode(args, env) {
  const result = spawnSync(process.execPath, args, {
    encoding: "utf8",
    windowsHide: true,
    env,
    timeout: 120_000,
  });
  return { status: result.status, output: `${result.stdout ?? ""}${result.stderr ?? ""}`, error: result.error ?? null };
}

/** Looks for the Windows SDK SignTool that the dev VM has. Returns null when it is absent. */
function findSdkSignTool() {
  const kits = path.join(process.env["ProgramFiles(x86)"] || "C:\\Program Files (x86)", "Windows Kits", "10", "bin");
  if (!fs.existsSync(kits)) return null;
  const versions = fs.readdirSync(kits).filter((name) => /^10\.\d+\.\d+\.\d+$/.test(name)).sort().reverse();
  for (const version of versions) {
    const candidate = path.join(kits, version, "x64", "signtool.exe");
    if (fs.existsSync(candidate)) return candidate;
  }
  return null;
}

/** True when the PE header declares an Authenticode certificate table. Returns null for a non-PE file. */
function hasCertificateTable(buffer) {
  if (buffer.length < 0x40) return null;
  const peOffset = buffer.readUInt32LE(0x3c);
  if (peOffset + 24 > buffer.length || buffer.toString("latin1", peOffset, peOffset + 4) !== "PE\0\0") return null;
  const magic = buffer.readUInt16LE(peOffset + 24);
  const directories = peOffset + 24 + (magic === 0x20b ? 112 : 96);
  // Data directory 4 is the certificate table: its size is at offset 4 of the 8-byte entry.
  return buffer.readUInt32LE(directories + 4 * 8 + 4) > 0;
}

/** A minimal PE32+ header with no certificate table. Used only when no unsigned BWC binary exists. */
function minimalUnsignedPe() {
  const buffer = Buffer.alloc(0x148);
  buffer.write("MZ", 0, "latin1");
  buffer.writeUInt32LE(0x40, 0x3c);
  buffer.set([0x50, 0x45, 0x00, 0x00], 0x40);
  buffer.writeUInt16LE(0x8664, 0x44);
  buffer.writeUInt16LE(0xf0, 0x44 + 16);
  buffer.writeUInt16LE(0x0022, 0x44 + 18);
  buffer.writeUInt16LE(0x20b, 0x58);
  return buffer;
}

/**
 * Returns the path of an unsigned BWC-built EXE under publish/<rid>, or null. The file is not signed,
 * so the verify check cannot pass by accident.
 */
function findUnsignedPublishExe() {
  const publishRoot = path.join(REPO_ROOT, "publish");
  if (!fs.existsSync(publishRoot)) return null;
  for (const rid of fs.readdirSync(publishRoot)) {
    for (const name of [BWC_UPDATE, ...TOOLS].map((tool) => tool.exe)) {
      const candidate = path.join(publishRoot, rid, name);
      if (!fs.existsSync(candidate)) continue;
      if (hasCertificateTable(fs.readFileSync(candidate)) === false) return candidate;
    }
  }
  return null;
}

function checkPolicy() {
  const name = "policy: SKIP_WIN_CODESIGN semantics";
  const cases = [
    [{}, false, null],
    [{ SKIP_WIN_CODESIGN: "" }, false, null],
    [{ SKIP_WIN_CODESIGN: "0" }, false, null],
    [{ SKIP_WIN_CODESIGN: "1" }, true, null],
    [{ SKIP_WIN_CODESIGN: "true" }, false, "warning"],
    [{ SKIP_WIN_CODESIGN: " 1" }, false, "warning"],
  ];
  const bad = [];
  for (const [env, skips, warns] of cases) {
    const policy = signingPolicy(env);
    if (policy.skip !== skips) bad.push(`${JSON.stringify(env)} skip=${policy.skip}`);
    if (warns && !policy.warning) bad.push(`${JSON.stringify(env)} gave no warning`);
    if (!warns && policy.warning) bad.push(`${JSON.stringify(env)} warned unexpectedly`);
  }
  if (bad.length) fail(name, bad.join("; "));
  else pass(name, "only the exact value 1 skips; other values enforce and warn when they are not 0 or empty");
}

function checkMissingVariables() {
  const name = "policy: missing Azure variables are named";
  const all = missingSigningVariables({ ...DUMMY_VALUES });
  const withoutSecret = { ...DUMMY_VALUES };
  delete withoutSecret.AZURE_CLIENT_SECRET;
  const blank = { ...DUMMY_VALUES, AZURE_ARTIFACT_SIGNING_PROFILE: "   " };
  const problems = [];
  if (all.length !== 0) problems.push(`complete env reported ${all.join(",")}`);
  if (JSON.stringify(missingSigningVariables(withoutSecret)) !== JSON.stringify(["AZURE_CLIENT_SECRET"])) {
    problems.push("a removed secret was not the only name reported");
  }
  if (JSON.stringify(missingSigningVariables(blank)) !== JSON.stringify(["AZURE_ARTIFACT_SIGNING_PROFILE"])) {
    problems.push("a whitespace-only value was not reported as missing");
  }
  if (SIGNING_REQUIRED_VARIABLES.includes("AZURE_SUBSCRIPTION_ID")) {
    problems.push("AZURE_SUBSCRIPTION_ID must not be required (signing does not use it)");
  }
  if (problems.length) fail(name, problems.join("; "));
  else pass(name, `${SIGNING_REQUIRED_VARIABLES.length} required names, whitespace counts as missing`);
}

function checkTargets(fixtureDir) {
  const name = "targets: build-installer signs exactly the BWC binaries";
  const names = bwcSigningTargets(PUBLISH_FIXTURE);
  const fromFolder = publishSigningTargets(fixtureDir).map((file) => path.basename(file)).sort();
  const problems = [];
  if (JSON.stringify(names) !== JSON.stringify(EXPECTED_TARGETS)) {
    problems.push(`bwcSigningTargets gave ${names.join(", ")}`);
  }
  if (JSON.stringify(fromFolder) !== JSON.stringify(EXPECTED_TARGETS)) {
    problems.push(`publishSigningTargets gave ${fromFolder.join(", ")}`);
  }
  if (problems.length) fail(name, problems.join("; "));
  else pass(name, `${EXPECTED_TARGETS.length} root files; runtime, Microsoft, and subfolder files are left alone`);
}

function readRepoFile(...parts) {
  return fs.readFileSync(path.join(REPO_ROOT, ...parts), "utf8").replace(/\r\n/g, "\n");
}

/**
 * Every tool of Bwc.Core ToolCatalog (and the Hub) is known to the installer, the signing list, the required-file
 * check, and the AUMID helper. The C# table is the source: a tool added there without a row in the other places fails
 * here, and so does a shortcut define that the installer never creates, deletes, or gives an AUMID.
 */
function checkToolCatalog() {
  const name = "tools: every catalog tool is installed, signed, and given an AUMID";
  const catalog = readRepoFile("src", "Bwc.Core", "ToolCatalog.cs");
  const identity = readRepoFile("src", "Bwc.Core", "AppIdentity.cs");
  const common = readRepoFile("installer", "include", "bwc-common.nsh");
  const nsi = readRepoFile("installer", "bwc.nsi");
  const rules = readRepoFile("src", "Bwc.Update", "Helper", "ShortcutAumidRules.cs");
  const rollback = nsi.match(/^\s*Function BwcWriteFailed\b([\s\S]*?)^\s*FunctionEnd/m)?.[1] ?? "";
  const uninstall = nsi.match(/^\s*Section "Uninstall"([\s\S]*?)^\s*SectionEnd/m)?.[1] ?? "";
  const restore = common.match(/^\s*Function BwcRestoreShellState\b([\s\S]*?)^\s*FunctionEnd/m)?.[1] ?? "";
  const exes = ["BetterWindowsConfig.exe", ...[...catalog.matchAll(/"(Bwc[A-Za-z]+\.exe)"/g)].map((match) => match[1])];
  const problems = [];
  if (exes.length < 3) problems.push(`ToolCatalog.cs lists ${exes.length - 1} tool exe(s); expected at least two`);
  for (const exe of exes) {
    if (!REQUIRED_PUBLISH_FILES.includes(exe)) problems.push(`${exe} is not in REQUIRED_PUBLISH_FILES`);
    if (!isBwcSigningTarget(exe) || !isBwcSigningTarget(exe.replace(/\.exe$/, ".dll"))) problems.push(`${exe} or its dll is not a signing target`);
    if (!common.includes(`"${exe}"`)) problems.push(`bwc-common.nsh has no define for ${exe}`);
  }
  const shortcuts = [...common.matchAll(/^!define BWC_([A-Z]+)_SHORTCUT "([^"]+)"/gm)];
  if (shortcuts.length !== exes.length) problems.push(`bwc-common.nsh defines ${shortcuts.length} shortcut(s) for ${exes.length} exe(s)`);
  for (const [, key, file] of shortcuts) {
    const aumid = common.match(new RegExp(`^!define BWC_${key}_AUMID "([^"]+)"`, "m"))?.[1];
    const count = (pattern) => nsi.split("\n").filter((line) => pattern.test(line)).length;
    const inBlock = (block, pattern) => block.split("\n").filter((line) => pattern.test(line)).length;
    const shortcutToken = `\${BWC_${key}_SHORTCUT}`;
    if (!aumid) problems.push(`BWC_${key}_AUMID is not defined`);
    if (count(new RegExp(`^\\s*CreateShortCut .*BWC_${key}_SHORTCUT`)) !== 1) problems.push(`bwc.nsi must create BWC_${key}_SHORTCUT once`);
    if (count(new RegExp(`BWC_SET_AUMID_BODY .*BWC_${key}_SHORTCUT.*BWC_${key}_AUMID`)) !== 1) problems.push(`bwc.nsi must set BWC_${key}_AUMID once`);
    if (!rollback.includes("Call BwcRestoreShellState") || !rollback.includes("Call BwcRollback")) {
      problems.push("bwc.nsi must restore the previous shell state before rolling back the payload");
    } else if (rollback.indexOf("Call BwcRestoreShellState") > rollback.indexOf("Call BwcRollback")) {
      problems.push("bwc.nsi must restore the previous shell state before rolling back the payload");
    }
    const backupReference = `rollback-state\\shortcuts\\${shortcutToken}`;
    const restoreLines = restore.split("\n");
    const checkIndex = restoreLines.findIndex((line) => /^\s*IfFileExists /.test(line) && line.includes(backupReference));
    const deleteIndex = restoreLines.findIndex((line) => /^\s*Delete /.test(line) && line.includes(shortcutToken));
    const copyIndex = restoreLines.findIndex((line) => /^\s*CopyFiles \/SILENT /.test(line) && line.includes(backupReference));
    if (checkIndex < 0 || deleteIndex <= checkIndex || copyIndex <= deleteIndex) {
      problems.push(`BwcRestoreShellState must restore the previous ${shortcutToken} or delete it when no prior shortcut existed`);
    }
    const restoreKey = key.toLowerCase();
    const nextCheck = {
      HUB: "regeditCheck",
      REGEDIT: "gpeditCheck",
      GPEDIT: "servicesCheck",
      SERVICES: "secpolCheck",
      SECPOL: "taskschdCheck",
      TASKSCHD: "done",
    }[key];
    const nextCheckLabel = `BwcRestoreShell_${nextCheck}`;
    const deleteFailureLabel = `BwcRestoreShell_${restoreKey}DeleteFailed`;
    const deleteVerifyIndex = restoreLines.findIndex((line, index) =>
      index > deleteIndex
      && /^\s*IfFileExists /.test(line)
      && line.includes(`$BwcShortcutDir\\${shortcutToken}`)
      && line.includes(deleteFailureLabel));
    const deleteFailureIndex = restoreLines.findIndex((line) => line.trim() === `${deleteFailureLabel}:`);
    const afterDelete = deleteIndex < 0 ? [] : restoreLines.slice(deleteIndex + 1, deleteFailureIndex);
    const deleteFailureBody = deleteFailureIndex < 0
      ? []
      : restoreLines.slice(deleteFailureIndex + 1, restoreLines.findIndex((line) => line.trim() === `${nextCheckLabel}:`));
    if (deleteVerifyIndex < 0
      || !afterDelete.some((line) => line.includes(`Goto ${nextCheckLabel}`))
      || !deleteFailureBody.some((line) => line.includes('StrCpy $BwcShellRestoreFailed "1"'))
      || !deleteFailureBody.some((line) => line.includes(`Goto ${nextCheckLabel}`))) {
      problems.push(`BwcRestoreShellState must verify removal of an absent-before ${shortcutToken} and continue after failure`);
    }

    const copyFailureLabel = `BwcRestoreShell_${restoreKey}Failed`;
    const copyFailureIndex = restoreLines.findIndex((line) => line.trim() === `${copyFailureLabel}:`);
    const nextCheckIndex = restoreLines.findIndex((line) => line.trim() === `${nextCheckLabel}:`);
    const copyFailureBody = copyFailureIndex < 0 || nextCheckIndex <= copyFailureIndex
      ? []
      : restoreLines.slice(copyFailureIndex + 1, nextCheckIndex);
    if (copyFailureIndex < 0
      || nextCheckIndex <= copyFailureIndex
      || !copyFailureBody.some((line) => line.includes('StrCpy $BwcShellRestoreFailed "1"'))
      || copyFailureBody.some((line) => line.includes("Goto BwcRestoreShell_done"))) {
      problems.push(`BwcRestoreShellState must continue to ${nextCheckLabel} when restoring ${shortcutToken} fails`);
    }
    if (inBlock(uninstall, new RegExp(`^\\s*Delete .*BWC_${key}_SHORTCUT`)) !== 1) {
      problems.push(`the uninstall section must delete BWC_${key}_SHORTCUT once`);
    }
    if (aumid && !identity.includes(`"${aumid}"`)) problems.push(`${aumid} is not an AppIdentity id`);
    if (aumid && !rules.includes(`"${aumid}"`)) problems.push(`${aumid} is not in ShortcutAumidRules`);
    if (!rules.includes(`"${file}"`)) problems.push(`"${file}" is not in ShortcutAumidRules`);
  }
  if (problems.length) fail(name, problems.join("; "));
  else pass(name, `${exes.length} exes, ${shortcuts.length} shortcuts, each with an AUMID in AppIdentity and ShortcutAumidRules`);
}

// A catalog row: new("id", "Display name", "Exe.exe", "Description", "icon.ico"). The guard reads the id, exe, and icon.
const CATALOG_ROW = /new\(\s*"([^"]*)",\s*"[^"]*",\s*"([^"]*)",\s*"[^"]*",\s*"([^"]*)"\s*\)/g;

/**
 * The problem text when a list is not the expected set, or repeats a name; null when it agrees. The label names the
 * list, so a failure says which copy disagrees with scripts/lib/tools.js.
 */
function listProblem(label, expected, actual) {
  const missing = expected.filter((item) => !actual.includes(item));
  const extra = [...new Set(actual)].filter((item) => !expected.includes(item));
  const repeated = [...new Set(actual.filter((item, index) => actual.indexOf(item) !== index))];
  const parts = [
    missing.length > 0 ? `missing ${missing.join(", ")}` : null,
    extra.length > 0 ? `extra ${extra.join(", ")}` : null,
    repeated.length > 0 ? `repeated ${repeated.join(", ")}` : null,
  ].filter((part) => part !== null);
  return parts.length > 0 ? `${label} disagrees with scripts/lib/tools.js (${parts.join("; ")})` : null;
}

/** The early src-root flavor output group. A trailing separator keeps tools/ and tests/ outside the product root. */
function flavorIsolationConfigMatches() {
  const props = readRepoFile("Directory.Build.props");
  const groups = [...props.matchAll(/<PropertyGroup[^>]*\bCondition="([^"]*)"[^>]*>([\s\S]*?)<\/PropertyGroup>/g)];
  return groups.some(([, condition, body]) =>
    /MSBuildProjectDirectory/.test(condition) &&
    /MSBuildThisFileDirectory/.test(condition) &&
    /src[\\/]/i.test(condition) &&
    /StartsWith\(/i.test(condition) &&
    /StringComparison\.OrdinalIgnoreCase/.test(condition) &&
    /<BaseIntermediateOutputPath>obj\\\$\(BwcFlavor\)\\<\/BaseIntermediateOutputPath>/.test(body) &&
    /<BaseOutputPath>bin\\\$\(BwcFlavor\)\\<\/BaseOutputPath>/.test(body) &&
    /<DefaultItemExcludes>\$\(DefaultItemExcludes\);obj\/\*\*;bin\/\*\*<\/DefaultItemExcludes>/.test(body),
  );
}

/**
 * The tool lists must agree with scripts/lib/tools.js: the catalog rows in ToolCatalog.cs (ids, exe names, icon
 * files), the src-root flavor-isolated condition in Directory.Build.props, the exe constants in the E2E harness, BWC_ROOT_APPS
 * in release-policy.js, and the NSIS BWC_*_EXE defines. Every icon the catalog names must exist under resources/.
 */
function checkToolLists() {
  const name = "tools: the tool lists agree";
  const toolRows = TOOLS.filter((tool) => tool.icon !== null);
  const rootExes = [...TOOLS, BWC_UPDATE].map((tool) => tool.exe);
  const catalogSource = readRepoFile("src", "Bwc.Core", "ToolCatalog.cs");
  const catalogRows = [...catalogSource.matchAll(CATALOG_ROW)].map((match) => ({ id: match[1], exe: match[2], icon: match[3] }));
  const problems = [];
  const packageJson = JSON.parse(readRepoFile("package.json"));
  if (packageJson.scripts?.["run:services"] !== "node scripts/run-app.js services") {
    problems.push(`package.json run:services is ${JSON.stringify(packageJson.scripts?.["run:services"])}, expected node scripts/run-app.js services`);
  }
  if (packageJson.scripts?.["run:secpol"] !== "node scripts/run-app.js secpol") {
    problems.push(`package.json run:secpol is ${JSON.stringify(packageJson.scripts?.["run:secpol"])}, expected node scripts/run-app.js secpol`);
  }
  if (packageJson.scripts?.["run:taskschd"] !== "node scripts/run-app.js taskschd") {
    problems.push(`package.json run:taskschd is ${JSON.stringify(packageJson.scripts?.["run:taskschd"])}, expected node scripts/run-app.js taskschd`);
  }
  if (!REQUIRED_PUBLISH_FILES.includes("bwc.ico")) {
    problems.push("bwc.ico is not a required publish asset for the Hub window icon");
  }
  const rowCount = (catalogSource.match(/\bnew\(/g) ?? []).length;
  if (rowCount !== catalogRows.length) {
    problems.push(`src/Bwc.Core/ToolCatalog.cs: ${rowCount - catalogRows.length} row(s) do not have the shape the guard reads`);
  }
  const comparisons = [
    ["src/Bwc.Core/ToolCatalog.cs ids", toolRows.map((tool) => tool.id), catalogRows.map((row) => row.id)],
    ["src/Bwc.Core/ToolCatalog.cs exe names", toolRows.map((tool) => tool.exe), catalogRows.map((row) => row.exe)],
    ["src/Bwc.Core/ToolCatalog.cs icon files", toolRows.map((tool) => path.basename(tool.icon.ico)), catalogRows.map((row) => row.icon)],
    ["tests/Bwc.E2E/Harness/E2EConfig.cs exe constants", TOOLS.map((tool) => tool.exe), [...readRepoFile("tests", "Bwc.E2E", "Harness", "E2EConfig.cs").matchAll(/public const string \w+ExeName = "([^"]+)"/g)].map((match) => match[1])],
    ["scripts/release-policy.js BWC_ROOT_APPS", rootExes, BWC_ROOT_APPS.map((app) => `${app}.exe`)],
    ["installer/include/bwc-common.nsh BWC_*_EXE defines", rootExes, [...readRepoFile("installer", "include", "bwc-common.nsh").matchAll(/^!define BWC_[A-Z]+_EXE "([^"]+)"/gm)].map((match) => match[1])],
  ];
  for (const [label, expected, actual] of comparisons) {
    const problem = listProblem(label, expected, actual);
    if (problem !== null) problems.push(problem);
  }
  if (!flavorIsolationConfigMatches()) {
    problems.push("Directory.Build.props must isolate obj and bin under the case-insensitive src project root, while leaving tools/ and tests/ outside it");
  }
  if ([...TOOLS, BWC_UPDATE].some((project) => !project.flavorIsolated)) {
    problems.push("every product exe project in scripts/lib/tools.js must use flavor-isolated outputs");
  }
  for (const row of catalogRows) {
    if (!fs.existsSync(path.join(REPO_ROOT, "resources", row.icon))) {
      problems.push(`src/Bwc.Core/ToolCatalog.cs: ${row.exe} names icon ${row.icon}, which is not under resources/`);
    }
  }
  if (!readRepoFile("tests", "Bwc.E2E", "Secpol", "SecpolFrameTests.cs").includes('"BwcSecpol.exe"')) {
    problems.push("SecpolFrameTests.cs does not resolve the BwcSecpol.exe head from E2EConfig.PublishDir");
  }
  for (const tool of toolRows) {
    for (const file of [tool.icon.png, tool.icon.ico]) {
      if (!fs.existsSync(path.join(REPO_ROOT, file))) problems.push(`scripts/lib/tools.js: ${tool.exe} names ${file}, which does not exist`);
    }
  }
  if (problems.length) fail(name, problems.join("; "));
  else pass(name, `${TOOLS.length} exe heads and BwcUpdate agree with the catalog, Directory.Build.props, E2EConfig.cs, BWC_ROOT_APPS, and the NSIS defines`);
}

/** Historical setup inventories exclude the outputs of later tools and keep the shared suite icon and the older tools. */
function checkHistoricalInstallerLayouts() {
  const name = "installer E2E: legacy layouts omit later tools without losing shared assets";
  const files = PUBLISH_FIXTURE.map((rel) => ({ rel, abs: rel, size: 0 }));
  const secpol = ["BwcSecpol.exe", "BwcSecpol.dll", "Bwc.Secpol.dll", "Bwc.SecurityPolicy.dll"];
  const taskschd = ["BwcTaskschd.exe", "BwcTaskschd.dll", "Bwc.Taskschd.dll", "Bwc.TaskScheduler.dll"];
  const cases = [
    ["0.1.x", oldLayoutFiles(files), [...secpol, ...taskschd]],
    ["0.2.x", twoToolLayoutFiles(files), [...secpol, ...taskschd]],
    ["0.3.0", threeToolLayoutFiles(files), [...secpol, ...taskschd]],
    ["0.4.2", fourToolLayoutFiles(files), taskschd],
  ];
  const problems = [];
  for (const [label, kept, dropped] of cases) {
    const names = kept.map((file) => file.rel);
    for (const file of dropped) {
      if (names.includes(file)) problems.push(`${label} legacy payload still contains ${file}`);
    }
    if (!names.includes("bwc.ico")) problems.push(`${label} legacy payload lost shared bwc.ico`);
  }
  const source = readRepoFile("installer", "bwc.nsi");
  const old01 = oldLayoutNsisSource(source, "C:\\installer");
  const old02 = twoToolLayoutNsisSource(source, "C:\\installer");
  const old03 = threeToolLayoutNsisSource(source, "C:\\installer");
  const old04 = fourToolLayoutNsisSource(source, "C:\\installer");
  for (const [label, text, omitted] of [["0.1.x", old01, ["SECPOL", "TASKSCHD"]], ["0.2.x", old02, ["SECPOL", "TASKSCHD"]], ["0.3.0", old03, ["SECPOL", "TASKSCHD"]], ["0.4.2", old04, ["TASKSCHD"]]]) {
    for (const key of omitted) {
      if (new RegExp(`CreateShortCut[^\\n]*BWC_${key}_SHORTCUT`).test(text)) problems.push(`${label} NSIS fixture creates the ${key} shortcut`);
      if (new RegExp(`BWC_SET_AUMID_BODY[^\\n]*BWC_${key}_AUMID`).test(text)) problems.push(`${label} NSIS fixture sets the ${key} AUMID`);
    }
    if (!text.includes('!define BWC_ROOT "C:\\installer"')) problems.push(`${label} NSIS fixture did not point BWC_ROOT at the installer folder`);
  }
  if (!/CreateShortCut[^\n]*BWC_SERVICES_SHORTCUT/.test(old03)) problems.push("0.3.0 NSIS fixture lost the Services shortcut");
  if (!/BWC_SET_AUMID_BODY[^\n]*BWC_SERVICES_AUMID/.test(old03)) problems.push("0.3.0 NSIS fixture lost the Services AUMID");
  if (!/CreateShortCut[^\n]*BWC_SECPOL_SHORTCUT/.test(old04)) problems.push("0.4.2 NSIS fixture lost the Secpol shortcut");
  if (!/BWC_SET_AUMID_BODY[^\n]*BWC_SECPOL_AUMID/.test(old04)) problems.push("0.4.2 NSIS fixture lost the Secpol AUMID");
  if (problems.length) fail(name, problems.join("; "));
  else pass(name, "0.1.x, 0.2.x, 0.3.0 and 0.4.2 payloads omit the later tools, preserve bwc.ico, and retain the prior shortcut sets");
}

function checkRunAppHelp() {
  const name = "run-app: help lists every catalog tool";
  const result = runNode([path.join(SCRIPTS, "run-app.js"), "--help"], cleanEnv());
  const expected = TOOLS.map((tool) => tool.id).join("|");
  const usage = result.output.match(/<([^>]+)>/);
  const problems = [];
  if (result.status !== 0) problems.push("--help exited " + result.status + ": " + result.output);
  if (usage?.[1] !== expected) {
    problems.push("usage listed " + (usage?.[1] ?? "(no app list)") + ", expected " + expected);
  }
  if (!result.output.toLowerCase().includes("services")) problems.push("help omitted the Services tool");
  if (!result.output.toLowerCase().includes("secpol")) problems.push("help omitted the Secpol tool");
  if (!result.output.toLowerCase().includes("taskschd")) problems.push("help omitted the Task Scheduler tool");
  if (problems.length) fail(name, problems.join("; "));
  else pass(name, expected + " shown by --help without launching an app");
}

/** Flavor-selected notice generation must never combine E2E outputs with ship dependencies. */
function checkNoticeFlavorSelection() {
  const name = "notices: selected flavor assets and runtimeconfig stay together";
  const fixtureRoot = fs.mkdtempSync(path.join(os.tmpdir(), "bwc-notices-selftest-"));
  const cacheRoot = path.join(fixtureRoot, "nuget-cache");
  const rids = ["win-x64", "win-arm64"];
  const problems = [];
  const writePackage = (id, version) => {
    const directory = path.join(cacheRoot, id.toLowerCase(), version);
    fs.mkdirSync(directory, { recursive: true });
    fs.writeFileSync(
      path.join(directory, id.toLowerCase() + ".nuspec"),
      "<package><metadata><id>" + id + "</id><license type=\"expression\">MIT</license></metadata></package>",
      "utf8",
    );
  };
  const writeAssets = (project, flavor, packageId, version) => {
    const flavorDir = project.flavorIsolated ? [flavor === "e2e" ? "E2E" : "ship"] : [];
    const file = path.join(fixtureRoot, project.projectDir, "obj", ...flavorDir, "project.assets.json");
    const key = packageId + "/" + version;
    const targets = Object.fromEntries(rids.map((rid) => [
      "net8.0/" + rid,
      { [key]: { runtime: { "lib/net8.0/fixture.dll": {} } } },
    ]));
    fs.mkdirSync(path.dirname(file), { recursive: true });
    fs.writeFileSync(file, JSON.stringify({ libraries: { [key]: { type: "package" } }, targets }), "utf8");
    return file;
  };
  const writeRuntimeConfig = (directory, version) => {
    const file = path.join(directory, "BetterWindowsConfig.runtimeconfig.json");
    fs.mkdirSync(path.dirname(file), { recursive: true });
    fs.writeFileSync(
      file,
      JSON.stringify({ runtimeOptions: { includedFrameworks: [{ name: "Microsoft.NETCore.App", version }] } }),
      "utf8",
    );
    return file;
  };
  const generate = (options) => generateNugetNotices({ root: fixtureRoot, cacheRoot, ...options });
  const expectText = (text, label, expected, present) => {
    if (text.includes(expected) !== present) {
      problems.push(label + ": expected " + (present ? "to contain " : "not to contain ") + JSON.stringify(expected));
    }
  };

  try {
    for (const project of [...TOOLS, BWC_UPDATE]) {
      if (project.flavorIsolated) {
        writeAssets(project, "ship", "Fixture.Ship", "1.0.0");
        writeAssets(project, "e2e", "Fixture.E2E", "2.0.0");
      } else {
        writeAssets(project, "ship", "Fixture.Common", "3.0.0");
      }
    }
    for (const [id, version] of [
      ["Fixture.Ship", "1.0.0"],
      ["Fixture.E2E", "2.0.0"],
      ["Fixture.Common", "3.0.0"],
      ["Microsoft.NETCore.App.Runtime.win-x64", "8.0.0"],
      ["Microsoft.NETCore.App.Runtime.win-x64", "9.9.9"],
      ["Microsoft.NETCore.App.Runtime.win-arm64", "8.1.0"],
    ]) {
      writePackage(id, version);
    }

    const shipX64 = path.join(fixtureRoot, "publish", "win-x64");
    const e2eX64 = path.join(fixtureRoot, "publish", "win-x64-e2e");
    const shipArm64 = path.join(fixtureRoot, "publish", "win-arm64");
    writeRuntimeConfig(shipX64, "8.0.0");
    const e2eX64Config = writeRuntimeConfig(e2eX64, "9.9.9");
    writeRuntimeConfig(shipArm64, "8.1.0");

    const e2eOut = path.join(fixtureRoot, "notices", "e2e.txt");
    generate({ rid: "win-x64", flavor: "e2e", publishDir: e2eX64, outPath: e2eOut });
    const e2eText = fs.readFileSync(e2eOut, "utf8");
    expectText(e2eText, "E2E flavor", "Package: Fixture.E2E 2.0.0", true);
    expectText(e2eText, "E2E flavor", "Package: Fixture.Ship 1.0.0", false);
    expectText(e2eText, "E2E runtime", "Package: Microsoft.NETCore.App.Runtime.win-x64 9.9.9", true);
    expectText(e2eText, "E2E runtime", "Package: Microsoft.NETCore.App.Runtime.win-x64 8.0.0", false);

    const shipOut = path.join(fixtureRoot, "notices", "ship.txt");
    generate({ rid: "win-x64", outPath: shipOut });
    const shipText = fs.readFileSync(shipOut, "utf8");
    expectText(shipText, "standalone ship default", "Package: Fixture.Ship 1.0.0", true);
    expectText(shipText, "standalone ship default", "Package: Fixture.E2E 2.0.0", false);
    expectText(shipText, "standalone ship runtime", "Package: Microsoft.NETCore.App.Runtime.win-x64 8.0.0", true);

    const bothOut = path.join(fixtureRoot, "notices", "both-rids.txt");
    generate({ outPath: bothOut });
    const bothText = fs.readFileSync(bothOut, "utf8");
    expectText(bothText, "both-RID ship default", "Package: Fixture.Ship 1.0.0", true);
    expectText(bothText, "both-RID x64 runtime", "Package: Microsoft.NETCore.App.Runtime.win-x64 8.0.0", true);
    expectText(bothText, "both-RID arm64 runtime", "Package: Microsoft.NETCore.App.Runtime.win-arm64 8.1.0", true);

    const isolatedProject = TOOLS.find((tool) => tool.flavorIsolated);
    const e2eAssets = path.join(fixtureRoot, isolatedProject.projectDir, "obj", "E2E", "project.assets.json");
    const savedAssets = fs.readFileSync(e2eAssets);
    fs.rmSync(e2eAssets);
    let assetFailure = null;
    try {
      generate({
        rid: "win-x64",
        flavor: "e2e",
        publishDir: e2eX64,
        outPath: path.join(fixtureRoot, "missing-assets.txt"),
      });
    } catch (error) {
      assetFailure = error;
    } finally {
      fs.writeFileSync(e2eAssets, savedAssets);
    }
    if (!(assetFailure instanceof Error) || !assetFailure.message.includes("E2E")) {
      problems.push("missing E2E assets silently used the ship assets");
    }

    const savedRuntimeConfig = fs.readFileSync(e2eX64Config);
    fs.rmSync(e2eX64Config);
    let runtimeFailure = null;
    try {
      generate({
        rid: "win-x64",
        flavor: "e2e",
        publishDir: e2eX64,
        outPath: path.join(fixtureRoot, "missing-runtime.txt"),
      });
    } catch (error) {
      runtimeFailure = error;
    } finally {
      fs.writeFileSync(e2eX64Config, savedRuntimeConfig);
    }
    if (!(runtimeFailure instanceof Error) || !runtimeFailure.message.includes("win-x64-e2e")) {
      problems.push("missing E2E runtimeconfig silently used the ship runtimeconfig");
    }

    if (problems.length) fail(name, problems.join("; "));
    else pass(name, "E2E selection, missing-file refusals, standalone ship default, and both-RID mode");
  } finally {
    fs.rmSync(fixtureRoot, { recursive: true, force: true });
  }
}

/** Every shipped file needs a notice (build-scripts.md, "Third-party notices leave out a shipped file"). */
function checkNoticeCoverage() {
  const name = "notices: every shipped file belongs to a listed package";
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "bwc-notices-coverage-"));
  const cacheRoot = path.join(root, "nuget-cache");
  const publishDir = path.join(root, "publish", "win-x64");
  const outPath = path.join(root, "notices.txt");
  const problems = [];
  const writeFile = (file, text) => {
    fs.mkdirSync(path.dirname(file), { recursive: true });
    fs.writeFileSync(file, text);
  };
  const writePackage = (id, license, files = []) => {
    const directory = path.join(cacheRoot, id.toLowerCase(), "1.0.0");
    writeFile(path.join(directory, `${id.toLowerCase()}.nuspec`), `<package><metadata><id>${id}</id>${license}</metadata></package>`);
    for (const file of files) writeFile(path.join(directory, file), "library\n");
  };
  const MIT = '<license type="expression">MIT</license>';
  // The projection is a downloaded pack, the framework file sits in a package with no runtime assets, and the NativeAOT
  // runtime has no file in the publish folder.
  const packs = ["Microsoft.Windows.SDK.NET.Ref", "Microsoft.NETCore.App.Runtime.NativeAOT.win-x64", "Microsoft.NETCore.App.Runtime.win-x64"];
  const writeAssets = (downloads) => {
    for (const project of [...TOOLS, BWC_UPDATE]) {
      writeFile(
        path.join(root, project.projectDir, "obj", ...(project.flavorIsolated ? ["ship"] : []), "project.assets.json"),
        JSON.stringify({
          libraries: { "Fixture.Ship/1.0.0": { type: "package" }, "Fixture.Framework/1.0.0": { type: "package" }, "Bwc.Core/0.0.1": { type: "project" } },
          targets: { "net10.0/win-x64": { "Fixture.Ship/1.0.0": { runtime: { "lib/net10.0/Fixture.Ship.dll": {} } }, "Fixture.Framework/1.0.0": {} } },
          project: { frameworks: { "net10.0": { downloadDependencies: downloads.map((id) => ({ name: id, version: "[1.0.0, 1.0.0]" })) } } },
        }),
      );
    }
  };
  const generate = () => {
    try {
      generateNugetNotices({ root, cacheRoot, rid: "win-x64", publishDir, outPath });
      return { text: fs.readFileSync(outPath, "utf8"), error: null };
    } catch (error) {
      return { text: "", error: error.message };
    }
  };
  const expectError = (label, named) => {
    const { error } = generate();
    if (error === null || !error.includes(named)) problems.push(`${label}: expected a failure that names ${named}, got ${error ?? "a pass"}`);
  };
  try {
    writePackage("Fixture.Ship", MIT, ["lib/net10.0/Fixture.Ship.dll"]);
    writePackage("Fixture.Framework", MIT, ["runtimes-framework/win-x64/native/Framework.dll"]);
    writePackage("Microsoft.NETCore.App.Runtime.win-x64", MIT, ["runtimes/win-x64/lib/System.Runtime.dll"]);
    writePackage("Microsoft.NETCore.App.Runtime.NativeAOT.win-x64", MIT);
    writePackage("Microsoft.Windows.SDK.NET.Ref", "<licenseUrl>https://aka.ms/WinSDKLicenseURL</licenseUrl>", ["lib/net8.0/WinRT.Runtime.dll"]);
    writeAssets(packs);
    writeFile(
      path.join(publishDir, "BetterWindowsConfig.runtimeconfig.json"),
      JSON.stringify({ runtimeOptions: { includedFrameworks: [{ name: "Microsoft.NETCore.App", version: "1.0.0" }] } }),
    );
    for (const file of ["BetterWindowsConfig.exe", "Bwc.Core.dll", "BwcUpdate.exe", "Fixture.Ship.dll", "Framework.dll", "System.Runtime.dll", "WinRT.Runtime.dll", "en-us/notes.mui"]) {
      writeFile(path.join(publishDir, file), "shipped\n");
    }
    const { text, error } = generate();
    if (error) problems.push(`the complete fixture failed: ${error}`);
    for (const id of ["Fixture.Ship", "Fixture.Framework", ...packs]) {
      if (!text.includes(`Package: ${id} 1.0.0`)) problems.push(`${id} is not listed`);
    }
    if (!text.includes("License URL: https://aka.ms/WinSDKLicenseURL")) problems.push("the license URL of the Windows SDK projection is not listed");

    writeFile(path.join(publishDir, "tools", "Unknown.Vendor.dll"), "shipped\n");
    expectError("a file of no restored package", "tools/Unknown.Vendor.dll");
    fs.rmSync(path.join(publishDir, "tools"), { recursive: true });

    writeAssets(packs.filter((id) => !id.includes("NativeAOT")));
    expectError("BwcUpdate.exe without the NativeAOT runtime package", "Microsoft.NETCore.App.Runtime.NativeAOT.win-x64");
    writeAssets(packs);

    writePackage("Microsoft.Windows.SDK.NET.Ref", "", ["lib/net8.0/WinRT.Runtime.dll"]);
    expectError("a package that names no license", "Microsoft.Windows.SDK.NET.Ref");
    if (problems.length) fail(name, problems.join("; "));
    else pass(name, "projection, framework file, and NativeAOT runtime listed; unknown file, missing runtime, and missing license refused");
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
}

/** Run-owned installer results cannot be replaced by another concurrent or stale run's file. */
function checkInstallerResultBinding() {
  const name = "installer E2E: result identity and child verdict are bound to one run";
  const expected = {
    rid: "win-x64",
    flavor: "e2e",
    runId: "20261201T120000Z-deadbeef",
    versions: { from: "0.3.0", to: "0.3.1", oldLayout: "0.1.99", oldTwoToolLayout: "0.2.99", oldThreeToolLayout: "0.3.0", oldFourToolLayout: "0.4.2" },
  };
  const valid = {
    schema: 1,
    ...expected,
    pass: true,
    checks: [{ id: "proof.required", pass: true }],
  };
  const required = ["proof.required"];
  const cases = [
    ["valid owned result", valid, 0, required, false],
    ["different rid", { ...valid, rid: "win-arm64" }, 0, required, true],
    ["different flavor", { ...valid, flavor: "ship" }, 0, required, true],
    ["different run id", { ...valid, runId: "another-run" }, 0, required, true],
    ["different source version", { ...valid, versions: { ...expected.versions, from: "0.2.99" } }, 0, required, true],
    ["different target version", { ...valid, versions: { ...expected.versions, to: "0.3.2" } }, 0, required, true],
    ["different 0.1.x version", { ...valid, versions: { ...expected.versions, oldLayout: "0.1.98" } }, 0, required, true],
    ["different 0.2.x version", { ...valid, versions: { ...expected.versions, oldTwoToolLayout: "0.2.98" } }, 0, required, true],
    ["different 0.3.0 legacy version", { ...valid, versions: { ...expected.versions, oldThreeToolLayout: "0.3.1" } }, 0, required, true],
    ["different 0.4.2 legacy version", { ...valid, versions: { ...expected.versions, oldFourToolLayout: "0.4.1" } }, 0, required, true],
    ["empty checks", { ...valid, checks: [] }, 0, required, true],
    ["failed check", { ...valid, pass: false, checks: [{ id: "proof.required", pass: false }] }, 0, required, true],
    ["missing proof", valid, 0, ["proof.missing"], true],
    ["failed child", valid, 1, required, true],
  ];
  const problems = [];
  const firstPath = installerResultPath(path.join("artifacts", "e2e"), expected.rid, expected.runId);
  const secondPath = installerResultPath(path.join("artifacts", "e2e"), expected.rid, "20261201T120001Z-deadbeef");
  if (firstPath === secondPath || path.basename(firstPath) !== `${expected.rid}-${expected.runId}.json`) {
    problems.push("distinct invocation ids did not get distinct run-owned result paths");
  }
  for (const [label, document, childStatus, proofs, shouldFail] of cases) {
    const found = installerResultProblems(document, expected, childStatus, proofs);
    if ((found.length > 0) !== shouldFail) problems.push(`${label}: ${found.length ? found.join("; ") : "unexpectedly passed"}`);
  }
  if (problems.length) fail(name, problems.join("; "));
  else pass(name, `${cases.length} identity, required-proof and child-status cases`);
}

function checkDefines() {
  const name = "defines: BWC_SIGN is passed only when signing is enforced";
  const enforced = signingDefines({
    enabled: true,
    scriptPath: SIGN_PS1,
    uninstallerCopy: path.join(os.tmpdir(), "uninstaller-signed.exe"),
  }).map(([defineName]) => defineName);
  const skipped = signingDefines({ enabled: false, scriptPath: SIGN_PS1, uninstallerCopy: "x" });
  const problems = [];
  if (JSON.stringify(enforced) !== JSON.stringify(["BWC_SIGN", "BWC_SIGN_SCRIPT", "BWC_SIGN_UNINST_COPY"])) {
    problems.push(`enforced defines were ${enforced.join(",")}`);
  }
  if (skipped.length !== 0) problems.push("skipped signing still passes defines");
  if (problems.length) fail(name, problems.join("; "));
  else pass(name, "BWC_SIGN, BWC_SIGN_SCRIPT, and BWC_SIGN_UNINST_COPY only when enforced");
}

function checkPathGuard() {
  const name = "paths: characters that break the NSIS string are refused";
  const problems = [];
  if (signingPathProblem(SIGN_PS1) !== null) problems.push("the repository path was refused");
  for (const bad of ['C:\\a"b\\x.ps1', "C:\\a'b\\x.ps1", "C:\\a$b\\x.ps1", "C:\\a%b\\x.ps1", "C:\\a`b\\x.ps1", "C:\\a\nb"]) {
    if (signingPathProblem(bad) === null) problems.push(`accepted ${JSON.stringify(bad)}`);
  }
  if (problems.length) fail(name, problems.join("; "));
  else pass(name, "quotes, dollar, percent, apostrophe, backtick, and line breaks are refused");
}

function checkNsisSource(fixtureDir) {
  const name = "nsis: bwc.nsi is consistent with the signing defines";
  const files = PUBLISH_FIXTURE.map((rel) => ({ rel, abs: path.join(fixtureDir, rel), size: 0 }));
  try {
    const problems = auditNsisSource({
      scriptPath: NSIS_SCRIPT,
      installerDir: path.dirname(NSIS_SCRIPT),
      defines: [...NSIS_REQUIRED_DEFINES, ...SIGNING_DEFINE_NAMES],
      payloadText: buildPayloadNsh(files, { rid: "win-x64", flavor: "ship" }),
    });
    if (problems.length) fail(name, problems.join("; "));
    else pass(name, "every ${BWC_SIGN*} use is defined in both signing modes");
  } catch (error) {
    fail(name, error instanceof Error ? error.message : String(error));
  }
}

function checkDryRuns() {
  for (const rid of ["win-x64", "win-arm64"]) {
    const enforce = runNode([BUILD_INSTALLER, "--rid", rid, "--dry-run"], cleanEnv());
    const name = `dry run: ${rid} with signing enforced`;
    if (enforce.status !== 0 || !enforce.output.includes("signing: ")) {
      fail(name, `exit ${enforce.status}; ${enforce.output.slice(-400)}`);
    } else if (!enforce.output.includes("AZURE_CLIENT_ID")) {
      fail(name, "the dry run did not name the missing variables");
    } else {
      pass(name, "exit 0 without NSIS; names the missing variables and the signing plan");
    }
  }
  const skipName = "dry run: win-arm64 with SKIP_WIN_CODESIGN=1";
  const skipped = runNode([BUILD_INSTALLER, "--rid", "win-arm64", "--dry-run"], cleanEnv({ SKIP_WIN_CODESIGN: "1" }));
  if (skipped.status !== 0 || !skipped.output.includes("skipped")) {
    fail(skipName, `exit ${skipped.status}; ${skipped.output.slice(-400)}`);
  } else {
    pass(skipName, "exit 0 and the plan says signing is skipped");
  }
}

/** S6: a setup EXE that fails its signature check is removed, and a failed action still throws. */
function checkSetupRemovedOnFailure(workDir) {
  const name = "build-installer: a setup EXE that fails its signature check is deleted";
  const failing = path.join(workDir, "failing-setup.exe");
  fs.writeFileSync(failing, "unsigned setup stand-in\n");
  let threw = false;
  try {
    removeFileOnFailure(failing, () => {
      throw new Error("Authenticode verification failed for failing-setup.exe");
    });
  } catch {
    threw = true;
  }
  const kept = path.join(workDir, "kept-setup.exe");
  fs.writeFileSync(kept, "verified setup stand-in\n");
  removeFileOnFailure(kept, () => {});
  if (!threw || fs.existsSync(failing)) {
    fail(name, `threw ${threw}, file still present ${fs.existsSync(failing)}`);
  } else if (!fs.existsSync(kept)) {
    fail(name, "a file that passed the check was deleted");
  } else {
    pass(name, "the failing file is removed and the error is rethrown; a passing file is kept");
  }
}

/** S6: a ship build refuses a --version that differs from package.json; an e2e build may use it. */
function checkShipVersionGate() {
  const name = "build-installer: a ship build refuses --version that differs from package.json";
  const argv = (...extra) => ["node", BUILD_INSTALLER, "--rid", "win-x64", ...extra];
  const refusesShip = (() => {
    try {
      parseArgs(argv("--version", "9.9.9"), "0.4.1");
      return false;
    } catch {
      return true;
    }
  })();
  const acceptsE2e = (() => {
    try {
      parseArgs(argv("--flavor", "e2e", "--version", "9.9.9"), "0.4.1");
      return true;
    } catch {
      return false;
    }
  })();
  const acceptsSame = (() => {
    try {
      parseArgs(argv("--version", "0.4.1"), "0.4.1");
      return true;
    } catch {
      return false;
    }
  })();
  if (refusesShip && acceptsE2e && acceptsSame) {
    pass(name, "a ship build with another version is refused; e2e and the package version are accepted");
  } else {
    fail(name, `ship refused ${refusesShip}, e2e accepted ${acceptsE2e}, same version accepted ${acceptsSame}`);
  }
}

function checkSignSkip(fixtureFile) {
  const name = "sign: SKIP_WIN_CODESIGN=1 skips without touching the file";
  const before = fs.readFileSync(fixtureFile);
  const result = runPowerShell(SIGN_PS1, ["-FilePath", fixtureFile], cleanEnv({ SKIP_WIN_CODESIGN: "1" }));
  const after = fs.readFileSync(fixtureFile);
  if (result.status !== 0 || !result.output.includes(SKIP_MESSAGE) || !before.equals(after)) {
    fail(name, `exit ${result.status}; ${result.output.slice(-300)}`);
  } else {
    pass(name, "exit 0, skip message printed, file bytes unchanged");
  }
}

function checkSignMissing(fixtureFile) {
  const name = "sign: unset and 0 both fail naming a missing variable";
  const problems = [];
  for (const value of [undefined, "0"]) {
    const env = cleanEnv(value === undefined ? {} : { SKIP_WIN_CODESIGN: value });
    const result = runPowerShell(SIGN_PS1, ["-FilePath", fixtureFile], env);
    if (result.status === 0 || !result.output.includes("AZURE_CLIENT_ID")) {
      problems.push(`SKIP=${value ?? "(unset)"} exit ${result.status}`);
    }
  }
  if (problems.length) fail(name, problems.join("; "));
  else pass(name, "exit non-zero and the message names AZURE_CLIENT_ID");
}

function checkSignNoTools() {
  const name = "sign: no client tools fails with the setup hint";
  const result = runPowerShell(SIGN_PS1, ["-CheckOnly"], fullAzureEnv());
  if (result.status === 0) {
    skip(name, "the Artifact Signing Client Tools are installed here, so the refusal cannot happen");
  } else if (!result.output.includes(SETUP_HINT)) {
    fail(name, `exit ${result.status}; ${result.output.slice(-300)}`);
  } else {
    pass(name, `exit ${result.status} and the message names ${SETUP_HINT}`);
  }
}

function checkOverrides() {
  const missingTool = path.join(os.tmpdir(), "bwc-selftest-missing", "signtool.exe");
  const missingDlib = path.join(os.tmpdir(), "bwc-selftest-missing", "Azure.CodeSigning.Dlib.dll");
  const signtool = runPowerShell(SIGN_PS1, ["-CheckOnly"], fullAzureEnv({
    AZURE_ARTIFACT_SIGNING_SIGNTOOL_PATH: missingTool,
  }));
  const signtoolName = "sign: SIGNTOOL override that does not exist is refused";
  if (signtool.status === 0 || !signtool.output.includes("Configured SignTool was not found")) {
    fail(signtoolName, `exit ${signtool.status}; ${signtool.output.slice(-300)}`);
  } else {
    pass(signtoolName, "refused with the configured path");
  }
  const dlib = runPowerShell(SIGN_PS1, ["-CheckOnly"], fullAzureEnv({
    AZURE_ARTIFACT_SIGNING_DLIB_PATH: missingDlib,
  }));
  const dlibName = "sign: DLIB override that does not exist is refused";
  if (dlib.status === 0 || !dlib.output.includes("Configured Artifact Signing dlib was not found")) {
    fail(dlibName, `exit ${dlib.status}; ${dlib.output.slice(-300)}`);
  } else {
    pass(dlibName, "refused with the configured path");
  }
  checkValidOverrides();
}

function checkValidOverrides() {
  const name = "sign: existing SIGNTOOL and DLIB overrides are accepted";
  const sdk = findSdkSignTool();
  if (!sdk) {
    skip(name, "no Windows SDK signtool.exe (x64) to use as the override");
    return;
  }
  const dlibDir = fs.mkdtempSync(path.join(os.tmpdir(), "bwc-selftest-dlib-"));
  try {
    const dlib = path.join(dlibDir, "Azure.CodeSigning.Dlib.dll");
    fs.writeFileSync(dlib, "selftest placeholder, never loaded\n");
    const result = runPowerShell(SIGN_PS1, ["-CheckOnly"], fullAzureEnv({
      AZURE_ARTIFACT_SIGNING_SIGNTOOL_PATH: sdk,
      AZURE_ARTIFACT_SIGNING_DLIB_PATH: dlib,
    }));
    if (result.status !== 0 || !result.output.includes(sdk) || !result.output.includes(dlib)) {
      fail(name, `exit ${result.status}; ${result.output.slice(-300)}`);
    } else {
      pass(name, "-CheckOnly exits 0 and prints both paths; nothing is signed");
    }
  } finally {
    fs.rmSync(dlibDir, { recursive: true, force: true });
  }
}

function checkVerify(fixtureFile) {
  const skipName = "verify: SKIP_WIN_CODESIGN=1 skips";
  const skipped = runPowerShell(VERIFY_PS1, ["-Files", fixtureFile], cleanEnv({ SKIP_WIN_CODESIGN: "1" }));
  if (skipped.status !== 0 || !skipped.output.includes(VERIFY_SKIP_MESSAGE)) {
    fail(skipName, `exit ${skipped.status}; ${skipped.output.slice(-300)}`);
  } else {
    pass(skipName, "exit 0 with the skip message");
  }

  const envName = "verify: missing publisher variables are named";
  const noPublisher = runPowerShell(VERIFY_PS1, ["-Files", fixtureFile], cleanEnv());
  if (noPublisher.status === 0 || !noPublisher.output.includes("AZURE_ARTIFACT_SIGNING_PUBLISHER")) {
    fail(envName, `exit ${noPublisher.status}; ${noPublisher.output.slice(-300)}`);
  } else {
    pass(envName, "exit non-zero and the message names AZURE_ARTIFACT_SIGNING_PUBLISHER");
  }

  const emptyName = "verify: an empty file list is refused";
  const empty = runPowerShell(VERIFY_PS1, ["-Files", ""], fullAzureEnv());
  if (empty.status === 0 || empty.output.includes("Verified ")) {
    fail(emptyName, `exit ${empty.status}; ${empty.output.slice(-300)}`);
  } else {
    pass(emptyName, `exit ${empty.status}; nothing was reported as verified`);
  }
}

function checkUnsignedExe(workDir) {
  const name = "verify: an unsigned BWC exe is refused";
  const publishExe = findUnsignedPublishExe();
  const source = publishExe ?? path.join(workDir, "source-unsigned.exe");
  if (!publishExe) fs.writeFileSync(source, minimalUnsignedPe());
  const copy = path.join(workDir, "unsigned-copy", path.basename(source));
  fs.mkdirSync(path.dirname(copy), { recursive: true });
  fs.copyFileSync(source, copy);
  const origin = publishExe ? "a BWC-built file from publish/" : "a minimal unsigned PE (no publish/ folder)";
  const result = runPowerShell(VERIFY_PS1, ["-Files", copy], fullAzureEnv());
  if (result.status === 0 || !result.output.includes("Invalid or missing Authenticode signature")) {
    fail(name, `exit ${result.status}; ${result.output.slice(-300)}`);
  } else {
    pass(name, `exit ${result.status} for ${origin}`);
  }
}

function writeResult(overall) {
  fs.mkdirSync(path.dirname(RESULT_FILE), { recursive: true });
  const record = {
    schema: 1,
    pass: overall,
    platform: process.platform,
    counts: {
      pass: results.filter((r) => r.status === "pass").length,
      fail: results.filter((r) => r.status === "fail").length,
      skip: results.filter((r) => r.status === "skip").length,
    },
    checks: results,
  };
  fs.writeFileSync(RESULT_FILE, `${JSON.stringify(record, null, 2)}\n`, "utf8");
}

function main() {
  const workDir = fs.mkdtempSync(path.join(os.tmpdir(), "bwc-signing-selftest-"));
  try {
    const publishDir = path.join(workDir, "publish");
    fs.mkdirSync(publishDir, { recursive: true });
    for (const name of PUBLISH_FIXTURE) fs.writeFileSync(path.join(publishDir, name), "");
    fs.mkdirSync(path.join(publishDir, "en-us"));
    fs.writeFileSync(path.join(publishDir, "en-us", "Bwc.UI.resources.dll"), "");
    const fixtureFile = path.join(workDir, "sample.exe");
    fs.writeFileSync(fixtureFile, "selftest fixture, not a real program\n");

    const checks = [
      checkPolicy,
      checkMissingVariables,
      () => checkTargets(publishDir),
      checkToolCatalog,
      checkToolLists,
      checkHistoricalInstallerLayouts,
      checkRunAppHelp,
      checkNoticeFlavorSelection,
      checkNoticeCoverage,
      checkInstallerResultBinding,
      checkDefines,
      checkPathGuard,
      () => checkNsisSource(publishDir),
      checkDryRuns,
      checkShipVersionGate,
      () => checkSetupRemovedOnFailure(workDir),
    ];
    for (const check of checks) {
      try {
        check();
      } catch (error) {
        fail(check.name || "check", error instanceof Error ? error.message : String(error));
      }
    }

    if (process.platform === "win32") {
      const psChecks = [
        () => checkSignSkip(fixtureFile),
        () => checkSignMissing(fixtureFile),
        checkSignNoTools,
        checkOverrides,
        () => checkVerify(fixtureFile),
        () => checkUnsignedExe(workDir),
      ];
      for (const check of psChecks) {
        try {
          check();
        } catch (error) {
          fail("powershell check", error instanceof Error ? error.message : String(error));
        }
      }
    } else {
      skip("powershell checks", "run on Windows only; the policy, target, define, and dry-run checks ran");
    }
  } finally {
    fs.rmSync(workDir, { recursive: true, force: true });
  }

  for (const result of results) {
    console.log(`${result.status.toUpperCase()} ${result.name}: ${result.detail}`);
  }
  const failed = results.filter((result) => result.status === "fail").length;
  const skipped = results.filter((result) => result.status === "skip").length;
  console.log(
    `artifact-signing-selftest: ${results.length - failed - skipped} passed, ${failed} failed, ${skipped} skipped.`,
  );
  writeResult(failed === 0);
  return failed === 0 ? 0 : 1;
}

process.exitCode = main();
