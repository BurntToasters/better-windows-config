using System.Globalization;
using Bwc.Core;
using Bwc.Gpedit.List;
using Bwc.Gpedit.Policy;
using Bwc.Gpedit.Tree;
using Bwc.Gpo.Store;
using Bwc.UI.Console.List;
using Bwc.UI.Console.Shell;
using Bwc.UI.Tree;

namespace Bwc.Gpedit;

/// <summary>
/// Loading the model and Refresh, which loads it again (piece G2, docs/failure-modes/gpedit-commands.md, sections 5, 6
/// and 9). Each load has a token source of its own. It is cancelled and disposed when the next load starts and when the
/// view closes.
/// A request while a load is in flight is merged into one more load. A load that finishes while any modal is open is held
/// for a fresh load after the dialog closes, so the model never changes under it. The new model, its tree and the selection
/// replace the old ones in one step on the UI thread.
/// </summary>
public sealed partial class GpeditRootView
{
    private const char PathSeparator = '\u001f';

    private CancellationTokenSource? _loadCancel;
    private bool _loadInFlight;
    private bool _loadIsInitial;
    private bool _reloadPending;
    private bool _closed;
    private int _refreshes;

    /// <summary>The selected row, found again after a reload by policy id or target folder identity.</summary>
    private readonly record struct RowKey(GpeditRowKind Kind, string Identity, GpoSide? Side);

    // ---- starting a load ----------------------------------------------------------------------------

    private void StartModelLoad()
    {
        _source = new GpeditTreeSource(BeginLoad(initial: true), _filter);
    }

    private Task<GpeditModel> BeginLoad(bool initial)
    {
        CancelLoad();
        var cancel = new CancellationTokenSource();
        _loadCancel = cancel;
        CancellationToken token = cancel.Token;
        Task<GpeditModel> task = Task.Run(() => GpeditModel.Load(token), token);
        _loadInFlight = true;
        _loadIsInitial = initial;
        _ = AwaitLoadAsync(task, cancel, initial);
        return task;
    }

    /// <summary>Cancels and disposes the token source of the load in use, if any.</summary>
    private void CancelLoad()
    {
        CancellationTokenSource? old = _loadCancel;
        _loadCancel = null;
        if (old is null)
        {
            return;
        }

        try
        {
            old.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed: nothing is left to cancel.
        }

        old.Dispose();
    }

    private void CloseLoads()
    {
        _closed = true;
        _reloadPending = false;
        _loadInFlight = false;
        CancelLoad();
    }

    /// <summary>Refresh: reads the templates and the policy files again, after any open modal closes.</summary>
    private void RunRefresh()
    {
        if (_closed)
        {
            return;
        }

        RecordCommand(CommandRefresh);
        RequestReload();
    }

    /// <summary>
    /// Starts a reload, or merges the request into the load in flight (the last request wins). Refresh and the close of the
    /// Add/Remove Templates dialog after a change both come here.
    /// </summary>
    private void RequestReload()
    {
        if (_closed)
        {
            return;
        }

        if (_modalSlot.IsReserved)
        {
            _reloadPending = true;
            UpdateReadout();
            return;
        }

        if (_loadInFlight)
        {
            // The last request wins: the load in flight is cancelled (a reload only) and one more load follows it.
            _reloadPending = true;
            if (!_loadIsInitial)
            {
                try
                {
                    _loadCancel?.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // The load finished and was disposed between the check and the call.
                }
            }

            UpdateReadout();
            return;
        }

        _ = BeginLoad(initial: false);
        UpdateReadout();
    }

    // ---- finishing a load ---------------------------------------------------------------------------

    private async Task AwaitLoadAsync(Task<GpeditModel> task, CancellationTokenSource owner, bool initial)
    {
        GpeditModel? model = null;
        try
        {
            model = await task;
        }
        catch (OperationCanceledException)
        {
            // Cancelled by a newer request or by the close of the window.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Warn("Local Group Policy Editor model could not be loaded: " + ex.Message);
        }

        try
        {
            FinishLoad(owner, model, initial);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Warn("Local Group Policy Editor model could not be applied: " + ex.Message);
        }
    }

