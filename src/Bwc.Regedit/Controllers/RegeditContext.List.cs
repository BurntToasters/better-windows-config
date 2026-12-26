using Bwc.Core;
using Bwc.Regedit.Registry;
using Bwc.Registry;
using Bwc.UI.List;
using Bwc.UI.Tree;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Regedit.Controllers;

/// <summary>The value list: the key it shows, and the loads that fill it.</summary>
internal sealed partial class RegeditContext
{
    /// <summary>The listing of a key that cannot be read: no rows.</summary>
    private static readonly RegistryValueListing EmptyListing = new(Array.Empty<DetailsRow>());

    /// <summary>
    /// Binds the list to the key of a tree node that was selected. A different key first commits a rename in progress
    /// to the key it started in, then drops every load still running and clears the rows, so no command can act on
    /// rows of another key. The same key keeps its rows until its load replaces them.
    /// </summary>
    public void BindList(KeyLocation? key)
    {
        if (SameKey(ListKey, key))
        {
            return;
        }

        Shell.ListContent.CommitPendingRename();
        ValueLoad?.Cancel();
        ValueLoad = null;
        ValueGeneration++;
        ListKey = key;
        Shell.ListContent.SetRows(Array.Empty<DetailsRow>());
    }

    /// <summary>The key of the bound list and its store. False when no key is bound.</summary>
    public bool TryGetListKey(out RegistryPath path, out RegistryStore store)
    {
        if (ListKey is { } location)
        {
            path = location.Path;
            store = location.Store;
            return true;
        }

        path = null!;
        store = null!;
        return false;
    }

    /// <summary>
    /// True when the list is bound to this key on this store. A remote store is one object per connection,
    /// and the local store is one object, so the store identifies the computer.
    /// </summary>
    public bool IsListBoundTo(RegistryPath key, RegistryStore store) =>
        ListKey is { } bound &&
        ReferenceEquals(bound.Store, store) &&
        RegistryNameComparer.Instance.Equals(bound.Path.ToDisplayString(), key.ToDisplayString());

    /// <summary>
    /// Refreshes the list after a write to <paramref name="key"/>. The list reloads only while it is still bound
    /// to that key. A rename committed after the tree moved on writes to a key that is no longer shown.
    /// </summary>
    public Task RefreshWrittenValuesAsync(
        RegistryPath key,
        RegistryStore store,
        string? selectRawName,
        bool takeFocus = true) =>
        IsListBoundTo(key, store) ? RefreshValuesAsync(selectRawName, takeFocus) : Task.CompletedTask;

    /// <summary>True when two locations name the same key on one computer. Two null locations are the same.</summary>
    public static bool SameKey(KeyLocation? a, KeyLocation? b)
    {
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        return ReferenceEquals(a.Connection, b.Connection) &&
            RegistryNameComparer.Instance.Equals(a.Path.ToDisplayString(), b.Path.ToDisplayString());
    }

