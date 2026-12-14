using System.Globalization;
using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bwc.E2E.Gpedit.Interop;
using Bwc.E2E.Harness;
using Bwc.E2E.Installer;
using Microsoft.Win32;

namespace Bwc.E2E.Secpol;

/// <summary>One launch gate and the sentence that explains its outcome.</summary>
internal sealed record LiveCaseGate(string Id, bool Passed, string Detail);

/// <summary>Every launch gate of one live case, in the order they are evaluated, and the executable to start.</summary>
internal sealed record LiveCaseGateResult(IReadOnlyList<LiveCaseGate> Gates, string ShipExecutable)
{
    /// <summary>True only when every gate passed.</summary>
    internal bool Ready => Gates.All(gate => gate.Passed);

    /// <summary>The first gate that did not pass, or null when every gate passed.</summary>
    internal LiveCaseGate? Failed => Gates.FirstOrDefault(gate => !gate.Passed);

    /// <summary>The reason a live case stops before it reads anything, or null when it may run.</summary>
    internal string? Inconclusive => Failed?.Detail;

    /// <summary>One line per gate, for the artifact.</summary>
    internal IReadOnlyList<string> Lines => Gates
        .Select(gate => $"{gate.Id}={(gate.Passed ? "pass" : "fail")}: {gate.Detail}")
        .ToArray();
}

/// <summary>
/// The conditions every live Security Policy case proves before it reads a policy file, reads a registry value, or starts
/// the shipping application. An unmet gate ends the case Inconclusive with the gate's reason and never records a failed
/// check, because an unauthorized machine is not a product defect. Failure modes: docs/failure-modes/secpol-live-save.md,
/// cases 1 to 3 and 16.
/// </summary>
internal static class LiveCaseGates
{
    internal const string RunnerFolderName = "BwcElevatedRunner";

    internal const string MarkerFileName = "real-save.marker";

    internal const string NotElevated =
        "Not elevated, so no live case runs. An administrator starts the Elevated E2E runner: " +
        "node scripts/elevated-runner/run.js.";

    internal const string MarkerMissing =
        "The administrator marker is missing, so the real policy save is not authorized. An administrator runs: " +
        "powershell -NoProfile -ExecutionPolicy Bypass -File scripts\\elevated-runner\\install.ps1 -Marker";

    private const string ShipExecutableName = "BwcSecpol.exe";
    private const string FixtureVariablePrefix = "BWC_E2E_SECPOL_";
    private const int GateCount = 6;

