/**
 * What the scripts that start `dotnet test` share: the environment a test run may inherit, and the reading of its
 * printed result. docs/failure-modes/quality-gate.md (TR-1 to TR-14) lists the cases.
 */
import { existsSync, readFileSync } from "node:fs";

const ANSI_PATTERN = /\x1B\[[0-?]*[ -/]*[@-~]/g;
// Microsoft.Testing.Platform reads options from these names. TESTINGPLATFORM_EXITCODE_IGNORE, for one, makes a run
// with failed tests exit 0. No script needs an inherited one.
const TEST_PLATFORM_PREFIX = "TESTINGPLATFORM_";
const SUMMARY_LINE = /^Test run summary:/;
const SUMMARY_COUNTS = ["total", "failed", "succeeded", "skipped"];

// Variables a shell may have left set that would redirect the test host: the test harness sets its own
// BWC_E2E_* and data root, and NODE_OPTIONS would change how the child processes of a runner start.
const DROPPED_E2E_NAMES = new Set([
  "BWC_PUBLISH_DIR",
  "BWC_DATA_ROOT",
  "BWC_RID",
  "BWC_FLAVOR",
  "BWC_RUN_ID",
  "BWC_RUN_SCOPE",
  "NODE_OPTIONS",
]);
// Developer switches the harness reads on purpose. BWC_E2E_KEEP_DATA=1 keeps a failed run's data folder.
const KEPT_E2E_NAMES = new Set(["BWC_E2E_KEEP_DATA"]);

export function stripAnsi(value) {
  return String(value || "").replace(ANSI_PATTERN, "");
}

/**
 * A copy of `source` for a process that runs or starts tests, without the names `isDropped` accepts (it gets each
 * name in upper case, because Windows names ignore case) and without the options of the test platform. The .NET CLI
 * speaks English, so its summary can be read.
 */
export function testEnvironment(source, isDropped = () => false) {
  const env = {};
  for (const [name, value] of Object.entries(source)) {
    const upper = name.toUpperCase();
    if (!upper.startsWith(TEST_PLATFORM_PREFIX) && !isDropped(upper)) {
      env[name] = value;
    }
  }
  env.DOTNET_CLI_UI_LANGUAGE = "en";
  return env;
}

/** The environment of a test host that drives the apps (the E2E and the installer runs). */
export function e2eHostEnvironment(source) {
  return testEnvironment(
    source,
    (name) => (name.startsWith("BWC_E2E_") && !KEPT_E2E_NAMES.has(name)) || DROPPED_E2E_NAMES.has(name),
  );
}

/** The counts after the last "Test run summary:" line, or null when a count is missing or not readable. */
export function parseTestSummary(output) {
  const lines = stripAnsi(output).split(/\r?\n/);
  const start = lines.findLastIndex((line) => SUMMARY_LINE.test(line));
  if (start < 0) {
    return null;
  }
  const counts = {};
  for (const line of lines.slice(start + 1)) {
    const match = /^\s+([a-z]+):\s*(\d+)\s*$/i.exec(line);
    if (match) {
      counts[match[1].toLowerCase()] ??= Number(match[2]);
    } else if (line.trim().length === 0) {
      break;
    }
  }
  return SUMMARY_COUNTS.every((name) => Number.isSafeInteger(counts[name])) ? counts : null;
}

/** The count on the last "skipped: N" line of the Microsoft.Testing.Platform summary, or of the VSTest one. */
export function parseDotnetSkipped(output) {
  const text = stripAnsi(output);
  const platform = [...text.matchAll(/^\s*skipped:\s*(\d+)\s*$/gim)];
  if (platform.length > 0) {
    return Number(platform[platform.length - 1][1]);
  }
  const vstest = [...text.matchAll(/\bSkipped:\s*(\d+),\s*Total:/gi)];
  return vstest.length > 0 ? Number(vstest[vstest.length - 1][1]) : null;
}

/** The method names on the "skipped <test>" lines. The arguments of a data row and a duration are cut off. */
export function skippedTestNames(output) {
  return stripAnsi(output)
    .split(/\r?\n/)
    .map((line) => /^skipped ([^\s:].*)$/.exec(line)?.[1])
    .filter((name) => name !== undefined)
    .map((name) => name.replace(/\s*\(.*$/, "").trim());
}

/**
 * The entries of an expected-skips file: one <class>.<method> per line, # starts a comment. No file, no entry.
 * "<class>.<method> when <condition>" needs one of `conditions` (scripts/lib/skip-conditions.js). Any other line is an
 * error, because an entry that never counts would go unnoticed.
 */
export function readSkipList(file, conditions = []) {
  if (!existsSync(file)) {
    return [];
  }
  const entries = [];
  for (const [index, line] of readFileSync(file, "utf8").split(/\r?\n/).entries()) {
    const text = line.replace(/#.*$/, "").trim();
    if (text.length === 0) {
      continue;
    }
    const match = /^(\S+)(?:\s+when\s+(\S+))?$/.exec(text);
    const condition = match?.[2] ?? null;
    if (match === null || (condition !== null && !conditions.includes(condition))) {
      const known = conditions.length === 0 ? "No condition can be used in this list." : `Known conditions: ${conditions.join(", ")}.`;
      throw new Error(`${file}:${index + 1}: "${text}" is not <class>.<method> or <class>.<method> when <condition>. ${known}`);
    }
    entries.push({ name: match[1], condition });
  }
  return entries;
}

/**
 * Judges the printed result of a `dotnet test` run that exited 0. The output names only the method of a skipped
 * test, so an entry matches by its last part. `conditions` answers whether the condition of an entry is true here
 * (skipConditions). Each problem is a reason to fail the run.
 */
export function judgeTestOutput(output, expectedSkips = [], conditions = null) {
  const summary = parseTestSummary(output);
  const skippedNames = skippedTestNames(output);
  const methodOf = (entry) => entry.name.slice(entry.name.lastIndexOf(".") + 1);
  const result = {
    problems: [],
    skipped: summary?.skipped ?? null,
    skippedNames,
    // Most computers run a test that has a condition, so that says nothing about the list.
    notSkipped: expectedSkips.filter((entry) => !entry.condition && !skippedNames.includes(methodOf(entry))).map((entry) => entry.name),
  };
  if (summary === null) {
    result.problems.push("dotnet test exited 0 without a readable test run summary");
    return result;
  }
  if (summary.failed > 0) {
    result.problems.push(`dotnet test exited 0 but its summary counts ${summary.failed} failed test(s)`);
  }
  if (summary.succeeded === 0) {
    result.problems.push("no test passed, so the run proves nothing");
  }
  const unlisted = [];
  for (const name of new Set(skippedNames)) {
    const entries = expectedSkips.filter((entry) => methodOf(entry) === name);
    const untrue = [];
    const counts = entries.some((entry) => {
      const answer = entry.condition ? conditions.of(entry.condition) : { holds: true };
      if (!answer.holds) untrue.push(`${entry.condition} is not true here: ${answer.detail}`);
      return answer.holds;
    });
    if (!counts) unlisted.push(untrue.length > 0 ? `${name} (${untrue.join("; ")})` : name);
  }
  if (unlisted.length > 0) {
    result.problems.push(`skipped test(s) not listed in the expected skips: ${unlisted.join(", ")}`);
  }
  if (summary.skipped > skippedNames.length) {
    result.problems.push(`the summary counts ${summary.skipped} skipped test(s) but the output names ${skippedNames.length}`);
  }
  return result;
}
