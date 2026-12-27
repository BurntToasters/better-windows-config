using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.TaskScheduler.Tests;

/// <summary>The model of a task over its XML text (taskschd-engine.md, B).</summary>
[TestClass]
[DoNotParallelize]
public sealed class TaskDocumentTests
{
    private const string Time = "<TimeTrigger><StartBoundary>2099-01-01T08:00:00</StartBoundary></TimeTrigger>";
    private const string Custom = "<WnfStateChangeTrigger><Enabled>false</Enabled><StateName>7508BCA3380C960C</StateName><Data>01</Data></WnfStateChangeTrigger>";
    private const string Handler = "<ComHandler><ClassId>{00000000-0000-0000-0000-000000000001}</ClassId><Data><![CDATA[a <b> & c]]></Data></ComHandler>";

    // B1, B4
    [TestMethod]
    public void NoEdit_GivesTheIdenticalText()
    {
        string xml = "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" + RealTasks.Xml(Time + Custom, RealTasks.Missing + Handler, "<Priority>7</Priority>").Replace("><", ">\r\n  <", StringComparison.Ordinal);
        TaskDocument document = TaskDocument.Parse(xml);
        document.Settings.Priority = document.Settings.Priority;
        document.Settings.IsEnabled = document.Settings.IsEnabled;
        document.Settings.TimeLimit = document.Settings.TimeLimit;
        document.Registration.SetDescription(document.Registration.DescriptionText);
        var trigger = (TimeTrigger)document.Triggers[0];
        trigger.Apply(trigger.Options);
        trigger.RandomDelay = trigger.RandomDelay;

        Assert.IsFalse(document.IsChanged);
        Assert.AreEqual(xml, document.ToXml());
    }

    // B1, B3: Windows accepts the edited text, and only the edited parts differ.
    [TestMethod]
    public void OneEdit_LeavesUnknownPartsInPlace()
    {
        string xml = RealTasks.Xml(Time + Custom, RealTasks.Missing + Handler, "<UseUnifiedSchedulingEngine>true</UseUnifiedSchedulingEngine>", version: "1.4");
        string before = Canonical(xml);
        TaskDocument document = TaskDocument.Parse(before);
        document.Registration.SetDescription("line 1\r\nline 2");
        document.Settings.WakeToRun = true;
        ((TimeTrigger)document.Triggers[0]).RandomDelay = TaskDuration.From(TimeSpan.FromMinutes(30));
        document.AddTrigger(new BootTrigger { Delay = TaskDuration.From(TimeSpan.FromMinutes(1)) });
        document.AddAction(new ExecAction("a.exe") { Arguments = "\"b c\"" });

        Assert.IsTrue(document.IsChanged);
        string after = Canonical(document.ToXml());
        string undone = after
            .Replace("    <Description>line 1\nline 2</Description>\r\n", "", StringComparison.Ordinal)
            .Replace("    <Description>line 1\r\nline 2</Description>\r\n", "", StringComparison.Ordinal);
        TaskDocument stored = TaskDocument.Parse(after);
        Assert.AreEqual("line 1\nline 2", stored.Registration.DescriptionText);
        Assert.IsTrue(stored.Settings.WakeToRun);
        CollectionAssert.AreEqual(new[] { "TimeTrigger", "WnfStateChangeTrigger", "BootTrigger" }, stored.Triggers.Select(trigger => trigger.ElementName).ToArray());
        CollectionAssert.AreEqual(new[] { "Exec", "ComHandler", "Exec" }, stored.Actions.Select(action => action.ElementName).ToArray());
        StringAssert.Contains(undone, Part(before, "WnfStateChangeTrigger"));
        StringAssert.Contains(undone, Part(before, "ComHandler"));
        StringAssert.Contains(undone, "<UseUnifiedSchedulingEngine>true</UseUnifiedSchedulingEngine>");
    }

