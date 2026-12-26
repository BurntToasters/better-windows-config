using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.AccountPolicies;
using Bwc.SecurityPolicy.AdvancedAudit;
using Bwc.SecurityPolicy.AppLocker;
using Bwc.SecurityPolicy.BasicAudit;
using Bwc.SecurityPolicy.Firewall;
using Bwc.SecurityPolicy.SecurityOptions;
using Bwc.SecurityPolicy.SoftwareRestriction;
using Bwc.SecurityPolicy.UserRights;
using Bwc.SecurityPolicy.PublicKey;
using Bwc.SecurityPolicy.LegacyIpSecurity;
using Bwc.SecurityPolicy.NetworkList;
using Bwc.UI.Console.List;
using Bwc.UI.Console.Shell;
using Bwc.UI.Tree;
using Microsoft.UI;
using Microsoft.UI.Xaml;

namespace Bwc.Secpol;

public sealed partial class SecpolRootView
{
    private ISecurityPolicyProvider? _currentProvider;
    private SecurityPolicyFamilySnapshot? _currentSnapshot;

    private ISecurityPolicyProvider CreateProvider(SecurityPolicyFamily family)
    {
#if BWC_E2E
        if ((family is SecurityPolicyFamily.AccountPassword or SecurityPolicyFamily.AccountLockout) &&
            CreateAccountSandboxProviderIfRequested(family) is { } accountSandboxProvider)
        {
            return accountSandboxProvider;
        }

        if (family == SecurityPolicyFamily.SecurityOptions &&
            E2ESecpolSecurityOptionsFixtureProvider.CreateIfRequested() is { } securityOptionsFixture)
        {
            return securityOptionsFixture;
        }

        if (family == SecurityPolicyFamily.AppLocker &&
            E2ESecpolAppLockerFixtureProvider.CreateIfRequested() is { } appLockerFixture)
        {
            return appLockerFixture;
        }

        if (family == SecurityPolicyFamily.SoftwareRestriction &&
            E2ESecpolSoftwareRestrictionFixtureProvider.CreateIfRequested() is { } softwareRestrictionFixture)
        {
            return softwareRestrictionFixture;
        }

        if (family == SecurityPolicyFamily.PublicKey &&
            E2ESecpolPublicKeyFixtureProvider.CreateIfRequested() is { } publicKeyFixture)
        {
            return publicKeyFixture;
        }

        if (family == SecurityPolicyFamily.NetworkList &&
            E2ESecpolNetworkListFixtureProvider.CreateIfRequested() is { } networkListFixture)
        {
            return networkListFixture;
        }

        ISecurityPolicyProvider? fixture = E2ESecpolFixtureProvider.CreateIfRequested(family);
        if (fixture is not null)
        {
            return fixture;
        }

        ISecurityPolicyProvider unseededProvider =
            E2ESecpolWritableProbeProvider.CreateIfRequested(family) ?? CreateNativeProvider(family);
        return new E2ESecpolReadOnlyProvider(unseededProvider);
#else
        return CreateNativeProvider(family);
#endif
    }

#if BWC_E2E
    private const string AccountSandboxRootEnvironmentVariable = "BWC_E2E_SECPOL_ACCOUNT_SANDBOX_ROOT";

    private static ISecurityPolicyProvider? CreateAccountSandboxProviderIfRequested(SecurityPolicyFamily family)
    {
        string? configuredRoot = Environment.GetEnvironmentVariable(AccountSandboxRootEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(configuredRoot))
        {
            return null;
        }

        try
        {
            string runRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppPaths.BaseDirectory));
            if (!Path.IsPathFullyQualified(configuredRoot))
            {
                throw new ArgumentException("The account-policy sandbox root must be fully qualified.");
            }

            string sandboxRoot = Path.GetFullPath(configuredRoot);
            string expectedRoot = Path.Combine(runRoot, "sandbox-gpo");
            if (!string.Equals(sandboxRoot, expectedRoot, StringComparison.OrdinalIgnoreCase) ||
                !Directory.Exists(sandboxRoot))
            {
                throw new UnauthorizedAccessException("The account-policy sandbox is not the fixed sandbox-gpo child of the run root.");
            }

            if ((File.GetAttributes(runRoot) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(sandboxRoot) & FileAttributes.ReparsePoint) != 0)
            {
                throw new UnauthorizedAccessException("Account-policy sandbox paths cannot be reparse points.");
            }

