using Bwc.Core;
using Bwc.Regedit.Commands;
using Bwc.Regedit.Registry;
using Bwc.Registry;
using Bwc.UI.Dialogs;
using Bwc.UI.List;
using Bwc.UI.Shell;
using Bwc.UI.Tree;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Bwc.Regedit.Controllers;

/// <summary>
/// State and services shared by the Registry Editor controllers: the registry engine, the tree and
/// list panes, selection, the modal gates, the owner window, and the command error boundary.
/// </summary>
internal sealed partial class RegeditContext
{
    /// <summary>Number of commands started through <see cref="StartCommand"/> that have not finished.</summary>
    private int _commandsRunning;

    /// <summary>The longest value name the registry accepts, in characters.</summary>
    public const int MaxValueNameLength = 16383;

    /// <summary>The two panes that Delete, Rename, and the Edit menu act on.</summary>
    public enum Pane
    {
        Tree,
        List,
    }

    /// <summary>
    /// List rows and scroll position to restore after a refresh. The rows are identified by raw value name (empty
    /// for the unnamed default value), so a literal (Default) and the default value are told apart. The rows are
    /// applied only when the value list of <paramref name="Key"/> arrives. Null for Computer.
    /// </summary>
    public sealed record PendingListView(IReadOnlyList<string> RawNames, double ListOffset, KeyLocation? Key);

    public RegeditContext(
        ClassicWindowShell shell,
        MessageCatalog messages,
        RegistryStore store,
        RegistryTreeSource treeSource,
        RegistryValueSource valueSource,
        FavoritesStore favorites,
        RegistryFinder finder,
        IReadOnlyList<RegistryPath>? findRoots)
    {
        Shell = shell;
        Messages = messages;
        Store = store;
        TreeSource = treeSource;
        ValueSource = valueSource;
        Favorites = favorites;
        Finder = finder;
        FindRoots = findRoots;
    }

    /// <summary>The classic shell that hosts the menu, the tree, the list, and the address bar.</summary>
    public ClassicWindowShell Shell { get; }

    public MessageCatalog Messages { get; }

    /// <summary>The write-capable store. Reads go through its Reader.</summary>
    public RegistryStore Store { get; }

    public RegistryValueSource ValueSource { get; }

    public FavoritesStore Favorites { get; }

    public RegistryFinder Finder { get; }

    public IReadOnlyList<RegistryPath>? FindRoots { get; }

    /// <summary>The in-memory view state. Updated by selection changes, not written to disk.</summary>
    public RegeditSettings Settings { get; } = new();

    public List<RemoteRegistryConnection> RemoteConnections { get; } = new();

    /// <summary>One write-capable store per connected remote computer. See <see cref="StoreFor"/>.</summary>
    private readonly Dictionary<RemoteRegistryConnection, RegistryStore> _remoteStores = new();

    public RegistryTreeSource TreeSource { get; set; }

    /// <summary>The owner window handle. Zero until the window attaches.</summary>
    public nint WindowHwnd { get; set; }

    public bool DialogOpen { get; set; }

    public bool FileDialogOpen { get; set; }

    /// <summary>
    /// True while a navigation writes the tree selection. Selection events raised then are not user
    /// navigation and do not advance the generation.
    /// </summary>
    public bool ApplyingNavigation { get; set; }

    public int NavigationGeneration { get; set; }

    public int ValueGeneration { get; set; }

    public CancellationTokenSource? ValueLoad { get; set; }

    /// <summary>
    /// The key the value list is bound to: the key of the rows shown, or of the rows being loaded. Every list command
    /// acts on this key and on the list rows, never on the live tree selection. Null for Computer and for a node
    /// without a key.
    /// </summary>
    public KeyLocation? ListKey { get; private set; }

    /// <summary>The pane that most recently had keyboard focus. Menu commands use it while the menu bar has focus.</summary>
    public Pane LastFocusedPane { get; set; } = Pane.Tree;

