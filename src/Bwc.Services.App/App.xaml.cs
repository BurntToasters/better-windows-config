using Bwc.Core;
using Bwc.UI.Shell;
using Microsoft.UI.Xaml;

namespace Bwc.Services.App;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _ = ToolAppStartup.Begin(this, "services", "Services");
        Log.Info("Services starting.");

        AppIdentity.SetCurrentProcessAppUserModelId(AppIdentity.ServicesAppUserModelId);
        Log.Info("AppUserModelID: " + (AppIdentity.GetCurrentProcessAppUserModelId() ?? "(none)"));
        _window = new MainWindow();
        _window.Activate();
    }
}
