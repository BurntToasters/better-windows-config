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
        string serviceName = $"BwcE2E-{GuiGate.Config.RunId}-appearance";
        string binaryPath = "synthetic-appearance-service.exe";
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "appearance-" + variant.Id,
            new ServicesFixture(displayName)
            {
                ServiceNameOverride = serviceName,
                Description = "Synthetic appearance fixture description",
                BinaryPath = binaryPath,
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
                    CapturePage(run, driver, variant, Pages[index], index, serviceName, displayName, binaryPath);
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
        int index,
        string serviceName,
        string displayName,
        string binaryPath)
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
        bool dependencyContentReady = page.Id != "dependencies" || ControlTestSupport.WaitUntil(
            () => string.Equals(
                    driver.WaitForElement("ServicesDependenciesEmptyText", TimeSpan.FromMilliseconds(100))?.Name,
                    displayName,
                    StringComparison.Ordinal)
                && HasInertNoDependenciesPlaceholder(driver.WaitForElement("ServicesDependenciesPrerequisites", TimeSpan.FromMilliseconds(100)))
                && HasInertNoDependenciesPlaceholder(driver.WaitForElement("ServicesDependenciesDependents", TimeSpan.FromMilliseconds(100))),
            TimeSpan.FromSeconds(5));
        contentReady &= dependencyContentReady;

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
            IReadOnlyList<string>? faceExclusionIds = page.Id == "dependencies"
                ? ["ServicesDependenciesPrerequisites", "ServicesDependenciesDependents"]
                : null;
            DialogContrast.Check(
                checkId + ".contrast",
                window,
                windowHandle,
                DialogContrast.FaceFor(variant.Dark),
                faceExclusionAutomationIds: faceExclusionIds);
        }
        else
        {
            E2EResults.Record(checkId + ".contrast.background", false, "The foreground Properties sheet window was unavailable for palette sampling.");
            E2EResults.Record(checkId + ".contrast.text-contrast", false, "The foreground Properties sheet window was unavailable for text sampling.");
        }

        if (page.Id == "dependencies")
        {
            CheckDependencyTreeSurfaces(run, driver, variant, checkId, windowHandle);
        }
        else
        {
            ServicesAppearanceEditClipping.CheckPage(
                checkId,
                page.Id,
                driver,
                screenshotPath,
                windowHandle,
                serviceName,
                displayName,
                binaryPath);
        }
    }

    private static void CheckDependencyTreeSurfaces(
        ServicesRun run,
        EditingDriver driver,
        AppearanceVariant variant,
        string checkId,
        IntPtr windowHandle)
    {
        const string cancelId = "ServicesPropertySheetCancel";
        const string prerequisitesId = "ServicesDependenciesPrerequisites";
        const string dependentsId = "ServicesDependenciesDependents";
        bool ownedBeforeFocus = IsForegroundSheet(driver, windowHandle);
        AutomationElement? cancel = driver.WaitForElement(cancelId, TimeSpan.FromSeconds(1));
        bool focusRequested = false;
        if (ownedBeforeFocus && cancel is not null)
        {
            try
            {
                cancel.Focus();
                focusRequested = true;
            }
            catch (Exception)
            {
                // Record the failed focus proof below; do not click or invoke Cancel.
            }
        }

        bool focusedSafeCancel = focusRequested && ControlTestSupport.WaitUntil(
            () => driver.HasKeyboardFocus(cancelId)
                && !driver.HasKeyboardFocus(prerequisitesId)
                && !driver.HasKeyboardFocus(dependentsId),
            TimeSpan.FromSeconds(2));
        AutomationElement? dependenciesTab = driver.WaitForElement("ClassicDialogTab_3", TimeSpan.FromSeconds(1));
        bool dependenciesStillSelected = dependenciesTab?.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true
            && string.Equals(dependenciesTab.Name, "Dependencies", StringComparison.Ordinal);
        bool ownedAfterFocus = IsForegroundSheet(driver, windowHandle);
        string unfocusedScreenshotPath = string.Empty;
        string captureError = string.Empty;
        if (focusedSafeCancel && dependenciesStillSelected && ownedAfterFocus)
        {
            try
            {
                unfocusedScreenshotPath = E2EResults.CaptureScreenshot(checkId + ".trees-unfocused", run.Session);
            }
            catch (Exception ex)
            {
                captureError = $"{ex.GetType().Name}: {ex.Message}";
            }
        }

        bool screenshotSaved = unfocusedScreenshotPath.Length > 0
            && File.Exists(unfocusedScreenshotPath)
            && new FileInfo(unfocusedScreenshotPath).Length > 0;
        bool ownedAfterCapture = IsForegroundSheet(driver, windowHandle);
        bool treesRemainUnfocused = !driver.HasKeyboardFocus(prerequisitesId) && !driver.HasKeyboardFocus(dependentsId);
        E2EResults.Record(
            checkId + ".trees-unfocused-capture",
            ownedBeforeFocus && focusedSafeCancel && dependenciesStillSelected && ownedAfterFocus
                && screenshotSaved && ownedAfterCapture && treesRemainUnfocused,
            $"Cancel focus requested without Invoke={focusRequested}; Cancel focused and both trees unfocused={focusedSafeCancel}; " +
            $"Dependencies page remained selected={dependenciesStillSelected}; owned sheet before/after focus and capture=" +
            $"{ownedBeforeFocus}/{ownedAfterFocus}/{ownedAfterCapture}; second settled image saved={screenshotSaved} at " +
            $"'{unfocusedScreenshotPath}'; capture error='{captureError}'.");

        var trees = new[]
        {
            (Id: "prerequisites", AutomationId: prerequisitesId),
            (Id: "dependents", AutomationId: dependentsId),
        };
        Win32.NativeRect nativeWindowRect = default;
        bool haveWindowRect = windowHandle != IntPtr.Zero && Win32.GetWindowRect(windowHandle, out nativeWindowRect);
        Rectangle windowRect = haveWindowRect
            ? Rectangle.FromLTRB(nativeWindowRect.Left, nativeWindowRect.Top, nativeWindowRect.Right, nativeWindowRect.Bottom)
            : Rectangle.Empty;
        uint dpi = ControlTestSupport.WindowDpi(run.Session);
        Color expectedWindow = DialogContrast.WindowFor(variant.Dark);
        Color expectedBorder = DialogContrast.ShadowFor(variant.Dark);

        foreach ((string id, string automationId) in trees)
        {
            string treeCheckId = $"{checkId}.tree-{id}";
            AutomationElement? tree = driver.WaitForElement(automationId, TimeSpan.FromSeconds(2));
            AutomationElement[] rows = tree?.FindAllDescendants(cf => cf.ByControlType(ControlType.TreeItem)) ?? [];
            bool placeholderRow = rows.Length == 1
                && string.Equals(rows[0].Name, "<No Dependencies>", StringComparison.Ordinal)
                && rows[0].Patterns.ExpandCollapse.PatternOrDefault?.ExpandCollapseState.ValueOrDefault == ExpandCollapseState.LeafNode;
            E2EResults.Record(
                treeCheckId + ".placeholder",
                tree is not null && placeholderRow,
                $"Tree '{automationId}' is present={tree is not null}; one inert '<No Dependencies>' leaf is present={placeholderRow}; visible item count={rows.Length}.");

            bool measured = false;
            string measurement = "No verified unfocused Dependencies image or tree bounds were available.";
            if (tree is not null && File.Exists(unfocusedScreenshotPath) && haveWindowRect)
            {
                using var image = new Bitmap(unfocusedScreenshotPath);
                measured = MeasureTreeSurface(
                    image,
                    windowRect,
                    tree.BoundingRectangle,
                    expectedWindow,
                    expectedBorder,
                    dpi,
                    out measurement);
            }

            bool focused = tree?.Properties.HasKeyboardFocus.ValueOrDefault == true;
            E2EResults.Record(
                treeCheckId + ".surface",
                measured && !focused,
                $"The unfocused capture checks '{automationId}'; current focus={focused}; {measurement}");
        }
    }

    private static bool IsForegroundSheet(EditingDriver driver, IntPtr windowHandle) =>
        windowHandle != IntPtr.Zero
        && driver.IsForegroundOwnedDialog()
        && Win32.RootWindowOf(Win32.GetForegroundWindow()) == windowHandle;

    private static bool HasInertNoDependenciesPlaceholder(AutomationElement? tree)
    {
        AutomationElement[] rows = tree?.FindAllDescendants(cf => cf.ByControlType(ControlType.TreeItem)) ?? [];
        return rows.Length == 1
            && string.Equals(rows[0].Name, "<No Dependencies>", StringComparison.Ordinal)
            && rows[0].Patterns.ExpandCollapse.PatternOrDefault?.ExpandCollapseState.ValueOrDefault == ExpandCollapseState.LeafNode;
    }

    private static bool MeasureTreeSurface(
        Bitmap image,
        Rectangle windowRect,
        Rectangle screenTreeRect,
        Color expectedWindow,
        Color expectedBorder,
        uint dpi,
        out string details)
    {
        Rectangle treeRect = new(
            screenTreeRect.Left - windowRect.Left,
            screenTreeRect.Top - windowRect.Top,
            screenTreeRect.Width,
            screenTreeRect.Height);
        Rectangle imageBounds = new(0, 0, image.Width, image.Height);
        if (treeRect.Width <= 0 || treeRect.Height <= 0 || Rectangle.Intersect(imageBounds, treeRect) != treeRect)
        {
            details = $"Tree rectangle {screenTreeRect} maps outside the saved image ({image.Width}x{image.Height}).";
            return false;
        }

        int edgePixels = Math.Max(1, (int)Math.Ceiling((dpi == 0 ? 96 : dpi) / 96.0));
        Rectangle interior = Rectangle.Inflate(treeRect, -(edgePixels + 2), -(edgePixels + 2));
        if (interior.Width <= 0 || interior.Height <= 0)
        {
            details = $"Tree rectangle {treeRect} is too small to sample its interior and one-DIP edge.";
            return false;
        }

        Color actualWindow = MostCommonColor(image, interior);
        bool fillMatches = DialogContrast.Within(actualWindow, expectedWindow, DialogContrast.FaceTolerance);
        bool top = HasEdge(image, treeRect, expectedBorder, expectedWindow, edgePixels, EdgeAxis.Horizontal, farSide: false);
        bool bottom = HasEdge(image, treeRect, expectedBorder, expectedWindow, edgePixels, EdgeAxis.Horizontal, farSide: true);
        bool left = HasEdge(image, treeRect, expectedBorder, expectedWindow, edgePixels, EdgeAxis.Vertical, farSide: false);
        bool right = HasEdge(image, treeRect, expectedBorder, expectedWindow, edgePixels, EdgeAxis.Vertical, farSide: true);
        bool borderMatches = top && bottom && left && right;

        details = $"Interior={Hex(actualWindow)} expected window={Hex(expectedWindow)} within {DialogContrast.FaceTolerance}; " +
            $"one-DIP shadow edge sides top={top}, right={right}, bottom={bottom}, left={left} " +
            $"(expected {Hex(expectedBorder)}, edge allowance {edgePixels}px at {dpi} DPI).";
        return fillMatches && borderMatches;
    }

    private static bool HasEdge(
        Bitmap image,
        Rectangle bounds,
        Color border,
        Color fill,
        int thickness,
        EdgeAxis axis,
        bool farSide)
    {
        bool horizontal = axis == EdgeAxis.Horizontal;
        int start = horizontal ? bounds.Left + thickness + 2 : bounds.Top + thickness + 2;
        int end = horizontal ? bounds.Right - thickness - 2 : bounds.Bottom - thickness - 2;
        for (int alignment = -1; alignment <= 1; alignment++)
        {
            int checkedPixels = 0;
            int matchingPixels = 0;
            for (int coordinate = start; coordinate < end; coordinate++)
            {
                bool foundBorder = false;
                bool sampleInBounds = true;
                for (int offset = 0; offset < thickness; offset++)
                {
                    int x;
                    int y;
                    if (horizontal)
                    {
                        x = coordinate;
                        int edge = farSide ? bounds.Bottom - 1 - alignment : bounds.Top + alignment;
                        y = farSide ? edge - offset : edge + offset;
                    }
                    else
                    {
                        int edge = farSide ? bounds.Right - 1 - alignment : bounds.Left + alignment;
                        x = farSide ? edge - offset : edge + offset;
                        y = coordinate;
                    }

                    if (x < 0 || x >= image.Width || y < 0 || y >= image.Height)
                    {
                        sampleInBounds = false;
                        break;
                    }

                    foundBorder |= DialogContrast.Within(image.GetPixel(x, y), border, DialogContrast.FaceTolerance);
                }

                if (!sampleInBounds)
                {
                    checkedPixels = 0;
                    break;
                }

                int innerX;
                int innerY;
                if (horizontal)
                {
                    innerX = coordinate;
                    int edge = farSide ? bounds.Bottom - 1 - alignment : bounds.Top + alignment;
                    innerY = farSide ? edge - thickness : edge + thickness;
                }
                else
                {
                    int edge = farSide ? bounds.Right - 1 - alignment : bounds.Left + alignment;
                    innerX = farSide ? edge - thickness : edge + thickness;
                    innerY = coordinate;
                }

                if (innerX < 0 || innerX >= image.Width || innerY < 0 || innerY >= image.Height)
                {
                    checkedPixels = 0;
                    break;
                }

                checkedPixels++;
                bool followsWindow = DialogContrast.Within(image.GetPixel(innerX, innerY), fill, DialogContrast.FaceTolerance);
                if (foundBorder && followsWindow)
                {
                    matchingPixels++;
                }
            }

            if (checkedPixels > 0 && matchingPixels >= checkedPixels * 0.9)
            {
                return true;
            }
        }

        return false;
    }

    private static Color MostCommonColor(Bitmap image, Rectangle bounds)
    {
        var counts = new Dictionary<int, int>();
        for (int y = bounds.Top; y < bounds.Bottom; y++)
        {
            for (int x = bounds.Left; x < bounds.Right; x++)
            {
                int argb = image.GetPixel(x, y).ToArgb();
                counts[argb] = counts.TryGetValue(argb, out int count) ? count + 1 : 1;
            }
        }

        return Color.FromArgb(counts.MaxBy(pair => pair.Value).Key);
    }

    private static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private enum EdgeAxis
    {
        Horizontal,
        Vertical,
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
            or "QueryServiceAccess"
            or "EnumDependentServices";

    private sealed record AppearanceVariant(string Id, string Theme, string? TextScale, bool Dark);

    private sealed record AppearancePage(string Id, string Title, string LabelId);
}
