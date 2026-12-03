#!/usr/bin/env node

import { spawn, spawnSync } from "node:child_process";
import { createHash } from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { checkPublishFlavor, readRequestedLevels } from "./flavor-metadata.js";
import { BWC_UPDATE, TOOLS } from "./lib/tools.js";

const SCRIPT = "scripts/check-publish-flavor-isolation.js";
const REPO_ROOT = path.dirname(path.dirname(fileURLToPath(import.meta.url)));
const TFM = "net10.0-windows10.0.26100.0";
// Every exe head, the Hub and BwcUpdate included, sorted by exe name. The published-folder report and the level map
// have always been in this order, so the sort keeps their output the same.
const HEADS = [...TOOLS, BWC_UPDATE].sort((a, b) => (a.exe < b.exe ? -1 : a.exe > b.exe ? 1 : 0));
// Every product exe project, sorted by project name for stable legacy-output evidence.
const FLAVOR_ISOLATED = [...TOOLS, BWC_UPDATE].filter((tool) => tool.flavorIsolated).sort((a, b) =>
  a.project < b.project ? -1 : a.project > b.project ? 1 : 0,
);
// The requested execution level per flavor, keyed by the exe name without ".exe" (the manifest name).
const manifestNames = (flavor) =>
  Object.fromEntries(HEADS.map((tool) => [tool.exe.replace(/\.exe$/i, ""), tool.executionLevel[flavor]]));
const MANIFEST_EXPECTATIONS = {
  e2e: manifestNames("e2e"),
  ship: manifestNames("ship"),
};
const EXECUTABLES = HEADS.map((tool) => tool.exe);

function parseArgs(argv) {
  const options = { rid: "win-x64", concurrent: false, help: false };
  for (let index = 2; index < argv.length; index += 1) {
    const arg = argv[index];
    if (arg === "--help" || arg === "-h") {
      options.help = true;
    } else if (arg === "--rid" && index + 1 < argv.length) {
      options.rid = argv[++index];
    } else if (arg.startsWith("--rid=")) {
      options.rid = arg.slice("--rid=".length);
    } else if (arg === "--concurrent") {
      options.concurrent = true;
    } else {
      throw new Error(`unrecognized argument: ${arg}`);
    }
  }
  if (!options.help && !["win-x64", "win-arm64"].includes(options.rid)) {
    throw new Error(`--rid must be win-x64 or win-arm64; received ${options.rid}`);
  }
  return options;
}

function sha256(bytes) {
  return createHash("sha256").update(bytes).digest("hex");
}

function inspectExecutable(filePath) {
  if (!fs.existsSync(filePath)) return null;
  const bytes = fs.readFileSync(filePath);
  return { sha256: sha256(bytes), requestedExecutionLevels: readRequestedLevels(bytes) };
}

function legacyState(rid) {
  const platform = rid === "win-x64" ? "x64" : "ARM64";
  return Object.fromEntries(
    FLAVOR_ISOLATED.map((tool) => {
      const projectDir = path.join(REPO_ROOT, tool.projectDir);
      const intermediateDir = path.join(projectDir, "obj", platform, "Release", TFM, rid);
      const apphostPath = path.join(intermediateDir, "apphost.exe");
      const stampPath = path.join(intermediateDir, "bwc-flavor.txt");
      return [
        tool.project,
        {
          apphost: inspectExecutable(apphostPath),
          stamp: fs.existsSync(stampPath) ? fs.readFileSync(stampPath, "utf8").trim() : null,
        },
      ];
    }),
  );
}

function flavorFolder(rid, flavor) {
  return path.join(REPO_ROOT, "publish", flavor === "e2e" ? `${rid}-e2e` : rid);
}

