using System.Globalization;
using System.Xml.Linq;

namespace Bwc.TaskScheduler;

/// <summary>Days of the week with the bits of Windows.</summary>
[Flags]
public enum TaskWeekdays
{
    None = 0,
    Sunday = 1,
    Monday = 2,
    Tuesday = 4,
    Wednesday = 8,
    Thursday = 16,
    Friday = 32,
    Saturday = 64,
    All = 127,
}

/// <summary>Months with the bits of Windows.</summary>
[Flags]
public enum TaskMonths
{
    None = 0,
    January = 1,
    February = 2,
    March = 4,
    April = 8,
    May = 16,
    June = 32,
    July = 64,
    August = 128,
    September = 256,
    October = 512,
    November = 1024,
    December = 2048,
    All = 4095,
}

/// <summary>Weeks of a month with the bits of Windows. The last week is a separate value there.</summary>
[Flags]
public enum TaskWeeks
{
    None = 0,
    First = 1,
    Second = 2,
    Third = 4,
    Fourth = 8,
    Last = 16,
}

/// <summary>The days on which a calendar trigger fires.</summary>
public abstract record TaskSchedule
{
    private protected static readonly XNamespace Ns = XmlPart.Namespace;
    private const string LastValue = "Last";

    private protected TaskSchedule()
    {
    }

    internal static readonly string[] ElementNames = ["ScheduleByDay", "ScheduleByWeek", "ScheduleByMonth", "ScheduleByMonthDayOfWeek"];

    internal abstract XElement ToElement();

    internal static TaskSchedule From(XElement trigger)
    {
        XElement? element = trigger.Elements().FirstOrDefault(child => ElementNames.Contains(child.Name.LocalName));
        var part = new XmlPart(() => element, () => throw new InvalidOperationException());
        return element?.Name.LocalName switch
        {
            "ScheduleByDay" => new DailySchedule(part.Number("DaysInterval", 1)),
            "ScheduleByWeek" => new WeeklySchedule(part.Number("WeeksInterval", 1), Flags<TaskWeekdays>(element, "DaysOfWeek")),
            "ScheduleByMonth" => new MonthlySchedule(Months(element), [.. Days(element)], Values(element, "DaysOfMonth").Contains(LastValue)),
            "ScheduleByMonthDayOfWeek" => new MonthlyWeekdaySchedule(Months(element), Weeks(element), Flags<TaskWeekdays>(element, "DaysOfWeek")),
            _ => new UnknownSchedule(),
        };
    }

    private protected static XElement FlagElements<T>(string name, T value)
        where T : struct, Enum =>
        new(Ns + name, Enum.GetValues<T>().Where(flag => IsSingle(flag) && value.HasFlag(flag)).Select(flag => new XElement(Ns + flag.ToString())));

    private protected static XElement ValueElements(string name, string child, IEnumerable<int> numbers, bool last) =>
        new(Ns + name,
            numbers.Select(number => new XElement(Ns + child, number.ToString(CultureInfo.InvariantCulture))),
            last ? new XElement(Ns + child, LastValue) : null);

    // Without the element, a monthly trigger fires in every month.
    private static TaskMonths Months(XElement element) =>
        element.Element(Ns + "Months") is null ? TaskMonths.All : Flags<TaskMonths>(element, "Months");

    private static T Flags<T>(XElement element, string name)
        where T : struct, Enum
    {
        int mask = 0;
        foreach (XElement child in element.Element(Ns + name)?.Elements() ?? [])
        {
            mask |= Enum.TryParse(child.Name.LocalName, out T flag) && IsSingle(flag) ? Convert.ToInt32(flag, CultureInfo.InvariantCulture) : 0;
        }

        return (T)Enum.ToObject(typeof(T), mask);
    }

    private static IEnumerable<string> Values(XElement element, string name) => element.Element(Ns + name)?.Elements().Select(child => child.Value.Trim()) ?? [];

    private static IEnumerable<int> Days(XElement element) =>
        Values(element, "DaysOfMonth").Select(text => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int day) ? day : 0).Where(day => day is >= 1 and <= 31).Distinct().Order();

    private static TaskWeeks Weeks(XElement element)
    {
        TaskWeeks weeks = TaskWeeks.None;
        foreach (string text in Values(element, "Weeks"))
        {
            weeks |= text switch
            {
                "1" => TaskWeeks.First,
                "2" => TaskWeeks.Second,
                "3" => TaskWeeks.Third,
                "4" => TaskWeeks.Fourth,
                LastValue => TaskWeeks.Last,
                _ => TaskWeeks.None,
            };
        }

        return weeks;
    }

    private static bool IsSingle<T>(T flag)
        where T : struct, Enum =>
        int.IsPow2(Convert.ToInt32(flag, CultureInfo.InvariantCulture));
}

/// <summary>Every number of days.</summary>
public sealed record DailySchedule(int DaysInterval) : TaskSchedule
{
    internal override XElement ToElement() => new(Ns + "ScheduleByDay", new XElement(Ns + "DaysInterval", DaysInterval.ToString(CultureInfo.InvariantCulture)));
}

/// <summary>On days of the week, every number of weeks.</summary>
public sealed record WeeklySchedule(int WeeksInterval, TaskWeekdays Days) : TaskSchedule
{
    internal override XElement ToElement() => new(
        Ns + "ScheduleByWeek",
        new XElement(Ns + "WeeksInterval", WeeksInterval.ToString(CultureInfo.InvariantCulture)),
        FlagElements("DaysOfWeek", Days));
}

/// <summary>On days of the month. The last day is separate, because its number depends on the month.</summary>
public sealed record MonthlySchedule(TaskMonths Months, IReadOnlyList<int> Days, bool IsLastDay) : TaskSchedule
{
    public bool Equals(MonthlySchedule? other) =>
        other is not null && Months == other.Months && IsLastDay == other.IsLastDay && Days.SequenceEqual(other.Days);

    public override int GetHashCode() => HashCode.Combine(Months, Days.Count, IsLastDay);

    internal override XElement ToElement() => new(
        Ns + "ScheduleByMonth",
        ValueElements("DaysOfMonth", "Day", Days, IsLastDay),
        FlagElements("Months", Months));
}

/// <summary>On days of the week in weeks of the month, for example each second Tuesday.</summary>
public sealed record MonthlyWeekdaySchedule(TaskMonths Months, TaskWeeks Weeks, TaskWeekdays Days) : TaskSchedule
{
    internal override XElement ToElement() => new(
        Ns + "ScheduleByMonthDayOfWeek",
        ValueElements("Weeks", "Week", Enumerable.Range(1, 4).Where(week => Weeks.HasFlag((TaskWeeks)(1 << (week - 1)))), Weeks.HasFlag(TaskWeeks.Last)),
        FlagElements("DaysOfWeek", Days),
        FlagElements("Months", Months));
}

/// <summary>A schedule that this version does not know.</summary>
public sealed record UnknownSchedule : TaskSchedule
{
    internal override XElement ToElement() => throw new InvalidOperationException("An unknown schedule cannot be written.");
}