    /// <summary>Set by a keep-view refresh. The next value list to load restores these rows and this scroll.</summary>
    public PendingListView? PendingList { get; set; }

    /// <summary>The pane with keyboard focus, or the last pane that had it when neither pane has focus.</summary>
    public Pane FocusedPane()
    {
        if (IsFocusWithin(Shell.ListContent))
        {
            return Pane.List;
        }

        if (IsFocusWithin(Shell.TreeContent))
        {
            return Pane.Tree;
        }

        return LastFocusedPane;
    }

    /// <summary>Number of selected list rows, including the synthetic (Default) row. Delete acts on these.</summary>
    public int SelectedRowCount() => Shell.ListContent.SelectedRows.Count;

    /// <summary>Number of selected rows that have a registry value behind them.</summary>
    public int SelectedRealValueCount()
    {
        int count = 0;
        foreach (DetailsRow row in Shell.ListContent.SelectedRows)
        {
            if (!row.IsSynthetic)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// Raised on the UI thread when nothing is busy: no command, dialog, file dialog, or registry write runs.
    /// A .reg file forwarded by a second launch and a close request that came during a write wait for this event.
    /// </summary>
    public event EventHandler? BecameIdle;

    /// <summary>True while a command, a modal dialog, a file dialog, or a registry write is running.</summary>
    public bool IsBusy => WriteInProgress || DialogOpen || FileDialogOpen || _commandsRunning > 0;

    private void NotifyIfIdle()
    {
        if (!IsBusy)
        {
            BecameIdle?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Runs one command and reports its failure. Callers do not await the result: the command runs
    /// on the UI thread and its errors are shown as dialogs. A command started while a registry write
    /// runs is ignored, so no command races the write.
    /// </summary>
    public void StartCommand(Func<Task> command)
    {
        if (WriteInProgress)
        {
            Log.Info("Registry Editor ignored a command while a registry write was running.");
            return;
        }

        _ = RunCommandAsync(command);
    }

    /// <summary>
    /// Runs one registry engine call on the thread pool. The awaiting command resumes on the UI thread,
    /// so the result and any exception are applied there, in the same order as before.
    /// </summary>
    public Task RunRegistryAsync(Action operation, CancellationToken cancellationToken = default) =>
        Task.Run(operation, cancellationToken);

    public Task<T> RunRegistryAsync<T>(Func<T> operation, CancellationToken cancellationToken = default) =>
        Task.Run(operation, cancellationToken);

    /// <summary>Puts keyboard focus back in a pane after a dialog closes. The root view sets it.</summary>
    public Action<Pane>? RestorePaneFocus { get; set; }

    public async Task<bool> ShowDialogAsync(ModalDialogWindow dialog)
    {
        if (DialogOpen)
        {
            Log.Warn("Registry Editor ignored a dialog request because another modal is already open.");
            dialog.Close();
            return false;
        }

        if (WindowHwnd == 0)
        {
            Log.Warn("Registry Editor ignored a dialog request because the window handle is not attached.");
            dialog.Close();
            return false;
        }

        Pane focusBefore = FocusedPane();
        DialogOpen = true;
        try
        {
            return await dialog.ShowAsync(WindowHwnd);
        }
        catch (Exception ex)
        {
            Log.Warn("Registry Editor could not show a dialog: " + ex.Message);
            return false;
        }
        finally
        {
            DialogOpen = false;
            RestoreFocusAfterDialog(focusBefore);
            NotifyIfIdle();
        }
    }

    /// <summary>
    /// The owner is active again when the dialog has closed. The pane that had focus before the dialog gets
    /// keyboard focus back, so the next key goes to the tree or list rather than to nothing.
    /// </summary>
    private void RestoreFocusAfterDialog(Pane pane)
    {
        try
        {
            RestorePaneFocus?.Invoke(pane);
        }
        catch (Exception ex)
        {
            Log.Warn("Registry Editor could not restore focus after a dialog: " + ex.Message);
        }
    }

    public Task ShowMessageAsync(string message) =>
        ShowDialogAsync(ErrorDialog.ForMessage(Messages.Get("DialogErrorTitle"), message));

    /// <summary>Shows a validation message under the caption of the command that refused it.</summary>
    public Task ShowMessageAsync(string caption, string message) =>
        ShowDialogAsync(ErrorDialog.ForMessage(caption, message));

    public Task ShowErrorAsync(ErrorDialog dialog) => ShowDialogAsync(dialog);

    /// <summary>
    /// Shows the classic message for a failed registry operation. The action names what the command
    /// was doing. Without one, the engine operation name picks the action. The developer detail is
    /// logged here and not shown.
    /// </summary>
    public async Task ShowRegistryErrorAsync(
        RegistryOperationException ex,
        RegistryAction? action = null,
        string? subject = null)
    {
        Log.Warn(
            $"Registry Editor command failed: {ex.Operation} for {ex.Path.ToDisplayString()}, Win32 {ex.Win32Error}: {ex.Message}");

        RegistryAction resolved = action ?? MessageCatalog.ActionFor(ex.Operation);
        string name = subject ?? DefaultSubject(ex.Path);
        await ShowErrorAsync(Messages.ForRegistryError(resolved, ex, name).ToErrorDialog());

        if (ex.Win32Error == 2)
        {
            // The selected key disappeared under the view. Rebuild the tree so a stale node is
            // not left behind; RefreshTreeAsync falls back to Computer when the path is gone.
            string? current = Shell.TreeContent.SelectedNode?.RegistryPath;
            await RefreshTreeAsync(current);
        }
    }

    /// <summary>
    /// Shows the classic error for a key that cannot be opened for reading. The developer detail
    /// goes to the log only.
    /// </summary>
    public Task ShowUnreadableKeyAsync(RegistryPath path, RegistryOperationException ex) =>
        ShowUnreadableKeyAsync(path.ToDisplayString(), ex);

    /// <summary>
    /// Shows the classic "cannot open key" error for a key whose rows or children could not be read. The
    /// display path may carry a remote computer prefix. The Win32 text is the details line.
    /// </summary>
    public Task ShowUnreadableKeyAsync(string displayPath, RegistryOperationException ex)
    {
        Log.Warn(
            $"Registry Editor could not open '{displayPath}' for reading: Win32 {ex.Win32Error} ({ex.Message}).");
        return ShowErrorAsync(Messages.ForUnreadableKey(displayPath, ex.Win32Error).ToErrorDialog());
    }

    /// <summary>
    /// Shows the classic "cannot open key" error for a failure that has no Win32 code. The message has no
    /// details line. The developer detail goes to the log only.
    /// </summary>
    private Task ShowUnreadableKeyWithoutDetailAsync(string displayPath, Exception exception)
    {
        Log.Warn($"Registry Editor could not read '{displayPath}': {exception.GetType().Name} ({exception.Message}).");
        return ShowErrorAsync(Messages.ForUnreadableKey(displayPath, -1).ToErrorDialog());
    }

    /// <summary>
    /// Shows the classic "cannot open key" error when a tree expand fails with a registry error. Any
    /// Win32 failure of the enumeration is shown, not only access denied. Other exceptions are logged only.
    /// The tree has already collapsed the node, and the next expand retries.
    /// </summary>
    public Task ShowExpandFailedAsync(TreeNode node, Exception exception)
    {
        if (exception is RegistryOperationException ex && node.RegistryPath is { Length: > 0 } displayPath)
        {
            Log.Warn($"Registry Editor could not expand '{displayPath}': Win32 {ex.Win32Error} ({ex.Message}).");
            return ShowErrorAsync(Messages.ForUnreadableKey(displayPath, ex.Win32Error).ToErrorDialog());
        }

        Log.Warn($"Registry Editor could not expand '{node.Name}': {exception.Message}");
        return Task.CompletedTask;
    }

    /// <summary>
    /// Opens the key with the given reader and returns the failure, or null when it opens. A failed value
    /// enumeration after a good open comes back in the listing's Failure, so the values are read once.
    /// </summary>
    public RegistryOperationException? ProbeKeyForRead(RegistryPath path, RegistryReader? reader = null)
    {
        try
        {
            RegistryReader source = reader ?? Store.Reader;
            _ = source.GetKeyInfo(path);
            return null;
        }
        catch (RegistryOperationException ex)
        {
            return ex;
        }
    }

    /// <summary>The name a message names for a key: the leaf name, or the root name for a root.</summary>
    public static string DefaultSubject(RegistryPath path) =>
        path.Components.Count == 0 ? path.ToDisplayString() : path.Components[^1];

    public Task ShowAddressBarErrorAsync(string message, string attempted)
    {
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(attempted))
        {
            lines.Add(Messages.Get("AddressBarPathLine") + attempted);
            lines.Add(string.Empty);
        }

        lines.Add(message);
        return ShowErrorAsync(
            ErrorDialog.ForMessage(Messages.Get("DialogErrorTitle"), string.Join(Environment.NewLine, lines)));
    }

    /// <summary>True when the virtual Computer node is selected, the only selection that can export every root.</summary>
    public bool IsComputerSelected =>
        Shell.TreeContent.SelectedNode is { Parent: null } node &&
        string.Equals(node.Name, "Computer", StringComparison.OrdinalIgnoreCase);

    /// <summary>The local key of the selected tree node. False for a remote node, which has its own location.</summary>
    public bool TryGetSelectedKeyPath(out RegistryPath path)
    {
        path = null!;
        TreeNode? node = Shell.TreeContent.SelectedNode;
        if (node?.RegistryPath is not { Length: > 0 } displayPath ||
            !RegistryTreeSource.TryParseNodePath(displayPath, out RegistryPath? parsed) ||
            parsed is null)
        {
            return false;
        }

        path = parsed;
        return true;
    }

    /// <summary>
    /// The key of the selected tree node, local or remote. False for Computer and for a remote computer node,
    /// which have no key.
    /// </summary>
    public bool TryGetSelectedLocation(out KeyLocation location) =>
        TryGetLocationForNode(Shell.TreeContent.SelectedNode, out location);

    /// <summary>The key location of one tree node, local or remote. False for Computer and a remote computer node.</summary>
    public bool TryGetLocationForNode(TreeNode? node, out KeyLocation location)
    {
        location = null!;
        if (node?.RegistryPath is not { Length: > 0 } displayPath)
        {
            return false;
        }

        if (displayPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            if (!TryResolveRemoteNode(node, out RemoteRegistryConnection connection, out RegistryPath remotePath))
            {
                return false;
            }

            location = new KeyLocation(remotePath, StoreFor(connection), connection);
            return true;
        }

        if (!RegistryTreeSource.TryParseNodePath(displayPath, out RegistryPath? parsed) || parsed is null)
        {
            return false;
        }

        location = new KeyLocation(parsed, Store, null);
        return true;
    }

    /// <summary>
    /// The store for a connection. The local store for null. A remote store is created once per connection with
    /// the same write policy as the local store, and is dropped when the connection is disconnected.
    /// </summary>
    public RegistryStore StoreFor(RemoteRegistryConnection? connection)
    {
        if (connection is null)
        {
            return Store;
        }

        if (!_remoteStores.TryGetValue(connection, out RegistryStore? store))
        {
            store = connection.CreateStore(RegeditWritePolicy.CreatePolicy());
            _remoteStores[connection] = store;
        }

        return store;
    }

    /// <summary>Forgets the store of a connection that is being disconnected.</summary>
    public void ForgetRemoteStore(RemoteRegistryConnection connection) => _remoteStores.Remove(connection);

    /// <summary>Forgets every remote store. Called when the view unloads and every connection is disposed.</summary>
    public void ForgetAllRemoteStores() => _remoteStores.Clear();

    /// <summary>
    /// The registry value name behind a list row. False for the synthetic (Default) row, which has no value behind it.
    /// The name comes from the row itself, never from its display text.
    /// </summary>
    public bool TryGetRawValueName(DetailsRow row, out string rawName)
    {
        rawName = row.RawName;
        return !row.IsSynthetic;
    }

    /// <summary>True for a direct child of HKLM or HKU, the only keys that Load Hive and Unload Hive accept.</summary>
    public static bool IsHiveRootChild(RegistryPath path) =>
        path.Components.Count == 1 &&
        path.Root is RegistryRoot.LocalMachine or RegistryRoot.Users;

    /// <summary>
    /// The roots Load Hive accepts: HKEY_LOCAL_MACHINE and HKEY_USERS themselves. The hive loads
    /// under the root that is selected.
    /// </summary>
    public static bool IsLoadHiveRoot(RegistryPath path) =>
        path.IsRoot && path.Root is RegistryRoot.LocalMachine or RegistryRoot.Users;

    /// <summary>
    /// Hive roots that Windows loads at boot. They are not loaded by a user, so Unload Hive stays
    /// disabled for them. The list is the rule for "loaded hive root" in the parity plan (OQ-21).
    /// </summary>
    private static readonly HashSet<string> BootHiveNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "SAM",
        "SECURITY",
        "SOFTWARE",
        "SYSTEM",
        "HARDWARE",
        "COMPONENTS",
        ".DEFAULT",
        "S-1-5-18",
        "S-1-5-19",
        "S-1-5-20",
    };

    /// <summary>True for a user-loadable hive root: a direct child of HKLM or HKU that is not a boot hive.</summary>
    public static bool IsUnloadableHiveRoot(RegistryPath path) =>
        IsHiveRootChild(path) && !BootHiveNames.Contains(path.Components[0]);

    /// <summary>Refreshes the enabled state of every command that depends on the selection.</summary>
    public void UpdateCommandStates()
    {
        // A remote key takes the key and value commands and Print. Load Hive and Unload Hive stay local-only.
        bool hasKey = TryGetSelectedLocation(out KeyLocation location);
        RegistryPath key = hasKey ? location.Path : null!;
        bool localKey = hasKey && !location.IsRemote;
        bool mutableKey = hasKey && !key.IsRoot;
        IReadOnlyList<DetailsRow> rows = Shell.ListContent.SelectedRows;
        bool hasRows = rows.Count > 0;
        int realValues = SelectedRealValueCount();
        bool singleRow = rows.Count == 1;
        bool singleRealValue = singleRow && realValues == 1;

        // Delete and Rename act on the pane with focus. The list state applies only when the list is
        // the target, so a selected value does not enable Delete for a key that has focus.
        bool treeTarget = FocusedPane() == Pane.Tree;

        foreach (int id in new[] { 663, 664, 665, 674, 688, 676, 677 })
        {
            RegeditMenu.SetCommandEnabled(Shell.MenuBar, id, hasKey);
        }

        RegeditMenu.SetCommandEnabled(Shell.MenuBar, 913, treeTarget ? mutableKey : SelectedRowCount() > 0);
        // Export on Computer is the classic whole-registry export; every other key is a branch.
        RegeditMenu.SetCommandEnabled(Shell.MenuBar, 659, hasKey || IsComputerSelected);
        // Print is enabled at Computer, at a hive root, and at a key, local or remote (oracle regedit-print.json).
        RegeditMenu.SetCommandEnabled(Shell.MenuBar, 660, hasKey || IsComputerSelected);
        RegeditMenu.SetCommandEnabled(Shell.MenuBar, 679, singleRealValue);
        // Permissions and Unload Hive act on the key of the pane with focus. A value selected in the list
        // blocks them only when the list is the target.
        bool keyTarget = treeTarget || !hasRows;
        RegeditMenu.SetCommandEnabled(Shell.MenuBar, 678, hasKey && keyTarget);
        RegeditMenu.SetCommandEnabled(Shell.MenuBar, 675, hasKey);
        RegeditMenu.SetCommandEnabled(Shell.MenuBar, 680, localKey && IsLoadHiveRoot(key));
        RegeditMenu.SetCommandEnabled(
            Shell.MenuBar,
            681,
            localKey && keyTarget && IsUnloadableHiveRoot(key));
        RegeditMenu.SetCommandEnabled(Shell.MenuBar, 657, true);
        RegeditMenu.SetCommandEnabled(Shell.MenuBar, 768, RemoteConnections.Count > 0);
        RegeditMenu.SetCommandEnabled(Shell.MenuBar, 912, singleRow);
        RegeditMenu.SetCommandEnabled(Shell.MenuBar, 917, singleRealValue);
        RegeditMenu.SetValueCommandsVisible(Shell.MenuBar, hasRows);

        bool canRename = treeTarget || !hasRows ? mutableKey : singleRow && rows[0].Renameable;
        RegeditMenu.SetCommandEnabled(Shell.MenuBar, 914, canRename);
    }

    /// <summary>Returns focus to the selected tree node after a dialog. Focus errors are logged, not shown.</summary>
    public void FocusTreeAfterDialog()
    {
        try
        {
            Shell.TreeContent.FocusSelected();
        }
        catch (Exception ex)
        {
            Log.Warn("Registry Editor could not return focus to the tree: " + ex.Message);
        }
    }

    public bool IsFocusWithin(DependencyObject root)
    {
        try
        {
            object? focused = FocusManager.GetFocusedElement(Shell.XamlRoot);
            return focused is DependencyObject element && IsDescendantOf(element, root);
        }
        catch (Exception ex)
        {
            Log.Warn("Registry Editor could not read the focused element: " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Resolves a selected remote node to its connection and local-style registry path. Local
    /// nodes and the remote machine node fail, which keeps local commands disabled.
    /// </summary>
    private bool TryResolveRemoteNode(
        TreeNode node,
        out RemoteRegistryConnection connection,
        out RegistryPath path)
    {
        connection = null!;
        path = null!;

        if (node.RegistryPath is not { Length: > 0 } displayPath ||
            !RemoteRegistryTreeSource.TryParseDisplayPath(displayPath, out RegistryPath? parsed))
        {
            return false;
        }

        foreach (RemoteRegistryConnection candidate in RemoteConnections)
        {
            string prefix = RemoteRegistryTreeSource.DisplayPrefix(candidate.ComputerName);
            if (displayPath.StartsWith(prefix + "\\", StringComparison.OrdinalIgnoreCase))
            {
                connection = candidate;
                path = parsed;
                return true;
            }
        }

        return false;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index += 1)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T typed)
            {
                return typed;
            }

            T? nested = FindDescendant<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private async Task RunCommandAsync(Func<Task> command)
    {
        _commandsRunning += 1;
        try
        {
            await command();
        }
        catch (RegistryOperationException ex)
        {
            await ShowRegistryErrorAsync(ex);
        }
        catch (ArgumentException ex)
        {
            Log.Warn("Registry Editor command rejected an argument: " + ex.Message);
            await ShowErrorAsync(Messages.ForCommandFailure().ToErrorDialog());
        }
        catch (Exception ex)
        {
            Log.Exception("Registry Editor command failed.", ex);
            await ShowErrorAsync(Messages.ForCommandFailure().ToErrorDialog());
        }
        finally
        {
            _commandsRunning -= 1;
            NotifyIfIdle();
        }
    }

    private static bool IsDescendantOf(DependencyObject? element, DependencyObject ancestor)
    {
        while (element is not null)
        {
            if (ReferenceEquals(element, ancestor))
            {
                return true;
            }

            element = VisualTreeHelper.GetParent(element);
        }

        return false;
    }
}

