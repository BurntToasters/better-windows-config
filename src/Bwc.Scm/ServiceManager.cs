namespace Bwc.Scm;

using Bwc.Scm.Native;

/// <summary>The only public implementation of the service-manager contract.</summary>
public sealed class ServiceManager : IServiceManager
{
    private static readonly object TicketAuthority = new();
    private readonly IScmBackend _backend;
    private readonly IScmWritePolicy _writePolicy;
    private readonly Operations.ServiceOperationRunner _operationRunner;
    private readonly WriteTicket _writeTicket = new(TicketAuthority);

#if BWC_E2E
    /// <summary>
    /// Creates an E2E-flavor manager backed only by the seed selected through the E2E environment.
    /// The production build has no constructor that can select this backend.
    /// </summary>
    public ServiceManager(string? computerName = null, IScmWritePolicy? writePolicy = null)
    {
        ValidateComputerName(computerName);
        ComputerName = computerName;
        IScmClock clock = new Operations.SystemScmClock();
        Fake.FakeScmSeedLoadResult loadedSeed = Fake.FakeScmSeed.LoadFromEnvironment();
        var backend = new Fake.FakeScmBackend(loadedSeed.Seed, computerName, loadedSeed.Journal, clock);
        _backend = backend;
        _writePolicy = loadedSeed.IsValid && writePolicy is not null
            ? new Fake.FakeScmWritePolicy(writePolicy, backend)
            : new DenyAllScmWritePolicy();
        _operationRunner = new Operations.ServiceOperationRunner(clock);
    }

    /// <summary>Creates a local native manager limited to the current E2E service-name sandbox.</summary>
    public static ServiceManager OpenLocalNativeForE2E(string runId) =>
        new(null, new SandboxScmWritePolicy(runId), new NativeScmBackend(null));
#else
    /// <summary>Creates a native manager using only the caller's current Windows permissions.</summary>
    public ServiceManager(string? computerName = null, IScmWritePolicy? writePolicy = null)
        : this(computerName, writePolicy ?? new ShippingScmWritePolicy(), new NativeScmBackend(computerName))
    {
    }
#endif

    /// <summary>Opens the local SCM for reads and fixes the write policy to deny every mutation.</summary>
    public static ServiceManager OpenLocalReadOnly() =>
        new(null, new DenyAllScmWritePolicy(), new NativeScmBackend(null));

    /// <summary>
    /// Takes the back end and the clock, so that tests can run the time limits without waiting for them.
    /// </summary>
    internal ServiceManager(
        string? computerName,
        IScmWritePolicy writePolicy,
        IScmBackend backend,
        IScmClock? clock = null)
    {
        ValidateComputerName(computerName);
        ArgumentNullException.ThrowIfNull(writePolicy);
        ArgumentNullException.ThrowIfNull(backend);
        ComputerName = computerName;
        _writePolicy = writePolicy;
        _backend = backend;
        _operationRunner = new Operations.ServiceOperationRunner(clock ?? new Operations.SystemScmClock());
    }

    public string? ComputerName { get; }

    public IReadOnlyList<ServiceRecord> EnumerateServices(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _backend.EnumerateServices(cancellationToken);
    }

    public ServiceStatusRecord GetStatus(string serviceName, CancellationToken cancellationToken = default)
    {
        ValidateServiceName(serviceName);
        cancellationToken.ThrowIfCancellationRequested();
        return _backend.GetStatus(serviceName, cancellationToken);
    }

    public ServiceConfigurationRecord GetConfiguration(string serviceName, CancellationToken cancellationToken = default)
    {
        ValidateServiceName(serviceName);
        cancellationToken.ThrowIfCancellationRequested();
        return _backend.GetConfiguration(serviceName, cancellationToken);
    }

    public ServiceRecoveryConfiguration GetRecoveryConfiguration(string serviceName, CancellationToken cancellationToken = default)
    {
        ValidateServiceName(serviceName);
        cancellationToken.ThrowIfCancellationRequested();
        return _backend.GetRecoveryConfiguration(serviceName, cancellationToken);
    }

    public IReadOnlyList<ServiceRecord> GetDependents(string serviceName, CancellationToken cancellationToken = default)
    {
        ValidateServiceName(serviceName);
        cancellationToken.ThrowIfCancellationRequested();
        return _backend.GetDependents(serviceName, cancellationToken);
    }

    public bool CanChangeConfiguration(string serviceName, CancellationToken cancellationToken = default)
    {
        ValidateServiceName(serviceName);
        cancellationToken.ThrowIfCancellationRequested();
        return _backend.CanChangeConfiguration(serviceName, cancellationToken);
    }

