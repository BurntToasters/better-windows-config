#!/usr/bin/env node
// Static guard for writes to the Windows Service Control Manager.
// Failure cases and the guard's limits are documented in docs/failure-modes/scm-engine.md.

// These fixtures define the expected behavior before the scan rules below are implemented.
const selfTestFixtures = [
  {
    path: "src/NativeBypass.cs",
    source: "NativeMethods.CreateServiceW(manager, name);",
    violations: ["native-write"],
  },
  {
    path: "src/EntryPointBypass.cs",
    source: '[DllImport("advapi32.dll", EntryPoint = "ControlService")] static extern bool Control(IntPtr h);',
    violations: ["native-write"],
  },
  {
    path: "src/LsaBypass.cs",
    source: "LsaAddAccountRights(policy, account, rights, count); LsaRemoveAccountRights(policy, account, false, rights, count);",
    violations: ["native-write", "native-write"],
  },
  {
    path: "src/ServiceRegistryBypass.cs",
    source: 'RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey("SYSTEM\\\\CurrentControlSet\\\\Services\\\\Demo", true).SetValue("Start", 4);',
    violations: ["registry-write"],
  },
  {
    path: "src/NativeMethods.txt",
    source: "CreateServiceW\nChangeServiceConfig2W",
    violations: ["native-write", "native-write"],
  },
  {
    path: "src/ManagedBypass.cs",
    source: "using System.ServiceProcess; void Write(ServiceController service) { service.Stop(); service.ChangeStartMode(ServiceStartMode.Disabled); }",
    violations: ["managed-write", "managed-write"],
  },
  {
    path: "src/InstallerBypass.cs",
    source: "new ServiceInstaller().Install(); ManagedInstallerClass.InstallHelper(args);",
    violations: ["managed-write", "managed-write"],
  },
  {
    path: "scripts/PowerShellBypass.ps1",
    source: "Set-Service -Name $name -StartupType Disabled\nRemove-Service -Name $name",
    violations: ["process-write", "process-write"],
  },
  {
    path: "scripts/NetExeBypass.cmd",
    source: "net.exe stop DemoService",
    violations: ["process-write"],
  },
  {
    path: "scripts/ScExeBypass.js",
    source: 'spawnSync("sc.exe", ["config", name, "start=", "disabled"]);',
    violations: ["process-write"],
  },
  {
    path: "src/ProcessLaunchBypass.cs",
    source: 'Process.Start(new ProcessStartInfo("sc.exe", "delete " + name));',
    violations: ["process-write"],
  },
  {
    path: "src/WmiBypass.cs",
    source: 'Win32_Service service = FindService(name); service.Change("StartMode = Disabled"); service.Delete();',
    violations: ["managed-write", "managed-write"],
  },
  {
    path: "src/WriterCallBypass.cs",
    source: "ScmWriter.ChangeConfiguration(ticket, name, update);",
    violations: ["writer-call"],
  },
  {
    path: "tests/WriterTicketBypass.cs",
    source: "ScmWriterTicket ticket = new();",
    violations: ["writer-call"],
  },
  {
    path: "tests/Bwc.Scm.TestService/Program.cs",
    source: `
      class TestService {
        private void ReportStatusLocked() { SetServiceStatus(handle, ref status); }
        private void OtherStatusMethod() { SetServiceStatus(handle, ref status); }
        [DllImport("advapi32.dll", EntryPoint = "SetServiceStatus")]
        static extern bool SetServiceStatus(IntPtr handle);
      }`,
    violations: ["native-write"],
  },
  {
    path: "tests/Bwc.E2E/Services/RealScmSandbox.cs",
    source: `
      class RealScmContractFixture {
        private void CreateOwnedService() { CreateServiceW(manager, name); }
        private void DeleteVerifiedOwnedService() { DeleteService(service); }
        private void UnownedMethod() { CreateServiceW(manager, otherName); }
      }`,
    violations: ["native-write"],
  },
  {
    path: "tests/Bwc.E2E/Services/RealScmNativeMethods.cs",
    source: `
      class NativeMethods {
        [DllImport("advapi32.dll", EntryPoint = "CreateServiceW")]
        static extern IntPtr CreateServiceW();
        [DllImport("advapi32.dll", EntryPoint = "DeleteService")]
        static extern bool DeleteService();
      }`,
    violations: [],
  },
  {
    path: "src/Bwc.Scm/Native/ScmWriter.cs",
    source: "CreateServiceW(manager, name); ChangeServiceConfigW(service, ...); ControlService(service, control, status);",
    violations: [],
  },
  {
    path: "src/Bwc.Scm/ServiceManager.cs",
    source: "ScmWriter.ChangeConfiguration(ticket, name, update);",
    violations: [],
  },
  {
    path: "src/ReadOnly.cs",
    source: "QueryServiceConfigW(service, config); QueryServiceStatusEx(service, status); service.Refresh();",
    violations: [],
  },
  {
    path: "src/CommentsAndStrings.cs",
    source: '// CreateServiceW(service);\nvar message = "ControlService was refused";\nvar url = "https://example.test";',
    violations: [],
  },
  {
    path: "scripts/ReadOnly.ps1",
    source: "Get-Service -Name $name\nsc.exe query $name",
    violations: [],
  },
  {
    path: "scripts/BenignProcess.js",
    source: 'spawnSync("sc.exe", ["query", name]);',
    violations: [],
  },
];

import { mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

const scriptPath = fileURLToPath(import.meta.url);
const scriptDir = path.dirname(scriptPath);
const repoRoot = path.resolve(scriptDir, "..");
const skippedDirectories = new Set(["bin", "obj", "node_modules", ".git"]);
const allowedWriterFile = "src/Bwc.Scm/Native/ScmWriter.cs";
const managerFile = "src/Bwc.Scm/ServiceManager.cs";
const countedFixtureWriteAllowlist = new Map([
  [
    "tests/Bwc.Scm.TestService/Program.cs",
    {
      api: new Map([
        ["ReportStatusLocked|SetServiceStatus", 1],
        ["SetServiceStatus|SetServiceStatus", 1],
      ]),
      entryPoint: new Map([["SetServiceStatus|SetServiceStatus", 1]]),
      reason: "Only the test service's status report method and its exact native declaration may report its own SCM state.",
    },
  ],
  [
    "tests/Bwc.E2E/Services/RealScmSandbox.cs",
    {
      api: new Map([
        ["CreateOwnedService|CreateServiceW", 1],
        ["DeleteVerifiedOwnedService|DeleteService", 1],
      ]),
      entryPoint: new Map(),
      reason: "Only the fixed fixture's verified create and delete methods may register or remove its run-owned services.",
    },
  ],
  [
    "tests/Bwc.E2E/Services/RealScmNativeMethods.cs",
    {
      api: new Map([
        ["CreateServiceW|CreateServiceW", 1],
        ["DeleteService|DeleteService", 1],
      ]),
      entryPoint: new Map([
        ["CreateServiceW|CreateServiceW", 1],
        ["DeleteService|DeleteService", 1],
      ]),
      reason: "Only the two exact native fixture method declarations expose service creation and deletion.",
    },
  ],
]);
const selfAllowlist = new Map([
  ["scripts/check-scm-writer.js", "Contains the checker patterns and temporary self-test fixtures, not service writes."],
]);
const sourceExtensions = new Set([".cs", ".ps1", ".psm1", ".js", ".mjs", ".cjs", ".cmd", ".bat"]);
const serviceWriteNames = [
  "CreateService(?:A|W)?",
  "ChangeServiceConfig2?(?:A|W)?",
  "DeleteService",
  "StartService(?:A|W)?",
  "ControlService(?:Ex)?(?:A|W)?",
  "SetServiceObjectSecurity",
  "SetServiceStatus",
  "LsaAddAccountRights",
  "LsaRemoveAccountRights",
];
const serviceWriteName = new RegExp(`(?<![A-Za-z0-9_])(?:${serviceWriteNames.join("|")})(?![A-Za-z0-9_])\\s*\\(`, "gi");
const serviceWriteNameInNativeMethods = new RegExp(`(?<![A-Za-z0-9_])(?:${serviceWriteNames.join("|")})(?![A-Za-z0-9_])`, "gi");
const entryPointWriteName = new RegExp(`\\bEntryPoint\\s*=\\s*["'](${serviceWriteNames.join("|")})["']`, "gi");
const serviceControllerMutations = new Set(["Start", "Stop", "Pause", "Continue", "ExecuteCommand", "ChangeStartMode"]);
const installerMutations = new Set(["Install", "Uninstall"]);
const wmiServiceMutations = new Set(["Create", "Change", "Delete", "StartService", "StopService", "PauseService", "ResumeService"]);
const powerShellServiceMutations = new Set([
  "New-Service",
  "Set-Service",
  "Remove-Service",
  "Start-Service",
  "Stop-Service",
  "Restart-Service",
  "Suspend-Service",
  "Resume-Service",
]);
const scWriteVerbs = new Set(["create", "config", "delete", "start", "stop", "pause", "continue", "failure", "failureflag", "sdset", "privs", "sidtype", "description", "triggerinfo"]);
const managedRegistryWriteName = /\b(?:SetValue|CreateSubKey|DeleteSubKey(?:Tree)?|DeleteValue)\s*\(/gi;
const serviceRegistryPath = /\bSYSTEM\\+CurrentControlSet\\+Services(?:\\|["'\s]|$)|\bSYSTEM\\+ControlSet\d+\\+Services(?:\\|["'\s]|$)/i;
const psServiceRegistryWriteName = /\b(?:Set-ItemProperty|New-ItemProperty|Remove-ItemProperty|New-Item|Remove-Item)\b/gi;
const commandScriptExtensions = new Set([".ps1", ".psm1", ".cmd", ".bat"]);
const processLaunchPattern = /\b(?:Process\s*\.\s*Start|ProcessStartInfo|ShellExecute\w*|CreateProcess\w*|spawn(?:Sync)?|exec(?:Sync|File|FileSync)?\s*\(|Start-Process)\b/i;
const serviceExecutableLiteral = /["'](?:[^"']*[\\/])?(sc|net|wmic|installutil|powershell|pwsh|cmd)(?:\.exe)?["']/gi;

const usage = `Usage: node scripts/check-scm-writer.js [options]

Scans source and command scripts under src/, tests/, tools/, and scripts/ for service mutations.
Only ${allowedWriterFile} may contain production SCM native writes. The test service and real SCM
fixture have counted allowances scoped to exact fixture methods and declarations; calls elsewhere
remain violations.

Options:
  --root <repo>   Repository root to scan (default: the script's parent folder)
  --self-test     Scan temporary fixtures and require exactly the expected findings
  --help          Show this help
`;

function parseArgs(argv) {
  const options = { root: repoRoot, selfTest: false, help: false };
  for (let index = 0; index < argv.length; index += 1) {
    const arg = argv[index];
    if (arg === "--help" || arg === "-h") {
      options.help = true;
      continue;
    }
    if (arg === "--self-test") {
      options.selfTest = true;
      continue;
    }
    if (arg === "--root") {
      const value = argv[index + 1];
      if (value === undefined || value.startsWith("--")) {
        throw new Error("Missing value for --root.");
      }
      options.root = path.resolve(value);
      index += 1;
      continue;
    }
    throw new Error(`Unknown argument: ${arg}`);
  }
  return options;
}

function listFiles(directory, results) {
  for (const entry of readdirSync(directory, { withFileTypes: true })) {
    const fullPath = path.join(directory, entry.name);
    if (entry.isDirectory()) {
      if (!skippedDirectories.has(entry.name)) {
        listFiles(fullPath, results);
      }
      continue;
    }
    if (!entry.isFile()) {
      continue;
    }
    const extension = path.extname(entry.name).toLowerCase();
    if (sourceExtensions.has(extension) || entry.name.toLowerCase() === "nativemethods.txt") {
      results.push(fullPath);
    }
  }
}

function toRelative(root, filePath) {
  return path.relative(root, filePath).split(path.sep).join("/");
}

function blankRange(characters, start, end) {
  for (let index = start; index < end; index += 1) {
    if (characters[index] !== "\n" && characters[index] !== "\r") {
      characters[index] = " ";
    }
  }
}

function stripComments(source, kind) {
  const characters = source.split("");
  let index = 0;
  let quote = null;
  let verbatim = false;
  const isPowerShell = kind === "ps";

  while (index < source.length) {
    const character = source[index];
    if (quote !== null) {
      if (quote === "`" && !isPowerShell) {
        if (character === "\\") {
          index += 2;
          continue;
        }
        if (character === quote) {
          quote = null;
        }
        index += 1;
        continue;
      }
      if (isPowerShell && character === "`" && quote === '"') {
        index += 2;
        continue;
      }
      if (!verbatim && character === "\\" && !isPowerShell) {
        index += 2;
        continue;
      }
      if (character === quote) {
        if (verbatim && source[index + 1] === quote) {
          index += 2;
          continue;
        }
        quote = null;
        verbatim = false;
      }
      index += 1;
      continue;
    }

    if (character === '"' || character === "'" || (!isPowerShell && character === "`")) {
      quote = character;
      verbatim = !isPowerShell && character === '"' && source[index - 1] === "@";
      index += 1;
      continue;
    }
    if (isPowerShell && character === "#") {
      const start = index;
      while (index < source.length && source[index] !== "\n") {
        index += 1;
      }
      blankRange(characters, start, index);
      continue;
    }
    if (isPowerShell && character === "<" && source[index + 1] === "#") {
      const start = index;
      index += 2;
      while (index < source.length && !(source[index] === "#" && source[index + 1] === ">")) {
        index += 1;
      }
      index = Math.min(index + 2, source.length);
      blankRange(characters, start, index);
      continue;
    }
    if (!isPowerShell && character === "/" && source[index + 1] === "/") {
      const start = index;
      while (index < source.length && source[index] !== "\n") {
        index += 1;
      }
      blankRange(characters, start, index);
      continue;
    }
    if (!isPowerShell && character === "/" && source[index + 1] === "*") {
      const start = index;
      index += 2;
      while (index < source.length && !(source[index] === "*" && source[index + 1] === "/")) {
        index += 1;
      }
      index = Math.min(index + 2, source.length);
      blankRange(characters, start, index);
      continue;
    }
    index += 1;
  }
  return characters.join("");
}

function blankStrings(source, kind) {
  const characters = source.split("");
  let index = 0;
  let quote = null;
  let verbatim = false;
  const isPowerShell = kind === "ps";
  while (index < source.length) {
    const character = source[index];
    if (quote === null) {
      if (character === '"' || character === "'" || (!isPowerShell && character === "`")) {
        const start = index;
        quote = character;
        verbatim = !isPowerShell && character === '"' && source[index - 1] === "@";
        index += 1;
        while (index < source.length && quote !== null) {
          const inside = source[index];
          if (isPowerShell && inside === "`" && quote === '"') {
            index += 2;
            continue;
          }
          if (!verbatim && inside === "\\" && !isPowerShell) {
            index += 2;
            continue;
          }
          if (inside === quote) {
            if (verbatim && source[index + 1] === quote) {
              index += 2;
              continue;
            }
            quote = null;
            verbatim = false;
          }
          index += 1;
        }
        blankRange(characters, start, index);
        continue;
      }
    }
    index += 1;
  }
  return characters.join("");
}

function sourceKind(relative) {
  return [".ps1", ".psm1", ".cmd", ".bat"].includes(path.extname(relative).toLowerCase()) ? "ps" : "code";
}

function lineAt(source, offset) {
  return source.slice(0, offset).split("\n").length;
}

function csharpMethodAtOffset(source, offset) {
  const declaration = /\b(?:public|private|protected|internal)\s+(?:(?:static|extern|unsafe|async|virtual|override|sealed|partial|new)\s+)*[A-Za-z_][A-Za-z0-9_<>,?.\[\]]*\s+([A-Za-z_][A-Za-z0-9_]*)\s*\([^;{}]*\)\s*\{/g;
  let selected = null;
  for (const match of source.matchAll(declaration)) {
    const openBrace = source.indexOf("{", match.index);
    let depth = 0;
    let closeBrace = -1;
    for (let index = openBrace; index < source.length; index += 1) {
      if (source[index] === "{") depth += 1;
      if (source[index] === "}") {
        depth -= 1;
        if (depth === 0) {
          closeBrace = index;
          break;
        }
      }
    }
    if (closeBrace >= offset && match.index < offset && (selected === null || match.index > selected.start)) {
      selected = { name: match[1], start: match.index, end: closeBrace };
    }
  }
  if (selected !== null) {
    return selected.name;
  }

  const start = Math.max(0, offset - 400);
  const fragment = source.slice(start, Math.min(source.length, offset + 100));
  for (const match of fragment.matchAll(/\bextern\s+[A-Za-z_][A-Za-z0-9_<>,?.\[\]]*\s+([A-Za-z_][A-Za-z0-9_]*)\s*\(/g)) {
    const nameOffset = start + match.index + match[0].lastIndexOf(match[1]);
    if (nameOffset === offset) {
      return match[1];
    }
  }

  return undefined;
}

function csharpExternNameAfter(source, offset) {
  const declaration = source.slice(offset, offset + 1200).match(/\bextern\s+[A-Za-z_][A-Za-z0-9_<>,?.\[\]]*\s+([A-Za-z_][A-Za-z0-9_]*)\s*\(/);
  return declaration?.[1];
}

function addPatternFindings(findings, relative, source, pattern, rule, sourceForLines = source, category = undefined) {
  pattern.lastIndex = 0;
  for (const match of source.matchAll(pattern)) {
    findings.push({ path: relative, rule, line: lineAt(sourceForLines, match.index), symbol: match[0], category, offset: match.index });
  }
}

function applyCountedFixtureAllowance(relative, findings, code) {
  const allowance = countedFixtureWriteAllowlist.get(relative);
  if (allowance === undefined) {
    return findings;
  }
  return findings.filter((finding) => {
    if (finding.rule !== "native-write") {
      return true;
    }
    const category = finding.category === "entry-point" ? allowance.entryPoint : allowance.api;
    if (category === undefined) {
      return true;
    }
    const symbolName = finding.category === "entry-point"
      ? finding.symbol.match(/EntryPoint\s*=\s*["']([^"']+)["']/i)?.[1]
      : finding.symbol.match(/^[A-Za-z0-9_]+/i)?.[0];
    const methodName = finding.category === "entry-point"
      ? csharpExternNameAfter(code, finding.offset)
      : csharpMethodAtOffset(code, finding.offset);
    const key = methodName === undefined || symbolName === undefined ? undefined : `${methodName}|${symbolName}`;
    const remaining = key === undefined ? undefined : category.get(key);
    if (remaining === undefined || remaining <= 0) {
      return true;
    }
    category.set(key, remaining - 1);
    return false;
  });
}

function managedWriteFindings(relative, code, source) {
  const findings = [];
  const controllerTypes = new Set(["ServiceController"]);
  const aliasPattern = /\busing\s+(\w+)\s*=\s*(?:System\.ServiceProcess\.)?ServiceController\s*;/g;
  for (const match of code.matchAll(aliasPattern)) {
    controllerTypes.add(match[1]);
  }

  const variables = new Set();
  const escapedTypes = [...controllerTypes].join("|");
  const declarationPattern = new RegExp(`\\b(?:${escapedTypes}|System\\.ServiceProcess\\.ServiceController)\\s+(\\w+)\\b`, "g");
  for (const match of code.matchAll(declarationPattern)) {
    variables.add(match[1]);
  }
  const newPattern = new RegExp(`\\b(\\w+)\\s*=\\s*new\\s+(?:${escapedTypes}|System\\.ServiceProcess\\.ServiceController)\\b`, "g");
  for (const match of code.matchAll(newPattern)) {
    variables.add(match[1]);
  }
  const controllerMemberPattern = new RegExp(`\\b(${[...variables].join("|") || "(?!)"})\\s*\\.\\s*(${[...serviceControllerMutations].join("|")})\\s*\\(`, "gi");
  addPatternFindings(findings, relative, code, controllerMemberPattern, "managed-write", source);

  const directControllerPattern = new RegExp(`\\bnew\\s+(?:System\\.ServiceProcess\\.)?ServiceController\\s*\\([^)]*\\)\\s*\\.\\s*(${[...serviceControllerMutations].join("|")})\\s*\\(`, "gi");
  addPatternFindings(findings, relative, code, directControllerPattern, "managed-write", source);

  if (/\b(?:System\.Configuration\.Install\.)?ServiceInstaller\b/i.test(code)) {
    const installerPattern = new RegExp(`\\.\\s*(${[...installerMutations].join("|")})\\s*\\(`, "gi");
    addPatternFindings(findings, relative, code, installerPattern, "managed-write", source);
  }
  addPatternFindings(findings, relative, code, /\bManagedInstallerClass\s*\.\s*InstallHelper\s*\(/gi, "managed-write", source);

  if (/\bWin32_Service\b/i.test(code)) {
    const wmiPattern = new RegExp(`\\.\\s*(${[...wmiServiceMutations].join("|")})\\s*\\(`, "gi");
    addPatternFindings(findings, relative, code, wmiPattern, "managed-write", source);
    addPatternFindings(findings, relative, code, /\b(?:Invoke-CimMethod|Invoke-WmiMethod|InvokeMethod)\s*\(/gi, "managed-write", source);
  }
  return findings;
}

function serviceToolFindings(relative, code, noComments, kind, source) {
  const findings = [];
  if (kind === "ps") {
    const cmdletPattern = new RegExp(`\\b(?:${[...powerShellServiceMutations].join("|")})\\b`, "gi");
    addPatternFindings(findings, relative, code, cmdletPattern, "process-write", source);
  }

  const extension = path.extname(relative).toLowerCase();
  if (commandScriptExtensions.has(extension)) {
    const directCommandPattern = new RegExp(`\\b(?:sc(?:\\.exe)?\\s+(?:${[...scWriteVerbs].join("|")})|net(?:\\.exe)?\\s+(?:start|stop)|wmic(?:\\.exe)?\\s+service\\b[\\s\\S]{0,100}\\bcall\\s+(?:create|change|delete|startservice|stopservice|pauseservice|resumeservice)|installutil(?:\\.exe)?\\b)`, "gi");
    addPatternFindings(findings, relative, code, directCommandPattern, "process-write", source);
  }

  if (processLaunchPattern.test(code) || processLaunchPattern.test(noComments)) {
    for (const match of noComments.matchAll(serviceExecutableLiteral)) {
      const trailing = noComments.slice(match.index + match[0].length, match.index + match[0].length + 400);
      if (isServiceWriteLaunch(match[1].toLowerCase(), trailing)) {
        findings.push({ path: relative, rule: "process-write", line: lineAt(source, match.index), symbol: match[0] });
      }
    }
  }
  return findings;
}

function isServiceWriteLaunch(executable, argumentsText) {
  const commandArgument = `(?:\\s*,\\s*)?(?:\\[\\s*)?["']?`;
  const verbExpression = [...scWriteVerbs].join("|");
  if (executable === "sc") {
    return new RegExp(`^${commandArgument}(?:${verbExpression})\\b`, "i").test(argumentsText);
  }
  if (executable === "net") {
    return new RegExp(`^${commandArgument}(?:start|stop)\\b`, "i").test(argumentsText);
  }
  if (executable === "wmic") {
    return /\bservice\b[\s\S]{0,100}\bcall\s+(?:create|change|delete|startservice|stopservice|pauseservice|resumeservice)\b/i.test(argumentsText);
  }
  if (executable === "installutil") {
    return true;
  }
  if (executable === "powershell" || executable === "pwsh") {
    return new RegExp(`\\b(?:${[...powerShellServiceMutations].join("|")})\\b`, "i").test(argumentsText);
  }
  return /\b(?:sc(?:\.exe)?\s+(?:create|config|delete|start|stop|pause|continue|failure|failureflag|sdset|privs|sidtype|description|triggerinfo)|net(?:\.exe)?\s+(?:start|stop)|wmic(?:\.exe)?\s+service\b[\s\S]{0,100}\bcall\s+(?:create|change|delete|startservice|stopservice|pauseservice|resumeservice)|installutil(?:\.exe)?\b)/i.test(argumentsText);
}

function scanFile(root, filePath) {
  const relative = toRelative(root, filePath);
  if (selfAllowlist.has(relative)) {
    return [];
  }
  const source = readFileSync(filePath, "utf8");
  const kind = sourceKind(relative);
  const noComments = stripComments(source, kind);
  const code = relative.toLowerCase().endsWith("nativemethods.txt") ? noComments : blankStrings(noComments, kind);
  const findings = [];
  const isWriter = relative === allowedWriterFile;

  if (!isWriter) {
    const isNativeMethods = relative.toLowerCase().endsWith("nativemethods.txt");
    addPatternFindings(
      findings,
      relative,
      code,
      isNativeMethods ? serviceWriteNameInNativeMethods : serviceWriteName,
      "native-write",
      source,
      isNativeMethods ? "native-methods" : "api",
    );
    addPatternFindings(findings, relative, noComments, entryPointWriteName, "native-write", source, "entry-point");

    const registryApi = kind === "ps" ? psServiceRegistryWriteName : managedRegistryWriteName;
    if (serviceRegistryPath.test(noComments)) {
      addPatternFindings(findings, relative, code, registryApi, "registry-write", source);
      if (kind === "ps") {
        addPatternFindings(findings, relative, code, /\b(?:reg(?:\.exe)?\s+(?:add|delete|import)|New-ItemProperty|Set-ItemProperty|Remove-ItemProperty)\b/gi, "registry-write", source);
      }
    }
    findings.push(...managedWriteFindings(relative, code, source));
    findings.push(...serviceToolFindings(relative, code, noComments, kind, source));
  }

  if (relative !== managerFile && relative !== allowedWriterFile) {
    addPatternFindings(findings, relative, code, /\b(?:ScmWriter|ScmWriterTicket)\b/g, "writer-call", source);
  }

  return applyCountedFixtureAllowance(relative, findings, code);
}

function scanTree(root) {
  const files = [];
  for (const directory of ["src", "tests", "tools", "scripts"]) {
    const fullPath = path.join(root, directory);
    try {
      listFiles(fullPath, files);
    } catch (error) {
      if (error?.code !== "ENOENT") {
        throw error;
      }
    }
  }
  return files.flatMap((filePath) => scanFile(root, filePath));
}

function expectedSelfTestFindings() {
  return selfTestFixtures.flatMap((fixture) => fixture.violations.map((rule) => ({ path: fixture.path, rule })));
}

function sortFindings(findings) {
  return findings.map(({ path: findingPath, rule }) => `${findingPath}|${rule}`).sort();
}

function runSelfTest() {
  const root = mkdtempSync(path.join(tmpdir(), "bwc-scm-writer-selftest-"));
  try {
    for (const fixture of selfTestFixtures) {
      const filePath = path.join(root, fixture.path);
      mkdirSync(path.dirname(filePath), { recursive: true });
      writeFileSync(filePath, fixture.source, "utf8");
    }
    const actual = scanTree(root);
    const expected = expectedSelfTestFindings();
    const actualKeys = sortFindings(actual);
    const expectedKeys = sortFindings(expected);
    if (JSON.stringify(actualKeys) !== JSON.stringify(expectedKeys)) {
      throw new Error(`SCM writer self-test mismatch.\nExpected: ${JSON.stringify(expectedKeys)}\nActual: ${JSON.stringify(actualKeys)}`);
    }
    process.stdout.write(`SCM writer self-test passed (${actual.length} findings across ${selfTestFixtures.length} fixtures).\n`);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
}

function main() {
  const options = parseArgs(process.argv.slice(2));
  if (options.help) {
    process.stdout.write(usage);
    return;
  }
  if (options.selfTest) {
    runSelfTest();
    return;
  }
  const findings = scanTree(options.root);
  if (findings.length === 0) {
    process.stdout.write("SCM writer guard passed.\n");
    return;
  }
  for (const finding of findings) {
    process.stderr.write(`${finding.path}:${finding.line}: [${finding.rule}] ${finding.symbol}\n`);
  }
  process.exitCode = 1;
}

try {
  main();
} catch (error) {
  process.stderr.write(`SCM writer guard failed: ${error instanceof Error ? error.message : String(error)}\n`);
  process.exitCode = 1;
}
