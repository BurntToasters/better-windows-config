using Bwc.Core;
using Bwc.Taskschd.Pages;
using Bwc.TaskScheduler;
using Bwc.UI.Console.Extended;
using Bwc.UI.Console.Host;
using Bwc.UI.Console.List;
using Bwc.UI.Console.Shell;
using Bwc.UI.Shell;
using Bwc.UI.Theme;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace Bwc.Taskschd;

/// <summary>The Task Scheduler snap-in in the shared console frame.</summary>
public sealed partial class TaskschdRootView : UserControl
{
    private const string LibraryKey = "library";
    private const double DefaultListShare = 0.45;
    private const double DefaultTreeWidth = 230;

    private readonly ConsoleList _list = new();
    private readonly ConsoleExtendedView _extended = new();
    private readonly ConsoleFrameCommands _frameCommands;
    private readonly ConsoleViewStateBinder _viewStateBinder;
    private readonly ConsoleSortStacks _sortStacks = new();
    private readonly ConsoleModalSlot _modalSlot = new();
    private readonly TaskPreviewPane _preview = new();
    private readonly TaskHomeView _home = new();
    private readonly RowSplitView _split;
    private readonly Grid _library = new();
    private ITaskManager _manager = new TaskManager(null, TaskschdWritePolicy.Create());
    private TaskschdSettings _settings = new();
    private bool _closed;
    private bool _settingsApplied;
    private bool _applyingSettings;

    public TaskschdRootView()
    {
        InitializeComponent();
        _frameCommands = new ConsoleFrameCommands(this);
        _viewStateBinder = new ConsoleViewStateBinder(Shell, _list, _extended, _frameCommands);
        _split = new RowSplitView(_list, _preview, "TaskschdPreviewSplitter", TaskschdStrings.Get("SplitterName"));

        ApplyTheme();
        ActualThemeChanged += (_, _) => BwcTheme.RefreshSystem();
        Loaded += OnViewLoaded;
        Unloaded += OnViewUnloaded;
        PreviewKeyDown += OnViewPreviewKeyDown;

        InitializeTree();
        Shell.SetMenuExtensions(CreateMenuExtensions());
        Shell.Toolbar.SetButtonEnabled(ConsoleToolbarIds.Refresh, true);
        Shell.Toolbar.SetButtonEnabled(ConsoleToolbarIds.ExportList, true);
        Shell.Toolbar.SetButtonEnabled(ConsoleToolbarIds.Help, true);
        Shell.ToolbarCommandInvoked += OnToolbarCommand;
        Shell.ViewChanged += (_, _) => SyncViewChecks();

        _list.ListName = TaskschdStrings.Get("ListName");
        AutomationProperties.SetAutomationId(_list, "TaskschdList");
        InitializeList();
        _extended.AreTabsShown = false;
        AutomationProperties.SetAutomationId(_extended, "TaskschdExtendedView");
        _library.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _library.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_split, 1);
        Grid.SetRow(_home, 1);
        _library.Children.Add(_errorBar);
        _library.Children.Add(_split);
        _library.Children.Add(_home);
        _extended.ViewContent = _library;
        ShowResultPane();
        Shell.ResultContent = _extended;
        Shell.ResultFocusTarget = _extended;
        Shell.ResultPaneTabHandler = MoveFocusInResult;

        _list.SortChanged += OnSortChanged;
        _list.ColumnStateChanged += (_, _) => ScheduleSettingsSave();
        _list.ViewModeChanged += (_, _) => SyncViewChecks();
        _split.ShareChanged += (_, _) => ScheduleSettingsSave();
        _home.TaskActivated += (_, path) => OpenTask(path);
        Shell.TreePaneWidthChanged += (_, _) => ScheduleSettingsSave();
        InitializeCommands();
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
            Shell.TreePaneWidth = DefaultTreeWidth;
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
            _split.UpperShare = settings.ListShare ?? DefaultListShare;
            ShowPreviewSetting();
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
        _settings.ListShare = _split.UpperShare;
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
        _ = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Shell.FocusTree);
    }

    private void OnViewUnloaded(object sender, RoutedEventArgs args)
    {
        BwcTheme.Changed -= OnThemeChanged;
        _closed = true;
        _connectCancellation?.Cancel();
        _treeLoad.Cancel();
        _listLoad.Cancel();
        _runningPoll.Stop();
        _preview.Stop();
        _home.Stop();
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

    private void StartRefresh()
    {
        SetWindowTitle(_manager.IsRemote ? RootName : TaskschdStrings.Get("Title"));
        RefreshTreeAsync().Forget("Task Scheduler folders");
        RefreshHistoryStateAsync().Forget("Task Scheduler history state");
        _preview.RefreshHistory();
        StartResult();
    }

    /// <summary>Shows the start page or the list with its preview.</summary>
    private void ShowResultPane()
    {
        bool isHome = _selectedFolder is null;
        _home.Visibility = isHome ? Visibility.Visible : Visibility.Collapsed;
        _split.Visibility = isHome ? Visibility.Collapsed : Visibility.Visible;
        SyncCommands();
        _extended.ContentFocusTarget = isHome ? _home.FocusStops().FirstOrDefault() : _list;
    }

    /// <summary>Tab goes through the list, the bar and the controls of the preview page, or through the start page.</summary>
    private bool MoveFocusInResult(bool forward)
    {
        List<Control> stops = _selectedFolder is null ? [.. _home.FocusStops()] : [_list];
        if (_selectedFolder is not null && _settings.ShowPreview)
        {
            stops.Add(_split.Bar);
            stops.AddRange(_preview.FocusStops());
        }

        object? focused = XamlRoot is null ? null : FocusManager.GetFocusedElement(XamlRoot);
        int current = stops.FindIndex(stop => IsWithin(focused as DependencyObject, stop));
        int next = current + (forward ? 1 : -1);
        return current >= 0 && next >= 0 && next < stops.Count && stops[next].Focus(FocusState.Keyboard);
    }

    private static bool IsWithin(DependencyObject? element, DependencyObject container)
    {
        while (element is not null && !ReferenceEquals(element, container))
        {
            element = VisualTreeHelper.GetParent(element);
        }

        return element is not null;
    }

    private void OnViewPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        if (e.Key == VirtualKey.F5)
        {
            e.Handled = true;
            StartRefresh();
        }
        else if (e.Key == VirtualKey.Delete && IsWithin(e.OriginalSource as DependencyObject, _list))
        {
            e.Handled = true;
            StartTaskCommand(TaskCommand.Delete);
        }
        else if (e.Key == VirtualKey.Tab && IsDown(VirtualKey.Control) && _selectedFolder is not null && _settings.ShowPreview)
        {
            e.Handled = true;
            _preview.MovePage(!IsDown(VirtualKey.Shift));
        }
    }

    private static bool IsDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
}
