using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32.SafeHandles;

namespace Bwc.Core.Tests;

/// <summary>
/// Drives the elevated code path of Log and SettingsStore without an elevated process, through the internal
/// "as if elevated" entry points. Failure modes: docs/failure-modes/core.md, "Elevated data folder and links".
/// </summary>
[TestClass]
public sealed class ElevatedDataTests
{
    private const string Tool = "elev-test";
    private const int ErrorUntrustedMountPointHResult = unchecked((int)0x800701C0);
    private const string JunctionTraversalUnavailableMessage =
        "Windows refused traversal of the test junction with ERROR_UNTRUSTED_MOUNT_POINT (448); no relocated folder can be opened, so this retarget scenario is inconclusive.";

    [TestCleanup]
    public void Cleanup()
    {
        Log.Shutdown();
        SafeDataFolder.ReleaseAll();
    }

    [TestMethod]
    public void JunctionOnTheDataPathGivesNoFileLogAndLeavesTheTargetUntouched()
    {
        using var temp = new TempDirectory();
        string root = Path.Combine(temp.Path, "root");
        string target = Path.Combine(temp.Path, "target");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(target);
        string toolDir = Path.Combine(root, Tool);
        string junction = LinkTools.CreateJunction(toolDir, target);
        try
        {
            Log.InitializeAs(Tool, new LogOptions { Directory = Path.Combine(toolDir, "logs") }, elevated: true, root);
            Log.Info("must not reach the target");

            Assert.IsNull(Log.CurrentFile, "no file log may be selected through a junction.");
            Assert.AreEqual(0, Directory.GetFileSystemEntries(target).Length, "the junction target must stay empty.");
        }
        finally
        {
            LinkTools.RemoveJunction(junction);
        }
    }

    [TestMethod]
    public void JunctionOnTheDataRootGivesNoFileLog()
    {
        using var temp = new TempDirectory();
        string target = Path.Combine(temp.Path, "target");
        Directory.CreateDirectory(target);
        string root = LinkTools.CreateJunction(Path.Combine(temp.Path, "root"), target);
        try
        {
            Log.InitializeAs(Tool, new LogOptions { Directory = Path.Combine(root, Tool, "logs") }, elevated: true, root);
            Log.Info("must not reach the target");

            Assert.IsNull(Log.CurrentFile);
            Assert.AreEqual(0, Directory.GetFileSystemEntries(target).Length);
        }
        finally
        {
            LinkTools.RemoveJunction(root);
        }
    }

    [TestMethod]
    public void JunctionOnTheDataPathKeepsSettingsInMemoryOnly()
    {
        using var temp = new TempDirectory();
        string root = Path.Combine(temp.Path, "root");
        string target = Path.Combine(temp.Path, "target");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(target);
        string planted = Path.Combine(target, "settings.json");
        File.WriteAllText(planted, "{ not json");
        string toolDir = Path.Combine(root, Tool);
        string junction = LinkTools.CreateJunction(toolDir, target);
        try
        {
            var store = NewStore(Path.Combine(toolDir, "settings.json"), root);

            TestSettings loaded = store.Load();
            Assert.IsNull(loaded.Name, "load must return defaults, not read through the junction.");

            store.Save(new TestSettings { Name = "kept", Count = 7 });
            TestSettings again = store.Load();
            Assert.AreEqual("kept", again.Name, "the saved values must be kept in memory.");
            Assert.AreEqual(7, again.Count);

            Assert.AreEqual("{ not json", File.ReadAllText(planted), "the target file must not change.");
            Assert.AreEqual(1, Directory.GetFileSystemEntries(target).Length, "nothing may be created, moved, or deleted in the target.");
        }
        finally
        {
            LinkTools.RemoveJunction(junction);
        }
    }

    [TestMethod]
    public void ToolFolderHeldByTheLogCannotBeRenamedOrReplaced()
    {
        using var temp = new TempDirectory();
        string root = Path.Combine(temp.Path, "root");
        string toolDir = Path.Combine(root, Tool);
        Log.InitializeAs(Tool, new LogOptions { Directory = Path.Combine(toolDir, "logs") }, elevated: true, root);
        Assert.IsNotNull(Log.CurrentFile, "a plain folder must be usable.");

        string moved = Path.Combine(root, Tool + "-moved");
        Assert.ThrowsExactly<IOException>(() => Directory.Move(toolDir, moved));
        Assert.IsFalse(Directory.Exists(moved), "the held tool folder must not be renamed.");
    }

