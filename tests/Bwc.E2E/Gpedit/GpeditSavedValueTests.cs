using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Bwc.E2E.ConsoleFrame;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Bwc.Gpo.Store;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Gpedit;

/// <summary>
/// What a save of the setting dialog writes, compared with what the user changed and what the controls show. The policy
/// file is read by the parser of the sandbox, not by the product. The rules are in docs/failure-modes/gpedit-options.md,
/// section 19, and docs/failure-modes/gpedit-dialog.md, W28 to W30.
/// </summary>
[TestClass]
public sealed class GpeditSavedValueTests
{
    private const string Root = GpeditRun.RootName;
    private const string Computer = "Computer Configuration";
    private const string User = "User Configuration";
    private const string Admin = "Administrative Templates";
    private const string Oracle = "BWC Oracle";
    private const string NumberKey = @"Software\Policies\BWC-Oracle\Elements\Number";
    private const string TextKey = @"Software\Policies\BWC-Oracle\Elements\Text";
    private const string ClassMachine = "Class machine flag setting";
    private const uint RegSz = 1;
    private const uint RegDword = 4;
    private const uint RegMultiSz = 7;

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("Gpedit")]
    [TestCategory("E2EOnly")]
    public void Gpedit_Options_EmptyNumber()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var checks = new GpeditChecks("options", "emptynumber");
        using GpeditRun run = Start("gpedit-options-emptynumber", out GpeditSandbox sandbox);

        run.GoTo(Root, User, Admin, Oracle, "Elements", "Numbers");
        const string Required = "textBoxRequired number:";
        const string RequiredRow = "Decimal that is required setting";
        string caption = string.Format(CultureInfo.CurrentCulture, GpeditOptionsTests.ResourceText("Dialog", "DialogRequiredCaption"), "Required number");
        using (GpeditDialog? dialog = GpeditDialog.Open(run, RequiredRow))
        {
            checks.Record("required.opens", dialog is not null, "the policy with a required number opens.");
            if (dialog is null)
            {
                checks.AssertAllPassed();
                return;
            }

            SortedDictionary<string, string> before = sandbox.PolicyFileHashes();
            _ = dialog.Select(GpeditDialog.Enabled);
            _ = dialog.TypeInto(Required, "100");
            PressBackspace(dialog, 3);
            checks.Record("required.isEmpty", dialog.TextOf(Required).Length == 0, $"the box shows '{dialog.TextOf(Required)}' after 100 and three Backspaces.");

            void ExpectRefusal(string id, string button)
            {
                _ = dialog.Invoke(button);
                (string Caption, string Text)? message = dialog.WaitMessage(4);
                checks.Record(
                    id + ".message",
                    message is not null && message.Value.Caption.Trim() == caption.Trim() && message.Value.Text == GpeditOptionsTests.ResourceText("Dialog", "DialogRequiredText"),
                    $"message={message?.Caption}|{message?.Text}.");
                if (message is not null)
                {
                    _ = dialog.DismissMessage();
                }

                checks.Record(id + ".focus", ShellRun.WaitUntil(() => dialog.FocusedId() == Required, TimeSpan.FromSeconds(3)), $"focus='{dialog.FocusedId()}'.");
                checks.Record(
                    id + ".staysOpen",
                    dialog.Read("Policy").EndsWith("Pol_Decimal_Required", StringComparison.Ordinal) && dialog.IsEnabled(GpeditDialog.Apply),
                    $"policy='{dialog.Read("Policy")}', Apply enabled={dialog.IsEnabled(GpeditDialog.Apply)}.");
            }

            ExpectRefusal("required.apply", GpeditDialog.Apply);
            ExpectRefusal("required.next", GpeditDialog.Next);
            ExpectRefusal("required.ok", GpeditDialog.Ok);
            checks.Record("required.nothingWritten", before.SequenceEqual(sandbox.PolicyFileHashes()), "the refused saves leave every policy file as it was.");

            _ = dialog.TypeInto(Required, "7");
            _ = dialog.Invoke(GpeditDialog.Apply);
            checks.Record("required.savesTyped", WaitForRecord(sandbox, GpoSide.User, NumberKey, "RequiredNumber", RegDword, Dword(7)), Describe(sandbox, GpoSide.User));

            // A stored number does not stand in for the missing one.
            before = sandbox.PolicyFileHashes();
            _ = dialog.TypeInto(Required, string.Empty);
            ExpectRefusal("required.stored", GpeditDialog.Apply);
            checks.Record("required.storedKept", before.SequenceEqual(sandbox.PolicyFileHashes()), Describe(sandbox, GpoSide.User));
            _ = dialog.Screenshot("gpedit-options-emptynumber-dialog.png");
            Close(dialog);
        }

        run.GoTo(Root, Computer, Admin, Oracle, "Elements", "Numbers");
        const string Spin = "numericUpDownNumber from 10 to 500:.Text";
        using (GpeditDialog? dialog = GpeditDialog.Open(run, "Decimal with a range setting"))
        {
            checks.Record("optional.opens", dialog is not null, "the policy with a number that is not required opens.");
            if (dialog is not null)
            {
                _ = dialog.Select(GpeditDialog.Enabled);
                _ = dialog.TypeInto(Spin, "100");
                PressBackspace(dialog, 3);
                _ = dialog.Invoke(GpeditDialog.Apply);
                checks.Record("optional.savesDefault", WaitForRecord(sandbox, GpoSide.Machine, NumberKey, "MinMaxNumber", RegDword, Dword(25)), "E/Decimal_Empty saves the default 25. " + Describe(sandbox, GpoSide.Machine));
                checks.Record("optional.showsSaved", ShellRun.WaitUntil(() => dialog.TextOf(Spin) == "25", TimeSpan.FromSeconds(3)), $"after the save the box shows '{dialog.TextOf(Spin)}'.");

                _ = dialog.TypeInto(Spin, "40");
                _ = dialog.Invoke(GpeditDialog.Apply);
                checks.Record("optional.savesTyped", WaitForRecord(sandbox, GpoSide.Machine, NumberKey, "MinMaxNumber", RegDword, Dword(40)), Describe(sandbox, GpoSide.Machine));

                _ = dialog.TypeInto(Spin, "49");
                PressBackspace(dialog, 2);
                checks.Record("optional.backToStored", !dialog.IsEnabled(GpeditDialog.Apply), $"an emptied box stands for the stored 40, so nothing is to be saved; Apply enabled={dialog.IsEnabled(GpeditDialog.Apply)}.");
                _ = dialog.Invoke(GpeditDialog.Ok);
                _ = dialog.WaitClosed();
                checks.Record("optional.storedKept", WaitForRecord(sandbox, GpoSide.Machine, NumberKey, "MinMaxNumber", RegDword, Dword(40)), Describe(sandbox, GpoSide.Machine));
            }
        }

        run.Measure("userRecords", Describe(sandbox, GpoSide.User));
        run.Measure("machineRecords", Describe(sandbox, GpoSide.Machine));
        run.WriteArtifacts("gpedit-options-emptynumber.png");
        checks.AssertAllPassed();
    }

    [TestMethod]
    [TestCategory("Gpedit")]
    [TestCategory("E2EOnly")]
    public void Gpedit_Options_StoredLineBreaks()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var checks = new GpeditChecks("options", "linebreaks");
        const string name = "gpedit-options-linebreaks";
        GpeditSandbox sandbox = GpeditSandbox.Create(name);
        sandbox.DialogEnabled = true;
        const string Title = "Texts with stored line breaks";
        sandbox.AddPolicy(
            "Pol_Text_LineBreaks",
            Title,
            "Texts",
            TextKey,
            valueName: null,
            [
                new XElement("text", new XAttribute("id", "BrokenText"), new XAttribute("valueName", "BrokenText")),
                new XElement("text", new XAttribute("id", "BrokenCombo"), new XAttribute("valueName", "BrokenCombo")),
                new XElement("text", new XAttribute("id", "LongText"), new XAttribute("valueName", "LongText"), new XAttribute("maxLength", 5)),
                new XElement("multiText", new XAttribute("id", "BrokenLines"), new XAttribute("valueName", "BrokenLines")),
                new XElement("boolean", new XAttribute("id", "OtherCheck"), new XAttribute("valueName", "OtherCheck")),
            ],
            [
                new XElement("textBox", new XAttribute("refId", "BrokenText"), new XElement("label", "Broken text:")),
                new XElement("comboBox", new XAttribute("refId", "BrokenCombo"), new XElement("label", "Broken combo:"), new XElement("suggestion", "Suggestion")),
                new XElement("textBox", new XAttribute("refId", "LongText"), new XElement("label", "Long text:")),
                new XElement("multiTextBox", new XAttribute("refId", "BrokenLines")),
                new XElement("checkBox", new XAttribute("refId", "OtherCheck"), "Other check"),
            ]);
        const string StoredText = "first\r\nsecond\nthird";
        byte[] text = Text(StoredText);
        byte[] combo = Text("one\r\ntwo");
        byte[] tooLong = Text("0123456789");
        byte[] lines = Text("line 1\0line\n2\0line 3\0");
        sandbox.SeedRecords(
            GpoSide.Machine,
            [
                (TextKey, "BrokenText", RegSz, text),
                (TextKey, "BrokenCombo", RegSz, combo),
                (TextKey, "LongText", RegSz, tooLong),
                (TextKey, "BrokenLines", RegMultiSz, lines),
                (TextKey, "OtherCheck", RegDword, Dword(1)),
            ]);
        using GpeditRun run = GpeditRun.Open(name, sandbox);
        run.GoTo(Root, Computer, Admin, Oracle, "Elements", "Texts");

        using (GpeditDialog? dialog = GpeditDialog.Open(run, Title + " setting"))
        {
            checks.Record("opens", dialog is not null, "the policy with the stored line breaks opens.");
            if (dialog is null)
            {
                checks.AssertAllPassed();
                return;
            }

            const string TextBox = "textBoxBroken text:";
            Thread.Sleep(500);
            checks.Record("isClean", dialog.IsSelected(GpeditDialog.Enabled) && !dialog.IsEnabled(GpeditDialog.Apply), $"Enabled={dialog.IsSelected(GpeditDialog.Enabled)}, Apply enabled={dialog.IsEnabled(GpeditDialog.Apply)} right after the open.");
            checks.Record("allLinesInTheBox", dialog.TextOf(TextBox).Contains("third", StringComparison.Ordinal), $"the one-line box holds '{Escape(dialog.TextOf(TextBox))}'.");

            _ = dialog.Toggle("checkBoxOther check");
            _ = dialog.Invoke(GpeditDialog.Apply);
            bool applied = ShellRun.WaitUntil(() => !dialog.IsEnabled(GpeditDialog.Apply), TimeSpan.FromSeconds(8));
            checks.Record("other.applied", applied && !HasRecord(sandbox, GpoSide.Machine, TextKey, "OtherCheck", RegDword, Dword(1)), "the other option was saved. " + Describe(sandbox, GpoSide.Machine));
            checks.Record("other.textKept", HasRecord(sandbox, GpoSide.Machine, TextKey, "BrokenText", RegSz, text), Describe(sandbox, GpoSide.Machine));
            checks.Record("other.comboKept", HasRecord(sandbox, GpoSide.Machine, TextKey, "BrokenCombo", RegSz, combo), Describe(sandbox, GpoSide.Machine));
            checks.Record("other.longTextKept", HasRecord(sandbox, GpoSide.Machine, TextKey, "LongText", RegSz, tooLong), Describe(sandbox, GpoSide.Machine));
            checks.Record("other.linesKept", HasRecord(sandbox, GpoSide.Machine, TextKey, "BrokenLines", RegMultiSz, lines), Describe(sandbox, GpoSide.Machine));

            TypeAtEnd(dialog, TextBox, "x");
            _ = dialog.Invoke(GpeditDialog.Apply);
            checks.Record("edit.textKeepsLineEnds", WaitForRecord(sandbox, GpoSide.Machine, TextKey, "BrokenText", RegSz, Text(StoredText + "x")), Describe(sandbox, GpoSide.Machine));

            TypeAtEnd(dialog, "comboBoxBroken combo:", "x");
            _ = dialog.Invoke(GpeditDialog.Apply);
            checks.Record("edit.comboKeepsLineEnds", WaitForRecord(sandbox, GpoSide.Machine, TextKey, "BrokenCombo", RegSz, Text("one\r\ntwox")), Describe(sandbox, GpoSide.Machine));

            // The multi-line box shows the line break inside the second line as a line of its own, so an edit saves four lines.
            TypeAtEnd(dialog, "multiTextBoxBrokenLines", "x");
            _ = dialog.Invoke(GpeditDialog.Apply);
            checks.Record("edit.linesAsShown", WaitForRecord(sandbox, GpoSide.Machine, TextKey, "BrokenLines", RegMultiSz, Text("line 1\0line\02\0line 3x\0")), Describe(sandbox, GpoSide.Machine));
            _ = dialog.Screenshot("gpedit-options-linebreaks-dialog.png");
            Close(dialog);
        }

        // A box whose stored text has no line break stays a one-line box: Enter is the OK button.
        using (GpeditDialog? dialog = GpeditDialog.Open(run, "Plain text setting"))
        {
            checks.Record("plain.opens", dialog is not null, "the plain text policy opens.");
            if (dialog is not null)
            {
                _ = dialog.Select(GpeditDialog.Enabled);
                _ = dialog.TypeInto("textBoxPlain text:", "abc");
                dialog.Press(VirtualKeyShort.RETURN);
                checks.Record("plain.enterIsOk", dialog.WaitClosed() && WaitForRecord(sandbox, GpoSide.Machine, TextKey, "PlainText", RegSz, Text("abc")), Describe(sandbox, GpoSide.Machine));
            }
        }

        run.Measure("machineRecords", Describe(sandbox, GpoSide.Machine));
        run.WriteArtifacts("gpedit-options-linebreaks.png");
        checks.AssertAllPassed();
    }

    [TestMethod]
    [TestCategory("Gpedit")]
    [TestCategory("E2EOnly")]
    public void Gpedit_Options_SharedValueName()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var checks = new GpeditChecks("options", "sharedname");
        const string name = "gpedit-options-sharedname";
        const string Row = "Number under the value name of the setting setting";
        const string Spin = "numericUpDownMinutes after midnight:.Text";
        GpeditSandbox sandbox = GpeditSandbox.Create(name);
        sandbox.DialogEnabled = true;
        sandbox.SeedStandard();

        // The shape of 78 policies of Windows, for example the time of the daily scan of Microsoft Defender.
        sandbox.AddPolicy(
            "Pol_Shared_Number",
            "Number under the value name of the setting",
            "Numbers",
            NumberKey,
            valueName: "SharedNumber",
            [new XElement("decimal", new XAttribute("id", "SharedNumber"), new XAttribute("valueName", "SharedNumber"), new XAttribute("minValue", 0), new XAttribute("maxValue", 1440))],
            [new XElement("decimalTextBox", new XAttribute("refId", "SharedNumber"), new XAttribute("defaultValue", 60), "Minutes after midnight:")]);
        using GpeditRun run = GpeditRun.Open(name, sandbox);
        run.GoTo(Root, Computer, Admin, Oracle, "Elements", "Numbers");

        // The number in the file is the value of the setting too, so classic reads 0 as Disabled (policy-state.md, section 1).
        foreach ((uint value, string state) in new[] { (120u, "Enabled"), (1u, "Enabled"), (0u, "Disabled") })
        {
            string id = "enabled" + value.ToString(CultureInfo.InvariantCulture);
            string shown = value.ToString(CultureInfo.InvariantCulture);
            using (GpeditDialog? dialog = GpeditDialog.Open(run, Row))
            {
                checks.Record(id + ".opens", dialog is not null, "the policy opens.");
                if (dialog is null)
                {
                    checks.AssertAllPassed();
                    return;
                }

                _ = dialog.Select(GpeditDialog.Enabled);
                _ = dialog.TypeInto(Spin, shown);
                _ = dialog.Invoke(GpeditDialog.Ok);
                _ = dialog.WaitClosed();
            }

            checks.Record(id + ".saved", HasRecord(sandbox, GpoSide.Machine, NumberKey, "SharedNumber", RegDword, Dword(value)), Describe(sandbox, GpoSide.Machine));
            checks.Record(id + ".list", ShellRun.WaitUntil(() => StateOf(run, Row) == state, TimeSpan.FromSeconds(5)), $"the list says '{StateOf(run, Row)}', expected '{state}'.");
            if (state == "Disabled")
            {
                continue;
            }

            using GpeditDialog? again = GpeditDialog.Open(run, Row);
            checks.Record(
                id + ".reopened",
                again is not null && again.IsSelected(GpeditDialog.Enabled) && again.TextOf(Spin) == shown,
                $"Enabled selected={again?.IsSelected(GpeditDialog.Enabled)}, the box shows '{again?.TextOf(Spin)}'.");
            if (again is not null)
            {
                Close(again);
            }
        }

        using (GpeditDialog? dialog = GpeditDialog.Open(run, Row))
        {
            _ = dialog?.Select(GpeditDialog.Enabled);
            _ = dialog?.TypeInto(Spin, "7");
            _ = dialog?.Invoke(GpeditDialog.Apply);
            checks.Record("fromZero", WaitForRecord(sandbox, GpoSide.Machine, NumberKey, "SharedNumber", RegDword, Dword(7)), Describe(sandbox, GpoSide.Machine));
            _ = dialog?.Select(GpeditDialog.Disabled);
            _ = dialog?.Invoke(GpeditDialog.Ok);
            _ = dialog?.WaitClosed();
        }

        checks.Record(
            "disabled",
            ShellRun.WaitUntil(() => StateOf(run, Row) == "Disabled", TimeSpan.FromSeconds(5)) && !sandbox.ReadRecords(GpoSide.Machine).Any(r => r.Name == "SharedNumber"),
            $"the list says '{StateOf(run, Row)}'. " + Describe(sandbox, GpoSide.Machine));
        run.Measure("machineRecords", Describe(sandbox, GpoSide.Machine));
        run.WriteArtifacts("gpedit-options-sharedname.png");
        checks.AssertAllPassed();
    }

    [TestMethod]
    [TestCategory("Gpedit")]
    [TestCategory("E2EOnly")]
    public void Gpedit_Dialog_StoredCommentLineBreaks()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var checks = new GpeditChecks("dialog", "commentlinebreaks");
        const string name = "gpedit-dialog-commentlinebreaks";
        const string Stored = "one\ntwo\u2028three\u0085four";
        GpeditSandbox sandbox = GpeditSandbox.Create(name);
        sandbox.DialogEnabled = true;
        sandbox.SeedStandard();
        sandbox.SeedComment(GpoSide.Machine, "Pol_Class_Machine", Stored);
        byte[] before = sandbox.ReadCommentFile(GpoSide.Machine);
        using GpeditRun run = GpeditRun.Open(name, sandbox);
        run.GoTo(Root, Computer, Admin, Oracle, "Basics");

        using (GpeditDialog? dialog = GpeditDialog.Open(run, ClassMachine))
        {
            checks.Record("opens", dialog is not null, "the policy with the comment opens.");
            if (dialog is null)
            {
                checks.AssertAllPassed();
                return;
            }

            Thread.Sleep(500);
            checks.Record("isClean", !dialog.IsEnabled(GpeditDialog.Apply) && dialog.Read("Dirty") == "0", $"Apply enabled={dialog.IsEnabled(GpeditDialog.Apply)}, dirty={dialog.Read("Dirty")}; the box holds '{Escape(dialog.TextOf(GpeditDialog.Comment))}'.");

            _ = dialog.Select(GpeditDialog.Disabled);
            _ = dialog.Invoke(GpeditDialog.Apply);
            bool saved = ShellRun.WaitUntil(() => GpeditSandbox.HasDisabledFlagRecord(sandbox.ReadRecords(GpoSide.Machine), "MachineFlag"), TimeSpan.FromSeconds(8));
            checks.Record("stateOnly.saved", saved, Describe(sandbox, GpoSide.Machine));
            checks.Record("stateOnly.commentFileKept", before.SequenceEqual(sandbox.ReadCommentFile(GpoSide.Machine)), $"the comment file has {sandbox.ReadCommentFile(GpoSide.Machine).Length} bytes, before {before.Length}.");

            TypeAtEnd(dialog, GpeditDialog.Comment, "x");
            _ = dialog.Invoke(GpeditDialog.Apply);
            checks.Record("edit.keepsText", ShellRun.WaitUntil(() => StoredComment(sandbox) == Stored + "x", TimeSpan.FromSeconds(8)), $"stored comment='{Escape(StoredComment(sandbox))}'.");

            // Another program changes the comment while only the state is edited here.
            sandbox.SeedComment(GpoSide.Machine, "Pol_Class_Machine", "changed outside");
            _ = dialog.Select(GpeditDialog.Enabled);
            _ = dialog.Invoke(GpeditDialog.Apply);
            bool applied = ShellRun.WaitUntil(() => !dialog.IsEnabled(GpeditDialog.Apply), TimeSpan.FromSeconds(8));
            checks.Record("outside.commentKept", applied && StoredComment(sandbox) == "changed outside", $"applied={applied}, stored comment='{Escape(StoredComment(sandbox))}'.");
            checks.Record("outside.shown", ShellRun.WaitUntil(() => dialog.TextOf(GpeditDialog.Comment) == "changed outside", TimeSpan.FromSeconds(3)) && !dialog.IsEnabled(GpeditDialog.Apply), $"the box holds '{Escape(dialog.TextOf(GpeditDialog.Comment))}', Apply enabled={dialog.IsEnabled(GpeditDialog.Apply)}.");
            Close(dialog);
        }

        run.Measure("storedComment", StoredComment(sandbox));
        run.WriteArtifacts("gpedit-dialog-commentlinebreaks.png");
        checks.AssertAllPassed();
    }

    [TestMethod]
    [TestCategory("Gpedit")]
    [TestCategory("E2EOnly")]
    public void Gpedit_Dialog_CommentCharacter()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var checks = new GpeditChecks("dialog", "commentcharacter");
        using GpeditRun run = Start("gpedit-dialog-commentcharacter", out GpeditSandbox sandbox);
        run.GoTo(Root, Computer, Admin, Oracle, "Basics");

        using (GpeditDialog? dialog = GpeditDialog.Open(run, ClassMachine))
        {
            checks.Record("opens", dialog is not null, "the policy opens.");
            if (dialog is null)
            {
                checks.AssertAllPassed();
                return;
            }

            const string Bad = "bad\u0001text";
            SortedDictionary<string, string> before = sandbox.PolicyFileHashes();
            _ = dialog.SetComment(Bad);
            checks.Record("boxTakesIt", dialog.TextOf(GpeditDialog.Comment) == Bad, $"the box holds '{Escape(dialog.TextOf(GpeditDialog.Comment))}'.");
            _ = dialog.Select(GpeditDialog.Disabled);
            _ = dialog.Invoke(GpeditDialog.Apply);
            (string Caption, string Text)? message = dialog.WaitMessage(4);
            string expected = GpeditOptionsTests.ResourceText("Dialog", "DialogCommentCharacterText");
            checks.Record("message", message?.Text == expected && expected.Contains("comment", StringComparison.OrdinalIgnoreCase), $"message={message?.Caption}|{message?.Text}; expected '{expected}'.");
            if (message is not null)
            {
                _ = dialog.DismissMessage();
            }

            checks.Record("focus", ShellRun.WaitUntil(() => dialog.FocusedId() == GpeditDialog.Comment, TimeSpan.FromSeconds(3)), $"focus='{dialog.FocusedId()}'.");
            checks.Record("nothingWritten", before.SequenceEqual(sandbox.PolicyFileHashes()), "every policy file is as it was.");
            checks.Record("keptPending", dialog.Read("Dirty") == "1" && dialog.IsSelected(GpeditDialog.Disabled) && dialog.TextOf(GpeditDialog.Comment) == Bad, $"dirty={dialog.Read("Dirty")}, Disabled selected={dialog.IsSelected(GpeditDialog.Disabled)}.");

            _ = dialog.SetComment("good text");
            _ = dialog.Invoke(GpeditDialog.Apply);
            checks.Record(
                "savesWhenFixed",
                ShellRun.WaitUntil(() => StoredComment(sandbox) == "good text", TimeSpan.FromSeconds(8)) && GpeditSandbox.HasDisabledFlagRecord(sandbox.ReadRecords(GpoSide.Machine), "MachineFlag"),
                $"stored comment='{Escape(StoredComment(sandbox))}'. " + Describe(sandbox, GpoSide.Machine));
            Close(dialog);
        }

        run.WriteArtifacts("gpedit-dialog-commentcharacter.png");
        checks.AssertAllPassed();
    }

    [TestMethod]
    [TestCategory("Gpedit")]
    [TestCategory("E2EOnly")]
    public void Gpedit_Dialog_AltKeepsLabels()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var checks = new GpeditChecks("dialog", "altlabels");
        const string name = "gpedit-dialog-altlabels";
        GpeditSandbox sandbox = GpeditSandbox.Create(name);
        sandbox.DialogEnabled = true;
        sandbox.ReadOnly = true;
        sandbox.SeedStandard();
        using GpeditRun run = GpeditRun.Open(name, sandbox);
        run.GoTo(Root, Computer, Admin, Oracle, "Basics");

        using GpeditDialog? dialog = GpeditDialog.Open(run, ClassMachine);
        checks.Record("opens", dialog is not null, "the read-only dialog with its notice opens.");
        if (dialog is null)
        {
            checks.AssertAllPassed();
            return;
        }

        string title = dialog.TextOf(GpeditDialog.Title);
        _ = dialog.Invoke(GpeditDialog.Next);
        checks.Record("titleChanged", ShellRun.WaitUntil(() => dialog.TextOf(GpeditDialog.Title) != title, TimeSpan.FromSeconds(5)), $"title '{title}' became '{dialog.TextOf(GpeditDialog.Title)}'.");
        string folder = Path.Combine(GuiGate.Config.ArtifactsDir, "visual", GpeditRun.Area);
        bool kept = AltKeyLabelCheck.Run("gpedit.dialog.altlabels", ClassicDialogTestsBridge.WindowOf(dialog.Root!), dialog.Hwnd, folder);
        checks.Record("kept", kept, "every label looks the same after one press of Alt; the pictures are in " + folder + ".");
        Close(dialog);
        checks.AssertAllPassed();
    }

    // ---- support -----------------------------------------------------------------------------------

    private static GpeditRun Start(string name, out GpeditSandbox sandbox)
    {
        sandbox = GpeditSandbox.Create(name);
        sandbox.DialogEnabled = true;
        sandbox.SeedStandard();
        return GpeditRun.Open(name, sandbox);
    }

    private static void Close(GpeditDialog dialog)
    {
        dialog.Press(VirtualKeyShort.ESCAPE);
        _ = dialog.WaitClosed();
    }

    private static void PressBackspace(GpeditDialog dialog, int count)
    {
        for (int i = 0; i < count; i++)
        {
            dialog.Press(VirtualKeyShort.BACK);
        }
    }

    private static void TypeAtEnd(GpeditDialog dialog, string id, string text)
    {
        _ = dialog.FocusControl(id);
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.END);
        Thread.Sleep(100);
        Keyboard.Type(text);
        Thread.Sleep(300);
    }

    private static string StateOf(GpeditRun run, string rowName) =>
        run.Rows().FirstOrDefault(r => r.Name == rowName)?.Cells.ElementAtOrDefault(1) ?? string.Empty;

    private static string StoredComment(GpeditSandbox sandbox) =>
        sandbox.Store.Open().Machine.Comments?.GetComment(GpeditSandbox.Namespace, "Pol_Class_Machine") ?? string.Empty;

    private static byte[] Dword(uint value) => BitConverter.GetBytes(value);

    private static byte[] Text(string text) => Encoding.Unicode.GetBytes(text + '\0');

    private static bool HasRecord(GpeditSandbox sandbox, GpoSide side, string key, string name, uint type, byte[] data) =>
        sandbox.ReadRecords(side).Any(r => r.Is(key, name, type, data));

    private static bool WaitForRecord(GpeditSandbox sandbox, GpoSide side, string key, string name, uint type, byte[] data) =>
        ShellRun.WaitUntil(() => HasRecord(sandbox, side, key, name, type, data), TimeSpan.FromSeconds(8));

    /// <summary>The records of a side as text, for the notes of a check.</summary>
    private static string Describe(GpeditSandbox sandbox, GpoSide side) =>
        side + " records: " + string.Join(", ", sandbox.ReadRecords(side).Select(r => $"{r.Name}={(r.Type == RegDword ? BitConverter.ToUInt32(r.Data).ToString(CultureInfo.InvariantCulture) : "'" + Escape(Encoding.Unicode.GetString(r.Data)) + "'")}"));

    private static string Escape(string text) =>
        string.Concat(text.Select(c => char.IsControl(c) || c is '\u2028' or '\u2029' ? $"\\x{(int)c:X2}" : c.ToString()));
}
