using System.Diagnostics;
using System.Text;
using Bwc.TaskScheduler.History;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.TaskScheduler.Tests;

/// <summary>
/// Windows lets only administrators and users at the desktop read the event logs, so not a session over SSH
/// (docs/failure-modes/quality-gate.md, SK-16 to SK-19).
/// </summary>
internal static class EventLogAccess
{
    private const int AccessDenied = 5;

    /// <summary>
    /// Skips the test when Windows refuses the log to this session. The engine must report the same refusal
    /// (taskschd-history.md, A2), otherwise the test fails.
    /// </summary>
    internal static void Require(string log)
    {
        if (RunWevtutil(["qe", log, "/c:1"]).ExitCode != AccessDenied)
        {
            return;
        }

        TaskSchedulerException refused = Assert.ThrowsExactly<TaskSchedulerException>(() => new EventLogReader(null, log, "*"));
        Assert.AreEqual(unchecked((int)0x80070000) | AccessDenied, refused.ErrorCode, "the engine reports the refusal of Windows");
        Assert.Inconclusive($"Windows does not let this session read the {log} log.");
    }

    internal static (int ExitCode, string Output) RunWevtutil(string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "wevtutil.exe"), arguments) { RedirectStandardOutput = true, CreateNoWindow = true };
        start.StandardOutputEncoding = arguments.Contains("/uni:true") ? Encoding.Unicode : null;
        using Process process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
}
