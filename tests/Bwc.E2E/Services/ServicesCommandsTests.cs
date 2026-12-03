using Bwc.E2E.Editing;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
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

            AutomationElement? rootItem = FindLocalRoot(run);
            bool rootIsTreeItem = rootItem?.ControlType == ControlType.TreeItem;
            E2EResults.Record(
                "services.commands.root-context-tree-item",
                rootIsTreeItem,
                $"The root target is a TreeItem in TreeControl; found={rootItem is not null}, type={rootItem?.ControlType}.");

            ControlTestSupport.Select(rootItem);
            bool selectedRoot = rootIsTreeItem && ControlTestSupport.WaitForTreeSelection(
                run.Session,
                ServicesRun.LocalRootName,
                TimeSpan.FromSeconds(4));
            bool foregroundEnsured = selectedRoot && run.Session.EnsureForeground(TimeSpan.FromSeconds(3));
            bool foregroundBeforeFocus = foregroundEnsured && IsServicesMainRootForeground(run, out _);
            rootItem = FindLocalRoot(run);
            bool selectedBeforeFocus = IsSelectedRoot(rootItem);
            bool focusCalled = false;
            if (rootIsTreeItem && foregroundBeforeFocus && selectedBeforeFocus)
            {
                try
                {
                    rootItem!.Focus();
                    focusCalled = true;
                }
                catch (Exception)
                {
                    focusCalled = false;
                }
            }

            bool focusSettled = ControlTestSupport.WaitUntil(() =>
            {
                AutomationElement? currentRoot = FindLocalRoot(run);
                return IsSelectedRoot(currentRoot)
                    && HasTreeKeyboardFocus(run, currentRoot)
                    && IsServicesMainRootForeground(run, out _);
            }, TimeSpan.FromSeconds(3));

            AutomationElement? rootBeforeKeys = FindLocalRoot(run);
            bool selectedImmediatelyBeforeKeys = IsSelectedRoot(rootBeforeKeys);
            bool treeFocusedImmediatelyBeforeKeys = HasTreeKeyboardFocus(run, rootBeforeKeys);
            bool foregroundImmediatelyBeforeKeys = IsServicesMainRootForeground(run, out IntPtr foregroundBeforeKeys);
            bool nativeFocus = rootIsTreeItem
                && selectedImmediatelyBeforeKeys
                && treeFocusedImmediatelyBeforeKeys
                && foregroundImmediatelyBeforeKeys;
            bool contextRequested = nativeFocus && driver.TypeKeys("SHIFT+F10");
            E2EResults.Record(
                "services.commands.root-context-focus",
                nativeFocus,
                $"Root selected before Focus={selectedBeforeFocus}, Focus called={focusCalled}, bounded focus wait={focusSettled}, immediately before Shift+F10 selected/focused/Services foreground={selectedImmediatelyBeforeKeys}/{treeFocusedImmediatelyBeforeKeys}/{foregroundImmediatelyBeforeKeys}, foreground={DescribeServicesForeground(run, foregroundBeforeKeys)}, sent={contextRequested}.");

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
            if (contextRequested && IsServicesMainRootForeground(run, out _))
            {
                _ = driver.TypeKeys("ESCAPE");
            }

            bool rootMenuClosed = ControlTestSupport.WaitUntil(
                () => driver.WaitForElement("ContextMenuCommand_" + RefreshCommandId, TimeSpan.FromMilliseconds(100)) is null
                    && driver.WaitForElement("ContextMenuCommand_" + AllTasksCommandId, TimeSpan.FromMilliseconds(100)) is null,
                TimeSpan.FromSeconds(3));
            E2EResults.Record(
                "services.commands.root-context-dismissed",
                rootMenuClosed,
                $"The root context menu closed before the row route; closed={rootMenuClosed}, foreground={DescribeServicesForeground(run, Win32.GetForegroundWindow())}.");
            string rowContextDiagnostics = "not attempted because the root menu was not verified closed.";
            bool rowContext = rootMenuClosed && TryOpenSelectedRowContext(
                run,
                driver,
                sandbox.DisplayNames[0],
                AllTasksCommandId,
                TimeSpan.FromSeconds(4),
                out rowContextDiagnostics);
            E2EResults.Record(
                "services.commands.row-context",
                rowContext,
                $"The exact selected service row exposes its All Tasks submenu; root menu closed={rootMenuClosed}, {rowContextDiagnostics}.");
            if (rowContext && IsServicesMainRootForeground(run, out _))
            {
                _ = driver.TypeKeys("ESCAPE");
            }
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

    private static AutomationElement? FindLocalRoot(ServicesRun run) =>
        ControlTestSupport.FindRowByName(
            run.Session,
            ControlTestSupport.TreeControl,
            ControlType.TreeItem,
            ServicesRun.LocalRootName);

    private static bool IsSelectedRoot(AutomationElement? root) =>
        root?.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true;

    private static bool HasTreeKeyboardFocus(ServicesRun run, AutomationElement? root)
    {
        try
        {
            return run.Session.Find(ControlTestSupport.TreeControl)?
                    .Properties.HasKeyboardFocus.ValueOrDefault == true
                || root?.Properties.HasKeyboardFocus.ValueOrDefault == true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsServicesMainRootForeground(ServicesRun run, out IntPtr foreground)
    {
        foreground = Win32.GetForegroundWindow();
        return foreground != IntPtr.Zero
            && Win32.ProcessIdOf(foreground) == unchecked((uint)run.Session.ProcessId)
            && Win32.RootWindowOf(foreground) == run.Session.MainHwnd;
    }

    private static string DescribeServicesForeground(ServicesRun run, IntPtr foreground)
    {
        IntPtr root = Win32.RootWindowOf(foreground);
        return $"hwnd=0x{foreground.ToInt64():X}, class='{Win32.ClassNameOf(foreground)}', child={foreground != IntPtr.Zero && foreground != run.Session.MainHwnd}, root=0x{root.ToInt64():X}, pid={Win32.ProcessIdOf(foreground)}";
    }

    private static bool TryGetVerifiedClickPoint(
        ServicesRun run,
        AutomationElement container,
        AutomationElement target,
        out System.Drawing.Point point,
        out string stages)
    {
        point = default;
        bool foregroundBefore = IsServicesMainRootForeground(run, out IntPtr foregroundBeforeHwnd);
        bool clickable = false;
        bool inBounds = false;
        bool pointHitsServices = false;
        bool foregroundAfter = false;
        IntPtr hitRoot = IntPtr.Zero;
        uint hitProcess = 0;
        System.Drawing.Rectangle visibleBounds = System.Drawing.Rectangle.Empty;
        try
        {
            if (foregroundBefore
                && Win32.GetWindowRect(run.Session.MainHwnd, out Win32.NativeRect windowRect))
            {
                System.Drawing.Rectangle windowBounds = System.Drawing.Rectangle.FromLTRB(
                    windowRect.Left,
                    windowRect.Top,
                    windowRect.Right,
                    windowRect.Bottom);
                visibleBounds = System.Drawing.Rectangle.Intersect(target.BoundingRectangle, container.BoundingRectangle);
                visibleBounds = System.Drawing.Rectangle.Intersect(visibleBounds, windowBounds);
                clickable = target.TryGetClickablePoint(out point);
                inBounds = clickable
                    && visibleBounds.Width >= 8
                    && visibleBounds.Height >= 6
                    && visibleBounds.Contains(point);
            }

            if (inBounds && IsServicesMainRootForeground(run, out _))
            {
                IntPtr hit = Win32.WindowFromPoint(new Win32.NativePoint(point.X, point.Y));
                hitRoot = Win32.RootWindowOf(hit);
                hitProcess = Win32.ProcessIdOf(hit);
                pointHitsServices = hit != IntPtr.Zero
                    && hitProcess == unchecked((uint)run.Session.ProcessId)
                    && hitRoot == run.Session.MainHwnd
                    && Win32.ProcessIdOf(hitRoot) == unchecked((uint)run.Session.ProcessId);
            }
        }
        catch (Exception)
        {
            clickable = false;
            inBounds = false;
            pointHitsServices = false;
        }

        foregroundAfter = IsServicesMainRootForeground(run, out IntPtr foregroundAfterHwnd);
        bool valid = foregroundBefore && clickable && inBounds && pointHitsServices && foregroundAfter;
        stages = $"fg=[{DescribeServicesForeground(run, foregroundBeforeHwnd)}]→[{DescribeServicesForeground(run, foregroundAfterHwnd)}], clickable={clickable}, in-bounds={inBounds}, hit pid/root={hitProcess}/0x{hitRoot.ToInt64():X}, visible={visibleBounds}.";
        return valid;
    }

    private static AutomationElement? FindExactServiceRow(ServicesRun run, string displayName)
    {
        AutomationElement? list = run.Session.Find(ServicesRun.ListId);
        return list?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
            .FirstOrDefault(row => string.Equals(row.Name, displayName, StringComparison.Ordinal));
    }

    private static bool TryOpenSelectedRowContext(
        ServicesRun run,
        EditingDriver driver,
        string displayName,
        int commandId,
        TimeSpan timeout,
        out string stages)
    {
        bool foregroundRequested = run.Session.EnsureForeground(TimeSpan.FromSeconds(3));
        bool foregroundBeforeSelect = foregroundRequested && IsServicesMainRootForeground(run, out _);
        bool selectRequested = foregroundBeforeSelect && run.SelectService(displayName);
        if (selectRequested)
        {
            string screenshot = E2EResults.CaptureScreenshot("services.commands.selected-row", run.Session);
            E2EResults.Record("services.commands.selected-row", File.Exists(screenshot),
                $"Settled Services window before checking the row's click point: {screenshot}.");
        }
        bool foregroundAfterSelect = run.Session.EnsureForeground(TimeSpan.FromSeconds(3))
            && IsServicesMainRootForeground(run, out _);
        AutomationElement? list = run.Session.Find(ServicesRun.ListId);
        AutomationElement? row = FindExactServiceRow(run, displayName);
        bool rowFound = row is not null;
        bool exactName = row is not null && string.Equals(row.Name, displayName, StringComparison.Ordinal);
        bool selected = ControlTestSupport.IsSelected(row);
        string pointStages = "skipped: list, exact row, selection, or main foreground was unavailable.";
        System.Drawing.Point point = default;
        bool pointVerified = selectRequested && foregroundAfterSelect && list is not null && row is not null
            && exactName && selected
            && TryGetVerifiedClickPoint(run, list, row, out point, out pointStages);

        AutomationElement? rowAtClick = FindExactServiceRow(run, displayName);
        bool exactAtClick = rowAtClick is not null && string.Equals(rowAtClick.Name, displayName, StringComparison.Ordinal);
        bool selectedAtClick = ControlTestSupport.IsSelected(rowAtClick);
        bool geometryStable = false;
        try
        {
            geometryStable = row is not null
                && rowAtClick is not null
                && row.BoundingRectangle == rowAtClick.BoundingRectangle;
        }
        catch (Exception)
        {
            geometryStable = false;
        }
        bool foregroundImmediatelyBeforeClick = IsServicesMainRootForeground(run, out IntPtr foregroundBeforeClickHwnd);
        bool rightClickSent = false;
        if (pointVerified && exactAtClick && selectedAtClick && geometryStable && foregroundImmediatelyBeforeClick)
        {
            try
            {
                Mouse.RightClick(point);
                rightClickSent = true;
            }
            catch (Exception)
            {
                rightClickSent = false;
            }
        }

        bool commandVisible = rightClickSent
            && driver.WaitForElement("ContextMenuCommand_" + commandId, timeout) is not null;
        stages = $"select via run.SelectService={selectRequested}, row found/exact/selected={rowFound}/{exactName}/{selected}, foreground={foregroundBeforeSelect}/{foregroundAfterSelect}/{DescribeServicesForeground(run, foregroundBeforeClickHwnd)}, point=[{pointStages}], re-resolved exact/selected={exactAtClick}/{selectedAtClick}, bounds stable={geometryStable}, right-click={rightClickSent}, command visible={commandVisible}.";
        return commandVisible;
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
