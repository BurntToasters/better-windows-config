using System.Globalization;
using System.Text.Json;
using Bwc.E2E.Controls;
using Bwc.E2E.Gpedit.Interop;
using Bwc.E2E.Harness;
using Bwc.E2E.Installer;
using Bwc.Gpo.Store;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>
/// Elevated, effect-neutral live save and restore of two Local Security Policy families through the shipping
/// BwcSecpol.exe in the real local Group Policy folder. Each family defines an override equal to the effective value
/// read just before the save, so a background refresh changes nothing. The case runs only through the elevated runner
/// and only after the administrator marker exists. The two files and any created folders are restored from bytes held
/// in memory, in finally, on every path, and the restore is proven by a byte comparison. Failure modes:
/// docs/failure-modes/secpol-live-save.md.
/// </summary>
[TestClass]
public sealed class SecpolLiveSaveTests
{
    private const string NotElevated =
        "Not elevated: the live Security Policy save runs only through the elevated runner (node scripts/elevated-runner/run.js).";

    private const string MarkerMissing =
        "The administrator marker is missing, so the real policy save is not authorized. An administrator runs: " +
        "powershell -NoProfile -ExecutionPolicy Bypass -File scripts\\elevated-runner\\install.ps1 -Marker";

    private const string ShipExecutableName = "BwcSecpol.exe";
    private const string ApplyButton = "SecpolPropertiesApply";
    private const string CancelButton = "SecpolPropertiesCancel";
    private const string StatusControl = "SecpolPropertyStatus";
    private const string AppliedStatus = "Applied and verified";
    private const string PasswordHistoryRow = "Enforce password history";
    private const string PasswordHistoryInput = "SecpolPropertyIntegerValue";
    private const string PasswordHistoryKey = "PasswordHistorySize";
    private const string SystemAccessSection = "System Access";
    private const string AuditGroup = "Account Logon";
    private const string AuditCaption = "Audit Credential Validation";
    private const string AuditChoice = "SecpolPropertyEnumValue";
    private const string AuditSubcategory = "Credential Validation";
    private const string AuditCredentialValidationGuid = "{0CCE923F-69AE-11D9-BED3-505054503030}";
    private const string AccountCseGuid = "{827D319E-6EAC-11D2-A4EA-00C04F79F83A}";
    private const string AuditCseGuid = "{F3CCC681-B74C-4060-9F26-CD84525DCA2A}";
    private const uint MaxPasswordHistory = 24;

    // Windows answers 0 or 4 for "no auditing". audit.csv has only 0 for it, and 4 there means not configured.
    private const uint NativeNoAuditing = 4;
    private const uint FileNoAuditing = 0;

    private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan StatusTimeout = TimeSpan.FromSeconds(10);

