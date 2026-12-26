using Bwc.E2E.Controls;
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

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    [DataRow("Minimum password length", "password.minimum-length", "SecpolPropertyIntegerValue")]
    [DataRow("Minimum password age", "password.minimum-age", "SecpolPropertyDurationSeconds")]
    public void SecpolProperties_RemovedOverrideStaysRemovedOnOk(string row, string entryId, string editor)
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-removed-override-" + entryId.Replace('.', '-'));
        string fixturePath = SecpolPolicyFixture.Create(dataRoot);

        // Without the override the sheet shows the effective value. It must differ from the configured one, else the text
        // of the box does not change and WinUI raises no event.
        SecpolPolicyFixture.MakeConfiguredDifferFromEffective(fixturePath, entryId);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool removed = run.OpenPasswordPolicy()
                && run.SelectPolicyRow(row)
                && run.ClickProperties()
                && run.WaitForDialog(editor, DialogTimeout)
                && run.SetDialogToggle("SecpolPropertyRemoveOverride", isChecked: true)
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", DialogTimeout)
                && SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, entryId) == "NotConfigured:";

            // The event of the new text comes after the apply, so give it time to arrive.
            Thread.Sleep(TimeSpan.FromSeconds(1));
            bool clean = removed && run.DialogControlDisabled("SecpolPropertiesApply");
            bool closed = removed && run.ClickDialogButton("SecpolPropertiesOk") && run.WaitForDialogGone("SecpolPropertyStatus", DialogTimeout);
            string after = SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, entryId);
            E2EResults.Record(
                $"secpol.properties.removed-override-stays-removed.{entryId}",
                removed && clean && closed && after == "NotConfigured:",
                $"Removed={removed}; page clean after Apply={clean}; OK closed={closed}; configured after OK='{after}'.");
        }

        AssertNoFailuresSince(checkStart, "OK wrote an override back that Apply had removed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolProperties_DurationRejectsMalformedAndRemappedSeconds()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-properties-duration-input");
        string fixturePath = SecpolPolicyFixture.Create(dataRoot);
        string before = SecpolPolicyFixture.Hash(fixturePath);
        (string Input, string ExpectedStatus)[] invalidAttempts =
        [
            ("4,,32,00", "Enter a non-negative whole number of seconds."),
            ("43,200", "Enter a non-negative whole number of seconds."),
            ("43200.0", "Enter a non-negative whole number of seconds."),
            ("43200.0000000000000000000000000001", "Enter a non-negative whole number of seconds."),
            ("-1", "Enter a non-negative whole number of seconds."),
            ("9223372036854775808", "Enter a non-negative whole number of seconds."),
            ("31536001", "Duration must be between"),
        ];

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool editorReady = run.OpenPasswordPolicy()
                && run.SelectPolicyRow("Minimum password age")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyDurationSeconds", DialogTimeout);
            E2EResults.Record(
                "secpol.properties.duration.invalid-editor-opens",
                editorReady,
                $"The Minimum password age duration editor opened: {editorReady}.");

            for (int index = 0; index < invalidAttempts.Length; index++)
            {
                (string input, string expectedStatus) = invalidAttempts[index];
                bool exactInput = editorReady
                    && run.SetDialogValue("SecpolPropertyDurationSeconds", input)
                    && string.Equals(run.DialogValue("SecpolPropertyDurationSeconds"), input, StringComparison.Ordinal);
                bool refused = exactInput && run.ClickDialogButton("SecpolPropertiesApply")
                    && run.WaitForDialogStatus(expectedStatus, DialogTimeout);
                string status = run.DialogStatus;
                bool expectedFeedback = refused && (string.Equals(expectedStatus, "Duration must be between", StringComparison.Ordinal)
                    ? status.StartsWith(expectedStatus, StringComparison.Ordinal)
                    : string.Equals(status, expectedStatus, StringComparison.Ordinal));
                bool noWrite = string.Equals(before, SecpolPolicyFixture.Hash(fixturePath), StringComparison.Ordinal)
                    && SecpolPolicyFixture.Revision(fixturePath) == 1;
                bool applyStillUsable = refused && run.DialogButtonEnabled("SecpolPropertiesApply");
                E2EResults.Record(
                    $"secpol.properties.duration.invalid-{index}",
                    editorReady && exactInput && expectedFeedback && noWrite && applyStillUsable,
                    $"Input='{input}'; control='{run.DialogValue("SecpolPropertyDurationSeconds")}'; status='{status}'; fixture revision={SecpolPolicyFixture.Revision(fixturePath)}, bytes unchanged={string.Equals(before, SecpolPolicyFixture.Hash(fixturePath), StringComparison.Ordinal)}; Apply enabled={run.DialogButtonEnabled("SecpolPropertiesApply")}.");

                bool cancelled = refused && run.ClickDialogButton("SecpolPropertiesCancel")
                    && run.WaitForDialogGone("SecpolPropertyStatus", DialogTimeout);
                editorReady = cancelled
                    && run.SelectPolicyRow("Minimum password age")
                    && run.ClickProperties()
                    && run.WaitForDialog("SecpolPropertyDurationSeconds", DialogTimeout);
                E2EResults.Record(
                    $"secpol.properties.duration.invalid-{index}-reopen",
                    editorReady,
                    $"The editor reopened after Cancel for the next invalid attempt: {editorReady}.");
            }

            const string expectedFiniteText = "43201 seconds";
            bool finiteApplied = editorReady
                && run.SetDialogValue("SecpolPropertyDurationSeconds", "43201")
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", DialogTimeout)
                && string.Equals(run.DialogValue("SecpolPropertyConfiguredValue"), expectedFiniteText, StringComparison.Ordinal)
                && string.Equals(run.DialogValue("SecpolPropertyEffectiveValue"), expectedFiniteText, StringComparison.Ordinal);
            E2EResults.Record(
                "secpol.properties.duration.valid-whole-seconds-readback",
                finiteApplied,
                $"Applied 43201 whole seconds; configured='{run.DialogValue("SecpolPropertyConfiguredValue")}', effective='{run.DialogValue("SecpolPropertyEffectiveValue")}', expected='{expectedFiniteText}'.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
            _ = run.WaitForDialogGone("SecpolPropertyStatus", DialogTimeout);
        }

        long revision = SecpolPolicyFixture.Revision(fixturePath);
        bool durable = revision == 2
            && SecpolPolicyFixture.Integer(fixturePath, "password.minimum-age", "configured", "durationSeconds") == 43201
            && SecpolPolicyFixture.Integer(fixturePath, "password.minimum-age", "effective", "durationSeconds") == 43201
            && SecpolPolicyFixture.OperationCount(fixturePath) == 1;
        E2EResults.Record(
            "secpol.properties.duration.invalid-attempts-wrote-nothing",
            durable,
            $"Fixture revision={revision}; operations={SecpolPolicyFixture.OperationCount(fixturePath)}; configured/effective were reread after the single valid write.");
        AssertNoFailuresSince(checkStart, "Security Policy duration input validation failed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolProperties_PostWriteReadbackFailureLocksSheetUntilCancel()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-properties-readback-lockout");
        string fixturePath = SecpolPolicyFixture.Create(dataRoot);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BWC_E2E_SECPOL_FIXTURE_FAIL_READBACK_AFTER_WRITE"] = "1",
        };
        string hashAfterApply = string.Empty;

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, environment))
        {
            bool editorOpened = run.OpenPasswordPolicy()
                && run.SelectPolicyRow("Minimum password length")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyIntegerValue", DialogTimeout);
            bool staged = editorOpened
                && run.SetDialogValue("SecpolPropertyIntegerValue", "12")
                && string.Equals(run.DialogValue("SecpolPropertyIntegerValue"), "12", StringComparison.Ordinal);
            bool readbackFailed = staged
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("change was written", DialogTimeout);
            bool settled = readbackFailed && ControlTestSupport.WaitUntil(
                () => run.DialogButtonEnabled("SecpolPropertiesCancel")
                    && run.DialogControlDisabled("SecpolPropertiesApply")
                    && run.DialogControlDisabled("SecpolPropertyIntegerValue")
                    && run.DialogControlDisabled("SecpolPropertyRemoveOverride"),
                DialogTimeout);
            string status = run.DialogStatus;
            bool unknownValues = string.Equals(run.DialogValue("SecpolPropertyConfiguredValue"), "Unknown", StringComparison.Ordinal)
                && string.Equals(run.DialogValue("SecpolPropertyEffectiveValue"), "Unknown", StringComparison.Ordinal);
            bool editorPresent = run.DialogControlVisible("SecpolPropertyIntegerValue");
            bool editorDisabled = editorPresent && run.DialogControlDisabled("SecpolPropertyIntegerValue");
            bool removePresent = run.DialogControlVisible("SecpolPropertyRemoveOverride");
            bool removeDisabled = removePresent && run.DialogControlDisabled("SecpolPropertyRemoveOverride");
            bool applyPresent = run.DialogControlVisible("SecpolPropertiesApply");
            bool applyDisabled = applyPresent && run.DialogControlDisabled("SecpolPropertiesApply");
            bool sentenceOnly = !status.Contains("Fixture", StringComparison.Ordinal);
            long revision = SecpolPolicyFixture.Revision(fixturePath);
            bool durable = revision == 2
                && SecpolPolicyFixture.Integer(fixturePath, "password.minimum-length", "configured", "integer") == 12
                && SecpolPolicyFixture.Integer(fixturePath, "password.minimum-length", "effective", "integer") == 12
                && SecpolPolicyFixture.OperationCount(fixturePath) == 1
                && string.Equals(SecpolPolicyFixture.OperationStatus(fixturePath, 0), "Completed", StringComparison.Ordinal);
            E2EResults.Record(
                "secpol.properties.readback-lockout",
                editorOpened && staged && readbackFailed && settled && unknownValues && editorDisabled
                    && removeDisabled && applyDisabled && sentenceOnly && durable,
                $"Opened={editorOpened}; staged={staged}; status='{status}'; configured='{run.DialogValue("SecpolPropertyConfiguredValue")}', effective='{run.DialogValue("SecpolPropertyEffectiveValue")}'; editor present/disabled={editorPresent}/{editorDisabled}; remove present/disabled={removePresent}/{removeDisabled}; Apply present/disabled={applyPresent}/{applyDisabled}; Cancel enabled={run.DialogButtonEnabled("SecpolPropertiesCancel")}; sentence only={sentenceOnly}; revision={revision}, operations={SecpolPolicyFixture.OperationCount(fixturePath)}.");
            hashAfterApply = SecpolPolicyFixture.Hash(fixturePath);
            bool cancelled = run.DialogButtonEnabled("SecpolPropertiesCancel")
                && run.ClickDialogButton("SecpolPropertiesCancel")
                && run.WaitForDialogGone("SecpolPropertyStatus", DialogTimeout);
            E2EResults.Record(
                "secpol.properties.readback-lockout.cancel-closes",
                cancelled,
                $"Cancel closed the locked sheet without another write: {cancelled}.");
            bool sameProcessRefresh = cancelled && ControlTestSupport.WaitUntil(
                () => run.CellValue("Minimum password length", 1) == "12"
                    && run.CellValue("Minimum password length", 2) == "12",
                DialogTimeout);
            E2EResults.Record(
                "secpol.properties.readback-lockout.same-process-refresh",
                sameProcessRefresh,
                $"After Cancel, the same process showed configured='{run.CellValue("Minimum password length", 1)}', effective='{run.CellValue("Minimum password length", 2)}' instead of the stale pre-write values.");
        }

        bool noSecondWrite = string.Equals(hashAfterApply, SecpolPolicyFixture.Hash(fixturePath), StringComparison.Ordinal)
            && SecpolPolicyFixture.Revision(fixturePath) == 2
            && SecpolPolicyFixture.OperationCount(fixturePath) == 1;
        E2EResults.Record(
            "secpol.properties.readback-lockout.no-second-write",
            noSecondWrite,
            $"Fixture bytes after Cancel match the post-apply bytes={string.Equals(hashAfterApply, SecpolPolicyFixture.Hash(fixturePath), StringComparison.Ordinal)}; revision={SecpolPolicyFixture.Revision(fixturePath)}, operations={SecpolPolicyFixture.OperationCount(fixturePath)}.");

        using (SecpolRun reopened = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool reopenedPage = reopened.OpenPasswordPolicy();
            string configured = reopened.CellValue("Minimum password length", 1);
            string effective = reopened.CellValue("Minimum password length", 2);
            E2EResults.Record(
                "secpol.properties.readback-lockout.fresh-process",
                reopenedPage && configured == "12" && effective == "12",
                $"After process reopen: configured='{configured}', effective='{effective}'.");
        }

        AssertNoFailuresSince(checkStart, "Security Policy post-write readback lockout failed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolProperties_CompleteResultWithMissingConfiguredTargetDoesNotVerify()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-properties-unverified-configured-target");
        string fixturePath = SecpolPolicyFixture.Create(dataRoot);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BWC_E2E_SECPOL_FIXTURE_OMIT_CHANGED_ENTRY_AFTER_WRITE"] = "1",
        };
        string hashAfterApply = string.Empty;

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, environment))
        {
            bool editorOpened = run.OpenPasswordPolicy()
                && run.SelectPolicyRow("Minimum password length")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyIntegerValue", DialogTimeout);
            bool staged = editorOpened
                && run.SetDialogValue("SecpolPropertyIntegerValue", "12")
                && string.Equals(run.DialogValue("SecpolPropertyIntegerValue"), "12", StringComparison.Ordinal);
            bool applyReturned = staged
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("change was written", DialogTimeout);
            bool settled = applyReturned && ControlTestSupport.WaitUntil(
                () => run.DialogButtonEnabled("SecpolPropertiesCancel")
                    && run.DialogControlDisabled("SecpolPropertiesApply")
                    && run.DialogControlDisabled("SecpolPropertyIntegerValue")
                    && run.DialogControlDisabled("SecpolPropertyRemoveOverride"),
                DialogTimeout);
            string status = run.DialogStatus;
            bool unverified = !status.Contains("Applied and verified", StringComparison.OrdinalIgnoreCase)
                && status.Contains("new value could not be read", StringComparison.OrdinalIgnoreCase);
            bool unknownValues = string.Equals(run.DialogValue("SecpolPropertyConfiguredValue"), "Unknown", StringComparison.Ordinal)
                && string.Equals(run.DialogValue("SecpolPropertyEffectiveValue"), "Unknown", StringComparison.Ordinal);
            bool editorDisabled = run.DialogControlVisible("SecpolPropertyIntegerValue")
                && run.DialogControlDisabled("SecpolPropertyIntegerValue");
            bool removeDisabled = run.DialogControlVisible("SecpolPropertyRemoveOverride")
                && run.DialogControlDisabled("SecpolPropertyRemoveOverride");
            bool applyDisabled = run.DialogControlVisible("SecpolPropertiesApply")
                && run.DialogControlDisabled("SecpolPropertiesApply");
            long revision = SecpolPolicyFixture.Revision(fixturePath);
            bool durable = revision == 2
                && SecpolPolicyFixture.Integer(fixturePath, "password.minimum-length", "configured", "integer") == 12
                && SecpolPolicyFixture.Integer(fixturePath, "password.minimum-length", "effective", "integer") == 12
                && SecpolPolicyFixture.OperationCount(fixturePath) == 1
                && string.Equals(SecpolPolicyFixture.OperationStatus(fixturePath, 0), "Completed", StringComparison.Ordinal);
            E2EResults.Record(
                "secpol.properties.complete-missing-target-not-verified",
                editorOpened && staged && applyReturned && settled && unverified && unknownValues
                    && editorDisabled && removeDisabled && applyDisabled && durable,
                $"Opened={editorOpened}; staged={staged}; status='{status}'; verified-success shown={status.Contains("Applied and verified", StringComparison.OrdinalIgnoreCase)}; configured='{run.DialogValue("SecpolPropertyConfiguredValue")}', effective='{run.DialogValue("SecpolPropertyEffectiveValue")}'; editor disabled={editorDisabled}, remove disabled={removeDisabled}, Apply disabled={applyDisabled}; revision={revision}, operations={SecpolPolicyFixture.OperationCount(fixturePath)}; persisted value was independently read from the fixture.");
            hashAfterApply = SecpolPolicyFixture.Hash(fixturePath);
            bool cancelled = run.DialogButtonEnabled("SecpolPropertiesCancel")
                && run.ClickDialogButton("SecpolPropertiesCancel")
                && run.WaitForDialogGone("SecpolPropertyStatus", DialogTimeout);
            E2EResults.Record(
                "secpol.properties.complete-missing-target.cancel-closes",
                cancelled,
                $"Cancel closed the unverified sheet without another write: {cancelled}.");
            bool sameProcessRefresh = cancelled && ControlTestSupport.WaitUntil(
                () => run.CellValue("Minimum password length", 1) == "12"
                    && run.CellValue("Minimum password length", 2) == "12",
                DialogTimeout);
            E2EResults.Record(
                "secpol.properties.complete-missing-target.same-process-refresh",
                sameProcessRefresh,
                $"After Cancel, the same process showed configured='{run.CellValue("Minimum password length", 1)}', effective='{run.CellValue("Minimum password length", 2)}' from a fresh page read.");
        }

        bool noSecondWrite = string.Equals(hashAfterApply, SecpolPolicyFixture.Hash(fixturePath), StringComparison.Ordinal)
            && SecpolPolicyFixture.Revision(fixturePath) == 2
            && SecpolPolicyFixture.OperationCount(fixturePath) == 1;
        E2EResults.Record(
            "secpol.properties.complete-missing-target.no-second-write",
            noSecondWrite,
            $"Fixture bytes after Cancel match the post-apply bytes={string.Equals(hashAfterApply, SecpolPolicyFixture.Hash(fixturePath), StringComparison.Ordinal)}; revision={SecpolPolicyFixture.Revision(fixturePath)}, operations={SecpolPolicyFixture.OperationCount(fixturePath)}.");

        AssertNoFailuresSince(checkStart, "An unreadable configured target was reported as verified.");
    }

    private static void AssertNoFailuresSince(int start, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
