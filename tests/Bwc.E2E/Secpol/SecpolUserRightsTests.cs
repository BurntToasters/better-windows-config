using System.Text.Json;
using System.Text.Json.Nodes;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

[TestClass]
public sealed class SecpolUserRightsTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(8);
    private const string RightId = "user-rights:SeNetworkLogonRight";
    private const string SidA = "S-1-5-21-111111111-222222222-333333333-1001";
    private const string SidB = "S-1-5-21-111111111-222222222-333333333-1002";
    private const string SidNew = "S-1-5-21-111111111-222222222-333333333-3001";
    private const string Define = "SecpolUserRightsDefine";

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolUserRights_AddRemoveUndoAndApplyReadsBackAfterReopen()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-user-rights-edit");
        string fixturePath = CreateFixture(dataRoot);
        string initialHash = Hash(fixturePath);
        var pickerFixture = new Dictionary<string, string>
        {
            ["BWC_E2E_SECPOL_USER_RIGHTS_PICKER_RESULT"] = $"selected|{SidA}|Shared label;{SidNew}|Shared label",
        };

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, pickerFixture))
        {
            bool pageOpened = run.OpenUserRightsAssignment();
            bool editorOpened = pageOpened && run.SelectPolicyRow("Access this computer from the network")
                && run.ClickProperties() && run.WaitForDialog("SecpolUserRightsStatus", WaitTimeout);
            string[] initialPrincipalLabels = run.DialogListItems("SecpolUserRightsPrincipals").ToArray();
            bool duplicateNamesDisambiguated = initialPrincipalLabels.Length == 2 &&
                initialPrincipalLabels[0].Contains(SidA, StringComparison.Ordinal) &&
                initialPrincipalLabels[1].Contains(SidB, StringComparison.Ordinal);
            E2EResults.Record(
                "secpol.user-rights.editor.opens-with-separated-sources",
                editorOpened && run.DialogValue("SecpolUserRightsConfiguredValue").Contains("Shared label", StringComparison.Ordinal)
                    && run.DialogValue("SecpolUserRightsEffectiveValue").Contains("Effective label", StringComparison.Ordinal)
                    && duplicateNamesDisambiguated,
                $"Opened={editorOpened}; same-name list rows disambiguated={duplicateNamesDisambiguated}; configured='{run.DialogValue("SecpolUserRightsConfiguredValue")}', effective='{run.DialogValue("SecpolUserRightsEffectiveValue")}'.");

            bool added = editorOpened && run.ClickDialogButton("SecpolUserRightsAdd")
                && run.WaitForDialogItem("SecpolUserRightsPrincipal_" + SidNew.Replace('-', '_'), WaitTimeout);
            E2EResults.Record(
                "secpol.user-rights.picker-add-stages-exact-sid",
                added && run.DialogListItems("SecpolUserRightsPrincipals").Count == 3
                    && Hash(fixturePath) == initialHash,
                $"Add staged={added}; principal rows={run.DialogListItems("SecpolUserRightsPrincipals").Count}; fixture unchanged={Hash(fixturePath) == initialHash}.");

            bool removed = added && run.SelectUserRightsPrincipal(SidA)
                && run.ClickDialogButton("SecpolUserRightsRemove")
                && run.WaitForDialogItemGone("SecpolUserRightsPrincipal_" + SidA.Replace('-', '_'), WaitTimeout);
            bool undoRestored = removed && run.ClickDialogButton("SecpolUserRightsUndo")
                && run.WaitForDialogItem("SecpolUserRightsPrincipal_" + SidA.Replace('-', '_'), WaitTimeout)
                && run.DialogListItems("SecpolUserRightsPrincipals").Count == 2;
            E2EResults.Record(
                "secpol.user-rights.remove-undo-restores-pending-list",
                undoRestored && Hash(fixturePath) == initialHash,
                $"Remove/Undo={undoRestored}; fixture unchanged={Hash(fixturePath) == initialHash}.");

            bool restaged = undoRestored && run.ClickDialogButton("SecpolUserRightsAdd")
                && run.WaitForDialogItem("SecpolUserRightsPrincipal_" + SidNew.Replace('-', '_'), WaitTimeout)
                && run.SelectUserRightsPrincipal(SidA)
                && run.ClickDialogButton("SecpolUserRightsRemove")
                && run.WaitForDialogItemGone("SecpolUserRightsPrincipal_" + SidA.Replace('-', '_'), WaitTimeout);
            bool applied = restaged && run.ClickDialogButton("SecpolUserRightsApply")
                && run.WaitForUserRightsDialogStatus("Applied and verified", WaitTimeout)
                && run.ClickDialogButton("SecpolUserRightsOk")
                && run.WaitForDialogGone("SecpolUserRightsStatus", WaitTimeout);
            E2EResults.Record(
                "secpol.user-rights.apply-commits-only-final-sid-list",
                applied && UserRightsFixture.ReadSids(fixturePath, RightId, "configured").SequenceEqual([SidB, SidNew]),
                $"Applied={applied}; persisted configured SIDs={string.Join("|", UserRightsFixture.ReadSids(fixturePath, RightId, "configured"))}.");
        }

        bool effectiveUnchanged = UserRightsFixture.ReadSids(fixturePath, RightId, "effective").SequenceEqual([SidA, SidB]);
        E2EResults.Record(
            "secpol.user-rights.local-config-save-leaves-effective-list-separate",
            effectiveUnchanged,
            $"Effective SIDs after configured save={string.Join("|", UserRightsFixture.ReadSids(fixturePath, RightId, "effective"))}.");

        using (SecpolRun reopened = SecpolRun.Open(fixturePath, dataRoot, pickerFixture))
        {
            bool reopenedPage = reopened.OpenUserRightsAssignment();
            bool reopenedConfigured = reopenedPage && reopened.CellValue("Access this computer from the network", 1).Contains(SidB, StringComparison.Ordinal)
                && reopened.CellValue("Access this computer from the network", 1).Contains(SidNew, StringComparison.Ordinal);
            E2EResults.Record(
                "secpol.user-rights.process-reopen-shows-saved-principals",
                reopenedConfigured,
                $"After reopen configured='{reopened.CellValue("Access this computer from the network", 1)}'.");

            bool editorOpened = reopenedConfigured && reopened.SelectPolicyRow("Access this computer from the network")
                && reopened.ClickProperties() && reopened.WaitForDialog("SecpolUserRightsStatus", WaitTimeout);
            bool stagedEmpty = editorOpened && reopened.SelectUserRightsPrincipal(SidB)
                && reopened.ClickDialogButton("SecpolUserRightsRemove")
                && reopened.WaitForDialogItemGone("SecpolUserRightsPrincipal_" + SidB.Replace('-', '_'), WaitTimeout)
                && reopened.SelectUserRightsPrincipal(SidNew)
                && reopened.ClickDialogButton("SecpolUserRightsRemove")
                && reopened.WaitForDialogItemGone("SecpolUserRightsPrincipal_" + SidNew.Replace('-', '_'), WaitTimeout);
            bool emptyApplied = stagedEmpty && reopened.ClickDialogButton("SecpolUserRightsApply")
                && reopened.WaitForUserRightsDialogStatus("Applied and verified", WaitTimeout)
                && reopened.ClickDialogButton("SecpolUserRightsOk")
                && reopened.WaitForDialogGone("SecpolUserRightsStatus", WaitTimeout);
            E2EResults.Record(
                "secpol.user-rights.last-principal-to-empty-remains-configured",
                emptyApplied && UserRightsFixture.ReadConfiguredStatus(fixturePath, RightId) == "Configured"
                    && UserRightsFixture.ReadSids(fixturePath, RightId, "configured").Length == 0
                    && UserRightsFixture.ReadSids(fixturePath, RightId, "effective").SequenceEqual([SidA, SidB]),
                $"Applied empty={emptyApplied}; configured status={UserRightsFixture.ReadConfiguredStatus(fixturePath, RightId)}; effective preserved={string.Join("|", UserRightsFixture.ReadSids(fixturePath, RightId, "effective"))}.");
        }

        using (SecpolRun removeOverride = SecpolRun.Open(fixturePath, dataRoot, pickerFixture))
        {
            bool opened = removeOverride.OpenUserRightsAssignment()
                && removeOverride.SelectPolicyRow("Access this computer from the network")
                && removeOverride.ClickProperties()
                && removeOverride.WaitForDialog("SecpolUserRightsStatus", WaitTimeout);
            bool removed = opened && removeOverride.ClickDialogButton("SecpolUserRightsRemoveOverride")
                && removeOverride.ClickDialogButton("SecpolUserRightsApply")
                && removeOverride.WaitForUserRightsDialogStatus("Applied and verified", WaitTimeout)
                && removeOverride.ClickDialogButton("SecpolUserRightsOk")
                && removeOverride.WaitForDialogGone("SecpolUserRightsStatus", WaitTimeout);
            E2EResults.Record(
                "secpol.user-rights-remove-override-differs-from-empty-assignment",
                removed && UserRightsFixture.ReadConfiguredStatus(fixturePath, RightId) == "NotConfigured"
                    && UserRightsFixture.ReadSids(fixturePath, RightId, "effective").SequenceEqual([SidA, SidB]),
                $"Remove override applied={removed}; configured status={UserRightsFixture.ReadConfiguredStatus(fixturePath, RightId)}; effective preserved={string.Join("|", UserRightsFixture.ReadSids(fixturePath, RightId, "effective"))}.");
        }

        AssertNoFailuresSince(checkStart, "User Rights add/remove/apply/reopen flow failed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolUserRights_CancelledPickersDoNotDirtyOrWrite()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-user-rights-cancel");
        string fixturePath = CreateFixture(dataRoot);
        string before = Hash(fixturePath);
        var cancelFixture = new Dictionary<string, string> { ["BWC_E2E_SECPOL_USER_RIGHTS_PICKER_RESULT"] = "cancel" };

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, cancelFixture))
        {
            bool opened = run.OpenUserRightsAssignment()
                && run.SelectPolicyRow("Access this computer from the network")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolUserRightsStatus", WaitTimeout);
            int originalCount = run.DialogListItems("SecpolUserRightsPrincipals").Count;
            bool pickerCancelled = opened && run.ClickDialogButton("SecpolUserRightsAdd")
                && run.WaitForUserRightsDialogStatus("Selection canceled", WaitTimeout);
            E2EResults.Record(
                "secpol.user-rights.fixture-cancel-does-not-stage",
                pickerCancelled && run.DialogListItems("SecpolUserRightsPrincipals").Count == originalCount && Hash(fixturePath) == before,
                $"Cancelled={pickerCancelled}; rows={run.DialogListItems("SecpolUserRightsPrincipals").Count}; file unchanged={Hash(fixturePath) == before}.");
            _ = run.ClickDialogButton("SecpolUserRightsCancel");
            _ = run.WaitForDialogGone("SecpolUserRightsStatus", WaitTimeout);
        }

        using (SecpolRun native = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool opened = native.OpenUserRightsAssignment()
                && native.SelectPolicyRow("Access this computer from the network")
                && native.ClickProperties()
                && native.WaitForDialog("SecpolUserRightsStatus", WaitTimeout);
            string[] originalNativeRows = native.DialogListItems("SecpolUserRightsPrincipals").ToArray();
            nint propertiesHandleBeforePicker = native.CaptureDialogWindowContaining(
                "SecpolUserRightsStatus",
                out string propertiesCaptureDetails);
            bool mainDisabledByProperties = propertiesHandleBeforePicker != 0 && !native.IsMainWindowEnabled;
            bool pickerStarted = opened && propertiesHandleBeforePicker != 0 && native.StartDialogButtonInvoke("SecpolUserRightsAdd");
            SecpolRun.NativePropertiesChildDialogObservation picker = pickerStarted
                ? native.WaitForNativeChildDialog(propertiesHandleBeforePicker, TimeSpan.FromSeconds(10))
                : native.ObserveNativeChildDialog(propertiesHandleBeforePicker);
            bool nativeDialogShown = picker.CandidateCount > 0;
            bool pickerOwnedByProperties = !nativeDialogShown || picker.CandidateCount == 1 && picker.NativeDialogHandle != 0 &&
                picker.NativeDialogProcessMatches &&
                picker.NativeDialogClass == "#32770" &&
                picker.NativeDialogVisible && picker.NativeDialogEnabled &&
                picker.PropertiesWindowHandle == propertiesHandleBeforePicker &&
                picker.DirectOwnerHandle == propertiesHandleBeforePicker && picker.OwnerChainContainsProperties;
            bool sheetDisabledWhilePickerOpen = !nativeDialogShown || picker.NativeDialogHandle != 0 && !picker.PropertiesWindowEnabled;
            bool mainDisabledWhilePickerOpen = !nativeDialogShown || !picker.MainWindowEnabled;
            bool nativeCancelled = nativeDialogShown && native.CancelObservedNativeChildDialog(picker, TimeSpan.FromSeconds(5));
            SecpolRun.NativePropertiesChildDialogObservation pickerAfterCancel = native.ObserveNativeChildDialog(propertiesHandleBeforePicker);
            bool noNativeDialogRemains = pickerAfterCancel.CandidateCount == 0;
            if (nativeDialogShown && !noNativeDialogRemains)
            {
                E2EResults.Record(
                    "secpol.user-rights.native-picker-closed-before-uia",
                    false,
                    $"The native picker remained visible after targeted Cancel; {pickerAfterCancel.Diagnostic}");
                throw new AssertFailedException("The native picker remains open; the test will not query UIA while it is modal.");
            }
            bool outerEditorOpen = native.WaitForDialog("SecpolUserRightsStatus", WaitTimeout)
                && native.DialogControlEnabled("SecpolUserRightsCancel");
            bool applyRemainsDisabled = native.DialogControlDisabled("SecpolUserRightsApply");
            bool sheetRestoredAfterCancel = native.IsUserRightsPropertiesWindowEnabled(propertiesHandleBeforePicker);
            bool mainRemainsModalUntilSheetCloses = !native.IsMainWindowEnabled;
            string[] rowsAfterNativeCancel = native.DialogListItems("SecpolUserRightsPrincipals").ToArray();
            bool stagedPrincipalsUnchanged = originalNativeRows.SequenceEqual(rowsAfterNativeCancel, StringComparer.Ordinal);
            bool fixtureUnchangedAfterNativeCancel = Hash(fixturePath) == before;
            E2EResults.Record(
                "secpol.user-rights.native-picker-is-owned-by-properties-sheet",
                nativeDialogShown && pickerOwnedByProperties,
                $"Native shown={nativeDialogShown}; properties HWND=0x{propertiesHandleBeforePicker.ToInt64():X}; " +
                    $"dialog HWND=0x{picker.NativeDialogHandle.ToInt64():X}; direct owner=0x{picker.DirectOwnerHandle.ToInt64():X}; " +
                    $"owner chain includes sheet={picker.OwnerChainContainsProperties}; dialog title='{picker.NativeDialogTitle}'; " +
                    $"marker captured before launch: {propertiesCaptureDetails}; visible/enabled={picker.NativeDialogVisible}/{picker.NativeDialogEnabled}; " +
                    $"no native dialog remains after Cancel={noNativeDialogRemains}; {picker.Diagnostic}");
            E2EResults.Record(
                "secpol.user-rights.native-picker-nests-modally",
                mainDisabledByProperties && nativeDialogShown && sheetDisabledWhilePickerOpen && mainDisabledWhilePickerOpen,
                $"Main was disabled before picker={mainDisabledByProperties}; sheet disabled while picker={sheetDisabledWhilePickerOpen}; " +
                    $"main disabled while picker={mainDisabledWhilePickerOpen}; sheet HWND=0x{picker.PropertiesWindowHandle.ToInt64():X}; " +
                    $"dialog HWND=0x{picker.NativeDialogHandle.ToInt64():X}.");
            E2EResults.Record(
                "secpol.user-rights.native-picker-cancel-closes-it",
                nativeCancelled,
                $"Native dialog shown={nativeDialogShown}; Cancel closed it={nativeCancelled}; status='{native.UserRightsDialogStatus}'; " +
                    $"fixture unchanged={fixtureUnchangedAfterNativeCancel}.");
            E2EResults.Record(
                "secpol.user-rights.native-picker-cancel-keeps-dialog-and-file",
                nativeCancelled && outerEditorOpen && applyRemainsDisabled &&
                    sheetRestoredAfterCancel && mainRemainsModalUntilSheetCloses && stagedPrincipalsUnchanged && fixtureUnchangedAfterNativeCancel,
                $"Outer editor remains open={outerEditorOpen}; sheet re-enabled after Cancel={sheetRestoredAfterCancel}; " +
                    $"main remains modal={mainRemainsModalUntilSheetCloses}; Apply disabled={applyRemainsDisabled}; " +
                    $"principal rows unchanged={stagedPrincipalsUnchanged}; fixture unchanged={fixtureUnchangedAfterNativeCancel}; " +
                    $"rows before='{string.Join("|", originalNativeRows)}'; after='{string.Join("|", rowsAfterNativeCancel)}'.");
            _ = native.ClickDialogButton("SecpolUserRightsCancel");
            bool propertiesClosed = native.WaitForDialogGone("SecpolUserRightsStatus", WaitTimeout);
            bool mainEnabledAfterSheetClose = propertiesClosed && ControlTestSupport.WaitUntil(
                () => native.IsMainWindowEnabled,
                TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "secpol.user-rights.main-window-restored-after-properties-close",
                propertiesClosed && mainEnabledAfterSheetClose,
                $"Properties closed={propertiesClosed}; main enabled after close={mainEnabledAfterSheetClose}.");
        }

        AssertNoFailuresSince(checkStart, "User Rights picker cancellation flow failed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolUserRights_PostWriteReadbackFailureLocksSheetUntilCancel() =>
        RunUserRightsLockoutScenario(
            "readback-lockout",
            "BWC_E2E_SECPOL_FIXTURE_FAIL_READBACK_AFTER_WRITE",
            "could not verify",
            "secpol.user-rights.readback-lockout");

    private static void RunUserRightsLockoutScenario(
        string dataRootSuffix,
        string environmentVariable,
        string expectedStatus,
        string checkPrefix)
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-user-rights-" + dataRootSuffix);
        string fixturePath = CreateFixture(dataRoot);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [environmentVariable] = "1",
        };
        string hashAfterApply = string.Empty;

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, environment))
        {
            bool editorOpened = run.OpenUserRightsAssignment()
                && run.SelectPolicyRow("Access this computer from the network")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolUserRightsStatus", WaitTimeout);
            bool staged = editorOpened
                && run.SelectUserRightsPrincipal(SidA)
                && run.ClickDialogButton("SecpolUserRightsRemove")
                && run.WaitForDialogItemGone("SecpolUserRightsPrincipal_" + SidA.Replace('-', '_'), WaitTimeout);
            bool readbackFailed = staged
                && run.ClickDialogButton("SecpolUserRightsApply")
                && run.WaitForUserRightsDialogStatus(expectedStatus, WaitTimeout);
            bool settled = readbackFailed && ControlTestSupport.WaitUntil(() => UserRightsEditorLocked(run), WaitTimeout);
            string status = run.UserRightsDialogStatus;
            bool unverified = !status.Contains("Applied and verified", StringComparison.OrdinalIgnoreCase)
                && !status.Contains("Fixture", StringComparison.Ordinal)
                && status.Contains(expectedStatus, StringComparison.OrdinalIgnoreCase);
            bool unknownValues = string.Equals(run.DialogValue("SecpolUserRightsConfiguredValue"), "Unknown", StringComparison.Ordinal)
                && string.Equals(run.DialogValue("SecpolUserRightsEffectiveValue"), "Unknown", StringComparison.Ordinal);
            bool rowsCleared = run.DialogListItems("SecpolUserRightsPrincipals").Count == 0;
            long revision = SecpolPolicyFixture.Revision(fixturePath);
            bool durable = revision == 2
                && UserRightsFixture.ReadSids(fixturePath, RightId, "configured").SequenceEqual([SidB])
                && UserRightsFixture.ReadSids(fixturePath, RightId, "effective").SequenceEqual([SidA, SidB])
                && SecpolPolicyFixture.OperationCount(fixturePath) == 1;
            E2EResults.Record(
                checkPrefix,
                editorOpened && staged && readbackFailed && settled && unverified && unknownValues && rowsCleared && durable,
                $"Opened={editorOpened}; staged={staged}; status='{status}'; verified success shown={status.Contains("Applied and verified", StringComparison.OrdinalIgnoreCase)}; configured='{run.DialogValue("SecpolUserRightsConfiguredValue")}', effective='{run.DialogValue("SecpolUserRightsEffectiveValue")}'; rows={run.DialogListItems("SecpolUserRightsPrincipals").Count}; revision={revision}, operations={SecpolPolicyFixture.OperationCount(fixturePath)}.");
            hashAfterApply = Hash(fixturePath);
            bool cancelled = run.DialogControlVisible("SecpolUserRightsCancel")
                && run.DialogButtonEnabled("SecpolUserRightsCancel")
                && run.ClickDialogButton("SecpolUserRightsCancel")
                && run.WaitForDialogGone("SecpolUserRightsStatus", WaitTimeout);
            E2EResults.Record(
                checkPrefix + ".cancel-closes",
                cancelled,
                $"Cancel closed the locked sheet without another write: {cancelled}.");
            bool sameProcessRefresh = cancelled && ControlTestSupport.WaitUntil(
                () =>
                {
                    string configured = run.CellValue("Access this computer from the network", 1);
                    string effective = run.CellValue("Access this computer from the network", 2);
                    return string.Equals(configured, "Shared label", StringComparison.Ordinal)
                        && effective.Contains(SidA, StringComparison.Ordinal)
                        && effective.Contains(SidB, StringComparison.Ordinal);
                },
                WaitTimeout);
            E2EResults.Record(
                checkPrefix + ".same-process-refresh",
                sameProcessRefresh,
                $"After Cancel, the same process showed configured='{run.CellValue("Access this computer from the network", 1)}', effective='{run.CellValue("Access this computer from the network", 2)}' from a fresh page read.");
        }

        bool noSecondWrite = string.Equals(hashAfterApply, Hash(fixturePath), StringComparison.Ordinal)
            && SecpolPolicyFixture.Revision(fixturePath) == 2
            && SecpolPolicyFixture.OperationCount(fixturePath) == 1;
        E2EResults.Record(
            checkPrefix + ".no-second-write",
            noSecondWrite,
            $"Fixture bytes after Cancel match the post-apply bytes={string.Equals(hashAfterApply, Hash(fixturePath), StringComparison.Ordinal)}; revision={SecpolPolicyFixture.Revision(fixturePath)}, operations={SecpolPolicyFixture.OperationCount(fixturePath)}.");
        AssertNoFailuresSince(checkStart, $"{checkPrefix} lockout failed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolUserRights_CompleteResultWithMissingChangedEntryDoesNotVerify() =>
        RunUserRightsLockoutScenario(
            "unverified-changed-entry",
            "BWC_E2E_SECPOL_FIXTURE_OMIT_CHANGED_ENTRY_AFTER_WRITE",
            "could not verify",
            "secpol.user-rights.complete-missing-entry");

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolUserRights_NoWriteAccessDeniedKeepsDraftAndApplyRetry()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-user-rights-no-write-denial");
        string fixturePath = CreateFixture(dataRoot);
        string before = Hash(fixturePath);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BWC_E2E_SECPOL_FIXTURE_FAIL_APPLY_ACCESS_DENIED"] = "1",
        };

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, environment))
        {
            bool editorOpened = run.OpenUserRightsAssignment()
                && run.SelectPolicyRow("Access this computer from the network")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolUserRightsStatus", WaitTimeout);
            bool staged = editorOpened
                && run.SelectUserRightsPrincipal(SidA)
                && run.ClickDialogButton("SecpolUserRightsRemove")
                && run.WaitForDialogItemGone("SecpolUserRightsPrincipal_" + SidA.Replace('-', '_'), WaitTimeout);
            bool denied = staged
                && run.ClickDialogButton("SecpolUserRightsApply")
                && run.WaitForUserRightsDialogStatus("Access was denied", WaitTimeout);
            bool editableAfterDenial = denied && ControlTestSupport.WaitUntil(
                () => run.DialogControlVisible("SecpolUserRightsApply")
                    && run.DialogButtonEnabled("SecpolUserRightsApply")
                    && run.DialogControlVisible("SecpolUserRightsAdd")
                    && run.DialogControlEnabled("SecpolUserRightsAdd")
                    && run.DialogControlEnabled("SecpolUserRightsUndo")
                    && run.DialogButtonEnabled("SecpolUserRightsCancel")
                    && run.DialogControlVisible("SecpolUserRightsPrincipals")
                    && run.DialogControlEnabled("SecpolUserRightsPrincipals"),
                WaitTimeout);
            string status = run.UserRightsDialogStatus;
            IReadOnlyList<string> draftRows = run.DialogListItems("SecpolUserRightsPrincipals");
            bool draftRetained = draftRows.Count == 1
                && string.Equals(draftRows[0], "Shared label", StringComparison.Ordinal)
                && !string.Equals(run.DialogValue("SecpolUserRightsConfiguredValue"), "Unknown", StringComparison.Ordinal);
            bool sentenceOnly = !status.Contains("AccessDenied", StringComparison.Ordinal)
                && !status.Contains("Applied and verified", StringComparison.OrdinalIgnoreCase);
            bool noWrite = string.Equals(before, Hash(fixturePath), StringComparison.Ordinal)
                && SecpolPolicyFixture.Revision(fixturePath) == 1
                && SecpolPolicyFixture.OperationCount(fixturePath) == 0;
            E2EResults.Record(
                "secpol.user-rights.no-write-denial-keeps-retry",
                editorOpened && staged && denied && editableAfterDenial && draftRetained && sentenceOnly && noWrite,
                $"Opened={editorOpened}; staged={staged}; status='{status}'; draft rows='{string.Join("|", draftRows)}'; Apply enabled={run.DialogButtonEnabled("SecpolUserRightsApply")}; Cancel enabled={run.DialogButtonEnabled("SecpolUserRightsCancel")}; fixture unchanged={string.Equals(before, Hash(fixturePath), StringComparison.Ordinal)}, revision={SecpolPolicyFixture.Revision(fixturePath)}, operations={SecpolPolicyFixture.OperationCount(fixturePath)}.");
            _ = run.ClickDialogButton("SecpolUserRightsCancel");
            _ = run.WaitForDialogGone("SecpolUserRightsStatus", WaitTimeout);
        }

        AssertNoFailuresSince(checkStart, "A no-write User Rights denial was locked out or lost its draft.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolUserRights_AddKeepsAccountsThatHaveTheRightNow()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-user-rights-current-holders");
        string fixturePath = UserRightsFixture.Create(dataRoot, RightId, configuredSids: null, effectiveSids: [SidA, SidB]);
        string before = Hash(fixturePath);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, PickerResult($"{SidNew}|New account")))
        {
            bool opened = OpenRight(run);
            string[] startRows = [.. run.DialogListItems("SecpolUserRightsPrincipals")];
            bool startsWithHolders = startRows.Length == 2 &&
                startRows.Any(row => row.Contains(SidA, StringComparison.Ordinal)) &&
                startRows.Any(row => row.Contains(SidB, StringComparison.Ordinal));
            E2EResults.Record(
                "secpol.user-rights.undefined-right-opens-with-current-holders",
                opened && startsWithHolders && run.DialogControlDisabled("SecpolUserRightsApply") &&
                    run.DialogControlDisabled("SecpolUserRightsRemoveOverride") &&
                    run.DialogControlVisible(Define) && !run.DialogToggleValue(Define),
                $"Opened={opened}; rows='{string.Join("|", startRows)}'; Apply enabled={run.DialogButtonEnabled("SecpolUserRightsApply")}; Define ticked={run.DialogToggleValue(Define)}.");

            bool added = opened && run.ClickDialogButton("SecpolUserRightsAdd") && run.WaitForDialogItem(PrincipalId(SidNew), WaitTimeout);
            bool editTicksDefine = added && run.DialogToggleValue(Define);
            bool undone = added && run.ClickDialogButton("SecpolUserRightsUndo") && run.WaitForDialogItemGone(PrincipalId(SidNew), WaitTimeout);
            string[] undoneRows = [.. run.DialogListItems("SecpolUserRightsPrincipals")];
            E2EResults.Record(
                "secpol.user-rights.undefined-right-undo-goes-back-to-current-holders",
                undone && editTicksDefine && startRows.Length > 0 && startRows.SequenceEqual(undoneRows, StringComparer.Ordinal) &&
                    run.DialogControlDisabled("SecpolUserRightsApply") && !run.DialogToggleValue(Define) && Hash(fixturePath) == before,
                $"Added={added}; edit ticked Define={editTicksDefine}; undone={undone}; rows='{string.Join("|", undoneRows)}'; fixture unchanged={Hash(fixturePath) == before}.");

            bool applied = run.ClickDialogButton("SecpolUserRightsAdd") && run.WaitForDialogItem(PrincipalId(SidNew), WaitTimeout)
                && run.ClickDialogButton("SecpolUserRightsApply")
                && run.WaitForUserRightsDialogStatus("Applied and verified", WaitTimeout);
            string[] saved = UserRightsFixture.ReadSids(fixturePath, RightId, "configured");
            E2EResults.Record(
                "secpol.user-rights.add-to-undefined-right-saves-all-holders",
                applied && saved.Order(StringComparer.Ordinal).SequenceEqual([SidA, SidB, SidNew]),
                $"Applied={applied}; saved SIDs='{string.Join("|", saved)}'; expected the two current holders and the new account.");
            _ = run.ClickDialogButton("SecpolUserRightsCancel");
            _ = run.WaitForDialogGone("SecpolUserRightsStatus", WaitTimeout);
        }

        AssertNoFailuresSince(checkStart, "Adding an account to a right without a local override dropped its current holders.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolUserRights_NewHolderIsNotLostBySave()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-user-rights-new-holder");
        string fixturePath = UserRightsFixture.Create(dataRoot, RightId, configuredSids: null, effectiveSids: [SidA]);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, PickerResult($"{SidNew}|New account")))
        {
            // Another program gives the right to an account. The local policy does not change.
            bool staged = OpenRight(run) && run.ClickDialogButton("SecpolUserRightsAdd") &&
                run.WaitForDialogItem(PrincipalId(SidNew), WaitTimeout);
            UserRightsFixture.SetEffective(fixturePath, RightId, [SidA, SidB]);
            string changed = Hash(fixturePath);
            bool refused = staged && run.ClickDialogButton("SecpolUserRightsApply") &&
                run.WaitForUserRightsDialogStatus("changed since it was read", WaitTimeout);
            string status = run.UserRightsDialogStatus;
            string[] rows = [.. run.DialogListItems("SecpolUserRightsPrincipals")];
            E2EResults.Record(
                "secpol.user-rights.new-holder-refuses-save",
                refused && Hash(fixturePath) == changed && rows.Length == 2 &&
                    rows.Any(row => row.Contains(SidA, StringComparison.Ordinal)) &&
                    rows.Any(row => row.Contains(SidB, StringComparison.Ordinal)) &&
                    run.DialogControlDisabled("SecpolUserRightsApply"),
                $"Staged={staged}; refused={refused}; status='{status}'; fixture unchanged={Hash(fixturePath) == changed}; rows='{string.Join("|", rows)}'; saved='{string.Join("|", UserRightsFixture.ReadSids(fixturePath, RightId, "configured"))}'.");

            bool applied = refused && run.ClickDialogButton("SecpolUserRightsAdd") && run.WaitForDialogItem(PrincipalId(SidNew), WaitTimeout)
                && run.ClickDialogButton("SecpolUserRightsApply")
                && run.WaitForUserRightsDialogStatus("Applied and verified", WaitTimeout);
            string[] saved = UserRightsFixture.ReadSids(fixturePath, RightId, "configured");
            E2EResults.Record(
                "secpol.user-rights.next-save-keeps-new-holder",
                applied && saved.Order(StringComparer.Ordinal).SequenceEqual([SidA, SidB, SidNew]),
                $"Applied={applied}; saved SIDs='{string.Join("|", saved)}'; expected the two holders and the added account.");
            _ = run.ClickDialogButton("SecpolUserRightsCancel");
            _ = run.WaitForDialogGone("SecpolUserRightsStatus", WaitTimeout);
        }

        AssertNoFailuresSince(checkStart, "A save took the right from an account that got it while the page was open.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolUserRights_UnknownHoldersAskBeforeFirstSave()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-user-rights-unknown-holders");
        string fixturePath = UserRightsFixture.Create(dataRoot, RightId, configuredSids: null, effectiveSids: null);
        string before = Hash(fixturePath);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, PickerResult($"{SidNew}|New account")))
        {
            bool opened = OpenRight(run);
            string openStatus = run.UserRightsDialogStatus;
            E2EResults.Record(
                "secpol.user-rights.unknown-holders-are-said",
                opened && openStatus.Contains("not known", StringComparison.OrdinalIgnoreCase) &&
                    run.DialogListItems("SecpolUserRightsPrincipals").Count == 0,
                $"Opened={opened}; status='{openStatus}'.");

            bool asked = opened && run.ClickDialogButton("SecpolUserRightsAdd") && run.WaitForDialogItem(PrincipalId(SidNew), WaitTimeout)
                && run.ClickDialogButton("SecpolUserRightsApply") && run.WaitForDialog("DialogMessage", WaitTimeout);
            string question = asked ? run.DialogValue("DialogMessage") : string.Empty;
            bool refused = asked && run.ClickDialogButton("DialogSecondary") && run.WaitForDialogGone("DialogMessage", WaitTimeout)
                && ControlTestSupport.WaitUntil(() => run.DialogButtonEnabled("SecpolUserRightsApply"), WaitTimeout);
            E2EResults.Record(
                "secpol.user-rights.unknown-holders-no-saves-nothing",
                refused && Hash(fixturePath) == before && run.DialogListItems("SecpolUserRightsPrincipals").Count == 1,
                $"Asked={asked}; question='{question}'; No kept the draft={refused}; fixture unchanged={Hash(fixturePath) == before}.");

            bool confirmed = refused && run.ClickDialogButton("SecpolUserRightsApply") && run.WaitForDialog("DialogMessage", WaitTimeout)
                && run.ClickDialogButton("DialogPrimary")
                && run.WaitForUserRightsDialogStatus("Applied and verified", WaitTimeout);
            E2EResults.Record(
                "secpol.user-rights.unknown-holders-yes-saves",
                confirmed && UserRightsFixture.ReadSids(fixturePath, RightId, "configured").SequenceEqual([SidNew]),
                $"Yes saved={confirmed}; saved SIDs='{string.Join("|", UserRightsFixture.ReadSids(fixturePath, RightId, "configured"))}'.");

            bool secondSave = confirmed && run.SelectUserRightsPrincipal(SidNew) && run.ClickDialogButton("SecpolUserRightsRemove")
                && run.WaitForDialogItemGone(PrincipalId(SidNew), WaitTimeout) && run.ClickDialogButton("SecpolUserRightsApply")
                && run.WaitForUserRightsDialogStatus("Applied and verified", WaitTimeout);
            E2EResults.Record(
                "secpol.user-rights.defined-right-saves-without-a-question",
                secondSave && UserRightsFixture.ReadConfiguredStatus(fixturePath, RightId) == "Configured" &&
                    UserRightsFixture.ReadSids(fixturePath, RightId, "configured").Length == 0,
                $"The second save of the defined right finished without a question: {secondSave}.");
            _ = run.ClickDialogButton("SecpolUserRightsCancel");
            _ = run.WaitForDialogGone("SecpolUserRightsStatus", WaitTimeout);
        }

        AssertNoFailuresSince(checkStart, "A right with unknown holders was saved without a question.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolUserRights_DefineForNobodyIsSavedAsEmptyList()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-user-rights-define-for-nobody");
        string fixturePath = UserRightsFixture.Create(dataRoot, RightId, configuredSids: null, effectiveSids: []);
        string before = Hash(fixturePath);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool opened = OpenRight(run);
            bool clean = opened && run.DialogControlEnabled(Define) && !run.DialogToggleValue(Define) &&
                run.DialogControlDisabled("SecpolUserRightsApply");
            bool ticked = clean && run.SetDialogToggle(Define, isChecked: true) &&
                ControlTestSupport.WaitUntil(() => run.DialogButtonEnabled("SecpolUserRightsApply"), WaitTimeout);
            bool cleared = ticked && run.SetDialogToggle(Define, isChecked: false) &&
                ControlTestSupport.WaitUntil(() => run.DialogControlDisabled("SecpolUserRightsApply"), WaitTimeout);
            E2EResults.Record(
                "secpol.user-rights.define-box-is-a-change-and-can-be-taken-back",
                cleared && Hash(fixturePath) == before,
                $"Opened={opened}; clean start={clean}; ticking made a change={ticked}; clearing took it back={cleared}.");

            bool applied = cleared && run.SetDialogToggle(Define, isChecked: true)
                && run.ClickDialogButton("SecpolUserRightsApply")
                && run.WaitForUserRightsDialogStatus("Applied and verified", WaitTimeout);
            bool shownAsDefined = applied && ControlTestSupport.WaitUntil(
                () => run.DialogToggleValue(Define) && run.DialogControlEnabled("SecpolUserRightsRemoveOverride"),
                WaitTimeout);
            E2EResults.Record(
                "secpol.user-rights.define-for-nobody-is-saved",
                applied && shownAsDefined && UserRightsFixture.ReadConfiguredStatus(fixturePath, RightId) == "Configured" &&
                    UserRightsFixture.ReadSids(fixturePath, RightId, "configured").Length == 0,
                $"Applied={applied}; shown as defined={shownAsDefined}; saved status={UserRightsFixture.ReadConfiguredStatus(fixturePath, RightId)}.");
            _ = run.ClickDialogButton("SecpolUserRightsCancel");
            _ = run.WaitForDialogGone("SecpolUserRightsStatus", WaitTimeout);
        }

        AssertNoFailuresSince(checkStart, "A user right could not be defined for nobody.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolUserRights_PickedNameWithoutSidAddsNothing()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-user-rights-name-without-sid");
        string fixturePath = CreateFixture(dataRoot);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, PickerResult($"{SidNew}|Good account;|Nameless group")))
        {
            bool refused = OpenRight(run) && run.ClickDialogButton("SecpolUserRightsAdd")
                && run.WaitForUserRightsDialogStatus("Nameless group", WaitTimeout);
            E2EResults.Record(
                "secpol.user-rights.picked-name-without-sid-adds-nothing",
                refused && run.DialogListItems("SecpolUserRightsPrincipals").Count == 2 &&
                    run.DialogControlDisabled("SecpolUserRightsApply"),
                $"Status names the account={refused}; status='{run.UserRightsDialogStatus}'; rows='{string.Join("|", run.DialogListItems("SecpolUserRightsPrincipals"))}'; Apply enabled={run.DialogButtonEnabled("SecpolUserRightsApply")}.");

            // The sheet must also not write the good account with the next edit.
            bool saved = refused && run.SelectUserRightsPrincipal(SidA) && run.ClickDialogButton("SecpolUserRightsRemove")
                && run.WaitForDialogItemGone(PrincipalId(SidA), WaitTimeout) && run.ClickDialogButton("SecpolUserRightsApply")
                && run.WaitForUserRightsDialogStatus("Applied and verified", WaitTimeout);
            E2EResults.Record(
                "secpol.user-rights.next-save-has-no-unseen-account",
                saved && UserRightsFixture.ReadSids(fixturePath, RightId, "configured").SequenceEqual([SidB]),
                $"Saved={saved}; saved SIDs='{string.Join("|", UserRightsFixture.ReadSids(fixturePath, RightId, "configured"))}'.");
            _ = run.ClickDialogButton("SecpolUserRightsCancel");
            _ = run.WaitForDialogGone("SecpolUserRightsStatus", WaitTimeout);
        }

        AssertNoFailuresSince(checkStart, "A picked account without a SID left other accounts in the draft.");
    }

    private static bool OpenRight(SecpolRun run) =>
        run.OpenUserRightsAssignment()
        && run.SelectPolicyRow("Access this computer from the network")
        && run.ClickProperties()
        && run.WaitForDialog("SecpolUserRightsStatus", WaitTimeout);

    private static Dictionary<string, string> PickerResult(string accounts) => new(StringComparer.Ordinal)
    {
        ["BWC_E2E_SECPOL_USER_RIGHTS_PICKER_RESULT"] = "selected|" + accounts,
    };

    private static string PrincipalId(string sid) => "SecpolUserRightsPrincipal_" + sid.Replace('-', '_');

    private static bool UserRightsEditorLocked(SecpolRun run) =>
        run.DialogControlVisible("SecpolUserRightsCancel")
        && run.DialogButtonEnabled("SecpolUserRightsCancel")
        && run.DialogControlVisible("SecpolUserRightsApply")
        && run.DialogControlDisabled("SecpolUserRightsApply")
        && run.DialogControlVisible("SecpolUserRightsAdd")
        && run.DialogControlDisabled("SecpolUserRightsAdd")
        && run.DialogControlVisible("SecpolUserRightsRemove")
        && run.DialogControlDisabled("SecpolUserRightsRemove")
        && run.DialogControlVisible("SecpolUserRightsUndo")
        && run.DialogControlDisabled("SecpolUserRightsUndo")
        && run.DialogControlVisible("SecpolUserRightsRemoveOverride")
        && run.DialogControlDisabled("SecpolUserRightsRemoveOverride")
        && run.DialogControlVisible("SecpolUserRightsPrincipals")
        && run.DialogControlDisabled("SecpolUserRightsPrincipals");

    private static string CreateFixture(string dataRoot) => UserRightsFixture.Create(dataRoot, RightId, [SidA, SidB], [SidA, SidB]);

    private static string Hash(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));

    private static void AssertNoFailuresSince(int checkStart, string message)
    {
        if (E2EResults.FailedChecksSince(checkStart).Count > 0)
        {
            throw new AssertFailedException(message);
        }
    }
}

