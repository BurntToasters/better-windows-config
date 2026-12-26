#if BWC_E2E
namespace Bwc.Scm.Fake;

internal sealed class FakeScmBackend : IScmBackend
{
    private const int ErrorAccessDenied = 5;
    private const int ErrorDependentServicesRunning = 1051;
    private const int ErrorInvalidServiceControl = 1052;
    private const int ErrorServiceAlreadyRunning = 1056;
    private const int ErrorInvalidServiceAccount = 1057;
    private const int ErrorServiceDisabled = 1058;
    private const int ErrorServiceDoesNotExist = 1060;
    private const int ErrorServiceCannotAcceptControl = 1061;
    private const int ErrorServiceNotActive = 1062;
    private const int ErrorServiceDependencyFail = 1068;
    private const int ErrorServiceDependencyDeleted = 1075;
    private const int ErrorRpcServerUnavailable = 1722;

    private readonly object _operationSync = new();
    private readonly FakeScmJournal _journal;
    private readonly IScmClock _clock;
    private readonly Dictionary<string, FakeScmService> _services;
    private readonly FakeScmComputerDefinition? _computer;
    private readonly string? _computerName;

    public FakeScmBackend(FakeScmSeed seed, string? computerName, FakeScmJournal journal, IScmClock clock)
    {
        ArgumentNullException.ThrowIfNull(seed);
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _computerName = computerName;
        _computer = seed.FindComputer(computerName);
        _services = (_computer ?? FakeScmComputerDefinition.Empty).Services.ToDictionary(
            definition => definition.Name,
            definition => new FakeScmService(definition),
            StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<ServiceRecord> EnumerateServices(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ServiceRecord[] services = Execute(
            "EnumerateServices",
            serviceName: null,
            cancellationToken,
            () => SortedRecords(_services.Values));
        // The native call does not react to cancellation while it waits for the computer.
        _clock.Delay(TimeSpan.FromMilliseconds(_computer!.EnumerateMs), CancellationToken.None);
        return services;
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
            var dependents = new Dictionary<string, FakeScmService>(StringComparer.OrdinalIgnoreCase);
            CollectDependents(RequireService(serviceName).Name, dependents);
            _ = dependents.Remove(serviceName);
            foreach (FakeScmService dependent in dependents.Values)
            {
                dependent.BeginOwnChange(_clock);
            }

            return SortedRecords(dependents.Values);
        });
    }

    // Like EnumDependentServices with all states: direct and indirect dependents, each once. The table of
    // services already found stops a diamond from repeating a service and a dependency cycle from looping.
    private void CollectDependents(string name, Dictionary<string, FakeScmService> found)
    {
        foreach (FakeScmService dependent in _services.Values
            .Where(service => service.Dependencies.Contains(name, StringComparer.OrdinalIgnoreCase)))
        {
            if (found.TryAdd(dependent.Name, dependent))
            {
                CollectDependents(dependent.Name, found);
            }
        }
    }

