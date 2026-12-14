using System.Globalization;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.AppLocker;
using Bwc.SecurityPolicy.SecurityOptions;
using Bwc.SecurityPolicy.SoftwareRestriction;

namespace Bwc.Secpol;

internal static class SecpolValueFormatter
{
    public static string Configured(
        SecurityPolicyConfiguredValue configured,
        SecurityPolicyFamily? family = null,
        string? entryId = null) => configured.Status switch
    {
        SecurityPolicyConfiguredValueStatus.Configured when configured.Value is { } value => Value(value, family, entryId),
        SecurityPolicyConfiguredValueStatus.NotConfigured when family is SecurityPolicyFamily.AccountPassword or SecurityPolicyFamily.AccountLockout or
            SecurityPolicyFamily.BasicAudit or SecurityPolicyFamily.UserRights or SecurityPolicyFamily.SecurityOptions or
            SecurityPolicyFamily.AdvancedAudit or SecurityPolicyFamily.GlobalObjectAccessAudit or SecurityPolicyFamily.AppLocker or
            SecurityPolicyFamily.SoftwareRestriction =>
            SecpolStrings.Get("NoLocalGpoOverride"),
        SecurityPolicyConfiguredValueStatus.NotConfigured => SecpolStrings.Get("NotConfigured"),
        SecurityPolicyConfiguredValueStatus.Unknown => SecpolStrings.Get("Unknown"),
        SecurityPolicyConfiguredValueStatus.Denied => SecpolStrings.Get("AccessDenied"),
        SecurityPolicyConfiguredValueStatus.NotApplicable => SecpolStrings.Get("NotApplicable"),
        _ => SecpolStrings.Get("Unknown"),
    };

    public static string Effective(
        SecurityPolicyEffectiveValue effective,
        SecurityPolicyFamily? family = null,
        string? entryId = null) => effective.Availability switch
    {
        SecurityPolicyEffectiveValueAvailability.Available when effective.Value is { } value => Value(value, family, entryId),
        SecurityPolicyEffectiveValueAvailability.Unknown => SecpolStrings.Get("Unknown"),
        SecurityPolicyEffectiveValueAvailability.Denied => SecpolStrings.Get("AccessDenied"),
        SecurityPolicyEffectiveValueAvailability.NotApplicable => SecpolStrings.Get("NotApplicable"),
        _ => SecpolStrings.Get("Unknown"),
    };

    public static string Value(
        SecurityPolicyValue value,
        SecurityPolicyFamily? family = null,
        string? entryId = null)
    {
        string result = value switch
        {
            SecurityPolicyBooleanValue boolean => SecpolStrings.Get(boolean.Value ? "True" : "False"),
            SecurityPolicyIntegerValue integer when IsSecurityOptions(family, entryId) => SecurityOptionsInteger(entryId!, integer.Value),
            SecurityPolicyIntegerValue integer => integer.Value.ToString(CultureInfo.CurrentCulture),
            SecurityPolicyDurationValue duration => duration.Value.ToString("g", CultureInfo.CurrentCulture),
            SecurityPolicyIndefiniteDurationValue => IndefiniteDurationLabel(family, entryId),
            SecurityPolicyStringValue text => text.Value,
            SecurityPolicyEnumValue choice when IsSecurityOptions(family, entryId) => SecurityOptionsChoice(entryId!, choice.ValueId),
            SecurityPolicyEnumValue choice when family == SecurityPolicyFamily.SoftwareRestriction && entryId is not null =>
                SoftwareRestrictionStrings.GetValueDisplayName(entryId, choice),
            SecurityPolicyEnumValue choice when family == SecurityPolicyFamily.AppLocker => AppLockerEnforcement(choice.ValueId),
            SecurityPolicyEnumValue choice => EnumValue(choice.ValueId),
            SecurityPolicyStringListValue { Values.IsEmpty: true } => SecpolStrings.Get("EmptyList"),
            SecurityPolicyStringListValue strings => string.Join(", ", strings.Values),
            SecurityPolicyCertificateReferenceListValue { Certificates.IsEmpty: true } => SecpolStrings.Get("EmptyList"),
            SecurityPolicyCertificateReferenceListValue certificates => string.Join(", ", certificates.Certificates.Select(certificate =>
                certificate.DisplayName ?? certificate.CertificateId)),
            AppLockerRulePolicyValue rule when family == SecurityPolicyFamily.AppLocker => FormatAppLockerRule(rule),
            SoftwareRestrictionPolicyRuleValue rule when family == SecurityPolicyFamily.SoftwareRestriction && entryId is not null =>
                SoftwareRestrictionStrings.GetValueDisplayName(entryId, rule),
            AppLockerRulePresenceValue presence when family == SecurityPolicyFamily.AppLocker =>
                AppLockerStrings.Get(presence.Present ? "RuleEffectivePresent" : "RuleEffectiveAbsent"),
            SecurityPolicyPrincipalListValue { Principals.IsEmpty: true } => SecpolStrings.Get("UserRightsNoPrincipals"),
            SecurityPolicyPrincipalListValue principals => string.Join(", ", principals.Principals.Select(principal =>
                PrincipalLabel(principal, principals.Principals))),
            SecurityPolicyRuleReferenceValue rule => rule.RuleId,
            SecurityPolicyCertificateReferenceValue certificate => $"{certificate.StoreId}: {certificate.CertificateId}",
            _ => SecpolStrings.Get("Unknown"),
        };

        return IsSecurityOptions(family, entryId) ? AppendSecurityOptionsUnit(entryId!, value, result) : result;
    }

