using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Bwc.Core;
using Bwc.Hub.Theme;
using Bwc.Hub.Tools;
using Bwc.Hub.Updates;
using Bwc.UI.Menu;
using Bwc.UI.Shell;
using Bwc.UI.Theme;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using WinRT.Interop;

namespace Bwc.Hub;

/// <summary>
/// The Hub window: a classic menu bar, a dense tool list with Name, Description, and Status
/// columns, a Launch button, and a status line. Menus are in MainWindow.Menus.cs and the update
/// flows are in MainWindow.Updates.cs.
/// </summary>
public sealed partial class MainWindow : Window
{
    private const string ToolId = "hub";
    private const int DefaultWidthDip = 600;
    private const int MinimumWidth = 420;
    /// <summary>The smallest window height in pixels: 160 at text scale 1.0, times the Windows text size.</summary>
    private static int MinimumHeight => (int)Math.Round(160 * BwcTextScale.Factor, MidpointRounding.AwayFromZero);
    private const int MaxSizingAttempts = 20;
    private const double IconDip = 16;
    private const double IconColumnDip = 24;
    private const double NameColumnDip = 170;
    private const double StatusColumnDip = 110;
    private const double FallbackFontSize = 12;

    private readonly SettingsStore<HubSettings> _settingsStore;
    private readonly UpdateService _updates = new();
    private readonly Dictionary<string, RowParts> _rows = new(StringComparer.Ordinal);
    private readonly nint _hwnd;
    private readonly ToolWindow<HubSettings> _toolWindow;

    /// <summary>True when the window opened at a saved place. A saved place that cannot be used does not count.</summary>
    private readonly bool _restoredPlace;

    /// <summary>True when the settings file could not be read. The store then refuses every save of this run.</summary>
    private bool _settingsUnread;
    private HubSettings _settings = new();
    private HubVersion _version = new("unknown", null);
    private ClassicMenuKeyboard? _menuKeyboard;
    private bool _initialSizeApplied;
    private bool _startupCheckQueued;
    private XamlRoot? _observedRoot;
    private double _observedScale;

    /// <summary>The check that is running now, if any. Null when no check runs.</summary>
    private Task<UpdateCheckResult>? _activeCheck;

    /// <summary>Set when a manual check waits on the running check, which then leaves its result to that wait.</summary>
    private bool _activeCheckHandedOver;

