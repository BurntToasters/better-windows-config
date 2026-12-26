using Microsoft.UI.Xaml.Controls;

namespace Bwc.UI.Dialogs;

/// <summary>
/// The parts of a list row that has several texts. A row with one text gets the font of the dialog from the row
/// template of its list. That template is not used for a row made of a panel, so each text of the panel names the font.
/// </summary>
public static class ClassicListRow
{
    /// <summary>One text of a row that has several, in the font of the list.</summary>
    public static TextBlock Cell(ListBox list, string text)
    {
        ArgumentNullException.ThrowIfNull(list);
        return new TextBlock { Text = text, FontFamily = list.FontFamily, FontSize = list.FontSize };
    }
}
