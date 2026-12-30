#!/usr/bin/env node
// Static guard for changes to the Windows Task Scheduler.
// Failure cases and the guard's limits are documented in docs/failure-modes/taskschd-engine.md, section F.

// These fixtures define the expected behavior before the scan rules below are implemented.
const COM_TYPE = "void Change(IRegisteredTask task, ITaskFolder folder)";
const selfTestFixtures = [
  {
    path: "src/Bwc.TaskScheduler/Native/Bypass.cs",
    source: `${COM_TYPE} { task.Run(null); task.Stop(0); task.Enabled = false; folder.DeleteFolder(name, 0); }`,
    violations: ["interface-write", "interface-write", "interface-write", "interface-write"],
  },
  {
    path: "src/Bwc.TaskScheduler/Native/Register.cs",
    source: "folder.RegisterTask(path, xml); folder . RegisterTaskDefinition (path, task); folder.DeleteTask(name, 0); task.SetSecurityDescriptor(sddl, 0);",
    violations: ["interface-write", "interface-write", "interface-write", "interface-write"],
  },
  {
    path: "src/Bwc.TaskScheduler/Native/Reader.cs",
    source: "bool Read(IRegisteredTask task) => task.Enabled == true && task.Enabled; // task.Run(null)\nstring text = \"task.Run(\";",
    violations: [],
  },
  {
    path: "src/Bwc.TaskScheduler/Native/Declaration.cs",
    source: "interface ITaskFolder { void DeleteTask(string name, int flags); ITaskFolder CreateFolder(string name, object sddl); }",
    violations: [],
  },
  {
    path: "src/Bwc.Taskschd/InterfaceUse.cs",
    source: 'Type.GetTypeFromProgID("Schedule.Service"); new Guid("0f87369f-a4e5-4cfc-bd3e-73e6154572dd"); IRunningTask task;',
    violations: ["interface-use", "interface-use", "interface-use"],
  },
  { path: "src/Bwc.TaskScheduler/Other.cs", source: "backend.Change(name, call);", violations: ["writer-call"] },
  { path: "src/Bwc.Taskschd/WriterUse.cs", source: "new TaskWriter(backend, null).Run(ticket, path);", violations: ["writer-call"] },
  { path: "src/Bwc.Taskschd/Clean.cs", source: "manager.Run(path); manager.Stop(path); manager.CreateFolder(folder, name); timer.Stop();", violations: [] },
  {
    path: "src/EventLog.cs",
    source: '[LibraryImport("wevtapi.dll", EntryPoint = "EvtSaveChannelConfig")] static partial bool Save(nint config); EvtClearLog(0, log);',
    violations: ["log-write", "log-write"],
  },
  { path: "src/NativeMethods.txt", source: "EvtSetChannelConfigProperty\nEvtQuery", violations: ["log-write"] },
  {
    path: "src/CommandLine.cs",
    source: 'Process.Start("schtasks.exe", "/Create"); Process.Start("powershell", "Register-ScheduledTask x"); Process.Start("wevtutil", "sl x");',
    violations: ["command-line", "command-line", "command-line"],
  },
  { path: "src/AtCommand.cs", source: 'Process.Start("at.exe", "12:00 x");', violations: ["command-line"] },
  {
    path: "scripts/Tasks.ps1",
    source: "Get-ScheduledTask x\nUnregister-ScheduledTask x\n# Start-ScheduledTask x\n& schtasks /Run",
    violations: ["command-line", "command-line"],
  },
  {
    path: "src/Store.cs",
    source: 'File.Delete(@"C:\\Windows\\System32\\Tasks\\x"); key.OpenSubKey(@"SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Schedule\\TaskCache\\Tree");',
    violations: ["store", "store"],
  },
  { path: "src/Text.cs", source: '/* schtasks */ string name = "Task Scheduler Tasks"; string look = "format.exe";', violations: [] },
];

