using Bwc.UI.Console.Extended;
using Bwc.UI.Console.Frame;
using Bwc.UI.Console.List;
using Bwc.UI.Console.Options;
using Bwc.UI.Console.Shell;
using Bwc.UI.Dialogs;
using Bwc.UI.Menu;
using Microsoft.UI.Dispatching;

namespace Bwc.UI.Console.Host;

/// <summary>Services supplied by a console host to the shared frame commands.</summary>
public interface IConsoleFrameHost
{
    ConsoleShell Shell { get; }

    ConsoleList List { get; }

    ConsoleExtendedView ExtendedView { get; }

    bool IsClosed { get; }

    bool IsEditorHost { get; }

    bool CanOpenFrameDialog { get; }

    DispatcherQueue DispatcherQueue { get; }

    bool TryGetOwnerHandle(out nint owner);

    bool TryReserveModal();

    void ReleaseModal();

    void ScheduleViewSettingsSave();

    void Warn(string message);

    void ShowAbout(nint owner, string applicationName);

    string ApplicationTitle { get; }
}

/// <summary>Runs the shared console frame's columns, view, export, options, and About commands.</summary>
public sealed class ConsoleFrameCommands
{
    private readonly IConsoleFrameHost _host;
    private bool _frameDialogOpen;

    public ConsoleFrameCommands(IConsoleFrameHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
    }

    /// <summary>The saved column ordering and visibility choice for the host's list.</summary>
    public ConsoleColumnChoice ColumnChoice { get; set; } = ConsoleColumnChoice.Default;

    /// <summary>The current Options dialog choice.</summary>
    public ConsoleOptions Options { get; set; } = ConsoleOptions.Default;

    private bool FrameDialogAllowed => _host.CanOpenFrameDialog && !_frameDialogOpen;

    /// <summary>Applies the column choice to the shown list: the first column stays, the others follow the choice.</summary>
    public void ApplyColumnChoice() => ColumnChoice.ApplyTo(_host.List);

    /// <summary>Updates the view switches while Customize View is open.</summary>
    public void ApplySwitches(ConsoleViewSwitches switches)
    {
        _host.Shell.IsTreeVisible = switches.ConsoleTree;
        _host.Shell.IsToolbarVisible = switches.StandardToolbar;
        _host.Shell.IsStatusBarVisible = switches.StatusBar;
        _host.ExtendedView.IsDescriptionBarShown = switches.DescriptionBar;
        _host.Shell.AreSnapInToolbarsVisible = switches.SnapInToolbars;
        if (_host.IsEditorHost)
        {
            _host.ScheduleViewSettingsSave();
        }
    }

    /// <summary>Sets the saved Options choice and its View menu effect.</summary>
    public void ApplySavedOptions(bool allowCustomizeViews)
    {
        Options = new ConsoleOptions(allowCustomizeViews);
        ApplyOptionEffects();
    }

    /// <summary>View > Customize View is enabled exactly when the options allow it.</summary>
    public void ApplyOptionEffects() =>
        ClassicMenuBuilder.SetCommandEnabled(_host.Shell.MenuBar, ConsoleCommandIds.CustomizeView, Options.AllowCustomizeViews);

    public void RunColumns()
    {
        if (!FrameDialogAllowed || _host.List.Columns.Count == 0 || !_host.TryGetOwnerHandle(out nint owner) || !_host.TryReserveModal())
        {
            return;
        }

        _frameDialogOpen = true;
        _ = RunColumnsAsync(owner);
    }