    [TestMethod]
    public void LogFilePreCreatedAsHardLinkIsNotAppendedTo()
    {
        using var temp = new TempDirectory();
        string root = Path.Combine(temp.Path, "root");
        string logs = Path.Combine(root, Tool, "logs");
        Directory.CreateDirectory(logs);
        string victim = Path.Combine(temp.Path, "victim.txt");
        File.WriteAllText(victim, "original");
        string daily = Path.Combine(
            logs,
            "log-" + DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".txt");
        LinkTools.CreateHardLink(daily, victim);

        Log.InitializeAs(Tool, new LogOptions { Directory = logs }, elevated: true, root);
        Log.Info("must not be appended");

        Assert.IsNull(Log.CurrentFile, "a hard linked log file must not be selected.");
        Assert.AreEqual("original", File.ReadAllText(victim), "the hard link target must stay unchanged.");
    }

    [TestMethod]
    public void LogFilePreCreatedAsSymlinkIsNotAppendedTo()
    {
        using var temp = new TempDirectory();
        string root = Path.Combine(temp.Path, "root");
        string logs = Path.Combine(root, Tool, "logs");
        Directory.CreateDirectory(logs);
        string victim = Path.Combine(temp.Path, "victim.txt");
        File.WriteAllText(victim, "original");
        string daily = Path.Combine(
            logs,
            "log-" + DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".txt");
        try
        {
            File.CreateSymbolicLink(daily, victim);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Inconclusive("Symlinks cannot be created here: " + ex.Message);
            return;
        }

        Log.InitializeAs(Tool, new LogOptions { Directory = logs }, elevated: true, root);
        Log.Info("must not be appended");

        Assert.IsNull(Log.CurrentFile);
        Assert.AreEqual("original", File.ReadAllText(victim));
    }

    [TestMethod]
    public void ExpiredHardLinkedLogIsNotDeleted()
    {
        using var temp = new TempDirectory();
        string root = Path.Combine(temp.Path, "root");
        string logs = Path.Combine(root, Tool, "logs");
        Directory.CreateDirectory(logs);
        string victim = Path.Combine(temp.Path, "victim.txt");
        File.WriteAllText(victim, "original");
        string old = Path.Combine(logs, "log-20200101.txt");
        LinkTools.CreateHardLink(old, victim);
        File.SetLastWriteTimeUtc(victim, DateTime.UtcNow.AddDays(-30));
        string expiredPlain = Path.Combine(logs, "log-20200102.txt");
        File.WriteAllText(expiredPlain, "old");
        File.SetLastWriteTimeUtc(expiredPlain, DateTime.UtcNow.AddDays(-30));

        Log.InitializeAs(Tool, new LogOptions { Directory = logs }, elevated: true, root);

        Assert.IsTrue(File.Exists(old), "a hard linked log must not be deleted by retention.");
        Assert.IsFalse(File.Exists(expiredPlain), "a plain expired log is still deleted through a checked handle.");
        Assert.IsNotNull(Log.CurrentFile, "the plain daily file is still usable.");
    }

    [TestMethod]
    public void PlainFolderLogsAndRollsParts()
    {
        using var temp = new TempDirectory();
        string root = Path.Combine(temp.Path, "root");
        string logs = Path.Combine(root, Tool, "logs");

        Log.InitializeAs(Tool, new LogOptions { Directory = logs, MaxFileBytes = 200 }, elevated: true, root);
        for (int i = 0; i < 6; i++)
        {
            Log.Info("entry number " + i.ToString(CultureInfo.InvariantCulture) + " with some padding text");
        }

        Log.Shutdown();
        string[] files = Directory.GetFiles(logs, "log-*.txt");
        Assert.IsTrue(files.Length > 1, "the log must roll to part files.");
        string all = string.Concat(files.Select(File.ReadAllText));
        Assert.IsTrue(all.Contains("entry number 5", StringComparison.Ordinal), "the last entry must be written.");
    }

    [TestMethod]
    public void LaterElevatedStartContinuesTheNewestPartOfTheDay()
    {
        using var temp = new TempDirectory();
        string root = Path.Combine(temp.Path, "root");
        string logs = Path.Combine(root, Tool, "logs");
        var options = new LogOptions { Directory = logs, MaxFileBytes = 2000, MaxFilesPerDay = 10 };

        LogStarts.AssertStartsShareParts(logs, () => Log.InitializeAs(Tool, options, elevated: true, root));
    }

    [TestMethod]
    public void TwoElevatedWritersOfOneFileLoseNoEntry()
    {
        using var temp = new TempDirectory();
        string logs = Path.Combine(temp.Path, "root", Tool, "logs");
        SeparateLog[] writers = [new("one"), new("two")];
        SeparateLog.AssertNoEntryIsLost(logs, writers, writer => writer.Initialize(logs, Path.Combine(temp.Path, "root")));
    }

