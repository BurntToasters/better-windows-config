using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Bwc.E2E.Harness;

/// <summary>
/// Self test of <see cref="ScmGuard"/> on in-memory snapshots. The registry and services are never read here. Each case
/// records <c>scm.guard.selftest.&lt;case&gt;</c> (docs/failure-modes/services-scaffold.md).
/// </summary>
[TestClass]
public sealed class ScmGuardTests
{
    [TestMethod]
    [TestCategory("Harness")]
    public void ScmGuard_ToleratesOnlyBitsStartAutomaticAndManual()
    {
        int checkStart = E2EResults.CheckCount;
        string automatic = ScmGuard.EncodeAndHash(RegistryValueKind.DWord, 2);
        string manual = ScmGuard.EncodeAndHash(RegistryValueKind.DWord, 3);
        string disabled = ScmGuard.EncodeAndHash(RegistryValueKind.DWord, 4);
        string boot = ScmGuard.EncodeAndHash(RegistryValueKind.DWord, 0);
        string system = ScmGuard.EncodeAndHash(RegistryValueKind.DWord, 1);
        string textTwo = ScmGuard.EncodeAndHash(RegistryValueKind.String, "2");
        string pathOne = ScmGuard.EncodeAndHash(RegistryValueKind.String, @"C:\one.exe");
        string pathTwo = ScmGuard.EncodeAndHash(RegistryValueKind.String, @"C:\two.exe");

        Case("bits-start-2-to-3-tolerated", () => BitsStartTolerated(automatic, manual));
        Case("bits-start-3-to-2-tolerated", () => BitsStartTolerated(manual, automatic));
        Case("bits-start-3-to-4-fails", () => BitsStartFails(manual, disabled));
        Case("bits-start-to-0-or-1-fails", () => BitsStartFails(automatic, boot) && BitsStartFails(manual, system));
        Case("bits-start-reg-sz-fails", () => BitsStartFails(automatic, textTwo) && BitsStartFails(textTwo, manual));

        Case("bits-other-field-fails", () =>
        {
            ScmGuard.Comparison result = ScmGuard.Compare(
                Snap(("BITS", "Start", automatic), ("BITS", "ImagePath", pathOne)),
                Snap(("BITS", "Start", automatic), ("BITS", "ImagePath", pathTwo)));
            return result.Failing.Count == 1 && result.Tolerated.Count == 0;
        });

        Case("other-service-start-fails", () =>
        {
            ScmGuard.Comparison result = ScmGuard.Compare(
                Snap(("Spooler", "Start", automatic)),
                Snap(("Spooler", "Start", manual)));
            return result.Failing.Count == 1 && result.Tolerated.Count == 0;
        });

        Case("bits-removed-fails", () =>
        {
            ScmGuard.Comparison result = ScmGuard.Compare(Snap(("BITS", "Start", automatic)), Snap());
            return result.Failing.Count == 1 && result.Failing[0].Contains("removed", StringComparison.Ordinal);
        });

        Case("bits-lookalike-service-fails", () =>
        {
            ScmGuard.Comparison bits2 = ScmGuard.Compare(
                Snap(("BITS2", "Start", automatic)),
                Snap(("BITS2", "Start", manual)));
            ScmGuard.Comparison bitsCopy = ScmGuard.Compare(
                Snap(("BITSCopy", "Start", automatic)),
                Snap(("BITSCopy", "Start", manual)));
            return bits2.Failing.Count == 1 && bits2.Tolerated.Count == 0 &&
                bitsCopy.Failing.Count == 1 && bitsCopy.Tolerated.Count == 0;
        });

        Case("bits-case-insensitive-tolerated", () =>
        {
            ScmGuard.Comparison result = ScmGuard.Compare(
                Snap(("BITS", "Start", automatic)),
                Snap(("bits", "Start", manual)));
            return result.Failing.Count == 0 && result.Tolerated.Count == 1;
        });

        Case("mixed-tolerated-and-failing", () =>
        {
            ScmGuard.Comparison result = ScmGuard.Compare(
                Snap(("BITS", "Start", automatic), ("Spooler", "Start", automatic)),
                Snap(("BITS", "Start", manual), ("Spooler", "Start", manual)));
            return result.Failing.Count == 1 && result.Tolerated.Count == 1 &&
                result.Failing[0].Contains("Spooler", StringComparison.Ordinal) &&
                result.Tolerated[0].Contains("BITS", StringComparison.Ordinal);
        });

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"ScmGuard self test failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private static bool BitsStartTolerated(string before, string after)
    {
        ScmGuard.Comparison result = ScmGuard.Compare(Snap(("BITS", "Start", before)), Snap(("BITS", "Start", after)));
        return result.Failing.Count == 0 && result.Tolerated.Count == 1;
    }

    private static bool BitsStartFails(string before, string after)
    {
        ScmGuard.Comparison result = ScmGuard.Compare(Snap(("BITS", "Start", before)), Snap(("BITS", "Start", after)));
        return result.Failing.Count == 1 && result.Tolerated.Count == 0;
    }

    private static ScmGuard.Snapshot Snap(params (string Service, string Field, string Hash)[] fields)
    {
        var configurations = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (IGrouping<string, (string Service, string Field, string Hash)> group in fields
            .GroupBy(entry => entry.Service, StringComparer.OrdinalIgnoreCase))
        {
            configurations[group.Key] = group.ToDictionary(entry => entry.Field, entry => entry.Hash, StringComparer.OrdinalIgnoreCase);
        }

        return new ScmGuard.Snapshot(true, configurations, string.Empty, null, null, null);
    }

    private static void Case(string name, Func<bool> run)
    {
        bool pass;
        string notes;
        try
        {
            pass = run();
            notes = pass ? "As expected." : "The guard gave the wrong answer.";
        }
        catch (Exception ex)
        {
            pass = false;
            notes = $"{ex.GetType().Name}: {ex.Message}";
        }

        E2EResults.Record("scm.guard.selftest." + name, pass, notes);
    }
}
