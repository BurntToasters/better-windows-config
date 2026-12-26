using Bwc.UI.Theme;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Bwc.UI.Dialogs;

/// <summary>
/// Classic Find progress dialog (RT_DIALOG 109, oracle DLG-017/018). The client is 170 x 64 DLU. The
/// Cancel button is the default button, as the template declares. The dialog is modal to the owner,
/// and Cancel closes it and cancels the background search. The host closes it when the search ends.
/// </summary>
/// <remarks>
/// The template model carries text controls only, so the searching icon static (ordinal 0x66) is
/// drawn here as a vector magnifier at the template position. No Microsoft icon bytes are copied.
/// </remarks>
public sealed class FindProgressDialog : CancelProgressDialog
{
    private const int IconLeftDlu = 7;
    private const int IconTopDlu = 8;
    private const double IconDip = 32;

    /// <summary>
    /// Creates the progress dialog. <paramref name="onCancel"/> runs once when the user cancels,
    /// by the button, Escape, Enter on the default button, or the title bar close box.
    /// </summary>
    public FindProgressDialog(string caption, string searchingText, string cancelText, Action? onCancel)
        : this(ClassicDialogTemplates.FindProgress(caption, searchingText, cancelText), onCancel)
    {
        ArgumentException.ThrowIfNullOrEmpty(caption);
        ArgumentNullException.ThrowIfNull(searchingText);
        ArgumentNullException.ThrowIfNull(cancelText);
    }

    private FindProgressDialog(ClassicDialogDefinition template, Action? onCancel)
        : base(template.Caption, template.WidthDlu, template.HeightDlu, onCancel)
    {
        AddElement(CreateSearchIcon(), IconLeftDlu, IconTopDlu);
        _ = AddControl(template.Controls[1]);
        _ = AddControl(template.Controls[0]);
    }

    private static FrameworkElement CreateSearchIcon()
    {
        var icon = new Canvas
        {
            Width = IconDip,
            Height = IconDip,
            IsHitTestVisible = false,
        };
        AutomationProperties.SetAutomationId(icon, "FindProgressIcon");
        AutomationProperties.SetName(icon, "Searching");

        var glass = new Ellipse
        {
            Width = 18,
            Height = 18,
            Stroke = BwcBrushes.WindowText,
            StrokeThickness = 2,
        };
        Canvas.SetLeft(glass, 3);
        Canvas.SetTop(glass, 3);
        icon.Children.Add(glass);

        var handle = new Line
        {
            X1 = 18,
            Y1 = 18,
            X2 = 28,
            Y2 = 28,
            Stroke = BwcBrushes.WindowText,
            StrokeThickness = 3,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        };
        icon.Children.Add(handle);
        return icon;
    }
}
