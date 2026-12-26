using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Bwc.Gpo.Refresh;
using Bwc.Gpo.Store;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Bwc.E2E.Secpol;

/// <summary>
/// Elevated, effect-neutral live save of the AppLocker family through the shipping BwcSecpol.exe: the Script Rules
/// collection gains one Allow rule for Everyone with condition Path <c>*</c>, and the same editor removes it again.
/// The application persists AppLocker through the inbox Set-AppLockerPolicy cmdlet into the machine policy file and the
/// local AppLocker registry key, so the test proves both with its own readers and restores the policy folder from bytes
/// held in memory. The registry mirror of the policy file lags until policy applies, so the case asks Windows to apply the
/// machine's own current policy through the product's public refresher before it reads the registry.
/// Failure modes: docs/failure-modes/secpol-live-save-applocker.md.
/// </summary>
[TestClass]
public sealed class SecpolLiveSaveAppLockerTests
{
    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("Elevated")]
    [TestCategory("E2EOnly")]
    public void SecpolLiveSave_AppLockerAllowAllScriptRuleCreateRemoveAndRestore()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var liveCase = new AppLockerAllowAllScriptRuleLiveCase(GuiGate.Config);
        liveCase.Run();

        IReadOnlyList<string> failures = liveCase.FailuresSinceStart;
        Assert.AreEqual(
            0,
            failures.Count,
            $"Elevated AppLocker live save failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
        if (liveCase.Inconclusive is { } reason)
        {
            Assert.Inconclusive(reason);
        }
    }
}

/// <summary>
/// One run of the AppLocker live case. Every step records its checks and its evidence; Run never throws, so the artifact
/// and the restore always happen.
/// </summary>
internal sealed class AppLockerAllowAllScriptRuleLiveCase
{
    private const string RuleNamePrefix = "BWC-E2E-";
    private const string ScriptRulesRow = "Script Rules";
    private const string EveryoneSid = "S-1-1-0";
    private const string AllowAction = "Allow";
    private const string PathCondition = "Path";
    private const string AnyScriptPath = "*";
    private const string SheetLabel = "SecpolAppLockerRuleProperties";
    private const string NameEditor = "SecpolAppLockerRuleName";
    private const string SidEditor = "SecpolAppLockerRuleSid";
    private const string ActionChoice = "SecpolAppLockerRuleAction";
    private const string ConditionChoice = "SecpolAppLockerRuleConditionKind";
    private const string ConditionEditor = "SecpolAppLockerRuleConditionValue";
    private const string ApplyButton = "SecpolAppLockerApply";
    private const string CancelButton = "SecpolAppLockerCancel";
    private const string RemoveButton = "SecpolAppLockerRemoveRule";
    private const string ConfirmRemoveButton = "SecpolAppLockerConfirmRemove";
    private const string ConfirmRemoveText = "SecpolAppLockerConfirmRemoveText";
    private const string FirstRuleQuestion = "SecpolAppLockerFirstRuleText";
    private const string AppliedStatus = "AppLocker rule applied and verified";
    private const string ConfirmSentence = "Remove this AppLocker rule from local policy?";
    private const string RegistryKeyPath = @"SOFTWARE\Policies\Microsoft\Windows\SrpV2";
    private const string RecordKeyPrefix = @"Software\Policies\Microsoft\Windows\SrpV2";
    private const string ScriptCollection = "Script";
    private const string ScriptCollectionKeyPath = RecordKeyPrefix + "\\" + ScriptCollection;
    private const string CollectionValueName = "AllowWindows";
    private const string RuleValueName = "Value";
    private const uint RegDword = 4;
    private const uint RegSz = 1;
    private const int RefreshSettleSeconds = 60;
    private const string NotRunReason =
        "not-run: the case stopped before the shipping application was launched, so nothing was edited";

    private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StatusTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ApplyTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan RefreshSettleTimeout = TimeSpan.FromSeconds(RefreshSettleSeconds);

    private readonly E2EConfig _config;
    private readonly IPolicyRefresher _refresher = new UserenvPolicyRefresher();
    private readonly int _checkStart;
    private LiveGpoTreeSnapshot? _treeBefore;
    private LiveGpoTreeSnapshot? _treeAfterSave;
    private GpoGuard.Snapshot? _gpoBefore;
    private PolFileContent? _polBefore;
    private AppLockerRegistrySnapshot? _registryBefore;
    private ApplicationIdentityState? _serviceBefore;
    private SecpolRun? _run;
    private string? _shipExecutable;
    private string? _createdKeyPath;
    private string? _createdValueName;
    private string? _createdRuleId;
    private bool _applyInvoked;
    private bool _removeConfirmed;
    private bool _registryRepairAttempted;
    private bool _editStarted;
    private bool _collectionRecordBefore;
    private PolFileRecord? _collectionRecord;

    internal AppLockerAllowAllScriptRuleLiveCase(E2EConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
        _checkStart = E2EResults.CheckCount;
        PolicyRoot = GpoGuard.RealRoot;
        RuleName = RuleNamePrefix + config.RunId;
        PolPath = GpoFileNames.PolPath(PolicyRoot, GpoSide.Machine);
        PolRelative = Path.GetRelativePath(PolicyRoot, PolPath);
        GptIniPath = GpoFileNames.GptIniPath(PolicyRoot);
        GptIniRelative = Path.GetRelativePath(PolicyRoot, GptIniPath);
        Evidence = new LiveCaseEvidence(Slug, config.RunId, DateTimeOffset.UtcNow);
    }

    internal string Slug => "applocker-script-rule";

    internal string Prefix => "secpol.live-save.applocker.";

    internal string PolicyRoot { get; }

    /// <summary>The rule name the case stages, and the only rule this case may ever remove.</summary>
    internal string RuleName { get; }

    internal string PolPath { get; }

    internal string PolRelative { get; }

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
        if (!TakeSnapshot() || !CheckPreconditions())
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
        _polBefore = PolFileReader.Read(PolPath);
        _registryBefore = AppLockerSrpV2Registry.Capture();
        _serviceBefore = ApplicationIdentityServiceState.Capture();

