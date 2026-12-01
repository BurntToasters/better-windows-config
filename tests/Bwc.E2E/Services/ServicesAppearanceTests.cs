using System.Drawing;
using Bwc.E2E.Controls;
using Bwc.E2E.Dialogs;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Services;

/// <summary>Captures every local Services Properties page under isolated theme and text-scale overrides.</summary>
[TestClass]
public sealed class ServicesAppearanceTests
{
    private static readonly AppearanceVariant[] Variants =
    [
        new("light", "Light", null, false),
        new("dark", "Dark", null, true),
        new("light-scale-150", "Light", "1.5", false),
    ];

    private static readonly AppearancePage[] Pages =
    [
        new("general", "General", "ServicesGeneralServiceNameLabel"),
        new("log-on", "Log On", "ServicesLogOnAsLabel"),
        new("recovery", "Recovery", "ServicesRecoveryHelp"),
        new("dependencies", "Dependencies", "ServicesDependenciesOverview"),
    ];

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesProperties_AppearanceKeepsAllPagesReadableAndInFrame()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;

        foreach (AppearanceVariant variant in Variants)
        {
            CaptureVariant(variant);
        }

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(
            0,
            failures.Count,
            $"Services Properties appearance checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private static void CaptureVariant(AppearanceVariant variant)
    {
        string scope = "services-appearance-" + variant.Id;
        string displayName = "Synthetic Appearance Fixture";
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "appearance-" + variant.Id,
            new ServicesFixture(displayName)
            {
                ServiceNameOverride = $"BwcE2E-{GuiGate.Config.RunId}-appearance",
                Description = "Synthetic appearance fixture description",
                BinaryPath = "synthetic-appearance-service.exe",
                StartMode = "Manual",
                State = "Stopped",
            });

        using ServicesRun run = ServicesRun.Open(
            scope,
            sandbox,
            theme: variant.Theme,
            textScale: variant.TextScale);
        using var driver = new EditingDriver(run.Session);
        bool selected = run.SelectService(displayName);
        bool foreground = selected && run.Session.EnsureForeground(TimeSpan.FromSeconds(3));
        AutomationElement? selectedRow = foreground
            ? run.Session.Find(ServicesRun.ListId)?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
                .FirstOrDefault(row => string.Equals(row.Name, displayName, StringComparison.Ordinal))
            : null;
        bool rowStillSelected = selectedRow?.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true
            && string.Equals(run.SelectedServiceName(), displayName, StringComparison.Ordinal);
        bool invoked = rowStillSelected
            && selectedRow?.Patterns.Invoke.IsSupported == true
            && driver.Invoke(selectedRow.AutomationId ?? string.Empty);
        bool opened = invoked && driver.WaitForElement("ClassicDialogTab_0", TimeSpan.FromSeconds(5)) is not null;
        E2EResults.Record(
            $"services.appearance.{variant.Id}.sheet-opened",
            opened && driver.IsForegroundOwnedDialog(),
            $"Local synthetic fixture selected={selected}, foregrounded={foreground}, current row retained selection={rowStillSelected}, row Invoke={invoked}, Properties sheet opened and owns the foreground={opened && driver.IsForegroundOwnedDialog()}, theme={variant.Theme}, text scale={variant.TextScale ?? "system"}.");

        try
        {
            if (opened)
            {
                for (int index = 0; index < Pages.Length; index += 1)
                {
                    CapturePage(run, driver, variant, Pages[index], index);
                }
            }
        }
        finally
        {
            bool cancelAvailable = driver.WaitForElement("ServicesPropertySheetCancel", TimeSpan.FromMilliseconds(500)) is not null;
            bool cancelInvoked = cancelAvailable && driver.Invoke("ServicesPropertySheetCancel");
            bool closed = cancelAvailable
                ? cancelInvoked && driver.WaitForNoDialog(TimeSpan.FromSeconds(5))
                : driver.WaitForNoDialog(TimeSpan.FromMilliseconds(500));
            bool cancelCheck = opened
                ? cancelAvailable && cancelInvoked && closed
                : !cancelAvailable && closed;
            E2EResults.Record(
                $"services.appearance.{variant.Id}.cancel",
                cancelCheck,
                $"Cancel present={cancelAvailable}, invoked={cancelInvoked}, sheet closed={closed}, initial open result={opened}.");
        }

        IReadOnlyList<ServicesJournalCall> calls = sandbox.JournalCalls();
        bool readOnlyJournal = calls.Count > 0 && calls.All(call => call.ComputerName is null && IsReadOperation(call.Operation));
        E2EResults.Record(
            $"services.appearance.{variant.Id}.local-read-only-journal",
            readOnlyJournal,
            $"The local fake journal contains {calls.Count} local read-only SCM call(s): [{string.Join(", ", calls.Select(call => call.Operation))}].");
        string evidence = sandbox.PublishEvidence("appearance-" + variant.Id);
        E2EResults.Record(
            $"services.appearance.{variant.Id}.evidence",
            Directory.Exists(evidence),
            $"Synthetic seed and read journal saved at {evidence}.");
    }

