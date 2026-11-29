using System.Diagnostics;
using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bwc.Policy.Admx;
using Bwc.Policy.Model;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Bwc.Policy.Tests.PolicyModelTestSupport;

namespace Bwc.Policy.Tests;

/// <summary>
/// Failure cases for list membership indexing: explicit names are case-insensitive and ignore data (including the
/// existing null-versus-empty behavior); prefixed lists compare stored-or-generated names case-insensitively and data
/// ordinally; plain lists compare data ordinally and ignore names. Removed rows must remain the original old rows in order.
/// </summary>
[TestClass]
public sealed class PolicyListEntryRemovalTests
{
    [TestMethod]
    public void ExplicitList_MatchesNamesIgnoringCaseAndDataAndKeepsNullDistinctFromEmpty()
    {
        ListElement list = P("Pol_List_ExplicitValue").Element<ListElement>("ExplicitList");
        var oldEntries = new[]
        {
            new ListEntry("Keep", "old data"),
            new ListEntry(null, "null name"),
            new ListEntry(string.Empty, "empty name"),
            new ListEntry("Remove", "unchanged"),
        };
        var finalEntries = new[]
        {
            new ListEntry("kEeP", "changed data"),
            new ListEntry(null, "changed null data"),
            new ListEntry(string.Empty, "changed empty data"),
        };

        IReadOnlyList<ListEntry> removed = PolicyListEntryRemoval.FindRemoved(list, oldEntries, finalEntries);

        Assert.AreEqual(1, removed.Count);
        Assert.AreSame(oldEntries[3], removed[0]);
        Assert.AreEqual("Remove", removed[0].Name, "The returned row keeps the old stored spelling.");
    }

    [TestMethod]
    public void PrefixedList_UsesStoredOrFallbackNamesIgnoringCaseButComparesDataOrdinally()
    {
        ListElement list = P("Pol_List_ValuePrefix").Element<ListElement>("PrefixList");
        var oldEntries = new[]
        {
            new ListEntry("iTeM1", "alpha"),
            new ListEntry(null, "bravo"),
            new ListEntry("Item3", "charlie"),
            new ListEntry("Item4", "Delta"),
            new ListEntry("legacy", "echo"),
        };
        var finalEntries = new[]
        {
            ListEntry.Of("alpha"),
            ListEntry.Of("BRAVO"),
            ListEntry.Of("charlie"),
            ListEntry.Of("delta"),
            ListEntry.Of("echo"),
        };

        IReadOnlyList<ListEntry> removed = PolicyListEntryRemoval.FindRemoved(list, oldEntries, finalEntries);

        CollectionAssert.AreEqual(new[] { oldEntries[1], oldEntries[3], oldEntries[4] }, removed.ToArray());
        Assert.AreSame(oldEntries[1], removed[0]);
        Assert.AreEqual("bravo", removed[0].Data);
        Assert.AreEqual("Delta", removed[1].Data, "Case-sensitive data mismatch returns the original snapshot row.");
        Assert.AreEqual("legacy", removed[2].Name, "A non-null stored name takes precedence over a generated name.");
    }

    [TestMethod]
    public void PlainList_UsesOrdinalDataOnlyAndReturnsRemovedRowsInSnapshotOrder()
    {
        ListElement list = P("Pol_List_Plain").Element<ListElement>("PlainList");
        var oldEntries = new[]
        {
            new ListEntry(null, "Alpha"),
            new ListEntry("not-the-identity", "keep"),
            new ListEntry("not-the-data", "remove"),
            new ListEntry(null, string.Empty),
        };
        var finalEntries = new[]
        {
            new ListEntry("different name", "keep"),
            ListEntry.Of("alpha"),
            new ListEntry("other", string.Empty),
        };

        IReadOnlyList<ListEntry> removed = PolicyListEntryRemoval.FindRemoved(list, oldEntries, finalEntries);

        CollectionAssert.AreEqual(new[] { oldEntries[0], oldEntries[2] }, removed.ToArray());
        Assert.AreSame(oldEntries[0], removed[0]);
        Assert.AreEqual("Alpha", removed[0].Data, "The old row's case is retained in the output.");
        Assert.AreSame(oldEntries[2], removed[1]);
    }

