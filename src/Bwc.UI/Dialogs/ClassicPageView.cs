using Bwc.UI.Theme;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Bwc.UI.Dialogs;

/// <summary>
/// Access to the controls of a page, the same for a property sheet and for a <see cref="ClassicPageView"/>.
/// </summary>
public interface IClassicPageHost
{
    /// <summary>The control with this automation id. A page that has none is a programming error.</summary>
    T PageControl<T>(string automationId)
        where T : class;

    /// <summary>Replaces a static text and its accessible name.</summary>
    void SetPageText(string automationId, string text);
}

/// <summary>
/// Pages made from classic templates inside a window: the tab strip of a property sheet with one page below it. A page that
/// is larger than the view can be scrolled. Controls that are declared to grow take the room that the view has beyond the
/// template. A view with one page has no tab strip. Access keys do not work in it, so the texts have none.
/// </summary>
public sealed class ClassicPageView : UserControl, IClassicPageHost
{
    private const int TabHeightDlu = 14;
    private const int TabWidthDlu = 62;
    private const string RadioGroupPrefix = "BwcPageView_";

    private readonly IReadOnlyList<ClassicPropertySheetPageDefinition> _pages;
    private readonly ResourceDictionary _styles;
    private readonly ClassicFontSpec _font;
    private readonly ClassicTabStrip _tabs = new();
    private readonly List<ClassicDialogSurface> _surfaces = [];
    private readonly ScrollViewer _scroll;
    private ClassicDialogMetrics? _metrics;
    private XamlRoot? _observedRoot;

