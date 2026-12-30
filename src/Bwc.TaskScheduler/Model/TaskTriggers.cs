using System.Xml.Linq;

namespace Bwc.TaskScheduler;

/// <summary>"Repeat task every ... for a duration of ...". Without a duration it repeats without an end.</summary>
public sealed record TaskRepetition(TaskDuration Interval, TaskDuration? Duration = null, bool StopAtEnd = false);

/// <summary>The settings that every trigger has.</summary>
public sealed record TaskTriggerOptions
{
    public bool IsEnabled { get; init; } = true;

    public TaskTime? Start { get; init; }

    public TaskTime? End { get; init; }

    /// <summary>"Stop task if it runs longer than", or null.</summary>
    public TaskDuration? TimeLimit { get; init; }

    public TaskRepetition? Repetition { get; init; }
}

/// <summary>When a task starts.</summary>
public abstract class TaskTrigger : TaskItem
{
    private protected TaskTrigger(XElement element, params string[] ownOrder)
        : base(element)
    {
        Part = new XmlPart(element, ["Enabled", "StartBoundary", "EndBoundary", "Repetition", "ExecutionTimeLimit", .. ownOrder]);
        RepetitionPart = Part.Child("Repetition", "Interval", "Duration", "StopAtDurationEnd");
    }

    public bool IsEnabled => Part.Flag("Enabled", true);

    public TaskTime? Start => Part.Time("StartBoundary");

    public TaskTime? End => Part.Time("EndBoundary");

    public TaskDuration? TimeLimit => Part.Duration("ExecutionTimeLimit");

    public TaskRepetition? Repetition => RepetitionPart.Duration("Interval") is { } interval
        ? new TaskRepetition(interval, RepetitionPart.Duration("Duration"), RepetitionPart.Flag("StopAtDurationEnd", false))
        : null;

    public TaskTriggerOptions Options => new()
    {
        IsEnabled = IsEnabled,
        Start = Start,
        End = End,
        TimeLimit = TimeLimit,
        Repetition = Repetition,
    };

    private protected XmlPart Part { get; }

    private protected XmlPart RepetitionPart { get; }

    /// <summary>A copy that belongs to no document.</summary>
    public TaskTrigger Clone() => From(new XElement(Element));

    internal static TaskTrigger From(XElement element) => element.Name.LocalName switch
    {
        _ when element.Name.Namespace != XmlPart.Namespace => new UnknownTrigger(element),
        "TimeTrigger" => new TimeTrigger(element),
        "CalendarTrigger" when TaskSchedule.From(element) is not UnknownSchedule => new CalendarTrigger(element),
        "EventTrigger" => new EventTrigger(element),
        "IdleTrigger" => new IdleTrigger(element),
        "RegistrationTrigger" => new RegistrationTrigger(element),
        "BootTrigger" => new BootTrigger(element),
        "LogonTrigger" => new LogonTrigger(element),
        "SessionStateChangeTrigger" when SessionTrigger.ReadChange(element) is not null => new SessionTrigger(element),
        _ => new UnknownTrigger(element),
    };
}

/// <summary>A trigger that is shown and kept but cannot be edited, for example the internal ones of Windows.</summary>
public sealed class UnknownTrigger : TaskTrigger
{
    internal UnknownTrigger(XElement element)
        : base(element)
    {
    }
}

/// <summary>A trigger that can be made and edited.</summary>
public abstract class KnownTrigger : TaskTrigger
{
    private protected KnownTrigger(XElement element, params string[] ownOrder)
        : base(element, ownOrder)
    {
    }

    /// <summary>Writes the settings that differ from the ones that are there.</summary>
    public void Apply(TaskTriggerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Part.SetFlag("Enabled", options.IsEnabled, true);
        Part.SetTime("StartBoundary", options.Start);
        Part.SetTime("EndBoundary", options.End);
        Part.SetDuration("ExecutionTimeLimit", options.TimeLimit);
        if (options.Repetition is not { } repetition)
        {
            Part.Replace("Repetition", null);
            return;
        }

        RepetitionPart.SetDuration("Interval", repetition.Interval);
        RepetitionPart.SetDuration("Duration", repetition.Duration);
        RepetitionPart.SetFlag("StopAtDurationEnd", repetition.StopAtEnd, false);
    }
}

/// <summary>"On a schedule", one time.</summary>
public sealed class TimeTrigger : KnownTrigger
{
    public TimeTrigger(TaskTime start)
        : this(New("TimeTrigger"))
    {
        Part.SetTime("StartBoundary", start);
    }

    internal TimeTrigger(XElement element)
        : base(element, "RandomDelay")
    {
    }

    public TaskDuration? RandomDelay
    {
        get => Part.Duration("RandomDelay");
        set => Part.SetDuration("RandomDelay", value);
    }
}

