using System.Globalization;
using System.Runtime.InteropServices;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Bwc.Gpo.Store;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Bwc.E2E.Secpol;

/// <summary>
/// Elevated, effect-neutral live save and restore of two template families through the shipping BwcSecpol.exe in the
/// real local Group Policy folder: the Security Options Recovery console row, and the Basic Audit directory service
/// access row. Each case proves its precondition before any edit, verifies the write with the test's own readers, and
/// restores the folder from bytes held in memory in finally. Failure modes:
/// docs/failure-modes/secpol-live-save-template.md.
/// </summary>
[TestClass]
public sealed class SecpolLiveSaveTemplateTests
{
    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("Elevated")]
    [TestCategory("E2EOnly")]
    public void SecpolLiveSave_SecurityOptionsRecoveryConsoleTwoStepSaveAndRestore()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        RunCase(new SecurityOptionsRecoveryConsoleLiveCase(GuiGate.Config));
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("Elevated")]
    [TestCategory("E2EOnly")]
    public void SecpolLiveSave_BasicAuditDirectoryServiceAccessEffectNeutralSaveAndRestore()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        RunCase(new BasicAuditDirectoryServiceAccessLiveCase(GuiGate.Config));
    }

    private static void RunCase(TemplateLiveCase liveCase)
    {
        liveCase.Run();
        IReadOnlyList<string> failures = liveCase.FailuresSinceStart;
        Assert.AreEqual(
            0,
            failures.Count,
            $"Elevated live save ({liveCase.Slug}) failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
        if (liveCase.Inconclusive is { } reason)
        {
            Assert.Inconclusive(reason);
        }
    }
}

/// <summary>
/// The machinery both template cases share: the launch gates, the whole-folder snapshot with byte-exact restore, one INI
/// record's proof, the gpt.ini proof, the per-path restore, the run-level guard comparison, and the artifact written in
/// finally. A case supplies its own precondition, its editor steps, its record proof, and its native comparison.
/// </summary>
internal abstract class TemplateLiveCase
{
    internal const string ApplyButton = "SecpolPropertiesApply";
    internal const string CancelButton = "SecpolPropertiesCancel";
    internal const string StatusControl = "SecpolPropertyStatus";
    internal const string ConfiguredValue = "SecpolPropertyConfiguredValue";
    internal const string EffectiveValue = "SecpolPropertyEffectiveValue";
    internal const string AppliedStatus = "Applied and verified";

    private const string SecurityExtensionGuid = "{827D319E-6EAC-11D2-A4EA-00C04F79F83A}";
    private const string UnicodeSection = "Unicode";
    private const string VersionSection = "Version";
    private const string NotRunReason =
        "not-run: the case stopped before the shipping application was launched, so nothing was edited";

    private readonly int _checkStart;
    private LiveGpoTreeSnapshot? _treeBefore;
    private LiveFileSnapshot? _gptIniBefore;
    private GpoGuard.Snapshot? _gpoBefore;
    private IReadOnlyList<IniEntry> _entriesBefore = [];
    private SecpolRun? _run;
    private bool _editStarted;

    protected TemplateLiveCase(E2EConfig config, string slug, string prefix, string dataRootName)
    {
        ArgumentNullException.ThrowIfNull(config);
        Config = config;
        Slug = slug;
        Prefix = prefix;
        DataRootName = dataRootName;
        _checkStart = E2EResults.CheckCount;
        PolicyRoot = GpoGuard.RealRoot;
        TemplatePath = GpoFileNames.SecurityTemplatePath(PolicyRoot);
        GptIniPath = GpoFileNames.GptIniPath(PolicyRoot);
        TemplateRelative = Path.GetRelativePath(PolicyRoot, TemplatePath);
        GptIniRelative = Path.GetRelativePath(PolicyRoot, GptIniPath);
        Evidence = new LiveCaseEvidence(slug, config.RunId, DateTimeOffset.UtcNow);
    }

    protected E2EConfig Config { get; }

    protected string DataRootName { get; }

    protected string PolicyRoot { get; }

    internal string Slug { get; }

    internal string Prefix { get; }

    internal string TemplatePath { get; }

    internal string GptIniPath { get; }

    internal string TemplateRelative { get; }

    internal string GptIniRelative { get; }

    internal LiveCaseEvidence Evidence { get; }

    /// <summary>The template's entries as the snapshotting reader saw them, before the save.</summary>
    protected IReadOnlyList<IniEntry> TemplateEntriesBefore => _entriesBefore;

    /// <summary>The whole policy folder as it was before the case changed anything.</summary>
    protected LiveGpoTreeSnapshot TreeBefore => _treeBefore!;

    internal string? Inconclusive { get; private set; }

    internal IReadOnlyList<string> FailuresSinceStart => E2EResults.FailedChecksSince(_checkStart);

    /// <summary>What the restore starts with, so the artifact says whether the case includes a product-side removal.</summary>
    protected abstract string RestoreIntroduction { get; }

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

    protected static string Display(bool value) => value ? "True" : "False";

