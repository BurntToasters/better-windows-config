#if BWC_E2E
namespace Bwc.Scm.Fake;

internal sealed class FakeScmBackend : IScmBackend
{
    private const int ErrorAccessDenied = 5;
    private const int ErrorInvalidServiceControl = 1052;
    private const int ErrorDependentServicesRunning = 1051;
    private const int ErrorServiceAlreadyRunning = 1056;
    private const int ErrorServiceDisabled = 1058;
    private const int ErrorServiceNotActive = 1062;
    private const int ErrorServiceDoesNotExist = 1060;
    private const int ErrorRpcServerUnavailable = 1722;

    private readonly object _operationSync = new();
    private readonly FakeScmJournal _journal;
    private readonly IScmClock _clock;
    private readonly Dictionary<string, FakeScmService> _services;
    private readonly bool _targetAvailable;
    private readonly string? _computerName;

    public FakeScmBackend(FakeScmSeed seed, string? computerName, FakeScmJournal journal, IScmClock clock)
    {
        ArgumentNullException.ThrowIfNull(seed);
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _computerName = computerName;
        _targetAvailable = seed.TryGetServices(computerName, out IReadOnlyList<FakeScmServiceDefinition> definitions);
        _services = definitions.ToDictionary(
            definition => definition.Name,
            definition => new FakeScmService(definition),
            StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<ServiceRecord> EnumerateServices(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Execute("EnumerateServices", serviceName: null, cancellationToken, () => _services.Values
            .Select(service => service.ToRecord(_clock))
            .OrderBy(service => service.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(service => service.ServiceName, StringComparer.OrdinalIgnoreCase)
            .ToArray());
    }

    public ServiceStatusRecord GetStatus(string serviceName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Execute("QueryServiceStatus", serviceName, cancellationToken, () =>
        {
            FakeScmService service = RequireService(serviceName);
            int statusError = service.Behavior.QueryStatusError;
            if (statusError > 0)
            {
                throw new ScmException("QueryServiceStatus", statusError);
            }

            return service.GetStatus(_clock);
        });
    }

    public ServiceConfigurationRecord GetConfiguration(string serviceName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Execute("QueryServiceConfig", serviceName, cancellationToken, () =>
        {
            FakeScmService service = RequireService(serviceName);
            int configError = service.Behavior.QueryConfigError;
            if (configError > 0)
            {
                throw new ScmException("QueryServiceConfig", configError);
            }

            return service.GetConfiguration();
        });
    }

    public ServiceRecoveryConfiguration GetRecoveryConfiguration(string serviceName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Execute("QueryServiceFailureActions", serviceName, cancellationToken, () => RequireService(serviceName).GetRecoveryConfiguration());
    }

    public IReadOnlyList<ServiceRecord> GetDependents(string serviceName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Execute("EnumDependentServices", serviceName, cancellationToken, () =>
        {
            FakeScmService root = RequireService(serviceName);
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root.Name };
            var ordered = new List<FakeScmService>();
            AppendDependentsFirst(root.Name, visited, ordered);
            return ordered.Select(service => service.ToRecord(_clock)).ToArray();
        });
    }

    // Like EnumDependentServices with all states: direct and indirect dependents, each once. A service
    // is appended after its own dependents, so a dependent precedes the services it depends on. The
    // visited set stops a diamond from repeating a service and a dependency cycle from looping.
    private void AppendDependentsFirst(string name, HashSet<string> visited, List<FakeScmService> ordered)
    {
        foreach (FakeScmService dependent in DirectDependents(name))
        {
            if (visited.Add(dependent.Name))
            {
                AppendDependentsFirst(dependent.Name, visited, ordered);
                ordered.Add(dependent);
            }
        }
    }

    private IEnumerable<FakeScmService> DirectDependents(string name) => _services.Values
        .Where(service => service.Dependencies.Contains(name, StringComparer.OrdinalIgnoreCase))
        .OrderBy(service => service.DisplayName, StringComparer.OrdinalIgnoreCase)
        .ThenBy(service => service.Name, StringComparer.OrdinalIgnoreCase);

    public void Start(
        ServiceManager.WriteTicket ticket,
        string serviceName,
        IReadOnlyList<string>? startParameters,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        cancellationToken.ThrowIfCancellationRequested();
        Execute("StartService", serviceName, cancellationToken, () =>
        {
            FakeScmService service = RequireService(serviceName);
            service.Refresh(_clock);
            DemandServiceAccess(service, "StartService");
            if (service.StartMode == ServiceStartMode.Disabled)
            {
                throw new ScmException("StartService", ErrorServiceDisabled);
            }
            if (service.State != ServiceState.Stopped)
            {
                throw new ScmException("StartService", ErrorServiceAlreadyRunning);
            }

            service.BeginTransition(
                ServiceState.StartPending,
                ServiceState.Running,
                "Start",
                TimeSpan.FromMilliseconds(service.Behavior.StartMs),
                _clock);
            _ = startParameters;
            return 0;
        });
    }

    public void Control(
        ServiceManager.WriteTicket ticket,
        string serviceName,
        ServiceControl control,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        cancellationToken.ThrowIfCancellationRequested();
        Execute("ControlService", serviceName, cancellationToken, () =>
        {
            FakeScmService service = RequireService(serviceName);
            DemandServiceAccess(service, "ControlService");

            switch (control)
            {
                case ServiceControl.Stop:
                    Stop(service);
                    break;
                case ServiceControl.Pause:
                    Pause(service);
                    break;
                case ServiceControl.Continue:
                    Continue(service);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(control));
            }
            return 0;
        });
    }

    public void ChangeConfiguration(
        ServiceManager.WriteTicket ticket,
        string serviceName,
        ServiceConfigurationChange change,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        cancellationToken.ThrowIfCancellationRequested();
        Execute("ChangeServiceConfig", serviceName, cancellationToken, () =>
        {
            FakeScmService service = RequireService(serviceName);
            DemandServiceAccess(service, "ChangeServiceConfig");
            if (service.Behavior.ConfigurationChangeMs > 0)
            {
                Thread.Sleep(service.Behavior.ConfigurationChangeMs);
            }
            service.ApplyConfigurationChange(change);
            return 0;
        });
    }

    public void ChangeRecoveryConfiguration(
        ServiceManager.WriteTicket ticket,
        string serviceName,
        ServiceRecoveryConfiguration change,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        cancellationToken.ThrowIfCancellationRequested();
        Execute("ChangeServiceFailureActions", serviceName, cancellationToken, () =>
        {
            FakeScmService service = RequireService(serviceName);
            DemandServiceAccess(service, "ChangeServiceFailureActions");
            service.SetRecoveryConfiguration(change);
            return 0;
        }, new
        {
            actions = change.Actions.Select(action => new
            {
                kind = action.Kind.ToString(),
                delayMilliseconds = action.Delay.Ticks / TimeSpan.TicksPerMillisecond,
            }).ToArray(),
            resetPeriodMilliseconds = change.ResetPeriod.Ticks / TimeSpan.TicksPerMillisecond,
            runActionsOnNonCrashFailures = change.RunActionsOnNonCrashFailures,
        });
    }

    public void GrantLogonRight(
        ServiceManager.WriteTicket ticket,
        string serviceName,
        string accountName,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        cancellationToken.ThrowIfCancellationRequested();
        _ = Execute<int>("GrantLogonRight", serviceName, cancellationToken, () =>
        {
            _ = RequireService(serviceName);
            _ = accountName;
            throw new ScmException("GrantLogonRight", ErrorAccessDenied);
        });
    }

    private void Stop(FakeScmService service)
    {
        service.Refresh(_clock);
        if (service.State == ServiceState.Stopped)
        {
            throw new ScmException("ControlService", ErrorServiceNotActive);
        }
        if ((service.AcceptedControls & ServiceAcceptedControls.Stop) == 0)
        {
            throw new ScmException("ControlService", ErrorInvalidServiceControl);
        }

        bool hasActiveDependents = _services.Values.Any(candidate =>
            candidate.Dependencies.Contains(service.Name, StringComparer.OrdinalIgnoreCase)
            && candidate.GetStatus(_clock).State != ServiceState.Stopped);
        if (hasActiveDependents)
        {
            throw new ScmException("ControlService", ErrorDependentServicesRunning);
        }

        service.BeginTransition(
            ServiceState.StopPending,
            ServiceState.Stopped,
            "Stop",
            TimeSpan.FromMilliseconds(service.Behavior.StopMs),
            _clock);
    }

    private void Pause(FakeScmService service)
    {
        service.Refresh(_clock);
        if ((service.AcceptedControls & ServiceAcceptedControls.PauseContinue) == 0)
        {
            throw new ScmException("ControlService", ErrorInvalidServiceControl);
        }
        if (service.State != ServiceState.Running)
        {
            throw new ScmException("ControlService", ErrorServiceNotActive);
        }

        service.BeginTransition(
            ServiceState.PausePending,
            ServiceState.Paused,
            "Pause",
            TimeSpan.FromMilliseconds(service.Behavior.PauseMs),
            _clock);
    }

    private void Continue(FakeScmService service)
    {
        service.Refresh(_clock);
        if ((service.AcceptedControls & ServiceAcceptedControls.PauseContinue) == 0)
        {
            throw new ScmException("ControlService", ErrorInvalidServiceControl);
        }
        if (service.State != ServiceState.Paused)
        {
            throw new ScmException("ControlService", ErrorServiceNotActive);
        }

        service.BeginTransition(
            ServiceState.ContinuePending,
            ServiceState.Running,
            "Continue",
            TimeSpan.FromMilliseconds(service.Behavior.PauseMs),
            _clock);
    }

    private T Execute<T>(
        string operation,
        string? serviceName,
        CancellationToken cancellationToken,
        Func<T> action,
        object? recoveryProjection = null)
    {
        lock (_operationSync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _journal.Append(operation, _computerName, serviceName, recoveryProjection);
            cancellationToken.ThrowIfCancellationRequested();
            if (!_targetAvailable)
            {
                throw new ScmException("OpenSCManager", ErrorRpcServerUnavailable);
            }
            return action();
        }
    }

    private FakeScmService RequireService(string serviceName) =>
        _services.TryGetValue(serviceName, out FakeScmService? service)
            ? service
            : throw new ScmException("OpenService", ErrorServiceDoesNotExist);

    private static void DemandServiceAccess(FakeScmService service, string operation)
    {
        if (service.Behavior.Denied)
        {
            throw new ScmException(operation, ErrorAccessDenied);
        }
    }
}

internal sealed class FakeScmService
{
    private readonly FakeScmBehavior _behavior;
    private ServiceState _state;
    private int _win32ExitCode;
    private int _serviceSpecificExitCode;
    private bool _hasPendingTransition;
    private ServiceState _targetState;
    private string _pendingOperation = string.Empty;
    private TimeSpan _transitionDuration;
    private long _transitionStarted;
    private uint _checkpoint;
    private string _account;
    private bool _interactWithDesktop;
    private ServiceStartMode _startMode;
    private bool _delayedStart;
    private ServiceRecoveryConfiguration _recovery;

