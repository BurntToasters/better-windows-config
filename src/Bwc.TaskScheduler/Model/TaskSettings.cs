namespace Bwc.TaskScheduler;

/// <summary>What happens when a task should start while it already runs, with the numbers of Windows.</summary>
public enum TaskInstancesPolicy
{
    Parallel = 0,
    Queue = 1,
    IgnoreNew = 2,
    StopExisting = 3,
}

/// <summary>Conditions and settings of a task. A missing element has the default of Windows.</summary>
public sealed class TaskSettings
{
    private static readonly TaskDuration DefaultTimeLimit = TaskDuration.Parse("PT72H");
    private readonly XmlPart _part;
    private readonly XmlPart _idle;
    private readonly XmlPart _network;
    private readonly XmlPart _restart;

    internal TaskSettings(XmlPart part)
    {
        _part = part;
        _idle = part.Child("IdleSettings", "Duration", "WaitTimeout", "StopOnIdleEnd", "RestartOnIdle");
        _network = part.Child("NetworkSettings", "Name", "Id");
        _restart = part.Child("RestartOnFailure", "Interval", "Count");
    }

    public bool IsEnabled
    {
        get => _part.Flag("Enabled", true);
        set => _part.SetFlag("Enabled", value, true);
    }

    public bool IsHidden
    {
        get => _part.Flag("Hidden", false);
        set => _part.SetFlag("Hidden", value, false);
    }

    public bool AllowDemandStart
    {
        get => _part.Flag("AllowStartOnDemand", true);
        set => _part.SetFlag("AllowStartOnDemand", value, true);
    }

    /// <summary>"If the running task does not end when requested, force it to stop".</summary>
    public bool AllowHardTerminate
    {
        get => _part.Flag("AllowHardTerminate", true);
        set => _part.SetFlag("AllowHardTerminate", value, true);
    }

    /// <summary>"Start the task only if the computer is on AC power".</summary>
    public bool OnlyOnMainsPower
    {
        get => _part.Flag("DisallowStartIfOnBatteries", true);
        set => _part.SetFlag("DisallowStartIfOnBatteries", value, true);
    }

    /// <summary>"Stop if the computer switches to battery power".</summary>
    public bool StopOnBattery
    {
        get => _part.Flag("StopIfGoingOnBatteries", true);
        set => _part.SetFlag("StopIfGoingOnBatteries", value, true);
    }

    public bool WakeToRun
    {
        get => _part.Flag("WakeToRun", false);
        set => _part.SetFlag("WakeToRun", value, false);
    }

    /// <summary>"Run task as soon as possible after a scheduled start is missed".</summary>
    public bool StartWhenAvailable
    {
        get => _part.Flag("StartWhenAvailable", false);
        set => _part.SetFlag("StartWhenAvailable", value, false);
    }

    public bool OnlyIfIdle
    {
        get => _part.Flag("RunOnlyIfIdle", false);
        set => _part.SetFlag("RunOnlyIfIdle", value, false);
    }

    public TaskDuration? IdleDuration
    {
        get => _idle.Duration("Duration");
        set => _idle.SetDuration("Duration", value);
    }

    public TaskDuration? IdleWaitTimeout
    {
        get => _idle.Duration("WaitTimeout");
        set => _idle.SetDuration("WaitTimeout", value);
    }

    public bool StopOnIdleEnd
    {
        get => _idle.Flag("StopOnIdleEnd", true);
        set => _idle.SetFlag("StopOnIdleEnd", value, true);
    }

    public bool RestartOnIdle
    {
        get => _idle.Flag("RestartOnIdle", false);
        set => _idle.SetFlag("RestartOnIdle", value, false);
    }

    public bool OnlyIfNetworkAvailable
    {
        get => _part.Flag("RunOnlyIfNetworkAvailable", false);
        set => _part.SetFlag("RunOnlyIfNetworkAvailable", value, false);
    }

    public string NetworkName => _network.Text("Name");

    public string NetworkId => _network.Text("Id");

    /// <summary>The time after which a running task is stopped. Zero means no limit.</summary>
    public TaskDuration TimeLimit
    {
        get => _part.Duration("ExecutionTimeLimit") ?? DefaultTimeLimit;
        set
        {
            if (TimeLimit != value)
            {
                _part.SetDuration("ExecutionTimeLimit", value);
            }
        }
    }

    /// <summary>The time after its end at which an expired task is deleted, or null when it stays.</summary>
    public TaskDuration? DeleteExpiredAfter
    {
        get => _part.Duration("DeleteExpiredTaskAfter");
        set => _part.SetDuration("DeleteExpiredTaskAfter", value);
    }

    /// <summary>The time between two attempts after a failure, or null when the task is not started again.</summary>
    public TaskDuration? RestartInterval => _restart.Duration("Interval");

    public int RestartCount => _restart.Number("Count", 0);

    public TaskInstancesPolicy MultipleInstances
    {
        get => Enum.TryParse(_part.Text("MultipleInstancesPolicy"), out TaskInstancesPolicy policy) ? policy : TaskInstancesPolicy.IgnoreNew;
        set
        {
            if (MultipleInstances != value)
            {
                _part.SetText("MultipleInstancesPolicy", value.ToString());
            }
        }
    }

    public int Priority
    {
        get => _part.Number("Priority", 7);
        set => _part.SetNumber("Priority", value, 7);
    }

    /// <summary>Uses one network, or any network when the id is empty.</summary>
    public void SetNetwork(string name, string id)
    {
        if (id.Length == 0)
        {
            _part.Replace("NetworkSettings", null);
            return;
        }

        _network.SetText("Name", name);
        _network.SetText("Id", id);
    }

    /// <summary>Starts a failed task again, or never when the interval is null.</summary>
    public void SetRestart(TaskDuration? interval, int count)
    {
        if (interval is null)
        {
            _part.Replace("RestartOnFailure", null);
            return;
        }

        _restart.SetDuration("Interval", interval);
        _restart.SetNumber("Count", count, 0);
    }
}