    private static bool IsSecurityOptions(SecurityPolicyFamily? family, string? entryId) =>
        family == SecurityPolicyFamily.SecurityOptions && !string.IsNullOrWhiteSpace(entryId) &&
        SecurityOptionsPolicyProvider.IsPolicyEntry(entryId);

    private static string IndefiniteDurationLabel(SecurityPolicyFamily? family, string? entryId) =>
        family == SecurityPolicyFamily.AccountLockout && string.Equals(entryId, "lockout.duration", StringComparison.Ordinal)
            ? SecpolStrings.Get("LockoutIndefiniteDuration")
            : SecpolStrings.Get("Forever");

    private static string SecurityOptionsChoice(string entryId, string valueId)
    {
        SecurityOptionsSetting setting = SecurityOptionsPolicyProvider.GetSetting(entryId);
        SecurityOptionsChoice? choice = setting.Choices.FirstOrDefault(item =>
            string.Equals(item.Value, valueId, StringComparison.Ordinal));
        return choice is null ? valueId : SecurityOptionsStrings.Get(choice.ResourceKey);
    }

    private static string SecurityOptionsInteger(string entryId, long value)
    {
        SecurityOptionsSetting setting = SecurityOptionsPolicyProvider.GetSetting(entryId);
        if (setting.EditorKind != SecurityOptionsEditorKind.Flags || value < 0 || value > uint.MaxValue)
        {
            return value.ToString(CultureInfo.CurrentCulture);
        }

        uint raw = (uint)value;
        uint recognized = 0;
        var names = new List<string>();
        foreach (SecurityOptionsFlag flag in setting.Flags)
        {
            if ((raw & flag.Mask) == flag.Mask)
            {
                names.Add(SecurityOptionsStrings.Get(flag.ResourceKey));
                recognized |= flag.Mask;
            }
        }

        uint unrecognized = raw & ~recognized;
        if (unrecognized != 0 || names.Count == 0)
        {
            names.Add($"0x{(names.Count == 0 ? raw : unrecognized):X8}");
        }

        return string.Join(", ", names);
    }

    private static string AppendSecurityOptionsUnit(string entryId, SecurityPolicyValue value, string formatted)
    {
        if (value is not SecurityPolicyIntegerValue ||
            string.IsNullOrWhiteSpace(formatted) ||
            !long.TryParse(formatted, NumberStyles.Integer, CultureInfo.CurrentCulture, out _))
        {
            return formatted;
        }

        SecurityOptionsSetting setting = SecurityOptionsPolicyProvider.GetSetting(entryId);
        string? unit = setting.DisplayUnitResourceKey is { Length: > 0 } resourceKey
            ? SecurityOptionsStrings.Get(resourceKey)
            : setting.DisplayUnit;
        return string.IsNullOrWhiteSpace(unit) ? formatted : $"{formatted} {unit}";
    }

