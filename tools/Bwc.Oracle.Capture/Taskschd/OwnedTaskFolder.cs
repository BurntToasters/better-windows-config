using System.Globalization;
using System.Text.RegularExpressions;

namespace Bwc.Oracle.Capture.Taskschd;

/// The only place of the oracle that writes to the Task Scheduler. Every write takes a path relative to the folder of this
/// run, so no caller can name another task (docs/failure-modes/oracle-taskschd.md, TP-1 to TP-5).
internal sealed partial class OwnedTaskFolder : IDisposable
{
    internal const int CreateOrUpdate = 6;
    internal const int LogonNone = 0;
    internal const int LogonPassword = 1;
    internal const int LogonS4U = 2;
    internal const int LogonInteractive = 3;
    internal const int LogonGroup = 4;
    internal const int LogonService = 5;
    private const string Prefix = "BwcOracle-";
    private const string StampFormat = "yyyyMMdd'T'HHmmss'Z'";
    private static readonly TimeSpan StaleAge = TimeSpan.FromHours(1);
    private static readonly TimeSpan StopLimit = TimeSpan.FromSeconds(10);

    private OwnedTaskFolder(dynamic service, string runId)
    {
        Service = service;
        RunId = runId;
    }

    internal dynamic Service { get; }

    internal string RunId { get; }

    internal string Path => @"\" + Prefix + RunId;

    internal static dynamic Connect()
    {
        Type type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("the Task Scheduler interface is not registered");
        dynamic service = Activator.CreateInstance(type)!;
        service.Connect();
        return service;
    }

    internal static OwnedTaskFolder Create(Action<string> log)
    {
        dynamic service = Connect();
        DeleteStale(service, log);
        string runId = DateTime.UtcNow.ToString(StampFormat, CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8];
        var owned = new OwnedTaskFolder(service, runId);
        service.GetFolder(@"\").CreateFolder(owned.Path, null);
        return owned;
    }

    internal string Full(string relative)
    {
        if (string.IsNullOrEmpty(relative) || relative.StartsWith('\\') || relative.Split('\\').Any(part => part is "." or ".."))
        {
            throw new InvalidOperationException("a probe path must be relative to the folder of the run");
        }
        return Path + @"\" + relative;
    }

    internal void CreateFolder(string relative) => Service.GetFolder(@"\").CreateFolder(Full(relative), null);

    internal void DeleteFolder(string relative) => Service.GetFolder(@"\").DeleteFolder(Full(relative), 0);

    internal dynamic RegisterXml(string relative, string xml, int logon, string? user = null, string? sddl = null, int flags = CreateOrUpdate) =>
        Service.GetFolder(@"\").RegisterTask(Full(relative), xml, flags, user, null, logon, sddl);

    internal dynamic RegisterDefinition(string relative, dynamic definition, int logon, string? user = null, string? sddl = null, int flags = CreateOrUpdate) =>
        Service.GetFolder(@"\").RegisterTaskDefinition(Full(relative), definition, flags, user, null, logon, sddl);

    internal dynamic Get(string relative) => Service.GetFolder(@"\").GetTask(Full(relative));

    internal void SetEnabled(string relative, bool enabled) => Get(relative).Enabled = enabled;

    internal void SetSecurity(string relative, string sddl) => Get(relative).SetSecurityDescriptor(sddl, 0);

    internal dynamic Run(string relative) => Get(relative).Run(null);

    internal void Stop(string relative) => Get(relative).Stop(0);

    internal void Delete(string relative) => Service.GetFolder(@"\").DeleteTask(Full(relative), 0);

    internal bool Exists(string relative)
    {
        try
        {
            _ = Get(relative);
            return true;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    /// Definition text after one load by Windows, which adds defaults and fixes the order (TP-10).
    internal string Canonical(string xml)
    {
        dynamic definition = Service.NewTask(0);
        definition.XmlText = xml;
        return (string)definition.XmlText;
    }

    public void Dispose()
    {
        string? left = DeleteTree(Service, Path);
        if (left is not null)
        {
            throw new InvalidOperationException($"the probe folder {Path} could not be deleted: {left}");
        }
    }

    private static void DeleteStale(dynamic service, Action<string> log)
    {
        foreach (dynamic folder in service.GetFolder(@"\").GetFolders(0))
        {
            string name = (string)folder.Name;
            Match match = OwnedName().Match(name);
            if (!match.Success
                || !DateTime.TryParseExact(match.Groups[1].Value, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime made)
                || DateTime.UtcNow - made < StaleAge)
            {
                continue;
            }
            string? left = DeleteTree(service, @"\" + name);
            log(left is null ? $"deleted the folder of a stopped run: {name}" : $"could not delete the folder of a stopped run: {name}: {left}");
        }
    }

    private static string? DeleteTree(dynamic service, string path)
    {
        string name = path.TrimStart('\\').Split('\\')[0];
        if (!OwnedName().IsMatch(name))
        {
            throw new InvalidOperationException("refused: the folder is not one of the probe");
        }

        try
        {
            dynamic folder = service.GetFolder(path);
            foreach (dynamic task in folder.GetTasks(1))
            {
                StopAndWait(task);
                folder.DeleteTask((string)task.Name, 0);
            }
            foreach (dynamic child in folder.GetFolders(0))
            {
                string? left = DeleteTree(service, (string)child.Path);
                if (left is not null)
                {
                    return left;
                }
            }
            service.GetFolder(@"\").DeleteFolder(path, 0);
            return null;
        }
        catch (Exception error)
        {
            return $"0x{error.HResult:X8}";
        }
    }

    private static void StopAndWait(dynamic task)
    {
        const int Running = 4;
        if ((int)task.State != Running)
        {
            return;
        }
        task.Stop(0);
        for (DateTime end = DateTime.UtcNow + StopLimit; DateTime.UtcNow < end && (int)task.State == Running;)
        {
            Thread.Sleep(100);
        }
    }

    [GeneratedRegex(@"\ABwcOracle-([0-9]{8}T[0-9]{6}Z)-[0-9a-f]{8}\z", RegexOptions.CultureInvariant)]
    private static partial Regex OwnedName();
}
