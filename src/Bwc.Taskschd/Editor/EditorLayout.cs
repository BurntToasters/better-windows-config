using Bwc.UI.Dialogs;
using static Bwc.Taskschd.Pages.PageLayout;

namespace Bwc.Taskschd.Editor;

/// <summary>
/// The controls of the editor windows, placed by the pixels of the classic forms. The name is the key of the text, and the
/// automation id is the prefix of the window with that key.
/// </summary>
internal sealed class EditorLayout(string prefix)
{
    internal static string Text(string key) => TaskschdStrings.Editor(key);

    internal ClassicControlDefinition Caption(string key, int x, int y, int width, int height = 15) =>
        Label(prefix + key + "Label", Text(key), x, y, width, height) with { LiteralText = false };

    /// <summary>A text box. The caption before it gives the access key, and the name is for screen readers.</summary>
    internal ClassicControlDefinition Box(string key, string nameKey, int x, int y, int width, int height = 23) =>
        Control(ClassicControlKind.Edit, 0, prefix + key, string.Empty, x, y, width, height) with
        {
            TabStop = true,
            AccessibleName = Text(nameKey),
            Multiline = height > 25,
            TextTop = height > 25 ? 0 : 3,
        };

    /// <summary>A text that can be read and copied but not changed.</summary>
    internal ClassicControlDefinition Shown(string key, string nameKey, int x, int y, int width) =>
        Control(ClassicControlKind.Edit, 0, prefix + key, string.Empty, x, y, width, 17) with
        {
            AccessibleName = Text(nameKey).Replace("&", string.Empty, StringComparison.Ordinal).TrimEnd(':'),
            ReadOnly = true,
            Borderless = true,
            TextTop = 2,
            TabStop = true,
        };

    internal ClassicControlDefinition Choice(string key, string nameKey, int x, int y, int width) =>
        Control(ClassicControlKind.ComboBox, 0, prefix + key, string.Empty, x, y, width, 23) with { TabStop = true, AccessibleName = Text(nameKey) };

    internal ClassicControlDefinition Check(string key, int x, int y, int width) =>
        Control(ClassicControlKind.CheckBox, 0, prefix + key, Text(key), x, y, width, 19) with { TabStop = true };

    internal ClassicControlDefinition Radio(string key, int x, int y, int width, string group = "") =>
        Control(ClassicControlKind.RadioButton, 0, prefix + key, Text(key), x, y, width, 19) with { RadioGroup = group };

    internal ClassicControlDefinition Push(int command, string key, int x, int y, int width, int height = 25) =>
        Button(command, prefix + key, Text(key), x, y, width, height);

    /// <summary>A button with a sign instead of a text.</summary>
    internal ClassicControlDefinition Sign(int command, string key, string sign, string nameKey, int x, int y, int width, int height = 23) =>
        Button(command, prefix + key, sign, x, y, width, height) with { LiteralText = true, AccessibleName = Text(nameKey) };

    internal ClassicControlDefinition Frame(string key, int x, int y, int width, int height) =>
        Group(prefix + key, Text(key), x, y, width, height) with { LiteralText = true };

    /// <summary>A date, the button for its calendar and a time of day, in the place of the classic picker.</summary>
    internal ClassicControlDefinition[] DateTime(string key, string dateNameKey, string timeNameKey, int x, int y, int width)
    {
        const int ButtonWidth = 22;
        int half = (width - ButtonWidth - 6) / 2;
        return
        [
            Box(key + "Date", dateNameKey, x, y, half),
            Sign(0, key + "Choose", "\u25BE", "ChooseDate", x + half, y, ButtonWidth),
            Box(key + "Time", timeNameKey, x + half + ButtonWidth + 6, y, half),
        ];
    }
}
