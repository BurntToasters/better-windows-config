#!/usr/bin/env node
import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { spawnSync } from "node:child_process";
import { fileURLToPath } from "node:url";

const ROOT = path.dirname(path.dirname(fileURLToPath(import.meta.url)));
const ARTIFACT = path.join(ROOT, "artifacts", "oracle", "string-parity-selftest.json");
const TEMP = fs.mkdtempSync(path.join(os.tmpdir(), "bwc-string-parity-selftest-"));
const REPO = path.join(TEMP, "repo");
const RESULT = { schema: 1, test: "string-parity-cli", result: "running", checks: [] };

function write(relative, content) {
  const target = path.join(REPO, relative);
  fs.mkdirSync(path.dirname(target), { recursive: true });
  fs.writeFileSync(target, content, "utf8");
  return target;
}

function runCli(...args) {
  const result = spawnSync(process.execPath, [path.join(REPO, "scripts", "check-regedit-strings.js"), ...args], {
    cwd: REPO,
    encoding: "utf8",
    windowsHide: true,
  });
  if (result.error) {
    throw result.error;
  }
  return { status: result.status ?? 1, stdout: result.stdout, stderr: result.stderr };
}

function recordCheck(name) {
  RESULT.checks.push(name);
}

function stringEntry(id, text) {
  return { id, text };
}

function resourceDump() {
  return {
    modules: [
      {
        module: "alpha.dll.mui",
        stringTables: [{ strings: [
          stringEntry(7, "Service shipping literal"),
          stringEntry(8, "Nested shipping literal"),
          stringEntry(9, "E2E only literal"),
          stringEntry(10, "Console shipping literal"),
          stringEntry(11, "Dialog shipping literal"),
          stringEntry(12, "Console resource literal"),
          stringEntry(13, "Unrelated resource literal"),
          stringEntry(14, "Service old text"),
          stringEntry(15, "Template %%u"),
          stringEntry(16, "Nested E2E else literal"),
          stringEntry(17, "Elif shipping literal"),
          stringEntry(18, "Release else literal"),
          stringEntry(19, "Debug only literal"),
          stringEntry(20, "Unknown symbol literal"),
          stringEntry(21, "Nested elif shipping literal"),
          stringEntry(22, "Unknown else literal"),
          stringEntry(23, "Elif else literal"),
          stringEntry(24, "Elif wrong alternative literal"),
          stringEntry(26, "Computer picker literal"),
          stringEntry(27, "Negated guard E2E literal"),
          stringEntry(30, "Unused resource literal"),
          stringEntry(31, "Commented resource literal"),
          stringEntry(32, "Joined resource literal"),
          stringEntry(33, "Prefixed resource literal"),
          stringEntry(34, "Unused resource, used literal"),
        ] }],
      },
      {
        module: "beta.dll.mui",
        stringTables: [{ strings: [stringEntry(7, "Beta only literal")] }],
      },
    ],
  };
}

function xml(entries = "") {
  return `<?xml version="1.0" encoding="utf-8"?><root>${entries}</root>\n`;
}

function data(name, value, comment = "") {
  return `${comment ? `<!-- ${comment} -->` : ""}<data name="${name}"><value>${value}</value></data>`;
}

