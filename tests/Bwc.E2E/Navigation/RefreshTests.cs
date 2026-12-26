using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Bwc.E2E.Navigation;

/// <summary>
/// The value list is a snapshot (BEH-007). A value written outside the app is NOT listed until F5 (View > Refresh,
/// accelerator 648), and F5 lists it while the selected key stays selected. The absence is checked after a settle
/// period, so a registry watcher that updated the list on its own would fail the test.
/// </summary>
[TestClass]
public sealed class RefreshTests
{
    private const string AlphaName = "AlphaString";
    private const string AlphaData = "alpha";
    private const string OutsideName = "OutsideAdded";
    private const string OutsideData = "written outside the app";
    private static readonly TimeSpan SettlePeriod = TimeSpan.FromSeconds(3);

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("Navigation")]
    [TestCategory("Mutating")]
    public void Navigation_RefreshShowsValueAddedOutside()
    {
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        config.EnsureExecutablesExist();

        var sandbox = new SandboxRegistry(config);
        try
        {
            sandbox.Cleanup();
            sandbox.SetString(string.Empty, AlphaName, AlphaData);

            string dataRoot = config.DataRootFor("navigation-refresh");
            if (Directory.Exists(dataRoot))
            {
                Directory.Delete(dataRoot, recursive: true);
            }

            Directory.CreateDirectory(dataRoot);
            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
                ["BWC_E2E_SANDBOX_ROOT"] = sandbox.RunRootDisplayPath,
            };

            using var session = new AppSession(config, config.RegeditExePath, environment: environment);
            bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config);
            E2EGuards.RequireSandboxNavigation(session, sandbox, navigated, "refresh.navigate");
            bool seeded = ControlTestSupport.WaitUntil(
                () => ControlTestSupport.ListRowNames(session).Contains(AlphaName, StringComparer.OrdinalIgnoreCase),
                ControlTestSupport.UiTimeout);
            E2EResults.Record("refresh.seed", seeded, $"list rows=[{string.Join(",", ControlTestSupport.ListRowNames(session))}].");
            if (!seeded)
            {
                Assert.Fail("The sandbox value was not listed.");
            }

            // The value is written behind the app's back, under the run root, and the app is given time to notice it.
            sandbox.SetString(string.Empty, OutsideName, OutsideData);
            Thread.Sleep(SettlePeriod);
            bool absentBeforeF5 = !ControlTestSupport.ListRowNames(session).Contains(OutsideName, StringComparer.OrdinalIgnoreCase);
            E2EResults.Record(
                "refresh.absent-before-f5",
                absentBeforeF5,
                $"listed before F5={!absentBeforeF5}, rows=[{string.Join(",", ControlTestSupport.ListRowNames(session))}].");

            bool sent;
            try
            {
                ControlTestSupport.SendKeys(session, "F5");
                sent = true;
            }
            catch (Exception)
            {
                sent = false;
            }

            bool listed = ControlTestSupport.WaitUntil(
                () => ControlTestSupport.ListRowNames(session).Contains(OutsideName, StringComparer.OrdinalIgnoreCase),
                ControlTestSupport.UiTimeout);
            E2EResults.Record(
                "refresh.listed-after-f5",
                sent && listed,
                $"F5 sent={sent}, listed={listed}, rows=[{string.Join(",", ControlTestSupport.ListRowNames(session))}].");

            bool selectionKept = ControlTestSupport.WaitForTreeSelection(session, config.RunId, ControlTestSupport.ExpandTimeout);
            E2EResults.Record(
                "refresh.selection-kept",
                selectionKept,
                $"the run key is still selected after F5={selectionKept}.");

            var failures = E2EResults.FailedChecksSince(checkStart);
            Assert.AreEqual(
                0,
                failures.Count,
                $"Refresh checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
        }
    }

    [TestMethod]
    [TestCategory("Navigation")]
    [TestCategory("Mutating")]
    public void Navigation_RefreshDoesNotRestoreASelectionThatMovedWhileReading()
    {
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        config.EnsureExecutablesExist();

        var sandbox = new SandboxRegistry(config);
        string dataRoot = config.DataRootFor("navigation-refresh-stale-selection");
        if (Directory.Exists(dataRoot))
        {
            Directory.Delete(dataRoot, recursive: true);
        }

        Directory.CreateDirectory(dataRoot);
        try
        {
            sandbox.Cleanup();
            sandbox.SetString("RefreshA", "MarkerA", "A");
            sandbox.SetString("RefreshB", "MarkerB", "B");

            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
                ["BWC_E2E_SANDBOX_ROOT"] = sandbox.RunRootDisplayPath,
                ["BWC_E2E_DELAY_TREE_REFRESH_MS"] = "3500",
            };

            using var session = new AppSession(config, config.RegeditExePath, environment: environment);
            bool navigatedA = ControlTestSupport.NavigateToSandboxKey(session, config, "RefreshA");
            bool selectedA = navigatedA && ControlTestSupport.WaitForTreeSelection(session, "RefreshA", TimeSpan.FromSeconds(10));
            E2EResults.Record("refresh.stale.start", selectedA, $"initially selected RefreshA={selectedA}.");
            E2EGuards.RequireSandboxSelection(session, sandbox, "refresh.stale.sandbox");

            bool sent = false;
            try
            {
                ControlTestSupport.SendKeys(session, "F5");
                sent = true;
            }
            catch (Exception)
            {
                // A missing or unresponsive refresh command is recorded below.
            }

            // The E2E-only delay holds the refresh between capturing A and rebuilding the tree.
            Thread.Sleep(500);
            bool movedToB = ControlTestSupport.NavigateToSandboxKey(session, config, "RefreshB");
            bool selectedB = movedToB && ControlTestSupport.WaitForTreeSelection(session, "RefreshB", TimeSpan.FromSeconds(10));
            bool windowResponded = session.Find(ControlTestSupport.TreeControl) is not null;
            Thread.Sleep(TimeSpan.FromSeconds(4));
            bool stillB = ControlTestSupport.WaitForTreeSelection(session, "RefreshB", TimeSpan.FromSeconds(3));
            bool markerB = ControlTestSupport.ListRowNames(session).Contains("MarkerB", StringComparer.Ordinal);
            E2EResults.Record(
                "refresh.stale.navigation-wins",
                sent && selectedB && windowResponded && stillB && markerB,
                $"F5 sent={sent}, moved to B={selectedB}, UIA window responsive={windowResponded}, still B after delayed refresh={stillB}, B marker listed={markerB}.");

            var failures = E2EResults.FailedChecksSince(checkStart);
            Assert.AreEqual(
                0,
                failures.Count,
                $"Stale refresh checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
        }
    }

    /// <summary>
    /// A rename, F5 while its tree rebuild waits, and then another selection. The F5 takes the place of the rebuild, so the
    /// tree has to show the new name, and the selection of the user stays.
    /// </summary>
    [TestMethod]
    [TestCategory("Navigation")]
    [TestCategory("Mutating")]
    public void Navigation_RefreshDuringARebuildKeepsTheChange()
    {
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        config.EnsureExecutablesExist();

        var sandbox = new SandboxRegistry(config);
        try
        {
            sandbox.Cleanup();
            sandbox.CreateKey("OldName");
            sandbox.CreateKey("Other");
            string dataRoot = config.DataRootFor("navigation-refresh-change");
            if (Directory.Exists(dataRoot))
            {
                Directory.Delete(dataRoot, recursive: true);
            }

            Directory.CreateDirectory(dataRoot);
            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
                ["BWC_E2E_SANDBOX_ROOT"] = sandbox.RunRootDisplayPath,
                ["BWC_E2E_DELAY_TREE_REFRESH_MS"] = "3500",
            };

            using var session = new AppSession(config, config.RegeditExePath, environment: environment);
            bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config, "OldName") &&
                ControlTestSupport.WaitForTreeSelection(session, "OldName", TimeSpan.FromSeconds(10));
            E2EGuards.RequireSandboxNavigation(session, sandbox, navigated, "refresh.change.navigate");
            TreeRow(session, "OldName")?.Focus();
            ControlTestSupport.SendKeys(session, "F2");
            bool box = ControlTestSupport.WaitUntil(() => session.Find("TreeRenameBox") is not null, TimeSpan.FromSeconds(5));
            if (session.Find("TreeRenameBox") is { } input)
            {
                input.AsTextBox().Text = "NewName";
            }

            ControlTestSupport.SendKeys(session, "Enter");
            bool renamed = ControlTestSupport.WaitUntil(() => sandbox.Exists("NewName"), TimeSpan.FromSeconds(5));

            // The rebuild after the rename waits for 3.5 seconds now, and so does the refresh.
            ControlTestSupport.SendKeys(session, "F5");
            Thread.Sleep(500);
            bool moved = ControlTestSupport.NavigateToSandboxKey(session, config, "Other");
            bool shown = ControlTestSupport.WaitUntil(
                () => TreeRow(session, "NewName") is not null && TreeRow(session, "OldName") is null,
                TimeSpan.FromSeconds(12));
            bool stays = ControlTestSupport.WaitForTreeSelection(session, "Other", TimeSpan.FromSeconds(3));
            E2EResults.Record(
                "refresh.change.shown",
                box && renamed && moved && shown && stays,
                $"rename box={box}, renamed={renamed}, moved to the other key={moved}, tree shows only the new name={shown}, " +
                $"the other key is still selected={stays}.");

            IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
            Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
        }
    }

    private static AutomationElement? TreeRow(AppSession session, string name) =>
        ControlTestSupport.FindRowByName(session, ControlTestSupport.TreeControl, ControlType.TreeItem, name);
}
