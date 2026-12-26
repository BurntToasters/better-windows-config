using Bwc.UI.Theme;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.UI.Dialogs;

/// <summary>
/// A classic progress dialog with a title, a marquee bar, a status line, and a Cancel button. An export and a service
/// control each use one while the work runs on the thread pool. The status is set on the UI thread.
/// </summary>
public sealed class ClassicProgressDialog : CancelProgressDialog
{
    private const int DialogWidthDlu = 280;
    private const int DialogHeightDlu = 82;
    private const int MarginDlu = 7;
    private const int LineWidthDlu = DialogWidthDlu - (2 * MarginDlu);
    private const int ButtonWidthDlu = 50;
    private const int ButtonHeightDlu = 14;

    private readonly TextBlock _status;

    /// <summary>
    /// Creates the dialog. <paramref name="onCancel"/> runs once when the user cancels, by the
    /// button, Escape, Enter on the default button, or the title bar close box.
    /// </summary>
    public ClassicProgressDialog(string caption, string title, string cancelText, Action? onCancel)
        : base(caption, DialogWidthDlu, DialogHeightDlu, onCancel)
    {
        ArgumentException.ThrowIfNullOrEmpty(caption);
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(cancelText);

        var titleText = new TextBlock
        {
            Text = title,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(titleText, "ProgressTitle");
        AddElement(titleText, MarginDlu, 7, LineWidthDlu, 11);

        var bar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 1,
            Value = 0,
            IsIndeterminate = true,
            Height = 12,
            BorderBrush = BwcBrushes.Shadow,
            BorderThickness = new Thickness(1),
        };
        AutomationProperties.SetAutomationId(bar, "ProgressBar");
        AutomationProperties.SetName(bar, "Progress");
        AddElement(bar, MarginDlu, 22, LineWidthDlu, 12);

        _status = new TextBlock
        {
            Text = string.Empty,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = BwcBrushes.WindowText,
        };
        AutomationProperties.SetAutomationId(_status, "ProgressStatus");
        AddElement(_status, MarginDlu, 40, LineWidthDlu, 11);

        _ = AddControl(new ClassicControlDefinition(
            ClassicControlKind.Button,
            2,
            "DialogSecondary",
            cancelText,
            DialogWidthDlu - MarginDlu - ButtonWidthDlu,
            60,
            ButtonWidthDlu,
            ButtonHeightDlu)
        {
            TabStop = true,
            IsDefault = true,
        });
    }

    /// <summary>Sets the status line. The total is not known, so the bar stays a marquee.</summary>
    public void SetIndeterminate(string status)
    {
        if (IsOpen)
        {
            _status.Text = status;
        }
    }
}
