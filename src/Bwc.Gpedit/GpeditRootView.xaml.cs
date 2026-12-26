using System.Runtime.InteropServices;
using Bwc.Core;
using Bwc.UI.Console.Host;
using Bwc.UI.Console.List;
using Bwc.UI.Console.Shell;
using Bwc.UI.Menu;
using Bwc.UI.Theme;
using Bwc.UI.Tree;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Gpedit;

/// <summary>
/// The Local Group Policy Editor content: the shared console frame (menu bar, toolbar, tree, result pane, status bar) with
/// the editor's tree and result list (GpeditRootView.Editor.cs). This file keeps the frame wiring: the view menu, the
/// navigation history and its toolbar buttons, the theme and Exit. The Action menu, the context menus, the keys and
/// Help are in GpeditRootView.Commands.cs, and the reload that Refresh starts is in GpeditRootView.Reload.cs. In the E2E
/// flavor BWC_E2E_GPEDIT_HOST=console-frame selects the placeholder frame host instead (GpeditRootView.E2EFrame.cs),
/// which the Console_* tests drive.
/// </summary>
public sealed partial class GpeditRootView : UserControl
{
    // Menu ids of the view's own entries, outside the frame's ids (ConsoleCommandIds). The editor commands are in
    // GpeditRootView.Commands.cs.
#if BWC_E2E
    private const int ExtraFileCommand = 1100;
    private const int ViewListCommand = ConsoleViewStateBinder.ListCommandId;
    private const int SaveStateCommand = 1200;
    private const int RestoreStateCommand = 1201;
    private const int WrapperGcCommand = 1202;
    private const int FileSmallIconsCommand = 1210;
#endif
    private const uint WmClose = 0x0010;

    private readonly ConsoleNavigationHistory<TreeNode> _history = new();
    private readonly ConsoleList _list = new();
    private readonly Bwc.UI.Console.Extended.ConsoleExtendedView _extended = new();

#if BWC_E2E
    private bool _frameMode;
#endif

    public GpeditRootView()
    {
        InitializeComponent();
        _frameCommands = new ConsoleFrameCommands(this);

        // The palette is pinned on RootGrid, as the other tools do, so this UserControl root keeps no
        // RequestedTheme and its ActualTheme follows Windows. A change of the effective Windows theme
        // raises ActualThemeChanged here, and the palette re-reads. BwcTheme.Changed is static, so it is
        // subscribed while the view is loaded only.
        ApplyTheme();
        ActualThemeChanged += OnActualThemeChanged;
        Loaded += OnViewLoaded;
        Unloaded += OnViewUnloaded;
        PreviewKeyDown += OnViewPreviewKeyDown;

#if BWC_E2E
        _frameMode = string.Equals(Environment.GetEnvironmentVariable("BWC_E2E_GPEDIT_HOST"), "console-frame", StringComparison.Ordinal);
#endif

        Shell.SetMenuExtensions(CreateMenuExtensions());
        if (IsEditorHost)
        {
            // Classic hides the Properties button (TOOL-009); Edit stays in the Action menu, the policy row menu and Alt+Enter.
            Shell.Toolbar.SetButtonVisible(ConsoleToolbarIds.Properties, false);
            PrepareFilterMenus();
            ClassicMenuBuilder.SetCommandVisible(Shell.MenuBar, EditCommand, false);
            ClassicMenuBuilder.SetCommandVisible(Shell.MenuBar, AddRemoveTemplatesCommand, false);
            Shell.Toolbar.AddExtensionButton(
                FilterToolbarId,
                GpeditStrings.Commands("GpeditToolbarFilter"),
                FilterToolbarGlyph,
                null,
                idText: "Filter",
                toggle: true);
            Shell.Toolbar.SetButtonVisible(FilterToolbarId, false);
        }

        Shell.ToolbarCommandInvoked += OnToolbarCommand;
        Shell.ContextMenuRequested += OnContextMenuRequested;
        Shell.ViewChanged += (_, _) => SyncViewChecks();

#if BWC_E2E
        if (_frameMode)
        {
            InitializeFrameHost();
            return;
        }
#endif

        InitializeEditor();
    }

    private void ApplyTheme()
    {
        RootGrid.RequestedTheme = BwcTheme.ElementThemeFor(BwcTheme.Current);
    }

    private void OnThemeChanged(object? sender, EventArgs e) => ApplyTheme();

    private void OnActualThemeChanged(FrameworkElement sender, object args) => BwcTheme.RefreshSystem();

    private void OnViewLoaded(object sender, RoutedEventArgs e)
    {
        BwcTheme.Changed -= OnThemeChanged;
        BwcTheme.Changed += OnThemeChanged;
        ApplyTheme();
    }

    private void OnViewUnloaded(object sender, RoutedEventArgs e)
    {
        BwcTheme.Changed -= OnThemeChanged;
    }

