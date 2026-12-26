using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using Bwc.Core;
using Bwc.Scm;
using Bwc.Update;
using Bwc.UI.Console.Extended;
using Bwc.UI.Console.Host;
using Bwc.UI.Console.List;
using Bwc.UI.Console.Shell;
using Bwc.UI.Dialogs;
using Bwc.UI.Theme;
using Bwc.UI.Tree;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Services;

/// <summary>The selected local Services node, hosted in the shared MMC console frame.</summary>
public sealed partial class ServicesRootView : UserControl, IConsoleFrameHost
{
    private const string ServicesNodeKey = "Services (Local)";

    private IServiceManager _serviceManager = new ServiceManager(writePolicy: ServicesScmPolicy.Create());
    private readonly ConsoleList _list = new();
    private readonly ConsoleExtendedView _extended = new();
    private readonly Grid _result = new();
    private readonly TextBlock _loadError = new();
    private readonly Border _loadErrorFrame = new() { Visibility = Visibility.Collapsed };
    private readonly ConsoleFrameCommands _frameCommands;
    private readonly ConsoleViewStateBinder _viewStateBinder;
    private readonly ConsoleSortStacks _sortStacks = new();
    private readonly ConsoleModalSlot _modalSlot = new();
    private readonly Dictionary<string, ServiceRowState> _states = new(StringComparer.OrdinalIgnoreCase);
    private ServicesSettings _settings = new();
    private string? _targetComputerName;
    private string _servicesNodeKey = ServicesNodeKey;
    private string _windowTitle = ServicesStrings.Get("ServicesTitle");
    private CancellationTokenSource? _enumerationCancellation;
    private bool _closed;
    private bool _settingsApplied;
    private bool _applyingSettings;
    private int _refreshGeneration;

    public ServicesRootView()
    {
        InitializeComponent();
        _frameCommands = new ConsoleFrameCommands(this);
        _viewStateBinder = new ConsoleViewStateBinder(Shell, _list, _extended, _frameCommands);

        ApplyTheme();
        ActualThemeChanged += OnActualThemeChanged;
        Loaded += OnViewLoaded;
        Unloaded += OnViewUnloaded;
        PreviewKeyDown += OnViewPreviewKeyDown;

        var localRoot = new TreeNode(ServicesStrings.Get("ServicesLocalRoot")) { CanRename = false };
        Shell.TreeContent.SetRoots([localRoot]);
        Shell.TreeContent.SelectNode(localRoot);
        Shell.SetMenuExtensions(CreateMenuExtensions());
        Shell.Toolbar.SetButtonVisible(ConsoleToolbarIds.Properties, true);
        Shell.Toolbar.SetButtonEnabled(ConsoleToolbarIds.Refresh, true);
        Shell.Toolbar.SetButtonEnabled(ConsoleToolbarIds.ExportList, true);
        Shell.Toolbar.SetButtonEnabled(ConsoleToolbarIds.Help, true);
        AddControlToolbars();
        Shell.ToolbarCommandInvoked += OnToolbarCommand;
        Shell.ContextMenuRequested += OnContextMenuRequested;
        Shell.ViewChanged += (_, _) => SyncViewChecks();

        _list.MultiSelect = false;
        _list.CumulativeSort = false;
        _list.ListName = ServicesStrings.Get("ServicesListName");
        AutomationProperties.SetAutomationId(_list, "ServicesList");
        _list.SetColumns(
        [
            new ConsoleListColumn("name", ServicesStrings.List("ServicesNameColumn"), 240),
            new ConsoleListColumn("description", ServicesStrings.List("ServicesDescriptionColumn"), 300),
            new ConsoleListColumn("status", ServicesStrings.List("ServicesStatusColumn"), 110),
            new ConsoleListColumn("startup", ServicesStrings.List("ServicesStartupColumn"), 125),
            new ConsoleListColumn("logon", ServicesStrings.List("ServicesLogOnColumn"), 180),
        ]);
        AutomationProperties.SetAutomationId(_loadError, "ServicesLoadError");
        _result.Children.Add(_list);
        _loadError.Style = (Style)Resources["LoadErrorTextStyle"];
        _loadErrorFrame.Style = (Style)Resources["LoadErrorFrameStyle"];
        _loadErrorFrame.Child = _loadError;
        _result.Children.Add(_loadErrorFrame);
        _extended.ViewContent = _result;
        _extended.ContentFocusTarget = _list;
        AutomationProperties.SetAutomationId(_extended, "ServicesExtendedView");
        Shell.ResultContent = _extended;
        Shell.ResultFocusTarget = _extended;
        Shell.ResultPaneTabHandler = _extended.TryMoveFocusWithin;

        _list.SelectionChanged += OnSelectionChanged;
        _list.SelectionChanged += (_, _) => SyncPropertiesCommandState();
        _list.ItemActivated += OnServiceItemActivated;
        _list.ContextMenuRequested += OnListContextMenuRequested;
        _list.SortChanged += OnSortChanged;
        _list.ColumnStateChanged += OnColumnStateChanged;
        _list.ViewModeChanged += (_, _) => SyncViewChecks();
        _extended.SelectedTabChanged += (_, _) => ScheduleSettingsSave();
        _extended.DescriptionLinkInvoked += OnDescriptionLinkInvoked;
        Shell.TreePaneWidthChanged += (_, _) => ScheduleSettingsSave();
        SyncViewChecks();
    }

