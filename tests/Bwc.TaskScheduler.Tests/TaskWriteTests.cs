using System.Security.Principal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.TaskScheduler.Tests;

/// <summary>Changes on real tasks in an own folder (docs/failure-modes/taskschd-engine.md, C to E).</summary>
[TestClass]
public sealed class TaskWriteTests
{
    private const int AccessDenied = unchecked((int)0x80070005);
    private const int NotFound = unchecked((int)0x80070002);
    private const int AlreadyExists = unchecked((int)0x800700B7);
    private const int InvalidName = unchecked((int)0x8007007B);
    private const int DirectoryNotEmpty = unchecked((int)0x80070091);
    private const int TaskDisabled = unchecked((int)0x80041326);
    private const int NotOnDemand = unchecked((int)0x80041328);
    private const string Once = "<TimeTrigger><StartBoundary>2099-01-01T08:00:00</StartBoundary></TimeTrigger>";

    // C2, C3, C4, C12
    [TestMethod]
    public void Create_MakesOnlyANewTaskInAFolderThatExists()
    {
        using RealTasks tasks = RealTasks.Create();
        TaskManager manager = Open(tasks);
        TaskWriteResult made = manager.Create(tasks.Folder, "New task", NewTask());
        Assert.AreEqual(tasks.Full("New task"), made.Task.Path);
        Assert.IsEmpty(made.Differences, string.Join("; ", made.Differences));
        Assert.AreEqual("me", (string)tasks.Get("New task").Definition.RegistrationInfo.Author);

        AssertCode(AlreadyExists, () => manager.Create(tasks.Folder, "new TASK", NewTask()));
        AssertCode(NotFound, () => manager.Create(tasks.Full("No folder"), "x", NewTask()));
        Assert.AreEqual(0, (int)tasks.Service.GetFolder(tasks.Folder).GetFolders(0).Count);
        tasks.Delete("New task");
        AssertCode(NotFound, () => manager.Save(made.Task.Path, made.Task.Xml, Edited(made.Task.Xml)));
        AssertCode(NotFound, () => manager.GetTask(made.Task.Path));
    }

    // D9
    [TestMethod]
    public void Names_ThatAreNotValidAreRefusedBeforeTheCall()
    {
        using RealTasks tasks = RealTasks.Create();
        TaskManager manager = Open(tasks);
        foreach (string name in new[] { "", " ", ".", "..", "a\\b", "a/b", "a:b", "a*b", "a?b", "a\"b", "a<b", "a>b", "a|b", "a\nb", new string('x', 255) })
        {
            AssertCode(InvalidName, () => manager.Create(tasks.Folder, name, NewTask()), name);
            AssertCode(InvalidName, () => manager.CreateFolder(tasks.Folder, name), name);
        }

        foreach (string name in new[] { "it's & [ok] {1}; $%^", "ends with a space ", "ünï 日本 \U0001F552" })
        {
            Assert.AreEqual(tasks.Full(name), manager.Create(tasks.Folder, name, NewTask()).Task.Path);
        }
    }

    // C1, C5, C10, C13
    [TestMethod]
    public void Save_ChangesOneFieldAndRefusesAnOldState()
    {
        using RealTasks tasks = RealTasks.Create();
        TaskManager manager = Open(tasks);
        tasks.Add("task", RealTasks.Xml(Once, info: "<Description>first</Description>"));
        TaskRecord before = manager.GetTask(tasks.Full("task"));

        // Without an edit nothing is written, so the task keeps the time of its file.
        TaskWriteResult same = manager.Save(before.Path, before.Xml, TaskDocument.Parse(before.Xml));
        Assert.AreEqual(before.Xml, same.Task.Xml);

        TaskWriteResult saved = manager.Save(before.Path, before.Xml, Edited(before.Xml));
        Assert.IsEmpty(saved.Differences, string.Join("; ", saved.Differences));
        Assert.AreEqual("second", TaskDocument.Parse(saved.Task.Xml).Registration.Description);
        TaskDocument undone = TaskDocument.Parse(saved.Task.Xml);
        undone.Registration.SetDescription("first");
        Assert.IsEmpty(TaskComparison.Compare(before.Xml, undone.ToXml()));

        TaskConflictException conflict = Assert.ThrowsExactly<TaskConflictException>(() => manager.Save(before.Path, before.Xml, Edited(before.Xml)));
        Assert.AreEqual(saved.Task.Xml, conflict.Current.Xml);
        Assert.AreEqual(saved.Task.Xml, manager.GetTask(before.Path).Xml);
    }

