using System.Globalization;
using Bwc.TaskScheduler.History;
using Bwc.TaskScheduler.Native;

namespace Bwc.TaskScheduler;

/// <summary>The only public implementation of <see cref="ITaskManager"/>.</summary>
public sealed class TaskManager : ITaskManager
{
    private const int HistoryPage = 500;
    private const int InvalidName = unchecked((int)0x8007007B); // ERROR_INVALID_NAME
    private static readonly object TicketAuthority = new();
    private readonly string? _target;
    private readonly ITaskBackend _backend;
    private readonly TaskWriter _writer;
    private readonly ITaskWritePolicy _writePolicy;
    private readonly WriteTicket _writeTicket = new(TicketAuthority);
    private readonly Lock _writing = new();

    /// <summary>
    /// Binds the manager to a computer. Every spelling of this computer gives the local connection. The connection itself is
    /// made by the first call. The E2E build refuses every change without an own policy.
    /// </summary>
    public TaskManager(string? computerName = null, ITaskWritePolicy? writePolicy = null)
        : this(ComputerNames.Normalize(computerName), writePolicy, shownName: null)
    {
    }

    private TaskManager(string? target, ITaskWritePolicy? writePolicy, string? shownName)
    {
        _target = target;
        ComputerName = shownName ?? target;
        var backend = new NativeTaskBackend(target);
        _backend = backend;
        _writer = new TaskWriter(backend, ComputerName);
#if BWC_E2E
        _writePolicy = writePolicy ?? new DenyAllTaskWritePolicy();
#else
        _writePolicy = writePolicy ?? new ShippingTaskWritePolicy();
#endif
    }

#if BWC_E2E
    /// <summary>
    /// This computer, shown as another one. A test of the read-only window then needs no second computer.
    /// </summary>
    public static TaskManager CreateStandIn(string name) => new(null, new DenyAllTaskWritePolicy(), name);
#endif

    public string? ComputerName { get; }

    public bool IsRemote => ComputerName is not null;

    public TaskFolderRecord GetFolders(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _backend.GetFolders(cancellationToken);
    }

    public IReadOnlyList<TaskRecord> GetTasks(string folderPath, CancellationToken cancellationToken = default)
    {
        TaskPaths.Demand(folderPath);
        cancellationToken.ThrowIfCancellationRequested();
        return _backend.GetTasks(folderPath, cancellationToken);
    }

    public TaskRecord GetTask(string path, CancellationToken cancellationToken = default)
    {
        TaskPaths.Demand(path);
        cancellationToken.ThrowIfCancellationRequested();
        return _backend.GetTask(path);
    }

    public IReadOnlyList<RunningTaskRecord> GetRunningTasks(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _backend.GetRunningTasks(cancellationToken);
    }

    public bool IsHistoryEnabled() => EventLogReader.ReadEnabled(_target, EventLogReader.HistoryLog);

    public ITaskHistory OpenHistory(string path)
    {
        TaskPaths.Demand(path);
        return new EventLogReader(_target, EventLogReader.HistoryLog, EventLogReader.QueryForField("TaskName", path));
    }

