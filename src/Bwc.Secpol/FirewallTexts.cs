using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.Firewall;

namespace Bwc.Secpol;

/// <summary>The texts about firewall profiles and rules that the pages, the wizard and the rule properties share.</summary>
internal static class FirewallTexts
{
    private const int MaximumItemLength = 60;

    /// <summary>The name of a profile value. Throws <see cref="KeyNotFoundException"/> for any other entry.</summary>
    internal static string ProfileValueName(string entryId) => SecpolStrings.Get(entryId switch
    {
        "firewall.profile.domain.enabled" => "FirewallDomainProfileEnabled",
        "firewall.profile.domain.default-inbound-action" => "FirewallDomainProfileInboundAction",
        "firewall.profile.domain.default-outbound-action" => "FirewallDomainProfileOutboundAction",
        "firewall.profile.private.enabled" => "FirewallPrivateProfileEnabled",
        "firewall.profile.private.default-inbound-action" => "FirewallPrivateProfileInboundAction",
        "firewall.profile.private.default-outbound-action" => "FirewallPrivateProfileOutboundAction",
        "firewall.profile.public.enabled" => "FirewallPublicProfileEnabled",
        "firewall.profile.public.default-inbound-action" => "FirewallPublicProfileInboundAction",
        "firewall.profile.public.default-outbound-action" => "FirewallPublicProfileOutboundAction",
        _ => throw new KeyNotFoundException($"No profile value has the id '{entryId}'."),
    });

    /// <summary>Names the field and the refused part of its value, and says what the field takes.</summary>
    internal static string Describe(FirewallRuleProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        string label = FieldLabel(problem.Field);
        string help = SecpolStrings.Get(HelpKey(problem));

        // Interface types are typed as words and checked as a number, so their item is not what the user sees.
        return string.IsNullOrWhiteSpace(problem.Item) || problem.Field == "interface-types"
            ? SecpolStrings.Format("FirewallRuleProblemFormat", label, help)
            : SecpolStrings.Format("FirewallRuleProblemItemFormat", label, OneLine(problem.Item), help);
    }

    /// <summary>
    /// Says what happened to a save that is not complete and verified. A null result is a save that ended with an error of
    /// the program, so nobody knows how far it got.
    /// </summary>
    internal static string DescribeOutcome(SecurityPolicyApplyResult? result)
    {
        if (result is null)
        {
            return SecpolStrings.Get("FirewallRuleNotSavedStatus");
        }

        if (FirewallPolicyProvider.IsSavedButNotRefreshed(result))
        {
            return SecpolStrings.Get("FirewallRuleSavedNotRefreshedStatus");
        }

        string text = SecpolStrings.Get(result.Status switch
        {
            SecurityPolicyApplyStatus.ValidationRefused => "FirewallRuleRefusedStatus",
            SecurityPolicyApplyStatus.StaleRevision => "FirewallRuleStaleStatus",
            SecurityPolicyApplyStatus.Cancelled => "FirewallRuleApplyCancelledStatus",
            SecurityPolicyApplyStatus.AccessDenied when !result.Wrote => "SaveAccessDeniedStatus",
            _ when !result.Wrote => "FirewallRuleNotSavedStatus",
            _ when result.RefreshedSnapshots.IsDefaultOrEmpty => "FirewallRuleReadbackFailedStatus",
            _ => "FirewallRuleNotVerifiedStatus",
        });

        // The codes of the program itself are names for the log. Only a number of Windows helps a user.
        return result.Error?.NativeErrorCode is { Kind: not SecurityPolicyNativeErrorKind.Provider } code
            ? SecpolStrings.Format("FirewallRuleErrorCodeFormat", text, code.Code)
            : text;
    }

    private static string FieldLabel(string field) => SecpolStrings.Get(field switch
    {
        "display-name" => "FirewallRuleDisplayNameLabel",
        "description" => "FirewallRuleDescriptionLabel",
        "direction" => "DirectionColumn",
        "action" => "FirewallRuleActionLabel",
        "protocol" => "FirewallRuleProtocolLabel",
        "local-ports" => "FirewallRuleLocalPortsLabel",
        "remote-ports" => "FirewallRuleRemotePortsLabel",
        "local-addresses" => "FirewallRuleLocalAddressesLabel",
        "remote-addresses" => "FirewallRuleRemoteAddressesLabel",
        "program" => "FirewallRuleProgramLabel",
        "service" => "FirewallRuleServiceLabel",
        "profiles" => "FirewallRuleProfilesLabel",
        "interfaces" => "FirewallRuleInterfacesLabel",
        "interface-types" => "FirewallRuleInterfaceTypesLabel",
        "authentication" => "FirewallRuleAuthenticationLabel",
        "encryption" => "FirewallRuleEncryptionLabel",
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, "The field is not shown on a firewall page."),
    });

    private static string HelpKey(FirewallRuleProblem problem) => problem switch
    {
        { Kind: FirewallRuleProblemKind.Conflict, Item: { } item } when item.Equals("Any", StringComparison.OrdinalIgnoreCase) =>
            "FirewallRuleHelpAnyAlone",
        { Kind: FirewallRuleProblemKind.Conflict } => "FirewallRuleHelpPortConflict",
        { Kind: FirewallRuleProblemKind.Missing, Field: "display-name" } => "FirewallWizardNameRequired",
        _ => problem.Field switch
        {
            "display-name" => "FirewallRuleHelpName",
            "description" => "FirewallRuleHelpDescription",
            "action" => "FirewallWizardActionRequired",
            "protocol" => "FirewallRuleHelpProtocol",
            "local-ports" => "FirewallRuleHelpLocalPorts",
            "remote-ports" => "FirewallRuleHelpRemotePorts",
            "local-addresses" => "FirewallRuleHelpLocalAddresses",
            "remote-addresses" => "FirewallRuleHelpRemoteAddresses",
            "program" => "FirewallRuleHelpProgram",
            "service" => "FirewallRuleHelpService",
            "profiles" => "FirewallRuleHelpProfiles",
            "interface-types" => "FirewallRuleHelpInterfaceTypes",
            _ => "FirewallRuleHelpOther",
        },
    };

    /// <summary>A refused text can be long or have line breaks. The status has room for a short part of it.</summary>
    private static string OneLine(string text)
    {
        string line = string.Concat(text.Select(ch => char.IsControl(ch) ? ' ' : ch)).Trim();
        return line.Length <= MaximumItemLength ? line : string.Concat(line.AsSpan(0, MaximumItemLength), "...");
    }
}
