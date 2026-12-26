namespace Bwc.UI.Dialogs;

/// <summary>
/// Reports a failure as a classic error message box with an OK button. The text can be selected, so the
/// user can copy it.
/// </summary>
public sealed class ErrorDialog : ClassicMessageBox
{
    /// <summary>Creates a message box with the error icon and an OK button.</summary>
    public ErrorDialog(string title, string details)
        : this(title, details, ClassicMessageIcon.Error)
    {
    }

    /// <summary>Creates a message box with the icon of its kind and an OK button.</summary>
    public ErrorDialog(string title, string details, ClassicMessageIcon icon)
        : base(
            title,
            details,
            icon,
            ClassicMessageButtons.Ok,
            primaryText: "OK",
            textAutomationId: "DialogErrorText",
            selectableText: true)
    {
    }

    /// <summary>Builds a message for a validation or general failure without a Win32 code. It shows the error icon.</summary>
    public static ErrorDialog ForMessage(string title, string message) =>
        new(title, message);

    /// <summary>Builds a message that shows the icon of its kind: an error, a warning, an information, or a question.</summary>
    public static ErrorDialog ForMessage(string title, string message, ClassicMessageIcon icon) =>
        new(title, message, icon);
}