    // C13
    [TestMethod]
    public void Save_FromTwoThreadsLetsOnlyOneWin()
    {
        using RealTasks tasks = RealTasks.Create();
        TaskManager manager = Open(tasks);
        tasks.Add("task", RealTasks.Xml(Once));
        TaskRecord before = manager.GetTask(tasks.Full("task"));
        int saved = 0;
        int refused = 0;
        Parallel.For(0, 8, index =>
        {
            TaskDocument document = TaskDocument.Parse(before.Xml);
            document.Registration.SetDescription("writer " + index);
            try
            {
                _ = manager.Save(before.Path, before.Xml, document);
                _ = Interlocked.Increment(ref saved);
            }
            catch (TaskConflictException)
            {
                _ = Interlocked.Increment(ref refused);
            }
        });
        Assert.AreEqual(1, saved);
        Assert.AreEqual(7, refused);
    }

    // C5, C6, B8, B12
    [TestMethod]
    public void Save_OfEveryKindOfTriggerComesBackWithoutADifference()
    {
        // Windows refuses an event trigger for a log that the user cannot read.
        EventLogAccess.Require("System");
        using RealTasks tasks = RealTasks.Create();
        TaskManager manager = Open(tasks);
        TaskTime start = TaskTime.FromLocal(new DateTime(2099, 5, 6, 7, 8, 9));
        string me = WindowsIdentity.GetCurrent().Name;
        TaskTrigger[] triggers =
        [
            new TimeTrigger(start) { RandomDelay = TaskDuration.Parse("PT30M") },
            new TimeTrigger(TaskTime.FromLocalSynchronized(new DateTime(2099, 5, 6, 7, 8, 9))),
            new CalendarTrigger(start, new DailySchedule(3)),
            new CalendarTrigger(start, new WeeklySchedule(2, TaskWeekdays.Monday | TaskWeekdays.Friday)),
            new CalendarTrigger(start, new MonthlySchedule(TaskMonths.All, [1, 15], true)),
            new CalendarTrigger(start, new MonthlyWeekdaySchedule(TaskMonths.January, TaskWeeks.Second | TaskWeeks.Last, TaskWeekdays.Sunday)),
            new EventTrigger(new BasicEventFilter("System", "it's & <x>", 7).ToSubscription()) { Delay = TaskDuration.Parse("PT15M") },
            new IdleTrigger(),
            new RegistrationTrigger(),
            new LogonTrigger { UserId = me, Delay = TaskDuration.Parse("PT1M") },
            new SessionTrigger(TaskSessionChange.SessionLock) { UserId = me },
        ];
        foreach (TaskTrigger trigger in triggers)
        {
            ((KnownTrigger)trigger).Apply(trigger.Options with
            {
                IsEnabled = false,
                End = TaskTime.FromLocal(new DateTime(2100, 1, 1)),
                TimeLimit = TaskDuration.Parse("PT30M"),
                Repetition = new TaskRepetition(TaskDuration.Parse("PT5M"), TaskDuration.Parse("P1D"), true),
            });
        }

        TaskDocument document = NewTask();
        document.Registration.SetDescription("  a line\r\nand & <another>  ");
        document.Settings.TimeLimit = TaskDuration.Parse("PT90M");
        document.Settings.SetRestart(TaskDuration.Parse("PT1M"), 3);
        document.Settings.DeleteExpiredAfter = TaskDuration.Parse("PT0S");
        foreach (TaskTrigger trigger in triggers)
        {
            document.AddTrigger(trigger);
        }

        TaskWriteResult made = manager.Create(tasks.Folder, "all", document);
        Assert.IsEmpty(made.Differences, string.Join("; ", made.Differences));
        TaskDocument stored = TaskDocument.Parse(made.Task.Xml);
        Assert.HasCount(triggers.Length, stored.Triggers);

        // Windows drops the state of a trigger that is on.
        foreach (TaskTrigger trigger in stored.Triggers)
        {
            ((KnownTrigger)trigger).Apply(trigger.Options with { IsEnabled = true });
        }

        TaskWriteResult enabled = manager.Save(tasks.Full("all"), made.Task.Xml, stored);
        Assert.IsEmpty(enabled.Differences, string.Join("; ", enabled.Differences));
        Assert.IsTrue(TaskDocument.Parse(enabled.Task.Xml).Triggers.All(trigger => trigger.IsEnabled));
    }

