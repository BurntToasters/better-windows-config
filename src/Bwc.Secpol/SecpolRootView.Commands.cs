using System.Reflection;
using Bwc.Core;
using Bwc.SecurityPolicy.SoftwareRestriction;
using Bwc.UI.Console.Frame;
using Bwc.UI.Console.Host;
using Bwc.UI.Console.List;
using Bwc.UI.Console.Shell;
using Bwc.UI.Dialogs;
using Bwc.UI.Menu;
using Bwc.UI.Tree;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace Bwc.Secpol;

/// <summary>The commands of the window: page commands, keys, Help, columns and context menus.</summary>
public sealed partial class SecpolRootView
{
    private const int RefreshCommandId = 200;
    private const int PropertiesCommandId = 201;
    private const int ExportListCommandId = 202;
    private const int HelpCommandId = 203;
    private const int TreeMenuWaitMilliseconds = 1500;

    private readonly ConsoleContextMenu _contextMenu = new();
    private readonly List<(int Id, string Text)> _pageCommands = [];
    private readonly HashSet<int> _shownPageCommands = [];
    private ConsoleColumnChoice _columnChoice = ConsoleColumnChoice.Default;

    /// <summary>The read of the page that was opened last.</summary>
    private Task _pageRead = Task.CompletedTask;

    /// <summary>Adds the commands that only some pages have. Each page shows its own ones.</summary>
    private void AddPageCommands()
    {
        AddPageCommand(FirewallNewRuleCommandId, SecpolStrings.Get("FirewallNewRule"), "\uE710", "SecpolFirewallNewRule");
        AddPageCommand(FirewallEnableRuleCommandId, SecpolStrings.Get("FirewallEnableRule"), "\uE73E", "SecpolFirewallEnableRule");
        AddPageCommand(FirewallDisableRuleCommandId, SecpolStrings.Get("FirewallDisableRule"), "\uE712", "SecpolFirewallDisableRule");
        AddPageCommand(FirewallDeleteRuleCommandId, SecpolStrings.Get("FirewallDeleteRule"), "\uE74D", "SecpolFirewallDeleteRule");
        AddPageCommand(AppLockerNewRuleCommandId, AppLockerStrings.Get("NewRule"), "\uE710", "SecpolAppLockerNewRule");
        AddPageCommand(SoftwareRestrictionCreateCommandId, SoftwareRestrictionStrings.Get("CreatePolicies"), "\uE710", "SecpolSoftwareRestrictionCreate");
        AddPageCommand(SoftwareRestrictionNewPathCommandId, SoftwareRestrictionStrings.Get("NewPathRule"), "\uE710", "SecpolSoftwareRestrictionNewPathRule");
        AddPageCommand(SoftwareRestrictionNewHashCommandId, SoftwareRestrictionStrings.Get("NewHashRule"), "\uE710", "SecpolSoftwareRestrictionNewHashRule");
        AddPageCommand(SoftwareRestrictionNewZoneCommandId, SoftwareRestrictionStrings.Get("NewZoneRule"), "\uE710", "SecpolSoftwareRestrictionNewZoneRule");
    }

    private void AddPageCommand(int id, string text, string glyph, string idText)
    {
        Shell.Toolbar.AddExtensionButton(id, text, glyph, toolTip: text, idText: idText, toggle: false);
        Shell.Toolbar.SetButtonVisible(id, false);
        _pageCommands.Add((id, text));
    }

    /// <summary>Shows a page command in the toolbar and the context menus. A hidden command is always disabled.</summary>
    private void SetPageCommand(int id, bool visible, bool enabled)
    {
        _ = visible ? _shownPageCommands.Add(id) : _shownPageCommands.Remove(id);
        Shell.Toolbar.SetButtonVisible(id, visible);
        Shell.Toolbar.SetButtonEnabled(id, visible && enabled);
    }