    // B2
    [TestMethod]
    public void UnknownParts_HaveNoSettersAndCanBeRemovedOrMoved()
    {
        TaskDocument document = TaskDocument.Parse(RealTasks.Xml(Custom + Time, Handler + RealTasks.Missing, version: "1.4"));
        var trigger = (UnknownTrigger)document.Triggers[0];
        var action = (UnknownAction)document.Actions[0];
        Assert.AreEqual("WnfStateChangeTrigger", trigger.ElementName);
        Assert.IsFalse(trigger.IsEnabled);
        Assert.AreEqual("a <b> & c", action.Value("Data"));

        document.MoveAction(action, 1);
        document.RemoveTrigger(trigger);

        CollectionAssert.AreEqual(new[] { "Exec", "ComHandler" }, document.Actions.Select(item => item.ElementName).ToArray());
        CollectionAssert.AreEqual(new[] { "TimeTrigger" }, document.Triggers.Select(item => item.ElementName).ToArray());
        StringAssert.Contains(document.ToXml(), "<![CDATA[a <b> & c]]>");
    }

    // B5: the defaults of the model are the ones of Windows for every element that is missing.
    [TestMethod]
    public void MissingElements_HaveTheDefaultsOfWindows()
    {
        const string Text = "<Task version=\"1.4\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><Triggers>" + Time + "</Triggers><Actions><Exec><Command>x</Command></Exec></Actions></Task>";
        dynamic windows = Load(Text);
        TaskDocument document = TaskDocument.Parse(Text);
        TaskSettings settings = document.Settings;

        Assert.AreEqual((bool)windows.Settings.Enabled, settings.IsEnabled);
        Assert.AreEqual((bool)windows.Settings.Hidden, settings.IsHidden);
        Assert.AreEqual((bool)windows.Settings.AllowDemandStart, settings.AllowDemandStart);
        Assert.AreEqual((bool)windows.Settings.AllowHardTerminate, settings.AllowHardTerminate);
        Assert.AreEqual((bool)windows.Settings.DisallowStartIfOnBatteries, settings.OnlyOnMainsPower);
        Assert.AreEqual((bool)windows.Settings.StopIfGoingOnBatteries, settings.StopOnBattery);
        Assert.AreEqual((bool)windows.Settings.RunOnlyIfIdle, settings.OnlyIfIdle);
        Assert.AreEqual((bool)windows.Settings.RunOnlyIfNetworkAvailable, settings.OnlyIfNetworkAvailable);
        Assert.AreEqual((bool)windows.Settings.StartWhenAvailable, settings.StartWhenAvailable);
        Assert.AreEqual((bool)windows.Settings.WakeToRun, settings.WakeToRun);
        Assert.AreEqual((bool)windows.Settings.IdleSettings.StopOnIdleEnd, settings.StopOnIdleEnd);
        Assert.AreEqual((bool)windows.Settings.IdleSettings.RestartOnIdle, settings.RestartOnIdle);
        Assert.AreEqual((int)windows.Settings.Priority, settings.Priority);
        Assert.AreEqual((int)windows.Settings.MultipleInstances, (int)settings.MultipleInstances);
        Assert.AreEqual((int)windows.Settings.RestartCount, settings.RestartCount);
        Assert.IsNull(settings.RestartInterval);
        Assert.IsNull(settings.DeleteExpiredAfter);
        Assert.AreEqual(TaskDuration.Parse((string)windows.Settings.ExecutionTimeLimit), settings.TimeLimit);
        Assert.AreEqual((bool)windows.Triggers.Item(1).Enabled, document.Triggers[0].IsEnabled);
        Assert.IsNull(document.Triggers[0].Repetition);
        Assert.IsNull(document.Triggers[0].TimeLimit);
        Assert.AreEqual("", document.Registration.Author);
        Assert.AreEqual(TaskLogonType.InteractiveToken, document.Principal.LogonType);
        Assert.IsFalse(document.Principal.IsHighestAvailable);
        Assert.IsFalse(document.IsChanged);
    }

    // B5: a new task starts with the definition that Windows makes, for a logged-on user.
    [TestMethod]
    public void NewTask_HasTheTextOfWindows()
    {
        dynamic windows = RealTasks.Connect().NewTask(0);
        TaskDocument document = TaskDocument.CreateNew();
        document.AddAction(new ExecAction("x"));

        Assert.AreEqual(TaskLogonType.InteractiveToken, document.Principal.LogonType);
        TaskDocument expected = TaskDocument.Parse((string)windows.XmlText);
        foreach (var (left, right) in new[]
        {
            (expected.Settings.IsEnabled, document.Settings.IsEnabled),
            (expected.Settings.AllowDemandStart, document.Settings.AllowDemandStart),
            (expected.Settings.OnlyOnMainsPower, document.Settings.OnlyOnMainsPower),
            (expected.Settings.StopOnBattery, document.Settings.StopOnBattery),
            (expected.Settings.StopOnIdleEnd, document.Settings.StopOnIdleEnd),
        })
        {
            Assert.AreEqual(left, right);
        }

        Assert.AreEqual(expected.Settings.TimeLimit, document.Settings.TimeLimit);
        Assert.AreEqual(expected.Settings.MultipleInstances, document.Settings.MultipleInstances);
        Assert.AreEqual(expected.Version, document.Version);
        _ = Canonical(document.ToXml());
    }