        Evidence.GpoTreeActions.Add($"policy folder: {_treeBefore.Describe}; complete={_treeBefore.Complete}");
        Evidence.GpoTreeActions.Add(
            "policy folder baseline: " +
            (guardComplete ? $"digest {_gpoBefore!.Digest}" : $"incomplete, {gpoError ?? "unreadable entries"}"));
        Evidence.PolFileRecords.Add("before the case: " + Describe(_polBefore));
        Evidence.RegistryActions.Add($"before the case: {_registryBefore.Describe}");
        Evidence.Sandbox.Add("service before the case: " + _serviceBefore.Describe);

        string detail =
            $"Policy folder {_treeBefore.Describe}; complete={_treeBefore.Complete}; run level baseline " +
            (guardComplete ? $"digest {_gpoBefore!.Digest}; " : $"incomplete ({gpoError ?? "unreadable entries"}); ") +
            $"policy file {Describe(_polBefore)}; AppLocker registry {_registryBefore.Describe}; {_serviceBefore.Describe}.";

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

        if (!_polBefore.Valid)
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
                "The local AppLocker registry key could not be read, so a baseline for the native comparison is " +
                $"unavailable and no edit was attempted. {detail}");
        }

        if (!_serviceBefore.Readable)
        {
            return EndInconclusive(
                "snapshot",
                "The Application Identity service state could not be read, so the case cannot prove the save leaves it " +
                $"stopped and no edit was attempted. {detail}");
        }

        Record("snapshot", true, detail);
        return true;
    }

    private bool CheckPreconditions()
    {
        PolFileRecord[] srpRecords = _polBefore!.Records.Where(IsSrpV2Record).ToArray();
        PolFileRecord[] foreign = srpRecords.Where(record => !IsNativeAllowWindows(record)).ToArray();
        _collectionRecordBefore = srpRecords.Length > foreign.Length;
        Evidence.PolFileRecords.Add(
            $"SrpV2 records before the case: {srpRecords.Length}; native '{ScriptCollection}' collection record " +
            $"'{CollectionValueName}' present={_collectionRecordBefore}");
        if (foreign.Length > 0)
        {
            return EndInconclusive(
                "precondition.no-local-collections",
                $"The machine policy file already holds {foreign.Length} SrpV2 record(s) besides the native collection " +
                $"record, such as '{foreign[0].Describe}', so this case would replace a configured AppLocker policy and " +
                "no edit was attempted.");
        }

        if (_registryBefore!.HoldsRuleCollection)
        {
            return EndInconclusive(
                "precondition.no-local-collections",
                $"The local AppLocker registry key '{RegistryKeyPath}' already holds {_registryBefore.Rules.Count} rule " +
                $"key(s), such as '{_registryBefore.Rules[0].RelativePath}', so this case would replace a configured " +
                "policy and no edit was attempted.");
        }

        Record(
            "precondition.no-local-collections",
            true,
            $"The machine policy file holds {_polBefore.Records.Count} record(s) and no SrpV2 record other than the " +
            $"native '{ScriptCollection}' '{CollectionValueName}' record (present={_collectionRecordBefore}), and " +
            $"'{RegistryKeyPath}' is {(_registryBefore.Exists ? "present with no rule key" : "absent")}. The planned rule " +
            $"is '{RuleName}', {AllowAction} for {EveryoneSid}, condition {PathCondition} '{AnyScriptPath}'.");
        return true;
    }

    private void DriveApplication()
    {
        _editStarted = true;
        SecpolRun run = SecpolRun.OpenShipping(_shipExecutable!, _config.DataRootFor("secpol-live-save-applocker"));
        _run = run;
        bool opened = run.OpenAppLockerCollection(ScriptRulesRow);
        Record(
            "app.page-open",
            opened,
            $"The '{ScriptRulesRow}' page was reached={opened}; title='{run.PageTitle}', page status='{run.PageStatus}'; " +
            $"rows=[{string.Join(" | ", run.ListRows())}].");
        if (!opened)
        {
            Evidence.Problems.Add($"The '{ScriptRulesRow}' page of the shipping application was not reached.");
            return;
        }

        bool created = CreateRule(run);
        bool createdOk = VerifyCreated();
        CloseSheet(run);
        if (!created || !createdOk)
        {
            return;
        }

        bool removed = RemoveRule(run);
        bool removedOk = VerifyRemoved();
        if (!removed || !removedOk)
        {
            Evidence.Problems.Add($"The removal of '{RuleName}' through the editor was not proven.");
        }

        CloseApplication();
    }

    private bool CreateRule(SecpolRun run)
    {
        bool sheet = run.ClickAppLockerNewRule() && run.WaitForDialog(SheetLabel, DialogTimeout);
        bool nameStaged = sheet && run.SetDialogValue(NameEditor, RuleName);
        bool sidStaged = nameStaged && run.SetDialogValue(SidEditor, EveryoneSid);
        bool actionStaged = sidStaged && run.SetDialogEnum(ActionChoice, AllowAction);
        bool conditionStaged = actionStaged && run.SetDialogEnum(ConditionChoice, PathCondition);
        bool valueStaged = conditionStaged && run.SetDialogValue(ConditionEditor, AnyScriptPath);
        bool staged = valueStaged &&
            string.Equals(run.DialogValue(NameEditor), RuleName, StringComparison.Ordinal) &&
            string.Equals(run.DialogValue(SidEditor), EveryoneSid, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(run.DialogSelectedItem(ActionChoice), AllowAction, StringComparison.Ordinal) &&
            string.Equals(run.DialogSelectedItem(ConditionChoice), PathCondition, StringComparison.Ordinal) &&
            string.Equals(run.DialogValue(ConditionEditor), AnyScriptPath, StringComparison.Ordinal);
        string status = run.AppLockerDialogStatus;
        Record(
            "app.rule-staged",
            staged,
            $"New rule editor opened={sheet}; name '{RuleName}'={nameStaged}; SID {EveryoneSid}={sidStaged}; action " +
            $"{AllowAction}={actionStaged}; condition {PathCondition}={conditionStaged}; path '{AnyScriptPath}'=" +
            $"{valueStaged}; status='{status}'.");
        if (!staged)
        {
            Evidence.Problems.Add($"The rule editor refused a planned input before any write; status='{status}'.");
            return false;
        }

        bool applyEnabled = run.DialogButtonEnabled(ApplyButton);
        bool clicked = applyEnabled && run.ClickDialogButton(ApplyButton);
        _applyInvoked = clicked;

        // The rule is the first one of its collection, so the sheet offers the default rules. No keeps the plan of this
        // case, which is one new record.
        bool answered = clicked && run.WaitForDialog(FirstRuleQuestion, DialogTimeout) &&
            run.ClickDialogButton("DialogSecondary");
        bool applied = answered && run.WaitForAppLockerDialogStatus(AppliedStatus, ApplyTimeout);
        status = run.AppLockerDialogStatus;
        Record(
            "app.rule-applied",
            applied,
            $"Apply enabled after the draft was staged={applyEnabled}; Apply invoked={clicked}; default rules offered and " +
            $"declined={answered}; status='{status}' " +
            $"(must contain '{AppliedStatus}').");
        if (!applied)
        {
            Evidence.Problems.Add($"The save did not report '{AppliedStatus}'; status='{status}'.");
            return false;
        }

        bool listed = run.WaitForRowsContaining(RuleName, StatusTimeout);
        Record(
            "app.rule-listed",
            listed,
            $"The '{ScriptRulesRow}' list shows a row containing '{RuleName}'={listed}; " +
            $"rows=[{string.Join(" | ", run.ListRows())}].");
        return listed;
    }

    private bool VerifyCreated()
    {
        PolFileContent after = PolFileReader.Read(PolPath);
        (IReadOnlyList<PolFileRecord> added, IReadOnlyList<PolFileRecord> removed) = CompareRecords(_polBefore!, after);
        Evidence.PolFileRecords.Add("after the save: " + Describe(after));
        PolFileRecord[] ruleRecords = added.Where(item => TryReadScriptRuleId(item.KeyPath, out _)).ToArray();
        PolFileRecord[] collectionRecords = added.Where(IsScriptCollectionRecord).ToArray();
        int otherRecords = added.Count - ruleRecords.Length - collectionRecords.Length;
        PolFileRecord? collection = collectionRecords.Length == 1 ? collectionRecords[0] : null;
        bool collectionOk = _collectionRecordBefore
            ? collectionRecords.Length == 0
            : collection is not null && IsNativeAllowWindows(collection);
        bool oneNewRecord = after.Valid && removed.Count == 0 && ruleRecords.Length == 1 && otherRecords == 0 &&
            collectionOk;
        _collectionRecord = !_collectionRecordBefore && collectionOk ? collection : null;
        Evidence.PolFileRecords.Add(
            _collectionRecordBefore
                ? $"native collection record: '{CollectionValueName}' was present before the case, so none was expected"
                : collection is null
                    ? $"native collection record: expected one '{CollectionValueName}' record, found {collectionRecords.Length}"
                    : $"native collection record: {collection.Describe}; data {Convert.ToHexString(collection.Data)}");
        Record(
            "write.exactly-one-new-record",
            oneNewRecord,
            $"PolFileReader on '{PolPath}': {_polBefore!.Records.Count} record(s) before, {after.Records.Count} after; " +
            $"expected one rule record under '{ScriptCollection}\\<guid>' plus " +
            (_collectionRecordBefore
                ? $"no collection record ('{CollectionValueName}' was present before)"
                : $"one native '{ScriptCollection}' '{CollectionValueName}' REG_DWORD record of 4 bytes") +
            $"; rule records={ruleRecords.Length}, collection records={collectionRecords.Length}, other={otherRecords}; " +
            $"added=[{DescribeRecords(added)}]; removed=[{DescribeRecords(removed)}].");

        PolFileRecord record = ruleRecords.Length == 1
            ? ruleRecords[0]
            : new PolFileRecord(string.Empty, string.Empty, 0, [], 0);
        string ruleId = string.Empty;
        bool scriptRule = ruleRecords.Length == 1 && TryReadScriptRuleId(record.KeyPath, out ruleId);
        string text = scriptRule ? RecordText(record) : string.Empty;
        bool valueName = scriptRule && record.ValueName.Equals(RuleValueName, StringComparison.OrdinalIgnoreCase);
        bool isText = scriptRule && record.DataType == RegSz;
        bool namesRule = text.Contains(RuleName, StringComparison.Ordinal);
        bool namesEveryone = text.Contains(EveryoneSid, StringComparison.Ordinal);
        bool holdsRule = scriptRule && valueName && isText && namesRule && namesEveryone;
        if (scriptRule)
        {
            _createdKeyPath = record.KeyPath;
            _createdValueName = record.ValueName;
            _createdRuleId = ruleId;
        }

        Evidence.PolFileRecords.Add(ruleRecords.Length == 1
            ? $"added rule record: {record.Describe}; text '{Shorten(text)}'"
            : "added rule record: none or more than one");
        Record(
            "write.script-record-holds-rule",
            holdsRule,
            ruleRecords.Length != 1
                ? "The save did not add exactly one rule record, so the added record cannot be the Script rule."
                : $"The added record key path '{record.KeyPath}' is '{ScriptCollection}\\<guid>'={scriptRule}; value " +
                    $"name '{record.ValueName}' is '{RuleValueName}'={valueName}; type " +
                    $"{PolFileReader.TypeName(record.DataType)} is REG_SZ={isText}, {record.Data.Length} data bytes; its " +
                    $"text names '{RuleName}'={namesRule} and '{EveryoneSid}'={namesEveryone}; text='{Shorten(text)}'.");

        bool treeOk = CheckTree("write.tree-after-save", "after the save");
        bool gptOk = CheckGptIni();
        bool registryOk = CheckRegistryAfterSave();
        bool serviceOk = CheckServiceAfterSave();
        return oneNewRecord && holdsRule && treeOk && gptOk && registryOk && serviceOk;
    }

    private bool RemoveRule(SecpolRun run)
    {
        bool selected = run.SelectPolicyRow(RuleName) && run.ClickProperties();
        bool sheet = selected && run.WaitForDialog(SheetLabel, DialogTimeout);
        string caption = sheet ? run.DialogValue(SheetLabel) : string.Empty;
        string stagedName = sheet ? run.DialogValue(NameEditor) : string.Empty;
        bool ownRule = sheet && string.Equals(stagedName, RuleName, StringComparison.Ordinal);
        Record(
            "app.remove-sheet",
            ownRule,
            $"The rule row '{RuleName}' was selected={selected}; its editor opened={sheet}; the editor's name field " +
            $"holds the rule name={ownRule} ('{stagedName}'); sheet label '{caption}'.");
        if (!ownRule)
        {
            Evidence.Problems.Add(
                $"The properties editor of '{RuleName}' did not open with the rule name; name field '{stagedName}'.");
            CloseSheet(run);
            return false;
        }

        bool promptShown = run.ClickDialogButton(RemoveButton);
        bool confirmReady = promptShown && run.WaitForDialogControlVisibleAndEnabled(ConfirmRemoveButton, DialogTimeout);
        string confirmation = confirmReady ? run.DialogValue(ConfirmRemoveText) : string.Empty;
        bool sentence = confirmReady && confirmation.Contains(ConfirmSentence, StringComparison.Ordinal);
        Record(
            "app.remove-confirmation",
            sentence,
            $"Remove invoked={promptShown}; the confirmation became visible and enabled={confirmReady}; " +
            $"text='{confirmation}' names the product's own sentence={sentence}; status='{run.AppLockerDialogStatus}'.");
        if (!sentence)
        {
            Evidence.Problems.Add($"The Remove confirmation did not become ready with its own sentence; text='{confirmation}'.");
            CloseSheet(run);
            return false;
        }

        bool confirmed = run.ClickDialogButton(ConfirmRemoveButton);
        _removeConfirmed = confirmed;
        bool applied = confirmed && run.WaitForAppLockerDialogStatus(AppliedStatus, ApplyTimeout);
        bool gone = applied && WaitForRuleGone(run, StatusTimeout);
        Record(
            "app.rule-removed",
            gone,
            $"The confirmation was accepted={confirmed}; status='{run.AppLockerDialogStatus}' (must contain " +
            $"'{AppliedStatus}'); the list no longer shows '{RuleName}'={gone}; " +
            $"rows=[{string.Join(" | ", run.ListRows())}].");
        CloseSheet(run);
        return gone;
    }

    private bool VerifyRemoved()
    {
        PolFileContent after = PolFileReader.Read(PolPath);
        (IReadOnlyList<PolFileRecord> allAdded, IReadOnlyList<PolFileRecord> removed) =
            CompareRecords(_polBefore!, after);
        bool residueExpected = _collectionRecord is not null;
        PolFileRecord[] residues = allAdded.Where(IsNativeAllowWindows).ToArray();
        PolFileRecord? residue = residueExpected && residues.Length == 1 ? residues[0] : null;
        PolFileRecord[] added = residue is null
            ? allAdded.ToArray()
            : allAdded.Where(item => !ReferenceEquals(item, residue)).ToArray();
        bool residueOk = !residueExpected || residue is not null;
        bool targetGone = _createdKeyPath is not null
            ? after.Find(_createdKeyPath, _createdValueName!) is null
            : !after.Records.Any(record => IsSrpV2Record(record) && RecordText(record).Contains(RuleName, StringComparison.Ordinal));
        Evidence.PolFileRecords.Add("after the removal: " + Describe(after));
        Evidence.PolFileRecords.Add(
            $"after the removal: added=[{DescribeRecords(allAdded)}]; removed=[{DescribeRecords(removed)}]");
        Evidence.PolFileRecords.Add(
            residue is null
                ? $"native residue after the removal: none (expected={residueExpected})"
                : $"native residue after the removal: {residue.Describe}; data {Convert.ToHexString(residue.Data)}; at " +
                    $"the save it was {Convert.ToHexString(_collectionRecord!.Data)}");
        bool recordsOk = after.Valid && added.Length == 0 && removed.Count == 0 && targetGone && residueOk;
        Record(
            "write.removal-restores-records",
            recordsOk,
            $"After the removal the policy file must hold no SrpV2 record for '{RuleName}' and every other record must " +
            $"keep its bytes, plus the native '{ScriptCollection}' '{CollectionValueName}' collection record when the " +
            $"save added it (expected={residueExpected}, found={residue is not null}); the target record is " +
            $"absent={targetGone}; unexplained added=[{DescribeRecords(added)}]; removed=[{DescribeRecords(removed)}].");
        bool treeOk = CheckTree("write.tree-after-removal", "after the removal");
        bool registryOk = CheckRegistryAfterRemoval();
        return recordsOk && treeOk && registryOk;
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
            $"The policy folder must change only in '{PolRelative}' and '{GptIniRelative}' {when}; an added folder is " +
            $"tolerated only while it holds no file, and the restore removes it. {now.Describe}; created empty " +
            $"folders=[{string.Join("; ", createdFolders)}]; differences: " +
            $"{(differences.Count == 0 ? "none" : string.Join("; ", differences.Take(20)))}.");
        return unexpected.Count == 0;
    }

    /// <summary>The folder path when the difference is an added folder that holds no file in the captured tree.</summary>
    private string? CreatedEmptyFolder(string difference, LiveGpoTreeSnapshot now)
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
        bool ok = unchanged || bumped;
        Evidence.GpoTreeActions.Add(
            $"gpt.ini after the save: {(now is null ? "absent" : now.Describe)}; Version {Show(versionBefore)} -> " +
            $"{Show(versionAfter)}");
        Record(
            "write.gpt-ini",
            ok,
            $"gpt.ini after the save: {(unchanged ? "byte identical" : "changed")}; Version {Show(versionBefore)} -> " +
            $"{Show(versionAfter)} (a change must increase the version)={bumped}.");
        return ok;
    }

    private bool CheckRegistryAfterSave()
    {
        bool refreshed = RequestMachineRefresh("write.refresh-after-save", "after the save");
        AppLockerRegistrySnapshot after = refreshed
            ? WaitForRegistry(HoldsCreatedRule, RefreshSettleTimeout)
            : AppLockerSrpV2Registry.Capture();
        SrpV2Rule[] added = after.Rules
            .Where(rule => !_registryBefore!.Rules.Any(
                before => before.RelativePath.Equals(rule.RelativePath, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        SrpV2Rule[] removed = _registryBefore!.Rules
            .Where(rule => !after.Rules.Any(
                now => now.RelativePath.Equals(rule.RelativePath, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        SrpV2Rule? rule = after.Readable && added.Length == 1 ? added[0] : null;
        bool script = rule is not null && rule.Collection.Equals(ScriptCollection, StringComparison.OrdinalIgnoreCase);
        bool holdsRule = false;
        if (script)
        {
            string rulePath = rule!.RelativePath;
            holdsRule = after.Values.Any(value =>
                value.OwnerPath.Equals(rulePath, StringComparison.OrdinalIgnoreCase) &&
                value.Text.Contains(RuleName, StringComparison.Ordinal));
        }

        bool idAgrees = rule is not null && _createdRuleId is not null &&
            rule.RuleId.Equals(_createdRuleId, StringComparison.OrdinalIgnoreCase);
        Evidence.RegistryActions.Add($"after the save: {after.Describe}");
        Evidence.RegistryActions.Add(
            $"added rule keys [{string.Join("; ", added.Select(item => item.RelativePath))}]; removed rule keys " +
            $"[{string.Join("; ", removed.Select(item => item.RelativePath))}]");
        Evidence.RegistryActions.Add(
            $"rule id agreement: policy file '{_createdRuleId ?? "none"}' and registry " +
            $"'{rule?.RuleId ?? "none"}' agree={idAgrees}");
        bool idOk = _createdRuleId is null || idAgrees;
        bool ok = after.Readable && added.Length == 1 && removed.Length == 0 && script && holdsRule && idOk;
        Record(
            "write.registry",
            ok,
            $"'{RegistryKeyPath}' after a machine policy refresh (refreshed={refreshed}, waited up to " +
            $"{RefreshSettleSeconds} seconds): {_registryBefore.Rules.Count} rule key(s) before, {after.Rules.Count} " +
            $"after; added={added.Length}, removed={removed.Length}; the added rule is in the '{ScriptCollection}' " +
            $"collection={script}, its id equals the policy file's id={idOk}, and its text names " +
            $"'{RuleName}'={holdsRule}.");
        return ok;
    }

    private bool CheckServiceAfterSave()
    {
        ApplicationIdentityState after = ApplicationIdentityServiceState.Capture();
        bool same = SameServiceState(after);
        Evidence.Sandbox.Add("service after the save: " + after.Describe);
        Record(
            "service.after-save",
            same,
            $"The Application Identity service before the save was {_serviceBefore!.Describe}; after the save it is " +
            $"{after.Describe}; unchanged={same}. The case never starts or stops a service.");
        return same;
    }

    private bool CheckRegistryAfterRemoval()
    {
        bool refreshed = RequestMachineRefresh("write.refresh-after-removal", "after the removal");
        AppLockerRegistrySnapshot expected = ExpectedAfterRemoval();
        AppLockerRegistrySnapshot settled = refreshed
            ? WaitForRegistry(snapshot => SameDigest(snapshot, expected), RefreshSettleTimeout)
            : AppLockerSrpV2Registry.Capture();
        bool same = SameDigest(settled, expected);
        Evidence.RegistryActions.Add(
            $"after the removal: {settled.Describe}; matches the expected native state={same}");
        Record(
            "write.registry-after-removal",
            same,
            $"'{RegistryKeyPath}' after the removal and a machine policy refresh (refreshed={refreshed}) must equal the " +
            $"snapshot plus the native '{ScriptCollection}' '{CollectionValueName}' value when the policy file holds " +
            $"it. Before {_registryBefore!.Describe}; expected {expected.Describe}; now {settled.Describe} (waited up " +
            $"to {RefreshSettleSeconds} seconds); digests {(same ? "match" : "differ")}.");
        return same;
    }

    private void CloseSheet(SecpolRun run)
    {
        if (!run.WaitForDialog(SheetLabel, TimeSpan.FromMilliseconds(250)))
        {
            return;
        }

        bool closed = run.ClickDialogButton(CancelButton) && run.WaitForDialogGone(SheetLabel, DialogTimeout);
        Record(
            "app.sheet-closed",
            closed,
            closed ? "Cancel closed the AppLocker rule editor." : "The AppLocker rule editor stayed open after Cancel.");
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
            Evidence.RestoreActions.Add("No snapshot was taken, so this case read no policy file and created no rule.");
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
            (_removeConfirmed
                ? "the case confirmed the Remove command, so the restore removes only a rule that removal left behind."
                : _applyInvoked
                    ? $"the case invoked Apply but never confirmed a removal, so the restore removes the rule named " +
                        $"'{RuleName}' through the shipping editor."
                    : "the case never invoked Apply, so the restore removes a rule only if the policy still holds one " +
                        "named after this run."));
        bool removalClean = RemoveOwnRuleThroughProduct("restore");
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
        CompareServiceAfterRestore();
        ComparePolicyFolder();
    }

    private bool RemoveOwnRuleThroughProduct(string when)
    {
        PolFileContent current = PolFileReader.Read(PolPath);
        PolFileRecord[] held = current.Valid
            ? current.Records
                .Where(record => IsSrpV2Record(record) && RecordText(record).Contains(RuleName, StringComparison.Ordinal))
                .ToArray()
            : [];
        Evidence.PolFileRecords.Add($"{when}: {Describe(current)}, {held.Length} SrpV2 record(s) naming the rule");
        AppLockerRegistrySnapshot registry = AppLockerSrpV2Registry.Capture();
        bool registryHolds = registry.Readable &&
            registry.Values.Any(value => value.Text.Contains(RuleName, StringComparison.Ordinal));
        Evidence.RegistryActions.Add(
            $"{when}: {registry.Describe}; holds a value naming '{RuleName}'={registryHolds}");
        if (held.Length == 0 && !registryHolds)
        {
            Evidence.RestoreActions.Add(
                $"{when}: neither the policy file nor the registry holds a rule for '{RuleName}', so the product-side " +
                "removal is not needed.");
            return true;
        }

        SecpolRun? run = null;
        try
        {
            run = SecpolRun.OpenShipping(_shipExecutable!, _config.DataRootFor("secpol-live-save-applocker-restore"));
            bool opened = run.OpenAppLockerCollection(ScriptRulesRow);
            bool selected = opened && run.SelectPolicyRow(RuleName) && run.ClickProperties() &&
                run.WaitForDialog(SheetLabel, DialogTimeout);
            bool prompt = selected && run.ClickDialogButton(RemoveButton) &&
                run.WaitForDialogControlVisibleAndEnabled(ConfirmRemoveButton, DialogTimeout);
            bool confirmed = prompt && run.ClickDialogButton(ConfirmRemoveButton);
            bool applied = confirmed && run.WaitForAppLockerDialogStatus(AppliedStatus, ApplyTimeout);
            bool gone = applied && WaitForRuleGone(run, StatusTimeout);
            Evidence.RestoreActions.Add(
                $"{when}: page={opened}, editor={selected}, confirmation ready={prompt}, confirmed={confirmed}, " +
                $"applied={applied}, row gone={gone}; status='{run.AppLockerDialogStatus}'.");
            if (!gone)
            {
                CloseSheet(run);
            }

            return gone;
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
        if (_polBefore is null)
        {
            Record("restore.pol-records", false,
                "The machine policy file baseline was never read, so the records after the restore cannot be compared.");
            return;
        }

        PolFileContent after = PolFileReader.Read(PolPath);
        (IReadOnlyList<PolFileRecord> added, IReadOnlyList<PolFileRecord> removed) = CompareRecords(_polBefore, after);
        bool same = after.Valid && added.Count == 0 && removed.Count == 0;
        Evidence.PolFileRecords.Add("after the restore: " + Describe(after));
        Record(
            "restore.pol-records",
            same,
            $"PolFileReader on '{PolPath}' after the restore: {_polBefore.Records.Count} record(s) in the snapshot, " +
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

            Record(checkId, false, $"The '{RegistryKeyPath}' baseline was never captured, so it cannot be compared.");
            return false;
        }

        bool refreshed = RequestMachineRefresh(repair ? "restore.refresh-after-removal" : "restore.refresh", when);
        AppLockerRegistrySnapshot expected = repair ? ExpectedAfterRemoval() : _registryBefore;
        AppLockerRegistrySnapshot settled = refreshed
            ? WaitForRegistry(snapshot => SameDigest(snapshot, expected), RefreshSettleTimeout)
            : AppLockerSrpV2Registry.Capture();
        bool same = SameDigest(settled, expected);
        if (!same && repair && !_registryRepairAttempted &&
            settled.Values.Any(value => value.Text.Contains(RuleName, StringComparison.Ordinal)))
        {
            _registryRepairAttempted = true;
            Evidence.RestoreActions.Add(
                $"registry repair {when}: the key still holds a rule naming '{RuleName}', so one attributable " +
                "product-side removal is attempted.");
            bool repaired = RemoveOwnRuleThroughProduct("registry repair");
            bool repairRefreshed = RequestMachineRefresh("restore.refresh-after-repair", $"{when}, after the repair");
            expected = ExpectedAfterRemoval();
            settled = repairRefreshed
                ? WaitForRegistry(snapshot => SameDigest(snapshot, expected), RefreshSettleTimeout)
                : AppLockerSrpV2Registry.Capture();
            same = SameDigest(settled, expected);
            Evidence.RestoreActions.Add(
                $"registry repair {when}: the product-side removal reported {repaired}; the digest now " +
                $"{(same ? "matches" : "still differs from")} the expected state.");
        }

        Evidence.RegistryActions.Add($"{when}: {settled.Describe}; matches the expected state={same}");
        if (!repair)
        {
            Evidence.RegistryRestore = same
                ? $"the key equals the snapshot: {_registryBefore.Describe}"
                : $"FAILED: the key differs from the snapshot after a refresh and a {RefreshSettleSeconds} second " +
                    $"wait: before {_registryBefore.Describe}, now {settled.Describe}";
        }

        Record(
            checkId,
            same,
            repair
                ? $"'{RegistryKeyPath}' {when} must equal the snapshot plus the native '{ScriptCollection}' " +
                    $"'{CollectionValueName}' value when the policy file still holds it. Before " +
                    $"{_registryBefore.Describe}; expected {expected.Describe}; after {settled.Describe} " +
                    $"(refreshed={refreshed}, waited up to {RefreshSettleSeconds} seconds, repair " +
                    $"attempted={_registryRepairAttempted}). The case writes no registry value itself."
                : $"'{RegistryKeyPath}' {when} must equal the snapshot exactly. Before {_registryBefore.Describe}; " +
                    $"after {settled.Describe} (refreshed={refreshed}, waited up to {RefreshSettleSeconds} seconds). " +
                    "The case writes no registry value itself and repairs nothing.");
        return same;
    }

    private void CompareServiceAfterRestore()
    {
        if (_serviceBefore is null)
        {
            Record("restore.service", false,
                "The Application Identity service baseline was never captured, so it cannot be compared.");
            return;
        }

        ApplicationIdentityState after = ApplicationIdentityServiceState.Capture();
        bool same = SameServiceState(after);
        Evidence.Sandbox.Add("service after the restore: " + after.Describe);
        Record(
            "restore.service",
            same,
            $"The Application Identity service must still be {_serviceBefore.StateName}. Before " +
            $"{_serviceBefore.Describe}; after the restore {after.Describe}; unchanged={same}. The case never starts " +
            "or stops a service.");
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

    private static AppLockerRegistrySnapshot WaitForRegistry(Func<AppLockerRegistrySnapshot, bool> done, TimeSpan timeout)
    {
        AppLockerRegistrySnapshot latest = AppLockerSrpV2Registry.Capture();
        DateTime deadline = DateTime.UtcNow + timeout;
        while (!done(latest) && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(1000);
            latest = AppLockerSrpV2Registry.Capture();
        }

        return latest;
    }

    private static bool SameDigest(AppLockerRegistrySnapshot snapshot, AppLockerRegistrySnapshot expected) =>
        snapshot.Readable && string.Equals(snapshot.Digest, expected.Digest, StringComparison.Ordinal);

    /// <summary>True once the registry holds the new Script rule key with the id the policy file holds and its text.</summary>
    private bool HoldsCreatedRule(AppLockerRegistrySnapshot snapshot) =>
        snapshot.Readable && snapshot.Rules.Any(rule =>
            rule.Collection.Equals(ScriptCollection, StringComparison.OrdinalIgnoreCase) &&
            !_registryBefore!.Rules.Any(
                before => before.RelativePath.Equals(rule.RelativePath, StringComparison.OrdinalIgnoreCase)) &&
            (_createdRuleId is null || rule.RuleId.Equals(_createdRuleId, StringComparison.OrdinalIgnoreCase)) &&
            snapshot.Values.Any(value =>
                value.OwnerPath.Equals(rule.RelativePath, StringComparison.OrdinalIgnoreCase) &&
                value.Text.Contains(RuleName, StringComparison.Ordinal)));

    /// <summary>
    /// The registry state once the policy file holds only the native residue of the removal: the snapshot from before the
    /// case, plus the collection level value Windows keeps when the last rule goes, when the policy file holds that record
    /// and the case did not find it there before. The policy file is read now, because policy applies what it holds.
    /// </summary>
    private AppLockerRegistrySnapshot ExpectedAfterRemoval()
    {
        PolFileContent current = PolFileReader.Read(PolPath);
        PolFileRecord? residue = !_collectionRecordBefore && current.Valid
            ? current.Records.LastOrDefault(IsNativeAllowWindows)
            : null;
        return residue is null ? _registryBefore! : _registryBefore!.WithValue(ResidueValue(residue));
    }

    private static SrpV2Value ResidueValue(PolFileRecord record) => new(
        ScriptCollection,
        CollectionValueName,
        RegistryValueKind.DWord,
        BitConverter.ToInt32(record.Data, 0).ToString(CultureInfo.InvariantCulture),
        Convert.ToHexString(SHA256.HashData(record.Data)));

    /// <summary>Asks Windows to apply the machine's current policy through the product's refresher, and records when.</summary>
    private bool RequestMachineRefresh(string checkId, string when)
    {
        DateTimeOffset started = DateTimeOffset.UtcNow;
        try
        {
            _refresher.Refresh(GpoSide.Machine);
            Evidence.RegistryActions.Add(
                $"policy refresh {when}: machine, requested {started:O} UTC, returned {DateTimeOffset.UtcNow:O} UTC");
            Record(
                checkId,
                true,
                $"Machine policy refresh {when} requested at {started:O} UTC through the product's public refresher; it " +
                "applies only the policy the machine really holds.");
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Evidence.RegistryActions.Add(
                $"policy refresh {when}: machine, requested {started:O} UTC, failed: {error.GetType().Name}: {error.Message}");
            Record(checkId, false, $"Machine policy refresh {when} failed: {error.GetType().Name}: {error.Message}");
            return false;
        }
    }

    private bool WaitForRuleGone(SecpolRun run, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(
            () => !run.ListRows().Any(row => row.Contains(RuleName, StringComparison.Ordinal)),
            timeout);

    private bool SameServiceState(ApplicationIdentityState state) =>
        _serviceBefore is not null && state.Readable && _serviceBefore.Readable &&
        state.CurrentState == _serviceBefore.CurrentState;

    private bool IsPolicyFileChange(string difference)
    {
        string? path = ExtractQuoted(difference);
        return path is not null &&
            (path.Equals(PolRelative, StringComparison.OrdinalIgnoreCase) ||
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

    private static string Show(uint? value) =>
        value is { } number ? number.ToString(CultureInfo.InvariantCulture) : "unreadable";

    private static string Shorten(string text) => text.Length <= 200 ? text : text[..200] + "...";

    private static bool IsSrpV2Record(PolFileRecord record) =>
        record.KeyPath.Equals(RecordKeyPrefix, StringComparison.OrdinalIgnoreCase) ||
        record.KeyPath.StartsWith(RecordKeyPrefix + "\\", StringComparison.OrdinalIgnoreCase);

    private static bool IsScriptCollectionRecord(PolFileRecord record) =>
        record.KeyPath.Equals(ScriptCollectionKeyPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>The collection level record Windows writes itself: Script, AllowWindows, REG_DWORD, 4 bytes.</summary>
    private static bool IsNativeAllowWindows(PolFileRecord record) =>
        IsScriptCollectionRecord(record) &&
        record.ValueName.Equals(CollectionValueName, StringComparison.OrdinalIgnoreCase) &&
        record.DataType == RegDword &&
        record.Data.Length == 4;

    private static bool TryReadScriptRuleId(string keyPath, out string ruleId)
    {
        string prefix = RecordKeyPrefix + "\\" + ScriptCollection + "\\";
        ruleId = string.Empty;
        if (!keyPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string tail = keyPath[prefix.Length..];
        if (tail.Length == 0 || tail.Contains('\\'))
        {
            return false;
        }

        ruleId = tail;
        return Guid.TryParse(tail, out _);
    }

    private static string RecordText(PolFileRecord record) => record.DataType switch
    {
        1 or 2 or 3 or 7 => Encoding.Unicode.GetString(record.Data).TrimEnd('\0'),
        _ => string.Empty,
    };

    private bool EndInconclusive(string suffix, string reason)
    {
        Inconclusive = reason;
        E2EResults.Note(Prefix + suffix + ".inconclusive", reason);
        return false;
    }

    private void Record(string suffix, bool pass, string notes) => E2EResults.Record(Prefix + suffix, pass, notes);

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
}

/// <summary>One value below the machine AppLocker registry key, with the key path it was read from.</summary>
internal sealed record SrpV2Value(string OwnerPath, string Name, RegistryValueKind Kind, string Text, string Digest);

/// <summary>One rule key below a collection of the machine AppLocker registry key.</summary>
internal sealed record SrpV2Rule(string Collection, string RuleId, string RelativePath);

/// <summary>
/// The rule-bearing state of <c>HKLM\SOFTWARE\Policies\Microsoft\Windows\SrpV2</c>, read through the 64-bit view and
/// never written. An empty collection node holds no rule and is not a rule collection, so only rule keys and values
/// are compared.
/// </summary>
internal sealed record AppLockerRegistrySnapshot(
    bool Exists,
    IReadOnlyList<string> Collections,
    IReadOnlyList<SrpV2Rule> Rules,
    IReadOnlyList<SrpV2Value> Values,
    string? Error)
{
    internal bool Readable => Error is null;

    internal bool HoldsRuleCollection => Rules.Count > 0;

    internal string Digest => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(DigestText)));

    internal string Describe => Error is not null
        ? "unreadable: " + Error
        : $"key {(Exists ? "present" : "absent")}, {Collections.Count} collection node(s), {Rules.Count} rule(s), " +
            $"{Values.Count} value(s), digest {(Readable ? Digest[..16] : "unavailable")}";

    /// <summary>The same snapshot with one more value, as a policy refresh of one more policy file record would add.</summary>
    internal AppLockerRegistrySnapshot WithValue(SrpV2Value value) => this with
    {
        Exists = true,
        Collections = Collections.Contains(value.OwnerPath, StringComparer.OrdinalIgnoreCase)
            ? Collections
            : [.. Collections, value.OwnerPath],
        Values = [.. Values, value],
    };

    private string DigestText => string.Join(
        "\n",
        Rules.Select(rule => "rule|" + rule.RelativePath.ToLowerInvariant()).Concat(Values.Select(value =>
            string.Join(
                '|',
                "value",
                value.OwnerPath.ToLowerInvariant(),
                value.Name.ToLowerInvariant(),
                ((int)value.Kind).ToString(CultureInfo.InvariantCulture),
                value.Digest))).Order(StringComparer.Ordinal));
}

/// <summary>The test's own read of the machine AppLocker key. It calls no product code and writes nothing.</summary>
internal static class AppLockerSrpV2Registry
{
    private const string KeyPath = @"SOFTWARE\Policies\Microsoft\Windows\SrpV2";

    internal static AppLockerRegistrySnapshot Capture()
    {
        try
        {
            using RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? key = root.OpenSubKey(KeyPath, writable: false);
            if (key is null)
            {
                return new AppLockerRegistrySnapshot(false, [], [], [], null);
            }

            var collections = new List<string>();
            var rules = new List<SrpV2Rule>();
            var values = new List<SrpV2Value>();
            foreach (string collection in key.GetSubKeyNames().OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
            {
                collections.Add(collection);
                using RegistryKey? collectionKey = key.OpenSubKey(collection, writable: false);
                if (collectionKey is null)
                {
                    continue;
                }

                ReadValues(collectionKey, collection, values);
                foreach (string ruleId in collectionKey.GetSubKeyNames().OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
                {
                    using RegistryKey? ruleKey = collectionKey.OpenSubKey(ruleId, writable: false);
                    if (ruleKey is null)
                    {
                        continue;
                    }

                    string relative = collection + "\\" + ruleId;
                    rules.Add(new SrpV2Rule(collection, ruleId, relative));
                    ReadValues(ruleKey, relative, values);
                }
            }

            return new AppLockerRegistrySnapshot(true, collections, rules, values, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return new AppLockerRegistrySnapshot(false, [], [], [], $"{error.GetType().Name}: {error.Message}");
        }
    }

    private static void ReadValues(RegistryKey key, string ownerPath, List<SrpV2Value> values)
    {
        foreach (string name in key.GetValueNames().OrderBy(item => item, StringComparer.OrdinalIgnoreCase))
        {
            object? data = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            RegistryValueKind kind = key.GetValueKind(name);
            values.Add(new SrpV2Value(
                ownerPath,
                name,
                kind,
                Text(data),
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

    private static string Text(object? data) => data switch
    {
        null => string.Empty,
        string text => text,
        string[] lines => string.Join(" | ", lines),
        byte[] raw => Encoding.Unicode.GetString(raw).TrimEnd('\0'),
        _ => Convert.ToString(data, CultureInfo.InvariantCulture) ?? string.Empty,
    };
}

/// <summary>The current state of the Application Identity service, or why it could not be read.</summary>
internal sealed record ApplicationIdentityState(bool Readable, uint? CurrentState, string? Error)
{
    internal string StateName => CurrentState switch
    {
        1 => "stopped",
        2 => "start pending",
        3 => "stop pending",
        4 => "running",
        5 => "continue pending",
        6 => "pause pending",
        7 => "paused",
        _ => "unknown",
    };

    internal string Describe => Readable
        ? $"'{ApplicationIdentityServiceState.ServiceName}' is {StateName} (dwCurrentState {CurrentState})"
        : $"'{ApplicationIdentityServiceState.ServiceName}' could not be read: {Error}";
}

/// <summary>
/// The test's own read-only state of the Application Identity service through the service control manager. It asks for
/// query access only, so it can never start or stop the service a live case must leave stopped.
/// </summary>
internal static class ApplicationIdentityServiceState
{
    internal const string ServiceName = "AppIDSvc";

    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;

    internal static ApplicationIdentityState Capture()
    {
        using ServiceHandle manager = OpenSCManagerW(null, null, ScManagerConnect);
        if (manager.IsInvalid)
        {
            return new ApplicationIdentityState(
                false,
                null,
                $"OpenSCManagerW failed with {Marshal.GetLastWin32Error()}.");
        }

        using ServiceHandle service = OpenServiceW(manager, ServiceName, ServiceQueryStatus);
        if (service.IsInvalid)
        {
            return new ApplicationIdentityState(
                false,
                null,
                $"OpenServiceW('{ServiceName}') failed with {Marshal.GetLastWin32Error()}.");
        }

        return QueryServiceStatus(service, out ServiceStatus status)
            ? new ApplicationIdentityState(true, status.CurrentState, null)
            : new ApplicationIdentityState(
                false,
                null,
                $"QueryServiceStatus('{ServiceName}') failed with {Marshal.GetLastWin32Error()}.");
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern ServiceHandle OpenSCManagerW(string? machineName, string? databaseName, uint desiredAccess);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern ServiceHandle OpenServiceW(ServiceHandle manager, string serviceName, uint desiredAccess);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatus(ServiceHandle service, out ServiceStatus status);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        internal uint ServiceType;
        internal uint CurrentState;
        internal uint ControlsAccepted;
        internal uint Win32ExitCode;
        internal uint ServiceSpecificExitCode;
        internal uint CheckPoint;
        internal uint WaitHint;
    }

    private sealed class ServiceHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        private ServiceHandle()
            : base(ownsHandle: true)
        {
        }

        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }
}
