using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.UserRights;
using Bwc.UI.Tree;

namespace Bwc.Secpol;

public sealed partial class SecpolRootView
{
    private async Task OpenUserRightsPropertiesAsync(string entryId)
    {
        ISecurityPolicyProvider? provider = _currentProvider;
        SecurityPolicyFamilySnapshot? snapshot = _currentSnapshot;
        TreeNode? pageNode = _currentNode;
        if (_closed || provider is null || snapshot is null || pageNode is null ||
            snapshot.Family != SecurityPolicyFamily.UserRights ||
            !UserRightsPolicyProvider.IsPolicyEntry(entryId) ||
            snapshot.Entries.FirstOrDefault(item => string.Equals(item.EntryId, entryId, StringComparison.Ordinal)) is not { } outcome ||
            !TryGetOwnerHandle(this, out nint owner) ||
            !_modalSlot.TryReserve(() => IsPageOpen(pageNode, provider)))
        {
            return;
        }

        UpdateFrameDialogCommands();
        bool reloadPage = false;
        try
        {
            var sheet = new SecpolUserRightsPropertiesSheet(
                provider,
                snapshot,
                outcome,
                updated => ShowUpdatedSnapshot(pageNode, provider, updated),
                CanEditUserRights(provider));
            _ = await sheet.ShowAsync(owner);
            reloadPage = sheet.ReadbackLocked;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"User Rights properties could not be opened ({error.GetType().Name}).");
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

        if (reloadPage && IsPageOpen(pageNode, provider))
        {
            await DisplayNodeAsync(pageNode);
        }
    }

    private static bool CanEditUserRights(ISecurityPolicyProvider provider)
    {
#if BWC_E2E
        return provider is E2ESecpolFixtureProvider;
#else
        return provider is UserRightsPolicyProvider;
#endif
    }
}
