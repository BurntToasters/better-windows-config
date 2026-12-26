#if BWC_E2E
using System.Text.Json;
using System.Text.Json.Nodes;
using Bwc.Scm;
using Bwc.Scm.Fake;

namespace Bwc.Scm.Tests;

/// <summary>A clock that moves only when the engine waits, so a limit of two minutes is over at once.</summary>
internal sealed class VirtualScmClock : IScmClock
{
    private long _now;
    private TimeSpan _cancelAt = TimeSpan.MaxValue;
    private CancellationTokenSource? _cancellation;

    public TimeSpan Now => TimeSpan.FromTicks(_now);

    public long GetTimestamp() => _now;

    public TimeSpan GetElapsedTime(long startingTimestamp) => TimeSpan.FromTicks(_now - startingTimestamp);

    public void Delay(TimeSpan duration, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _now += duration.Ticks;
        if (Now >= _cancelAt)
        {
            _cancellation?.Cancel();
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    public void CancelAt(TimeSpan time, CancellationTokenSource cancellation)
    {
        _cancelAt = time;
        _cancellation = cancellation;
    }
}

/// <summary>A manager over the fake back end with seeded services, a virtual clock and its own journal.</summary>
internal sealed class VirtualScm : IDisposable
{
    public const string RemoteComputer = "remote-fixture";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "BwcScmVirtual-" + Guid.NewGuid().ToString("N"));
    private readonly string _journalPath;

    public VirtualScm(params JsonObject[] services)
        : this(computerName: null, services)
    {
    }

    private VirtualScm(string? computerName, JsonObject[] services)
    {
        Directory.CreateDirectory(_root);
        _journalPath = Path.Combine(_root, "journal.jsonl");
        string seed = new JsonObject
        {
            ["services"] = new JsonArray(services),
            ["remoteComputers"] = new JsonObject
            {
                [RemoteComputer] = new JsonObject { ["services"] = new JsonArray(), ["enumerateMs"] = 30_000 },
            },
        }.ToJsonString();
        Manager = new ServiceManager(
            computerName,
            new ShippingScmWritePolicy(),
            new FakeScmBackend(FakeScmSeed.Parse(seed), computerName, new FakeScmJournal(_journalPath), Clock),
            Clock);
    }

    public VirtualScmClock Clock { get; } = new();

    public IServiceManager Manager { get; }

    public static VirtualScm OpenRemote() => new(RemoteComputer, []);

    public static JsonObject Service(
        string name,
        string state = "Stopped",
        object? behavior = null,
        string startMode = "Manual",
        bool delayed = false,
        params string[] dependsOn) => JsonSerializer.SerializeToNode(new
        {
            name,
            displayName = "Fixture " + name,
            description = "Fixture service description",
            state,
            accepts = new[] { "Stop", "PauseContinue" },
            startMode,
            delayed,
            account = "LocalSystem",
            binaryPath = "fixture.exe",
            dependsOn,
            behavior = behavior ?? new { },
        })!.AsObject();

    public ServiceState State(string serviceName) => Manager.GetStatus(serviceName).State;

    /// <summary>The operations of the journal that name this service, in order.</summary>
    public string[] Operations(string serviceName) => File.ReadLines(_journalPath)
        .Select(line => JsonNode.Parse(line)!)
        .Where(entry => (string?)entry["serviceName"] == serviceName)
        .Select(entry => (string)entry["operation"]!)
        .ToArray();

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
#endif
