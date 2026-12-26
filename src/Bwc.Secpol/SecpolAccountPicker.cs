using System.Security.Principal;
using Bwc.SecurityPolicy;
using Bwc.UI.Dialogs;
#if BWC_E2E
using System.Collections.Immutable;
#endif

namespace Bwc.Secpol;

/// <summary>
/// Adds the accounts that the user picks in the dialog of Windows to the list of a sheet. User Rights Assignment and the
/// Security Options lists use it.
/// </summary>
internal static class SecpolAccountPicker
{
#if BWC_E2E
    internal const string UserRightsResultVariable = "BWC_E2E_SECPOL_USER_RIGHTS_PICKER_RESULT";
    internal const string SecurityOptionsResultVariable = "BWC_E2E_SECPOL_SECURITY_OPTIONS_PRINCIPAL_RESULT";
#endif

    private const uint ScopeTypeTargetComputer = 0x00000001;
    private const uint ScopeTypeUplevelJoinedDomain = 0x00000002;
    private const uint ScopeTypeDownlevelJoinedDomain = 0x00000004;
    private const uint ScopeTypeEnterpriseDomain = 0x00000008;
    private const uint ScopeTypeGlobalCatalog = 0x00000010;
    private const uint ScopeTypeExternalUplevelDomain = 0x00000020;
    private const uint ScopeTypeExternalDownlevelDomain = 0x00000040;
    private const uint ScopeTypeWorkgroup = 0x00000080;
    private const uint ScopeTypeUserEnteredUplevelScope = 0x00000100;
    private const uint ScopeTypeUserEnteredDownlevelScope = 0x00000200;
    private const uint ScopeFlagStartingScope = 0x00000001;
    private const uint ScopeFlagDefaultFilterUsers = 0x00000040;
    private const uint ScopeFlagDefaultFilterGroups = 0x00000080;
    private const uint ScopeFlagDefaultFilterServiceAccounts = 0x00000400;
    private const uint FilterUsers = 0x00000002;
    private const uint FilterBuiltInGroups = 0x00000004;
    private const uint FilterWellKnownPrincipals = 0x00000008;
    private const uint FilterUniversalSecurityGroups = 0x00000020;
    private const uint FilterGlobalSecurityGroups = 0x00000080;
    private const uint FilterDomainLocalSecurityGroups = 0x00000200;
    private const uint FilterServiceAccounts = 0x00001000;
    private const uint FilterDownlevelUsers = 0x80000001;
    private const uint FilterDownlevelLocalGroups = 0x80000002;
    private const uint FilterDownlevelGlobalGroups = 0x80000004;
    private const uint FilterDownlevelAllWellKnownSids = 0x80020000;

    /// <summary>
    /// Shows the dialog and adds what was picked. All of it or nothing: an account without a SID cannot be saved, and a
    /// part of the selection in the list would look like all of it.
    /// </summary>
    /// <param name="ownerHwnd">The window of the sheet, or zero when it is not open.</param>
    /// <param name="serviceAccounts">True to offer managed service accounts as well.</param>
    /// <param name="accounts">The list of the sheet.</param>
    /// <param name="status">What to tell the user.</param>
    /// <returns>The number of new accounts, or null when the user picked nothing that can be used.</returns>
    internal static int? PickAndAdd(
        nint ownerHwnd,
        bool serviceAccounts,
        List<SecurityPolicyPrincipal> accounts,
        out string status)
    {
        DirectoryObjectPickerResult result = Show(ownerHwnd, serviceAccounts);
        if (result.Outcome == DirectoryObjectPickerOutcome.Cancelled)
        {
            status = SecpolStrings.Get("AccountPickerCancelled");
            return null;
        }

        if (result.Outcome != DirectoryObjectPickerOutcome.Selected || result.Selections.IsDefaultOrEmpty)
        {
            status = SecpolStrings.Get("AccountPickerUnavailable");
            return null;
        }

        var picked = new List<SecurityPolicyPrincipal>();
        int duplicates = 0;
        foreach (DirectoryObjectPickerSelection selection in result.Selections)
        {
            string? sid = CanonicalSid(selection.ObjectSid);
            string? name = !string.IsNullOrWhiteSpace(selection.Upn) ? selection.Upn
                : !string.IsNullOrWhiteSpace(selection.Name) ? selection.Name
                : sid;
            if (sid is null)
            {
                status = SecpolStrings.Format("AccountPickerNoSidFormat", name ?? SecpolStrings.Get("Unknown"));
                return null;
            }

            if (accounts.Concat(picked).Any(account => SameSid(account.Sid, sid)))
            {
                duplicates++;
                continue;
            }

            picked.Add(new SecurityPolicyPrincipal(sid) { DisplayName = name });
        }

        accounts.AddRange(picked);
        status = SecpolStrings.Format("AccountPickerAddedFormat", picked.Count, duplicates);
        return picked.Count;
    }

