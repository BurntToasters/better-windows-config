using Bwc.Core;
using Bwc.UI.Console.Host;
using Bwc.UI.Console.List;
using Bwc.UI.Console.Shell;
using Bwc.UI.Menu;

namespace Bwc.Taskschd;

public sealed partial class TaskschdRootView
{
    private const int RefreshCommand = 63001;
    private const int RunningTasksCommand = 63002;
    private const int PreviewCommand = 63003;
    private const int HiddenTasksCommand = 63004;

    private ConsoleMenuExtensions CreateMenuExtensions() => new()
    {
        ActionEntries =
        [
            .. CreateTaskItems(),
            ClassicCommandItem.Separator,
            .. CreateFolderItems(),
            ClassicCommandItem.Separator,
            CreateRefreshItem(),
            ClassicCommandItem.Separator,
        ],
        ViewEntries =
        [
            ClassicMenuBuilder.Command(TaskschdStrings.Commands("Preview"), PreviewCommand, true, invoke: TogglePreview, kind: ClassicCommandKind.Check),
            ClassicMenuBuilder.Command(TaskschdStrings.Commands("HiddenTasks"), HiddenTasksCommand, true, invoke: ToggleHiddenTasks, kind: ClassicCommandKind.Check),
            ClassicCommandItem.Separator,
            .. CreateViewModeItems(),
        ],
        Exit = RequestClose,
        Options = _frameCommands.RunOptions,
        AddRemoveColumns = _frameCommands.RunColumns,
        CustomizeView = _frameCommands.RunCustomize,
        ExportList = _frameCommands.RunExport,
        HelpTopics = RunHelpTopics,
        WebSite = RunWebSite,
        About = () => _frameCommands.ShowAboutBox(TaskschdStrings.Get("Title")),
    };

    private List<ClassicCommandItem> CreateViewModeItems() => ConsoleViewStateBinder.CreateViewModeItems(
            mode => TaskschdStrings.Commands(mode switch
            {
                ConsoleListViewMode.LargeIcons => "ViewLargeIcons",
                ConsoleListViewMode.SmallIcons => "ViewSmallIcons",
                ConsoleListViewMode.List => "ViewList",
                _ => "ViewDetail",
            }),
            mode => _list.ViewMode = mode);

    private void TogglePreview()
    {
        _settings.ShowPreview = !_settings.ShowPreview;
        ShowPreviewSetting();
        ScheduleSettingsSave();
    }

    private void ToggleHiddenTasks()
    {
        _settings.ShowHiddenTasks = !_settings.ShowHiddenTasks;
        SyncViewChecks();
        ScheduleSettingsSave();
        StartResult();
    }

    private void ShowPreviewSetting()
    {
        _split.IsLowerVisible = _settings.ShowPreview;
        ShowPreviewOfSelection();
        SyncViewChecks();
    }

    private void ShowRunningTasks()
    {
        if (TryGetOwnerHandle(this, out nint owner) && _modalSlot.TryReserve(() => !_closed))
        {
            ShowRunningTasksAsync(owner).Forget("Task Scheduler running tasks window");
        }
    }

    private async Task ShowRunningTasksAsync(nint owner)
    {
        try
        {
            _ = await new RunningTasksDialog(_manager).ShowAsync(owner);
        }
        finally
        {
            _ = _modalSlot.Release();
        }
    }

    private void OnToolbarCommand(object? sender, ConsoleToolbarEventArgs args)
    {
        switch (args.Id)
        {
            case ConsoleToolbarIds.Refresh:
                StartRefresh();
                return;
            case ConsoleToolbarIds.ExportList:
                _frameCommands.RunExport();
                return;
            case ConsoleToolbarIds.Help:
                RunHelpTopics();
                return;
        }
    }

    private void SyncViewChecks()
    {
        ConsoleViewStateBinder.SyncViewModeChecks(Shell.MenuBar, _list.ViewMode);
        ClassicMenuBuilder.SetCommandChecked(Shell.MenuBar, PreviewCommand, _settings.ShowPreview);
        ClassicMenuBuilder.SetCommandChecked(Shell.MenuBar, HiddenTasksCommand, _settings.ShowHiddenTasks);
    }
}
