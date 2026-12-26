using Bwc.Core;
using Bwc.Scm;
using Bwc.Services.Properties;

namespace Bwc.Services;

public sealed partial class ServicesRootView
{
    private async Task OpenServicePropertiesAsync(ServiceRecord service)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (_closed || _busyServices.Contains(service.ServiceName) ||
            !TryGetOwnerHandle(this, out nint owner) || !_modalSlot.TryReserve(() => !_closed))
        {
            return;
        }

        var target = new ServicePropertiesTarget(
            _serviceManager,
            service,
            _targetComputerName,
            IsRemoteReadOnlyTarget);
        string? errorText = null;
        try
        {
            ServicePropertiesData data = await ServicePropertiesData.ReadAsync(target);
            if (_closed || !IsPropertiesTargetCurrent(target))
            {
                return;
            }

            var sheet = new ServicePropertiesSheet(
                target,
                data,
                (action, capturedService, startParameters, sheetOwner) => RunPropertiesActionAsync(
                    target,
                    action,
                    capturedService,
                    startParameters,
                    sheetOwner));
            _ = await sheet.ShowAsync(owner);
        }
        catch (ScmException exception)
        {
            if (IsPropertiesTargetCurrent(target))
            {
                errorText = FormatScmError(exception);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warn($"Services Properties could not be opened ({exception.GetType().Name}).");
            if (IsPropertiesTargetCurrent(target))
            {
                errorText = ServicePropertiesStrings.Get("PropertiesOpenFailed");
            }
        }
        finally
        {
            ReleaseModalSlot();
        }

        if (_closed)
        {
            return;
        }

        if (errorText is not null)
        {
            ShowOperationError(errorText);
            return;
        }

        await RefreshServicesAsync();
    }

    private Task<ServiceStatusRecord?> RunPropertiesActionAsync(
        ServicePropertiesTarget target,
        ServicePropertiesAction action,
        ServiceRecord capturedService,
        IReadOnlyList<string>? startParameters,
        nint sheetOwner)
    {
        if (target.IsRemoteReadOnly
            || !IsPropertiesTargetCurrent(target)
            || !ReferenceEquals(target.Service, capturedService))
        {
            return Task.FromResult<ServiceStatusRecord?>(null);
        }

        ServiceCommand command = action switch
        {
            ServicePropertiesAction.Start => ServiceCommand.Start,
            ServicePropertiesAction.Stop => ServiceCommand.Stop,
            ServicePropertiesAction.Pause => ServiceCommand.Pause,
            ServicePropertiesAction.Resume => ServiceCommand.Resume,
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };
        return RunServiceCommandCoreAsync(
            command,
            capturedService,
            sheetOwner,
            ownsModalReservation: false,
            startParameters);
    }

    private bool IsPropertiesTargetCurrent(ServicePropertiesTarget target) =>
        ReferenceEquals(_serviceManager, target.Manager)
        && string.Equals(_targetComputerName, target.ComputerName, StringComparison.OrdinalIgnoreCase)
        && target.IsRemoteReadOnly == IsRemoteReadOnlyTarget;

    private void OpenSelectedServiceProperties()
    {
        if (SelectedServiceRecord is { } service)
        {
            OpenServicePropertiesAsync(service).Forget("Services Properties");
        }
    }

    private void OnServiceItemActivated(object? sender, Bwc.UI.Console.List.ConsoleListItemEventArgs args)
    {
        if (args.Row.Tag is string serviceName && _states.TryGetValue(serviceName, out ServiceRowState? state))
        {
            OpenServicePropertiesAsync(state.Record).Forget("Services Properties");
        }
    }
}
