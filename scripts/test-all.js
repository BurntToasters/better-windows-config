#!/usr/bin/env node
/**
 * Run the local quality gate in a fixed order and record the result.
 * Steps are sequential; the first failure stops the run so later steps cannot
 * hide the cause. The full mode adds the ship publish and E2E steps.
 */
import { spawn, spawnSync } from "node:child_process";
import { randomUUID } from "node:crypto";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { isDirectExecutionOf } from "./direct-execution.mjs";
import { elevationState } from "./elevated-runner/elevation.mjs";
import {
  checkPublishFlavor,
  formatFlavorReport,
  publishFolderName,
} from "./flavor-metadata.js";
import { resolveExecutable, runRestrictedSync, windowsPowerShell } from "./lib/run-restricted.js";
import { sameCleanSourceState } from "./lib/release-policy.js";
import { POLICY_FILES, REGISTRY_POL } from "./lib/local-policy-files.js";
import { probeComputer, probeEventLog, probeRestricted, probeTempFolder, SKIP_CONDITIONS, skipConditions } from "./lib/skip-conditions.js";
import { judgeTestOutput, parseDotnetSkipped, readSkipList, stripAnsi, testEnvironment } from "./lib/test-run.js";

const SCRIPT = "scripts/test-all.js";
const ROOT = path.dirname(path.dirname(fileURLToPath(import.meta.url)));
const GATE_DIR = path.join(ROOT, "artifacts", "gate");
const ARTIFACT = path.join(GATE_DIR, "result.json");
// A passing full run also writes this copy. A stable release presents it when its gate is a quick run.
const E2E_PROOF_ARTIFACT = path.join(GATE_DIR, "e2e-proof.json");
const LOG_DIR = path.join(GATE_DIR, "logs");
const E2E_RESULT_DIR = path.join(ROOT, "artifacts", "e2e");
const ARTIFACT_SCHEMA = 2;
const ALL_RIDS = "all";
const ALL_RID_ORDER = ["win-arm64", "win-x64"];
const DOTNET_FALLBACK = "C:\\Program Files\\dotnet\\dotnet.exe";
const MAX_BUFFER = 256 * 1024 * 1024;
// A full E2E suite takes about 30 minutes on Arm64 and longer for x64 under emulation.
const STEP_TIMEOUT_MS = 90 * 60 * 1000;
const PROBE_TIMEOUT_MS = 60 * 1000;

const RID_PLATFORMS = new Map([
  ["win-x64", "x64"],
  ["win-arm64", "ARM64"],
]);

function defaultRid() {
  if (process.arch === "arm64") return "win-arm64";
  if (process.arch === "x64") return "win-x64";
  return null;
}

// The test projects always build and run for the host architecture, whatever --rid is.
// --rid only picks the app RID for the publish and E2E steps. An x64 app runs under emulation
// on ARM64 Windows, but the x64 test host cannot start there without an x64 runtime.
function hostPlatform() {
  if (process.arch === "arm64") return "ARM64";
  if (process.arch === "x64") return "x64";
  return null;
}

function stepNames(options) {
  return buildPlan({ rid: "win-x64", releaseGate: false, ...options }).steps.map((step) => step.name);
}

function wrapNames(names, width = 100) {
  const lines = [""];
  for (const name of names) {
    const line = lines.at(-1);
    if (line.length > 0 && line.length + name.length + 2 > width) {
      lines.push(name);
    } else {
      lines[lines.length - 1] = line.length === 0 ? name : `${line}, ${name}`;
    }
  }
  return lines.join(",\n");
}

function printHelp() {
  console.log(`Usage:
  node ${SCRIPT} [--rid win-x64|win-arm64|all] [--quick [--release-gate]] [--self-test] [--help]

Runs the quality gate steps in order and writes artifacts/gate/result.json
(schema 2). A full run (without --quick) that passes also writes artifacts/gate/e2e-proof.json,
the GUI E2E proof a stable release needs. Each step's full stdout and stderr goes to
artifacts/gate/logs/<NN>-<step-name>.log; logs from earlier runs are removed first.
The default RID comes from process.arch, never PROCESSOR_ARCHITECTURE.

Steps: ${wrapNames(stepNames({ quick: true }))}.
policy-writer is the static guard for the local group policy writer
(scripts/check-policy-writer.js). The -selftest steps prove that a guard, a release script, this gate, the
elevated runner scripts and the Git hooks still do what they are for. icons compares each app icon with the image
it was made from. tracked-paths fails on an absolute user-profile path in a
tracked text file. oracle-json fails on a tracked docs/parity JSON file that does not parse.
build-oracle-capture and build-oracle-resources build the two projects under tools/.
The four oracle-<area>-selftest steps run the self-tests of the capture tool in artifacts/oracle, without a window.
Each dotnet test step prints its skipped count in the summary. A skipped test that is not in the expected-skips
list of its project fails the step. A step that times out ends its whole process tree.
e2e-timing-selftest runs the --self-test of scripts/e2e-timing-report.js, the ranking and the
check id comparison of E2E result files.
test-update-e2e runs tests/Bwc.Update.Tests with -p:BwcFlavor=E2E, so the
branch compiled only in that flavor runs too. test-gpo and test-policy run tests/Bwc.Gpo.Tests
and tests/Bwc.Policy.Tests without the tests tagged ReleaseGate. test-policy-release-gate runs
only those tests of tests/Bwc.Policy.Tests, in a full gate (or --quick --release-gate), last: it fails while a capture case
still awaits a recapture (docs/failure-modes/quality-gate.md). A step that exits 3 (NOT RUN, for one e2e-ship from an elevated
shell) is a failed step. When run from an elevated shell on Windows (such as OpenSSH as Administrator),
dotnet build and test steps run unelevated through scripts/run-restricted.ps1; e2e-ship never runs there.
Unless --quick, secpol-checks builds the security policy assemblies and runs the check scripts of scripts/e2e on them.
It needs PowerShell 7.6 or later. Each RID then runs publish-ship, verify-flavor-ship, e2e-ship,
publish-e2e, verify-flavor-e2e, e2e-flavor, and after the steps of every RID the one
full-gate-only step test-policy-release-gate runs last (it belongs to no RID, and it fails
the gate when it fails, but never stops the GUI evidence from being collected). verify-flavor-* checks the BwcFlavor
metadata of the publish folder. E2E steps also record the counts from
artifacts/e2e/result-<rid>-<flavor>.json when that file exists. Tests tagged
Elevated are skipped by every step; scripts/elevated-runner/run.js runs them.

Options:
  --rid <rid>     win-x64, win-arm64, or all. Default from process.arch.
                  The test projects always use the host architecture, so
                  win-x64 on an ARM64 machine still runs them as ARM64. all runs
                  the builds and the test projects once, and the publish and
                  E2E steps once for each RID.
  --quick         Run both architecture builds and all test projects, but
                  skip secpol-checks and the publish, flavor, E2E and release gate steps.
  --release-gate  With --quick: also run test-policy-release-gate last.
  --self-test     Check how the gate judges a step: test output, expected skips, the environment and
                  the state of the source tree. Runs no step.
  --help          Show this help.

Exit codes: 0 every step passed, 1 a step failed, 2 argument error.`);
}

function parseArgs(argv) {
  const options = {
    rid: defaultRid(),
    quick: false,
    releaseGate: false,
    help: false,
  };

  for (let index = 0; index < argv.length; index += 1) {
    const arg = argv[index];
    if (arg === "--help" || arg === "-h") {
      options.help = true;
      continue;
    }
    if (arg === "--quick") {
      options.quick = true;
      continue;
    }
    if (arg === "--release-gate") {
      options.releaseGate = true;
      continue;
    }
    if (arg === "--self-test") {
      options.selfTest = true;
      continue;
    }
    if (arg === "--rid") {
      const value = argv[index + 1];
      if (value === undefined || value.startsWith("--")) {
        throw new Error("--rid requires a value");
      }
      options.rid = value;
      index += 1;
      continue;
    }
    if (arg.startsWith("--rid=")) {
      const value = arg.slice("--rid=".length);
      if (!value) {
        throw new Error("--rid requires a value");
      }
      options.rid = value;
      continue;
    }
    throw new Error(`unrecognized argument: ${arg}`);
  }

  if (options.help || options.selfTest) return options;
  if (options.releaseGate && !options.quick) {
    throw new Error(
      "--release-gate is only used with --quick (a full gate already runs test-policy-release-gate)",
    );
  }
  if (hostPlatform() === null) {
    throw new Error(
      `unsupported process.arch "${process.arch}"; the test projects need arm64 or x64`,
    );
  }
  if (options.rid === ALL_RIDS) return options;
  if (!options.rid) {
    throw new Error(
      `unsupported process.arch "${process.arch}"; pass --rid win-x64 or --rid win-arm64`,
    );
  }
  if (!RID_PLATFORMS.has(options.rid)) {
    throw new Error(
      `--rid must be one of ${[...RID_PLATFORMS.keys(), ALL_RIDS].join(", ")}; received ${options.rid}`,
    );
  }
  return options;
}

