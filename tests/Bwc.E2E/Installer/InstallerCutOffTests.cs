using System.Diagnostics;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Bwc.E2E.Hub;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Installer;

/// <summary>
/// Setups that were cut off, updates that are refused, and a staging folder that is in use or cannot be written
/// (installer.md M83 to M91, installer-e2e.md 144 to 155). A cut-off setup leaves its folders in a state that depends on
/// the exact moment. Most cases install A and then make the moves of the swap by hand, in the order of BwcCommit in
/// installer/bwc.nsi, up to one point.
/// </summary>
public sealed partial class InstallerUpdateTests
{
    private const string ManifestName = "installed-files.txt";
    private const string LicenseName = "LICENSE";
    private const string NoticesName = "THIRD-PARTY-NOTICES.txt";

    /// <summary>The exit code of a setup that BWC_E2E_INSTALLER_CUT_AT stopped (BWC_TEST_CUT in bwc-common.nsh).</summary>
    private const int StoppedExitCode = 41;

    /// <summary>
    /// A folder of the version that was cut off that no other version has, with a file that is moved in before the cut and one
    /// that is not. The next upgrade must remove the folder.
    /// </summary>
    private const string OnlyInCutVersion = "cut-version";
    private const string MovedInFirst = OnlyInCutVersion + @"\moved-in.dat";
    private const string NeverMovedIn = OnlyInCutVersion + @"\later\not-moved-in.dat";

    /// <summary>The last move of the swap that the cut-off setup made.</summary>
    private enum CutPoint
    {
        /// <summary>One third of the old files are in the backup. Nothing new is in place.</summary>
        InTheMoveOut,

        /// <summary>All old files are in the backup, and half of the new ones are in place.</summary>
        InTheMoveIn,

        /// <summary>Everything is in place except the uninstaller.</summary>
        BeforeTheUninstaller,

        /// <summary>Everything is in place and the old registration and shortcuts are saved. Nothing else ran.</summary>
        AfterTheSwap,
    }

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_CutOffUpgrade_PutsThePreviousVersionBackAndUpgrades()
    {
        InstallerInputs? inputs = InstallerInputs.TryRead();
        if (inputs is null)
        {
            Assert.Inconclusive("The installer E2E is started by scripts/test-installer-e2e.js.");
            return;
        }

        RunInstallerCases(
            inputs,
            ("cutswap", run => RunCutUpgrade(run, inputs, "cutswap", CutPoint.InTheMoveIn)),
            ("cutmoveout", run => RunCutUpgrade(run, inputs, "cutmoveout", CutPoint.InTheMoveOut)),
            ("cutheld", run => RunCutUpgradeWithHeldBackup(run, inputs)));
    }

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_CutOffFirstInstall_RunsAgain()
    {
        InstallerInputs? inputs = InstallerInputs.TryRead();
        if (inputs is null)
        {
            Assert.Inconclusive("The installer E2E is started by scripts/test-installer-e2e.js.");
            return;
        }

        RunInstallerCases(inputs, ("cutfirst", run =>
        {
            Directory.CreateDirectory(run.InstallDir);
            MakeCutState(run, inputs, CutPoint.InTheMoveIn);
            FinishAfterCut(run, inputs, "cutfirst");
        }));
    }

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_CutOffAfterTheSwap_FinishesTheUpgrade()
    {
        InstallerInputs? inputs = InstallerInputs.TryRead();
        if (inputs is null)
        {
            Assert.Inconclusive("The installer E2E is started by scripts/test-installer-e2e.js.");
            return;
        }

        RunInstallerCases(
            inputs,
            ("cutlate", run => RunCutUpgrade(run, inputs, "cutlate", CutPoint.AfterTheSwap)),
            ("cutuninst", run => RunCutUpgrade(run, inputs, "cutuninst", CutPoint.BeforeTheUninstaller)));
    }

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_StoppedSetup_IsRepaired()
    {
        InstallerInputs? inputs = InstallerInputs.TryRead();
        if (inputs is null)
        {
            Assert.Inconclusive("The installer E2E is started by scripts/test-installer-e2e.js.");
            return;
        }

        RunInstallerCases(
            inputs,
            ("cutreal", run => RunStoppedSetup(run, inputs, "cutreal", "swap", failFirst: false)),
            ("cutrollback", run => RunStoppedSetup(run, inputs, "cutrollback", "rollback", failFirst: true)));
    }

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_UnknownBackupFolder_IsKept()
    {
        InstallerInputs? inputs = InstallerInputs.TryRead();
        if (inputs is null)
        {
            Assert.Inconclusive("The installer E2E is started by scripts/test-installer-e2e.js.");
            return;
        }

        RunInstallerCases(inputs, ("cutforeign", run => RunForeignBackup(run, inputs)));
    }

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_RefusedUpdate_StartsTheInstalledHubAgain()
    {
        InstallerInputs? inputs = InstallerInputs.TryRead();
        if (inputs is null)
        {
            Assert.Inconclusive("The installer E2E is started by scripts/test-installer-e2e.js.");
            return;
        }

        RunInstallerCases(inputs, ("refused", run => RunRefusedUpdate(run, inputs)));
    }

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_HeldStagingFile_StopsBeforeTheSwap()
    {
        InstallerInputs? inputs = InstallerInputs.TryRead();
        if (inputs is null)
        {
            Assert.Inconclusive("The installer E2E is started by scripts/test-installer-e2e.js.");
            return;
        }

        RunInstallerCases(inputs, ("stageheld", run => RunHeldStagingFile(run, inputs)));
    }

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_StagingWriteFails_RemovesTheStagingFolder()
    {
        InstallerInputs? inputs = InstallerInputs.TryRead();
        if (inputs is null)
        {
            Assert.Inconclusive("The installer E2E is started by scripts/test-installer-e2e.js.");
            return;
        }

        RunInstallerCases(inputs, ("stagefail", run => RunFailedStagingWrite(run, inputs)));
    }

