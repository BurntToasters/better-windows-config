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

        ConsoleList list = ActiveExportList();
        if (!DispatcherQueue.TryEnqueue(() => _ = ExportSecpolListAsync(owner, list)))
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
            if (!_closed)
            {
                ErrorDialog dialog = ErrorDialog.ForMessage(
                    SecpolStrings.Get("ExportListErrorCaption"),
                    SecpolStrings.Get("ExportListUnexpectedError"));
                _ = await dialog.ShowAsync(owner);
            }
        }
        finally
        {
            _ = _modalSlot.Release();
            UpdateFrameDialogCommands();
        }
    }

    private ConsoleList ActiveExportList() =>
        _profileOverview.Visibility == Microsoft.UI.Xaml.Visibility.Visible &&
        ReferenceEquals(_lastFocusedExportList, _profileOverview)
            ? _profileOverview
            : _networkListPolicyPanel.Visibility == Microsoft.UI.Xaml.Visibility.Visible &&
                ReferenceEquals(_lastFocusedExportList, _networkListPolicyList)
                ? _networkListPolicyList
                : _list;

    private void UpdateFrameDialogCommands()
    {
        UpdatePropertiesCommandState();
        UpdateFirewallCommandState();
        UpdateAppLockerCommandState();
        UpdateSoftwareRestrictionCommandState();
    }
}
