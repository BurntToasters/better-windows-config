using Bwc.UI.Theme;
using Bwc.UI.Tree;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Bwc.UI.Dialogs;

/// <summary>Creates the real DenseTree peer for a classic dialog tree definition.</summary>
internal static class ClassicTreeHost
{
    internal static DenseTree Create(ClassicControlDefinition definition, ClassicFontSpec font, ResourceDictionary styles)
    {
        var tree = new DenseTree
        {
            Style = ClassicControlFactory.StyleOf(styles, "BwcClassicTreeStyle"),
            Background = BwcBrushes.Window,
            FontFamily = new FontFamily(font.Face),
            FontSize = font.DipSize,
            IsTabStop = definition.TabStop,
        };
        tree.UseClassicDialogSurface();
        return tree;
    }
}