    [TestMethod]
    public void MemoryOnlySaveReturnsFalse()
    {
        using var temp = new TempDirectory();
        string root = Path.Combine(temp.Path, "root");
        string target = Path.Combine(temp.Path, "target");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(target);
        string toolDir = Path.Combine(root, Tool);
        string junction = LinkTools.CreateJunction(toolDir, target);
        try
        {
            var store = NewStore(Path.Combine(toolDir, "settings.json"), root);
            Assert.IsFalse(store.Save(new TestSettings { Name = "kept" }), "values that live in memory only are not saved.");
            Assert.IsFalse(store.Save(new TestSettings { Name = "kept" }), "a later save in memory is not saved either.");
            Assert.AreEqual("kept", store.Load().Name, "the values must stay usable in this process.");
        }
        finally
        {
            LinkTools.RemoveJunction(junction);
        }
    }

    [TestMethod]
    public void ElevatedSaveAfterAFailedLoadIsRefused()
    {
        using var temp = new TempDirectory();
        string root = Path.Combine(temp.Path, "root");
        string settings = Path.Combine(root, Tool, "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
        File.WriteAllText(settings, "{\"Name\":\"user\",\"Count\":1}");
        var store = NewStore(settings, root);
        using (new FileStream(settings, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsExactly<IOException>(() => { _ = store.Load(); });
        }

        Assert.IsFalse(store.Save(new TestSettings { Name = "choice" }), "a refused save must not report success.");
        Assert.AreEqual("user", store.Load().Name, "the user's file must be unchanged.");
        Assert.IsTrue(store.Save(new TestSettings { Name = "choice" }), "a save that wrote the file must report success.");
        Assert.AreEqual("choice", store.Load().Name);
    }

    [TestMethod]
    public void HeldFolderTurnedIntoAMountPointWritesNothingInTheTarget()
    {
        using var temp = new TempDirectory();
        string root = Path.Combine(temp.Path, "root");
        string toolDir = Path.Combine(root, Tool);
        string target = Path.Combine(temp.Path, "target");
        Directory.CreateDirectory(Path.Combine(target, "logs"));
        string planted = Path.Combine(target, "settings.json");
        File.WriteAllText(planted, "target settings");
        string[] before = Entries(target);

        // Hold the empty tool folder, then set a mount point on it in place, as a non-elevated process of the user can.
        SafeDataFolder? folder = SafeDataFolder.Acquire(root, toolDir, create: true, out _);
        Assert.IsNotNull(folder);
        Assert.IsTrue(LinkTools.TrySetMountPoint(toolDir, target, out int error), "the mount point was not set, error " + error);
        try
        {
            _ = folder.EnsureFile("ensured.txt");
            _ = folder.Append("log-20200101.txt", System.Text.Encoding.UTF8.GetBytes("appended"));
            _ = folder.Delete("settings.json");
            SafeDataFolder? child = SafeDataFolder.Acquire(root, Path.Combine(toolDir, "made"), create: true, out _);
            _ = child?.Append("log-20200101.txt", System.Text.Encoding.UTF8.GetBytes("appended"));

            var store = NewStore(Path.Combine(toolDir, "settings.json"), root);
            try
            {
                _ = store.Save(new TestSettings { Name = "choice" });
            }
            catch (IOException)
            {
                // A save that the changed folder refuses is a failed save. It must only not reach the target.
            }

            CollectionAssert.AreEqual(before, Entries(target), "nothing may be created or deleted in the target of the mount point.");
            Assert.AreEqual("target settings", File.ReadAllText(planted), "a file in the target must not change.");
        }
        finally
        {
            SafeDataFolder.ReleaseAll();
            Assert.IsTrue(LinkTools.RemoveMountPoint(toolDir), "the test mount point must be removed before the sandbox is deleted.");
        }
    }

    private static string[] Entries(string folder) =>
        [.. Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(folder, path))
            .Order(StringComparer.Ordinal)];

    [TestMethod]
    public void ProfileRelocatedByJunctionAboveTheRootStillWorks()
    {
        using var temp = new TempDirectory();
        string real = Path.Combine(temp.Path, "real");
        Directory.CreateDirectory(real);
        string link = LinkTools.CreateJunction(Path.Combine(temp.Path, "profile"), real);
        try
        {
            bool traversalAllowed = ProbeJunctionTraversal(temp.Path, link, real);
            string root = Path.Combine(link, "root");
            string logs = Path.Combine(root, Tool, "logs");
            Log.InitializeAs(Tool, new LogOptions { Directory = logs }, elevated: true, root);
            Log.Info("through a relocated profile");

            if (!traversalAllowed)
            {
                Assert.IsNull(Log.CurrentFile, "logging must fail closed when Windows refuses the profile junction.");
                Assert.AreEqual(
                    0,
                    Directory.GetFileSystemEntries(real).Length,
                    "the profile target must stay empty when the relocation cannot be opened.");
                return;
            }

            Assert.IsNotNull(Log.CurrentFile, "a junction above the data root is a legitimate relocation.");
            Log.Shutdown();
            Assert.IsTrue(
                File.ReadAllText(Path.Combine(real, "root", Tool, "logs", Path.GetFileName(Log.CurrentFile!)))
                    .Contains("through a relocated profile", StringComparison.Ordinal));
        }
        finally
        {
            Log.Shutdown();
            SafeDataFolder.ReleaseAll();
            RemoveJunctionInside(temp.Path, link, real);
        }
    }

    [TestMethod]
    public void RetargetedAncestorJunction_DoesNotRedirectFileCreatesOrAppend()
    {
        using var temp = new TempDirectory();
        string realProfile = Path.Combine(temp.Path, "real-profile");
        string redirectedProfile = Path.Combine(temp.Path, "redirected-profile");
        string redirectedTool = Path.Combine(redirectedProfile, "root", Tool);
        Directory.CreateDirectory(realProfile);
        Directory.CreateDirectory(redirectedTool);
        string sentinel = Path.Combine(redirectedTool, "sentinel.txt");
        File.WriteAllText(sentinel, "redirect target");
        string[] before = Directory.GetFileSystemEntries(redirectedTool)
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)
            .ToArray()!;

        string link = Path.Combine(temp.Path, "profile");
        string root = Path.Combine(link, "root");
        string toolDir = Path.Combine(root, Tool);
        string realTool = Path.Combine(realProfile, "root", Tool);
        try
        {
            AssertPathInside(temp.Path, realProfile);
            AssertPathInside(temp.Path, redirectedProfile);
            LinkTools.CreateJunction(link, realProfile);
            if (!ProbeJunctionTraversal(temp.Path, link, realProfile))
            {
                Assert.Inconclusive(JunctionTraversalUnavailableMessage);
            }

            SafeDataFolder? folder = SafeDataFolder.Acquire(root, toolDir, create: true, out FolderAccess access);
            Assert.IsNotNull(folder, "the initial relocated profile path should be held.");
            Assert.AreEqual(FolderAccess.Ok, access);
            Assert.AreEqual(Path.GetFullPath(realTool), Path.GetFullPath(folder.FinalPath));

            RetargetJunctionInside(temp.Path, link, realProfile, redirectedProfile);

            bool ensured = folder.EnsureFile("ensured.txt");
            bool appended = folder.Append("appended.txt", System.Text.Encoding.UTF8.GetBytes("held folder"));
            string[] after = Directory.GetFileSystemEntries(redirectedTool)
                .Select(Path.GetFileName)
                .Order(StringComparer.Ordinal)
                .ToArray()!;

            CollectionAssert.AreEqual(before, after, "file creation and append must not create entries in the redirected target.");
            Assert.AreEqual("redirect target", File.ReadAllText(sentinel));
            Assert.IsTrue(ensured, "file creation continues in the original held folder.");
            Assert.IsTrue(appended, "append continues in the original held folder.");
            Assert.IsTrue(File.Exists(Path.Combine(realTool, "ensured.txt")));
            Assert.AreEqual("held folder", File.ReadAllText(Path.Combine(realTool, "appended.txt")));
        }
        finally
        {
            SafeDataFolder.ReleaseAll();
            RemoveJunctionInside(temp.Path, link, realProfile, redirectedProfile);
        }
    }

