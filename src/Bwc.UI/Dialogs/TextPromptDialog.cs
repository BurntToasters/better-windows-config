namespace Bwc.UI.Dialogs;

/// <summary>
/// One line text prompt for a key or value name, in the classic Load Hive layout (RT_DIALOG 104).
/// A rejected value shows the error in its own message box and keeps the prompt open.
/// </summary>
public sealed class TextPromptDialog : TextInputDialog
{
    public TextPromptDialog(
        string title,
        string label,
        string initialText = "",
        Func<string, string?>? validate = null)
        : base(
            ClassicDialogTemplates.TextPrompt(title, label),
            initialText,
            text => validate?.Invoke(text) is { } error ? (title, error) : null)
    {
        ArgumentException.ThrowIfNullOrEmpty(title);
        ArgumentException.ThrowIfNullOrEmpty(label);
    }
}
