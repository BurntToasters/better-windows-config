using Bwc.UI.Theme;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.UI.Dialogs;

/// <summary>A classic page strip exposed to UI Automation as a Tab with selectable TabItems.</summary>
internal sealed class ClassicTabStrip : UserControl
{
    internal const string AutomationId = "ClassicDialogTabs";

    private readonly List<ClassicTabItem> _items = [];
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal };
    private readonly Border _frame = new();
    private int _selectedIndex = -1;

    internal ClassicTabStrip()
    {
        AutomationProperties.SetAutomationId(this, AutomationId);
        AutomationProperties.SetName(this, "Dialog pages");
        IsTabStop = false;
        _frame.BorderThickness = new Thickness(0, 0, 0, 1);
        _frame.BorderBrush = BwcBrushes.Shadow;
        _frame.Child = _row;
        Content = _frame;
    }

    internal event EventHandler? SelectedIndexChanged;

    internal int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (value < 0 || value >= _items.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            if (_selectedIndex == value)
            {
                return;
            }

            _selectedIndex = value;
            foreach (ClassicTabItem item in _items)
            {
                item.Refresh();
            }

            RaiseSelectionAutomation(value);
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal int Count => _items.Count;

    internal void AddPage(string title)
    {
        ArgumentException.ThrowIfNullOrEmpty(title);
        var item = new ClassicTabItem(this, _items.Count, title);
        _items.Add(item);
        _row.Children.Add(item);
        item.Refresh();
        if (_selectedIndex < 0)
        {
            _selectedIndex = 0;
            item.Refresh();
        }
    }

    /// <summary>
    /// Sizes the strip in DIP. <paramref name="scale"/> is the window scale: the edges of the tabs are whole pixels, because
    /// the layout rounds each tab up on its own, and the last one then lost its right border at the end of the strip.
    /// </summary>
    internal void SetGeometry(double width, double height, ClassicFontSpec font, double scale)
    {
        Width = width;
        Height = height;
        _frame.Width = width;
        _frame.Height = height;
        double pixels = Math.Round(width * scale);
        double left = 0;
        for (int i = 0; i < _items.Count; i++)
        {
            double right = Math.Floor(pixels * (i + 1) / _items.Count) / scale;
            _items[i].SetGeometry(right - left, height, font);
            left = right;
        }
    }

    internal static string TabAutomationId(int index) => $"ClassicDialogTab_{index}";

    internal void Select(int index) => SelectedIndex = index;

    internal ClassicTabItem ItemAt(int index) => _items[index];

    protected override AutomationPeer OnCreateAutomationPeer() => new ClassicTabStripPeer(this);

    private void RaiseSelectionAutomation(int index)
    {
        if (!AutomationPeer.ListenerExists(AutomationEvents.SelectionItemPatternOnElementSelected))
        {
            return;
        }

        try
        {
            if (FrameworkElementAutomationPeer.FromElement(ItemAt(index)) is ClassicTabItemPeer peer)
            {
                peer.RaiseAutomationEvent(AutomationEvents.SelectionItemPatternOnElementSelected);
                peer.RaisePropertyChangedEvent(SelectionItemPatternIdentifiers.IsSelectedProperty, false, true);
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            UiDiagnostics.Warn?.Invoke($"The classic tab strip could not raise its selection event: {ex.Message}");
        }
    }
}

/// <summary>One named page tab with SelectionItem and Invoke providers.</summary>
internal sealed class ClassicTabItem : UserControl
{
    private readonly ClassicTabStrip _owner;
    private readonly int _index;
    private readonly Border _box = new();
    private readonly TextBlock _label = new();

    internal ClassicTabItem(ClassicTabStrip owner, int index, string title)
    {
        _owner = owner;
        _index = index;
        Title = title;
        IsTabStop = false;
        HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetAutomationId(this, ClassicTabStrip.TabAutomationId(index));
        AutomationProperties.SetName(this, title);

        _label.Text = title;
        _label.HorizontalAlignment = HorizontalAlignment.Center;
        _label.VerticalAlignment = VerticalAlignment.Center;
        _label.TextWrapping = TextWrapping.NoWrap;
        _label.TextTrimming = TextTrimming.CharacterEllipsis;
        _box.Padding = new Thickness(8, 2, 8, 3);
        _box.BorderThickness = new Thickness(1, 1, 1, 0);
        _box.Child = _label;
        Content = _box;
        Tapped += OnTapped;
    }

    internal string Title { get; private set; }

    internal ClassicTabStrip Owner => _owner;

    internal bool IsSelected => _owner.SelectedIndex == _index;

    internal void Select() => _owner.Select(_index);

    internal void SetTitle(string title)
    {
        Title = title;
        _label.Text = title;
        AutomationProperties.SetName(this, title);
    }

    internal void Refresh()
    {
        bool selected = IsSelected;
        _box.Background = selected ? BwcBrushes.Window : BwcBrushes.Face;
        _box.BorderBrush = BwcBrushes.Shadow;
        _label.Foreground = BwcBrushes.WindowText;
        _label.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
    }

    internal void SetGeometry(double width, double height, ClassicFontSpec font)
    {
        Width = width;
        Height = height;
        _box.Width = width;
        _box.Height = height;
        _label.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(font.Face);
        _label.FontSize = font.DipSize;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ClassicTabItemPeer(this);

    private void OnTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        e.Handled = true;
        Select();
    }
}

/// <summary>The property sheet's Tab provider with one required selected item.</summary>
internal sealed class ClassicTabStripPeer : FrameworkElementAutomationPeer, ISelectionProvider
{
    private readonly ClassicTabStrip _strip;

    internal ClassicTabStripPeer(ClassicTabStrip strip)
        : base(strip)
    {
        _strip = strip;
    }

    public bool CanSelectMultiple => false;

    public bool IsSelectionRequired => true;

    public IRawElementProviderSimple[] GetSelection()
    {
        if (_strip.Count == 0 || _strip.SelectedIndex < 0)
        {
            return [];
        }

        FrameworkElement item = _strip.ItemAt(_strip.SelectedIndex);
        return [ProviderFromPeer(FrameworkElementAutomationPeer.FromElement(item) ?? FrameworkElementAutomationPeer.CreatePeerForElement(item))];
    }

    internal IRawElementProviderSimple StripProvider() => ProviderFromPeer(this);

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Tab;

    protected override string GetClassNameCore() => nameof(ClassicTabStrip);

    protected override bool IsControlElementCore() => true;

    protected override object? GetPatternCore(PatternInterface patternInterface) =>
        patternInterface == PatternInterface.Selection ? this : base.GetPatternCore(patternInterface);
}

/// <summary>A page tab peer with SelectionItem and Invoke providers.</summary>
internal sealed class ClassicTabItemPeer : FrameworkElementAutomationPeer, ISelectionItemProvider, IInvokeProvider
{
    private readonly ClassicTabItem _item;

    internal ClassicTabItemPeer(ClassicTabItem item)
        : base(item)
    {
        _item = item;
    }

    public bool IsSelected => _item.IsSelected;

    public IRawElementProviderSimple SelectionContainer =>
        (FrameworkElementAutomationPeer.FromElement(_item.Owner) ??
            FrameworkElementAutomationPeer.CreatePeerForElement(_item.Owner)) is ClassicTabStripPeer peer
            ? peer.StripProvider()
            : ProviderFromPeer(this);

    public void Select() => _item.Select();

    public void AddToSelection() => _item.Select();

    public void RemoveFromSelection()
    {
        // A property sheet always has one active page.
    }

    public void Invoke() => _item.Select();

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.TabItem;

    protected override string GetClassNameCore() => nameof(ClassicTabItem);

    protected override string GetNameCore() => _item.Title;

    protected override bool IsControlElementCore() => true;

    protected override object? GetPatternCore(PatternInterface patternInterface) => patternInterface switch
    {
        PatternInterface.SelectionItem => this,
        PatternInterface.Invoke => this,
        _ => base.GetPatternCore(patternInterface),
    };
}
