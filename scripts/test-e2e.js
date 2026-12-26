#!/usr/bin/env node
import { spawn } from "node:child_process";
import { randomBytes } from "node:crypto";
import { existsSync, mkdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { elevationState } from "./elevated-runner/elevation.mjs";
import { summaryLines } from "./e2e-timing-report.js";
import { checkPublishFlavor, formatFlavorReport } from "./flavor-metadata.js";
import { e2eHostEnvironment, parseDotnetSkipped, readSkipList } from "./lib/test-run.js";

const scriptDir = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.resolve(scriptDir, "..");
const artifactsDir = path.join(repoRoot, "artifacts", "e2e");
const dotnetFallback = "C:\\Program Files\\dotnet\\dotnet.exe";
const NOT_RUN_EXIT_CODE = 3;
const MTP_NO_TESTS_EXIT_CODE = 8;
// The ship publish writes the real registry (ShippingWritePolicy), so it only runs tests that are
// neither mutating, e2e-only, nor elevated. A user --filter can narrow this further but never widen it.
const SHIP_FILTER = "TestCategory!=Mutating&TestCategory!=E2EOnly&TestCategory!=Elevated";
// Normal e2e runs skip Elevated tests so they never need an administrator token. Installer tests run
// through scripts/test-installer-e2e.js, which has its own filter (TestCategory=Installer).
const E2E_FILTER = "TestCategory!=Elevated&TestCategory!=Installer";
// A filter that names the Elevated category selects the elevated run. That run needs an elevated
// process, and it is never combined with the exclusion above.
const ELEVATED_SELECTOR = /TestCategory=Elevated(?![A-Za-z0-9_])/;

const usage = `Usage: node scripts/test-e2e.js [options]

Runs the Bwc.E2E test project against a publish folder. The test project always
builds and runs for the host architecture (process.arch). --rid only picks the
app: its publish folder and BWC_RID. An x64 app runs on an ARM64 machine under
emulation, so --rid win-x64 works there. An ARM64 app cannot run on x64 Windows.

Options:
  --rid win-x64|win-arm64   App runtime identifier (default from process.arch)
  --flavor ship|e2e         Publish flavor (default e2e)
  --build                   Run scripts/dotnet-build.js first
  --filter <pattern>        Pass a filter to dotnet test. With --flavor ship the
                            filter is combined with ${SHIP_FILTER}. Otherwise it is
                            combined with ${E2E_FILTER}, unless it names
                            TestCategory=Elevated.
  --self-test                Exercise structured test-result verdicts without dotnet or a publish folder
  --help                    Show this help

Skipped tests: every skipped test (Inconclusive, or NotExecuted in dotnet's summary) must be listed in
tests/Bwc.E2E/expected-skips.<flavor>.txt, one fully qualified name per line, # starts a comment. A missing
file lists nothing. An unlisted skip, or a skip that the run result does not name, exits 1.

Elevated tests: --filter TestCategory=Elevated runs only the tests tagged Elevated.
It needs --flavor e2e and an elevated process. Start it through
scripts/elevated-runner/run.js, not from an elevated shell by hand. A process that is
not elevated, or a run with no Elevated tests, exits ${NOT_RUN_EXIT_CODE} and reports NOT RUN.

Ship flavor: --flavor ship never runs in an elevated process, or one whose elevation cannot be
checked. The ship tools would run with an administrator token against the real registry. Such a run
prints NOT RUN and exits ${NOT_RUN_EXIT_CODE} before any build or test. --flavor e2e stays allowed when elevated,
because its apps are sandboxed.

Environment:
  BWC_PUBLISH_DIR           Override the publish folder (relative to the repo root)
  BWC_E2E_FORCE_ELEVATED=1  Test switch: treat this process as elevated, so --flavor ship refuses. It can
                            only make the script refuse. Nothing makes an elevated process look unelevated.

Output: artifacts/e2e/result-<rid>-<flavor>.json (overwritten by every run), plus
result-<rid>-<flavor>-<runId>.json for this run, and result-<rid>-<flavor>-full.json
when the run has no --filter.
Exit codes: 0 pass, 1 fail, 2 usage error, ${NOT_RUN_EXIT_CODE} not run.
`;

function resultPathFor(rid, flavor) {
  return path.join(artifactsDir, `result-${rid}-${flavor}.json`);
}

function runResultPathFor(rid, flavor, runId) {
  return path.join(artifactsDir, `result-${rid}-${flavor}-${runId}.json`);
}

function parseArgs(argv) {
  const options = {
    rid: undefined,
    flavor: undefined,
    build: false,
    filter: undefined,
    help: false,
    selfTest: false,
  };

  for (let i = 0; i < argv.length; i += 1) {
    const arg = argv[i];
    if (arg === "--help" || arg === "-h") {
      options.help = true;
      continue;
    }

    if (arg === "--build") {
      options.build = true;
      continue;
    }

    if (arg === "--self-test") {
      options.selfTest = true;
      continue;
    }

    if (arg === "--rid" || arg === "--flavor" || arg === "--filter") {
      const value = argv[i + 1];
      if (value === undefined || value.startsWith("--")) {
        throw new Error(`Missing value for ${arg}.`);
      }

      i += 1;
      if (arg === "--rid") {
        options.rid = value;
      } else if (arg === "--flavor") {
        options.flavor = value;
      } else {
        options.filter = value;
      }

      continue;
    }

    throw new Error(`Unknown argument '${arg}'.`);
  }

  return options;
}

// Exercises the run-result outcome contract without starting a build, test host, or GUI process.
function runSelfTest() {
  const failures = [];
  let cases = 0;
  const check = (name, condition, detail) => {
    cases += 1;
    if (!condition) failures.push(`${name}: ${detail}`);
  };
  const remoteSkip = "Bwc.E2E.Remote.RemoteComputerListTests.RemoteComputerList_IsNamedByItsLabel";
  const mixedResult = {
    checks: [
      { id: "gate.acquire", pass: true, notes: "Acquired." },
      { id: "test.RemoteComputerListTests.ImportComputerList_IsNamedByItsLabel.outcome", pass: true, notes: "Passed." },
    ],
    notes: [{ id: "test.RemoteComputerListTests.RemoteComputerList_IsNamedByItsLabel.outcome", text: "Inconclusive: service is stopped" }],
  };
  const mixed = summarizeTestOutcomes(mixedResult);
  check(
    "one passed plus one unexpected skip fails the run",
    mixed.total === 2 && mixed.passed === 1 && mixed.failed === 0 && mixed.skipped === 1 && mixed.unexpectedSkipped === 1 && classifyTestRun(0, mixed) === "fail",
    JSON.stringify(mixed),
  );
  const listed = summarizeTestOutcomes(mixedResult, { expectedSkips: [remoteSkip] });
  check(
    "a skip listed in expected-skips is expected and the run passes",
    listed.unexpectedSkipped === 0 && listed.skippedTests[0]?.expected === true && classifyTestRun(0, listed) === "pass",
    JSON.stringify(listed),
  );
  const parameterized = summarizeTestOutcomes(
    {
      checks: mixedResult.checks,
      notes: [{ id: "test.RemoteComputerListTests.RemoteComputerList_IsNamedByItsLabel (2).outcome", text: "Inconclusive: service is stopped" }],
    },
    { expectedSkips: [remoteSkip] },
  );
  check(
    "a parameterized skip matches its listed method name",
    parameterized.unexpectedSkipped === 0 && classifyTestRun(0, parameterized) === "pass",
    JSON.stringify(parameterized),
  );
  const otherName = summarizeTestOutcomes(mixedResult, { expectedSkips: ["Bwc.E2E.Remote.RemoteComputerListTests.SomeOtherTest"] });
  check(
    "a different listed name does not cover the skip",
    otherName.unexpectedSkipped === 1 && classifyTestRun(0, otherName) === "fail",
    JSON.stringify(otherName),
  );
  const stale = summarizeTestOutcomes({ checks: mixedResult.checks.slice(0, 2), notes: [] }, { expectedSkips: [remoteSkip] });
  check(
    "a listed name that was not skipped is only a note",
    stale.expectedNotSkipped.length === 1 && stale.expectedNotSkipped[0] === remoteSkip && classifyTestRun(0, stale) === "pass",
    JSON.stringify(stale),
  );
  const skipped = summarizeTestOutcomes(
    {
      checks: [{ id: "gate.acquire", pass: true, notes: "Acquired." }],
      notes: [
        { id: "test.RemoteComputerListTests.ImportComputerList_IsNamedByItsLabel.outcome", text: "Inconclusive: service is stopped" },
        { id: "test.RemoteComputerListTests.RemoteComputerList_IsNamedByItsLabel.outcome", text: "Inconclusive: service is stopped" },
      ],
    },
    { expectedSkips: ["Bwc.E2E.Remote.RemoteComputerListTests.ImportComputerList_IsNamedByItsLabel", remoteSkip] },
  );
  check(
    "all skipped and all listed is not run",
    skipped.total === 2 && skipped.passed === 0 && skipped.failed === 0 && skipped.skipped === 2 && classifyTestRun(0, skipped) === "not-run",
    JSON.stringify(skipped),
  );
  const unnamed = summarizeTestOutcomes(mixedResult, { expectedSkips: [remoteSkip], dotnetSkipped: 2 });
  check(
    "a skip that dotnet counts but no run result names fails the run",
    unnamed.unnamedSkipped === 1 && classifyTestRun(0, unnamed) === "fail",
    JSON.stringify(unnamed),
  );
  check(
    "the dotnet skipped count is read from the last test run summary",
    parseDotnetSkipped("  total: 3\n  skipped: 2\n") === 2 &&
      parseDotnetSkipped("Passed!  - Failed: 0, Passed: 3, Skipped: 1, Total: 4") === 1 &&
      parseDotnetSkipped("Build succeeded.") === null,
    "parser disagrees with the summary formats",
  );
  const secpolAll = summarizeTestOutcomes({
    checks: [
      { id: "test.SecpolLiveSaveAppLockerTests.SecpolLiveSave_AppLockerAllowAll.outcome", pass: true, notes: "Passed." },
      { id: "test.RemoteComputerListTests.Elevated_Case.outcome", pass: true, notes: "Passed." },
    ],
    notes: [],
  });
  check(
    "an elevated run passes when every selected SecpolLiveSave test passed",
    runVerdict(0, secpolAll, true) === "pass",
    JSON.stringify(secpolAll),
  );
  const firewallSkip = "Bwc.E2E.Secpol.SecpolLiveSaveFirewallTests.SecpolLiveSave_FirewallInertBlockRule";
  const secpolSkipped = summarizeTestOutcomes(
    {
      checks: [{ id: "test.RemoteComputerListTests.Elevated_Case.outcome", pass: true, notes: "Passed." }],
      notes: [{ id: "test.SecpolLiveSaveFirewallTests.SecpolLiveSave_FirewallInertBlockRule.outcome", text: "Inconclusive: no firewall" }],
    },
    { expectedSkips: [firewallSkip] },
  );
  check(
    "an elevated run is NOT RUN when a selected SecpolLiveSave test is skipped, and only an elevated run is held to that",
    runVerdict(0, secpolSkipped, true) === "not-run" && runVerdict(0, secpolSkipped, false) === "pass",
    JSON.stringify(secpolSkipped),
  );
  const secpolUnlisted = summarizeTestOutcomes({
    checks: [{ id: "test.RemoteComputerListTests.Elevated_Case.outcome", pass: true, notes: "Passed." }],
    notes: [{ id: "test.SecpolLiveSaveFirewallTests.SecpolLiveSave_FirewallInertBlockRule.outcome", text: "Inconclusive: no firewall" }],
  });
  check(
    "an unlisted SecpolLiveSave skip fails an elevated run rather than reporting NOT RUN",
    runVerdict(0, secpolUnlisted, true) === "fail",
    JSON.stringify(secpolUnlisted),
  );
  const zero = summarizeTestOutcomes({ checks: [{ id: "gate.acquire", pass: true, notes: "Acquired." }], notes: [] });
  check(
    "guard-only result is not run",
    zero.total === 0 && zero.passed === 0 && zero.failed === 0 && classifyTestRun(0, zero) === "not-run",
    JSON.stringify(zero),
  );
  const failedOutcomes = summarizeTestOutcomes({
    checks: [
      { id: "test.FirstCase.outcome", pass: true, notes: "Passed." },
      { id: "test.SecondCase.outcome", pass: false, notes: "Failed: assertion." },
    ],
    notes: [],
  });
  check(
    "an actual failed test fails even when another test passed",
    failedOutcomes.total === 2 && failedOutcomes.passed === 1 && failedOutcomes.failed === 1 && classifyTestRun(0, failedOutcomes) === "fail",
    JSON.stringify(failedOutcomes),
  );
  check("a nonzero test process fails even with a passed test", classifyTestRun(1, mixed) === "fail", JSON.stringify(mixed));
  const malformed = summarizeTestOutcomes({
    checks: [{ id: "gate.acquire", pass: true, notes: "Acquired." }],
    notes: [{ id: "test.UnknownCase.outcome", text: "unexpected note" }],
  });
  check("a malformed outcome note fails closed", malformed.failed === 1 && classifyTestRun(0, malformed) === "fail", JSON.stringify(malformed));
  check("a missing result has no passing outcome", classifyTestRun(0, summarizeTestOutcomes(null)) === "not-run", "no run result");
  check(
    "MTP no-tests exit with no run-owned result is not run",
    missingRunResultDisposition(8, false) === "not-run",
    "exit 8 and no run result",
  );
  check(
    "MTP no-tests exit with an unexpected run result fails",
    missingRunResultDisposition(8, true) === "fail",
    "exit 8 and a run-owned result",
  );
  check(
    "ordinary nonzero process without a result remains a failure",
    missingRunResultDisposition(1, false) === "fail",
    "exit 1 and no run result",
  );
  const german = summarizeTestOutcomes(mixedResult, {
    expectedSkips: [remoteSkip],
    dotnetSkipped: parseDotnetSkipped("Testlaufzusammenfassung: Bestanden!\n  gesamt: 2\n  \u00fcbersprungen: 1\n"),
  });
  check(
    "a run that exits 0 without a readable skipped count fails",
    classifyTestRun(0, german) === "fail" && classifyTestRun(0, listed) === "pass",
    JSON.stringify(german),
  );
  check(
    "a run with failed tests (2) and an aborted session (3) of the test platform both exit 1",
    exitCodeFor(runVerdict(2, failedOutcomes, false)) === 1 &&
      exitCodeFor(runVerdict(3, zero, true)) === 1 &&
      exitCodeFor(runVerdict(null, zero, false)) === 1,
    `fail ${exitCodeFor("fail")}`,
  );
  check(
    "only a pass exits 0, and only a run judged NOT RUN exits 3",
    exitCodeFor("pass") === 0 && exitCodeFor("not-run") === NOT_RUN_EXIT_CODE && exitCodeFor("fail") === 1,
    `pass ${exitCodeFor("pass")}, not-run ${exitCodeFor("not-run")}, fail ${exitCodeFor("fail")}`,
  );
  const hostEnv = e2eHostEnvironment({
    Path: "C:\\bin",
    TESTINGPLATFORM_EXITCODE_IGNORE: "2;8",
    testingplatform_ui_language: "de-DE",
    DOTNET_CLI_UI_LANGUAGE: "de-DE",
    Bwc_E2E_Theme: "dark",
    BWC_E2E_KEEP_DATA: "1",
    BWC_DATA_ROOT: "C:\\data",
    NODE_OPTIONS: "--require x",
  });
  check(
    "the test host sees no test platform option, no redirect of the harness, and an English .NET CLI",
    Object.entries(hostEnv).sort().join(";") === "BWC_E2E_KEEP_DATA,1;DOTNET_CLI_UI_LANGUAGE,en;Path,C:\\bin",
    JSON.stringify(hostEnv),
  );
  const noSelectionReport = emptySelectionReport();
  check(
    "empty selection report is NOT RUN rather than PASS",
    noSelectionReport.headline === "E2E NOT RUN" && !noSelectionReport.headline.includes("PASS"),
    JSON.stringify(noSelectionReport),
  );
  return { failures, cases };
}

const TEST_OUTCOME_ID = /^test\..+\.outcome$/;

// Splits test.<class>.<test name>.outcome. A class name has no dot; a parameterized test name carries its
// arguments in parentheses after the method name, which is what an expected-skips entry names.
function parseTestOutcomeId(id) {
  const body = id.slice("test.".length, -".outcome".length);
  const dot = body.indexOf(".");
  const className = dot < 0 ? "" : body.slice(0, dot);
  const method = (dot < 0 ? body : body.slice(dot + 1)).replace(/\s*\(.*$/s, "");
  return { className, method, fullName: className ? `${className}.${method}` : method };
}

// Every test outcome of the run result. A skip is an Inconclusive note; NotExecuted tests have no outcome in
// the result, so dotnetSkipped (the count dotnet printed) shows how many skips the result does not name. It is null
// when dotnet printed no readable count, and then nobody knows whether such a skip exists.
function summarizeTestOutcomes(result, { expectedSkips = [], dotnetSkipped } = {}) {
  const outcomes = {
    total: 0,
    passed: 0,
    failed: 0,
    skipped: 0,
    unexpectedSkipped: 0,
    unnamedSkipped: 0,
    skipCountMissing: dotnetSkipped === null,
    tests: [],
    skippedTests: [],
    expectedNotSkipped: [],
    error: null,
  };
  const checks = Array.isArray(result?.checks) ? result.checks : [];
  const notes = Array.isArray(result?.notes) ? result.notes : [];

  for (const check of checks) {
    if (typeof check?.id !== "string" || !TEST_OUTCOME_ID.test(check.id)) continue;
    outcomes.total += 1;
    const test = parseTestOutcomeId(check.id);
    if (check.pass === true) {
      outcomes.passed += 1;
      outcomes.tests.push({ ...test, outcome: "passed" });
    } else {
      outcomes.failed += 1;
      outcomes.tests.push({ ...test, outcome: "failed" });
      outcomes.error ??= `test outcome check did not pass: ${check.id}`;
    }
  }

  for (const note of notes) {
    if (typeof note?.id !== "string" || !TEST_OUTCOME_ID.test(note.id)) continue;
    outcomes.total += 1;
    const test = parseTestOutcomeId(note.id);
    if (typeof note.text === "string" && note.text.startsWith("Inconclusive:")) {
      outcomes.skipped += 1;
      outcomes.tests.push({ ...test, outcome: "skipped" });
    } else {
      outcomes.failed += 1;
      outcomes.tests.push({ ...test, outcome: "failed" });
      outcomes.error ??= `test outcome note is malformed: ${note.id}`;
    }
  }

  // An entry names a test when it is the test's full name or ends with it, so the class may be given with its namespace.
  const names = (entry, test) => entry === test.fullName || entry.endsWith(`.${test.fullName}`);
  const skippedTests = outcomes.tests.filter((test) => test.outcome === "skipped");
  outcomes.skippedTests = skippedTests.map((test) => ({
    name: test.fullName,
    expected: expectedSkips.some((entry) => names(entry, test)),
  }));
  outcomes.unexpectedSkipped = outcomes.skippedTests.filter((skip) => !skip.expected).length;
  outcomes.expectedNotSkipped = expectedSkips.filter((entry) => !skippedTests.some((test) => names(entry, test)));
  if (typeof dotnetSkipped === "number") {
    outcomes.unnamedSkipped = Math.max(0, dotnetSkipped - outcomes.skipped);
  }
  const unexpected = outcomes.skippedTests.find((skip) => !skip.expected);
  if (unexpected) {
    outcomes.error ??= `skipped test is not listed in expected-skips: ${unexpected.name}`;
  }
  if (outcomes.unnamedSkipped > 0) {
    outcomes.error ??= `dotnet skipped ${outcomes.unnamedSkipped} test(s) that the run result does not name`;
  }
  if (outcomes.skipCountMissing) {
    outcomes.error ??= "dotnet printed no readable skipped count";
  }

  return outcomes;
}

function classifyTestRun(exitCode, outcomes) {
  if (
    exitCode !== 0 ||
    outcomes.failed > 0 ||
    outcomes.unexpectedSkipped > 0 ||
    outcomes.unnamedSkipped > 0 ||
    outcomes.skipCountMissing
  ) {
    return "fail";
  }
  if (!Number.isSafeInteger(outcomes.passed) || outcomes.passed < 1) {
    return "not-run";
  }
  return "pass";
}

// The SecpolLiveSave* tests are the live saves of an elevated run (scripts/elevated-runner). Each one that was
// selected must have the outcome passed.
function isSecpolLiveSave(test) {
  return /^SecpolLiveSave/.test(test.className) || /^SecpolLiveSave/.test(test.method);
}

function secpolLiveSavesPassed(outcomes) {
  return outcomes.tests.filter(isSecpolLiveSave).every((test) => test.outcome === "passed");
}

// The verdict of one dotnet test run. An elevated run is NOT RUN unless every selected live save passed.
function runVerdict(exitCode, outcomes, elevated) {
  const verdict = classifyTestRun(exitCode, outcomes);
  if (verdict !== "pass") {
    return verdict;
  }
  return elevated && !secpolLiveSavesPassed(outcomes) ? "not-run" : "pass";
}

// The exit code of this script for a verdict. The codes of the test platform never leave it: there, 2 is a failed test
// and 3 an aborted session, and here 2 is a usage error and 3 is NOT RUN.
function exitCodeFor(verdict) {
  if (verdict === "pass") {
    return 0;
  }
  return verdict === "not-run" ? NOT_RUN_EXIT_CODE : 1;
}

function missingRunResultDisposition(exitCode, runOwnedResultExists) {
  return exitCode === MTP_NO_TESTS_EXIT_CODE && !runOwnedResultExists ? "not-run" : "fail";
}

function emptySelectionReport() {
  return {
    headline: "E2E NOT RUN",
    detail: "NOT RUN: Microsoft.Testing.Platform selected zero tests (dotnet test exit code 8).",
  };
}

function writeResultEvidence(result, destinations) {
  const serialized = `${JSON.stringify(result, null, 2)}\n`;
  for (const destination of new Set(destinations)) {
    writeFileSync(destination, serialized, "utf8");
  }
}

function defaultRid() {
  if (process.arch === "arm64") {
    return "win-arm64";
  }

  if (process.arch === "x64") {
    return "win-x64";
  }

  return undefined;
}

// The test project runs on the host architecture, whatever the app rid is.
function hostPlatform() {
  if (process.arch === "arm64") {
    return "ARM64";
  }

  if (process.arch === "x64") {
    return "x64";
  }

  return undefined;
}

function findOnPath(name) {
  const pathValue = process.env.PATH ?? "";
  const extensions = process.platform === "win32" ? [".exe", ".cmd", ".bat", ""] : [""];
  for (const directory of pathValue.split(path.delimiter)) {
    if (directory.length === 0) {
      continue;
    }

    for (const extension of extensions) {
      const candidate = path.join(directory, `${name}${extension}`);
      if (existsSync(candidate)) {
        return candidate;
      }
    }
  }

  return undefined;
}

function stamp(date) {
  return `${date.toISOString().replace(/[-:]/g, "").replace(/\.\d{3}Z$/, "Z")}`;
}

function runStreaming(command, args, options) {
  return new Promise((resolve, reject) => {
    let output = "";
    const child = spawn(command, args, {
      cwd: options.cwd,
      env: options.env ?? process.env,
      stdio: ["ignore", "pipe", "pipe"],
      windowsHide: true,
    });

    child.stdout.on("data", (chunk) => {
      process.stdout.write(chunk);
      output += chunk.toString();
    });
    child.stderr.on("data", (chunk) => {
      process.stderr.write(chunk);
      output += chunk.toString();
    });
    child.on("error", reject);
    // 'close' waits for every holder of the pipes. An app the tests started and left running inherits them,
    // so the run would never end. Settle on 'exit' and give the pipes a short drain before cutting them.
    let settled = false;
    const settle = (code) => {
      if (settled) {
        return;
      }
      settled = true;
      clearTimeout(drainTimer);
      child.stdout.destroy();
      child.stderr.destroy();
      resolve({ code, output });
    };
    let drainTimer;
    child.on("close", (code) => settle(code));
    child.on("exit", (code) => {
      drainTimer = setTimeout(() => {
        console.error("test-e2e: dotnet exited but a child process still holds its output; continuing.");
        settle(code);
      }, 10_000);
    });
  });
}

function tail(text, lines = 60) {
  const all = text.trimEnd().split(/\r?\n/);
  return all.slice(Math.max(0, all.length - lines)).join("\n");
}

function printResult(result, verdict = result.pass === true) {
  const checks = Array.isArray(result.checks) ? result.checks : [];
  const notes = Array.isArray(result.notes) ? result.notes : [];
  const knownGaps = Array.isArray(result.knownGaps) ? result.knownGaps : [];
  const verdictLabel = typeof verdict === "string" ? verdict : verdict ? "PASS" : "FAIL";
  const passed = checks.filter((check) => check?.pass === true);
  const failed = checks.filter((check) => check?.pass !== true);

  console.log("");
  console.log(`E2E ${verdictLabel}`);
  console.log(`runId: ${result.runId}`);
  console.log(`rid: ${result.rid}  flavor: ${result.flavor}`);
  console.log(`publishDir: ${result.publishDir}`);
  console.log(`checks: ${passed.length} passed, ${failed.length} failed, ${checks.length} total`);
  if (result.testRun) {
    console.log(
      `tests: ${result.testRun.passed} passed, ${result.testRun.failed} failed, ${result.testRun.skipped} skipped, ${result.testRun.total} total (${result.testRun.verdict})`,
    );
    if (result.testRun.error) {
      console.log(`test result detail: ${result.testRun.error}`);
    }
    for (const skip of result.testRun.skippedTests ?? []) {
      console.log(`skipped: ${skip.name} (${skip.expected ? "expected" : "unexpected"})`);
    }
    for (const entry of result.testRun.expectedNotSkipped ?? []) {
      console.log(`note: listed in expected-skips but not skipped in this run: ${entry}`);
    }
  }
  console.log(`known gaps: ${knownGaps.length} (documented differences from the oracle; not passes, do not fail the run)`);
  for (const workPackage of groupedWorkPackages(knownGaps)) {
    const gaps = knownGaps.filter((gap) => gap.workPackage === workPackage);
    console.log(`  ${workPackage}: ${gaps.length}`);
    for (const gap of gaps) {
      console.log(`    - ${gap.id}: ${String(gap.observed ?? "").replace(/\r?\n/g, " ")}`);
    }
  }
  console.log(`notes: ${notes.length} (information only)`);

  if (failed.length > 0) {
    console.log("failed checks:");
    for (const check of failed) {
      console.log(`  - ${check?.id ?? "(unknown)"}: ${String(check?.notes ?? "").replace(/\r?\n/g, " ")}`);
    }
  }

  console.log(`artifact: ${resultPath}`);
  console.log(`run artifact: ${runResultPath}`);
  printTimings(result);
}

// Prints the slowest tests, the session totals and the slowest waits when the artifact has a timings object.
// An older artifact has none: nothing extra is printed. A failure here never changes the result.
function printTimings(result) {
  try {
    for (const line of summaryLines(result)) {
      console.log(line);
    }
  } catch (error) {
    console.error(`test-e2e: the timing summary could not be printed: ${error.message}`);
  }
}

function groupedWorkPackages(knownGaps) {
  return [...new Set(knownGaps.map((gap) => String(gap.workPackage)))].sort();
}

let options;
try {
  options = parseArgs(process.argv.slice(2));
} catch (error) {
  console.error(error.message);
  console.error(usage);
  process.exit(2);
}

if (options.help) {
  console.log(usage);
  process.exit(0);
}

if (options.selfTest) {
  const { failures, cases } = runSelfTest();
  for (const failure of failures) {
    console.error(`FAIL ${failure}`);
  }
  if (failures.length === 0) {
    console.log(`test-e2e: self-test passed (${cases} cases)`);
  } else {
    console.error(`test-e2e: self-test failed (${failures.length} case(s))`);
  }
  process.exit(failures.length === 0 ? 0 : 1);
}

const rid = options.rid ?? defaultRid();
if (rid !== "win-x64" && rid !== "win-arm64") {
  console.error(`Invalid or unsupported --rid '${rid}'. Expected win-x64 or win-arm64.`);
  console.error(usage);
  process.exit(2);
}

const flavor = options.flavor ?? "e2e";
if (flavor !== "ship" && flavor !== "e2e") {
  console.error(`Invalid --flavor '${flavor}'. Expected ship or e2e.`);
  console.error(usage);
  process.exit(2);
}

// Elevated tests are supported only by the sandboxed E2E flavor. Reject this invalid combination
// before invalidating result aliases from the last valid invocation.
const elevatedRun = options.filter !== undefined && ELEVATED_SELECTOR.test(options.filter);
if (elevatedRun && flavor !== "e2e") {
  console.error("Elevated tests run only with --flavor e2e.");
  process.exit(2);
}

const resultPath = resultPathFor(rid, flavor);
const fullResultPath = path.join(artifactsDir, `result-${rid}-${flavor}-full.json`);
const runScope = options.filter === undefined ? "full" : "filtered";
try {
  rmSync(resultPath, { force: true });
  if (runScope === "full") {
    rmSync(fullResultPath, { force: true });
  }
} catch (error) {
  console.error(`Could not invalidate the previous result artifact: ${error.message}`);
  process.exit(1);
}

const testHost = hostPlatform();
if (testHost === undefined) {
  console.error(`Unsupported process.arch '${process.arch}'. The test host needs arm64 or x64.`);
  console.error(usage);
  process.exit(2);
}

const defaultFolder = flavor === "e2e" ? `${rid}-e2e` : rid;
const configuredPublish = process.env.BWC_PUBLISH_DIR?.trim();
const publishDir = configuredPublish
  ? path.resolve(repoRoot, configuredPublish)
  : path.join(repoRoot, "publish", defaultFolder);

const runId = `${stamp(new Date())}-${randomBytes(4).toString("hex")}`;
const runResultPath = runResultPathFor(rid, flavor, runId);

let expectedSkips;
try {
  expectedSkips = readSkipList(path.join(repoRoot, "tests", "Bwc.E2E", `expected-skips.${flavor}.txt`)).map((entry) => entry.name);
} catch (error) {
  console.error(`Could not read tests/Bwc.E2E/expected-skips.${flavor}.txt: ${error.message}`);
  process.exit(1);
}

// Elevated tests never run in a process that is not elevated. They report NOT RUN instead.
if (elevatedRun) {
  const elevation = elevationState();
  if (!elevation.known) {
    console.error(`NOT RUN: could not check whether this process is elevated (${elevation.detail}).`);
    process.exit(NOT_RUN_EXIT_CODE);
  }
  if (!elevation.elevated) {
    console.error("NOT RUN: this process is not elevated, so the Elevated E2E tests did not run.");
    console.error("Start them with: node scripts/elevated-runner/run.js");
    process.exit(NOT_RUN_EXIT_CODE);
  }
}

// The ship publish writes the real registry, so it never runs with an administrator token. The switch below can
// only force the refusal.
if (flavor === "ship") {
  if (process.env.BWC_E2E_FORCE_ELEVATED === "1") {
    console.error("NOT RUN: BWC_E2E_FORCE_ELEVATED=1 forces the ship flavor to refuse as if this process were elevated.");
    process.exit(NOT_RUN_EXIT_CODE);
  }
  const shipElevation = elevationState();
  if (!shipElevation.known) {
    console.error(
      `NOT RUN: could not check whether this process is elevated (${shipElevation.detail}), so the ship flavor did not run.`,
    );
    process.exit(NOT_RUN_EXIT_CODE);
  }
  if (shipElevation.elevated) {
    console.error(
      "NOT RUN: this process is elevated, and the ship flavor would run the ship tools with an administrator token against the real registry.",
    );
    console.error("Start a normal (not elevated) shell and run it again.");
    process.exit(NOT_RUN_EXIT_CODE);
  }
}

console.log(`E2E rid=${rid} testHost=${testHost} flavor=${flavor}`);
console.log(`runId=${runId}`);
console.log(`publishDir=${publishDir}`);
if (elevatedRun) {
  console.log("elevated: yes (TestCategory=Elevated run)");
}

if (options.build) {
  const buildScript = path.join(repoRoot, "scripts", "dotnet-build.js");
  if (!existsSync(buildScript)) {
    console.error(`Build script not found: ${buildScript}`);
    process.exit(1);
  }

  console.log("");
  console.log(`Building: node scripts/dotnet-build.js --rid ${rid} --flavor ${flavor}`);
  let build;
  try {
    build = await runStreaming(process.execPath, [buildScript, "--rid", rid, "--flavor", flavor], {
      cwd: repoRoot,
    });
  } catch (error) {
    console.error(`Could not start the build: ${error.message}`);
    process.exit(1);
  }

  if (build.code !== 0) {
    console.error(`Build failed with exit code ${build.code}.`);
    process.exit(1);
  }
}

// The publish folder must carry this run's flavor. A ship folder under --flavor e2e (for example one named by
// BWC_PUBLISH_DIR) is refused here, before the oracle preparation and dotnet test start.
const publishCheck = checkPublishFlavor(publishDir, flavor);
if (!publishCheck.ok) {
  for (const line of formatFlavorReport(publishCheck)) {
    console.log(line);
  }
  console.error(`Refused: ${publishDir} is not a ${flavor} publish. Build it with: node scripts/dotnet-build.js --rid ${rid} --flavor ${flavor}`);
  process.exit(1);
}

const dotnet = findOnPath("dotnet") ?? (existsSync(dotnetFallback) ? dotnetFallback : undefined);
if (dotnet === undefined) {
  console.error("dotnet was not found on PATH and C:\\Program Files\\dotnet\\dotnet.exe does not exist.");
  process.exit(1);
}

if (flavor === "e2e" && !elevatedRun) {
  const resourceArgs = [
    "run",
    "--project",
    "tools/Bwc.Oracle.Resources/Bwc.Oracle.Resources.csproj",
    "-c",
    "Release",
    `-p:Platform=${testHost}`,
    "--",
    "--out",
    "docs/parity/oracle",
  ];
  console.log("");
  console.log(`Preparing the classic resource oracle: ${dotnet} ${resourceArgs.join(" ")}`);
  let resourceRun;
  try {
    resourceRun = await runStreaming(dotnet, resourceArgs, { cwd: repoRoot });
  } catch (error) {
    console.error(`Could not start the classic resource oracle: ${error.message}`);
    process.exit(1);
  }

  if (resourceRun.code !== 0) {
    console.error(`Classic resource oracle failed with exit code ${resourceRun.code}.`);
    process.exit(1);
  }
}

const testArgs = [
  "test",
  "tests/Bwc.E2E/Bwc.E2E.csproj",
  "-c",
  "Release",
  `-p:Platform=${testHost}`,
  "--nologo",
];
if (flavor === "e2e") {
  // Keep the test assembly on the same flavor as the app it drives, and keep
  // its bin/obj out of the shipping folders (see Directory.Build.props).
  testArgs.push("-p:BwcFlavor=E2E");
}
let filter = options.filter;
if (flavor === "ship") {
  filter = options.filter === undefined
    ? SHIP_FILTER
    : `(${options.filter})&${SHIP_FILTER}`;
} else if (!elevatedRun) {
  filter = options.filter === undefined
    ? E2E_FILTER
    : `(${options.filter})&${E2E_FILTER}`;
}
if (filter !== undefined) {
  testArgs.push("--filter", filter);
}
console.log(`filter: ${filter ?? "(none)"}`);

const childEnv = {
  ...e2eHostEnvironment(process.env),
  BWC_PUBLISH_DIR: publishDir,
  BWC_RID: rid,
  BWC_FLAVOR: flavor,
  BWC_RUN_ID: runId,
  // "full" only when the user gave no --filter. The host writes result-<rid>-<flavor>-full.json for it.
  BWC_RUN_SCOPE: runScope,
};

console.log("");
console.log(`Running: ${dotnet} ${testArgs.join(" ")}`);
let testRun;
try {
  testRun = await runStreaming(dotnet, testArgs, { cwd: repoRoot, env: childEnv });
} catch (error) {
  console.error(`Could not start dotnet test: ${error.message}`);
  process.exit(1);
}

if (testRun.code === MTP_NO_TESTS_EXIT_CODE) {
  const runOwnedResultExists = existsSync(runResultPath);
  if (missingRunResultDisposition(testRun.code, runOwnedResultExists) === "not-run") {
    const report = emptySelectionReport();
    console.log("");
    console.log(report.headline);
    console.log(`runId: ${runId}`);
    console.log(`rid: ${rid}  flavor: ${flavor}`);
    console.log(`publishDir: ${publishDir}`);
    console.log("tests: 0 passed, 0 failed, 0 skipped, 0 total (not-run)");
    console.log("artifact: no current-run result was written");
    console.error(report.detail);
    console.error("Test output tail:");
    console.error(tail(testRun.output));
    process.exit(NOT_RUN_EXIT_CODE);
  }

  console.error(`dotnet test returned MTP no-tests exit code 8 but a run-owned result exists at ${runResultPath}; refusing inconsistent evidence.`);
  console.error("Test output tail:");
  console.error(tail(testRun.output));
  process.exit(1);
}

let result;
try {
  result = JSON.parse(readFileSync(runResultPath, "utf8"));
} catch (error) {
  console.error(`Run result artifact is missing or unreadable at ${runResultPath}: ${error.message}`);
  console.error("Test output tail:");
  console.error(tail(testRun.output));
  process.exit(1);
}

if (result === null || typeof result !== "object" || result.schema !== 2) {
  console.error(`Result artifact schema is ${JSON.stringify(result?.schema)}, expected 2.`);
  process.exit(1);
}

const expectedIdentity = { runId, rid, flavor, scope: runScope };
const identityMismatches = Object.entries(expectedIdentity)
  .filter(([field, expected]) => result[field] !== expected)
  .map(([field, expected]) => `${field}=${JSON.stringify(result[field])} (expected ${JSON.stringify(expected)})`);
const identityValid = identityMismatches.length === 0;
const hasChecks = Array.isArray(result.checks) && result.checks.length > 0;
const checksPassed = hasChecks && result.checks.every((check) => check?.pass === true);
const artifactPass = identityValid && checksPassed && result.pass === true;
const dotnetSkipped = parseDotnetSkipped(testRun.output);
const testOutcomes = identityValid
  ? summarizeTestOutcomes(result, { expectedSkips, dotnetSkipped })
  : { ...summarizeTestOutcomes(null), error: "run result identity does not match this invocation" };
const testVerdict = runVerdict(testRun.code, testOutcomes, elevatedRun);
const overallVerdict = testVerdict === "fail" || !artifactPass ? "fail" : testVerdict;
result.testRun = {
  exitCode: testRun.code,
  passed: testOutcomes.passed,
  failed: testOutcomes.failed,
  skipped: testOutcomes.skipped,
  unexpectedSkipped: testOutcomes.unexpectedSkipped,
  unnamedSkipped: testOutcomes.unnamedSkipped,
  dotnetSkipped,
  skippedTests: testOutcomes.skippedTests,
  expectedNotSkipped: testOutcomes.expectedNotSkipped,
  total: testOutcomes.total,
  verdict: testVerdict,
  error: testOutcomes.error,
};
result.pass = overallVerdict === "pass";
try {
  mkdirSync(artifactsDir, { recursive: true });
  const evidencePaths = [runResultPath, resultPath];
  if (runScope === "full") {
    evidencePaths.push(fullResultPath);
  }
  writeResultEvidence(result, evidencePaths);
} catch (error) {
  console.error(`Could not retain the E2E result evidence: ${error.message}`);
  printResult(result, "FAIL");
  process.exit(1);
}

printResult(result, overallVerdict === "not-run" ? "NOT RUN" : overallVerdict.toUpperCase());

if (identityMismatches.length > 0) {
  console.error("Run result artifact does not match this invocation:");
  for (const mismatch of identityMismatches) {
    console.error(`  - ${mismatch}`);
  }
}

// The artifact is the evidence. A mismatch with dotnet's exit code means one of them is wrong, so say so.
if ((testRun.code === 0) !== artifactPass) {
  console.error(
    `MISMATCH: dotnet test exited with code ${testRun.code}, but this run's artifact verdict is ${artifactPass ? "pass" : "fail"} (pass=${result.pass}). ` +
      "Neither result is trusted until the failed checks above are explained.",
  );
}
if (testRun.code === 0 && testOutcomes.failed > 0) {
  console.error(`Run result reports ${testOutcomes.failed} failed test outcome(s) despite dotnet test exiting 0.`);
}

if (testRun.code !== 0) {
  console.error(`dotnet test exited with code ${testRun.code}.`);
  process.exit(exitCodeFor(testVerdict));
}

if (testOutcomes.failed > 0) {
  console.error(`Run result reports ${testOutcomes.failed} failed test outcome(s).`);
  process.exit(1);
}

if (testOutcomes.skipCountMissing) {
  console.error("dotnet test exited 0 but printed no readable skipped count, so a skipped test may be hidden.");
  process.exit(1);
}

if (testOutcomes.unexpectedSkipped > 0 || testOutcomes.unnamedSkipped > 0) {
  console.error(
    `${testOutcomes.unexpectedSkipped} skipped test(s) are not listed in tests/Bwc.E2E/expected-skips.${flavor}.txt, ` +
      `and dotnet skipped ${testOutcomes.unnamedSkipped} test(s) that the run result does not name.`,
  );
  process.exit(1);
}

if (!Array.isArray(result.checks) || result.checks.length === 0) {
  console.error("Result artifact has no checks. A run with no checks is not evidence.");
  process.exit(1);
}

if (!checksPassed) {
  console.error("Result artifact contains one or more failed checks.");
  process.exit(1);
}

if (identityMismatches.length > 0) {
  process.exit(1);
}

if (overallVerdict === "not-run") {
  console.error(
    testVerdict === "pass"
      ? "NOT RUN: a selected SecpolLiveSave* test did not pass, so the elevated live saves are not proven."
      : "NOT RUN: no selected E2E test reported a Passed outcome in the run result.",
  );
  if (testOutcomes.error) {
    console.error(`test result detail: ${testOutcomes.error}`);
  }
  console.error("Test output tail:");
  console.error(tail(testRun.output));
  process.exit(NOT_RUN_EXIT_CODE);
}

if (result.pass !== true) {
  console.error("Result artifact is not marked pass.");
  process.exit(1);
}

process.exit(0);
