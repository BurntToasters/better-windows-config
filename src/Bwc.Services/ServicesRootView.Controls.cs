using System.ComponentModel;
using System.Globalization;
using Bwc.Core;
using Bwc.Scm;
using Bwc.Services.Properties;
using Bwc.UI.Dialogs;

namespace Bwc.Services;

public sealed partial class ServicesRootView
{
    private readonly HashSet<string> _busyServices = new(StringComparer.OrdinalIgnoreCase);

    private async Task RunServiceCommandAsync(ServiceCommand command)
    {
        ServiceRowState? selected = SelectedState();
        if (selected is null || _closed)
        {
            return;
        }

        if (!TryGetOwnerHandle(this, out nint owner) || !_modalSlot.TryReserve(() => !_closed))
        {
            UpdateCommandStates();
            return;
        }

        _ = await RunServiceCommandCoreAsync(command, selected.Record, owner, ownsModalReservation: true, startParameters: null);
    }

    private async Task<ServiceStatusRecord?> RunServiceCommandCoreAsync(
        ServiceCommand command,
        ServiceRecord service,
        nint owner,
        bool ownsModalReservation,
        IReadOnlyList<string>? startParameters)
    {
        if (_closed || !_modalSlot.IsReserved ||
            !_busyServices.Add(service.ServiceName))
        {
            if (ownsModalReservation)
            {
                ReleaseModalSlot();
            }

            UpdateCommandStates();
            return null;
        }

        ServiceStatusRecord? resultingStatus = null;
        bool operationStateReleased = false;
        try
        {
            UpdateCommandStates();
            using var cancellation = new CancellationTokenSource();
            ClassicProgressDialog? progress = null;
            Task<bool>? progressCompletion = null;
            string? errorText = null;
            string errorAutomationId = "ServicesOperationErrorText";
            bool declined = false;
            try
            {
                ServiceRowState current = await Task.Run(() => ReadOneService(service, CancellationToken.None));
                if (!CanRun(command, Capabilities(current)))
                {
                    errorText = UnavailableText(command, current.Record.DisplayName);
                }
                else
                {
                    IReadOnlyList<ServiceRecord> stopPlan = [];
                    if (command is ServiceCommand.Stop or ServiceCommand.Restart)
                    {
                        StopPlanResult graph = await Task.Run(() => BuildStopPlan(current.Record));
                        if (graph.Cycle)
                        {
                            errorText = ServicesStrings.Controls("ServicesDependencyCycleMessage");
                            errorAutomationId = "ServicesDependencyCycleText";
                        }
                        else
                        {
                            stopPlan = graph.Ordered;
                            bool confirmed = stopPlan.Count <= 1
                                || await ConfirmDependentsAsync(owner, stopPlan, current.Record.ServiceName, command == ServiceCommand.Restart);
                            if (!confirmed)
                            {
                                declined = true;
                            }
                        }
                    }

                    if (errorText is null && !declined)
                    {
                        progress = new ClassicProgressDialog(
                            ServicesStrings.Controls("ServicesProgressCaption"),
                            ServicesStrings.Controls("ServicesProgressTitle"),
                            ServicesStrings.Controls("ServicesProgressCancel"),
                            cancellation.Cancel);
                        progressCompletion = progress.ShowAsync(owner);
                        errorText = await Task.Run(
                            () => ExecuteServiceCommand(current.Record, command, stopPlan, cancellation.Token, status =>
                                _ = DispatcherQueue.TryEnqueue(() => progress.SetIndeterminate(status)), startParameters));
                    }
                }
            }
            catch (ScmException exception)
            {
                errorText = FailureText(command, service.DisplayName, exception);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Log.Warn("Service command failed: " + exception.Message);
                errorText = exception.Message;
            }
            finally
            {
                progress?.CompleteFromHost();
                if (progressCompletion is not null)
                {
                    try
                    {
                        _ = await progressCompletion;
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        Log.Warn("Service progress dialog closed unexpectedly: " + exception.Message);
                    }
                }
            }

            if (errorText is not null && !_closed)
            {
                await ShowMessageAsync(owner, errorText, errorAutomationId, ClassicMessageIcon.Error);
            }

            if (!ownsModalReservation && !_closed)
            {
                try
                {
                    resultingStatus = await Task.Run(() => _serviceManager.GetStatus(service.ServiceName));
                }
                catch (ScmException exception)
                {
                    resultingStatus = null;
                    if (errorText is null)
                    {
                        await ShowMessageAsync(owner, FormatScmError(exception), "ServicesOperationErrorText", ClassicMessageIcon.Error);
                    }
                }
            }

            _ = _busyServices.Remove(service.ServiceName);
            if (ownsModalReservation)
            {
                ReleaseModalSlot();
            }

            UpdateCommandStates();
            operationStateReleased = true;
            if (ownsModalReservation && !_closed && !declined)
            {
                await RefreshServicesAsync();
            }

            return resultingStatus;
        }
        finally
        {
            if (!operationStateReleased)
            {
                _ = _busyServices.Remove(service.ServiceName);
                if (ownsModalReservation)
                {
                    ReleaseModalSlot();
                }

                if (!_closed)
                {
                    try
                    {
                        UpdateCommandStates();
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        Log.Warn($"Service command state could not be refreshed during cleanup ({exception.GetType().Name}).");
                    }
                }
            }
        }
    }

