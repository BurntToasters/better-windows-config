using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Navigation;

/// <summary>
/// A change rebuild is not dropped by navigation (docs/failure-modes/navigation.md, "Rebuild dropped by navigation").
/// A key is created under an expanded parent. BWC_E2E_DELAY_TREE_REFRESH_MS holds the rebuild that follows the create,
/// and the user navigates to a sibling during the hold. The new key must appear in the tree, and it must still be
/// there after the user navigates back to the parent.
/// </summary>
[TestClass]
public sealed class TreeRebuildTests
{
    private const int MenuEdit = 513;
    private const int MenuEditNew = 516;
    private const int MenuEditNewKey = 663;
    private const string ParentKey = "RebuildParent";
    private const string ExistingChild = "RebuildExisting";
    private const string OtherKey = "RebuildOther";
    private const string NewKeyName = "New Key #1";
    private const string RebuildDelayMilliseconds = "8000";
    private static readonly TimeSpan RebuildWait = TimeSpan.FromSeconds(20);

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("Navigation")]
    [TestCategory("Mutating")]
    public void Navigation_TreeRebuildShowsNewKeyAfterNavigatingAway()
    {
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        config.EnsureExecutablesExist();

        var sandbox = new SandboxRegistry(config);
        string dataRoot = config.DataRootFor("navigation-tree-rebuild");
        if (Directory.Exists(dataRoot))
        {
            Directory.Delete(dataRoot, recursive: true);
        }

        Directory.CreateDirectory(dataRoot);
        try
        {
            sandbox.Cleanup();
            sandbox.CreateKey(ParentKey + @"\" + ExistingChild);
            sandbox.CreateKey(OtherKey);

            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
                ["BWC_E2E_SANDBOX_ROOT"] = sandbox.RunRootDisplayPath,
                ["BWC_E2E_DELAY_TREE_REFRESH_MS"] = RebuildDelayMilliseconds,
            };

            using var session = new AppSession(config, config.RegeditExePath, environment: environment);
            using var driver = new EditingDriver(session);

            bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config, ParentKey);
            E2EGuards.RequireSandboxNavigation(session, sandbox, navigated, "rebuild.sandbox.navigate");
            bool expanded = ControlTestSupport.Expand(FindRow(session, ParentKey)) &&
                ControlTestSupport.WaitUntil(() => FindRow(session, ExistingChild) is not null, ControlTestSupport.ExpandTimeout);
            bool parentSelected = ControlTestSupport.WaitForTreeSelection(session, ParentKey, ControlTestSupport.ExpandTimeout);
            E2EResults.Record(
                "rebuild.seed",
                navigated && expanded && parentSelected,
                $"navigated={navigated}, parent expanded with its child={expanded}, parent selected={parentSelected}.");

            E2EGuards.RequireSandboxSelection(session, sandbox, "rebuild.sandbox.create");
            driver.OpenMenu(MenuEdit, MenuEditNew, MenuEditNewKey);
            bool created = ControlTestSupport.WaitUntil(
                () => sandbox.Exists(ParentKey + @"\" + NewKeyName),
                ControlTestSupport.UiTimeout);
            E2EResults.Record("rebuild.created", created, $"the new key is in the registry={created}.");

            // The rebuild after the create is held for the delay. The user moves to a sibling during the hold.
            bool movedAway = created && ControlTestSupport.NavigateToSandboxKey(session, config, OtherKey);
            bool selectedOther = movedAway &&
                ControlTestSupport.WaitForTreeSelection(session, OtherKey, ControlTestSupport.ExpandTimeout);
            E2EResults.Record(
                "rebuild.navigated-away",
                movedAway && selectedOther,
                $"navigated to the sibling during the rebuild hold={movedAway}, selected={selectedOther}.");

            // The rebuild runs after the hold, and the sibling stays selected. The new key row is expected in the tree.
            bool rowWhileAway = ControlTestSupport.WaitUntil(
                () => FindRow(session, NewKeyName) is not null,
                RebuildWait);
            E2EResults.Record(
                "rebuild.row-while-away",
                rowWhileAway,
                $"new key row in the tree while the sibling is selected={rowWhileAway}.");

            bool backSelected = ControlTestSupport.NavigateToSandboxKey(session, config, ParentKey);
            bool backShowsKey = backSelected && ControlTestSupport.WaitUntil(
                () => FindRow(session, NewKeyName) is not null,
                ControlTestSupport.UiTimeout);
            E2EResults.Record(
                "rebuild.back-shows-new-key",
                backSelected && backShowsKey,
                $"back on the parent={backSelected}, new key row shown={backShowsKey}.");

            var failures = E2EResults.FailedChecksSince(checkStart);
            Assert.AreEqual(
                0,
                failures.Count,
                $"Tree rebuild checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
        }
    }

    private static AutomationElement? FindRow(AppSession session, string name) =>
        ControlTestSupport.FindRowByName(session, ControlTestSupport.TreeControl, ControlType.TreeItem, name);
}
