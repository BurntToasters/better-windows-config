using System.Globalization;
using Bwc.Core;
using Bwc.TaskScheduler;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Taskschd.Editor;

/// <summary>
/// "New Trigger" and "Edit Trigger". It works on a copy. Only what differs from the stored trigger is written, so parts
/// that the window does not show stay (docs/failure-modes/taskschd-editor.md, C1 to C11).
/// </summary>
internal sealed class TriggerDialog : EditorDialog
{
    private static readonly TimeSpan LongestInterval = TimeSpan.FromDays(31);
    private static readonly string[] ScheduleControls =
    [
        "ScheduleOneTime", "ScheduleDaily", "ScheduleWeekly", "ScheduleMonthly", "ScheduleStartLabel", "ScheduleStartDate",
        "ScheduleStartChoose", "ScheduleStartTime", "ScheduleSynchronize",
    ];

    private static readonly Kind[] Kinds = Enum.GetValues<Kind>();
    private readonly KnownTrigger? _original;
    private readonly string _currentUser;
    private readonly ComboBox _kindBox;
    private readonly ScheduleFields _schedule;
    private readonly EventFields _event;
    private readonly Dictionary<TriggerPart, UserFields> _users;
    private readonly DurationField _randomDelay;
    private readonly DurationField _delay;
    private readonly DurationField _interval;
    private readonly DurationField _duration;
    private readonly DurationField _limit;
    private readonly DateTimeField _activate;
    private readonly DateTimeField _expire;
    private UserFields? _shownUser;

    internal TriggerDialog(KnownTrigger? trigger, string currentUser)
        : base(TriggerTemplate.Frame(Text(trigger is null ? "NewTrigger" : "EditTrigger")))
    {
        _original = trigger;
        _currentUser = currentUser;
        FrameControlsBeforePage = TriggerTemplate.ControlsBeforePage;
        foreach ((ClassicDialogDefinition page, int x, int y) in TriggerTemplate.Pages())
        {
            AddPage(page, Pages.PageLayout.X(x), Pages.PageLayout.Y(y), page.Caption);
        }

        HideTabStrip();
        _kindBox = RequireControl<ComboBox>("TriggerKind");
        _kindBox.ItemsSource = Kinds.Select(kind => Text("Kind" + kind)).ToArray();
        _schedule = new ScheduleFields(this);
        _event = new EventFields(this, AskAsync);
        _users = new()
        {
            [TriggerPart.User] = new UserFields(this, "Session"),
            [TriggerPart.Connect] = new UserFields(this, "Connect"),
            [TriggerPart.Disconnect] = new UserFields(this, "Disconnect"),
        };
        _randomDelay = Duration("TriggerRandomDelayTime", EditorPresets.Delays);
        _delay = Duration("TriggerDelayTime", EditorPresets.Delays);
        _interval = Duration("TriggerRepeatInterval", EditorPresets.Intervals);
        _duration = Duration("TriggerRepeatDuration", EditorPresets.Repetitions, (Text("Indefinitely"), null));
        _limit = Duration("TriggerLimitTime", EditorPresets.TriggerLimits);
        _activate = Date("TriggerActivate");
        _expire = Date("TriggerExpire");
        Load();

        _kindBox.SelectionChanged += (_, _) => ShowKind();
        foreach (string id in ScheduleControls.Take(4))
        {
            RequireControl<RadioButton>(id).Checked += (_, _) => ShowKind();
        }

        foreach (string id in new[] { "RandomDelay", "Delay", "Repeat", "Limit", "Activate", "Expire" })
        {
            CheckBox box = RequireControl<CheckBox>("Trigger" + id);
            box.Checked += (_, _) => SyncAdvanced();
            box.Unchecked += (_, _) => SyncAdvanced();
        }

        ShowKind();
    }

    private enum Kind
    {
        Schedule,
        Logon,
        Boot,
        Idle,
        Event,
        Registration,
        Connect,
        Disconnect,
        Lock,
        Unlock,
    }