    /// <summary>Builds the pages. The radio buttons of each page are one group.</summary>
    /// <param name="automationId">The automation id of the view.</param>
    /// <param name="name">The accessible name of the view.</param>
    /// <param name="pages">The pages in tab order. Their position in a frame is not used.</param>
    /// <param name="onCommand">Runs when a push button is used, with its control id.</param>
    public ClassicPageView(string automationId, string name, IReadOnlyList<ClassicPropertySheetPageDefinition> pages, Action<int>? onCommand = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(automationId);
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentOutOfRangeException.ThrowIfZero(pages.Count);
        _pages = pages;
        ClassicDialogDefinition first = pages[0].Template;
        _font = new ClassicFontSpec(ClassicDialogMetrics.ResolveFaceName(first.FontFace), first.FontPointSize);
        _styles = new ResourceDictionary { Source = new Uri(ClassicDialog.StylesSource) };
        AutomationProperties.SetAutomationId(this, automationId);
        AutomationProperties.SetName(this, name);
        IsTabStop = false;
        FontFamily = new FontFamily(_font.Face);
        FontSize = _font.DipSize;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;

        var host = new Grid { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        for (int index = 0; index < pages.Count; index++)
        {
            host.Children.Add(CreateSurface(pages[index], $"{RadioGroupPrefix}{automationId}_{index}", index == 0, onCommand));
            _tabs.AddPage(pages[index].Title);
        }

        _scroll = new ScrollViewer
        {
            Content = host,
            HorizontalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            IsTabStop = false,
        };
        _scroll.SizeChanged += (_, _) => ApplyLayout();
        _tabs.SelectedIndexChanged += OnTabChanged;

        var root = new Grid { Resources = BwcDialogResources.Create() };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _tabs.HorizontalAlignment = HorizontalAlignment.Left;
        _tabs.Visibility = pages.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetRow(_scroll, 1);
        root.Children.Add(_tabs);
        root.Children.Add(_scroll);
        root.Background = BwcBrushes.Face;
        Content = root;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>Raised after another page became active.</summary>
    public event EventHandler? ActivePageChanged;

    /// <summary>The index of the page that shows.</summary>
    public int ActivePage
    {
        get => _tabs.SelectedIndex;
        set => _tabs.SelectedIndex = Math.Clamp(value, 0, _pages.Count - 1);
    }

    /// <inheritdoc />
    public T PageControl<T>(string automationId)
        where T : class =>
        _surfaces.Select(surface => surface.FindControl<T>(automationId)).FirstOrDefault(control => control is not null)
        ?? throw new InvalidOperationException($"The page view has no '{automationId}' control of the type {typeof(T).Name}.");

    /// <inheritdoc />
    public void SetPageText(string automationId, string text) =>
        _surfaces.SelectMany(surface => surface.Controls).First(hosted => hosted.Definition.AutomationId == automationId).SetStaticText(text);

    /// <summary>Replaces the title of a page.</summary>
    public void SetPageTitle(int index, string title) => _tabs.ItemAt(index).SetTitle(title);

    /// <summary>Shows the next or the previous page, around the ends.</summary>
    public void MovePage(bool forward) => ActivePage = (ActivePage + (forward ? 1 : -1) + _pages.Count) % _pages.Count;

    /// <summary>The controls of the active page that take the keyboard focus, in order.</summary>
    public IReadOnlyList<Control> FocusStops() =>
        [.. _surfaces[ActivePage].TabStops().Select(hosted => hosted.FocusTarget).OfType<Control>()];

    protected override AutomationPeer OnCreateAutomationPeer() => new PageViewPeer(this);

    private ClassicDialogSurface CreateSurface(ClassicPropertySheetPageDefinition page, string radioGroup, bool isVisible, Action<int>? onCommand)
    {
        var surface = new ClassicDialogSurface(_styles, _font, (id, _) => onCommand?.Invoke(id), radioGroup)
        {
            Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed,
        };
        foreach (ClassicControlDefinition definition in page.Template.Controls)
        {
            surface.Children.Add(surface.AddHosted(definition).Element);
        }

        _surfaces.Add(surface);
        return surface;
    }

    private void OnTabChanged(object? sender, EventArgs args)
    {
        for (int index = 0; index < _surfaces.Count; index++)
        {
            _surfaces[index].Visibility = index == ActivePage ? Visibility.Visible : Visibility.Collapsed;
        }

        _ = _scroll.ChangeView(0, 0, null, disableAnimation: true);
        ApplyLayout();
        ActivePageChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        BwcTextScale.Changed -= OnMetricsChanged;
        BwcTextScale.Changed += OnMetricsChanged;
        if (XamlRoot is { } root && !ReferenceEquals(root, _observedRoot))
        {
            _observedRoot = root;
            root.Changed += OnXamlRootChanged;
        }

        ApplyLayout();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        BwcTextScale.Changed -= OnMetricsChanged;
        if (_observedRoot is not null)
        {
            _observedRoot.Changed -= OnXamlRootChanged;
            _observedRoot = null;
        }
    }

    private void OnMetricsChanged(object? sender, EventArgs args) => ApplyLayout();

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => ApplyLayout();

    private ClassicDialogMetrics CurrentMetrics(double scale)
    {
        uint dpi = (uint)Math.Round(scale * 96);
        if (_metrics is not { } metrics || metrics.Dpi != dpi || metrics.TextScale != BwcTextScale.Factor)
        {
            metrics = ClassicDialogMetrics.Create(_font.Face, _font.PointSize, dpi);
            _metrics = metrics;
        }

        return metrics;
    }

    private void ApplyLayout()
    {
        if (XamlRoot is not { } root)
        {
            return;
        }

        ClassicDialogMetrics metrics = CurrentMetrics(root.RasterizationScale);
        _tabs.SetGeometry(metrics.ToDipX(TabWidthDlu * _pages.Count), metrics.ToDipY(TabHeightDlu), _font, metrics.Scale);
        ClassicDialogDefinition template = _pages[ActivePage].Template;
        ClassicDialogSurface surface = _surfaces[ActivePage];
        double width = metrics.ToDipX(template.WidthDlu);
        double height = metrics.ToDipY(template.HeightDlu);
        double extraWidth = Math.Max(0, _scroll.ViewportWidth - width);
        double extraHeight = Math.Max(0, _scroll.ViewportHeight - height);
        surface.LayoutTemplate(metrics, extraWidth, extraHeight);
        surface.Width = width + extraWidth;
        surface.Height = height + extraHeight;
    }

    private sealed class PageViewPeer(ClassicPageView owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;

        protected override string GetClassNameCore() => nameof(ClassicPageView);

        protected override bool IsControlElementCore() => true;
    }
}
