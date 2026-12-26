using Bwc.SecurityPolicy;

namespace Bwc.Secpol;

/// <summary>What the wizard, the rule properties and the rule commands do in the same way after a save.</summary>
internal static class FirewallRuleSaving
{
    internal const string RuleCountEntryId = "firewall.rules.enumeration";

    /// <summary>
    /// The policy after a save: the snapshot of the result, or a new read when the result has none. Null when the rules
    /// cannot be read. A failed read can also come back as a snapshot without rules, and that one must not replace a draft
    /// or say that a rule is gone.
    /// </summary>
    internal static async Task<SecurityPolicyFamilySnapshot?> ReadLatestAsync(
        ISecurityPolicyProvider provider,
        SecurityPolicyApplyResult? result)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (result is { RefreshedSnapshots.IsDefaultOrEmpty: false } && IsRuleListRead(result.RefreshedSnapshots[^1]))
        {
            return result.RefreshedSnapshots[^1];
        }

        try
        {
            SecurityPolicyFamilySnapshot latest = await provider.ReadAsync(
                new SecurityPolicyReadRequest(SecurityPolicyFamily.Firewall),
                CancellationToken.None);
            return IsRuleListRead(latest) ? latest : null;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            FirewallApplyDiagnostics.LogFailure("policy read after a save", error);
            return null;
        }
    }

    /// <summary>Says whether the rules of the policy could be listed.</summary>
    private static bool IsRuleListRead(SecurityPolicyFamilySnapshot snapshot) =>
        snapshot.Entries.Any(entry => entry.EntryId == RuleCountEntryId && entry.Status == SecurityPolicyEntryReadStatus.Read);
}
