using System.ComponentModel;
using Bwc.Core;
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
    ScmException? RecoveryError,
    bool CanChange)
{
    internal static Task<ServicePropertiesData> ReadAsync(ServicePropertiesTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        IServiceManager manager = target.Manager;
        ServiceRecord service = target.Service;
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
                configuration = manager.GetConfiguration(service.ServiceName);
            }
            catch (ScmException exception)
            {
                configurationError = exception;
            }

            try
            {
                status = manager.GetStatus(service.ServiceName);
            }
            catch (ScmException exception)
            {
                statusError = exception;
            }

            try
            {
                recoveryConfiguration = manager.GetRecoveryConfiguration(service.ServiceName);
            }
            catch (ScmException exception)
            {
                recoveryError = exception;
            }

            bool canChange = false;
            if (!target.IsRemoteReadOnly)
            {
                try
                {
                    canChange = manager.CanChangeConfiguration(service.ServiceName);
                }
                catch (ScmException exception)
                {
                    // The question itself failed, so nothing is known. Windows then decides about each write.
                    Log.Warn($"The right to change a service could not be read (Win32 error {exception.NativeErrorCode}).");
                    canChange = true;
                }
            }

            return new ServicePropertiesData(
                service,
                configuration,
                status,
                configurationError,
                statusError,
                recoveryConfiguration,
                recoveryError,
                canChange);
        });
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