    protected static IniEntry? FindEntry(IReadOnlyList<IniEntry> entries, string section, string key) =>
        entries.LastOrDefault(entry =>
            entry.Section.Equals(section, StringComparison.OrdinalIgnoreCase) &&
            entry.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    protected static string Show(uint? value) =>
        value is { } number ? number.ToString(CultureInfo.InvariantCulture) : "unreadable";

    protected void Record(string suffix, bool pass, string notes) => E2EResults.Record(Prefix + suffix, pass, notes);

    /// <summary>Ends the case Inconclusive before any edit, with the reason recorded as a note, never a failed check.</summary>
    protected void Stop(string suffix, string reason)
    {
        Inconclusive = reason;
        E2EResults.Note(Prefix + suffix + ".inconclusive", reason);
    }

    protected SecpolRun OpenApplication(string shipExecutable)
    {
        _editStarted = true;
        _run = SecpolRun.OpenShipping(shipExecutable, Config.DataRootFor(DataRootName));
        return _run;
    }

    protected void CloseSheet(SecpolRun run)
    {
        if (!run.WaitForDialog(StatusControl, TimeSpan.FromMilliseconds(150)))
        {
            return;
        }

        bool closed = run.ClickDialogButton(CancelButton) && run.WaitForDialogGone(StatusControl, TimeSpan.FromSeconds(8));
        Record("app.sheet-cancelled", closed,
            closed ? "Cancel closed the properties sheet." : "The properties sheet stayed open after Cancel.");
    }

    /// <summary>The entries of the template as the given tree holds it, read by the test's own INI reader.</summary>
    protected IReadOnlyList<IniEntry> EntriesOf(LiveGpoTreeSnapshot tree)
    {
        LiveGpoFile? template = tree.Find(TemplateRelative);
        return template is null ? [] : LiveSaveFiles.IniEntries(LiveSaveFiles.Text(template.Bytes));
    }

    /// <summary>
    /// Proves one save wrote exactly one new record: the expected entry and nothing else, no removed record, and every
    /// line the file held before the save still present. A created file may also gain its Unicode and Version preamble.
    /// </summary>
    protected void VerifyExactEntry(LiveGpoTreeSnapshot after, IniEntry expected, string checkId)
    {
        bool templateExistedBefore = TreeBefore.Find(TemplateRelative) is not null;
        IReadOnlyList<IniEntry> entriesAfter = EntriesOf(after);
        IniEntry[] added = entriesAfter.Except(_entriesBefore).ToArray();
        IniEntry[] removed = _entriesBefore.Except(entriesAfter).ToArray();
        IniEntry[] unexpected = added
            .Where(entry => !entry.Equals(expected) &&
                (templateExistedBefore || entry.Section is not (UnicodeSection or VersionSection)))
            .ToArray();
        string lineProblems = ChangedLines(after);
        foreach (IniEntry entry in added)
        {
            Evidence.GpoTreeActions.Add($"write added: [{entry.Section}] {entry.Key} = {entry.Value}");
        }

        foreach (IniEntry entry in removed)
        {
            Evidence.GpoTreeActions.Add($"write removed: [{entry.Section}] {entry.Key} = {entry.Value}");
        }

        if (lineProblems.Length > 0)
        {
            Evidence.GpoTreeActions.Add($"write changed lines: {lineProblems}");
        }

        bool exact = after.Find(TemplateRelative) is not null && added.Contains(expected) &&
            unexpected.Length == 0 && removed.Length == 0 && lineProblems.Length == 0;
        Record(checkId, exact,
            $"Expected one new [{expected.Section}] {expected.Key} = {expected.Value}; added={added.Length}, " +
            $"removed={removed.Length}, unexpected added={unexpected.Length}, entries before={_entriesBefore.Count}, " +
            $"entries after={entriesAfter.Count}, file present={after.Find(TemplateRelative) is not null}; " +
            $"changed lines " + (lineProblems.Length == 0 ? "none." : $"'{lineProblems}'."));
    }

    /// <summary>Proves exactly the template and gpt.ini changed, plus the folders the save had to create.</summary>
    protected void VerifyTreeDifferences(LiveGpoTreeSnapshot after, string checkId)
    {
        IReadOnlyList<string> differences = TreeBefore.CompareWith(after);
        Evidence.GpoDifferences.AddRange(differences);
        IReadOnlyList<string> allowedFolders = ParentFolders(TemplateRelative);
        var problems = new List<string>();
        foreach (string line in differences)
        {
            (string kind, string path) = SplitDifference(line);
            bool allowed = kind switch
            {
                "changed" => IsExpectedFile(path),
                "added" => IsExpectedFile(path),
                "folder added" => allowedFolders.Contains(path, StringComparer.OrdinalIgnoreCase),
                _ => false,
            };
            if (!allowed)
            {
                problems.Add(line);
            }
        }

        Record(checkId, problems.Count == 0,
            $"Expected changes only to '{TemplateRelative}' and '{GptIniRelative}' plus the folders the save creates; " +
            $"{differences.Count} difference(s), {problems.Count} unexpected: {string.Join("; ", differences.Take(20))}.");
    }

    /// <summary>Proves gpt.ini's version increased and names the security client-side extension.</summary>
    protected void VerifyGptIni(LiveGpoTreeSnapshot after, uint? mustExceed, string checkId)
    {
        LiveGpoFile? gptIni = after.Find(GptIniRelative);
        uint? before = LiveSaveFiles.GptVersion(LiveSaveFiles.Text(_gptIniBefore!.Bytes));
        string afterText = gptIni is null ? string.Empty : LiveSaveFiles.Text(gptIni.Bytes);
        uint? now = LiveSaveFiles.GptVersion(afterText);
        bool extension = LiveSaveFiles.GeneralValue(afterText, "gPCMachineExtensionNames")
            .Contains(SecurityExtensionGuid, StringComparison.OrdinalIgnoreCase);
        bool floor = before is { } low && now is { } high && high > low &&
            (mustExceed is not { } minimum || high > minimum);
        Evidence.GpoTreeActions.Add(
            $"gpt.ini: Version {Show(before)} -> {Show(now)}; security extension present={extension}");
        Record(checkId, floor && extension,
            $"gpt.ini Version {Show(before)} -> {Show(now)} (must increase numerically" +
            (mustExceed is { } shown ? $", above {shown}" : string.Empty) +
            $"); machine extension names contain {SecurityExtensionGuid}={extension}.");
    }

    protected uint? GptVersionOf(LiveGpoTreeSnapshot tree)
    {
        LiveGpoFile? gptIni = tree.Find(GptIniRelative);
        return gptIni is null ? null : LiveSaveFiles.GptVersion(LiveSaveFiles.Text(gptIni.Bytes));
    }

    /// <summary>The case's own steps, run only after every gate passed and the snapshot is complete.</summary>
    protected abstract void ExecuteCase(string shipExecutable);

    /// <summary>The native state the family maps to, compared after the restore with the bounded wait.</summary>
    protected abstract void CompareNativeAfterRestore();

    /// <summary>The lines of the template before the save that the template after the save no longer holds unchanged.</summary>
    private string ChangedLines(LiveGpoTreeSnapshot after)
    {
        LiveGpoFile? before = TreeBefore.Find(TemplateRelative);
        LiveGpoFile? now = after.Find(TemplateRelative);
        return before is null || now is null
            ? string.Empty
            : ChangedLines(LiveSaveFiles.Text(before.Bytes), LiveSaveFiles.Text(now.Bytes));
    }

    private static string ChangedLines(string beforeText, string afterText)
    {
        Dictionary<string, int> after = CountLines(afterText);
        var problems = new List<string>();
        foreach ((string line, int count) in CountLines(beforeText))
        {
            int kept = after.TryGetValue(line, out int value) ? value : 0;
            if (kept < count)
            {
                problems.Add($"{count - kept} occurrence(s) of '{line}'");
            }
        }

        return string.Join(", ", problems);
    }

    private static Dictionary<string, int> CountLines(string text)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Trim().Length == 0)
            {
                continue;
            }

