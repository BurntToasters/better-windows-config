using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bwc.E2E.Harness;

namespace Bwc.E2E.Secpol;

/// <summary>Exercises restore decisions on disposable files, never on Windows policy storage.</summary>
internal static class SandboxFirewallRecoveryRehearsal
{
    private const string RecordsFile = "native-store-simulation/firewall-records.json";
    private const string SiblingFile = "native-store-simulation/unrelated-metadata.bin";
    private const string TargetDescription = "Sandbox-only description edit";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    internal static Result Run(E2EConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        string sandboxRoot = config.DataRootFor("secpol-firewall-real-save-rehearsal");
        EnsureSandboxPath(config, sandboxRoot);
        if (Directory.EnumerateFileSystemEntries(sandboxRoot).Any())
        {
            throw new IOException($"The unique recovery rehearsal folder is not empty: '{sandboxRoot}'.");
        }

        ScenarioResult safe = RunScenario(config, Path.Combine(sandboxRoot, "safe-restore"), createDivergence: false);
        ScenarioResult divergent = RunScenario(config, Path.Combine(sandboxRoot, "external-divergence"), createDivergence: true);
        string safeJournalArtifact = FirewallRealSaveArtifacts.WriteBytes(
            config,
            "safe-recovery-record.json",
            File.ReadAllBytes(safe.JournalPath));
        string divergentJournalArtifact = FirewallRealSaveArtifacts.WriteBytes(
            config,
            "divergent-recovery-record.json",
            File.ReadAllBytes(divergent.JournalPath));
        var evidence = new RehearsalEvidence(
            SchemaVersion: 1,
            RunId: config.RunId,
            SandboxScope: "Disposable run data only; no machine policy path was opened for writing.",
            SafeJournalArtifact: safeJournalArtifact,
            SafeJournalDigest: FileDigest(File.ReadAllBytes(safe.JournalPath)),
            SafeRestoreJournalPersistedBeforeEdit: safe.JournalPersistedBeforeEdit,
            SafeJournalContainsOriginalBytes: safe.JournalContainsOriginalBytes,
            SafeDescriptionOnlyEdit: safe.OnlyDescriptionChanged,
            SafeBaselineDigest: safe.Baseline.Digest,
            SafeEditedDigest: safe.Edited.Digest,
            SafeRestoredDigest: safe.Restored.Digest,
            SafeRestoreExact: safe.RestoredOriginalState,
            SafeRestoreDifferences: safe.RestoreDifferences,
            SiblingDigestBefore: safe.SiblingDigestBefore,
            SiblingDigestAfter: safe.SiblingDigestAfter,
            DivergentJournalArtifact: divergentJournalArtifact,
            DivergentJournalDigest: FileDigest(File.ReadAllBytes(divergent.JournalPath)),
            DivergentRestoreRefused: divergent.RestoreRefused,
            DivergentStatePreserved: divergent.DivergentStatePreserved,
            DivergentDigestBeforeRefusal: divergent.DivergentBefore.Digest,
            DivergentDigestAfterRefusal: divergent.DivergentAfter.Digest,
            DivergentDifferencesAfterRefusal: divergent.DivergenceDifferences,
            ExternalDivergentBytesHex: "B1D2E3F4");
        string evidenceArtifact = FirewallRealSaveArtifacts.WriteJson(config, "sandbox-rehearsal.json", evidence);
        return new Result(
            evidenceArtifact,
            safeJournalArtifact + "; " + divergentJournalArtifact,
            safe.JournalPersistedBeforeEdit,
            safe.JournalContainsOriginalBytes,
            safe.OnlyDescriptionChanged,
            safe.Baseline.Digest,
            safe.Edited.Digest,
            safe.SiblingDigestBefore,
            safe.SiblingDigestAfter,
            safe.RestoredOriginalState,
            safe.Restored.Digest,
            safe.RestoreDifferences,
            divergent.RestoreRefused,
            divergent.DivergentStatePreserved,
            divergent.DivergentBefore.Digest,
            divergent.DivergentAfter.Digest,
            divergent.DivergenceDifferences);
    }

