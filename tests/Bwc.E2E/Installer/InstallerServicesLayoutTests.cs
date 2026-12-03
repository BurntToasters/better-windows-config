using System.Diagnostics;
using Bwc.E2E.Harness;
using Bwc.E2E.Hub;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Installer;

/// <summary>
/// Updates an actual two-tool 0.2.x fixture to 0.3.0. The old setup omits the Services exe and shortcut, and the test
/// proves rollback removes a shortcut that did not exist before the attempt, then verifies the four-tool result.
/// </summary>
public sealed partial class InstallerUpdateTests
{
    private const string TwoToolCaseId = "old02";
    private const string ServicesShortcutName = "Services (BWC).lnk";

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_Update_From02xLayoutAddsServicesAndPreservesSettings()
    {
        InstallerInputs? inputs = InstallerInputs.TryRead();
        if (inputs is null)
        {
            Assert.Inconclusive("The installer E2E is started by scripts/test-installer-e2e.js.");
            return;
        }

        if (inputs.OldTwoToolInstaller is null || inputs.OldTwoToolVersion is null)
        {
            Assert.Inconclusive("The driver passed no two-tool 0.2.x setup; scripts/test-installer-e2e.js builds it.");
            return;
        }

        RunTwoToolLayoutUpdateCase(inputs, inputs.OldTwoToolInstaller, inputs.OldTwoToolVersion);
    }

    private static void RunTwoToolLayoutUpdateCase(InstallerInputs inputs, string oldSetup, string oldVersion)
    {
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        RequireFile(oldSetup);
        RequireFile(inputs.InstallerA);

        int start = InstallerChecks.Count;
        var stopwatch = Stopwatch.StartNew();
        string installerStaging = InstallEvidence.StagingRoot(config, "installer-" + TwoToolCaseId);
        HashSet<string> stagingBefore = InstallEvidence.StagingFolders(installerStaging);
        try
        {
            using InstallerRun run = InstallerRun.Create(config, TwoToolCaseId);
            if (InstallSilently(run, oldSetup, oldVersion, TwoToolCaseId + ".a", InstallerRun.TwoToolLayoutShortcuts))
            {
                CheckTwoToolLayoutBeforeUpdate(config, run, oldVersion);

                string settingsPath = Path.Combine(config.DataRootFor("installer-" + TwoToolCaseId), "hub", "settings.json");
                Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
                const string settings = "{\n  \"CheckForUpdatesOnStartup\": false,\n  \"SettingsVersion\": 2,\n  \"WindowMaximized\": true\n}\n";
                File.WriteAllText(settingsPath, settings);
                string settingsHash = Hash(settingsPath);

                Dictionary<string, byte[]> oldShortcuts = InstallerRun.TwoToolLayoutShortcuts.ToDictionary(
                    shortcut => shortcut.Name,
                    shortcut => File.ReadAllBytes(Path.Combine(run.ShortcutDir, shortcut.Name)),
                    StringComparer.OrdinalIgnoreCase);

                var failAfterRegistration = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["BWC_E2E_INSTALLER_FAIL_AFTER_DISPLAY_VERSION"] = "1",
                };
                int failedExit = run.RunSetup(inputs.InstallerA, SetupTimeout, environment: failAfterRegistration);
                bool oldVersionRestored = run.ReadUninstallValue("DisplayVersion") == oldVersion
                    && InstallerRun.VersionOf(run.HubExe) == oldVersion
                    && !File.Exists(run.ServicesExe)
                    && !Directory.Exists(run.InstallDir + ".new")
                    && !Directory.Exists(run.InstallDir + ".old");
                InstallerChecks.Record(
                    TwoToolCaseId + ".rollback.payloadRestored",
                    failedExit != 0 && oldVersionRestored,
                    $"The injected setup exited {failedExit}; DisplayVersion and Hub stayed at {oldVersion}, Services stayed absent, and no staging or backup folder remained.");

                bool oldShortcutBytesRestored = oldShortcuts.All(pair =>
                    File.Exists(Path.Combine(run.ShortcutDir, pair.Key))
                    && File.ReadAllBytes(Path.Combine(run.ShortcutDir, pair.Key)).SequenceEqual(pair.Value));
                bool newShortcutAbsent = !File.Exists(Path.Combine(run.ShortcutDir, ServicesShortcutName));
                InstallerChecks.Record(
                    TwoToolCaseId + ".rollback.shortcutsRestored",
                    oldShortcutBytesRestored && newShortcutAbsent && run.ShortcutCount() == InstallerRun.TwoToolLayoutShortcuts.Count,
                    $"The previous {oldShortcuts.Count} shortcut file(s) were restored byte for byte; {ServicesShortcutName} is {(newShortcutAbsent ? "absent" : "present")}.");

                int updateExit = run.RunSetup(inputs.InstallerA, SetupTimeout);
                InstallerChecks.Record(
                    TwoToolCaseId + ".after.setup",
                    updateExit == 0 && run.ReadUninstallValue("DisplayVersion") == inputs.VersionA,
                    $"The retry exited {updateExit}; the installed DisplayVersion is '{run.ReadUninstallValue("DisplayVersion")}', expected {inputs.VersionA}.");

                CheckFourToolLayoutAfterUpdate(config, run, inputs, settingsPath, settingsHash);
                CheckTwoToolUninstall(run);
            }
        }
        catch (Exception ex)
        {
            InstallerChecks.Record(TwoToolCaseId + ".exception", false, ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            InstallEvidence.RemoveStagingSince(installerStaging, stagingBefore);
            InstallerChecks.Duration(TwoToolCaseId, stopwatch.ElapsedMilliseconds);
        }

        AssertNoFailures(start);
    }

