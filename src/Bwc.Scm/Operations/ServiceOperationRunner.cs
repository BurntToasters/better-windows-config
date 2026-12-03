namespace Bwc.Scm.Operations;

/// <summary>Runs the SCM's asynchronous control transitions using status checkpoints and wait hints.</summary>
public sealed class ServiceOperationRunner
{
    internal const int ErrorServiceRequestTimeout = 1053;
    private const int ErrorServiceNotActive = 1062;
    private const int ErrorServiceCannotAcceptControl = 1061;

    private readonly IScmClock _clock;
    private readonly ServiceWaitPolicy _waitPolicy;

    internal ServiceOperationRunner(IScmClock clock, ServiceWaitPolicy? waitPolicy = null)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _waitPolicy = waitPolicy ?? ServiceWaitPolicy.ProvisionalClassic;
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

    /// <summary>Restarts a service as separate Stop and Start operations, preserving phase failures.</summary>
    public static void Restart(
        IServiceManager manager,
        string serviceName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manager);
        cancellationToken.ThrowIfCancellationRequested();
        manager.Control(serviceName, ServiceControl.Stop, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        manager.Start(serviceName, cancellationToken: cancellationToken);
    }

    private void WaitForState(
        IScmBackend backend,
        string serviceName,
        ServiceState targetState,
        ServiceState expectedPendingState,
        string operation,
        CancellationToken cancellationToken)
    {
        long operationStarted = _clock.GetTimestamp();
        long lastProgress = operationStarted;
        uint lastCheckpoint = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ServiceStatusRecord status = backend.GetStatus(serviceName, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!status.ServiceName.Equals(serviceName, StringComparison.OrdinalIgnoreCase))
            {
                throw new ScmException(operation, 1060);
            }

            if (status.State == targetState)
            {
                return;
            }

            if (status.State != expectedPendingState)
            {
                if (targetState == ServiceState.Running
                    && status.State == ServiceState.Stopped
                    && (status.Win32ExitCode != 0 || status.ServiceSpecificExitCode != 0))
                {
                    int error = status.Win32ExitCode == 0 ? 1066 : status.Win32ExitCode;
                    throw new ScmException(
                        operation,
                        error,
                        new ServiceExitCodeDetails(status.Win32ExitCode, status.ServiceSpecificExitCode));
                }

                int stateError = status.State == ServiceState.Stopped ? ErrorServiceNotActive : ErrorServiceCannotAcceptControl;
                throw new ScmException(operation, stateError);
            }

            long now = _clock.GetTimestamp();
            if (status.CheckPoint > lastCheckpoint)
            {
                lastCheckpoint = status.CheckPoint;
                lastProgress = now;
            }

            TimeSpan elapsed = _clock.GetElapsedTime(operationStarted);
            TimeSpan withoutProgress = _clock.GetElapsedTime(lastProgress);
            TimeSpan waitHint = status.WaitHint > TimeSpan.Zero ? status.WaitHint : _waitPolicy.DefaultWaitHint;
            if (elapsed >= _waitPolicy.OperationBudget || withoutProgress >= waitHint)
            {
                throw new ScmException(operation, ErrorServiceRequestTimeout);
            }

            TimeSpan nextDelay = _waitPolicy.PollInterval(waitHint);
            TimeSpan progressRemaining = waitHint - withoutProgress;
            TimeSpan budgetRemaining = _waitPolicy.OperationBudget - elapsed;
            if (nextDelay > progressRemaining)
            {
                nextDelay = progressRemaining;
            }
            if (nextDelay > budgetRemaining)
            {
                nextDelay = budgetRemaining;
            }
            if (nextDelay <= TimeSpan.Zero)
            {
                throw new ScmException(operation, ErrorServiceRequestTimeout);
            }

            _clock.Delay(nextDelay, cancellationToken);
        }
    }

    private sealed class ServiceExitCodeDetails(int win32ExitCode, int serviceSpecificExitCode)
        : Exception("The service reported a nonzero exit code.")
    {
        public int Win32ExitCode { get; } = win32ExitCode;

        public int ServiceSpecificExitCode { get; } = serviceSpecificExitCode;
    }
}

/// <summary>
/// Provisional wait values pending live BEH-001 captures. Classic's wait-hint rule selects a
/// bounded poll interval; the overall operation cap prevents a service from polling forever.
/// </summary>
internal sealed class ServiceWaitPolicy
{
    public static ServiceWaitPolicy ProvisionalClassic { get; } = new(
        operationBudget: TimeSpan.FromMinutes(2),
        defaultWaitHint: TimeSpan.FromSeconds(1),
        minimumPollInterval: TimeSpan.FromMilliseconds(50),
        maximumPollInterval: TimeSpan.FromSeconds(1));

    public ServiceWaitPolicy(
        TimeSpan operationBudget,
        TimeSpan defaultWaitHint,
        TimeSpan minimumPollInterval,
        TimeSpan maximumPollInterval)
    {
        if (operationBudget <= TimeSpan.Zero
            || defaultWaitHint <= TimeSpan.Zero
            || minimumPollInterval <= TimeSpan.Zero
            || maximumPollInterval < minimumPollInterval)
        {
            throw new ArgumentOutOfRangeException(nameof(operationBudget));
        }

        OperationBudget = operationBudget;
        DefaultWaitHint = defaultWaitHint;
        MinimumPollInterval = minimumPollInterval;
        MaximumPollInterval = maximumPollInterval;
    }

    public TimeSpan OperationBudget { get; }

    public TimeSpan DefaultWaitHint { get; }

    public TimeSpan MinimumPollInterval { get; }

    public TimeSpan MaximumPollInterval { get; }

    public TimeSpan PollInterval(TimeSpan waitHint)
    {
        TimeSpan interval = TimeSpan.FromTicks(Math.Max(1, waitHint.Ticks / 10));
        if (interval < MinimumPollInterval)
        {
            return MinimumPollInterval;
        }

        return interval > MaximumPollInterval ? MaximumPollInterval : interval;
    }
}
