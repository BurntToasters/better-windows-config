using System.Text.Json;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Taskschd;

/// <summary>The window of Task Scheduler: tree, columns, menus, identity and placement (taskschd-view.md, F).</summary>
[TestClass]
public sealed class TaskschdFrameTests
{
    private const int ActionMenu = 59002;
    private const int RefreshCommand = 63001;

    [TestMethod]
    [TestCategory("Taskschd")]
    [TestCategory("E2EOnly")]
    public void TaskschdFrame_ShowsTreeColumnsAndMenusAndSavesPlacement()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string settingsPath;

        using (TaskschdRun run = TaskschdRun.Open("taskschd-frame"))
        {
            settingsPath = run.SettingsPath;
            E2EResults.Record(
                "taskschd.frame.title",
                run.Session.Window.Name == "Task Scheduler",
                $"The window title is '{run.Session.Window.Name}'.");
            E2EResults.Record(
                "taskschd.frame.tree",
                run.HasTreeItem(TaskschdRun.LocalRootName) && run.HasTreeItem(TaskschdRun.LibraryName),
                $"The tree shows '{TaskschdRun.LocalRootName}' and '{TaskschdRun.LibraryName}'.");

            string[] expected = ["Name", "Status", "Triggers", "Next Run Time", "Last Run Time", "Last Run Result", "Author", "Created"];
            _ = run.SelectTreeItem(TaskschdRun.LibraryName)
                && ControlTestSupport.WaitUntil(() => run.HeaderNames().All(name => name.Length > 0), ControlTestSupport.UiTimeout);
            IReadOnlyList<string> headers = run.HeaderNames();
            E2EResults.Record(
                "taskschd.frame.columns",
                headers.SequenceEqual(expected, StringComparer.Ordinal),
                $"The list headers are [{string.Join(", ", headers)}].");

            string[] missingMenus = new[] { 59001, 59002, 59003, 59004 }.Select(id => "MenuCommand_" + id).Where(id => run.Session.Find(id) is null).ToArray();
            E2EResults.Record("taskschd.frame.menus", missingMenus.Length == 0, $"Missing menus: [{string.Join(", ", missingMenus)}].");
            IReadOnlyList<string> missingCommands = run.MissingCommands(ActionMenu, RefreshCommand);
            E2EResults.Record("taskschd.frame.action-menu", missingCommands.Count == 0, $"Missing commands in Action: [{string.Join(", ", missingCommands)}].");
            E2EResults.Record(
                "taskschd.frame.aumid",
                run.LogNamesAppUserModelId(TimeSpan.FromSeconds(10)),
                $"The app reads back '{TaskschdRun.AppUserModelId}' after it set it.");
        }

        (bool saved, string notes) = ReadPlacement(settingsPath);
        E2EResults.Record("taskschd.frame.saved-placement", saved, notes);

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Task Scheduler frame failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private static (bool Saved, string Notes) ReadPlacement(string path)
    {
        if (!File.Exists(path))
        {
            return (false, "No settings file was written.");
        }

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        int Read(string name) => document.RootElement.TryGetProperty(name, out JsonElement value) && value.TryGetInt32(out int number) ? number : 0;
        int width = Read("WindowWidth");
        int height = Read("WindowHeight");
        return (width > 0 && height > 0, $"The saved window size is {width} by {height}.");
    }
}
