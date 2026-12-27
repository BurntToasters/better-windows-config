using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace Bwc.E2E.Taskschd;

/// <summary>One launched Task Scheduler and the UI Automation handles that its tests use.</summary>
internal sealed class TaskschdRun : IDisposable
{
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

    internal static TaskschdRun Open(string scope)
    {
        ControlTestSupport.PrepareDpi();
        E2EConfig config = GuiGate.Config;
        config.EnsureExecutablesExist();
        var session = new AppSession(config, config.TaskschdExePath, environment: config.DataRootEnvironment(scope));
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

    internal bool LogNamesAppUserModelId(TimeSpan timeout)
    {
        string expected = "AppUserModelID: " + AppUserModelId;
        string folder = Path.Combine(_dataRoot, "taskschd", "logs");
        return ControlTestSupport.WaitUntil(
            () => Directory.Exists(folder) && Directory.EnumerateFiles(folder, "log-*.txt").Any(file => Contains(file, expected)),
            timeout);
    }

    public void Dispose() => Session.Dispose();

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
