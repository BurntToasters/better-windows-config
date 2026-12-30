using System.Runtime.InteropServices;
using Bwc.TaskScheduler.Native;
using static Bwc.TaskScheduler.Native.EventLogInterop;

namespace Bwc.TaskScheduler.History;

/// <summary>
/// Reads one event log with a query. One object is used by one thread at a time
/// (docs/failure-modes/taskschd-history.md).
/// </summary>
internal sealed class EventLogReader : ITaskHistory
{
    internal const string HistoryLog = "Microsoft-Windows-TaskScheduler/Operational";
    private const int NoMoreItems = 259;
    private const int Cancelled = 1223;
    private const int InsufficientBuffer = 122;
    private const int BatchSize = 64;
    private const int FirstBufferLength = 1024;

    // The text is there, but a part of it could not be filled in (ERROR_EVT_UNRESOLVED_VALUE_INSERT and the next two).
    private static readonly int[] PartialText = [15029, 15030, 15031];

    private readonly EventLogHandle _session;
    private readonly EventLogHandle _query;
    private readonly bool _withTexts;
    private readonly Dictionary<string, EventLogHandle> _publishers = new(StringComparer.Ordinal);
    private bool _isDisposed;

    /// <summary>Opens the result set. Without texts, only the XML of the events is read, which is much faster.</summary>
    internal EventLogReader(string? computerName, string logName, string query, bool withTexts = true, bool newestFirst = true)
    {
        _withTexts = withTexts;
        _session = OpenSession(computerName);
        _query = EvtQuery(_session, logName, query, QueryChannel | (newestFirst ? QueryNewestFirst : 0));
        if (_query.IsInvalid)
        {
            int code = LastResult();
            CloseSession(_session);
            throw new TaskSchedulerException("ReadHistory", code);
        }
    }

    /// <summary>A query for the events whose data has this value under this name (B2).</summary>
    internal static string QueryForField(string name, string value) => value.Contains('"')
        ? throw new ArgumentException("A quotation mark cannot be part of the query.", nameof(value))
        : $"*[EventData[Data[@Name=\"{name}\"]=\"{value}\"]]";

    /// <summary>True when the log records events.</summary>
    internal static bool ReadEnabled(string? computerName, string logName)
    {
        EventLogHandle session = OpenSession(computerName);
        try
        {
            using EventLogHandle config = EvtOpenChannelConfig(session, logName, 0);
            return !config.IsInvalid && EvtGetChannelConfigProperty(config, ConfigEnabled, 0, Marshal.SizeOf<EventVariant>(), out EventVariant value, out _)
                ? value.Boolean
                : throw new TaskSchedulerException("ReadHistoryState", LastResult());
        }
        finally
        {
            CloseSession(session);
        }
    }

    /// <summary>The time of the oldest event, or null when the log is empty.</summary>
    internal static DateTime? ReadOldestTime(string? computerName, string logName)
    {
        using var log = new EventLogReader(computerName, logName, "*", withTexts: false, newestFirst: false);
        return log.ReadNext(1).FirstOrDefault()?.Time;
    }

    public IReadOnlyList<TaskEventRecord> ReadNext(int count, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        cancellationToken.ThrowIfCancellationRequested();
        var records = new List<TaskEventRecord>();
        using CancellationTokenRegistration registration = cancellationToken.Register(() => EvtCancel(_query));
        while (records.Count < count && ReadBatch(Math.Min(BatchSize, count - records.Count), cancellationToken) is { Count: > 0 } batch)
        {
            records.AddRange(batch);
        }

        return records;
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        foreach (EventLogHandle publisher in _publishers.Values)
        {
            publisher.Dispose();
        }

        _query.Dispose();
        CloseSession(_session);
    }