    private static void CapturePage(
        ServicesRun run,
        EditingDriver driver,
        AppearanceVariant variant,
        AppearancePage page,
        int index)
    {
        string checkId = $"services.appearance.{variant.Id}.{page.Id}";
        bool selected = SelectPage(driver, index);
        AutomationElement? tab = driver.WaitForElement("ClassicDialogTab_" + index, TimeSpan.FromSeconds(3));
        AutomationElement? staticLabel = driver.WaitForElement(page.LabelId, TimeSpan.FromSeconds(5));
        bool contentReady = ControlTestSupport.WaitUntil(
            () => tab?.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true
                && string.Equals(tab.Name, page.Title, StringComparison.Ordinal)
                && staticLabel is not null
                && !string.IsNullOrWhiteSpace(staticLabel.Name),
            TimeSpan.FromSeconds(5));

        AutomationElement? dialogRoot = driver.WaitForElement("DialogRoot", TimeSpan.FromSeconds(2));
        AutomationElement? window = dialogRoot is null ? null : ClassicDialogTests.WindowOf(dialogRoot);
        IntPtr windowHandle = dialogRoot is null ? IntPtr.Zero : ClassicDialogTests.DialogHandle(dialogRoot);
        Rectangle windowBounds = window?.BoundingRectangle ?? Rectangle.Empty;
        bool tabsVisible = window is not null && Enumerable.Range(0, Pages.Length).All(tabIndex =>
        {
            AutomationElement? pageTab = driver.WaitForElement("ClassicDialogTab_" + tabIndex, TimeSpan.FromMilliseconds(500));
            return pageTab is not null && IsVisibleWithin(pageTab, windowBounds);
        });
        string[] bottomButtonIds = ["ServicesPropertySheetOk", "ServicesPropertySheetCancel", "ServicesPropertySheetApply"];
        bool bottomButtonsVisible = window is not null && bottomButtonIds.All(id =>
        {
            AutomationElement? button = driver.WaitForElement(id, TimeSpan.FromMilliseconds(500));
            return button is not null && IsVisibleWithin(button, windowBounds);
        });
        bool applyStartsDisabled = driver.WaitForElement("ServicesPropertySheetApply")?.IsEnabled == false;
        bool foregroundSheet = driver.IsForegroundOwnedDialog();
        bool labelVisible = staticLabel is not null && IsVisibleWithin(staticLabel, windowBounds);

        string screenshotPath = string.Empty;
        if (foregroundSheet)
        {
            screenshotPath = E2EResults.CaptureScreenshot(checkId, run.Session);
        }

        bool screenshotSaved = screenshotPath.Length > 0 && File.Exists(screenshotPath) && new FileInfo(screenshotPath).Length > 0;
        E2EResults.Record(
            checkId + ".layout",
            selected && contentReady && labelVisible && tabsVisible && bottomButtonsVisible && applyStartsDisabled && foregroundSheet,
            $"Page selected={selected && contentReady}; static label '{page.LabelId}' readable/on-screen={labelVisible}; all tabs visible={tabsVisible}; bottom buttons visible={bottomButtonsVisible}; Apply disabled={applyStartsDisabled}; foreground owned sheet={foregroundSheet}; window={windowBounds.Width}x{windowBounds.Height}px.");
        E2EResults.Record(
            checkId + ".screenshot",
            screenshotSaved,
            $"Settled full Properties sheet capture saved at '{screenshotPath}'.");

        if (window is not null && windowHandle != IntPtr.Zero && foregroundSheet)
        {
            DialogContrast.Check(checkId + ".contrast", window, windowHandle, DialogContrast.FaceFor(variant.Dark));
        }
        else
        {
            E2EResults.Record(checkId + ".contrast.background", false, "The foreground Properties sheet window was unavailable for palette sampling.");
            E2EResults.Record(checkId + ".contrast.text-contrast", false, "The foreground Properties sheet window was unavailable for text sampling.");
        }
    }

    private static bool SelectPage(EditingDriver driver, int index)
    {
        AutomationElement? tab = driver.WaitForElement("ClassicDialogTab_" + index, TimeSpan.FromSeconds(3));
        if (tab?.Patterns.SelectionItem.IsSupported != true)
        {
            return false;
        }

        try
        {
            tab.Patterns.SelectionItem.Pattern.Select();
            return ControlTestSupport.WaitUntil(
                () => driver.WaitForElement("ClassicDialogTab_" + index, TimeSpan.FromMilliseconds(100))?
                    .Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true,
                TimeSpan.FromSeconds(3));
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsVisibleWithin(AutomationElement element, Rectangle bounds)
    {
        Rectangle actual = element.BoundingRectangle;
        return !element.IsOffscreen
            && actual.Width > 0
            && actual.Height > 0
            && actual.Left >= bounds.Left - 1
            && actual.Top >= bounds.Top - 1
            && actual.Right <= bounds.Right + 1
            && actual.Bottom <= bounds.Bottom + 1;
    }

    private static bool IsReadOperation(string operation) =>
        operation is "EnumerateServices"
            or "QueryServiceConfig"
            or "QueryServiceStatus"
            or "QueryServiceFailureActions"
            or "EnumDependentServices";

    private sealed record AppearanceVariant(string Id, string Theme, string? TextScale, bool Dark);

    private sealed record AppearancePage(string Id, string Title, string LabelId);
}
