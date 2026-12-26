namespace Bwc.Scm.Operations;

/// <summary>Sends a control or a start and waits until the service has reached the state it was asked for.</summary>
internal sealed class ServiceOperationRunner
{
    private const int ErrorServiceRequestTimeout = 1053;
    private const int ErrorServiceDoesNotExist = 1060;
    private const int ErrorServiceCannotAcceptControl = 1061;
    private const int ErrorServiceNotActive = 1062;

    private readonly IScmClock _clock;

    internal ServiceOperationRunner(IScmClock clock)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    internal void Start(
        IScmBackend backend,
        ServiceManager.WriteTicket ticket,
        string serviceName,
        IReadOnlyList<string>? startParameters,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        backend.Start(ticket, serviceName, startParameters, cancellationToken);
        WaitForState(backend, serviceName, ServiceState.Running, ServiceState.StartPending, "StartService", cancellationToken);
    }

    internal void Control(
        IScmBackend backend,
        ServiceManager.WriteTicket ticket,
        string serviceName,
        ServiceControl control,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        backend.Control(ticket, serviceName, control, cancellationToken);
        (ServiceState target, ServiceState pending) = control switch
        {
            ServiceControl.Stop => (ServiceState.Stopped, ServiceState.StopPending),
            ServiceControl.Pause => (ServiceState.Paused, ServiceState.PausePending),
            ServiceControl.Continue => (ServiceState.Running, ServiceState.ContinuePending),
            _ => throw new ArgumentOutOfRangeException(nameof(control)),
        };
        WaitForState(backend, serviceName, target, pending, "ControlService", cancellationToken);
    }

    internal ServiceStatusRecord WaitForStableStatus(
        IScmBackend backend,
        string serviceName,
        CancellationToken cancellationToken) =>
        WaitForStableStatus(backend, serviceName, _clock.GetTimestamp(), "QueryServiceStatus", cancellationToken);

    internal void EnsureStopped(
        IScmBackend backend,
        ServiceManager.WriteTicket ticket,
        string serviceName,
        CancellationToken cancellationToken)
    {
        long started = _clock.GetTimestamp();
        while (true)
        {
            ServiceStatusRecord status = WaitForStableStatus(backend, serviceName, started, "ControlService", cancellationToken);
            if (status.State == ServiceState.Stopped)
            {
                return;
            }

            try
            {
                backend.Control(ticket, serviceName, ServiceControl.Stop, cancellationToken);
            }
            catch (ScmException error) when (error.NativeErrorCode is ErrorServiceCannotAcceptControl or ErrorServiceNotActive)
            {
                // The service began to stop, or stopped, without this control. Its state follows.
                WaitForNextPoll(status, started, "ControlService", cancellationToken);
                continue;
            }

            WaitForState(
                backend,
                serviceName,
                ServiceState.Stopped,
                ServiceState.StopPending,
                "ControlService",
                cancellationToken);
            return;
        }
    }

    private ServiceStatusRecord WaitForStableStatus(
        IScmBackend backend,
        string serviceName,
        long started,
        string operation,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            ServiceStatusRecord status = ReadStatus(backend, serviceName, operation, cancellationToken);
            if (status.State is not (ServiceState.StartPending or ServiceState.StopPending
                or ServiceState.PausePending or ServiceState.ContinuePending))
            {
                return status;
            }

            WaitForNextPoll(status, started, operation, cancellationToken);
        }
    }

    private void WaitForState(
        IScmBackend backend,
        string serviceName,
        ServiceState targetState,
        ServiceState expectedPendingState,
        string operation,
        CancellationToken cancellationToken)
    {
        long started = _clock.GetTimestamp();
        // Windows itself sets Start Pending. A control is only visible when the service reports it.
        bool transitionSeen = expectedPendingState == ServiceState.StartPending;

        while (true)
        {
            ServiceStatusRecord status = ReadStatus(backend, serviceName, operation, cancellationToken);
            if (status.State == targetState)
            {
                return;
            }

            if (status.State == ServiceState.Stopped)
            {
                throw new ScmException(operation, status.Win32ExitCode == 0 ? ErrorServiceNotActive : status.Win32ExitCode)
                {
                    Exit = new ServiceExit(status.Win32ExitCode, status.ServiceSpecificExitCode),
                };
            }

            if (transitionSeen && status.State is (ServiceState.Running or ServiceState.Paused))
            {
                throw new ScmException(operation, ErrorServiceCannotAcceptControl);
            }

            transitionSeen |= status.State == expectedPendingState;
            WaitForNextPoll(status, started, operation, cancellationToken);
        }
    }

    private static ServiceStatusRecord ReadStatus(
        IScmBackend backend,
        string serviceName,
        string operation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ServiceStatusRecord status = backend.GetStatus(serviceName, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return status.ServiceName.Equals(serviceName, StringComparison.OrdinalIgnoreCase)
            ? status
            : throw new ScmException(operation, ErrorServiceDoesNotExist);
    }

    private void WaitForNextPoll(
        ServiceStatusRecord status,
        long started,
        string operation,
        CancellationToken cancellationToken)
    {
        TimeSpan remaining = ServiceWaitPolicy.OperationLimit - _clock.GetElapsedTime(started);
        if (remaining <= TimeSpan.Zero)
        {
            throw new ScmException(operation, ErrorServiceRequestTimeout);
        }

        TimeSpan interval = ServiceWaitPolicy.PollInterval(status.WaitHint);
        _clock.Delay(interval < remaining ? interval : remaining, cancellationToken);
    }
}

/// <summary>
/// The wait hint of a service sets only how often its state is read. Many services give no hint and never
/// move their checkpoint, so neither says that a service hangs. Only the operation limit ends the wait.
/// </summary>
internal static class ServiceWaitPolicy
{
    private static readonly TimeSpan DefaultWaitHint = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MinimumPollInterval = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan MaximumPollInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The time the Services console of Windows gives a service to stop ("Service Control Handler Function").
    /// Its limit for a start, a pause or a resume is not documented and not measured, so they use the same one.
    /// </summary>
    public static TimeSpan OperationLimit { get; } = TimeSpan.FromSeconds(125);

    public static TimeSpan PollInterval(TimeSpan waitHint)
    {
        TimeSpan interval = (waitHint > TimeSpan.Zero ? waitHint : DefaultWaitHint) / 10;
        if (interval < MinimumPollInterval)
        {
            return MinimumPollInterval;
        }

        return interval > MaximumPollInterval ? MaximumPollInterval : interval;
    }
}
