using Bwc.UI.Console.Extended;
using Bwc.UI.Console.Host;
using Bwc.UI.Console.List;
using Bwc.UI.Console.Shell;
using Bwc.UI.Theme;
using Bwc.UI.Tree;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Bwc.Taskschd;

/// <summary>The Task Scheduler snap-in in the shared console frame.</summary>
public sealed partial class TaskschdRootView : UserControl
{
    private const string LibraryKey = "library";

    private readonly ConsoleList _list = new();
    private readonly ConsoleExtendedView _extended = new();
    private readonly ConsoleFrameCommands _frameCommands;
    private readonly ConsoleViewStateBinder _viewStateBinder;
    private readonly ConsoleSortStacks _sortStacks = new();
    private readonly ConsoleModalSlot _modalSlot = new();
    private TaskschdSettings _settings = new();
    private bool _closed;
    private bool _settingsApplied;
    private bool _applyingSettings;

    public TaskschdRootView()
    {
        InitializeComponent();
        _frameCommands = new ConsoleFrameCommands(this);
        _viewStateBinder = new ConsoleViewStateBinder(Shell, _list, _extended, _frameCommands);

        ApplyTheme();
        ActualThemeChanged += (_, _) => BwcTheme.RefreshSystem();
        Loaded += OnViewLoaded;
        Unloaded += OnViewUnloaded;
        PreviewKeyDown += OnViewPreviewKeyDown;

        var root = new TreeNode(TaskschdStrings.Get("RootLocal")) { CanRename = false };
        var library = new TreeNode(TaskschdStrings.Get("Library")) { CanRename = false };
        _ = root.AddChild(library);
        root.IsExpanded = true;
        Shell.TreeContent.SetRoots([root]);
        Shell.TreeContent.SelectNode(root);

        Shell.SetMenuExtensions(CreateMenuExtensions());
        Shell.Toolbar.SetButtonEnabled(ConsoleToolbarIds.Refresh, true);
        Shell.Toolbar.SetButtonEnabled(ConsoleToolbarIds.ExportList, true);
        Shell.Toolbar.SetButtonEnabled(ConsoleToolbarIds.Help, true);
        Shell.ToolbarCommandInvoked += OnToolbarCommand;
        Shell.ViewChanged += (_, _) => SyncViewChecks();

        _list.ListName = TaskschdStrings.Get("ListName");
        AutomationProperties.SetAutomationId(_list, "TaskschdList");
        _list.SetColumns(
        [
            new ConsoleListColumn("name", TaskschdStrings.List("ColumnName"), 220),
            new ConsoleListColumn("status", TaskschdStrings.List("ColumnStatus"), 80),
            new ConsoleListColumn("triggers", TaskschdStrings.List("ColumnTriggers"), 240),
            new ConsoleListColumn("nextRun", TaskschdStrings.List("ColumnNextRun"), 140),
            new ConsoleListColumn("lastRun", TaskschdStrings.List("ColumnLastRun"), 140),
            new ConsoleListColumn("lastResult", TaskschdStrings.List("ColumnLastResult"), 200),
            new ConsoleListColumn("author", TaskschdStrings.List("ColumnAuthor"), 140),
            new ConsoleListColumn("created", TaskschdStrings.List("ColumnCreated"), 140),
        ]);
        _extended.ViewContent = _list;
        _extended.ContentFocusTarget = _list;
        AutomationProperties.SetAutomationId(_extended, "TaskschdExtendedView");
        Shell.ResultContent = _extended;
        Shell.ResultFocusTarget = _extended;
        Shell.ResultPaneTabHandler = _extended.TryMoveFocusWithin;

        _list.SortChanged += OnSortChanged;
        _list.ColumnStateChanged += (_, _) => ScheduleSettingsSave();
        _list.ViewModeChanged += (_, _) => SyncViewChecks();
        _extended.SelectedTabChanged += (_, _) => ScheduleSettingsSave();
        Shell.TreePaneWidthChanged += (_, _) => ScheduleSettingsSave();
        SyncViewChecks();
    }

    /// <summary>Raised by File &gt; Exit so the window owns close and persistence.</summary>
    public event EventHandler? ExitRequested;

    /// <summary>Raised after a view setting changed. The window saves the settings a short time later.</summary>
    public event EventHandler? SettingsChanged;

    /// <summary>Raised when the shown computer changes the window title.</summary>
    public event EventHandler? WindowTitleChanged;

    /// <summary>The current title of the window.</summary>
    public string WindowTitle { get; private set; } = TaskschdStrings.Get("Title");

    /// <summary>Applies the saved shell and list state.</summary>
    public void ApplySettings(TaskschdSettings settings)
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
            _sortStacks.Load(settings.Sorts, key => key == LibraryKey);
            _sortStacks.ApplyTo(_list, LibraryKey);
            _settingsApplied = true;
        }
        finally
        {
            _applyingSettings = false;
        }

        SyncViewChecks();
    }

    /// <summary>Captures the console state and the column widths for the settings store of the window.</summary>
    public TaskschdSettings CaptureSettings()
    {
        _viewStateBinder.Capture(_settings, _list.GetState().Columns.ToDictionary(column => column.Id, column => column.Width, StringComparer.Ordinal), _sortStacks);
        return _settings;
    }

    private void ApplyTheme() => RequestedTheme = BwcTheme.ElementThemeFor(BwcTheme.Current);

    private void OnThemeChanged(object? sender, EventArgs args) => ApplyTheme();

    private void OnViewLoaded(object sender, RoutedEventArgs args)
    {
        BwcTheme.Changed -= OnThemeChanged;
        BwcTheme.Changed += OnThemeChanged;
        ApplyTheme();
        if (!_settingsApplied)
        {
            ApplySettings(new TaskschdSettings());
        }

        _closed = false;
        StartRefresh();
    }

    private void OnViewUnloaded(object sender, RoutedEventArgs args)
    {
        BwcTheme.Changed -= OnThemeChanged;
        _closed = true;
    }

    private void OnSortChanged(object? sender, EventArgs args)
    {
        if (_list.SortColumnId is { } column && _list.SortDirection != ConsoleListSortDirection.None)
        {
            _sortStacks.Set(LibraryKey, [new ConsoleListSortKey(column, _list.SortDirection)]);
        }
        else
        {
            _ = _sortStacks.Remove(LibraryKey);
        }

        ScheduleSettingsSave();
    }

    private void ScheduleSettingsSave()
    {
        if (!_closed && !_applyingSettings)
        {
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void RequestClose() => ExitRequested?.Invoke(this, EventArgs.Empty);

    private void SetWindowTitle(string title)
    {
        WindowTitle = title;
        WindowTitleChanged?.Invoke(this, EventArgs.Empty);
    }

    private void StartRefresh() => SetWindowTitle(TaskschdStrings.Get("Title"));

    private void OnViewPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!e.Handled && e.Key == Windows.System.VirtualKey.F5)
        {
            e.Handled = true;
            StartRefresh();
        }
    }
}
