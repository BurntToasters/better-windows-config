using Bwc.SecurityPolicy;
using Bwc.UI.Tree;

namespace Bwc.Secpol;

internal sealed record SecpolTreeNodeInfo(string PathLabel, SecurityPolicyFamily? Family);

/// <summary>Static navigation copied from the captured path labels, not loaded from an oracle artifact.</summary>
internal static class SecpolTreeCatalog
{
    private const string Separator = " > ";

    private static readonly string[] PathLabels =
    [
        "Security Settings",
        "Security Settings > Account Policies",
        "Security Settings > Account Policies > Password Policy",
        "Security Settings > Account Policies > Account Lockout Policy",
        "Security Settings > Local Policies",
        "Security Settings > Local Policies > Audit Policy",
        "Security Settings > Local Policies > User Rights Assignment",
        "Security Settings > Local Policies > Security Options",
        "Security Settings > Windows Defender Firewall with Advanced Security",
        "Security Settings > Windows Defender Firewall with Advanced Security > Windows Defender Firewall with Advanced Security - Local Group Policy Object",
        "Security Settings > Windows Defender Firewall with Advanced Security > Windows Defender Firewall with Advanced Security - Local Group Policy Object > Inbound Rules",
        "Security Settings > Windows Defender Firewall with Advanced Security > Windows Defender Firewall with Advanced Security - Local Group Policy Object > Outbound Rules",
        "Security Settings > Windows Defender Firewall with Advanced Security > Windows Defender Firewall with Advanced Security - Local Group Policy Object > Connection Security Rules",
        "Security Settings > Network List Manager Policies",
        "Security Settings > Public Key Policies",
        "Security Settings > Public Key Policies > Encrypting File System",
        "Security Settings > Public Key Policies > Data Protection",
        "Security Settings > Public Key Policies > BitLocker Drive Encryption",
        "Security Settings > Software Restriction Policies",
        "Security Settings > Application Control Policies",
        "Security Settings > Application Control Policies > AppLocker",
        "Security Settings > Application Control Policies > AppLocker > Executable Rules",
        "Security Settings > Application Control Policies > AppLocker > Windows Installer Rules",
        "Security Settings > Application Control Policies > AppLocker > Script Rules",
        "Security Settings > Application Control Policies > AppLocker > Packaged app Rules",
        "Security Settings > IP Security Policies on Local Computer",
        "Security Settings > Advanced Audit Policy Configuration",
        "Security Settings > Advanced Audit Policy Configuration > System Audit Policies - Local Group Policy Object",
        "Security Settings > Advanced Audit Policy Configuration > System Audit Policies - Local Group Policy Object > Account Logon",
        "Security Settings > Advanced Audit Policy Configuration > System Audit Policies - Local Group Policy Object > Account Management",
        "Security Settings > Advanced Audit Policy Configuration > System Audit Policies - Local Group Policy Object > Detailed Tracking",
        "Security Settings > Advanced Audit Policy Configuration > System Audit Policies - Local Group Policy Object > DS Access",
        "Security Settings > Advanced Audit Policy Configuration > System Audit Policies - Local Group Policy Object > Logon/Logoff",
        "Security Settings > Advanced Audit Policy Configuration > System Audit Policies - Local Group Policy Object > Object Access",
        "Security Settings > Advanced Audit Policy Configuration > System Audit Policies - Local Group Policy Object > Policy Change",
        "Security Settings > Advanced Audit Policy Configuration > System Audit Policies - Local Group Policy Object > Privilege Use",
        "Security Settings > Advanced Audit Policy Configuration > System Audit Policies - Local Group Policy Object > System",
        "Security Settings > Advanced Audit Policy Configuration > System Audit Policies - Local Group Policy Object > Global Object Access Auditing",
    ];

    public static TreeNode CreateRoot()
    {
        var nodes = new Dictionary<string, TreeNode>(StringComparer.Ordinal);
        TreeNode? root = null;

        foreach (string pathLabel in PathLabels)
        {
            string[] parts = pathLabel.Split(Separator, StringSplitOptions.None);
            TreeNode? parent = null;
            string currentPath = string.Empty;
            foreach (string part in parts)
            {
                currentPath = currentPath.Length == 0 ? part : currentPath + Separator + part;
                if (!nodes.TryGetValue(currentPath, out TreeNode? node))
                {
                    node = new TreeNode(AppLockerCaption(currentPath) ?? part)
                    {
                        CanRename = false,
                        Tag = new SecpolTreeNodeInfo(currentPath, FamilyFor(currentPath)),
                    };

                    nodes.Add(currentPath, node);
                    if (parent is null)
                    {
                        if (root is not null)
                        {
                            throw new InvalidOperationException("The captured Security Policy paths contain more than one root.");
                        }

                        root = node;
                    }
                    else
                    {
                        parent.AddChild(node);
                    }
                }

                parent = node;
            }
        }

        if (root is null || PathLabels.Length != 38 || nodes.Count != PathLabels.Length)
        {
            throw new InvalidOperationException("The captured Security Policy navigation paths are incomplete or duplicated.");
        }

        // The capture opened with only the Security Settings root expanded.
        root.IsExpanded = true;
        return root;
    }

