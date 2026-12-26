using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Services;

/// <summary>End-to-end coverage for load-order-group identifiers in the Services prerequisite tree.</summary>
[TestClass]
public sealed class ServicesDependencyGroupTests
{
    private const string DirectGroup = "+BwcE2E-Direct-Group";
    private const string NestedGroup = "+BwcE2E-Nested-Group";

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_DependencyGroupsAreOrderedNonExpandableLeaves()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string ordinaryServiceName = $"BwcE2E-{GuiGate.Config.RunId}-2";
        string nestedServiceName = $"BwcE2E-{GuiGate.Config.RunId}-3";
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "dependency-load-order-groups",
            new ServicesFixture("Dependency Root")
            {
                DependsOn = [DirectGroup, ordinaryServiceName],
            },
            new ServicesFixture("Ordinary Prerequisite")
            {
                DependsOn = [NestedGroup, nestedServiceName],
            },
            new ServicesFixture("Nested Ordinary Prerequisite"));

        using (ServicesRun run = ServicesRun.Open("dependency-load-order-groups", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = ServicesPropertiesTests.OpenPropertiesFromContextMenu(run, driver, "Dependency Root");
            AutomationElement? dependenciesTab = opened
                ? driver.WaitForElement("ClassicDialogTab_3", TimeSpan.FromSeconds(3))
                : null;
            bool selectedDependencies = dependenciesTab?.Patterns.SelectionItem.IsSupported == true;
            if (selectedDependencies)
            {
                dependenciesTab!.Patterns.SelectionItem.Pattern.Select();
            }

            bool directRowsLoaded = selectedDependencies && ControlTestSupport.WaitUntil(
                () => FindTreeRow(driver, "ServicesDependenciesPrerequisites", DirectGroup) is not null
                    && FindTreeRow(driver, "ServicesDependenciesPrerequisites", "Ordinary Prerequisite") is not null,
                TimeSpan.FromSeconds(5));
            string[] directNames = TreeNames(driver, "ServicesDependenciesPrerequisites");
            AutomationElement? directGroup = FindTreeRow(driver, "ServicesDependenciesPrerequisites", DirectGroup);
            AutomationElement? ordinary = FindTreeRow(driver, "ServicesDependenciesPrerequisites", "Ordinary Prerequisite");
            bool directOrderAndLeaf = directRowsLoaded
                && Array.IndexOf(directNames, DirectGroup) >= 0
                && Array.IndexOf(directNames, DirectGroup) < Array.IndexOf(directNames, "Ordinary Prerequisite")
                && IsLeaf(directGroup);

            bool ordinaryExpanded = directRowsLoaded && ControlTestSupport.Expand(ordinary);
            bool nestedRowsLoaded = ordinaryExpanded && ControlTestSupport.WaitUntil(
                () => FindTreeRow(driver, "ServicesDependenciesPrerequisites", NestedGroup) is not null
                    && FindTreeRow(driver, "ServicesDependenciesPrerequisites", "Nested Ordinary Prerequisite") is not null,
                TimeSpan.FromSeconds(5));
            string[] nestedNames = TreeNames(driver, "ServicesDependenciesPrerequisites");
            AutomationElement? nestedGroup = FindTreeRow(driver, "ServicesDependenciesPrerequisites", NestedGroup);
            bool nestedOrderAndLeaf = nestedRowsLoaded
                && Array.IndexOf(nestedNames, NestedGroup) >= 0
                && Array.IndexOf(nestedNames, NestedGroup) < Array.IndexOf(nestedNames, "Nested Ordinary Prerequisite")
                && IsLeaf(nestedGroup);
            E2EResults.Record(
                "services.properties.dependency-groups-are-ordered-leaves",
                directOrderAndLeaf && nestedOrderAndLeaf,
                $"Direct rows=[{string.Join(", ", directNames)}], direct group leaf={IsLeaf(directGroup)}; expanded rows=[{string.Join(", ", nestedNames)}], nested group leaf={IsLeaf(nestedGroup)}.");

            bool cancelReachable = driver.WaitForElement("ServicesPropertySheetCancel", TimeSpan.FromSeconds(3))?.IsEnabled == true;
            bool canceled = cancelReachable
                && driver.Invoke("ServicesPropertySheetCancel")
                && driver.WaitForNoDialog(TimeSpan.FromSeconds(5));
            IReadOnlyList<ServicesJournalCall> callsAfterCancel = sandbox.JournalCalls();
            bool groupIdentifiersWereNotQueried = !callsAfterCancel.Any(call =>
                call.Operation == "QueryServiceConfig"
                && (string.Equals(call.ServiceName, DirectGroup, StringComparison.Ordinal)
                    || string.Equals(call.ServiceName, NestedGroup, StringComparison.Ordinal)));
            bool readOnly = callsAfterCancel.Count > 0 && callsAfterCancel.All(call =>
                call.Operation is "EnumerateServices" or "QueryServiceConfig" or "QueryServiceStatus"
                    or "QueryServiceFailureActions" or "QueryServiceAccess" or "EnumDependentServices");
            E2EResults.Record(
                "services.properties.dependency-groups-no-query-or-write-cancel",
                groupIdentifiersWereNotQueried && readOnly && cancelReachable && canceled,
                $"QueryServiceConfig on group ids={callsAfterCancel.Count(call => call.Operation == "QueryServiceConfig" && (call.ServiceName == DirectGroup || call.ServiceName == NestedGroup))}, journal operations=[{string.Join(", ", callsAfterCancel.Select(call => call.Operation))}], Cancel reachable/closed={cancelReachable}/{canceled}.");
        }

        string evidence = sandbox.PublishEvidence("dependency-load-order-groups");
        E2EResults.Record(
            "services.properties.dependency-groups-evidence",
            Directory.Exists(evidence),
            $"Fake SCM seed and query journal are saved at {evidence}.");
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services dependency load-order groups failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private static AutomationElement? FindTreeRow(EditingDriver driver, string treeId, string name)
    {
        AutomationElement? tree = driver.WaitForElement(treeId, TimeSpan.FromMilliseconds(100));
        return tree?.FindAllDescendants(cf => cf.ByControlType(ControlType.TreeItem))
            .FirstOrDefault(row => string.Equals(row.Name, name, StringComparison.Ordinal));
    }

    private static string[] TreeNames(EditingDriver driver, string treeId)
    {
        AutomationElement? tree = driver.WaitForElement(treeId, TimeSpan.FromMilliseconds(100));
        return tree?.FindAllDescendants(cf => cf.ByControlType(ControlType.TreeItem))
            .Select(row => row.Name ?? string.Empty)
            .ToArray() ?? [];
    }

    private static bool IsLeaf(AutomationElement? row)
    {
        try
        {
            return row?.Patterns.ExpandCollapse.PatternOrDefault?.ExpandCollapseState.ValueOrDefault == ExpandCollapseState.LeafNode;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
