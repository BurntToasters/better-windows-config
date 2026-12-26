#if BWC_E2E
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Bwc.Core;
using Bwc.UI.Tree;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.UI.Dialogs;

/// <summary>
/// E2E flavor only. Opens one test dialog over the main window of a head process, so the E2E tests can drive the 0.2.0
/// classic dialog additions (resizable frame, literal text, spin box, editable grid) before the policy dialog exists. It
/// starts only when <c>BWC_E2E_DIALOG_HOST</c> names a scenario, which only the tests set, and writes a JSON report to
/// the file named by <c>BWC_E2E_DIALOG_HOST_REPORT</c> when the dialog closes or fails
/// (docs/failure-modes/classic-dialog.md, section 14.20). Nothing here is compiled into the ship flavor.
/// </summary>
internal static partial class E2EDialogHost
{
    internal const string ScenarioVariable = "BWC_E2E_DIALOG_HOST";
    internal const string ReportVariable = "BWC_E2E_DIALOG_HOST_REPORT";

    private static DispatcherQueueTimer? _timer;
    private static string _scenario = string.Empty;

    /// <summary>Runs when Bwc.UI loads. On the UI thread of a head it waits for the main window and opens the dialog.</summary>
    // CA2255 asks libraries not to use module initializers. This is the E2E-only entry point (the heads are not edited
    // for it), and nothing here exists in the ship flavor.
#pragma warning disable CA2255
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Initialize()
    {
        string? scenario = Environment.GetEnvironmentVariable(ScenarioVariable);
        if (string.IsNullOrWhiteSpace(scenario))
        {
            return;
        }

        _scenario = scenario;
        try
        {
            DispatcherQueue? queue = DispatcherQueue.GetForCurrentThread();
            if (queue is null)
            {
                WriteFailure("startup-failed", "Bwc.UI loaded on a thread with no DispatcherQueue.");
                return;
            }

            _timer = queue.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(250);
            _timer.IsRepeating = true;
            _timer.Tick += OnTick;
            _timer.Start();
        }
        catch (Exception ex)
        {
            WriteFailure("startup-failed", ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static void OnTick(DispatcherQueueTimer timer, object args)
    {
        nint owner;
        using (Process self = Process.GetCurrentProcess())
        {
            owner = self.MainWindowHandle;
        }

        if (owner == 0)
        {
            return;
        }

        timer.Stop();
        timer.Tick -= OnTick;
        try
        {
            ClassicDialog dialog = Create(_scenario);
            dialog.ShowAsync(owner).Forget("E2E host dialog");
        }
        catch (Exception ex)
        {
            WriteFailure("constructor-failed", ex.GetType().Name + ": " + ex.Message, ex.GetType().Name);
        }
    }

    private static ClassicDialog Create(string scenario) => scenario switch
    {
        "fixed" => new FixedDialog(),
        "resize" => new ResizableDialog(),
        "literal" => new LiteralDialog(),
        "duplicate" => new DuplicateDialog(),
        "spinner" => new SpinnerDialog(),
        "unsigned-spinner" => new UnsignedSpinnerDialog(),
        "grid2" => new GridDialog(["Value name", "Value"], [["alpha", "1"], ["beta", "2"]]),
        "grid1" => new GridDialog(["Value"], []),
        "kinds" => new ControlKindsDialog(),
        "focus-collapsed" => new FocusDialog(),
        "sheet" => new SheetDialog(CreateSheetDefinition()),
        "sheet-apply-disables" => new SheetDialog(CreateSheetDefinition(), disablesOnApply: true),
        "sheet-apply-throws" => new SheetDialog(CreateSheetDefinition(), throwsOnApply: true),
        "sheet-duplicate-id" => new SheetDialog(CreateSheetDefinition(duplicatePageAutomationId: true)),
        "sheet-mnemonic-collision" => new SheetDialog(CreateSheetDefinition(frameMnemonicCollision: true)),
        "sheet-slow" => new SheetDialog(CreateSheetDefinition(), applyDelayMs: 1000),
        "sheet-slow-refuses" => new SheetDialog(CreateSheetDefinition(), applyDelayMs: 1000, refusesApply: true),
        _ => CreateInputScenario(scenario) ??
            throw new ArgumentException("Unknown dialog host scenario '" + scenario + "'."),
    };

    private static void WriteFailure(string state, string message, string? exceptionType = null) =>
        WriteReport(new Dictionary<string, object?>
        {
            ["scenario"] = _scenario,
            ["state"] = state,
            ["error"] = message,
            ["exception"] = exceptionType,
        });

    private static void WriteReport(Dictionary<string, object?> values)
    {
        string? path = Environment.GetEnvironmentVariable(ReportVariable);
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            WriteValue(writer, values);
        }

        File.WriteAllText(path, Encoding.UTF8.GetString(stream.ToArray()));
    }

    private static void WriteValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case string text:
                writer.WriteStringValue(text);
                break;
            case bool flag:
                writer.WriteBooleanValue(flag);
                break;
            case int number:
                writer.WriteNumberValue(number);
                break;
            case long number:
                writer.WriteNumberValue(number);
                break;
            case double number:
                writer.WriteNumberValue(number);
                break;
            case Dictionary<string, object?> map:
                writer.WriteStartObject();
                foreach (KeyValuePair<string, object?> pair in map)
                {
                    writer.WritePropertyName(pair.Key);
                    WriteValue(writer, pair.Value);
                }

                writer.WriteEndObject();
                break;
            case System.Collections.IEnumerable list:
                writer.WriteStartArray();
                foreach (object? item in list)
                {
                    WriteValue(writer, item);
                }

                writer.WriteEndArray();
                break;
            default:
                writer.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
        }
    }

