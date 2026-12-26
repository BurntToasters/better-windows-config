// Shared by the release self-tests: child processes, temporary repositories, fixtures, and the result report. Test code
// only. No release step imports this file.
import { execFileSync, spawnSync } from "node:child_process";
import { createHash } from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

import { EXIT, writeJson } from "./cli.js";
import { parsePackageVersion } from "../sync-version-helpers.js";

export const REPO_ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..");
export const TAURI_KEY_ENV = "TAURI_SIGNING_PRIVATE_KEY";
export const TAURI_PASSWORD_ENV = "TAURI_SIGNING_PRIVATE_KEY_PASSWORD";
const RELEASE_ENV_NAMES = [
  TAURI_KEY_ENV,
  TAURI_PASSWORD_ENV,
  "GH_REPO",
  "GH_REPO_OWNER",
  "GH_REPO_NAME",
  "RELEASE_DOWNLOAD_BASE_URL",
  "SKIP_WIN_CODESIGN",
  "FORCE_UPLOAD",
  "SKIP_RELEASE_MIRROR",
  "ALLOW_ASSET_REPLACE",
  "SKIP_E2E",
];
const GATE_PATH = path.join("artifacts", "gate", "result.json");

/**
 * The caller's environment minus the release secrets, overrides, and repository names, so a .env or shell setting
 * cannot change a case. Each case then adds exactly what it sets.
 */
export function childEnv(extra = {}, remove = []) {
  const env = { ...process.env };
  for (const name of RELEASE_ENV_NAMES) delete env[name];
  // Windows variable names ignore case, so a second PATH must replace the inherited Path and not sit beside it.
  for (const name of Object.keys(extra)) {
    for (const known of Object.keys(env)) if (known.toLowerCase() === name.toLowerCase()) delete env[known];
  }
  Object.assign(env, extra);
  for (const name of remove) delete env[name];
  return env;
}

export function run(script, args, { cwd = REPO_ROOT, env, remove } = {}) {
  const result = spawnSync(process.execPath, [path.join(REPO_ROOT, script), ...args], {
    cwd,
    encoding: "utf8",
    windowsHide: true,
    stdio: ["ignore", "pipe", "pipe"],
    env: childEnv(env, remove),
  });
  return {
    status: result.status,
    stdout: result.stdout ?? "",
    stderr: result.stderr ?? "",
    error: result.error ? String(result.error.message) : null,
  };
}

export function sha256(bytes) {
  return createHash("sha256").update(bytes).digest("hex");
}

export function write(filePath, value) {
  fs.mkdirSync(path.dirname(filePath), { recursive: true });
  fs.writeFileSync(filePath, value);
}

export function expectRefusal(name, result, reasons, cases) {
  const matched = reasons.filter((reason) => result.stderr.includes(`[${reason}]`));
  const pass = result.status !== 0 && matched.length > 0;
  cases.push({
    name,
    pass,
    exitCode: result.status,
    expectedReasons: reasons,
    matchedReasons: matched,
    detail: result.stderr.split(/\r?\n/).filter(Boolean).slice(0, 4).join(" | "),
  });
  return pass;
}

export function expectPass(name, result, cases, detail = "") {
  const pass = result.status === 0;
  cases.push({
    name,
    pass,
    exitCode: result.status,
    detail: pass ? detail : `${result.stderr.split(/\r?\n/).filter(Boolean).slice(0, 4).join(" | ")}`,
  });
  return pass;
}

export function expectCheck(name, pass, detail, cases) {
  cases.push({ name, pass: Boolean(pass), exitCode: null, detail });
  return Boolean(pass);
}

/** Writes the result file, prints one line for each case, and returns the exit code. */
export function reportCases({ script, name, cases, fatal, started, network, version, resultPath }) {
  const ok = fatal === null && cases.every((entry) => entry.pass);
  const passed = cases.filter((entry) => entry.pass).length;
  writeJson(resultPath, {
    schema: 1,
    tool: script,
    ok,
    network,
    version,
    startedUtc: new Date(started).toISOString(),
    durationMs: Date.now() - started,
    passed,
    failed: cases.length - passed,
    cases,
    fatal,
  });
  for (const entry of cases) {
    const reasons = entry.matchedReasons?.length ? ` (${entry.matchedReasons.join(", ")})` : "";
    console.log(`${entry.pass ? "PASS" : "FAIL"} ${entry.name}${reasons}`);
    if (!entry.pass) {
      console.log(`  exit: ${entry.exitCode ?? "none"}`);
      console.log(`  ${entry.detail}`);
    }
  }
  console.log(`${name}: ${ok ? "PASS" : "FAIL"} (${passed}/${cases.length})`);
  console.log(`  result: ${path.relative(REPO_ROOT, resultPath).split(path.sep).join("/")}`);
  return ok ? EXIT.OK : EXIT.REFUSED;
}