function setup() {
  fs.mkdirSync(path.join(REPO, "scripts"), { recursive: true });
  for (const file of ["check-regedit-strings.js", "lib/source-tokens.js"]) {
    fs.mkdirSync(path.dirname(path.join(REPO, "scripts", file)), { recursive: true });
    fs.copyFileSync(path.join(ROOT, "scripts", file), path.join(REPO, "scripts", file));
  }

  const servicesDump = write("docs/parity/oracle/services/services-resources.json", JSON.stringify(resourceDump()));
  const servicesOut = path.join(REPO, "docs/parity/oracle/services/string-parity.json");

  const servicesResw = write("src/Bwc.Services/Strings/en-US/Resources.resw", servicesResources("Service new text"));
  write("src/Bwc.Services/Keys.cs", `
// NamedInComment
const string changed = "Changed";
const string joined = "Joined" + id + "Text";
const string KeyPrefix = "Prefixed";
const string literal = "Unused resource, used literal";
#if BWC_E2E
const string unused = "NamedNowhere";
#endif
`);
  write("src/Bwc.Services/MixedShipping.cs", `
#if !BWC_E2E
const string shipping = "Service shipping literal";
#else
const string e2e = "Negated guard E2E literal";
#endif
#if BWC_E2E
const string e2eBranch = "E2E only literal";
#if INNER_TEST
const string nested = "Nested E2E inner literal";
#else
const string nestedElse = "Nested E2E else literal";
#endif
#else
const string nestedShipping = "Nested shipping literal";
#if BWC_E2E
const string nestedE2E = "Nested E2E shipping literal";
#else
const string nestedShippingAgain = "Nested shipping literal";
#endif
#endif
#if BWC_E2E
const string elifE2E = "Elif E2E literal";
#elif !BWC_E2E
const string elifShipping = "Elif shipping literal";
#else
const string elifElse = "Elif wrong alternative literal";
#endif
#if BWC_E2E
const string elseE2E = "Elif else literal";
#elif DEBUG
const string debugAlternative = "Debug only literal";
#else
const string releaseElse = "Elif else literal";
#endif
#if DEBUG
const string debugOnly = "Debug only literal";
#else
const string releaseText = "Release else literal";
#endif
#if UNKNOWN_BUILD_SYMBOL
const string unknown = "Unknown symbol literal";
#else
const string unknownElse = "Unknown else literal";
#endif
#if !BWC_E2E
#if DEBUG
const string nestedDebug = "Debug only literal";
#elif !DEBUG
const string nestedRelease = "Nested elif shipping literal";
#else
const string nestedUnknown = "Unknown else literal";
#endif
#endif
`);
  write("src/Bwc.UI/Console/SharedShipping.cs",
    `const string consoleText = "Console shipping literal";\nconst string key = "SyntheticConsole";\n`);
  for (const file of [
    "CancelProgressDialog.cs",
    "ClassicControlFactory.cs",
    "ClassicDialog.cs",
    "ClassicDialogDefinition.cs",
    "ClassicDialogMetrics.cs",
    "ClassicDialogSurface.cs",
    "ClassicMessageBox.cs",
    "ClassicProgressDialog.cs",
    "ClassicPropertySheet.cs",
    "ClassicPropertySheetDefinition.cs",
    "ClassicTabStrip.cs",
    "CommonFileDialogs.cs",
    "ComputerPicker.cs",
    "ErrorDialog.cs",
    "TextInputDialog.cs",
    "TextPromptDialog.cs",
    "Win32Dialog.cs",
  ]) {
    write(`src/Bwc.UI/Dialogs/${file}`, "");
  }
  write("src/Bwc.UI/Dialogs/ClassicPropertySheet.cs", `const string propertySheetText = "Dialog shipping literal";\n`);
  write("src/Bwc.UI/Dialogs/ComputerPicker.cs", `const string pickerText = "Computer picker literal";\n`);
  write("src/Bwc.UI/Strings/en-US/Console.resw", xml(data("SyntheticConsole", "Console resource literal")));
  write("src/Bwc.UI/Strings/en-US/Resources.resw", xml(
    data("FileDialogExportListTitle", "Console resource literal") +
    data("UnrelatedResource", "Unrelated resource literal"),
  ));
  write("src/Bwc.Regedit/Unrelated.cs", `const string unrelated = "Unrelated resource literal";\n`);

  const regeditResw = write("src/Bwc.Regedit/Strings/en-US/Resources.resw", regeditResources("Collapse"));
  write("src/Bwc.Regedit/Keys.cs", `string[] keys = ["Collapse", "FilterReg", "FilterAll"];\n`);
  write("src/Bwc.UI/Dialogs/E2EDialogHost.cs", `
#if BWC_E2E
const string warning = "Warning";
#endif
`);
  write("src/Bwc.Regedit/Shipping.cs", `
#if BWC_E2E
const string e2e = "Regedit E2E literal";
#else
const string shipping = "Regedit shipping literal";
#endif
`);
  write("docs/parity/oracle/regedit-resources.json", JSON.stringify({
    modules: [{ stringTables: [{ strings: [
      stringEntry(25, "Collapse"),
      stringEntry(111, "Warning"),
      stringEntry(112, "Regedit shipping literal"),
      stringEntry(180, "All Files#*.*#"),
      stringEntry(302, "Registration Files (*.reg)#*.reg#All Files#*.*#"),
    ] }] }],
  }));

  write("artifacts/oracle/secpol/resources/secpol-resources.json", JSON.stringify({
    modules: [
      { module: "wsecedit.dll", stringTables: [{ strings: [stringEntry(5, "Password Policy")] }] },
      { module: "wsecedit.dll.mui", stringTables: [{ strings: [stringEntry(5, "Password Policy"), stringEntry(6, "Not ours")] }] },
    ],
  }));
  write("src/Bwc.Secpol/Strings/en-US/Tree/Resources.resw", xml(data("PasswordPolicy", "Password Policy")));
  write("src/Bwc.Secpol/Tree.cs", `const string key = "PasswordPolicy";\n`);

  return { servicesDump, servicesOut, servicesResw, regeditResw };
}

