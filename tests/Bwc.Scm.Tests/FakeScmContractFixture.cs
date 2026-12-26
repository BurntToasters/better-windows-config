#if BWC_E2E
using System.Text.Json;
using Bwc.Scm;

namespace Bwc.Scm.Tests;

internal sealed class FakeScmContractFixture : IScmContractFixture
{
    private readonly string _root;
    private readonly string? _previousSeedPath;
    private readonly string? _previousJournalPath;

    private FakeScmContractFixture(string? computerName, string runId, string? seed, bool journalPathIsDirectory = false)
    {
        RunId = runId;
        OtherRunServiceName = ServiceName("20261201T000000Z-01234567", 1);
        StoppedServiceName = ServiceName(RunId, 1);
        RunningServiceName = ServiceName(RunId, 2);
        DisabledServiceName = ServiceName(RunId, 3);
        RunningNoPauseServiceName = ServiceName(RunId, 4);
        ParentServiceName = ServiceName(RunId, 5);
        DependentServiceName = ServiceName(RunId, 6);
        SlowServiceName = ServiceName(RunId, 8);
        ChainRootServiceName = ServiceName(RunId, 10);
        ChainMiddleServiceName = ServiceName(RunId, 11);
        ChainLeafServiceName = ServiceName(RunId, 12);
        DiamondServiceName = ServiceName(RunId, 13);
        CycleAServiceName = ServiceName(RunId, 14);
        CycleBServiceName = ServiceName(RunId, 15);
        NoHintServiceName = ServiceName(RunId, 16);
        LateReportServiceName = ServiceName(RunId, 17);
        MissingServiceName = ServiceName(RunId, 999);
        RemoteServiceName = ServiceName(RunId, 900);

        _root = Path.Combine(Path.GetTempPath(), "BwcScmContract-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        SeedPath = Path.Combine(_root, "seed.json");
        JournalPath = Path.Combine(_root, "journal.jsonl");
        if (seed is not null)
        {
            File.WriteAllText(SeedPath, seed);
        }
        if (journalPathIsDirectory)
        {
            Directory.CreateDirectory(JournalPath);
        }

        _previousSeedPath = Environment.GetEnvironmentVariable("BWC_E2E_SCM_FAKE");
        _previousJournalPath = Environment.GetEnvironmentVariable("BWC_E2E_SCM_JOURNAL");
        Environment.SetEnvironmentVariable("BWC_E2E_SCM_FAKE", SeedPath);
        Environment.SetEnvironmentVariable("BWC_E2E_SCM_JOURNAL", JournalPath);

        ComputerName = computerName ?? ".";
        Manager = new ServiceManager(ComputerName, new SandboxScmWritePolicy(RunId));
    }

    public IServiceManager Manager { get; }

    public string ComputerName { get; }

    public string RunId { get; }

    public string RunningServiceName { get; }

    public string StoppedServiceName { get; }

    public string DisabledServiceName { get; }

    public string RunningNoPauseServiceName { get; }

    public string ParentServiceName { get; }

    public string DependentServiceName { get; }

    public string NoHintServiceName { get; }

    public string LateReportServiceName { get; }

    public string MissingServiceName { get; }

    public ServiceStatusRecord ExpectedRunningStatus => new(
        RunningServiceName,
        ServiceState.Running,
        ServiceAcceptedControls.Stop,
        CheckPoint: 0,
        WaitHint: TimeSpan.FromMilliseconds(100),
        Win32ExitCode: 0,
        ServiceSpecificExitCode: 0);

    public ServiceConfigurationRecord ExpectedRunningConfiguration => new(
        RunningServiceName,
        "Fixture " + RunningServiceName,
        "fixture.exe",
        "LocalSystem",
        ["FixtureDependency"],
        "Fixture service description",
        ServiceStartMode.Manual,
        DelayedStart: false,
        Triggers: [],
        InteractWithDesktop: true);

    public ServiceRecoveryConfiguration ExpectedRunningRecovery => new(
        [
            new ServiceRecoveryAction(ServiceRecoveryActionKind.RestartService, TimeSpan.FromMilliseconds(1000)),
            new ServiceRecoveryAction(ServiceRecoveryActionKind.RunCommand, TimeSpan.FromMilliseconds(2000)),
            new ServiceRecoveryAction(ServiceRecoveryActionKind.None, TimeSpan.Zero),
        ],
        TimeSpan.FromDays(1),
        "fixture-command.exe",
        "Fixture reboot",
        RunActionsOnNonCrashFailures: true);

    public IReadOnlyList<string> ExpectedParentDependents => [DependentServiceName];

    internal string SlowServiceName { get; }

    internal string ChainRootServiceName { get; }

    internal string ChainMiddleServiceName { get; }

    internal string ChainLeafServiceName { get; }

    internal string DiamondServiceName { get; }

    internal string CycleAServiceName { get; }

    internal string CycleBServiceName { get; }

    internal string OtherRunServiceName { get; }

    internal string RemoteComputerName => "remote-fixture";

    internal string RemoteServiceName { get; }

    internal string JournalPath { get; }

    internal string SeedPath { get; }

    public static FakeScmContractFixture Create()
    {
        string runId = CreateRunId();
        return new FakeScmContractFixture(".", runId, BuildSeed(runId));
    }

    public static FakeScmContractFixture CreateWithRawSeed(string seed) => new(".", CreateRunId(), seed);

    public static FakeScmContractFixture CreateWithOwnRestartAction()
    {
        string runId = CreateRunId();
        string seed = BuildSeed(runId).Replace(
            "\"kind\":\"RestartService\"",
            "\"kind\":\"OwnRestart\"",
            StringComparison.Ordinal);
        return new FakeScmContractFixture(".", runId, seed);
    }

    public static FakeScmContractFixture CreateWithWrongNumericKind()
    {
        string runId = CreateRunId();
        string seed = BuildSeed(runId);
        const string expectedNumber = "\"startMs\":0";
        int index = seed.IndexOf(expectedNumber, StringComparison.Ordinal);
        if (index < 0)
        {
            throw new InvalidOperationException("The test seed no longer contains its numeric start delay.");
        }

        string wrongKind = seed[..index] + "\"startMs\":\"0\"" + seed[(index + expectedNumber.Length)..];
        return new FakeScmContractFixture(".", runId, wrongKind);
    }

    public static FakeScmContractFixture CreateWithJournalDirectory()
    {
        string runId = CreateRunId();
        return new FakeScmContractFixture(".", runId, BuildSeed(runId), journalPathIsDirectory: true);
    }

    public IServiceManager CreateManager(string? computerName, IScmWritePolicy policy) =>
        new ServiceManager(computerName, policy);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("BWC_E2E_SCM_FAKE", _previousSeedPath);
        Environment.SetEnvironmentVariable("BWC_E2E_SCM_JOURNAL", _previousJournalPath);
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static string CreateRunId() =>
        DateTimeOffset.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'") + "-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private static string ServiceName(string runId, int sequence) => $"BwcE2E-{runId}-{sequence}";

    private static string BuildSeed(string runId)
    {
        string stopped = ServiceName(runId, 1);
        string running = ServiceName(runId, 2);
        string disabled = ServiceName(runId, 3);
        string noPause = ServiceName(runId, 4);
        string parent = ServiceName(runId, 5);
        string dependent = ServiceName(runId, 6);
        string slow = ServiceName(runId, 8);
        string chainRoot = ServiceName(runId, 10);
        string chainMiddle = ServiceName(runId, 11);
        string chainLeaf = ServiceName(runId, 12);
        string diamond = ServiceName(runId, 13);
        string cycleA = ServiceName(runId, 14);
        string cycleB = ServiceName(runId, 15);
        string noHint = ServiceName(runId, 16);
        string lateReport = ServiceName(runId, 17);
        string otherRun = ServiceName("20261201T000000Z-01234567", 1);
        string remote = ServiceName(runId, 900);

        var services = new object[]
        {
            BuildServiceSeed(stopped, "Stopped", "Manual", ["Stop", "PauseContinue"], []),
            BuildServiceSeed(running, "Running", "Manual", ["Stop"], ["FixtureDependency"], interactWithDesktop: true),
            BuildServiceSeed(disabled, "Stopped", "Disabled", ["Stop"], []),
            BuildServiceSeed(noPause, "Running", "Manual", ["Stop"], []),
            BuildServiceSeed(parent, "Running", "Manual", ["Stop"], []),
            BuildServiceSeed(dependent, "Running", "Manual", ["Stop"], [parent]),
            BuildServiceSeed(slow, "Stopped", "Manual", ["Stop"], [], startMs: 5000, waitHintMs: 1000),
            BuildServiceSeed("FixtureDependency", "Stopped", "Manual", ["Stop"], []),
            BuildServiceSeed(otherRun, "Stopped", "Manual", ["Stop"], []),
            BuildServiceSeed(chainRoot, "Stopped", "Manual", ["Stop"], []),
            BuildServiceSeed(chainMiddle, "Stopped", "Manual", ["Stop"], [chainRoot]),
            BuildServiceSeed(chainLeaf, "Stopped", "Manual", ["Stop"], [chainMiddle]),
            BuildServiceSeed(diamond, "Stopped", "Manual", ["Stop"], [chainRoot, chainMiddle]),
            BuildServiceSeed(cycleA, "Stopped", "Manual", ["Stop"], [cycleB]),
            BuildServiceSeed(cycleB, "Stopped", "Manual", ["Stop"], [cycleA]),
            BuildServiceSeed(
                noHint,
                "Stopped",
                "Manual",
                ["Stop", "PauseContinue"],
                [],
                startMs: 1500,
                stopMs: 1500,
                pauseMs: 1500,
                waitHintMs: 0,
                fixedCheckpoint: true),
            BuildServiceSeed(
                lateReport,
                "Stopped",
                "Manual",
                ["Stop", "PauseContinue"],
                [],
                stopMs: 100,
                pauseMs: 100,
                reportDelayMs: 500),
        };
        object[] remoteServices = [BuildServiceSeed(remote, "Stopped", "Manual", ["Stop"], [])];

        return JsonSerializer.Serialize(new
        {
            services,
            remoteComputers = new Dictionary<string, object>
            {
                ["remote-fixture"] = new { services = remoteServices },
            },
        });
    }

    private static object BuildServiceSeed(
        string name,
        string state,
        string startMode,
        string[] accepts,
        string[] dependencies,
        bool interactWithDesktop = false,
        int startMs = 0,
        int stopMs = 0,
        int pauseMs = 0,
        int waitHintMs = 100,
        bool fixedCheckpoint = false,
        int reportDelayMs = 0)
    {
        return new
        {
            name,
            displayName = "Fixture " + name,
            description = "Fixture service description",
            state,
            accepts,
            startMode,
            delayed = false,
            triggers = Array.Empty<object>(),
            account = "LocalSystem",
            binaryPath = "fixture.exe",
            dependsOn = dependencies,
            interactWithDesktop,
            recovery = new
            {
                actions = new[]
                {
                    new { kind = "RestartService", delayMs = 1000 },
                    new { kind = "RunCommand", delayMs = 2000 },
                    new { kind = "None", delayMs = 0 },
                },
                resetPeriodMs = 86400000,
                command = "fixture-command.exe",
                rebootMessage = "Fixture reboot",
                runActionsOnNonCrashFailures = true,
            },
            behavior = new
            {
                startMs,
                stopMs,
                pauseMs,
                waitHintMs,
                fixedCheckpoint,
                reportDelayMs,
            },
        };
    }
}
#endif
