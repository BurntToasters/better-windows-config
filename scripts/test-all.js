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
import { resolveExecutable, runRestrictedSync } from "./lib/run-restricted.js";
import { sameCleanSourceState } from "./lib/release-policy.js";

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
const ANSI_PATTERN = /\x1B\[[0-?]*[ -/]*[@-~]/g;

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

function printHelp() {
  console.log(`Usage:
  node ${SCRIPT} [--rid win-x64|win-arm64|all] [--quick [--release-gate]] [--self-test] [--help]

Runs the quality gate steps in order and writes artifacts/gate/result.json
(schema 2). A full run (without --quick) that passes also writes artifacts/gate/e2e-proof.json,
the GUI E2E proof a stable release needs. Each step's full stdout and stderr goes to
artifacts/gate/logs/<NN>-<step-name>.log; logs from earlier runs are removed first.
The default RID comes from process.arch, never PROCESSOR_ARCHITECTURE.

Steps: sync-version, sync-version-selftest, registry-writer, registry-writer-selftest, policy-writer,
policy-writer-selftest, scm-writer, scm-writer-selftest, no-em-dash, no-em-dash-selftest, regedit-strings,
regedit-strings-selftest, tracked-paths-selftest,
tracked-paths, oracle-json-selftest, oracle-json, oracle-selftest, e2e-timing-selftest, changelog-version, comment-lint, release-selftest,
release-flow-selftest,
release-assets-selftest, embed-key-selftest, signing-selftest, build-arm64, build-x64,
test-core, test-gpo, test-policy, test-registry-e2e, test-registry-shipping, test-update,
test-update-e2e, test-scm, test-scm-e2e.
policy-writer is the static guard for the local group policy writer
(scripts/check-policy-writer.js). The -selftest steps run the --self-test of the
writer guards, the em dash validator, and scripts/check-tracked-paths.js, so a guard that
stops detecting fails the gate. tracked-paths fails on an absolute user-profile path in a
tracked text file. oracle-json fails on a tracked docs/parity JSON file that does not parse.
regedit-strings-selftest runs scripts/check-regedit-strings-selftest.js and oracle-selftest runs
scripts/oracle-selftest.js. Each dotnet test step prints its skipped count in the summary. A step that
times out ends its whole process tree.
e2e-timing-selftest runs the --self-test of scripts/e2e-timing-report.js, the ranking and the
check id comparison of E2E result files.
test-update-e2e runs tests/Bwc.Update.Tests with -p:BwcFlavor=E2E, so the
branch compiled only in that flavor runs too. test-gpo and test-policy run tests/Bwc.Gpo.Tests
and tests/Bwc.Policy.Tests without the tests tagged ReleaseGate. test-policy-release-gate runs
only those tests of tests/Bwc.Policy.Tests, in a full gate (or --quick --release-gate), last: it fails while a capture case
still awaits a recapture (docs/failure-modes/quality-gate.md). A step that exits 3 (NOT RUN, for one e2e-ship from an elevated
shell) is a failed step. When run from an elevated shell on Windows (such as OpenSSH as Administrator),
dotnet build and test steps run unelevated through scripts/run-restricted.ps1; e2e-ship never runs there.
Unless --quick, each RID then runs publish-ship, verify-flavor-ship, e2e-ship,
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
                  skip the publish, flavor, E2E and release gate steps.
  --release-gate  With --quick: also run test-policy-release-gate last.
  --self-test     Check the step environment rule and the dotnet skipped-count parser. Runs no step.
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

function sharedSteps(testPlatform) {
  return [
    nodeStep("sync-version", "scripts/sync-version.js", ["--check"]),
    nodeStep("sync-version-selftest", "scripts/sync-version.js", ["--self-test"]),
    nodeStep("registry-writer", "scripts/check-registry-writer.js", []),
    // Each guard's self-test proves the guard still detects what it exists to catch.
    nodeStep("registry-writer-selftest", "scripts/check-registry-writer.js", ["--self-test"]),
    nodeStep("policy-writer", "scripts/check-policy-writer.js", []),
    nodeStep("policy-writer-selftest", "scripts/check-policy-writer.js", ["--self-test"]),
    nodeStep("scm-writer", "scripts/check-scm-writer.js", []),
    nodeStep("scm-writer-selftest", "scripts/check-scm-writer.js", ["--self-test"]),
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

// Shared steps run once. Each RID then gets its own publish, flavor, and E2E steps. The full-gate-only
// release gate steps come last, after every RID (or with --quick --release-gate), and belong to no RID.
function buildPlan(options) {
  const everyRid = options.rid === ALL_RIDS;
  const shared = sharedSteps(hostPlatform());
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

function stripAnsi(value) {
  return String(value || "").replace(ANSI_PATTERN, "");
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
  const env = {};
  for (const [key, value] of Object.entries(source)) {
    if (!STEP_DROPPED_ENV.has(key.toUpperCase())) {
      env[key] = value;
    }
  }
  return {
    ...env,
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

// The count on the last "skipped: N" line of the Microsoft.Testing.Platform summary, or of the VSTest one.
function parseDotnetSkipped(output) {
  const text = stripAnsi(output);
  const platform = [...text.matchAll(/^\s*skipped:\s*(\d+)\s*$/gim)];
  if (platform.length > 0) {
    return Number(platform[platform.length - 1][1]);
  }
  const vstest = [...text.matchAll(/\bSkipped:\s*(\d+),\s*Total:/gi)];
  return vstest.length > 0 ? Number(vstest[vstest.length - 1][1]) : null;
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

function runGit(args) {
  const result = spawnSync("git", args, {
    cwd: ROOT,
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

function collectGitState() {
  try {
    const commit = runGit(["rev-parse", "HEAD"]).trim();
    const branch = runGit(["rev-parse", "--abbrev-ref", "HEAD"]).trim();
    const dirtyPaths = parseStatusZ(runGit(["status", "--porcelain", "-z"]));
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
  try {
    const scmResult = context.sshScm ? path.join(LOG_DIR, `scm-${randomUUID()}.txt`) : undefined;
    outcome = await executeStep(step, { ...context, scmResult });
    if (scmResult) {
      const coverage = fs.existsSync(scmResult) ? fs.readFileSync(scmResult, "utf8") : "";
      fs.rmSync(scmResult, { force: true });
      if (outcome.status === 0) {
        if (coverage === "granted") {
          outcome.summary = "SSH SCM enumeration granted. Live snapshot tests ran.";
        } else if (coverage === "denied-5") {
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
  const pass = !outcome.error && outcome.status === 0;

  const output = [stripAnsi(outcome.stdout), stripAnsi(outcome.stderr)]
    .filter((part) => part.length > 0)
    .join("\n");
  const skipped = step.executable === "dotnet" && step.args[0] === "test" ? parseDotnetSkipped(output) : null;

  let summary = outcome.summary;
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
  };
  const env = stepEnvironment(source, { scmResult: "scm.txt" });
  const leaked = Object.keys(env).filter((key) => STEP_DROPPED_ENV.has(key.toUpperCase()));
  check(
    "a step environment drops the publish, RID, flavor, run and data variables in any letter case",
    leaked.length === 0,
    `kept ${leaked.join(", ")}`,
  );
  check(
    "a step environment keeps the other variables and the gate's own",
    env.PATH === "C:\\bin" && env.BWC_E2E_KEEP_DATA === "1" && env.BWC_SSH_SCM_RESULT === "scm.txt" && env.MSBUILDDISABLENODEREUSE === "1",
    JSON.stringify(env),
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
  return { failures, cases };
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
    console.log(`skipped: ${label} ${result.skipped} skipped test(s)`);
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
