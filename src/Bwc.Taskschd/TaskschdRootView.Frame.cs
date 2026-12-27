using System.ComponentModel;
using System.Reflection;
using Bwc.Core;
using Bwc.Update;
using Bwc.UI.Console.Extended;
using Bwc.UI.Console.Host;
using Bwc.UI.Console.List;
using Bwc.UI.Console.Shell;
using Bwc.UI.Dialogs;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Bwc.Taskschd;

/// <summary>What the shared console frame asks of its host: owner window, modal slot, About, links and messages.</summary>
public sealed partial class TaskschdRootView : IConsoleFrameHost
{
    ConsoleShell IConsoleFrameHost.Shell => Shell;

    ConsoleList IConsoleFrameHost.List => _list;

    ConsoleExtendedView IConsoleFrameHost.ExtendedView => _extended;

    bool IConsoleFrameHost.IsClosed => _closed;

    bool IConsoleFrameHost.IsEditorHost => true;

    bool IConsoleFrameHost.CanOpenFrameDialog => !_closed && !_modalSlot.IsReserved;

    DispatcherQueue IConsoleFrameHost.DispatcherQueue => DispatcherQueue;

    string IConsoleFrameHost.ApplicationTitle => WindowTitle;

    bool IConsoleFrameHost.TryGetOwnerHandle(out nint owner) => TryGetOwnerHandle(this, out owner);

    bool IConsoleFrameHost.TryReserveModal() => _modalSlot.TryReserve(() => !_closed);

    void IConsoleFrameHost.ReleaseModal() => _ = _modalSlot.Release();

    void IConsoleFrameHost.ScheduleViewSettingsSave() => ScheduleSettingsSave();

    void IConsoleFrameHost.Warn(string message) => Log.Warn(message);

    void IConsoleFrameHost.ShowAbout(nint owner, string applicationName)
    {
        Assembly assembly = Assembly.GetEntryAssembly() ?? typeof(TaskschdRootView).Assembly;
        string text = ShellAboutBox.BuildText(
            assembly,
            () => TaskschdStrings.Get("AboutVersion"),
            () => TaskschdStrings.Get("UnknownVersion"));
        _ = ShellAboutBox.Show(owner, applicationName, text, Environment.ProcessPath ?? string.Empty, "Task Scheduler");
    }

    private static bool TryGetOwnerHandle(FrameworkElement element, out nint owner)
    {
        owner = 0;
        if (element.XamlRoot?.ContentIslandEnvironment is not { } environment)
        {
            return false;
        }

        owner = Win32Interop.GetWindowFromWindowId(environment.AppWindowId);
        return owner != 0;
    }

#if BWC_E2E
    private void RunHelpTopics() => Shell.StatusText = "Help Topics requested";

    private void RunWebSite() => Shell.StatusText = "Project site requested";
#else
    private void RunHelpTopics() => OpenLinkAsync("HelpUri").Forget("Task Scheduler Help Topics");

    private void RunWebSite() => OpenLinkAsync("ProjectUri").Forget("Task Scheduler project site");

    private async Task OpenLinkAsync(string uriKey)
    {
        string text = TaskschdStrings.Get(uriKey);
        if (!await Task.Run(() => TryStartUri(text)))
        {
            ShowOperationError(TaskschdStrings.Get("HelpOpenFailed"));
        }
    }

    /// <summary>
    /// Opens a link in the browser of the user. This app runs as administrator for most users, and a browser that it
    /// starts itself would too, so the desktop shell starts it then. Without the shell nothing is opened.
    /// </summary>
    private static bool TryStartUri(string text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        if (Environment.IsPrivilegedProcess)
        {
            return ShellLaunch.TryStartUnelevated(uri.AbsoluteUri, [], string.Empty);
        }

        try
        {
            // No process comes back when a browser that runs already takes the link. That is no failure.
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or IOException)
        {
            Log.Warn("Task Scheduler Help could not open its link: " + exception.Message);
            return false;
        }
    }
#endif

    private void ShowOperationError(string text)
    {
        if (!TryGetOwnerHandle(this, out nint owner) || !_modalSlot.TryReserve(() => !_closed))
        {
            Log.Warn("A Task Scheduler message could not be shown because another dialog is open.");
            return;
        }

        ShowOperationErrorAsync(owner, text).Forget("Task Scheduler error message");
    }

    private async Task ShowOperationErrorAsync(nint owner, string text)
    {
        try
        {
            var dialog = new ClassicMessageBox(
                WindowTitle,
                text,
                ClassicMessageIcon.Error,
                ClassicMessageButtons.Ok,
                textAutomationId: "TaskschdOperationErrorText",
                selectableText: true);
            _ = await dialog.ShowAsync(owner);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warn($"The Task Scheduler message box failed ({exception.GetType().Name}).");
        }
        finally
        {
            _ = _modalSlot.Release();
        }
    }
}
