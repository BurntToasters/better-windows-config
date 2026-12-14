// Command parsing failure cases considered before implementation:
// - --skip belongs to inventory only; capture, properties and every other subcommand must refuse it, and a second --skip or a --skip=value form must not be guessed.
// - An empty list, an empty name (a doubled or trailing comma), an unknown or differently cased name, and a repeated name are usage errors with exit status 2.
// - The tree and the view walk cannot be skipped; naming them is refused with a message that says why, never silently ignored.
// - Skipping list-headers-rows makes cell values and native counts meaningless; they are skipped with it and listed as implied, never read.
// - The hidden fixture host runs only the exact documented-nowhere form with a positive parent pid and a bounded lifetime, is absent from Usage, and takes no GUI lock because its parent holds it.
// - Command parsing must never reach the desktop: selftest only parses and reads no console state.

using System.Text.Json.Nodes;
using System.Text.Json;

namespace Bwc.Oracle.Capture.Secpol;

internal static class SecpolCommands
{
    internal const string Usage =
        "usage: Bwc.Oracle.Capture secpol <subcommand>\n" +
        "  --help | -h | help   show this help\n" +
        "  selftest             check the command boundary without inspecting the desktop or security state\n" +
        "  capture              observe current UIA tree and lists in an already-open local Security Policy MMC; no navigation or control\n" +
        "  inventory [--skip <family>[,<family>...]]  temporarily expand/select only tree nodes, capture each path's result list, then restore tree view state\n" +
        "                       UIA time bounds are checked between synchronous calls; a stalled native call may need process termination, leaving restoration unverified\n" +
        "                       if the console exits or stops responding the run stops, writes a target-lost artifact with the read in progress, and exits 1\n" +
        "                       --skip leaves a read family unread and records it as skipped by operator (such a run is never complete): list-headers-rows (implies cell-values and native-list-count), cell-values, native-list-count, control-text, frame-commands\n" +
        "                       the tree and view-walk families cannot be skipped\n" +
        "  properties <family> <exact-row-caption>  open only the selected row's exact Properties sheet and dismiss it with Cancel\n" +
        "                       family: password | lockout | basic-audit | advanced-audit | global-object-access | public-key-auto-enrollment | security-options | user-rights\n" +
        "  properties-batch [--allow-elevated-reader]  bounded fixed-family row inventory; observes Properties sheets, Cancels each, restores initial UI state\n" +
        "                       standard-integrity by default; the flag only reads an already-elevated console and never launches/elevates a process\n" +
        "                       records skipped/unsupported rows and stops if restoration fails\n" +
        "  fixture-e2e          run offline inventory, native-list mismatch, Properties and batch safety fixtures; does not inspect secpol.msc\n" +
        "Capture output: artifacts/oracle/secpol/live/<capture-id>.json\n" +
        "Inventory output: artifacts/oracle/secpol/inventory/<capture-id>.json\n" +
        "Properties output: artifacts/oracle/secpol/properties/<capture-id>.json\n" +
        "Properties batch output: artifacts/oracle/secpol/properties-batch/<capture-id>.json\n" +
        "Fixture outputs: artifacts/oracle/secpol/fixture-e2e/secpol-inventory-fixture.json, secpol-properties-fixture.json, secpol-properties-batch-fixture.json";

    internal enum Command
    {
        Help,
        SelfTest,
        Capture,
        Inventory,
        Properties,
        PropertiesBatch,
        PropertiesBatchElevatedReader,
        FixtureE2e,
        FixtureHost,
    }

