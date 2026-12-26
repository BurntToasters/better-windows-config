#if BWC_E2E
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Bwc.E2E.ImportExport;
using Bwc.Gpo.Pol;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.PublicKey;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>UI E2E checks for the classic Local GPO recovery-agent file wizard.</summary>
[TestClass]
public sealed class SecpolPublicKeyUiTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly string[] RootRows =
    [
        "Encrypting File System",
        "Data Protection",
        "BitLocker Drive Encryption",
        "Certificate Services Client - Certificate Enrollment Policy",
        "Certificate Path Validation Settings",
        "Certificate Services Client - Auto-Enrollment",
    ];

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task PublicKeyUi_ClassicCerWizardStagesAndAppliesOnlyTheSandboxCertificate()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-public-key-ui");
        SecpolPublicKeyFixture.Paths fixture = SecpolPublicKeyFixture.Create(dataRoot);
        string before = SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath);
        using X509Certificate2 expectedCertificate = X509CertificateLoader.LoadCertificateFromFile(fixture.RecoveryCertificatePath);
        string expectedThumbprint = expectedCertificate.GetCertHashString(HashAlgorithmName.SHA1);
        string expectedCertificateKey = EfsCertificateKey(expectedThumbprint);

        using (SecpolRun run = SecpolRun.Open(
            fixturePath: fixture.RegistryPolPath,
            fixtureDataRoot: dataRoot,
            additionalEnvironment: fixture.Environment()))
        using (var dialogs = new SystemFileDialogDriver(run.Session))
        {
            bool rootOpened = run.OpenPublicKeyPolicies() && run.WaitForRows(RootRows, WaitTimeout);
            E2EResults.Record(
                "secpol.public-key.ui-six-root-rows-in-captured-order",
                rootOpened && RootRows.SequenceEqual(run.ListRows(), StringComparer.Ordinal),
                $"Opened={rootOpened}; rows=[{string.Join(" | ", run.ListRows())}].");

            bool editorOpened = rootOpened && run.SelectPolicyRow("Encrypting File System") &&
                run.ClickProperties() && run.WaitForDialog("SecpolPublicKeyRecoveryStatus", WaitTimeout);
            bool wizardOpened = editorOpened && run.StartDialogButtonInvoke("SecpolPublicKeyAddRecoveryAgent") &&
                run.WaitForDialogControlVisibleAndEnabled("SecpolPublicKeyWizardWelcome", WaitTimeout);
            bool selectPage = wizardOpened && run.ClickDialogButton("SecpolPublicKeyWizardNext") &&
                run.WaitForDialogControlVisibleAndEnabled("SecpolPublicKeyWizardBrowseFolders", WaitTimeout);
            E2EResults.Record(
                "secpol.public-key.ui-wizard-follows-welcome-and-select-resource-104-103",
                selectPage && run.DialogControlVisible("SecpolPublicKeyWizardBrowseDirectory") &&
                    run.DialogControlVisible("SecpolPublicKeyWizardBrowseFolders") &&
                    run.DialogControlDisabled("SecpolPublicKeyWizardBrowseDirectory") &&
                    run.PublicKeyWizardDirectoryScopeReason.Length > 0,
                $"Editor={editorOpened}; Welcome page={wizardOpened}; Select page={selectPage}; Directory disabled={run.DialogControlEnabled("SecpolPublicKeyWizardBrowseDirectory") is false}; directory scope reason='{run.PublicKeyWizardDirectoryScopeReason}'.");

            string selectNotes = "not started";
            bool fileSelected = selectPage && SelectCertificateFile(run, dialogs, fixture.RecoveryCertificatePath, "stage-valid", out selectNotes);
            bool selectionHeldInWizard = fileSelected && run.DialogListItems("SecpolPublicKeyWizardAgents").Count == 1 &&
                run.DialogListItems("SecpolPublicKeyWizardAgents")[0].Contains(expectedThumbprint, StringComparison.OrdinalIgnoreCase) &&
                SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before;
            E2EResults.Record(
                "secpol.public-key.ui-native-cer-open-selects-public-certificate",
                selectionHeldInWizard,
                $"Selected={fileSelected}; dialog={selectNotes}; agent={string.Join(" | ", run.DialogListItems("SecpolPublicKeyWizardAgents"))}; policy bytes unchanged before Finish={SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before}; source certificate has private key={expectedCertificate.HasPrivateKey}.");

            bool completionPage = selectionHeldInWizard && run.ClickDialogButton("SecpolPublicKeyWizardNext") &&
                run.WaitForDialogControlVisibleAndEnabled("SecpolPublicKeyWizardCompletion", WaitTimeout) &&
                run.DialogListItems("SecpolPublicKeyWizardCompletionAgents").Count == 1;
            bool stagedInOuterSheet = completionPage && run.ClickDialogButton("SecpolPublicKeyWizardFinish") &&
                run.WaitForPublicKeyDialogStatus("Certificate selected", WaitTimeout) &&
                run.DialogListItems("SecpolPublicKeyRecoveryAgents").Count == 1 &&
                SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before;
            E2EResults.Record(
                "secpol.public-key.ui-finish-stages-but-does-not-save",
                completionPage && stagedInOuterSheet,
                $"Completion page={completionPage}; outer staged={stagedInOuterSheet}; outer row={string.Join(" | ", run.DialogListItems("SecpolPublicKeyRecoveryAgents"))}; policy bytes unchanged={SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before}.");

            bool applied = stagedInOuterSheet && run.ClickDialogButton("SecpolPublicKeyApply") &&
                run.WaitForPublicKeyDialogStatus("Applied and verified", WaitTimeout);
            bool editorClosed = applied && run.ClickDialogButton("SecpolPublicKeyCancel") &&
                run.WaitForDialogGone("SecpolPublicKeyRecoveryStatus", WaitTimeout);

            PolDocument? saved = File.Exists(fixture.RegistryPolPath)
                ? PolDocument.Parse(File.ReadAllBytes(fixture.RegistryPolPath))
                : null;
            byte[]? perCertificateBlob = saved?.GetValue(expectedCertificateKey, "Blob") is { Type: (uint)PolValueType.Binary } certificateRecord
                ? certificateRecord.Data.ToArray()
                : null;
            byte[]? aggregateBlob = saved?.GetValue(EfsRootKey, "EfsBlob") is { Type: (uint)PolValueType.Binary } aggregateRecord
                ? aggregateRecord.Data.ToArray()
                : null;
            var independentReader = new PublicKeyPolicyProvider(
                new SandboxGpoStorePolicy(fixture.GpoRoot, fixture.DataRoot, Path.Combine(fixture.DataRoot, "readback-backups")),
                effectiveReader: new EmptyPkiReader());
            SecurityPolicyFamilySnapshot independent = await independentReader.ReadAsync(
                new SecurityPolicyReadRequest(SecurityPolicyFamily.PublicKey, SecurityPolicyTarget.LocalMachine),
                CancellationToken.None);
            SecurityPolicyEntryReadOutcome efsOutcome = independent.Entries.Single(item => item.EntryId == PublicKeyPolicyProvider.EfsRecoveryAgentsEntryId);
            SecurityPolicyCertificateReferenceListValue? decoded = efsOutcome.Entry?.Configured.Value as SecurityPolicyCertificateReferenceListValue;
            bool independentlyMatched = decoded is { Certificates.Length: 1 } &&
                string.Equals(decoded.Certificates[0].CertificateId, expectedThumbprint, StringComparison.OrdinalIgnoreCase) &&
                decoded.Certificates[0].EncodedCertificate.AsSpan().SequenceEqual(expectedCertificate.RawData);
            bool diskFormsPresent = perCertificateBlob is { Length: > 0 } && aggregateBlob is { Length: > 0 };
            E2EResults.Record(
                "secpol.public-key.ui-apply-persists-both-efs-blobs-and-independent-readback",
                editorClosed && diskFormsPresent && independentlyMatched && !expectedCertificate.HasPrivateKey,
                $"Apply verified={applied}; editor closed={editorClosed}; per-certificate Blob bytes={perCertificateBlob?.Length ?? 0}; aggregate EfsBlob bytes={aggregateBlob?.Length ?? 0}; independent provider status={efsOutcome.Status}; exact thumbprint/DER match={independentlyMatched}; source public certificate has private key={expectedCertificate.HasPrivateKey}; no certificate-store import.");
        }

        AssertNoFailuresSince(checkStart, "The Local GPO .cer recovery-agent wizard or sandbox save failed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void PublicKeyUi_RejectsExpiredAndFutureCertificateFilesBeforeStaging()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-public-key-invalid-dates");
        SecpolPublicKeyFixture.Paths fixture = SecpolPublicKeyFixture.Create(dataRoot);
        string expiredPath = SecpolPublicKeyFixture.CreateExpiredRecoveryCertificate(dataRoot);
        string futurePath = SecpolPublicKeyFixture.CreateFutureRecoveryCertificate(dataRoot);
        string before = SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath);

        using (SecpolRun run = SecpolRun.Open(
            fixturePath: fixture.RegistryPolPath,
            fixtureDataRoot: dataRoot,
            additionalEnvironment: fixture.Environment()))
        using (var dialogs = new SystemFileDialogDriver(run.Session))
        {
            bool editorOpened = run.OpenPublicKeyPolicies() && run.WaitForRows(RootRows, WaitTimeout) &&
                run.SelectPolicyRow("Encrypting File System") && run.ClickProperties() &&
                run.WaitForDialog("SecpolPublicKeyRecoveryStatus", WaitTimeout);
            bool wizardOpened = editorOpened && run.StartDialogButtonInvoke("SecpolPublicKeyAddRecoveryAgent") &&
                run.WaitForDialogControlVisibleAndEnabled("SecpolPublicKeyWizardWelcome", WaitTimeout) &&
                run.ClickDialogButton("SecpolPublicKeyWizardNext") &&
                run.WaitForDialogControlVisibleAndEnabled("SecpolPublicKeyWizardBrowseFolders", WaitTimeout);

            string expiredNotes = "not started";
            bool expiredChosen = wizardOpened && OpenCertificateFile(run, dialogs, expiredPath, "expired", out expiredNotes);
            bool expiredRejected = expiredChosen && run.WaitForPublicKeyWizardStatus("expired", WaitTimeout) &&
                run.DialogListItems("SecpolPublicKeyWizardAgents").Count == 0 &&
                SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before;
            E2EResults.Record(
                "secpol.public-key.ui-expired-recovery-certificate-rejected-with-reason",
                editorOpened && expiredRejected,
                $"Editor={editorOpened}; Open completed={expiredChosen}; expired status='{run.PublicKeyWizardStatus}'; staged agents={run.DialogListItems("SecpolPublicKeyWizardAgents").Count}; Registry.pol unchanged={SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before}; {expiredNotes}.");

            string futureNotes = "not started";
            bool futureChosen = expiredRejected && OpenCertificateFile(run, dialogs, futurePath, "future", out futureNotes);
            bool futureRejected = futureChosen && run.WaitForPublicKeyWizardStatus("not yet valid", WaitTimeout) &&
                run.DialogListItems("SecpolPublicKeyWizardAgents").Count == 0 &&
                SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before;
            E2EResults.Record(
                "secpol.public-key.ui-not-yet-valid-certificate-rejected-with-reason",
                futureRejected,
                $"Open completed={futureChosen}; future status='{run.PublicKeyWizardStatus}'; staged agents={run.DialogListItems("SecpolPublicKeyWizardAgents").Count}; Registry.pol unchanged={SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before}; {futureNotes}.");

            bool wizardCanceled = futureRejected && run.ClickDialogButton("SecpolPublicKeyWizardCancel") &&
                run.WaitForDialog("SecpolPublicKeyRecoveryStatus", WaitTimeout) &&
                run.DialogListItems("SecpolPublicKeyRecoveryAgents").Count == 0 &&
                run.DialogControlDisabled("SecpolPublicKeyApply") &&
                SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before;
            E2EResults.Record(
                "secpol.public-key.ui-invalid-date-selection-never-dirties-outer-editor",
                wizardCanceled,
                $"Wizard canceled={wizardCanceled}; outer rows={run.DialogListItems("SecpolPublicKeyRecoveryAgents").Count}; Apply enabled={run.DialogButtonEnabled("SecpolPublicKeyApply")}; Registry.pol unchanged={SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before}.");
            _ = run.ClickDialogButton("SecpolPublicKeyCancel");
        }

        AssertNoFailuresSince(checkStart, "An expired or not-yet-valid recovery certificate was staged.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task PublicKeyUi_ExistingExpiredAgentRemainsVisibleAndCanBeRemoved()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-public-key-existing-expired-agent");
        SecpolPublicKeyFixture.Paths fixture = SecpolPublicKeyFixture.Create(dataRoot);
        string expiredPath = SecpolPublicKeyFixture.CreateExpiredRecoveryCertificate(dataRoot);
        using X509Certificate2 expired = X509CertificateLoader.LoadCertificateFromFile(expiredPath);
        string thumbprint = expired.GetCertHashString(HashAlgorithmName.SHA1);
        byte[] foreignBlob = [0xA1, 0x11, 0x00, 0x7F];
        var sandbox = new SandboxGpoStorePolicy(
            fixture.GpoRoot,
            fixture.DataRoot,
            Path.Combine(fixture.DataRoot, "sandbox-backups"));
        SecpolPublicKeyProviderTests.SeedExpiredAgent(sandbox, thumbprint, expired.RawData, foreignBlob);
        string before = SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath);

        using (SecpolRun run = SecpolRun.Open(
            fixturePath: fixture.RegistryPolPath,
            fixtureDataRoot: dataRoot,
            additionalEnvironment: fixture.Environment()))
        {
            bool editorOpened = run.OpenPublicKeyPolicies() && run.WaitForRows(RootRows, WaitTimeout) &&
                run.SelectPolicyRow("Encrypting File System") && run.ClickProperties() &&
                run.WaitForDialog("SecpolPublicKeyRecoveryStatus", WaitTimeout);
            string[] rows = run.DialogListItems("SecpolPublicKeyRecoveryAgents").ToArray();
            bool expiredVisible = editorOpened && rows.Length == 1 && rows[0].Contains(thumbprint, StringComparison.OrdinalIgnoreCase);
            bool selected = expiredVisible && run.SelectPublicKeyRecoveryAgent(thumbprint);
            bool removedFromDraft = selected && run.ClickDialogButton("SecpolPublicKeyRemoveRecoveryAgent") &&
                run.WaitForPublicKeyDialogStatus("removing the last recovery agent", WaitTimeout) &&
                run.DialogListItems("SecpolPublicKeyRecoveryAgents").Count == 0 &&
                run.DialogButtonEnabled("SecpolPublicKeyApply") &&
                SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before;
            E2EResults.Record(
                "secpol.public-key.ui-existing-expired-agent-visible-and-remove-is-staged",
                editorOpened && expiredVisible && removedFromDraft,
                $"Editor={editorOpened}; existing expired agent visible={expiredVisible}; selected={selected}; removed from draft={removedFromDraft}; pre-apply Registry.pol unchanged={SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before}.");

            bool applied = removedFromDraft && run.ClickDialogButton("SecpolPublicKeyApply") &&
                run.WaitForPublicKeyDialogStatus("Applied and verified", WaitTimeout) &&
                run.DialogListItems("SecpolPublicKeyRecoveryAgents").Count == 0;
            PolDocument? saved = File.Exists(fixture.RegistryPolPath)
                ? PolDocument.Parse(File.ReadAllBytes(fixture.RegistryPolPath))
                : null;
            SecurityPolicyFamilySnapshot independent = await new PublicKeyPolicyProvider(
                sandbox,
                effectiveReader: new EmptyPkiReader()).ReadAsync(
                    new SecurityPolicyReadRequest(SecurityPolicyFamily.PublicKey, SecurityPolicyTarget.LocalMachine),
                    CancellationToken.None);
            SecurityPolicyEntryReadOutcome readback = independent.Entries.Single(
                item => item.EntryId == PublicKeyPolicyProvider.EfsRecoveryAgentsEntryId);
            bool overrideRemoved = applied &&
                saved?.GetValue(EfsRootKey, "EfsBlob") is null &&
                saved?.GetValue(EfsCertificateKey(thumbprint), "Blob") is null &&
                readback.Entry?.Configured.Status == SecurityPolicyConfiguredValueStatus.NotConfigured &&
                saved?.GetValue(@"Software\Policies\Bwc\PublicKeyPreservation", "OpaqueBlob")?.Data.Span.SequenceEqual(foreignBlob) == true;
            E2EResults.Record(
                "secpol.public-key.ui-removing-last-expired-agent-removes-only-efs-override",
                overrideRemoved,
                $"Apply verified={applied}; local EFS override absent={saved?.GetValue(EfsRootKey, "EfsBlob") is null && saved?.GetValue(EfsCertificateKey(thumbprint), "Blob") is null}; independent configured status={readback.Entry?.Configured.Status}; foreign bytes exact={saved?.GetValue(@"Software\Policies\Bwc\PublicKeyPreservation", "OpaqueBlob")?.Data.Span.SequenceEqual(foreignBlob) == true}.");
            _ = run.ClickDialogButton("SecpolPublicKeyCancel");
        }

        AssertNoFailuresSince(checkStart, "The existing expired EFS recovery agent could not be inspected and removed safely.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void PublicKeyUi_OpenCancelAndWizardCancelLeaveOuterDraftAndPolicyUntouched()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-public-key-wizard-cancel");
        SecpolPublicKeyFixture.Paths fixture = SecpolPublicKeyFixture.Create(dataRoot);
        string before = SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath);
        using (SecpolRun run = SecpolRun.Open(
            fixturePath: fixture.RegistryPolPath,
            fixtureDataRoot: dataRoot,
            additionalEnvironment: fixture.Environment()))
        using (var dialogs = new SystemFileDialogDriver(run.Session))
        {
            bool editorOpened = run.OpenPublicKeyPolicies() && run.WaitForRows(RootRows, WaitTimeout) &&
                run.SelectPolicyRow("Encrypting File System") && run.ClickProperties() &&
                run.WaitForDialog("SecpolPublicKeyRecoveryStatus", WaitTimeout);
            bool firstWizard = editorOpened && run.StartDialogButtonInvoke("SecpolPublicKeyAddRecoveryAgent") &&
                run.WaitForDialogControlVisibleAndEnabled("SecpolPublicKeyWizardWelcome", WaitTimeout) &&
                run.ClickDialogButton("SecpolPublicKeyWizardNext") &&
                run.WaitForDialogControlVisibleAndEnabled("SecpolPublicKeyWizardBrowseFolders", WaitTimeout);
            SecpolDialogWindowObservation wizardOwner = firstWizard
                ? run.InspectDialogWindowContaining("SecpolPublicKeyWizardBrowseFolders")
                : SecpolDialogWindowObservation.NotFound;
            E2EResults.Record(
                "secpol.public-key.ui-open-wizard-owner-foreground",
                wizardOwner.IsVerifiedWizard,
                $"Wizard HWND=0x{wizardOwner.Hwnd.ToInt64():X}, title='{wizardOwner.Title}', class='{wizardOwner.ClassName}', PID={wizardOwner.ProcessId}, foreground={wizardOwner.Foreground}, owner chain=[{string.Join(" -> ", wizardOwner.OwnerChain.Select(handle => $"0x{handle:X}"))}], diagnostic='{wizardOwner.Diagnostic}'.");
            bool openStarted = firstWizard && run.StartDialogButtonInvoke("SecpolPublicKeyWizardBrowseFolders");
            OpenDialogAttempt openAttempt = openStarted
                ? WaitForOwnedOpenDialogAndCapture(dialogs, "cancel-open", wizardOwner)
                : OpenDialogAttempt.NotOpened;
            nint openDialog = openAttempt.Dialog;
            string filterName = openAttempt.Filter.SelectedText;
            bool openCancelled = openAttempt.IsOwned && openAttempt.EvidenceSaved &&
                dialogs.TryCancelOwnedDialog(openDialog, openAttempt.Owner, WaitTimeout) &&
                run.WaitForDialog("SecpolPublicKeyWizardBrowseFolders", WaitTimeout) &&
                run.DialogListItems("SecpolPublicKeyWizardAgents").Count == 0 &&
                run.WaitForPublicKeyWizardStatus("Selection canceled", WaitTimeout);
            bool firstWizardCancelled = openCancelled && run.ClickDialogButton("SecpolPublicKeyWizardCancel") &&
                run.WaitForDialog("SecpolPublicKeyRecoveryStatus", WaitTimeout) &&
                run.DialogListItems("SecpolPublicKeyRecoveryAgents").Count == 0 &&
                run.DialogControlDisabled("SecpolPublicKeyApply") &&
                SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before;
            E2EResults.Record(
                "secpol.public-key.ui-open-dialog-cancel-is-wizard-no-op",
                editorOpened && openCancelled && firstWizardCancelled && openAttempt.Filter.IsExactSingleCerFilter,
                $"Editor={editorOpened}; native Open shown={openDialog != 0}; owned={openAttempt.IsOwned}; filter='{filterName}' count={openAttempt.Filter.ItemCount} selected={openAttempt.Filter.SelectedIndex}; Open canceled={openCancelled}; wizard canceled={firstWizardCancelled}; evidence='{openAttempt.EvidencePath}'; {openAttempt.Diagnostic}; outer rows={run.DialogListItems("SecpolPublicKeyRecoveryAgents").Count}; Apply enabled={run.DialogButtonEnabled("SecpolPublicKeyApply")}; policy bytes unchanged={SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before}.");

            bool secondWizard = firstWizardCancelled && run.StartDialogButtonInvoke("SecpolPublicKeyAddRecoveryAgent") &&
                run.WaitForDialogControlVisibleAndEnabled("SecpolPublicKeyWizardWelcome", WaitTimeout) &&
                run.ClickDialogButton("SecpolPublicKeyWizardNext") &&
                run.WaitForDialogControlVisibleAndEnabled("SecpolPublicKeyWizardBrowseFolders", WaitTimeout);
            string selectNotes = "not started";
            bool selected = secondWizard && SelectCertificateFile(run, dialogs, fixture.RecoveryCertificatePath, "cancel-select", out selectNotes);
            bool cancelledAfterSelection = selected && run.DialogListItems("SecpolPublicKeyWizardAgents").Count == 1 &&
                run.ClickDialogButton("SecpolPublicKeyWizardCancel") &&
                run.WaitForDialog("SecpolPublicKeyRecoveryStatus", WaitTimeout) &&
                run.DialogListItems("SecpolPublicKeyRecoveryAgents").Count == 0 &&
                run.DialogControlDisabled("SecpolPublicKeyApply") &&
                SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before;
            E2EResults.Record(
                "secpol.public-key.ui-wizard-cancel-after-selection-discards-staged-file",
                secondWizard && selected && cancelledAfterSelection,
                $"Second wizard={secondWizard}; file selection={selected} ({selectNotes}); cancel after selection={cancelledAfterSelection}; outer rows={run.DialogListItems("SecpolPublicKeyRecoveryAgents").Count}; Apply enabled={run.DialogButtonEnabled("SecpolPublicKeyApply")}; policy bytes unchanged={SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before}.");

            _ = run.ClickDialogButton("SecpolPublicKeyCancel");
        }

        AssertNoFailuresSince(checkStart, "Canceling the native .cer picker or wizard changed the outer draft or sandbox policy.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void PublicKeyUi_EnterPressesTheDefaultButtonOfEachWizardPage()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-public-key-wizard-enter");
        SecpolPublicKeyFixture.Paths fixture = SecpolPublicKeyFixture.Create(dataRoot);
        using (SecpolRun run = SecpolRun.Open(
            fixturePath: fixture.RegistryPolPath,
            fixtureDataRoot: dataRoot,
            additionalEnvironment: fixture.Environment()))
        using (var dialogs = new SystemFileDialogDriver(run.Session))
        {
            bool welcome = run.OpenPublicKeyPolicies() && run.WaitForRows(RootRows, WaitTimeout) &&
                run.SelectPolicyRow("Encrypting File System") && run.ClickProperties() &&
                run.WaitForDialog("SecpolPublicKeyRecoveryStatus", WaitTimeout) &&
                run.StartDialogButtonInvoke("SecpolPublicKeyAddRecoveryAgent") &&
                run.WaitForDialogControlVisibleAndEnabled("SecpolPublicKeyWizardWelcome", WaitTimeout);
            bool selectPage = welcome && run.PressEnterInDialog("SecpolPublicKeyWizardWelcome") &&
                run.WaitForDialogControlVisibleAndEnabled("SecpolPublicKeyWizardBrowseFolders", WaitTimeout);
            string notes = "not started";
            bool selected = selectPage && SelectCertificateFile(run, dialogs, fixture.RecoveryCertificatePath, "enter-valid", out notes);
            bool completionPage = selected && run.FocusFirstListItem("SecpolPublicKeyWizardAgents") &&
                run.PressEnterInDialog("SecpolPublicKeyWizardAgents") &&
                run.WaitForDialogControlVisibleAndEnabled("SecpolPublicKeyWizardFinish", WaitTimeout);
            E2EResults.Record(
                "secpol.public-key.ui-enter-presses-next",
                selectPage && completionPage,
                $"Welcome={welcome}; select page={selectPage}; certificate={selected} ({notes}); last page={completionPage}.");

            bool finished = completionPage && run.PressEnterInDialog("SecpolPublicKeyWizardFinish") &&
                run.WaitForDialogGone("SecpolPublicKeyWizardFinish", WaitTimeout) &&
                run.WaitForPublicKeyDialogStatus("Certificate selected", WaitTimeout) &&
                run.DialogListItems("SecpolPublicKeyRecoveryAgents").Count == 1;
            E2EResults.Record(
                "secpol.public-key.ui-enter-presses-finish-on-the-last-page",
                finished,
                $"Finished={finished}; status='{run.PublicKeyDialogStatus}'; agents={run.DialogListItems("SecpolPublicKeyRecoveryAgents").Count}.");
            if (!finished)
            {
                _ = run.ClickDialogButton("SecpolPublicKeyWizardCancel");
            }

            _ = run.ClickDialogButton("SecpolPublicKeyCancel");
        }

        AssertNoFailuresSince(checkStart, "Enter did not press the default button of a page of the Add Recovery Agent wizard.");
    }

    private static bool SelectCertificateFile(SecpolRun run, SystemFileDialogDriver dialogs, string path, string scenario, out string notes)
    {
        bool chosen = OpenCertificateFile(run, dialogs, path, scenario, out notes);
        if (!chosen)
        {
            return false;
        }

        using X509Certificate2 certificate = X509CertificateLoader.LoadCertificateFromFile(path);
        string agentAutomationId = "SecpolPublicKeyWizardAgent_" + certificate.GetCertHashString(HashAlgorithmName.SHA1);
        bool selected = run.WaitForDialogControlVisibleAndEnabled(agentAutomationId, WaitTimeout) &&
            run.DialogListItems("SecpolPublicKeyWizardAgents").Count == 1;
        notes += $" Selected list item={selected}.";
        return selected;
    }

    private static bool OpenCertificateFile(SecpolRun run, SystemFileDialogDriver dialogs, string path, string scenario, out string notes)
    {
        SecpolDialogWindowObservation wizardOwner = run.InspectDialogWindowContaining("SecpolPublicKeyWizardBrowseFolders");
        bool browseStarted = run.StartDialogButtonInvoke("SecpolPublicKeyWizardBrowseFolders");
        OpenDialogAttempt attempt = browseStarted
            ? WaitForOwnedOpenDialogAndCapture(dialogs, scenario, wizardOwner)
            : OpenDialogAttempt.NotOpened;
        nint openDialog = attempt.Dialog;
        if (openDialog == 0 || !attempt.IsOwned)
        {
            notes = $"A verified, wizard-owned Open dialog was not found. Wizard={wizardOwner.Title} HWND=0x{wizardOwner.Hwnd.ToInt64():X}; " +
                $"evidence='{attempt.EvidencePath}'; {attempt.Diagnostic}.";
            return false;
        }

        string filter = attempt.Filter.SelectedText;
        bool filterCorrect = attempt.EvidenceSaved && attempt.Filter.IsExactSingleCerFilter;
        string typeNotes = "not attempted because the .cer filter did not match.";
        string acceptNotes = "not attempted because no path was typed.";
        bool typed = filterCorrect && dialogs.TrySetFileNameInOwnedDialog(openDialog, attempt.Owner, path, out typeNotes);
        bool accepted = typed && dialogs.TryAcceptOwnedDialog(openDialog, attempt.Owner, "Open", path, out acceptNotes);
        bool gone = accepted && dialogs.WaitGone(openDialog, WaitTimeout);
        if (!accepted && !dialogs.WaitGone(openDialog, TimeSpan.FromMilliseconds(250)))
        {
            _ = dialogs.TryCancelOwnedDialog(openDialog, attempt.Owner, TimeSpan.FromSeconds(2));
        }

        notes = $"Open HWND=0x{openDialog.ToInt64():X}; filter='{filter}' count={attempt.Filter.ItemCount} selected={attempt.Filter.SelectedIndex}; " +
            $"filter valid={filterCorrect}; typed={typed}; accepted={accepted}; closed={gone}; evidence='{attempt.EvidencePath}'; " +
            $"wizard='{attempt.WizardOwner.Title}' HWND=0x{attempt.Owner.ToInt64():X}; discovery='{attempt.Diagnostic}'; " +
            $"filter detail='{attempt.Filter.Diagnostic}'; type detail={typeNotes}; Open detail={acceptNotes}.";
        return gone;
    }

    private static OpenDialogAttempt WaitForOwnedOpenDialogAndCapture(
        SystemFileDialogDriver dialogs,
        string scenario,
        SecpolDialogWindowObservation wizardOwner)
    {
        IntPtr owner = wizardOwner.IsVerifiedWizard ? wizardOwner.Hwnd : IntPtr.Zero;
        IntPtr verifiedDialog = owner != IntPtr.Zero ? dialogs.WaitForOwnedOpenDialog(owner, WaitTimeout) : IntPtr.Zero;
        IntPtr[] candidates = dialogs.FindVisibleOpenDialogCandidates().ToArray();
        if (verifiedDialog != IntPtr.Zero && !candidates.Contains(verifiedDialog))
        {
            candidates = candidates.Append(verifiedDialog).ToArray();
        }

        var evidence = new List<OpenDialogCandidateEvidence>();
        foreach (IntPtr candidate in candidates)
        {
            bool ownerMatches = owner != IntPtr.Zero && dialogs.IsOwnedVisibleCommonDialog(candidate, owner);
            CertificateFilterObservation filter = dialogs.ReadCertificateFilter(candidate, owner, requireOwner: ownerMatches);
            FileDialogInspection inspection = dialogs.InspectDialog(candidate, filter);
            NativeDialogEvidenceArtifact artifact = NativeDialogEvidenceArtifacts.Capture(
                GuiGate.Config,
                scenario,
                candidate,
                (screenshotPath, screenshotSaved) => new
            {
                scenario,
                observedUtc = DateTime.UtcNow,
                expectedWizardOwnerHwnd = owner.ToInt64(),
                wizardOwner = new
                {
                    hwnd = wizardOwner.Hwnd.ToInt64(),
                    wizardOwner.ProcessId,
                    wizardOwner.ClassName,
                    wizardOwner.Title,
                    wizardOwner.VisibleAndEnabled,
                    wizardOwner.Foreground,
                    wizardOwner.OwnerChain,
                    wizardOwner.Diagnostic,
                },
                verifiedOwnedDialog = candidate == verifiedDialog,
                directlyOwnedCommonDialog = ownerMatches,
                screenshot = screenshotPath,
                screenshotSaved,
                inspection,
            });

            bool saved = artifact.Saved;
            string artifactNotes = $"HWND=0x{candidate.ToInt64():X}, class='{inspection.ClassName}', title='{inspection.Title}', " +
                $"owner=0x{inspection.OwnerHwnd:X}, pid={inspection.ProcessId}, native controls={inspection.Controls.Count}, " +
                $"filter control={inspection.FileTypeControl.ControlId}/{inspection.FileTypeControl.ClassName}, " +
                $"selected='{filter.SelectedText}' ({filter.ItemCount}/{filter.SelectedIndex}), " +
                $"screenshot={artifact.ScreenshotSaved}, report={artifact.ReportSaved}, artifact='{artifact.ReportPath}'" +
                (artifact.Diagnostic.Length == 0 ? "." : $", report error={artifact.Diagnostic}.");
            E2EResults.Record("secpol.public-key.ui-open-dialog-evidence." + scenario, saved, artifactNotes);
            evidence.Add(new(candidate, filter, artifact.ReportPath, saved, ownerMatches, inspection));
        }

        OpenDialogCandidateEvidence[] directlyOwned = evidence.Where(item => item.DirectlyOwned).ToArray();
        OpenDialogCandidateEvidence? matched = evidence.FirstOrDefault(item => item.Dialog == verifiedDialog);
        bool uniqueOwnedDialog = directlyOwned.Length == 1 &&
            verifiedDialog != IntPtr.Zero && directlyOwned[0].Dialog == verifiedDialog;
        bool canProceed = uniqueOwnedDialog && matched is not null &&
            matched.Filter.IsExactSingleCerFilter && matched.EvidenceSaved;
        if (!canProceed)
        {
            string reason = owner == IntPtr.Zero
                ? $"The wizard HWND was not verified before Browse: {wizardOwner.Diagnostic}."
                : verifiedDialog == IntPtr.Zero
                    ? $"No unique visible Open dialog with one visible, enabled file-name ComboBox 1148 under ComboBoxEx32 was directly owned by wizard HWND 0x{owner.ToInt64():X}."
                    : !uniqueOwnedDialog
                        ? $"Expected exactly one visible #32770 directly owned by wizard HWND 0x{owner.ToInt64():X}; found {directlyOwned.Length}."
                        : matched is null
                            ? "The recognized dialog was not included in the native evidence snapshot."
                            : !matched.Filter.IsExactSingleCerFilter
                                ? $"The native file-type filter did not match the exact one-item Certificate Files (*.cer) choice: {matched.Filter.Diagnostic}"
                            : "The screenshot and native dialog report were not both saved before input.";
            OpenDialogCandidateEvidence? cleanupTarget = uniqueOwnedDialog
                ? matched
                : directlyOwned.Length == 1 ? directlyOwned[0] : null;
            bool canceled = cleanupTarget is not null && dialogs.TryCancelOwnedCommonDialog(
                cleanupTarget.Dialog,
                owner,
                TimeSpan.FromSeconds(2));
            string cleanup = cleanupTarget is null
                ? "No unique directly owned dialog was safe to cancel."
                : canceled
                    ? "The exact owned native dialog was canceled after its failure evidence was captured."
                    : "The owned native dialog did not accept guarded cleanup cancellation.";
            OpenDialogCandidateEvidence? fallback = evidence.Count == 1 ? evidence[0] : null;
            CertificateFilterObservation fallbackFilter = fallback?.Filter ?? new(false, false, null, null, string.Empty, reason);
            string diagnostic = $"{reason} {cleanup}";
            return new(fallback?.Dialog ?? IntPtr.Zero, owner, false, wizardOwner, fallbackFilter,
                fallback?.EvidencePath ?? string.Empty, fallback?.EvidenceSaved ?? false, diagnostic);
        }

        return new(matched!.Dialog, owner, true, wizardOwner, matched.Filter, matched.EvidencePath, matched.EvidenceSaved,
            $"Verified direct owner, native file-name control, and exact certificate filter; HWND class='{matched.Inspection.ClassName}', title='{matched.Inspection.Title}'.");
    }

    private sealed record OpenDialogCandidateEvidence(
        IntPtr Dialog,
        CertificateFilterObservation Filter,
        string EvidencePath,
        bool EvidenceSaved,
        bool DirectlyOwned,
        FileDialogInspection Inspection);

    private sealed record OpenDialogAttempt(
        IntPtr Dialog,
        IntPtr Owner,
        bool IsOwned,
        SecpolDialogWindowObservation WizardOwner,
        CertificateFilterObservation Filter,
        string EvidencePath,
        bool EvidenceSaved,
        string Diagnostic)
    {
        internal static OpenDialogAttempt NotOpened { get; } = new(
            IntPtr.Zero, IntPtr.Zero, false, SecpolDialogWindowObservation.NotFound,
            new(false, false, null, null, string.Empty, "The Open dialog was not invoked."),
            string.Empty, false, "Browse did not open the native dialog.");
    }

    private const string EfsRootKey = @"Software\Policies\Microsoft\SystemCertificates\EFS";

    private static string EfsCertificateKey(string thumbprint) =>
        EfsRootKey + @"\Certificates\" + thumbprint;

    private static void AssertNoFailuresSince(int checkStart, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private sealed class EmptyPkiReader : IPublicKeyEffectiveReaderForE2E
    {
        public PublicKeyPkiReadSnapshot Read(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new PublicKeyPkiReadSnapshot(
                new PublicKeyAutoEnrollmentScopeRead("Local", true, "NotConfigured", StoreNames: ImmutableArray<string>.Empty),
                new PublicKeyAutoEnrollmentScopeRead("Applied", true, "NotConfigured", StoreNames: ImmutableArray<string>.Empty),
                new PublicKeyEnrollmentPolicyServerScopeRead("ConfiguredByYou", true, ImmutableArray<string>.Empty),
                new PublicKeyEnrollmentPolicyServerScopeRead("Applied", true, ImmutableArray<string>.Empty),
                new PublicKeyEnrollmentPolicyServerScopeRead("All", true, ImmutableArray<string>.Empty));
        }
    }
}
#endif
