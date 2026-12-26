using System.Runtime.CompilerServices;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Bwc.E2E.List;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;

namespace Bwc.E2E.Editing;

/// <summary>
/// Finds modal dialog windows and menu flyouts. A dialog is a separate top level HWND, so the
/// main window automation root used by <see cref="AppSession"/> cannot see its controls.
/// </summary>
internal sealed class EditingDriver : IDisposable
{
    private static readonly TimeSpan UiTimeout = TimeSpan.FromSeconds(15);

    // How long an Invoke call may run before the command counts as started and still running.
    private static readonly TimeSpan InvokeGrace = TimeSpan.FromSeconds(5);

    private readonly AppSession _session;
    private readonly UIA3Automation _automation;

    private const int EscapeKey = 0x1B;

    internal EditingDriver(AppSession session)
    {
        _session = session;
        _automation = new UIA3Automation();
    }

    internal void OpenMenu(params int[] commandIds)
    {
        _ = ControlTestSupport.EnsureForeground(_session);

        foreach (int commandId in commandIds)
        {
            AutomationElement? element = WaitForElement("MenuCommand_" + commandId, UiTimeout);
            if (element is null)
            {
                throw new InvalidOperationException(
                    $"Menu command {commandId} did not appear. Visible menu commands: {DescribeMenuCommands()}. " +
                    $"Foreground: {DescribeForeground()}.");
            }

            // A submenu opens through ExpandCollapse. Invoke on a MenuFlyoutSubItem does not expand it, so the
            // command below it never appears (docs/failure-modes/menus.md, Invoke through automation).
            if (IsSubmenu(element) && element.Patterns.ExpandCollapse.IsSupported)
            {
                element.Patterns.ExpandCollapse.Pattern.Expand();
                continue;
            }

            try
            {
                if (element.Patterns.Invoke.IsSupported)
                {
                    InvokePattern(element);
                }
                else
                {
                    element.Click();
                }
            }
            catch (Exception)
            {
                element.Click();
            }
        }
    }