function nodeStep(name, script, args) {
  return {
    name,
    executable: process.execPath,
    args: [script, ...args],
    display: ["node", script, ...args].join(" "),
  };
}

function dotnetStep(name, args) {
  return {
    name,
    executable: "dotnet",
    args,
    deelevate: true,
    display: ["dotnet", ...args].join(" "),
  };
}

// Runs in this process rather than a child, so its log holds the checker's report.
function flavorStep(rid, flavor) {
  const folder = publishFolderName(rid, flavor);
  return {
    name: `verify-flavor-${flavor}`,
    display: `checkPublishFlavor publish/${folder} ${flavor} (in process)`,
    run() {
      try {
        const report = checkPublishFlavor(
          path.join(ROOT, "publish", folder),
          flavor,
        );
        return {
          status: report.ok ? 0 : 1,
          stdout: `${formatFlavorReport(report).join("\n")}\n`,
          stderr: "",
          error: null,
          summary: report.ok
            ? `${report.checked.length} managed assembly(ies) carry BwcFlavor=${report.expected}`
            : report.problems[0],
        };
      } catch (error) {
        return {
          status: 1,
          stdout: "",
          stderr: "",
          error: null,
          summary: `flavor check threw: ${errorText(error)}`,
        };
      }
    },
  };
}

function e2eStep(name, rid, flavor) {
  return {
    ...nodeStep(name, "scripts/test-e2e.js", ["--rid", rid, "--flavor", flavor]),
    e2eResultPath: path.join(E2E_RESULT_DIR, `result-${rid}-${flavor}.json`),
  };
}

// Normal gate runs skip tests tagged Elevated, so the gate never needs an administrator token.
// They also skip tests tagged ReleaseGate, which only the full gate runs (see releaseGateSteps).
const NORMAL_TEST_FILTER = "TestCategory!=Elevated&TestCategory!=ReleaseGate";

const ORACLE_CAPTURE_PROJECT = "tools/Bwc.Oracle.Capture/Bwc.Oracle.Capture.csproj";
const ORACLE_RESOURCES_PROJECT = "tools/Bwc.Oracle.Resources/Bwc.Oracle.Resources.csproj";

function oracleBuildStep(name, project, platform) {
  return dotnetStep(name, ["build", project, "-c", "Release", `-p:Platform=${platform}`, "--nologo"]);
}

function oracleSelfTestStep(name, args, platform) {
  return dotnetStep(name, [
    "run", "--no-build", "--project", ORACLE_CAPTURE_PROJECT, "-c", "Release", `-p:Platform=${platform}`, "--", ...args,
  ]);
}

function sharedSteps(testPlatform) {
  return [
    // The rules this gate judges its own steps by.
    nodeStep("gate-selftest", SCRIPT, ["--self-test"]),
    nodeStep("sync-version", "scripts/sync-version.js", ["--check"]),
    nodeStep("sync-version-selftest", "scripts/sync-version.js", ["--self-test"]),
    nodeStep("registry-writer", "scripts/check-registry-writer.js", []),
    // Each guard's self-test proves the guard still detects what it exists to catch.
    nodeStep("registry-writer-selftest", "scripts/check-registry-writer.js", ["--self-test"]),
    nodeStep("policy-writer", "scripts/check-policy-writer.js", []),
    nodeStep("policy-writer-selftest", "scripts/check-policy-writer.js", ["--self-test"]),
    nodeStep("scm-writer", "scripts/check-scm-writer.js", []),
    nodeStep("scm-writer-selftest", "scripts/check-scm-writer.js", ["--self-test"]),
    nodeStep("task-writer", "scripts/check-task-writer.js", []),
    nodeStep("task-writer-selftest", "scripts/check-task-writer.js", ["--self-test"]),
    // Walk the working tree, not only git-tracked files, so new files are checked before commit.
    nodeStep("no-em-dash", "scripts/validate-no-em-dash.js", ["--root", ROOT]),
    nodeStep("no-em-dash-selftest", "scripts/validate-no-em-dash.js", ["--self-test"]),
    nodeStep("regedit-strings", "scripts/check-regedit-strings.js", []),
    nodeStep("regedit-strings-selftest", "scripts/check-regedit-strings-selftest.js", []),
    nodeStep("tracked-paths-selftest", "scripts/check-tracked-paths.js", ["--self-test"]),
    nodeStep("tracked-paths", "scripts/check-tracked-paths.js", []),
    nodeStep("oracle-json-selftest", "scripts/check-oracle-json.js", ["--self-test"]),
    nodeStep("oracle-json", "scripts/check-oracle-json.js", []),
    nodeStep("oracle-selftest", "scripts/oracle-selftest.js", []),
    nodeStep("e2e-timing-selftest", "scripts/e2e-timing-report.js", ["--self-test"]),
    nodeStep("changelog-version", "scripts/validate-changelog-version.js", []),
    nodeStep("comment-lint", "scripts/lint-comments.mjs", []),
    nodeStep("comment-lint-selftest", "scripts/lint-comments.mjs", ["--self-test"]),
    nodeStep("icons", "scripts/normalize-icons.js", ["--check"]),
    nodeStep("git-hooks-selftest", "scripts/git-hooks-selftest.js", []),
    nodeStep("elevated-runner-selftest", "scripts/elevated-runner/selftest.js", []),
    // Release tooling self-tests. They run in the quick gate, so a broken release script fails CI.
    nodeStep("release-selftest", "scripts/release-selftest.js", []),
    nodeStep("release-flow-selftest", "scripts/run-release-selftest.js", []),
    nodeStep("release-assets-selftest", "scripts/release-assets-selftest.js", []),
    nodeStep("embed-key-selftest", "scripts/embed-update-key-selftest.js", []),
    nodeStep("signing-selftest", "scripts/artifact-signing-selftest.js", []),
    dotnetStep("build-arm64", [
      "build",
      "BetterWindowsConfig.slnx",
      "-c",
      "Release",
      "-p:Platform=ARM64",
      "--nologo",
    ]),
    dotnetStep("build-x64", [
      "build",
      "BetterWindowsConfig.slnx",
      "-c",
      "Release",
      "-p:Platform=x64",
      "--nologo",
    ]),
    // The capture tool holds the only code that empties and restores the real policy folder.
    oracleBuildStep("build-oracle-capture", ORACLE_CAPTURE_PROJECT, testPlatform),
    oracleBuildStep("build-oracle-resources", ORACLE_RESOURCES_PROJECT, testPlatform),
    oracleSelfTestStep("oracle-registry-selftest", ["selftest"], testPlatform),
    oracleSelfTestStep("oracle-gpedit-selftest", ["gpedit", "selftest"], testPlatform),
    oracleSelfTestStep("oracle-services-selftest", ["services", "selftest"], testPlatform),
    oracleSelfTestStep("oracle-secpol-selftest", ["secpol", "selftest"], testPlatform),
    {
      ...dotnetStep("test-core", [
        "test",
        "tests/Bwc.Core.Tests/Bwc.Core.Tests.csproj",
        "-c",
        "Release",
        `-p:Platform=${testPlatform}`,
        "--nologo",
        "--filter",
        NORMAL_TEST_FILTER,
      ]),
      project: "tests/Bwc.Core.Tests/Bwc.Core.Tests.csproj",
    },
    {
      ...dotnetStep("test-gpo", [
        "test",
        "tests/Bwc.Gpo.Tests/Bwc.Gpo.Tests.csproj",
        "-c",
        "Release",
        `-p:Platform=${testPlatform}`,
        "--nologo",
        "--filter",
        NORMAL_TEST_FILTER,
      ]),
      project: "tests/Bwc.Gpo.Tests/Bwc.Gpo.Tests.csproj",
    },
    {
      ...dotnetStep("test-policy", [
        "test",
        "tests/Bwc.Policy.Tests/Bwc.Policy.Tests.csproj",
        "-c",
        "Release",
        `-p:Platform=${testPlatform}`,
        "--nologo",
        "--filter",
        NORMAL_TEST_FILTER,
      ]),
      project: "tests/Bwc.Policy.Tests/Bwc.Policy.Tests.csproj",
    },
    {
      ...dotnetStep("test-registry-e2e", [
        "test",
        "tests/Bwc.Registry.Tests/Bwc.Registry.Tests.csproj",
        "-c",
        "Release",
        `-p:Platform=${testPlatform}`,
        "-p:BwcFlavor=E2E",
        "--nologo",
        "--filter",
        NORMAL_TEST_FILTER,
      ]),
      project: "tests/Bwc.Registry.Tests/Bwc.Registry.Tests.csproj",
    },
    {
      ...dotnetStep("test-registry-shipping", [
        "test",
        "tests/Bwc.Registry.Shipping.Tests/Bwc.Registry.Shipping.Tests.csproj",
        "-c",
        "Release",
        `-p:Platform=${testPlatform}`,
        "--nologo",
        "--filter",
        NORMAL_TEST_FILTER,
      ]),
      project: "tests/Bwc.Registry.Shipping.Tests/Bwc.Registry.Shipping.Tests.csproj",
    },
    {
      ...dotnetStep("test-update", [
        "test",
        "tests/Bwc.Update.Tests/Bwc.Update.Tests.csproj",
        "-c",
        "Release",
        `-p:Platform=${testPlatform}`,
        "--nologo",
        "--filter",
        NORMAL_TEST_FILTER,
      ]),
      project: "tests/Bwc.Update.Tests/Bwc.Update.Tests.csproj",
    },
    {
      ...dotnetStep("test-update-e2e", [
        "test",
        "tests/Bwc.Update.Tests/Bwc.Update.Tests.csproj",
        "-c",
        "Release",
        `-p:Platform=${testPlatform}`,
        "-p:BwcFlavor=E2E",
        "--nologo",
        "--filter",
        NORMAL_TEST_FILTER,
      ]),
      project: "tests/Bwc.Update.Tests/Bwc.Update.Tests.csproj",
    },
    {
      ...dotnetStep("test-scm", [
        "test",
        "tests/Bwc.Scm.Tests/Bwc.Scm.Tests.csproj",
        "-c",
        "Release",
        `-p:Platform=${testPlatform}`,
        "--nologo",
        "--filter",
        NORMAL_TEST_FILTER,
      ]),
      project: "tests/Bwc.Scm.Tests/Bwc.Scm.Tests.csproj",
    },
    {
      ...dotnetStep("test-scm-e2e", [
        "test",
        "tests/Bwc.Scm.Tests/Bwc.Scm.Tests.csproj",
        "-c",
        "Release",
        `-p:Platform=${testPlatform}`,
        "-p:BwcFlavor=E2E",
        "--nologo",
        "--filter",
        NORMAL_TEST_FILTER,
      ]),
      project: "tests/Bwc.Scm.Tests/Bwc.Scm.Tests.csproj",
    },
    {
      ...dotnetStep("test-taskschd", [
        "test",
        "tests/Bwc.TaskScheduler.Tests/Bwc.TaskScheduler.Tests.csproj",
        "-c",
        "Release",
        `-p:Platform=${testPlatform}`,
        "--nologo",
        "--filter",
        NORMAL_TEST_FILTER,
      ]),
      project: "tests/Bwc.TaskScheduler.Tests/Bwc.TaskScheduler.Tests.csproj",
    },
    {
      ...dotnetStep("test-taskschd-e2e", [
        "test",
        "tests/Bwc.TaskScheduler.Tests/Bwc.TaskScheduler.Tests.csproj",
        "-c",
        "Release",
        `-p:Platform=${testPlatform}`,
        "-p:BwcFlavor=E2E",
        "--nologo",
        "--filter",
        NORMAL_TEST_FILTER,
      ]),
      project: "tests/Bwc.TaskScheduler.Tests/Bwc.TaskScheduler.Tests.csproj",
    },
  ].map((step) => ({ ...step, rid: null }));
}