    private static ClassicControlDefinition Label(string id, string text, int x, int y, int cx, int cy, bool literal = false) =>
        new(ClassicControlKind.Label, 65535, id, text, x, y, cx, cy) { LiteralText = literal };

    private static ClassicControlDefinition Edit(string id, int x, int y, int cx, int cy, bool multiline = false) =>
        new(ClassicControlKind.Edit, 1000, id, id, x, y, cx, cy) { TabStop = true, Multiline = multiline };

    private static ClassicControlDefinition Button(int id, string automationId, string text, int x, int y, bool isDefault = false, bool literal = false) =>
        new(ClassicControlKind.Button, id, automationId, text, x, y, 50, 14) { TabStop = true, IsDefault = isDefault, LiteralText = literal };

    private static ClassicControlDefinition[] OkCancel(int x, int y) =>
    [
        Button(1, "DialogPrimary", "OK", x, y, isDefault: true),
        Button(2, "DialogSecondary", "Cancel", x + 55, y),
    ];

    private static ClassicPropertySheetDefinition CreateSheetDefinition(
        bool duplicatePageAutomationId = false,
        bool frameMnemonicCollision = false)
    {
        string cancelText = frameMnemonicCollision ? "&Cancel" : "Cancel";
        ClassicDialogDefinition frame = new(
            "E2E Property Sheet",
            "E2E host",
            260,
            175,
            [
                Button(1, "SheetOk", "OK", 95, 151, isDefault: true),
                Button(2, "SheetCancel", cancelText, 150, 151),
                new(ClassicControlKind.Button, ClassicPropertySheet.ApplyButtonId, "SheetApply", "Apply", 205, 151, 50, 14)
                {
                    TabStop = true,
                    Disabled = true,
                },
            ]);

        ClassicDialogDefinition firstPage = CreateSheetPage("PageOne", "&Value:", "&Alpha", "&Beta");
        ClassicDialogDefinition secondPage = CreateSheetPage(
            "PageTwo",
            frameMnemonicCollision ? "&Color:" : "&Volume:",
            "&Gamma",
            "&Delta",
            duplicatePageAutomationId ? "PageOneEdit" : null);

        return new ClassicPropertySheetDefinition(
            frame,
            [
                new("First", firstPage, 7, 25),
                new("Second", secondPage, 7, 25),
            ]);
    }

    private static ClassicDialogDefinition CreateSheetPage(
        string prefix,
        string label,
        string radioA,
        string radioB,
        string? editAutomationId = null) =>
        new(
            prefix,
            "E2E host page",
            246,
            112,
            [
                Label(prefix + "Label", label, 7, 7, 45, 8),
                Edit(editAutomationId ?? prefix + "Edit", 55, 5, 170, 13),
                new(ClassicControlKind.RadioButton, 1400, prefix + "RadioA", radioA, 7, 27, 75, 10)
                {
                    TabStop = true,
                    Checked = true,
                },
                new(ClassicControlKind.RadioButton, 1401, prefix + "RadioB", radioB, 7, 43, 75, 10)
                {
                    TabStop = true,
                },
            ]);