    private ServiceRowState ReadOneService(ServiceRecord original, CancellationToken cancellationToken)
    {
        ServiceStatusRecord? status = null;
        ServiceConfigurationRecord? configuration = null;
        int? code = null;
        string? message = null;
        try
        {
            status = _serviceManager.GetStatus(original.ServiceName, cancellationToken);
        }
        catch (ScmException exception)
        {
            code = exception.NativeErrorCode;
            message = exception.Message;
        }

        try
        {
            configuration = _serviceManager.GetConfiguration(original.ServiceName, cancellationToken);
        }
        catch (ScmException exception)
        {
            code ??= exception.NativeErrorCode;
            message ??= exception.Message;
        }

        if (status is null || configuration is null)
        {
            throw new ScmException(status is null ? "QueryServiceStatus" : "QueryServiceConfig", code ?? 1060);
        }

        return new ServiceRowState(original with { State = status.State }, status, configuration, code, message);
    }

    /// <summary>Orders the running dependents before the services they use, and the selected service last.</summary>
    private StopPlanResult BuildStopPlan(ServiceRecord root)
    {
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<ServiceRecord>();
        bool Visit(ServiceRecord service)
        {
            if (visiting.Contains(service.ServiceName))
            {
                return false;
            }

            if (visited.Contains(service.ServiceName))
            {
                return true;
            }

            visiting.Add(service.ServiceName);
            IReadOnlyList<ServiceRecord> dependents = _serviceManager.GetDependents(service.ServiceName);
            foreach (ServiceRecord dependent in dependents
                .Where(candidate => candidate.State != ServiceState.Stopped)
                .OrderBy(candidate => candidate.DisplayName, StringComparer.OrdinalIgnoreCase))
            {
                if (!Visit(dependent))
                {
                    return false;
                }
            }

            _ = visiting.Remove(service.ServiceName);
            _ = visited.Add(service.ServiceName);
            ordered.Add(service);
            return true;
        }

        return Visit(root)
            ? new StopPlanResult(ordered, false)
            : new StopPlanResult([], true);
    }

    private static async Task<bool> ConfirmDependentsAsync(nint owner, IReadOnlyList<ServiceRecord> ordered, string rootName, bool restart)
    {
        (string caption, string prompt, string automationId) = restart
            ? ("ServicesRestartDependentsCaption", "ServicesRestartDependentsPrompt", "ServicesRestartDependentsText")
            : ("ServicesStopDependentsCaption", "ServicesStopDependentsPrompt", "ServicesStopDependentsText");
        string list = string.Join(
            Environment.NewLine,
            DependentsIn(ordered, rootName).Select(service => "  " + service.DisplayName));
        var dialog = new ClassicMessageBox(
            ServicesStrings.Controls(caption),
            string.Format(CultureInfo.CurrentCulture, ServicesStrings.Controls(prompt), list),
            ClassicMessageIcon.Question,
            ClassicMessageButtons.YesNo,
            textAutomationId: automationId,
            selectableText: true);
        return await dialog.ShowAsync(owner) && dialog.Result == ClassicMessageResult.Yes;
    }

