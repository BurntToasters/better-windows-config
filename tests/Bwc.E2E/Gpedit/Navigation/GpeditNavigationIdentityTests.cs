using System.Text.Json.Nodes;
using Bwc.E2E.ConsoleFrame;
using Bwc.E2E.Controls;
using Bwc.E2E.Gpedit.Commands;
using Bwc.E2E.Gpedit.Filter;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Bwc.E2E.Gpedit.Commands.GpeditNames;

namespace Bwc.E2E.Gpedit.Navigation;

/// <summary>
/// Exercises same-caption category identity through refresh, filtering, history, row selection, expansion and saved sorts.
/// </summary>
[TestClass]
public sealed class GpeditNavigationIdentityTests
{
    private const string Collision = "Navigation identity";
    private const string AlphaHelp = "Alpha category identity help.";
    private const string BetaHelp = "Beta category identity help.";
    private const string AlphaBranch = "Alpha branch";
    private const string BetaBranch = "Beta branch";
    private const string IdentityPrefix = "gpedit-node-v2:";

    private static readonly string[] ParentPath = [Root, Computer, Admin, Oracle];

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("Gpedit")]
    [TestCategory("E2EOnly")]
    public void Gpedit_Navigation_SameCaptionCategoriesKeepIdentity()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var checks = new GpeditChecks("navigation", "identity");
        const string name = "gpedit-navigation-identity";
        GpeditSandbox sandbox = GpeditSandbox.Create(name);
        sandbox.SeedStandard();
        NavigationIdentityFixture.UseTemplates(sandbox);
        NavigationIdentityFixture.SeedPolicies(sandbox);

        string ambiguousLegacyKey = string.Join(" > ", [.. ParentPath, Collision]);
        string basicsLegacyKey = string.Join(" > ", [.. ParentPath, BasicsPath[^1]]);
        sandbox.WriteSettingsFile($$"""
            {
              "Sorts": {
                "{{ambiguousLegacyKey}}": ["setting:Descending"],
                "{{basicsLegacyKey}}": ["setting:Descending"]
              }
            }
            """);

        using (GpeditRun run = GpeditRun.Open(name, sandbox))
        {
            run.GoTo(BasicsPath);
            checks.Record(
                "legacyUniqueSortApplied",
                ShellRun.WaitUntil(() => run.ListReadout().GetValueOrDefault("Sort") == "setting" && run.ListReadout().GetValueOrDefault("SortDir") == "Descending"),
                $"unique legacy Basics key restored as {run.ListReadout().GetValueOrDefault("Sort")} {run.ListReadout().GetValueOrDefault("SortDir")}.");

            run.GoTo(ParentPath);
            GpeditRow? selectedBetaFolder = SelectCollisionFolder(run, BetaHelp);
            checks.Record("betaFolderSelected", selectedBetaFolder is not null, $"selected folder help='{run.DescriptionText("hint")}'.");
            run.Press(GpeditKeys.F5);
            checks.Record(
                "folderRowKeptOnRefresh",
                run.WaitCount("Refreshes", 1) && run.WaitReloadSettled() && run.DescriptionText("hint") == BetaHelp,
                $"node={run.Str("Node")}, selected folder help='{run.DescriptionText("hint")}'.");

            checks.Record("alphaTreeBranchExpanded", ExpandOnlyCollisionBranch(run, AlphaBranch), $"tree rows after expansion=[{string.Join("|", run.TreeItemNames())}].");
            run.Press(GpeditKeys.F5);
            checks.Record(
                "onlyAlphaExpansionKeptOnRefresh",
                run.WaitCount("Refreshes", 2) && run.WaitReloadSettled() && HasOnlyBranch(run, AlphaBranch, BetaBranch),
                $"tree rows after refresh=[{string.Join("|", run.TreeItemNames())}].");

            checks.Record("filterApplied", run.ApplyFilter(new FilterValues { Configured = "Yes" }) && run.WaitFilterOn(true), $"FilterOn={run.Str("FilterOn")}.");
            checks.Record("onlyAlphaExpansionKeptOnFilter", HasOnlyBranch(run, AlphaBranch, BetaBranch), $"tree rows after filter=[{string.Join("|", run.TreeItemNames())}].");

            checks.Record("openBeta", OpenCollisionCategory(run, BetaHelp), $"node={run.Str("Node")}, rows=[{string.Join("|", run.Rows().Select(row => row.Name))}].");
            checks.Record("betaAmbiguousLegacySortIgnored", run.ListReadout().GetValueOrDefault("Sort") == "none", $"Beta legacy sort mark={run.ListReadout().GetValueOrDefault("Sort")} {run.ListReadout().GetValueOrDefault("SortDir")}.");
            run.SelectRow("Beta identity direct one setting");
            checks.Record("betaRowSelected", ShellRun.WaitUntil(() => run.DescriptionTitle == "Beta identity direct one"), $"description title='{run.DescriptionTitle}'.");

            run.Press(GpeditKeys.F5);
            checks.Record(
                "betaNodeAndRowKeptOnRefresh",
                run.WaitCount("Refreshes", 3) && run.WaitReloadSettled() && HasPolicyRows(run, "Beta identity") && run.DescriptionTitle == "Beta identity direct one",
                $"node={run.Str("Node")}, rows=[{string.Join("|", run.Rows().Select(row => row.Name))}], title='{run.DescriptionTitle}'.");

            checks.Record("openAlpha", OpenCollisionCategory(run, AlphaHelp), $"node={run.Str("Node")}, rows=[{string.Join("|", run.Rows().Select(row => row.Name))}].");
            checks.Record("alphaAmbiguousLegacySortIgnored", run.ListReadout().GetValueOrDefault("Sort") == "none", $"Alpha legacy sort mark={run.ListReadout().GetValueOrDefault("Sort")} {run.ListReadout().GetValueOrDefault("SortDir")}.");
            checks.Record("backToParent", run.InvokeButton("Back") && run.WaitNode(ParentPath), $"node after Back={run.Str("Node")}.");
            checks.Record("backToBetaIdentity", run.InvokeButton("Back") && run.WaitNode(ParentPath.Append(Collision).ToArray()) && HasPolicyRows(run, "Beta identity"), $"node after Back={run.Str("Node")}, rows=[{string.Join("|", run.Rows().Select(row => row.Name))}].");

            checks.Record("betaSettingSortFirstClick", ClickSetting(run) && run.ListReadout().GetValueOrDefault("SortDir") == "Ascending", $"sort={run.ListReadout().GetValueOrDefault("Sort")} {run.ListReadout().GetValueOrDefault("SortDir")}.");
            checks.Record("betaSettingSortSecondClick", ClickSetting(run) && run.ListReadout().GetValueOrDefault("SortDir") == "Descending", $"sort={run.ListReadout().GetValueOrDefault("Sort")} {run.ListReadout().GetValueOrDefault("SortDir")}.");
            checks.Record("openAlphaHasOwnSort", OpenCollisionCategory(run, AlphaHelp) && run.ListReadout().GetValueOrDefault("Sort") == "none", $"Alpha sort={run.ListReadout().GetValueOrDefault("Sort")} {run.ListReadout().GetValueOrDefault("SortDir")}.");
            checks.Record("backRestoresBetaSort", run.InvokeButton("Back") && run.WaitNode(ParentPath) && run.InvokeButton("Back") && HasPolicyRows(run, "Beta identity") && run.ListReadout().GetValueOrDefault("Sort") == "setting" && run.ListReadout().GetValueOrDefault("SortDir") == "Descending", $"sort after Back={run.ListReadout().GetValueOrDefault("Sort")} {run.ListReadout().GetValueOrDefault("SortDir")}.");

            run.Measure("node", run.Str("Node"));
            run.Measure("betaRows", run.Rows().Select(row => row.Name).ToArray());
            run.WriteArtifacts("gpedit-navigation-identity.png");
        }

        string? settingsFile = sandbox.SettingsFilePath();
        string persisted = settingsFile is null ? string.Empty : File.ReadAllText(settingsFile);
        JsonObject? sortMap = JsonNode.Parse(persisted)?["Sorts"]?.AsObject();
        string[] savedKeys = sortMap?.Select(pair => pair.Key).ToArray() ?? [];
        checks.Record("sortKeysUpgraded", savedKeys.Any(key => key.StartsWith(IdentityPrefix, StringComparison.Ordinal)) && !savedKeys.Contains(ambiguousLegacyKey, StringComparer.Ordinal) && !savedKeys.Contains(basicsLegacyKey, StringComparer.Ordinal), $"saved keys=[{string.Join("|", savedKeys)}].");

        using (GpeditRun reopened = GpeditRun.Open(name, sandbox))
        {
            reopened.GoTo(BasicsPath);
            checks.Record("upgradedUniqueSortReloaded", reopened.ListReadout().GetValueOrDefault("Sort") == "setting" && reopened.ListReadout().GetValueOrDefault("SortDir") == "Descending", $"Basics sort after restart={reopened.ListReadout().GetValueOrDefault("Sort")} {reopened.ListReadout().GetValueOrDefault("SortDir")}.");
            checks.Record("openBetaAfterRestart", OpenCollisionCategory(reopened, BetaHelp) && reopened.ListReadout().GetValueOrDefault("Sort") == "setting" && reopened.ListReadout().GetValueOrDefault("SortDir") == "Descending", $"Beta sort after restart={reopened.ListReadout().GetValueOrDefault("Sort")} {reopened.ListReadout().GetValueOrDefault("SortDir")}.");
        }

        checks.AssertAllPassed();
    }

    private static GpeditRow? SelectCollisionFolder(GpeditRun run, string help)
    {
        foreach (GpeditRow row in run.Rows().Where(row => row.Name == Collision))
        {
            run.Shell.Find("ConsoleListRow_" + row.Index.ToString(System.Globalization.CultureInfo.InvariantCulture))?.Click();
            if (ShellRun.WaitUntil(() => run.DescriptionText("hint") == help, TimeSpan.FromSeconds(3)))
            {
                return row;
            }
        }

        return null;
    }

    private static bool OpenCollisionCategory(GpeditRun run, string help)
    {
        if (!run.NodePath().SequenceEqual(ParentPath))
        {
            run.GoTo(ParentPath);
        }

        GpeditRow? row = SelectCollisionFolder(run, help);
        if (row is null)
        {
            return false;
        }

        run.Shell.Find("ConsoleListRow_" + row.Index.ToString(System.Globalization.CultureInfo.InvariantCulture))?.DoubleClick();
        return ShellRun.WaitUntil(() => run.NodePath().SequenceEqual(ParentPath.Append(Collision)) && HasPolicyRows(run, help == BetaHelp ? "Beta identity" : "Alpha identity"), TimeSpan.FromSeconds(8));
    }

    private static bool ExpandOnlyCollisionBranch(GpeditRun run, string branch)
    {
        AutomationElement[] matches = run.Shell.Find(ShellRun.TreePaneId)?
            .FindAllDescendants(cf => cf.ByControlType(ControlType.TreeItem))
            .Where(item => ShellRun.SafeName(item) == Collision)
            .ToArray() ?? [];
        foreach (AutomationElement item in matches)
        {
            try
            {
                if (item.Patterns.ExpandCollapse.IsSupported && item.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value == ExpandCollapseState.Expanded)
                {
                    item.Patterns.ExpandCollapse.Pattern.Collapse();
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        foreach (AutomationElement item in matches)
        {
            try
            {
                if (!item.Patterns.ExpandCollapse.IsSupported)
                {
                    continue;
                }

                item.Patterns.ExpandCollapse.Pattern.Expand();
                if (ShellRun.WaitUntil(() => run.TreeItemNames().Contains(branch, StringComparer.Ordinal), TimeSpan.FromSeconds(3)))
                {
                    return true;
                }

                item.Patterns.ExpandCollapse.Pattern.Collapse();
            }
            catch (Exception)
            {
                return false;
            }
        }

        return false;
    }

    private static bool HasOnlyBranch(GpeditRun run, string shown, string hidden)
    {
        string[] names = run.TreeItemNames();
        return names.Contains(shown, StringComparer.Ordinal) && !names.Contains(hidden, StringComparer.Ordinal);
    }

    private static bool HasPolicyRows(GpeditRun run, string prefix) => run.Rows().Any(row => row.Name.StartsWith(prefix, StringComparison.Ordinal));

    private static bool ClickSetting(GpeditRun run)
    {
        try
        {
            AutomationElement? header = run.Shell.Find(GpeditRun.ListRun_HeaderItemId("setting"));
            if (header is null || !header.Patterns.Invoke.IsSupported)
            {
                return false;
            }

            header.Patterns.Invoke.Pattern.Invoke();
            return ShellRun.WaitUntil(() => run.ListReadout().GetValueOrDefault("Sort") == "setting", TimeSpan.FromSeconds(3));
        }
        catch (Exception)
        {
            return false;
        }
    }
}
