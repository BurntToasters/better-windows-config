using Bwc.Core;
using Bwc.UI.Shell;
using Microsoft.UI.Xaml;

namespace Bwc.Taskschd.App;

public sealed partial class MainWindow : Window
{
    private const string ToolId = "taskschd";
    private const string LogName = "Task Scheduler";

    private readonly ToolWindow<TaskschdSettings> _toolWindow;

    public MainWindow()
    {
        var store = new SettingsStore<TaskschdSettings>(AppPaths.SettingsFile(ToolId), TaskschdSettingsContext.Default.TaskschdSettings);
        TaskschdSettings settings = ToolWindow<TaskschdSettings>.Load(store, LogName);

        InitializeComponent();

        Title = RootView.WindowTitle;
        RootView.WindowTitleChanged += OnRootWindowTitleChanged;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "bwc-taskschd.ico"));

        _toolWindow = new ToolWindow<TaskschdSettings>(this, LogName, store, RootView.CaptureSettings);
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
