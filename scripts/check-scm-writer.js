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
  // SG-6 to SG-9 in docs/failure-modes/quality-gate.md: forms that hide the code after them.
  {
    path: "src/DirectiveText.cs",
    source: "#region The user's services\nNativeMethods.DeleteService(handle);\n#endregion\nconst char Quote = 'q';",
    violations: ["native-write"],
  },
  {
    path: "src/DisabledText.cs",
    source: "#if NEVER\nit's prose, not code\n#endif\nNativeMethods.DeleteService(handle);\nconst char Quote = 'q';",
    violations: ["native-write"],
  },
  {
    path: "src/InterpolatedRaw.cs",
    source: 'var text = $"""5" {name} DeleteService(x)""";\nNativeMethods.DeleteService(handle);\nvar json = $$"""{"a": "{{name}}"}""";\nNativeMethods.CreateServiceW(manager);',
    violations: ["native-write", "native-write"],
  },
  {
    path: "src/InterpolationHole.cs",
    source: 'var text = $"{NativeMethods.DeleteService(handle)} and {{DeleteService(handle)}}";',
    violations: ["native-write"],
  },
  {
    path: "scripts/HereString.ps1",
    source: "$text = @'\nThe user's text\n'@\nStop-Service -Name $name",
    violations: ["process-write"],
  },
  // SG-13: a batch file hands its PowerShell commands on, with or without quotes.
  {
    path: "scripts/BatchPowerShell.cmd",
    source: "@echo off\nrem Stop-Service Demo\npowershell -NoProfile -Command Stop-Service Demo\npowershell -NoProfile -Command \"Set-Service -Name Demo -StartupType Disabled\"\npowershell -NoProfile -Command \"Get-Service Demo\"",
    violations: ["process-write", "process-write"],
  },
  {
    path: "scripts/BatchCim.bat",
    source: "powershell -Command \"Invoke-CimMethod -ClassName Win32_Service -MethodName StopService\"",
    violations: ["process-write"],
  },
];

import { readFileSync } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { lineOf, tokenizeCSharp, tokenizeScript } from "./lib/source-tokens.js";
import {
  Allowlist,
  GUARD_OPTIONS_HELP,
  isNativeMethods,
  runGuard,
  scanFixtures,
  scriptKind,
  testGuardFrame,
} from "./lib/writer-guard.js";

const scriptPath = fileURLToPath(import.meta.url);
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
const selfAllowlist = new Allowlist("selfAllowlist", [
  ["scripts/check-scm-writer.js", "Contains the checker patterns and temporary self-test fixtures, not service writes."],
]);
// One entry for each allowed call or declaration, "<file> (<method>|<name>)", to find the ones that exempt nothing.
const countedFixtureUses = new Allowlist(
  "countedFixtureWriteAllowlist",
  [...countedFixtureWriteAllowlist].flatMap(([file, entry]) =>
    ["api", "entryPoint"].flatMap((category) => [...entry[category].keys()].map((key) => [`${file} (${category} ${key})`, entry.reason])),
  ),
);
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
const processLaunchPattern = /\b(?:Process\s*\.\s*Start|ProcessStartInfo|ShellExecute\w*|CreateProcess\w*|spawn(?:Sync)?|exec(?:Sync|File|FileSync)?\s*\(|Start-Process)\b/i;
const serviceExecutableLiteral = /["'](?:[^"']*[\\/])?(sc|net|wmic|installutil|powershell|pwsh|cmd)(?:\.exe)?["']/gi;
const scReadOnlyVerbs = new Set(["query", "queryex", "qc", "qdescription", "qfailure", "qfailureflag", "qtriggerinfo", "qsidtype", "qprivs", "showsid", "enumdepend", "getdisplayname", "getkeyname", "sdshow"]);

const usage = `Usage: node scripts/check-scm-writer.js [options]

Scans source and command scripts under src/, tests/, tools/, and scripts/ for service mutations.
Only ${allowedWriterFile} may contain production SCM native writes. The test service and real SCM
fixture have counted allowances scoped to exact fixture methods and declarations; calls elsewhere
remain violations.

${GUARD_OPTIONS_HELP}`;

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

// The text has the offsets of the source, so an offset in it gives the line.
function addPatternFindings(findings, text, pattern, rule, category = undefined) {
  for (const match of text.matchAll(pattern)) {
    findings.push({ rule, symbol: match[0], category, offset: match.index });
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
    countedFixtureUses.exempts(`${relative} (${finding.category === "entry-point" ? "entryPoint" : "api"} ${key})`);
    return false;
  });
}

