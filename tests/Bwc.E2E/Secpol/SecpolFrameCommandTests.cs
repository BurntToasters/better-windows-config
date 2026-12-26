using System.Drawing;
using Bwc.E2E.AppServices;
using Bwc.E2E.ConsoleFrame;
using Bwc.E2E.ContextMenus;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Gpedit.Commands;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>
/// The keys, the menus, Help and the columns of the window. F102 to F115 of
/// docs/failure-modes/secpol-frame.md list the ways to fail.
/// </summary>
[TestClass]
public sealed class SecpolFrameCommandTests
{
    private const string InboundId = "key:localhost|MSFT_NetFirewallRule|MSFT_NetFirewallRule|E2E inbound sample";
    private const string InboundName = "E2E inbound sample";
    private const int ViewMenu = 59003;
    private const int HelpMenu = 59004;
    private const int Columns = 1000;
    private const int HelpTopics = 12804;
    private const int WebSite = 13245;
    private const int About = 57664;
    private const int NewRuleItem = 140;
    private const int PropertiesItem = 201;
    private const string DisplayedColumns = "ConsoleColumns.Displayed";
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(8);

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFrame_StartPageSpeaksToTheUser()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = Start();
        using SecpolRun run = SecpolRun.Open();
        _ = ControlTestSupport.WaitUntil(() => run.PageStatus.Length > 0, WaitTimeout);
        string status = run.PageStatus;
        E2EResults.Record(
            "secpol.frame.start-page-text",
            status.Contains("Select a policy area", StringComparison.Ordinal) &&
                !new[] { "captured", "provider", "snapshot", "path" }.Any(word => status.Contains(word, StringComparison.OrdinalIgnoreCase)),
            $"The start page says '{status}'.");
        AssertNoFailuresSince(checkStart, "The start page speaks about its own code.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFrame_RefreshKeyReadsThePageAgain()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = Start();
        string dataRoot = GuiGate.Config.DataRootFor("secpol-frame-refresh-key");
        string fixturePath = CreateFixture(dataRoot);
        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool opened = OpenRules(run);
            SecpolPolicyFixture.AdvanceFirewallRuleText(fixturePath, InboundId, "display-name", "E2E renamed sample");
            ControlTestSupport.SendKeys(run.Session, "F5");
            bool renamed = opened && run.WaitForRowsContaining("E2E renamed sample", WaitTimeout);
            E2EResults.Record(
                "secpol.frame.f5-reads-again",
                renamed && run.PageTitle == "Inbound Rules",
                $"Opened={opened}; new name shown={renamed}; page='{run.PageTitle}'; rows=[{string.Join(" | ", run.ListRows())}].");

            // A list must not change behind an editor.
            bool sheetOpen = renamed && run.SelectRuleRowContaining("E2E renamed sample") && run.ClickProperties() &&
                run.WaitForDialog("SecpolFirewallRulePropertiesStatus", WaitTimeout);
            SecpolPolicyFixture.AdvanceFirewallRuleText(fixturePath, InboundId, "display-name", "E2E second name");
            _ = sheetOpen && run.TryClickToolbarRefresh();
            Thread.Sleep(1000);
            bool unchanged = sheetOpen && !run.ListRows().Any(row => row.Contains("E2E second name", StringComparison.Ordinal));
            _ = run.ClickDialogButton("SecpolFirewallRulePropertiesCancel");
            E2EResults.Record(
                "secpol.frame.no-refresh-behind-an-editor",
                unchanged,
                $"Editor open={sheetOpen}; list unchanged behind it={unchanged}.");
        }