            counts[line] = counts.TryGetValue(line, out int existing) ? existing + 1 : 1;
        }

        return counts;
    }

    private bool IsExpectedFile(string path) =>
        path.Equals(TemplateRelative, StringComparison.OrdinalIgnoreCase) ||
        path.Equals(GptIniRelative, StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<string> ParentFolders(string relativePath)
    {
        var folders = new List<string>();
        string[] parts = relativePath.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        for (int index = 1; index < parts.Length; index++)
        {
            folders.Add(string.Join(Path.DirectorySeparatorChar, parts[..index]));
        }

        return folders;
    }

    private static (string Kind, string Path) SplitDifference(string line)
    {
        int colon = line.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
        {
            return (line, string.Empty);
        }

        string kind = line[..colon].Trim();
        int quote = line.IndexOf('\'', colon);
        if (quote < 0)
        {
            return (kind, string.Empty);
        }

        int end = line.IndexOf('\'', quote + 1);
        return (kind, end < 0 ? string.Empty : line[(quote + 1)..end]);
    }

    private void Execute()
    {
        LiveCaseGateResult gates = LiveCaseGates.Record(Config, Prefix);
        Evidence.Gates.AddRange(gates.Lines);
        if (!gates.Ready)
        {
            Inconclusive = gates.Inconclusive;
            return;
        }

        if (!TakeSnapshot())
        {
            return;
        }

        ExecuteCase(gates.ShipExecutable);
    }

    private bool TakeSnapshot()
    {
        _treeBefore = LiveGpoTreeSnapshot.Capture(PolicyRoot);
        _gptIniBefore = LiveSaveFiles.Capture(GptIniPath);
        _gpoBefore = SecpolElevatedReadOnlyTests.TryCaptureGpo(out string? gpoError);
        bool guardComplete = _gpoBefore is not null && SecpolElevatedReadOnlyTests.IsCompleteSnapshot(_gpoBefore);
        bool treeComplete = _treeBefore.Complete && _treeBefore.Exists;
        bool gptIniPresent = _treeBefore.Find(GptIniRelative) is not null;
        Evidence.GpoTreeActions.Add($"snapshot: {_treeBefore.Describe}; complete={_treeBefore.Complete}");
        Evidence.GpoTreeActions.Add($"gpt.ini before: {LiveSaveFiles.Describe(_gptIniBefore)}");

        string detail =
            $"Policy folder {_treeBefore.Describe}; complete={_treeBefore.Complete}; gpt.ini present={gptIniPresent}; " +
            $"run-level baseline " +
            (guardComplete ? $"digest {_gpoBefore!.Digest}." : $"incomplete: {gpoError ?? "unreadable entries"}.");
        if (!treeComplete || !gptIniPresent)
        {
            Evidence.Problems.AddRange(_treeBefore.Problems);
            Stop("snapshot",
                "The policy folder snapshot is incomplete or holds no gpt.ini, so the save cannot be proven and no edit " +
                $"was attempted. {detail}");
            return false;
        }

        if (!guardComplete)
        {
            Stop("snapshot",
                "The run-level policy folder baseline is incomplete, so the tree comparison after restore cannot be " +
                $"proven and no edit was attempted. {detail}");
            return false;
        }

        LiveGpoFile? template = _treeBefore.Find(TemplateRelative);
        _entriesBefore = template is null ? [] : LiveSaveFiles.IniEntries(LiveSaveFiles.Text(template.Bytes));
        Record("snapshot", true, detail);
        return true;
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
            Evidence.RestoreActions.Add("No snapshot was taken, so this case read no policy file and changed nothing.");
            Evidence.RestoreResult = "not-run: no snapshot was taken";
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

        Evidence.RestoreActions.Add(RestoreIntroduction);
        IReadOnlyList<string> actions = _treeBefore.Restore();
        Evidence.GpoTreeActions.AddRange(actions);
        Evidence.RestoreActions.AddRange(actions);
        bool actionsClean = actions.All(action =>
            !action.Contains("FAILED", StringComparison.Ordinal) &&
            !action.Contains("left in place", StringComparison.Ordinal));
        Record("restore.actions", actionsClean,
            actionsClean
                ? $"Every restore action completed: {string.Join("; ", actions)}"
                : string.Join("; ", actions));

        bool matches = _treeBefore.MatchesSnapshot(out string matchesDetail);
        Evidence.RestoreResult = matches ? matchesDetail : "FAILED: " + matchesDetail;
        Record("restore.bytes", matches, $"Independent reread of '{PolicyRoot}' after the restore. {matchesDetail}");

        ComparePolicyFolder();
        CompareNativeAfterRestore();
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
        Evidence.GpoTreeActions.Add(
            $"policy folder: before {_gpoBefore.Digest}, after {after?.Digest ?? "unavailable"}");
        Evidence.GpoDifferences.AddRange(differences);
        Record("gpo-tree", after is not null && differences.Count == 0,
            differences.Count == 0
                ? $"The real policy folder is unchanged after the restore: digest {_gpoBefore.Digest}."
                : $"The real policy folder differs after the restore: {string.Join("; ", differences.Take(20))}.");
    }

    private void WriteArtifact()
    {
        string? path = Evidence.Write(Config);
        if (path is null)
        {
            Record("artifact", false,
                $"The evidence artifact was not written. Problems=[{string.Join("; ", Evidence.Problems)}].");
            return;
        }

        Record("artifact", true, $"Wrote the live-case evidence to '{path}'.");
    }
}

