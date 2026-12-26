using System.Text.Json;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace Bwc.E2E.Services;

/// <summary>A service row in one isolated fake SCM seed.</summary>
internal sealed record ServicesFixture(string DisplayName)
{
    internal string? ServiceNameOverride { get; init; }

    internal string Description { get; init; } = "E2E fixture service";

    internal string State { get; init; } = "Stopped";

    internal string StartMode { get; init; } = "Manual";

    internal string Account { get; init; } = "NT AUTHORITY\\LocalService";

    internal string BinaryPath { get; init; } = "fixture-service.exe";

    internal string[] Accepts { get; init; } = [];

    internal string[] DependsOn { get; init; } = [];

    internal bool Denied { get; init; }

    internal int ConfigurationReadError { get; init; }

    internal int StatusReadError { get; init; }

    internal int StartMs { get; init; }

    internal int StopMs { get; init; }

    internal int PauseMs { get; init; } = 1000;

    internal int WaitHintMs { get; init; } = 1000;

    internal int StartError { get; init; }

    internal int StartExitCode { get; init; }

    internal string[] HangOn { get; init; } = [];

    /// <summary>The delayed flag as Windows stores it, also for a service that is not Automatic.</summary>
    internal bool DelayedStart { get; init; }

    internal bool InteractWithDesktop { get; init; }

    internal bool HasStartTrigger { get; init; }

    internal ServicesRecoveryFixture? Recovery { get; init; }

    internal bool FixedCheckpoint { get; init; }

    internal int ReportDelayMs { get; init; }

    internal string[] Refuses { get; init; } = [];

    /// <summary>The state changes without a control. The time starts when the stop plan lists the service.</summary>
    internal ServicesOwnChange? ChangesItself { get; init; }

    internal bool EndsOnStart { get; init; }

    internal int PartialUpdateError { get; init; }

    internal bool ChangeDenied { get; init; }

    internal bool GrantLogonRight { get; init; }

    internal string[] UnknownAccounts { get; init; } = [];
}

internal sealed record ServicesOwnChange(string To, int AfterMs);

internal sealed record ServicesRecoveryFixture(params (string Kind, int DelayMs)[] Actions)
{
    internal int ResetPeriodMs { get; init; }

    internal string? Command { get; init; }
}

internal sealed record ServicesRemoteComputerFixture(string ComputerName, IReadOnlyList<ServicesFixture> Services)
{
    /// <summary>The time one read of the service list takes. The fake does not end it early on Cancel.</summary>
    internal int EnumerateMs { get; init; }
}

internal sealed record ServicesJournalCall(string Operation, string? ComputerName, string? ServiceName);

/// <summary>The isolated seed and journal for one Services GUI run.</summary>
internal sealed class ServicesSandbox
{
    internal const string AccountPickerModeEnvironmentVariable = "BWC_E2E_SERVICE_ACCOUNT_PICKER_MODE";