// Steps that only a full (non-quick) gate runs, after the per-RID steps of every RID (see buildPlan).
// test-policy-release-gate runs the ReleaseGate tests of tests/Bwc.Policy.Tests, which fail while a
// capture case still awaits a recapture.
function releaseGateSteps(testPlatform) {
  return [
    {
      ...dotnetStep("test-policy-release-gate", [
        "test",
        "tests/Bwc.Policy.Tests/Bwc.Policy.Tests.csproj",
        "-c",
        "Release",
        `-p:Platform=${testPlatform}`,
        "--nologo",
        "--filter",
        "TestCategory=ReleaseGate",
      ]),
      project: "tests/Bwc.Policy.Tests/Bwc.Policy.Tests.csproj",
    },
  ].map((step) => ({ ...step, rid: null }));
}

function ridSteps(rid) {
  return [
    nodeStep("publish-ship", "scripts/dotnet-build.js", [
      "--rid",
      rid,
      "--flavor",
      "ship",
    ]),
    flavorStep(rid, "ship"),
    e2eStep("e2e-ship", rid, "ship"),
    nodeStep("publish-e2e", "scripts/dotnet-build.js", [
      "--rid",
      rid,
      "--flavor",
      "e2e",
    ]),
    flavorStep(rid, "e2e"),
    e2eStep("e2e-flavor", rid, "e2e"),
  ].map((step) => ({ ...step, rid }));
}

// Not in the quick gate: the hosted CI computer has an older PowerShell than these checks need.
function localSteps() {
  return [{ ...nodeStep("secpol-checks", "scripts/secpol-checks.js", []), rid: null }];
}

// Shared steps run once. Each RID then gets its own publish, flavor, and E2E steps. The full-gate-only
// release gate steps come last, after every RID (or with --quick --release-gate), and belong to no RID.
function buildPlan(options) {
  const everyRid = options.rid === ALL_RIDS;
  const shared = [...sharedSteps(hostPlatform()), ...(options.quick ? [] : localSteps())];
  // The release gate step runs after the per-RID steps of every RID, so a capture case that awaits a
  // recapture cannot stop the gate before the GUI evidence is collected. It still fails the gate.
  const final = !options.quick || options.releaseGate ? releaseGateSteps(hostPlatform()) : [];
  const rids = (everyRid ? ALL_RID_ORDER : [options.rid]).map(
    (rid) => ({
      rid,
      platform: RID_PLATFORMS.get(rid),
      steps: options.quick ? [] : ridSteps(rid),
    }),
  );
  return {
    steps: [...shared, ...rids.flatMap((entry) => entry.steps), ...final],
    rids: rids.map(({ rid, platform, steps }) => ({
      rid,
      platform,
      stepNames: steps.map((step) => step.name),
    })),
  };
}

function errorText(error) {
  return error instanceof Error ? error.message : String(error);
}

function toRepoPath(absolute) {
  return path.relative(ROOT, absolute).split(path.sep).join("/");
}

function truncate(value, limit = 500) {
  const text = String(value || "");
  return text.length > limit ? `${text.slice(0, limit - 3)}...` : text;
}

function pickSummary(output) {
  const lines = stripAnsi(output)
    .split(/\r?\n/)
    .map((line) => line.trim())
    .filter((line) => line.length > 0);
  if (lines.length === 0) return "";

  const preferred = [
    /^Build succeeded/i,
    /^Build FAILED/i,
    /^Passed!/i,
    /^Failed!/i,
    /^(dotnet-build|flavor-metadata): (PASS|FAIL)\b/i,
    /\berror [A-Z]{2,}\d+/i,
    /\bwarning [A-Z]{2,}\d+/i,
    /\bfailed:\s*\d+/i,
  ];
  for (let index = lines.length - 1; index >= 0; index -= 1) {
    if (preferred.some((pattern) => pattern.test(lines[index]))) {
      return truncate(lines[index]);
    }
  }
  return truncate(lines[lines.length - 1]);
}

export function sshScmReleaseStep(options, name, env = process.env) {
  return Boolean(options.quick && options.releaseGate &&
    (name === "test-scm" || name === "test-scm-e2e") &&
    (env.SSH_CONNECTION?.trim() || env.SSH_CLIENT?.trim()));
}

// Variables a shell may leave set that would point a step at another run's publish folder, RID, flavor or
// data. A step that needs one of them sets it through its own `env`.
const STEP_DROPPED_ENV = new Set([
  "BWC_PUBLISH_DIR",
  "BWC_RID",
  "BWC_FLAVOR",
  "BWC_RUN_ID",
  "BWC_RUN_SCOPE",
  "BWC_DATA_ROOT",
]);
// A step's output held in memory is capped at MAX_BUFFER, and the pipes are cut this long after the step exits.
const STEP_DRAIN_MS = 10 * 1000;

function stepEnvironment(source = process.env, { scmResult, stepEnv = {} } = {}) {
  return {
    ...testEnvironment(source, (name) => STEP_DROPPED_ENV.has(name)),
    BWC_SSH_SCM_RESULT: scmResult ?? "",
    // A lingering build server can hold the child's output pipe open after the command
    // itself finishes, which makes the step look hung. Disable node reuse for the gate.
    MSBUILDDISABLENODEREUSE: "1",
    DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER: "1",
    ...stepEnv,
  };
}

