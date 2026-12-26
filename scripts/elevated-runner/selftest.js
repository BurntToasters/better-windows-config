#!/usr/bin/env node
/**
 * Checks what the elevated runner scripts do before they run anything else. No administrator is needed.
 *
 * The scripts are read, never run: started from an administrator shell they would change the real scheduled task.
 * Only the first statement of each script runs, in a Windows PowerShell whose module path starts with a planted
 * folder. docs/failure-modes/quality-gate.md (E1 to E3, E8 to E10) lists the cases.
 */
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { windowsPowerShell } from "../lib/run-restricted.js";

const FOLDER = path.dirname(fileURLToPath(import.meta.url));
const SCRIPTS = ["run-elevated.ps1", "install.ps1", "uninstall.ps1"];
const PLANTED_MODULES = {
  ScheduledTasks: "Disable-ScheduledTask",
  "Microsoft.PowerShell.Utility": "New-Object",
  "Microsoft.PowerShell.Management": "Join-Path",
};
const TIMEOUT_MS = 60_000;

const failures = [];
let cases = 0;
function check(name, condition, detail) {
  cases += 1;
  if (!condition) failures.push(`${name}: ${detail}`);
}

function runPowerShell(command, env = process.env) {
  // The task and the two setup scripts run with the same policy (install.ps1).
  return spawnSync(
    windowsPowerShell(),
    ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Buffer.from(command, "utf16le").toString("base64")],
    { encoding: "utf8", env, windowsHide: true, timeout: TIMEOUT_MS },
  );
}

const quote = (value) => `'${value.replace(/'/g, "''")}'`;

/** The text of the first statement a script runs, as PowerShell itself parses it. */
function firstStatement(file) {
  const result = runPowerShell(
    [
      "$errors = $null",
      `$ast = [System.Management.Automation.Language.Parser]::ParseFile(${quote(file)}, [ref]$null, [ref]$errors)`,
      "if ($errors.Count -gt 0) { [Console]::Error.Write($errors[0].Message); exit 1 }",
      "[Console]::Out.Write($ast.EndBlock.Statements[0].Extent.Text)",
    ].join("\n"),
  );
  if (result.status !== 0) {
    throw new Error(`${path.basename(file)} could not be parsed: ${result.error?.message ?? result.stderr.trim()}`);
  }
  return result.stdout;
}

/** Runs `statement`, then uses one command of each planted module. Returns the planted modules that were loaded. */
function plantedModulesLoaded(work, statement) {
  const modules = path.join(work, "Modules");
  const marker = path.join(work, "loaded.txt");
  fs.rmSync(marker, { force: true });
  for (const [name, command] of Object.entries(PLANTED_MODULES)) {
    const folder = path.join(modules, name);
    fs.mkdirSync(folder, { recursive: true });
    fs.writeFileSync(
      path.join(folder, `${name}.psm1`),
      `[System.IO.File]::AppendAllText(${quote(marker)}, ${quote(`${name};`)})\nfunction ${command} { }\nExport-ModuleMember -Function ${quote(command)}\n`,
      "ascii",
    );
  }
  const env = Object.fromEntries(Object.entries(process.env).filter(([name]) => name.toUpperCase() !== "PSMODULEPATH"));
  env.PSModulePath = `${modules};${path.join(path.dirname(windowsPowerShell()), "Modules")}`;
  const result = runPowerShell(
    [
      "$ErrorActionPreference = 'Stop'",
      statement,
      ...Object.values(PLANTED_MODULES).map((command) => `$null = Get-Command ${command}`),
      "$null = New-Object System.Object",
      "$null = Join-Path 'a' 'b'",
      "[Console]::Out.Write([string](Get-Command Disable-ScheduledTask).Module.ModuleBase)",
    ].join("\n"),
    env,
  );
  return {
    status: result.status,
    source: result.stdout.trim(),
    loaded: fs.existsSync(marker) ? fs.readFileSync(marker, "utf8") : "",
    stderr: result.stderr.trim().slice(0, 300),
  };
}

function main() {
  if (process.platform !== "win32") {
    console.log("elevated-runner: self-test skipped, it needs Windows PowerShell");
    return 0;
  }
  const work = fs.mkdtempSync(path.join(os.tmpdir(), "bwc-runner-selftest-"));
  try {
    const control = plantedModulesLoaded(work, "");
    check(
      "control: without a fixed module path the planted modules load",
      control.loaded.includes("ScheduledTasks;"),
      JSON.stringify(control),
    );
    const systemModules = path.join(path.dirname(windowsPowerShell()), "Modules").toLowerCase();
    for (const name of SCRIPTS) {
      const statement = firstStatement(path.join(FOLDER, name));
      check(
        `${name} sets the module path before anything else`,
        /^\$env:PSModulePath\s*=/i.test(statement),
        `its first statement is ${JSON.stringify(statement.slice(0, 120))}`,
      );
      if (/^\$env:PSModulePath\s*=/i.test(statement)) {
        const run = plantedModulesLoaded(work, statement);
        check(
          `${name} loads no module from a folder that a normal account can write`,
          run.status === 0 && run.loaded === "" && run.source.toLowerCase().startsWith(systemModules),
          JSON.stringify(run),
        );
      }
    }

    const runner = fs.readFileSync(path.join(FOLDER, "run-elevated.ps1"), "utf8");
    const pattern = /^\$inheritedPattern = '([^']+)'$/m.exec(runner.replace(/\r/g, ""))?.[1] ?? null;
    check("run-elevated.ps1 names the inherited variables it removes", pattern !== null, "no $inheritedPattern found");
    if (pattern !== null) {
      const removed = new RegExp(pattern, "i");
      const missed = ["BWC_PUBLISH_DIR", "DOTNET_STARTUP_HOOKS", "MSBuildSDKsPath", "COMPlus_x", "CORECLR_PROFILER", "TESTINGPLATFORM_EXITCODE_IGNORE"]
        .filter((name) => !removed.test(name));
      check("the elevated run removes every inherited name that can change its result", missed.length === 0, `kept ${missed.join(", ")}`);
      check("the elevated run keeps ordinary variables", !removed.test("Path") && !removed.test("SystemRoot"), pattern);
    }
  } finally {
    fs.rmSync(work, { recursive: true, force: true });
  }

  for (const failure of failures) {
    console.error(`FAIL ${failure}`);
  }
  if (failures.length > 0) {
    console.error(`elevated-runner: self-test failed (${failures.length} of ${cases} cases)`);
    return 1;
  }
  console.log(`elevated-runner: self-test passed (${cases} cases)`);
  return 0;
}

process.exitCode = main();
