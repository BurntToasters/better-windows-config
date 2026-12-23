using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Bwc.E2E.Harness;

namespace Bwc.E2E.Hub;

/// <summary>
/// Evidence for the Hub install tests. It reads the stand-in's record file, the Hub and helper logs in the test's
/// own data root, and the staging folders that the update created. Staging folders are compared with a snapshot taken
/// before the test, so only folders the test made are removed.
/// </summary>
internal static class InstallEvidence
{
    public const string RecordFileName = "installer-record.txt";
    public const string HubLogLine = "Update install started. Helper pid ";
    public const string HelperStartedLine = "update elevated helper started:";

    private const string StagingFolderName = "BWC-Update";
    private const string ProtectedFolderName = "BWC-Protected";
    private const string InstallerFileName = "installer.exe";
    private const string ReceiptFileName = "receipt.json";

    private static readonly Regex StagingFolderPattern = new("^[0-9a-f]{32}$", RegexOptions.CultureInvariant);

    /// <summary>
    /// The staging root the update helper uses for a process launched with the scope's TEMP (see
    /// <see cref="E2EConfig.TempEnvironment"/>). It is inside the run's data folder, not the developer's %TEMP%.
    /// </summary>
    public static string StagingRoot(E2EConfig config, string scope) => Path.Combine(config.TempRootFor(scope), StagingFolderName);

    /// <summary>
    /// The protected root of the elevated helper in the E2E flavor (BWC_E2E_UPDATE_PROTECTED_ROOT): a folder inside the
    /// scope's temp folder, beside the staging root. The elevated helper copies the installer into a 32-hex folder there.
    /// </summary>
    public static string ProtectedRoot(E2EConfig config, string scope) => Path.Combine(config.TempRootFor(scope), ProtectedFolderName);

