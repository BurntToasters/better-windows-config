#if BWC_E2E
using System.Globalization;
#endif

namespace Bwc.UI.Tree;

/// <summary>Expand and collapse: child loads, the rows they add in chunks, and what cancels them.</summary>
public sealed partial class DenseTree
{
    internal void ExpandFromAutomation(TreeNode node)
    {
        _ = ExpandNodeAsync(node);
    }

    /// <summary>Expands the selected node when it has children and is collapsed.</summary>
    public void ExpandSelected()
    {
        if (SelectedNode is { HasChildren: true, IsExpanded: false } node)
        {
            _ = ExpandNodeAsync(node);
        }
    }

    /// <summary>Collapses the selected node when it is expanded. The selection stays on that node.</summary>
    public void CollapseSelected()
    {
        if (SelectedNode is { IsExpanded: true } node)
        {
            CollapseNode(node);
        }
    }

    private void ToggleNode(TreeNode node)
    {
        if (node.IsExpanded)
        {
            CollapseNode(node);
        }
        else
        {
            _ = ExpandNodeAsync(node);
        }
    }

    /// <summary>
    /// Expands the selected node and every descendant that has children (numpad *). Each level is
    /// expanded in order through the normal chunked path, so a large subtree never blocks the UI
    /// thread. The walk stops when the root is collapsed while it runs or a child load fails.
    /// </summary>
    public async Task ExpandSubtreeSelectedAsync()
    {
        if (SelectedNode is not { HasChildren: true } root)
        {
            return;
        }

        var pending = new Stack<TreeNode>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (!ReferenceEquals(node, root) && !root.IsExpanded)
            {
                // The user collapsed the root while the walk ran. Hidden nodes are not loaded.
                break;
            }

            if (!node.HasChildren)
            {
                continue;
            }

            if (!node.IsExpanded)
            {
                await ExpandNodeAsync(node);
            }

            if (!node.IsExpanded)
            {
                // A failed or cancelled load, or the node was collapsed by the user.
                continue;
            }

            for (var i = node.Children.Count - 1; i >= 0; i--)
            {
                pending.Push(node.Children[i]);
            }
        }
    }

    internal void CollapseNode(TreeNode node)
    {
        if (!node.IsExpanded)
        {
            return;
        }

        if (_expandTokens.TryGetValue(node, out var token))
        {
            token.Cancel();
        }

        node.IsExpanded = false;
        RefreshRealizedExpansion();

        var index = _rows.IndexOfNode(node);
        if (index < 0)
        {
            UpdateHelpText();
            return;
        }

        var end = index + 1;
        while (end < _rows.Count && _rows[end].Depth > node.Depth)
        {
            end++;
        }

        // A rename box over a row that is about to be removed has no row to sit on, so it ends first.
        if (_rename.Item is { } renamed && IsDescendantOf(renamed, node))
        {
            _rename.Close();
        }

        bool selectionInside = SelectedNode is { } selected && IsDescendantOf(selected, node);
        if (end > index + 1)
        {
            _rows.RemoveRangeNotify(index + 1, end - index - 1);
        }

        if (selectionInside)
        {
            SelectNode(node, scroll: false);
        }

        UpdateHelpText();
    }

    private async Task ExpandNodeAsync(TreeNode node)
    {
        if (!node.HasChildren || node.IsExpanded)
        {
            return;
        }

        if (_expandTokens.TryGetValue(node, out var previous))
        {
            previous.Cancel();
        }

        var tokenSource = new CancellationTokenSource();
        _expandTokens[node] = tokenSource;
        node.IsExpanded = true;
        RefreshRealizedExpansion();

        try
        {
            if (node.Children.Count == 0)
            {
                await node.LoadChildrenAsync(tokenSource.Token);
            }

            if (tokenSource.IsCancellationRequested || !node.IsExpanded)
            {
                return;
            }

            var visible = new List<TreeNode>();
            CollectVisible(node, visible);
            if (visible.Count == 0)
            {
                // The last child was deleted after the chevron was drawn. An open node without rows would keep it.
                node.HasChildren = false;
                node.IsExpanded = false;
                RefreshRealizedExpansion();
                return;
            }

            for (var offset = 0; offset < visible.Count; offset += ExpandChunkSize)
            {
                tokenSource.Token.ThrowIfCancellationRequested();
                if (!node.IsExpanded)
                {
                    return;
                }

                var count = Math.Min(ExpandChunkSize, visible.Count - offset);
                var chunk = new List<TreeNode>(count);
                for (var i = offset; i < offset + count; i++)
                {
                    TreeNode candidate = visible[i];
                    if (_rows.IndexOfNode(candidate) < 0 && IsVisibleInExpandedSubtree(node, candidate))
                    {
                        chunk.Add(candidate);
                    }
                }

                if (chunk.Count > 0)
                {
                    var insertIndex = FindChunkInsertionIndex(node, visible, offset + count);
                    if (insertIndex < 0)
                    {
                        return;
                    }

                    _rows.InsertRangeNotify(insertIndex, chunk);
                    UpdateHelpText();
                }

                if (offset + count < visible.Count)
                {
                    await YieldToDispatcherAsync();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Collapse cancelled the remaining chunks. The rows already inserted are removed by
            // CollapseNode; nothing here may reinsert them.
        }
        catch (Exception ex)
        {
            // A cancelled load can also fail (the registry changed under it). Only a live expand is
            // a failure the user should see.
            if (!tokenSource.IsCancellationRequested)
            {
                FailExpand(node, ex);
            }
        }
        finally
        {
            if (_expandTokens.TryGetValue(node, out var current) && ReferenceEquals(current, tokenSource))
            {
                _expandTokens.Remove(node);
            }

            tokenSource.Dispose();
        }
    }

    /// <summary>
    /// Collapses a node whose expand failed and removes any rows it managed to insert, so the node
    /// never stays expanded with no children. The retry is the next expand, because the node keeps
    /// HasChildren and its children stay unloaded.
    /// </summary>
    private void FailExpand(TreeNode node, Exception exception)
    {
        if (node.IsExpanded)
        {
            CollapseNode(node);
        }

        ExpandFailed?.Invoke(this, new TreeNodeErrorEventArgs(node, exception));
    }

    private async Task YieldToDispatcherAsync()
    {
#if BWC_E2E
        int delayMilliseconds = E2ETreeExpandChunkDelayMilliseconds();
        if (delayMilliseconds > 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(delayMilliseconds)).ConfigureAwait(true);
            return;
        }
#endif
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.TryEnqueue(() => completion.TrySetResult(true)))
        {
            completion.TrySetResult(true);
        }

        await completion.Task.ConfigureAwait(true);
    }

