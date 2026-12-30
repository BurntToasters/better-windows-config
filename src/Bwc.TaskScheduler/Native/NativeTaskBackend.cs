using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Bwc.TaskScheduler.Native;

/// <summary>
/// Reads the Task Scheduler of one computer. The connection is the only COM object that stays between two calls. All other
/// objects are released at once and not by the garbage collector (failure modes A8 and A9).
/// </summary>
internal sealed partial class NativeTaskBackend(string? computerName) : ITaskBackend
{
    private const int IncludeHidden = 1;
    private static readonly Guid ServiceClass = new("0F87369F-A4E5-4CFC-BD3E-73E6154572DD");

    // The answers of Windows when the service behind an old connection is gone.
    private static readonly HashSet<int> DeadConnection =
    [
        unchecked((int)0x800706BA), // RPC_S_SERVER_UNAVAILABLE
        unchecked((int)0x800706BE), // RPC_S_CALL_FAILED
        unchecked((int)0x800706BF), // RPC_S_CALL_FAILED_DNE
        unchecked((int)0x80010108), // RPC_E_DISCONNECTED
        unchecked((int)0x800401FD), // CO_E_OBJNOTCONNECTED
        unchecked((int)0x80041315), // SCHED_E_SERVICE_NOT_RUNNING
    ];

    // Windows gives these dates for "never" (failure mode A10).
    private static readonly double[] NoTimes = [0, new DateTime(1999, 11, 30).ToOADate()];

    private readonly Lock _connecting = new();
    private ITaskService? _service;

    public TaskFolderRecord GetFolders(CancellationToken cancellationToken) =>
        Read("GetFolders", service => WithFolder(service, TaskPaths.Root, root => ReadFolder(root, cancellationToken)));

    public IReadOnlyList<TaskRecord> GetTasks(string folderPath, CancellationToken cancellationToken) =>
        Read("GetTasks", service => WithFolder(service, folderPath, folder =>
        {
            var records = new List<TaskRecord>();
            using var tasks = new ComReference<IRegisteredTaskCollection>(folder.GetTasks(IncludeHidden));
            int count = tasks.Value.Count;
            for (int index = 1; index <= count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                records.Add(ReadListedTask(tasks.Value, index, folderPath));
            }

            return records;
        }));

    public TaskRecord GetTask(string path) =>
        Read("GetTask", service => WithFolder(service, TaskPaths.Root, root =>
        {
            using var task = new ComReference<IRegisteredTask>(root.GetTask(path));
            return ReadTask(task.Value, task.Value.Path);
        }));

