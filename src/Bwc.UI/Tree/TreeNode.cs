using Bwc.UI.Icons;

namespace Bwc.UI.Tree;

/// <summary>
/// A replaceable source of child nodes, so <see cref="DenseTree"/> does not know where the nodes come from.
/// </summary>
public interface ITreeNodeSource
{
    Task<IReadOnlyList<TreeNode>> LoadChildrenAsync(TreeNode node, CancellationToken cancellationToken);
}

/// <summary>Delegate form of <see cref="ITreeNodeSource"/> for small hand-built trees.</summary>
public delegate Task<IReadOnlyList<TreeNode>> TreeNodeLoader(TreeNode node, CancellationToken cancellationToken);

/// <summary>
/// One registry-shaped tree node. Children are loaded on first expand and cached. A node that is
/// expanded before its children are loaded (for example the Computer root) can also have children
/// added directly.
/// </summary>
public sealed class TreeNode
{
    private readonly List<TreeNode> _children = new();
    private bool _childrenLoaded;

    public TreeNode(
        string name,
        string? registryPath = null,
        bool hasChildren = false,
        TreeNodeLoader? loader = null,
        ITreeNodeSource? source = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        Name = name;
        RegistryPath = registryPath;
        HasChildren = hasChildren;
        Loader = loader ?? (source is null ? null : source.LoadChildrenAsync);
#if BWC_E2E
        // E2E only: the tree test needs nodes below an ordinary key that cannot be renamed, so it names some.
        CanRename = !E2ENoRenameNames.Contains(name);
#endif
    }

#if BWC_E2E
    /// <summary>E2E only: semicolon list of node names that start with CanRename false.</summary>
    internal const string E2ENoRenameVariable = "BWC_E2E_TREE_NO_RENAME_NAMES";