    private ServicesSandbox(
        string scope,
        IReadOnlyList<ServicesFixture> fixtures,
        IReadOnlyList<ServicesRemoteComputerFixture>? remoteComputers = null)
    {
        DataRoot = GuiGate.Config.DataRootFor(scope);
        SeedPath = Path.Combine(DataRoot, "services-seed.json");
        JournalPath = Path.Combine(DataRoot, "services-journal.jsonl");
        Fixtures = fixtures;
        ServiceNames = fixtures.Select((fixture, index) => fixture.ServiceNameOverride ?? $"BwcE2E-{GuiGate.Config.RunId}-{index + 1}")
            .ToArray();
        RemoteComputers = remoteComputers ?? [];
        RemoteServiceNames = RemoteComputers.ToDictionary(
            remote => remote.ComputerName,
            remote => (IReadOnlyList<string>)remote.Services.Select((fixture, index) =>
                fixture.ServiceNameOverride ?? $"BwcE2E-{GuiGate.Config.RunId}-R{index + 1}").ToArray(),
            StringComparer.OrdinalIgnoreCase);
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

    internal IReadOnlyList<ServicesFixture> Fixtures { get; }

    internal IReadOnlyList<string> DisplayNames => Fixtures.Select(fixture => fixture.DisplayName).ToArray();

    internal IReadOnlyList<string> ServiceNames { get; }

    internal IReadOnlyList<ServicesRemoteComputerFixture> RemoteComputers { get; }

    internal IReadOnlyDictionary<string, IReadOnlyList<string>> RemoteServiceNames { get; }

    internal string SettingsPath => Path.Combine(DataRoot, "services", "settings.json");

    internal string SeedStatus()
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(SeedPath));
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("services", out JsonElement services) ||
                services.ValueKind != JsonValueKind.Array)
            {
                return "seed is invalid (the services array is missing)";
            }

            JsonElement[] entries = services.EnumerateArray().ToArray();
            if (entries.Length != Fixtures.Count)
            {
                return $"seed is invalid (expected {Fixtures.Count} services, found {entries.Length})";
            }

            for (int index = 0; index < entries.Length; index++)
            {
                JsonElement entry = entries[index];
                if (entry.ValueKind != JsonValueKind.Object ||
                    !entry.TryGetProperty("name", out JsonElement name) || name.GetString() != ServiceNames[index] ||
                    !entry.TryGetProperty("accepts", out JsonElement accepts) || accepts.ValueKind != JsonValueKind.Array)
                {
                    return $"seed is invalid (service entry {index + 1} does not match its run-specific fixture)";
                }
            }

            return $"seed is readable and valid ({entries.Length} run-specific fixture service(s))";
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

    internal static ServicesSandbox Create(string name, params ServicesFixture[] fixtures)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ServicesFixture[] chosen = fixtures.Length > 0
            ? fixtures
            : [new ServicesFixture("Fixture Alpha"), new ServicesFixture("Fixture Beta")];
        return new ServicesSandbox("services-" + name, chosen);
    }

    internal static ServicesSandbox CreateWithRemote(
        string name,
        IReadOnlyList<ServicesFixture> localServices,
        params ServicesRemoteComputerFixture[] remoteComputers)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(localServices);
        return new ServicesSandbox("services-" + name, localServices, remoteComputers);
    }

    internal IReadOnlyDictionary<string, string> Environment(string? connectTarget = null)
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [E2EConfig.DataRootEnvironmentVariable] = DataRoot,
            ["BWC_E2E_SCM_FAKE"] = SeedPath,
            ["BWC_E2E_SCM_JOURNAL"] = JournalPath,
            ["BWC_E2E_SCM_RUN_ID"] = GuiGate.Config.RunId,
            ["BWC_E2E_CONNECT_TARGET"] = connectTarget ?? string.Empty,
        };
        return variables;
    }

    internal IReadOnlyList<ServicesJournalCall> JournalCalls()
    {
        if (!File.Exists(JournalPath))
        {
            return [];
        }

        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(JournalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                string contents = reader.ReadToEnd();
                int completeLength = contents.LastIndexOf('\n') + 1;
                var calls = new List<ServicesJournalCall>();
                foreach (string line in contents[..completeLength].Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    using JsonDocument document = JsonDocument.Parse(line);
                    JsonElement entry = document.RootElement;
                    calls.Add(new ServicesJournalCall(
                        entry.GetProperty("operation").GetString() ?? string.Empty,
                        entry.TryGetProperty("computerName", out JsonElement computer) && computer.ValueKind == JsonValueKind.String
                            ? computer.GetString()
                            : null,
                        entry.TryGetProperty("serviceName", out JsonElement service) && service.ValueKind == JsonValueKind.String
                            ? service.GetString()
                            : null));
                }

                return calls;
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(20);
            }
        }
    }

    internal IReadOnlyList<string> JournalOperations() => JournalCalls().Select(call => call.Operation).ToArray();

    /// <summary>Copies the run's seed, journal, and settings beside the E2E result for later inspection.</summary>
    internal string PublishEvidence(string scenario)
    {
        string folder = Path.Combine(GuiGate.Config.ArtifactsDir, "services", GuiGate.Config.RunId, scenario);
        Directory.CreateDirectory(folder);
        foreach (string path in new[] { SeedPath, JournalPath, SettingsPath })
        {
            if (File.Exists(path))
            {
                File.Copy(path, Path.Combine(folder, Path.GetFileName(path)), overwrite: true);
            }
        }

        return folder;
    }

    private void WriteSeed()
    {
        object[] services = SeedServices(Fixtures, ServiceNames);
        var remote = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (ServicesRemoteComputerFixture computer in RemoteComputers)
        {
            remote[computer.ComputerName] = new
            {
                services = SeedServices(computer.Services, RemoteServiceNames[computer.ComputerName]),
                enumerateMs = computer.EnumerateMs,
            };
        }

        File.WriteAllText(SeedPath, JsonSerializer.Serialize(new { services, remoteComputers = remote }));
    }

    private static object[] SeedServices(
        IReadOnlyList<ServicesFixture> fixtures,
        IReadOnlyList<string> serviceNames) => fixtures.Select((fixture, index) => (object)new
        {
            name = serviceNames[index],
            displayName = fixture.DisplayName,
            description = fixture.Description,
            state = fixture.State,
            startMode = fixture.StartMode,
            delayed = fixture.DelayedStart,
            account = fixture.Account,
            binaryPath = fixture.BinaryPath,
            accepts = fixture.Accepts,
            dependsOn = fixture.DependsOn,
            interactWithDesktop = fixture.InteractWithDesktop,
            triggers = fixture.HasStartTrigger ? new[] { new { type = 4, action = 1 } } : [],
            recovery = fixture.Recovery is { } recovery
                ? new
                {
                    actions = recovery.Actions.Select(action => new { kind = action.Kind, delayMs = action.DelayMs }).ToArray(),
                    resetPeriodMs = recovery.ResetPeriodMs,
                    command = recovery.Command,
                }
                : null,
            behavior = new
            {
                startMs = fixture.StartMs,
                stopMs = fixture.StopMs,
                pauseMs = fixture.PauseMs,
                waitHintMs = fixture.WaitHintMs,
                startError = fixture.StartError,
                startExitCode = fixture.StartExitCode,
                queryConfigError = fixture.ConfigurationReadError,
                queryStatusError = fixture.StatusReadError,
                hangOn = fixture.HangOn,
                denied = fixture.Denied,
                fixedCheckpoint = fixture.FixedCheckpoint,
                reportDelayMs = fixture.ReportDelayMs,
                refuses = fixture.Refuses,
                changesItself = fixture.ChangesItself is { } own ? new { to = own.To, afterMs = own.AfterMs } : null,
                endsOnStart = fixture.EndsOnStart,
                partialUpdateError = fixture.PartialUpdateError,
                changeDenied = fixture.ChangeDenied,
                grantLogonRight = fixture.GrantLogonRight,
                unknownAccounts = fixture.UnknownAccounts,
            },
        }).ToArray();
}

