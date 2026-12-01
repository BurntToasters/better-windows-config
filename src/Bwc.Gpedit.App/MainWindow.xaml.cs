using Bwc.Gpedit;
using Bwc.UI.Console.Host;
using Bwc.UI.Shell;
using Bwc.UI.Theme;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace Bwc.Gpedit.App;

public sealed partial class MainWindow : Window
{
    private readonly ToolWindowPlacement _placement;
    private readonly IDisposable _caption;

    public MainWindow()
    {
        InitializeComponent();

        // The caption follows the palette from the first show, and the subscription ends in OnClosed.
        _caption = BwcCaption.Attach(WindowNative.GetWindowHandle(this));

        Title = GpeditStrings.Get("GpeditTitle");
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "bwc-gpo.ico"));

        // The saved place is applied here, before App activates the window, so the window is first shown where it will
        // stay. The view saves the rectangle again at close. Without a saved place the DIP default is scaled once the
        // XamlRoot knows the monitor scale.
        _placement = new ToolWindowPlacement(AppWindow);
        if (!ApplySavedPlacement(RootView.SavedPlacement))
        {
            _placement.ApplyDefaultSize(RootView);
        }

        RootView.AttachPlacement(_placement);
        Closed += OnClosed;
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        Closed -= OnClosed;
        _placement.Dispose();
        _caption.Dispose();
    }

    /// <summary>
    /// Moves and sizes the window from the saved rectangle, fitted into the work area of the display it overlaps (or the
    /// nearest one). Returns false when no usable rectangle was saved, which keeps the default size.
    /// </summary>
    private bool ApplySavedPlacement(ConsoleSavedPlacement? placement)
    {
        if (placement is not { } saved)
        {
            return false;
        }

        return _placement.ApplySaved(new WindowBounds(saved.X, saved.Y, saved.Width, saved.Height), saved.Maximized);
    }
}
