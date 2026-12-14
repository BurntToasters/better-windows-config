using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bwc.E2E.Harness;

namespace Bwc.E2E.Secpol;

/// <summary>The bytes of one file at one moment. An absent file has no bytes and no hash.</summary>
internal sealed record LiveFileSnapshot(string Path, bool Exists, byte[] Bytes)
{
    /// <summary>The SHA-256 of the bytes, or an empty string for an absent file.</summary>
    public string Sha256 => Exists ? Convert.ToHexString(SHA256.HashData(Bytes)) : string.Empty;
}

/// <summary>A file state as written to the evidence artifact. The bytes are never written there.</summary>
internal sealed record LiveFileEvidence(string Path, bool Exists, long Length, string Sha256);

/// <summary>A parent folder of the setting file, and whether it existed before the save.</summary>
internal sealed record LiveFolderEvidence(string Path, bool ExistedBefore, bool? ExistsAfterSave, bool? ExistsAfterRestore);

/// <summary>One key of an INI file, with the section it belongs to.</summary>
internal sealed record IniEntry(string Section, string Key, string Value);

/// <summary>The outcome of reading one effective value. Value is null when the read did not succeed.</summary>
internal sealed record EffectiveRead(uint? Value, string Display, string Detail);

/// <summary>The result of one AuditQuerySystemPolicy call for one subcategory.</summary>
internal sealed record AuditQueryResult(uint? Raw, int? Error, string Detail);

/// <summary>
/// The JSON evidence of one family run. It is filled step by step and written in finally, so a run that
/// stops early still leaves the state it reached.
/// </summary>
internal sealed class LiveSaveEvidence(string family, string runId, DateTimeOffset startedUtc)
{
    public int SchemaVersion { get; } = 1;

    public string Family { get; } = family;

    public string RunId { get; } = runId;

    public DateTimeOffset StartedUtc { get; } = startedUtc;

    public DateTimeOffset? CompletedUtc { get; set; }

    public string Outcome { get; set; } = "not-run";

    public string? Reason { get; set; }

    public string ShipExecutable { get; set; } = string.Empty;

    public string GpoRoot { get; set; } = string.Empty;

    public string SettingFile { get; set; } = string.Empty;

    public LiveFileEvidence? SettingBefore { get; set; }

    public LiveFileEvidence? GptIniBefore { get; set; }

    public LiveFileEvidence? SettingAfterSave { get; set; }

    public LiveFileEvidence? GptIniAfterSave { get; set; }

    public LiveFileEvidence? SettingRestored { get; set; }

    public LiveFileEvidence? GptIniRestored { get; set; }

    public List<LiveFolderEvidence> ParentFolders { get; } = [];

    public string? EffectiveBefore { get; set; }

    public string? EffectiveAfter { get; set; }

    public string? EffectiveRestored { get; set; }

    public string? AttemptedValue { get; set; }

    public bool? ApplyEnabled { get; set; }

    public string? ApplyStatus { get; set; }

    public List<string> ObservedAddedEntries { get; } = [];

    public List<string> ObservedRemovedEntries { get; } = [];

    public bool? ObservedWrite { get; set; }

    public string? GptVersionBefore { get; set; }

    public string? GptVersionAfter { get; set; }

    public bool? GptExtensionPresent { get; set; }

    public List<string> RestoreActions { get; } = [];

    public List<string> Comparisons { get; } = [];

    public string? GpoDigestBefore { get; set; }

    public string? GpoDigestAfter { get; set; }

    public List<string> GpoDifferences { get; } = [];

    public List<string> Problems { get; } = [];

    public string? ArtifactPath { get; set; }
}

/// <summary>
/// Independent readers for the live-save case. The test parses the files itself and never calls product code
/// for the comparison, so a product bug cannot hide in its own reader.
/// </summary>
internal static class LiveSaveFiles
{
    /// <summary>Reads a file's bytes, or records it as absent.</summary>
    internal static LiveFileSnapshot Capture(string path) =>
        File.Exists(path)
            ? new LiveFileSnapshot(path, true, File.ReadAllBytes(path))
            : new LiveFileSnapshot(path, false, []);

    /// <summary>The evidence form of a snapshot.</summary>
    internal static LiveFileEvidence Evidence(LiveFileSnapshot snapshot) =>
        new(snapshot.Path, snapshot.Exists, snapshot.Exists ? snapshot.Bytes.Length : 0, snapshot.Sha256);

    /// <summary>True when the file's presence and bytes equal the snapshot. The detail names both states.</summary>
    internal static bool MatchesSnapshot(LiveFileSnapshot snapshot, out string detail)
    {
        LiveFileSnapshot current = Capture(snapshot.Path);
        bool same = current.Exists == snapshot.Exists && current.Bytes.AsSpan().SequenceEqual(snapshot.Bytes);
        detail = $"before {Describe(snapshot)}; now {Describe(current)}";
        return same;
    }

    /// <summary>A short description of a snapshot state.</summary>
    internal static string Describe(LiveFileSnapshot snapshot) =>
        snapshot.Exists ? $"present, {snapshot.Bytes.Length} bytes, sha256 {snapshot.Sha256}" : "absent";

    /// <summary>The text of a file's bytes, with the byte order mark detected from the bytes.</summary>
    internal static string Text(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd().TrimStart('﻿');
    }

    /// <summary>The folders between the GPO root and the file's own folder, shallowest first.</summary>
    internal static IReadOnlyList<string> ParentFolders(string root, string filePath)
    {
        var folders = new List<string>();
        string? current = Path.GetDirectoryName(filePath);
        while (current is not null && current.Length > root.Length &&
            current.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            folders.Insert(0, current);
            current = Path.GetDirectoryName(current);
        }

        return folders;
    }

