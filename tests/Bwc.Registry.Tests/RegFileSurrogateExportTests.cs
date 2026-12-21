using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Registry.Tests;

[TestClass]
public sealed class RegFileSurrogateExportTests
{
    private const string Lone = "Bad\uD800";

    [TestMethod]
    public void ExportSkipsSubtreeWithUnpairedSurrogateKeyName()
    {
        RegistryPath start = RegistryPath.Parse(@"HKCU\Software\Bwc\Tree");
        RegistryPath good = start.Append("Good");
        RegistryPath bad = start.Append(Lone);
        var source = new TreeSource();
        source.Add(start, new[] { Value("Top", "t") }, "Good", Lone);
        source.Add(good, new[] { Value("Name", "g") });
        source.Add(bad, new[] { Value("Hidden", "h") }, "Deep");
        source.Add(bad.Append("Deep"), new[] { Value("Deeper", "d") });
        var progress = new ProgressSink();

        RegFileDocument document = RegFileExporter.Export(
            source,
            start,
            RegFileFormat.V5,
            CancellationToken.None,
            progress);

        CollectionAssert.AreEqual(
            new[] { @"HKEY_CURRENT_USER\Software\Bwc\Tree", @"HKEY_CURRENT_USER\Software\Bwc\Tree\Good" },
            document.Keys.Select(key => key.Path).ToArray());

        ExportProgress[] skipped = progress.Events.Where(item => item.Phase == ExportPhase.KeySkipped).ToArray();
        Assert.AreEqual(1, skipped.Length);
        Assert.AreEqual(Lone, skipped[0].Path.Components[^1]);
        Assert.AreEqual(1, progress.Events[^1].KeysSkipped);

        using var stream = new MemoryStream();
        RegFileWriter.Write(document, stream);
        string text = Encoding.Unicode.GetString(stream.ToArray());
        Assert.IsFalse(text.Contains('\uFFFD'));
        Assert.IsFalse(text.Contains("Hidden", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ExportRefusesUnpairedSurrogateValueName()
    {
        RegistryPath start = RegistryPath.Parse(@"HKCU\Software\Bwc\Names");
        var source = new TreeSource();
        source.Add(start, new[] { Value("Fine", "f"), Value("Bad\uDC00", "b") });

        foreach (RegFileFormat format in new[] { RegFileFormat.V5, RegFileFormat.Regedit4 })
        {
            var error = Assert.ThrowsExactly<RegistryOperationException>(
                () => RegFileExporter.Export(source, start, format, CancellationToken.None));

            Assert.AreEqual("ExportValueName", error.Operation, format.ToString());
            Assert.AreEqual(123, error.Win32Error, format.ToString());
            Assert.AreEqual(start, error.Path, format.ToString());
        }
    }

    [TestMethod]
    public void ExportRefusesStartKeyWithUnpairedSurrogate()
    {
        RegistryPath start = RegistryPath.Parse(@"HKCU\Software\Bwc").Append(Lone);
        var source = new TreeSource();
        source.Add(start, Array.Empty<RegistryValueInfo>());

        var error = Assert.ThrowsExactly<RegistryOperationException>(
            () => RegFileExporter.Export(source, start, RegFileFormat.V5, CancellationToken.None));

        Assert.AreEqual("ExportKeyName", error.Operation);
        Assert.AreEqual(123, error.Win32Error);
    }

    private static RegistryValueInfo Value(string name, string text) =>
        new(name, 1, Encoding.Unicode.GetBytes(text + "\0"));

    private sealed class ProgressSink : IProgress<ExportProgress>
    {
        public List<ExportProgress> Events { get; } = new();

        public void Report(ExportProgress value) => Events.Add(value);
    }

    /// <summary>An in-memory tree keyed by display path. A missing key fails the way a deleted key does.</summary>
    private sealed class TreeSource : IRegistryExportSource
    {
        private readonly Dictionary<string, Node> _nodes = new(StringComparer.Ordinal);

        public void Add(RegistryPath path, IReadOnlyList<RegistryValueInfo> values, params string[] subKeys) =>
            _nodes[path.ToDisplayString()] = new Node(values, subKeys);

        public RegistryKeyInfo GetKeyInfo(RegistryPath path, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The export walk does not read key information.");

        public IReadOnlyList<RegistryValueInfo> EnumerateValues(
            RegistryPath path,
            CancellationToken cancellationToken = default) =>
            Get(path).Values;

        public IReadOnlyList<string> EnumerateSubKeyNames(
            RegistryPath path,
            CancellationToken cancellationToken = default) =>
            Get(path).SubKeys;

        private Node Get(RegistryPath path) =>
            _nodes.TryGetValue(path.ToDisplayString(), out Node? node)
                ? node
                : throw new RegistryOperationException("OpenKey", path, 2);

        private sealed record Node(IReadOnlyList<RegistryValueInfo> Values, IReadOnlyList<string> SubKeys);
    }
}
