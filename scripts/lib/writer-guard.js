/**
 * The frame of the writer guards (check-registry-writer.js, check-policy-writer.js, check-scm-writer.js,
 * check-task-writer.js): the options, the walk over the source files, the allowlists, and the checks that a guard
 * still guards something. Each guard keeps its own rules. The failure cases are SG-1 to SG-11 in
 * docs/failure-modes/quality-gate.md.
 */

import { spawnSync } from "node:child_process";
import { mkdirSync, mkdtempSync, readdirSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import { runCheckScript } from "./check-script.js";

// tools/ and scripts/ hold PowerShell and Node helpers that can write without a C# file, so they are scanned too.
const SCANNED_ROOTS = ["src", "tests", "tools", "scripts"];
const SKIPPED_DIRECTORIES = new Set(["bin", "obj", "node_modules", ".git"]);
const SCRIPT_KINDS = new Map([
  [".ps1", "ps1"],
  [".psm1", "ps1"],
  [".js", "js"],
  [".mjs", "js"],
  [".cjs", "js"],
  [".cmd", "bat"],
  [".bat", "bat"],
]);

/** The files that may do what a guard forbids. Each entry gives its reason. */
export class Allowlist {
  #entries;
  #used = new Set();

  /** entries: a Map or a list of [file, reason]. A file that ends in /** covers a folder. */
  constructor(name, entries) {
    this.name = name;
    this.#entries = new Map(entries);
  }

  /** True when an entry covers the file. Ask only for a hit, because a yes counts as a use of the entry. */
  exempts(file) {
    for (const entry of this.#entries.keys()) {
      if (entry.endsWith("/**") ? file.startsWith(entry.slice(0, -2)) : file === entry) {
        this.#used.add(entry);
        return true;
      }
    }
    return false;
  }

  /** The entries that exempted nothing. A folder entry is a decision about the folder, so a file in it is enough. */
  unused(files) {
    return [...this.#entries.keys()].filter(
      (entry) =>
        !this.#used.has(entry) && !(entry.endsWith("/**") && files.some((file) => file.startsWith(entry.slice(0, -2)))),
    );
  }
}

/** "ps1", "js" or "bat" for a script, undefined for any other file. */
export function scriptKind(file) {
  return SCRIPT_KINDS.get(path.extname(file).toLowerCase());
}

export function isNativeMethods(file) {
  return path.posix.basename(file).toLowerCase() === "nativemethods.txt";
}

function sourceFiles(root) {
  const files = [];
  const walk = (directory) => {
    for (const entry of readdirSync(directory, { withFileTypes: true })) {
      const fullPath = path.join(directory, entry.name);
      if (entry.isDirectory()) {
        if (!SKIPPED_DIRECTORIES.has(entry.name)) {
          walk(fullPath);
        }
      } else if (entry.isFile()) {
        const file = path.relative(root, fullPath).split(path.sep).join("/");
        if (file.toLowerCase().endsWith(".cs") || isNativeMethods(file) || scriptKind(file) !== undefined) {
          files.push(file);
        }
      }
    }
  };
  for (const scanned of SCANNED_ROOTS) {
    try {
      walk(path.join(root, scanned));
    } catch (error) {
      if (error.code !== "ENOENT") {
        throw error;
      }
    }
  }
  return files.sort();
}

export const GUARD_OPTIONS_HELP = `Options:
  --root <repo>   Repository root to scan (default: the script's parent folder)
  --complete      With --root: also fail when a named writer file is missing or an allowlist entry exempts nothing.
                  Without --root this is always checked.
  --self-test     Scan temporary trees with one violation of each rule and with files that must pass, and require
                  exactly the expected result
  --help          Show this help
`;

/**
 * Runs a guard and returns its exit code: 0 pass, 1 violation or a guard that proves nothing, 2 usage error.
 *
 * guard: { name, usage, repoRoot, writers, allowlists, scanFile, selfTest, passed }
 *   writers     the files that the guard exempts by name. Each must be among the scanned files.
 *   scanFile    (root, file, report). report(line, rule, detail) records a violation.
 *   passed      what a pass says, for example "no registry write outside the registry writer".
 */
export function runGuard(guard) {
  return runCheckScript({
    name: guard.name,
    usage: guard.usage,
    defaultRoot: guard.repoRoot,
    flags: ["complete"],
    selfTest: guard.selfTest,
    run: (options) => scanTree(guard, options.root, options.complete || !options.rootGiven),
  });
}

function scanTree(guard, root, complete) {
  const files = sourceFiles(root);
  const problems = [];
  for (const file of files) {
    const found = new Set();
    guard.scanFile(root, file, (line, rule, detail) => found.add(`${file}:${line}: ${rule}: ${detail}`));
    problems.push(...found);
  }
  const violations = problems.length;
  if (files.length === 0) {
    problems.push(`no source file found under ${root}, so the check would prove nothing`);
  } else if (complete) {
    for (const writer of guard.writers.filter((name) => !files.includes(name))) {
      problems.push(`${writer}: writer-missing: the guard exempts this file by name, but it is not in the tree`);
    }
    for (const list of guard.allowlists) {
      for (const entry of list.unused(files)) {
        problems.push(`${entry}: unused-allowlist-entry: ${list.name} exempts nothing here. Remove the entry.`);
      }
    }
  }
  if (problems.length > 0) {
    console.error(problems.join("\n"));
    console.error(`${guard.name}: ${violations} violation(s), ${problems.length - violations} other problem(s), ${files.length} file(s) scanned.`);
    return 1;
  }
  console.log(`${guard.name}: ${guard.passed} (${files.length} files scanned).`);
  return 0;
}

export function writeFixture(root, file, lines) {
  const filePath = path.join(root, ...file.split("/"));
  mkdirSync(path.dirname(filePath), { recursive: true });
  writeFileSync(filePath, lines.join("\n") + "\n", "utf8");
}

/** Runs a guard over a temporary tree of { file: lines } and returns { status, output }. */
export function scanFixtures(scriptPath, files, extraArgs = []) {
  const root = mkdtempSync(path.join(tmpdir(), "bwc-writer-guard-"));
  try {
    for (const [file, lines] of Object.entries(files)) {
      writeFixture(root, file, lines);
    }
    const run = spawnSync(process.execPath, [scriptPath, "--root", root, ...extraArgs], { encoding: "utf8" });
    return { status: run.status, output: `${run.stdout ?? ""}${run.stderr ?? ""}` };
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
}

/** The self-test cases every writer guard shares: an empty tree, a missing writer and an unused entry (SG-1 to SG-4). */
export function testGuardFrame(scriptPath, guard) {
  const clean = { "src/Fixture/Clean.cs": ["internal static class Clean { }"] };
  const cases = [
    { name: "an empty tree", files: {}, args: [], status: 1, expected: ["no source file found"] },
    { name: "a clean tree without --complete", files: clean, args: [], status: 0, expected: ["(1 files scanned)"] },
    {
      name: "a clean tree with --complete",
      files: clean,
      args: ["--complete"],
      status: 1,
      expected: [
        ...guard.writers.map((writer) => `${writer}: writer-missing:`),
        ...guard.allowlists.flatMap((list) => list.unused([]).map((entry) => `${entry}: unused-allowlist-entry: ${list.name}`)),
      ],
    },
  ];
  for (const testCase of cases) {
    const { status, output } = scanFixtures(scriptPath, testCase.files, testCase.args);
    const missing = testCase.expected.filter((text) => !output.includes(text));
    if (status !== testCase.status || missing.length > 0) {
      throw new Error(`${testCase.name}: exit ${status}, expected ${testCase.status}. Missing: ${missing.join(" | ")}\n${output}`);
    }
  }
}
