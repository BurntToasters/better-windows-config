using Bwc.UI.Console.Extended;
using Bwc.UI.Console.Frame;
using Bwc.UI.Console.List;
using Bwc.UI.Console.Shell;
using Bwc.UI.Menu;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.UI.Console.Host;

/// <summary>The persisted view choices shared by console hosts.</summary>
public interface IConsoleViewSettings
{
    double? TreePaneWidth { get; set; }

    Dictionary<string, double> ColumnWidths { get; set; }

    string? ViewMode { get; set; }

    string? ExtendedTab { get; set; }

    List<string> ColumnOrder { get; set; }

    List<string> HiddenColumns { get; set; }

    bool ViewConsoleTree { get; set; }

    bool ViewStandardToolbar { get; set; }

    bool ViewSnapInToolbars { get; set; }

    bool ViewStatusBar { get; set; }

    bool ViewDescriptionBar { get; set; }

    bool AllowCustomizeViews { get; set; }

    Dictionary<string, List<string>> Sorts { get; set; }
}

/// <summary>Applies and captures the view portion of a console host's settings.</summary>
public sealed class ConsoleViewStateBinder
{
    private const double MaxSavedTreeWidth = 4096;
    public const string ViewModeRadioGroupName = "ConsoleViewMode";

    public const int LargeIconsCommandId = 1004;
    public const int SmallIconsCommandId = 1005;
    public const int ListCommandId = 1006;
    public const int DetailCommandId = 1007;

    private readonly ConsoleShell _shell;
    private readonly ConsoleList _list;
    private readonly ConsoleExtendedView _extended;
    private readonly ConsoleFrameCommands _frameCommands;

    public ConsoleViewStateBinder(
        ConsoleShell shell,
        ConsoleList list,
        ConsoleExtendedView extended,
        ConsoleFrameCommands frameCommands)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(extended);
        ArgumentNullException.ThrowIfNull(frameCommands);
        _shell = shell;
        _list = list;
        _extended = extended;
        _frameCommands = frameCommands;
    }

    /// <summary>Applies the saved tree width, list mode and tab. Invalid values are ignored.</summary>
    public void ApplySavedView(IConsoleViewSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.TreePaneWidth is { } width && !double.IsNaN(width) && width > 0 && width <= MaxSavedTreeWidth)
        {
            _shell.TreePaneWidth = width;
        }

        if (Enum.TryParse(settings.ViewMode, ignoreCase: false, out ConsoleListViewMode mode) && Enum.IsDefined(mode))
        {
            _list.ViewMode = mode;
        }

        if (Enum.TryParse(settings.ExtendedTab, ignoreCase: false, out ConsoleViewTab tab) && Enum.IsDefined(tab))
        {
            _extended.SelectedTab = tab;
        }

    }

    /// <summary>Loads column order and visibility before a list begins capturing its layout.</summary>
    public void ApplySavedColumnChoice(IConsoleViewSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _frameCommands.ColumnChoice = ConsoleColumnChoice.From(settings.ColumnOrder, settings.HiddenColumns);
    }

    /// <summary>Applies the five view switches; an absent settings field retains the default of shown.</summary>
    public void ApplySavedSwitches(IConsoleViewSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _shell.IsTreeVisible = settings.ViewConsoleTree;
        _shell.IsToolbarVisible = settings.ViewStandardToolbar;
        _shell.AreSnapInToolbarsVisible = settings.ViewSnapInToolbars;
        _shell.IsStatusBarVisible = settings.ViewStatusBar;
        _extended.IsDescriptionBarShown = settings.ViewDescriptionBar;
    }

    /// <summary>Applies the saved Options choice.</summary>
    public void ApplySavedOptions(IConsoleViewSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _frameCommands.ApplySavedOptions(settings.AllowCustomizeViews);
    }

    /// <summary>Captures the shared state without changing the host's persisted names or formats.</summary>
    public void Capture(
        IConsoleViewSettings settings,
        IReadOnlyDictionary<string, double> columnWidths,
        ConsoleSortStacks sortStacks)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(columnWidths);
        ArgumentNullException.ThrowIfNull(sortStacks);

        settings.TreePaneWidth = _shell.TreePaneWidth;
        settings.ViewMode = _list.ViewMode.ToString();
        settings.ExtendedTab = _extended.SelectedTab.ToString();
        settings.ColumnOrder = [.. _frameCommands.ColumnChoice.Order];
        settings.HiddenColumns = [.. _frameCommands.ColumnChoice.Hidden];
        settings.ViewConsoleTree = _shell.IsTreeVisible;
        settings.ViewStandardToolbar = _shell.IsToolbarVisible;
        settings.ViewSnapInToolbars = _shell.AreSnapInToolbarsVisible;
        settings.ViewStatusBar = _shell.IsStatusBarVisible;
        settings.ViewDescriptionBar = _extended.IsDescriptionBarShown;
        settings.AllowCustomizeViews = _frameCommands.Options.AllowCustomizeViews;
        var widths = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, double> pair in columnWidths)
        {
            widths[pair.Key] = pair.Value;
        }

        settings.ColumnWidths = widths;
        settings.Sorts = sortStacks.ToSettings();
    }

    /// <summary>Creates the four shared radio entries for the View menu.</summary>
    public static List<ClassicCommandItem> CreateViewModeItems(
        Func<ConsoleListViewMode, string> label,
        Action<ConsoleListViewMode> setMode)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(setMode);
        return
        [
            ClassicMenuBuilder.Command(label(ConsoleListViewMode.LargeIcons), LargeIconsCommandId, true, invoke: () => setMode(ConsoleListViewMode.LargeIcons), kind: ClassicCommandKind.Radio, radioGroup: ViewModeRadioGroupName),
            ClassicMenuBuilder.Command(label(ConsoleListViewMode.SmallIcons), SmallIconsCommandId, true, invoke: () => setMode(ConsoleListViewMode.SmallIcons), kind: ClassicCommandKind.Radio, radioGroup: ViewModeRadioGroupName),
            ClassicMenuBuilder.Command(label(ConsoleListViewMode.List), ListCommandId, true, invoke: () => setMode(ConsoleListViewMode.List), kind: ClassicCommandKind.Radio, radioGroup: ViewModeRadioGroupName),
            ClassicMenuBuilder.Command(label(ConsoleListViewMode.Detail), DetailCommandId, true, invoke: () => setMode(ConsoleListViewMode.Detail), kind: ClassicCommandKind.Radio, radioGroup: ViewModeRadioGroupName),
        ];
    }

    /// <summary>Updates the View popup's checked mode without rebuilding its command wrappers.</summary>
    public static void SyncViewModeChecks(MenuBar menu, ConsoleListViewMode mode)
    {
        ArgumentNullException.ThrowIfNull(menu);
        ClassicMenuBuilder.SetRadioChecked(menu, ViewModeRadioGroupName, CommandIdForViewMode(mode));
    }

    public static int CommandIdForViewMode(ConsoleListViewMode mode) => mode switch
    {
        ConsoleListViewMode.LargeIcons => LargeIconsCommandId,
        ConsoleListViewMode.SmallIcons => SmallIconsCommandId,
        ConsoleListViewMode.List => ListCommandId,
        _ => DetailCommandId,
    };
}
