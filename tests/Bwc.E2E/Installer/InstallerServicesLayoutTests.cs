using System.Diagnostics;
using System.Text.Json;
using Bwc.E2E.Harness;
using Bwc.E2E.Hub;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Installer;

/// <summary>
/// Updates actual 0.2.x and 0.3.0 layouts directly to 0.4.0. Each failed attempt must restore the complete prior payload,
/// registration version, shortcut bytes, and seeded data before a successful retry.
/// </summary>
public sealed partial class InstallerUpdateTests
{
    private const string TwoToolCaseId = "old02";
    private const string ThreeToolCaseId = "old03";
    private const string ServicesShortcutName = "Services (BWC).lnk";
    private const string SecpolShortcutName = "Local Security Policy (BWC).lnk";
    private const string UpdateSettingsTitle = "Update Settings";

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_Update_From02xLayoutAddsServicesAndSecpolAndPreservesSettings()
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

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_Update_From030LegacyLayoutTo040AddsSecpolAndRollsBackCleanly()
    {
        InstallerInputs? inputs = InstallerInputs.TryRead();
        if (inputs is null)
        {
            Assert.Inconclusive("The installer E2E is started by scripts/test-installer-e2e.js.");
            return;
        }

        if (inputs.OldThreeToolInstaller is null || inputs.OldThreeToolVersion is null)
        {
            Assert.Inconclusive("The driver passed no three-tool 0.3.0 setup; scripts/test-installer-e2e.js builds it.");
            return;
        }

        RunThreeToolLayoutUpdateCase(inputs, inputs.OldThreeToolInstaller, inputs.OldThreeToolVersion);
    }

    private static void RunThreeToolLayoutUpdateCase(InstallerInputs inputs, string oldSetup, string oldVersion)
    {
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        RequireFile(oldSetup);
        RequireFile(inputs.InstallerA);

        int start = InstallerChecks.Count;
        var stopwatch = Stopwatch.StartNew();
        string installerStaging = InstallEvidence.StagingRoot(config, "installer-" + ThreeToolCaseId);
        HashSet<string> stagingBefore = InstallEvidence.StagingFolders(installerStaging);
        try
        {
            using InstallerRun run = InstallerRun.Create(config, ThreeToolCaseId);
            if (InstallSilently(run, oldSetup, oldVersion, ThreeToolCaseId + ".a", InstallerRun.ThreeToolLayoutShortcuts))
            {
                CheckThreeToolLayoutBeforeUpdate(config, run, oldVersion);

                string settingsPath = Path.Combine(config.DataRootFor("installer-" + ThreeToolCaseId), "hub", "settings.json");
                Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
                const string settings = "{\n  \"CheckForUpdatesOnStartup\": false,\n  \"SettingsVersion\": 2,\n  \"WindowBounds\": { \"X\": 80, \"Y\": 80, \"Width\": 1100, \"Height\": 760 },\n  \"WindowMaximized\": true\n}\n";
                File.WriteAllText(settingsPath, settings);
                string settingsHash = Hash(settingsPath);
                string[] oldManifest = ReadManifest(run);
                Dictionary<string, string> oldPayload = SnapshotInstalledPayload(run, oldManifest);

                Dictionary<string, byte[]> oldShortcuts = SnapshotShortcutBytes(run, InstallerRun.ThreeToolLayoutShortcuts);

                var failAfterRegistration = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["BWC_E2E_INSTALLER_FAIL_AFTER_DISPLAY_VERSION"] = "1",
                };
                int failedExit = run.RunSetup(inputs.InstallerA, SetupTimeout, environment: failAfterRegistration);
                bool payloadMatches = InstalledPayloadMatches(run, oldManifest, oldPayload, out string payloadNotes);
                bool oldVersionRestored = run.ReadUninstallValue("DisplayVersion") == oldVersion
                    && InstallerRun.VersionOf(run.HubExe) == oldVersion
                    && File.Exists(run.ServicesExe)
                    && !File.Exists(run.SecpolExe)
                    && !Directory.Exists(run.InstallDir + ".new")
                    && !Directory.Exists(run.InstallDir + ".old")
                    && payloadMatches;
                InstallerChecks.Record(
                    ThreeToolCaseId + ".rollback.payloadRestored",
                    failedExit != 0 && oldVersionRestored,
                    $"The injected 0.4.0 setup exited {failedExit}; DisplayVersion and Hub stayed at {oldVersion}, Services stayed present, Secpol stayed absent, {payloadNotes}, and no staging or backup folder remained.");

                bool oldShortcutBytesRestored = ShortcutBytesMatch(run, InstallerRun.ThreeToolLayoutShortcuts, oldShortcuts, out string shortcutNotes);
                InstallerChecks.Record(
                    ThreeToolCaseId + ".rollback.shortcutsRestored",
                    failedExit != 0 && oldShortcutBytesRestored,
                    shortcutNotes);
                string rollbackSettingsHash = File.Exists(settingsPath) ? Hash(settingsPath) : "missing";
                bool settingsRestored = rollbackSettingsHash == settingsHash;
                InstallerChecks.Record(
                    ThreeToolCaseId + ".rollback.userData",
                    failedExit != 0 && settingsRestored,
                    $"Rollback retained seeded settings bytes={settingsRestored}; seeded SHA-256 {settingsHash}, post-rollback SHA-256 {rollbackSettingsHash}.");

                int updateExit = run.RunSetup(inputs.InstallerA, SetupTimeout);
                InstallerChecks.Record(
                    ThreeToolCaseId + ".after.setup",
                    updateExit == 0 && run.ReadUninstallValue("DisplayVersion") == inputs.VersionA,
                    $"The retry exited {updateExit}; the installed DisplayVersion is '{run.ReadUninstallValue("DisplayVersion")}', expected {inputs.VersionA}.");

                CheckFiveToolLayoutAfterUpdate(config, run, inputs.VersionA, settingsPath, settingsHash, ThreeToolCaseId);
                CheckLayoutUninstall(run, ThreeToolCaseId, settingsPath);
            }
        }
        catch (Exception ex)
        {
            InstallerChecks.Record(ThreeToolCaseId + ".exception", false, ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            InstallEvidence.RemoveStagingSince(installerStaging, stagingBefore);
            InstallerChecks.Duration(ThreeToolCaseId, stopwatch.ElapsedMilliseconds);
        }

        AssertNoFailures(start);
    }

