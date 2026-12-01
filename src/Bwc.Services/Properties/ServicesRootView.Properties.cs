using Bwc.Core;
using Bwc.Scm;
using Bwc.UI.Dialogs;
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
                (action, capturedService, startParameters, sheetOwner, cancellationToken) => RunPropertiesActionAsync(
                    target,
                    action,
                    capturedService,
                    startParameters,
                    sheetOwner,
                    cancellationToken));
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
            _ = _modalSlot.Release();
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
        nint sheetOwner,
        CancellationToken cancellationToken)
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
            startParameters,
            cancellationToken);
    }

    private bool IsPropertiesTargetCurrent(ServicePropertiesTarget target) =>
        ReferenceEquals(_serviceManager, target.Manager)
        && string.Equals(_targetComputerName, target.ComputerName, StringComparison.OrdinalIgnoreCase)
        && target.IsRemoteReadOnly == IsRemoteReadOnlyTarget;

    private void OpenSelectedServiceProperties()
    {
        if (SelectedServiceRecord is { } service)
        {
            _ = OpenServicePropertiesAsync(service);
        }
    }

    private void OnServiceItemActivated(object? sender, Bwc.UI.Console.List.ConsoleListItemEventArgs args)
    {
        if (args.Row.Tag is string serviceName && _states.TryGetValue(serviceName, out ServiceRowState? state))
        {
            _ = OpenServicePropertiesAsync(state.Record);
        }
    }
}
