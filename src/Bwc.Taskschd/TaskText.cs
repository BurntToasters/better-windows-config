using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Bwc.TaskScheduler;
using Bwc.TaskScheduler.History;

namespace Bwc.Taskschd;

/// <summary>
/// The texts for states, times, results, triggers and actions, with the wording of classic. Dates and times have the format
/// of the user. All members can be used on a worker thread, because the name of an account can take long.
/// </summary>
internal static class TaskText
{
    private const string UnknownErrorPrefix = "Unknown error";
    private static readonly ConcurrentDictionary<string, string> Accounts = new(StringComparer.OrdinalIgnoreCase);

    internal static string State(TaskRunState state) => Get(state switch
    {
        TaskRunState.Disabled => "StateDisabled",
        TaskRunState.Queued => "StateQueued",
        TaskRunState.Ready => "StateReady",
        TaskRunState.Running => "StateRunning",
        _ => "StateUnknown",
    });

    internal static string Time(DateTime? time) => time?.ToString("G", CultureInfo.CurrentCulture) ?? string.Empty;

    internal static string Time(TaskTime? time) => time is { } value ? value.Local is { } local ? Time(local) : value.Text : string.Empty;

    /// <summary>The text of Windows and the code. A number that a program returned gets no text (failure mode B4).</summary>
    internal static string Result(int code)
    {
        string message = HasMessage(code) ? Marshal.GetPInvokeErrorMessage(code).Trim() : string.Empty;
        string number = code.ToString("X", CultureInfo.InvariantCulture);
        return message.Length == 0 || message.StartsWith(UnknownErrorPrefix, StringComparison.Ordinal)
            ? Format("ResultNumber", number)
            : Format("ResultMessage", message, number);
    }

    internal static string Outcome(TaskRunHistoryRecord run) => run.Outcome switch
    {
        TaskRunOutcome.Failed when run.ResultCode != 0 => $"{Get("OutcomeFailed")} {Format("ResultNumber", run.ResultCode.ToString("X", CultureInfo.InvariantCulture))}",
        _ => Get("Outcome" + run.Outcome),
    };

    /// <summary>Why a run started, from the number of its event.</summary>
    internal static string TriggeredBy(int eventId) => eventId is (>= 107 and <= 110) or (>= 117 and <= 125)
        ? Get("TriggeredBy" + eventId.ToString(CultureInfo.InvariantCulture))
        : string.Empty;

    /// <summary>The column "Triggers": nothing, the only trigger, or one fixed text for several.</summary>
    internal static string Triggers(IReadOnlyList<TaskTrigger> triggers) => triggers.Count switch
    {
        0 => string.Empty,
        1 => Trigger(triggers[0]),
        _ => Get("MultipleTriggers"),
    };

    /// <summary>The kind of a trigger, as "Begin the task" names it.</summary>
    internal static string TriggerKind(TaskTrigger trigger) => Get(trigger switch
    {
        TimeTrigger => "KindOneTime",
        CalendarTrigger { Schedule: DailySchedule } => "KindDaily",
        CalendarTrigger { Schedule: WeeklySchedule } => "KindWeekly",
        CalendarTrigger => "KindMonthly",
        EventTrigger => "KindEvent",
        IdleTrigger => "KindIdle",
        RegistrationTrigger => "KindRegistration",
        BootTrigger => "KindBoot",
        LogonTrigger => "KindLogon",
        SessionTrigger { Change: TaskSessionChange.ConsoleConnect or TaskSessionChange.RemoteConnect } => "KindConnect",
        SessionTrigger { Change: TaskSessionChange.ConsoleDisconnect or TaskSessionChange.RemoteDisconnect } => "KindDisconnect",
        SessionTrigger { Change: TaskSessionChange.SessionLock } => "KindLock",
        SessionTrigger => "KindUnlock",
        _ => "KindCustom",
    });