    // B6
    [TestMethod]
    [DataRow("PT0S", 0L, "PT0S")]
    [DataRow("PT90M", 5400L, "PT1H30M")]
    [DataRow("PT72H", 259200L, "P3D")]
    [DataRow("P2W", 1209600L, "P14D")]
    [DataRow("P1DT2H3M4S", 93784L, "P1DT2H3M4S")]
    [DataRow("P1D", 86400L, "P1D")]
    [DataRow("P1M", null, null)]
    [DataRow("P1Y", null, null)]
    [DataRow("-PT1H", null, null)]
    [DataRow("PT1.5H", null, null)]
    [DataRow("PT1.5S", null, null)]
    [DataRow("PT", null, null)]
    [DataRow("P", null, null)]
    [DataRow("P1DT", null, null)]
    [DataRow("1 hour", null, null)]
    [DataRow("PT99999999999999999999S", null, null)]
    public void Durations_AreReadAsWindowsReadsThem(string text, long? seconds, string? canonical)
    {
        TaskDuration duration = TaskDuration.Parse(text);

        Assert.AreEqual(text, duration.Text, "the text stays");
        Assert.AreEqual(seconds, duration.Value is { } value ? (long)value.TotalSeconds : null);
        if (canonical is not null)
        {
            Assert.AreEqual(canonical, TaskDuration.From(duration.Value!.Value).Text);
            Assert.AreEqual(TaskDuration.Parse(canonical), duration, "another notation of the same length is equal");
        }
    }

    // B6, B7
    [TestMethod]
    public void DurationThatCanNotBeRead_StaysInTheText()
    {
        string xml = RealTasks.Xml(settings: "<ExecutionTimeLimit>P1M</ExecutionTimeLimit>");
        TaskDocument document = TaskDocument.Parse(xml);
        Assert.IsNull(document.Settings.TimeLimit.Value);
        document.Settings.TimeLimit = document.Settings.TimeLimit;
        document.Settings.WakeToRun = true;
        StringAssert.Contains(document.ToXml(), "<ExecutionTimeLimit>P1M</ExecutionTimeLimit>");
    }

    // B8, B9, B10, B11
    [TestMethod]
    public void StartTimes_KeepTheirForm()
    {
        TaskTime local = TaskTime.Parse("2099-07-01T08:00:00");
        Assert.IsFalse(local.IsSynchronized);
        Assert.AreEqual(new DateTime(2099, 7, 1, 8, 0, 0), local.Local);
        Assert.AreEqual("2099-07-02T09:30:00", local.WithLocal(new DateTime(2099, 7, 2, 9, 30, 0)).Text);

        TaskTime utc = TaskTime.Parse("2099-07-01T08:00:00Z");
        Assert.IsTrue(utc.IsSynchronized);
        Assert.AreEqual(new DateTimeOffset(2099, 7, 1, 8, 0, 0, TimeSpan.Zero).LocalDateTime, utc.Local);

        foreach (DateTime clock in new[] { new DateTime(2099, 1, 5, 8, 0, 0), new DateTime(2099, 7, 5, 8, 0, 0) })
        {
            TaskTime synchronized = utc.WithLocal(clock);
            TimeSpan offset = TimeZoneInfo.Local.GetUtcOffset(clock);
            string sign = offset < TimeSpan.Zero ? "-" : "+";
            Assert.AreEqual(clock.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + sign + offset.ToString(@"hh\:mm", CultureInfo.InvariantCulture), synchronized.Text, "the offset is the one of the date");
            Assert.AreEqual(clock, synchronized.Local);
        }

        Assert.AreEqual(new DateTime(2099, 1, 1, 8, 0, 0), TaskTime.Parse("2099-01-01T08:00").Local, "seconds can be missing");
        Assert.AreEqual(new DateTime(2099, 3, 8, 2, 30, 0), TaskTime.Parse("2099-03-08T02:30:00").Local, "an hour that does not exist stays");
        foreach (string text in new[] { "", "2099-01-01", "tomorrow", "2099-13-01T08:00:00", "2099-01-01T25:00:00" })
        {
            Assert.IsNull(TaskTime.Parse(text).Local, text);
            Assert.AreEqual(text, TaskTime.Parse(text).Text);
        }
    }

