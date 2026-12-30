using Bwc.UI.Console.List;
using Bwc.UI.Theme;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.UI.Dialogs;

/// <summary>A <see cref="ConsoleList"/> with the frame that a list has in a classic dialog.</summary>
public sealed class ClassicDetailList : Grid, IClassicFocusHost
{
    internal ClassicDetailList(string automationId, string name, bool multiSelect)
    {
        BorderBrush = BwcBrushes.Shadow;
        BorderThickness = new Thickness(1);
        Background = BwcBrushes.Window;
        List = new ConsoleList { ListName = name, MultiSelect = multiSelect };

        // A Grid has no automation peer, so the id belongs to the list.
        AutomationProperties.SetAutomationId(List, automationId);
        Children.Add(List);
    }

    /// <summary>The list with its columns and rows.</summary>
    public ConsoleList List { get; }

    FrameworkElement IClassicFocusHost.FocusTarget => List;
}
