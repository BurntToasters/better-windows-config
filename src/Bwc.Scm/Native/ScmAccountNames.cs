using System.Runtime.InteropServices;
using System.Security.Principal;

namespace Bwc.Scm.Native;

/// <summary>Account-name spellings and the SID behind them, kept apart from the SCM writer.</summary>
internal static class ScmAccountNames
{
    private const int ErrorInvalidData = 13;
    private const int ErrorInsufficientBuffer = 122;
    private const string LocalSystemSid = "S-1-5-18";

    /// <summary>
    /// LookupAccountNameW does not accept the ".\" local prefix, so it is replaced with the machine name
    /// for the lookup only. The name written to a service keeps the spelling the user typed. Without a
    /// machine name the prefix is dropped, and the asked computer looks at its own accounts first.
    /// </summary>
    internal static string ResolveLookupName(string accountName, string? machineName)
    {
        if (!accountName.StartsWith(@".\", StringComparison.Ordinal))
        {
            return accountName;
        }

        return machineName is null ? accountName[2..] : machineName + accountName[1..];
    }

    /// <summary>
    /// Windows stores an account of the computer itself as ".\name", so the stored text can differ from the
    /// requested one. The SID decides then. A name without a SID is never the same account as another name.
    /// </summary>
    internal static bool IsSameAccount(
        string requested,
        string stored,
        string? machineName,
        Func<string, string?> findSid)
    {
        string requestedName = ResolveLookupName(requested, machineName);
        string storedName = ResolveLookupName(stored, machineName);
        if (requestedName.Equals(storedName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string? sid = FindAccountSid(requestedName, machineName, findSid);
        return sid is not null && sid == FindAccountSid(storedName, machineName, findSid);
    }

    /// <summary>See ServiceAccounts.NeedsLogonRight.</summary>
    internal static bool NeedsLogonRight(string accountName, string machineName, Func<string, string?> findSid)
    {
        if (accountName.StartsWith(@"NT SERVICE\", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string? sid = FindAccountSid(ResolveLookupName(accountName, machineName), machineName, findSid);
        return sid is not (LocalSystemSid or "S-1-5-19" or "S-1-5-20")
            && sid?.StartsWith("S-1-5-80-", StringComparison.Ordinal) != true;
    }

    /// <summary>Null when the computer does not know the name.</summary>
    internal static string? FindSid(string lookupName, string? systemName)
    {
        try
        {
            return new SecurityIdentifier(LookUpSid(lookupName, systemName), 0).Value;
        }
        catch (ScmException)
        {
            return null;
        }
    }

    internal static byte[] LookUpSid(string lookupName, string? systemName)
    {
        uint sidBytes = 0;
        uint domainCharacters = 0;
        bool succeeded = ScmNativeMethods.LookupAccountNameW(
            systemName,
            lookupName,
            null,
            ref sidBytes,
            null,
            ref domainCharacters,
            out _);
        int error = succeeded ? 0 : Marshal.GetLastWin32Error();
        if (error != ErrorInsufficientBuffer || sidBytes == 0 || sidBytes > SecurityIdentifier.MaxBinaryLength)
        {
            throw new ScmException("LookupAccountName", error is 0 or ErrorInsufficientBuffer ? ErrorInvalidData : error);
        }

        byte[] sid = new byte[sidBytes];
        char[] domain = new char[Math.Max(domainCharacters, 1)];
        if (!ScmNativeMethods.LookupAccountNameW(
            systemName,
            lookupName,
            sid,
            ref sidBytes,
            domain,
            ref domainCharacters,
            out _))
        {
            throw new ScmException("LookupAccountName", Marshal.GetLastWin32Error());
        }

        return sid;
    }

    // Windows uses the name LocalSystem only for services, so it has no SID to look up.
    private static string? FindAccountSid(string lookupName, string? machineName, Func<string, string?> findSid) =>
        lookupName.Equals("LocalSystem", StringComparison.OrdinalIgnoreCase)
        || lookupName.Equals(machineName + @"\LocalSystem", StringComparison.OrdinalIgnoreCase)
            ? LocalSystemSid
            : findSid(lookupName);
}
