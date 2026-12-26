using System.Drawing;
using System.Drawing.Text;
using Bwc.E2E.AppServices;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using Bwc.E2E.Hub;
using Bwc.E2E.Secpol;
using Bwc.E2E.Services;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Bwc.E2E.Dialogs;

/// <summary>
/// Labels that a dialog fills after it was created must still be drawn after the Alt key
/// (docs/failure-modes/classic-dialog.md, section 6.5). The UI Automation name of such a label stays right when its drawn
/// text is gone, so these tests compare the pixels of the label before and after Alt.
/// </summary>
[TestClass]
public sealed class DialogLabelTests
{
    private const int MenuView = 514;
    private const int MenuViewDisplayBinaryData = 679;
    private static readonly TimeSpan UiTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Labels of one line. Most of them have letters that go below the line.</summary>
    private static readonly string[] FontLabels =
    [
        "ServicesGeneralServiceNameLabel",
        "ServicesGeneralDisplayNameLabel",
        "ServicesGeneralDescriptionLabel",
        "ServicesGeneralPathLabel",
        "ServicesGeneralStartParametersLabel",
    ];

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("Mutating")]
    [TestCategory("E2EOnly")]
    public void DialogLabels_BinaryViewerKeepsTheValueType()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int start = E2EResults.CheckCount;
        const string name = "LabelBinary";
        ClassicInputTests.RunInRegistryEditor(
            "dialog-labels-binary",
            sandbox => sandbox.SetValueOfKind(string.Empty, name, new byte[] { 1, 2, 3, 4 }, RegistryValueKind.Binary),
            (session, driver, _, sandbox) =>
            {
                if (ClassicDialogTests.OpenValueRow(session, sandbox, name, "labels.binary") is null)
                {
                    return;
                }

                driver.OpenMenu(MenuView, MenuViewDisplayBinaryData);
                CheckLabels("labels.binary", driver, ["ValueTypeText"]);
                driver.CloseDialogs();
            });
        ClassicDialogHostTestSupport.Finish(start, "labels of the binary viewer");
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("E2EOnly")]
    public void DialogLabels_ServiceSheetKeepsTheStatus()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int start = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create("dialog-labels", new ServicesFixture("Label Fixture") { State = "Running", Accepts = ["Stop"] });
        using (ServicesRun run = ServicesRun.Open("dialog-labels", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = run.SelectService("Label Fixture") && run.InvokeToolbar("Properties") &&
                driver.WaitForElement("ServicesGeneralServiceName", UiTimeout) is not null;
            E2EResults.Record("labels.service.open", opened, $"service properties opened={opened}.");
            if (opened)
            {
                CheckLabels("labels.service", driver, ["ServicesGeneralStatus"]);
            }

            driver.CloseDialogs();
        }

        ClassicDialogHostTestSupport.Finish(start, "labels of the service sheet");
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("E2EOnly")]
    public void ServicesDialog_AccessKeyPressesButtonsWithAClickHandler()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int start = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create("dialog-access-key", new ServicesFixture("Access Fixture"));
        using (ServicesRun run = ServicesRun.Open("dialog-access-key", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = run.SelectService("Access Fixture") && run.InvokeToolbar("Properties") &&
                driver.WaitForElement("ServicesGeneralServiceName", UiTimeout) is not null;
            driver.WaitForElement("ClassicDialogTab_2", TimeSpan.FromSeconds(3))?.Patterns.SelectionItem.Pattern.Select();
            AutomationElement? action = driver.WaitForElement("ServicesRecoveryFirstAction", TimeSpan.FromSeconds(3));
            action?.AsComboBox().Select("Restart the Computer");
            bool enabled = ControlTestSupport.WaitUntil(
                () => driver.WaitForElement("ServicesRecoveryComputerOptions", TimeSpan.FromMilliseconds(100))?.IsEnabled == true,
                TimeSpan.FromSeconds(3));
            bool foreground = driver.IsForegroundOwnedDialog();
            _ = ClassicDialogTests.SendAltLetter('R');
            bool shown = driver.WaitForElement("ServicesRecoveryComputerDelay", TimeSpan.FromSeconds(3)) is not null;
            E2EResults.Record(
                "labels.service.alt-r",
                opened && enabled && foreground && shown,
                $"properties opened={opened}, Restart Computer Options enabled={enabled}, sheet in front={foreground}, Alt+R opened its dialog={shown}.");
            driver.CloseDialogs();
        }

        ClassicDialogHostTestSupport.Finish(start, "access key of a button with a Click handler");
    }

    /// <summary>
    /// The labels must be drawn in the face the dialog is measured with (docs/failure-modes/classic-dialog.md, section 2.4):
    /// as wide, at the same height in the label, and with no letter cut. The reference is the same text drawn here in that
    /// face, without the app. BWC_E2E_TEXT_SCALE does not help here: it scales the dialog and not the text of XAML.
    /// </summary>
    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("E2EOnly")]
    public void DialogText_UsesTheTemplateFont()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int start = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create("dialog-font", new ServicesFixture("Font Fixture"));
        using (ServicesRun run = ServicesRun.Open("dialog-font", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            bool opened = run.SelectService("Font Fixture") && run.InvokeToolbar("Properties") &&
                driver.WaitForElement("ServicesGeneralServiceName", UiTimeout) is not null;
            E2EResults.Record("labels.font.open", opened, $"service properties opened={opened}.");
            if (opened)
            {
                CheckFont("labels.font", driver);
            }

            driver.CloseDialogs();
        }

        ClassicDialogHostTestSupport.Finish(start, "font of the dialog text");
    }

    /// <summary>
    /// The rows of a list box and of a column list have the face and the size of the labels too. WinUI sets a font on each
    /// row, so the font of the list alone does not reach them.
    /// </summary>
    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("E2EOnly")]
    public void DialogText_ListRowsUseTheTemplateFont()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int start = E2EResults.CheckCount;
        const string name = "FontBinary";
        ClassicInputTests.RunInRegistryEditor(
            "dialog-font-rows",
            sandbox => sandbox.SetValueOfKind(string.Empty, name, Enumerable.Range(0, 16).Select(index => (byte)index).ToArray(), RegistryValueKind.Binary),
            (session, driver, automation, sandbox) =>
            {
                if (ClassicDialogTests.OpenValueRow(session, sandbox, name, "labels.rows") is null)
                {
                    return;
                }

                driver.OpenMenu(MenuView, MenuViewDisplayBinaryData);
                AutomationElement? row = driver.WaitForElement("HexViewerList", UiTimeout)?
                    .FindFirstDescendant(cf => cf.ByControlType(ControlType.ListItem));

                // The focus frame of a row would count as ink.
                _ = ClassicDialogTests.FocusAutomationId(automation, "DialogPrimary");
                CheckRowFont("labels.rows.list-box", row, row?.Name);
                driver.CloseDialogs();
            });
        using (ClassicDialogHostTestSupport host = ClassicDialogHostTestSupport.Start("columns"))
        {
            _ = ClassicDialogTests.FocusAutomationId(host.Automation, "DialogPrimary");
            AutomationElement? cell = host.FindElement("ColumnRows")?
                .FindFirstDescendant(cf => cf.ByControlType(ControlType.ListItem))?
                .FindFirstDescendant(cf => cf.ByControlType(ControlType.Text));
            CheckRowFont("labels.rows.column-list", cell, cell?.Name);
            host.Driver.CloseDialogs();
        }

        const string account = "S-1-5-21-1-2-3-1001";
        string dataRoot = GuiGate.Config.DataRootFor("dialog-font-accounts");
        string fixture = UserRightsFixture.Create(dataRoot, "user-rights:SeNetworkLogonRight", configuredSids: [account], effectiveSids: [account]);
        using (SecpolRun run = SecpolRun.Open(fixture, dataRoot))
        {
            bool opened = run.OpenUserRightsAssignment() && run.SelectPolicyRow("Access this computer from the network") &&
                run.ClickProperties() && run.WaitForDialog("SecpolUserRightsStatus", UiTimeout);
            using var automation = new UIA3Automation();
            AutomationElement? row = opened
                ? HubUi.FindInProcess(automation, run.Session.ProcessId, "SecpolUserRightsPrincipals", UiTimeout)?
                    .FindFirstDescendant(cf => cf.ByControlType(ControlType.ListItem))
                : null;
            _ = ClassicDialogTests.FocusAutomationId(automation, "SecpolUserRightsCancel");
            CheckRowFont("labels.rows.list-items", row, row?.Name);
            _ = run.ClickDialogButton("SecpolUserRightsCancel");
        }

        // A row with several texts in it.
        string keyRoot = GuiGate.Config.DataRootFor("dialog-font-enrollment");
        SecpolPublicKeyFixture.Paths keys = SecpolPublicKeyFixture.Create(keyRoot);
        using (SecpolRun run = SecpolRun.Open(keys.RegistryPolPath, keyRoot, additionalEnvironment: keys.Environment()))
        {
            const string caption = "SecpolPublicKeyAutoEnrollmentCaption_policy-state";
            bool opened = run.OpenPublicKeyPolicies() && run.SelectPolicyRow("Certificate Services Client - Auto-Enrollment") &&
                run.ClickProperties() && run.WaitForDialog(caption, UiTimeout);
            using var automation = new UIA3Automation();
            AutomationElement? cell = opened ? HubUi.FindInProcess(automation, run.Session.ProcessId, caption, UiTimeout) : null;
            CheckRowFont("labels.rows.panel", cell, cell?.Name);
            using var driver = new EditingDriver(run.Session);
            driver.CloseDialogs();
        }

        ClassicDialogHostTestSupport.Finish(start, "font of list rows");
    }

    private static void CheckRowFont(string checkId, AutomationElement? element, string? text)
    {
        IntPtr hwnd = element is null ? IntPtr.Zero : ClassicDialogTests.DialogHandle(element);
        if (hwnd == IntPtr.Zero || string.IsNullOrEmpty(text) || !ClassicDialogTests.EnsureForeground(hwnd))
        {
            E2EResults.Record(checkId, false, $"The row was not measured, text='{text}'.");
            return;
        }

        Rectangle area = element!.BoundingRectangle;
        using Bitmap picture = WindowCapture.CaptureRegion(hwnd, area.Location, area.Width, area.Height);
        string face = TemplateFace();
        Rectangle drawn = InkOf(picture);
        Rectangle expected = InkOf(text, face, 8 * AppServicesSupport.DpiOf(hwnd) / 72.0);
        E2EResults.Record(
            checkId,
            Math.Abs(drawn.Width - expected.Width) <= 3 && Math.Abs(drawn.Height - expected.Height) <= 1,
            $"'{text}' drawn {drawn.Width}x{drawn.Height}, in {face} {expected.Width}x{expected.Height}, allowed difference 3x1.");
    }

    private static void CheckFont(string checkId, EditingDriver driver)
    {
        AutomationElement? dialog = driver.WaitForElement("DialogRoot", UiTimeout);
        IntPtr hwnd = dialog is null ? IntPtr.Zero : ClassicDialogTests.DialogHandle(dialog);
        if (hwnd == IntPtr.Zero || !ClassicDialogTests.EnsureForeground(hwnd))
        {
            E2EResults.Record(checkId + ".dialog", false, "The dialog is not in front, so its text was not measured.");
            return;
        }

        string artifacts = Path.Combine(GuiGate.Config.RepoRoot, "artifacts", "e2e", "visual", "dialogs");
        Directory.CreateDirectory(artifacts);
        _ = ClassicDialogTests.SaveScreenshot(dialog!, Path.Combine(artifacts, checkId + ".png"));
        string face = TemplateFace();
        double pixels = 8 * AppServicesSupport.DpiOf(hwnd) / 72.0;
        int drawnWidth = 0;
        int expectedWidth = 0;
        bool nothingCut = true;
        bool inPlace = true;
        var details = new List<string>();
        foreach (string id in FontLabels)
        {
            Rectangle area = driver.WaitForElement(id)?.BoundingRectangle ?? Rectangle.Empty;
            if (area.IsEmpty)
            {
                E2EResults.Record($"{checkId}.{id}", false, "The label was not found.");
                return;
            }

            // Three more rows, so that a text that is taller than its label is seen whole when it is not cut.
            using Bitmap picture = WindowCapture.CaptureRegion(hwnd, area.Location, area.Width, area.Height + 3);
            string text = driver.TextOf(id);
            Rectangle drawn = InkOf(picture);
            Rectangle expected = InkOf(text, face, pixels);
            drawnWidth += drawn.Width;
            expectedWidth += expected.Width;
            nothingCut &= drawn.Height >= expected.Height - 1;
            inPlace &= Math.Abs(drawn.Top - expected.Top) <= 1;
            details.Add($"'{text}' {drawn.Width}x{drawn.Height} from row {drawn.Top}, expected {expected.Width}x{expected.Height} from row {expected.Top}");
        }

        string all = string.Join("; ", details);
        E2EResults.Record(
            checkId + ".width",
            Math.Abs(drawnWidth - expectedWidth) <= FontLabels.Length,
            $"drawn widths together={drawnWidth} px, in {face}={expectedWidth} px, allowed difference {FontLabels.Length} px. {all}.");
        E2EResults.Record(checkId + ".height", nothingCut, $"no letter is cut={nothingCut}. {all}.");
        E2EResults.Record(checkId + ".position", inPlace, $"each text starts at the row it has in {face}, or next to it={inPlace}. {all}.");
    }

    /// <summary>The face that "MS Shell Dlg" is replaced with on this computer.</summary>
    private static string TemplateFace()
    {
        object? substitute = Registry.GetValue(
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\FontSubstitutes",
            "MS Shell Dlg",
            null);
        return substitute is string { Length: > 0 } names ? names.Split(',')[0].Trim() : "Microsoft Sans Serif";
    }

    /// <summary>The bounds of the same text drawn in a given face at the top left corner of an empty picture.</summary>
    private static Rectangle InkOf(string text, string face, double pixels)
    {
        using var picture = new Bitmap((int)(pixels * text.Length) + 40, (int)(pixels * 2) + 40);
        using (Graphics graphics = Graphics.FromImage(picture))
        using (var font = new Font(face, (float)pixels, FontStyle.Regular, GraphicsUnit.Pixel))
        {
            graphics.Clear(Color.Black);
            graphics.TextRenderingHint = TextRenderingHint.AntiAlias;
            graphics.DrawString(text, font, Brushes.White, PointF.Empty, StringFormat.GenericTypographic);
        }

        return InkOf(picture);
    }

    /// <summary>The bounds of the drawn text: the pixels with a third of the strongest difference to the background.</summary>
    private static Rectangle InkOf(Bitmap picture)
    {
        var differences = new int[picture.Width, picture.Height];
        Color background = picture.GetPixel(picture.Width - 1, 0);
        int strongest = 0;
        for (int y = 0; y < picture.Height; y++)
        {
            for (int x = 0; x < picture.Width; x++)
            {
                Color pixel = picture.GetPixel(x, y);
                differences[x, y] = Math.Abs(pixel.R - background.R) + Math.Abs(pixel.G - background.G) + Math.Abs(pixel.B - background.B);
                strongest = Math.Max(strongest, differences[x, y]);
            }
        }

        var ink = Rectangle.Empty;
        for (int y = 0; y < picture.Height; y++)
        {
            for (int x = 0; x < picture.Width; x++)
            {
                if (strongest > 0 && differences[x, y] * 3 >= strongest)
                {
                    var point = new Rectangle(x, y, 1, 1);
                    ink = ink.IsEmpty ? point : Rectangle.Union(ink, point);
                }
            }
        }

        return ink;
    }

    /// <summary>Takes a picture of each label, sends Alt with a letter no control has, and compares a second one.</summary>
    private static void CheckLabels(string checkId, EditingDriver driver, string[] automationIds)
    {
        AutomationElement? dialog = driver.WaitForElement("DialogRoot", UiTimeout);
        IntPtr hwnd = dialog is null ? IntPtr.Zero : ClassicDialogTests.DialogHandle(dialog);
        if (hwnd == IntPtr.Zero || !ClassicDialogTests.EnsureForeground(hwnd))
        {
            E2EResults.Record(checkId + ".dialog", false, "The dialog is not in front, so its labels were not compared.");
            return;
        }

        string artifacts = Path.Combine(GuiGate.Config.RepoRoot, "artifacts", "e2e", "visual", "dialogs");
        Directory.CreateDirectory(artifacts);
        int[][] before = automationIds.Select(id => Pixels(driver, hwnd, id)).ToArray();
        _ = ClassicDialogTests.SendAltLetter('Z');
        Thread.Sleep(500);
        _ = ClassicDialogTests.SaveScreenshot(dialog!, Path.Combine(artifacts, checkId + "-after-alt.png"));
        for (int index = 0; index < automationIds.Length; index++)
        {
            int[] after = Pixels(driver, hwnd, automationIds[index]);
            int inkBefore = Ink(before[index]);
            int inkAfter = Ink(after);
            E2EResults.Record(
                $"{checkId}.{automationIds[index]}",
                inkBefore > 20 && before[index].AsSpan().SequenceEqual(after),
                $"name='{driver.TextOf(automationIds[index])}', drawn pixels before Alt={inkBefore}, after Alt={inkAfter}, pictures equal={before[index].AsSpan().SequenceEqual(after)}.");
        }
    }

    private static int[] Pixels(EditingDriver driver, IntPtr hwnd, string automationId)
    {
        Rectangle area = driver.WaitForElement(automationId)?.BoundingRectangle ?? Rectangle.Empty;
        if (area.IsEmpty)
        {
            return [];
        }

        using Bitmap picture = WindowCapture.CaptureRegion(hwnd, area.Location, area.Width, area.Height);
        var pixels = new int[picture.Width * picture.Height];
        for (int y = 0; y < picture.Height; y++)
        {
            for (int x = 0; x < picture.Width; x++)
            {
                pixels[(y * picture.Width) + x] = picture.GetPixel(x, y).ToArgb();
            }
        }

        return pixels;
    }

    /// <summary>The number of pixels that differ from the most common color, which is the face behind the text.</summary>
    private static int Ink(int[] pixels) =>
        pixels.Length == 0 ? 0 : pixels.Length - pixels.GroupBy(pixel => pixel).Max(group => group.Count());
}
