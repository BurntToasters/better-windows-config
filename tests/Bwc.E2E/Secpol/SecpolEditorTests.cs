using Bwc.E2E.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>Provider-backed Properties workflow acceptance tests for the E2E-only durable policy fixture.</summary>
[TestClass]
public sealed class SecpolEditorTests
{
    private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(8);

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolProperties_CancelAndInvalidValueDoNotWriteFixture()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-properties-cancel");
        string fixturePath = SecpolPolicyFixture.Create(dataRoot);
        string before = SecpolPolicyFixture.Hash(fixturePath);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool pageOpened = run.OpenPasswordPolicy();
            bool rowSelected = pageOpened && run.SelectPolicyRow("Minimum password length");
            bool propertiesOpened = rowSelected && run.ClickProperties() && run.WaitForDialog("SecpolPropertyStatus", DialogTimeout);
            E2EResults.Record(
                "secpol.properties.cancel.dialog-opens",
                propertiesOpened,
                $"The policy properties dialog opened for Minimum password length: {propertiesOpened}.");
            E2EResults.Record(
                "secpol.properties.cancel.configured-effective-distinct",
                run.DialogValue("SecpolPropertyConfiguredValue") == "8" && run.DialogValue("SecpolPropertyEffectiveValue") == "10",
                $"Configured='{run.DialogValue("SecpolPropertyConfiguredValue")}', effective='{run.DialogValue("SecpolPropertyEffectiveValue")}'.");

            bool invalidStaged = propertiesOpened && run.SetDialogValue("SecpolPropertyIntegerValue", "100");
            bool invalidFeedback = invalidStaged && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("between 1 and 20", DialogTimeout);
            E2EResults.Record(
                "secpol.properties.validation.feedback",
                invalidFeedback,
                $"Out-of-range integer feedback was '{run.DialogStatus}'.");
            E2EResults.Record(
                "secpol.properties.validation.no-write",
                string.Equals(before, SecpolPolicyFixture.Hash(fixturePath), StringComparison.Ordinal),
                "Invalid input left the fixture bytes unchanged.");

