using System.Globalization;
using System.Security;
using System.Security.Principal;
using System.Text.RegularExpressions;

namespace Bwc.TaskScheduler.Tests;

/// <summary>
/// An own folder in the real Task Scheduler. It uses the interface of Windows without the engine, so that the engine is
/// compared with a second reader. Every write takes a path below the folder of the run.
/// </summary>
internal sealed partial class RealTasks : IDisposable
{
    internal const string FarStart = "2099-01-01T08:00:00";
    internal const int FileNotFound = unchecked((int)0x80070002);

    // No program starts, so there is no window, and the result of the task is always FileNotFound.
    internal const string Missing = "<Exec><Command>%SystemRoot%\\System32\\bwc-no-such-program.exe</Command><Arguments>a</Arguments></Exec>";
    internal const string Wait = "<Exec><Command>%SystemRoot%\\System32\\conhost.exe</Command><Arguments>--headless %SystemRoot%\\System32\\ping.exe -n 60 127.0.0.1</Arguments></Exec>";
    private const string Prefix = "BwcE2E-";
    private const string StampFormat = "yyyyMMdd'T'HHmmss'Z'";
    private const int LogonInteractive = 3;
    private const int CreateOrUpdate = 6;
    private const int StateRunning = 4;
    private static readonly TimeSpan StaleAge = TimeSpan.FromHours(1);

    private RealTasks(string runId)
    {
        RunId = runId;
        Service = Connect();
    }

    internal dynamic Service { get; }

    internal string RunId { get; }

    internal string Folder => @"\" + Prefix + RunId;

    internal static dynamic Connect()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
        service.Connect();
        return service;
    }

    internal static RealTasks Create()
    {
        string stamp = DateTime.UtcNow.ToString(StampFormat, CultureInfo.InvariantCulture);
        var tasks = new RealTasks($"{stamp}-{Guid.NewGuid().ToString("N")[..8]}");
        tasks.DeleteStale();
        tasks.Service.GetFolder(@"\").CreateFolder(tasks.Folder, null);
        return tasks;
    }

    internal static string Xml(string triggers = "", string actions = Missing, string settings = "", string info = "", string version = "1.2")
    {
        string me = SecurityElement.Escape(WindowsIdentity.GetCurrent().User!.Value);
        return $"<Task version=\"{version}\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">"
            + $"<RegistrationInfo>{info}</RegistrationInfo><Triggers>{triggers}</Triggers>"
            + $"<Principals><Principal id=\"Author\"><UserId>{me}</UserId><LogonType>InteractiveToken</LogonType></Principal></Principals>"
            + $"<Settings>{settings}</Settings><Actions Context=\"Author\">{actions}</Actions></Task>";
    }

    internal string Full(string relative)
    {
        if (relative.Length == 0 || relative.StartsWith('\\') || relative.Split('\\').Any(part => part is "." or ".."))
        {
            throw new InvalidOperationException("A test path must be relative to the folder of the run.");
        }

        return Folder + @"\" + relative;
    }

    internal void AddFolder(string relative) => Service.GetFolder(@"\").CreateFolder(Full(relative), null);

    internal void Add(string relative, string xml, int logonType = LogonInteractive) =>
        Service.GetFolder(@"\").RegisterTask(Full(relative), xml, CreateOrUpdate, null, null, logonType, null);

    internal dynamic Get(string relative) => Service.GetFolder(@"\").GetTask(Full(relative));

    internal void Run(string relative) => Get(relative).Run(null);

    internal int InstanceCount(string relative) => Get(relative).GetInstances(0).Count;

    internal bool Exists(string relative) => Has(() => Get(relative));

    internal bool FolderExists(string relative) => Has(() => Service.GetFolder(Full(relative)));

    internal void Stop(string relative) => Get(relative).Stop(0);

    internal void Delete(string relative) => Service.GetFolder(@"\").DeleteTask(Full(relative), 0);

    internal void DeleteFolder(string relative) => DeleteTree(Full(relative));

    internal static bool WaitUntil(Func<bool> condition, int seconds = 15)
    {
        for (DateTime end = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < end; Thread.Sleep(50))
        {
            if (condition())
            {
                return true;
            }
        }

        return condition();
    }

    public void Dispose() => DeleteTree(Folder);

    private static bool Has(Func<object> read)
    {
        try
        {
            return read() is not null;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    private void DeleteStale()
    {
        foreach (dynamic folder in Service.GetFolder(@"\").GetFolders(0))
        {
            Match match = OwnedName().Match((string)folder.Name);
            if (match.Success
                && DateTime.TryParseExact(match.Groups[1].Value, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime made)
                && DateTime.UtcNow - made > StaleAge)
            {
                try
                {
                    DeleteTree(@"\" + match.Value);
                }
                catch (UnauthorizedAccessException) when (!Environment.IsPrivilegedProcess)
                {
                    // A stopped elevated run can leave tasks of SYSTEM. Its next run deletes them (taskschd-elevated.md, A3).
                }
            }
        }
    }

    private void DeleteTree(string path)
    {
        if (!OwnedName().IsMatch(path.TrimStart('\\').Split('\\')[0]))
        {
            throw new InvalidOperationException("Refused: the folder is not one of the tests.");
        }

        dynamic folder = Service.GetFolder(path);
        foreach (dynamic task in folder.GetTasks(1))
        {
            if ((int)task.State == StateRunning)
            {
                task.Stop(0);
                _ = WaitUntil(() => (int)task.State != StateRunning, 10);
            }

            folder.DeleteTask((string)task.Name, 0);
        }

        foreach (dynamic child in folder.GetFolders(0))
        {
            DeleteTree((string)child.Path);
        }

        Service.GetFolder(@"\").DeleteFolder(path, 0);
    }

    [GeneratedRegex(@"\ABwcE2E-([0-9]{8}T[0-9]{6}Z)-[0-9a-f]{8}\z", RegexOptions.CultureInvariant)]
    private static partial Regex OwnedName();
}