/// <summary>
/// The Security Options live case. The sheet cannot save a draft equal to the effective value in one step, so the case
/// saves the opposite value, proves that record, then saves the original value and proves that one, which leaves the
/// final override equal to the value the machine already carried. The Recovery Console does not exist on Windows 11, so
/// the record is vestigial and a refresh writes the same value back. Failure modes:
/// docs/failure-modes/secpol-live-save-template.md, cases 5 to 13 and 18.
/// </summary>
internal sealed class SecurityOptionsRecoveryConsoleLiveCase : TemplateLiveCase
{
    internal const string RowCaption =
        "Recovery console: Allow floppy copy and access to all drives and all folders";

    private const string NativeKey =
        @"MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Setup\RecoveryConsole\SetCommand";
    private const string RegistryKeyPath =
        @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Setup\RecoveryConsole";
    private const string RegistryValueName = "SetCommand";
    private const string BooleanValue = "SecpolPropertyBooleanValue";
    private const string RegistryValuesSection = "Registry Values";
    private const int NativeSettleSeconds = 30;

    private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan StatusTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan NativeSettleTimeout = TimeSpan.FromSeconds(NativeSettleSeconds);

    private readonly LiveRegistryState _registry;

    internal SecurityOptionsRecoveryConsoleLiveCase(E2EConfig config)
        : base(config, "security-options-recovery-console", "secpol.live-save.security-options.",
            "secpol-live-save-security-options")
    {
        _registry = LiveRegistryState.ForValue(RegistryHive.LocalMachine, RegistryKeyPath, RegistryValueName);
    }

    private LiveRegistrySnapshot? RegistryBefore { get; set; }

    private bool Original { get; set; }

    private bool Saved { get; set; }

    protected override string RestoreIntroduction =>
        "product-side removal: this case ends with an override equal to the original value, so it writes no removal " +
        "and the restore starts with the byte restore.";

    protected override void ExecuteCase(string shipExecutable)
    {
        if (!CheckNativeValue())
        {
            return;
        }

        if (!CheckNoLocalOverride())
        {
            return;
        }

        SecpolRun run = OpenApplication(shipExecutable);
        bool page = run.OpenSecurityOptions();
        bool selected = page && run.SelectPolicyRow(RowCaption);
        bool sheet = selected && run.ClickProperties() && run.WaitForDialog(BooleanValue, DialogTimeout);
        Record("app.sheet-open", sheet,
            $"Security Options page opened={page}; row '{RowCaption}' selected={selected}; Boolean editor " +
            $"opened={sheet}; status='{run.DialogStatus}'.");
        if (!sheet)
        {
            Evidence.Problems.Add($"The Security Options properties sheet did not open for '{RowCaption}'.");
            return;
        }

        bool editable = run.DialogControlEnabled(BooleanValue);
        bool initial = run.DialogToggleValue(BooleanValue);
        string draftDetail =
            $"The Boolean editor is enabled={editable} and starts checked={initial}; the value read from " +
            $"'{_registry.DisplayPath}' is {Original}.";
        if (!editable || initial != Original)
        {
            Evidence.Problems.Add(draftDetail);
            CloseSheet(run);
            Stop("app.draft",
                "The sheet's Boolean draft does not start at the effective value, so an opposite first step cannot be " +
                $"proven effect neutral and no edit was attempted. {draftDetail}");
            return;
        }

        Record("app.draft-matches-effective", true, draftDetail);

        bool first = !Original;
        if (!SaveStep(run, first, "app.first-save", out LiveGpoTreeSnapshot afterFirst))
        {
            return;
        }

        Saved = true;
        uint? versionAfterFirst = GptVersionOf(afterFirst);
        ObserveRegistry("after the first save");
        VerifyExactEntry(afterFirst, new IniEntry(RegistryValuesSection, NativeKey, DwordText(first)),
            "write.first-save-entry");
        VerifyTreeDifferences(afterFirst, "write.first-save-tree");
        VerifyGptIni(afterFirst, mustExceed: null, "write.first-save-gpt-ini");

        if (!SaveStep(run, Original, "app.second-save", out LiveGpoTreeSnapshot afterSecond))
        {
            return;
        }

        ObserveRegistry("after the second save");
        VerifyExactEntry(afterSecond, new IniEntry(RegistryValuesSection, NativeKey, DwordText(Original)),
            "write.exact-entry");
        VerifyTreeDifferences(afterSecond, "write.tree");
        VerifyGptIni(afterSecond, versionAfterFirst, "write.gpt-ini");

        bool closed = run.ClickDialogButton(CancelButton) && run.WaitForDialogGone(StatusControl, DialogTimeout);
        Record("app.sheet-closed", closed,
            closed ? "Cancel closed the properties sheet after the second apply." :
                "The properties sheet stayed open after Cancel.");
    }

