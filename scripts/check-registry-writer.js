#!/usr/bin/env node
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
const writerDirectory = "src/Bwc.Registry";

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
// A write call on a receiver the checker cannot type. Files that name no registry type are still checked for it,
// because the call can write a key. Files that name one use managedWriteCall instead.
const unnamedRegistryCall = /\.(?:SetValue|CreateSubKey|DeleteSubKeyTree|DeleteValue)\s*\(/;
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
const nativeWriteAllowlist = new Allowlist("nativeWriteAllowlist", [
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
    "Writes only HKCU/Software/BWC-Oracle and the Applets/Regedit key, through the guarded native call. Its self-test uses one key of its own below Software/BWC-E2E/<run-id>.",
  ],
  [
    "tests/Bwc.E2E/Hives/HiveMountNative.cs",
    "Calls RegUnLoadKey once, from the finally block of the elevated hive test, on the mount plus run id under HKEY_USERS. The managed handles of the test are closed first.",
  ],
  [
    "tools/Bwc.Oracle.Capture/RegistryNative.cs",
    "Reads raw values with RegQueryValueEx and restores them only under BWC-Oracle and the Applets/Regedit key. Its self-test uses one key of its own below Software/BWC-E2E/<run-id>.",
  ],
]);

// Test and harness files that write managed registry values. Each write is confined to a run root
// under HKCU\Software\BWC-E2E by the file's own helper, and the file is listed so a new managed
// write must be reviewed.
const managedWriteAllowlist = new Allowlist("managedWriteAllowlist", [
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
    "Creates and deletes only HKCU/Software/BWC-E2E/oracle-gpedit-selftest to exercise the session restore without elevation.",
  ],
  ["tests/Bwc.Registry.Tests/RegFileExporterTests.cs", "Seeds and removes sandbox run keys for export tests."],
  ["tests/Bwc.Registry.Tests/RegFileImporterTests.cs", "Seeds and removes sandbox run keys for import tests."],
  ["tests/Bwc.Registry.Tests/RegistryFinderTests.cs", "Seeds and removes sandbox run keys for find tests."],
  ["tests/Bwc.Registry.Tests/RegistryReaderTests.cs", "Seeds sandbox run keys with typed values for reader tests."],
  ["tests/Bwc.Registry.Tests/RegistrySecurityTests.cs", "Seeds and removes sandbox run keys for security tests."],
  ["tests/Bwc.Registry.Tests/RegistryStoreTests.cs", "Seeds and removes sandbox run keys for store tests."],
  ["tests/Bwc.Registry.Tests/RegistryWriterSandboxTests.cs", "Seeds and removes sandbox run keys for writer tests."],
  ["tests/Bwc.E2E/CommandLine/CommandLineTests.cs", "Seeds E2E run keys through the harness for command-line tests."],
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
  ["tests/Bwc.E2E/ImportExport/ImportExportTests.cs", "Seeds E2E run keys through the harness for import and export tests."],
  ["tests/Bwc.E2E/Permissions/PermissionsTests.cs", "Seeds E2E run keys through the harness for permissions tests."],
  [
    "tests/Bwc.E2E/Installer/InstallerRun.cs",
    "Writes the fixed RollbackMarker only to the existing HKCU uninstall key under Software/BWC-E2E/<run-id> in per-user tests, and cleanup removes only its own run key. " +
      "Machine-mode tests are rejected by the marker helper and clean only their HKLM (64-bit view) run key and empty BWC-E2E parent.",
  ],
  [
    "tools/Bwc.Oracle.Capture/RegistryGuard.cs",
    "Writes only HKCU/Software/BWC-Oracle and the Applets/Regedit key, which OracleSession snapshots and restores. Its self-test uses one key of its own below Software/BWC-E2E/<run-id>.",
  ],
  ["tests/Bwc.E2E/Print/PrintTests.cs", "Seeds E2E run keys through the harness for print tests."],
  ["tests/Bwc.E2E/Print/PrintTestSupport.cs", "Seeds E2E run keys through the harness for the print guard and PDF tests."],
]);

// Seeds made through the E2E harness's SandboxRegistry, which accepts only paths under the run root.
const sandboxedSeedReason = "Seeds through SandboxRegistry, which confines every write to Software/BWC-E2E/<run-id>.";
const storeUnderTestReason = "Calls RegistryStore, the product store under test, on the run's own Software/BWC-E2E/<run-id> key.";

