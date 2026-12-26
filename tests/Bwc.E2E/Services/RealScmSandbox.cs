using System.ComponentModel;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bwc.E2E.Harness;
using Bwc.Scm;
using Microsoft.Win32.SafeHandles;

namespace Bwc.Scm.Tests;

/// <summary>Fixed real-SCM fixture management for the elevated shared contract suite.</summary>
internal static class RealScmSandbox
{
    public static IScmContractFixture Create(string runId, string rid) =>
        RealScmContractFixture.Create(runId, rid);
}

internal sealed record ScmFixtureLayout(
    string SystemProfile,
    string LocalRoot,
    string ApplicationRoot,
    string OwnedRoot,
    string ManifestDirectory,
    string RunsDirectory)
{
    public static ScmFixtureLayout FromSystemProfile(string systemProfile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(systemProfile);
        string fullSystemProfile = Path.GetFullPath(systemProfile);
        string localRoot = Path.Combine(fullSystemProfile, "AppData", "Local");
        string applicationRoot = Path.Combine(localRoot, "BwcE2E");
        string ownedRoot = Path.Combine(applicationRoot, "Scm");
        return new ScmFixtureLayout(
            fullSystemProfile,
            localRoot,
            applicationRoot,
            ownedRoot,
            Path.Combine(ownedRoot, "manifests"),
            Path.Combine(ownedRoot, "runs"));
    }
}

internal static class ScmFixtureSecurityPolicy
{
    internal static DirectorySecurity CreateManagedDirectoryDescriptor()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        SecurityIdentifier administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
        SecurityIdentifier system = new(WellKnownSidType.LocalSystemSid, null);
        SecurityIdentifier localService = new(WellKnownSidType.LocalServiceSid, null);
        security.SetOwner(administrators);
        AddDirectoryRule(security, administrators, FileSystemRights.FullControl);
        AddDirectoryRule(security, system, FileSystemRights.FullControl);
        AddDirectoryRule(security, localService, FileSystemRights.ReadAndExecute);
        return security;
    }

    internal static FileSecurity CreateManagedFileDescriptor()
    {
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        SecurityIdentifier administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
        SecurityIdentifier system = new(WellKnownSidType.LocalSystemSid, null);
        SecurityIdentifier localService = new(WellKnownSidType.LocalServiceSid, null);
        security.SetOwner(administrators);
        AddFileRule(security, administrators, FileSystemRights.FullControl);
        AddFileRule(security, system, FileSystemRights.FullControl);
        AddFileRule(security, localService, FileSystemRights.ReadAndExecute);
        return security;
    }

    private static void AddDirectoryRule(DirectorySecurity security, SecurityIdentifier sid, FileSystemRights rights) =>
        security.AddAccessRule(new FileSystemAccessRule(
            sid,
            rights,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));

    private static void AddFileRule(FileSecurity security, SecurityIdentifier sid, FileSystemRights rights) =>
        security.AddAccessRule(new FileSystemAccessRule(sid, rights, AccessControlType.Allow));
}

