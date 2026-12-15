using Bwc.Core;
using Bwc.UI.Shell;
using Microsoft.UI.Xaml;

namespace Bwc.Secpol.App;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _ = ToolAppStartup.Begin(this, "secpol", "Local Security Policy");
        Log.Info("Security Policy starting.");

        AppIdentity.SetCurrentProcessAppUserModelId(AppIdentity.SecpolAppUserModelId);
        Log.Info("AppUserModelID: " + (AppIdentity.GetCurrentProcessAppUserModelId() ?? "(none)"));
        _window = new MainWindow();
        _window.Activate();
    }
}