    // C6
    [TestMethod]
    [DataRow("1.2")]
    [DataRow("1.3")]
    [DataRow("1.4")]
    [DataRow("1.5")]
    [DataRow("1.6")]
    public void Create_WithEveryVersionComesBackWithoutADifference(string version)
    {
        using RealTasks tasks = RealTasks.Create();
        TaskDocument document = NewTask();
        document.Version = version;
        TaskWriteResult made = Open(tasks).Create(tasks.Folder, "task", document);
        Assert.IsEmpty(made.Differences, string.Join("; ", made.Differences));
        Assert.AreEqual(version, TaskDocument.Parse(made.Task.Xml).Version);
    }

    // C15
    [TestMethod]
    public void Create_OfATaskThatIsGoneAtOnceIsNoFailure()
    {
        using RealTasks tasks = RealTasks.Create();
        TaskManager manager = Open(tasks);
        TaskDocument document = NewTask();
        var past = new TimeTrigger(TaskTime.FromLocal(new DateTime(2020, 1, 1)));
        past.Apply(past.Options with { Start = past.Start, End = TaskTime.FromLocal(new DateTime(2020, 1, 2)) });
        document.AddTrigger(past);
        document.Settings.DeleteExpiredAfter = TaskDuration.Parse("PT0S");
        TaskWriteResult made = manager.Create(tasks.Folder, "expired", document);
        Assert.AreEqual(NotFound, made.Task.ErrorCode);
        Assert.AreEqual("expired", made.Task.Name);
        Assert.IsEmpty(made.Differences);
        AssertCode(NotFound, () => manager.GetTask(tasks.Full("expired")));

        // Windows keeps a rest that no list shows, and the folder of the test could not be deleted.
        tasks.Delete("expired");
    }

    // C5, C6
    [TestMethod]
    public void Comparison_KnowsOnlyTheNamedChanges()
    {
        string sent = RealTasks.Xml(Once, info: "<Description>text\r\n</Description>", settings: "<ExecutionTimeLimit>PT90M</ExecutionTimeLimit><Hidden>false</Hidden>");
        foreach (string same in new[]
        {
            sent.Replace("<RegistrationInfo>", "<RegistrationInfo><URI>\\x</URI>", StringComparison.Ordinal),
            sent.Replace("text\r\n", " text", StringComparison.Ordinal),
            sent.Replace("PT90M", "PT1H30M", StringComparison.Ordinal),
            sent.Replace("<ExecutionTimeLimit>PT90M</ExecutionTimeLimit><Hidden>false</Hidden>", "<Hidden>false</Hidden><ExecutionTimeLimit>PT90M</ExecutionTimeLimit>", StringComparison.Ordinal),
            "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" + sent,
            sent.Replace("<Hidden>false</Hidden>", "", StringComparison.Ordinal),
            sent.Replace("<Hidden>false</Hidden>", "<Hidden>false</Hidden><WakeToRun>false</WakeToRun>", StringComparison.Ordinal),
            sent.Replace("</TimeTrigger>", "<Enabled>true</Enabled></TimeTrigger>", StringComparison.Ordinal),
        })
        {
            Assert.IsEmpty(TaskComparison.Compare(sent, same), same);
        }

        foreach ((string old, string now) in new[]
        {
            ("PT90M", "PT91M"),
            ("text", "Text"),
            ("<Hidden>false</Hidden>", "<Hidden>true</Hidden>"),
            ("<ExecutionTimeLimit>PT90M</ExecutionTimeLimit>", ""),
            ("2099-01-01T08:00:00", "2099-01-01T09:00:00"),
            (Once, Once + Once),
            ("<Triggers>", "<Triggers><BootTrigger />"),
            ("InteractiveToken", "S4U"),
            ("</TimeTrigger>", "<Enabled>false</Enabled></TimeTrigger>"),
        })
        {
            Assert.IsNotEmpty(TaskComparison.Compare(sent, sent.Replace(old, now, StringComparison.Ordinal)), $"{old} against {now}");
        }

        TaskDifference difference = TaskComparison.Compare(sent, sent.Replace("PT90M", "PT2H", StringComparison.Ordinal)).Single();
        Assert.AreEqual("Settings/ExecutionTimeLimit", difference.Element);
        Assert.AreEqual("PT90M", difference.Sent);
        Assert.AreEqual("PT2H", difference.Stored);
        const string Local = "2099-01-01T08:00:00+01:00";
        const string Zulu = "2099-01-01T07:00:00Z";
        Assert.IsEmpty(TaskComparison.Compare(sent.Replace("2099-01-01T08:00:00", Local, StringComparison.Ordinal), sent.Replace("2099-01-01T08:00:00", Zulu, StringComparison.Ordinal)));
    }