    [TestMethod]
    public void RetargetedAncestorJunction_EnumerationUsesTheOriginalHeldFolder()
    {
        using var temp = new TempDirectory();
        string realProfile = Path.Combine(temp.Path, "real-profile");
        string redirectedProfile = Path.Combine(temp.Path, "redirected-profile");
        string realTool = Path.Combine(realProfile, "root", Tool);
        string redirectedTool = Path.Combine(redirectedProfile, "root", Tool);
        Directory.CreateDirectory(realTool);
        Directory.CreateDirectory(redirectedTool);
        File.WriteAllText(Path.Combine(realTool, "held.txt"), "held");
        string sentinel = Path.Combine(redirectedTool, "redirected.txt");
        File.WriteAllText(sentinel, "redirected");
        string[] before = Directory.GetFileSystemEntries(redirectedTool)
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)
            .ToArray()!;

        string link = Path.Combine(temp.Path, "profile");
        string root = Path.Combine(link, "root");
        string toolDir = Path.Combine(root, Tool);
        try
        {
            AssertPathInside(temp.Path, realProfile);
            AssertPathInside(temp.Path, redirectedProfile);
            LinkTools.CreateJunction(link, realProfile);
            if (!ProbeJunctionTraversal(temp.Path, link, realProfile))
            {
                Assert.Inconclusive(JunctionTraversalUnavailableMessage);
            }

            SafeDataFolder? folder = SafeDataFolder.Acquire(root, toolDir, create: true, out FolderAccess access);
            Assert.IsNotNull(folder, "the initial relocated profile path should be held.");
            Assert.AreEqual(FolderAccess.Ok, access);
            RetargetJunctionInside(temp.Path, link, realProfile, redirectedProfile);

            string[] names = folder.Names("*.txt").Order(StringComparer.Ordinal).ToArray();
            string[] after = Directory.GetFileSystemEntries(redirectedTool)
                .Select(Path.GetFileName)
                .Order(StringComparer.Ordinal)
                .ToArray()!;

            CollectionAssert.AreEqual(new[] { "held.txt" }, names, "enumeration must stay in the original held folder.");
            CollectionAssert.AreEqual(before, after, "enumeration must not change the redirected target.");
            Assert.AreEqual("redirected", File.ReadAllText(sentinel));
        }
        finally
        {
            SafeDataFolder.ReleaseAll();
            RemoveJunctionInside(temp.Path, link, realProfile, redirectedProfile);
        }
    }

    [TestMethod]
    public void RetargetedAncestorJunction_ChildCreationStaysInTheOriginalHeldFolder()
    {
        using var temp = new TempDirectory();
        string realProfile = Path.Combine(temp.Path, "real-profile");
        string redirectedProfile = Path.Combine(temp.Path, "redirected-profile");
        string redirectedTool = Path.Combine(redirectedProfile, "root", Tool);
        Directory.CreateDirectory(realProfile);
        Directory.CreateDirectory(redirectedTool);
        string sentinel = Path.Combine(redirectedTool, "sentinel.txt");
        File.WriteAllText(sentinel, "redirect target");
        string[] before = Directory.GetFileSystemEntries(redirectedTool)
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)
            .ToArray()!;

        string link = Path.Combine(temp.Path, "profile");
        string root = Path.Combine(link, "root");
        string toolDir = Path.Combine(root, Tool);
        string childPath = Path.Combine(toolDir, "child");
        string realChild = Path.Combine(realProfile, "root", Tool, "child");
        try
        {
            AssertPathInside(temp.Path, realProfile);
            AssertPathInside(temp.Path, redirectedProfile);
            LinkTools.CreateJunction(link, realProfile);
            if (!ProbeJunctionTraversal(temp.Path, link, realProfile))
            {
                Assert.Inconclusive(JunctionTraversalUnavailableMessage);
            }

            SafeDataFolder? folder = SafeDataFolder.Acquire(root, toolDir, create: true, out FolderAccess access);
            Assert.IsNotNull(folder, "the initial relocated profile path should be held.");
            Assert.AreEqual(FolderAccess.Ok, access);
            RetargetJunctionInside(temp.Path, link, realProfile, redirectedProfile);

            SafeDataFolder? child = SafeDataFolder.Acquire(root, childPath, create: true, out FolderAccess childAccess);
            string[] after = Directory.GetFileSystemEntries(redirectedTool)
                .Select(Path.GetFileName)
                .Order(StringComparer.Ordinal)
                .ToArray()!;

            CollectionAssert.AreEqual(before, after, "child creation must not touch the redirected target.");
            Assert.AreEqual(FolderAccess.Ok, childAccess);
            Assert.IsNotNull(child, "child creation continues in the original held folder.");
            Assert.AreEqual(Path.GetFullPath(childPath), Path.GetFullPath(child.Path), "the public path keeps the requested identity.");
            Assert.AreEqual(Path.GetFullPath(realChild), Path.GetFullPath(child.FinalPath));
            Assert.IsTrue(Directory.Exists(realChild));
            Assert.AreEqual("redirect target", File.ReadAllText(sentinel));
        }
        finally
        {
            SafeDataFolder.ReleaseAll();
            RemoveJunctionInside(temp.Path, link, realProfile, redirectedProfile);
        }
    }

    [TestMethod]
    public void LogDirectoryOutsideTheDataRootIsRefused()
    {
        using var temp = new TempDirectory();
        string root = Path.Combine(temp.Path, "root");
        string elsewhere = Path.Combine(temp.Path, "elsewhere");
        Directory.CreateDirectory(root);

        Log.InitializeAs(Tool, new LogOptions { Directory = elsewhere }, elevated: true, root);
        Log.Info("nowhere");

        Assert.IsNull(Log.CurrentFile);
        Assert.IsFalse(Directory.Exists(elsewhere), "nothing may be created outside the data root.");
    }

    [TestMethod]
    public void SettingsFileAsHardLinkIsNeverReadWrittenOrMoved()
    {
        using var temp = new TempDirectory();
        string root = Path.Combine(temp.Path, "root");
        string toolDir = Path.Combine(root, Tool);
        Directory.CreateDirectory(toolDir);
        string victim = Path.Combine(temp.Path, "victim.json");
        File.WriteAllText(victim, "{ not json");
        string settings = Path.Combine(toolDir, "settings.json");
        LinkTools.CreateHardLink(settings, victim);

        var store = NewStore(settings, root);
        Assert.IsNull(store.Load().Name, "a hard linked settings file must load as defaults.");
        store.Save(new TestSettings { Name = "memory", Count = 1 });
        Assert.AreEqual("memory", store.Load().Name);

        Assert.AreEqual("{ not json", File.ReadAllText(victim), "the other name of the file must not change.");
        Assert.AreEqual("{ not json", File.ReadAllText(settings), "the linked settings file must not change.");
        Assert.AreEqual(0, Directory.GetFiles(toolDir, "*.bad-*").Length, "a linked file must not be moved aside.");
        Assert.AreEqual(0, Directory.GetFiles(toolDir, "*.tmp-*").Length);
    }

    [TestMethod]
    public void SettingsFileAsSymlinkIsNeverReadWrittenOrMoved()
    {
        using var temp = new TempDirectory();
        string root = Path.Combine(temp.Path, "root");
        string toolDir = Path.Combine(root, Tool);
        Directory.CreateDirectory(toolDir);
        string victim = Path.Combine(temp.Path, "victim.json");
        File.WriteAllText(victim, "{ \"Name\": \"victim\" }");
        string settings = Path.Combine(toolDir, "settings.json");
        try
        {
            File.CreateSymbolicLink(settings, victim);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Inconclusive("Symlinks cannot be created here: " + ex.Message);
            return;
        }

        var store = NewStore(settings, root);
        Assert.IsNull(store.Load().Name, "a symlinked settings file must not be read.");
        store.Save(new TestSettings { Name = "memory" });

        Assert.AreEqual("{ \"Name\": \"victim\" }", File.ReadAllText(victim));
        Assert.AreEqual(0, Directory.GetFiles(toolDir, "*.tmp-*").Length);
    }

    [TestMethod]
    public void PlainFolderSettingsRoundTripAndMoveCorruptFileThroughHandles()
    {
        using var temp = new TempDirectory();
        string root = Path.Combine(temp.Path, "root");
        string settings = Path.Combine(root, Tool, "settings.json");
        var store = NewStore(settings, root);

        Assert.IsNull(store.Load().Name, "a missing file loads as defaults.");
        Assert.IsFalse(Directory.Exists(Path.GetDirectoryName(settings)), "load must not create folders.");

        store.Save(new TestSettings { Name = "disk", Count = 4 });
        store.Save(new TestSettings { Name = "disk2", Count = 5 });
        Assert.AreEqual("disk2", NewStore(settings, root).Load().Name);
        Assert.AreEqual(0, Directory.GetFiles(Path.GetDirectoryName(settings)!, "*.tmp-*").Length);

        File.WriteAllText(settings, "{ not json");
        Assert.IsNull(NewStore(settings, root).Load().Name);
        Assert.AreEqual(1, Directory.GetFiles(Path.GetDirectoryName(settings)!, "settings.json.bad-*").Length);
        Assert.IsFalse(File.Exists(settings));
    }

    [TestMethod]
    public void ElevatedKeepsOnlyNewestFiveBadFiles()
    {
        using var temp = new TempDirectory();
        string root = Path.Combine(temp.Path, "root");
        string toolDir = Path.Combine(root, Tool);
        string settings = Path.Combine(toolDir, "settings.json");
        Directory.CreateDirectory(toolDir);
        SeedBadFiles(settings);

        File.WriteAllText(settings, "{ not json");
        Assert.IsNull(NewStore(settings, root).Load().Name);

        AssertNewestFiveKept(toolDir);
    }

    [TestMethod]
    public void UnelevatedKeepsOnlyNewestFiveBadFiles()
    {
        using var temp = new TempDirectory();
        string settings = Path.Combine(temp.Path, "settings.json");
        SeedBadFiles(settings);

        File.WriteAllText(settings, "{ not json");
        var store = new SettingsStore<TestSettings>(settings, TestSettingsContext.Default.TestSettings);
        Assert.IsNull(store.Load().Name);

        AssertNewestFiveKept(temp.Path);
    }

    [TestMethod]
    public void FiveOrFewerBadFilesAreAllKept()
    {
        using var temp = new TempDirectory();
        string settings = Path.Combine(temp.Path, "settings.json");
        for (int day = 1; day <= 3; day++)
        {
            File.WriteAllText(settings + ".bad-2025010" + day.ToString(CultureInfo.InvariantCulture) + "T000000Z", "x");
        }

        File.WriteAllText(settings, "{ not json");
        var store = new SettingsStore<TestSettings>(settings, TestSettingsContext.Default.TestSettings);
        _ = store.Load();

        Assert.AreEqual(4, Directory.GetFiles(temp.Path, "settings.json.bad-*").Length);
    }

    private static void SeedBadFiles(string settings)
    {
        for (int day = 1; day <= 8; day++)
        {
            File.WriteAllText(settings + ".bad-2025010" + day.ToString(CultureInfo.InvariantCulture) + "T000000Z", "x");
        }

        File.WriteAllText(settings + ".bad-20250109T000000Z-1", "x");
        File.WriteAllText(settings + ".bad-notes", "keep");
        File.WriteAllText(settings + ".bad-20250101T000000Z.keep", "keep");
        File.WriteAllText(settings + ".tmp-abc", "keep");
    }

    private static void AssertNewestFiveKept(string folder)
    {
        string[] exact = Directory.GetFiles(folder, "settings.json.bad-*")
            .Select(Path.GetFileName)
            .Where(name => System.Text.RegularExpressions.Regex.IsMatch(
                name!,
                @"^settings\.json\.bad-\d{8}T\d{6}Z(-\d+)?$"))
            .Order(StringComparer.Ordinal)
            .ToArray()!;
        Assert.AreEqual(5, exact.Length, "only the newest 5 .bad-* files may remain: " + string.Join(", ", exact));
        CollectionAssert.AreEqual(
            new[]
            {
                "settings.json.bad-20250106T000000Z",
                "settings.json.bad-20250107T000000Z",
                "settings.json.bad-20250108T000000Z",
                "settings.json.bad-20250109T000000Z-1",
            },
            exact.Take(4).ToArray());
        Assert.IsTrue(
            exact[4].StartsWith(
                "settings.json.bad-" + DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
                StringComparison.Ordinal),
            "the newest copy is the one just created: " + exact[4]);
        Assert.IsTrue(File.Exists(Path.Combine(folder, "settings.json.bad-notes")), "a look-alike name must be left alone.");
        Assert.IsTrue(File.Exists(Path.Combine(folder, "settings.json.bad-20250101T000000Z.keep")));
        Assert.IsTrue(File.Exists(Path.Combine(folder, "settings.json.tmp-abc")));
    }

    private static bool ProbeJunctionTraversal(string sandbox, string link, string expectedTarget)
    {
        GetVerifiedJunctionTarget(sandbox, link, false, expectedTarget);
        try
        {
            _ = Directory.GetFileSystemEntries(link);
            return true;
        }
        catch (IOException ex) when (ex.HResult == ErrorUntrustedMountPointHResult)
        {
            return false;
        }
    }

    private static void RetargetJunctionInside(string sandbox, string link, string currentTarget, string target)
    {
        RemoveJunctionInside(sandbox, link, currentTarget);
        LinkTools.CreateJunction(link, target);
        GetVerifiedJunctionTarget(sandbox, link, false, target);
    }

    private static void RemoveJunctionInside(string sandbox, string link, params string[] expectedTargets)
    {
        if (GetVerifiedJunctionTarget(sandbox, link, true, expectedTargets) is not null)
        {
            Directory.Delete(link, recursive: false);
        }
    }

    private static FileSystemInfo? GetVerifiedJunctionTarget(
        string sandbox,
        string link,
        bool allowMissing,
        params string[] expectedTargets)
    {
        AssertPathInside(sandbox, link);
        Assert.IsTrue(expectedTargets.Length > 0, "the test junction must have an expected sandbox target.");
        foreach (string expectedTarget in expectedTargets)
        {
            AssertPathInside(sandbox, expectedTarget);
        }

        FileSystemInfo? target;
        try
        {
            target = new DirectoryInfo(link).ResolveLinkTarget(returnFinalTarget: false);
        }
        catch (IOException ex) when (
            allowMissing && (ex is FileNotFoundException || ex is DirectoryNotFoundException))
        {
            return null;
        }

        if (target is null && allowMissing)
        {
            try
            {
                _ = File.GetAttributes(link);
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
        }

        Assert.IsNotNull(target, "the test junction must resolve to a target.");
        AssertPathInside(sandbox, target.FullName);
        string actual = Path.GetFullPath(target.FullName);
        Assert.IsTrue(
            expectedTargets.Any(expected => string.Equals(
                actual,
                Path.GetFullPath(expected),
                StringComparison.OrdinalIgnoreCase)),
            "the test junction must point directly to its expected sandbox target: " + actual);

        FileAttributes attributes = File.GetAttributes(actual);
        Assert.IsTrue(
            (attributes & FileAttributes.Directory) != 0,
            "the expected junction target must be a directory.");
        Assert.IsFalse(
            (attributes & FileAttributes.ReparsePoint) != 0,
            "the expected junction target must be an ordinary directory, not another reparse point.");
        return target;
    }

    private static void AssertPathInside(string sandbox, string path)
    {
        string root = Path.GetFullPath(sandbox).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string candidate = Path.GetFullPath(path);
        Assert.IsTrue(
            candidate.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            "target must stay inside the test sandbox: " + candidate);
    }

    private static SettingsStore<TestSettings> NewStore(string path, string root)
    {
        return new SettingsStore<TestSettings>(
            path,
            TestSettingsContext.Default.TestSettings,
            elevated: true,
            root);
    }
}

