using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace Bwc.E2E.Taskschd;

/// <summary>One launched Task Scheduler and the UI Automation handles that its tests use.</summary>
internal sealed class TaskschdRun : IDisposable
{
    private const int RunningTasks = 63002;
    internal const string RootId = "TaskschdRoot";
    internal const string ListId = "TaskschdList";
    internal const string LocalRootName = "Task Scheduler (Local)";
    internal const string LibraryName = "Task Scheduler Library";
    internal const string AppUserModelId = "BetterWindowsConfig.Taskschd";
    internal static readonly string[] ColumnIds = ["name", "status", "triggers", "nextRun", "lastRun", "lastResult", "author", "created"];

    private readonly string _dataRoot;

    private TaskschdRun(AppSession session, string dataRoot)
    {
        Session = session;
        _dataRoot = dataRoot;
    }

    internal AppSession Session { get; }

    internal string SettingsPath => Path.Combine(_dataRoot, "taskschd", "settings.json");

    /// <summary>Opens the window. It can change tasks only in the folder of the given run, and nothing without one.</summary>
    internal static TaskschdRun Open(string scope, string? runId = null, params (string Name, string Value)[] variables)
    {
        ControlTestSupport.PrepareDpi();
        E2EConfig config = GuiGate.Config;
        config.EnsureExecutablesExist();
        var environment = new Dictionary<string, string>(config.DataRootEnvironment(scope), StringComparer.Ordinal)
        {
            ["BWC_E2E_TASKSCHD_RUN_ID"] = runId ?? string.Empty,
        };
        foreach ((string name, string value) in variables)
        {
            environment[name] = value;
        }

        var session = new AppSession(config, config.TaskschdExePath, environment: environment);
        try
        {
            _ = session.WaitForElement(RootId, TimeSpan.FromSeconds(20));
            return new TaskschdRun(session, config.DataRootFor(scope));
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    internal bool HasTreeItem(string name) =>
        Session.Window.FindFirstDescendant(cf => cf.ByControlType(ControlType.TreeItem).And(cf.ByName(name))) is not null;

    internal IReadOnlyList<string> HeaderNames() => ColumnIds
        .Select(id => Session.Find("ConsoleListHeader_" + id)?.Name ?? string.Empty)
        .ToArray();

    /// <summary>The ids that are missing from an open menu of the frame.</summary>
    internal IReadOnlyList<string> MissingCommands(int menuId, params int[] commandIds)
    {
        using var driver = new EditingDriver(Session);
        try
        {
            driver.OpenMenu(menuId);
            return commandIds
                .Select(id => "MenuCommand_" + id)
                .Where(id => driver.WaitForElement(id, TimeSpan.FromSeconds(3)) is null)
                .ToArray();
        }
        finally
        {
            _ = driver.TypeKeys("ESCAPE");
        }
    }

    /// <summary>The ones of these commands that an open Action menu shows. Refresh is always in it.</summary>
    internal int[] ShownActions(params int[] commandIds)
    {
        const int ActionMenu = 59002;
        const int Refresh = 63001;
        using var driver = new EditingDriver(Session);
        try
        {
            driver.OpenMenu(ActionMenu);
            _ = driver.WaitForElement("MenuCommand_" + Refresh, TimeSpan.FromSeconds(3));
            return [.. commandIds.Where(id => driver.WaitForElement("MenuCommand_" + id, TimeSpan.FromMilliseconds(100)) is not null)];
        }
        finally
        {
            _ = driver.TypeKeys("ESCAPE");
        }
    }

    /// <summary>Selects a node of the tree by its name and opens it.</summary>
    internal bool SelectTreeItem(string name)
    {
        AutomationElement? item = null;
        bool found = ControlTestSupport.WaitUntil(
            () => (item = Session.Window.FindFirstDescendant(cf => cf.ByControlType(ControlType.TreeItem).And(cf.ByName(name)))) is not null,
            ControlTestSupport.UiTimeout);
        if (found)
        {
            ControlTestSupport.Select(item);
        }

        return found && ControlTestSupport.WaitUntil(() => ControlTestSupport.IsSelected(item), TimeSpan.FromSeconds(3));
    }

    /// <summary>Clicks a node of the tree, so that the Action menu has the commands of the folder.</summary>
    internal bool FocusTree(string name)
    {
        AutomationElement? item = Session.Window.FindFirstDescendant(cf => cf.ByControlType(ControlType.TreeItem).And(cf.ByName(name)));
        item?.Click();
        return ControlTestSupport.WaitUntil(() => ShownActions(RunningTasks) is [RunningTasks], TimeSpan.FromSeconds(5));
    }

    internal string[] RowNames(string listId = ListId) => [.. Rows(listId).Select(row => row.Name ?? string.Empty)];

    internal bool WaitForRows(string[] names, string listId = ListId) =>
        ControlTestSupport.WaitUntil(() => RowNames(listId).SequenceEqual(names, StringComparer.Ordinal), ControlTestSupport.UiTimeout);

    internal bool SelectRow(string name, string listId = ListId)
    {
        // A page that was just opened draws its list later.
        AutomationElement? row = null;
        _ = ControlTestSupport.WaitUntil(() => (row = Rows(listId).FirstOrDefault(row => row.Name == name)) is not null, TimeSpan.FromSeconds(3));
        ControlTestSupport.Select(row);
        return ControlTestSupport.WaitUntil(() => ControlTestSupport.IsSelected(row), TimeSpan.FromSeconds(3));
    }

    internal bool SelectRow(int index, string listId)
    {
        AutomationElement? row = null;
        _ = ControlTestSupport.WaitUntil(() => (row = Rows(listId).ElementAtOrDefault(index)) is not null, TimeSpan.FromSeconds(3));
        ControlTestSupport.Select(row);
        return ControlTestSupport.WaitUntil(() => ControlTestSupport.IsSelected(row), TimeSpan.FromSeconds(3));
    }

    /// <summary>Clicks a row, so that the list has the focus and the Action menu has the commands of the task.</summary>
    internal bool FocusRow(string name)
    {
        AutomationElement? row = Rows(ListId).FirstOrDefault(row => row.Name == name);
        row?.Click();
        return ControlTestSupport.WaitUntil(() => ControlTestSupport.IsSelected(row), TimeSpan.FromSeconds(3));
    }

    internal bool WaitForCell(string name, int column, string text) =>
        ControlTestSupport.WaitUntil(() => Cells(name, column + 1) is { Length: > 0 } cells && cells[column] == text, ControlTestSupport.UiTimeout);

    /// <summary>The texts of one row in the order in which the columns were defined.</summary>
    internal string[] Cells(string name, int count, string listId = ListId)
    {
        int row = Array.IndexOf(RowNames(listId), name);
        return row < 0 ? [] : [.. Enumerable.Range(0, count).Select(column => Cell(listId, row, column))];
    }

    internal bool SelectPage(string title)
    {
        AutomationElement? tab = null;
        _ = ControlTestSupport.WaitUntil(
            () => (tab = Session.Find("TaskschdPreview")?.FindAllDescendants(cf => cf.ByControlType(ControlType.TabItem))
                .FirstOrDefault(item => item.Name.StartsWith(title, StringComparison.Ordinal))) is not null,
            ControlTestSupport.StateTimeout);
        ControlTestSupport.Select(tab);
        return ControlTestSupport.WaitUntil(() => ControlTestSupport.IsSelected(tab), ControlTestSupport.StateTimeout);
    }

    internal string PageTitle(int index) => Session.Find("ClassicDialogTab_" + index)?.Name ?? string.Empty;

    /// <summary>The text of an edit or a label. An element that is not there gives a text that no test expects.</summary>
    internal string TextOf(string id)
    {
        AutomationElement? element = Session.Find(id);
        return element is null ? "(missing)" : element.Patterns.Value.IsSupported ? element.Patterns.Value.Pattern.Value.ValueOrDefault ?? string.Empty : element.Name;
    }

    internal bool WaitForText(string id, Func<string, bool> isExpected) =>
        ControlTestSupport.WaitUntil(() => isExpected(TextOf(id)), ControlTestSupport.UiTimeout);

    /// <summary>True for a box that is checked, or a radio button that is selected.</summary>
    internal bool IsChecked(string id)
    {
        AutomationElement? element = Session.Find(id);
        return element?.Patterns.Toggle.PatternOrDefault?.ToggleState.ValueOrDefault == ToggleState.On
            || element?.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true;
    }

    /// <summary>Runs one command of a menu of the frame.</summary>
    internal bool RunCommand(int menuId, int commandId)
    {
        using var driver = new EditingDriver(Session);
        driver.OpenMenu(menuId);
        return driver.WaitForElement("MenuCommand_" + commandId, TimeSpan.FromSeconds(3)) is not null && driver.Invoke("MenuCommand_" + commandId);
    }

    internal bool IsCommandEnabled(int menuId, int commandId)
    {
        using var driver = new EditingDriver(Session);
        try
        {
            driver.OpenMenu(menuId);
            return driver.WaitForElement("MenuCommand_" + commandId, TimeSpan.FromSeconds(3))?.IsEnabled == true;
        }
        finally
        {
            _ = driver.TypeKeys("ESCAPE");
        }
    }

    internal bool WaitForStatus(string part) =>
        ControlTestSupport.WaitUntil(() => StatusText().Contains(part, StringComparison.Ordinal), ControlTestSupport.UiTimeout);

    internal string StatusText() => TextOf("StatusBar.Pane0");

    internal bool LogNamesAppUserModelId(TimeSpan timeout)
    {
        string expected = "AppUserModelID: " + AppUserModelId;
        string folder = Path.Combine(_dataRoot, "taskschd", "logs");
        return ControlTestSupport.WaitUntil(
            () => Directory.Exists(folder) && Directory.EnumerateFiles(folder, "log-*.txt").Any(file => Contains(file, expected)),
            timeout);
    }

    public void Dispose() => Session.Dispose();

    private AutomationElement[] Rows(string listId) =>
        Session.Find(listId)?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem)) ?? [];

    private string Cell(string listId, int row, int column) =>
        Session.Find(listId)?.Patterns.Grid.PatternOrDefault?.GetItem(row, column)?.Properties.Name.ValueOrDefault ?? string.Empty;

    private static bool Contains(string file, string text)
    {
        try
        {
            return File.ReadAllText(file).Contains(text, StringComparison.Ordinal);
        }
        catch (IOException)
        {
            return false;
        }
    }
}
