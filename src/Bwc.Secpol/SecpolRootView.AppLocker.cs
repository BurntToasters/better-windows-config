using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.AppLocker;
using Bwc.UI.Console.Shell;
using Bwc.UI.Dialogs;
using Bwc.UI.Tree;
using Microsoft.UI.Xaml;

namespace Bwc.Secpol;

public sealed partial class SecpolRootView
{
    private const int AppLockerNewRuleCommandId = 150;
    private bool _appLockerCommandsRegistered;

    private void UpdateAppLockerCommandState()
    {
        if (!_appLockerCommandsRegistered && _currentSnapshot?.Family == SecurityPolicyFamily.AppLocker)
        {
            Shell.Toolbar.AddExtensionButton(
                AppLockerNewRuleCommandId,
                AppLockerStrings.Get("NewRule"),
                "",
                toolTip: AppLockerStrings.Get("NewRule"),
                idText: "SecpolAppLockerNewRule",
                toggle: false);
            Shell.Toolbar.SetButtonVisible(AppLockerNewRuleCommandId, false);
            Shell.ToolbarCommandInvoked += OnAppLockerToolbarCommand;
            _appLockerCommandsRegistered = true;
        }

        if (!_appLockerCommandsRegistered)
        {
            return;
        }

        bool collectionPage = _currentNode?.Tag is SecpolTreeNodeInfo nodeInfo &&
            TryGetAppLockerCollection(nodeInfo.PathLabel, out _);
        bool canWrite = _currentProvider is AppLockerPolicyProvider;
        Shell.Toolbar.SetButtonVisible(AppLockerNewRuleCommandId, collectionPage);
        Shell.Toolbar.SetButtonEnabled(AppLockerNewRuleCommandId, collectionPage && canWrite && !_modalSlot.IsReserved);
    }

    private void OnAppLockerToolbarCommand(object? sender, ConsoleToolbarEventArgs args)
    {
        if (args.Id == AppLockerNewRuleCommandId)
        {
            _ = OpenAppLockerNewRuleAsync();
        }
    }

    private async Task OpenAppLockerNewRuleAsync()
    {
        ISecurityPolicyProvider? provider = _currentProvider;
        SecurityPolicyFamilySnapshot? snapshot = _currentSnapshot;
        TreeNode? pageNode = _currentNode;
        if (_closed || provider is not AppLockerPolicyProvider || snapshot?.Family != SecurityPolicyFamily.AppLocker ||
            pageNode?.Tag is not SecpolTreeNodeInfo info ||
            !TryGetAppLockerCollection(info.PathLabel, out AppLockerCollectionKind collection) ||
            !TryGetOwnerHandle(this, out nint owner) ||
            !_modalSlot.TryReserve(() => !_closed && ReferenceEquals(_currentNode, pageNode) && ReferenceEquals(_currentProvider, provider)))
        {
            return;
        }

        UpdateAppLockerCommandState();
        try
        {
            var sheet = new AppLockerRulePropertiesSheet(
                provider,
                snapshot,
                collection,
                outcome: null,
                updated => ApplyAppLockerSnapshot(pageNode, provider, updated));
            _ = await sheet.ShowAsync(owner);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"AppLocker rule editor could not be opened ({error.GetType().Name}).");
            if (!_closed && ReferenceEquals(_currentNode, pageNode))
            {
                Shell.StatusText = SecpolStrings.Get("PropertiesOpenFailed");
            }
        }
        finally
        {
            _ = _modalSlot.Release();
            UpdateAppLockerCommandState();
        }
    }

    private async Task OpenAppLockerRulePropertiesAsync(string entryId)
    {
        ISecurityPolicyProvider? provider = _currentProvider;
        SecurityPolicyFamilySnapshot? snapshot = _currentSnapshot;
        TreeNode? pageNode = _currentNode;
        SecurityPolicyEntryReadOutcome? outcome = snapshot?.Entries.FirstOrDefault(item =>
            string.Equals(item.EntryId, entryId, StringComparison.Ordinal));
        if (_closed || provider is not AppLockerPolicyProvider || snapshot?.Family != SecurityPolicyFamily.AppLocker ||
            outcome?.Entry?.Configured.Value is not AppLockerRulePolicyValue ||
            !AppLockerPolicyProvider.TryGetCollection(entryId, out AppLockerCollectionKind collection) ||
            !TryGetOwnerHandle(this, out nint owner) ||
            !_modalSlot.TryReserve(() => !_closed && ReferenceEquals(_currentNode, pageNode) && ReferenceEquals(_currentProvider, provider)))
        {
            return;
        }

        UpdateAppLockerCommandState();
        try
        {
            var sheet = new AppLockerRulePropertiesSheet(
                provider,
                snapshot,
                collection,
                outcome,
                updated => ApplyAppLockerSnapshot(pageNode!, provider, updated));
            _ = await sheet.ShowAsync(owner);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"AppLocker rule properties could not be opened ({error.GetType().Name}).");
            Shell.StatusText = SecpolStrings.Get("PropertiesOpenFailed");
        }
        finally
        {
            _ = _modalSlot.Release();
            UpdateAppLockerCommandState();
        }
    }

    private void ApplyAppLockerSnapshot(
        TreeNode pageNode,
        ISecurityPolicyProvider provider,
        SecurityPolicyFamilySnapshot updated)
    {
        if (_closed || !ReferenceEquals(_currentNode, pageNode) || !ReferenceEquals(_currentProvider, provider))
        {
            return;
        }

        _currentSnapshot = updated;
        RenderSnapshotForNode(pageNode, updated);
    }

    private static bool TryGetAppLockerCollection(string pathLabel, out AppLockerCollectionKind collection)
    {
        collection = pathLabel switch
        {
            "Security Settings > Application Control Policies > AppLocker > Executable Rules" => AppLockerCollectionKind.Executable,
            "Security Settings > Application Control Policies > AppLocker > Windows Installer Rules" => AppLockerCollectionKind.WindowsInstaller,
            "Security Settings > Application Control Policies > AppLocker > Script Rules" => AppLockerCollectionKind.Script,
            "Security Settings > Application Control Policies > AppLocker > Packaged app Rules" => AppLockerCollectionKind.PackagedApp,
            _ => default,
        };
        return pathLabel is
            "Security Settings > Application Control Policies > AppLocker > Executable Rules" or
            "Security Settings > Application Control Policies > AppLocker > Windows Installer Rules" or
            "Security Settings > Application Control Policies > AppLocker > Script Rules" or
            "Security Settings > Application Control Policies > AppLocker > Packaged app Rules";
    }
}
