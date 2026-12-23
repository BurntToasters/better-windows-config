using System.Security.AccessControl;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Favorites;

/// <summary>
/// Remove Favorite with several names continues past a failure (docs/failure-modes/favorites.md, "Multi-remove stops
/// at the first failure"). Three favorites are seeded in the sandbox, and SetValue is denied on the Favorites key, so
/// every removal fails. The dialog must try all of them and list every failed name in one report. The ACE is restored
/// in finally. Registry values have no per-value ACL, so one failing favorite cannot be isolated with this seam.
/// </summary>
[TestClass]
public sealed class FavoritesMultiRemoveTests
{
    private const int MenuFavorites = 517;
    private const int MenuFavoritesRemove = 1280;
    private const string FavoritesKey = "Favorites";
    private const string FirstName = "FavAlpha";
    private const string SecondName = "FavBeta";
    private const string ThirdName = "FavGamma";
    private const string ListId = "FavoritesList";
    private const string ErrorTextId = "DialogErrorText";
    private const string RemoveFailedLead = "These favorites could not be removed:";
    private static readonly string[] Names = [FirstName, SecondName, ThirdName];

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("Favorites")]
    [TestCategory("Mutating")]
    [TestCategory("E2EOnly")]
    public void Favorites_MultiRemoveContinuesPastAFailure()
    {
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);

        try
        {
            config.EnsureExecutablesExist();
        }
        catch (Exception ex)
        {
            E2EResults.Record("favfail.publish", false, ex.Message);
            Assert.Fail(ex.Message);
            return;
        }

        var sandbox = new SandboxRegistry(config);
        string runRootDisplay = $@"Computer\HKEY_CURRENT_USER\Software\BWC-E2E\{config.RunId}";
        string favoritesRoot = sandbox.RunRootDisplayPath + @"\" + FavoritesKey;
        string dataRoot = config.DataRootFor("favorites-multi-remove");
        if (Directory.Exists(dataRoot))
        {
            Directory.Delete(dataRoot, recursive: true);
        }

        Directory.CreateDirectory(dataRoot);
        RegistrySecurity? original = null;

        try
        {
            sandbox.Cleanup();
            foreach (string name in Names)
            {
                sandbox.SetString(FavoritesKey, name, runRootDisplay);
            }

            original = sandbox.DenyCurrentUser(FavoritesKey, RegistryRights.SetValue);
            E2EResults.Record(
                "favfail.seed",
                original is not null,
                "Three favorites under the sandbox Favorites key, and a deny-SetValue ACE for the current user on it.");

            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
                ["BWC_E2E_SANDBOX_ROOT"] = sandbox.RunRootDisplayPath,
                ["BWC_E2E_FAVORITES_ROOT"] = favoritesRoot,
            };

            using var session = new AppSession(config, config.RegeditExePath, environment: environment);
            using var driver = new EditingDriver(session);
            using var automation = new UIA3Automation();

            bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config);
            E2EGuards.RequireSandboxNavigation(session, sandbox, navigated, "favfail.sandbox.navigate");

            string[] menuNames = FavoritesTests.ReadFavoriteEntryNames(session, driver, automation, expectedCount: 3);
            bool menuListed = Names.All(name => menuNames.Any(entry => SameName(entry, name)));
            E2EResults.Record(
                "favfail.menu",
                menuListed,
                $"menu entries=[{string.Join(",", menuNames)}], expected all of [{string.Join(",", Names)}].");

            E2EGuards.RequireSandboxSelection(session, sandbox, "favfail.sandbox.remove");
            bool removeMenu = FavoritesTests.TryOpenMenu(driver, MenuFavorites, MenuFavoritesRemove);
            bool removeDialog = removeMenu && driver.WaitForDialog();
            AutomationElement? list = removeDialog ? driver.WaitForElement(ListId) : null;
            bool selected = removeDialog && SelectEntries(list, Names);
            bool confirmed = selected && driver.Invoke("DialogPrimary");
            bool reported = confirmed && ControlTestSupport.WaitUntil(
                () => driver.TextOf(ErrorTextId).Contains(RemoveFailedLead, StringComparison.Ordinal),
                TimeSpan.FromSeconds(15));
            string errorText = reported ? driver.TextOf(ErrorTextId) : string.Empty;
            E2EResults.Record(
                "favfail.reported",
                reported,
                $"dialog={removeDialog}, selected={selected}, confirmed={confirmed}, error='{errorText}'.");

            bool listsAll = reported && Names.All(name => errorText.Contains(name, StringComparison.OrdinalIgnoreCase));
            E2EResults.Record(
                "favfail.listed",
                listsAll,
                $"the report names every selected favorite={listsAll}, expected [{string.Join(",", Names)}].");

            bool dismissed = reported && driver.DismissErrorBox();
            bool kept = Names.All(name => sandbox.ReadString(FavoritesKey, name) == runRootDisplay);
            E2EResults.Record(
                "favfail.registry-kept",
                dismissed && kept,
                $"error dismissed={dismissed}, every favorite still stored with its path={kept}.");

            var failures = E2EResults.FailedChecksSince(checkStart);
            Assert.AreEqual(
                0,
                failures.Count,
                $"Favorites multi-remove checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
        }
        finally
        {
            try
            {
                if (original is not null)
                {
                    sandbox.RestoreSecurity(FavoritesKey, original);
                }
            }
            finally
            {
                ControlTestSupport.CleanupRegistry(config);
            }
        }
    }

    /// <summary>
    /// Selects every listed name in the multi-select list. The first item replaces the selection, the rest add to it.
    /// </summary>
    private static bool SelectEntries(AutomationElement? list, IReadOnlyList<string> names)
    {
        if (list is null)
        {
            return false;
        }

        try
        {
            AutomationElement[] items = list
                .FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
                .Where(item => names.Any(name => SameName(ControlTestSupport.SafeName(item), name)))
                .ToArray();
            if (items.Length != names.Count)
            {
                return false;
            }

            for (var index = 0; index < items.Length; index += 1)
            {
                if (index == 0)
                {
                    items[index].Patterns.SelectionItem.Pattern.Select();
                }
                else
                {
                    items[index].Patterns.SelectionItem.Pattern.AddToSelection();
                }
            }

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool SameName(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
