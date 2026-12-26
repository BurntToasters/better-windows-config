#!/usr/bin/env node
// Builds the security policy assemblies and runs the check scripts of scripts/e2e on them.
// docs/failure-modes/quality-gate.md (SC-1 to SC-7) lists the failure cases.
import { spawnSync } from "node:child_process";
import { createHash } from "node:crypto";
import { mkdirSync, readFileSync, writeFileSync } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const RESULT_FILE = path.join(ROOT, "artifacts", "e2e", "secpol-checks", "result.json");
const PROJECT = "src/Bwc.SecurityPolicy/Bwc.SecurityPolicy.csproj";
const PLATFORM = process.arch === "arm64" ? "ARM64" : "x64";
const MIN_DOTNET = 10;
const CHECK_TIMEOUT_MS = 5 * 60 * 1000;

// The E2E flavor has the constructors that take a sandbox. The ship flavor is what users run, so the checks that only
// read this computer use it.
const CHECKS = [
  { script: "template", flavor: "ship", assembly: "Bwc.Gpo.dll" },
  { script: "advanced-audit-store", flavor: "ship", assembly: "Bwc.Gpo.dll" },
  { script: "account-policy-template", flavor: "E2E", assembly: "Bwc.SecurityPolicy.dll" },
  { script: "basic-audit-template", flavor: "E2E", assembly: "Bwc.SecurityPolicy.dll" },
  { script: "advanced-audit-provider", flavor: "E2E", assembly: "Bwc.SecurityPolicy.dll" },
  { script: "user-rights-provider", flavor: "E2E", assembly: "Bwc.SecurityPolicy.dll", args: ["-Mode", "Sandbox"] },
  { script: "user-rights-provider", flavor: "ship", assembly: "Bwc.SecurityPolicy.dll", args: ["-Mode", "NativeReadOnly"] },
  { script: "security-options", flavor: "ship", assembly: "Bwc.SecurityPolicy.dll", args: ["-Architecture", PLATFORM] },
  { script: "account-policy-reader", flavor: "ship", assembly: "Bwc.SecurityPolicy.dll" },
  { script: "firewall-e2e-no-write", flavor: "E2E", assembly: "Bwc.SecurityPolicy.dll" },
  { script: "firewall", flavor: "ship", assembly: "Bwc.SecurityPolicy.dll", e2eAssembly: true },
];

const USAGE = `Usage: node scripts/secpol-checks.js [--help]

Builds Bwc.SecurityPolicy (Release, ship and E2E) and runs the security policy check scripts of
scripts/e2e on it. They write only below artifacts/e2e, read the policy of this computer, and need
no administrator rights. Needs PowerShell 7.6 or later, which runs on .NET ${MIN_DOTNET}.

The result is ${path.relative(ROOT, RESULT_FILE).split(path.sep).join("/")}.
Exit codes: 0 every check passed, 1 a check or the build failed, 2 usage error.`;

function run(command, args, timeout) {
  return spawnSync(command, args, { cwd: ROOT, encoding: "utf8", windowsHide: true, timeout, maxBuffer: 64 * 1024 * 1024 });
}

function requirePowerShell() {
  const probe = run("pwsh", ["-NoProfile", "-NonInteractive", "-Command", "[Environment]::Version.Major; $PSVersionTable.PSVersion.ToString()"], 60_000);
  const [major, version] = String(probe.stdout ?? "").trim().split(/\r?\n/);
  if (probe.error || probe.status !== 0 || !(Number(major) >= MIN_DOTNET)) {
    const found = version ? `PowerShell ${version} runs on .NET ${major}` : "pwsh was not found";
    throw new Error(`${found}. These checks load .NET ${MIN_DOTNET} assemblies, so they need PowerShell 7.6 or later.`);
  }
  return version;
}

function build(flavor) {
  const result = run("dotnet", ["build", PROJECT, "-c", "Release", `-p:Platform=${PLATFORM}`, `-p:BwcFlavor=${flavor}`, "--nologo"]);
  if (result.error || result.status !== 0) {
    throw new Error(`the ${flavor} build failed (exit ${result.status}).\n${result.error?.message ?? result.stdout}`);
  }
}