    // The native back end sorts both lists by display name.
    private ServiceRecord[] SortedRecords(IEnumerable<FakeScmService> services) => services
        .Select(service => service.ToRecord(_clock))
        .OrderBy(service => service.DisplayName, StringComparer.OrdinalIgnoreCase)
        .ThenBy(service => service.ServiceName, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public bool CanChangeConfiguration(string serviceName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Execute("QueryServiceAccess", serviceName, cancellationToken, () =>
        {
            FakeScmBehavior behavior = RequireService(serviceName).Behavior;
            return !behavior.Denied && !behavior.ChangeDenied;
        });
    }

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

            StartPrerequisites(service, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { service.Name });
            service.BeginStart(_clock);
            _ = startParameters;
            return 0;
        });
    }

    private void StartPrerequisites(FakeScmService service, HashSet<string> visited)
    {
        foreach (string name in service.Dependencies.Where(name => !name.StartsWith('+')))
        {
            if (!_services.TryGetValue(name, out FakeScmService? prerequisite))
            {
                throw new ScmException("StartService", ErrorServiceDependencyDeleted);
            }

            prerequisite.Refresh(_clock);
            if (prerequisite.State != ServiceState.Stopped || !visited.Add(prerequisite.Name))
            {
                continue;
            }

            if (prerequisite.StartMode == ServiceStartMode.Disabled || prerequisite.EndsWhenStarted)
            {
                throw new ScmException("StartService", ErrorServiceDependencyFail);
            }

            StartPrerequisites(prerequisite, visited);
            prerequisite.BeginStart(_clock);
        }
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
            service.Refresh(_clock);
            DemandControlState(service, control);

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
            DemandChangeAccess(service, "ChangeServiceConfig");
            if (service.Behavior.ConfigurationChangeMs > 0)
            {
                Thread.Sleep(service.Behavior.ConfigurationChangeMs);
            }
            if (change.Account is { } account
                && service.Behavior.UnknownAccounts.Contains(account.AccountName, StringComparer.OrdinalIgnoreCase))
            {
                throw new ScmException("ChangeServiceConfig", ErrorInvalidServiceAccount);
            }

            int partialError = service.Behavior.PartialUpdateError;
            service.ApplyConfigurationChange(change, firstCallOnly: partialError != 0);
            return partialError == 0 ? 0 : throw new ScmException("ChangeConfigurationPartial", partialError);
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
            DemandChangeAccess(service, "ChangeServiceFailureActions");
            int partialError = service.Behavior.PartialUpdateError;
            service.SetRecoveryConfiguration(change, firstCallOnly: partialError != 0);
            return partialError == 0 ? 0 : throw new ScmException("ChangeRecoveryConfigurationPartial", partialError);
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
        Execute("GrantLogonRight", serviceName, cancellationToken, () =>
        {
            _ = accountName;
            return RequireService(serviceName).Behavior.GrantLogonRight
                ? 0
                : throw new ScmException("GrantLogonRight", ErrorAccessDenied);
        });
    }

    /// <summary>True when the seed lets this service's grant succeed. See FakeScmWritePolicy.</summary>
    public bool HasSeededLogonRightGrant(string serviceName) =>
        _services.TryGetValue(serviceName, out FakeScmService? service) && service.Behavior.GrantLogonRight;

    // The table in the documentation of ControlService.
    private static void DemandControlState(FakeScmService service, ServiceControl control)
    {
        if (service.State == ServiceState.Stopped)
        {
            throw new ScmException("ControlService", ErrorServiceNotActive);
        }
        if (service.IsStopping || (service.State == ServiceState.StartPending && control != ServiceControl.Stop))
        {
            throw new ScmException("ControlService", ErrorServiceCannotAcceptControl);
        }

        ServiceAcceptedControls needed = control == ServiceControl.Stop
            ? ServiceAcceptedControls.Stop
            : ServiceAcceptedControls.PauseContinue;
        if ((service.AcceptedControls & needed) == 0)
        {
            throw new ScmException("ControlService", ErrorInvalidServiceControl);
        }
    }

    private void Stop(FakeScmService service)
    {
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
        // Windows sends the control to a service that is already paused, and nothing changes.
        if (service.State is not (ServiceState.Paused or ServiceState.PausePending))
        {
            service.BeginTransition(
                ServiceState.PausePending,
                ServiceState.Paused,
                "Pause",
                TimeSpan.FromMilliseconds(service.Behavior.PauseMs),
                _clock);
        }
    }

    private void Continue(FakeScmService service)
    {
        if (service.State is not (ServiceState.Running or ServiceState.ContinuePending))
        {
            service.BeginTransition(
                ServiceState.ContinuePending,
                ServiceState.Running,
                "Continue",
                TimeSpan.FromMilliseconds(service.Behavior.PauseMs),
                _clock);
        }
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
            if (_computer is null)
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

    private static void DemandChangeAccess(FakeScmService service, string operation)
    {
        DemandServiceAccess(service, operation);
        if (service.Behavior.ChangeDenied)
        {
            throw new ScmException(operation, ErrorAccessDenied);
        }
    }
}

internal sealed class FakeScmService
{
    private const int ErrorServiceSpecificError = 1066;

    private readonly FakeScmBehavior _behavior;
    private readonly ServiceAcceptedControls _acceptedControls;
    private ServiceState _state;
    private int _win32ExitCode;
    private int _serviceSpecificExitCode;
    private bool _hasPendingTransition;
    private ServiceState _pendingState;
    private ServiceState _targetState;
    private ServiceState _stateBefore;
    private string _pendingOperation = string.Empty;
    private TimeSpan _transitionDuration;
    private TimeSpan _reportDelay;
    private long _transitionStarted;
    private long? _ownChangeStarted;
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
        _acceptedControls = definition.AcceptedControls;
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

    public ServiceAcceptedControls AcceptedControls => _state switch
    {
        ServiceState.Running or ServiceState.Paused => _acceptedControls,
        ServiceState.PausePending or ServiceState.ContinuePending => _acceptedControls & ServiceAcceptedControls.Stop,
        _ => ServiceAcceptedControls.None,
    };

    public string BinaryPath { get; }

    public IReadOnlyList<string> Dependencies { get; }

    public IReadOnlyList<ServiceTriggerInformation> Triggers { get; }

    public FakeScmBehavior Behavior => _behavior;

    public ServiceState State => _state;

    public ServiceStartMode StartMode => _startMode;

    /// <summary>True as soon as a stop was sent, also while the service still reports its old state.</summary>
    public bool IsStopping => _state == ServiceState.StopPending
        || (_hasPendingTransition && _pendingState == ServiceState.StopPending);

    public bool EndsWhenStarted => _behavior.StartError != 0 || _behavior.StartExitCode != 0 || _behavior.EndsOnStart;