    /// <summary>Raised by File &gt; Exit so the window owns close and persistence.</summary>
    public event EventHandler? ExitRequested;

    /// <summary>Raised after a view setting changed. The window saves the settings a short time later.</summary>
    public event EventHandler? SettingsChanged;

    /// <summary>Raised when the accepted SCM target changes the main window title.</summary>
    public event EventHandler? WindowTitleChanged;

    /// <summary>The current title for the Services target.</summary>
    public string WindowTitle => _windowTitle;

    /// <summary>True when the selected target is explicitly remote and the view must remain read-only.</summary>
    internal bool IsRemoteReadOnlyTarget => _targetComputerName is not null;

    /// <summary>The current service target for later property-page and connect command pieces.</summary>
    internal ServiceRecord? SelectedServiceRecord => SelectedState()?.Record;

    /// <summary>Applies the saved shell and list state.</summary>
    public void ApplySettings(ServicesSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.ColumnWidths ??= new Dictionary<string, double>(StringComparer.Ordinal);
        _settings = settings;
        _applyingSettings = true;
        try
        {
            _viewStateBinder.ApplySavedView(settings);
            _viewStateBinder.ApplySavedColumnChoice(settings);
            _viewStateBinder.ApplySavedSwitches(settings);
            _viewStateBinder.ApplySavedOptions(settings);
            foreach (ConsoleListColumn column in _list.Columns)
            {
                if (settings.ColumnWidths.TryGetValue(column.Id, out double width) && double.IsFinite(width) && width > 0)
                {
                    _list.SetColumnWidth(column.Id, width);
                }
            }

            _frameCommands.ApplyColumnChoice();
            _sortStacks.Load(settings.Sorts, key => key == ServicesNodeKey);
            _sortStacks.ApplyTo(_list, ServicesNodeKey);
            _settingsApplied = true;
        }
        finally
        {
            _applyingSettings = false;
        }

        SyncViewChecks();
    }

    /// <summary>Captures shared console state and per-list widths for the app window's settings store.</summary>
    public ServicesSettings CaptureSettings()
    {
        _viewStateBinder.Capture(_settings, _list.GetState().Columns.ToDictionary(column => column.Id, column => column.Width, StringComparer.Ordinal), _sortStacks);
        return _settings;
    }

    private void ApplyTheme() => RequestedTheme = BwcTheme.ElementThemeFor(BwcTheme.Current);

    private void OnActualThemeChanged(FrameworkElement sender, object args) => BwcTheme.RefreshSystem();

    private void OnViewLoaded(object sender, RoutedEventArgs args)
    {
        BwcTheme.Changed -= OnThemeChanged;
        BwcTheme.Changed += OnThemeChanged;
        ApplyTheme();
        if (!_settingsApplied)
        {
            ApplySettings(new ServicesSettings());
        }

        _closed = false;
        StartRefresh();
    }

    private void OnViewUnloaded(object sender, RoutedEventArgs args)
    {
        BwcTheme.Changed -= OnThemeChanged;
        _closed = true;
        CancellationTokenSource? cancellation = _enumerationCancellation;
        _enumerationCancellation = null;
        cancellation?.Cancel();
        _connectCancellation?.Cancel();
    }

    private void OnThemeChanged(object? sender, EventArgs args) => ApplyTheme();

    private void ShowEnumerationError(int errorCode)
    {
        ShowLoadError(string.Format(
            CultureInfo.CurrentCulture,
            ServicesStrings.Get("ServicesEnumerationError"),
            errorCode,
            new Win32Exception(errorCode).Message));
        Log.Warn($"Services enumeration failed with Win32 error {errorCode}.");
    }

    private void ShowLoadError(string text)
    {
        _loadError.Text = text;
        _loadErrorFrame.Visibility = Visibility.Visible;
    }

    private void HideLoadError() => _loadErrorFrame.Visibility = Visibility.Collapsed;

    private void RequestClose() => ExitRequested?.Invoke(this, EventArgs.Empty);

