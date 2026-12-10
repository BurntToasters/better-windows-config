using System.Globalization;
using System.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Bwc.E2E.Harness;
using Bwc.E2E.ImportExport;
using Bwc.Gpo.Store;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Bwc.E2E.Secpol;

/// <summary>
/// Elevated live save of one throwaway Encrypting File System recovery agent through the shipping BwcSecpol.exe: the
/// certificate is generated in the test, selected through the wizard's real Open dialog, applied, then selected and
/// removed through the same sheet. No file is encrypted, no certificate store is touched, and the private key is
/// discarded, so the case is effect neutral. Failure modes:
/// docs/failure-modes/secpol-live-save-registry-pol.md, cases 1 to 6, 7 to 23, and 29 to 34.
/// </summary>
[TestClass]
public sealed class SecpolLiveSavePublicKeyTests
{
    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("Elevated")]
    [TestCategory("E2EOnly")]
    public void SecpolLiveSave_EfsThrowawayRecoveryAgentAddRemoveAndRestore()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var liveCase = new EfsRecoveryAgentLiveCase(GuiGate.Config);
        liveCase.Run();

        IReadOnlyList<string> failures = liveCase.FailuresSinceStart;
        Assert.AreEqual(
            0,
            failures.Count,
            $"Elevated Encrypting File System recovery-agent live save failed:{Environment.NewLine}" +
            string.Join(Environment.NewLine, failures));
        if (liveCase.Inconclusive is { } reason)
        {
            Assert.Inconclusive(reason);
        }
    }
}

/// <summary>
/// One run of the recovery-agent case. Every step records its checks and its evidence, and Run never throws, so the
/// restore and the artifact always happen.
/// </summary>
internal sealed class EfsRecoveryAgentLiveCase
{
    private const string PageCaption = "Public Key Policies";
    private const string EfsRow = "Encrypting File System";
    private const string SheetStatus = "SecpolPublicKeyRecoveryStatus";
    private const string OuterAgents = "SecpolPublicKeyRecoveryAgents";
    private const string AddButton = "SecpolPublicKeyAddRecoveryAgent";
    private const string RemoveButton = "SecpolPublicKeyRemoveRecoveryAgent";
    private const string ApplyButton = "SecpolPublicKeyApply";
    private const string CancelButton = "SecpolPublicKeyCancel";
    private const string WizardWelcome = "SecpolPublicKeyWizardWelcome";
    private const string WizardNext = "SecpolPublicKeyWizardNext";
    private const string WizardFinish = "SecpolPublicKeyWizardFinish";
    private const string WizardBrowse = "SecpolPublicKeyWizardBrowseFolders";
    private const string WizardAgents = "SecpolPublicKeyWizardAgents";
    private const string WizardCompletion = "SecpolPublicKeyWizardCompletion";
    private const string WizardCompletionAgents = "SecpolPublicKeyWizardCompletionAgents";
    private const string WizardAgentPrefix = "SecpolPublicKeyWizardAgent_";
    private const string StagedStatus = "Certificate selected";
    private const string RemovedStatus = "removing the last recovery agent";
    private const string AppliedStatus = "Applied and verified";
    private const string FileRecoveryOid = "1.3.6.1.4.1.311.10.3.4.1";
    private const string EfsRecordKey = @"Software\Policies\Microsoft\SystemCertificates\EFS";
    private const string EfsRegistryKey = @"SOFTWARE\Policies\Microsoft\SystemCertificates\EFS";
    private const string CertificatesKeyName = "Certificates";
    private const string CrlsKeyName = "CRLs";
    private const string CtlsKeyName = "CTLs";
    private const string DeleteValuesName = "**delvals.";
    private const string BlobValueName = "Blob";
    private const string AggregateValueName = "EfsBlob";
    private const string DataRootName = "secpol-live-save-public-key";
    private const uint BinaryType = 3;
    private const uint StringType = 1;
    private const int NativeSettleSeconds = 30;
    private const string NotRunReason =
        "not-run: the case stopped before the shipping application was launched, so nothing was edited";

    private static readonly byte[] CertificateHeader = [0x20, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00];
    private static readonly byte[] AggregateHeader = [0x01, 0x00, 0x01, 0x00];
    private static readonly byte[] DeleteValuesData = [0x20, 0x00, 0x00, 0x00];

    private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StatusTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan ApplyTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan NativeSettleTimeout = TimeSpan.FromSeconds(NativeSettleSeconds);

    private readonly E2EConfig _config;
    private readonly int _checkStart;
    private readonly LiveRegistryState _aggregateValue;
    private LiveGpoTreeSnapshot? _treeBefore;
    private LiveGpoTreeSnapshot? _treeAfterSave;
    private GpoGuard.Snapshot? _gpoBefore;
    private PolFileContent? _policyBefore;
    private EfsPolicyRegistrySnapshot? _registryBefore;
    private LiveRegistrySnapshot? _aggregateBefore;
    private SecpolRun? _run;
    private string? _shipExecutable;
    private string? _certificatePath;
    private byte[]? _certificate;
    private string? _thumbprint;
    private bool _applyInvoked;
    private bool _agentRemoved;
    private bool _registryRepairAttempted;
    private bool _editStarted;

    internal EfsRecoveryAgentLiveCase(E2EConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
        _checkStart = E2EResults.CheckCount;
        PolicyRoot = GpoGuard.RealRoot;
        PolicyPath = GpoFileNames.PolPath(PolicyRoot, GpoSide.Machine);
        PolicyRelative = Path.GetRelativePath(PolicyRoot, PolicyPath);
        GptIniPath = GpoFileNames.GptIniPath(PolicyRoot);
        GptIniRelative = Path.GetRelativePath(PolicyRoot, GptIniPath);
        _aggregateValue = LiveRegistryState.ForValue(RegistryHive.LocalMachine, EfsRegistryKey, AggregateValueName);
        Evidence = new LiveCaseEvidence(Slug, config.RunId, DateTimeOffset.UtcNow);
    }

    internal string Slug => "efs-recovery-agent";

    internal string Prefix => "secpol.live-save.public-key.";

    internal string PolicyRoot { get; }

    internal string PolicyPath { get; }

    internal string PolicyRelative { get; }

    internal string GptIniPath { get; }

    internal string GptIniRelative { get; }

    internal LiveCaseEvidence Evidence { get; }

    /// <summary>Set when the case stops before any edit because a precondition is not met.</summary>
    internal string? Inconclusive { get; private set; }

    internal IReadOnlyList<string> FailuresSinceStart => E2EResults.FailedChecksSince(_checkStart);

    internal void Run()
    {
        try
        {
            Execute();
        }
        catch (Exception error)
        {
            string message = DescribeExecutionFailure(error);
            Evidence.Problems.Add(message);
            Record("execution", false, message);
        }
        finally
        {
            CloseApplication();
            RestoreAndCompare();
            Evidence.Reason = Inconclusive;
            Evidence.Outcome = Inconclusive is not null
                ? "inconclusive"
                : FailuresSinceStart.Count == 0 ? "pass" : "fail";
            WriteArtifact();
        }
    }

