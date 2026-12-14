using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.PublicKey;
using Bwc.UI.Dialogs;
using Bwc.UI.Tree;

namespace Bwc.Secpol;

public sealed partial class SecpolRootView
{
    private async Task OpenPublicKeyPolicyPropertiesAsync(string entryId)
    {
        ISecurityPolicyProvider? provider = _currentProvider;
        SecurityPolicyFamilySnapshot? snapshot = _currentSnapshot;
        TreeNode? pageNode = _currentNode;
        SecurityPolicyEntryReadOutcome? outcome = snapshot?.Entries.FirstOrDefault(item =>
            string.Equals(item.EntryId, entryId, StringComparison.Ordinal));
        if (_closed || provider is null || snapshot is null || pageNode is null ||
            snapshot.Family != SecurityPolicyFamily.PublicKey || outcome is null ||
            !TryGetOwnerHandle(this, out nint owner) ||
            !_modalSlot.TryReserve(() => !_closed && ReferenceEquals(_currentNode, pageNode) && ReferenceEquals(_currentProvider, provider)))
        {
            return;
        }

        UpdatePropertiesCommandState();
        bool reloadPage = false;
        try
        {
            if (entryId == PublicKeyPolicyProvider.AutoEnrollmentPolicyStateEntryId)
            {
                var sheet = new SecpolPublicKeyAutoEnrollmentPropertiesSheet(snapshot);
                _ = await sheet.ShowAsync(owner);
            }
            else if (entryId == PublicKeyPolicyProvider.EfsRecoveryAgentsEntryId)
            {
                var sheet = new SecpolPublicKeyRecoveryPropertiesSheet(
                    provider,
                    snapshot,
                    outcome,
                    updated =>
                    {
                        if (_closed || !ReferenceEquals(_currentNode, pageNode) || !ReferenceEquals(_currentProvider, provider)) return;
                        _currentSnapshot = updated;
                        RenderSnapshotForNode(pageNode, updated);
                    },
                    allowEditing: PublicKeyPolicyProvider.IsEditableEntry(entryId));
                _ = await sheet.ShowAsync(owner);
            }
            else
            {
                var sheet = new SecurityPolicyPropertiesSheet(
                    provider,
                    snapshot,
                    outcome,
                    updated =>
                    {
                        if (_closed || !ReferenceEquals(_currentNode, pageNode) || !ReferenceEquals(_currentProvider, provider)) return;
                        _currentSnapshot = updated;
                        RenderSnapshotForNode(pageNode, updated);
                    },
                    allowRemoveOverride: false);
                _ = await sheet.ShowAsync(owner);
                reloadPage = sheet.ReadbackLocked;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"Public Key Policy properties could not be opened ({error.GetType().Name}).");
            if (!_closed && ReferenceEquals(_currentNode, pageNode)) Shell.StatusText = SecpolStrings.Get("PropertiesOpenFailed");
        }
        finally
        {
            _ = _modalSlot.Release();
            UpdatePropertiesCommandState();
        }

        if (reloadPage && !_closed && ReferenceEquals(_currentNode, pageNode) && ReferenceEquals(_currentProvider, provider))
        {
            await DisplayNodeAsync(pageNode);
        }
    }
}