    private void FinishLoad(CancellationTokenSource owner, GpeditModel? model, bool initial)
    {
        if (_closed || !ReferenceEquals(_loadCancel, owner))
        {
            return;
        }

        _loadInFlight = false;
        if (_modalSlot.IsReserved)
        {
            _reloadPending = true;
            StateChanged();
            return;
        }

        bool again = _reloadPending;
        _reloadPending = false;
        if (again && _policyDialog is null)
        {
            if (initial && model is not null)
            {
                ApplyInitialModel(model);
            }

            _ = BeginLoad(initial: false);
            UpdateReadout();
            return;
        }

        if (model is null || (!initial && _policyDialog is not null))
        {
            _reloadFromTemplates = false;
            StateChanged();
            return;
        }

        if (initial)
        {
            ApplyInitialModel(model);
        }
        else
        {
            ApplyReloadedModel(model);
        }
    }

    private void ApplyReloadedModel(GpeditModel model)
    {
        UpgradeLegacySortKeys(model);
        ReplaceTree(model, reloaded: true);
    }

    private void ApplyInitialModel(GpeditModel model)
    {
        _model = model;
        UpgradeLegacySortKeys(model);
        UpdatePolicyFileIssueNotice(model);
        UpdateReadOnlyNotice(model);
        UpdateTemplateNotice(model);
        Log.Info(
            $"Local Group Policy Editor model loaded in {model.LoadTime.TotalMilliseconds:0} ms: " +
            $"{model.Templates.Files.Count} templates, {model.Templates.Categories.Count} categories, " +
            $"{model.Templates.Policies.Count} policies, {model.Problems.Count} problems.");
        if (Shell.TreeContent.SelectedNode is { } selected)
        {
            ShowNode(selected);
        }

        StateChanged();
    }

    /// <summary>
    /// Replaces the model, the tree and the list in one step. The expanded nodes, the selected node (or its nearest ancestor
    /// that the new templates still have) and the selected row are found again by typed identity; the history keeps
    /// entries that still exist. Filter changes use the current model because the tree is made once: hidden folders are absent,
    /// and a hidden selection moves to its nearest visible ancestor. A reload filters the files it has just read.
    /// </summary>
    private void ReplaceTree(GpeditModel model, bool reloaded)
    {
        TreeNode? selected = Shell.TreeContent.SelectedNode;
        List<GpeditNodeIdentity> selectedIdentities = GpeditTreeSource.IdentitiesOf(selected);
        HashSet<string> expanded = [];
        CollectExpanded(Shell.TreeContent.Roots, expanded);
        if (!reloaded && selected is not null)
        {
            // A new filter rebuilds the tree and opens the node that is current, so its matching children show.
            _ = expanded.Add(KeyOf(selectedIdentities));
        }

        RowKey? row = CaptureSelectedRow();
        bool listFocused = Shell.FocusedPane == ConsolePane.Result;
        List<List<GpeditNodeIdentity>> historyIdentities = _history.Entries.Select(GpeditTreeSource.IdentitiesOf).ToList();
        int oldIndex = _history.Index;

        if (reloaded)
        {
            _filter.Rebase(model);
        }

        var source = new GpeditTreeSource(Task.FromResult(model), _filter);
        RestoreExpansion(source, model, expanded);
        _model = model;
        _source = source;
        if (reloaded)
        {
            // A reload that closing the Add/Remove Templates dialog started is counted as that, not as a Refresh.
            if (_reloadFromTemplates)
            {
                _reloadFromTemplates = false;
            }
            else
            {
                _refreshes++;
            }

            UpdatePolicyFileIssueNotice(model);
            UpdateReadOnlyNotice(model);
            UpdateTemplateNotice(model);
        }

        TreeNode current = source.Root;
        bool exact = false;
        _history.RunWithoutRecording(() =>
        {
            Shell.TreeContent.SetRoots([source.Root]);
            TreeNode? found = source.Resolve(selectedIdentities, model, out int matched);
            exact = found is not null && matched == selectedIdentities.Count;
            current = SelectNearest(found, source.Root);
        });

        RemapHistory(source, model, historyIdentities, oldIndex, current);
        if (exact && row is { } key)
        {
            SelectRow(key, listFocused);
        }

        if (reloaded)
        {
            Log.Info(
                $"Local Group Policy Editor model reloaded in {model.LoadTime.TotalMilliseconds:0} ms: " +
                $"{model.Templates.Policies.Count} policies, {model.Problems.Count} problems.");
        }

        StateChanged();
    }