    protected override void CompareNativeAfterRestore()
    {
        if (RegistryBefore is not { Readable: true, KeyPresent: true })
        {
            Evidence.RegistryActions.Add(
                "native compare: no readable snapshot of a present key was taken, so there is nothing to compare.");
            Evidence.RegistryRestore = "not-run: no readable snapshot";
            Record("restore.native", false,
                "The registry baseline was never read as a present key, so the value after the restore cannot be compared.");
            return;
        }

        LiveRegistrySnapshot settled = WaitForRegistry(RegistryBefore, NativeSettleTimeout);
        if (!Saved)
        {
            Evidence.RegistryActions.Add(
                $"snapshot: {RegistryBefore.Describe}, data '{RegistryBefore.Value.Display}'");
            Evidence.RegistryActions.Add($"after the restore: {settled.Describe}, data '{settled.Value.Display}'");
            Evidence.RegistryRestore = "not-run: this case saved nothing, so no repair was attempted";
            Record("restore.native", settled.SameAs(RegistryBefore),
                "This case saved nothing, so the value must equal the snapshot; no repair was attempted. " +
                $"Snapshot {RegistryBefore.Describe} data '{RegistryBefore.Value.Display}'; now {settled.Describe} " +
                $"data '{settled.Value.Display}'.");
            return;
        }

        AttributeNativeEdit();
        IReadOnlyList<string> actions = _registry.Restore();
        Evidence.RegistryActions.AddRange(actions);
        Evidence.RegistryRestore = _registry.RestoreDetail;
        if (settled.SameAs(RegistryBefore))
        {
            Record("restore.native", true,
                $"The registry value after the restore equals the snapshot: {settled.Describe}, data " +
                $"'{settled.Value.Display}'. Repair detail: {_registry.RestoreDetail}.");
            return;
        }

        LiveRegistrySnapshot repaired = WaitForRegistry(RegistryBefore, TimeSpan.FromSeconds(5));
        bool same = repaired.SameAs(RegistryBefore);
        string attribution = same
            ? $"The difference was attributed to this case's own edit and repaired from the snapshot. {_registry.RestoreDetail}."
            : $"Before={RegistryBefore.Describe} data '{RegistryBefore.Value.Display}'; now={repaired.Describe} data " +
                $"'{repaired.Value.Display}'. Repair detail: {_registry.RestoreDetail}.";
        Evidence.RestoreActions.Add($"native repair: {attribution}");
        Record("restore.native", same,
            $"The registry value still differed after a {NativeSettleSeconds} second wait, so one attributable repair " +
            $"was attempted. {attribution}");
    }

    private static string DwordText(bool value) => "4," + (value ? "1" : "0");

    private bool CheckNativeValue()
    {
        LiveRegistrySnapshot before = _registry.TakeSnapshot();
        RegistryBefore = before;
        if (!before.Readable)
        {
            Stop("precondition.native-value",
                $"The registry value at '{_registry.DisplayPath}' could not be read, so the effective value is " +
                $"unknown and no edit was attempted. {before.Describe}");
            return false;
        }

        if (!before.KeyPresent)
        {
            Stop("precondition.native-value",
                $"The key '{RegistryKeyPath}' does not exist, so a value a refresh leaves behind could not be removed " +
                "and no edit was attempted.");
            return false;
        }

        if (before.Value.Present)
        {
            bool dword = before.Value.Kind == RegistryValueKind.DWord &&
                Convert.ToInt64(before.Value.Data, CultureInfo.InvariantCulture) is 0 or 1;
            if (!dword)
            {
                Stop("precondition.native-value",
                    $"The registry value is {before.Value.Describe} and cannot be decoded as a Boolean, so the draft " +
                    "the sheet will start from cannot be predicted and no edit was attempted.");
                return false;
            }

            Original = Convert.ToInt64(before.Value.Data, CultureInfo.InvariantCulture) == 1;
        }

        Record("precondition.native-value", true,
            $"'{_registry.DisplayPath}' holds {before.Describe}, data '{before.Value.Display}'; the Boolean draft the " +
            $"sheet starts from is {Original}.");
        return true;
    }

    private bool CheckNoLocalOverride()
    {
        IniEntry? existing = FindEntry(TemplateEntriesBefore, RegistryValuesSection, NativeKey);
        string detail = existing is null
            ? $"'{TemplateRelative}' holds {TemplateEntriesBefore.Count} entries and no [{RegistryValuesSection}] " +
                $"{NativeKey} key."
            : $"[{RegistryValuesSection}] {NativeKey} = {existing.Value}.";
        if (existing is not null)
        {
            Stop("precondition.no-override",
                $"{NativeKey} is already configured in the local security template as '{existing.Value}', so this case " +
                "would replace a user value and no edit was attempted.");
            return false;
        }

        Record("precondition.no-override", true, detail);
        return true;
    }

    private bool SaveStep(SecpolRun run, bool target, string checkId, out LiveGpoTreeSnapshot after)
    {
        after = TreeBefore;
        bool staged = run.SetDialogToggle(BooleanValue, target);
        Record(checkId + "-staged", staged,
            $"The Boolean editor was set to checked={target}; status='{run.DialogStatus}'.");
        if (!staged)
        {
            Evidence.Problems.Add($"The Boolean editor refused checked={target}; status='{run.DialogStatus}'.");
            CloseSheet(run);
            return false;
        }

        bool enabled = run.DialogButtonEnabled(ApplyButton);
        Record(checkId + "-apply-enabled", enabled,
            $"Apply enabled after checked={target} was staged={enabled}; status='{run.DialogStatus}'.");
        if (!enabled)
        {
            Evidence.Problems.Add(
                $"Apply stayed disabled for checked={target}, so nothing was written; status='{run.DialogStatus}'.");
            CloseSheet(run);
            return false;
        }

        bool clicked = run.ClickDialogButton(ApplyButton);
        bool readBack = clicked && ControlTestSupport.WaitUntil(
            () => string.Equals(run.DialogValue(ConfiguredValue), Display(target), StringComparison.OrdinalIgnoreCase),
            StatusTimeout);
        bool statusOk = ControlTestSupport.WaitUntil(
            () => run.DialogStatus.Contains(AppliedStatus, StringComparison.OrdinalIgnoreCase),
            StatusTimeout);
        string status = run.DialogStatus;
        bool applied = readBack && statusOk;
        Record(checkId + "-applied", applied,
            $"Apply invoked={clicked}; configured value read back as '{run.DialogValue(ConfiguredValue)}' (expected " +
            $"'{Display(target)}'); status='{status}'.");
        if (!applied)
        {
            Evidence.Problems.Add(
                $"The save of checked={target} did not report '{AppliedStatus}' with the value read back; " +
                $"status='{status}'.");
            CloseSheet(run);
            return false;
        }

        after = LiveGpoTreeSnapshot.Capture(PolicyRoot);
        Evidence.GpoTreeActions.Add($"{checkId}: {after.Describe}");
        return true;
    }