    public void Refresh(IScmClock clock)
    {
        if (_ownChangeStarted is { } armed
            && clock.GetElapsedTime(armed) >= _behavior.ChangesItself!.After)
        {
            _ownChangeStarted = null;
            Settle(_behavior.ChangesItself.To);
        }

        if (!_hasPendingTransition)
        {
            return;
        }

        TimeSpan reported = clock.GetElapsedTime(_transitionStarted) - _reportDelay;
        if (reported < TimeSpan.Zero)
        {
            return;
        }

        _state = _pendingState;
        if (_behavior.HangOn.Contains(_pendingOperation, StringComparer.Ordinal))
        {
            return;
        }

        if (reported >= _transitionDuration)
        {
            if (_pendingOperation == "Start" && EndsWhenStarted)
            {
                Settle(ServiceState.Stopped);
                // Windows ignores a service-specific code without error 1066.
                _win32ExitCode = _behavior.StartError == 0 && _behavior.StartExitCode != 0
                    ? ErrorServiceSpecificError
                    : _behavior.StartError;
                _serviceSpecificExitCode = _behavior.StartExitCode;
            }
            else
            {
                Settle(_behavior.Refuses.Contains(_pendingOperation, StringComparer.Ordinal) ? _stateBefore : _targetState);
            }
            return;
        }

        long quantumTicks = Math.Max(TimeSpan.FromMilliseconds(Math.Max(50, _behavior.WaitHintMs / 2)).Ticks, 1);
        ulong progress = (ulong)(reported.Ticks / quantumTicks);
        _checkpoint = (uint)Math.Min(uint.MaxValue, progress + 1);
    }

    public void BeginStart(IScmClock clock) => BeginTransition(
        ServiceState.StartPending,
        ServiceState.Running,
        "Start",
        TimeSpan.FromMilliseconds(_behavior.StartMs),
        clock);

    public void BeginTransition(
        ServiceState pendingState,
        ServiceState targetState,
        string operation,
        TimeSpan duration,
        IScmClock clock)
    {
        _stateBefore = _state;
        _pendingState = pendingState;
        _targetState = targetState;
        _pendingOperation = operation;
        _transitionDuration = duration;
        // Windows sets Start Pending itself. Only the other states come from the service.
        _reportDelay = pendingState == ServiceState.StartPending
            ? TimeSpan.Zero
            : TimeSpan.FromMilliseconds(_behavior.ReportDelayMs);
        _transitionStarted = clock.GetTimestamp();
        _checkpoint = 1;
        _hasPendingTransition = true;
        _ownChangeStarted = null;
        _win32ExitCode = 0;
        _serviceSpecificExitCode = 0;
        Refresh(clock);
    }

    /// <summary>Starts the clock of the change that the seed gives this service, once.</summary>
    public void BeginOwnChange(IScmClock clock)
    {
        if (_behavior.ChangesItself is { } change && _state != change.To && !_hasPendingTransition)
        {
            _ownChangeStarted ??= clock.GetTimestamp();
        }
    }

    private void Settle(ServiceState state)
    {
        _state = state;
        _hasPendingTransition = false;
        _checkpoint = 0;
        _win32ExitCode = 0;
        _serviceSpecificExitCode = 0;
    }

    public ServiceStatusRecord GetStatus(IScmClock clock)
    {
        Refresh(clock);
        bool showsProgress = _hasPendingTransition && _state == _pendingState && !_behavior.FixedCheckpoint;
        return new ServiceStatusRecord(
            Name,
            _state,
            AcceptedControls,
            showsProgress ? _checkpoint : 0,
            TimeSpan.FromMilliseconds(_behavior.WaitHintMs),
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

    /// <summary>The start mode and the account go to Windows in one call, the delayed flag in a second one.</summary>
    public void ApplyConfigurationChange(ServiceConfigurationChange change, bool firstCallOnly)
    {
        ServiceStartPlan plan = ServiceStartPlan.For(change, _startMode, _delayedStart);
        _startMode = change.StartMode ?? _startMode;
        if (change.Account is { } account)
        {
            _account = StoredAccountName(account.AccountName);
            _interactWithDesktop = account.InteractWithDesktop ?? _interactWithDesktop;
            // Password memory is intentionally never stored in the seed projection or journal.
        }
        if (!firstCallOnly)
        {
            _delayedStart = plan.DelayedStart;
        }
    }

    /// <summary>The non-crash flag is written in a second call.</summary>
    public void SetRecoveryConfiguration(ServiceRecoveryConfiguration recovery, bool firstCallOnly) =>
        _recovery = CloneRecovery(firstCallOnly
            ? recovery with { RunActionsOnNonCrashFailures = _recovery.RunActionsOnNonCrashFailures }
            : recovery);

    // Windows stores an account of the computer itself with a dot.
    private static string StoredAccountName(string accountName)
    {
        string prefix = Environment.MachineName + "\\";
        return accountName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? ".\\" + accountName[prefix.Length..]
            : accountName;
    }

    private static ServiceRecoveryConfiguration CloneRecovery(ServiceRecoveryConfiguration recovery) => new(
        recovery.Actions.Select(action => new ServiceRecoveryAction(action.Kind, action.Delay)).ToArray(),
        recovery.ResetPeriod,
        recovery.Command,
        recovery.RebootMessage,
        recovery.RunActionsOnNonCrashFailures);
}
#endif
