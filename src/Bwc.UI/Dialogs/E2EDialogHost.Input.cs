#if BWC_E2E
using Bwc.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Bwc.UI.Dialogs;

/// <summary>
/// The host dialogs for buttons, access keys, Escape, labels, line breaks, long messages and owners
/// (docs/failure-modes/classic-dialog.md). They are apart from the 0.2.0 controls so each file stays readable.
/// </summary>
internal static partial class E2EDialogHost
{
    private static ClassicDialog? CreateInputScenario(string scenario) => scenario switch
    {
        "press" => new PressDialog(),
        "notice-button" => new NoticeButtonDialog(),
        "runtime-labels" => new RuntimeLabelsDialog(),
        "wizard-default" => new WizardDefaultDialog(),
        "columns" => new ColumnsDialog(),
        "accept-throws" => new AcceptThrowsDialog(),
        "owner-held" => new OwnerHeldDialog(),
        "save-dialog" => new SaveDialogHost(),
        "long-message" => new LongMessageBox(),
        "grid-lines" => new GridDialog(["Value name", "Value"], [["name\r\none", "1"], ["beta", "two\nlines\r\nand three"]]),
        _ => null,
    };

    /// <summary>Buttons that count their Click event next to the command, and a button that is off.</summary>
    private sealed class PressDialog : HostDialog
    {
        private readonly Dictionary<string, object?> _clicks = [];

        internal PressDialog()
            : base(new ClassicDialogDefinition(
                "E2E Press",
                "E2E host",
                200,
                70,
                [
                    Edit("PressEdit", 7, 7, 186, 12),
                    Button(100, "PressRun", "&Run", 7, 27),
                    Button(101, "PressOff", "O&ff", 65, 27) with { Disabled = true },
                    .. OkCancel(88, 49),
                ]))
        {
            foreach (string id in new[] { "PressRun", "PressOff" })
            {
                _clicks[id] = 0;
                RequireControl<Button>(id).Click += (_, _) => _clicks[id] = (int)_clicks[id]! + 1;
            }
        }

        protected override void Describe(Dictionary<string, object?> report) => report["clicks"] = _clicks;
    }

    /// <summary>OK and a button of the dialog's own with id 3, as the About box of the Hub has.</summary>
    private sealed class NoticeButtonDialog : HostDialog
    {
        internal NoticeButtonDialog()
            : base(new ClassicDialogDefinition(
                "E2E Notices",
                "E2E host",
                180,
                50,
                [
                    Label("NoticeLabel", "About text", 7, 7, 120, 8),
                    Button(1, "DialogPrimary", "OK", 68, 29, isDefault: true),
                    Button(3, "NoticeButton", "&Notices", 123, 29),
                ]))
        {
        }

        protected override void Describe(Dictionary<string, object?> report)
        {
        }
    }

    /// <summary>Labels that get their text after they were created, read again while Alt is down and after it is up.</summary>
    private sealed class RuntimeLabelsDialog : HostDialog
    {
        private readonly string[] _ids = ["LabelDirect", "LabelSet", "LabelKeyed"];
        private string[] _altDown = [];
        private string[] _altUp = [];