    [TestMethod]
    public void ValuePrefixList_LargeInputsStayBoundedOnCurrentAssembly()
    {
        string repositoryRoot = FindRepositoryRoot();
        string currentDll = typeof(PolicyListEntryRemoval).Assembly.Location;
        Assert.IsFalse(string.IsNullOrWhiteSpace(currentDll), "The current policy assembly must have a loadable file path.");
        currentDll = Path.GetFullPath(currentDll);

        string fixtureRoot = Path.Combine(AppContext.BaseDirectory, "Fixture");
        Assert.IsTrue(Directory.Exists(fixtureRoot), $"The copied ADMX fixture is missing: {fixtureRoot}");
        using var current = new PolicyAssemblyRunner(currentDll, fixtureRoot);
        string? baselineDll = Environment.GetEnvironmentVariable(BaselineAssemblyEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(baselineDll))
        {
            baselineDll = null;
        }

        PolicyAssemblyRunner? baseline = null;
        if (baselineDll is not null)
        {
            baselineDll = Path.GetFullPath(baselineDll);
            Assert.IsTrue(File.Exists(baselineDll), $"The supplied prior policy assembly is missing: {baselineDll}");
            Assert.AreNotEqual(currentDll, baselineDll, "The optional baseline must be a different assembly file from the current build.");
            baseline = new PolicyAssemblyRunner(baselineDll, fixtureRoot);
            Assert.AreEqual(baseline.PolicyIdentity, current.PolicyIdentity, "The baseline and current assemblies must load the same actual ADMX policy and list element.");
        }

        using (baseline)
        {
            string policyIdentity = current.PolicyIdentity;
            if (baseline is not null)
            {
                _ = baseline.Run(CreateData(64));
            }

            string[] warmupData = CreateData(64);
            _ = current.Run(warmupData);

            var measurements = new List<LargeInputMeasurement>();
            foreach (int rows in new[] { 100, 1_000, 2_000, 4_000 })
            {
                string[] data = CreateData(rows);
                string inputSha256 = InputSha256(data);
                Measurement currentRun = current.Run(data);
                Assert.AreEqual(0, currentRun.Removed, $"All {rows} current entries remain represented.");

                Measurement? baselineRun = baseline?.Run(data);
                if (baselineRun is not null)
                {
                    Assert.AreEqual(0, baselineRun.Removed, $"All {rows} baseline entries remain represented.");
                }

                measurements.Add(new LargeInputMeasurement(rows, inputSha256, currentRun, baselineRun));
            }

            string outputDirectory = Path.Combine(repositoryRoot, "artifacts", "policy-list-0.2.1");
            Directory.CreateDirectory(outputDirectory);
            string outputPath = Path.Combine(outputDirectory, "list-benchmark.json");
            var evidence = new
            {
                operation = "PolicyListEntryRemoval.FindRemoved, actual ADMX valuePrefix list, all rows retained",
                policy = policyIdentity,
                processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
                currentAssembly = AssemblyEvidence.From(currentDll, repositoryRoot),
                baselineAssembly = baselineDll is null ? null : AssemblyEvidence.From(baselineDll, repositoryRoot),
                inputs = new
                {
                    oldSnapshot = "Item1=value-0000 through ItemN=value-(N-1), using stored value names",
                    finalRows = "same data in the same order, with null names; valuePrefix generates Item1 through ItemN",
                    rows = new[] { 100, 1_000, 2_000, 4_000 },
                    hash = "SHA-256 over the canonical old and final row sequence",
                },
                measurements,
                comparison = baselineDll is null ? null : measurements.Select(measurement => new
                {
                    measurement.Rows,
                    measurement.InputSha256,
                    baselineAllocatedBytes = measurement.Baseline!.AllocatedBytes,
                    currentAllocatedBytes = measurement.Current.AllocatedBytes,
                    allocationRatio = measurement.Baseline.AllocatedBytes / (double)measurement.Current.AllocatedBytes,
                    baselineMilliseconds = measurement.Baseline.Milliseconds,
                    currentMilliseconds = measurement.Current.Milliseconds,
                    baselineRemoved = measurement.Baseline.Removed,
                    currentRemoved = measurement.Current.Removed,
                }).ToArray(),
            };
            File.WriteAllText(outputPath, JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine, new UTF8Encoding(false));

            LargeInputMeasurement large = measurements.Single(measurement => measurement.Rows == 4_000);
            Assert.IsTrue(
                large.Current.AllocatedBytes < 2_000_000,
                $"The indexed scan should stay under 2 MB for 4,000 rows; allocated {large.Current.AllocatedBytes:N0} bytes. Evidence: {outputPath}");
            if (large.Baseline is not null)
            {
                Assert.IsTrue(
                    large.Baseline.AllocatedBytes > large.Current.AllocatedBytes * 100,
                    $"The supplied baseline should demonstrate the prior quadratic allocations: baseline={large.Baseline.AllocatedBytes:N0}, current={large.Current.AllocatedBytes:N0}. Evidence: {outputPath}");
            }
        }
    }

