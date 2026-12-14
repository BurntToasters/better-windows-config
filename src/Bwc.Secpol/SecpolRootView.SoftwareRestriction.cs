using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.SoftwareRestriction;
using Bwc.UI.Console.Shell;
using Bwc.UI.Dialogs;
using Bwc.UI.Tree;
using Microsoft.UI.Xaml;

namespace Bwc.Secpol;

public sealed partial class SecpolRootView
{
    private const int SoftwareRestrictionCreateCommandId = 160;
    private const int SoftwareRestrictionNewPathCommandId = 161;
    private const int SoftwareRestrictionNewHashCommandId = 162;
    private const int SoftwareRestrictionNewZoneCommandId = 163;
    private bool _softwareRestrictionCommandsRegistered;

    private void UpdateSoftwareRestrictionCommandState()
    {
        if (!_softwareRestrictionCommandsRegistered && _currentSnapshot?.Family == SecurityPolicyFamily.SoftwareRestriction)
        {
            Shell.Toolbar.AddExtensionButton(SoftwareRestrictionCreateCommandId, SoftwareRestrictionStrings.Get("CreatePolicies"), "",
                toolTip: SoftwareRestrictionStrings.Get("CreatePolicies"), idText: "SecpolSoftwareRestrictionCreate", toggle: false);
            Shell.Toolbar.AddExtensionButton(SoftwareRestrictionNewPathCommandId, SoftwareRestrictionStrings.Get("NewPathRule"), "",
                toolTip: SoftwareRestrictionStrings.Get("NewPathRule"), idText: "SecpolSoftwareRestrictionNewPathRule", toggle: false);
            Shell.Toolbar.AddExtensionButton(SoftwareRestrictionNewHashCommandId, SoftwareRestrictionStrings.Get("NewHashRule"), "",
                toolTip: SoftwareRestrictionStrings.Get("NewHashRule"), idText: "SecpolSoftwareRestrictionNewHashRule", toggle: false);
            Shell.Toolbar.AddExtensionButton(SoftwareRestrictionNewZoneCommandId, SoftwareRestrictionStrings.Get("NewZoneRule"), "",
                toolTip: SoftwareRestrictionStrings.Get("NewZoneRule"), idText: "SecpolSoftwareRestrictionNewZoneRule", toggle: false);
            foreach (int commandId in new[] { SoftwareRestrictionCreateCommandId, SoftwareRestrictionNewPathCommandId,
                         SoftwareRestrictionNewHashCommandId, SoftwareRestrictionNewZoneCommandId })
            {
                Shell.Toolbar.SetButtonVisible(commandId, false);
            }

            Shell.ToolbarCommandInvoked += OnSoftwareRestrictionToolbarCommand;
            _softwareRestrictionCommandsRegistered = true;
        }

        if (!_softwareRestrictionCommandsRegistered) return;

        bool policyPage = _currentSnapshot?.Family == SecurityPolicyFamily.SoftwareRestriction &&
            _currentNode?.Tag is SecpolTreeNodeInfo { PathLabel: "Security Settings > Software Restriction Policies" };
        SoftwareRestrictionPolicyProvider? provider = _currentProvider as SoftwareRestrictionPolicyProvider;
        bool localPolicyKnown = provider is not null && _currentSnapshot is not null && provider.IsLocalPolicyKnown(_currentSnapshot);
        bool localPolicyDefined = provider is not null && _currentSnapshot is not null && provider.IsLocalPolicyDefined(_currentSnapshot);
        bool canCreate = provider?.CanCreateFromKnownDefaults == true;
        bool canWrite = provider is not null && localPolicyKnown;
        Shell.Toolbar.SetButtonVisible(SoftwareRestrictionCreateCommandId,
            policyPage && canWrite && !localPolicyDefined);
        Shell.Toolbar.SetButtonEnabled(SoftwareRestrictionCreateCommandId,
            policyPage && canWrite && !localPolicyDefined && canCreate && !_modalSlot.IsReserved);
        foreach (int commandId in new[] { SoftwareRestrictionNewPathCommandId, SoftwareRestrictionNewHashCommandId,
                     SoftwareRestrictionNewZoneCommandId })
        {
            Shell.Toolbar.SetButtonVisible(commandId, policyPage && canWrite);
            Shell.Toolbar.SetButtonEnabled(commandId, policyPage && canWrite && localPolicyDefined && !_modalSlot.IsReserved);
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

    private void OnSoftwareRestrictionToolbarCommand(object? sender, ConsoleToolbarEventArgs args)
    {
        switch (args.Id)
        {
            case SoftwareRestrictionCreateCommandId:
                _ = CreateSoftwareRestrictionPoliciesAsync();
                break;
            case SoftwareRestrictionNewPathCommandId:
                _ = OpenSoftwareRestrictionNewRuleAsync(SoftwareRestrictionRuleKind.Path);
                break;
            case SoftwareRestrictionNewHashCommandId:
                _ = OpenSoftwareRestrictionNewRuleAsync(SoftwareRestrictionRuleKind.Hash);
                break;
            case SoftwareRestrictionNewZoneCommandId:
                _ = OpenSoftwareRestrictionNewRuleAsync(SoftwareRestrictionRuleKind.Zone);
                break;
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
        UpdateSoftwareRestrictionCommandState();
        try
        {
            SecurityPolicyApplyResult result = await provider.CreateKnownDefaultsAsync(snapshot, CancellationToken.None);
            SecurityPolicyFamilySnapshot? refreshed = result.RefreshedSnapshots.FirstOrDefault();
            if (refreshed is not null)
            {
                ApplySoftwareRestrictionSnapshot(pageNode, provider, refreshed);
            }

            if (result.Status == SecurityPolicyApplyStatus.Complete)
            {
                statusAfterCreate = SoftwareRestrictionStrings.Get("SandboxCreateComplete");
            }
            else
            {
                statusAfterCreate = result.Error?.Message ?? SoftwareRestrictionStrings.Get("CreateNotCompleted");
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"Software Restriction Policies creation could not be completed ({error.GetType().Name}).");
            statusAfterCreate = SoftwareRestrictionStrings.Get("CreateNotCompleted");
        }
        finally
        {
            _ = _modalSlot.Release();
            UpdateSoftwareRestrictionCommandState();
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
            !_modalSlot.TryReserve(() => !_closed && ReferenceEquals(_currentNode, pageNode) && ReferenceEquals(_currentProvider, softwareProvider)))
        {
            return;
        }

        UpdateSoftwareRestrictionCommandState();
        bool reloadPage = false;
        try
        {
            Action<SecurityPolicyFamilySnapshot> update = refreshed => ApplySoftwareRestrictionSnapshot(pageNode, softwareProvider, refreshed);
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
            UpdateSoftwareRestrictionCommandState();
        }

        if (reloadPage && !_closed && ReferenceEquals(_currentNode, pageNode) && ReferenceEquals(_currentProvider, softwareProvider))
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
            pageNode?.Tag is not SecpolTreeNodeInfo { PathLabel: "Security Settings > Software Restriction Policies" } ||
            !softwareProvider.IsLocalPolicyKnown(snapshot) || !softwareProvider.IsLocalPolicyDefined(snapshot) ||
            !TryGetOwnerHandle(this, out nint owner) ||
            !_modalSlot.TryReserve(() => !_closed && ReferenceEquals(_currentNode, pageNode) && ReferenceEquals(_currentProvider, softwareProvider)))
        {
            return;
        }

        UpdateSoftwareRestrictionCommandState();
        try
        {
            var sheet = new SoftwareRestrictionRulePropertiesSheet(softwareProvider, snapshot, outcome: null, kind,
                refreshed => ApplySoftwareRestrictionSnapshot(pageNode, softwareProvider, refreshed));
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
            UpdateSoftwareRestrictionCommandState();
        }
    }

    private void ApplySoftwareRestrictionSnapshot(
        TreeNode pageNode,
        ISecurityPolicyProvider provider,
        SecurityPolicyFamilySnapshot snapshot)
    {
        if (_closed || !ReferenceEquals(_currentNode, pageNode) || !ReferenceEquals(_currentProvider, provider)) return;
        _currentSnapshot = snapshot;
        RenderSnapshotForNode(pageNode, snapshot);
    }
}
