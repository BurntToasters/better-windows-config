using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Bwc.TaskScheduler.History;

/// <summary>
/// One event of the history. Time is the local time of this computer. A text that Windows does not have is empty.
/// </summary>
public sealed class TaskEventRecord
{
    private const int InvalidEventData = unchecked((int)0x80073A9D); // ERROR_EVT_INVALID_EVENT_DATA
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/win/2004/08/events/event";

    private TaskEventRecord()
    {
    }

    public long RecordId { get; private init; }

    public int EventId { get; private init; }

    /// <summary>1 critical, 2 error, 3 warning, 4 or 0 information, 5 verbose.</summary>
    public int Level { get; private init; }

    public DateTime Time { get; private init; }

    /// <summary>"Correlation Id": the instance of the task that the event belongs to.</summary>
    public Guid? ActivityId { get; private init; }

    public string Provider { get; private init; } = string.Empty;

    public string LogName { get; private init; } = string.Empty;

    public string Computer { get; private init; } = string.Empty;

    /// <summary>The SID of the account that wrote the event.</summary>
    public string UserSid { get; private init; } = string.Empty;

    /// <summary>The data of the event in its order. A name can be empty.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Fields { get; private init; } = [];

    /// <summary>The whole event, or an empty text for a reader that was opened without texts.</summary>
    public string Xml { get; internal set; } = string.Empty;

    public string Message { get; internal set; } = string.Empty;

    public string LevelText { get; internal set; } = string.Empty;

    public string Category { get; internal set; } = string.Empty;

    public string OpcodeText { get; internal set; } = string.Empty;

    public string KeywordsText { get; internal set; } = string.Empty;

    /// <summary>The first value with this name, or an empty text.</summary>
    public string Field(string name) => Fields.FirstOrDefault(field => field.Key == name).Value ?? string.Empty;

    /// <summary>Reads the XML of an event. The texts of the publisher are added by the log reader.</summary>
    internal static TaskEventRecord Parse(string xml)
    {
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CheckCharacters = false };
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            XElement root = XElement.Load(reader);
            XElement system = root.Element(Ns + "System") ?? throw new FormatException();
            return new TaskEventRecord
            {
                RecordId = (long?)system.Element(Ns + "EventRecordID") ?? 0,
                EventId = (int?)system.Element(Ns + "EventID") ?? 0,
                Level = (int?)system.Element(Ns + "Level") ?? 0,
                Time = ReadTime(system.Element(Ns + "TimeCreated")?.Attribute("SystemTime")?.Value),
                ActivityId = Guid.TryParse(system.Element(Ns + "Correlation")?.Attribute("ActivityID")?.Value, out Guid id) ? id : null,
                Provider = system.Element(Ns + "Provider")?.Attribute("Name")?.Value ?? string.Empty,
                LogName = system.Element(Ns + "Channel")?.Value ?? string.Empty,
                Computer = system.Element(Ns + "Computer")?.Value ?? string.Empty,
                UserSid = system.Element(Ns + "Security")?.Attribute("UserID")?.Value ?? string.Empty,
                Fields = [.. (root.Element(Ns + "EventData")?.Elements(Ns + "Data") ?? []).Select(data => KeyValuePair.Create(data.Attribute("Name")?.Value ?? string.Empty, data.Value))],
                Xml = xml,
            };
        }
        catch (Exception error) when (error is XmlException or FormatException or OverflowException)
        {
            throw new TaskSchedulerException("ReadEvent", InvalidEventData, error);
        }
    }

    private static DateTime ReadTime(string? text) =>
        DateTime.SpecifyKind(DateTimeOffset.Parse(text ?? string.Empty, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).LocalDateTime, DateTimeKind.Unspecified);
}
