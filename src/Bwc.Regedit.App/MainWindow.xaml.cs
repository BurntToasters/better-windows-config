using Bwc.Core;
using Bwc.Regedit.Controllers;
using Bwc.Regedit.Registry;
using Bwc.Registry;
using Bwc.UI.Shell;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace Bwc.Regedit.App;

public sealed partial class MainWindow : Window
{
    private const string ToolId = "regedit";
    private const string LogName = "Registry Editor";

    private readonly string? _startupRegFile;
    private readonly ToolWindow<RegeditSettings> _toolWindow;

    private bool _startupFileOpened;

    public MainWindow(string? startupRegFile = null)
    {
        var store = new SettingsStore<RegeditSettings>(
            AppPaths.SettingsFile(ToolId),
            RegeditSettingsContext.Default.RegeditSettings);
        _startupRegFile = startupRegFile;

        bool firstRun = !File.Exists(store.Path);
        RegeditSettings settings = ToolWindow<RegeditSettings>.Load(store, LogName);
        if (firstRun)
        {
            ApplyFirstRunLastKey(settings);
        }

        InitializeComponent();

        Title = RegeditStrings.Get("RegeditTitle");
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "bwc-regedit.ico"));

        _toolWindow = new ToolWindow<RegeditSettings>(this, LogName, store, RootView.CaptureSettings)
        {
            // A registry write cannot be cancelled. The close waits for it and for the message about its result.
            HoldClose = HoldCloseDuringWrite,
        };
        _ = _toolWindow.Place(settings, RootView);

        RootView.ApplySettings(settings);
        RootView.ExitRequested += OnExitRequested;
        RootView.SettingsChanged += OnSettingsChanged;
        RootView.BecameIdle += OnBecameIdle;
        RootView.Loaded += OnRootViewLoaded;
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
        // A forwarded .reg file does not take the foreground. Its confirmation, or the open dialog it waits
        // behind, keeps focus; stealing it here would leave the user's open dialog without keyboard input.
        if (regFile is null)
        {
            _ = WindowActivation.BringToFront(this);
        }
        else
        {
            if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            {
                presenter.Restore();
            }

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

    private void OnExitRequested(object? sender, EventArgs e) => _toolWindow.RequestClose();

    private void OnBecameIdle(object? sender, EventArgs e) => _toolWindow.ReleaseHeldClose();

    private bool HoldCloseDuringWrite()
    {
        bool hold = RootView.IsWriteInProgress;
        Log.Info(hold
            ? "Registry Editor close request waits for a registry write."
            : "Registry Editor close request accepted.");
        return hold;
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => _toolWindow.ScheduleSave();

    private void OnClosed(object sender, WindowEventArgs args)
    {
        RootView.ExitRequested -= OnExitRequested;
        RootView.SettingsChanged -= OnSettingsChanged;
        RootView.BecameIdle -= OnBecameIdle;
        RootView.Loaded -= OnRootViewLoaded;
        _toolWindow.Dispose();
        RootView.DetachMenuKeyboard();
        Log.Info("Registry Editor window closed.");
        (Application.Current as App)?.ReleaseSingleInstance();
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
            // Classic writes the word for Computer in the language of Windows. The tree knows the English word only.
            settings.LastKey = RegistryPath.TryParse(classic, out RegistryPath? path) ? path.ToDisplayString() : classic;
        }
    }
}
