using System.Globalization;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using Bwc.E2E.Harness;
using Bwc.Gpo.Refresh;
using Bwc.Gpo.Store;
using Microsoft.Management.Infrastructure;
using Microsoft.Management.Infrastructure.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Bwc.E2E.Secpol;

/// <summary>
/// Elevated, effect neutral live save of the Windows Firewall family through the shipping BwcSecpol.exe: the New Rule
/// wizard creates one Block rule for a program that never exists, the properties sheet changes its description, remote
/// address, program and service, and the toolbar deletes it again. The application persists through the NetSecurity CIM
/// provider into the local firewall store, which is the local Group Policy object's own firewall store, so only
/// Machine\Registry.pol and gpt.ini may change, and only as the record level rules of FirewallPolicyFileProof allow. The
/// active store shows whether the application also made Windows use the change. Failure modes:
/// docs/failure-modes/secpol-live-save-firewall.md.
/// </summary>
[TestClass]
public sealed class SecpolLiveSaveFirewallTests
{
    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("Elevated")]
    [TestCategory("E2EOnly")]
    public void SecpolLiveSave_FirewallInertBlockRuleCreateEditDeleteAndRestore()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var liveCase = new FirewallInertBlockRuleLiveCase(GuiGate.Config);
        liveCase.Run();

        IReadOnlyList<string> failures = liveCase.FailuresSinceStart;
        Assert.AreEqual(
            0,
            failures.Count,
            $"Elevated Firewall live save failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
        if (liveCase.Inconclusive is { } reason)
        {
            Assert.Inconclusive(reason);
        }
    }
}

/// <summary>
/// One run of the Firewall live case. Every step records its checks and its evidence; Run never throws, so the artifact
/// and the restore always happen.
/// </summary>
internal sealed class FirewallInertBlockRuleLiveCase
{
    private const string RunNamePrefix = "BWC-E2E-";
    private const string InboundRulesRow = "Inbound Rules";
    private const string WizardType = "SecpolFirewallRuleWizardType";
    private const string WizardNext = "SecpolFirewallWizardNext";
    private const string WizardFinish = "SecpolFirewallWizardFinish";
    private const string WizardCancel = "SecpolFirewallWizardCancel";
    private const string WizardProgram = "SecpolFirewallWizardProgram";
    private const string WizardAction = "SecpolFirewallWizardAction";
    private const string WizardProfiles = "SecpolFirewallWizardProfiles";
    private const string WizardName = "SecpolFirewallWizardName";
    private const string PropertiesStatus = "SecpolFirewallRulePropertiesStatus";
    private const string PropertiesDescription = "SecpolFirewallRuleDescription";
    private const string PropertiesRemoteAddresses = "SecpolFirewallRuleRemoteAddresses";
    private const string PropertiesProgram = "SecpolFirewallRuleProgram";
    private const string PropertiesService = "SecpolFirewallRuleService";
    private const string PropertiesApply = "SecpolFirewallRulePropertiesApply";
    private const string PropertiesCancel = "SecpolFirewallRulePropertiesCancel";
    private const string DeleteConfirmation = "DialogMessage";
    private const string DeleteConfirmButton = "DialogPrimary";
    private const string DeleteCancelButton = "DialogSecondary";
    private const string CreatedStatus = "Created and verified";
    private const string AppliedStatus = "Applied and verified";
    private const string BlockAction = "Block";
    private const string NotRunReason =
        "not-run: the case stopped before the shipping application was launched, so nothing was edited";
    private const int NativeSettleSeconds = 30;
    private const int RepairSettleSeconds = 5;
    private const int AppliedPolicySeconds = 60;
    private const string RemoteAddress = "10.0.0.0/8";
    private const string ServiceName = "Dnscache";
    private const uint InboundDirection = 1;
    private const uint BlockActionCode = 4;
    private const uint EnabledState = 1;

    private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan StatusTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan NativeSettleTimeout = TimeSpan.FromSeconds(NativeSettleSeconds);
    private static readonly TimeSpan RepairSettleTimeout = TimeSpan.FromSeconds(RepairSettleSeconds);
    private static readonly TimeSpan AppliedPolicyTimeout = TimeSpan.FromSeconds(AppliedPolicySeconds);

    /// <summary>The planned remote address as it was typed, and in the form that Windows returns.</summary>
    private static readonly string[] RemoteAddressForms = [RemoteAddress, "10.0.0.0/255.0.0.0"];

    private readonly E2EConfig _config;
    private readonly int _checkStart;
    private LiveGpoTreeSnapshot? _treeBefore;
    private GpoGuard.Snapshot? _gpoBefore;
    private FirewallRealSaveReadOnlyPreflight.NativeSnapshot? _storeBefore;
    private FirewallRealSaveReadOnlyPreflight.NativeSnapshot? _storeAfterCreate;
    private SecpolRun? _run;
    private bool _createAttempted;
    private bool _deleteConfirmed;
    private bool _editStarted;
    private PolFileRecord? _ruleRecord;
    private FirewallPolicyProof? _deleteProof;
    private AppliedFirewallPolicy? _appliedBefore;

    internal FirewallInertBlockRuleLiveCase(E2EConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
        _checkStart = E2EResults.CheckCount;
        PolicyRoot = GpoGuard.RealRoot;
        RuleName = RunNamePrefix + config.RunId;
        ProgramPath = ProgramPathOf(RuleName);
        PolRelative = Path.GetRelativePath(PolicyRoot, GpoFileNames.PolPath(PolicyRoot, GpoSide.Machine));
        GptIniRelative = Path.GetRelativePath(PolicyRoot, GpoFileNames.GptIniPath(PolicyRoot));
        Description = "BWC-E2E firewall rule description " + config.RunId;
        Evidence = new LiveCaseEvidence(Slug, config.RunId, DateTimeOffset.UtcNow);
    }

    internal string Slug => "firewall-inert-block-rule";

    internal string Prefix => "secpol.live-save.firewall.";

    internal string PolicyRoot { get; }

    /// <summary>The machine Registry.pol path below the policy root, the only file that holds the firewall rules.</summary>
    internal string PolRelative { get; }

    /// <summary>The gpt.ini path below the policy root, the only other file the firewall write may change.</summary>
    internal string GptIniRelative { get; }

    /// <summary>The display name the wizard is given, and the only rule name this case may ever delete.</summary>
    internal string RuleName { get; }

    /// <summary>The fully qualified program path a refresh can never make dangerous, because it never exists.</summary>
    internal string ProgramPath { get; }

    /// <summary>The same absent program as <see cref="ProgramPath"/>, written with a variable.</summary>
    internal string ProgramWithVariable => $@"%SystemDrive%\{RuleName}\absent.exe";

    internal string Description { get; }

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
            string message = $"{error.GetType().Name}: {error.Message}";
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

    private static string ProgramPathOf(string ruleName)
    {
        string systemDrive = Environment.GetEnvironmentVariable("SystemDrive") ?? string.Empty;
        return systemDrive.Length == 0
            ? string.Empty
            : Path.Combine(systemDrive + Path.DirectorySeparatorChar, ruleName, "absent.exe");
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

        if (!TakeSnapshot() || !CheckPreconditions())
        {
            return;
        }

        if (DriveApplication(gates.ShipExecutable))
        {
            CloseApplication();
        }
    }

    private bool TakeSnapshot()
    {
        _treeBefore = LiveGpoTreeSnapshot.Capture(PolicyRoot);
        _gpoBefore = SecpolElevatedReadOnlyTests.TryCaptureGpo(out string? gpoError);
        bool guardComplete = _gpoBefore is not null && SecpolElevatedReadOnlyTests.IsCompleteSnapshot(_gpoBefore);
        bool treeComplete = _treeBefore.Complete && _treeBefore.Exists;
        _storeBefore = TryCaptureStore(out string? storeError);
        _appliedBefore = AppliedFirewallPolicy.Capture();
        Evidence.RegistryActions.Add($"applied policy baseline: {_appliedBefore.Describe}");
        Evidence.GpoTreeActions.Add($"policy folder: {_treeBefore.Describe}; complete={_treeBefore.Complete}");
        Evidence.GpoTreeActions.Add(
            "policy folder baseline: " +
            (guardComplete ? $"digest {_gpoBefore!.Digest}" : $"incomplete, {gpoError ?? "unreadable entries"}"));
        Evidence.Sandbox.Add(
            _storeBefore is null
                ? $"local store baseline: unreadable, {storeError}"
                : $"local store baseline: {Show(_storeBefore)}");

        string detail =
            $"Policy folder {_treeBefore.Describe}; complete={_treeBefore.Complete}; run level baseline " +
            (guardComplete ? $"digest {_gpoBefore!.Digest}; " : $"incomplete ({gpoError ?? "unreadable entries"}); ") +
            "local firewall store " +
            (_storeBefore is null ? $"unreadable ({storeError})." : $"{Show(_storeBefore)}.");
        if (!treeComplete)
        {
            Evidence.Problems.AddRange(_treeBefore.Problems);
            Stop("snapshot",
                "The policy folder snapshot is incomplete or absent, so a byte identical tree cannot be proven and no " +
                $"edit was attempted. {detail}");
            return false;
        }

        if (!guardComplete)
        {
            Stop("snapshot",
                "The run level policy folder baseline is incomplete, so the tree comparison after restore cannot be " +
                $"proven and no edit was attempted. {detail}");
            return false;
        }

        if (_storeBefore is null)
        {
            Stop("snapshot",
                "The local firewall store could not be read, so a rule set baseline is unavailable and no edit was " +
                $"attempted. {detail}");
            return false;
        }

        if (_appliedBefore.Error is not null)
        {
            Stop("snapshot",
                $"The applied firewall policy could not be read ({_appliedBefore.Error}), so its restore cannot be proven " +
                $"and no edit was attempted. {detail}");
            return false;
        }

        Record("snapshot", true, detail);
        return true;
    }

