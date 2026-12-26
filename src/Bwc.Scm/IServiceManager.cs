namespace Bwc.Scm;

public interface IServiceManager
{
    string? ComputerName { get; }

    IReadOnlyList<ServiceRecord> EnumerateServices(CancellationToken cancellationToken = default);

    ServiceStatusRecord GetStatus(string serviceName, CancellationToken cancellationToken = default);

    ServiceConfigurationRecord GetConfiguration(string serviceName, CancellationToken cancellationToken = default);

    ServiceRecoveryConfiguration GetRecoveryConfiguration(string serviceName, CancellationToken cancellationToken = default);

    IReadOnlyList<ServiceRecord> GetDependents(string serviceName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Asks Windows whether the user may change this service. Nothing is written. False only when Windows
    /// refuses the access to the service itself; any other failure is thrown.
    /// </summary>
    bool CanChangeConfiguration(string serviceName, CancellationToken cancellationToken = default);

    void Start(
        string serviceName,
        IReadOnlyList<string>? startParameters = null,
        CancellationToken cancellationToken = default);

    void Control(
        string serviceName,
        ServiceControl control,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Waits until the service is in no pending state and returns that status. Sends no control. Fails with
    /// error 1053 at the same limit as every other operation.
    /// </summary>
    ServiceStatusRecord WaitForStableStatus(string serviceName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops the service, or waits for it when it is already stopping. A service that is stopped is no error.
    /// </summary>
    void EnsureStopped(string serviceName, CancellationToken cancellationToken = default);

    void ChangeConfiguration(
        string serviceName,
        ServiceConfigurationChange change,
        CancellationToken cancellationToken = default);

    void ChangeRecoveryConfiguration(
        string serviceName,
        ServiceRecoveryConfiguration change,
        CancellationToken cancellationToken = default);

    void GrantLogonRight(
        string serviceName,
        string accountName,
        CancellationToken cancellationToken = default);
}