internal static class UserRightsFixture
{
    /// <summary>
    /// Writes one right. Without a configured list the right has no local override. Without an effective list the fixture
    /// says that Windows gave none.
    /// </summary>
    internal static string Create(string dataRoot, string entryId, string[]? configuredSids, string[]? effectiveSids)
    {
        Directory.CreateDirectory(dataRoot);
        string path = Path.Combine(dataRoot, "security-policy.json");
        JsonObject document = new()
        {
            ["schemaVersion"] = 1,
            ["family"] = "UserRights",
            ["revision"] = 1,
            ["entries"] = new JsonArray
            {
                Entry(entryId, configuredSids, effectiveSids),
            },
        };
        File.WriteAllText(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return path;
    }

    /// <summary>Changes who has the right in Windows. The local policy and its revision stay as they are.</summary>
    internal static void SetEffective(string path, string entryId, string[] sids)
    {
        JsonObject document = JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();
        JsonObject entry = document["entries"]!.AsArray().Select(node => node!.AsObject())
            .First(node => string.Equals(node["id"]?.GetValue<string>(), entryId, StringComparison.Ordinal));
        entry["effective"] = Value("availability", "Available", sids, "Effective label");
        File.WriteAllText(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    internal static string[] ReadSids(string path, string entryId, string source)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement entry = document.RootElement.GetProperty("entries").EnumerateArray()
            .First(item => item.GetProperty("id").GetString() == entryId);
        JsonElement value = entry.GetProperty(source);
        if (source == "configured" && value.GetProperty("status").GetString() != "Configured") return [];
        if (source == "effective" && value.GetProperty("availability").GetString() != "Available") return [];
        return value.GetProperty("principals").EnumerateArray()
            .Select(principal => principal.GetProperty("sid").GetString() ?? string.Empty)
            .ToArray();
    }

    internal static string ReadConfiguredStatus(string path, string entryId)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement entry = document.RootElement.GetProperty("entries").EnumerateArray()
            .First(item => item.GetProperty("id").GetString() == entryId);
        return entry.GetProperty("configured").GetProperty("status").GetString() ?? string.Empty;
    }

    private static JsonObject Entry(string id, string[]? configuredSids, string[]? effectiveSids) => new()
    {
        ["id"] = id,
        ["kind"] = "PrincipalList",
        ["constraint"] = new JsonObject { ["kind"] = "PrincipalList", ["minimumCount"] = 0, ["maximumCount"] = null },
        ["configured"] = Value("status", configuredSids is null ? "NotConfigured" : "Configured", configuredSids, "Shared label"),
        ["effective"] = Value("availability", effectiveSids is null ? "Unknown" : "Available", effectiveSids, "Effective label"),
    };

    private static JsonObject Value(string stateName, string state, string[]? sids, string label)
    {
        var value = new JsonObject { [stateName] = state, ["kind"] = "PrincipalList" };
        if (sids is not null)
        {
            value["principals"] = new JsonArray(sids.Select(sid => Principal(sid, label)).ToArray<JsonNode?>());
        }

        return value;
    }

    private static JsonObject Principal(string sid, string displayName) => new() { ["sid"] = sid, ["displayName"] = displayName };
}
