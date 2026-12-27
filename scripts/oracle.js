#!/usr/bin/env node
/**
 * Regenerates the classic oracle on this Windows desktop, for one tool at a time (--tool regedit, the default,
 * --tool gpedit, --tool services, --tool secpol, or --tool taskschd).
 *
 * Tool regedit. Steps, in order:
 *   1. Build tools/Bwc.Oracle.Resources and tools/Bwc.Oracle.Capture (Release, host platform).
 *   2. resources: dump C:\Windows\regedit.exe and its en-US MUI into docs/parity/oracle (untracked).
 *   3. One capture per command: export, metrics, dialogs, menus, import, find, sort, permissions, keys, context,
 * binary, print, security, remote, manifest (tracked numbers and goldens; screenshots and control text are untracked).
 *   4. cleanup: delete HKCU\Software\BWC-Oracle if anything left it behind, and restore the Regedit settings that a
 *      stopped capture left changed. Run it alone with --only cleanup when a capture says that a backup exists.
 *
 * Tool gpedit. Steps:
 *   resources: dump gpedit.dll, admtmpl.dll, mmc.exe, mmcndmgr.dll, mmcbase.dll and their en-US MUI, the managed
 *     WinForms resources of the policy-setting dialog and gpedit.msc into docs/parity/oracle/gpedit. Needs no
 *     administrator rights. The full dumps are untracked; gpedit-resource-index.json is the one tracked file.
 *   probe: run `Bwc.Oracle.Capture gpedit probe`. It needs administrator rights and drives GUI, so run it by hand
 *     from an administrator terminal (see docs/failure-modes/oracle-gpedit-static.md).
 *   Only the projects that the chosen steps need are built. The run record goes to artifacts/oracle/gpedit/last-run.json.
 *
 * Tool services. Steps, in order:
 *   resources: dump filemgmt.dll, the MMC modules and their en-US MUI, and services.msc into
 *     docs/parity/oracle/services. Microsoft text is ignored locally; only services-resource-index.json is tracked.
 *   The run record goes to artifacts/oracle/services/last-run.json.
 *
 * Tool secpol. Steps, in order:
 *   resources: dump secpol.msc, present security-policy snap-ins, available en-US MUI, and common MMC modules into
 *     artifacts/oracle/secpol/resources. Missing optional modules are recorded in secpol-inputs.json.
 *   selftest: exercise the command boundary without inspecting live MMC or local security state.
 *   capture: observe one already-open local Security Policy MMC window; it never starts or controls MMC.
 *   inventory: explicit-only; temporarily expands/selects the tree, records every path's list, and restores the original tree view.
 *     If the console exits or stops responding the run stops at once and writes a target-lost artifact (read in progress, recent reads,
 *     exit code, build identity); the exit status is 1. --skip <family>[,<family>...] leaves read families unread and records them as
 *     skipped by operator; such a run is never reported as captured. Skippable: list-headers-rows (implies cell-values and
 *     native-list-count), cell-values, native-list-count, control-text, frame-commands. The tree and view-walk families cannot be skipped.
 *   properties: explicit-only; with a standard-integrity shell and a preselected supported row, observes its exact Properties
 *     sheet and closes only that new sheet through Cancel. Supply --family and --row; no setting is edited.
 *     The global-object-access family accepts only File system and Registry at its verified GOU tree path.
 *     The public-key-auto-enrollment family accepts only Certificate Services Client - Auto-Enrollment at Public Key Policies.
 *   properties-batch: explicit-only, bounded fixed-family row navigation; opens each row's Properties sheet through the row's default
 *     action, Cancels it, records skipped/unsupported entries and per-row time, and restores initial tree/row/focus state.
 *     It requires an already-open MMC; the console need not be the foreground window and may start with no selected row.
 *     Use --allow-elevated-reader only from an already elevated shell for an elevated MMC; the script never requests elevation.
 *   route-check: explicit-only mechanics check of one already-open standard-integrity classic Services console; opens the first visible
 *     and the last row's Properties sheet through the row's default action, Cancels both and restores the row selection.
 *     It never starts, closes or elevates a console and never changes a service. It is classic MMC mechanics evidence, not policy evidence.
 *   fixture: explicit-only offline E2E coverage for mixed views, native list-count mismatch, Properties scope, redaction, Cancel and batch restoration.
 *   The run record goes to artifacts/oracle/secpol/last-run.json; observation and explicit inventory evidence go to
 *     artifacts/oracle/secpol/live and artifacts/oracle/secpol/inventory. Inventory never runs in the default step list.
 *
 * Tool taskschd. Steps, in order:
 *   resources: read the managed resources of the Task Scheduler snap-in, of the assembly that holds its dialogs, and
 *     taskschd.msc into docs/parity/oracle/taskschd. Only taskschd-resource-index.json is tracked.
 *   probe: explicit-only; creates and deletes tasks in its own folder of the Task Scheduler with the rights of the caller, and
 *     records what Windows accepts and changes in docs/parity/oracle/taskschd/api-behavior.json.
 *   capture: explicit-only; starts classic taskschd.msc, reads its menus and dialogs, and lets it make two tasks in such a
 *     folder. Needs an unlocked desktop that nobody uses. Output goes to artifacts/oracle/taskschd/capture.
 *   docs/failure-modes/oracle-taskschd.md has the rules. The run record goes to artifacts/oracle/taskschd/last-run.json.
 *
 * Usage:
 *   npm run oracle
 *   npm run oracle -- --only dialogs
 *   npm run oracle -- --only metrics,menus --skip-build
 *   npm run oracle -- --only cleanup
 *   npm run oracle -- --list
 *   npm run oracle -- --tool gpedit --only resources
 *   npm run oracle -- --tool services --only resources
 *   npm run oracle -- --tool secpol --only resources
 *   npm run oracle -- --tool taskschd --only resources
 *   npm run oracle -- --tool taskschd --only probe  (explicit; creates and deletes tasks in its own folder)
 *   npm run oracle -- --tool taskschd --only capture  (explicit; drives the classic console on the desktop)
 *   npm run oracle -- --tool secpol --only selftest
 *   npm run oracle -- --tool secpol --only capture  (requires an already-open local Security Policy console)
 *   npm run oracle -- --tool secpol --only inventory  (explicit; temporarily navigates the UI tree and restores it)
 *   npm run oracle -- --tool secpol --only inventory --skip cell-values,frame-commands  (explicit; the skipped families stay unread)
 *   npm run oracle -- --tool secpol --only properties --family password --row "Minimum password length"
 *   npm run oracle -- --tool secpol --only properties --family global-object-access --row "File system"
 *   npm run oracle -- --tool secpol --only properties --family public-key-auto-enrollment --row "Certificate Services Client - Auto-Enrollment"
 *   npm run oracle -- --tool secpol --only properties-batch (explicit; read-only GUI navigation)
 *   npm run oracle -- --tool secpol --only properties-batch --allow-elevated-reader (explicit; already elevated shell only)
 *   npm run oracle -- --tool secpol --only route-check (explicit; already-open standard-integrity Services console only)
 *   npm run oracle -- --tool secpol --only fixture  (offline synthetic E2E only; no live MMC)
 *   npm run oracle -- --tool gpedit --list
 *
 * Safety rules, enforced by the tools this script runs (see docs/failure-modes/oracle.md):
 *   - Classic regedit is started only by the capture tool, with __COMPAT_LAYER=RunAsInvoker set on the
 *     child process only, so no UAC prompt can appear.
 *   - Each capture runs under the named mutex Local\BwcGuiTestLock (the same mutex as the E2E tests).
 *     The mutex is taken inside the tool, per command, and is not held by this script, because a
 *     nested acquire in a child process would wait on its parent forever.
 *   - Regedit's Applets\Regedit state is saved to artifacts/oracle/regedit-applet-backup.json before each command and
 *     restored exactly after it. The tool also restores it on Ctrl+C, so this script needs no signal handler.
 *   - Writes go only under HKCU\Software\BWC-Oracle, plus the Applets\Regedit restore.
 *
 * The run record (step names, exit codes, timings) is written to artifacts/oracle/last-run.json.
 * Tracked outputs carry no timestamps, so a second run produces identical tracked files.
 */