    /// <summary>The trigger after OK, or null after Cancel.</summary>
    internal TaskTrigger? Trigger { get; private set; }

    private Kind SelectedKind => Kinds[Math.Max(0, _kindBox.SelectedIndex)];

    private ScheduleKind SelectedSchedule => (ScheduleKind)Array.FindIndex(ScheduleControls, 0, 4, IsOn);

    protected override void OnCommand(int id, string automationId)
    {
        switch (id)
        {
            case 1:
                ConfirmAsync().Forget("Task Scheduler trigger");
                break;
            case UserFields.ChangeCommand:
                _ = DispatcherQueue.TryEnqueue(() => ChooseUserAsync().Forget("Task Scheduler trigger user"));
                break;
            default:
                base.OnCommand(id, automationId);
                break;
        }
    }

    private static Kind KindOf(TaskTrigger? trigger) => trigger switch
    {
        LogonTrigger => Kind.Logon,
        BootTrigger => Kind.Boot,
        IdleTrigger => Kind.Idle,
        EventTrigger => Kind.Event,
        RegistrationTrigger => Kind.Registration,
        SessionTrigger { Change: TaskSessionChange.ConsoleConnect or TaskSessionChange.RemoteConnect } => Kind.Connect,
        SessionTrigger { Change: TaskSessionChange.ConsoleDisconnect or TaskSessionChange.RemoteDisconnect } => Kind.Disconnect,
        SessionTrigger { Change: TaskSessionChange.SessionLock } => Kind.Lock,
        SessionTrigger => Kind.Unlock,
        _ => Kind.Schedule,
    };

    private static TaskDuration? DelayOf(TaskTrigger? trigger) => trigger switch
    {
        LogonTrigger logon => logon.Delay,
        BootTrigger boot => boot.Delay,
        EventTrigger events => events.Delay,
        RegistrationTrigger registration => registration.Delay,
        SessionTrigger session => session.Delay,
        _ => null,
    };

    private static void SetDelay(TaskTrigger trigger, TaskDuration? delay)
    {
        switch (trigger)
        {
            case LogonTrigger logon:
                logon.Delay = delay;
                break;
            case BootTrigger boot:
                boot.Delay = delay;
                break;
            case EventTrigger events:
                events.Delay = delay;
                break;
            case RegistrationTrigger registration:
                registration.Delay = delay;
                break;
            case SessionTrigger session:
                session.Delay = delay;
                break;
        }
    }

    private DurationField Duration(string id, TimeSpan[] choices, params (string Text, TaskDuration? Value)[] special) =>
        new(RequireControl<ComboBox>(id), choices, special);

    private DateTimeField Date(string id) =>
        new(RequireControl<TextBox>(id + "Date"), RequireControl<Button>(id + "Choose"), RequireControl<TextBox>(id + "Time"));