function spawnOptions(step, scmResult) {
  return { cwd: ROOT, env: stepEnvironment(process.env, { scmResult, stepEnv: step.env }) };
}

// The skips a test step may have. An entry with a condition counts only while the condition is true (skip-conditions.js).
// The second list counts only when the test process of an SSH release gate proved that Windows denies the enumeration
// (see runStep).
function expectedSkipsFor(step, sshCoverage = null) {
  const folder = path.join(ROOT, path.dirname(step.project));
  return [
    ...readSkipList(path.join(folder, "expected-skips.txt"), SKIP_CONDITIONS),
    ...(sshCoverage === "denied-5" ? readSkipList(path.join(folder, "expected-skips.ssh-denied.txt"), SKIP_CONDITIONS) : []),
  ];
}

// Ends the process tree of a step's direct child. On Windows taskkill /T reaches the processes the child
// started (test hosts, build nodes). The direct kill is the fallback when taskkill does not succeed.
function killStepTree(child) {
  if (process.platform === "win32" && child.pid) {
    const killed = spawnSync("taskkill", ["/PID", String(child.pid), "/T", "/F"], {
      windowsHide: true,
      timeout: PROBE_TIMEOUT_MS,
      stdio: "ignore",
    });
    if (!killed.error && killed.status === 0) {
      return;
    }
  }
  child.kill();
}

// Runs one step as an asynchronous child, so a timeout can end the whole tree. A timeout is reported as
// ETIMEDOUT, which runStep maps to its summary.
function runChild(executable, args, { cwd, env, timeoutMs }) {
  return new Promise((resolve) => {
    const chunks = { stdout: [], stderr: [] };
    let size = 0;
    let timedOut = false;
    let overflow = false;
    let settled = false;
    let timer = null;
    let drainTimer = null;
    let child;
    try {
      child = spawn(executable, args, {
        cwd,
        env,
        shell: false,
        windowsHide: true,
        stdio: ["ignore", "pipe", "pipe"],
      });
    } catch (error) {
      resolve({ status: null, stdout: "", stderr: "", error });
      return;
    }

    const finish = (status, error) => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      clearTimeout(drainTimer);
      let outcomeError = error ?? null;
      if (timedOut) {
        outcomeError = Object.assign(new Error(`timed out after ${timeoutMs} ms`), { code: "ETIMEDOUT" });
      } else if (overflow) {
        outcomeError = Object.assign(new Error("step output exceeded the buffer limit"), { code: "ENOBUFS" });
      }
      resolve({
        status: timedOut || overflow ? null : status,
        stdout: Buffer.concat(chunks.stdout).toString("utf8"),
        stderr: Buffer.concat(chunks.stderr).toString("utf8"),
        error: outcomeError,
      });
    };
    timer = setTimeout(() => {
      timedOut = true;
      killStepTree(child);
    }, timeoutMs);
    const collect = (name) => (chunk) => {
      size += chunk.length;
      if (size > MAX_BUFFER) {
        overflow = true;
        killStepTree(child);
        return;
      }
      chunks[name].push(chunk);
    };
    child.stdout.on("data", collect("stdout"));
    child.stderr.on("data", collect("stderr"));
    child.on("error", (error) => finish(null, error));
    child.on("close", (code) => finish(code, null));
    // An app or a build server the step started can inherit the pipes, so 'close' may never come.
    child.on("exit", (code) => {
      drainTimer = setTimeout(() => finish(code, null), STEP_DRAIN_MS);
    });
  });
}

function printTail(output) {
  const lines = stripAnsi(output)
    .split(/\r?\n/)
    .filter((line) => line.trim().length > 0);
  for (const line of lines.slice(-40)) {
    console.error(`  ${line}`);
  }
}

function runGit(args, cwd = ROOT) {
  const result = spawnSync("git", args, {
    cwd,
    encoding: "utf8",
    shell: false,
    windowsHide: true,
    maxBuffer: MAX_BUFFER,
    timeout: PROBE_TIMEOUT_MS,
  });
  if (result.error) {
    throw result.error;
  }
  if (result.status !== 0) {
    throw new Error(
      `git ${args.join(" ")} exited with ${result.status}: ${String(result.stderr).trim()}`,
    );
  }
  return result.stdout;
}

// Parses `git status --porcelain -z`. Renames and copies are followed by their origin path.
function parseStatusZ(text) {
  const entries = text.split("\0");
  const paths = [];
  for (let index = 0; index < entries.length; index += 1) {
    const entry = entries[index];
    if (entry.length < 4) continue;
    const code = entry.slice(0, 2);
    const target = entry.slice(3);
    if (/[RC]/.test(code)) {
      const origin = entries[index + 1] ?? "";
      index += 1;
      paths.push(`${target} (from ${origin})`);
    } else {
      paths.push(target);
    }
  }
  return paths;
}

function collectGitState(root = ROOT) {
  try {
    const commit = runGit(["rev-parse", "HEAD"], root).trim();
    const branch = runGit(["rev-parse", "--abbrev-ref", "HEAD"], root).trim();
    const dirtyPaths = parseStatusZ(runGit(["status", "--porcelain", "--untracked-files=normal", "-z"], root));
    return {
      commit,
      branch,
      dirty: dirtyPaths.length > 0,
      dirtyPaths,
      error: null,
    };
  } catch (error) {
    return {
      commit: null,
      branch: null,
      dirty: null,
      dirtyPaths: [],
      error: errorText(error),
    };
  }
}

function probeDotnetVersion() {
  const options = {
    encoding: "utf8",
    shell: false,
    windowsHide: true,
    timeout: PROBE_TIMEOUT_MS,
  };
  let result = spawnSync("dotnet", ["--version"], options);
  if (
    result.error &&
    result.error.code === "ENOENT" &&
    fs.existsSync(DOTNET_FALLBACK)
  ) {
    result = spawnSync(DOTNET_FALLBACK, ["--version"], options);
  }
  if (result.error) {
    return { version: null, error: errorText(result.error) };
  }
  if (result.status !== 0) {
    return { version: null, error: `exited with ${result.status}` };
  }
  return { version: String(result.stdout).trim() || null, error: null };
}

function collectEnvironment(elevation = elevationState()) {
  return {
    node: process.version,
    dotnet: probeDotnetVersion(),
    os: {
      type: os.type(),
      version: os.version(),
      release: os.release(),
    },
    arch: process.arch,
    elevated: elevation.known ? elevation.elevated : null,
    elevationDetail: elevation.detail,
  };
}

function isCount(value) {
  return Number.isInteger(value) && value >= 0;
}

// Reads counts from an E2E result file. Explicit passed/failed/total fields win over
// a checks array, which counts each entry with pass === true as passed.
function readE2eResult(filePath) {
  const result = {
    path: toRepoPath(filePath),
    exists: fs.existsSync(filePath),
    pass: null,
    passed: null,
    failed: null,
    total: null,
    error: null,
  };
  if (!result.exists) {
    return result;
  }
  try {
    const data = JSON.parse(fs.readFileSync(filePath, "utf8"));
    if (typeof data.pass === "boolean") {
      result.pass = data.pass;
    }
    if (isCount(data.total) && isCount(data.passed) && isCount(data.failed)) {
      result.total = data.total;
      result.passed = data.passed;
      result.failed = data.failed;
    } else if (Array.isArray(data.checks)) {
      result.total = data.checks.length;
      result.passed = data.checks.filter((check) => check?.pass === true).length;
      result.failed = result.total - result.passed;
    } else {
      result.error = "no checks array or passed/failed/total counts";
    }
  } catch (error) {
    result.error = `unreadable: ${errorText(error)}`;
  }
  return result;
}