// --skip failure cases considered before implementation:
// - --skip is not --skip-build; each flag is matched whole, so one can never be read as the other.
// - --skip on any tool or step but secpol inventory would silently drop reads from a run that never reports skips, so it is refused.
// - A missing value, a value that is the next flag, or a second --skip is refused here; the capture tool refuses unknown, empty,
//   repeated, tree, and view-walk family names with the usage exit status, so the family list is validated in one place.
// - A skipped run is partial by construction; the tool never exits 0 for it, so a skip cannot pass as a complete capture.
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

const SCRIPT = "scripts/oracle.js";
const ROOT = path.dirname(path.dirname(fileURLToPath(import.meta.url)));
const CAPTURES = [
  "export",
  "metrics",
  "dialogs",
  "menus",
  "import",
  "find",
  "sort",
  "permissions",
  "keys",
  "context",
  "binary",
  "print",
  "security",
  "remote",
  "manifest",
  "export-range",
  "export-text",
  "resource-viewers",
  "tree-order",
];
const CLEANUP = "cleanup";

// The capture tool ends with this code when it refused to start and changed nothing.
const REFUSED = 2;

const TOOLS = {
  regedit: {
    steps: ["resources", ...CAPTURES],
    optionalSteps: [CLEANUP],
    runRecord: path.join(ROOT, "artifacts", "oracle", "last-run.json"),
    resourcesOut: "docs/parity/oracle",
  },
  gpedit: {
    steps: ["resources", "probe"],
    runRecord: path.join(ROOT, "artifacts", "oracle", "gpedit", "last-run.json"),
    resourcesOut: "docs/parity/oracle/gpedit",
  },
  services: {
    steps: ["resources"],
    runRecord: path.join(ROOT, "artifacts", "oracle", "services", "last-run.json"),
    resourcesOut: "docs/parity/oracle/services",
  },
  secpol: {
    steps: ["resources", "selftest", "capture"],
    optionalSteps: ["inventory", "properties", "properties-batch", "route-check", "fixture"],
    runRecord: path.join(ROOT, "artifacts", "oracle", "secpol", "last-run.json"),
    resourcesOut: "artifacts/oracle/secpol/resources",
  },
  taskschd: {
    steps: ["resources"],
    optionalSteps: ["probe", "capture"],
    runRecord: path.join(ROOT, "artifacts", "oracle", "taskschd", "last-run.json"),
    resourcesOut: "docs/parity/oracle/taskschd",
  },
};

