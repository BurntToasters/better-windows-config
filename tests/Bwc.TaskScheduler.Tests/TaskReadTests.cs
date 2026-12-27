using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.TaskScheduler.Tests;

/// <summary>Reads of the engine against the real Task Scheduler (taskschd-engine.md, A and B20 to B22).</summary>
[TestClass]
[DoNotParallelize]
public sealed class TaskReadTests
{
    private const int PathNotFound = unchecked((int)0x80070003);

    // A1, A3
    [TestMethod]
    public void Folders_AreTheFoldersOfWindows()
    {
        dynamic service = RealTasks.Connect();
        var expected = new List<string>();
        Walk(service.GetFolder(@"\"));

        TaskFolderRecord root = new TaskManager().GetFolders();
        var actual = new List<string>();
        Collect(root);

        CollectionAssert.AreEquivalent(expected, actual);
        Assert.AreEqual(@"\", root.Path);
        Assert.IsGreaterThan(20, actual.Count, "Windows has many folders of its own");

        void Walk(dynamic folder)
        {
            expected.Add((string)folder.Path);
            foreach (dynamic child in folder.GetFolders(0))
            {
                Walk(child);
            }
        }

        void Collect(TaskFolderRecord folder)
        {
            Assert.AreEqual(0, folder.ErrorCode, folder.Path);
            actual.Add(folder.Path);
            foreach (TaskFolderRecord child in folder.Folders)
            {
                Collect(child);
            }
        }
    }

    // A2, A4, A10, A11, A13
    [TestMethod]
    public void Tasks_HaveTheValuesOfWindows()
    {
        using RealTasks tasks = RealTasks.Create();
        string timer = $"<TimeTrigger><StartBoundary>{RealTasks.FarStart}</StartBoundary></TimeTrigger>";
        tasks.Add("ready", RealTasks.Xml(timer));
        tasks.Add("disabled", RealTasks.Xml(timer, settings: "<Enabled>false</Enabled>"));
        tasks.Add("hidden", RealTasks.Xml(settings: "<Hidden>true</Hidden>"));
        tasks.Add("ran", RealTasks.Xml());
        tasks.AddFolder("below");
        tasks.Add(@"below\other", RealTasks.Xml());
        DateTime before = DateTime.Now.AddSeconds(-2);
        tasks.Run("ran");
        Assert.IsTrue(RealTasks.WaitUntil(() => (int)tasks.Get("ran").LastTaskResult == RealTasks.FileNotFound), "the task has its own result");

        Dictionary<string, TaskRecord> read = new TaskManager().GetTasks(tasks.Folder).ToDictionary(task => task.Name);

        CollectionAssert.AreEquivalent(new[] { "ready", "disabled", "hidden", "ran" }, read.Keys.ToArray(), "hidden tasks are listed, tasks of a child folder are not");
        foreach (TaskRecord record in read.Values)
        {
            Assert.AreEqual((string)tasks.Get(record.Name).Xml, record.Xml, record.Name);
            Assert.AreEqual(tasks.Full(record.Name), record.Path);
            Assert.AreEqual(0, record.ErrorCode);
        }

        Assert.AreEqual(TaskRunState.Ready, read["ready"].State);
        Assert.AreEqual(new DateTime(2099, 1, 1, 8, 0, 0), read["ready"].NextRun, "the local time of the trigger");
        Assert.IsNull(read["ready"].LastRun, "never ran");
        Assert.AreEqual(TaskRunState.Disabled, read["disabled"].State);
        Assert.IsFalse(read["disabled"].IsEnabled);
        Assert.AreEqual((DateTime)tasks.Get("disabled").NextRunTime, read["disabled"].NextRun, "Windows names the next time of a disabled task too");
        Assert.IsTrue(read["hidden"].IsHidden);
        Assert.IsFalse(read["ready"].IsHidden);
        Assert.AreEqual(RealTasks.FileNotFound, read["ran"].LastResult);
        Assert.IsTrue(read["ran"].LastRun >= before && read["ran"].LastRun <= DateTime.Now, $"last run {read["ran"].LastRun}, now {DateTime.Now}");
        Assert.AreEqual(read["ran"], new TaskManager().GetTask(tasks.Full("ran")));
    }

    // A1
    [TestMethod]
    public void MissingTaskAndFolder_KeepTheCodeOfWindows()
    {
        var manager = new TaskManager();
        TaskSchedulerException folder = Assert.ThrowsExactly<TaskSchedulerException>(() => manager.GetTasks(@"\BwcE2E-does-not-exist"));
        TaskSchedulerException task = Assert.ThrowsExactly<TaskSchedulerException>(() => manager.GetTask(@"\BwcE2E-does-not-exist"));

        Assert.IsTrue(folder.ErrorCode is RealTasks.FileNotFound or PathNotFound, $"0x{folder.ErrorCode:X8}");
        Assert.IsTrue(task.ErrorCode is RealTasks.FileNotFound or PathNotFound, $"0x{task.ErrorCode:X8}");
    }

    // A5
    [TestMethod]
    public void EveryNameOfThisComputer_IsTheLocalConnection()
    {
        foreach (string? name in new[] { null, "", " ", ".", "localhost", "127.0.0.1", "::1", "[::1]", Environment.MachineName, Environment.MachineName.ToLowerInvariant(), @"\\" + Environment.MachineName })
        {
            var manager = new TaskManager(name);
            Assert.IsFalse(manager.IsRemote, name);
            Assert.IsNull(manager.ComputerName, name);
            Assert.AreEqual(@"\", manager.GetFolders().Path, name);
        }
    }

    // A5, A6
    [TestMethod]
    public void OtherNames_AreCheckedBeforeTheConnection()
    {
        foreach (string name in new[] { @"a\b", "a/b", "a b", "a\0b", "a;b", new string('a', 256) })
        {
            Assert.ThrowsExactly<ArgumentException>(() => new TaskManager(name), name);
        }

        var remote = new TaskManager("bwc-no-such-computer.invalid");
        Assert.IsTrue(remote.IsRemote);
        TaskSchedulerException error = Assert.ThrowsExactly<TaskSchedulerException>(() => remote.GetFolders());
        Assert.AreEqual("Connect", error.Operation);
        Assert.AreNotEqual(0, error.ErrorCode);
    }

    // A14
    [TestMethod]
    public void CancelledRead_ReturnsNothing()
    {
        var manager = new TaskManager();
        var cancelled = new CancellationToken(canceled: true);

        Assert.ThrowsExactly<OperationCanceledException>(() => manager.GetFolders(cancelled));
        Assert.ThrowsExactly<OperationCanceledException>(() => manager.GetTasks(@"\", cancelled));
        Assert.ThrowsExactly<OperationCanceledException>(() => manager.GetRunningTasks(cancelled));
    }

    // A15
    [TestMethod]
    public void RunningTask_IsListedWithItsInstance()
    {
        using RealTasks tasks = RealTasks.Create();
        tasks.Add("long", RealTasks.Xml(actions: RealTasks.Wait));
        tasks.Run("long");
        var manager = new TaskManager();
        RunningTaskRecord? Find() => manager.GetRunningTasks().SingleOrDefault(task => task.Path == tasks.Full("long"));
        Assert.IsTrue(RealTasks.WaitUntil(() => Find()?.State == TaskRunState.Running), "the instance is listed");

        RunningTaskRecord running = Find()!;
        Assert.AreEqual("long", running.Name);
        Assert.AreNotEqual(Guid.Empty, running.InstanceId);
        Assert.AreEqual(TaskRunState.Running, manager.GetTask(tasks.Full("long")).State);
        Assert.IsTrue(running.Started > DateTime.Now.AddMinutes(-1) && running.Started <= DateTime.Now, $"started {running.Started}");

        tasks.Stop("long");
        Assert.IsTrue(RealTasks.WaitUntil(() => Find() is null), "the instance is gone after its end");
    }

    // B1, B20, B22; verification 2 of the contract
    [TestMethod]
    public void EveryTaskOfThisComputer_IsReadAndStaysIdentical()
    {
        var manager = new TaskManager();
        dynamic service = RealTasks.Connect();
        int tasks = 0;
        int references = 0;
        int unresolved = 0;
        Check(manager.GetFolders());

        Assert.IsGreaterThan(50, tasks);
        Assert.IsGreaterThan(50, references, "tasks of Windows use resource texts");
        Assert.IsLessThan(references / 2, unresolved, "most references have a text");

        void Check(TaskFolderRecord folder)
        {
            foreach (TaskRecord record in manager.GetTasks(folder.Path).Where(task => task.ErrorCode == 0))
            {
                tasks++;
                TaskDocument document = TaskDocument.Parse(record.Xml);
                _ = document.Triggers.Select(trigger => (trigger.IsEnabled, trigger.Start, trigger.End, trigger.TimeLimit, trigger.Repetition)).ToArray();
                _ = document.Actions.ToArray();
                dynamic info = service.GetFolder(@"\").GetTask(record.Path).Definition.RegistrationInfo;
                Assert.AreEqual((string?)info.Author ?? "", document.Registration.AuthorText, record.Path);
                Assert.AreEqual((string?)info.Description ?? "", document.Registration.DescriptionText, record.Path);
                foreach (var (raw, text) in new[] { (document.Registration.Author, document.Registration.AuthorText), (document.Registration.Description, document.Registration.DescriptionText) })
                {
                    if (raw.StartsWith("$(@", StringComparison.Ordinal))
                    {
                        references++;
                        unresolved += raw == text ? 1 : 0;
                    }
                }

                Assert.IsFalse(document.IsChanged, record.Path);
                Assert.AreEqual(record.Xml, document.ToXml(), record.Path);
            }

            foreach (TaskFolderRecord child in folder.Folders)
            {
                Check(child);
            }
        }
    }

    // B22
    [TestMethod]
    public void ResourceTexts_AreReadOnlyFromDrivesOfThisComputer()
    {
        string good = "$(@%SystemRoot%\\System32\\taskschd.dll,-1)";
        foreach (string text in new[]
        {
            "$(@\\\\127.0.0.1\\C$\\Windows\\System32\\defragsvc.dll,-801)",
            "$(@//127.0.0.1/C$/Windows/System32/defragsvc.dll,-801)",
            "$(@\\\\?\\C:\\Windows\\System32\\defragsvc.dll,-801)",
            "$(@\\\\.\\pipe\\x,-801)",
            "$(@defragsvc.dll,-801)",
            "$(@..\\defragsvc.dll,-801)",
            "$(@C:defragsvc.dll,-801)",
            "$(@%SystemRoot%\\System32\\defragsvc.dll,-99999)",
            "$(@%SystemRoot%\\System32\\no-such-file.dll,-1)",
            "$(@%SystemRoot%\\System32\\defragsvc.dll,801)",
            "text $(@%SystemRoot%\\System32\\defragsvc.dll,-801)",
            "$(@,-801)",
            "",
        })
        {
            Assert.AreEqual(text, ResourceText.Resolve(text), text);
        }

        Assert.AreEqual("Microsoft Corporation", ResourceText.Resolve("$(@%systemroot%\\system32\\defragsvc.dll,-801)"));
        _ = ResourceText.Resolve(good);
    }
}