async function executeStep(step, { needDeelevate = false, scmResult } = {}) {
  if (step.run) {
    return step.run();
  }
  if (step.project && !fs.existsSync(path.join(ROOT, step.project))) {
    return {
      status: 1,
      stdout: "",
      stderr: "",
      error: null,
      summary: `test project not found: ${step.project}`,
      launch: null,
    };
  }
  if (step.e2eResultPath) {
    // The gate owns this run, so a result file left by an earlier run must not count.
    fs.rmSync(step.e2eResultPath, { force: true });
  }

  if (step.deelevate && needDeelevate) {
    const fallbacks = step.executable === "dotnet" ? [DOTNET_FALLBACK] : [];
    const resolved = resolveExecutable(step.executable, fallbacks);
    if (!resolved) {
      return {
        status: null,
        stdout: "",
        stderr: "",
        error: Object.assign(new Error(`spawn ${step.executable} ENOENT`), { code: "ENOENT" }),
        summary: null,
        launch: null,
      };
    }

    const restricted = runRestrictedSync(resolved, step.args, {
      cwd: ROOT,
      env: spawnOptions(step, scmResult).env,
      timeoutMs: STEP_TIMEOUT_MS,
    });
    if (!restricted.ok) {
      if (restricted.reason === "timeout") {
        return {
          status: null,
          stdout: restricted.stdout,
          stderr: restricted.stderr,
          error: Object.assign(new Error(restricted.detail), { code: "ETIMEDOUT" }),
          summary: null,
          launch: restricted.launch,
        };
      }
      return {
        status: 1,
        stdout: restricted.stdout,
        stderr: restricted.stderr,
        error: null,
        summary: `deelevate-failed: ${restricted.detail}`,
        launch: restricted.launch,
      };
    }

    return {
      status: restricted.status,
      stdout: restricted.stdout,
      stderr: restricted.stderr,
      error: null,
      summary: null,
      launch: restricted.launch,
    };
  }

  const runOptions = { ...spawnOptions(step, scmResult), timeoutMs: STEP_TIMEOUT_MS };
  let result = await runChild(step.executable, step.args, runOptions);
  if (
    result.error &&
    result.error.code === "ENOENT" &&
    step.executable === "dotnet" &&
    fs.existsSync(DOTNET_FALLBACK)
  ) {
    result = await runChild(DOTNET_FALLBACK, step.args, runOptions);
  }
  return {
    status: typeof result.status === "number" ? result.status : null,
    stdout: result.stdout,
    stderr: result.stderr,
    error: result.error ?? null,
    summary: null,
    launch: null,
  };
}

function withTrailingNewline(text) {
  return text.length === 0 || text.endsWith("\n") ? text : `${text}\n`;
}

async function runStep(step, number, context = {}) {
  const startedMs = Date.now();
  const startedUtc = new Date(startedMs).toISOString();
  const logPath = path.join(
    LOG_DIR,
    `${String(number).padStart(2, "0")}-${step.name}.log`,
  );

  let outcome;
  let sshCoverage = null;
  try {
    const scmResult = context.sshScm ? path.join(LOG_DIR, `scm-${randomUUID()}.txt`) : undefined;
    outcome = await executeStep(step, { ...context, scmResult });
    if (scmResult) {
      sshCoverage = fs.existsSync(scmResult) ? fs.readFileSync(scmResult, "utf8") : "";
      fs.rmSync(scmResult, { force: true });
      if (outcome.status === 0) {
        if (sshCoverage === "granted") {
          outcome.summary = "SSH SCM enumeration granted. Live snapshot tests ran.";
        } else if (sshCoverage === "denied-5") {
          outcome.summary = "SSH SCM enumeration denied by Windows and Bwc (OpenSCManager error 5). Three live snapshot tests skipped.";
        } else {
          outcome.status = 1;
          outcome.summary = "Missing or invalid SCM access result from the SSH test process.";
        }
      }
    }
  } catch (error) {
    outcome = {
      status: null,
      stdout: "",
      stderr: "",
      error: null,
      summary: `step could not run: ${errorText(error)}`,
      launch: null,
    };
  }
  const durationMs = Date.now() - startedMs;
  let pass = !outcome.error && outcome.status === 0;

  const output = [stripAnsi(outcome.stdout), stripAnsi(outcome.stderr)]
    .filter((part) => part.length > 0)
    .join("\n");
  const isTestStep = step.executable === "dotnet" && step.args[0] === "test";
  const skipped = isTestStep ? parseDotnetSkipped(output) : null;
  // A step that ran with the restricted token may do less than this process, so the attempt uses that token too.
  const conditions = skipConditions(
    outcome.launch ? { probe: () => probeRestricted(spawnOptions(step).env) } : {},
  );
  let testRun = null;
  if (isTestStep && pass) {
    try {
      testRun = judgeTestOutput(output, expectedSkipsFor(step, sshCoverage), conditions);
    } catch (error) {
      testRun = { problems: [errorText(error)], skippedNames: null, notSkipped: null };
    }
  }

  let summary = outcome.summary;
  if (testRun !== null && testRun.problems.length > 0) {
    pass = false;
    summary = `${testRun.problems.join("; ")} (list: ${path.posix.dirname(step.project)}/expected-skips.txt)`;
  }
  if (!summary && outcome.error) {
    summary =
      outcome.error.code === "ETIMEDOUT"
        ? `timed out after ${STEP_TIMEOUT_MS} ms`
        : `could not start ${step.executable}: ${outcome.error.message}`;
  }
  if (!summary) {
    summary = pickSummary(output) || (pass ? "ok" : "no output");
  }

  const launchLine = outcome.launch
    ? [
        `# launch: ${outcome.launch.mode} (elevated=${outcome.launch.elevated}, ` +
          `integrity=${outcome.launch.integrity}, desktop=${outcome.launch.desktop})`,
      ]
    : [];
  const logText = [
    `# gate step ${number}: ${step.name}`,
    `# rid: ${step.rid ?? "(shared)"}`,
    `# command: ${step.display}`,
    ...launchLine,
    `# started: ${startedUtc}`,
    "# ----- stdout -----",
    withTrailingNewline(outcome.stdout),
    "# ----- stderr -----",
    withTrailingNewline(outcome.stderr),
    "# ----- result -----",
    `exitCode: ${outcome.status ?? "null"}`,
    `error: ${outcome.error ? `${outcome.error.code ?? "error"}: ${outcome.error.message}` : "none"}`,
    `durationMs: ${durationMs}`,
    `pass: ${pass}`,
    ...(testRun?.problems ?? []).map((problem) => `problem: ${problem}`),
    "",
  ].join("\n");

  let logError = null;
  try {
    fs.mkdirSync(LOG_DIR, { recursive: true });
    fs.writeFileSync(logPath, logText, "utf8");
  } catch (error) {
    logError = errorText(error);
  }

  return {
    name: step.name,
    rid: step.rid ?? null,
    command: step.display,
    pass: pass && logError === null,
    exitCode: outcome.status ?? null,
    durationMs,
    summary: logError === null ? summary : `could not write log: ${logError}`,
    log: toRepoPath(logPath),
    e2eResult: step.e2eResultPath ? readE2eResult(step.e2eResultPath) : null,
    skipped,
    skippedTests: testRun?.skippedNames ?? null,
    expectedNotSkipped: testRun?.notSkipped ?? null,
    skipConditions: Object.keys(conditions.found).length > 0 ? conditions.found : null,
    output,
  };
}

// A RID is "not-run" when fail-fast stopped before its steps finished, and "skipped" in quick mode.
function summarizeRids(plan, results, quick) {
  return plan.rids.map(({ rid, platform, stepNames }) => {
    const executed = results.filter((result) => result.rid === rid);
    let status = "pass";
    if (quick) {
      status = "skipped";
    } else if (executed.some((result) => !result.pass)) {
      status = "fail";
    } else if (executed.length < stepNames.length) {
      status = "not-run";
    }
    return { rid, platform, status, steps: stepNames };
  });
}

/** Only a full run that passed is GUI E2E proof. A quick run skips GUI E2E, so it never writes the proof. */
export function writesE2eProof(artifact) {
  return !artifact.quick && artifact.pass === true;
}

function writeArtifact(artifact) {
  fs.mkdirSync(GATE_DIR, { recursive: true });
  const text = `${JSON.stringify(artifact, null, 2)}\n`;
  fs.writeFileSync(ARTIFACT, text, "utf8");
  if (writesE2eProof(artifact)) {
    fs.writeFileSync(E2E_PROOF_ARTIFACT, text, "utf8");
  }
}

