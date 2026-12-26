using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.SoftwareRestriction;
using Bwc.UI.Tree;

namespace Bwc.Secpol;

public sealed partial class SecpolRootView
{
    private const int SoftwareRestrictionCreateCommandId = 160;
    private const int SoftwareRestrictionNewPathCommandId = 161;
    private const int SoftwareRestrictionNewHashCommandId = 162;
    private const int SoftwareRestrictionNewZoneCommandId = 163;

    private void UpdateSoftwareRestrictionCommandState()
    {
        bool policyPage = _currentSnapshot?.Family == SecurityPolicyFamily.SoftwareRestriction &&
            _currentNode?.Tag is SecpolTreeNodeInfo { Page: SecpolPage.SoftwareRestriction };
        SoftwareRestrictionPolicyProvider? provider = _currentProvider as SoftwareRestrictionPolicyProvider;
        bool localPolicyKnown = provider is not null && _currentSnapshot is not null && provider.IsLocalPolicyKnown(_currentSnapshot);
        bool localPolicyDefined = provider is not null && _currentSnapshot is not null && provider.IsLocalPolicyDefined(_currentSnapshot);
        bool canCreate = provider?.CanCreateFromKnownDefaults == true;
        bool canWrite = provider is not null && localPolicyKnown;
        bool free = !_modalSlot.IsReserved;
        SetPageCommand(SoftwareRestrictionCreateCommandId, policyPage && canWrite && !localPolicyDefined, canCreate && free);
        foreach (int commandId in new[] { SoftwareRestrictionNewPathCommandId, SoftwareRestrictionNewHashCommandId,
                     SoftwareRestrictionNewZoneCommandId })
        {
            SetPageCommand(commandId, policyPage && canWrite, localPolicyDefined && free);
        }

        if (policyPage)
        {
            _pageStatus.Text = !localPolicyKnown
                ? SoftwareRestrictionStrings.Get("LocalStateUnavailable")
                : !localPolicyDefined
                    ? SoftwareRestrictionStrings.Get(canCreate ? "NoPolicySandboxStatus" : "NoPolicyCreateDisabled")
                    : SoftwareRestrictionStrings.Get("DeprecatedReadOnlyEffective");
        }
    }

