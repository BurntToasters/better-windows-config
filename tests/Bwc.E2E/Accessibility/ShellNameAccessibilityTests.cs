using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Accessibility;

/// <summary>
/// UI Automation names of the Registry Editor shell. The menu bar is named with the console's wording ("Menu Bar"),
/// and the address bar's suggestion list is named "Address suggestions". The list is collapsed until F4 shows it, so
/// the check opens it first. Failure modes: docs/failure-modes/accessibility.md section 7 (7.1 and 7.2).
/// </summary>
[TestClass]
public sealed class ShellNameAccessibilityTests
{
    private const string MenuBarName = "Menu Bar";
    private const string SuggestionsName = "Address suggestions";
    private const string SuggestionsId = "AddressSuggestions";
    private const string ComputerRow = "Computer";
    private static readonly TimeSpan SessionTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan UiTimeout = TimeSpan.FromSeconds(15);

    private static int _checkStart;

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("Accessibility")]
    [TestCategory("Shell")]
    public void RegeditShell_MenuBarAndAddressSuggestionsAreNamed()
    {
        _checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        config.EnsureExecutablesExist();

        using AppSession session = new(config, config.RegeditExePath, SessionTimeout, config.DataRootEnvironment("a11y-shell"));
        _ = ControlTestSupport.EnsureForeground(session);

        CheckMenuBarName(session);
        CheckSuggestionsName(session);

        var failures = E2EResults.FailedChecksSince(_checkStart);
        Assert.AreEqual(0, failures.Count, $"Shell name checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private static void CheckMenuBarName(AppSession session)
    {
        AutomationElement? menuBar = session.Window.FindFirstDescendant(cf => cf.ByControlType(ControlType.MenuBar));
        string name = ControlTestSupport.SafeName(menuBar);
        E2EResults.Record(
            "a11y.shell.menubar",
            string.Equals(name, MenuBarName, StringComparison.Ordinal),
            $"The menu bar Name is '{name}'; expected '{MenuBarName}'.");
    }

    private static void CheckSuggestionsName(AppSession session)
    {
        // F4 is read from the tree with Computer selected, as the keyboard parity checks do.
        AutomationElement? row = ControlTestSupport.FindRowByName(session, ControlTestSupport.TreeControl, ControlType.TreeItem, ComputerRow);
        if (row is not null)
        {
            ControlTestSupport.Select(row);
            row.Focus();
        }

        session.SendKeys("F4");
        AutomationElement? list = null;
        _ = ControlTestSupport.WaitUntil(() => (list = session.Find(SuggestionsId)) is not null && HasEntries(list), UiTimeout);

        string name = ControlTestSupport.SafeName(list);
        E2EResults.Record(
            "a11y.shell.suggestions",
            list is not null && string.Equals(name, SuggestionsName, StringComparison.Ordinal),
            list is null
                ? "The address suggestion list did not open after F4."
                : $"The address suggestion list Name is '{name}'; expected '{SuggestionsName}'.");

        session.SendKeys("ESCAPE");
    }

    private static bool HasEntries(AutomationElement list)
    {
        try
        {
            return list.FindAllChildren().Length > 0;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
