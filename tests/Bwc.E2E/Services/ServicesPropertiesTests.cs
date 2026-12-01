using System.Text.Json;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Services;

/// <summary>End-to-end checks for the Services Properties sheet and General page.</summary>
[TestClass]
public sealed class ServicesPropertiesTests
{
    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_GeneralAppliesCommandsAndCancelDiscardsEdits()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create("properties-general");
        const string startParameter = "e2e-general-parameter-47";
        WritePropertiesSeed(sandbox);

        using (ServicesRun run = ServicesRun.Open("properties-general", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = OpenProperties(run, driver, "Property Fixture");
            AutomationElement? serviceName = driver.WaitForElement("ServicesGeneralServiceName", TimeSpan.FromSeconds(3));
            E2EResults.Record(
                "services.properties.general-opens-by-double-click",
                opened && serviceName is not null,
                $"double-click opened the General page={serviceName is not null}.");

            bool serviceNameMatches = driver.TextOf("ServicesGeneralServiceName") == sandbox.ServiceNames[0];
            bool displayNameMatches = driver.TextOf("ServicesGeneralDisplayName") == "Property Fixture";
            bool descriptionMatches = driver.TextOf("ServicesGeneralDescription") == "Description for Properties E2E";
            bool binaryPathMatches = driver.TextOf("ServicesGeneralBinaryPath") == "fixture-property-service.exe";
            bool statusMatches = driver.WaitForElement("ServicesGeneralStatus")?.Name == "Stopped";
            bool startupMatches = driver.WaitForElement("ServicesGeneralStartupType")?.AsComboBox().SelectedItem?.Name == "Manual";
            bool fieldsMatch = serviceNameMatches && displayNameMatches && descriptionMatches
                && binaryPathMatches && statusMatches && startupMatches;
            E2EResults.Record(
                "services.properties.general-fields",
                fieldsMatch,
                $"Service/display/description/path/status/startup match={serviceNameMatches}/{displayNameMatches}/{descriptionMatches}/{binaryPathMatches}/{statusMatches}/{startupMatches}.");

            bool applyStartsDisabled = driver.WaitForElement("ServicesPropertySheetApply")?.IsEnabled == false;
            bool startupSelected = Choose(driver, "ServicesGeneralStartupType", "Automatic (Delayed Start)");
            bool applyEnabled = WaitUntil(
                () => driver.WaitForElement("ServicesPropertySheetApply", TimeSpan.FromMilliseconds(100))?.IsEnabled == true,
                TimeSpan.FromSeconds(3));
            E2EResults.Record(
                "services.properties.general-dirty-tracking",
                applyStartsDisabled && startupSelected && applyEnabled,
                $"Apply starts disabled={applyStartsDisabled}, startup choice accepted={startupSelected}, enabled after edit={applyEnabled}.");

            bool applied = driver.Invoke("ServicesPropertySheetApply");
            bool applyCleared = WaitUntil(
                () => driver.WaitForElement("ServicesPropertySheetApply", TimeSpan.FromMilliseconds(100))?.IsEnabled == false,
                TimeSpan.FromSeconds(3));
            bool configurationWrite = WaitUntil(
                () => sandbox.JournalOperations().Contains("ChangeServiceConfig", StringComparer.Ordinal),
                TimeSpan.FromSeconds(3));
            E2EResults.Record(
                "services.properties.general-apply",
                applied && applyCleared && configurationWrite,
                $"Apply invoked={applied}, Apply cleared={applyCleared}, fake configuration write recorded={configurationWrite}.");

            bool parametersEntered = driver.SetText("ServicesGeneralStartParameters", startParameter);
            bool startEnabled = driver.WaitForElement("ServicesGeneralStart")?.IsEnabled == true;
            bool stopInitiallyDisabled = driver.WaitForElement("ServicesGeneralStop")?.IsEnabled == false;
            bool startInvoked = driver.Invoke("ServicesGeneralStart");
            bool running = WaitUntil(
                () => driver.WaitForElement("ServicesGeneralStatus", TimeSpan.FromMilliseconds(100))?.Name == "Running",
                TimeSpan.FromSeconds(10));
            bool parametersCleared = driver.SetText("ServicesGeneralStartParameters", string.Empty);
            E2EResults.Record(
                "services.properties.general-start-parameters",
                parametersEntered && parametersCleared && startEnabled && stopInitiallyDisabled && startInvoked && running
                    && sandbox.JournalOperations().Contains("StartService", StringComparer.Ordinal),
                $"Start parameters entered/cleared={parametersEntered}/{parametersCleared}, Start enabled={startEnabled}, Stop initially disabled={stopInitiallyDisabled}, Start invoked={startInvoked}, status became Running={running}.");

            bool pauseInvoked = driver.Invoke("ServicesGeneralPause");
            bool paused = WaitUntil(
                () => driver.WaitForElement("ServicesGeneralStatus", TimeSpan.FromMilliseconds(100))?.Name == "Paused",
                TimeSpan.FromSeconds(10));
            bool resumeEnabled = driver.WaitForElement("ServicesGeneralResume")?.IsEnabled == true;
            bool resumeInvoked = driver.Invoke("ServicesGeneralResume");
            bool resumed = WaitUntil(
                () => driver.WaitForElement("ServicesGeneralStatus", TimeSpan.FromMilliseconds(100))?.Name == "Running",
                TimeSpan.FromSeconds(10));
            bool stopInvoked = driver.Invoke("ServicesGeneralStop");
            bool stopped = WaitUntil(
                () => driver.WaitForElement("ServicesGeneralStatus", TimeSpan.FromMilliseconds(100))?.Name == "Stopped",
                TimeSpan.FromSeconds(10));
            int controlCalls = sandbox.JournalOperations().Count(operation => operation == "ControlService");
            E2EResults.Record(
                "services.properties.general-control-buttons",
                pauseInvoked && paused && resumeEnabled && resumeInvoked && resumed && stopInvoked && stopped && controlCalls == 3,
                $"Pause={paused}, Resume={resumed}, Stop={stopped}, ControlService calls={controlCalls}.");

            string journal = File.ReadAllText(sandbox.JournalPath);
            E2EResults.Record(
                "services.properties.general-parameter-not-journaled",
                !journal.Contains(startParameter, StringComparison.Ordinal),
                "The fake SCM journal does not serialize the start parameter text.");

            int configurationWritesBeforeCancel = sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig");
            bool reopened = OpenProperties(run, driver, "Property Fixture");
            bool canceledEdit = Choose(driver, "ServicesGeneralStartupType", "Disabled")
                && driver.Invoke("ServicesPropertySheetCancel")
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            int configurationWritesAfterCancel = sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig");
            E2EResults.Record(
                "services.properties.general-cancel-discards",
                reopened && canceledEdit && configurationWritesAfterCancel == configurationWritesBeforeCancel,
                $"sheet reopened={reopened}, canceled edit={canceledEdit}, configuration writes before/after={configurationWritesBeforeCancel}/{configurationWritesAfterCancel}.");
        }

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Properties General failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_GeneralStopConfirmsAndStopsDependentsFirst()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-general-stop-dependents",
            new ServicesFixture("Property Root")
            {
                State = "Running",
                StartMode = "Manual",
                Accepts = ["Stop"],
            },
            new ServicesFixture("Property Dependent")
            {
                State = "Running",
                StartMode = "Manual",
                Accepts = ["Stop"],
                DependsOn = [$"BwcE2E-{GuiGate.Config.RunId}-1"],
            });

