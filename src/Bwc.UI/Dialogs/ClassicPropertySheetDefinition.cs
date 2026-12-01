namespace Bwc.UI.Dialogs;

/// <summary>A page template and its location in the property sheet's client area.</summary>
/// <param name="Title">The label shown by the tab item.</param>
/// <param name="Template">The page controls in their local template order.</param>
/// <param name="X">The page's left edge in DLU, relative to the sheet client area.</param>
/// <param name="Y">The page's top edge in DLU, below the tab strip.</param>
public sealed record ClassicPropertySheetPageDefinition(
    string Title,
    ClassicDialogDefinition Template,
    int X,
    int Y);

/// <summary>A frame template and its pages for one classic property sheet.</summary>
/// <param name="FrameTemplate">The sheet caption, client size, font, and frame controls.</param>
/// <param name="Pages">The pages in tab order.</param>
public sealed record ClassicPropertySheetDefinition(
    ClassicDialogDefinition FrameTemplate,
    IReadOnlyList<ClassicPropertySheetPageDefinition> Pages);
