using System.Text.Json;
using Bwc.E2E.Dialogs;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Bwc.E2E.Services.ServicesPropertiesTests;

namespace Bwc.E2E.Services;

/// <summary>Recovery of a service with more than the three actions that the page has boxes for.</summary>
[TestClass]
public sealed class ServicesRecoveryTests
{
    private const string FirstAction = "ServicesRecoveryFirstAction";
    private const string SecondAction = "ServicesRecoverySecondAction";
    private const string SubsequentAction = "ServicesRecoverySubsequentAction";
    private const string SeveralActions = "Several different actions";
    private const string NoAction = "Take No Action";

    /// <summary>Restart at the first, second, fourth and fifth failure, nothing at the third and from the sixth on.</summary>
    private static ServicesFixture SixActions(string name) => new(name)
    {
        Recovery = new ServicesRecoveryFixture(
            ("RestartService", 60_000),
            ("RestartService", 60_000),
            ("None", 0),
            ("RestartService", 45_321),
            ("RestartService", 90_654),
            ("None", 0))
        {
            ResetPeriodMs = 86_400_000,
        },
    };

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_RecoveryShowsAndKeepsTheActionsAfterTheThird()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create("properties-recovery-six-kept", SixActions("Six Actions"));
        using (ServicesRun run = ServicesRun.Open("properties-recovery-six-kept", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool page = OpenPropertiesFromSelectedFakeRow(run, driver, "Six Actions") && SelectPropertyPage(driver, 2);
            string box = SelectedText(driver, SubsequentAction);
            string note = driver.TextOf("ServicesRecoveryStatus");
            string list = driver.WaitForElement(SubsequentAction)?.Properties.HelpText.ValueOrDefault ?? string.Empty;
            bool listNamesEach = list.Contains("Failure 3: Take No Action", StringComparison.Ordinal)
                && list.Contains("Failure 4: Restart the Service", StringComparison.Ordinal)
                && list.Contains("Failure 5: Restart the Service", StringComparison.Ordinal)
                && list.Contains("Failure 6 and later: Take No Action", StringComparison.Ordinal);
            _ = E2EResults.CaptureScreenshot("services.properties.recovery-six-actions", run.Session);
            E2EResults.Record(
                "services.properties.recovery-later-actions-shown",
                page && box == SeveralActions && note.Contains("3 to 6", StringComparison.Ordinal) && listNamesEach,
                $"The page tells that the later failures have different actions; box='{box}', note='{note}', list='{list}'.");

            bool firstChanged = page && Choose(driver, FirstAction, NoAction);
            bool firstApplied = firstChanged && ApplyRecovery(sandbox, driver, expectedWrites: 1);
            (string Kind, long Delay)[] afterFirst = LastWrittenActions(sandbox);
            E2EResults.Record(
                "services.properties.recovery-first-change-keeps-later-actions",
                firstApplied && afterFirst.SequenceEqual(
                [
                    ("None", 0L),
                    ("RestartService", 60_000L),
                    ("None", 0L),
                    ("RestartService", 45_321L),
                    ("RestartService", 90_654L),
                    ("None", 0L),
                ]) && SelectedText(driver, SubsequentAction) == SeveralActions,
                $"A new first action keeps the actions from the third on; written=[{Join(afterFirst)}], box='{SelectedText(driver, SubsequentAction)}'.");

            bool delayChanged = firstApplied && driver.SetText("ServicesRecoveryRestartDelay.Text", "5");
            bool delayApplied = delayChanged && ApplyRecovery(sandbox, driver, expectedWrites: 2);
            (string Kind, long Delay)[] afterDelay = LastWrittenActions(sandbox);
            E2EResults.Record(
                "services.properties.recovery-delay-goes-to-every-restart",
                delayApplied && afterDelay.SequenceEqual(
                [
                    ("None", 0L),
                    ("RestartService", 300_000L),
                    ("None", 0L),
                    ("RestartService", 300_000L),
                    ("RestartService", 300_000L),
                    ("None", 0L),
                ]),
                $"The one delay of the page goes to every restart action; written=[{Join(afterDelay)}].");
            bool closed = driver.Invoke("ServicesPropertySheetCancel") && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            E2EResults.Record("services.properties.recovery-six-closed", closed, $"The sheet closes; closed={closed}.");
        }

        Finish(sandbox, checkStart, "properties-recovery-six-kept");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_RecoveryTakeNoActionTurnsOffEveryStoredAction()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create("properties-recovery-six-off", SixActions("Six Actions Off"));
        using (ServicesRun run = ServicesRun.Open("properties-recovery-six-off", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool page = OpenPropertiesFromSelectedFakeRow(run, driver, "Six Actions Off") && SelectPropertyPage(driver, 2);
            bool chosen = page
                && Choose(driver, FirstAction, NoAction)
                && Choose(driver, SecondAction, NoAction)
                && Choose(driver, SubsequentAction, NoAction);
            bool program = chosen
                && driver.SetText("ServicesRecoveryProgram", "\"C:\\Program Files\\Fixture\\run.exe\" /quiet");
            bool applied = program && ApplyRecovery(sandbox, driver, expectedWrites: 1);
            (string Kind, long Delay)[] written = LastWrittenActions(sandbox);
            string note = driver.TextOf("ServicesRecoveryStatus");
            bool severalGone = driver.WaitForElement(SubsequentAction)?.AsComboBox().Items
                .All(item => item.Name != SeveralActions) == true;
            E2EResults.Record(
                "services.properties.recovery-no-action-means-no-action",
                applied && written.SequenceEqual([("None", 0L), ("None", 0L), ("None", 0L)]),
                $"Take No Action in all three boxes leaves no stored restart; chosen={chosen}, written=[{Join(written)}].");
            E2EResults.Record(
                "services.properties.recovery-note-gone",
                applied && severalGone && note.Length == 0 && SelectedText(driver, SubsequentAction) == NoAction,
                $"After Apply the page has no note and no entry for several actions; note='{note}', entry gone={severalGone}.");
            bool closed = driver.Invoke("ServicesPropertySheetCancel") && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));

            bool reopened = closed && OpenPropertiesFromSelectedFakeRow(run, driver, "Six Actions Off") && SelectPropertyPage(driver, 2);
            string programText = driver.TextOf("ServicesRecoveryProgram");
            string parametersText = driver.TextOf("ServicesRecoveryParameters");
            E2EResults.Record(
                "services.properties.recovery-quoted-program-kept",
                reopened && programText == "C:\\Program Files\\Fixture\\run.exe" && parametersText == "/quiet",
                $"A quoted program with arguments is stored as it was typed; program='{programText}', parameters='{parametersText}'.");

            // Alt+R presses the button through its automation peer, so its Click handler has to run.
            bool keySent = reopened && driver.IsForegroundOwnedDialog() && ClassicDialogTests.SendAltLetter('R');
            bool optionsShown = keySent && driver.WaitForElement("ServicesRecoveryComputerDelay", TimeSpan.FromSeconds(5)) is not null;
            E2EResults.Record(
                "services.properties.recovery-access-key-opens-options",
                optionsShown,
                $"Alt+R opens Restart Computer Options; key sent={keySent}, shown={optionsShown}.");
            bool optionsClosed = optionsShown && driver.Invoke("DialogSecondary") && WaitUntil(
                () => driver.WaitForElement("ServicesRecoveryComputerDelay", TimeSpan.FromMilliseconds(100)) is null
                    && driver.WaitForElement("ServicesPropertySheetCancel", TimeSpan.FromMilliseconds(100))?.IsEnabled == true,
                TimeSpan.FromSeconds(5));
            bool closedAgain = optionsClosed && driver.Invoke("ServicesPropertySheetCancel") && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "services.properties.recovery-off-closed",
                optionsClosed && closedAgain,
                $"The options and the sheet close; {optionsClosed}/{closedAgain}.");
        }

        Finish(sandbox, checkStart, "properties-recovery-six-off");
    }

    private static string SelectedText(EditingDriver driver, string automationId) =>
        driver.WaitForElement(automationId)?.AsComboBox().SelectedItem?.Name ?? string.Empty;

    private static bool ApplyRecovery(ServicesSandbox sandbox, EditingDriver driver, int expectedWrites) =>
        driver.Invoke("ServicesPropertySheetApply")
        && WaitUntil(
            () => sandbox.JournalOperations().Count(operation => operation == "ChangeServiceFailureActions") == expectedWrites
                && driver.WaitForElement("ServicesPropertySheetApply", TimeSpan.FromMilliseconds(100))?.IsEnabled == false
                && driver.WaitForElement("ServicesPropertySheetCancel", TimeSpan.FromMilliseconds(100))?.IsEnabled == true,
            TimeSpan.FromSeconds(10));

    private static (string Kind, long Delay)[] LastWrittenActions(ServicesSandbox sandbox)
    {
        string? line = File.ReadAllLines(sandbox.JournalPath)
            .LastOrDefault(entry => entry.Contains("\"ChangeServiceFailureActions\"", StringComparison.Ordinal));
        if (line is null)
        {
            return [];
        }

        using JsonDocument entry = JsonDocument.Parse(line);
        return entry.RootElement.GetProperty("recoveryProjection").GetProperty("actions").EnumerateArray()
            .Select(action => (action.GetProperty("kind").GetString() ?? string.Empty, action.GetProperty("delayMilliseconds").GetInt64()))
            .ToArray();
    }

    private static string Join((string Kind, long Delay)[] actions) =>
        string.Join(", ", actions.Select(action => $"{action.Kind}:{action.Delay}"));

    private static void Finish(ServicesSandbox sandbox, int checkStart, string scenario)
    {
        string evidence = sandbox.PublishEvidence(scenario);
        E2EResults.Record($"services.{scenario}-evidence", Directory.Exists(evidence), $"Seed and journal evidence: {evidence}.");
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Recovery checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