        internal RuntimeLabelsDialog()
            : base(new ClassicDialogDefinition(
                "E2E Labels",
                "E2E host",
                200,
                80,
                [
                    Label("LabelDirect", string.Empty, 7, 7, 120, 8),
                    Label("LabelSet", "Status", 7, 19, 120, 8),
                    Label("LabelKeyed", "&Name:", 7, 31, 120, 8),
                    Edit("LabelEdit", 7, 41, 186, 12),
                    .. OkCancel(88, 59),
                ]))
        {
            RequireControl<TextBlock>("LabelDirect").Text = "REG_BINARY";
            SetStaticText(RequireControl<TextBlock>("LabelSet"), "Running");
            SetStaticText(RequireControl<TextBlock>("LabelKeyed"), "Fish & Chips");

            // The dialog added its own key handlers first, so the labels are already drawn again when these run.
            Content.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) => ReadLabels(e, ref _altDown)), handledEventsToo: true);
            Content.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, e) => ReadLabels(e, ref _altUp)), handledEventsToo: true);
        }

        protected override void Describe(Dictionary<string, object?> report)
        {
            report["altDown"] = _altDown;
            report["altUp"] = _altUp;
        }

        private void ReadLabels(KeyRoutedEventArgs e, ref string[] target)
        {
            if (e.Key == VirtualKey.Menu)
            {
                target = _ids.Select(id => RequireControl<TextBlock>(id).Text).ToArray();
            }
        }
    }

    /// <summary>The last page of a wizard: Next is the default of the template and is hidden, Finish is shown.</summary>
    private sealed class WizardDefaultDialog : HostDialog
    {
        internal WizardDefaultDialog()
            : base(new ClassicDialogDefinition(
                "E2E Wizard",
                "E2E host",
                200,
                60,
                [
                    Edit("WizardEdit", 7, 7, 186, 12),
                    Button(110, "WizardNext", "Next", 33, 39, isDefault: true),
                    Button(111, "WizardFinish", "Finish", 88, 39),
                    Button(2, "DialogSecondary", "Cancel", 143, 39),
                ]))
        {
            RequireControl<Button>("WizardNext").Visibility = Visibility.Collapsed;
            SetDefaultButton("WizardFinish");
        }

        protected override void Describe(Dictionary<string, object?> report)
        {
        }
    }

    /// <summary>A column list with two rows and room below them. It counts each double click that reaches the list.</summary>
    private sealed class ColumnsDialog : HostDialog
    {
        private int _activated;
        private int _doubleTaps;

        internal ColumnsDialog()
            : base(new ClassicDialogDefinition(
                "E2E Columns",
                "E2E host",
                200,
                130,
                [
                    new(ClassicControlKind.ColumnList, 1600, "ColumnRows", "Columns", 7, 7, 186, 95)
                    {
                        TabStop = true,
                        Columns = ["Name", "Value"],
                    },
                    .. OkCancel(88, 109),
                ]))
        {
            ClassicColumnList list = RequireControl<ClassicColumnList>("ColumnRows");
            list.SetRows([["Physical address", "1"], ["two", "2"]]);
            list.RowActivated += (_, _) => _activated++;
            list.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler((_, _) => _doubleTaps++), handledEventsToo: true);
        }

        protected override void Describe(Dictionary<string, object?> report)
        {
            report["activated"] = _activated;
            report["doubleTaps"] = _doubleTaps;
        }
    }

    /// <summary>OK throws while the text is "bad".</summary>
    private sealed class AcceptThrowsDialog : HostDialog
    {
        internal AcceptThrowsDialog()
            : base(new ClassicDialogDefinition(
                "E2E Accept",
                "E2E host",
                180,
                50,
                [Edit("AcceptEdit", 7, 7, 166, 12), .. OkCancel(68, 29)]))
        {
            RequireControl<TextBox>("AcceptEdit").Text = "bad";
        }

        protected override bool TryAccept() => RequireControl<TextBox>("AcceptEdit").Text != "bad"
            ? true
            : throw new InvalidOperationException("E2E accept failure.");

        protected override void Describe(Dictionary<string, object?> report)
        {
        }
    }

    /// <summary>Opens a second dialog that has the same owner as this one.</summary>
    private sealed class OwnerHeldDialog : HostDialog
    {
        internal OwnerHeldDialog()
            : base(new ClassicDialogDefinition(
                "E2E First",
                "E2E host",
                180,
                50,
                [Button(120, "OpenSecond", "&Second", 7, 7), .. OkCancel(68, 29)]))
        {
        }

        protected override void OnCommand(int id, string automationId)
        {
            if (id == 120)
            {
                new SecondDialog().ShowAsync(OwnerWindowHandle).Forget("E2E second dialog");
                return;
            }

            base.OnCommand(id, automationId);
        }

        protected override void Describe(Dictionary<string, object?> report)
        {
        }
    }

    /// <summary>The second dialog of <see cref="OwnerHeldDialog"/>. It writes no report.</summary>
    private sealed class SecondDialog : ClassicDialog
    {
        internal SecondDialog()
            : base(new ClassicDialogDefinition(
                "E2E Second",
                "E2E host",
                140,
                40,
                [Button(1, "SecondOk", "OK", 45, 13, isDefault: true)]))
        {
        }
    }

    /// <summary>Opens the Export List save dialog and reports the working directory before and after it.</summary>
    private sealed class SaveDialogHost : HostDialog
    {
        private string _before = string.Empty;
        private string _after = string.Empty;
        private string _path = string.Empty;

        internal SaveDialogHost()
            : base(new ClassicDialogDefinition(
                "E2E Save",
                "E2E host",
                180,
                50,
                [Button(130, "OpenSave", "&Save", 7, 7), .. OkCancel(68, 29)]))
        {
        }

        protected override void OnCommand(int id, string automationId)
        {
            if (id != 130)
            {
                base.OnCommand(id, automationId);
                return;
            }

            _before = Environment.CurrentDirectory;
            _path = CommonFileDialogs.ShowExportListSave(DialogWindowHandle, "e2e-list")?.FilePath ?? string.Empty;
            _after = Environment.CurrentDirectory;
        }

        protected override void Describe(Dictionary<string, object?> report)
        {
            report["before"] = _before;
            report["after"] = _after;
            report["path"] = _path;
        }
    }

    /// <summary>A message with more lines than any screen shows.</summary>
    private sealed class LongMessageBox : ClassicMessageBox
    {
        internal LongMessageBox()
            : base(
                "E2E Long Message",
                string.Join(Environment.NewLine, Enumerable.Range(1, 200).Select(line => "Line " + line + " of the message")),
                ClassicMessageIcon.Warning,
                ClassicMessageButtons.OkCancel)
        {
            Closed += (_, _) => WriteReport(new Dictionary<string, object?>
            {
                ["scenario"] = _scenario,
                ["state"] = "closed",
                ["accepted"] = Accepted,
                ["result"] = Result.ToString(),
            });
        }
    }
}
#endif
