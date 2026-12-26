#if BWC_E2E
using System.Text.Json;

namespace Bwc.Scm.Fake;

internal sealed record FakeScmSeedLoadResult(
    bool IsValid,
    FakeScmSeed Seed,
    FakeScmJournal Journal);

internal sealed class FakeScmSeed
{
    private readonly FakeScmComputerDefinition _local;
    private readonly IReadOnlyDictionary<string, FakeScmComputerDefinition> _remotes;

    private FakeScmSeed(
        FakeScmComputerDefinition local,
        IReadOnlyDictionary<string, FakeScmComputerDefinition> remotes)
    {
        _local = local;
        _remotes = remotes;
    }

    public static FakeScmSeed Empty { get; } = new(
        FakeScmComputerDefinition.Empty,
        new Dictionary<string, FakeScmComputerDefinition>(StringComparer.OrdinalIgnoreCase));

    public static FakeScmSeedLoadResult LoadFromEnvironment()
    {
        string? seedPath = Environment.GetEnvironmentVariable("BWC_E2E_SCM_FAKE");
        string? journalPath = Environment.GetEnvironmentVariable("BWC_E2E_SCM_JOURNAL");
        var journal = new FakeScmJournal(journalPath);

        try
        {
            if (string.IsNullOrWhiteSpace(seedPath) || !File.Exists(seedPath) || string.IsNullOrWhiteSpace(journalPath))
            {
                return InvalidSeed(journal);
            }

            FakeScmSeed seed = Parse(File.ReadAllText(seedPath));
            return new FakeScmSeedLoadResult(true, seed, journal);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or FormatException
            or InvalidDataException
            or ArgumentException
            or OverflowException)
        {
            return InvalidSeed(journal);
        }
    }

    private static FakeScmSeedLoadResult InvalidSeed(FakeScmJournal journal)
    {
        journal.Enabled = false;
        return new FakeScmSeedLoadResult(false, Empty, journal);
    }

    /// <summary>Null when the seed does not hold the computer, so it does not answer.</summary>
    public FakeScmComputerDefinition? FindComputer(string? computerName)
    {
        if (IsLocalComputer(computerName))
        {
            return _local;
        }

        string target = computerName!.StartsWith("\\\\", StringComparison.Ordinal) ? computerName[2..] : computerName;
        return _remotes.TryGetValue(target, out FakeScmComputerDefinition? remote) ? remote : null;
    }

