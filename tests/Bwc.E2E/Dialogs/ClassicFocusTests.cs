using System.Text.Json;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Dialogs;

/// <summary>
/// Tab order, access keys and the column list of a classic dialog (docs/failure-modes/classic-dialog.md, sections
/// 3.12 to 3.14). The "focus-collapsed" host is an E2E-only dialog with a collapsed check box, an access key on each
/// check box, and a column list at the end of the tab order.
/// </summary>
[TestClass]
public sealed class ClassicFocusTests
{
    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("Accessibility")]
    [TestCategory("E2EOnly")]
    public void ClassicFocus_TabSkipsCollapsedControlAndReachesColumnList()
    {
        int start = E2EResults.CheckCount;
        using ClassicDialogHostTestSupport host = ClassicDialogHostTestSupport.Start("focus-collapsed");

        AutomationElement? edit = host.Driver.WaitForElement("FocusEdit", TimeSpan.FromSeconds(3));
        edit?.Focus();
        bool onEdit = ControlTestSupport.WaitUntil(() => FocusIs(host, "FocusEdit"), TimeSpan.FromSeconds(2));
        E2EResults.Record("classic-dialog.focus.start-on-edit", onEdit, $"focused '{ClassicDialogTests.FocusedId(host.Automation)}' before Tab.");

        Keyboard.Type(VirtualKeyShort.TAB);
        bool visible = ControlTestSupport.WaitUntil(() => FocusIs(host, "FocusVisible"), TimeSpan.FromSeconds(2));
        E2EResults.Record("classic-dialog.focus.tab-to-visible", visible, $"Tab from the edit focused '{ClassicDialogTests.FocusedId(host.Automation)}'.");

        // "FocusHidden" is collapsed and comes second in the template order. Tab must pass over it to "FocusGamma".
        Keyboard.Type(VirtualKeyShort.TAB);
        bool skipped = ControlTestSupport.WaitUntil(() => FocusIs(host, "FocusGamma"), TimeSpan.FromSeconds(2));
        E2EResults.Record(
            "classic-dialog.focus.tab-skips-collapsed",
            skipped,
            $"Tab after the visible check box focused '{ClassicDialogTests.FocusedId(host.Automation)}', expected 'FocusGamma'.");

        Keyboard.Type(VirtualKeyShort.TAB);
        bool columns = ControlTestSupport.WaitUntil(() => FocusIs(host, "FocusColumns"), TimeSpan.FromSeconds(2));
        E2EResults.Record(
            "classic-dialog.focus.tab-reaches-column-list",
            columns,
            $"Tab from the check box focused '{ClassicDialogTests.FocusedId(host.Automation)}', expected the column list 'FocusColumns'.");

        Keyboard.Type(VirtualKeyShort.ESCAPE);
        E2EResults.Record("classic-dialog.focus.tab-escape-closes", host.Driver.WaitForNoDialog(), "Escape closed the focus dialog.");
        ClassicDialogHostTestSupport.Finish(start, "classic dialog tab order");
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("Accessibility")]
    [TestCategory("E2EOnly")]
    public void ClassicFocus_CollapsedAccessKeyAndAltGrAreInert()
    {
        int start = E2EResults.CheckCount;
        using ClassicDialogHostTestSupport host = ClassicDialogHostTestSupport.Start("focus-collapsed");

        AutomationElement? edit = host.Driver.WaitForElement("FocusEdit", TimeSpan.FromSeconds(3));
        edit?.Focus();
        _ = ControlTestSupport.WaitUntil(() => FocusIs(host, "FocusEdit"), TimeSpan.FromSeconds(2));

        // Alt+H is the access key of the collapsed "&Hidden" check box. It must do nothing.
        Keyboard.TypeSimultaneously(VirtualKeyShort.ALT, VirtualKeyShort.KEY_H);
        Thread.Sleep(400);

        // AltGr is reported as Ctrl and Alt together, so Ctrl+Alt+G must not act as the access key "&Gamma".
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.KEY_G);
        Thread.Sleep(400);
        ToggleState? afterAltGr = ToggleStateOf(host, "FocusGamma");
        E2EResults.Record(
            "classic-dialog.focus.altgr-access-key-ignored",
            afterAltGr == ToggleState.Off,
            $"After Ctrl+Alt+G the Gamma check box is {afterAltGr}, expected Off.");

        // A plain Alt+G still takes the access key of the visible check box.
        Keyboard.TypeSimultaneously(VirtualKeyShort.ALT, VirtualKeyShort.KEY_G);
        bool toggled = ControlTestSupport.WaitUntil(() => ToggleStateOf(host, "FocusGamma") == ToggleState.On, TimeSpan.FromSeconds(3));
        E2EResults.Record(
            "classic-dialog.focus.alt-access-key-works",
            toggled,
            $"After Alt+G the Gamma check box is {ToggleStateOf(host, "FocusGamma")}, expected On.");

        Keyboard.Type(VirtualKeyShort.ESCAPE);
        E2EResults.Record("classic-dialog.focus.access-escape-closes", host.Driver.WaitForNoDialog(), "Escape closed the focus dialog.");
        JsonElement report = host.Report();
        bool hiddenChecked = report.GetProperty("hiddenChecked").GetBoolean();
        int[] commands = report.GetProperty("commands").EnumerateArray().Select(command => command.GetInt32()).ToArray();
        E2EResults.Record(
            "classic-dialog.focus.collapsed-access-key-inert",
            !hiddenChecked && commands.SequenceEqual([2]),
            $"hiddenChecked={hiddenChecked}, commands=[{string.Join(",", commands)}]; the collapsed box must stay unchecked and " +
                "only Cancel (2) may run.");

        ClassicDialogHostTestSupport.Finish(start, "classic dialog access keys");
    }

    private static bool FocusIs(ClassicDialogHostTestSupport host, string automationId) =>
        ClassicDialogTests.FocusedId(host.Automation) == automationId;

    private static ToggleState? ToggleStateOf(ClassicDialogHostTestSupport host, string automationId)
    {
        try
        {
            return host.FindElement(automationId)?.Patterns.Toggle.PatternOrDefault?.ToggleState.Value;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