    internal static int Run(RepoPaths repo, string[] args)
    {
        string[] rest = args.SkipWhile(argument => !string.Equals(argument, "secpol", StringComparison.Ordinal)).Skip(1).ToArray();
        string subcommand = rest.FirstOrDefault() ?? string.Empty;
        if (!TryParse(rest, out Command command, out SecpolReadSkip skip, out string? parseError))
        {
            if (parseError is not null) Console.Error.WriteLine("secpol: " + parseError);
            Console.Error.WriteLine(Usage);
            return 2;
        }

        try
        {
            return command switch
            {
                Command.Help => PrintHelp(),
                Command.SelfTest => SecpolSelfTest.Run(repo),
                Command.Capture => GuiLock.Run(() => SecpolCapture.CaptureReadOnly(repo)),
                Command.Inventory => GuiLock.Run(() => SecpolInventory.Capture(repo, skip)),
                Command.Properties => GuiLock.Run(() => SecpolProperties.CaptureReadOnly(repo, rest[1], rest[2])),
                Command.PropertiesBatch => GuiLock.Run(() => SecpolProperties.CaptureBatchReadOnly(repo, allowElevatedReader: false)),
                Command.PropertiesBatchElevatedReader => GuiLock.Run(() => SecpolProperties.CaptureBatchReadOnly(repo, allowElevatedReader: true)),
                Command.FixtureE2e => GuiLock.Run(() => RunFixtures(repo)),
                Command.FixtureHost => SecpolInventoryFixture.RunHost(int.Parse(rest[2], System.Globalization.CultureInfo.InvariantCulture),
                    int.Parse(rest[4], System.Globalization.CultureInfo.InvariantCulture)),
                _ => 2,
            };
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"FAILED (secpol {subcommand}): {error.GetType().Name}: {error.Message}");
            return 1;
        }
    }

    private static int PrintHelp()
    {
        Console.WriteLine(Usage);
        return 0;
    }

    private static int RunFixtures(RepoPaths repo)
    {
        int inventory = SecpolInventoryFixture.Run(repo);
        int properties = SecpolPropertiesFixture.Run(repo);
        return inventory == 0 && properties == 0 ? 0 : 1;
    }

    internal static bool TryParse(IReadOnlyList<string> args, out Command command, out SecpolReadSkip skip, out string? error)
    {
        skip = SecpolReadSkip.None;
        error = null;
        if (args.Count > 1 && args[0] == "inventory")
        {
            command = default;
            if (args.Count == 3 && args[1] == "--skip")
            {
                if (!SecpolReadSkip.TryParse(args[2], out skip, out string skipError))
                {
                    error = skipError;
                    return false;
                }
                command = Command.Inventory;
                return true;
            }
            error = args[1] == "--skip"
                ? "--skip takes exactly one comma-separated list of read families"
                : $"inventory accepts only --skip <family>[,<family>...], not '{args[1]}'";
            return false;
        }
        return TryParse(args, out command);
    }

    internal static bool TryParse(IReadOnlyList<string> args, out Command command)
    {
        if (args.Count == 5 && args[0] == "fixture-host" && args[1] == "--parent" && int.TryParse(args[2], out int parent) && parent > 0
            && args[3] == "--max-seconds" && int.TryParse(args[4], out int seconds) && seconds is >= 1 and <= 300)
        {
            command = Command.FixtureHost;
            return true;
        }
        if (args.Count == 1 && args[0] is "--help" or "-h" or "help")
        {
            command = Command.Help;
            return true;
        }
        if (args.Count == 1 && args[0] == "selftest")
        {
            command = Command.SelfTest;
            return true;
        }
        if (args.Count == 1 && args[0] == "capture")
        {
            command = Command.Capture;
            return true;
        }
        if (args.Count == 1 && args[0] == "inventory")
        {
            command = Command.Inventory;
            return true;
        }
        if (args.Count == 1 && args[0] == "fixture-e2e")
        {
            command = Command.FixtureE2e;
            return true;
        }
        if (args.Count == 1 && args[0] == "properties-batch")
        {
            command = Command.PropertiesBatch;
            return true;
        }
        if (args.Count == 2 && args[0] == "properties-batch" && args[1] == "--allow-elevated-reader")
        {
            command = Command.PropertiesBatchElevatedReader;
            return true;
        }
        if (args.Count == 3 && args[0] == "properties" && SecpolProperties.IsValidRequest(args[1], args[2]))
        {
            command = Command.Properties;
            return true;
        }

        command = default;
        return false;
    }
}

