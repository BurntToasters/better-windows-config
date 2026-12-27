using System.Globalization;
using Bwc.TaskScheduler;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Taskschd.Editor;

internal enum ScheduleKind
{
    OneTime,
    Daily,
    Weekly,
    Monthly,
}

/// <summary>
/// The start time and the days of a schedule: the controls of <see cref="ScheduleTemplates"/> and their values.
/// </summary>
internal sealed class ScheduleFields
{
    private const int MaxDays = 365;
    private const int MaxWeeks = 52;
    private const int LastDay = 31;
    private static readonly int[] LongestMonths = [31, 29, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31];

    private readonly DateTimeField _start;
    private readonly CheckBox _synchronize;
    private readonly TextBox _days;
    private readonly TextBox _weeks;
    private readonly CheckBox[] _weekdays;
    private readonly CheckListField _months;
    private readonly RadioButton _byDay;
    private readonly RadioButton _byWeekday;
    private readonly CheckListField _monthDays;
    private readonly CheckListField _monthWeeks;
    private readonly CheckListField _monthWeekdays;

    internal ScheduleFields(IClassicPageHost host)
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        _start = new DateTimeField(host.PageControl<TextBox>("ScheduleStartDate"), host.PageControl<Button>("ScheduleStartChoose"), host.PageControl<TextBox>("ScheduleStartTime"));
        _synchronize = host.PageControl<CheckBox>("ScheduleSynchronize");
        _days = host.PageControl<TextBox>("ScheduleDaysInterval");
        _weeks = host.PageControl<TextBox>("ScheduleWeeksInterval");
        _weekdays = [.. ScheduleTemplates.Weekdays.Select(day => host.PageControl<CheckBox>("Schedule" + day))];
        _months = new CheckListField(host.PageControl<Button>("ScheduleMonthList"), Enumerable.Range(1, 12).Select(culture.DateTimeFormat.GetMonthName), TaskschdStrings.Editor("SelectAllMonths"));
        _byDay = host.PageControl<RadioButton>("ScheduleDaysOfMonth");
        _byWeekday = host.PageControl<RadioButton>("ScheduleOnWeekdays");
        _monthDays = new CheckListField(host.PageControl<Button>("ScheduleDayList"), Enumerable.Range(1, LastDay).Select(day => day.ToString(culture)).Append(TaskschdStrings.Text("LastDay")));
        _monthWeeks = new CheckListField(host.PageControl<Button>("ScheduleWeekList"), new[] { "First", "Second", "Third", "Fourth", "Last" }.Select(week => TaskschdStrings.Text("Week" + week)));
        _monthWeekdays = new CheckListField(host.PageControl<Button>("ScheduleWeekdayList"), Enumerable.Range(0, 7).Select(ScheduleTemplates.WeekdayName), TaskschdStrings.Editor("SelectAllDays"));