function assemblyPath(check) {
  const project = path.basename(check.assembly, ".dll");
  return path.join(ROOT, "src", project, "bin", check.flavor, PLATFORM, "Release", "net10.0-windows", check.assembly);
}

// Returns the problems of one run. An exit code of 0 alone proves nothing.
function judge(result, artifact, sha256) {
  const problems = [];
  if (result.error || result.status !== 0) {
    problems.push(result.error ? result.error.message : `exit code ${result.status}`);
  }
  if (artifact === null) {
    return [...problems, "no result file"];
  }
  if (artifact.outcome !== "passed") {
    problems.push(`outcome ${artifact.outcome}`);
  }
  problems.push(...(artifact.failures ?? []));
  if (!(artifact.comparisons?.length > 0)) {
    problems.push("no comparison was made");
  }
  if (artifact.assembly?.sha256?.toLowerCase() !== sha256) {
    problems.push("the result is about another build of the assembly");
  }
  return problems;
}

function runCheck(check) {
  const assembly = assemblyPath(check);
  const sha256 = createHash("sha256").update(readFileSync(assembly)).digest("hex");
  const script = `scripts/e2e/check-secpol-${check.script}.ps1`;
  const e2eAssembly = check.e2eAssembly ? ["-E2EAssemblyPath", assemblyPath({ ...check, flavor: "E2E" })] : [];
  const result = run(
    "pwsh",
    ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, "-AssemblyPath", assembly, ...e2eAssembly, ...(check.args ?? [])],
    CHECK_TIMEOUT_MS,
  );
  const output = `${result.stdout ?? ""}${result.stderr ?? ""}`;
  const artifactPath = /^Artifact: (.+\.json)\s*$/m.exec(output)?.[1] ?? null;
  const artifact = artifactPath === null ? null : JSON.parse(readFileSync(artifactPath, "utf8"));
  const problems = judge(result, artifact, sha256);
  const name = [check.script, check.flavor, ...(check.args ?? [])].join(" ");
  console.log(`${problems.length === 0 ? "PASS" : "FAIL"} ${name} (${artifact?.comparisons?.length ?? 0} comparisons)`);
  for (const problem of problems) {
    console.log(`  ${problem}`);
  }
  if (problems.length > 0 && artifact === null) {
    console.log(output.trimEnd());
  }
  return {
    name,
    script,
    flavor: check.flavor,
    assembly: path.relative(ROOT, assembly).split(path.sep).join("/"),
    sha256,
    comparisons: artifact?.comparisons?.length ?? 0,
    artifact: artifactPath === null ? null : path.relative(ROOT, artifactPath).split(path.sep).join("/"),
    problems,
  };
}

function main(argv) {
  if (argv.includes("--help") || argv.includes("-h")) {
    console.log(USAGE);
    return 0;
  }
  if (argv.length > 0) {
    console.error(`secpol-checks: unknown argument ${argv[0]}\n${USAGE}`);
    return 2;
  }

  const powershell = requirePowerShell();
  for (const flavor of ["ship", "E2E"]) {
    build(flavor);
  }
  const checks = CHECKS.map(runCheck);
  const failed = checks.filter((check) => check.problems.length > 0).length;
  mkdirSync(path.dirname(RESULT_FILE), { recursive: true });
  const result = { schemaVersion: 1, finishedUtc: new Date().toISOString(), powershell, platform: PLATFORM, failed, checks };
  writeFileSync(RESULT_FILE, `${JSON.stringify(result, null, 2)}\n`);
  console.log(`secpol-checks: ${checks.length - failed} of ${checks.length} passed. Result: ${path.relative(ROOT, RESULT_FILE)}`);
  return failed > 0 ? 1 : 0;
}

try {
  process.exitCode = main(process.argv.slice(2));
} catch (error) {
  console.error(`secpol-checks: ${error.message}`);
  process.exitCode = 1;
}
