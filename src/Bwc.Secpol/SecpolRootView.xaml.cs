using System.Globalization;
using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.AccountPolicies;
using Bwc.SecurityPolicy.AdvancedAudit;
using Bwc.SecurityPolicy.AppLocker;
using Bwc.SecurityPolicy.BasicAudit;
using Bwc.SecurityPolicy.SecurityOptions;
using Bwc.SecurityPolicy.SoftwareRestriction;
using Bwc.SecurityPolicy.UserRights;
using Bwc.SecurityPolicy.PublicKey;
using Bwc.SecurityPolicy.LegacyIpSecurity;
using Bwc.SecurityPolicy.NetworkList;
using Bwc.UI.Console.List;
using Bwc.UI.Console.Shell;
using Bwc.UI.Tree;
using Bwc.UI.Console.Host;
using Bwc.UI.Console.Frame;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Secpol;

/// <summary>The captured Local Security Policy navigation frame with provider-backed policy snapshots.</summary>
public sealed partial class SecpolRootView : UserControl
{
    private readonly TreeNode _root;
    private readonly ConsoleList _list = new();
    private readonly ConsoleList _profileOverview = new();
    private readonly Grid _body = new();
    private readonly RowDefinition _profileOverviewRow = new() { Height = new GridLength(0) };
    private readonly RowDefinition _childListRow = new() { Height = new GridLength(1, GridUnitType.Star) };
    private readonly TextBlock _pageTitle = new()
    {
        Margin = new Thickness(12, 10, 12, 4),
        FontSize = 16,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        TextWrapping = TextWrapping.Wrap,
    };
    private readonly TextBlock _pageStatus = new()
    {
        Margin = new Thickness(12, 0, 12, 8),
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true,
    };
    private readonly Grid _result = new();
    private readonly Stack<TreeNode> _back = new();
    private readonly Stack<TreeNode> _forward = new();
    private readonly ConsoleModalSlot _modalSlot = new();
    private CancellationTokenSource? _pageCancellation;
    private TreeNode? _currentNode;
    private SecpolSettings _settings = new();
    private int _pageGeneration;
    private bool _restoringHistory;
    private bool _settingsApplied;
    private bool _closed;

    public SecpolRootView()
    {
        InitializeComponent();
        _root = SecpolTreeCatalog.CreateRoot();

        AutomationProperties.SetAutomationId(Shell.TreeContent, "SecpolTree");
        Shell.TreeContent.SetRoots([_root]);
        Shell.TreeContent.SelectionChanged += OnTreeSelectionChanged;
        Shell.TreeContent.RenameRequested += (_, _) => { };
        Shell.TreeContent.DeleteRequested += (_, _) => { };
        Shell.TreeContent.CopyKeyNameRequested += (_, _) => { };
        Shell.TreeContent.ExpandFailed += OnTreeExpandFailed;
        Shell.TreeContent.SelectNode(_root);

        _list.ListName = SecpolStrings.Get("PolicyArea");
        _list.MultiSelect = false;
        AutomationProperties.SetAutomationId(_list, "SecpolList");
        _list.SelectionChanged += OnListSelectionChanged;
        _list.ItemActivated += OnListItemActivated;
        _list.ContextMenuRequested += OnListContextMenuRequested;
        InitializeNetworkListPolicyView();

        _profileOverview.ListName = SecpolStrings.Get("FirewallProfileOverview");
        _profileOverview.MultiSelect = false;
        AutomationProperties.SetAutomationId(_profileOverview, "SecpolProfileOverview");
        _profileOverview.Visibility = Visibility.Collapsed;
        _profileOverview.SelectionChanged += OnProfileOverviewSelectionChanged;
        _profileOverview.ItemActivated += OnListItemActivated;
        _profileOverview.ContextMenuRequested += OnListContextMenuRequested;
        _profileOverview.GotFocus += (_, _) => _lastFocusedExportList = _profileOverview;
        _list.GotFocus += (_, _) => _lastFocusedExportList = _list;

        _body.RowDefinitions.Add(_profileOverviewRow);
        _body.RowDefinitions.Add(_childListRow);
        _body.RowDefinitions.Add(_networkListPolicyRow);
        Grid.SetRow(_profileOverview, 0);
        Grid.SetRow(_list, 1);
        Grid.SetRow(_networkListPolicyPanel, 2);
        _body.Children.Add(_profileOverview);
        _body.Children.Add(_list);
        _body.Children.Add(_networkListPolicyPanel);

        _result.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _result.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _result.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        AutomationProperties.SetAutomationId(_pageTitle, "SecpolPageTitle");
        AutomationProperties.SetAutomationId(_pageStatus, "SecpolPageStatus");
        Grid.SetRow(_pageStatus, 1);
        Grid.SetRow(_body, 2);
        _result.Children.Add(_pageTitle);
        _result.Children.Add(_pageStatus);
        _result.Children.Add(_body);
        Shell.ResultContent = _result;
        Shell.ResultFocusTarget = _list;

        Shell.SetMenuExtensions(new ConsoleMenuExtensions
        {
            Exit = RequestExit,
            ExportList = RunSecpolExportList,
            AddRemoveColumns = RunColumns,
            HelpTopics = RunHelpTopics,
            WebSite = RunWebSite,
            About = RunAbout,
        });
        Shell.Toolbar.SetButtonVisible(ConsoleToolbarIds.Properties, true);
        Shell.Toolbar.SetButtonEnabled(ConsoleToolbarIds.Properties, false);
        Shell.Toolbar.SetButtonVisible(ConsoleToolbarIds.ExportList, true);
        Shell.Toolbar.SetButtonEnabled(ConsoleToolbarIds.ExportList, true);
        Shell.Toolbar.SetButtonEnabled(ConsoleToolbarIds.Refresh, true);
        Shell.Toolbar.SetButtonEnabled(ConsoleToolbarIds.Help, true);
        AddPageCommands();
        Shell.ToolbarCommandInvoked += (_, args) => RunCommand(args.Id);
        Shell.ContextMenuRequested += OnContextMenuRequested;
        PreviewKeyDown += OnViewPreviewKeyDown;
        Shell.TreePaneWidthChanged += (_, _) => ScheduleSettingsSave();
        Shell.ViewChanged += (_, _) => ScheduleSettingsSave();
        Loaded += OnViewLoaded;
        Unloaded += OnViewUnloaded;
        SyncNavigationButtons();
    }