    /// <summary>The dialog base of the host: Enter and Escape through the template, a report when it closes.</summary>
    private abstract class HostDialog : ClassicDialog
    {
        private readonly List<int> _commands = [];

        protected HostDialog(ClassicDialogDefinition template)
            : base(template)
        {
            Closed += OnHostClosed;
        }

        protected override void OnCommand(int id, string automationId)
        {
            _commands.Add(id);
            base.OnCommand(id, automationId);
        }

        /// <summary>Adds the values of the dialog's controls to the report.</summary>
        protected abstract void Describe(Dictionary<string, object?> report);

        private void OnHostClosed(object sender, WindowEventArgs args)
        {
            var report = new Dictionary<string, object?>
            {
                ["scenario"] = _scenario,
                ["state"] = "closed",
                ["accepted"] = Accepted,
                ["commands"] = _commands.ToArray(),
            };
            try
            {
                Describe(report);
            }
            catch (Exception ex)
            {
                report["describeError"] = ex.GetType().Name + ": " + ex.Message;
            }

            WriteReport(report);
        }
    }

    /// <summary>A dialog with no flag set: the frame must stay fixed.</summary>
    private sealed class FixedDialog : HostDialog
    {
        internal FixedDialog()
            : base(new ClassicDialogDefinition(
                "E2E Fixed",
                "E2E host",
                180,
                70,
                [Label("HostLabel", "&Name:", 7, 9, 40, 8), Edit("HostEdit", 50, 7, 120, 12), .. OkCancel(65, 49)]))
        {
        }

        protected override void Describe(Dictionary<string, object?> report) => report["text"] = RequireControl<TextBox>("HostEdit").Text;
    }

    /// <summary>A resizable dialog whose buttons stay at the bottom right and whose text box fills the rest.</summary>
    private sealed class ResizableDialog : HostDialog
    {
        private const int MarginDlu = 7;
        private const int ButtonWidthDlu = 50;
        private const int ButtonHeightDlu = 14;
        private const int GapDlu = 5;

        private readonly TextBox _edit;
        private readonly Button _ok;
        private readonly Button _cancel;

        internal ResizableDialog()
            : base(new ClassicDialogDefinition(
                "E2E Resizable",
                "E2E host",
                200,
                90,
                [Edit("HostEdit", MarginDlu, MarginDlu, 186, 56, multiline: true), .. OkCancel(88, 69)])
            {
                Resizable = true,
                MinWidthDlu = 160,
                MinHeightDlu = 70,
            })
        {
            _edit = RequireControl<TextBox>("HostEdit");
            _ok = RequireControl<Button>("DialogPrimary");
            _cancel = RequireControl<Button>("DialogSecondary");
        }

        protected override void OnClientResized(double widthDip, double heightDip)
        {
            double margin = DluX(MarginDlu);
            double marginY = DluY(MarginDlu);
            double buttonWidth = DluX(ButtonWidthDlu);
            double buttonHeight = DluY(ButtonHeightDlu);
            double top = heightDip - marginY - buttonHeight;

            Canvas.SetLeft(_cancel, widthDip - margin - buttonWidth);
            Canvas.SetTop(_cancel, top);
            Canvas.SetLeft(_ok, widthDip - margin - buttonWidth - DluX(GapDlu) - buttonWidth);
            Canvas.SetTop(_ok, top);
            _edit.Width = Math.Max(1, widthDip - 2 * margin);
            _edit.Height = Math.Max(1, top - DluY(GapDlu) - marginY);
        }

        protected override void Describe(Dictionary<string, object?> report) => report["text"] = _edit.Text;
    }

