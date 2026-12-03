using System.ComponentModel;
using System.Globalization;
using Bwc.Scm;
using Bwc.Scm.Operations;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Bwc.Core;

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

        _ = await RunServiceCommandCoreAsync(command, selected.Record, owner, ownsModalReservation: true, null, CancellationToken.None);
    }

    private async Task<ServiceStatusRecord?> RunServiceCommandCoreAsync(
        ServiceCommand command,
        ServiceRecord service,
        nint owner,
        bool ownsModalReservation,
        IReadOnlyList<string>? startParameters,
        CancellationToken externalCancellation)
    {
        if (_closed || !_modalSlot.IsReserved ||
            !_busyServices.Add(service.ServiceName))
        {
            if (ownsModalReservation)
            {
                _ = _modalSlot.Release();
            }

            UpdateCommandStates();
            return null;
        }

        ServiceStatusRecord? resultingStatus = null;
        bool operationStateReleased = false;
        try
        {
            UpdateCommandStates();
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(externalCancellation);
            ClassicProgressDialog? progress = null;
            Task<bool>? progressCompletion = null;
            string? errorText = null;
            string? errorAutomationId = "ServicesOperationErrorText";
            bool canceled = false;
            bool declined = false;
            var attempted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                ServiceRowState current = await Task.Run(() => ReadOneService(service, CancellationToken.None));
                if (!CanRun(command, Capabilities(current)))
                {
                    errorText = ServicesStrings.Controls("ServicesCommandUnavailable");
                }
                else
                {
                    IReadOnlyList<ServiceRecord> stopPlan = [];
                    if (command is ServiceCommand.Stop or ServiceCommand.Restart)
                    {
                        StopPlanResult graph = await Task.Run(() => BuildStopPlan(current.Record, CancellationToken.None));
                        if (graph.Cycle)
                        {
                            errorText = ServicesStrings.Controls("ServicesDependencyCycleMessage");
                            errorAutomationId = "ServicesDependencyCycleText";
                        }
                        else if (graph.Error is { } graphError)
                        {
                            errorText = graphError;
                        }
                        else
                        {
                            stopPlan = graph.Ordered;
                            bool confirmed = stopPlan.Count <= 1
                                || (command == ServiceCommand.Restart
                                    ? await ConfirmDependentRestartsAsync(owner, stopPlan, current.Record.ServiceName)
                                    : await ConfirmDependentStopsAsync(owner, stopPlan, current.Record.ServiceName));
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
                        OperationOutcome outcome = await Task.Run(
                            () => ExecuteServiceCommand(current, command, stopPlan, cancellation.Token, attempted, status =>
                                _ = DispatcherQueue.TryEnqueue(() => progress.SetIndeterminate(status)), startParameters));
                        canceled = outcome.Canceled;
                        errorText = outcome.ErrorText;
                        if (canceled)
                        {
                            errorText = command == ServiceCommand.Restart && stopPlan.Count > 1
                                ? ServicesStrings.Controls("ServicesRestartCanceledPartial")
                                : ServicesStrings.Controls("ServicesOperationCanceled");
                            errorAutomationId = "ServicesOperationErrorText";
                        }
                    }
                }
            }
            catch (ScmException exception)
            {
                errorText = FormatScmError(exception);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                canceled = true;
                errorText = ServicesStrings.Controls("ServicesOperationCanceled");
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
                _ = _modalSlot.Release();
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
                    _ = _modalSlot.Release();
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

    private StopPlanResult BuildStopPlan(ServiceRecord root, CancellationToken cancellationToken)
    {
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<ServiceRecord>();
        try
        {
            bool Visit(ServiceRecord service)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (visiting.Contains(service.ServiceName))
                {
                    return false;
                }

                if (visited.Contains(service.ServiceName))
                {
                    return true;
                }

                visiting.Add(service.ServiceName);
                IReadOnlyList<ServiceRecord> dependents = _serviceManager.GetDependents(service.ServiceName, cancellationToken);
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
                ? new StopPlanResult(ordered, false, null)
                : new StopPlanResult([], true, null);
        }
        catch (ScmException exception)
        {
            return new StopPlanResult([], false, FormatScmError(exception));
        }
    }

    private async Task<bool> ConfirmDependentStopsAsync(nint owner, IReadOnlyList<ServiceRecord> ordered, string rootName)
    {
        if (ordered.Count <= 1)
        {
            return true;
        }

        ServiceRecord[] dependents = ordered.Where(service => !service.ServiceName.Equals(rootName, StringComparison.OrdinalIgnoreCase)).ToArray();
        string list = string.Join(Environment.NewLine, dependents.Select(service => "  " + service.DisplayName));
        string prompt = string.Format(CultureInfo.CurrentCulture, ServicesStrings.Controls("ServicesStopDependentsPrompt"), list);
        var dialog = new ClassicMessageBox(
            ServicesStrings.Controls("ServicesStopDependentsCaption"),
            prompt,
            ClassicMessageIcon.Question,
            ClassicMessageButtons.YesNo,
            textAutomationId: "ServicesStopDependentsText",
            selectableText: true);
        return await dialog.ShowAsync(owner) && dialog.Result == ClassicMessageResult.Yes;
    }

    private async Task<bool> ConfirmDependentRestartsAsync(nint owner, IReadOnlyList<ServiceRecord> ordered, string rootName)
    {
        if (ordered.Count <= 1)
        {
            return true;
        }

        ServiceRecord[] dependents = ordered.Where(service => !service.ServiceName.Equals(rootName, StringComparison.OrdinalIgnoreCase)).ToArray();
        string list = string.Join(Environment.NewLine, dependents.Select(service => "  " + service.DisplayName));
        string prompt = string.Format(CultureInfo.CurrentCulture, ServicesStrings.Controls("ServicesRestartDependentsPrompt"), list);
        var dialog = new ClassicMessageBox(
            ServicesStrings.Controls("ServicesRestartDependentsCaption"),
            prompt,
            ClassicMessageIcon.Question,
            ClassicMessageButtons.YesNo,
            textAutomationId: "ServicesRestartDependentsText",
            selectableText: true);
        return await dialog.ShowAsync(owner) && dialog.Result == ClassicMessageResult.Yes;
    }

    private OperationOutcome ExecuteServiceCommand(
        ServiceRowState selected,
        ServiceCommand command,
        IReadOnlyList<ServiceRecord> stopPlan,
        CancellationToken cancellationToken,
        ISet<string> attempted,
        Action<string> progress,
        IReadOnlyList<string>? startParameters)
    {
        string activeService = selected.Record.DisplayName;
        bool restartMayLeaveServicesStopped = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (command is ServiceCommand.Stop or ServiceCommand.Restart)
            {
                ServiceRecord[] dependents = stopPlan
                    .Where(service => !service.ServiceName.Equals(selected.Record.ServiceName, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                restartMayLeaveServicesStopped = command == ServiceCommand.Restart && dependents.Length > 0;
                foreach (ServiceRecord dependent in dependents)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    activeService = dependent.DisplayName;
                    progress(string.Format(CultureInfo.CurrentCulture, ServicesStrings.Controls("ServicesProgressStopping"), dependent.DisplayName));
                    EnsureLatestCapability(dependent, ServiceCommand.Stop, cancellationToken);
                    attempted.Add(dependent.ServiceName);
                    _serviceManager.Control(dependent.ServiceName, ServiceControl.Stop, cancellationToken);
                }

                if (command == ServiceCommand.Stop)
                {
                    progress(string.Format(CultureInfo.CurrentCulture, ServicesStrings.Controls("ServicesProgressStopping"), selected.Record.DisplayName));
                    EnsureLatestCapability(selected.Record, ServiceCommand.Stop, cancellationToken);
                    attempted.Add(selected.Record.ServiceName);
                    _serviceManager.Control(selected.Record.ServiceName, ServiceControl.Stop, cancellationToken);
                }
                else
                {
                    activeService = selected.Record.DisplayName;
                    progress(string.Format(CultureInfo.CurrentCulture, ServicesStrings.Controls("ServicesProgressRestarting"), selected.Record.DisplayName));
                    EnsureLatestCapability(selected.Record, ServiceCommand.Restart, cancellationToken);
                    attempted.Add(selected.Record.ServiceName);
                    ServiceOperationRunner.Restart(_serviceManager, selected.Record.ServiceName, cancellationToken);

                    foreach (ServiceRecord dependent in dependents.Reverse())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        ServiceStatusRecord status = _serviceManager.GetStatus(dependent.ServiceName, cancellationToken);
                        if (status.State == ServiceState.Running)
                        {
                            continue;
                        }

                        activeService = dependent.DisplayName;
                        progress(string.Format(CultureInfo.CurrentCulture, ServicesStrings.Controls("ServicesProgressStarting"), dependent.DisplayName));
                        EnsureLatestCapability(dependent, ServiceCommand.Start, cancellationToken);
                        attempted.Add(dependent.ServiceName);
                        _serviceManager.Start(dependent.ServiceName, cancellationToken: cancellationToken);
                    }
                }

                return OperationOutcome.Success;
            }

            string label = command switch
            {
                ServiceCommand.Start => ServicesStrings.Controls("ServicesProgressStarting"),
                ServiceCommand.Pause => ServicesStrings.Controls("ServicesProgressPausing"),
                ServiceCommand.Resume => ServicesStrings.Controls("ServicesProgressResuming"),
                _ => ServicesStrings.Controls("ServicesProgressRestarting"),
            };
            progress(string.Format(CultureInfo.CurrentCulture, label, selected.Record.DisplayName));
            EnsureLatestCapability(selected.Record, command, cancellationToken);
            attempted.Add(selected.Record.ServiceName);
            switch (command)
            {
                case ServiceCommand.Start:
                    _serviceManager.Start(selected.Record.ServiceName, startParameters, cancellationToken);
                    break;
                case ServiceCommand.Pause:
                    _serviceManager.Control(selected.Record.ServiceName, ServiceControl.Pause, cancellationToken);
                    break;
                case ServiceCommand.Resume:
                    _serviceManager.Control(selected.Record.ServiceName, ServiceControl.Continue, cancellationToken);
                    break;
                case ServiceCommand.Restart:
                    ServiceOperationRunner.Restart(_serviceManager, selected.Record.ServiceName, cancellationToken);
                    break;
            }

            return OperationOutcome.Success;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return OperationOutcome.CanceledResult;
        }
        catch (ScmException exception)
        {
            string error = FormatScmError(exception);
            if (restartMayLeaveServicesStopped)
            {
                error += Environment.NewLine + Environment.NewLine + string.Format(
                    CultureInfo.CurrentCulture,
                    ServicesStrings.Controls("ServicesRestartPartialFailure"),
                    activeService);
            }

            return new OperationOutcome(false, error);
        }
        catch (InvalidOperationException exception)
        {
            string error = exception.Message;
            if (restartMayLeaveServicesStopped)
            {
                error += Environment.NewLine + Environment.NewLine + string.Format(
                    CultureInfo.CurrentCulture,
                    ServicesStrings.Controls("ServicesRestartPartialFailure"),
                    activeService);
            }

            return new OperationOutcome(false, error);
        }
    }

    private void EnsureLatestCapability(ServiceRecord service, ServiceCommand command, CancellationToken cancellationToken)
    {
        ServiceStatusRecord status = _serviceManager.GetStatus(service.ServiceName, cancellationToken);
        ServiceConfigurationRecord configuration = _serviceManager.GetConfiguration(service.ServiceName, cancellationToken);
        var latest = new ServiceRowState(service with { State = status.State }, status, configuration, null, null);
        if (!CanRun(command, Capabilities(latest)))
        {
            throw new InvalidOperationException(ServicesStrings.Controls("ServicesCommandUnavailable"));
        }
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

    private sealed record StopPlanResult(IReadOnlyList<ServiceRecord> Ordered, bool Cycle, string? Error);

    private sealed record OperationOutcome(bool Canceled, string? ErrorText)
    {
        public static OperationOutcome Success { get; } = new(false, null);

        public static OperationOutcome CanceledResult { get; } = new(true, null);
    }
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
