using Bwc.Core;
using Bwc.Services.Properties;
using Bwc.UI.Console.Host;
using Bwc.UI.Console.List;
using Bwc.UI.Console.Shell;
using Bwc.UI.Menu;
using Windows.Foundation;

namespace Bwc.Services;

public sealed partial class ServicesRootView
{
    private const int ServiceStartCommand = 62001;
    private const int ServiceStopCommand = 62002;
    private const int ServicePauseCommand = 62003;
    private const int ServiceResumeCommand = 62004;
    private const int ServiceRestartCommand = 62005;
    private const int ServiceAllTasksCommand = 62006;
    private const int ServiceRefreshCommand = 62007;
    private const int ServiceConnectCommand = 62008;
    private const int ServicePropertiesCommand = 62009;

    private const int ServiceToolbarStart = 100;
    private const int ServiceToolbarStop = 101;
    private const int ServiceToolbarPause = 102;
    private const int ServiceToolbarResume = 103;
    private const int ServiceToolbarRestart = 104;

    private readonly ConsoleContextMenu _contextMenu = new();

    private void AddControlToolbars()
    {
        Shell.Toolbar.AddExtensionButton(ServiceToolbarStart, ToolLabel("ServicesCommandStart"), "\uE768", idText: "ServicesStart", toolTip: null, toggle: false);
        Shell.Toolbar.AddExtensionButton(ServiceToolbarStop, ToolLabel("ServicesCommandStop"), "\uE71A", idText: "ServicesStop", toolTip: null, toggle: false);
        Shell.Toolbar.AddExtensionButton(ServiceToolbarPause, ToolLabel("ServicesCommandPause"), "\uE769", idText: "ServicesPause", toolTip: null, toggle: false);
        Shell.Toolbar.AddExtensionButton(ServiceToolbarResume, ToolLabel("ServicesCommandResume"), "\uE768", idText: "ServicesResume", toolTip: null, toggle: false);
        Shell.Toolbar.AddExtensionButton(ServiceToolbarRestart, ToolLabel("ServicesCommandRestart"), "\uE72C", idText: "ServicesRestart", toolTip: null, toggle: false);
        Shell.Toolbar.SetButtonEnabled(ServiceToolbarStart, false);
        Shell.Toolbar.SetButtonEnabled(ServiceToolbarStop, false);
        Shell.Toolbar.SetButtonEnabled(ServiceToolbarPause, false);
        Shell.Toolbar.SetButtonEnabled(ServiceToolbarResume, false);
        Shell.Toolbar.SetButtonEnabled(ServiceToolbarRestart, false);
    }

    private static string ToolLabel(string key) => ServicesStrings.Commands(key).Replace("&", string.Empty, StringComparison.Ordinal);

    private ConsoleMenuExtensions CreateMenuExtensions()
    {
        List<ClassicCommandItem> actions =
        [
            ServiceCommandItem(ServiceCommand.Start, ServiceStartCommand),
            ServiceCommandItem(ServiceCommand.Stop, ServiceStopCommand),
            ServiceCommandItem(ServiceCommand.Pause, ServicePauseCommand),
            ServiceCommandItem(ServiceCommand.Resume, ServiceResumeCommand),
            ServiceCommandItem(ServiceCommand.Restart, ServiceRestartCommand),
            ClassicCommandItem.Separator,
            ClassicMenuBuilder.Command(ServicesStrings.Commands("ServicesCommandRefresh") + "\tF5", ServiceRefreshCommand, true, invoke: StartRefresh),
            ClassicCommandItem.Separator,
            ClassicMenuBuilder.Command(ServicesConnectStrings.Get("ServicesConnectAction"), ServiceConnectCommand, true, invoke: StartConnect),
        ];

        return new ConsoleMenuExtensions
        {
            ActionEntries = actions,
            ViewEntries = ConsoleViewStateBinder.CreateViewModeItems(
                mode => ServicesStrings.Commands(mode switch
                {
                    ConsoleListViewMode.LargeIcons => "ServicesCommandViewLargeIcons",
                    ConsoleListViewMode.SmallIcons => "ServicesCommandViewSmallIcons",
                    ConsoleListViewMode.List => "ServicesCommandViewList",
                    _ => "ServicesCommandViewDetail",
                }),
                mode => _list.ViewMode = mode),
            Exit = RequestClose,
            Options = _frameCommands.RunOptions,
            AddRemoveColumns = _frameCommands.RunColumns,
            CustomizeView = _frameCommands.RunCustomize,
            ExportList = _frameCommands.RunExport,
            HelpTopics = RunHelpTopics,
            WebSite = RunWebSite,
            About = () => _frameCommands.ShowAboutBox(ServicesStrings.Get("ServicesTitle")),
        };
    }

    private ClassicCommandItem ServiceCommandItem(ServiceCommand command, int id)
    {
        string key = command switch
        {
            ServiceCommand.Start => "ServicesCommandStart",
            ServiceCommand.Stop => "ServicesCommandStop",
            ServiceCommand.Pause => "ServicesCommandPause",
            ServiceCommand.Resume => "ServicesCommandResume",
            _ => "ServicesCommandRestart",
        };
        return ClassicMenuBuilder.Command(ServicesStrings.Commands(key), id, false, invoke: () => StartServiceCommand(command));
    }