    /// <summary>Literal and non-literal text side by side. The would-be access keys of the literal controls collide.</summary>
    private sealed class LiteralDialog : HostDialog
    {
        internal LiteralDialog()
            : base(new ClassicDialogDefinition(
                "E2E Literal",
                "E2E host",
                210,
                120,
                [
                    Label("LiteralLabel", "Fish && Chips &", 7, 7, 120, 8, literal: true),
                    Label("MnemonicLabel", "&Name:", 7, 21, 40, 8),
                    Edit("NameBox", 50, 19, 100, 12),
                    Button(100, "LiteralButton", "A&B", 7, 36, literal: true),
                    new(ClassicControlKind.CheckBox, 101, "LiteralCheckA", "R&D", 7, 55, 80, 10) { TabStop = true, LiteralText = true },
                    new(ClassicControlKind.CheckBox, 102, "LiteralCheckB", "Q&D", 90, 55, 80, 10) { TabStop = true, LiteralText = true },
                    new(ClassicControlKind.CheckBox, 103, "MnemonicCheck", "&Dup", 7, 70, 80, 10) { TabStop = true },
                    .. OkCancel(100, 99),
                ]))
        {
        }

        protected override void Describe(Dictionary<string, object?> report)
        {
            report["mnemonicChecked"] = RequireControl<CheckBox>("MnemonicCheck").IsChecked == true;
            report["literalCheckAChecked"] = RequireControl<CheckBox>("LiteralCheckA").IsChecked == true;
            report["name"] = RequireControl<TextBox>("NameBox").Text;
        }
    }

    /// <summary>Two non-literal controls with one access key. Building it must throw.</summary>
    private sealed class DuplicateDialog : HostDialog
    {
        internal DuplicateDialog()
            : base(new ClassicDialogDefinition(
                "E2E Duplicate",
                "E2E host",
                180,
                60,
                [Button(100, "AlphaButton", "&Alpha", 7, 7), Button(101, "AppleButton", "&Apple", 65, 7), .. OkCancel(65, 40)]))
        {
        }

        protected override void Describe(Dictionary<string, object?> report)
        {
        }
    }

    /// <summary>Two spin boxes and an edit, to read the keys, the range and the tab order.</summary>
    private sealed class SpinnerDialog : HostDialog
    {
        internal SpinnerDialog()
            : base(new ClassicDialogDefinition(
                "E2E Spinner",
                "E2E host",
                200,
                90,
                [
                    Label("MainLabel", "&Amount:", 7, 9, 55, 8),
                    new(ClassicControlKind.Spinner, 1100, "SpinMain", "Amount", 65, 7, 60, 12) { TabStop = true, Minimum = 0, Maximum = 100, Step = 5 },
                    Label("BigLabel", "&Big:", 7, 27, 55, 8),
                    new(ClassicControlKind.Spinner, 1101, "SpinBig", "Big", 65, 25, 80, 12) { TabStop = true, Minimum = 0, Maximum = uint.MaxValue, Step = 1 },
                    Label("OtherLabel", "&Other:", 7, 45, 55, 8),
                    Edit("OtherEdit", 65, 43, 80, 12),
                    .. OkCancel(88, 69),
                ]))
        {
            RequireControl<ClassicSpinBox>("SpinMain").Value = 10;
            RequireControl<ClassicSpinBox>("SpinBig").Value = 4294967290;
        }

        protected override void Describe(Dictionary<string, object?> report)
        {
            foreach (string id in new[] { "SpinMain", "SpinBig" })
            {
                ClassicSpinBox spin = RequireControl<ClassicSpinBox>(id);
                bool valid = spin.TryGetValue(out long value);
                report[id] = new Dictionary<string, object?>
                {
                    ["text"] = spin.Text,
                    ["valid"] = valid,
                    ["value"] = value,
                    ["lastValid"] = spin.Value,
                };
            }
        }
    }