    /// <summary>Raised by File &gt; Exit so the app window owns close and settings persistence.</summary>
    public event EventHandler? ExitRequested;

    /// <summary>Raised after a view setting changed. The window saves the settings a short time later.</summary>
    public event EventHandler? SettingsChanged;

    /// <summary>The standalone window caption.</summary>
    public string WindowTitle => SecpolStrings.Get("Title");

    /// <summary>Restores the saved console tree, toolbar, status bar and tree-width choices.</summary>
    public void ApplySettings(SecpolSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        Shell.TreePaneWidth = settings.TreePaneWidth ?? ConsoleShell.DefaultTreePaneWidth;
        Shell.IsTreeVisible = settings.ViewConsoleTree;
        Shell.IsToolbarVisible = settings.ViewToolbar;
        Shell.IsStatusBarVisible = settings.ViewStatusBar;
        _columnChoice = ConsoleColumnChoice.From(settings.ColumnOrder, settings.HiddenColumns);
        ApplyColumnChoice();
        _settingsApplied = true;
    }

    /// <summary>Captures the persisted console view switches and tree width.</summary>
    public SecpolSettings CaptureSettings()
    {
        _settings.TreePaneWidth = Shell.TreePaneWidth;
        _settings.ViewConsoleTree = Shell.IsTreeVisible;
        _settings.ViewToolbar = Shell.IsToolbarVisible;
        _settings.ViewStatusBar = Shell.IsStatusBarVisible;
        _settings.ColumnOrder = [.. _columnChoice.Order];
        _settings.HiddenColumns = [.. _columnChoice.Hidden];
        return _settings;
    }

    private void OnViewLoaded(object sender, RoutedEventArgs args)
    {
        _closed = false;
        if (!_settingsApplied)
        {
            ApplySettings(new SecpolSettings());
        }

        if (_currentNode is not null)
        {
            _ = DisplayNodeAsync(_currentNode);
        }
    }

    private void OnViewUnloaded(object sender, RoutedEventArgs args)
    {
        _closed = true;
        CancelPageRead();
    }

    private void OnTreeSelectionChanged(object? sender, TreeNodeEventArgs args) =>
        NavigateTo(args.Node, addHistory: !_restoringHistory);

    private void OnTreeExpandFailed(object? sender, TreeNodeErrorEventArgs args)
    {
        Shell.StatusText = SecpolStrings.Get("TreeExpandFailed");
    }

    private void OnListItemActivated(object? sender, ConsoleListItemEventArgs args)
    {
        if (args.Row.Tag is TreeNode node)
        {
            SelectTreeNode(node);
        }
        else if (args.Row.Tag is SecurityPolicyEntryReadOutcome outcome)
        {
            _ = OpenPolicyPropertiesAsync(outcome.EntryId);
        }
        else if (args.Row.Tag is FirewallRuleRowTag firewallRule)
        {
            _ = OpenFirewallRulePropertiesAsync(firewallRule.IdentityEntryId);
        }
    }

