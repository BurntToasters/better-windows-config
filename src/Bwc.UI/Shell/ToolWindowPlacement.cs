using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace Bwc.UI.Shell;

/// <summary>
/// The saved placement of a tool window: applies the saved rectangle before the first show, falls back to the DIP
/// default size, tracks the normal rectangle while the window is restored, and captures the rectangle for the save.
/// The head applies the placement before it activates the window.
/// </summary>
public sealed class ToolWindowPlacement : IDisposable
{
    /// <summary>The default window width in DIP, scaled to the monitor on the first Loaded.</summary>
    public const int DefaultWidthDip = 1000;

    /// <summary>The default window height in DIP, scaled to the monitor on the first Loaded.</summary>
    public const int DefaultHeightDip = 700;

    private readonly AppWindow _appWindow;
    private WindowBounds? _normalBounds;
    private bool _tracking;
    private FrameworkElement? _sizeSource;

    /// <summary>Creates the placement for one window. Nothing is applied or subscribed until a call says so.</summary>
    public ToolWindowPlacement(AppWindow appWindow)
    {
        _appWindow = appWindow;
    }

    /// <summary>
    /// Moves and sizes the window to the saved rectangle, fitted into the work area of the display it overlaps (or the
    /// nearest one), then maximizes it when the saved state was maximized. Returns false when no usable rectangle was
    /// saved, and then nothing is changed.
    /// </summary>
    public bool ApplySaved(WindowBounds saved, bool maximized)
    {
        if (!WindowPlacement.IsUsable(saved))
        {
            return false;
        }

        var savedRect = new RectInt32(saved.X, saved.Y, saved.Width, saved.Height);
        DisplayArea display = DisplayArea.GetFromRect(savedRect, DisplayAreaFallback.Nearest);
        RectInt32 work = display.WorkArea;
        WindowBounds fitted = WindowPlacement.FitInto(saved, new WindowBounds(work.X, work.Y, work.Width, work.Height));

        _appWindow.MoveAndResize(new RectInt32(fitted.X, fitted.Y, fitted.Width, fitted.Height));
        _normalBounds = fitted;
        if (maximized && _appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.Maximize();
        }

        return true;
    }

    /// <summary>
    /// Sizes the window to the DIP default and, on the first Loaded of <paramref name="scaleSource"/>, sizes it again
    /// scaled to the monitor. The first call is made before the window is shown, so the unscaled size is the one at
    /// the first show, as before.
    /// </summary>
    public void ApplyDefaultSize(FrameworkElement scaleSource)
    {
        _appWindow.Resize(new SizeInt32(DefaultWidthDip, DefaultHeightDip));
        _sizeSource = scaleSource;
        scaleSource.Loaded += OnSizeSourceLoaded;
    }

    /// <summary>Starts keeping the normal rectangle up to date from <c>AppWindow.Changed</c>. Idempotent.</summary>
    public void StartTracking()
    {
        if (_tracking)
        {
            return;
        }

        _appWindow.Changed += OnAppWindowChanged;
        _tracking = true;
    }

    /// <summary>Stops keeping the normal rectangle up to date. The last rectangle is kept. Idempotent.</summary>
    public void StopTracking()
    {
        if (!_tracking)
        {
            return;
        }

        _appWindow.Changed -= OnAppWindowChanged;
        _tracking = false;
    }

    /// <summary>
    /// The rectangle to save and whether the window is maximized. A restored window saves its current rectangle. A
    /// maximized or minimized window saves the last normal rectangle, so the restore comes back to the normal size.
    /// </summary>
    public WindowBounds Capture(out bool maximized)
    {
        bool restored = _appWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored };
        WindowBounds bounds = restored ? CurrentBounds() : _normalBounds ?? CurrentBounds();
        maximized = _appWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
        return bounds;
    }

    /// <summary>Stops tracking and drops a default-size subscription that has not fired yet.</summary>
    public void Dispose()
    {
        StopTracking();
        if (_sizeSource is { } source)
        {
            source.Loaded -= OnSizeSourceLoaded;
            _sizeSource = null;
        }
    }

    private void OnSizeSourceLoaded(object sender, RoutedEventArgs e)
    {
        FrameworkElement? source = _sizeSource;
        if (source is null)
        {
            return;
        }

        source.Loaded -= OnSizeSourceLoaded;
        _sizeSource = null;

        // AppWindow.Resize takes physical pixels. Scale the DIP default once the XamlRoot knows the monitor scale, so
        // 1000x700 stays 1000x700 DIP on a 200 percent display.
        double scale = source.XamlRoot?.RasterizationScale ?? 1.0;
        _appWindow.Resize(new SizeInt32(
            (int)Math.Round(DefaultWidthDip * scale),
            (int)Math.Round(DefaultHeightDip * scale)));
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidPositionChange && !args.DidSizeChange)
        {
            return;
        }

        if (sender.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored })
        {
            _normalBounds = CurrentBounds();
        }
    }

    private WindowBounds CurrentBounds() =>
        new(_appWindow.Position.X, _appWindow.Position.Y, _appWindow.Size.Width, _appWindow.Size.Height);
}
