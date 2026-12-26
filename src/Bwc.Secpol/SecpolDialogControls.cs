using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Secpol;

/// <summary>What the property sheets of this app have in common for their controls.</summary>
internal static class SecpolDialogControls
{
    public static ClassicControlDefinition Button(
        int id,
        string automationId,
        string text,
        int x,
        int y,
        int width,
        bool isDefault = false,
        bool disabled = false) =>
        new(ClassicControlKind.Button, id, automationId, text, x, y, width, 14)
        {
            IsDefault = isDefault,
            Disabled = disabled,
            TabStop = true,
        };

    public static ClassicControlDefinition Label(
        int id,
        string automationId,
        string text,
        int x,
        int y,
        int width,
        int height,
        bool wrap = false) =>
        new(ClassicControlKind.Label, id, automationId, text, x, y, width, height)
        {
            WrapText = wrap,
        };

    public static ClassicControlDefinition Edit(
        int id,
        string automationId,
        string accessibleName,
        int x,
        int y,
        int width,
        int height,
        bool readOnly = false,
        bool disabled = false,
        bool multiline = false,
        bool tabStop = false) =>
        new(ClassicControlKind.Edit, id, automationId, accessibleName, x, y, width, height)
        {
            ReadOnly = readOnly,
            Disabled = disabled,
            Multiline = multiline,
            TabStop = tabStop,
        };

    /// <summary>Turns a control on or off. A sheet has only the controls of the value that it edits.</summary>
    public static void Enable(Control? control, bool on)
    {
        if (control is not null)
        {
            control.IsEnabled = on;
        }
    }
}