    private static IEnumerable<ServiceRecord> DependentsIn(IReadOnlyList<ServiceRecord> stopPlan, string rootName) =>
        stopPlan.Where(service => !service.ServiceName.Equals(rootName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Runs a command on a worker thread. Returns null after success, or the text for the user.</summary>
    private string? ExecuteServiceCommand(
        ServiceRecord selected,
        ServiceCommand command,
        IReadOnlyList<ServiceRecord> stopPlan,
        CancellationToken cancellationToken,
        Action<string> progress,
        IReadOnlyList<string>? startParameters)
    {
        // The service and the action of the running step. A failure is told about these, not about the whole command.
        ServiceRecord active = selected;
        ServiceCommand step = command;
        // Services that this command stops although the user did not ask for them to stay stopped.
        var stopped = new List<ServiceRecord>();

        void Begin(ServiceRecord service, ServiceCommand next, ServiceCommand shown)
        {
            cancellationToken.ThrowIfCancellationRequested();
            active = service;
            step = next;
            progress(string.Format(
                CultureInfo.CurrentCulture,
                ServicesStrings.Controls(shown switch
                {
                    ServiceCommand.Start => "ServicesProgressStarting",
                    ServiceCommand.Stop => "ServicesProgressStopping",
                    ServiceCommand.Pause => "ServicesProgressPausing",
                    ServiceCommand.Resume => "ServicesProgressResuming",
                    _ => "ServicesProgressRestarting",
                }),
                service.DisplayName));
        }

        try
        {
            if (command is not (ServiceCommand.Stop or ServiceCommand.Restart))
            {
                Begin(selected, command, command);
                if (!IsStillAvailable(selected, command, cancellationToken))
                {
                    return UnavailableText(command, selected.DisplayName);
                }

                if (command == ServiceCommand.Start)
                {
                    _serviceManager.Start(selected.ServiceName, startParameters, cancellationToken);
                }
                else
                {
                    ServiceControl control = command == ServiceCommand.Pause ? ServiceControl.Pause : ServiceControl.Continue;
                    _serviceManager.Control(selected.ServiceName, control, cancellationToken);
                }

                return null;
            }

            ServiceRecord[] dependents = DependentsIn(stopPlan, selected.ServiceName).ToArray();
            foreach (ServiceRecord dependent in dependents)
            {
                Begin(dependent, ServiceCommand.Stop, ServiceCommand.Stop);
                stopped.Add(dependent);
                // A dependent can stop by itself while the question is open. That is what the plan needs, so it is no error.
                _serviceManager.EnsureStopped(dependent.ServiceName, cancellationToken);
            }

            Begin(selected, ServiceCommand.Stop, command);
            if (!IsStillAvailable(selected, command, cancellationToken))
            {
                return WithStoppedServices(UnavailableText(command, selected.DisplayName), stopped);
            }

            if (command == ServiceCommand.Stop)
            {
                _serviceManager.Control(selected.ServiceName, ServiceControl.Stop, cancellationToken);
                return null;
            }

            stopped.Add(selected);
            _serviceManager.Control(selected.ServiceName, ServiceControl.Stop, cancellationToken);
            Begin(selected, ServiceCommand.Start, command);
            _serviceManager.Start(selected.ServiceName, cancellationToken: cancellationToken);
            foreach (ServiceRecord dependent in dependents.Reverse())
            {
                Begin(dependent, ServiceCommand.Start, ServiceCommand.Start);
                // The start of another service can have started this one already.
                if (_serviceManager.WaitForStableStatus(dependent.ServiceName, cancellationToken).State == ServiceState.Stopped)
                {
                    _serviceManager.Start(dependent.ServiceName, cancellationToken: cancellationToken);
                }
            }

            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return WithStoppedServices(ServicesStrings.Controls("ServicesOperationCanceled"), stopped);
        }
        catch (ScmException exception)
        {
            return WithStoppedServices(FailureText(step, active.DisplayName, exception), stopped);
        }
    }

    /// <summary>Adds the names of the services that this command stopped and that do not run now.</summary>
    private string WithStoppedServices(string text, IReadOnlyList<ServiceRecord> stopped)
    {
        string[] names = stopped.Where(IsNotRunning).Select(service => "  " + service.DisplayName).ToArray();
        return names.Length == 0
            ? text
            : string.Join(
                Environment.NewLine,
                [text, string.Empty, ServicesStrings.Controls("ServicesNotRunning"), .. names]);
    }

    private bool IsNotRunning(ServiceRecord service)
    {
        try
        {
            return _serviceManager.GetStatus(service.ServiceName).State
                is not (ServiceState.Running or ServiceState.Paused or ServiceState.PausePending or ServiceState.ContinuePending);
        }
        catch (ScmException exception)
        {
            // Without an answer the user must look, so the service is listed.
            Log.Warn($"The state of a service could not be read after a command (Win32 error {exception.NativeErrorCode}).");
            return true;
        }
    }

    private bool IsStillAvailable(ServiceRecord service, ServiceCommand command, CancellationToken cancellationToken)
    {
        ServiceStatusRecord status = _serviceManager.GetStatus(service.ServiceName, cancellationToken);
        ServiceConfigurationRecord configuration = _serviceManager.GetConfiguration(service.ServiceName, cancellationToken);
        var latest = new ServiceRowState(service with { State = status.State }, status, configuration, null, null);
        return CanRun(command, Capabilities(latest));
    }

    private static bool CanRun(ServiceCommand command, ServiceCapabilities capability) => command switch
    {
        ServiceCommand.Start => capability.Start,
        ServiceCommand.Stop => capability.Stop,
        ServiceCommand.Pause => capability.Pause,
        ServiceCommand.Resume => capability.Resume,
        ServiceCommand.Restart => capability.Restart,
        _ => false,
    };

    private static string UnavailableText(ServiceCommand command, string displayName) =>
        CouldNotText(command, displayName) + Environment.NewLine + Environment.NewLine
        + ServicesStrings.Controls("ServicesCommandUnavailable");

    /// <summary>Says which service failed in which action, and why, in the words of the classic console.</summary>
    private static string FailureText(ServiceCommand command, string displayName, ScmException exception)
    {
        if (command == ServiceCommand.Start && exception.Exit is { EndedNormally: true })
        {
            return ActionText("ServicesStartedAndStopped", displayName);
        }

        string reason = exception.Exit?.SpecificCode is { } code
            ? string.Format(CultureInfo.CurrentCulture, ServicesStrings.Controls("ServicesSpecificErrorCode"), code)
            : FormatScmError(exception);
        return CouldNotText(command, displayName) + Environment.NewLine + Environment.NewLine + reason;
    }

    private static string CouldNotText(ServiceCommand command, string displayName) => ActionText(
        command switch
        {
            ServiceCommand.Start => "ServicesStartFailed",
            ServiceCommand.Stop => "ServicesStopFailed",
            ServiceCommand.Pause => "ServicesPauseFailed",
            ServiceCommand.Resume => "ServicesResumeFailed",
            _ => "ServicesRestartFailed",
        },
        displayName);

    /// <summary>Only the local computer takes commands, so the texts name no other one.</summary>
    private static string ActionText(string key, string displayName) => string.Format(
        CultureInfo.CurrentCulture,
        ServicesStrings.Controls(key),
        displayName,
        ServicePropertiesStrings.Get("PropertiesLocalComputer"));

    private static string FormatScmError(ScmException exception) =>
        string.Format(CultureInfo.CurrentCulture, ServicesStrings.Controls("ServicesOperationError"), exception.NativeErrorCode, new Win32Exception(exception.NativeErrorCode).Message);

    private async Task ShowMessageAsync(nint owner, string text, string automationId, ClassicMessageIcon icon)
    {
        try
        {
            var dialog = new ClassicMessageBox(
                ServicesStrings.Get("ServicesTitle"),
                text,
                icon,
                ClassicMessageButtons.Ok,
                textAutomationId: automationId,
                selectableText: true);
            _ = await dialog.ShowAsync(owner);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warn("Service message dialog failed: " + exception.Message);
        }
    }

    private sealed record StopPlanResult(IReadOnlyList<ServiceRecord> Ordered, bool Cycle);
}

internal enum ServiceCommand
{
    Start,
    Stop,
    Pause,
    Resume,
    Restart,
}

internal readonly record struct ServiceCapabilities(bool Start, bool Stop, bool Pause, bool Resume, bool Restart)
{
    public static ServiceCapabilities None { get; } = new(false, false, false, false, false);
}
