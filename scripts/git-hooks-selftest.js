#!/usr/bin/env node
/**
 * Runs the hook installer, the commit-msg hook and the co-author range check in temporary repositories.
 * It never reads or writes the configuration of this checkout. docs/failure-modes/quality-gate.md (HK-1 to HK-6)
 * lists the cases.
 */
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

const SCRIPTS = path.dirname(fileURLToPath(import.meta.url));
const HOOKS = path.join(path.dirname(SCRIPTS), ".githooks");
const AGENT = "Co-Authored-By: Claude <noreply@anthropic.com>";

const failures = [];
let cases = 0;
function check(name, condition, detail) {
  cases += 1;
  if (!condition) failures.push(`${name}: ${detail}`);
}

// A gate that git itself started (a hook) has GIT_DIR set, and git would then use that repository.
function cleanEnvironment(extra = {}) {
  const kept = Object.entries(process.env).filter(([name]) => !/^(GIT_.*|CI)$/i.test(name));
  // git takes this name on Windows too. The settings of the user must not reach the cases.
  return { ...Object.fromEntries(kept), GIT_CONFIG_GLOBAL: "/dev/null", GIT_CONFIG_NOSYSTEM: "1", ...extra };
}

function run(command, args, cwd, env = cleanEnvironment()) {
  const result = spawnSync(command, args, { cwd, env, encoding: "utf8", windowsHide: true, timeout: 60_000 });
  if (result.error) {
    throw result.error;
  }
  return { status: result.status, output: `${result.stdout}${result.stderr}`.trim() };
}

function git(cwd, ...args) {
  const result = run("git", args, cwd);
  if (result.status !== 0) {
    throw new Error(`git ${args.join(" ")} exited ${result.status}: ${result.output}`);
  }
  return result.output;
}

function withRepository(action) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "bwc-hooks-selftest-"));
  try {
    git(root, "init", "--quiet");
    git(root, "config", "user.name", "Self Test");
    git(root, "config", "user.email", "selftest@example.invalid");
    fs.mkdirSync(path.join(root, ".githooks"));
    return action(root);
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
}

const hooksPath = (root) => run("git", ["config", "--local", "--get", "core.hooksPath"], root).output;

function installerCases() {
  const install = (root, env) => run(process.execPath, [path.join(SCRIPTS, "install-git-hooks.js")], root, env);
  withRepository((root) => {
    const result = install(root);
    check(
      "an unset core.hooksPath is set to the repository hooks",
      result.status === 0 && result.output === "" && hooksPath(root) === ".githooks",
      `${hooksPath(root)}: ${result.output}`,
    );
  });
  // git reports the real folder, and the temp folder of a user can be a short path.
  const forms = {
    "the absolute path": (folder) => folder,
    "the absolute path in upper case": (folder) => folder.toUpperCase(),
    "the absolute path with / and a separator at the end": (folder) => `${folder.replaceAll("\\", "/")}/`,
  };
  for (const [name, form] of Object.entries(forms)) {
    withRepository((root) => {
      git(root, "config", "core.hooksPath", form(path.join(root, ".githooks")));
      const result = install(root);
      check(
        `${name} of the repository hooks counts as active and becomes the relative form`,
        result.status === 0 && result.output === "" && hooksPath(root) === ".githooks",
        `${hooksPath(root)}: ${result.output}`,
      );
    });
  }
  withRepository((root) => {
    const other = path.join(root, "my-hooks");
    git(root, "config", "core.hooksPath", other);
    const result = install(root);
    check(
      "another core.hooksPath stays, and the script says that the repository hooks are not active",
      result.status === 0 && result.output.includes("not active") && hooksPath(root) === other,
      `${hooksPath(root)}: ${result.output}`,
    );
  });
  withRepository((root) => {
    const result = install(root, cleanEnvironment({ CI: "true" }));
    check("nothing changes on a CI machine", result.status === 0 && result.output === "" && hooksPath(root) === "", hooksPath(root));
  });
}

function coauthorCases() {
  const checkRange = (root, range) =>
    run(process.execPath, [path.join(SCRIPTS, "strip-coauthor-trailers.js"), "--check-range", range], root);
  withRepository((root) => {
    git(root, "commit", "--quiet", "--allow-empty", "--no-verify", "-m", "first");
    const first = git(root, "rev-parse", "HEAD");
    git(root, "config", "core.hooksPath", HOOKS);
    git(root, "commit", "--quiet", "--allow-empty", "-m", `second\n\n${AGENT}\nCo-authored-by: Ada <!ada@example.com>`);
    const stored = git(root, "log", "-1", "--format=%B");
    check(
      "the commit-msg hook removes an agent and keeps a person who is marked",
      !stored.includes("anthropic") && stored.includes("Co-authored-by: Ada <ada@example.com>"),
      stored,
    );
    const clean = checkRange(root, `${first}..HEAD`);
    check(
      "the range check passes on clean commits and says how many it read",
      clean.status === 0 && /\b1 commit\b/.test(clean.output),
      clean.output,
    );

    git(root, "commit", "--quiet", "--allow-empty", "--no-verify", "-m", `third\n\n${AGENT}`);
    const third = git(root, "rev-parse", "HEAD");
    const hit = checkRange(root, `${first}..HEAD`);
    check("the range check fails on a commit made without the hook, and names it", hit.status === 1 && hit.output.includes(third), hit.output);
    const unknown = checkRange(root, "0000000000000000000000000000000000000000..HEAD");
    check("an unknown base commit is an error, not a pass", unknown.status === 1, `exit ${unknown.status}: ${unknown.output}`);
  });
}

function main() {
  installerCases();
  coauthorCases();
  for (const failure of failures) {
    console.error(`FAIL ${failure}`);
  }
  if (failures.length > 0) {
    console.error(`git-hooks: self-test failed (${failures.length} of ${cases} cases)`);
    return 1;
  }
  console.log(`git-hooks: self-test passed (${cases} cases)`);
  return 0;
}

process.exitCode = main();