/// <summary>"On a schedule", daily, weekly or monthly.</summary>
public sealed class CalendarTrigger : KnownTrigger
{
    public CalendarTrigger(TaskTime start, TaskSchedule schedule)
        : this(New("CalendarTrigger"))
    {
        Part.SetTime("StartBoundary", start);
        Schedule = schedule;
    }

    internal CalendarTrigger(XElement element)
        : base(element, ["RandomDelay", .. TaskSchedule.ElementNames])
    {
    }

    public TaskDuration? RandomDelay
    {
        get => Part.Duration("RandomDelay");
        set => Part.SetDuration("RandomDelay", value);
    }

    public TaskSchedule Schedule
    {
        get => TaskSchedule.From(Element);
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (Schedule == value)
            {
                return;
            }

            XElement element = value.ToElement();
            foreach (string name in TaskSchedule.ElementNames)
            {
                Part.Replace(name, null);
            }

            Part.Replace(element.Name.LocalName, element);
        }
    }
}

/// <summary>"On an event". The subscription is the query of the event log.</summary>
public sealed class EventTrigger : KnownTrigger
{
    public EventTrigger(string subscription)
        : this(New("EventTrigger"))
    {
        Subscription = subscription;
    }

    internal EventTrigger(XElement element)
        : base(element, "Subscription", "Delay", "PeriodOfOccurrence", "NumberOfOccurrences", "MatchingElement", "ValueQueries")
    {
    }

    public string Subscription
    {
        get => Part.Text("Subscription");
        set => Part.SetText("Subscription", value);
    }

    public TaskDuration? Delay
    {
        get => Part.Duration("Delay");
        set => Part.SetDuration("Delay", value);
    }
}

/// <summary>"On idle".</summary>
public sealed class IdleTrigger : KnownTrigger
{
    public IdleTrigger()
        : this(New("IdleTrigger"))
    {
    }

    internal IdleTrigger(XElement element)
        : base(element)
    {
    }
}

/// <summary>"At task creation/modification".</summary>
public sealed class RegistrationTrigger : KnownTrigger
{
    public RegistrationTrigger()
        : this(New("RegistrationTrigger"))
    {
    }

    internal RegistrationTrigger(XElement element)
        : base(element, "Delay")
    {
    }

    public TaskDuration? Delay
    {
        get => Part.Duration("Delay");
        set => Part.SetDuration("Delay", value);
    }
}

/// <summary>"At startup".</summary>
public sealed class BootTrigger : KnownTrigger
{
    public BootTrigger()
        : this(New("BootTrigger"))
    {
    }

    internal BootTrigger(XElement element)
        : base(element, "Delay")
    {
    }

    public TaskDuration? Delay
    {
        get => Part.Duration("Delay");
        set => Part.SetDuration("Delay", value);
    }
}

/// <summary>"At log on" of any user or of one user.</summary>
public sealed class LogonTrigger : KnownTrigger
{
    public LogonTrigger()
        : this(New("LogonTrigger"))
    {
    }

    internal LogonTrigger(XElement element)
        : base(element, "UserId", "Delay")
    {
    }

    /// <summary>The user, or an empty text for any user.</summary>
    public string UserId
    {
        get => Part.Text("UserId");
        set => Part.SetText("UserId", value);
    }

    public TaskDuration? Delay
    {
        get => Part.Duration("Delay");
        set => Part.SetDuration("Delay", value);
    }
}

/// <summary>What happened to a session, with the numbers of Windows.</summary>
public enum TaskSessionChange
{
    ConsoleConnect = 1,
    ConsoleDisconnect = 2,
    RemoteConnect = 3,
    RemoteDisconnect = 4,
    SessionLock = 7,
    SessionUnlock = 8,
}

/// <summary>"On connection to", "on disconnect from", "on workstation lock" and "on workstation unlock".</summary>
public sealed class SessionTrigger : KnownTrigger
{
    public SessionTrigger(TaskSessionChange change)
        : this(New("SessionStateChangeTrigger"))
    {
        Change = change;
    }

    internal SessionTrigger(XElement element)
        : base(element, "UserId", "Delay", "StateChange")
    {
    }

    public TaskSessionChange Change
    {
        get => ReadChange(Element) ?? default;
        set => Part.SetText("StateChange", Enum.IsDefined(value) ? value.ToString() : throw new ArgumentOutOfRangeException(nameof(value)));
    }

    /// <summary>The user, or an empty text for any user.</summary>
    public string UserId
    {
        get => Part.Text("UserId");
        set => Part.SetText("UserId", value);
    }

    public TaskDuration? Delay
    {
        get => Part.Duration("Delay");
        set => Part.SetDuration("Delay", value);
    }

    internal static TaskSessionChange? ReadChange(XElement element) =>
        Enum.TryParse(element.Element(XmlPart.Namespace + "StateChange")?.Value.Trim(), out TaskSessionChange change) && Enum.IsDefined(change) ? change : null;
}
