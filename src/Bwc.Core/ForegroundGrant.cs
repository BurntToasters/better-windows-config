using System.Globalization;
using System.Runtime.InteropServices;

namespace Bwc.Core;

/// <summary>
/// Lets a running instance of a tool take the foreground for the activation that follows. The process the user just
/// started holds the right to grant it, so a second launch calls this before it sends its message.
/// </summary>
public static class ForegroundGrant
{
    /// <summary>ASFW_ANY: any process may take the foreground next.</summary>
    private const uint AllowAnyProcess = unchecked((uint)-1);

    /// <summary>
    /// Grants the foreground to any process for the next activation. <paramref name="runningInstance"/> names the
    /// running instance in the warning, as in "Registry Editor" or "Hub instance". A failed call is logged, and the
    /// handoff still runs.
    /// </summary>
    public static void AllowRunningInstance(string runningInstance)
    {
        try
        {
            if (!AllowSetForegroundWindow(AllowAnyProcess))
            {
                Log.Warn("The running " + runningInstance + " was not given foreground rights. Win32 error " +
                    Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture) + ".");
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Log.Warn("AllowSetForegroundWindow is unavailable: " + ex.Message);
        }
    }

#pragma warning disable SYSLIB1054 // A single user32 call does not justify LibraryImport plumbing.
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AllowSetForegroundWindow(uint processId);
#pragma warning restore SYSLIB1054
}