        // A choice in a list also chooses its line.
        _monthDays.Changed += (_, _) => _byDay.IsChecked = true;
        _monthWeeks.Changed += (_, _) => _byWeekday.IsChecked = true;
        _monthWeekdays.Changed += (_, _) => _byWeekday.IsChecked = true;
        Load(null, null);
    }

    internal static ScheduleKind KindOf(TaskSchedule? schedule) => schedule switch
    {
        DailySchedule => ScheduleKind.Daily,
        WeeklySchedule => ScheduleKind.Weekly,
        MonthlySchedule or MonthlyWeekdaySchedule => ScheduleKind.Monthly,
        _ => ScheduleKind.OneTime,
    };

    /// <summary>Shows the start and one schedule. The other kinds get the values of a new trigger.</summary>
    internal void Load(TaskTime? start, TaskSchedule? schedule)
    {
        DateTime now = DateTime.Now;
        _start.Load(start, now);
        _synchronize.IsChecked = start is { IsSynchronized: true };
        _days.Text = ((schedule as DailySchedule)?.DaysInterval ?? 1).ToString(CultureInfo.CurrentCulture);
        var weekly = schedule as WeeklySchedule;
        _weeks.Text = (weekly?.WeeksInterval ?? 1).ToString(CultureInfo.CurrentCulture);
        TaskWeekdays days = weekly?.Days ?? TaskWeekdays.None;
        for (int day = 0; day < _weekdays.Length; day++)
        {
            _weekdays[day].IsChecked = days.HasFlag((TaskWeekdays)(1 << day));
        }

        var byDay = schedule as MonthlySchedule;
        var byWeekday = schedule as MonthlyWeekdaySchedule;
        _months.Load(Bits((int)(byDay?.Months ?? byWeekday?.Months ?? TaskMonths.None), 12));
        _monthDays.Load((byDay?.Days ?? []).Select(day => day - 1).Concat(byDay is { IsLastDay: true } ? [LastDay] : []));
        _monthWeeks.Load(Bits((int)(byWeekday?.Weeks ?? TaskWeeks.None), 5));
        _monthWeekdays.Load(Bits((int)(byWeekday?.Days ?? TaskWeekdays.None), 7));
        _byDay.IsChecked = byWeekday is null;
        _byWeekday.IsChecked = byWeekday is not null;
    }

    /// <summary>Reads the start and the schedule. One time has no schedule. The result is a problem, or null.</summary>
    internal EditProblem? TryRead(ScheduleKind kind, out TaskTime start, out TaskSchedule? schedule)
    {
        schedule = null;
        return _start.TryRead(_synchronize.IsChecked == true, out start)
            ? ReadSchedule(kind, out schedule)
            : EditProblem.From("TriggerProblemDate", _start.FocusTarget, TaskschdStrings.Editor("StartDate"));
    }

    private static IEnumerable<int> Bits(int value, int count) => Enumerable.Range(0, count).Where(bit => (value & (1 << bit)) != 0);

    private static int Combine(IEnumerable<int> bits) => bits.Aggregate(0, (value, bit) => value | (1 << bit));

    private static int? Number(TextBox box, int highest) =>
        int.TryParse(box.Text.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out int number) && number >= 1 && number <= highest ? number : null;

    private EditProblem? ReadSchedule(ScheduleKind kind, out TaskSchedule? schedule)
    {
        schedule = null;
        switch (kind)
        {
            case ScheduleKind.Daily when Number(_days, MaxDays) is { } days:
                schedule = new DailySchedule(days);
                return null;
            case ScheduleKind.Daily:
                return EditProblem.From("TriggerProblemDays", _days);
            case ScheduleKind.Weekly:
                var weekdays = (TaskWeekdays)Combine(Enumerable.Range(0, _weekdays.Length).Where(day => _weekdays[day].IsChecked == true));
                if (Number(_weeks, MaxWeeks) is not { } weeks)
                {
                    return EditProblem.From("TriggerProblemWeeks", _weeks);
                }

                schedule = new WeeklySchedule(weeks, weekdays);
                return weekdays == TaskWeekdays.None ? EditProblem.From("TriggerProblemWeekday", _weekdays[0]) : null;
            case ScheduleKind.Monthly:
                return ReadMonthly(out schedule);
            default:
                return null;
        }
    }

    private EditProblem? ReadMonthly(out TaskSchedule? schedule)
    {
        schedule = null;
        var months = (TaskMonths)Combine(_months.Checked);
        if (months == TaskMonths.None)
        {
            return EditProblem.From("TriggerProblemMonth", _months.FocusTarget);
        }

        if (_byWeekday.IsChecked == true)
        {
            var weeks = (TaskWeeks)Combine(_monthWeeks.Checked);
            var weekdays = (TaskWeekdays)Combine(_monthWeekdays.Checked);
            schedule = new MonthlyWeekdaySchedule(months, weeks, weekdays);
            return weeks == TaskWeeks.None ? EditProblem.From("TriggerProblemWeek", _monthWeeks.FocusTarget)
                : weekdays == TaskWeekdays.None ? EditProblem.From("TriggerProblemWeekday", _monthWeekdays.FocusTarget)
                : null;
        }

        int[] days = [.. _monthDays.Checked.Where(index => index < LastDay).Select(index => index + 1)];
        bool isLastDay = _monthDays.Checked.Contains(LastDay);
        schedule = new MonthlySchedule(months, days, isLastDay);
        if (days.Length == 0 && !isLastDay)
        {
            return EditProblem.From("TriggerProblemMonthDay", _monthDays.FocusTarget);
        }

        // Windows refuses a trigger that never fires, for example on February 30.
        return isLastDay || _months.Checked.Any(month => days[0] <= LongestMonths[month])
            ? null
            : EditProblem.From("TriggerProblemMonthDays", _monthDays.FocusTarget);
    }
}