// Exercises the environment rule and the skipped-count parser without starting a step.
function runSelfTest() {
  const failures = [];
  let cases = 0;
  const check = (name, condition, detail) => {
    cases += 1;
    if (!condition) failures.push(`${name}: ${detail}`);
  };
  const source = {
    PATH: "C:\\bin",
    BWC_PUBLISH_DIR: "publish/win-x64-e2e",
    bwc_rid: "win-x64",
    BWC_FLAVOR: "e2e",
    BWC_RUN_ID: "20261214T000000Z-abcd",
    BWC_RUN_SCOPE: "full",
    BWC_DATA_ROOT: "C:\\data",
    BWC_E2E_KEEP_DATA: "1",
    TESTINGPLATFORM_EXITCODE_IGNORE: "2;8",
    testingplatform_ui_language: "de-DE",
    DOTNET_CLI_UI_LANGUAGE: "de-DE",
  };
  const env = stepEnvironment(source, { scmResult: "scm.txt" });
  const leaked = Object.keys(env).filter(
    (key) => STEP_DROPPED_ENV.has(key.toUpperCase()) || key.toUpperCase().startsWith("TESTINGPLATFORM_"),
  );
  check(
    "a step environment drops the publish, RID, flavor, run, data and test platform variables in any letter case",
    leaked.length === 0,
    `kept ${leaked.join(", ")}`,
  );
  check(
    "a step environment keeps the other variables and the gate's own",
    env.PATH === "C:\\bin" && env.BWC_E2E_KEEP_DATA === "1" && env.BWC_SSH_SCM_RESULT === "scm.txt" && env.MSBUILDDISABLENODEREUSE === "1",
    JSON.stringify(env),
  );
  check(
    "a step runs the .NET CLI in English, whatever the shell asks for",
    env.DOTNET_CLI_UI_LANGUAGE === "en",
    String(env.DOTNET_CLI_UI_LANGUAGE),
  );
  const onPurpose = stepEnvironment(source, { stepEnv: { BWC_PUBLISH_DIR: "publish/win-x64" } });
  check(
    "a step that sets one of the variables on purpose keeps its own value",
    onPurpose.BWC_PUBLISH_DIR === "publish/win-x64" && onPurpose.BWC_RID === undefined,
    JSON.stringify(onPurpose),
  );
  const names = buildPlan({ rid: "win-x64", quick: true, releaseGate: false }).steps.map((step) => step.name);
  check(
    "the quick gate runs the regedit-strings and oracle self-tests",
    names.includes("regedit-strings-selftest") && names.includes("oracle-selftest"),
    "a step is missing from the plan",
  );
  check("the quick gate runs its own self-test first", names[0] === "gate-selftest", `the first step is ${names[0]}`);
  check(
    "only a passing full run writes the E2E proof; a quick run and a failed run never do",
    writesE2eProof({ quick: false, pass: true }) &&
      !writesE2eProof({ quick: true, pass: true }) &&
      !writesE2eProof({ quick: true, releaseGate: true, pass: true }) &&
      !writesE2eProof({ quick: false, pass: false }),
    "the E2E proof decision is wrong",
  );
  check(
    "a dotnet test summary gives its skipped count",
    parseDotnetSkipped("  total: 3\n  skipped: 2\n") === 2 &&
      parseDotnetSkipped("Passed!  - Failed: 0, Passed: 3, Skipped: 1, Total: 4") === 1 &&
      parseDotnetSkipped("Build succeeded.") === null,
    "parser disagrees with the summary formats",
  );
  runTestOutputCases(check);
  runSkipConditionCases(check);
  runUntrackedFilesCase(check);
  return { failures, cases };
}

/** The output of `dotnet test` with the Microsoft.Testing.Platform runner, reduced to the lines the gate reads. */
function sampleTestOutput({ verdict = "Passed!", skippedLines = [], failed = 0, succeeded, skipped, words = {} }) {
  const label = { total: "total", failed: "failed", succeeded: "succeeded", skipped: "skipped", ...words };
  const dll = "C:\\repo\\tests\\Bwc.Sample.Tests\\bin\\Bwc.Sample.Tests.dll (net10.0|x64)";
  return [
    `Running tests from ${dll}`,
    ...skippedLines.flatMap((name) => [`${label.skipped} ${name}`, "  open: a reason", `  from ${dll}`]),
    `${dll} passed (1s 200ms)`,
    "",
    `Test run summary: ${verdict}`,
    `  ${label.total}: ${failed + succeeded + skipped}`,
    `  ${label.failed}: ${failed}`,
    `  ${label.succeeded}: ${succeeded}`,
    `  ${label.skipped}: ${skipped}`,
    "  duration: 1s 589ms",
    "",
  ].join("\n");
}

function runTestOutputCases(check) {
  const listed = [{ name: "Bwc.Sample.Tests.RemoteTests.NeedsTheService" }, { name: "OpenTests.Undecided" }];
  const problemsOf = (sample, skips = listed) => judgeTestOutput(sampleTestOutput(sample), skips).problems;
  const text = (value) => JSON.stringify(value);

  const plain = problemsOf({ succeeded: 3, skipped: 0 }, []);
  check("a run with only passed tests is a pass", plain.length === 0, text(plain));

  const known = judgeTestOutput(
    sampleTestOutput({ succeeded: 3, skipped: 3, skippedLines: ["NeedsTheService", 'Undecided (1,"a b") (12ms)', 'Undecided (2,"c")'] }),
    listed,
  );
  check(
    "listed skips pass, also when a data row or a duration follows the name",
    known.problems.length === 0 && known.skipped === 3 && known.notSkipped.length === 0,
    text(known),
  );

  const unknown = problemsOf({ succeeded: 3, skipped: 1, skippedLines: ["SomethingNew"] });
  check(
    "a skipped test that no list names fails a step that exited 0, and the problem names it",
    unknown.length === 1 && unknown[0].includes("SomethingNew"),
    text(unknown),
  );

  const allSkipped = problemsOf({ verdict: "Zero tests ran", succeeded: 0, skipped: 1, skippedLines: ["NeedsTheService"] });
  check("a run in which every test is skipped fails, also when each skip is listed", allSkipped.length === 1, text(allSkipped));

  const hiddenFailure = problemsOf({ verdict: "Failed!", failed: 2, succeeded: 3, skipped: 0 });
  check(
    "a summary with failed tests fails a step that exited 0",
    hiddenFailure.length === 1 && hiddenFailure[0].includes("2"),
    text(hiddenFailure),
  );

  const unnamed = problemsOf({ succeeded: 3, skipped: 2, skippedLines: ["NeedsTheService"] });
  check("a skip that is counted but not named fails", unnamed.length === 1, text(unnamed));

  const german = problemsOf({
    verdict: "Bestanden!",
    succeeded: 3,
    skipped: 1,
    skippedLines: ["SomethingNew"],
    words: { total: "gesamt", failed: "fehlgeschlagen", succeeded: "erfolgreich", skipped: "\u00fcbersprungen" },
  });
  check("a summary in another language is not a pass with an unknown skip count", german.length === 1, text(german));
  const noSummary = judgeTestOutput("Build succeeded.\n", []).problems;
  check("output without a test run summary is not a pass", noSummary.length === 1, text(noSummary));

  const quoted = judgeTestOutput(
    `skipped NeedsTheService\n  Expected output:\n  failed: 9\n  skipped: 0\n${sampleTestOutput({ succeeded: 3, skipped: 1 })}`,
    listed,
  );
  check(
    "only the last summary block counts, not the same words in the message of a test",
    quoted.problems.length === 0 && quoted.skipped === 1,
    text(quoted),
  );

  const stale = judgeTestOutput(sampleTestOutput({ succeeded: 3, skipped: 0 }), listed);
  check(
    "a listed test that ran is a note, not a problem",
    stale.problems.length === 0 && stale.notSkipped.length === 2,
    text(stale),
  );

  const testSteps = buildPlan({ rid: "win-x64", quick: true, releaseGate: true }).steps.filter((step) => step.args?.[0] === "test");
  const withoutProject = testSteps.filter((step) => !step.project);
  check(
    "every dotnet test step names its project, so its skip list is found",
    testSteps.length > 0 && withoutProject.length === 0,
    withoutProject.map((step) => step.name).join(", "),
  );
  const scm = { project: "tests/Bwc.Scm.Tests/Bwc.Scm.Tests.csproj" };
  const ordinary = expectedSkipsFor(scm);
  const denied = expectedSkipsFor(scm, "denied-5");
  check(
    "the SSH enumeration skips are allowed only when the test process proved the denial",
    denied.length === ordinary.length + 3 && expectedSkipsFor(scm, "granted").length === ordinary.length,
    text({ ordinary, denied }),
  );
}

