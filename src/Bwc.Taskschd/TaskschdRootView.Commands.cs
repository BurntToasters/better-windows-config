using Bwc.UI.Console.Host;
using Bwc.UI.Console.List;
using Bwc.UI.Console.Shell;
using Bwc.UI.Menu;

namespace Bwc.Taskschd;

public sealed partial class TaskschdRootView
{
    private const int RefreshCommand = 63001;

    private ConsoleMenuExtensions CreateMenuExtensions() => new()
    {
        ActionEntries =
        [
            ClassicMenuBuilder.Command(TaskschdStrings.Commands("Refresh") + "\tF5", RefreshCommand, true, invoke: StartRefresh),
            ClassicCommandItem.Separator,
        ],
        ViewEntries = ConsoleViewStateBinder.CreateViewModeItems(
            mode => TaskschdStrings.Commands(mode switch
            {
                ConsoleListViewMode.LargeIcons => "ViewLargeIcons",
                ConsoleListViewMode.SmallIcons => "ViewSmallIcons",
                ConsoleListViewMode.List => "ViewList",
                _ => "ViewDetail",
            }),
            mode => _list.ViewMode = mode),
        Exit = RequestClose,
        Options = _frameCommands.RunOptions,
        AddRemoveColumns = _frameCommands.RunColumns,
        CustomizeView = _frameCommands.RunCustomize,
        ExportList = _frameCommands.RunExport,
        HelpTopics = RunHelpTopics,
        WebSite = RunWebSite,
        About = () => _frameCommands.ShowAboutBox(TaskschdStrings.Get("Title")),
    };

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

    private void SyncViewChecks() => ConsoleViewStateBinder.SyncViewModeChecks(Shell.MenuBar, _list.ViewMode);
}