    /// <summary>The marker an administrator creates once. Its contents are never read.</summary>
    internal static string MarkerPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        RunnerFolderName,
        MarkerFileName);

    /// <summary>Evaluates every gate in order. Reads no policy file, reads no registry value, and starts nothing.</summary>
    internal static LiveCaseGateResult Evaluate(E2EConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        string shipDirectory = InteropShip.PublishDir();
        string shipExecutable = Path.Combine(shipDirectory, ShipExecutableName);
        var gates = new List<LiveCaseGate>(GateCount);

        bool elevated = MachineNative.IsCurrentProcessElevated();
        gates.Add(new LiveCaseGate(
            "gate.elevated",
            elevated,
            elevated ? "The test process holds an elevated token." : NotElevated));

        bool marker = File.Exists(MarkerPath);
        gates.Add(new LiveCaseGate(
            "gate.marker",
            marker,
            marker
                ? $"The administrator marker exists at '{MarkerPath}'; its contents are not read."
                : MarkerMissing));

        string hostProblem = SecpolElevatedReadOnlyTests.HostFlavorProblem(config);
        gates.Add(new LiveCaseGate(
            "gate.host-flavor",
            hostProblem.Length == 0,
            hostProblem.Length == 0
                ? $"The elevated test host is E2E flavor in '{config.PublishDir}'."
                : hostProblem));

        string shipProblem = SecpolElevatedReadOnlyTests.ShipFlavorProblem(shipDirectory, shipExecutable);
        string shipEvidence = string.Join("; ", SecpolElevatedReadOnlyTests.ReadFlavorEvidence(shipDirectory));
        gates.Add(new LiveCaseGate(
            "gate.ship-publish",
            shipProblem.Length == 0,
            shipProblem.Length == 0
                ? $"The target is the verified ship application '{shipExecutable}' ({shipEvidence})."
                : shipProblem));

        string[] fixtureVariables = Environment.GetEnvironmentVariables().Keys
            .OfType<string>()
            .Where(name => name.StartsWith(FixtureVariablePrefix, StringComparison.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        gates.Add(new LiveCaseGate(
            "gate.no-fixture-environment",
            fixtureVariables.Length == 0,
            fixtureVariables.Length == 0
                ? "No Security Policy fixture selector is present in the test process."
                : $"Refused to launch because fixture selector names are present: {string.Join(", ", fixtureVariables)}."));

        bool runnerGuardHeld = GuiGate.IsHeld;
        gates.Add(new LiveCaseGate(
            "gate.runner-guard",
            runnerGuardHeld,
            runnerGuardHeld
                ? "The assembly-level serialized runner guard is active."
                : "The assembly-level GUI runner guard is not active, so one case at a time is not guaranteed."));

        return new LiveCaseGateResult(gates, shipExecutable);
    }

    /// <summary>
    /// Evaluates the gates and records them: a gate that passed is a check, the first gate that did not pass is a note, so
    /// an unauthorized run leaves no failed check behind.
    /// </summary>
    internal static LiveCaseGateResult Record(E2EConfig config, string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        LiveCaseGateResult result = Evaluate(config);
        foreach (LiveCaseGate gate in result.Gates)
        {
            if (gate.Passed)
            {
                E2EResults.Record(prefix + gate.Id, true, gate.Detail);
                continue;
            }

            E2EResults.Note(prefix + gate.Id + ".inconclusive", gate.Detail);
            break;
        }

        return result;
    }
}

/// <summary>The exact bytes of one file below the snapshot root, and its path relative to that root.</summary>
internal sealed record LiveGpoFile(string RelativePath, byte[] Bytes)
{
    /// <summary>The SHA-256 of the bytes, uppercase hexadecimal.</summary>
    internal string Sha256 => Convert.ToHexString(SHA256.HashData(Bytes));

    /// <summary>The length and hash, as the evidence and the per-file report show them.</summary>
    internal string Describe => $"{Bytes.Length} bytes, sha256 {Sha256}";
}

/// <summary>
/// A whole policy folder held in memory: every file's exact bytes, every folder's name relative to the root, and every
/// entry that could not be read. Restore writes those bytes back and reports one action per path; a comparison reports one
/// line per added, removed or changed path. Failure modes: docs/failure-modes/secpol-live-save.md, cases 17 to 20.
/// </summary>
internal sealed class LiveGpoTreeSnapshot
{
    private readonly IReadOnlyList<LiveGpoFile> _files;
    private readonly IReadOnlyList<string> _folders;
    private readonly IReadOnlyList<string> _problems;

    private LiveGpoTreeSnapshot(
        string root,
        bool exists,
        IReadOnlyList<LiveGpoFile> files,
        IReadOnlyList<string> folders,
        IReadOnlyList<string> problems)
    {
        Root = root;
        Exists = exists;
        _files = files;
        _folders = folders;
        _problems = problems;
        Digest = DigestOf(exists, files, folders);
    }

    /// <summary>The absolute folder that was read, and the only folder restore writes.</summary>
    internal string Root { get; }

    /// <summary>Whether the root existed when the snapshot was taken.</summary>
    internal bool Exists { get; }

    /// <summary>Every file the walk read, sorted by relative path.</summary>
    internal IReadOnlyList<LiveGpoFile> Files => _files;

    /// <summary>Every folder below the root, relative to it, sorted. The root itself is not listed.</summary>
    internal IReadOnlyList<string> Folders => _folders;

    /// <summary>Every entry the walk could not read, and every reparse point it refused to follow.</summary>
    internal IReadOnlyList<string> Problems => _problems;

    /// <summary>True only when the walk read every entry. A case requires this before it edits anything.</summary>
    internal bool Complete => _problems.Count == 0;

    /// <summary>The tree's SHA-256, over the entry kinds, the lower-case paths and each file's hash.</summary>
    internal string Digest { get; }

    /// <summary>A one-line summary of the snapshot, for a check note or the artifact.</summary>
    internal string Describe =>
        $"root '{Root}' {(Exists ? "present" : "absent")}, {_files.Count} files in {_folders.Count} folders, digest {Digest}";

    /// <summary>Reads every file and folder below <paramref name="root"/>. A missing root is a valid, empty state.</summary>
    internal static LiveGpoTreeSnapshot Capture(string root)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        string full = Path.GetFullPath(root);
        var files = new List<LiveGpoFile>();
        var folders = new List<string>();
        var problems = new List<string>();
        bool exists = Directory.Exists(full);
        if (exists)
        {
            Walk(full, string.Empty, files, folders, problems);
        }

        files.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.RelativePath, right.RelativePath));
        folders.Sort(StringComparer.OrdinalIgnoreCase);
        return new LiveGpoTreeSnapshot(full, exists, files, folders, problems);
    }

    /// <summary>The snapshotted file at one relative path, compared without case, or null.</summary>
    internal LiveGpoFile? Find(string relativePath) =>
        _files.FirstOrDefault(file => file.RelativePath.Equals(relativePath, StringComparison.OrdinalIgnoreCase));

    /// <summary>One line per added, removed, changed or re-foldered path. An empty list means the trees are equal.</summary>
    internal IReadOnlyList<string> CompareWith(LiveGpoTreeSnapshot other)
    {
        ArgumentNullException.ThrowIfNull(other);
        var differences = new List<string>();
        if (Exists != other.Exists)
        {
            differences.Add(Exists ? "root: present in the snapshot, absent now" : "root: absent in the snapshot, present now");
        }

        foreach (LiveGpoFile before in _files)
        {
            LiveGpoFile? after = other.Find(before.RelativePath);
            if (after is null)
            {
                differences.Add($"removed: '{before.RelativePath}' ({before.Describe})");
            }
            else if (!after.Bytes.AsSpan().SequenceEqual(before.Bytes))
            {
                differences.Add($"changed: '{before.RelativePath}' ({before.Describe} -> {after.Describe})");
            }
        }

        foreach (LiveGpoFile after in other._files.Where(file => Find(file.RelativePath) is null))
        {
            differences.Add($"added: '{after.RelativePath}' ({after.Describe})");
        }

        foreach (string folder in _folders.Where(name => !other._folders.Contains(name, StringComparer.OrdinalIgnoreCase)))
        {
            differences.Add($"folder removed: '{folder}'");
        }

        foreach (string folder in other._folders.Where(name => !_folders.Contains(name, StringComparer.OrdinalIgnoreCase)))
        {
            differences.Add($"folder added: '{folder}'");
        }

        return differences;
    }

    /// <summary>Captures the tree as it is now and compares it with this snapshot.</summary>
    internal IReadOnlyList<string> Differences() => CompareWith(Capture(Root));

    /// <summary>True when the tree under the root is back to the snapshot. The detail names every difference.</summary>
    internal bool MatchesSnapshot(out string detail)
    {
        IReadOnlyList<string> differences = Differences();
        detail = differences.Count == 0
            ? $"{_files.Count} files in {_folders.Count} folders under '{Root}' match the snapshot, digest {Digest}"
            : string.Join("; ", differences.Take(20));
        return differences.Count == 0;
    }

    /// <summary>
    /// Puts the tree back from the bytes in memory: writes each snapshotted file, deletes each file the snapshot did not
    /// have, recreates a folder the snapshot had, and removes a folder it did not have only when that folder is empty.
    /// Returns one action per path; a failure is an action, never a throw. An incomplete snapshot is never restored: a file
    /// the walk could not read is absent from it, so restoring would delete that file. It writes and deletes nothing and
    /// returns one FAILED action that lists the problems (docs/failure-modes/secpol-live-save.md, case 25).
    /// </summary>
    internal IReadOnlyList<string> Restore()
    {
        if (!Complete)
        {
            string listed = string.Join("; ", _problems.Take(3));
            string more = _problems.Count > 3 ? $"; and {_problems.Count - 3} more" : string.Empty;
            return [$"restore refused: FAILED, the snapshot is incomplete, so nothing was written or deleted ({listed}{more})"];
        }

        var actions = new List<string>();
        LiveGpoTreeSnapshot current = Capture(Root);

        if (Exists && !Directory.Exists(Root))
        {
            string? rootProblem = TryCreateFolder(Root);
            actions.Add(rootProblem is null
                ? $"root '{Root}': recreated, the snapshot had it"
                : $"root '{Root}': FAILED {rootProblem}");
        }

        foreach (LiveGpoFile file in _files)
        {
            actions.Add(RestoreFile(file, current));
        }

        foreach (LiveGpoFile extra in current._files.Where(file => Find(file.RelativePath) is null))
        {
            string path = Path.Combine(Root, extra.RelativePath);
            try
            {
                File.Delete(path);
                actions.Add($"file '{extra.RelativePath}': deleted, the snapshot had no such file");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
            {
                actions.Add($"file '{extra.RelativePath}': FAILED {error.GetType().Name}: {error.Message}");
            }
        }

        foreach (string folder in _folders.Where(name => !Directory.Exists(Path.Combine(Root, name))))
        {
            string? problem = TryCreateFolder(Path.Combine(Root, folder));
            actions.Add(problem is null
                ? $"folder '{folder}': recreated, the snapshot had it"
                : $"folder '{folder}': FAILED {problem}");
        }

        foreach (string folder in current._folders
            .Where(name => !_folders.Contains(name, StringComparer.OrdinalIgnoreCase))
            .OrderByDescending(name => name.Length))
        {
            actions.Add(RemoveCreatedFolder(folder));
        }

        if (!Exists && Directory.Exists(Root))
        {
            actions.Add(RemoveCreatedFolder(string.Empty));
        }

        return actions;
    }

    private static string? TryCreateFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return $"{error.GetType().Name}: {error.Message}";
        }
    }

    private static void Walk(
        string directory,
        string relative,
        List<LiveGpoFile> files,
        List<string> folders,
        List<string> problems)
    {
        List<FileSystemInfo>? children;
        try
        {
            children = new DirectoryInfo(directory).EnumerateFileSystemInfos().ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            problems.Add($"folder '{relative}': unreadable, {error.GetType().Name}: {error.Message}");
            return;
        }

        foreach (FileSystemInfo child in children)
        {
            string path = relative.Length == 0 ? child.Name : relative + Path.DirectorySeparatorChar + child.Name;
            if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                problems.Add($"'{path}': reparse point, not followed, so its bytes are unknown");
                continue;
            }

            if (child is DirectoryInfo)
            {
                folders.Add(path);
                Walk(child.FullName, path, files, folders, problems);
                continue;
            }

            try
            {
                files.Add(new LiveGpoFile(path, ReadBytes(child.FullName)));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
            {
                problems.Add($"file '{path}': unreadable, {error.GetType().Name}: {error.Message}");
            }
        }
    }

    private static byte[] ReadBytes(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096,
            FileOptions.SequentialScan);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private string RestoreFile(LiveGpoFile file, LiveGpoTreeSnapshot current)
    {
        LiveGpoFile? now = current.Find(file.RelativePath);
        if (now is not null && now.Bytes.AsSpan().SequenceEqual(file.Bytes))
        {
            return $"file '{file.RelativePath}': already matches the snapshot, no write";
        }

        string path = Path.Combine(Root, file.RelativePath);
        string? folderProblem = TryCreateFolder(Path.GetDirectoryName(path)!);
        if (folderProblem is not null)
        {
            return $"file '{file.RelativePath}': FAILED {folderProblem}";
        }

        try
        {
            File.WriteAllBytes(path, file.Bytes);
            return now is null
                ? $"file '{file.RelativePath}': recreated, {file.Describe}"
                : $"file '{file.RelativePath}': wrote the snapshot bytes back, {file.Describe}";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return $"file '{file.RelativePath}': FAILED {error.GetType().Name}: {error.Message}";
        }
    }

    private string RemoveCreatedFolder(string relative)
    {
        string path = relative.Length == 0 ? Root : Path.Combine(Root, relative);
        string label = relative.Length == 0 ? $"root '{Root}'" : $"folder '{relative}'";
        try
        {
            if (!Directory.Exists(path))
            {
                return $"{label}: already absent";
            }

            if (Directory.EnumerateFileSystemEntries(path).Any())
            {
                return $"{label}: left in place, the snapshot had no such folder and it is not empty";
            }

            Directory.Delete(path, recursive: false);
            return $"{label}: deleted, the snapshot had no such folder";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return $"{label}: FAILED {error.GetType().Name}: {error.Message}";
        }
    }

    private static string DigestOf(bool exists, IReadOnlyList<LiveGpoFile> files, IReadOnlyList<string> folders)
    {
        var text = new StringBuilder();
        text.Append(exists ? "present" : "missing").Append('\n');
        foreach (string folder in folders)
        {
            text.Append("dir|").Append(folder.ToLowerInvariant()).Append('\n');
        }

        foreach (LiveGpoFile file in files)
        {
            text.Append("file|")
                .Append(file.RelativePath.ToLowerInvariant())
                .Append('|')
                .Append(file.Bytes.Length)
                .Append('|')
                .Append(file.Sha256)
                .Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()))).ToLowerInvariant();
    }
}

