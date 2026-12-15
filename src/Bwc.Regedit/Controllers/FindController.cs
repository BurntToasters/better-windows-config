using System.Security.Principal;
using Bwc.Core;
using Bwc.Regedit.Registry;
using Bwc.Registry;
using Bwc.UI.Dialogs;
using Bwc.UI.List;
using Bwc.UI.Tree;
using Microsoft.UI.Xaml;

namespace Bwc.Regedit.Controllers;

/// <summary>Find, Find Next, and the persisted find state.</summary>
internal sealed class FindController
{
#if BWC_E2E
    // E2E-only: a search over a tiny sandbox finishes before UIA can see the progress dialog. Keeping
    // the classic two-window sequence visible for a moment makes the sequence observable.
    private static readonly TimeSpan ProgressMinimum =
        TimeSpan.FromMilliseconds(2000);
#else
    private static readonly TimeSpan ProgressMinimum =
        TimeSpan.FromMilliseconds(250);
#endif

    /// <summary>
    /// The progress line from RT_DIALOG 109, read from the Registry Editor resources.
    /// </summary>
    private string SearchingRegistryText => Get("FindProgressSearching");

    private readonly RegeditContext _context;
    private RegistryFindQuery? _lastFindQuery;
    private RegistryFindHit? _lastFindHit;
    private bool _restoredFindHit;
    private bool _findExhausted;
    private (string Key, string? Value)? _exhaustedFrom;

    public FindController(RegeditContext context)
    {
        _context = context;
    }

    private string Get(string key) => _context.Messages.Get(key);

    /// <summary>
    /// The connected computer the current search runs on, or null for the local registry. It is the computer of the
    /// selected tree node, so a search started on a remote key searches that computer and never the local one.
    /// </summary>
    private RemoteRegistryConnection? _findConnection;

    /// <summary>The engine for a search: the local finder, or a finder that reads one connected computer.</summary>
    private RegistryFinder FinderFor(RemoteRegistryConnection? connection) =>
        connection is null ? _context.Finder : new RegistryFinder(connection.CreateReader());

