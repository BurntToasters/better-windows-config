using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Bwc.E2E.Services.ServicesPropertiesTests;

namespace Bwc.E2E.Services;

/// <summary>Passwords, stored account names and the logon right on the Log On page.</summary>
[TestClass]
public sealed class ServicesLogOnTests
{
    private const string Password = "ServicesLogOnPassword";
    private const string Confirmation = "ServicesLogOnConfirmPassword";
    private const string Account = "ServicesLogOnAccount";
    private const string ErrorText = "ServicesPropertiesErrorText";
    private const string Secret = "e2e-logon-secret-20";

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_LogOnRefusesASecondApplyAfterAMismatch()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        const string known = ".\\bwc-e2e-known";
        const string unknown = ".\\bwc-e2e-nobody";
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-logon-second-apply",
            new ServicesFixture("Password Fixture") { Account = known, UnknownAccounts = [unknown] });
        using (ServicesRun run = ServicesRun.Open("properties-logon-second-apply", sandbox, accountPickerMode: "unavailable"))
        using (var driver = new EditingDriver(run.Session))
        {
            bool page = OpenPropertiesFromSelectedFakeRow(run, driver, "Password Fixture") && SelectPropertyPage(driver, 1);
            bool typed = page && TypePassword(driver, Password, Secret, out _);
            string mismatch = typed ? ApplyAndReadError(driver) : string.Empty;
            string second = mismatch.Length > 0 ? ApplyAndReadError(driver) : string.Empty;
            int writes = ConfigurationWrites(sandbox);
            E2EResults.Record(
                "services.properties.logon-second-apply-after-mismatch-refused",
                mismatch.Length > 0 && second.Contains("password", StringComparison.OrdinalIgnoreCase) && writes == 0,
                $"The second Apply with the emptied boxes tells that the password is not saved; first='{mismatch}', second='{second}', writes={writes}.");

            bool retyped = page && TypePassword(driver, Password, Secret, out _) && TypePassword(driver, Confirmation, Secret, out _);
            bool saved = retyped && driver.Invoke("ServicesPropertySheetApply") && WaitForWrites(sandbox, driver, 1);
            E2EResults.Record(
                "services.properties.logon-retyped-password-saved",
                saved,
                $"A password that is typed again is written once; retyped={retyped}, writes={ConfigurationWrites(sandbox)}.");

            bool unknownTyped = saved && driver.SetText(Account, unknown)
                && TypePassword(driver, Password, Secret, out _) && TypePassword(driver, Confirmation, Secret, out _);
            string refused = unknownTyped ? ApplyAndReadError(driver) : string.Empty;
            bool corrected = refused.Contains("1057", StringComparison.Ordinal) && driver.SetText(Account, ".\\bwc-e2e-other");
            int writesAfterRefusal = ConfigurationWrites(sandbox);
            string afterCorrection = corrected ? ApplyAndReadError(driver) : string.Empty;
            E2EResults.Record(
                "services.properties.logon-second-apply-after-error-refused",
                corrected && afterCorrection.Contains("password", StringComparison.OrdinalIgnoreCase)
                    && ConfigurationWrites(sandbox) == writesAfterRefusal,
                $"After a refused account the emptied password is not dropped; error='{refused}', next='{afterCorrection}', writes before/after={writesAfterRefusal}/{ConfigurationWrites(sandbox)}.");
            bool closed = driver.Invoke("ServicesPropertySheetCancel") && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            string journal = File.ReadAllText(sandbox.JournalPath);
            E2EResults.Record(
                "services.properties.logon-second-apply-closed",
                closed && !journal.Contains(Secret, StringComparison.Ordinal),
                $"The sheet closes and the journal holds no password; closed={closed}.");
        }

        Finish(sandbox, checkStart, "properties-logon-second-apply");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_LogOnGrantsTheRightOnlyToAccountsThatNeedIt()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-logon-right",
            new ServicesFixture("Right Fixture") { GrantLogonRight = true });
        using (ServicesRun run = ServicesRun.Open("properties-logon-right", sandbox, accountPickerMode: "unavailable"))
        using (var driver = new EditingDriver(run.Session))
        {
            bool page = OpenPropertiesFromSelectedFakeRow(run, driver, "Right Fixture") && SelectPropertyPage(driver, 1);
            bool system = page && driver.SetText(Account, "NT AUTHORITY\\SYSTEM") && driver.Invoke("ServicesPropertySheetApply");
            bool systemRestart = system && WaitForOwnedForegroundMessage(driver, "ServicesLogOnRestartText", TimeSpan.FromSeconds(5))
                && DismissNestedMessage(driver, "ServicesLogOnRestartText");
            bool systemDone = systemRestart && WaitForWrites(sandbox, driver, 1);
            E2EResults.Record(
                "services.properties.logon-built-in-account-needs-no-right",
                systemDone && Grants(sandbox) == 0,
                $"Another spelling of Local System gets no logon right; saved={systemDone}, grants={Grants(sandbox)}.");

            bool local = systemDone
                && SelectRadio(driver, "ServicesLogOnThisAccount")
                && driver.SetText(Account, Environment.MachineName + "\\bwc-e2e-account")
                && driver.Invoke("ServicesPropertySheetApply");
            bool localRestart = local && WaitForOwnedForegroundMessage(driver, "ServicesLogOnRestartText", TimeSpan.FromSeconds(5));
            string restartEvidence = string.Empty;
            bool granted = localRestart
                && DismissNestedMessage(driver, "ServicesLogOnRestartText", out restartEvidence, nextAutomationId: "ServicesLogOnRightSuccessText")
                && DismissNestedMessage(driver, "ServicesLogOnRightSuccessText");
            bool localDone = granted && WaitForWrites(sandbox, driver, 2);
            string shown = driver.TextOf(Account);
            E2EResults.Record(
                "services.properties.logon-account-of-this-computer",
                localDone && Grants(sandbox) == 1 && shown == ".\\bwc-e2e-account",
                $"An account of this computer gets the right, and the page shows the name that Windows stores; grants={Grants(sandbox)}, shown='{shown.Replace(Environment.MachineName, "COMPUTER", StringComparison.OrdinalIgnoreCase)}'; {restartEvidence}.");
            bool closed = driver.Invoke("ServicesPropertySheetCancel") && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            E2EResults.Record("services.properties.logon-right-closed", closed, $"The sheet closes; closed={closed}.");
        }

        Finish(sandbox, checkStart, "properties-logon-right");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_PartialUpdateShowsStoredValuesAndKeepsOtherEdits()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "properties-partial",
            new ServicesFixture("Partial Fixture") { PartialUpdateError = 5 });
        using (ServicesRun run = ServicesRun.Open("properties-partial", sandbox, accountPickerMode: "unavailable"))
        using (var driver = new EditingDriver(run.Session))
        {
            bool page = OpenPropertiesFromSelectedFakeRow(run, driver, "Partial Fixture") && SelectPropertyPage(driver, 2);
            bool recoveryEdited = page && driver.SetText("ServicesRecoveryResetPeriod.Text", "7");
            bool accountEdited = recoveryEdited && SelectPropertyPage(driver, 1)
                && driver.SetText(Account, "NT AUTHORITY\\NetworkService");
            string message = accountEdited ? ApplyAndReadError(driver) : string.Empty;
            string account = driver.TextOf(Account);
            E2EResults.Record(
                "services.properties.partial-update-message",
                message.Contains("Some of the changes were saved", StringComparison.Ordinal)
                    && message.Contains("Error 5:", StringComparison.Ordinal)
                    && account == "NT AUTHORITY\\NetworkService",
                $"The message tells that a part is saved and the page shows the stored account; account='{account}', message='{message}'.");

            bool recoveryPage = SelectPropertyPage(driver, 2);
            string period = driver.TextOf("ServicesRecoveryResetPeriod.Text");
            bool dirty = driver.WaitForElement("ServicesPropertySheetApply")?.IsEnabled == true;
            E2EResults.Record(
                "services.properties.partial-update-keeps-other-page",
                recoveryPage && period == "7" && dirty,
                $"The edit on Recovery is still there and can be applied; days='{period}', Apply enabled={dirty}.");
            bool closed = driver.Invoke("ServicesPropertySheetCancel") && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            E2EResults.Record("services.properties.partial-update-closed", closed, $"The sheet closes; closed={closed}.");
        }

        Finish(sandbox, checkStart, "properties-partial");
    }

    private static string ApplyAndReadError(EditingDriver driver)
    {
        if (!driver.Invoke("ServicesPropertySheetApply")
            || !WaitForOwnedForegroundMessage(driver, ErrorText, TimeSpan.FromSeconds(5)))
        {
            return string.Empty;
        }

        string text = driver.FindElementInWindow(Win32.RootWindowOf(Win32.GetForegroundWindow()), ErrorText)?.Name ?? string.Empty;
        bool ready = DismissNestedMessage(driver, ErrorText)
            && WaitUntil(
                () => driver.WaitForElement("ServicesPropertySheetCancel", TimeSpan.FromMilliseconds(100))?.IsEnabled == true
                    && driver.IsForegroundOwnedDialog(),
                TimeSpan.FromSeconds(5));
        return ready ? text : "(the message did not close) " + text;
    }

    private static bool WaitForWrites(ServicesSandbox sandbox, EditingDriver driver, int count) => WaitUntil(
        () => ConfigurationWrites(sandbox) == count
            && driver.WaitForElement("ServicesPropertySheetApply", TimeSpan.FromMilliseconds(100))?.IsEnabled == false
            && driver.WaitForElement("ServicesPropertySheetCancel", TimeSpan.FromMilliseconds(100))?.IsEnabled == true,
        TimeSpan.FromSeconds(10));

    private static int ConfigurationWrites(ServicesSandbox sandbox) =>
        sandbox.JournalOperations().Count(operation => operation == "ChangeServiceConfig");

    private static int Grants(ServicesSandbox sandbox) =>
        sandbox.JournalOperations().Count(operation => operation == "GrantLogonRight");

    private static void Finish(ServicesSandbox sandbox, int checkStart, string scenario)
    {
        string evidence = sandbox.PublishEvidence(scenario);
        E2EResults.Record($"services.{scenario}-evidence", Directory.Exists(evidence), $"Credential-free fake SCM evidence: {evidence}.");
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services Log On checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
