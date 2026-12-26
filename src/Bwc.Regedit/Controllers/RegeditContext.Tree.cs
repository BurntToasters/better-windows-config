using Bwc.Core;
using Bwc.Regedit.Registry;
using Bwc.Registry;
using Bwc.UI.Tree;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Regedit.Controllers;

/// <summary>The tree refresh: rebuilds the tree and brings back what was expanded, selected and in view.</summary>
internal sealed partial class RegeditContext
{
    /// <summary>Monotonic identity for tree refreshes; an older rebuild cannot replace a newer one.</summary>
    private int _treeRefreshGeneration;

    /// <summary>The change that the tree does not show yet: its rebuild runs, or another refresh took its place.</summary>
    private TreeChange? _treeChange;

    /// <summary>The key a change wants selected, and the navigation it started at.</summary>
    private sealed record TreeChange(string? SelectPath, int NavigationGeneration);

    /// <summary>
    /// Rebuilds the tree from the current sources, keeps every key that was expanded expanded, and
    /// selects the path, or Computer when it is gone. With <paramref name="keepView"/> (F5), the list
    /// selection and the scroll positions of the tree and the list are kept as well. With
    /// <paramref name="mutation"/>, a rebuild after a change (new key, delete, rename, import) always runs,
    /// even when the user navigated meanwhile, and it keeps the node the user chose selected.
    /// </summary>
    public async Task RefreshTreeAsync(string? selectDisplayPath, bool keepView = false, bool mutation = false)
    {
        if (mutation)
        {
            _treeChange = new TreeChange(selectDisplayPath, NavigationGeneration);
        }
        else if (_treeChange is { } change)
        {
            // This refresh takes the place of a change rebuild that has not ended, so it has to show that change too.
            mutation = true;
            if (change.NavigationGeneration == NavigationGeneration)
            {
                selectDisplayPath = change.SelectPath;
            }
        }

        int refreshGeneration = ++_treeRefreshGeneration;
        int navigationGeneration = NavigationGeneration;
        RemoteRegistryConnection[] connections = RemoteConnections.ToArray();
        IReadOnlyList<string> expanded = CollectExpandedPaths(ConnectedNodes(TreeSource.Computer, connections));
        double treeOffset = FindDescendant<ScrollViewer>(Shell.TreeContent)?.VerticalOffset ?? 0;
        double listOffset = FindDescendant<ScrollViewer>(Shell.ListContent)?.VerticalOffset ?? 0;
        string[] listRawNames = keepView
            ? Shell.ListContent.SelectedRows.Select(row => row.RawName).ToArray()
            : Array.Empty<string>();

#if BWC_E2E
        await WaitForInjectedDelayAsync("BWC_E2E_DELAY_TREE_REFRESH_MS");
#endif

        var source = new RegistryTreeSource(Store.Reader, connections);
        foreach (string path in expanded)
        {
            if (!IsCurrentTreeRefresh(refreshGeneration, navigationGeneration, connections, mutation))
            {
                return;
            }

            // A key that cannot be read again stays collapsed; the rest of the tree still rebuilds.
            try
            {
                TreeNode? node = await ResolveNodeAsync(source.Computer, path, expandAncestors: false);
                if (node is { HasChildren: true })
                {
                    _ = await node.LoadChildrenAsync(CancellationToken.None);
                    node.IsExpanded = true;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warn($"Registry Editor could not keep '{path}' expanded: {ex.Message}");
            }
        }

        // A change rebuild that the user overtook selects the node the user chose meanwhile. The loop runs again
        // when the user navigates while the path resolves, so the node selected last stays selected.
        TreeNode? target = null;
        int resolvedAt;
        do
        {
            resolvedAt = NavigationGeneration;
            string? selectPath = mutation && navigationGeneration != resolvedAt
                ? Shell.TreeContent.SelectedNode?.RegistryPath ?? "Computer"
                : selectDisplayPath;
            target = null;
            if (!string.IsNullOrWhiteSpace(selectPath))
            {
                try
                {
                    target = await ResolveNodeAsync(source.Computer, selectPath, expandAncestors: true);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Warn($"Registry Editor could not select '{selectPath}': {ex.Message}");
                }
            }
        }
        while (mutation && resolvedAt != NavigationGeneration && refreshGeneration == _treeRefreshGeneration);

        if (!IsCurrentTreeRefresh(refreshGeneration, navigationGeneration, connections, mutation))
        {
            return;
        }

        TreeNode selected = target ?? source.Computer;
        TreeSource = source;
        _treeChange = null;

        // The saved rows and scroll positions belong to the key that was selected at the start.
        keepView &= navigationGeneration == NavigationGeneration;
        if (keepView)
        {
            // Set before the selection, because the selection starts the value load that applies it. The key
            // is the one the selection loads, so the rows are never applied to another key.
            KeyLocation? key = TryGetLocationForNode(selected, out KeyLocation location) ? location : null;
            PendingList = new PendingListView(listRawNames, listOffset, key);
        }

        Shell.TreeContent.SetRoots(source.Roots);
        Shell.TreeContent.SelectNode(selected);
        if (keepView)
        {
            RestoreScrollOffset(Shell.TreeContent, treeOffset);
        }

        UpdateCommandStates();
    }

    /// <summary>
    /// True while no newer refresh has started and the remote connections are unchanged. A refresh that
    /// is not a change rebuild (F5) also stops when the user navigates, so the navigation wins.
    /// </summary>
    private bool IsCurrentTreeRefresh(
        int refreshGeneration,
        int navigationGeneration,
        IReadOnlyList<RemoteRegistryConnection> connections,
        bool mutation) =>
        refreshGeneration == _treeRefreshGeneration &&
        (mutation || navigationGeneration == NavigationGeneration) &&
        RemoteConnections.SequenceEqual(connections);

    /// <summary>Refreshes the tree and the value list for F5, keeping the view. See <see cref="RefreshTreeAsync"/>.</summary>
    public Task RefreshViewAsync() =>
        RefreshTreeAsync(Shell.TreeContent.SelectedNode?.RegistryPath, keepView: true);

    /// <summary>The nodes under Computer without those of a remote computer that is no longer connected.</summary>
    private static IEnumerable<TreeNode> ConnectedNodes(
        TreeNode computer,
        IReadOnlyList<RemoteRegistryConnection> connections) =>
        computer.Children.Where(node =>
            !node.Name.StartsWith(@"\\", StringComparison.Ordinal) ||
            connections.Any(connection =>
                RemoteRegistryTreeSource.DisplayPrefix(connection.ComputerName) == node.Name));

    /// <summary>The display paths of every expanded key, parents before children.</summary>
    private static List<string> CollectExpandedPaths(IEnumerable<TreeNode> nodes)
    {
        var paths = new List<string>();
        CollectExpandedPaths(nodes, paths);
        return paths;
    }

    private static void CollectExpandedPaths(IEnumerable<TreeNode> nodes, List<string> paths)
    {
        foreach (TreeNode node in nodes)
        {
            if (node.IsExpanded && node.RegistryPath is { Length: > 0 } path)
            {
                paths.Add(path);
            }

            CollectExpandedPaths(node.Children, paths);
        }
    }

    /// <summary>
    /// Finds the node for a display path by walking the names from Computer. Each level is loaded on the
    /// way down, so the walk works for local and remote paths alike. Null when a name is missing. With
    /// <paramref name="expandAncestors"/>, every node on the way is expanded, so the result is visible.
    /// </summary>
    private static async Task<TreeNode?> ResolveNodeAsync(TreeNode computer, string displayPath, bool expandAncestors)
    {
        TreeNode current = computer;
        foreach (string name in SplitDisplayPath(displayPath))
        {
            _ = await current.LoadChildrenAsync(CancellationToken.None);
            TreeNode? next = RegistryTreeSource.FindChild(current, name);
            if (next is null)
            {
                Log.Warn($"Registry Editor tree walk found no '{name}' on the way to '{displayPath}'.");
                return null;
            }

            if (expandAncestors)
            {
                current.IsExpanded = true;
            }

            current = next;
        }

        return current;
    }

    /// <summary>
    /// Splits a tree display path into node names below Computer. A local path is
    /// <c>Computer\HKEY...\name</c>. A remote path is <c>\\COMPUTER\HKEY...\name</c>, and its first name
    /// is the remote computer node.
    /// </summary>
    private static List<string> SplitDisplayPath(string displayPath)
    {
        var names = new List<string>();

        // Names are not trimmed: a key may end in spaces, and the walk must match it exactly.
        string rest = displayPath;
        if (rest.StartsWith(@"\\", StringComparison.Ordinal))
        {
            int separator = rest.IndexOf('\\', 2);
            if (separator < 0)
            {
                names.Add(rest);
                return names;
            }

            names.Add(rest[..separator]);
            rest = rest[(separator + 1)..];
        }
        else if (string.Equals(rest, "Computer", StringComparison.OrdinalIgnoreCase))
        {
            return names;
        }
        else if (rest.StartsWith("Computer\\", StringComparison.OrdinalIgnoreCase))
        {
            rest = rest["Computer\\".Length..];
        }

        names.AddRange(rest.Split('\\', StringSplitOptions.RemoveEmptyEntries));
        return names;
    }

    /// <summary>
    /// Sets the vertical scroll offset of the scroll viewer inside a pane. The offset is applied on a
    /// later dispatcher turn, after the pane has measured its new rows, so a long list is not clamped
    /// to the old height.
    /// </summary>
    private void RestoreScrollOffset(UIElement pane, double offset)
    {
        _ = Shell.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            ScrollViewer? viewer = FindDescendant<ScrollViewer>(pane);
            _ = viewer?.ChangeView(null, offset, null, disableAnimation: true);
        });
    }
}