    public IReadOnlyList<RunningTaskRecord> GetRunningTasks(CancellationToken cancellationToken) =>
        Read("GetRunningTasks", service =>
        {
            var records = new List<RunningTaskRecord>();
            using var tasks = new ComReference<IRunningTaskCollection>(service.GetRunningTasks(IncludeHidden));
            int count = tasks.Value.Count;
            for (int index = 1; index <= count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ReadRunningTask(service, tasks.Value, index) is { } record)
                {
                    records.Add(record);
                }
            }

            return records;
        });

    /// <summary>
    /// Runs one read. When Windows says that the connection is dead, it is made again and the read runs a second time. This
    /// is only for reads: a change could have worked before the answer was lost.
    /// </summary>
    private T Read<T>(string operation, Func<ITaskService, T> read) => Call(operation, read, isRepeatable: true);

    /// <summary>Runs one change. It is called once, and only <see cref="TaskWriter"/> uses this.</summary>
    internal T Change<T>(string operation, Func<ITaskService, T> change) => Call(operation, change, isRepeatable: false);

    private T Call<T>(string operation, Func<ITaskService, T> call, bool isRepeatable)
    {
        for (bool first = isRepeatable; ; first = false)
        {
            ITaskService service = Connect();
            try
            {
                return call(service);
            }
            catch (Exception error) when (IsComError(error))
            {
                if (DeadConnection.Contains(error.HResult))
                {
                    Forget(service);
                    if (first)
                    {
                        continue;
                    }
                }

                (string? element, string? value) = RefusedPart(error.Message);
                throw new TaskSchedulerException(operation, error.HResult, error) { Element = element, Value = value };
            }
        }
    }

    private ITaskService Connect()
    {
        lock (_connecting)
        {
            if (_service is not null)
            {
                return _service;
            }

            ITaskService? service = null;
            try
            {
                service = (ITaskService)Activator.CreateInstance(Type.GetTypeFromCLSID(ServiceClass, throwOnError: true)!)!;
                service.Connect(computerName, null, null, null);
                _service = service;
                return service;
            }
            catch (Exception error) when (IsComError(error))
            {
                if (service is not null)
                {
                    _ = Marshal.ReleaseComObject(service);
                }

                throw new TaskSchedulerException("Connect", error.HResult, error);
            }
        }
    }

    // Another thread can still use the old connection, so it is left to the garbage collector.
    private void Forget(ITaskService dead)
    {
        lock (_connecting)
        {
            if (ReferenceEquals(_service, dead))
            {
                _service = null;
            }
        }
    }

    internal static T WithFolder<T>(ITaskService service, string path, Func<ITaskFolder, T> read)
    {
        using var folder = new ComReference<ITaskFolder>(service.GetFolder(path));
        return read(folder.Value);
    }

    private static TaskFolderRecord ReadFolder(ITaskFolder folder, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string path = folder.Path;
        var children = new List<TaskFolderRecord>();
        try
        {
            using var folders = new ComReference<ITaskFolderCollection>(folder.GetFolders(0));
            int count = folders.Value.Count;
            for (int index = 1; index <= count; index++)
            {
                using var child = new ComReference<ITaskFolder>(folders.Value.GetItem(index));
                children.Add(ReadFolder(child.Value, cancellationToken));
            }

            return new TaskFolderRecord(path, children);
        }
        catch (Exception error) when (IsComError(error) && path != TaskPaths.Root && !DeadConnection.Contains(error.HResult))
        {
            return new TaskFolderRecord(path, children, error.HResult);
        }
    }

    private static TaskRecord ReadListedTask(IRegisteredTaskCollection tasks, int index, string folderPath)
    {
        string path = TaskPaths.CombineUnknown(folderPath, index);
        try
        {
            using var task = new ComReference<IRegisteredTask>(tasks.GetItem(index));
            path = task.Value.Path;
            return ReadTask(task.Value, path);
        }
        catch (Exception error) when (IsComError(error) && !DeadConnection.Contains(error.HResult))
        {
            return new TaskRecord(path) { ErrorCode = error.HResult };
        }
    }

    internal static TaskRecord ReadTask(IRegisteredTask task, string path)
    {
        string xml = task.Xml;
        return new TaskRecord(path)
        {
            State = (TaskRunState)task.State,
            IsEnabled = task.Enabled,
            IsHidden = TaskDocument.ReadHidden(xml),
            LastRun = ToTime(task.LastRunTime),
            NextRun = ToTime(task.NextRunTime),
            LastResult = task.LastTaskResult,
            MissedRuns = task.NumberOfMissedRuns,
            Xml = xml,
        };
    }

    // An instance that ends during the read is left out.
    private static RunningTaskRecord? ReadRunningTask(ITaskService service, IRunningTaskCollection tasks, int index)
    {
        try
        {
            using var running = new ComReference<IRunningTask>(tasks.GetItem(index));
            string path = running.Value.Path;
            return new RunningTaskRecord(Guid.Parse(running.Value.InstanceGuid), path)
            {
                State = (TaskRunState)running.Value.State,
                CurrentAction = running.Value.CurrentAction ?? string.Empty,
                Started = ReadLastRun(service, path),
            };
        }
        catch (Exception error) when ((IsComError(error) && !DeadConnection.Contains(error.HResult)) || error is FormatException)
        {
            return null;
        }
    }

    private static DateTime? ReadLastRun(ITaskService service, string path)
    {
        try
        {
            return WithFolder(service, TaskPaths.Root, root =>
            {
                using var task = new ComReference<IRegisteredTask>(root.GetTask(path));
                return ToTime(task.Value.LastRunTime);
            });
        }
        catch (Exception error) when (IsComError(error) && !DeadConnection.Contains(error.HResult))
        {
            return null;
        }
    }

    // For a wrong definition Windows gives "(line,column):element:value" (failure mode C7).
    private static (string? Element, string? Value) RefusedPart(string message)
    {
        Match match = RefusedDefinition().Match(message);
        return match.Success ? (match.Groups["element"].Value, match.Groups["value"].Value.Trim()) : (null, null);
    }

    [GeneratedRegex(@"\([0-9]+,[0-9]+\):(?<element>[A-Za-z_][\w.-]*):(?<value>.*)", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex RefusedDefinition();

    // The runtime turns some codes into its own exceptions, for example 0x80070002 into FileNotFoundException.
    internal static bool IsComError(Exception error) =>
        error is COMException or IOException or UnauthorizedAccessException or ArgumentException or InvalidCastException or NotImplementedException or OutOfMemoryException;

    private static DateTime? ToTime(double date) => NoTimes.Contains(date) ? null : DateTime.SpecifyKind(DateTime.FromOADate(date), DateTimeKind.Unspecified);

    internal readonly struct ComReference<T>(T value) : IDisposable
        where T : class
    {
        internal T Value { get; } = value;

        public void Dispose() => _ = Marshal.ReleaseComObject(Value);
    }
}
