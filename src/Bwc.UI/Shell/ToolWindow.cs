using Bwc.Core;
using Bwc.UI.Interop;
using Bwc.UI.Theme;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace Bwc.UI.Shell;

/// <summary>
/// The window code that every application head needs: the saved place, the settings file, closing, the caption color and
/// the owner of the crash box. The head creates one after InitializeComponent, places the window before the first show,
/// and disposes it when the window has closed. Failure modes: docs/failure-modes/app-services.md.
/// </summary>
/// <typeparam name="TSettings">The settings of the application. The helper fills the window part of them.</typeparam>
public sealed class ToolWindow<TSettings> : IDisposable
    where TSettings : class, IWindowPlacementSettings, new()
{
    private readonly AppWindow _appWindow;
    private readonly nint _hwnd;
    private readonly string _name;
    private readonly SettingsStore<TSettings> _store;
    private readonly Func<TSettings> _capture;
    private readonly ToolWindowPlacement _placement;
    private readonly DebouncedAction _save;
    private readonly IDisposable _caption;
    private readonly SessionEndHook _sessionEnd;
    private bool _closeHeld;
    private bool _disposed;

    /// <param name="window">The window of the application.</param>
    /// <param name="name">The name of the application in the log.</param>
    /// <param name="store">The settings file.</param>
    /// <param name="capture">Returns the settings to save. The helper sets the window part before the save.</param>
    public ToolWindow(Window window, string name, SettingsStore<TSettings> store, Func<TSettings> capture)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(capture);
        _appWindow = window.AppWindow;
        _hwnd = WindowNative.GetWindowHandle(window);
        _name = name;
        _store = store;
        _capture = capture;
        _placement = new ToolWindowPlacement(_appWindow);
        _save = new DebouncedAction(Save);
        _caption = BwcCaption.Attach(_hwnd);
        _sessionEnd = new SessionEndHook(_hwnd, _save.Flush);
        CrashHandler.SetOwnerWindow(_hwnd);
        _appWindow.Closing += OnClosing;
    }

    /// <summary>
    /// Asked when the window is about to close. True keeps the window open, for work that cannot be stopped. The head calls
    /// <see cref="ReleaseHeldClose"/> when that work has ended.
    /// </summary>
    public Func<bool>? HoldClose { get; set; }

    /// <summary>Reads the settings. A file that cannot be read gives the defaults, and the store then refuses a save.</summary>
    public static TSettings Load(SettingsStore<TSettings> store, string name)
    {
        ArgumentNullException.ThrowIfNull(store);
        try
        {
            return store.Load();
        }
        catch (IOException ex)
        {
            Log.Warn($"{name} settings could not be loaded: {ex.Message}");
            return new TSettings();
        }
    }

    /// <summary>
    /// Moves the window to its saved place and follows it from then on. Call it before the window is first shown. Returns
    /// false when no usable place was saved. The window then gets the default size at the scale of
    /// <paramref name="defaultSizeSource"/>, or keeps its size when that is null.
    /// </summary>
    /// <param name="settings">The loaded settings.</param>
    /// <param name="defaultSizeSource">The content of the window, or null when the head has its own default size.</param>
    /// <param name="minimumWidth">The smallest width the head can use, in physical pixels.</param>
    /// <param name="minimumHeight">The smallest height the head can use, in physical pixels.</param>
    public bool Place(TSettings settings, FrameworkElement? defaultSizeSource, int minimumWidth = 0, int minimumHeight = 0)
    {
        ArgumentNullException.ThrowIfNull(settings);
        bool applied = settings is { WindowX: { } x, WindowY: { } y, WindowWidth: { } width, WindowHeight: { } height }
            && _placement.ApplySaved(new WindowBounds(x, y, width, height), settings.WindowMaximized, minimumWidth, minimumHeight);
        if (!applied && defaultSizeSource is not null)
        {
            _placement.ApplyDefaultSize(defaultSizeSource);
        }

        _placement.StartTracking();
        return applied;
    }

    /// <summary>Saves the settings a short time after the last call, so a drag writes the file once.</summary>
    public void ScheduleSave() => _save.Schedule();

    /// <summary>
    /// Closes the window the way its close button does: a WM_CLOSE to the window, so <c>AppWindow.Closing</c> runs and the
    /// settings are saved. <c>Window.Close</c> skips that event, so a close through it would lose the saved place.
    /// </summary>
    public void RequestClose()
    {
        if (!_disposed && !Win32.PostMessageW(_hwnd, Win32.WM_CLOSE, 0, 0))
        {
            Log.Warn($"{_name} close request could not be posted to the window.");
        }
    }

    /// <summary>Closes the window when a close was asked for while <see cref="HoldClose"/> kept it open.</summary>
    public void ReleaseHeldClose()
    {
        if (_closeHeld)
        {
            _closeHeld = false;
            RequestClose();
        }
    }

    /// <summary>Ends every subscription. Call it when the window has closed.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _appWindow.Closing -= OnClosing;
        _sessionEnd.Dispose();
        _save.Dispose();
        _placement.Dispose();
        _caption.Dispose();
        CrashHandler.SetOwnerWindow(0);
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (HoldClose?.Invoke() == true)
        {
            args.Cancel = true;
            _closeHeld = true;
            return;
        }

        _save.Flush();
    }

    private void Save()
    {
        try
        {
            TSettings snapshot = _capture();
            WindowBounds bounds = _placement.Capture(out bool maximized);
            snapshot.WindowX = bounds.X;
            snapshot.WindowY = bounds.Y;
            snapshot.WindowWidth = bounds.Width;
            snapshot.WindowHeight = bounds.Height;
            snapshot.WindowMaximized = maximized;
            _store.Save(snapshot);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A failed save must not stop the window from closing.
            Log.Warn($"{_name} settings could not be saved: {ex.Message}");
        }
    }
}
