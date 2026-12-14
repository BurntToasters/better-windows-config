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

    private static void AssertNoFailuresSince(int start, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