    /// <summary>Reads the value again for the artifact. A move is a note, because a refresh may apply the override.</summary>
    private void ObserveRegistry(string when)
    {
        LiveRegistrySnapshot now = _registry.Capture();
        Evidence.RegistryActions.Add($"{when}: {now.Describe}, data '{now.Value.Display}'");
        if (RegistryBefore is not null && !now.SameAs(RegistryBefore))
        {
            E2EResults.Note(Prefix + "native.moved",
                $"The registry value differs from the snapshot {when}: before {RegistryBefore.Describe} data " +
                $"'{RegistryBefore.Value.Display}'; now {now.Describe} data '{now.Value.Display}'. A background refresh " +
                "can apply the override the save wrote; the restore compares the final state and repairs only a value " +
                "this case can attribute.");
        }
    }

    /// <summary>
    /// Records the one native difference this case is willing to attribute, so the repair can write the snapshot back:
    /// a DWORD of 0 or 1 where the snapshot had none, or the other Boolean value. Anything else is left unattributed.
    /// </summary>
    private void AttributeNativeEdit()
    {
        LiveRegistrySnapshot now = _registry.Capture();
        if (RegistryBefore is null || now.SameAs(RegistryBefore) || !now.Readable || !now.Value.Present)
        {
            return;
        }

        bool dword = now.Value.Kind == RegistryValueKind.DWord &&
            Convert.ToInt64(now.Value.Data, CultureInfo.InvariantCulture) is 0 or 1;
        bool explainable = !RegistryBefore.Value.Present ||
            (RegistryBefore.Value.Kind == RegistryValueKind.DWord &&
                Convert.ToInt64(RegistryBefore.Value.Data, CultureInfo.InvariantCulture) is 0 or 1);
        if (!dword || !explainable)
        {
            Evidence.RegistryActions.Add(
                $"attribution: '{_registry.DisplayPath}' differs and is not a Boolean this case wrote, so it is left in place");
            return;
        }

        Evidence.RegistryActions.Add("attribution: " + _registry.RecordEdit(now.Value.Kind, now.Value.Data!));
    }

    private LiveRegistrySnapshot WaitForRegistry(LiveRegistrySnapshot expected, TimeSpan timeout)
    {
        LiveRegistrySnapshot latest = _registry.Capture();
        DateTime deadline = DateTime.UtcNow + timeout;
        while (!latest.SameAs(expected) && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(500);
            latest = _registry.Capture();
        }

        return latest;
    }
}

/// <summary>
/// The Basic Audit live case. The legacy setting applies to the whole DS Access category, so the case requires all four
/// DS Access subcategories to report the same flags and saves an override equal to them, which makes a refresh of
/// `[Event Audit]` write the audit policy the subcategories already hold. Failure modes:
/// docs/failure-modes/secpol-live-save-template.md, cases 6, 14 to 16 and 24 to 27.
/// </summary>
internal sealed class BasicAuditDirectoryServiceAccessLiveCase : TemplateLiveCase
{
    private const string RowCaption = "Audit directory service access";
    private const string EnumValue = "SecpolPropertyEnumValue";
    private const string EventAuditSection = "Event Audit";
    private const string TemplateKey = "AuditDSAccess";
    private const int NativeSettleSeconds = 30;

    private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan StatusTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan NativeSettleTimeout = TimeSpan.FromSeconds(NativeSettleSeconds);

    private static readonly string[] LegacyCaptions = ["No auditing", "Success", "Failure", "Both"];

    private LiveFileSnapshot? _auditCsvBefore;
    private uint _flagsBefore;
    private string _choiceBefore = "none";
    private string _caption = "No auditing";
    private bool _flagsKnown;

    internal BasicAuditDirectoryServiceAccessLiveCase(E2EConfig config)
        : base(config, "basic-audit-directory-service-access", "secpol.live-save.basic-audit.",
            "secpol-live-save-basic-audit")
    {
        AuditCsvPath = GpoFileNames.AdvancedAuditPolicyPath(PolicyRoot);
    }

    internal string AuditCsvPath { get; }

    protected override string RestoreIntroduction =>
        "product-side removal: this case writes one override and no removal, so the restore starts with the byte " +
        "restore.";

