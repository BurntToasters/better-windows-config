using Bwc.Core;
using Bwc.UI.Shell;
using Microsoft.UI.Xaml;

namespace Bwc.Gpedit.App;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Logging and crash reporting start before anything else in the window path can fail.
        _ = ToolAppStartup.Begin(this, ToolId, "Local Group Policy Editor");
        Log.Info("Local Group Policy Editor starting.");

        // Must run before the first window is created.
        AppIdentity.SetCurrentProcessAppUserModelId(AppIdentity.GpeditAppUserModelId);
        Log.Info("AppUserModelID: " + (AppIdentity.GetCurrentProcessAppUserModelId() ?? "(none)"));
        _window = new MainWindow();
        _window.Activate();
    }

    private const string ToolId = "gpedit";
}
