using Bwc.Core;
using Bwc.Services;
using Bwc.UI.Shell;
using Bwc.UI.Theme;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace Bwc.Services.App;

public sealed partial class MainWindow : Window
{
    private const string ToolId = "services";

    private readonly SettingsStore<ServicesSettings> _settingsStore;
    private readonly ToolWindowPlacement _placement;
    private readonly IDisposable _caption;

    public MainWindow()
    {
        _settingsStore = new SettingsStore<ServicesSettings>(
            AppPaths.SettingsFile(ToolId),
            ServicesSettingsContext.Default.ServicesSettings);
        ServicesSettings settings = LoadSettings();

        InitializeComponent();

        _caption = BwcCaption.Attach(WindowNative.GetWindowHandle(this));
        Title = RootView.WindowTitle;
        RootView.WindowTitleChanged += OnRootWindowTitleChanged;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "bwc-services.ico"));

        _placement = new ToolWindowPlacement(AppWindow);
        if (!ApplySavedPlacement(settings))
        {
            _placement.ApplyDefaultSize(RootView);
        }

        RootView.ApplySettings(settings);
        RootView.ExitRequested += OnExitRequested;
        AppWindow.Closing += OnAppWindowClosing;
        _placement.StartTracking();
        Closed += OnClosed;
    }

    private void OnExitRequested(object? sender, EventArgs args) => Close();

    private void OnRootWindowTitleChanged(object? sender, EventArgs args) => Title = RootView.WindowTitle;

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args) => SaveSettings();

    private void SaveSettings()
    {
        try
        {
            ServicesSettings snapshot = RootView.CaptureSettings();
            WindowBounds bounds = _placement.Capture(out bool maximized);
            snapshot.WindowX = bounds.X;
            snapshot.WindowY = bounds.Y;
            snapshot.WindowWidth = bounds.Width;
            snapshot.WindowHeight = bounds.Height;
            snapshot.WindowMaximized = maximized;
            _settingsStore.Save(snapshot);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Services settings could not be saved: " + exception.Message);
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        Closed -= OnClosed;
        RootView.ExitRequested -= OnExitRequested;
        RootView.WindowTitleChanged -= OnRootWindowTitleChanged;
        AppWindow.Closing -= OnAppWindowClosing;
        _placement.Dispose();
        _caption.Dispose();
    }

    private bool ApplySavedPlacement(ServicesSettings settings)
    {
        if (settings.WindowX is not { } x || settings.WindowY is not { } y ||
            settings.WindowWidth is not { } width || settings.WindowHeight is not { } height)
        {
            return false;
        }

        return _placement.ApplySaved(new WindowBounds(x, y, width, height), settings.WindowMaximized);
    }

    private ServicesSettings LoadSettings()
    {
        try
        {
            return _settingsStore.Load();
        }
        catch (IOException exception)
        {
            Log.Warn("Services settings could not be loaded: " + exception.Message);
            return new ServicesSettings();
        }
    }
}