    private List<TaskEventRecord> ReadBatch(int size, CancellationToken cancellationToken)
    {
        var events = new nint[size];
        if (!EvtNext(_query, size, events, Infinite, 0, out int returned))
        {
            int error = Marshal.GetLastPInvokeError();
            cancellationToken.ThrowIfCancellationRequested();
            return error switch
            {
                NoMoreItems => [],
                Cancelled => throw new OperationCanceledException(cancellationToken),
                _ => throw new TaskSchedulerException("ReadHistory", Marshal.GetHRForLastWin32Error()),
            };
        }

        EventLogHandle[] handles = [.. events.Take(returned).Select(value => new EventLogHandle(value))];
        try
        {
            var records = new List<TaskEventRecord>(returned);
            foreach (EventLogHandle handle in handles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                records.Add(Read(handle));
            }

            return records;
        }
        finally
        {
            foreach (EventLogHandle handle in handles)
            {
                handle.Dispose();
            }
        }
    }

    private TaskEventRecord Read(EventLogHandle handle)
    {
        TaskEventRecord record = TaskEventRecord.Parse(RenderXmlText(handle));
        if (!_withTexts)
        {
            // A large log would fill the memory with it (failure mode B3).
            record.Xml = string.Empty;
            return record;
        }

        EventLogHandle publisher = Publisher(record.Provider);
        record.Message = Format(publisher, handle, MessagePart.Event);
        record.LevelText = Format(publisher, handle, MessagePart.Level);
        record.Category = Format(publisher, handle, MessagePart.Task);
        record.OpcodeText = Format(publisher, handle, MessagePart.Opcode);
        record.KeywordsText = Format(publisher, handle, MessagePart.Keyword).Replace("\0", ", ", StringComparison.Ordinal);
        return record;
    }

    private EventLogHandle Publisher(string name)
    {
        if (!_publishers.TryGetValue(name, out EventLogHandle? publisher))
        {
            publisher = EvtOpenPublisherMetadata(_session, name, null, 0, 0);
            _publishers.Add(name, publisher);
        }

        return publisher;
    }

    // The size is in bytes here and in characters for the message.
    private static string RenderXmlText(EventLogHandle handle)
    {
        var buffer = new char[FirstBufferLength];
        int used;
        while (!EvtRender(0, handle, RenderXml, buffer.Length * sizeof(char), buffer, out used, out _))
        {
            if (Marshal.GetLastPInvokeError() != InsufficientBuffer)
            {
                throw new TaskSchedulerException("ReadEvent", LastResult());
            }

            buffer = new char[(used / sizeof(char)) + 1];
        }

        return new string(buffer, 0, used / sizeof(char)).TrimEnd('\0');
    }

    private static string Format(EventLogHandle publisher, EventLogHandle handle, MessagePart part)
    {
        if (publisher.IsInvalid)
        {
            return string.Empty;
        }

        var buffer = new char[FirstBufferLength];
        int used;
        while (!EvtFormatMessage(publisher, handle, 0, 0, 0, part, buffer.Length, buffer, out used))
        {
            int error = Marshal.GetLastPInvokeError();
            if (PartialText.Contains(error))
            {
                break;
            }

            if (error != InsufficientBuffer)
            {
                return string.Empty;
            }

            buffer = new char[used + 1];
        }

        return new string(buffer, 0, Math.Min(used, buffer.Length)).TrimEnd('\0');
    }

    private static EventLogHandle OpenSession(string? computerName)
    {
        if (computerName is null)
        {
            return EventLogHandle.None;
        }

        nint server = Marshal.StringToHGlobalUni(computerName);
        try
        {
            EventLogHandle session = EvtOpenSession(LoginRpc, new RpcLogin { Server = server }, 0, 0);
            return session.IsInvalid ? throw new TaskSchedulerException("Connect", LastResult()) : session;
        }
        finally
        {
            Marshal.FreeHGlobal(server);
        }
    }

    private static void CloseSession(EventLogHandle session)
    {
        if (!ReferenceEquals(session, EventLogHandle.None))
        {
            session.Dispose();
        }
    }
}