    /// <summary>The names of the staging folders under the root that exist now.</summary>
    public static HashSet<string> StagingFolders(string root)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(root))
        {
            return names;
        }

        foreach (string folder in Directory.EnumerateDirectories(root))
        {
            string name = Path.GetFileName(folder);
            if (StagingFolderPattern.IsMatch(name))
            {
                names.Add(name);
            }
        }

        return names;
    }

    /// <summary>The staging folders under the root that were created after the snapshot.</summary>
    public static IReadOnlyList<string> StagingFoldersSince(string root, HashSet<string> before)
    {
        return StagingFolders(root).Where(name => !before.Contains(name)).Select(name => Path.Combine(root, name)).ToList();
    }

    /// <summary>True when a staging folder the test made holds a receipt. A refused install must leave none.</summary>
    public static bool AnyReceiptSince(string root, HashSet<string> before) =>
        StagingFoldersSince(root, before).Any(folder => File.Exists(Path.Combine(folder, ReceiptFileName)));

    /// <summary>Removes the staging folders the test made under the root, and nothing else. A locked file stays.</summary>
    public static void RemoveStagingSince(string root, HashSet<string> before)
    {
        foreach (string folder in StagingFoldersSince(root, before))
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                E2EResults.Note("hub.install.staging.cleanup", $"{Path.GetFileName(folder)} was not removed: {ex.GetType().Name}");
            }
        }
    }

    /// <summary>True when the path is installer.exe in a staging folder directly under the given staging root.</summary>
    public static bool IsStagedInstaller(string path, string root)
    {
        if (!string.Equals(Path.GetFileName(path), InstallerFileName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string folder = Path.GetDirectoryName(path) ?? string.Empty;
        string? parent = Path.GetDirectoryName(folder);
        return StagingFolderPattern.IsMatch(Path.GetFileName(folder)) &&
            parent is not null &&
            string.Equals(
                Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar),
                Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The helper pid that the Hub logged when it started the install, or 0 when no line is logged.</summary>
    public static int HelperPidFromHubLog(string dataRoot)
    {
        foreach (string line in ReadLogLines(Path.Combine(dataRoot, "hub", "logs")))
        {
            int at = line.IndexOf(HubLogLine, StringComparison.Ordinal);
            if (at < 0)
            {
                continue;
            }

            string rest = line[(at + HubLogLine.Length)..];
            int end = 0;
            while (end < rest.Length && char.IsAsciiDigit(rest[end]))
            {
                end++;
            }

            if (end > 0 && int.TryParse(rest[..end], NumberStyles.None, CultureInfo.InvariantCulture, out int pid))
            {
                return pid;
            }
        }

        return 0;
    }

    /// <summary>True when one of the Hub's own log lines (under the data root) contains the text.</summary>
    public static bool HubLogContains(string dataRoot, string text) =>
        ReadLogLines(Path.Combine(dataRoot, "hub", "logs")).Any(line => line.Contains(text, StringComparison.Ordinal));

    /// <summary>True when the medium helper's own log says it started the elevated helper.</summary>
    public static bool HelperStartedInstaller(string dataRoot) =>
        ReadLogLines(Path.Combine(dataRoot, "update", "logs")).Any(line => line.Contains(HelperStartedLine, StringComparison.Ordinal));

    /// <summary>
    /// Reads a record of key=value lines. The first equals sign of a line separates key and value. The file exists before
    /// the stand-in has finished writing it, and the read share of ReadAllLines fails while the writer holds it open, so
    /// the read is retried until the writer has closed it (a complete record), up to 30 s. Seen under x64 emulation.
    /// </summary>
    public static Dictionary<string, string> ReadRecord(string path)
    {
        string[] lines = [];
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (true)
        {
            try
            {
                lines = File.ReadAllLines(path);
                break;
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(100);
            }
        }

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string line in lines)
        {
            int equals = line.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0)
            {
                fields.TryAdd(line[..equals], line[(equals + 1)..]);
            }
        }

        return fields;
    }

    /// <summary>Waits until the file exists, up to the timeout.</summary>
    public static bool WaitForFile(string path, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        do
        {
            if (File.Exists(path))
            {
                return true;
            }

            Thread.Sleep(100);
        }
        while (DateTime.UtcNow < deadline);

        return false;
    }

    /// <summary>
    /// Waits for a process with the Hub's image name, started after the given time, whose image is the Hub in the
    /// publish folder. <paramref name="exceptPid"/> is skipped, so the Hub that was closed does not match.
    /// </summary>
    public static Process? WaitForStartedProcess(string processName, string exePath, int exceptPid, DateTime notBeforeUtc, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        do
        {
            foreach (Process candidate in Process.GetProcessesByName(processName))
            {
                if (candidate.Id == exceptPid || !IsStartedSince(candidate, notBeforeUtc) || !HasImage(candidate, exePath))
                {
                    candidate.Dispose();
                    continue;
                }

                return candidate;
            }

            Thread.Sleep(100);
        }
        while (DateTime.UtcNow < deadline);

        return null;
    }

    /// <summary>
    /// Stops every process of that name and image that started at or after <paramref name="notBeforeUtc"/>: the processes
    /// a test started, including a Hub the updater relaunched. A test that throws before its own cleanup would otherwise
    /// leave one running, and the next run's updater then refuses to install (ProcessesStillRunning). Returns the count.
    /// </summary>
    public static int StopStartedProcesses(string processName, string exePath, DateTime notBeforeUtc)
    {
        int stopped = 0;
        foreach (Process candidate in Process.GetProcessesByName(processName))
        {
            if (!IsStartedSince(candidate, notBeforeUtc) || !HasImage(candidate, exePath))
            {
                candidate.Dispose();
                continue;
            }

            StopProcess(candidate);
            stopped++;
        }

        return stopped;
    }

    /// <summary>True when the process's image file is the given path, compared without regard to case.</summary>
    public static bool HasImage(Process process, string exePath)
    {
        try
        {
            string? image = process.MainModule?.FileName;
            return image is not null && string.Equals(Path.GetFullPath(image), Path.GetFullPath(exePath), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Opens the process handle while the process runs. Process.ExitTime opens a handle when it is first read, and a
    /// process that has already exited cannot be opened, so the exit time is read from this cached handle later.
    /// </summary>
    public static void CacheHandle(Process process)
    {
        _ = process.Handle;
    }

    /// <summary>The UTC time the process exited, or null when it has not exited or the time cannot be read.</summary>
    public static DateTime? ExitTimeUtc(Process process)
    {
        try
        {
            return process.HasExited ? process.ExitTime.ToUniversalTime() : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Stops a process the test started: closes its main window, and kills it only after a timeout.</summary>
    public static void StopProcess(Process process)
    {
        bool exitedBeforeStop = false;
        bool expected = false;
        try
        {
            exitedBeforeStop = process.HasExited;
            if (!exitedBeforeStop)
            {
                _ = process.CloseMainWindow();
                if (!process.WaitForExit(TimeSpan.FromSeconds(10)))
                {
                    // The harness ends a window that did not close. A kill is not a crash, so its exit code is not judged.
                    expected = true;
                    process.Kill(entireProcessTree: true);
                    _ = process.WaitForExit(TimeSpan.FromSeconds(5));
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // The process exited while it was being stopped.
        }
        finally
        {
            RecordStoppedEnd(process, exitedBeforeStop, expected);
            process.Dispose();
        }
    }

    /// <summary>Judges the end of a process this test stopped, once it has ended. A running process is not judged.</summary>
    private static void RecordStoppedEnd(Process process, bool exitedBeforeStop, bool expected)
    {
        try
        {
            if (!process.HasExited)
            {
                return;
            }

            uint? exitCode = null;
            try
            {
                exitCode = unchecked((uint)process.ExitCode);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // The code is not readable for a process this test did not start, so the end is noted and not judged.
            }

            E2EConfig? config = GuiGate.StartedConfig;
            var ended = new SessionExit.EndedSession(
                process.ProcessName + ".exe",
                process.Id,
                exitCode,
                exitedBeforeStop,
                expected,
                SecondsAlive(process),
                E2ETimings.Current.CurrentTest,
                config?.DataRoot ?? string.Empty);
            SessionExit.Finish(config, ended);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // The process could not be read, so its end is not judged.
        }
    }

    private static double? SecondsAlive(Process process)
    {
        try
        {
            DateTime? exited = ExitTimeUtc(process);
            return exited is { } end ? (end - process.StartTime.ToUniversalTime()).TotalSeconds : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    private static bool IsStartedSince(Process process, DateTime notBeforeUtc)
    {
        try
        {
            return process.StartTime.ToUniversalTime() >= notBeforeUtc.AddSeconds(-2);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>All lines of the daily log files (log-yyyymmdd.txt) in a folder. Read without a write lock.</summary>
    private static IEnumerable<string> ReadLogLines(string folder)
    {
        if (!Directory.Exists(folder))
        {
            yield break;
        }

        foreach (string file in Directory.EnumerateFiles(folder, "log-*.txt"))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                yield return line;
            }
        }
    }
}

/// <summary>
/// Samples the running processes with one image name, every 10 ms, and keeps the pid of each one whose image is the
/// given path. The helper runs for a fraction of a second, so it is caught by sampling rather than by one lookup.
/// </summary>
internal sealed class ProcessSampler : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(10);

    private readonly string _processName;
    private readonly string _exePath;
    private readonly Dictionary<int, DateTime> _seen = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    public ProcessSampler(string processName, string exePath)
    {
        _processName = processName;
        _exePath = exePath;
        _loop = Task.Run(SampleAsync);
    }

    /// <summary>The pids seen running from the path, and when each was first seen (UTC).</summary>
    public IReadOnlyDictionary<int, DateTime> Seen
    {
        get
        {
            lock (_seen)
            {
                return new Dictionary<int, DateTime>(_seen);
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _loop.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // The loop ends with a cancellation.
        }

        _stop.Dispose();
    }

    private async Task SampleAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            foreach (Process process in Process.GetProcessesByName(_processName))
            {
                using (process)
                {
                    lock (_seen)
                    {
                        if (_seen.ContainsKey(process.Id))
                        {
                            continue;
                        }
                    }

                    if (InstallEvidence.HasImage(process, _exePath))
                    {
                        lock (_seen)
                        {
                            _seen[process.Id] = DateTime.UtcNow;
                        }
                    }
                }
            }

            try
            {
                await Task.Delay(Interval, _stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
