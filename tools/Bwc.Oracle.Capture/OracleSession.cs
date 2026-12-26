namespace Bwc.Oracle.Capture;

// Wraps every command that starts classic regedit. The whole session runs under the GUI mutex, because the
// Regedit applet state belongs to the desktop user and another worker's regedit may write it on exit.
// Inside the lock: save the applet key tree to a file, delete any stale BWC-Oracle tree, run the body, then always
// delete BWC-Oracle and restore the applet key tree exactly, even when the body failed or the user pressed Ctrl+C.
internal static class OracleSession
{
    private const int RequiredDpi = 96;

    internal static void Run(string name, Action body)
    {
        AppletSession session = RealSession(RepoPaths.Locate());
        GuiLock.Run(() =>
        {
            using var stop = new ConsoleStop(_ =>
            {
                Console.WriteLine($"{name}: interrupted, closing regedit and restoring its settings");
                IReadOnlyList<string> problems = session.Interrupt(RegeditProcess.EndStarted);
                foreach (string problem in problems)
                {
                    Console.Error.WriteLine($"{name}: {problem}");
                }

                Console.WriteLine(problems.Count == 0 ? $"{name}: restored" : $"{name}: not restored, run `npm run oracle -- --only cleanup`");
                Environment.Exit(1);
                return true;
            });
            session.Run(name, body);
        });
    }

    // Undoes what a capture that was stopped left behind. Returns the exit code.
    internal static int Cleanup(RepoPaths paths) => GuiLock.Run(() =>
    {
        RegistryGuard.DeleteOracleTree();
        Console.WriteLine("cleanup: HKCU\\Software\\BWC-Oracle deleted (if it existed)");
        if (!File.Exists(paths.AppletBackupJson))
        {
            return 0;
        }

        string saved = $"the Registry Editor settings saved on {File.GetLastWriteTime(paths.AppletBackupJson):yyyy-MM-dd HH:mm:ss}";
        if (RegeditProcess.IsAnyOpen())
        {
            Console.Error.WriteLine($"cleanup: {saved} were not restored, because Registry Editor is open. It writes its settings when it closes. Close it and run the cleanup again.");
            return 1;
        }

        AppletBackup.Restore(paths.AppletBackupJson, AppletKey.Regedit);
        Console.WriteLine($"cleanup: restored {saved}");
        return 0;
    });

    private static AppletSession RealSession(RepoPaths paths) =>
        new(AppletKey.Regedit, paths.AppletBackupJson, RegistryGuard.DeleteOracleTree);

    // Sets this process to per-monitor DPI awareness and returns the system DPI. UI captures measure at 96 DPI.
    // A desktop at another scale is refused unless --allow-dpi was given, and the DPI is then recorded in every output.
    internal static uint RequireDpi(bool allowDpi)
    {
        Win32.SetProcessDpiAwarenessContext(Msg.DpiAwarePerMonitorV2);
        uint systemDpi = Win32.GetDpiForSystem();
        if (systemDpi != RequiredDpi && !allowDpi)
        {
            throw new InvalidOperationException(
                $"refused: system DPI is {systemDpi}, but classic-regedit parity is measured at {RequiredDpi} DPI (100%). " +
                "Set the display scale to 100%, or pass --allow-dpi to record values at this DPI.");
        }

        return systemDpi;
    }
}
