using System.Text.Json;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Dialogs;

[TestClass]
public sealed class ClassicPropertySheetTests
{
    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("Accessibility")]
    [TestCategory("E2EOnly")]
    public void ClassicPropertySheet_TabsKeyboardMnemonicsAndPageScopes()
    {
        int start = E2EResults.CheckCount;
        using ClassicDialogHostTestSupport host = ClassicDialogHostTestSupport.Start("sheet");

        AutomationElement? strip = host.Driver.WaitForElement("ClassicDialogTabs", TimeSpan.FromSeconds(3));
        AutomationElement[] items = strip?.FindAllDescendants(cf => cf.ByControlType(ControlType.TabItem)) ?? [];
        string[] names = items.Select(item => item.Name ?? string.Empty).ToArray();
        E2EResults.Record("classic-dialog.sheet.tab-peers", strip?.ControlType == ControlType.Tab && names.SequenceEqual(["First", "Second"]),
            $"strip type={strip?.ControlType}, tab names=[{string.Join("|", names)}].");
        E2EResults.Record("classic-dialog.sheet.tab-patterns", items.Length == 2 && items.All(item => item.Patterns.SelectionItem.IsSupported && item.Patterns.Invoke.IsSupported) && strip?.Patterns.Selection.IsSupported == true,
            "The Tab exposes Selection and each TabItem exposes SelectionItem and Invoke.");

        AutomationElement? apply = host.Driver.WaitForElement("SheetApply", TimeSpan.FromSeconds(2));
        E2EResults.Record("classic-dialog.sheet.apply-starts-disabled", apply is { IsEnabled: false }, $"Apply enabled={apply?.IsEnabled}.");
        E2EResults.Record("classic-dialog.sheet.first-page-visible", host.FindElement("PageOneEdit") is not null && host.FindElement("PageTwoEdit") is null,
            "Only the first page edit is present in UI Automation before switching tabs.");
        RecordUniqueIds(host, "first");

        Keyboard.TypeSimultaneously(VirtualKeyShort.ALT, VirtualKeyShort.KEY_V);
        bool firstMnemonic = ControlTestSupport.WaitUntil(
            () => ClassicDialogTests.FocusedId(host.Automation) == "PageOneEdit",
            TimeSpan.FromSeconds(2));
        E2EResults.Record("classic-dialog.sheet.first-page-mnemonic", firstMnemonic,
            $"Alt+V focused '{ClassicDialogTests.FocusedId(host.Automation)}'.");

        AutomationElement? secondTab = host.Driver.WaitForElement("ClassicDialogTab_1", TimeSpan.FromSeconds(2));
        secondTab?.Patterns.SelectionItem.Pattern.Select();
        bool secondActive = ControlTestSupport.WaitUntil(
            () => host.FindElement("PageTwoEdit") is not null && host.FindElement("PageOneEdit") is null,
            TimeSpan.FromSeconds(3));
        E2EResults.Record("classic-dialog.sheet.second-page-collapses-first", secondActive,
            $"PageOneEdit present={host.FindElement("PageOneEdit") is not null}, PageTwoEdit present={host.FindElement("PageTwoEdit") is not null}.");
        bool secondFocusRestored = ControlTestSupport.WaitUntil(
            () => ClassicDialogTests.FocusedId(host.Automation) == "PageTwoEdit",
            TimeSpan.FromSeconds(2));
        E2EResults.Record("classic-dialog.sheet.second-page-focus", secondFocusRestored,
            $"focused id='{ClassicDialogTests.FocusedId(host.Automation)}'.");
        RecordUniqueIds(host, "second");

        AutomationElement? secondRadio = host.Driver.WaitForElement("PageTwoRadioB", TimeSpan.FromSeconds(2));
        secondRadio?.Patterns.SelectionItem.Pattern.Select();
        E2EResults.Record("classic-dialog.sheet.radio-group-second", IsSelected(host, "PageTwoRadioB") && !IsSelected(host, "PageTwoRadioA"),
            $"second page A/B selected={IsSelected(host, "PageTwoRadioA")}/{IsSelected(host, "PageTwoRadioB")}.");

        Keyboard.TypeSimultaneously(VirtualKeyShort.ALT, VirtualKeyShort.KEY_V);
        bool secondMnemonic = ControlTestSupport.WaitUntil(
            () => ClassicDialogTests.FocusedId(host.Automation) == "PageTwoEdit",
            TimeSpan.FromSeconds(2));
        E2EResults.Record("classic-dialog.sheet.second-page-mnemonic", secondMnemonic,
            $"Alt+V focused '{ClassicDialogTests.FocusedId(host.Automation)}'.");

        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.TAB);
        bool firstViaCtrlTab = WaitForPage(host, "PageOneEdit", "PageTwoEdit");
        E2EResults.Record("classic-dialog.sheet.ctrl-tab", firstViaCtrlTab,
            $"Ctrl+Tab focused '{ClassicDialogTests.FocusedId(host.Automation)}'.");
        E2EResults.Record("classic-dialog.sheet.radio-group-first", IsSelected(host, "PageOneRadioA"),
            $"first page radio remains selected after changing the second page group={IsSelected(host, "PageOneRadioA")}.");

        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.PRIOR);
        bool secondViaPageUp = WaitForPage(host, "PageTwoEdit", "PageOneEdit");
        E2EResults.Record("classic-dialog.sheet.ctrl-pageup", secondViaPageUp,
            $"Ctrl+PageUp focused '{ClassicDialogTests.FocusedId(host.Automation)}'.");
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.NEXT);
        bool firstViaPageDown = WaitForPage(host, "PageOneEdit", "PageTwoEdit");
        E2EResults.Record("classic-dialog.sheet.ctrl-pagedown", firstViaPageDown,
            $"Ctrl+PageDown focused '{ClassicDialogTests.FocusedId(host.Automation)}'.");

        Keyboard.Type(VirtualKeyShort.ESCAPE);
        E2EResults.Record("classic-dialog.sheet.escape-closes", host.Driver.WaitForNoDialog(), "Escape closed the property sheet.");
        JsonElement report = host.Report();
        E2EResults.Record("classic-dialog.sheet.cancel-report", report.GetProperty("cancelCount").GetInt32() == 1 && !report.GetProperty("accepted").GetBoolean(),
            $"cancelCount={report.GetProperty("cancelCount").GetInt32()}, accepted={report.GetProperty("accepted").GetBoolean()}.");

        ClassicDialogHostTestSupport.Finish(start, "classic property sheet tabs and scopes");
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("Accessibility")]
    [TestCategory("E2EOnly")]
    public void ClassicPropertySheet_ApplyDirtyPagesAndRunFrameHooks()
    {
        int start = E2EResults.CheckCount;
        using (ClassicDialogHostTestSupport host = ClassicDialogHostTestSupport.Start("sheet"))
        {
            AutomationElement? apply = host.Driver.WaitForElement("SheetApply", TimeSpan.FromSeconds(2));
            bool entered = host.Driver.SetText("PageOneEdit", "changed");
            host.Driver.WaitForElement("ClassicDialogTab_1", TimeSpan.FromSeconds(2))?
                .Patterns.SelectionItem.Pattern.Select();
            bool secondPageEntered = host.Driver.SetText("PageTwoEdit", "also changed");
            bool enabled = ControlTestSupport.WaitUntil(
                () => host.FindElement("SheetApply")?.IsEnabled == true,
                TimeSpan.FromSeconds(2));
            E2EResults.Record("classic-dialog.sheet.dirty-enables-apply", entered && secondPageEntered && enabled,
                $"page text entered={entered}/{secondPageEntered}; Apply enabled={host.FindElement("SheetApply")?.IsEnabled}.");

            bool invoked = host.Driver.Invoke("SheetApply");
            bool disabledAgain = ControlTestSupport.WaitUntil(
                () => host.FindElement("SheetApply")?.IsEnabled == false,
                TimeSpan.FromSeconds(2));
            E2EResults.Record("classic-dialog.sheet.apply-clears-dirty", invoked && disabledAgain,
                $"Apply invoked={invoked}; enabled after apply={host.FindElement("SheetApply")?.IsEnabled}.");

            host.Driver.WaitForElement("ClassicDialogTab_0", TimeSpan.FromSeconds(2))?
                .Patterns.SelectionItem.Pattern.Select();
            _ = host.Driver.SetText("PageOneEdit", "accepted");
            bool okEnabled = ControlTestSupport.WaitUntil(
                () => host.FindElement("SheetApply")?.IsEnabled == true,
                TimeSpan.FromSeconds(2));
            E2EResults.Record("classic-dialog.sheet.dirty-again", okEnabled, $"Apply enabled again={host.FindElement("SheetApply")?.IsEnabled}.");
            bool okInvoked = host.Driver.Invoke("SheetOk");
            E2EResults.Record("classic-dialog.sheet.ok-closes", okInvoked && host.Driver.WaitForNoDialog(), "OK invoked and closed the sheet.");

            JsonElement report = host.Report();
            int[] appliedPages = report.GetProperty("appliedPages").EnumerateArray().Select(page => page.GetInt32()).ToArray();
            E2EResults.Record("classic-dialog.sheet.apply-hook", appliedPages.SequenceEqual([0, 1, 0]),
                $"applied page indexes=[{string.Join(",", appliedPages)}], expected [0,1,0].");
            E2EResults.Record("classic-dialog.sheet.ok-hook", report.GetProperty("okCount").GetInt32() == 1 && report.GetProperty("accepted").GetBoolean(),
                $"okCount={report.GetProperty("okCount").GetInt32()}, accepted={report.GetProperty("accepted").GetBoolean()}.");
        }

        using (ClassicDialogHostTestSupport host = ClassicDialogHostTestSupport.Start("sheet"))
        {
            bool invoked = host.Driver.Invoke("SheetCancel");
            E2EResults.Record("classic-dialog.sheet.cancel-button-closes", invoked && host.Driver.WaitForNoDialog(), "Cancel invoked and closed the sheet.");
            JsonElement report = host.Report();
            E2EResults.Record("classic-dialog.sheet.cancel-hook", report.GetProperty("cancelCount").GetInt32() == 1 && !report.GetProperty("accepted").GetBoolean(),
                $"cancelCount={report.GetProperty("cancelCount").GetInt32()}, accepted={report.GetProperty("accepted").GetBoolean()}.");
        }

        ClassicDialogHostTestSupport.Finish(start, "classic property sheet frame hooks");
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("Accessibility")]
    [TestCategory("E2EOnly")]
    public void ClassicPropertySheet_ApplyKeepsControlStateItSet()
    {
        int start = E2EResults.CheckCount;
        using ClassicDialogHostTestSupport host = ClassicDialogHostTestSupport.Start("sheet-apply-disables");
        bool entered = host.Driver.SetText("PageOneEdit", "changed");
        bool enabled = ControlTestSupport.WaitUntil(
            () => host.FindElement("SheetApply")?.IsEnabled == true,
            TimeSpan.FromSeconds(2));
        bool invoked = host.Driver.Invoke("SheetApply");
        bool applied = ControlTestSupport.WaitUntil(
            () => host.FindElement("SheetApply")?.IsEnabled == false,
            TimeSpan.FromSeconds(2));

        // The apply disabled PageOneRadioB while the pages were held. That state must survive the release, and the
        // radio button the apply did not touch must be enabled again.
        bool radioBStaysDisabled = ControlTestSupport.WaitUntil(
            () => host.FindElement("PageOneRadioB")?.IsEnabled == false,
            TimeSpan.FromSeconds(2));
        bool radioAEnabled = host.FindElement("PageOneRadioA")?.IsEnabled == true;
        E2EResults.Record(
            "classic-dialog.sheet.apply-keeps-disabled",
            entered && enabled && invoked && applied && radioBStaysDisabled && radioAEnabled,
            $"page text entered={entered}, Apply enabled before={enabled}, Apply invoked={invoked}, " +
                $"Apply cleared={applied}, PageOneRadioB still disabled={radioBStaysDisabled}, " +
                $"PageOneRadioA enabled={radioAEnabled}.");

        bool cancelled = host.Driver.Invoke("SheetCancel");
        E2EResults.Record(
            "classic-dialog.sheet.apply-keeps-disabled.close",
            cancelled && host.Driver.WaitForNoDialog(),
            "Cancel invoked and closed the sheet.");

        ClassicDialogHostTestSupport.Finish(start, "classic property sheet apply holds");
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("Accessibility")]
    [TestCategory("E2EOnly")]
    public void ClassicPropertySheet_RejectsDuplicateIdsAndFrameMnemonicCollisions()
    {
        int start = E2EResults.CheckCount;
        foreach ((string scenario, string detail) in new[]
        {
            ("sheet-duplicate-id", "Duplicate automation id"),
            ("sheet-mnemonic-collision", "mnemonic"),
        })
        {
            using ClassicDialogHostTestSupport host = ClassicDialogHostTestSupport.Start(scenario, expectDialog: false);
            JsonElement report = host.Report();
            string error = report.GetProperty("error").GetString() ?? string.Empty;
            E2EResults.Record(
                $"classic-dialog.{scenario}.rejected-before-show",
                report.GetProperty("state").GetString() == "constructor-failed" &&
                    report.GetProperty("exception").GetString() == nameof(InvalidOperationException) &&
                    error.Contains(detail, StringComparison.OrdinalIgnoreCase),
                $"state={report.GetProperty("state").GetString()}, exception={report.GetProperty("exception").GetString()}, error='{error}'.");

            int? exitBeforeClose = host.Session.ExitCodeIfExited;
            bool hostWindowLive = Win32.IsWindow(host.Session.MainHwnd);
            E2EResults.Record(
                $"classic-dialog.{scenario}.host-alive",
                exitBeforeClose is null && hostWindowLive,
                $"Host process still running after the constructor failure: exit={exitBeforeClose}, window={hostWindowLive}.");
            host.Session.Close();
            int? exitAfterClose = host.Session.ExitCodeIfExited;
            E2EResults.Record(
                $"classic-dialog.{scenario}.clean-exit",
                exitAfterClose == 0,
                $"Host exited cleanly after Session.Close: exit={exitAfterClose}, expected 0 (a forced kill fails).");
        }

        ClassicDialogHostTestSupport.Finish(start, "invalid classic property sheets");
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("Accessibility")]
    [TestCategory("E2EOnly")]
    public void ClassicPropertySheet_ApplyFailureShowsErrorAndSelectsPage()
    {
        int start = E2EResults.CheckCount;
        using ClassicDialogHostTestSupport host = ClassicDialogHostTestSupport.Start("sheet-apply-throws");
        host.Driver.WaitForElement("ClassicDialogTab_1", TimeSpan.FromSeconds(2))?.Patterns.SelectionItem.Pattern.Select();
        bool entered = host.Driver.SetText("PageTwoEdit", "changed");

        // Only the second page is dirty, and its apply throws. The sheet is switched back to the first page first,
        // so the failing page has to be selected by the failure.
        host.Driver.WaitForElement("ClassicDialogTab_0", TimeSpan.FromSeconds(2))?.Patterns.SelectionItem.Pattern.Select();
        bool applyEnabled = ControlTestSupport.WaitUntil(
            () => host.FindElement("SheetApply")?.IsEnabled == true,
            TimeSpan.FromSeconds(2));
        bool invoked = host.Driver.Invoke("SheetApply");
        bool errorShown = ControlTestSupport.WaitUntil(
            () => host.Driver.TextOf("DialogErrorText").Contains("E2E apply failure", StringComparison.Ordinal),
            TimeSpan.FromSeconds(5));
        E2EResults.Record(
            "classic-dialog.sheet.apply-throw-shows-error",
            entered && applyEnabled && invoked && errorShown,
            $"page text entered={entered}, Apply enabled={applyEnabled}, Apply invoked={invoked}, " +
                $"error text='{host.Driver.TextOf("DialogErrorText")}'.");

        bool pageSelected = ControlTestSupport.WaitUntil(() => IsSelected(host, "ClassicDialogTab_1"), TimeSpan.FromSeconds(2));
        bool pageShown = host.FindElement("PageTwoEdit") is not null && host.FindElement("PageOneEdit") is null;
        E2EResults.Record(
            "classic-dialog.sheet.apply-throw-selects-page",
            pageSelected && pageShown,
            $"Tab 1 selected={IsSelected(host, "ClassicDialogTab_1")}, PageTwoEdit present={host.FindElement("PageTwoEdit") is not null}.");

        bool dismissed = host.Driver.DismissErrorBox();
        E2EResults.Record("classic-dialog.sheet.apply-throw-message-dismissed", dismissed, "Enter closed the error message box.");

        bool cancelled = host.Driver.Invoke("SheetCancel");
        E2EResults.Record(
            "classic-dialog.sheet.apply-throw-cancel",
            cancelled && host.Driver.WaitForNoDialog(),
            "Cancel invoked and closed the sheet after the failed apply.");
        JsonElement report = host.Report();
        int activePage = report.GetProperty("activePage").GetInt32();
        E2EResults.Record(
            "classic-dialog.sheet.apply-throw-report",
            activePage == 1 && report.GetProperty("cancelCount").GetInt32() == 1 && !report.GetProperty("accepted").GetBoolean(),
            $"activePage={activePage}, cancelCount={report.GetProperty("cancelCount").GetInt32()}, " +
                $"accepted={report.GetProperty("accepted").GetBoolean()}.");

        ClassicDialogHostTestSupport.Finish(start, "classic property sheet apply failure");
    }

    private static bool WaitForPage(ClassicDialogHostTestSupport host, string focusId, string hiddenId) =>
        ControlTestSupport.WaitUntil(
            () => ClassicDialogTests.FocusedId(host.Automation) == focusId &&
                host.FindElement(focusId) is not null && host.FindElement(hiddenId) is null,
            TimeSpan.FromSeconds(3));

    private static void RecordUniqueIds(ClassicDialogHostTestSupport host, string page)
    {
        string pagePrefix = page == "first" ? "PageOne" : "PageTwo";
        string[] expectedIds =
        [
            "SheetOk",
            "SheetCancel",
            "SheetApply",
            "ClassicDialogTabs",
            "ClassicDialogTab_0",
            "ClassicDialogTab_1",
            pagePrefix + "Label",
            pagePrefix + "Edit",
            pagePrefix + "RadioA",
            pagePrefix + "RadioB",
        ];
        var expected = new HashSet<string>(expectedIds, StringComparer.Ordinal);
        string[] ids = host.Dialog!.FindAllDescendants()
            .Select(element => element.Properties.AutomationId.ValueOrDefault)
            .Where(id => id is not null && expected.Contains(id))
            .Select(id => id!)
            .ToArray();
        bool unique = expected.SetEquals(ids) && ids.Distinct(StringComparer.Ordinal).Count() == ids.Length;
        E2EResults.Record($"classic-dialog.sheet.{page}-ids-unique", unique,
            $"authored automation ids=[{string.Join("|", ids)}], expected={expected.Count} distinct ids.");
    }

    private static bool IsSelected(ClassicDialogHostTestSupport host, string automationId)
    {
        AutomationElement? element = host.FindElement(automationId);
        return element?.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true;
    }
}
