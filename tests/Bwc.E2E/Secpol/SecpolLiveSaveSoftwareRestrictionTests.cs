using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using Bwc.E2E.Harness;
using Bwc.Gpo.Store;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Bwc.E2E.Secpol;

/// <summary>
/// Elevated, read-only visit of the Software Restriction Policies page of the shipping BwcSecpol.exe against the real
/// local software policy folder. The case proves that a machine with no local Software Restriction Policy is offered no
/// write: the page renders its undefined state and every command that would author a policy is absent or disabled. It
/// makes no edit, so it writes nothing and restores nothing, and the folder comparison and the run level guard still
/// run. Failure modes: docs/failure-modes/secpol-live-save-registry-pol.md, cases 4 to 6, 24 to 28, 31 to 34, 37, and 38.
/// </summary>
[TestClass]
public sealed class SecpolLiveSaveSoftwareRestrictionTests
{
    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("Elevated")]
    [TestCategory("E2EOnly")]
    public void SecpolLiveSave_SoftwareRestrictionUndefinedPolicyOffersNoWrite()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var liveCase = new UndefinedSoftwareRestrictionLiveCase(GuiGate.Config);
        liveCase.Run();

        IReadOnlyList<string> failures = liveCase.FailuresSinceStart;
        Assert.AreEqual(
            0,
            failures.Count,
            $"Elevated Software Restriction read-only case failed:{Environment.NewLine}" +
            string.Join(Environment.NewLine, failures));
        if (liveCase.Inconclusive is { } reason)
        {
            Assert.Inconclusive(reason);
        }
    }
}

/// <summary>
/// One run of the undefined Software Restriction Policies case. Every step records its checks and its evidence, and Run
/// never throws, so the artifact is always written.
/// </summary>
internal sealed class UndefinedSoftwareRestrictionLiveCase
{
    private const string PageCaption = "Software Restriction Policies";
    private const string DefaultLevelRow = "Default security level";
    private const string TransparentRow = "Transparent enforcement";
    private const string UndefinedStatus = "No Software Restriction Policies Defined";
    private const string NoLocalOverride = "No local GPO override";
    private const string SrpRecordKeyPrefix = @"Software\Policies\Microsoft\Windows\Safer";
    private const string RegistryKeyPath = @"SOFTWARE\Policies\Microsoft\Windows\Safer\CodeIdentifiers";
    private const string DataRootName = "secpol-live-save-srp-readonly";
    private const int NativeSettleSeconds = 30;
    private const string NotRunReason =
        "not-run: the case stopped before the shipping application was launched, so nothing was edited";

    private static readonly string[] WriteCommands =
    [
        "SecpolSoftwareRestrictionCreate",
        "SecpolSoftwareRestrictionNewPathRule",
        "SecpolSoftwareRestrictionNewHashRule",
        "SecpolSoftwareRestrictionNewZoneRule",
    ];

    private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PageTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan NativeSettleTimeout = TimeSpan.FromSeconds(NativeSettleSeconds);

    private readonly E2EConfig _config;
    private readonly int _checkStart;
    private LiveGpoTreeSnapshot? _treeBefore;
    private GpoGuard.Snapshot? _gpoBefore;
    private LiveFileSnapshot? _policyFileBefore;
    private PolFileContent? _policyBefore;
    private SrpRegistrySnapshot? _registryBefore;
    private uint _expectedDefaultLevel;
    private string _expectedDefaultName = string.Empty;
    private SecpolRun? _run;
    private bool _editStarted;

    internal UndefinedSoftwareRestrictionLiveCase(E2EConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
        _checkStart = E2EResults.CheckCount;
        PolicyRoot = GpoGuard.RealRoot;
        PolicyPath = GpoFileNames.PolPath(PolicyRoot, GpoSide.Machine);
        PolicyRelative = Path.GetRelativePath(PolicyRoot, PolicyPath);
        Evidence = new LiveCaseEvidence(Slug, config.RunId, DateTimeOffset.UtcNow);
    }

    internal string Slug => "software-restriction-undefined";

    internal string Prefix => "secpol.live-save.srp.";

    internal string PolicyRoot { get; }

    internal string PolicyPath { get; }

    internal string PolicyRelative { get; }

    internal LiveCaseEvidence Evidence { get; }

    /// <summary>Set when the case stops before the page is opened because a precondition is not met.</summary>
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
            CompareAfterCase();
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