    /// <summary>
    /// Calls the Invoke pattern on a background task. A command that shows a native modal window does not return from
    /// the call until the window closes, so the call is given a grace period and then counts as started. A call that
    /// returns or throws inside the grace period behaves as a direct call, so the callers keep their click fallback.
    /// </summary>
    private static void InvokePattern(AutomationElement element)
    {
        Task call = Task.Run(() => element.Patterns.Invoke.Pattern.Invoke());
        if (!call.Wait(InvokeGrace))
        {
            // The call is still inside the command. Its end, or its failure, is observed here and ignored.
            _ = call.ContinueWith(static finished => _ = finished.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }
    }

    private static bool IsSubmenu(AutomationElement element)
    {
        try
        {
            return string.Equals(element.ClassName, "MenuFlyoutSubItem", StringComparison.Ordinal);
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal bool WaitForDialog(
        TimeSpan? timeout = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0) =>
        WaitForElement("DialogRoot", timeout ?? UiTimeout, callerFile, callerLine) is not null;

    /// <summary>
    /// Dismisses a message box whose OK button has the focus. Enter is sent once, and the message text must
    /// clear. A prompt underneath is left open.
    /// </summary>
    internal bool DismissErrorBox(
        TimeSpan? timeout = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0)
    {
        Keyboard.Type(VirtualKeyShort.RETURN);
        return ControlTestSupport.WaitUntil(
            () => TextOf("DialogErrorText").Length == 0,
            timeout ?? TimeSpan.FromSeconds(10),
            callerFile: callerFile,
            callerLine: callerLine);
    }

    internal bool WaitForNoDialog(
        TimeSpan? timeout = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0) =>
        ControlTestSupport.WaitUntil(
            () => FindElement("DialogRoot") is null,
            timeout ?? TimeSpan.FromSeconds(10),
            callerFile: callerFile,
            callerLine: callerLine);

    /// <summary>
    /// Closes the dialogs a test has left open with Escape, the top one first. An app that a dialog keeps open does not
    /// take the close message, and the harness counts that as a failed close.
    /// </summary>
    internal void CloseDialogs()
    {
        for (int attempt = 0; attempt < 4 && !WaitForNoDialog(TimeSpan.FromMilliseconds(500)); attempt++)
        {
            // A dialog can be owned by another one, so the main window is the only window that must not get the key.
            IntPtr window = Win32.RootWindowOf(Win32.GetForegroundWindow());
            if (window != _session.MainHwnd && Win32.ProcessIdOf(window) == unchecked((uint)_session.ProcessId))
            {
                RawKeyboard.Tap(EscapeKey);
            }
        }
    }

    internal string FocusedAutomationId()
    {
        try
        {
            return _automation.FocusedElement()?.AutomationId ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    internal bool HasKeyboardFocus(string automationId)
    {
        try
        {
            return WaitForElement(automationId, TimeSpan.FromMilliseconds(100))?
                .Properties.HasKeyboardFocus.ValueOrDefault == true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal bool IsForegroundOwnedDialog()
    {
        IntPtr foreground = Win32.GetForegroundWindow();
        IntPtr dialogWindow = Win32.RootWindowOf(foreground);
        return dialogWindow != IntPtr.Zero
            && dialogWindow != _session.MainHwnd
            && Win32.ProcessIdOf(dialogWindow) == unchecked((uint)_session.ProcessId)
            && Win32.HasOwner(dialogWindow, _session.MainHwnd)
            && FindElementInWindow(dialogWindow, "DialogRoot") is not null;
    }

    internal bool IsForegroundDialogOwnedByElement(string ownerAutomationId)
    {
        ArgumentException.ThrowIfNullOrEmpty(ownerAutomationId);
        IntPtr foreground = Win32.GetForegroundWindow();
        IntPtr dialogWindow = Win32.RootWindowOf(foreground);
        IntPtr owner = Win32.GetWindow(dialogWindow, Win32.GvOwner);
        return dialogWindow != IntPtr.Zero
            && owner != IntPtr.Zero
            && dialogWindow != _session.MainHwnd
            && owner != _session.MainHwnd
            && Win32.ProcessIdOf(dialogWindow) == unchecked((uint)_session.ProcessId)
            && Win32.ProcessIdOf(owner) == unchecked((uint)_session.ProcessId)
            && FindElementInWindow(dialogWindow, "DialogRoot") is not null
            && FindElementInWindow(owner, ownerAutomationId) is not null;
    }

    internal string DescribeWindow(IntPtr hwnd, params string[] automationIds)
    {
        IntPtr dialogWindow = Win32.RootWindowOf(hwnd);
        uint processId = Win32.ProcessIdOf(dialogWindow);
        IntPtr owner = Win32.GetWindow(dialogWindow, Win32.GvOwner);
        string ids = string.Join(",", automationIds.Select(id => $"{id}={FindElementInWindow(dialogWindow, id) is not null}"));
        return $"foreground=0x{hwnd.ToInt64():X} '{Win32.TitleOf(hwnd)}' class='{Win32.ClassNameOf(hwnd)}', "
            + $"root=0x{dialogWindow.ToInt64():X} visible={Win32.IsVisible(dialogWindow)}, enabled={Win32.IsWindowEnabled(dialogWindow)}, "
            + $"title='{Win32.TitleOf(dialogWindow)}', class='{Win32.ClassNameOf(dialogWindow)}', pid={processId}, "
            + $"owner=0x{owner.ToInt64():X} '{Win32.TitleOf(owner)}', ids=[{ids}]";
    }

    internal string DescribeProcessWindows(params string[] automationIds)
    {
        AutomationElement[] windows = ProcessWindows.Of(_automation, _session.ProcessId);
        return string.Join("; ", windows.Select(window =>
        {
            IntPtr hwnd = (IntPtr)window.Properties.NativeWindowHandle.ValueOrDefault;
            string ids = string.Join(",", automationIds.Select(id => $"{id}={FindElementInWindow(hwnd, id) is not null}"));
            return $"0x{hwnd.ToInt64():X} '{Win32.TitleOf(hwnd)}' class='{Win32.ClassNameOf(hwnd)}' owner=0x{Win32.GetWindow(hwnd, Win32.GvOwner).ToInt64():X} [{ids}]";
        }));
    }

    internal AutomationElement? FindElementInWindow(IntPtr hwnd, string automationId)
    {
        ArgumentException.ThrowIfNullOrEmpty(automationId);
        IntPtr dialogWindow = Win32.RootWindowOf(hwnd);
        if (!Win32.IsWindow(dialogWindow) || Win32.ProcessIdOf(dialogWindow) != unchecked((uint)_session.ProcessId))
        {
            return null;
        }

        try
        {
            return _automation.FromHandle(dialogWindow).FindFirstDescendant(cf => cf.ByAutomationId(automationId));
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal bool InvokeInWindow(IntPtr hwnd, string automationId)
    {
        AutomationElement? element = FindElementInWindow(hwnd, automationId);
        if (element is null)
        {
            return false;
        }

        try
        {
            if (element.Patterns.Invoke.IsSupported)
            {
                InvokePattern(element);
                return true;
            }
        }
        catch (Exception)
        {
            // Click this window's button below; never search another app window for the same id.
        }

        try
        {
            element.Click();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal AutomationElement? WaitForElement(
        string automationId,
        TimeSpan? timeout = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0)
    {
        AutomationElement? result = null;
        _ = ControlTestSupport.WaitUntil(
            () => (result = FindElement(automationId)) is not null,
            timeout ?? UiTimeout,
            callerFile: callerFile,
            callerLine: callerLine);
        return result;
    }

    internal bool SetText(string automationId, string text)
    {
        AutomationElement? element = WaitForElement(automationId);
        if (element is null)
        {
            return false;
        }

        try
        {
            element.AsTextBox().Text = text;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal bool Invoke(string automationId)
    {
        AutomationElement? element = WaitForElement(automationId);
        if (element is null)
        {
            return false;
        }

        try
        {
            if (element.Patterns.Invoke.IsSupported)
            {
                InvokePattern(element);
                return true;
            }
        }
        catch (Exception)
        {
            // Fall back to a click below.
        }

        try
        {
            element.Click();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal string TextOf(string automationId)
    {
        AutomationElement? element = FindElement(automationId);
        if (element is null)
        {
            return string.Empty;
        }

        try
        {
            if (element.Patterns.Value.IsSupported)
            {
                return element.Patterns.Value.Pattern.Value.Value ?? string.Empty;
            }
        }
        catch (Exception)
        {
            // TextBlock and other read-only elements expose their text as Name.
        }

        try
        {
            return element.Name ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    internal bool TypeKeys(params string[] keys)
    {
        try
        {
            ControlTestSupport.SendKeys(_session, keys);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _automation.Dispose();
    }

    /// <summary>The MenuCommand_ automation ids on screen in the app's windows. Diagnostic only.</summary>
    private string DescribeMenuCommands()
    {
        var ids = new List<string>();
        try
        {
            AutomationElement desktop = _automation.GetDesktop();
            foreach (AutomationElement window in desktop.FindAllChildren())
            {
                int processId;
                try
                {
                    processId = window.Properties.ProcessId.Value;
                }
                catch (Exception)
                {
                    continue;
                }

                if (processId != _session.ProcessId)
                {
                    continue;
                }

                foreach (AutomationElement item in window.FindAllDescendants())
                {
                    try
                    {
                        string id = item.AutomationId ?? string.Empty;
                        if (id.StartsWith("MenuCommand_", StringComparison.Ordinal))
                        {
                            string offscreen = item.IsOffscreen ? "offscreen" : "onscreen";
                            ids.Add($"{id}({offscreen})");
                        }
                    }
                    catch (Exception)
                    {
                        // An element that closed during the walk is skipped.
                    }
                }
            }
        }
        catch (Exception)
        {
            return "unavailable";
        }

        return ids.Count == 0 ? "none" : string.Join(",", ids);
    }

    private string DescribeForeground()
    {
        IntPtr foreground = Win32.GetForegroundWindow();
        return $"0x{foreground.ToInt64():X} class='{Win32.ClassNameOf(foreground)}' main={foreground == _session.MainHwnd}";
    }

    // Counted for the timing record. The windows come from the app process. The desktop tree is asked only when
    // no window of the process was listed or one of them could not be read.
    private AutomationElement? FindElement(string automationId)
    {
        long started = E2ETimings.Now();
        try
        {
            return FindElementUncounted(automationId);
        }
        finally
        {
            E2ETimings.Current.RecordLookup("EditingDriver.FindElement", started);
        }
    }

    private AutomationElement? FindElementUncounted(string automationId)
    {
        try
        {
            AutomationElement[] windows = ProcessWindows.Of(_automation, _session.ProcessId, out int skipped);
            foreach (AutomationElement window in windows)
            {
                try
                {
                    AutomationElement? found = window.FindFirstDescendant(cf => cf.ByAutomationId(automationId));
                    if (found is not null)
                    {
                        return found;
                    }
                }
                catch (Exception)
                {
                    // A window that disappeared during enumeration is skipped.
                }
            }

            if (windows.Length == 0 || skipped > 0)
            {
                AutomationElement desktop = _automation.GetDesktop();
                AutomationElement? global = desktop.FindFirstDescendant(cf => cf.ByAutomationId(automationId));
                if (global is not null && global.Properties.ProcessId.Value == _session.ProcessId)
                {
                    return global;
                }
            }
        }
        catch (Exception)
        {
            // UIA can throw while a window is being created or destroyed.
        }

        return null;
    }
}