    private static readonly HashSet<string> E2ENoRenameNames = new(
        (Environment.GetEnvironmentVariable(E2ENoRenameVariable) ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>E2E only: semicolon list of name=milliseconds. The child load of a node with that name waits first.</summary>
    internal const string E2ESlowLoadVariable = "BWC_E2E_TREE_SLOW_LOAD_NAMES";

    private static readonly Dictionary<string, int> E2ESlowLoads = ParseE2ESlowLoads();

    private static Dictionary<string, int> ParseE2ESlowLoads()
    {
        var delays = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string entry in (Environment.GetEnvironmentVariable(E2ESlowLoadVariable) ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int separator = entry.LastIndexOf('=');
            if (separator > 0 && int.TryParse(entry[(separator + 1)..], out int milliseconds))
            {
                delays[entry[..separator]] = Math.Clamp(milliseconds, 0, 30_000);
            }
        }

        return delays;
    }
#endif

    /// <summary>
    /// The icon to draw for this node, or null for the classic default (the computer icon for a root,
    /// the closed folder for every other node). The reference is resolved to an image at the row's DPI.
    /// </summary>
    public IconReference? Icon { get; set; }

    /// <summary>The tool's own model for this node. <see cref="DenseTree"/> never reads it.</summary>
    public object? Tag { get; set; }

    /// <summary>
    /// False when the node must not start an in-place rename: neither F2, <see cref="DenseTree.BeginRenameSelected"/>
    /// nor the slow second click opens the rename box for it. True by default.
    /// </summary>
    public bool CanRename { get; set; } = true;

    /// <summary>Display name. Registry key names are case-insensitive; the spelling here is preserved.</summary>
    public string Name { get; set; }

    /// <summary>The registry path when this node came from a registry source, otherwise null.</summary>
    public string? RegistryPath { get; set; }

    /// <summary>Zero for a root node. Children are one deeper than their parent.</summary>
    public int Depth { get; internal set; }

    /// <summary>True when the node can show children. It may be true before children are loaded.</summary>
    public bool HasChildren { get; set; }

    /// <summary>True while the node is showing its children in the flattened list.</summary>
    public bool IsExpanded { get; set; }

    /// <summary>The parent node, or null for a root.</summary>
    public TreeNode? Parent { get; private set; }

    /// <summary>The loaded children. Empty until <see cref="LoadChildrenAsync"/> completes.</summary>
    public IReadOnlyList<TreeNode> Children => _children;

    /// <summary>
    /// The place of the node among the children of its parent, or among the roots. It is kept here because a search in the
    /// parent for each row on screen is slow in a key with thousands of children.
    /// </summary>
    internal int SiblingIndex { get; set; }

    /// <summary>
    /// The optional lazy loader. It is called for the first expand, and again when <see cref="ReadMissingChildAsync"/>
    /// looks for a name the loaded children do not have.
    /// </summary>
    public TreeNodeLoader? Loader { get; }

    /// <summary>Adds a child, assigns its parent, and fixes its depth.</summary>
    public TreeNode AddChild(TreeNode child)
    {
        ArgumentNullException.ThrowIfNull(child);
        child.RebaseDepth(Depth + 1, this);
        child.SiblingIndex = _children.Count;
        _children.Add(child);
        HasChildren = true;
        return child;
    }

    /// <summary>Reassigns parent links and depths for a subtree that is being attached to the visible tree.</summary>
    internal void RebaseDepth(int depth, TreeNode? parent)
    {
        Parent = parent;
        Depth = depth;
        foreach (var child in _children)
        {
            child.RebaseDepth(depth + 1, this);
        }
    }

    /// <summary>Adds every child in order.</summary>
    public void AddChildren(IEnumerable<TreeNode> children)
    {
        ArgumentNullException.ThrowIfNull(children);
        foreach (var child in children)
        {
            AddChild(child);
        }
    }

    /// <summary>
    /// Returns the children, invoking the loader at most once. Cancellation is passed through so a
    /// collapse during loading does not leave a late result installed.
    /// </summary>
    public async Task<IReadOnlyList<TreeNode>> LoadChildrenAsync(CancellationToken cancellationToken)
    {
        if (_childrenLoaded || _children.Count > 0)
        {
            _childrenLoaded = true;
            return _children;
        }

        if (Loader is null)
        {
            _childrenLoaded = true;
            return _children;
        }

        IReadOnlyList<TreeNode> loaded = await ReadChildrenAsync(Loader, cancellationToken).ConfigureAwait(true);
        if (_children.Count == 0)
        {
            AddChildren(loaded);
        }

        _childrenLoaded = true;
        return _children;
    }

    /// <summary>
    /// Finds a child by name, ignoring case. When the loaded children do not have the name, the children are read again
    /// once, because another program can have made the key after the first read. New children join the loaded ones where the
    /// loader puts them. A loaded node stays the same object and is never removed, so expanded branches, the selection and
    /// the visible rows stay valid; the rows of new children show after the next expand or
    /// <see cref="DenseTree.SetRoots"/>. Null when there is no such child. A failed or cancelled read changes nothing.
    /// </summary>
    public async Task<TreeNode?> ReadMissingChildAsync(string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (FindChild(name) is { } known)
        {
            return known;
        }

        if (Loader is null)
        {
            return null;
        }

        if (!_childrenLoaded && _children.Count == 0)
        {
            _ = await LoadChildrenAsync(cancellationToken).ConfigureAwait(true);
        }
        else
        {
            AddNewChildren(await ReadChildrenAsync(Loader, cancellationToken).ConfigureAwait(true));
        }

        return FindChild(name);
    }

    private TreeNode? FindChild(string name) =>
        _children.Find(child => string.Equals(child.Name, name, StringComparison.OrdinalIgnoreCase));

    private async Task<IReadOnlyList<TreeNode>> ReadChildrenAsync(TreeNodeLoader loader, CancellationToken cancellationToken)
    {
#if BWC_E2E
        if (E2ESlowLoads.TryGetValue(Name, out int delay))
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(true);
        }
#endif
        IReadOnlyList<TreeNode> read = await loader(this, cancellationToken).ConfigureAwait(true);
        cancellationToken.ThrowIfCancellationRequested();
        return read;
    }

    /// <summary>
    /// Adds the children of a second read that are not loaded yet. The read gives the order. A loaded child that the read no
    /// longer has keeps its place after the child before it.
    /// </summary>
    private void AddNewChildren(IReadOnlyList<TreeNode> read)
    {
        var loaded = new Dictionary<string, TreeNode>(_children.Count, StringComparer.OrdinalIgnoreCase);
        foreach (TreeNode child in _children)
        {
            _ = loaded.TryAdd(child.Name, child);
        }

        var merged = new List<TreeNode>(_children.Count + 1);
        int next = 0;
        foreach (TreeNode node in read)
        {
            if (loaded.TryGetValue(node.Name, out TreeNode? known))
            {
                while (next <= known.SiblingIndex)
                {
                    merged.Add(_children[next++]);
                }
            }
            else
            {
                node.RebaseDepth(Depth + 1, this);
                merged.Add(node);
            }
        }

        while (next < _children.Count)
        {
            merged.Add(_children[next++]);
        }

        _children.Clear();
        _children.AddRange(merged);
        for (int index = 0; index < _children.Count; index++)
        {
            _children[index].SiblingIndex = index;
        }

        HasChildren = _children.Count > 0;
    }
}