    private static SecurityPolicyFamily? FamilyFor(string path) => path switch
    {
        "Security Settings > Account Policies > Password Policy" => SecurityPolicyFamily.AccountPassword,
        "Security Settings > Account Policies > Account Lockout Policy" => SecurityPolicyFamily.AccountLockout,
        "Security Settings > Windows Defender Firewall with Advanced Security > Windows Defender Firewall with Advanced Security - Local Group Policy Object" => SecurityPolicyFamily.Firewall,
        "Security Settings > Local Policies > Audit Policy" => SecurityPolicyFamily.BasicAudit,
        "Security Settings > Local Policies > User Rights Assignment" => SecurityPolicyFamily.UserRights,
        "Security Settings > Local Policies > Security Options" => SecurityPolicyFamily.SecurityOptions,
        "Security Settings > Windows Defender Firewall with Advanced Security > Windows Defender Firewall with Advanced Security - Local Group Policy Object > Inbound Rules" => SecurityPolicyFamily.Firewall,
        "Security Settings > Windows Defender Firewall with Advanced Security > Windows Defender Firewall with Advanced Security - Local Group Policy Object > Outbound Rules" => SecurityPolicyFamily.Firewall,
        "Security Settings > Windows Defender Firewall with Advanced Security > Windows Defender Firewall with Advanced Security - Local Group Policy Object > Connection Security Rules" => SecurityPolicyFamily.ConnectionSecurity,
        "Security Settings > Network List Manager Policies" => SecurityPolicyFamily.NetworkList,
        "Security Settings > Public Key Policies" => SecurityPolicyFamily.PublicKey,
        "Security Settings > Public Key Policies > Encrypting File System" => SecurityPolicyFamily.PublicKey,
        "Security Settings > Public Key Policies > Data Protection" => SecurityPolicyFamily.PublicKey,
        "Security Settings > Public Key Policies > BitLocker Drive Encryption" => SecurityPolicyFamily.PublicKey,
        "Security Settings > Software Restriction Policies" => SecurityPolicyFamily.SoftwareRestriction,
        "Security Settings > Application Control Policies > AppLocker > Executable Rules" => SecurityPolicyFamily.AppLocker,
        "Security Settings > Application Control Policies > AppLocker > Windows Installer Rules" => SecurityPolicyFamily.AppLocker,
        "Security Settings > Application Control Policies > AppLocker > Script Rules" => SecurityPolicyFamily.AppLocker,
        "Security Settings > Application Control Policies > AppLocker > Packaged app Rules" => SecurityPolicyFamily.AppLocker,
        "Security Settings > IP Security Policies on Local Computer" => SecurityPolicyFamily.LegacyIpSecurity,
        "Security Settings > Advanced Audit Policy Configuration > System Audit Policies - Local Group Policy Object > Global Object Access Auditing" => SecurityPolicyFamily.GlobalObjectAccessAudit,
        "Security Settings > Advanced Audit Policy Configuration > System Audit Policies - Local Group Policy Object > Account Logon" => SecurityPolicyFamily.AdvancedAudit,
        "Security Settings > Advanced Audit Policy Configuration > System Audit Policies - Local Group Policy Object > Account Management" => SecurityPolicyFamily.AdvancedAudit,
        "Security Settings > Advanced Audit Policy Configuration > System Audit Policies - Local Group Policy Object > Detailed Tracking" => SecurityPolicyFamily.AdvancedAudit,
        "Security Settings > Advanced Audit Policy Configuration > System Audit Policies - Local Group Policy Object > DS Access" => SecurityPolicyFamily.AdvancedAudit,
        "Security Settings > Advanced Audit Policy Configuration > System Audit Policies - Local Group Policy Object > Logon/Logoff" => SecurityPolicyFamily.AdvancedAudit,
        "Security Settings > Advanced Audit Policy Configuration > System Audit Policies - Local Group Policy Object > Object Access" => SecurityPolicyFamily.AdvancedAudit,
        "Security Settings > Advanced Audit Policy Configuration > System Audit Policies - Local Group Policy Object > Policy Change" => SecurityPolicyFamily.AdvancedAudit,
        "Security Settings > Advanced Audit Policy Configuration > System Audit Policies - Local Group Policy Object > Privilege Use" => SecurityPolicyFamily.AdvancedAudit,
        "Security Settings > Advanced Audit Policy Configuration > System Audit Policies - Local Group Policy Object > System" => SecurityPolicyFamily.AdvancedAudit,
        _ => null,
    };

    private static string? AppLockerCaption(string path) => path switch
    {
        "Security Settings > Application Control Policies > AppLocker" => AppLockerStrings.Get("AppLocker"),
        "Security Settings > Application Control Policies > AppLocker > Executable Rules" => AppLockerStrings.Get("ExecutableRules"),
        "Security Settings > Application Control Policies > AppLocker > Windows Installer Rules" => AppLockerStrings.Get("WindowsInstallerRules"),
        "Security Settings > Application Control Policies > AppLocker > Script Rules" => AppLockerStrings.Get("ScriptRules"),
        "Security Settings > Application Control Policies > AppLocker > Packaged app Rules" => AppLockerStrings.Get("PackagedAppRules"),
        _ => null,
    };
}