    /// <summary>The failure type, message, and first six stack frames on one line, so a bare error names its origin.</summary>
    private static string DescribeExecutionFailure(Exception error)
    {
        string[] frames = (error.StackTrace ?? string.Empty)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(6)
            .ToArray();
        string text = $"{error.GetType().Name}: {error.Message} Stack: " +
            (frames.Length == 0 ? "no frames." : string.Join(" | ", frames));
        return text.Replace("\r", " ").Replace("\n", " ");
    }

    private void Execute()
    {
        LiveCaseGateResult gates = LiveCaseGates.Record(_config, Prefix);
        Evidence.Gates.AddRange(gates.Lines);
        if (!gates.Ready)
        {
            Inconclusive = gates.Inconclusive;
            return;
        }

        _shipExecutable = gates.ShipExecutable;
        Evidence.Sandbox.Add($"ship executable: {_shipExecutable}");
        if (!TakeSnapshot() || !CheckPreconditions() || !CreateThrowawayCertificate())
        {
            return;
        }

        DriveApplication();
    }

    private bool TakeSnapshot()
    {
        _treeBefore = LiveGpoTreeSnapshot.Capture(PolicyRoot);
        _gpoBefore = SecpolElevatedReadOnlyTests.TryCaptureGpo(out string? gpoError);
        bool guardComplete = _gpoBefore is not null && SecpolElevatedReadOnlyTests.IsCompleteSnapshot(_gpoBefore);
        bool treeComplete = _treeBefore.Complete && _treeBefore.Exists;
        _policyBefore = PolFileReader.Read(PolicyPath);
        _registryBefore = EfsPolicyRegistry.Capture();
        _aggregateBefore = _aggregateValue.TakeSnapshot();

        Evidence.GpoTreeActions.Add($"policy folder: {_treeBefore.Describe}; complete={_treeBefore.Complete}");
        Evidence.GpoTreeActions.Add(
            "policy folder baseline: " +
            (guardComplete ? $"digest {_gpoBefore!.Digest}" : $"incomplete, {gpoError ?? "unreadable entries"}"));
        Evidence.PolFileRecords.Add("before the case: " + Describe(_policyBefore));
        Evidence.RegistryActions.Add($"before the case: {_registryBefore.Describe}");
        Evidence.RegistryActions.AddRange(_aggregateValue.Actions.Select(action => "aggregate value " + action));

        string detail =
            $"Policy folder {_treeBefore.Describe}; complete={_treeBefore.Complete}; run level baseline " +
            (guardComplete ? $"digest {_gpoBefore!.Digest}; " : $"incomplete ({gpoError ?? "unreadable entries"}); ") +
            $"policy file {Describe(_policyBefore)}; recovery-agent registry {_registryBefore.Describe}; " +
            $"aggregate value {_aggregateBefore.Describe}.";

        if (!treeComplete)
        {
            Evidence.Problems.AddRange(_treeBefore.Problems);
            return EndInconclusive(
                "snapshot",
                "The policy folder snapshot is incomplete or absent, so a byte identical tree cannot be proven and no " +
                $"edit was attempted. {detail}");
        }

        if (!guardComplete)
        {
            return EndInconclusive(
                "snapshot",
                "The run level policy folder baseline is incomplete, so the tree comparison after the restore cannot be " +
                $"proven and no edit was attempted. {detail}");
        }

        if (!_policyBefore.Valid)
        {
            return EndInconclusive(
                "snapshot",
                "The machine policy file does not parse, so the records before the case are unknown and no edit was " +
                $"attempted. {detail}");
        }

        if (!_registryBefore.Readable)
        {
            return EndInconclusive(
                "snapshot",
                "The recovery-agent registry key could not be read, so a baseline for the registry comparison is " +
                $"unavailable and no edit was attempted. {detail}");
        }

        if (!_aggregateBefore.Readable)
        {
            return EndInconclusive(
                "snapshot",
                "The aggregate recovery-agent value could not be read, so a baseline for the value comparison is " +
                $"unavailable and no edit was attempted. {detail}");
        }

        Record("snapshot", true, detail);
        return true;
    }

    private bool CheckPreconditions()
    {
        PolFileRecord[] efsRecords = _policyBefore!.Records.Where(IsEfsRecord).ToArray();
        Evidence.PolFileRecords.Add($"recovery-agent records before the case: {efsRecords.Length}");
        if (efsRecords.Length > 0)
        {
            return EndInconclusive(
                "precondition.no-local-agent",
                $"The machine policy file already holds {efsRecords.Length} Encrypting File System record(s), such as " +
                $"'{efsRecords[0].Describe}', so this case would replace a configured recovery agent and no edit was " +
                "attempted.");
        }

        if (_registryBefore!.Defined)
        {
            return EndInconclusive(
                "precondition.no-local-agent",
                $"The registry policy key '{EfsRegistryKey}' already holds {_registryBefore.Values.Count} value(s) and " +
                $"{_registryBefore.KeyPaths.Count} key(s), such as '{_registryBefore.FirstEntry}', so this case would " +
                "replace a configured recovery agent and no edit was attempted.");
        }

        Record(
            "precondition.no-local-agent",
            true,
            $"The machine policy file holds {_policyBefore.Records.Count} record(s) and no Encrypting File System " +
            $"record, and '{EfsRegistryKey}' is {(_registryBefore.Exists ? "present with no value and no agent key" : "absent")}, " +
            "so no recovery agent is configured locally.");
        return true;
    }

