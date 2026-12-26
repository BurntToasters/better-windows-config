using System.Runtime.InteropServices;
using Bwc.Core;
using Bwc.UI.Theme;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace Bwc.UI.Dialogs;

/// <summary>
/// Owned modal dialog window. The owner HWND is disabled while the dialog is open, and the result task completes
/// exactly once on Closed. <see cref="ClassicDialog"/> gives it its content, its size and place, and its keys.
/// </summary>
public abstract partial class ModalDialogWindow : Window
{
    private TaskCompletionSource<bool>? _completion;
    private nint _ownerHwnd;
    private nint _dialogHwnd;
    private bool _ownerDisabled;
    private int _closeStarted;
    private int _closed;
    private int _closeCleanupStarted;
    private int _ownerShuttingDown;
    private AppWindow? _appWindow;
    private bool _accepted;
    private DialogMinimumSize? _minimumSize;
    private IDisposable? _caption;

    /// <summary>True after the primary action succeeded and before the window closed.</summary>
    public bool Accepted => _accepted;

    /// <summary>The HWND passed to <see cref="ShowAsync(nint)"/> while this owned dialog is open.</summary>
    protected nint OwnerWindowHandle => _ownerHwnd;

    /// <summary>The HWND of this dialog, for a native child editor that must preserve modal ownership.</summary>
    protected nint DialogWindowHandle => _dialogHwnd != 0 ? _dialogHwnd : WindowNative.GetWindowHandle(this);

    /// <summary>True after close has begun or the window has already closed.</summary>
    protected bool IsClosedOrClosing =>
        Volatile.Read(ref _closeStarted) != 0 ||
        Volatile.Read(ref _closed) != 0 ||
        (_completion?.Task.IsCompleted ?? false);

    /// <summary>True while the native owner window still exists.</summary>
    protected bool IsOwnerWindowOpen => _ownerHwnd != 0 && Win32Dialog.IsWindow(_ownerHwnd) != 0;

    /// <summary>
    /// True for a dialog the user can resize. Opt-in: the default is false, so every dialog keeps a fixed frame. A resizable
    /// dialog still has no maximize or minimize box, and <see cref="MinimumClientSize"/> is its smallest client area.
    /// </summary>
    protected virtual bool IsResizableDialog => false;

    /// <summary>
    /// The smallest client size in pixels of a resizable dialog at this window DPI. Asked each time the system asks for
    /// the minimum, so a DPI change is followed. A zero width or height leaves the system minimum for that direction.
    /// </summary>
    protected virtual (int Width, int Height) MinimumClientSize(uint dpi) => (0, 0);

    /// <summary>
    /// Shows the window owned by <paramref name="ownerHwnd"/> and returns true when the primary
    /// action completed. A second call returns the first task instead of creating a second modal.
    /// </summary>
    public Task<bool> ShowAsync(nint ownerHwnd)
    {
        if (_completion is not null)
        {
            return _completion.Task;
        }

        if (ownerHwnd == 0)
        {
            throw new ArgumentException("A modal dialog needs an owner HWND.", nameof(ownerHwnd));
        }

        _completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ownerHwnd = ownerHwnd;

        try
        {
            nint dialogHwnd = WindowNative.GetWindowHandle(this);
            _dialogHwnd = dialogHwnd;
            _ = Win32Dialog.SetWindowLongPtr(dialogHwnd, Win32Dialog.GWLP_HWNDPARENT, ownerHwnd);

            // The caption follows the palette from before the first show: the window is not activated until below.
            _caption = BwcCaption.Attach(dialogHwnd);

            var presenter = OverlappedPresenter.CreateForDialog();
            presenter.IsModal = true;
            presenter.IsResizable = IsResizableDialog;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            AppWindow.SetPresenter(presenter);
            AppWindow.IsShownInSwitchers = false;

            ApplySizeAndPosition(ownerHwnd);
            if (IsResizableDialog)
            {
                _minimumSize = new DialogMinimumSize(dialogHwnd, MinimumClientSize);
                _ = _minimumSize.Install();
            }

            Closed += OnClosed;
            Activated += OnWindowActivated;
            _appWindow = AppWindow;
            _appWindow.Closing += OnClosing;

            // The owner can be disabled already, by another dialog that it owns. That dialog enables it again, not this one.
            _ownerDisabled = Win32Dialog.EnableWindow(ownerHwnd, 0) == 0;
            Activate();
        }
        catch (Exception ex)
        {
            UiDiagnostics.Warn?.Invoke("A modal dialog could not be shown: " + ex.Message);
            AbandonShow();
        }

        return _completion.Task;
    }