    /// <summary>One trigger as a sentence, without its advanced settings.</summary>
    internal static string Trigger(TaskTrigger trigger) => trigger switch
    {
        TimeTrigger => Format("TriggerTime", Clock(trigger.Start), Day(trigger.Start)),
        CalendarTrigger calendar => Calendar(calendar),
        EventTrigger item => Event(item.Subscription),
        IdleTrigger => Get("TriggerIdle"),
        RegistrationTrigger => Get("TriggerRegistration"),
        BootTrigger => Get("TriggerBoot"),
        LogonTrigger logon => ForUser("TriggerLogon", logon.UserId),
        SessionTrigger session => ForUser("Trigger" + session.Change, session.UserId),
        _ => Get("KindCustom"),
    };

    /// <summary>One trigger with its repetition and its end, for the lists of triggers.</summary>
    internal static string TriggerDetails(TaskTrigger trigger)
    {
        var more = new List<string>(2);
        if (trigger.Repetition is { } repetition)
        {
            more.Add(repetition.Duration is { } duration
                ? Format("TriggerRepeat", Duration(repetition.Interval), Duration(duration))
                : Format("TriggerRepeatForever", Duration(repetition.Interval)));
        }

        if (trigger.End is not null)
        {
            more.Add(Format("TriggerExpires", Time(trigger.End)));
        }

        return more.Count == 0 ? Trigger(trigger) : $"{Trigger(trigger)} - {string.Join(" ", more)}";
    }

    internal static string ActionKind(TaskAction action) => action.ElementName switch
    {
        "Exec" => Get("ActionProgram"),
        "ComHandler" => Get("ActionHandler"),
        "SendEmail" => Get("ActionEmail"),
        "ShowMessage" => Get("ActionMessage"),
        _ => action.ElementName,
    };

    internal static string ActionDetails(TaskAction action) => action switch
    {
        ExecAction exec => exec.Arguments.Length == 0 ? exec.Command : $"{exec.Command} {exec.Arguments}",
        UnknownAction { ElementName: "ComHandler" } item => $"{item.Value("ClassId")} {item.Value("Data")}".Trim(),
        UnknownAction { ElementName: "SendEmail" } item => $"{item.Value("To")} {item.Value("Subject")}".Trim(),
        UnknownAction { ElementName: "ShowMessage" } item => $"{item.Value("Title")} {item.Value("Body")}".Trim(),
        _ => string.Empty,
    };

    /// <summary>
    /// A duration in the largest unit that fits, for example "3 days", or its parts, or the text that it was read from.
    /// </summary>
    internal static string Duration(TaskDuration duration)
    {
        if (duration.Value is not { } value)
        {
            return duration.Text;
        }

        (string Unit, int Number)[] parts = value.Ticks % TimeSpan.TicksPerDay == 0 || value.Days > 0
            ? [("Day", value.Days), ("Hour", value.Hours), ("Minute", value.Minutes), ("Second", value.Seconds)]
            : [("Hour", value.Hours), ("Minute", value.Minutes), ("Second", value.Seconds)];
        string[] texts = [.. parts.Where(part => part.Number > 0).Select(part => Format(part.Number == 1 ? part.Unit : part.Unit + "s", part.Number))];
        return texts.Length == 0 ? Format("Minutes", 0) : string.Join(" ", texts);
    }