    // B11
    [TestMethod]
    public void CultureOfTheUser_DoesNotChangeTheText()
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("ar-SA");
            Assert.AreEqual("2099-07-02T09:30:00", TaskTime.FromLocal(new DateTime(2099, 7, 2, 9, 30, 0)).Text);
            Assert.AreEqual("PT1H30M", TaskDuration.From(TimeSpan.FromMinutes(90)).Text);
            TaskDocument document = TaskDocument.CreateNew();
            document.Settings.Priority = 4;
            StringAssert.Contains(document.ToXml(), "<Priority>4</Priority>");
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    // All schedules, with the values of Windows for missing parts.
    [TestMethod]
    [DataRow("<ScheduleByDay />")]
    [DataRow("<ScheduleByDay><DaysInterval>3</DaysInterval></ScheduleByDay>")]
    [DataRow("<ScheduleByWeek><DaysOfWeek><Monday /><Friday /></DaysOfWeek></ScheduleByWeek>")]
    [DataRow("<ScheduleByWeek><WeeksInterval>2</WeeksInterval><DaysOfWeek><Sunday /><Saturday /></DaysOfWeek></ScheduleByWeek>")]
    [DataRow("<ScheduleByMonth><DaysOfMonth><Day>1</Day><Day>31</Day><Day>Last</Day></DaysOfMonth><Months><January /><June /></Months></ScheduleByMonth>")]
    [DataRow("<ScheduleByMonth><DaysOfMonth><Day>1</Day></DaysOfMonth></ScheduleByMonth>")]
    [DataRow("<ScheduleByMonthDayOfWeek><Weeks><Week>1</Week><Week>Last</Week></Weeks><DaysOfWeek><Tuesday /></DaysOfWeek><Months><March /></Months></ScheduleByMonthDayOfWeek>")]
    [DataRow("<ScheduleByMonthDayOfWeek><Weeks><Week>2</Week><Week>4</Week></Weeks><DaysOfWeek><Monday /></DaysOfWeek></ScheduleByMonthDayOfWeek>")]
    public void Schedules_HaveTheValuesOfWindowsAndCanBeWrittenAgain(string schedule)
    {
        string xml = RealTasks.Xml($"<CalendarTrigger><StartBoundary>2099-01-01T08:00:00</StartBoundary>{schedule}</CalendarTrigger>");
        TaskDocument document = TaskDocument.Parse(xml);
        var trigger = (CalendarTrigger)document.Triggers[0];
        Compare(Load(xml).Triggers.Item(1), trigger.Schedule);

        TaskSchedule read = trigger.Schedule;
        trigger.Schedule = read;
        Assert.IsFalse(document.IsChanged, "the same schedule is no edit");

        var fresh = new CalendarTrigger(trigger.Start!.Value, read);
        document.ReplaceTrigger(trigger, fresh);
        Compare(Load(document.ToXml()).Triggers.Item(1), ((CalendarTrigger)document.Triggers[0]).Schedule);

        static void Compare(dynamic windows, TaskSchedule model)
        {
            switch (model)
            {
                case DailySchedule daily:
                    Assert.AreEqual(2, (int)windows.Type);
                    Assert.AreEqual((int)windows.DaysInterval, daily.DaysInterval);
                    break;
                case WeeklySchedule weekly:
                    Assert.AreEqual(3, (int)windows.Type);
                    Assert.AreEqual((int)windows.WeeksInterval, weekly.WeeksInterval);
                    Assert.AreEqual((int)windows.DaysOfWeek, (int)weekly.Days);
                    break;
                case MonthlySchedule monthly:
                    Assert.AreEqual(4, (int)windows.Type);
                    Assert.AreEqual((int)windows.MonthsOfYear, (int)monthly.Months);
                    Assert.AreEqual((int)windows.DaysOfMonth, monthly.Days.Aggregate(0, (mask, day) => mask | (1 << (day - 1))));
                    Assert.AreEqual((bool)windows.RunOnLastDayOfMonth, monthly.IsLastDay);
                    break;
                case MonthlyWeekdaySchedule weekday:
                    Assert.AreEqual(5, (int)windows.Type);
                    Assert.AreEqual((int)windows.MonthsOfYear, (int)weekday.Months);
                    Assert.AreEqual((int)windows.DaysOfWeek, (int)weekday.Days);
                    Assert.AreEqual((int)windows.WeeksOfMonth, (int)weekday.Weeks & 15);
                    Assert.AreEqual((bool)windows.RunOnLastWeekOfMonth, weekday.Weeks.HasFlag(TaskWeeks.Last));
                    break;
                default:
                    Assert.Fail(model.GetType().Name);
                    break;
            }
        }
    }