    protected override void ExecuteCase(string shipExecutable)
    {
        _auditCsvBefore = LiveSaveFiles.Capture(AuditCsvPath);
        Evidence.GpoTreeActions.Add($"audit.csv before: {LiveSaveFiles.Describe(_auditCsvBefore)}");
        if (!CheckSubcategories())
        {
            return;
        }

        if (!CheckNoLocalOverride())
        {
            return;
        }

        SecpolRun run = OpenApplication(shipExecutable);
        bool page = run.OpenBasicAudit();

        // The rows come from the live audit query and fill in after the page title changes, so wait for the row
        // first and then retry the exact-name selection, as the other live cases do.
        bool listed = page && run.WaitForRowsContaining(RowCaption, StatusTimeout);
        bool selected = listed && ControlTestSupport.WaitUntil(() => run.SelectPolicyRow(RowCaption), DialogTimeout);
        bool sheet = selected && run.ClickProperties() && run.WaitForDialog(EnumValue, DialogTimeout);
        Record("app.sheet-open", sheet,
            $"Audit Policy page opened={page}; row '{RowCaption}' listed={listed}, selected={selected}; the audit " +
            $"editor opened={sheet}; status='{run.DialogStatus}'.");
        if (!sheet)
        {
            Evidence.Problems.Add($"The Audit Policy properties sheet did not open for '{RowCaption}'.");
            return;
        }

        string effectiveText = run.DialogValue(EffectiveValue);
        string selectedText = run.DialogSelectedItem(EnumValue);
        string draftDetail =
            $"The effective value reads '{effectiveText}' and the editor shows '{selectedText}'; the four DS Access " +
            $"subcategories report {_flagsBefore.ToString(CultureInfo.InvariantCulture)}, which is '{_caption}'.";
        bool draftMatches = string.Equals(effectiveText, _caption, StringComparison.Ordinal) &&
            string.Equals(selectedText, _caption, StringComparison.Ordinal);
        if (!draftMatches)
        {
            Evidence.Problems.Add(draftDetail);
            CloseSheet(run);
            Stop("app.draft",
                "The sheet's audit draft does not start at the flags the four DS Access subcategories report, so an " +
                $"override equal to them cannot be proven effect neutral and no edit was attempted. {draftDetail}");
            return;
        }

        Record("app.draft-matches-effective", true, draftDetail);
        bool staged = StageEffectNeutralValue(run, out string stageDetail);
        Record("app.staged", staged, stageDetail);
        if (!staged)
        {
            Evidence.Problems.Add($"The audit editor refused '{_caption}'; status='{run.DialogStatus}'.");
            CloseSheet(run);
            return;
        }

        bool enabled = run.DialogButtonEnabled(ApplyButton);
        Record("app.apply-enabled", enabled,
            $"Apply enabled after '{_caption}' was staged={enabled}; status='{run.DialogStatus}'.");
        if (!enabled)
        {
            Evidence.Problems.Add(
                $"Apply stayed disabled for '{_caption}', so nothing was written; status='{run.DialogStatus}'.");
            CloseSheet(run);
            return;
        }

        bool clicked = run.ClickDialogButton(ApplyButton);
        bool readBack = clicked && ControlTestSupport.WaitUntil(
            () => string.Equals(run.DialogValue(ConfiguredValue), _caption, StringComparison.OrdinalIgnoreCase),
            StatusTimeout);
        bool statusOk = ControlTestSupport.WaitUntil(
            () => run.DialogStatus.Contains(AppliedStatus, StringComparison.OrdinalIgnoreCase),
            StatusTimeout);
        string status = run.DialogStatus;
        bool applied = readBack && statusOk;
        Record("app.applied", applied,
            $"Apply invoked={clicked}; configured value read back as '{run.DialogValue(ConfiguredValue)}' (expected " +
            $"'{_caption}'); status='{status}'.");
        bool closed = run.ClickDialogButton(CancelButton) && run.WaitForDialogGone(StatusControl, DialogTimeout);
        Record("app.sheet-closed", closed,
            closed ? "Cancel closed the properties sheet after the apply." : "The properties sheet stayed open after Cancel.");
        if (!applied)
        {
            Evidence.Problems.Add($"The save of '{_caption}' did not report '{AppliedStatus}'; status='{status}'.");
            return;
        }

        LiveGpoTreeSnapshot after = LiveGpoTreeSnapshot.Capture(PolicyRoot);
        Evidence.GpoTreeActions.Add($"save: {after.Describe}");
        VerifyExactEntry(after,
            new IniEntry(EventAuditSection, TemplateKey, TemplateValue(_choiceBefore).ToString(CultureInfo.InvariantCulture)),
            "write.exact-entry");
        VerifyTreeDifferences(after, "write.tree");
        VerifyGptIni(after, mustExceed: null, "write.gpt-ini");
        VerifyAuditCsv();
        VerifySubcategoriesAfterSave();
    }

    protected override void CompareNativeAfterRestore()
    {
        if (!_flagsKnown)
        {
            Record("restore.native", false,
                "The DS Access audit flag baseline was never read, so the flags after the restore cannot be compared.");
            return;
        }

        DsAccessRead restored = WaitForSubcategories(_flagsBefore, NativeSettleTimeout);
        Evidence.GpoTreeActions.Add($"audit after restore: {restored.Describe}");
        if (restored.Uniform(_flagsBefore))
        {
            Record("restore.native", true,
                $"Every DS Access subcategory reads {_flagsBefore.ToString(CultureInfo.InvariantCulture)} again: " +
                $"{restored.Describe}.");
            return;
        }

        const string Attribution =
            "No difference is attributable to this case's own edit, because the override carried exactly the flags " +
            "the query already reported, so AuditSetSystemPolicy was not called again.";
        Evidence.RestoreActions.Add($"native attribution: {Attribution}");
        Record("restore.native", false,
            $"The four DS Access subcategories still differ after a {NativeSettleSeconds} second wait; " +
            $"before={_flagsBefore.ToString(CultureInfo.InvariantCulture)}, now={restored.Describe}. {Attribution}");
    }

    private static string Caption(string choice) => choice switch
    {
        "none" => "No auditing",
        "success" => "Success",
        "failure" => "Failure",
        _ => "Both",
    };

    /// <summary>
    /// Stages the effect-neutral value. The shared sheet enables Apply only when the draft changes, and this draft starts
    /// at the value under test, so one other allowed value is selected first and the value under test is staged again.
    /// The value that is applied is the value under test; the intermediate selection writes nothing.
    /// </summary>
    private bool StageEffectNeutralValue(SecpolRun run, out string detail)
    {
        string detour = LegacyCaptions.First(caption => !caption.Equals(_caption, StringComparison.Ordinal));
        bool detourStaged = run.SetDialogEnum(EnumValue, detour);
        bool staged = detourStaged && run.SetDialogEnum(EnumValue, _caption);
        detail =
            $"Selection '{detour}' staged={detourStaged}, then '{_caption}' staged={staged}; the editor shows " +
            $"'{run.DialogSelectedItem(EnumValue)}'; status='{run.DialogStatus}'.";
        return staged;
    }

    private static int TemplateValue(string choice) => choice switch
    {
        "none" => 0,
        "success" => 1,
        "failure" => 2,
        _ => 3,
    };

    private static bool TryChoice(uint raw, out string choice)
    {
        choice = raw switch
        {
            0 or 4 => "none",
            1 => "success",
            2 => "failure",
            3 => "both",
            _ => string.Empty,
        };
        return choice.Length != 0;
    }

    private bool CheckSubcategories()
    {
        DsAccessRead read = DsAccessAudit.Read();
        Evidence.GpoTreeActions.Add($"audit before: {read.Describe}");
        uint[] values = read.Values.Distinct().ToArray();
        string choice = string.Empty;
        bool mapped = false;
        if (read.Readable && values.Length == 1 && TryChoice(values[0], out string candidate))
        {
            choice = candidate;
            mapped = true;
        }

        string detail =
            $"AuditQuerySystemPolicy read {read.Describe}; one value across all four subcategories={mapped}.";
        if (!mapped)
        {
            Stop("precondition.subcategories",
                "The four DS Access subcategories do not share one mapped effective flag value, so an override equal " +
                $"to them cannot be proven harmless and no edit was attempted. {detail} {read.Detail}");
            return false;
        }

        _flagsBefore = values[0];
        _flagsKnown = true;
        _choiceBefore = choice;
        _caption = Caption(choice);
        Record("precondition.subcategories", true,
            $"{detail} The legacy choice is '{_choiceBefore}', the template value {TemplateValue(_choiceBefore)}, and " +
            $"the caption '{_caption}'.");
        return true;
    }