    /// <summary>Unsigned ranges beyond long.MaxValue, including a full-width step.</summary>
    private sealed class UnsignedSpinnerDialog : HostDialog
    {
        internal UnsignedSpinnerDialog()
            : base(new ClassicDialogDefinition(
                "E2E Unsigned Spinner",
                "E2E host",
                230,
                108,
                [
                    Label("UnsignedMainLabel", "&Unsigned:", 7, 9, 55, 8),
                    new(ClassicControlKind.Spinner, 1100, "UnsignedMain", "Unsigned", 65, 7, 150, 12)
                    {
                        TabStop = true,
                        UnsignedMinimum = 0,
                        UnsignedMaximum = ulong.MaxValue,
                        UnsignedStep = 1,
                    },
                    Label("UnsignedBoundedLabel", "&Bounded:", 7, 27, 55, 8),
                    new(ClassicControlKind.Spinner, 1101, "UnsignedBounded", "Bounded", 65, 25, 150, 12)
                    {
                        TabStop = true,
                        UnsignedMinimum = (ulong)long.MaxValue + 1,
                        UnsignedMaximum = ulong.MaxValue,
                        UnsignedStep = 1,
                    },
                    Label("UnsignedLargeStepLabel", "&Large step:", 7, 45, 55, 8),
                    new(ClassicControlKind.Spinner, 1102, "UnsignedLargeStep", "Large step", 65, 43, 150, 12)
                    {
                        TabStop = true,
                        UnsignedMinimum = 1,
                        UnsignedMaximum = ulong.MaxValue,
                        UnsignedStep = ulong.MaxValue,
                    },
                    .. OkCancel(118, 87),
                ]))
        {
            RequireControl<ClassicSpinBox>("UnsignedMain").Text = "9223372036854775808";
            RequireControl<ClassicSpinBox>("UnsignedBounded").Text = "9223372036854775808";
            RequireControl<ClassicSpinBox>("UnsignedLargeStep").Text = "1";
        }

        protected override void Describe(Dictionary<string, object?> report)
        {
            foreach (string id in new[] { "UnsignedMain", "UnsignedBounded", "UnsignedLargeStep" })
            {
                ClassicSpinBox spin = RequireControl<ClassicSpinBox>(id);
                report[id] = new Dictionary<string, object?> { ["text"] = spin.Text };
            }
        }
    }

    /// <summary>The editable grid with one or two columns.</summary>
    private sealed class GridDialog : HostDialog
    {
        internal GridDialog(string[] columns, string[][] rows)
            : base(new ClassicDialogDefinition(
                columns.Length == 1 ? "E2E Grid One" : "E2E Grid Two",
                "E2E host",
                200,
                120,
                [
                    new(ClassicControlKind.EditableGrid, 1200, "GridMain", "Values", 7, 7, 186, 80) { TabStop = true, Columns = columns },
                    .. OkCancel(88, 99),
                ]))
        {
            RequireControl<ClassicEditableGrid>("GridMain").SetRows(rows.Select(row => (IReadOnlyList<string>)row).ToArray());
        }

        protected override void Describe(Dictionary<string, object?> report)
        {
            ClassicEditableGrid grid = RequireControl<ClassicEditableGrid>("GridMain");
            report["columns"] = grid.ColumnCount;
            report["rowCount"] = grid.RowCount;
            report["rows"] = grid.Rows;
        }
    }

    /// <summary>The four new classic control kinds and their automation names and values.</summary>
    private sealed class ControlKindsDialog : HostDialog
    {
        internal ControlKindsDialog()
            : base(new ClassicDialogDefinition(
                "E2E Control Kinds",
                "E2E host",
                240,
                160,
                [
                    new(ClassicControlKind.PasswordEdit, 1300, "KindsPassword", "Password", 7, 7, 130, 14) { TabStop = true },
                    new(ClassicControlKind.Tree, 1301, "KindsTree", "Computer tree", 7, 27, 150, 80) { TabStop = true },
                    new(ClassicControlKind.ProgressBar, 1302, "KindsProgress", "Transfer progress", 7, 111, 150, 12)
                    {
                        ProgressMinimum = 0,
                        ProgressMaximum = 100,
                        ProgressValue = 37.5,
                    },
                    new(ClassicControlKind.Icon, 1303, "KindsIcon", "Warning", 175, 106, 32, 32)
                    {
                        IconKind = ClassicIconKind.Warning,
                    },
                    .. OkCancel(128, 137),
                ]))
        {
            RequireControl<PasswordBox>("KindsPassword").Password = "e2e-password";
            var computer = new TreeNode("Computer");
            computer.AddChild(new TreeNode("System"));
            RequireControl<DenseTree>("KindsTree").SetRoots([computer]);
        }

        protected override void Describe(Dictionary<string, object?> report)
        {
            report["passwordPresent"] = RequireControl<PasswordBox>("KindsPassword").Password.Length > 0;
            report["treeRoot"] = RequireControl<DenseTree>("KindsTree").Roots.FirstOrDefault()?.Name;
            report["progressValue"] = RequireControl<ProgressBar>("KindsProgress").Value;
            ClassicIconControl icon = RequireControl<ClassicIconControl>("KindsIcon");
            report["iconVisible"] = icon.ActualWidth > 0 && icon.ActualHeight > 0;
        }
    }