import { readFileSync } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { lineOf, tokenizeCSharp, tokenizeScript } from "./lib/source-tokens.js";
import { Allowlist, GUARD_OPTIONS_HELP, isNativeMethods, runGuard, scanFixtures, scriptKind, testGuardFrame } from "./lib/writer-guard.js";

const scriptPath = fileURLToPath(import.meta.url);
const writerFile = "src/Bwc.TaskScheduler/Native/TaskWriter.cs";
const managerFile = "src/Bwc.TaskScheduler/TaskManager.cs";
const engineFolder = "src/Bwc.TaskScheduler/";
const nativeFolder = "src/Bwc.TaskScheduler/Native/";

const comType = /\b(?:ITaskService|ITaskFolder|ITaskFolderCollection|IRegisteredTask|IRegisteredTaskCollection|IRunningTask|IRunningTaskCollection)\b/g;
const comClass = /\bSchedule\.Service\b|0F87369F-A4E5-4CFC-BD3E-73E6154572DD/gi;
const taskOnlyMember = /\.\s*(?:RegisterTask|RegisterTaskDefinition|DeleteTask|SetSecurityDescriptor)\s*\(/g;
// These names are common, so they count only in a file that uses the interface of Windows.
const sharedMember = /\.\s*(?:(?:Run|RunEx|Stop|CreateFolder|DeleteFolder)\s*\(|Enabled\s*=(?!=))/g;
const logWrite = /\b(?:EvtSetChannelConfigProperty|EvtSaveChannelConfig|EvtClearLog)\b/g;
const commandLine = /\bschtasks\b|\bwevtutil\b|(?<![\w.-])at\.exe\b|\b(?:Register|Unregister|Set|Start|Stop|Enable|Disable)-ScheduledTask\b/gi;
const store = /\bSystem32[\\/]+Tasks\b|\bTaskCache\b/gi;

const elevatedRunner = "Sets up, starts or removes the elevated test task that the owner of the machine asked for.";
const testFolder = "Makes and removes tasks only in the test folder of its own run.";
/** The files that may do more, with the number of uses. More and fewer uses are both an error. */
const countedUses = new Map([
  ["scripts/elevated-runner/install.ps1", { count: 4, reason: elevatedRunner }],
  ["scripts/elevated-runner/run-elevated.ps1", { count: 1, reason: elevatedRunner }],
  ["scripts/elevated-runner/run.js", { count: 2, reason: elevatedRunner }],
  ["scripts/elevated-runner/selftest.js", { count: 2, reason: elevatedRunner }],
  ["scripts/elevated-runner/uninstall.ps1", { count: 2, reason: elevatedRunner }],
  ["scripts/lib/skip-conditions.js", { count: 1, reason: "Reads one event of the System log, to see whether Windows allows it." }],
  ["scripts/release-selftest.js", { count: 1, reason: "Holds a replacement of the command for a test, and starts nothing." }],
  ["tests/Bwc.TaskScheduler.Tests/EventLogAccess.cs", { count: 1, reason: "Starts the command line tool of Windows for the event logs. Its callers only read." }],
  ["tests/Bwc.TaskScheduler.Tests/RealTasks.cs", { count: 10, reason: testFolder }],
  ["tests/Bwc.TaskScheduler.Tests/TaskHistoryTests.cs", { count: 2, reason: "Compares the history reader with the command line tool of Windows, which only reads here." }],
  ["tools/Bwc.Oracle.Capture/Taskschd/OwnedTaskFolder.cs", { count: 14, reason: testFolder }],
  ["tools/Bwc.Oracle.Capture/Taskschd/ProbeCommand.cs", { count: 28, reason: testFolder }],
]);

const selfAllowlist = new Allowlist("selfAllowlist", [
  ["scripts/check-task-writer.js", "Contains the checker patterns and temporary self-test fixtures, not changes."],
]);

const usage = `Usage: node scripts/check-task-writer.js [options]

Scans source and command scripts under src/, tests/, tools/, and scripts/ for changes to the Task Scheduler.
Only ${writerFile} may contain them. Test helpers have a counted number of uses.

${GUARD_OPTIONS_HELP}`;

function scanFile(root, relative, report) {
  if (relative === writerFile || selfAllowlist.exempts(relative)) {
    return;
  }
  const source = readFileSync(path.join(root, relative), "utf8");
  const kind = scriptKind(relative);
  const { code, withStrings } = kind === undefined ? tokenizeCSharp(source) : tokenizeScript(source, kind);
  const findings = [];
  const add = (text, pattern, rule) => {
    for (const match of text.matchAll(pattern)) {
      findings.push({ rule, symbol: match[0].replace(/\s+/g, ""), offset: match.index });
    }
  };

  const usesInterface = code.search(comType) >= 0 || withStrings.search(comClass) >= 0;
  add(code, taskOnlyMember, "interface-write");
  if (usesInterface) {
    add(code, sharedMember, "interface-write");
  }
  if (!relative.startsWith(nativeFolder)) {
    add(code, comType, "interface-use");
    add(withStrings, comClass, "interface-use");
  }
  add(isNativeMethods(relative) ? source : withStrings, logWrite, "log-write");
  add(withStrings, commandLine, "command-line");
  add(withStrings, store, "store");
  if (relative !== managerFile) {
    add(code, /\bTaskWriter\b/g, "writer-call");
  }
  if (relative.startsWith(engineFolder)) {
    add(code, /\.\s*Change\s*\(/g, "writer-call");
  }

  const allowed = countedUses.get(relative);
  if (allowed !== undefined && findings.length === allowed.count) {
    return;
  }
  for (const finding of findings) {
    report(lineOf(source, finding.offset), finding.rule, finding.symbol);
  }
  if (allowed !== undefined) {
    report(1, "counted-use", `${findings.length} uses, but the entry in countedUses names ${allowed.count}`);
  }
}

function runSelfTest() {
  const files = Object.fromEntries(selfTestFixtures.map((fixture) => [fixture.path, fixture.source.split("\n")]));
  const { output } = scanFixtures(scriptPath, files);
  // Two findings with the same text on one line are one line of the output.
  const actual = [...new Set([...output.matchAll(/^(\S+):(\d+): ([\w-]+): (.*)$/gm)].map(([line]) => line))]
    .map((line) => line.replace(/^(\S+):\d+: ([\w-]+): .*$/, "$1|$2"))
    .sort();
  const expected = selfTestFixtures.flatMap((fixture) => fixture.violations.map((rule) => `${fixture.path}|${rule}`)).sort();
  if (actual.join("\n") !== expected.join("\n")) {
    throw new Error(`the findings differ (${actual.length}, expected ${expected.length}).\n${output}`);
  }
  // A counted file fails with one use more and with one use less.
  const [[countedFile, { count }]] = countedUses;
  for (const uses of [count - 1, count, count + 1]) {
    const lines = Array.from({ length: uses }, () => "folder.DeleteTask(name, 0);");
    const { status } = scanFixtures(scriptPath, { [countedFile]: lines });
    if (status !== (uses === count ? 0 : 1)) {
      throw new Error(`${uses} uses in ${countedFile}: exit ${status}, but the entry names ${count}.`);
    }
  }
  testGuardFrame(scriptPath, guard);
  console.log(`check-task-writer self-test: ${actual.length} findings across ${selfTestFixtures.length} fixtures.`);
}

const guard = {
  name: "check-task-writer",
  usage,
  repoRoot: path.resolve(path.dirname(scriptPath), ".."),
  writers: [writerFile, managerFile, ...countedUses.keys()],
  allowlists: [selfAllowlist],
  scanFile,
  selfTest: runSelfTest,
  passed: "no change to the Task Scheduler outside the task writer and its counted test helpers",
};

process.exitCode = runGuard(guard);