    private bool CheckPreconditions()
    {
        LocalFirewallRuleScan scan = LocalFirewallRuleStore.Scan(RunNamePrefix);
        Evidence.Sandbox.Add($"rules carrying '{RunNamePrefix}' before the case: {scan.Describe}");
        if (!scan.Readable)
        {
            Stop("precondition.no-run-rule",
                "The local firewall store could not be read, so a rule this case must not delete cannot be ruled out, " +
                $"and no edit was attempted. {scan.Detail}");
            return false;
        }

        if (scan.Matches.Count > 0)
        {
            Stop("precondition.no-run-rule",
                $"The local firewall store already holds {scan.Matches.Count} rule(s) whose name starts with " +
                $"'{RunNamePrefix}', so this case would delete a rule it did not create and no edit was attempted. " +
                $"{scan.Describe}");
            return false;
        }

        Record("precondition.no-run-rule", true,
            $"The local firewall store holds {scan.RuleCount} rules and none of them carries '{RunNamePrefix}'. " +
            "Every rule this case deletes is one it created itself.");

        bool programAbsent = ProgramPath.Length > 0 && !File.Exists(ProgramPath);
        if (!programAbsent)
        {
            Stop("precondition.program-absent",
                ProgramPath.Length == 0
                    ? "SystemDrive is not set, so the fully qualified program path of the inert rule is unknown and no " +
                        "edit was attempted."
                    : $"The program path '{ProgramPath}' already exists, so a Block rule for it would block a real " +
                        "program and no edit was attempted.");
            return false;
        }

        Record("precondition.program-absent", true,
            $"The program path '{ProgramPath}' does not exist, so the Block rule the wizard creates blocks nothing.");

        LiveGpoFile? polFile = _treeBefore!.Find(PolRelative);
        PolFileContent polBefore = polFile is null
            ? new PolFileContent(PolFileReader.SupportedVersion, [], null)
            : PolFileReader.Parse(polFile.Bytes);
        if (!polBefore.Valid)
        {
            Stop("precondition.registry-pol",
                $"The baseline '{PolRelative}' does not parse ({polBefore.Problem}), so no record comparison can be made " +
                "and no edit was attempted.");
            return false;
        }

        Evidence.PolFileRecords.Add(
            $"before the case: {(polFile is null ? "absent, read as no records" : polFile.Describe)}; " +
            $"{polBefore.Records.Count} record(s), {FirewallPolicyFileProof.CountUnderRules(polBefore)} under the " +
            "firewall rules key");
        Record("precondition.registry-pol", true,
            $"The baseline '{PolRelative}' parses with {polBefore.Records.Count} record(s), so every later difference can " +
            "be read record by record.");
        return true;
    }

    private bool DriveApplication(string shipExecutable)
    {
        _editStarted = true;
        SecpolRun run = SecpolRun.OpenShipping(shipExecutable, _config.DataRootFor("secpol-live-save-firewall"));
        _run = run;
        bool children = run.OpenFirewallChildren();
        bool opened = children && run.ActivateListRow(InboundRulesRow) &&
            run.WaitForPageTitle(InboundRulesRow, DialogTimeout);
        Record("app.page-open", opened,
            $"Windows Defender Firewall children opened={children}; '{InboundRulesRow}' page reached={opened}; " +
            $"title='{run.PageTitle}'.");
        if (!opened)
        {
            Evidence.Problems.Add($"The '{InboundRulesRow}' page of the shipping application was not reached.");
            return false;
        }

        return CreateRule(run)
            && VerifyCreated()
            && EditDescription(run)
            && VerifyEdited()
            && DeleteRule(run)
            && VerifyDeleted();
    }

    private bool CreateRule(SecpolRun run)
    {
        bool wizardOpened = run.ClickFirewallNewRule() && run.WaitForDialog(WizardType, DialogTimeout);
        bool typeStaged = wizardOpened && run.SetDialogEnum(WizardType, "Program");
        bool detailsOpened = typeStaged && run.ClickDialogButton(WizardNext) &&
            run.WaitForDialog(WizardProgram, DialogTimeout);
        bool programStaged = detailsOpened && run.SetDialogValue(WizardProgram, ProgramPath);
        bool actionOpened = programStaged && run.ClickDialogButton(WizardNext) &&
            run.WaitForDialog(WizardAction, DialogTimeout);
        bool actionStaged = actionOpened && run.SetDialogEnum(WizardAction, BlockAction);
        bool profilesOpened = actionStaged && run.ClickDialogButton(WizardNext) &&
            run.WaitForDialog(WizardProfiles, DialogTimeout);
        bool nameOpened = profilesOpened && run.ClickDialogButton(WizardNext) &&
            run.WaitForDialog(WizardName, DialogTimeout);
        bool nameStaged = nameOpened && run.SetDialogValue(WizardName, RuleName);
        string stagedStatus = run.FirewallDialogStatus;
        bool staged = nameStaged && !string.IsNullOrWhiteSpace(run.DialogValue(WizardName));
        Record("app.wizard-staged", staged,
            $"Wizard opened={wizardOpened}; type Program={typeStaged}; program path '{ProgramPath}' accepted=" +
            $"{programStaged}; action {BlockAction} accepted={actionStaged}; profiles page={profilesOpened}; name " +
            $"'{RuleName}' accepted={nameStaged}; status='{stagedStatus}'.");
        if (!staged)
        {
            Evidence.Problems.Add(
                $"The wizard refused a planned input before any write; status='{stagedStatus}'.");
            CloseWizard(run);
            return false;
        }

        bool finishOffered = string.Equals(run.DialogValue(WizardFinish), "Finish", StringComparison.Ordinal);
        bool finishClicked = finishOffered && run.ClickDialogButton(WizardFinish);
        _createAttempted = finishClicked;
        bool created = finishClicked && run.WaitForFirewallDialogStatus(CreatedStatus, StatusTimeout);
        string status = run.FirewallDialogStatus;
        Record("app.created", created,
            $"Finish offered={finishOffered}; Finish invoked={finishClicked}; status='{status}'.");
        if (!created)
        {
            Evidence.Problems.Add($"The create did not report '{CreatedStatus}'; status='{status}'.");
            return false;
        }

        bool listed = run.WaitForRowsContaining(RuleName, StatusTimeout);
        Record("app.rule-listed", listed,
            $"The '{InboundRulesRow}' list shows a row containing '{RuleName}'={listed}; rows=" +
            $"[{string.Join(" | ", run.ListRows())}].");
        return true;
    }

    private bool VerifyCreated()
    {
        FirewallRealSaveReadOnlyPreflight.NativeSnapshot? after = TryCaptureStore(out string? storeError);
        if (after is null)
        {
            Record("write.exactly-one-new-rule", false,
                $"The local firewall store could not be read after the create, so the new rule is unproven: {storeError}.");
            return false;
        }

        _storeAfterCreate = after;
        (int added, int removed, string identityDetail) = CompareIdentities(_storeBefore!.PolicyRuleNames, after.PolicyRuleNames);
        bool countOk = after.RuleCount == _storeBefore.RuleCount + 1;
        Evidence.Sandbox.Add(
            $"local store after the create: {Show(after)}; identity changes [{identityDetail}]");
        Record("write.exactly-one-new-rule", added == 1 && removed == 0 && countOk,
            $"Rule identities before={_storeBefore.RuleCount}, after={after.RuleCount} (must grow by one); added=" +
            $"{added}, removed={removed}; changes [{identityDetail}].");

        LocalFirewallRuleScan rows = LocalFirewallRuleStore.Scan(RuleName);
        Evidence.Sandbox.Add($"rules carrying '{RuleName}' after the create: {rows.Describe}");
        LocalFirewallRuleRow? row = rows.Readable && rows.Matches.Count == 1 ? rows.Matches[0] : null;
        bool fieldsOk = row is not null &&
            string.Equals(row.DisplayName, RuleName, StringComparison.Ordinal) &&
            row.Direction == InboundDirection &&
            row.Action == BlockActionCode &&
            row.Enabled == EnabledState &&
            row.Description.Length == 0 &&
            string.Equals(row.Program, ProgramPath, StringComparison.Ordinal);
        Record("write.created-fields", fieldsOk,
            row is null
                ? $"The local store holds {rows.Matches.Count} rule(s) for '{RuleName}', so the created fields are " +
                    $"unproven. {rows.Describe}"
                : $"Expected display name '{RuleName}', direction {InboundDirection}, action {BlockActionCode}, enabled " +
                    $"{EnabledState}, empty description, program '{ProgramPath}'. Observed {row.Describe}.");
        VerifyPolicyFiles("write.tree-after-create", FirewallPolicyStage.AfterCreate, "after the create");
        VerifyInUse("write.in-use-after-create", expected: true);
        return fieldsOk && added == 1 && removed == 0 && countOk;
    }

