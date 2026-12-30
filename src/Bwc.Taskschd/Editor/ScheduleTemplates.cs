using Bwc.UI.Dialogs;
using static Bwc.Taskschd.Pages.PageLayout;

namespace Bwc.Taskschd.Editor;

/// <summary>
/// The settings of a schedule, of an event and of a program. The trigger and action windows and the wizard use them.
/// </summary>
internal static class ScheduleTemplates
{
    internal const int BrowseCommand = 40;
    internal static readonly string[] Weekdays = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];

    internal static ClassicControlDefinition[] Daily(EditorLayout layout) =>
    [
        layout.Caption("RecurEvery", 9, 13, 75),
        layout.Box("DaysInterval", "RecurDays", 90, 9, 40),
        Label("ScheduleDaysUnit", EditorLayout.Text("Days"), 137, 13, 60),
    ];

    internal static ClassicControlDefinition[] Weekly(EditorLayout layout) =>
    [
        layout.Caption("RecurEvery", 9, 13, 75) with { AutomationId = "ScheduleWeeksLabel" },
        layout.Box("WeeksInterval", "RecurWeeks", 90, 9, 40),
        Label("ScheduleWeeksUnit", EditorLayout.Text("WeeksOn"), 137, 13, 90),
        .. Weekdays.Select((day, index) => Control(
            ClassicControlKind.CheckBox,
            0,
            "Schedule" + day,
            WeekdayName(index),
            9 + ((index % 4) * 100),
            41 + ((index / 4) * 26),
            96,
            19) with { TabStop = true, LiteralText = true }),
    ];

    internal static ClassicControlDefinition[] Monthly(EditorLayout layout) =>
    [
        layout.Caption("Months", 9, 13, 66),
        layout.Sign(0, "MonthList", string.Empty, "MonthsName", 84, 9, 335),
        layout.Radio("DaysOfMonth", 9, 43, 70),
        layout.Sign(0, "DayList", string.Empty, "DaysOfMonthName", 84, 41, 335),
        layout.Radio("OnWeekdays", 9, 75, 70),
        layout.Sign(0, "WeekList", string.Empty, "WeeksName", 84, 73, 140),
        layout.Sign(0, "WeekdayList", string.Empty, "WeekdaysName", 230, 73, 189),
    ];

    /// <summary>The basic form, and the custom form as the text of the query when the window has both.</summary>
    internal static ClassicControlDefinition[] Event(EditorLayout layout, bool hasCustom)
    {
        int left = hasCustom ? 108 : 0;
        ClassicControlDefinition[] basic =
        [
            layout.Caption("Log", left + 9, 13, 86),
            layout.Choice("LogName", "LogName", left + 109, 9, 300),
            layout.Caption("Source", left + 9, 43, 86),
            layout.Choice("SourceName", "SourceName", left + 109, 39, 300),
            layout.Caption("EventId", left + 9, 73, 86),
            layout.Box("Number", "EventIdName", left + 109, 69, 100),
        ];
        return hasCustom
            ?
            [
                layout.Radio("Basic", 15, 14, 84),
                layout.Radio("Custom", 15, 42, 84),
                .. basic,
                layout.Caption("Query", left + 9, 6, 400),
                layout.Box("QueryText", "QueryName", left + 9, 24, 440, 128),
            ]
            : basic;
    }

    internal static ClassicControlDefinition[] Program(EditorLayout layout) =>
    [
        layout.Caption("Program", 9, 12, 200),
        layout.Box("ProgramPath", "ProgramName", 9, 33, 296),
        layout.Push(BrowseCommand, "Browse", 311, 32, 90),
        layout.Caption("Arguments", 9, 69, 170),
        layout.Box("ArgumentsText", "ArgumentsName", 186, 65, 215),
        layout.Caption("StartIn", 9, 99, 170),
        layout.Box("StartInText", "StartInName", 186, 95, 215),
    ];

    internal static string WeekdayName(int index) => System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.GetDayName((DayOfWeek)index);
}
