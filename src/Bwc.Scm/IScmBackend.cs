namespace Bwc.Scm;

/// <summary>
/// The internal read/write boundary shared by the E2E fake and the native SCM backend.
/// A native backend requires the manager-issued ticket on every mutation.
/// </summary>
internal interface IScmBackend
{
    IReadOnlyList<ServiceRecord> EnumerateServices(CancellationToken cancellationToken);

    ServiceStatusRecord GetStatus(string serviceName, CancellationToken cancellationToken);

    ServiceConfigurationRecord GetConfiguration(string serviceName, CancellationToken cancellationToken);

    ServiceRecoveryConfiguration GetRecoveryConfiguration(string serviceName, CancellationToken cancellationToken);

    IReadOnlyList<ServiceRecord> GetDependents(string serviceName, CancellationToken cancellationToken);

    bool CanChangeConfiguration(string serviceName, CancellationToken cancellationToken);

    void Start(
        ServiceManager.WriteTicket ticket,
        string serviceName,
        IReadOnlyList<string>? startParameters,
        CancellationToken cancellationToken);

    void Control(
        ServiceManager.WriteTicket ticket,
        string serviceName,
        ServiceControl control,
        CancellationToken cancellationToken);

    void ChangeConfiguration(
        ServiceManager.WriteTicket ticket,
        string serviceName,
        ServiceConfigurationChange change,
        CancellationToken cancellationToken);

    void ChangeRecoveryConfiguration(
        ServiceManager.WriteTicket ticket,
        string serviceName,
        ServiceRecoveryConfiguration change,
        CancellationToken cancellationToken);

    void GrantLogonRight(
        ServiceManager.WriteTicket ticket,
        string serviceName,
        string accountName,
        CancellationToken cancellationToken);
}