/// <summary>One record of a Registry.pol file: its key path, value name, type number, raw data and file offset.</summary>
internal sealed record PolFileRecord(string KeyPath, string ValueName, uint DataType, byte[] Data, int Offset)
{
    /// <summary>The record as a check note or the artifact shows it.</summary>
    internal string Describe =>
        $"'{KeyPath}'; '{ValueName}'; {PolFileReader.TypeName(DataType)}; {Data.Length} bytes at offset {Offset}";
}

/// <summary>A parsed Registry.pol: its header version, the records that parsed, and what stopped the parse.</summary>
internal sealed record PolFileContent(uint Version, IReadOnlyList<PolFileRecord> Records, string? Problem)
{
    /// <summary>True only when the whole file parsed.</summary>
    internal bool Valid => Problem is null;

    /// <summary>The last record for one key path and value name, compared without case, or null.</summary>
    internal PolFileRecord? Find(string keyPath, string valueName) =>
        Records.LastOrDefault(record =>
            record.KeyPath.Equals(keyPath, StringComparison.OrdinalIgnoreCase) &&
            record.ValueName.Equals(valueName, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The test's own Registry.pol reader, which never calls product code so a product bug cannot hide in its own parser. It
/// checks the header, both name terminators, the declared size against the bytes that remain, the closing bracket and the
/// end of the file, and returns a problem instead of a plausible record list. Raw data is kept, so a comparison compares
/// the bytes the file holds and never a reformatted copy. The delimiters are UTF-16LE characters of two bytes each, as
/// Windows writes them (MS-GPREG), and a name is scanned two bytes at a time from its own first byte.
/// </summary>
internal static class PolFileReader
{
    /// <summary>The only header version the format defines.</summary>
    internal const uint SupportedVersion = 1;

    private const int HeaderLength = 8;
    private const int CharLength = 2;
    private const char OpenBracket = '[';
    private const char CloseBracket = ']';
    private const char Separator = ';';
    private const byte Terminator = 0;

    /// <summary>Reads one file. A missing or unreadable file is a problem, never a throw.</summary>
    internal static PolFileContent Read(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!File.Exists(path))
        {
            return new PolFileContent(0, [], $"the file '{path}' is missing");
        }

        try
        {
            return Parse(File.ReadAllBytes(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return new PolFileContent(0, [], $"the file '{path}' could not be read: {error.GetType().Name}: {error.Message}");
        }
    }

    /// <summary>Parses one file's bytes. The records list holds only the records that parsed completely.</summary>
    internal static PolFileContent Parse(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var records = new List<PolFileRecord>();
        if (bytes.Length < HeaderLength)
        {
            return Fail(0, records, $"the file is {bytes.Length} bytes, shorter than the {HeaderLength} byte header");
        }

        if (bytes[0] != (byte)'P' || bytes[1] != (byte)'R' || bytes[2] != (byte)'e' || bytes[3] != (byte)'g')
        {
            return Fail(0, records, "the header does not spell PReg");
        }

        uint version = BitConverter.ToUInt32(bytes, 4);
        if (version != SupportedVersion)
        {
            return Fail(version, records, $"the header version is {version}, not {SupportedVersion}");
        }

        int index = HeaderLength;
        while (index < bytes.Length)
        {
            if (!ReadRecord(bytes, ref index, out PolFileRecord? record, out string problem))
            {
                return Fail(version, records, problem);
            }

            records.Add(record!);
        }

        return new PolFileContent(version, records.ToArray(), null);
    }

    /// <summary>The registry type name of a PReg type number.</summary>
    internal static string TypeName(uint type) => type switch
    {
        0 => "REG_NONE",
        1 => "REG_SZ",
        2 => "REG_EXPAND_SZ",
        3 => "REG_BINARY",
        4 => "REG_DWORD",
        5 => "REG_DWORD_BIG_ENDIAN",
        6 => "REG_LINK",
        7 => "REG_MULTI_SZ",
        11 => "REG_QWORD",
        _ => "type " + type.ToString(CultureInfo.InvariantCulture),
    };

    private static PolFileContent Fail(uint version, List<PolFileRecord> records, string problem) =>
        new(version, records.ToArray(), problem);

    private static bool ReadRecord(byte[] bytes, ref int index, out PolFileRecord? record, out string problem)
    {
        record = null;
        int start = index;
        if (!IsChar(bytes, index, OpenBracket))
        {
            problem = $"the record at offset {start} does not start with '['";
            return false;
        }

        index += CharLength;
        if (!TryReadName(bytes, ref index, out string keyPath, out string nameProblem))
        {
            problem = $"the key path of the record at offset {start}: {nameProblem}";
            return false;
        }

        if (keyPath.Length == 0)
        {
            problem = $"the record at offset {start} has an empty key path";
            return false;
        }

        if (!TryReadSeparator(bytes, ref index, out string separatorProblem))
        {
            problem = $"the record at offset {start}: {separatorProblem}";
            return false;
        }

        if (!TryReadName(bytes, ref index, out string valueName, out nameProblem))
        {
            problem = $"the value name of the record at offset {start}: {nameProblem}";
            return false;
        }

        if (!TryReadSeparator(bytes, ref index, out separatorProblem))
        {
            problem = $"the record at offset {start}: {separatorProblem}";
            return false;
        }

        if (!TryReadNumber(bytes, ref index, out uint dataType))
        {
            problem = $"the data type of the record at offset {start} is truncated";
            return false;
        }

        if (!TryReadSeparator(bytes, ref index, out separatorProblem))
        {
            problem = $"the record at offset {start}: {separatorProblem}";
            return false;
        }

        if (!TryReadNumber(bytes, ref index, out uint size))
        {
            problem = $"the size of the record at offset {start} is truncated";
            return false;
        }

        if (!TryReadSeparator(bytes, ref index, out separatorProblem))
        {
            problem = $"the record at offset {start}: {separatorProblem}";
            return false;
        }

        if (size > (uint)(bytes.Length - index))
        {
            problem =
                $"the record at offset {start} declares {size} data bytes with {bytes.Length - index} left in the file";
            return false;
        }

        byte[] data = bytes.AsSpan(index, (int)size).ToArray();
        index += (int)size;
        if (!IsChar(bytes, index, CloseBracket))
        {
            problem = $"the record at offset {start} does not close with ']'";
            return false;
        }

        index += CharLength;
        record = new PolFileRecord(keyPath, valueName, dataType, data, start);
        problem = string.Empty;
        return true;
    }

    private static bool TryReadName(byte[] bytes, ref int index, out string value, out string problem)
    {
        int start = index;
        while (index + 1 < bytes.Length)
        {
            if (bytes[index] == Terminator && bytes[index + 1] == Terminator)
            {
                value = Encoding.Unicode.GetString(bytes, start, index - start);
                index += 2;
                problem = string.Empty;
                return true;
            }

            index += 2;
        }

        value = string.Empty;
        problem = "the name is not terminated by two zero bytes";
        return false;
    }

    private static bool TryReadSeparator(byte[] bytes, ref int index, out string problem)
    {
        if (IsChar(bytes, index, Separator))
        {
            index += CharLength;
            problem = string.Empty;
            return true;
        }

        problem = bytes.Length - index < CharLength
            ? "the record ends before a ';'"
            : $"the character at offset {index} is not ';'";
        return false;
    }

    /// <summary>True when the two bytes at the offset are the UTF-16LE character, and both bytes exist.</summary>
    private static bool IsChar(byte[] bytes, int index, char expected) =>
        index >= 0 && bytes.Length - index >= CharLength &&
        bytes[index] == (byte)expected && bytes[index + 1] == (byte)(expected >> 8);

    private static bool TryReadNumber(byte[] bytes, ref int index, out uint value)
    {
        if (bytes.Length - index < sizeof(uint))
        {
            value = 0;
            return false;
        }

        value = BitConverter.ToUInt32(bytes, index);
        index += sizeof(uint);
        return true;
    }
}

/// <summary>One registry value's presence, kind and data, kept exactly as it was read.</summary>
internal sealed record LiveRegistryValue(bool Present, RegistryValueKind Kind, object? Data)
{
    /// <summary>The data as canonical bytes, so two values are compared without formatting either of them.</summary>
    internal byte[] Canonical => Data switch
    {
        null => [],
        int number => BitConverter.GetBytes(number),
        long wide => BitConverter.GetBytes(wide),
        string text => Encoding.Unicode.GetBytes(text),
        string[] lines => Encoding.Unicode.GetBytes(string.Join("\0", lines) + "\0"),
        byte[] raw => raw,
        _ => Encoding.Unicode.GetBytes(Convert.ToString(Data, CultureInfo.InvariantCulture) ?? string.Empty),
    };

    /// <summary>The SHA-256 of the canonical bytes, or an empty string for an absent value.</summary>
    internal string Sha256 => Present ? Convert.ToHexString(SHA256.HashData(Canonical)) : string.Empty;

    /// <summary>The kind, the length and the hash, as a check note or the artifact shows them.</summary>
    internal string Describe => Present ? $"{Kind}, {Canonical.Length} bytes, sha256 {Sha256}" : "absent";

    /// <summary>The data in a short readable form. Binary data is cut at 32 bytes.</summary>
    internal string Display => Present
        ? Data switch
        {
            null => "empty",
            string text => text,
            string[] lines => string.Join(" | ", lines),
            byte[] raw => raw.Length <= 32
                ? Convert.ToHexString(raw)
                : Convert.ToHexString(raw.AsSpan(0, 32)) + "...",
            _ => Convert.ToString(Data, CultureInfo.InvariantCulture) ?? string.Empty,
        }
        : "absent";

    /// <summary>True when both values have the same presence, kind and canonical bytes.</summary>
    internal bool SameAs(LiveRegistryValue other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Present == other.Present &&
            (!Present || (Kind == other.Kind && Canonical.AsSpan().SequenceEqual(other.Canonical)));
    }
}

/// <summary>Whether the containing key existed, the value's state, and the error when it could not be read.</summary>
internal sealed record LiveRegistrySnapshot(bool KeyPresent, LiveRegistryValue Value, string? Error)
{
    /// <summary>True only when the read succeeded, so an empty value is never mistaken for a failed read.</summary>
    internal bool Readable => Error is null;

    /// <summary>What the read found, or why it failed.</summary>
    internal string Describe =>
        Error is not null ? $"unreadable: {Error}" : $"key {(KeyPresent ? "present" : "absent")}, value {Value.Describe}";

    /// <summary>True when both snapshots were readable and agree on the key and the value.</summary>
    internal bool SameAs(LiveRegistrySnapshot other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Readable && other.Readable && KeyPresent == other.KeyPresent && Value.SameAs(other.Value);
    }
}

/// <summary>What a repair attempt found: whether an edit was attributed, whether a write happened, and why.</summary>
internal sealed record LiveRepairResult(bool Attributed, bool Repaired, string Detail);

/// <summary>
/// One registry value under the 64-bit view: its snapshot, its comparison with the value now, and the repair of a change
/// this case can attribute to its own edit. A value that differs from the snapshot for any other reason is left in place
/// and reported. Failure modes: docs/failure-modes/secpol-live-save.md, cases 22 and 23.
/// </summary>
internal sealed class LiveRegistryState
{
    private readonly RegistryHive _hive;
    private readonly string _keyPath;
    private readonly string _valueName;
    private readonly List<string> _actions = [];

    private LiveRegistryState(RegistryHive hive, string keyPath, string valueName)
    {
        _hive = hive;
        _keyPath = keyPath;
        _valueName = valueName;
    }

    /// <summary>The key path, below its hive, that holds the value.</summary>
    internal string KeyPath => _keyPath;

    /// <summary>The value name the state holds.</summary>
    internal string ValueName => _valueName;

    /// <summary>The whole path, as a check note or the artifact shows it.</summary>
    internal string DisplayPath => $"{_hive}\\{_keyPath}\\{_valueName}";

    /// <summary>The state taken before the case changed anything, or null.</summary>
    internal LiveRegistrySnapshot? Before { get; private set; }

    /// <summary>The edit this case performed or observed, which is what makes a later repair attributable.</summary>
    internal LiveRegistryValue? Edit { get; private set; }

    /// <summary>Every snapshot, write, edit and repair action in the order it happened.</summary>
    internal IReadOnlyList<string> Actions => _actions;

    /// <summary>The result of the last restore, for the artifact.</summary>
    internal string RestoreDetail { get; private set; } = "not-run";

    private static LiveRegistryValue Absent => new(false, RegistryValueKind.Unknown, null);

    /// <summary>Holds one value of one key. The live cases bind LocalMachine; the self test binds CurrentUser.</summary>
    internal static LiveRegistryState ForValue(RegistryHive hive, string keyPath, string valueName)
    {
        ArgumentException.ThrowIfNullOrEmpty(keyPath);
        ArgumentException.ThrowIfNullOrEmpty(valueName);
        return new LiveRegistryState(hive, keyPath, valueName);
    }

    /// <summary>Reads the value as it is now, through the 64-bit view and without expanding it.</summary>
    internal LiveRegistrySnapshot Capture()
    {
        try
        {
            using RegistryKey root = RegistryKey.OpenBaseKey(_hive, RegistryView.Registry64);
            using RegistryKey? key = root.OpenSubKey(_keyPath, writable: false);
            if (key is null)
            {
                return new LiveRegistrySnapshot(false, Absent, null);
            }

            string? name = key.GetValueNames()
                .FirstOrDefault(candidate => candidate.Equals(_valueName, StringComparison.OrdinalIgnoreCase));
            if (name is null)
            {
                return new LiveRegistrySnapshot(true, Absent, null);
            }

            object? data = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            RegistryValueKind kind = key.GetValueKind(name);
            return new LiveRegistrySnapshot(true, new LiveRegistryValue(true, kind, data ?? Array.Empty<byte>()), null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or InvalidCastException)
        {
            return new LiveRegistrySnapshot(false, Absent, $"{error.GetType().Name}: {error.Message}");
        }
    }

    /// <summary>Holds the value's current state. Call this before the case changes anything.</summary>
    internal LiveRegistrySnapshot TakeSnapshot()
    {
        Before = Capture();
        _actions.Add($"snapshot: {Before.Describe}");
        return Before;
    }

    /// <summary>Records an edit the case observed elsewhere, such as a save by the shipping application.</summary>
    internal string RecordEdit(RegistryValueKind kind, object data)
    {
        ArgumentNullException.ThrowIfNull(data);
        Edit = new LiveRegistryValue(true, kind, data);
        string detail = $"the case reported an edit to {Edit.Describe}";
        _actions.Add("edit: " + detail);
        return detail;
    }

    /// <summary>Records an edit that removed the value.</summary>
    internal string RecordRemoval()
    {
        Edit = Absent;
        const string Detail = "the case reported that the value was removed";
        _actions.Add("edit: " + Detail);
        return Detail;
    }

    /// <summary>Writes the value through the 64-bit view and records the edit, so a later repair is attributed.</summary>
    internal bool Write(object data, RegistryValueKind kind, out string detail)
    {
        ArgumentNullException.ThrowIfNull(data);
        var value = new LiveRegistryValue(true, kind, data);
        if (!Apply(value, out detail))
        {
            return false;
        }

        Edit = value;
        return true;
    }

    /// <summary>Deletes the value through the 64-bit view and records the edit.</summary>
    internal bool Remove(out string detail)
    {
        if (!Apply(Absent, out detail))
        {
            return false;
        }

        Edit = Absent;
        return true;
    }

    /// <summary>
    /// Restores the snapshot only when the value now equals the edit this case recorded. A value changed by anything else
    /// is left in place, and the detail says so. Never throws.
    /// </summary>
    internal LiveRepairResult Repair()
    {
        if (Before is null)
        {
            return Conclude(new LiveRepairResult(false, false, "no snapshot was taken, so nothing was restored"));
        }

        LiveRegistrySnapshot current = Capture();
        if (!current.Readable)
        {
            return Conclude(new LiveRepairResult(
                false,
                false,
                $"the current value could not be read and was left in place: {current.Error}"));
        }

        if (current.SameAs(Before))
        {
            return Conclude(new LiveRepairResult(
                Edit is not null,
                false,
                $"'{DisplayPath}' already matches the snapshot, so no write was made"));
        }

        if (Edit is null)
        {
            return Conclude(new LiveRepairResult(
                false,
                false,
                $"'{DisplayPath}' differs from the snapshot, and no edit is attributed to this case, so it was left in place"));
        }

        if (!current.Value.SameAs(Edit))
        {
            return Conclude(new LiveRepairResult(
                false,
                false,
                $"'{DisplayPath}' differs from the edit this case recorded ({Edit.Describe}), so it was left in place"));
        }

        if (!Before.KeyPresent)
        {
            return Conclude(new LiveRepairResult(
                true,
                false,
                $"the key '{_hive}\\{_keyPath}' did not exist before this case, so it was not recreated"));
        }

        bool written = Apply(Before.Value, out string detail);
        return Conclude(new LiveRepairResult(
            true,
            written,
            written ? $"restored the snapshot of '{DisplayPath}': {detail}" : $"'{DisplayPath}' was not restored: {detail}"));
    }

    /// <summary>The finally path: one repair attempt, and every action this state recorded.</summary>
    internal IReadOnlyList<string> Restore()
    {
        LiveRepairResult result = Repair();
        RestoreDetail = result.Detail;
        return _actions;
    }

    /// <summary>True when the value now equals the snapshot. The detail names both states.</summary>
    internal bool MatchesSnapshot(out string detail)
    {
        if (Before is null)
        {
            detail = "no snapshot was taken";
            return false;
        }

        LiveRegistrySnapshot current = Capture();
        detail = $"before {Before.Describe}; now {current.Describe}";
        return current.SameAs(Before);
    }

    private LiveRepairResult Conclude(LiveRepairResult result)
    {
        _actions.Add("repair: " + result.Detail);
        return result;
    }

    private bool Apply(LiveRegistryValue value, out string detail)
    {
        try
        {
            using RegistryKey root = RegistryKey.OpenBaseKey(_hive, RegistryView.Registry64);
            using RegistryKey? key = root.OpenSubKey(_keyPath, writable: true);
            if (key is null)
            {
                detail = $"the key '{_hive}\\{_keyPath}' does not exist, so '{DisplayPath}' was not changed";
                _actions.Add("write: FAILED " + detail);
                return false;
            }

            if (value.Present)
            {
                key.SetValue(_valueName, value.Data ?? Array.Empty<byte>(), value.Kind);
                detail = $"wrote {value.Describe} to '{DisplayPath}'";
            }
            else
            {
                key.DeleteValue(_valueName, throwOnMissingValue: false);
                detail = $"deleted the value '{DisplayPath}'";
            }

            _actions.Add("write: " + detail);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or InvalidCastException)
        {
            detail = $"FAILED {error.GetType().Name}: {error.Message}";
            _actions.Add("write: " + detail);
            return false;
        }
    }
}

/// <summary>
/// The sandbox key of the shared support's own tests, under HKCU\Software\BWC-E2E\&lt;run id&gt;, so the same 64-bit code
/// path runs unelevated and no HKLM value is written. Nothing outside that subtree is touched.
/// </summary>
internal static class LiveRegistrySandbox
{
    private const string ParentPath = @"Software\BWC-E2E";
    private const string FolderName = "secpol-livecase-support";

    /// <summary>The subtree of this run that every sandbox key of the support lives in.</summary>
    internal static string RootPath(E2EConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return $@"{ParentPath}\{config.RunId}\{FolderName}";
    }

    /// <summary>One sandbox key below the run's subtree.</summary>
    internal static string KeyPath(E2EConfig config, string name) => RootPath(config) + @"\" + name;

    /// <summary>Creates the key if it is missing and sets one DWORD value in it.</summary>
    internal static void WriteDword(string keyPath, string valueName, int value)
    {
        using RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using RegistryKey key = root.CreateSubKey(keyPath, writable: true)
            ?? throw new InvalidOperationException($"Could not create the sandbox key '{keyPath}'.");
        key.SetValue(valueName, value, RegistryValueKind.DWord);
    }

    /// <summary>Reads one DWORD value, or null when it or its key is missing.</summary>
    internal static int? ReadDword(string keyPath, string valueName)
    {
        using RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using RegistryKey? key = root.OpenSubKey(keyPath, writable: false);
        object? value = key?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return value is null ? null : Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    /// <summary>Removes the whole sandbox subtree of this run. A missing subtree is not an error.</summary>
    internal static void Remove(E2EConfig config)
    {
        using RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        root.DeleteSubKeyTree(RootPath(config), throwOnMissingSubKey: false);
    }
}

/// <summary>One attempt to write the case artifact, and the path rule it was checked against.</summary>
internal sealed record LiveCaseWriteAttempt(string Target, string Relative, bool Accepted, string Detail);

/// <summary>
/// The evidence of one shared-support case: the artifact writes it attempted, the ones it accepted, the restore results,
/// and every problem. It is filled step by step and written in finally, so a case that stops early still leaves what it
/// reached. Failure modes: docs/failure-modes/secpol-live-save.md, case 21.
/// </summary>
internal sealed class LiveCaseEvidence(string slug, string runId, DateTimeOffset startedUtc)
{
    public int SchemaVersion { get; } = 1;

    public string Slug { get; } = slug;

    public string RunId { get; } = runId;

    public DateTimeOffset StartedUtc { get; } = startedUtc;

    public DateTimeOffset? CompletedUtc { get; set; }

    public string Outcome { get; set; } = "not-run";

    public string? Reason { get; set; }

    public List<string> Gates { get; } = [];

    public List<string> Sandbox { get; } = [];

    public List<LiveCaseWriteAttempt> AttemptedWrites { get; } = [];

    public List<string> AcceptedWrites { get; } = [];

    public List<string> GpoTreeActions { get; } = [];

    public List<string> GpoDifferences { get; } = [];

    public List<string> PolFileRecords { get; } = [];

    public List<string> RegistryActions { get; } = [];

    public string RegistryRestore { get; set; } = "not-run";

    public List<string> RestoreActions { get; } = [];

    public string RestoreResult { get; set; } = "not-run";

    public List<string> Problems { get; } = [];

    public string? ArtifactPath { get; set; }

    /// <summary>Checks one path against the artifact rule and records the attempt, accepted or refused.</summary>
    internal string Attempt(E2EConfig config, string target)
    {
        ArgumentNullException.ThrowIfNull(config);
        string problem;
        try
        {
            problem = LiveCaseArtifacts.Refuse(config, target);
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
        {
            problem = $"{error.GetType().Name}: {error.Message}";
        }

        string relative = LiveCaseArtifacts.Relative(config, target);
        bool accepted = problem.Length == 0;
        AttemptedWrites.Add(new LiveCaseWriteAttempt(
            target,
            relative,
            accepted,
            accepted ? "accepted: the path is inside the case folder of this run" : "refused: " + problem));
        if (accepted)
        {
            AcceptedWrites.Add(relative);
        }

        return problem;
    }

    /// <summary>Writes the artifact. A refusal or a write failure becomes a problem, never a throw.</summary>
    internal string? Write(E2EConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        CompletedUtc = DateTimeOffset.UtcNow;
        string target = LiveCaseArtifacts.PathFor(config, Slug);
        if (Attempt(config, target).Length != 0)
        {
            return null;
        }

        try
        {
            ArtifactPath = LiveCaseArtifacts.Relative(config, target);
            LiveCaseArtifacts.Write(config, this);
            return ArtifactPath;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Problems.Add($"{error.GetType().Name}: {error.Message}");
            return null;
        }
    }
}

/// <summary>
/// Writes the shared support's per-case artifact below artifacts/e2e/secpol-live-save/&lt;run-id&gt; and nowhere else. The
/// file opens with FileMode.CreateNew, so an existing artifact is never replaced.
/// </summary>
internal static class LiveCaseArtifacts
{
    /// <summary>The one folder shared artifacts live in, below the E2E artifacts root.</summary>
    internal const string CaseFolder = "secpol-live-save";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>The shared artifact folder, resolved.</summary>
    internal static string Root(E2EConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return Path.GetFullPath(Path.Combine(config.ArtifactsDir, CaseFolder));
    }

    /// <summary>The artifact path of one case: the case folder of this run, and the slug as the file name.</summary>
    internal static string PathFor(E2EConfig config, string slug)
    {
        if (!IsSimpleName(slug))
        {
            throw new IOException($"The case slug '{slug}' is not a plain file name.");
        }

        return Path.Combine(Root(config), config.RunId, slug + ".json");
    }

    /// <summary>
    /// The empty string when the path may be written, or the reason it may not. A path is accepted only below the shared
    /// folder and only inside the case folder of this run.
    /// </summary>
    internal static string Refuse(E2EConfig config, string path)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (string.IsNullOrWhiteSpace(path))
        {
            return "the path is empty";
        }

        if (!E2EConfig.IsValidRunId(config.RunId))
        {
            return $"the run id '{config.RunId}' is not a plain name";
        }

        string root = Root(config);
        string candidate = Path.GetFullPath(path);
        string rootPrefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return $"'{candidate}' is outside '{root}'";
        }

        string runFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(root, config.RunId))) +
            Path.DirectorySeparatorChar;
        return candidate.StartsWith(runFolder, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : $"'{candidate}' is outside the case folder of run '{config.RunId}'";
    }

    /// <summary>The path as the artifact and the check notes show it: relative to the repository root.</summary>
    internal static string Relative(E2EConfig config, string path)
    {
        ArgumentNullException.ThrowIfNull(config);
        return Path.GetRelativePath(config.RepoRoot, Path.GetFullPath(path))
            .Replace(Path.DirectorySeparatorChar, '/');
    }

    /// <summary>Writes one artifact and returns its repository-relative path. Refuses any path outside it.</summary>
    internal static string Write(E2EConfig config, LiveCaseEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        string path = PathFor(config, evidence.Slug);
        string refusal = Refuse(config, path);
        if (refusal.Length != 0)
        {
            throw new IOException(refusal);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, evidence, JsonOptions);
            stream.Flush(flushToDisk: true);
        }

        return Relative(config, path);
    }

    private static bool IsSimpleName(string name) =>
        name.Length > 0 && name.All(character => char.IsAsciiLetterOrDigit(character) || character == '-');
}
