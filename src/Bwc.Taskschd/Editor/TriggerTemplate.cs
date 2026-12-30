using Bwc.UI.Dialogs;
using static Bwc.Taskschd.Pages.PageLayout;

namespace Bwc.Taskschd.Editor;

/// <summary>The controls of the trigger window. The part for the kind is a page without a tab.</summary>
internal static class TriggerTemplate
{
    internal const int SettingsX = 12;
    internal const int SettingsY = 58;
    internal const int ScheduleX = 126;
    internal const int ScheduleY = 97;
    private static readonly EditorLayout Layout = new("Trigger");
    private static readonly EditorLayout Schedule = new("Schedule");

    /// <summary>The controls before the page in the tab order: the kind, and the choices for a schedule.</summary>
    private static ClassicControlDefinition[] Start =>
    [
        Layout.Caption("Begin", 9, 14, 110),
        Layout.Choice("Kind", "BeginName", 128, 9, 293),
        Layout.Frame("GroupSettings", 9, 39, 576, 184),
        Schedule.Radio("OneTime", 24, 64, 90),
        Schedule.Radio("Daily", 24, 94, 90),
        Schedule.Radio("Weekly", 24, 124, 90),
        Schedule.Radio("Monthly", 24, 154, 90),
        Schedule.Caption("Start", 126, 68, 38),
        .. Schedule.DateTime("Start", "StartDate", "StartTime", 166, 64, 212),
        Schedule.Check("Synchronize", 388, 66, 192),
    ];

    internal static int ControlsBeforePage => Start.Length;

    internal static ClassicDialogDefinition Frame(string title) => Form(
        title,
        "WinForms TriggerSwitchDialog",
        594,
        484,
        [
            .. Start,
            Layout.Frame("GroupAdvanced", 9, 229, 576, 214),
            Layout.Check("RandomDelay", 21, 257, 246),
            Layout.Choice("RandomDelayTime", "RandomDelayName", 275, 256, 110),
            Layout.Check("Delay", 21, 257, 246),
            Layout.Choice("DelayTime", "DelayName", 275, 256, 110),
            Layout.Check("Repeat", 21, 284, 190),
            Layout.Choice("RepeatInterval", "RepeatName", 219, 283, 110),
            Layout.Caption("For", 338, 287, 118),
            Layout.Choice("RepeatDuration", "ForName", 462, 283, 112),
            Layout.Check("StopAtEnd", 43, 311, 419),
            Layout.Check("Limit", 21, 338, 246),
            Layout.Choice("LimitTime", "LimitName", 275, 337, 110),
            Layout.Check("Activate", 21, 365, 96),
            .. Layout.DateTime("Activate", "ActivateDate", "ActivateTime", 122, 364, 252),
            Layout.Check("SynchronizeActivate", 384, 366, 196),
            Layout.Check("Expire", 21, 392, 96),
            .. Layout.DateTime("Expire", "ExpireDate", "ExpireTime", 122, 391, 252),
            Layout.Check("SynchronizeExpire", 384, 393, 196),
            Layout.Check("Enabled", 21, 419, 353),
            Layout.Push(1, "Ok", 429, 450, 75) with { IsDefault = true },
            Layout.Push(2, "Cancel", 510, 450, 75),
        ]);

    /// <summary>The parts for the kinds, in the order of <see cref="TriggerPart"/>.</summary>
    internal static (ClassicDialogDefinition Page, int X, int Y)[] Pages()
    {
        var connect = new EditorLayout("Connect");
        var disconnect = new EditorLayout("Disconnect");
        return
        [
            SchedulePart("OneTime"),
            SchedulePart("Daily", ScheduleTemplates.Daily(Schedule)),
            SchedulePart("Weekly", ScheduleTemplates.Weekly(Schedule)),
            SchedulePart("Monthly", ScheduleTemplates.Monthly(Schedule)),
            Part("User", UserFields.Template(new EditorLayout("Session"))),
            Part(
                "Connect",
                [
                    .. UserFields.Template(connect),
                    connect.Radio("RemoteConnection", 12, 80, 300, "Place"),
                    connect.Radio("LocalConnection", 12, 110, 300, "Place"),
                ]),
            Part(
                "Disconnect",
                [
                    .. UserFields.Template(disconnect),
                    disconnect.Radio("RemoteDisconnect", 12, 80, 300, "Place"),
                    disconnect.Radio("LocalDisconnect", 12, 110, 300, "Place"),
                ]),
            Part("Event", ScheduleTemplates.Event(new EditorLayout("Event"), hasCustom: true)),
            Part("Text", Label("TriggerText", " ", 12, 12, 520, 60)),
        ];
    }

    private static (ClassicDialogDefinition Page, int X, int Y) SchedulePart(string name, params ClassicControlDefinition[] controls) =>
        (Form(name, "WinForms ControlOnSchedule" + name, 450, 122, controls), ScheduleX, ScheduleY);

    private static (ClassicDialogDefinition Page, int X, int Y) Part(string name, params ClassicControlDefinition[] controls) =>
        (Form(name, "WinForms trigger part " + name, 564, 160, controls), SettingsX, SettingsY);
}

/// <summary>The pages of the trigger window.</summary>
internal enum TriggerPart
{
    OneTime,
    Daily,
    Weekly,
    Monthly,
    User,
    Connect,
    Disconnect,
    Event,
    Text,
}
