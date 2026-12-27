using Bwc.E2E.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Harness;

/// <summary>
/// Assembly level serialization for GUI tests. The named mutex is acquired on a dedicated thread
/// because Windows mutex ownership is thread affine, then released from that same thread during
/// cleanup. Assembly initialization also prepares the result artifact and sweeps stale sandboxes.
/// </summary>
[TestClass]
public sealed class GuiGate
{
    private const string GateName = @"Local\BwcGuiTestLock";
    private static readonly TimeSpan AcquireTimeout = TimeSpan.FromMinutes(15);

    private static Thread? _gateThread;
    private static ManualResetEventSlim? _acquired;
    private static ManualResetEventSlim? _release;
    private static Exception? _gateError;
    private static E2EConfig? _config;
    private static SandboxRegistry? _sandbox;
    private static bool _resultsStarted;
    private static volatile bool _isHeld;
    private static DateTime _runStartedUtc;

    public static bool IsHeld => _isHeld;

    public static E2EConfig Config =>
        _config ?? throw new InvalidOperationException("The E2E assembly did not initialize.");

    /// <summary>The configuration once the assembly has started, or null before that. Never throws.</summary>
    internal static E2EConfig? StartedConfig => _config;

    [AssemblyInitialize]
    public static void AssemblyInit(TestContext testContext)
    {
        _config = E2EConfig.Create();
        E2EResults.Begin(_config);
        _resultsStarted = true;
        _runStartedUtc = DateTime.UtcNow;

        // Before the gate is waited for: a ship run that points at an e2e publish folder fails here, with the artifact.
        string? flavorProblem = ShipFolderProblem(
            _config.Flavor,
            () => FlavorMetadata.FirstE2EFile(_config.PublishDir),
            _config.PublishDir);
        if (flavorProblem is not null)
        {
            E2EResults.Record("guard.flavor.ship", false, flavorProblem);
            E2EResults.Finish();
            throw new InvalidOperationException(flavorProblem);
        }

        if (string.Equals(_config.Flavor, "ship", StringComparison.Ordinal))
        {
            E2EResults.Record("guard.flavor.ship", true, $"No BWC file in the publish folder '{_config.PublishDir}' is the e2e flavor.");
        }

        AcquireGate();
        DisplayWake.Begin();

        // After the gate, so another run cannot change the machine state these read or sweep while this run holds it.
        // Read-only baselines of the real GPO folder, the SCM configuration and the scheduled tasks.
        GpoGuard.Begin();
        ScmGuard.Begin();
        TaskGuard.Begin();

        _sandbox = new SandboxRegistry(_config);
        try
        {
            SandboxSweep sweep = _sandbox.SweepStale(TimeSpan.FromHours(24));
            E2EResults.Note("sandbox.sweep", SandboxRegistry.DescribeSweep(sweep));
        }
        catch (Exception ex)
        {
            E2EResults.Record("sandbox.sweep", false, ex.Message);
        }
    }

    /// <summary>
    /// The problem with a ship run whose publish folder holds a file of the e2e flavor, or null.
    /// <paramref name="firstE2EFile"/> names that file, or returns null when there is none. It is called for a ship
    /// run only.
    /// </summary>
    internal static string? ShipFolderProblem(string flavor, Func<string?> firstE2EFile, string publishDir)
    {
        if (!string.Equals(flavor, "ship", StringComparison.Ordinal) || firstE2EFile() is not { } file)
        {
            return null;
        }

        return $"BWC_FLAVOR is ship, but '{file}' in the publish folder '{publishDir}' is the e2e flavor. " +
            "Build the ship flavor with node scripts/dotnet-build.js --rid <rid> --flavor ship, " +
            "or set BWC_PUBLISH_DIR to a ship folder.";
    }

    /// <summary>Starts the clock of one test. The matching stop is in <see cref="RecordTestOutcome"/>.</summary>
    [GlobalTestInitialize]
    public static void StartTestClock(TestContext testContext)
    {
        ControlTestSupport.PrepareDpi();
        E2ETimings.Current.TestStarted(testContext);
    }

    /// <summary>
    /// Runs after every test method. It records one outcome check per test, so the artifact fails when dotnet
    /// reports a failed test, even when the test threw before it recorded a check. An Inconclusive test records
    /// a note, because it neither passed nor failed.
    /// </summary>
    [GlobalTestCleanup]
    public static void RecordTestOutcome(TestContext testContext)
    {
        // A failed check can capture a screenshot here, on the cleanup thread.
        ControlTestSupport.PrepareDpi();
        E2ETimings.Current.TestFinished(testContext);
        string className = testContext.FullyQualifiedTestClassName ?? "UnknownClass";
        string id = $"test.{className[(className.LastIndexOf('.') + 1)..]}.{testContext.TestName}.outcome";
        UnitTestOutcome outcome = testContext.CurrentTestOutcome;
        if (outcome == UnitTestOutcome.Passed)
        {
            E2EResults.Record(id, true, "Passed.");
        }
        else if (outcome == UnitTestOutcome.Inconclusive)
        {
            E2EResults.Note(id, $"Inconclusive: {DescribeException(testContext.TestException)}");
        }
        else
        {
            E2EResults.Record(id, false, $"{outcome}: {DescribeException(testContext.TestException)}");
        }
    }

    private static string DescribeException(Exception? exception) =>
        exception is null ? "no exception was recorded" : $"{exception.GetType().Name}: {exception.Message}";

