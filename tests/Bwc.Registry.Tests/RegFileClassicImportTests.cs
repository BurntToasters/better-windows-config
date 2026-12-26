#if BWC_E2E
using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Registry.Tests;

/// <summary>
/// Replays every text of classic/reg-import.json through the importer and compares the names, types and
/// bytes with what reg.exe of Windows stored for the same text. The differences BWC keeps on purpose are
/// listed here with their reason, so a new difference fails.
/// </summary>
[TestClass]
public sealed class RegFileClassicImportTests
{
    private const string OnlyTheSeed = "K|\nV||seed|1|73000000";

    // Name of the case, and the tree BWC must end with instead of the recorded one. The reasons are in
    // docs/failure-modes/reg-import.md section 7.
    private static readonly Dictionary<string, string> Differences = new(StringComparer.Ordinal)
    {
        // A string with no closing quote: everything up to the next quote is skipped, so nothing inside it runs.
        ["text: name unterminated"] = OnlyTheSeed,
        ["text: str unterminated"] = OnlyTheSeed,
        ["text: str ends \\\""] = OnlyTheSeed,
        ["text: str unterminated + key"] = OnlyTheSeed,
        ["more: key line inside an open string"] = OnlyTheSeed + "\nV||b|1|6b006500700074000000",

        // Classic cuts a name at a NUL, which names another key or value.
        ["text: real nul in name"] = OnlyTheSeed + "\nV||after|1|6f006b000000",
        ["key: nul in key"] = OnlyTheSeed,
        ["edge: nul before ]"] = OnlyTheSeed,

        // The test policy refuses REG_LINK values. The product policy writes this one as classic does.
        ["text: hex(6)"] = OnlyTheSeed + "\nV||after|1|6f006b000000",

        // regedit.exe reads this mark (oracle case v5-utf8-bom), reg.exe does not.
        ["header: utf8 bom v5"] = OnlyTheSeed + "\nV||b|1|e900004e0000",
        ["header: utf8 bom sp header"] = OnlyTheSeed + "\nV||b|1|79000000",
    };

    public static IEnumerable<object[]> CaseNames() => LoadCases().Select(c => new object[] { c.Name });

    [TestMethod]
    public void EveryListedDifferenceIsARecordedCaseThatDiffers()
    {
        IReadOnlyList<ClassicCase> cases = LoadCases();

        Assert.IsGreaterThan(300, cases.Count);

        foreach ((string name, string tree) in Differences)
        {
            Assert.AreNotEqual(Sorted(cases.Single(c => c.Name == name).Rows), Sorted(tree.Split('\n')), name);
        }
    }

