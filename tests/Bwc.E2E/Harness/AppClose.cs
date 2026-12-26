using System.ComponentModel;
using System.Diagnostics;

namespace Bwc.E2E.Harness;

/// <summary>What the harness saw of an app that it had to end, because the app did not close when asked.</summary>
/// <param name="WaitedSeconds">How long the app had to close.</param>
/// <param name="MessageSent">False when the close message could not be sent the whole time.</param>
/// <param name="MainWindowGone">True when the main window was gone and the process stayed.</param>
/// <param name="Windows">The visible windows of the app before the kill, as title and class.</param>
/// <param name="Picture">The picture taken before the kill, or why there is none.</param>
internal sealed record KilledAtClose(
    double WaitedSeconds,
    bool MessageSent,
    bool MainWindowGone,
    IReadOnlyList<string> Windows,
    string Picture)
{
    /// <summary>Why the app stayed, as far as the harness can tell.</summary>
    internal string Cause =>
        MessageSent ? "The close message was sent and the app stayed."
        : MainWindowGone ? "Its main window was gone, so no close message could be sent, and the process stayed."
        : "Its main window was disabled the whole time, so an open dialog kept it and no close message could be sent.";
}

/// <summary>Asks an app to close and ends it when it does not.</summary>
internal static class AppClose
{
    // A disabled main window takes no close message. It is often enabled a moment later, when a dialog has gone.
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(200);

    // A picture waits until the window looks the same twice. It must not hold up the end of a hung app.
    private static readonly TimeSpan PictureLimit = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Returns null when the app ended by itself within <paramref name="timeout"/>. Otherwise ends it with its child
    /// processes and returns what was seen before that. No message is sent to a window of the app except the close.
    /// </summary>
    internal static KilledAtClose? CloseOrKill(Process process, IntPtr mainWindow, TimeSpan timeout, Func<string> takePicture)
    {
        long started = Stopwatch.GetTimestamp();
        bool sent = false;
        while (true)
        {
            if (HasExited(process))
            {
                return null;
            }

            sent = sent || RequestClose(process);
            TimeSpan left = timeout - Stopwatch.GetElapsedTime(started);
            if (left <= TimeSpan.Zero)
            {
                break;
            }

            if (process.WaitForExit(sent || left < RetryInterval ? left : RetryInterval))
            {
                return null;
            }
        }

        var killed = new KilledAtClose(
            Stopwatch.GetElapsedTime(started).TotalSeconds,
            sent,
            MainWindowGone: !Win32.IsWindow(mainWindow),
            OpenWindows(process.Id),
            Picture(takePicture));
        Kill(process);
        _ = process.WaitForExit(TimeSpan.FromSeconds(5));
        return killed;
    }

    internal static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // The process already exited.
        }
        catch (Win32Exception)
        {
            // Access was lost while the process was exiting.
        }
    }

    private static bool HasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    // False when the main window is disabled or gone. Windows then sends nothing.
    private static bool RequestClose(Process process)
    {
        try
        {
            return process.CloseMainWindow();
        }
        catch (InvalidOperationException)
        {
            // It exited in between. The next look at the process says so.
            return false;
        }
    }

    private static string[] OpenWindows(int processId) =>
        ProcessWindows.HandlesOf(processId)
            .Select(hwnd => $"'{Win32.TitleOf(hwnd)}' ({Win32.ClassNameOf(hwnd)}{(Win32.IsWindowEnabled(hwnd) ? string.Empty : ", disabled")})")
            .ToArray();

    private static string Picture(Func<string> takePicture)
    {
        try
        {
            Task<string> picture = Task.Run(takePicture);
            return picture.Wait(PictureLimit) ? picture.Result : $"none, it was not ready after {PictureLimit.TotalSeconds:0} s";
        }
        catch (AggregateException ex)
        {
            Exception cause = ex.GetBaseException();
            return $"none ({cause.GetType().Name}: {cause.Message})";
        }
    }
}
