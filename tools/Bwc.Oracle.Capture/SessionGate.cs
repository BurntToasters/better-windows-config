namespace Bwc.Oracle.Capture;

// Orders the body of a regedit capture and the console handler, which restores on a thread of its own. The body passes here for every
// change that the restore must not miss: a start of regedit and a write of a key. After an interrupt the gate refuses them.
internal static class SessionGate
{
    private static readonly object Sync = new();
    private static bool stopped;
    private static bool restoring;

    // Ends an interrupt. Only the self test calls this, because a capture has a process of its own and never goes on after an interrupt.
    internal static void Open()
    {
        lock (Sync)
        {
            stopped = false;
        }
    }

    internal static void Change(Action change) => Change<bool>(() =>
    {
        change();
        return true;
    });

    internal static T Change<T>(Func<T> change)
    {
        lock (Sync)
        {
            // Only the thread that restores can be here while restoring is set.
            if (stopped && !restoring)
            {
                throw new OperationCanceledException("The capture was interrupted, so nothing more is changed.");
            }

            return change();
        }
    }

    internal static void Restore(Action restore)
    {
        lock (Sync)
        {
            restoring = true;
            try
            {
                restore();
            }
            finally
            {
                restoring = false;
            }
        }
    }

    // Refuses every change from now on, then restores.
    internal static void Stop(Action restore)
    {
        lock (Sync)
        {
            stopped = true;
            Restore(restore);
        }
    }
}
