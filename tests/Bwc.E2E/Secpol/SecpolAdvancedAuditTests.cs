using System.Text.Json;
using System.Security.AccessControl;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Bwc.E2E.Permissions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>Full app-path acceptance checks for the captured advanced and global audit pages.</summary>
[TestClass]
public sealed class SecpolAdvancedAuditTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(8);
    private static readonly string[] Groups =
    [
        "Account Logon",
        "Account Management",
        "Detailed Tracking",
        "DS Access",
        "Logon/Logoff",
        "Object Access",
        "Policy Change",
        "Privilege Use",
        "System",
    ];

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAdvancedAudit_NineGroupsKeepCapturedRowsAndDualSourceStates()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        IReadOnlyList<CapturedAuditRow> captured = ReadCapturedRows(config);
        string dataRoot = config.DataRootFor("secpol-advanced-audit-groups");
        string fixturePath = SecpolPolicyFixture.CreateAdvancedAudit(dataRoot, AuditCatalogPath(config));

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            foreach (string group in Groups)
            {
                string[] expectedRows = captured
                    .Where(row => string.Equals(row.Group, group, StringComparison.Ordinal))
                    .Select(row => row.Caption)
                    .ToArray();
                bool opened = run.OpenAdvancedAuditGroup(group);
                bool rowsMatch = opened && expectedRows.SequenceEqual(run.ListRows(), StringComparer.Ordinal);
                E2EResults.Record(
                    $"secpol.advanced-audit.group.{GroupId(group)}",
                    rowsMatch,
                    $"Group='{group}', opened={opened}; expected {expectedRows.Length} captured rows; actual=[{string.Join(" | ", run.ListRows())}].");
            }

            CapturedAuditRow first = captured.First(row => row.Group == "Account Logon");
            CapturedAuditRow absent = captured.Where(row => row.Group == "Account Logon").Skip(1).First();
            CapturedAuditRow denied = captured.Where(row => row.Group == "Account Logon").Skip(2).First();
            bool logonOpened = run.OpenAdvancedAuditGroup("Account Logon");
            bool sourcesSeparate = logonOpened &&
                run.HeaderNames().Contains("Local GPO override", StringComparer.Ordinal) &&
                run.HeaderNames().Contains("Effective", StringComparer.Ordinal) &&
                run.ListCellValue(first.Caption, 1) == "Success" &&
                run.ListCellValue(first.Caption, 2) == "Success" &&
                run.ListCellValue(absent.Caption, 1) == "No local GPO override" &&
                run.ListCellValue(absent.Caption, 2) == "Failure" &&
                run.ListCellValue(denied.Caption, 1) == "No auditing" &&
                run.ListCellValue(denied.Caption, 2) == "Access denied";
            E2EResults.Record(
                "secpol.advanced-audit.explicit-none-absent-and-denied",
                sourcesSeparate,
                $"Opened={logonOpened}; success='{run.ListCellValue(first.Caption, 1)} / {run.ListCellValue(first.Caption, 2)}', absent='{run.ListCellValue(absent.Caption, 1)} / {run.ListCellValue(absent.Caption, 2)}', explicit none='{run.ListCellValue(denied.Caption, 1)} / {run.ListCellValue(denied.Caption, 2)}.");
        }

        AssertNoFailuresSince(checkStart, "Advanced Audit group rows or source separation differed from the captured contract.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAdvancedAudit_ChoicesAreTheFourOfWindows()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string selected = ReadCapturedRows(GuiGate.Config).First(row => row.Group == "Account Logon").Caption;

        // No fixture: the choices come from the real provider. It only reads here, and without the local policy file it keeps
        // the row closed, so the line with the allowed values says which choices the list has.
        using (SecpolRun run = SecpolRun.Open())
        {
            bool opened = run.OpenAdvancedAuditGroup("Account Logon")
                && run.SelectPolicyRow(selected)
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyConstraint", WaitTimeout);
            string allowed = run.DialogValue("SecpolPropertyConstraint");
            string[] choices = allowed[(allowed.IndexOf(':') + 1)..].Split(',', StringSplitOptions.TrimEntries);
            E2EResults.Record(
                "secpol.advanced-audit.choices",
                opened && choices.Order(StringComparer.Ordinal).SequenceEqual(
                    ["Failure", "No auditing", "Success", "Success and failure"],
                    StringComparer.Ordinal),
                $"Opened={opened}; allowed values='{allowed}'.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "The choices of an advanced audit row are not the ones of Windows.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAdvancedAudit_SaveReopenAndClearOneOverride()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        IReadOnlyList<CapturedAuditRow> captured = ReadCapturedRows(config);
        CapturedAuditRow selected = captured.First(row => row.Group == "Account Logon");
        string dataRoot = config.DataRootFor("secpol-advanced-audit-save-clear");
        string fixturePath = SecpolPolicyFixture.CreateAdvancedAudit(dataRoot, AuditCatalogPath(config));
        string[] unrelatedBefore = captured
            .Where(row => row.EntryId != selected.EntryId)
            .Select(row => SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, row.EntryId))
            .ToArray();
        string effectiveBefore = SecpolPolicyFixture.EffectiveDescriptor(fixturePath, selected.EntryId);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool opened = run.OpenAdvancedAuditGroup("Account Logon");
            bool editorReady = opened && run.SelectPolicyRow(selected.Caption)
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyEnumValue", WaitTimeout);
            bool explicitNoneStaged = editorReady && run.SetDialogEnum("SecpolPropertyEnumValue", "No auditing");
            bool clearRemainsSeparate = explicitNoneStaged &&
                run.DialogControlEnabled("SecpolPropertyRemoveOverride") &&
                !run.DialogToggleValue("SecpolPropertyRemoveOverride");
            string beforeCancel = SecpolPolicyFixture.Hash(fixturePath);
            bool cancelPreserved = clearRemainsSeparate && run.ClickDialogButton("SecpolPropertiesCancel")
                && run.WaitForDialogGone("SecpolPropertyStatus", WaitTimeout)
                && SecpolPolicyFixture.Hash(fixturePath) == beforeCancel;
            E2EResults.Record(
                "secpol.advanced-audit.explicit-none-cancel-is-not-clear",
                cancelPreserved,
                $"Properties opened={editorReady}; explicit none staged={explicitNoneStaged}; remove checkbox initially off={clearRemainsSeparate}; cancelled fixture unchanged={SecpolPolicyFixture.Hash(fixturePath) == beforeCancel}.");
        }

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool opened = run.OpenAdvancedAuditGroup("Account Logon")
                && run.SelectPolicyRow(selected.Caption)
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyEnumValue", WaitTimeout)
                && run.SetDialogEnum("SecpolPropertyEnumValue", "No auditing")
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", WaitTimeout);
            bool oneRowSaved = opened &&
                SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, selected.EntryId) == "Configured:none" &&
                SecpolPolicyFixture.EffectiveDescriptor(fixturePath, selected.EntryId) == effectiveBefore &&
                unrelatedBefore.SequenceEqual(captured
                    .Where(row => row.EntryId != selected.EntryId)
                    .Select(row => SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, row.EntryId)), StringComparer.Ordinal);
            E2EResults.Record(
                "secpol.advanced-audit.one-override-saved-without-effective-write",
                oneRowSaved,
                $"Apply/readback succeeded={opened}; selected='{SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, selected.EntryId)}'; effective='{SecpolPolicyFixture.EffectiveDescriptor(fixturePath, selected.EntryId)}'; other override rows preserved={unrelatedBefore.SequenceEqual(captured.Where(row => row.EntryId != selected.EntryId).Select(row => SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, row.EntryId)), StringComparer.Ordinal)}.");
            DismissPropertiesDialog(
                run,
                "secpol.advanced-audit.apply-dialog-dismissed",
                fixturePath,
                "one-override Apply");
        }

        using (SecpolRun reopened = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool reopenedCorrectly = reopened.OpenAdvancedAuditGroup("Account Logon") &&
                reopened.ListCellValue(selected.Caption, 1) == "No auditing" &&
                reopened.ListCellValue(selected.Caption, 2) == "Success" &&
                reopened.SelectPolicyRow(selected.Caption) &&
                reopened.ClickProperties() &&
                reopened.WaitForDialog("SecpolPropertyRemoveOverride", WaitTimeout) &&
                reopened.DialogControlEnabled("SecpolPropertyRemoveOverride") &&
                reopened.SetDialogToggle("SecpolPropertyRemoveOverride", isChecked: true) &&
                reopened.ClickDialogButton("SecpolPropertiesApply") &&
                reopened.WaitForDialogStatus("Applied and verified", WaitTimeout);
            bool clearPreservedEffective = reopenedCorrectly &&
                SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, selected.EntryId) == "NotConfigured:" &&
                SecpolPolicyFixture.EffectiveDescriptor(fixturePath, selected.EntryId) == effectiveBefore;
            E2EResults.Record(
                "secpol.advanced-audit-reopen-and-clear-override-only",
                clearPreservedEffective,
                $"Reopen showed explicit none, clear succeeded={reopenedCorrectly}; selected='{SecpolPolicyFixture.ConfiguredDescriptor(fixturePath, selected.EntryId)}'; effective='{SecpolPolicyFixture.EffectiveDescriptor(fixturePath, selected.EntryId)}'.");
            DismissPropertiesDialog(
                reopened,
                "secpol.advanced-audit.clear-dialog-dismissed",
                fixturePath,
                "clear override Apply");
        }

        AssertNoFailuresSince(checkStart, "Advanced Audit save, reopen or clear changed an unrelated source.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAdvancedAudit_StaleDeniedAndPartialResultsStayVisible()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        IReadOnlyList<CapturedAuditRow> captured = ReadCapturedRows(config);
        CapturedAuditRow selected = captured.First(row => row.Group == "Account Logon");

        string staleRoot = config.DataRootFor("secpol-advanced-audit-stale");
        string stalePath = SecpolPolicyFixture.CreateAdvancedAudit(staleRoot, AuditCatalogPath(config));
        using (SecpolRun stale = SecpolRun.Open(stalePath, staleRoot))
        {
            bool staged = stale.OpenAdvancedAuditGroup("Account Logon")
                && stale.SelectPolicyRow(selected.Caption)
                && stale.ClickProperties()
                && stale.WaitForDialog("SecpolPropertyEnumValue", WaitTimeout)
                && stale.SetDialogEnum("SecpolPropertyEnumValue", "No auditing");
            SecpolPolicyFixture.AdvanceAuditRevision(stalePath, selected.EntryId, "failure");
            bool staleVisible = staged && stale.ClickDialogButton("SecpolPropertiesApply")
                && stale.WaitForDialogStatus("changed since it was read", WaitTimeout)
                && stale.DialogValue("SecpolPropertyConfiguredValue") == "Failure";
            E2EResults.Record(
                "secpol.advanced-audit.stale-refresh-preserves-external-value",
                staleVisible && SecpolPolicyFixture.ConfiguredDescriptor(stalePath, selected.EntryId) == "Configured:failure",
                $"Stale feedback='{stale.DialogStatus}'; displayed='{stale.DialogValue("SecpolPropertyConfiguredValue")}'.");
            _ = stale.ClickDialogButton("SecpolPropertiesCancel");
        }

        string deniedRoot = config.DataRootFor("secpol-advanced-audit-denied");
        string deniedPath = SecpolPolicyFixture.CreateAdvancedAudit(deniedRoot, AuditCatalogPath(config));
        string deniedBefore = SecpolPolicyFixture.Hash(deniedPath);
        var deniedEnvironment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BWC_E2E_SECPOL_FIXTURE_FAIL_APPLY_ACCESS_DENIED"] = "1",
        };
        using (SecpolRun denied = SecpolRun.Open(deniedPath, deniedRoot, deniedEnvironment))
        {
            bool deniedVisible = denied.OpenAdvancedAuditGroup("Account Logon")
                && denied.SelectPolicyRow(selected.Caption)
                && denied.ClickProperties()
                && denied.WaitForDialog("SecpolPropertyEnumValue", WaitTimeout)
                && denied.SetDialogEnum("SecpolPropertyEnumValue", "No auditing")
                && denied.ClickDialogButton("SecpolPropertiesApply")
                && denied.WaitForDialogStatus("Access was denied", WaitTimeout);
            E2EResults.Record(
                "secpol.advanced-audit.access-denied-does-not-write",
                deniedVisible && SecpolPolicyFixture.Hash(deniedPath) == deniedBefore,
                $"Denied feedback='{denied.DialogStatus}'; fixture unchanged={SecpolPolicyFixture.Hash(deniedPath) == deniedBefore}.");
            _ = denied.ClickDialogButton("SecpolPropertiesCancel");
        }

        string partialRoot = config.DataRootFor("secpol-advanced-audit-partial");
        string partialPath = SecpolPolicyFixture.CreateAdvancedAudit(partialRoot, AuditCatalogPath(config));
        var partialEnvironment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BWC_E2E_SECPOL_FIXTURE_FAIL_READBACK_AFTER_WRITE"] = "1",
        };
        using (SecpolRun partial = SecpolRun.Open(partialPath, partialRoot, partialEnvironment))
        {
            bool partialVisible = partial.OpenAdvancedAuditGroup("Account Logon")
                && partial.SelectPolicyRow(selected.Caption)
                && partial.ClickProperties()
                && partial.WaitForDialog("SecpolPropertyEnumValue", WaitTimeout)
                && partial.SetDialogEnum("SecpolPropertyEnumValue", "No auditing")
                && partial.ClickDialogButton("SecpolPropertiesApply")
                && partial.WaitForDialogStatus("new value could not be read", WaitTimeout);
            E2EResults.Record(
                "secpol.advanced-audit.post-write-readback-failure-is-visible",
                partialVisible && SecpolPolicyFixture.ConfiguredDescriptor(partialPath, selected.EntryId) == "Configured:none",
                $"Partial feedback='{partial.DialogStatus}'; durable configured value='{SecpolPolicyFixture.ConfiguredDescriptor(partialPath, selected.EntryId)}'.");
            _ = partial.ClickDialogButton("SecpolPropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "Advanced Audit stale, denied or partial status was lost.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolGlobalObjectAccess_UsesDetachedPickerAndCommitsOnlySelectedSddl()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-global-object-access");
        string fixturePath = SecpolPolicyFixture.CreateGlobalObjectAccessAudit(dataRoot);
        string initialHash = SecpolPolicyFixture.Hash(fixturePath);
        string selectedId = "global-object-access-audit.file";
        string initialSddl = "S:(AU;SA;FA;;;WD)";
        string changedSddl = "S:(AU;SAFA;FA;;;WD)";
        string initialEffective = SecpolPolicyFixture.StringValue(fixturePath, selectedId, "effective");
        string[] auditTypeChoices = ["All", "Fail", "Success"];
        string[] auditInheritanceChoices = ["Files and folders", "This object only"];
        var pickerEnvironment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BWC_E2E_SECPOL_SACL_PICKER_RESULT"] = changedSddl,
        };

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool pageOpened = run.OpenGlobalObjectAccessAudit();
            bool rowsAndSources = pageOpened && run.ListRows().SequenceEqual(["File system", "Registry"], StringComparer.Ordinal) &&
                run.HeaderNames().Contains("Local GPO override", StringComparer.Ordinal) &&
                run.HeaderNames().Contains("Effective", StringComparer.Ordinal) &&
                run.ListCellValue("File system", 1) == "S:(AU;SA;FA;;;WD)" &&
                run.ListCellValue("Registry", 1) == "No local GPO override";
            E2EResults.Record(
                "secpol.global-object-access.two-sacl-sources",
                rowsAndSources,
                $"Opened={pageOpened}; rows=[{string.Join(" | ", run.ListRows())}]; headers=[{string.Join(" | ", run.HeaderNames())}].");

            bool basicPickerOpened = false;
            string basicPickerControls = string.Empty;
            string advancedPickerControls = string.Empty;
            bool advancedClicked = false;
            bool auditingTabSelected = false;
            int auditRows = -1;
            bool auditPageLabels = false;
            bool auditUiaTitleAvailable = false;
            SecpolRun.NativeDialogActivationResult activation =
                new(false, false, false, false, false, 0, 0, 0, string.Empty, string.Empty, "Activation not attempted.");
            SecpolRun.NativeDialogCleanupResult cleanup =
                new(false, 0, [], false, false, "Cleanup has not run.");
            try
            {
                basicPickerOpened = run.SelectPolicyRow("File system")
                    && run.ClickProperties()
                    && run.WaitForDialog("SecpolPropertyEditSacl", WaitTimeout)
                    && run.StartDialogButtonInvoke("SecpolPropertyEditSacl")
                    && run.WaitForOwnedAcluiDialogTitle("Permissions for File System", WaitTimeout);
                basicPickerControls = run.OwnedNativeDialogSummary();
                activation = run.ActivateOwnedAcluiAdvancedButton(
                    "Permissions for File System",
                    1005,
                    "Advanced Security Settings",
                    WaitTimeout);
                RecordAdvancedActivation("secpol.global-object-access.first-picker", activation);
                advancedClicked = activation.ActionDispatched && activation.AdvancedWindowReady;
                auditingTabSelected = advancedClicked && run.SelectOwnedNativeDialogTab("Auditing", activation);
                if (auditingTabSelected)
                {
                    _ = ControlTestSupport.WaitUntil(() => (auditRows = run.OwnedNativeListItemCount(1)) > 0, WaitTimeout);
                }

                advancedPickerControls = run.OwnedNativeDialogSummary();
                auditPageLabels = run.OwnedNativeListIsVisibleAndEnabled(1) &&
                    !run.OwnedNativeListIsVisibleAndEnabled(0);
                auditUiaTitleAvailable = run.OwnedNativeDialogHasVisibleText("AuditEntriesTitle", "Auditing entries:");
                E2EResults.Note("secpol.global-object-access.native-picker-controls", basicPickerControls);
                E2EResults.Note("secpol.global-object-access.advanced-picker-controls", advancedPickerControls);
                E2EResults.Note("secpol.global-object-access.audit-uia-title-available", auditUiaTitleAvailable.ToString());
                bool auditPagePresented = auditingTabSelected && auditRows > 0 && auditPageLabels &&
                    advancedPickerControls.Contains("Advanced Security Settings", StringComparison.OrdinalIgnoreCase);
                E2EResults.Record(
                    "secpol.global-object-access.detached-picker-exposes-auditing-page",
                    auditPagePresented,
                    $"Advanced action dispatched={activation.ActionDispatched}; transition={activation.AdvancedWindowReady}; Auditing selected={auditingTabSelected}; tab diagnostics='{run.NativeTabSelectionDiagnostics}'; audit list visible/enabled={run.OwnedNativeListIsVisibleAndEnabled(1)}; permission list visible/enabled={run.OwnedNativeListIsVisibleAndEnabled(0)}; UIA AuditEntriesTitle available={auditUiaTitleAvailable}; audit rows={auditRows}; controls='{advancedPickerControls}'.");
            }
            finally
            {
                cleanup = run.CloseOwnedAcluiDialogs(WaitTimeout);
            }

            bool basicPickerClosed = cleanup.AllOwnedDialogsClosed;
            bool ownerResumed = basicPickerClosed && cleanup.OwnerEnabled && cleanup.OwnerResponded;
            E2EResults.Record(
                "secpol.global-object-access.native-picker-owner-resumes",
                ownerResumed,
                $"Owned ACLUI dialogs closed={basicPickerClosed}; closed titles=[{string.Join(" | ", cleanup.ClosedTitles)}]; outer owner exists={run.HasProcessWindowTitle("File System Properties")}; enabled={cleanup.OwnerEnabled}; WM_NULL responded={cleanup.OwnerResponded}; cleanup='{cleanup.Diagnostics}'.");
            bool pickerCancelled = basicPickerOpened && basicPickerClosed && ownerResumed &&
                SecpolPolicyFixture.Hash(fixturePath) == initialHash;
            E2EResults.Record(
                "secpol.global-object-access.native-picker-is-detached-and-cancellable",
                pickerCancelled,
                $"Detached ACLUI opened={basicPickerOpened}; outer Properties sheet remains open={run.HasProcessWindowTitle("File System Properties")}; fixture unchanged={SecpolPolicyFixture.Hash(fixturePath) == initialHash}.");
            DismissPropertiesDialog(
                run,
                "secpol.global-object-access.picker-dialog-dismissed",
                fixturePath,
                "detached picker cleanup");
        }

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool outerOpened = run.OpenGlobalObjectAccessAudit()
                && run.SelectPolicyRow("File system")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyEditSacl", WaitTimeout);
            string initialPreview = outerOpened ? run.DialogValue("SecpolPropertySaclPreview") : string.Empty;
            bool initialPreviewPreserved = outerOpened && initialPreview == initialSddl &&
                SecpolPolicyFixture.Hash(fixturePath) == initialHash;
            E2EResults.Record(
                "secpol.global-object-access.initial-preview-preserves-seeded-sddl",
                initialPreviewPreserved,
                $"Before native selection, preview='{initialPreview}', expected='{initialSddl}', fixture unchanged={SecpolPolicyFixture.Hash(fixturePath) == initialHash}.");
            bool basicOpened = false;
            SecpolRun.NativeDialogActivationResult activation =
                new(false, false, false, false, false, 0, 0, 0, string.Empty, string.Empty, "Activation not attempted.");
            SecpolRun.NativeDialogCleanupResult cleanup =
                new(false, 0, [], false, false, "Cleanup has not run.");
            bool advancedOpened = false;
            bool auditingTabSelected = false;
            int auditRowCount = -1;
            bool auditRowSelected = false;
            bool editEntryOpened = false;
            string entryWindowTitle = string.Empty;
            string entryControls = string.Empty;
            bool auditTypeInitiallySuccess = false;
            bool auditInheritanceInitiallyPreserved = false;
            bool auditTypeSetToAll = false;
            bool auditInheritancePreserved = false;
            bool entryAccepted = false;
            bool advancedAccepted = false;
            bool basicAccepted = false;
            try
            {
                basicOpened = initialPreviewPreserved && run.StartDialogButtonInvoke("SecpolPropertyEditSacl")
                    && run.WaitForOwnedAcluiDialogTitle("Permissions for File System", WaitTimeout);
                activation = run.ActivateOwnedAcluiAdvancedButton(
                    "Permissions for File System",
                    1005,
                    "Advanced Security Settings",
                    WaitTimeout);
                RecordAdvancedActivation("secpol.global-object-access.edit-picker", activation);
                advancedOpened = activation.ActionDispatched && activation.AdvancedWindowReady;
                auditingTabSelected = advancedOpened && run.SelectOwnedNativeDialogTab("Auditing", activation);
                if (auditingTabSelected)
                {
                    _ = ControlTestSupport.WaitUntil(() => (auditRowCount = run.OwnedNativeListItemCount(1)) > 0, WaitTimeout);
                }

                auditRowSelected = auditRowCount > 0 && run.OwnedNativeListIsVisibleAndEnabled(1) &&
                    !run.OwnedNativeListIsVisibleAndEnabled(0) &&
                    run.SelectOwnedNativeAuditRowWithHome(1);
                editEntryOpened = auditRowSelected && run.PostClickOwnedNativeDialogButton("&Edit")
                    && run.WaitForOwnedNativeDialogTitle("Auditing", WaitTimeout);
                entryWindowTitle = run.OwnedNativeDialogTitle;
                entryControls = editEntryOpened ? run.OwnedNativeDialogSummary() : string.Empty;
                auditTypeInitiallySuccess = editEntryOpened &&
                    run.OwnedNativeComboHasChoicesAndSelection(auditTypeChoices, "Success");
                auditInheritanceInitiallyPreserved = editEntryOpened &&
                    run.OwnedNativeComboHasChoicesAndSelection(auditInheritanceChoices, "This object only");
                auditTypeSetToAll = auditTypeInitiallySuccess && auditInheritanceInitiallyPreserved &&
                    run.SelectOwnedNativeComboItem(auditTypeChoices, "All") &&
                    run.OwnedNativeComboHasChoicesAndSelection(auditTypeChoices, "All");
                auditInheritancePreserved = auditTypeSetToAll &&
                    run.OwnedNativeComboHasChoicesAndSelection(auditInheritanceChoices, "This object only");
                entryAccepted = auditTypeSetToAll && auditInheritancePreserved &&
                    run.ClickOwnedNativeDialogButton("OK", WaitTimeout);
                advancedAccepted = entryAccepted && run.ClickOwnedNativeDialogButton("OK", WaitTimeout);
                basicAccepted = advancedAccepted && run.ClickOwnedNativeDialogButton("OK", WaitTimeout);
            }
            finally
            {
                cleanup = run.CloseOwnedAcluiDialogs(WaitTimeout);
            }

            bool ownerResumed = cleanup.AllOwnedDialogsClosed && cleanup.OwnerEnabled && cleanup.OwnerResponded;
            E2EResults.Record(
                "secpol.global-object-access.real-aclui-cleanup-resumes-owner",
                ownerResumed,
                $"Closed dialogs=[{string.Join(" | ", cleanup.ClosedTitles)}]; owner enabled/responded={cleanup.OwnerEnabled}/{cleanup.OwnerResponded}; cleanup='{cleanup.Diagnostics}'.");
            string stagedSddl = string.Empty;
            bool previewRead = false;
            if (ownerResumed)
            {
                try
                {
                    stagedSddl = run.DialogValue("SecpolPropertySaclPreview");
                    previewRead = true;
                }
                catch (Exception error)
                {
                    E2EResults.Note("secpol.global-object-access.real-aclui-preview-read-error", error.GetType().Name);
                }
            }

            bool nativeAutoInheritRequired = false;
            bool typedAcePreserved = ownerResumed && previewRead && HasEquivalentAuditAceWithFailure(
                initialSddl,
                stagedSddl,
                out nativeAutoInheritRequired);
            bool realEditStaged = ownerResumed && previewRead && typedAcePreserved && nativeAutoInheritRequired &&
                SecpolPolicyFixture.Hash(fixturePath) == initialHash;
            E2EResults.Record(
                "secpol.global-object-access.real-aclui-edit-stages-detached-sddl",
                realEditStaged,
                $"Outer={outerOpened}; ACLUI={basicOpened}; Advanced={advancedOpened}; Auditing tab selected={auditingTabSelected}; audit rows={auditRowCount}; row selected={auditRowSelected}; entry editor={editEntryOpened}; entry title='{entryWindowTitle}'; entry controls='{entryControls}'; type began Success={auditTypeInitiallySuccess}; type set All={auditTypeSetToAll}; inheritance initially/preserved={auditInheritanceInitiallyPreserved}/{auditInheritancePreserved}; accepted={entryAccepted && advancedAccepted && basicAccepted}; owner resumed={ownerResumed}; typed ACE preserved with Failure={typedAcePreserved}; native SACL auto-inherit-required flag={nativeAutoInheritRequired}; staged SDDL='{stagedSddl}'; fixture unchanged={SecpolPolicyFixture.Hash(fixturePath) == initialHash}.");
            bool outerCancelled = ownerResumed && run.ClickDialogButton("SecpolPropertiesCancel")
                && run.WaitForDialogGone("SecpolPropertiesCancel", WaitTimeout);
            bool cancellationDidNotWrite = outerCancelled && SecpolPolicyFixture.Hash(fixturePath) == initialHash;
            E2EResults.Record(
                "secpol.global-object-access.real-aclui-cancel-does-not-write",
                cancellationDidNotWrite,
                $"Outer Cancel={outerCancelled}; fixture unchanged={SecpolPolicyFixture.Hash(fixturePath) == initialHash}.");
        }

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, pickerEnvironment))
        {
            bool opened = run.OpenGlobalObjectAccessAudit()
                && run.SelectPolicyRow("File system")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyEditSacl", WaitTimeout);
            string beforePicker = SecpolPolicyFixture.Hash(fixturePath);
            bool firstStage = opened && run.ClickDialogButton("SecpolPropertyEditSacl")
                && run.DialogValue("SecpolPropertySaclPreview") == changedSddl &&
                SecpolPolicyFixture.Hash(fixturePath) == beforePicker;
            bool undoRestores = firstStage && run.ClickDialogButton("SecpolPropertyUndoSacl")
                && run.DialogValue("SecpolPropertySaclPreview") == "S:(AU;SA;FA;;;WD)";
            bool restaged = undoRestores && run.ClickDialogButton("SecpolPropertyEditSacl")
                && run.DialogValue("SecpolPropertySaclPreview") == changedSddl;
            bool applied = restaged && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", WaitTimeout);
            bool onlySelectedChanged = applied &&
                SecpolPolicyFixture.StringValue(fixturePath, selectedId, "configured") == changedSddl &&
                SecpolPolicyFixture.StringValue(fixturePath, selectedId, "effective") == initialEffective &&
                SecpolPolicyFixture.ValueStatus(fixturePath, "global-object-access-audit.registry", "configured", "status") == "NotConfigured";
            E2EResults.Record(
                "secpol.global-object-access.undo-and-provider-only-commit",
                onlySelectedChanged,
                $"Picker stage={firstStage}; Undo={undoRestores}; restage={restaged}; Apply/readback={applied}; selected SDDL='{SecpolPolicyFixture.StringValue(fixturePath, selectedId, "configured")}', effective unchanged={SecpolPolicyFixture.StringValue(fixturePath, selectedId, "effective") == initialEffective}.");
            DismissPropertiesDialog(
                run,
                "secpol.global-object-access.apply-dialog-dismissed",
                fixturePath,
                "provider commit Apply");
        }

        using (SecpolRun reopened = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool reopenedAndCleared = reopened.OpenGlobalObjectAccessAudit()
                && reopened.ListCellValue("File system", 1) == changedSddl
                && reopened.SelectPolicyRow("File system")
                && reopened.ClickProperties()
                && reopened.WaitForDialog("SecpolPropertyRemoveOverride", WaitTimeout)
                && reopened.DialogControlEnabled("SecpolPropertyRemoveOverride")
                && reopened.SetDialogToggle("SecpolPropertyRemoveOverride", isChecked: true)
                && reopened.ClickDialogButton("SecpolPropertiesApply")
                && reopened.WaitForDialogStatus("Applied and verified", WaitTimeout);
            bool onlyFileOverrideCleared = reopenedAndCleared &&
                SecpolPolicyFixture.ValueStatus(fixturePath, selectedId, "configured", "status") == "NotConfigured" &&
                SecpolPolicyFixture.StringValue(fixturePath, selectedId, "effective") == initialEffective &&
                SecpolPolicyFixture.ValueStatus(fixturePath, "global-object-access-audit.registry", "configured", "status") == "NotConfigured";
            E2EResults.Record(
                "secpol.global-object-access-reopen-and-clear-keeps-effective-sacl",
                onlyFileOverrideCleared,
                $"Reopen and clear={reopenedAndCleared}; File configured='{SecpolPolicyFixture.ValueStatus(fixturePath, selectedId, "configured", "status")}', effective unchanged={SecpolPolicyFixture.StringValue(fixturePath, selectedId, "effective") == initialEffective}.");
            DismissPropertiesDialog(
                reopened,
                "secpol.global-object-access.clear-dialog-dismissed",
                fixturePath,
                "clear override Apply");
        }

        AssertNoFailuresSince(checkStart, "Global Object Access editing changed state outside the selected fixture override.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolGlobalObjectAccess_ChangedListInForceRefusesSave()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        const string entryId = "global-object-access-audit.registry";
        const string changedList = "S:(AU;FA;KA;;;WD)";
        const string pickedList = "S:(AU;SAFA;KA;;;WD)";
        string dataRoot = GuiGate.Config.DataRootFor("secpol-global-object-access-changed-list");
        string fixturePath = SecpolPolicyFixture.CreateGlobalObjectAccessAudit(dataRoot);
        SecpolPolicyFixture.ChangeEffectiveText(fixturePath, entryId, "S:(AU;SA;KA;;;WD)");
        var pickerEnvironment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BWC_E2E_SECPOL_SACL_PICKER_RESULT"] = pickedList,
        };

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, pickerEnvironment))
        {
            bool staged = run.OpenGlobalObjectAccessAudit() && run.SelectPolicyRow("Registry") && run.ClickProperties() &&
                run.WaitForDialog("SecpolPropertyEditSacl", WaitTimeout) && run.ClickDialogButton("SecpolPropertyEditSacl") &&
                run.DialogValue("SecpolPropertySaclPreview") == pickedList;
            SecpolPolicyFixture.ChangeEffectiveText(fixturePath, entryId, changedList);
            string changed = SecpolPolicyFixture.Hash(fixturePath);
            bool refused = staged && run.ClickDialogButton("SecpolPropertiesApply") &&
                run.WaitForDialogStatus("changed since it was read", WaitTimeout);
            string shown = refused ? run.DialogValue("SecpolPropertySaclPreview") : string.Empty;
            E2EResults.Record(
                "secpol.global-object-access.changed-list-refuses-save",
                refused && shown == changedList && SecpolPolicyFixture.Hash(fixturePath) == changed,
                $"Staged={staged}; refused={refused}; shown list='{shown}'; status='{run.DialogStatus}'; fixture unchanged={SecpolPolicyFixture.Hash(fixturePath) == changed}.");

            bool applied = refused && run.ClickDialogButton("SecpolPropertyEditSacl") && run.ClickDialogButton("SecpolPropertiesApply") &&
                run.WaitForDialogStatus("Applied and verified", WaitTimeout);
            E2EResults.Record(
                "secpol.global-object-access.next-save-is-accepted",
                applied && SecpolPolicyFixture.StringValue(fixturePath, entryId, "configured") == pickedList,
                $"Applied={applied}; status='{run.DialogStatus}'.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "A save replaced an audit list that changed while the page was open.");
    }

    private static void RecordAdvancedActivation(
        string prefix,
        SecpolRun.NativeDialogActivationResult activation)
    {
        E2EResults.Record(
            prefix + ".basic-window-search",
            activation.BasicWindowFound,
            $"Found='{activation.BasicWindowTitle}'; {activation.Diagnostics}");
        E2EResults.Record(
            prefix + ".advanced-button-ready",
            activation.AdvancedButtonReady,
            $"The Advanced button was visible and enabled on the validated ACLUI; {activation.Diagnostics}");
        E2EResults.Record(
            prefix + ".foreground-modal-activated",
            activation.ForegroundActivated,
            $"The exact ACLUI was foreground before dispatch; {activation.Diagnostics}");
        E2EResults.Record(
            prefix + ".advanced-action-dispatched",
            activation.ActionDispatched,
            $"One targeted BM_CLICK was posted to the Advanced button; {activation.Diagnostics}");
        E2EResults.Record(
            prefix + ".advanced-window-transition",
            activation.AdvancedWindowReady,
            $"Advanced title='{activation.AdvancedWindowTitle}'; {activation.Diagnostics}");
    }

    private static IReadOnlyList<CapturedAuditRow> ReadCapturedRows(E2EConfig config)
    {
        string path = AuditCatalogPath(config);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        return document.RootElement.GetProperty("rows")
            .EnumerateArray()
            .Where(row => row.GetProperty("match").GetBoolean())
            .Select(row =>
            {
                string guid = row.GetProperty("native").GetProperty("guid").GetString()!;
                return new CapturedAuditRow(
                    row.GetProperty("classicCategory").GetString()!,
                    row.GetProperty("classicCaption").GetString()!,
                    $"advanced-audit.{Guid.Parse(guid).ToString("D").ToLowerInvariant()}",
                    guid);
            })
            .ToArray();
    }

    private static string AuditCatalogPath(E2EConfig config) => Path.Combine(
        config.RepoRoot,
        "docs",
        "parity",
        "oracle",
        "secpol",
        "audit-subcategories.json");

    private static bool HasEquivalentAuditAceWithFailure(string originalSddl, string editedSddl, out bool autoInheritRequired)
    {
        autoInheritRequired = false;
        try
        {
            var original = new RawSecurityDescriptor(originalSddl);
            var edited = new RawSecurityDescriptor(editedSddl);
            autoInheritRequired = edited.ControlFlags.HasFlag(ControlFlags.SystemAclAutoInheritRequired);
            QualifiedAce[] originalAces = AuditAces(original.SystemAcl);
            QualifiedAce[] editedAces = AuditAces(edited.SystemAcl);
            if (originalAces.Length != 1 || editedAces.Length != 1)
            {
                return false;
            }

            QualifiedAce before = originalAces[0];
            QualifiedAce after = editedAces[0];
            return before.GetType() == after.GetType() &&
                before.AceQualifier == after.AceQualifier &&
                before.AccessMask == after.AccessMask &&
                string.Equals(before.SecurityIdentifier.Value, after.SecurityIdentifier.Value, StringComparison.Ordinal) &&
                before.AceFlags.HasFlag(AceFlags.SuccessfulAccess) &&
                !before.AceFlags.HasFlag(AceFlags.FailedAccess) &&
                after.AceFlags == (before.AceFlags | AceFlags.FailedAccess);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static QualifiedAce[] AuditAces(RawAcl? acl)
    {
        if (acl is null)
        {
            return [];
        }

        var result = new List<QualifiedAce>();
        for (int index = 0; index < acl.Count; index++)
        {
            if (acl[index] is QualifiedAce ace && ace.AceQualifier == AceQualifier.SystemAudit)
            {
                result.Add(ace);
            }
        }

        return result.ToArray();
    }

    private static string GroupId(string group) => group.Replace('/', '-').Replace(' ', '-').ToLowerInvariant();

    private static void DismissPropertiesDialog(
        SecpolRun run,
        string checkId,
        string fixturePath,
        string after)
    {
        string beforeCancel = SecpolPolicyFixture.Hash(fixturePath);
        bool clicked = run.ClickDialogButton("SecpolPropertiesCancel");
        bool dismissed = run.WaitForDialogGone("SecpolPropertiesCancel", WaitTimeout);
        bool unchanged = SecpolPolicyFixture.Hash(fixturePath) == beforeCancel;
        E2EResults.Record(
            checkId,
            clicked && dismissed && unchanged,
            $"Properties dialog after {after}: cancel clicked={clicked}, dismissed={dismissed}, fixture unchanged={unchanged}.");
    }

    private static void AssertNoFailuresSince(int start, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private sealed record CapturedAuditRow(string Group, string Caption, string EntryId, string SubcategoryGuid);
}