    private void Load()
    {
        TaskTrigger? trigger = _original;
        Kind kind = KindOf(trigger);
        _kindBox.SelectedIndex = Array.IndexOf(Kinds, kind);
        TaskSchedule? schedule = (trigger as CalendarTrigger)?.Schedule;
        SetOn(ScheduleControls[(int)ScheduleFields.KindOf(schedule)], true);
        _schedule.Load(kind == Kind.Schedule ? trigger?.Start : null, schedule);

        string? user = trigger switch
        {
            LogonTrigger logon => logon.UserId,
            SessionTrigger session => session.UserId,
            _ => null,
        };
        foreach (UserFields fields in _users.Values)
        {
            fields.Load(user, _currentUser);
        }

        TaskSessionChange? change = (trigger as SessionTrigger)?.Change;
        SetOn(change == TaskSessionChange.ConsoleConnect ? "ConnectLocalConnection" : "ConnectRemoteConnection", true);
        SetOn(change == TaskSessionChange.ConsoleDisconnect ? "DisconnectLocalDisconnect" : "DisconnectRemoteDisconnect", true);
        _event.Load((trigger as EventTrigger)?.Subscription ?? string.Empty);

        TaskDuration? random = (trigger as TimeTrigger)?.RandomDelay ?? (trigger as CalendarTrigger)?.RandomDelay;
        LoadOption("TriggerRandomDelay", _randomDelay, random, EditorPresets.Hours(1));
        LoadOption("TriggerDelay", _delay, DelayOf(trigger), EditorPresets.Minutes(15));
        TaskTriggerOptions options = trigger?.Options ?? new TaskTriggerOptions();
        LoadOption("TriggerRepeat", _interval, options.Repetition?.Interval, EditorPresets.Hours(1));
        TaskDuration? length = options.Repetition is { } repetition ? repetition.Duration : TaskDuration.From(EditorPresets.Days(1));
        _duration.Load(length);
        SetOn("TriggerStopAtEnd", options.Repetition is { StopAtEnd: true });
        LoadOption("TriggerLimit", _limit, options.TimeLimit, EditorPresets.Days(3));

        TaskTime? activation = kind == Kind.Schedule ? null : options.Start;
        SetOn("TriggerActivate", activation is not null);
        SetOn("TriggerSynchronizeActivate", activation is { IsSynchronized: true });
        _activate.Load(activation, DateTime.Now);
        SetOn("TriggerExpire", options.End is not null);
        SetOn("TriggerSynchronizeExpire", options.End is { IsSynchronized: true });
        _expire.Load(options.End, DateTime.Now.AddYears(1));
        SetOn("TriggerEnabled", options.IsEnabled);
    }

    private void LoadOption(string id, DurationField field, TaskDuration? value, TimeSpan fallback)
    {
        SetOn(id, value is not null);
        field.Load(value, TaskDuration.From(fallback));
    }

    private void ShowKind()
    {
        Kind kind = SelectedKind;
        bool isSchedule = kind == Kind.Schedule;
        bool hasDelay = !isSchedule && kind != Kind.Idle;
        SetShown(isSchedule, ScheduleControls);
        SetShown(isSchedule, "TriggerRandomDelay", "TriggerRandomDelayTime");
        SetShown(hasDelay, "TriggerDelay", "TriggerDelayTime");
        SetShown(!isSchedule, "TriggerActivate", "TriggerActivateDate", "TriggerActivateChoose", "TriggerActivateTime", "TriggerSynchronizeActivate");
        ActivePageIndex = (int)PartOf(kind);
        if (_users.TryGetValue(PartOf(kind), out UserFields? fields) && fields != _shownUser)
        {
            fields.TakeFrom(_shownUser);
            _shownUser = fields;
        }

        SetStaticText(RequireControl<Microsoft.UI.Xaml.FrameworkElement>("TriggerText"), Text(kind == Kind.Idle ? "IdleText" : "NothingText"));
        if (kind == Kind.Event)
        {
            _event.FillLogsAsync().Forget("Task Scheduler event logs");
        }

        SyncAdvanced();
    }

    private TriggerPart PartOf(Kind kind) => kind switch
    {
        Kind.Schedule => (TriggerPart)Math.Max(0, (int)SelectedSchedule),
        Kind.Logon or Kind.Lock or Kind.Unlock => TriggerPart.User,
        Kind.Connect => TriggerPart.Connect,
        Kind.Disconnect => TriggerPart.Disconnect,
        Kind.Event => TriggerPart.Event,
        _ => TriggerPart.Text,
    };

    private void SyncAdvanced()
    {
        _randomDelay.Box.IsEnabled = IsOn("TriggerRandomDelay");
        _delay.Box.IsEnabled = IsOn("TriggerDelay");
        bool isRepeated = IsOn("TriggerRepeat");
        _interval.Box.IsEnabled = isRepeated;
        _duration.Box.IsEnabled = isRepeated;
        SetControlEnabled("TriggerStopAtEnd", isRepeated);
        _limit.Box.IsEnabled = IsOn("TriggerLimit");
        _activate.IsEnabled = IsOn("TriggerActivate");
        SetControlEnabled("TriggerSynchronizeActivate", IsOn("TriggerActivate"));
        _expire.IsEnabled = IsOn("TriggerExpire");
        SetControlEnabled("TriggerSynchronizeExpire", IsOn("TriggerExpire"));
    }