    /// <summary>A collapsed check box, access keys on the controls around it, and a column list at the end.</summary>
    private sealed class FocusDialog : HostDialog
    {
        internal FocusDialog()
            : base(new ClassicDialogDefinition(
                "E2E Focus",
                "E2E host",
                200,
                130,
                [
                    Edit("FocusEdit", 7, 7, 186, 12),
                    new(ClassicControlKind.CheckBox, 1500, "FocusVisible", "&Visible", 7, 27, 80, 10) { TabStop = true },
                    new(ClassicControlKind.CheckBox, 1501, "FocusHidden", "&Hidden", 7, 43, 80, 10) { TabStop = true },
                    new(ClassicControlKind.CheckBox, 1502, "FocusGamma", "&Gamma", 7, 59, 80, 10) { TabStop = true },
                    new(ClassicControlKind.ColumnList, 1503, "FocusColumns", "Columns", 7, 75, 186, 30)
                    {
                        TabStop = true,
                        Columns = ["Name", "Value"],
                    },
                    .. OkCancel(88, 109),
                ]))
        {
            // The template order still lists the collapsed check box. Only its visibility keeps Tab and its key away.
            RequireControl<CheckBox>("FocusHidden").Visibility = Visibility.Collapsed;
        }

        protected override void Describe(Dictionary<string, object?> report) =>
            report["hiddenChecked"] = RequireControl<CheckBox>("FocusHidden").IsChecked == true;
    }

    /// <summary>The shared property sheet surface, with reports for its frame and page hooks.</summary>
    private sealed class SheetDialog : ClassicPropertySheet
    {
        private readonly List<int> _appliedPages = [];
        private int _cancelCount;
        private int _okCount;
        private readonly bool _disablesOnApply;
        private readonly bool _throwsOnApply;
        private readonly int _applyDelayMs;
        private readonly bool _refusesApply;

        internal SheetDialog(
            ClassicPropertySheetDefinition definition,
            bool disablesOnApply = false,
            bool throwsOnApply = false,
            int applyDelayMs = 0,
            bool refusesApply = false)
            : base(definition)
        {
            _disablesOnApply = disablesOnApply;
            _throwsOnApply = throwsOnApply;
            _applyDelayMs = applyDelayMs;
            _refusesApply = refusesApply;
            RequireControl<TextBox>("PageOneEdit").TextChanged += (_, _) => SetPageDirty(0);
            RequireControl<TextBox>("PageTwoEdit").TextChanged += (_, _) => SetPageDirty(1);
            Closed += OnSheetClosed;
        }

        protected override async Task<bool> OnApplyPageAsync(int pageIndex)
        {
            if (_applyDelayMs > 0)
            {
                // A real page writes on another thread, so the sheet is held for a while.
                await Task.Delay(_applyDelayMs);
            }

            return await base.OnApplyPageAsync(pageIndex) && !_refusesApply;
        }

        protected override bool OnApplyPage(int pageIndex)
        {
            if (_throwsOnApply && pageIndex == 1)
            {
                // The second page fails to apply. The sheet must select that page and show the message.
                throw new InvalidOperationException("E2E apply failure on the second page.");
            }

            _appliedPages.Add(pageIndex);
            if (_disablesOnApply)
            {
                // The apply turns one radio button off, and the sheet must keep it off when the pages are released.
                SetControlEnabled("PageOneRadioB", false);
            }

            return true;
        }

        protected override bool OnOk()
        {
            _okCount++;
            return true;
        }

        protected override bool OnCancel()
        {
            _cancelCount++;
            return true;
        }

        private void OnSheetClosed(object sender, WindowEventArgs args)
        {
            WriteReport(new Dictionary<string, object?>
            {
                ["scenario"] = _scenario,
                ["state"] = "closed",
                ["accepted"] = Accepted,
                ["activePage"] = ActivePageIndex,
                ["cancelCount"] = _cancelCount,
                ["okCount"] = _okCount,
                ["appliedPages"] = _appliedPages.ToArray(),
            });
        }
    }
}
#endif
