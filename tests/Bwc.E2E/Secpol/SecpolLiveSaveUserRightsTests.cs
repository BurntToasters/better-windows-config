using System.Runtime.InteropServices;
using System.Text;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Bwc.E2E.Permissions;
using Bwc.Gpo.Store;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>
/// Elevated, effect-neutral live save and restore of one User Rights Assignment right through the shipping
/// BwcSecpol.exe in the real local Group Policy folder. The case adds Administrators to "Modify firmware environment
/// values" through the real Windows object picker and saves an override that equals the effective list read just
/// before the edit, so a background refresh changes no right. It runs only through the elevated runner and only after
/// the administrator marker exists, snapshots the whole policy folder before any policy file is read, restores those
/// bytes in finally, and proves the restore with its own readers. Failure modes:
/// docs/failure-modes/secpol-live-save-user-rights.md.
/// </summary>
[TestClass]
public sealed class SecpolLiveSaveUserRightsTests
{
    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("Elevated")]
    [TestCategory("E2EOnly")]
    public void SecpolLiveSave_UserRightsFirmwareEnvironmentEffectNeutralSaveAndRestore()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var liveCase = new UserRightsLiveCase(GuiGate.Config);
        liveCase.Run();

        IReadOnlyList<string> failures = liveCase.FailuresSinceStart;
        Assert.AreEqual(
            0,
            failures.Count,
            $"Elevated User Rights live save failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
        if (liveCase.Inconclusive is { } reason)
        {
            Assert.Inconclusive(reason);
        }
    }
}

/// <summary>
/// One run of the User Rights live case. Every step records its checks and its evidence; Run never throws, so the
/// artifact and the restore always happen.
/// </summary>
internal sealed class UserRightsLiveCase
{
    private const string RowCaption = "Modify firmware environment values";
    private const string PrivilegeName = "SeSystemEnvironmentPrivilege";
    private const string PrivilegeRightsSection = "Privilege Rights";
    private const string ExpectedOverrideValue = "*S-1-5-32-544";
    private const string SecurityExtensionGuid = "{827D319E-6EAC-11D2-A4EA-00C04F79F83A}";
    private const string DefineBox = "SecpolUserRightsDefine";
    private const string ApplyButton = "SecpolUserRightsApply";
    private const string OkButton = "SecpolUserRightsOk";
    private const string CancelButton = "SecpolUserRightsCancel";
    private const string StatusControl = "SecpolUserRightsStatus";
    private const string AppliedStatus = "Applied and verified";
    private const int NativeSettleSeconds = 30;
    private const string NotRunReason =
        "not-run: the case stopped before the shipping application was launched, so nothing was edited";

    private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan StatusTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan NativeSettleTimeout = TimeSpan.FromSeconds(NativeSettleSeconds);

    private readonly E2EConfig _config;
    private readonly int _checkStart;
    private LiveGpoTreeSnapshot? _treeBefore;
    private LiveFileSnapshot? _gptIniBefore;
    private GpoGuard.Snapshot? _gpoBefore;
    private UserRightRead? _nativeBefore;
    private IReadOnlyList<IniEntry> _entriesBefore = [];
    private SecpolRun? _run;
    private bool _applyInvoked;
    private bool _editStarted;

    internal UserRightsLiveCase(E2EConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
        _checkStart = E2EResults.CheckCount;
        PolicyRoot = GpoGuard.RealRoot;
        TemplatePath = GpoFileNames.SecurityTemplatePath(PolicyRoot);
        GptIniPath = GpoFileNames.GptIniPath(PolicyRoot);
        TemplateRelative = Path.GetRelativePath(PolicyRoot, TemplatePath);
        GptIniRelative = Path.GetRelativePath(PolicyRoot, GptIniPath);
        Evidence = new LiveCaseEvidence(Slug, config.RunId, DateTimeOffset.UtcNow);
    }

    internal string Slug => "user-rights-firmware-environment";

    internal string Prefix => "secpol.live-save.user-rights.";

    internal string PolicyRoot { get; }

    internal string TemplatePath { get; }

    internal string GptIniPath { get; }

    internal string TemplateRelative { get; }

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

        if (!TakeSnapshot())
        {
            return;
        }

        if (!CheckEffectiveRight())
        {
            return;
        }

        if (!CheckNoLocalOverride())
        {
            return;
        }

        DriveApplication(gates.ShipExecutable);
        CloseApplication();
        VerifyAfterSave();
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
            $"run-level baseline " + (guardComplete ? $"digest {_gpoBefore!.Digest}." : $"incomplete: {gpoError ?? "unreadable entries"}.");
        if (!treeComplete || !gptIniPresent)
        {
            Evidence.Problems.AddRange(_treeBefore.Problems);
            Inconclusive =
                $"The policy folder snapshot is incomplete or holds no gpt.ini, so the save cannot be proven and no edit " +
                $"was attempted. {detail}";
            E2EResults.Note(Prefix + "snapshot.inconclusive", Inconclusive);
            return false;
        }

