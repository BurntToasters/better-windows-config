using Bwc.Core;
using Bwc.UI.Console.Frame;
using Bwc.UI.Console.List;
using Bwc.UI.Dialogs;

namespace Bwc.Secpol;

/// <summary>Secpol's Export List routes use the shared common dialog and current visible list writer.</summary>
public sealed partial class SecpolRootView
{
    private ConsoleList? _lastFocusedExportList;

    private void RunSecpolExportList()
    {
        if (_closed || !TryGetOwnerHandle(this, out nint owner) ||
            !_modalSlot.TryReserve(() => !_closed))
        {
            return;
        }

        ConsoleList list = ActiveList();
        if (!DispatcherQueue.TryEnqueue(() => ExportSecpolListAsync(owner, list).Forget("Security Policy Export List")))
        {
            _ = _modalSlot.Release();
            UpdateFrameDialogCommands();
        }
    }

    private async Task ExportSecpolListAsync(nint owner, ConsoleList list)
    {
        try
        {
            if (_closed)
            {
                return;
            }

            ExportListDialogResult? choice = CommonFileDialogs.ShowExportListSave(owner);
            if (choice is null || _closed)
            {
                return;
            }

            ConsoleListExportFailure failure = ConsoleListExport.Write(choice.FilePath, list, choice.Format);
            if (failure != ConsoleListExportFailure.None && !_closed)
            {
                ErrorDialog dialog = ErrorDialog.ForMessage(
                    SecpolStrings.Get("ExportListErrorCaption"),
                    ConsoleListExport.MessageFor(failure));
                _ = await dialog.ShowAsync(owner);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"Security Policy Export List failed ({error.GetType().Name}).");
            await ShowErrorAsync(owner, SecpolStrings.Get("ExportListErrorCaption"), SecpolStrings.Get("ExportListUnexpectedError"));
        }
        finally
        {
            _ = _modalSlot.Release();
            UpdateFrameDialogCommands();
        }
    }

    /// <summary>The visible list that had the focus last. Export List and Add/Remove Columns work on it.</summary>
    private ConsoleList ActiveList() =>
        _profileOverview.Visibility == Microsoft.UI.Xaml.Visibility.Visible &&
        ReferenceEquals(_lastFocusedExportList, _profileOverview)
            ? _profileOverview
            : _networkListPolicyPanel.Visibility == Microsoft.UI.Xaml.Visibility.Visible &&
                ReferenceEquals(_lastFocusedExportList, _networkListPolicyList)
                ? _networkListPolicyList
                : _list;

    /// <summary>Shows an error box. It has its own guard, because it is also called from a catch block.</summary>
    private async Task ShowErrorAsync(nint owner, string caption, string text)
    {
        if (_closed)
        {
            return;
        }

        try
        {
            _ = await ErrorDialog.ForMessage(caption, text).ShowAsync(owner);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"A Security Policy error box could not be shown ({error.GetType().Name}).");
        }
    }

    private void UpdateFrameDialogCommands()
    {
        UpdatePropertiesCommandState();
        UpdateFirewallCommandState();
        UpdateAppLockerCommandState();
        UpdateSoftwareRestrictionCommandState();
    }
}
