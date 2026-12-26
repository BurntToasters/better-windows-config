using System.Runtime.ExceptionServices;

namespace Bwc.Oracle.Capture;

// A capture refused to start and changed nothing. The process ends with exit code 2.
internal sealed class OracleRefusal(string message) : Exception(message);

// Keeps the settings of classic regedit safe during one capture: the snapshot is a file before the body runs, and it is restored after
// the body, by the console handler, or by the next `cleanup`. OracleSession uses it with the real key, the self test with a throwaway key.
internal sealed class AppletSession(AppletKey key, string backupPath, Action clean)
{
    // Set inside the gate. The handler has then done what the end of Run does, or has kept the backup on purpose.
    private bool interrupted;

    // simulateCrash leaves out everything after the body, as a killed process would. Only the self test passes true.
    internal void Run(string name, Action body, bool simulateCrash = false)
    {
        RequireNoBackup();
        AppletSnapshot before = SessionGate.Change(() =>
        {
            AppletSnapshot snapshot = AppletSnapshot.Capture(key);
            AppletBackup.Write(backupPath, name, snapshot);
            return snapshot;
        });
        Console.WriteLine($"{name}: applet state before: {before.Summary()}");

        Exception? failure = null;
        try
        {
            clean();
            body();
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        if (simulateCrash)
        {
            return;
        }

        SessionGate.Restore(() =>
        {
            if (interrupted)
            {
                return;
            }

            try
            {
                clean();
            }
            catch (Exception ex)
            {
                failure ??= ex;
            }

            try
            {
                if (AppletBackup.Restore(backupPath, key))
                {
                    Console.WriteLine($"{name}: applet state restored: {before.Summary()}");
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"{name}: the applet state was not restored. The backup stays at {backupPath}.");
                failure ??= ex;
            }
        });

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    // What the console handler does. The body may still be running, and it can change nothing more. Returns the problems.
    // A regedit that is still open writes its settings when it closes, so the backup is then kept for the cleanup.
    internal IReadOnlyList<string> Interrupt(Action endRegedit)
    {
        var problems = new List<string>();
        SessionGate.Stop(() =>
        {
            interrupted = true;
            bool ended = Try(endRegedit, problems);
            Try(clean, problems);
            if (ended)
            {
                Try(() => AppletBackup.Restore(backupPath, key), problems);
            }
        });
        return problems;
    }

    private static bool Try(Action step, List<string> problems)
    {
        try
        {
            step();
            return true;
        }
        catch (Exception ex)
        {
            problems.Add(ex.Message);
            return false;
        }
    }

    private void RequireNoBackup()
    {
        if (File.Exists(backupPath))
        {
            throw new OracleRefusal(
                $"refused: a capture that started on {File.GetLastWriteTime(backupPath):yyyy-MM-dd HH:mm:ss} did not finish, and its backup of the Registry Editor settings " +
                $"is still at {backupPath}. Close Registry Editor and run `npm run oracle -- --only cleanup`. It restores these settings over the settings of today.");
        }
    }
}