        using (ServicesRun run = ServicesRun.Open("properties-general-stop-dependents", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = OpenProperties(run, driver, "Property Root");
            bool dirty = opened && Choose(driver, "ServicesGeneralStartupType", "Automatic")
                && WaitUntil(
                    () => driver.WaitForElement("ServicesPropertySheetApply", TimeSpan.FromMilliseconds(100))?.IsEnabled == true,
                    TimeSpan.FromSeconds(3));
            bool invoked = dirty && driver.Invoke("ServicesGeneralStop");
            bool prompt = invoked && driver.WaitForElement("ServicesStopDependentsText", TimeSpan.FromSeconds(10)) is not null;
            bool declined = prompt && driver.Invoke("DialogSecondary")
                && WaitUntil(
                    () => driver.WaitForElement("ServicesStopDependentsText", TimeSpan.FromMilliseconds(100)) is null,
                    TimeSpan.FromSeconds(5));
            IReadOnlyList<ServicesJournalCall> afterDecline = sandbox.JournalCalls();
            bool noWrites = !afterDecline.Any(call => call.Operation == "ControlService");
            bool sheetPreservedAfterDecline = driver.WaitForElement("ServicesGeneralServiceName") is not null
                && driver.WaitForElement("ServicesPropertySheetApply")?.IsEnabled == true;
            E2EResults.Record(
                "services.properties.general-stop-decline-preserves-sheet",
                opened && dirty && prompt && declined && noWrites && sheetPreservedAfterDecline,
                $"Open={opened}, dirty={dirty}, prompt={prompt}, declined={declined}, control writes={afterDecline.Count(call => call.Operation == "ControlService")}, sheet and Apply remain={sheetPreservedAfterDecline}.");

            bool invokedAgain = driver.Invoke("ServicesGeneralStop");
            bool promptAgain = invokedAgain && driver.WaitForElement("ServicesStopDependentsText", TimeSpan.FromSeconds(10)) is not null;
            bool accepted = promptAgain && driver.Invoke("DialogPrimary");
            bool progressCompleted = accepted && WaitUntil(
                () => driver.WaitForElement("ProgressTitle", TimeSpan.FromMilliseconds(100)) is null
                    && driver.WaitForElement("ServicesGeneralStatus", TimeSpan.FromMilliseconds(100))?.Name == "Stopped",
                TimeSpan.FromSeconds(15));
            bool stillOpenAndDirty = driver.WaitForElement("ServicesGeneralServiceName") is not null
                && driver.WaitForElement("ServicesPropertySheetApply")?.IsEnabled == true;
            IReadOnlyList<string> stopped = sandbox.JournalCalls()
                .Where(call => call.Operation == "ControlService")
                .Select(call => call.ServiceName ?? string.Empty)
                .ToArray();
            bool leafFirst = stopped.SequenceEqual([sandbox.ServiceNames[1], sandbox.ServiceNames[0]], StringComparer.Ordinal);
            E2EResults.Record(
                "services.properties.general-stop-accepted-dependent-order",
                progressCompleted && stillOpenAndDirty && leafFirst,
                $"Accepted={accepted}, progress completed={progressCompleted}, sheet and Apply remain={stillOpenAndDirty}, leaf-first={leafFirst}.");
        }

        string evidence = sandbox.PublishEvidence("properties-general-stop-dependents");
        E2EResults.Record(
            "services.properties.general-stop-evidence",
            Directory.Exists(evidence),
            $"Seed and fake SCM journal evidence: {evidence}.");
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Properties dependent Stop failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_OpensFromToolbarAndContextMenu()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-entry-routes",
            new ServicesFixture("Route Fixture"));