    [AssemblyCleanup]
    public static void AssemblyCleanup()
    {
        if (_sandbox is not null)
        {
            try
            {
                // Removes this run's subtree, then the BWC-E2E parent only when it is empty.
                ControlTestSupport.CleanupRegistry(Config);
                E2EResults.Note("sandbox.cleanup", $"Removed {_sandbox.RunRootDisplayPath}.");
            }
            catch (Exception ex)
            {
                E2EResults.Record("sandbox.cleanup", false, ex.Message);
            }
        }

        if (_resultsStarted)
        {
            // After the last test and before the artifact is written (never throws).
            GpoGuard.Finish();
            ScmGuard.Finish();
            TaskGuard.Finish();
        }

        try
        {
            if (_resultsStarted && _config is not null)
            {
                RecordStrayRegFiles(_config);
            }
        }
        finally
        {
            try
            {
                if (_resultsStarted)
                {
                    E2EResults.Finish();
                }
            }
            finally
            {
                try
                {
                    if (_resultsStarted && _config is not null)
                    {
                        DeleteRunData(_config);
                    }
                }
                finally
                {
                    ReleaseGate();
                }
            }
        }
    }

    /// <summary>
    /// Deletes artifacts/e2e/data/&lt;run-id&gt; after the artifact is written. The folder is kept only when the run
    /// failed and BWC_E2E_KEEP_DATA=1 is set, so a failure can be inspected. A folder that cannot be removed is
    /// reported on the console, because the artifact is already written.
    /// </summary>
    private static void DeleteRunData(E2EConfig config)
    {
        string path = Path.Combine(config.ArtifactsDir, "data", config.RunId);
        bool keep = !E2EResults.AllPassed() &&
            string.Equals(Environment.GetEnvironmentVariable("BWC_E2E_KEEP_DATA"), "1", StringComparison.Ordinal);
        if (keep)
        {
            Console.WriteLine($"Kept run data for this failed run: {path}");
            return;
        }

        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"Run data was not removed from {path}: {ex.Message}");
        }
    }

    /// <summary>
    /// Fails when a .reg file was created or changed in a user folder during this run. The suite must
    /// write every file under artifacts/e2e, so a save dialog that falls back to a default folder shows
    /// up here. Files older than the run are not counted.
    /// </summary>
    private static void RecordStrayRegFiles(E2EConfig config)
    {
        var folders = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                config.RepoRoot,
                config.PublishDir,
            }
            .Where(folder => !string.IsNullOrEmpty(folder) && Directory.Exists(folder))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var since = _runStartedUtc.AddSeconds(-1);
        var strays = new List<string>();
        foreach (string folder in folders)
        {
            foreach (string file in Directory.EnumerateFiles(folder, "*.reg", SearchOption.TopDirectoryOnly))
            {
                var info = new FileInfo(file);
                if (info.CreationTimeUtc >= since || info.LastWriteTimeUtc >= since)
                {
                    strays.Add(file);
                }
            }
        }

        E2EResults.Record(
            "files.outside-artifacts",
            strays.Count == 0,
            strays.Count == 0
                ? $"No .reg file was written during the run in {folders.Length} folders."
                : $"Written outside artifacts/e2e during the run: {string.Join(", ", strays)}.");
    }

    private static void AcquireGate()
    {
        _acquired = new ManualResetEventSlim(initialState: false);
        _release = new ManualResetEventSlim(initialState: false);
        _gateThread = new Thread(GateThread)
        {
            IsBackground = true,
            Name = "BwcGuiTestGate",
        };
        _gateThread.Start();

        if (!_acquired.Wait(AcquireTimeout))
        {
            _release.Set();
            var message = $"Timed out after {AcquireTimeout.TotalMinutes:0} minutes waiting for {GateName}. " +
                          "Another GUI test assembly is still running.";
            E2EResults.Record("gate.acquire", false, message);
            throw new TimeoutException(message);
        }

        if (_gateError is not null)
        {
            E2EResults.Record("gate.acquire", false, _gateError.Message);
            throw new InvalidOperationException($"Could not acquire {GateName}.", _gateError);
        }

        E2EResults.Note("gate.acquire", $"Acquired {GateName}.");
    }

    private static void GateThread()
    {
        var owned = false;
        try
        {
            using var mutex = new Mutex(initiallyOwned: false, GateName);
            try
            {
                try
                {
                    owned = mutex.WaitOne(AcquireTimeout);
                }
                catch (AbandonedMutexException)
                {
                    // The previous holder exited without releasing. Ownership moved to this thread.
                    owned = true;
                }
            }
            catch (Exception ex)
            {
                _gateError = ex;
                _acquired?.Set();
                return;
            }

            if (!owned)
            {
                _gateError = new TimeoutException(
                    $"Timed out after {AcquireTimeout.TotalMinutes:0} minutes waiting for {GateName}.");
                _acquired?.Set();
                return;
            }

            _isHeld = true;
            _acquired?.Set();
            _release?.Wait();

            mutex.ReleaseMutex();
            owned = false;
        }
        catch (Exception ex)
        {
            _gateError ??= ex;
            _acquired?.Set();
        }
        finally
        {
            _isHeld = false;
        }
    }

    private static void ReleaseGate()
    {
        _release?.Set();
        if (_gateThread is not null && _gateThread.IsAlive)
        {
            _gateThread.Join(TimeSpan.FromSeconds(10));
        }

        _isHeld = false;
        if (_gateThread is null || !_gateThread.IsAlive)
        {
            _acquired?.Dispose();
            _release?.Dispose();
            _acquired = null;
            _release = null;
            _gateThread = null;
        }
    }
}