    private void OnListSelectionChanged(object? sender, EventArgs args) => OnConsoleListSelectionChanged(_list);

    private void NavigateHistory(Stack<TreeNode> source, Stack<TreeNode> destination)
    {
        if (source.Count == 0)
        {
            return;
        }

        TreeNode? target = source.Pop();
        if (target is null || !IsInCapturedTree(target))
        {
            SyncNavigationButtons();
            return;
        }

        if (_currentNode is { } current)
        {
            destination.Push(current);
        }

        _restoringHistory = true;
        try
        {
            SelectTreeNode(target);
        }
        finally
        {
            _restoringHistory = false;
            SyncNavigationButtons();
        }
    }

    private void NavigateTo(TreeNode node, bool addHistory)
    {
        if (ReferenceEquals(node, _currentNode))
        {
            SyncNavigationButtons();
            return;
        }

        if (addHistory && _currentNode is { } current)
        {
            _back.Push(current);
            _forward.Clear();
        }

        _currentNode = node;
        SyncNavigationButtons();
        _pageRead = DisplayNodeAsync(node);
    }

    private void SelectTreeNode(TreeNode node)
    {
        if (!IsInCapturedTree(node))
        {
            return;
        }

        bool expanded = false;
        for (TreeNode? ancestor = node.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (!ancestor.IsExpanded)
            {
                ancestor.IsExpanded = true;
                expanded = true;
            }
        }

        if (expanded)
        {
            Shell.TreeContent.SetRoots([_root]);
        }

        Shell.TreeContent.SelectNode(node);
    }

    private bool IsInCapturedTree(TreeNode node)
    {
        for (TreeNode? current = node; current is not null; current = current.Parent)
        {
            if (ReferenceEquals(current, _root))
            {
                return true;
            }
        }

        return false;
    }

