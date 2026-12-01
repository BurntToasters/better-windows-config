using Bwc.Core;
using Bwc.UI.Console.Extended;
using Bwc.UI.Console.Frame;
using Bwc.UI.Console.Host;
using Bwc.UI.Console.List;
using Bwc.UI.Console.Shell;
using Microsoft.UI;
using Microsoft.UI.Dispatching;

namespace Bwc.Gpedit;

/// <summary>The Local Group Policy Editor services the shared console frame commands.</summary>
public sealed partial class GpeditRootView : IConsoleFrameHost
{
    private readonly ConsoleFrameCommands _frameCommands;

    /// <summary>The window that owns the frame dialogs, or false while the view is not in a window.</summary>
    private bool TryGetOwnerHandle(out nint owner)
    {
        owner = 0;
        if (XamlRoot?.ContentIslandEnvironment is not { } environment)
        {
            return false;
        }

        owner = Win32Interop.GetWindowFromWindowId(environment.AppWindowId);
        return owner != 0;
    }

    private void ApplyColumnChoice() => _frameCommands.ApplyColumnChoice();

    private void ApplySavedSwitches() => ViewStateBinder.ApplySavedSwitches(_settings);

    private void RunColumns() => _frameCommands.RunColumns();

    private void RunCustomize() => _frameCommands.RunCustomize();

    private void ApplySwitches(ConsoleViewSwitches switches) => _frameCommands.ApplySwitches(switches);

    private void RunExport() => _frameCommands.RunExport();

    ConsoleShell IConsoleFrameHost.Shell => Shell;

    ConsoleList IConsoleFrameHost.List => _list;

    ConsoleExtendedView IConsoleFrameHost.ExtendedView => _extended;

    bool IConsoleFrameHost.IsClosed => _closed;

    bool IConsoleFrameHost.IsEditorHost => IsEditorHost;

    bool IConsoleFrameHost.CanOpenFrameDialog =>
        ModalCommandsAllowed && _policyDialog is null && _filterDialog is null && _templatesDialog is null;

    DispatcherQueue IConsoleFrameHost.DispatcherQueue => DispatcherQueue;

    bool IConsoleFrameHost.TryGetOwnerHandle(out nint owner) => TryGetOwnerHandle(out owner);

    bool IConsoleFrameHost.TryReserveModal() => TryReserveModal();

    void IConsoleFrameHost.ReleaseModal() => ReleaseModal();

    void IConsoleFrameHost.ScheduleViewSettingsSave() => ScheduleSettingsSave();

    void IConsoleFrameHost.Warn(string message) => Log.Warn(message);

    void IConsoleFrameHost.ShowAbout(nint owner, string applicationName) =>
        _ = GpeditAbout.Show(owner, applicationName, Environment.ProcessPath ?? string.Empty);

    string IConsoleFrameHost.ApplicationTitle => GpeditStrings.Get("GpeditTitle");
}