        if (!guardComplete)
        {
            Inconclusive =
                $"The run-level policy folder baseline is incomplete, so the tree comparison after restore cannot be " +
                $"proven and no edit was attempted. {detail}";
            E2EResults.Note(Prefix + "snapshot.inconclusive", Inconclusive);
            return false;
        }

        Record("snapshot", true, detail);
        return true;
    }

    private bool CheckEffectiveRight()
    {
        _nativeBefore = UserRightNative.Read(PrivilegeName);
        Evidence.GpoTreeActions.Add($"native before: {_nativeBefore.Describe}");
        bool met = _nativeBefore.Available &&
            _nativeBefore.Sids.SequenceEqual([UserRightNative.AdministratorsSid], StringComparer.OrdinalIgnoreCase);
        string detail =
            $"LsaEnumerateAccountsWithUserRight({PrivilegeName}) read {_nativeBefore.Describe}; exactly " +
            $"[{UserRightNative.AdministratorsSid}]={met}.";
        if (!met)
        {
            Inconclusive =
                $"The effective list of {PrivilegeName} is not exactly Administrators, so an override equal to it cannot be " +
                $"proven harmless and no edit was attempted. {detail}";
            E2EResults.Note(Prefix + "precondition.effective-right.inconclusive", Inconclusive);
            return false;
        }

        Record("precondition.effective-right", true, detail);
        return true;
    }

    private bool CheckNoLocalOverride()
    {
        LiveGpoFile? template = _treeBefore!.Find(TemplateRelative);
        _entriesBefore = template is null ? [] : LiveSaveFiles.IniEntries(LiveSaveFiles.Text(template.Bytes));
        IniEntry[] existing = _entriesBefore.Where(IsTargetEntry).ToArray();
        string detail = template is null
            ? $"'{TemplateRelative}' is absent, so [{PrivilegeRightsSection}] has no key for {PrivilegeName}."
            : $"'{TemplateRelative}' holds {_entriesBefore.Count} entries; keys for {PrivilegeName} in " +
                $"[{PrivilegeRightsSection}]={existing.Length}.";
        if (existing.Length > 0)
        {
            Inconclusive =
                $"{PrivilegeName} is already configured in the local security template as " +
                $"'{string.Join(", ", existing.Select(entry => entry.Value))}', so this case would replace a user value and " +
                "no edit was attempted.";
            E2EResults.Note(Prefix + "precondition.no-override.inconclusive", Inconclusive);
            return false;
        }

        Record("precondition.no-override", true, detail);
        return true;
    }

    private void DriveApplication(string shipExecutable)
    {
        _editStarted = true;
        _run = SecpolRun.OpenShipping(shipExecutable, _config.DataRootFor("secpol-live-save-user-rights"));
        bool page = _run.OpenUserRightsAssignment() && _run.WaitForRowsContaining(RowCaption, DialogTimeout);
        bool selected = page && SelectRow(_run, RowCaption);
        bool sheet = selected && _run.ClickProperties() && _run.WaitForDialog(StatusControl, DialogTimeout);
        Record("app.sheet-open", sheet,
            $"User Rights page opened={page}; row '{RowCaption}' selected={selected}; sheet opened={sheet}; " +
            $"status='{_run.UserRightsDialogStatus}'.");
        if (!sheet)
        {
            Evidence.Problems.Add($"The User Rights properties sheet did not open for '{RowCaption}'.");
            return;
        }

        UserRightsPicker.Outcome staged = UserRightsPicker.AddPrincipal(_run, DialogTimeout);
        Evidence.GpoTreeActions.Add($"picker: {staged.Detail}");
        Record("app.principal-staged", staged.Staged, staged.Detail);
        if (!staged.Staged)
        {
            Evidence.Problems.Add(staged.Detail);
            CloseSheet(_run);
            return;
        }

        // Administrators have the right now, so the list starts with them and the picked account changes nothing. The box
        // makes the same list an override.
        bool defined = _run.SetDialogToggle(DefineBox, isChecked: true);
        Record("app.right-defined", defined, $"'Define this policy setting' ticked={defined}.");
        ApplyAndClose(_run);
    }

    private void ApplyAndClose(SecpolRun run)
    {
        bool enabled = run.DialogButtonEnabled(ApplyButton);
        Evidence.GpoTreeActions.Add($"apply enabled after staging={enabled}");
        Record("app.apply-enabled", enabled,
            $"Apply enabled after the principal was staged={enabled}; status='{run.UserRightsDialogStatus}'.");
        if (!enabled)
        {
            Evidence.Problems.Add("Apply stayed disabled for the effect-neutral draft, so nothing was written.");
            CloseSheet(run);
            return;
        }

        _applyInvoked = true;
        bool clicked = run.StartDialogButtonInvoke(ApplyButton);
        bool applied = clicked && run.WaitForUserRightsDialogStatus(AppliedStatus, StatusTimeout);
        Evidence.GpoTreeActions.Add($"apply status='{run.UserRightsDialogStatus}'");
        Record("app.applied", applied, $"Apply invoked={clicked}; status='{run.UserRightsDialogStatus}'.");
        if (!applied)
        {
            Evidence.Problems.Add($"Apply did not report '{AppliedStatus}'; status='{run.UserRightsDialogStatus}'.");
            CloseSheet(run);
            return;
        }

        bool closed = run.StartDialogButtonInvoke(OkButton) && run.WaitForDialogGone(StatusControl, DialogTimeout);
        Record("app.sheet-closed", closed,
            closed ? "OK closed the properties sheet after the apply." : "The properties sheet stayed open after OK.");
    }

    private void CloseSheet(SecpolRun run)
    {
        if (!run.WaitForDialog(StatusControl, TimeSpan.FromMilliseconds(150)))
        {
            return;
        }

        bool closed = run.StartDialogButtonInvoke(CancelButton) && run.WaitForDialogGone(StatusControl, DialogTimeout);
        Record("app.sheet-cancelled", closed,
            closed ? "Cancel closed the properties sheet." : "The properties sheet stayed open after Cancel.");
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

    private void VerifyAfterSave()
    {
        LiveGpoTreeSnapshot after = LiveGpoTreeSnapshot.Capture(PolicyRoot);
        IReadOnlyList<string> differences = _treeBefore!.CompareWith(after);
        Evidence.GpoDifferences.AddRange(differences);
        VerifyTreeDifferences(differences);
        VerifyEffectiveRightAfterSave();
        if (!_applyInvoked)
        {
            E2EResults.Note(Prefix + "write.not-invoked",
                "Apply was never invoked, so no entry and no gpt.ini change is claimed; the tree comparison and the " +
                "native read still ran, and the restore still restores the snapshot bytes.");
            return;
        }

        VerifyWrittenEntry(after);
        VerifyGptIni(after);
    }

    private void VerifyTreeDifferences(IReadOnlyList<string> differences)
    {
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

        Record("write.tree", problems.Count == 0,
            $"Expected changes only to '{TemplateRelative}' and '{GptIniRelative}' plus the folders the save creates; " +
            $"{differences.Count} difference(s), {problems.Count} unexpected: {string.Join("; ", differences.Take(20))}.");
    }

    private void VerifyWrittenEntry(LiveGpoTreeSnapshot after)
    {
        LiveGpoFile? template = after.Find(TemplateRelative);
        LiveGpoFile? templateBefore = _treeBefore!.Find(TemplateRelative);
        string afterText = template is null ? string.Empty : LiveSaveFiles.Text(template.Bytes);
        IReadOnlyList<IniEntry> entriesAfter = template is null ? [] : LiveSaveFiles.IniEntries(afterText);
        var expected = new IniEntry(PrivilegeRightsSection, PrivilegeName, ExpectedOverrideValue);
        IniEntry[] added = entriesAfter.Except(_entriesBefore).ToArray();
        IniEntry[] removed = _entriesBefore.Except(entriesAfter).ToArray();
        bool existedBefore = templateBefore is not null;
        IniEntry[] unexpected = added
            .Where(entry => !entry.Equals(expected) && (existedBefore || entry.Section is not ("Unicode" or "Version")))
            .ToArray();
        string lineProblems = templateBefore is null
            ? string.Empty
            : ChangedLines(LiveSaveFiles.Text(templateBefore.Bytes), afterText);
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

        bool exact = template is not null && added.Contains(expected) && unexpected.Length == 0 &&
            removed.Length == 0 && lineProblems.Length == 0;
        Record("write.exact-entry", exact,
            $"Expected one new [{PrivilegeRightsSection}] {PrivilegeName} = {ExpectedOverrideValue}; added={added.Length}, " +
            $"removed={removed.Length}, unexpected added={unexpected.Length}, entries before={_entriesBefore.Count}, " +
            $"entries after={entriesAfter.Count}, file present={template is not null}; changed lines " +
            (lineProblems.Length == 0 ? "none." : $"'{lineProblems}'."));
    }

    /// <summary>The lines of the file before the save that the file after the save no longer holds unchanged.</summary>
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

    private void VerifyGptIni(LiveGpoTreeSnapshot after)
    {
        LiveGpoFile? gptIni = after.Find(GptIniRelative);
        string beforeText = LiveSaveFiles.Text(_gptIniBefore!.Bytes);
        string afterText = gptIni is null ? string.Empty : LiveSaveFiles.Text(gptIni.Bytes);
        uint? versionBefore = LiveSaveFiles.GptVersion(beforeText);
        uint? versionAfter = LiveSaveFiles.GptVersion(afterText);
        bool extension = LiveSaveFiles.GeneralValue(afterText, "gPCMachineExtensionNames")
            .Contains(SecurityExtensionGuid, StringComparison.OrdinalIgnoreCase);
        bool bumped = versionBefore is { } low && versionAfter is { } high && high > low;
        Evidence.GpoTreeActions.Add(
            $"gpt.ini: Version {Show(versionBefore)} -> {Show(versionAfter)}; security extension present={extension}");
        Record("write.gpt-ini", bumped && extension,
            $"gpt.ini Version {Show(versionBefore)} -> {Show(versionAfter)} (must increase numerically); " +
            $"machine extension names contain {SecurityExtensionGuid}={extension}.");
    }

    private void VerifyEffectiveRightAfterSave()
    {
        UserRightRead after = UserRightNative.Read(PrivilegeName);
        Evidence.GpoTreeActions.Add($"native after save: {after.Describe}");
        bool same = after.SameAs(_nativeBefore!);
        Record("write.effective-unchanged", same,
            $"Effective {PrivilegeName} before='{_nativeBefore!.Describe}', after the save='{after.Describe}'.");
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
            if (_treeBefore.Complete)
            {
                _ = _treeBefore.MatchesSnapshot(out string unchangedDetail);
                E2EResults.Note(Prefix + "restore.not-run", $"{NotRunReason}. Read-only reread: {unchangedDetail}");
            }

            return;
        }

        Evidence.RestoreActions.Add(
            "product-side removal: this case stages one addition and no removal, so the restore starts with the byte restore.");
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
        CompareEffectiveRight();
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

    private void CompareEffectiveRight()
    {
        if (_nativeBefore is null)
        {
            Record("restore.native", false, $"The effective {PrivilegeName} baseline was never read, so it cannot be compared.");
            return;
        }

        UserRightRead restored = WaitForEffectiveRight(_nativeBefore, NativeSettleTimeout);
        Evidence.GpoTreeActions.Add($"native after restore: {restored.Describe}");
        if (restored.SameAs(_nativeBefore))
        {
            Record("restore.native", true,
                $"Effective {PrivilegeName} after the restore='{restored.Describe}' equals the snapshot.");
            return;
        }

        string attribution = UserRightNative.Attribution(_nativeBefore, restored, ExpectedOverrideValue);
        Evidence.RestoreActions.Add($"native repair: {attribution}");
        Record("restore.native", false,
            $"Effective {PrivilegeName} still differs after a {NativeSettleSeconds} second wait; " +
            $"before='{_nativeBefore.Describe}', now='{restored.Describe}'. {attribution}");
    }

    private static UserRightRead WaitForEffectiveRight(UserRightRead expected, TimeSpan timeout)
    {
        UserRightRead latest = UserRightNative.Read(PrivilegeName);
        DateTime deadline = DateTime.UtcNow + timeout;
        while (!latest.SameAs(expected) && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(500);
            latest = UserRightNative.Read(PrivilegeName);
        }

        return latest;
    }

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

    private bool IsTargetEntry(IniEntry entry) =>
        entry.Section.Equals(PrivilegeRightsSection, StringComparison.OrdinalIgnoreCase) &&
        entry.Key.Equals(PrivilegeName, StringComparison.OrdinalIgnoreCase);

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

    private static string Show(uint? version) => version is { } value ? value.ToString() : "unreadable";

    private static bool SelectRow(SecpolRun run, string caption) =>
        run.SelectPolicyRow(caption) || ScrollListToCaption(run, caption) && run.SelectPolicyRow(caption);

    private static bool ScrollListToCaption(SecpolRun run, string caption)
    {
        AutomationElement? list = run.Session.Find(SecpolRun.ListId);
        if (list?.Patterns.Scroll.IsSupported != true)
        {
            return false;
        }

        var scroll = list.Patterns.Scroll.Pattern;
        try
        {
            for (int step = 0; step <= 20; step++)
            {
                scroll.SetScrollPercent(-1, step * 5.0);
                if (!ControlTestSupport.WaitUntil(
                        () => FindRow(list, caption) is not null,
                        TimeSpan.FromMilliseconds(300)))
                {
                    continue;
                }

                AutomationElement? row = FindRow(list, caption);
                if (row?.Patterns.ScrollItem.IsSupported == true)
                {
                    row.Patterns.ScrollItem.Pattern.ScrollIntoView();
                }

                return true;
            }
        }
        catch (Exception)
        {
            return false;
        }

        return false;
    }

    private static AutomationElement? FindRow(AutomationElement list, string caption) =>
        list.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
            .FirstOrDefault(item => SecpolRun.NameMatches(item, caption));

    private void Record(string suffix, bool pass, string notes) => E2EResults.Record(Prefix + suffix, pass, notes);
}

