using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using Bwc.E2E.Harness;
using Microsoft.Win32;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Installer;

/// <summary>
/// Audit fixes of the installer (docs/failure-modes/installer.md M60 to M67, installer-e2e.md 97 to 106): a first
/// install that fails after the move-in must leave nothing behind, and the uninstaller removes the imported policy
/// templates, keeps the policy backups, and never follows a link. Everything runs in the unelevated per-user sandbox.
/// The uninstaller's data root is a folder inside the run's folder (<see cref="InstallerRun.ProgramDataRoot"/>),
/// never the real %ProgramData%.
/// </summary>
public sealed partial class InstallerUpdateTests
{
    private const string StoreName = "PolicyDefinitions";
    private const string DataRootName = "BetterWindowsConfig";

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_FirstInstallFailure_RollsBackAndRerunSucceeds()
    {
        InstallerInputs? inputs = InstallerInputs.TryRead();
        if (inputs is null)
        {
            Assert.Inconclusive("The installer E2E is started by scripts/test-installer-e2e.js.");
            return;
        }

        RunFirstInstallFailureCase(inputs);
    }

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_Uninstall_RemovesTemplatesKeepsBackupsAndOthers()
    {
        InstallerInputs? inputs = InstallerInputs.TryRead();
        if (inputs is null)
        {
            Assert.Inconclusive("The installer E2E is started by scripts/test-installer-e2e.js.");
            return;
        }

        RunUninstallDataCase(inputs);
    }

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_Uninstall_TemplatesOnlyRemovesTheDataRoot()
    {
        InstallerInputs? inputs = InstallerInputs.TryRead();
        if (inputs is null)
        {
            Assert.Inconclusive("The installer E2E is started by scripts/test-installer-e2e.js.");
            return;
        }

        RunUninstallCleanCase(inputs);
    }

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_Uninstall_LinkedStoreFolderIsNotFollowed()
    {
        InstallerInputs? inputs = InstallerInputs.TryRead();
        if (inputs is null)
        {
            Assert.Inconclusive("The installer E2E is started by scripts/test-installer-e2e.js.");
            return;
        }

        RunLinkedStoreCase(inputs);
    }

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_Uninstall_LinkedLanguageFolderSkipsTheStep()
    {
        InstallerInputs? inputs = InstallerInputs.TryRead();
        if (inputs is null)
        {
            Assert.Inconclusive("The installer E2E is started by scripts/test-installer-e2e.js.");
            return;
        }

        RunLinkedLanguageCase(inputs);
    }

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_UpgradeFailure_RollsBackPreviousVersionIntact()
    {
        InstallerInputs? inputs = InstallerInputs.TryRead();
        if (inputs is null)
        {
            Assert.Inconclusive("The installer E2E is started by scripts/test-installer-e2e.js.");
            return;
        }

        RunUpgradeFailureCase(inputs);
    }

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_LateUpgradeFailure_RestoresRegistrationAndShortcuts()
    {
        InstallerInputs? inputs = InstallerInputs.TryRead();
        if (inputs is null)
        {
            Assert.Inconclusive("The installer E2E is started by scripts/test-installer-e2e.js.");
            return;
        }

        RunUpgradeShellStateFailureCase(inputs);
    }

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_LateUpgradeFailure_RestoresSubfolderUserFile()
    {
        InstallerInputs? inputs = InstallerInputs.TryRead();
        if (inputs is null)
        {
            Assert.Inconclusive("The installer E2E is started by scripts/test-installer-e2e.js.");
            return;
        }

        RunUpgradeShellStateFailureCase(inputs, "latefailsub", plantUserFile: true);
    }

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_Uninstall_RemovesFinishedBackupWithMarker()
    {
        InstallerInputs? inputs = InstallerInputs.TryRead();
        if (inputs is null)
        {
            Assert.Inconclusive("The installer E2E is started by scripts/test-installer-e2e.js.");
            return;
        }

        RunUninstallBackupCase(inputs);
    }

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_SameTargetSetupsSerializeBeforeStaging()
    {
        InstallerInputs? inputs = InstallerInputs.TryRead();
        if (inputs is null)
        {
            Assert.Inconclusive("The installer E2E is started by scripts/test-installer-e2e.js.");
            return;
        }

        RunConcurrentSetupCase(inputs);
    }

    [TestMethod]
    [TestCategory("Installer")]
    [TestCategory("E2EOnly")]
    public void Installer_Upgrade_RemovesStaleManifestFilesAndKeepsUnlisted()
    {
        InstallerInputs? inputs = InstallerInputs.TryRead();
        if (inputs is null)
        {
            Assert.Inconclusive("The installer E2E is started by scripts/test-installer-e2e.js.");
            return;
        }

        RunUpgradeStaleFilesCase(inputs);
    }