function managedWriteFindings(code) {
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
  addPatternFindings(findings, code, controllerMemberPattern, "managed-write");

  const directControllerPattern = new RegExp(`\\bnew\\s+(?:System\\.ServiceProcess\\.)?ServiceController\\s*\\([^)]*\\)\\s*\\.\\s*(${[...serviceControllerMutations].join("|")})\\s*\\(`, "gi");
  addPatternFindings(findings, code, directControllerPattern, "managed-write");

  // A controller taken from GetServices() with no variable, such as GetServices()[0].Stop(). A call made through
  // using static ServiceController also reaches GetServices with no receiver, so this pattern does not need the type name.
  const getServicesMutationPattern = new RegExp(`\\bGetServices\\s*\\([^;]*?\\.\\s*(${[...serviceControllerMutations].join("|")})\\s*\\(`, "gi");
  addPatternFindings(findings, code, getServicesMutationPattern, "managed-write");

  if (/\b(?:System\.Configuration\.Install\.)?ServiceInstaller\b/i.test(code)) {
    const installerPattern = new RegExp(`\\.\\s*(${[...installerMutations].join("|")})\\s*\\(`, "gi");
    addPatternFindings(findings, code, installerPattern, "managed-write");
  }
  addPatternFindings(findings, code, /\bManagedInstallerClass\s*\.\s*InstallHelper\s*\(/gi, "managed-write");
  // A file that imports ManagedInstallerClass with using static calls InstallHelper with no receiver.
  if (/\busing\s+static\s+(?:global::)?(?:System\.Configuration\.Install\.)?ManagedInstallerClass\s*;/.test(code)) {
    addPatternFindings(findings, code, /(?<![\w.])InstallHelper\s*\(/gi, "managed-write");
  }

  if (/\bWin32_Service\b/i.test(code)) {
    const wmiPattern = new RegExp(`\\.\\s*(${[...wmiServiceMutations].join("|")})\\s*\\(`, "gi");
    addPatternFindings(findings, code, wmiPattern, "managed-write");
    addPatternFindings(findings, code, /\b(?:Invoke-CimMethod|Invoke-WmiMethod|InvokeMethod)\s*\(/gi, "managed-write");
  }
  return findings;
}

function serviceToolFindings(code, noComments, kind) {
  const findings = [];
  if (kind === "ps1" || kind === "bat") {
    // Quotes make no string in a batch file. The program that it starts gets their text as a command.
    const commands = kind === "bat" ? noComments : code;
    const cmdletPattern = new RegExp(`\\b(?:${[...powerShellServiceMutations].join("|")})\\b`, "gi");
    addPatternFindings(findings, commands, cmdletPattern, "process-write");
    // Invoke-CimMethod or Invoke-WmiMethod with a service write method name, such as -MethodName StopService.
    const cimServiceWritePattern = new RegExp(`\\bInvoke-(?:CimMethod|WmiMethod)\\b[^\\n;]*?-MethodName\\s+['"]?(?:${[...wmiServiceMutations].join("|")})\\b`, "gi");
    addPatternFindings(findings, noComments, cimServiceWritePattern, "process-write");
    // A call operator launches sc or net through a quoted or full path, which the code text blanks.
    const verbs = [...scWriteVerbs].join("|");
    const ampersandScWritePattern = new RegExp(`&\\s*(['"]?)(?:[^'"\\s]*[\\\\/])?sc(?:\\.exe)?\\1\\s+(?:${verbs})\\b`, "gi");
    const ampersandNetWritePattern = new RegExp(`&\\s*(['"]?)(?:[^'"\\s]*[\\\\/])?net(?:\\.exe)?\\1\\s+(?:start|stop)\\b`, "gi");
    addPatternFindings(findings, noComments, ampersandScWritePattern, "process-write");
    addPatternFindings(findings, noComments, ampersandNetWritePattern, "process-write");
    const directCommandPattern = new RegExp(`\\b(?:sc(?:\\.exe)?\\s+(?:${[...scWriteVerbs].join("|")})|net(?:\\.exe)?\\s+(?:start|stop)|wmic(?:\\.exe)?\\s+service\\b[\\s\\S]{0,100}\\bcall\\s+(?:create|change|delete|startservice|stopservice|pauseservice|resumeservice)|installutil(?:\\.exe)?\\b)`, "gi");
    addPatternFindings(findings, commands, directCommandPattern, "process-write");
  }

  if (processLaunchPattern.test(code) || processLaunchPattern.test(noComments)) {
    for (const match of noComments.matchAll(serviceExecutableLiteral)) {
      const trailing = noComments.slice(match.index + match[0].length, match.index + match[0].length + 400);
      if (isServiceWriteLaunch(match[1].toLowerCase(), trailing)) {
        findings.push({ rule: "process-write", symbol: match[0], offset: match.index });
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

// The code with the start of each string marked, so an expression that begins with a string is not empty.
function csharpStructuralView(tokens) {
  const structure = tokens.code.split("");
  for (const literal of tokens.literals) {
    structure[literal.offset] = "\u0001";
  }
  return structure.join("");
}

// The text of a string literal with its simple escapes resolved.
function literalValue(literal) {
  if (literal.raw || literal.prefix.includes("@")) {
    return literal.text;
  }
  const escapes = { n: "\n", r: "\r", t: "\t", 0: "\0" };
  return literal.text.replace(/\\(.)/gs, (_, character) => escapes[character] ?? character);
}

// The string literal that an expression starts with, or undefined.
function leadingLiteral(expression) {
  const [literal] = tokenizeCSharp(expression).literals;
  return literal?.offset === 0 ? literal : undefined;
}

// The first word of a command line. Of an interpolated string only the text before the first hole is known.
function leadingWord(literal) {
  const value = literalValue(literal);
  return (literal.prefix.includes("$") ? value.split("{")[0] : value).trim().split(/\s+/)[0]?.toLowerCase();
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

// The offset where an expression ends: a separator that is in no bracket. Strings are blank in the structural view.
function findExpressionEnd(structure, start, separator) {
  let depth = 0;
  for (let index = start; index < structure.length; index += 1) {
    const character = structure[index];
    if ("([{".includes(character)) depth += 1;
    else if (")]}".includes(character)) depth = Math.max(0, depth - 1);
    else if (character === separator && depth === 0) return index;
  }
  return structure.length;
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
  return rawSource.slice(start, findExpressionEnd(structure, start, ",")).trim();
}

function isScExecutableExpression(expression) {
  return expression !== undefined && tokenizeCSharp(expression).literals.some((literal) =>
    ["sc", "sc.exe"].includes(path.win32.basename(literalValue(literal)).toLowerCase()));
}

function isProvenReadOnlyScOperation(expression) {
  if (expression === undefined) return false;
  const trimmed = expression.trim();
  const literal = leadingLiteral(trimmed);
  if (literal === undefined || literal.prefix.includes("$") || !scReadOnlyVerbs.has(leadingWord(literal))) return false;

  const suffix = trimmed.slice(literal.end).trimStart();
  return suffix.length === 0 || (suffix.startsWith("+") && /\s$/.test(literalValue(literal)));
}

function isKnownScWriteOperation(expression) {
  if (expression === undefined) return false;
  const literal = leadingLiteral(expression.trim());
  return literal !== undefined && scWriteVerbs.has(leadingWord(literal));
}

function csharpProcessStartInfoFindings(tokens) {
  const noComments = tokens.withStrings;
  const structure = csharpStructuralView(tokens);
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
    const statementEnd = findExpressionEnd(structure, afterNew, ";");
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
      const expressionEnd = findExpressionEnd(boundStructure, expressionStart, ";");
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
        rule: "process-write",
        offset: process.start,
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
      rule: "process-write",
      offset: match.index,
      symbol: "ProcessStartInfo sc.exe operation not proven read-only",
    });
  }
  return findings;
}

function scanFile(root, relative, report) {
  if (selfAllowlist.exempts(relative)) {
    return;
  }
  const source = readFileSync(path.join(root, relative), "utf8");
  const kind = scriptKind(relative);
  // The names in NativeMethods.txt count wherever they are, so the file is read as code.
  const tokens = kind === undefined ? tokenizeCSharp(source) : tokenizeScript(source, kind);
  const { code, withStrings } = tokens;
  const findings = [];

  if (relative !== allowedWriterFile) {
    if (isNativeMethods(relative)) {
      addPatternFindings(findings, code, serviceWriteNameInNativeMethods, "native-write", "native-methods");
    } else {
      addPatternFindings(findings, code, serviceWriteName, "native-write", "api");
    }
    addPatternFindings(findings, withStrings, entryPointWriteName, "native-write", "entry-point");

    if (serviceRegistryPath.test(withStrings)) {
      if (kind === "ps1" || kind === "bat") {
        addPatternFindings(findings, code, psServiceRegistryWriteName, "registry-write");
        addPatternFindings(findings, code, /\breg(?:\.exe)?\s+(?:add|delete|import)\b/gi, "registry-write");
      } else {
        addPatternFindings(findings, code, managedRegistryWriteName, "registry-write");
      }
    }
    findings.push(...managedWriteFindings(code));
    findings.push(...serviceToolFindings(code, withStrings, kind));
    if (kind === undefined) {
      findings.push(...csharpProcessStartInfoFindings(tokens));
    }
    if (relative !== managerFile) {
      addPatternFindings(findings, code, /\b(?:ScmWriter|ScmWriterTicket)\b/g, "writer-call");
    }
  }

  for (const finding of applyCountedFixtureAllowance(relative, findings, code)) {
    report(lineOf(source, finding.offset), finding.rule, finding.symbol);
  }
}

function runSelfTest() {
  const files = Object.fromEntries(selfTestFixtures.map((fixture) => [fixture.path, fixture.source.split("\n")]));
  const { output } = scanFixtures(scriptPath, files);
  const actual = [...output.matchAll(/^(\S+):\d+: ([\w-]+): /gm)].map(([, file, rule]) => `${file}|${rule}`).sort();
  const expected = selfTestFixtures.flatMap((fixture) => fixture.violations.map((rule) => `${fixture.path}|${rule}`)).sort();
  if (actual.join("\n") !== expected.join("\n")) {
    const only = (left, right) => left.filter((item) => !right.includes(item));
    throw new Error(
      `the findings differ (${actual.length}, expected ${expected.length}).\n` +
        `Not reported: ${only(expected, actual).join(", ")}\nNot expected: ${only(actual, expected).join(", ")}\n${output}`,
    );
  }
  testGuardFrame(scriptPath, guard);
  console.log(`check-scm-writer self-test: ${actual.length} findings across ${selfTestFixtures.length} fixtures.`);
}

const guard = {
  name: "check-scm-writer",
  usage,
  repoRoot: path.resolve(path.dirname(scriptPath), ".."),
  writers: [allowedWriterFile, managerFile],
  allowlists: [selfAllowlist, countedFixtureUses],
  scanFile,
  selfTest: runSelfTest,
  passed: "no service writes outside the service writer and its counted test fixtures",
};

process.exitCode = runGuard(guard);
