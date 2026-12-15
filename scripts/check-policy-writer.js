#!/usr/bin/env node
// Static guard for the local group policy writer (release 0.2.0, piece G0).
//
// The machine's real policy lives in %SystemRoot%\System32\GroupPolicy. The template folders are
// PolicyDefinitions (system) and %ProgramData%\BetterWindowsConfig\PolicyDefinitions (the BWC import store).
// Nothing may write them except these named files, which later pieces create under these exact names:
//
//   src/Bwc.Gpo/Store/GpoFileWriter.cs          the only GPO folder writer (atomic temp-then-replace, backup)
//   src/Bwc.Policy/Store/TemplateStoreWriter.cs the only import store writer
//   src/Bwc.Gpo/Refresh/PolicyRefresh.cs        the only file that names RefreshPolicy* and the policy COM objects
//
// Rules (docs/failure-modes/policy-writer.md has every case and how each is caught):
//   protected-write         a file-write API in src/Bwc.Gpo, Bwc.Policy, Bwc.Gpedit, Bwc.Gpedit.Editor, Bwc.Gpedit.App,
//                           Bwc.SecurityPolicy, or Bwc.Secpol.App outside the two writer files
//   protected-native-name   a native file-write name there (code or NativeMethods.txt) outside the writers
//   policy-path-write       a file-write API in a file that names GroupPolicy, GroupPolicyUsers, PolicyDefinitions,
//                           Registry.pol, gpt.ini, comment.cmtx, GptTmpl.inf, or audit.csv, unless allowlisted with a reason
//   refresh-name            RefreshPolicy, RefreshPolicyEx, ForceSyncFgPolicy, the critical section calls, or
//                           IGroupPolicyObject anywhere but PolicyRefresh.cs
//   policy-process-launch   a launch of gpupdate, secedit, auditpol, gpedit.msc, or mmc outside tools/Bwc.Oracle.Capture/Gpedit
//   writer-scope            a writer that names the other writer's folder
//
// Modeled on scripts/check-registry-writer.js: comments are stripped before matching, every allowlist entry
// records a reason, and --self-test proves each rule against a temporary tree.
import { spawnSync } from "node:child_process";
import { mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

const scriptPath = fileURLToPath(import.meta.url);
const scriptDir = path.dirname(scriptPath);
const repoRoot = path.resolve(scriptDir, "..");

const scannedRoots = ["src", "tests", "tools", "scripts"];
const skippedDirectories = new Set(["bin", "obj", "node_modules"]);
const scriptExtensions = new Map([
  [".ps1", "ps1"],
  [".js", "js"],
  [".mjs", "js"],
  [".cjs", "js"],
]);

// Projects where no file may be written, whatever the path. The two writers are the only exceptions.
const protectedPrefixes = [
  "src/Bwc.Gpo/",
  "src/Bwc.Policy/",
  "src/Bwc.Gpedit/",
  "src/Bwc.Gpedit.Editor/",
  "src/Bwc.Gpedit.App/",
  "src/Bwc.SecurityPolicy/",
  "src/Bwc.Secpol.App/",
];
const gpoWriterFile = "src/Bwc.Gpo/Store/GpoFileWriter.cs";
const templateWriterFile = "src/Bwc.Policy/Store/TemplateStoreWriter.cs";
const refreshFile = "src/Bwc.Gpo/Refresh/PolicyRefresh.cs";
// A NativeMethods.txt beside a writer may list the native calls that writer needs.
const writerNativeMethods = new Set(["src/Bwc.Gpo/Store/NativeMethods.txt", "src/Bwc.Policy/Store/NativeMethods.txt"]);
const refreshNativeMethods = "src/Bwc.Gpo/Refresh/NativeMethods.txt";
const launchAllowedPrefix = "tools/Bwc.Oracle.Capture/Gpedit/";

// Names a policy folder or file. GroupPolicy counts only as a whole word with no dot beside it, so GroupPolicyObject
// and the assembly name Microsoft.GroupPolicy.AdmTmplEditor do not match. PolicyDefinitions is case sensitive,
// because the ADMX root element is policyDefinitions.
// GptTmpl.inf (the SecEdit template) and audit.csv (the advanced audit file) are whole names, so a longer name does not match.
const gpoFolderLiteral =
  /(?<![A-Za-z0-9.])GroupPolicy(?:Users)?(?![A-Za-z0-9.])|Registry\.pol|gpt\.ini|comment\.cmtx|(?<![A-Za-z0-9.])(?:GptTmpl\.inf|audit\.csv)(?![A-Za-z0-9])/i;
const policyDefinitionsLiteral = /PolicyDefinitions/;
const policyPathPatterns = [gpoFolderLiteral, policyDefinitionsLiteral];

// Returns the earliest policy path name in text as a match, or null.
function findPolicyPath(text) {
  let best = null;
  for (const pattern of policyPathPatterns) {
    const match = text.match(pattern);
    if (match !== null && (best === null || match.index < best.index)) {
      best = match;
    }
  }

  return best;
}

// Managed write members of File and Directory. PowerShell reaches them as [System.IO.File]::Member.
const staticWriteMembers = [
  "WriteAllText",
  "WriteAllBytes",
  "WriteAllLines",
  "WriteAllTextAsync",
  "WriteAllBytesAsync",
  "WriteAllLinesAsync",
  "AppendAllText",
  "AppendAllLines",
  "AppendAllTextAsync",
  "AppendAllLinesAsync",
  "AppendText",
  "Create",
  "CreateText",
  "CreateDirectory",
  "CreateSymbolicLink",
  "CreateTempSubdirectory",
  "Delete",
  "Move",
  "Copy",
  "Replace",
  "Encrypt",
  "Decrypt",
  "OpenWrite",
  "SetAttributes",
  "SetUnixFileMode",
  "SetCreationTime",
  "SetCreationTimeUtc",
  "SetLastWriteTime",
  "SetLastWriteTimeUtc",
  "SetLastAccessTime",
  "SetLastAccessTimeUtc",
  "SetAccessControl",
];
const staticFileWrite = new RegExp(`\\b(File|Directory)\\]?\\s*(?:\\.|::)\\s*(${staticWriteMembers.join("|")})\\s*\\(`, "g");
// FileInfo and DirectoryInfo members. Delete, Create, Replace, MoveTo, CopyTo, and Open are common names on other
// types (XmlReader.Create, string.Replace), so they count only on a variable the file declares as FileInfo,
// DirectoryInfo, or FileSystemInfo, or on a new FileInfo(...) chain.
const fileInfoDeclaration = /\b(?:FileInfo|DirectoryInfo|FileSystemInfo)\??\s+(\w+)\b|\b(\w+)\s*=\s*new\s+(?:FileInfo|DirectoryInfo)\b/g;
const fileInfoChain = /\bnew\s+(?:FileInfo|DirectoryInfo)\s*\(/g;
const instanceTypedMembers = "Delete|Create|Replace|MoveTo|CopyTo|Open";
const instanceAlwaysWrite = /\.\s*(CreateText|AppendText|OpenWrite|CreateSubdirectory|SetAccessControl)\s*\(/g;
const fileModeWrite = /\bFileMode\s*\.\s*(Create|CreateNew|OpenOrCreate|Append|Truncate)\b/g;
const fileAccessWrite = /\bFileAccess\s*\.\s*(Write|ReadWrite)\b/g;
const deleteOnClose = /\bFileOptions\s*\.\s*DeleteOnClose\b/g;
// Opens that default to read and write access unless the call says FileAccess.
const newFileStream = /\bnew\s+FileStream\s*\(/g;
const fileOpen = /\bFile\s*\.\s*Open\s*\(/g;
// Writers that take a path or a stream. They count unless the argument is clearly a stream, so a writer over a
// MemoryStream, StringBuilder, or TextWriter passes and a writer over any other name is reviewed.
const pathWriterNew = /\bnew\s+(StreamWriter|XmlTextWriter)\s*\(/g;
const xmlWriterCreate = /\bXmlWriter\s*\.\s*Create\s*\(/g;
const saveCall = /\.\s*Save\s*\(/g;
const streamLikeArgument = /stream|memory|buffer|writer|builder|\bms\b|\bsb\b/i;

// Native file-write entry points. A name matches with or without the A, W, Ex, 2, and Transacted forms.
const nativeFileWritePatterns = [
  "CreateFile(?:Transacted)?(?:2|A|W)?",
  "(?:Nt|Zw)(?:CreateFile|OpenFile|WriteFile|SetInformationFile|DeleteFile)",
  "MoveFile(?:Ex|WithProgress|Transacted)?(?:A|W)?",
  "ReplaceFile(?:A|W)?",
  "DeleteFile(?:Transacted)?(?:A|W)?",
  "RemoveDirectory(?:Transacted)?(?:A|W)?",
  "CreateDirectory(?:Ex|Transacted)?(?:A|W)?",
  "CopyFile(?:Ex|2|Transacted)?(?:A|W)?",
  "CreateHardLink(?:Transacted)?(?:A|W)?",
  "CreateSymbolicLink(?:Transacted)?(?:A|W)?",
  "SetFileAttributes(?:Transacted)?(?:A|W)?",
  "SetEndOfFile",
  "SetFileTime",
  "SetFileValidData",
  "SetFileInformationByHandle",
  "WriteFile(?:Ex|Gather)?",
  "SHFileOperation(?:A|W)?",
  "SHCreateDirectory(?:Ex)?(?:A|W)?",
  "IFileOperation",
];
const nativeNameGroup = nativeFileWritePatterns.join("|");
// A member after :: can be a native interop call. Filter the one explicitly allowed managed directory API
// after matching so that other static receivers such as [NativeMethods] remain covered.
const nativeFileWriteIdentifier = new RegExp(
  `(?:(?<![.\\w])|(?<=\\b(?:PInvoke|NativeMethods|Native|Kernel32|Ntdll|Shell32)\\s*\\.\\s*))(${nativeNameGroup})\\b`,
  "g",
);
const nativeFileWriteExactName = new RegExp(`^(?:${nativeNameGroup})$`);

// Policy refresh and the policy COM objects. Only PolicyRefresh.cs may name them.
const refreshNamePattern =
  "RefreshPolicy(?:Ex)?|ForceSyncFgPolicy|EnterCriticalPolicySection|LeaveCriticalPolicySection|IGroupPolicyObject|CLSID_GroupPolicyObject";
const refreshNameIdentifier = new RegExp(`\\b(${refreshNamePattern})\\b`, "g");
const refreshNameInLine = new RegExp(`\\b(?:${refreshNamePattern})\\b`);
// CLSID_GroupPolicyObject and IID_IGroupPolicyObject, for a COM import that never spells the name.
const groupPolicyGuid = /\bEA50272[23]-A23D-11D1-A7D3-0000F87571E3\b/i;

// Keep this broad for shell-file-command detection: a process may use its instance StartInfo and Start method.
const processLaunchReference = /\bProcess(?:StartInfo)?\b|\bShellExecute\b|\bCreateProcess\w*\b/;
const directProcessLaunchReference = /\bProcess\s*\.\s*Start\b|\bProcessStartInfo\b|\bShellExecute\b|\bCreateProcess\w*\b/;
const processIdentityObserverFiles = new Set([
  "tools/Bwc.Oracle.Capture/Services/ServicesDriver.cs",
  "tools/Bwc.Oracle.Capture/Secpol/SecpolCapture.cs",
  "tools/Bwc.Oracle.Capture/Secpol/SecpolInventory.cs",
]);
const observerLaunchReference = /\.\s*Start\b|\bProcessStartInfo\b|\bShellExecute\b|\bCreateProcess\w*\b/;
const instanceProcessStart = /\.\s*Start\b/;
const scriptProcessLaunch =
  /\bchild_process\b|\bspawn(?:Sync)?\b|\bexec(?:File|Sync|FileSync)?\s*\(|\bStart-Process\b|\bProcess(?:StartInfo)?\b|\bShellExecute\b/i;
const policyToolExecutable = /^(?:(?:gpupdate|secedit|auditpol|mmc)(?:\.exe)?|(?:.*[\\/])(?:gpupdate|secedit|auditpol|mmc)\.exe|(?:.*[\\/])?gpedit\.msc)$/i;
const policyToolCommandLine =
  /^\s*(?:(?:cmd|powershell|pwsh)(?:\.exe)?\s+)?(?:(?:\/[ck]|-c(?:ommand)?)\s+)?(?:(?:\S*[\\/])(?:gpupdate|secedit|auditpol|mmc)\.exe|(?:gpupdate|secedit|auditpol|mmc)(?:\.exe)?|(?:\S*[\\/])?gpedit\.msc)(?:\s|$)/i;

// File commands handed to a shell. They count in a file that starts a process.
const shellFileCommandLiteral =
  /^\s*(?:(?:cmd|powershell|pwsh)(?:\.exe)?\s+)?(?:(?:\/[ck]|-c(?:ommand)?)\s+)?(copy|xcopy|robocopy|move|del|erase|rmdir|rd|mkdir|md|ren|rename|icacls|takeown|attrib|mklink)\s/i;

// Script writes.
const powerShellFileCmdlet =
  /\b(?:Set-Content|Add-Content|Out-File|Copy-Item|Move-Item|Remove-Item|New-Item|Rename-Item|Clear-Content|Set-Acl|Export-Clixml|Export-Csv|Tee-Object|Compress-Archive|Expand-Archive)\b/i;
const powerShellFileAlias =
  /^\s*(?:&\s*)?(?:copy|cp|cpi|move|mv|mi|del|erase|rm|rmdir|rd|ri|ren|rni|rename|md|mkdir|ni|xcopy|robocopy|icacls|takeown|attrib|mklink)\s+\S/i;
const powerShellDirectPolicyTool = /^\s*(?:&\s*)?(?:gpupdate(?:\.exe)?|secedit(?:\.exe)?|auditpol(?:\.exe)?|mmc(?:\.exe)?|gpedit\.msc)\b/i;
const nodeFsImport = /\bnode:fs\b|\brequire\(\s*["']fs["']|\bfrom\s+["']fs(?:\/promises)?["']/;
const nodeFileWriteCall =
  /\b(?:writeFile|appendFile|copyFile|cp|rm|rmdir|rename|unlink|mkdir|mkdtemp|truncate|symlink|link|chmod|utimes)(?:Sync)?\s*\(|\b(?:createWriteStream|openSync|writeSync)\s*\(/g;

// Files that may use these APIs or name these paths. Each entry records why it is exempt. An entry ending in /**
// covers the folder.
const selfAllowlist = new Map([
  [
    "scripts/check-policy-writer.js",
    "Defines the patterns this checker looks for. Its own literals are the patterns, not policy writes.",
  ],
]);

// Files that write while naming a policy path. Today the tests and the app have none, so only the oracle capture is
// listed. A test that writes a sandbox folder named GroupPolicy under a temp or run root is listed here with that reason.
const oracleCaptureReason = "oracle capture: runs only elevated by hand inside GpeditSession, which backs up and restores";
const policyPathAllowlist = new Map([
  [
    "scripts/check-registry-writer.js",
    "Writes only a temporary fixture tree under os.tmpdir() for its --self-test. Registry.pol appears only in an allowlist reason string.",
  ],
  [
    "tests/Bwc.E2E/Harness/GpoGuardTests.cs",
    "Self test of GpoGuard: writes only folders under the run's data root (DataRootFor gpo-guard), and names GptTmpl.inf as a fixture file name. The real GPO folder is never touched.",
  ],
  [
    "tests/Bwc.E2E/Installer/InstallerRollbackAndDataTests.cs",
    "Installer E2E: writes only under the run's stand-in %ProgramData% folder (a temp run folder), never the real one; PolicyDefinitions is a name it seeds there.",
  ],
  ["tools/Bwc.Oracle.Capture/Gpedit/Session/**", oracleCaptureReason],
  ["tools/Bwc.Oracle.Capture/Gpedit/Driver/**", oracleCaptureReason],
  ["tools/Bwc.Oracle.Capture/Gpedit/Matrix/**", oracleCaptureReason],
  ["tools/Bwc.Oracle.Capture/Gpedit/Probe/**", oracleCaptureReason],
  [
    "tests/Bwc.E2E/Gpedit/Interop/GpeditInteropSupport.cs",
    "Elevated interop tests: the five real GPO files are copied to memory and restored byte for byte, and the fixture templates are installed in PolicyDefinitions with the file they replace restored.",
  ],
  [
    "tests/Bwc.E2E/Secpol/SecpolLiveSaveTests.cs",
    "Elevated live-save tests: GptTmpl.inf, audit.csv and gpt.ini are copied to memory before the shipping save and restored byte for byte in finally, proven by an independent reread.",
  ],
]);
const guardedSandboxPolicyPathFiles = new Set([
  "scripts/e2e/check-secpol-template.ps1",
  "scripts/e2e/check-secpol-account-policy-template.ps1",
  "scripts/e2e/check-secpol-basic-audit-template.ps1",
  "scripts/e2e/check-secpol-advanced-audit-store.ps1",
  "scripts/e2e/check-secpol-advanced-audit-provider.ps1",
  "scripts/e2e/check-secpol-user-rights-provider.ps1",
]);
const guardedSandboxReadOnlyArtifactFiles = new Set([
  "scripts/e2e/check-secpol-security-options.ps1",
]);

function hasGuardedSandboxPolicyPathWrites(relative, source, code, withStrings) {
  if (!guardedSandboxPolicyPathFiles.has(relative)) return false;
  const isAdvancedAuditStore = relative === "scripts/e2e/check-secpol-advanced-audit-store.ps1" ||
    relative === "scripts/e2e/check-secpol-advanced-audit-provider.ps1";
  const isUserRightsProvider = relative === "scripts/e2e/check-secpol-user-rights-provider.ps1";
  const requiredCode = [
    "$ScriptRepositoryRoot",
    "$AllowedArtifactRoot",
    "$resolvedArtifactRoot",
    "$artifactPrefix",
    "$policy.EnsureWriteAllowed($gptPath)",
    "Assert-NoReparseArtifactPath $RepositoryRoot $ArtifactRoot",
    "Assert-ContainedSandbox",
    isAdvancedAuditStore ? "$policy.EnsureWriteAllowed($audit)" : "$policy.EnsureWriteAllowed($templatePath)",
  ];
  if (!requiredCode.every((fragment) => code.includes(fragment))) return false;

  // The rights check creates a unique fixture tree and its result artifact. Require reparse checks before
  // each create/write, then again afterward, so a redirected path is rejected before the filesystem operation.
  if (isUserRightsProvider) {
    const runGuard = code.indexOf("Assert-NoReparseArtifactPath $RepositoryRoot $runRoot");
    const runCreate = code.indexOf("[void][IO.Directory]::CreateDirectory((Join-Path $gpoRoot");
    const templatePolicyCheck = code.indexOf("$policy.EnsureWriteAllowed($templatePath)");
    const gptPolicyCheck = code.indexOf("$policy.EnsureWriteAllowed($gptPath)");
    const artifactGuardBeforeCreate = code.indexOf("Assert-NoReparseArtifactPath $RepositoryRoot $artifactPath");
    const artifactCreate = code.indexOf("[void][IO.Directory]::CreateDirectory($ArtifactRoot)");
    const artifactGuardBeforeWrite = code.indexOf("Assert-NoReparseArtifactPath $RepositoryRoot $artifactPath", artifactCreate + 1);
    const artifactWrite = code.indexOf("Set-Content -LiteralPath $artifactPath", artifactGuardBeforeWrite + 1);
    const artifactGuardAfterWrite = code.indexOf("Assert-NoReparseArtifactPath $RepositoryRoot $artifactPath", artifactWrite + 1);
    if (runGuard < 0 || runCreate < 0 || runGuard > runCreate ||
        templatePolicyCheck < 0 || templatePolicyCheck > runCreate || gptPolicyCheck < 0 || gptPolicyCheck > runCreate ||
        artifactGuardBeforeCreate < 0 || artifactCreate < 0 || artifactGuardBeforeCreate > artifactCreate ||
        artifactGuardBeforeWrite < 0 || artifactGuardBeforeWrite > artifactWrite ||
        artifactGuardAfterWrite < 0) return false;
  }

  // This one script seeds exact, disposable fixture files. Its exemption is active only while the script pins its
  // artifact root to the repository, verifies both GPO file paths with SandboxGpoStorePolicy, and rejects system roots.
  return /\$resolvedArtifactRoot\.StartsWith\(\$artifactPrefix\s*,/i.test(code) &&
    /GetFullPath\(\$RepositoryRoot\)\.Equals\(\$ScriptRepositoryRoot/i.test(code) &&
    /\$resolvedGpo\.StartsWith\(\$resolvedRun/i.test(code) &&
    /\$resolvedGpo\.StartsWith\(\$systemPrefix/i.test(code) &&
    /SandboxGpoStorePolicy/.test(withStrings) &&
    /System32\\GroupPolicy/.test(withStrings) &&
    (isAdvancedAuditStore ? /audit\.csv/i.test(withStrings) : /GptTmpl\.inf/.test(withStrings)) &&
    !/SystemGpoStorePolicy/.test(withStrings);
}

function hasGuardedSandboxReadOnlyArtifactWrites(relative, code, withStrings, writes) {
  if (!guardedSandboxReadOnlyArtifactFiles.has(relative)) return false;

  const writeCounts = new Map();
  for (const hit of writes) {
    writeCounts.set(hit.detail, (writeCounts.get(hit.detail) ?? 0) + 1);
  }
  if (writes.length !== 2 || writeCounts.get("Directory.CreateDirectory") !== 1 ||
      writeCounts.get("File.WriteAllText") !== 1) return false;

  const createCall = "[void][IO.Directory]::CreateDirectory($ArtifactRoot)";
  const writeCall = "[IO.File]::WriteAllText($artifactPath, $json,";
  if ((code.match(/\[void\]\[IO\.Directory\]::CreateDirectory\(\$ArtifactRoot\)/g) ?? []).length !== 1 ||
      (code.match(/\[IO\.File\]::WriteAllText\(\$artifactPath,\s*\$json,/g) ?? []).length !== 1) return false;

  const createOffset = code.indexOf(createCall);
  const writeOffset = code.indexOf(writeCall);
  const artifactRootGuard = code.lastIndexOf("Assert-NoReparsePath $repo $ArtifactRoot", createOffset);
  const artifactBeforeWrite = code.lastIndexOf("Assert-NoReparsePath $repo $artifactPath", writeOffset);
  const artifactAfterWrite = code.indexOf("Assert-NoReparsePath $repo $artifactPath", writeOffset + writeCall.length);
  if (createOffset < 0 || writeOffset < 0 || artifactRootGuard < 0 || artifactRootGuard > createOffset ||
      artifactBeforeWrite < 0 || artifactBeforeWrite > writeOffset || artifactAfterWrite < 0) return false;

  const requiredCode = [
    "$repo = [IO.Path]::GetFullPath((Resolve-Path -LiteralPath $RepositoryRoot).Path)",
    "if (-not $repo.Equals($expectedRepo, [StringComparison]::OrdinalIgnoreCase))",
    "$allowedPrefix = $allowedArtifactRoot.TrimEnd([IO.Path]::DirectorySeparatorChar)",
    "$ArtifactRoot = [IO.Path]::GetFullPath($ArtifactRoot)",
    "if (-not $ArtifactRoot.Equals($allowedArtifactRoot, [StringComparison]::OrdinalIgnoreCase) -and",
    "$ArtifactRoot.StartsWith($allowedPrefix, [StringComparison]::OrdinalIgnoreCase)",
    "function Assert-NoReparsePath",
    "$current = [IO.Path]::GetFullPath($Path)",
    "while ($current.StartsWith($Root, [StringComparison]::OrdinalIgnoreCase))",
    "[IO.File]::GetAttributes($current) -band [IO.FileAttributes]::ReparsePoint",
    "$machineStateBefore = [ordered]@{",
    "$machineStateAfter = [ordered]@{",
    "function Get-FileState",
    "[IO.File]::ReadAllBytes($Path)",
    "($machineStateBefore.template.sha256 -ceq $machineStateAfter.template.sha256)",
    "($machineStateBefore.gptIni.sha256 -ceq $machineStateAfter.gptIni.sha256)",
  ];
  if (!requiredCode.every((fragment) => code.includes(fragment))) return false;

  const readsAndRoots = /artifacts\\e2e\\secpol-security-options/.test(withStrings) &&
    /System32\\GroupPolicy/.test(withStrings) &&
    /template\s*=\s*Get-FileState\s+\$machineTemplatePath/.test(code) &&
    /gptIni\s*=\s*Get-FileState\s+\$machineIniPath/.test(code) &&
    /Add-Comparison\s+"real-machine-gpo-unchanged"/.test(withStrings);
  return readsAndRoots;
}

// Protected-scope writes that are allowed, by file. Unlike the whole-file allowlists above, an entry names exact hit
// labels, the most hits of each label the file may have, and why. A hit of any other label in the file is still a
// violation, and so is every hit of a label beyond its maximum.
const countedWriteAllowlist = new Map([
  [
    "src/Bwc.Gpedit/GpeditRootView.Editor.cs",
    {
      allowances: [{ label: ".Save over a path", max: 1 }],
      reason:
        "Bwc.Core.SettingsStore<T>.Save writes the editor's view settings (window, tree width, columns, view mode, tab) to settings.json in the BWC data root. It never reaches the GPO folder or a template folder.",
    },
  ],
  [
    "src/Bwc.Secpol.App/MainWindow.xaml.cs",
    {
      allowances: [{ label: ".Save over a path", max: 1 }],
      reason:
        "Bwc.Core.SettingsStore<T>.Save writes the Security Policy window settings (bounds and maximized state) to the app's settings file (AppPaths.SettingsFile) in the BWC data root. It never reaches the GPO folder or a template folder.",
    },
  ],
  [
    "src/Bwc.Gpedit/Save/PolicySaveStore.cs",
    {
      allowances: [{ label: ".Save over a path", max: 1 }],
      reason:
        "PolicySave.Save is the one policy save: it validates the edit and calls GpoStore.Save, which writes through GpoFileWriter under the write lock after the write policy has checked every path. This file opens no file itself and names no policy folder.",
    },
  ],
  [
    "src/Bwc.Gpo/Store/WriteLock.cs",
    {
      allowances: [
        { label: "FileMode.OpenOrCreate", max: 1 },
        { label: "Directory.CreateDirectory", max: 1 },
      ],
      reason:
        "The write lock is a file in the protected backup root. It is opened with FileAccess.Read and FileShare.None, so it creates the empty lock file and writes no data; the single CreateDirectory makes a missing sandbox backup root after the write policy has checked the path. It writes no GPO file and no template.",
    },
  ],
]);

// The SRP and Public Key providers each have one authorized Registry.pol transaction, plus one exact Public Key E2E
// sandbox seed. Every allowance requires its typed receiver and Machine-side callback, with a one-call bound.
const exactGpoStoreSaveAllowlist = new Map([
  [
    "src/Bwc.SecurityPolicy/SoftwareRestriction/SoftwareRestrictionPolicyProvider.cs",
    {
      receiver: "_store",
      max: 1,
      reason: "The declared Bwc.Gpo.Store.GpoStore receiver calls its guarded Machine-side save transaction once.",
    },
  ],
  [
    "src/Bwc.SecurityPolicy/PublicKey/PublicKeyPolicyProvider.cs",
    {
      receiver: "_store",
      max: 1,
      reason: "The provider's declared GpoStore receiver applies the sparse Public Key change in one Machine-side transaction.",
    },
  ],
  [
    "tests/Bwc.E2E/Secpol/SecpolPublicKeyProviderTests.cs",
    {
      receiver: "store",
      sandboxSeedMethod: true,
      max: 1,
      reason: "The Seed helper constructs the receiver from its SandboxGpoStorePolicy parameter and saves one fixture transaction.",
    },
  ],
]);

// Files that name a refresh API, a policy tool, or a policy COM name without calling it. Each entry says what the
// literal is.
const refreshNameAllowlist = new Map([
  [
    "tools/Bwc.Oracle.Capture/Gpedit/Probe/ProbeCommand.cs",
    "Prints a help line that says gpupdate and RefreshPolicyEx are never called. It calls neither.",
  ],
]);
const launchAllowlist = new Map([
  [
    "tests/Bwc.E2E/Gpedit/Interop/GpeditInteropSupport.cs",
    "Elevated interop tests: starts mmc.exe gpedit.msc to read the policy BWC saved, and closes only the mmc.exe this test started.",
  ],
]);

function countedUsage() {
  return [...countedWriteAllowlist]
    .map(([file, entry]) => `${file}: ${entry.allowances.map((item) => `${item.label} x${item.max}`).join(", ")}`)
    .join("; ");
}

const usage = `Usage: node scripts/check-policy-writer.js [options]

Scans every .cs, NativeMethods.txt, .ps1, .js, .mjs, and .cjs file under src/, tests/, tools/, and scripts/
(skipping bin/, obj/, and node_modules/). Fails when:
  - a file-write API appears in src/Bwc.Gpo, Bwc.Policy, Bwc.Gpedit, Bwc.Gpedit.Editor, or Bwc.Gpedit.App outside
    ${gpoWriterFile}
    and ${templateWriterFile}, except the counted allowlist: one named hit label, at most N times, in one named file
    (${countedUsage()}); any other hit in that file, or one more of that label, still fails,
  - a file-write API shares a file with a GroupPolicy, PolicyDefinitions, Registry.pol, gpt.ini, or comment.cmtx
    literal and the file is not allowlisted,
  - RefreshPolicy, RefreshPolicyEx, ForceSyncFgPolicy, the critical section calls, or IGroupPolicyObject
    appear outside ${refreshFile},
  - a file launches gpupdate, secedit, auditpol, gpedit.msc, or mmc outside ${launchAllowedPrefix}**,
  - a writer names the other writer's folder.
Comments are stripped before matching.

Options:
  --root <repo>   Repository root to scan (default: the script's parent folder)
  --self-test     Create a temporary tree with one violation of each rule and the files that must pass,
                  require the scan to report exactly the violations, then clean up.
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
      if (skippedDirectories.has(entry.name)) {
        continue;
      }

      listFiles(fullPath, results);
      continue;
    }

    if (!entry.isFile()) {
      continue;
    }

    const extension = path.extname(entry.name).toLowerCase();
    if (entry.name.endsWith(".cs") || entry.name === "NativeMethods.txt" || scriptExtensions.has(extension)) {
      results.push(fullPath);
    }
  }
}

function toRelative(root, filePath) {
  return path.relative(root, filePath).split(path.sep).join("/");
}

function allowlistReason(list, relative) {
  for (const [pattern, reason] of list) {
    if (pattern.endsWith("/**") ? relative.startsWith(pattern.slice(0, -2)) : relative === pattern) {
      return reason;
    }
  }

  return null;
}

function isProtected(relative) {
  return protectedPrefixes.some((prefix) => relative.startsWith(prefix));
}

// Walks C# source once. Returns the source with comments and literal contents blanked, plus each
// string literal with the offset where it starts. Offsets match the source, so a match in code maps to source text.
function tokenize(source) {
  const code = source.split("");
  const literals = [];
  let index = 0;

  const blank = (start, end) => {
    for (let position = start; position < end; position += 1) {
      if (code[position] !== "\n" && code[position] !== "\r") {
        code[position] = " ";
      }
    }
  };

  while (index < source.length) {
    const character = source[index];

    if (character === "/" && source[index + 1] === "/") {
      const start = index;
      while (index < source.length && source[index] !== "\n") {
        index += 1;
      }

      blank(start, index);
      continue;
    }

    if (character === "/" && source[index + 1] === "*") {
      const start = index;
      index += 2;
      while (index < source.length && !(source[index] === "*" && source[index + 1] === "/")) {
        index += 1;
      }

      index = Math.min(index + 2, source.length);
      blank(start, index);
      continue;
    }

    const literal = readStringLiteral(source, index);
    if (literal !== null) {
      literals.push({ text: literal.content, offset: index });
      blank(index, literal.end);
      index = literal.end;
      continue;
    }

    if (character === "'") {
      const end = skipQuoted(source, index, "'");
      blank(index, end);
      index = end;
      continue;
    }

    index += 1;
  }

  return { code: code.join(""), literals };
}

// Walks a script. kind is "js" or "ps1". Returns the code with comments and string contents blanked (code),
// the text with comments blanked and strings kept (withStrings), and each string literal with its offset.
function tokenizeScript(source, kind) {
  const code = source.split("");
  const withStrings = source.split("");
  const literals = [];
  const blank = (chars, start, end) => {
    for (let position = start; position < end; position += 1) {
      if (chars[position] !== "\n" && chars[position] !== "\r") {
        chars[position] = " ";
      }
    }
  };

  let index = 0;
  while (index < source.length) {
    const character = source[index];
    const next = source[index + 1];
    const isJs = kind === "js";

    if (isJs ? character === "/" && next === "/" : character === "#") {
      const start = index;
      while (index < source.length && source[index] !== "\n") {
        index += 1;
      }

      blank(code, start, index);
      blank(withStrings, start, index);
      continue;
    }

    if (isJs ? character === "/" && next === "*" : character === "<" && next === "#") {
      const start = index;
      const close = isJs ? "*/" : "#>";
      index += 2;
      while (index < source.length && !source.startsWith(close, index)) {
        index += 1;
      }

      index = Math.min(index + close.length, source.length);
      blank(code, start, index);
      blank(withStrings, start, index);
      continue;
    }

    const quoted = character === "'" || character === '"' || (isJs && character === "`");
    if (quoted) {
      // JavaScript escapes with a backslash. PowerShell escapes with a backtick in double quotes, and doubles a single quote.
      const escape = isJs ? "\\" : character === '"' ? "`" : null;
      const end = skipScriptString(source, index, character, escape);
      literals.push({ text: source.slice(index + 1, Math.max(index + 1, end - 1)), offset: index });
      blank(code, index, end);
      index = end;
      continue;
    }

    index += 1;
  }

  return { code: code.join(""), withStrings: withStrings.join(""), literals };
}

// Returns the index just past the string that starts at start. escape is the escape character, or null.
function skipScriptString(source, start, quote, escape) {
  let index = start + 1;

  while (index < source.length) {
    const character = source[index];

    if (escape !== null && character === escape) {
      index += 2;
      continue;
    }

    if (character === quote) {
      if (escape === null && source[index + 1] === quote) {
        index += 2;
        continue;
      }

      return index + 1;
    }

    index += 1;
  }

  return source.length;
}

function skipQuoted(source, start, quote) {
  let index = start + 1;

  while (index < source.length) {
    if (source[index] === "\\") {
      index += 2;
      continue;
    }

    if (source[index] === quote) {
      return index + 1;
    }

    index += 1;
  }

  return source.length;
}

// Returns { end, content } when a string literal starts at index, otherwise null.
function readStringLiteral(source, index) {
  let position = index;
  let verbatim = false;
  let interpolated = false;

  if (source[position] === "$") {
    interpolated = true;
    position += 1;
  }

  if (source[position] === "@") {
    verbatim = true;
    position += 1;
    if (!interpolated && source[position] === "$") {
      interpolated = true;
      position += 1;
    }
  }

  if (source[position] !== '"') {
    return null;
  }

  if (!interpolated && !verbatim) {
    let quoteCount = 0;
    while (source[position + quoteCount] === '"') {
      quoteCount += 1;
    }

    if (quoteCount >= 3) {
      return readRawString(source, position, quoteCount);
    }
  }

  const contentStart = position + 1;
  let cursor = contentStart;

  while (cursor < source.length) {
    const character = source[cursor];

    if (verbatim) {
      if (character === '"') {
        if (source[cursor + 1] === '"') {
          cursor += 2;
          continue;
        }

        return { end: cursor + 1, content: source.slice(contentStart, cursor).replace(/""/g, '"') };
      }

      cursor += 1;
      continue;
    }

    if (character === "\\") {
      cursor += 2;
      continue;
    }

    if (character === '"') {
      return { end: cursor + 1, content: source.slice(contentStart, cursor) };
    }

    cursor += 1;
  }

  return { end: source.length, content: source.slice(contentStart) };
}

function readRawString(source, start, quoteCount) {
  const contentStart = start + quoteCount;
  let cursor = contentStart;

  while (cursor < source.length) {
    if (source[cursor] !== '"') {
      cursor += 1;
      continue;
    }

    let runLength = 0;
    while (source[cursor + runLength] === '"') {
      runLength += 1;
    }

    if (runLength >= quoteCount) {
      return { end: cursor + runLength, content: source.slice(contentStart, cursor) };
    }

    cursor += runLength;
  }

  return { end: source.length, content: source.slice(contentStart) };
}

function lineOf(source, offset) {
  let line = 1;
  for (let position = 0; position < offset && position < source.length; position += 1) {
    if (source[position] === "\n") {
      line += 1;
    }
  }

  return line;
}

function addViolation(violations, relative, line, rule, detail) {
  const duplicate = violations.some(
    (item) => item.file === relative && item.line === line && item.rule === rule && item.detail === detail,
  );
  if (!duplicate) {
    violations.push({ file: relative, line, rule, detail });
  }
}

// Returns the argument text of the call whose "(" is at openIndex. Balanced on code, so a parenthesis in a
// literal does not count. The text comes from source, so a literal argument stays visible.
function argumentsAt(code, source, openIndex) {
  return source.slice(openIndex + 1, closeParenIndex(code, openIndex));
}

// Returns the index of the ")" that closes the "(" at openIndex, or the end of the text.
function closeParenIndex(code, openIndex) {
  let depth = 0;
  for (let position = openIndex; position < code.length; position += 1) {
    if (code[position] === "(") {
      depth += 1;
    } else if (code[position] === ")") {
      depth -= 1;
      if (depth === 0) {
        return position;
      }
    }
  }

  return code.length;
}

function firstArgumentIsLiteral(args) {
  return /^\s*(?:\$@|@\$|\$|@)?"/.test(args);
}

function isExactGpoStoreSave(relative, code, source, hit, allowance) {
  if (allowance === undefined || hit.detail !== ".Save over a path") {
    return false;
  }

  const call = /^\.\s*Save\s*\(/.exec(code.slice(hit.offset));
  if (call === null) {
    return false;
  }

  const receiver = code.slice(0, hit.offset).match(/(?:^|[^A-Za-z0-9_.$?])([A-Za-z_]\w*)\s*$/)?.[1];
  if (receiver !== allowance.receiver ||
      !/\b(?:global\s+)?using\s+Bwc\.Gpo\.Store\s*;/.test(code) ||
      /\busing\s+GpoStore\s*=/.test(code)) {
    return false;
  }

  const openIndex = hit.offset + call[0].lastIndexOf("(");
  const args = argumentsAt(code, source, openIndex);
  if (!/^\s*GpoSide\.Machine\s*,/.test(args) || !/\b(?:session|edit)\s*=>/.test(args)) {
    return false;
  }

  if (allowance.sandboxSeedMethod === true) {
    const seedMethod = /\bprivate\s+static\s+void\s+Seed\s*\(\s*SandboxGpoStorePolicy\s+policy\s*(?:,[^)]*)?\)\s*\{/g;
    let method = null;
    for (const match of code.matchAll(seedMethod)) {
      if (match.index < hit.offset) method = match;
      else break;
    }
    if (method === null) return false;

    const bodyOpen = method.index + method[0].lastIndexOf("{");
    let depth = 0;
    for (let position = bodyOpen; position < hit.offset; position += 1) {
      if (code[position] === "{") depth += 1;
      else if (code[position] === "}") {
        depth -= 1;
        if (depth === 0) return false;
      }
    }

    const methodPrefix = code.slice(bodyOpen + 1, hit.offset);
    return depth > 0 &&
      new RegExp(`\\bvar\\s+${allowance.receiver}\\s*=\\s*new\\s+GpoStore\\s*\\(\\s*policy\\s*\\)\\s*;`).test(methodPrefix);
  }

  return allowance.receiver === "_store" && /\bGpoStore\s+_store\b/.test(code);
}

// Managed file-write calls in C# or PowerShell code. Returns { offset, end, detail } for each.
function collectManagedWrites(code, source) {
  const hits = [];
  const add = (match, detail) => hits.push({ offset: match.index, end: match.index + match[0].length, detail });
  const openParen = (match) => match.index + match[0].length - 1;

  for (const match of code.matchAll(staticFileWrite)) {
    add(match, `${match[1]}.${match[2]}`);
  }

  const addInstance = (offset, end, member, open) => {
    if (member !== "Open") {
      hits.push({ offset, end, detail: `.${member}` });
    } else if (!/\bFileAccess\b/.test(argumentsAt(code, source, open))) {
      hits.push({ offset, end, detail: ".Open without FileAccess.Read" });
    }
  };

  const receivers = new Set();
  for (const match of code.matchAll(fileInfoDeclaration)) {
    receivers.add(match[1] ?? match[2]);
  }

  if (receivers.size > 0) {
    const onReceiver = new RegExp(`\\b(?:${[...receivers].join("|")})\\s*\\.\\s*(${instanceTypedMembers})\\s*\\(`, "g");
    for (const match of code.matchAll(onReceiver)) {
      addInstance(match.index, match.index + match[0].length, match[1], openParen(match));
    }
  }

  for (const match of code.matchAll(fileInfoChain)) {
    const open = openParen(match);
    const close = closeParenIndex(code, open);
    const member = /^\s*\.\s*(Delete|Create|Replace|MoveTo|CopyTo|Open)\s*\(/.exec(code.slice(close + 1));
    if (member !== null) {
      addInstance(match.index, close + member[0].length + 1, member[1], close + member[0].length);
    }
  }

  for (const match of code.matchAll(instanceAlwaysWrite)) {
    add(match, `.${match[1]}`);
  }

  for (const match of code.matchAll(fileModeWrite)) {
    add(match, `FileMode.${match[1]}`);
  }

  for (const match of code.matchAll(fileAccessWrite)) {
    add(match, `FileAccess.${match[1]}`);
  }

  for (const match of code.matchAll(deleteOnClose)) {
    add(match, "FileOptions.DeleteOnClose");
  }

  for (const [pattern, label] of [
    [newFileStream, "new FileStream"],
    [fileOpen, "File.Open"],
  ]) {
    for (const match of code.matchAll(pattern)) {
      if (!/\bFileAccess\b/.test(argumentsAt(code, source, openParen(match)))) {
        add(match, `${label} without FileAccess.Read`);
      }
    }
  }

  for (const [pattern, label] of [
    [pathWriterNew, "new "],
    [xmlWriterCreate, "XmlWriter.Create"],
    [saveCall, ".Save"],
  ]) {
    for (const match of code.matchAll(pattern)) {
      const args = argumentsAt(code, source, openParen(match));
      if (args.trim() !== "" && (firstArgumentIsLiteral(args) || !streamLikeArgument.test(args))) {
        add(match, label === "new " ? `new ${match[1]} over a path` : `${label} over a path`);
      }
    }
  }

  // A call matched twice (File.AppendText also matches .AppendText) is one hit.
  hits.sort((left, right) => left.offset - right.offset);
  const kept = [];
  let lastEnd = -1;
  for (const hit of hits) {
    if (hit.offset >= lastEnd) {
      kept.push(hit);
      lastEnd = hit.end;
    }
  }

  return kept;
}

function isManagedDirectoryCreateDirectory(code, match) {
  return (
    match[1] === "CreateDirectory" &&
    /\[(?:System\.)?IO\.Directory\]\s*::\s*$/i.test(code.slice(0, match.index))
  );
}

function nativeFileWriteMatches(code) {
  return [...code.matchAll(nativeFileWriteIdentifier)].filter(
    (match) => !isManagedDirectoryCreateDirectory(code, match),
  );
}

function collectNativeWrites(code, literals) {
  const hits = [];
  for (const match of nativeFileWriteMatches(code)) {
    hits.push({ offset: match.index, detail: match[1] });
  }

  for (const literal of literals) {
    if (nativeFileWriteExactName.test(literal.text.trim())) {
      hits.push({ offset: literal.offset, detail: literal.text.trim() });
    }
  }

  return hits;
}

function scanRefreshNames(relative, source, code, literals, violations) {
  if (relative === refreshFile || allowlistReason(refreshNameAllowlist, relative) !== null) {
    return;
  }

  for (const match of code.matchAll(refreshNameIdentifier)) {
    addViolation(violations, relative, lineOf(source, match.index), "refresh-name", match[1]);
  }

  for (const literal of literals) {
    for (const match of literal.text.matchAll(refreshNameIdentifier)) {
      addViolation(violations, relative, lineOf(source, literal.offset), "refresh-name", match[1]);
    }

    const guid = literal.text.match(groupPolicyGuid);
    if (guid !== null) {
      addViolation(violations, relative, lineOf(source, literal.offset), "refresh-name", `group policy COM GUID ${guid[0]}`);
    }
  }
}

function scanNativeMethods(relative, source, violations) {
  const lines = source.split(/\r?\n/);
  lines.forEach((rawLine, index) => {
    const line = rawLine.trim();
    if (line === "" || line.startsWith("//")) {
      return;
    }

    if (relative !== refreshNativeMethods && refreshNameInLine.test(line)) {
      addViolation(violations, relative, index + 1, "refresh-name", line);
    }

    if (isProtected(relative) && !writerNativeMethods.has(relative) && nativeFileWriteExactName.test(line)) {
      addViolation(violations, relative, index + 1, "protected-native-name", line);
    }
  });
}

// The in-memory store changes memory only, so a ship build that wired it would lose every edit. A file may name it only in
// the part of a file that is compiled in the E2E flavor alone (#if BWC_E2E, or the #else part of #if !BWC_E2E) or in a file
// under tests/. Comments and string contents are already blanked in code.
const inMemoryStoreName = /\bInMemoryPolicyEditStore\b/g;

function scanInMemoryStore(relative, source, code, violations) {
  if (relative.startsWith("tests/") || !code.includes("InMemoryPolicyEditStore")) {
    return;
  }

  // One frame for each open #if: whether the branch now being read is compiled in the E2E flavor alone.
  const stack = [];
  const lines = code.split("\n");
  lines.forEach((line, index) => {
    const directive = /^\s*#\s*(if|elif|else|endif)\b\s*(.*)$/.exec(line);
    if (directive !== null) {
      const [, word, rest] = directive;
      const condition = rest.trim();
      if (word === "if") {
        stack.push({ condition, only: condition === "BWC_E2E" });
      } else if (word === "elif") {
        const frame = stack[stack.length - 1];
        if (frame !== undefined) {
          frame.only = condition === "BWC_E2E";
        }
      } else if (word === "else") {
        const frame = stack[stack.length - 1];
        if (frame !== undefined) {
          frame.only = frame.condition === "!BWC_E2E";
        }
      } else {
        stack.pop();
      }

      return;
    }

    if (stack.some((frame) => frame.only)) {
      return;
    }

    for (const match of line.matchAll(inMemoryStoreName)) {
      addViolation(violations, relative, index + 1, "in-memory-store", match[0]);
    }
  });
}

function scanSource(relative, source, violations) {
  const { code, literals } = tokenize(source);
  const isWriter = relative === gpoWriterFile || relative === templateWriterFile;
  const inProtected = isProtected(relative);
  const hasProcess = processLaunchReference.test(code);
  const policyToolLaunchOffset = findPolicyToolLaunch(code, relative);

  const writes = collectManagedWrites(code, source).map((hit) => ({ ...hit, native: false }));
  for (const hit of collectNativeWrites(code, literals)) {
    writes.push({ ...hit, native: true });
  }

  if (hasProcess) {
    for (const literal of literals) {
      if (shellFileCommandLiteral.test(literal.text)) {
        writes.push({ offset: literal.offset, detail: `shell command ${shellCommandName(literal.text)}`, native: false });
      }
    }
  }

  if (inProtected && !isWriter) {
    // A counted allowance covers the first max hits of each of its labels; every other hit is reported.
    const counted = countedWriteAllowlist.get(relative);
    const allowedLeft = new Map((counted?.allowances ?? []).map((item) => [item.label, item.max]));
    // The SRP and Public Key providers save the Registry.pol transaction through their declared GpoStore receiver.
    // Only that exact call, with its one-call bound, is exempt, so the same file's other saves are still reported.
    const exactSave = exactGpoStoreSaveAllowlist.get(relative);
    let exactSavesUsed = 0;
    for (const hit of writes) {
      if (exactSave !== undefined && exactSavesUsed < exactSave.max &&
          !hit.native && isExactGpoStoreSave(relative, code, source, hit, exactSave)) {
        exactSavesUsed += 1;
        continue;
      }

      if (!hit.native && (allowedLeft.get(hit.detail) ?? 0) > 0) {
        allowedLeft.set(hit.detail, allowedLeft.get(hit.detail) - 1);
        continue;
      }

      addViolation(
        violations,
        relative,
        lineOf(source, hit.offset),
        hit.native ? "protected-native-name" : "protected-write",
        hit.detail,
      );
    }
  } else if (!isWriter && allowlistReason(policyPathAllowlist, relative) === null) {
    const named = literals.map((literal) => findPolicyPath(literal.text)).find((match) => match !== null);
    if (named) {
      const exactSave = exactGpoStoreSaveAllowlist.get(relative);
      let exactSavesUsed = 0;
      for (const hit of writes) {
        if (exactSave !== undefined && exactSavesUsed < exactSave.max &&
            !hit.native && isExactGpoStoreSave(relative, code, source, hit, exactSave)) {
          exactSavesUsed += 1;
          continue;
        }

        addViolation(
          violations,
          relative,
          lineOf(source, hit.offset),
          "policy-path-write",
          `${hit.detail} in a file that names ${named[0]}`,
        );
      }
    }
  }

  scanRefreshNames(relative, source, code, literals, violations);
  scanInMemoryStore(relative, source, code, violations);

  if (policyToolLaunchOffset !== null && !relative.startsWith(launchAllowedPrefix) && allowlistReason(launchAllowlist, relative) === null) {
    for (const literal of literals) {
      const text = literal.text.trim();
      if (policyToolExecutable.test(text) || policyToolCommandLine.test(literal.text)) {
        const launchOffset = policyToolLaunchOffset.kind === "instance"
          ? policyToolLaunchOffset.offset
          : literal.offset;
        addViolation(violations, relative, lineOf(source, launchOffset), "policy-process-launch", text);
      }
    }
  }

  if (relative === gpoWriterFile) {
    const named = literals.find((literal) => policyDefinitionsLiteral.test(literal.text));
    if (named) {
      addViolation(violations, relative, lineOf(source, named.offset), "writer-scope", "GpoFileWriter names PolicyDefinitions");
    }
  }

  if (relative === templateWriterFile) {
    const named = literals.find((literal) => gpoFolderLiteral.test(literal.text));
    if (named) {
      addViolation(
        violations,
        relative,
        lineOf(source, named.offset),
        "writer-scope",
        `TemplateStoreWriter names ${named.text.match(gpoFolderLiteral)[0]}`,
      );
    }
  }
}

function findPolicyToolLaunch(code, relative) {
  if (processIdentityObserverFiles.has(relative)) {
    const launch = observerLaunchReference.exec(code);
    if (launch === null) return null;
    const directLaunch = directProcessLaunchReference.exec(code);
    if (directLaunch !== null) return { kind: "direct", offset: directLaunch.index };
    return { kind: instanceProcessStart.test(launch[0]) ? "instance" : "direct", offset: launch.index };
  }

  const directLaunch = directProcessLaunchReference.exec(code);
  if (directLaunch !== null) return { kind: "direct", offset: directLaunch.index };
  const processReference = processLaunchReference.exec(code);
  if (processReference === null) return null;
  const instanceLaunch = instanceProcessStart.exec(code);
  if (instanceLaunch !== null) return { kind: "instance", offset: instanceLaunch.index };
  return { kind: "direct", offset: processReference.index };
}

function scanScript(relative, source, kind, violations) {
  const { code, withStrings, literals } = tokenizeScript(source, kind);
  const codeLines = code.split("\n");
  const writes = [];

  if (kind === "ps1") {
    for (const hit of collectManagedWrites(code, source)) {
      writes.push(hit);
    }

    codeLines.forEach((line, lineIndex) => {
      const match = line.match(powerShellFileCmdlet) ?? line.match(powerShellFileAlias);
      if (match) {
        writes.push({ offset: offsetOfLine(source, lineIndex), detail: match[0].trim().split(/\s+/)[0] });
      }
    });
  } else if (nodeFsImport.test(withStrings)) {
    for (const match of code.matchAll(nodeFileWriteCall)) {
      writes.push({ offset: match.index, detail: match[0].replace(/\s*\($/, "") });
    }
  }

  // A P/Invoke name counts wherever it is written, including inside an Add-Type string.
  for (const match of nativeFileWriteMatches(withStrings)) {
    writes.push({ offset: match.index, detail: match[1] });
  }

  if (scriptProcessLaunch.test(code)) {
    for (const literal of literals) {
      if (shellFileCommandLiteral.test(literal.text)) {
        writes.push({ offset: literal.offset, detail: `shell command ${shellCommandName(literal.text)}` });
      }
    }
  }

  const guardedSandboxPolicyWrites = hasGuardedSandboxPolicyPathWrites(relative, source, code, withStrings);
  const guardedSandboxReadOnlyArtifactWrites = hasGuardedSandboxReadOnlyArtifactWrites(
    relative,
    code,
    withStrings,
    writes,
  );

  if (allowlistReason(policyPathAllowlist, relative) === null &&
      !guardedSandboxPolicyWrites && !guardedSandboxReadOnlyArtifactWrites) {
    const named = findPolicyPath(withStrings);
    if (named) {
      for (const hit of writes) {
        addViolation(
          violations,
          relative,
          lineOf(source, hit.offset),
          "policy-path-write",
          `${hit.detail} in a file that names ${named[0]}`,
        );
      }
    }
  }

  // Refresh names count wherever they are written, including a P/Invoke name in a string.
  if (relative !== refreshFile && allowlistReason(refreshNameAllowlist, relative) === null) {
    for (const match of withStrings.matchAll(refreshNameIdentifier)) {
      addViolation(violations, relative, lineOf(source, match.index), "refresh-name", match[1]);
    }

    const guid = withStrings.match(groupPolicyGuid);
    if (guid !== null) {
      addViolation(violations, relative, lineOf(source, guid.index), "refresh-name", `group policy COM GUID ${guid[0]}`);
    }
  }

  if (!relative.startsWith(launchAllowedPrefix) && allowlistReason(launchAllowlist, relative) === null) {
    if (kind === "ps1") {
      codeLines.forEach((line, lineIndex) => {
        const match = line.match(powerShellDirectPolicyTool);
        if (match) {
          addViolation(violations, relative, lineIndex + 1, "policy-process-launch", match[0].trim().replace(/^&\s*/, ""));
        }
      });

      if (scriptProcessLaunch.test(code)) {
        for (const literal of literals) {
          const text = literal.text.trim();
          if (policyToolExecutable.test(text) || policyToolCommandLine.test(literal.text)) {
            addViolation(violations, relative, lineOf(source, literal.offset), "policy-process-launch", text);
          }
        }
      }
    } else if (scriptProcessLaunch.test(code)) {
      for (const literal of literals) {
        const text = literal.text.trim();
        if (policyToolExecutable.test(text) || policyToolCommandLine.test(literal.text)) {
          addViolation(violations, relative, lineOf(source, literal.offset), "policy-process-launch", text);
        }
      }
    }
  }
}

function shellCommandName(text) {
  return text.match(shellFileCommandLiteral)[1].toLowerCase();
}

function offsetOfLine(source, lineIndex) {
  let offset = 0;
  for (let line = 0; line < lineIndex; line += 1) {
    const next = source.indexOf("\n", offset);
    if (next === -1) {
      return source.length;
    }

    offset = next + 1;
  }

  return offset;
}

function scan(root) {
  const files = [];

  for (const scannedRoot of scannedRoots) {
    const directory = path.join(root, scannedRoot);
    try {
      listFiles(directory, files);
    } catch (error) {
      if (error.code !== "ENOENT") {
        throw error;
      }
    }
  }

  files.sort();
  const violations = [];

  for (const filePath of files) {
    const relative = toRelative(root, filePath);
    if (allowlistReason(selfAllowlist, relative) !== null) {
      continue;
    }

    const source = readFileSync(filePath, "utf8");

    if (path.basename(filePath) === "NativeMethods.txt") {
      scanNativeMethods(relative, source, violations);
      continue;
    }

    const kind = scriptExtensions.get(path.extname(filePath).toLowerCase());
    if (kind !== undefined) {
      scanScript(relative, source, kind, violations);
      continue;
    }

    scanSource(relative, source, violations);
  }

  return violations;
}

function printViolations(violations) {
  for (const violation of violations) {
    console.error(`${violation.file}:${violation.line}: ${violation.rule}: ${violation.detail}`);
  }
}

function runSelfTest() {
  const temporaryRoot = mkdtempSync(path.join(tmpdir(), "bwc-policy-writer-"));

  try {
    const fixtures = {
      // protected-write: every protected project, each kind of write API.
      "src/Bwc.Gpo/Pol/DirectWrite.cs": [
        "using System.IO;",
        "internal static class DirectWrite",
        "{",
        '    internal static void A(string p) => File.WriteAllText(p, "x");',
        "    internal static void B(string p) => File.Replace(p, p, null);",
        "    internal static void C(string p) { using var s = new FileStream(p, FileMode.Create, FileAccess.Read); }",
        "    internal static void D(string p) { using var s = new FileStream(p, FileMode.Open, FileAccess.Write); }",
        "    internal static void E(string p) { using var s = new FileStream(p, FileMode.Open); }",
        "    internal static void F(string p) => Directory.CreateDirectory(p);",
        "    internal static void G(FileInfo info) => info.Delete();",
        "    internal static void H(string p) { using var w = new StreamWriter(p); }",
        "    internal static void I(string p) => File.Move(p, p + \".bak\");",
        "    internal static void J(string p) => File.Delete(p);",
        "    internal static void K(string p) { using var s = File.Open(p, FileMode.OpenOrCreate, FileAccess.Read); }",
        "    internal static void L(XDocument document, string path) => document.Save(path);",
        "    internal static void M(FileInfo info) => info.OpenWrite();",
        "    internal static void N(string p) { using var s = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.DeleteOnClose); }",
        "    internal static void O(string p) => new FileInfo(p).Delete();",
        "}",
      ],
      "src/Bwc.Gpo/Pol/ReadOnly.cs": [
        "using System.IO;",
        "// File.WriteAllText(path) and new FileStream(path, FileMode.Create) in a comment.",
        "/* File.Delete(path); Directory.CreateDirectory(path); */",
        "internal static class ReadOnly",
        "{",
        '    internal const string Message = "File.WriteAllText is not used here.";',
        "    internal static byte[] Read(string p) => File.ReadAllBytes(p);",
        "    internal static bool Has(string p) => File.Exists(p) || Directory.Exists(p);",
        "    internal static void Open(string p) { using var s = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.Read); }",
        "    internal static void OpenAgain(string p) { using var s = File.Open(p, FileMode.Open, FileAccess.Read); }",
        "    internal static void Memory(MemoryStream memory) { using var w = new StreamWriter(memory); w.Flush(); }",
        "    internal static string Fix(string text) => text.Replace(\"a\", \"b\").Replace(\"c\", \"d\");",
        "    internal static void Copy(Stream a, Stream b) => a.CopyTo(b);",
        "    internal static void Settings(Options options) => options.Save();",
        "    internal static void Xml(XDocument document, Stream stream) => document.Save(stream);",
        "    internal static void Typed(FileInfo info, Stream s) { var r = XmlReader.Create(s); var t = \"x\".Replace(\"a\", \"b\"); long n = info.Length; }",
        "}",
      ],
      "src/Bwc.Gpo/Pol/Natives.cs": [
        "using System.Runtime.InteropServices;",
        "internal static partial class Natives",
        "{",
        '    [LibraryImport("kernel32.dll", EntryPoint = "MoveFileExW")]',
        "    internal static partial bool Move(string a, string b, int flags);",
        "    internal static extern SafeFileHandle CreateFileW(string name);",
        "    internal static bool Use(string p) => PInvoke.DeleteFile(p);",
        "    internal static bool Free(string p) => CloseHandle(p) && Directory.CreateDirectory(p) != null;",
        "}",
      ],
      "src/Bwc.Gpo/NativeMethods.txt": ["// a comment", "GetLastError", "CreateFileW", "ReplaceFile"],
      "src/Bwc.Gpo/Store/NativeMethods.txt": ["CreateFileW", "ReplaceFile", "MoveFileExW"],
      "src/Bwc.Policy/Store/NativeMethods.txt": ["CreateFileW", "ReplaceFile"],
      "src/Bwc.Gpo/Store/GpoFileWriter.cs": [
        "namespace Bwc.Gpo.Store;",
        "internal sealed class GpoFileWriter",
        "{",
        '    internal const string Folder = "GroupPolicy";',
        '    internal const string Pol = "Registry.pol";',
        "    internal void Write(string temp, string target) { File.WriteAllBytes(temp, new byte[0]); File.Replace(temp, target, target + \".bak\"); }",
        "    internal void Open(string temp) { using var s = new FileStream(temp, FileMode.Create); }",
        "}",
      ],
      "src/Bwc.SecurityPolicy/SoftwareRestriction/SoftwareRestrictionPolicyProvider.cs": [
        "using Bwc.Gpo.Store;",
        "using System.IO;",
        "namespace Bwc.SecurityPolicy.SoftwareRestriction;",
        "internal sealed class SoftwareRestrictionPolicyProvider",
        "{",
        "    private readonly GpoStore _store;",
        "    private readonly OtherStore _other;",
        "    internal void Apply(CancellationToken token) => _store.Save(GpoSide.Machine, session => { }, token);",
        "    internal void Other() => _other.Save(GpoSide.Machine, session => { });",
        '    internal void Direct(string path, byte[] bytes) => File.WriteAllBytes(Path.Combine(path, "Registry.pol"), bytes);',
        "}",
      ],
      "src/Bwc.SecurityPolicy/PublicKey/PublicKeyPolicyProvider.cs": [
        "using Bwc.Gpo.Store;",
        "using System.IO;",
        "namespace Bwc.SecurityPolicy.PublicKey;",
        "internal sealed class PublicKeyPolicyProvider",
        "{",
        "    private readonly GpoStore _store;",
        "    private readonly OtherStore _other;",
        "    internal void Apply() => _store.Save(GpoSide.Machine, edit => { });",
        "    internal void Other() => _other.Save(GpoSide.Machine, edit => { });",
        '    internal void Direct(string path, byte[] bytes) => File.WriteAllBytes(Path.Combine(path, "Registry.pol"), bytes);',
        "}",
      ],
      "tests/Bwc.E2E/Secpol/SecpolPublicKeyProviderTests.cs": [
        "using Bwc.Gpo.Store;",
        "using System.IO;",
        "internal static class PublicKeySeed",
        "{",
        "    private static void Seed(SandboxGpoStorePolicy policy)",
        "    {",
        "        var store = new GpoStore(policy);",
        "        _ = store.Save(GpoSide.Machine, edit => { });",
        "    }",
        "    private static void NonSandbox()",
        "    {",
        "        var store = new GpoStore();",
        "        _ = store.Save(GpoSide.Machine, edit => { });",
        "    }",
        "    private static void OtherReceiver(OtherStore other) => other.Save(GpoSide.Machine, edit => { });",
        '    private static void Direct(string path, byte[] bytes) => File.WriteAllBytes(Path.Combine(path, "Registry.pol"), bytes);',
        "}",
      ],
      "src/Bwc.Policy/Store/TemplateStoreWriter.cs": [
        "namespace Bwc.Policy.Store;",
        "internal sealed class TemplateStoreWriter",
        "{",
        '    internal const string Folder = "PolicyDefinitions";',
        "    internal void Write(string temp, string target) { File.Move(temp, target); Directory.CreateDirectory(target); }",
        "}",
      ],
      "src/Bwc.Policy/Admx/Copies.cs": ["internal static class Copies", "{", "    internal static void A(string p) => File.Copy(p, p);", "}"],
      "src/Bwc.Gpedit/Editor.cs": ["internal static class Editor", "{", "    internal static void A(string p) => File.Delete(p);", "}"],
      "src/Bwc.Gpedit.Editor/Saves.cs": ["internal static class Saves", "{", "    internal static void A(string p) => File.AppendAllText(p, \"x\");", "}"],
      "src/Bwc.Gpedit.App/Shell.cs": ["internal static class Shell", "{", "    internal static void A(string p) => File.Move(p, p);", "}"],
      // A folder that only starts like a protected one is not protected.
      "src/Bwc.Gpedit.Extra/Other.cs": ["internal static class Other", "{", "    internal static void A(string p) => File.WriteAllText(p, \"x\");", "}"],
      "src/Bwc.Update/Installer.cs": [
        "internal static class Installer",
        "{",
        "    internal static void A(string p) => File.Move(p, p + \".old\");",
        "    internal static extern bool MoveFileExW(string a, string b, int flags);",
        '    internal const string Hint = "gpupdate is not run by the installer.";',
        "}",
      ],
      // policy-path-write
      "src/Bwc.Other/PolicyLiteral.cs": [
        "using System.IO;",
        "internal static class PolicyLiteral",
        "{",
        '    internal static void A(byte[] b) => File.WriteAllBytes(Path.Combine(root, "GroupPolicy", "Machine", "Registry.pol"), b);',
        "    internal static void F(string p) { using var s = new FileStream(p, FileMode.Open); }",
        "}",
      ],
      // Each policy name alone is enough to make a write in the same file a violation.
      "src/Bwc.Other/Names/Users.cs": ["internal static class Users", "{", '    internal static void A() => File.Delete(@"x\\GroupPolicyUsers\\a");', "}"],
      "src/Bwc.Other/Names/Definitions.cs": [
        "internal static class Definitions",
        "{",
        '    internal static void A() => Directory.CreateDirectory(Path.Combine(data, "BetterWindowsConfig", "PolicyDefinitions"));',
        "}",
      ],
      "src/Bwc.Other/Names/Gpt.cs": ["internal static class Gpt", "{", '    internal static void A(string p) => File.Copy(p, "gpt.ini");', "}"],
      "src/Bwc.Other/Names/Comment.cs": ["internal static class Comment", "{", '    internal static void A(string p) => File.Move(p, "comment.cmtx");', "}"],
      "src/Bwc.Other/Names/Pol.cs": ["internal static class Pol", "{", '    internal static void A(byte[] b) => File.WriteAllBytes("Registry.pol", b);', "}"],
      "src/Bwc.Other/Names/Interpolated.cs": [
        "internal static class Interpolated",
        "{",
        '    internal static void A(string root) => File.WriteAllText($"{root}\\\\GroupPolicy\\\\x", "x");',
        "}",
      ],
      "tests/Fixture/Shell.cs": [
        "using System.Diagnostics;",
        "internal static class Shell",
        "{",
        '    internal static void A() => Process.Start("cmd.exe", "/c copy a C:\\\\Windows\\\\System32\\\\GroupPolicy\\\\gpt.ini");',
        "}",
      ],
      "tests/Fixture/InstanceShell.cs": [
        "using System.Diagnostics;",
        "internal static class InstanceShell",
        "{",
        '    internal static void A() { var process = new Process(); process.StartInfo.FileName = "cmd.exe"; process.StartInfo.Arguments = "/c copy a C:\\\\Windows\\\\System32\\\\GroupPolicy\\\\gpt.ini"; process.Start(); }',
        "}",
      ],
      "tests/Fixture/ReadPolicy.cs": [
        "using System.IO;",
        "internal static class ReadPolicy",
        "{",
        '    internal static byte[] Read(string root) => File.ReadAllBytes(Path.Combine(root, "GroupPolicy", "Machine", "Registry.pol"));',
        "    internal static bool Has(string root) => File.Exists(root) && Directory.Exists(root);",
        "}",
      ],
      "tests/Fixture/Sandbox.cs": [
        "using System.IO;",
        "// File.Delete(@\"C:\\Windows\\System32\\GroupPolicy\\gpt.ini\") is only a comment.",
        "internal static class Sandbox",
        "{",
        '    internal static void Scratch(string temp) => File.WriteAllText(Path.Combine(temp, "scratch.txt"), "x");',
        "}",
      ],
      "tests/Fixture/XmlName.cs": [
        "using System.IO;",
        "internal static class XmlName",
        "{",
        '    internal const string Xml = "<policyDefinitions><policyNamespaces /></policyDefinitions>";',
        '    internal const string Assembly = "Microsoft.GroupPolicy.AdmTmplEditor";',
        '    internal static void Other(string temp) => File.WriteAllText(Path.Combine(temp, "x.admx"), Xml);',
        "}",
      ],
      "tests/Fixture/ObjectName.cs": [
        "using System.IO;",
        "internal static class ObjectName",
        "{",
        '    internal const string Name = "GroupPolicyObject";',
        '    internal static void Other(string temp) => File.WriteAllText(Path.Combine(temp, "x"), Name);',
        "}",
      ],
      "tools/Bwc.Oracle.Capture/Gpedit/Session/Backup.cs": [
        "internal static class Backup",
        "{",
        '    internal static void A(string p) => File.Copy(p, @"C:\\Windows\\System32\\GroupPolicy\\Machine\\Registry.pol", true);',
        "}",
      ],
      "tools/Bwc.Oracle.Capture/Gpedit/Driver/Seed.cs": [
        "internal static class Seed",
        "{",
        '    internal static void A() => Directory.CreateDirectory(@"C:\\Windows\\PolicyDefinitions\\en-US");',
        "}",
      ],
      "tools/Bwc.Oracle.Capture/Gpedit/Matrix/Apply.cs": [
        "internal static class Apply",
        "{",
        '    internal static void A(byte[] b) => File.WriteAllBytes("Registry.pol", b);',
        "}",
      ],
      "tools/Bwc.Oracle.Capture/Gpedit/Probe/PolFiles.cs": [
        "internal static class PolFiles",
        "{",
        '    internal static void A() => File.Delete("gpt.ini");',
        "}",
      ],
      "tools/Bwc.Oracle.Capture/Services/ServicesDriver.cs": [
        "using System.Diagnostics;",
        "internal static class ServicesDriver",
        "{",
        '    internal static Process[] Find() => Process.GetProcessesByName("mmc");',
        '    internal const string SystemImage = "mmc.exe";',
        "}",
      ],
      "tools/Bwc.Oracle.Capture/Gpedit/GpeditCommands.cs": [
        "internal static class GpeditCommands",
        "{",
        '    internal static void A() => File.Delete("gpt.ini");',
        "}",
      ],
      "scripts/Fixture/Copy.ps1": [
        "# Copy-Item x C:\\Windows\\System32\\GroupPolicy is only a comment",
        "Copy-Item $a C:\\Windows\\System32\\GroupPolicy\\Machine\\Registry.pol",
        "[System.IO.File]::WriteAllText('C:\\Windows\\System32\\GroupPolicy\\gpt.ini', 'x')",
        "Set-Content -Path (Join-Path $env:ProgramData 'BetterWindowsConfig\\PolicyDefinitions\\a.admx') -Value 'x'",
        "xcopy a b",
      ],
      "scripts/Fixture/CleanWrite.ps1": [
        "# GroupPolicy and Registry.pol appear only in this comment, with Set-Content.",
        "Set-Content -Path (Join-Path $env:TEMP 'x.txt') -Value 'a'",
      ],
      "scripts/Fixture/ReadOnly.ps1": [
        "Get-Content 'C:\\Windows\\System32\\GroupPolicy\\gpt.ini'",
        "Get-ChildItem 'C:\\Windows\\System32\\GroupPolicy\\Machine'",
        "Test-Path 'C:\\Windows\\PolicyDefinitions'",
      ],
      "scripts/Fixture/Write.js": [
        "import { writeFileSync, copyFileSync } from 'node:fs';",
        "writeFileSync('C:/Windows/System32/GroupPolicy/gpt.ini', 'x');",
        "copyFileSync('a', `C:/Windows/System32/PolicyDefinitions/a.admx`);",
      ],
      "scripts/Fixture/CleanWrite.js": [
        "import { writeFileSync } from 'node:fs';",
        "// writeFileSync('C:/Windows/System32/GroupPolicy/gpt.ini') in a comment",
        "writeFileSync('x.txt', 'a');",
      ],
      "scripts/Fixture/ReadOnly.js": [
        "import { readFileSync } from 'node:fs';",
        "readFileSync('C:/Windows/System32/GroupPolicy/gpt.ini');",
        "const note = 'Registry.pol is read only';",
      ],
      "scripts/Fixture/NoFs.js": [
        "const registry = 'Registry.pol';",
        "const rename = (value) => value.rename('x');",
      ],
      // refresh-name
      "src/Bwc.Gpo/Refresh/PolicyRefresh.cs": [
        "using System.Runtime.InteropServices;",
        "internal static partial class PolicyRefresh",
        "{",
        '    [LibraryImport("userenv.dll", EntryPoint = "RefreshPolicyEx")]',
        "    internal static partial bool RefreshPolicyEx(bool machine, uint options);",
        "    internal static partial IntPtr EnterCriticalPolicySection(bool machine);",
        '    private const string Clsid = "EA502722-A23D-11d1-A7D3-0000F87571E3";',
        "    internal interface IGroupPolicyObject { }",
        "}",
      ],
      "src/Bwc.Gpo/Refresh/NativeMethods.txt": ["RefreshPolicyEx", "EnterCriticalPolicySection", "LeaveCriticalPolicySection"],
      "src/Bwc.Gpo/Refresh/OtherRefresh.cs": ["internal static class OtherRefresh", "{", "    internal static void A() => RefreshPolicyEx(true, 0);", "}"],
      "src/Fixture/Refresh.cs": [
        "using System.Runtime.InteropServices;",
        "internal static class Refresh",
        "{",
        '    [DllImport("userenv.dll")] static extern bool RefreshPolicy(bool machine);',
        "    static void A() => ForceSyncFgPolicy();",
        '    static void B(nint module) => GetProcAddress(module, "RefreshPolicyEx");',
        '    private const string Id = "EA502723-A23D-11d1-A7D3-0000F87571E3";',
        "    static void C() => LeaveCriticalPolicySection(0);",
        '    private const string Class = "CLSID_GroupPolicyObject";',
        "}",
      ],
      "src/Fixture/NativeMethods.txt": ["// RefreshPolicyEx in a comment", "EnterCriticalPolicySection", "LeaveCriticalPolicySection"],
      "src/Fixture/RefreshClean.cs": [
        "// RefreshPolicyEx and IGroupPolicyObject in a comment.",
        "/* ForceSyncFgPolicy in a block comment. */",
        "internal static class RefreshClean",
        "{",
        "    internal static void RefreshPolicyExtra() { }",
        '    internal const string Message = "GroupPolicyObject is not used here";',
        "}",
      ],
      "scripts/Fixture/Refresh.ps1": [
        "# RefreshPolicyEx in a comment",
        "Add-Type -MemberDefinition '[DllImport(\"userenv.dll\")] public static extern bool RefreshPolicy(bool m);' -Name U -Namespace N",
      ],
      "scripts/Fixture/Refresh.js": ["// RefreshPolicyEx in a comment is fine.", "const api = 'RefreshPolicyEx';"],
      // policy-process-launch
      "src/Fixture/Launch.cs": [
        "using System.Diagnostics;",
        "internal static class Launch",
        "{",
        '    internal static void A() => Process.Start("gpupdate", "/force");',
        '    internal static void B() => Process.Start(new ProcessStartInfo("secedit.exe"));',
        '    internal static void C() => Process.Start("cmd.exe", "/c gpupdate /target:computer");',
        '    internal static void D() => Process.Start("mmc.exe", "gpedit.msc");',
        '    internal static void E() => Process.Start(@"C:\\Windows\\System32\\gpupdate.exe");',
        '    internal static void G() => Process.Start("auditpol.exe", "/backup");',
        '    internal static void F() => Process.Start("notepad.exe");',
        "}",
      ],
      "src/Fixture/NoLaunch.cs": [
        "internal static class NoLaunch",
        "{",
        '    internal const string Help = "gpupdate";',
        '    internal const string Tool = "mmc.exe";',
        "}",
      ],
      "tools/Bwc.Oracle.Capture/Gpedit/Driver/Launch.cs": [
        "using System.Diagnostics;",
        "internal static class Launch",
        "{",
        '    internal static void A() => Process.Start("mmc.exe", "gpedit.msc");',
        '    internal static void B() => Process.Start("gpupdate", "/force");',
        "}",
      ],
      "tools/Bwc.Oracle.Capture/Other/Launch.cs": [
        "using System.Diagnostics;",
        "internal static class Launch",
        "{",
        '    internal static void A() => Process.Start("mmc.exe", "gpedit.msc");',
        "}",
      ],
      "tools/Bwc.Oracle.Capture/Services/Launch.cs": [
        "using System.Diagnostics;",
        "internal static class Launch",
        "{",
        '    internal static void A() => Process.Start("mmc.exe", "services.msc");',
        "}",
      ],
      "tools/Bwc.Oracle.Capture/Services/LaunchWithIdentityRead.cs": [
        "using System.Diagnostics;",
        "internal static class LaunchWithIdentityRead",
        "{",
        '    internal static Process[] Find() => Process.GetProcessesByName("mmc");',
        '    internal static void A() => Process.Start(new ProcessStartInfo("mmc.exe", "services.msc"));',
        "}",
      ],
      "tools/Bwc.Oracle.Capture/Services/InstanceStart.cs": [
        "using System.Diagnostics;",
        "internal static class InstanceStart",
        "{",
        '    internal static void A() { var process = new Process(); process.StartInfo.FileName = "mmc.exe"; process.Start(); }',
        "}",
      ],
      "tools/Bwc.Oracle.Capture/Services/InstanceStartMethodGroup.cs": [
        "using System.Diagnostics;",
        "internal static class InstanceStartMethodGroup",
        "{",
        '    internal static Action A() { Process process = new(); return process.Start; }',
        '    internal const string Target = "mmc.exe";',
        "}",
      ],
      "scripts/Fixture/Launch.ps1": [
        "# gpupdate in a comment",
        "& gpupdate /force",
        "Start-Process 'secedit.exe' -ArgumentList '/configure'",
        "Start-Process 'auditpol.exe' -ArgumentList '/backup'",
        "Write-Output 'Run gpupdate later'",
      ],
      "scripts/Fixture/Launch.js": [
        "import { execFileSync, spawnSync } from 'node:child_process';",
        "execFileSync('gpupdate', ['/force']);",
        "spawnSync('mmc.exe', ['gpedit.msc']);",
        "spawnSync('node', ['--version']);",
        "const note = 'Run gpupdate later';",
      ],
      "scripts/Fixture/NoLaunch.js": ["const help = 'gpupdate';", "const tool = 'mmc.exe';"],
      // Secpol projects are protected, and GptTmpl.inf, audit.csv, and SecEdit name policy files.
      "src/Bwc.SecurityPolicy/Fixture/DirectDelete.cs": [
        "using System.IO;",
        "internal static class DirectDelete",
        "{",
        "    internal static void A(string p) => File.Delete(p);",
        "}",
      ],
      "src/Bwc.Secpol.App/Fixture/DirectWrite.cs": [
        "using System.IO;",
        "internal static class DirectWrite",
        "{",
        '    internal static void A(string p) => File.WriteAllText(p, "x");',
        "}",
      ],
      "src/Fixture/SecEditTemplate.cs": [
        "using System.IO;",
        "internal static class SecEditTemplate",
        "{",
        '    internal static void A(string root) => File.WriteAllText(Path.Combine(root, "GptTmpl.inf"), "x");',
        "}",
      ],
      "src/Fixture/AuditCsv.cs": [
        "using System.IO;",
        "internal static class AuditCsv",
        "{",
        '    internal static void A(string root) => File.Copy(root, Path.Combine(root, "audit.csv"));',
        "}",
      ],
      "src/Fixture/SecEditLaunch.cs": [
        "using System.Diagnostics;",
        "internal static class SecEditLaunch",
        "{",
        '    internal static void A() => Process.Start("SecEdit.exe", "/export /cfg out.inf");',
        "}",
      ],
      "scripts/Fixture/SecEdit.ps1": [
        "& SecEdit.exe /export /cfg out.inf",
        "Start-Process 'SecEdit.exe' -ArgumentList '/configure'",
      ],
    };

    for (const [relative, lines] of Object.entries(fixtures)) {
      writeFixture(temporaryRoot, relative, lines);
    }

    const scopeRoot = mkdtempSync(path.join(tmpdir(), "bwc-policy-writer-scope-"));
    try {
      writeFixture(scopeRoot, gpoWriterFile, [
        "internal sealed class GpoFileWriter",
        "{",
        '    internal const string Wrong = "PolicyDefinitions";',
        "}",
      ]);
      writeFixture(scopeRoot, templateWriterFile, [
        "internal sealed class TemplateStoreWriter",
        "{",
        '    internal const string Wrong = "Registry.pol";',
        '    internal const string Folder = @"C:\\Windows\\System32\\GroupPolicy";',
        "}",
      ]);

      const scopeResult = spawnSync(process.execPath, [scriptPath, "--root", scopeRoot], { encoding: "utf8" });
      const scopeOutput = `${scopeResult.stdout ?? ""}${scopeResult.stderr ?? ""}`;
      if (scopeResult.status !== 1) {
        throw new Error(`Self-test scope tree expected exit code 1 but got ${scopeResult.status}.\n${scopeOutput}`);
      }

      for (const fragment of [
        "src/Bwc.Gpo/Store/GpoFileWriter.cs:3: writer-scope: GpoFileWriter names PolicyDefinitions",
        "src/Bwc.Policy/Store/TemplateStoreWriter.cs:3: writer-scope: TemplateStoreWriter names Registry.pol",
      ]) {
        if (!scopeOutput.includes(fragment)) {
          throw new Error(`Self-test did not report the scope violation "${fragment}".\n${scopeOutput}`);
        }
      }
    } finally {
      rmSync(scopeRoot, { recursive: true, force: true });
    }

    const result = spawnSync(process.execPath, [scriptPath, "--root", temporaryRoot], { encoding: "utf8" });
    const output = `${result.stdout ?? ""}${result.stderr ?? ""}`;

    if (result.status !== 1) {
      throw new Error(`Self-test expected exit code 1 but got ${result.status}.\n${output}`);
    }

    const expectedFragments = [
      "src/Bwc.Gpo/Pol/DirectWrite.cs:4: protected-write: File.WriteAllText",
      "src/Bwc.Gpo/Pol/DirectWrite.cs:5: protected-write: File.Replace",
      "src/Bwc.Gpo/Pol/DirectWrite.cs:6: protected-write: FileMode.Create",
      "src/Bwc.Gpo/Pol/DirectWrite.cs:7: protected-write: FileAccess.Write",
      "src/Bwc.Gpo/Pol/DirectWrite.cs:8: protected-write: new FileStream without FileAccess.Read",
      "src/Bwc.Gpo/Pol/DirectWrite.cs:9: protected-write: Directory.CreateDirectory",
      "src/Bwc.Gpo/Pol/DirectWrite.cs:10: protected-write: .Delete",
      "src/Bwc.Gpo/Pol/DirectWrite.cs:11: protected-write: new StreamWriter over a path",
      "src/Bwc.Gpo/Pol/DirectWrite.cs:12: protected-write: File.Move",
      "src/Bwc.Gpo/Pol/DirectWrite.cs:13: protected-write: File.Delete",
      "src/Bwc.Gpo/Pol/DirectWrite.cs:14: protected-write: FileMode.OpenOrCreate",
      "src/Bwc.Gpo/Pol/DirectWrite.cs:15: protected-write: .Save over a path",
      "src/Bwc.SecurityPolicy/SoftwareRestriction/SoftwareRestrictionPolicyProvider.cs:9: protected-write: .Save over a path",
      "src/Bwc.SecurityPolicy/SoftwareRestriction/SoftwareRestrictionPolicyProvider.cs:10: protected-write: File.WriteAllBytes",
      "tests/Bwc.E2E/Secpol/SecpolPublicKeyProviderTests.cs:13: policy-path-write: .Save over a path in a file that names Registry.pol",
      "tests/Bwc.E2E/Secpol/SecpolPublicKeyProviderTests.cs:15: policy-path-write: .Save over a path in a file that names Registry.pol",
      "tests/Bwc.E2E/Secpol/SecpolPublicKeyProviderTests.cs:16: policy-path-write: File.WriteAllBytes in a file that names Registry.pol",
      "src/Bwc.SecurityPolicy/PublicKey/PublicKeyPolicyProvider.cs:9: protected-write: .Save over a path",
      "src/Bwc.SecurityPolicy/PublicKey/PublicKeyPolicyProvider.cs:10: protected-write: File.WriteAllBytes",
      "src/Bwc.Gpo/Pol/DirectWrite.cs:16: protected-write: .OpenWrite",
      "src/Bwc.Gpo/Pol/DirectWrite.cs:17: protected-write: FileOptions.DeleteOnClose",
      "src/Bwc.Gpo/Pol/DirectWrite.cs:18: protected-write: .Delete",
      "src/Bwc.Gpo/Pol/Natives.cs:4: protected-native-name: MoveFileExW",
      "src/Bwc.Gpo/Pol/Natives.cs:6: protected-native-name: CreateFileW",
      "src/Bwc.Gpo/Pol/Natives.cs:7: protected-native-name: DeleteFile",
      "src/Bwc.Gpo/Pol/Natives.cs:8: protected-write: Directory.CreateDirectory",
      "src/Bwc.Gpo/NativeMethods.txt:3: protected-native-name: CreateFileW",
      "src/Bwc.Gpo/NativeMethods.txt:4: protected-native-name: ReplaceFile",
      "src/Bwc.Policy/Admx/Copies.cs:3: protected-write: File.Copy",
      "src/Bwc.Gpedit/Editor.cs:3: protected-write: File.Delete",
      "src/Bwc.Gpedit.Editor/Saves.cs:3: protected-write: File.AppendAllText",
      "src/Bwc.Gpedit.App/Shell.cs:3: protected-write: File.Move",
      "src/Bwc.Other/PolicyLiteral.cs:4: policy-path-write: File.WriteAllBytes in a file that names GroupPolicy",
      "src/Bwc.Other/PolicyLiteral.cs:5: policy-path-write: new FileStream without FileAccess.Read in a file that names GroupPolicy",
      "src/Bwc.Other/Names/Users.cs:3: policy-path-write: File.Delete in a file that names GroupPolicyUsers",
      "src/Bwc.Other/Names/Definitions.cs:3: policy-path-write: Directory.CreateDirectory in a file that names PolicyDefinitions",
      "src/Bwc.Other/Names/Gpt.cs:3: policy-path-write: File.Copy in a file that names gpt.ini",
      "src/Bwc.Other/Names/Comment.cs:3: policy-path-write: File.Move in a file that names comment.cmtx",
      "src/Bwc.Other/Names/Pol.cs:3: policy-path-write: File.WriteAllBytes in a file that names Registry.pol",
      "src/Bwc.Other/Names/Interpolated.cs:3: policy-path-write: File.WriteAllText in a file that names GroupPolicy",
      "tests/Fixture/Shell.cs:4: policy-path-write: shell command copy in a file that names GroupPolicy",
      "tests/Fixture/InstanceShell.cs:4: policy-path-write: shell command copy in a file that names GroupPolicy",
      "tools/Bwc.Oracle.Capture/Gpedit/GpeditCommands.cs:3: policy-path-write: File.Delete in a file that names gpt.ini",
      "scripts/Fixture/Copy.ps1:2: policy-path-write: Copy-Item in a file that names GroupPolicy",
      "scripts/Fixture/Copy.ps1:3: policy-path-write: File.WriteAllText in a file that names GroupPolicy",
      "scripts/Fixture/Copy.ps1:4: policy-path-write: Set-Content in a file that names GroupPolicy",
      "scripts/Fixture/Copy.ps1:5: policy-path-write: xcopy in a file that names GroupPolicy",
      "scripts/Fixture/Write.js:2: policy-path-write: writeFileSync in a file that names GroupPolicy",
      "scripts/Fixture/Write.js:3: policy-path-write: copyFileSync in a file that names GroupPolicy",
      "src/Bwc.Gpo/Refresh/OtherRefresh.cs:3: refresh-name: RefreshPolicyEx",
      "src/Fixture/Refresh.cs:4: refresh-name: RefreshPolicy",
      "src/Fixture/Refresh.cs:5: refresh-name: ForceSyncFgPolicy",
      "src/Fixture/Refresh.cs:6: refresh-name: RefreshPolicyEx",
      "src/Fixture/Refresh.cs:7: refresh-name: group policy COM GUID EA502723-A23D-11d1-A7D3-0000F87571E3",
      "src/Fixture/Refresh.cs:8: refresh-name: LeaveCriticalPolicySection",
      "src/Fixture/Refresh.cs:9: refresh-name: CLSID_GroupPolicyObject",
      "src/Fixture/NativeMethods.txt:2: refresh-name: EnterCriticalPolicySection",
      "src/Fixture/NativeMethods.txt:3: refresh-name: LeaveCriticalPolicySection",
      "scripts/Fixture/Refresh.ps1:2: refresh-name: RefreshPolicy",
      "scripts/Fixture/Refresh.js:2: refresh-name: RefreshPolicyEx",
      "src/Fixture/Launch.cs:4: policy-process-launch: gpupdate",
      "src/Fixture/Launch.cs:5: policy-process-launch: secedit.exe",
      "src/Fixture/Launch.cs:6: policy-process-launch: /c gpupdate /target:computer",
      "src/Fixture/Launch.cs:7: policy-process-launch: mmc.exe",
      "src/Fixture/Launch.cs:7: policy-process-launch: gpedit.msc",
      "src/Fixture/Launch.cs:8: policy-process-launch: C:\\Windows\\System32\\gpupdate.exe",
      "src/Fixture/Launch.cs:9: policy-process-launch: auditpol.exe",
      "tools/Bwc.Oracle.Capture/Other/Launch.cs:4: policy-process-launch: mmc.exe",
      "tools/Bwc.Oracle.Capture/Services/Launch.cs:4: policy-process-launch: mmc.exe",
      "tools/Bwc.Oracle.Capture/Services/LaunchWithIdentityRead.cs:5: policy-process-launch: mmc.exe",
      "tools/Bwc.Oracle.Capture/Services/InstanceStart.cs:4: policy-process-launch: mmc.exe",
      "tools/Bwc.Oracle.Capture/Services/InstanceStartMethodGroup.cs:4: policy-process-launch: mmc.exe",
      "scripts/Fixture/Launch.ps1:2: policy-process-launch: gpupdate",
      "scripts/Fixture/Launch.ps1:3: policy-process-launch: secedit.exe",
      "scripts/Fixture/Launch.ps1:4: policy-process-launch: auditpol.exe",
      "scripts/Fixture/Launch.js:2: policy-process-launch: gpupdate",
      "scripts/Fixture/Launch.js:3: policy-process-launch: mmc.exe",
      "src/Bwc.SecurityPolicy/Fixture/DirectDelete.cs:4: protected-write: File.Delete",
      "src/Bwc.Secpol.App/Fixture/DirectWrite.cs:4: protected-write: File.WriteAllText",
      "src/Fixture/SecEditTemplate.cs:4: policy-path-write: File.WriteAllText in a file that names GptTmpl.inf",
      "src/Fixture/AuditCsv.cs:4: policy-path-write: File.Copy in a file that names audit.csv",
      "src/Fixture/SecEditLaunch.cs:4: policy-process-launch: SecEdit.exe",
      "scripts/Fixture/SecEdit.ps1:1: policy-process-launch: SecEdit.exe",
      "scripts/Fixture/SecEdit.ps1:2: policy-process-launch: SecEdit.exe",
    ];

    for (const fragment of expectedFragments) {
      if (!output.includes(fragment)) {
        throw new Error(`Self-test did not report the fixture violation "${fragment}".\n${output}`);
      }
    }

    const forbiddenFragments = [
      "src/Bwc.Gpo/Pol/ReadOnly.cs",
      "src/Bwc.Gpo/Pol/DirectWrite.cs:19",
      "src/Bwc.SecurityPolicy/SoftwareRestriction/SoftwareRestrictionPolicyProvider.cs:8",
      "src/Bwc.SecurityPolicy/PublicKey/PublicKeyPolicyProvider.cs:8:",
      "tests/Bwc.E2E/Secpol/SecpolPublicKeyProviderTests.cs:8:",
      "tests/Fixture/XmlName.cs",
      "src/Bwc.Gpo/Pol/DirectWrite.cs:3:",
      "src/Bwc.Gpo/Pol/Natives.cs:5:",
      "src/Bwc.Gpo/Store/NativeMethods.txt",
      "src/Bwc.Policy/Store/NativeMethods.txt",
      "src/Bwc.Gpo/NativeMethods.txt:1",
      "src/Bwc.Gpo/NativeMethods.txt:2",
      "src/Bwc.Gpo/Store/GpoFileWriter.cs",
      "src/Bwc.Policy/Store/TemplateStoreWriter.cs",
      "src/Bwc.Gpedit.Extra/",
      "src/Bwc.Update/Installer.cs",
      "src/Bwc.Other/PolicyLiteral.cs:3",
      "tests/Fixture/ReadPolicy.cs",
      "tests/Fixture/Sandbox.cs",
      "tests/Fixture/ObjectName.cs",
      "scripts/Fixture/ReadOnly.ps1",
      "scripts/Fixture/ReadOnly.js",
      "tools/Bwc.Oracle.Capture/Gpedit/Session/",
      "tools/Bwc.Oracle.Capture/Gpedit/Driver/Seed.cs",
      "tools/Bwc.Oracle.Capture/Gpedit/Matrix/",
      "tools/Bwc.Oracle.Capture/Gpedit/Probe/",
      "tools/Bwc.Oracle.Capture/Gpedit/Driver/Launch.cs",
      "tools/Bwc.Oracle.Capture/Services/ServicesDriver.cs",
      "scripts/Fixture/Copy.ps1:1:",
      "scripts/Fixture/CleanWrite.ps1",
      "scripts/Fixture/CleanWrite.js",
      "scripts/Fixture/NoFs.js",
      "scripts/Fixture/NoLaunch.js",
      "scripts/Fixture/Launch.ps1:1:",
      "scripts/Fixture/Launch.ps1:5:",
      "scripts/Fixture/Launch.js:4:",
      "scripts/Fixture/Launch.js:5:",
      "scripts/Fixture/Refresh.ps1:1:",
      "scripts/Fixture/Refresh.js:1:",
      "src/Bwc.Gpo/Refresh/PolicyRefresh.cs",
      "src/Bwc.Gpo/Refresh/NativeMethods.txt",
      "src/Fixture/RefreshClean.cs",
      "src/Fixture/NoLaunch.cs",
      "src/Fixture/Launch.cs:10:",
      "src/Fixture/NativeMethods.txt:1:",
    ];

    for (const fragment of forbiddenFragments) {
      if (output.includes(fragment)) {
        throw new Error(`Self-test reported a file that must pass: ${fragment}.\n${output}`);
      }
    }

    runObserverProcessGuardSelfTest();
    runCountedAllowlistSelfTest();
    runSandboxPolicyPathGuardSelfTest();
    runSecurityOptionsNativeProbeGuardSelfTest();
    runInMemoryStoreSelfTest();

    console.log(
      `check-policy-writer self-test: ${expectedFragments.length + 2} fixture violations detected across C#, NativeMethods.txt, script, and tool files; comments, prose, read-only opens, the named writers, the oracle capture, and the adjacent NativeMethods.txt passed.`,
    );
    return 0;
  } finally {
    rmSync(temporaryRoot, { recursive: true, force: true });
  }
}

// The secpol template E2E script may seed its fixed INF and gpt.ini fixture only while the artifact root is pinned to
// this repository and both writes are checked by the sandbox GPO policy. Counterexamples keep system paths and launches
// outside that exemption.
function runSandboxPolicyPathGuardSelfTest() {
  const fixtureFile = "scripts/e2e/check-secpol-template.ps1";
  const basicAuditFixtureFile = "scripts/e2e/check-secpol-basic-audit-template.ps1";
  const auditFixtureFile = "scripts/e2e/check-secpol-advanced-audit-store.ps1";
  const providerAuditFixtureFile = "scripts/e2e/check-secpol-advanced-audit-provider.ps1";
  const userRightsFixtureFile = "scripts/e2e/check-secpol-user-rights-provider.ps1";
  const guardedScript = [
    "$ScriptRepositoryRoot = [IO.Path]::GetFullPath($RepositoryRoot)",
    'if (-not [IO.Path]::GetFullPath($RepositoryRoot).Equals($ScriptRepositoryRoot, [StringComparison]::OrdinalIgnoreCase)) { throw "root" }',
    '$AllowedArtifactRoot = Join-Path $RepositoryRoot "artifacts\\e2e\\secpol-security-template"',
    '$resolvedArtifactRoot = [IO.Path]::GetFullPath($ArtifactRoot)',
    '$artifactPrefix = $AllowedArtifactRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar',
    'if (-not $resolvedArtifactRoot.StartsWith($artifactPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw "root" }',
    "function Assert-NoReparseArtifactPath { param([string]$Root, [string]$Path) }",
    "Assert-NoReparseArtifactPath $RepositoryRoot $ArtifactRoot",
    "function Assert-ContainedSandbox {",
    '    $resolvedGpo = [IO.Path]::GetFullPath($gpoRoot); $resolvedRun = [IO.Path]::GetFullPath($runDataRoot)',
    '    if (-not $resolvedGpo.StartsWith($resolvedRun, [StringComparison]::OrdinalIgnoreCase)) { throw "root" }',
    '    $systemGroupPolicy = Join-Path $env:WINDIR "System32\\GroupPolicy"; $systemPrefix = $systemGroupPolicy + "\\"',
    '    if ($resolvedGpo.StartsWith($systemPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw "system" }',
    "}",
    "Assert-ContainedSandbox",
    '$policy = [Bwc.Gpo.Store.SandboxGpoStorePolicy]::new($gpoRoot, $runDataRoot, $backupRoot)',
    '$templatePath = Join-Path $gpoRoot "Machine\\Microsoft\\Windows NT\\SecEdit\\GptTmpl.inf"',
    '$gptPath = Join-Path $gpoRoot "gpt.ini"',
    '$policy.EnsureWriteAllowed($templatePath); $policy.EnsureWriteAllowed($gptPath)',
    '[IO.Directory]::CreateDirectory((Join-Path $gpoRoot "Machine\\Microsoft\\Windows NT\\SecEdit"))',
    '[IO.File]::WriteAllText((Join-Path $gpoRoot "gpt.ini"), "fixture")',
    '[IO.File]::WriteAllText($templatePath, "fixture")',
  ];
  const guardedAuditScript = guardedScript.map((line) =>
    line.replaceAll("$templatePath", "$audit").replaceAll("GptTmpl.inf", "audit.csv"),
  );
  const guardedUserRightsScript = [
    "$ScriptRepositoryRoot = [IO.Path]::GetFullPath($RepositoryRoot)",
    'if (-not [IO.Path]::GetFullPath($RepositoryRoot).Equals($ScriptRepositoryRoot, [StringComparison]::OrdinalIgnoreCase)) { throw "root" }',
    '$AllowedArtifactRoot = Join-Path $RepositoryRoot "artifacts\\e2e\\secpol-user-rights-provider"',
    '$resolvedArtifactRoot = [IO.Path]::GetFullPath($ArtifactRoot)',
    '$artifactPrefix = $AllowedArtifactRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar',
    'if (-not $resolvedArtifactRoot.StartsWith($artifactPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw "root" }',
    "function Assert-NoReparseArtifactPath { param([string]$Root, [string]$Path) }",
    "Assert-NoReparseArtifactPath $RepositoryRoot $ArtifactRoot",
    "function Assert-ContainedSandbox {",
    '    $resolvedGpo = [IO.Path]::GetFullPath($gpoRoot); $resolvedRun = [IO.Path]::GetFullPath($runRoot)',
    '    if (-not $resolvedGpo.StartsWith($resolvedRun, [StringComparison]::OrdinalIgnoreCase)) { throw "root" }',
    '    $systemGroupPolicy = Join-Path $env:WINDIR "System32\\GroupPolicy"; $systemPrefix = $systemGroupPolicy + "\\"',
    '    if ($resolvedGpo.StartsWith($systemPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw "system" }',
    "}",
    "Assert-ContainedSandbox",
    '$policy = [Bwc.Gpo.Store.SandboxGpoStorePolicy]::new($gpoRoot, $runRoot, $backupRoot)',
    '$templatePath = Join-Path $gpoRoot "Machine\\Microsoft\\Windows NT\\SecEdit\\GptTmpl.inf"',
    '$gptPath = Join-Path $gpoRoot "gpt.ini"',
    "Assert-NoReparseArtifactPath $RepositoryRoot $runRoot",
    '$policy.EnsureWriteAllowed($templatePath)',
    '$policy.EnsureWriteAllowed($gptPath)',
    '[void][IO.Directory]::CreateDirectory((Join-Path $gpoRoot "Machine\\Microsoft\\Windows NT\\SecEdit"))',
    "Assert-NoReparseArtifactPath $RepositoryRoot $runRoot",
    "Assert-NoReparseArtifactPath $RepositoryRoot $artifactPath",
    '[void][IO.Directory]::CreateDirectory($ArtifactRoot)',
    "Assert-NoReparseArtifactPath $RepositoryRoot $artifactPath",
    '$artifact | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $artifactPath -Encoding utf8',
    "Assert-NoReparseArtifactPath $RepositoryRoot $artifactPath",
    '[IO.File]::WriteAllText($templatePath, "fixture")',
    '[IO.File]::WriteAllText($gptPath, "fixture")',
  ];
  const cases = [
    {
      name: "the guarded secpol template sandbox fixture may write only below its pinned artifact root",
      files: { [fixtureFile]: guardedScript },
      exit: 0,
      expected: [],
      forbidden: ["policy-path-write", "policy-process-launch"],
    },
    {
      name: "the guarded advanced-audit sandbox fixture may write only its fixed audit.csv and gpt.ini under the pinned root",
      files: { [auditFixtureFile]: guardedAuditScript },
      exit: 0,
      expected: [],
      forbidden: ["policy-path-write", "policy-process-launch"],
    },
    {
      name: "the guarded advanced-audit provider fixture may write only through its fixed sandbox GPO root",
      files: { [providerAuditFixtureFile]: guardedAuditScript },
      exit: 0,
      expected: [],
      forbidden: ["policy-path-write", "policy-process-launch"],
    },
    {
      name: "the user-rights fixture checks containment and no-reparse paths before sandbox and artifact writes",
      files: { [userRightsFixtureFile]: guardedUserRightsScript },
      exit: 0,
      expected: [],
      forbidden: ["policy-path-write", "policy-process-launch"],
    },
    {
      name: "the account-policy template fixture receives the same exact sandbox guard",
      files: { "scripts/e2e/check-secpol-account-policy-template.ps1": guardedScript },
      exit: 0,
      expected: [],
      forbidden: ["policy-path-write", "policy-process-launch"],
    },
    {
      name: "the basic-audit sandbox fixture receives the same exact repository and GroupPolicy guards",
      files: { [basicAuditFixtureFile]: guardedScript },
      exit: 0,
      expected: [],
      forbidden: ["policy-path-write", "policy-process-launch"],
    },
    {
      name: "an unguarded write to a real GroupPolicy template remains refused",
      files: {
        [fixtureFile]: [
          "[IO.File]::WriteAllText('C:\\\\Windows\\\\System32\\\\GroupPolicy\\\\Machine\\\\Microsoft\\\\Windows NT\\\\SecEdit\\\\GptTmpl.inf', 'x')",
        ],
      },
      exit: 1,
      expected: [`${fixtureFile}:1: policy-path-write: File.WriteAllText in a file that names GroupPolicy`],
      forbidden: ["policy-process-launch"],
    },
    {
      name: "the account-policy filename does not exempt an unguarded system GPO write",
      files: {
        "scripts/e2e/check-secpol-account-policy-template.ps1": [
          "[IO.File]::WriteAllText('C:\\\\Windows\\\\System32\\\\GroupPolicy\\\\Machine\\\\Microsoft\\\\Windows NT\\\\SecEdit\\\\GptTmpl.inf', 'x')",
        ],
      },
      exit: 1,
      expected: ["scripts/e2e/check-secpol-account-policy-template.ps1:1: policy-path-write: File.WriteAllText in a file that names GroupPolicy"],
      forbidden: ["policy-process-launch"],
    },
    {
      name: "the basic-audit filename does not exempt an unguarded system template write",
      files: {
        [basicAuditFixtureFile]: [
          "[IO.File]::WriteAllText('C:\\\\Windows\\\\System32\\\\GroupPolicy\\\\Machine\\\\Microsoft\\\\Windows NT\\\\SecEdit\\\\GptTmpl.inf', 'x')",
        ],
      },
      exit: 1,
      expected: [`${basicAuditFixtureFile}:1: policy-path-write: File.WriteAllText in a file that names GroupPolicy`],
      forbidden: ["policy-process-launch"],
    },
    {
      name: "the advanced-audit filename does not exempt an unguarded system GPO write",
      files: {
        [auditFixtureFile]: [
          "[IO.File]::WriteAllText('C:\\\\Windows\\\\System32\\\\GroupPolicy\\\\Machine\\\\Microsoft\\\\Windows NT\\\\Audit\\\\audit.csv', 'x')",
        ],
      },
      exit: 1,
      expected: [`${auditFixtureFile}:1: policy-path-write: File.WriteAllText in a file that names GroupPolicy`],
      forbidden: ["policy-process-launch"],
    },
    {
      name: "the advanced-audit provider fixture does not exempt a write to the real system policy path",
      files: {
        [providerAuditFixtureFile]: [
          "[IO.File]::WriteAllText('C:\\\\Windows\\\\System32\\\\GroupPolicy\\\\Machine\\\\Microsoft\\\\Windows NT\\\\Audit\\\\audit.csv', 'x')",
        ],
      },
      exit: 1,
      expected: [`${providerAuditFixtureFile}:1: policy-path-write: File.WriteAllText in a file that names GroupPolicy`],
      forbidden: ["policy-process-launch"],
    },
    {
      name: "the user-rights provider fixture does not exempt a write to the real system policy path",
      files: {
        [userRightsFixtureFile]: [
          "[IO.File]::WriteAllText('C:\\\\Windows\\\\System32\\\\GroupPolicy\\\\Machine\\\\Microsoft\\\\Windows NT\\\\SecEdit\\\\GptTmpl.inf', 'x')",
        ],
      },
      exit: 1,
      expected: [`${userRightsFixtureFile}:1: policy-path-write: File.WriteAllText in a file that names GroupPolicy`],
      forbidden: ["policy-process-launch"],
    },
    {
      name: "a process launch remains refused even inside the recognized sandbox fixture",
      files: { [fixtureFile]: [...guardedScript, "Start-Process 'secedit.exe' -ArgumentList '/configure'"] },
      exit: 1,
      expected: [`${fixtureFile}:${guardedScript.length + 1}: policy-process-launch: secedit.exe`],
      forbidden: ["policy-path-write"],
    },
    {
      name: "a process launch remains refused inside the basic-audit sandbox fixture",
      files: { [basicAuditFixtureFile]: [...guardedScript, "Start-Process 'auditpol.exe' -ArgumentList '/backup'"] },
      exit: 1,
      expected: [`${basicAuditFixtureFile}:${guardedScript.length + 1}: policy-process-launch: auditpol.exe`],
      forbidden: ["policy-path-write"],
    },
    {
      name: "a process launch remains refused inside the advanced-audit sandbox fixture",
      files: { [auditFixtureFile]: [...guardedAuditScript, "Start-Process 'auditpol.exe' -ArgumentList '/backup'"] },
      exit: 1,
      expected: [`${auditFixtureFile}:${guardedAuditScript.length + 1}: policy-process-launch: auditpol.exe`],
      forbidden: ["policy-path-write"],
    },
    {
      name: "a process launch remains refused inside the advanced-audit provider fixture",
      files: { [providerAuditFixtureFile]: [...guardedAuditScript, "Start-Process 'auditpol.exe' -ArgumentList '/backup'"] },
      exit: 1,
      expected: [`${providerAuditFixtureFile}:${guardedAuditScript.length + 1}: policy-process-launch: auditpol.exe`],
      forbidden: ["policy-path-write"],
    },
    {
      name: "a process launch remains refused inside the user-rights sandbox fixture",
      files: { [userRightsFixtureFile]: [...guardedUserRightsScript, "Start-Process 'secedit.exe' -ArgumentList '/configure'"] },
      exit: 1,
      expected: [`${userRightsFixtureFile}:${guardedUserRightsScript.length + 1}: policy-process-launch: secedit.exe`],
      forbidden: ["policy-path-write"],
    },
  ];

  for (const testCase of cases) {
    const root = mkdtempSync(path.join(tmpdir(), "bwc-policy-writer-secpol-sandbox-"));
    try {
      for (const [relative, lines] of Object.entries(testCase.files)) writeFixture(root, relative, lines);
      const result = spawnSync(process.execPath, [scriptPath, "--root", root], { encoding: "utf8" });
      const output = `${result.stdout ?? ""}${result.stderr ?? ""}`;
      if (result.status !== testCase.exit) {
        throw new Error(`Self-test case ${testCase.name} expected exit ${testCase.exit} but got ${result.status}.\n${output}`);
      }
      for (const fragment of testCase.expected) {
        if (!output.includes(fragment)) throw new Error(`Self-test case ${testCase.name} did not report "${fragment}".\n${output}`);
      }
      for (const fragment of testCase.forbidden) {
        if (output.includes(fragment)) throw new Error(`Self-test case ${testCase.name} reported "${fragment}".\n${output}`);
      }
    } finally {
      rmSync(root, { recursive: true, force: true });
    }
  }
}

// The Security Options oracle probe reads live Group Policy and writes only a repeatable artifact under its
// repository-owned output root. These fixtures keep both the machine-state read-only check and the exact artifact
// write boundary fail-closed.
function runSecurityOptionsNativeProbeGuardSelfTest() {
  const fixtureFile = "scripts/e2e/check-secpol-security-options.ps1";
  const guardedProbe = [
    'param([string]$RepositoryRoot, [string]$ArtifactRoot)',
    "$scriptDirectory = $PSScriptRoot",
    '$expectedRepo = [IO.Path]::GetFullPath((Resolve-Path (Join-Path $scriptDirectory "..\\..")).Path)',
    '$repo = [IO.Path]::GetFullPath((Resolve-Path -LiteralPath $RepositoryRoot).Path)',
    'if (-not $repo.Equals($expectedRepo, [StringComparison]::OrdinalIgnoreCase)) { throw "root" }',
    '$allowedArtifactRoot = [IO.Path]::GetFullPath((Join-Path $repo "artifacts\\e2e\\secpol-security-options"))',
    '$ArtifactRoot = [IO.Path]::GetFullPath($ArtifactRoot)',
    '$allowedPrefix = $allowedArtifactRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar',
    'if (-not $ArtifactRoot.Equals($allowedArtifactRoot, [StringComparison]::OrdinalIgnoreCase) -and -not $ArtifactRoot.StartsWith($allowedPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw "root" }',
    'function Assert-NoReparsePath { param([string]$Root, [string]$Path); $current = [IO.Path]::GetFullPath($Path); while ($current.StartsWith($Root, [StringComparison]::OrdinalIgnoreCase)) { if (([IO.File]::GetAttributes($current) -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "reparse" }; if ($current.Equals($Root, [StringComparison]::OrdinalIgnoreCase)) { break }; $current = [IO.Path]::GetDirectoryName($current) } }',
    'function Get-FileState { param([string]$Path); $bytes = [IO.File]::ReadAllBytes($Path); return $bytes.Length }',
    '$gpoRoot = Join-Path $env:WINDIR "System32\\GroupPolicy"',
    '$machineTemplatePath = Join-Path $gpoRoot "Machine\\Microsoft\\Windows NT\\SecEdit\\GptTmpl.inf"',
    '$machineIniPath = Join-Path $gpoRoot "gpt.ini"',
    '$machineStateBefore = [ordered]@{ template = Get-FileState $machineTemplatePath; gptIni = Get-FileState $machineIniPath }',
    '$machineStateAfter = [ordered]@{ template = Get-FileState $machineTemplatePath; gptIni = Get-FileState $machineIniPath }',
    '$machineUnchanged = ($machineStateBefore.template.sha256 -ceq $machineStateAfter.template.sha256) -and',
    '    ($machineStateBefore.gptIni.sha256 -ceq $machineStateAfter.gptIni.sha256)',
    'Add-Comparison "real-machine-gpo-unchanged" $true $machineUnchanged $machineUnchanged',
    '$artifactPath = Join-Path $ArtifactRoot "$artifactId.json"',
    'Assert-NoReparsePath $repo $ArtifactRoot',
    '[void][IO.Directory]::CreateDirectory($ArtifactRoot)',
    'Assert-NoReparsePath $repo $artifactPath',
    '[IO.File]::WriteAllText($artifactPath, $json, [Text.UTF8Encoding]::new($false))',
    'Assert-NoReparsePath $repo $artifactPath',
  ];
  const cases = [
    {
      name: "the native probe reads live Group Policy and writes exactly one guarded artifact",
      files: { [fixtureFile]: guardedProbe },
      exit: 0,
      expected: [],
      forbidden: ["policy-path-write", "policy-process-launch"],
    },
    {
      name: "the guarded managed directory creation does not mask a static native file write",
      files: {
        [fixtureFile]: guardedProbe,
        "scripts/Fixture/StaticNative.ps1": [
          '$target = Join-Path $env:WINDIR "System32\\GroupPolicy"',
          "[NativeMethods]::WriteFile($handle, $buffer, $count, [ref]$written, [IntPtr]::Zero)",
        ],
      },
      exit: 1,
      expected: ["scripts/Fixture/StaticNative.ps1:2: policy-path-write: WriteFile in a file that names GroupPolicy"],
      forbidden: [`${fixtureFile}:24: policy-path-write: Directory.CreateDirectory`],
    },
    {
      name: "the native probe is refused when checkout identity is no longer pinned",
      files: {
        [fixtureFile]: guardedProbe.filter((line) => !line.startsWith("if (-not $repo.Equals($expectedRepo,")),
      },
      exit: 1,
      expected: ["policy-path-write: File.WriteAllText in a file that names GroupPolicy"],
      forbidden: ["policy-process-launch"],
    },
    {
      name: "the native probe is refused when the artifact root is no longer constrained below its repository root",
      files: {
        [fixtureFile]: guardedProbe.filter((line) => !line.startsWith("if (-not $ArtifactRoot.Equals($allowedArtifactRoot,")),
      },
      exit: 1,
      expected: ["policy-path-write: File.WriteAllText in a file that names GroupPolicy"],
      forbidden: ["policy-process-launch"],
    },
    {
      name: "a second artifact write exceeds the exact allowed write sites",
      files: { [fixtureFile]: [...guardedProbe, '[IO.File]::WriteAllText($machineIniPath, "changed")'] },
      exit: 1,
      expected: ["policy-path-write: File.WriteAllText in a file that names GroupPolicy"],
      forbidden: ["policy-process-launch"],
    },
    {
      name: "the native probe is refused when its artifact root lacks the pre-create reparse check",
      files: { [fixtureFile]: guardedProbe.filter((line) => line !== "Assert-NoReparsePath $repo $ArtifactRoot") },
      exit: 1,
      expected: ["policy-path-write: Directory.CreateDirectory in a file that names GroupPolicy"],
      forbidden: ["policy-process-launch"],
    },
    {
      name: "the native probe is refused when the artifact write lacks a post-write reparse check",
      files: { [fixtureFile]: guardedProbe.slice(0, -1) },
      exit: 1,
      expected: ["policy-path-write: File.WriteAllText in a file that names GroupPolicy"],
      forbidden: ["policy-process-launch"],
    },
    {
      name: "the native probe cannot launch MMC or a policy tool",
      files: { [fixtureFile]: [...guardedProbe, "Start-Process 'mmc.exe' -ArgumentList 'secpol.msc'"] },
      exit: 1,
      expected: [`${fixtureFile}:${guardedProbe.length + 1}: policy-process-launch: mmc.exe`],
      forbidden: ["policy-path-write"],
    },
  ];

  for (const testCase of cases) {
    const root = mkdtempSync(path.join(tmpdir(), "bwc-policy-writer-secpol-native-probe-"));
    try {
      for (const [relative, lines] of Object.entries(testCase.files)) writeFixture(root, relative, lines);
      const result = spawnSync(process.execPath, [scriptPath, "--root", root], { encoding: "utf8" });
      const output = `${result.stdout ?? ""}${result.stderr ?? ""}`;
      if (result.status !== testCase.exit) {
        throw new Error(`Self-test case ${testCase.name} expected exit ${testCase.exit} but got ${result.status}.\n${output}`);
      }
      for (const fragment of testCase.expected) {
        if (!output.includes(fragment)) throw new Error(`Self-test case ${testCase.name} did not report "${fragment}".\n${output}`);
      }
      for (const fragment of testCase.forbidden) {
        if (output.includes(fragment)) throw new Error(`Self-test case ${testCase.name} reported "${fragment}".\n${output}`);
      }
    } finally {
      rmSync(root, { recursive: true, force: true });
    }
  }
}

// Exact observer files may use Process identity APIs without counting as a launch. All other C# files keep the
// conservative Process-token check, including indirect and target-typed receivers.
function runObserverProcessGuardSelfTest() {
  const servicesObserverFile = "tools/Bwc.Oracle.Capture/Services/ServicesDriver.cs";
  const secpolCaptureObserverFile = "tools/Bwc.Oracle.Capture/Secpol/SecpolCapture.cs";
  const secpolInventoryObserverFile = "tools/Bwc.Oracle.Capture/Secpol/SecpolInventory.cs";
  const cases = [
    {
      name: "identity-only read in the exact Services observer",
      files: {
        [servicesObserverFile]: [
          "using System.Diagnostics;",
          "internal static class ServicesDriver",
          "{",
          '    internal static Process[] Find() => Process.GetProcessesByName("mmc");',
          '    internal const string SystemImage = "mmc.exe";',
          "}",
        ],
      },
      exit: 0,
      expected: [],
      forbidden: ["policy-process-launch"],
    },
    {
      name: "identity-only read in the exact Secpol capture observer",
      files: {
        [secpolCaptureObserverFile]: [
          "using System.Diagnostics;",
          "internal static class SecpolCapture",
          "{",
          '    internal static Process[] Find() => Process.GetProcessesByName("mmc");',
          '    internal const string Image = "mmc.exe";',
          "}",
        ],
      },
      exit: 0,
      expected: [],
      forbidden: ["policy-process-launch"],
    },
    {
      name: "identity-only read in the exact Secpol inventory observer",
      files: {
        [secpolInventoryObserverFile]: [
          "using System.Diagnostics;",
          "internal static class SecpolInventory",
          "{",
          '    internal static Process[] Find() => Process.GetProcessesByName("mmc");',
          '    internal const string Image = "mmc.exe";',
          "}",
        ],
      },
      exit: 0,
      expected: [],
      forbidden: ["policy-process-launch"],
    },
    {
      name: "direct Process.Start of mmc in an exact Secpol observer",
      files: {
        [secpolCaptureObserverFile]: [
          "using System.Diagnostics;",
          "internal static class SecpolCapture",
          "{",
          '    internal static void Launch() => Process.Start("mmc.exe");',
          "}",
        ],
      },
      exit: 1,
      expected: [`${secpolCaptureObserverFile}:4: policy-process-launch: mmc.exe`],
      forbidden: [],
    },
    {
      name: "ProcessStartInfo of mmc in an exact Secpol observer",
      files: {
        [secpolInventoryObserverFile]: [
          "using System.Diagnostics;",
          "internal static class SecpolInventory",
          "{",
          '    internal static ProcessStartInfo Make() => new("mmc.exe");',
          "}",
        ],
      },
      exit: 1,
      expected: [`${secpolInventoryObserverFile}:4: policy-process-launch: mmc.exe`],
      forbidden: [],
    },
    {
      name: "instance process.Start of mmc in an exact Secpol observer",
      files: {
        [secpolCaptureObserverFile]: [
          "using System.Diagnostics;",
          "internal static class SecpolCapture",
          "{",
          '    internal static void Launch() { var process = new Process(); process.StartInfo.FileName = "mmc.exe"; process.Start(); }',
          "}",
        ],
      },
      exit: 1,
      expected: [`${secpolCaptureObserverFile}:4: policy-process-launch: mmc.exe`],
      forbidden: [],
    },
    {
      name: "read-only identity observation outside an exact observer keeps its existing violation",
      files: {
        "tools/Bwc.Oracle.Capture/Secpol/Other.cs": [
          "using System.Diagnostics;",
          "internal static class Other",
          "{",
          '    internal static Process[] Find() => Process.GetProcessesByName("mmc");',
          '    internal const string Image = "mmc.exe";',
          "}",
        ],
      },
      exit: 1,
      expected: ["tools/Bwc.Oracle.Capture/Secpol/Other.cs:5: policy-process-launch: mmc.exe"],
      forbidden: [],
    },
    {
      name: "factory-returned Process receiver outside the Services observer",
      files: {
        "tools/Bwc.Oracle.Capture/Other/FactoryReceiver.cs": [
          "using System.Diagnostics;",
          "internal static class FactoryReceiver",
          "{",
          "    private static Process Create() => new();",
          '    internal static void FactoryReturned() { var receiver = Create(); receiver.StartInfo.FileName = "mmc.exe"; receiver.Start(); }',
          "}",
        ],
      },
      exit: 1,
      expected: ["tools/Bwc.Oracle.Capture/Other/FactoryReceiver.cs:5: policy-process-launch: mmc.exe"],
      forbidden: [],
    },
    {
      name: "target-typed Process receiver outside the Services observer",
      files: {
        "tools/Bwc.Oracle.Capture/Other/TargetTypedReceiver.cs": [
          "using System.Diagnostics;",
          "internal static class TargetTypedReceiver",
          "{",
          '    internal static void A() { Process receiver = new(); receiver.StartInfo.FileName = "mmc.exe"; receiver.Start(); }',
          "}",
        ],
      },
      exit: 1,
      expected: ["tools/Bwc.Oracle.Capture/Other/TargetTypedReceiver.cs:4: policy-process-launch: mmc.exe"],
      forbidden: [],
    },
    {
      name: "factory-returned Process receiver inside the exact observer invalidates its identity-only exception",
      files: {
        [servicesObserverFile]: [
          "using System.Diagnostics;",
          "internal static class ServicesDriver",
          "{",
          '    internal static Process[] Find() => Process.GetProcessesByName("mmc");',
          "    private static Process Create() => new();",
          '    internal static void FactoryReturned() { var receiver = Create(); receiver.StartInfo.FileName = "mmc.exe"; receiver.Start(); }',
          "}",
        ],
      },
      exit: 1,
      expected: [`${servicesObserverFile}:6: policy-process-launch: mmc.exe`],
      forbidden: [],
    },
    {
      name: "target-typed Process receiver inside the exact observer invalidates its identity-only exception",
      files: {
        [servicesObserverFile]: [
          "using System.Diagnostics;",
          "internal static class ServicesDriver",
          "{",
          '    internal static Process[] Find() => Process.GetProcessesByName("mmc");',
          '    internal static void A() { Process receiver = new(); receiver.StartInfo.FileName = "mmc.exe"; receiver.Start(); }',
          "}",
        ],
      },
      exit: 1,
      expected: [`${servicesObserverFile}:5: policy-process-launch: mmc.exe`],
      forbidden: [],
    },
  ];

  for (const testCase of cases) {
    const root = mkdtempSync(path.join(tmpdir(), "bwc-policy-writer-services-process-"));
    try {
      for (const [relative, lines] of Object.entries(testCase.files)) writeFixture(root, relative, lines);
      const result = spawnSync(process.execPath, [scriptPath, "--root", root], { encoding: "utf8" });
      const output = `${result.stdout ?? ""}${result.stderr ?? ""}`;
      if (result.status !== testCase.exit) {
        throw new Error(
          `Self-test case ${testCase.name} expected exit code ${testCase.exit} but got ${result.status}.\n${output}`,
        );
      }

      for (const fragment of testCase.expected) {
        if (!output.includes(fragment)) {
          throw new Error(`Self-test case ${testCase.name} did not report "${fragment}".\n${output}`);
        }
      }

      for (const fragment of testCase.forbidden) {
        if (output.includes(fragment)) {
          throw new Error(`Self-test case ${testCase.name} reported "${fragment}", which must pass.\n${output}`);
        }
      }
    } finally {
      rmSync(root, { recursive: true, force: true });
    }
  }
}

// The counted allowlist cases. Each case runs on its own tree, because the allowlisted file is a real path.
// (a) one allowed call passes, (b) a second call fails, (c) another write API in the file fails and the allowed call does
// not, (d) the same call in another protected file fails, (e) every allowance of the lock file passes once and a second
// use of either label fails, and any other write API in it fails.
function runCountedAllowlistSelfTest() {
  const [allowedFile] = [...countedWriteAllowlist.keys()];
  const save = "    internal static void M(object x, Store s) => s.Save(x);";
  const saveAgain = "    internal static void N(object x, Store s) => s.Save(x);";
  const lockFile = "src/Bwc.Gpo/Store/WriteLock.cs";
  const lockOpen = "    internal static void O(string p) { using var s = new FileStream(p, FileMode.OpenOrCreate, FileAccess.Read, FileShare.None); }";
  const lockOpenAgain = "    internal static void P(string p) { using var s = new FileStream(p, FileMode.OpenOrCreate, FileAccess.Read, FileShare.None); }";
  const lockFolder = "    internal static void D(string p) => Directory.CreateDirectory(p);";
  const lockFolderAgain = "    internal static void E(string p) => Directory.CreateDirectory(p);";
  const cases = [
    {
      name: "(a) the allowlisted file with exactly one .Save(x)",
      files: { [allowedFile]: ["internal static class A", "{", save, "}"] },
      exit: 0,
      expected: [],
      forbidden: [allowedFile],
    },
    {
      name: "(b) the allowlisted file with two .Save(x) calls",
      files: { [allowedFile]: ["internal static class A", "{", save, saveAgain, "}"] },
      exit: 1,
      expected: [`${allowedFile}:4: protected-write: .Save over a path`],
      forbidden: [`${allowedFile}:3:`],
    },
    {
      name: "(c) the allowlisted file with one .Save(x) and File.WriteAllText",
      files: {
        [allowedFile]: [
          "internal static class A",
          "{",
          save,
          '    internal static void N(string p) => File.WriteAllText(p, "x");',
          "}",
        ],
      },
      exit: 1,
      expected: [`${allowedFile}:4: protected-write: File.WriteAllText`],
      forbidden: [`${allowedFile}:3:`],
    },
    {
      name: "(d) another protected file with .Save(x)",
      files: { "src/Bwc.Gpedit/Other.cs": ["internal static class B", "{", save, "}"] },
      exit: 1,
      expected: ["src/Bwc.Gpedit/Other.cs:3: protected-write: .Save over a path"],
      forbidden: [],
    },
    {
      name: "(e1) the lock file with one OpenOrCreate open and one CreateDirectory",
      files: { [lockFile]: ["internal static class L", "{", lockOpen, lockFolder, "}"] },
      exit: 0,
      expected: [],
      forbidden: [lockFile],
    },
    {
      name: "(e2) the lock file with a second OpenOrCreate open and a second CreateDirectory",
      files: { [lockFile]: ["internal static class L", "{", lockOpen, lockFolder, lockOpenAgain, lockFolderAgain, "}"] },
      exit: 1,
      expected: [
        `${lockFile}:5: protected-write: FileMode.OpenOrCreate`,
        `${lockFile}:6: protected-write: Directory.CreateDirectory`,
      ],
      forbidden: [`${lockFile}:3:`, `${lockFile}:4:`],
    },
    {
      name: "(e3) the lock file with another write API",
      files: { [lockFile]: ["internal static class L", "{", lockOpen, '    internal static void W(string p) => File.WriteAllText(p, "x");', "}"] },
      exit: 1,
      expected: [`${lockFile}:4: protected-write: File.WriteAllText`],
      forbidden: [`${lockFile}:3:`],
    },
  ];

  for (const testCase of cases) {
    const root = mkdtempSync(path.join(tmpdir(), "bwc-policy-writer-counted-"));
    try {
      for (const [relative, lines] of Object.entries(testCase.files)) {
        writeFixture(root, relative, lines);
      }

      const result = spawnSync(process.execPath, [scriptPath, "--root", root], { encoding: "utf8" });
      const output = `${result.stdout ?? ""}${result.stderr ?? ""}`;
      if (result.status !== testCase.exit) {
        throw new Error(
          `Self-test case ${testCase.name} expected exit code ${testCase.exit} but got ${result.status}.\n${output}`,
        );
      }

      for (const fragment of testCase.expected) {
        if (!output.includes(fragment)) {
          throw new Error(`Self-test case ${testCase.name} did not report "${fragment}".\n${output}`);
        }
      }

      for (const fragment of testCase.forbidden) {
        if (output.includes(fragment)) {
          throw new Error(`Self-test case ${testCase.name} reported "${fragment}", which must pass.\n${output}`);
        }
      }
    } finally {
      rmSync(root, { recursive: true, force: true });
    }
  }
}

// The in-memory store rule (piece G4, dispatch T: these cases are written before the rule exists, so --self-test fails until
// the rule does). InMemoryPolicyEditStore changes memory only. The ship build must not be able to name it: a file may name it
// only inside #if BWC_E2E (the part that is compiled in the E2E flavor, not an #else or #if !BWC_E2E part) or in a file under
// tests/. The rule id is in-memory-store, and a hit is reported as
// "<file>:<line>: in-memory-store: InMemoryPolicyEditStore". Comments are stripped before matching, as for every rule. Each
// case runs on its own tree.
function runInMemoryStoreSelfTest() {
  const store = "InMemoryPolicyEditStore";
  const cases = [
    {
      name: "(a) a source file names the store with no conditional",
      files: { "src/Bwc.Gpedit/GpeditWire.cs": ["internal static class W", "{", `    internal static object Make() => new ${store}();`, "}"] },
      exit: 1,
      expected: [`src/Bwc.Gpedit/GpeditWire.cs:3: in-memory-store: ${store}`],
      forbidden: [],
    },
    {
      name: "(b) the definition of the store is not inside #if BWC_E2E",
      files: { "src/Bwc.Gpedit.Editor/Dialog/Unwrapped.cs": [`internal sealed class ${store}`, "{", "}"] },
      exit: 1,
      expected: [`src/Bwc.Gpedit.Editor/Dialog/Unwrapped.cs:1: in-memory-store: ${store}`],
      forbidden: [],
    },
    {
      name: "(c) the store is named under #if !BWC_E2E",
      files: {
        "src/Bwc.Gpedit/NotE2E.cs": ["internal static class N", "{", "#if !BWC_E2E", `    internal static object Make() => new ${store}();`, "#endif", "}"],
      },
      exit: 1,
      expected: [`src/Bwc.Gpedit/NotE2E.cs:4: in-memory-store: ${store}`],
      forbidden: [],
    },
    {
      name: "(d) the store is named in the #else part of #if BWC_E2E",
      files: {
        "src/Bwc.Gpedit/ElsePart.cs": [
          "internal static class E",
          "{",
          "#if BWC_E2E",
          "    internal static int Mode => 1;",
          "#else",
          `    internal static object Make() => new ${store}();`,
          "#endif",
          "}",
        ],
      },
      exit: 1,
      expected: [`src/Bwc.Gpedit/ElsePart.cs:6: in-memory-store: ${store}`],
      forbidden: [],
    },
    {
      name: "(e) the store is named after the #endif of #if BWC_E2E",
      files: {
        "src/Bwc.Gpedit/AfterEndif.cs": [
          "internal static class A",
          "{",
          "#if BWC_E2E",
          "    internal static int Mode => 1;",
          "#endif",
          `    internal static object Make() => new ${store}();`,
          "}",
        ],
      },
      exit: 1,
      expected: [`src/Bwc.Gpedit/AfterEndif.cs:6: in-memory-store: ${store}`],
      forbidden: [],
    },
    {
      name: "(f) the store is named under #if BWC_E2E, defined whole file, used in tests, and mentioned in a comment",
      files: {
        "src/Bwc.Gpedit/WireE2E.cs": [
          "internal static class W",
          "{",
          "#if BWC_E2E",
          `    internal static object Make() => new ${store}();`,
          "#endif",
          "}",
        ],
        "src/Bwc.Gpedit.Editor/Dialog/InMemoryPolicyEditStore.cs": [
          "#if BWC_E2E",
          `internal sealed class ${store}`,
          "{",
          "}",
          "#endif",
        ],
        "src/Bwc.Gpedit/Comment.cs": [`// ${store} is E2E only.`, "internal static class C", "{", "}"],
        "tests/Bwc.E2E/Fixture/UsesStore.cs": ["internal static class T", "{", `    internal static object Make() => new ${store}();`, "}"],
        "tests/Bwc.Gpedit.Tests/UsesStore.cs": ["internal static class U", "{", `    internal static object Make() => new ${store}();`, "}"],
      },
      exit: 0,
      expected: [],
      forbidden: ["in-memory-store"],
    },
  ];

  for (const testCase of cases) {
    const root = mkdtempSync(path.join(tmpdir(), "bwc-policy-writer-memory-"));
    try {
      for (const [relative, lines] of Object.entries(testCase.files)) {
        writeFixture(root, relative, lines);
      }

      const result = spawnSync(process.execPath, [scriptPath, "--root", root], { encoding: "utf8" });
      const output = `${result.stdout ?? ""}${result.stderr ?? ""}`;
      if (result.status !== testCase.exit) {
        throw new Error(
          `Self-test case ${testCase.name} expected exit code ${testCase.exit} but got ${result.status}.
${output}`,
        );
      }

      for (const fragment of testCase.expected) {
        if (!output.includes(fragment)) {
          throw new Error(`Self-test case ${testCase.name} did not report "${fragment}".
${output}`);
        }
      }

      for (const fragment of testCase.forbidden) {
        if (output.includes(fragment)) {
          throw new Error(`Self-test case ${testCase.name} reported "${fragment}", which must pass.
${output}`);
        }
      }
    } finally {
      rmSync(root, { recursive: true, force: true });
    }
  }
}

function writeFixture(root, relative, lines) {
  const filePath = path.join(root, ...relative.split("/"));
  mkdirSync(path.dirname(filePath), { recursive: true });
  writeFileSync(filePath, lines.join("\n") + "\n", "utf8");
}

function main() {
  let options;

  try {
    options = parseArgs(process.argv.slice(2));
  } catch (error) {
    console.error(error.message);
    console.error(usage);
    return 2;
  }

  if (options.help) {
    console.log(usage);
    return 0;
  }

  if (options.selfTest) {
    try {
      return runSelfTest();
    } catch (error) {
      console.error(`check-policy-writer self-test failed: ${error.message}`);
      return 1;
    }
  }

  const violations = scan(options.root);
  printViolations(violations);

  if (violations.length > 0) {
    console.error(`check-policy-writer: ${violations.length} violation(s) outside the named policy writers and their allowlists.`);
    return 1;
  }

  console.log("check-policy-writer: no policy file writes, refresh calls, or policy tool launches outside the named writers and their allowlists.");
  return 0;
}

process.exitCode = main();
