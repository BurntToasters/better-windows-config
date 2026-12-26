#!/usr/bin/env node
import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { spawnSync } from "node:child_process";
import { fileURLToPath } from "node:url";

const ROOT = path.dirname(path.dirname(fileURLToPath(import.meta.url)));
const ARTIFACT = path.join(ROOT, "artifacts", "oracle", "oracle-selftest.json");
const TEMP = fs.mkdtempSync(path.join(os.tmpdir(), "bwc-oracle-selftest-"));
const REPO = path.join(TEMP, "repo");
const CLI = path.join(REPO, "scripts", "oracle.js");
const STUB = path.join(TEMP, "spawn-stub.cjs");
const LOG = path.join(TEMP, "spawn-log.jsonl");
const RESULT = { schema: 1, test: "oracle-cli-selection", result: "running", checks: [] };

function write(file, text) {
  fs.mkdirSync(path.dirname(file), { recursive: true });
  fs.writeFileSync(file, text, "utf8");
}

function runCli(args, statuses = {}) {
  fs.writeFileSync(LOG, "", "utf8");
  const result = spawnSync(process.execPath, ["--require", STUB, CLI, ...args], {
    cwd: REPO,
    encoding: "utf8",
    windowsHide: true,
    env: {
      ...process.env,
      BWC_ORACLE_STUB_LOG: LOG,
      BWC_ORACLE_STUB_CAPTURE_STATUS: String(statuses.captureStatus ?? 0),
      BWC_ORACLE_STUB_RESOURCES_STATUS: String(statuses.resourcesStatus ?? 0),
    },
  });
  if (result.error) {
    throw result.error;
  }
  return {
    status: result.status ?? 1,
    stdout: result.stdout,
    stderr: result.stderr,
    calls: fs.readFileSync(LOG, "utf8").split(/\r?\n/).filter(Boolean).map((line) => JSON.parse(line)),
  };
}

function runRecord(tool) {
  const file = tool === "gpedit"
    ? path.join(REPO, "artifacts", "oracle", "gpedit", "last-run.json")
    : tool === "services"
      ? path.join(REPO, "artifacts", "oracle", "services", "last-run.json")
      : path.join(REPO, "artifacts", "oracle", "last-run.json");
  return JSON.parse(fs.readFileSync(file, "utf8"));
}

function recordCheck(name) {
  RESULT.checks.push(name);
}

function commandName(call) {
  return path.basename(call.command).toLowerCase();
}

function builtProjects(result) {
  return result.calls.filter((call) => commandName(call) === "dotnet").map((call) => call.args[1]);
}

function setup() {
  fs.mkdirSync(path.dirname(CLI), { recursive: true });
  fs.copyFileSync(path.join(ROOT, "scripts", "oracle.js"), CLI);
  write(STUB, `
const fs = require("node:fs");
const childProcess = require("node:child_process");
childProcess.spawnSync = (command, args = [], options = {}) => {
  fs.appendFileSync(process.env.BWC_ORACLE_STUB_LOG, JSON.stringify({ command, args, cwd: options.cwd }) + "\\n", "utf8");
  const isCapture = String(command).toLowerCase().endsWith("bwc.oracle.capture.exe");
  const isResources = String(command).toLowerCase().endsWith("bwc.oracle.resources.exe");
  // One status for every capture, or a list with one for each capture in turn.
  const captureStatuses = String(process.env.BWC_ORACLE_STUB_CAPTURE_STATUS || 0).split(",").map(Number);
  const captureIndex = isCapture && args[0] !== "cleanup" ? (childProcess.captureCount = (childProcess.captureCount ?? 0) + 1) - 1 : 0;
  const status = isCapture && args[0] !== "cleanup"
    ? captureStatuses[Math.min(captureIndex, captureStatuses.length - 1)]
    : isResources
      ? Number(process.env.BWC_ORACLE_STUB_RESOURCES_STATUS || 0)
      : 0;
  return { status, stdout: null, stderr: null, signal: null };
};
require("node:module").syncBuiltinESMExports();
`);
}