    public FakeScmService(FakeScmServiceDefinition definition)
    {
        Name = definition.Name;
        DisplayName = definition.DisplayName;
        Description = definition.Description;
        _state = definition.State;
        AcceptedControls = definition.AcceptedControls;
        _startMode = definition.StartMode;
        _delayedStart = definition.DelayedStart;
        _account = definition.Account;
        BinaryPath = definition.BinaryPath;
        Dependencies = definition.Dependencies.ToArray();
        Triggers = definition.Triggers.ToArray();
        _interactWithDesktop = definition.InteractWithDesktop;
        _recovery = CloneRecovery(definition.Recovery);
        _behavior = definition.Behavior;
    }

    public string Name { get; }

    public string DisplayName { get; }

    public string Description { get; }

    public ServiceAcceptedControls AcceptedControls { get; }

    public string BinaryPath { get; }

    public IReadOnlyList<string> Dependencies { get; }

    public IReadOnlyList<ServiceTriggerInformation> Triggers { get; }

    public FakeScmBehavior Behavior => _behavior;

    public ServiceState State => _state;

    public ServiceStartMode StartMode => _startMode;

    public void Refresh(IScmClock? clock)
    {
        if (!_hasPendingTransition || clock is null || _behavior.HangOn.Contains(_pendingOperation, StringComparer.Ordinal))
        {
            return;
        }

        TimeSpan elapsed = clock.GetElapsedTime(_transitionStarted);
        if (elapsed >= _transitionDuration)
        {
            _hasPendingTransition = false;
            _state = _targetState;
            if (_pendingOperation == "Start" && (_behavior.StartError != 0 || _behavior.StartExitCode != 0))
            {
                _state = ServiceState.Stopped;
                _win32ExitCode = _behavior.StartError;
                _serviceSpecificExitCode = _behavior.StartExitCode;
            }
            else
            {
                _win32ExitCode = 0;
                _serviceSpecificExitCode = 0;
            }
            _checkpoint = 0;
            return;
        }

        long quantumTicks = Math.Max(TimeSpan.FromMilliseconds(Math.Max(50, _behavior.WaitHintMs / 2)).Ticks, 1);
        ulong progress = (ulong)(elapsed.Ticks / quantumTicks);
        _checkpoint = (uint)Math.Min(uint.MaxValue, progress + 1);
    }

