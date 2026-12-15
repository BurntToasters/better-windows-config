#!/usr/bin/env node
import { spawnSync } from "node:child_process";
import { mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

const scriptPath = fileURLToPath(import.meta.url);
const scriptDir = path.dirname(scriptPath);
const repoRoot = path.resolve(scriptDir, "..");

// tools/ and scripts/ hold PowerShell and Node helpers that can write the registry without a C# file,
// so they are scanned with the C# sources.
const scannedRoots = ["src", "tests", "tools", "scripts"];
const writerDirectory = path.join("src", "Bwc.Registry");
const skippedDirectories = new Set(["bin", "obj", "node_modules"]);
// Script files, mapped to the tokenizer that reads them. Batch files have their own quoting and REM comments.
const scriptExtensions = new Map([
  [".ps1", "ps1"],
  [".psm1", "ps1"],
  [".js", "js"],
  [".mjs", "js"],
  [".cjs", "js"],
  [".cmd", "bat"],
  [".bat", "bat"],
]);

// Native write entry points. Names match with or without the A, W, Ex, ExA, and ExW suffixes.
const nativeWritePatterns = [
  "Reg(?:SetValue|CreateKey|CreateKeyTransacted|DeleteKey|DeleteKeyTransacted|DeleteKeyValue|DeleteValue|DeleteTree|RenameKey|CopyTree|LoadKey|LoadAppKey|UnLoadKey|SaveKey|ReplaceKey|RestoreKey|SetKeySecurity|SetKeyValue|OverridePredefKey)(?:A|W|Ex|ExA|ExW)?",
  "(?:Nt|Zw)(?:SetValueKey|CreateKey|CreateKeyTransacted|DeleteKey|DeleteKeyTransacted|DeleteValueKey|RenameKey|LoadKey2|LoadKeyEx|LoadKey|UnloadKey2|UnloadKeyEx|UnloadKey|SaveKeyEx|SaveKey|SaveMergedKeys|ReplaceKey|RestoreKey|SetInformationKey)",
  "SH(?:SetValue|DeleteKey|DeleteValue|DeleteEmptyKey|CopyKey|RegSetUSValue|RegWriteUSValue|RegDeleteUSValue|RegCreateUSKey|RegOpenUSKey|RegDeleteEmptyUSKey)(?:A|W)?",
  // Security descriptor writes change who can read or write a key, so they count as writes too.
  "(?:TreeSetNamedSecurityInfo|SetNamedSecurityInfo|SetSecurityInfo)(?:A|W|Ex|ExA|ExW)?",
];

const nativeWriteIdentifier = new RegExp(`\\b(${nativeWritePatterns.join("|")})\\b`, "g");
const nativeWriteExactName = new RegExp(`^(?:${nativeWritePatterns.join("|")})$`);

// Managed registry writes. They are flagged only in files that reference a managed registry type,
// because the checker has no type information for a receiver.
// global::Microsoft.Win32.X and an alias such as Win::RegistryView name the registry types too, so the qualified and
// aliased forms count as references.
const managedTypeReference =
  /\bRegistryKey\b|\bRegistryHive\b|\bMicrosoft\.Win32\.Registry\w*|\bRegistry\.(?:CurrentUser|LocalMachine|Users|ClassesRoot|CurrentConfig|SetValue)\b|\b\w+::Registry\w*/;
const managedWriteCall =
  /\.(?:SetValue|CreateSubKey|DeleteSubKey|DeleteSubKeyTree|DeleteValue|SetAccessControl)\s*\(/;
const managedWriteCallGlobal = new RegExp(managedWriteCall.source, "g");
// A file that imports the registry statics with using static calls them with no receiver.
const usingStaticRegistry = /\busing\s+static\s+(?:global::)?Microsoft\.Win32\.Registry\w*/;
const bareManagedWriteCall = /(?<![\w.:])(?:SetValue|CreateSubKey|DeleteSubKey|DeleteSubKeyTree|DeleteValue|SetAccessControl)\s*\(/;
const managedWritableOpen = /\bOpenSubKey\s*\([^;]*?(?:,\s*true\s*\)|\bwritable\s*:\s*true)/;
const managedReadWriteRights = /\bReadWriteSubTree\b/;
// A SetValue or CreateSubKey call on a receiver the checker cannot type. Files that name no registry type are
// still checked for it, because the call can write a key. Files that name one use managedWriteCall instead.
const unnamedRegistryCall = /\.(?:SetValue|CreateSubKey)\s*\(/;
const unnamedRegistryCallGlobal = new RegExp(unnamedRegistryCall.source, "g");
const polDocumentDeclaration = /(?<![\w.])(?:(?:global::)?Bwc\.Gpo\.Pol\.)?PolDocument\s+([A-Za-z_]\w*)\b/g;
const polDocumentNamespaceImport = /\b(?:global\s+)?using\s+Bwc\.Gpo\.Pol\s*;/;

function createBlockScopes(code) {
  const scopes = [];
  const stack = [];
  for (let index = 0; index < code.length; index += 1) {
    if (code[index] === "{") {
      const scope = { start: index, end: code.length, parent: stack.at(-1) ?? null };
      scopes.push(scope);
      stack.push(scope);
    } else if (code[index] === "}" && stack.length > 0) {
      stack.pop().end = index;
    }
  }
  return scopes;
}

function getTypedPolDocumentDeclarations(code, scopes) {
  const declarations = [];
  const hasPolDocumentNamespaceImport = polDocumentNamespaceImport.test(code) &&
    !/\busing\s+PolDocument\s*=/.test(code);
  for (const match of code.matchAll(polDocumentDeclaration)) {
    const usesExactQualifiedType = /(?:(?:global::)?Bwc\.Gpo\.Pol\.)PolDocument\s/.test(match[0]);
    if (!usesExactQualifiedType && !hasPolDocumentNamespaceImport) {
      continue;
    }

    const name = match[1];
    const declarationIndex = match.index;
    const openParen = code.lastIndexOf("(", declarationIndex);
    const closeParen = code.indexOf(")", declarationIndex);
    const previousBlockBoundary = Math.max(
      code.lastIndexOf("{", declarationIndex),
      code.lastIndexOf("}", declarationIndex),
      code.lastIndexOf(";", declarationIndex),
    );
    const isParameter = openParen > previousBlockBoundary && closeParen > declarationIndex;
    const bodyOpen = isParameter ? code.indexOf("{", closeParen) : -1;
    const expressionBodyArrow = isParameter ? code.indexOf("=>", closeParen) : -1;
    const expressionBodyEnd = isParameter ? code.indexOf(";", closeParen) : -1;
    const isExpressionBody = expressionBodyArrow >= 0 && expressionBodyEnd > expressionBodyArrow &&
      (bodyOpen < 0 || expressionBodyArrow < bodyOpen);
    const parameterScope = bodyOpen >= 0 ? scopes.find((scope) => scope.start === bodyOpen) : undefined;
    const enclosingScope = scopes
      .filter((scope) => scope.start < declarationIndex && declarationIndex < scope.end)
      .sort((left, right) => right.start - left.start)[0];
    const scope = isExpressionBody ? enclosingScope : parameterScope ?? enclosingScope;
    if (scope) {
      declarations.push({
        name,
        index: declarationIndex,
        end: isExpressionBody ? expressionBodyEnd : scope.end,
        scope,
      });
    }
  }

  return declarations;
}

function hasTypedPolDocumentReceiver(callIndex, receiver, declarations, scopes) {
  const callScopes = scopes
    .filter((scope) => scope.start < callIndex && callIndex < scope.end)
    .sort((left, right) => left.start - right.start);
  if (callScopes.length === 0) {
    return false;
  }

  const typed = declarations.some((declaration) =>
    declaration.name === receiver && declaration.index < callIndex && callIndex < declaration.end &&
    callScopes.includes(declaration.scope));
  return typed;
}

function topLevelCallArguments(code, callIndex) {
  const openParen = code.indexOf("(", callIndex);
  if (openParen < 0) {
    return null;
  }

  const argumentsList = [];
  let argumentStart = openParen + 1;
  let parentheses = 0;
  let brackets = 0;
  let braces = 0;
  for (let index = openParen + 1; index < code.length; index += 1) {
    const character = code[index];
    if (character === "(" ) {
      parentheses += 1;
    } else if (character === ")") {
      if (parentheses > 0) {
        parentheses -= 1;
      } else if (brackets === 0 && braces === 0) {
        const lastArgument = code.slice(argumentStart, index).trim();
        if (lastArgument.length > 0 || argumentsList.length > 0) {
          argumentsList.push(lastArgument);
        }
        return argumentsList;
      }
    } else if (character === "[") {
      brackets += 1;
    } else if (character === "]" && brackets > 0) {
      brackets -= 1;
    } else if (character === "{") {
      braces += 1;
    } else if (character === "}" && braces > 0) {
      braces -= 1;
    } else if (character === "," && parentheses === 0 && brackets === 0 && braces === 0) {
      argumentsList.push(code.slice(argumentStart, index).trim());
      argumentStart = index + 1;
    }
  }

  return null;
}

function hasFourTypedPolDocumentSetValueArguments(code, callIndex) {
  const args = topLevelCallArguments(code, callIndex);
  return args?.length === 4 && /\bPolValueType\b/.test(args[2]);
}

function isPolDocumentValueCall(code, line, lineOffset, match, declarations, scopes) {
  if (!/^\.\s*SetValue\s*\(/.test(match[0])) {
    return false;
  }

  const receiverMatch = line.slice(0, match.index).match(/(?:^|[^A-Za-z0-9_.$?])([A-Za-z_]\w*)\s*$/);
  const receiver = receiverMatch?.[1];
  const callIndex = lineOffset + match.index;
  return receiver !== undefined && hasFourTypedPolDocumentSetValueArguments(code, callIndex) &&
    hasTypedPolDocumentReceiver(
      callIndex,
      receiver,
      declarations,
      scopes,
    );
}

// Process launches of reg.exe or regedit.exe.
const processLaunchReference = /\bProcess(?:StartInfo)?\b|\bShellExecute\b|\bCreateProcess\w*\b/;
const regExecutableLiteral = /^(?:.*[\\/])?(?:reg|regedit)(?:\.exe)?$/i;
const regWriteCommandLiteral = /\b(?:reg|regedit)(?:\.exe)?\s+(?:add|delete|copy|save|restore|load|unload|import|\/s)\b/i;

// Script rules. The reg command is read from code, where a PowerShell call is code and its arguments are not.
const regWriteCommandCode = /\breg(?:\.exe)?\s+(?:add|delete|copy|save|restore|load|unload|import)\b/i;
// A PowerShell call operator launches reg or regedit by a quoted or full path, which the code text blanks. Read the
// text with strings kept. regedit /s imports a file without a prompt.
const powerShellRegWriteLaunch =
  /&\s*['"]?(?:[^\s'"]*[\\/])?(?:reg|regedit)(?:\.exe)?['"]?\s+(?:add|delete|copy|save|restore|load|unload|import|\/s)\b/i;
const registryPathText = /\bHK(?:CU|LM|CR|U|CC)\b|\bHKEY_[A-Z_]+\b|\bRegistry::/i;
const powerShellRegistryWrite = /\b(?:Set|New|Remove|Clear|Rename|Copy|Move)-(?:ItemProperty|Item)\b|\bSet-Acl\b/i;
const scriptProcessLaunch =
  /\bchild_process\b|\bspawn(?:Sync)?\b|\bexec(?:File|Sync|FileSync)?\s*\(|\bStart-Process\b|\bProcess(?:StartInfo)?\b|\bShellExecute\b/i;

// Files that may call native write APIs. Each entry records why it is exempt.
const nativeWriteAllowlist = new Map([
  [
    "tests/Bwc.E2E/Harness/SandboxRegistry.cs",
    "Restores a DACL on a sandbox key under the run root through RegSetKeySecurity with WRITE_DAC alone. A managed writable open needs the read rights that the test's deny ACE removes.",
  ],
  [
    "tests/Bwc.Registry.Tests/RegistryLinkFixture.cs",
    "Creates and removes symbolic link keys for the guard tests. The writer never creates links, so the test fixture is the only source of link inputs.",
  ],
  [
    "tests/Bwc.E2E/List/ListKeyIdentityTests.cs",
    "Creates one NUL-named value under the run root with NtSetValueKey, the only API that takes a counted name. The run key is removed in finally.",
  ],
  [
    "tools/Bwc.Oracle.Capture/RegistryGuard.cs",
    "Writes only HKCU/Software/BWC-Oracle and the Applets/Regedit key, through the guarded native call.",
  ],
  [
    "tests/Bwc.E2E/Hives/HiveMountNative.cs",
    "Calls RegUnLoadKey once, from the finally block of the elevated hive test, on the mount plus run id under HKEY_USERS. The managed handles of the test are closed first.",
  ],
  [
    "tools/Bwc.Oracle.Capture/RegistryNative.cs",
    "Reads raw values with RegQueryValueEx and restores them only under BWC-Oracle and the Applets/Regedit key.",
  ],
]);

// Test and harness files that write managed registry values. Each write is confined to a run root
// under HKCU\Software\BWC-E2E by the file's own helper, and the file is listed so a new managed
// write must be reviewed.
const managedWriteAllowlist = new Map([
  [
    "tests/Bwc.E2E/Harness/SandboxRegistry.cs",
    "The E2E harness owns HKCU\\Software\\BWC-E2E\\<run-id> and validates relative paths before writing.",
  ],
  [
    "tests/Bwc.E2E/Harness/AppletState.cs",
    "Restores the classic regedit applet key from its own snapshot. Writes go only under Applets/Regedit.",
  ],
  [
    "tools/Bwc.Oracle.Capture/Gpedit/Session/GpeditRegistry.cs",
    "Deletes only Software/Policies/BWC-Oracle and Software/BWC-Oracle-Gpedit (HKLM and HKCU) and the HKCU self test key. " +
      "AssertAllowed refuses every other key before the delete.",
  ],
  [
    "tests/Bwc.E2E/Gpedit/Interop/GpeditInteropSupport.cs",
    "Backs up, clears, and restores only the four fixed BWC-Oracle fixture keys (HKLM/HKCU Software/Policies/BWC-Oracle and Software/BWC-Oracle-Gpedit) through AssertAllowed.",
  ],
  [
    "tests/Bwc.E2E/Secpol/SecpolLiveCaseSupport.cs",
    "Snapshots one value through the 64-bit view and restores it byte for byte in finally, repairing only a value attributed to its own edit and refusing every other key; the self test writes only HKCU/Software/BWC-E2E/<run-id>.",
  ],
  [
    "tools/Bwc.Oracle.Capture/Gpedit/Session/SelfTest.cs",
    "Creates and deletes only HKCU/Software/BWC-Oracle-Gpedit-Selftest to exercise the session restore without elevation.",
  ],
  ["tests/Bwc.Registry.Tests/RegFileExporterTests.cs", "Seeds and removes sandbox run keys for export tests."],
  ["tests/Bwc.Registry.Tests/RegFileImporterTests.cs", "Seeds and removes sandbox run keys for import tests."],
  ["tests/Bwc.Registry.Tests/RegistryFinderTests.cs", "Seeds and removes sandbox run keys for find tests."],
  ["tests/Bwc.Registry.Tests/RegistryReaderTests.cs", "Seeds sandbox run keys with typed values for reader tests."],
  ["tests/Bwc.Registry.Tests/RegistrySecurityTests.cs", "Seeds and removes sandbox run keys for security tests."],
  ["tests/Bwc.Registry.Tests/RegistryStoreTests.cs", "Seeds and removes sandbox run keys for store tests."],
  ["tests/Bwc.Registry.Tests/RegistryValueNulNameTests.cs", "Seeds sandbox run keys with typed and NUL-named values for NUL-name tests."],
  ["tests/Bwc.Registry.Tests/RegistryWriterSandboxTests.cs", "Seeds and removes sandbox run keys for writer tests."],
  ["tests/Bwc.E2E/CommandLine/CommandLineTests.cs", "Seeds E2E run keys through the harness for command-line tests."],
  ["tests/Bwc.E2E/ContextMenus/ContextMenuTests.cs", "Seeds E2E run keys through the harness for context-menu tests."],
  ["tests/Bwc.E2E/Controls/ControlTestSupport.cs", "Seeds E2E run keys through the harness for control tests."],
  ["tests/Bwc.E2E/Editing/EditingTests.cs", "Seeds E2E run keys through the harness for editing tests."],
  ["tests/Bwc.E2E/Favorites/FavoritesTests.cs", "Seeds E2E run keys through the harness for favorites tests."],
  ["tests/Bwc.E2E/Find/FindTests.cs", "Seeds E2E run keys through the harness for find tests."],
  ["tests/Bwc.E2E/Hex/HexEditingTests.cs", "Seeds E2E run keys through the harness for hex editing tests."],
  ["tests/Bwc.E2E/Hives/HiveTests.cs", "Seeds E2E run keys through the harness for hive tests."],
  [
    "tests/Bwc.E2E/Hives/HiveMountTests.cs",
    "Seeds the sandbox key through SandboxRegistry for the elevated hive test. Its mount is never written by managed code.",
  ],
  ["tests/Bwc.E2E/Remote/RemoteRegistryTests.cs", "Seeds E2E run keys through the harness for remote registry tests."],
  ["tests/Bwc.E2E/Hex/HexViewerTests.cs", "Seeds E2E run keys through the harness for hex viewer tests."],
  ["tests/Bwc.E2E/ImportExport/ImportExportTests.cs", "Seeds E2E run keys through the harness for import and export tests."],
  ["tests/Bwc.E2E/Permissions/PermissionsTests.cs", "Seeds E2E run keys through the harness for permissions tests."],
  [
    "tests/Bwc.E2E/Installer/InstallerRun.cs",
    "Writes the fixed RollbackMarker only to the existing HKCU uninstall key under Software/BWC-E2E/<run-id> in per-user tests, and cleanup removes only its own run key. " +
      "Machine-mode tests are rejected by the marker helper and clean only their HKLM (64-bit view) run key and empty BWC-E2E parent.",
  ],
  [
    "tools/Bwc.Oracle.Capture/RegistryGuard.cs",
    "Writes only HKCU/Software/BWC-Oracle and the Applets/Regedit key, which OracleSession snapshots and restores.",
  ],
  ["tests/Bwc.E2E/Print/PrintTests.cs", "Seeds E2E run keys through the harness for print tests."],
  ["tests/Bwc.E2E/Print/PrintTestSupport.cs", "Seeds E2E run keys through the harness for the print guard and PDF tests."],
]);

// Seeds made through the E2E harness's SandboxRegistry, which accepts only paths under the run root.
const sandboxedSeedReason = "Seeds through SandboxRegistry, which confines every write to Software/BWC-E2E/<run-id>.";

// C# files that name no registry type but call SetValue or CreateSubKey. Each entry says what the receiver is.
const unnamedCallAllowlist = new Map([
  [
    "src/Bwc.UI/Menu/MenuItemActions.cs",
    "Calls DependencyObject.SetValue to store a menu action on the item. No registry API is reached.",
  ],
  [
    "tests/Bwc.Gpo.Tests/PolWriterTests.cs",
    "Calls PolDocument.SetValue, the in-memory Registry.pol model. No registry API is reached.",
  ],
  [
    "tests/Bwc.Gpo.Tests/GpoStorePolHelper.cs",
    "Calls PolDocument.SetValue, the in-memory Registry.pol model. No registry API is reached.",
  ],
  [
    "src/Bwc.Policy/Model/PolicyStateWriter.cs",
    "Calls PolDocument.SetValue, the in-memory Registry.pol model. The GPO files are written only by GpoFileWriter.",
  ],
  [
    "tests/Bwc.Gpo.Tests/PolRoundTripTests.cs",
    "Calls PolDocument.SetValue, the in-memory Registry.pol model. No registry API is reached.",
  ],
  [
    "tests/Bwc.Policy.Tests/Blind/StateBlindTests.cs",
    "Calls PolDocument.SetValue, the in-memory Registry.pol model. No registry API is reached.",
  ],
  [
    "tests/Bwc.E2E/Gpedit/Filter/GpeditFilterSupport.cs",
    "Calls PolDocument.SetValue inside a save of the E2E sandbox store. No registry API is reached.",
  ],
  [
    "tests/Bwc.E2E/Gpedit/GpeditConflictTests.cs",
    "Calls PolDocument.SetValue inside a save of the E2E sandbox store. No registry API is reached.",
  ],
  [
    "tests/Bwc.Policy.Tests/Blind/FilterStoreBlindTests.cs",
    "Calls PolDocument.SetValue, the in-memory Registry.pol model. No registry API is reached.",
  ],
  [
    "tests/Bwc.E2E/Tree/TreeCanRenameTests.cs",
    "Seeds two keys under the E2E run root through SandboxRegistry, the harness writer.",
  ],
  [
    "src/Bwc.Regedit/Controllers/ValueCommands.cs",
    "Sets a hex dialog model in memory (HexViewerDialog and HexEditorDialog), and writes through RegistryStore, the guarded writer.",
  ],
  [
    "src/Bwc.Registry/RegFile/RegFileImporter.cs",
    "Writes imported values through RegistryStore, the product writer that RegistryWriter guards.",
  ],
  [
    "src/Bwc.Registry/RegistryStore.cs",
    "The product store. It calls RegistryWriter, the only native writer, and the writer checks every path.",
  ],
  [
    "src/Bwc.Update/Helper/ShortcutAumid.cs",
    "IPropertyStore.SetValue of a shortcut's AppUserModelID (a COM property store of a .lnk file, not the registry).",
  ],
  [
    "tests/Bwc.Core.Tests/LogTests.cs",
    "Calls FieldInfo.SetValue and PropertyInfo.SetValue, through reflection, on the private state of Bwc.Core.Log. No registry API is reached.",
  ],
  ["tests/Bwc.E2E/ContextMenus/ContextMenuTests.cs", sandboxedSeedReason],
  ["tests/Bwc.E2E/Favorites/FavoritesFixesTests.cs", sandboxedSeedReason],
  ["tests/Bwc.E2E/Hex/HexEditingFixesTests.cs", sandboxedSeedReason],
  ["tests/Bwc.E2E/List/ListRenameFocusTests.cs", sandboxedSeedReason],
  ["tests/Bwc.E2E/List/ListKeyIdentityTests.cs", sandboxedSeedReason],
  ["tests/Bwc.E2E/Dialogs/BinaryViewerTests.cs", sandboxedSeedReason],
  ["tests/Bwc.E2E/Dialogs/ClassicDialogTests.cs", sandboxedSeedReason],
  ["tests/Bwc.E2E/HarnessTests.cs", sandboxedSeedReason],
  ["tests/Bwc.E2E/Hex/HexViewerTests.cs", sandboxedSeedReason],
  ["tests/Bwc.E2E/Icons/IconTests.cs", sandboxedSeedReason],
  ["tests/Bwc.E2E/List/LargeListSelectionTests.cs", sandboxedSeedReason],
  ["tests/Bwc.E2E/Navigation/AddressBarTests.cs", sandboxedSeedReason],
  ["tests/Bwc.E2E/Navigation/NavigationTests.cs", sandboxedSeedReason],
  ["tests/Bwc.E2E/Tree/TreeBehaviorTests.cs", sandboxedSeedReason],
  [
    "tests/Bwc.Registry.Tests/RegistryWriterGuardTests.cs",
    "Calls RegistryWriter under test with a policy rooted at the run's own Software/BWC-E2E/<run-id> key.",
  ],
  [
    "tests/Bwc.Registry.Tests/RegistryValueNulNameTests.cs",
    "Seeds through RegistryWriter with a SandboxWritePolicy rooted at the run's own Software/BWC-E2E/<run-id> key.",
  ],
  [
    "tests/Bwc.Registry.Tests/RegistryWriterHardeningTests.cs",
    "Calls RegistryWriter under test with a policy rooted at the run's own Software/BWC-E2E/<run-id> key.",
  ],
]);

// C# files that start classic or Hub processes whose literal names reg or regedit. Each entry says why it is safe.
const launchAllowlist = new Map([
  [
    "src/Bwc.UI/Icons/IconSelfCheck.cs",
    "E2E flavor only. Names regedit.exe as the module whose icons it loads with LoadLibraryEx; it starts no process.",
  ],
  [
    "tests/Bwc.E2E/Installer/InstallerUpdateTests.cs",
    "Starts classic regedit to look at the installed state. Its writes go through the harness, not a reg command.",
  ],
  [
    "tools/Bwc.Oracle.Capture/MetricsCommand.cs",
    "Starts classic regedit for the oracle capture, under the applet snapshot and restore of OracleSession.",
  ],
  [
    "tools/Bwc.Oracle.Capture/RegeditProcess.cs",
    "Starts classic regedit for the oracle capture, under the applet snapshot and restore of OracleSession.",
  ],
]);

// C# files whose reg command literal is text, not a command.
const commandLiteralAllowlist = new Map([
  [
    "tools/Bwc.Oracle.Capture/Program.cs",
    "Prints a help line that names a reg import case. It runs no command.",
  ],
]);

// Script files that write the registry or call a registry-writing command. Each entry records why.
const scriptWriteAllowlist = new Map([
  [
    "scripts/check-registry-writer.js",
    "Defines the patterns this checker looks for. Its own literals are the patterns, not registry writes.",
  ],
  [
    "scripts/oracle.js",
    "Names the regedit oracle as a --tool value and starts only the oracle tools it builds. It runs no reg command.",
  ],
  [
    "scripts/run-app.js",
    "Starts the built Hub or Registry Editor for a developer run. It passes the user's arguments and no reg command.",
  ],
  [
    "tests/Bwc.E2E/Theme/classic-selection-oracle.ps1",
    "Starts its own regedit.exe and restores the Applets/Regedit key from its own reg export. Writes only that key.",
  ],
]);

const usage = `Usage: node scripts/check-registry-writer.js [options]

Scans every .cs, NativeMethods.txt, .ps1, .psm1, .js, .mjs, .cjs, .cmd, and .bat file under src/, tests/, tools/, and scripts/
(skipping bin/, obj/, and node_modules/). Fails when a file outside the registry writer (src/Bwc.Registry/
RegistryWriter*.cs) names a native write API, when a managed registry write appears outside the allowlist,
when a SetValue or CreateSubKey call sits in a file that names no registry type, when a script runs a reg
write command or a PowerShell registry cmdlet on an HKCU/HKLM path, or when a file launches reg.exe or
regedit.exe to write. Comments are stripped before matching. String literals are matched only when their
whole content is an API name or a reg command line, except in scripts, where the code text is matched.

Options:
  --root <repo>   Repository root to scan (default: the script's parent folder)
  --self-test     Create a temporary tree with one violation of each rule family and a clean
                  file, require the scan to report exactly the violations, then clean up.
  --help          Show this help
`;

function parseArgs(argv) {
  const options = {
    root: repoRoot,
    selfTest: false,
    help: false,
  };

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

function isWriterFile(relative) {
  const directory = path.posix.dirname(relative);
  return directory === writerDirectory.split(path.sep).join("/") && /^RegistryWriter.*\.cs$/.test(path.posix.basename(relative));
}

function isWriterNativeMethods(relative) {
  return relative === `${writerDirectory.split(path.sep).join("/")}/NativeMethods.txt`;
}

// Walks C# source once. Returns the source with comments and literal contents blanked, plus each
// string literal with the offset where it starts.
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

// Walks a script. kind is "js", "ps1", or "bat". Returns the code with comments and string contents blanked (code),
// the text with comments blanked and strings kept (withStrings), and each string literal with its offset.
function tokenizeScript(source, kind) {
  // A batch REM line or :: label comment is blanked before the walk. Blanking keeps every offset and line number.
  if (kind === "bat") {
    source = source.replace(/^[ \t]*(?:rem(?=\s|$)|::)[^\n]*/gim, (line) => " ".repeat(line.length));
  }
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

    if (isJs ? character === "/" && next === "/" : kind === "ps1" && character === "#") {
      const start = index;
      while (index < source.length && source[index] !== "\n") {
        index += 1;
      }

      blank(code, start, index);
      blank(withStrings, start, index);
      continue;
    }

    if (isJs ? character === "/" && next === "*" : kind === "ps1" && character === "<" && next === "#") {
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

    // Batch quotes only double quotes, and a batch string has no escape character.
    const quoted = kind === "bat"
      ? character === '"'
      : character === "'" || character === '"' || (isJs && character === "`");
    if (quoted) {
      // JavaScript escapes with a backslash. PowerShell escapes with a backtick in double quotes, and doubles a single quote.
      const escape = isJs ? "\\" : kind === "ps1" && character === '"' ? "`" : null;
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
  violations.push({ file: relative, line, rule, detail });
}

function scanNativeMethods(relative, source, violations) {
  if (isWriterNativeMethods(relative)) {
    return;
  }

  const lines = source.split(/\r?\n/);
  lines.forEach((rawLine, index) => {
    const line = rawLine.trim();
    if (line === "" || line.startsWith("//")) {
      return;
    }

    if (nativeWriteExactName.test(line)) {
      addViolation(violations, relative, index + 1, "native-write-name", line);
    }
  });
}

function scanSource(root, relative, source, violations) {
  const { code, literals } = tokenize(source);
  const codeLines = code.split("\n");
  const blockScopes = createBlockScopes(code);
  const polDocumentDeclarations = getTypedPolDocumentDeclarations(code, blockScopes);

  if (!isWriterFile(relative) && !nativeWriteAllowlist.has(relative)) {
    codeLines.forEach((line, lineIndex) => {
      const seen = new Set();
      for (const match of line.matchAll(nativeWriteIdentifier)) {
        if (seen.has(match[1])) {
          continue;
        }

        seen.add(match[1]);
        addViolation(violations, relative, lineIndex + 1, "native-write-name", match[1]);
      }
    });

    for (const literal of literals) {
      if (nativeWriteExactName.test(literal.text.trim())) {
        addViolation(violations, relative, lineOf(source, literal.offset), "native-write-name", literal.text.trim());
      }
    }
  }

  if (managedTypeReference.test(code) && !managedWriteAllowlist.has(relative) && !isWriterFile(relative)) {
    const importsRegistryStatics = usingStaticRegistry.test(code);
    let lineOffset = 0;
    codeLines.forEach((line, lineIndex) => {
      let hasManagedWriteCall = false;
      for (const match of line.matchAll(managedWriteCallGlobal)) {
        if (!isPolDocumentValueCall(code, line, lineOffset, match, polDocumentDeclarations, blockScopes)) {
          hasManagedWriteCall = true;
          break;
        }
      }

      const hasBareWriteCall = importsRegistryStatics && bareManagedWriteCall.test(line);
      if (hasManagedWriteCall || hasBareWriteCall || managedWritableOpen.test(line) || managedReadWriteRights.test(line)) {
        addViolation(violations, relative, lineIndex + 1, "managed-write", line.trim());
      }
      lineOffset += line.length + 1;
    });
  } else if (!managedTypeReference.test(code) && !isWriterFile(relative) && !unnamedCallAllowlist.has(relative)) {
    let lineOffset = 0;
    codeLines.forEach((line, lineIndex) => {
      let hasUnnamedCall = false;
      for (const match of line.matchAll(unnamedRegistryCallGlobal)) {
        if (!isPolDocumentValueCall(code, line, lineOffset, match, polDocumentDeclarations, blockScopes)) {
          hasUnnamedCall = true;
          break;
        }
      }

      if (hasUnnamedCall) {
        addViolation(violations, relative, lineIndex + 1, "unnamed-registry-call", line.trim());
      }
      lineOffset += line.length + 1;
    });
  }

  if (processLaunchReference.test(code)) {
    for (const literal of literals) {
      const text = literal.text.trim();
      if (regExecutableLiteral.test(text) && !launchAllowlist.has(relative)) {
        addViolation(violations, relative, lineOf(source, literal.offset), "reg-process-launch", text);
      }
    }
  }

  for (const literal of literals) {
    if (regWriteCommandLiteral.test(literal.text) && !commandLiteralAllowlist.has(relative)) {
      addViolation(violations, relative, lineOf(source, literal.offset), "reg-write-command", literal.text.trim());
    }
  }
}

function scanScript(relative, source, kind, violations) {
  if (scriptWriteAllowlist.has(relative)) {
    return;
  }

  const { code, withStrings, literals } = tokenizeScript(source, kind);
  const codeLines = code.split("\n");
  const textLines = withStrings.split("\n");

  // Native API names count wherever they are written, including a P/Invoke name in a string.
  textLines.forEach((line, lineIndex) => {
    const seen = new Set();
    for (const match of line.matchAll(nativeWriteIdentifier)) {
      if (seen.has(match[1])) {
        continue;
      }

      seen.add(match[1]);
      addViolation(violations, relative, lineIndex + 1, "native-write-name", match[1]);
    }
  });

  codeLines.forEach((line, lineIndex) => {
    if (regWriteCommandCode.test(line) || powerShellRegWriteLaunch.test(textLines[lineIndex] ?? "")) {
      addViolation(violations, relative, lineIndex + 1, "reg-write-command", line.trim());
    }

    if (unnamedRegistryCall.test(line)) {
      addViolation(violations, relative, lineIndex + 1, "unnamed-registry-call", line.trim());
    }

    if (powerShellRegistryWrite.test(line) && registryPathText.test(textLines[lineIndex] ?? "")) {
      addViolation(violations, relative, lineIndex + 1, "ps-registry-write", line.trim());
    }
  });

  if (scriptProcessLaunch.test(code)) {
    for (const literal of literals) {
      const text = literal.text.trim();
      if (regExecutableLiteral.test(text)) {
        addViolation(violations, relative, lineOf(source, literal.offset), "reg-process-launch", text);
      }
    }
  }

  // A command string handed to a shell (execSync("reg add ...")) is code too, though the code text blanks it. Prose
  // that names a reg command is not flagged, so the literal check runs only in a file that starts a process.
  if (!scriptProcessLaunch.test(code)) {
    return;
  }
  for (const literal of literals) {
    if (regWriteCommandLiteral.test(literal.text)) {
      addViolation(violations, relative, lineOf(source, literal.offset), "reg-write-command", literal.text.trim());
    }
  }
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

    scanSource(root, relative, source, violations);
  }

  return violations;
}

function printViolations(violations) {
  for (const violation of violations) {
    console.error(`${violation.file}:${violation.line}: ${violation.rule}: ${violation.detail}`);
  }
}

function runSelfTest() {
  const temporaryRoot = mkdtempSync(path.join(tmpdir(), "bwc-registry-writer-"));

  try {
    const fixtures = {
      "src/Fixture/NativeWriteSuffixes.cs": [
        "internal static class NativeWriteSuffixes",
        "{",
        "    internal static void Write() { RegSetValueExW(); RegCreateKey(); }",
        "    internal static void Nt() => NtSetValueKey();",
        "    internal static void Shell() => SHSetValueW();",
        "}",
      ],
      "src/Fixture/EntryPointLiteral.cs": [
        "using System.Runtime.InteropServices;",
        "internal static class EntryPointLiteral",
        "{",
        '    [DllImport("advapi32.dll", EntryPoint = "RegDeleteKeyExA")]',
        "    internal static extern int Delete();",
        "}",
      ],
      "src/Fixture/NativeMethods.txt": ["RegDeleteValueW", "RegSetKeySecurity"],
      "src/Fixture/SecurityInfo.cs": [
        "internal static class SecurityInfo",
        "{",
        "    internal static void Set() { SetSecurityInfo(); SetNamedSecurityInfoW(); }",
        "    internal static void Tree() => TreeSetNamedSecurityInfoW();",
        "}",
      ],
      "src/Fixture/ManagedWrite.cs": [
        "using Microsoft.Win32;",
        "internal static class ManagedWrite",
        "{",
        "    internal static void Write(RegistryKey key) => key.SetValue(\"A\", 1);",
        "    internal static void Open() => Registry.CurrentUser.OpenSubKey(\"x\", writable: true);",
        "}",
      ],
      "src/Fixture/PolDocumentAndRegistry.cs": [
        "using Bwc.Gpo.Pol;",
        "using Microsoft.Win32;",
        "internal static class PolDocumentAndRegistry",
        "{",
        "    internal static void Write(PolDocument document)",
        "    {",
        "        document.SetValue(\"Software\\\\Policies\\\\Fixture\", \"A\", PolValueType.DWord, new byte[] { 1, 0, 0, 0 });",
        "        Registry.SetValue(\"HKCU\\\\Software\\\\Fixture\", \"A\", 1);",
        "        dynamic unknown = new object();",
        "        unknown.SetValue(1);",
        "    }",
        "    internal static void WriteExpression(PolDocument expressionDocument) => expressionDocument.SetValue(\"Software\\\\Policies\\\\Fixture\", \"B\", PolValueType.DWord, new byte[] { 2, 0, 0, 0 });",
        "    internal static void Dotted(PolDocument document) => wrapper.document.SetValue(\"Software\\\\Policies\\\\Fixture\", \"C\", PolValueType.DWord, new byte[] { 3, 0, 0, 0 });",
        "    internal static void WrongNamespace(Other.PolDocument alien) => alien.SetValue(\"Software\\\\Policies\\\\Fixture\", \"D\", PolValueType.DWord, new byte[] { 4, 0, 0, 0 });",
        "    internal static void WrongArity(PolDocument document) => document.SetValue(\"Software\\\\Policies\\\\Fixture\", \"E\", PolValueType.DWord);",
        "}",
      ],
      "src/Fixture/ProcessLaunch.cs": [
        "using System.Diagnostics;",
        "internal static class ProcessLaunch",
        "{",
        '    internal static void Query() => Process.Start(new ProcessStartInfo("reg.exe", "query HKCU"));',
        '    internal static void Write() => Process.Start(new ProcessStartInfo("cmd.exe", "/c reg add HKCU\\\\x"));',
        "}",
      ],
      "src/Fixture/CommandLine.cs": [
        "internal static class CommandLine",
        "{",
        '    internal const string Command = "cmd /c reg add HKCU\\\\Software\\\\x /v a";',
        "}",
      ],
      "src/Bwc.Registry/RegistryWriter.Fixture.cs": [
        "namespace Bwc.Registry;",
        "internal static partial class RegistryWriterFixture",
        "{",
        "    internal static void Write() => RegSetValueEx();",
        "}",
      ],
      "src/Fixture/Clean.cs": [
        "// RegSetValueEx and NtSetValueKey may appear in comments.",
        "/* RegCreateKey and RegistryKey.SetValue(...) in a block comment. */",
        "internal static class Clean",
        "{",
        '    internal const string Message = "RegSaveKey did not create the hive file.";',
        '    internal const string Url = "https://example.test/RegDeleteKey";',
        "    internal static string Read() => Registry.Read();",
        "}",
      ],
      "tools/Fixture/Unnamed.cs": [
        "internal static class Unnamed",
        "{",
        "    internal static void Set(object target) => Set(target);",
        "    internal static void Call(dynamic target) => target.SetValue(1);",
        "}",
      ],
      "tools/Fixture/PolDocumentAlias.cs": [
        "using Bwc.Gpo.Pol;",
        "using PolDocument = Other.PolDocument;",
        "internal static class PolDocumentAlias",
        "{",
        "    internal static void Write(PolDocument document) => document.SetValue(\"Software\\\\Policies\\\\Fixture\", \"A\", PolValueType.DWord, new byte[] { 1, 0, 0, 0 });",
        "}",
      ],
      "scripts/Fixture/Registry.ps1": [
        "# reg add HKCU is only a comment",
        "& reg.exe add 'HKCU:/Software/Fixture' /v a /d 1",
        "Set-ItemProperty -Path 'HKCU:/Software/Fixture' -Name a -Value 1",
        "Set-ItemProperty -Path (Join-Path $env:TEMP 'fixture') -Name a -Value 1",
        "$key.SetValue('a', 1)",
      ],
      "scripts/Fixture/Clean.ps1": [
        "# Set-ItemProperty HKCU:/x is a comment",
        "Write-Output 'Set-ItemProperty HKCU:/x is text'",
        "Set-Content -Path (Join-Path $env:TEMP 'x.txt') -Value 'a'",
      ],
      "scripts/Fixture/Launch.js": [
        "import { execFileSync } from 'node:child_process';",
        "execFileSync('reg', ['add', 'HKCU/Software/Fixture']);",
      ],
      "scripts/Fixture/Names.js": [
        "// RegSetValueEx in a comment is fine.",
        "const api = 'RegSetValueExW';",
      ],
      "scripts/Fixture/Clean.js": [
        "// reg add HKCU is only a comment",
        "const text = 'reg add HKCU is text';",
        "module.exports = { text };",
      ],
      "scripts/Fixture/CommandString.js": [
        "import { execSync } from 'node:child_process';",
        'execSync("cmd /c reg add HKCU\\\\Software\\\\Fixture /v a /d 1");',
      ],
      "scripts/Fixture/AmpersandWriter.ps1": [
        "& 'reg.exe' add 'HKCU\\Software\\Fixture' /v a /d 1",
        '& "$env:SystemRoot\\System32\\regedit.exe" /s C:\\Temp\\fixture.reg',
        "Write-Output 'reg.exe query is read only'",
      ],
      "scripts/Fixture/Module.psm1": [
        "function Set-Fixture {",
        "    Set-ItemProperty -Path 'HKCU:/Software/Fixture' -Name a -Value 1",
        "}",
      ],
      "scripts/Fixture/Batch.cmd": [
        "@echo off",
        "reg add HKCU\\Software\\Fixture /v a /d 1",
        "REM reg add HKCU\\Software\\Comment is a comment",
      ],
      "scripts/Fixture/Legacy.bat": [
        "@echo off",
        'reg.exe import "C:\\Temp\\fixture.reg"',
      ],
      "scripts/Fixture/Clean.bat": [
        "@echo off",
        "reg query HKCU\\Software\\Fixture",
        "REM reg add HKCU\\Software\\Fixture is a comment",
      ],
      "src/Fixture/UsingStaticWrite.cs": [
        "using static Microsoft.Win32.Registry;",
        "internal static class UsingStaticWrite",
        "{",
        '    internal static void Write() => SetValue("HKEY_CURRENT_USER\\\\Software\\\\Fixture", "A", 1);',
        "}",
      ],
      "src/Fixture/UsingStaticClean.cs": [
        "using static System.Math;",
        "internal static class UsingStaticClean",
        "{",
        "    internal static int Pick() => Max(1, 2);",
        "}",
      ],
      "src/Fixture/QualifiedWrite.cs": [
        "internal static class QualifiedWrite",
        "{",
        '    internal static void Remove(dynamic key) => key.DeleteValue("A", global::Microsoft.Win32.RegistryValueKind.DWord);',
        "}",
      ],
      "src/Fixture/AliasWrite.cs": [
        "using Win = Microsoft.Win32;",
        "internal static class AliasWrite",
        "{",
        '    internal static void Remove(dynamic key, Win::RegistryView view) => key.DeleteValue("A");',
        "}",
      ],
    };

    for (const [relative, lines] of Object.entries(fixtures)) {
      const filePath = path.join(temporaryRoot, ...relative.split("/"));
      mkdirSync(path.dirname(filePath), { recursive: true });
      writeFileSync(filePath, lines.join("\n") + "\n", "utf8");
    }

    const result = spawnSync(process.execPath, [scriptPath, "--root", temporaryRoot], { encoding: "utf8" });
    const output = `${result.stdout ?? ""}${result.stderr ?? ""}`;

    if (result.status !== 1) {
      throw new Error(`Self-test expected exit code 1 but got ${result.status}.\n${output}`);
    }

    const expectedFragments = [
      "src/Fixture/NativeWriteSuffixes.cs:3: native-write-name: RegSetValueExW",
      "src/Fixture/NativeWriteSuffixes.cs:3: native-write-name: RegCreateKey",
      "src/Fixture/NativeWriteSuffixes.cs:4: native-write-name: NtSetValueKey",
      "src/Fixture/NativeWriteSuffixes.cs:5: native-write-name: SHSetValueW",
      "src/Fixture/EntryPointLiteral.cs:4: native-write-name: RegDeleteKeyExA",
      "src/Fixture/NativeMethods.txt:1: native-write-name: RegDeleteValueW",
      "src/Fixture/NativeMethods.txt:2: native-write-name: RegSetKeySecurity",
      "src/Fixture/SecurityInfo.cs:3: native-write-name: SetSecurityInfo",
      "src/Fixture/SecurityInfo.cs:3: native-write-name: SetNamedSecurityInfoW",
      "src/Fixture/SecurityInfo.cs:4: native-write-name: TreeSetNamedSecurityInfoW",
      "src/Fixture/ManagedWrite.cs:4: managed-write",
      "src/Fixture/ManagedWrite.cs:5: managed-write",
      "src/Fixture/PolDocumentAndRegistry.cs:8: managed-write",
      "src/Fixture/PolDocumentAndRegistry.cs:10: managed-write",
      "src/Fixture/PolDocumentAndRegistry.cs:13: managed-write",
      "src/Fixture/PolDocumentAndRegistry.cs:14: managed-write",
      "src/Fixture/PolDocumentAndRegistry.cs:15: managed-write",
      "src/Fixture/ProcessLaunch.cs:4: reg-process-launch: reg.exe",
      "src/Fixture/ProcessLaunch.cs:5: reg-write-command",
      "src/Fixture/CommandLine.cs:3: reg-write-command",
      "tools/Fixture/Unnamed.cs:4: unnamed-registry-call",
      "tools/Fixture/PolDocumentAlias.cs:5: unnamed-registry-call",
      "scripts/Fixture/Registry.ps1:2: reg-write-command",
      "scripts/Fixture/Registry.ps1:3: ps-registry-write",
      "scripts/Fixture/Registry.ps1:5: unnamed-registry-call",
      "scripts/Fixture/Launch.js:2: reg-process-launch: reg",
      "scripts/Fixture/Names.js:2: native-write-name: RegSetValueExW",
      "scripts/Fixture/CommandString.js:2: reg-write-command",
      "scripts/Fixture/AmpersandWriter.ps1:1: reg-write-command",
      "scripts/Fixture/AmpersandWriter.ps1:2: reg-write-command",
      "scripts/Fixture/Module.psm1:2: ps-registry-write",
      "scripts/Fixture/Batch.cmd:2: reg-write-command",
      "scripts/Fixture/Legacy.bat:2: reg-write-command",
      "src/Fixture/UsingStaticWrite.cs:4: managed-write",
      "src/Fixture/QualifiedWrite.cs:3: managed-write",
      "src/Fixture/AliasWrite.cs:4: managed-write",
    ];

    for (const fragment of expectedFragments) {
      if (!output.includes(fragment)) {
        throw new Error(`Self-test did not report the fixture violation "${fragment}".\n${output}`);
      }
    }

    const forbiddenFragments = [
      "src/Fixture/Clean.cs",
      "src/Bwc.Registry/RegistryWriter.Fixture.cs",
      "src/Fixture/PolDocumentAndRegistry.cs:7",
      "src/Fixture/PolDocumentAndRegistry.cs:12",
      "scripts/Fixture/Clean.ps1",
      "scripts/Fixture/Clean.js",
      "scripts/Fixture/Registry.ps1:4",
      "scripts/Fixture/AmpersandWriter.ps1:3:",
      "scripts/Fixture/Clean.bat",
      "scripts/Fixture/Batch.cmd:3:",
      "src/Fixture/UsingStaticClean.cs",
    ];

    for (const fragment of forbiddenFragments) {
      if (output.includes(fragment)) {
        throw new Error(`Self-test reported a file that must pass: ${fragment}.\n${output}`);
      }
    }

    console.log(
      `check-registry-writer self-test: ${expectedFragments.length} fixture violations detected across C#, script, and tool files; comments, prose, strings, and the writer file passed.`,
    );
    return 0;
  } finally {
    rmSync(temporaryRoot, { recursive: true, force: true });
  }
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
    return runSelfTest();
  }

  const violations = scan(options.root);
  printViolations(violations);

  if (violations.length > 0) {
    console.error(`check-registry-writer: ${violations.length} violation(s) outside the registry writer and its allowlists.`);
    return 1;
  }

  console.log("check-registry-writer: no native write APIs, managed writes, or reg write commands outside the registry writer and its allowlists.");
  return 0;
}

process.exitCode = main();
