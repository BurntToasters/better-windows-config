using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Navigation;

/// <summary>
/// The address bar must reach a key that another program made after its parent was read. The tree reads a level once,
/// so the first miss has to read it again (docs/failure-modes/tree.md, "a key that another program created after the
/// level was read"). The test makes the keys through the registry while the app runs.
/// </summary>
[TestClass]
public sealed class AddressBarNewKeyTests
{
    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("Navigation")]
    [TestCategory("Mutating")]
    public void AddressBar_ReachesAKeyMadeAfterTheParentWasRead()
    {
        int start = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        config.EnsureExecutablesExist();
        var sandbox = new SandboxRegistry(config);
        sandbox.Cleanup();
        ControlTestSupport.SeedKeys(sandbox, ["Alpha", "Omega"]);
        string root = $@"Computer\HKEY_CURRENT_USER\Software\BWC-E2E\{config.RunId}";
        try
        {
            using var session = new AppSession(config, config.RegeditExePath);
            Go(session, "addressbar.new-key.parent", root + @"\Alpha", "Alpha");

            // The level of Alpha and Omega is loaded now. The new key and its child are not in it.
            ControlTestSupport.SeedKeys(sandbox, [@"Middle\Child"]);
            Go(session, "addressbar.new-key.child", root + @"\Middle\Child", "Child");
            string[] rows = ControlTestSupport.Rows(session, ControlTestSupport.TreeControl, ControlType.TreeItem)
                .OrderBy(row => row.BoundingRectangle.Top)
                .Select(ControlTestSupport.SafeName)
                .ToArray();
            int alpha = Array.IndexOf(rows, "Alpha");
            int middle = Array.IndexOf(rows, "Middle");
            int omega = Array.IndexOf(rows, "Omega");
            E2EResults.Record(
                "addressbar.new-key.order",
                alpha >= 0 && alpha < middle && middle < omega,
                $"rows: Alpha={alpha}, Middle={middle}, Omega={omega}; the new key has its place by name.");
            Go(session, "addressbar.new-key.old", root + @"\Omega", "Omega");
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
        }

        IReadOnlyList<string> failed = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failed.Count, string.Join(Environment.NewLine, failed));
    }

    private static void Go(AppSession session, string check, string path, string name)
    {
        bool focused = ControlTestSupport.FocusAddressBar(session);
        if (session.Find("AddressBar") is { } address)
        {
            address.AsTextBox().Text = path;
        }

        ControlTestSupport.SendKeys(session, "Enter");
        string shown = session.WaitForText("AddressBar", path, TimeSpan.FromSeconds(10)) ?? "(missing)";
        bool selected = ControlTestSupport.WaitForTreeSelection(session, name, TimeSpan.FromSeconds(10));
        bool dialog = session.Find("DialogRoot") is not null;
        E2EResults.Record(
            check,
            focused && selected && !dialog && string.Equals(shown, path, StringComparison.OrdinalIgnoreCase),
            $"address='{shown}' '{name}' selected={selected}, error dialog={dialog}.");
        if (dialog)
        {
            ControlTestSupport.SendKeys(session, "Escape");
        }
    }
}