    internal static FakeScmSeed Parse(string text)
    {
        using JsonDocument document = JsonDocument.Parse(text, new JsonDocumentOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = 64,
        });
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("The SCM seed root must be an object.");
        }

        var local = new FakeScmComputerDefinition(ParseServices(RequiredProperty(root, "services")), EnumerateMs: 0);
        var remotes = new Dictionary<string, FakeScmComputerDefinition>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("remoteComputers", out JsonElement remoteComputers))
        {
            if (remoteComputers.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("The SCM remote computer table must be an object.");
            }

            foreach (JsonProperty remote in remoteComputers.EnumerateObject())
            {
                ValidateComputerKey(remote.Name);
                if (remote.Value.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidDataException("A remote computer seed must be an object.");
                }

                var computer = new FakeScmComputerDefinition(
                    ParseServices(RequiredProperty(remote.Value, "services")),
                    ReadNonNegative(remote.Value, "enumerateMs", 0));
                if (!remotes.TryAdd(remote.Name, computer))
                {
                    throw new InvalidDataException("The SCM seed contains duplicate remote computers.");
                }
            }
        }

        return new FakeScmSeed(local, remotes);
    }

    private static IReadOnlyList<FakeScmServiceDefinition> ParseServices(JsonElement servicesElement)
    {
        if (servicesElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("A service collection must be an array.");
        }

        var services = new List<FakeScmServiceDefinition>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonElement service in servicesElement.EnumerateArray())
        {
            if (service.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("A service seed must be an object.");
            }

            string name = ServiceManager.ValidateServiceName(ReadString(RequiredProperty(service, "name"), "name"));
            if (!names.Add(name))
            {
                throw new InvalidDataException("A service collection contains duplicate service names.");
            }

            string displayName = ReadString(RequiredProperty(service, "displayName"), "displayName");
            string description = ReadString(OptionalProperty(service, "description"), "description", allowEmpty: true);
            ServiceState state = ReadEnum<ServiceState>(RequiredProperty(service, "state"), "state");
            ServiceStartMode startMode = ReadEnum<ServiceStartMode>(RequiredProperty(service, "startMode"), "startMode");
            ServiceAcceptedControls accepted = ReadAcceptedControls(RequiredProperty(service, "accepts"));
            bool delayed = ReadBoolean(OptionalProperty(service, "delayed"), defaultValue: false);
            string account = ReadString(OptionalProperty(service, "account"), "account", allowEmpty: true);
            string binaryPath = ReadString(OptionalProperty(service, "binaryPath"), "binaryPath", allowEmpty: true);
            bool interactWithDesktop = ReadBoolean(OptionalProperty(service, "interactWithDesktop"), defaultValue: false);
            string[] dependencies = ReadStringArray(OptionalProperty(service, "dependsOn"), "dependsOn");
            ServiceTriggerInformation[] triggers = ParseTriggers(OptionalProperty(service, "triggers"));
            ServiceRecoveryConfiguration recovery = ParseRecovery(OptionalProperty(service, "recovery"));
            FakeScmBehavior behavior = ParseBehavior(OptionalProperty(service, "behavior"));

            services.Add(new FakeScmServiceDefinition(
                name,
                displayName,
                description,
                state,
                accepted,
                startMode,
                delayed,
                account,
                binaryPath,
                dependencies,
                triggers,
                interactWithDesktop,
                recovery,
                behavior));
        }

        return services;
    }

    private static ServiceTriggerInformation[] ParseTriggers(JsonElement element)
    {
        if (element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return [];
        }
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Service triggers must be an array.");
        }

        return element.EnumerateArray().Select(trigger =>
        {
            uint type = ReadUInt32(RequiredProperty(trigger, "type"), "type");
            uint action = ReadUInt32(RequiredProperty(trigger, "action"), "action");
            JsonElement dataElement = OptionalProperty(trigger, "data");
            var data = new List<ServiceTriggerData>();
            if (dataElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in dataElement.EnumerateArray())
                {
                    uint dataType = ReadUInt32(RequiredProperty(item, "dataType"), "dataType");
                    string encoded = ReadString(RequiredProperty(item, "data"), "data", allowEmpty: true);
                    data.Add(new ServiceTriggerData(dataType, Convert.FromBase64String(encoded)));
                }
            }
            else if (dataElement.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            {
                throw new InvalidDataException("Service trigger data must be an array.");
            }

            return new ServiceTriggerInformation(type, action, data);
        }).ToArray();
    }

    private static ServiceRecoveryConfiguration ParseRecovery(JsonElement element)
    {
        if (element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return new ServiceRecoveryConfiguration([], TimeSpan.Zero, null, null, false);
        }
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Recovery configuration must be an object.");
        }

        JsonElement actionsElement = OptionalProperty(element, "actions");
        var actions = new List<ServiceRecoveryAction>();
        if (actionsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement action in actionsElement.EnumerateArray())
            {
                ServiceRecoveryActionKind kind = ReadEnum<ServiceRecoveryActionKind>(RequiredProperty(action, "kind"), "kind");
                actions.Add(new ServiceRecoveryAction(kind, TimeSpan.FromMilliseconds(ReadNonNegative(action, "delayMs", 0))));
            }
        }
        else if (actionsElement.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
        {
            throw new InvalidDataException("Recovery actions must be an array.");
        }

        return new ServiceRecoveryConfiguration(
            actions,
            TimeSpan.FromMilliseconds(ReadNonNegative(element, "resetPeriodMs", 0)),
            ReadNullableString(OptionalProperty(element, "command")),
            ReadNullableString(OptionalProperty(element, "rebootMessage")),
            ReadBoolean(OptionalProperty(element, "runActionsOnNonCrashFailures"), defaultValue: false));
    }

    private static FakeScmBehavior ParseBehavior(JsonElement element)
    {
        if (element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return FakeScmBehavior.Default;
        }
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Service behavior must be an object.");
        }

        string[] hangOn = ReadStringArray(OptionalProperty(element, "hangOn"), "hangOn");
        string[] refuses = ReadStringArray(OptionalProperty(element, "refuses"), "refuses");
        if (hangOn.Any(value => value is not ("Start" or "Stop" or "Pause" or "Continue"))
            || refuses.Any(value => value is not ("Stop" or "Pause" or "Continue")))
        {
            throw new InvalidDataException("The service behavior contains an unknown pending operation.");
        }

        FakeScmBehavior defaults = FakeScmBehavior.Default;
        return new FakeScmBehavior
        {
            StartMs = ReadNonNegative(element, "startMs", defaults.StartMs),
            StopMs = ReadNonNegative(element, "stopMs", defaults.StopMs),
            PauseMs = ReadNonNegative(element, "pauseMs", 0),
            WaitHintMs = ReadNonNegative(element, "waitHintMs", defaults.WaitHintMs),
            FixedCheckpoint = ReadBoolean(OptionalProperty(element, "fixedCheckpoint"), defaultValue: false),
            ReportDelayMs = ReadNonNegative(element, "reportDelayMs", 0),
            StartError = ReadNonNegative(element, "startError", 0),
            StartExitCode = ReadNonNegative(element, "startExitCode", 0),
            EndsOnStart = ReadBoolean(OptionalProperty(element, "endsOnStart"), defaultValue: false),
            HangOn = hangOn,
            Refuses = refuses,
            ChangesItself = ParseOwnChange(OptionalProperty(element, "changesItself")),
            QueryConfigError = ReadNonNegative(element, "queryConfigError", 0),
            QueryStatusError = ReadNonNegative(element, "queryStatusError", 0),
            Denied = ReadBoolean(OptionalProperty(element, "denied"), defaultValue: false),
            ChangeDenied = ReadBoolean(OptionalProperty(element, "changeDenied"), defaultValue: false),
            ConfigurationChangeMs = ReadNonNegative(element, "configurationChangeMs", 0),
            PartialUpdateError = ReadNonNegative(element, "partialUpdateError", 0),
            UnknownAccounts = ReadStringArray(OptionalProperty(element, "unknownAccounts"), "unknownAccounts"),
            GrantLogonRight = ReadBoolean(OptionalProperty(element, "grantLogonRight"), defaultValue: false),
        };
    }

    private static FakeScmOwnChange? ParseOwnChange(JsonElement element)
    {
        if (element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return null;
        }
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("changesItself must be an object.");
        }

        return new FakeScmOwnChange(
            ReadEnum<ServiceState>(RequiredProperty(element, "to"), "to"),
            TimeSpan.FromMilliseconds(ReadNonNegative(element, "afterMs", 0)));
    }

    private static ServiceAcceptedControls ReadAcceptedControls(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Accepted controls must be an array.");
        }

        ServiceAcceptedControls controls = ServiceAcceptedControls.None;
        foreach (JsonElement item in element.EnumerateArray())
        {
            string value = ReadString(item, "accepts");
            if (!Enum.TryParse(value, ignoreCase: false, out ServiceAcceptedControls parsed)
                || !Enum.IsDefined(parsed)
                || parsed == ServiceAcceptedControls.None)
            {
                throw new InvalidDataException("The seed contains an unknown accepted control.");
            }
            controls |= parsed;
        }
        return controls;
    }

    private static string[] ReadStringArray(JsonElement element, string name)
    {
        if (element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return [];
        }
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"{name} must be an array.");
        }

        return element.EnumerateArray().Select(item => ReadString(item, name, allowEmpty: true)).ToArray();
    }

    private static TEnum ReadEnum<TEnum>(JsonElement element, string name)
        where TEnum : struct, Enum
    {
        string value = ReadString(element, name);
        if (!Enum.TryParse(value, ignoreCase: false, out TEnum parsed) || !Enum.IsDefined(parsed))
        {
            throw new InvalidDataException($"{name} contains an unknown value.");
        }
        return parsed;
    }

    private static JsonElement RequiredProperty(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out JsonElement property))
        {
            throw new InvalidDataException($"The SCM seed is missing '{name}'.");
        }
        return property;
    }

    private static JsonElement OptionalProperty(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement property)
            ? property
            : default;

    private static string ReadString(JsonElement element, string name, bool allowEmpty = false)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException($"{name} must be a string.");
        }
        string value = element.GetString() ?? string.Empty;
        if (!allowEmpty && string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidDataException($"{name} must not be empty.");
        }
        return value;
    }

    private static string? ReadNullableString(JsonElement element) =>
        element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? null : ReadString(element, "string", allowEmpty: true);

    private static bool ReadBoolean(JsonElement element, bool defaultValue)
    {
        if (element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return defaultValue;
        }
        if (element.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new InvalidDataException("A seed boolean has an invalid value.");
        }
        return element.GetBoolean();
    }

    private static int ReadInt32(JsonElement element, string name, int defaultValue)
    {
        if (element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return defaultValue;
        }
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out int value))
        {
            throw new InvalidDataException($"{name} must be a 32-bit integer.");
        }
        return value;
    }

    private static int ReadNonNegative(JsonElement owner, string name, int defaultValue)
    {
        int value = ReadInt32(OptionalProperty(owner, name), name, defaultValue);
        return value >= 0 ? value : throw new InvalidDataException($"{name} cannot be negative.");
    }

    private static uint ReadUInt32(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetUInt32(out uint value))
        {
            throw new InvalidDataException($"{name} must be an unsigned 32-bit integer.");
        }
        return value;
    }

    private static void ValidateComputerKey(string computerName)
    {
        if (string.IsNullOrWhiteSpace(computerName)
            || computerName.Any(character => char.IsControl(character) || char.IsWhiteSpace(character))
            || computerName is "." or "localhost" or "127.0.0.1" or "::1" or "[::1]")
        {
            throw new InvalidDataException("The SCM seed contains an invalid remote computer name.");
        }
    }

    private static bool IsLocalComputer(string? computerName) =>
        computerName is null or "" or "."
        || computerName.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || computerName.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
        || computerName.Equals("::1", StringComparison.OrdinalIgnoreCase)
        || computerName.Equals("[::1]", StringComparison.OrdinalIgnoreCase)
        || computerName.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);
}

