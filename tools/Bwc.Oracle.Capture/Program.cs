namespace Bwc.Oracle.Capture;

// Entry point. scripts/oracle.js runs one command per capture (`npm run oracle -- --only <capture>`).
// Every command runs inside OracleSession: GUI mutex, applet snapshot, BWC-Oracle cleanup, applet restore.
internal static class Program
{
    private const string Usage =
        "usage: Bwc.Oracle.Capture <command> [--allow-dpi]\n" +
        "  export    classic regedit /e and /a exports of the seeded tree to docs/parity/oracle/exports (tracked)\n" +
        "  metrics   main window metrics and screenshot, regedit-metrics.json and regedit-100dpi.png (tracked numbers)\n" +
        "  dialogs   classic dialog screenshots and control rectangles (regedit-dialog-rects.json, dialogs/*.png)\n" +
        "  menus     popup menu metrics (regedit-menu-metrics.json)\n" +
        "  import    malformed .reg import behavior under BWC-Oracle (import-behavior.json)\n" +
        "  find      Find hit sequence under BWC-Oracle (find-sequence.json)\n" +
        "  sort      value list order and header click behavior (sort-order.json)\n" +
        "  tree-order  classic tree order of sibling keys, symbol and non-ASCII names (tree-order.json)\n" +
        "  permissions  Advanced Security Settings entry list and Applies-to choices (permissions-inherit.json)\n" +
        "  keys      navigation keys and accelerator commands, tree and list focus (regedit-keys.json)\n" +
        "  context   tree, value, list background and text edit context menus (regedit-context.json)\n" +
        "  binary    View > Display Binary Data variants and Modify Binary Data (regedit-binary.json)\n" +
        "  print     File > Print enable states and the Print dialog range panel (regedit-print.json)\n" +
        "  security  Edit > Permissions sheet and Advanced Security Settings windows (regedit-security.json)\n" +
        "  remote    Connect Network Registry to 127.0.0.1, menus, Import picker, Disconnect (regedit-remote.json)\n" +
        "  manifest  embedded RT_MANIFEST requestedExecutionLevel of regedit.exe (regedit-manifest.json)\n" +
        "  export-range  classic Export range panel controls 1280 to 1282 and the missing-branch box (regedit-export-range.json)\n" +
        "  export-text   classic File > Export, Text Files (*.txt), of BWC-Oracle; not measured (no file written), see regedit-export-text.json\n" +
        "  resource-viewers  Modify and Display... on REG_RESOURCE_LIST, FULL and REQUIREMENTS values (regedit-resource-viewers.json)\n" +
        "  cleanup   delete HKCU\\Software\\BWC-Oracle, and restore the Registry Editor settings of a capture that was stopped\n" +
        "  selftest  the save and restore of the Registry Editor settings, on a throwaway key (artifacts/oracle/regedit-selftest.json)\n" +
        "  gpedit probe [--dry-run]  classic gpedit.msc UI Automation and Registry.pol order probe; needs an elevated terminal (artifacts/oracle/gpedit/probe.json)\n" +
        "  gpedit ops <file.json> [--dry-run]  a list of driver operations against classic gpedit with the oracle fixture; needs an elevated terminal\n" +
        "  gpedit matrix [--only A,B] [--case G/Id] [--resume] [--dry-run] [--list]  the full gpedit capture with goldens; needs an elevated terminal. It empties the local policy while it runs, so use a VM\n" +
        "  gpedit restore | status | selftest  undo an unfinished gpedit capture, show its backup manifest, check the session code in a sandbox\n" +
        "  services selftest | status | restore | capture --list | capture --groups L,E,P,M,A,C  read-only local Services observations\n" +
        "  secpol --help | selftest | capture | inventory | properties <family> <row> | properties-batch [--allow-elevated-reader] | fixture-e2e  read-only local policy observation or offline E2E fixtures\n" +
        "  taskschd probe  what the Task Scheduler accepts and changes, with tasks in a folder of the run (docs/parity/oracle/taskschd)\n" +
        "  taskschd capture  menus and dialogs of classic taskschd.msc (artifacts/oracle/taskschd/capture)\n" +
        "  --allow-dpi  record UI captures at a DPI other than 96 (the DPI is written into each output)";