    private const string BaselineAssemblyEnvironmentVariable = "BWC_POLICY_BASELINE_DLL";

    private static string[] CreateData(int rows) =>
        Enumerable.Range(0, rows).Select(index => $"value-{index:D4}").ToArray();

    private static string InputSha256(IReadOnlyList<string> data)
    {
        var canonical = new StringBuilder();
        for (int index = 0; index < data.Count; index++)
        {
            canonical.Append("old\tItem").Append(index + 1).Append('\t').Append(data[index]).Append('\n');
            canonical.Append("final\t<null>\t").Append(data[index]).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()))).ToLowerInvariant();
    }

    private static string FindRepositoryRoot()
    {
        for (DirectoryInfo? current = new(AppContext.BaseDirectory); current is not null; current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, "Directory.Build.props"))
                && File.Exists(Path.Combine(current.FullName, "CHANGELOG.md")))
            {
                return current.FullName;
            }
        }

        throw new DirectoryNotFoundException("Could not find the repository root containing Directory.Build.props and CHANGELOG.md.");
    }

    private sealed record Measurement(int Removed, double Milliseconds, long AllocatedBytes);

    private sealed record LargeInputMeasurement(int Rows, string InputSha256, Measurement Current, Measurement? Baseline);

    private sealed record AssemblyEvidence(string Path, string Identity, string FileVersion, string Sha256)
    {
        public static AssemblyEvidence From(string path, string repositoryRoot)
        {
            string relative = System.IO.Path.GetRelativePath(repositoryRoot, path).Replace('\\', '/');
            string identity = AssemblyName.GetAssemblyName(path).FullName ?? "<unknown>";
            string fileVersion = FileVersionInfo.GetVersionInfo(path).FileVersion ?? "<unknown>";
            string sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
            return new AssemblyEvidence(relative, identity, fileVersion, sha256);
        }
    }

    private sealed class PolicyAssemblyRunner : IDisposable
    {
        private const string PolicyNamespace = "BWC.Policies.Oracle";
        private const string PolicyName = "Pol_List_ValuePrefix";
        private const string ElementId = "PrefixList";

        private readonly AssemblyLoadContext _context;
        private readonly object _list;
        private readonly ConstructorInfo _entryConstructor;
        private readonly Type _entryType;
        private readonly MethodInfo _findRemoved;

        public PolicyAssemblyRunner(string assemblyPath, string fixtureRoot)
        {
            _context = new PolicyAssemblyLoadContext(Path.GetDirectoryName(assemblyPath)!);
            Assembly assembly = _context.LoadFromAssemblyPath(assemblyPath);

            Type loaderType = assembly.GetType("Bwc.Policy.Admx.TemplateLoader", throwOnError: true)!;
            MethodInfo loadTemplates = loaderType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Single(method => method.Name == "Load" && method.GetParameters().Length == 3);
            object templateSet = loadTemplates.Invoke(null, [new[] { fixtureRoot }, "en-US", CancellationToken.None])
                ?? throw new InvalidOperationException($"{assemblyPath} returned no template set.");
            MethodInfo findPolicy = templateSet.GetType().GetMethod("FindPolicy", [typeof(string), typeof(string)])
                ?? throw new MissingMethodException("TemplateSet.FindPolicy was not found.");
            object policy = findPolicy.Invoke(templateSet, [PolicyNamespace, PolicyName])
                ?? throw new InvalidOperationException($"{PolicyNamespace}/{PolicyName} was not found in {fixtureRoot}.");

            Type listElementType = assembly.GetType("Bwc.Policy.Admx.ListElement", throwOnError: true)!;
            IEnumerable elements = (IEnumerable)(policy.GetType().GetProperty("Elements")?.GetValue(policy)
                ?? throw new MissingMemberException("PolicyDefinition.Elements was not found."));
            _list = elements.Cast<object>().Single(element => element.GetType() == listElementType
                && element.GetType().GetProperty("Id")?.GetValue(element)?.ToString() == ElementId);

            string elementId = listElementType.GetProperty("Id")?.GetValue(_list)?.ToString() ?? "<missing>";
            string fullPolicyName = policy.GetType().GetProperty("FullName")?.GetValue(policy)?.ToString() ?? "<missing>";
            string policyClass = policy.GetType().GetProperty("Class")?.GetValue(policy)?.ToString() ?? "<missing>";
            string policyKey = policy.GetType().GetProperty("Key")?.GetValue(policy)?.ToString() ?? "<missing>";
            string effectiveKey = listElementType.GetProperty("EffectiveKey")?.GetValue(_list)?.ToString() ?? "<missing>";
            string valuePrefix = listElementType.GetProperty("ValuePrefix")?.GetValue(_list)?.ToString() ?? "<null>";
            bool explicitValue = (bool)(listElementType.GetProperty("ExplicitValue")?.GetValue(_list) ?? true);
            PolicyIdentity = $"{fullPolicyName}/{elementId}; class={policyClass}; policyKey={policyKey}; key={effectiveKey}; valuePrefix={valuePrefix}; explicitValue={explicitValue}";
            if (fullPolicyName != $"{PolicyNamespace}:{PolicyName}"
                || policyClass != "User"
                || policyKey != @"Software\Policies\BWC-Oracle\Lists"
                || elementId != ElementId
                || effectiveKey != @"Software\Policies\BWC-Oracle\Lists\Prefix"
                || valuePrefix != "Item"
                || explicitValue)
            {
                throw new InvalidOperationException($"Unexpected value-prefix policy identity: {PolicyIdentity}");
            }

            _entryType = assembly.GetType("Bwc.Policy.Model.ListEntry", throwOnError: true)!;
            _entryConstructor = _entryType.GetConstructor([typeof(string), typeof(string)])
                ?? throw new MissingMethodException("ListEntry(string?, string) was not found.");
            Type removalType = assembly.GetType("Bwc.Policy.Model.PolicyListEntryRemoval", throwOnError: true)!;
            _findRemoved = removalType.GetMethod("FindRemoved", BindingFlags.Public | BindingFlags.Static)
                ?? throw new MissingMethodException("PolicyListEntryRemoval.FindRemoved was not found.");
        }

        public string PolicyIdentity { get; }

        public Measurement Run(IReadOnlyList<string> data)
        {
            Type entryListType = typeof(List<>).MakeGenericType(_entryType);
            var oldEntries = (IList)(Activator.CreateInstance(entryListType)
                ?? throw new InvalidOperationException("Could not create the published policy entry list."));
            var finalEntries = (IList)(Activator.CreateInstance(entryListType)
                ?? throw new InvalidOperationException("Could not create the final policy entry list."));
            for (int index = 0; index < data.Count; index++)
            {
                string storedName = "Item" + (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                oldEntries.Add(_entryConstructor.Invoke([storedName, data[index]]));
                finalEntries.Add(_entryConstructor.Invoke([null, data[index]]));
            }

            object?[] arguments = [_list, oldEntries, finalEntries];
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var stopwatch = new Stopwatch();
            long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            stopwatch.Start();
            object result = _findRemoved.Invoke(null, arguments)
                ?? throw new InvalidOperationException("FindRemoved returned null.");
            stopwatch.Stop();
            long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
            int removed = ((ICollection)result).Count;
            return new Measurement(removed, stopwatch.Elapsed.TotalMilliseconds, allocatedBytes);
        }

        public void Dispose() => _context.Unload();
    }

    private sealed class PolicyAssemblyLoadContext(string directory) : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            string? name = assemblyName.Name;
            if (name is null)
            {
                return null;
            }

            string dependency = Path.Combine(directory, name + ".dll");
            return File.Exists(dependency) ? LoadFromAssemblyPath(dependency) : null;
        }
    }
}