    /// <summary>True for the real editor, false for the E2E console frame host.</summary>
    private bool IsEditorHost
    {
        get
        {
#if BWC_E2E
            return !_frameMode;
#else
            return true;
#endif
        }
    }

    private ConsoleMenuExtensions CreateMenuExtensions()
    {
        var file = new List<ClassicCommandItem>();
#if BWC_E2E
        // E2E only: a File entry whose access key is the one of Exit, to prove that the host's entry wins it.
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BWC_E2E_CONSOLE_COLLIDE")))
        {
            file.Add(ClassicMenuBuilder.Command(
                "E&xtra",
                ExtraFileCommand,
                isEnabled: true,
                invoke: () => Shell.StatusText = "Xtra"));
        }

        // E2E only: a File entry with the same text as a View radio, for the action lookup test (see menus.md).
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BWC_E2E_MENU_GC")))
        {
            file.Add(ClassicMenuBuilder.Command(
                "S&mall Icons",
                FileSmallIconsCommand,
                isEnabled: true,
                invoke: () => Shell.StatusText = "File SmallIcons ran"));
        }
#endif

        // The four view modes. Add/Remove Columns and Customize View are the frame's.
        List<ClassicCommandItem> view = ViewModeItems();

        // After the modes and the frame's separator, right before Customize View.
        var viewTail = new List<ClassicCommandItem>();
        if (IsEditorHost)
        {
            // The filter entries and a separator that hides with them sit between the view modes and Customize View.
            viewTail.AddRange(FilterItems());
            viewTail.Add(ClassicCommandItem.Separator);
        }
#if BWC_E2E
        // E2E only: save and restore the list state through the host, to exercise GetState and ApplyState.
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BWC_E2E_CONSOLE_STATE_MENU")))
        {
            viewTail.Add(ClassicMenuBuilder.Command("E2E Sa&ve State", SaveStateCommand, true, invoke: SaveListState));
            viewTail.Add(ClassicMenuBuilder.Command("E2E &Restore State", RestoreStateCommand, true, invoke: RestoreListState));
        }

        // E2E only: drops every reference to the menu item wrappers and collects them, to prove the menu keyboard does not
        // depend on a wrapper staying alive.
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BWC_E2E_MENU_GC")))
        {
            viewTail.Add(ClassicMenuBuilder.Command("E2E Wra&pper GC", WrapperGcCommand, true, invoke: CollectMenuWrappers));
        }
#endif

        // The Action popup: the editor's entries, the frame's Export List, then the separator and Help.
        List<ClassicCommandItem> action = IsEditorHost ? BuildActionBarItems() : [];
        int tailStart = Math.Max(0, action.Count - 2);
        return new ConsoleMenuExtensions
        {
            FileEntries = file,
            ActionEntries = action.GetRange(0, tailStart),
            ActionTailEntries = action.GetRange(tailStart, action.Count - tailStart),
            ViewEntries = view,
            ViewTailEntries = viewTail,
            Exit = RequestClose,
            AddRemoveColumns = RunColumns,
            CustomizeView = RunCustomize,
            ExportList = RunExport,
            HelpTopics = IsEditorHost ? RunHelp : null,
            Options = RunOptions,
            WebSite = RunWebSite,
            About = RunAbout,
            SnapInAbout = IsEditorHost ? RunSnapInAbout : null,
            SnapInAboutText = IsEditorHost ? GpeditStrings.Commands("GpeditCommandSnapInAbout") : null,
        };
    }

    /// <summary>The four view mode entries, radio items of one group, for the View menu and the list menu.</summary>
    private List<ClassicCommandItem> ViewModeItems() => ConsoleViewStateBinder.CreateViewModeItems(
        mode => GpeditStrings.Commands(mode switch
        {
            ConsoleListViewMode.LargeIcons => "GpeditCommandViewLargeIcons",
            ConsoleListViewMode.SmallIcons => "GpeditCommandViewSmallIcons",
            ConsoleListViewMode.List => "GpeditCommandViewList",
            _ => "GpeditCommandViewDetail",
        }),
        SetViewMode);

    /// <summary>Sets the view mode. The menu keyboard returns focus to where it was before the menu was entered.</summary>
    private void SetViewMode(ConsoleListViewMode mode)
    {
        _list.ViewMode = mode;
    }

    private void SyncViewChecks() => ConsoleViewStateBinder.SyncViewModeChecks(Shell.MenuBar, _list.ViewMode);

    private void OnTreeSelectionChanged(object? sender, TreeNodeEventArgs e)
    {
        _history.RecordSelection(e.Node);

#if BWC_E2E
        if (_frameMode)
        {
            UpdateToolbarStates();
            UpdateDescription();
            return;
        }
#endif

        ShowNode(e.Node);
        UpdateToolbarStates();
    }

