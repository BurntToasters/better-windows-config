using System.ComponentModel;
using System.Globalization;
using Bwc.Core;
using Bwc.Scm;
using Bwc.UI.Console.Extended;
using Bwc.UI.Console.List;
using Bwc.UI.Menu;

namespace Bwc.Services;

public sealed partial class ServicesRootView
{
    /// <summary>SERVICE_TRIGGER_ACTION_SERVICE_START of the Windows headers.</summary>
    private const int TriggerActionStart = 1;

    private async Task RefreshServicesAsync()
    {
        CancellationTokenSource? previous = _enumerationCancellation;
        _enumerationCancellation = null;
        previous?.Cancel();

        var cancellation = new CancellationTokenSource();
        _enumerationCancellation = cancellation;
        CancellationToken token = cancellation.Token;
        IServiceManager manager = _serviceManager;
        int generation = Interlocked.Increment(ref _refreshGeneration);
        HideLoadError();
        Shell.StatusText = ServicesStrings.List("ServicesLoading");

        try
        {
            IReadOnlyList<ServiceRowState> snapshot = await Task.Run(() => ReadServiceRows(manager, token), token);
            if (!IsCurrentEnumeration(cancellation, generation, manager))
            {
                return;
            }

            _states.Clear();
            foreach (ServiceRowState state in snapshot)
            {
                _states[state.Record.ServiceName] = state;
            }

            _list.SetRows(snapshot.Select(CreateRow), keepSelectionByTag: true);
            _sortStacks.ApplyTo(_list, _servicesNodeKey);
            Shell.StatusText = string.Format(CultureInfo.CurrentCulture, ServicesStrings.List("ServicesCount"), snapshot.Count);
            UpdateDescription();
            UpdateCommandStates();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (ScmException exception)
        {
            if (IsCurrentEnumeration(cancellation, generation, manager))
            {
                ShowEnumerationError(exception.NativeErrorCode);
                Shell.StatusText = ServicesStrings.List("ServicesEnumerationFailedStatus");
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (IsCurrentEnumeration(cancellation, generation, manager))
            {
                Log.Warn($"Services refresh failed ({exception.GetType().Name}).");
                ShowLoadError(ServicesStrings.Get("ServicesEnumerationFailed"));
                Shell.StatusText = ServicesStrings.List("ServicesEnumerationFailedStatus");
            }
        }
        finally
        {
            if (ReferenceEquals(_enumerationCancellation, cancellation))
            {
                _enumerationCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    private static IReadOnlyList<ServiceRowState> ReadServiceRows(IServiceManager manager, CancellationToken cancellationToken)
    {
        IReadOnlyList<ServiceRecord> services = manager.EnumerateServices(cancellationToken);
        var result = new List<ServiceRowState>(services.Count);
        foreach (ServiceRecord service in services)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ServiceStatusRecord? status = null;
            ServiceConfigurationRecord? configuration = null;
            int? readErrorCode = null;
            string? readErrorText = null;

            try
            {
                status = manager.GetStatus(service.ServiceName, cancellationToken);
            }
            catch (ScmException exception)
            {
                readErrorCode ??= exception.NativeErrorCode;
                readErrorText ??= exception.Message;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                readErrorText ??= exception.Message;
                Log.Warn($"Status for service '{service.ServiceName}' could not be read ({exception.GetType().Name}).");
            }

            try
            {
                configuration = manager.GetConfiguration(service.ServiceName, cancellationToken);
            }
            catch (ScmException exception)
            {
                readErrorCode ??= exception.NativeErrorCode;
                readErrorText ??= exception.Message;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                readErrorText ??= exception.Message;
                Log.Warn($"Configuration for service '{service.ServiceName}' could not be read ({exception.GetType().Name}).");
            }

            result.Add(new ServiceRowState(service, status, configuration, readErrorCode, readErrorText));
        }

        return result;
    }

    private bool IsCurrentEnumeration(CancellationTokenSource source, int generation, IServiceManager manager) =>
        !source.IsCancellationRequested
        && generation == Volatile.Read(ref _refreshGeneration)
        && ReferenceEquals(manager, _serviceManager);

    private static ConsoleListRow CreateRow(ServiceRowState state) => new(
        state.Record.DisplayName,
        state.Configuration?.Description ?? string.Empty,
        StatusText(state.Status?.State ?? state.Record.State),
        StartModeText(state.Configuration),
        AccountText(state.Configuration))
    {
        Tag = state.Record.ServiceName,
    };

    private static string StatusText(ServiceState state) => ServicesStrings.List(state switch
    {
        ServiceState.Stopped => "ServicesStateStopped",
        ServiceState.StartPending => "ServicesStateStartPending",
        ServiceState.StopPending => "ServicesStateStopPending",
        ServiceState.Running => "ServicesStateRunning",
        ServiceState.ContinuePending => "ServicesStateContinuePending",
        ServiceState.PausePending => "ServicesStatePausePending",
        ServiceState.Paused => "ServicesStatePaused",
        _ => "ServicesStateUnknown",
    });

    private static string StartModeText(ServiceConfigurationRecord? configuration)
    {
        if (configuration is null)
        {
            return string.Empty;
        }

        string mode = ServicesStrings.List(configuration.StartMode switch
        {
            ServiceStartMode.Boot => "ServicesStartModeBoot",
            ServiceStartMode.System => "ServicesStartModeSystem",
            ServiceStartMode.Automatic => "ServicesStartModeAutomatic",
            ServiceStartMode.Manual => "ServicesStartModeManual",
            ServiceStartMode.Disabled => "ServicesStartModeDisabled",
            _ => "ServicesStartModeUnknown",
        });
        var details = new List<string>(2);
        if (configuration.StartMode == ServiceStartMode.Automatic && configuration.DelayedStart)
        {
            details.Add(ServicesStrings.List("ServicesDelayedStart"));
        }

        // A disabled service keeps its triggers, but they cannot start it.
        if (configuration.StartMode is ServiceStartMode.Automatic or ServiceStartMode.Manual
            && configuration.Triggers.Any(trigger => trigger.Action == TriggerActionStart))
        {
            details.Add(ServicesStrings.List("ServicesTriggerStart"));
        }

        return details.Count == 0 ? mode : $"{mode} ({string.Join(", ", details)})";
    }

    /// <summary>The names of the built-in accounts as the classic console shows them. Other accounts stay as stored.</summary>
    private static string AccountText(ServiceConfigurationRecord? configuration) =>
        configuration?.Account.ToUpperInvariant() switch
        {
            null => string.Empty,
            "LOCALSYSTEM" or @".\LOCALSYSTEM" or @"NT AUTHORITY\SYSTEM" => ServicesStrings.List("ServicesAccountLocalSystem"),
            @"NT AUTHORITY\LOCALSERVICE" or @"NT AUTHORITY\LOCAL SERVICE" => ServicesStrings.List("ServicesAccountLocalService"),
            @"NT AUTHORITY\NETWORKSERVICE" or @"NT AUTHORITY\NETWORK SERVICE" => ServicesStrings.List("ServicesAccountNetworkService"),
            _ => configuration.Account,
        };

    private void OnSelectionChanged(object? sender, EventArgs args)
    {
        UpdateDescription();
        UpdateCommandStates();
    }

    private void OnSortChanged(object? sender, EventArgs args)
    {
        if (IsRemoteReadOnlyTarget)
        {
            return;
        }

        if (_list.SortColumnId is { } column && _list.SortDirection != ConsoleListSortDirection.None)
        {
            _sortStacks.Set(_servicesNodeKey, [new ConsoleListSortKey(column, _list.SortDirection)]);
        }
        else
        {
            _ = _sortStacks.Remove(_servicesNodeKey);
        }

        ScheduleSettingsSave();
    }

    private void OnColumnStateChanged(object? sender, EventArgs args) => ScheduleSettingsSave();

    private ServiceRowState? SelectedState() =>
        _list.SelectedRows.FirstOrDefault()?.Tag is string name && _states.TryGetValue(name, out ServiceRowState? state)
            ? state
            : null;

    private ServiceCapabilities Capabilities(ServiceRowState? service)
    {
        if (IsRemoteReadOnlyTarget)
        {
            return ServiceCapabilities.None;
        }

        if (service?.Configuration is not { } configuration || service.Status is not { } status)
        {
            return ServiceCapabilities.None;
        }

        bool canStart = status.State == ServiceState.Stopped && configuration.StartMode != ServiceStartMode.Disabled;
        bool canStop = (status.AcceptedControls & ServiceAcceptedControls.Stop) != 0;
        bool canPauseContinue = (status.AcceptedControls & ServiceAcceptedControls.PauseContinue) != 0;
        return status.State switch
        {
            ServiceState.Stopped => new ServiceCapabilities(canStart, false, false, false, false),
            ServiceState.Running => new ServiceCapabilities(false, canStop, canPauseContinue, false, canStop && configuration.StartMode != ServiceStartMode.Disabled),
            ServiceState.Paused => new ServiceCapabilities(false, canStop, false, canPauseContinue, canStop && configuration.StartMode != ServiceStartMode.Disabled),
            _ => ServiceCapabilities.None,
        };
    }

    private void UpdateDescription()
    {
        ServiceRowState? service = SelectedState();
        if (service is null)
        {
            _extended.Description = null;
            return;
        }

        string description = service.Configuration?.Description ?? string.Empty;
        if (service.ReadErrorText is { } error)
        {
            description = service.ReadErrorCode is { } code
                ? string.Format(CultureInfo.CurrentCulture, ServicesStrings.List("ServicesReadUnavailable"), code, new Win32Exception(code).Message)
                : ServicesStrings.List("ServicesReadFailed") + " " + error;
        }

        ServiceCapabilities capability = Capabilities(service);
        var links = new List<ConsoleDescriptionLink>();
        if (capability.Start) links.Add(new("Start", ServicesStrings.Commands("ServicesCommandStart").Replace("&", string.Empty, StringComparison.Ordinal)));
        if (capability.Stop) links.Add(new("Stop", ServicesStrings.Commands("ServicesCommandStop").Replace("&", string.Empty, StringComparison.Ordinal)));
        if (capability.Pause) links.Add(new("Pause", ServicesStrings.Commands("ServicesCommandPause").Replace("&", string.Empty, StringComparison.Ordinal)));
        if (capability.Resume) links.Add(new("Resume", ServicesStrings.Commands("ServicesCommandResume").Replace("&", string.Empty, StringComparison.Ordinal)));
        if (capability.Restart) links.Add(new("Restart", ServicesStrings.Commands("ServicesCommandRestart").Replace("&", string.Empty, StringComparison.Ordinal)));

        _extended.Description = new ConsoleDescriptionModel(
            service.Record.DisplayName,
            [
                new ConsoleDescriptionSection("description", ServicesStrings.List("ServicesDescriptionLabel"), description),
                new ConsoleDescriptionSection("status", ServicesStrings.List("ServicesStateLabel"), StatusText(service.Status?.State ?? service.Record.State)),
                new ConsoleDescriptionSection("startup", ServicesStrings.List("ServicesStartupLabel"), StartModeText(service.Configuration)),
                new ConsoleDescriptionSection("account", ServicesStrings.List("ServicesAccountLabel"), AccountText(service.Configuration)),
            ],
            links);
    }

    private void OnDescriptionLinkInvoked(object? sender, ConsoleDescriptionLinkEventArgs args)
    {
        ServiceCommand? command = args.Link.Id switch
        {
            "Start" => ServiceCommand.Start,
            "Stop" => ServiceCommand.Stop,
            "Pause" => ServiceCommand.Pause,
            "Resume" => ServiceCommand.Resume,
            "Restart" => ServiceCommand.Restart,
            _ => null,
        };
        if (command is { } selected)
        {
            StartServiceCommand(selected);
        }
    }

    private void UpdateCommandStates()
    {
        ServiceRowState? selected = SelectedState();
        ServiceCapabilities capability = selected is not null && !_busyServices.Contains(selected.Record.ServiceName)
            ? Capabilities(selected)
            : ServiceCapabilities.None;
        Shell.Toolbar.SetButtonEnabled(ServiceToolbarStart, capability.Start);
        Shell.Toolbar.SetButtonEnabled(ServiceToolbarStop, capability.Stop);
        Shell.Toolbar.SetButtonEnabled(ServiceToolbarPause, capability.Pause);
        Shell.Toolbar.SetButtonEnabled(ServiceToolbarResume, capability.Resume);
        Shell.Toolbar.SetButtonEnabled(ServiceToolbarRestart, capability.Restart);
        ClassicMenuBuilder.SetCommandEnabled(Shell.MenuBar, ServiceStartCommand, capability.Start);
        ClassicMenuBuilder.SetCommandEnabled(Shell.MenuBar, ServiceStopCommand, capability.Stop);
        ClassicMenuBuilder.SetCommandEnabled(Shell.MenuBar, ServicePauseCommand, capability.Pause);
        ClassicMenuBuilder.SetCommandEnabled(Shell.MenuBar, ServiceResumeCommand, capability.Resume);
        ClassicMenuBuilder.SetCommandEnabled(Shell.MenuBar, ServiceRestartCommand, capability.Restart);
    }
}