    private void RunCommand(int id)
    {
        switch (id)
        {
            case ConsoleToolbarIds.Back:
                NavigateHistory(_back, _forward);
                break;
            case ConsoleToolbarIds.Forward:
                NavigateHistory(_forward, _back);
                break;
            case ConsoleToolbarIds.UpOneLevel when _currentNode?.Parent is { } parent:
                SelectTreeNode(parent);
                break;
            case ConsoleToolbarIds.Refresh:
                RefreshPage();
                break;
            case ConsoleToolbarIds.ExportList:
                RunSecpolExportList();
                break;
            case ConsoleToolbarIds.Properties:
                OpenSelectedPolicyPropertiesAsync().Forget("Security Policy properties");
                break;
            case ConsoleToolbarIds.Help:
                RunHelpTopics();
                break;
            case FirewallNewRuleCommandId:
                OpenFirewallRuleWizardAsync().Forget("firewall rule wizard");
                break;
            case FirewallEnableRuleCommandId:
                SetSelectedFirewallRuleEnabledAsync(true).Forget("firewall rule command");
                break;
            case FirewallDisableRuleCommandId:
                SetSelectedFirewallRuleEnabledAsync(false).Forget("firewall rule command");
                break;
            case FirewallDeleteRuleCommandId:
                DeleteSelectedFirewallRuleAsync().Forget("firewall rule command");
                break;
            case AppLockerNewRuleCommandId:
                OpenAppLockerNewRuleAsync().Forget("AppLocker rule editor");
                break;
            case SoftwareRestrictionCreateCommandId:
                CreateSoftwareRestrictionPoliciesAsync().Forget("Software Restriction Policies creation");
                break;
            case SoftwareRestrictionNewPathCommandId:
                OpenSoftwareRestrictionNewRuleAsync(SoftwareRestrictionRuleKind.Path).Forget("Software Restriction rule editor");
                break;
            case SoftwareRestrictionNewHashCommandId:
                OpenSoftwareRestrictionNewRuleAsync(SoftwareRestrictionRuleKind.Hash).Forget("Software Restriction rule editor");
                break;
            case SoftwareRestrictionNewZoneCommandId:
                OpenSoftwareRestrictionNewRuleAsync(SoftwareRestrictionRuleKind.Zone).Forget("Software Restriction rule editor");
                break;
        }
    }

    /// <summary>
    /// Reads the shown page again. Not while a dialog or a write has the page: a list must not change behind an editor, and
    /// a read during a write can show the policy of before it.
    /// </summary>
    private void RefreshPage()
    {
        if (_currentNode is { } node && !_modalSlot.IsReserved)
        {
            DisplayNodeAsync(node).Forget("Security Policy page read");
        }
    }

    // ---- keys ---------------------------------------------------------------------------------------