function servicesResources(changed) {
  return xml(
    data("Changed", changed, "Oracle alpha.dll.mui:14") +
    data("NamedNowhere", "Unused resource literal", "Oracle alpha.dll.mui:30") +
    data("NamedInComment", "Commented resource literal") +
    data("JoinedServiceText", "Joined resource literal") +
    data("PrefixedServiceText", "Prefixed resource literal") +
    data("NamedNowhereEither", "Unused resource, used literal"),
  );
}

function regeditResources(collapse, allFiles = "All Files") {
  return xml(
    data("Collapse", collapse, "Oracle 25") +
    data("FilterReg", "Registration Files (*.reg)", "Oracle 302") +
    data("FilterAll", allFiles, "Oracle 180. The last filter of every list."),
  );
}

// Every file of the synthetic repository with its content, to prove that a run changes nothing.
function snapshot() {
  return fs.readdirSync(REPO, { recursive: true, withFileTypes: true })
    .filter((entry) => entry.isFile())
    .map((entry) => path.join(entry.parentPath, entry.name))
    .sort()
    .map((file) => [path.relative(REPO, file), fs.readFileSync(file, "utf8")]);
}

function checkOnly(...args) {
  const before = snapshot();
  const result = runCli(...args);
  assert.deepEqual(snapshot(), before, "a run without --write must not change a file");
  return { ...result, output: `${result.stdout}${result.stderr}` };
}