    private async Task RunColumnsAsync(nint owner)
    {
        try
        {
            if (_host.IsClosed)
            {
                return;
            }

            var dialog = new ConsoleColumnsDialog(_host.List.Columns);
            if (await dialog.ShowAsync(owner) && dialog.Result is { } result && !_host.IsClosed)
            {
                ColumnChoice = ColumnChoice.Replace(result, [.. _host.List.Columns.Select(column => column.Id)]);
                ApplyColumnChoice();
                if (_host.IsEditorHost)
                {
                    _host.ScheduleViewSettingsSave();
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _host.Warn("The Add/Remove Columns dialog failed: " + ex.Message);
        }
        finally
        {
            _frameDialogOpen = false;
            _host.ReleaseModal();
        }
    }

    public void RunCustomize()
    {
        // The menu entry is disabled while the options forbid customizing; the guard keeps any other way in out as well.
        if (!Options.AllowCustomizeViews || !FrameDialogAllowed || !_host.TryGetOwnerHandle(out nint owner) || !_host.TryReserveModal())
        {
            return;
        }

        _frameDialogOpen = true;
        _ = RunCustomizeAsync(owner);
    }

    private async Task RunCustomizeAsync(nint owner)
    {
        try
        {
            if (_host.IsClosed)
            {
                return;
            }

            var now = new ConsoleViewSwitches(
                _host.Shell.IsTreeVisible,
                _host.Shell.IsToolbarVisible,
                _host.Shell.IsStatusBarVisible,
                _host.ExtendedView.IsDescriptionBarShown,
                _host.Shell.AreSnapInToolbarsVisible);

            // Each box acts when it changes, with the dialog still open; the dialog has no Cancel, so OK only closes it.
            var dialog = new ConsoleCustomizeDialog(now, ApplySwitches);
            _ = await dialog.ShowAsync(owner);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _host.Warn("The Customize View dialog failed: " + ex.Message);
        }
        finally
        {
            _frameDialogOpen = false;
            _host.ReleaseModal();
        }
    }

    public void RunExport()
    {
        if (!FrameDialogAllowed || !_host.TryGetOwnerHandle(out nint owner) || !_host.TryReserveModal())
        {
            return;
        }

        // The command returns first; the modal save dialog opens from the dispatcher, so a UI Automation Invoke of the menu
        // entry or the toolbar button is not held until the dialog closes.
        _frameDialogOpen = true;
        if (!_host.DispatcherQueue.TryEnqueue(() => _ = ExportAsync(owner)))
        {
            _frameDialogOpen = false;
            _host.ReleaseModal();
        }
    }

    private async Task ExportAsync(nint owner)
    {
        try
        {
            if (_host.IsClosed)
            {
                return;
            }

            ExportListDialogResult? choice = CommonFileDialogs.ShowExportListSave(owner);
            if (choice is null || _host.IsClosed)
            {
                return;
            }

            ConsoleListExportFailure failure = ConsoleListExport.Write(choice.FilePath, _host.List, choice.Format);
            if (failure != ConsoleListExportFailure.None)
            {
                ErrorDialog message = ErrorDialog.ForMessage(ConsoleStrings.Get("ConsoleExportCaption"), ConsoleListExport.MessageFor(failure));
                _ = await message.ShowAsync(owner);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _host.Warn("Export List failed: " + ex.Message);
        }
        finally
        {
            _frameDialogOpen = false;
            _host.ReleaseModal();
        }
    }

    public void RunOptions()
    {
        if (!FrameDialogAllowed || !_host.TryGetOwnerHandle(out nint owner) || !_host.TryReserveModal())
        {
            return;
        }

        _frameDialogOpen = true;
        _ = RunOptionsAsync(owner);
    }

    private async Task RunOptionsAsync(nint owner)
    {
        try
        {
            if (_host.IsClosed)
            {
                return;
            }

            var dialog = new ConsoleOptionsDialog(Options, _host.ApplicationTitle);
            if (await dialog.ShowAsync(owner) && dialog.Result is { } result && !_host.IsClosed)
            {
                Options = result;
                ApplyOptionEffects();
                if (_host.IsEditorHost)
                {
                    _host.ScheduleViewSettingsSave();
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _host.Warn("The Options dialog failed: " + ex.Message);
        }
        finally
        {
            _frameDialogOpen = false;
            _host.ReleaseModal();
        }
    }

    /// <summary>Opens the host's About box from the dispatcher after the menu Invoke has returned.</summary>
    public void ShowAboutBox(string applicationName)
    {
        if (!FrameDialogAllowed || !_host.TryGetOwnerHandle(out nint owner) || !_host.TryReserveModal())
        {
            return;
        }

        _frameDialogOpen = true;
        if (!_host.DispatcherQueue.TryEnqueue(() => RunAboutBox(owner, applicationName)))
        {
            _frameDialogOpen = false;
            _host.ReleaseModal();
        }
    }

    private void RunAboutBox(nint owner, string applicationName)
    {
        try
        {
            if (!_host.IsClosed)
            {
                _host.ShowAbout(owner, applicationName);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _host.Warn("The About box failed: " + ex.Message);
        }
        finally
        {
            _frameDialogOpen = false;
            _host.ReleaseModal();
        }
    }
}