        Evidence.Sandbox.Add($"ship executable: {gates.ShipExecutable}");
        if (!TakeSnapshot() || !CheckPreconditions())
        {
            return;
        }

        VisitPage(gates.ShipExecutable);
    }

    private bool TakeSnapshot()
    {
        _treeBefore = LiveGpoTreeSnapshot.Capture(PolicyRoot);
        _gpoBefore = SecpolElevatedReadOnlyTests.TryCaptureGpo(out string? gpoError);
        bool guardComplete = _gpoBefore is not null && SecpolElevatedReadOnlyTests.IsCompleteSnapshot(_gpoBefore);
        bool treeComplete = _treeBefore.Complete && _treeBefore.Exists;
        _policyFileBefore = LiveSaveFiles.Capture(PolicyPath);
        _policyBefore = PolFileReader.Read(PolicyPath);
        _registryBefore = SoftwareRestrictionPolicyRegistry.Capture();

        Evidence.GpoTreeActions.Add($"policy folder: {_treeBefore.Describe}; complete={_treeBefore.Complete}");
        Evidence.GpoTreeActions.Add(
            "policy folder baseline: " +
            (guardComplete ? $"digest {_gpoBefore!.Digest}" : $"incomplete, {gpoError ?? "unreadable entries"}"));
        Evidence.PolFileRecords.Add("before the case: " + Describe(_policyBefore));
        Evidence.RegistryActions.Add($"before the case: {_registryBefore.Describe}");

        string detail =
            $"Policy folder {_treeBefore.Describe}; complete={_treeBefore.Complete}; run level baseline " +
            (guardComplete ? $"digest {_gpoBefore!.Digest}; " : $"incomplete ({gpoError ?? "unreadable entries"}); ") +
            $"policy file {LiveSaveFiles.Describe(_policyFileBefore)} holding {Describe(_policyBefore)}; " +
            $"Software Restriction registry {_registryBefore.Describe}.";

        if (!treeComplete)
        {
            Evidence.Problems.AddRange(_treeBefore.Problems);
            return EndInconclusive(
                "snapshot",
                "The policy folder snapshot is incomplete or absent, so an unchanged tree cannot be proven and the page " +
                $"is not opened. {detail}");
        }

        if (!guardComplete)
        {
            return EndInconclusive(
                "snapshot",
                "The run level policy folder baseline is incomplete, so the tree comparison after the visit cannot be " +
                $"proven and the page is not opened. {detail}");
        }

        if (!_policyBefore.Valid)
        {
            return EndInconclusive(
                "snapshot",
                "The machine policy file does not parse, so the records before the case are unknown and the page is not " +
                $"opened. {detail}");
        }

        if (!_registryBefore.Readable)
        {
            return EndInconclusive(
                "snapshot",
                "The Software Restriction registry key could not be read, so a baseline for the read-only comparison is " +
                $"unavailable and the page is not opened. {detail}");
        }

        Record("snapshot", true, detail);
        return true;
    }

    private bool CheckPreconditions()
    {
        PolFileRecord[] srpRecords = _policyBefore!.Records.Where(IsSrpRecord).ToArray();
        Evidence.PolFileRecords.Add($"Software Restriction records before the case: {srpRecords.Length}");
        if (srpRecords.Length > 0)
        {
            return EndInconclusive(
                "precondition.no-local-policy",
                $"The machine policy file already holds {srpRecords.Length} Software Restriction record(s), such as " +
                $"'{srpRecords[0].Describe}', so a local policy is defined and the page is not opened.");
        }

        bool stockDefault = _registryBefore!.IsStockDefault;
        if (_registryBefore.Defined && !stockDefault)
        {
            return EndInconclusive(
                "precondition.no-local-policy",
                $"The registry policy key '{RegistryKeyPath}' already holds {_registryBefore.Values.Count} value(s) and " +
                $"{_registryBefore.RuleKeys.Count} key(s), such as '{_registryBefore.FirstEntry}', so a local policy is " +
                "defined and the page is not opened.");
        }

        string registryState = stockDefault
            ? $"present with only the Windows stock default ({_registryBefore.DescribeStockDefault}) and no key"
            : _registryBefore.Exists ? "present with no value and no key" : "absent";
        if (stockDefault)
        {
            Evidence.RegistryActions.Add($"accepted as the Windows stock default, not a policy: {_registryBefore.DescribeStockDefault}");
        }

        Record(
            "precondition.no-local-policy",
            true,
            $"The machine policy file holds {_policyBefore.Records.Count} record(s) and no Software Restriction record, " +
            $"and '{RegistryKeyPath}' is {registryState}, so no Software Restriction Policy is defined locally.");
        return CheckDefaultLevel();
    }

    private bool CheckDefaultLevel()
    {
        SaferDefaultLevel native = SaferMachineDefaultLevel.Read();
        if (native.Problem is not null || native.Level is not { } level)
        {
            return EndInconclusive(
                "precondition.default-level",
                $"The machine default level could not be read natively ({native.Problem ?? "no level returned"}), so the " +
                "effective column cannot be judged and the page is not opened.");
        }

        string? name = SaferMachineDefaultLevel.DisplayName(level);
        if (name is null)
        {
            return EndInconclusive(
                "precondition.default-level",
                $"The machine default level is 0x{level:X8}, which is none of 0x00040000, 0x00020000, or 0x00000000, so no " +
                "display name is known for it and the page is not opened.");
        }

        _expectedDefaultLevel = level;
        _expectedDefaultName = name;
        Evidence.Sandbox.Add($"native machine default level: raw 0x{level:X8}, expected effective name '{name}'");
        Record(
            "precondition.default-level",
            true,
            $"SaferGetPolicyInformation reports the machine default level 0x{level:X8}, so the effective column must " +
            $"contain '{name}'.");
        return true;
    }

    private void VisitPage(string shipExecutable)
    {
        _editStarted = true;
        SecpolRun run = SecpolRun.OpenShipping(shipExecutable, _config.DataRootFor(DataRootName));
        _run = run;
        bool opened = run.OpenSoftwareRestriction();
        bool snapshotReady = opened && run.WaitForSoftwareRestrictionNoPolicySnapshot(PageTimeout, _expectedDefaultName);
        string title = run.PageTitle;
        string status = run.PageStatus;
        IReadOnlyList<string> rows = run.ListRows();
        string configured = run.ListCellValue(DefaultLevelRow, 1);
        string effective = run.ListCellValue(DefaultLevelRow, 2);
        Evidence.Sandbox.Add($"page title '{title}'; status '{status}'");
        Evidence.Sandbox.Add($"rows=[{string.Join(" | ", rows)}]");
        Evidence.Sandbox.Add($"default security level: configured '{configured}', effective '{effective}'");

        bool pageRendered = opened &&
            string.Equals(title, PageCaption, StringComparison.Ordinal) &&
            rows.Contains(DefaultLevelRow, StringComparer.Ordinal) &&
            rows.Contains(TransparentRow, StringComparer.Ordinal);
        Record(
            "app.page-open",
            pageRendered,
            $"The '{PageCaption}' page was reached={opened}; the undefined snapshot became ready={snapshotReady}; " +
            $"title='{title}'; rows=[{string.Join(" | ", rows)}]; status='{status}'.");
        if (!pageRendered)
        {
            Evidence.Problems.Add($"The '{PageCaption}' page of the shipping application was not rendered.");
            CloseApplication();
            return;
        }

        bool undefinedState = snapshotReady &&
            status.Contains(UndefinedStatus, StringComparison.OrdinalIgnoreCase) &&
            configured.Equals(NoLocalOverride, StringComparison.OrdinalIgnoreCase) &&
            effective.Contains(_expectedDefaultName, StringComparison.OrdinalIgnoreCase);
        Record(
            "app.undefined-state",
            undefinedState,
            $"The page must report the undefined state. Snapshot ready={snapshotReady}; Status='{status}' names '{UndefinedStatus}'=" +
            $"{status.Contains(UndefinedStatus, StringComparison.OrdinalIgnoreCase)}; configured '{configured}' is " +
            $"'{NoLocalOverride}'={configured.Equals(NoLocalOverride, StringComparison.OrdinalIgnoreCase)}; native default " +
            $"level 0x{_expectedDefaultLevel:X8}, effective '{effective}' names '{_expectedDefaultName}'=" +
            $"{effective.Contains(_expectedDefaultName, StringComparison.OrdinalIgnoreCase)}.");

        var offered = new List<string>();
        var states = new List<string>();
        foreach (string command in WriteCommands)
        {
            bool visible = run.SoftwareRestrictionCommandVisible(command);
            bool enabled = run.SoftwareRestrictionCommandEnabled(command);
            states.Add($"{command}: visible={visible}, enabled={enabled}");
            if (visible && enabled)
            {
                offered.Add(command);
            }
        }

        Evidence.Sandbox.Add("commands: " + string.Join("; ", states));
        bool noWriteOffered = undefinedState && offered.Count == 0;
        Record(
            "read-only.no-write-offered",
            noWriteOffered,
            "Every command that would author a local Software Restriction Policy must be absent or disabled while the " +
            $"policy is undefined, and the undefined state must be rendered={undefinedState}. " +
            $"Present and enabled=[{string.Join(", ", offered)}]; observed [{string.Join("; ", states)}].");
        if (offered.Count > 0)
        {
            Evidence.Problems.Add($"The page offered {offered.Count} enabled write command(s): {string.Join(", ", offered)}.");
        }

        CloseApplication();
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
            Record("app.closed", true, "The shipping application was closed before the comparison.");
        }
        catch (Exception error)
        {
            Record("app.closed", false, $"{error.GetType().Name}: {error.Message}");
        }
    }

    private void CompareAfterCase()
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

        Evidence.RestoreActions.Add(
            "no restore: the case makes no edit and writes nothing, so it holds no state to put back and repairs nothing.");
        Evidence.RestoreResult = "not-run: the case wrote nothing";
        Record(
            "restore.not-needed",
            true,
            "The case invokes no command of the page, so no write was attempted and nothing is restored. The folder is " +
            "compared with the snapshot instead.");

        ComparePolicyFile();
        CompareRegistry();
        CompareTree();
        ComparePolicyFolder();
    }

    private void ComparePolicyFile()
    {
        if (_policyFileBefore is null || _policyBefore is null)
        {
            Record("read-only.policy-file", false,
                "The machine policy file baseline (bytes or records) was never read, so it cannot be compared.");
            return;
        }

        bool bytes = LiveSaveFiles.MatchesSnapshot(_policyFileBefore, out string bytesDetail);
        PolFileContent now = PolFileReader.Read(PolicyPath);
        (IReadOnlyList<PolFileRecord> added, IReadOnlyList<PolFileRecord> removed) = CompareRecords(_policyBefore, now);
        bool records = now.Valid && added.Count == 0 && removed.Count == 0;
        Evidence.PolFileRecords.Add("after the case: " + Describe(now));
        Record(
            "read-only.policy-file",
            bytes && records,
            $"The machine policy file must keep its bytes because the case writes nothing. Before " +
            $"{LiveSaveFiles.Describe(_policyFileBefore)}; now {bytesDetail}. Records: {_policyBefore.Records.Count} " +
            $"before, {now.Records.Count} now; added=[{DescribeRecords(added)}]; removed=[{DescribeRecords(removed)}].");
    }

    private void CompareRegistry()
    {
        if (_registryBefore is null)
        {
            Evidence.RegistryRestore = "FAILED: the registry baseline was never captured";
            Record("read-only.registry", false,
                $"The '{RegistryKeyPath}' baseline was never captured, so it cannot be compared.");
            return;
        }

        SrpRegistrySnapshot before = _registryBefore;
        SrpRegistrySnapshot now = WaitForRegistry(before.Digest, NativeSettleTimeout);
        bool same = now.Readable && string.Equals(now.Digest, before.Digest, StringComparison.Ordinal);
        Evidence.RegistryActions.Add($"after the case: {now.Describe}; matches the snapshot={same}");
        Evidence.RegistryRestore = same
            ? $"the key equals the snapshot: {before.Describe}"
            : $"FAILED: the key differs from the snapshot: before {before.Describe}, now {now.Describe}";
        Record(
            "read-only.registry",
            same,
            $"'{RegistryKeyPath}' must equal the snapshot because the case writes no registry value and no command of " +
            $"the page was invoked. Before {before.Describe}; now {now.Describe} (waited up to {NativeSettleSeconds} " +
            $"seconds); digests {(same ? "match" : "differ")}.");
    }

    private static SrpRegistrySnapshot WaitForRegistry(string expectedDigest, TimeSpan timeout)
    {
        SrpRegistrySnapshot latest = SoftwareRestrictionPolicyRegistry.Capture();
        DateTime deadline = DateTime.UtcNow + timeout;
        while (latest.Readable && !string.Equals(latest.Digest, expectedDigest, StringComparison.Ordinal) &&
            DateTime.UtcNow < deadline)
        {
            Thread.Sleep(1000);
            latest = SoftwareRestrictionPolicyRegistry.Capture();
        }

        return latest;
    }

    private void CompareTree()
    {
        if (_treeBefore is null)
        {
            Record("read-only.tree", false, "The policy folder baseline was never captured, so it cannot be compared.");
            return;
        }

        LiveGpoTreeSnapshot now = LiveGpoTreeSnapshot.Capture(PolicyRoot);
        IReadOnlyList<string> differences = _treeBefore.CompareWith(now);
        Evidence.GpoTreeActions.Add($"after the case: digest {now.Digest}, {differences.Count} difference(s)");
        Evidence.GpoDifferences.AddRange(differences);
        Record(
            "read-only.tree",
            differences.Count == 0,
            $"The policy folder must be unchanged by a case that writes nothing; '{PolicyRelative}' is the file the " +
            $"page would write. {now.Describe}; differences: " +
            $"{(differences.Count == 0 ? "none" : string.Join("; ", differences.Take(20)))}.");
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
        Evidence.GpoTreeActions.Add($"policy folder after the case: digest {after?.Digest ?? "unavailable"}");
        Evidence.GpoDifferences.AddRange(differences);
        Record(
            "gpo-tree",
            after is not null && differences.Count == 0,
            differences.Count == 0
                ? $"The real policy folder is unchanged after the case: digest {_gpoBefore.Digest}."
                : $"The real policy folder differs after the case: {string.Join("; ", differences.Take(20))}.");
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

    private static bool IsSrpRecord(PolFileRecord record) =>
        record.KeyPath.Equals(SrpRecordKeyPrefix, StringComparison.OrdinalIgnoreCase) ||
        record.KeyPath.StartsWith(SrpRecordKeyPrefix + "\\", StringComparison.OrdinalIgnoreCase);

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

    private bool EndInconclusive(string suffix, string reason)
    {
        Inconclusive = reason;
        E2EResults.Note(Prefix + suffix + ".inconclusive", reason);
        return false;
    }

    private void Record(string suffix, bool pass, string notes) => E2EResults.Record(Prefix + suffix, pass, notes);
}