/** Skips that depend on the computer: SK-1 to SK-19 in docs/failure-modes/quality-gate.md. */
function runSkipConditionCases(check) {
  const text = (value) => JSON.stringify(value);
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "bwc-gate-selftest-"));
  try {
    const list = path.join(root, "expected-skips.txt");
    const read = (lines, conditions = SKIP_CONDITIONS) => {
      fs.writeFileSync(list, lines.join("\r\n"), "utf8");
      try {
        return readSkipList(list, conditions);
      } catch (error) {
        return error.message;
      }
    };
    const entries = read(["# a comment", "LinkTests.Refused when no-symbolic-links # why", "OpenTests.Undecided"]);
    check(
      "a list entry can name a condition",
      text(entries) === text([{ name: "LinkTests.Refused", condition: "no-symbolic-links" }, { name: "OpenTests.Undecided", condition: null }]),
      text(entries),
    );
    const refused = [
      read(["OpenTests.Undecided", "LinkTests.Refused when no-symbolic-link"]),
      read(["OpenTests.Undecided", "LinkTests.Refused when"]),
      read(["OpenTests.Undecided", "LinkTests.Refused no-symbolic-links"]),
      read(["OpenTests.Undecided", "LinkTests.Refused when no-symbolic-links"], []),
    ];
    check(
      "a list with an unknown condition, with no condition after when, or for a runner that knows none is refused with its line",
      refused.every((message) => typeof message === "string" && message.includes("expected-skips.txt:2")),
      text(refused),
    );

    const run = (skippedLines, conditions) =>
      judgeTestOutput(sampleTestOutput({ succeeded: 3, skipped: skippedLines.length, skippedLines }), entries, conditions);
    const denied = Object.assign(new Error("not permitted"), { code: "EPERM" });
    const tempFolder = (changes) => skipConditions({ probe: () => probeTempFolder(root, { ...fs, ...changes }), policyFolder: root });
    const noLinks = tempFolder({ symlinkSync: () => { throw denied; } });
    const accepted = run(["Refused", "Undecided"], noLinks);
    check(
      "a skip passes when its condition is true on this computer",
      accepted.problems.length === 0 && noLinks.found["no-symbolic-links"]?.holds === true,
      text({ accepted, found: noLinks.found }),
    );
    const links = tempFolder({ symlinkSync: () => {} });
    const otherCause = run(["Refused"], links);
    check(
      "the same skip fails when its condition is false, and the problem names the condition",
      otherCause.problems.length === 1 && otherCause.problems[0].includes("Refused") && otherCause.problems[0].includes("no-symbolic-links"),
      text(otherCause),
    );
    const ran = tempFolder({});
    const quiet = run(["Undecided"], ran);
    check(
      "a test with a condition that ran is no note, and nothing is tried for it",
      quiet.problems.length === 0 && quiet.notSkipped.length === 0 && Object.keys(ran.found).length === 0,
      text({ quiet, found: ran.found }),
    );

    const fails = (code) => () => { throw Object.assign(new Error(`failed ${code}`), { code }); };
    const uncertain = [
      tempFolder({ symlinkSync: fails("EIO") }),
      tempFolder({ writeFileSync: fails("EPERM") }),
      tempFolder({ mkdtempSync: fails("EPERM") }),
      skipConditions({ probe: fails("deelevate-failed"), policyFolder: root }),
    ].map((conditions) => conditions.of("no-symbolic-links"));
    check(
      "an attempt that fails for another reason makes no condition true, and says why",
      uncertain.every((result) => result.holds === false && result.detail.includes("failed")),
      text(uncertain),
    );
    const brokenProbe = skipConditions({ probe: fails("EPERM"), policyFolder: root }).of("no-short-names");
    check("no short name is claimed when the folder could not be made", brokenProbe.holds === false, text(brokenProbe));

    const junction = (windowsError, changes = {}) =>
      skipConditions({ probe: () => probeTempFolder(root, { ...fs, ...changes }, windowsError), policyFolder: root }).of("no-junction-traversal");
    const unknown = fails("UNKNOWN");
    const refuseLink = { readdirSync: (folder) => (path.basename(folder) === "junction" ? unknown() : fs.readdirSync(folder)) };
    const untrusted = junction(() => 448, refuseLink);
    check("a junction that Windows refuses with 448 makes its condition true", untrusted.holds === true && untrusted.detail.includes("448"), text(untrusted));
    let asked = 0;
    // This computer may refuse the junction itself, so the case does not depend on it.
    const followLink = { readdirSync: (folder) => (path.basename(folder) === "junction" ? [] : fs.readdirSync(folder)) };
    const followed = junction(() => { asked += 1; return 448; }, followLink);
    check("a junction that can be followed makes no condition true, and Windows is not asked again", followed.holds === false && asked === 0, text({ followed, asked }));
    const otherErrors = [
      junction(() => 5, refuseLink),
      junction(() => null, refuseLink),
      junction(fails("ENOENT"), refuseLink),
      junction(() => 448, { readdirSync: unknown }),
      junction(() => 448, { symlinkSync: fails("EPERM") }),
    ];
    check(
      "another error, an unreadable number, an unreadable target or a junction that cannot be made is not the policy",
      otherErrors.every((result) => result.holds === false && result.detail.length > 0),
      text(otherErrors),
    );
    const left = fs.readdirSync(root).filter((name) => name.startsWith("bwc-skip-probe-"));
    check("no attempt leaves a folder behind", left.length === 0, text(left));
    const shortNames = [true, false].map((exists) => tempFolder({ existsSync: () => exists }).of("no-short-names").holds);
    check("no-short-names follows the 8.3 name of a new folder", text(shortNames) === text([false, true]), text(shortNames));

    const eventLog = (result) => skipConditions({ probe: () => ({ eventLogError: probeEventLog(() => result) }), policyFolder: root }).of("no-event-log-access");
    const refusedLog = eventLog({ status: 5 });
    check("an event log that Windows refuses with 5 makes its condition true", refusedLog.holds === true && refusedLog.detail.includes("error 5"), text(refusedLog));
    const otherLogs = [{ status: 0 }, { status: 1722 }, { status: null }, { status: 5, error: denied }].map(eventLog);
    check(
      "an event log that can be read, a stopped service or a query without an answer makes no condition true",
      otherLogs.every((result) => result.holds === false && result.detail.length > 0),
      text(otherLogs),
    );

    const policy = path.join(root, "policy");
    const states = {};
    const policyState = (label) => {
      const conditions = skipConditions({ policyFolder: policy });
      states[label] = ["no-policy-folder", "no-policy-files", "no-registry-pol"].filter((name) => conditions.of(name).holds).join(" ");
    };
    policyState("absent");
    fs.mkdirSync(path.join(policy, "Machine"), { recursive: true });
    fs.mkdirSync(path.join(policy, "User"));
    policyState("empty");
    fs.writeFileSync(path.join(policy, ...POLICY_FILES[2]), "");
    policyState("comment");
    fs.mkdirSync(path.join(policy, ...REGISTRY_POL[0]));
    policyState("folder with the name of the file");
    check(
      "the policy conditions follow the files that exist, readable or not",
      text(states) === text({
        absent: "no-policy-folder no-policy-files no-registry-pol",
        empty: "no-policy-files no-registry-pol",
        comment: "no-registry-pol",
        "folder with the name of the file": "",
      }),
      text(states),
    );
    const lockedAway = skipConditions({ policyFolder: policy, api: { lstatSync: fails("EPERM") } }).of("no-policy-folder");
    check("a policy folder that cannot be looked at is not a missing one", lockedAway.holds === false, text(lockedAway));
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }

  if (process.platform === "win32") {
    const here = probeComputer();
    let restricted;
    try {
      restricted = probeRestricted(process.env);
    } catch (error) {
      restricted = errorText(error);
    }
    check(
      "the attempt runs with the restricted token of a test step too",
      typeof restricted.linkError !== "undefined" && restricted.shortNames === here.shortNames && Number.isInteger(restricted.eventLogError),
      text({ here, restricted }),
    );

    // The real policy: a PowerShell process turns it on for itself, and the attempt below it inherits it.
    const guarded = probeWithRedirectionTrust();
    if (guarded === null) {
      console.log("note: this Windows has no redirection trust policy, so its case did not run");
    } else {
      check(
        "a process that inherits the redirection trust policy finds error 448",
        guarded.junctionError?.windowsError === 448,
        text(guarded),
      );
    }
  }

  const testsRoot = path.join(ROOT, "tests");
  const missing = [];
  let entryCount = 0;
  for (const project of fs.readdirSync(testsRoot)) {
    const folder = path.join(testsRoot, project);
    const lists = fs.statSync(folder).isDirectory() ? fs.readdirSync(folder).filter((name) => /^expected-skips\..*txt$/.test(name)) : [];
    if (lists.length === 0) continue;
    const sources = fs.readdirSync(folder, { recursive: true })
      .filter((name) => name.endsWith(".cs") && !/^(?:bin|obj)[\\/]/.test(name))
      .map((name) => fs.readFileSync(path.join(folder, name), "utf8"));
    for (const name of lists) {
      let listEntries = [];
      try {
        listEntries = readSkipList(path.join(folder, name), SKIP_CONDITIONS);
      } catch (error) {
        missing.push(errorText(error));
      }
      for (const entry of listEntries) {
        entryCount += 1;
        const [className, method] = entry.name.split(".").slice(-2);
        const inClass = new RegExp(`\\bclass ${className}\\b[\\s\\S]*\\s${method}\\(`);
        if (!sources.some((source) => inClass.test(source))) missing.push(`${project}/${name}: ${entry.name}`);
      }
    }
  }
  check("every entry of every skip list names a test that exists", entryCount > 0 && missing.length === 0, missing.join(", "));
}