    /// <summary>
    /// A file occupying the shortcut-directory path makes shortcut creation fail after the payload is in place, so the
    /// first install rolls back. The install folder and its staging/backup folders must be gone, and a second run of the
    /// same setup must succeed after the fixture removes its blocking file.
    /// </summary>
    private static void RunFirstInstallFailureCase(InstallerInputs inputs)
    {
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        RequireFile(inputs.InstallerA);

        int start = InstallerChecks.Count;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            RunShortcutPathDirectoryCase(config, inputs);

            using InstallerRun run = InstallerRun.Create(config, "firstfail", createShortcutDirectory: false);
            File.WriteAllText(run.ShortcutDir, "fixture-owned shortcut-directory blocker");

            int exit = run.RunSetup(inputs.InstallerA, SetupTimeout);
            InstallerChecks.Record(
                "firstfail.setup.exit",
                exit > 0,
                    $"The setup with a file in the shortcut-directory path exited {exit}; a rolled back install is a non-zero exit (-1 is a timeout).");
            InstallerChecks.Record(
                "firstfail.installDir",
                !Directory.Exists(run.InstallDir),
                Directory.Exists(run.InstallDir)
                    ? "The install folder was left behind. Left: " + Leftovers(run.InstallDir)
                    : "The failed first install left no install folder.");
            InstallerChecks.Record(
                "firstfail.noKey",
                !run.UninstallKeyExists(),
                "A rolled back first install leaves no uninstall key.");
            InstallerChecks.Record(
                "firstfail.noShortcuts",
                run.ShortcutCount() == 0,
                $"{run.ShortcutCount()} shortcut file(s) remain after the rollback.");
            InstallerChecks.Record(
                "firstfail.noLeftovers",
                !Directory.Exists(run.InstallDir + ".new") && !Directory.Exists(run.InstallDir + ".old"),
                "No <install folder>.new or .old is left after the rollback.");

            File.Delete(run.ShortcutDir);
            Directory.CreateDirectory(run.ShortcutDir);
            _ = InstallSilently(run, inputs.InstallerA, inputs.VersionA, "firstfail.rerun");
        }
        catch (Exception ex)
        {
            InstallerChecks.Record("firstfail.exception", false, ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            InstallerChecks.Duration("firstfail", stopwatch.ElapsedMilliseconds);
        }

        AssertNoFailures(start);
    }

    /// <summary>
    /// A directory whose name collides with a product .lnk path is not a saved shortcut. Setup must leave its contents
    /// untouched, refuse cleanly, and allow a retry after the fixture removes the collision.
    /// </summary>
    private static void RunShortcutPathDirectoryCase(E2EConfig config, InstallerInputs inputs)
    {
        using InstallerRun run = InstallerRun.Create(config, "firstfail-link-directory");
        string blocker = Path.Combine(run.ShortcutDir, InstallerRun.ProductShortcuts[^1].Name);
        Directory.CreateDirectory(blocker);
        string fixtureFile = Path.Combine(blocker, "fixture-owned.txt");
        File.WriteAllText(fixtureFile, "this is fixture state, not a shortcut");
        string fixtureHash = Hash(fixtureFile);

        int exit = run.RunSetup(inputs.InstallerA, SetupTimeout);
        InstallerChecks.Record(
            "firstfail.linkDirectory.exit",
            exit > 0,
            $"Setup refused a directory at the shortcut path with exit {exit} (a refusal is non-zero; -1 is a timeout).");
        InstallerChecks.Record(
            "firstfail.linkDirectory.installDir",
            !Directory.Exists(run.InstallDir),
            Directory.Exists(run.InstallDir) ? "The refused first install left the install folder." : "The refused first install left no install folder.");
        InstallerChecks.Record(
            "firstfail.linkDirectory.registration",
            !run.UninstallKeyExists(),
            "A refused first install created no uninstall registration.");
        InstallerChecks.Record(
            "firstfail.linkDirectory.noLeftovers",
            !Directory.Exists(run.InstallDir + ".new") && !Directory.Exists(run.InstallDir + ".old"),
            "The refused first install left no .new or .old folder.");
        bool obstaclePreserved = Directory.Exists(blocker) && File.Exists(fixtureFile) && Hash(fixtureFile) == fixtureHash;
        InstallerChecks.Record(
            "firstfail.linkDirectory.obstaclePreserved",
            obstaclePreserved,
            obstaclePreserved ? "The directory and fixture-owned contents at the .lnk path remain byte-identical." : "The refusal changed or removed fixture-owned contents at the .lnk path.");

        Directory.Delete(blocker, recursive: true);
        _ = InstallSilently(run, inputs.InstallerA, inputs.VersionA, "firstfail.linkDirectory.rerun");
    }

