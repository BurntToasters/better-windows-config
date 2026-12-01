using System.Text.Json;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace Bwc.E2E.Services;

/// <summary>The isolated seed and journal for one Services GUI run.</summary>
internal sealed class ServicesSandbox
{
    private ServicesSandbox(string scope)
    {
        DataRoot = GuiGate.Config.DataRootFor(scope);
        SeedPath = Path.Combine(DataRoot, "services-seed.json");
        JournalPath = Path.Combine(DataRoot, "services-journal.jsonl");
        ServiceNames =
        [
            $"BwcE2E-{GuiGate.Config.RunId}-1",
            $"BwcE2E-{GuiGate.Config.RunId}-2",
        ];
        if (File.Exists(JournalPath))
        {
            File.Delete(JournalPath);
        }

        string settingsDirectory = Path.GetDirectoryName(SettingsPath)!;
        if (Directory.Exists(settingsDirectory))
        {
            Directory.Delete(settingsDirectory, recursive: true);
        }

        WriteSeed();
        File.WriteAllText(JournalPath, string.Empty);
    }

    internal string DataRoot { get; }

    internal string SeedPath { get; }

    internal string JournalPath { get; }

    internal IReadOnlyList<string> ServiceNames { get; }

    internal string SettingsPath => Path.Combine(DataRoot, "services", "settings.json");

    internal string SeedStatus()
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(SeedPath));
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("services", out JsonElement services) ||
                services.ValueKind != JsonValueKind.Array)
            {
                return "seed is invalid (the services array is missing)";
            }

            JsonElement[] entries = services.EnumerateArray().ToArray();
            if (entries.Length != ServiceNames.Count)
            {
                return $"seed is invalid (expected {ServiceNames.Count} services, found {entries.Length})";
            }

            string[] requiredStrings = ["name", "displayName", "description", "state", "startMode", "account", "binaryPath"];
            for (int index = 0; index < entries.Length; index++)
            {
                JsonElement entry = entries[index];
                if (entry.ValueKind != JsonValueKind.Object)
                {
                    return $"seed is invalid (service entry {index + 1} is not an object)";
                }

                foreach (string field in requiredStrings)
                {
                    if (!entry.TryGetProperty(field, out JsonElement value) || value.ValueKind != JsonValueKind.String)
                    {
                        return $"seed is invalid (service entry {index + 1} lacks string field '{field}')";
                    }
                }

                if (!entry.TryGetProperty("accepts", out JsonElement accepts) || accepts.ValueKind != JsonValueKind.Array)
                {
                    return $"seed is invalid (service entry {index + 1} lacks the accepts array)";
                }

                if (accepts.EnumerateArray().Any(value => value.ValueKind != JsonValueKind.String))
                {
                    return $"seed is invalid (service entry {index + 1} has a non-string accepted control)";
                }

                if (entry.GetProperty("state").GetString() != "Stopped" || entry.GetProperty("startMode").GetString() != "Manual")
                {
                    return $"seed is invalid (service entry {index + 1} has an unsupported state or start mode)";
                }

                if (!string.Equals(entries[index].GetProperty("name").GetString(), ServiceNames[index], StringComparison.Ordinal))
                {
                    return $"seed is invalid (service entry {index + 1} has an unexpected fixture name)";
                }
            }

            return $"seed is readable and valid ({entries.Length} fixture services; required fields present)";
        }
        catch (UnauthorizedAccessException)
        {
            return "seed is unreadable (access denied)";
        }
        catch (IOException)
        {
            return "seed is unreadable (I/O error or missing file)";
        }
        catch (JsonException)
        {
            return "seed is invalid (JSON could not be parsed)";
        }
    }

    internal static ServicesSandbox Create(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new ServicesSandbox("services-" + name);
    }

    internal IReadOnlyDictionary<string, string> Environment()
    {
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [E2EConfig.DataRootEnvironmentVariable] = DataRoot,
            ["BWC_E2E_SCM_FAKE"] = SeedPath,
            ["BWC_E2E_SCM_JOURNAL"] = JournalPath,
            ["BWC_E2E_SCM_RUN_ID"] = GuiGate.Config.RunId,
        };
    }

    internal IReadOnlyList<string> JournalOperations()
    {
        if (!File.Exists(JournalPath))
        {
            return [];
        }

        return File.ReadLines(JournalPath)
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Select(line => JsonDocument.Parse(line).RootElement.GetProperty("operation").GetString() ?? string.Empty)
            .ToArray();
    }

    private void WriteSeed()
    {
        object[] services = ServiceNames.Select((name, index) => (object)new
        {
            name,
            displayName = index == 0 ? "Fixture Alpha" : "Fixture Beta",
            description = "E2E fixture service",
            state = "Stopped",
            startMode = "Manual",
            account = "NT AUTHORITY\\LocalService",
            binaryPath = "fixture-service.exe",
            accepts = Array.Empty<string>(),
        }).ToArray();
        File.WriteAllText(SeedPath, JsonSerializer.Serialize(new { services }));
    }
}

