using System.ComponentModel;
using System.Globalization;
using Bwc.Core;
using Bwc.Scm;
using Bwc.UI.Dialogs;

namespace Bwc.Services;

public sealed partial class ServicesRootView
{
    private const int ErrorInvalidParameter = 87;

    /// <summary>Ends the read of a new target. The refresh of the current target has its own source.</summary>
    private CancellationTokenSource? _connectCancellation;

    private async Task ConnectToAnotherComputerAsync()
    {
        if (_closed || _busyServices.Count != 0 || _modalSlot.IsReserved || !TryGetOwnerHandle(this, out nint owner)
            || !_modalSlot.TryReserve(() => !_closed))
        {
            return;
        }

        string? attemptedComputerName = _targetComputerName;
        try
        {
            var dialog = new ServicesConnectDialog();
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

            // Read with the candidate manager. The active manager, root, list, title, and selection stay unchanged until
            // this exact target has enumerated and its per-service reads have completed.
            IReadOnlyList<ServiceRowState>? snapshot = await ReadTargetAsync(owner, candidate, computerName);
            if (snapshot is null || _closed)
            {
                return;
            }

            CancelCurrentEnumeration();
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
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            string message = ServicesStrings.Get("ServicesEnumerationFailed");
            ShowConnectionError(message, null);
            Log.Warn($"Services could not connect to the selected computer ({exception.GetType().Name}).");
        }
        finally
        {
            ReleaseModalSlot();
        }
    }

    /// <summary>Reads every service of a new target behind a progress window. Returns null after Cancel.</summary>
    private async Task<IReadOnlyList<ServiceRowState>?> ReadTargetAsync(nint owner, IServiceManager candidate, string? computerName)
    {
        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        _connectCancellation = cancellation;
        var progress = new ClassicProgressDialog(
            ServicesConnectStrings.Get("ServicesConnectDialogTitle"),
            ServicesConnectStrings.Get("ServicesConnectProgressTitle"),
            ServicesConnectStrings.Get("ServicesConnectCancel"),
            cancellation.Cancel);
        Task<bool> progressCompletion = progress.ShowAsync(owner);
        progress.SetIndeterminate(string.Format(
            CultureInfo.CurrentCulture,
            ServicesConnectStrings.Get("ServicesConnectConnectingStatus"),
            computerName ?? ServicesConnectStrings.Get("ServicesConnectLocal")));
        Task<IReadOnlyList<ServiceRowState>> read = Task.Run(() => ReadServiceRows(candidate, token));
        try
        {
            return await read.WaitAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // A call to a computer that does not answer cannot be ended. Its late answer is dropped.
            read.Forget("Services connection after Cancel");
            return null;
        }
        finally
        {
            _connectCancellation = null;
            progress.CompleteFromHost();
            try
            {
                _ = await progressCompletion;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Log.Warn("Services connection progress closed unexpectedly: " + exception.Message);
            }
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
        HideLoadError();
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
        ShowLoadError(message);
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
