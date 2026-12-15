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
  {
    path: "src/ProcessStartInfoSplitWrite.cs",
    source: `
      using System.Diagnostics;
      var startInfo = new ProcessStartInfo();
      startInfo.FileName = "sc.exe";
      startInfo.Arguments = "config Demo start= disabled";
      Process.Start(startInfo);`,
    violations: ["process-write"],
  },
  {
    path: "src/ProcessStartInfoSplitReadOnly.cs",
    source: `
      using System.Diagnostics;
      var startInfo = new ProcessStartInfo();
      startInfo.FileName = "sc.exe";
      startInfo.Arguments = "query Demo";
      Process.Start(startInfo);`,
    violations: [],
  },
  {
    path: "src/ProcessStartInfoBoundObjects.cs",
    source: `
      using System.Diagnostics;
      var queryInfo = new ProcessStartInfo("sc.exe", "query Demo");
      var updateInfo = new ProcessStartInfo();
      updateInfo.FileName = "sc.exe";
      updateInfo.Arguments = "config Demo start= disabled";
      Process.Start(queryInfo);
      Process.Start(updateInfo);`,
    violations: ["process-write"],
  },
  {
    path: "src/ProcessStartInfoUnproven.cs",
    source: `
      using System.Diagnostics;
      Process.Start(new ProcessStartInfo("sc.exe", commandText));`,
    violations: ["process-write"],
  },
  {
    path: "src/UnrelatedProcessStartInfo.cs",
    source: `
      using System.Diagnostics;
      var startInfo = new ProcessStartInfo("helper.exe", "--check");
      Process.Start(startInfo);`,
    violations: [],
  },
  {
    path: "src/ProcessStartInfoReassignedUnsafe.cs",
    source: `
      using System.Diagnostics;
      var startInfo = new ProcessStartInfo("sc.exe", commandText);
      startInfo.Arguments = "query Demo";
      Process.Start(startInfo);`,
    violations: ["process-write"],
  },
  {
    path: "src/ProcessStartInfoConditionalArguments.cs",
    source: `
      using System.Diagnostics;
      var startInfo = new ProcessStartInfo();
      startInfo.FileName = "sc.exe";
      startInfo.Arguments = enabled ? "query Demo" : "delete Demo";
      Process.Start(startInfo);`,
    violations: ["process-write"],
  },
  {
    path: "src/ProcessStartInfoInterpolatedVerb.cs",
    source: `
      using System.Diagnostics;
      var startInfo = new ProcessStartInfo();
      startInfo.FileName = "sc.exe";
      startInfo.Arguments = $"{verb} Demo";
      Process.Start(startInfo);`,
    violations: ["process-write"],
  },
  {
    path: "src/ProcessStartInfoQueryDynamicName.cs",
    source: `
      using System.Diagnostics;
      var startInfo = new ProcessStartInfo();
      startInfo.FileName = "sc.exe";
      startInfo.Arguments = "query " + serviceName;
      Process.Start(startInfo);`,
    violations: [],
  },
  {
    path: "src/NoVariableController.cs",
    source: "internal static class NoVariableController { internal static void Stop() => ServiceController.GetServices()[0].Stop(); }",
    violations: ["managed-write"],
  },
  {
    path: "src/ServicesReadOnly.cs",
    source: "internal static class ServicesReadOnly { internal static string First() => ServiceController.GetServices()[0].DisplayName; }",
    violations: [],
  },
  {
    path: "src/StaticInstallerBypass.cs",
    source: "using static System.Configuration.Install.ManagedInstallerClass;\ninternal static class StaticInstallerBypass\n{\n    internal static void Run(string[] args) => InstallHelper(args);\n}",
    violations: ["managed-write"],
  },
  {
    path: "src/AliasControllerBypass.cs",
    source: "using Svc = global::System.ServiceProcess.ServiceController;\ninternal static class AliasControllerBypass\n{\n    internal static void Stop(Svc service) => service.Stop();\n}",
    violations: ["managed-write"],
  },
  {
    path: "src/NamespaceAliasBypass.cs",
    source: "using Proc = System.ServiceProcess;\ninternal static class NamespaceAliasBypass\n{\n    internal static void Stop(Proc::ServiceController service) => service.Stop();\n}",
    violations: ["managed-write"],
  },
  {
    path: "scripts/ModuleBypass.psm1",
    source: "Set-Service -Name $name -StartupType Disabled",
    violations: ["process-write"],
  },
  {
    path: "scripts/BatchBypass.bat",
    source: "sc.exe config %SERVICE% start= disabled",
    violations: ["process-write"],
  },
  {
    path: "scripts/AmpersandBypass.ps1",
    source: "& 'sc.exe' config Demo start= disabled\n& \"$env:SystemRoot\\System32\\net.exe\" stop Demo",
    violations: ["process-write", "process-write"],
  },
  {
    path: "scripts/CimBypass.ps1",
    source: "Invoke-CimMethod -InputObject $service -MethodName StopService\nInvoke-CimMethod -ClassName Win32_Service -MethodName Change -Arguments @{ StartMode = 'Disabled' }\nInvoke-CimMethod -InputObject $service -MethodName GetSecurityDescriptor",
    violations: ["process-write", "process-write"],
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
const scReadOnlyVerbs = new Set(["query", "queryex", "qc", "qdescription", "qfailure", "qfailureflag", "qtriggerinfo", "qsidtype", "qprivs", "showsid", "enumdepend", "getdisplayname", "getkeyname", "sdshow"]);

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
  const aliasPattern = /\busing\s+(\w+)\s*=\s*(?:global::)?(?:System\.ServiceProcess\.)?ServiceController\s*;/g;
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

  // A controller taken from GetServices() with no variable, such as GetServices()[0].Stop(). A call made through
  // using static ServiceController also reaches GetServices with no receiver, so this pattern does not need the type name.
  const getServicesMutationPattern = new RegExp(`\\bGetServices\\s*\\([^;]*?\\.\\s*(${[...serviceControllerMutations].join("|")})\\s*\\(`, "gi");
  addPatternFindings(findings, relative, code, getServicesMutationPattern, "managed-write", source);

  if (/\b(?:System\.Configuration\.Install\.)?ServiceInstaller\b/i.test(code)) {
    const installerPattern = new RegExp(`\\.\\s*(${[...installerMutations].join("|")})\\s*\\(`, "gi");
    addPatternFindings(findings, relative, code, installerPattern, "managed-write", source);
  }
  addPatternFindings(findings, relative, code, /\bManagedInstallerClass\s*\.\s*InstallHelper\s*\(/gi, "managed-write", source);
  // A file that imports ManagedInstallerClass with using static calls InstallHelper with no receiver.
  if (/\busing\s+static\s+(?:global::)?(?:System\.Configuration\.Install\.)?ManagedInstallerClass\s*;/.test(code)) {
    addPatternFindings(findings, relative, code, /(?<![\w.])InstallHelper\s*\(/gi, "managed-write", source);
  }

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
    // Invoke-CimMethod or Invoke-WmiMethod with a service write method name, such as -MethodName StopService.
    const cimServiceWritePattern = new RegExp(`\\bInvoke-(?:CimMethod|WmiMethod)\\b[^\\n;]*?-MethodName\\s+['"]?(?:${[...wmiServiceMutations].join("|")})\\b`, "gi");
    addPatternFindings(findings, relative, noComments, cimServiceWritePattern, "process-write", source);
    // A call operator launches sc or net through a quoted or full path, which the code text blanks.
    const verbs = [...scWriteVerbs].join("|");
    const ampersandScWritePattern = new RegExp(`&\\s*(['"]?)(?:[^'"\\s]*[\\\\/])?sc(?:\\.exe)?\\1\\s+(?:${verbs})\\b`, "gi");
    const ampersandNetWritePattern = new RegExp(`&\\s*(['"]?)(?:[^'"\\s]*[\\\\/])?net(?:\\.exe)?\\1\\s+(?:start|stop)\\b`, "gi");
    addPatternFindings(findings, relative, noComments, ampersandScWritePattern, "process-write", source);
    addPatternFindings(findings, relative, noComments, ampersandNetWritePattern, "process-write", source);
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

function skipCSharpString(source, index) {
  let quoteIndex = index;
  if (source[quoteIndex] === "@" && source[quoteIndex + 1] === '"') quoteIndex += 1;
  else if (source[quoteIndex] === "$" && source[quoteIndex + 1] === '"') quoteIndex += 1;
  else if (source[quoteIndex] === "$" && source[quoteIndex + 1] === "@" && source[quoteIndex + 2] === '"') quoteIndex += 2;
  if (source[quoteIndex] !== '"') return index;

  const verbatim = source[index] === "@" || (source[index] === "$" && source[index + 1] === "@");
  let cursor = quoteIndex + 1;
  while (cursor < source.length) {
    if (verbatim && source[cursor] === '"' && source[cursor + 1] === '"') {
      cursor += 2;
      continue;
    }
    if (!verbatim && source[cursor] === "\\") {
      cursor += 2;
      continue;
    }
    if (source[cursor] === '"') return cursor + 1;
    cursor += 1;
  }
  return source.length;
}

function csharpStructuralView(source) {
  const structure = blankStrings(source, "code").split("");
  for (let index = 0; index < source.length; index += 1) {
    const end = skipCSharpString(source, index);
    if (end === index) continue;
    structure[index] = "\u0001";
    index = end - 1;
  }
  return structure.join("");
}

function readCSharpString(source, index) {
  const start = index;
  let quoteIndex = index;
  const interpolated = source[quoteIndex] === "$";
  if (source[quoteIndex] === "@" && source[quoteIndex + 1] === '"') quoteIndex += 1;
  else if (source[quoteIndex] === "$" && source[quoteIndex + 1] === '"') quoteIndex += 1;
  else if (source[quoteIndex] === "$" && source[quoteIndex + 1] === "@" && source[quoteIndex + 2] === '"') quoteIndex += 2;
  if (source[quoteIndex] !== '"') return undefined;

  const verbatim = source[start] === "@" || (source[start] === "$" && source[start + 1] === "@");
  let cursor = quoteIndex + 1;
  let value = "";
  while (cursor < source.length) {
    const character = source[cursor];
    if (verbatim && character === '"' && source[cursor + 1] === '"') {
      value += '"';
      cursor += 2;
      continue;
    }
    if (!verbatim && character === "\\") {
      const escaped = source[cursor + 1];
      if (escaped === undefined) return undefined;
      const decoded = ({ n: "\n", r: "\r", t: "\t", "\\": "\\", '"': '"', "'": "'", "0": "\0" })[escaped];
      value += decoded ?? escaped;
      cursor += 2;
      continue;
    }
    if (character === '"') {
      return { value: interpolated ? value.split("{")[0] : value, end: cursor + 1, interpolated };
    }
    value += character;
    cursor += 1;
  }
  return undefined;
}

function splitCSharpArguments(structure, rawSource, openParen) {
  const argumentsList = [];
  let depth = 0;
  let start = openParen + 1;
  for (let index = start; index < structure.length; index += 1) {
    const character = structure[index];
    if (character === "(" || character === "[" || character === "{") depth += 1;
    else if (character === ")") {
      if (depth === 0) {
        const last = rawSource.slice(start, index).trim();
        if (last.length > 0) argumentsList.push(last);
        return { argumentsList, end: index + 1 };
      }
      depth -= 1;
    } else if (character === "]" || character === "}") depth -= 1;
    else if (character === "," && depth === 0) {
      argumentsList.push(rawSource.slice(start, index).trim());
      start = index + 1;
    }
  }
  return { argumentsList, end: structure.length };
}

function findCSharpStatementEnd(source, start) {
  let paren = 0;
  let bracket = 0;
  let brace = 0;
  for (let index = start; index < source.length; index += 1) {
    const skipped = skipCSharpString(source, index);
    if (skipped !== index) {
      index = skipped - 1;
      continue;
    }
    const character = source[index];
    if (character === "(") paren += 1;
    else if (character === ")") paren = Math.max(0, paren - 1);
    else if (character === "[") bracket += 1;
    else if (character === "]") bracket = Math.max(0, bracket - 1);
    else if (character === "{") brace += 1;
    else if (character === "}") brace = Math.max(0, brace - 1);
    else if (character === ";" && paren === 0 && bracket === 0 && brace === 0) return index;
  }
  return source.length;
}

function parseProcessStartInfoCreation(structure, rawSource, newOffset) {
  const newMatch = /\bnew\b/.exec(structure.slice(newOffset));
  if (newMatch === null) return undefined;
  let cursor = newOffset + newMatch[0].length;
  while (/\s/.test(structure[cursor] ?? "")) cursor += 1;
  const typeMatch = /^(?:(?:System\s*\.\s*Diagnostics\s*\.\s*)?ProcessStartInfo)\b/.exec(structure.slice(cursor));
  if (typeMatch !== null) {
    cursor += typeMatch[0].length;
    while (/\s/.test(structure[cursor] ?? "")) cursor += 1;
  }

  let fileName;
  let argumentsText;
  let constructorArguments = false;
  if (structure[cursor] === "(") {
    const parsed = splitCSharpArguments(structure, rawSource, cursor);
    fileName = parsed.argumentsList[0];
    argumentsText = parsed.argumentsList[1];
    constructorArguments = parsed.argumentsList.length > 1;
    cursor = parsed.end;
  }

  while (/\s/.test(structure[cursor] ?? "")) cursor += 1;
  if (structure[cursor] === "{") {
    const bodyStart = cursor + 1;
    let depth = 1;
    cursor += 1;
    for (; cursor < structure.length && depth > 0; cursor += 1) {
      if (structure[cursor] === "{") depth += 1;
      else if (structure[cursor] === "}") depth -= 1;
    }
    const bodyEnd = Math.max(bodyStart, cursor - 1);
    const initializerStructure = structure.slice(bodyStart, bodyEnd);
    const initializerRaw = rawSource.slice(bodyStart, bodyEnd);
    const initializerFileName = initializerProperty(initializerStructure, initializerRaw, "FileName");
    const initializerArguments = initializerProperty(initializerStructure, initializerRaw, "Arguments");
    fileName = initializerFileName ?? fileName;
    if (initializerArguments !== undefined) {
      argumentsText = initializerArguments;
      constructorArguments = false;
    }
  }
  return { fileName, argumentsText, constructorArguments, end: cursor };
}

function initializerProperty(structure, rawSource, propertyName) {
  const pattern = new RegExp(`(?:^|,)\\s*${propertyName}\\s*=\\s*`, "g");
  const match = pattern.exec(structure);
  if (match === null) return undefined;
  const start = match.index + match[0].length;
  let paren = 0;
  let bracket = 0;
  let brace = 0;
  for (let index = start; index < structure.length; index += 1) {
    const skipped = skipCSharpString(rawSource, index);
    if (skipped !== index) {
      index = skipped - 1;
      continue;
    }
    const character = structure[index];
    if (character === "(") paren += 1;
    else if (character === ")") paren = Math.max(0, paren - 1);
    else if (character === "[") bracket += 1;
    else if (character === "]") bracket = Math.max(0, bracket - 1);
    else if (character === "{") brace += 1;
    else if (character === "}") brace = Math.max(0, brace - 1);
    else if (character === "," && paren === 0 && bracket === 0 && brace === 0) return rawSource.slice(start, index).trim();
  }
  return rawSource.slice(start).trim();
}

function isScExecutableExpression(expression) {
  if (expression === undefined) return false;
  for (let index = 0; index < expression.length; index += 1) {
    const literal = readCSharpString(expression, index);
    if (literal === undefined) continue;
    const basename = path.win32.basename(literal.value).toLowerCase();
    if (basename === "sc.exe" || basename === "sc") return true;
    index = literal.end - 1;
  }
  return false;
}

function isProvenReadOnlyScOperation(expression) {
  if (expression === undefined) return false;
  const trimmed = expression.trim();
  const literal = readCSharpString(trimmed, 0);
  if (literal === undefined || literal.interpolated) return false;
  const operation = literal.value.trim().split(/\s+/)[0]?.toLowerCase();
  if (operation === undefined || !scReadOnlyVerbs.has(operation)) return false;

  const suffix = trimmed.slice(literal.end).trimStart();
  if (suffix.length === 0) return true;
  return suffix.startsWith("+") && /\s$/.test(literal.value);
}

function isKnownScWriteOperation(expression) {
  if (expression === undefined) return false;
  const literal = readCSharpString(expression.trim(), 0);
  if (literal === undefined) return false;
  const operation = literal.value.trim().split(/\s+/)[0]?.toLowerCase();
  return operation !== undefined && scWriteVerbs.has(operation);
}

function csharpProcessStartInfoFindings(relative, noComments, source) {
  if (path.extname(relative).toLowerCase() !== ".cs") return [];
  const structure = csharpStructuralView(noComments);
  const findings = [];
  const processVariables = [];
  const declarationPattern = /\b(?:(?:(?:System\s*\.\s*Diagnostics\s*\.\s*)?ProcessStartInfo)|var)\s+([A-Za-z_]\w*)\s*=\s*(new(?:\s+(?:(?:System\s*\.\s*Diagnostics\s*\.\s*)?ProcessStartInfo))?\s*)/g;
  for (const match of structure.matchAll(declarationPattern)) {
    let afterNew = match.index + match[0].length;
    while (/\s/.test(structure[afterNew] ?? "")) afterNew += 1;
    if (structure[afterNew] !== "(" && structure[afterNew] !== "{") continue;
    const creationStart = match.index + match[0].lastIndexOf("new");
    const creation = parseProcessStartInfoCreation(structure, noComments, creationStart);
    if (creation === undefined) continue;
    const statementEnd = findCSharpStatementEnd(noComments, afterNew);
    processVariables.push({
      name: match[1],
      start: match.index,
      assignmentStart: Math.min(statementEnd + 1, noComments.length),
      fileNameExpressions: creation.fileName === undefined ? [] : [creation.fileName],
      argumentExpressions: creation.argumentsText === undefined ? [] : [{
        expression: creation.argumentsText,
        constructor: creation.constructorArguments,
      }],
    });
  }

  processVariables.sort((left, right) => left.start - right.start);
  for (let index = 0; index < processVariables.length; index += 1) {
    const process = processVariables[index];
    const nextSameVariable = processVariables.slice(index + 1).find(candidate => candidate.name === process.name)?.start ?? noComments.length;
    const boundSource = noComments.slice(process.assignmentStart, nextSameVariable);
    const boundStructure = structure.slice(process.assignmentStart, nextSameVariable);
    const variable = process.name.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
    const assignmentPattern = new RegExp(`\\b${variable}\\s*\\.\\s*(FileName|Arguments)\\s*=\\s*`, "gi");
    for (const assignment of boundStructure.matchAll(assignmentPattern)) {
      const expressionStart = assignment.index + assignment[0].length;
      const expressionEnd = findCSharpStatementEnd(boundSource, expressionStart);
      const expression = boundSource.slice(expressionStart, expressionEnd).trim();
      if (assignment[1].toLowerCase() === "filename") process.fileNameExpressions.push(expression);
      else process.argumentExpressions.push({ expression, constructor: false });
    }

    const argumentListPattern = new RegExp(`\\b${variable}\\s*\\.\\s*ArgumentList\\s*\\.\\s*Add\\s*\\(\\s*`, "gi");
    const argumentListValues = [];
    for (const add of boundStructure.matchAll(argumentListPattern)) {
      const openParen = boundStructure.indexOf("(", add.index);
      const values = splitCSharpArguments(boundStructure, boundSource, openParen);
      if (values.argumentsList.length > 0) argumentListValues.push(values.argumentsList[0]);
    }
    if (argumentListValues.length > 0) {
      if (process.argumentExpressions.length > 0) {
        process.argumentExpressions.push({ expression: undefined, constructor: false });
      } else {
        process.argumentExpressions.push({ expression: argumentListValues[0], constructor: false });
      }
    }

    const invokesSc = process.fileNameExpressions.some(isScExecutableExpression);
    const hasUnprovenArguments = process.argumentExpressions.length === 0 || process.argumentExpressions.some(({ expression, constructor }) =>
      !isProvenReadOnlyScOperation(expression) && !(constructor && isKnownScWriteOperation(expression)));
    if (invokesSc && hasUnprovenArguments) {
      findings.push({
        path: relative,
        rule: "process-write",
        line: lineAt(source, process.start),
        symbol: "ProcessStartInfo sc.exe operation not proven read-only",
      });
    }
  }

  const directCreationPattern = /\bnew\s+(?:(?:System\s*\.\s*Diagnostics\s*\.\s*)?ProcessStartInfo)\s*(?=[({])/g;
  for (const match of structure.matchAll(directCreationPattern)) {
    if (processVariables.some(process => match.index >= process.start && match.index < process.assignmentStart)) continue;
    const creation = parseProcessStartInfoCreation(structure, noComments, match.index);
    if (creation === undefined || !isScExecutableExpression(creation.fileName)
        || isProvenReadOnlyScOperation(creation.argumentsText)
        || (creation.constructorArguments && isKnownScWriteOperation(creation.argumentsText))) continue;
    findings.push({
      path: relative,
      rule: "process-write",
      line: lineAt(source, match.index),
      symbol: "ProcessStartInfo sc.exe operation not proven read-only",
    });
  }
  return findings;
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
    findings.push(...csharpProcessStartInfoFindings(relative, noComments, source));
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