    public MainWindow()
    {
        _settingsStore = new SettingsStore<HubSettings>(
            AppPaths.SettingsFile(ToolId),
            HubSettingsContext.Default.HubSettings);
        _settings = LoadSettings();

        InitializeComponent();
        _hwnd = WindowNative.GetWindowHandle(this);
        _toolWindow = new ToolWindow<HubSettings>(this, "Hub", _settingsStore, () => _settings);

        Title = HubStrings.Get("ProductName");
        AutomationProperties.SetName(HubRoot, HubStrings.Get("ProductName"));
        AutomationProperties.SetName(HubMenuBar, HubStrings.Get("MenuBarName"));
        AutomationProperties.SetName(ToolList, HubStrings.Get("ToolListName"));
        AutomationProperties.SetName(LaunchButton, HubStrings.Get("LaunchButtonName"));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "bwc.ico"));

        _version = HubVersion.Resolve(typeof(MainWindow).Assembly);
        VersionText.Text = HubStrings.Format("StatusVersion", _version.Display);
        StatusText.Text = HubStrings.Get("StatusReady");

        ApplyTheme();
        BwcTheme.Changed += OnThemeChanged;

        // HubRoot is pinned to the palette, so a system theme change is seen here, on the unpinned probe.
        ThemeProbe.ActualThemeChanged += (_, _) => BwcTheme.RefreshSystem();

        ConfigureListBrushes();
        ToolList.Header = BuildColumnHeader();
        foreach (ToolCatalog.Tool tool in HubTools.All)
        {
            ToolList.Items.Add(BuildRow(tool));
        }

        BuildMenuBar();
        // The window without a saved place gets its size after the first layout (ApplyDefaultSizeIfNone).
        _restoredPlace = _toolWindow.Place(_settings, defaultSizeSource: null, MinimumWidth, MinimumHeight);

        HubRoot.Loaded += OnHubRootLoaded;
        HubRoot.Unloaded += OnHubRootUnloaded;
        AppWindow.Closing += OnAppWindowClosing;
        Closed += OnClosed;
        ToolList.SelectionChanged += OnSelectionChanged;
        // The item consumes Enter before the list sees it, so this handler also receives handled events.
        ToolList.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnToolListKeyDown), handledEventsToo: true);
        ToolList.DoubleTapped += OnToolListDoubleTapped;
        (string launchText, string? launchKey) = ParseMnemonic(HubStrings.Get("LaunchButton"));
        LaunchButton.Content = launchText;
        LaunchButton.AccessKey = launchKey ?? string.Empty;
        LaunchButton.Click += OnLaunchClicked;
        LaunchButton.IsEnabled = false;

        Log.Info("Hub window opened. Version " + _version.Display + ".");
    }

    private static double DenseFontSize
    {
        get
        {
            if (Application.Current.Resources.TryGetValue("BwcFontSize", out object? value) &&
                value is double size)
            {
                return size;
            }

            return FallbackFontSize;
        }
    }

    /// <summary>The tool rows, keyed by tool id. Selection and status changes update these parts.</summary>
    private sealed record RowParts(ListViewItem Item, Grid Content, TextBlock Name, TextBlock Description, TextBlock Status, Image Icon);

    private void ConfigureListBrushes()
    {
        // The list item template reads these theme keys. The Hub maps them to the Dense theme
        // brushes so selection looks like the Registry Editor list. The brushes update in place.
        HubRoot.Resources["ListViewItemBackgroundSelected"] = HubBrushes.Selection;
        HubRoot.Resources["ListViewItemBackgroundSelectedPointerOver"] = HubBrushes.Selection;
        HubRoot.Resources["ListViewItemBackgroundSelectedPressed"] = HubBrushes.Selection;
        HubRoot.Resources["ListViewItemBackgroundSelectedDisabled"] = HubBrushes.Selection;
        HubRoot.Resources["ListViewItemForegroundSelected"] = HubBrushes.SelectionText;
        HubRoot.Resources["ListViewItemForegroundSelectedPointerOver"] = HubBrushes.SelectionText;
        HubRoot.Resources["ListViewItemBackgroundPointerOver"] = HubBrushes.Face;
        HubRoot.Resources["ListViewItemBackgroundPressed"] = HubBrushes.Face;
    }

    private UIElement BuildColumnHeader()
    {
        var header = new Grid
        {
            Background = HubBrushes.Face,
            Height = DenseMetrics.HeaderHeight,
        };
        AutomationProperties.SetAutomationId(header, "ToolListHeader");
        // A name makes the grid a UI Automation element, so the header height can be read from outside.
        AutomationProperties.SetName(header, HubStrings.Get("ToolListHeaderName"));
        ConfigureColumns(header);

        header.Children.Add(HeaderCell(HubStrings.Get("ColumnName"), 1, showDivider: true));
        header.Children.Add(HeaderCell(HubStrings.Get("ColumnDescription"), 2, showDivider: true));
        header.Children.Add(HeaderCell(HubStrings.Get("ColumnStatus"), 3, showDivider: false));

        var border = new Border
        {
            Child = header,
            BorderBrush = HubBrushes.Shadow,
            BorderThickness = new Thickness(0, 0, 0, 1),
        };
        return border;
    }

    private Border HeaderCell(string text, int column, bool showDivider)
    {
        var cell = new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 4, 0),
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = DenseFontSize,
            Foreground = HubBrushes.WindowText,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var border = new Border
        {
            Child = cell,
            BorderBrush = HubBrushes.Shadow,
            BorderThickness = new Thickness(0, 0, showDivider ? 1 : 0, 0),
        };
        Grid.SetColumn(border, column);
        return border;
    }

    private static void ConfigureColumns(Grid grid)
    {
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(IconColumnDip) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(NameColumnDip) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(StatusColumnDip) });
    }

    private ListViewItem BuildRow(ToolCatalog.Tool tool)
    {
        var content = new Grid
        {
            Height = DenseMetrics.ListRowHeight,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ConfigureColumns(content);

        var icon = new Image
        {
            Width = IconDip,
            Height = IconDip,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),

        };
        Grid.SetColumn(icon, 0);
        AutomationProperties.SetAutomationId(icon, "ToolIcon_" + tool.Id);

        var name = CellText(tool.DisplayName);
        Grid.SetColumn(name, 1);
        var description = CellText(HubTools.Description(tool));
        Grid.SetColumn(description, 2);
        var status = CellText(HubTools.StatusText(tool));
        Grid.SetColumn(status, 3);

        content.Children.Add(icon);
        content.Children.Add(name);
        content.Children.Add(description);
        content.Children.Add(status);

        var item = new ListViewItem
        {
            Content = content,
            Tag = tool.Id,
            Padding = new Thickness(0),
            Margin = new Thickness(0),
            MinHeight = 0,
            MinWidth = 0,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            UseSystemFocusVisuals = false,
        };
        AutomationProperties.SetAutomationId(item, HubTools.RowAutomationId(tool));
        AutomationProperties.SetName(item, tool.DisplayName);

        _rows[tool.Id] = new RowParts(item, content, name, description, status, icon);
        LoadIconAsync(tool, icon, WindowScale()).Forget("Hub tool icon load");
        return item;
    }

    private static TextBlock CellText(string text)
    {
        return new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 4, 0),
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = DenseFontSize,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = HubBrushes.WindowText,
        };
    }

    private static async Task LoadIconAsync(ToolCatalog.Tool tool, Image icon, double scale)
    {
        ImageSource? source = await HubTools.LoadIconAsync(tool, (int)IconDip, scale);
        if (source is not null)
        {
            icon.Source = source;
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        foreach (RowParts row in _rows.Values)
        {
            bool selected = ReferenceEquals(row.Item, ToolList.SelectedItem);
            row.Content.Background = selected ? HubBrushes.Selection : null;
            Brush text = selected ? HubBrushes.SelectionText : HubBrushes.WindowText;
            row.Name.Foreground = text;
            row.Description.Foreground = text;
            row.Status.Foreground = text;
        }

        LaunchButton.IsEnabled = SelectedTool() is not null;
    }

    private void OnToolListKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter)
        {
            return;
        }

        e.Handled = true;

        // A held Enter repeats the key down. Only the first press launches, so one hold starts one tool.
        if (e.KeyStatus.WasKeyDown)
        {
            return;
        }

        LaunchSelected();
    }

    private void OnToolListDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // Only a tap on a tool row launches. The header, the empty area, and the scroll bar are not rows.
        ListViewItem? item = RowUnder(e.OriginalSource as DependencyObject);
        if (item is null)
        {
            return;
        }

        ToolList.SelectedItem = item;
        LaunchSelected();
    }

    /// <summary>The tool row that holds the element, or null when the element is outside every row.</summary>
    private ListViewItem? RowUnder(DependencyObject? source)
    {
        for (DependencyObject? current = source; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is ListViewItem item)
            {
                return item;
            }

            if (ReferenceEquals(current, ToolList))
            {
                return null;
            }
        }

        return null;
    }

    private void OnLaunchClicked(object sender, RoutedEventArgs e)
    {
        LaunchSelected();
    }

    private ToolCatalog.Tool? SelectedTool()
    {
        if (ToolList.SelectedItem is not ListViewItem item || item.Tag is not string id)
        {
            return null;
        }

        return HubTools.All.FirstOrDefault(tool => string.Equals(tool.Id, id, StringComparison.Ordinal));
    }

    private void LaunchSelected()
    {
        ToolCatalog.Tool? tool = SelectedTool();
        if (tool is null)
        {
            SetStatus(HubStrings.Get("StatusSelectTool"));
            return;
        }

        Launch(tool);
    }

    /// <summary>Win32 ERROR_CANCELLED: the user declined the UAC consent prompt.</summary>
    private const int ErrorCancelled = 1223;

    private void Launch(ToolCatalog.Tool tool)
    {
        string exe = HubTools.ExePath(tool);
        if (!File.Exists(exe))
        {
            string missing = HubStrings.Format("StatusLaunchMissing", tool.DisplayName, exe);
            SetStatus(missing);
            Log.Warn(missing);
            RefreshStatus(tool);
            return;
        }

        try
        {
            // UseShellExecute lets Windows apply the tool's own manifest (highestAvailable), as Explorer would.
            Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                WorkingDirectory = AppContext.BaseDirectory,
            })?.Dispose();
            SetStatus(HubStrings.Format("StatusLaunched", tool.DisplayName));
            Log.Info("Launched " + tool.DisplayName + " from " + exe + ".");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            // The user canceled the consent prompt of an elevating tool. That is a choice, not a failure.
            SetStatus(HubStrings.Get("StatusLaunchCanceled"));
            Log.Info("Launch of " + tool.DisplayName + " was canceled at the consent prompt.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            SetStatus(HubStrings.Format("StatusLaunchFailed", tool.DisplayName, ex.Message));
            Log.Exception("Launch failed for " + tool.DisplayName + " (" + exe + ").", ex);
        }
    }

    /// <summary>Shows a text in the status line and tells a screen reader, because the line never has the focus.</summary>
    private void SetStatus(string text) => LiveText.Set(StatusText, text);

    private void RefreshStatus(ToolCatalog.Tool tool)
    {
        if (_rows.TryGetValue(tool.Id, out RowParts? row))
        {
            row.Status.Text = HubTools.StatusText(tool);
        }
    }

    private void OnHubRootLoaded(object sender, RoutedEventArgs e)
    {
        if (HubRoot.XamlRoot is { } root && !ReferenceEquals(_observedRoot, root))
        {
            StopObservingHubRoot();
            _observedRoot = root;
            _observedScale = root.RasterizationScale;
            root.Changed += OnHubXamlRootChanged;
        }

        ApplyMenuBarMetrics();
        if (!_initialSizeApplied)
        {
            _initialSizeApplied = true;
            ApplyDefaultSizeIfNone();
        }

        _menuKeyboard ??= CreateMenuKeyboard();
        if (!_startupCheckQueued && _settings.CheckForUpdatesOnStartup)
        {
            _startupCheckQueued = true;
            RunCommand(() => CheckForUpdatesAsync(interactive: false));
        }

        if (ToolList.Items.Count > 0 && ToolList.SelectedItem is null)
        {
            ToolList.SelectedIndex = 0;
        }

        _ = ToolList.Focus(FocusState.Programmatic);
    }

    private void OnHubRootUnloaded(object sender, RoutedEventArgs e) => StopObservingHubRoot();

    private void StopObservingHubRoot()
    {
        if (_observedRoot is not null)
        {
            _observedRoot.Changed -= OnHubXamlRootChanged;
            _observedRoot = null;
        }
    }

    private void OnHubXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (Math.Abs(sender.RasterizationScale - _observedScale) < 0.001)
        {
            return;
        }

        _observedScale = sender.RasterizationScale;
        ApplyMenuBarMetrics();
    }

    /// <summary>
    /// The window's scale factor from its DPI. AppWindow sizes are physical pixels, so the default
    /// size in DIP must be multiplied by this value. The XamlRoot scale is not valid before the first
    /// layout on every display, so the window DPI is read directly.
    /// </summary>
    private double WindowScale()
    {
        uint dpi = GetDpiForWindow(_hwnd);
        return dpi == 0 ? 1.0 : dpi / 96.0;
    }