function run() {
  setup();

  const regeditResources = runCli(["--only", "resources"]);
  assert.equal(regeditResources.status, 0, `Regedit resources-only run failed: ${regeditResources.stderr}`);
  assert.deepEqual(builtProjects(regeditResources), [
    "tools/Bwc.Oracle.Resources/Bwc.Oracle.Resources.csproj",
  ]);
  assert.equal(regeditResources.calls.length, 2);
  assert.equal(commandName(regeditResources.calls[1]), "bwc.oracle.resources.exe");
  assert.deepEqual(runRecord().steps.map((step) => step.label), ["build Bwc.Oracle.Resources.csproj", "resources"]);
  recordCheck("default Regedit resources-only CLI builds and runs only the resource dumper");

  const failedResources = runCli(["--only", "resources"], { resourcesStatus: 7 });
  assert.equal(failedResources.status, 1, "a failed resource dump remains a failed CLI run");
  assert.equal(failedResources.calls.length, 2);
  assert.equal(failedResources.calls.some((call) => commandName(call) === "bwc.oracle.capture.exe"), false);
  assert.equal(runRecord().result, "fail");
  recordCheck("a failed resource dump does not start capture or registry cleanup");

  const servicesResources = runCli(["--tool", "services", "--only", "resources"]);
  assert.equal(servicesResources.status, 0, `Services resources-only run failed: ${servicesResources.stderr}`);
  assert.equal(servicesResources.calls.length, 2);
  assert.equal(commandName(servicesResources.calls[1]), "bwc.oracle.resources.exe");
  assert.ok(servicesResources.calls[1].args.includes("services"));
  assert.deepEqual(runRecord("services").steps.map((step) => step.label), ["build Bwc.Oracle.Resources.csproj", "resources"]);
  recordCheck("Services resources-only behavior remains resources-only");

  const gpeditResources = runCli(["--tool", "gpedit", "--only", "resources"]);
  assert.equal(gpeditResources.status, 0, `GPEDIT resources-only run failed: ${gpeditResources.stderr}`);
  assert.equal(gpeditResources.calls.length, 2);
  assert.equal(commandName(gpeditResources.calls[1]), "bwc.oracle.resources.exe");
  assert.deepEqual(runRecord("gpedit").steps.map((step) => step.label), ["build Bwc.Oracle.Resources.csproj", "resources"]);
  recordCheck("GPEDIT resources-only behavior remains resources-only");

  const gpeditProbe = runCli(["--tool", "gpedit", "--only", "probe"]);
  assert.equal(gpeditProbe.status, 0, `GPEDIT probe run failed: ${gpeditProbe.stderr}`);
  assert.deepEqual(builtProjects(gpeditProbe), [
    "tools/Bwc.Oracle.Resources/Bwc.Oracle.Resources.csproj",
    "tools/Bwc.Oracle.Capture/Bwc.Oracle.Capture.csproj",
  ]);
  assert.deepEqual(runRecord("gpedit").steps.map((step) => step.label), [
    "build Bwc.Oracle.Resources.csproj",
    "build Bwc.Oracle.Capture.csproj",
    "capture gpedit probe",
  ]);
  recordCheck("GPEDIT probe retains its selected build and capture behavior");

  const regeditCaptureOnly = runCli(["--only", "export"]);
  assert.equal(regeditCaptureOnly.status, 0);
  assert.deepEqual(builtProjects(regeditCaptureOnly), ["tools/Bwc.Oracle.Capture/Bwc.Oracle.Capture.csproj"]);
  assert.deepEqual(regeditCaptureOnly.calls.filter((call) => commandName(call) === "bwc.oracle.capture.exe").map((call) => call.args[0]), [
    "export",
    "cleanup",
  ]);
  recordCheck("Regedit capture-only selection builds capture and retains cleanup");

  const mixedCapture = runCli(["--only", "resources,export"], { captureStatus: 9 });
  assert.equal(mixedCapture.status, 1, "a nonzero capture exit remains a failed CLI run");
  assert.deepEqual(builtProjects(mixedCapture), [
    "tools/Bwc.Oracle.Resources/Bwc.Oracle.Resources.csproj",
    "tools/Bwc.Oracle.Capture/Bwc.Oracle.Capture.csproj",
  ]);
  assert.deepEqual(mixedCapture.calls.filter((call) => commandName(call) === "bwc.oracle.capture.exe").map((call) => call.args[0]), [
    "export",
    "cleanup",
  ]);
  const mixedRecord = runRecord();
  assert.equal(mixedRecord.result, "fail");
  assert.deepEqual(mixedRecord.steps.map((step) => step.label), [
    "build Bwc.Oracle.Resources.csproj",
    "build Bwc.Oracle.Capture.csproj",
    "resources",
    "capture export",
    "cleanup",
  ]);
  assert.equal(mixedRecord.steps.find((step) => step.label === "capture export").status, 9);
  recordCheck("Regedit capture cleanup runs after a nonzero capture while preserving failure status");

  const captureSteps = (result) =>
    result.calls.filter((call) => commandName(call) === "bwc.oracle.capture.exe").map((call) => call.args[0]);

  // Exit code 2 says that the capture changed nothing, because a backup of an earlier run is still there.
  const refusedFirst = runCli(["--only", "export,metrics"], { captureStatus: 2 });
  assert.equal(refusedFirst.status, 1, "a refused capture is a failed run");
  assert.deepEqual(captureSteps(refusedFirst), ["export"]);
  assert.match(refusedFirst.stderr, /refused/);
  recordCheck("a refused capture stops the run without a cleanup that would restore an older backup");

  const refusedSecond = runCli(["--only", "export,metrics,dialogs"], { captureStatus: "-1,2" });
  assert.equal(refusedSecond.status, 1);
  assert.deepEqual(captureSteps(refusedSecond), ["export", "metrics", "cleanup"]);
  recordCheck("a capture that was killed in this run is cleaned up after the next one refuses");

  const cleanupOnly = runCli(["--only", "cleanup"]);
  assert.equal(cleanupOnly.status, 0, `cleanup-only run failed: ${cleanupOnly.stderr}`);
  assert.deepEqual(builtProjects(cleanupOnly), ["tools/Bwc.Oracle.Capture/Bwc.Oracle.Capture.csproj"]);
  assert.deepEqual(captureSteps(cleanupOnly), ["cleanup"]);
  assert.equal(runCli(["--list"]).stdout.includes("cleanup (explicit only)"), true);
  recordCheck("cleanup can be run alone and is not a default step");

  const skippedBuild = runCli(["--skip-build", "--only", "resources"]);
  assert.equal(skippedBuild.status, 0);
  assert.equal(skippedBuild.calls.length, 1);
  assert.equal(commandName(skippedBuild.calls[0]), "bwc.oracle.resources.exe");
  assert.deepEqual(runRecord().steps.map((step) => step.label), ["resources"]);
  recordCheck("skip-build still suppresses builds without invoking cleanup");
}

try {
  run();
  RESULT.result = "pass";
} catch (error) {
  RESULT.result = "fail";
  RESULT.failed = true;
  console.error(`oracle-selftest: ${error.message}`);
  process.exitCode = 1;
} finally {
  fs.mkdirSync(path.dirname(ARTIFACT), { recursive: true });
  fs.writeFileSync(ARTIFACT, `${JSON.stringify(RESULT, null, 2)}\n`, "utf8");
  fs.rmSync(TEMP, { recursive: true, force: true });
  console.log(`oracle-selftest: ${RESULT.result}; artifact ${path.relative(ROOT, ARTIFACT).split(path.sep).join("/")}`);
}
