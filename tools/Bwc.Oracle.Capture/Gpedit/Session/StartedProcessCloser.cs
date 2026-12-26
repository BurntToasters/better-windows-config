using System.Diagnostics;

namespace Bwc.Oracle.Capture.Gpedit.Session;

internal enum CloseOutcome
{
    // The recorded process is gone, or its id belongs to another process now.
    NotRunning,
    Closed,
    StillRunning,
}

// Closes one process that a session started and recorded in its manifest. The restore and the reset before a matrix case share it, so
// neither can touch a process that the session did not start.
internal static class StartedProcessCloser
{
    private static readonly TimeSpan KillWait = TimeSpan.FromSeconds(10);

    // A record identifies a process only with a positive pid and a positive start time.
    internal static bool IsUsable(StartedProcess recorded) => recorded.Pid > 0 && recorded.StartUtcTicks > 0;

    // Whether a live process with the recorded pid is the recorded process, and not another one that got the same pid later.
    internal static bool IsSame(StartedProcess recorded, string liveName, long liveStartUtcTicks) =>
        IsUsable(recorded)
        && string.Equals(liveName, recorded.Name, StringComparison.OrdinalIgnoreCase)
        && liveStartUtcTicks == recorded.StartUtcTicks;

    // Asks the main window to close, waits, and then ends that one process. Throws when the process cannot be inspected or ended.
    internal static CloseOutcome Close(StartedProcess recorded, TimeSpan wait, Action<string> log)
    {
        if (!IsUsable(recorded))
        {
            throw new InvalidOperationException("the record has no usable pid or start time, so no process was closed.");
        }

        Process process;
        try
        {
            process = Process.GetProcessById(recorded.Pid);
        }
        catch (ArgumentException)
        {
            return CloseOutcome.NotRunning;
        }

        using (process)
        {
            if (process.HasExited || !IsSame(recorded, process.ProcessName, process.StartTime.ToUniversalTime().Ticks))
            {
                return CloseOutcome.NotRunning;
            }

            log($"closing {recorded.Name} pid {recorded.Pid}");
            process.CloseMainWindow();
            if (!process.WaitForExit(wait))
            {
                log($"{recorded.Name} pid {recorded.Pid} did not close in {wait.TotalSeconds:0} seconds, ending it");
                process.Kill();
            }

            return process.WaitForExit(KillWait) ? CloseOutcome.Closed : CloseOutcome.StillRunning;
        }
    }
}
