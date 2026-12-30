using System.Globalization;
using Bwc.Core;
using Bwc.TaskScheduler;
using Bwc.UI.Console.Shell;
using Bwc.UI.Icons;
using Bwc.UI.Tree;

namespace Bwc.Taskschd;

/// <summary>The tree: the start page, the library, and the folders below it.</summary>
public sealed partial class TaskschdRootView
{
    private readonly LoadSlot _treeLoad = new();
    private TaskFolderRecord _folders = new(TaskPaths.Root, []);

    /// <summary>The folder whose tasks show, or null while the start page shows.</summary>
    private string? _selectedFolder;
    private bool _rebuildingTree;

    /// <summary>A folder that the next tree shows open, because it got a new folder.</summary>
    private string? _openBranch;

    private void InitializeTree()
    {
        ShowFolders(_folders);
        Shell.TreeContent.SelectionChanged += OnTreeSelectionChanged;
    }

    private void OnTreeSelectionChanged(object? sender, TreeNodeEventArgs args)
    {
        if (!_rebuildingTree)
        {
            _activePane = ConsolePane.Tree;
            SelectFolder(args.Node.Tag as string);
        }
    }

    private async Task RefreshTreeAsync()
    {
        CancellationToken token = _treeLoad.Begin();
        ITaskManager manager = _manager;
        try
        {
            TaskFolderRecord folders = await Task.Run(() => manager.GetFolders(token), CancellationToken.None);
            if (token.IsCancellationRequested || _closed)
            {
                return;
            }

            if (!IsSame(_folders, folders))
            {
                _folders = folders;
                ShowFolders(folders);
            }

            ShowTreeError(string.Empty);
        }
        catch (Exception error) when (error is OperationCanceledException or TaskSchedulerException)
        {
            if (!token.IsCancellationRequested && !_closed)
            {
                ShowTreeError(string.Format(CultureInfo.CurrentCulture, TaskschdStrings.Get("FoldersFailed"), TaskErrorText.Describe(error)));
            }
        }
        finally
        {
            _treeLoad.End(token);
        }
    }

    /// <summary>
    /// Builds the tree again after a change. Open branches and the selected folder stay. When the selected folder is gone,
    /// the nearest folder above it is selected (failure modes A3 and A4).
    /// </summary>
    private void ShowFolders(TaskFolderRecord folders)
    {
        var open = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (TreeNode old in Shell.TreeContent.Roots)
        {
            CollectOpen(old, open);
        }

        if (_openBranch is not null)
        {
            _ = open.Add(_openBranch);
            _openBranch = null;
        }

        var root = new TreeNode(RootName) { CanRename = false, Icon = TaskRow.Icon, IsExpanded = true };
        TreeNode library = CreateNode(folders, open);
        library.Name = TaskschdStrings.Get("Library");
        _ = root.AddChild(library);
        string? wanted = _selectedFolder;
        TreeNode selected = wanted is null ? root : FindNearest(library, wanted);
        _rebuildingTree = true;
        try
        {
            for (TreeNode? parent = selected.Parent; parent is not null; parent = parent.Parent)
            {
                parent.IsExpanded = true;
            }

            Shell.TreeContent.SetRoots([root]);
            Shell.TreeContent.SelectNode(selected);
        }
        finally
        {
            _rebuildingTree = false;
        }

        if (wanted is not null && !string.Equals((string)selected.Tag!, wanted, StringComparison.OrdinalIgnoreCase))
        {
            _notice = string.Format(CultureInfo.CurrentCulture, TaskschdStrings.Get("FolderGone"), wanted);
            SelectFolder((string)selected.Tag!);
        }
    }

    /// <summary>Selects a folder in the tree and opens the branches above it.</summary>
    private void RevealFolder(string path)
    {
        SelectFolder(path);
        ShowFolders(_folders);
    }

    private static TreeNode CreateNode(TaskFolderRecord folder, HashSet<string> open)
    {
        var node = new TreeNode(folder.ErrorCode == 0 ? folder.Name : string.Format(CultureInfo.CurrentCulture, TaskschdStrings.Get("FolderUnread"), folder.Name))
        {
            CanRename = false,
            Icon = IconKind.ClosedFolder,
            Tag = folder.Path,
            IsExpanded = folder.Folders.Count > 0 && (open.Contains(folder.Path) || folder.Path == TaskPaths.Root),
        };
        foreach (TaskFolderRecord child in folder.Folders.OrderBy(child => child.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            _ = node.AddChild(CreateNode(child, open));
        }

        return node;
    }

    private static void CollectOpen(TreeNode node, HashSet<string> open)
    {
        if (node.IsExpanded && node.Tag is string path)
        {
            _ = open.Add(path);
        }

        foreach (TreeNode child in node.Children)
        {
            CollectOpen(child, open);
        }
    }

    private static TreeNode FindNearest(TreeNode library, string path)
    {
        TreeNode nearest = library;
        while (nearest.Children.FirstOrDefault(child => IsAtOrAbove((string)child.Tag!, path)) is { } next)
        {
            nearest = next;
        }

        return nearest;
    }

    private static bool IsAtOrAbove(string folder, string path) =>
        path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && (path.Length == folder.Length || path[folder.Length] == '\\');

    private static bool IsSame(TaskFolderRecord left, TaskFolderRecord right) =>
        left.Path == right.Path
        && left.ErrorCode == right.ErrorCode
        && left.Folders.Count == right.Folders.Count
        && left.Folders.Zip(right.Folders).All(pair => IsSame(pair.First, pair.Second));
}
