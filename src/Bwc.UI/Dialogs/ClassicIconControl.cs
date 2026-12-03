using Bwc.UI.Theme;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace Bwc.UI.Dialogs;

/// <summary>A named system stock icon with a simple visible fallback if Windows cannot render its bitmap.</summary>
internal sealed class ClassicIconControl : UserControl
{
    private const double SizeDip = 32;
    private readonly ClassicIconKind _kind;
    private readonly Image _image;
    private readonly TextBlock _fallback;

    internal ClassicIconControl(ClassicIconKind kind, ResourceDictionary styles, ClassicFontSpec font)
    {
        ArgumentNullException.ThrowIfNull(styles);
        _kind = kind;
        Width = SizeDip;
        Height = SizeDip;
        IsTabStop = false;

        _image = new Image
        {
            Style = ClassicControlFactory.StyleOf(styles, "BwcClassicIconStyle"),
            Width = SizeDip,
            Height = SizeDip,
            Stretch = Stretch.Uniform,
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetAccessibilityView(_image, AccessibilityView.Raw);
        _fallback = new TextBlock
        {
            Text = FallbackFor(kind),
            FontFamily = new FontFamily(font.Face),
            FontSize = Math.Max(16, font.DipSize * 1.8),
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            Foreground = BwcBrushes.WindowText,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAccessibilityView(_fallback, AccessibilityView.Raw);

        var content = new Grid { Width = SizeDip, Height = SizeDip };
        content.Children.Add(_fallback);
        content.Children.Add(_image);
        Content = content;
        Loaded += OnLoaded;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ClassicIconAutomationPeer(this);

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        double scale = XamlRoot?.RasterizationScale ?? 1.0;
        byte[]? bytes = ClassicStockIcon.RenderBmp(ToStockKind(_kind), Math.Max(1, (int)Math.Round(SizeDip * scale)));
        if (bytes is null)
        {
            return;
        }

        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                _ = await writer.StoreAsync();
                _ = await writer.FlushAsync();
                writer.DetachStream();
            }

            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            _image.Source = bitmap;
            _image.Visibility = Visibility.Visible;
            _fallback.Visibility = Visibility.Collapsed;
        }
        catch (Exception)
        {
            // The fallback remains visible and the icon stays named for assistive technology.
        }
    }

    private static ClassicStockIcon.Kind ToStockKind(ClassicIconKind kind) => kind switch
    {
        ClassicIconKind.Information => ClassicStockIcon.Kind.Information,
        ClassicIconKind.Warning => ClassicStockIcon.Kind.Warning,
        ClassicIconKind.Error => ClassicStockIcon.Kind.Error,
        ClassicIconKind.Question => ClassicStockIcon.Kind.Question,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown classic icon kind."),
    };

    private static string FallbackFor(ClassicIconKind kind) => kind switch
    {
        ClassicIconKind.Information => "i",
        ClassicIconKind.Warning => "!",
        ClassicIconKind.Error => "×",
        ClassicIconKind.Question => "?",
        _ => "?",
    };
}

internal sealed class ClassicIconAutomationPeer : FrameworkElementAutomationPeer
{
    internal ClassicIconAutomationPeer(ClassicIconControl owner)
        : base(owner)
    {
    }

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;

    protected override string GetClassNameCore() => nameof(ClassicIconControl);

    protected override bool IsControlElementCore() => true;

    protected override bool IsContentElementCore() => true;
}
