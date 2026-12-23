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
            bool safeUnavailable = opened && pickerStarted && !nativeDialogShown &&
                native.UserRightsDialogStatus.Contains("unavailable", StringComparison.OrdinalIgnoreCase);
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
                safeUnavailable || nativeDialogShown && pickerOwnedByProperties,
                $"Native shown={nativeDialogShown}; properties HWND=0x{propertiesHandleBeforePicker.ToInt64():X}; " +
                    $"dialog HWND=0x{picker.NativeDialogHandle.ToInt64():X}; direct owner=0x{picker.DirectOwnerHandle.ToInt64():X}; " +
                    $"owner chain includes sheet={picker.OwnerChainContainsProperties}; dialog title='{picker.NativeDialogTitle}'; " +
                    $"marker captured before launch: {propertiesCaptureDetails}; visible/enabled={picker.NativeDialogVisible}/{picker.NativeDialogEnabled}; " +
                    $"no native dialog remains after Cancel={noNativeDialogRemains}; {picker.Diagnostic}");
            E2EResults.Record(
                "secpol.user-rights.native-picker-nests-modally",
                mainDisabledByProperties && (safeUnavailable || nativeDialogShown && sheetDisabledWhilePickerOpen && mainDisabledWhilePickerOpen),
                $"Main was disabled before picker={mainDisabledByProperties}; sheet disabled while picker={sheetDisabledWhilePickerOpen}; " +
                    $"main disabled while picker={mainDisabledWhilePickerOpen}; sheet HWND=0x{picker.PropertiesWindowHandle.ToInt64():X}; " +
                    $"dialog HWND=0x{picker.NativeDialogHandle.ToInt64():X}.");
            E2EResults.Record(
                "secpol.user-rights.native-picker-cancel-is-safe-when-available",
                nativeCancelled || safeUnavailable,
                $"Native dialog shown={nativeDialogShown}; Cancel closed it={nativeCancelled}; picker unavailable={safeUnavailable}; " +
                    $"fixture unchanged={fixtureUnchangedAfterNativeCancel}.");
            E2EResults.Record(
                "secpol.user-rights.native-picker-cancel-keeps-dialog-and-file",
                (nativeCancelled || safeUnavailable) && outerEditorOpen && applyRemainsDisabled &&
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
            "FixtureReadbackFailed",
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
                && run.WaitForUserRightsDialogStatus("AccessDenied", WaitTimeout);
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
            bool nativeCodePreserved = status.Contains("AccessDenied", StringComparison.Ordinal)
                && !status.Contains("Applied and verified", StringComparison.OrdinalIgnoreCase);
            bool noWrite = string.Equals(before, Hash(fixturePath), StringComparison.Ordinal)
                && SecpolPolicyFixture.Revision(fixturePath) == 1
                && SecpolPolicyFixture.OperationCount(fixturePath) == 0;
            E2EResults.Record(
                "secpol.user-rights.no-write-denial-keeps-retry",
                editorOpened && staged && denied && editableAfterDenial && draftRetained && nativeCodePreserved && noWrite,
                $"Opened={editorOpened}; staged={staged}; status='{status}'; draft rows='{string.Join("|", draftRows)}'; Apply enabled={run.DialogButtonEnabled("SecpolUserRightsApply")}; Cancel enabled={run.DialogButtonEnabled("SecpolUserRightsCancel")}; fixture unchanged={string.Equals(before, Hash(fixturePath), StringComparison.Ordinal)}, revision={SecpolPolicyFixture.Revision(fixturePath)}, operations={SecpolPolicyFixture.OperationCount(fixturePath)}.");
            _ = run.ClickDialogButton("SecpolUserRightsCancel");
            _ = run.WaitForDialogGone("SecpolUserRightsStatus", WaitTimeout);
        }

        AssertNoFailuresSince(checkStart, "A no-write User Rights denial was locked out or lost its draft.");
    }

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

    private static string CreateFixture(string dataRoot) => UserRightsFixture.Create(dataRoot, RightId, [SidA, SidB]);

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
    internal static string Create(string dataRoot, string entryId, string[] configuredSids)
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
                Entry(entryId, "Configured", configuredSids),
            },
        };
        File.WriteAllText(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return path;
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

    private static JsonObject Entry(string id, string configuredStatus, IEnumerable<string> configuredSids) => new()
    {
        ["id"] = id,
        ["kind"] = "PrincipalList",
        ["constraint"] = new JsonObject { ["kind"] = "PrincipalList", ["minimumCount"] = 0, ["maximumCount"] = null },
        ["configured"] = new JsonObject
        {
            ["status"] = configuredStatus,
            ["kind"] = "PrincipalList",
            ["principals"] = new JsonArray(configuredSids.Select(sid => Principal(sid, "Shared label")).ToArray<JsonNode?>()),
        },
        ["effective"] = new JsonObject
        {
            ["availability"] = "Available",
            ["kind"] = "PrincipalList",
            ["principals"] = new JsonArray(configuredSids.Select(sid => Principal(sid, "Effective label")).ToArray<JsonNode?>()),
        },
    };

    private static JsonObject Principal(string sid, string displayName) => new() { ["sid"] = sid, ["displayName"] = displayName };
}
