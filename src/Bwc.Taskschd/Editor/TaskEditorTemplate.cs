using Bwc.UI.Dialogs;
using static Bwc.Taskschd.Pages.PageLayout;

namespace Bwc.Taskschd.Editor;

/// <summary>The frame and the pages of Create Task and of the properties of a task.</summary>
internal static class TaskEditorTemplate
{
    internal const int GeneralPage = 0;
    internal const int TriggersPage = 1;
    internal const int ActionsPage = 2;
    internal const int ConditionsPage = 3;
    internal const int SettingsPage = 4;
    internal const int HistoryPage = 5;
    internal const int AccountCommand = 50;
    internal const int NewTriggerCommand = 51;
    internal const int EditTriggerCommand = 52;
    internal const int DeleteTriggerCommand = 53;
    internal const int NewActionCommand = 54;
    internal const int EditActionCommand = 55;
    internal const int DeleteActionCommand = 56;
    internal const int MoveUpCommand = 57;
    internal const int MoveDownCommand = 58;
    private const int Width = 600;
    private const int Height = 370;
    private static readonly EditorLayout Layout = new("Editor");

    internal static ClassicDialogDefinition Frame(string title) => Form(
        title,
        "WinForms EditTaskDialog",
        630,
        448,
        Layout.Push(1, "Ok", 435, 415, 87) with { IsDefault = true },
        Layout.Push(2, "Cancel", 534, 415, 87));

    internal static ClassicPropertySheetPageDefinition[] Pages(bool isNew) =>
        [General(isNew), Triggers(), Actions(), Conditions(), Settings(), .. isNew ? Array.Empty<ClassicPropertySheetPageDefinition>() : [History()]];

    private static ClassicPropertySheetPageDefinition SheetPage(string title, string source, params ClassicControlDefinition[] controls) =>
        new(EditorLayout.Text(title), Form(EditorLayout.Text(title), source, Width, Height, controls), X(15), Y(36));

    private static ClassicPropertySheetPageDefinition General(bool isNew) => SheetPage(
        "PageGeneral",
        "WinForms ControlTaskGeneralInfo",
        Layout.Caption("Name", 6, 9, 74),
        Layout.Box("TaskName", "TaskName", 88, 6, 494) with { ReadOnly = !isNew },
        Layout.Caption("Location", 6, 37, 74),
        Layout.Shown("TaskLocation", "Location", 88, 36, 494),
        Layout.Caption("Author", 6, 60, 74),
        Layout.Shown("TaskAuthor", "Author", 88, 59, 494),
        Layout.Caption("Description", 6, 84, 78),
        Layout.Box("TaskDescription", "DescriptionName", 88, 81, 494, 71),
        Layout.Frame("Security", 6, 158, 576, 175),
        Label("EditorAccountLabel", EditorLayout.Text("AccountLabel"), 15, 180, 555),
        Layout.Shown("Account", "AccountName", 15, 203, 400),
        Layout.Push(AccountCommand, "ChangeAccount", 420, 199, 156),
        Layout.Radio("LoggedOn", 15, 228, 554),
        Layout.Radio("AnyLogon", 15, 253, 554),
        Layout.Check("NoPassword", 35, 278, 534),
        Layout.Check("Highest", 15, 305, 554),
        Layout.Check("Hidden", 6, 340, 96),
        Layout.Caption("Version", 109, 342, 88),
        Layout.Choice("TaskVersion", "VersionName", 202, 338, 380));

    private static ClassicPropertySheetPageDefinition Triggers() => SheetPage(
        "PageTriggers",
        "WinForms ControlTriggerList",
        Label("EditorTriggersText", EditorLayout.Text("TriggersText"), 10, 9, 570, 32),
        List("EditorTriggers", EditorLayout.Text("PageTriggers"), 12, 48, 568, 278),
        Layout.Push(NewTriggerCommand, "New", 12, 334, 75) with { AutomationId = "EditorNewTrigger" },
        Layout.Push(EditTriggerCommand, "Edit", 93, 334, 75) with { AutomationId = "EditorEditTrigger" },
        Layout.Push(DeleteTriggerCommand, "Delete", 174, 334, 75) with { AutomationId = "EditorDeleteTrigger" });