    private static int Main(string[] args)
    {
        string command = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal)) ?? string.Empty;
        bool allowDpi = args.Contains("--allow-dpi", StringComparer.Ordinal);

        try
        {
            RepoPaths paths = RepoPaths.Locate();
            switch (command)
            {
                case "export":
                    OracleSession.Run("export", () =>
                    {
                        SeedCommand.Run(paths);
                        ExportCommand.Run(paths);
                    });
                    return 0;

                case "metrics":
                    OracleSession.Run("metrics", () =>
                    {
                        SeedCommand.Run(paths);
                        MetricsCommand.Run(paths, allowDpi);
                    });
                    return 0;

                case "dialogs":
                    OracleSession.Run("dialogs", () =>
                    {
                        SeedCommand.Run(paths);
                        DialogCapture.Run(paths, allowDpi);
                    });
                    return 0;

                case "menus":
                    OracleSession.Run("menus", () =>
                    {
                        SeedCommand.Run(paths);
                        MenuCapture.Run(paths, allowDpi);
                    });
                    return 0;

                case "import":
                    OracleSession.Run("import", () => ImportCapture.Run(paths));
                    return 0;

                case "find":
                    OracleSession.Run("find", () => FindCapture.Run(paths, allowDpi));
                    return 0;

                case "sort":
                    OracleSession.Run("sort", () => SortCapture.Run(paths, allowDpi));
                    return 0;

                case "tree-order":
                    OracleSession.Run("tree-order", () => TreeOrderCapture.Run(paths, allowDpi));
                    return 0;

                case "permissions":
                    OracleSession.Run("permissions", () => PermissionsCapture.Run(paths, allowDpi));
                    return 0;

                case "keys":
                    OracleSession.Run("keys", () =>
                    {
                        SeedCommand.Run(paths);
                        KeysCapture.Run(paths, allowDpi);
                    });
                    return 0;

                case "context":
                    OracleSession.Run("context", () =>
                    {
                        SeedCommand.Run(paths);
                        ContextCapture.Run(paths, allowDpi);
                    });
                    return 0;

                case "binary":
                    OracleSession.Run("binary", () =>
                    {
                        SeedCommand.Run(paths);
                        BinaryCapture.Run(paths, allowDpi);
                    });
                    return 0;

                case "print":
                    OracleSession.Run("print", () =>
                    {
                        SeedCommand.Run(paths);
                        PrintCapture.Run(paths, allowDpi);
                    });
                    return 0;

                case "security":
                    OracleSession.Run("security", () =>
                    {
                        SeedCommand.Run(paths);
                        SecurityCapture.Run(paths, allowDpi);
                    });
                    return 0;

                case "remote":
                    OracleSession.Run("remote", () =>
                    {
                        SeedCommand.Run(paths);
                        RemoteCapture.Run(paths, allowDpi);
                    });
                    return 0;

                case "export-range":
                    OracleSession.Run("export-range", () => ExportRangeCapture.Run(paths, allowDpi));
                    return 0;

                case "export-text":
                    OracleSession.Run("export-text", () =>
                    {
                        SeedCommand.Run(paths);
                        ExportTextCapture.Run(paths, allowDpi);
                    });
                    return 0;
                case "resource-viewers":
                    OracleSession.Run("resource-viewers", () =>
                    {
                        SeedCommand.Run(paths);
                        ResourceViewersCapture.Run(paths, allowDpi);
                    });
                    return 0;

                case "manifest":
                    // Reads the image resource only. regedit is not started, so no session or GUI lock is needed.
                    ManifestCapture.Run(paths);
                    return 0;

                case "gpedit":
                    return Gpedit.GpeditCommands.Run(paths, args);

                case "services":
                    return ServicesCommands.Run(paths, args);

                case "secpol":
                    return Secpol.SecpolCommands.Run(paths, args);

                case "taskschd":
                    return Taskschd.TaskschdCommands.Run(paths, args);

                case "cleanup":
                    return OracleSession.Cleanup(paths);

                case "selftest":
                    return SessionSelfTest.Run(paths);

                default:
                    Console.Error.WriteLine(Usage);
                    return 2;
            }
        }
        catch (OracleRefusal refusal)
        {
            Console.Error.WriteLine(refusal.Message);
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAILED ({command}): {ex}");
            return 1;
        }
    }
}
