using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Bwc.E2E.Services.ServicesPropertiesTests;

namespace Bwc.E2E.Services;

/// <summary>What Properties offers for a service that cannot be read or changed, or has an odd start mode.</summary>
[TestClass]
public sealed class ServicesGeneralTests
{
    private static readonly string[] LogOnEditors =
    [
        "ServicesLogOnLocalSystem",
        "ServicesLogOnThisAccount",
        "ServicesLogOnInteractDesktop",
        "ServicesLogOnAccount",
        "ServicesLogOnBrowse",
        "ServicesLogOnPassword",
        "ServicesLogOnConfirmPassword",
    ];

    private static readonly string[] RecoveryEditors =
    [
        "ServicesRecoveryFirstAction",
        "ServicesRecoverySecondAction",
        "ServicesRecoverySubsequentAction",
        "ServicesRecoveryResetPeriod.Text",
        "ServicesRecoveryRestartDelay.Text",
        "ServicesRecoveryRunOnNonCrash",
        "ServicesRecoveryComputerOptions",
        "ServicesRecoveryProgram",
        "ServicesRecoveryBrowse",
        "ServicesRecoveryParameters",
        "ServicesRecoveryAppendFailureCount",
    ];

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_ManualServiceWithTheDelayedFlagCanBeChanged()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-manual-delayed",
            new ServicesFixture("Delayed Manual") { StartMode = "Manual", DelayedStart = true });
        using (ServicesRun run = ServicesRun.Open("properties-manual-delayed", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = OpenPropertiesFromSelectedFakeRow(run, driver, "Delayed Manual");
            AutomationElement? box = driver.WaitForElement("ServicesGeneralStartupType");
            string shown = box?.AsComboBox().SelectedItem?.Name ?? string.Empty;
            bool clean = driver.WaitForElement("ServicesPropertySheetApply")?.IsEnabled == false;
            E2EResults.Record(
                "services.properties.manual-delayed-shown-as-manual",
                opened && shown == "Manual" && box?.IsEnabled == true && clean,
                $"The box shows the start mode and can be changed; shown='{shown}', enabled={box?.IsEnabled}, Apply off={clean}.");

            bool applied = Choose(driver, "ServicesGeneralStartupType", "Disabled")
                && driver.Invoke("ServicesPropertySheetApply")
                && WaitUntil(
                    () => sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig") == 1
                        && driver.WaitForElement("ServicesPropertySheetApply", TimeSpan.FromMilliseconds(100))?.IsEnabled == false,
                    TimeSpan.FromSeconds(5));
            bool closed = driver.Invoke("ServicesPropertySheetCancel") && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            bool listed = run.WaitForCell("Delayed Manual", 3, "Disabled", TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "services.properties.manual-delayed-changed",
                applied && closed && listed,
                $"Disabled is written once and shown in the list; applied={applied}, startup='{run.CellTextFor("Delayed Manual", 3)}'.");
        }

        Finish(sandbox, checkStart, "properties-manual-delayed");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_UnreadableConfigurationDisablesStart()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-unreadable",
            new ServicesFixture("Unreadable") { ConfigurationReadError = 5 });
        using (ServicesRun run = ServicesRun.Open("properties-unreadable", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = OpenPropertiesFromSelectedFakeRow(run, driver, "Unreadable");
            string status = driver.TextOf("ServicesGeneralStatus");
            bool startOff = driver.WaitForElement("ServicesGeneralStart")?.IsEnabled == false;
            bool rootStartOff = !run.ToolbarEnabled("ServicesStart");
            E2EResults.Record(
                "services.properties.unreadable-configuration-start-disabled",
                opened && status == "Stopped" && startOff && rootStartOff,
                $"Start is off on General and on the toolbar when the configuration is unknown; status='{status}', General/toolbar off={startOff}/{rootStartOff}.");
            bool closed = driver.Invoke("ServicesPropertySheetCancel") && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            E2EResults.Record("services.properties.unreadable-closed", closed, $"The sheet closes; closed={closed}.");
        }

        Finish(sandbox, checkStart, "properties-unreadable");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_WithoutTheRightToChangeTheEditorsAreDisabled()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-change-denied",
            new ServicesFixture("Locked Running") { State = "Running", Accepts = ["Stop"], ChangeDenied = true, Account = "LocalSystem" },
            new ServicesFixture("Locked Stopped") { ChangeDenied = true });
        using (ServicesRun run = ServicesRun.Open("properties-change-denied", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = OpenPropertiesFromSelectedFakeRow(run, driver, "Locked Running");
            string[] general = EnabledOf(driver, "ServicesGeneralStartupType", "ServicesGeneralStartParameters");
            bool stopOn = driver.WaitForElement("ServicesGeneralStop")?.IsEnabled == true;
            string startup = driver.WaitForElement("ServicesGeneralStartupType")?.AsComboBox().SelectedItem?.Name ?? string.Empty;
            bool logOnPage = opened && SelectPropertyPage(driver, 1);
            string[] logOn = EnabledOf(driver, LogOnEditors);
            bool recoveryPage = logOnPage && SelectPropertyPage(driver, 2);
            string[] recovery = EnabledOf(driver, RecoveryEditors);
            E2EResults.Record(
                "services.properties.change-denied-editors-disabled",
                opened && recoveryPage && general.Length == 0 && logOn.Length == 0 && recovery.Length == 0,
                $"No editor can be used without the right to change the service; still enabled: General=[{string.Join(",", general)}], Log On=[{string.Join(",", logOn)}], Recovery=[{string.Join(",", recovery)}].");
            E2EResults.Record(
                "services.properties.change-denied-values-readable",
                stopOn && startup == "Manual",
                $"The values stay readable and Stop follows the state; startup='{startup}', Stop on={stopOn}.");
            bool closed = driver.Invoke("ServicesPropertySheetCancel") && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));

            bool stoppedOpened = closed && OpenPropertiesFromSelectedFakeRow(run, driver, "Locked Stopped");
            bool startOn = driver.WaitForElement("ServicesGeneralStart")?.IsEnabled == true;
            bool parametersOn = driver.WaitForElement("ServicesGeneralStartParameters")?.IsEnabled == true;
            bool started = stoppedOpened && startOn && driver.Invoke("ServicesGeneralStart")
                && WaitUntil(() => driver.TextOf("ServicesGeneralStatus") == "Running", TimeSpan.FromSeconds(10));
            bool parametersOff = started && WaitUntil(
                () => driver.WaitForElement("ServicesGeneralStartParameters", TimeSpan.FromMilliseconds(100))?.IsEnabled == false,
                TimeSpan.FromSeconds(3));
            E2EResults.Record(
                "services.properties.change-denied-start-still-works",
                started && parametersOn && parametersOff,
                $"Start and its parameters can be used while the service is stopped; Start/parameters on={startOn}/{parametersOn}, started={started}, parameters off after it={parametersOff}.");
            bool closedAgain = driver.Invoke("ServicesPropertySheetCancel") && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            E2EResults.Record("services.properties.change-denied-closed", closedAgain, $"The sheet closes; closed={closedAgain}.");
        }

        bool noChange = !sandbox.JournalOperations().Any(operation => operation is "ChangeServiceConfig" or "ChangeServiceFailureActions");
        E2EResults.Record("services.properties.change-denied-no-write", noChange, "No configuration write was sent.");
        Finish(sandbox, checkStart, "properties-change-denied");
    }

    private static string[] EnabledOf(EditingDriver driver, params string[] automationIds) =>
        automationIds.Where(id => driver.WaitForElement(id, TimeSpan.FromSeconds(2))?.IsEnabled != false).ToArray();

    private static void Finish(ServicesSandbox sandbox, int checkStart, string scenario)
    {
        string evidence = sandbox.PublishEvidence(scenario);
        E2EResults.Record($"services.{scenario}-evidence", Directory.Exists(evidence), $"Seed and journal evidence: {evidence}.");
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services General checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