    public TaskRunHistory GetRunHistory(TimeSpan period, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(period, TimeSpan.Zero);
        string ids = string.Join(" or ", TaskRunHistoryRecord.EventIds.Select(id => $"EventID={id}"));
        string age = ((long)period.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
        using var log = new EventLogReader(_target, EventLogReader.HistoryLog, $"*[System[({ids}) and TimeCreated[timediff(@SystemTime) <= {age}]]]", withTexts: false);
        var events = new List<TaskEventRecord>();
        while (log.ReadNext(HistoryPage, cancellationToken) is { Count: > 0 } page)
        {
            events.AddRange(page);
        }

        // Read after the log, so that a run that ended meanwhile is not shown as running.
        HashSet<Guid> running = [.. GetRunningTasks(cancellationToken).Select(task => task.InstanceId)];
        DateTime? oldest = EventLogReader.ReadOldestTime(_target, EventLogReader.HistoryLog);
        return new TaskRunHistory([.. TaskRunHistoryRecord.FromEvents(events, running)], oldest);
    }

    public void Validate(string path, TaskDocument document)
    {
        TaskPaths.Demand(path);
        ArgumentNullException.ThrowIfNull(document);
        Demand(TaskWriteOperation.Validate, path);
        _writer.Validate(_writeTicket, path, document);
    }

    public TaskWriteResult Create(string folderPath, string name, TaskDocument document, TaskCredential? credential = null)
    {
        string path = NewPath(TaskWriteOperation.Create, folderPath, name);
        DemandSave(TaskWriteOperation.Create, path, document, credential);
        lock (_writing)
        {
            return Result(document, _writer.Create(_writeTicket, path, document, credential));
        }
    }

    public TaskWriteResult Replace(string path, TaskDocument document, TaskCredential? credential = null)
    {
        DemandSave(TaskWriteOperation.Replace, path, document, credential);
        lock (_writing)
        {
            return Result(document, _writer.Update(_writeTicket, path, document, credential));
        }
    }

    public TaskWriteResult Save(string path, string original, TaskDocument document, TaskCredential? credential = null)
    {
        ArgumentNullException.ThrowIfNull(original);
        DemandSave(TaskWriteOperation.Save, path, document, credential);
        lock (_writing)
        {
            TaskRecord current = _backend.GetTask(path);
            return current.Xml != original ? throw new TaskConflictException(current)
                : document.ToXml() == original && credential is null ? new TaskWriteResult(current, [])
                : Result(document, _writer.Update(_writeTicket, path, document, credential));
        }
    }

    public TaskRecord SetEnabled(string path, bool isEnabled) => Change(TaskWriteOperation.SetEnabled, path, () => _writer.SetEnabled(_writeTicket, path, isEnabled));

    public bool Run(string path) => Change(TaskWriteOperation.Run, path, () => _writer.Run(_writeTicket, path));

    public bool Stop(string path) => Change(TaskWriteOperation.Stop, path, () => _writer.Stop(_writeTicket, path));

    public bool StopInstance(Guid instanceId) =>
        GetRunningTasks().FirstOrDefault(task => task.InstanceId == instanceId) is not { } instance
            || Change(TaskWriteOperation.Stop, instance.Path, () => _writer.StopInstance(_writeTicket, instanceId));

    public bool Delete(string path) => Change(TaskWriteOperation.Delete, path, () => _writer.Delete(_writeTicket, path));

    public void CreateFolder(string parentPath, string name)
    {
        string path = NewPath(TaskWriteOperation.CreateFolder, parentPath, name);
        Demand(TaskWriteOperation.CreateFolder, path);
        lock (_writing)
        {
            _writer.CreateFolder(_writeTicket, path);
        }
    }

    public void DeleteFolder(string path)
    {
        TaskPaths.Demand(path);
        if (TaskPaths.NameOf(path).Length == 0)
        {
            throw new ArgumentException("The root folder cannot be deleted.", nameof(path));
        }

        Demand(TaskWriteOperation.DeleteFolder, path);
        lock (_writing)
        {
            _writer.DeleteFolder(_writeTicket, path);
        }
    }

    public void SetHistoryEnabled(bool isEnabled)
    {
        Demand(TaskWriteOperation.SetHistory, TaskPaths.Root);
        lock (_writing)
        {
            _writer.SetHistoryEnabled(_writeTicket, isEnabled);
        }
    }

    private static TaskWriteResult Result(TaskDocument document, (TaskRecord Stored, int Code) written) =>
        new(written.Stored, written.Stored.ErrorCode == 0 ? TaskComparison.Compare(document.ToXml(), written.Stored.Xml) : [], written.Code);

    private static string NewPath(TaskWriteOperation operation, string folderPath, string name)
    {
        TaskPaths.Demand(folderPath);
        return TaskPaths.IsValidName(name) ? TaskPaths.Combine(folderPath, name) : throw new TaskSchedulerException(operation.ToString(), InvalidName);
    }

    // Starting and ending can take seconds, so they do not wait for a save.
    private T Change<T>(TaskWriteOperation operation, string path, Func<T> change)
    {
        TaskPaths.Demand(path);
        Demand(operation, path);
        if (operation is TaskWriteOperation.Run or TaskWriteOperation.Stop)
        {
            return change();
        }

        lock (_writing)
        {
            return change();
        }
    }

    private void DemandSave(TaskWriteOperation operation, string path, TaskDocument document, TaskCredential? credential)
    {
        TaskPaths.Demand(path);
        ArgumentNullException.ThrowIfNull(document);
        Demand(operation, path, credential is not null);
        if (credential is null && document.Principal.LogonType is TaskLogonType.Password or TaskLogonType.InteractiveTokenOrPassword)
        {
            throw new TaskCredentialRequiredException(document.Principal.UserId);
        }
    }

    private void Demand(TaskWriteOperation operation, string path, bool hasPassword = false) =>
        _writePolicy.DemandAllowed(new TaskWriteRequest(operation, ComputerName, path, hasPassword));

    /// <summary>The permission that the writer needs. Only this class can make a valid one.</summary>
    internal sealed class WriteTicket
    {
        internal WriteTicket(object authority) => IsManagerIssued = ReferenceEquals(authority, TicketAuthority);

        internal bool IsManagerIssued { get; }
    }
}
