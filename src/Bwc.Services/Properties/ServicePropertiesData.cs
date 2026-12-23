using System.ComponentModel;
using Bwc.Scm;

namespace Bwc.Services.Properties;

/// <summary>The immutable service identity and SCM target captured when Properties opens.</summary>
internal sealed record ServicePropertiesTarget(
    IServiceManager Manager,
    ServiceRecord Service,
    string? ComputerName,
    bool IsRemoteReadOnly);

/// <summary>Read results for the selected service. Read errors are kept so a page can show them without writing.</summary>
internal sealed record ServicePropertiesData(
    ServiceRecord Service,
    ServiceConfigurationRecord? Configuration,
    ServiceStatusRecord? Status,
    ScmException? ConfigurationError,
    ScmException? StatusError,
    ServiceRecoveryConfiguration? RecoveryConfiguration,
    ScmException? RecoveryError)
{
    internal static Task<ServicePropertiesData> ReadAsync(
        ServicePropertiesTarget target,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return ReadAsync(target.Manager, target.Service, cancellationToken);
    }

    internal static Task<ServicePropertiesData> ReadAsync(
        IServiceManager manager,
        ServiceRecord service,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(service);

        return Task.Run(() =>
        {
            ServiceConfigurationRecord? configuration = null;
            ServiceStatusRecord? status = null;
            ScmException? configurationError = null;
            ScmException? statusError = null;
            ServiceRecoveryConfiguration? recoveryConfiguration = null;
            ScmException? recoveryError = null;
            try
            {
                configuration = manager.GetConfiguration(service.ServiceName, cancellationToken);
            }
            catch (ScmException exception)
            {
                configurationError = exception;
            }

            try
            {
                status = manager.GetStatus(service.ServiceName, cancellationToken);
            }
            catch (ScmException exception)
            {
                statusError = exception;
            }

            try
            {
                recoveryConfiguration = manager.GetRecoveryConfiguration(service.ServiceName, cancellationToken);
            }
            catch (ScmException exception)
            {
                recoveryError = exception;
            }

            return new ServicePropertiesData(
                service,
                configuration,
                status,
                configurationError,
                statusError,
                recoveryConfiguration,
                recoveryError);
        }, cancellationToken);
    }

    internal static string ErrorText(ScmException exception) =>
        ServicePropertiesStrings.Format(
            "ScmErrorFormat",
            exception.NativeErrorCode,
            new Win32Exception(exception.NativeErrorCode).Message);

    /// <summary>
    /// True when the SCM stopped a write after some of its native calls had already applied. The SCM
    /// layer names these operations with a "Partial" suffix; the applied list itself is not public.
    /// </summary>
    internal static bool IsPartialUpdate(ScmException exception) =>
        exception.Operation.EndsWith("Partial", StringComparison.Ordinal);
}