    [TestMethod]
    [DynamicData(nameof(CaseNames))]
    public void ReplayClassicCase(string caseName)
    {
        ClassicCase recorded = LoadCases().Single(c => c.Name == caseName);
        string runId = "classic-import-" + Guid.NewGuid().ToString("N");
        string file = Path.Combine(Path.GetTempPath(), "bwc-" + runId + ".reg");
        RegistryPath runRoot = RegistryPath.Parse($@"HKCU\{SandboxRunCleanup.SandboxBase}\{runId}");

        // One level below the run key, because one text makes a key next to this one. The cleanup then removes both.
        RegistryPath caseRoot = runRoot.Append("Case");
        string caseKey = $@"{SandboxRunCleanup.SandboxBase}\{runId}\Case";

        try
        {
            var store = new RegistryStore(new SandboxWritePolicy(runRoot));
            store.CreateKey(runRoot);
            store.CreateKey(caseRoot);
            store.SetString(caseRoot, "seed", "s");

            string text = recorded.Text
                .Replace("{K}", @"HKEY_CURRENT_USER\" + caseKey, StringComparison.Ordinal)
                .Replace("{P}", caseKey, StringComparison.Ordinal);
            File.WriteAllBytes(file, Encode(text, recorded.Encoding));

            RegFileImportResult result = RegFileImporter.ApplyFile(store, file, CancellationToken.None);

            var rows = new List<string>();
            Visit(store, caseRoot, string.Empty, rows);
            string expected = Differences.TryGetValue(caseName, out string? own)
                ? Sorted(own.Split('\n'))
                : Sorted(recorded.Rows);

            Assert.AreEqual(expected, Sorted(rows), $"{caseName}: refusal {result.Refusal}, {Describe(result)}");
        }
        finally
        {
            File.Delete(file);
            SandboxRunCleanup.RemoveRunTree(runId);
        }
    }

    private static IReadOnlyList<ClassicCase> LoadCases()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "classic", "reg-import.json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
        var cases = new List<ClassicCase>();

        foreach (JsonElement element in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            var rows = new List<string>();

            foreach (JsonElement key in element.GetProperty("keys").EnumerateArray())
            {
                string keyPath = RawString(key.GetProperty("path"));
                rows.Add("K|" + keyPath);
                rows.AddRange(key.GetProperty("values").EnumerateArray().Select(value =>
                    $"V|{keyPath}|{RawString(value.GetProperty("name"))}|{value.GetProperty("type").GetUInt32()}|{value.GetProperty("data").GetString()}"));
            }

            cases.Add(new ClassicCase(
                element.GetProperty("name").GetString()!,
                element.GetProperty("encoding").GetString()!,
                RawString(element.GetProperty("text")),
                rows));
        }

        return cases;
    }

    // JsonElement.GetString refuses an unpaired surrogate, and some recorded texts and names hold one.
    private static string RawString(JsonElement element)
    {
        string raw = element.GetRawText();
        var text = new StringBuilder(raw.Length);

        for (int index = 1; index < raw.Length - 1; index += 1)
        {
            if (raw[index] != '\\')
            {
                text.Append(raw[index]);
                continue;
            }

            index += 1;

            if (raw[index] == 'u')
            {
                text.Append((char)Convert.ToUInt16(raw.Substring(index + 1, 4), 16));
                index += 4;
                continue;
            }

            text.Append(raw[index] switch
            {
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                'b' => '\b',
                'f' => '\f',
                char other => other,
            });
        }

        return text.ToString();
    }

    private static byte[] Encode(string text, string encoding)
    {
        switch (encoding)
        {
            case "utf-16le-bom":
                byte[] units = new byte[2 + (text.Length * 2)];
                units[0] = 0xFF;
                units[1] = 0xFE;
                for (int index = 0; index < text.Length; index += 1)
                {
                    BitConverter.TryWriteBytes(units.AsSpan(2 + (index * 2)), text[index]);
                }

                return units;
            case "utf-8-bom":
                return new byte[] { 0xEF, 0xBB, 0xBF }.Concat(new UTF8Encoding(false).GetBytes(text)).ToArray();
            case "cp1252":
                return Encoding.Latin1.GetBytes(text);
            default:
                throw new InvalidOperationException($"Unknown encoding '{encoding}'.");
        }
    }

    private static void Visit(RegistryStore store, RegistryPath key, string relative, List<string> rows)
    {
        rows.Add("K|" + relative);
        rows.AddRange(store.GetValues(key).Select(value =>
            $"V|{relative}|{value.Name}|{value.Type}|{Convert.ToHexString(value.Data).ToLowerInvariant()}"));

        foreach (string child in store.Reader.EnumerateSubKeyNames(key))
        {
            Visit(
                store,
                key.AppendEnumeratedName(child),
                relative.Length == 0 ? child : relative + "\\" + child,
                rows);
        }
    }

    private static string Sorted(IEnumerable<string> rows) =>
        string.Join('\n', rows.OrderBy(row => row, StringComparer.Ordinal));

    private static string Describe(RegFileImportResult result) =>
        string.Join("; ", result.Failures.Select(f => $"line {f.Line} {f.Kind}: {f.Message}"));

    private sealed record ClassicCase(string Name, string Encoding, string Text, IReadOnlyList<string> Rows);
}
#endif