internal static class SecpolSelfTest
{
    // Failure modes considered before implementation: an unknown or mutating command can route to capture;
    // extra capture options can expand its behavior; and selftest can accidentally inspect live MMC or security state.
    internal static int Run(RepoPaths repo)
    {
        var checks = new JsonArray();
        bool allPass = true;

        void Check(string name, bool pass)
        {
            checks.Add(new JsonObject { ["check"] = name, ["pass"] = pass });
            allPass &= pass;
            Console.WriteLine($"selftest: {(pass ? "PASS" : "FAIL")} {name}");
        }

        Check("help is a distinct command", SecpolCommands.TryParse(["--help"], out _));
        Check("selftest is a distinct command", SecpolCommands.TryParse(["selftest"], out _));
        Check("capture has no option-bearing form", !SecpolCommands.TryParse(["capture", "--apply"], out _));
        Check("mutating recovery command is not accepted", !SecpolCommands.TryParse(["restore"], out _));
        Check("capture must be the exact read-only subcommand", SecpolCommands.TryParse(["capture"], out _));
        Check("tree inventory is a separate explicit command", SecpolCommands.TryParse(["inventory"], out _));
        bool Skips(string[] args, out SecpolReadSkip parsed, out string? parseError) =>
            SecpolCommands.TryParse(args, out SecpolCommands.Command parsedCommand, out parsed, out parseError)
            && parsedCommand == SecpolCommands.Command.Inventory;
        Check("inventory --skip accepts one skippable family", Skips(["inventory", "--skip", "cell-values"], out SecpolReadSkip oneSkip, out _)
            && oneSkip.Requested.SequenceEqual([SecpolReadFamily.CellValues]) && oneSkip.Implied.Count == 0);
        Check("inventory --skip accepts several families in any order", Skips(["inventory", "--skip", "frame-commands,control-text,native-list-count"], out SecpolReadSkip manySkip, out _)
            && manySkip.Requested.Count == 3 && manySkip.Contains(SecpolReadFamily.FrameCommands) && manySkip.Contains(SecpolReadFamily.ControlText));
        Check("skipping list-headers-rows implies cell-values and native-list-count", Skips(["inventory", "--skip", "list-headers-rows"], out SecpolReadSkip impliedSkip, out _)
            && impliedSkip.Requested.Count == 1 && impliedSkip.Implied.Count == 2
            && impliedSkip.Contains(SecpolReadFamily.CellValues) && impliedSkip.Contains(SecpolReadFamily.NativeListCount));
        Check("an explicit dependent family is not listed twice as implied", Skips(["inventory", "--skip", "list-headers-rows,cell-values"], out SecpolReadSkip dependentSkip, out _)
            && dependentSkip.Requested.Count == 2 && dependentSkip.Implied.SequenceEqual([SecpolReadFamily.NativeListCount]));
        Check("tree cannot be skipped and the refusal says so", !Skips(["inventory", "--skip", "tree"], out _, out string? treeError)
            && treeError?.Contains("cannot skip 'tree'", StringComparison.Ordinal) == true);
        Check("view-walk cannot be skipped", !Skips(["inventory", "--skip", "cell-values,view-walk"], out _, out string? walkError)
            && walkError?.Contains("cannot skip 'view-walk'", StringComparison.Ordinal) == true);
        Check("an unknown family is refused", !Skips(["inventory", "--skip", "rows"], out _, out string? unknownError)
            && unknownError?.Contains("unknown family 'rows'", StringComparison.Ordinal) == true);
        Check("family names are case sensitive", !Skips(["inventory", "--skip", "Cell-Values"], out _, out _));
        Check("an empty family list is refused", !Skips(["inventory", "--skip", ""], out _, out _));
        Check("an empty family name is refused", !Skips(["inventory", "--skip", "cell-values,"], out _, out _)
            && !Skips(["inventory", "--skip", ",cell-values"], out _, out _) && !Skips(["inventory", "--skip", "cell-values,,control-text"], out _, out _));
        Check("a repeated family is refused", !Skips(["inventory", "--skip", "control-text,control-text"], out _, out string? repeatError)
            && repeatError?.Contains("more than once", StringComparison.Ordinal) == true);
        Check("--skip without a list or with a second --skip is refused", !Skips(["inventory", "--skip"], out _, out _)
            && !Skips(["inventory", "--skip", "cell-values", "--skip", "control-text"], out _, out _)
            && !Skips(["inventory", "--skip=cell-values"], out _, out _));
        Check("--skip is refused for every other subcommand", !SecpolCommands.TryParse(["capture", "--skip", "cell-values"], out _, out _, out _)
            && !SecpolCommands.TryParse(["properties-batch", "--skip", "cell-values"], out _, out _, out _)
            && !SecpolCommands.TryParse(["fixture-e2e", "--skip", "cell-values"], out _, out _, out _)
            && !SecpolCommands.TryParse(["selftest", "--skip", "cell-values"], out _, out _, out _));
        Check("plain inventory skips nothing", SecpolCommands.TryParse(["inventory"], out SecpolCommands.Command plainCommand, out SecpolReadSkip plainSkip, out _)
            && plainCommand == SecpolCommands.Command.Inventory && !plainSkip.Any);
        Check("the fixture host accepts only its exact bounded form and is absent from Usage",
            SecpolCommands.TryParse(["fixture-host", "--parent", "1234", "--max-seconds", "60"], out SecpolCommands.Command hostCommand)
            && hostCommand == SecpolCommands.Command.FixtureHost
            && !SecpolCommands.TryParse(["fixture-host"], out _)
            && !SecpolCommands.TryParse(["fixture-host", "--parent", "0", "--max-seconds", "60"], out _)
            && !SecpolCommands.TryParse(["fixture-host", "--parent", "1234", "--max-seconds", "0"], out _)
            && !SecpolCommands.TryParse(["fixture-host", "--parent", "1234", "--max-seconds", "301"], out _)
            && !SecpolCommands.TryParse(["fixture-host", "--parent", "x", "--max-seconds", "60"], out _)
            && !SecpolCommands.Usage.Contains("fixture-host", StringComparison.Ordinal));
        Check("Properties accepts one supported family and exact row", SecpolCommands.TryParse(["properties", "password", "Minimum password length"], out SecpolCommands.Command propertiesCommand)
            && propertiesCommand == SecpolCommands.Command.Properties);
        Check("Properties rejects unsupported families", !SecpolCommands.TryParse(["properties", "arbitrary", "Anything"], out _));
        Check("Properties rejects an empty row", !SecpolCommands.TryParse(["properties", "password", " "], out _));
        Check("Properties rejects extra actions", !SecpolCommands.TryParse(["properties", "password", "Minimum password length", "--apply"], out _));
        Check("Properties batch is one explicit read-only command", SecpolCommands.TryParse(["properties-batch"], out SecpolCommands.Command batchCommand)
            && batchCommand == SecpolCommands.Command.PropertiesBatch);
        Check("elevated reader opt-in applies only to explicit batch", SecpolCommands.TryParse(["properties-batch", "--allow-elevated-reader"], out SecpolCommands.Command elevatedBatchCommand)
            && elevatedBatchCommand == SecpolCommands.Command.PropertiesBatchElevatedReader);
        Check("elevated reader opt-in is rejected for capture", !SecpolCommands.TryParse(["capture", "--allow-elevated-reader"], out _));
        Check("elevated reader opt-in rejects extra or mutating arguments", !SecpolCommands.TryParse(["properties-batch", "--allow-elevated-reader", "--apply"], out _));
        Check("Properties batch rejects arbitrary row or action arguments", !SecpolCommands.TryParse(["properties-batch", "--apply"], out _));

        string machine = Environment.MachineName;
        string currentUser = Environment.UserName;
        string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? string.Empty;
        var redactionProbe = new JsonObject
        {
            ["processArchitecture"] = "ARM64",
            ["search"] = "search",
            ["architectureText"] = "Architecture",
            ["machineToken"] = $"before {machine.ToLowerInvariant()} after",
            ["embeddedMachineSubstring"] = $"{machine}hitecture {machine}search",
            ["userToken"] = $"before {currentUser.ToLowerInvariant()} after",
            ["sidToken"] = sid,
        };
        using JsonDocument redactedProbe = JsonDocument.Parse(SecpolRedactor.RedactJson(redactionProbe.ToJsonString()));
        JsonElement redactedRoot = redactedProbe.RootElement;
        string? ProbeValue(string key) => redactedRoot.TryGetProperty(key, out JsonElement value)
            && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        bool keysPreserved = ProbeValue("processArchitecture") == "ARM64" && ProbeValue("search") == "search";
        Check("Secpol redaction preserves JSON property keys and Architecture/search text", keysPreserved
            && ProbeValue("architectureText") == "Architecture");
        Check("Secpol redaction matches a full computer token only", ProbeValue("machineToken") == "before <COMPUTER> after"
            && ProbeValue("embeddedMachineSubstring") == $"{machine}hitecture {machine}search");
        Check("Secpol redaction masks a full user token", ProbeValue("userToken") is "before <USER> after" or "before <COMPUTER> after");
        Check("Secpol redaction masks the SID", sid.Length == 0 || ProbeValue("sidToken") == "<SID>");

        JsonObject report = new()
        {
            ["schemaVersion"] = 1,
            ["tool"] = "secpol-oracle-selftest",
            ["result"] = allPass ? "pass" : "fail",
            ["checks"] = checks,
            ["liveMmcInspected"] = false,
            ["securityStateRead"] = false,
            ["securityStateChanged"] = false,
            ["machineObservation"] = "not run by selftest",
        };

        string output = Path.Combine(repo.Root, "artifacts", "oracle", "secpol", "selftest", "secpol-selftest.json");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        string temp = output + ".tmp";
        File.WriteAllText(temp, report.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
        File.Move(temp, output, overwrite: true);
        Console.WriteLine($"selftest artifact: {output}");
        return allPass ? 0 : 1;
    }
}
