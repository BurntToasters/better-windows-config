#if BWC_E2E
using System.Text.Json;

namespace Bwc.Scm.Fake;

internal sealed record FakeScmSeedLoadResult(
    bool IsValid,
    FakeScmSeed Seed,
    FakeScmJournal Journal);

internal sealed class FakeScmSeed
{
    private FakeScmSeed(
        IReadOnlyList<FakeScmServiceDefinition> localServices,
        IReadOnlyDictionary<string, IReadOnlyList<FakeScmServiceDefinition>> remoteServices)
    {
        LocalServices = localServices;
        RemoteServices = remoteServices;
    }

    public IReadOnlyList<FakeScmServiceDefinition> LocalServices { get; }

    public IReadOnlyDictionary<string, IReadOnlyList<FakeScmServiceDefinition>> RemoteServices { get; }

    public static FakeScmSeed Empty { get; } = new([], new Dictionary<string, IReadOnlyList<FakeScmServiceDefinition>>(StringComparer.OrdinalIgnoreCase));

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

    public bool TryGetServices(string? computerName, out IReadOnlyList<FakeScmServiceDefinition> services)
    {
        if (IsLocalComputer(computerName))
        {
            services = LocalServices;
            return true;
        }

        string target = computerName!.StartsWith("\\\\", StringComparison.Ordinal) ? computerName[2..] : computerName;
        if (RemoteServices.TryGetValue(target, out IReadOnlyList<FakeScmServiceDefinition>? remote))
        {
            services = remote;
            return true;
        }

        services = [];
        return false;
    }

    private static FakeScmSeed Parse(string text)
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

        IReadOnlyList<FakeScmServiceDefinition> local = ParseServices(RequiredProperty(root, "services"));
        var remotes = new Dictionary<string, IReadOnlyList<FakeScmServiceDefinition>>(StringComparer.OrdinalIgnoreCase);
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

                if (!remotes.TryAdd(remote.Name, ParseServices(RequiredProperty(remote.Value, "services"))))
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
                int delay = ReadInt32(OptionalProperty(action, "delayMs"), "delayMs", 0);
                if (delay < 0)
                {
                    throw new InvalidDataException("Recovery delays cannot be negative.");
                }
                actions.Add(new ServiceRecoveryAction(kind, TimeSpan.FromMilliseconds(delay)));
            }
        }
        else if (actionsElement.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
        {
            throw new InvalidDataException("Recovery actions must be an array.");
        }

        int resetPeriodMs = ReadInt32(OptionalProperty(element, "resetPeriodMs"), "resetPeriodMs", 0);
        if (resetPeriodMs < 0)
        {
            throw new InvalidDataException("The recovery reset period cannot be negative.");
        }

        return new ServiceRecoveryConfiguration(
            actions,
            TimeSpan.FromMilliseconds(resetPeriodMs),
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

        int startMs = ReadInt32(OptionalProperty(element, "startMs"), "startMs", 0);
        int stopMs = ReadInt32(OptionalProperty(element, "stopMs"), "stopMs", 0);
        int pauseMs = ReadInt32(OptionalProperty(element, "pauseMs"), "pauseMs", 0);
        int waitHintMs = ReadInt32(OptionalProperty(element, "waitHintMs"), "waitHintMs", 1000);
        int startError = ReadInt32(OptionalProperty(element, "startError"), "startError", 0);
        int startExitCode = ReadInt32(OptionalProperty(element, "startExitCode"), "startExitCode", 0);
        int queryConfigError = ReadInt32(OptionalProperty(element, "queryConfigError"), "queryConfigError", 0);
        int queryStatusError = ReadInt32(OptionalProperty(element, "queryStatusError"), "queryStatusError", 0);
        int configurationChangeMs = ReadInt32(OptionalProperty(element, "configurationChangeMs"), "configurationChangeMs", 0);
        if (startMs < 0 || stopMs < 0 || pauseMs < 0 || waitHintMs < 0 || startError < 0 || startExitCode < 0 || queryConfigError < 0 || queryStatusError < 0 || configurationChangeMs < 0)
        {
            throw new InvalidDataException("Service behavior values cannot be negative.");
        }

        string[] hangOn = ReadStringArray(OptionalProperty(element, "hangOn"), "hangOn");
        if (hangOn.Any(value => value is not ("Start" or "Stop" or "Pause" or "Continue")))
        {
            throw new InvalidDataException("The service behavior contains an unknown pending operation.");
        }

        return new FakeScmBehavior(
            startMs,
            stopMs,
            pauseMs,
            waitHintMs,
            startError,
            startExitCode,
            hangOn,
            queryConfigError,
            queryStatusError,
            ReadBoolean(OptionalProperty(element, "denied"), defaultValue: false),
            configurationChangeMs);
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

internal sealed record FakeScmBehavior(
    int StartMs,
    int StopMs,
    int PauseMs,
    int WaitHintMs,
    int StartError,
    int StartExitCode,
    IReadOnlyList<string> HangOn,
    int QueryConfigError,
    int QueryStatusError,
    bool Denied,
    int ConfigurationChangeMs)
{
    public static FakeScmBehavior Default { get; } = new(0, 0, 1000, 1000, 0, 0, [], 0, 0, false, 0);
}
#endif
