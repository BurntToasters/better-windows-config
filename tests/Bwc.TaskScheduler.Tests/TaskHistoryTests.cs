using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Bwc.TaskScheduler.History;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.TaskScheduler.Tests;

/// <summary>
/// The event log reader (taskschd-history.md). The history log is off on most computers and only administrators can turn
/// it on, so the reader is compared with wevtutil on the System log. The elevated run covers the history log itself.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TaskHistoryTests
{
    private const string SystemLog = "System";
    private const int ChannelNotFound = unchecked((int)0x80073A9F);
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/win/2004/08/events/event";

    // B4, B5, B6, B10
    [TestMethod]
    public void Events_AreTheEventsOfWevtutil()
    {
        const int Count = 200;
        Dictionary<long, XElement> expected = Wevtutil(Count);
        var actual = new List<TaskEventRecord>();
        using (var events = new EventLogReader(null, SystemLog, "*"))
        {
            while (actual.Count < Count && events.ReadNext(30) is { Count: > 0 } page)
            {
                Assert.IsLessThanOrEqualTo(30, page.Count);
                actual.AddRange(page);
            }
        }

        CollectionAssert.AreEqual(actual.Select(item => item.RecordId).OrderDescending().ToArray(), actual.Select(item => item.RecordId).ToArray(), "newest first");
        CollectionAssert.AllItemsAreUnique(actual.Select(item => item.RecordId).ToArray());
        long oldest = Math.Max(expected.Keys.Min(), actual[^1].RecordId);
        long newest = Math.Min(expected.Keys.Max(), actual[0].RecordId);
        TaskEventRecord[] shared = [.. actual.Where(item => item.RecordId >= oldest && item.RecordId <= newest)];
        Assert.IsGreaterThan(20, shared.Length, "both readers saw the same part of the log");
        CollectionAssert.AreEqual(expected.Keys.Where(id => id >= oldest && id <= newest).OrderDescending().ToArray(), shared.Select(item => item.RecordId).ToArray(), "nothing is missing");
        foreach (TaskEventRecord item in shared)
        {
            XElement system = expected[item.RecordId].Element(Ns + "System")!;
            XElement? rendering = expected[item.RecordId].Element(Ns + "RenderingInfo");
            Assert.AreEqual((int)system.Element(Ns + "EventID")!, item.EventId);
            Assert.AreEqual((int)system.Element(Ns + "Level")!, item.Level);
            Assert.AreEqual(DateTimeOffset.Parse((string)system.Element(Ns + "TimeCreated")!.Attribute("SystemTime")!, CultureInfo.InvariantCulture).LocalDateTime, item.Time);
            Assert.AreEqual(Text(rendering, "Message"), Normalize(item.Message), $"message of {item.RecordId}");
            Assert.AreEqual(Text(rendering, "Level"), item.LevelText);
            Assert.AreEqual(Text(rendering, "Task"), item.Category);
            Assert.AreEqual(Text(rendering, "Opcode"), item.OpcodeText);
        }

        static string Text(XElement? rendering, string name) => Normalize(rendering?.Element(Ns + name)?.Value ?? "");
        static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
    }

    // C6
    [TestMethod]
    public void OldestEvent_IsTheFirstOfTheLog()
    {
        XElement first = XElement.Parse(RunWevtutil("qe", SystemLog, "/c:1", "/f:xml", "/uni:true"));
        DateTime expected = DateTimeOffset.Parse((string)first.Element(Ns + "System")!.Element(Ns + "TimeCreated")!.Attribute("SystemTime")!, CultureInfo.InvariantCulture).LocalDateTime;
        Assert.AreEqual(expected, EventLogReader.ReadOldestTime(null, SystemLog));
    }

    // B1, B2
    [TestMethod]
    public void FieldQuery_ReturnsOnlyEventsWithThatValue()
    {
        using var all = new EventLogReader(null, SystemLog, "*");
        IReadOnlyList<TaskEventRecord> sample = all.ReadNext(1000);
        var (name, value) = sample.SelectMany(item => item.Fields).First(field => field.Key.Length > 0 && field.Value.Length is > 3 and < 100 && !field.Value.Contains('"', StringComparison.Ordinal));
        long oldest = sample[^1].RecordId;
        long newest = sample[0].RecordId;
        using var filtered = new EventLogReader(null, SystemLog, EventLogReader.QueryForField(name, value));
        long[] found = [.. filtered.ReadNext(5000).Select(item => item.RecordId).Where(id => id >= oldest && id <= newest)];

        CollectionAssert.AreEqual(sample.Where(item => item.Fields.Any(field => field.Key == name && field.Value == value)).Select(item => item.RecordId).ToArray(), found, $"{name}={value}");
        foreach (string special in new[] { "\\a'b", "\\a]b[c", "\\a & <b>", "\\a' or @Name='x", "\\\u65E5\u672C" })
        {
            using var none = new EventLogReader(null, SystemLog, EventLogReader.QueryForField(name, special));
            Assert.IsEmpty(none.ReadNext(10), special);
        }

        Assert.ThrowsExactly<ArgumentException>(() => EventLogReader.QueryForField(name, "a\"b"));
        Assert.AreEqual("*[EventData[Data[@Name=\"TaskName\"]=\"\\a'b\"]]", EventLogReader.QueryForField("TaskName", "\\a'b"));
    }

    // A1, A2
    [TestMethod]
    public void StateOfTheLog_IsTheOneOfWindows()
    {
        string settings = RunWevtutil("gl", "Microsoft-Windows-TaskScheduler/Operational");
        Assert.AreEqual(settings.Contains("enabled: true", StringComparison.Ordinal), new TaskManager().IsHistoryEnabled());
        Assert.IsTrue(EventLogReader.ReadEnabled(null, SystemLog));

        TaskSchedulerException state = Assert.ThrowsExactly<TaskSchedulerException>(() => EventLogReader.ReadEnabled(null, "Bwc-No-Such-Log"));
        TaskSchedulerException events = Assert.ThrowsExactly<TaskSchedulerException>(() => new EventLogReader(null, "Bwc-No-Such-Log", "*"));
        Assert.AreEqual(ChannelNotFound, state.ErrorCode);
        Assert.AreEqual(ChannelNotFound, events.ErrorCode);
    }

    // B2: the history of a task that never existed is empty, whether the log is on or off.
    [TestMethod]
    public void HistoryOfUnknownTask_IsEmpty()
    {
        using ITaskHistory history = new TaskManager().OpenHistory(@"\BwcE2E-does-not-exist\a'b");
        Assert.IsEmpty(history.ReadNext(10));
        Assert.IsEmpty(history.ReadNext(10), "a second read after the end");
    }

    // B3, B8
    [TestMethod]
    public void CancelledOrClosedRead_EndsAtOnce()
    {
        using var events = new EventLogReader(null, SystemLog, "*");
        Assert.ThrowsExactly<OperationCanceledException>(() => events.ReadNext(10, new CancellationToken(canceled: true)));
        Assert.HasCount(10, events.ReadNext(10));
        events.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => events.ReadNext(10));

        int before = Handles();
        for (int round = 0; round < 20; round++)
        {
            using var again = new EventLogReader(null, SystemLog, "*");
            Assert.HasCount(50, again.ReadNext(50));
        }

        Assert.IsLessThan(before + 50, Handles(), "handles are released with the reader");

        static int Handles()
        {
            using Process self = Process.GetCurrentProcess();
            return self.HandleCount;
        }
    }

    // B7, B11
    [TestMethod]
    public void EventText_IsReadWithoutTrust()
    {
        const string Head = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='P'/><EventID>1</EventID><Level>4</Level><TimeCreated SystemTime='2026-07-01T10:00:00.1234567Z'/><EventRecordID>5</EventRecordID></System>";
        TaskEventRecord item = TaskEventRecord.Parse(Head + "<EventData><Data Name='TaskName'>\\a&#x1;b</Data><Data>x</Data></EventData></Event>");
        Assert.AreEqual("\\a\u0001b", item.Field("TaskName"));
        Assert.AreEqual("", item.Field("Other"));
        Assert.IsNull(item.ActivityId);
        Assert.AreEqual(new DateTimeOffset(2026, 7, 1, 10, 0, 0, TimeSpan.Zero).AddTicks(1234567).LocalDateTime, item.Time);
        foreach (string text in new[] { "", "<Event/>", "<!DOCTYPE Event [<!ENTITY a 'b'>]>" + Head + "</Event>" })
        {
            Assert.ThrowsExactly<TaskSchedulerException>(() => TaskEventRecord.Parse(text), text);
        }
    }

    // C1, C2, C3, C7
    [TestMethod]
    public void Runs_AreCountedOncePerInstance()
    {
        DateTime start = new(2026, 7, 1, 8, 0, 0);
        Guid[] id = [.. Enumerable.Range(1, 7).Select(number => new Guid(number, 0, 0, new byte[8]))];
        TaskEventRecord[] events =
        [
            Event(102, @"\ok", 9, id[0]), Event(100, @"\ok", 1, id[0]), Event(107, @"\ok", 0, id[0]),
            Event(111, @"\stopped", 8, id[1]), Event(102, @"\stopped", 9, id[1]), Event(100, @"\stopped", 2, id[1]),
            Event(103, @"\failed", 4, id[2], 2), Event(102, @"\failed", 5, id[2]), Event(100, @"\failed", 3, id[2]),
            Event(100, @"\running", 6, id[3]),
            Event(100, @"\lost", 6, id[4]),
            Event(102, @"\started before", 1, id[5]),
            Event(101, @"\no start", 7, null, unchecked((int)0x80070002)), Event(101, @"\no start", 9, null, 5),
            Event(106, @"\registered", 7, null),
            Event(110, @"\triggered only", 7, id[6]),
        ];

        TaskRunHistoryRecord[] runs = [.. TaskRunHistoryRecord.FromEvents(events, new HashSet<Guid> { id[3], id[6] }).OrderBy(run => run.Path, StringComparer.Ordinal).ThenBy(run => run.Time)];

        CollectionAssert.AreEqual(
            new[]
            {
                (@"\failed", TaskRunOutcome.Failed, 3, 2),
                (@"\lost", TaskRunOutcome.Unknown, 6, 0),
                (@"\no start", TaskRunOutcome.Failed, 7, unchecked((int)0x80070002)),
                (@"\no start", TaskRunOutcome.Failed, 9, 5),
                (@"\ok", TaskRunOutcome.Succeeded, 1, 0),
                (@"\running", TaskRunOutcome.Running, 6, 0),
                (@"\stopped", TaskRunOutcome.Stopped, 2, 0),
            },
            runs.Select(run => (run.Path, run.Outcome, (int)(run.Time - start).TotalMinutes, run.ResultCode)).ToArray());
        Assert.AreEqual(start.AddMinutes(9), runs.Single(run => run.Path == @"\ok").Ended);
        Assert.IsNull(runs.Single(run => run.Path == @"\running").Ended);
        Assert.AreEqual(107, runs.Single(run => run.Path == @"\ok").TriggerEventId);
        Assert.AreEqual(0, runs.Single(run => run.Path == @"\running").TriggerEventId);

        TaskEventRecord Event(int eventId, string path, int minute, Guid? instance, int code = 0)
        {
            string data = $"<Data Name='TaskName'>{path}</Data>"
                + (instance is null ? "" : $"<Data Name='InstanceId'>{instance:B}</Data>")
                + (code == 0 ? "" : $"<Data Name='ResultCode'>{unchecked((uint)code)}</Data>");
            string time = new DateTimeOffset(start.AddMinutes(minute)).ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
            return TaskEventRecord.Parse($"<Event xmlns='{Ns}'><System><Provider Name='P'/><EventID>{eventId}</EventID><Level>4</Level><TimeCreated SystemTime='{time}'/><EventRecordID>{minute}</EventRecordID></System><EventData>{data}</EventData></Event>");
        }
    }

    // A1, C6: with the log off there is no error and no invented run.
    [TestMethod]
    public void RunsOfThisComputer_CanBeRead()
    {
        TaskRunHistory history = new TaskManager().GetRunHistory(TimeSpan.FromHours(24));
        IReadOnlyList<TaskRunHistoryRecord> runs = history.Runs;
        Assert.IsTrue(runs.Count == 0 || history.OldestEvent <= runs.Min(run => run.Time));
        Assert.IsTrue(runs.All(run => run.Path.StartsWith('\\') && run.Time <= DateTime.Now.AddMinutes(1)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new TaskManager().GetRunHistory(TimeSpan.Zero));
    }

    private static Dictionary<long, XElement> Wevtutil(int count)
    {
        string text = RunWevtutil("qe", SystemLog, "/rd:true", $"/c:{count}", "/f:RenderedXml", "/uni:true");
        string clean = new([.. text.Where(character => character is '\t' or '\n' or '\r' or >= ' ')]);
        return XElement.Parse("<Events>" + clean + "</Events>").Elements().ToDictionary(item => (long)item.Element(Ns + "System")!.Element(Ns + "EventRecordID")!);
    }

    private static string RunWevtutil(params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "wevtutil.exe"), arguments) { RedirectStandardOutput = true, CreateNoWindow = true };
        start.StandardOutputEncoding = arguments.Contains("/uni:true") ? Encoding.Unicode : null;
        using Process process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.AreEqual(0, process.ExitCode, string.Join(' ', arguments));
        return output;
    }
}