/// <summary>One launched Services tool and the UI Automation handles used by the scaffold tests.</summary>
internal sealed class ServicesRun : IDisposable
{
    internal const string RootId = "ServicesRoot";
    internal const string ListId = "ServicesList";
    internal const string LocalRootName = "Services (Local)";
    internal const string AppUserModelId = "BetterWindowsConfig.Services";

    private readonly ServicesSandbox _sandbox;

    private ServicesRun(AppSession session, ServicesSandbox sandbox)
    {
        Session = session;
        _sandbox = sandbox;
    }

    internal AppSession Session { get; }

    internal static ServicesRun Open(string name, ServicesSandbox sandbox)
    {
        E2EConfig config = GuiGate.Config;
        config.EnsureServicesExecutableExists();
        var session = new AppSession(config, config.ServicesExePath, environment: sandbox.Environment());
        var run = new ServicesRun(session, sandbox);
        try
        {
            _ = session.WaitForElement(RootId, TimeSpan.FromSeconds(20));
            if (!WaitUntil(() => run.ServiceNames().Count == sandbox.ServiceNames.Count, TimeSpan.FromSeconds(20)))
            {
                int actualCount = run.ServiceNames().Count;
                throw new TimeoutException(
                    $"The Services list showed {actualCount} of {sandbox.ServiceNames.Count} seeded rows for '{name}'; {sandbox.SeedStatus()}.");
            }

            return run;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    internal bool HasLocalRoot()
    {
        AutomationElement? root = Session.Window.FindFirstDescendant(cf => cf.ByName(LocalRootName));
        return root is not null;
    }

    internal bool HasOnlyExitMenu()
    {
        return Session.Find("MenuCommand_59002") is null
            && Session.Find("MenuCommand_59003") is null
            && Session.Find("MenuCommand_59004") is null;
    }

    internal bool HasProcessAppUserModelId(TimeSpan timeout)
    {
        string expected = "AppUserModelID: " + AppUserModelId;
        return WaitUntil(() =>
        {
            string folder = Path.Combine(_sandbox.DataRoot, "services", "logs");
            if (!Directory.Exists(folder))
            {
                return false;
            }

            foreach (string file in Directory.EnumerateFiles(folder, "log-*.txt"))
            {
                try
                {
                    if (File.ReadAllText(file).Contains(expected, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
                catch (IOException)
                {
                }
            }

            return false;
        }, timeout);
    }

    internal IReadOnlyList<string> ServiceNames()
    {
        AutomationElement? list = Session.Find(ListId);
        return list?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
            .Select(item => item.Name ?? string.Empty)
            .Where(name => name.Length > 0)
            .ToArray() ?? [];
    }

    public void Dispose() => Session.Dispose();

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        do
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(100);
        }
        while (DateTime.UtcNow < deadline);

        return condition();
    }
}