    /// <summary>Runs every case, each in its own install folder, and fails at the end, so one failure hides no other.</summary>
    private static void RunInstallerCases(InstallerInputs inputs, params (string Id, Action<InstallerRun> Body)[] cases)
    {
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        RequireFile(inputs.InstallerA);
        RequireFile(inputs.InstallerB);

        int start = InstallerChecks.Count;
        foreach ((string id, Action<InstallerRun> body) in cases)
        {
            var stopwatch = Stopwatch.StartNew();
            try
            {
                using InstallerRun run = InstallerRun.Create(config, id);
                body(run);
            }
            catch (Exception ex)
            {
                InstallerChecks.Record(id + ".exception", false, ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                InstallerChecks.Duration(id, stopwatch.ElapsedMilliseconds);
            }
        }

        AssertNoFailures(start);
    }

    private static void RunCutUpgrade(InstallerRun run, InstallerInputs inputs, string caseId, CutPoint cut)
    {
        if (InstallSilently(run, inputs.InstallerA, inputs.VersionA, caseId + ".a"))
        {
            MakeCutState(run, inputs, cut);
            FinishAfterCut(run, inputs, caseId);
        }
    }

    /// <summary>The setup ends its own process at <paramref name="cutAt"/>, so the state is the one of a real setup.</summary>
    private static void RunStoppedSetup(InstallerRun run, InstallerInputs inputs, string caseId, string cutAt, bool failFirst)
    {
        if (!InstallSilently(run, inputs.InstallerA, inputs.VersionA, caseId + ".a"))
        {
            return;
        }

        var environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["BWC_E2E_INSTALLER_CUT_AT"] = cutAt };
        if (failFirst)
        {
            environment["BWC_E2E_INSTALLER_FAIL_AFTER_DISPLAY_VERSION"] = "1";
        }

        int exit = run.RunSetup(inputs.InstallerB, SetupTimeout, environment: environment);
        InstallerChecks.Record(caseId + ".cut", exit == StoppedExitCode, $"The setup exited {exit} (the test cut ends it with {StoppedExitCode}).");
        bool state = !File.Exists(Path.Combine(run.InstallDir, ManifestName))
            && File.Exists(Path.Combine(run.InstallDir + ".old", ManifestName))
            && File.Exists(Path.Combine(run.InstallDir + ".new", ManifestName));
        InstallerChecks.Record(
            caseId + ".state",
            state,
            state ? "The install folder has no manifest, and the backup and the staging folder have one." : "The setup did not leave a cut state.");
        FinishAfterCut(run, inputs, caseId);
    }