function run() {
  const { servicesDump, servicesOut, servicesResw, regeditResw } = setup();

  const noFileRun = checkOnly();
  assert.equal(noFileRun.status, 1, "a missing tracked file must fail");
  assert.match(noFileRun.output, /docs\/parity\/oracle\/string-parity\.json is missing.*--write/);
  recordCheck("a missing tracked file fails, and the run writes nothing");

  const allToolsRun = runCli("--write");
  assert.equal(allToolsRun.status, 0, `--write failed: ${allToolsRun.stderr}`);
  assert.equal((allToolsRun.stdout.match(/string-parity: [^:]+: \d+ ids:/g) ?? []).length, 3);
  assert.match(allToolsRun.stdout, /skipped/);
  recordCheck("default CLI invokes all available tools and skips the absent tool dump");

  const servicesFirst = fs.readFileSync(servicesOut, "utf8");
  const report = JSON.parse(servicesFirst);
  assert.ok(report.compared.includes("src/Bwc.UI/Dialogs/ClassicPropertySheet.cs (shipping regions only)"));
  assert.ok(report.compared.includes("src/Bwc.UI/Dialogs/ClassicPropertySheetDefinition.cs (shipping regions only)"));
  assert.deepEqual(report.strings.filter((entry) => entry.id.endsWith(":7")).map((entry) => entry.id), [
    "alpha.dll.mui:7",
    "beta.dll.mui:7",
  ]);
  const byId = new Map(report.strings.map((entry) => [entry.id, entry.status]));
  assert.equal(byId.get("alpha.dll.mui:7"), "equal");
  assert.equal(byId.get("beta.dll.mui:7"), "absent");
  assert.equal(byId.get("alpha.dll.mui:8"), "equal");
  assert.equal(byId.get("alpha.dll.mui:9"), "absent");
  assert.equal(byId.get("alpha.dll.mui:10"), "equal");
  assert.equal(byId.get("alpha.dll.mui:11"), "equal");
  assert.equal(byId.get("alpha.dll.mui:12"), "equal");
  assert.equal(byId.get("alpha.dll.mui:13"), "absent");
  assert.equal(byId.get("alpha.dll.mui:14"), "differs");
  assert.equal(byId.get("alpha.dll.mui:15"), "template");
  assert.equal(byId.get("alpha.dll.mui:16"), "absent");
  assert.equal(byId.get("alpha.dll.mui:17"), "equal");
  assert.equal(byId.get("alpha.dll.mui:18"), "equal");
  assert.equal(byId.get("alpha.dll.mui:19"), "absent");
  assert.equal(byId.get("alpha.dll.mui:20"), "absent");
  assert.equal(byId.get("alpha.dll.mui:21"), "equal");
  assert.equal(byId.get("alpha.dll.mui:22"), "absent");
  assert.equal(byId.get("alpha.dll.mui:23"), "equal");
  assert.equal(byId.get("alpha.dll.mui:24"), "absent");
  assert.equal(byId.get("alpha.dll.mui:26"), "equal");
  assert.equal(byId.get("alpha.dll.mui:27"), "absent");
  assert.equal(byId.get("alpha.dll.mui:30"), "unused");
  assert.equal(byId.get("alpha.dll.mui:31"), "unused");
  assert.equal(byId.get("alpha.dll.mui:32"), "equal");
  assert.equal(byId.get("alpha.dll.mui:33"), "equal");
  assert.equal(byId.get("alpha.dll.mui:34"), "equal");
  assert.equal(report.counts.unused, 2);
  assert.match(allToolsRun.stdout, /NamedInComment, NamedNowhere\b/);
  assert.deepEqual(Object.keys(report.strings[0]), ["id", "status"]);
  recordCheck("qualified ids, scoped sources, release symbol branches, nested elif/else, and text-free output");

  const citedRun = checkOnly();
  assert.equal(citedRun.status, 1, "a cited string with another text must fail, also when the tracked file has it");
  assert.match(citedRun.output, /alpha\.dll\.mui:14\b/);
  fs.writeFileSync(servicesResw, servicesResources("Service old text"), "utf8");
  const correctedRun = checkOnly();
  assert.equal(correctedRun.status, 1, "a tracked file that is out of date must fail");
  assert.match(correctedRun.output, /alpha\.dll\.mui:14 was differs, is equal/);
  assert.equal(runCli("--write", "--tool", "services").status, 0);
  const servicesFixed = fs.readFileSync(servicesOut, "utf8");
  const cleanRun = checkOnly();
  assert.equal(cleanRun.status, 0, `the check of an unchanged tree failed: ${cleanRun.output}`);
  recordCheck("a cited string with another text fails, and an unchanged tree passes");

  fs.writeFileSync(regeditResw, regeditResources("Collapse All"), "utf8");
  const changedRun = checkOnly();
  assert.equal(changedRun.status, 1, "a changed string must fail");
  assert.match(changedRun.output, /regedit: 25 was equal, is differs/);
  fs.writeFileSync(regeditResw, regeditResources("Collapse", "All files"), "utf8");
  const filterRun = checkOnly();
  assert.equal(filterRun.status, 1, "a changed label of a file filter must fail");
  assert.match(filterRun.output, /180 was equal, is differs/);
  assert.match(filterRun.output, /302 was equal, is differs/);
  fs.writeFileSync(regeditResw, regeditResources("Collapse"), "utf8");
  assert.equal(checkOnly().status, 0);
  recordCheck("one changed string fails with its id, also as one label of a file filter");

  for (const invalid of ["{", JSON.stringify({ modules: [] }), JSON.stringify({ modules: [{ module: "empty.dll", stringTables: [] }] })]) {
    fs.writeFileSync(servicesDump, invalid, "utf8");
    const invalidRun = runCli("--write", "--tool", "services");
    assert.notEqual(invalidRun.status, 0, "malformed or empty Services dump must fail");
    assert.equal(fs.readFileSync(servicesOut, "utf8"), servicesFixed, "failed dump must preserve prior output");
  }
  recordCheck("malformed and empty dumps fail without replacing prior output");

  fs.writeFileSync(servicesDump, JSON.stringify(resourceDump()), "utf8");
  fs.writeFileSync(servicesOut, "prior report sentinel\n", "utf8");
  fs.rmSync(servicesDump);
  const absentRun = checkOnly();
  assert.equal(absentRun.status, 0, `absent dump skip failed: ${absentRun.stderr}`);
  assert.match(absentRun.stdout, /skipped/);
  assert.equal(fs.readFileSync(servicesOut, "utf8"), "prior report sentinel\n");
  recordCheck("absent dump keeps existing skip and leaves report untouched");

  const regeditReport = JSON.parse(fs.readFileSync(path.join(REPO, "docs/parity/oracle/string-parity.json"), "utf8"));
  const regeditById = new Map(regeditReport.strings.map((entry) => [entry.id, entry.status]));
  assert.equal(regeditById.get(111), "absent");
  assert.equal(regeditById.get(112), "equal");
  recordCheck("default CLI excludes the E2E-only Regedit literal and retains shipping #else literals");

  const secpolReport = JSON.parse(fs.readFileSync(path.join(REPO, "docs/parity/oracle/secpol/string-parity.json"), "utf8"));
  assert.deepEqual(secpolReport.strings, [
    { id: "wsecedit.dll.mui:5", status: "equal" },
    { id: "wsecedit.dll.mui:6", status: "absent" },
  ]);
  recordCheck("Local Security Policy is compared, once for each text");
}

try {
  run();
  RESULT.result = "pass";
} catch (error) {
  RESULT.result = "fail";
  RESULT.failed = true;
  console.error(`string-parity-selftest: ${error.message}`);
  process.exitCode = 1;
} finally {
  fs.mkdirSync(path.dirname(ARTIFACT), { recursive: true });
  fs.writeFileSync(ARTIFACT, `${JSON.stringify(RESULT, null, 2)}\n`, "utf8");
  fs.rmSync(TEMP, { recursive: true, force: true });
  console.log(`string-parity-selftest: ${RESULT.result}; artifact ${path.relative(ROOT, ARTIFACT).split(path.sep).join("/")}`);
}