#if BWC_E2E
    private static int E2ETreeExpandChunkDelayMilliseconds()
    {
        return int.TryParse(
            Environment.GetEnvironmentVariable(E2ETreeExpandChunkDelayVariable),
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out int delayMilliseconds)
            ? Math.Clamp(delayMilliseconds, 0, 2000)
            : 0;
    }
#endif

    private int FindChunkInsertionIndex(TreeNode node, IReadOnlyList<TreeNode> visible, int nextOffset)
    {
        for (var i = nextOffset; i < visible.Count; i++)
        {
            TreeNode candidate = visible[i];
            if (!IsVisibleInExpandedSubtree(node, candidate))
            {
                continue;
            }

            int candidateIndex = _rows.IndexOfNode(candidate);
            if (candidateIndex >= 0)
            {
                return candidateIndex;
            }
        }

        int nodeIndex = _rows.IndexOfNode(node);
        if (nodeIndex < 0)
        {
            return -1;
        }

        int end = nodeIndex + 1;
        while (end < _rows.Count && _rows[end].Depth > node.Depth)
        {
            end++;
        }

        return end;
    }

    private static bool IsVisibleInExpandedSubtree(TreeNode ancestor, TreeNode candidate)
    {
        if (!ancestor.IsExpanded)
        {
            return false;
        }

        TreeNode? current = candidate;
        while (!ReferenceEquals(current, ancestor))
        {
            TreeNode? parent = current?.Parent;
            if (parent is null || !parent.IsExpanded)
            {
                return false;
            }

            current = parent;
        }

        return true;
    }

    private static void CollectVisible(TreeNode node, List<TreeNode> destination)
    {
        foreach (var child in node.Children)
        {
            destination.Add(child);
            if (child.IsExpanded)
            {
                CollectVisible(child, destination);
            }
        }
    }

    private static bool IsDescendantOf(TreeNode candidate, TreeNode ancestor)
    {
        for (var parent = candidate.Parent; parent is not null; parent = parent.Parent)
        {
            if (ReferenceEquals(parent, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    private void RefreshRealizedExpansion()
    {
        foreach (var row in _realized)
        {
            row.RefreshExpansion();
        }
    }

    /// <summary>
    /// Stops every expand that still runs. A node that has no children yet is collapsed again, or it would show an open
    /// chevron with nothing below it, and Right would not load it.
    /// </summary>
    private void CancelAllPendingExpands()
    {
        foreach ((TreeNode node, CancellationTokenSource token) in _expandTokens.ToArray())
        {
            token.Cancel();
            if (node.Children.Count == 0)
            {
                node.IsExpanded = false;
            }
        }

        RefreshRealizedExpansion();
    }
}