    // C7
    [TestMethod]
    public void Validate_NamesTheWrongElementAndWritesNothing()
    {
        using RealTasks tasks = RealTasks.Create();
        TaskManager manager = Open(tasks);
        manager.Validate(tasks.Full("checked"), NewTask());
        TaskDocument wrong = TaskDocument.Parse(RealTasks.Xml(Once, settings: "<Priority>77</Priority>"));
        TaskSchedulerException error = Assert.ThrowsExactly<TaskSchedulerException>(() => manager.Validate(tasks.Full("checked"), wrong));
        Assert.AreEqual("Priority", error.Element);
        Assert.AreEqual("77", error.Value);
        error = Assert.ThrowsExactly<TaskSchedulerException>(() => manager.Create(tasks.Folder, "checked", wrong));
        Assert.AreEqual("Priority", error.Element);
        AssertCode(NotFound, () => manager.GetTask(tasks.Full("checked")));
    }

    // C11, D2
    [TestMethod]
    public void SetEnabled_ChangesOnlyTheState()
    {
        using RealTasks tasks = RealTasks.Create();
        TaskManager manager = Open(tasks);
        tasks.Add("task", RealTasks.Xml(Once));
        string path = tasks.Full("task");
        Assert.IsFalse(manager.SetEnabled(path, false).IsEnabled);
        Assert.AreEqual(TaskRunState.Disabled, manager.GetTask(path).State);
        AssertCode(TaskDisabled, () => manager.Run(path));
        Assert.IsTrue(manager.SetEnabled(path, true).IsEnabled);
        AssertCode(NotFound, () => manager.SetEnabled(tasks.Full("gone"), true));
        tasks.Add("refuses", RealTasks.Xml(settings: "<AllowStartOnDemand>false</AllowStartOnDemand>"));
        AssertCode(NotOnDemand, () => manager.Run(tasks.Full("refuses")));
    }

    // D1, D3, D4, D6
    [TestMethod]
    public void Commands_ReportWhatReallyHappened()
    {
        using RealTasks tasks = RealTasks.Create();
        TaskManager manager = Open(tasks);
        tasks.Add("one", RealTasks.Xml(actions: RealTasks.Wait));
        tasks.Add("many", RealTasks.Xml(actions: RealTasks.Wait, settings: "<MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy>"));
        string one = tasks.Full("one");
        string many = tasks.Full("many");

        Assert.IsTrue(manager.Run(one), "The first start makes an instance.");
        Assert.IsFalse(manager.Run(one), "The second start makes none.");
        Assert.IsTrue(manager.Stop(one), "The task ended.");
        Assert.AreEqual(TaskRunState.Ready, manager.GetTask(one).State);
        Assert.IsTrue(manager.Stop(one), "A task that does not run is ended.");

        Assert.IsTrue(manager.Run(many));
        Assert.IsTrue(manager.Run(many));
        RunningTaskRecord[] running = [.. manager.GetRunningTasks().Where(task => task.Path == many)];
        Assert.HasCount(2, running);
        Assert.IsTrue(manager.StopInstance(running[0].InstanceId));
        Assert.AreEqual(running[1].InstanceId, manager.GetRunningTasks().Single(task => task.Path == many).InstanceId);
        Assert.IsTrue(manager.StopInstance(running[0].InstanceId), "An instance that ended before gives no error.");
        Assert.IsTrue(manager.Delete(many), "The task was running.");
        AssertCode(NotFound, () => manager.GetTask(many));
        Assert.IsFalse(manager.Delete(one));
    }