    private bool CheckNoLocalOverride()
    {
        IniEntry? existing = FindEntry(TemplateEntriesBefore, EventAuditSection, TemplateKey);
        string detail = existing is null
            ? $"'{TemplateRelative}' holds {TemplateEntriesBefore.Count} entries and no [{EventAuditSection}] " +
                $"{TemplateKey} key."
            : $"[{EventAuditSection}] {TemplateKey} = {existing.Value}.";
        if (existing is not null)
        {
            Stop("precondition.no-override",
                $"{TemplateKey} is already configured in the local security template as '{existing.Value}', so this " +
                "case would replace a user value and no edit was attempted.");
            return false;
        }

        Record("precondition.no-override", true, detail);
        return true;
    }

    private void VerifyAuditCsv()
    {
        bool unchanged = LiveSaveFiles.MatchesSnapshot(_auditCsvBefore!, out string detail);
        Record("write.audit-csv-unchanged", unchanged,
            $"Basic Audit writes the security template only, so the advanced audit policy file must keep its bytes. {detail}");
    }

    private void VerifySubcategoriesAfterSave()
    {
        DsAccessRead after = DsAccessAudit.Read();
        Evidence.GpoTreeActions.Add($"audit after save: {after.Describe}");
        bool unchanged = after.Uniform(_flagsBefore);
        Record("write.effective-unchanged", unchanged,
            $"AuditQuerySystemPolicy before={_flagsBefore.ToString(CultureInfo.InvariantCulture)}, " +
            $"after={after.Describe}. The saved override equals the flags, so a refresh changes no subcategory.");
        if (unchanged)
        {
            return;
        }

        bool restored = DsAccessAudit.Set(_flagsBefore, out string setDetail);
        Evidence.GpoTreeActions.Add($"audit restore after the save: {setDetail}");
        Evidence.RestoreActions.Add($"audit restore after the save: {setDetail}");
        if (!restored)
        {
            Evidence.Problems.Add($"The audit flags could not be restored from the snapshot: {setDetail}");
        }
    }

    private static DsAccessRead WaitForSubcategories(uint expected, TimeSpan timeout)
    {
        DsAccessRead latest = DsAccessAudit.Read();
        DateTime deadline = DateTime.UtcNow + timeout;
        while (!latest.Uniform(expected) && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(500);
            latest = DsAccessAudit.Read();
        }

        return latest;
    }
}

/// <summary>One read of the four DS Access subcategories: their raw flag values, or why a read failed.</summary>
internal sealed record DsAccessRead(bool Readable, IReadOnlyList<uint> Values, string Detail)
{
    internal string Describe => Readable
        ? string.Join(", ", DsAccessAudit.Subcategories
            .Zip(Values, (guid, value) => $"{guid}={value.ToString(CultureInfo.InvariantCulture)}"))
        : $"unreadable ({Detail})";

    /// <summary>True when every subcategory was read and all four report the same expected value.</summary>
    internal bool Uniform(uint expected) => Readable && Values.Count == DsAccessAudit.Subcategories.Length &&
        Values.All(value => value == expected);
}

/// <summary>
/// The test's own reads and one guarded write of the four DS Access subcategories. The read is AuditQuerySystemPolicy;
/// the only write is AuditSetSystemPolicy from a snapshot the case took before the save, and it is used only when a
/// save changed the flags. Nothing else is written and no policy tool is launched.
/// </summary>
internal static class DsAccessAudit
{
    internal static readonly string[] Subcategories =
    [
        "{0CCE923B-69AE-11D9-BED3-505054503030}",
        "{0CCE923C-69AE-11D9-BED3-505054503030}",
        "{0CCE923D-69AE-11D9-BED3-505054503030}",
        "{0CCE923E-69AE-11D9-BED3-505054503030}",
    ];

    /// <summary>Reads every DS Access subcategory. A failed read is a problem, never a zero.</summary>
    internal static DsAccessRead Read()
    {
        var values = new List<uint>(Subcategories.Length);
        var problems = new List<string>();
        foreach (string guid in Subcategories)
        {
            AuditQueryResult result = AuditPolicyQuery.QuerySubcategory(guid);
            if (result.Raw is uint raw)
            {
                values.Add(raw);
                continue;
            }

            problems.Add(
                $"{guid}: {result.Detail} error={result.Error?.ToString(CultureInfo.InvariantCulture) ?? "none"}");
        }

        return new DsAccessRead(problems.Count == 0, values, problems.Count == 0
            ? "AuditQuerySystemPolicy returned every DS Access subcategory."
            : string.Join("; ", problems));
    }

    /// <summary>Writes one snapshot value back to all four subcategories in one AuditSetSystemPolicy call.</summary>
    internal static bool Set(uint value, out string detail)
    {
        var entries = new AuditPolicyEntry[Subcategories.Length];
        for (int index = 0; index < Subcategories.Length; index++)
        {
            entries[index] = new AuditPolicyEntry
            {
                SubcategoryGuid = Guid.Parse(Subcategories[index]),
                AuditingInformation = value,
                CategoryGuid = Guid.Empty,
            };
        }

        byte written = AuditSetSystemPolicy(entries, (uint)entries.Length);
        detail = written != 0
            ? $"AuditSetSystemPolicy wrote {value.ToString(CultureInfo.InvariantCulture)} to {entries.Length} DS Access " +
                "subcategories."
            : $"AuditSetSystemPolicy returned FALSE, last error {Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture)}.";
        return written != 0;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern byte AuditSetSystemPolicy([In] AuditPolicyEntry[] auditPolicy, uint policyCount);

    [StructLayout(LayoutKind.Sequential)]
    private struct AuditPolicyEntry
    {
        public Guid SubcategoryGuid;
        public uint AuditingInformation;
        public Guid CategoryGuid;
    }
}