    // Every trigger kind that classic can make: read, made anew and loaded by Windows.
    [TestMethod]
    public void EveryTriggerKind_IsLoadedByWindowsAsItWasSet()
    {
        TaskTime start = TaskTime.Parse("2099-01-01T08:00:00");
        TaskTime end = TaskTime.Parse("2099-02-01T08:00:00");
        TaskDuration delay = TaskDuration.From(TimeSpan.FromMinutes(5));
        var options = new TaskTriggerOptions
        {
            IsEnabled = false,
            Start = start,
            End = end,
            TimeLimit = TaskDuration.From(TimeSpan.FromHours(2)),
            Repetition = new TaskRepetition(delay, TaskDuration.From(TimeSpan.FromHours(1)), StopAtEnd: true),
        };
        (KnownTrigger Trigger, int Type)[] kinds =
        [
            (new TimeTrigger(start) { RandomDelay = delay }, 1),
            (new CalendarTrigger(start, new DailySchedule(2)) { RandomDelay = delay }, 2),
            (new EventTrigger("<QueryList><Query Id=\"0\" Path=\"Application\"><Select Path=\"Application\">*[System[EventID=1]]</Select></Query></QueryList>") { Delay = delay }, 0),
            (new IdleTrigger(), 6),
            (new RegistrationTrigger { Delay = delay }, 7),
            (new BootTrigger { Delay = delay }, 8),
            (new LogonTrigger { UserId = "S-1-5-18", Delay = delay }, 9),
            (new SessionTrigger(TaskSessionChange.RemoteDisconnect) { UserId = "S-1-5-18", Delay = delay }, 11),
        ];
        TaskDocument document = TaskDocument.CreateNew();
        document.AddAction(new ExecAction("x"));
        foreach (var (trigger, _) in kinds)
        {
            trigger.Apply(options);
            document.AddTrigger(trigger);
        }

        dynamic windows = Load(document.ToXml());
        Assert.AreEqual(kinds.Length, (int)windows.Triggers.Count);
        for (int index = 0; index < kinds.Length; index++)
        {
            dynamic loaded = windows.Triggers.Item(index + 1);
            string name = kinds[index].Trigger.ElementName;
            Assert.AreEqual(kinds[index].Type, (int)loaded.Type, name);
            Assert.IsFalse((bool)loaded.Enabled, name);
            Assert.AreEqual(start.Text, (string)loaded.StartBoundary, name);
            Assert.AreEqual(end.Text, (string)loaded.EndBoundary, name);
            Assert.AreEqual("PT2H", (string)loaded.ExecutionTimeLimit, name);
            Assert.AreEqual("PT5M", (string)loaded.Repetition.Interval, name);
            Assert.AreEqual("PT1H", (string)loaded.Repetition.Duration, name);
            Assert.IsTrue((bool)loaded.Repetition.StopAtDurationEnd, name);
            Assert.AreEqual(options, document.Triggers[index].Options, name);
        }

        Assert.AreEqual("PT5M", (string)windows.Triggers.Item(1).RandomDelay);
        Assert.AreEqual("PT5M", (string)windows.Triggers.Item(3).Delay);
        Assert.AreEqual(4, (int)windows.Triggers.Item(8).StateChange);
        Assert.AreEqual(TaskSessionChange.RemoteDisconnect, ((SessionTrigger)document.Triggers[7]).Change);
        KnownTrigger first = (KnownTrigger)document.Triggers[0];
        first.Apply(new TaskTriggerOptions { Start = start });
        ((TimeTrigger)first).RandomDelay = null;
        Assert.AreEqual("<TimeTrigger><Enabled>true</Enabled><StartBoundary>2099-01-01T08:00:00</StartBoundary></TimeTrigger>", first.ToString(), "a value that is taken away leaves no element");
    }

