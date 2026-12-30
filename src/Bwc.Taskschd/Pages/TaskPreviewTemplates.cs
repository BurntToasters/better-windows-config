using Bwc.UI.Dialogs;
using static Bwc.Taskschd.Pages.PageLayout;

namespace Bwc.Taskschd.Pages;

/// <summary>The read-only pages below the task list. The positions are those of the classic preview forms.</summary>
internal static class TaskPreviewTemplates
{
    internal const int HistoryPage = 5;
    private const int Width = 582;
    private const int Height = 365;

    // A list grows with the pane. The templates start with small ones, so a low pane shows a whole page and not a part.
    private const int ListRoom = 200;
    private const int HistoryRoom = 110;

    internal static IReadOnlyList<ClassicPropertySheetPageDefinition> Create() =>
        [General(), Items("Triggers", Text("TriggersDescription")), Items("Actions", Text("ActionsDescription")), Conditions(), Settings(), History()];

    private static ClassicPropertySheetPageDefinition General() => Page(
        Text("PageGeneral"),
        "WinForms ControlTaskGeneralPreview",
        Width,
        Height,
        [
            Label("PreviewNameLabel", Text("GeneralName"), 6, 8, 70),
            Reading("PreviewName", Text("GeneralName"), 82, 5, 494) with { GrowsInWidth = true },
            Label("PreviewLocationLabel", Text("GeneralLocation"), 6, 37, 70),
            Reading("PreviewLocation", Text("GeneralLocation"), 82, 33, 494) with { GrowsInWidth = true },
            Label("PreviewAuthorLabel", Text("GeneralAuthor"), 6, 63, 70),
            Reading("PreviewAuthor", Text("GeneralAuthor"), 82, 60, 494) with { GrowsInWidth = true },
            Label("PreviewDescriptionLabel", Text("GeneralDescription"), 6, 90, 74),
            Reading("PreviewDescription", Text("GeneralDescription"), 82, 88, 494, 80) with { GrowsInWidth = true },
            Group("PreviewSecurity", Text("GeneralSecurity"), 6, 175, 570, 158) with { GrowsInWidth = true },
            Label("PreviewAccountLabel", Text("GeneralAccount"), 15, 198, 550),
            Reading("PreviewAccount", Text("GeneralAccount"), 15, 215, 552) with { GrowsInWidth = true },
            .. Choice("PreviewLoggedOn", Text("GeneralLoggedOn"), 15, 243, 550),
            .. Choice("PreviewAnyLogon", Text("GeneralAnyLogon"), 15, 264, 550),
            State("PreviewS4U", Text("GeneralS4U"), 36, 285, 530),
            State("PreviewHighest", Text("GeneralHighest"), 15, 309, 550),
            State("PreviewHidden", Text("GeneralHidden"), 6, 342, 96),
            Label("PreviewVersionLabel", Text("GeneralVersion"), 109, 342, 84),
            Reading("PreviewVersion", Text("GeneralVersion"), 196, 338, 380) with { GrowsInWidth = true },
        ]);

    private static ClassicPropertySheetPageDefinition Items(string kind, string description) => Page(
        Text("Page" + kind),
        $"WinForms Control{kind[..^1]}List",
        Width,
        Height - ListRoom,
        Label($"Preview{kind}Text", description, 9, 9, 562, 32) with { GrowsInWidth = true },
        List($"Preview{kind}", Text("Page" + kind), 9, 48, 562, 308 - ListRoom) with { GrowsInWidth = true, GrowsInHeight = true });

