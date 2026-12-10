using System.Globalization;
using System.IO;
using System.Text;
using Bwc.E2E.Harness;
using Bwc.Gpo.Store;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Bwc.E2E.Secpol;

/// <summary>
/// Self test of the shared live-case support, on folders and keys it builds under the run data root. No real policy folder
/// is named, no HKLM value is written, no window is opened, and nothing is launched. Each case records
/// <c>secpol.livecase.support.&lt;case&gt;</c>. Failure modes: docs/failure-modes/secpol-live-save.md, section
/// "Shared support", cases 16 to 33.
/// </summary>
[TestClass]
public sealed class SecpolLiveCaseSupportTests
{
    private const string Prefix = "secpol.livecase.support.";

    private const string Scope = "secpol-livecase-support";

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("Harness")]
    public void SecpolLiveCaseSupport_GatesStopACaseWithoutAFailedCheck()
    {
        int checkStart = E2EResults.CheckCount;
        LiveCaseGateResult result = LiveCaseGates.Record(GuiGate.Config, Prefix + "gates.");
        int failedBefore = E2EResults.FailedChecksSince(checkStart).Count;
        string[] expectedOrder =
        [
            "gate.elevated",
            "gate.marker",
            "gate.host-flavor",
            "gate.ship-publish",
            "gate.no-fixture-environment",
            "gate.runner-guard",
        ];

        E2EResults.Record(
            Prefix + "gates.ordered",
            result.Gates.Select(gate => gate.Id).SequenceEqual(expectedOrder),
            $"{result.Gates.Count} gates in order [{string.Join(", ", result.Gates.Select(gate => gate.Id))}].");
        E2EResults.Record(
            Prefix + "gates.inconclusive-consistent",
            result.Ready == (result.Failed is null) &&
                result.Ready == (result.Inconclusive is null) &&
                (result.Ready || result.Inconclusive == result.Failed!.Detail) &&
                result.ShipExecutable.EndsWith("BwcSecpol.exe", StringComparison.OrdinalIgnoreCase),
            $"ready={result.Ready}, failed gate={result.Failed?.Id ?? "none"}, reason='{result.Inconclusive ?? "none"}'.");
        E2EResults.Record(
            Prefix + "gates.no-failed-check",
            failedBefore == 0,
            $"{failedBefore} failed checks were recorded while the gates were evaluated: an unmet gate is a note, so an " +
            "unauthorized machine never reports a product failure.");
        E2EResults.Note(Prefix + "gates.lines", string.Join("; ", result.Lines));

        AssertNoFailures(checkStart, "gate");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("Harness")]
    public void SecpolLiveCaseSupport_GpoTreeSnapshotRestoresBytesAndFolders()
    {
        int checkStart = E2EResults.CheckCount;
        string scope = Path.Combine(
            GuiGate.Config.DataRootFor(Scope),
            "gpo-" + Guid.NewGuid().ToString("N")[..8]);
        string root = Path.Combine(scope, "store");
        string machineFolder = Path.Combine(root, "Machine");
        string auditFolder = Path.Combine(machineFolder, "Audit");
        string auditFile = Path.Combine(auditFolder, "settings.csv");
        string versionFile = Path.Combine(root, "version.ini");
        byte[] auditBytes = Encoding.Unicode.GetBytes("Machine Name,Subcategory\r\n");
        byte[] versionBytes = Encoding.Unicode.GetBytes("[General]\r\nVersion=1\r\n");
        byte[] addedBytes = [1, 2, 3, 4];
        try
        {
            Directory.CreateDirectory(auditFolder);
            File.WriteAllBytes(auditFile, auditBytes);
            File.WriteAllBytes(versionFile, versionBytes);

            LiveGpoTreeSnapshot before = LiveGpoTreeSnapshot.Capture(root);
            LiveGpoFile? audit = before.Find(Path.Combine("Machine", "Audit", "settings.csv"));
            E2EResults.Record(
                Prefix + "gpo.snapshot",
                before.Complete && before.Exists && before.Files.Count == 2 && before.Folders.Count == 2 &&
                    audit is not null && audit.Bytes.SequenceEqual(auditBytes),
                $"{before.Describe}; problems=[{string.Join("; ", before.Problems)}].");

            File.WriteAllBytes(versionFile, Encoding.Unicode.GetBytes("[General]\r\nVersion=2\r\n"));
            File.WriteAllBytes(Path.Combine(machineFolder, "added.bin"), addedBytes);
            File.Delete(auditFile);
            string createdFolder = Path.Combine(machineFolder, "Created");
            Directory.CreateDirectory(createdFolder);

            IReadOnlyList<string> differences = before.CompareWith(LiveGpoTreeSnapshot.Capture(root));
            bool added = differences.Any(line =>
                line.StartsWith("added: ", StringComparison.Ordinal) && line.Contains("added.bin", StringComparison.Ordinal));
            bool removed = differences.Any(line =>
                line.StartsWith("removed: ", StringComparison.Ordinal) && line.Contains("settings.csv", StringComparison.Ordinal));
            bool changed = differences.Any(line =>
                line.StartsWith("changed: ", StringComparison.Ordinal) && line.Contains("version.ini", StringComparison.Ordinal));
            bool folderAdded = differences.Any(line =>
                line.StartsWith("folder added: ", StringComparison.Ordinal) && line.Contains("Created", StringComparison.Ordinal));
            E2EResults.Record(
                Prefix + "gpo.differences",
                added && removed && changed && folderAdded,
                $"{differences.Count} differences: {string.Join("; ", differences)}.");

            IReadOnlyList<string> actions = before.Restore();
            bool auditBack = File.Exists(auditFile) && File.ReadAllBytes(auditFile).SequenceEqual(auditBytes);
            bool versionBack = File.Exists(versionFile) && File.ReadAllBytes(versionFile).SequenceEqual(versionBytes);
            bool addedGone = !File.Exists(Path.Combine(machineFolder, "added.bin"));
            bool createdGone = !Directory.Exists(createdFolder);
            bool keptFolders = Directory.Exists(machineFolder) && Directory.Exists(auditFolder);
            E2EResults.Record(
                Prefix + "gpo.restore-round-trip",
                auditBack && versionBack && addedGone && createdGone && keptFolders,
                $"audit restored={auditBack}, version restored={versionBack}, added file deleted={addedGone}, " +
                $"created folder deleted={createdGone}, pre-existing folders kept={keptFolders}.");
            E2EResults.Record(
                Prefix + "gpo.restore-actions",
                actions.Count > 0 && actions.All(action =>
                    !action.Contains("FAILED", StringComparison.Ordinal) &&
                    !action.Contains("left in place", StringComparison.Ordinal)),
                $"{actions.Count} actions: {string.Join("; ", actions)}.");
            bool matches = before.MatchesSnapshot(out string matchesDetail);
            E2EResults.Record(Prefix + "gpo.compare-after-restore", matches, matchesDetail);

            string absentRoot = Path.Combine(scope, "absent-store");
            Directory.CreateDirectory(absentRoot);
            LiveGpoTreeSnapshot absent = LiveGpoTreeSnapshot.Capture(absentRoot);
            string absentFile = Path.Combine(absentRoot, "created.bin");
            string absentFolder = Path.Combine(absentRoot, "created");
            File.WriteAllBytes(absentFile, addedBytes);
            Directory.CreateDirectory(absentFolder);
            IReadOnlyList<string> absentActions = absent.Restore();
            E2EResults.Record(
                Prefix + "gpo.restore-absent-file",
                absent.Complete && absent.Files.Count == 0 && absent.MatchesSnapshot(out _) &&
                    !File.Exists(absentFile) && !Directory.Exists(absentFolder) && Directory.Exists(absentRoot),
                $"snapshot {absent.Describe}; the file and the folder the case created are gone, and the root is kept. " +
                $"actions=[{string.Join("; ", absentActions)}].");
        }
        finally
        {
            RemoveSandboxFolder(scope, Prefix + "gpo.cleanup");
        }

        AssertNoFailures(checkStart, "folder snapshot");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("Harness")]
    public void SecpolLiveCaseSupport_IncompleteSnapshotRefusesToRestore()
    {
        int checkStart = E2EResults.CheckCount;
        string scope = Path.Combine(
            GuiGate.Config.DataRootFor(Scope),
            "partial-" + Guid.NewGuid().ToString("N")[..8]);
        string root = Path.Combine(scope, "store");
        string lockedFile = Path.Combine(root, "locked.bin");
        byte[] lockedBytes = [9, 8, 7, 6, 5];
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllBytes(lockedFile, lockedBytes);

            LiveGpoTreeSnapshot partial;
            using (new FileStream(lockedFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                partial = LiveGpoTreeSnapshot.Capture(root);
            }

            E2EResults.Record(
                Prefix + "partial.snapshot-incomplete",
                !partial.Complete && partial.Problems.Count > 0 && partial.Find("locked.bin") is null,
                $"{partial.Describe}; problems=[{string.Join("; ", partial.Problems)}].");

            IReadOnlyList<string> actions = partial.Restore();
            E2EResults.Record(
                Prefix + "partial.restore-refused",
                actions.Count == 1 &&
                    actions[0].Contains("refused", StringComparison.Ordinal) &&
                    actions[0].Contains("FAILED", StringComparison.Ordinal),
                $"{actions.Count} actions: {string.Join("; ", actions)}.");

            bool kept = File.Exists(lockedFile) && File.ReadAllBytes(lockedFile).SequenceEqual(lockedBytes);
            E2EResults.Record(
                Prefix + "partial.file-kept",
                kept,
                $"the file the snapshot could not read still exists with its original bytes={kept}; a partial snapshot " +
                "deletes nothing.");
        }
        finally
        {
            RemoveSandboxFolder(scope, Prefix + "partial.cleanup");
        }

        AssertNoFailures(checkStart, "incomplete snapshot");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("Harness")]
    public void SecpolLiveCaseSupport_PolFileReaderKeepsRawRecords()
    {
        int checkStart = E2EResults.CheckCount;
        string scope = Path.Combine(
            GuiGate.Config.DataRootFor(Scope),
            "preg-" + Guid.NewGuid().ToString("N")[..8]);
        string keyOne = @"Software\Policies\Bwc\One";
        string keyTwo = @"Software\Policies\Bwc\Two";
        byte[] dword = BitConverter.GetBytes(30);
        byte[] text = [.. Encoding.Unicode.GetBytes("Enabled"), 0, 0];
        byte[] blob = [0xDE, 0xAD, 0xBE, 0xEF];
        try
        {
            Directory.CreateDirectory(scope);
            string filePath = Path.Combine(scope, "handmade.pol");
            byte[] bytes = PolBytes(
                (keyOne, "Count", 4u, dword.Length, dword),
                (keyOne, "Text", 1u, text.Length, text),
                (keyTwo, "Blob", 3u, blob.Length, blob));
            File.WriteAllBytes(filePath, bytes);

            PolFileContent parsed = PolFileReader.Read(filePath);
            PolFileRecord? count = parsed.Find(keyOne, "Count");
            PolFileRecord? label = parsed.Find(keyOne, "Text");
            PolFileRecord? binary = parsed.Find(keyTwo, "Blob");
            bool records = parsed.Records.Count == 3 && count is not null && label is not null && binary is not null;
            bool types = count?.DataType == 4 && label?.DataType == 1 && binary?.DataType == 3;
            bool raw = count is not null && count.Data.SequenceEqual(dword) &&
                label is not null && label.Data.SequenceEqual(text) &&
                binary is not null && binary.Data.SequenceEqual(blob);
            E2EResults.Record(
                Prefix + "preg.records",
                parsed.Valid && parsed.Version == PolFileReader.SupportedVersion && records && types && raw,
                $"version {parsed.Version}, {parsed.Records.Count} records, problem='{parsed.Problem ?? "none"}': " +
                string.Join("; ", parsed.Records.Select(record => record.Describe)));

            PolFileContent truncated = PolFileReader.Parse(bytes[..^1]);
            PolFileContent wrongHeader = PolFileReader.Parse("XXXX"u8.ToArray());
            PolFileContent oversize = PolFileReader.Parse(PolBytes((keyOne, "Count", 4u, 99, dword)));
            E2EResults.Record(
                Prefix + "preg.malformed",
                !truncated.Valid && truncated.Records.Count == 2 &&
                    !wrongHeader.Valid && wrongHeader.Records.Count == 0 &&
                    !oversize.Valid && oversize.Records.Count == 0,
                $"missing bracket: '{truncated.Problem}'; bad header: '{wrongHeader.Problem}'; " +
                $"declared size: '{oversize.Problem}'.");

            // The delimiters are two-byte UTF-16 characters, as Windows writes them (failure mode 26).
            byte[] legacy = OneByteDelimiterPolBytes(keyOne, "Count", 4u, dword);
            PolFileContent oneByte = PolFileReader.Parse(legacy);
            bool framed = bytes[8] == 0x5B && bytes[9] == 0x00 &&
                bytes.AsSpan().IndexOf(new byte[] { 0x3B, 0x00 }) > 9 &&
                bytes[^2] == 0x5D && bytes[^1] == 0x00;
            E2EResults.Record(
                Prefix + "preg.delimiters",
                framed && !oneByte.Valid && oneByte.Records.Count == 0,
                $"the fixture frames records with 5B 00, 3B 00 and 5D 00={framed}; a file with one-byte delimiters is " +
                $"rejected={!oneByte.Valid} ('{oneByte.Problem}').");

            // Names scan two bytes at a time from their own first byte (failure mode 27). The pair B0 00 00 B1 holds a
            // 00 00 that straddles two characters, and the 3 byte data leaves the next record on an odd file offset.
            string straddle = "Software\\Policies\\Bwc°넀";
            byte[] oddData = [1, 2, 3];
            PolFileContent aligned = PolFileReader.Parse(PolBytes(
                (straddle, "Odd", 3u, oddData.Length, oddData),
                (keyTwo, "After", 4u, dword.Length, dword)));
            PolFileRecord? straddled = aligned.Find(straddle, "Odd");
            PolFileRecord? afterOdd = aligned.Find(keyTwo, "After");
            E2EResults.Record(
                Prefix + "preg.alignment",
                aligned.Valid && aligned.Records.Count == 2 && straddled is not null && afterOdd is not null &&
                    straddled.Data.SequenceEqual(oddData) && afterOdd.Offset % 2 == 1 && afterOdd.Data.SequenceEqual(dword),
                $"problem='{aligned.Problem ?? "none"}', {aligned.Records.Count} records; the straddling name kept its " +
                $"characters={straddled is not null}; the record after odd data starts at offset {afterOdd?.Offset.ToString(CultureInfo.InvariantCulture) ?? "none"}.");

            // Every way a record can end early is a problem that names the record, never a short record list (28 to 33).
            byte[] header = PolBytes();
            byte[] unterminatedName = [.. header, .. Delimiter('['), .. Encoding.Unicode.GetBytes("Key")];
            byte[] unterminatedValue = [.. header, .. Delimiter('['), .. Terminated(keyOne), .. Delimiter(';'), .. Encoding.Unicode.GetBytes("Nam")];
            byte[] truncatedType = [.. header, .. Delimiter('['), .. Terminated(keyOne), .. Delimiter(';'), .. Terminated("N"), .. Delimiter(';'), 4, 0];
            byte[] noClose = bytes[..^2];
            byte[] wrongVersion = [.. "PReg"u8.ToArray(), .. BitConverter.GetBytes(2u)];
            byte[] strayByte = [.. bytes, 0];
            PolFileContent[] broken =
            [
                PolFileReader.Parse(unterminatedName),
                PolFileReader.Parse(unterminatedValue),
                PolFileReader.Parse(truncatedType),
                PolFileReader.Parse(noClose),
                PolFileReader.Parse(wrongVersion),
                PolFileReader.Parse(header[..7]),
                PolFileReader.Parse(strayByte),
            ];
            PolFileContent empty = PolFileReader.Parse(header);
            E2EResults.Record(
                Prefix + "preg.truncation",
                broken.All(content => !content.Valid) &&
                    broken[3].Records.Count == 2 && broken[6].Records.Count == 3 &&
                    broken[0].Problem!.Contains("key path", StringComparison.Ordinal) &&
                    broken[1].Problem!.Contains("value name", StringComparison.Ordinal) &&
                    broken[2].Problem!.Contains("data type", StringComparison.Ordinal) &&
                    broken[3].Problem!.Contains("does not close", StringComparison.Ordinal) &&
                    broken[4].Problem!.Contains("version", StringComparison.Ordinal) &&
                    empty.Valid && empty.Records.Count == 0,
                $"unterminated key: '{broken[0].Problem}'; unterminated name: '{broken[1].Problem}'; truncated type: " +
                $"'{broken[2].Problem}'; no closing bracket: '{broken[3].Problem}'; version 2: '{broken[4].Problem}'; " +
                $"short header: '{broken[5].Problem}'; stray byte: '{broken[6].Problem}'; header only is valid with " +
                $"{empty.Records.Count} records={empty.Valid}.");

            RecordRealMachineFile();
        }
        finally
        {
            RemoveSandboxFolder(scope, Prefix + "preg.cleanup");
        }

        AssertNoFailures(checkStart, "PReg reader");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("Harness")]
    public void SecpolLiveCaseSupport_RegistryStateRepairsOnlyAnAttributedEdit()
    {
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string sampleKey = LiveRegistrySandbox.KeyPath(config, "sample");
        string absentKey = LiveRegistrySandbox.KeyPath(config, "absent");
        try
        {
            LiveRegistrySandbox.WriteDword(sampleKey, "Count", 7);
            LiveRegistryState state = LiveRegistryState.ForValue(RegistryHive.CurrentUser, sampleKey, "Count");
            LiveRegistrySnapshot snapshot = state.TakeSnapshot();
            E2EResults.Record(
                Prefix + "registry.snapshot",
                snapshot.Readable && snapshot.KeyPresent && snapshot.Value.Present &&
                    snapshot.Value.Kind == RegistryValueKind.DWord &&
                    LiveRegistrySandbox.ReadDword(sampleKey, "Count") == 7,
                $"{snapshot.Describe}; data='{snapshot.Value.Display}'.");

            string edit = state.RecordEdit(RegistryValueKind.DWord, 9);
            LiveRegistrySandbox.WriteDword(sampleKey, "Count", 9);
            bool changed = !state.MatchesSnapshot(out string changedDetail);
            E2EResults.Record(Prefix + "registry.detects-change", changed, $"{changedDetail}; {edit}.");

            LiveRepairResult repaired = state.Repair();
            bool restored = repaired.Attributed && repaired.Repaired &&
                LiveRegistrySandbox.ReadDword(sampleKey, "Count") == 7;
            E2EResults.Record(
                Prefix + "registry.attributed-repair",
                restored,
                $"attributed={repaired.Attributed}, repaired={repaired.Repaired}; {repaired.Detail}.");

            state.RecordEdit(RegistryValueKind.DWord, 9);
            LiveRegistrySandbox.WriteDword(sampleKey, "Count", 11);
            LiveRepairResult refused = state.Repair();
            E2EResults.Record(
                Prefix + "registry.unattributed-left-in-place",
                !refused.Repaired && LiveRegistrySandbox.ReadDword(sampleKey, "Count") == 11,
                $"attributed={refused.Attributed}, repaired={refused.Repaired}; {refused.Detail}.");

            LiveRegistrySandbox.WriteDword(absentKey, "Other", 1);
            LiveRegistryState absentState = LiveRegistryState.ForValue(RegistryHive.CurrentUser, absentKey, "Gone");
            LiveRegistrySnapshot absentSnapshot = absentState.TakeSnapshot();
            bool wrote = absentState.Write(5, RegistryValueKind.DWord, out string writeDetail);
            LiveRepairResult removed = absentState.Repair();
            E2EResults.Record(
                Prefix + "registry.absent-value-removed",
                wrote && removed.Attributed && removed.Repaired && absentSnapshot.KeyPresent &&
                    !absentSnapshot.Value.Present && LiveRegistrySandbox.ReadDword(absentKey, "Gone") is null,
                $"{writeDetail}; {removed.Detail}.");

            IReadOnlyList<string> actions = state.Restore();
            E2EResults.Record(
                Prefix + "registry.restore-actions",
                actions.Count > 0 && state.RestoreDetail.Length > 0,
                $"{actions.Count} actions, restore result '{state.RestoreDetail}'.");
        }
        finally
        {
            try
            {
                LiveRegistrySandbox.Remove(config);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                E2EResults.Note(Prefix + "registry.cleanup", $"Could not remove the sandbox key: {error.Message}");
            }
        }

        AssertNoFailures(checkStart, "registry state");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("Harness")]
    public void SecpolLiveCaseSupport_EvidenceRefusesOutsidePathsAndWritesOnce()
    {
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        const string Slug = "secpol-livecase-support";
        string scope = Path.Combine(
            config.DataRootFor(Scope),
            "evidence-" + Guid.NewGuid().ToString("N")[..8]);
        string inside = LiveCaseArtifacts.PathFor(config, Slug);
        string outside = Path.Combine(config.ArtifactsDir, "elsewhere", Slug + ".json");
        string far = Path.Combine(config.RepoRoot, Slug + ".json");
        var evidence = new LiveCaseEvidence(Slug, config.RunId, DateTimeOffset.UtcNow);
        evidence.Gates.AddRange(LiveCaseGates.Evaluate(config).Lines);
        try
        {
            string outsideProblem = LiveCaseArtifacts.Refuse(config, outside);
            string farProblem = LiveCaseArtifacts.Refuse(config, far);
            bool insideAccepted = LiveCaseArtifacts.Refuse(config, inside).Length == 0;
            E2EResults.Record(
                Prefix + "evidence.path-rule",
                insideAccepted && outsideProblem.Length != 0 && farProblem.Length != 0,
                $"inside accepted={insideAccepted}; outside -> '{outsideProblem}'; elsewhere in the repository -> '{farProblem}'.");

            string refusal = evidence.Attempt(config, outside);
            E2EResults.Record(
                Prefix + "evidence.refused-outside",
                refusal.Length != 0 && evidence.AcceptedWrites.Count == 0 && evidence.AttemptedWrites.Count == 1 &&
                    !evidence.AttemptedWrites[0].Accepted,
                $"refusal='{refusal}'; attempted={evidence.AttemptedWrites.Count}; accepted={evidence.AcceptedWrites.Count}.");

            string root = Path.Combine(scope, "store");
            Directory.CreateDirectory(root);
            File.WriteAllBytes(Path.Combine(root, "setting.bin"), [7, 7, 7]);
            LiveGpoTreeSnapshot snapshot = LiveGpoTreeSnapshot.Capture(root);
            string createdPath = Path.Combine(root, "created.bin");
            File.WriteAllBytes(createdPath, [9]);
            evidence.GpoDifferences.AddRange(snapshot.CompareWith(LiveGpoTreeSnapshot.Capture(root)));
            IReadOnlyList<string> actions = snapshot.Restore();
            evidence.GpoTreeActions.AddRange(actions);
            evidence.RestoreActions.AddRange(actions);
            bool restored = snapshot.MatchesSnapshot(out string restoredDetail) && !File.Exists(createdPath);
            evidence.RestoreResult = restored ? restoredDetail : "FAILED: " + restoredDetail;
            E2EResults.Record(Prefix + "evidence.restore-result", restored, evidence.RestoreResult);

            if (File.Exists(inside))
            {
                File.Delete(inside);
                E2EResults.Note(Prefix + "evidence.leftover", $"Removed an artifact an earlier invocation left at '{inside}'.");
            }

            evidence.Outcome = E2EResults.FailedChecksSince(checkStart).Count == 0 ? "pass" : "fail";
            string? first = evidence.Write(config);
            bool exists = File.Exists(inside);
            byte[] firstBytes = exists ? File.ReadAllBytes(inside) : [];
            string? second = evidence.Write(config);
            bool unchanged = File.Exists(inside) && File.ReadAllBytes(inside).SequenceEqual(firstBytes);
            E2EResults.Record(
                Prefix + "evidence.created-once",
                first is not null && exists && second is null && unchanged,
                $"first write='{first ?? "refused"}', second write='{second ?? "refused"}', first bytes unchanged={unchanged}; " +
                $"problems=[{string.Join("; ", evidence.Problems)}].");
        }
        finally
        {
            RemoveSandboxFolder(scope, Prefix + "evidence.cleanup");
        }

        AssertNoFailures(checkStart, "evidence");
    }

    private static byte[] PolBytes(params (string Key, string Name, uint Type, int Size, byte[] Data)[] records)
    {
        var bytes = new List<byte>();
        bytes.AddRange("PReg"u8.ToArray());
        bytes.AddRange(BitConverter.GetBytes(PolFileReader.SupportedVersion));
        foreach ((string key, string name, uint type, int size, byte[] data) in records)
        {
            bytes.AddRange(Delimiter('['));
            bytes.AddRange(Terminated(key));
            bytes.AddRange(Delimiter(';'));
            bytes.AddRange(Terminated(name));
            bytes.AddRange(Delimiter(';'));
            bytes.AddRange(BitConverter.GetBytes(type));
            bytes.AddRange(Delimiter(';'));
            bytes.AddRange(BitConverter.GetBytes(size));
            bytes.AddRange(Delimiter(';'));
            bytes.AddRange(data);
            bytes.AddRange(Delimiter(']'));
        }

        return bytes.ToArray();
    }

    /// <summary>One record framed with one-byte delimiters, which Windows never writes. Only a negative case uses it.</summary>
    private static byte[] OneByteDelimiterPolBytes(string key, string name, uint type, byte[] data) =>
    [
        .. PolBytes()[..8],
        (byte)'[', .. Terminated(key), (byte)';', .. Terminated(name), (byte)';',
        .. BitConverter.GetBytes(type), (byte)';', .. BitConverter.GetBytes(data.Length), (byte)';', .. data, (byte)']',
    ];

    /// <summary>A delimiter as the format stores it: one UTF-16LE character of two bytes.</summary>
    private static byte[] Delimiter(char value) => Encoding.Unicode.GetBytes(value.ToString());

    private static byte[] Terminated(string value) => [.. Encoding.Unicode.GetBytes(value), 0, 0];

    /// <summary>
    /// Parses the real machine Registry.pol when it exists and can be read, read-only, and requires every record to parse
    /// and the records to account for every byte of the file. Without the file the check is not applicable. The file and
    /// its folder are never written. The product reader is internal to Bwc.Gpo and Bwc.E2E has no InternalsVisibleTo
    /// access to it, so no cross-check against it is made here.
    /// </summary>
    private static void RecordRealMachineFile()
    {
        string path = GpoFileNames.PolPath(GpoGuard.RealRoot, GpoSide.Machine);
        string id = Prefix + "preg.real-file";
        if (!File.Exists(path))
        {
            E2EResults.Note(id, $"not applicable: '{path}' does not exist on this machine, so there is no real file to parse.");
            return;
        }

        byte[] real;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            real = buffer.ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            E2EResults.Note(id, $"not applicable: '{path}' could not be read ({error.GetType().Name}: {error.Message}).");
            return;
        }

        PolFileContent parsed = PolFileReader.Parse(real);

        // Each record's framed length is summed from its own parts, so the end is checked without trusting the reader.
        long expected = 8;
        bool contiguous = true;
        foreach (PolFileRecord record in parsed.Records)
        {
            contiguous &= record.Offset == expected;
            expected += 2L + (record.KeyPath.Length * 2L) + 2 + 2 + (record.ValueName.Length * 2L) + 2 + 2 + 4 + 2 + 4 + 2 +
                record.Data.Length + 2;
        }

        bool toEnd = parsed.Valid && contiguous && expected == real.Length;
        E2EResults.Record(
            id,
            toEnd,
            $"read-only parse of '{path}': {real.Length} bytes, {parsed.Records.Count} records, problem='{parsed.Problem ?? "none"}', " +
            $"records contiguous from offset 8={contiguous}, the last record ends at {expected} of {real.Length} bytes; first record " +
            $"{(parsed.Records.Count > 0 ? parsed.Records[0].Describe : "none")}.");
    }

    private static void RemoveSandboxFolder(string path, string noteId)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            E2EResults.Note(noteId, $"Could not remove '{path}': {error.Message}");
        }
    }

    private static void AssertNoFailures(int checkStart, string label)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(
            0,
            failures.Count,
            $"The {label} self test failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
