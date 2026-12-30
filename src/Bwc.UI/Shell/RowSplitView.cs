using Bwc.UI.Theme;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Bwc.UI.Shell;

/// <summary>
/// Two parts, one above the other, with a bar between them that the user can move. The share of the upper part is kept when
/// the window changes its size. The bar takes the pointer, and the arrow keys while it has the focus.
/// </summary>
public sealed class RowSplitView : UserControl
{
    /// <summary>The smallest height of each part in DIP.</summary>
    public const double MinPartHeight = 48;

    private const double BarHeight = 5;
    private const double KeyStep = 8;
    private readonly RowDefinition _upperRow = new();
    private readonly RowDefinition _barRow = new() { Height = new GridLength(BarHeight) };
    private readonly RowDefinition _lowerRow = new();
    private readonly SplitterBar _bar;
    private readonly FrameworkElement _lower;
    private double _share = 0.5;
    private bool _isLowerVisible = true;

    public RowSplitView(FrameworkElement upper, FrameworkElement lower, string barAutomationId, string barName)
    {
        ArgumentNullException.ThrowIfNull(upper);
        ArgumentNullException.ThrowIfNull(lower);
        _lower = lower;
        _bar = new SplitterBar(this);
        AutomationProperties.SetAutomationId(_bar, barAutomationId);
        AutomationProperties.SetName(_bar, barName);
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        var root = new Grid();
        root.RowDefinitions.Add(_upperRow);
        root.RowDefinitions.Add(_barRow);
        root.RowDefinitions.Add(_lowerRow);
        Grid.SetRow(_bar, 1);
        Grid.SetRow(lower, 2);
        root.Children.Add(upper);
        root.Children.Add(_bar);
        root.Children.Add(lower);
        Content = root;
        SizeChanged += (_, _) => Apply();
        Apply();
    }

    /// <summary>Raised after the user moved the bar.</summary>
    public event EventHandler? ShareChanged;

    /// <summary>The share of the upper part, from 0 to 1.</summary>
    public double UpperShare
    {
        get => _share;
        set
        {
            _share = double.IsFinite(value) ? Math.Clamp(value, 0.05, 0.95) : 0.5;
            Apply();
        }
    }

    /// <summary>False gives the whole room to the upper part.</summary>
    public bool IsLowerVisible
    {
        get => _isLowerVisible;
        set
        {
            _isLowerVisible = value;
            _lower.Visibility = _bar.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            Apply();
        }
    }

    /// <summary>The bar, for the tab order of the host.</summary>
    public Control Bar => _bar;

    private double Room => Math.Max(0, ActualHeight - BarHeight);

    private void Move(double change)
    {
        double height = Math.Clamp((_share * Room) + change, MinPartHeight, Math.Max(MinPartHeight, Room - MinPartHeight));
        if (Room > 0)
        {
            UpperShare = height / Room;
            ShareChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Apply()
    {
        if (!_isLowerVisible)
        {
            _upperRow.Height = new GridLength(1, GridUnitType.Star);
            _barRow.Height = _lowerRow.Height = new GridLength(0);
            return;
        }

        _barRow.Height = new GridLength(BarHeight);
        _upperRow.Height = new GridLength(_share, GridUnitType.Star);
        _lowerRow.Height = new GridLength(1 - _share, GridUnitType.Star);
    }

    private sealed class SplitterBar : Control
    {
        private readonly RowSplitView _owner;
        private double? _last;

        internal SplitterBar(RowSplitView owner)
        {
            _owner = owner;
            IsTabStop = true;
            UseSystemFocusVisuals = true;
            Background = BwcBrushes.Face;
            Template = (ControlTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><Border Background='{TemplateBinding Background}' /></ControlTemplate>");
            ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeNorthSouth);
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new BarPeer(this);

        protected override void OnPointerPressed(PointerRoutedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (CapturePointer(e.Pointer))
            {
                _last = Position(e);
                e.Handled = true;
            }
        }

        protected override void OnPointerMoved(PointerRoutedEventArgs e)
        {
            base.OnPointerMoved(e);
            if (_last is { } last)
            {
                double now = Position(e);
                _last = now;
                _owner.Move(now - last);
                e.Handled = true;
            }
        }

        protected override void OnPointerReleased(PointerRoutedEventArgs e)
        {
            base.OnPointerReleased(e);
            _last = null;
            ReleasePointerCapture(e.Pointer);
        }

        protected override void OnPointerCaptureLost(PointerRoutedEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            _last = null;
        }

        protected override void OnKeyDown(KeyRoutedEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Key is VirtualKey.Up or VirtualKey.Down)
            {
                _owner.Move(e.Key == VirtualKey.Up ? -KeyStep : KeyStep);
                e.Handled = true;
            }
        }

        private double Position(PointerRoutedEventArgs e) => e.GetCurrentPoint(_owner).Position.Y;

        private sealed class BarPeer(SplitterBar owner) : FrameworkElementAutomationPeer(owner)
        {
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Thumb;

            protected override string GetClassNameCore() => nameof(RowSplitView);
        }
    }
}