// ---- setup EXE fixtures --------------------------------------------------------------------------

// The requestedExecutionLevel element a ship setup EXE carries (checkSetupManifestLevel reads it as text).
export const SHIP_SETUP_MANIFEST = Buffer.from('<requestedExecutionLevel level="requireAdministrator" uiAccess="false" />\n', "latin1");

/** The bytes of a stand-in setup EXE. Another seed gives other bytes. */
export function setupBytes(seed = 7, length = 4096) {
  return Buffer.concat([SHIP_SETUP_MANIFEST, Buffer.from(Array.from({ length }, (_, index) => (index * 31 + seed) & 0xff))]);
}

/**
 * Writes the build record that build-installer.js leaves beside a setup EXE (the same name, .json). The commit is the
 * HEAD the installer claims to be built from. A field given as undefined is left out.
 */
export function writeSetupRecord(exePath, { rid, version, commit, sha256Value = null, ...fields }) {
  const bytes = fs.readFileSync(exePath);
  const record = {
    schema: 1,
    product: "Better Windows Config",
    version,
    rid,
    flavor: "ship",
    pass: true,
    commit,
    clean: true,
    signed: true,
    size: bytes.length,
    sha256: sha256Value ?? sha256(bytes),
    ...fields,
  };
  const recordPath = exePath.replace(/\.exe$/i, ".json");
  write(recordPath, `${JSON.stringify(record, null, 2)}\n`);
  return recordPath;
}

// ---- temporary repositories ----------------------------------------------------------------------

export function git(root, args) {
  return execFileSync("git", args, { cwd: root, encoding: "utf8", stdio: ["ignore", "pipe", "pipe"] }).trimEnd();
}

export function commitAll(root, message) {
  git(root, ["add", "-A"]);
  git(root, ["-c", "user.name=BWC Selftest", "-c", "user.email=selftest@example.invalid", "commit", "-q", "-m", message]);
  return git(root, ["rev-parse", "HEAD"]);
}

