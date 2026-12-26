using Bwc.Core;
using Bwc.Regedit.Commands;
using Bwc.Regedit.Controllers;
using Bwc.Regedit.Dialogs;
using Bwc.Regedit.Registry;
using Bwc.Registry;
using Bwc.UI.List;
using Bwc.UI.Shell;
using Bwc.UI.Theme;
using Bwc.UI.Tree;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.System;
using Windows.UI.Core;

namespace Bwc.Regedit;

/// <summary>The Registry Editor content: classic shell plus the full RT_MENU 103 command table.</summary>
public sealed partial class RegeditRootView : UserControl, IRegeditEditCommands
{
    private readonly RegeditContext _context;
    private readonly ViewCommands _viewCommands;
    private readonly KeyCommands _keyCommands;
    private readonly ValueCommands _valueCommands;
    private readonly ImportExportCommands _importExport;
    private readonly FindController _findController;
    private readonly FavoritesController _favoritesController;
    private readonly HiveRemoteCommands _hiveRemote;
    private readonly PrintController _printController;
    private readonly PersistenceController _persistence;
    private readonly ContextMenuController _contextMenus;
    private int _suggestionGeneration;

    public RegeditRootView()
    {
        RegistryStore store = CreateStore();
        var treeSource = new RegistryTreeSource(store.Reader);
        var valueSource = new RegistryValueSource(store.Reader);
        var favorites = new FavoritesStore();
        var finder = new RegistryFinder(store.Reader);
        IReadOnlyList<RegistryPath>? findRoots = FindController.ResolveFindRoots();

        InitializeComponent();

        var loader = new ResourceLoader(ResourceLoader.GetDefaultResourceFilePath(), RegeditStrings.ResourceMap);
        _context = new RegeditContext(
            Shell,
            new MessageCatalog(loader),
            store,
            treeSource,
            valueSource,
            favorites,
            finder,
            findRoots);
        _keyCommands = new KeyCommands(_context);
        _valueCommands = new ValueCommands(_context);
        _viewCommands = new ViewCommands(_context, _keyCommands, _valueCommands);
        _importExport = new ImportExportCommands(_context);
        _findController = new FindController(_context);
        _favoritesController = new FavoritesController(_context);
        _hiveRemote = new HiveRemoteCommands(_context);
        _printController = new PrintController(_context);
        _persistence = new PersistenceController(_context, _findController, _viewCommands);
        _contextMenus = new ContextMenuController(
            _context,
            this,
            _importExport,
            _hiveRemote,
            _keyCommands,
            _valueCommands);

        var commands = RegeditMenu.Create(
            loader,
            Shell,
            this,
            () => ExitRequested?.Invoke(this, EventArgs.Empty),
            Import,
            Export,
            displayBinaryData: DisplayBinaryData,
            addFavorite: AddFavorite,
            removeFavorite: RemoveFavorite,
            permissions: Permissions,
            print: Print,
            loadHive: LoadHive,
            unloadHive: UnloadHive,
            connectNetworkRegistry: ConnectNetworkRegistry,
            disconnectNetworkRegistry: DisconnectNetworkRegistry,
            font: ShowFont,
            about: ShowAbout,
            setTheme: SetTheme);
        RegeditMenu.Populate(Shell.MenuBar, commands);
        _favoritesController.ReloadOnStartup();

        Shell.TreeContent.SelectionChanged += OnTreeSelectionChanged;
        Shell.TreeContent.RenameRequested += OnTreeRenameRequested;
        Shell.ListContent.SelectionChanged += OnListSelectionChanged;
        Shell.ListContent.RenameRequested += OnListRenameRequested;
        Shell.ListContent.RowActivated += OnListRowActivated;
        Shell.TreeContent.ContextRequested += OnTreeContextRequested;
        Shell.TreeContent.DeleteRequested += OnTreeDeleteRequested;
        Shell.TreeContent.CopyKeyNameRequested += OnCopyKeyNameRequested;
        Shell.TreeContent.ExpandFailed += OnTreeExpandFailed;
        _context.BecameIdle += OnBecameIdle;
        Shell.ListContent.ContextRequested += OnListContextRequested;
        Shell.ListContent.DeleteRequested += OnListDeleteRequested;

        // Delete, Rename, and the Edit menu act on the pane that has focus. When the menu bar has focus,
        // the last pane that had focus is used instead.
        Shell.TreeContent.GotFocus += OnTreeGotFocus;
        Shell.ListContent.GotFocus += OnListGotFocus;
        _context.RestorePaneFocus = RestorePaneFocus;
        Shell.AddressBarSubmitted += OnAddressBarSubmitted;
        Shell.AddressSuggestionsRequested += OnAddressSuggestionsRequested;
        Shell.TreeContent.SetRoots(_context.TreeSource.Roots);
        Shell.TreeContent.SelectNode(_context.TreeSource.Computer);
        _context.UpdateCommandStates();

        // handledEventsToo keeps Ctrl+F and F3 working when the tree or list already consumed a
        // different key. Dialogs are separate windows, so their keys never reach this handler.
        AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnRootKeyDown), handledEventsToo: true);
        Unloaded += OnRegeditRootViewUnloaded;
        DenseMetrics.Changed += OnDenseMetricsChanged;
        ApplyFontStyle();
    }

    /// <summary>
    /// Face, weight, and italic are inherited by every row and label under this root. The size and the
    /// row heights come from DenseMetrics directly.
    /// </summary>
    private void ApplyFontStyle()
    {
        FontFamily = DenseMetrics.FontFamily;
        FontWeight = new Windows.UI.Text.FontWeight((ushort)DenseMetrics.Weight);
        FontStyle = DenseMetrics.Italic ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal;
    }

    private void OnDenseMetricsChanged(object? sender, EventArgs e) => ApplyFontStyle();

    /// <summary>Raised when File > Exit is chosen. The window owns the actual close.</summary>
    public event EventHandler? ExitRequested;

    /// <summary>Raised when View > Font or View > Theme changes a setting, so the window saves at once.</summary>
    public event EventHandler? SettingsChanged;

    /// <summary>
    /// Raised on the UI thread when no command, dialog or registry write runs any more. The window closes then after a
    /// held close, so the result of the write is shown first.
    /// </summary>
    public event EventHandler? BecameIdle;

    /// <summary>True while a registry write runs. The window holds a close request until it ends.</summary>
    public bool IsWriteInProgress => _context.WriteInProgress;

    /// <summary>The in-memory view state. Updated by selection changes, not written to disk.</summary>
    public RegeditSettings Settings => _context.Settings;

    /// <summary>
    /// Applies persisted view state once. Call after <see cref="InitializeComponent"/> so the shell
    /// controls exist. Restoring LastKey walks the registry asynchronously and leaves the current
    /// Computer selection in place if the key no longer resolves.
    /// </summary>
    public void ApplySettings(RegeditSettings settings) => _persistence.ApplySettings(settings);

    /// <summary>Copies the current key, address bar state, and column widths for saving.</summary>
    public RegeditSettings CaptureSettings() => _persistence.CaptureSettings();

    /// <summary>
    /// Imports a .reg file given on the command line, or sent by a second launch. The user is asked
    /// first, as classic regedit does.
    /// </summary>
    public void OpenRegistryFile(string filePath) => _importExport.ImportRegistryFile(filePath);

    /// <summary>Creates the menu keyboard router after the window handle is known.</summary>
    public void AttachMenuKeyboard(nint hwnd)
    {
        Shell.AttachMenuKeyboard(hwnd);
    }

    /// <summary>Disposes the menu keyboard router.</summary>
    public void DetachMenuKeyboard()
    {
        Shell.DetachMenuKeyboard();
    }

    /// <summary>Gives modal dialogs an owner. Call after the window exists.</summary>
    public void AttachWindow(nint hwnd)
    {
        _context.WindowHwnd = hwnd;
    }

    public void NewKey() => _keyCommands.NewKey();

    public void NewStringValue() => _valueCommands.NewValue(ValueCommands.NewValueKind.String);

    public void NewExpandableStringValue() => _valueCommands.NewValue(ValueCommands.NewValueKind.ExpandableString);

    public void NewBinaryValue() => _valueCommands.NewValue(ValueCommands.NewValueKind.Binary);

    public void NewDwordValue() => _valueCommands.NewValue(ValueCommands.NewValueKind.Dword);

    public void NewQwordValue() => _valueCommands.NewValue(ValueCommands.NewValueKind.Qword);

    public void NewMultiStringValue() => _valueCommands.NewValue(ValueCommands.NewValueKind.MultiString);

    public void DeleteSelection() => _viewCommands.DeleteSelection();

    public void RenameSelection() => _viewCommands.RenameSelection();

    public void ModifySelectedValue() => _valueCommands.ModifySelectedValue();

    public void ModifyBinaryData() => _valueCommands.ModifyBinaryData();

    public void CopyKeyName() => _keyCommands.CopySelectedKeyName();

    public void Refresh() => _viewCommands.Refresh();

    public void Import() => _importExport.Import();

    public void Export() => _importExport.Export();

    public void LoadHive() => _hiveRemote.LoadHive();

    public void UnloadHive() => _hiveRemote.UnloadHive();

    public void ConnectNetworkRegistry() => _hiveRemote.ConnectNetworkRegistry();

    public void DisconnectNetworkRegistry() => _hiveRemote.DisconnectNetworkRegistry();

    /// <summary>Prints the selected key and its readable descendants after the owned print dialog.</summary>
    public void Print() => _printController.Print();

    /// <summary>Opens the read-only binary viewer for the single selected value.</summary>
    public void DisplayBinaryData() => _valueCommands.DisplayBinaryData();

    /// <summary>Opens the standard aclui security editor for the selected registry key.</summary>
    public void Permissions() => _hiveRemote.Permissions();

    public void Find() => _findController.Find();

    public void FindNext() => _findController.FindNext();

    /// <summary>
    /// Go to HKEY_LOCAL_MACHINE (command 918, Ctrl+T). Under HKEY_LOCAL_MACHINE the same command goes to
    /// HKEY_CURRENT_USER.
    /// </summary>
    public void GoToRoot()
    {
        string target = ContextMenuController.GoToRootPath(_context);
        _context.StartCommand(async () =>
        {
            TreeNode? node;
            try
            {
                node = await _context.TreeSource.FindPathAsync(target);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warn("Registry Editor could not resolve '" + target + "': " + ex.Message);
                node = null;
            }

            if (node is null)
            {
                await _context.ShowMessageAsync(_context.Messages.Get("DialogAddressBarKeyNotFound"));
                return;
            }

            _context.ApplyNavigation(node);
        });
    }

    private void AddFavorite() => _favoritesController.AddFavorite();

    private void RemoveFavorite() => _favoritesController.RemoveFavorite();

    private static RegistryStore CreateStore() => RegeditWritePolicy.CreateStore();

    /// <summary>
    /// View > Font. The system dialog picks a point size, which is converted to DIPs and applied to the
    /// tree and the list. The size is saved when the window closes.
    /// </summary>
    private void ShowFont()
    {
        if (_context.DialogOpen || _context.FileDialogOpen || _context.WindowHwnd == 0)
        {
            Log.Warn("Registry Editor ignored Font because another modal is open or the window handle is not attached.");
            return;
        }

        FontChoice? choice;
        _context.DialogOpen = true;
        try
        {
            var current = new FontChoice(
                DenseMetrics.FontSize * 72.0 / 96.0,
                DenseMetrics.FaceName,
                DenseMetrics.Weight,
                DenseMetrics.Italic);
            choice = FontChooser.Show(_context.WindowHwnd, current);
        }
        finally
        {
            _context.DialogOpen = false;
        }

        if (choice is not { } picked)
        {
            return;
        }

        double dip = AppearanceSettings.ValidFontSizeDip(AppearanceSettings.PointsToDip(picked.PointSize));
        DenseMetrics.ApplyFont(dip, picked.FaceName, picked.Weight, picked.Italic);
        _context.Settings.FontSize = dip;
        _context.Settings.FontFaceName = DenseMetrics.FaceName;
        _context.Settings.FontWeight = DenseMetrics.Weight;
        _context.Settings.FontItalic = DenseMetrics.Italic;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
        _context.FocusTreeAfterDialog();
    }

    /// <summary>Help > About. Shows the native About box with the product, version, and copyright.</summary>
    private void ShowAbout()
    {
        if (_context.DialogOpen || _context.FileDialogOpen || _context.WindowHwnd == 0)
        {
            Log.Warn("Registry Editor ignored About because another modal is open or the window handle is not attached.");
            return;
        }

        _context.DialogOpen = true;
        try
        {
            _ = AboutBox.Show(_context.WindowHwnd, RegeditStrings.Get("RegeditTitle"), Environment.ProcessPath ?? string.Empty);
        }
        finally
        {
            _context.DialogOpen = false;
        }
    }

    /// <summary>View > Theme. Applies the override at once and remembers it for the next launch.</summary>
    private void SetTheme(BwcThemeOverride value)
    {
        BwcTheme.SetOverride(value);
        _context.Settings.ThemeOverride = AppearanceSettings.FormatTheme(value);
        RegeditMenu.SetThemeChecked(Shell.MenuBar, value);
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnTreeSelectionChanged(object? sender, TreeNodeEventArgs e) =>
        _viewCommands.HandleTreeSelectionChanged(e.Node);

    private void OnListSelectionChanged(object? sender, EventArgs e) => _context.UpdateCommandStates();

    private void OnTreeRenameRequested(object? sender, TreeRenameRequestedEventArgs e) =>
        _keyCommands.RenameFromTree(e.Node, e.NewName);

    private void OnListRenameRequested(object? sender, ListRenameRequestedEventArgs e) =>
        _valueCommands.RenameFromList(e.Row, e.NewName);

    private void OnListRowActivated(object? sender, DetailsRowActivatedEventArgs e) =>
        _valueCommands.ActivateValue(e.Row);

    private void OnTreeDeleteRequested(object? sender, EventArgs e) => _viewCommands.DeleteFrom(RegeditContext.Pane.Tree);

    private void OnListDeleteRequested(object? sender, EventArgs e) => _viewCommands.DeleteFrom(RegeditContext.Pane.List);

    private void OnTreeGotFocus(object sender, RoutedEventArgs e) => SetFocusedPane(RegeditContext.Pane.Tree);

    private void OnListGotFocus(object sender, RoutedEventArgs e) => SetFocusedPane(RegeditContext.Pane.List);

    private void RestorePaneFocus(RegeditContext.Pane pane)
    {
        if (pane == RegeditContext.Pane.List)
        {
            _ = Shell.ListContent.Focus(FocusState.Keyboard);
            return;
        }

        _ = Shell.TreeContent.Focus(FocusState.Keyboard);
    }

    private void SetFocusedPane(RegeditContext.Pane pane)
    {
        _context.LastFocusedPane = pane;
        _context.UpdateCommandStates();
    }

    private void OnCopyKeyNameRequested(object? sender, EventArgs e) => _keyCommands.CopySelectedKeyName();

    private void OnTreeExpandFailed(object? sender, TreeNodeErrorEventArgs e) =>
        _context.ShowExpandFailedAsync(e.Node, e.Exception).Forget("tree expand failed message");

    private void OnBecameIdle(object? sender, EventArgs e)
    {
        // A .reg file that waited for the idle window can have started already.
        if (!_context.IsBusy)
        {
            BecameIdle?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnTreeContextRequested(object? sender, TreeNodeContextRequestedEventArgs e) =>
        _contextMenus.ShowTreeContextMenu(e);

    private void OnListContextRequested(object? sender, DetailsRowContextRequestedEventArgs e) =>
        _contextMenus.ShowListContextMenu(e);

    private void OnAddressBarSubmitted(object? sender, AddressBarSubmittedEventArgs e)
    {
        // An answer still on its way for the typed text must not reopen the list after Enter.
        _suggestionGeneration++;
        _viewCommands.SubmitAddress(e.Text);
    }

    private void OnRegeditRootViewUnloaded(object sender, RoutedEventArgs e)
    {
        Unloaded -= OnRegeditRootViewUnloaded;
        _hiveRemote.DisposeRemoteConnections();
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.F3)
        {
            e.Handled = true;
            FindNext();
            return;
        }

        if (e.Key == VirtualKey.F5)
        {
            e.Handled = true;
            _viewCommands.Refresh();
            return;
        }

        if (e.Key == VirtualKey.F && IsControlDown())
        {
            e.Handled = true;
            Find();
            return;
        }

        // Ctrl+T is accelerator 12 (command 918). The measured classic menus have no item for it.
        if (e.Key == VirtualKey.T && IsControlDown())
        {
            e.Handled = true;
            GoToRoot();
            return;
        }

        // Ctrl+P (command 660) is window-wide, so it prints from the address bar too.
        if (e.Key == VirtualKey.P && IsControlDown())
        {
            e.Handled = true;
            Print();
            return;
        }

        // F4 (command 642) focuses the address bar and opens its auto-suggest list.
        if (e.Key == VirtualKey.F4)
        {
            e.Handled = true;
            Shell.FocusAddressSuggestions();
            return;
        }

        // Alt+Up (command 698) selects the parent key, from the tree, the list, or the address bar.
        if (e.Key == VirtualKey.Up && IsAltDown())
        {
            e.Handled = true;
            Shell.TreeContent.GoToParentOfSelected();
        }
    }

    private static bool IsControlDown() =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down)
        == CoreVirtualKeyStates.Down;

    private static bool IsAltDown() =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu) & CoreVirtualKeyStates.Down)
        == CoreVirtualKeyStates.Down;

    private void OnAddressSuggestionsRequested(object? sender, AddressSuggestionRequestedEventArgs e) =>
        ShowAddressSuggestionsAsync(e.Text).Forget("address suggestions");

    /// <summary>
    /// Computes the list for the text and shows it. A newer request makes this answer stale, so only the last one shows.
    /// </summary>
    private async Task ShowAddressSuggestionsAsync(string text)
    {
        int generation = ++_suggestionGeneration;
        IReadOnlyList<string> entries;
        try
        {
            entries = await AddressSuggestions.ComputeAsync(_context.TreeSource, text, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn("Registry Editor could not list address suggestions: " + ex.Message);
            return;
        }

        if (generation == _suggestionGeneration)
        {
            Shell.ShowAddressSuggestions(entries);
        }
    }
}