internal sealed record FakeScmServiceDefinition(
    string Name,
    string DisplayName,
    string Description,
    ServiceState State,
    ServiceAcceptedControls AcceptedControls,
    ServiceStartMode StartMode,
    bool DelayedStart,
    string Account,
    string BinaryPath,
    IReadOnlyList<string> Dependencies,
    IReadOnlyList<ServiceTriggerInformation> Triggers,
    bool InteractWithDesktop,
    ServiceRecoveryConfiguration Recovery,
    FakeScmBehavior Behavior);

/// <summary>One computer of the seed and the time its service list takes.</summary>
internal sealed record FakeScmComputerDefinition(IReadOnlyList<FakeScmServiceDefinition> Services, int EnumerateMs)
{
    public static FakeScmComputerDefinition Empty { get; } = new([], 0);
}

/// <summary>A state change without a control. The time counts from the first dependent query with the service.</summary>
internal sealed record FakeScmOwnChange(ServiceState To, TimeSpan After);

/// <summary>How a seeded service differs from a quick, well-behaved one. See section I of scm-engine.md.</summary>
internal sealed record FakeScmBehavior
{
    public static FakeScmBehavior Default { get; } = new();

    public int StartMs { get; init; }

    public int StopMs { get; init; }

    public int PauseMs { get; init; } = 1000;

