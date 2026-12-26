namespace Bwc.UI.Dialogs;

/// <summary>A rejected favorite name: the caption and the text of the message box that shows it.</summary>
/// <param name="Caption">The message box caption: RT_STRING 172 for a duplicate, else the prompt title.</param>
/// <param name="Message">The message text.</param>
public sealed record FavoriteNameRejection(string Caption, string Message);

/// <summary>
/// Add to Favorites (RT_DIALOG 112). A rejected name shows its message in its own box and keeps the prompt open
/// with the typed text selected, so the name can be corrected.
/// </summary>
public sealed class FavoriteNameDialog : TextInputDialog
{
    public FavoriteNameDialog(
        string title,
        string label,
        string initialText,
        Func<string, FavoriteNameRejection?> validate)
        : base(
            ClassicDialogTemplates.AddFavorite(title, label),
            initialText,
            text => validate(text) is { } rejection ? (rejection.Caption, rejection.Message) : null)
    {
        ArgumentException.ThrowIfNullOrEmpty(title);
        ArgumentException.ThrowIfNullOrEmpty(label);
        ArgumentNullException.ThrowIfNull(validate);
    }
}