    private async Task DisplayNodeAsync(TreeNode node)
    {
        CancellationTokenSource cancellation = BeginPageRead(out int generation);
        CancellationToken token = cancellation.Token;
        SecpolTreeNodeInfo info = (SecpolTreeNodeInfo)node.Tag!;
        _currentProvider = null;
        _currentSnapshot = null;
        HideFirewallOverview();
        HideNetworkListPolicy();
        UpdateFrameDialogCommands();
        _pageTitle.Text = node.Name;
        Shell.StatusText = node.Name;

        bool firewallOverview = info.Page == SecpolPage.FirewallProfiles;
        if (firewallOverview)
        {
            BeginFirewallOverview(node);
        }
        else if (node.Children.Count > 0 && info.Page != SecpolPage.PublicKeyPolicies)
        {
            SetFolderColumns();
            _list.SetRows(node.Children.Select(child => new ConsoleListRow(child.Name) { Tag = child }));
            _pageStatus.Text = info.Page == SecpolPage.SecuritySettings
                ? SecpolStrings.Get("RootInventoryStatus")
                : string.Format(
                    CultureInfo.CurrentCulture,
                    SecpolStrings.Get(node.Children.Count == 1 ? "FolderStatusSingularFormat" : "FolderStatusPluralFormat"),
                    node.Children.Count);
            return;
        }

        if (info.Family is not (SecurityPolicyFamily.AccountPassword or SecurityPolicyFamily.AccountLockout or SecurityPolicyFamily.BasicAudit or
            SecurityPolicyFamily.AdvancedAudit or SecurityPolicyFamily.GlobalObjectAccessAudit or
            SecurityPolicyFamily.UserRights or SecurityPolicyFamily.SecurityOptions or SecurityPolicyFamily.AppLocker or
            SecurityPolicyFamily.SoftwareRestriction or SecurityPolicyFamily.PublicKey or
            SecurityPolicyFamily.NetworkList or
            SecurityPolicyFamily.LegacyIpSecurity or
            SecurityPolicyFamily.Firewall or SecurityPolicyFamily.ConnectionSecurity))
        {
            SetPolicyColumns(info.Family);
            _list.SetRows([]);
            _pageStatus.Text = SecpolStrings.Get("UnavailablePolicyStatus");
            return;
        }

        if (!firewallOverview)
        {
            SetPolicyColumns(info.Family);
            _list.SetRows([]);
            _pageStatus.Text = SecpolStrings.Get("LoadingPolicy");
        }
        try
        {
            ISecurityPolicyProvider provider = CreateProvider(info.Family.Value);
            SecurityPolicyFamilySnapshot snapshot = await provider.ReadAsync(
                new SecurityPolicyReadRequest(info.Family.Value, SecurityPolicyTarget.LocalMachine),
                token);
            if (!IsCurrentPage(node, generation, token))
            {
                return;
            }

            _currentProvider = provider;
            _currentSnapshot = snapshot;
            RenderSnapshotForNode(node, snapshot);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (SecurityPolicyException error)
        {
            if (!IsCurrentPage(node, generation, token))
            {
                return;
            }

            if (firewallOverview)
            {
                SetFirewallOverviewReadFailure(node, SafeReadError(error));
            }
            else
            {
                SetPolicyColumns(info.Family);
                _list.SetRows([]);
            }
            _pageStatus.Text = SafeReadError(error);
        }
        catch (Exception error)
        {
            if (!IsCurrentPage(node, generation, token))
            {
                return;
            }

            Log.Warn($"Security Policy read failed with {error.GetType().Name}.");
            if (firewallOverview)
            {
                SetFirewallOverviewReadFailure(node, SecpolStrings.Get("ReadFailureStatus"));
            }
            else
            {
                SetPolicyColumns(info.Family);
                _list.SetRows([]);
            }
            _pageStatus.Text = SecpolStrings.Get("ReadFailureStatus");
        }
    }

    private void RenderSnapshot(SecurityPolicyFamilySnapshot snapshot, TreeNode? node = null)
    {
        node ??= _currentNode;
        IEnumerable<SecurityPolicyEntryReadOutcome> visibleOutcomes = snapshot.Family switch
        {
            SecurityPolicyFamily.LegacyIpSecurity => snapshot.Entries.Where(outcome => LegacyIpSecurityPolicyProvider.IsPolicyEntry(outcome.EntryId)),
            SecurityPolicyFamily.BasicAudit => snapshot.Entries.Where(outcome => BasicAuditPolicyProvider.IsPolicyEntry(outcome.EntryId)),
            SecurityPolicyFamily.AppLocker => AppLockerOutcomes(snapshot, node),
            SecurityPolicyFamily.AdvancedAudit => snapshot.Entries.Where(outcome =>
                AdvancedAuditPolicyProvider.IsPolicyEntry(outcome.EntryId) &&
                string.Equals(AdvancedAuditPolicyProvider.GetGroupName(outcome.EntryId), node?.Name, StringComparison.Ordinal)),
            SecurityPolicyFamily.GlobalObjectAccessAudit => snapshot.Entries.Where(outcome => GlobalObjectAccessAuditPolicyProvider.IsPolicyEntry(outcome.EntryId)),
            SecurityPolicyFamily.SecurityOptions => snapshot.Entries.Where(outcome => SecurityOptionsPolicyProvider.IsPolicyEntry(outcome.EntryId)),
            SecurityPolicyFamily.SoftwareRestriction => snapshot.Entries.Where(outcome => SoftwareRestrictionPolicyProvider.IsPolicyEntry(outcome.EntryId)),
            SecurityPolicyFamily.NetworkList => snapshot.Entries.Where(outcome => NetworkListPolicyProvider.IsRuntimeNetworkEntry(outcome.EntryId)),
            SecurityPolicyFamily.PublicKey => snapshot.Entries.Where(outcome => PublicKeyPolicyProvider.IsEntryForNode(outcome.EntryId, node?.Name ?? string.Empty)),
            _ => snapshot.Entries,
        };
        SecurityPolicyEntryReadOutcome[] displayedOutcomes = visibleOutcomes.ToArray();
        IReadOnlyList<ConsoleListRow> rows = displayedOutcomes.Select(outcome =>
        {
            string caption = GetEntryCaption(snapshot.Family, outcome);

            if (snapshot.Family == SecurityPolicyFamily.LegacyIpSecurity)
            {
                return new ConsoleListRow(
                    caption,
                    SecpolStrings.Get("LegacyIpSecurityRowsUnavailable"),
                    SecpolStrings.Get("Unknown"),
                    SecpolStrings.Get("Unknown"))
                {
                    Tag = outcome,
                };
            }

            if (snapshot.Family == SecurityPolicyFamily.NetworkList)
            {
                NetworkListRuntimeValue? runtime = NetworkListPolicyProvider.GetRuntimeValue(outcome);
                return new ConsoleListRow(
                    caption,
                    runtime is null
                        ? StatusLabel(outcome.Status, outcome.Error?.NativeErrorCode?.Code)
                        : NetworkListStrings.FormatDescription(runtime))
                {
                    Tag = outcome,
                };
            }

            SecurityPolicyEntrySnapshot? entry = outcome.Entry;
            return new ConsoleListRow(
                caption,
                entry is null ? StatusLabel(outcome.Status) : ConfiguredValueLabel(entry.Configured, snapshot.Family, outcome.EntryId),
                entry is null ? StatusLabel(outcome.Status) : EffectiveValueLabel(entry.Effective, snapshot.Family, outcome.EntryId),
                StatusLabel(outcome.Status, outcome.Error?.NativeErrorCode?.Code))
            {
                Tag = outcome,
            };
        }).ToArray();

        SetPolicyColumns(snapshot.Family);
        _list.SetRows(rows, keepScroll: true);
        if (snapshot.Family == SecurityPolicyFamily.NetworkList)
        {
            RenderNetworkListPolicy(snapshot);
        }
        else
        {
            HideNetworkListPolicy();
        }
        SecurityPolicyEntryReadOutcome[] failures = displayedOutcomes
            .Where(outcome => snapshot.Family == SecurityPolicyFamily.BasicAudit
                ? outcome.Status != SecurityPolicyEntryReadStatus.Read
                : outcome.Status is SecurityPolicyEntryReadStatus.Denied or SecurityPolicyEntryReadStatus.Failed or
                    SecurityPolicyEntryReadStatus.Unknown or SecurityPolicyEntryReadStatus.Unsupported)
            .ToArray();
        string snapshotStatus = failures.Length switch
        {
            0 => SecpolStrings.Get("ProviderSnapshotStatus"),
            _ when failures.Length == displayedOutcomes.Length && failures.All(outcome => outcome.Status == SecurityPolicyEntryReadStatus.Denied) =>
                StatusLabel(SecurityPolicyEntryReadStatus.Denied, failures[0].Error?.NativeErrorCode?.Code),
            _ when failures.Length == displayedOutcomes.Length && failures.All(outcome => outcome.Status == SecurityPolicyEntryReadStatus.Failed) =>
                SafeReadError(failures[0].Error),
            _ => SecpolStrings.Get("PartialReadStatus"),
        };
        _pageStatus.Text = snapshot.Family switch
        {
            SecurityPolicyFamily.LegacyIpSecurity => LegacyIpSecurityPageStatus(displayedOutcomes),
            SecurityPolicyFamily.BasicAudit => BasicAuditPageStatus(snapshot, failures.Length > 0),
            SecurityPolicyFamily.AdvancedAudit => SecpolStrings.Get(failures.Length == 0
                ? "AdvancedAuditSourcesStatus"
                : "AdvancedAuditPartialStatus"),
            SecurityPolicyFamily.GlobalObjectAccessAudit => SecpolStrings.Get(failures.Length == 0
                ? "GlobalObjectAccessSourcesStatus"
                : "GlobalObjectAccessPartialStatus"),
            SecurityPolicyFamily.AppLocker => AppLockerStrings.Get(failures.Length == 0 ? "SnapshotStatus" : "PartialStatus"),
            SecurityPolicyFamily.NetworkList => NetworkListStrings.FormatPageStatus(snapshot),
            _ => snapshotStatus,
        };
        UpdateFrameDialogCommands();
    }

    private static IEnumerable<SecurityPolicyEntryReadOutcome> AppLockerOutcomes(
        SecurityPolicyFamilySnapshot snapshot,
        TreeNode? node)
    {
        if (node?.Tag is not SecpolTreeNodeInfo { AppLockerCollection: { } collection })
        {
            return [];
        }

        return snapshot.Entries.Where(outcome =>
            AppLockerPolicyProvider.TryGetCollection(outcome.EntryId, out AppLockerCollectionKind entryCollection) &&
            entryCollection == collection);
    }

    private void SetFolderColumns() => SetListColumns(_list,
    [
        new ConsoleListColumn("policy", SecpolStrings.Get("NameColumn"), 440),
    ]);

    private void SetPolicyColumns(SecurityPolicyFamily? family)
    {
        if (family is SecurityPolicyFamily.Firewall or SecurityPolicyFamily.ConnectionSecurity)
        {
            SetFirewallRuleColumns(family.Value);
            return;
        }

        if (family == SecurityPolicyFamily.NetworkList)
        {
            SetListColumns(_list,
            [
                new ConsoleListColumn("networkName", NetworkListStrings.Get("NetworkNameColumn"), 260),
                new ConsoleListColumn("description", NetworkListStrings.Get("DescriptionColumn"), 730),
            ]);
            return;
        }

        if (family == SecurityPolicyFamily.LegacyIpSecurity)
        {
            SetLegacyIpSecurityColumns();
            return;
        }

        SetListColumns(_list,
        [
            new ConsoleListColumn("policy", SecpolStrings.Get("PolicyColumn"), 300),
            new ConsoleListColumn(
                "configured",
                family is SecurityPolicyFamily.AccountPassword or SecurityPolicyFamily.AccountLockout or SecurityPolicyFamily.BasicAudit or SecurityPolicyFamily.UserRights or
                    SecurityPolicyFamily.AdvancedAudit or SecurityPolicyFamily.GlobalObjectAccessAudit or SecurityPolicyFamily.SecurityOptions or SecurityPolicyFamily.AppLocker
                    or SecurityPolicyFamily.SoftwareRestriction or SecurityPolicyFamily.PublicKey
                    ? SecpolStrings.Get("LocalGpoOverrideColumn")
                    : SecpolStrings.Get("ConfiguredColumn"),
                190),
            new ConsoleListColumn("effective", family == SecurityPolicyFamily.BasicAudit
                ? SecpolStrings.Get("BasicAuditEffectiveColumn")
                : SecpolStrings.Get("EffectiveColumn"), 190),
            new ConsoleListColumn("status", SecpolStrings.Get("StatusColumn"), 130),
        ]);
    }

    private void SetLegacyIpSecurityColumns() => SetListColumns(_list,
    [
        new ConsoleListColumn("policy", SecpolStrings.Get("NameColumn"), 300),
        new ConsoleListColumn("description", SecpolStrings.Get("LegacyIpSecurityDescriptionColumn"), 360),
        new ConsoleListColumn("assigned", SecpolStrings.Get("LegacyIpSecurityAssignedColumn"), 170),
        new ConsoleListColumn("last-modified", SecpolStrings.Get("LegacyIpSecurityModifiedColumn"), 190),
    ]);

    private static string ConfiguredValueLabel(
        SecurityPolicyConfiguredValue configured,
        SecurityPolicyFamily? family = null,
        string? entryId = null) => SecpolValueFormatter.Configured(configured, family, entryId);

    private static string EffectiveValueLabel(
        SecurityPolicyEffectiveValue effective,
        SecurityPolicyFamily? family = null,
        string? entryId = null) => SecpolValueFormatter.Effective(effective, family, entryId);

    private static string GetEntryCaption(SecurityPolicyFamily family, SecurityPolicyEntryReadOutcome outcome)
    {
        string entryId = outcome.EntryId;
        try
        {
            if (family == SecurityPolicyFamily.LegacyIpSecurity)
            {
                return SecpolStrings.Get(LegacyIpSecurityPolicyProvider.GetDisplayNameResourceKey(entryId));
            }

            if (family == SecurityPolicyFamily.NetworkList)
            {
                return NetworkListPolicyProvider.GetDisplayName(outcome);
            }

            if (family == SecurityPolicyFamily.AppLocker)
            {
                if (outcome.Entry?.Configured.Value is AppLockerRulePolicyValue configuredRule)
                {
                    return configuredRule.Name;
                }

                if (outcome.Entry?.Effective.Value is AppLockerRulePresenceValue { Name: { Length: > 0 } effectiveRule })
                {
                    return effectiveRule;
                }

                return AppLockerStrings.Get(AppLockerPolicyProvider.IsEnforcementEntry(entryId) ? "EnforcementMode"
                    : AppLockerPolicyProvider.IsCollectionSettingsEntry(entryId) ? "CollectionSettings"
                    : "UnsupportedRule");
            }

            if (family == SecurityPolicyFamily.BasicAudit)
            {
                return SecpolStrings.Get(BasicAuditPolicyProvider.GetDisplayNameResourceKey(entryId));
            }

            if (family == SecurityPolicyFamily.UserRights)
            {
                return SecpolStrings.Get(UserRightsPolicyProvider.GetDisplayNameResourceKey(entryId));
            }

            if (family == SecurityPolicyFamily.SecurityOptions)
            {
                return SecurityOptionsStrings.Get(SecurityOptionsPolicyProvider.GetDisplayNameResourceKey(entryId));
            }

            if (family == SecurityPolicyFamily.SoftwareRestriction)
            {
                return SoftwareRestrictionStrings.GetDisplayName(entryId, outcome.Entry);
            }

            if (family == SecurityPolicyFamily.PublicKey)
            {
                return PublicKeyStrings.Get(PublicKeyPolicyProvider.GetDisplayNameResourceKey(entryId));
            }

            if (family == SecurityPolicyFamily.AdvancedAudit)
            {
                return AdvancedAuditPolicyProvider.IsPolicyEntry(entryId)
                    ? SecpolStrings.Get(AdvancedAuditPolicyProvider.GetDisplayNameResourceKey(entryId))
                    : SecpolStrings.Get(GlobalObjectAccessResourceKey(entryId));
            }

            if (family == SecurityPolicyFamily.GlobalObjectAccessAudit)
            {
                return SecpolStrings.Get(GlobalObjectAccessResourceKey(entryId));
            }

            return AccountPolicyProvider.GetDisplayName(entryId);
        }
        catch (KeyNotFoundException)
        {
            return SecpolStrings.Get("Unsupported");
        }
    }

    private static string GlobalObjectAccessResourceKey(string entryId) => entryId switch
    {
        "global-object-access-audit.file" => "GlobalObjectAccessFileSystem",
        "global-object-access-audit.registry" => "GlobalObjectAccessRegistry",
        _ => throw new KeyNotFoundException($"No Global Object Access caption is mapped for '{entryId}'."),
    };

    private static string BasicAuditPageStatus(SecurityPolicyFamilySnapshot snapshot, bool hasReadFailures)
    {
        SecurityPolicyEntryReadOutcome? modeOutcome = snapshot.Entries
            .FirstOrDefault(outcome => outcome.EntryId == BasicAuditPolicyProvider.AuditingModeEntryId);
        string modeText = modeOutcome?.Entry?.Effective switch
        {
            { Availability: SecurityPolicyEffectiveValueAvailability.Available, Value: SecurityPolicyBooleanValue { Value: true } } =>
                SecpolStrings.Get("BasicAuditModeEnabled"),
            { Availability: SecurityPolicyEffectiveValueAvailability.Available, Value: SecurityPolicyBooleanValue { Value: false } } =>
                SecpolStrings.Get("BasicAuditModeDisabled"),
            { Availability: SecurityPolicyEffectiveValueAvailability.Denied } => SecpolStrings.Get("AccessDenied"),
            _ => SecpolStrings.Get("BasicAuditModeUnknown"),
        };
        string? modeErrorCode = modeOutcome?.Error?.NativeErrorCode?.Code;
        if (!string.IsNullOrWhiteSpace(modeErrorCode) && modeText == SecpolStrings.Get("BasicAuditModeUnknown"))
        {
            modeText = SecpolStrings.Format("BasicAuditErrorCodeFormat", modeText, modeErrorCode);
        }

        SecurityPolicyEntryReadOutcome? legacyOutcome = snapshot.Entries
            .FirstOrDefault(outcome => outcome.EntryId == BasicAuditPolicyProvider.LegacyPolicyOverrideEntryId);
        string legacyConfigured = legacyOutcome?.Entry?.Configured.Status switch
        {
            SecurityPolicyConfiguredValueStatus.Configured when legacyOutcome.Entry.Configured.Value is SecurityPolicyBooleanValue { Value: true } =>
                SecpolStrings.Get("BasicAuditLegacyConfiguredEnabled"),
            SecurityPolicyConfiguredValueStatus.Configured => SecpolStrings.Get("BasicAuditLegacyConfiguredDisabled"),
            SecurityPolicyConfiguredValueStatus.NotConfigured => SecpolStrings.Get("BasicAuditLegacyConfiguredAbsent"),
            SecurityPolicyConfiguredValueStatus.Denied => SecpolStrings.Get("AccessDenied"),
            _ => SecpolStrings.Get("BasicAuditLegacyConfiguredUnknown"),
        };
        string legacyText = legacyOutcome?.Entry?.Effective switch
        {
            { Availability: SecurityPolicyEffectiveValueAvailability.Available, Value: SecurityPolicyBooleanValue { Value: true } } =>
                SecpolStrings.Get("BasicAuditLegacyOverrideEnabled"),
            { Availability: SecurityPolicyEffectiveValueAvailability.Available, Value: SecurityPolicyBooleanValue { Value: false } } =>
                SecpolStrings.Get("BasicAuditLegacyOverrideDisabled"),
            _ when legacyOutcome?.Error?.NativeErrorCode?.Code == "RegistryValueAbsent" =>
                SecpolStrings.Get("BasicAuditLegacyOverrideAbsent"),
            { Availability: SecurityPolicyEffectiveValueAvailability.Denied } =>
                SecpolStrings.Get("BasicAuditLegacyOverrideDenied"),
            _ => SecpolStrings.Get("BasicAuditLegacyOverrideUnknown"),
        };

        string legacyErrorCode = legacyOutcome?.Error?.NativeErrorCode?.Code ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(legacyErrorCode) &&
            legacyErrorCode != "RegistryValueAbsent" &&
            legacyErrorCode != "LegacyAuditPolicyIgnored")
        {
            legacyText = SecpolStrings.Format("BasicAuditErrorCodeFormat", legacyText, legacyErrorCode);
        }

        string status = SecpolStrings.Format("BasicAuditSourceStatusFormat", modeText, legacyConfigured, legacyText);
        if (legacyText == SecpolStrings.Get("BasicAuditLegacyOverrideEnabled"))
        {
            status += " " + SecpolStrings.Get("BasicAuditLegacyOverrideWarning");
        }

        if (hasReadFailures)
        {
            status += " " + SecpolStrings.Get("PartialReadStatus");
        }

        return status;
    }