// C# files that name no registry type but call SetValue, CreateSubKey or a delete. Each entry says what the receiver is.
const unnamedCallAllowlist = new Allowlist("unnamedCallAllowlist", [
  [
    "src/Bwc.UI/Menu/MenuItemActions.cs",
    "Calls DependencyObject.SetValue to store a menu action on the item. No registry API is reached.",
  ],
  [
    "tools/Bwc.Oracle.Capture/Taskschd/CaptureCommand.cs",
    "Calls ValuePattern.SetValue of UI Automation to fill a text box of the classic console. No registry API is reached.",
  ],
  [
    "tests/Bwc.Gpo.Tests/PolWriterTests.cs",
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
    "tests/Bwc.Registry.Tests/RegistryNameComparerTests.cs",
    "Deletes its own values under HKCU\\Software\\BWC-E2E through RegistryWriter with the sandbox policy.",
  ],
  [
    "src/Bwc.Regedit/Registry/FavoritesStore.cs",
    "Deletes a favorite through RegistryStore, the product store. RegistryWriter checks every path.",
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
  ["tests/Bwc.Registry.Tests/RegistryExportHiveTests.cs", storeUnderTestReason],
  ["tests/Bwc.Registry.Tests/RegistryHiveTests.cs", storeUnderTestReason],
  ["tests/Bwc.Registry.Tests/RemoteRegistryWriteTests.cs", storeUnderTestReason],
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
const launchAllowlist = new Allowlist("launchAllowlist", [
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
const commandLiteralAllowlist = new Allowlist("commandLiteralAllowlist", [
  [
    "tools/Bwc.Oracle.Capture/Program.cs",
    "Prints a help line that names a reg import case. It runs no command.",
  ],
]);

// Script files that write the registry or call a registry-writing command. Each entry records why.
const scriptWriteAllowlist = new Allowlist("scriptWriteAllowlist", [
  [
    "scripts/check-registry-writer.js",
    "Defines the patterns this checker looks for. Its own literals are the patterns, not registry writes.",
  ],
  [
    "scripts/oracle.js",
    "Names the regedit oracle as a --tool value and starts only the oracle tools it builds. It runs no reg command.",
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
when a SetValue, CreateSubKey, DeleteSubKeyTree or DeleteValue call sits in a file that names no registry type, when a script runs a reg
write command or a PowerShell registry cmdlet on an HKCU/HKLM path, or when a file launches reg.exe or
regedit.exe to write. Comments are stripped before matching. String literals are matched only when their
whole content is an API name or a reg command line, except in scripts, where the code text is matched.

${GUARD_OPTIONS_HELP}`;

function isWriterFile(file) {
  return path.posix.dirname(file) === writerDirectory && /^RegistryWriter.*\.cs$/.test(path.posix.basename(file));
}

function scanNativeMethods(source, report) {
  source.split(/\r?\n/).forEach((rawLine, index) => {
    const line = rawLine.trim();
    if (nativeWriteExactName.test(line)) {
      report(index + 1, "native-write-name", line);
    }
  });
}

// Reports each native write name once per line.
function scanNativeNames(text, report) {
  text.split("\n").forEach((line, index) => {
    for (const name of new Set([...line.matchAll(nativeWriteIdentifier)].map((match) => match[1]))) {
      report(index + 1, "native-write-name", name);
    }
  });
}

function scanSource(file, source, report) {
  const { code, literals } = tokenizeCSharp(source);
  const blockScopes = createBlockScopes(code);
  const polDocumentDeclarations = getTypedPolDocumentDeclarations(code, blockScopes);
  // An allowlist entry counts as used only when it is asked for a hit.
  const reportUnless = (list) => (line, rule, detail) => {
    if (!list.exempts(file)) {
      report(line, rule, detail);
    }
  };

  if (!isWriterFile(file)) {
    const reportNative = reportUnless(nativeWriteAllowlist);
    scanNativeNames(code, reportNative);
    for (const literal of literals) {
      if (nativeWriteExactName.test(literal.text.trim())) {
        reportNative(lineOf(source, literal.offset), "native-write-name", literal.text.trim());
      }
    }

    const namesRegistryType = managedTypeReference.test(code);
    const callPattern = namesRegistryType ? managedWriteCallGlobal : unnamedRegistryCallGlobal;
    const importsRegistryStatics = namesRegistryType && usingStaticRegistry.test(code);
    let lineOffset = 0;
    code.split("\n").forEach((line, index) => {
      const hasWriteCall = [...line.matchAll(callPattern)].some(
        (match) => !isPolDocumentValueCall(code, line, lineOffset, match, polDocumentDeclarations, blockScopes),
      );
      if (!namesRegistryType) {
        if (hasWriteCall) {
          reportUnless(unnamedCallAllowlist)(index + 1, "unnamed-registry-call", line.trim());
        }
      } else if (
        hasWriteCall ||
        (importsRegistryStatics && bareManagedWriteCall.test(line)) ||
        managedWritableOpen.test(line) ||
        managedReadWriteRights.test(line)
      ) {
        reportUnless(managedWriteAllowlist)(index + 1, "managed-write", line.trim());
      }
      lineOffset += line.length + 1;
    });
  }

  if (processLaunchReference.test(code)) {
    for (const literal of literals) {
      const text = literal.text.trim();
      if (regExecutableLiteral.test(text)) {
        reportUnless(launchAllowlist)(lineOf(source, literal.offset), "reg-process-launch", text);
      }
    }
  }

  for (const literal of literals) {
    if (regWriteCommandLiteral.test(literal.text)) {
      reportUnless(commandLiteralAllowlist)(lineOf(source, literal.offset), "reg-write-command", literal.text.trim());
    }
  }
}

function scanScript(file, source, kind, reportHit) {
  const report = (line, rule, detail) => {
    if (!scriptWriteAllowlist.exempts(file)) {
      reportHit(line, rule, detail);
    }
  };
  const { code, withStrings, literals } = tokenizeScript(source, kind);
  const textLines = withStrings.split("\n");

  // Native API names count wherever they are written, including a P/Invoke name in a string.
  scanNativeNames(withStrings, report);

  code.split("\n").forEach((line, index) => {
    if (regWriteCommandCode.test(line) || powerShellRegWriteLaunch.test(textLines[index] ?? "")) {
      report(index + 1, "reg-write-command", line.trim());
    }
    if (unnamedRegistryCall.test(line)) {
      report(index + 1, "unnamed-registry-call", line.trim());
    }
    if (powerShellRegistryWrite.test(line) && registryPathText.test(textLines[index] ?? "")) {
      report(index + 1, "ps-registry-write", line.trim());
    }
  });

  // A command string handed to a shell (execSync("reg add ...")) is code too, though the code text blanks it. Prose
  // that names a reg command is not flagged, so the literals count only in a file that starts a process.
  if (!scriptProcessLaunch.test(code)) {
    return;
  }
  for (const literal of literals) {
    const text = literal.text.trim();
    if (regExecutableLiteral.test(text)) {
      report(lineOf(source, literal.offset), "reg-process-launch", text);
    }
    if (regWriteCommandLiteral.test(literal.text)) {
      report(lineOf(source, literal.offset), "reg-write-command", text);
    }
  }
}

function scanFile(root, file, report) {
  const source = readFileSync(path.join(root, file), "utf8");
  if (isNativeMethods(file)) {
    if (file !== `${writerDirectory}/NativeMethods.txt`) {
      scanNativeMethods(source, report);
    }
    return;
  }
  const kind = scriptKind(file);
  if (kind === undefined) {
    scanSource(file, source, report);
  } else {
    scanScript(file, source, kind, report);
  }
}

const guard = {
  name: "check-registry-writer",
  usage,
  repoRoot: path.resolve(path.dirname(scriptPath), ".."),
  writers: [`${writerDirectory}/RegistryWriter.cs`, `${writerDirectory}/NativeMethods.txt`],
  allowlists: [
    nativeWriteAllowlist,
    managedWriteAllowlist,
    unnamedCallAllowlist,
    launchAllowlist,
    commandLiteralAllowlist,
    scriptWriteAllowlist,
  ],
  scanFile,
  selfTest: runSelfTest,
  passed: "no native write APIs, managed writes, or reg write commands outside the registry writer and its allowlists",
};

function runSelfTest() {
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
    // SG-6 to SG-10 in docs/failure-modes/quality-gate.md: forms that hide the code after them.
    "src/Fixture/DirectiveText.cs": [
      "internal static class DirectiveText",
      "{",
      "    #region The user's keys",
      "    internal static void Write() => RegSetValueExW();",
      "    #endregion",
      "    internal const char Quote = 'q';",
      "}",
    ],
    "src/Fixture/DisabledText.cs": [
      "internal static class DisabledText",
      "{",
      "#if NEVER",
      "    it's prose, not code",
      "#endif",
      "    internal static void Write() => RegSetValueExW();",
      "    internal const char Quote = 'q';",
      "}",
    ],
    "src/Fixture/InterpolatedRaw.cs": [
      "internal static class InterpolatedRaw",
      "{",
      '    internal static string Text(string name) => $"""5" {name} RegDeleteTree""";',
      "    internal static void Write() => RegSetValueExW();",
      '    internal static string Json(string name) => $$"""{"name": "{{Name(name, "x")}}, RegDeleteTree"}""";',
      "    internal static void WriteAgain() => RegCreateKeyExW();",
      "}",
    ],
    "src/Fixture/InterpolationHole.cs": [
      "using Microsoft.Win32;",
      "internal static class InterpolationHole",
      "{",
      '    internal static string Write(RegistryKey key) => $"{key.CreateSubKey("a")} and {{key.SetValue(1)}}";',
      '    internal static string Text(int count) => $"{count:key.SetValue(1)}";',
      "}",
    ],
    "tools/Fixture/UntypedDelete.cs": [
      "internal static class UntypedDelete",
      "{",
      '    internal static void Tree() { var key = Open(); key.DeleteSubKeyTree("a"); }',
      '    internal static void Value() { var key = Open(); key.DeleteValue("a"); }',
      "}",
    ],
    "scripts/Fixture/UntypedDelete.ps1": [
      "$key.DeleteSubKeyTree('a')",
      "$key.DeleteValue('a')",
    ],
    "scripts/Fixture/HereString.ps1": [
      "$text = @'",
      "The user's text with reg add HKCU",
      "'@",
      "$key.SetValue('a', 1)",
    ],
    "src/Fixture/AliasWrite.cs": [
      "using Win = Microsoft.Win32;",
      "internal static class AliasWrite",
      "{",
      '    internal static void Remove(dynamic key, Win::RegistryView view) => key.DeleteValue("A");',
      "}",
    ],
  };

  const { status, output } = scanFixtures(scriptPath, fixtures);
  if (status !== 1) {
    throw new Error(`Self-test expected exit code 1 but got ${status}.\n${output}`);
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
    "src/Fixture/DirectiveText.cs:4: native-write-name: RegSetValueExW",
    "src/Fixture/DisabledText.cs:6: native-write-name: RegSetValueExW",
    "src/Fixture/InterpolatedRaw.cs:4: native-write-name: RegSetValueExW",
    "src/Fixture/InterpolatedRaw.cs:6: native-write-name: RegCreateKeyExW",
    "src/Fixture/InterpolationHole.cs:4: managed-write",
    "tools/Fixture/UntypedDelete.cs:3: unnamed-registry-call",
    "tools/Fixture/UntypedDelete.cs:4: unnamed-registry-call",
    "scripts/Fixture/UntypedDelete.ps1:1: unnamed-registry-call",
    "scripts/Fixture/UntypedDelete.ps1:2: unnamed-registry-call",
    "scripts/Fixture/HereString.ps1:4: unnamed-registry-call",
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
    "src/Fixture/InterpolatedRaw.cs:3:",
    "src/Fixture/InterpolatedRaw.cs:5:",
    "src/Fixture/InterpolationHole.cs:5:",
    "scripts/Fixture/HereString.ps1:2:",
  ];

  for (const fragment of forbiddenFragments) {
    if (output.includes(fragment)) {
      throw new Error(`Self-test reported a file that must pass: ${fragment}.\n${output}`);
    }
  }

  testGuardFrame(scriptPath, guard);

  console.log(
    `check-registry-writer self-test: ${expectedFragments.length} fixture violations detected across C#, script, and tool files; comments, prose, strings, and the writer file passed.`,
  );
}

process.exitCode = runGuard(guard);
