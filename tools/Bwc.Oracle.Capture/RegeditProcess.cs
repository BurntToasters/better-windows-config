using System.ComponentModel;
using System.Diagnostics;

namespace Bwc.Oracle.Capture;

// Launches classic regedit.exe unelevated. regedit requests highestAvailable, so the
// __COMPAT_LAYER=RunAsInvoker shim is set on the child only, and never on this process.
internal static class RegeditProcess
{
    internal const string RegeditPath = @"C:\Windows\regedit.exe";

    // The processes this tool started, by id and start time. A process id alone can belong to another program later.
    private static readonly List<(int Pid, DateTime Started)> Started = new();

    // Whether any classic regedit is open. It writes its settings when it closes.
    internal static bool IsAnyOpen()
    {
        Process[] open = Process.GetProcessesByName("regedit");
        foreach (Process process in open)
        {
            process.Dispose();
        }

        return open.Length > 0;
    }

    // Ends every regedit that this tool started and that is still open. It is not asked to close, because its settings are restored next.
    // Throws after the last one when one of them is still open.
    internal static void EndStarted()
    {
        var open = new List<int>();
        List<(int Pid, DateTime Started)> started;
        lock (Started)
        {
            started = Started.ToList();
        }

        foreach ((int pid, DateTime time) in started)
        {
            try
            {
                using Process process = Process.GetProcessById(pid);
                if (process.StartTime == time)
                {
                    process.Kill();
                    if (!process.WaitForExit(3000))
                    {
                        open.Add(pid);
                    }
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                // It has already ended.
            }
            catch (Win32Exception)
            {
                open.Add(pid);
            }
        }

        if (open.Count > 0)
        {
            throw new TimeoutException($"Registry Editor is still open (process {string.Join(", ", open)}).");
        }
    }

    internal static Process Start(IEnumerable<string> arguments)
    {
        var psi = new ProcessStartInfo(RegeditPath)
        {
            UseShellExecute = false,
            CreateNoWindow = false,
        };
        foreach (string arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        psi.Environment["__COMPAT_LAYER"] = "RunAsInvoker";
        Process process = SessionGate.Change(() =>
        {
            Process started = Process.Start(psi) ?? throw new InvalidOperationException("regedit.exe did not start.");
            lock (Started)
            {
                Started.Add((started.Id, started.StartTime));
            }

            return started;
        });
        Console.WriteLine($"regedit: started pid {process.Id}: regedit {string.Join(' ', arguments)}");
        return process;
    }

    // Runs a non-interactive regedit command (/e, /a) and returns its exit code.
    // On timeout only the process started here is killed, then the call throws.
    internal static int RunToExit(IEnumerable<string> arguments, TimeSpan timeout)
    {
        using Process process = Start(arguments);
        if (!process.WaitForExit(timeout))
        {
            try
            {
                process.Kill();
                process.WaitForExit(5000);
            }
            catch (InvalidOperationException)
            {
                // Already exited between the check and the kill.
            }

            throw new TimeoutException($"regedit pid {process.Id} did not exit within {timeout.TotalSeconds}s; killed it.");
        }

        return process.ExitCode;
    }
}
