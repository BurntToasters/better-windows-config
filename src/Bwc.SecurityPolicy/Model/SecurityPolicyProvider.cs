using System.Collections.Immutable;

namespace Bwc.SecurityPolicy;

public enum SecurityPolicyFamily
{
    AccountPassword,
    AccountLockout,
    BasicAudit,
    UserRights,
    SecurityOptions,
    AdvancedAudit,
    GlobalObjectAccessAudit,
    Firewall,
    ConnectionSecurity,
    LegacyIpSecurity,
    SoftwareRestriction,
    AppLocker,
    NetworkList,
    PublicKey,
    WiredNetwork,
    WirelessNetwork
}

public static class SecurityPolicyFamilyIds
{
    public static string GetStableId(this SecurityPolicyFamily family) => family switch
    {
        SecurityPolicyFamily.AccountPassword => "account-password",
        SecurityPolicyFamily.AccountLockout => "account-lockout",
        SecurityPolicyFamily.BasicAudit => "basic-audit",
        SecurityPolicyFamily.UserRights => "user-rights",
        SecurityPolicyFamily.SecurityOptions => "security-options",
        SecurityPolicyFamily.AdvancedAudit => "advanced-audit",
        SecurityPolicyFamily.GlobalObjectAccessAudit => "global-object-access-audit",
        SecurityPolicyFamily.Firewall => "firewall",
        SecurityPolicyFamily.ConnectionSecurity => "connection-security",
        SecurityPolicyFamily.LegacyIpSecurity => "legacy-ip-security",
        SecurityPolicyFamily.SoftwareRestriction => "software-restriction",
        SecurityPolicyFamily.AppLocker => "app-locker",
        SecurityPolicyFamily.NetworkList => "network-list",
        SecurityPolicyFamily.PublicKey => "public-key",
        SecurityPolicyFamily.WiredNetwork => "wired-network",
        SecurityPolicyFamily.WirelessNetwork => "wireless-network",
        _ => throw new ArgumentOutOfRangeException(nameof(family), family, "Unknown security policy family.")
    };
}

public enum SecurityPolicyTarget
{
    LocalMachine
}

public sealed record SecurityPolicyReadRequest(
    SecurityPolicyFamily Family,
    SecurityPolicyTarget Target = SecurityPolicyTarget.LocalMachine);

public interface ISecurityPolicyProvider
{
    SecurityPolicyFamily Family { get; }

    Task<SecurityPolicyFamilySnapshot> ReadAsync(
        SecurityPolicyReadRequest request,
        CancellationToken cancellationToken);

    Task<SecurityPolicyApplyResult> ApplyAsync(
        SecurityPolicyChangeSet changes,
        CancellationToken cancellationToken);
}