    /// <summary>
    /// Runs the real B over a cut state with one unlisted user file in the install folder. The result must be exactly B plus
    /// that file.
    /// </summary>
    private static void FinishAfterCut(InstallerRun run, InstallerInputs inputs, string caseId)
    {
        string userFile = Path.Combine(run.InstallDir, "user-keep.txt");
        WriteBytes(userFile, 128);
        string userHash = Hash(userFile);

        _ = InstallSilently(run, inputs.InstallerB, inputs.VersionB, caseId + ".b");

        bool userKept = File.Exists(userFile) && Hash(userFile) == userHash;
        InstallerChecks.Record(
            caseId + ".userFileKept",
            userKept,
            userKept ? "The user's own file in the install folder is unchanged." : "The user's own file was removed or changed.");
        File.Delete(userFile);

        bool payload = InstalledPayloadMatches(run.InstallDir, inputs.PublishB);
        InstallerChecks.Record(
            caseId + ".payload",
            payload,
            payload
                ? "The install folder holds B's files byte for byte, its uninstaller, and nothing else."
                : "The install folder does not hold exactly B's files.");
        bool cutVersionGone = !Directory.Exists(Path.Combine(run.InstallDir, OnlyInCutVersion));
        InstallerChecks.Record(
            caseId + ".cutVersionGone",
            cutVersionGone,
            cutVersionGone ? "The folder that only the cut-off version has is gone." : "Left from the cut-off version: " + Leftovers(Path.Combine(run.InstallDir, OnlyInCutVersion)));
        RecordNoLeftovers(run, caseId);
    }