        using (ServicesRun run = ServicesRun.Open("properties-entry-routes", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool selected = run.SelectService("Route Fixture");
            bool toolbarEnabled = selected && run.ToolbarEnabled("Properties");
            bool toolbarInvoked = toolbarEnabled && run.InvokeToolbar("Properties");
            bool toolbarOpened = toolbarInvoked
                && driver.WaitForElement("ServicesGeneralServiceName", TimeSpan.FromSeconds(5)) is not null
                && driver.IsForegroundOwnedDialog();
            bool toolbarClosed = toolbarOpened
                && driver.Invoke("ServicesPropertySheetCancel")
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));

            bool contextInvoked = selected && OpenPropertiesFromContextMenu(run, driver, "Route Fixture");
            bool contextOpened = contextInvoked
                && driver.WaitForElement("ServicesGeneralServiceName", TimeSpan.FromSeconds(5)) is not null;
            bool contextClosed = contextOpened
                && driver.Invoke("ServicesPropertySheetCancel")
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "services.properties.entry-routes",
                toolbarOpened && toolbarClosed && contextOpened && contextClosed,
                $"Toolbar opened/closed={toolbarOpened}/{toolbarClosed}, context menu opened/closed={contextOpened}/{contextClosed}.");
        }

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Properties entry routes failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private static bool OpenProperties(ServicesRun run, EditingDriver driver, string serviceName)
    {
        EnsureDetailView(run, driver);
        if (!run.SelectService(serviceName))
        {
            throw new InvalidOperationException($"Could not select '{serviceName}' before the physical Properties double-click.");
        }

        AutomationElement? list = run.Session.Find(ServicesRun.ListId);
        AutomationElement? row = list?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
            .FirstOrDefault(item => string.Equals(item.Name, serviceName, StringComparison.Ordinal));
        if (row is null)
        {
            throw new InvalidOperationException($"The selected service row '{serviceName}' was not present in the Services list.");
        }

        System.Drawing.Rectangle? pointBounds = VisibleNameCellBounds(run, row);
        if (!pointBounds.HasValue || pointBounds.Value.Width < 8 || pointBounds.Value.Height < 6)
        {
            throw new InvalidOperationException(
                $"The selected service's Name cell had no visible click area. Row={row.BoundingRectangle}, " +
                $"list={run.Session.Find(ServicesRun.ListId)?.BoundingRectangle}, " +
                $"header={run.Session.Find("ConsoleListHeader_name")?.BoundingRectangle}.");
        }

        System.Drawing.Rectangle visibleBounds = pointBounds.Value;
        var point = new System.Drawing.Point(
            visibleBounds.Left + Math.Min(12, visibleBounds.Width / 2),
            visibleBounds.Top + visibleBounds.Height / 2);
        if (!run.Session.EnsureForeground(TimeSpan.FromSeconds(3)))
        {
            throw new InvalidOperationException("The Services window could not be brought to the foreground before the physical Properties double-click.");
        }

        Mouse.Click(point);
        if (!string.Equals(run.SelectedServiceName(), serviceName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"The physical Name-cell click did not keep '{serviceName}' selected.");
        }

        Mouse.DoubleClick(point);
        bool opened = driver.WaitForElement("ServicesGeneralServiceName", TimeSpan.FromSeconds(5)) is not null;
        if (!opened || !driver.IsForegroundOwnedDialog())
        {
            IntPtr foreground = Win32.GetForegroundWindow();
            throw new InvalidOperationException(
                $"The physical Properties double-click did not open an owned foreground sheet for '{serviceName}'. " +
                $"Dialog={opened}, foreground=0x{foreground.ToInt64():X}, owner={Win32.GetWindow(foreground, Win32.GvOwner)}, " +
                $"main=0x{run.Session.MainHwnd.ToInt64():X}.");
        }

        return true;
    }

    internal static bool OpenPropertiesFromContextMenu(ServicesRun run, EditingDriver driver, string serviceName)
    {
        EnsureDetailView(run, driver);
        if (!run.SelectService(serviceName))
        {
            throw new InvalidOperationException($"Could not select '{serviceName}' before opening its physical context menu.");
        }

        AutomationElement? row = run.Session.Find(ServicesRun.ListId)?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
            .FirstOrDefault(item => string.Equals(item.Name, serviceName, StringComparison.Ordinal));
        if (row is null)
        {
            throw new InvalidOperationException($"The selected service row '{serviceName}' was not present for the physical context menu.");
        }

        System.Drawing.Rectangle? pointBounds = VisibleNameCellBounds(run, row);
        if (!pointBounds.HasValue || pointBounds.Value.Width < 8 || pointBounds.Value.Height < 6)
        {
            throw new InvalidOperationException(
                $"The selected service's Name cell had no visible context-click area. Row={row.BoundingRectangle}, " +
                $"list={run.Session.Find(ServicesRun.ListId)?.BoundingRectangle}, " +
                $"header={run.Session.Find("ConsoleListHeader_name")?.BoundingRectangle}.");
        }

        System.Drawing.Rectangle visibleBounds = pointBounds.Value;
        var point = new System.Drawing.Point(
            visibleBounds.Left + Math.Min(12, visibleBounds.Width / 2),
            visibleBounds.Top + visibleBounds.Height / 2);
        if (!run.Session.EnsureForeground(TimeSpan.FromSeconds(3)))
        {
            throw new InvalidOperationException("The Services window could not be brought to the foreground before the physical context click.");
        }

        Mouse.RightClick(point);
        const string propertiesAutomationId = "ContextMenuCommand_62009";
        bool commandVisible = driver.WaitForElement(propertiesAutomationId, TimeSpan.FromSeconds(3)) is not null;
        if (!commandVisible || !driver.Invoke(propertiesAutomationId))
        {
            throw new InvalidOperationException("The physical Name-cell context click did not expose and invoke the Properties command.");
        }

        bool opened = driver.WaitForElement("ServicesGeneralServiceName", TimeSpan.FromSeconds(5)) is not null;
        if (!opened || !driver.IsForegroundOwnedDialog())
        {
            throw new InvalidOperationException("The context-menu Properties command did not open an owned foreground sheet.");
        }

        return true;
    }

    private static void EnsureDetailView(ServicesRun run, EditingDriver driver)
    {
        if (run.Session.Find("ConsoleListHeader_name") is not null)
        {
            return;
        }

        driver.OpenMenu(59004);
        if (driver.WaitForElement("MenuCommand_1007", TimeSpan.FromSeconds(3)) is null
            || !driver.Invoke("MenuCommand_1007")
            || !WaitUntil(() => run.Session.Find("ConsoleListHeader_name") is not null, TimeSpan.FromSeconds(3)))
        {
            throw new InvalidOperationException("Could not select the Detail view and verify its Name header before physical row input.");
        }
    }

    private static System.Drawing.Rectangle? VisibleNameCellBounds(ServicesRun run, AutomationElement row)
    {
        AutomationElement? list = run.Session.Find(ServicesRun.ListId);
        AutomationElement? nameHeader = run.Session.Find("ConsoleListHeader_name");
        if (list is null || nameHeader is null || !Win32.GetWindowRect(run.Session.MainHwnd, out Win32.NativeRect window))
        {
            return null;
        }

        System.Drawing.Rectangle bounds = System.Drawing.Rectangle.Intersect(row.BoundingRectangle, list.BoundingRectangle);
        bounds = System.Drawing.Rectangle.Intersect(
            bounds,
            System.Drawing.Rectangle.FromLTRB(window.Left, window.Top, window.Right, window.Bottom));
        bounds = System.Drawing.Rectangle.FromLTRB(
            Math.Max(bounds.Left, nameHeader.BoundingRectangle.Left),
            bounds.Top,
            Math.Min(bounds.Right, nameHeader.BoundingRectangle.Right),
            bounds.Bottom);
        return bounds.IsEmpty ? null : bounds;
    }

    private static bool Choose(EditingDriver driver, string automationId, string choice)
    {
        try
        {
            driver.WaitForElement(automationId)?.AsComboBox().Select(choice);
            return driver.WaitForElement(automationId)?.AsComboBox().SelectedItem?.Name == choice;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void WritePropertiesSeed(ServicesSandbox sandbox)
    {
        object[] services = sandbox.ServiceNames.Select((name, index) => (object)new
        {
            name,
            displayName = index == 0 ? "Property Fixture" : "Unused Property Fixture",
            description = "Description for Properties E2E",
            state = "Stopped",
            accepts = new[] { "Stop", "PauseContinue" },
            startMode = "Manual",
            delayed = false,
            account = "NT AUTHORITY\\LocalService",
            binaryPath = "fixture-property-service.exe",
            interactWithDesktop = false,
            dependsOn = Array.Empty<string>(),
        }).ToArray();
        File.WriteAllText(sandbox.SeedPath, JsonSerializer.Serialize(new { services }));
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        do
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(100);
        }
        while (DateTime.UtcNow < deadline);

        return condition();
    }
}