    private bool EditDescription(SecpolRun run)
    {
        bool sheet = run.SelectRuleRowContaining(RuleName) && run.ClickProperties() &&
            run.WaitForDialog(PropertiesStatus, DialogTimeout);
        bool editable = sheet && run.DialogControlEnabled(PropertiesDescription);
        string current = editable ? run.DialogValue(PropertiesDescription) : string.Empty;
        Record("app.properties-open", sheet && editable,
            $"The Properties sheet of '{RuleName}' opened={sheet}; the description editor is enabled={editable}; " +
            $"current description='{current}'.");
        if (!sheet || !editable)
        {
            Evidence.Problems.Add(
                $"The Properties sheet of '{RuleName}' did not open with an editable description; " +
                $"status='{run.FirewallDialogStatus}'.");
            CloseSheet(run);
            return false;
        }

        bool descriptionStaged = run.SetDialogValue(PropertiesDescription, Description);
        bool addressStaged = descriptionStaged && run.SetDialogValue(PropertiesRemoteAddresses, RemoteAddress);
        bool programStaged = addressStaged && run.SetDialogValue(PropertiesProgram, ProgramWithVariable);
        bool staged = programStaged && run.SetDialogValue(PropertiesService, ServiceName);
        bool applyEnabled = staged && run.DialogButtonEnabled(PropertiesApply);
        Record("app.edit-staged", staged && applyEnabled,
            $"Description '{Description}' set={descriptionStaged}; remote address '{RemoteAddress}' set={addressStaged}; " +
            $"program '{ProgramWithVariable}' set={programStaged}; service '{ServiceName}' set={staged}; Apply enabled=" +
            $"{applyEnabled}; status='{run.FirewallDialogStatus}'.");
        if (!staged || !applyEnabled)
        {
            Evidence.Problems.Add(
                $"The sheet refused the planned edit or kept Apply disabled, so nothing was written; " +
                $"status='{run.FirewallDialogStatus}'.");
            CloseSheet(run);
            return false;
        }

        bool clicked = run.ClickDialogButton(PropertiesApply);
        bool applied = clicked && run.WaitForFirewallDialogStatus(AppliedStatus, StatusTimeout);
        string status = run.FirewallDialogStatus;
        Evidence.Sandbox.Add($"edit apply: invoked={clicked}, status='{status}'");
        Record("app.edit-applied", applied,
            $"Apply invoked={clicked}; status='{status}' (must contain '{AppliedStatus}').");
        CloseSheet(run);
        return applied;
    }

    private bool VerifyEdited()
    {
        FirewallRealSaveReadOnlyPreflight.NativeSnapshot? after = TryCaptureStore(out string? storeError);
        LocalFirewallRuleScan rows = LocalFirewallRuleStore.Scan(RuleName);
        Evidence.Sandbox.Add($"rules carrying '{RuleName}' after the edit: {rows.Describe}");
        LocalFirewallRuleRow? row = rows.Readable && rows.Matches.Count == 1 ? rows.Matches[0] : null;
        bool identityKept = after is not null && _storeAfterCreate is not null &&
            _storeAfterCreate.PolicyRuleNames.Count == after.PolicyRuleNames.Count &&
            !_storeAfterCreate.PolicyRuleNames.Except(after.PolicyRuleNames, StringComparer.Ordinal).Any();
        bool fieldsKept = row is not null &&
            string.Equals(row.DisplayName, RuleName, StringComparison.Ordinal) &&
            row.Direction == InboundDirection &&
            row.Action == BlockActionCode &&
            row.Enabled == EnabledState;
        bool descriptionOk = row is not null && string.Equals(row.Description, Description, StringComparison.Ordinal);
        Record("write.description", descriptionOk && fieldsKept && identityKept,
            row is null
                ? $"The local store holds {rows.Matches.Count} rule(s) for '{RuleName}', so the edit is unproven. " +
                    (after is null ? $"The store could not be read: {storeError}." : string.Empty) +
                    $" {rows.Describe}"
                : $"Expected description '{Description}' and unchanged display name, direction, action, and enabled " +
                    $"state; identity set unchanged={identityKept}. Observed {row.Describe}.");
        IReadOnlyList<string> addresses = row?.RemoteAddresses ?? [];
        bool addressOk = addresses is [var only] && RemoteAddressForms.Contains(only, StringComparer.Ordinal);
        Record("write.remote-address", addressOk,
            $"Expected one remote address, '{string.Join("' or '", RemoteAddressForms)}'. The local store returned " +
            $"[{string.Join(", ", addresses)}].");
        bool programOk = row is not null && string.Equals(row.Program, ProgramWithVariable, StringComparison.Ordinal) &&
            string.Equals(row.Service, ServiceName, StringComparison.OrdinalIgnoreCase);
        Record("write.program-and-service", programOk,
            $"Expected the program '{ProgramWithVariable}' as typed and the service '{ServiceName}'. The local store returned " +
            $"program '{row?.Program}' and service '{row?.Service}'.");
        VerifyPolicyFiles("write.tree-after-edit", FirewallPolicyStage.AfterEdit, "after the edit");
        return descriptionOk && fieldsKept && identityKept && addressOk && programOk;
    }

    /// <summary>
    /// Waits until the active store holds the rule of this case, or no longer holds it. The test requests no refresh
    /// here, because the application must have done that itself.
    /// </summary>
    private void VerifyInUse(string checkId, bool expected)
    {
        DateTime started = DateTime.UtcNow;
        (int? count, string detail) = WaitForActiveRules(expected ? 1 : 0);
        double seconds = (DateTime.UtcNow - started).TotalSeconds;
        string notes =
            $"The active store must {(expected ? "hold the rule" : "no longer hold a rule")} '{RuleName}' without a policy " +
            $"refresh from the test. {detail} Waited {seconds.ToString("F1", CultureInfo.InvariantCulture)} of up to " +
            $"{AppliedPolicySeconds} seconds.";
        Evidence.RegistryActions.Add($"{checkId}: {notes}");
        Record(checkId, count == (expected ? 1 : 0), notes);
    }

    private (int? Count, string Detail) WaitForActiveRules(int expected)
    {
        DateTime deadline = DateTime.UtcNow + AppliedPolicyTimeout;
        while (true)
        {
            int? count = LocalFirewallRuleStore.CountActive(RuleName, out string detail);
            if (count == expected || DateTime.UtcNow >= deadline)
            {
                return (count, detail);
            }

            Thread.Sleep(1000);
        }
    }

    private bool DeleteRule(SecpolRun run)
    {
        bool opened = run.SelectRuleRowContaining(RuleName) && run.ClickFirewallDeleteRule() &&
            run.WaitForDialog(DeleteConfirmation, DialogTimeout);
        string confirmation = opened ? run.DialogValue(DeleteConfirmation) : string.Empty;
        bool namesRule = opened && confirmation.Contains(RuleName, StringComparison.Ordinal);
        Record("app.delete-confirmation", namesRule,
            $"Delete invoked={opened}; the confirmation names '{RuleName}'={namesRule}; text='{confirmation}'.");
        if (!namesRule)
        {
            Evidence.Problems.Add(
                "The delete confirmation did not name the rule this case created, so the confirmation was not " +
                $"accepted; text='{confirmation}'.");
            if (opened)
            {
                bool cancelled = run.ClickDialogButton(DeleteCancelButton) &&
                    run.WaitForDialogGone(DeleteConfirmation, DialogTimeout);
                Record("app.delete-cancelled", cancelled,
                    $"The unaccepted confirmation was closed with its cancel button={cancelled}.");
            }

            return false;
        }

        bool confirmed = run.ClickDialogButton(DeleteConfirmButton);
        _deleteConfirmed = confirmed;
        Record("app.deleted", confirmed,
            $"The confirmation of '{RuleName}' was accepted={confirmed}; status='{run.FirewallDialogStatus}'.");
        return confirmed;
    }

    private bool VerifyDeleted()
    {
        FirewallRealSaveReadOnlyPreflight.NativeSnapshot? settled = WaitForStore(_storeBefore!.Digest, NativeSettleTimeout);
        bool digestOk = settled is not null && string.Equals(settled.Digest, _storeBefore.Digest, StringComparison.Ordinal);
        LocalFirewallRuleScan rows = LocalFirewallRuleStore.Scan(RuleName);
        bool gone = rows.Readable && rows.Matches.Count == 0;
        Evidence.Sandbox.Add(
            $"local store after the delete: {(settled is null ? "unreadable" : Show(settled))}; rules carrying " +
            $"'{RuleName}': {rows.Describe}");
        Record("write.deleted-restores-baseline", digestOk && gone,
            $"Baseline digest {_storeBefore.Digest} with {_storeBefore.RuleCount} rules; after the delete " +
            $"{(settled is null ? "unreadable" : $"{settled.Digest} with {settled.RuleCount} rules")} (waited up to " +
            $"{NativeSettleSeconds} seconds); rules carrying '{RuleName}'={rows.Matches.Count}.");
        VerifyPolicyFiles("write.tree-after-delete", FirewallPolicyStage.AfterDelete, "after the delete");
        VerifyInUse("write.in-use-after-delete", expected: false);
        CompareMidcase();
        return digestOk && gone;
    }

