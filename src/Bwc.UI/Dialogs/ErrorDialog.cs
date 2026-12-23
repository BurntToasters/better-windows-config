using System.ComponentModel;

namespace Bwc.UI.Dialogs;

/// <summary>
/// Reports a failed registry operation as a classic error message box with an OK button. The
/// operation, path, Win32 code, system message, and any additional detail are shown in one
/// selectable block.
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

    /// <summary>Builds the message for a registry operation failure.</summary>
    public static ErrorDialog ForOperation(
        string title,
        string operation,
        string path,
        int win32Error,
        string? additionalDetail = null)
    {
        var lines = new List<string>
        {
            "Operation: " + operation,
            "Path: " + path,
        };

        if (win32Error >= 0)
        {
            string systemMessage = new Win32Exception(win32Error).Message;
            lines.Add($"Win32 error {win32Error}: {systemMessage}");
        }

        if (!string.IsNullOrWhiteSpace(additionalDetail))
        {
            lines.Add(string.Empty);
            lines.Add(additionalDetail);
        }

        return new ErrorDialog(title, string.Join(Environment.NewLine, lines));
    }

    /// <summary>Builds a message for a validation or general failure without a Win32 code. It shows the error icon.</summary>
    public static ErrorDialog ForMessage(string title, string message) =>
        new(title, message);

    /// <summary>Builds a message that shows the icon of its kind: an error, a warning, an information, or a question.</summary>
    public static ErrorDialog ForMessage(string title, string message, ClassicMessageIcon icon) =>
        new(title, message, icon);
}
