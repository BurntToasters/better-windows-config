namespace Bwc.Scm.Native;

/// <summary>Account-name spellings that the SID lookup needs, kept apart from the SCM writer.</summary>
internal static class ScmAccountNames
{
    /// <summary>
    /// LookupAccountNameW does not accept the ".\" local prefix, so it is replaced with the machine name
    /// for the lookup only. The name written to a service keeps the spelling the user typed.
    /// </summary>
    internal static string ResolveLookupName(string accountName, string machineName) =>
        accountName.StartsWith(@".\", StringComparison.Ordinal)
            ? machineName + accountName[1..]
            : accountName;
}