    private void VerifyPolicyFiles(string checkId, FirewallPolicyStage stage, string when)
    {
        LiveGpoTreeSnapshot now = LiveGpoTreeSnapshot.Capture(PolicyRoot);
        string program = stage == FirewallPolicyStage.AfterCreate ? ProgramPath : ProgramWithVariable;
        FirewallPolicyProof proof = FirewallPolicyFileProof.Compare(
            _treeBefore!, now, PolRelative, GptIniRelative, stage, RuleName, program, Description, _ruleRecord);
        if (stage == FirewallPolicyStage.AfterCreate && proof.RuleRecord is not null)
        {
            _ruleRecord = proof.RuleRecord;
        }

        if (stage == FirewallPolicyStage.AfterDelete)
        {
            _deleteProof = proof;
        }

        IReadOnlyList<string> differences = _treeBefore!.CompareWith(now);
        Evidence.GpoDifferences.AddRange(differences);
        Evidence.GpoTreeActions.Add(
            $"{when}: digest {now.Digest}, {differences.Count} difference(s) from the snapshot, proof " +
            (proof.Pass ? "passed" : "FAILED"));
        Evidence.PolFileRecords.AddRange(proof.Lines.Select(line => $"{when}: {line}"));
        Record(checkId, proof.Pass, $"{when}. {now.Describe}. {proof.Notes}");
    }

    /// <summary>
    /// The run level guard read before the restore. Only the two files the firewall write owns may differ, and the
    /// record level residue verdict of the delete step must have passed, so the guard is a second reader of the same fact.
    /// </summary>
    private void CompareMidcase()
    {
        if (_gpoBefore is null)
        {
            Record("gpo-tree.midcase", false, "The run-level policy folder baseline was never captured, so it cannot be compared.");
            return;
        }

        GpoGuard.Snapshot? after = SecpolElevatedReadOnlyTests.TryCaptureGpo(out string? error);
        IReadOnlyList<string> differences = after is null
            ? [$"after capture failed: {error}"]
            : GpoGuard.Compare(_gpoBefore, after);
        string[] unexpected = differences.Where(line => !IsOwnFileChange(line)).ToArray();
        bool residueOk = _deleteProof is { Pass: true };
        Evidence.GpoTreeActions.Add($"policy folder after the delete, before the restore: digest {after?.Digest ?? "unavailable"}");
        Evidence.GpoDifferences.AddRange(differences);
        Record("gpo-tree.midcase", after is not null && unexpected.Length == 0 && residueOk,
            $"After the delete and before the restore the run level guard lists {differences.Count} difference(s) " +
            $"({string.Join("; ", differences.Take(20))}); only changes to '{PolRelative}' and '{GptIniRelative}' are allowed, " +
            $"unexpected={(unexpected.Length == 0 ? "none" : string.Join("; ", unexpected.Take(20)))}; record level residue " +
            $"verdict of the delete step: {(_deleteProof is null ? "not reached" : _deleteProof.Notes)}.");
    }

    private bool IsOwnFileChange(string guardLine)
    {
        const string changed = "changed: ";
        int open = guardLine.IndexOf(" (", StringComparison.Ordinal);
        if (!guardLine.StartsWith(changed, StringComparison.Ordinal) || open < changed.Length)
        {
            return false;
        }

        string path = guardLine[changed.Length..open];
        return path.Equals(PolRelative, StringComparison.OrdinalIgnoreCase) ||
            path.Equals(GptIniRelative, StringComparison.OrdinalIgnoreCase);
    }

    private void CloseSheet(SecpolRun run)
    {
        if (!run.WaitForDialog(PropertiesStatus, TimeSpan.FromMilliseconds(250)))
        {
            return;
        }

        bool closed = run.ClickDialogButton(PropertiesCancel) && run.WaitForDialogGone(PropertiesStatus, DialogTimeout);
        Record("app.sheet-cancelled", closed,
            closed ? "Cancel closed the properties sheet." : "The properties sheet stayed open after Cancel.");
    }

    private void CloseWizard(SecpolRun run)
    {
        if (!run.WaitForDialog(WizardType, TimeSpan.FromMilliseconds(250)))
        {
            return;
        }

        bool closed = run.ClickDialogButton(WizardCancel) && run.WaitForDialogGone(WizardType, DialogTimeout);
        Record("app.wizard-cancelled", closed,
            closed ? "Cancel closed the rule wizard." : "The rule wizard stayed open after Cancel.");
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
            Evidence.RestoreActions.Add("No snapshot was taken, so this case read no firewall rule and created none.");
            Evidence.RestoreResult = "not-run: no snapshot was taken";
            return;
        }

        if (!_editStarted)
        {
            Evidence.RestoreActions.Add(NotRunReason);
            Evidence.RestoreResult = NotRunReason;
            if (_treeBefore.Complete)
            {
                _ = _treeBefore.MatchesSnapshot(out string unchangedDetail);
                E2EResults.Note(Prefix + "restore.not-run", $"{NotRunReason}. Read-only reread: {unchangedDetail}");
            }

            return;
        }

        Evidence.RestoreActions.Add(
            "product-side removal: " +
            (_deleteConfirmed
                ? "the case confirmed the toolbar delete, so the restore removes only a rule that delete left behind."
                : _createAttempted
                    ? $"the case invoked Finish but never confirmed a delete, so the restore removes the rule carrying '{RuleName}' through the local CIM store."
                    : "the case never invoked Finish, so the restore removes a rule only if one carries the run name."));
        bool removalClean = RemoveOwnRule("restore", recordLeftoverFailure: true);

        IReadOnlyList<string> actions = _treeBefore.Restore();
        Evidence.GpoTreeActions.AddRange(actions);
        Evidence.RestoreActions.AddRange(actions);
        bool actionsClean = removalClean && actions.All(action =>
            !action.Contains("FAILED", StringComparison.Ordinal) &&
            !action.Contains("left in place", StringComparison.Ordinal));
        Record("restore.actions", actionsClean,
            actionsClean
                ? $"Every restore action completed: {string.Join("; ", actions)}"
                : string.Join("; ", actions));

        bool matches = _treeBefore.MatchesSnapshot(out string matchesDetail);
        Evidence.RestoreResult = matches ? matchesDetail : "FAILED: " + matchesDetail;
        Record("restore.bytes", matches, $"Independent reread of '{PolicyRoot}' after the restore. {matchesDetail}");