    // B12, B13
    [TestMethod]
    public void Texts_AreSentWithLineFeedsAndWithoutForbiddenCharacters()
    {
        TaskDocument document = TaskDocument.CreateNew();
        document.Registration.SetDescription("a\r\nb\rc\nd <&> \U0001F600");
        Assert.AreEqual("a\nb\nc\nd <&> \U0001F600", document.Registration.Description);
        Assert.AreEqual("a\nb\nc\nd <&> \U0001F600", TaskDocument.Parse(document.ToXml()).Registration.Description);
        foreach (string text in new[] { "a\0b", "a\u0001b", "a\uD83D", "\uFFFE" })
        {
            ArgumentException error = Assert.ThrowsExactly<ArgumentException>(() => document.Registration.SetDescription(text));
            Assert.AreEqual("Description", error.ParamName);
        }
    }

    // B14, B15
    [TestMethod]
    public void Principal_IsTheOneOfTheActions()
    {
        const string Two = "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><Principals>"
            + "<Principal id=\"A\"><UserId>S-1-5-19</UserId></Principal>"
            + "<Principal id=\"B\"><GroupId>S-1-5-32-545</GroupId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>"
            + "<Actions Context=\"B\"><Exec><Command>x</Command></Exec></Actions></Task>";
        TaskDocument document = TaskDocument.Parse(Two);
        Assert.AreEqual("S-1-5-32-545", document.Principal.GroupId);
        Assert.AreEqual(TaskLogonType.Group, document.Principal.LogonType);
        Assert.IsTrue(document.Principal.IsHighestAvailable);

        document.Principal.SetUser("S-1-5-21-1-2-3-1001", TaskLogonType.S4U);
        document.Principal.IsHighestAvailable = false;
        StringAssert.Contains(document.ToXml(), "<Principal id=\"A\"><UserId>S-1-5-19</UserId></Principal>");
        Assert.AreEqual("", document.Principal.GroupId);
        Assert.AreEqual(TaskLogonType.S4U, document.Principal.LogonType);

        // Windows loads only definitions with one principal.
        TaskDocument single = TaskDocument.Parse(RealTasks.Xml());
        foreach (string id in new[] { "S-1-5-18", "S-1-5-19", "S-1-5-20" })
        {
            single.Principal.SetUser(id, TaskLogonType.ServiceAccount);
            Assert.AreEqual(TaskLogonType.ServiceAccount, single.Principal.LogonType, id);
            Assert.AreEqual(5, (int)Load(single.ToXml()).Principal.LogonType, id);
        }
    }