    /// <summary>
    /// Installs A, holds one payload file of A open without FileShare.Delete, so B's move-out cannot rename it and B fails
    /// in the move-out. The rollback must put back every file moved out before it, and the held file must stay in place.
    /// The runner does not capture the setup log, so the rollback is proved by its end state: a failed move-out leaves
    /// <install folder>.old unless the restore walk ran, and that walk also moves the manifest back. A rerun of B must succeed
    /// once the handle is released.
    /// </summary>
    private static void RunUpgradeFailureCase(InstallerInputs inputs)
    {
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        RequireFile(inputs.InstallerA);
        RequireFile(inputs.InstallerB);

        int start = InstallerChecks.Count;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using InstallerRun run = InstallerRun.Create(config, "upfail");
            if (InstallSilently(run, inputs.InstallerA, inputs.VersionA, "upfail.a"))
            {
                Dictionary<string, string> before = HashTree(run.InstallDir);
                string heldRelative = before.Keys
                    .Where(key => !key.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                        && !key.Equals("installed-files.txt", StringComparison.OrdinalIgnoreCase)
                        && !key.Equals("LICENSE", StringComparison.OrdinalIgnoreCase)
                        && !key.Equals("THIRD-PARTY-NOTICES.txt", StringComparison.OrdinalIgnoreCase))
                    .Order(StringComparer.Ordinal)
                    .Last();
                string heldPath = Path.Combine(run.InstallDir, heldRelative);
                string heldHash = before[heldRelative];

                int exit;
                using (var held = new FileStream(heldPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    exit = run.RunSetup(inputs.InstallerB, SetupTimeout);
                }

                InstallerChecks.Record(
                    "upfail.setup.exit",
                    exit > 0,
                    $"The upgrade with a held payload file exited {exit}; a rolled back upgrade is a non-zero exit (-1 is a timeout).");
                bool heldInPlace = File.Exists(heldPath) && Hash(heldPath) == heldHash;
                InstallerChecks.Record(
                    "upfail.heldFileInPlace",
                    heldInPlace,
                    heldInPlace ? "The held payload file is still in place with its SHA-256." : "The held payload file was moved, removed, or changed.");
                InstallerChecks.Record(
                    "upfail.noLeftovers",
                    !Directory.Exists(run.InstallDir + ".new") && !Directory.Exists(run.InstallDir + ".old"),
                    "No <install folder>.new or .old stays after the upgrade rollback.");
                Dictionary<string, string> after = HashTree(run.InstallDir);
                bool manifestRestored = after.TryGetValue("installed-files.txt", out string? manifestHash)
                    && before.TryGetValue("installed-files.txt", out string? manifestBefore)
                    && manifestHash == manifestBefore
                    && !Directory.Exists(run.InstallDir + ".old");
                InstallerChecks.Record(
                    "upfail.rolledBack",
                    manifestRestored,
                    manifestRestored ? "The restore walk put the manifest of A back and left no .old folder." : "The manifest of A is not back in place, or .old remains.");
                string? exeVersion = InstallerRun.VersionOf(run.HubExe);
                InstallerChecks.Record(
                    "upfail.versionRestored",
                    exeVersion == inputs.VersionA,
                    $"Restored Hub version is '{exeVersion}', expected '{inputs.VersionA}'.");
                string? displayVersion = run.ReadUninstallValue("DisplayVersion");
                InstallerChecks.Record(
                    "upfail.displayVersion",
                    displayVersion == inputs.VersionA,
                    $"Uninstall DisplayVersion is '{displayVersion}', expected '{inputs.VersionA}'.");
                bool filesRestored = after.Count == before.Count
                    && before.All(pair => after.TryGetValue(pair.Key, out string? hash) && hash == pair.Value);
                InstallerChecks.Record(
                    "upfail.filesRestored",
                    filesRestored,
                    $"{after.Count} of {before.Count} file(s) of version A match SHA-256 after rollback.");

                _ = InstallSilently(run, inputs.InstallerB, inputs.VersionB, "upfail.rerun");
            }
        }
        catch (Exception ex)
        {
            InstallerChecks.Record("upfail.exception", false, ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            InstallerChecks.Duration("upfail", stopwatch.ElapsedMilliseconds);
        }

        AssertNoFailures(start);
    }

    /// <summary>
    /// Forces B to fail immediately after changing DisplayVersion. Rollback must restore the complete HKCU registration,
    /// including an unknown value, every previous shortcut byte, and A's payload; a failure before this point would not
    /// exercise the late rollback path. With <paramref name="plantUserFile"/>, a user file is planted in a payload subfolder
    /// of A first. The rollback cannot remove that folder, and the restore walk must still bring every file of A back.
    /// </summary>
    private static void RunUpgradeShellStateFailureCase(InstallerInputs inputs, string prefix = "latefail", bool plantUserFile = false)
    {
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        RequireFile(inputs.InstallerA);
        RequireFile(inputs.InstallerB);

        int start = InstallerChecks.Count;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using InstallerRun run = InstallerRun.Create(config, prefix);
            if (InstallSilently(run, inputs.InstallerA, inputs.VersionA, prefix + ".a"))
            {
                run.SetRollbackMarker("preserve the entire key");
                string? userFile = null;
                string userHash = string.Empty;
                if (plantUserFile)
                {
                    string subfolder = Directory.EnumerateDirectories(run.InstallDir, "*", SearchOption.AllDirectories)
                        .Order(StringComparer.Ordinal)
                        .FirstOrDefault()
                        ?? throw new InvalidOperationException("The installed version has no payload subfolder for the user file.");
                    userFile = Path.Combine(subfolder, "user.txt");
                    WriteBytes(userFile, 128);
                    userHash = Hash(userFile);
                }

                Dictionary<string, string> registrationBefore = SnapshotRegistration(run);
                Dictionary<string, string> shortcutsBefore = HashTree(run.ShortcutDir);
                Dictionary<string, string> filesBefore = HashTree(run.InstallDir);

                int exit = run.RunSetup(
                    inputs.InstallerB,
                    SetupTimeout,
                    environment: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["BWC_E2E_INSTALLER_FAIL_AFTER_DISPLAY_VERSION"] = "1",
                    });
                InstallerChecks.Record(prefix + ".setup.exit", exit > 0, $"The injected late failure exited {exit} (a refusal is non-zero; -1 is a timeout).");

                Dictionary<string, string> registrationAfter = SnapshotRegistration(run);
                bool registrationRestored = DictionaryEqual(registrationBefore, registrationAfter);
                InstallerChecks.Record(
                    prefix + ".registrationRestored",
                    registrationRestored,
                    registrationRestored ? "Every registry value and type, including RollbackMarker, matches the previous registration." : "The uninstall registration differs after rollback.");

                Dictionary<string, string> shortcutsAfter = HashTree(run.ShortcutDir);
                bool shortcutsRestored = DictionaryEqual(shortcutsBefore, shortcutsAfter);
                InstallerChecks.Record(
                    prefix + ".shortcutsRestored",
                    shortcutsRestored,
                    shortcutsRestored ? "Every previous shortcut file is byte-identical after rollback." : "The shortcut inventory or bytes differ after rollback.");

                Dictionary<string, string> filesAfter = HashTree(run.InstallDir);
                bool filesRestored = DictionaryEqual(filesBefore, filesAfter)
                    && InstallerRun.VersionOf(run.HubExe) == inputs.VersionA;
                InstallerChecks.Record(prefix + ".filesRestored", filesRestored, $"A's files and Hub version are restored ({InstallerRun.VersionOf(run.HubExe)}).");
                if (userFile is not null)
                {
                    bool userKept = File.Exists(userFile) && Hash(userFile) == userHash;
                    InstallerChecks.Record(
                        prefix + ".userFileKept",
                        userKept,
                        userKept ? "The user file in the payload subfolder is unchanged after rollback." : "The user file in the payload subfolder was removed or changed.");
                }

                InstallerChecks.Record(
                    prefix + ".noLeftovers",
                    !Directory.Exists(run.InstallDir + ".new") && !Directory.Exists(run.InstallDir + ".old"),
                    "The failed upgrade left no .new or .old folder.");

                _ = InstallSilently(run, inputs.InstallerB, inputs.VersionB, prefix + ".rerun");
            }
        }
        catch (Exception ex)
        {
            InstallerChecks.Record(prefix + ".exception", false, ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            InstallerChecks.Duration(prefix, stopwatch.ElapsedMilliseconds);
        }

        AssertNoFailures(start);
    }