const RESOURCES_PROJECT = "tools/Bwc.Oracle.Resources/Bwc.Oracle.Resources.csproj";
const CAPTURE_PROJECT = "tools/Bwc.Oracle.Capture/Bwc.Oracle.Capture.csproj";

function printHelp() {
  const stepLines = Object.entries(TOOLS).map(([name, tool]) => {
    const optional = tool.optionalSteps?.length ? `, ${tool.optionalSteps.join(", ")} (explicit only)` : "";
    return `  ${name}: ${tool.steps.join(", ")}${optional}`;
  });
  console.log(`Usage: node ${SCRIPT} [--tool ${Object.keys(TOOLS).join("|")}] [--only <step>[,<step>...]] [--skip-build] [--list]

Tools: ${Object.keys(TOOLS).join(", ")} (default regedit)
Steps:
${stepLines.join("\n")}
  --tool <name>   which classic tool to capture
  --only <steps>  run only these steps (comma separated or repeated)
  --skip-build    use the existing tool binaries
  --skip <families>  inventory only (--tool secpol --only inventory): leave read families unread, comma separated:
                  list-headers-rows (implies cell-values and native-list-count), cell-values, native-list-count, control-text, frame-commands
  --allow-elevated-reader  batch only; require this shell already be elevated, no elevation is requested
  --list          print the steps of the chosen tool and exit`);
}

