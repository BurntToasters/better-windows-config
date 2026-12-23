using Bwc.E2E.Controls;
using Bwc.E2E.Gpedit;
using Bwc.E2E.Gpedit.Blind;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.ConsoleFrame;

/// <summary>
/// The navigation history of the editor tree (ConsoleNavigationHistory). An entry the tree cannot show is dropped,
/// and the two equal entries that meet are merged, so the next Back moves on. The fixture is the blind-tree sandbox,
/// whose tree has nested rows (Computer Configuration, Administrative Templates, BWC Oracle). Failure modes:
/// docs/failure-modes/console-frame.md, section 16.
/// </summary>
[TestClass]
public sealed class ConsoleHistoryTests
{
    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("Console")]
    [TestCategory("E2EOnly")]
    public void Console_History_MergesAfterRemoval()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var checks = new ShellChecks("merge", "history");
        using GpeditRun run = BlindKit.Open("history-merge");
        string[] computer = [BlindKit.Root, BlindKit.Computer];
        string[] user = [BlindKit.Root, BlindKit.User];
        string[] oracle = BlindKit.Path(BlindKit.Computer);

        // The pattern expands Administrative Templates without selecting it, so BWC Oracle is a row and no entry.
        bool expanded = ControlTestSupport.Expand(TreeRow(run, BlindKit.Templates))
            && ShellRun.WaitUntil(() => TreeRow(run, BlindKit.Oracle) is not null);
        checks.Record("expand", expanded, "the ExpandCollapse pattern opens Administrative Templates; BWC Oracle is a row.");

        // History: Computer Configuration, User Configuration, BWC Oracle, User Configuration.
        SelectRow(run, BlindKit.Computer);
        checks.Record("computer", ShellRun.WaitUntil(() => run.NodePath().SequenceEqual(computer)), $"Node='{run.Str("Node")}'.");
        SelectRow(run, BlindKit.User);
        checks.Record("user", ShellRun.WaitUntil(() => run.NodePath().SequenceEqual(user)), $"Node='{run.Str("Node")}'.");
        SelectRow(run, BlindKit.Oracle);
        checks.Record("oracle", ShellRun.WaitUntil(() => run.NodePath().SequenceEqual(oracle)), $"Node='{run.Str("Node")}'.");
        SelectRow(run, BlindKit.User);
        checks.Record("userAgain", ShellRun.WaitUntil(() => run.NodePath().SequenceEqual(user)), $"Node='{run.Str("Node")}'.");

        // Collapsing Computer Configuration hides BWC Oracle, an entry the tree can no longer show.
        bool hidden = ControlTestSupport.Collapse(TreeRow(run, BlindKit.Computer))
            && ShellRun.WaitUntil(() => TreeRow(run, BlindKit.Oracle) is null);
        checks.Record(
            "collapsed",
            hidden && run.NodePath().SequenceEqual(user),
            $"BWC Oracle hidden={hidden}, Node='{run.Str("Node")}'.");
        checks.Record("backEnabled", run.Shell.ButtonEnabled("Back"), "Back is enabled with entries behind the selection.");

        // The first Back cannot show BWC Oracle, so the entry is dropped and the selection stays on User Configuration.
        InvokeBack(run);
        checks.Record(
            "refused",
            ShellRun.WaitUntil(() => run.NodePath().SequenceEqual(user)),
            $"Node='{run.Str("Node")}' after the first Back.");

        // The two User Configuration entries that now meet are one, so the second Back moves to Computer Configuration.
        // Before the merge the second Back selected User Configuration again.
        InvokeBack(run);
        checks.Record(
            "secondBack",
            ShellRun.WaitUntil(() => run.NodePath().SequenceEqual(computer)),
            $"Node='{run.Str("Node")}' after the second Back; expected Computer Configuration.");
        run.Shell.WriteArtifacts("console-history-merge.png");
        checks.AssertAllPassed();
    }

    private static AutomationElement? TreeRow(GpeditRun run, string name) => BlindKit.FindTreeRow(run, name);

    private static void SelectRow(GpeditRun run, string name)
    {
        _ = ControlTestSupport.EnsureForeground(run.Shell.Session);
        TreeRow(run, name)?.Click();
        Thread.Sleep(ShellRun.KeySettle);
    }

    private static void InvokeBack(GpeditRun run)
    {
        _ = ControlTestSupport.EnsureForeground(run.Shell.Session);
        run.Shell.Find(ShellRun.ButtonId("Back"))?.Patterns.Invoke.Pattern.Invoke();
        Thread.Sleep(ShellRun.KeySettle);
    }
}
