using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.AppLocker;
using Bwc.UI.Tree;

namespace Bwc.Secpol;

/// <summary>The pages of the console tree. Code finds a page by this id and never by the text that is shown.</summary>
internal enum SecpolPage
{
    SecuritySettings,
    AccountPolicies,
    PasswordPolicy,
    AccountLockoutPolicy,
    LocalPolicies,
    AuditPolicy,
    UserRightsAssignment,
    SecurityOptions,
    FirewallArea,
    FirewallProfiles,
    InboundRules,
    OutboundRules,
    ConnectionSecurityRules,
    NetworkListManager,
    PublicKeyPolicies,
    EncryptingFileSystem,
    DataProtection,
    BitLocker,
    SoftwareRestriction,
    ApplicationControl,
    AppLocker,
    AppLockerExecutable,
    AppLockerWindowsInstaller,
    AppLockerScript,
    AppLockerPackagedApp,
    IpSecurityPolicies,
    AdvancedAuditArea,
    AdvancedAuditPolicies,
    AuditAccountLogon,
    AuditAccountManagement,
    AuditDetailedTracking,
    AuditDirectoryServiceAccess,
    AuditLogon,
    AuditObjectAccess,
    AuditPolicyChange,
    AuditPrivilegeUse,
    AuditSystem,
    AuditGlobalObjectAccess,
}

/// <summary>What a tree node stands for.</summary>
/// <param name="Page">The page of the node.</param>
/// <param name="Family">The policies that the page shows, or null for a folder.</param>
internal sealed record SecpolTreeNodeInfo(SecpolPage Page, SecurityPolicyFamily? Family)
{
    /// <summary>The direction of a firewall rule page, as the engine writes it. Null for every other page.</summary>
    public string? RuleDirection => Page switch
    {
        SecpolPage.InboundRules => "inbound",
        SecpolPage.OutboundRules => "outbound",
        _ => null,
    };

    /// <summary>The AppLocker rules that the page lists. Null for every other page.</summary>
    public AppLockerCollectionKind? AppLockerCollection => Page switch
    {
        SecpolPage.AppLockerExecutable => AppLockerCollectionKind.Executable,
        SecpolPage.AppLockerWindowsInstaller => AppLockerCollectionKind.WindowsInstaller,
        SecpolPage.AppLockerScript => AppLockerCollectionKind.Script,
        SecpolPage.AppLockerPackagedApp => AppLockerCollectionKind.PackagedApp,
        _ => null,
    };
}