    /// <summary>0 means that the service gives no hint.</summary>
    public int WaitHintMs { get; init; } = 1000;

    /// <summary>Reports checkpoint 0 during a whole transition, as .NET services do.</summary>
    public bool FixedCheckpoint { get; init; }

    /// <summary>How long the state from before a Stop, Pause or Continue is still reported.</summary>
    public int ReportDelayMs { get; init; }

    public int StartError { get; init; }

    public int StartExitCode { get; init; }

    /// <summary>The service ends with exit code 0 when its start is complete.</summary>
    public bool EndsOnStart { get; init; }

    public IReadOnlyList<string> HangOn { get; init; } = [];

    /// <summary>The controls after which the service reports the pending state and then its old state again.</summary>
    public IReadOnlyList<string> Refuses { get; init; } = [];

    public FakeScmOwnChange? ChangesItself { get; init; }

    public int QueryConfigError { get; init; }

    public int QueryStatusError { get; init; }

    public bool Denied { get; init; }

    /// <summary>Start and stop are allowed, configuration and recovery changes are not.</summary>
    public bool ChangeDenied { get; init; }

    public int ConfigurationChangeMs { get; init; }

    /// <summary>The first native call of a configuration or recovery change works, the second fails with this code.</summary>
    public int PartialUpdateError { get; init; }

    /// <summary>Account names that Windows does not know.</summary>
    public IReadOnlyList<string> UnknownAccounts { get; init; } = [];

    public bool GrantLogonRight { get; init; }
}
#endif
