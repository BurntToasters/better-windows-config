using Bwc.Core;
using Bwc.Regedit;
using Bwc.Regedit.Controllers;
using Bwc.Regedit.Registry;
using Bwc.UI.Shell;
using Bwc.UI.Theme;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using System.Runtime.InteropServices;
using WinRT.Interop;

namespace Bwc.Regedit.App;

public sealed partial class MainWindow : Window
{
    private const string ToolId = "regedit";
    private const uint WmClose = 0x0010;

    private readonly SettingsStore<RegeditSettings> _settingsStore;
    private readonly string? _startupRegFile;
    private readonly ToolWindowPlacement _placement;
    private readonly DebouncedAction _settingsSave;
    private readonly IDisposable _caption;

    private bool _startupFileOpened;
    private bool _closeWhenWritesEnd;

    public MainWindow(string? startupRegFile = null)
    {
        _settingsStore = new SettingsStore<RegeditSettings>(
            AppPaths.SettingsFile(ToolId),
            RegeditSettingsContext.Default.RegeditSettings);
        _startupRegFile = startupRegFile;
        _settingsSave = new DebouncedAction(SaveSettings);

        RegeditSettings settings = LoadSettings();

        InitializeComponent();

        // The caption follows the palette from the first show, and the subscription ends in OnClosed.
        _caption = BwcCaption.Attach(WindowNative.GetWindowHandle(this));

        Title = RegeditStrings.Get("RegeditTitle");
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "bwc-regedit.ico"));

        // Placement is applied before the window is shown. Without a saved placement the DIP default is
        // scaled once the XamlRoot knows the monitor scale.
        _placement = new ToolWindowPlacement(AppWindow);
        if (!ApplySavedPlacement(settings))
        {
            _placement.ApplyDefaultSize(RootView);
        }

        RootView.ApplySettings(settings);
        RootView.ExitRequested += OnExitRequested;
        RootView.SettingsChanged += OnSettingsChanged;
        RootView.WriteFinished += OnWriteFinished;
        RootView.Loaded += OnRootViewLoaded;
        AppWindow.Closing += OnAppWindowClosing;
        _placement.StartTracking();
        Closed += OnClosed;

        // Dialogs are separate owned windows and need the main HWND before a command can open one.
        RootView.AttachWindow(WindowNative.GetWindowHandle(this));

        // RegeditRootView forwards this to the shell. The shell creates the router on Loaded.
        RootView.AttachMenuKeyboard(WindowNative.GetWindowHandle(this));
    }

    /// <summary>
    /// Brings the window forward for a second launch. A minimized window is restored first. A .reg path
    /// from the second launch opens the import confirmation.
    /// </summary>
    internal void HandleActivation(string? regFile)
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter && presenter.State == OverlappedPresenterState.Minimized)
        {
            presenter.Restore();
        }

        // A forwarded .reg file does not take the foreground. Its confirmation, or the open dialog it waits
        // behind, keeps focus; stealing it here would leave the user's open dialog without keyboard input.
        if (regFile is null)
        {
            Activate();
            _ = SetForegroundWindow(WindowNative.GetWindowHandle(this));
        }

        if (regFile is not null)
        {
            RootView.OpenRegistryFile(regFile);
        }
    }

    private void OnRootViewLoaded(object sender, RoutedEventArgs e)
    {
        if (_startupFileOpened)
        {
            return;
        }

        _startupFileOpened = true;

        if (_startupRegFile is not null)
        {
            RootView.OpenRegistryFile(_startupRegFile);
        }
    }

    private void OnExitRequested(object? sender, EventArgs e) => RequestClose();

    /// <summary>
    /// Closes the window the way its close button does: a WM_CLOSE to the window, so AppWindow.Closing runs and saves
    /// the window settings once. Window.Close skips that event, so a close through it would lose the saved bounds.
    /// </summary>
    private void RequestClose()
    {
        if (!PostMessageW(WindowNative.GetWindowHandle(this), WmClose, 0, 0))
        {
            Log.Warn("Registry Editor close request could not be posted to the window.");
        }
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (RootView.IsWriteInProgress)
        {
            // A registry write cannot be cancelled. The close waits for it, and runs when it ends.
            args.Cancel = true;
            _closeWhenWritesEnd = true;
            return;
        }

        _settingsSave.Flush();
    }

    private void OnWriteFinished(object? sender, EventArgs e)
    {
        if (!_closeWhenWritesEnd)
        {
            return;
        }

        _closeWhenWritesEnd = false;
        RequestClose();
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => _settingsSave.Schedule();

    /// <summary>
    /// Writes the view state and the window placement. Runs at close and after a setting change settles,
    /// so a font or theme choice is kept even when the window does not get its closing event.
    /// </summary>
    private void SaveSettings()
    {
        try
        {
            RegeditSettings snapshot = RootView.CaptureSettings();
            WindowBounds bounds = _placement.Capture(out bool maximized);

            snapshot.WindowX = bounds.X;
            snapshot.WindowY = bounds.Y;
            snapshot.WindowWidth = bounds.Width;
            snapshot.WindowHeight = bounds.Height;
            snapshot.WindowMaximized = maximized;
            _settingsStore.Save(snapshot);
        }
        catch (Exception ex)
        {
            Log.Warn("Registry Editor settings could not be saved: " + ex.Message);
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        RootView.ExitRequested -= OnExitRequested;
        RootView.SettingsChanged -= OnSettingsChanged;
        RootView.WriteFinished -= OnWriteFinished;
        RootView.Loaded -= OnRootViewLoaded;
        AppWindow.Closing -= OnAppWindowClosing;
        _placement.Dispose();
        _settingsSave.Dispose();
        RootView.DetachMenuKeyboard();
        _caption.Dispose();
        (Application.Current as App)?.ReleaseSingleInstance();
    }

    /// <summary>
    /// Applies the saved rectangle through the shared placement. Returns false when no complete rectangle was saved,
    /// which keeps the default size.
    /// </summary>
    private bool ApplySavedPlacement(RegeditSettings settings)
    {
        if (settings.WindowX is not { } x || settings.WindowY is not { } y ||
            settings.WindowWidth is not { } width || settings.WindowHeight is not { } height)
        {
            return false;
        }

        return _placement.ApplySaved(new WindowBounds(x, y, width, height), settings.WindowMaximized);
    }

    private RegeditSettings LoadSettings()
    {
        bool firstRun = !File.Exists(_settingsStore.Path);
        try
        {
            RegeditSettings settings = _settingsStore.Load();
            if (firstRun)
            {
                ApplyFirstRunLastKey(settings);
            }

            return settings;
        }
        catch (IOException ex)
        {
            Log.Warn("Registry Editor settings could not be loaded: " + ex.Message);
            var settings = new RegeditSettings();
            if (firstRun)
            {
                ApplyFirstRunLastKey(settings);
            }

            return settings;
        }
    }

    /// <summary>
    /// On the first run only, starts at classic regedit's LastKey. The value is read and never written.
    /// An isolated data root (BWC_DATA_ROOT) skips it, so test runs do not depend on the classic state.
    /// </summary>
    private static void ApplyFirstRunLastKey(RegeditSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(AppPaths.DataRootEnvironmentVariable)))
        {
            return;
        }

        string? classic = ClassicLastKey.Read();
        if (!string.IsNullOrWhiteSpace(classic))
        {
            settings.LastKey = classic;
        }
    }

#pragma warning disable SYSLIB1054 // The app project does not allow unsafe code, which LibraryImport needs.
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hwnd);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint hwnd, uint message, nuint wParam, nint lParam);
#pragma warning restore SYSLIB1054
}