    // B23, B24
    [TestMethod]
    public void BasicEventQuery_IsReadOnlyWhenItIsExactlyTheBasicForm()
    {
        foreach (var basic in new[]
        {
            new BasicEventFilter("System", "", null),
            new BasicEventFilter("System", "Service Control Manager", null),
            new BasicEventFilter("Application", "", 1000),
            new BasicEventFilter("Microsoft-Windows-TaskScheduler/Operational", "Microsoft-Windows-TaskScheduler", 0),
            new BasicEventFilter("A & B", "it's <one>", 65535),
        })
        {
            string query = basic.ToSubscription();
            Assert.AreEqual(basic, BasicEventFilter.TryParse(query), query);
            TaskDocument document = TaskDocument.CreateNew();
            document.AddAction(new ExecAction("x"));
            document.AddTrigger(new EventTrigger(query));
            Assert.AreEqual(basic, BasicEventFilter.TryParse((string)Load(document.ToXml()).Triggers.Item(1).Subscription));
        }

        const string Classic = "<QueryList><Query Id=\"0\" Path=\"System\"><Select Path=\"System\">*[System[Provider[@Name='disk'] and EventID=7]]</Select></Query></QueryList>";
        Assert.AreEqual(new BasicEventFilter("System", "disk", 7), BasicEventFilter.TryParse(Classic));
        Assert.AreEqual(Classic, new BasicEventFilter("System", "disk", 7).ToSubscription());
        foreach (string custom in new[]
        {
            "",
            "text",
            Classic.Replace("EventID=7", "(EventID=7 or EventID=8)", StringComparison.Ordinal),
            Classic.Replace("EventID=7", "Level=2", StringComparison.Ordinal),
            Classic.Replace("</Query>", "<Suppress Path=\"System\">*[System[EventID=1]]</Suppress></Query>", StringComparison.Ordinal),
            Classic.Replace("<Select Path=\"System\">", "<Select Path=\"Application\">", StringComparison.Ordinal),
            Classic.Replace("</QueryList>", "<Query Id=\"1\" Path=\"System\"><Select Path=\"System\">*</Select></Query></QueryList>", StringComparison.Ordinal),
            Classic.Replace("*[System[Provider", "*[EventData[Data='x']][System[Provider", StringComparison.Ordinal),
            "<!DOCTYPE a [<!ENTITY b 'c'>]>" + Classic,
        })
        {
            Assert.IsNull(BasicEventFilter.TryParse(custom), custom);
        }

        Assert.ThrowsExactly<ArgumentException>(() => new BasicEventFilter("System", "a'b\"c", null).ToSubscription());
        Assert.ThrowsExactly<ArgumentException>(() => new BasicEventFilter("", "a", null).ToSubscription());
    }

    // B16, B17
    [TestMethod]
    public void HostileOrDamagedText_IsRefused()
    {
        foreach (string text in new[]
        {
            "",
            "text",
            "<Task",
            "<Other xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\" />",
            "<Task version=\"1.2\"><Actions /></Task>",
            "<!DOCTYPE Task [<!ENTITY a \"b\">]><Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">&a;</Task>",
            "<!DOCTYPE Task SYSTEM \"http://127.0.0.1/a.dtd\"><Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\" />",
        })
        {
            TaskSchedulerException error = Assert.ThrowsExactly<TaskSchedulerException>(() => TaskDocument.Parse(text), text);
            Assert.AreEqual("ReadDefinition", error.Operation);
        }

        TaskDocument document = TaskDocument.Parse("<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + RealTasks.Xml());
        document.Settings.WakeToRun = true;
        _ = Canonical(document.ToXml());
    }

    // B18
    [TestMethod]
    public void Clone_IsIndependent()
    {
        TaskDocument document = TaskDocument.Parse(RealTasks.Xml(Time));
        TaskDocument clone = document.Clone();
        clone.Settings.WakeToRun = true;
        clone.RemoveTrigger(clone.Triggers[0]);

        Assert.IsFalse(document.IsChanged);
        Assert.IsTrue(clone.IsChanged);
        Assert.HasCount(1, document.Triggers);
        TaskTrigger copy = document.Triggers[0].Clone();
        ((KnownTrigger)copy).Apply(new TaskTriggerOptions { IsEnabled = false, Start = copy.Start });
        Assert.IsTrue(document.Triggers[0].IsEnabled);
        Assert.IsFalse(document.IsChanged);
    }

    // B21
    [TestMethod]
    public void ResourceReference_StaysUntilAnotherTextIsTyped()
    {
        const string Reference = "$(@%systemroot%\\system32\\defragsvc.dll,-801)";
        TaskDocument document = TaskDocument.Parse(RealTasks.Xml(info: $"<Author>{Reference}</Author><Description>{Reference}</Description>"));
        document.Registration.SetDescription("Microsoft Corporation");
        Assert.IsFalse(document.IsChanged);
        document.Registration.SetDescription("mine");
        Assert.AreEqual("mine", document.Registration.Description);
        Assert.AreEqual(Reference, document.Registration.Author);
    }

    private static string Part(string xml, string name)
    {
        int start = xml.IndexOf("<" + name, StringComparison.Ordinal);
        string close = "</" + name + ">";
        return xml[start..(xml.IndexOf(close, start, StringComparison.Ordinal) + close.Length)];
    }

    private static dynamic Load(string xml)
    {
        dynamic definition = RealTasks.Connect().NewTask(0);
        definition.XmlText = xml;
        return definition;
    }

    /// <summary>The text after one load by Windows, which refuses what it does not accept.</summary>
    private static string Canonical(string xml) => (string)Load(xml).XmlText;
}