    /// <summary>
    /// The name of an account. Names of Windows itself have no domain, as in classic. A SID that has no name stays a SID.
    /// </summary>
    internal static string Account(string account) => account.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)
        ? Accounts.GetOrAdd(account, FindAccount)
        : account;

    /// <summary>
    /// Finds the names of all accounts of a task. It runs on a worker thread, because a domain can take long to answer
    /// (failure mode A1).
    /// </summary>
    internal static void LoadAccounts(TaskDocument document)
    {
        IEnumerable<string> users = document.Triggers.Select(trigger => trigger switch
        {
            LogonTrigger logon => logon.UserId,
            SessionTrigger session => session.UserId,
            _ => string.Empty,
        });
        foreach (string account in users.Append(document.Principal.UserId).Append(document.Principal.GroupId))
        {
            _ = Account(account);
        }
    }

    internal static string Version(string version) => version switch
    {
        "1.0" or "1.1" => Get("Version1"),
        "1.2" => Get("Version2"),
        "1.3" => Get("Version3"),
        "1.4" => Get("Version4"),
        "1.5" => Get("Version5"),
        "1.6" => Get("Version6"),
        _ => version,
    };

    internal static string Policy(TaskInstancesPolicy policy) => Get("Policy" + policy);

    private static string Get(string key) => TaskschdStrings.Text(key);

    private static string Format(string key, params object[] values) => string.Format(CultureInfo.CurrentCulture, Get(key), values);

    private static string Clock(TaskTime? time) => time is { } value ? value.Local?.ToString("t", CultureInfo.CurrentCulture) ?? value.Text : string.Empty;

    private static string Day(TaskTime? time) => time?.Local?.ToString("d", CultureInfo.CurrentCulture) ?? string.Empty;

    private static string ForUser(string key, string user) => user.Length == 0 ? Get(key + "Any") : Format(key, Account(user));

    private static string Calendar(CalendarTrigger trigger)
    {
        string clock = Clock(trigger.Start);
        string day = Day(trigger.Start);
        return trigger.Schedule switch
        {
            DailySchedule { DaysInterval: 1 } => Format("TriggerDaily", clock),
            DailySchedule daily => Format("TriggerDays", clock, daily.DaysInterval),
            WeeklySchedule { WeeksInterval: 1 } weekly => Format("TriggerWeekly", clock, Names(weekly.Days), day),
            WeeklySchedule weekly => Format("TriggerWeeks", clock, Names(weekly.Days), weekly.WeeksInterval, day),
            MonthlySchedule monthly => Format("TriggerMonthly", clock, Days(monthly), Names(monthly.Months), day),
            MonthlyWeekdaySchedule monthly => Format("TriggerMonthlyWeekday", Weeks(monthly.Weeks), Names(monthly.Days), Names(monthly.Months), day),
            _ => Get("KindCustom"),
        };
    }

    private static string Event(string subscription)
    {
        if (BasicEventFilter.TryParse(subscription) is not { } basic)
        {
            return Get("TriggerCustomEvent");
        }

        string text = Format("TriggerEvent", basic.Log);
        text += basic.Source.Length > 0 ? Format("TriggerEventSource", basic.Source) : string.Empty;
        return text + (basic.EventId is { } id ? Format("TriggerEventId", id) : string.Empty);
    }

    private static string Days(MonthlySchedule schedule) =>
        string.Join(", ", schedule.Days.Select(day => day.ToString(CultureInfo.CurrentCulture)).Concat(schedule.IsLastDay ? [Get("LastDay")] : []));

    private static string Weeks(TaskWeeks weeks) =>
        string.Join(", ", Enum.GetValues<TaskWeeks>().Where(week => week != TaskWeeks.None && weeks.HasFlag(week)).Select(week => Get("Week" + week)));

    private static string Names(TaskWeekdays days) => string.Join(", ", Enumerable.Range(0, 7)
        .Where(day => days.HasFlag((TaskWeekdays)(1 << day)))
        .Select(day => CultureInfo.CurrentCulture.DateTimeFormat.GetDayName((DayOfWeek)day)));

    private static string Names(TaskMonths months) => months == TaskMonths.All
        ? Get("EveryMonth")
        : string.Join(", ", Enumerable.Range(0, 12)
            .Where(month => months.HasFlag((TaskMonths)(1 << month)))
            .Select(month => CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(month + 1)));

    // Success, the codes of the Task Scheduler and errors of Windows in the form 0x8007xxxx.
    private static bool HasMessage(int code) => code == 0
        || code is >= 0x00041300 and <= 0x000413FF
        || (uint)code is (>= 0x80041300 and <= 0x800413FF) or (>= 0x80070000 and <= 0x8007FFFF);

    private static string FindAccount(string sid)
    {
        try
        {
            var identifier = new SecurityIdentifier(sid);
            string name = ((NTAccount)identifier.Translate(typeof(NTAccount))).Value;
            bool isDomainAccount = identifier.AccountDomainSid is not null;
            return isDomainAccount ? name : name[(name.LastIndexOf('\\') + 1)..];
        }
        catch (Exception error) when (error is ArgumentException or SystemException)
        {
            return sid;
        }
    }
}
