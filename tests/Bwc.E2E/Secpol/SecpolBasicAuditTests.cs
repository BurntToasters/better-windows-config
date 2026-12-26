using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>Full app-path and provider-backed acceptance checks for legacy Basic Audit.</summary>
[TestClass]
public sealed class SecpolBasicAuditTests
{
    private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(8);

    private static readonly string[] CapturedRows =
    [
        "Audit account logon events",
        "Audit account management",
        "Audit directory service access",
        "Audit logon events",
        "Audit object access",
        "Audit policy change",
        "Audit privilege use",
        "Audit process tracking",
        "Audit system events",
    ];

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolBasicAudit_OrdinaryEntryKeepsSourcesAndNoneSeparateFromClear()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-basic-audit-sources");
        string fixturePath = SecpolPolicyFixture.CreateBasicAudit(dataRoot);
        string selectedId = "basic-audit.account-logon";
        string[] otherConfiguredValues = CapturedIds
            .Where(id => id != selectedId)
            .Select(id => SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, id))
            .ToArray();
        string selectedEffective = SecpolPolicyFixture.EffectiveDescriptor(fixturePath, selectedId);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool pageOpened = run.OpenBasicAudit();
            E2EResults.Record(
                "secpol.basic-audit.ordinary-entry-and-captured-order",
                pageOpened && CapturedRows.SequenceEqual(run.ListRows(), StringComparer.Ordinal),
                $"Audit Policy opened={pageOpened}; rows=[{string.Join(" | ", run.ListRows())}].");

            string[] headers = run.HeaderNames().ToArray();
            bool sourcesSeparated = headers.Contains("Local GPO override", StringComparer.Ordinal) &&
                headers.Contains("Effective (LSA)", StringComparer.Ordinal) &&
                run.ListCellValue(CapturedRows[0], 1) == "Success" &&
                run.ListCellValue(CapturedRows[0], 2) == "Both";
            E2EResults.Record(
                "secpol.basic-audit.configured-and-lsa-sources",
                sourcesSeparated,
                $"Headers=[{string.Join(" | ", headers)}]; configured='{run.ListCellValue(CapturedRows[0], 1)}', LSA='{run.ListCellValue(CapturedRows[0], 2)}'.");

            string beforeCancel = SecpolPolicyFixture.Hash(fixturePath);
            bool cancelDiscarded = run.SelectPolicyRow(CapturedRows[0])
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyEnumValue", DialogTimeout)
                && run.SetDialogEnum("SecpolPropertyEnumValue", "Failure")
                && run.ClickDialogButton("SecpolPropertiesCancel")
                && run.WaitForDialogGone("SecpolPropertyStatus", DialogTimeout)
                && SecpolPolicyFixture.Hash(fixturePath) == beforeCancel;
            E2EResults.Record(
                "secpol.basic-audit.cancel-does-not-write",
                cancelDiscarded,
                $"Cancel left the policy fixture unchanged={SecpolPolicyFixture.Hash(fixturePath) == beforeCancel}.");

            bool propertiesOpened = run.SelectPolicyRow(CapturedRows[0])
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyEnumValue", DialogTimeout);
            bool explicitNoneSelected = propertiesOpened && run.SetDialogEnum("SecpolPropertyEnumValue", "No auditing");
            bool removeActionSeparate = explicitNoneSelected &&
                run.DialogControlEnabled("SecpolPropertyRemoveOverride") &&
                !run.DialogToggleValue("SecpolPropertyRemoveOverride");
            bool explicitNoneApplied = removeActionSeparate &&
                run.ClickDialogButton("SecpolPropertiesApply") &&
                run.WaitForDialogStatus("Applied and verified", DialogTimeout) &&
                run.DialogValue("SecpolPropertyConfiguredValue") == "No auditing" &&
                run.DialogValue("SecpolPropertyEffectiveValue") == "Both";
            E2EResults.Record(
                "secpol.basic-audit.explicit-none-is-a-value",
                explicitNoneApplied,
                $"Apply={explicitNoneApplied}; remove checkbox was separate={removeActionSeparate}; configured='{run.DialogValue("SecpolPropertyConfiguredValue")}', effective='{run.DialogValue("SecpolPropertyEffectiveValue")}'.");

            _ = run.ClickDialogButton("SecpolPropertiesCancel");
            _ = run.WaitForDialogGone("SecpolPropertyStatus", DialogTimeout);
        }

        bool onlyConfiguredRowChanged = CapturedIds
            .Where(id => id != selectedId)
            .Select(id => SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, id))
            .SequenceEqual(otherConfiguredValues, StringComparer.Ordinal);
        bool nativeStateUnchanged = SecpolPolicyFixture.EffectiveDescriptor(fixturePath, selectedId) == selectedEffective;
        E2EResults.Record(
            "secpol.basic-audit.one-setting-authoring-isolation",
            onlyConfiguredRowChanged && nativeStateUnchanged &&
                SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, selectedId) == "Configured:none",
            $"Other configured values unchanged={onlyConfiguredRowChanged}; LSA value unchanged={nativeStateUnchanged}.");

        using (SecpolRun reopened = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool reopenedPage = reopened.OpenBasicAudit();
            E2EResults.Record(
                "secpol.basic-audit.none-survives-process-reopen",
                reopenedPage && reopened.ListCellValue(CapturedRows[0], 1) == "No auditing" &&
                    reopened.ListCellValue(CapturedRows[0], 2) == "Both",
                $"Reopened configured='{reopened.ListCellValue(CapturedRows[0], 1)}', LSA='{reopened.ListCellValue(CapturedRows[0], 2)}'.");

            bool removeApplied = reopened.SelectPolicyRow(CapturedRows[0])
                && reopened.ClickProperties()
                && reopened.WaitForDialog("SecpolPropertyRemoveOverride", DialogTimeout)
                && reopened.SetDialogToggle("SecpolPropertyRemoveOverride", isChecked: true)
                && reopened.ClickDialogButton("SecpolPropertiesApply")
                && reopened.WaitForDialogStatus("Applied and verified", DialogTimeout)
                && reopened.DialogValue("SecpolPropertyConfiguredValue") == "No local GPO override"
                && reopened.DialogValue("SecpolPropertyEffectiveValue") == "Both";
            E2EResults.Record(
                "secpol.basic-audit.clear-removes-override-only",
                removeApplied,
                $"Clear applied={removeApplied}; configured='{reopened.DialogValue("SecpolPropertyConfiguredValue")}', LSA='{reopened.DialogValue("SecpolPropertyEffectiveValue")}'.");
            _ = reopened.ClickDialogButton("SecpolPropertiesCancel");
        }

        bool clearPreservedOtherRows = CapturedIds
            .Where(id => id != selectedId)
            .Select(id => SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, id))
            .SequenceEqual(otherConfiguredValues, StringComparer.Ordinal) &&
            SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, selectedId) == "NotConfigured:" &&
            SecpolPolicyFixture.EffectiveDescriptor(fixturePath, selectedId) == selectedEffective;
        E2EResults.Record(
            "secpol.basic-audit.clear-preserves-other-overrides-and-lsa",
            clearPreservedOtherRows,
            "Clearing the selected override left the other eight rows and its independent LSA value unchanged.");
        AssertNoFailuresSince(checkStart, "Basic Audit ordinary entry and source separation failed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolBasicAudit_StaleDeniedAndPostWriteReadbackFailureStayVisible()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string selectedId = "basic-audit.account-logon";

        string staleRoot = config.DataRootFor("secpol-basic-audit-stale");
        string stalePath = SecpolPolicyFixture.CreateBasicAudit(staleRoot);
        using (SecpolRun stale = SecpolRun.Open(stalePath, staleRoot))
        {
            bool staged = stale.OpenBasicAudit()
                && stale.SelectPolicyRow(CapturedRows[0])
                && stale.ClickProperties()
                && stale.WaitForDialog("SecpolPropertyEnumValue", DialogTimeout)
                && stale.SetDialogEnum("SecpolPropertyEnumValue", "Failure");
            SecpolPolicyFixture.AdvanceBasicAuditRevision(stalePath, selectedId, "both");
            bool staleVisible = staged && stale.ClickDialogButton("SecpolPropertiesApply")
                && stale.WaitForDialogStatus("changed since it was read", DialogTimeout)
                && stale.DialogValue("SecpolPropertyConfiguredValue") == "Both";
            E2EResults.Record(
                "secpol.basic-audit.stale-refresh-preserves-external-value",
                staleVisible && SecpolPolicyFixture.ConfiguredDescriptor(stalePath, selectedId) == "Configured:both",
                $"Stale feedback='{stale.DialogStatus}', configured='{stale.DialogValue("SecpolPropertyConfiguredValue")}'.");
            _ = stale.ClickDialogButton("SecpolPropertiesCancel");
        }

        string deniedRoot = config.DataRootFor("secpol-basic-audit-denied");
        string deniedPath = SecpolPolicyFixture.CreateBasicAudit(deniedRoot);
        string deniedBefore = SecpolPolicyFixture.Hash(deniedPath);
        var deniedEnvironment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BWC_E2E_SECPOL_FIXTURE_FAIL_APPLY_ACCESS_DENIED"] = "1",
        };
        using (SecpolRun denied = SecpolRun.Open(deniedPath, deniedRoot, deniedEnvironment))
        {
            bool deniedVisible = denied.OpenBasicAudit()
                && denied.SelectPolicyRow(CapturedRows[0])
                && denied.ClickProperties()
                && denied.WaitForDialog("SecpolPropertyEnumValue", DialogTimeout)
                && denied.SetDialogEnum("SecpolPropertyEnumValue", "Failure")
                && denied.ClickDialogButton("SecpolPropertiesApply")
                && denied.WaitForDialogStatus("Access was denied", DialogTimeout);
            E2EResults.Record(
                "secpol.basic-audit.access-denied-stays-visible",
                deniedVisible && SecpolPolicyFixture.Hash(deniedPath) == deniedBefore,
                $"Denied feedback='{denied.DialogStatus}'; fixture remained unchanged={SecpolPolicyFixture.Hash(deniedPath) == deniedBefore}.");
            _ = denied.ClickDialogButton("SecpolPropertiesCancel");
        }

        string partialRoot = config.DataRootFor("secpol-basic-audit-partial");
        string partialPath = SecpolPolicyFixture.CreateBasicAudit(partialRoot);
        var partialEnvironment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BWC_E2E_SECPOL_FIXTURE_FAIL_READBACK_AFTER_WRITE"] = "1",
        };
        using (SecpolRun partial = SecpolRun.Open(partialPath, partialRoot, partialEnvironment))
        {
            bool partialVisible = partial.OpenBasicAudit()
                && partial.SelectPolicyRow(CapturedRows[0])
                && partial.ClickProperties()
                && partial.WaitForDialog("SecpolPropertyEnumValue", DialogTimeout)
                && partial.SetDialogEnum("SecpolPropertyEnumValue", "Failure")
                && partial.ClickDialogButton("SecpolPropertiesApply")
                && partial.WaitForDialogStatus("change was written", DialogTimeout)
                && partial.DialogStatus.Contains("new value could not be read", StringComparison.OrdinalIgnoreCase);
            E2EResults.Record(
                "secpol.basic-audit.post-write-readback-failure",
                partialVisible && SecpolPolicyFixture.ConfiguredDescriptor(partialPath, selectedId) == "Configured:failure",
                $"Partial feedback='{partial.DialogStatus}'; durable configured value='{SecpolPolicyFixture.ConfiguredDescriptor(partialPath, selectedId)}'.");
            _ = partial.ClickDialogButton("SecpolPropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "Basic Audit stale, denied or partial status was lost.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolBasicAudit_DeniedEffectiveValueKeepsRowEditable()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;

        string dataRoot = GuiGate.Config.DataRootFor("secpol-basic-audit-denied-effective");
        string fixturePath = SecpolPolicyFixture.CreateBasicAudit(dataRoot);
        const string selectedId = "basic-audit.account-logon";
        SecpolPolicyFixture.DenyEffective(fixturePath, selectedId);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool page = run.OpenBasicAudit();
            string effective = run.ListCellValue(CapturedRows[0], 2);
            bool opened = page && run.SelectPolicyRow(CapturedRows[0]) && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyEnumValue", DialogTimeout);
            bool editable = opened && run.DialogControlEnabled("SecpolPropertyEnumValue")
                && run.SetDialogEnum("SecpolPropertyEnumValue", "Failure")
                && ControlTestSupport.WaitUntil(() => run.DialogButtonEnabled("SecpolPropertiesApply"), DialogTimeout);
            bool saved = editable && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", DialogTimeout)
                && SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, selectedId) == "Configured:failure";
            E2EResults.Record(
                "secpol.basic-audit.denied-effective-value-keeps-row-editable",
                effective == "Access denied" && editable && saved,
                $"Effective='{effective}'; opened={opened}; a choice enabled Apply={editable}; saved={saved}; status='{run.DialogStatus}'.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "A denied effective audit value locked a row whose local policy was read.");
    }

    private static readonly string[] CapturedIds =
    [
        "basic-audit.account-logon",
        "basic-audit.account-management",
        "basic-audit.directory-service-access",
        "basic-audit.logon-events",
        "basic-audit.object-access",
        "basic-audit.policy-change",
        "basic-audit.privilege-use",
        "basic-audit.process-tracking",
        "basic-audit.system-events",
    ];

    private static void AssertNoFailuresSince(int start, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
