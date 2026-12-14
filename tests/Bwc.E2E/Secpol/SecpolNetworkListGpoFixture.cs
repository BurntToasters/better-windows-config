using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Bwc.E2E.Harness;
using Bwc.Gpo.Pol;
using Bwc.Gpo.Store;

namespace Bwc.E2E.Secpol;

/// <summary>Seeds read-only Network List GPO GUI cases inside one run-root-confined local GPO sandbox.</summary>
internal sealed class SecpolNetworkListGpoFixture
{
    internal const string LocalGpoRootVariable = "BWC_E2E_SECPOL_NETWORK_LIST_GPO_ROOT";
    internal const string LocalGpoFixtureVariable = "BWC_E2E_SECPOL_NETWORK_LIST_GPO_FIXTURE";
    private const string PolicyRoot = @"SOFTWARE\Policies\Microsoft\Windows NT\CurrentVersion\NetworkList\Signatures";
    private const int MaximumRawFixtureBytes = 64 * 1024;
    private const uint UnknownRegistryType = 0xDEADBEEF;

    private readonly SandboxGpoStorePolicy _policy;

    private SecpolNetworkListGpoFixture(string dataRoot, string sandboxRoot)
    {
        DataRoot = dataRoot;
        SandboxRoot = sandboxRoot;
        string gpoRoot = Path.Combine(sandboxRoot, "gpo");
        GpoRoot = gpoRoot;
        PolicyPath = GpoFileNames.PolPath(gpoRoot, GpoSide.Machine);
        string backupRoot = gpoRoot + ".backup";
        _policy = new SandboxGpoStorePolicy(gpoRoot, dataRoot, backupRoot);
    }

    internal string DataRoot { get; }

    internal string SandboxRoot { get; }

    internal string GpoRoot { get; }

    internal string PolicyPath { get; }

    internal GpoStore OpenStore() => new(_policy);

    internal void SetDwordValue(uint value)
    {
        byte[] data = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32LittleEndian(data, value);
        var store = new GpoStore(_policy);
        _ = store.Save(GpoSide.Machine, edit =>
        {
            PolDocument pol = edit.Pol;
            pol.SetValue(PolicyRoot, "DwordFixture", PolValueType.DWord, data);
        });
    }

    internal void SetMalformedPolicyBytes(ReadOnlySpan<byte> bytes)
    {
        if (PolDocument.TryParse(bytes, out _, out _))
        {
            throw new ArgumentException("Expected invalid policy fixture data.", nameof(bytes));
        }

        WriteBoundedPolicyBytes(bytes);
    }