    private static string LegacyIpSecurityPageStatus(IReadOnlyList<SecurityPolicyEntryReadOutcome> outcomes)
    {
        SecurityPolicyEntryReadOutcome? outcome = outcomes.FirstOrDefault();
        string status = outcome?.Status switch
        {
            SecurityPolicyEntryReadStatus.Denied => SecpolStrings.Get("LegacyIpSecurityDeniedStatus"),
            SecurityPolicyEntryReadStatus.Failed => SecpolStrings.Get("LegacyIpSecurityFailedStatus"),
            SecurityPolicyEntryReadStatus.Unsupported => SecpolStrings.Get("LegacyIpSecurityUnsupportedStatus"),
            _ => SecpolStrings.Get("LegacyIpSecurityUnknownStatus"),
        };
        string? code = outcome?.Error?.NativeErrorCode?.Code;
        return string.IsNullOrWhiteSpace(code)
            ? status
            : SecpolStrings.Format("LegacyIpSecurityErrorCodeFormat", status, code);
    }

    private static string StatusLabel(SecurityPolicyEntryReadStatus status, string? nativeErrorCode = null)
    {
        string statusText = status switch
        {
            SecurityPolicyEntryReadStatus.Read => SecpolStrings.Get("Read"),
            SecurityPolicyEntryReadStatus.Unknown => SecpolStrings.Get("Unknown"),
            SecurityPolicyEntryReadStatus.Unsupported => SecpolStrings.Get("Unsupported"),
            SecurityPolicyEntryReadStatus.Denied => SecpolStrings.Get("AccessDenied"),
            SecurityPolicyEntryReadStatus.Failed => SecpolStrings.Get("Failed"),
            _ => SecpolStrings.Get("Unknown"),
        };

        return string.IsNullOrWhiteSpace(nativeErrorCode)
            ? statusText
            : statusText + string.Format(CultureInfo.CurrentCulture, SecpolStrings.Get("ErrorCodeSuffix"), nativeErrorCode);
    }