/// <summary>One value below the machine Software Restriction policy key, with the key path it was read from.</summary>
internal sealed record SrpRegistryValue(string OwnerPath, string Name, RegistryValueKind Kind, string Digest, string DataHex);

/// <summary>
/// The state of <c>HKLM\SOFTWARE\Policies\Microsoft\Windows\Safer\CodeIdentifiers</c>, read through the 64-bit view and
/// never written. Any value or any key below that path counts as defined, except the one Windows stock default: a single
/// <c>authenticodeenabled</c> value of exactly REG_DWORD 0 with no other value and no key.
/// </summary>
internal sealed record SrpRegistrySnapshot(
    bool Exists,
    IReadOnlyList<string> RuleKeys,
    IReadOnlyList<SrpRegistryValue> Values,
    string? Error)
{
    internal bool Readable => Error is null;

    /// <summary>True when any value or any key below the policy key is present.</summary>
    internal bool Defined => RuleKeys.Count > 0 || Values.Count > 0;

    /// <summary>
    /// True only for the Windows stock default: the key exists and holds exactly one value, named
    /// <c>authenticodeenabled</c> ignoring case, read as REG_DWORD with 4 bytes of data equal to 0, and no subkey.
    /// </summary>
    internal bool IsStockDefault =>
        Readable && Exists && RuleKeys.Count == 0 && Values.Count == 1 &&
        Values[0] is { OwnerPath: "", Kind: RegistryValueKind.DWord, DataHex: "00000000" } value &&
        value.Name.Equals(StockDefaultValueName, StringComparison.OrdinalIgnoreCase);

    internal const string StockDefaultValueName = "authenticodeenabled";

    /// <summary>The stock default value as read, so the precondition and the evidence name what was accepted.</summary>
    internal string DescribeStockDefault => Values.Count == 1
        ? $"value '{Values[0].Name}', kind {Values[0].Kind}, data 0x{Values[0].DataHex}"
        : "no single value";

    /// <summary>The first entry the describe line names, so the reason a page is not opened is concrete.</summary>
    internal string FirstEntry => RuleKeys.Count > 0 ? RuleKeys[0] : Values.Count > 0 ? Values[0].Name : string.Empty;

    internal string Digest => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(DigestText())));

    internal string Describe => Error is not null
        ? "unreadable: " + Error
        : $"key {(Exists ? "present" : "absent")}, {RuleKeys.Count} key(s), {Values.Count} value(s), digest " +
            $"{(Readable ? Digest[..16] : "unavailable")}";

    private string DigestText() => string.Join(
        "\n",
        RuleKeys.Select(key => "key|" + key.ToLowerInvariant()).Concat(Values.Select(value =>
            string.Join('|', "value", value.OwnerPath.ToLowerInvariant(), value.Name.ToLowerInvariant(),
                ((int)value.Kind).ToString(CultureInfo.InvariantCulture), value.Digest))));
}