        AssertNoFailuresSince(checkStart, "F5 did not read the page again.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFrame_RefreshKeepsTheColumnWidths()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = Start();
        string dataRoot = GuiGate.Config.DataRootFor("secpol-frame-rule-widths");
        string fixturePath = CreateFixture(dataRoot);
        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool opened = OpenRules(run);
            int before = HeaderWidth(run, "rule");
            if (opened && run.Session.Find("ConsoleListDivider_rule") is { } divider)
            {
                Rectangle grip = divider.BoundingRectangle;
                _ = ControlTestSupport.EnsureForeground(run.Session);
                ShellRun.DragStart(new Point(grip.Left + (grip.Width / 2), grip.Top + (grip.Height / 2)), 90);
                ShellRun.DragEnd();
            }

            int dragged = HeaderWidth(run, "rule");
            SecpolPolicyFixture.AdvanceFirewallRuleText(fixturePath, InboundId, "display-name", "E2E renamed sample");
            bool refreshed = opened && run.TryClickToolbarRefresh() && run.WaitForRowsContaining("E2E renamed sample", WaitTimeout);
            int after = HeaderWidth(run, "rule");
            E2EResults.Record(
                "secpol.frame.refresh-keeps-rule-column-width",
                before > 0 && Math.Abs(dragged - before - 90) <= 3 && refreshed && Math.Abs(after - dragged) <= 1,
                $"Opened={opened}; width before={before}, after the drag={dragged}, after the refresh={after}; refreshed={refreshed}.");
        }

        AssertNoFailuresSince(checkStart, "A refresh changed the width of a rule column.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFrame_HelpCommandsAreAvailable()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = Start();
        using SecpolRun run = SecpolRun.Open();
        ControlTestSupport.SendKeys(run.Session, "F1");
        RecordStatusBar(run, "f1", "Help Topics requested");
        RecordStatusBar(run, "web-site", "Project site requested", WebSite);
        RecordStatusBar(run, "help-topics", "Help Topics requested", HelpTopics);

        bool chosen = OpenMenu(run, HelpMenu, About);
        IntPtr box = chosen
            ? AppServicesSupport.WaitForOwnedWindow(
                run.Session.MainHwnd, AboutProbe.NativeClass, AboutProbe.TitleFor("Local Security Policy"), WaitTimeout)
            : IntPtr.Zero;
        string text = (box == IntPtr.Zero ? string.Empty : AboutProbe.TextOf(box)).ReplaceLineEndings(" | ");
        E2EResults.Record(
            "secpol.frame.about",
            text.Contains("Better Windows Config | Version ", StringComparison.Ordinal),
            $"About chosen={chosen}; box={box != IntPtr.Zero}; text='{text}'.");
        bool closed = box != IntPtr.Zero && AboutProbe.Close(box, "secpol.frame.about.foreground").Closed;
        E2EResults.Record("secpol.frame.about.closed", closed, $"Closed={closed}.");
        AssertNoFailuresSince(checkStart, "A Help command of the window does nothing.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFrame_PageCommandsComeBackAfterAbout()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = Start();
        string dataRoot = GuiGate.Config.DataRootFor("secpol-frame-about-during-read");
        string fixturePath = CreateFixture(dataRoot);
        var slowRead = new Dictionary<string, string>(StringComparer.Ordinal) { ["BWC_E2E_SECPOL_FIXTURE_READ_DELAY_MS"] = "5000" };
        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, slowRead))
        {
            bool reading = run.OpenFirewallOverview() && run.ActivateListRow("Inbound Rules");
            bool chosen = reading && OpenMenu(run, HelpMenu, About);
            IntPtr box = chosen
                ? AppServicesSupport.WaitForOwnedWindow(
                    run.Session.MainHwnd, AboutProbe.NativeClass, AboutProbe.TitleFor("Local Security Policy"), WaitTimeout)
                : IntPtr.Zero;
            bool openedFirst = box != IntPtr.Zero && !run.ListRows().Any(row => row.Contains(InboundName, StringComparison.Ordinal));
            bool readBehindBox = openedFirst && run.WaitForRowsContaining(InboundName, WaitTimeout);
            bool offBehindBox = readBehindBox && !run.FirewallCommandEnabled("SecpolFirewallNewRule");
            bool closed = box != IntPtr.Zero && AboutProbe.Close(box, "secpol.frame.about-during-read.foreground").Closed;
            bool commandBack = closed && ControlTestSupport.WaitUntil(() => run.FirewallCommandEnabled("SecpolFirewallNewRule"), WaitTimeout);
            E2EResults.Record(
                "secpol.frame.page-commands-come-back-after-about",
                readBehindBox && offBehindBox && commandBack,
                $"Reading={reading}; About open before the rules={openedFirst}; rules read behind it={readBehindBox}; New Rule off behind it={offBehindBox}; closed={closed}; New Rule on after it={commandBack}.");
        }

