namespace Bwc.Scm;

using Bwc.Scm.Native;

/// <summary>Questions about the account of a service that need Windows to resolve its name.</summary>
public static class ServiceAccounts
{
    /// <summary>
    /// Whether a service with this account needs its own "Log on as a service" right on the local computer.
    /// LocalSystem, LocalService, NetworkService and virtual accounts do not, in any spelling or language.
    /// A name that Windows cannot resolve needs it, so that the grant shows why.
    /// </summary>
    public static bool NeedsLogonRight(string accountName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountName);
        return ScmAccountNames.NeedsLogonRight(
            accountName,
            Environment.MachineName,
            static name => ScmAccountNames.FindSid(name, systemName: null));
    }
}