    public void Start(
        string serviceName,
        IReadOnlyList<string>? startParameters = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DemandWrite(serviceName, ScmWriteOperation.StartService);
        ValidateServiceName(serviceName);
        _operationRunner.Start(_backend, _writeTicket, serviceName, startParameters, cancellationToken);
    }

    public void Control(
        string serviceName,
        ServiceControl control,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(control))
        {
            throw new ArgumentOutOfRangeException(nameof(control));
        }

        cancellationToken.ThrowIfCancellationRequested();
        DemandWrite(serviceName, ScmWriteOperation.ControlService);
        ValidateServiceName(serviceName);
        _operationRunner.Control(_backend, _writeTicket, serviceName, control, cancellationToken);
    }

    public ServiceStatusRecord WaitForStableStatus(string serviceName, CancellationToken cancellationToken = default)
    {
        ValidateServiceName(serviceName);
        return _operationRunner.WaitForStableStatus(_backend, serviceName, cancellationToken);
    }

    public void EnsureStopped(string serviceName, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DemandWrite(serviceName, ScmWriteOperation.ControlService);
        ValidateServiceName(serviceName);
        _operationRunner.EnsureStopped(_backend, _writeTicket, serviceName, cancellationToken);
    }

    public void ChangeConfiguration(
        string serviceName,
        ServiceConfigurationChange change,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.StartMode is { } startMode && !Enum.IsDefined(startMode))
        {
            throw new ArgumentOutOfRangeException(nameof(change));
        }

        if (change.Account is { } account)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(account.AccountName);
        }

        cancellationToken.ThrowIfCancellationRequested();
        DemandWrite(serviceName, ScmWriteOperation.ChangeConfiguration);
        ValidateServiceName(serviceName);
        _backend.ChangeConfiguration(_writeTicket, serviceName, change, cancellationToken);
    }

    public void ChangeRecoveryConfiguration(
        string serviceName,
        ServiceRecoveryConfiguration change,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(change.Actions);
        if (change.Actions.Any(action => action is null || !Enum.IsDefined(action.Kind) || action.Delay < TimeSpan.Zero)
            || change.ResetPeriod < TimeSpan.Zero)
        {
            throw new ArgumentException("Recovery configuration contains an invalid action or duration.", nameof(change));
        }

        cancellationToken.ThrowIfCancellationRequested();
        DemandWrite(serviceName, ScmWriteOperation.ChangeRecoveryConfiguration);
        ValidateServiceName(serviceName);
        _backend.ChangeRecoveryConfiguration(_writeTicket, serviceName, change, cancellationToken);
    }

    public void GrantLogonRight(
        string serviceName,
        string accountName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountName);
        cancellationToken.ThrowIfCancellationRequested();
        DemandWrite(serviceName, ScmWriteOperation.GrantLogonRight);
        ValidateServiceName(serviceName);
        _backend.GrantLogonRight(_writeTicket, serviceName, accountName, cancellationToken);
    }

    internal static string ValidateServiceName(string serviceName)
    {
        ArgumentNullException.ThrowIfNull(serviceName);
        if (string.IsNullOrWhiteSpace(serviceName)
            || !string.Equals(serviceName, serviceName.Trim(), StringComparison.Ordinal)
            || serviceName.Length > 256
            || serviceName is "." or ".."
            || serviceName.Any(character => char.IsControl(character) || character is '\\' or '/'))
        {
            throw new ArgumentException("A valid service name is required.", nameof(serviceName));
        }

        return serviceName;
    }

    private void DemandWrite(string serviceName, ScmWriteOperation operation) =>
        _writePolicy.DemandAllowed(new ScmWriteRequest(ComputerName, serviceName, operation));

    private static void ValidateComputerName(string? computerName)
    {
        if (computerName is null)
        {
            return;
        }

        if (computerName.Length == 0
            || !string.Equals(computerName, computerName.Trim(), StringComparison.Ordinal)
            || computerName.Any(char.IsControl)
            || !IsValidComputerNameShape(computerName))
        {
            throw new ArgumentException("A valid computer target is required.", nameof(computerName));
        }
    }

    private static bool IsValidComputerNameShape(string computerName)
    {
        if (computerName is "." or "localhost" or "127.0.0.1" or "::1" or "[::1]")
        {
            return true;
        }

        string host = computerName.StartsWith("\\\\", StringComparison.Ordinal)
            ? computerName[2..]
            : computerName;
        if (host.Length == 0 || host.Contains('\\') || host.Contains('/'))
        {
            return false;
        }

        return host.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '.' or '-' or '_' or ':' or '[' or ']');
    }

    /// <summary>A capability token whose private construction is limited to this manager.</summary>
    internal sealed class WriteTicket
    {
        internal WriteTicket(object authority)
        {
            IsManagerIssued = ReferenceEquals(authority, TicketAuthority);
        }

        internal bool IsManagerIssued { get; }
    }
}