/// <summary>
/// The test's own read of the machine Software Restriction policy key. It calls no product code, opens the key read
/// only, and reports the exception type, so an absent key is never mistaken for an unreadable one.
/// </summary>
internal static class SoftwareRestrictionPolicyRegistry
{
    private const string KeyPath = @"SOFTWARE\Policies\Microsoft\Windows\Safer\CodeIdentifiers";
    private const int MaximumKeys = 512;
    private const int MaximumDepth = 8;

    internal static SrpRegistrySnapshot Capture()
    {
        try
        {
            using RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? key = root.OpenSubKey(KeyPath, writable: false);
            if (key is null)
            {
                return new SrpRegistrySnapshot(false, [], [], null);
            }

            var keys = new List<string>();
            var values = new List<SrpRegistryValue>();
            var problems = new List<string>();
            Walk(key, string.Empty, keys, values, problems);
            if (problems.Count != 0)
            {
                return new SrpRegistrySnapshot(true, keys, values, string.Join("; ", problems));
            }

            return new SrpRegistrySnapshot(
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
            return new SrpRegistrySnapshot(false, [], [], $"{error.GetType().Name}: {error.Message}");
        }
    }

    private static void Walk(
        RegistryKey key,
        string relative,
        List<string> keys,
        List<SrpRegistryValue> values,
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

    private static void ReadValues(RegistryKey key, string relative, List<SrpRegistryValue> values)
    {
        foreach (string name in key.GetValueNames().OrderBy(item => item, StringComparer.OrdinalIgnoreCase))
        {
            object? data = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            RegistryValueKind kind = key.GetValueKind(name);
            byte[] canonical = Canonical(data);
            values.Add(new SrpRegistryValue(
                relative,
                name,
                kind,
                Convert.ToHexString(SHA256.HashData(canonical)),
                Convert.ToHexString(canonical)));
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

/// <summary>The machine default level as the operating system reports it, or the reason it could not be read.</summary>
internal readonly record struct SaferDefaultLevel(uint? Level, string? Problem);

/// <summary>
/// The test's own read of the machine default Software Restriction level through <c>SaferGetPolicyInformation</c>. It
/// calls no product code, owns its declaration and its buffer, frees the buffer in every path, and reports a failure as
/// a problem string instead of throwing.
/// </summary>
internal static class SaferMachineDefaultLevel
{
    private const uint MachineScope = 1;
    private const uint DefaultLevelClass = 3;
    private const uint BufferBytes = 64;

    internal static SaferDefaultLevel Read()
    {
        nint buffer = 0;
        try
        {
            buffer = Marshal.AllocHGlobal((int)BufferBytes);
            if (!SaferGetPolicyInformation(MachineScope, DefaultLevelClass, BufferBytes, buffer, out uint returned, 0))
            {
                return new SaferDefaultLevel(null, $"SaferGetPolicyInformation failed with Win32 error {Marshal.GetLastWin32Error()}");
            }

            if (returned != sizeof(uint))
            {
                return new SaferDefaultLevel(null, $"SaferGetPolicyInformation returned {returned} byte(s) instead of 4");
            }

            return new SaferDefaultLevel(unchecked((uint)Marshal.ReadInt32(buffer)), null);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return new SaferDefaultLevel(null, $"{error.GetType().Name}: {error.Message}");
        }
        finally
        {
            if (buffer != 0)
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    /// <summary>The name the page renders for a default level, or null for a level the case does not know.</summary>
    internal static string? DisplayName(uint level) => level switch
    {
        0x40000 => "Unrestricted",
        0x20000 => "Basic User",
        0x0 => "Disallowed",
        _ => null,
    };

#pragma warning disable SYSLIB1054 // One advapi32 call does not justify LibraryImport plumbing.
    [DllImport("advapi32.dll", SetLastError = true, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SaferGetPolicyInformation(
        uint scopeId,
        uint informationClass,
        uint bufferSize,
        nint buffer,
        out uint returnedBytes,
        nint reserved);
#pragma warning restore SYSLIB1054
}
