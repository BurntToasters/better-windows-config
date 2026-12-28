using System.Runtime.InteropServices;
using System.Text.Json;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using Bwc.E2E.ImportExport;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;
using static Bwc.E2E.Dialogs.ClassicDialogTests;

namespace Bwc.E2E.Dialogs;

/// <summary>
/// Keys, access keys, the default button, Escape, labels, and owners of the shared classic dialogs
/// (docs/failure-modes/classic-dialog.md). Most cases run in a host dialog that exists only in the E2E flavor
/// (<c>E2EDialogHost</c>): the test sends real keys and mouse clicks and then reads the JSON report that the dialog writes
/// when it closes. The last cases use the Edit DWORD and Find dialogs of the Registry Editor.
/// </summary>
[TestClass]
public sealed class ClassicInputTests
{
    private const string PrimaryId = "DialogPrimary";
    private const string ValueInput = "ValueEditorInput";
    private const int MenuFileImport = 658;
    private const int MenuEdit = 513;
    private const int MenuEditFind = 662;
    private static readonly TimeSpan UiTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromSeconds(3);

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("E2EOnly")]
    public void ClassicInput_OnePressIsOneCommand()
    {
        int start = E2EResults.CheckCount;
        using (ClassicDialogHostTestSupport host = StartForeground("literal"))
        {
            bool focused = FocusAutomationId(host.Automation, "LiteralButton");
            PressKey(VirtualKeyShort.RETURN);
            PressKey(VirtualKeyShort.ESCAPE);
            bool closed = host.Driver.WaitForNoDialog();
            RecordCommands("input.enter-on-button", host.Report(), [100, 2], $"button focused={focused}, closed={closed}");
        }

        using (ClassicDialogHostTestSupport host = StartForeground("press"))
        {
            // One Enter on the focused button, one access key, one access key of a button that is off, then Enter in the edit.
            bool focused = FocusAutomationId(host.Automation, "PressRun");
            PressKey(VirtualKeyShort.RETURN);
            _ = SendAltLetter('R');
            Thread.Sleep(300);
            _ = SendAltLetter('F');
            Thread.Sleep(300);
            bool stillOpen = host.FindElement("PressEdit") is not null;
            bool onEdit = FocusAutomationId(host.Automation, "PressEdit");
            PressKey(VirtualKeyShort.RETURN);
            bool closed = host.Driver.WaitForNoDialog();
            JsonElement report = host.Report();
            RecordCommands(
                "input.press.commands",
                report,
                [100, 100, 1],
                $"button focused={focused}, open after the access keys={stillOpen}, edit focused={onEdit}, closed={closed}");
            JsonElement clicks = report.GetProperty("clicks");
            E2EResults.Record(
                "input.press.clicks",
                clicks.GetProperty("PressRun").GetInt32() == 2 && clicks.GetProperty("PressOff").GetInt32() == 0,
                $"Click events={clicks.GetRawText().Replace(Environment.NewLine, " ")}; expected PressRun 2 (Enter and Alt+R), " +
                    "PressOff 0 (disabled). OK closes the dialog before its Click could be counted.");
        }

        ClassicDialogHostTestSupport.Finish(start, "button presses");
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("E2EOnly")]
    public void ClassicInput_EscapeClosesADialogWithItsOwnButton()
    {
        int start = E2EResults.CheckCount;
        using (ClassicDialogHostTestSupport host = StartForeground("notice-button"))
        {
            PressKey(VirtualKeyShort.ESCAPE);
            bool closed = host.Driver.WaitForNoDialog(ShortTimeout);
            E2EResults.Record("input.notice.escape", closed, $"Escape closed a dialog with OK and a button with id 3={closed}.");
            if (closed)
            {
                RecordCommands("input.notice.escape-is-ok", host.Report(), [1], "Escape presses OK when OK is the only way out");
            }
        }

        using (ClassicDialogHostTestSupport host = StartForeground("notice-button"))
        {
            WindowOf(host.Dialog!).AsWindow().Close();
            bool closed = host.Driver.WaitForNoDialog(ShortTimeout);
            E2EResults.Record("input.notice.close-box", closed, $"The close box closed the same dialog={closed}.");
        }

        ClassicDialogHostTestSupport.Finish(start, "Escape in a dialog with its own button");
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("E2EOnly")]
    public void ClassicInput_HiddenDefaultButtonIsSkipped()
    {
        int start = E2EResults.CheckCount;
        using ClassicDialogHostTestSupport host = StartForeground("wizard-default");
        bool focused = FocusAutomationId(host.Automation, "WizardEdit");
        PressKey(VirtualKeyShort.RETURN);
        PressKey(VirtualKeyShort.ESCAPE);
        bool closed = host.Driver.WaitForNoDialog();
        RecordCommands(
            "input.wizard.enter",
            host.Report(),
            [111, 2],
            $"Next (110) is the default of the template and is hidden, Finish (111) is the default of the last page; edit focused={focused}, closed={closed}");
        ClassicDialogHostTestSupport.Finish(start, "hidden default button");
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("E2EOnly")]
    public void ClassicInput_AltKeepsLabelsSetAtRunTime()
    {
        int start = E2EResults.CheckCount;
        using ClassicDialogHostTestSupport host = StartForeground("runtime-labels");

        // Alt with a letter that no control has, so only the underline of the access keys is shown and hidden again.
        _ = SendAltLetter('Z');
        Thread.Sleep(300);
        PressKey(VirtualKeyShort.ESCAPE);
        bool closed = host.Driver.WaitForNoDialog();
        JsonElement report = host.Report();
        string[] expected = ["REG_BINARY", "Running", "Fish & Chips"];
        string[] down = Strings(report, "altDown");
        string[] up = Strings(report, "altUp");
        E2EResults.Record(
            "input.labels.alt-down",
            closed && down.SequenceEqual(expected),
            $"drawn texts while Alt is down=[{string.Join("|", down)}], expected [{string.Join("|", expected)}].");
        E2EResults.Record(
            "input.labels.alt-up",
            up.SequenceEqual(expected),
            $"drawn texts after Alt=[{string.Join("|", up)}], expected [{string.Join("|", expected)}].");
        ClassicDialogHostTestSupport.Finish(start, "labels set at run time");
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("E2EOnly")]
    public void ClassicInput_ColumnListActivatesRowsOnly()
    {
        int start = E2EResults.CheckCount;
        using ClassicDialogHostTestSupport host = StartForeground("columns");
        AutomationElement? list = host.FindElement("ColumnRows");
        AutomationElement[] rows = list?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem)) ?? [];
        E2EResults.Record("input.columns.rows", rows.Length == 2, $"rows in the list={rows.Length}.");
        if (list is not null && rows.Length == 2)
        {
            System.Drawing.Rectangle area = list.BoundingRectangle;
            System.Drawing.Rectangle first = rows[0].BoundingRectangle;
            System.Drawing.Rectangle last = rows[1].BoundingRectangle;
            var onRow = new System.Drawing.Point(first.Left + 20, first.Top + (first.Height / 2));
            var belowRows = new System.Drawing.Point(area.Left + 40, (last.Bottom + area.Bottom) / 2);

            // A click right after the window opens can get lost. With no selected row, nothing can open and the check
            // below would prove nothing. The pause is longer than the double click time, so no press joins another one.
            bool selected = false;
            for (int attempt = 0; attempt < 3 && !selected; attempt++)
            {
                Mouse.Click(onRow);
                Thread.Sleep(1200);
                selected = ControlTestSupport.IsSelected(rows[0]);
            }

            E2EResults.Record("input.columns.selected", selected, $"the first row is selected={selected}.");
            Mouse.DoubleClick(belowRows);
            Thread.Sleep(1200);
            Mouse.DoubleClick(onRow);
            Thread.Sleep(300);
        }

        PressKey(VirtualKeyShort.ESCAPE);
        bool closed = host.Driver.WaitForNoDialog();
        JsonElement report = host.Report();
        int activated = report.GetProperty("activated").GetInt32();
        int doubleTaps = report.TryGetProperty("doubleTaps", out JsonElement taps) ? taps.GetInt32() : -1;
        E2EResults.Record(
            "input.columns.activated",
            closed && activated == 1 && doubleTaps == 2,
            $"rows opened={activated}, expected 1: the double click below the rows opens nothing, the one on the row does; double clicks that reached the list={doubleTaps}, expected 2.");
        ClassicDialogHostTestSupport.Finish(start, "column list double click");
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("E2EOnly")]
    public void ClassicInput_SecondDialogKeepsTheOwnerDisabled()
    {
        int start = E2EResults.CheckCount;
        using ClassicDialogHostTestSupport host = StartForeground("owner-held");
        _ = SendAltLetter('S');
        AutomationElement? second = host.Driver.WaitForElement("SecondOk", ShortTimeout);
        bool opened = second is not null;
        bool closedSecond = opened && host.Driver.Invoke("SecondOk") &&
            ControlTestSupport.WaitUntil(() => host.FindElement("SecondOk") is null, ShortTimeout);
        bool firstOpen = host.FindElement("OpenSecond") is not null;
        bool ownerDisabled = !Win32.IsWindowEnabled(host.Session.MainHwnd);
        E2EResults.Record(
            "input.owner.held",
            opened && closedSecond && firstOpen && ownerDisabled,
            $"second dialog opened={opened} and closed={closedSecond}, first still open={firstOpen}, main window disabled={ownerDisabled}.");

        bool closedFirst = host.Driver.Invoke("DialogSecondary") && host.Driver.WaitForNoDialog();
        bool ownerEnabled = ControlTestSupport.WaitUntil(() => host.Session.IsEnabled, ShortTimeout);
        E2EResults.Record(
            "input.owner.released",
            closedFirst && ownerEnabled,
            $"first dialog closed={closedFirst}, main window enabled again={ownerEnabled}.");
        ClassicDialogHostTestSupport.Finish(start, "two dialogs with one owner");
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("E2EOnly")]
    public void ClassicInput_LongMessageKeepsItsButtons()
    {
        int start = E2EResults.CheckCount;
        using ClassicDialogHostTestSupport host = StartForeground("long-message");
        System.Drawing.Rectangle client = ClientScreenOf(host.Hwnd);
        System.Drawing.Rectangle ok = host.FindElement(PrimaryId)?.BoundingRectangle ?? System.Drawing.Rectangle.Empty;
        System.Drawing.Rectangle cancel = host.FindElement("DialogSecondary")?.BoundingRectangle ?? System.Drawing.Rectangle.Empty;
        E2EResults.Record(
            "input.long-message.buttons",
            !ok.IsEmpty && !cancel.IsEmpty && client.Contains(ok) && client.Contains(cancel),
            $"client area={client}, OK={ok}, Cancel={cancel}.");
        string artifacts = Path.Combine(GuiGate.Config.RepoRoot, "artifacts", "e2e", "visual", "dialogs");
        Directory.CreateDirectory(artifacts);
        string shot = SaveScreenshot(host.Dialog!, Path.Combine(artifacts, "long-message.png"));
        E2EResults.Record("input.long-message.shot", File.Exists(shot), $"picture={shot}.");

        // The end of the text can be read with the keyboard while a button keeps the focus.
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.END);
        double percent = -1;
        bool atEnd = ControlTestSupport.WaitUntil(() => (percent = ScrollPercent(host)) > 99, ShortTimeout);
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.HOME);
        bool atStart = ControlTestSupport.WaitUntil(() => ScrollPercent(host) is >= 0 and < 1, ShortTimeout);
        PressKey(VirtualKeyShort.NEXT);
        bool paged = ControlTestSupport.WaitUntil(() => ScrollPercent(host) is > 1 and < 99, ShortTimeout);
        E2EResults.Record(
            "input.long-message.keys",
            atEnd && atStart && paged,
            $"Ctrl+End reaches the end={atEnd} ({percent:0.0} percent), Ctrl+Home the start={atStart}, Page Down moves={paged}.");

        PressKey(VirtualKeyShort.RETURN);
        bool closed = host.Driver.WaitForNoDialog();
        JsonElement report = host.Report();
        E2EResults.Record(
            "input.long-message.result",
            closed && report.GetProperty("result").GetString() == "Ok",
            $"closed={closed}, result={report.GetProperty("result").GetString()}.");
        ClassicDialogHostTestSupport.Finish(start, "long message");
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("E2EOnly")]
    public void ClassicInput_AcceptFailureIsShown()
    {
        int start = E2EResults.CheckCount;
        using ClassicDialogHostTestSupport host = StartForeground("accept-throws");
        bool onEdit = FocusAutomationId(host.Automation, "AcceptEdit");
        PressKey(VirtualKeyShort.RETURN);
        bool shown = ControlTestSupport.WaitUntil(
            () => host.Driver.TextOf("DialogErrorText").Contains("E2E accept failure", StringComparison.Ordinal),
            TimeSpan.FromSeconds(5));
        int? exit = host.Session.ExitCodeIfExited;
        E2EResults.Record(
            "input.accept-throws.shown",
            shown && exit is null,
            $"error text='{host.Driver.TextOf("DialogErrorText")}', process exit code={exit?.ToString() ?? "running"}.");
        if (shown && exit is null)
        {
            bool dismissed = host.Driver.DismissErrorBox();
            bool stillOpen = host.FindElement("AcceptEdit") is not null;
            bool focusKept = ControlTestSupport.WaitUntil(() => FocusedId(host.Automation) == "AcceptEdit", ShortTimeout);
            E2EResults.Record(
                "input.accept-throws.focus",
                onEdit && focusKept,
                $"edit focused before Enter={onEdit}, after the message the focus is on '{FocusedId(host.Automation)}', expected AcceptEdit.");
            bool corrected = host.Driver.SetText("AcceptEdit", "good") && host.Driver.Invoke(PrimaryId) && host.Driver.WaitForNoDialog();
            E2EResults.Record(
                "input.accept-throws.corrected",
                dismissed && stillOpen && corrected && host.Report().GetProperty("accepted").GetBoolean(),
                $"message closed={dismissed}, dialog stayed open={stillOpen}, OK after the correction closed it={corrected}.");
        }

        ClassicDialogHostTestSupport.Finish(start, "failure in OK");
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("E2EOnly")]
    public void FileDialog_ExportListKeepsTheWorkingDirectory()
    {
        int start = E2EResults.CheckCount;
        string folder = Path.Combine(GuiGate.Config.DataRootFor("classic-dialog-save"), "list-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "list.txt");
        using ClassicDialogHostTestSupport host = StartForeground("save-dialog");
        using var pickers = new SystemFileDialogDriver(host.Session);
        _ = SendAltLetter('S');
        IntPtr dialog = pickers.WaitForDialog(UiTimeout);
        string notes = string.Empty;
        string acceptNotes = string.Empty;
        bool typed = dialog != IntPtr.Zero && pickers.TrySetFileName(dialog, file, out notes);
        bool accepted = typed && pickers.TryAccept(dialog, "Save", out acceptNotes) && pickers.WaitGone(dialog, UiTimeout);
        E2EResults.Record("input.save.accepted", accepted, $"save dialog found={dialog != IntPtr.Zero}, name typed={typed} ({notes}), accepted={accepted} ({acceptNotes}).");
        if (!accepted && dialog != IntPtr.Zero && Win32.IsWindow(dialog))
        {
            _ = pickers.TryCancel(dialog);
        }

        bool closed = host.Driver.Invoke("DialogSecondary") && host.Driver.WaitForNoDialog();
        JsonElement report = host.Report();
        string? before = report.GetProperty("before").GetString();
        string? after = report.GetProperty("after").GetString();
        E2EResults.Record(
            "input.save.working-directory",
            closed && before == after && string.Equals(report.GetProperty("path").GetString(), file, StringComparison.OrdinalIgnoreCase),
            $"path='{report.GetProperty("path").GetString()}', working directory before='{before}', after='{after}'.");
        ClassicDialogHostTestSupport.Finish(start, "working directory of the save dialog");
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("Mutating")]
    public void FileDialog_ImportReleasesTheFolder()
    {
        int start = E2EResults.CheckCount;
        string folder = Path.Combine(GuiGate.Config.DataRootFor("classic-dialog-import"), "import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);

        // The importer refuses this file, so the test needs no registry write.
        string file = Path.Combine(folder, "notes.reg");
        File.WriteAllText(file, "This is not a registry script.");
        RunInRegistryEditor("classic-input-import", sandbox => sandbox.SetValueOfKind(string.Empty, "Import", 1, RegistryValueKind.DWord), (session, driver, _, _) =>
        {
            using var pickers = new SystemFileDialogDriver(session);
            bool invoked = ImportExportTests.InvokeFileCommand(driver, pickers, MenuFileImport, "input.import");
            IntPtr dialog = invoked ? pickers.WaitForDialog(UiTimeout) : IntPtr.Zero;
            string notes = string.Empty;

            // The dialog goes to the folder first, as a user does, and the file is chosen there by its name.
            bool inFolder = dialog != IntPtr.Zero && pickers.TrySetFileName(dialog, folder, out notes);
            PressKey(VirtualKeyShort.RETURN);
            Thread.Sleep(1000);
            bool accepted = inFolder && Win32.IsWindow(dialog) && pickers.TrySetFileName(dialog, Path.GetFileName(file), out notes) &&
                pickers.TryAccept(dialog, "Open", out notes) && pickers.WaitGone(dialog, UiTimeout);
            bool answered = driver.WaitForElement("DialogPrimary", UiTimeout) is not null && driver.Invoke("DialogPrimary") && driver.WaitForNoDialog();
            string error = string.Empty;
            bool moved = ControlTestSupport.WaitUntil(() => TryMove(folder, folder + "-moved", out error), ShortTimeout);
            E2EResults.Record(
                "input.import.folder-released",
                accepted && answered && moved,
                $"file chosen={accepted} ({notes}), message closed={answered}, the folder of the file can be renamed while the app runs={moved} ({error}).");
        });
        ClassicDialogHostTestSupport.Finish(start, "folder of an imported file");
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("Mutating")]
    public void ClassicInput_RadioGroupFollowsTheSelection()
    {
        int start = E2EResults.CheckCount;
        const string name = "RadioDword";
        RunInRegistryEditor("classic-input-radio", sandbox => sandbox.SetValueOfKind(string.Empty, name, 16, RegistryValueKind.DWord), (session, driver, automation, sandbox) =>
        {
            AutomationElement? row = OpenValueRow(session, sandbox, name, "input.radio");
            if (row is null || !OpenEditor(session, driver, row, "input.radio.open"))
            {
                return;
            }

            bool onHex = FocusAutomationId(automation, "BaseHex");
            PressKey(VirtualKeyShort.DOWN);
            bool onDecimal = ControlTestSupport.WaitUntil(() => FocusedId(automation) == "BaseDec", ShortTimeout);
            bool decimalSelected = ControlTestSupport.IsSelected(driver.WaitForElement("BaseDec"));
            string shown = driver.TextOf(ValueInput);
            E2EResults.Record(
                "input.radio.arrow",
                onHex && onDecimal && decimalSelected && shown == "16",
                $"Hexadecimal focused={onHex}; Down moved the focus={onDecimal} (now '{FocusedId(automation)}') and the selection={decimalSelected}; value text='{shown}', expected '16'.");

            // More presses than the dialog has tab stops, so the sequence covers the whole round.
            string[] tabs = TabSequence(automation, 6).Split(',');
            E2EResults.Record(
                "input.radio.tab-stop",
                tabs.Contains("BaseDec") && !tabs.Contains("BaseHex"),
                $"tab sequence from Decimal='{string.Join(",", tabs)}'; the selected button is the only stop of the group.");
            bool backOnDecimal = FocusAutomationId(automation, "BaseDec");
            PressKey(VirtualKeyShort.UP);
            bool backToHex = ControlTestSupport.WaitUntil(() => FocusedId(automation) == "BaseHex" && driver.TextOf(ValueInput) == "10", ShortTimeout);
            E2EResults.Record("input.radio.back", backOnDecimal && backToHex, $"Up goes back to Hexadecimal={backToHex}, value text='{driver.TextOf(ValueInput)}', expected '10'.");
            PressKey(VirtualKeyShort.ESCAPE);
            E2EResults.Record("input.radio.closed", driver.WaitForNoDialog(), "Escape closed Edit DWORD.");
        });
        ClassicDialogHostTestSupport.Finish(start, "radio group");
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("Mutating")]
    public void ClassicInput_FindKeepsTheFocusedControl()
    {
        int start = E2EResults.CheckCount;
        RunInRegistryEditor("classic-input-find", sandbox => sandbox.SetString(string.Empty, "FindMarker", "text"), (session, driver, automation, sandbox) =>
        {
            driver.OpenMenu(MenuEdit, MenuEditFind);
            AutomationElement? dialog = driver.WaitForElement("DialogRoot", UiTimeout);
            E2EResults.Record("input.find.open", dialog is not null, $"Find opened={dialog is not null}.");
            if (dialog is null)
            {
                return;
            }

            IntPtr hwnd = DialogHandle(dialog);
            bool first = ControlTestSupport.WaitUntil(() => FocusedId(automation) == "FindText", ShortTimeout);
            E2EResults.Record("input.find.first-focus", first, $"focus after opening='{FocusedId(automation)}', expected FindText.");
            bool onCheckBox = FocusAutomationId(automation, "FindValues");

            // The desktop takes the foreground, as after a click on it, and the dialog gets it back.
            bool away = Win32.ForceForeground(GetShellWindow(), ShortTimeout);
            Thread.Sleep(500);
            bool back = EnsureForeground(hwnd);
            Thread.Sleep(500);
            string focus = FocusedId(automation);
            E2EResults.Record(
                "input.find.focus-kept",
                onCheckBox && away && back && focus == "FindValues",
                $"check box focused={onCheckBox}, desktop in front={away}, dialog in front again={back}, focus='{focus}', expected FindValues.");
            PressKey(VirtualKeyShort.ESCAPE);
            E2EResults.Record("input.find.closed", driver.WaitForNoDialog(), "Escape closed Find.");
        });
        ClassicDialogHostTestSupport.Finish(start, "Find focus");
    }

    /// <summary>Opens the Registry Editor at the sandbox key of this run and runs <paramref name="body"/> in it.</summary>
    internal static void RunInRegistryEditor(
        string scope,
        Action<SandboxRegistry> seed,
        Action<AppSession, EditingDriver, UIA3Automation, SandboxRegistry> body)
    {
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        config.EnsureExecutablesExist();
        var sandbox = new SandboxRegistry(config);
        try
        {
            sandbox.Cleanup();
            seed(sandbox);
            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [E2EConfig.DataRootEnvironmentVariable] = FreshDataRoot(config, scope),
                ["BWC_E2E_SANDBOX_ROOT"] = sandbox.RunRootDisplayPath,
            };
            using var session = new AppSession(config, config.RegeditExePath, environment: environment);
            using var driver = new EditingDriver(session);
            using var automation = new UIA3Automation();
            bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config);
            E2EGuards.RequireSandboxNavigation(session, sandbox, navigated, scope + ".sandbox.navigate");
            body(session, driver, automation, sandbox);
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
        }
    }

    private static bool TryMove(string folder, string target, out string error)
    {
        try
        {
            Directory.Move(folder, target);
            error = string.Empty;
            return true;
        }
        catch (IOException exception)
        {
            error = exception.Message;
            return false;
        }
    }

    private static ClassicDialogHostTestSupport StartForeground(string scenario)
    {
        ClassicDialogHostTestSupport host = ClassicDialogHostTestSupport.Start(scenario);
        if (!EnsureForeground(host.Hwnd))
        {
            host.Dispose();
            Assert.Fail($"The host dialog '{scenario}' is not the foreground window.");
        }

        return host;
    }

    private static void PressKey(VirtualKeyShort key)
    {
        Keyboard.Type(key);
        Thread.Sleep(300);
    }

    private static void RecordCommands(string checkId, JsonElement report, int[] expected, string detail)
    {
        int[] commands = report.GetProperty("commands").EnumerateArray().Select(command => command.GetInt32()).ToArray();
        E2EResults.Record(
            checkId,
            commands.SequenceEqual(expected),
            $"commands=[{string.Join(",", commands)}], expected [{string.Join(",", expected)}]; {detail}.");
    }

    private static string[] Strings(JsonElement report, string property) =>
        report.GetProperty(property).EnumerateArray().Select(text => text.GetString() ?? string.Empty).ToArray();

    /// <summary>How far the message text is scrolled down in percent, or -1 when it has no scroll area.</summary>
    private static double ScrollPercent(ClassicDialogHostTestSupport host)
    {
        try
        {
            AutomationElement? scroll = host.FindElement("DialogTextScroll");
            return scroll?.Patterns.Scroll.PatternOrDefault?.VerticalScrollPercent.ValueOrDefault ?? -1;
        }
        catch (Exception)
        {
            return -1;
        }
    }

    private static System.Drawing.Rectangle ClientScreenOf(IntPtr hwnd)
    {
        var origin = new System.Drawing.Point(0, 0);
        return GetClientRect(hwnd, out Win32.NativeRect client) && ClientToScreen(hwnd, ref origin)
            ? new System.Drawing.Rectangle(origin.X, origin.Y, client.Right, client.Bottom)
            : System.Drawing.Rectangle.Empty;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hWnd, out Win32.NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr hWnd, ref System.Drawing.Point point);
}
