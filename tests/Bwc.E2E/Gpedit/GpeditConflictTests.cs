using System.Text;
using Bwc.E2E.ConsoleFrame;
using Bwc.E2E.Harness;
using Bwc.Gpo.Pol;
using Bwc.Gpo.Store;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Gpedit;

/// <summary>
/// Concurrent edits to one policy field must be reported while the stale editor keeps its pending controls.
/// </summary>
[TestClass]
public sealed class GpeditConflictTests
{
    private const string Root = GpeditRun.RootName;
    private const string Computer = "Computer Configuration";
    private const string Admin = "Administrative Templates";
    private const string Oracle = "BWC Oracle";
    private const string PlainTextBox = "textBoxPlain text:";
    private const string PlainTextKey = @"Software\Policies\BWC-Oracle\Elements\Text";
    private const string PlainTextPolicyId = "Pol_Text_Plain";

    [TestMethod]
    [TestCategory("Gpedit")]
    [TestCategory("E2EOnly")]
    public void Gpedit_Dialog_ConcurrentFieldConflicts()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var checks = new GpeditChecks("dialog", "conflicts");

        RunCommentCase(checks, "comment-a-first", firstIsA: true);
        RunCommentCase(checks, "comment-b-first", firstIsA: false);
        RunStateOptionsCase(checks, "options-a-first", firstIsA: true);
        RunStateOptionsCase(checks, "options-b-first", firstIsA: false);
        RunOptionsAfterCommentCase(checks, "options-after-comment-apply");

