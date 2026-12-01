using Bwc.E2E.Editing;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Services;

/// <summary>V2 command routes, state-based enablement, context menus, and shared frame commands.</summary>
[TestClass]
public sealed class ServicesCommandsTests
{
    private const int ActionMenuId = 59002;
    private const int FileMenuId = 59001;
    private const int HelpMenuId = 59004;
    private const int OptionsCommandId = 13220;
    private const int ExportCommandId = 13436;
    private const int StartCommandId = 62001;
    private const int StopCommandId = 62002;
    private const int PauseCommandId = 62003;
    private const int ResumeCommandId = 62004;
    private const int RestartCommandId = 62005;
    private const int AllTasksCommandId = 62006;
    private const int RefreshCommandId = 62007;

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesCommands_EnableOnlyCapabilitiesFromCurrentServiceState()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "commands-states",
            new ServicesFixture("Stopped service")
            {
                State = "Stopped",
                StartMode = "Manual",
                Accepts = ["Stop", "PauseContinue"],
            },
            new ServicesFixture("Disabled service")
            {
                State = "Stopped",
                StartMode = "Disabled",
                Accepts = ["Stop", "PauseContinue"],
            },
            new ServicesFixture("Running service without controls")
            {
                State = "Running",
                StartMode = "Automatic",
                Accepts = [],
            },
            new ServicesFixture("Running service")
            {
                State = "Running",
                StartMode = "Automatic",
                Accepts = ["Stop", "PauseContinue"],
            },
            new ServicesFixture("Paused service")
            {
                State = "Paused",
                StartMode = "Automatic",
                Accepts = ["Stop", "PauseContinue"],
            });

        using (ServicesRun run = ServicesRun.Open("commands-states", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            CheckToolbar(run, sandbox.DisplayNames[0], [true, false, false, false, false], "stopped");
            E2EResults.Record(
                "services.commands.stopped-description-links",
                run.HasDescriptionLink("Start")
                    && !run.HasDescriptionLink("Stop")
                    && !run.HasDescriptionLink("Pause")
                    && !run.HasDescriptionLink("Resume")
                    && !run.HasDescriptionLink("Restart"),
                "The Stopped description pane exposes only Start.");
            CheckActionMenu(driver, [true, false, false, false, false], "stopped");

            CheckToolbar(run, sandbox.DisplayNames[1], [false, false, false, false, false], "disabled");
            CheckActionMenu(driver, [false, false, false, false, false], "disabled");

            CheckToolbar(run, sandbox.DisplayNames[2], [false, false, false, false, false], "running-without-controls");
            CheckActionMenu(driver, [false, false, false, false, false], "running-without-controls");

            CheckToolbar(run, sandbox.DisplayNames[3], [false, true, true, false, true], "running");
            E2EResults.Record(
                "services.commands.running-description-links",
                run.HasDescriptionLink("Stop")
                    && run.HasDescriptionLink("Pause")
                    && run.HasDescriptionLink("Restart")
                    && !run.HasDescriptionLink("Start")
                    && !run.HasDescriptionLink("Resume"),
                "The Running description pane exposes Stop, Pause, and Restart.");
            CheckActionMenu(driver, [false, true, true, false, true], "running");

            CheckToolbar(run, sandbox.DisplayNames[4], [false, true, false, true, true], "paused");
            CheckActionMenu(driver, [false, true, false, true, true], "paused");

            AutomationElement? rootItem = ControlTestSupport.FindRowByName(
                run.Session,
                ControlTestSupport.TreeControl,
                FlaUI.Core.Definitions.ControlType.TreeItem,
                ServicesRun.LocalRootName);
            bool rootIsTreeItem = rootItem?.ControlType == FlaUI.Core.Definitions.ControlType.TreeItem;
            E2EResults.Record(
                "services.commands.root-context-tree-item",
                rootIsTreeItem,
                $"The root target is a TreeItem in TreeControl; found={rootItem is not null}, type={rootItem?.ControlType}.");

            ControlTestSupport.Select(rootItem);
            bool selectedRoot = rootIsTreeItem && ControlTestSupport.WaitForTreeSelection(
                run.Session,
                ServicesRun.LocalRootName,
                TimeSpan.FromSeconds(4));
            bool nativeFocus = selectedRoot && ControlTestSupport.WaitForTreeKeyboardFocus(
                run.Session,
                ServicesRun.LocalRootName,
                TimeSpan.FromSeconds(4)) && ControlTestSupport.IsTreeKeyboardFocused(run.Session, ServicesRun.LocalRootName);
            E2EResults.Record(
                "services.commands.root-context-focus",
                nativeFocus,
                $"The selected root owns keyboard focus while the Services HWND is foreground; selected={selectedRoot}, nativeFocus={ControlTestSupport.IsTreeKeyboardFocused(run.Session, ServicesRun.LocalRootName)}.");

            bool contextRequested = nativeFocus && driver.TypeKeys("SHIFT+F10");
            bool rootRefresh = contextRequested && driver.WaitForElement("ContextMenuCommand_" + RefreshCommandId, TimeSpan.FromSeconds(4)) is not null;
            bool rootAllTasks = contextRequested && driver.WaitForElement("ContextMenuCommand_" + AllTasksCommandId, TimeSpan.FromSeconds(4)) is not null;
            E2EResults.Record(
                "services.commands.root-context-refresh",
                rootRefresh,
                $"Shift+F10 on the focused Services root exposes Refresh; sent={contextRequested}, found={rootRefresh}.");
            E2EResults.Record(
                "services.commands.root-context-all-tasks",
                rootAllTasks,
                $"The same root context menu exposes All Tasks; sent={contextRequested}, found={rootAllTasks}.");
            _ = driver.TypeKeys("ESCAPE");

            E2EResults.Record(
                "services.commands.row-context",
                run.SelectService(sandbox.DisplayNames[0])
                    && run.HasContextCommand(AllTasksCommandId, TimeSpan.FromSeconds(4)),
                "A selected service row exposes its All Tasks submenu.");
        }

        IReadOnlyList<ServicesJournalCall> calls = sandbox.JournalCalls();
        bool noWrites = calls.All(call => call.Operation is "EnumerateServices" or "QueryServiceConfig" or "QueryServiceStatus");
        E2EResults.Record(
            "services.commands.capability-check-no-write",
            calls.Count > 0 && noWrites,
            $"Inspecting state and menus issued no writes; journal operations=[{string.Join(", ", calls.Select(call => call.Operation))}].");
        string evidence = sandbox.PublishEvidence("commands-states");
        E2EResults.Record("services.commands.state-evidence", Directory.Exists(evidence), $"Seed and journal evidence: {evidence}.");
        AssertNoFailures(checkStart, "Services capability checks failed");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesCommands_SharedFrameCommandsAreReachable()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create("commands-frame");
        using (ServicesRun run = ServicesRun.Open("commands-frame", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool actionFrameExport = false;
            try
            {
                driver.OpenMenu(ActionMenuId);
                AutomationElement? export = driver.WaitForElement("MenuCommand_" + ExportCommandId, TimeSpan.FromSeconds(3));
                actionFrameExport = export is { IsEnabled: true };
            }
            catch (InvalidOperationException)
            {
            }
            finally
            {
                _ = driver.TypeKeys("ESCAPE");
            }

            E2EResults.Record(
                "services.commands.export-list",
                actionFrameExport && run.ToolbarEnabled("ExportList"),
                "Action > Export List and the shared Export List toolbar button are enabled.");

            bool helpEntries = false;
            try
            {
                driver.OpenMenu(HelpMenuId);
                helpEntries = driver.WaitForElement("MenuCommand_12804", TimeSpan.FromSeconds(3)) is not null
                    && driver.WaitForElement("MenuCommand_13245", TimeSpan.FromSeconds(3)) is not null
                    && driver.WaitForElement("MenuCommand_57664", TimeSpan.FromSeconds(3)) is not null;
            }
            catch (InvalidOperationException)
            {
            }
            finally
            {
                _ = driver.TypeKeys("ESCAPE");
            }

            E2EResults.Record("services.commands.help-about", helpEntries, "Help Topics, the project site, and About are routed through the shared frame.");

            bool optionsOpened = false;
            try
            {
                driver.OpenMenu(FileMenuId, OptionsCommandId);
                optionsOpened = driver.WaitForElement("ConsoleOptions", TimeSpan.FromSeconds(5)) is not null;
            }
            catch (InvalidOperationException)
            {
            }

            if (optionsOpened)
            {
                _ = driver.Invoke("ConsoleOptions.Cancel");
            }

            bool optionsClosed = optionsOpened && ControlTestSupport.WaitUntil(
                () => driver.WaitForElement("ConsoleOptions", TimeSpan.FromMilliseconds(100)) is null,
                TimeSpan.FromSeconds(5));
            E2EResults.Record("services.commands.options-dialog", optionsOpened && optionsClosed, "File > Options opens and closes the shared Options dialog.");
        }

        string evidence = sandbox.PublishEvidence("commands-frame");
        E2EResults.Record("services.commands.frame-evidence", Directory.Exists(evidence), $"Seed and journal evidence: {evidence}.");
        AssertNoFailures(checkStart, "Services frame command checks failed");
    }

    private static void CheckToolbar(ServicesRun run, string serviceName, IReadOnlyList<bool> expected, string stage)
    {
        bool selected = run.SelectService(serviceName);
        string[] ids = ["ServicesStart", "ServicesStop", "ServicesPause", "ServicesResume", "ServicesRestart"];
        bool actualMatches = ids.Select(run.ToolbarEnabled).SequenceEqual(expected);
        E2EResults.Record(
            "services.commands." + stage + ".toolbar",
            selected && actualMatches,
            $"Selected '{serviceName}', toolbar enabled=[{string.Join(",", ids.Select(run.ToolbarEnabled))}], expected=[{string.Join(",", expected)}].");
    }

    private static void CheckActionMenu(EditingDriver driver, IReadOnlyList<bool> expected, string stage)
    {
        bool opened = false;
        bool matches = false;
        string observed = string.Empty;
        try
        {
            driver.OpenMenu(ActionMenuId);
            opened = true;
            int[] commandIds = [StartCommandId, StopCommandId, PauseCommandId, ResumeCommandId, RestartCommandId];
            bool[] enabled = commandIds.Select(id => driver.WaitForElement("MenuCommand_" + id, TimeSpan.FromSeconds(3))?.IsEnabled == true).ToArray();
            observed = string.Join(",", enabled);
            matches = enabled.SequenceEqual(expected);
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            if (opened)
            {
                _ = driver.TypeKeys("ESCAPE");
            }
        }

        E2EResults.Record(
            "services.commands." + stage + ".action-menu",
            opened && matches,
            $"Action menu controls enabled=[{observed}], expected=[{string.Join(",", expected)}].");
    }

    private static void AssertNoFailures(int checkStart, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"{message}:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