        AssertNoFailuresSince(checkStart, "New Rule stayed off after the About box was closed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFrame_HiddenColumnStaysHiddenAfterRefresh()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = Start();
        string dataRoot = GuiGate.Config.DataRootFor("secpol-frame-columns");
        string fixturePath = CreateFixture(dataRoot);
        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool opened = OpenRules(run);
            bool dialogOpen = opened && OpenMenu(run, ViewMenu, Columns) && run.WaitForDialog(DisplayedColumns, WaitTimeout);
            bool removed = dialogOpen && run.SelectDialogListItem(DisplayedColumns, "Action") && run.ClickDialogButton("ConsoleColumns.Remove") &&
                run.ClickDialogButton("ConsoleColumns.Ok") && run.WaitForDialogGone("ConsoleColumns.Ok", WaitTimeout);
            bool hidden = removed && ControlTestSupport.WaitUntil(() => !run.RuleHeaders().Contains("Action", StringComparer.Ordinal), WaitTimeout);
            SecpolPolicyFixture.AdvanceFirewallRuleText(fixturePath, InboundId, "display-name", "E2E renamed sample");
            bool refreshed = hidden && run.TryClickToolbarRefresh() && run.WaitForRowsContaining("E2E renamed sample", WaitTimeout);
            string[] afterRefresh = run.RuleHeaders().ToArray();

            // Another page has other columns. The way back must bring the choice back too.
            bool returned = refreshed && run.SelectTreeItem("Outbound Rules") && run.WaitForRowsContaining("E2E outbound sample", WaitTimeout) &&
                run.SelectTreeItem("Security Settings") && run.WaitForRowsContaining("Account Policies", WaitTimeout) &&
                run.SelectTreeItem("Inbound Rules") && run.WaitForRowsContaining("E2E renamed sample", WaitTimeout);
            string[] afterReturn = run.RuleHeaders().ToArray();
            E2EResults.Record(
                "secpol.frame.hidden-column-stays-hidden",
                hidden && refreshed && returned && !afterRefresh.Contains("Action", StringComparer.Ordinal) &&
                    !afterReturn.Contains("Action", StringComparer.Ordinal) && afterReturn.Contains("Enabled", StringComparer.Ordinal),
                $"Dialog open={dialogOpen}; removed={removed}; after the refresh=[{string.Join(" | ", afterRefresh)}]; after another page={returned} [{string.Join(" | ", afterReturn)}].");
        }

        AssertNoFailuresSince(checkStart, "A column that was removed came back.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFrame_ContextMenusCarryThePageCommands()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = Start();
        string dataRoot = GuiGate.Config.DataRootFor("secpol-frame-context-menus");
        string fixturePath = CreateFixture(dataRoot);
        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        using (var menus = new ContextMenuDriver(run.Session))
        {
            string[] treeNames = ["New Rule", "Refresh", "Export List...", "Help"];
            string[] rowNames =
                ["New Rule", "Enable Rule", "Disable Rule", "Delete Rule", "Refresh", "Export List...", "Properties", "Help"];
            bool opened = OpenRules(run) && run.SelectTreeItem("Security Settings") && run.WaitForRowsContaining("Account Policies", WaitTimeout);

            // A right click on a node that is not selected shows that page first, so the menu belongs to the clicked node.
            MenuSnapshot? treeMenu = opened ? menus.RightClickForMenu(() => TreeItem(run, "Inbound Rules"), treeNames) : null;
            RecordMenu("tree", treeMenu, treeNames, run.PageTitle == "Inbound Rules" && treeMenu?.Find(NewRuleItem)?.Enabled == true);
            CloseMenu(run, menus);

            bool rules = run.WaitForRowsContaining(InboundName, WaitTimeout);
            MenuSnapshot? rowMenu = rules ? menus.RightClickForMenu(() => RuleRow(run), rowNames) : null;
            RecordMenu("row", rowMenu, rowNames, rowMenu?.Find(PropertiesItem)?.Enabled == true);
            bool propertiesOpen = rowMenu is not null && menus.Invoke(PropertiesItem) &&
                run.WaitForDialog("SecpolFirewallRulePropertiesStatus", WaitTimeout);
            E2EResults.Record("secpol.frame.context-menu-properties", propertiesOpen, $"Properties of the menu opened the rule={propertiesOpen}.");
            _ = run.ClickDialogButton("SecpolFirewallRulePropertiesCancel");
            _ = run.WaitForDialogGone("SecpolFirewallRulePropertiesCancel", WaitTimeout);

            _ = run.SelectRuleRowContaining(InboundName);
            RuleRow(run)?.Focus();
            ControlTestSupport.SendKeys(run.Session, "SHIFT+F10");
            RecordMenu("keyboard", menus.WaitForMenu(rowNames, WaitTimeout), rowNames, expectedState: true);
            CloseMenu(run, menus);
        }

        AssertNoFailuresSince(checkStart, "A context menu of the window is missing or has the wrong commands.");
    }