        checks.AssertAllPassed();
    }

    private static void RunCommentCase(GpeditChecks checks, string id, bool firstIsA)
    {
        GpeditSandbox sandbox = GpeditSandbox.Create("gpedit-conflict-" + id);
        sandbox.SeedStandard();
        sandbox.DialogEnabled = true;
        using GpeditRun run = GpeditRun.Open("gpedit-conflict-" + id, sandbox);
        run.GoTo(Root, Computer, Admin, Oracle, "Basics");
        using GpeditDialog? dialog = GpeditDialog.Open(run, "Class machine flag setting");
        checks.Record(id + ".dialogOpened", dialog is not null, "the setting dialog opened on the shared policy baseline.");
        if (dialog is null)
        {
            return;
        }

        const string commentA = "comment from editor A";
        const string commentB = "comment from editor B";
        string firstComment = firstIsA ? commentA : commentB;
        string pendingComment = firstIsA ? commentB : commentA;
        _ = dialog.SetComment(pendingComment);
        string order = firstIsA ? "a-first" : "b-first";

        SaveFirstComment(sandbox, firstComment);
        string? afterFirst = sandbox.Store.Open().Machine.Comments?.GetComment(GpeditSandbox.Namespace, "Pol_Class_Machine");
        checks.Record(id + ".firstSaved", afterFirst == firstComment, $"{order}: stored comment after independent first save='{afterFirst}'.");

        SortedDictionary<string, string> beforeConflict = sandbox.PolicyFileHashes();
        _ = dialog.Invoke(GpeditDialog.Apply);
        AutomationElement? conflict = dialog.Find("DialogSaveConflict", 4);
        checks.Record(id + ".conflictReported", conflict is not null, $"{order}: conflict message='{ShellRun.SafeName(conflict)}'.");
        DismissConflict(dialog, conflict);

        bool retained = dialog.IsEnabled(GpeditDialog.Apply)
            && dialog.TextOf(GpeditDialog.Comment) == pendingComment
            && dialog.Read("Dirty") == "1";
        string dirtyReadout = dialog.Read("Dirty");
        string? afterConflict = sandbox.Store.Open().Machine.Comments?.GetComment(GpeditSandbox.Namespace, "Pol_Class_Machine");
        bool unchanged = beforeConflict.SequenceEqual(sandbox.PolicyFileHashes());
        checks.Record(id + ".pendingRetained", retained, $"{order}: Apply={dialog.IsEnabled(GpeditDialog.Apply)}, comment='{dialog.TextOf(GpeditDialog.Comment)}', dirty={dirtyReadout}.");
        checks.Record(id + ".firstValuePreserved", afterConflict == firstComment && unchanged, $"{order}: stored comment after conflict='{afterConflict}', files unchanged={unchanged}.");

        _ = dialog.Invoke(GpeditDialog.Cancel);
        _ = dialog.WaitClosed();

        using GpeditDialog? reopened = GpeditDialog.Open(run, "Class machine flag setting");
        string shownAfterReopen = reopened?.TextOf(GpeditDialog.Comment) ?? string.Empty;
        checks.Record(id + ".reopenShowsCurrent", shownAfterReopen == firstComment, $"{order}: comment shown after reopen='{shownAfterReopen}'.");
        if (reopened is null)
        {
            checks.Record(id + ".retrySaved", false, $"{order}: the setting dialog did not reopen.");
            return;
        }

        _ = reopened.SetComment(pendingComment);
        _ = reopened.Invoke(GpeditDialog.Apply);
        AutomationElement? retryConflict = reopened.Find("DialogSaveConflict", 4);
        string? storedAfterRetry = sandbox.Store.Open().Machine.Comments?.GetComment(GpeditSandbox.Namespace, "Pol_Class_Machine");
        checks.Record(id + ".retrySaved", retryConflict is null && storedAfterRetry == pendingComment, $"{order}: retry conflict='{ShellRun.SafeName(retryConflict)}', stored comment after retry='{storedAfterRetry}'.");
        DismissConflict(reopened, retryConflict);
        _ = reopened.Invoke(GpeditDialog.Cancel);
        _ = reopened.WaitClosed();
    }

    private static void RunStateOptionsCase(GpeditChecks checks, string id, bool firstIsA)
    {
        GpeditSandbox sandbox = GpeditSandbox.Create("gpedit-conflict-" + id);
        sandbox.SeedStandard();
        sandbox.DialogEnabled = true;
        using GpeditRun run = GpeditRun.Open("gpedit-conflict-" + id, sandbox);
        run.GoTo(Root, Computer, Admin, Oracle, "Elements", "Texts");
        using GpeditDialog? dialog = GpeditDialog.Open(run, "Plain text setting");
        checks.Record(id + ".dialogOpened", dialog is not null, "the setting dialog opened on the shared state and options baseline.");
        if (dialog is null)
        {
            return;
        }

        const string optionA = "option from editor A";
        const string optionB = "option from editor B";
        string firstOption = firstIsA ? optionA : optionB;
        string pendingOption = firstIsA ? optionB : optionA;
        _ = dialog.Select(GpeditDialog.Enabled);
        _ = dialog.TypeInto(PlainTextBox, pendingOption);

        SaveFirstOption(sandbox, firstOption);
        string? afterFirst = ReadPlainText(sandbox);
        checks.Record(id + ".firstSaved", afterFirst == firstOption, $"state/options after independent first save: '{afterFirst}'.");

        SortedDictionary<string, string> beforeConflict = sandbox.PolicyFileHashes();
        _ = dialog.Invoke(GpeditDialog.Apply);
        AutomationElement? conflict = dialog.Find("DialogSaveConflict", 4);
        checks.Record(id + ".conflictReported", conflict is not null, $"state/options conflict message='{ShellRun.SafeName(conflict)}'.");
        DismissConflict(dialog, conflict);

        bool retained = dialog.IsEnabled(GpeditDialog.Apply)
            && dialog.IsSelected(GpeditDialog.Enabled)
            && dialog.TextOf(PlainTextBox) == pendingOption
            && dialog.Read("Dirty") == "1";
        string dirtyReadout = dialog.Read("Dirty");
        string? afterConflict = ReadPlainText(sandbox);
        bool unchanged = beforeConflict.SequenceEqual(sandbox.PolicyFileHashes());
        checks.Record(id + ".pendingRetained", retained, $"Apply={dialog.IsEnabled(GpeditDialog.Apply)}, stateEnabled={dialog.IsSelected(GpeditDialog.Enabled)}, option='{dialog.TextOf(PlainTextBox)}', dirty={dirtyReadout}.");
        checks.Record(id + ".firstValuePreserved", afterConflict == firstOption && unchanged, $"stored option after conflict='{afterConflict}', files unchanged={unchanged}.");

        _ = dialog.Invoke(GpeditDialog.Cancel);
        _ = dialog.WaitClosed();

        using GpeditDialog? reopened = GpeditDialog.Open(run, "Plain text setting");
        string shownAfterReopen = reopened?.TextOf(PlainTextBox) ?? string.Empty;
        checks.Record(id + ".reopenShowsCurrent", shownAfterReopen == firstOption, $"option shown after reopen='{shownAfterReopen}'.");
        if (reopened is null)
        {
            checks.Record(id + ".retrySaved", false, "the setting dialog did not reopen.");
            return;
        }

        _ = reopened.Select(GpeditDialog.Enabled);
        _ = reopened.TypeInto(PlainTextBox, pendingOption);
        _ = reopened.Invoke(GpeditDialog.Apply);
        AutomationElement? retryConflict = reopened.Find("DialogSaveConflict", 4);
        string? storedAfterRetry = ReadPlainText(sandbox);
        checks.Record(id + ".retrySaved", retryConflict is null && storedAfterRetry == pendingOption, $"retry conflict='{ShellRun.SafeName(retryConflict)}', stored option after retry='{storedAfterRetry}'.");
        DismissConflict(reopened, retryConflict);
        _ = reopened.Invoke(GpeditDialog.Cancel);
        _ = reopened.WaitClosed();
    }

    /// <summary>
    /// Another editor changes an option, this dialog saves a comment only, and then this dialog changes the same option. The
    /// comment Apply must keep the option the dialog opened with as its baseline, so the option Apply reports the conflict
    /// and keeps the other editor's option (docs/failure-modes/gpedit-dialog.md, W22).
    /// </summary>
    private static void RunOptionsAfterCommentCase(GpeditChecks checks, string id)
    {
        GpeditSandbox sandbox = GpeditSandbox.Create("gpedit-conflict-" + id);
        sandbox.SeedStandard();
        sandbox.DialogEnabled = true;
        using GpeditRun run = GpeditRun.Open("gpedit-conflict-" + id, sandbox);
        run.GoTo(Root, Computer, Admin, Oracle, "Elements", "Texts");
        using GpeditDialog? dialog = GpeditDialog.Open(run, "Plain text setting");
        checks.Record(id + ".dialogOpened", dialog is not null, "the setting dialog opened on the shared state and options baseline.");
        if (dialog is null)
        {
            return;
        }

        const string comment = "comment saved before the option conflict";
        const string otherOption = "option from the other editor";
        const string pendingOption = "option from this editor";
        SaveFirstOption(sandbox, otherOption);
        string? afterOther = ReadPlainText(sandbox);
        checks.Record(id + ".firstSaved", afterOther == otherOption, $"option after the other editor's save: '{afterOther}'.");

        _ = dialog.SetComment(comment);
        _ = dialog.Invoke(GpeditDialog.Apply);
        string? storedComment = ReadComment(sandbox);
        checks.Record(id + ".commentSaved", storedComment == comment, $"stored comment after the comment-only Apply='{storedComment}'.");

        SortedDictionary<string, string> beforeConflict = sandbox.PolicyFileHashes();
        _ = dialog.Select(GpeditDialog.Enabled);
        _ = dialog.TypeInto(PlainTextBox, pendingOption);
        _ = dialog.Invoke(GpeditDialog.Apply);
        AutomationElement? conflict = dialog.Find("DialogSaveConflict", 4);
        checks.Record(id + ".conflictReported", conflict is not null, $"state/options conflict message='{ShellRun.SafeName(conflict)}'.");
        DismissConflict(dialog, conflict);

        bool retained = dialog.IsEnabled(GpeditDialog.Apply)
            && dialog.IsSelected(GpeditDialog.Enabled)
            && dialog.TextOf(PlainTextBox) == pendingOption
            && dialog.Read("Dirty") == "1";
        string dirtyReadout = dialog.Read("Dirty");
        string? afterConflict = ReadPlainText(sandbox);
        bool unchanged = beforeConflict.SequenceEqual(sandbox.PolicyFileHashes());
        checks.Record(id + ".pendingRetained", retained, $"Apply={dialog.IsEnabled(GpeditDialog.Apply)}, stateEnabled={dialog.IsSelected(GpeditDialog.Enabled)}, option='{dialog.TextOf(PlainTextBox)}', dirty={dirtyReadout}.");
        checks.Record(id + ".firstValuePreserved", afterConflict == otherOption && unchanged, $"stored option after conflict='{afterConflict}', files unchanged={unchanged}.");

        _ = dialog.Invoke(GpeditDialog.Cancel);
        _ = dialog.WaitClosed();

        using GpeditDialog? reopened = GpeditDialog.Open(run, "Plain text setting");
        string shownAfterReopen = reopened?.TextOf(PlainTextBox) ?? string.Empty;
        checks.Record(id + ".reopenShowsCurrent", shownAfterReopen == otherOption, $"option shown after reopen='{shownAfterReopen}'.");
        if (reopened is null)
        {
            checks.Record(id + ".retrySaved", false, "the setting dialog did not reopen.");
            return;
        }

        _ = reopened.Select(GpeditDialog.Enabled);
        _ = reopened.TypeInto(PlainTextBox, pendingOption);
        _ = reopened.Invoke(GpeditDialog.Apply);
        AutomationElement? retryConflict = reopened.Find("DialogSaveConflict", 4);
        string? storedAfterRetry = ReadPlainText(sandbox);
        checks.Record(id + ".retrySaved", retryConflict is null && storedAfterRetry == pendingOption, $"retry conflict='{ShellRun.SafeName(retryConflict)}', stored option after retry='{storedAfterRetry}'.");
        DismissConflict(reopened, retryConflict);
        _ = reopened.Invoke(GpeditDialog.Cancel);
        _ = reopened.WaitClosed();
    }

    private static void DismissConflict(GpeditDialog dialog, AutomationElement? conflict)
    {
        if (conflict is null)
        {
            return;
        }

        dialog.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.RETURN);
        _ = ShellRun.WaitUntil(() => dialog.Find("DialogSaveConflict", 0.2) is null, TimeSpan.FromSeconds(4));
    }

    private static void SaveFirstComment(GpeditSandbox sandbox, string comment) =>
        _ = sandbox.Store.Save(GpoSide.Machine, session =>
        {
            session.Comments.SetComment(GpeditSandbox.Namespace, "Pol_Class_Machine", comment);
            session.Comments.RestrictNamespacesTo(GpeditSandbox.Namespace);
        });

    private static void SaveFirstOption(GpeditSandbox sandbox, string value) =>
        _ = sandbox.Store.Save(GpoSide.Machine, session =>
        {
            session.Pol.SetValue(PlainTextKey, "PlainText", PolValueType.String, Encoding.Unicode.GetBytes(value + '\0'));
            session.Comments.RestrictNamespacesTo(GpeditSandbox.Namespace);
        });

    private static string? ReadPlainText(GpeditSandbox sandbox)
    {
        var record = sandbox.Store.Open().Machine.Pol?.GetValue(PlainTextKey, "PlainText");
        return record is null ? null : Encoding.Unicode.GetString(record.Data.ToArray()).TrimEnd('\0');
    }

    private static string? ReadComment(GpeditSandbox sandbox) =>
        sandbox.Store.Open().Machine.Comments?.GetComment(GpeditSandbox.Namespace, PlainTextPolicyId);
}