    private static ClassicPropertySheetPageDefinition Actions() => SheetPage(
        "PageActions",
        "WinForms ControlActionList",
        Label("EditorActionsText", EditorLayout.Text("ActionsText"), 10, 9, 570, 32),
        List("EditorActions", EditorLayout.Text("PageActions"), 12, 48, 528, 278),
        Layout.Sign(MoveUpCommand, "MoveUp", "\u25B2", "MoveUp", 546, 106, 34),
        Layout.Sign(MoveDownCommand, "MoveDown", "\u25BC", "MoveDown", 546, 135, 34),
        Layout.Push(NewActionCommand, "New", 12, 334, 75) with { AutomationId = "EditorNewAction" },
        Layout.Push(EditActionCommand, "Edit", 93, 334, 75) with { AutomationId = "EditorEditAction" },
        Layout.Push(DeleteActionCommand, "Delete", 174, 334, 75) with { AutomationId = "EditorDeleteAction" });

    private static ClassicPropertySheetPageDefinition Conditions() => SheetPage(
        "PageConditions",
        "WinForms ControlTaskConditions",
        Label("EditorConditionsText", EditorLayout.Text("ConditionsText"), 9, 6, 570, 30),
        Layout.Frame("GroupIdle", 6, 38, 576, 118),
        Layout.Check("IdleFor", 15, 57, 316),
        Layout.Choice("IdleDuration", "IdleForName", 340, 56, 203),
        Layout.Caption("IdleWait", 80, 86, 250),
        Layout.Choice("IdleWaitTime", "IdleWaitName", 340, 82, 203),
        Layout.Check("IdleStop", 25, 108, 540),
        Layout.Check("IdleRestart", 35, 130, 530),
        Layout.Frame("GroupPower", 6, 162, 576, 92),
        Layout.Check("MainsPower", 15, 181, 550),
        Layout.Check("StopOnBattery", 25, 204, 540),
        Layout.Check("Wake", 15, 227, 550),
        Layout.Frame("GroupNetwork", 6, 260, 576, 76),
        Layout.Check("Network", 15, 279, 550),
        Layout.Choice("NetworkChoice", "NetworkName", 25, 303, 540));

    private static ClassicPropertySheetPageDefinition Settings() => SheetPage(
        "PageSettings",
        "WinForms ControlTaskSettings",
        Label("EditorSettingsText", EditorLayout.Text("SettingsText"), 9, 6, 570),
        Layout.Check("DemandStart", 9, 46, 560),
        Layout.Check("StartWhenAvailable", 9, 77, 560),
        Layout.Check("Restart", 9, 108, 344),
        Layout.Choice("RestartInterval", "RestartName", 360, 106, 150),
        Layout.Caption("RestartCount", 30, 143, 320),
        Layout.Box("RestartNumber", "RestartCountName", 360, 139, 45),
        Label("EditorRestartTimes", EditorLayout.Text("RestartTimes"), 412, 143, 80),
        Layout.Check("TimeLimit", 9, 172, 344),
        Layout.Choice("TimeLimitTime", "TimeLimitName", 360, 170, 150),
        Layout.Check("HardTerminate", 9, 203, 560),
        Layout.Check("DeleteExpired", 9, 234, 400),
        Layout.Choice("DeleteExpiredTime", "DeleteExpiredName", 420, 232, 150),
        Layout.Caption("Policy", 9, 270, 560),
        Layout.Choice("PolicyChoice", "PolicyName", 9, 292, 330));

    private static ClassicPropertySheetPageDefinition History() => SheetPage(
        "PageHistory",
        "WinForms ControlTaskHistory",
        Label("EditorHistoryStatus", " ", 9, 9, 570),
        List("EditorHistory", EditorLayout.Text("PageHistory"), 9, 30, 572, 200),
        Label("EditorEventLabel", EditorLayout.Text("HistoryEvent"), 9, 238, 570),
        Reading("EditorEvent", EditorLayout.Text("HistoryEvent"), 9, 256, 572, 106));
}