            string systemGpoRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "System32",
                "GroupPolicy");
            if (string.Equals(sandboxRoot, Path.GetFullPath(systemGpoRoot), StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException("The account-policy E2E provider cannot target the system GPO.");
            }

            var sandboxPolicy = new Bwc.Gpo.Store.SandboxGpoStorePolicy(
                sandboxRoot,
                runRoot,
                Path.Combine(runRoot, "gpo-backup"));
            return new AccountPolicyProvider(family, sandboxPolicy);
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException or Bwc.Gpo.Store.GpoStoreException)
        {
            throw new SecurityPolicyException(
                family,
                "CreateAccountSandboxProvider",
                null,
                new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, "E2EAccountSandboxRefused"),
                "The explicit account-policy E2E sandbox was refused.",
                error);
        }
    }
#endif

    private static ISecurityPolicyProvider CreateNativeProvider(SecurityPolicyFamily family) =>
        family switch
        {
            SecurityPolicyFamily.Firewall or SecurityPolicyFamily.ConnectionSecurity => new FirewallPolicyProvider(family),
            SecurityPolicyFamily.BasicAudit => new BasicAuditPolicyProvider(),
            SecurityPolicyFamily.AdvancedAudit => new AdvancedAuditPolicyProvider(),
            SecurityPolicyFamily.GlobalObjectAccessAudit => new GlobalObjectAccessAuditPolicyProvider(),
            SecurityPolicyFamily.UserRights => new UserRightsPolicyProvider(),
            SecurityPolicyFamily.SecurityOptions => new SecurityOptionsPolicyProvider(),
            SecurityPolicyFamily.SoftwareRestriction => new SoftwareRestrictionPolicyProvider(),
            SecurityPolicyFamily.PublicKey => new PublicKeyPolicyProvider(),
            SecurityPolicyFamily.LegacyIpSecurity => new LegacyIpSecurityPolicyProvider(),
            SecurityPolicyFamily.NetworkList => new NetworkListPolicyProvider(),
            SecurityPolicyFamily.AppLocker => new AppLockerPolicyProvider(),
            _ => new AccountPolicyProvider(family),
        };

    private void UpdatePropertiesCommandState()
    {
        object? selectedTag = SelectedPolicyOutcome()?.Tag;
        bool selectableFirewallRule = (_currentSnapshot?.Family is SecurityPolicyFamily.Firewall or SecurityPolicyFamily.ConnectionSecurity) &&
            selectedTag is FirewallRuleRowTag;
        bool softwareRestrictionPropertiesAllowed = _currentSnapshot?.Family != SecurityPolicyFamily.SoftwareRestriction ||
            _currentProvider is SoftwareRestrictionPolicyProvider softwareRestrictionProvider &&
            _currentSnapshot is { } softwareRestrictionSnapshot &&
            softwareRestrictionProvider.IsLocalPolicyKnown(softwareRestrictionSnapshot) &&
            softwareRestrictionProvider.IsLocalPolicyDefined(softwareRestrictionSnapshot);
        bool legacyIpSecurityPropertiesAllowed = _currentSnapshot?.Family != SecurityPolicyFamily.LegacyIpSecurity;
        bool networkListPropertiesAllowed = _currentSnapshot?.Family != SecurityPolicyFamily.NetworkList;
        bool selectedOutcome = !_modalSlot.IsReserved &&
            _currentProvider is not null &&
            _currentSnapshot is not null &&
            softwareRestrictionPropertiesAllowed &&
            legacyIpSecurityPropertiesAllowed &&
            networkListPropertiesAllowed &&
            (selectedTag is SecurityPolicyEntryReadOutcome || selectableFirewallRule);
        Shell.Toolbar.SetButtonEnabled(ConsoleToolbarIds.Properties, selectedOutcome);
    }

    private Task OpenSelectedPolicyPropertiesAsync()
    {
        object? tag = SelectedPolicyOutcome()?.Tag;
        if ((_currentSnapshot?.Family is SecurityPolicyFamily.Firewall or SecurityPolicyFamily.ConnectionSecurity) &&
            tag is FirewallRuleRowTag firewallRule)
        {
            return OpenFirewallRulePropertiesAsync(firewallRule.IdentityEntryId);
        }

        if (tag is not SecurityPolicyEntryReadOutcome outcome)
        {
            return Task.CompletedTask;
        }

        return OpenPolicyPropertiesAsync(outcome.EntryId);
    }

    private async Task OpenPolicyPropertiesAsync(string entryId)
    {
        if (_currentSnapshot?.Family == SecurityPolicyFamily.LegacyIpSecurity)
        {
            return;
        }

        if (_currentSnapshot?.Family == SecurityPolicyFamily.NetworkList)
        {
            return;
        }

        if (_currentSnapshot?.Family == SecurityPolicyFamily.SoftwareRestriction &&
            (_currentProvider is not SoftwareRestrictionPolicyProvider softwareRestrictionProvider ||
             _currentSnapshot is not { } softwareRestrictionSnapshot ||
             !softwareRestrictionProvider.IsLocalPolicyKnown(softwareRestrictionSnapshot) ||
             !softwareRestrictionProvider.IsLocalPolicyDefined(softwareRestrictionSnapshot)))
        {
            return;
        }

        if (_currentSnapshot?.Family == SecurityPolicyFamily.UserRights)
        {
            await OpenUserRightsPropertiesAsync(entryId);
            return;
        }

        if (_currentSnapshot?.Family == SecurityPolicyFamily.SecurityOptions)
        {
            await OpenSecurityOptionsPropertiesAsync(entryId);
            return;
        }

        if (_currentSnapshot?.Family == SecurityPolicyFamily.SoftwareRestriction)
        {
            await OpenSoftwareRestrictionPropertiesAsync(entryId);
            return;
        }

        if (_currentSnapshot?.Family == SecurityPolicyFamily.PublicKey)
        {
            await OpenPublicKeyPolicyPropertiesAsync(entryId);
            return;
        }

        if (_currentSnapshot?.Family == SecurityPolicyFamily.AppLocker &&
            _currentSnapshot.Entries.FirstOrDefault(item => string.Equals(item.EntryId, entryId, StringComparison.Ordinal))?.Entry?.Configured.Value
                is AppLockerRulePolicyValue)
        {
            await OpenAppLockerRulePropertiesAsync(entryId);
            return;
        }

        ISecurityPolicyProvider? provider = _currentProvider;
        SecurityPolicyFamilySnapshot? snapshot = _currentSnapshot;
        TreeNode? pageNode = _currentNode;
        if (_closed || provider is null || snapshot is null || pageNode is null ||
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
            var sheet = new SecurityPolicyPropertiesSheet(
                provider,
                snapshot,
                outcome,
                updated => ShowUpdatedSnapshot(pageNode, provider, updated),
                allowRemoveOverride: snapshot.Family switch
                {
                    SecurityPolicyFamily.Firewall => IsSupportedFirewallProfileEntry(outcome.EntryId),
                    SecurityPolicyFamily.AccountPassword or SecurityPolicyFamily.AccountLockout or SecurityPolicyFamily.BasicAudit =>
                        snapshot.Family != SecurityPolicyFamily.BasicAudit || BasicAuditPolicyProvider.IsPolicyEntry(outcome.EntryId),
                    SecurityPolicyFamily.AdvancedAudit =>
                        AdvancedAuditPolicyProvider.IsPolicyEntry(outcome.EntryId) || GlobalObjectAccessAuditPolicyProvider.IsPolicyEntry(outcome.EntryId),
                    SecurityPolicyFamily.GlobalObjectAccessAudit => GlobalObjectAccessAuditPolicyProvider.IsPolicyEntry(outcome.EntryId),
                    SecurityPolicyFamily.SecurityOptions => SecurityOptionsPolicyProvider.IsPolicyEntry(outcome.EntryId),
                    SecurityPolicyFamily.SoftwareRestriction => SoftwareRestrictionPolicyProvider.IsPolicyEntry(outcome.EntryId),
                    SecurityPolicyFamily.AppLocker => AppLockerPolicyProvider.IsEnforcementEntry(outcome.EntryId),
                    _ => false,
                });
            _ = await sheet.ShowAsync(owner);
            reloadPage = sheet.ReadbackLocked;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"Security Policy properties could not be opened ({error.GetType().Name}).");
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

    /// <summary>True while the window still shows the page that a command started on.</summary>
    private bool IsPageOpen(TreeNode pageNode, ISecurityPolicyProvider provider) =>
        !_closed && ReferenceEquals(_currentNode, pageNode) && ReferenceEquals(_currentProvider, provider);

    /// <summary>Shows a newer snapshot that an editor of the page read, unless the user has left the page.</summary>
    private void ShowUpdatedSnapshot(TreeNode pageNode, ISecurityPolicyProvider provider, SecurityPolicyFamilySnapshot updated)
    {
        if (IsPageOpen(pageNode, provider))
        {
            _currentSnapshot = updated;
            RenderSnapshotForNode(pageNode, updated);
        }
    }

    private ConsoleListRow? SelectedPolicyOutcome() =>
        _profileOverview.SelectedRows.FirstOrDefault() ?? _list.SelectedRows.FirstOrDefault();

    private static bool IsSupportedFirewallProfileEntry(string entryId) =>
        new[] { "domain", "private", "public" }.Any(profile =>
            new[] { "enabled", "default-inbound-action", "default-outbound-action" }.Any(field =>
                string.Equals(FirewallPolicyProvider.GetProfileEntryId(profile, field), entryId, StringComparison.Ordinal)));

    private static bool TryGetOwnerHandle(FrameworkElement element, out nint owner)
    {
        owner = 0;
        if (element.XamlRoot?.ContentIslandEnvironment is not { } environment)
        {
            return false;
        }

        owner = Win32Interop.GetWindowFromWindowId(environment.AppWindowId);
        return owner != 0;
    }
}