    /// <summary>
    /// Holds setup A just after it acquires the target lock and before it stages files. Setup B must then reach the lock
    /// wait and leave the target, registry, and staging folders untouched until A is released. A then B must finish as
    /// two complete sequential versions, with B last.
    /// </summary>
    private static void RunConcurrentSetupCase(InstallerInputs inputs)
    {
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        RequireFile(inputs.InstallerA);
        RequireFile(inputs.InstallerB);

        int start = InstallerChecks.Count;
        var stopwatch = Stopwatch.StartNew();
        InstallerRun? run = null;
        Process? first = null;
        Process? second = null;
        Mutex? testGate = null;
        bool testGateOwned = false;
        try
        {
            run = InstallerRun.Create(config, "serialize");
            string gateName = "Local\\BWC-E2E-Installer-Gate-" + run.RunId;
            testGate = new Mutex(true, gateName, out bool gateCreated);
            testGateOwned = gateCreated;
            InstallerChecks.Record("serialize.testGateCreated", gateCreated, gateCreated ? "The test owns a unique named mutex before starting setup A." : "The unique test mutex already existed and was not acquired.");

            string enteredPath = Path.Combine(run.Root, "first-lock-held.txt");
            string waitingPath = Path.Combine(run.Root, "second-lock-waiting.txt");
            string secondEnteredPath = Path.Combine(run.Root, "second-lock-acquired.txt");
            if (gateCreated)
            {
                first = run.StartSetup(
                    inputs.InstallerA,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["BWC_E2E_INSTALLER_LOCK_ENTERED"] = enteredPath,
                    });

                bool firstOwnsLock = WaitForCondition(() => MarkerContains(enteredPath, "held"), TimeSpan.FromSeconds(30));
                InstallerChecks.Record("serialize.firstOwnsLock", firstOwnsLock, firstOwnsLock ? "Setup A holds the per-target lock before staging." : "Setup A never reached its controlled lock gate.");
                bool firstStillRunning = firstOwnsLock && first is not null && !first.HasExited;
                InstallerChecks.Record("serialize.firstStillRunning", firstStillRunning, firstStillRunning ? "Setup A still owns its controlled pre-stage run." : "Setup A exited after creating the lock marker.");
                if (firstStillRunning)
                {
                    bool firstUntouched = !Directory.Exists(run.InstallDir)
                        && !Directory.Exists(run.InstallDir + ".new")
                        && !Directory.Exists(run.InstallDir + ".old")
                        && !run.UninstallKeyExists();
                    InstallerChecks.Record("serialize.firstNoEarlyMutation", firstUntouched, firstUntouched ? "Setup A is held before creating target, staging, backup, or registration state." : "Setup A changed target state before its controlled gate was released.");

                    second = run.StartSetup(
                        inputs.InstallerB,
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["BWC_E2E_INSTALLER_LOCK_ENTERED"] = secondEnteredPath,
                            ["BWC_E2E_INSTALLER_LOCK_WAITING"] = waitingPath,
                        });
                    bool secondWaiting = WaitForCondition(() => MarkerContains(waitingPath, "waiting"), TimeSpan.FromSeconds(30));
                    if (secondWaiting)
                    {
                        _ = WaitForCondition(() => MarkerContains(secondEnteredPath, "held") || second.HasExited, TimeSpan.FromMilliseconds(500));
                    }

                    bool secondEntered = MarkerContains(secondEnteredPath, "held");
                    bool installExists = Directory.Exists(run.InstallDir);
                    bool stageExists = Directory.Exists(run.InstallDir + ".new");
                    bool backupExists = Directory.Exists(run.InstallDir + ".old");
                    bool registrationExists = run.UninstallKeyExists();
                    bool firstExited = first is null || first.HasExited;
                    bool secondBlocked = secondWaiting && !secondEntered;
                    bool noTargetMutation = !installExists && !stageExists && !backupExists && !registrationExists;
                    InstallerChecks.Record("serialize.secondWaits", secondBlocked && !second.HasExited, secondBlocked ? "Setup B reported reaching the lock wait but has not passed the acquisition gate." : "Setup B reached the wait marker and then acquired the lock before setup A released it.");
                    string mutationState = $"waiting={secondWaiting}; entered={secondEntered}; exited={second.HasExited}; firstExited={firstExited}; gateOwned={testGateOwned}; app={installExists}; new={stageExists}; old={backupExists}; registration={registrationExists}";
                    InstallerChecks.Record("serialize.noEarlyMutation", secondBlocked && noTargetMutation, secondBlocked && noTargetMutation ? "The blocked setup has not created target, staging, backup, or registration state." : "Setup B changed the target or passed the acquisition gate before setup A released it: " + mutationState + ".");
                }
            }
            else
            {
                InstallerChecks.Record("serialize.firstOwnsLock", false, "Setup A was not started because its unique test gate could not be acquired.");
                InstallerChecks.Record("serialize.firstStillRunning", false, "Setup A was not started.");
            }
        }
        catch (Exception ex)
        {
            InstallerChecks.Record("serialize.exception", false, ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            bool gateReleased = false;
            if (testGate is not null && testGateOwned)
            {
                try
                {
                    testGate.ReleaseMutex();
                    gateReleased = true;
                    testGateOwned = false;
                }
                catch (ApplicationException)
                {
                    // The test thread no longer owns the mutex, so the setup must not be left waiting on it.
                }
            }
            InstallerChecks.Record("serialize.testGateReleased", gateReleased, gateReleased ? "The test released its mutex so setup A could finish." : "The test gate was not released by its owner.");
            testGate?.Dispose();

            bool firstFinished = FinishSetup(first, SetupTimeout, out int firstExit);
            bool secondFinished = FinishSetup(second, SetupTimeout, out int secondExit);
            bool setupsSucceeded = first is not null && second is not null
                && firstFinished && secondFinished && firstExit == 0 && secondExit == 0;
            InstallerChecks.Record("serialize.setupsFinished", setupsSucceeded, $"Setup A exited {firstExit}; setup B exited {secondExit} (-1 is a timeout).");

            if (run is not null && setupsSucceeded)
            {
                bool finalB = InstallerRun.VersionOf(run.HubExe) == inputs.VersionB
                    && run.ReadUninstallValue("DisplayVersion") == inputs.VersionB;
                InstallerChecks.Record("serialize.finalVersion", finalB, $"The final Hub and registration versions are {InstallerRun.VersionOf(run.HubExe)} and {run.ReadUninstallValue("DisplayVersion")}; expected {inputs.VersionB}.");
                bool payloadMatches = InstalledPayloadMatches(run.InstallDir, inputs.PublishB);
                InstallerChecks.Record("serialize.payloadMatchesB", payloadMatches, payloadMatches ? "Every installed payload file and the complete inventory match B's published payload hashes." : "The installed payload is incomplete, mixed, or has extra files.");
                bool complete = finalB
                    && payloadMatches
                    && run.ShortcutCount() == InstallerRun.ProductShortcuts.Count
                    && !Directory.Exists(run.InstallDir + ".new")
                    && !Directory.Exists(run.InstallDir + ".old");
                InstallerChecks.Record("serialize.complete", complete, complete ? "The final payload, registration, shortcuts, and folders form one complete version." : "The final install inventory is incomplete or mixed.");
            }

            InstallerChecks.Duration("serialize", stopwatch.ElapsedMilliseconds);
            run?.Dispose();
        }

        AssertNoFailures(start);
    }

    private static Dictionary<string, string> SnapshotRegistration(InstallerRun run)
    {
        using RegistryKey key = OpenRegistrationKey(run)
            ?? throw new InvalidOperationException("The per-user uninstall registration is missing.");
        var snapshot = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in key.GetValueNames().Order(StringComparer.OrdinalIgnoreCase))
        {
            RegistryValueKind kind = key.GetValueKind(name);
            object? value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            string text = value switch
            {
                byte[] bytes => Convert.ToHexString(bytes),
                string[] strings => string.Join("\0", strings),
                null => "(null)",
                _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "(null)",
            };
            snapshot[name] = kind + ":" + text;
        }

        return snapshot;
    }

    private static bool InstalledPayloadMatches(string installDir, string publishDir)
    {
        if (!Directory.Exists(publishDir))
        {
            return false;
        }

        Dictionary<string, string> expected = HashTree(publishDir);
        Dictionary<string, string> actual = HashTree(installDir);
        string manifestPath = Path.Combine(installDir, "installed-files.txt");
        string[] expectedManifest = expected.Keys
            .Order(StringComparer.Ordinal)
            .Concat(["LICENSE", "THIRD-PARTY-NOTICES.txt"])
            .ToArray();
        if (!File.Exists(manifestPath)
            || !File.ReadAllLines(manifestPath).SequenceEqual(expectedManifest, StringComparer.Ordinal))
        {
            return false;
        }

        var expectedNames = new HashSet<string>(expected.Keys, StringComparer.OrdinalIgnoreCase)
        {
            "LICENSE",
            "THIRD-PARTY-NOTICES.txt",
            "installed-files.txt",
            InstallerRun.UninstallerName,
        };
        return actual.Count == expectedNames.Count
            && actual.Keys.All(expectedNames.Contains)
            && expected.All(pair => actual.TryGetValue(pair.Key, out string? hash) && hash == pair.Value);
    }

    private static RegistryKey? OpenRegistrationKey(InstallerRun run)
    {
        using RegistryKey currentUser = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        string path = @"Software\BWC-E2E\" + run.RunId + @"\Uninstall\BetterWindowsConfig";
        return currentUser.OpenSubKey(path, writable: false);
    }

    private static bool DictionaryEqual(Dictionary<string, string> left, Dictionary<string, string> right) =>
        left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out string? value) && value == pair.Value);

    private static bool WaitForCondition(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(25);
        }

        return condition();
    }

    private static bool MarkerContains(string path, string expected)
    {
        try
        {
            return File.Exists(path)
                && string.Equals(File.ReadAllText(path).Trim(), expected, StringComparison.Ordinal);
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static bool FinishSetup(Process? process, TimeSpan timeout, out int exitCode)
    {
        if (process is null)
        {
            exitCode = -1;
            return true;
        }

        if (!process.WaitForExit(timeout))
        {
            try
            {
                process.Kill(entireProcessTree: true);
                _ = process.WaitForExit(TimeSpan.FromSeconds(10));
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                // A setup can exit while the timeout cleanup is running.
            }

            exitCode = -1;
            return false;
        }

        exitCode = process.ExitCode;
        return true;
    }

    /// <summary>
    /// Installs A, records a nested stale file in installed-files.txt plus an unlisted user file, upgrades to B, and
    /// checks that the listed stale file and its empty parent folders are removed while the unlisted file stays.
    /// </summary>
    private static void RunUpgradeStaleFilesCase(InstallerInputs inputs)
    {
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        RequireFile(inputs.InstallerA);
        RequireFile(inputs.InstallerB);

        int start = InstallerChecks.Count;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using InstallerRun run = InstallerRun.Create(config, "upstale");
            if (InstallSilently(run, inputs.InstallerA, inputs.VersionA, "upstale.a"))
            {
                string staleRelative = @"stale-old\nested\removed.dat";
                string staleFile = Path.Combine(run.InstallDir, staleRelative);
                WriteBytes(staleFile, 128);
                string manifest = Path.Combine(run.InstallDir, "installed-files.txt");
                File.AppendAllText(manifest, staleRelative + "\r\n");

                string userFile = Path.Combine(run.InstallDir, "user-keep.txt");
                WriteBytes(userFile, 128);
                string userHash = Hash(userFile);

                if (InstallSilently(run, inputs.InstallerB, inputs.VersionB, "upstale.b"))
                {
                    InstallerChecks.Record(
                        "upstale.staleFileGone",
                        !File.Exists(staleFile),
                        File.Exists(staleFile)
                            ? "The stale file listed in the previous manifest was left behind."
                            : "The stale file listed in the previous manifest was removed.");
                    bool dirsGone = !Directory.Exists(Path.Combine(run.InstallDir, "stale-old", "nested"))
                        && !Directory.Exists(Path.Combine(run.InstallDir, "stale-old"));
                    InstallerChecks.Record(
                        "upstale.staleDirsGone",
                        dirsGone,
                        dirsGone
                            ? "Empty parent folders of the stale file were removed."
                            : "An empty parent folder of the stale file was left behind.");
                    InstallerChecks.Record(
                        "upstale.unlistedKept",
                        File.Exists(userFile) && Hash(userFile) == userHash,
                        "The unlisted file remained with the same SHA-256.");
                    InstallerChecks.Record(
                        "upstale.noLeftovers",
                        !Directory.Exists(run.InstallDir + ".new") && !Directory.Exists(run.InstallDir + ".old"),
                        "No <install folder>.new or .old stays after the upgrade.");
                }
            }
        }
        catch (Exception ex)
        {
            InstallerChecks.Record("upstale.exception", false, ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            InstallerChecks.Duration("upstale", stopwatch.ElapsedMilliseconds);
        }

        AssertNoFailures(start);
    }

    /// <summary>
    /// Templates and backups side by side. The uninstall removes every .admx and .adml, the language folder it empties, and
    /// nothing else: an unrelated file in the store and in a language folder stays (with its folders), and the backups stay
    /// byte for byte.
    /// </summary>
    private static void RunUninstallDataCase(InstallerInputs inputs)
    {
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        RequireFile(inputs.InstallerA);

        int start = InstallerChecks.Count;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using InstallerRun run = InstallerRun.Create(config, "uninstallData");
            if (InstallSilently(run, inputs.InstallerA, inputs.VersionA, "uninstallData.a"))
            {
                string dataRoot = Path.Combine(run.ProgramDataRoot, DataRootName);
                string store = Path.Combine(dataRoot, StoreName);
                string backup = Path.Combine(dataRoot, "gpedit", "backup");
                string[] templates =
                [
                    Path.Combine(store, "alpha.admx"),
                    Path.Combine(store, "BETA.ADMX"),
                    Path.Combine(store, "en-US", "alpha.adml"),
                    Path.Combine(store, "en-US", "BETA.ADML"),
                    Path.Combine(store, "de-DE", "alpha.adml"),
                ];
                string[] others =
                [
                    Path.Combine(store, "readme.txt"),
                    Path.Combine(store, "en-US", "notes.txt"),
                ];
                foreach (string path in templates.Concat(others))
                {
                    WriteBytes(path, 300);
                }

                WriteBytes(Path.Combine(backup, "2026-11-18T10-00-00", "machine", "Registry.pol"), 4096);
                WriteBytes(Path.Combine(backup, "2026-11-18T10-00-00", "user", "Registry.pol"), 777);
                WriteBytes(Path.Combine(backup, "index.json"), 64);
                Dictionary<string, string> backupsBefore = HashTree(backup);
                Dictionary<string, string> othersBefore = HashFiles(others);

                bool gone = run.Uninstall(UninstallTimeout);
                InstallerChecks.Record("uninstallData.files", gone, gone ? "The install folder is gone." : "Left: " + Leftovers(run.InstallDir));
                InstallerChecks.Record(
                    "uninstallData.templatesGone",
                    templates.All(path => !File.Exists(path)),
                    "Every .admx and .adml is removed. Still there: " + string.Join(", ", templates.Where(File.Exists).Select(path => Path.GetRelativePath(dataRoot, path))) + ".");
                InstallerChecks.Record(
                    "uninstallData.foldersEmptyOnly",
                    !Directory.Exists(Path.Combine(store, "de-DE")) && Directory.Exists(Path.Combine(store, "en-US")) && Directory.Exists(store),
                    "The language folder that held only templates is removed; the one with notes.txt and the store folder stay.");
                InstallerChecks.Record(
                    "uninstallData.othersKept",
                    HashFiles(others).OrderBy(pair => pair.Key, StringComparer.Ordinal).SequenceEqual(othersBefore.OrderBy(pair => pair.Key, StringComparer.Ordinal)),
                    "readme.txt and notes.txt are still there with the same bytes.");
                Dictionary<string, string> backupsAfter = HashTree(backup);
                InstallerChecks.Record(
                    "uninstallData.backupsKept",
                    backupsAfter.Count == backupsBefore.Count
                        && backupsBefore.All(pair => backupsAfter.TryGetValue(pair.Key, out string? hash) && hash == pair.Value),
                    $"{backupsAfter.Count} of {backupsBefore.Count} backup file(s) remain with the same SHA-256.");
            }
        }
        catch (Exception ex)
        {
            InstallerChecks.Record("uninstallData.exception", false, ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            InstallerChecks.Duration("uninstallData", stopwatch.ElapsedMilliseconds);
        }

        AssertNoFailures(start);
    }

    /// <summary>Only templates in the store: the store, the language folders, and then the empty data root all go.</summary>
    private static void RunUninstallCleanCase(InstallerInputs inputs)
    {
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        RequireFile(inputs.InstallerA);

        int start = InstallerChecks.Count;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using InstallerRun run = InstallerRun.Create(config, "uninstallClean");
            if (InstallSilently(run, inputs.InstallerA, inputs.VersionA, "uninstallClean.a"))
            {
                string dataRoot = Path.Combine(run.ProgramDataRoot, DataRootName);
                string store = Path.Combine(dataRoot, StoreName);
                WriteBytes(Path.Combine(store, "alpha.admx"), 200);
                WriteBytes(Path.Combine(store, "en-US", "alpha.adml"), 200);
                WriteBytes(Path.Combine(store, "fr-FR", "alpha.adml"), 200);

                bool gone = run.Uninstall(UninstallTimeout);
                InstallerChecks.Record("uninstallClean.files", gone, gone ? "The install folder is gone." : "Left: " + Leftovers(run.InstallDir));
                InstallerChecks.Record(
                    "uninstallClean.rootRemoved",
                    !Directory.Exists(dataRoot) && Directory.Exists(run.ProgramDataRoot),
                    Directory.Exists(dataRoot)
                        ? "The data root was left behind. Left: " + Leftovers(dataRoot)
                        : "The store, its language folders, and the empty data root are gone; the stand-in %ProgramData% folder itself is untouched.");
            }
        }
        catch (Exception ex)
        {
            InstallerChecks.Record("uninstallClean.exception", false, ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            InstallerChecks.Duration("uninstallClean", stopwatch.ElapsedMilliseconds);
        }

        AssertNoFailures(start);
    }

    /// <summary>
    /// A finished upgrade left <install folder>.old, and the cleanup marker is in the install folder (the finish step writes
    /// the marker before it removes the backup). The uninstall removes the backup together with the install folder.
    /// </summary>
    private static void RunUninstallBackupCase(InstallerInputs inputs)
    {
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        RequireFile(inputs.InstallerA);

        int start = InstallerChecks.Count;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using InstallerRun run = InstallerRun.Create(config, "uninstallBackup");
            if (InstallSilently(run, inputs.InstallerA, inputs.VersionA, "uninstallBackup.a"))
            {
                string backup = run.InstallDir + ".old";
                WriteBytes(Path.Combine(backup, "previous", "kept.dat"), 256);
                File.WriteAllText(
                    Path.Combine(run.InstallDir, "upgrade-cleanup-pending"),
                    "The upgrade finished. The backup folder can be removed.\r\n");

                bool gone = run.Uninstall(UninstallTimeout);
                InstallerChecks.Record("uninstallBackup.files", gone, gone ? "The install folder is gone." : "Left: " + Leftovers(run.InstallDir));
                bool backupRemoved = !Directory.Exists(backup);
                InstallerChecks.Record(
                    "uninstallBackup.oldRemoved",
                    backupRemoved,
                    backupRemoved ? "The backup of the finished upgrade was removed with the marker." : "The backup of the finished upgrade was left behind: " + Leftovers(backup));
            }
        }
        catch (Exception ex)
        {
            InstallerChecks.Record("uninstallBackup.exception", false, ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            InstallerChecks.Duration("uninstallBackup", stopwatch.ElapsedMilliseconds);
        }

        AssertNoFailures(start);
    }

    /// <summary>The store folder is a junction to another folder of the run: nothing behind the junction is deleted.</summary>
    private static void RunLinkedStoreCase(InstallerInputs inputs)
    {
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        RequireFile(inputs.InstallerA);

        int start = InstallerChecks.Count;
        var stopwatch = Stopwatch.StartNew();
        string? link = null;
        try
        {
            using InstallerRun run = InstallerRun.Create(config, "uninstallLinkStore");
            if (InstallSilently(run, inputs.InstallerA, inputs.VersionA, "uninstallLinkStore.a"))
            {
                string target = Path.Combine(run.Root, "linktarget");
                string[] behind = [Path.Combine(target, "x.admx"), Path.Combine(target, "en-US", "x.adml"), Path.Combine(target, "keep.txt")];
                foreach (string path in behind)
                {
                    WriteBytes(path, 150);
                }

                string dataRoot = Path.Combine(run.ProgramDataRoot, DataRootName);
                Directory.CreateDirectory(dataRoot);
                link = Path.Combine(dataRoot, StoreName);
                CreateJunction(link, target);
                Dictionary<string, string> before = HashTree(target);

                bool gone = run.Uninstall(UninstallTimeout);
                InstallerChecks.Record("uninstallLinkStore.files", gone, gone ? "The install folder is gone." : "Left: " + Leftovers(run.InstallDir));
                Dictionary<string, string> after = HashTree(target);
                InstallerChecks.Record(
                    "uninstallLinkStore.targetUntouched",
                    after.Count == before.Count && before.All(pair => after.TryGetValue(pair.Key, out string? hash) && hash == pair.Value),
                    $"{after.Count} of {before.Count} file(s) behind the junction remain with the same SHA-256.");
                InstallerChecks.Record(
                    "uninstallLinkStore.linkKept",
                    IsJunction(link),
                    "The store folder is still the junction.");
            }
        }
        catch (Exception ex)
        {
            InstallerChecks.Record("uninstallLinkStore.exception", false, ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            RemoveLink(link);
            InstallerChecks.Duration("uninstallLinkStore", stopwatch.ElapsedMilliseconds);
        }

        AssertNoFailures(start);
    }

    /// <summary>
    /// A language folder is a junction. The whole step is skipped (installer.md M64), so the plain .admx also stays.
    /// </summary>
    private static void RunLinkedLanguageCase(InstallerInputs inputs)
    {
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        RequireFile(inputs.InstallerA);

        int start = InstallerChecks.Count;
        var stopwatch = Stopwatch.StartNew();
        string? link = null;
        try
        {
            using InstallerRun run = InstallerRun.Create(config, "uninstallLinkLang");
            if (InstallSilently(run, inputs.InstallerA, inputs.VersionA, "uninstallLinkLang.a"))
            {
                string target = Path.Combine(run.Root, "langtarget");
                string behind = Path.Combine(target, "a.adml");
                WriteBytes(behind, 150);
                string store = Path.Combine(run.ProgramDataRoot, DataRootName, StoreName);
                string plain = Path.Combine(store, "a.admx");
                WriteBytes(plain, 150);
                link = Path.Combine(store, "en-US");
                CreateJunction(link, target);
                string plainHash = Hash(plain);
                string behindHash = Hash(behind);

                bool gone = run.Uninstall(UninstallTimeout);
                InstallerChecks.Record("uninstallLinkLang.files", gone, gone ? "The install folder is gone." : "Left: " + Leftovers(run.InstallDir));
                InstallerChecks.Record(
                    "uninstallLinkLang.skipped",
                    File.Exists(plain) && Hash(plain) == plainHash && File.Exists(behind) && Hash(behind) == behindHash && IsJunction(link),
                    "With a junction as a language folder, a.admx in the store, the junction, and a.adml behind it all stay unchanged.");
            }
        }
        catch (Exception ex)
        {
            InstallerChecks.Record("uninstallLinkLang.exception", false, ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            RemoveLink(link);
            InstallerChecks.Duration("uninstallLinkLang", stopwatch.ElapsedMilliseconds);
        }

        AssertNoFailures(start);
    }

    /// <summary>The real %ProgramData%\BetterWindowsConfig. Only read, to show an uninstall without the seam skips it.
    /// </summary>
    private static string RealProgramDataRoot() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), DataRootName);

    /// <summary>Names, sizes, and write times of everything below a folder, as one text. Read only.</summary>
    private static string ListFolder(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return "(absent)";
        }

        return string.Join(
            "\n",
            Directory.EnumerateFileSystemEntries(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(path =>
                {
                    var info = new FileInfo(path);
                    return Path.GetRelativePath(folder, path) + "|" + (info.Attributes.HasFlag(FileAttributes.Directory) ? "dir" : info.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)) + "|" + info.LastWriteTimeUtc.Ticks;
                }));
    }

    private static void WriteBytes(string path, int length)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, RandomNumberGenerator.GetBytes(length));
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static Dictionary<string, string> HashFiles(IEnumerable<string> paths) =>
        paths.Where(File.Exists).ToDictionary(path => path, Hash, StringComparer.OrdinalIgnoreCase);

    /// <summary>SHA-256 of every file below a folder, by relative path.</summary>
    private static Dictionary<string, string> HashTree(string folder) =>
        Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .ToDictionary(path => Path.GetRelativePath(folder, path), Hash, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Makes a junction with mklink /J, which needs no elevation.</summary>
    private static void CreateJunction(string link, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            Arguments = "/c mklink /J \"" + link + "\" \"" + target + "\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using Process process = Process.Start(info) ?? throw new InvalidOperationException("cmd.exe did not start.");
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0 || !IsJunction(link))
        {
            throw new InvalidOperationException("mklink /J failed (" + process.ExitCode + "): " + output.Trim());
        }
    }

    private static bool IsJunction(string path) =>
        Directory.Exists(path) && new DirectoryInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint);

    /// <summary>Removes a junction as a link (no recursion), so the run's own recursive delete never meets it.</summary>
    private static void RemoveLink(string? link)
    {
        if (link is null || !Directory.Exists(link) || !IsJunction(link))
        {
            return;
        }

        try
        {
            Directory.Delete(link, recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            InstallerChecks.Record("cleanup.link", false, "The junction could not be removed: " + link + " (" + ex.Message + ")");
        }
    }
}