    private async Task CreateSoftwareRestrictionPoliciesAsync()
    {
        ISecurityPolicyProvider? activeProvider = _currentProvider;
        SecurityPolicyFamilySnapshot? snapshot = _currentSnapshot;
        TreeNode? pageNode = _currentNode;
        if (_closed || activeProvider is not SoftwareRestrictionPolicyProvider provider || snapshot is null || pageNode is null ||
            !provider.CanCreateFromKnownDefaults || !provider.IsLocalPolicyKnown(snapshot) || provider.IsLocalPolicyDefined(snapshot) ||
            !_modalSlot.TryReserve(() => !_closed && ReferenceEquals(_currentNode, pageNode) &&
                ReferenceEquals(_currentProvider, provider) && ReferenceEquals(_currentSnapshot, snapshot)))
        {
            return;
        }

        string? statusAfterCreate = null;
        UpdateFrameDialogCommands();
        try
        {
            SecurityPolicyApplyResult result = await HoldCloseAsync(() => provider.CreateKnownDefaultsAsync(snapshot, CancellationToken.None));
            SecurityPolicyFamilySnapshot? refreshed = result.RefreshedSnapshots.FirstOrDefault();
            if (refreshed is not null)
            {
                ShowUpdatedSnapshot(pageNode, provider, refreshed);
            }

            if (result.Status != SecurityPolicyApplyStatus.Complete)
            {
                Log.Warn($"Software Restriction Policies creation ended with {result.Status}: {result.Error?.Message}");
            }

            statusAfterCreate = result.Status switch
            {
                SecurityPolicyApplyStatus.Complete => SoftwareRestrictionStrings.Get("SandboxCreateComplete"),
                SecurityPolicyApplyStatus.AccessDenied when !result.Wrote => SecpolStrings.Get("SaveAccessDeniedStatus"),
                _ => SoftwareRestrictionStrings.Get("CreateNotCompleted"),
            };
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"Software Restriction Policies creation could not be completed ({error.GetType().Name}).");
            statusAfterCreate = SoftwareRestrictionStrings.Get("CreateNotCompleted");
        }
        finally
        {
            _ = _modalSlot.Release();
            UpdateFrameDialogCommands();
            if (!_closed && ReferenceEquals(_currentNode, pageNode) && statusAfterCreate is not null)
            {
                _pageStatus.Text = statusAfterCreate;
                Shell.StatusText = statusAfterCreate;
            }
        }
    }

    private async Task OpenSoftwareRestrictionPropertiesAsync(string entryId)
    {
        ISecurityPolicyProvider? provider = _currentProvider;
        SecurityPolicyFamilySnapshot? snapshot = _currentSnapshot;
        TreeNode? pageNode = _currentNode;
        SecurityPolicyEntryReadOutcome? outcome = snapshot?.Entries.FirstOrDefault(item =>
            string.Equals(item.EntryId, entryId, StringComparison.Ordinal));
        if (_closed || provider is not SoftwareRestrictionPolicyProvider softwareProvider || snapshot is null || snapshot.Family != SecurityPolicyFamily.SoftwareRestriction || pageNode is null ||
            outcome?.Entry is null || !SoftwareRestrictionPolicyProvider.IsPolicyEntry(entryId) ||
            !softwareProvider.IsLocalPolicyKnown(snapshot) || !softwareProvider.IsLocalPolicyDefined(snapshot) ||
            !TryGetOwnerHandle(this, out nint owner) ||
            !_modalSlot.TryReserve(() => IsPageOpen(pageNode, softwareProvider)))
        {
            return;
        }

        UpdateFrameDialogCommands();
        bool reloadPage = false;
        try
        {
            Action<SecurityPolicyFamilySnapshot> update = refreshed => ShowUpdatedSnapshot(pageNode, softwareProvider, refreshed);
            if (outcome.Entry.Configured.Value is SoftwareRestrictionPolicyRuleValue rule)
            {
                var sheet = new SoftwareRestrictionRulePropertiesSheet(softwareProvider, snapshot, outcome, rule.Kind, update);
                _ = await sheet.ShowAsync(owner);
            }
            else
            {
                var sheet = new SecurityPolicyPropertiesSheet(softwareProvider, snapshot, outcome, update,
                    allowRemoveOverride: outcome.Entry.Configured.Status == SecurityPolicyConfiguredValueStatus.Configured);
                _ = await sheet.ShowAsync(owner);
                reloadPage = sheet.ReadbackLocked;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"Software Restriction Policy properties could not be opened ({error.GetType().Name}).");
            if (!_closed && ReferenceEquals(_currentNode, pageNode)) Shell.StatusText = SecpolStrings.Get("PropertiesOpenFailed");
        }
        finally
        {
            _ = _modalSlot.Release();
            UpdateFrameDialogCommands();
        }

        if (reloadPage && IsPageOpen(pageNode, softwareProvider))
        {
            await DisplayNodeAsync(pageNode);
        }
    }

    private async Task OpenSoftwareRestrictionNewRuleAsync(SoftwareRestrictionRuleKind kind)
    {
        ISecurityPolicyProvider? provider = _currentProvider;
        SecurityPolicyFamilySnapshot? snapshot = _currentSnapshot;
        TreeNode? pageNode = _currentNode;
        if (_closed || provider is not SoftwareRestrictionPolicyProvider softwareProvider || snapshot is null || snapshot.Family != SecurityPolicyFamily.SoftwareRestriction ||
            pageNode?.Tag is not SecpolTreeNodeInfo { Page: SecpolPage.SoftwareRestriction } ||
            !softwareProvider.IsLocalPolicyKnown(snapshot) || !softwareProvider.IsLocalPolicyDefined(snapshot) ||
            !TryGetOwnerHandle(this, out nint owner) ||
            !_modalSlot.TryReserve(() => IsPageOpen(pageNode, softwareProvider)))
        {
            return;
        }

        UpdateFrameDialogCommands();
        try
        {
            var sheet = new SoftwareRestrictionRulePropertiesSheet(softwareProvider, snapshot, outcome: null, kind,
                refreshed => ShowUpdatedSnapshot(pageNode, softwareProvider, refreshed));
            _ = await sheet.ShowAsync(owner);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"New Software Restriction Policy rule editor could not be opened ({error.GetType().Name}).");
            if (!_closed && ReferenceEquals(_currentNode, pageNode)) Shell.StatusText = SecpolStrings.Get("PropertiesOpenFailed");
        }
        finally
        {
            _ = _modalSlot.Release();
            UpdateFrameDialogCommands();
        }
    }
}
