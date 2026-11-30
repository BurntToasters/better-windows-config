using Bwc.UI.Dialogs;

namespace Bwc.UI.Theme;

/// <summary>
/// Sets the caption of a top-level window to the app palette. The dark palette asks DWM for the immersive dark
/// caption. The light palette and high contrast keep the system caption.
/// </summary>
/// <remarks>
/// Call <see cref="Attach"/> on the UI thread when the window gets its HWND, before the window is first shown. The
/// returned object removes the palette subscription, so dispose it when the window closes. The attribute goes through
/// <see cref="NativeDialogApi"/>. A failing HRESULT (an older Windows) is ignored, and nothing here throws.
/// </remarks>
public static class BwcCaption
{
    private const uint DwmwaUseImmersiveDarkMode = 20;

    /// <summary>
    /// Sets the caption for the current palette and subscribes the window to palette changes. Dispose the result when
    /// the window closes, which removes the subscription.
    /// </summary>
    public static IDisposable Attach(nint hwnd)
    {
        Apply(hwnd);
        return new PaletteSubscription(hwnd);
    }

    /// <summary>
    /// Sets the immersive dark attribute: 1 on the dark palette, 0 otherwise. A window that cannot take the attribute
    /// keeps the caption Windows draws. Does nothing for a zero handle.
    /// </summary>
    public static void Apply(nint hwnd)
    {
        if (hwnd == 0)
        {
            return;
        }

        int useDark = BwcTheme.Current.Kind == BwcThemeKind.Dark ? 1 : 0;
        try
        {
            unsafe
            {
                _ = NativeDialogApi.DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, &useDark, sizeof(int));
            }
        }
        catch (Exception)
        {
            // The caption color is cosmetic. A failed call leaves the system caption in place.
        }
    }

    /// <summary>
    /// Forces a non-client repaint, so a caption change shows at once. The window keeps its position, size, and order.
    /// </summary>
    private static void Repaint(nint hwnd)
    {
        _ = Win32Dialog.SetWindowPos(
            hwnd,
            0,
            0,
            0,
            0,
            0,
            Win32Dialog.SWP_NOMOVE | Win32Dialog.SWP_NOSIZE | Win32Dialog.SWP_NOZORDER |
                Win32Dialog.SWP_NOACTIVATE | Win32Dialog.SWP_FRAMECHANGED);
    }

    /// <summary>
    /// The palette subscription of one window. <see cref="BwcTheme"/> raises Changed on the UI thread (system changes
    /// are queued to it), so the handler needs no marshalling.
    /// </summary>
    private sealed class PaletteSubscription : IDisposable
    {
        private readonly nint _hwnd;
        private bool _attached;

        internal PaletteSubscription(nint hwnd)
        {
            _hwnd = hwnd;
            _attached = true;
            BwcTheme.Changed += OnPaletteChanged;
        }

        private void OnPaletteChanged(object? sender, EventArgs e)
        {
            if (!_attached)
            {
                return;
            }

            Apply(_hwnd);
            Repaint(_hwnd);
        }

        public void Dispose()
        {
            if (!_attached)
            {
                return;
            }

            _attached = false;
            BwcTheme.Changed -= OnPaletteChanged;
        }
    }
}