function checkPublishedFolder(rid, flavor) {
  const folder = flavorFolder(rid, flavor);
  const report = checkPublishFlavor(folder, flavor);
  const manifestLevels = Object.fromEntries(
    report.manifests.map(({ name, levels }) => [name.replace(/\.exe$/i, ""), levels]),
  );
  const executableHashes = Object.fromEntries(
    EXECUTABLES.map((name) => {
      const executable = inspectExecutable(path.join(folder, name));
      return [name, executable?.sha256 ?? null];
    }),
  );
  const problems = [...report.problems];
  for (const [name, expected] of Object.entries(MANIFEST_EXPECTATIONS[flavor])) {
    const actual = manifestLevels[name] ?? [];
    if (actual.length !== 1 || actual[0] !== expected) {
      problems.push(`${name}.exe: requestedExecutionLevel=${actual.join(", ") || "none"}, expected ${expected}`);
    }
  }
  for (const [name, hash] of Object.entries(executableHashes)) {
    if (hash === null) problems.push(`${name}: missing from ${path.relative(REPO_ROOT, folder)}`);
  }
  return { folder: path.relative(REPO_ROOT, folder).split(path.sep).join("/"), ok: problems.length === 0, problems, manifestLevels, executableHashes, report };
}

function printHelp() {
  console.log(`Usage:
  node ${SCRIPT} [--rid win-x64|win-arm64] [--concurrent] [--help]

By default, runs E2E, ship, E2E, then ship publishes without cleaning the project tree. It checks every
published executable's embedded manifest and flavor metadata after each run, and writes
artifacts/build/flavor-isolation-<rid>.json plus the four complete publish logs. With --concurrent, it
launches ship and E2E publishes together and writes flavor-concurrent-<rid>.json with both results.

The check also fingerprints legacy shared apphosts in obj before and after the run. Those outputs are
left in place so a dirty pre-fix cache cannot be mistaken for a clean-tree pass.`);
}

function launchConcurrentPublish(rid, flavor, logPath) {
  const startedUtc = new Date().toISOString();
  const args = [path.join(REPO_ROOT, "scripts", "dotnet-build.js"), "--rid", rid, "--flavor", flavor];
  return new Promise((resolve) => {
    let stdout = "";
    let stderr = "";
    let settled = false;
    const finish = (exitCode, error, signal = null) => {
      if (settled) return;
      settled = true;
      const output = [stdout, stderr].filter(Boolean).join("\n");
      fs.writeFileSync(logPath, output, "utf8");
      resolve({
        flavor,
        exitCode,
        error,
        signal,
        startedUtc,
        completedUtc: new Date().toISOString(),
        log: path.relative(REPO_ROOT, logPath).split(path.sep).join("/"),
        logSha256: sha256(Buffer.from(output, "utf8")),
      });
    };
    let child;
    try {
      child = spawn(process.execPath, args, { cwd: REPO_ROOT, windowsHide: true });
    } catch (error) {
      finish(null, error instanceof Error ? error.message : String(error));
      return;
    }
    child.stdout.setEncoding("utf8");
    child.stderr.setEncoding("utf8");
    child.stdout.on("data", (chunk) => { stdout += chunk; });
    child.stderr.on("data", (chunk) => { stderr += chunk; });
    child.once("error", (error) => finish(null, error.message));
    child.once("close", (code, signal) => finish(code, null, signal));
  });
}

