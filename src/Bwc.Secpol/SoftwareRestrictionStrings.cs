using System.Globalization;
using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.SoftwareRestriction;
using Bwc.UI;

namespace Bwc.Secpol;

internal static class SoftwareRestrictionStrings
{
    private const string ResourceMap = "Bwc.Secpol/Resources";

    public static string Get(string key) => ResourceStrings.GetOrKey(ResourceMap, "SoftwareRestriction/" + key, "Software Restriction Policies", Log.Warn);

    public static string Format(string key, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), arguments);

    public static string GetDisplayName(string entryId, SecurityPolicyEntrySnapshot? entry)
    {
        if (entry?.Configured.Value is SoftwareRestrictionPolicyRuleValue rule)
        {
            if (!string.IsNullOrWhiteSpace(rule.Description)) return rule.Description;
            return rule.Kind switch
            {
                SoftwareRestrictionRuleKind.Path => Format("PathRuleFallback", rule.RuleGuid.ToString("N")[..8]),
                SoftwareRestrictionRuleKind.Hash => Format("HashRuleFallback", rule.RuleGuid.ToString("N")[..8]),
                SoftwareRestrictionRuleKind.Zone => Format("ZoneRuleFallback", rule.RuleGuid.ToString("N")[..8]),
                SoftwareRestrictionRuleKind.Certificate => Format("CertificateRuleFallback", rule.CertificateStore, rule.CertificateThumbprint[..Math.Min(8, rule.CertificateThumbprint.Length)]),
                _ => Get("UnsupportedRule"),
            };
        }

        return entryId switch
        {
            SoftwareRestrictionPolicyProvider.DefaultLevelEntryId => Get("DefaultLevel"),
            SoftwareRestrictionPolicyProvider.LevelsEntryId => Get("AvailableLevels"),
            SoftwareRestrictionPolicyProvider.TransparentEnforcementEntryId => Get("TransparentEnforcement"),
            SoftwareRestrictionPolicyProvider.PolicyScopeEntryId => Get("PolicyScope"),
            SoftwareRestrictionPolicyProvider.AuthenticodeEntryId => Get("AuthenticodeEnabled"),
            SoftwareRestrictionPolicyProvider.DesignatedFileTypesEntryId => Get("DesignatedFileTypes"),
            SoftwareRestrictionPolicyProvider.EvaluateUserScopeEntryId => Get("EvaluateUserScope"),
            SoftwareRestrictionPolicyProvider.ScopeFlagsEntryId => Get("ScopeFlags"),
            SoftwareRestrictionPolicyProvider.DefaultLevelFlagsEntryId => Get("DefaultLevelFlags"),
            _ => Get("UnsupportedRule"),
        };
    }

    public static string GetValueDisplayName(string entryId, SecurityPolicyValue value) =>
        SoftwareRestrictionPolicyProvider.GetValueDisplayName(entryId, value);
}