    private static void CheckThreeToolLayoutBeforeUpdate(E2EConfig config, InstallerRun run, string oldVersion)
    {
        bool secpolExeAbsent = !File.Exists(run.SecpolExe);
        InstallerChecks.Record(
            ThreeToolCaseId + ".before.secpolAbsent",
            secpolExeAbsent,
            secpolExeAbsent ? InstallerRun.SecpolExeName + " is absent from the 0.3.0 install." : InstallerRun.SecpolExeName + " unexpectedly exists in the 0.3.0 install.");
        bool secpolShortcutAbsent = !File.Exists(Path.Combine(run.ShortcutDir, SecpolShortcutName));
        InstallerChecks.Record(
            ThreeToolCaseId + ".before.secpolShortcutAbsent",
            secpolShortcutAbsent,
            secpolShortcutAbsent ? SecpolShortcutName + " is absent from the 0.3.0 shortcuts." : SecpolShortcutName + " unexpectedly exists in the 0.3.0 shortcuts.");
        bool exactShortcuts = run.ShortcutCount() == InstallerRun.ThreeToolLayoutShortcuts.Count;
        InstallerChecks.Record(
            ThreeToolCaseId + ".before.shortcuts",
            exactShortcuts,
            $"The 0.3.0 legacy layout has {run.ShortcutCount()} shortcuts; expected exactly {InstallerRun.ThreeToolLayoutShortcuts.Count} (Hub and three tools).");

        string[] listed = ReadManifest(run);
        bool manifestOk = !listed.Contains(InstallerRun.SecpolExeName, StringComparer.OrdinalIgnoreCase)
            && new[] { InstallerRun.HubExeName, InstallerRun.RegeditExeName, InstallerRun.GpeditExeName, InstallerRun.ServicesExeName, InstallerRun.UpdaterExeName }
                .All(name => listed.Contains(name, StringComparer.OrdinalIgnoreCase));
        InstallerChecks.Record(
            ThreeToolCaseId + ".before.manifest",
            manifestOk,
            $"{ManifestFileName} lists the Hub, three tools and updater, and does not list {InstallerRun.SecpolExeName}.");

        string? hubVersion = InstallerRun.VersionOf(run.HubExe);
        InstallerChecks.Record(
            ThreeToolCaseId + ".before.hubVersion",
            hubVersion == oldVersion,
            $"The Hub reports {hubVersion}, expected the 0.3.0 fixture version {oldVersion}.");

        using var hub = new AppSession(config, run.HubExe, environment: config.DataRootEnvironment("installer-" + ThreeToolCaseId));
        using var automation = new UIA3Automation();
        AutomationElement? row = HubUi.FindInProcess(automation, hub.ProcessId, "ToolRow_secpol", DialogTimeout);
        string[] texts = row is null
            ? []
            : row.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Text)).Select(text => text.Name ?? string.Empty).ToArray();
        bool secpolNotInstalled = row is not null && texts.Contains(NotInstalledText, StringComparer.Ordinal);
        InstallerChecks.Record(
            ThreeToolCaseId + ".before.hub.secpolStatus",
            secpolNotInstalled,
            row is null ? "The Hub has no Secpol row for the 0.3.0 legacy layout." : $"The Secpol row cells were [{string.Join(" | ", texts)}]; expected Not installed.");
        hub.Close();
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
                const string settings = "{\n  \"CheckForUpdatesOnStartup\": false,\n  \"SettingsVersion\": 2,\n  \"WindowBounds\": { \"X\": 80, \"Y\": 80, \"Width\": 1100, \"Height\": 760 },\n  \"WindowMaximized\": true\n}\n";
                File.WriteAllText(settingsPath, settings);
                string settingsHash = Hash(settingsPath);
                string[] oldManifest = ReadManifest(run);
                Dictionary<string, string> oldPayload = SnapshotInstalledPayload(run, oldManifest);

                Dictionary<string, byte[]> oldShortcuts = SnapshotShortcutBytes(run, InstallerRun.TwoToolLayoutShortcuts);

                var failAfterRegistration = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["BWC_E2E_INSTALLER_FAIL_AFTER_DISPLAY_VERSION"] = "1",
                };
                int failedExit = run.RunSetup(inputs.InstallerA, SetupTimeout, environment: failAfterRegistration);
                bool payloadMatches = InstalledPayloadMatches(run, oldManifest, oldPayload, out string payloadNotes);
                bool oldVersionRestored = run.ReadUninstallValue("DisplayVersion") == oldVersion
                    && InstallerRun.VersionOf(run.HubExe) == oldVersion
                    && !File.Exists(run.ServicesExe)
                    && !File.Exists(run.SecpolExe)
                    && !Directory.Exists(run.InstallDir + ".new")
                    && !Directory.Exists(run.InstallDir + ".old")
                    && payloadMatches;
                InstallerChecks.Record(
                    TwoToolCaseId + ".rollback.payloadRestored",
                    failedExit != 0 && oldVersionRestored,
                    $"The injected 0.4.0 setup exited {failedExit}; DisplayVersion and Hub stayed at {oldVersion}, Services and Secpol stayed absent, {payloadNotes}, and no staging or backup folder remained.");

                bool oldShortcutBytesRestored = ShortcutBytesMatch(run, InstallerRun.TwoToolLayoutShortcuts, oldShortcuts, out string shortcutNotes);
                InstallerChecks.Record(
                    TwoToolCaseId + ".rollback.shortcutsRestored",
                    failedExit != 0 && oldShortcutBytesRestored,
                    shortcutNotes);
                string rollbackSettingsHash = File.Exists(settingsPath) ? Hash(settingsPath) : "missing";
                bool settingsRestored = rollbackSettingsHash == settingsHash;
                InstallerChecks.Record(
                    TwoToolCaseId + ".rollback.userData",
                    failedExit != 0 && settingsRestored,
                    $"Rollback retained seeded settings bytes={settingsRestored}; seeded SHA-256 {settingsHash}, post-rollback SHA-256 {rollbackSettingsHash}.");

                int updateExit = run.RunSetup(inputs.InstallerA, SetupTimeout);
                InstallerChecks.Record(
                    TwoToolCaseId + ".after.setup",
                    updateExit == 0 && run.ReadUninstallValue("DisplayVersion") == inputs.VersionA,
                    $"The retry exited {updateExit}; the installed DisplayVersion is '{run.ReadUninstallValue("DisplayVersion")}', expected {inputs.VersionA}.");

                CheckFiveToolLayoutAfterUpdate(config, run, inputs.VersionA, settingsPath, settingsHash, TwoToolCaseId);
                CheckLayoutUninstall(run, TwoToolCaseId, settingsPath);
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

        bool secpolExeAbsent = !File.Exists(run.SecpolExe);
        InstallerChecks.Record(
            TwoToolCaseId + ".before.secpolAbsent",
            secpolExeAbsent,
            secpolExeAbsent ? InstallerRun.SecpolExeName + " is absent from the 0.2.x install." : InstallerRun.SecpolExeName + " unexpectedly exists in the 0.2.x install.");
        bool secpolShortcutAbsent = !File.Exists(Path.Combine(run.ShortcutDir, SecpolShortcutName));
        InstallerChecks.Record(
            TwoToolCaseId + ".before.secpolShortcutAbsent",
            secpolShortcutAbsent,
            secpolShortcutAbsent ? SecpolShortcutName + " is absent from the 0.2.x shortcuts." : SecpolShortcutName + " unexpectedly exists in the 0.2.x shortcuts.");

        bool exactShortcuts = run.ShortcutCount() == InstallerRun.TwoToolLayoutShortcuts.Count;
        InstallerChecks.Record(
            TwoToolCaseId + ".before.shortcuts",
            exactShortcuts,
            $"The 0.2.x layout has {run.ShortcutCount()} shortcuts; expected exactly {InstallerRun.TwoToolLayoutShortcuts.Count} (Hub and two tools).");

        string[] listed = ReadManifest(run);
        bool manifestOk = !listed.Contains(InstallerRun.ServicesExeName, StringComparer.OrdinalIgnoreCase)
            && !listed.Contains(InstallerRun.SecpolExeName, StringComparer.OrdinalIgnoreCase)
            && new[] { InstallerRun.HubExeName, InstallerRun.RegeditExeName, InstallerRun.GpeditExeName, InstallerRun.UpdaterExeName }
                .All(name => listed.Contains(name, StringComparer.OrdinalIgnoreCase));
        InstallerChecks.Record(
            TwoToolCaseId + ".before.manifest",
            manifestOk,
            $"{ManifestFileName} lists the Hub, both existing tools and updater, and does not list {InstallerRun.ServicesExeName} or {InstallerRun.SecpolExeName}.");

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
        AutomationElement? secpolRow = HubUi.FindInProcess(automation, hub.ProcessId, "ToolRow_secpol", DialogTimeout);
        string[] secpolTexts = secpolRow is null
            ? []
            : secpolRow.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Text)).Select(text => text.Name ?? string.Empty).ToArray();
        bool secpolNotInstalled = secpolRow is not null && secpolTexts.Contains(NotInstalledText, StringComparer.Ordinal);
        InstallerChecks.Record(
            TwoToolCaseId + ".before.hub.secpolStatus",
            secpolNotInstalled,
            secpolRow is null ? "The Hub has no Secpol row for the absent 0.2.x executable." : $"The Secpol row cells were [{string.Join(" | ", secpolTexts)}]; expected Not installed.");
        hub.Close();
    }

    private static void CheckFiveToolLayoutAfterUpdate(
        E2EConfig config,
        InstallerRun run,
        string expectedVersion,
        string settingsPath,
        string settingsHash,
        string checkId)
    {
        IReadOnlyList<InstallerRun.ProductShortcut> table = InstallerRun.ProductShortcuts;
        string[] found = Directory.Exists(run.ShortcutDir)
            ? Directory.GetFiles(run.ShortcutDir, "*.lnk", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(run.ShortcutDir, path)).ToArray()
            : [];
        bool exactSet = found.Length == table.Count
            && table.All(shortcut => found.Contains(shortcut.Name, StringComparer.OrdinalIgnoreCase));
        InstallerChecks.Record(
            checkId + ".after.shortcuts",
            exactSet,
            $"The updated install has {found.Length} shortcut(s) [{string.Join(", ", found)}]; expected exactly [{string.Join(", ", table.Select(shortcut => shortcut.Name))}].");
        InstallerChecks.Record(checkId + ".after.targets", ShortcutTargetsAre(run, table, out string targetNotes), targetNotes);
        InstallerChecks.Record(checkId + ".after.icons", ShortcutIconsAre(run, out string iconNotes, table), iconNotes);
        InstallerChecks.Record(checkId + ".after.aumid", ShortcutAumidsAre(run, out string aumidNotes, table), aumidNotes);

        RecordInstalledVersion(run, InstallerRun.HubExeName, expectedVersion, checkId + ".after.hub.version");
        RecordInstalledVersion(run, InstallerRun.RegeditExeName, expectedVersion, checkId + ".after.regedit.version");
        RecordInstalledVersion(run, InstallerRun.GpeditExeName, expectedVersion, checkId + ".after.gpedit.version");
        RecordInstalledVersion(run, InstallerRun.ServicesExeName, expectedVersion, checkId + ".after.services.version");
        RecordInstalledVersion(run, InstallerRun.SecpolExeName, expectedVersion, checkId + ".after.secpol.version");

        string[] listed = ReadManifest(run);
        bool manifestOk = new[] { InstallerRun.HubExeName, InstallerRun.RegeditExeName, InstallerRun.GpeditExeName, InstallerRun.ServicesExeName, InstallerRun.SecpolExeName, InstallerRun.UpdaterExeName }
            .All(name => listed.Contains(name, StringComparer.OrdinalIgnoreCase));
        InstallerChecks.Record(checkId + ".after.manifest", manifestOk, $"{ManifestFileName} lists {listed.Length} entries and includes all six app executables.");

        string settingsAfterUpdateHash = File.Exists(settingsPath) ? Hash(settingsPath) : "missing";
        bool settingsKept = settingsAfterUpdateHash == settingsHash;
        InstallerChecks.Record(
            checkId + ".after.userData",
            settingsKept,
            $"Immediate post-update settings bytes={settingsKept}; seeded SHA-256 {settingsHash}, observed SHA-256 {settingsAfterUpdateHash}.");

        using (var hub = new AppSession(config, run.HubExe, environment: config.DataRootEnvironment("installer-" + checkId)))
        using (var automation = new UIA3Automation())
        {
            AutomationElement? row = HubUi.FindInProcess(automation, hub.ProcessId, "ToolRow_services", DialogTimeout);
            string[] texts = row is null
                ? []
                : row.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Text)).Select(text => text.Name ?? string.Empty).ToArray();
            bool statusInstalled = row is not null && texts.Contains(InstalledText, StringComparer.Ordinal);
            InstallerChecks.Record(
                checkId + ".after.hub.serviceStatus",
                statusInstalled,
                row is null ? "The Services row was not found in the updated Hub." : $"The Services row cells were [{string.Join(" | ", texts)}]; expected Installed.");
            AutomationElement? secpolRow = HubUi.FindInProcess(automation, hub.ProcessId, "ToolRow_secpol", DialogTimeout);
            string[] secpolTexts = secpolRow is null
                ? []
                : secpolRow.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Text)).Select(text => text.Name ?? string.Empty).ToArray();
            bool secpolInstalled = secpolRow is not null && secpolTexts.Contains(InstalledText, StringComparer.Ordinal);
            InstallerChecks.Record(
                checkId + ".after.hub.secpolStatus",
                secpolInstalled,
                secpolRow is null ? "The Secpol row was not found in the updated Hub." : $"The Secpol row cells were [{string.Join(" | ", secpolTexts)}]; expected Installed.");

            HubUi.OpenHelpMenuByMouse(hub, automation);
            AutomationElement? updateSettingsMenu = HubUi.FindInProcess(automation, hub.ProcessId, "MenuItem_UpdateSettings", DialogTimeout);
            HubUi.ClickMenuItem(updateSettingsMenu);
            AutomationElement? updateSettings = HubUi.FindWindowInProcess(automation, hub.ProcessId, UpdateSettingsTitle, DialogTimeout);
            AutomationElement? startupCheck = updateSettings is null
                ? null
                : HubUi.WaitWithin(updateSettings, "UpdateStartupCheck", DialogTimeout);
            bool startupPreferenceIsOff = startupCheck is not null && startupCheck.AsCheckBox().IsChecked == false;
            InstallerChecks.Record(
                checkId + ".after.hub.updateSettings.startupCheck",
                startupPreferenceIsOff,
                updateSettings is null
                    ? "The Update Settings dialog did not open after the Hub launch."
                    : startupCheck is null
                        ? "The UpdateStartupCheck control was not found."
                        : $"The UpdateStartupCheck checkbox was {(startupPreferenceIsOff ? "unchecked" : "checked")}; expected unchecked from the seeded preference.");
            AutomationElement? cancelSettings = updateSettings is null
                ? null
                : HubUi.WaitWithin(updateSettings, "UpdateSettingsCancel", DialogTimeout);
            HubUi.InvokeButton(cancelSettings);
            if (updateSettings is not null)
            {
                _ = HubUi.WaitForWindowGone(automation, hub.ProcessId, UpdateSettingsTitle, DialogTimeout);
            }
            hub.Close();
        }

        bool settingsPreferencesKept = TrySnapshotHubSettings(settingsPath, out _, out string postHubHash, out string settingsPreferenceNotes);
        InstallerChecks.Record(
            checkId + ".after.userDataPreferences",
            settingsPreferencesKept,
            $"After the Hub opened and closed, settings preferences were retained; SHA-256 {postHubHash}. {settingsPreferenceNotes}");

        CheckInstalledServicesStarts(config, run, checkId);
        CheckInstalledSecpolStarts(config, run, checkId);
    }

    private static void CheckInstalledServicesStarts(E2EConfig config, InstallerRun run, string checkId)
    {
        var environment = new Dictionary<string, string>(config.DataRootEnvironment("installer-" + checkId), StringComparer.Ordinal)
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
                checkId + ".after.services.starts",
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

    private static void CheckInstalledSecpolStarts(E2EConfig config, InstallerRun run, string checkId)
    {
        var environment = new Dictionary<string, string>(config.DataRootEnvironment("installer-" + checkId), StringComparer.Ordinal)
        {
            ["__COMPAT_LAYER"] = "RunAsInvoker",
        };
        Process? secpol = null;
        try
        {
            secpol = run.StartTracked(run.SecpolExe, environment);
            using var automation = new UIA3Automation();
            AutomationElement? window = HubUi.FindWindowInProcess(automation, secpol.Id, "Local Security Policy", DialogTimeout);
            InstallerChecks.Record(
                checkId + ".after.secpol.starts",
                !secpol.HasExited && window is not null,
                secpol.HasExited
                    ? $"{InstallerRun.SecpolExeName} exited with code {secpol.ExitCode}."
                    : window is null ? $"{InstallerRun.SecpolExeName} showed no Local Security Policy window." : $"{InstallerRun.SecpolExeName} (pid {secpol.Id}) showed its Local Security Policy window.");
        }
        finally
        {
            if (secpol is not null && !secpol.HasExited)
            {
                secpol.CloseMainWindow();
                if (!secpol.WaitForExit(TimeSpan.FromSeconds(5)))
                {
                    secpol.Kill(entireProcessTree: true);
                    _ = secpol.WaitForExit(TimeSpan.FromSeconds(5));
                }
            }
        }
    }

    private static Dictionary<string, string> SnapshotInstalledPayload(InstallerRun run, IReadOnlyList<string> manifest)
    {
        return manifest.ToDictionary(
            relativePath => relativePath,
            relativePath => Hash(Path.Combine(run.InstallDir, relativePath)),
            StringComparer.OrdinalIgnoreCase);
    }

    private static bool InstalledPayloadMatches(
        InstallerRun run,
        IReadOnlyList<string> expectedManifest,
        IReadOnlyDictionary<string, string> expectedFiles,
        out string notes)
    {
        string[] currentManifest = ReadManifest(run);
        bool sameManifest = expectedManifest.OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .SequenceEqual(currentManifest.OrderBy(path => path, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        var changed = new List<string>();
        foreach ((string relativePath, string expectedHash) in expectedFiles)
        {
            string path = Path.Combine(run.InstallDir, relativePath);
            if (!File.Exists(path) || Hash(path) != expectedHash)
            {
                changed.Add(relativePath);
            }
        }

        notes = sameManifest && changed.Count == 0
            ? $"The original {expectedFiles.Count} manifest-listed payload files and inventory were restored byte for byte"
            : $"manifest match={sameManifest}; {changed.Count} of {expectedFiles.Count} original payload files changed ({string.Join(", ", changed.Take(8))})";
        return sameManifest && changed.Count == 0;
    }

    private static Dictionary<string, byte[]> SnapshotShortcutBytes(InstallerRun run, IReadOnlyList<InstallerRun.ProductShortcut> shortcuts) =>
        shortcuts.ToDictionary(
            shortcut => shortcut.Name,
            shortcut => File.ReadAllBytes(Path.Combine(run.ShortcutDir, shortcut.Name)),
            StringComparer.OrdinalIgnoreCase);

    private static bool ShortcutBytesMatch(
        InstallerRun run,
        IReadOnlyList<InstallerRun.ProductShortcut> expectedShortcuts,
        IReadOnlyDictionary<string, byte[]> expectedBytes,
        out string notes)
    {
        var changed = new List<string>();
        foreach ((string name, byte[] expected) in expectedBytes)
        {
            string path = Path.Combine(run.ShortcutDir, name);
            if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(expected))
            {
                changed.Add(name);
            }
        }

        bool exactSet = run.ShortcutCount() == expectedShortcuts.Count
            && expectedShortcuts.All(shortcut => File.Exists(Path.Combine(run.ShortcutDir, shortcut.Name)));
        notes = exactSet && changed.Count == 0
            ? $"All {expectedShortcuts.Count} original shortcut files were restored byte for byte; no new shortcut remains"
            : $"shortcut set match={exactSet}; {changed.Count} of {expectedBytes.Count} original shortcut files changed ({string.Join(", ", changed)})";
        return exactSet && changed.Count == 0;
    }

    private static void CheckLayoutUninstall(InstallerRun run, string checkId, string settingsPath)
    {
        bool settingsSnapshotValid = TrySnapshotHubSettings(settingsPath, out byte[] beforeUninstall, out string beforeHash, out string snapshotNotes);
        InstallerChecks.Record(
            checkId + ".uninstall.userDataSnapshot",
            settingsSnapshotValid,
            settingsSnapshotValid
                ? $"Immediately before uninstall, the Hub settings were valid and retained their seeded preferences; SHA-256 {beforeHash}. {snapshotNotes}"
                : $"Immediately before uninstall, no valid Hub settings snapshot was available: {snapshotNotes}");

        bool removed = run.Uninstall(UninstallTimeout);
        bool noPayload = !Directory.Exists(run.InstallDir);
        bool noRegistration = !run.UninstallKeyExists();
        bool noShortcuts = run.ShortcutCount() == 0;
        bool dataExists = File.Exists(settingsPath);
        byte[]? afterUninstall = dataExists ? File.ReadAllBytes(settingsPath) : null;
        string afterHash = afterUninstall is null ? "missing" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(afterUninstall));
        bool dataKept = settingsSnapshotValid && afterUninstall is not null && beforeUninstall.SequenceEqual(afterUninstall);
        InstallerChecks.Record(checkId + ".uninstall.payload", removed && noPayload, noPayload ? "The installed product payload folder is gone." : "The installed product payload folder remains.");
        InstallerChecks.Record(checkId + ".uninstall.registration", removed && noRegistration, noRegistration ? "The sandbox uninstall registration is gone." : "The sandbox uninstall registration remains.");
        InstallerChecks.Record(
            checkId + ".uninstall.shortcuts",
            removed && noShortcuts,
            removed && noShortcuts ? "All product shortcuts were removed with the updated install." : $"Uninstall completed={removed}; {run.ShortcutCount()} shortcut(s) remain.");
        InstallerChecks.Record(
            checkId + ".uninstall.userData",
            removed && dataKept,
            removed && dataKept
                ? $"The post-Hub-exercise settings bytes survived uninstall unchanged; SHA-256 {beforeHash} before and after."
                : $"The settings were not preserved byte for byte through uninstall; pre-uninstall SHA-256 {beforeHash}, post-uninstall SHA-256 {afterHash}, snapshot valid={settingsSnapshotValid}, uninstall completed={removed}.");
    }

    private static void CheckLayoutUninstall(InstallerRun run, string checkId, string sentinelPath, string expectedSeedHash)
    {
        bool snapshotValid = File.Exists(sentinelPath);
        byte[] beforeUninstall = snapshotValid ? File.ReadAllBytes(sentinelPath) : [];
        string beforeHash = snapshotValid
            ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(beforeUninstall))
            : "missing";
        snapshotValid &= beforeHash == expectedSeedHash;
        InstallerChecks.Record(
            checkId + ".uninstall.userDataSnapshot",
            snapshotValid,
            snapshotValid
                ? $"The independent user-data sentinel matched its seeded bytes immediately before uninstall; SHA-256 {beforeHash}."
                : $"The independent user-data sentinel was missing or differed from the seed before uninstall; seeded SHA-256 {expectedSeedHash}, observed {beforeHash}.");

        bool removed = run.Uninstall(UninstallTimeout);
        bool noPayload = !Directory.Exists(run.InstallDir);
        bool noRegistration = !run.UninstallKeyExists();
        bool noShortcuts = run.ShortcutCount() == 0;
        byte[]? afterUninstall = File.Exists(sentinelPath) ? File.ReadAllBytes(sentinelPath) : null;
        string afterHash = afterUninstall is null
            ? "missing"
            : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(afterUninstall));
        bool dataKept = snapshotValid && afterUninstall is not null && beforeUninstall.SequenceEqual(afterUninstall);
        InstallerChecks.Record(checkId + ".uninstall.payload", removed && noPayload, noPayload ? "The installed product payload folder is gone." : "The installed product payload folder remains.");
        InstallerChecks.Record(checkId + ".uninstall.registration", removed && noRegistration, noRegistration ? "The sandbox uninstall registration is gone." : "The sandbox uninstall registration remains.");
        InstallerChecks.Record(
            checkId + ".uninstall.shortcuts",
            removed && noShortcuts,
            removed && noShortcuts ? "All product shortcuts were removed with the updated install." : $"Uninstall completed={removed}; {run.ShortcutCount()} shortcut(s) remain.");
        InstallerChecks.Record(
            checkId + ".uninstall.userData",
            removed && dataKept,
            removed && dataKept
                ? $"The independent sentinel survived uninstall byte for byte; SHA-256 {beforeHash} before and after."
                : $"The sentinel was not preserved byte for byte; pre-uninstall SHA-256 {beforeHash}, post-uninstall SHA-256 {afterHash}, snapshot valid={snapshotValid}, uninstall completed={removed}.");
    }

    private static bool TrySnapshotHubSettings(string settingsPath, out byte[] bytes, out string hash, out string notes)
    {
        bytes = [];
        hash = "missing";
        if (!File.Exists(settingsPath))
        {
            notes = "The Hub settings file is missing.";
            return false;
        }

        try
        {
            bytes = File.ReadAllBytes(settingsPath);
            using JsonDocument document = JsonDocument.Parse(bytes);
            JsonElement root = document.RootElement;
            if (root.ValueKind is not JsonValueKind.Object)
            {
                notes = "The Hub settings JSON root is not an object.";
                return false;
            }

            bool updatesOff = root.TryGetProperty("CheckForUpdatesOnStartup", out JsonElement updates) && updates.ValueKind == JsonValueKind.False;
            bool maximized = root.TryGetProperty("WindowMaximized", out JsonElement window) && window.ValueKind == JsonValueKind.True;
            bool versionTwo = root.TryGetProperty("SettingsVersion", out JsonElement version) && version.TryGetInt32(out int value) && value == 2;
            hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            notes = $"CheckForUpdatesOnStartup={updatesOff}, WindowMaximized={maximized}, SettingsVersion=2 is {versionTwo}.";
            return updatesOff && maximized && versionTwo;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            notes = "The Hub settings file is invalid JSON: " + error.Message;
            return false;
        }
    }

    private static void RecordInstalledVersion(InstallerRun run, string exeName, string expectedVersion, string checkId)
    {
        string path = Path.Combine(run.InstallDir, exeName);
        string? fileVersion = InstallerRun.VersionOf(path);
        InstallerChecks.Record(
            checkId,
            fileVersion == expectedVersion,
            fileVersion is null ? exeName + " is missing after the update." : $"{exeName} reports {fileVersion}, expected {expectedVersion}.");
    }
}