    private static string SafeReadError(SecurityPolicyException? error)
    {
        string status = SecpolStrings.Get("ReadFailureStatus");
        string? code = error?.NativeErrorCode?.Code;
        return string.IsNullOrWhiteSpace(code)
            ? status
            : string.Format(CultureInfo.CurrentCulture, SecpolStrings.Get("ErrorCodeFormat"), code);
    }

    private CancellationTokenSource BeginPageRead(out int generation)
    {
        CancelPageRead();
        var cancellation = new CancellationTokenSource();
        _pageCancellation = cancellation;
        generation = ++_pageGeneration;
        return cancellation;
    }

    private void CancelPageRead()
    {
        CancellationTokenSource? current = _pageCancellation;
        _pageCancellation = null;
        current?.Cancel();
        current?.Dispose();
        _pageGeneration++;
    }

    private bool IsCurrentPage(TreeNode node, int generation, CancellationToken token) =>
        !_closed && !token.IsCancellationRequested && generation == _pageGeneration && ReferenceEquals(_currentNode, node);

    private void SyncNavigationButtons()
    {
        Shell.Toolbar.SetButtonEnabled(ConsoleToolbarIds.Back, _back.Count > 0);
        Shell.Toolbar.SetButtonEnabled(ConsoleToolbarIds.Forward, _forward.Count > 0);
        Shell.Toolbar.SetButtonEnabled(ConsoleToolbarIds.UpOneLevel, _currentNode?.Parent is not null);
        Shell.Toolbar.SetButtonEnabled(ConsoleToolbarIds.Refresh, _currentNode is not null);
        UpdatePropertiesCommandState();
    }

    /// <summary>Raised when a write without a dialog has ended.</summary>
    public event EventHandler? WriteFinished;

    /// <summary>True while a write runs that no dialog shows. The window must stay open until it has ended.</summary>
    public bool IsWriteInProgress { get; private set; }

    /// <summary>Runs a write that no dialog shows, and keeps the window open for it.</summary>
    private async Task<SecurityPolicyApplyResult> HoldCloseAsync(Func<Task<SecurityPolicyApplyResult>> write)
    {
        IsWriteInProgress = true;
        try
        {
            return await write();
        }
        finally
        {
            IsWriteInProgress = false;
            WriteFinished?.Invoke(this, EventArgs.Empty);
        }
    }

    private void RequestExit() => ExitRequested?.Invoke(this, EventArgs.Empty);

    private void ScheduleSettingsSave()
    {
        // ApplySettings raises the change events of the shell while the saved values are only half applied.
        if (_settingsApplied)
        {
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
