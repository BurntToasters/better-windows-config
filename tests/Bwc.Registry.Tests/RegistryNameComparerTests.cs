#if BWC_E2E
using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Registry.Tests;

/// <summary>
/// RegistryNameComparer against the registry itself. docs/failure-modes/registry-writer.md, A16. The values lie in one
/// key under HKCU\Software\BWC-E2E\&lt;run-id&gt;.
/// </summary>
[TestClass]
public sealed class RegistryNameComparerTests
{
    [TestMethod]
    public void NamesFoldAsTheRegistryFoldsThem()
    {
        string runId = "names-" + Guid.NewGuid().ToString("N");
        string relative = SandboxRunCleanup.SandboxBase + @"\" + runId;
        RegistryPath sandbox = RegistryPath.Parse(@"HKCU\" + SandboxRunCleanup.SandboxBase);
        RegistryPath key = sandbox.Append(runId);
        RegistryNameComparer comparer = RegistryNameComparer.Instance;
        var wrong = new List<string>();
        int pairs = 0;

        try
        {
            var writer = new RegistryWriter(new SandboxWritePolicy(sandbox));
            var reader = new RegistryReader();
            writer.CreateKey(sandbox);
            writer.CreateKey(key);

            foreach ((char left, char right) in Candidates())
            {
                string first = left.ToString();
                string second = right.ToString();
                RegistryLinkFixture.WriteValue(relative, first, (uint)RegistryValueType.Dword, new byte[4]);
                bool registry = reader.ValueExists(key, second);
                writer.DeleteValue(key, first);
                pairs++;

                if (comparer.Equals(first, second) != registry
                    || (comparer.Compare(first, second) == 0) != registry
                    || (registry && comparer.GetHashCode(first) != comparer.GetHashCode(second)))
                {
                    wrong.Add($"U+{(int)left:X4} and U+{(int)right:X4}, equal in the registry: {registry}");
                }
            }
        }
        finally
        {
            SandboxRunCleanup.RemoveRunTree(runId);
        }

        Assert.IsGreaterThan(2000, pairs);
        Assert.IsEmpty(wrong, string.Join(Environment.NewLine, wrong));
    }

    /// <summary>Every letter with each other form that .NET or Unicode knows for it.</summary>
    private static IEnumerable<(char Left, char Right)> Candidates()
    {
        // Forms that .NET folds and that are not the upper or lower case of each other.
        foreach ((char, char) pair in new[] { ('\u03C2', '\u03A3'), ('\u01C4', '\u01C5'), ('\u1E60', '\u1E9B'), ('K', '\u212A'), ('s', '\u017F'), ('i', '\u0131'), ('I', '\u0130') })
        {
            yield return pair;
        }

        for (int unit = 1; unit <= char.MaxValue; unit++)
        {
            char letter = (char)unit;
            foreach (char other in new[]
            {
                char.ToUpperInvariant(letter),
                char.ToLowerInvariant(letter),
                char.ToUpper(letter, CultureInfo.GetCultureInfo("tr-TR")),
            }.Distinct())
            {
                if (other != letter)
                {
                    yield return (letter, other);
                }
            }
        }
    }
}
#endif
