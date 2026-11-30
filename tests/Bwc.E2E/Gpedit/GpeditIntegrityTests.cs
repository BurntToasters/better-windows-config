using Bwc.E2E.ConsoleFrame;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Bwc.Gpo.Comments;
using Bwc.Gpo.Store;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Gpedit;

/// <summary>
/// Data-integrity rules of the Local Group Policy Editor, seen through its window. A damaged Registry.pol shows its
/// states as Unknown and locks editing without rewriting the file, the one tolerated stray tail is read through, and a
/// save whose output would exceed a reader limit is refused before any file is written. The rules are in
/// docs/failure-modes/gpo-pol.md (1.8) and docs/failure-modes/gpo-store.md (E20).
/// </summary>
[TestClass]
public sealed class GpeditIntegrityTests
{
    private const string Root = GpeditRun.RootName;
    private const string Computer = "Computer Configuration";
    private const string User = "User Configuration";
    private const string Admin = "Administrative Templates";
    private const string Oracle = "BWC Oracle";
    private const string ClassMachine = "Class machine flag setting";
    private const string DecimalPolicy = "Decimal enabled and disabled values setting";
    private const string NoticeId = "GpeditPolicyFileIssueNotice";
    private const string MachineFile = "Machine\\Registry.pol";
    private const string OutputTooLargeId = "DialogSaveError.OutputTooLarge";

    // The policy that carries the long comment seeded near the limit. Its id is the comment key in comment.cmtx.
    private const string CommentPolicy = "Pol_Class_Both";

    // The comment of the refused save: 200 characters on a policy that has no comment yet, so the save adds a string entry and
    // a comment entry to comment.cmtx. The margin is smaller than what that addition takes, so the save is over the limit.
    private const int CommentLength = 200;
    private const int MarginBytes = 256;

    // A stray unit that is not a record start (the start is '[') and not a NUL. It is the same shape as a damaged file.
    private const char StrayUnit = 'x';