function parseArgs(argv) {
  const options = { tool: "regedit", only: null, skipBuild: false, list: false, help: false, family: null, row: null, allowElevatedReader: false, skip: null };
  for (let i = 0; i < argv.length; i += 1) {
    const arg = argv[i];
    if (arg === "--help" || arg === "-h") {
      options.help = true;
    } else if (arg === "--list") {
      options.list = true;
    } else if (arg === "--skip-build") {
      options.skipBuild = true;
    } else if (arg === "--allow-elevated-reader") {
      options.allowElevatedReader = true;
    } else if (arg === "--skip") {
      const value = argv[i + 1];
      if (options.skip !== null) throw new Error("--skip may be given only once; list every family in one comma separated value");
      if (!value || value.startsWith("--")) throw new Error("--skip needs a comma separated list of read families, for example --skip cell-values");
      options.skip = value;
      i += 1;
    } else if (arg === "--tool") {
      const value = argv[i + 1];
      if (!value || !Object.hasOwn(TOOLS, value)) {
        throw new Error(`--tool needs one of: ${Object.keys(TOOLS).join(", ")}`);
      }
      options.tool = value;
      i += 1;
    } else if (arg === "--only") {
      const value = argv[i + 1];
      if (!value) {
        throw new Error("--only needs a value, for example --only dialogs");
      }
      options.only = [...(options.only ?? []), ...value.split(",").map((s) => s.trim()).filter(Boolean)];
      i += 1;
    } else if (arg === "--family") {
      const value = argv[i + 1];
      if (!value) throw new Error("--family needs one supported Secpol family id");
      options.family = value;
      i += 1;
    } else if (arg === "--row") {
      const value = argv[i + 1];
      if (!value || value.length > 256 || /[\r\n\0]/.test(value))
        throw new Error("--row needs one exact Secpol row caption of at most 256 characters");
      options.row = value;
      i += 1;
    } else {
      throw new Error(`unknown argument '${arg}'`);
    }
  }

  if (options.only) {
    const valid = [...TOOLS[options.tool].steps, ...(TOOLS[options.tool].optionalSteps ?? [])];
    const unknown = options.only.filter((name) => !valid.includes(name));
    if (unknown.length > 0) {
      throw new Error(`unknown step(s) for tool ${options.tool}: ${unknown.join(", ")}. Valid: ${valid.join(", ")}`);
    }
  }

  const hasPropertyArgs = options.family !== null || options.row !== null;
  const propertiesOnly = options.tool === "secpol" && options.only?.length === 1 && options.only[0] === "properties";
  if (options.tool === "secpol" && options.only?.includes("properties") && !propertiesOnly)
    throw new Error("properties must be the only selected step because it requires one exact family and row request");
  if (hasPropertyArgs && !propertiesOnly) throw new Error("--family and --row are accepted only with --tool secpol --only properties");
  if (propertiesOnly) {
    const families = ["password", "lockout", "basic-audit", "advanced-audit", "global-object-access", "public-key-auto-enrollment", "security-options", "user-rights"];
    if (!families.includes(options.family ?? "")) throw new Error(`--family must be one of: ${families.join(", ")}`);
    if (!options.row || options.row.trim().length === 0) throw new Error("--row must contain the exact selected policy row caption");
    if (options.family === "global-object-access" && !["File system", "Registry"].includes(options.row))
      throw new Error('--family global-object-access accepts only the exact rows "File system" or "Registry"');
    if (options.family === "public-key-auto-enrollment" && options.row !== "Certificate Services Client - Auto-Enrollment")
      throw new Error('--family public-key-auto-enrollment accepts only the exact row "Certificate Services Client - Auto-Enrollment"');
  }
  const propertiesBatchOnly = options.tool === "secpol" && options.only?.length === 1 && options.only[0] === "properties-batch";
  if (options.tool === "secpol" && options.only?.includes("properties-batch") && !propertiesBatchOnly)
    throw new Error("properties-batch must be the only selected step because it navigates and restores the verified MMC tree");
  if (hasPropertyArgs && propertiesBatchOnly) throw new Error("--family and --row apply only to the selected-row properties command");
  if (options.allowElevatedReader && !propertiesBatchOnly)
    throw new Error("--allow-elevated-reader is accepted only with --tool secpol --only properties-batch");
  const routeCheckOnly = options.tool === "secpol" && options.only?.length === 1 && options.only[0] === "route-check";
  if (options.tool === "secpol" && options.only?.includes("route-check") && !routeCheckOnly)
    throw new Error("route-check must be the only selected step because it selects and restores rows in the one open Services console");
  if (hasPropertyArgs && routeCheckOnly) throw new Error("--family and --row do not apply to route-check");
  const inventoryOnly = options.tool === "secpol" && options.only?.length === 1 && options.only[0] === "inventory";
  if (options.skip !== null && !inventoryOnly)
    throw new Error("--skip is accepted only with --tool secpol --only inventory");

  return options;
}