    public void BeginTransition(
        ServiceState pendingState,
        ServiceState targetState,
        string operation,
        TimeSpan duration,
        IScmClock clock)
    {
        _state = pendingState;
        _targetState = targetState;
        _pendingOperation = operation;
        _transitionDuration = duration;
        _transitionStarted = clock.GetTimestamp();
        _checkpoint = 1;
        _hasPendingTransition = true;
        _win32ExitCode = 0;
        _serviceSpecificExitCode = 0;
        Refresh(clock);
    }

    public ServiceStatusRecord GetStatus(IScmClock clock)
    {
        Refresh(clock);
        TimeSpan waitHint = _behavior.WaitHintMs > 0
            ? TimeSpan.FromMilliseconds(_behavior.WaitHintMs)
            : TimeSpan.FromSeconds(1);
        return new ServiceStatusRecord(
            Name,
            _state,
            AcceptedControls,
            _hasPendingTransition ? Math.Max(_checkpoint, 1) : 0,
            waitHint,
            _win32ExitCode,
            _serviceSpecificExitCode);
    }

    public ServiceRecord ToRecord(IScmClock clock)
    {
        Refresh(clock);
        return new ServiceRecord(Name, DisplayName, _state);
    }

    public ServiceConfigurationRecord GetConfiguration() => new(
        Name,
        DisplayName,
        BinaryPath,
        _account,
        Dependencies.ToArray(),
        Description,
        _startMode,
        _delayedStart,
        Triggers.ToArray(),
        _interactWithDesktop);

    public ServiceRecoveryConfiguration GetRecoveryConfiguration() => CloneRecovery(_recovery);

    public void ApplyConfigurationChange(ServiceConfigurationChange change)
    {
        if (change.StartMode is { } startMode)
        {
            _startMode = startMode;
        }
        if (change.DelayedStart is { } delayedStart)
        {
            _delayedStart = delayedStart;
        }
        if (change.Account is { } account)
        {
            _account = account.AccountName;
            _interactWithDesktop = account.InteractWithDesktop ?? _interactWithDesktop;
            // Password memory is intentionally never stored in the seed projection or journal.
        }
    }

    public void SetRecoveryConfiguration(ServiceRecoveryConfiguration recovery) => _recovery = CloneRecovery(recovery);

    private static ServiceRecoveryConfiguration CloneRecovery(ServiceRecoveryConfiguration recovery) => new(
        recovery.Actions.Select(action => new ServiceRecoveryAction(action.Kind, action.Delay)).ToArray(),
        recovery.ResetPeriod,
        recovery.Command,
        recovery.RebootMessage,
        recovery.RunActionsOnNonCrashFailures);
}
#endif