    /// <summary>
    /// The roots a search covers. Locally, the normal roots (the E2E sandbox narrows them). On a remote computer, the
    /// remote twin of the E2E sandbox, or the whole computer (HKEY_LOCAL_MACHINE and HKEY_USERS) in a ship build.
    /// </summary>
    private IReadOnlyList<RegistryPath>? RootsFor(RemoteRegistryConnection? connection)
    {
        if (connection is null)
        {
            return _context.FindRoots;
        }

#if BWC_E2E
        string? configured = Environment.GetEnvironmentVariable("BWC_E2E_SANDBOX_ROOT");
        if (!string.IsNullOrWhiteSpace(configured) &&
            RegistryPath.TryParse(configured.Trim(), out RegistryPath? local) &&
            local is { Root: RegistryRoot.CurrentUser })
        {
            // The same key as the sandbox, under HKEY_USERS\<current SID>, which is the only remote sandbox.
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            RegistryPath remote = RegistryPath.Parse(@"HKU\" + identity.User!.Value);
            foreach (string component in local.Components)
            {
                remote = remote.Append(component);
            }

            return new[] { remote };
        }
#endif
        return new[] { RegistryPath.Parse("HKLM"), RegistryPath.Parse("HKU") };
    }

    /// <summary>The connection of the selected tree node: a remote computer node, or a key under one. Null for local.</summary>
    private RemoteRegistryConnection? FindConnectionForSelection()
    {
        string? displayPath = _context.Shell.TreeContent.SelectedNode?.RegistryPath;
        if (displayPath is not { Length: > 0 } || !displayPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return null;
        }

        int separator = displayPath.IndexOf('\\', 2);
        string prefix = separator < 0 ? displayPath : displayPath[..separator];
        return _context.RemoteConnections.FirstOrDefault(connection =>
            string.Equals(RemoteRegistryTreeSource.DisplayPrefix(connection.ComputerName), prefix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The display path of a hit: local, or under the computer the search runs on.</summary>
    private string DisplayOfHit(RegistryFindHit hit) =>
        _findConnection is null
            ? hit.KeyPath.ToDisplayString()
            : RemoteRegistryTreeSource.DisplayPathOf(
                RemoteRegistryTreeSource.DisplayPrefix(_findConnection.ComputerName),
                hit.KeyPath);

    public void Find() => _context.StartCommand(ShowFindDialogAsync);

    public void FindNext()
    {
        if (_context.DialogOpen || _context.WindowHwnd == 0)
        {
            Log.Warn(
                "Registry Editor ignored Find Next because another modal is open or the window handle is not attached.");
            return;
        }

        if (_lastFindQuery is null)
        {
            Find();
            return;
        }

        // Exhausted or not, RunFindAsync decides: a selection the user moved starts a new search from
        // that selection, as classic does, so the finished message is only for the same position.
        RegistryFindQuery query = _lastFindQuery;
        _context.StartCommand(() => RunFindAsync(ToOptions(query)));
    }

    /// <summary>
    /// Resolves the find roots. The E2E build can narrow Find to the sandbox key; ship builds always
    /// search the whole registry.
    /// </summary>
    public static IReadOnlyList<RegistryPath>? ResolveFindRoots()
    {
#if BWC_E2E
        // E2E-only: the sandbox variable narrows Find to the test run key, so ship builds never read it.
        string? configured = Environment.GetEnvironmentVariable("BWC_E2E_SANDBOX_ROOT");
        if (string.IsNullOrWhiteSpace(configured))
        {
            return null;
        }

        return RegistryPath.TryParse(configured.Trim(), out RegistryPath? root) && root is not null
            ? new[] { root }
            : null;
#else
        return null;
#endif
    }

    /// <summary>Restores the last query and hit from the saved settings. Called once at startup.</summary>
    public void RestoreFindState()
    {
        _lastFindQuery = TryRestoreFindQuery();
        _lastFindHit = _lastFindQuery is null ? null : TryRestoreFindHit();
        _restoredFindHit = _lastFindHit is not null;
        _findExhausted = false;
        _exhaustedFrom = null;
    }

    /// <summary>The selected key and value name (null for a key selection), or null when no key is selected.</summary>
    private (string Key, string? Value)? CurrentPosition()
    {
        if (!_context.TryGetSelectedLocation(out KeyLocation location))
        {
            return null;
        }

        IReadOnlyList<DetailsRow> rows = _context.Shell.ListContent.SelectedRows;
        string? value = rows.Count > 0 && _context.TryGetRawValueName(rows[0], out string rawName) ? rawName : null;
        return (location.DisplayPath, value);
    }

    private async Task ShowFindDialogAsync()
    {
        if (_context.DialogOpen || _context.WindowHwnd == 0)
        {
            Log.Warn(
                "Registry Editor ignored Find because another modal is open or the window handle is not attached.");
            return;
        }

        var dialog = new FindDialog(CreateFindLabels(), OptionsFromSettings());
        bool accepted;
        try
        {
            accepted = await _context.ShowDialogAsync(dialog);
        }
        finally
        {
            FindDialogOptions options = dialog.Options;
            _context.Settings.FindText = options.SearchText;
            _context.Settings.FindFlags = ToFlags(options);
        }

        if (accepted)
        {
            await RunFindAsync(dialog.AcceptedOptions);
        }
    }

    private FindDialogLabels CreateFindLabels() => new()
    {
        Title = Get("DialogFindTitle"),
        FindWhat = Mnemonic(Get("DialogFindWhat"), "nd"),
        LookAt = Get("DialogFindLookAt"),
        Keys = Mnemonic(Get("DialogFindKeys"), "Keys"),
        Values = Mnemonic(Get("DialogFindValues"), "Values"),
        Data = Mnemonic(Get("DialogFindData"), "Data"),
        MatchWholeString = Mnemonic(Get("DialogFindMatchWhole"), "whole"),
        SearchInSubtree = Mnemonic(Get("DialogFindSubtree"), "subtree"),
        FindNext = Mnemonic(Get("DialogFindNext"), "Find Next"),
        Cancel = Get("DialogFindCancel"),
        Searching = SearchingRegistryText,
        Finished = Get("DialogFindFinished"),
        EmptyText = Get("DialogFindEmptyText"),
        NoScope = Get("DialogFindNoScope"),
    };

    /// <summary>
    /// Marks the template mnemonic letter. The resource strings carry no ampersands, and the shared
    /// </summary>
    private static string Mnemonic(string text, string marker)
    {
        if (text.Contains('&', StringComparison.Ordinal))
        {
            return text;
        }

        int index = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        return index < 0 ? text : text.Insert(index, "&");
    }

    /// <summary>
    /// Runs one find request. The engine call runs on the thread pool while the classic progress
    /// dialog is open. The dialog closes before the hit is applied, so Find Next never reopens Find.
    /// </summary>
    private async Task RunFindAsync(FindDialogOptions options)
    {
        // The search covers the computer of the selection. Find Next on a hit keeps the hit's computer, because the
        // selection stays on that hit.
        _findConnection = FindConnectionForSelection();
        if (!TryBuildQuery(options, out RegistryFindQuery? query) || query is null)
        {
            await ShowFindErrorAsync(Get("DialogFindNoScope"));
            return;
        }

        _context.Settings.FindText = options.SearchText;
        _context.Settings.FindFlags = ToFlags(options);

        bool repeatsLastQuery = _lastFindQuery is not null && SameQuery(_lastFindQuery, query);
        RegistryFindCursor? cursor;

        // Find Next resumes after the last hit only while the selection is still on that hit. Once the
        // user has moved the selection, the search starts from the selection (classic behavior).
        bool hitSelectionKept = repeatsLastQuery && _lastFindHit is not null &&
            (!SelectionMovedSinceHit(_lastFindHit) || RestoredValueCursorIsStillOnItsKey(_lastFindHit));
        bool finishedHere = repeatsLastQuery && _findExhausted && _exhaustedFrom is { } from &&
            CurrentPosition() == from;
        if (hitSelectionKept)
        {
            cursor = RegistryFindCursor.FromHit(_lastFindHit!);
        }
        else if (finishedHere)
        {
            await ShowFinishedMessageAsync();
            return;
        }
        else
        {
            cursor = CreateSelectionCursor();
        }

        _restoredFindHit = false;

        FindProgressResult result = await FindWithProgressAsync(query, cursor);

        if (result.Error is not null)
        {
            Log.Warn("Registry Editor find failed: " + result.Error.Message);
            await ShowFindErrorAsync(Get("DialogFindSearchFailed"));
            return;
        }

        if (result.Cancelled)
        {
            return;
        }

        RegistryFindHit? hit = result.Hit;
        _lastFindQuery = query;

        // A hit that cannot be shown (its key no longer resolves) is skipped: the search resumes after it
        // until a hit is shown or the registry is exhausted. Each step moves forward, so this ends.
        while (hit is not null && !await ApplyFindHitAsync(hit, CancellationToken.None))
        {
            result = await FindWithProgressAsync(query, RegistryFindCursor.FromHit(hit));
            if (result.Error is not null)
            {
                Log.Warn("Registry Editor find failed: " + result.Error.Message);
                await ShowFindErrorAsync(Get("DialogFindSearchFailed"));
                return;
            }

            if (result.Cancelled)
            {
                return;
            }

            hit = result.Hit;
        }

        _findExhausted = hit is null;
        _lastFindHit = hit is null ? null : CursorIdentityOf(hit);
        PersistFindHit(query, hit);

        if (hit is null)
        {
            // The position the search finished from. F3 reports Finished only while the selection is still there.
            _exhaustedFrom = CurrentPosition();
            await ShowFinishedMessageAsync();
        }
    }

    /// <summary>
    /// Shows the classic progress dialog and runs the engine behind it. Cancel, Escape, Enter on the
    /// default Cancel button, or the close box cancels the token. The dialog always closes before the
    /// result is returned, so the owner is restored for the message box or selection update.
    /// </summary>
    private async Task<FindProgressResult> FindWithProgressAsync(
        RegistryFindQuery query,
        RegistryFindCursor? cursor)
    {
        using var cancellation = new CancellationTokenSource();
        var progress = new FindProgressDialog(
            Get("DialogFindTitle"),
            SearchingRegistryText,
            Get("DialogFindCancel"),
            cancellation.Cancel);

        Task<bool> dialogTask = _context.ShowDialogAsync(progress);
        Task<RegistryFindHit?> searchTask = _context.RunRegistryAsync(
            () => FinderFor(_findConnection).Find(query, cursor, cancellation.Token),
            cancellation.Token);

        RegistryFindHit? hit = null;
        bool completed = false;
        bool cancelled = false;
        Exception? error = null;

        try
        {
            // The delay is a floor, not a timeout: the engine result and the minimum visibility both
            // have to finish before the dialog closes.
            await Task.WhenAll(searchTask, Task.Delay(ProgressMinimum));
            hit = await searchTask;
            completed = true;
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            error = ex;
        }
        finally
        {
            if (completed && !progress.Cancelled)
            {
                progress.CompleteFromHost();
            }
            else
            {
                cancellation.Cancel();
                CloseQuietly(progress);
            }
        }

        _ = await dialogTask;
        _context.FocusTreeAfterDialog();
        cancelled = cancelled || progress.Cancelled || !completed;
        return new FindProgressResult(hit, cancelled, error);
    }

    /// <summary>
    /// Resolves a hit key through the tree source, rebuilds the visible rows with the hit
    /// ancestors expanded, and selects the key. The matching value row is selected when the hit
    /// names a value. Focus is left alone so the window that owns the restored selection keeps it.
    /// </summary>
    private async Task<bool> ApplyFindHitAsync(RegistryFindHit hit, CancellationToken cancellationToken)
    {
        string displayPath = DisplayOfHit(hit);
        TreeNode? node;

        try
        {
            node = await _context.TreeSource.FindPathAsync(displayPath);
        }
        catch (Exception ex)
        {
            Log.Warn($"Registry Editor could not resolve the find hit '{displayPath}': {ex.Message}");
            node = null;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        if (node is null)
        {
            Log.Warn(
                $"Registry Editor dropped the find hit '{displayPath}' because the key no longer resolves.");
            return false;
        }

        _context.ApplyingNavigation = true;
        try
        {
            _context.Shell.TreeContent.SetRoots(_context.TreeSource.Roots);
            _context.Shell.TreeContent.SelectNode(node);
            _context.Shell.CurrentPath = node.RegistryPath ?? displayPath;
        }
        finally
        {
            _context.ApplyingNavigation = false;
        }

        if (hit.ValueName is not null)
        {
            await _context.LoadValuesAsync(node, hit.ValueName);
        }

        return true;
    }

    /// <summary>
    /// True when the selection is no longer the position the last hit selected: another key, a value
    /// other than the hit value, or a value selected for a key hit. The synthetic (Default) row has the
    /// empty raw name, which is the name a default-value hit carries.
    /// </summary>
    private bool SelectionMovedSinceHit(RegistryFindHit hit)
    {
        if (!_context.TryGetSelectedLocation(out KeyLocation location) ||
            !string.Equals(location.DisplayPath, DisplayOfHit(hit), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        IReadOnlyList<DetailsRow> rows = _context.Shell.ListContent.SelectedRows;
        if (hit.ValueName is null)
        {
            return rows.Count > 0;
        }

        if (rows.Count == 0)
        {
            return true;
        }

        _ = _context.TryGetRawValueName(rows[0], out string rawName);
        return !string.Equals(rawName, hit.ValueName, StringComparison.Ordinal);
    }

    /// <summary>
    /// A restored Find value cursor resumes from its saved identity when startup restored the same key but the list
    /// has not reselected a row. A user-selected row or another key still takes precedence.
    /// </summary>
    private bool RestoredValueCursorIsStillOnItsKey(RegistryFindHit hit)
    {
        if (!_restoredFindHit || hit.ValueName is null ||
            !_context.TryGetSelectedLocation(out KeyLocation location) ||
            !string.Equals(location.DisplayPath, DisplayOfHit(hit), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return _context.Shell.ListContent.SelectedRows.Count == 0;
    }

    private RegistryFindCursor? CreateSelectionCursor()
    {
        if (!_context.TryGetSelectedLocation(out KeyLocation location))
        {
            return null;
        }

        RegistryPath key = location.Path;

        IReadOnlyList<DetailsRow> rows = _context.Shell.ListContent.SelectedRows;
        if (rows.Count > 0 && _context.TryGetRawValueName(rows[0], out string rawName))
        {
            return RegistryFindCursor.FromValueSelection(key, rawName);
        }

        return RegistryFindCursor.FromKeySelection(key);
    }

    private bool TryBuildQuery(FindDialogOptions options, out RegistryFindQuery? query)
    {
        query = null;
        if (string.IsNullOrEmpty(options.SearchText) ||
            (!options.LookAtKeys && !options.LookAtValues && !options.LookAtData))
        {
            return false;
        }

        try
        {
            query = new RegistryFindQuery(
                options.SearchText,
                options.LookAtKeys,
                options.LookAtValues,
                options.LookAtData,
                options.MatchWholeStringOnly,
                options.SearchInSubtree,
                RootsFor(_findConnection));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private FindDialogOptions OptionsFromSettings()
    {
        int flags = _context.Settings.FindFlags;
        return new FindDialogOptions
        {
            SearchText = _context.Settings.FindText ?? string.Empty,
            LookAtKeys = HasFindFlag(flags, RegeditFindFlags.Keys),
            LookAtValues = HasFindFlag(flags, RegeditFindFlags.Values),
            LookAtData = HasFindFlag(flags, RegeditFindFlags.Data),
            MatchWholeStringOnly = HasFindFlag(flags, RegeditFindFlags.MatchWholeString),
            SearchInSubtree = HasFindFlag(flags, RegeditFindFlags.SearchInSubtree),
        };
    }

    private static FindDialogOptions ToOptions(RegistryFindQuery query) => new()
    {
        SearchText = query.SearchText,
        LookAtKeys = query.LookAtKeys,
        LookAtValues = query.LookAtValues,
        LookAtData = query.LookAtData,
        MatchWholeStringOnly = query.MatchWholeStringOnly,
        SearchInSubtree = query.SearchInSubtree,
    };

    private static int ToFlags(FindDialogOptions options)
    {
        RegeditFindFlags flags = RegeditFindFlags.None;

        if (options.LookAtKeys)
        {
            flags |= RegeditFindFlags.Keys;
        }

        if (options.LookAtValues)
        {
            flags |= RegeditFindFlags.Values;
        }

        if (options.LookAtData)
        {
            flags |= RegeditFindFlags.Data;
        }

        if (options.MatchWholeStringOnly)
        {
            flags |= RegeditFindFlags.MatchWholeString;
        }

        if (options.SearchInSubtree)
        {
            flags |= RegeditFindFlags.SearchInSubtree;
        }

        return (int)flags;
    }

    private static int QueryFlags(RegistryFindQuery query)
    {
        RegeditFindFlags flags = RegeditFindFlags.None;

        if (query.LookAtKeys)
        {
            flags |= RegeditFindFlags.Keys;
        }

        if (query.LookAtValues)
        {
            flags |= RegeditFindFlags.Values;
        }

        if (query.LookAtData)
        {
            flags |= RegeditFindFlags.Data;
        }

        if (query.MatchWholeStringOnly)
        {
            flags |= RegeditFindFlags.MatchWholeString;
        }

        if (query.SearchInSubtree)
        {
            flags |= RegeditFindFlags.SearchInSubtree;
        }

        return (int)flags;
    }

    private static bool HasFindFlag(int flags, RegeditFindFlags flag) =>
        ((RegeditFindFlags)flags & flag) == flag;

    private static bool SameQuery(RegistryFindQuery left, RegistryFindQuery right) =>
        string.Equals(left.SearchText, right.SearchText, StringComparison.Ordinal) &&
        left.LookAtKeys == right.LookAtKeys &&
        left.LookAtValues == right.LookAtValues &&
        left.LookAtData == right.LookAtData &&
        left.MatchWholeStringOnly == right.MatchWholeStringOnly &&
        left.SearchInSubtree == right.SearchInSubtree;

    private RegistryFindQuery? TryRestoreFindQuery()
    {
        RegeditSettings settings = _context.Settings;
        if (string.IsNullOrEmpty(settings.FindQueryText))
        {
            return null;
        }

        var options = new FindDialogOptions
        {
            SearchText = settings.FindQueryText,
            LookAtKeys = HasFindFlag(settings.FindQueryFlags, RegeditFindFlags.Keys),
            LookAtValues = HasFindFlag(settings.FindQueryFlags, RegeditFindFlags.Values),
            LookAtData = HasFindFlag(settings.FindQueryFlags, RegeditFindFlags.Data),
            MatchWholeStringOnly = HasFindFlag(
                settings.FindQueryFlags,
                RegeditFindFlags.MatchWholeString),
            SearchInSubtree = HasFindFlag(
                settings.FindQueryFlags,
                RegeditFindFlags.SearchInSubtree),
        };

        return TryBuildQuery(options, out RegistryFindQuery? query) ? query : null;
    }

    private RegistryFindHit? TryRestoreFindHit()
    {
        RegeditSettings settings = _context.Settings;
        if (settings.FindLastHitKind is < 0 or > 2 ||
            string.IsNullOrWhiteSpace(settings.FindLastHitKey) ||
            !RegistryPath.TryParse(settings.FindLastHitKey, out RegistryPath? path) ||
            path is null)
        {
            return null;
        }

        var kind = (RegistryFindHitKind)settings.FindLastHitKind;
        string? valueName = kind == RegistryFindHitKind.KeyName
            ? null
            : settings.FindLastHitValue ?? string.Empty;

        try
        {
            return new RegistryFindHit(path, valueName, kind, string.Empty);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private void PersistFindHit(RegistryFindQuery query, RegistryFindHit? hit)
    {
        RegeditSettings settings = _context.Settings;
        settings.FindQueryText = query.SearchText;
        settings.FindQueryFlags = QueryFlags(query);

        if (hit is null)
        {
            settings.FindLastHitKey = null;
            settings.FindLastHitValue = null;
            settings.FindLastHitKind = -1;
            return;
        }

        // A hit on a connected computer is not restored after a restart, so its key is not saved.
        settings.FindLastHitKey = _findConnection is null ? hit.KeyPath.ToDisplayString() : null;
        settings.FindLastHitValue = hit.ValueName;
        settings.FindLastHitKind = (int)hit.Kind;
    }

    /// <summary>Retains only the path and value identity needed for Find Next, not the matched registry data.</summary>
    private static RegistryFindHit CursorIdentityOf(RegistryFindHit hit) =>
        new(hit.KeyPath, hit.ValueName, hit.Kind, string.Empty);

    private Task ShowFinishedMessageAsync() =>
        _context.ShowDialogAsync(new ClassicMessageBox(
            Get("DialogFindTitle"),
            Get("DialogFindFinished"),
            ClassicMessageIcon.Information,
            ClassicMessageButtons.Ok));

    private Task ShowFindErrorAsync(string message) =>
        _context.ShowDialogAsync(new ClassicMessageBox(
            Get("DialogFindTitle"),
            message,
            ClassicMessageIcon.Error,
            ClassicMessageButtons.Ok));

    private static void CloseQuietly(ModalDialogWindow window)
    {
        try
        {
            window.Close();
        }
        catch (InvalidOperationException ex)
        {
            // The dialog was already closed or never shown. Its owner is restored by the close path.
            Log.Warn("Registry Editor could not close the find progress dialog: " + ex.Message);
        }
    }

    private readonly record struct FindProgressResult(
        RegistryFindHit? Hit,
        bool Cancelled,
        Exception? Error);
}
