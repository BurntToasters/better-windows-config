using System.Diagnostics;
using System.Runtime.InteropServices;
using Bwc.TaskScheduler.History;

namespace Bwc.TaskScheduler.Native;

/// <summary>
/// The only file that changes the Task Scheduler (scripts/check-task-writer.js). Every method needs the ticket that only
/// <see cref="TaskManager"/> can make, after it asked the write policy.
/// </summary>
internal sealed partial class TaskWriter(NativeTaskBackend backend, string? computerName)
{
    private const int ValidateOnly = 1;
    private const int CreateNew = 2;
    private const int UpdateExisting = 4;
    private const int IncludeHidden = 1;
    private const int NoRunningInstance = unchecked((int)0x8004130B); // SCHED_E_TASK_NOT_RUNNING
    private const int StartRefused = unchecked((int)0x800710E0); // ERROR_REQUEST_REFUSED
    private const int BooleanType = 13;
    private static readonly TimeSpan EndLimit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan EndPoll = TimeSpan.FromMilliseconds(100);

    /// <summary>Checks a definition without a write.</summary>
    internal void Validate(TaskManager.WriteTicket ticket, string path, TaskDocument document) =>
        Register(ticket, "Validate", path, document, null, ValidateOnly);

    internal (TaskRecord Stored, int Code) Create(TaskManager.WriteTicket ticket, string path, TaskDocument document, TaskCredential? credential) =>
        Register(ticket, "Create", path, document, credential, CreateNew);

    internal (TaskRecord Stored, int Code) Update(TaskManager.WriteTicket ticket, string path, TaskDocument document, TaskCredential? credential) =>
        Register(ticket, "Save", path, document, credential, UpdateExisting);

    internal TaskRecord SetEnabled(TaskManager.WriteTicket ticket, string path, bool isEnabled) =>
        ChangeTask(ticket, "SetEnabled", path, task =>
        {
            task.Enabled = isEnabled;
            return NativeTaskBackend.ReadTask(task, path);
        });

    /// <summary>
    /// Starts the task and returns false when Windows accepted the call but started nothing (failure mode D1). In that case
    /// the returned instance does not exist, and the last result of the task says that the request was refused.
    /// </summary>
    internal bool Run(TaskManager.WriteTicket ticket, string path) =>
        ChangeTask(ticket, "Run", path, task =>
        {
            if (task.Run(null) is not { } started)
            {
                return false;
            }

            using var instance = new NativeTaskBackend.ComReference<IRunningTask>(started);
            return IsKnown(instance.Value) || task.LastTaskResult != StartRefused;
        });

    /// <summary>Ends all instances and returns whether they ended within the limit.</summary>
    internal bool Stop(TaskManager.WriteTicket ticket, string path) =>
        ChangeTask(ticket, "Stop", path, task =>
        {
            task.Stop(0);
            return WaitForEnd(() => HasEnded(task));
        });

    /// <summary>Ends one instance. An instance that ended before is no error.</summary>
    internal bool StopInstance(TaskManager.WriteTicket ticket, Guid instanceId)
    {
        Demand(ticket);
        return backend.Change("Stop", service =>
        {
            bool isFound = WithInstance(service, instanceId, instance =>
            {
                try
                {
                    instance.Stop();
                }
                catch (COMException error) when (error.HResult == NoRunningInstance)
                {
                    // It ended between the two calls.
                }
            });
            return !isFound || WaitForEnd(() => !WithInstance(service, instanceId, static _ => { }));
        });
    }

    /// <summary>Deletes a task and returns whether it was running. Its program can go on (failure mode D6).</summary>
    internal bool Delete(TaskManager.WriteTicket ticket, string path)
    {
        Demand(ticket);
        return backend.Change("Delete", service => NativeTaskBackend.WithFolder(service, TaskPaths.ParentOf(path), folder =>
        {
            string name = TaskPaths.NameOf(path);
            bool wasRunning;
            using (var task = new NativeTaskBackend.ComReference<IRegisteredTask>(folder.GetTask(name)))
            {
                wasRunning = !HasEnded(task.Value);
            }

            folder.DeleteTask(name, 0);
            return wasRunning;
        }));
    }

    internal void CreateFolder(TaskManager.WriteTicket ticket, string path)
    {
        Demand(ticket);
        _ = backend.Change("CreateFolder", service => NativeTaskBackend.WithFolder(service, TaskPaths.ParentOf(path), parent =>
        {
            using var made = new NativeTaskBackend.ComReference<ITaskFolder>(parent.CreateFolder(TaskPaths.NameOf(path), null));
            return true;
        }));
    }

    internal void DeleteFolder(TaskManager.WriteTicket ticket, string path)
    {
        Demand(ticket);
        _ = backend.Change("DeleteFolder", service => NativeTaskBackend.WithFolder(service, TaskPaths.ParentOf(path), parent =>
        {
            parent.DeleteFolder(TaskPaths.NameOf(path), 0);
            return true;
        }));
    }