    private static readonly string[] ComputerBasics =
    [
        "Class both with an element setting",
        "Class both flag setting",
        "Class machine flag setting",
        "Element key differs from policy key setting",
        "Key outside the policy roots setting",
        "Enabled list and disabled list with value name setting",
        "Decimal enabled and disabled values setting",
        "Disabled list only setting",
        "Disabled value only setting",
        "Enabled list only setting",
        "Enabled value only setting",
        "No value name, elements only setting",
    ];

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("Gpedit")]
    [TestCategory("E2EOnly")]
    public void Gpedit_Integrity_InteriorDamage()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var checks = new GpeditChecks("integrity", "interiorDamage");
        GpeditSandbox sandbox = GpeditSandbox.Create("gpedit-integrity-interior");
        sandbox.SeedStandard();

        // Two valid records with one stray unit between them. The reader refuses the whole file at the stray unit, so no
        // partial policy data is shown and the file must not be rewritten.
        sandbox.WriteRawPolicyFile(
            GpoSide.Machine,
            GpeditSandbox.PolRecordBytes(GpeditSandbox.BasicsKey, "MachineFlag", 4u, BitConverter.GetBytes(1u)),
            GpeditSandbox.StrayUnitBytes(StrayUnit),
            GpeditSandbox.PolRecordBytes(GpeditSandbox.BasicsKey, "BothFlag", 4u, BitConverter.GetBytes(1u)));
        sandbox.DialogEnabled = true;

        SortedDictionary<string, string> before = sandbox.PolicyFileHashes();
        using (GpeditRun run = GpeditRun.Open("gpedit-integrity-interior", sandbox))
        {
            run.GoTo(Root, Computer, Admin, Oracle, "Basics");
            List<GpeditRow> computer = run.Rows();
            checks.Record(
                "rowsStillListed",
                computer.Select(r => r.Name).SequenceEqual(ComputerBasics),
                $"rows={string.Join("|", computer.Select(r => r.Name))}.");
            string[] states = computer.Select(r => r.Cells.ElementAtOrDefault(1) ?? "?").ToArray();
            checks.Record(
                "statesUnknown",
                states.Length > 0 && states.All(s => s == "Unknown"),
                $"states={string.Join("|", states)}; a refused file shows every state as Unknown.");
            string notice = ShellRun.SafeName(run.Shell.Find(NoticeId));
            checks.Record("affectedFileVisible", notice.Contains(MachineFile, StringComparison.Ordinal), $"notice='{notice}'; it names the affected side and file.");

            using GpeditDialog? dialog = GpeditDialog.Open(run, ClassMachine);
            checks.Record("dialogOpens", dialog is not null, "the dialog of an affected policy opens.");
            if (dialog is not null)
            {
                bool noStateSelected = !dialog.IsSelected(GpeditDialog.NotConfigured)
                    && !dialog.IsSelected(GpeditDialog.Enabled)
                    && !dialog.IsSelected(GpeditDialog.Disabled);
                checks.Record("dialogStateUnknown", noStateSelected, $"no state radio selected={noStateSelected}.");
                bool applyEnabled = dialog.IsEnabled(GpeditDialog.Apply);
                checks.Record("dialogCannotEdit", !applyEnabled, $"Apply enabled={applyEnabled}; a file that cannot be read cannot be edited.");
                _ = dialog.Invoke(GpeditDialog.Cancel);
                _ = dialog.WaitClosed();
            }

            run.Measure("computerStates", states);
            run.Measure("policyFileNotice", notice);
            run.WriteArtifacts("gpedit-integrity-interior.png");
        }

        SortedDictionary<string, string> after = sandbox.PolicyFileHashes();
        checks.Record("hashesUnchanged", before.SequenceEqual(after), $"changed files={ChangedKeys(before, after)}.");
        checks.AssertAllPassed();
    }

    [TestMethod]
    [TestCategory("Gpedit")]
    [TestCategory("E2EOnly")]
    public void Gpedit_Integrity_TerminalTail()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var checks = new GpeditChecks("integrity", "terminalTail");
        GpeditSandbox sandbox = GpeditSandbox.Create("gpedit-integrity-tail");
        sandbox.SeedStandard();

        // One valid record followed by exactly two stray bytes at the end. The reader accepts this one terminal unit, so the
        // states are read and the file is left alone while the editor only browses.
        sandbox.WriteRawPolicyFile(
            GpoSide.Machine,
            GpeditSandbox.PolRecordBytes(GpeditSandbox.BasicsKey, "MachineFlag", 4u, BitConverter.GetBytes(1u)),
            GpeditSandbox.StrayUnitBytes(StrayUnit));

        SortedDictionary<string, string> before = sandbox.PolicyFileHashes();
        using (GpeditRun run = GpeditRun.Open("gpedit-integrity-tail", sandbox))
        {
            run.GoTo(Root, Computer, Admin, Oracle, "Basics");
            List<GpeditRow> computer = run.Rows();
            string[] states = computer.Select(r => r.Cells.ElementAtOrDefault(1) ?? "?").ToArray();
            string classMachineState = computer.FirstOrDefault(r => r.Name == ClassMachine)?.Cells.ElementAtOrDefault(1) ?? "?";
            checks.Record(
                "statesRead",
                classMachineState == "Enabled" && states.All(s => s != "Unknown"),
                $"Class machine flag='{classMachineState}', states={string.Join("|", states)}; the seeded value is Enabled.");

            string notice = ShellRun.SafeName(run.Shell.Find(NoticeId));
            checks.Record("noPolicyFileNotice", !notice.Contains(MachineFile, StringComparison.Ordinal), $"notice='{notice}'.");
            string problems = run.Str("ProblemList");
            checks.Record("noPolicyFileProblem", !problems.Contains("PolicyFile", StringComparison.Ordinal), $"ProblemList='{problems}'.");

            run.GoTo(Root, User, Admin, Oracle, "Basics");
            run.Measure("computerStates", states);
            run.Measure("problems", problems);
            run.WriteArtifacts("gpedit-integrity-tail.png");
        }

        SortedDictionary<string, string> after = sandbox.PolicyFileHashes();
        checks.Record("hashesUnchanged", before.SequenceEqual(after), $"changed files={ChangedKeys(before, after)}.");
        checks.AssertAllPassed();
    }

    [TestMethod]
    [TestCategory("Gpedit")]
    [TestCategory("E2EOnly")]
    public void Gpedit_Integrity_OutputTooLarge()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var checks = new GpeditChecks("integrity", "outputTooLarge");
        GpeditSandbox sandbox = GpeditSandbox.Create("gpedit-integrity-outsize");
        sandbox.SeedStandard();
        sandbox.DialogEnabled = true;
        SeedCommentNearLimit(sandbox);

        long seededSize = new FileInfo(GpoFileNames.CmtxPath(sandbox.GpoRoot, GpoSide.Machine)).Length;
        checks.Record(
            "seededNearLimit",
            seededSize == CmtxDocument.MaxBytes - MarginBytes,
            $"comment.cmtx={seededSize} bytes; the reader limit is {CmtxDocument.MaxBytes} and the margin {MarginBytes}.");

        SortedDictionary<string, string> before = sandbox.PolicyFileHashes();
        checks.Record("gptIniCovered", before.TryGetValue("gpt.ini", out string? gptHash) && gptHash != "absent", $"gpt.ini hash={gptHash ?? "missing"}.");

        using (GpeditRun run = GpeditRun.Open("gpedit-integrity-outsize", sandbox))
        {
            run.GoTo(Root, Computer, Admin, Oracle, "Basics");
            using GpeditDialog? dialog = GpeditDialog.Open(run, DecimalPolicy);
            checks.Record("dialogOpens", dialog is not null, "the dialog of a policy with no comment opens.");
            string refusalText = string.Empty;
            if (dialog is not null)
            {
                string pending = new('c', CommentLength);
                _ = dialog.SetComment(pending);
                _ = dialog.Invoke(GpeditDialog.Apply);
                AutomationElement? refusal = dialog.Find(OutputTooLargeId, 4);
                refusalText = ShellRun.SafeName(refusal);
                checks.Record("refused", refusal is not null, $"message='{refusalText}'.");
                DismissMessage(dialog, refusal);

                bool apply = dialog.IsEnabled(GpeditDialog.Apply);
                string shown = dialog.TextOf(GpeditDialog.Comment);
                string dirty = dialog.Read("Dirty");
                checks.Record(
                    "dialogStillDirty",
                    apply && shown == pending && dirty == "1",
                    $"Apply={apply}, comment length={shown.Length} (typed {pending.Length}), dirty={dirty}.");

                _ = dialog.Invoke(GpeditDialog.Cancel);
                _ = dialog.WaitClosed();
            }

            run.Measure("refusal", refusalText);
            run.WriteArtifacts("gpedit-integrity-outsize.png");
        }

        SortedDictionary<string, string> after = sandbox.PolicyFileHashes();
        checks.Record("hashesUnchanged", before.SequenceEqual(after), $"changed files={ChangedKeys(before, after)}.");
        checks.AssertAllPassed();
    }

    /// <summary>
    /// Seeds the machine comment.cmtx so that it is <see cref="CmtxDocument.MaxBytes"/> minus <see cref="MarginBytes"/> bytes
    /// after serialization. The comment is plain ASCII, so its serialized size grows by one byte per character. A probe save
    /// of a known length measures the size, and a second save sets the length that reaches the target.
    /// </summary>
    private static void SeedCommentNearLimit(GpeditSandbox sandbox)
    {
        const int probeLength = 1000;
        string cmtx = GpoFileNames.CmtxPath(sandbox.GpoRoot, GpoSide.Machine);
        SaveLongComment(sandbox, new string('a', probeLength));
        long probeSize = new FileInfo(cmtx).Length;
        int length = probeLength + (int)(CmtxDocument.MaxBytes - MarginBytes - probeSize);
        SaveLongComment(sandbox, new string('a', length));
    }

    private static void SaveLongComment(GpeditSandbox sandbox, string text) =>
        _ = sandbox.Store.Save(GpoSide.Machine, session => session.Comments.SetComment(GpeditSandbox.Namespace, CommentPolicy, text));

    private static void DismissMessage(GpeditDialog dialog, AutomationElement? message)
    {
        if (message is null)
        {
            return;
        }

        dialog.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.RETURN);
        _ = ShellRun.WaitUntil(() => dialog.Find(OutputTooLargeId, 0.2) is null, TimeSpan.FromSeconds(4));
    }

    private static string ChangedKeys(SortedDictionary<string, string> before, SortedDictionary<string, string> after)
    {
        string[] keys = before.Keys
            .Union(after.Keys)
            .Where(key => before.GetValueOrDefault(key, "absent") != after.GetValueOrDefault(key, "absent"))
            .ToArray();
        return keys.Length == 0 ? "none" : string.Join(",", keys);
    }
}