            bool changedAfterValidation = run.SetDialogValue("SecpolPropertyIntegerValue", "9");
            bool cancelled = changedAfterValidation && run.ClickDialogButton("SecpolPropertiesCancel")
                && run.WaitForDialogGone("SecpolPropertyStatus", DialogTimeout);
            E2EResults.Record(
                "secpol.properties.cancel.closes",
                cancelled,
                "Cancel closes the properties sheet after discarding the staged value.");
        }

        E2EResults.Record(
            "secpol.properties.cancel.fixture-unchanged",
            string.Equals(before, SecpolPolicyFixture.Hash(fixturePath), StringComparison.Ordinal),
            $"The fixture hash after Cancel is {SecpolPolicyFixture.Hash(fixturePath)}.");
        AssertNoFailuresSince(checkStart, "Security Policy cancel and validation flow failed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolProperties_ApplyIntegerReadsBackAfterProcessReopen()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-properties-integer");
        string fixturePath = SecpolPolicyFixture.Create(dataRoot);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool editorOpened = run.OpenPasswordPolicy()
                && run.SelectPolicyRow("Minimum password length")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyIntegerValue", DialogTimeout);
            bool edited = editorOpened && run.SetDialogValue("SecpolPropertyIntegerValue", "12");
            bool applied = edited && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", DialogTimeout);
            E2EResults.Record(
                "secpol.properties.integer.apply-readback",
                applied
                    && run.DialogValue("SecpolPropertyConfiguredValue") == "12"
                    && run.DialogValue("SecpolPropertyEffectiveValue") == "12",
                $"Applied={applied}; configured='{run.DialogValue("SecpolPropertyConfiguredValue")}', effective='{run.DialogValue("SecpolPropertyEffectiveValue")}'.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
            _ = run.WaitForDialogGone("SecpolPropertyStatus", DialogTimeout);
        }

        bool persisted = SecpolPolicyFixture.Revision(fixturePath) == 2
            && SecpolPolicyFixture.Integer(fixturePath, "password.minimum-length", "configured", "integer") == 12
            && SecpolPolicyFixture.Integer(fixturePath, "password.minimum-length", "effective", "integer") == 12;
        E2EResults.Record(
            "secpol.properties.integer.durable-fixture",
            persisted,
            $"Fixture revision={SecpolPolicyFixture.Revision(fixturePath)}; configured/effective values were reread from disk.");

        using (SecpolRun reopened = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool reopenedPage = reopened.OpenPasswordPolicy();
            string configured = reopened.CellValue("Minimum password length", 1);
            string effective = reopened.CellValue("Minimum password length", 2);
            E2EResults.Record(
                "secpol.properties.integer.process-reopen",
                reopenedPage && configured == "12" && effective == "12",
                $"After process reopen: configured='{configured}', effective='{effective}'.");
        }

        AssertNoFailuresSince(checkStart, "Security Policy integer apply and reopen flow failed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolProperties_ApplyBooleanDurationAndIndefiniteValues()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-properties-typed-values");
        string fixturePath = SecpolPolicyFixture.Create(dataRoot);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool pageOpened = run.OpenPasswordPolicy();
            bool booleanApplied = pageOpened
                && run.SelectPolicyRow("Password must meet complexity requirements")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyBooleanValue", DialogTimeout)
                && run.SetDialogToggle("SecpolPropertyBooleanValue", isChecked: false)
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", DialogTimeout)
                && run.DialogValue("SecpolPropertyConfiguredValue") == "False"
                && run.DialogValue("SecpolPropertyEffectiveValue") == "False";
            E2EResults.Record(
                "secpol.properties.boolean.apply",
                booleanApplied,
                $"Boolean configured='{run.DialogValue("SecpolPropertyConfiguredValue")}', effective='{run.DialogValue("SecpolPropertyEffectiveValue")}'.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
            _ = run.WaitForDialogGone("SecpolPropertyStatus", DialogTimeout);

            bool indefiniteApplied = run.SelectPolicyRow("Maximum password age")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyForever", DialogTimeout)
                && run.SetDialogToggle("SecpolPropertyForever", isChecked: true)
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", DialogTimeout)
                && run.DialogValue("SecpolPropertyConfiguredValue") == "Forever"
                && run.DialogValue("SecpolPropertyEffectiveValue") == "Forever";
            E2EResults.Record(
                "secpol.properties.duration.indefinite-apply",
                indefiniteApplied,
                $"Indefinite configured='{run.DialogValue("SecpolPropertyConfiguredValue")}', effective='{run.DialogValue("SecpolPropertyEffectiveValue")}'.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
            _ = run.WaitForDialogGone("SecpolPropertyStatus", DialogTimeout);

            bool durationApplied = run.SelectPolicyRow("Minimum password age")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyDurationSeconds", DialogTimeout)
                && run.SetDialogValue("SecpolPropertyDurationSeconds", "43200")
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", DialogTimeout);
            E2EResults.Record(
                "secpol.properties.duration.finite-apply",
                durationApplied,
                $"Finite duration configured='{run.DialogValue("SecpolPropertyConfiguredValue")}', effective='{run.DialogValue("SecpolPropertyEffectiveValue")}'.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
            _ = run.WaitForDialogGone("SecpolPropertyStatus", DialogTimeout);
        }

        bool durable = !SecpolPolicyFixture.Boolean(fixturePath, "password.complexity", "configured", "boolean")
            && SecpolPolicyFixture.IsIndefinite(fixturePath, "password.maximum-age", "configured", "indefinite")
            && SecpolPolicyFixture.Integer(fixturePath, "password.minimum-age", "configured", "durationSeconds") == 43200;
        E2EResults.Record(
            "secpol.properties.typed-values.durable-fixture",
            durable,
            "Boolean, finite duration and indefinite duration values are persisted as their typed fixture fields.");
        AssertNoFailuresSince(checkStart, "Security Policy typed value workflow failed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolProperties_StaleRevisionRefreshesWithoutOverwritingNewValue()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-properties-stale");
        string fixturePath = SecpolPolicyFixture.Create(dataRoot);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool dialogOpened = run.OpenPasswordPolicy()
                && run.SelectPolicyRow("Minimum password length")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyIntegerValue", DialogTimeout);
            bool staged = dialogOpened && run.SetDialogValue("SecpolPropertyIntegerValue", "12");
            SecpolPolicyFixture.AdvanceMinimumLengthRevision(fixturePath, 11);
            bool staleFeedback = staged
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("changed since it was read", DialogTimeout)
                && run.DialogValue("SecpolPropertyConfiguredValue") == "11"
                && run.DialogValue("SecpolPropertyEffectiveValue") == "11";
            E2EResults.Record(
                "secpol.properties.stale.feedback-refresh",
                staleFeedback,
                $"Stale feedback='{run.DialogStatus}'; configured='{run.DialogValue("SecpolPropertyConfiguredValue")}', effective='{run.DialogValue("SecpolPropertyEffectiveValue")}'.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
            _ = run.WaitForDialogGone("SecpolPropertyStatus", DialogTimeout);
        }

        bool preserved = SecpolPolicyFixture.Revision(fixturePath) == 2
            && SecpolPolicyFixture.Integer(fixturePath, "password.minimum-length", "configured", "integer") == 11
            && SecpolPolicyFixture.Integer(fixturePath, "password.minimum-length", "effective", "integer") == 11;
        E2EResults.Record(
            "secpol.properties.stale.external-value-preserved",
            preserved,
            $"The externally advanced revision remains {SecpolPolicyFixture.Revision(fixturePath)} with value 11.");
        AssertNoFailuresSince(checkStart, "Security Policy stale revision flow failed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolProperties_RemoveAccountOverrideKeepsEffectiveValueSeparate()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-account-remove-override");
        string fixturePath = SecpolPolicyFixture.Create(dataRoot);
        string beforeOtherEntries = string.Join("|", new[]
        {
            SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, "password.maximum-age"),
            SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, "password.minimum-age"),
            SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, "password.complexity"),
        });

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool removed = run.OpenPasswordPolicy()
                && run.SelectPolicyRow("Minimum password length")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyRemoveOverride", DialogTimeout)
                && run.DialogControlEnabled("SecpolPropertyRemoveOverride")
                && run.SetDialogToggle("SecpolPropertyRemoveOverride", isChecked: true)
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", DialogTimeout)
                && run.DialogValue("SecpolPropertyConfiguredValue") == "No local GPO override"
                && run.DialogValue("SecpolPropertyEffectiveValue") == "10";
            E2EResults.Record(
                "secpol.account.remove-override-properties-action",
                removed,
                $"Remove applied={removed}; configured='{run.DialogValue("SecpolPropertyConfiguredValue")}', effective='{run.DialogValue("SecpolPropertyEffectiveValue")}'.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
        }

        string afterOtherEntries = string.Join("|", new[]
        {
            SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, "password.maximum-age"),
            SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, "password.minimum-age"),
            SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, "password.complexity"),
        });
        bool removedOnlyOverride = SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, "password.minimum-length") == "NotConfigured:" &&
            beforeOtherEntries == afterOtherEntries &&
            SecpolPolicyFixture.Integer(fixturePath, "password.minimum-length", "effective", "integer") == 10;
        E2EResults.Record(
            "secpol.account.remove-override-preserves-effective-and-unrelated-entries",
            removedOnlyOverride,
            $"Configured='{SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, "password.minimum-length")}', effective={SecpolPolicyFixture.Integer(fixturePath, "password.minimum-length", "effective", "integer")}, unrelated entries unchanged={beforeOtherEntries == afterOtherEntries}.");
        AssertNoFailuresSince(checkStart, "Account override removal failed.");
    }

    private static void AssertNoFailuresSince(int start, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