    /// <summary>A file of the backup is in use, so the first run cannot put the previous version back completely.</summary>
    private static void RunCutUpgradeWithHeldBackup(InstallerRun run, InstallerInputs inputs)
    {
        if (!InstallSilently(run, inputs.InstallerA, inputs.VersionA, "cutheld.a"))
        {
            return;
        }

        Dictionary<string, string> before = HashTree(run.InstallDir);
        MakeCutState(run, inputs, CutPoint.InTheMoveOut);
        string held = File.ReadAllLines(Path.Combine(run.InstallDir + ".old", ManifestName))
            .Last(line => File.Exists(Path.Combine(run.InstallDir + ".old", line)));
        string heldPath = Path.Combine(run.InstallDir + ".old", held);

        int exit;
        using (new FileStream(heldPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            exit = run.RunSetup(inputs.InstallerB, SetupTimeout);
        }

        InstallerChecks.Record("cutheld.refused", exit > 0, $"The setup with a held backup file exited {exit} (a refusal is non-zero; -1 is a timeout).");
        bool kept = File.Exists(heldPath) && Hash(heldPath) == before[held];
        InstallerChecks.Record(
            "cutheld.backupKept",
            kept,
            kept ? "The only copy of the held file is still in the backup folder." : "The held file is gone from the backup folder: " + held);
        Dictionary<string, string> after = HashTree(run.InstallDir);
        string[] missing = [.. before.Where(pair => pair.Key != held && pair.Key != ManifestName
            && pair.Key != InstallerRun.UninstallerName && !(after.TryGetValue(pair.Key, out string? hash) && hash == pair.Value)).Select(pair => pair.Key)];
        InstallerChecks.Record(
            "cutheld.othersBack",
            missing.Length == 0,
            missing.Length == 0 ? "Every other file of A is back in the install folder." : $"{missing.Length} file(s) of A are not back, for example {missing[0]}.");

        _ = InstallSilently(run, inputs.InstallerB, inputs.VersionB, "cutheld.rerun");
        InstallerChecks.Record(
            "cutheld.rerun.payload",
            InstalledPayloadMatches(run.InstallDir, inputs.PublishB),
            "After the file is free, the same setup ends with exactly B in the install folder.");
        RecordNoLeftovers(run, "cutheld");
    }

    private static void RunForeignBackup(InstallerRun run, InstallerInputs inputs)
    {
        if (!InstallSilently(run, inputs.InstallerA, inputs.VersionA, "cutforeign.a"))
        {
            return;
        }

        string backup = run.InstallDir + ".old";
        foreach (string path in Directory.EnumerateFiles(run.InstallDir, "*", SearchOption.AllDirectories))
        {
            string copy = Path.Combine(backup, Path.GetRelativePath(run.InstallDir, path));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(path, copy);
        }

        Dictionary<string, string> installed = HashTree(run.InstallDir);
        int exit = run.RunSetup(inputs.InstallerB, SetupTimeout);
        InstallerChecks.Record("cutforeign.refused", exit > 0, $"The setup exited {exit} with a copy of the install folder in the way (a refusal is non-zero).");
        bool unchanged = DictionaryEqual(installed, HashTree(run.InstallDir)) && DictionaryEqual(installed, HashTree(backup));
        InstallerChecks.Record(
            "cutforeign.unchanged",
            unchanged,
            unchanged ? "The install folder and the user's copy of it did not change." : "The install folder or the user's copy changed.");
    }

    /// <summary>
    /// The installed version is newer, so the setup refuses before its section. The refusal of a bad /PARENTPID is a second
    /// place. Only a run with /RELAUNCH may start the installed Hub.
    /// </summary>
    private static void RunRefusedUpdate(InstallerRun run, InstallerInputs inputs)
    {
        if (!InstallSilently(run, inputs.InstallerB, inputs.VersionB, "refused.b"))
        {
            return;
        }

        E2EConfig config = GuiGate.Config;
        var environment = new Dictionary<string, string>(config.DataRootEnvironment("installer-refused"), StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> pair in config.TempEnvironment("installer-refused"))
        {
            environment[pair.Key] = pair.Value;
        }

        string settings = Path.Combine(config.DataRootFor("installer-refused"), "hub", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
        File.WriteAllText(settings, SettingsJson);

        foreach ((string id, string setup, string? switches, bool starts) in new[]
        {
            ("refused.quiet", inputs.InstallerA, (string?)null, false),
            ("refused.newer", inputs.InstallerA, "/RELAUNCH", true),
            ("refused.parentPid", inputs.InstallerB, "/RELAUNCH /PARENTPID=12x", true),
        })
        {
            DateTime startedUtc = DateTime.UtcNow;
            int exit = run.RunSetup(setup, SetupTimeout, environment: environment, switches: switches);
            InstallerChecks.Record(id + ".exit", exit > 0, $"The refused setup exited {exit} (a refusal is non-zero; -1 is a timeout).");

            TimeSpan wait = starts ? DialogTimeout : TimeSpan.FromSeconds(5);
            Process? hub = InstallEvidence.WaitForStartedProcess(HubProcessName, run.HubExe, exceptPid: 0, startedUtc, wait);
            InstallerChecks.Record(
                id + ".hub",
                (hub is not null) == starts,
                hub is null ? "No Hub was started from the install folder." : $"The Hub of the install folder was started (pid {hub.Id}).");
            if (hub is not null)
            {
                run.Track(hub);
                hub.Kill(entireProcessTree: true);
                _ = hub.WaitForExit(ElementTimeout);
            }
        }

        InstallerChecks.Record(
            "refused.unchanged",
            InstalledPayloadMatches(run.InstallDir, inputs.PublishB),
            "The refused setups did not change the installed files.");
    }

    /// <summary>
    /// A leftover staging folder has a file that is in use. The setup must notice before the swap. A run that got as far as the
    /// swap and rolled back ends with the same files, so the case also watches for the backup folder that the swap creates.
    /// </summary>
    private static void RunHeldStagingFile(InstallerRun run, InstallerInputs inputs)
    {
        if (!InstallSilently(run, inputs.InstallerA, inputs.VersionA, "stageheld.a"))
        {
            return;
        }

        Dictionary<string, string> before = HashTree(run.InstallDir);
        string staging = run.InstallDir + ".new";
        string held = Path.Combine(staging, LicenseName);
        WriteBytes(held, 300);
        string heldHash = Hash(held);
        File.WriteAllLines(Path.Combine(staging, ManifestName), [LicenseName]);

        using var swapStarted = new ManualResetEventSlim(false);
        using (var watcher = new FileSystemWatcher(run.Root, Path.GetFileName(run.InstallDir) + ".old"))
        {
            watcher.NotifyFilter = NotifyFilters.DirectoryName;
            watcher.Created += (_, _) => swapStarted.Set();
            watcher.EnableRaisingEvents = true;

            int exit;
            using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                exit = run.RunSetup(inputs.InstallerB, SetupTimeout);
            }

            InstallerChecks.Record("stageheld.refused", exit > 0, $"The setup with a held staging file exited {exit} (a refusal is non-zero; -1 is a timeout).");
            bool swapped = swapStarted.Wait(TimeSpan.FromSeconds(1));
            InstallerChecks.Record(
                "stageheld.noSwap",
                !swapped,
                swapped ? "The setup started to swap files with an incomplete new version." : "The setup stopped before it moved any installed file.");
        }

        InstallerChecks.Record("stageheld.heldFile", File.Exists(held) && Hash(held) == heldHash, "The held staging file still has its bytes.");
        bool unchanged = DictionaryEqual(before, HashTree(run.InstallDir)) && run.ReadUninstallValue("DisplayVersion") == inputs.VersionA;
        InstallerChecks.Record("stageheld.unchanged", unchanged, unchanged ? "The installed version is unchanged." : "The installed version changed.");

        _ = InstallSilently(run, inputs.InstallerB, inputs.VersionB, "stageheld.rerun");
        InstallerChecks.Record(
            "stageheld.rerun.payload",
            InstalledPayloadMatches(run.InstallDir, inputs.PublishB),
            "After the file is free, the same setup ends with exactly B in the install folder.");
        RecordNoLeftovers(run, "stageheld");
    }

    /// <summary>One file of the new version cannot be written, first in a first install and then in an upgrade.</summary>
    private static void RunFailedStagingWrite(InstallerRun run, InstallerInputs inputs)
    {
        RunSetupWithBlockedFile(run, inputs.InstallerA, "stagefail.first");
        bool nothing = !Directory.Exists(run.InstallDir) && !run.UninstallKeyExists() && run.ShortcutCount() == 0;
        InstallerChecks.Record(
            "stagefail.first.nothingInstalled",
            nothing,
            nothing ? "No install folder, uninstall key or shortcut is there." : "The failed first install left something behind.");
        if (!InstallSilently(run, inputs.InstallerA, inputs.VersionA, "stagefail.a"))
        {
            return;
        }

        Dictionary<string, string> before = HashTree(run.InstallDir);
        RunSetupWithBlockedFile(run, inputs.InstallerB, "stagefail.upgrade");
        bool unchanged = DictionaryEqual(before, HashTree(run.InstallDir)) && run.ReadUninstallValue("DisplayVersion") == inputs.VersionA;
        InstallerChecks.Record("stagefail.upgrade.unchanged", unchanged, unchanged ? "The installed version is unchanged." : "The installed version changed.");

        _ = InstallSilently(run, inputs.InstallerB, inputs.VersionB, "stagefail.rerun");
        InstallerChecks.Record(
            "stagefail.rerun.payload",
            InstalledPayloadMatches(run.InstallDir, inputs.PublishB),
            "The next run of the same setup ends with exactly B in the install folder.");
        RecordNoLeftovers(run, "stagefail");
    }

    /// <summary>
    /// The setup writes LICENSE after the payload. A folder of that name, made while the payload is written, lets that write
    /// fail in the middle of the staging step.
    /// </summary>
    private static void RunSetupWithBlockedFile(InstallerRun run, string setup, string caseId)
    {
        string staging = run.InstallDir + ".new";
        Process process = run.StartSetup(setup);
        bool started = ControlTestSupport.WaitUntil(() => File.Exists(Path.Combine(staging, ManifestName)) || process.HasExited, SetupTimeout);
        bool blocked = started && !process.HasExited;
        if (blocked)
        {
            Directory.CreateDirectory(Path.Combine(staging, LicenseName));
        }

        InstallerChecks.Record(caseId + ".blocked", blocked, blocked ? "The setup was writing the new files when one name was blocked." : "The setup never got to the staging step.");
        bool ended = process.WaitForExit(SetupTimeout);
        InstallerChecks.Record(
            caseId + ".refused",
            ended && process.ExitCode > 0,
            ended ? $"The setup exited {process.ExitCode} (a failure is non-zero)." : "The setup did not end.");
        bool gone = !Directory.Exists(staging);
        InstallerChecks.Record(caseId + ".stagingGone", gone, gone ? "The staging folder is gone." : "Left in the staging folder: " + Leftovers(staging));
    }

    private static void RecordNoLeftovers(InstallerRun run, string caseId) =>
        InstallerChecks.Record(
            caseId + ".noLeftovers",
            !Directory.Exists(run.InstallDir + ".new") && !Directory.Exists(run.InstallDir + ".old"),
            "No <install folder>.new or .old is left.");

    /// <summary>
    /// Makes the moves of BwcCommit in a 0.4.1 setup up to <paramref name="cut"/>. Without a manifest in the install folder
    /// it is the state of a first install. The new files are small stand-ins that say so, so a stand-in that survives the
    /// next setup is found by its bytes.
    /// </summary>
    private static void MakeCutState(InstallerRun run, InstallerInputs inputs, CutPoint cut)
    {
        string install = run.InstallDir;
        string backup = install + ".old";
        string staging = install + ".new";
        string[] newFiles =
        [
            MovedInFirst,
            .. Directory.EnumerateFiles(inputs.PublishB, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(inputs.PublishB, path))
                .Order(StringComparer.Ordinal),
            NeverMovedIn,
            LicenseName,
            NoticesName,
        ];
        foreach (string file in newFiles.Append(InstallerRun.UninstallerName))
        {
            string path = Path.Combine(staging, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "stand-in of the version that was cut off: " + file);
        }

        File.WriteAllLines(Path.Combine(staging, ManifestName), newFiles);

        Directory.CreateDirectory(backup);
        if (File.Exists(Path.Combine(install, ManifestName)))
        {
            MoveBetween(install, backup, ManifestName);
            string[] oldFiles = File.ReadAllLines(Path.Combine(backup, ManifestName));
            foreach (string file in oldFiles.Take(cut == CutPoint.InTheMoveOut ? oldFiles.Length / 3 : oldFiles.Length))
            {
                MoveBetween(install, backup, file);
                RemoveEmptyParents(install, file);
            }

            if (cut == CutPoint.InTheMoveOut)
            {
                return;
            }

            MoveBetween(install, backup, InstallerRun.UninstallerName);
        }

        // The move-in creates every folder before it moves the first file.
        foreach (string file in newFiles)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(install, file))!);
        }

        foreach (string file in newFiles.Take(cut == CutPoint.InTheMoveIn ? newFiles.Length / 2 : newFiles.Length))
        {
            MoveBetween(staging, install, file);
        }

        if (cut == CutPoint.InTheMoveIn)
        {
            return;
        }

        MoveBetween(staging, install, ManifestName);
        if (cut == CutPoint.BeforeTheUninstaller)
        {
            return;
        }

        MoveBetween(staging, install, InstallerRun.UninstallerName);
        Directory.CreateDirectory(Path.Combine(backup, "rollback-state", "shortcuts"));
        File.WriteAllText(Path.Combine(backup, "rollback-state", "registration.reg"), "saved registration");
    }

    private static void MoveBetween(string from, string to, string file)
    {
        string target = Path.Combine(to, file);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(Path.Combine(from, file), target);
    }

    private static void RemoveEmptyParents(string root, string file)
    {
        for (string? folder = Path.GetDirectoryName(file); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            string path = Path.Combine(root, folder);
            if (Directory.EnumerateFileSystemEntries(path).Any())
            {
                return;
            }

            Directory.Delete(path);
        }
    }
}
