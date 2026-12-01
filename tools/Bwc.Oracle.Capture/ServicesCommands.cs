using Bwc.Oracle.Capture.Services;
using Bwc.Oracle.Capture.Services.Session;

namespace Bwc.Oracle.Capture;

internal static class ServicesCommands
{
    internal const string Usage =
        "usage: Bwc.Oracle.Capture services <subcommand>\n" +
        "  selftest                       sandboxed observation and artifact acceptance\n" +
        "  status                         show observer capabilities and fixed legacy manifest presence\n" +
        "  restore                        refuse automatic recovery and direct manual review\n" +
        "  capture --list                 list measured observations and unmeasured effects\n" +
        "  capture --groups L             read one already-open Services console\n" +
        "  capture --groups E,P,M,A,C     inspect already-open UI; no service or MMC control";

    internal static int Run(RepoPaths repo, string[] args) => RunCore(repo, args, sandboxSelfTest: false);

    internal static int RunSandboxedSelfTest(RepoPaths repo, params string[] args) =>
        RunCore(repo, args, sandboxSelfTest: true);

    private static int RunCore(RepoPaths repo, string[] args, bool sandboxSelfTest)
    {
        string[] rest = args.SkipWhile(a => !string.Equals(a, "services", StringComparison.Ordinal)).Skip(1).ToArray();
        string sub = rest.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal)) ?? string.Empty;
        try
        {
            return sub switch
            {
                "selftest" => ServicesSelfTest.Run(repo),
                "status" when rest.Length == 1 => Status(repo, sandboxSelfTest),
                "restore" when rest.Length == 1 => Restore(repo, sandboxSelfTest),
                "capture" => Capture(repo, rest, sandboxSelfTest),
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
        catch (Exception error)
        {
            Console.Error.WriteLine($"FAILED (services {sub}): {error.GetType().Name}");
            return 1;
        }
    }

    private static int UsageError()
    {
        Console.Error.WriteLine(Usage);
        return 2;
    }

    private static int Status(RepoPaths repo, bool sandboxSelfTest)
    {
        ServicesPaths paths = CompatibilityPaths(repo, sandboxSelfTest);
        bool manifestPresent = File.Exists(paths.ManifestPath);
        Console.WriteLine("services oracle mode: read-only observation");
        Console.WriteLine("fixture lifecycle: disabled; this standalone tool does not create, start, stop, delete, or restore services");
        Console.WriteLine("MMC control: disabled; observe only one already-open local Services console");
        Console.WriteLine("protected C5 recovery state: not inspected by this tool");
        Console.WriteLine($"legacy backup manifest: {(manifestPresent ? "present" : "absent")} at fixed path; contents not read");
        return 0;
    }

    private static int Restore(RepoPaths repo, bool sandboxSelfTest)
    {
        ServicesPaths paths = CompatibilityPaths(repo, sandboxSelfTest);
        if (!File.Exists(paths.ManifestPath))
        {
            Console.WriteLine("restore: no legacy manifest at the fixed path; no operation performed");
            return 0;
        }

        Console.Error.WriteLine("refused: automatic legacy recovery is disabled; review the fixed backup and MMC state manually");
        Console.Error.WriteLine("manifest contents were not read or trusted; no SCM, process, or MMC state was changed");
        return 2;
    }

    private static ServicesPaths CompatibilityPaths(RepoPaths repo, bool sandboxSelfTest) =>
        sandboxSelfTest ? ServicesPaths.ForSandbox(repo, "compatibility") : ServicesPaths.Real(repo);

    private static int Capture(RepoPaths repo, string[] args, bool sandboxSelfTest)
    {
        if (args.Length == 2 && args[1] == "--list")
        {
            Console.WriteLine("Services observations (no SCM or MMC action is triggered by --list):");
            foreach (string line in ServicesCasesLE.ListCases) Console.WriteLine("  " + line);
            foreach (string line in ServicesCasesPMAC.ListCases) Console.WriteLine("  " + line);
            return 0;
        }

        if (args.Length != 3 || args[1] != "--groups") return UsageError();
        string[] groups = args[2].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(group => group.ToUpperInvariant()).Distinct(StringComparer.Ordinal).ToArray();
        if (groups.Length == 0 || groups.Any(group => group is not ("L" or "E" or "P" or "M" or "A" or "C"))) return UsageError();
        string captureId = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture)
            + "-" + Guid.NewGuid().ToString("N")[..8];
        string outputRoot = sandboxSelfTest
            ? Path.Combine(repo.Root, "artifacts", "oracle", "services", "selftest", "command")
            : Path.Combine(repo.Root, "artifacts", "oracle", "services", "live");
        string output = Path.Combine(outputRoot, captureId + ".json");
        if (sandboxSelfTest && groups.Contains("L", StringComparer.Ordinal))
        {
            if (groups.Length != 1)
            {
                Console.Error.WriteLine("sandbox L shape case accepts only the L group");
                return 2;
            }
            ServicesDriver.CaptureSandboxedListShape(output);
            return 0;
        }

        if (groups.Contains("L", StringComparer.Ordinal))
        {
            ServicesDriver.CaptureReadOnly(output, groups);
        }
        else
        {
            ServicesDriver.CaptureUnmeasuredGroups(output, groups, sandboxSelfTest);
        }

        return 0;
    }
}