    private void UpdateToolbarStates()
    {
        ConsoleToolbar toolbar = Shell.Toolbar;
        toolbar.SetButtonEnabled(ConsoleToolbarIds.Back, _history.CanGoBack);
        toolbar.SetButtonEnabled(ConsoleToolbarIds.Forward, _history.CanGoForward);
        toolbar.SetButtonEnabled(ConsoleToolbarIds.UpOneLevel, Shell.TreeContent.SelectedNode?.Parent is not null);
        toolbar.SetButtonEnabled(ConsoleToolbarIds.Refresh, true);
        if (IsEditorHost)
        {
            toolbar.SetButtonEnabled(ConsoleToolbarIds.Properties, TryGetSelectedPolicy(out _, out _));
            toolbar.SetButtonEnabled(ConsoleToolbarIds.Help, true);
        }
        else
        {
            toolbar.SetButtonEnabled(ConsoleToolbarIds.Properties, Shell.TreeContent.SelectedNode is not null);
        }
    }

    private void OnToolbarCommand(object? sender, ConsoleToolbarEventArgs e)
    {
        if (e.Id == ConsoleToolbarIds.ExportList)
        {
            RunExport();
            return;
        }

        if (IsEditorHost)
        {
            switch (e.Id)
            {
                case ConsoleToolbarIds.Back:
                    RunBack();
                    break;
                case ConsoleToolbarIds.Forward:
                    RunForward();
                    break;
                case ConsoleToolbarIds.UpOneLevel:
                    RunUp();
                    break;
                case ConsoleToolbarIds.Properties:
                    RunEdit();
                    break;
                case ConsoleToolbarIds.Refresh:
                    RunRefresh();
                    break;
                case ConsoleToolbarIds.Help:
                    RunHelp();
                    break;
                case FilterToolbarId:
                    RunToggleFilter();
                    break;
            }

            return;
        }

#if BWC_E2E
        switch (e.Id)
        {
            case ConsoleToolbarIds.Back when _history.CanGoBack:
                Navigate(_history.Index - 1);
                break;
            case ConsoleToolbarIds.Forward when _history.CanGoForward:
                Navigate(_history.Index + 1);
                break;
            case ConsoleToolbarIds.Refresh:
                RefreshE2ERows();
                break;
        }

        Shell.StatusText = "Command: " + CommandName(e.Id);
#endif
    }

    private void RunBack()
    {
        if (_history.CanGoBack)
        {
            RecordCommand(CommandBack);
            Navigate(_history.Index - 1);
        }
    }

    private void RunForward()
    {
        if (_history.CanGoForward)
        {
            RecordCommand(CommandForward);
            Navigate(_history.Index + 1);
        }
    }

    private void RunUp()
    {
        if (Shell.TreeContent.SelectedNode?.Parent is { } parent)
        {
            RecordCommand(CommandUp);
            Shell.TreeContent.SelectNode(parent);
        }
    }

    /// <summary>
    /// Selects the history entry. A node that the tree cannot show (an ancestor was collapsed since) leaves the selection
    /// where it was and drops the entry, so the buttons never point at a step that does nothing.
    /// </summary>
    private void Navigate(int index)
    {
        _ = _history.Navigate(
            index,
            () => Shell.TreeContent.SelectedNode,
            node => Shell.TreeContent.SelectNode(node),
            (target, before) => Log.Warn($"The history entry '{target.Name}' could not be shown and was dropped (selected: {before?.Name})."));

        UpdateToolbarStates();
    }

    private void OnContextMenuRequested(object? sender, ConsoleContextMenuEventArgs e)
    {
        // The shell sees the context keys first. The list knows the focused row, so the key goes to it and it raises
        // the one request that the list's own handler answers.
        if (e.Pane == ConsolePane.Result && e.FromKeyboard)
        {
            _list.RaiseContextAtFocus();
            return;
        }

#if BWC_E2E
        if (_frameMode)
        {
            string source = e.FromKeyboard ? "key" : "pointer";
            string node = e.Node is null ? string.Empty : $" node={e.Node.Name}";
            _contextRequests++;
            Shell.StatusText = $"Context menu: pane={e.Pane} source={source}{node} n={_contextRequests}";
            return;
        }
#endif

        if (e.Pane == ConsolePane.Tree)
        {
            ShowTreeContextMenu(e);
        }
        else if (e.Pane == ConsolePane.Result && !e.FromKeyboard && _placeholderShown)
        {
            // A placeholder page has no list to hit, so the shell's right click on the result pane is the empty area (CTX-004).
            OnEditorListContext(this, new ConsoleListContextEventArgs(ConsoleListContextArea.Background, null, null, fromKeyboard: false));
        }
    }

    /// <summary>File > Exit closes the window the way its close button does.</summary>
    private void RequestClose()
    {
        if (XamlRoot?.ContentIslandEnvironment is { } environment)
        {
            _ = PostMessageW(Win32Interop.GetWindowFromWindowId(environment.AppWindowId), WmClose, 0, 0);
        }
    }

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);
}
