using Bwc.Core;
using Bwc.UI.Interop;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace Bwc.UI.Shell;

/// <summary>Brings the window of a running application to the front, for a second launch.</summary>
public static class WindowActivation
{
    /// <summary>
    /// Restores a minimized window, activates it and asks Windows for the foreground. The second launch gives the right to
    /// take the foreground with <see cref="ForegroundGrant"/> before it sends its message. Returns false when Windows
    /// refused; the taskbar button then flashes.
    /// </summary>
    public static bool BringToFront(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }

        // Activate raises the window among the windows of this process only.
        window.Activate();
        if (Win32.SetForegroundWindow(WindowNative.GetWindowHandle(window)))
        {
            return true;
        }

        Log.Warn("Windows refused to bring the window to the front.");
        return false;
    }
}