    /// <summary>Compares two SIDs in their canonical form. A text that is not a SID is compared as it is.</summary>
    internal static bool SameSid(string left, string right) =>
        string.Equals(CanonicalSid(left) ?? left, CanonicalSid(right) ?? right, StringComparison.OrdinalIgnoreCase);

    private static string? CanonicalSid(string? sid)
    {
        if (string.IsNullOrWhiteSpace(sid))
        {
            return null;
        }

        try
        {
            return new SecurityIdentifier(sid).Value;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static DirectoryObjectPickerResult Show(nint ownerHwnd, bool serviceAccounts)
    {
        if (ownerHwnd == 0)
        {
            return new DirectoryObjectPickerResult(DirectoryObjectPickerOutcome.Unavailable, 0, null);
        }

#if BWC_E2E
        string? fixture = Environment.GetEnvironmentVariable(serviceAccounts ? UserRightsResultVariable : SecurityOptionsResultVariable);
        if (!string.IsNullOrWhiteSpace(fixture))
        {
            return ReadFixture(fixture);
        }
#endif
        return DirectoryObjectPicker.ShowMultiple(ownerHwnd, Scopes(serviceAccounts));
    }

    private static DirectoryObjectPickerScope[] Scopes(bool serviceAccounts)
    {
        uint uplevel = FilterUsers | FilterBuiltInGroups | FilterWellKnownPrincipals | FilterUniversalSecurityGroups |
            FilterGlobalSecurityGroups | FilterDomainLocalSecurityGroups | (serviceAccounts ? FilterServiceAccounts : 0);
        const uint downlevel = FilterDownlevelUsers | FilterDownlevelLocalGroups | FilterDownlevelGlobalGroups |
            FilterDownlevelAllWellKnownSids;

        // The default filter preselects the kinds of accounts, as the classic console does. Without it a typed group name
        // such as Administrators is "not found" until the user changes Object Types.
        uint defaultFilter = ScopeFlagDefaultFilterUsers | ScopeFlagDefaultFilterGroups |
            (serviceAccounts ? ScopeFlagDefaultFilterServiceAccounts : 0);
        return
        [
            new DirectoryObjectPickerScope(
                ScopeTypeTargetComputer,
                ScopeFlagStartingScope | defaultFilter,
                uplevel,
                uplevel,
                uplevel,
                downlevel),
            new DirectoryObjectPickerScope(
                ScopeTypeUplevelJoinedDomain | ScopeTypeEnterpriseDomain | ScopeTypeGlobalCatalog |
                    ScopeTypeExternalUplevelDomain | ScopeTypeUserEnteredUplevelScope,
                defaultFilter,
                uplevel,
                uplevel,
                uplevel,
                0),
            new DirectoryObjectPickerScope(
                ScopeTypeDownlevelJoinedDomain | ScopeTypeWorkgroup | ScopeTypeExternalDownlevelDomain |
                    ScopeTypeUserEnteredDownlevelScope,
                defaultFilter,
                0,
                0,
                0,
                downlevel),
        ];
    }

#if BWC_E2E
    /// <summary>
    /// Reads "cancel", one SID, or "selected|SID|name;SID|name". An empty SID stands for an account that Windows gave no
    /// SID for.
    /// </summary>
    private static DirectoryObjectPickerResult ReadFixture(string fixture)
    {
        const string prefix = "selected|";
        if (string.Equals(fixture, "cancel", StringComparison.OrdinalIgnoreCase))
        {
            return new DirectoryObjectPickerResult(DirectoryObjectPickerOutcome.Cancelled, 0, null);
        }

        string items = fixture.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? fixture[prefix.Length..] : $"{fixture}|{fixture}";
        ImmutableArray<DirectoryObjectPickerSelection> picked =
        [
            .. items.Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(item => item.Split('|', 2))
                .Select(parts => new DirectoryObjectPickerSelection(parts[^1], null, null, null, 0) { ObjectSid = parts[0] }),
        ];
        return picked.IsEmpty
            ? new DirectoryObjectPickerResult(DirectoryObjectPickerOutcome.Unavailable, 0, null)
            : new DirectoryObjectPickerResult(DirectoryObjectPickerOutcome.Selected, (uint)picked.Length, picked[0]) { Selections = picked };
    }
#endif
}