    private static int Start()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        return E2EResults.CheckCount;
    }

    private static string CreateFixture(string dataRoot) =>
        SecpolPolicyFixture.CreateFirewall(dataRoot, includeDirectionalRules: true, includeEditableRuleDetails: true);

    private static bool OpenRules(SecpolRun run) =>
        run.OpenFirewallOverview() && run.ActivateListRow("Inbound Rules") && run.WaitForRowsContaining(InboundName, WaitTimeout);

    private static int HeaderWidth(SecpolRun run, string column) =>
        run.Session.Find("ConsoleListHeader_" + column)?.BoundingRectangle.Width ?? 0;

    private static AutomationElement? TreeItem(SecpolRun run, string name) => run.Session.Find(SecpolRun.TreeId)
        ?.FindAllDescendants(cf => cf.ByControlType(ControlType.TreeItem))
        .FirstOrDefault(item => SecpolRun.NameMatches(item, name));

    private static AutomationElement? RuleRow(SecpolRun run) => run.Session.Find(SecpolRun.ListId)
        ?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
        .FirstOrDefault(item => SecpolRun.NameOrEmpty(item).Contains(InboundName, StringComparison.Ordinal));

    /// <summary>Walks a menu path. False when an entry is missing or cannot be chosen.</summary>
    private static bool OpenMenu(SecpolRun run, params int[] path)
    {
        using var menu = new EditingDriver(run.Session);
        try
        {
            menu.OpenMenu(path);
            return true;
        }
        catch (InvalidOperationException)
        {
            _ = ControlTestSupport.CloseOpenMenus(run.Session);
            return false;
        }
    }

    private static void RecordStatusBar(SecpolRun run, string name, string expected, int? menuCommand = null)
    {
        bool chosen = menuCommand is not { } command || OpenMenu(run, HelpMenu, command);
        string text = string.Empty;
        bool shown = chosen && ControlTestSupport.WaitUntil(
            () => (text = run.Session.Find("StatusBar.Pane0")?.Name ?? string.Empty).Contains(expected, StringComparison.Ordinal), WaitTimeout);
        E2EResults.Record("secpol.frame.help." + name, shown, $"Chosen={chosen}; status bar='{text}'.");
    }

    private static void RecordMenu(string name, MenuSnapshot? menu, string[] expected, bool expectedState) => E2EResults.Record(
        "secpol.frame.context-menu." + name,
        menu is not null && menu.Names.SequenceEqual(expected, StringComparer.Ordinal) && expectedState,
        $"Menu=[{string.Join(" | ", menu?.Names ?? [])}]; expected=[{string.Join(" | ", expected)}]; page and command state as expected={expectedState}.");

    private static void CloseMenu(SecpolRun run, ContextMenuDriver menus)
    {
        ControlTestSupport.SendKeys(run.Session, "ESCAPE");
        _ = menus.WaitForNoMenu();
    }

    private static void AssertNoFailuresSince(int start, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