async function main(argv = process.argv) {
  let options;
  try {
    options = parseArgs(argv);
  } catch (error) {
    console.error(`publish-flavor-isolation: ${error instanceof Error ? error.message : String(error)}`);
    return 2;
  }
  if (options.help) {
    printHelp();
    return 0;
  }

  const { rid } = options;
  const startedUtc = new Date().toISOString();
  const sequence = ["e2e", "ship", "e2e", "ship"];
  const artifactName = options.concurrent ? `flavor-concurrent-${rid}` : `flavor-isolation-${rid}`;
  const artifactPath = path.join(REPO_ROOT, "artifacts", "build", `${artifactName}.json`);
  const logDir = path.join(REPO_ROOT, "artifacts", "build", artifactName);
  fs.rmSync(logDir, { recursive: true, force: true });
  fs.mkdirSync(logDir, { recursive: true });

  const legacyBefore = legacyState(rid);
  const runs = [];
  let error = null;
  if (options.concurrent) {
    const flavors = ["ship", "e2e"];
    const outcomes = await Promise.all(flavors.map((flavor) => {
      const logPath = path.join(logDir, `publish-${flavor}.log`);
      console.log(`publish-flavor-isolation: launching concurrent ${flavor} publish`);
      return launchConcurrentPublish(rid, flavor, logPath);
    }));
    for (const outcome of outcomes) {
      const label = `concurrent-publish-${outcome.flavor}`;
      const check = outcome.exitCode === 0 && !outcome.error ? checkPublishedFolder(rid, outcome.flavor) : null;
      const run = { label, ...outcome, check, pass: outcome.exitCode === 0 && !outcome.error && check?.ok === true };
      runs.push(run);
      if (!run.pass && error === null) {
        error = check?.problems?.[0] ?? run.error ?? `${label} exited ${run.exitCode}`;
      }
      console.log(`publish-flavor-isolation: ${run.pass ? "PASS" : "FAIL"} ${label}${check ? ` (${check.folder})` : ""}`);
    }
  } else {
    for (const [index, flavor] of sequence.entries()) {
      const label = `${String(index + 1).padStart(2, "0")}-publish-${flavor}`;
      console.log(`publish-flavor-isolation: ${label}`);
      const result = spawnSync(
        process.execPath,
        [path.join(REPO_ROOT, "scripts", "dotnet-build.js"), "--rid", rid, "--flavor", flavor],
        {
          cwd: REPO_ROOT,
          encoding: "utf8",
          windowsHide: true,
          maxBuffer: 128 * 1024 * 1024,
        },
      );
      const output = [String(result.stdout || ""), String(result.stderr || "")].filter(Boolean).join("\n");
      const logPath = path.join(logDir, `${label}.log`);
      fs.writeFileSync(logPath, output, "utf8");
      const check = result.status === 0 && !result.error ? checkPublishedFolder(rid, flavor) : null;
      const run = {
        label,
        flavor,
        exitCode: result.status ?? null,
        error: result.error ? result.error.message : null,
        log: path.relative(REPO_ROOT, logPath).split(path.sep).join("/"),
        logSha256: sha256(Buffer.from(output, "utf8")),
        check,
        pass: result.status === 0 && !result.error && check?.ok === true,
      };
      runs.push(run);
      if (!run.pass) {
        error = check?.problems?.[0] ?? run.error ?? `${label} exited ${run.exitCode}`;
        console.error(`publish-flavor-isolation: FAIL ${label}: ${error}`);
        break;
      }
      console.log(`publish-flavor-isolation: PASS ${label} (${check.folder})`);
    }
  }

  const legacyAfter = legacyState(rid);
  const legacyUntouched = JSON.stringify(legacyBefore) === JSON.stringify(legacyAfter);
  if (!legacyUntouched && error === null) {
    error = "legacy shared apphost or flavor stamp changed during the isolated build sequence";
  }

  const artifact = {
    schema: 1,
    rid,
    mode: options.concurrent ? "concurrent" : "alternating-serial",
    sequence: options.concurrent ? ["ship", "e2e"] : sequence,
    startedUtc,
    completedUtc: new Date().toISOString(),
    legacyBefore,
    legacyAfter,
    legacyUntouched,
    runs,
    pass: error === null && runs.length === (options.concurrent ? 2 : sequence.length),
    error,
  };
  fs.mkdirSync(path.dirname(artifactPath), { recursive: true });
  fs.writeFileSync(artifactPath, `${JSON.stringify(artifact, null, 2)}\n`, "utf8");
  console.log(`publish-flavor-isolation: ${artifact.pass ? "PASS" : "FAIL"} -> ${path.relative(REPO_ROOT, artifactPath)}`);
  return artifact.pass ? 0 : 1;
}

main().then((exitCode) => {
  process.exitCode = exitCode;
}, (error) => {
  console.error(`publish-flavor-isolation: ${error instanceof Error ? error.message : String(error)}`);
  process.exitCode = 1;
});
