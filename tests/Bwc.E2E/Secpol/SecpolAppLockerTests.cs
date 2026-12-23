using System.Xml.Linq;
using Bwc.E2E.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>AppLocker local-policy XML UI and isolated authoring checks.</summary>
[TestClass]
public sealed class SecpolAppLockerTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(8);

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAppLocker_SandboxCollectionRowsKeepConfiguredAndEffectiveDistinct()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-applocker-collection-read");
        SecpolAppLockerFixture.FixturePaths fixture = SecpolAppLockerFixture.Create(dataRoot);

        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: fixture.Environment))
        {
            bool opened = run.OpenAppLockerCollection("Executable Rules");
            string[] rows = run.ListRows().ToArray();
            E2EResults.Record(
                "secpol.applocker.collection.rules-and-mode",
                opened && rows.SequenceEqual(
                    ["Enforcement mode", "Publisher sample", "Path sample", "Hash sample"],
                    StringComparer.Ordinal),
                $"Opened={opened}; rows=[{string.Join(" | ", rows)}].");
            E2EResults.Record(
                "secpol.applocker.local-effective-distinct",
                opened && run.ListCellValue("Enforcement mode", 1) == "Not configured" &&
                    run.ListCellValue("Enforcement mode", 2) == "Audit only",
                $"Configured='{run.ListCellValue("Enforcement mode", 1)}'; effective='{run.ListCellValue("Enforcement mode", 2)}'.");
            E2EResults.Record(
                "secpol.applocker.rule-identity-column",
                opened && run.HeaderNames().Contains("Policy", StringComparer.Ordinal) &&
                    run.HeaderNames().Contains("Local GPO override", StringComparer.Ordinal) &&
                    run.HeaderNames().Contains("Effective", StringComparer.Ordinal),
                $"Headers=[{string.Join(" | ", run.HeaderNames())}].");
        }

        AssertNoFailuresSince(checkStart, "AppLocker sandbox list failed to preserve local/effective distinction.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAppLocker_EditCreateDeleteAndEnforcementPreserveOtherXmlAndNativeDecisions()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-applocker-edit-roundtrip");
        SecpolAppLockerFixture.FixturePaths fixture = SecpolAppLockerFixture.Create(dataRoot);

        bool appliedMode = false;
        bool editedRule = false;
        bool createdRule = false;
        bool removedRule = false;
        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: fixture.Environment))
        {
            bool opened = run.OpenAppLockerCollection("Executable Rules");
            bool modeProperties = opened && run.SelectPolicyRow("Enforcement mode") && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyEnumValue", WaitTimeout);
            bool modeChoiceSet = modeProperties && run.SetDialogEnum("SecpolPropertyEnumValue", "Audit only");
            string selectedMode = run.DialogSelectedItem("SecpolPropertyEnumValue");
            bool stagedMode = modeChoiceSet && selectedMode == "Audit only";
            appliedMode = stagedMode && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", WaitTimeout)
                && run.DialogValue("SecpolPropertyConfiguredValue").Contains("Audit only", StringComparison.OrdinalIgnoreCase);
            E2EResults.Record(
                "secpol.applocker.collection-enforcement-save-readback",
                appliedMode,
                $"Mode staged={stagedMode}; selected='{selectedMode}'; status='{run.DialogStatus}', configured='{run.DialogValue("SecpolPropertyConfiguredValue")}'.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
            _ = run.WaitForDialogGone("SecpolPropertyStatus", WaitTimeout);

            bool ruleProperties = run.SelectPolicyRow("Path sample") && run.ClickProperties()
                && run.WaitForDialog("SecpolAppLockerRuleProperties", WaitTimeout);
            bool stagedRule = ruleProperties && run.SetDialogValue("SecpolAppLockerRuleName", "E2E path sample edited")
                && run.SetDialogValue("SecpolAppLockerRuleDescription", "edited in isolated sandbox")
                && run.WaitForAppLockerText("SecpolAppLockerRuleName", "E2E path sample edited", WaitTimeout);
            editedRule = stagedRule && run.ClickDialogButton("SecpolAppLockerApply")
                && run.WaitForAppLockerDialogStatus("Applied and verified", WaitTimeout)
                && run.WaitForDialog("SecpolAppLockerRuleProperties", WaitTimeout);
            E2EResults.Record(
                "secpol.applocker.rule-edit-readback",
                editedRule,
                $"Rule edit staged={stagedRule}; status='{run.AppLockerDialogStatus}'.");
            _ = run.ClickDialogButton("SecpolAppLockerCancel");
            _ = run.WaitForDialogGone("SecpolAppLockerRuleProperties", WaitTimeout);

            bool newRule = run.ClickAppLockerNewRule() && run.WaitForDialog("SecpolAppLockerRuleProperties", WaitTimeout);
            bool stagedNewRule = newRule && run.SetDialogValue("SecpolAppLockerRuleName", "E2E created path rule")
                && run.SetDialogValue("SecpolAppLockerRuleSid", "S-1-5-32-545")
                && run.SetDialogEnum("SecpolAppLockerRuleAction", "Allow")
                && run.SetDialogEnum("SecpolAppLockerRuleConditionKind", "Path")
                && run.SetDialogValue("SecpolAppLockerRuleConditionValue", "%SYSTEM32%\\NOTEPAD.EXE");
            createdRule = stagedNewRule && run.ClickDialogButton("SecpolAppLockerApply")
                && run.WaitForAppLockerDialogStatus("Applied and verified", WaitTimeout)
                && run.WaitForRowsContaining("E2E created path rule", WaitTimeout);
            E2EResults.Record(
                "secpol.applocker.rule-create-readback",
                createdRule,
                $"Rule create staged={stagedNewRule}; status='{run.AppLockerDialogStatus}'.");
            _ = run.ClickDialogButton("SecpolAppLockerCancel");
            _ = run.WaitForDialogGone("SecpolAppLockerRuleProperties", WaitTimeout);

            bool deleteProperties = run.SelectPolicyRow("E2E path sample edited") && run.ClickProperties()
                && run.WaitForDialog("SecpolAppLockerRuleProperties", WaitTimeout);
            bool removePromptShown = deleteProperties && run.ClickDialogButton("SecpolAppLockerRemoveRule");
            bool confirmationReady = removePromptShown && run.WaitForDialogControlVisibleAndEnabled("SecpolAppLockerConfirmRemove", WaitTimeout);
            removedRule = confirmationReady && run.ClickDialogButton("SecpolAppLockerConfirmRemove")
                && run.WaitForAppLockerDialogStatus("Applied and verified", WaitTimeout)
                && run.WaitForRowsContaining("E2E created path rule", WaitTimeout);
            E2EResults.Record(
                "secpol.applocker.rule-remove-sparse-readback",
                removedRule,
                $"Rule remove opened={deleteProperties}; prompt shown={removePromptShown}; confirmation visible+enabled={confirmationReady}; status='{run.AppLockerDialogStatus}'.");
            _ = run.ClickDialogButton("SecpolAppLockerCancel");
        }

        string persistedXml = File.ReadAllText(fixture.PolicyXmlPath);
        bool deletedTargetAbsent = !persistedXml.Contains("07fdf663-6a54-438f-bb55-f0e61e9c83af", StringComparison.Ordinal) &&
            !persistedXml.Contains("E2E path sample edited", StringComparison.Ordinal);
        bool siblingsRetained = persistedXml.Contains("Publisher sample", StringComparison.Ordinal) &&
            persistedXml.Contains("Hash sample", StringComparison.Ordinal) &&
            persistedXml.Contains("Unshown DLL rule", StringComparison.Ordinal) &&
            persistedXml.Contains("E2E created path rule", StringComparison.Ordinal) &&
            persistedXml.Contains("Type=\"Msi\" EnforcementMode=\"AuditOnly\"", StringComparison.Ordinal);
        E2EResults.Record(
            "secpol.applocker.rule-delete-independent-xml-absence",
            removedRule && deletedTargetAbsent,
            $"Target GUID present={persistedXml.Contains("07fdf663-6a54-438f-bb55-f0e61e9c83af", StringComparison.Ordinal)}; target name present={persistedXml.Contains("E2E path sample edited", StringComparison.Ordinal)}.");
        E2EResults.Record(
            "secpol.applocker.rule-delete-preserves-xml-siblings",
            removedRule && siblingsRetained,
            $"Publisher/hash/DLL/created-rule/MSI data retained={siblingsRetained}.");
        bool sparsePreservation = appliedMode && editedRule && createdRule && removedRule &&
            deletedTargetAbsent && siblingsRetained;
        E2EResults.Record(
            "secpol.applocker.xml-sparse-preservation",
            sparsePreservation,
            $"Policy preserves publisher/hash/DLL/MSI data after sparse edit/remove: {sparsePreservation}.");

        (bool nativeDecisions, string details) = SecpolAppLockerFixture.CheckNativeDecisions(fixture.OracleRoot);
        E2EResults.Record("secpol.applocker.native-xml-policy-decisions", nativeDecisions, details);
        AssertNoFailuresSince(checkStart, "AppLocker sparse save or native XML decision verification failed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAppLocker_OkAppliesEditAndClosesSheet()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-applocker-ok-applies");
        SecpolAppLockerFixture.FixturePaths fixture = SecpolAppLockerFixture.Create(dataRoot);

        bool closedAfterOk = false;
        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: fixture.Environment))
        {
            bool opened = run.OpenAppLockerCollection("Executable Rules");
            bool ruleProperties = opened && run.SelectPolicyRow("Path sample") && run.ClickProperties()
                && run.WaitForDialog("SecpolAppLockerRuleProperties", WaitTimeout);
            bool staged = ruleProperties && run.SetDialogValue("SecpolAppLockerRuleName", "E2E OK edited")
                && run.WaitForAppLockerText("SecpolAppLockerRuleName", "E2E OK edited", WaitTimeout);
            bool pressedOk = staged && run.ClickDialogButton("SecpolAppLockerOk");
            closedAfterOk = pressedOk && run.WaitForDialogGone("SecpolAppLockerRuleProperties", WaitTimeout);
            E2EResults.Record(
                "secpol.applocker.ok-closes-sheet",
                closedAfterOk,
                $"Staged={staged}; OK pressed={pressedOk}; sheet closed={closedAfterOk}; status='{run.AppLockerDialogStatus}'.");
        }

        string persistedXml = File.ReadAllText(fixture.PolicyXmlPath);
        bool editStored = persistedXml.Contains("E2E OK edited", StringComparison.Ordinal);
        E2EResults.Record(
            "secpol.applocker.ok-stores-edit",
            closedAfterOk && editStored,
            $"Edited name in the store={editStored}; sheet closed={closedAfterOk}.");
        AssertNoFailuresSince(checkStart, "AppLocker OK did not store the staged rule edit and close the sheet.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAppLocker_OkWithInvalidInputKeepsSheetOpen()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-applocker-ok-invalid");
        SecpolAppLockerFixture.FixturePaths fixture = SecpolAppLockerFixture.Create(dataRoot);

        bool stillOpen = false;
        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: fixture.Environment))
        {
            bool opened = run.OpenAppLockerCollection("Executable Rules");
            bool ruleProperties = opened && run.SelectPolicyRow("Path sample") && run.ClickProperties()
                && run.WaitForDialog("SecpolAppLockerRuleProperties", WaitTimeout);
            bool staged = ruleProperties && run.SetDialogValue("SecpolAppLockerRuleDescription", "kept after refused OK")
                && run.SetDialogValue("SecpolAppLockerRuleName", string.Empty);
            bool pressedOk = staged && run.ClickDialogButton("SecpolAppLockerOk");
            bool refused = pressedOk && run.WaitForAppLockerDialogStatus("Enter a valid rule name", WaitTimeout);
            stillOpen = refused && run.WaitForDialog("SecpolAppLockerRuleProperties", WaitTimeout);
            bool editsKept = stillOpen && string.Equals(
                run.DialogValue("SecpolAppLockerRuleDescription"), "kept after refused OK", StringComparison.Ordinal);
            E2EResults.Record(
                "secpol.applocker.ok-invalid-keeps-sheet-and-edits",
                stillOpen && editsKept,
                $"Staged={staged}; OK pressed={pressedOk}; refused status={refused}; sheet open={stillOpen}; edits kept={editsKept}; status='{run.AppLockerDialogStatus}'.");
            _ = run.ClickDialogButton("SecpolAppLockerCancel");
            _ = run.WaitForDialogGone("SecpolAppLockerRuleProperties", WaitTimeout);
        }

        string persistedXml = File.ReadAllText(fixture.PolicyXmlPath);
        bool storeUnchanged = !persistedXml.Contains("kept after refused OK", StringComparison.Ordinal) &&
            persistedXml.Contains("Path sample", StringComparison.Ordinal);
        E2EResults.Record(
            "secpol.applocker.ok-invalid-leaves-store-unchanged",
            stillOpen && storeUnchanged,
            $"Refused edit absent from the store={storeUnchanged}; sheet open={stillOpen}.");
        AssertNoFailuresSince(checkStart, "AppLocker OK with invalid input closed the sheet or wrote the store.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAppLocker_AddExceptionKeepsPrimaryConditionAndStoresException()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-applocker-add-exception");
        SecpolAppLockerFixture.FixturePaths fixture = SecpolAppLockerFixture.Create(dataRoot);

        bool exceptionApplied = false;
        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: fixture.Environment))
        {
            bool opened = run.OpenAppLockerCollection("Executable Rules");
            bool ruleProperties = opened && run.SelectPolicyRow("Path sample") && run.ClickProperties()
                && run.WaitForDialog("SecpolAppLockerRuleProperties", WaitTimeout);
            bool promptShown = ruleProperties && run.ClickDialogButton("SecpolAppLockerAddException")
                && run.WaitForDialog("SecpolAppLockerExceptionKind", WaitTimeout);
            bool promptStaged = promptShown && run.SetDialogEnum("SecpolAppLockerExceptionKind", "Path")
                && run.SetDialogValue("SecpolAppLockerExceptionPath", @"%SYSTEM32%\CALC.EXE");
            bool promptClosed = promptStaged && run.ClickDialogButton("SecpolAppLockerExceptionOk")
                && run.WaitForDialogGone("SecpolAppLockerExceptionKind", WaitTimeout);
            bool listed = promptClosed && run.WaitForAppLockerDialogValueContaining(
                "SecpolAppLockerRuleExceptionsText", @"CALC.EXE", WaitTimeout);
            exceptionApplied = listed && run.ClickDialogButton("SecpolAppLockerApply")
                && run.WaitForAppLockerDialogStatus("Applied and verified", WaitTimeout);
            E2EResults.Record(
                "secpol.applocker.add-exception-applied",
                exceptionApplied,
                $"Prompt shown={promptShown}; staged={promptStaged}; prompt closed={promptClosed}; listed={listed}; status='{run.AppLockerDialogStatus}'.");
            _ = run.ClickDialogButton("SecpolAppLockerCancel");
            _ = run.WaitForDialogGone("SecpolAppLockerRuleProperties", WaitTimeout);
        }

        XDocument document = XDocument.Parse(File.ReadAllText(fixture.PolicyXmlPath));
        XElement? rule = document.Descendants().FirstOrDefault(element =>
            element.Name.LocalName == "FilePathRule" && (string?)element.Attribute("Name") == "Path sample");
        bool primaryKept = rule?.Element("Conditions")?.Element("FilePathCondition") is { } primary &&
            (string?)primary.Attribute("Path") == @"%SYSTEM32%\NOTEPAD.EXE";
        bool exceptionStored = rule?.Element("Exceptions")?.Element("FilePathCondition") is { } exception &&
            (string?)exception.Attribute("Path") == @"%SYSTEM32%\CALC.EXE";
        E2EResults.Record(
            "secpol.applocker.exception-keeps-primary-condition",
            exceptionApplied && primaryKept,
            $"Primary path condition unchanged={primaryKept}; exception applied={exceptionApplied}.");
        E2EResults.Record(
            "secpol.applocker.exception-stored",
            exceptionApplied && exceptionStored,
            $"Exception path stored={exceptionStored}.");
        AssertNoFailuresSince(checkStart, "AppLocker Add Exception overwrote the primary condition or was not stored.");
    }

    private static void AssertNoFailuresSince(int start, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
