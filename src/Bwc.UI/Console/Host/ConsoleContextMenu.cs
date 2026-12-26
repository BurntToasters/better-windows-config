using Bwc.UI.Menu;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Bwc.UI.Console.Host;

/// <summary>The current context flyout of a console window.</summary>
public sealed class ConsoleContextMenu
{
    private const string AutomationPrefix = "ContextMenuCommand_";
    private MenuFlyout? _currentFlyout;

    /// <summary>Builds and opens a context flyout, applying host-specific state before it is shown.</summary>
    public bool Show(
        IReadOnlyList<ClassicCommandItem> items,
        FrameworkElement target,
        Point point,
        XamlRoot? xamlRoot,
        Action<IList<MenuFlyoutItemBase>> prepareItems,
        Action<string> warn)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(prepareItems);
        ArgumentNullException.ThrowIfNull(warn);
        if (xamlRoot is null || !target.IsLoaded)
        {
            return false;
        }

        _currentFlyout?.Hide();
        var flyout = new MenuFlyout();
        foreach (ClassicCommandItem item in items)
        {
            flyout.Items.Add(ClassicMenuBuilder.BuildFlyoutItem(item, AutomationPrefix));
        }

        prepareItems(flyout.Items);
        ClassicMenuMetrics.SizePopup(flyout.Items, xamlRoot.RasterizationScale);
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_currentFlyout, flyout))
            {
                _currentFlyout = null;
            }
        };
        _currentFlyout = flyout;
        try
        {
            flyout.ShowAt(target, point);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (ReferenceEquals(_currentFlyout, flyout))
            {
                _currentFlyout = null;
            }

            warn("The context menu could not be shown: " + ex.Message);
            return false;
        }
    }

    /// <summary>True while any popup other than a tooltip is open in the console window.</summary>
    public bool IsAnyMenuOpen(XamlRoot? xamlRoot)
    {
        if (xamlRoot is null)
        {
            return false;
        }

        foreach (Popup popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
        {
            if (popup.Child is not ToolTip)
            {
                return true;
            }
        }

        return false;
    }
}