/// <summary>
/// The test's own read of one user right through LsaEnumerateAccountsWithUserRight. It never calls product code, so a
/// product bug cannot hide in its own reader, and it writes nothing: no account right is granted or revoked here.
/// </summary>
internal sealed record UserRightRead(bool Available, string[] Sids, string Detail)
{
    internal string Describe => Available ? $"[{string.Join(", ", Sids)}] ({Detail})" : $"unreadable ({Detail})";

    internal bool SameAs(UserRightRead other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Available && other.Available && Sids.SequenceEqual(other.Sids, StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>
/// The LSA calls of the live case: one policy handle, one enumerate call, and the attribution sentence for a native
/// difference that shows up after the restore. Nothing here changes a right.
/// </summary>
internal static class UserRightNative
{
    internal const string AdministratorsSid = "S-1-5-32-544";

    private const uint PolicyViewLocalInformation = 0x00000001;
    private const uint PolicyLookupNames = 0x00000800;
    private const uint MaxAccounts = 4096;
    private const int MaxRightLength = 255;
    private const uint StatusSuccess = 0x00000000;
    private const uint StatusNoMoreEntries = 0x8000001A;
    private const uint StatusObjectNameNotFound = 0xC0000034;

    /// <summary>
    /// Reads the accounts that hold one right, sorted and without duplicates. Every failure is a returned problem and
    /// never a crash, because a fault before the edit would end the test host before the restore could run.
    /// </summary>
    internal static UserRightRead Read(string right)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(right);
        if (right.Length > MaxRightLength)
        {
            return new UserRightRead(false, [], $"The right name is {right.Length} characters, above the {MaxRightLength} bound");
        }

        try
        {
            LsaObjectAttributes attributes = default;
            attributes.Length = (uint)Marshal.SizeOf<LsaObjectAttributes>();
            uint status = LsaOpenPolicy(
                IntPtr.Zero,
                ref attributes,
                PolicyViewLocalInformation | PolicyLookupNames,
                out IntPtr policy);
            if (status != StatusSuccess)
            {
                return new UserRightRead(false, [], $"LsaOpenPolicy returned {DescribeStatus(status)}");
            }

            if (policy == IntPtr.Zero)
            {
                return new UserRightRead(false, [], "LsaOpenPolicy succeeded without returning a handle");
            }

            try
            {
                return Enumerate(policy, right);
            }
            finally
            {
                _ = LsaClose(policy);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return new UserRightRead(false, [], $"The native read threw {error.GetType().Name}: {error.Message}");
        }
    }

    private static UserRightRead Enumerate(IntPtr policy, string right)
    {
        IntPtr buffer = IntPtr.Zero;
        IntPtr name = IntPtr.Zero;
        try
        {
            name = Marshal.StringToHGlobalUni(right);
            var unicode = new LsaUnicodeString
            {
                Length = (ushort)(right.Length * sizeof(char)),
                MaximumLength = (ushort)((right.Length + 1) * sizeof(char)),
                Buffer = name,
            };
            uint enumerate = LsaEnumerateAccountsWithUserRight(policy, ref unicode, out buffer, out uint count);
            if (enumerate is StatusNoMoreEntries or StatusObjectNameNotFound)
            {
                return new UserRightRead(true, [], $"no account holds the right ({DescribeStatus(enumerate)})");
            }

            if (enumerate != StatusSuccess)
            {
                return new UserRightRead(
                    false,
                    [],
                    $"LsaEnumerateAccountsWithUserRight returned {DescribeStatus(enumerate)}");
            }

            if (count > MaxAccounts)
            {
                return new UserRightRead(
                    false,
                    [],
                    $"LsaEnumerateAccountsWithUserRight returned {count} entries, above the {MaxAccounts} bound");
            }

            if (count > 0 && buffer == IntPtr.Zero)
            {
                return new UserRightRead(false, [], $"LsaEnumerateAccountsWithUserRight returned {count} entries and no buffer");
            }

            // The buffer is an array of LSA_ENUMERATION_INFORMATION: one PSID pointer per entry, stride IntPtr.Size.
            var sids = new List<string>((int)count);
            for (uint index = 0; index < count; index++)
            {
                IntPtr sidPointer = Marshal.ReadIntPtr(buffer, checked((int)index * IntPtr.Size));
                if (sidPointer == IntPtr.Zero)
                {
                    return new UserRightRead(false, [], $"Entry {index} of {count} held a null SID pointer");
                }

                if (!IsValidSid(sidPointer))
                {
                    return new UserRightRead(false, [], $"Entry {index} of {count} held a pointer that is not a valid SID");
                }

                if (!ConvertSidToStringSidW(sidPointer, out IntPtr text))
                {
                    int error = Marshal.GetLastWin32Error();
                    return new UserRightRead(false, [], $"ConvertSidToStringSidW failed for entry {index} of {count} with Win32 error {error}");
                }

                string? sid;
                try
                {
                    sid = text == IntPtr.Zero ? null : Marshal.PtrToStringUni(text);
                }
                finally
                {
                    if (text != IntPtr.Zero)
                    {
                        _ = LocalFree(text);
                    }
                }

                if (string.IsNullOrEmpty(sid))
                {
                    return new UserRightRead(false, [], $"Entry {index} of {count} converted to an empty SID string");
                }

                if (!sids.Contains(sid, StringComparer.OrdinalIgnoreCase))
                {
                    sids.Add(sid);
                }
            }

            sids.Sort(StringComparer.OrdinalIgnoreCase);
            return new UserRightRead(true, sids.ToArray(), $"{count} account(s) reported by the LSA call");
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                _ = LsaFreeMemory(buffer);
            }

            if (name != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(name);
            }
        }
    }

    /// <summary>
    /// Says whether a native difference after the restore can be this case's own edit. The saved override carries only
    /// the SID the effective list already held, so no difference is attributable and no LSA account right is written.
    /// </summary>
    internal static string Attribution(UserRightRead before, UserRightRead after, string overrideValue)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentException.ThrowIfNullOrWhiteSpace(overrideValue);
        string[] editSids = overrideValue
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(part => part.StartsWith('*'))
            .Select(part => part[1..])
            .ToArray();
        string[] attributable = editSids.Except(before.Sids, StringComparer.OrdinalIgnoreCase).ToArray();
        if (attributable.Length == 0)
        {
            return "no principal of this case's override was absent from the effective list before the save, so nothing " +
                "this case wrote can explain the difference; no LSA account right was granted or revoked.";
        }

        string[] extra = after.Sids.Except(before.Sids, StringComparer.OrdinalIgnoreCase).ToArray();
        string[] missing = before.Sids.Except(after.Sids, StringComparer.OrdinalIgnoreCase).ToArray();
        return attributable.All(sid => extra.Contains(sid, StringComparer.OrdinalIgnoreCase)) && missing.Length == 0
            ? $"the difference is the principal this case's override adds ({string.Join(", ", attributable)}), which a " +
                "policy refresh could apply; this case still grants and revokes nothing, so it was recorded and left in place."
            : $"the difference ({string.Join(", ", extra)} present, {string.Join(", ", missing)} missing) is not what this " +
                "case's override adds, so it was left in place and reported.";
    }

    private static string DescribeStatus(uint status)
    {
        uint code = LsaNtStatusToWinError(status);
        return code == status ? $"0x{status:X8}" : $"0x{status:X8} (Win32 0x{code:X8})";
    }

#pragma warning disable SYSLIB1054 // This one read does not justify LibraryImport plumbing for the LSA structures.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint LsaOpenPolicy(
        IntPtr systemName,
        ref LsaObjectAttributes objectAttributes,
        uint desiredAccess,
        out IntPtr policyHandle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint LsaEnumerateAccountsWithUserRight(
        IntPtr policyHandle,
        ref LsaUnicodeString userRight,
        out IntPtr buffer,
        out uint countReturn);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint LsaFreeMemory(IntPtr buffer);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint LsaClose(IntPtr objectHandle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint LsaNtStatusToWinError(uint status);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsValidSid(IntPtr sid);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertSidToStringSidW(IntPtr sid, out IntPtr stringSid);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr LocalFree(IntPtr memory);
#pragma warning restore SYSLIB1054

    [StructLayout(LayoutKind.Sequential)]
    private struct LsaUnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LsaObjectAttributes
    {
        public uint Length;
        public IntPtr RootDirectory;
        public IntPtr ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor;
        public IntPtr SecurityQualityOfService;
    }
}

/// <summary>
/// Drives the real Windows object picker of the shipping application: it invokes Add, waits for the owned modal, types
/// the account name into the picker's name box, and clicks the validated OK button. It sends no keyboard or mouse input
/// and never types into a control it has not identified.
/// </summary>
internal static class UserRightsPicker
{
    internal const string AccountName = "Administrators";

    private const uint WmSetText = 0x000C;
    private const uint WmGetText = 0x000D;
    private const uint WmClose = 0x0010;
    private const uint BmClick = 0x00F5;
    private const uint MessageTimeoutMilliseconds = 5000;
    private const int GwlStyle = -16;
    private const long EsReadOnly = 0x0800;
    private const int OkControlId = 1;
    private const int CancelControlId = 2;
    private const int TextCapacity = 256;
    private const string DialogClass = "#32770";
    private const string AddButton = "SecpolUserRightsAdd";
    private const string PrincipalsList = "SecpolUserRightsPrincipals";
    private const string StatusControl = "SecpolUserRightsStatus";

    private static readonly string StagedRow = "SecpolUserRightsPrincipal_" +
        UserRightNative.AdministratorsSid.Replace('-', '_');

    /// <summary>True when the picker resolved the name into exactly one staged principal.</summary>
    internal sealed record Outcome(bool Staged, string Detail);

    internal static Outcome AddPrincipal(SecpolRun run, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(run);
        nint sheet = run.CaptureDialogWindowContaining(StatusControl, out string sheetDetail);
        if (sheet == 0)
        {
            return new Outcome(false, $"The properties sheet window was not captured: {sheetDetail}");
        }

        if (!run.StartDialogButtonInvoke(AddButton))
        {
            return new Outcome(false,
                $"Add could not be invoked from the properties sheet; status='{run.UserRightsDialogStatus}'.");
        }

        SecpolRun.NativePropertiesChildDialogObservation picker = run.WaitForNativeChildDialog(sheet, timeout);
        if (picker.NativeDialogHandle == 0 || picker.CandidateCount == 0)
        {
            return new Outcome(false,
                $"No owned object picker appeared inside the bounded wait; candidates={picker.CandidateCount}; " +
                $"status='{run.UserRightsDialogStatus}'; {picker.Diagnostic}");
        }

        string problem = Validate(run, sheet, picker);
        if (problem.Length != 0)
        {
            return new Outcome(false, problem);
        }

        nint edit = FindNameBox(picker.NativeDialogHandle, out string editDetail);
        if (edit == 0)
        {
            return new Outcome(false, editDetail);
        }

        bool written = WriteText(edit, AccountName);
        string readBack = ReadText(edit);
        if (!written || !readBack.Equals(AccountName, StringComparison.OrdinalIgnoreCase))
        {
            return new Outcome(false,
                $"The account name did not read back from the picker name box: sent={written}, text='{readBack}'. {editDetail}");
        }

        problem = Validate(run, sheet, picker);
        if (problem.Length != 0)
        {
            return new Outcome(false, problem);
        }

        nint ok = FindButton(picker.NativeDialogHandle, OkControlId);
        if (ok == 0)
        {
            return new Outcome(false,
                "The object picker exposed no visible, enabled OK button, so the typed name was not confirmed.");
        }

        // OK is posted, never sent: the picker's OK handler can show a modal name-resolution box from inside the click,
        // and a synchronous send would not return until that box closed.
        if (!PermissionsNative.PostMessage(ok, BmClick, 0, 0))
        {
            return new Outcome(false, "The click on the object picker OK button could not be posted.");
        }

        nint resolution = 0;
        bool settled = ControlTestSupport.WaitUntil(
            () =>
            {
                if (!PermissionsNative.IsWindow(picker.NativeDialogHandle))
                {
                    return true;
                }

                resolution = FindOwnedDialog(picker.NativeDialogHandle);
                return resolution != 0;
            },
            timeout);
        if (resolution != 0)
        {
            return DismissResolutionDialog(run, picker.NativeDialogHandle, resolution, timeout);
        }

        if (!settled)
        {
            string stayed = $"The object picker stayed open after OK; status='{run.UserRightsDialogStatus}'.";
            return new Outcome(false, $"{stayed} {CancelPicker(picker.NativeDialogHandle, timeout)}");
        }

        // The account is in the list from the start, so only the status says that the picker returned it.
        bool resolved = run.WaitForUserRightsDialogStatus("ignored 1 duplicate", timeout);
        bool row = resolved && run.WaitForDialogItem(StagedRow, timeout);
        IReadOnlyList<string> rows = run.DialogListItems(PrincipalsList);
        bool single = rows.Count == 1;
        return new Outcome(row && single,
            $"Typed '{AccountName}' into the picker and confirmed with OK; staged row present={row}, " +
            $"principal rows={rows.Count} [{string.Join(" | ", rows)}], status='{run.UserRightsDialogStatus}'.");
    }

    /// <summary>
    /// Records a name-resolution box that the picker raised after OK, dismisses it with its Cancel button, cancels the
    /// picker, and fails the step. All clicks are posted so that no call here can wait on a modal.
    /// </summary>
    private static Outcome DismissResolutionDialog(SecpolRun run, nint picker, nint dialog, TimeSpan timeout)
    {
        string title = PermissionsNative.TitleOf(dialog);
        var texts = new List<string>();
        _ = PermissionsNative.EnumChildWindows(dialog, (child, _) =>
        {
            if (string.Equals(PermissionsNative.ClassOf(child), "Static", StringComparison.OrdinalIgnoreCase))
            {
                string text = PermissionsNative.TitleOf(child);
                if (text.Length != 0)
                {
                    texts.Add(text);
                }
            }

            return true;
        }, 0);

        nint cancel = FindButton(dialog, CancelControlId);
        bool posted = cancel != 0
            ? PermissionsNative.PostMessage(cancel, BmClick, 0, 0)
            : PermissionsNative.PostMessage(dialog, WmClose, 0, 0);
        bool gone = ControlTestSupport.WaitUntil(() => !PermissionsNative.IsWindow(dialog), timeout);
        string picked = CancelPicker(picker, timeout);
        return new Outcome(false,
            $"The picker answered OK with the dialog '{title}', text=[{string.Join(" | ", texts)}], so '{AccountName}' " +
            $"was not resolved. Dismissed with {(cancel != 0 ? "Cancel" : "WM_CLOSE")}: posted={posted}, closed={gone}. " +
            $"{picked} status='{run.UserRightsDialogStatus}'.");
    }

    private static string CancelPicker(nint picker, TimeSpan timeout)
    {
        if (!PermissionsNative.IsWindow(picker))
        {
            return "The object picker was already closed.";
        }

        nint cancel = FindButton(picker, CancelControlId);
        bool posted = cancel != 0
            ? PermissionsNative.PostMessage(cancel, BmClick, 0, 0)
            : PermissionsNative.PostMessage(picker, WmClose, 0, 0);
        bool closed = ControlTestSupport.WaitUntil(() => !PermissionsNative.IsWindow(picker), timeout);
        return $"The object picker was cancelled with {(cancel != 0 ? "Cancel" : "WM_CLOSE")}: posted={posted}, closed={closed}.";
    }

    private static nint FindOwnedDialog(nint owner)
    {
        nint found = 0;
        _ = PermissionsNative.EnumWindows((window, _) =>
        {
            if (PermissionsNative.IsWindowVisible(window) &&
                string.Equals(PermissionsNative.ClassOf(window), DialogClass, StringComparison.Ordinal) &&
                PermissionsNative.GetWindow(window, PermissionsNative.GvOwner) == owner)
            {
                found = window;
                return false;
            }

            return true;
        }, 0);
        return found;
    }

    private static string Validate(SecpolRun run, nint sheet, SecpolRun.NativePropertiesChildDialogObservation picker)
    {
        SecpolRun.NativePropertiesChildDialogObservation now = run.ObserveNativeChildDialog(sheet);
        bool sameWindow = now.NativeDialogHandle == picker.NativeDialogHandle;
        bool owned = now.DirectOwnerHandle == sheet && now.OwnerChainContainsProperties;
        bool identity = now.NativeDialogProcessMatches && now.NativeDialogVisible && now.NativeDialogEnabled &&
            string.Equals(now.NativeDialogClass, DialogClass, StringComparison.Ordinal);
        return sameWindow && owned && identity
            ? string.Empty
            : $"The object picker is not the same owned, enabled modal of the properties sheet: sameWindow={sameWindow}, " +
                $"owned={owned}; {now.Diagnostic}";
    }

    private static nint FindNameBox(nint dialog, out string detail)
    {
        var usable = new List<nint>();
        var described = new List<string>();
        var classes = new SortedSet<string>(StringComparer.Ordinal);
        _ = PermissionsNative.EnumChildWindows(dialog, (child, _) =>
        {
            string className = PermissionsNative.ClassOf(child);
            classes.Add(className);
            if (!string.Equals(className, "Edit", StringComparison.OrdinalIgnoreCase) &&
                !className.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            bool visible = PermissionsNative.IsWindowVisible(child);
            bool enabled = PermissionsNative.IsWindowEnabled(child);
            bool readOnly = (GetWindowLongPtrW(child, GwlStyle).ToInt64() & EsReadOnly) != 0;
            described.Add(
                $"id={PermissionsNative.GetDlgCtrlID(child)} class={className} visible={visible} enabled={enabled} " +
                $"readOnly={readOnly} text='{ReadText(child)}'");
            if (visible && enabled && !readOnly)
            {
                usable.Add(child);
            }

            return true;
        }, 0);

        detail = usable.Count == 1
            ? $"One usable name box was found in the picker (control id {PermissionsNative.GetDlgCtrlID(usable[0])})."
            : $"The picker exposed {usable.Count} usable name box(es), so no text was typed; edits=[{string.Join("; ", described)}]; " +
              $"child classes=[{string.Join(", ", classes)}].";
        return usable.Count == 1 ? usable[0] : 0;
    }

    private static nint FindButton(nint dialog, int controlId)
    {
        nint found = 0;
        _ = PermissionsNative.EnumChildWindows(dialog, (child, _) =>
        {
            if (PermissionsNative.GetDlgCtrlID(child) == controlId &&
                string.Equals(PermissionsNative.ClassOf(child), "Button", StringComparison.Ordinal) &&
                PermissionsNative.IsWindowVisible(child) &&
                PermissionsNative.IsWindowEnabled(child))
            {
                found = child;
                return false;
            }

            return true;
        }, 0);
        return found;
    }

#pragma warning disable SYSLIB1054 // This one style read does not justify LibraryImport plumbing.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", ExactSpelling = true)]
    private static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int index);
#pragma warning restore SYSLIB1054

    // The text messages open no modal, but a hung picker would still block a plain send, so both go through a bounded
    // send that gives up on a hung window.
    private static bool WriteText(nint window, string text)
    {
        IntPtr buffer = Marshal.StringToHGlobalUni(text);
        try
        {
            IntPtr sent = PermissionsNative.SendMessageTimeout(
                window,
                WmSetText,
                IntPtr.Zero,
                buffer,
                PermissionsNative.SmtoAbortIfHung,
                MessageTimeoutMilliseconds,
                out IntPtr result);
            return sent != IntPtr.Zero && result != IntPtr.Zero;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string ReadText(nint window)
    {
        int bytes = (TextCapacity + 1) * sizeof(char);
        IntPtr buffer = Marshal.AllocHGlobal(bytes);
        try
        {
            for (int offset = 0; offset < bytes; offset++)
            {
                Marshal.WriteByte(buffer, offset, 0);
            }

            IntPtr sent = PermissionsNative.SendMessageTimeout(
                window,
                WmGetText,
                (IntPtr)TextCapacity,
                buffer,
                PermissionsNative.SmtoAbortIfHung,
                MessageTimeoutMilliseconds,
                out IntPtr copied);
            return sent == IntPtr.Zero || copied == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUni(buffer) ?? string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