        ComparePolicyFolder("gpo-tree", "after the restore");
        CompareNativeAfterRestore();
        RestoreAppliedPolicy();
    }

    /// <summary>
    /// The application made Windows apply the rule, so the restored policy files must be applied too. The case never
    /// writes the applied policy itself.
    /// </summary>
    private void RestoreAppliedPolicy()
    {
        bool refreshed = true;
        string request = "Windows accepted the request.";
        try
        {
            new UserenvPolicyRefresher().Refresh(GpoSide.Machine);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            refreshed = false;
            request = $"{error.GetType().Name}: {error.Message}";
        }

        Evidence.RestoreActions.Add($"machine policy refresh after the restore: {request}");
        Record("restore.refresh", refreshed, $"Machine policy refresh after the restore. {request}");

        AppliedFirewallPolicy before = _appliedBefore!;
        AppliedFirewallPolicy now = AppliedFirewallPolicy.Capture();
        DateTime deadline = DateTime.UtcNow + AppliedPolicyTimeout;
        while (!now.SameAs(before) && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(1000);
            now = AppliedFirewallPolicy.Capture();
        }

        (int? active, string activeDetail) = WaitForActiveRules(0);
        bool same = now.SameAs(before) && active == 0;
        Evidence.RegistryActions.Add($"applied policy after the restore: {now.Describe}; {activeDetail}");
        Evidence.RegistryRestore = same ? "the applied policy equals the baseline" : "FAILED: " + now.DifferenceFrom(before);
        Record("restore.applied-policy", same,
            $"The values below '{AppliedFirewallPolicy.KeyPath}' and the rules of the active store after the restore. Before " +
            $"{before.Describe}; now {now.Describe}; difference: {now.DifferenceFrom(before)}. {activeDetail} Waited up to " +
            $"{AppliedPolicySeconds} seconds for each. The case never writes this key.");
    }

    private bool RemoveOwnRule(string when, bool recordLeftoverFailure)
    {
        LocalFirewallRuleScan rows = LocalFirewallRuleStore.Scan(RuleName);
        if (!rows.Readable)
        {
            Evidence.Sandbox.Add($"{when}: the local store could not be read, so nothing was removed: {rows.Detail}");
            return false;
        }

        if (rows.Matches.Count == 0)
        {
            Evidence.Sandbox.Add($"{when}: no rule carries '{RuleName}', so there is nothing to remove.");
            return true;
        }

        bool deleted = LocalFirewallRuleStore.Remove(RuleName, out string detail);
        Evidence.Sandbox.Add($"{when}: {detail}");
        Evidence.RestoreActions.Add($"{when}: {detail}");
        if (deleted && recordLeftoverFailure && _deleteConfirmed)
        {
            Record("restore.leftover-rule", false,
                $"The confirmed toolbar delete left a rule named '{RuleName}' in the local store; the test deleted it " +
                $"and recorded the failure. {detail}");
        }

        return deleted;
    }

    private void ComparePolicyFolder(string checkId, string when)
    {
        if (_gpoBefore is null)
        {
            Record(checkId, false, "The run-level policy folder baseline was never captured, so it cannot be compared.");
            return;
        }

        GpoGuard.Snapshot? after = SecpolElevatedReadOnlyTests.TryCaptureGpo(out string? error);
        IReadOnlyList<string> differences = after is null
            ? [$"after capture failed: {error}"]
            : GpoGuard.Compare(_gpoBefore, after);
        Evidence.GpoTreeActions.Add($"policy folder {when}: digest {after?.Digest ?? "unavailable"}");
        Evidence.GpoDifferences.AddRange(differences);
        Record(checkId, after is not null && differences.Count == 0,
            differences.Count == 0
                ? $"The real policy folder is unchanged {when}: digest {_gpoBefore.Digest}."
                : $"The real policy folder differs {when}: {string.Join("; ", differences.Take(20))}.");
    }

    private void CompareNativeAfterRestore()
    {
        if (_storeBefore is null)
        {
            Evidence.Sandbox.Add("native compare: no readable baseline was taken, so there is nothing to compare.");
            Record("restore.native", false,
                "The local firewall store baseline was never taken, so the store after the restore cannot be compared.");
            return;
        }

        FirewallRealSaveReadOnlyPreflight.NativeSnapshot? settled = WaitForStore(_storeBefore.Digest, NativeSettleTimeout);
        bool same = settled is not null && string.Equals(settled.Digest, _storeBefore.Digest, StringComparison.Ordinal);
        Evidence.Sandbox.Add(
            $"native compare after the restore: baseline {Show(_storeBefore)}; now " +
            (settled is null ? "unreadable" : Show(settled)));
        if (same)
        {
            Record("restore.native", true,
                $"The local firewall store after the restore equals the baseline: {Show(_storeBefore)}.");
            return;
        }

        bool repaired = RemoveOwnRule("native repair", recordLeftoverFailure: false);
        FirewallRealSaveReadOnlyPreflight.NativeSnapshot? repairedStore = WaitForStore(_storeBefore.Digest, RepairSettleTimeout);
        bool repairedSame = repairedStore is not null &&
            string.Equals(repairedStore.Digest, _storeBefore.Digest, StringComparison.Ordinal);
        string attribution = repairedSame
            ? "The difference was attributed to this case's own rule and repaired from the baseline. " +
                (repaired ? "The rule carrying the run name was deleted." : "No rule carrying the run name remained.")
            : $"before {Show(_storeBefore)}; now " +
                (repairedStore is null ? "unreadable" : Show(repairedStore)) +
                $"; the rule carrying '{RuleName}' was {(repaired ? "deleted" : "not deleted")}. A store this case " +
                "cannot attribute is left in place.";
        Evidence.RestoreActions.Add($"native repair: {attribution}");
        Record("restore.native", repairedSame,
            $"The local firewall store still differed after a {NativeSettleSeconds} second wait, so one attributable " +
            $"repair was attempted. {attribution}");
    }

    private void Stop(string suffix, string reason)
    {
        Inconclusive = reason;
        E2EResults.Note(Prefix + suffix + ".inconclusive", reason);
    }

    private void Record(string suffix, bool pass, string notes) => E2EResults.Record(Prefix + suffix, pass, notes);

    private void WriteArtifact()
    {
        string? path = Evidence.Write(_config);
        if (path is null)
        {
            Record("artifact", false,
                $"The evidence artifact was not written. Problems=[{string.Join("; ", Evidence.Problems)}].");
            return;
        }

        Record("artifact", true, $"Wrote the live-case evidence to '{path}'.");
    }

    private FirewallRealSaveReadOnlyPreflight.NativeSnapshot? WaitForStore(string expectedDigest, TimeSpan timeout)
    {
        FirewallRealSaveReadOnlyPreflight.NativeSnapshot? latest = TryCaptureStore(out _);
        DateTime deadline = DateTime.UtcNow + timeout;
        while ((latest is null || !string.Equals(latest.Digest, expectedDigest, StringComparison.Ordinal)) &&
            DateTime.UtcNow < deadline)
        {
            Thread.Sleep(1000);
            latest = TryCaptureStore(out _);
        }

        return latest;
    }

    private static FirewallRealSaveReadOnlyPreflight.NativeSnapshot? TryCaptureStore(out string? error)
    {
        try
        {
            error = null;
            return FirewallRealSaveReadOnlyPreflight.CaptureLocalFirewallState();
        }
        catch (Exception exception) when (exception is CimException or InvalidOperationException or IOException or
            UnauthorizedAccessException or PlatformNotSupportedException or ArgumentException)
        {
            error = $"{exception.GetType().Name}: {exception.Message}";
            return null;
        }
    }

    private static string Show(FirewallRealSaveReadOnlyPreflight.NativeSnapshot store) =>
        $"digest {store.Digest}, {store.RuleCount} rules";

    private static (int Added, int Removed, string Detail) CompareIdentities(
        IReadOnlyList<string> before,
        IReadOnlyList<string> after)
    {
        var remaining = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string identity in before)
        {
            remaining[identity] = remaining.TryGetValue(identity, out int count) ? count + 1 : 1;
        }

        int added = 0;
        var lines = new List<string>();
        foreach (string identity in after)
        {
            if (remaining.TryGetValue(identity, out int count) && count > 0)
            {
                remaining[identity] = count - 1;
                continue;
            }

            added++;
            lines.Add($"+ '{identity}'");
        }

        int removed = 0;
        foreach ((string identity, int count) in remaining)
        {
            for (int index = 0; index < count; index++)
            {
                removed++;
                lines.Add($"- '{identity}'");
            }
        }

        return (added, removed, string.Join("; ", lines));
    }
}

/// <summary>The step of the firewall case whose policy files are compared with the snapshot.</summary>
internal enum FirewallPolicyStage
{
    AfterCreate,
    AfterEdit,
    AfterDelete,
}

/// <summary>
/// The verdict of one record level comparison: whether it passed, the sentence a check note carries, one evidence line per
/// finding, and the rule value the create produced when it was found.
/// </summary>
internal sealed record FirewallPolicyProof(bool Pass, string Notes, IReadOnlyList<string> Lines, PolFileRecord? RuleRecord);

/// <summary>
/// The exact comparison of the real policy folder against its snapshot for the firewall case. The local firewall store is
/// the local Group Policy object, so Machine\Registry.pol and gpt.ini legitimately change. Everything else must keep its
/// bytes, every Registry.pol record that differs must sit at or below the WindowsFirewall key, the created rule is one
/// value under FirewallRules proven by its content, and what remains after the delete is residue outside FirewallRules.
/// A parse failure is a failed comparison, never a pass. Failure modes:
/// docs/failure-modes/secpol-live-save-firewall.md, cases 12 to 16.
/// </summary>
internal static partial class FirewallPolicyFileProof
{
    internal const string FirewallKey = @"SOFTWARE\Policies\Microsoft\WindowsFirewall";
    internal const string RulesKey = FirewallKey + @"\FirewallRules";

    private const int ListLimit = 20;
    private const string VersionPrefix = "Version=";
    private const string MachineExtensionsPrefix = "gPCMachineExtensionNames=";

    [GeneratedRegex(@"\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}")]
    private static partial Regex GuidToken();

    /// <summary>The number of records at or below the FirewallRules key, for the baseline evidence line.</summary>
    internal static int CountUnderRules(PolFileContent content) =>
        content.Records.Count(record => IsUnder(record.KeyPath, RulesKey));

    internal static FirewallPolicyProof Compare(
        LiveGpoTreeSnapshot before,
        LiveGpoTreeSnapshot now,
        string polRelative,
        string gptRelative,
        FirewallPolicyStage stage,
        string ruleName,
        string programPath,
        string description,
        PolFileRecord? createdRule)
    {
        var problems = new List<string>();
        var lines = new List<string>();
        string files = CompareFiles(before, now, polRelative, gptRelative, problems);
        lines.Add("files that differed: " + files);

        PolFileRecord? rule = null;
        string records = CompareRecords(
            before, now, polRelative, stage, ruleName, programPath, description, createdRule, problems, lines, out rule);
        string gpt = CompareGptIni(before, now, gptRelative, problems);
        lines.Add("gpt.ini: " + gpt);

        string notes = $"Files that differed: {files}. Registry.pol: {records}. gpt.ini: {gpt}. " +
            (problems.Count == 0 ? "No problem found." : "Problems: " + string.Join("; ", problems.Take(ListLimit)) + ".");
        return new FirewallPolicyProof(problems.Count == 0, notes, lines, rule);
    }