    private async Task ChooseUserAsync()
    {
        PickedAccount? account = TaskAccountPicker.Pick(DialogWindowHandle, withGroups: false, out string? problem);
        if (problem is not null)
        {
            await ShowMessageAsync(problem);
        }
        else if (account is not null && _users.TryGetValue(PartOf(SelectedKind), out UserFields? fields))
        {
            fields.Show(account.Name);
        }
    }

    private async Task ConfirmAsync()
    {
        if (TryBuild(out TaskTrigger? trigger) is { } problem)
        {
            await ShowProblemAsync(problem);
            return;
        }

        Trigger = trigger;
        Accept();
    }

    /// <summary>Makes the trigger from the controls, or returns what is wrong.</summary>
    private EditProblem? TryBuild(out TaskTrigger? result)
    {
        result = null;
        if ((TryBuildKind(out KnownTrigger? trigger, out TaskTime? start)
            ?? TryReadTime("TriggerActivate", SelectedKind != Kind.Schedule, _activate, "TriggerSynchronizeActivate", ref start)) is { } problem)
        {
            return problem;
        }

        if (TryReadOptions(start, out TaskTriggerOptions options) is { } wrong)
        {
            return wrong;
        }

        trigger!.Apply(options);
        result = trigger;
        return null;
    }

    private EditProblem? TryBuildKind(out KnownTrigger? trigger, out TaskTime? start)
    {
        start = null;
        trigger = null;
        Kind kind = SelectedKind;
        if (kind == Kind.Schedule)
        {
            return TryBuildSchedule(out trigger, out start);
        }

        string user = string.Empty;
        if (_users.TryGetValue(PartOf(kind), out UserFields? fields))
        {
            user = fields.UserId;
            if (fields.Check() is { } missing)
            {
                return missing;
            }
        }

        if (kind == Kind.Event)
        {
            if (_event.TryRead(out string query) is { } wrong)
            {
                return wrong;
            }

            EventTrigger events = Existing<EventTrigger>() ?? new EventTrigger(query);
            events.Subscription = query;
            trigger = events;
        }
        else
        {
            trigger = kind switch
            {
                Kind.Logon => Existing<LogonTrigger>() ?? new LogonTrigger(),
                Kind.Boot => Existing<BootTrigger>() ?? new BootTrigger(),
                Kind.Idle => Existing<IdleTrigger>() ?? new IdleTrigger(),
                Kind.Registration => Existing<RegistrationTrigger>() ?? new RegistrationTrigger(),
                _ => SessionOf(kind),
            };
            if (trigger is LogonTrigger logon)
            {
                logon.UserId = user;
            }
            else if (trigger is SessionTrigger session)
            {
                session.UserId = user;
            }
        }

        TaskDuration? delay = null;
        if (kind != Kind.Idle && TryReadDuration("TriggerDelay", _delay, out delay) is { } problem)
        {
            return problem;
        }

        SetDelay(trigger, delay);
        return null;
    }

    private EditProblem? TryBuildSchedule(out KnownTrigger? trigger, out TaskTime? start)
    {
        trigger = null;
        start = null;
        if (_schedule.TryRead(SelectedSchedule, out TaskTime begin, out TaskSchedule? schedule) is { } problem)
        {
            return problem;
        }

        if (TryReadDuration("TriggerRandomDelay", _randomDelay, out TaskDuration? random) is { } wrong)
        {
            return wrong;
        }

        start = begin;
        if (schedule is null)
        {
            TimeTrigger once = Existing<TimeTrigger>() ?? new TimeTrigger(begin);
            once.RandomDelay = random;
            trigger = once;
        }
        else
        {
            CalendarTrigger calendar = Existing<CalendarTrigger>() ?? new CalendarTrigger(begin, schedule);
            calendar.Schedule = schedule;
            calendar.RandomDelay = random;
            trigger = calendar;
        }

        return null;
    }