function hostPlatform() {
  switch (os.arch()) {
    case "arm64":
      return "ARM64";
    case "x64":
      return "x64";
    default:
      throw new Error(`unsupported architecture '${os.arch()}'`);
  }
}

function run(command, args, label) {
  const started = Date.now();
  const result = spawnSync(command, args, {
    cwd: ROOT,
    stdio: "inherit",
    windowsHide: true,
    shell: false,
  });
  const seconds = ((Date.now() - started) / 1000).toFixed(1);
  if (result.error) {
    return { label, status: -1, seconds, error: result.error.message };
  }

  return { label, status: result.status ?? -1, seconds };
}

function dotnetBuild(project, platform) {
  return run(
    "dotnet",
    ["build", project, "-c", "Release", `-p:Platform=${platform}`, "--nologo"],
    `build ${path.basename(project)}`,
  );
}

function toolPath(project, tfm, name) {
  const dir = path.dirname(project);
  const platform = hostPlatform();
  return path.join(ROOT, dir, "bin", platform, "Release", tfm, `${name}.exe`);
}

function projectsForSteps(toolName, steps) {
  if (toolName === "regedit") {
    return [
      ...(steps.includes("resources") ? [RESOURCES_PROJECT] : []),
      ...(steps.some((step) => step === CLEANUP || CAPTURES.includes(step)) ? [CAPTURE_PROJECT] : []),
    ];
  }

  if (toolName === "gpedit") {
    // Keep GPEDIT's established probe build inputs; resources-only still needs only the resource project.
    return [RESOURCES_PROJECT, ...(steps.some((step) => step !== "resources") ? [CAPTURE_PROJECT] : [])];
  }

  if (toolName === "secpol" || toolName === "taskschd") {
    return [
      ...(steps.includes("resources") ? [RESOURCES_PROJECT] : []),
      ...(steps.some((step) => step !== "resources") ? [CAPTURE_PROJECT] : []),
    ];
  }

  return [RESOURCES_PROJECT];
}