    /// <summary>
    /// Reloads the list rows of the bound key. Stale results are dropped by generation. selectRawName is the raw
    /// value name to select (empty for the unnamed default value), or null to select nothing. With takeFocus false the
    /// selected row takes keyboard focus only when the list already has it.
    /// </summary>
    public async Task RefreshValuesAsync(string? selectRawName, bool takeFocus = true)
    {
        ValueLoad?.Cancel();
        ValueLoad = null;
        int generation = ++ValueGeneration;

        if (ListKey is not { } location)
        {
            Shell.ListContent.SetRows(Array.Empty<DetailsRow>());
            UpdateCommandStates();
            return;
        }

        RegistryPath path = location.Path;
        RegistryValueSource source = location.IsRemote ? new RegistryValueSource(location.Reader) : ValueSource;
        RegistryValueListing listing = EmptyListing;
        RegistryOperationException? unreadable = null;
        Exception? failure = null;
        try
        {
            unreadable = await RunRegistryAsync(() => ProbeKeyForRead(path, location.Reader));
            if (unreadable is null)
            {
                listing = await source.ReadAsync(path, CancellationToken.None);
                unreadable = listing.Failure;
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        if (generation != ValueGeneration)
        {
            return;
        }

        IReadOnlyList<DetailsRow> rows = listing.Rows;
        Shell.ListContent.SetRows(rows);
        UpdateCommandStates();

        if (unreadable is not null)
        {
            await ShowUnreadableKeyAsync(location.DisplayPath, unreadable);
            return;
        }

        if (failure is not null)
        {
            await ShowUnreadableKeyWithoutDetailAsync(location.DisplayPath, failure);
            return;
        }

        if (selectRawName is not null)
        {
            SelectListRows(rows, new[] { selectRawName }, takeFocus);
        }
    }

    /// <summary>
    /// Loads the list rows for a tree node on the thread pool. Stale results are dropped by generation. selectRawName
    /// is the raw value name to select once the rows are applied, or null.
    /// </summary>
    public async Task LoadValuesAsync(TreeNode node, string? selectRawName = null)
    {
        ValueLoad?.Cancel();
        var tokenSource = new CancellationTokenSource();
        ValueLoad = tokenSource;
        int generation = ++ValueGeneration;
        KeyLocation? loadedFrom = TryGetLocationForNode(node, out KeyLocation nodeLocation) ? nodeLocation : null;
        RegistryValueListing listing = EmptyListing;
        string? unreadablePath = null;
        RegistryOperationException? unreadable = null;
        Exception? failure = null;

        try
        {
            if (node.RegistryPath is not { Length: > 0 } displayPath)
            {
                // Computer is virtual and has no registry values.
            }
            else if (TryResolveRemoteNode(node, out RemoteRegistryConnection? remote, out RegistryPath? remotePath))
            {
                // A remote hive root lists its values like a local root. The remote computer node has no
                // values of its own, so it is handled above by the Computer and remote-computer checks. The probe
                // uses the connection's reader, and a failed enumeration comes back in the listing's Failure.
                RegistryPath remoteKey = remotePath;
                RegistryReader reader = remote.CreateReader();
                unreadablePath = displayPath;
                unreadable = await RunRegistryAsync(() => ProbeKeyForRead(remoteKey, reader), tokenSource.Token);
                if (unreadable is null)
                {
                    listing = await new RegistryValueSource(reader).ReadAsync(remoteKey, tokenSource.Token);
                    unreadable = listing.Failure;
                }
            }
            else if (RegistryTreeSource.TryParseNodePath(displayPath, out RegistryPath? parsed) && parsed is not null)
            {
                // A key that cannot be opened or enumerated shows the classic error and an empty list. The probe
                // catches a failed open; a failed enumeration comes back in the listing's Failure.
                unreadablePath = parsed.ToDisplayString();
                unreadable = await RunRegistryAsync(() => ProbeKeyForRead(parsed), tokenSource.Token);
                if (unreadable is null)
                {
                    listing = await ValueSource.ReadAsync(parsed, tokenSource.Token);
                    unreadable = listing.Failure;
                }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            if (ReferenceEquals(ValueLoad, tokenSource))
            {
                ValueLoad = null;
            }

            tokenSource.Dispose();
        }

        if (generation != ValueGeneration)
        {
            return;
        }

        Shell.DispatcherQueue.TryEnqueue(() =>
        {
            if (generation == ValueGeneration)
            {
                PendingListView? pending = PendingList;
                PendingList = null;
                ListKey = loadedFrom;
                Shell.ListContent.SetRows(listing.Rows);
                if (unreadablePath is not null && unreadable is not null)
                {
                    ShowUnreadableKeyAsync(unreadablePath, unreadable).Forget("unreadable key message");
                    return;
                }

                if (failure is not null)
                {
                    ShowUnreadableKeyWithoutDetailAsync(unreadablePath ?? node.Name, failure).Forget("unreadable key message without detail");
                    return;
                }

                // The rows belong to one key. A load of any other key drops them.
                if (pending is not null && SameKey(pending.Key, loadedFrom))
                {
                    SelectListRows(listing.Rows, pending.RawNames);
                    RestoreScrollOffset(Shell.ListContent, pending.ListOffset);
                }
                else if (selectRawName is not null)
                {
                    SelectListRow(listing.Rows, selectRawName);
                }
            }
        });
    }

    /// <summary>Selects the tree node and makes it the current path. Focus is left to the caller.</summary>
    public void ApplyNavigation(TreeNode node)
    {
        ApplyingNavigation = true;
        try
        {
            Shell.TreeContent.SetRoots(TreeSource.Roots);
            Shell.TreeContent.SelectNode(node);
            Shell.CurrentPath = node.RegistryPath ?? "Computer";
        }
        finally
        {
            ApplyingNavigation = false;
        }

        Shell.TreeContent.FocusSelected();
    }

    /// <summary>
    /// Selects the row with this raw value name through the row peer. The list control has no public select
    /// API, and the row peer's SelectionItem pattern is the supported path from another control.
    /// </summary>
    private void SelectListRow(IReadOnlyList<DetailsRow> rows, string rawName) =>
        SelectListRows(rows, new[] { rawName });

    /// <summary>
    /// Selects the rows with these raw value names, in the order given. The first row is selected alone and the rest
    /// are added to the selection. Names that are no longer in the list are skipped.
    /// </summary>
    private void SelectListRows(IReadOnlyList<DetailsRow> rows, IReadOnlyList<string> rawNames, bool takeFocus = true)
    {
        // The list shows its rows sorted, so a row is found at its displayed position, not its position in the listing.
        var indices = new List<int>();
        var names = new Dictionary<int, string>();
        foreach (string rawName in rawNames)
        {
            foreach (DetailsRow row in rows)
            {
                if (string.Equals(row.RawName, rawName, StringComparison.Ordinal))
                {
                    int displayed = Shell.ListContent.DisplayIndexOf(row);
                    if (displayed >= 0 && !indices.Contains(displayed))
                    {
                        indices.Add(displayed);
                        names[displayed] = row.Name;
                    }

                    break;
                }
            }
        }

        if (indices.Count == 0)
        {
            return;
        }

        _ = Shell.DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                ItemsRepeater? repeater = FindDescendant<ItemsRepeater>(Shell.ListContent);
                if (repeater is null)
                {
                    return;
                }

                // Select also focuses the list. AddToSelection does not, and the new rows start with no selection.
                bool focusList = takeFocus || IsFocusWithin(Shell.ListContent);
                for (var position = 0; position < indices.Count; position += 1)
                {
                    int index = indices[position];
                    UIElement element = repeater.GetOrCreateElement(index);
                    if (element is not FrameworkElement frameworkElement)
                    {
                        continue;
                    }

                    AutomationPeer? peer = FrameworkElementAutomationPeer.CreatePeerForElement(frameworkElement);
                    if (peer is not null &&
                        string.Equals(peer.GetName(), names[index], StringComparison.Ordinal) &&
                        peer.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider provider)
                    {
                        if (position == 0 && focusList)
                        {
                            provider.Select();
                        }
                        else
                        {
                            provider.AddToSelection();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Registry Editor could not select the refreshed rows: {ex.Message}");
            }
        });
    }
}
