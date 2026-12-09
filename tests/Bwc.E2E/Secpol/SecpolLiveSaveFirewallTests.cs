using System.Globalization;
using Bwc.E2E.Harness;
using Microsoft.Management.Infrastructure;
using Microsoft.Management.Infrastructure.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>
/// Elevated, effect neutral live save of the Windows Firewall family through the shipping BwcSecpol.exe: the New Rule
/// wizard creates one Block rule for a program that never exists, the properties sheet changes its description, and the
/// toolbar deletes it again. The application persists through the NetSecurity CIM provider into the local firewall
/// store, so the real policy folder must keep its exact bytes for the whole case. Failure modes:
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
    private const uint InboundDirection = 1;
    private const uint BlockActionCode = 4;
    private const uint EnabledState = 1;

    private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan StatusTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan NativeSettleTimeout = TimeSpan.FromSeconds(NativeSettleSeconds);
    private static readonly TimeSpan RepairSettleTimeout = TimeSpan.FromSeconds(RepairSettleSeconds);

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

    internal FirewallInertBlockRuleLiveCase(E2EConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
        _checkStart = E2EResults.CheckCount;
        PolicyRoot = GpoGuard.RealRoot;
        RuleName = RunNamePrefix + config.RunId;
        ProgramPath = ProgramPathOf(RuleName);
        Description = "BWC-E2E firewall rule description " + config.RunId;
        Evidence = new LiveCaseEvidence(Slug, config.RunId, DateTimeOffset.UtcNow);
    }

    internal string Slug => "firewall-inert-block-rule";

    internal string Prefix => "secpol.live-save.firewall.";

    internal string PolicyRoot { get; }

    /// <summary>The display name the wizard is given, and the only rule name this case may ever delete.</summary>
    internal string RuleName { get; }

    /// <summary>The fully qualified program path a refresh can never make dangerous, because it never exists.</summary>
    internal string ProgramPath { get; }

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
        VerifyTreeUnchanged("write.tree-after-create", "after the create");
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

        bool staged = run.SetDialogValue(PropertiesDescription, Description);
        bool applyEnabled = staged && run.DialogButtonEnabled(PropertiesApply);
        Record("app.description-staged", staged && applyEnabled,
            $"Description set to '{Description}'={staged}; Apply enabled={applyEnabled}; " +
            $"status='{run.FirewallDialogStatus}'.");
        if (!staged || !applyEnabled)
        {
            Evidence.Problems.Add(
                $"The sheet refused the planned description or kept Apply disabled, so nothing was written; " +
                $"status='{run.FirewallDialogStatus}'.");
            CloseSheet(run);
            return false;
        }

        bool clicked = run.ClickDialogButton(PropertiesApply);
        bool applied = clicked && run.WaitForFirewallDialogStatus(AppliedStatus, StatusTimeout);
        string status = run.FirewallDialogStatus;
        Evidence.Sandbox.Add($"description apply: invoked={clicked}, status='{status}'");
        Record("app.description-applied", applied,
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
            row.Enabled == EnabledState &&
            string.Equals(row.Program, ProgramPath, StringComparison.Ordinal);
        bool descriptionOk = row is not null && string.Equals(row.Description, Description, StringComparison.Ordinal);
        Record("write.description", descriptionOk && fieldsKept && identityKept,
            row is null
                ? $"The local store holds {rows.Matches.Count} rule(s) for '{RuleName}', so the edit is unproven. " +
                    (after is null ? $"The store could not be read: {storeError}." : string.Empty) +
                    $" {rows.Describe}"
                : $"Expected description '{Description}' and unchanged display name, direction, action, enabled state, " +
                    $"and program; identity set unchanged={identityKept}. Observed {row.Describe}.");
        VerifyTreeUnchanged("write.tree-after-edit", "after the description edit");
        return descriptionOk && fieldsKept && identityKept;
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
        VerifyTreeUnchanged("write.tree-after-delete", "after the delete");
        ComparePolicyFolder("gpo-tree.midcase", "after the delete, before the restore");
        return digestOk && gone;
    }

    private void VerifyTreeUnchanged(string checkId, string when)
    {
        LiveGpoTreeSnapshot now = LiveGpoTreeSnapshot.Capture(PolicyRoot);
        IReadOnlyList<string> differences = _treeBefore!.CompareWith(now);
        Evidence.GpoDifferences.AddRange(differences);
        Evidence.GpoTreeActions.Add($"{when}: digest {now.Digest}, {differences.Count} difference(s)");
        Record(checkId, differences.Count == 0,
            $"The real policy folder must stay byte identical {when}. {now.Describe}, {differences.Count} " +
            "difference(s): " + (differences.Count == 0 ? "none." : string.Join("; ", differences.Take(20)) + "."));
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
    string ApplicationDetail)
{
    internal string Describe =>
        $"identity '{Identity}', display name '{DisplayName}', description '{Description}', direction " +
        $"{Show(Direction)}, action {Show(Action)}, enabled {Show(Enabled)}, program '{Program}' " +
        $"({ApplicationDetail})";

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
            applicationDetail);
    }

    private static string ReadApplicationProgram(CimSession session, CimInstance rule, out string detail)
    {
        var paths = new List<string>(1);
        using CimOperationOptions filterOptions = CreatePolicyStoreOptions();
        foreach (CimInstance filter in session.EnumerateAssociatedInstances(
            NamespaceName,
            rule,
            ApplicationAssociation,
            ApplicationFilterClass,
            "GroupComponent",
            "PartComponent",
            filterOptions))
        {
            using (filter)
            {
                string? path = GetString(filter, "AppPath") ?? GetString(filter, "Program");
                if (!string.IsNullOrEmpty(path))
                {
                    paths.Add(path);
                }
            }
        }

        detail = $"{paths.Count} application filter(s)";
        return paths.Count > 0 ? paths[0] : string.Empty;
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

    private static CimOperationOptions CreatePolicyStoreOptions()
    {
        var options = new CimOperationOptions();
        options.SetCustomOption("PolicyStore", "localhost", CimType.String, mustComply: true);
        return options;
    }
}