    private static string CompareFiles(
        LiveGpoTreeSnapshot before,
        LiveGpoTreeSnapshot now,
        string polRelative,
        string gptRelative,
        List<string> problems)
    {
        var differed = new List<string>();
        if (!now.Complete || !now.Exists)
        {
            problems.Add($"the policy folder read after the step is incomplete or absent ({now.Describe}; " +
                $"{string.Join(", ", now.Problems.Take(ListLimit))})");
        }

        if (before.Exists != now.Exists)
        {
            problems.Add("the policy folder root appeared or disappeared");
        }

        foreach (LiveGpoFile file in before.Files)
        {
            LiveGpoFile? after = now.Find(file.RelativePath);
            if (after is null)
            {
                problems.Add($"file removed: '{file.RelativePath}'");
            }
            else if (!after.Bytes.AsSpan().SequenceEqual(file.Bytes))
            {
                differed.Add($"'{file.RelativePath}' ({file.Bytes.Length} -> {after.Bytes.Length} bytes, sha256 " +
                    $"{file.Sha256[..12]} -> {after.Sha256[..12]})");
                if (!IsOwnFile(file.RelativePath, polRelative, gptRelative))
                {
                    problems.Add($"file changed that the firewall write does not own: '{file.RelativePath}'");
                }
            }
        }

        foreach (LiveGpoFile file in now.Files.Where(item => before.Find(item.RelativePath) is null))
        {
            differed.Add($"'{file.RelativePath}' (absent -> {file.Bytes.Length} bytes, sha256 {file.Sha256[..12]})");
            if (!IsOwnFile(file.RelativePath, polRelative, gptRelative))
            {
                problems.Add($"file added that the firewall write does not own: '{file.RelativePath}'");
            }
        }

        foreach (string folder in before.Folders.Where(name => !now.Folders.Contains(name, StringComparer.OrdinalIgnoreCase)))
        {
            problems.Add($"folder removed: '{folder}'");
        }

        foreach (string folder in now.Folders.Where(name => !before.Folders.Contains(name, StringComparer.OrdinalIgnoreCase)))
        {
            problems.Add($"folder added: '{folder}'");
        }

        return differed.Count == 0 ? "none" : string.Join("; ", differed);
    }

    private static string CompareRecords(
        LiveGpoTreeSnapshot before,
        LiveGpoTreeSnapshot now,
        string polRelative,
        FirewallPolicyStage stage,
        string ruleName,
        string programPath,
        string description,
        PolFileRecord? createdRule,
        List<string> problems,
        List<string> lines,
        out PolFileRecord? rule)
    {
        rule = null;
        LiveGpoFile? beforeFile = before.Find(polRelative);
        LiveGpoFile? nowFile = now.Find(polRelative);
        PolFileContent baseline = beforeFile is null ? Empty() : PolFileReader.Parse(beforeFile.Bytes);
        PolFileContent current = nowFile is null ? Empty() : PolFileReader.Parse(nowFile.Bytes);
        if (!baseline.Valid || !current.Valid)
        {
            string unreadable = $"cannot compare records, snapshot {(baseline.Valid ? "parsed" : baseline.Problem)}, " +
                $"now {(current.Valid ? "parsed" : current.Problem)}";
            problems.Add(unreadable);
            lines.Add("records: " + unreadable);
            return unreadable;
        }

        (List<PolFileRecord> added, List<PolFileRecord> removed, List<(PolFileRecord Old, PolFileRecord New)> changed) =
            Diff(baseline, current);
        string summary = $"{baseline.Records.Count} record(s) before, {current.Records.Count} after; added " +
            $"[{DescribeAll(added)}]; changed [{DescribeChanged(changed)}]; removed [{DescribeAll(removed)}]";
        lines.Add("records: " + summary);

        PolFileRecord[] touched = [.. added, .. removed, .. changed.Select(pair => pair.New)];
        foreach (PolFileRecord record in touched.Where(item => !IsUnder(item.KeyPath, FirewallKey)))
        {
            problems.Add($"record outside the firewall key differs: {Describe(record)}");
        }

        PolFileRecord[] ruleAdded = added.Where(item => IsUnder(item.KeyPath, RulesKey)).ToArray();
        int ruleChanged = changed.Count(pair => IsUnder(pair.New.KeyPath, RulesKey));
        int ruleRemoved = removed.Count(item => IsUnder(item.KeyPath, RulesKey));
        if (stage == FirewallPolicyStage.AfterDelete)
        {
            CheckDelete(current, touched, ruleName, nowFile, problems, lines);
            return summary;
        }

        if (ruleAdded.Length != 1 || ruleChanged != 0 || ruleRemoved != 0 ||
            !ruleAdded[0].KeyPath.Equals(RulesKey, StringComparison.OrdinalIgnoreCase))
        {
            problems.Add($"exactly one new rule value directly under FirewallRules was expected, found {ruleAdded.Length} " +
                $"added, {ruleChanged} changed, {ruleRemoved} removed under it");
            return summary;
        }

        rule = ruleAdded[0];
        string text = RecordText(rule);
        bool namesRule = text.Contains(ruleName, StringComparison.OrdinalIgnoreCase);
        bool namesProgram = programPath.Length > 0 && text.Contains(programPath, StringComparison.OrdinalIgnoreCase);
        lines.Add($"rule value: {Describe(rule)}; data text contains the run name={namesRule}, the program path={namesProgram}");
        if (!namesRule || !namesProgram)
        {
            problems.Add($"the new rule value does not carry the run name ({namesRule}) and the program path ({namesProgram})");
        }

        if (stage == FirewallPolicyStage.AfterEdit)
        {
            bool sameValue = createdRule is not null &&
                createdRule.ValueName.Equals(rule.ValueName, StringComparison.OrdinalIgnoreCase);
            bool hasDescription = text.Contains(description, StringComparison.OrdinalIgnoreCase);
            bool dataChanged = createdRule is not null && !createdRule.Data.AsSpan().SequenceEqual(rule.Data);
            lines.Add($"edited rule value is the created one={sameValue}, its data text contains the new description=" +
                $"{hasDescription}, its data changed since the create={dataChanged}");
            if (!sameValue || !hasDescription || !dataChanged)
            {
                problems.Add($"the edited rule value must be the created value (={sameValue}), carry the new description " +
                    $"(={hasDescription}), and differ from the create (={dataChanged})");
            }
        }

        return summary;
    }

    private static void CheckDelete(
        PolFileContent current,
        PolFileRecord[] touched,
        string ruleName,
        LiveGpoFile? nowFile,
        List<string> problems,
        List<string> lines)
    {
        PolFileRecord[] named = current.Records.Where(record =>
            record.KeyPath.Contains(ruleName, StringComparison.OrdinalIgnoreCase) ||
            record.ValueName.Contains(ruleName, StringComparison.OrdinalIgnoreCase) ||
            RecordText(record).Contains(ruleName, StringComparison.OrdinalIgnoreCase)).ToArray();
        bool rawNamed = nowFile is not null &&
            Encoding.Unicode.GetString(nowFile.Bytes).Contains(ruleName, StringComparison.OrdinalIgnoreCase);
        lines.Add($"records naming '{ruleName}' after the delete: {named.Length}; raw file text names it={rawNamed}");
        if (named.Length != 0 || rawNamed)
        {
            problems.Add($"{named.Length} record(s) still name '{ruleName}' ({DescribeAll(named)}), raw file text names it={rawNamed}");
        }

        PolFileRecord[] underRules = touched
            .Where(record => IsUnder(record.KeyPath, RulesKey) && !IsRulesKeyOnly(record))
            .ToArray();
        lines.Add("residue after the delete, by key, value name, type, size: " +
            $"[{DescribeAll(touched)}]; value records under FirewallRules {underRules.Length}");
        foreach (PolFileRecord record in underRules)
        {
            problems.Add($"residue under FirewallRules is not allowed: {Describe(record)}");
        }
    }

    private static string CompareGptIni(
        LiveGpoTreeSnapshot before,
        LiveGpoTreeSnapshot now,
        string gptRelative,
        List<string> problems)
    {
        LiveGpoFile? beforeFile = before.Find(gptRelative);
        LiveGpoFile? nowFile = now.Find(gptRelative);
        if (beforeFile is null || nowFile is null)
        {
            bool created = beforeFile is null && nowFile is not null &&
                LiveSaveFiles.GptVersion(LiveSaveFiles.Text(nowFile.Bytes)) is not null;
            bool bothAbsent = beforeFile is null && nowFile is null;
            if (!created && !bothAbsent)
            {
                problems.Add("gpt.ini disappeared or appeared without a parseable version");
            }

            return bothAbsent ? "absent before and after" : created ? "absent before, created with a version" : "removed";
        }

        if (nowFile.Bytes.AsSpan().SequenceEqual(beforeFile.Bytes))
        {
            return "byte identical";
        }

        string[] oldLines = Lines(beforeFile.Bytes);
        string[] newLines = Lines(nowFile.Bytes);
        if (oldLines.Length != newLines.Length)
        {
            problems.Add($"gpt.ini has {newLines.Length} line(s), the snapshot {oldLines.Length}");
            return $"line count {oldLines.Length} -> {newLines.Length}";
        }

        var notes = new List<string>();
        for (int index = 0; index < oldLines.Length; index++)
        {
            if (string.Equals(oldLines[index], newLines[index], StringComparison.Ordinal))
            {
                continue;
            }

            notes.Add(CompareGptLine(oldLines[index], newLines[index], problems));
        }

        return $"{beforeFile.Bytes.Length} -> {nowFile.Bytes.Length} bytes; " + string.Join("; ", notes);
    }