    private static ScenarioResult RunScenario(E2EConfig config, string scenarioRoot, bool createDivergence)
    {
        EnsureSandboxPath(config, scenarioRoot);
        if (Directory.Exists(scenarioRoot) || File.Exists(scenarioRoot))
        {
            throw new IOException($"The recovery rehearsal scenario already exists: '{scenarioRoot}'.");
        }

        Directory.CreateDirectory(scenarioRoot);
        string stateRoot = Path.Combine(scenarioRoot, "native-local-store-simulation");
        CreateSyntheticState(stateRoot);
        TreeSnapshot baseline = CaptureTree(stateRoot);
        string targetIdentity = ReadRecords(stateRoot)
            .Single(record => record.IsFixture)
            .NativeIdentity;
        TreeSnapshot plannedAfter = WithDescription(baseline, stateRoot, targetIdentity, TargetDescription);
        string journalPath = Path.Combine(scenarioRoot, "recovery-record.json");
        bool journalPersistedBeforeEdit = WriteJournal(journalPath, scenarioRoot, baseline, plannedAfter);
        bool journalContainsOriginalBytes = JournalContainsOriginalBytes(journalPath, baseline);

        DateTime journalFlushedUtc = File.GetLastWriteTimeUtc(journalPath);
        ApplySyntheticDescriptionEdit(stateRoot, targetIdentity, TargetDescription);
        DateTime editStartedUtc = DateTime.UtcNow;
        TreeSnapshot edited = CaptureTree(stateRoot);
        bool onlyDescriptionChanged = IsSafeFixtureShape(baseline, targetIdentity) &&
            IsOnlyDescriptionChange(baseline, edited, targetIdentity, TargetDescription);
        string siblingBefore = FileDigest(ReadFile(baseline, SiblingFile));
        string siblingAfter = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(stateRoot, SiblingFile)))).ToLowerInvariant();
        journalPersistedBeforeEdit &= journalFlushedUtc <= editStartedUtc;

        if (!createDivergence)
        {
            bool restored = TryRestoreIfUnchanged(stateRoot, baseline, plannedAfter, out _);
            TreeSnapshot afterRestore = CaptureTree(stateRoot);
            IReadOnlyList<string> differences = Compare(baseline, afterRestore);
            return new ScenarioResult(
                journalPath,
                baseline,
                edited,
                afterRestore,
                journalPersistedBeforeEdit,
                journalContainsOriginalBytes,
                onlyDescriptionChanged,
                siblingBefore,
                siblingAfter,
                restored && differences.Count == 0,
                differences,
                RestoreRefused: false,
                DivergentStatePreserved: false,
                DivergentBefore: afterRestore,
                DivergentAfter: afterRestore,
                DivergenceDifferences: []);
        }

        File.WriteAllBytes(Path.Combine(stateRoot, SiblingFile), [0xB1, 0xD2, 0xE3, 0xF4]);
        TreeSnapshot divergentBefore = CaptureTree(stateRoot);
        bool refused = !TryRestoreIfUnchanged(stateRoot, baseline, plannedAfter, out _);
        TreeSnapshot divergentAfter = CaptureTree(stateRoot);
        IReadOnlyList<string> divergenceDifferences = Compare(divergentBefore, divergentAfter);
        return new ScenarioResult(
            journalPath,
            baseline,
            edited,
            divergentAfter,
            journalPersistedBeforeEdit,
            journalContainsOriginalBytes,
            onlyDescriptionChanged,
            siblingBefore,
            siblingAfter,
            RestoredOriginalState: false,
            RestoreDifferences: [],
            refused,
            divergenceDifferences.Count == 0,
            divergentBefore,
            divergentAfter,
            divergenceDifferences);
    }

    private static void CreateSyntheticState(string stateRoot)
    {
        EnsureNotReparsePoint(stateRoot);
        Directory.CreateDirectory(Path.Combine(stateRoot, "native-store-simulation", "empty-directory"));
        string identity = "BWC-SANDBOX-" + Guid.NewGuid().ToString("N");
        SandboxRule[] records =
        [
            new(
                IsFixture: true,
                NativeIdentity: identity,
                PolicyStore: "localhost (simulation only)",
                Direction: "Inbound",
                Action: "Block",
                Enabled: false,
                Protocol: "TCP",
                LocalAddresses: ["127.0.0.1", "::1"],
                RemoteAddresses: ["127.0.0.1", "::1"],
                Description: "Original sandbox description",
                OpaqueProviderData: "keep-target-extension"),
            new(
                IsFixture: false,
                NativeIdentity: "Existing-sibling-simulation",
                PolicyStore: "localhost (simulation only)",
                Direction: "Outbound",
                Action: "Allow",
                Enabled: true,
                Protocol: "Any",
                LocalAddresses: ["Any"],
                RemoteAddresses: ["Any"],
                Description: "Unrelated sibling",
                OpaqueProviderData: "preserve-sibling-extension"),
        ];
        File.WriteAllBytes(
            Path.Combine(stateRoot, RecordsFile.Replace('/', Path.DirectorySeparatorChar)),
            JsonSerializer.SerializeToUtf8Bytes(records, JsonOptions));
        File.WriteAllBytes(Path.Combine(stateRoot, SiblingFile.Replace('/', Path.DirectorySeparatorChar)), [0x12, 0x34, 0x56, 0x78]);
    }

    private static TreeSnapshot WithDescription(TreeSnapshot baseline, string stateRoot, string identity, string description)
    {
        Dictionary<string, TreeEntry> entries = baseline.Entries.ToDictionary(
            pair => pair.Key,
            pair => new TreeEntry(pair.Value.Kind, pair.Value.Bytes?.ToArray()),
            StringComparer.OrdinalIgnoreCase);
        SandboxRule[] records = ReadRecords(stateRoot)
            .Select(record => string.Equals(record.NativeIdentity, identity, StringComparison.Ordinal)
                ? record with { Description = description }
                : record)
            .ToArray();
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(records, JsonOptions);
        entries[RecordsFile] = new TreeEntry("file", bytes);
        return CreateSnapshot(baseline.RootExists, entries);
    }

    private static void ApplySyntheticDescriptionEdit(string stateRoot, string identity, string description)
    {
        SandboxRule[] records = ReadRecords(stateRoot)
            .Select(record => string.Equals(record.NativeIdentity, identity, StringComparison.Ordinal)
                ? record with { Description = description }
                : record)
            .ToArray();
        File.WriteAllBytes(
            Path.Combine(stateRoot, RecordsFile.Replace('/', Path.DirectorySeparatorChar)),
            JsonSerializer.SerializeToUtf8Bytes(records, JsonOptions));
    }

    private static bool IsOnlyDescriptionChange(TreeSnapshot before, TreeSnapshot after, string identity, string description)
    {
        if (before.RootExists != after.RootExists || before.Entries.Count != after.Entries.Count)
        {
            return false;
        }

        foreach ((string path, TreeEntry oldEntry) in before.Entries)
        {
            if (!after.Entries.TryGetValue(path, out TreeEntry? newEntry) || oldEntry.Kind != newEntry.Kind)
            {
                return false;
            }

            if (!string.Equals(path, RecordsFile, StringComparison.OrdinalIgnoreCase) &&
                !BytesEqual(oldEntry.Bytes, newEntry.Bytes))
            {
                return false;
            }
        }

        SandboxRule[] original = DeserializeRules(before.Entries[RecordsFile].Bytes!);
        SandboxRule[] changed = DeserializeRules(after.Entries[RecordsFile].Bytes!);
        if (original.Length != changed.Length)
        {
            return false;
        }

        for (int index = 0; index < original.Length; index++)
        {
            SandboxRule expected = string.Equals(original[index].NativeIdentity, identity, StringComparison.Ordinal)
                ? original[index] with { Description = description }
                : original[index];
            if (!JsonSerializer.Serialize(expected).Equals(JsonSerializer.Serialize(changed[index]), StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSafeFixtureShape(TreeSnapshot baseline, string identity)
    {
        SandboxRule[] records = DeserializeRules(baseline.Entries[RecordsFile].Bytes!);
        SandboxRule[] matches = records
            .Where(record => string.Equals(record.NativeIdentity, identity, StringComparison.Ordinal))
            .ToArray();
        if (matches.Length != 1)
        {
            return false;
        }

        SandboxRule rule = matches[0];
        string[] loopback = ["127.0.0.1", "::1"];
        return rule.IsFixture &&
            string.Equals(rule.PolicyStore, "localhost (simulation only)", StringComparison.Ordinal) &&
            string.Equals(rule.Direction, "Inbound", StringComparison.Ordinal) &&
            string.Equals(rule.Action, "Block", StringComparison.Ordinal) &&
            !rule.Enabled &&
            string.Equals(rule.Protocol, "TCP", StringComparison.Ordinal) &&
            rule.LocalAddresses.SequenceEqual(loopback, StringComparer.Ordinal) &&
            rule.RemoteAddresses.SequenceEqual(loopback, StringComparer.Ordinal);
    }

    private static bool WriteJournal(string journalPath, string scenarioRoot, TreeSnapshot baseline, TreeSnapshot plannedAfter)
    {
        EnsureNotReparsePoint(scenarioRoot);
        var journal = new RecoveryJournal(
            Schema: "BwcSandboxFirewallRecovery/v1",
            Scope: "SandboxOnly",
            StateRootName: "native-local-store-simulation",
            BaselineDigest: baseline.Digest,
            ExpectedAfterDigest: plannedAfter.Digest,
            RootExists: baseline.RootExists,
            Entries: baseline.Entries
                .Select(pair => new JournalEntry(
                    pair.Key,
                    pair.Value.Kind,
                    pair.Value.Bytes is null ? null : Convert.ToBase64String(pair.Value.Bytes)))
                .ToArray());

        using (var stream = new FileStream(journalPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, journal, JsonOptions);
            stream.Flush(flushToDisk: true);
        }

        RecoveryJournal? persisted = JsonSerializer.Deserialize<RecoveryJournal>(File.ReadAllText(journalPath));
        return persisted is not null &&
            persisted.Schema == journal.Schema && persisted.Scope == "SandboxOnly" &&
            string.Equals(persisted.BaselineDigest, baseline.Digest, StringComparison.Ordinal) &&
            string.Equals(persisted.ExpectedAfterDigest, plannedAfter.Digest, StringComparison.Ordinal) &&
            persisted.Entries.Count == baseline.Entries.Count;
    }

    private static bool JournalContainsOriginalBytes(string journalPath, TreeSnapshot baseline)
    {
        RecoveryJournal? journal = JsonSerializer.Deserialize<RecoveryJournal>(File.ReadAllText(journalPath));
        if (journal is null || !journal.RootExists || journal.Entries.Count != baseline.Entries.Count)
        {
            return false;
        }

        foreach (JournalEntry entry in journal.Entries)
        {
            if (!baseline.Entries.TryGetValue(entry.Path, out TreeEntry? original) || original.Kind != entry.Kind)
            {
                return false;
            }

            byte[]? recorded = entry.Base64Bytes is null ? null : Convert.FromBase64String(entry.Base64Bytes);
            if (!BytesEqual(original.Bytes, recorded))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryRestoreIfUnchanged(
        string stateRoot,
        TreeSnapshot baseline,
        TreeSnapshot expectedCurrent,
        out IReadOnlyList<string> refusalReasons)
    {
        TreeSnapshot current = CaptureTree(stateRoot);
        refusalReasons = Compare(expectedCurrent, current);
        if (refusalReasons.Count != 0)
        {
            return false;
        }

        RestoreSnapshot(stateRoot, baseline);
        return Compare(baseline, CaptureTree(stateRoot)).Count == 0;
    }

    private static void RestoreSnapshot(string root, TreeSnapshot snapshot)
    {
        EnsureNotReparsePoint(root);
        if (!snapshot.RootExists)
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }

            return;
        }

        Directory.CreateDirectory(root);
        TreeSnapshot current = CaptureTree(root);
        foreach (string path in current.Entries
            .Where(pair => pair.Value.Kind == "file" && !snapshot.Entries.ContainsKey(pair.Key))
            .Select(pair => pair.Key))
        {
            File.Delete(ResolveSandboxEntry(root, path));
        }

        foreach (string path in current.Entries
            .Where(pair => pair.Value.Kind == "directory" && !snapshot.Entries.ContainsKey(pair.Key))
            .Select(pair => pair.Key)
            .OrderByDescending(path => path.Length))
        {
            string fullPath = ResolveSandboxEntry(root, path);
            if (Directory.Exists(fullPath) && !Directory.EnumerateFileSystemEntries(fullPath).Any())
            {
                Directory.Delete(fullPath, recursive: false);
            }
        }

        foreach (string path in snapshot.Entries
            .Where(pair => pair.Value.Kind == "directory")
            .Select(pair => pair.Key)
            .OrderBy(path => path.Length))
        {
            Directory.CreateDirectory(ResolveSandboxEntry(root, path));
        }

        foreach ((string path, TreeEntry entry) in snapshot.Entries.Where(pair => pair.Value.Kind == "file"))
        {
            string fullPath = ResolveSandboxEntry(root, path);
            string? parent = Path.GetDirectoryName(fullPath);
            if (parent is not null)
            {
                Directory.CreateDirectory(parent);
            }

            File.WriteAllBytes(fullPath, entry.Bytes!);
        }
    }

    private static TreeSnapshot CaptureTree(string root)
    {
        EnsureNotReparsePoint(root);
        if (File.Exists(root))
        {
            throw new IOException($"The sandbox state root is a file: '{root}'.");
        }

        var entries = new Dictionary<string, TreeEntry>(StringComparer.OrdinalIgnoreCase);
        bool exists = Directory.Exists(root);
        if (exists)
        {
            Walk(root, string.Empty, entries);
        }

        return CreateSnapshot(exists, entries);
    }

    private static void Walk(string directory, string relative, Dictionary<string, TreeEntry> entries)
    {
        foreach (FileSystemInfo child in new DirectoryInfo(directory)
            .EnumerateFileSystemInfos()
            .OrderBy(info => info.Name, StringComparer.OrdinalIgnoreCase))
        {
            if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException($"The sandbox rehearsal refuses reparse points: '{child.FullName}'.");
            }

            string path = relative.Length == 0 ? child.Name : relative + "/" + child.Name;
            if (child is DirectoryInfo childDirectory)
            {
                entries.Add(path + "/", new TreeEntry("directory", null));
                Walk(childDirectory.FullName, path, entries);
            }
            else if (child is FileInfo file)
            {
                entries.Add(path, new TreeEntry("file", File.ReadAllBytes(file.FullName)));
            }
            else
            {
                throw new IOException($"The sandbox rehearsal encountered an unsupported filesystem object: '{child.FullName}'.");
            }
        }
    }

    private static TreeSnapshot CreateSnapshot(bool rootExists, Dictionary<string, TreeEntry> entries)
    {
        var sorted = new SortedDictionary<string, TreeEntry>(entries, StringComparer.OrdinalIgnoreCase);
        var text = new StringBuilder(rootExists ? "present\n" : "missing\n");
        foreach ((string path, TreeEntry entry) in sorted)
        {
            text.Append(entry.Kind).Append('|').Append(path.ToLowerInvariant()).Append('|');
            text.Append(entry.Bytes is null
                ? string.Empty
                : Convert.ToHexString(SHA256.HashData(entry.Bytes)).ToLowerInvariant());
            text.Append('\n');
        }

        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()))).ToLowerInvariant();
        return new TreeSnapshot(rootExists, sorted, digest);
    }

    private static IReadOnlyList<string> Compare(TreeSnapshot expected, TreeSnapshot observed)
    {
        var differences = new List<string>();
        if (expected.RootExists != observed.RootExists)
        {
            differences.Add(expected.RootExists ? "root missing" : "root added");
        }

        foreach ((string path, TreeEntry entry) in expected.Entries)
        {
            if (!observed.Entries.TryGetValue(path, out TreeEntry? current))
            {
                differences.Add("missing: " + path);
            }
            else if (entry.Kind != current.Kind || !BytesEqual(entry.Bytes, current.Bytes))
            {
                differences.Add("changed: " + path);
            }
        }

        foreach (string path in observed.Entries.Keys.Where(path => !expected.Entries.ContainsKey(path)))
        {
            differences.Add("added: " + path);
        }

        return differences;
    }

    private static string ResolveSandboxEntry(string root, string relativePath)
    {
        string relative = relativePath.TrimEnd('/').Replace('/', Path.DirectorySeparatorChar);
        string fullRoot = Path.GetFullPath(root);
        string fullPath = Path.GetFullPath(Path.Combine(fullRoot, relative));
        string prefix = Path.TrimEndingDirectorySeparator(fullRoot) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException($"The recovery rehearsal rejected an entry outside its sandbox: '{relativePath}'.");
        }

        return fullPath;
    }

    private static void EnsureSandboxPath(E2EConfig config, string candidate)
    {
        string allowedRoot = Path.GetFullPath(Path.Combine(config.ArtifactsDir, "data", config.RunId));
        string full = Path.GetFullPath(candidate);
        string prefix = Path.TrimEndingDirectorySeparator(allowedRoot) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            IsSameOrBelow(full, Path.GetFullPath(GpoGuard.RealRoot)))
        {
            throw new IOException($"The recovery rehearsal path is outside the current run's E2E data root: '{full}'.");
        }

        string? current = full;
        while (current is not null && IsSameOrBelow(current, allowedRoot))
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException($"The recovery rehearsal refuses a reparse-point ancestor: '{current}'.");
            }

            if (string.Equals(Path.TrimEndingDirectorySeparator(current), Path.TrimEndingDirectorySeparator(allowedRoot), StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            current = Directory.GetParent(current)?.FullName;
        }

        throw new IOException($"The recovery rehearsal could not prove the sandbox path is below '{allowedRoot}'.");
    }

    private static void EnsureNotReparsePoint(string path)
    {
        if ((File.Exists(path) || Directory.Exists(path)) &&
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException($"The recovery rehearsal refuses a reparse point: '{path}'.");
        }
    }

    private static bool IsSameOrBelow(string path, string parent)
    {
        string normalizedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string normalizedParent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        return string.Equals(normalizedPath, normalizedParent, StringComparison.OrdinalIgnoreCase) ||
            normalizedPath.StartsWith(normalizedParent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static SandboxRule[] ReadRecords(string stateRoot) =>
        DeserializeRules(File.ReadAllBytes(Path.Combine(stateRoot, RecordsFile.Replace('/', Path.DirectorySeparatorChar))));

    private static SandboxRule[] DeserializeRules(byte[] bytes) =>
        JsonSerializer.Deserialize<SandboxRule[]>(bytes) ?? throw new InvalidDataException("The sandbox rule record is empty.");

    private static byte[] ReadFile(TreeSnapshot snapshot, string path) =>
        snapshot.Entries.TryGetValue(path, out TreeEntry? entry) && entry.Bytes is not null
            ? entry.Bytes
            : throw new InvalidDataException($"The sandbox baseline is missing '{path}'.");

    private static string FileDigest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static bool BytesEqual(byte[]? left, byte[]? right) =>
        left is null ? right is null : right is not null && left.AsSpan().SequenceEqual(right);

    private sealed record SandboxRule(
        bool IsFixture,
        string NativeIdentity,
        string PolicyStore,
        string Direction,
        string Action,
        bool Enabled,
        string Protocol,
        string[] LocalAddresses,
        string[] RemoteAddresses,
        string Description,
        string OpaqueProviderData);

    private sealed record TreeEntry(string Kind, byte[]? Bytes);

    private sealed record TreeSnapshot(bool RootExists, IReadOnlyDictionary<string, TreeEntry> Entries, string Digest);

    private sealed record RecoveryJournal(
        string Schema,
        string Scope,
        string StateRootName,
        string BaselineDigest,
        string ExpectedAfterDigest,
        bool RootExists,
        IReadOnlyList<JournalEntry> Entries);

    private sealed record RehearsalEvidence(
        int SchemaVersion,
        string RunId,
        string SandboxScope,
        string SafeJournalArtifact,
        string SafeJournalDigest,
        bool SafeRestoreJournalPersistedBeforeEdit,
        bool SafeJournalContainsOriginalBytes,
        bool SafeDescriptionOnlyEdit,
        string SafeBaselineDigest,
        string SafeEditedDigest,
        string SafeRestoredDigest,
        bool SafeRestoreExact,
        IReadOnlyList<string> SafeRestoreDifferences,
        string SiblingDigestBefore,
        string SiblingDigestAfter,
        string DivergentJournalArtifact,
        string DivergentJournalDigest,
        bool DivergentRestoreRefused,
        bool DivergentStatePreserved,
        string DivergentDigestBeforeRefusal,
        string DivergentDigestAfterRefusal,
        IReadOnlyList<string> DivergentDifferencesAfterRefusal,
        string ExternalDivergentBytesHex);

    private sealed record JournalEntry(string Path, string Kind, string? Base64Bytes);

    private sealed record ScenarioResult(
        string JournalPath,
        TreeSnapshot Baseline,
        TreeSnapshot Edited,
        TreeSnapshot Restored,
        bool JournalPersistedBeforeEdit,
        bool JournalContainsOriginalBytes,
        bool OnlyDescriptionChanged,
        string SiblingDigestBefore,
        string SiblingDigestAfter,
        bool RestoredOriginalState,
        IReadOnlyList<string> RestoreDifferences,
        bool RestoreRefused,
        bool DivergentStatePreserved,
        TreeSnapshot DivergentBefore,
        TreeSnapshot DivergentAfter,
        IReadOnlyList<string> DivergenceDifferences);

    internal sealed record Result(
        string EvidenceArtifact,
        string JournalEvidenceArtifact,
        bool JournalPersistedBeforeEdit,
        bool JournalContainsOriginalBytes,
        bool OnlyDescriptionChanged,
        string BaselineDigest,
        string EditedDigest,
        string SiblingDigestBefore,
        string SiblingDigestAfter,
        bool RestoredOriginalState,
        string RestoredDigest,
        IReadOnlyList<string> RestoreDifferences,
        bool DivergentRestoreRefused,
        bool DivergentStatePreserved,
        string DivergentDigestBefore,
        string DivergentDigestAfter,
        IReadOnlyList<string> DivergentRestoreDifferences);
}
