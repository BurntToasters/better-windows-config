using Bwc.Core;
using Bwc.UI.Shell;
using Microsoft.UI.Xaml;

namespace Bwc.Secpol.App;

public sealed partial class MainWindow : Window
{
    private const string ToolId = "secpol";
    private const string LogName = "Security Policy";

    private readonly ToolWindow<SecpolSettings> _toolWindow;

    public MainWindow()
    {
        var store = new SettingsStore<SecpolSettings>(AppPaths.SettingsFile(ToolId), SecpolSettingsContext.Default.SecpolSettings);
        SecpolSettings settings = ToolWindow<SecpolSettings>.Load(store, LogName);

        InitializeComponent();

        Title = RootView.WindowTitle;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "bwc-secpol.ico"));

        _toolWindow = new ToolWindow<SecpolSettings>(this, LogName, store, RootView.CaptureSettings)
        {
            // A policy write cannot be cancelled. The close waits for it, and runs when it ends.
            HoldClose = () => RootView.IsWriteInProgress,
        };
        _ = _toolWindow.Place(settings, RootView);

        RootView.ApplySettings(settings);
        RootView.SettingsChanged += OnSettingsChanged;
        RootView.ExitRequested += OnExitRequested;
        RootView.WriteFinished += OnWriteFinished;
        Closed += OnClosed;
    }

    private void OnSettingsChanged(object? sender, EventArgs args) => _toolWindow.ScheduleSave();

    private void OnExitRequested(object? sender, EventArgs args) => _toolWindow.RequestClose();

    private void OnWriteFinished(object? sender, EventArgs args) => _toolWindow.ReleaseHeldClose();

    private void OnClosed(object sender, WindowEventArgs args)
    {
        Closed -= OnClosed;
        RootView.SettingsChanged -= OnSettingsChanged;
        RootView.ExitRequested -= OnExitRequested;
        RootView.WriteFinished -= OnWriteFinished;
        _toolWindow.Dispose();
    }
}