    private static string MarkerPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "BwcElevatedRunner",
        "real-save.marker");

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("Elevated")]
    [TestCategory("E2EOnly")]
    public void SecpolLiveSave_AccountPasswordHistoryEffectNeutralSaveAndRestore()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        RequireReady();
        RunFamily(LiveFamily.Account);
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("Elevated")]
    [TestCategory("E2EOnly")]
    public void SecpolLiveSave_AuditCredentialValidationEffectNeutralSaveAndRestore()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        RequireReady();
        RunFamily(LiveFamily.Audit);
    }

    /// <summary>The gates before any file is read: elevation, then the marker (its contents are never read).</summary>
    private static void RequireReady()
    {
        if (!MachineNative.IsCurrentProcessElevated())
        {
            Assert.Inconclusive(NotElevated);
        }

        if (!File.Exists(MarkerPath))
        {
            Assert.Inconclusive(MarkerMissing);
        }
    }

    private static void RunFamily(LiveFamily family)
    {
        var familyCase = new FamilyCase(GuiGate.Config, family);
        familyCase.Run();

        IReadOnlyList<string> failures = familyCase.FailuresSinceStart;
        Assert.AreEqual(
            0,
            failures.Count,
            $"Elevated live save ({familyCase.Slug}) failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
        if (familyCase.Inconclusive is { } reason)
        {
            Assert.Inconclusive(reason);
        }
    }

    private static EffectiveRead ReadEffective(LiveFamily family)
    {
        if (family == LiveFamily.Account)
        {
            SecpolElevatedReadOnlyTests.NativeReadResult native = SecpolElevatedReadOnlyTests.ReadModals(0, 5);
            if (!native.Available || native.Values.Length < 5)
            {
                return new EffectiveRead(
                    null,
                    "unavailable",
                    $"NetUserModalsGet level 0 outcome={native.Outcome}, status={native.Status?.ToString(CultureInfo.InvariantCulture) ?? "unavailable"}, error='{native.Error}'.");
            }

            uint history = native.Values[4];
            return new EffectiveRead(history, history.ToString(CultureInfo.InvariantCulture), "NetUserModalsGet level 0, usrmod0_password_hist_len.");
        }

        AuditQueryResult query = AuditPolicyQuery.QuerySubcategory(AuditCredentialValidationGuid);
        if (query.Raw is not uint raw)
        {
            return new EffectiveRead(null, "unavailable", $"{query.Detail} error={query.Error?.ToString(CultureInfo.InvariantCulture) ?? "none"}.");
        }

        return new EffectiveRead(raw, AuditDisplay(raw), $"AuditQuerySystemPolicy AuditingInformation={raw}. {query.Detail}");
    }

    /// <summary>The number that a save writes to audit.csv for an audit read.</summary>
    private static uint AuditTargetSetting(uint effective) => effective == NativeNoAuditing ? FileNoAuditing : effective;

    private static string AuditDisplay(uint setting) => setting switch
    {
        FileNoAuditing or NativeNoAuditing => "No auditing",
        1 => "Success",
        2 => "Failure",
        3 => "Success and failure",
        _ => $"unmapped value {setting}",
    };

    private static string AuditInclusionName(uint setting) => setting switch
    {
        1 => "Success",
        2 => "Failure",
        3 => "Success and Failure",
        FileNoAuditing => "No Auditing",
        _ => string.Empty,
    };

    private static bool IsSupported(LiveFamily family, uint value) =>
        family == LiveFamily.Account ? value <= MaxPasswordHistory : value <= NativeNoAuditing;

    private enum LiveFamily
    {
        Account,
        Audit,
    }

    /// <summary>One family run. Every step records its checks and evidence; Run never throws.</summary>
    private sealed class FamilyCase
    {
        private readonly E2EConfig _config;
        private readonly LiveFamily _family;
        private readonly int _checkStart;
        private LiveFileSnapshot? _settingBefore;
        private LiveFileSnapshot? _gptBefore;
        private GpoGuard.Snapshot? _gpoBefore;
        private EffectiveRead? _effectiveBefore;
        private SecpolRun? _run;

        internal FamilyCase(E2EConfig config, LiveFamily family)
        {
            _config = config;
            _family = family;
            _checkStart = E2EResults.CheckCount;
            Slug = family == LiveFamily.Account ? "account" : "audit";
            Prefix = "secpol.live-save." + Slug + ".";
            SettingPath = family == LiveFamily.Account
                ? GpoFileNames.SecurityTemplatePath(GpoGuard.RealRoot)
                : GpoFileNames.AdvancedAuditPolicyPath(GpoGuard.RealRoot);
            GptPath = GpoFileNames.GptIniPath(GpoGuard.RealRoot);
            CseGuid = family == LiveFamily.Account ? AccountCseGuid : AuditCseGuid;
            Evidence = new LiveSaveEvidence(Slug, config.RunId, DateTimeOffset.UtcNow)
            {
                GpoRoot = GpoGuard.RealRoot,
                SettingFile = SettingPath,
            };
        }

        internal string Slug { get; }

        internal string Prefix { get; }

        internal string SettingPath { get; }

        internal string GptPath { get; }

        internal string CseGuid { get; }

        internal LiveSaveEvidence Evidence { get; }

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
                Evidence.Outcome = Inconclusive is not null ? "inconclusive" : FailuresSinceStart.Count == 0 ? "pass" : "fail";
                Evidence.CompletedUtc = DateTimeOffset.UtcNow;
                WriteArtifact();
            }
        }

        private void Execute()
        {
            if (!RecordGates())
            {
                return;
            }

            if (!TakeSnapshot())
            {
                return;
            }

            if (!ReadBeforeEffective())
            {
                return;
            }

            if (!CheckNotConfiguredLocally())
            {
                return;
            }

            DriveApplication();
            CloseApplication();
            VerifyAfterSave();
        }

        private bool RecordGates()
        {
            E2EConfig config = _config;
            string hostProblem = SecpolElevatedReadOnlyTests.HostFlavorProblem(config);
            Record("gate.host-flavor", hostProblem.Length == 0,
                hostProblem.Length == 0 ? $"The elevated test host is E2E flavor in '{config.PublishDir}'." : hostProblem);

            string shipDirectory = InteropShip.PublishDir();
            string shipExe = Path.Combine(shipDirectory, ShipExecutableName);
            string shipProblem = SecpolElevatedReadOnlyTests.ShipFlavorProblem(shipDirectory, shipExe);
            Evidence.ShipExecutable = shipExe;
            bool shipOk = shipProblem.Length == 0;
            string shipEvidence = string.Join("; ", SecpolElevatedReadOnlyTests.ReadFlavorEvidence(shipDirectory));
            Record("gate.ship-publish", shipOk,
                shipOk ? $"The target is the verified ship application '{shipExe}' ({shipEvidence})." : shipProblem);

            string[] fixtureVariables = Environment.GetEnvironmentVariables().Keys
                .OfType<string>()
                .Where(name => name.StartsWith("BWC_E2E_SECPOL_", StringComparison.Ordinal))
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            Record("gate.no-fixture-environment", fixtureVariables.Length == 0,
                fixtureVariables.Length == 0
                    ? "No Security Policy fixture selector is present in the elevated test process."
                    : $"Refused to launch because fixture selector names are present: {string.Join(", ", fixtureVariables)}.");

            bool runnerHeld = GuiGate.IsHeld;
            Record("gate.runner-guard", runnerHeld,
                runnerHeld ? "The assembly-level serialized runner guard is active." : "The assembly-level GUI runner guard is not active.");

            return hostProblem.Length == 0 && shipOk && fixtureVariables.Length == 0 && runnerHeld;
        }

        private bool TakeSnapshot()
        {
            _settingBefore = LiveSaveFiles.Capture(SettingPath);
            _gptBefore = LiveSaveFiles.Capture(GptPath);
            _gpoBefore = SecpolElevatedReadOnlyTests.TryCaptureGpo(out string? gpoError);
            bool gpoComplete = _gpoBefore is not null && SecpolElevatedReadOnlyTests.IsCompleteSnapshot(_gpoBefore);

            Evidence.SettingBefore = LiveSaveFiles.Evidence(_settingBefore);
            Evidence.GptIniBefore = LiveSaveFiles.Evidence(_gptBefore);
            Evidence.GpoDigestBefore = _gpoBefore?.Digest;
            foreach (string folder in LiveSaveFiles.ParentFolders(GpoGuard.RealRoot, SettingPath))
            {
                Evidence.ParentFolders.Add(new LiveFolderEvidence(folder, Directory.Exists(folder), null, null));
            }

            string folderSummary = string.Join(", ", Evidence.ParentFolders.Select(folder => $"{folder.Path}={folder.ExistedBefore}"));
            bool ok = gpoComplete;
            Record("snapshot", ok,
                $"Setting file {LiveSaveFiles.Describe(_settingBefore)}; gpt.ini {LiveSaveFiles.Describe(_gptBefore)}; " +
                $"parent folders before save [{folderSummary}]; real GPO baseline " +
                (gpoComplete ? $"digest {_gpoBefore!.Digest}." : $"incomplete: {gpoError ?? "unreadable entries"}."));
            if (!ok)
            {
                return false;
            }

            if (!_gptBefore.Exists)
            {
                Inconclusive = $"gpt.ini is absent under '{GpoGuard.RealRoot}', so the version bump cannot be proven. No edit was attempted.";
                E2EResults.Note(Prefix + "inconclusive", Inconclusive);
                return false;
            }

            return true;
        }

        private bool ReadBeforeEffective()
        {
            _effectiveBefore = ReadEffective(_family);
            Evidence.EffectiveBefore = _effectiveBefore.Display;
            bool ok = _effectiveBefore.Value is { } value && IsSupported(_family, value);
            Record("effective-before", ok,
                ok
                    ? $"Effective value is '{_effectiveBefore.Display}' ({_effectiveBefore.Detail})."
                    : $"The effective value is unavailable or unsupported; no edit was attempted. {_effectiveBefore.Detail}");
            return ok;
        }

        private bool CheckNotConfiguredLocally()
        {
            string text = LiveSaveFiles.Text(_settingBefore!.Bytes);
            bool configured = _family == LiveFamily.Account
                ? LiveSaveFiles.IniEntries(text).Any(entry =>
                    entry.Section.Equals(SystemAccessSection, StringComparison.OrdinalIgnoreCase) &&
                    entry.Key.Equals(PasswordHistoryKey, StringComparison.OrdinalIgnoreCase))
                : LiveSaveFiles.CsvLines(text).Any(line => LiveSaveFiles.IsRowFor(line, AuditCredentialValidationGuid));
            if (configured)
            {
                Inconclusive = _family == LiveFamily.Account
                    ? $"{PasswordHistoryKey} is already configured in the local security template, so this case would replace a user value. No edit was attempted."
                    : $"The local audit.csv already has a row for {AuditCredentialValidationGuid}, so this case would replace a user value. No edit was attempted.";
                E2EResults.Note(Prefix + "inconclusive", Inconclusive);
                return false;
            }

            return true;
        }

        private void DriveApplication()
        {
            uint effective = _effectiveBefore!.Value!.Value;
            uint target = _family == LiveFamily.Account ? effective : AuditTargetSetting(effective);
            Evidence.AttemptedValue = _family == LiveFamily.Account
                ? target.ToString(CultureInfo.InvariantCulture)
                : $"{AuditDisplay(target)} (setting value {target})";

            _run = SecpolRun.OpenShipping(Evidence.ShipExecutable, _config.DataRootFor("secpol-live-save-" + Slug));
            if (_family == LiveFamily.Account)
            {
                DriveAccount(_run, target);
            }
            else
            {
                DriveAudit(_run, target);
            }
        }

        private void DriveAccount(SecpolRun run, uint target)
        {
            bool opened = run.OpenPasswordPolicy() && run.WaitForRowsContaining(PasswordHistoryRow, DialogTimeout);
            bool sheet = opened && run.SelectPolicyRow(PasswordHistoryRow) && run.ClickProperties() &&
                run.WaitForDialog(PasswordHistoryInput, DialogTimeout);
            Record("app.sheet-open", sheet, $"Password Policy opened={opened}; Enforce password history sheet opened={sheet}.");
            bool staged = sheet && StageAfterAnotherValue(
                run,
                value => run.SetDialogValue(PasswordHistoryInput, value.ToString(CultureInfo.InvariantCulture)),
                target == 0 ? 1 : target - 1,
                target);
            ApplyAndClose(run, staged);
        }

        private void DriveAudit(SecpolRun run, uint target)
        {
            bool opened = run.OpenAdvancedAuditGroup(AuditGroup) && run.SelectPolicyRow(AuditCaption) &&
                run.ClickProperties() && run.WaitForDialog(AuditChoice, DialogTimeout);
            Record("app.sheet-open", opened, $"Advanced Audit group '{AuditGroup}', row '{AuditCaption}' sheet opened={opened}.");
            bool staged = opened && StageAfterAnotherValue(
                run,
                value => run.SetDialogEnum(AuditChoice, AuditDisplay(value)),
                target == 1 ? 2u : 1u,
                target);
            ApplyAndClose(run, staged);
        }

        /// <summary>
        /// The sheet starts with the value under test, so staging it alone is no edit. Another allowed value goes first
        /// and is never applied. The wait lets the sheet see it before the next one.
        /// </summary>
        private static bool StageAfterAnotherValue(SecpolRun run, Func<uint, bool> stage, uint other, uint target) =>
            stage(other) &&
            ControlTestSupport.WaitUntil(() => run.DialogButtonEnabled(ApplyButton), DialogTimeout) &&
            stage(target);

        private void ApplyAndClose(SecpolRun run, bool staged)
        {
            if (!staged)
            {
                Evidence.ApplyEnabled = null;
                Record("app.draft-staged", false, "The draft value was not staged, so Apply was not invoked.");
                CloseDialogIfOpen(run);
                return;
            }

            bool enabled = run.DialogButtonEnabled(ApplyButton);
            Evidence.ApplyEnabled = enabled;
            Record("app.apply-enabled", enabled, $"Apply enabled after the draft was staged={enabled}.");
            if (enabled)
            {
                bool clicked = run.ClickDialogButton(ApplyButton);
                bool applied = clicked && run.WaitForDialogStatus(AppliedStatus, StatusTimeout);
                Evidence.ApplyStatus = run.DialogStatus;
                Record("app.applied", applied, $"Apply invoked={clicked}; status='{Evidence.ApplyStatus}'.");
            }

            CloseDialogIfOpen(run);
        }

        private void CloseDialogIfOpen(SecpolRun run)
        {
            bool open = run.WaitForDialog(CancelButton, TimeSpan.FromMilliseconds(150));
            bool closed = !open || (run.ClickDialogButton(CancelButton) && run.WaitForDialogGone(StatusControl, DialogTimeout));
            Record("app.dialog-closed", closed, closed ? "No property sheet is left open." : "A property sheet is still open after Cancel.");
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
                Record("app.closed", true, "The shipping application was closed.");
            }
            catch (Exception error)
            {
                Record("app.closed", false, $"{error.GetType().Name}: {error.Message}");
            }
        }

        private void VerifyAfterSave()
        {
            LiveFileSnapshot after = LiveSaveFiles.Capture(SettingPath);
            LiveFileSnapshot gptAfter = LiveSaveFiles.Capture(GptPath);
            Evidence.SettingAfterSave = LiveSaveFiles.Evidence(after);
            Evidence.GptIniAfterSave = LiveSaveFiles.Evidence(gptAfter);
            for (int index = 0; index < Evidence.ParentFolders.Count; index++)
            {
                Evidence.ParentFolders[index] = Evidence.ParentFolders[index] with
                {
                    ExistsAfterSave = Directory.Exists(Evidence.ParentFolders[index].Path),
                };
            }

            if (_family == LiveFamily.Account)
            {
                VerifyAccountWrite(after);
            }
            else
            {
                VerifyAuditWrite(after);
            }

            VerifyGptIni(gptAfter);

            EffectiveRead afterRead = ReadEffective(_family);
            Evidence.EffectiveAfter = afterRead.Display;
            bool unchanged = afterRead.Value is not null && afterRead.Value == _effectiveBefore!.Value;
            Record("effective-unchanged", unchanged,
                $"Effective before='{_effectiveBefore!.Display}', after='{afterRead.Display}'; {afterRead.Detail}");
        }

        private void VerifyAccountWrite(LiveFileSnapshot after)
        {
            LiveFileSnapshot before = _settingBefore!;
            uint value = _effectiveBefore!.Value!.Value;
            var expected = new IniEntry(SystemAccessSection, PasswordHistoryKey, value.ToString(CultureInfo.InvariantCulture));
            IReadOnlyList<IniEntry> beforeEntries = LiveSaveFiles.IniEntries(LiveSaveFiles.Text(before.Bytes));
            IReadOnlyList<IniEntry> afterEntries = LiveSaveFiles.IniEntries(LiveSaveFiles.Text(after.Bytes));
            IniEntry[] added = afterEntries.Except(beforeEntries).ToArray();
            IniEntry[] removed = beforeEntries.Except(afterEntries).ToArray();
            IniEntry[] unexpected = added
                .Where(entry => !entry.Equals(expected) && (before.Exists || entry.Section is not ("Unicode" or "Version")))
                .ToArray();

            Evidence.ObservedAddedEntries.AddRange(added.Select(entry => $"[{entry.Section}] {entry.Key} = {entry.Value}"));
            Evidence.ObservedRemovedEntries.AddRange(removed.Select(entry => $"[{entry.Section}] {entry.Key} = {entry.Value}"));
            Evidence.ObservedWrite = added.Contains(expected);
            bool exact = after.Exists && added.Contains(expected) && unexpected.Length == 0 && removed.Length == 0;
            Record("write.exact-entry", exact,
                $"Expected [{SystemAccessSection}] {PasswordHistoryKey} = {value}. Added={added.Length}, removed={removed.Length}, unexpected added={unexpected.Length}; " +
                $"setting file {LiveSaveFiles.Describe(after)}.");
        }

        private void VerifyAuditWrite(LiveFileSnapshot after)
        {
            LiveFileSnapshot before = _settingBefore!;
            uint setting = AuditTargetSetting(_effectiveBefore!.Value!.Value);
            IReadOnlyList<string> beforeLines = LiveSaveFiles.CsvLines(LiveSaveFiles.Text(before.Bytes));
            IReadOnlyList<string> afterLines = LiveSaveFiles.CsvLines(LiveSaveFiles.Text(after.Bytes));
            string[] added = afterLines.Except(beforeLines).ToArray();
            string[] removed = beforeLines.Except(afterLines).ToArray();
            string[] targetRows = added.Where(line => LiveSaveFiles.IsRowFor(line, AuditCredentialValidationGuid)).ToArray();
            bool headersOk = added.All(line =>
                LiveSaveFiles.IsRowFor(line, AuditCredentialValidationGuid) ||
                (!before.Exists && LiveSaveFiles.IsAuditHeader(line)));
            bool rowOk = targetRows.Length == 1 && RowMatches(targetRows[0], setting);

            Evidence.ObservedAddedEntries.AddRange(added);
            Evidence.ObservedRemovedEntries.AddRange(removed);
            Evidence.ObservedWrite = targetRows.Length > 0;
            bool exact = after.Exists && removed.Length == 0 && headersOk && rowOk;
            Record("write.exact-entry", exact,
                $"Expected one System row for {AuditCredentialValidationGuid} with setting value {setting}; " +
                $"added lines={added.Length}, removed lines={removed.Length}, target rows={targetRows.Length}, row matches={rowOk}; " +
                $"setting file {LiveSaveFiles.Describe(after)}.");
        }

        private static bool RowMatches(string line, uint setting)
        {
            string[] fields = LiveSaveFiles.CsvFields(line);
            return fields.Length >= 7 &&
                fields[1].Equals("System", StringComparison.OrdinalIgnoreCase) &&
                fields[2].Equals(AuditSubcategory, StringComparison.OrdinalIgnoreCase) &&
                fields[4].Equals(AuditInclusionName(setting), StringComparison.OrdinalIgnoreCase) &&
                fields[5].Length == 0 &&
                fields[6] == setting.ToString(CultureInfo.InvariantCulture);
        }

        private void VerifyGptIni(LiveFileSnapshot gptAfter)
        {
            string beforeText = LiveSaveFiles.Text(_gptBefore!.Bytes);
            string afterText = LiveSaveFiles.Text(gptAfter.Bytes);
            uint? versionBefore = LiveSaveFiles.GptVersion(beforeText);
            uint? versionAfter = LiveSaveFiles.GptVersion(afterText);
            bool extensionPresent = LiveSaveFiles.GeneralValue(afterText, "gPCMachineExtensionNames")
                .Contains(CseGuid, StringComparison.OrdinalIgnoreCase);
            bool bumped = versionBefore is { } before && versionAfter is { } after && after > before;

            Evidence.GptVersionBefore = versionBefore?.ToString(CultureInfo.InvariantCulture) ?? "unreadable";
            Evidence.GptVersionAfter = versionAfter?.ToString(CultureInfo.InvariantCulture) ?? "unreadable";
            Evidence.GptExtensionPresent = extensionPresent;
            Record("gpt-ini", bumped && extensionPresent,
                $"gpt.ini Version {Evidence.GptVersionBefore} -> {Evidence.GptVersionAfter} (must increase); " +
                $"machine extension names contain {CseGuid}={extensionPresent}.");
        }

        private void RestoreAndCompare()
        {
            if (_settingBefore is null || _gptBefore is null)
            {
                Evidence.RestoreActions.Add("No snapshot was taken, so no file was read or changed by this case.");
                return;
            }

            RestoreFile(_settingBefore, "setting file");
            RestoreFile(_gptBefore, "gpt.ini");
            foreach (LiveFolderEvidence folder in Evidence.ParentFolders.Where(item => !item.ExistedBefore).Reverse())
            {
                string action;
                try
                {
                    action = LiveSaveFiles.RemoveFolderIfEmpty(folder.Path);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    action = $"FAILED {error.GetType().Name}: {error.Message}";
                }

                Evidence.RestoreActions.Add($"folder {folder.Path}: {action}");
            }

            bool actionsClean = Evidence.RestoreActions.All(action =>
                !action.Contains("FAILED", StringComparison.Ordinal) && !action.Contains("left in place", StringComparison.Ordinal));
            Record("restore.actions", actionsClean,
                actionsClean ? "Every restore action completed without a failure or a folder left in place." : string.Join("; ", Evidence.RestoreActions));

            bool settingBytes = LiveSaveFiles.MatchesSnapshot(_settingBefore, out string settingDetail);
            bool gptBytes = LiveSaveFiles.MatchesSnapshot(_gptBefore, out string gptDetail);
            Evidence.SettingRestored = LiveSaveFiles.Evidence(LiveSaveFiles.Capture(SettingPath));
            Evidence.GptIniRestored = LiveSaveFiles.Evidence(LiveSaveFiles.Capture(GptPath));
            Record("restore.bytes", settingBytes && gptBytes,
                $"Independent reread after restore. Setting file: {settingDetail}. gpt.ini: {gptDetail}.");

            var folderProblems = new List<string>();
            for (int index = 0; index < Evidence.ParentFolders.Count; index++)
            {
                LiveFolderEvidence folder = Evidence.ParentFolders[index];
                bool existsNow = Directory.Exists(folder.Path);
                Evidence.ParentFolders[index] = folder with { ExistsAfterRestore = existsNow };
                if (existsNow != folder.ExistedBefore)
                {
                    folderProblems.Add($"{folder.Path} existed before={folder.ExistedBefore}, now={existsNow}");
                }
            }

            Record("restore.folders", folderProblems.Count == 0,
                folderProblems.Count == 0 ? "Every parent folder is back to its state before the save." : string.Join("; ", folderProblems));

            if (_effectiveBefore?.Value is not null)
            {
                EffectiveRead restored = ReadEffective(_family);
                Evidence.EffectiveRestored = restored.Display;
                bool same = restored.Value is not null && restored.Value == _effectiveBefore.Value;
                Record("restore.effective", same,
                    $"Effective before='{_effectiveBefore.Display}', after restore='{restored.Display}'; {restored.Detail}");
            }

            CompareGpoTree();
        }

        private void RestoreFile(LiveFileSnapshot before, string label)
        {
            bool matches = LiveSaveFiles.MatchesSnapshot(before, out string detail);
            if (matches)
            {
                Evidence.RestoreActions.Add($"{label}: already matches the snapshot, no write ({detail}).");
                return;
            }

            try
            {
                if (before.Exists)
                {
                    File.WriteAllBytes(before.Path, before.Bytes);
                    Evidence.RestoreActions.Add($"{label}: wrote the {before.Bytes.Length} original bytes back.");
                }
                else
                {
                    File.Delete(before.Path);
                    Evidence.RestoreActions.Add($"{label}: deleted the file that was absent before the save.");
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Evidence.RestoreActions.Add($"{label}: FAILED {error.GetType().Name}: {error.Message}");
            }
        }

        private void CompareGpoTree()
        {
            if (_gpoBefore is null)
            {
                return;
            }

            GpoGuard.Snapshot? after = SecpolElevatedReadOnlyTests.TryCaptureGpo(out string? error);
            IReadOnlyList<string> differences = after is null
                ? [$"after capture failed: {error}"]
                : GpoGuard.Compare(_gpoBefore, after);
            Evidence.GpoDigestAfter = after?.Digest;
            Evidence.GpoDifferences.AddRange(differences);
            Record("gpo-tree", after is not null && differences.Count == 0,
                differences.Count == 0
                    ? $"The real GPO tree is unchanged after restore: digest {_gpoBefore.Digest}."
                    : $"The real GPO tree differs after restore: {string.Join("; ", differences.Take(20))}.");
        }

        private void WriteArtifact()
        {
            try
            {
                string path = SecpolLiveSaveArtifacts.Write(_config, Evidence);
                Record("artifact", true, $"Wrote the live-save evidence to '{path}'.");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                Record("artifact", false, $"The live-save evidence could not be written: {error.GetType().Name}: {error.Message}");
            }
        }

        private void Record(string suffix, bool pass, string notes) => E2EResults.Record(Prefix + suffix, pass, notes);
    }
}