/**
 * The attempt of skip-conditions.js below a process with the redirection trust policy, or null when Windows has none. The
 * attempt uses the restricted token: Windows trusts a junction that an elevated process made, whatever the policy says.
 */
function probeWithRedirectionTrust() {
  const script = [
    "$native = Add-Type -PassThru -Name Native -Namespace BwcGate -MemberDefinition '[DllImport(\"kernel32.dll\")] public static extern bool SetProcessMitigationPolicy(int policy, ref uint value, IntPtr length);'",
    "$enforce = [uint32]1",
    "if (-not $native::SetProcessMitigationPolicy(16, [ref]$enforce, [IntPtr]4)) { exit 77 }",
    "& $env:BWC_GATE_NODE $env:BWC_GATE_PROBE --restricted",
    "exit $LASTEXITCODE",
  ].join("\n");
  const run = spawnSync(
    windowsPowerShell(),
    ["-NoProfile", "-NonInteractive", "-EncodedCommand", Buffer.from(script, "utf16le").toString("base64")],
    {
      encoding: "utf8",
      windowsHide: true,
      timeout: 2 * PROBE_TIMEOUT_MS,
      env: { ...process.env, BWC_GATE_NODE: process.execPath, BWC_GATE_PROBE: path.join(ROOT, "scripts", "lib", "skip-conditions.js") },
    },
  );
  if (run.status === 77) return null;
  try {
    return JSON.parse(run.stdout);
  } catch {
    return { status: run.status, stdout: run.stdout, stderr: run.stderr, error: run.error?.message ?? null };
  }
}

/** The git setting that hides untracked files must not make a tree with a new source file look clean. */
function runUntrackedFilesCase(check) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "bwc-gate-selftest-"));
  try {
    const git = (args) => runGit(args, root);
    git(["init", "--quiet"]);
    git(["config", "status.showUntrackedFiles", "no"]);
    git(["-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "--quiet", "--allow-empty", "--no-verify", "-m", "t"]);
    fs.mkdirSync(path.join(root, "src"));
    fs.writeFileSync(path.join(root, "src", "New.cs"), "class New {}\n", "utf8");
    const state = collectGitState(root);
    check(
      "an untracked source file is a dirty tree, whatever status.showUntrackedFiles says",
      state.error === null && state.dirty === true && state.dirtyPaths.length === 1,
      JSON.stringify(state),
    );
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
}

async function main(argv = process.argv.slice(2)) {
  let options;
  try {
    options = parseArgs(argv);
  } catch (error) {
    console.error(`test-all: ${errorText(error)}`);
    console.error(`Try: node ${SCRIPT} --help`);
    return 2;
  }

  if (options.help) {
    printHelp();
    return 0;
  }

  if (options.selfTest) {
    const { failures, cases } = runSelfTest();
    for (const failure of failures) {
      console.error(`FAIL ${failure}`);
    }
    if (failures.length === 0) {
      console.log(`test-all: self-test passed (${cases} cases)`);
      return 0;
    }
    console.error(`test-all: self-test failed (${failures.length} case(s))`);
    return 1;
  }

  const plan = buildPlan(options);
  const testPlatform = hostPlatform();
  if (
    !options.quick &&
    testPlatform === "x64" &&
    plan.rids.some((entry) => entry.rid === "win-arm64")
  ) {
    console.error(
      "test-all: win-arm64 GUI E2E cannot run on an x64 host. Run --rid win-x64 on x64, or --quick (with optional --release-gate) for builds and non-GUI tests.",
    );
    return 2;
  }

  const startedMs = Date.now();
  const startedUtc = new Date(startedMs).toISOString();

  try {
    // Remove the previous outputs first, so a run that stops early cannot leave a passing artifact behind.
    fs.rmSync(ARTIFACT, { force: true });
    // A full run replaces the proof, so a stale one cannot outlive it. A quick run leaves the proof alone.
    if (!options.quick) fs.rmSync(E2E_PROOF_ARTIFACT, { force: true });
    fs.rmSync(LOG_DIR, { recursive: true, force: true });
    fs.mkdirSync(LOG_DIR, { recursive: true });
  } catch (error) {
    console.error(
      `test-all: could not reset ${toRepoPath(GATE_DIR)}: ${errorText(error)}`,
    );
    return 1;
  }

  const elevation = elevationState();
  const needDeelevate =
    process.platform === "win32" && (!elevation.known || elevation.elevated);
  const gitStart = collectGitState();
  const environment = collectEnvironment(elevation);
  const results = [];
  let pass = true;

  console.log(
    `test-all: rid=${options.rid} test-platform=${testPlatform} mode=${
      options.quick ? (options.releaseGate ? "quick+release-gate" : "quick") : "full"
    }`,
  );
  if (needDeelevate) {
    console.log(
      `test-all: elevated shell detected (${elevation.detail}); dotnet steps will run via scripts/run-restricted.ps1 (medium integrity).`,
    );
  }

  for (let index = 0; index < plan.steps.length; index += 1) {
    const sshScm = sshScmReleaseStep(options, plan.steps[index].name);
    const result = await runStep(plan.steps[index], index + 1, { needDeelevate, sshScm });
    if (sshScm && result.pass) console.log(`  ${result.summary}`);
    results.push(result);
    const label = result.rid ? `${result.name} (${result.rid})` : result.name;
    const status = result.pass ? "PASS" : "FAIL";
    console.log(
      `[${index + 1}/${plan.steps.length}] ${label}: ${status} (${result.durationMs} ms)`,
    );

    if (!result.pass) {
      console.error(`  summary: ${result.summary}`);
      console.error(`  log: ${result.log}`);
      printTail(result.output);
      pass = false;
      break;
    }
  }

  const gitEnd = collectGitState();
  const sourceStart = {
    commit: gitStart.commit,
    clean: gitStart.dirty === null ? null : gitStart.dirty === false,
  };
  const sourceEnd = {
    commit: gitEnd.commit,
    clean: gitEnd.dirty === null ? null : gitEnd.dirty === false,
  };
  const git = {
    ...gitStart,
    start: sourceStart,
    end: sourceEnd,
    sourceStable: sameCleanSourceState(sourceStart, sourceEnd),
    endDetails: {
      branch: gitEnd.branch,
      dirty: gitEnd.dirty,
      dirtyPaths: gitEnd.dirtyPaths,
      error: gitEnd.error,
    },
  };

  const durationMs = Date.now() - startedMs;
  const artifact = {
    schema: ARTIFACT_SCHEMA,
    startedUtc,
    durationMs,
    rid: options.rid,
    testPlatform,
    quick: options.quick,
    releaseGate: !options.quick || options.releaseGate,
    pass,
    git,
    environment,
    rids: summarizeRids(plan, results, options.quick),
    steps: results.map((result) => ({
      name: result.name,
      rid: result.rid,
      command: result.command,
      pass: result.pass,
      exitCode: result.exitCode,
      durationMs: result.durationMs,
      summary: result.summary,
      log: result.log,
      e2eResult: result.e2eResult,
      skipped: result.skipped,
      skippedTests: result.skippedTests,
      expectedNotSkipped: result.expectedNotSkipped,
      skipConditions: result.skipConditions,
    })),
  };

  try {
    writeArtifact(artifact);
  } catch (error) {
    console.error(
      `test-all: could not write ${toRepoPath(ARTIFACT)}: ${errorText(error)}`,
    );
    return 1;
  }

  for (const result of results.filter((entry) => entry.skipped !== null)) {
    const label = result.rid ? `${result.name} (${result.rid})` : result.name;
    const names = result.skippedTests?.length > 0 ? `: ${result.skippedTests.join(", ")}` : "";
    console.log(`skipped: ${label} ${result.skipped} skipped test(s)${names}`);
    for (const entry of result.expectedNotSkipped ?? []) {
      console.log(`note: ${label} ran a test that is listed as an expected skip: ${entry}`);
    }
    for (const [name, answer] of Object.entries(result.skipConditions ?? {})) {
      console.log(`note: ${label} condition ${name} is ${answer.holds ? "true" : "not true"} here: ${answer.detail}`);
    }
  }
  console.log(
    `test-all: ${pass ? "PASS" : "FAIL"} (${results.length}/${plan.steps.length} steps, ${durationMs} ms)`,
  );
  console.log("artifact: artifacts/gate/result.json");
  if (writesE2eProof(artifact)) console.log("proof: artifacts/gate/e2e-proof.json");
  console.log("logs: artifacts/gate/logs/");
  return pass ? 0 : 1;
}

export { buildPlan, executeStep, parseArgs };

if (isDirectExecutionOf(import.meta.url)) {
  process.exitCode = await main();
}