    private IReadOnlyList<ClassicCommandItem> CreateServiceContextItems(bool localRoot)
    {
        ServiceCapabilities capability = localRoot ? ServiceCapabilities.None : Capabilities(SelectedState());
        bool canOpenProperties = !localRoot && SelectedServiceRecord is not null;
        List<ClassicCommandItem> tasks =
        [
            ClassicMenuBuilder.Command(ServicesStrings.Commands("ServicesCommandStart"), ServiceStartCommand, capability.Start, invoke: () => StartServiceCommand(ServiceCommand.Start)),
            ClassicMenuBuilder.Command(ServicesStrings.Commands("ServicesCommandStop"), ServiceStopCommand, capability.Stop, invoke: () => StartServiceCommand(ServiceCommand.Stop)),
            ClassicMenuBuilder.Command(ServicesStrings.Commands("ServicesCommandPause"), ServicePauseCommand, capability.Pause, invoke: () => StartServiceCommand(ServiceCommand.Pause)),
            ClassicMenuBuilder.Command(ServicesStrings.Commands("ServicesCommandResume"), ServiceResumeCommand, capability.Resume, invoke: () => StartServiceCommand(ServiceCommand.Resume)),
            ClassicMenuBuilder.Command(ServicesStrings.Commands("ServicesCommandRestart"), ServiceRestartCommand, capability.Restart, invoke: () => StartServiceCommand(ServiceCommand.Restart)),
        ];
        List<ClassicCommandItem> items = [];
        if (localRoot)
        {
            items.Add(ClassicMenuBuilder.Command(
                ServicesConnectStrings.Get("ServicesConnectAction"),
                ServiceConnectCommand,
                true,
                invoke: StartConnect));
            items.Add(ClassicCommandItem.Separator);
        }

        items.Add(ClassicMenuBuilder.Command(ServicesStrings.Commands("ServicesCommandAllTasks"), ServiceAllTasksCommand, true, children: tasks));
        items.Add(ClassicCommandItem.Separator);
        items.Add(ClassicMenuBuilder.Command(ServicesStrings.Commands("ServicesCommandRefresh"), ServiceRefreshCommand, true, invoke: StartRefresh));
        if (!localRoot)
        {
            items.Add(ClassicCommandItem.Separator);
            items.Add(ClassicMenuBuilder.Command(
                ServicePropertiesStrings.Get("MenuProperties"),
                ServicePropertiesCommand,
                canOpenProperties,
                invoke: OpenSelectedServiceProperties));
        }

        return items;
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
            case ConsoleToolbarIds.Properties:
                OpenSelectedServiceProperties();
                return;
            case ServiceToolbarStart:
                StartServiceCommand(ServiceCommand.Start);
                return;
            case ServiceToolbarStop:
                StartServiceCommand(ServiceCommand.Stop);
                return;
            case ServiceToolbarPause:
                StartServiceCommand(ServiceCommand.Pause);
                return;
            case ServiceToolbarResume:
                StartServiceCommand(ServiceCommand.Resume);
                return;
            case ServiceToolbarRestart:
                StartServiceCommand(ServiceCommand.Restart);
                return;
        }
    }

    private void OnContextMenuRequested(object? sender, ConsoleContextMenuEventArgs args)
    {
        if (args.Pane == ConsolePane.Result && args.FromKeyboard)
        {
            _list.RaiseContextAtFocus();
            return;
        }

        if (args.Pane == ConsolePane.Tree)
        {
            if (args.Position is { } position)
            {
                _ = _contextMenu.Show(
                    CreateServiceContextItems(localRoot: true),
                    Shell,
                    position,
                    Shell.XamlRoot,
                    _ => { },
                    Log.Warn);
            }
            else
            {
                _ = _contextMenu.Show(
                    CreateServiceContextItems(localRoot: true),
                    Shell.TreeContent,
                    new Point(24, 24),
                    Shell.XamlRoot,
                    _ => { },
                    Log.Warn);
            }

            return;
        }

        if (args.Pane == ConsolePane.Result)
        {
            _ = _contextMenu.Show(
                CreateServiceContextItems(localRoot: false),
                _list,
                new Point(8, 8),
                _list.XamlRoot,
                _ => { },
                Log.Warn);
        }
    }

    private void OnListContextMenuRequested(object? sender, ConsoleListContextEventArgs args)
    {
        Point point = args.Position ?? new Point(8, 8);
        _ = _contextMenu.Show(
            CreateServiceContextItems(localRoot: false),
            _list,
            point,
            _list.XamlRoot,
            _ => { },
            Log.Warn);
    }

    private void SyncViewChecks() => ConsoleViewStateBinder.SyncViewModeChecks(Shell.MenuBar, _list.ViewMode);

    private void SyncPropertiesCommandState() =>
        Shell.Toolbar.SetButtonEnabled(
            ConsoleToolbarIds.Properties,
            SelectedServiceRecord is not null && !_modalSlot.IsReserved);

    private void StartRefresh() => RefreshServicesAsync().Forget("Services refresh");

    private void StartConnect() => ConnectToAnotherComputerAsync().Forget("Services connection");

    private void StartServiceCommand(ServiceCommand command) => RunServiceCommandAsync(command).Forget("Services command");
}