    /// <summary>
    /// Runs when the dialog could not be shown. The owner is restored, the caller gets false, and the window is
    /// closed. A derived dialog releases what it subscribed to here, because its Closed event may never run.
    /// </summary>
    protected virtual void OnShowAbandoned()
    {
    }

    /// <summary>Runs once after the native dialog window closes or its HWND has already been detached.</summary>
    protected virtual void OnDialogWindowClosed()
    {
    }

    private void AbandonShow()
    {
        RestoreOwner();
        ReleaseMinimumSize();
        ReleaseCaption();
        _completion?.TrySetResult(false);
        OnShowAbandoned();
        try
        {
            Close();
        }
        catch (InvalidOperationException ex)
        {
            // The window was never shown, so there is nothing else to clean up.
            UiDiagnostics.Warn?.Invoke("A dialog that was not shown could not be closed: " + ex.Message);
        }
        catch (COMException ex)
        {
            // The window handle is already gone. The owner was restored above.
            UiDiagnostics.Warn?.Invoke("A dialog whose window handle is gone could not be closed: " + ex.Message);
        }
    }

    /// <summary>
    /// Closes the dialog and gives the owner back first. <c>Window.Close</c> does not raise
    /// <see cref="AppWindow.Closing"/>, so every programmatic close needs the restore here. The owner is
    /// enabled and activated while the dialog still exists. This hides the base method for subclasses.
    /// </summary>
    public new void Close()
    {
        CloseCore(restoreOwner: true);
    }

    /// <summary>Closes this child as its owner shuts down without trying to reactivate the closing owner.</summary>
    public void CloseForOwnerShutdown()
    {
        Interlocked.Exchange(ref _ownerShuttingDown, 1);
        _accepted = false;
        CloseCore(restoreOwner: false);
    }