    private static string CompareGptLine(string oldLine, string newLine, List<string> problems)
    {
        if (oldLine.StartsWith(VersionPrefix, StringComparison.OrdinalIgnoreCase) &&
            newLine.StartsWith(VersionPrefix, StringComparison.OrdinalIgnoreCase))
        {
            bool oldOk = uint.TryParse(oldLine[VersionPrefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out uint low);
            bool newOk = uint.TryParse(newLine[VersionPrefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out uint high);
            if (!oldOk || !newOk || high <= low)
            {
                problems.Add($"gpt.ini version line must increase numerically: '{oldLine}' -> '{newLine}'");
            }

            return $"version {oldLine[VersionPrefix.Length..]} -> {newLine[VersionPrefix.Length..]}";
        }

        if (oldLine.StartsWith(MachineExtensionsPrefix, StringComparison.OrdinalIgnoreCase) &&
            newLine.StartsWith(MachineExtensionsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string oldValue = oldLine[MachineExtensionsPrefix.Length..];
            string newValue = newLine[MachineExtensionsPrefix.Length..];
            string[] oldTokens = Tokens(oldValue);
            string[] newTokens = Tokens(newValue);
            bool wellFormed = Residue(oldValue).Length == 0 && Residue(newValue).Length == 0;
            bool kept = IsSubsequence(oldTokens, newTokens);
            if (!wellFormed || !kept)
            {
                problems.Add($"gpt.ini machine extension names may only gain GUID tokens: '{oldLine}' -> '{newLine}'");
            }

            return $"machine extension names gained {string.Join(" ", newTokens.Except(oldTokens, StringComparer.OrdinalIgnoreCase))}";
        }

        problems.Add($"gpt.ini line changed beyond the version: '{oldLine}' -> '{newLine}'");
        return $"line '{oldLine}' -> '{newLine}'";
    }

    private static string[] Tokens(string value) =>
        GuidToken().Matches(value).Select(match => match.Value.ToUpperInvariant()).ToArray();

    private static string Residue(string value) =>
        GuidToken().Replace(value, string.Empty).Replace("[", string.Empty, StringComparison.Ordinal)
            .Replace("]", string.Empty, StringComparison.Ordinal).Trim();

    private static bool IsSubsequence(string[] kept, string[] all)
    {
        int next = 0;
        foreach (string token in all)
        {
            if (next < kept.Length && string.Equals(kept[next], token, StringComparison.Ordinal))
            {
                next++;
            }
        }

        return next == kept.Length;
    }

    private static string[] Lines(byte[] bytes) =>
        LiveSaveFiles.Text(bytes).Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();

    private static bool IsOwnFile(string relative, string polRelative, string gptRelative) =>
        relative.Equals(polRelative, StringComparison.OrdinalIgnoreCase) ||
        relative.Equals(gptRelative, StringComparison.OrdinalIgnoreCase);

    private static bool IsRulesKeyOnly(PolFileRecord record) =>
        record.KeyPath.Equals(RulesKey, StringComparison.OrdinalIgnoreCase) &&
        record.ValueName.Length == 0 &&
        record.Data.Length == 0;

    private static PolFileContent Empty() => new(PolFileReader.SupportedVersion, [], null);

    private static bool IsUnder(string keyPath, string root) =>
        keyPath.Equals(root, StringComparison.OrdinalIgnoreCase) ||
        keyPath.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);

    private static string RecordText(PolFileRecord record) =>
        Encoding.Unicode.GetString(record.Data).TrimEnd('\0');

    private static string Describe(PolFileRecord record) =>
        $"'{record.KeyPath}'; '{record.ValueName}'; {PolFileReader.TypeName(record.DataType)}; {record.Data.Length} bytes";

    private static string DescribeAll(IReadOnlyCollection<PolFileRecord> records) =>
        records.Count == 0
            ? "none"
            : string.Join(" | ", records.Take(ListLimit).Select(Describe)) +
                (records.Count > ListLimit ? $" | and {records.Count - ListLimit} more" : string.Empty);

    private static string DescribeChanged(IReadOnlyCollection<(PolFileRecord Old, PolFileRecord New)> pairs) =>
        pairs.Count == 0
            ? "none"
            : string.Join(" | ", pairs.Take(ListLimit).Select(pair =>
                $"'{pair.New.KeyPath}'; '{pair.New.ValueName}'; {PolFileReader.TypeName(pair.Old.DataType)} -> " +
                $"{PolFileReader.TypeName(pair.New.DataType)}; {pair.Old.Data.Length} -> {pair.New.Data.Length} bytes"));

    private static (List<PolFileRecord> Added, List<PolFileRecord> Removed, List<(PolFileRecord Old, PolFileRecord New)> Changed)
        Diff(PolFileContent before, PolFileContent after)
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
            if (remaining.TryGetValue(Signature(record), out List<PolFileRecord>? bucket) && bucket.Count > 0)
            {
                bucket.RemoveAt(bucket.Count - 1);
                continue;
            }

            added.Add(record);
        }

        var removed = remaining.Values.SelectMany(bucket => bucket).ToList();
        var changed = new List<(PolFileRecord Old, PolFileRecord New)>();
        foreach (PolFileRecord record in added.ToArray())
        {
            PolFileRecord? old = removed.FirstOrDefault(item =>
                item.KeyPath.Equals(record.KeyPath, StringComparison.OrdinalIgnoreCase) &&
                item.ValueName.Equals(record.ValueName, StringComparison.OrdinalIgnoreCase));
            if (old is null)
            {
                continue;
            }

            removed.Remove(old);
            added.Remove(record);
            changed.Add((old, record));
        }

        return (added, removed, changed);
    }

    private static string Signature(PolFileRecord record) =>
        string.Join('|', record.KeyPath.ToLowerInvariant(), record.ValueName.ToLowerInvariant(),
            record.DataType.ToString(CultureInfo.InvariantCulture), Convert.ToHexString(record.Data));
}

/// <summary>One local firewall rule as the test's own CIM read shows it.</summary>
internal sealed record LocalFirewallRuleRow(
    string Identity,
    string DisplayName,
    IReadOnlyList<string> Names,
    string Description,
    uint? Direction,
    uint? Action,
    uint? Enabled,
    string Program,
    string ApplicationDetail,
    string Service,
    IReadOnlyList<string> RemoteAddresses)
{
    internal string Describe =>
        $"identity '{Identity}', display name '{DisplayName}', description '{Description}', direction " +
        $"{Show(Direction)}, action {Show(Action)}, enabled {Show(Enabled)}, program '{Program}' " +
        $"({ApplicationDetail}), service '{Service}', remote addresses [{string.Join(", ", RemoteAddresses)}]";

    internal static string Show(uint? value) =>
        value is { } number ? number.ToString(CultureInfo.InvariantCulture) : "unreadable";
}

/// <summary>The rules one scan matched, the total rule count, and why the scan failed when it did.</summary>
internal sealed record LocalFirewallRuleScan(
    bool Readable,
    int RuleCount,
    IReadOnlyList<LocalFirewallRuleRow> Matches,
    string Detail)
{
    internal string Describe => Readable
        ? $"{RuleCount} rules read, {Matches.Count} matched: " + string.Join(" | ", Matches.Select(row => row.Describe))
        : "unreadable: " + Detail;
}

/// <summary>
/// The test's own read of the local firewall store through the NetSecurity CIM provider, with
/// <c>PolicyStore=localhost</c>. It never calls product code, so a product bug cannot hide in its own reader; the rule
/// set digest comes from the shared read-only capture instead.
/// </summary>
internal static class LocalFirewallRuleStore
{
    private const string NamespaceName = "root/StandardCimv2";
    private const string RuleClass = "MSFT_NetFirewallRule";
    private const string ApplicationAssociation = "MSFT_NetFirewallRuleFilterByApplication";
    private const string ApplicationFilterClass = "MSFT_NetApplicationFilter";
    private const string AddressAssociation = "MSFT_NetFirewallRuleFilterByAddress";
    private const string AddressFilterClass = "MSFT_NetAddressFilter";
    private const string ServiceAssociation = "MSFT_NetFirewallRuleFilterByService";
    private const string ServiceFilterClass = "MSFT_NetServiceFilter";

    private static readonly string[] NameProperties =
    ["ElementName", "DisplayName", "Name", "PolicyRuleName", "InstanceID"];

    /// <summary>Reads every rule whose name, display name, or identity starts with the prefix.</summary>
    internal static LocalFirewallRuleScan Scan(string namePrefix)
    {
        ArgumentException.ThrowIfNullOrEmpty(namePrefix);
        if (!OperatingSystem.IsWindows())
        {
            return new LocalFirewallRuleScan(false, 0, [],
                "The local firewall store read requires Windows.");
        }

        try
        {
            var matches = new List<LocalFirewallRuleRow>();
            int ruleCount = 0;
            using var sessionOptions = new DComSessionOptions();
            using CimSession session = CimSession.Create("localhost", sessionOptions);
            using CimOperationOptions queryOptions = CreatePolicyStoreOptions();
            foreach (CimInstance rule in session.QueryInstances(
                NamespaceName,
                "WQL",
                $"SELECT * FROM {RuleClass}",
                queryOptions))
            {
                using (rule)
                {
                    ruleCount++;
                    IReadOnlyList<string> names = CandidateNames(rule);
                    if (!names.Any(name => name.StartsWith(namePrefix, StringComparison.Ordinal)))
                    {
                        continue;
                    }

                    matches.Add(RowOf(session, rule, names));
                }
            }

            return new LocalFirewallRuleScan(true, ruleCount, matches, "The local store returned every rule.");
        }
        catch (Exception error) when (error is CimException or InvalidOperationException or IOException or
            UnauthorizedAccessException or PlatformNotSupportedException or ArgumentException)
        {
            return new LocalFirewallRuleScan(false, 0, [], $"{error.GetType().Name}: {error.Message}");
        }
    }

