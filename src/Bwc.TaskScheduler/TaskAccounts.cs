using System.Security.Principal;
using Bwc.TaskScheduler.Native;

namespace Bwc.TaskScheduler;

/// <summary>Accounts as a name or as a SID. Windows stores the SID for a name that it was given.</summary>
public static class TaskAccounts
{
    /// <summary>The SID behind a name or the text of a SID, or null when this computer does not know the name.</summary>
    public static SecurityIdentifier? ToSid(string account)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (string.IsNullOrWhiteSpace(account))
        {
            return null;
        }

        try
        {
            return account.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)
                ? new SecurityIdentifier(account)
                : (SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier));
        }
        catch (Exception error) when (error is IdentityNotMappedException or ArgumentException or SystemException)
        {
            return null;
        }
    }

    /// <summary>
    /// True when a task with this account runs for the members of a group. SYSTEM and the other two service accounts are
    /// well-known groups for Windows, but a task runs as one of them.
    /// </summary>
    public static bool IsGroup(SecurityIdentifier account)
    {
        ArgumentNullException.ThrowIfNull(account);
        byte[] bytes = new byte[account.BinaryLength];
        account.GetBinaryForm(bytes, 0);
        return !TaskPrincipal.IsServiceAccount(account.Value)
            && AccountInterop.KindOf(bytes) is AccountInterop.Group or AccountInterop.Alias or AccountInterop.WellKnownGroup;
    }

    public static bool IsSame(string first, string second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase) || (ToSid(first) is { } sid && sid == ToSid(second));
}