    /// <summary>Turns the event log of the history on or off for the whole computer.</summary>
    internal void SetHistoryEnabled(TaskManager.WriteTicket ticket, bool isEnabled)
    {
        Demand(ticket);
        if (computerName is not null)
        {
            throw new InvalidOperationException("The history of another computer cannot be changed.");
        }

        using EventLogHandle config = EventLogInterop.EvtOpenChannelConfig(EventLogHandle.None, EventLogReader.HistoryLog, 0);
        var value = new EventLogInterop.EventVariant { Value = isEnabled ? 1 : 0, Type = BooleanType };
        if (config.IsInvalid
            || !EvtSetChannelConfigProperty(config, EventLogInterop.ConfigEnabled, 0, in value)
            || !EvtSaveChannelConfig(config, 0))
        {
            throw new TaskSchedulerException("SetHistory", EventLogInterop.LastResult());
        }
    }

    private static void Demand(TaskManager.WriteTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        if (!ticket.IsManagerIssued)
        {
            throw new InvalidOperationException("Only the task manager can make changes.");
        }
    }

    // The folder is opened first, because Windows makes a missing folder without a question (failure mode C12).
    private (TaskRecord Stored, int Code) Register(TaskManager.WriteTicket ticket, string operation, string path, TaskDocument document, TaskCredential? credential, int flags)
    {
        Demand(ticket);
        string xml = document.ToXml();
        int logonType = (int)document.Principal.LogonType;
        return backend.Change(operation, service => NativeTaskBackend.WithFolder(service, TaskPaths.ParentOf(path), folder =>
        {
            PasswordVariant password = MakePassword(credential);
            try
            {
                int code = folder.RegisterTask(TaskPaths.NameOf(path), xml, flags, credential?.Account, password, logonType, null, out IRegisteredTask? registered);
                Marshal.ThrowExceptionForHR(code);
                return (registered is null ? new TaskRecord(path) : ReadBack(registered, path), code);
            }
            finally
            {
                Marshal.ZeroFreeBSTR(password.Text);
            }
        }));
    }

    // The task is saved at this point, so an error of the read is no error of the save (failure mode C15).
    private static TaskRecord ReadBack(IRegisteredTask registered, string path)
    {
        using var task = new NativeTaskBackend.ComReference<IRegisteredTask>(registered);
        try
        {
            return NativeTaskBackend.ReadTask(task.Value, task.Value.Path);
        }
        catch (Exception error) when (NativeTaskBackend.IsComError(error))
        {
            return new TaskRecord(path) { ErrorCode = error.HResult };
        }
    }

    private static unsafe PasswordVariant MakePassword(TaskCredential? credential)
    {
        if (credential is null)
        {
            return default;
        }

        fixed (char* characters = credential.Password)
        {
            nint text = SysAllocStringLen(characters, credential.Password.Length);
            return text == 0 ? throw new OutOfMemoryException() : new PasswordVariant { Type = PasswordVariant.StringType, Text = text };
        }
    }

    private T ChangeTask<T>(TaskManager.WriteTicket ticket, string operation, string path, Func<IRegisteredTask, T> change)
    {
        Demand(ticket);
        return backend.Change(operation, service => NativeTaskBackend.WithFolder(service, TaskPaths.ParentOf(path), folder =>
        {
            using var task = new NativeTaskBackend.ComReference<IRegisteredTask>(folder.GetTask(TaskPaths.NameOf(path)));
            return change(task.Value);
        }));
    }

    private static bool WithInstance(ITaskService service, Guid instanceId, Action<IRunningTask> action)
    {
        using var tasks = new NativeTaskBackend.ComReference<IRunningTaskCollection>(service.GetRunningTasks(IncludeHidden));
        int count = tasks.Value.Count;
        for (int index = 1; index <= count; index++)
        {
            using var task = new NativeTaskBackend.ComReference<IRunningTask>(tasks.Value.GetItem(index));
            if (Guid.TryParse(task.Value.InstanceGuid, out Guid id) && id == instanceId)
            {
                action(task.Value);
                return true;
            }
        }

        return false;
    }

    // Reading the state of an instance that does not exist or ended is an error.
    private static bool IsKnown(IRunningTask instance)
    {
        try
        {
            return (TaskRunState)instance.State is TaskRunState.Running or TaskRunState.Queued;
        }
        catch (COMException error) when (error.HResult == NoRunningInstance)
        {
            return false;
        }
    }

    // A disabled task can still run, so the instances count, too. The list of instances leaves out the ones that wait.
    private static bool HasEnded(IRegisteredTask task)
    {
        using var instances = new NativeTaskBackend.ComReference<IRunningTaskCollection>(task.GetInstances(0));
        return instances.Value.Count == 0 && (TaskRunState)task.State is not (TaskRunState.Running or TaskRunState.Queued);
    }

    private static bool WaitForEnd(Func<bool> hasEnded)
    {
        for (long start = Stopwatch.GetTimestamp(); Stopwatch.GetElapsedTime(start) < EndLimit; Thread.Sleep(EndPoll))
        {
            if (hasEnded())
            {
                return true;
            }
        }

        return hasEnded();
    }

    [LibraryImport("oleaut32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial nint SysAllocStringLen(char* text, int length);

    [LibraryImport("wevtapi.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EvtSetChannelConfigProperty(EventLogHandle config, int property, int flags, in EventLogInterop.EventVariant value);

    [LibraryImport("wevtapi.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EvtSaveChannelConfig(EventLogHandle config, int flags);
}