internal sealed class RealScmContractFixture : IScmContractFixture
{
    private const int ManifestVersion = 1;
    private const int ErrorServiceDoesNotExist = 1060;
    private const uint ScManagerConnect = 0x0001;
    private const uint ScManagerCreateService = 0x0002;
    private const uint ServiceQueryConfig = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceEnumerateDependents = 0x0008;
    private const uint ServiceStart = 0x0010;
    private const uint ServiceStop = 0x0020;
    private const uint ServicePauseContinue = 0x0040;
    private const uint DeleteAccess = 0x00010000;
    private const uint ServiceWin32OwnProcess = 0x00000010;
    private const uint ServiceDemandStart = 0x00000003;
    private const uint ServiceDisabled = 0x00000004;
    private const uint ServiceErrorNormal = 0x00000001;
    private const int MaxBinaryBytes = 128 * 1024 * 1024;
    private static readonly TimeSpan TransitionPoll = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan CleanupTransitionDeadline = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RemovalDeadline = TimeSpan.FromSeconds(10);
    private static readonly Regex RunIdPattern = new(
        @"\A[0-9]{8}T[0-9]{6}Z-[0-9a-fA-F]{8}\z",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly JsonSerializerOptions ManifestJson = new()
    {
        WriteIndented = true,
    };

    private static readonly FixtureDefinition[] Definitions =
    [
        new(7, ServiceStartMode.Manual, [], StartDelayMs: 100, StopDelayMs: 100, PauseDelayMs: 0, AcceptsPause: false),
        new(5, ServiceStartMode.Manual, [], StartDelayMs: 100, StopDelayMs: 100, PauseDelayMs: 0, AcceptsPause: false),
        new(6, ServiceStartMode.Manual, [5], StartDelayMs: 100, StopDelayMs: 100, PauseDelayMs: 0, AcceptsPause: false),
        new(2, ServiceStartMode.Manual, [7], StartDelayMs: 100, StopDelayMs: 100, PauseDelayMs: 100, AcceptsPause: true),
        new(4, ServiceStartMode.Manual, [], StartDelayMs: 100, StopDelayMs: 100, PauseDelayMs: 0, AcceptsPause: false),
        new(1, ServiceStartMode.Manual, [], StartDelayMs: 100, StopDelayMs: 100, PauseDelayMs: 100, AcceptsPause: true),
        new(3, ServiceStartMode.Disabled, [], StartDelayMs: 0, StopDelayMs: 100, PauseDelayMs: 0, AcceptsPause: false),
        new(8, ServiceStartMode.Manual, [], StartDelayMs: 2000, StopDelayMs: 2000, PauseDelayMs: 2000, AcceptsPause: true, GivesNoHint: true),
        new(9, ServiceStartMode.Manual, [], StartDelayMs: 100, StopDelayMs: 100, PauseDelayMs: 100, AcceptsPause: true, ReportDelayMs: 1000),
    ];

    private static readonly int[] StartOrder = [7, 5, 6, 2, 4];
    private static readonly int[] CleanupOrder = [6, 5, 2, 4, 1, 3, 7, 8, 9];

    private readonly string _runId;
    private readonly string _rid;
    private readonly string _ownedRoot;
    private readonly string _runDirectory;
    private readonly string _binaryPath;
    private readonly string _manifestPath;
    private readonly IServiceManager _readOnlyManager;
    private readonly IServiceManager _writeManager;
    private readonly List<FixtureSpec> _created = [];
    private OwnedManifest _manifest;
    private bool _disposed;

    private RealScmContractFixture(
        string runId,
        string rid,
        string ownedRoot,
        IServiceManager readOnlyManager,
        IServiceManager writeManager)
    {
        _runId = runId;
        _rid = rid;
        _ownedRoot = ownedRoot;
        _runDirectory = Path.Combine(ownedRoot, "runs", runId);
        _binaryPath = Path.Combine(_runDirectory, "BwcScmTestService.exe");
        _manifestPath = Path.Combine(ownedRoot, "manifests", runId + ".json");
        _readOnlyManager = readOnlyManager;
        _writeManager = writeManager;
        _manifest = new OwnedManifest(
            ManifestVersion,
            runId,
            rid,
            _binaryPath,
            string.Empty,
            IsStaged: false,
            PendingServiceName: null,
            CreatedServiceNames: []);

        RunningServiceName = ServiceName(runId, 2);
        StoppedServiceName = ServiceName(runId, 1);
        DisabledServiceName = ServiceName(runId, 3);
        RunningNoPauseServiceName = ServiceName(runId, 4);
        ParentServiceName = ServiceName(runId, 5);
        DependentServiceName = ServiceName(runId, 6);
        DependencyServiceName = ServiceName(runId, 7);
        NoHintServiceName = ServiceName(runId, 8);
        LateReportServiceName = ServiceName(runId, 9);
        MissingServiceName = ServiceName(runId, 999);
    }

    public IServiceManager Manager => _writeManager;

    public string ComputerName => ".";

    public string RunId => _runId;

    public string RunningServiceName { get; }

    public string StoppedServiceName { get; }

    public string DisabledServiceName { get; }

    public string RunningNoPauseServiceName { get; }

    public string ParentServiceName { get; }

    public string DependentServiceName { get; }

    public string NoHintServiceName { get; }

    public string LateReportServiceName { get; }

    internal string DependencyServiceName { get; }

    public string MissingServiceName { get; }

    public ServiceStatusRecord ExpectedRunningStatus => new(
        RunningServiceName,
        ServiceState.Running,
        ServiceAcceptedControls.Stop | ServiceAcceptedControls.PauseContinue,
        CheckPoint: 0,
        WaitHint: TimeSpan.Zero,
        Win32ExitCode: 0,
        ServiceSpecificExitCode: 0);

    public ServiceConfigurationRecord ExpectedRunningConfiguration => new(
        RunningServiceName,
        DisplayName(2),
        BuildImagePath(_binaryPath, GetSpec(2, _runId)),
        LocalServiceAccount,
        [DependencyServiceName],
        string.Empty,
        ServiceStartMode.Manual,
        DelayedStart: false,
        Triggers: [],
        InteractWithDesktop: false);

    public ServiceRecoveryConfiguration ExpectedRunningRecovery => new(
        [],
        TimeSpan.Zero,
        Command: null,
        RebootMessage: null,
        RunActionsOnNonCrashFailures: false);

    public IReadOnlyList<string> ExpectedParentDependents => [DependentServiceName];

    private static string LocalServiceAccount => @"NT AUTHORITY\LocalService";

    public static RealScmContractFixture Create(string runId, string rid)
    {
        ValidateInputs(runId, rid);
        RequireElevatedToken();

        E2EConfig config = E2EConfig.Create();
        if (!rid.Equals(config.Rid, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "The SCM fixture RID does not match the validated E2E RID. No SCM operation was issued.");
        }

        string ownedRoot = EnsureProtectedRoot();
        string manifestPath = Path.Combine(ownedRoot, "manifests", runId + ".json");
        string runDirectory = Path.Combine(ownedRoot, "runs", runId);
        if (File.Exists(manifestPath)
            || Directory.Exists(manifestPath)
            || File.Exists(runDirectory)
            || Directory.Exists(runDirectory))
        {
            throw new InvalidOperationException(
                $"A fixture manifest or staging directory already exists for run '{runId}'. Ownership is ambiguous; no item was reused or removed.");
        }

        IServiceManager readOnlyManager = ServiceManager.OpenLocalReadOnly();
        SweepOlderOwnedManifests(ownedRoot, runId, readOnlyManager);

        var fixture = new RealScmContractFixture(
            runId,
            rid,
            ownedRoot,
            readOnlyManager,
            ServiceManager.OpenLocalNativeForE2E(runId));
        fixture.Initialize(config.RepoRoot);
        return fixture;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        List<Exception> errors = CleanupCreatedServices();
        if (errors.Count > 0)
        {
            throw new AggregateException(
                "The real SCM fixture could not safely clean up every service. The owned manifest and staging files were retained.",
                errors);
        }

        CompleteOwnedCleanup(_manifestPath, _ownedRoot, _manifest);
    }

    private void Initialize(string repoRoot)
    {
        bool manifestWritten = false;
        try
        {
            WriteManifest(_manifestPath, _manifest, _ownedRoot);
            manifestWritten = true;

            CreateSecureDirectory(_runDirectory);
            _manifest = _manifest with { Sha256 = CopyFixedServiceBinary(repoRoot, _rid, _binaryPath), IsStaged = true };
            WriteManifest(_manifestPath, _manifest, _ownedRoot);

            EnsureAllServiceNamesAbsent();
            foreach (FixtureDefinition definition in Definitions)
            {
                FixtureSpec spec = Bind(definition, _runId);
                _manifest = _manifest with { PendingServiceName = spec.ServiceName };
                WriteManifest(_manifestPath, _manifest, _ownedRoot);

                CreateOwnedService(spec);
                _created.Add(spec);
                _manifest = _manifest with
                {
                    PendingServiceName = null,
                    CreatedServiceNames = _created.Select(item => item.ServiceName).ToArray(),
                };
                WriteManifest(_manifestPath, _manifest, _ownedRoot);
            }

            foreach (int sequence in StartOrder)
            {
                FixtureSpec spec = GetSpec(sequence, _runId);
                VerifyStagedExecutable(_manifest);
                VerifyServiceConfiguration(_readOnlyManager.GetConfiguration(spec.ServiceName), _manifest, spec);
                _writeManager.Start(spec.ServiceName);
            }
        }
        catch (Exception setupError)
        {
            var cleanupErrors = new List<Exception>();
            bool hasManifest = manifestWritten || File.Exists(_manifestPath) || Directory.Exists(_manifestPath);
            if (hasManifest)
            {
                try
                {
                    _manifest = _manifest with
                    {
                        PendingServiceName = null,
                        CreatedServiceNames = _created.Select(item => item.ServiceName).ToArray(),
                    };
                    WriteManifest(_manifestPath, _manifest, _ownedRoot);
                }
                catch (Exception error)
                {
                    cleanupErrors.Add(new InvalidOperationException("Could not persist the partial fixture ownership manifest.", error));
                }

                cleanupErrors.AddRange(CleanupCreatedServices());
                if (cleanupErrors.Count == 0)
                {
                    try
                    {
                        CompleteOwnedCleanup(_manifestPath, _ownedRoot, _manifest);
                    }
                    catch (Exception error)
                    {
                        cleanupErrors.Add(error);
                    }
                }
            }
            else if (Directory.Exists(_runDirectory))
            {
                cleanupErrors.Add(new InvalidOperationException(
                    "A fixture staging directory exists without its protected ownership manifest; it was retained as ambiguous."));
            }

            string cleanupText = cleanupErrors.Count == 0
                ? "Partial setup was cleaned up."
                : "Cleanup needs attention: " + string.Join(" | ", cleanupErrors.Select(error => error.Message));
            throw new InvalidOperationException(
                $"Real SCM fixture setup failed for run '{_runId}': {setupError.Message} {cleanupText}",
                setupError);
        }
    }

    private void EnsureAllServiceNamesAbsent()
    {
        foreach (FixtureDefinition definition in Definitions)
        {
            string name = ServiceName(_runId, definition.Sequence);
            try
            {
                _readOnlyManager.GetStatus(name);
                throw new InvalidOperationException(
                    $"Service '{name}' already exists before fixture creation. Ownership is ambiguous; no fixture service was created.");
            }
            catch (ScmException error) when (error.NativeErrorCode == ErrorServiceDoesNotExist)
            {
                // A confirmed 1060 is the only acceptable pre-create state.
            }
        }
    }

    private void CreateOwnedService(FixtureSpec spec)
    {
        using RealScmSafeServiceHandle manager = RealScmNativeMethods.OpenSCManagerW(
            null,
            null,
            ScManagerConnect | ScManagerCreateService);
        if (manager.IsInvalid)
        {
            throw LastWin32Error("Open the local SCM to create the fixed test service", spec.ServiceName);
        }

        string? dependencies = spec.Dependencies.Length == 0
            ? null
            : string.Join('\0', spec.Dependencies) + "\0";
        string imagePath = BuildImagePath(_binaryPath, spec);
        uint startType = spec.StartMode == ServiceStartMode.Disabled ? ServiceDisabled : ServiceDemandStart;
        uint access = ServiceQueryConfig | ServiceQueryStatus | ServiceEnumerateDependents
            | ServiceStart | ServiceStop | ServicePauseContinue | DeleteAccess;
        using RealScmSafeServiceHandle service = RealScmNativeMethods.CreateServiceW(
            manager,
            spec.ServiceName,
            DisplayName(spec.Sequence),
            access,
            ServiceWin32OwnProcess,
            startType,
            ServiceErrorNormal,
            imagePath,
            null,
            IntPtr.Zero,
            dependencies,
            LocalServiceAccount,
            IntPtr.Zero);
        if (service.IsInvalid)
        {
            throw LastWin32Error("Create the fixed local LocalService fixture", spec.ServiceName);
        }
    }

    private List<Exception> CleanupCreatedServices()
    {
        var errors = new List<Exception>();
        var remaining = new HashSet<string>(_manifest.CreatedServiceNames, StringComparer.OrdinalIgnoreCase);
        foreach (int sequence in CleanupOrder)
        {
            string serviceName = ServiceName(_runId, sequence);
            if (!remaining.Contains(serviceName) && !_created.Any(spec => spec.ServiceName == serviceName))
            {
                continue;
            }

            FixtureSpec spec = GetSpec(sequence, _runId);
            try
            {
                RemoveVerifiedOwnedService(_manifest, spec, _readOnlyManager, _writeManager);
                _created.RemoveAll(item => item.ServiceName.Equals(serviceName, StringComparison.OrdinalIgnoreCase));
                remaining.Remove(serviceName);
                _manifest = _manifest with
                {
                    PendingServiceName = null,
                    CreatedServiceNames = remaining.OrderBy(name => name, StringComparer.Ordinal).ToArray(),
                };
                WriteManifest(_manifestPath, _manifest, _ownedRoot);
            }
            catch (Exception error)
            {
                errors.Add(new InvalidOperationException(
                    $"Could not clean up owned fixture service '{serviceName}': {error.Message}",
                    error));
            }
        }

        return errors;
    }

    private static void SweepOlderOwnedManifests(string ownedRoot, string currentRunId, IServiceManager readOnlyManager)
    {
        string manifestDirectory = Path.Combine(ownedRoot, "manifests");
        DateTime currentTime = ParseRunTimestamp(currentRunId);
        foreach (string entry in Directory.EnumerateFileSystemEntries(manifestDirectory).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            FileAttributes attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) != 0)
            {
                throw new InvalidOperationException(
                    $"Unexpected item in the protected SCM manifest directory: '{entry}'. Refusing stale cleanup.");
            }

            string fileName = Path.GetFileName(entry);
            if (!fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Unrecognized item in the protected SCM manifest directory: '{entry}'. Refusing stale cleanup.");
            }

            string manifestRunId = Path.GetFileNameWithoutExtension(fileName);
            ValidateRunId(manifestRunId);
            if (manifestRunId.Equals(currentRunId, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"A fixture manifest already exists for run '{currentRunId}'. Refusing to reuse or infer ownership from it.");
            }

            if (ParseRunTimestamp(manifestRunId) >= currentTime)
            {
                continue;
            }

            OwnedManifest manifest = ReadAndValidateManifest(entry, ownedRoot, manifestRunId);
            if (manifest.PendingServiceName is not null)
            {
                throw new InvalidOperationException(
                    $"Older fixture manifest '{entry}' records an in-progress service creation. Ownership is ambiguous; no service was touched.");
            }

            IServiceManager writer = ServiceManager.OpenLocalNativeForE2E(manifest.RunId);
            CleanupManifest(entry, ownedRoot, manifest, readOnlyManager, writer);
        }
    }

    private static void CleanupManifest(
        string manifestPath,
        string ownedRoot,
        OwnedManifest manifest,
        IServiceManager readOnlyManager,
        IServiceManager writeManager)
    {
        ValidateManifest(manifest, ownedRoot, manifest.RunId);
        var errors = new List<Exception>();
        var remaining = new HashSet<string>(manifest.CreatedServiceNames, StringComparer.OrdinalIgnoreCase);
        foreach (int sequence in CleanupOrder)
        {
            string serviceName = ServiceName(manifest.RunId, sequence);
            if (!remaining.Contains(serviceName))
            {
                continue;
            }

            try
            {
                FixtureSpec spec = GetSpec(sequence, manifest.RunId);
                RemoveVerifiedOwnedService(manifest, spec, readOnlyManager, writeManager);
                remaining.Remove(serviceName);
                manifest = manifest with { CreatedServiceNames = remaining.OrderBy(name => name, StringComparer.Ordinal).ToArray() };
                WriteManifest(manifestPath, manifest, ownedRoot);
            }
            catch (Exception error)
            {
                errors.Add(new InvalidOperationException(
                    $"Could not safely clean older fixture service '{serviceName}': {error.Message}",
                    error));
            }
        }

        if (errors.Count > 0)
        {
            throw new AggregateException(
                $"Stale SCM fixture cleanup refused or failed for manifest '{manifestPath}'. The manifest remains for a later retry.",
                errors);
        }

        CompleteOwnedCleanup(manifestPath, ownedRoot, manifest);
    }

    private static void RemoveVerifiedOwnedService(
        OwnedManifest manifest,
        FixtureSpec spec,
        IServiceManager readOnlyManager,
        IServiceManager writeManager)
    {
        EnsureManifestClaimsService(manifest, spec);
        ServiceConfigurationRecord? configuration = TryReadConfiguration(readOnlyManager, spec.ServiceName);
        if (configuration is null)
        {
            return;
        }

        VerifyStagedExecutable(manifest);
        VerifyServiceConfiguration(configuration, manifest, spec);

        ServiceStatusRecord status = readOnlyManager.GetStatus(spec.ServiceName);
        if (status.State != ServiceState.Stopped)
        {
            if (status.State is ServiceState.StartPending or ServiceState.StopPending
                or ServiceState.PausePending or ServiceState.ContinuePending)
            {
                status = WaitForStableStatus(readOnlyManager, spec.ServiceName, CleanupTransitionDeadline);
            }

            if (status.State != ServiceState.Stopped)
            {
                try
                {
                    writeManager.Control(spec.ServiceName, ServiceControl.Stop);
                }
                catch (ScmException error) when (error.NativeErrorCode == 1062)
                {
                    // The service stopped between the status read and control request.
                }

                status = WaitForState(readOnlyManager, spec.ServiceName, ServiceState.Stopped, CleanupTransitionDeadline);
            }
        }

        configuration = TryReadConfiguration(readOnlyManager, spec.ServiceName);
        if (configuration is null)
        {
            return;
        }

        VerifyStagedExecutable(manifest);
        VerifyServiceConfiguration(configuration, manifest, spec);
        DeleteVerifiedOwnedService(manifest, spec, configuration);
        WaitForRemoval(readOnlyManager, spec.ServiceName);
    }

    private static ServiceConfigurationRecord? TryReadConfiguration(IServiceManager manager, string serviceName)
    {
        try
        {
            return manager.GetConfiguration(serviceName);
        }
        catch (ScmException error) when (error.NativeErrorCode == ErrorServiceDoesNotExist)
        {
            return null;
        }
    }

    private static void VerifyServiceConfiguration(
        ServiceConfigurationRecord actual,
        OwnedManifest manifest,
        FixtureSpec spec)
    {
        string expectedBinaryPath = BuildImagePath(manifest.BinaryPath, spec);
        bool dependenciesMatch = actual.Dependencies.SequenceEqual(spec.Dependencies, StringComparer.OrdinalIgnoreCase);
        var mismatchedFields = new List<string>();
        if (!actual.ServiceName.Equals(spec.ServiceName, StringComparison.Ordinal))
        {
            mismatchedFields.Add("service name");
        }
        if (!actual.Account.Equals(LocalServiceAccount, StringComparison.OrdinalIgnoreCase))
        {
            mismatchedFields.Add("service account");
        }
        if (!actual.BinaryPath.Equals(expectedBinaryPath, StringComparison.OrdinalIgnoreCase))
        {
            mismatchedFields.Add("image path and arguments");
        }
        if (actual.StartMode != spec.StartMode)
        {
            mismatchedFields.Add("start mode");
        }
        if (!dependenciesMatch)
        {
            mismatchedFields.Add("dependencies");
        }

        if (mismatchedFields.Count != 0)
        {
            throw new InvalidOperationException(
                $"Owned-service verification failed for '{spec.ServiceName}'. Mismatched fields: {string.Join(", ", mismatchedFields)}. No stop or delete was issued.");
        }
    }

    private static void DeleteVerifiedOwnedService(
        OwnedManifest manifest,
        FixtureSpec spec,
        ServiceConfigurationRecord configuration)
    {
        EnsureManifestClaimsService(manifest, spec);
        VerifyStagedExecutable(manifest);
        VerifyServiceConfiguration(configuration, manifest, spec);

        string serviceName = spec.ServiceName;
        using RealScmSafeServiceHandle manager = RealScmNativeMethods.OpenSCManagerW(null, null, ScManagerConnect);
        if (manager.IsInvalid)
        {
            throw LastWin32Error("Open the local SCM for owned-service removal", serviceName);
        }

        using RealScmSafeServiceHandle service = RealScmNativeMethods.OpenServiceW(manager, serviceName, DeleteAccess);
        if (service.IsInvalid)
        {
            int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            if (error == ErrorServiceDoesNotExist)
            {
                return;
            }

            throw LastWin32Error("Open the verified owned service for removal", serviceName, error);
        }

        if (!RealScmNativeMethods.DeleteService(service))
        {
            throw LastWin32Error("Mark the verified owned service for removal", serviceName);
        }
    }

    private static ServiceStatusRecord WaitForStableStatus(
        IServiceManager manager,
        string serviceName,
        TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            ServiceStatusRecord status = manager.GetStatus(serviceName);
            if (status.State is not (ServiceState.StartPending or ServiceState.StopPending
                or ServiceState.PausePending or ServiceState.ContinuePending))
            {
                return status;
            }

            Thread.Sleep(TransitionPoll);
        }

        throw new TimeoutException(
            $"Service '{serviceName}' remained in a pending state for {timeout.TotalSeconds:0} seconds. It was not force-killed or deleted.");
    }

    private static ServiceStatusRecord WaitForState(
        IServiceManager manager,
        string serviceName,
        ServiceState target,
        TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            ServiceStatusRecord status = manager.GetStatus(serviceName);
            if (status.State == target)
            {
                return status;
            }

            if (status.State is ServiceState.StartPending or ServiceState.StopPending
                or ServiceState.PausePending or ServiceState.ContinuePending)
            {
                Thread.Sleep(TransitionPoll);
                continue;
            }

            throw new InvalidOperationException(
                $"Service '{serviceName}' reached '{status.State}' while cleanup required '{target}'. No process was force-killed.");
        }

        throw new TimeoutException(
            $"Service '{serviceName}' did not reach '{target}' within {timeout.TotalSeconds:0} seconds. It was not force-killed or deleted.");
    }

    private static void WaitForRemoval(IServiceManager manager, string serviceName)
    {
        DateTime deadline = DateTime.UtcNow + RemovalDeadline;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                _ = manager.GetStatus(serviceName);
                Thread.Sleep(TransitionPoll);
            }
            catch (ScmException error) when (error.NativeErrorCode == ErrorServiceDoesNotExist)
            {
                return;
            }
        }

        throw new TimeoutException(
            $"Service '{serviceName}' remained queryable after DeleteService for {RemovalDeadline.TotalSeconds:0} seconds; expected Win32 error 1060. The manifest was retained.");
    }

    private static void CompleteOwnedCleanup(string manifestPath, string ownedRoot, OwnedManifest manifest)
    {
        ScmFixtureLayout layout = VerifyManagedLayout(ownedRoot);
        ValidateManifest(manifest, layout.OwnedRoot, manifest.RunId);
        string expectedManifestPath = Path.Combine(layout.ManifestDirectory, manifest.RunId + ".json");
        if (!Path.GetFullPath(manifestPath).Equals(expectedManifestPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The owned SCM manifest path does not match the fixed fixture layout.");
        }

        if (manifest.CreatedServiceNames.Length != 0 || manifest.PendingServiceName is not null)
        {
            throw new InvalidOperationException(
                $"Owned SCM manifest '{manifestPath}' still records service ownership. Retaining staging files.");
        }

        string expectedDirectory = Path.GetDirectoryName(manifest.BinaryPath)!;
        RemoveOwnedStagingDirectory(expectedDirectory, manifest.BinaryPath);
        if (File.Exists(manifestPath))
        {
            EnsureNoReparsePoint(manifestPath, isDirectory: false);
            VerifyManagedFileSecurity(manifestPath);
            File.Delete(manifestPath);
        }
    }

    private static void RemoveOwnedStagingDirectory(string runDirectory, string binaryPath)
    {
        if (!Directory.Exists(runDirectory))
        {
            return;
        }

        EnsureNoReparsePoint(runDirectory, isDirectory: true);
        VerifyManagedDirectorySecurity(runDirectory);
        foreach (string entry in Directory.EnumerateFileSystemEntries(runDirectory))
        {
            string fullPath = Path.GetFullPath(entry);
            if (!fullPath.Equals(binaryPath, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Unexpected item in the owned SCM staging directory '{runDirectory}': '{entry}'. Refusing recursive deletion.");
            }

            EnsureNoReparsePoint(fullPath, isDirectory: false);
            VerifyManagedFileSecurity(fullPath);
            File.Delete(fullPath);
        }

        Directory.Delete(runDirectory, recursive: false);
    }

    private static string CopyFixedServiceBinary(string repoRoot, string rid, string stagedBinaryPath)
    {
        string source = Path.GetFullPath(Path.Combine(
            repoRoot,
            "artifacts",
            "e2e",
            "scm-test-service",
            rid,
            "BwcScmTestService.exe"));
        if (!File.Exists(source))
        {
            throw new FileNotFoundException(
                $"The fixed SCM test-service executable is missing at '{source}'. Build the E2E project first.",
                source);
        }

        EnsureNoReparsePath(source, includeLeaf: true);

        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.SequentialScan);
        if (input.Length is <= 0 or > MaxBinaryBytes)
        {
            throw new InvalidDataException($"The fixed SCM test-service executable has an invalid size: {input.Length} bytes.");
        }

        using (var output = new FileStream(stagedBinaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.SequentialScan))
        {
            input.CopyTo(output);
            output.Flush(flushToDisk: true);
        }

        SetProtectedFileSecurity(stagedBinaryPath);
        EnsureNoReparsePoint(stagedBinaryPath, isDirectory: false);
        VerifyManagedFileSecurity(stagedBinaryPath);
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(stagedBinaryPath))).ToLowerInvariant();
    }

    private static void VerifyStagedExecutable(OwnedManifest manifest)
    {
        if (!manifest.IsStaged || !Regex.IsMatch(manifest.Sha256, @"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant))
        {
            throw new InvalidOperationException("The owned manifest does not prove a completed fixed-binary staging step.");
        }

        ScmFixtureLayout layout = VerifyCurrentManagedLayout();
        ValidateManifest(manifest, layout.OwnedRoot, manifest.RunId);
        EnsureNoReparsePath(manifest.BinaryPath, includeLeaf: true);
        VerifyManagedDirectoryPath(Path.GetDirectoryName(manifest.BinaryPath)!);
        VerifyManagedFileSecurity(manifest.BinaryPath);
        using var stream = new FileStream(manifest.BinaryPath, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.SequentialScan);
        string actualHash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        if (!actualHash.Equals(manifest.Sha256, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"The staged SCM test-service executable hash changed for run '{manifest.RunId}'. No stop or delete was issued.");
        }
    }

    private static string EnsureProtectedRoot()
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrWhiteSpace(windows))
        {
            throw new InvalidOperationException("Windows did not provide its fixed system directory; the SCM fixture did not run.");
        }

        string systemProfile = Path.GetFullPath(Path.Combine(windows, "System32", "config", "systemprofile"));
        ScmFixtureLayout layout = ScmFixtureLayout.FromSystemProfile(systemProfile);
        VerifyExistingProtectedChain(layout.LocalRoot);

        // SystemProfile, AppData, and Local are OS-owned. Inspect their current protections but
        // never create them or rewrite their ACLs. Only the fixture-owned descendants are managed.
        EnsureManagedDirectory(layout.ApplicationRoot, parentIsOsOwned: true);
        EnsureManagedDirectory(layout.OwnedRoot);
        EnsureManagedDirectory(layout.ManifestDirectory);
        EnsureManagedDirectory(layout.RunsDirectory);
        _ = VerifyManagedLayout(layout.OwnedRoot);
        return layout.OwnedRoot;
    }

    private static ScmFixtureLayout VerifyManagedLayout(string ownedRoot)
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrWhiteSpace(windows))
        {
            throw new InvalidOperationException("Windows did not provide its fixed system directory; the SCM fixture did not run.");
        }

        string systemProfile = Path.GetFullPath(Path.Combine(windows, "System32", "config", "systemprofile"));
        ScmFixtureLayout layout = ScmFixtureLayout.FromSystemProfile(systemProfile);
        if (!layout.OwnedRoot.Equals(Path.GetFullPath(ownedRoot), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The SCM fixture root does not match the fixed system-profile layout.");
        }

        VerifyExistingProtectedChain(layout.LocalRoot);
        VerifyManagedDirectoryPath(layout.ApplicationRoot);
        VerifyManagedDirectoryPath(layout.OwnedRoot);
        VerifyManagedDirectoryPath(layout.ManifestDirectory);
        VerifyManagedDirectoryPath(layout.RunsDirectory);
        return layout;
    }

    private static ScmFixtureLayout VerifyCurrentManagedLayout()
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrWhiteSpace(windows))
        {
            throw new InvalidOperationException("Windows did not provide its fixed system directory; the SCM fixture did not run.");
        }

        string systemProfile = Path.GetFullPath(Path.Combine(windows, "System32", "config", "systemprofile"));
        ScmFixtureLayout layout = ScmFixtureLayout.FromSystemProfile(systemProfile);
        return VerifyManagedLayout(layout.OwnedRoot);
    }

    private static void VerifyManagedDirectoryPath(string path)
    {
        EnsureNoReparsePoint(path, isDirectory: true);
        VerifyManagedDirectorySecurity(path);
    }

    private static void VerifyExistingProtectedChain(string target)
    {
        string volume = Path.GetPathRoot(target)
            ?? throw new InvalidOperationException($"The protected SCM root '{target}' is not rooted.");
        string current = volume;
        VerifyExistingAncestor(current);
        foreach (string part in target[volume.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            VerifyExistingAncestor(current);
        }
    }

    private static void VerifyExistingAncestor(string path)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"Cannot inspect protected SCM path component '{path}'. No service was registered.",
                error);
        }

        if ((attributes & FileAttributes.Directory) == 0 || (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException(
                $"Protected SCM path component '{path}' is not a plain directory. No service was registered.");
        }

        VerifyNoWeakerWriters(
            path,
            requireProtectedDacl: false,
            requireAdminOwner: false,
            rejectChildCreation: false);
    }

    private static void EnsureManagedDirectory(string directory, bool parentIsOsOwned = false)
    {
        string fullPath = Path.GetFullPath(directory);
        if (!Directory.Exists(fullPath))
        {
            string parent = Path.GetDirectoryName(fullPath)
                ?? throw new InvalidOperationException($"The protected SCM staging path '{fullPath}' has no parent.");
            if (!Directory.Exists(parent))
            {
                throw new DirectoryNotFoundException("A protected SCM directory parent is missing; no service was registered.");
            }

            EnsureNoReparsePoint(parent, isDirectory: true);
            if (parentIsOsOwned)
            {
                VerifyNoWeakerWriters(
                    parent,
                    requireProtectedDacl: false,
                    requireAdminOwner: false,
                    rejectChildCreation: true);
            }
            else
            {
                VerifyManagedDirectorySecurity(parent);
            }

            new DirectoryInfo(fullPath).Create(ScmFixtureSecurityPolicy.CreateManagedDirectoryDescriptor());
        }

        EnsureNoReparsePoint(fullPath, isDirectory: true);
        VerifyManagedDirectorySecurity(fullPath);
    }

    private static void CreateSecureDirectory(string directory) => EnsureManagedDirectory(directory);

    private static void SetProtectedFileSecurity(string file)
    {
        FileSecurity security = ScmFixtureSecurityPolicy.CreateManagedFileDescriptor();
        new FileInfo(file).SetAccessControl(security);
    }

    private static void VerifyManagedDirectorySecurity(string path)
    {
        DirectorySecurity security = new DirectoryInfo(path).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        VerifySecurity(
            path,
            security,
            security.GetAccessRules(includeExplicit: true, includeInherited: true, targetType: typeof(SecurityIdentifier)),
            requireProtectedDacl: true,
            requireAdminOwner: true,
            rejectChildCreation: false);
    }

    private static void VerifyManagedFileSecurity(string path)
    {
        FileSecurity security = new FileInfo(path).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        VerifySecurity(
            path,
            security,
            security.GetAccessRules(includeExplicit: true, includeInherited: true, targetType: typeof(SecurityIdentifier)),
            requireProtectedDacl: true,
            requireAdminOwner: true,
            rejectChildCreation: false);
    }

    private static void VerifyNoWeakerWriters(string path, bool requireProtectedDacl, bool requireAdminOwner)
    {
        DirectorySecurity security = new DirectoryInfo(path).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        VerifySecurity(
            path,
            security,
            security.GetAccessRules(includeExplicit: true, includeInherited: true, targetType: typeof(SecurityIdentifier)),
            requireProtectedDacl,
            requireAdminOwner,
            rejectChildCreation: false);
    }

    private static void VerifyNoWeakerWriters(
        string path,
        bool requireProtectedDacl,
        bool requireAdminOwner,
        bool rejectChildCreation)
    {
        DirectorySecurity security = new DirectoryInfo(path).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        VerifySecurity(
            path,
            security,
            security.GetAccessRules(includeExplicit: true, includeInherited: true, targetType: typeof(SecurityIdentifier)),
            requireProtectedDacl,
            requireAdminOwner,
            rejectChildCreation);
    }

    private static void VerifySecurity(
        string path,
        ObjectSecurity security,
        AuthorizationRuleCollection rules,
        bool requireProtectedDacl,
        bool requireAdminOwner,
        bool rejectChildCreation)
    {
        SecurityIdentifier administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
        SecurityIdentifier system = new(WellKnownSidType.LocalSystemSid, null);
        SecurityIdentifier trustedInstaller = ResolveTrustedInstallerSid();
        SecurityIdentifier localService = new(WellKnownSidType.LocalServiceSid, null);
        bool isDirectory = security is DirectorySecurity;
        if (!isDirectory && security is not FileSecurity)
        {
            throw new InvalidOperationException($"Protected SCM item '{path}' has an unsupported security descriptor type.");
        }

        IdentityReference ownerReference = security.GetOwner(typeof(SecurityIdentifier))
            ?? throw new InvalidOperationException($"Protected SCM item '{path}' has no readable owner.");
        if (ownerReference is not SecurityIdentifier owner)
        {
            throw new InvalidOperationException($"Protected SCM item '{path}' has an unrecognized owner identity.");
        }
        if (requireAdminOwner && !owner.Equals(administrators))
        {
            throw new InvalidOperationException($"Protected SCM item '{path}' is not owned by BUILTIN\\Administrators.");
        }

        if (!requireAdminOwner
            && !owner.Equals(administrators)
            && !owner.Equals(system)
            && !owner.Equals(trustedInstaller))
        {
            throw new InvalidOperationException(
                $"Protected SCM ancestor '{path}' has an untrusted owner '{owner}'. No service was registered.");
        }

        if (requireProtectedDacl && !security.AreAccessRulesProtected)
        {
            throw new InvalidOperationException($"Protected SCM item '{path}' inherits its DACL. No service was registered.");
        }

        const int GenericWrite = unchecked((int)0x40000000);
        const int GenericAll = 0x10000000;
        FileSystemRights unsafeWrite = FileSystemRights.WriteAttributes
            | FileSystemRights.WriteExtendedAttributes
            | FileSystemRights.Delete
            | FileSystemRights.DeleteSubdirectoriesAndFiles
            | FileSystemRights.ChangePermissions
            | FileSystemRights.TakeOwnership;
        if (!isDirectory)
        {
            unsafeWrite |= FileSystemRights.CreateFiles | FileSystemRights.AppendData;
        }

        bool localServiceHasReadExecute = false;
        foreach (FileSystemAccessRule rule in rules)
        {
            if (rule.AccessControlType != AccessControlType.Allow)
            {
                continue;
            }

            bool inheritOnly = (rule.PropagationFlags & PropagationFlags.InheritOnly) != 0;
            bool managedChildTemplate = requireAdminOwner
                && isDirectory
                && inheritOnly
                && rule.InheritanceFlags != InheritanceFlags.None;
            if (inheritOnly && !managedChildTemplate)
            {
                continue;
            }

            var sid = (SecurityIdentifier)rule.IdentityReference;
            if (requireAdminOwner
                && !inheritOnly
                && sid.Equals(localService)
                && (rule.FileSystemRights & FileSystemRights.ReadAndExecute) == FileSystemRights.ReadAndExecute)
            {
                localServiceHasReadExecute = true;
            }

            int accessMask = (int)rule.FileSystemRights;
            bool hasUnsafeWrite = (rule.FileSystemRights & unsafeWrite) != 0
                || (accessMask & (GenericWrite | GenericAll)) != 0;
            bool hasChildCreation = isDirectory
                && (rejectChildCreation || requireAdminOwner)
                && (rule.FileSystemRights & (FileSystemRights.CreateFiles | FileSystemRights.CreateDirectories)) != 0;
            if (!hasUnsafeWrite && !hasChildCreation)
            {
                continue;
            }

            bool trusted = sid.Equals(administrators)
                || sid.Equals(system)
                || (!requireAdminOwner && sid.Equals(trustedInstaller));
            if (!trusted && (hasUnsafeWrite || hasChildCreation))
            {
                throw new InvalidOperationException(
                    $"Protected SCM item '{path}' grants write or ownership rights to '{sid}'. No service was registered or touched.");
            }

            if (requireAdminOwner && sid.Equals(localService) && hasUnsafeWrite)
            {
                throw new InvalidOperationException(
                    $"Protected SCM item '{path}' grants LocalService write access; the fixture requires read and execute only.");
            }
        }

        if (requireAdminOwner && !localServiceHasReadExecute)
        {
            throw new InvalidOperationException(
                $"Protected SCM item '{path}' does not grant LocalService read and execute access.");
        }
    }

    private static SecurityIdentifier ResolveTrustedInstallerSid()
    {
        try
        {
            return (SecurityIdentifier)new NTAccount(@"NT SERVICE\TrustedInstaller").Translate(typeof(SecurityIdentifier));
        }
        catch (IdentityNotMappedException error)
        {
            throw new InvalidOperationException(
                "The local TrustedInstaller service SID could not be resolved; no service was registered.",
                error);
        }
    }

    private static void WriteManifest(string path, OwnedManifest manifest, string ownedRoot)
    {
        ScmFixtureLayout layout = VerifyManagedLayout(ownedRoot);
        ValidateManifest(manifest, layout.OwnedRoot, manifest.RunId);
        string expectedManifestPath = Path.Combine(layout.ManifestDirectory, manifest.RunId + ".json");
        if (!Path.GetFullPath(path).Equals(expectedManifestPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The SCM manifest path does not match the fixed fixture layout.");
        }

        string directory = Path.GetDirectoryName(path)!;
        EnsureNoReparsePoint(directory, isDirectory: true);
        VerifyManagedDirectorySecurity(directory);
        if (Directory.Exists(path))
        {
            throw new InvalidOperationException($"SCM manifest path '{path}' unexpectedly names a directory.");
        }
        if (File.Exists(path))
        {
            EnsureNoReparsePoint(path, isDirectory: false);
            VerifyManagedFileSecurity(path);
        }

        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, manifest, ManifestJson);
                stream.Flush(flushToDisk: true);
            }

            SetProtectedFileSecurity(temporary);
            VerifyManagedFileSecurity(temporary);
            File.Move(temporary, path, overwrite: true);
            EnsureNoReparsePoint(path, isDirectory: false);
            VerifyManagedFileSecurity(path);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static OwnedManifest ReadAndValidateManifest(string path, string ownedRoot, string expectedRunId)
    {
        ScmFixtureLayout layout = VerifyManagedLayout(ownedRoot);
        string expectedManifestPath = Path.Combine(layout.ManifestDirectory, expectedRunId + ".json");
        if (!Path.GetFullPath(path).Equals(expectedManifestPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The SCM manifest path does not match the fixed fixture layout.");
        }

        EnsureNoReparsePoint(path, isDirectory: false);
        VerifyManagedFileSecurity(path);
        OwnedManifest? manifest;
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            manifest = JsonSerializer.Deserialize<OwnedManifest>(stream, ManifestJson);
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Owned SCM manifest '{path}' cannot be read safely.", error);
        }

        if (manifest is null)
        {
            throw new InvalidOperationException($"Owned SCM manifest '{path}' is empty.");
        }

        ValidateManifest(manifest, ownedRoot, expectedRunId);
        return manifest;
    }

    private static void ValidateManifest(OwnedManifest manifest, string ownedRoot, string expectedRunId)
    {
        ValidateRunId(manifest.RunId);
        if (manifest.Version != ManifestVersion
            || !manifest.RunId.Equals(expectedRunId, StringComparison.Ordinal)
            || manifest.Rid is not ("win-x64" or "win-arm64")
            || string.IsNullOrWhiteSpace(manifest.BinaryPath)
            || manifest.Sha256 is null
            || !manifest.BinaryPath.Equals(ExpectedBinaryPath(ownedRoot, manifest.RunId), StringComparison.OrdinalIgnoreCase)
            || manifest.CreatedServiceNames is null)
        {
            throw new InvalidOperationException(
                $"SCM manifest for run '{expectedRunId}' has an unsupported version or does not match the exact protected staging layout.");
        }

        if (manifest.IsStaged && !Regex.IsMatch(manifest.Sha256, @"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant))
        {
            throw new InvalidOperationException($"SCM manifest for run '{expectedRunId}' has an invalid staged executable hash.");
        }

        if (!manifest.IsStaged && (manifest.Sha256.Length != 0 || manifest.CreatedServiceNames.Length != 0))
        {
            throw new InvalidOperationException($"SCM manifest for run '{expectedRunId}' claims services before the fixed executable was staged.");
        }

        var allowed = Definitions.Select(definition => ServiceName(manifest.RunId, definition.Sequence))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string serviceName in manifest.CreatedServiceNames)
        {
            if (!allowed.Contains(serviceName) || !unique.Add(serviceName))
            {
                throw new InvalidOperationException(
                    $"SCM manifest for run '{expectedRunId}' contains an unowned or duplicate service name '{serviceName}'.");
            }
        }

        if (manifest.PendingServiceName is not null && !allowed.Contains(manifest.PendingServiceName))
        {
            throw new InvalidOperationException(
                $"SCM manifest for run '{expectedRunId}' has an unrecognized in-progress service name.");
        }
    }

    private static void EnsureManifestClaimsService(OwnedManifest manifest, FixtureSpec spec)
    {
        if (!manifest.CreatedServiceNames.Contains(spec.ServiceName, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Owned manifest for run '{manifest.RunId}' does not claim service '{spec.ServiceName}'.");
        }
    }

    private static FixtureSpec Bind(FixtureDefinition definition, string runId) => new(
        definition.Sequence,
        ServiceName(runId, definition.Sequence),
        DisplayName(definition.Sequence),
        definition.StartMode,
        definition.Dependencies.Select(sequence => ServiceName(runId, sequence)).ToArray(),
        definition.StartDelayMs,
        definition.StopDelayMs,
        definition.PauseDelayMs,
        definition.AcceptsPause,
        definition.GivesNoHint,
        definition.ReportDelayMs);

    private static FixtureSpec GetSpec(int sequence, string runId) =>
        Bind(GetDefinition(sequence), runId);

    private static FixtureDefinition GetDefinition(int sequence) =>
        Definitions.SingleOrDefault(definition => definition.Sequence == sequence)
            ?? throw new InvalidOperationException($"Unknown fixed SCM fixture sequence '{sequence}'.");

    // A manifest of an older run is checked against this text. The command line of an existing sequence must not change.
    private static string BuildImagePath(string binaryPath, FixtureSpec spec)
    {
        string imagePath = $"\"{binaryPath}\" --service-name {spec.ServiceName}"
            + $" --start-ms {spec.StartDelayMs.ToString(CultureInfo.InvariantCulture)}"
            + $" --stop-ms {spec.StopDelayMs.ToString(CultureInfo.InvariantCulture)}"
            + $" --pause-ms {spec.PauseDelayMs.ToString(CultureInfo.InvariantCulture)}"
            + (spec.GivesNoHint ? " --wait-hint-ms 0 --fixed-checkpoint" : " --wait-hint-ms 500");
        if (!spec.AcceptsPause)
        {
            imagePath += " --no-pause";
        }
        if (spec.ReportDelayMs != 0)
        {
            imagePath += $" --report-delay-ms {spec.ReportDelayMs.ToString(CultureInfo.InvariantCulture)}";
        }

        return imagePath;
    }

    private static string DisplayName(int sequence) => $"BWC E2E SCM Fixture {sequence}";

    private static string ServiceName(string runId, int sequence) =>
        $"BwcE2E-{runId}-{sequence.ToString(CultureInfo.InvariantCulture)}";

    private static string ExpectedBinaryPath(string ownedRoot, string runId) =>
        Path.GetFullPath(Path.Combine(ownedRoot, "runs", runId, "BwcScmTestService.exe"));

    private static void ValidateInputs(string runId, string rid)
    {
        ValidateRunId(runId);
        if (rid is not ("win-x64" or "win-arm64"))
        {
            throw new ArgumentException("The SCM fixture accepts only the current E2E Windows RID.", nameof(rid));
        }
    }

    private static void ValidateRunId(string runId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        if (!RunIdPattern.IsMatch(runId))
        {
            throw new ArgumentException(
                "The SCM fixture run id must be a UTC timestamp plus eight hexadecimal characters.",
                nameof(runId));
        }
    }

    private static DateTime ParseRunTimestamp(string runId)
    {
        ValidateRunId(runId);
        if (!DateTime.TryParseExact(
            runId[..16],
            "yyyyMMdd'T'HHmmss'Z'",
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out DateTime parsed))
        {
            throw new InvalidOperationException($"SCM fixture run id '{runId}' has an invalid UTC timestamp.");
        }

        return parsed;
    }

    private static void RequireElevatedToken()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        if (!principal.IsInRole(WindowsBuiltInRole.Administrator))
        {
            throw new InvalidOperationException("The real SCM fixture requires the enabled Administrators group. No SCM operation was issued.");
        }
    }

    private static Exception LastWin32Error(string operation, string serviceName, int? capturedError = null)
    {
        int code = capturedError ?? System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        return new Win32Exception(code, $"{operation} for '{serviceName}' failed with Win32 error {code}.");
    }

    private static void EnsureNoReparsePath(string path, bool includeLeaf)
    {
        string fullPath = Path.GetFullPath(path);
        string volume = Path.GetPathRoot(fullPath)
            ?? throw new InvalidOperationException($"Path '{path}' is not rooted.");
        string[] parts = fullPath[volume.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        string current = volume;
        int count = includeLeaf ? parts.Length : Math.Max(0, parts.Length - 1);
        for (int index = 0; index < count; index++)
        {
            current = Path.Combine(current, parts[index]);
            EnsureNoReparsePoint(current, isDirectory: index < parts.Length - 1 || Directory.Exists(current));
        }
    }

    private static void EnsureNoReparsePoint(string path, bool isDirectory)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Cannot inspect SCM fixture path '{path}'.", error);
        }

        if ((attributes & FileAttributes.ReparsePoint) != 0
            || isDirectory != ((attributes & FileAttributes.Directory) != 0))
        {
            throw new InvalidOperationException($"SCM fixture path '{path}' is a reparse point or has the wrong file type.");
        }
    }

    private sealed record FixtureDefinition(
        int Sequence,
        ServiceStartMode StartMode,
        int[] Dependencies,
        uint StartDelayMs,
        uint StopDelayMs,
        uint PauseDelayMs,
        bool AcceptsPause,
        bool GivesNoHint = false,
        uint ReportDelayMs = 0);

    private sealed record FixtureSpec(
        int Sequence,
        string ServiceName,
        string DisplayName,
        ServiceStartMode StartMode,
        string[] Dependencies,
        uint StartDelayMs,
        uint StopDelayMs,
        uint PauseDelayMs,
        bool AcceptsPause,
        bool GivesNoHint,
        uint ReportDelayMs);

    private sealed record OwnedManifest(
        int Version,
        string RunId,
        string Rid,
        string BinaryPath,
        string Sha256,
        bool IsStaged,
        string? PendingServiceName,
        string[] CreatedServiceNames);


}