    private SessionTrigger SessionOf(Kind kind)
    {
        TaskSessionChange change = kind switch
        {
            Kind.Connect => IsOn("ConnectLocalConnection") ? TaskSessionChange.ConsoleConnect : TaskSessionChange.RemoteConnect,
            Kind.Disconnect => IsOn("DisconnectLocalDisconnect") ? TaskSessionChange.ConsoleDisconnect : TaskSessionChange.RemoteDisconnect,
            Kind.Lock => TaskSessionChange.SessionLock,
            _ => TaskSessionChange.SessionUnlock,
        };
        SessionTrigger session = Existing<SessionTrigger>() ?? new SessionTrigger(change);
        session.Change = change;
        return session;
    }

    /// <summary>A copy of the trigger that is edited, when it is of this kind.</summary>
    private T? Existing<T>()
        where T : KnownTrigger => (_original as T)?.Clone() as T;

    private EditProblem? TryReadDuration(string id, DurationField field, out TaskDuration? value)
    {
        value = null;
        return !IsOn(id) ? null
            : !field.TryRead(out value) ? EditProblem.ForDuration(field)
            : null;
    }

    private EditProblem? TryReadTime(string id, bool isOffered, DateTimeField field, string synchronizeId, ref TaskTime? time)
    {
        if (!isOffered || !IsOn(id))
        {
            return null;
        }

        if (!field.TryRead(IsOn(synchronizeId), out TaskTime read))
        {
            return EditProblem.From("TriggerProblemDate", field.FocusTarget, Text(id["Trigger".Length..] + "Date"));
        }

        time = read;
        return null;
    }

    private EditProblem? TryReadOptions(TaskTime? start, out TaskTriggerOptions options)
    {
        options = new TaskTriggerOptions { IsEnabled = IsOn("TriggerEnabled"), Start = start };
        TaskTime? end = null;
        if (TryReadRepetition(out TaskRepetition? repetition) is { } problem)
        {
            return problem;
        }

        if ((TryReadDuration("TriggerLimit", _limit, out TaskDuration? limit)
            ?? EditProblem.ForZero(_limit, limit)
            ?? TryReadTime("TriggerExpire", true, _expire, "TriggerSynchronizeExpire", ref end)) is { } wrong)
        {
            return wrong;
        }

        if (start?.Local is { } from && end?.Local is { } until && until <= from)
        {
            return EditProblem.From("TriggerProblemEnd", _expire.FocusTarget);
        }

        options = options with { End = end, Repetition = repetition, TimeLimit = limit };
        return null;
    }

    private EditProblem? TryReadRepetition(out TaskRepetition? repetition)
    {
        repetition = null;
        if (!IsOn("TriggerRepeat"))
        {
            return null;
        }

        if (!_interval.TryRead(out TaskDuration? interval) || interval is null)
        {
            return EditProblem.ForDuration(_interval);
        }

        if (!_duration.TryRead(out TaskDuration? duration))
        {
            return EditProblem.ForDuration(_duration);
        }

        if (interval.Value.Value is { } time)
        {
            if (time < TimeSpan.FromMinutes(1))
            {
                return EditProblem.From("ProblemDurationShort", _interval.FocusTarget, TaskText.Duration(TaskDuration.From(TimeSpan.FromMinutes(1))));
            }

            if (time > LongestInterval)
            {
                return EditProblem.From("ProblemDurationLong", _interval.FocusTarget, TaskText.Duration(TaskDuration.From(LongestInterval)));
            }

            if (duration?.Value is { } length && length < time)
            {
                return EditProblem.From("TriggerProblemRepeat", _duration.FocusTarget);
            }
        }

        repetition = new TaskRepetition(interval.Value, duration, IsOn("TriggerStopAtEnd"));
        return null;
    }
}
