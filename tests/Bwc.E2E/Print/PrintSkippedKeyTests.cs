using System.Security.AccessControl;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Print;

/// <summary>
/// A print that passes over a subkey it cannot read (docs/failure-modes/print.md). The report holds the rest, and a
/// message gives the number of keys that are missing. The report goes to a file through the E2E seam, so no printer and
/// no job is used.
/// </summary>
[TestClass]
public sealed class PrintSkippedKeyTests
{
    private const string DeniedKey = "PrintChild";

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("Print")]
    [TestCategory("Mutating")]
    public void Print_SkippedKeyIsReported()
    {
        int start = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        config.EnsureExecutablesExist();

        var sandbox = new SandboxRegistry(config);
        string reportPath = Path.Combine(PrintTestSupport.ArtifactDir(config), $"skipped-{config.RunId}.txt");
        string? dataRoot = null;
        RegistrySecurity? original = null;
        try
        {
            sandbox.Cleanup();
            PrintTestSupport.SeedPrintTree(sandbox, large: false);
            original = sandbox.DenyCurrentUser(DeniedKey, RegistryRights.QueryValues);
            dataRoot = PrintTestSupport.CreateFreshDataRoot(config, "print-skipped");
            PrintTestSupport.DeleteIfExists(reportPath);
            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
                ["BWC_E2E_SANDBOX_ROOT"] = sandbox.RunRootDisplayPath,
                [PrintTestSupport.ReportPathVariable] = reportPath,
            };

            using var session = new AppSession(config, config.RegeditExePath, environment: environment);
            using var driver = new EditingDriver(session);
            bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config);
            E2EGuards.RequireSandboxNavigation(session, sandbox, navigated, "print.skipped.navigate");

            ControlTestSupport.SendKeys(session, "CONTROL+KEY_P");
            bool shown = ControlTestSupport.WaitUntil(
                () => driver.TextOf("DialogErrorText").Length > 0,
                TimeSpan.FromSeconds(15));
            string text = shown ? driver.TextOf("DialogErrorText") : string.Empty;
            E2EResults.Record(
                "print.skipped.message",
                text.Contains("could not be read: 1.", StringComparison.Ordinal),
                $"message shown={shown}, text='{text}'.");
            if (shown)
            {
                _ = driver.DismissErrorBox();
            }

            string report = File.Exists(reportPath) ? File.ReadAllText(reportPath) : string.Empty;
            E2EResults.Record(
                "print.skipped.report",
                report.Contains("PrintValue", StringComparison.Ordinal) && !report.Contains("ChildValue", StringComparison.Ordinal),
                $"report has the readable value={report.Contains("PrintValue", StringComparison.Ordinal)}, " +
                $"has the value of the denied key={report.Contains("ChildValue", StringComparison.Ordinal)}; artifact={reportPath}.");
        }
        finally
        {
            try
            {
                if (original is not null)
                {
                    sandbox.RestoreSecurity(DeniedKey, original);
                }
            }
            finally
            {
                ControlTestSupport.CleanupRegistry(config);
                PrintTestSupport.DeleteDataRoot(dataRoot);
            }
        }

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
    }
}