function main() {
  const options = parseArgs(process.argv.slice(2));
  if (options.help) {
    printHelp();
    return 0;
  }

  const tool = TOOLS[options.tool];
  if (options.list) {
    console.log(tool.steps.join("\n"));
    for (const step of tool.optionalSteps ?? []) {
      console.log(`${step} (explicit only)`);
    }
    return 0;
  }

  if (process.platform !== "win32") {
    throw new Error("the oracle needs the classic Windows tools and runs only on Windows");
  }

  const steps = options.only ?? tool.steps;
  const platform = hostPlatform();
  const record = { script: SCRIPT, tool: options.tool, startedAt: new Date().toISOString(), platform, steps: [], result: "running" };
  const results = [];
  const finishRun = (exitCode) => finish(record, results, exitCode, tool.runRecord);
  let regeditCaptureStarted = false;

  if (!options.skipBuild) {
    for (const project of projectsForSteps(options.tool, steps)) {
      const build = dotnetBuild(project, platform);
      results.push(build);
      if (build.status !== 0) {
        return finishRun(1);
      }
    }
  }

  const resourcesExe = toolPath(RESOURCES_PROJECT, "net10.0-windows", "Bwc.Oracle.Resources");
  const captureExe = toolPath(CAPTURE_PROJECT, "net10.0-windows10.0.26100.0", "Bwc.Oracle.Capture");

  for (const step of steps) {
    if (step === "resources") {
      const toolArgs = options.tool === "regedit" ? [] : ["--tool", options.tool];
      const outcome = run(resourcesExe, [...toolArgs, "--out", tool.resourcesOut], "resources");
      results.push(outcome);
      if (outcome.status !== 0) {
        return finishRun(1);
      }
      continue;
    }

    if (options.tool === "gpedit") {
      // The command is written in the capture tool. It needs administrator rights, so it is run by hand.
      const outcome = run(captureExe, ["gpedit", step], `capture gpedit ${step}`);
      results.push(outcome);
      if (outcome.status !== 0) {
        console.error(`oracle: step '${step}' failed with status ${outcome.status}`);
      }
      continue;
    }

    if (options.tool === "taskschd") {
      const outcome = run(captureExe, ["taskschd", step], `capture taskschd ${step}`);
      results.push(outcome);
      if (outcome.status !== 0) {
        console.error(`oracle: step '${step}' failed with status ${outcome.status}`);
      }
      continue;
    }

    if (options.tool === "secpol") {
      const secpolArgs = step === "fixture"
        ? ["secpol", "fixture-e2e"]
        : step === "properties"
          ? ["secpol", "properties", options.family, options.row]
          : step === "properties-batch"
            ? ["secpol", "properties-batch", ...(options.allowElevatedReader ? ["--allow-elevated-reader"] : [])]
            : step === "inventory"
              ? ["secpol", "inventory", ...(options.skip !== null ? ["--skip", options.skip] : [])]
              : ["secpol", step];
      const outcome = run(captureExe, secpolArgs, `capture secpol ${step}`);
      results.push(outcome);
      if (outcome.status !== 0) {
        console.error(`oracle: step '${step}' failed with status ${outcome.status}`);
      }
      continue;
    }

    // --allow-dpi lets the captures run on a desktop that is not at 100 percent. The tool records the DPI
    // in every output, so a non-96 value is visible in the data rather than hidden.
    const outcome = run(captureExe, [step, "--allow-dpi"], step === CLEANUP ? CLEANUP : `capture ${step}`);
    results.push(outcome);
    if (options.tool === "regedit" && step !== CLEANUP && outcome.status === REFUSED) {
      // A backup of an earlier capture is there. The cleanup would restore it over the settings of today, so it runs
      // by itself only when a capture of this run left it.
      console.error(`oracle: step '${step}' was refused and changed nothing. The steps after it are skipped.`);
      break;
    }
    if (options.tool === "regedit" && step !== CLEANUP && !outcome.error) {
      regeditCaptureStarted = true;
    }
    if (outcome.status !== 0) {
      // Keep going: a failed capture does not stop the others, and the cleanup below still runs.
      console.error(`oracle: step '${step}' failed with status ${outcome.status}`);
    }
  }

  if (options.tool === "regedit" && regeditCaptureStarted) {
    const cleanup = run(captureExe, [CLEANUP], CLEANUP);
    results.push(cleanup);
  }

  const failed = results.filter((r) => r.status !== 0);
  return finishRun(failed.length === 0 ? 0 : 1);
}

function finish(record, results, exitCode, runRecord) {
  record.steps = results;
  record.finishedAt = new Date().toISOString();
  record.result = exitCode === 0 ? "pass" : "fail";
  fs.mkdirSync(path.dirname(runRecord), { recursive: true });
  fs.writeFileSync(runRecord, `${JSON.stringify(record, null, 2)}\n`, "utf8");
  console.log(`oracle: ${record.result}; run record at ${runRecord}`);
  for (const r of results) {
    console.log(`  ${r.status === 0 ? "ok  " : "FAIL"} ${r.label} (${r.seconds}s${r.error ? `, ${r.error}` : ""})`);
  }
  return exitCode;
}

try {
  process.exitCode = main();
} catch (error) {
  console.error(`oracle: ${error.message}`);
  process.exitCode = 1;
}