/// <summary>The pages of the console tree in the order of the classic console.</summary>
internal static class SecpolTreeCatalog
{
    /// <summary>
    /// Each row comes after its parent. The labels of the audit groups and of the public key pages are also the group names
    /// of the engine.
    /// </summary>
    private static readonly PageRow[] Pages =
    [
        new(SecpolPage.SecuritySettings, null, "Security Settings"),
        new(SecpolPage.AccountPolicies, SecpolPage.SecuritySettings, "Account Policies"),
        new(SecpolPage.PasswordPolicy, SecpolPage.AccountPolicies, "Password Policy", SecurityPolicyFamily.AccountPassword),
        new(SecpolPage.AccountLockoutPolicy, SecpolPage.AccountPolicies, "Account Lockout Policy", SecurityPolicyFamily.AccountLockout),
        new(SecpolPage.LocalPolicies, SecpolPage.SecuritySettings, "Local Policies"),
        new(SecpolPage.AuditPolicy, SecpolPage.LocalPolicies, "Audit Policy", SecurityPolicyFamily.BasicAudit),
        new(SecpolPage.UserRightsAssignment, SecpolPage.LocalPolicies, "User Rights Assignment", SecurityPolicyFamily.UserRights),
        new(SecpolPage.SecurityOptions, SecpolPage.LocalPolicies, "Security Options", SecurityPolicyFamily.SecurityOptions),
        new(SecpolPage.FirewallArea, SecpolPage.SecuritySettings, "Windows Defender Firewall with Advanced Security"),
        new(SecpolPage.FirewallProfiles, SecpolPage.FirewallArea, "Windows Defender Firewall with Advanced Security - Local Group Policy Object", SecurityPolicyFamily.Firewall),
        new(SecpolPage.InboundRules, SecpolPage.FirewallProfiles, "Inbound Rules", SecurityPolicyFamily.Firewall),
        new(SecpolPage.OutboundRules, SecpolPage.FirewallProfiles, "Outbound Rules", SecurityPolicyFamily.Firewall),
        new(SecpolPage.ConnectionSecurityRules, SecpolPage.FirewallProfiles, "Connection Security Rules", SecurityPolicyFamily.ConnectionSecurity),
        new(SecpolPage.NetworkListManager, SecpolPage.SecuritySettings, "Network List Manager Policies", SecurityPolicyFamily.NetworkList),
        new(SecpolPage.PublicKeyPolicies, SecpolPage.SecuritySettings, "Public Key Policies", SecurityPolicyFamily.PublicKey),
        new(SecpolPage.EncryptingFileSystem, SecpolPage.PublicKeyPolicies, "Encrypting File System", SecurityPolicyFamily.PublicKey),
        new(SecpolPage.DataProtection, SecpolPage.PublicKeyPolicies, "Data Protection", SecurityPolicyFamily.PublicKey),
        new(SecpolPage.BitLocker, SecpolPage.PublicKeyPolicies, "BitLocker Drive Encryption", SecurityPolicyFamily.PublicKey),
        new(SecpolPage.SoftwareRestriction, SecpolPage.SecuritySettings, "Software Restriction Policies", SecurityPolicyFamily.SoftwareRestriction),
        new(SecpolPage.ApplicationControl, SecpolPage.SecuritySettings, "Application Control Policies"),
        new(SecpolPage.AppLocker, SecpolPage.ApplicationControl, AppLockerStrings.Get("AppLocker")),
        new(SecpolPage.AppLockerExecutable, SecpolPage.AppLocker, AppLockerStrings.Get("ExecutableRules"), SecurityPolicyFamily.AppLocker),
        new(SecpolPage.AppLockerWindowsInstaller, SecpolPage.AppLocker, AppLockerStrings.Get("WindowsInstallerRules"), SecurityPolicyFamily.AppLocker),
        new(SecpolPage.AppLockerScript, SecpolPage.AppLocker, AppLockerStrings.Get("ScriptRules"), SecurityPolicyFamily.AppLocker),
        new(SecpolPage.AppLockerPackagedApp, SecpolPage.AppLocker, AppLockerStrings.Get("PackagedAppRules"), SecurityPolicyFamily.AppLocker),
        new(SecpolPage.IpSecurityPolicies, SecpolPage.SecuritySettings, "IP Security Policies on Local Computer", SecurityPolicyFamily.LegacyIpSecurity),
        new(SecpolPage.AdvancedAuditArea, SecpolPage.SecuritySettings, "Advanced Audit Policy Configuration"),
        new(SecpolPage.AdvancedAuditPolicies, SecpolPage.AdvancedAuditArea, "System Audit Policies - Local Group Policy Object"),
        new(SecpolPage.AuditAccountLogon, SecpolPage.AdvancedAuditPolicies, "Account Logon", SecurityPolicyFamily.AdvancedAudit),
        new(SecpolPage.AuditAccountManagement, SecpolPage.AdvancedAuditPolicies, "Account Management", SecurityPolicyFamily.AdvancedAudit),
        new(SecpolPage.AuditDetailedTracking, SecpolPage.AdvancedAuditPolicies, "Detailed Tracking", SecurityPolicyFamily.AdvancedAudit),
        new(SecpolPage.AuditDirectoryServiceAccess, SecpolPage.AdvancedAuditPolicies, "DS Access", SecurityPolicyFamily.AdvancedAudit),
        new(SecpolPage.AuditLogon, SecpolPage.AdvancedAuditPolicies, "Logon/Logoff", SecurityPolicyFamily.AdvancedAudit),
        new(SecpolPage.AuditObjectAccess, SecpolPage.AdvancedAuditPolicies, "Object Access", SecurityPolicyFamily.AdvancedAudit),
        new(SecpolPage.AuditPolicyChange, SecpolPage.AdvancedAuditPolicies, "Policy Change", SecurityPolicyFamily.AdvancedAudit),
        new(SecpolPage.AuditPrivilegeUse, SecpolPage.AdvancedAuditPolicies, "Privilege Use", SecurityPolicyFamily.AdvancedAudit),
        new(SecpolPage.AuditSystem, SecpolPage.AdvancedAuditPolicies, "System", SecurityPolicyFamily.AdvancedAudit),
        new(SecpolPage.AuditGlobalObjectAccess, SecpolPage.AdvancedAuditPolicies, "Global Object Access Auditing", SecurityPolicyFamily.GlobalObjectAccessAudit),
    ];

    public static TreeNode CreateRoot()
    {
        var nodes = new Dictionary<SecpolPage, TreeNode>();
        foreach (PageRow page in Pages)
        {
            var node = new TreeNode(page.Label)
            {
                CanRename = false,
                Tag = new SecpolTreeNodeInfo(page.Page, page.Family),
            };
            nodes.Add(page.Page, node);
            if (page.Parent is { } parent)
            {
                nodes[parent].AddChild(node);
            }
        }

        // The classic console opens with only this node expanded.
        TreeNode root = nodes[SecpolPage.SecuritySettings];
        root.IsExpanded = true;
        return root;
    }

    private sealed record PageRow(SecpolPage Page, SecpolPage? Parent, string Label, SecurityPolicyFamily? Family = null);
}
