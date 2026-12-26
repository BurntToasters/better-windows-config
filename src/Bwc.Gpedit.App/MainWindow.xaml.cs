using Bwc.Gpedit.Policy;
using Bwc.UI.Shell;
using Microsoft.UI.Xaml;

namespace Bwc.Gpedit.App;

public sealed partial class MainWindow : Window
{
    private readonly ToolWindow<GpeditSettings> _toolWindow;

    public MainWindow()
    {
        InitializeComponent();

        Title = GpeditStrings.Get("GpeditTitle");
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "bwc-gpo.ico"));

        // The saved place is applied here, before App activates the window, so the window is first shown where it will
        // stay. The view loads the settings, because it needs them while it is created.
        _toolWindow = new ToolWindow<GpeditSettings>(this, "Local Group Policy Editor", RootView.SettingsStore, RootView.CaptureSettings);
        _ = _toolWindow.Place(RootView.SavedSettings, RootView);
        RootView.SettingsChanged += OnSettingsChanged;
        Closed += OnClosed;
    }

    private void OnSettingsChanged(object? sender, EventArgs args) => _toolWindow.ScheduleSave();

    private void OnClosed(object sender, WindowEventArgs args)
    {
        Closed -= OnClosed;
        RootView.SettingsChanged -= OnSettingsChanged;
        _toolWindow.Dispose();
    }
}