    private static bool TryGetOwnerHandle(FrameworkElement element, out nint owner)
    {
        owner = 0;
        if (element.XamlRoot?.ContentIslandEnvironment is not { } environment)
        {
            return false;
        }

        owner = Win32Interop.GetWindowFromWindowId(environment.AppWindowId);
        return owner != 0;
    }

    ConsoleShell IConsoleFrameHost.Shell => Shell;

    ConsoleList IConsoleFrameHost.List => _list;

    ConsoleExtendedView IConsoleFrameHost.ExtendedView => _extended;

    bool IConsoleFrameHost.IsClosed => _closed;

    bool IConsoleFrameHost.IsEditorHost => true;

    bool IConsoleFrameHost.CanOpenFrameDialog => !_closed && !_modalSlot.IsReserved;

    DispatcherQueue IConsoleFrameHost.DispatcherQueue => DispatcherQueue;

    bool IConsoleFrameHost.TryGetOwnerHandle(out nint owner) => TryGetOwnerHandle(this, out owner);

    bool IConsoleFrameHost.TryReserveModal() => _modalSlot.TryReserve(() => !_closed);

    void IConsoleFrameHost.ReleaseModal() => ReleaseModalSlot();

    void IConsoleFrameHost.ScheduleViewSettingsSave() => ScheduleSettingsSave();

    void IConsoleFrameHost.Warn(string message) => Log.Warn(message);

    void IConsoleFrameHost.ShowAbout(nint owner, string applicationName)
    {
        Assembly assembly = Assembly.GetEntryAssembly() ?? typeof(ServicesRootView).Assembly;
        string text = ShellAboutBox.BuildText(
            assembly,
            () => ServicesStrings.Commands("ServicesAboutVersion"),
            () => ServicesStrings.Commands("ServicesUnknownVersion"));
        _ = ShellAboutBox.Show(owner, applicationName, text, Environment.ProcessPath ?? string.Empty, "Services");
    }

    string IConsoleFrameHost.ApplicationTitle => WindowTitle;

    /// <summary>Properties is off while a dialog is open, so its button is set again after every release.</summary>
    private void ReleaseModalSlot()
    {
        _ = _modalSlot.Release();
        if (!_closed)
        {
            SyncPropertiesCommandState();
        }
    }

    private void ScheduleSettingsSave()
    {
        if (!_closed && !_applyingSettings)
        {
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

#if BWC_E2E
    private void RunHelpTopics() => Shell.StatusText = "Help Topics requested";

    private void RunWebSite() => Shell.StatusText = "Project site requested";
#else
    private void RunHelpTopics() => OpenLinkAsync("ServicesHelpUri").Forget("Services Help Topics");

    private void RunWebSite() => OpenLinkAsync("ServicesProjectUri").Forget("Services project site");

    private async Task OpenLinkAsync(string uriKey)
    {
        string text = ServicesStrings.Commands(uriKey);
        if (!await Task.Run(() => TryStartUri(text)))
        {
            ShowOperationError(ServicesStrings.Commands("ServicesHelpOpenFailed"));
        }
    }

    /// <summary>
    /// Opens a link in the browser of the user. This app runs as administrator for most users, and a browser that it
    /// starts itself would too, so the desktop shell starts it then. Without the shell nothing is opened.
    /// </summary>
    private static bool TryStartUri(string text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        if (Environment.IsPrivilegedProcess)
        {
            return ShellLaunch.TryStartUnelevated(uri.AbsoluteUri, [], string.Empty);
        }

        try
        {
            // No process comes back when a browser that runs already takes the link. That is no failure.
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or IOException)
        {
            Log.Warn("Services Help could not open its link: " + exception.Message);
            return false;
        }
    }
#endif

    private void ShowOperationError(string text)
    {
        if (!TryGetOwnerHandle(this, out nint owner) || !_modalSlot.TryReserve(() => !_closed))
        {
            Log.Warn("Services operation error: " + text);
            return;
        }

        ShowOperationErrorAsync(owner, text).Forget("Services error message");
    }

    private async Task ShowOperationErrorAsync(nint owner, string text)
    {
        try
        {
            var dialog = new ClassicMessageBox(
                WindowTitle,
                text,
                ClassicMessageIcon.Error,
                ClassicMessageButtons.Ok,
                textAutomationId: "ServicesOperationErrorText",
                selectableText: true);
            _ = await dialog.ShowAsync(owner);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warn("Services error dialog failed: " + exception.Message);
        }
        finally
        {
            ReleaseModalSlot();
        }
    }

    private void OnViewPreviewKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Handled || e.Key != Windows.System.VirtualKey.F5)
        {
            return;
        }

        e.Handled = true;
        StartRefresh();
    }
}

internal sealed record ServiceRowState(
    ServiceRecord Record,
    ServiceStatusRecord? Status,
    ServiceConfigurationRecord? Configuration,
    int? ReadErrorCode,
    string? ReadErrorText);
