using Bwc.Core;
using Bwc.UI.Shell;
using Microsoft.UI.Xaml;

namespace Bwc.Taskschd.App;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _ = ToolAppStartup.Begin(this, "taskschd", "Task Scheduler");
        Log.Info("Task Scheduler starting.");

        AppIdentity.SetCurrentProcessAppUserModelId(AppIdentity.TaskschdAppUserModelId);
        Log.Info("AppUserModelID: " + (AppIdentity.GetCurrentProcessAppUserModelId() ?? "(none)"));
        _window = new MainWindow();
        _window.Activate();
    }
}