/// <summary>One launched Services tool and the UI Automation handles used by Services tests.</summary>
internal sealed class ServicesRun : IDisposable
{
    internal const string RootId = "ServicesRoot";
    internal const string ListId = "ServicesList";
    internal const string LocalRootName = "Services (Local)";
    internal const string AppUserModelId = "BetterWindowsConfig.Services";
    internal static readonly string[] ColumnIds = ["name", "description", "status", "startup", "logon"];

    private readonly ServicesSandbox _sandbox;

    private ServicesRun(AppSession session, ServicesSandbox sandbox)
    {
        Session = session;
        _sandbox = sandbox;
    }

    internal AppSession Session { get; }

    internal static ServicesRun Open(
        string name,
        ServicesSandbox sandbox,
        string? connectTarget = null,
        string? theme = null,
        string? textScale = null,
        string? accountPickerMode = null)
    {
        ControlTestSupport.PrepareDpi();
        E2EConfig config = GuiGate.Config;
        config.EnsureServicesExecutableExists();
        var environment = new Dictionary<string, string>(sandbox.Environment(connectTarget), StringComparer.Ordinal);
        if (theme is not null)
        {
            environment["BWC_E2E_THEME"] = theme;
        }

        if (textScale is not null)
        {
            environment["BWC_E2E_TEXT_SCALE"] = textScale;
        }

        if (accountPickerMode is not null)
        {
            environment[ServicesSandbox.AccountPickerModeEnvironmentVariable] = accountPickerMode;
        }

        var session = new AppSession(config, config.ServicesExePath, environment: environment);
        var run = new ServicesRun(session, sandbox);
        try
        {
            _ = session.WaitForElement(RootId, TimeSpan.FromSeconds(20));
            if (!WaitUntil(() => run.ServiceNames().Count == sandbox.ServiceNames.Count, TimeSpan.FromSeconds(25)))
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

    internal bool HasLocalRoot() => Session.Window.FindFirstDescendant(cf => cf.ByName(LocalRootName)) is not null;

    internal bool HasFrameMenus() =>
        Session.Find("MenuCommand_59001") is not null
        && Session.Find("MenuCommand_59002") is not null
        && Session.Find("MenuCommand_59003") is not null
        && Session.Find("MenuCommand_59004") is not null;

    internal bool HasActionCommands()
    {
        using var driver = new Bwc.E2E.Editing.EditingDriver(Session);
        try
        {
            driver.OpenMenu(59002);
            return driver.WaitForElement("MenuCommand_62001", TimeSpan.FromSeconds(2)) is not null
                && driver.WaitForElement("MenuCommand_62002", TimeSpan.FromSeconds(2)) is not null
                && driver.WaitForElement("MenuCommand_62003", TimeSpan.FromSeconds(2)) is not null
                && driver.WaitForElement("MenuCommand_62004", TimeSpan.FromSeconds(2)) is not null
                && driver.WaitForElement("MenuCommand_62005", TimeSpan.FromSeconds(2)) is not null;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        finally
        {
            _ = driver.TypeKeys("ESCAPE");
        }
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

    internal IReadOnlyList<string> HeaderNames() => ColumnIds
        .Select(id => Session.Find("ConsoleListHeader_" + id)?.Name ?? string.Empty)
        .ToArray();

    internal string CellText(int row, int column)
    {
        try
        {
            AutomationElement? list = Session.Find(ListId);
            return list?.Patterns.Grid.PatternOrDefault?.GetItem(row, column)?.Name ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    internal string CellTextFor(string displayName, int column)
    {
        AutomationElement? list = Session.Find(ListId);
        AutomationElement[] rows = list?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem)) ?? [];
        int row = Array.FindIndex(rows, element => string.Equals(element.Name, displayName, StringComparison.OrdinalIgnoreCase));
        return row < 0 ? string.Empty : CellText(row, column);
    }

    internal bool SelectService(string displayName)
    {
        AutomationElement? list = Session.Find(ListId);
        AutomationElement? row = list?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
            .FirstOrDefault(element => string.Equals(element.Name, displayName, StringComparison.OrdinalIgnoreCase));
        if (row?.Patterns.SelectionItem.IsSupported != true)
        {
            return false;
        }

        row.Patterns.SelectionItem.Pattern.Select();
        return WaitUntil(() => row.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault, TimeSpan.FromSeconds(3));
    }

    internal bool FocusList()
    {
        AutomationElement? list = Session.Find(ListId);
        if (list is null)
        {
            return false;
        }

        list.Focus();
        return true;
    }

    internal string SelectedServiceName()
    {
        AutomationElement[] rows = Session.Find(ListId)?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem)) ?? [];
        return rows.FirstOrDefault(row => row.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true)?.Name ?? string.Empty;
    }

    internal bool SelectHeader(string columnId)
    {
        AutomationElement? header = Session.Find("ConsoleListHeader_" + columnId);
        if (header is null)
        {
            return false;
        }

        header.Click();
        return true;
    }

    internal bool SelectTab(string tabName)
    {
        AutomationElement? tab = Session.Find("ConsoleExtendedTab_" + tabName);
        if (tab?.Patterns.SelectionItem.IsSupported != true)
        {
            return false;
        }

        tab.Patterns.SelectionItem.Pattern.Select();
        return true;
    }

    internal bool IsTabSelected(string tabName) =>
        Session.Find("ConsoleExtendedTab_" + tabName)?.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true;

    internal string DescriptionText(string id) => Session.Find(id)?.Name ?? string.Empty;

    internal bool HasDescriptionLink(string id) => Session.Find("ConsoleDescriptionLink_" + id) is not null;

    internal bool ToolbarEnabled(string name) => Session.Find("ConsoleToolbar_" + name)?.IsEnabled == true;

    internal bool InvokeToolbar(string name)
    {
        AutomationElement? button = Session.Find("ConsoleToolbar_" + name);
        if (button?.IsEnabled != true || !button.Patterns.Invoke.IsSupported)
        {
            return false;
        }

        button.Patterns.Invoke.Pattern.Invoke();
        return true;
    }

    internal bool WaitForRows(int count, TimeSpan timeout) => WaitUntil(() => ServiceNames().Count == count, timeout);

    internal bool WaitForCell(string serviceName, int column, string expected, TimeSpan timeout) =>
        WaitUntil(() => string.Equals(CellTextFor(serviceName, column), expected, StringComparison.Ordinal), timeout);

    internal bool WaitForDialogToClose(Bwc.E2E.Editing.EditingDriver driver, TimeSpan timeout) =>
        driver.WaitForNoDialog(timeout);

    public void Dispose() => Session.Dispose();

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(condition, timeout);
}