#pragma warning disable SYSLIB1054 // A single user32 call does not justify LibraryImport plumbing.
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);
#pragma warning restore SYSLIB1054

    /// <summary>
    /// Sizes a first-run window so the tool list is exactly as tall as its rows, with no empty band
    /// under the last row. Every length is read back from the layout, because the layout puts each line and
    /// row on whole pixels; a height computed from the metrics is some pixels short at 125 or 150 percent.
    /// A restored window keeps its saved size unless it is too short for the header and every row,
    /// for example one saved at a smaller Windows text size; then only its height grows to fit.
    /// </summary>
    private void ApplyDefaultSizeIfNone(int attempt = 0)
    {
        if (_restoredPlace && AppWindow.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Restored })
        {
            return;
        }

        // The menu bar has just got its height for this text size. The layout must use it before the heights are read.
        HubRoot.UpdateLayout();
        double chromeDip = HubRoot.ActualHeight - ListFrame.ActualHeight;
        double scale = WindowScale();
        ListViewItem[] rows = [.. ToolList.Items.OfType<ListViewItem>().Where(row => row.ActualHeight > 0).Take(2)];
        if (ListFrame.ActualHeight <= 0 || chromeDip <= 0 || rows.Length == 0)
        {
            // The first layout pass has not run yet. Try again after it, a few times at most.
            if (attempt < MaxSizingAttempts)
            {
                _ = DispatcherQueue.TryEnqueue(() => ApplyDefaultSizeIfNone(attempt + 1));
            }

            return;
        }

        // A row of 40.5 pixels is placed as 41 pixels, but its ActualHeight stays 40.5. The distance between two rows is the
        // height that a row really takes. In a very short window only one row may exist yet, so its height is rounded up.
        double firstRowDip = OffsetInFrame(rows[0]);
        double rowDip = rows.Length == 2
            ? OffsetInFrame(rows[1]) - firstRowDip
            : Math.Ceiling(rows[0].ActualHeight * scale) / scale;
        double bottomLineDip = ListFrame.ActualHeight - OffsetInFrame(ToolList) - ToolList.ActualHeight;
        double listDip = firstRowDip + (ToolList.Items.Count * rowDip) + bottomLineDip;
        int neededHeight = (int)Math.Round((chromeDip + listDip) * scale);
        if (!_restoredPlace)
        {
            AppWindow.ResizeClient(new SizeInt32((int)Math.Round(DefaultWidthDip * scale), neededHeight));
        }
        else if (AppWindow.ClientSize.Height < neededHeight)
        {
            AppWindow.ResizeClient(new SizeInt32(AppWindow.ClientSize.Width, neededHeight));
        }
    }

    /// <summary>The distance from the top of the list frame to the top of an element in it, in DIP.</summary>
    private double OffsetInFrame(UIElement element) => element.TransformToVisual(ListFrame).TransformPoint(default).Y;

    private void ApplyTheme()
    {
        HubRoot.RequestedTheme = BwcTheme.ElementThemeFor(BwcTheme.Current);

        // The menu brushes are derived from the palette, so they are recomputed with it.
        ClassicMenuBrushes.Refresh();
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        ApplyTheme();
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        MarkClosedAndCancelUpdateWork();
        BwcTheme.Changed -= OnThemeChanged;
        _toolWindow.Dispose();
        _menuKeyboard?.Dispose();
        _menuKeyboard = null;
        AppWindow.Closing -= OnAppWindowClosing;
        HubRoot.Loaded -= OnHubRootLoaded;
        HubRoot.Unloaded -= OnHubRootUnloaded;
        StopObservingHubRoot();
    }

    private HubSettings LoadSettings()
    {
        try
        {
            bool existed = File.Exists(_settingsStore.Path);
            HubSettings settings = _settingsStore.Load();
            if (settings.Migrate() && existed)
            {
                // The migration runs once per file: the saved file carries the new version, so a later "off" is kept.
                try
                {
                    if (_settingsStore.Save(settings))
                    {
                        Log.Info("Hub settings were migrated to version " + HubSettings.CurrentSettingsVersion + ".");
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Warn("Hub settings could not be migrated: " + ex.Message);
                }
            }

            return settings;
        }
        catch (IOException ex)
        {
            Log.Warn("Hub settings could not be loaded: " + ex.Message);
            _settingsUnread = true;
            return new HubSettings();
        }
    }

    /// <summary>Writes the settings file. Returns null when it was written, or else the reason for the user.</summary>
    private string? SaveSettings()
    {
        try
        {
            return _settingsStore.Save(_settings)
                ? null
                : HubStrings.Get(_settingsUnread ? "SettingsUnread" : "SettingsFolderNotSafe");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Hub settings could not be saved: " + ex.Message);
            return ex.Message;
        }
    }

    private void RequestClose() => _toolWindow.RequestClose();

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args) => MarkClosedAndCancelUpdateWork();
}