/** A C# string literal that holds exactly the given text (the form TrustedKeys.cs uses). */
function csLiteral(text) {
  const escaped = text
    .replace(/\\/g, "\\\\")
    .replace(/"/g, '\\"')
    .replace(/\r/g, "\\r")
    .replace(/\n/g, "\\n");
  return `"${escaped}"`;
}

/** Writes a TrustedKeys.cs that embeds the given keys (or the placeholder list) under a temporary root. */
export function writeTrustedKeys(root, { placeholder = false, embedded = [] } = {}) {
  const constants = embedded.map((text, index) => `    private const string Key${index} = ${csLiteral(text)};`);
  const list = embedded.map((_, index) => `Key${index}`).join(", ");
  write(
    path.join(root, "src", "Bwc.Update", "Signing", "TrustedKeys.cs"),
    [
      "namespace Bwc.Update;",
      "",
      "public static class TrustedKeys",
      "{",
      `    public const bool IsPlaceholder = ${placeholder ? "true" : "false"};`,
      ...constants,
      `    public static readonly IReadOnlyList<string> Embedded = [${list}];`,
      "}",
      "",
    ].join("\n"),
  );
  return root;
}

/** Writes the minimal repository the release tooling reads. TrustedKeys.cs embeds the given keys. */
export function writeRepository(root, { placeholder = false, embedded = [], version }) {
  write(path.join(root, "package.json"), `${JSON.stringify({ name: "release-selftest", version }, null, 2)}\n`);
  write(
    path.join(root, "Directory.Build.props"),
    `<Project>\n  <PropertyGroup>\n    <Version>${version}</Version>\n    <FileVersion>${parsePackageVersion(version).fileVersion}</FileVersion>\n  </PropertyGroup>\n</Project>\n`,
  );
  write(
    path.join(root, "CHANGELOG.md"),
    [
      "# ⬇️ Downloads",
      "",
      `[x64](https://github.com/example/bwc/releases/download/v${version}/BetterWindowsConfig-${version}-win-x64-setup.exe)`,
      "",
      `## Changes in \`v${version}:\``,
      "",
      "- **Testing:** Release tooling self-test.",
      "",
    ].join("\n"),
  );
  write(path.join(root, ".gitignore"), "artifacts/\n");
  writeTrustedKeys(root, { placeholder, embedded });
}

/** A committed repository for one version, on the branch a release of that version needs. Returns its HEAD. */
export function createRepository(root, { version, embedded = [], placeholder = false, branch = "experimental" }) {
  fs.mkdirSync(root, { recursive: true });
  git(root, ["init", "-q", "-b", branch]);
  writeRepository(root, { version, embedded, placeholder });
  return commitAll(root, "selftest fixture");
}

// ---- quality gate results ------------------------------------------------------------------------

/** The result of one e2e step of a full gate, shaped like a test-all.js step entry. */
function e2eGateStep(name, rid, flavor) {
  return {
    name,
    rid,
    pass: true,
    exitCode: 0,
    e2eResult: { path: `artifacts/e2e/result-${rid}-${flavor}.json`, exists: true, pass: true, passed: 4, failed: 0, total: 4, error: null },
  };
}

/** The release gate step of a full gate. test-all.js runs it last, after the steps of every rid, and it belongs to no rid. */
export function releaseGateStep(overrides = {}) {
  return { name: "test-policy-release-gate", rid: null, pass: true, exitCode: 0, e2eResult: null, ...overrides };
}

/** The rids and steps a full `test-all.js --rid all` records: a shared step, both e2e steps per rid, then the release gate step. */
export function fullGateRids(rids = ["win-arm64", "win-x64"]) {
  return {
    rids: rids.map((rid) => ({ rid, platform: "windows", status: "pass", steps: ["e2e-ship", "e2e-flavor"] })),
    steps: [
      { name: "validate", rid: null, pass: true, exitCode: 0, e2eResult: null },
      ...rids.flatMap((rid) => [e2eGateStep("e2e-ship", rid, "ship"), e2eGateStep("e2e-flavor", rid, "e2e")]),
      releaseGateStep(),
    ],
  };
}

/**
 * Writes artifacts/gate/result.json, or the given file. Fields not given describe a passing full gate for both rids
 * on HEAD.
 */
export function writeGate(root, fields = {}, file = GATE_PATH) {
  const head = git(root, ["rev-parse", "HEAD"]);
  writeJson(path.join(root, file), {
    schema: 1,
    rid: "all",
    quick: false,
    pass: true,
    git: {
      commit: head,
      dirty: false,
      start: { commit: head, clean: true },
      end: { commit: head, clean: true },
    },
    ...fullGateRids(),
    ...fields,
  });
}

// ---- a GitHub stand-in ---------------------------------------------------------------------------

/**
 * Puts a stand-in gh.exe in a folder: a copy of node that loads fake-gh.cjs before anything else. The returned env has a
 * PATH with only that folder and git, and an empty gh config folder, so the real gh cannot start and has no login. The
 * GitHub state is a JSON file that a case reads and edits.
 */
export function createFakeGitHub(folder) {
  const bin = path.join(folder, "bin");
  const statePath = path.join(folder, "state.json");
  fs.mkdirSync(bin, { recursive: true });
  fs.mkdirSync(path.join(folder, "gh-config"), { recursive: true });
  fs.copyFileSync(process.execPath, path.join(bin, "gh.exe"));
  const gitFolder = String(process.env.PATH ?? process.env.Path ?? "")
    .split(path.delimiter)
    .find((entry) => entry && fs.existsSync(path.join(entry, "git.exe")));
  if (!gitFolder) throw new Error("git.exe was not found on PATH");
  const preload = path.join(REPO_ROOT, "scripts", "lib", "fake-gh.cjs").split(path.sep).join("/");
  const env = {
    PATH: [bin, gitFolder].join(path.delimiter),
    NODE_OPTIONS: `--require "${preload}"`,
    BWC_FAKE_GH_STATE: statePath,
    GH_CONFIG_DIR: path.join(folder, "gh-config"),
  };
  const read = () => JSON.parse(fs.readFileSync(statePath, "utf8"));
  const reset = (state = {}) =>
    writeJson(statePath, { nextId: 100, releases: [], refs: [], tags: {}, tagOnPublish: "target", calls: [], ...state });
  reset();
  const probe = spawnSync("gh", ["probe"], { env: childEnv(env), encoding: "utf8", windowsHide: true });
  if (probe.status !== 0 || !probe.stdout.startsWith("fake-gh")) {
    throw new Error("the gh stand-in did not start, so no draft, verify, or publish case may run");
  }
  return { env, read, reset, update: (change) => { const state = read(); change(state); writeJson(statePath, state); } };
}