    /// <summary>F5 reads the page again, F1 is Help and Alt+Enter opens the properties of the selected row.</summary>
    private void OnViewPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || IsDown(VirtualKey.Control) || IsDown(VirtualKey.Shift) ||
            _modalSlot.IsReserved || _contextMenu.IsAnyMenuOpen(XamlRoot))
        {
            return;
        }

        bool alt = IsDown(VirtualKey.Menu);
        int? command = e.Key switch
        {
            VirtualKey.F5 when !alt => ConsoleToolbarIds.Refresh,
            VirtualKey.F1 when !alt => ConsoleToolbarIds.Help,
            VirtualKey.Enter when alt && Shell.Toolbar.IsButtonEnabled(ConsoleToolbarIds.Properties) => ConsoleToolbarIds.Properties,
            _ => null,
        };
        if (command is not { } id)
        {
            return;
        }

        e.Handled = true;

        // A key that is held down runs the command once.
        if (!e.KeyStatus.WasKeyDown)
        {
            RunCommand(id);
        }
    }

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    // ---- context menus ------------------------------------------------------------------------------

    private void OnContextMenuRequested(object? sender, ConsoleContextMenuEventArgs args)
    {
        if (args.Pane == ConsolePane.Tree)
        {
            ShowTreeMenuAsync(args.Node, args.Position).Forget("Security Policy tree menu");
        }
        else if (args is { Pane: ConsolePane.Result, FromKeyboard: true })
        {
            FocusedList().RaiseContextAtFocus();
        }
        else if (args is { Pane: ConsolePane.Result, Position: { } position })
        {
            ShowContextMenu(Shell, position, forRow: false);
        }
    }

    private async Task ShowTreeMenuAsync(TreeNode? node, Point? position)
    {
        // The commands work on the shown page, so a node that is clicked becomes the page first. Which commands it has is
        // known after its read. A slow read does not hold the menu back for long.
        if (node is not null && !ReferenceEquals(node, _currentNode))
        {
            SelectTreeNode(node);
            _ = await Task.WhenAny(_pageRead, Task.Delay(TreeMenuWaitMilliseconds));
            if (!ReferenceEquals(node, _currentNode))
            {
                return;
            }
        }

        ShowContextMenu(position is null ? Shell.TreeContent : Shell, position ?? new Point(24, 24), forRow: false);
    }

    private void OnListContextMenuRequested(object? sender, ConsoleListContextEventArgs args)
    {
        if (sender is ConsoleList list)
        {
            ShowContextMenu(list, args.Position ?? new Point(8, 8), forRow: args.Row is not null);
        }
    }

    /// <summary>The list with the keyboard focus. The result pane can show two lists at a time.</summary>
    private ConsoleList FocusedList()
    {
        for (DependencyObject? element = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
             element is not null;
             element = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(element))
        {
            if (element is ConsoleList list)
            {
                return list;
            }
        }

        return ActiveList();
    }

    private void ShowContextMenu(FrameworkElement target, Point position, bool forRow)
    {
        if (_closed || _modalSlot.IsReserved)
        {
            return;
        }

        bool canOpenProperties = Shell.Toolbar.IsButtonEnabled(ConsoleToolbarIds.Properties);
        List<ClassicCommandItem> items =
        [
            .. _pageCommands.Where(command => _shownPageCommands.Contains(command.Id)).Select(command =>
                ClassicMenuBuilder.Command(command.Text, command.Id, Shell.Toolbar.IsButtonEnabled(command.Id), invoke: () => RunCommand(command.Id))),
        ];
        if (items.Count > 0)
        {
            items.Add(ClassicCommandItem.Separator);
        }

        items.Add(ClassicMenuBuilder.Command(SecpolStrings.Get("ContextMenuRefresh"), RefreshCommandId, true, invoke: RefreshPage));
        items.Add(ClassicMenuBuilder.Command(SecpolStrings.Get("ContextMenuExportList"), ExportListCommandId, true, invoke: RunSecpolExportList));
        if (forRow)
        {
            items.Add(ClassicCommandItem.Separator);
            items.Add(ClassicMenuBuilder.Command(
                SecpolStrings.Get("ContextMenuProperties"),
                PropertiesCommandId,
                canOpenProperties,
                invoke: () => RunCommand(ConsoleToolbarIds.Properties)));
        }

        items.Add(ClassicCommandItem.Separator);
        items.Add(ClassicMenuBuilder.Command(SecpolStrings.Get("ContextMenuHelp"), HelpCommandId, true, invoke: RunHelpTopics));
        _ = _contextMenu.Show(items, target, position, XamlRoot, _ => { }, Log.Warn);
    }

    // ---- columns ------------------------------------------------------------------------------------

    /// <summary>
    /// Sets the columns of a list. A list that gets new columns also gets the choice of the user. A list that keeps its columns
    /// keeps its order and widths, so a read does not undo what the user dragged.
    /// </summary>
    private void SetListColumns(ConsoleList list, ConsoleListColumn[] columns)
    {
        bool sameColumns = list.Columns.Count == columns.Length &&
            list.Columns.All(column => columns[column.Index].Id == column.Id && columns[column.Index].Header == column.Header);
        list.SetColumns(columns);
        if (!sameColumns && !_columnChoice.IsDefault)
        {
            _columnChoice.ApplyTo(list);
        }
    }

    private void ApplyColumnChoice()
    {
        if (!_columnChoice.IsDefault)
        {
            foreach (ConsoleList list in new[] { _list, _profileOverview, _networkListPolicyList })
            {
                _columnChoice.ApplyTo(list);
            }
        }
    }

    private void RunColumns()
    {
        if (!_closed && TryGetOwnerHandle(this, out nint owner) && _modalSlot.TryReserve(() => !_closed))
        {
            ChooseColumnsAsync(owner, ActiveList()).Forget("Security Policy columns");
        }
    }

    private async Task ChooseColumnsAsync(nint owner, ConsoleList list)
    {
        UpdateFrameDialogCommands();
        try
        {
            var dialog = new ConsoleColumnsDialog(list.Columns);
            if (await dialog.ShowAsync(owner) && dialog.Result is { } result && !_closed)
            {
                _columnChoice = _columnChoice.Replace(result, [.. list.Columns.Select(column => column.Id)]);

                // The list that was chosen for also needs the default choice, to show a hidden column again.
                _columnChoice.ApplyTo(list);
                ApplyColumnChoice();
                ScheduleSettingsSave();
            }
        }
        finally
        {
            _ = _modalSlot.Release();
            UpdateFrameDialogCommands();
        }
    }

    // ---- help ---------------------------------------------------------------------------------------

    private void RunHelpTopics() => OpenAddress("HelpUri", "Help Topics requested");

    private void RunWebSite() => OpenAddress("ProjectUri", "Project site requested");

    /// <summary>Opens a fixed address of the app in the browser. A test build only says that it was asked to.</summary>
    private void OpenAddress(string addressKey, string testStatus)
    {
#if BWC_E2E
        _ = addressKey;
        Shell.StatusText = testStatus;
#else
        _ = testStatus;
        if (!TryStartUri(SecpolStrings.Get(addressKey)) &&
            TryGetOwnerHandle(this, out nint owner) && _modalSlot.TryReserve(() => !_closed))
        {
            ShowHelpErrorAsync(owner).Forget("Security Policy help error");
        }
#endif
    }

