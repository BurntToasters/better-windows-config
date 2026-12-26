using Bwc.Core;
using Bwc.UI.Shell;
using Microsoft.UI.Xaml;

namespace Bwc.Services.App;

public sealed partial class MainWindow : Window
{
    private const string ToolId = "services";
    private const string LogName = "Services";

    private readonly ToolWindow<ServicesSettings> _toolWindow;

    public MainWindow()
    {
        var store = new SettingsStore<ServicesSettings>(AppPaths.SettingsFile(ToolId), ServicesSettingsContext.Default.ServicesSettings);
        ServicesSettings settings = ToolWindow<ServicesSettings>.Load(store, LogName);

        InitializeComponent();

        Title = RootView.WindowTitle;
        RootView.WindowTitleChanged += OnRootWindowTitleChanged;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "bwc-services.ico"));

        _toolWindow = new ToolWindow<ServicesSettings>(this, LogName, store, RootView.CaptureSettings);
        _ = _toolWindow.Place(settings, RootView);

        RootView.ApplySettings(settings);
        RootView.SettingsChanged += OnSettingsChanged;
        RootView.ExitRequested += OnExitRequested;
        Closed += OnClosed;
    }

    private void OnSettingsChanged(object? sender, EventArgs args) => _toolWindow.ScheduleSave();

    private void OnExitRequested(object? sender, EventArgs args) => _toolWindow.RequestClose();

    private void OnRootWindowTitleChanged(object? sender, EventArgs args) => Title = RootView.WindowTitle;

    private void OnClosed(object sender, WindowEventArgs args)
    {
        Closed -= OnClosed;
        RootView.SettingsChanged -= OnSettingsChanged;
        RootView.ExitRequested -= OnExitRequested;
        RootView.WindowTitleChanged -= OnRootWindowTitleChanged;
        _toolWindow.Dispose();
    }
}
