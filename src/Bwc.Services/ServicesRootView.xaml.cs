using System.ComponentModel;
using System.Globalization;
using Bwc.Scm;
using Bwc.UI.Console.List;
using Bwc.UI.Console.Shell;
using Bwc.UI.Menu;
using Bwc.UI.Theme;
using Bwc.UI.Tree;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Services;

/// <summary>The read-only Services scaffold hosted by the shared MMC console shell.</summary>
public sealed partial class ServicesRootView : UserControl
{
    private readonly IServiceManager _serviceManager = new ServiceManager(writePolicy: ServicesScmPolicy.Create());
    private readonly ConsoleList _list = new();
    private readonly TextBlock _loadError = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(16),
        Visibility = Visibility.Collapsed,
    };
    private CancellationTokenSource? _enumerationCancellation;

    public ServicesRootView()
    {
        InitializeComponent();

        ApplyTheme();
        ActualThemeChanged += OnActualThemeChanged;
        Loaded += OnViewLoaded;
        Unloaded += OnViewUnloaded;

        var localRoot = new TreeNode(ServicesStrings.Get("ServicesLocalRoot")) { CanRename = false };
        Shell.TreeContent.SetRoots([localRoot]);
        Shell.TreeContent.SelectNode(localRoot);
        Shell.IsToolbarVisible = false;
        Shell.IsStatusBarVisible = false;
        Shell.SetMenu(
        [
            ClassicMenuBuilder.Command(
                ServicesStrings.Get("ServicesFileMenu"),
                ConsoleCommandIds.FileMenu,
                isEnabled: true,
                children:
                [
                    ClassicMenuBuilder.Command(
                        ServicesStrings.Get("ServicesExit"),
                        ConsoleCommandIds.Exit,
                        isEnabled: true,
                        invoke: RequestClose),
                ]),
        ]);

        _list.MultiSelect = false;
        _list.ListName = ServicesStrings.Get("ServicesListName");
        AutomationProperties.SetAutomationId(_list, "ServicesList");
        _list.SetColumns([new ConsoleListColumn("name", ServicesStrings.Get("ServicesNameColumn"), width: 330)]);
        var result = new Grid();
        result.Children.Add(_list);
        AutomationProperties.SetAutomationId(_loadError, "ServicesLoadError");
        result.Children.Add(_loadError);
        Shell.ResultContent = result;
        Shell.ResultFocusTarget = _list;
    }

    /// <summary>Raised by the File > Exit command so the window owns close and persistence.</summary>
    public event EventHandler? ExitRequested;

    /// <summary>Applies the saved shell width after the shell has been constructed.</summary>
    public void ApplySettings(ServicesSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Shell.TreePaneWidth = settings.TreePaneWidth ?? ConsoleShell.DefaultTreePaneWidth;
    }

    /// <summary>Captures the current console tree width for persistence by the window.</summary>
    public ServicesSettings CaptureSettings() => new() { TreePaneWidth = Shell.TreePaneWidth };

    private void ApplyTheme() => RequestedTheme = BwcTheme.ElementThemeFor(BwcTheme.Current);

    private void OnActualThemeChanged(FrameworkElement sender, object args) => BwcTheme.RefreshSystem();

    private void OnViewLoaded(object sender, RoutedEventArgs args)
    {
        BwcTheme.Changed -= OnThemeChanged;
        BwcTheme.Changed += OnThemeChanged;
        ApplyTheme();
        _ = EnumerateServicesAsync();
    }

    private void OnViewUnloaded(object sender, RoutedEventArgs args)
    {
        BwcTheme.Changed -= OnThemeChanged;
        CancellationTokenSource? cancellation = _enumerationCancellation;
        _enumerationCancellation = null;
        cancellation?.Cancel();
    }

    private void OnThemeChanged(object? sender, EventArgs args) => ApplyTheme();

    private async Task EnumerateServicesAsync()
    {
        CancellationTokenSource? previous = _enumerationCancellation;
        _enumerationCancellation = null;
        previous?.Cancel();
        var cancellation = new CancellationTokenSource();
        _enumerationCancellation = cancellation;
        CancellationToken token = cancellation.Token;
        _loadError.Visibility = Visibility.Collapsed;
        _list.SetRows([]);

        try
        {
            IReadOnlyList<ServiceRecord> services = await Task.Run(
                () => _serviceManager.EnumerateServices(token),
                token);
            if (!IsCurrentEnumeration(cancellation))
            {
                return;
            }

            _list.SetRows(services.Select(service => new ConsoleListRow(service.ServiceName)));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (ScmException exception)
        {
            if (IsCurrentEnumeration(cancellation))
            {
                ShowEnumerationError(exception.NativeErrorCode);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (IsCurrentEnumeration(cancellation))
            {
                Bwc.Core.Log.Warn($"Services enumeration failed ({exception.GetType().Name}).");
                _loadError.Text = ServicesStrings.Get("ServicesEnumerationFailed");
                _loadError.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            if (ReferenceEquals(_enumerationCancellation, cancellation))
            {
                _enumerationCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    private bool IsCurrentEnumeration(CancellationTokenSource cancellation) =>
        !cancellation.IsCancellationRequested && ReferenceEquals(_enumerationCancellation, cancellation);

    private void ShowEnumerationError(int errorCode)
    {
        string message = new Win32Exception(errorCode).Message;
        string template = ServicesStrings.Get("ServicesEnumerationError");
        _loadError.Text = string.Format(CultureInfo.CurrentCulture, template, errorCode, message);
        _loadError.Visibility = Visibility.Visible;
        Bwc.Core.Log.Warn($"Services enumeration failed with Win32 error {errorCode}.");
    }

    private void RequestClose() => ExitRequested?.Invoke(this, EventArgs.Empty);
}
