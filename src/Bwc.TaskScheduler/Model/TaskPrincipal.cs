using System.Security.Principal;

namespace Bwc.TaskScheduler;

/// <summary>How the account of a task signs in, with the numbers of Windows.</summary>
public enum TaskLogonType
{
    Unknown = 0,
    Password = 1,
    S4U = 2,
    InteractiveToken = 3,
    Group = 4,
    ServiceAccount = 5,
    InteractiveTokenOrPassword = 6,
}

/// <summary>
/// The account under which a task runs. The account keeps the form that it has in the text: a name or a SID.
/// </summary>
public sealed class TaskPrincipal
{
    private static readonly WellKnownSidType[] ServiceAccounts =
        [WellKnownSidType.LocalSystemSid, WellKnownSidType.LocalServiceSid, WellKnownSidType.NetworkServiceSid];

    // The first part of the names that Windows gives its own accounts, also in the language of this computer.
    private static readonly Lazy<string[]> WindowsAuthorities = new(FindWindowsAuthorities);

    private readonly XmlPart _part;

    internal TaskPrincipal(XmlPart part) => _part = part;

    public string UserId => _part.Text("UserId");

    public string GroupId => _part.Text("GroupId");

    /// <summary>The logon type. When the text names none, it follows from the account, as in Windows.</summary>
    public TaskLogonType LogonType
    {
        get
        {
            if (GroupId.Length > 0)
            {
                return TaskLogonType.Group;
            }

            return _part.Text("LogonType") switch
            {
                "" => IsServiceAccount(UserId) ? TaskLogonType.ServiceAccount : TaskLogonType.InteractiveToken,
                "Password" => TaskLogonType.Password,
                "S4U" => TaskLogonType.S4U,
                "InteractiveToken" => TaskLogonType.InteractiveToken,
                "InteractiveTokenOrPassword" => TaskLogonType.InteractiveTokenOrPassword,
                _ => TaskLogonType.Unknown,
            };
        }
    }

    /// <summary>"Run with highest privileges".</summary>
    public bool IsHighestAvailable
    {
        get => _part.Text("RunLevel") == "HighestAvailable";
        set
        {
            if (IsHighestAvailable != value)
            {
                _part.SetText("RunLevel", value ? "HighestAvailable" : "LeastPrivilege");
            }
        }
    }

    /// <summary>Uses a user or a service account.</summary>
    public void SetUser(string userId, TaskLogonType logonType)
    {
        ArgumentNullException.ThrowIfNull(userId);
        if (logonType is TaskLogonType.Unknown or TaskLogonType.Group)
        {
            throw new ArgumentOutOfRangeException(nameof(logonType));
        }

        if (UserId == userId && LogonType == logonType)
        {
            return;
        }

        _part.SetText("GroupId", null);
        _part.SetText("UserId", userId);
        _part.SetText("LogonType", logonType == TaskLogonType.ServiceAccount ? null : logonType.ToString());
    }

    /// <summary>Uses a group: the task runs for each of its members who is logged on.</summary>
    public void SetGroup(string groupId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        if (GroupId == groupId)
        {
            return;
        }

        _part.SetText("UserId", null);
        _part.SetText("LogonType", null);
        _part.SetText("GroupId", groupId);
    }

    /// <summary>True for SYSTEM, LocalService and NetworkService, as a SID or by name.</summary>
    public static bool IsServiceAccount(string account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return !IsDomainName(account) && TaskAccounts.ToSid(account) is { } sid && ServiceAccounts.Any(sid.IsWellKnown);
    }

    // The search for an account of a domain can take long, and it is none of the three (view failure mode A1).
    private static bool IsDomainName(string account)
    {
        int end = account.IndexOf('\\');
        return end < 0 ? account.Contains('@') : !WindowsAuthorities.Value.Contains(account[..end], StringComparer.OrdinalIgnoreCase);
    }

    private static string[] FindWindowsAuthorities()
    {
        string system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Translate(typeof(NTAccount)).Value;
        return ["NT AUTHORITY", ".", Environment.MachineName, system[..Math.Max(0, system.IndexOf('\\'))]];
    }
}