    /// <summary>
    /// Counts the rules with the name in the store of the rules that Windows uses now. Null when it cannot be read.
    /// </summary>
    internal static int? CountActive(string exactName, out string detail)
    {
        ArgumentException.ThrowIfNullOrEmpty(exactName);
        try
        {
            int count = 0;
            int ruleCount = 0;
            using var sessionOptions = new DComSessionOptions();
            using CimSession session = CimSession.Create("localhost", sessionOptions);
            using CimOperationOptions queryOptions = CreatePolicyStoreOptions("ActiveStore");
            foreach (CimInstance rule in session.QueryInstances(NamespaceName, "WQL", $"SELECT * FROM {RuleClass}", queryOptions))
            {
                using (rule)
                {
                    ruleCount++;
                    count += CandidateNames(rule).Contains(exactName, StringComparer.Ordinal) ? 1 : 0;
                }
            }

            detail = $"The active store holds {ruleCount} rules, {count} of them named '{exactName}'.";
            return count;
        }
        catch (Exception error) when (error is CimException or InvalidOperationException or IOException or
            UnauthorizedAccessException or PlatformNotSupportedException or ArgumentException)
        {
            detail = $"The active store could not be read: {error.GetType().Name}: {error.Message}.";
            return null;
        }
    }

    /// <summary>Deletes the one rule whose name, display name, or identity is exactly the given name.</summary>
    internal static bool Remove(string exactName, out string detail)
    {
        ArgumentException.ThrowIfNullOrEmpty(exactName);
        if (!OperatingSystem.IsWindows())
        {
            detail = "The local firewall store removal requires Windows.";
            return false;
        }

        var matches = new List<CimInstance>();
        try
        {
            using var sessionOptions = new DComSessionOptions();
            using CimSession session = CimSession.Create("localhost", sessionOptions);
            using CimOperationOptions queryOptions = CreatePolicyStoreOptions();
            try
            {
                foreach (CimInstance rule in session.QueryInstances(
                    NamespaceName,
                    "WQL",
                    $"SELECT * FROM {RuleClass}",
                    queryOptions))
                {
                    if (CandidateNames(rule).Contains(exactName, StringComparer.Ordinal))
                    {
                        matches.Add(rule);
                        continue;
                    }

                    rule.Dispose();
                }

                if (matches.Count == 0)
                {
                    detail = $"no rule carries '{exactName}', so nothing was deleted";
                    return true;
                }

                if (matches.Count > 1)
                {
                    detail = $"{matches.Count} rules carry '{exactName}', so the removal refused to guess which one " +
                        "this case created";
                    return false;
                }

                using CimOperationOptions deleteOptions = CreatePolicyStoreOptions();
                session.DeleteInstance(NamespaceName, matches[0], deleteOptions);
                detail = $"deleted the one rule carrying '{exactName}' from the local store";
                return true;
            }
            finally
            {
                foreach (CimInstance match in matches)
                {
                    match.Dispose();
                }
            }
        }
        catch (Exception error) when (error is CimException or InvalidOperationException or IOException or
            UnauthorizedAccessException or PlatformNotSupportedException or ArgumentException)
        {
            detail = $"{error.GetType().Name}: {error.Message}";
            return false;
        }
    }

    private static LocalFirewallRuleRow RowOf(CimSession session, CimInstance rule, IReadOnlyList<string> names)
    {
        string identity = GetString(rule, "PolicyRuleName") ?? GetString(rule, "InstanceID") ?? "<no identity>";
        string displayName = GetString(rule, "ElementName") ?? GetString(rule, "DisplayName") ??
            (names.Count > 0 ? names[0] : string.Empty);
        string program = ReadApplicationProgram(session, rule, out string applicationDetail);
        return new LocalFirewallRuleRow(
            identity,
            displayName,
            names,
            GetString(rule, "Description") ?? string.Empty,
            GetNumber(rule, "Direction"),
            GetNumber(rule, "Action"),
            GetNumber(rule, "Enabled"),
            program,
            applicationDetail,
            ReadFilter(session, rule, ServiceAssociation, ServiceFilterClass, "ServiceName").OfType<string>().FirstOrDefault() ?? "Any",
            [.. ReadFilter(session, rule, AddressAssociation, AddressFilterClass, "RemoteAddress")
                .SelectMany(value => value as string[] ?? ["Any"])]);
    }

    private static string ReadApplicationProgram(CimSession session, CimInstance rule, out string detail)
    {
        List<object?> paths = ReadFilter(session, rule, ApplicationAssociation, ApplicationFilterClass, "AppPath");
        detail = $"{paths.Count(path => path is not null)} application filter(s)";
        return paths.OfType<string>().FirstOrDefault() ?? string.Empty;
    }

    /// <summary>One property of every filter of one kind that belongs to the rule. Windows returns NULL for Any.</summary>
    private static List<object?> ReadFilter(CimSession session, CimInstance rule, string association, string filterClass, string property)
    {
        var values = new List<object?>();
        using CimOperationOptions filterOptions = CreatePolicyStoreOptions();
        foreach (CimInstance filter in session.EnumerateAssociatedInstances(
            NamespaceName, rule, association, filterClass, "GroupComponent", "PartComponent", filterOptions))
        {
            using (filter)
            {
                values.Add(GetValue(filter, property));
            }
        }

        return values;
    }

    private static IReadOnlyList<string> CandidateNames(CimInstance rule)
    {
        var names = new List<string>(NameProperties.Length);
        foreach (string property in NameProperties)
        {
            string? value = GetString(rule, property);
            if (!string.IsNullOrWhiteSpace(value) && !names.Contains(value, StringComparer.Ordinal))
            {
                names.Add(value);
            }
        }

        return names;
    }

    private static string? GetString(CimInstance instance, string propertyName) =>
        GetValue(instance, propertyName) as string;

    private static uint? GetNumber(CimInstance instance, string propertyName)
    {
        object? value = GetValue(instance, propertyName);
        if (value is null)
        {
            return null;
        }

        try
        {
            return Convert.ToUInt32(value, CultureInfo.InvariantCulture);
        }
        catch (Exception error) when (error is FormatException or InvalidCastException or OverflowException)
        {
            return null;
        }
    }

    private static object? GetValue(CimInstance instance, string propertyName) =>
        instance.CimInstanceProperties
            .FirstOrDefault(property => string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            ?.Value;

    private static CimOperationOptions CreatePolicyStoreOptions(string policyStore = "localhost")
    {
        var options = new CimOperationOptions();
        options.SetCustomOption("PolicyStore", policyStore, CimType.String, mustComply: true);
        return options;
    }
}

/// <summary>
/// The firewall policy that Windows applied from the policy files, read through the 64-bit view and never written. Only
/// values count: Windows keeps empty keys, and an empty key holds no policy.
/// </summary>
internal sealed record AppliedFirewallPolicy(IReadOnlySet<string> Values, string? Error)
{
    internal const string KeyPath = @"SOFTWARE\Policies\Microsoft\WindowsFirewall";
    private const int ListLimit = 20;

    internal string Describe => Error is null ? $"{Values.Count} value(s)" : "unreadable: " + Error;

    internal bool SameAs(AppliedFirewallPolicy other) => Error is null && other.Error is null && Values.SetEquals(other.Values);

    internal string DifferenceFrom(AppliedFirewallPolicy before)
    {
        if (Error is not null)
        {
            return Describe;
        }

        string[] lines = [.. Values.Except(before.Values).Select(value => "+ " + value), .. before.Values.Except(Values).Select(value => "- " + value)];
        return lines.Length == 0 ? "none" : string.Join("; ", lines.Take(ListLimit));
    }

    internal static AppliedFirewallPolicy Capture()
    {
        var values = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? root = machine.OpenSubKey(KeyPath, writable: false);
            if (root is not null)
            {
                Read(root, string.Empty, values);
            }

            return new AppliedFirewallPolicy(values, null);
        }
        catch (Exception error) when (error is IOException or SecurityException or UnauthorizedAccessException)
        {
            return new AppliedFirewallPolicy(values, $"{error.GetType().Name}: {error.Message}");
        }
    }

    private static void Read(RegistryKey key, string path, HashSet<string> values)
    {
        foreach (string name in key.GetValueNames())
        {
            object? data = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            string text = data switch
            {
                byte[] bytes => Convert.ToHexString(bytes),
                string[] strings => string.Join("\0", strings),
                _ => Convert.ToString(data, CultureInfo.InvariantCulture) ?? string.Empty,
            };
            values.Add($"{path}|{name}|{key.GetValueKind(name)}|{text}");
        }

        foreach (string name in key.GetSubKeyNames())
        {
            using RegistryKey? child = key.OpenSubKey(name, writable: false);
            if (child is not null)
            {
                Read(child, path + "\\" + name, values);
            }
        }
    }
}