    /// <summary>Removes a folder only when it exists and holds nothing. Returns the action text.</summary>
    internal static string RemoveFolderIfEmpty(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return "absent, nothing to remove";
        }

        if (Directory.EnumerateFileSystemEntries(folder).Any())
        {
            return "left in place, folder is not empty";
        }

        Directory.Delete(folder, recursive: false);
        return "deleted empty folder";
    }

    /// <summary>Every key line of an INI text, tagged with its section. Lines without an equals sign are skipped.</summary>
    internal static IReadOnlyList<IniEntry> IniEntries(string text)
    {
        var entries = new List<IniEntry>();
        string section = string.Empty;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == ';')
            {
                continue;
            }

            if (line[0] == '[' && line[^1] == ']')
            {
                section = line[1..^1].Trim();
                continue;
            }

            int equals = line.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0)
            {
                entries.Add(new IniEntry(section, line[..equals].Trim(), line[(equals + 1)..].Trim()));
            }
        }

        return entries;
    }

    /// <summary>The value of one key in the General section of gpt.ini, or an empty string.</summary>
    internal static string GeneralValue(string gptText, string key) =>
        IniEntries(gptText)
            .LastOrDefault(entry => entry.Section.Equals("General", StringComparison.OrdinalIgnoreCase) &&
                entry.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            ?.Value ?? string.Empty;

    /// <summary>The Version value of gpt.ini, or null when it is missing or not a 32-bit unsigned number.</summary>
    internal static uint? GptVersion(string gptText) =>
        uint.TryParse(GeneralValue(gptText, "Version"), NumberStyles.None, CultureInfo.InvariantCulture, out uint version)
            ? version
            : null;

    /// <summary>The non-empty lines of an audit.csv text, trimmed, without the byte order mark.</summary>
    internal static IReadOnlyList<string> CsvLines(string text) =>
        text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();

    /// <summary>The fields of one audit.csv line, trimmed of spaces and quotes.</summary>
    internal static string[] CsvFields(string line) =>
        line.Split(',').Select(field => field.Trim().Trim('"')).ToArray();

    /// <summary>True for the header line that the audit policy file begins with.</summary>
    internal static bool IsAuditHeader(string line) =>
        line.StartsWith("Machine Name,", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the line is a data row whose Subcategory GUID column names the given GUID.</summary>
    internal static bool IsRowFor(string line, string guid) =>
        !IsAuditHeader(line) && CsvFields(line) is { Length: >= 7 } fields &&
        fields[3].Equals(guid, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Reads one effective audit value through AuditQuerySystemPolicy. Nothing else is launched.</summary>
internal static class AuditPolicyQuery
{
    private const int InvalidSubcategoryResult = -1;

    /// <summary>Asks the system for one subcategory and returns its raw AuditingInformation value.</summary>
    internal static AuditQueryResult QuerySubcategory(string guidText)
    {
        Guid guid = Guid.Parse(guidText);
        IntPtr buffer = IntPtr.Zero;
        try
        {
            if (AuditQuerySystemPolicy([guid], 1, out buffer) == 0)
            {
                return new AuditQueryResult(null, Marshal.GetLastWin32Error(), "AuditQuerySystemPolicy returned FALSE.");
            }

            if (buffer == IntPtr.Zero)
            {
                return new AuditQueryResult(null, InvalidSubcategoryResult, "AuditQuerySystemPolicy returned no buffer.");
            }

            PolicyInformation info = Marshal.PtrToStructure<PolicyInformation>(buffer);
            return info.AuditSubCategoryGuid == guid
                ? new AuditQueryResult(info.AuditingInformation, null, "AuditQuerySystemPolicy returned the requested subcategory.")
                : new AuditQueryResult(null, InvalidSubcategoryResult, "The returned subcategory GUID differs from the requested one.");
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                AuditFree(buffer);
            }
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern byte AuditQuerySystemPolicy([In] Guid[] subcategoryGuids, uint policyCount, out IntPtr auditPolicy);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern void AuditFree(IntPtr buffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct PolicyInformation
    {
        public Guid AuditSubCategoryGuid;
        public uint AuditingInformation;
        public Guid AuditCategoryGuid;
    }
}

/// <summary>Writes the live-save evidence JSON under the E2E artifacts root and nowhere else.</summary>
internal static class SecpolLiveSaveArtifacts
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>Writes artifacts/e2e/secpol-live-save/&lt;run-id&gt;/&lt;family&gt;.json under the artifacts root.</summary>
    internal static string Write(E2EConfig config, LiveSaveEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (!E2EConfig.IsValidRunId(config.RunId))
        {
            throw new IOException("The live-save run id is invalid.");
        }

        string artifactRoot = Path.GetFullPath(config.ArtifactsDir);
        string directory = Path.GetFullPath(Path.Combine(artifactRoot, "secpol-live-save", config.RunId));
        string rootPrefix = Path.TrimEndingDirectorySeparator(artifactRoot) + Path.DirectorySeparatorChar;
        if (!directory.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("The live-save evidence directory escaped the E2E artifacts root.");
        }

        Directory.CreateDirectory(directory);
        string path = Path.GetFullPath(Path.Combine(directory, evidence.Family + ".json"));
        if (!path.StartsWith(Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("The live-save evidence file escaped its run directory.");
        }

        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, evidence, JsonOptions);
            stream.Flush(flushToDisk: true);
        }

        return Path.GetRelativePath(config.RepoRoot, path).Replace(Path.DirectorySeparatorChar, '/');
    }
}