    private void CloseCore(bool restoreOwner)
    {
        if (Volatile.Read(ref _closed) != 0)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _closeStarted, 1, 0) != 0)
        {
            if (Volatile.Read(ref _ownerShuttingDown) != 0 &&
                (_dialogHwnd == 0 || Win32Dialog.IsWindow(_dialogHwnd) == 0))
            {
                CompleteClose();
            }

            return;
        }

        if (restoreOwner && Volatile.Read(ref _ownerShuttingDown) == 0)
        {
            RestoreOwner();
        }

        nint hwnd = _dialogHwnd;
        if (hwnd == 0 || Win32Dialog.IsWindow(hwnd) == 0)
        {
            CompleteClose();
            return;
        }

        try
        {
            base.Close();
        }
        catch (Exception error) when (error is InvalidOperationException or COMException)
        {
            // The HWND can disappear between IsWindow and Window.Close during owner shutdown.
            CompleteClose();
        }
    }

    /// <summary>
    /// Runs each time the dialog becomes the active window. Windows resets keyboard focus on activation, so
    /// subclasses put focus back inside the dialog here; otherwise Enter and Escape never reach it.
    /// </summary>
    protected virtual void OnDialogActivated()
    {
    }

    /// <summary>Subclasses set their result here and return false to keep the dialog open.</summary>
    protected virtual bool TryAccept() => true;

    /// <summary>
    /// Asked when a close request arrives from the title bar, Alt+F4, or the system menu. False refuses the
    /// request: the window stays open and the owner stays disabled. Escape, Enter, OK, Cancel, and a
    /// programmatic <c>Close()</c> do not ask, because they are not close requests from the caption.
    /// The default allows every close, so other dialogs keep their Close box.
    /// </summary>
    protected virtual bool IsCloseAllowed() => true;

    /// <summary>
    /// Runs the primary action and closes the dialog when it succeeded. A failure that the action did not handle is shown,
    /// and the dialog stays open with what the user entered.
    /// </summary>
    protected void Accept()
    {
        if (_accepted)
        {
            return;
        }

        try
        {
            if (!TryAccept())
            {
                return;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warn($"The primary action of a dialog failed ({exception.GetType().Name}).");
            ErrorDialog.ForMessage(Title, exception.Message).ShowAsync(DialogWindowHandle).Forget("dialog accept failure");
            return;
        }

        _accepted = true;
        Close();
    }

    protected void Cancel()
    {
        _accepted = false;
        Close();
    }

    /// <summary>
    /// Sizes and places the window before it is activated. Runs while the owner is still enabled,
    /// so a throw here leaves nothing to restore.
    /// </summary>
    protected abstract void ApplySizeAndPosition(nint ownerHwnd);

    /// <summary>
    /// Runs before the dialog is hidden when a close request comes from the caption or Alt+F4. A refused close
    /// keeps the owner disabled and the dialog open, so the owner is restored only when the close goes ahead.
    /// The owner is enabled and activated while the dialog still exists, so the system does not pick another
    /// window (such as the XAML input site) to activate.
    /// </summary>
    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!IsCloseAllowed())
        {
            args.Cancel = true;
            return;
        }

        Interlocked.Exchange(ref _closeStarted, 1);
        if (Volatile.Read(ref _ownerShuttingDown) == 0)
        {
            RestoreOwner();
        }
    }

    private void OnWindowActivated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated || _completion is null || _completion.Task.IsCompleted)
        {
            return;
        }

        OnDialogActivated();
    }

    private void OnClosed(object sender, WindowEventArgs args) => CompleteClose();

    private void CompleteClose()
    {
        if (Interlocked.Exchange(ref _closeCleanupStarted, 1) != 0)
        {
            return;
        }

        Interlocked.Exchange(ref _closeStarted, 1);
        Volatile.Write(ref _closed, 1);
        Closed -= OnClosed;
        Activated -= OnWindowActivated;
        if (_appWindow is not null)
        {
            _appWindow.Closing -= OnClosing;
            _appWindow = null;
        }

        if (Volatile.Read(ref _ownerShuttingDown) == 0)
        {
            RestoreOwner();
        }
        ReleaseMinimumSize();
        ReleaseCaption();
        OnDialogWindowClosed();
        _completion?.TrySetResult(_accepted);
    }

    /// <summary>Removes the minimum size subclass. Idempotent.</summary>
    private void ReleaseMinimumSize()
    {
        _minimumSize?.Dispose();
        _minimumSize = null;
    }

    /// <summary>Removes the palette subscription of the caption. Idempotent.</summary>
    private void ReleaseCaption()
    {
        _caption?.Dispose();
        _caption = null;
    }

    /// <summary>
    /// Re-enables the owner and makes it the active window. Idempotent: it does nothing once the owner
    /// is restored. A failed Win32 call leaves nothing else to undo, so it does not throw into the close path.
    /// </summary>
    private void RestoreOwner()
    {
        if (!_ownerDisabled)
        {
            return;
        }

        _ownerDisabled = false;
        try
        {
            _ = Win32Dialog.EnableWindow(_ownerHwnd, 1);
            _ = Win32Dialog.SetActiveWindow(_ownerHwnd);
        }
        catch (Exception)
        {
            // The owner handle may already be gone. The dialog is closing either way.
        }
    }
}

