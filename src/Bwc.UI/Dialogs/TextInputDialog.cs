using Bwc.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.UI.Dialogs;

/// <summary>
/// A prompt with one text. A text the caller refuses shows its message in a box of its own and keeps the prompt open with
/// the typed text selected, so it can be corrected.
/// </summary>
public abstract class TextInputDialog : ClassicDialog
{
    private readonly TextBox _input;
    private readonly ClassicEditText _text;
    private readonly Func<string, (string Caption, string Message)?> _refuse;

    /// <param name="template">A template with the edit <c>DialogTextInput</c>.</param>
    /// <param name="initialText">The text the prompt opens with.</param>
    /// <param name="refuse">Returns the caption and the text of the message for a text that is not accepted, else null.</param>
    private protected TextInputDialog(
        ClassicDialogDefinition template,
        string? initialText,
        Func<string, (string Caption, string Message)?> refuse)
        : base(template)
    {
        _refuse = refuse;
        _input = RequireControl<TextBox>("DialogTextInput");
        _text = new ClassicEditText(_input);
        _text.Load(initialText);
        Value = initialText ?? string.Empty;
    }

    /// <summary>The text after a successful primary action.</summary>
    public string Value { get; private set; }

    protected override void OnDialogLoaded() => SelectInput();

    protected override bool TryAccept()
    {
        string text = _text.Text;
        if (_refuse(text) is { } refusal)
        {
            ShowRefusalAsync(refusal.Caption, refusal.Message).Forget("text prompt refusal");
            return false;
        }

        Value = text;
        return true;
    }

    private async Task ShowRefusalAsync(string caption, string message)
    {
        // The box is owned by this prompt, so the prompt stays disabled until the box closes.
        _ = await ErrorDialog.ForMessage(caption, message).ShowAsync(DialogWindowHandle);
        SelectInput();
    }

    private void SelectInput()
    {
        _ = _input.Focus(FocusState.Programmatic);
        _input.SelectAll();
    }
}
