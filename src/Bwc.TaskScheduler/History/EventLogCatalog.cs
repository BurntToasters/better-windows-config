using System.Runtime.InteropServices;
using Bwc.TaskScheduler.Native;
using static Bwc.TaskScheduler.Native.EventLogInterop;

namespace Bwc.TaskScheduler.History;

/// <summary>
/// The logs of this computer and their sources, for the editor of an event trigger, and the check of a query. It only reads
/// (docs/failure-modes/taskschd-editor.md, C11 and C12).
/// </summary>
public static class EventLogCatalog
{
    private const int NoMoreItems = 259;
    private const int InsufficientBuffer = 122;
    private const int NameLength = 512;
    private const int PublisherList = 19; // EvtChannelPublisherList
    private const int StringArray = 1 | 128; // EvtVarTypeString and EVT_VARIANT_TYPE_ARRAY

    /// <summary>The names of all logs, sorted.</summary>
    public static IReadOnlyList<string> GetLogs(CancellationToken cancellationToken = default)
    {
        using EventLogHandle logs = EvtOpenChannelEnum(EventLogHandle.None, 0);
        if (logs.IsInvalid)
        {
            throw new TaskSchedulerException("ReadLogs", LastResult());
        }

        var names = new List<string>();
        char[] buffer = new char[NameLength];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (EvtNextChannelPath(logs, buffer.Length, buffer, out int used))
            {
                names.Add(new string(buffer, 0, Math.Max(0, used - 1)));
                continue;
            }

            int error = Marshal.GetLastPInvokeError();
            if (error == InsufficientBuffer && used > buffer.Length)
            {
                buffer = new char[used];
                continue;
            }

            return error == NoMoreItems
                ? [.. names.Order(StringComparer.CurrentCultureIgnoreCase)]
                : throw new TaskSchedulerException("ReadLogs", Marshal.GetHRForLastWin32Error());
        }
    }

    /// <summary>The sources that write to a log, sorted. A log that does not exist has none.</summary>
    public static IReadOnlyList<string> GetSources(string log)
    {
        ArgumentException.ThrowIfNullOrEmpty(log);
        using EventLogHandle config = EvtOpenChannelConfig(EventLogHandle.None, log, 0);
        if (config.IsInvalid || EvtGetChannelConfigProperty(config, PublisherList, 0, 0, 0, out int size) || Marshal.GetLastPInvokeError() != InsufficientBuffer)
        {
            return [];
        }

        nint buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!EvtGetChannelConfigProperty(config, PublisherList, 0, size, buffer, out _))
            {
                return [];
            }

            EventVariant value = Marshal.PtrToStructure<EventVariant>(buffer);
            return value.Type != StringArray
                ? []
                : [.. Enumerable.Range(0, value.Count)
                    .Select(index => Marshal.PtrToStringUni(Marshal.ReadIntPtr((nint)value.Value, index * nint.Size)) ?? string.Empty)
                    .Where(name => name.Length > 0)
                    .Order(StringComparer.CurrentCultureIgnoreCase)];
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>
    /// Asks Windows whether it takes a query. The exception has the reason. A query for a log that this user may not read is
    /// taken, because the Task Scheduler reads it with its own rights.
    /// </summary>
    public static void CheckQuery(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        const int AccessDenied = unchecked((int)0x80070005);
        using EventLogHandle result = EvtQuery(EventLogHandle.None, null, query, QueryChannel);
        if (result.IsInvalid && LastResult() is var code && code != AccessDenied)
        {
            throw new TaskSchedulerException("CheckQuery", code);
        }
    }
}
