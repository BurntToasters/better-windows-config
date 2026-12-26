using System.Runtime.InteropServices;

namespace Bwc.Oracle.Capture;

// Calls a handler for Ctrl+C, Ctrl+Break, a closed console, a logoff and a shutdown, until it is disposed. The handler runs on a thread
// of its own and returns true when the process shall go on. Windows ends the process after a close, logoff or shutdown in any case.
internal sealed class ConsoleStop : IDisposable
{
    private delegate bool CtrlHandler(uint ctrlType);

    // Rooted here, because Windows keeps only the function pointer.
    private readonly CtrlHandler handler;

    internal ConsoleStop(Func<bool, bool> onStop)
    {
        handler = type => onStop(type is 0 or 1);
        SetConsoleCtrlHandler(handler, add: true);
    }

    public void Dispose() => SetConsoleCtrlHandler(handler, add: false);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleCtrlHandler(CtrlHandler? handler, bool add);
}