    public static string PrincipalLabel(
        SecurityPolicyPrincipal principal,
        IEnumerable<SecurityPolicyPrincipal> allPrincipals)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(allPrincipals);
        string label = principal.DisplayName ?? principal.UnresolvedName ?? principal.Sid;
        bool hasCollision = allPrincipals.Count(candidate =>
            string.Equals(candidate.DisplayName ?? candidate.UnresolvedName ?? candidate.Sid, label, StringComparison.OrdinalIgnoreCase)) > 1;
        return hasCollision && !string.IsNullOrWhiteSpace(principal.Sid)
            ? $"{label} ({principal.Sid})"
            : label;
    }

    private static string EnumValue(string valueId) => valueId.ToLowerInvariant() switch
    {
        "allow" => SecpolStrings.Get("Allow"),
        "block" => SecpolStrings.Get("Block"),
        "inbound" => SecpolStrings.Get("Inbound"),
        "outbound" => SecpolStrings.Get("Outbound"),
        "none" => SecpolStrings.Get("AuditNone"),
        "unchanged" => SecpolStrings.Get("AuditUnchanged"),
        "success" => SecpolStrings.Get("AuditSuccess"),
        "failure" => SecpolStrings.Get("AuditFailure"),
        "both" => SecpolStrings.Get("AuditBoth"),
        "success-and-failure" => SecpolStrings.Get("AuditSuccessAndFailure"),
        "request" => SecpolStrings.Get("Request"),
        "require" => SecpolStrings.Get("Require"),
        _ => valueId,
    };

    private static string AppLockerEnforcement(string valueId) => valueId switch
    {
        "not-configured" => AppLockerStrings.Get("EnforcementNotConfigured"),
        "enforced" => AppLockerStrings.Get("EnforcementEnforced"),
        "audit-only" => AppLockerStrings.Get("EnforcementAuditOnly"),
        _ => valueId,
    };

    private static string FormatAppLockerRule(AppLockerRulePolicyValue rule)
    {
        string action = AppLockerStrings.Get(rule.Action == AppLockerRuleAction.Allow ? "RuleActionAllow" : "RuleActionDeny");
        string condition = AppLockerCondition(rule.Conditions[0]);
        string exceptions = rule.Exceptions.IsDefaultOrEmpty
            ? string.Empty
            : AppLockerStrings.Format("RuleExceptionSummaryFormat", string.Join("; ", rule.Exceptions.Select(AppLockerCondition)));
        return AppLockerStrings.Format("RuleConfiguredSummaryFormat", action, condition, exceptions);
    }

    private static string AppLockerCondition(AppLockerRuleCondition condition) => condition switch
    {
        AppLockerPathCondition path => AppLockerStrings.Format("RulePathSummaryFormat", path.Path),
        AppLockerPublisherCondition publisher => AppLockerStrings.Format(
            "RulePublisherSummaryFormat",
            publisher.PublisherName,
            publisher.ProductName,
            publisher.BinaryName),
        AppLockerHashCondition hash => AppLockerStrings.Format("RuleHashSummaryFormat", hash.Algorithm, hash.Data),
        _ => SecpolStrings.Get("Unsupported"),
    };

    public static string EntryStatus(SecurityPolicyEntryReadStatus status) => status switch
    {
        SecurityPolicyEntryReadStatus.Read => SecpolStrings.Get("Read"),
        SecurityPolicyEntryReadStatus.Unknown => SecpolStrings.Get("Unknown"),
        SecurityPolicyEntryReadStatus.Unsupported => SecpolStrings.Get("Unsupported"),
        SecurityPolicyEntryReadStatus.Denied => SecpolStrings.Get("AccessDenied"),
        SecurityPolicyEntryReadStatus.Failed => SecpolStrings.Get("Failed"),
        _ => SecpolStrings.Get("Unknown"),
    };
}