    // D7, D8
    [TestMethod]
    public void Folders_AreDeletedOnlyWhenEmptyAndNeverTheRoot()
    {
        using RealTasks tasks = RealTasks.Create();
        TaskManager manager = Open(tasks);
        manager.CreateFolder(tasks.Folder, "Outer");
        manager.CreateFolder(tasks.Full("Outer"), "Inner");
        AssertCode(AlreadyExists, () => manager.CreateFolder(tasks.Folder, "OUTER"));
        AssertCode(DirectoryNotEmpty, () => manager.DeleteFolder(tasks.Full("Outer")));
        manager.DeleteFolder(tasks.Full(@"Outer\Inner"));
        _ = manager.Create(tasks.Full("Outer"), "task", NewTask());
        AssertCode(DirectoryNotEmpty, () => manager.DeleteFolder(tasks.Full("Outer")));
        _ = manager.Delete(tasks.Full(@"Outer\task"));
        manager.DeleteFolder(tasks.Full("Outer"));
        _ = Assert.ThrowsExactly<ArgumentException>(() => manager.DeleteFolder(@"\"));
    }

    // C3
    [TestMethod]
    public void Replace_OverwritesAfterAConfirmedImport()
    {
        using RealTasks tasks = RealTasks.Create();
        TaskManager manager = Open(tasks);
        tasks.Add("task", RealTasks.Xml(Once, info: "<Description>old</Description>"));
        TaskWriteResult replaced = manager.Replace(tasks.Full("task"), NewTask());
        Assert.AreEqual(string.Empty, TaskDocument.Parse(replaced.Task.Xml).Registration.Description);
        Assert.IsEmpty(replaced.Differences);
    }

    // E1, E2, E4, E8
    [TestMethod]
    public void Policy_IsAskedBeforeEveryChange()
    {
        using RealTasks tasks = RealTasks.Create();
        tasks.Add("task", RealTasks.Xml(Once));
        string path = tasks.Full("task");
        var policy = new RecordingPolicy();
        var manager = new TaskManager(writePolicy: policy);
        TaskRecord before = manager.GetTask(path);
        using var credential = new TaskCredential("someone", "secret".ToCharArray());
        (TaskWriteOperation Operation, Action Call)[] calls =
        [
            (TaskWriteOperation.Create, () => manager.Create(tasks.Folder, "x", NewTask(), credential)),
            (TaskWriteOperation.Replace, () => manager.Replace(path, NewTask())),
            (TaskWriteOperation.Save, () => manager.Save(path, before.Xml, Edited(before.Xml))),
            (TaskWriteOperation.Validate, () => manager.Validate(path, NewTask())),
            (TaskWriteOperation.SetEnabled, () => manager.SetEnabled(path, false)),
            (TaskWriteOperation.Run, () => manager.Run(path)),
            (TaskWriteOperation.Stop, () => manager.Stop(path)),
            (TaskWriteOperation.Delete, () => manager.Delete(path)),
            (TaskWriteOperation.CreateFolder, () => manager.CreateFolder(tasks.Folder, "x")),
            (TaskWriteOperation.DeleteFolder, () => manager.DeleteFolder(tasks.Folder)),
            (TaskWriteOperation.SetHistory, () => manager.SetHistoryEnabled(!manager.IsHistoryEnabled())),
        ];
        foreach ((TaskWriteOperation operation, Action call) in calls)
        {
            policy.Last = null;
            AssertCode(AccessDenied, call, operation.ToString());
            Assert.AreEqual(operation, policy.Last?.Operation);
            Assert.AreEqual(operation == TaskWriteOperation.Create, policy.Last?.HasPassword);
        }

        Assert.AreEqual(before, manager.GetTask(path), "Nothing was changed.");
        var remote = new TaskManager("bwc-no-such-computer");
        AssertCode(AccessDenied, () => remote.Delete(path));
        AssertCode(AccessDenied, () => remote.SetHistoryEnabled(true));
    }

    // E6
    [TestMethod]
    public void Credential_IsClearedAndNeverPrinted()
    {
        char[] password = "pass word".ToCharArray();
        var credential = new TaskCredential("account", password);
        Assert.IsFalse(credential.ToString()!.Contains("pass", StringComparison.Ordinal));
        credential.Dispose();
        Assert.IsTrue(password.All(letter => letter == '\0'));
        _ = Assert.ThrowsExactly<ObjectDisposedException>(() => credential.Password.Length);
    }

    // C8, E6
    [TestMethod]
    public void StoredPassword_NeedsACredentialBeforeTheCall()
    {
        using RealTasks tasks = RealTasks.Create();
        TaskManager manager = Open(tasks);
        foreach (TaskLogonType logon in new[] { TaskLogonType.Password, TaskLogonType.InteractiveTokenOrPassword })
        {
            TaskDocument document = NewTask();
            document.Principal.SetUser(WindowsIdentity.GetCurrent().Name, logon);
            _ = Assert.ThrowsExactly<TaskCredentialRequiredException>(() => manager.Create(tasks.Folder, "x", document));
        }

        AssertCode(NotFound, () => manager.GetTask(tasks.Full("x")));
    }

#if BWC_E2E
    // E3, E4
    [TestMethod]
    public void SandboxPolicy_AllowsOnlyTheFolderOfItsRun()
    {
        const string Run = "20260102T030405Z-0123abcd";
        const string Folder = @"\BwcE2E-" + Run;
        var policy = new SandboxTaskWritePolicy(Run);
        foreach (string path in new[] { Folder, Folder + @"\a", Folder + @"\a\b c", Folder.ToUpperInvariant() + @"\a" })
        {
            policy.DemandAllowed(new TaskWriteRequest(TaskWriteOperation.Save, null, path, HasPassword: false));
        }

        foreach (string path in new[]
        {
            "", @"\", @"\x", Folder + "1", Folder + @"1\a", Folder + @"\", Folder + @"\..\a", Folder + @"\a\\b", Folder + @"\.\a", Folder + "/a", Folder + "\n",
            @"\Microsoft" + Folder, @"\BwcE2E-20260102T030405Z-0123abce\a", "BwcE2E-" + Run,
        })
        {
            AssertCode(AccessDenied, () => policy.DemandAllowed(new TaskWriteRequest(TaskWriteOperation.Save, null, path, HasPassword: false)), path);
        }

        AssertCode(AccessDenied, () => policy.DemandAllowed(new TaskWriteRequest(TaskWriteOperation.Save, "other", Folder + @"\a", HasPassword: false)));
        AssertCode(AccessDenied, () => policy.DemandAllowed(new TaskWriteRequest(TaskWriteOperation.Create, null, Folder + @"\a", HasPassword: true)));
        AssertCode(AccessDenied, () => policy.DemandAllowed(new TaskWriteRequest(TaskWriteOperation.SetHistory, null, Folder, HasPassword: false)));
        _ = Assert.ThrowsExactly<ArgumentException>(() => new SandboxTaskWritePolicy("x"));
    }

    private static TaskManager Open(RealTasks tasks) => new(writePolicy: new SandboxTaskWritePolicy(tasks.RunId));
#else
    // E5
    [TestMethod]
    public void ShippingBuild_HasNoSandboxPolicy() =>
        Assert.IsNull(typeof(TaskManager).Assembly.GetType("Bwc.TaskScheduler.SandboxTaskWritePolicy"));

    private static TaskManager Open(RealTasks tasks)
    {
        Assert.StartsWith(@"\BwcE2E-", tasks.Folder);
        return new TaskManager();
    }
#endif

    private static TaskDocument NewTask()
    {
        TaskDocument document = TaskDocument.CreateNew();
        document.Registration.SetAuthor("me");
        document.Principal.SetUser(WindowsIdentity.GetCurrent().User!.Value, TaskLogonType.InteractiveToken);
        document.AddAction(new ExecAction(@"%SystemRoot%\System32\bwc-no-such-program.exe"));
        return document;
    }

    private static TaskDocument Edited(string xml)
    {
        TaskDocument document = TaskDocument.Parse(xml);
        document.Registration.SetDescription("second");
        return document;
    }

    private static void AssertCode(int code, Action call, string about = "")
    {
        TaskSchedulerException error = Assert.ThrowsExactly<TaskSchedulerException>(call, about);
        Assert.AreEqual(code, error.ErrorCode, $"{about}: 0x{error.ErrorCode:X8}");
    }

    private sealed class RecordingPolicy : ITaskWritePolicy
    {
        internal TaskWriteRequest? Last { get; set; }

        public void DemandAllowed(TaskWriteRequest request)
        {
            Last = request;
            throw new TaskSchedulerException(request.Operation.ToString(), AccessDenied);
        }
    }
}
