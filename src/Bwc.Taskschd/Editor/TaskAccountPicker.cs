using System.Security.Principal;
using Bwc.TaskScheduler;
using Bwc.UI.Dialogs;

namespace Bwc.Taskschd.Editor;

/// <summary>An account that the user chose, with its name for the definition.</summary>
internal sealed record PickedAccount(string Name, SecurityIdentifier Sid, bool IsGroup);

/// <summary>Chooses one account in the dialog of Windows: a user for a trigger, or also a group for a task.</summary>
internal static class TaskAccountPicker
{
#if BWC_E2E
    internal const string ResultVariable = "BWC_E2E_TASKSCHD_ACCOUNT";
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
    private const uint FilterUsers = 0x00000002;
    private const uint FilterBuiltInGroups = 0x00000004;
    private const uint FilterWellKnownPrincipals = 0x00000008;
    private const uint FilterUniversalSecurityGroups = 0x00000020;
    private const uint FilterGlobalSecurityGroups = 0x00000080;
    private const uint FilterDomainLocalSecurityGroups = 0x00000200;
    private const uint FilterDownlevelUsers = 0x80000001;
    private const uint FilterDownlevelLocalGroups = 0x80000002;
    private const uint FilterDownlevelGlobalGroups = 0x80000004;
    private const uint FilterDownlevelAllWellKnownSids = 0x80020000;

    /// <summary>
    /// The chosen account, or null after Cancel. The problem says why a choice cannot be used, for example an account
    /// without a SID.
    /// </summary>
    internal static PickedAccount? Pick(nint owner, bool withGroups, out string? problem)
    {
        problem = null;
#if BWC_E2E
        if (Environment.GetEnvironmentVariable(ResultVariable) is { Length: > 0 } name)
        {
            PickedAccount? fixture = TaskAccounts.ToSid(name) is { } known ? new PickedAccount(name, known, TaskAccounts.IsGroup(known)) : null;
            problem = fixture is null ? EditProblem.From("AccountUnknown", null, name).Text : null;
            return fixture;
        }
#endif
        DirectoryObjectPickerResult result = DirectoryObjectPicker.ShowMultiple(owner, Scopes(withGroups));
        if (result.Outcome == DirectoryObjectPickerOutcome.Cancelled)
        {
            return null;
        }

        if (result.Outcome != DirectoryObjectPickerOutcome.Selected || result.Selections.IsDefaultOrEmpty)
        {
            problem = TaskschdStrings.Editor("AccountPickerFailed");
            return null;
        }

        if (result.Selections is not [{ } selection])
        {
            problem = TaskschdStrings.Editor("AccountPickerOne");
            return null;
        }

        if (selection.ObjectSid is not { Length: > 0 } text || TaskAccounts.ToSid(text) is not { } sid)
        {
            problem = EditProblem.From("AccountUnknown", null, selection.Name ?? string.Empty).Text;
            return null;
        }

        return new PickedAccount(NameOf(sid), sid, TaskAccounts.IsGroup(sid));
    }

    /// <summary>The name with its domain or computer, or the SID when it has no name here.</summary>
    internal static string NameOf(SecurityIdentifier sid)
    {
        try
        {
            return ((NTAccount)sid.Translate(typeof(NTAccount))).Value;
        }
        catch (Exception error) when (error is IdentityNotMappedException or SystemException)
        {
            return sid.Value;
        }
    }

    private static DirectoryObjectPickerScope[] Scopes(bool withGroups)
    {
        uint flags = ScopeFlagDefaultFilterUsers | (withGroups ? ScopeFlagDefaultFilterGroups : 0);
        uint uplevel = FilterUsers | (withGroups
            ? FilterBuiltInGroups | FilterWellKnownPrincipals | FilterUniversalSecurityGroups | FilterGlobalSecurityGroups | FilterDomainLocalSecurityGroups
            : 0);
        uint downlevel = FilterDownlevelUsers | (withGroups ? FilterDownlevelLocalGroups | FilterDownlevelGlobalGroups | FilterDownlevelAllWellKnownSids : 0);
        const uint DomainScopes = ScopeTypeUplevelJoinedDomain | ScopeTypeEnterpriseDomain | ScopeTypeGlobalCatalog
            | ScopeTypeExternalUplevelDomain | ScopeTypeUserEnteredUplevelScope;
        const uint OldDomainScopes = ScopeTypeDownlevelJoinedDomain | ScopeTypeWorkgroup | ScopeTypeExternalDownlevelDomain
            | ScopeTypeUserEnteredDownlevelScope;
        return
        [
            new(ScopeTypeTargetComputer, flags | ScopeFlagStartingScope, uplevel, uplevel, uplevel, downlevel),
            new(DomainScopes, flags, uplevel, uplevel, uplevel, 0),
            new(OldDomainScopes, flags, 0, 0, 0, downlevel),
        ];
    }
}
