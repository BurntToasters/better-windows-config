using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.AppLocker;
using Bwc.UI.Tree;

namespace Bwc.Secpol;

public sealed partial class SecpolRootView
{
    private const int AppLockerNewRuleCommandId = 150;

    private void UpdateAppLockerCommandState() => SetPageCommand(
        AppLockerNewRuleCommandId,
        visible: _currentNode?.Tag is SecpolTreeNodeInfo { AppLockerCollection: not null },
        enabled: _currentProvider is AppLockerPolicyProvider && !_modalSlot.IsReserved);

    private async Task OpenAppLockerNewRuleAsync()
    {
        ISecurityPolicyProvider? provider = _currentProvider;
        SecurityPolicyFamilySnapshot? snapshot = _currentSnapshot;
        TreeNode? pageNode = _currentNode;
        if (_closed || provider is not AppLockerPolicyProvider || snapshot?.Family != SecurityPolicyFamily.AppLocker ||
            pageNode?.Tag is not SecpolTreeNodeInfo { AppLockerCollection: { } collection } ||
            !TryGetOwnerHandle(this, out nint owner) ||
            !_modalSlot.TryReserve(() => IsPageOpen(pageNode, provider)))
        {
            return;
        }

        UpdateFrameDialogCommands();
        try
        {
            var sheet = new AppLockerRulePropertiesSheet(
                provider,
                snapshot,
                collection,
                outcome: null,
                updated => ShowUpdatedSnapshot(pageNode, provider, updated));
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
            UpdateFrameDialogCommands();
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
            pageNode is null || outcome?.Entry?.Configured.Value is not AppLockerRulePolicyValue ||
            !AppLockerPolicyProvider.TryGetCollection(entryId, out AppLockerCollectionKind collection) ||
            !TryGetOwnerHandle(this, out nint owner) ||
            !_modalSlot.TryReserve(() => IsPageOpen(pageNode, provider)))
        {
            return;
        }

        UpdateFrameDialogCommands();
        try
        {
            var sheet = new AppLockerRulePropertiesSheet(
                provider,
                snapshot,
                collection,
                outcome,
                updated => ShowUpdatedSnapshot(pageNode, provider, updated));
            _ = await sheet.ShowAsync(owner);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"AppLocker rule properties could not be opened ({error.GetType().Name}).");
            if (!_closed && ReferenceEquals(_currentNode, pageNode))
            {
                Shell.StatusText = SecpolStrings.Get("PropertiesOpenFailed");
            }
        }
        finally
        {
            _ = _modalSlot.Release();
            UpdateFrameDialogCommands();
        }
    }
}