    private static ClassicPropertySheetPageDefinition Conditions() => Page(
        Text("PageConditions"),
        "WinForms ControlTaskConditionsPreview",
        Width,
        370,
        Label("PreviewConditionsText", Text("ConditionsDescription"), 9, 6, 564, 47) with { GrowsInWidth = true },
        Group("PreviewIdleGroup", Text("ConditionsIdle"), 9, 56, 564, 92) with { GrowsInWidth = true },
        State("PreviewIdleFor", Text("ConditionsIdleFor"), 18, 74, 340),
        Reading("PreviewIdleDuration", Text("ConditionsIdleFor"), 369, 70, 140, 21),
        Label("PreviewIdleWaitLabel", Text("ConditionsIdleWait"), 92, 94, 270),
        Reading("PreviewIdleWait", Text("ConditionsIdleWait"), 369, 91, 140, 21),
        State("PreviewIdleStop", Text("ConditionsIdleStop"), 39, 111, 320),
        State("PreviewIdleRestart", Text("ConditionsIdleRestart"), 60, 128, 440),
        Group("PreviewPowerGroup", Text("ConditionsPower"), 9, 154, 564, 74) with { GrowsInWidth = true },
        State("PreviewMainsPower", Text("ConditionsMainsPower"), 18, 172, 530),
        State("PreviewStopOnBattery", Text("ConditionsStopOnBattery"), 39, 189, 510),
        State("PreviewWake", Text("ConditionsWake"), 18, 206, 530),
        Group("PreviewNetworkGroup", Text("ConditionsNetwork"), 9, 234, 564, 70) with { GrowsInWidth = true },
        State("PreviewNetwork", Text("ConditionsNetworkOnly"), 18, 252, 530),
        Reading("PreviewNetworkName", Text("ConditionsNetworkOnly"), 39, 272, 526) with { GrowsInWidth = true });

    private static ClassicPropertySheetPageDefinition Settings() => Page(
        Text("PageSettings"),
        "WinForms ControlTaskSettingsPreview",
        Width,
        345,
        Label("PreviewSettingsText", Text("SettingsDescription"), 9, 6, 564, 47) with { GrowsInWidth = true },
        State("PreviewDemandStart", Text("SettingsDemandStart"), 9, 61, 560),
        State("PreviewStartWhenAvailable", Text("SettingsStartWhenAvailable"), 9, 91, 560),
        State("PreviewRestart", Text("SettingsRestart"), 9, 121, 290),
        Reading("PreviewRestartInterval", Text("SettingsRestart"), 310, 117, 160),
        Label("PreviewRestartCountLabel", Text("SettingsRestartCount"), 30, 151, 270),
        Reading("PreviewRestartCount", Text("SettingsRestartCount"), 310, 148, 50),
        Label("PreviewRestartTimes", Text("SettingsRestartTimes"), 366, 151, 89),
        State("PreviewTimeLimitOn", Text("SettingsTimeLimit"), 9, 181, 290),
        Reading("PreviewTimeLimit", Text("SettingsTimeLimit"), 310, 177, 160),
        State("PreviewHardTerminate", Text("SettingsHardTerminate"), 9, 211, 560),
        State("PreviewDeleteExpiredOn", Text("SettingsDeleteExpired"), 9, 241, 400),
        Reading("PreviewDeleteExpired", Text("SettingsDeleteExpired"), 412, 237, 160),
        Label("PreviewPolicyLabel", Text("SettingsPolicy"), 9, 279, 564),
        Reading("PreviewPolicy", Text("SettingsPolicy"), 9, 300, 300));

    private static ClassicPropertySheetPageDefinition History() => Page(
        Text("PageHistory"),
        "WinForms ControlTaskHistory",
        Width,
        Height - HistoryRoom,
        Label("PreviewHistoryStatus", " ", 9, 6, 564, 15) with { GrowsInWidth = true },
        List("PreviewHistory", Text("PageHistory"), 9, 26, 564, 200 - HistoryRoom) with { GrowsInWidth = true, GrowsInHeight = true },
        Label("PreviewEventLabel", Text("HistoryEvent"), 9, 234 - HistoryRoom, 564),
        Reading("PreviewEvent", Text("HistoryEvent"), 9, 252 - HistoryRoom, 564, 104) with { GrowsInWidth = true });

    private static string Text(string key) => TaskschdStrings.Page(key);
}
