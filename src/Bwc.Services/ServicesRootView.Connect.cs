using System.ComponentModel;
using System.Globalization;
using Bwc.Core;
using Bwc.Scm;
using Microsoft.UI.Xaml;

namespace Bwc.Services;

public sealed partial class ServicesRootView
{
    private const string ConnectTargetVariable = "BWC_E2E_CONNECT_TARGET";
    private const int ErrorInvalidParameter = 87;

    private async Task ConnectToAnotherComputerAsync()
    {
        if (_closed || _busyServices.Count != 0 || _modalSlot.IsReserved || !TryGetOwnerHandle(this, out nint owner)
            || !_modalSlot.TryReserve(() => !_closed))
        {
            return;
        }

        CancellationTokenSource? candidateCancellation = null;
        string? attemptedComputerName = _targetComputerName;
        try
        {
            string? initialComputerName = null;
#if BWC_E2E
            initialComputerName = Environment.GetEnvironmentVariable(ConnectTargetVariable);
#endif
            var dialog = new ServicesConnectDialog(initialComputerName);
            if (!await dialog.ShowAsync(owner) || _closed)
            {
                return;
            }

            string? computerName = dialog.ComputerName;
            if (string.Equals(computerName, _targetComputerName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            attemptedComputerName = computerName;

            // Remote managers are always read-only. Native writes are never enabled for a target selected through
            // this connection flow, and the E2E fake receives the same deny-all policy.
            IServiceManager candidate = computerName is null
                ? new ServiceManager(writePolicy: ServicesScmPolicy.Create())
                : new ServiceManager(computerName, new DenyAllScmWritePolicy());

            CancelCurrentEnumeration();
            candidateCancellation = new CancellationTokenSource();
            _enumerationCancellation = candidateCancellation;
            int generation = Interlocked.Increment(ref _refreshGeneration);
            CancellationToken token = candidateCancellation.Token;
            _loadError.Visibility = Visibility.Collapsed;
            string targetLabel = computerName is null ? ServicesStrings.Get("ServicesLocalRoot") : RootNameForTarget(computerName);
            Shell.StatusText = string.Format(
                CultureInfo.CurrentCulture,
                ServicesConnectStrings.Get("ServicesConnectConnectingStatus"),
                targetLabel);

            // Read with the candidate manager captured here. The active manager, root, list, title, and selection
            // stay unchanged until this exact target has enumerated and its per-service reads have completed.
            IReadOnlyList<ServiceRowState> snapshot = await Task.Run(() => ReadServiceRows(candidate, token), token);
            if (_closed || token.IsCancellationRequested || generation != Volatile.Read(ref _refreshGeneration))
            {
                return;
            }

            ApplyTarget(candidate, computerName, snapshot);
            Log.Info(computerName is null
                ? "Services returned to the local Service Control Manager."
                : $"Services connected to '{computerName}' for read-only browsing.");
        }
        catch (ScmException exception)
        {
            string attemptedTarget = attemptedComputerName is null
                ? ServicesStrings.Get("ServicesLocalRoot")
                : RootNameForTarget(attemptedComputerName);
            string message = string.Format(
                CultureInfo.CurrentCulture,
                ServicesConnectStrings.Get("ServicesConnectFailedStatus"),
                attemptedTarget,
                exception.NativeErrorCode,
                new Win32Exception(exception.NativeErrorCode).Message);
            ShowConnectionError(message, exception.NativeErrorCode);
        }
        catch (ArgumentException exception)
        {
            string message = ServicesConnectStrings.Get("ServicesConnectNameInvalid");
            ShowConnectionError(message, ErrorInvalidParameter);
            Log.Warn("Services rejected a computer target before opening the Service Control Manager: " + exception.Message);
        }
        catch (OperationCanceledException) when (candidateCancellation?.IsCancellationRequested == true)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            string message = ServicesStrings.Get("ServicesEnumerationFailed");
            ShowConnectionError(message, null);
            Log.Warn($"Services could not connect to the selected computer ({exception.GetType().Name}).");
        }
        finally
        {
            if (candidateCancellation is not null)
            {
                if (ReferenceEquals(_enumerationCancellation, candidateCancellation))
                {
                    _enumerationCancellation = null;
                }

                candidateCancellation.Dispose();
            }

            _ = _modalSlot.Release();
        }
    }

    private void ApplyTarget(
        IServiceManager manager,
        string? computerName,
        IReadOnlyList<ServiceRowState> snapshot)
    {
        string rootName = RootNameForTarget(computerName);

        // Remove row identities and selection before replacing the manager. The same SCM service name may exist on
        // both computers, so no selected row or cached status can cross this boundary.
        _states.Clear();
        _list.SetRows([], keepSelectionByTag: false);
        _extended.Description = null;
        _serviceManager = manager;
        _targetComputerName = computerName;
        _servicesNodeKey = rootName;

        var root = new Bwc.UI.Tree.TreeNode(rootName) { CanRename = false };
        Shell.TreeContent.SetRoots([root]);
        Shell.TreeContent.SelectNode(root);

        foreach (ServiceRowState state in snapshot)
        {
            _states[state.Record.ServiceName] = state;
        }

        _list.SetRows(snapshot.Select(CreateRow), keepSelectionByTag: false);
        _sortStacks.ApplyTo(_list, _servicesNodeKey);
        _loadError.Visibility = Visibility.Collapsed;
        _windowTitle = computerName is null ? ServicesStrings.Get("ServicesTitle") : rootName;
        WindowTitleChanged?.Invoke(this, EventArgs.Empty);
        Shell.StatusText = string.Format(CultureInfo.CurrentCulture, ServicesStrings.List("ServicesCount"), snapshot.Count);
        UpdateDescription();
        UpdateCommandStates();
    }

    private void CancelCurrentEnumeration()
    {
        CancellationTokenSource? previous = _enumerationCancellation;
        _enumerationCancellation = null;
        previous?.Cancel();
        _ = Interlocked.Increment(ref _refreshGeneration);
    }

    private void ShowConnectionError(string message, int? errorCode)
    {
        _loadError.Text = message;
        _loadError.Visibility = Visibility.Visible;
        Shell.StatusText = message;
        Log.Warn(errorCode is { } code
            ? $"Services connection failed with Win32 error {code}."
            : "Services connection failed before a Win32 error was available.");
    }

    private static string RootNameForTarget(string? computerName)
    {
        if (computerName is null)
        {
            return ServicesStrings.Get("ServicesLocalRoot");
        }

        string host = computerName.StartsWith(@"\\", StringComparison.Ordinal) ? computerName[2..] : computerName;
        return string.Format(
            CultureInfo.CurrentCulture,
            ServicesConnectStrings.Get("ServicesConnectRemoteRootFormat"),
            host);
    }
}
