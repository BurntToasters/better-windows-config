using Bwc.UI.Dialogs;

namespace Bwc.Services.Properties;

/// <summary>Makes the control definitions that more than one page of the service properties uses.</summary>
internal static class ServicePropertiesControls
{
    internal static ClassicControlDefinition Control(
        ClassicControlKind kind,
        int id,
        string automationId,
        string text,
        int x,
        int y,
        int cx,
        int cy,
        bool tabStop = false,
        bool isChecked = false,
        bool disabled = false,
        bool wrapText = false) => new(kind, id, automationId, text, x, y, cx, cy)
    {
        TabStop = tabStop,
        Checked = isChecked,
        Disabled = disabled,
        WrapText = wrapText,
    };

    internal static ClassicControlDefinition Edit(
        int id,
        string automationId,
        string name,
        int x,
        int y,
        int cx,
        int cy,
        bool readOnly = false,
        bool multiline = false,
        bool tabStop = false,
        bool disabled = false,
        bool borderless = false) => new(ClassicControlKind.Edit, id, automationId, name, x, y, cx, cy)
    {
        ReadOnly = readOnly,
        Borderless = borderless,
        Multiline = multiline,
        TabStop = tabStop,
        Disabled = disabled,
    };
}