#if !BWC_E2E
    private static bool TryStartUri(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        try
        {
            using System.Diagnostics.Process? process = System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });

            // The browser can take the address over in a process that already runs, and then there is no new one.
            return true;
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            Log.Warn("Security Policy Help could not open its address: " + error.Message);
            return false;
        }
    }

    private async Task ShowHelpErrorAsync(nint owner)
    {
        try
        {
            await ShowErrorAsync(owner, WindowTitle, SecpolStrings.Get("HelpOpenFailed"));
        }
        finally
        {
            _ = _modalSlot.Release();
            UpdateFrameDialogCommands();
        }
    }
#endif

    private void RunAbout()
    {
        if (!TryGetOwnerHandle(this, out nint owner) || !_modalSlot.TryReserve(() => !_closed))
        {
            return;
        }

        // The menu command returns before the modal box opens, so its caller is not held until the box closes.
        if (!DispatcherQueue.TryEnqueue(() => ShowAbout(owner)))
        {
            _ = _modalSlot.Release();
            UpdateFrameDialogCommands();
        }
    }

    private void ShowAbout(nint owner)
    {
        try
        {
            if (!_closed)
            {
                string text = ShellAboutBox.BuildText(
                    Assembly.GetEntryAssembly() ?? typeof(SecpolRootView).Assembly,
                    () => SecpolStrings.Get("AboutVersionFormat"),
                    () => SecpolStrings.Get("AboutUnknownVersion"));
                _ = ShellAboutBox.Show(owner, WindowTitle, text, Environment.ProcessPath ?? string.Empty, "Security Policy");
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"The About box of Security Policy failed ({error.GetType().Name}).");
        }
        finally
        {
            _ = _modalSlot.Release();
            UpdateFrameDialogCommands();
        }
    }
}