    /// <summary>Selects the node, else the nearest ancestor the tree can show, else the root. Returns the selection.</summary>
    private TreeNode SelectNearest(TreeNode? node, TreeNode root)
    {
        for (TreeNode? candidate = node; candidate is not null; candidate = candidate.Parent)
        {
            Shell.TreeContent.SelectNode(candidate);
            if (ReferenceEquals(Shell.TreeContent.SelectedNode, candidate))
            {
                return candidate;
            }
        }

        Shell.TreeContent.SelectNode(root);
        return root;
    }

    /// <summary>Shows the notice of a window that cannot save, with the first reason that applies, or hides it.</summary>
    private void UpdateReadOnlyNotice(GpeditModel model)
    {
        if (!model.IsReadOnly)
        {
            ReadOnlyNotice.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            return;
        }

        string key = model.Access.Reasons.Count == 0
            ? "GpeditReadOnlyNoWriteAccess"
            : model.Access.Reasons[0] switch
            {
                GpoReadOnlyReason.NotElevated => "GpeditReadOnlyNotElevated",
                GpoReadOnlyReason.HomeEdition => "GpeditReadOnlyHomeEdition",
                _ => "GpeditReadOnlyNoWriteAccess",
            };
        string text = GpeditStrings.Tree(key);
        ReadOnlyNotice.Text = text;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ReadOnlyNotice, text);
        ReadOnlyNotice.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
    }

    /// <summary>
    /// Names each file of the policy object that could not be read, and what is unknown or locked because of it. The other
    /// side remains usable.
    /// </summary>
    private void UpdatePolicyFileIssueNotice(GpeditModel model)
    {
        string text = string.Join(Environment.NewLine, model.Problems.Select(DescribeFileProblem).Where(line => line is not null));
        PolicyFileIssueNotice.Text = text;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PolicyFileIssueNotice, text);
        PolicyFileIssueNotice.Visibility = string.IsNullOrEmpty(text)
            ? Microsoft.UI.Xaml.Visibility.Collapsed
            : Microsoft.UI.Xaml.Visibility.Visible;
    }

    /// <summary>One line for a file that could not be read; null for a problem of the templates.</summary>
    private static string? DescribeFileProblem(GpeditProblem problem)
    {
        string file = Path.GetFileName(problem.Path);
        string format;
        switch (problem.Kind)
        {
            case GpeditProblemKind.PolicyFile:
                format = GpeditStrings.Tree("GpeditPolicyFileIssueNotice");
                break;
            case GpeditProblemKind.CommentFile:
                format = GpeditStrings.Tree("GpeditCommentFileIssueNotice");
                break;
            case GpeditProblemKind.VersionFile:
                return string.Format(CultureInfo.CurrentCulture, GpeditStrings.Tree("GpeditVersionFileIssueNotice"), file);
            default:
                return null;
        }

        string side = Path.GetFileName(Path.GetDirectoryName(problem.Path) ?? string.Empty);
        string sideName = side.Equals("User", StringComparison.OrdinalIgnoreCase)
            ? GpeditStrings.Tree("GpeditNodeUserConfiguration")
            : GpeditStrings.Tree("GpeditNodeComputerConfiguration");
        return string.Format(CultureInfo.CurrentCulture, format, sideName, side.Length == 0 ? file : side + "\\" + file);
    }

    // ---- what a reload keeps ------------------------------------------------------------------------

    private static string KeyOf(IEnumerable<GpeditNodeIdentity> identities) =>
        GpeditTreeSource.IdentityKeyOf(identities.ToList());

    private static void CollectExpanded(IEnumerable<TreeNode> nodes, HashSet<string> expanded)
    {
        foreach (TreeNode node in nodes)
        {
            if (node.IsExpanded)
            {
                _ = expanded.Add(GpeditTreeSource.IdentityKeyOf(GpeditTreeSource.IdentitiesOf(node)));
            }

            CollectExpanded(node.Children, expanded);
        }
    }

    /// <summary>
    /// Expands the nodes of the new tree that were expanded in the old one. A node that does not exist in the new
    /// templates is skipped. The categories under an expanded node are created, since expanding shows them.
    /// </summary>
    private static void RestoreExpansion(GpeditTreeSource source, GpeditModel model, HashSet<string> expanded)
    {
        var withExpandedBelow = new HashSet<string>();
        foreach (string path in expanded)
        {
            for (int at = path.LastIndexOf(PathSeparator); at > 0; at = path.LastIndexOf(PathSeparator, at - 1))
            {
                if (!withExpandedBelow.Add(path[..at]))
                {
                    break;
                }
            }
        }

        void Apply(TreeNode node, string path)
        {
            bool open = expanded.Contains(path);
            if (open || withExpandedBelow.Contains(path))
            {
                foreach (TreeNode child in source.EnsureChildren(node, model))
                {
                    Apply(child, GpeditTreeSource.AppendIdentityKey(path, child));
                }
            }

            node.IsExpanded = open && node.Children.Count > 0;
        }

        Apply(source.Root, GpeditTreeSource.IdentityKeyOf(source.Root));
    }

    private RowKey? CaptureSelectedRow()
    {
        IReadOnlyList<ConsoleListRow> selected = _list.SelectedRows;
        if (_placeholderShown || selected.Count != 1 || selected[0].Tag is not GpeditRowTag tag)
        {
            return null;
        }

        return tag switch
        {
            { Kind: GpeditRowKind.Policy, Policy: { } policy } => new RowKey(GpeditRowKind.Policy, policy.FullName, tag.Side),
            { Kind: GpeditRowKind.Folder, Target: { } target } => new RowKey(
                GpeditRowKind.Folder, GpeditTreeSource.IdentityKeyOf(target), tag.Side),
            _ => null,
        };
    }

    private void SelectRow(RowKey key, bool focus)
    {
        IReadOnlyList<ConsoleListRow> rows = _list.Rows;
        for (int i = 0; i < rows.Count; i++)
        {
            bool match = rows[i].Tag is GpeditRowTag tag && key.Kind switch
            {
                GpeditRowKind.Policy => tag is { Kind: GpeditRowKind.Policy, Policy: { } policy }
                    && policy.FullName == key.Identity && tag.Side == key.Side,
                GpeditRowKind.Folder => tag is { Kind: GpeditRowKind.Folder, Target: { } target }
                    && GpeditTreeSource.IdentityKeyOf(target) == key.Identity && tag.Side == key.Side,
                _ => false,
            };
            if (match)
            {
                _list.SelectIndex(i, focus);
                return;
            }
        }
    }

    /// <summary>
    /// Keeps the history entries whose node exists in the new tree, in order and without neighbours that repeat, and drops
    /// the others. The current entry is the node now selected.
    /// </summary>
    private void RemapHistory(
        GpeditTreeSource source,
        GpeditModel model,
        List<List<GpeditNodeIdentity>> identities,
        int oldIndex,
        TreeNode current)
    {
        var mapped = new List<TreeNode>();
        int newIndex = -1;
        for (int i = 0; i < identities.Count; i++)
        {
            TreeNode? node = current;
            if (i != oldIndex)
            {
                node = source.Resolve(identities[i], model, out int matched);
                if (matched != identities[i].Count)
                {
                    node = null;
                }
            }

            if (node is null)
            {
                continue;
            }

            if (mapped.Count == 0 || !ReferenceEquals(mapped[^1], node))
            {
                mapped.Add(node);
            }

            if (i == oldIndex)
            {
                newIndex = mapped.Count - 1;
            }
        }

        if (newIndex < 0)
        {
            mapped.Add(current);
            newIndex = mapped.Count - 1;
        }

        _history.Replace(mapped, newIndex);
    }
}
