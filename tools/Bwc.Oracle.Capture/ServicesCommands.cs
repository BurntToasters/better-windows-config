using Bwc.Oracle.Capture.Services;
using Bwc.Oracle.Capture.Services.Session;
using SessionGuards = Bwc.Oracle.Capture.Gpedit.Session.SessionGuards;

namespace Bwc.Oracle.Capture;

internal static class ServicesCommands
{
    internal const string Usage =
        "usage: Bwc.Oracle.Capture services <subcommand>\n" +
        "  selftest                       sandboxed session acceptance, no SCM writes or MMC\n" +
        "  status                         inspect the backup manifest without trusting it for writes\n" +
        "  restore                        refuse live restoration; manual review is required\n" +
        "  capture --list                 list L read-only observation and blocked E status\n" +
        "  capture --groups L             observe one already-open Services console read-only\n" +
        "  capture --groups E             refused until protected C5 fixture integration";

    internal static int Run(RepoPaths repo, string[] args)
    {
        string[] rest = args.SkipWhile(a => !string.Equals(a, "services", StringComparison.Ordinal)).Skip(1).ToArray();
        string sub = rest.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal)) ?? string.Empty;
        try
        {
            return sub switch
            {
                "selftest" => ServicesSelfTest.Run(repo),
                "status" => Status(repo),
                "restore" => Restore(repo),
                "capture" => Capture(repo, rest),
                _ => UsageError(),
            };
        }
        catch (ServicesRefusal refusal)
        {
            Console.Error.WriteLine(refusal.Message);
            return 2;
        }
        catch (ServicesRestoreException failure)
        {
            Console.Error.WriteLine(failure.Message);
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAILED (services {sub}): {ex}");
            return 1;
        }
    }

    private static int UsageError()
    {
        Console.Error.WriteLine(Usage);
        return 2;
    }

    private static int Status(RepoPaths repo)
    {
        ServicesPaths paths = ServicesPaths.Real(repo);
        Console.WriteLine($"elevated: {(SessionGuards.IsElevated() ? "yes" : "no")}");
        Console.WriteLine($"manifest: {paths.ManifestPath}");
        if (!File.Exists(paths.ManifestPath))
        {
            Console.WriteLine("backup: none (no manifest). Read-only L observation may run.");
            return 0;
        }

        try
        {
            ServicesManifest manifest = ServicesManifest.Read(paths.ManifestPath);
            manifest.ValidateFor(paths);
            Console.WriteLine("backup: EXISTS; automatic live restoration is disabled and the manifest is not trusted for elevated writes.");
            Console.WriteLine($"  written by: services {manifest.Command} at {manifest.CreatedUtc}");
            Console.WriteLine($"  MMC state backup: {paths.MmcBackupDir} ({manifest.MmcState.Kind}, {manifest.MmcState.FileCount} files)");
            Console.WriteLine($"  redacted service records: {manifest.Services.Count}");
            Console.WriteLine("  review the fixed MMC state and backup manually; no service command lines are displayed");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"backup: manifest EXISTS but cannot be trusted: {ex.GetType().Name}: {ex.Message}");
            Console.WriteLine("  automatic live restoration is disabled; inspect the fixed MMC state and backup manually");
            return 1;
        }
    }

    private static int Restore(RepoPaths repo)
    {
        ServicesPaths paths = ServicesPaths.Real(repo);
        if (!File.Exists(paths.ManifestPath))
        {
            Console.WriteLine($"restore: nothing to restore (no manifest at {paths.ManifestPath})");
            return 0;
        }

        Console.Error.WriteLine("refused: automatic live restoration is disabled until protected C5 fixture ownership is integrated.");
        Console.Error.WriteLine($"  Inspect the manifest and verified backup at {paths.BackupDir}.");
        Console.Error.WriteLine($"  Manually review only the fixed Services MMC state at {paths.MmcStatePath}; do not use manifest data to control services or processes.");
        return 2;
    }

    private static int Capture(RepoPaths repo, string[] args)
    {
        if (args.Contains("--list", StringComparer.Ordinal))
        {
            Console.WriteLine("Services capture cases (read only; no backup, service changes, MMC launch/close, or artifact):");
            foreach (string line in ServicesCasesLE.ListCases) Console.WriteLine("  " + line);
            return 0;
        }

        int groupsIndex = Array.IndexOf(args, "--groups");
        if (groupsIndex < 0 || groupsIndex + 1 >= args.Length) return UsageError();
        string[] groups = args[groupsIndex + 1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(group => group.ToUpperInvariant()).Distinct(StringComparer.Ordinal).ToArray();
        if (groups.Length == 0 || groups.Any(group => group is not ("L" or "E"))) return UsageError();
        if (groups.Contains("E", StringComparer.Ordinal))
        {
            Console.Error.WriteLine("refused: E requires the protected C5 fixture adapter; this build performs no live service mutations and records no E cases.");
            return 2;
        }
        if (!groups.Contains("L", StringComparer.Ordinal)) return UsageError();

        string run = DateTime.UtcNow.ToString("yyyyMMddTHHmmssZ") + "-" + Guid.NewGuid().ToString("N")[..8];
        string output = Path.Combine(ServicesPaths.Real(repo).OutputDir, "live", run + ".json");
        ServicesDriver.CaptureReadOnly(output);
        return 0;
    }
}
