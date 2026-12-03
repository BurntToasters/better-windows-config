namespace Bwc.Scm;

public interface IServiceManager
{
    string? ComputerName { get; }

    IReadOnlyList<ServiceRecord> EnumerateServices(CancellationToken cancellationToken = default);

    ServiceStatusRecord GetStatus(string serviceName, CancellationToken cancellationToken = default);

    ServiceConfigurationRecord GetConfiguration(string serviceName, CancellationToken cancellationToken = default);

    ServiceRecoveryConfiguration GetRecoveryConfiguration(string serviceName, CancellationToken cancellationToken = default);

    IReadOnlyList<ServiceRecord> GetDependents(string serviceName, CancellationToken cancellationToken = default);

    void Start(
        string serviceName,
        IReadOnlyList<string>? startParameters = null,
        CancellationToken cancellationToken = default);

    void Control(
        string serviceName,
        ServiceControl control,
        CancellationToken cancellationToken = default);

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
