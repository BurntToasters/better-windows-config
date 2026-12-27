using Bwc.UI.Dialogs;

namespace Bwc.Taskschd.Pages;

/// <summary>Builds templates from the pixel sizes of the classic forms, which use Segoe UI 9 at 96 DPI.</summary>
internal static class PageLayout
{
    private const double HorizontalUnits = 4.0 / 6.0;
    private const double VerticalUnits = 8.0 / 15.0;

    internal static ClassicPropertySheetPageDefinition Page(string title, string source, int width, int height, params ClassicControlDefinition[] controls) =>
        new(title, Form(title, source, width, height, controls), 0, 0);

    internal static ClassicDialogDefinition Form(string title, string source, int width, int height, params ClassicControlDefinition[] controls) =>
        new(title, source, X(width), Y(height), controls) { FontFace = "Segoe UI", FontPointSize = 9 };

    /// <summary>A static text. It wraps when its rectangle is higher than one line.</summary>
    internal static ClassicControlDefinition Label(string id, string text, int x, int y, int width, int height = 15) =>
        Control(ClassicControlKind.Label, 0, id, text, x, y, width, height) with { LiteralText = true, WrapText = height > 25 };

    /// <summary>A text box that can only be read. The name is what a screen reader says for it.</summary>
    internal static ClassicControlDefinition Reading(string id, string name, int x, int y, int width, int height = 23) =>
        Control(ClassicControlKind.Edit, 0, id, name, x, y, width, height) with { ReadOnly = true, TabStop = true, Multiline = height > 25, TextTop = height > 25 ? 0 : 3 };

    /// <summary>A box that shows a state and cannot be changed.</summary>
    internal static ClassicControlDefinition State(string id, string text, int x, int y, int width) =>
        Control(ClassicControlKind.CheckBox, 0, id, text, x, y, width, 15) with { LiteralText = true, Disabled = true };

    /// <summary>
    /// One of several states, with its caption as a label, because a radio button that is disabled dims its own.
    /// </summary>
    internal static ClassicControlDefinition[] Choice(string id, string text, int x, int y, int width) =>
    [
        Control(ClassicControlKind.RadioButton, 0, id, string.Empty, x, y, 14, 15) with { LiteralText = true, Disabled = true, AccessibleName = text },
        Label(id + "Text", text, x + 18, y, width - 18),
    ];

    internal static ClassicControlDefinition Group(string id, string text, int x, int y, int width, int height) =>
        Control(ClassicControlKind.GroupBox, 0, id, text, x, y, width, height);

    internal static ClassicControlDefinition List(string id, string name, int x, int y, int width, int height) =>
        Control(ClassicControlKind.DetailList, 0, id, name, x, y, width, height) with { TabStop = true };

    internal static ClassicControlDefinition Button(int command, string id, string text, int x, int y, int width, int height = 25) =>
        Control(ClassicControlKind.Button, command, id, text, x, y, width, height) with { TabStop = true };

    internal static ClassicControlDefinition Control(ClassicControlKind kind, int command, string id, string text, int x, int y, int width, int height) =>
        new(kind, command, id, text, X(x), Y(y), X(x + width) - X(x), Y(y + height) - Y(y));

    internal static int X(int pixels) => (int)Math.Round(pixels * HorizontalUnits);

    internal static int Y(int pixels) => (int)Math.Round(pixels * VerticalUnits);
}