    internal IReadOnlyDictionary<string, string> EnvironmentFor(string runtimeFixture) =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [E2EConfig.DataRootEnvironmentVariable] = DataRoot,
            [LocalGpoRootVariable] = GpoRoot,
            [LocalGpoFixtureVariable] = "read",
            ["BWC_E2E_SECPOL_NETWORK_LIST_FIXTURE"] = runtimeFixture,
        };

    internal string SourceFingerprint => Directory.Exists(PolicyPath)
        ? "directory"
        : File.Exists(PolicyPath)
            ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(PolicyPath))).ToLowerInvariant()
            : "absent";

    internal string[] FilesAndDirectories()
    {
        if (!Directory.Exists(SandboxRoot))
        {
            return File.Exists(SandboxRoot)
                ? ["ROOT:file:" + HashFile(SandboxRoot)]
                : ["ROOT:absent"];
        }

        FileAttributes rootAttributes = File.GetAttributes(SandboxRoot);
        if ((rootAttributes & FileAttributes.ReparsePoint) != 0)
        {
            return ["ROOT:reparse:" + ((int)rootAttributes).ToString("X8", System.Globalization.CultureInfo.InvariantCulture)];
        }

        var entries = new List<string> { "ROOT:directory" };
        var pending = new Stack<string>();
        pending.Push(SandboxRoot);
        while (pending.Count > 0)
        {
            string current = pending.Pop();
            foreach (string path in Directory.EnumerateFileSystemEntries(current))
            {
                string relative = Path.GetRelativePath(SandboxRoot, path).Replace('/', '\\');
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    entries.Add("R:" + relative + ":" + ((int)attributes).ToString("X8", System.Globalization.CultureInfo.InvariantCulture));
                }
                else if ((attributes & FileAttributes.Directory) != 0)
                {
                    entries.Add("D:" + relative);
                    pending.Push(path);
                }
                else
                {
                    entries.Add("F:" + relative + ":" + HashFile(path));
                }
            }
        }

        return entries.OrderBy(path => path, StringComparer.Ordinal).ToArray();
    }

    internal static SecpolNetworkListGpoFixture Create(string dataRoot, string name, string scenario)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(scenario);
        string root = Path.GetFullPath(dataRoot);
        Directory.CreateDirectory(root);
        string sandboxRoot = Path.Combine(root, "nlm-fixtures", name);
        var fixture = new SecpolNetworkListGpoFixture(root, sandboxRoot);
        fixture.Seed(scenario.Trim().ToLowerInvariant());
        return fixture;
    }

    private void Seed(string scenario)
    {
        switch (scenario)
        {
            case "records":
                SeedRecords();
                break;
            case "missing":
                break;
            case "valid-zero":
                WriteBoundedPolicyBytes(PolDocument.Create().ToBytes());
                break;
            case "malformed":
                WriteBoundedPolicyBytes([0x01, 0x02, 0x03, 0x04]);
                break;
            case "denied":
                _policy.EnsureWriteAllowed(PolicyPath);
                Directory.CreateDirectory(Path.GetDirectoryName(PolicyPath)!);
                Directory.CreateDirectory(PolicyPath);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario), "Unknown Network List GPO fixture scenario.");
        }
    }

    private void SeedRecords()
    {
        var store = new GpoStore(_policy);
        _ = store.Save(GpoSide.Machine, edit =>
        {
            PolDocument pol = edit.Pol;
            pol.SetValue(PolicyRoot, "ReadableFixture", PolValueType.String, Utf16("Original duplicate value"));
            pol.SetValue(PolicyRoot, "DwordFixture", PolValueType.DWord, [0x2A, 0x00, 0x00, 0x00]);
            pol.SetValue(PolicyRoot, "BinaryFixture", PolValueType.Binary, [0xDE, 0xAD, 0xBE, 0xEF]);
            pol.AddDeleteInstruction(PolicyRoot, "OldFixture");
            pol.AddDeleteValuesInstruction(PolicyRoot);
            pol.AddSoftInstruction(PolicyRoot, "FutureFixture");
            pol.SetValue(PolicyRoot.ToLowerInvariant() + "\\{fixture-guid}", "ChildFixture", PolValueType.String, Utf16("Child value"));
            pol.SetValue(PolicyRoot + "Extra", "ShouldNotAppear", PolValueType.String, Utf16("Sibling prefix"));
        });

        PolDocument parsed = store.Open().Machine.Pol
            ?? throw new InvalidDataException("The seeded Network List policy model could not be reopened.");
        using var output = new MemoryStream();
        output.Write(PolDocument.Create().ToBytes());
        foreach (PolRecord record in parsed.EnumerateRecords()) output.Write(record.RawBytes.Span);
        WriteRawRecord(output, PolicyRoot, "UnknownTypeFixture", UnknownRegistryType, [0xDE, 0xAD, 0xBE, 0xEF]);
        WriteRawRecord(
            output,
            PolicyRoot.ToLowerInvariant(),
            "readablefixture",
            (uint)PolValueType.String,
            Utf16("Readable fixture value; last duplicate wins"));
        string parentKey = PolicyRoot[..PolicyRoot.LastIndexOf('\\')];
        WriteRawRecord(output, parentKey, "**DeleteKeys", (uint)PolValueType.String, [0x20, 0x00, 0x00, 0x00]);
        WriteBoundedPolicyBytes(output.ToArray());
    }

    private void WriteBoundedPolicyBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaximumRawFixtureBytes)
        {
            throw new InvalidDataException($"Network List raw fixture exceeds the {MaximumRawFixtureBytes} byte bound.");
        }

        new GpoFileWriter(_policy).WriteAtomic(PolicyPath, bytes);
    }

    private static byte[] Utf16(string text) => Encoding.Unicode.GetBytes(text + "\0");

    private static string HashFile(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private static void WriteRawRecord(Stream output, string key, string valueName, uint type, ReadOnlySpan<byte> data)
    {
        WriteChar(output, '[');
        WriteText(output, key);
        WriteChar(output, ';');
        WriteText(output, valueName);
        WriteChar(output, ';');
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(number, type);
        output.Write(number);
        WriteChar(output, ';');
        BinaryPrimitives.WriteUInt32LittleEndian(number, checked((uint)data.Length));
        output.Write(number);
        WriteChar(output, ';');
        output.Write(data);
        WriteChar(output, ']');
    }

    private static void WriteText(Stream output, string value)
    {
        foreach (char character in value) WriteChar(output, character);
        WriteChar(output, '\0');
    }

    private static void WriteChar(Stream output, char value)
    {
        Span<byte> bytes = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        output.Write(bytes);
    }
}