    private bool CreateThrowawayCertificate()
    {
        string path = Path.Combine(
            _config.DataRootFor(DataRootName),
            "efs-throwaway-recovery-agent-" + _config.RunId + ".cer");
        byte[] der;
        bool hasRecoveryUsage;
        bool privateKeyHeld;
        try
        {
            using RSA key = RSA.Create(2048);
            var request = new CertificateRequest(
                "CN=BWC throwaway EFS recovery agent " + _config.RunId,
                key,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
            var usages = new OidCollection { new Oid(FileRecoveryOid) };
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(usages, critical: true));
            using X509Certificate2 certificate = request.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddDays(-1),
                DateTimeOffset.UtcNow.AddDays(10));
            der = certificate.Export(X509ContentType.Cert);
            File.WriteAllBytes(path, der);
        }
        catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException or
            NotSupportedException)
        {
            Record(
                "certificate.throwaway",
                false,
                $"The throwaway recovery certificate could not be created under the run data root: " +
                $"{error.GetType().Name}: {error.Message}. No policy state was read for an edit and no dialog was opened.");
            return false;
        }

        using (X509Certificate2 parsed = X509CertificateLoader.LoadCertificate(der))
        {
            X509EnhancedKeyUsageExtension[] usages = parsed.Extensions.OfType<X509EnhancedKeyUsageExtension>().ToArray();
            hasRecoveryUsage = usages.Length == 1 &&
                usages[0].EnhancedKeyUsages.Count == 1 &&
                string.Equals(usages[0].EnhancedKeyUsages[0].Value, FileRecoveryOid, StringComparison.Ordinal);
            privateKeyHeld = parsed.HasPrivateKey;
        }

        _certificate = der;
        _certificatePath = path;
        string thumbprint = Convert.ToHexString(SHA1.HashData(der));
        _thumbprint = thumbprint;
        Evidence.Sandbox.Add($"throwaway certificate: '{path}', {der.Length} DER bytes, sha1 {thumbprint}");
        bool ok = der.Length > 0 && File.Exists(path) && hasRecoveryUsage && !privateKeyHeld;
        Record(
            "certificate.throwaway",
            ok,
            $"A self-signed certificate with the File Recovery usage '{FileRecoveryOid}' only was generated, its private " +
            $"key was discarded with the RSA object, and its {der.Length} DER bytes were written to '{path}'. Usage " +
            $"present once={hasRecoveryUsage}; the exported certificate holds a private key={privateKeyHeld} (must be " +
            $"False); SHA-1 thumbprint {thumbprint}.");
        return ok;
    }

    private void DriveApplication()
    {
        _editStarted = true;
        SecpolRun run = SecpolRun.OpenShipping(_shipExecutable!, _config.DataRootFor(DataRootName));
        _run = run;
        using var dialogs = new SystemFileDialogDriver(run.Session);
        bool page = run.OpenPublicKeyPolicies() && run.WaitForRowsContaining(EfsRow, DialogTimeout);
        bool sheet = page && run.SelectPolicyRow(EfsRow) && run.ClickProperties() &&
            run.WaitForDialog(SheetStatus, DialogTimeout);
        Record(
            "app.sheet-open",
            sheet,
            $"The '{PageCaption}' page was reached={page}; the '{EfsRow}' row sheet opened={sheet}; title=" +
            $"'{run.PageTitle}'; rows=[{string.Join(" | ", run.ListRows())}]; status='{run.PublicKeyDialogStatus}'.");
        if (!sheet)
        {
            Evidence.Problems.Add($"The '{EfsRow}' properties sheet of the shipping application did not open.");
            return;
        }

        if (!AddAgent(run, dialogs))
        {
            CloseSheet(run);
            return;
        }

        if (!ApplyAgent(run))
        {
            CloseSheet(run);
            return;
        }

        if (!VerifyCreated())
        {
            CloseSheet(run);
            return;
        }

        if (RemoveAgent(run))
        {
            _ = VerifyRemoved();
        }
        else
        {
            Evidence.Problems.Add("The removal of the throwaway recovery agent through the editor was not proven.");
        }

        CloseSheet(run);
    }

    private bool AddAgent(SecpolRun run, SystemFileDialogDriver dialogs)
    {
        bool wizard = run.StartDialogButtonInvoke(AddButton) &&
            run.WaitForDialogControlVisibleAndEnabled(WizardWelcome, DialogTimeout);
        bool selectPage = wizard && run.ClickDialogButton(WizardNext) &&
            run.WaitForDialogControlVisibleAndEnabled(WizardBrowse, DialogTimeout);
        SecpolDialogWindowObservation owner = selectPage
            ? run.InspectDialogWindowContaining(WizardBrowse)
            : SecpolDialogWindowObservation.NotFound;
        Record(
            "app.wizard-open",
            selectPage && owner.IsVerifiedWizard,
            $"Add invoked={wizard}; the Select recovery agents page opened={selectPage}; the wizard window was " +
            $"HWND=0x{owner.Hwnd.ToInt64():X}, title='{owner.Title}', class='{owner.ClassName}', " +
            $"foreground={owner.Foreground}, owner chain=[{string.Join(" -> ", owner.OwnerChain.Select(handle => $"0x{handle:X}"))}], " +
            $"diagnostic='{owner.Diagnostic}'.");
        if (!selectPage || !owner.IsVerifiedWizard)
        {
            Evidence.Problems.Add(
                $"The recovery-agent wizard was not the owned, verified modal of the sheet; diagnostic '{owner.Diagnostic}'.");
            return false;
        }

        bool browseStarted = run.StartDialogButtonInvoke(WizardBrowse);
        IntPtr dialog = browseStarted ? dialogs.WaitForOwnedOpenDialog(owner.Hwnd, DialogTimeout) : IntPtr.Zero;
        if (dialog == IntPtr.Zero)
        {
            Record(
                "app.open-dialog",
                false,
                $"Browse invoked={browseStarted}; no visible Open dialog of the application process was directly owned " +
                $"by the verified wizard HWND 0x{owner.Hwnd.ToInt64():X}, so no path was typed.");
            Evidence.Problems.Add("The wizard's real Open dialog was not found as the owned modal of the wizard.");
            return false;
        }

        CertificateFilterObservation filter = dialogs.ReadCertificateFilter(dialog, owner.Hwnd);
        Record(
            "app.open-dialog",
            filter.IsExactSingleCerFilter,
            $"The owned Open dialog HWND=0x{dialog.ToInt64():X} reported the file type filter '{filter.SelectedText}' " +
            $"with {filter.ItemCount?.ToString(CultureInfo.InvariantCulture) ?? "no"} item(s) and selected index " +
            $"{filter.SelectedIndex?.ToString(CultureInfo.InvariantCulture) ?? "none"}; the exact single .cer choice=" +
            $"{filter.IsExactSingleCerFilter}. {filter.Diagnostic}");
        if (!filter.IsExactSingleCerFilter)
        {
            _ = dialogs.TryCancelOwnedDialog(dialog, owner.Hwnd, DialogTimeout);
            Evidence.Problems.Add($"The native Open dialog did not offer the single certificate filter: {filter.Diagnostic}");
            return false;
        }

        string path = _certificatePath!;
        bool typed = dialogs.TrySetFileNameInOwnedDialog(dialog, owner.Hwnd, path, out string typeNotes);
        string acceptNotes = "not attempted because no path was typed.";
        bool accepted = typed && dialogs.TryAcceptOwnedDialog(dialog, owner.Hwnd, "Open", path, out acceptNotes);
        bool gone = accepted && dialogs.WaitGone(dialog, DialogTimeout);
        Record(
            "app.open-path",
            typed && accepted && gone,
            $"Typed the exact certificate path into the native file name edit={typed}; clicked the validated Open " +
            $"button={accepted}; the dialog closed={gone}. Type detail: {typeNotes} Open detail: {acceptNotes}");
        if (!gone)
        {
            _ = dialogs.TryCancelOwnedDialog(dialog, owner.Hwnd, TimeSpan.FromSeconds(2));
            Evidence.Problems.Add("The native Open dialog did not close on the typed certificate path.");
            return false;
        }

        string agentId = WizardAgentPrefix + _thumbprint;
        IReadOnlyList<string> wizardRows = run.DialogListItems(WizardAgents);
        bool staged = run.WaitForDialogControlVisibleAndEnabled(agentId, DialogTimeout) && wizardRows.Count == 1;
        Record(
            "app.wizard-staged",
            staged,
            $"The wizard must list exactly the generated certificate. Rows=[{string.Join(" | ", wizardRows)}]; the " +
            $"row for thumbprint {_thumbprint} became visible and enabled={staged}; wizard status " +
            $"'{run.PublicKeyWizardStatus}'.");
        if (!staged)
        {
            Evidence.Problems.Add($"The wizard did not stage the generated certificate; status '{run.PublicKeyWizardStatus}'.");
            return false;
        }

        bool completion = run.ClickDialogButton(WizardNext) &&
            run.WaitForDialogControlVisibleAndEnabled(WizardCompletion, DialogTimeout) &&
            run.DialogListItems(WizardCompletionAgents).Count == 1;
        Record(
            "app.wizard-completion",
            completion,
            $"The completion page opened={completion} and lists " +
            $"{run.DialogListItems(WizardCompletionAgents).Count} agent(s) " +
            $"[{string.Join(" | ", run.DialogListItems(WizardCompletionAgents))}].");
        if (!completion)
        {
            Evidence.Problems.Add("The wizard completion page did not list the staged recovery agent.");
            return false;
        }

        bool finished = run.ClickDialogButton(WizardFinish) &&
            run.WaitForPublicKeyDialogStatus(StagedStatus, DialogTimeout);
        IReadOnlyList<string> outerRows = run.DialogListItems(OuterAgents);
        bool outerStaged = finished && outerRows.Count == 1 &&
            outerRows[0].Contains(_thumbprint!, StringComparison.OrdinalIgnoreCase);
        Record(
            "app.agent-staged",
            outerStaged,
            $"Finish invoked={finished}; the sheet status is '{run.PublicKeyDialogStatus}' (must contain " +
            $"'{StagedStatus}'); the outer list holds {outerRows.Count} row(s) [{string.Join(" | ", outerRows)}] and the " +
            $"row names the thumbprint {_thumbprint}={outerStaged}.");
        if (!outerStaged)
        {
            Evidence.Problems.Add($"The sheet did not stage the generated recovery agent; status '{run.PublicKeyDialogStatus}'.");
            return false;
        }

        return true;
    }

    private bool ApplyAgent(SecpolRun run)
    {
        bool enabled = run.DialogButtonEnabled(ApplyButton);
        bool clicked = enabled && run.ClickDialogButton(ApplyButton);
        _applyInvoked = clicked;
        bool applied = clicked && run.WaitForPublicKeyDialogStatus(AppliedStatus, ApplyTimeout);
        Record(
            "app.agent-applied",
            applied,
            $"Apply enabled after the agent was staged={enabled}; Apply invoked={clicked}; status=" +
            $"'{run.PublicKeyDialogStatus}' (must contain '{AppliedStatus}').");
        if (!applied)
        {
            Evidence.Problems.Add($"The save did not report '{AppliedStatus}'; status='{run.PublicKeyDialogStatus}'.");
        }

        return applied;
    }

    private bool VerifyCreated()
    {
        PolFileContent after = PolFileReader.Read(PolicyPath);
        (IReadOnlyList<PolFileRecord> added, IReadOnlyList<PolFileRecord> removed) = CompareRecords(_policyBefore!, after);
        string certificateKey = EfsRecordKey + "\\" + CertificatesKeyName + "\\" + _thumbprint;
        string crlsKey = EfsRecordKey + "\\" + CrlsKeyName;
        string ctlsKey = EfsRecordKey + "\\" + CtlsKeyName;
        PolFileRecord? certificateRecord = after.Find(certificateKey, BlobValueName);
        PolFileRecord? aggregateRecord = after.Find(EfsRecordKey, AggregateValueName);
        PolFileRecord? crlsRecord = after.Find(crlsKey, DeleteValuesName);
        PolFileRecord? ctlsRecord = after.Find(ctlsKey, DeleteValuesName);
        Evidence.PolFileRecords.Add("after the save: " + Describe(after));

        bool fourRecords = after.Valid && added.Count == 4 && removed.Count == 0 && added.All(record =>
            IsRecord(record, certificateKey, BlobValueName) ||
            IsRecord(record, EfsRecordKey, AggregateValueName) ||
            IsRecord(record, crlsKey, DeleteValuesName) ||
            IsRecord(record, ctlsKey, DeleteValuesName));
        Record(
            "write.exactly-four-new-records",
            fourRecords,
            $"The save must add the certificate record, the aggregate, and the delete-values instruction of both empty " +
            $"certificate stores and nothing else. {_policyBefore!.Records.Count} record(s) before, {after.Records.Count} " +
            $"after; added=[{DescribeRecords(added)}]; removed=[{DescribeRecords(removed)}].");

        bool instructionsOk = IsDeleteValues(crlsRecord) && IsDeleteValues(ctlsRecord);
        Evidence.PolFileRecords.Add(
            $"empty store instructions: '{crlsKey}' {(crlsRecord is null ? "absent" : crlsRecord.Describe)}; " +
            $"'{ctlsKey}' {(ctlsRecord is null ? "absent" : ctlsRecord.Describe)}");
        Record(
            "write.empty-store-instructions",
            instructionsOk,
            $"'{crlsKey}' and '{ctlsKey}' must each hold '{DeleteValuesName}' as a {PolFileReader.TypeName(StringType)} " +
            $"of {DeleteValuesData.Length} bytes {FirstBytes(DeleteValuesData)}, so an applied aggregate does not keep a " +
            $"stale certificate store. CRLs rule present={IsDeleteValues(crlsRecord)}; CTLs rule " +
            $"present={IsDeleteValues(ctlsRecord)}.");

        bool certificateOk = certificateRecord is not null && certificateRecord.DataType == BinaryType &&
            HoldsEncodedCertificate(certificateRecord.Data);
        Evidence.PolFileRecords.Add(certificateRecord is null
            ? $"certificate record: absent at '{certificateKey}'"
            : $"certificate record: {certificateRecord.Describe}; first 8 data bytes {FirstBytes(certificateRecord.Data)}");
        Record(
            "write.certificate-record",
            certificateOk,
            $"The record at '{certificateKey}' named '{BlobValueName}' must be a binary whose {CertificateHeader.Length} " +
            $"header bytes are followed by the {_certificate!.Length} DER bytes of the generated certificate. Present=" +
            $"{certificateRecord is not null}; type={ShowType(certificateRecord)}; data " +
            $"{(certificateRecord is null ? "absent" : certificateRecord.Data.Length + " bytes")}; header " +
            $"{FirstBytes(CertificateHeader)}; DER held exactly={certificateOk}.");

        bool aggregateOk = aggregateRecord is not null && aggregateRecord.DataType == BinaryType &&
            HoldsSingleAgentAggregate(aggregateRecord.Data);
        Evidence.PolFileRecords.Add(aggregateRecord is null
            ? $"aggregate record: absent at '{EfsRecordKey}'"
            : $"aggregate record: {aggregateRecord.Describe}; first 8 data bytes {FirstBytes(aggregateRecord.Data)}");
        Record(
            "write.aggregate-record",
            aggregateOk,
            $"The record at '{EfsRecordKey}' named '{AggregateValueName}' must be a binary that starts with the " +
            $"{AggregateHeader.Length} aggregate header bytes {FirstBytes(AggregateHeader)}, announces one agent, and " +
            $"holds the DER bytes. Present={aggregateRecord is not null}; type={ShowType(aggregateRecord)}; data " +
            $"{(aggregateRecord is null ? "absent" : aggregateRecord.Data.Length + " bytes")}; observed first 8 bytes " +
            $"{(aggregateRecord is null ? "absent" : FirstBytes(aggregateRecord.Data))}.");

        bool treeOk = CheckTree("write.tree-after-save", "after the save");
        bool gptOk = CheckGptIni();
        ObserveRegistry("after the save");
        return fourRecords && instructionsOk && certificateOk && aggregateOk && treeOk && gptOk;
    }

    private bool RemoveAgent(SecpolRun run)
    {
        bool selected = run.SelectPublicKeyRecoveryAgent(_thumbprint!);
        bool removed = selected && run.ClickDialogButton(RemoveButton) &&
            run.WaitForPublicKeyDialogStatus(RemovedStatus, DialogTimeout);
        IReadOnlyList<string> outerRows = run.DialogListItems(OuterAgents);
        bool draftCleared = removed && outerRows.Count == 0;
        Record(
            "app.agent-removed-from-draft",
            draftCleared,
            $"The agent row was selected={selected}; Remove invoked={removed}; status='{run.PublicKeyDialogStatus}' " +
            $"(must contain '{RemovedStatus}'); the outer list holds {outerRows.Count} row(s) " +
            $"[{string.Join(" | ", outerRows)}].");
        if (!draftCleared)
        {
            Evidence.Problems.Add($"The draft removal of the throwaway agent was not proven; status '{run.PublicKeyDialogStatus}'.");
            return false;
        }

        bool enabled = run.DialogButtonEnabled(ApplyButton);
        bool clicked = enabled && run.ClickDialogButton(ApplyButton);
        bool applied = clicked && run.WaitForPublicKeyDialogStatus(AppliedStatus, ApplyTimeout);
        _agentRemoved = applied;
        Record(
            "app.removal-applied",
            applied,
            $"Apply enabled after the draft was cleared={enabled}; Apply invoked={clicked}; status=" +
            $"'{run.PublicKeyDialogStatus}' (must contain '{AppliedStatus}').");
        if (!applied)
        {
            Evidence.Problems.Add($"The removal did not report '{AppliedStatus}'; status='{run.PublicKeyDialogStatus}'.");
        }

        return applied;
    }

    private bool VerifyRemoved()
    {
        PolFileContent after = PolFileReader.Read(PolicyPath);
        (IReadOnlyList<PolFileRecord> added, IReadOnlyList<PolFileRecord> removed) = CompareRecords(_policyBefore!, after);
        bool noRecoveryRecord = !after.Records.Any(IsEfsRecord);
        bool exact = after.Valid && added.Count == 0 && removed.Count == 0 && noRecoveryRecord;
        Evidence.PolFileRecords.Add("after the removal: " + Describe(after));
        Evidence.PolFileRecords.Add(
            $"after the removal: added=[{DescribeRecords(added)}]; removed=[{DescribeRecords(removed)}]");
        Record(
            "write.removal-restores-records",
            exact,
            "After the removal the policy file must hold no Encrypting File System record and every other record must " +
            $"keep its bytes. No recovery-agent record remains={noRecoveryRecord}; added=[{DescribeRecords(added)}]; " +
            $"removed=[{DescribeRecords(removed)}].");
        bool treeOk = CheckTree("write.tree-after-removal", "after the removal");
        return exact && treeOk;
    }

    private bool CheckTree(string checkId, string when)
    {
        LiveGpoTreeSnapshot now = LiveGpoTreeSnapshot.Capture(PolicyRoot);
        IReadOnlyList<string> differences = _treeBefore!.CompareWith(now);
        var createdFolders = new List<string>();
        var unexpected = new List<string>();
        foreach (string difference in differences)
        {
            if (IsPolicyFileChange(difference))
            {
                continue;
            }

            string? folder = CreatedEmptyFolder(difference, now);
            if (folder is not null)
            {
                createdFolders.Add(folder);
                continue;
            }

            unexpected.Add(difference);
        }

        _treeAfterSave = now;
        Evidence.GpoTreeActions.Add(
            $"{when}: digest {now.Digest}, {differences.Count} difference(s), {createdFolders.Count} empty folder(s) " +
            $"the save created, {unexpected.Count} outside the policy files");
        Evidence.GpoDifferences.AddRange(differences);
        Record(
            checkId,
            unexpected.Count == 0,
            $"The policy folder must change only in '{PolicyRelative}' and '{GptIniRelative}' {when}; an added folder is " +
            "tolerated only while it holds no file, and the restore removes it. " +
            $"{now.Describe}; created empty folders=[{string.Join("; ", createdFolders)}]; differences: " +
            $"{(differences.Count == 0 ? "none" : string.Join("; ", differences.Take(20)))}.");
        return unexpected.Count == 0;
    }

    /// <summary>The folder path when the difference is an added folder that holds no file in the captured tree.</summary>
    private static string? CreatedEmptyFolder(string difference, LiveGpoTreeSnapshot now)
    {
        if (!difference.StartsWith("folder added: ", StringComparison.Ordinal))
        {
            return null;
        }

        string? folder = ExtractQuoted(difference);
        if (folder is null || !now.Folders.Contains(folder, StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        string prefix = folder + Path.DirectorySeparatorChar;
        return now.Files.Any(file => file.RelativePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            ? null
            : folder;
    }

    private bool CheckGptIni()
    {
        LiveGpoFile? before = _treeBefore!.Find(GptIniRelative);
        LiveGpoFile? now = _treeAfterSave!.Find(GptIniRelative);
        uint? versionBefore = before is null ? null : LiveSaveFiles.GptVersion(LiveSaveFiles.Text(before.Bytes));
        uint? versionAfter = now is null ? null : LiveSaveFiles.GptVersion(LiveSaveFiles.Text(now.Bytes));
        bool unchanged = SameFile(before, now);
        bool bumped = versionBefore is { } low && versionAfter is { } high && high > low;
        Evidence.GpoTreeActions.Add(
            $"'{GptIniRelative}' after the save: {(now is null ? "absent" : now.Describe)}; Version {Show(versionBefore)} " +
            $"-> {Show(versionAfter)}");
        Record(
            "write.version-file",
            unchanged || bumped,
            $"'{GptIniRelative}' after the save: {(unchanged ? "byte identical" : "changed")}; Version " +
            $"{Show(versionBefore)} -> {Show(versionAfter)} (a change must increase the version)={bumped}.");
        return unchanged || bumped;
    }

    private void ObserveRegistry(string when)
    {
        EfsPolicyRegistrySnapshot snapshot = EfsPolicyRegistry.Capture();
        LiveRegistrySnapshot value = _aggregateValue.Capture();
        Evidence.RegistryActions.Add($"{when}: {snapshot.Describe}; holds the thumbprint={snapshot.HoldsThumbprint(_thumbprint)}");
        Evidence.RegistryActions.Add($"{when}: aggregate value {value.Describe}");
    }

    private void CloseSheet(SecpolRun run)
    {
        if (!run.WaitForDialog(SheetStatus, TimeSpan.FromMilliseconds(250)))
        {
            return;
        }

        bool closed = run.ClickDialogButton(CancelButton) && run.WaitForDialogGone(SheetStatus, DialogTimeout);
        Record(
            "app.sheet-closed",
            closed,
            closed ? "Cancel closed the recovery-agent sheet." : "The recovery-agent sheet stayed open after Cancel.");
    }

    private void CloseApplication()
    {
        SecpolRun? run = _run;
        if (run is null)
        {
            return;
        }

        _run = null;
        try
        {
            run.Dispose();
            Record("app.closed", true, "The shipping application was closed before the restore.");
        }
        catch (Exception error)
        {
            Record("app.closed", false, $"{error.GetType().Name}: {error.Message}");
        }
    }

    private void RestoreAndCompare()
    {
        if (_treeBefore is null)
        {
            Evidence.RestoreActions.Add("No snapshot was taken, so this case read no policy file and saved no agent.");
            Evidence.RestoreResult = "not-run: no snapshot was taken";
            Evidence.RegistryRestore = "not-run: no snapshot was taken";
            return;
        }

        if (!_editStarted)
        {
            Evidence.RestoreActions.Add(NotRunReason);
            Evidence.RestoreResult = NotRunReason;
            Evidence.RegistryRestore = NotRunReason;
            if (_treeBefore.Complete)
            {
                _ = _treeBefore.MatchesSnapshot(out string unchangedDetail);
                E2EResults.Note(Prefix + "restore.not-run", $"{NotRunReason}. Read-only reread: {unchangedDetail}");
            }

            return;
        }

        Evidence.RestoreActions.Add(
            "product-side removal: " +
            (_agentRemoved
                ? "the case removed the agent through the editor, so the restore removes an agent only if the policy "
                    + "still holds a record for this run."
                : _applyInvoked
                    ? "the case saved the agent but never removed it, so the restore removes it through the shipping editor."
                    : "the case never invoked Apply, so the restore removes an agent only if the policy still holds a "
                        + "record for this run."));
        bool removalClean = RemoveOwnAgentThroughProduct("restore");
        _ = SettleRegistry("restore.registry-after-removal", "after the product-side removal", repair: true);

        IReadOnlyList<string> actions = _treeBefore.Restore();
        Evidence.GpoTreeActions.AddRange(actions);
        Evidence.RestoreActions.AddRange(actions);
        bool actionsClean = removalClean && actions.All(action =>
            !action.Contains("FAILED", StringComparison.Ordinal) &&
            !action.Contains("left in place", StringComparison.Ordinal));
        Record(
            "restore.actions",
            actionsClean,
            actionsClean
                ? $"Every restore action completed: {string.Join("; ", actions)}"
                : string.Join("; ", actions));

        bool matches = _treeBefore.MatchesSnapshot(out string matchesDetail);
        Evidence.RestoreResult = matches ? matchesDetail : "FAILED: " + matchesDetail;
        Record("restore.bytes", matches, $"Independent reread of '{PolicyRoot}' after the restore. {matchesDetail}");

        CompareRecordsAfterRestore();
        _ = SettleRegistry("restore.registry", "after the byte restore", repair: false);
        CompareAggregateValue();
        ComparePolicyFolder();
    }

    private bool RemoveOwnAgentThroughProduct(string when)
    {
        PolFileContent current = PolFileReader.Read(PolicyPath);
        PolFileRecord[] held = current.Valid ? current.Records.Where(IsEfsRecord).ToArray() : [];
        EfsPolicyRegistrySnapshot registry = EfsPolicyRegistry.Capture();
        bool registryHolds = registry.Readable && registry.HoldsThumbprint(_thumbprint);
        Evidence.PolFileRecords.Add($"{when}: {Describe(current)}, {held.Length} recovery-agent record(s)");
        Evidence.RegistryActions.Add($"{when}: {registry.Describe}; holds the thumbprint={registryHolds}");
        if (held.Length == 0)
        {
            Evidence.RestoreActions.Add(
                $"{when}: the policy file holds no recovery-agent record, so the product-side removal is not needed " +
                $"(the registry reports holds the thumbprint={registryHolds}).");
            return true;
        }

        if (_thumbprint is null)
        {
            Evidence.RestoreActions.Add(
                $"{when}: the policy file holds a recovery-agent record but this run recorded no thumbprint, so the " +
                "product-side removal cannot name the agent and is not attempted.");
            return false;
        }

        SecpolRun? run = null;
        try
        {
            run = SecpolRun.OpenShipping(_shipExecutable!, _config.DataRootFor(DataRootName + "-restore"));
            bool opened = run.OpenPublicKeyPolicies() && run.WaitForRowsContaining(EfsRow, DialogTimeout) &&
                run.SelectPolicyRow(EfsRow) && run.ClickProperties() && run.WaitForDialog(SheetStatus, DialogTimeout);
            bool selected = opened && run.SelectPublicKeyRecoveryAgent(_thumbprint!);
            bool removed = selected && run.ClickDialogButton(RemoveButton) &&
                run.WaitForPublicKeyDialogStatus(RemovedStatus, DialogTimeout);
            bool applied = removed && run.ClickDialogButton(ApplyButton) &&
                run.WaitForPublicKeyDialogStatus(AppliedStatus, ApplyTimeout);
            Evidence.RestoreActions.Add(
                $"{when}: sheet={opened}, row selected={selected}, Remove={removed}, applied={applied}; status=" +
                $"'{run.PublicKeyDialogStatus}'.");
            return applied;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Evidence.RestoreActions.Add(
                $"{when}: the shipping application could not be driven: {error.GetType().Name}: {error.Message}");
            return false;
        }
        finally
        {
            if (run is not null)
            {
                try
                {
                    run.Dispose();
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    Evidence.Problems.Add(
                        $"{when}: the shipping application did not close: {error.GetType().Name}: {error.Message}");
                }
            }
        }
    }

    private void CompareRecordsAfterRestore()
    {
        if (_policyBefore is null)
        {
            Record("restore.pol-records", false,
                "The machine policy file baseline was never read, so the records after the restore cannot be compared.");
            return;
        }

        PolFileContent after = PolFileReader.Read(PolicyPath);
        (IReadOnlyList<PolFileRecord> added, IReadOnlyList<PolFileRecord> removed) = CompareRecords(_policyBefore, after);
        bool same = after.Valid && added.Count == 0 && removed.Count == 0;
        Evidence.PolFileRecords.Add("after the restore: " + Describe(after));
        Record(
            "restore.pol-records",
            same,
            $"The policy file after the restore: {_policyBefore.Records.Count} record(s) in the snapshot, " +
            $"{after.Records.Count} now; added=[{DescribeRecords(added)}]; removed=[{DescribeRecords(removed)}].");
    }

    private bool SettleRegistry(string checkId, string when, bool repair)
    {
        if (_registryBefore is null)
        {
            if (repair)
            {
                Evidence.RegistryRestore = "FAILED: the registry baseline was never captured";
            }

            Record(checkId, false, $"The '{EfsRegistryKey}' baseline was never captured, so it cannot be compared.");
            return false;
        }

        EfsPolicyRegistrySnapshot before = _registryBefore;
        EfsPolicyRegistrySnapshot settled = WaitForRegistry(before.Digest, NativeSettleTimeout);
        bool same = settled.Readable && string.Equals(settled.Digest, before.Digest, StringComparison.Ordinal);
        if (!same && repair && !_registryRepairAttempted && settled.HoldsThumbprint(_thumbprint))
        {
            _registryRepairAttempted = true;
            Evidence.RestoreActions.Add(
                $"registry repair {when}: the key still holds a record for this run, so one attributable " +
                "product-side removal is attempted.");
            bool repaired = RemoveOwnAgentThroughProduct("registry repair");
            settled = WaitForRegistry(before.Digest, TimeSpan.FromSeconds(5));
            same = settled.Readable && string.Equals(settled.Digest, before.Digest, StringComparison.Ordinal);
            Evidence.RestoreActions.Add(
                $"registry repair {when}: the product-side removal reported {repaired}; the digest now " +
                $"{(same ? "matches" : "still differs from")} the snapshot.");
        }

        Evidence.RegistryActions.Add($"{when}: {settled.Describe}; matches the snapshot={same}");
        if (repair)
        {
            Evidence.RegistryRestore = same
                ? $"the key equals the snapshot: {before.Describe}"
                : $"FAILED: the key differs from the snapshot after a {NativeSettleSeconds} second wait: before " +
                    $"{before.Describe}, now {settled.Describe}";
        }

        Record(
            checkId,
            same,
            $"'{EfsRegistryKey}' {when} must equal the snapshot. Before {before.Describe}; after {settled.Describe} " +
            $"(waited up to {NativeSettleSeconds} seconds, repair allowed={repair}, repair " +
            $"attempted={_registryRepairAttempted}). The case writes no registry value itself.");
        return same;
    }

    private void CompareAggregateValue()
    {
        if (_aggregateBefore is null)
        {
            Evidence.RegistryRestore += "; aggregate value: FAILED: the baseline was never captured";
            Record("restore.aggregate-value", false,
                $"The '{_aggregateValue.DisplayPath}' baseline was never captured, so it cannot be compared.");
            return;
        }

        LiveRegistrySnapshot before = _aggregateBefore;
        IReadOnlyList<string> actions = _aggregateValue.Restore();
        Evidence.RegistryActions.AddRange(actions.Select(action => "aggregate value " + action));
        LiveRegistrySnapshot settled = WaitForAggregateValue(before, TimeSpan.FromSeconds(5));
        bool same = settled.SameAs(before);
        Evidence.RegistryRestore += $"; aggregate value: {_aggregateValue.RestoreDetail}";
        Record(
            "restore.aggregate-value",
            same,
            $"'{_aggregateValue.DisplayPath}' must equal the snapshot. Before {before.Describe}; now " +
            $"{settled.Describe}. Restore detail: {_aggregateValue.RestoreDetail}");
    }

    private LiveRegistrySnapshot WaitForAggregateValue(LiveRegistrySnapshot expected, TimeSpan timeout)
    {
        LiveRegistrySnapshot latest = _aggregateValue.Capture();
        DateTime deadline = DateTime.UtcNow + timeout;
        while (!latest.SameAs(expected) && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(1000);
            latest = _aggregateValue.Capture();
        }

        return latest;
    }

    private EfsPolicyRegistrySnapshot WaitForRegistry(string expectedDigest, TimeSpan timeout)
    {
        EfsPolicyRegistrySnapshot latest = EfsPolicyRegistry.Capture();
        DateTime deadline = DateTime.UtcNow + timeout;
        while (!string.Equals(latest.Digest, expectedDigest, StringComparison.Ordinal) && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(1000);
            latest = EfsPolicyRegistry.Capture();
        }

        return latest;
    }

    private void ComparePolicyFolder()
    {
        if (_gpoBefore is null)
        {
            Record("gpo-tree", false, "The run-level policy folder baseline was never captured, so it cannot be compared.");
            return;
        }

        GpoGuard.Snapshot? after = SecpolElevatedReadOnlyTests.TryCaptureGpo(out string? error);
        IReadOnlyList<string> differences = after is null
            ? [$"after capture failed: {error}"]
            : GpoGuard.Compare(_gpoBefore, after);
        Evidence.GpoTreeActions.Add($"policy folder after the restore: digest {after?.Digest ?? "unavailable"}");
        Evidence.GpoDifferences.AddRange(differences);
        Record(
            "gpo-tree",
            after is not null && differences.Count == 0,
            differences.Count == 0
                ? $"The real policy folder is unchanged after the restore: digest {_gpoBefore.Digest}."
                : $"The real policy folder differs after the restore: {string.Join("; ", differences.Take(20))}.");
    }

    private void WriteArtifact()
    {
        string? path = Evidence.Write(_config);
        if (path is null)
        {
            Record(
                "artifact",
                false,
                $"The evidence artifact was not written. Problems=[{string.Join("; ", Evidence.Problems)}].");
            return;
        }

        Record("artifact", true, $"Wrote the live-case evidence to '{path}'.");
    }

    private static bool IsDeleteValues(PolFileRecord? record) =>
        record is not null && record.DataType == StringType && record.Data.AsSpan().SequenceEqual(DeleteValuesData);

    private bool HoldsEncodedCertificate(byte[] data) =>
        data.Length == CertificateHeader.Length + sizeof(uint) + _certificate!.Length &&
        data.AsSpan(0, CertificateHeader.Length).SequenceEqual(CertificateHeader) &&
        BitConverter.ToUInt32(data, CertificateHeader.Length) == (uint)_certificate.Length &&
        data.AsSpan(CertificateHeader.Length + sizeof(uint)).SequenceEqual(_certificate);

    private bool HoldsSingleAgentAggregate(byte[] data) =>
        data.Length >= AggregateHeader.Length + sizeof(uint) &&
        data.AsSpan(0, AggregateHeader.Length).SequenceEqual(AggregateHeader) &&
        BitConverter.ToUInt32(data, AggregateHeader.Length) == 1 &&
        data.AsSpan().IndexOf(_certificate) >= 0;

    private static bool IsRecord(PolFileRecord record, string keyPath, string valueName) =>
        record.KeyPath.Equals(keyPath, StringComparison.OrdinalIgnoreCase) &&
        record.ValueName.Equals(valueName, StringComparison.OrdinalIgnoreCase);

    private static bool IsEfsRecord(PolFileRecord record) =>
        record.KeyPath.Equals(EfsRecordKey, StringComparison.OrdinalIgnoreCase) ||
        record.KeyPath.StartsWith(EfsRecordKey + "\\", StringComparison.OrdinalIgnoreCase);

    private bool IsPolicyFileChange(string difference)
    {
        string? path = ExtractQuoted(difference);
        return path is not null &&
            (path.Equals(PolicyRelative, StringComparison.OrdinalIgnoreCase) ||
                path.Equals(GptIniRelative, StringComparison.OrdinalIgnoreCase));
    }

    private static string? ExtractQuoted(string text)
    {
        int start = text.IndexOf('\'', StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        int end = text.IndexOf('\'', start + 1);
        return end > start ? text[(start + 1)..end] : null;
    }

    private static bool SameFile(LiveGpoFile? before, LiveGpoFile? after) =>
        before is null ? after is null : after is not null && after.Bytes.AsSpan().SequenceEqual(before.Bytes);

    private static (IReadOnlyList<PolFileRecord> Added, IReadOnlyList<PolFileRecord> Removed) CompareRecords(
        PolFileContent before,
        PolFileContent after)
    {
        var remaining = new Dictionary<string, List<PolFileRecord>>(StringComparer.Ordinal);
        foreach (PolFileRecord record in before.Records)
        {
            string key = Signature(record);
            if (!remaining.TryGetValue(key, out List<PolFileRecord>? bucket))
            {
                bucket = [];
                remaining[key] = bucket;
            }

            bucket.Add(record);
        }

        var added = new List<PolFileRecord>();
        foreach (PolFileRecord record in after.Records)
        {
            string key = Signature(record);
            if (remaining.TryGetValue(key, out List<PolFileRecord>? bucket) && bucket.Count > 0)
            {
                bucket.RemoveAt(bucket.Count - 1);
                continue;
            }

            added.Add(record);
        }

        var removed = new List<PolFileRecord>();
        foreach (List<PolFileRecord> bucket in remaining.Values)
        {
            removed.AddRange(bucket);
        }

        return (added, removed);
    }

    private static string Signature(PolFileRecord record) =>
        string.Join('|', record.KeyPath.ToLowerInvariant(), record.ValueName.ToLowerInvariant(),
            record.DataType.ToString(CultureInfo.InvariantCulture), Convert.ToHexString(record.Data));

    private static string DescribeRecords(IReadOnlyList<PolFileRecord> records) =>
        records.Count == 0 ? "none" : string.Join("; ", records.Select(record => record.Describe));

    private static string Describe(PolFileContent content) =>
        content.Valid ? $"{content.Records.Count} record(s), version {content.Version}" : "unreadable, " + content.Problem;

    private static string FirstBytes(byte[] data) =>
        data.Length == 0 ? "none" : Convert.ToHexString(data.AsSpan(0, Math.Min(data.Length, 8)));

    private static string Show(uint? value) =>
        value is { } number ? number.ToString(CultureInfo.InvariantCulture) : "unreadable";

    private static string ShowType(PolFileRecord? record) =>
        record is null ? "absent" : PolFileReader.TypeName(record.DataType);

    private bool EndInconclusive(string suffix, string reason)
    {
        Inconclusive = reason;
        E2EResults.Note(Prefix + suffix + ".inconclusive", reason);
        return false;
    }

    private void Record(string suffix, bool pass, string notes) => E2EResults.Record(Prefix + suffix, pass, notes);
}

/// <summary>One value below the machine recovery-agent policy key, with the key path it was read from.</summary>
internal sealed record EfsRegistryValue(string OwnerPath, string Name, RegistryValueKind Kind, string Digest);

/// <summary>
/// The state of <c>HKLM\SOFTWARE\Policies\Microsoft\SystemCertificates\EFS</c>, read through the 64-bit view and never
/// written. A value anywhere below it, or a thumbprint key below <c>Certificates</c>, is a configured recovery agent;
/// an empty container key such as an empty <c>CRLs</c> is not.
/// </summary>
internal sealed record EfsPolicyRegistrySnapshot(
    bool Exists,
    IReadOnlyList<string> KeyPaths,
    IReadOnlyList<EfsRegistryValue> Values,
    string? Error)
{
    internal bool Readable => Error is null;

    /// <summary>True when a value or a certificate key below the policy key is present.</summary>
    internal bool Defined => Values.Count > 0 || AgentKeys.Count > 0;

    /// <summary>The first entry the describe line names, so the reason a case stops is concrete.</summary>
    internal string FirstEntry => AgentKeys.Count > 0
        ? AgentKeys[0]
        : Values.Count > 0 ? Values[0].Name : KeyPaths.Count > 0 ? KeyPaths[0] : string.Empty;

    internal string Digest => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(DigestText())));

    internal string Describe => Error is not null
        ? "unreadable: " + Error
        : $"key {(Exists ? "present" : "absent")}, {AgentKeys.Count} certificate key(s), {Values.Count} value(s), " +
            $"{KeyPaths.Count} key(s) in all, digest {(Readable ? Digest[..16] : "unavailable")}";

    /// <summary>True when a certificate key names the given thumbprint. A null thumbprint names nothing.</summary>
    internal bool HoldsThumbprint(string? thumbprint)
    {
        return !string.IsNullOrWhiteSpace(thumbprint) &&
            KeyPaths.Any(path => path.Contains(thumbprint, StringComparison.OrdinalIgnoreCase));
    }

    private static string CertificatesPrefix => "Certificates\\";

    /// <summary>The thumbprint keys below the certificate store; an empty container key holds no agent.</summary>
    private IReadOnlyList<string> AgentKeys =>
        KeyPaths.Where(path => path.StartsWith(CertificatesPrefix, StringComparison.OrdinalIgnoreCase)).ToArray();

    private string DigestText() => string.Join(
        "\n",
        AgentKeys.Select(key => "key|" + key.ToLowerInvariant()).Concat(Values.Select(value =>
            string.Join('|', "value", value.OwnerPath.ToLowerInvariant(), value.Name.ToLowerInvariant(),
                ((int)value.Kind).ToString(CultureInfo.InvariantCulture), value.Digest))));
}

/// <summary>
/// The test's own read of the machine recovery-agent policy key. It calls no product code, opens the key read only, and
/// reports the exception type, so an absent key is never mistaken for an unreadable one.
/// </summary>
internal static class EfsPolicyRegistry
{
    private const string KeyPath = @"SOFTWARE\Policies\Microsoft\SystemCertificates\EFS";
    private const int MaximumKeys = 512;
    private const int MaximumDepth = 8;

    internal static EfsPolicyRegistrySnapshot Capture()
    {
        try
        {
            using RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? key = root.OpenSubKey(KeyPath, writable: false);
            if (key is null)
            {
                return new EfsPolicyRegistrySnapshot(false, [], [], null);
            }

            var keys = new List<string>();
            var values = new List<EfsRegistryValue>();
            var problems = new List<string>();
            Walk(key, string.Empty, keys, values, problems);
            if (problems.Count != 0)
            {
                return new EfsPolicyRegistrySnapshot(true, keys, values, string.Join("; ", problems));
            }

            return new EfsPolicyRegistrySnapshot(
                true,
                keys.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray(),
                values
                    .OrderBy(value => value.OwnerPath, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(value => value.Name, StringComparer.OrdinalIgnoreCase)
                    .ToArray(),
                null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return new EfsPolicyRegistrySnapshot(false, [], [], $"{error.GetType().Name}: {error.Message}");
        }
    }

    private static void Walk(
        RegistryKey key,
        string relative,
        List<string> keys,
        List<EfsRegistryValue> values,
        List<string> problems)
    {
        int depth = relative.Length == 0 ? 0 : relative.Split('\\').Length;
        if (depth >= MaximumDepth)
        {
            problems.Add($"'{relative}': deeper than {MaximumDepth} levels, not followed");
            return;
        }

        ReadValues(key, relative, values);
        string[] children = key.GetSubKeyNames();
        if (keys.Count + children.Length > MaximumKeys)
        {
            problems.Add($"'{relative}': the walk exceeded {MaximumKeys} keys and stopped");
            return;
        }

        foreach (string child in children)
        {
            string childRelative = relative.Length == 0 ? child : relative + "\\" + child;
            keys.Add(childRelative);
            using RegistryKey? childKey = key.OpenSubKey(child, writable: false);
            if (childKey is null)
            {
                problems.Add($"'{childRelative}': the key could not be opened");
                continue;
            }

            Walk(childKey, childRelative, keys, values, problems);
        }
    }

    private static void ReadValues(RegistryKey key, string relative, List<EfsRegistryValue> values)
    {
        foreach (string name in key.GetValueNames().OrderBy(item => item, StringComparer.OrdinalIgnoreCase))
        {
            object? data = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            RegistryValueKind kind = key.GetValueKind(name);
            values.Add(new EfsRegistryValue(
                relative,
                name,
                kind,
                Convert.ToHexString(SHA256.HashData(Canonical(data)))));
        }
    }

    private static byte[] Canonical(object? data) => data switch
    {
        null => [],
        int number => BitConverter.GetBytes(number),
        long wide => BitConverter.GetBytes(wide),
        string text => Encoding.Unicode.GetBytes(text),
        string[] lines => Encoding.Unicode.GetBytes(string.Join("\0", lines) + "\0"),
        byte[] raw => raw,
        _ => Encoding.Unicode.GetBytes(Convert.ToString(data, CultureInfo.InvariantCulture) ?? string.Empty),
    };
}