/// <summary>Creates and removes junctions and hard links for tests. Links are removed themselves, never recursed.</summary>
internal static class LinkTools
{
    public static string CreateJunction(string link, string target)
    {
        RunMklink("/J", link, target);
        return link;
    }

    public static void RemoveJunction(string link)
    {
        // Removing a junction with a non-recursive delete removes only the link, not the target.
        if (Directory.Exists(link))
        {
            Directory.Delete(link, recursive: false);
        }
    }

    /// <summary>
    /// Sets a mount point on an existing empty folder, without removing the folder. The handle asks only for
    /// FILE_WRITE_ATTRIBUTES, so another process that holds the folder does not stop it.
    /// </summary>
    public static bool TrySetMountPoint(string folder, string target, out int error)
    {
        byte[] substitute = System.Text.Encoding.Unicode.GetBytes(@"\??\" + target);
        byte[] print = System.Text.Encoding.Unicode.GetBytes(target);
        using var data = new MemoryStream();
        using (var writer = new BinaryWriter(data, System.Text.Encoding.Unicode, leaveOpen: true))
        {
            // REPARSE_DATA_BUFFER with a MountPointReparseBuffer: tag, data length, reserved, then both names.
            writer.Write(ReparseTagMountPoint);
            writer.Write((ushort)(8 + substitute.Length + 2 + print.Length + 2));
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((ushort)substitute.Length);
            writer.Write((ushort)(substitute.Length + 2));
            writer.Write((ushort)print.Length);
            writer.Write(substitute);
            writer.Write((ushort)0);
            writer.Write(print);
            writer.Write((ushort)0);
        }

        return ReparseControl(folder, SetReparsePoint, data.ToArray(), out error);
    }

    /// <summary>Removes the mount point from a folder and keeps the folder. Never enters the target.</summary>
    public static bool RemoveMountPoint(string folder)
    {
        byte[] header = new byte[8];
        BitConverter.GetBytes(ReparseTagMountPoint).CopyTo(header, 0);
        return ReparseControl(folder, DeleteReparsePoint, header, out _);
    }

    private const uint ReparseTagMountPoint = 0xA0000003;
    private const uint SetReparsePoint = 0x000900A4;
    private const uint DeleteReparsePoint = 0x000900AC;

    private static bool ReparseControl(string folder, uint code, byte[] data, out int error)
    {
        const uint writeAttributes = 0x100;
        const uint shareAll = 7;
        const uint openExisting = 3;
        const uint backupSemanticsAndOpenReparsePoint = 0x02200000;
        using SafeFileHandle handle = CreateFileW(
            folder, writeAttributes, shareAll, IntPtr.Zero, openExisting, backupSemanticsAndOpenReparsePoint, IntPtr.Zero);
        error = Marshal.GetLastWin32Error();
        if (handle.IsInvalid)
        {
            return false;
        }

        bool ok = DeviceIoControl(handle, code, data, data.Length, IntPtr.Zero, 0, out _, IntPtr.Zero);
        error = ok ? 0 : Marshal.GetLastWin32Error();
        return ok;
    }

#pragma warning disable SYSLIB1054 // DllImport keeps these two test signatures plain.
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFileW(
        string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device, uint code, byte[] input, int inputLength, IntPtr output, int outputLength, out int returned, IntPtr overlapped);
#pragma warning restore SYSLIB1054

    public static void CreateHardLink(string link, string existing)
    {
        RunMklink("/H", link, existing);
    }

    private static void RunMklink(string kind, string link, string target)
    {
        var info = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        info.Arguments = "/c mklink " + kind + " \"" + link + "\" \"" + target + "\"";
        using Process process = Process.Start(info)!;
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.AreEqual(0, process.ExitCode, "mklink failed: " + output);
    }
}