    private static void CheckTwoToolLayoutBeforeUpdate(E2EConfig config, InstallerRun run, string oldVersion)
    {
        bool serviceExeAbsent = !File.Exists(run.ServicesExe);
        InstallerChecks.Record(
            TwoToolCaseId + ".before.serviceAbsent",
            serviceExeAbsent,
            serviceExeAbsent ? InstallerRun.ServicesExeName + " is absent from the 0.2.x install." : InstallerRun.ServicesExeName + " unexpectedly exists in the 0.2.x install.");

        bool serviceShortcutAbsent = !File.Exists(Path.Combine(run.ShortcutDir, ServicesShortcutName));
        InstallerChecks.Record(
            TwoToolCaseId + ".before.shortcutAbsent",
            serviceShortcutAbsent,
            serviceShortcutAbsent ? ServicesShortcutName + " is absent from the 0.2.x shortcuts." : ServicesShortcutName + " unexpectedly exists in the 0.2.x shortcuts.");

        bool exactShortcuts = run.ShortcutCount() == InstallerRun.TwoToolLayoutShortcuts.Count;
        InstallerChecks.Record(
            TwoToolCaseId + ".before.shortcuts",
            exactShortcuts,
            $"The 0.2.x layout has {run.ShortcutCount()} shortcuts; expected exactly {InstallerRun.TwoToolLayoutShortcuts.Count} (Hub and two tools).");

        string[] listed = ReadManifest(run);
        bool manifestOk = !listed.Contains(InstallerRun.ServicesExeName, StringComparer.OrdinalIgnoreCase)
            && new[] { InstallerRun.HubExeName, InstallerRun.RegeditExeName, InstallerRun.GpeditExeName, InstallerRun.UpdaterExeName }
                .All(name => listed.Contains(name, StringComparer.OrdinalIgnoreCase));
        InstallerChecks.Record(
            TwoToolCaseId + ".before.manifest",
            manifestOk,
            $"{ManifestFileName} lists the Hub, both existing tools and updater, and does not list {InstallerRun.ServicesExeName}.");

        string? hubVersion = InstallerRun.VersionOf(run.HubExe);
        InstallerChecks.Record(
            TwoToolCaseId + ".before.hubVersion",
            hubVersion == oldVersion,
            $"The Hub reports {hubVersion}, expected the 0.2.x fixture version {oldVersion}.");

        using var hub = new AppSession(config, run.HubExe, environment: config.DataRootEnvironment("installer-" + TwoToolCaseId));
        using var automation = new UIA3Automation();
        AutomationElement? row = HubUi.FindInProcess(automation, hub.ProcessId, "ToolRow_services", DialogTimeout);
        string[] texts = row is null
            ? []
            : row.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Text)).Select(text => text.Name ?? string.Empty).ToArray();
        bool serviceNotInstalled = row is not null && texts.Contains(NotInstalledText, StringComparer.Ordinal);
        InstallerChecks.Record(
            TwoToolCaseId + ".before.hubStatus",
            serviceNotInstalled,
            row is null ? "The Hub has no Services row for the absent 0.2.x executable." : $"The Services row cells were [{string.Join(" | ", texts)}]; expected Not installed.");
        hub.Close();
    }

    private static void CheckFourToolLayoutAfterUpdate(
        E2EConfig config,
        InstallerRun run,
        InstallerInputs inputs,
        string settingsPath,
        string settingsHash)
    {
        IReadOnlyList<InstallerRun.ProductShortcut> table = InstallerRun.ProductShortcuts;
        string[] found = Directory.Exists(run.ShortcutDir)
            ? Directory.GetFiles(run.ShortcutDir, "*.lnk", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(run.ShortcutDir, path)).ToArray()
            : [];
        bool exactSet = found.Length == table.Count
            && table.All(shortcut => found.Contains(shortcut.Name, StringComparer.OrdinalIgnoreCase));
        InstallerChecks.Record(
            TwoToolCaseId + ".after.shortcuts",
            exactSet,
            $"The updated install has {found.Length} shortcut(s) [{string.Join(", ", found)}]; expected exactly [{string.Join(", ", table.Select(shortcut => shortcut.Name))}].");
        InstallerChecks.Record(TwoToolCaseId + ".after.targets", ShortcutTargetsAre(run, table, out string targetNotes), targetNotes);
        InstallerChecks.Record(TwoToolCaseId + ".after.icons", ShortcutIconsAre(run, out string iconNotes, table), iconNotes);
        InstallerChecks.Record(TwoToolCaseId + ".after.aumid", ShortcutAumidsAre(run, out string aumidNotes, table), aumidNotes);

        string? servicesVersion = InstallerRun.VersionOf(run.ServicesExe);
        InstallerChecks.Record(
            TwoToolCaseId + ".after.services.version",
            servicesVersion == inputs.VersionA,
            servicesVersion is null
                ? InstallerRun.ServicesExeName + " is missing after the 0.3.0 upgrade."
                : $"{InstallerRun.ServicesExeName} reports {servicesVersion}, expected the 0.3.0 version {inputs.VersionA}.");

        string[] listed = ReadManifest(run);
        bool manifestOk = new[] { InstallerRun.HubExeName, InstallerRun.RegeditExeName, InstallerRun.GpeditExeName, InstallerRun.ServicesExeName, InstallerRun.UpdaterExeName }
            .All(name => listed.Contains(name, StringComparer.OrdinalIgnoreCase));
        InstallerChecks.Record(TwoToolCaseId + ".after.manifest", manifestOk, $"{ManifestFileName} lists {listed.Length} entries and includes all five app executables.");

        bool settingsKept = File.Exists(settingsPath) && Hash(settingsPath) == settingsHash;
        InstallerChecks.Record(
            TwoToolCaseId + ".after.userData",
            settingsKept,
            settingsKept ? "The seeded Hub settings file is unchanged byte for byte." : "The Hub settings file was changed or removed by the update.");

        using (var hub = new AppSession(config, run.HubExe, environment: config.DataRootEnvironment("installer-" + TwoToolCaseId)))
        using (var automation = new UIA3Automation())
        {
            AutomationElement? row = HubUi.FindInProcess(automation, hub.ProcessId, "ToolRow_services", DialogTimeout);
            string[] texts = row is null
                ? []
                : row.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Text)).Select(text => text.Name ?? string.Empty).ToArray();
            bool statusInstalled = row is not null && texts.Contains(InstalledText, StringComparer.Ordinal);
            InstallerChecks.Record(
                TwoToolCaseId + ".after.hub.serviceStatus",
                statusInstalled,
                row is null ? "The Services row was not found in the updated Hub." : $"The Services row cells were [{string.Join(" | ", texts)}]; expected Installed.");
            hub.Close();
        }

        CheckInstalledServicesStarts(config, run);
    }

    private static void CheckInstalledServicesStarts(E2EConfig config, InstallerRun run)
    {
        var environment = new Dictionary<string, string>(config.DataRootEnvironment("installer-" + TwoToolCaseId), StringComparer.Ordinal)
        {
            ["__COMPAT_LAYER"] = "RunAsInvoker",
        };
        Process? services = null;
        try
        {
            services = run.StartTracked(run.ServicesExe, environment);
            using var automation = new UIA3Automation();
            AutomationElement? window = HubUi.FindWindowInProcess(automation, services.Id, "Services", DialogTimeout);
            InstallerChecks.Record(
                TwoToolCaseId + ".after.services.starts",
                !services.HasExited && window is not null,
                services.HasExited
                    ? $"{InstallerRun.ServicesExeName} exited with code {services.ExitCode}."
                    : window is null ? $"{InstallerRun.ServicesExeName} showed no Services window." : $"{InstallerRun.ServicesExeName} (pid {services.Id}) showed its Services window.");
        }
        finally
        {
            if (services is not null && !services.HasExited)
            {
                services.CloseMainWindow();
                if (!services.WaitForExit(TimeSpan.FromSeconds(5)))
                {
                    services.Kill(entireProcessTree: true);
                    _ = services.WaitForExit(TimeSpan.FromSeconds(5));
                }
            }
        }
    }

    private static void CheckTwoToolUninstall(InstallerRun run)
    {
        bool removed = run.Uninstall(UninstallTimeout);
        bool noShortcuts = run.ShortcutCount() == 0;
        InstallerChecks.Record(
            TwoToolCaseId + ".uninstall.shortcuts",
            removed && noShortcuts,
            removed && noShortcuts ? "The Services and existing tool shortcuts were removed with the updated install." : $"Uninstall completed={removed}; {run.ShortcutCount()} shortcut(s) remain.");
    }
}
