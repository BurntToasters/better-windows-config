/**
 * The exe heads of the suite, listed once. The build, flavor, icon, launch and installer scripts read this list
 * instead of keeping their own copies. The C# catalog (src/Bwc.Core/ToolCatalog.cs) and the other hand-kept copies are
 * checked against it by scripts/artifact-signing-selftest.js ("tools: the tool lists agree").
 *
 * Rows are in build order: the Hub, then the tools. A script whose output depends on another order keeps that order
 * in its own code. BWC_UPDATE is the NativeAOT helper. It is an exe head too, but the scripts treat it apart, so it is
 * exported on its own and is not in TOOLS.
 *
 * `flavorIsolated` means this product project uses `obj/<flavor>` and `bin/<flavor>` roots in Directory.Build.props.
 * Paths are relative to the repository root and use forward slashes.
 */

function freezeRow(row) {
  return Object.freeze({
    ...row,
    icon: row.icon === null ? null : Object.freeze({ ...row.icon }),
    executionLevel: Object.freeze({ ...row.executionLevel }),
  });
}

const TOOL_ROWS = [
  {
    id: "hub",
    project: "Bwc.Hub",
    projectFile: "src/Bwc.Hub/Bwc.Hub.csproj",
    projectDir: "src/Bwc.Hub",
    exe: "BetterWindowsConfig.exe",
    assembly: "BetterWindowsConfig.dll",
    sourceManifest: "src/Bwc.Hub/app.manifest",
    // The Hub shows the suite icon (resources/bwc.png), so it has no icon row of its own.
    icon: null,
    // The requested level the isolation check expects after a publish, per flavor. The ship folder must match the
    // source manifest; the E2E folder must be asInvoker.
    executionLevel: { ship: "asInvoker", e2e: "asInvoker" },
    flavorIsolated: true,
  },
  {
    id: "regedit",
    project: "Bwc.Regedit.App",
    projectFile: "src/Bwc.Regedit.App/Bwc.Regedit.App.csproj",
    projectDir: "src/Bwc.Regedit.App",
    exe: "BwcRegedit.exe",
    assembly: "BwcRegedit.dll",
    sourceManifest: "src/Bwc.Regedit.App/app.manifest",
    icon: { png: "resources/bwc-regedit.png", ico: "resources/bwc-regedit.ico" },
    executionLevel: { ship: "highestAvailable", e2e: "asInvoker" },
    flavorIsolated: true,
  },
  {
    id: "gpedit",
    project: "Bwc.Gpedit.App",
    projectFile: "src/Bwc.Gpedit.App/Bwc.Gpedit.App.csproj",
    projectDir: "src/Bwc.Gpedit.App",
    exe: "BwcGpedit.exe",
    assembly: "BwcGpedit.dll",
    sourceManifest: "src/Bwc.Gpedit.App/app.manifest",
    icon: { png: "resources/bwc-gpo.png", ico: "resources/bwc-gpo.ico" },
    executionLevel: { ship: "highestAvailable", e2e: "asInvoker" },
    flavorIsolated: true,
  },
  {
    id: "services",
    project: "Bwc.Services.App",
    projectFile: "src/Bwc.Services.App/Bwc.Services.App.csproj",
    projectDir: "src/Bwc.Services.App",
    exe: "BwcServices.exe",
    assembly: "BwcServices.dll",
    sourceManifest: "src/Bwc.Services.App/app.manifest",
    icon: { png: "resources/bwc-services.png", ico: "resources/bwc-services.ico" },
    executionLevel: { ship: "highestAvailable", e2e: "asInvoker" },
    flavorIsolated: true,
  },
  {
    id: "secpol",
    project: "Bwc.Secpol.App",
    projectFile: "src/Bwc.Secpol.App/Bwc.Secpol.App.csproj",
    projectDir: "src/Bwc.Secpol.App",
    exe: "BwcSecpol.exe",
    assembly: "BwcSecpol.dll",
    sourceManifest: "src/Bwc.Secpol.App/app.manifest",
    icon: { png: "resources/bwc-secpol.png", ico: "resources/bwc-secpol.ico" },
    executionLevel: { ship: "highestAvailable", e2e: "asInvoker" },
    flavorIsolated: true,
  },
  {
    id: "taskschd",
    project: "Bwc.Taskschd.App",
    projectFile: "src/Bwc.Taskschd.App/Bwc.Taskschd.App.csproj",
    projectDir: "src/Bwc.Taskschd.App",
    exe: "BwcTaskschd.exe",
    assembly: "BwcTaskschd.dll",
    sourceManifest: "src/Bwc.Taskschd.App/app.manifest",
    icon: { png: "resources/bwc-taskschd.png", ico: "resources/bwc-taskschd.ico" },
    executionLevel: { ship: "highestAvailable", e2e: "asInvoker" },
    flavorIsolated: true,
  },
];

const UPDATE_ROW = {
  id: "update",
  project: "Bwc.Update",
  projectFile: "src/Bwc.Update/Bwc.Update.csproj",
  projectDir: "src/Bwc.Update",
  exe: "BwcUpdate.exe",
  // NativeAOT: no managed assembly beside the exe.
  assembly: null,
  sourceManifest: "src/Bwc.Update/app.manifest",
  icon: null,
  executionLevel: { ship: "asInvoker", e2e: "asInvoker" },
  flavorIsolated: true,
  // Published into its own folder, then only the exe is copied to the shared folder (update-elevation.md HN25).
  staged: true,
};

function assertUnique(rows, key) {
  const seen = new Set();
  for (const row of rows) {
    if (seen.has(row[key])) {
      throw new Error(`scripts/lib/tools.js: ${key} ${row[key]} is listed more than once`);
    }
    seen.add(row[key]);
  }
}

assertUnique([...TOOL_ROWS, UPDATE_ROW], "id");
assertUnique([...TOOL_ROWS, UPDATE_ROW], "exe");
assertUnique([...TOOL_ROWS, UPDATE_ROW], "project");

/** The suite exe heads in build order: the Hub, then its tools. */
export const TOOLS = Object.freeze(TOOL_ROWS.map(freezeRow));

/** The NativeAOT updater helper, kept apart from TOOLS. */
export const BWC_UPDATE = freezeRow(UPDATE_ROW);

/** The row with this id from TOOLS. Throws when no row has it, so a script cannot silently skip a tool. */
export function toolById(id) {
  const tool = TOOLS.find((row) => row.id === id);
  if (tool === undefined) {
    throw new Error(`scripts/lib/tools.js: no tool has id ${id}`);
  }
  return tool;
}
