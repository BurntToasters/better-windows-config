using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

[TestClass]
[DoNotParallelize]
public sealed class SecpolAccessibilityTests
{
    private const string HighContrastVariable = "BWC_E2E_HIGH_CONTRAST";
    private const string TextScaleVariable = "BWC_E2E_TEXT_SCALE";
    private const double ScaledFactor = 1.5;

    private const double TreeRowBaseDip = 17;
    private const double ListRowBaseDip = 19;
    private const double ListHeaderBaseDip = 24;

    private static readonly string[] RootRows =
    [
        "Account Policies",
        "Local Policies",
        "Windows Defender Firewall with Advanced Security",
        "Network List Manager Policies",
        "Public Key Policies",
        "Software Restriction Policies",
        "Application Control Policies",
        "IP Security Policies on Local Computer",
        "Advanced Audit Policy Configuration",
    ];

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAccessibility_KeyboardNamesPaletteAndTextScale()
    {
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        config.EnsureExecutablesExist();

        int checkStart = E2EResults.CheckCount;
        var measurements = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["runId"] = config.RunId,
            ["observedUtc"] = DateTime.UtcNow,
        };

        bool highContrastBeforeRead = TryReadSystemHighContrast(out bool highContrastBefore);
        measurements["systemBefore"] = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["highContrastRead"] = highContrastBeforeRead,
            ["highContrast"] = highContrastBeforeRead ? highContrastBefore : null,
        };

        try
        {
            RunKeyboardAndAccessibleNames(config, measurements);
        }
        catch (Exception ex)
        {
            E2EResults.Record("secpol.accessibility.keyboard.execution", false, $"Keyboard/name scenario stopped: {ex.GetType().Name}: {ex.Message}");
            measurements["keyboardError"] = $"{ex.GetType().Name}: {ex.Message}";
        }

        try
        {
            RunHighContrast(config, measurements);
        }
        catch (Exception ex)
        {
            E2EResults.Record("secpol.accessibility.high-contrast.execution", false, $"High contrast scenario stopped: {ex.GetType().Name}: {ex.Message}");
            measurements["highContrastError"] = $"{ex.GetType().Name}: {ex.Message}";
        }

        try
        {
            RunTextScale(config, measurements);
        }
        catch (Exception ex)
        {
            E2EResults.Record("secpol.accessibility.text-scale.execution", false, $"Text scale scenario stopped: {ex.GetType().Name}: {ex.Message}");
            measurements["textScaleError"] = $"{ex.GetType().Name}: {ex.Message}";
        }

        bool highContrastAfterRead = TryReadSystemHighContrast(out bool highContrastAfter);
        bool highContrastUnchanged = highContrastBeforeRead && highContrastAfterRead && highContrastBefore == highContrastAfter;
        E2EResults.Record(
            "secpol.accessibility.system-high-contrast-unchanged",
            highContrastUnchanged,
            $"SPI_GETHIGHCONTRAST read={highContrastBeforeRead}/{highContrastAfterRead}, before={highContrastBefore}, after={highContrastAfter}.");
        measurements["systemAfter"] = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["highContrastRead"] = highContrastAfterRead,
            ["highContrast"] = highContrastAfterRead ? highContrastAfter : null,
            ["highContrastUnchanged"] = highContrastUnchanged,
        };

        bool artifactWritten = WriteMeasurements(config, measurements, out string artifactPath, out string artifactError);
        E2EResults.Record(
            "secpol.accessibility.measurements-artifact",
            artifactWritten,
            artifactWritten ? $"Measurements written to '{artifactPath}'." : $"Could not write measurements: {artifactError}");

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Secpol accessibility checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private static void RunKeyboardAndAccessibleNames(E2EConfig config, Dictionary<string, object?> measurements)
    {
        using SecpolRun run = SecpolRun.Open(additionalEnvironment: LaunchEnvironment(config, "secpol-accessibility-keyboard"));
        bool pageOpened = run.OpenPasswordPolicy() && run.WaitForRowsContaining("Enforce password history", TimeSpan.FromSeconds(8));
        E2EResults.Record("secpol.accessibility.account-page-open", pageOpened, $"Page title='{run.PageTitle}'.");

        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        CheckAccessibleName(run, names, SecpolRun.RootId, "Local Security Policy");
        CheckAccessibleName(run, names, SecpolRun.TreeId, "Console Embedded Scope");
        CheckAccessibleName(run, names, "ConsoleResultPane", "Console Embedded Window Results");
        CheckAccessibleName(run, names, SecpolRun.ListId, "Policy area");
        CheckAccessibleName(run, names, "SecpolPageTitle", "Password Policy");
        CheckAccessibleName(run, names, "ConsoleToolbar_Properties", "Properties");
        CheckAccessibleName(run, names, "ConsoleListHeader_policy", "Policy");
        CheckAccessibleName(run, names, "ConsoleListHeader_configured", "Local GPO override");
        CheckAccessibleName(run, names, "ConsoleListHeader_effective", "Effective");
        CheckAccessibleName(run, names, "ConsoleListHeader_status", "Status");

        AutomationElement? row = FindListRow(run, "Enforce password history");
        string rowName = SafeName(row);
        names["SecpolList/Enforce password history"] = rowName;
        E2EResults.Record(
            "secpol.accessibility.name.policy-row",
            string.Equals(rowName, "Enforce password history", StringComparison.Ordinal),
            $"Row accessible name='{rowName}'.");

        AutomationElement? tree = run.Session.Find(SecpolRun.TreeId);
        AutomationElement? list = run.Session.Find(SecpolRun.ListId);
        bool focusedTreeInitially = false;
        bool focusedList = false;
        bool focusedTreeAgain = false;
        if (tree is not null && list is not null)
        {
            tree.Focus();
            focusedTreeInitially = ControlTestSupport.WaitUntil(() => HasFocusWithin(tree, ControlType.TreeItem), TimeSpan.FromSeconds(3));
            if (focusedTreeInitially)
            {
                try
                {
                    run.Session.SendKeys("F6");
                    focusedList = ControlTestSupport.WaitUntil(() => HasFocusWithin(list, ControlType.ListItem), TimeSpan.FromSeconds(3));
                    if (focusedList)
                    {
                        run.Session.SendKeys("SHIFT+F6");
                        focusedTreeAgain = ControlTestSupport.WaitUntil(() => HasFocusWithin(tree, ControlType.TreeItem), TimeSpan.FromSeconds(3));
                    }
                }
                catch (Exception ex)
                {
                    E2EResults.Record("secpol.accessibility.keyboard-input-guard", false, $"Guarded pane navigation failed: {ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        E2EResults.Record("secpol.accessibility.keyboard-focus-tree", focusedTreeInitially, "The console tree reports keyboard focus before pane cycling.");
        E2EResults.Record("secpol.accessibility.keyboard-focus-results", focusedList, "F6 moved keyboard focus into the result list.");
        E2EResults.Record("secpol.accessibility.keyboard-focus-tree-return", focusedTreeAgain, "Shift+F6 returned keyboard focus to the tree.");
        measurements["keyboard"] = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["pageOpened"] = pageOpened,
            ["focusTreeInitially"] = focusedTreeInitially,
            ["focusListAfterF6"] = focusedList,
            ["focusTreeAfterShiftF6"] = focusedTreeAgain,
            ["accessibleNames"] = names,
        };

        bool policyRowSelected = pageOpened && run.SelectPolicyRow("Enforce password history");
        AutomationElement? treeForProperties = run.Session.Find(SecpolRun.TreeId);
        if (policyRowSelected)
        {
            treeForProperties?.Focus();
        }

        bool treeFocusedBeforeProperties = policyRowSelected && treeForProperties is not null &&
            ControlTestSupport.WaitUntil(() => HasFocusWithin(treeForProperties, ControlType.TreeItem), TimeSpan.FromSeconds(3));
        bool resultPaneFocusBeforeProperties = false;
        if (treeFocusedBeforeProperties)
        {
            run.Session.SendKeys("F6");
            AutomationElement? results = run.Session.Find(SecpolRun.ListId);
            resultPaneFocusBeforeProperties = results is not null &&
                ControlTestSupport.WaitUntil(() => HasFocusWithin(results, ControlType.ListItem), TimeSpan.FromSeconds(3));
        }
        bool rowStillSelectedBeforeOpen = policyRowSelected && run.IsPolicyRowSelected("Enforce password history");
        E2EResults.Record(
            "secpol.accessibility.properties-result-pane-focus-established",
            rowStillSelectedBeforeOpen && resultPaneFocusBeforeProperties,
            $"Original row selected before focus navigation={policyRowSelected}; tree focus before F6={treeFocusedBeforeProperties}; result-pane focus={resultPaneFocusBeforeProperties}; original row remains selected={rowStillSelectedBeforeOpen}.");

        bool propertiesOpened = rowStillSelectedBeforeOpen && resultPaneFocusBeforeProperties
            && run.ClickProperties()
            && run.WaitForDialog("SecpolPropertyConfiguredValue", TimeSpan.FromSeconds(8))
            && run.WaitForDialog("SecpolPropertyEffectiveValue", TimeSpan.FromSeconds(1))
            && run.WaitForDialog("SecpolPropertyIntegerValue", TimeSpan.FromSeconds(1))
            && run.WaitForDialog("SecpolPropertiesCancel", TimeSpan.FromSeconds(1))
            && run.WaitForDialog("SecpolPropertiesApply", TimeSpan.FromSeconds(1));
        string dialogStatusName = run.DialogAccessibleName("SecpolPropertyStatus");
        string configuredName = run.DialogAccessibleName("SecpolPropertyConfiguredValue");
        string effectiveName = run.DialogAccessibleName("SecpolPropertyEffectiveValue");
        string editorName = run.DialogAccessibleName("SecpolPropertyIntegerValue");
        string configuredValue = run.DialogValue("SecpolPropertyConfiguredValue");
        string effectiveValue = run.DialogValue("SecpolPropertyEffectiveValue");
        string editorValue = run.DialogValue("SecpolPropertyIntegerValue");
        string cancelName = run.DialogAccessibleName("SecpolPropertiesCancel");
        string applyName = run.DialogAccessibleName("SecpolPropertiesApply");
        bool configuredAndEffectiveNamed = configuredName == "Local GPO override:" && effectiveName == "Effective value:";
        bool editorNamed = editorName == "Integer value";
        bool valuesPopulated = !string.IsNullOrWhiteSpace(configuredValue) &&
            !string.IsNullOrWhiteSpace(effectiveValue) && !string.IsNullOrWhiteSpace(editorValue);
        E2EResults.Record(
            "secpol.accessibility.name.properties-controls",
            propertiesOpened && configuredAndEffectiveNamed && editorNamed && cancelName == "Cancel" && applyName == "Apply",
            $"Properties opened={propertiesOpened}; configured name='{configuredName}', effective name='{effectiveName}', editor name='{editorName}', optional status name='{dialogStatusName}', Cancel name='{cancelName}', Apply name='{applyName}'.");

        E2EResults.Record(
            "secpol.accessibility.properties-values-present",
            propertiesOpened && valuesPopulated,
            $"Configured='{configuredValue}', effective='{effectiveValue}', integer editor='{editorValue}'.");

        bool applyDisabled = propertiesOpened && run.DialogControlDisabled("SecpolPropertiesApply");
        E2EResults.Record("secpol.accessibility.properties-idle-state", applyDisabled,
            $"Apply enabled before edits={run.DialogButtonEnabled("SecpolPropertiesApply")}; optional status='{dialogStatusName}'.");

        bool escapeSent = false;
        bool dialogClosed = false;
        if (propertiesOpened)
        {
            try
            {
                escapeSent = run.SendEscapeToOwnedPropertiesDialog(out string guardDetails);
                E2EResults.Record("secpol.accessibility.escape-input-guard", escapeSent, guardDetails);
                dialogClosed = run.WaitForDialogGone("SecpolPropertiesApply", TimeSpan.FromSeconds(8));
            }
            catch (Exception ex)
            {
                E2EResults.Record("secpol.accessibility.escape-input-guard", false, $"Guarded Escape failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        bool ownerResumed = dialogClosed && ControlTestSupport.WaitUntil(() => run.Session.IsEnabled, TimeSpan.FromSeconds(5));
        bool selectionPreserved = dialogClosed && run.IsPolicyRowSelected("Enforce password history");
        AutomationElement? resultList = run.Session.Find(SecpolRun.ListId);
        bool resultPaneFocusReturned = dialogClosed && resultList is not null && ControlTestSupport.WaitUntil(
            () => HasFocusWithin(resultList, ControlType.ListItem), TimeSpan.FromSeconds(5));
        E2EResults.Record(
            "secpol.accessibility.properties-escape-returns",
            escapeSent && dialogClosed && ownerResumed && selectionPreserved && resultPaneFocusReturned,
            $"Escape sent={escapeSent}; dialog closed={dialogClosed}; owner enabled={run.Session.IsEnabled}; page='{run.PageTitle}'; selected row preserved={selectionPreserved}; keyboard focus returned to result pane={resultPaneFocusReturned}.");
        measurements["propertiesEscape"] = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["opened"] = propertiesOpened,
            ["configuredAccessibleName"] = configuredName,
            ["effectiveAccessibleName"] = effectiveName,
            ["editorAccessibleName"] = editorName,
            ["configuredValue"] = configuredValue,
            ["effectiveValue"] = effectiveValue,
            ["editorValue"] = editorValue,
            ["statusAccessibleName"] = dialogStatusName,
            ["cancelAccessibleName"] = cancelName,
            ["applyAccessibleName"] = applyName,
            ["applyDisabled"] = applyDisabled,
            ["escapeSent"] = escapeSent,
            ["dialogClosed"] = dialogClosed,
            ["ownerResumed"] = ownerResumed,
            ["selectionPreserved"] = selectionPreserved,
            ["resultPaneFocusBeforeProperties"] = resultPaneFocusBeforeProperties,
            ["resultPaneFocusReturned"] = resultPaneFocusReturned,
        };
    }

    private static void RunHighContrast(E2EConfig config, Dictionary<string, object?> measurements)
    {
        using SecpolRun run = SecpolRun.Open(additionalEnvironment: LaunchEnvironment(
            config,
            "secpol-accessibility-high-contrast",
            (HighContrastVariable, "1")));
        bool rowsReady = ControlTestSupport.WaitUntil(
            () => RootRows.SequenceEqual(run.ListRows(), StringComparer.Ordinal),
            TimeSpan.FromSeconds(10));
        AutomationElement? tree = run.Session.Find(SecpolRun.TreeId);
        AutomationElement? list = run.Session.Find(SecpolRun.ListId);
        bool listFocused = false;
        bool selected = false;
        if (rowsReady && tree is not null && list is not null)
        {
            tree.Focus();
            bool treeFocused = ControlTestSupport.WaitUntil(() => HasFocusWithin(tree, ControlType.TreeItem), TimeSpan.FromSeconds(3));
            if (treeFocused)
            {
                run.Session.SendKeys("F6");
                listFocused = ControlTestSupport.WaitUntil(() => HasFocusWithin(list, ControlType.ListItem), TimeSpan.FromSeconds(3));
            }

            AutomationElement? row = FindListRow(run, "Account Policies");
            if (listFocused && row?.Patterns.SelectionItem.IsSupported == true)
            {
                row.Patterns.SelectionItem.Pattern.Select();
                selected = ControlTestSupport.WaitUntil(
                    () => run.IsPolicyRowSelected("Account Policies") && HasFocusWithin(list, ControlType.ListItem),
                    TimeSpan.FromSeconds(3));
            }
        }

        bool captureValid = false;
        bool rowVisible = false;
        string screenshot = string.Empty;
        string sampledColor = string.Empty;
        Rectangle sampledBounds = Rectangle.Empty;
        if (selected)
        {
            try
            {
                screenshot = ScreenshotPath(config, "high-contrast");
                using Bitmap bitmap = WindowCapture.CaptureWindow(run.Session.MainHwnd);
                bitmap.Save(screenshot, ImageFormat.Png);
                using var decoded = new Bitmap(screenshot);
                AutomationElement? row = FindListRow(run, "Account Policies");
                rowVisible = IsFullyVisibleWithin(list, row);
                if (rowVisible && row is not null && Win32.GetWindowRect(run.Session.MainHwnd, out Win32.NativeRect windowRect))
                {
                    Rectangle bounds = row.BoundingRectangle;
                    int x = bounds.Left + (int)Math.Round(bounds.Width * 0.82) - windowRect.Left;
                    int y = bounds.Top + (bounds.Height / 2) - windowRect.Top;
                    if (x >= 0 && x < decoded.Width && y >= 0 && y < decoded.Height)
                    {
                        Color pixel = decoded.GetPixel(x, y);
                        sampledColor = $"#{pixel.R:X2}{pixel.G:X2}{pixel.B:X2}";
                        sampledBounds = new Rectangle(bounds.Left, bounds.Top, bounds.Width, bounds.Height);
                        captureValid = decoded.Width > 0 && decoded.Height > 0 && new FileInfo(screenshot).Length > 0;
                    }
                }
            }
            catch (Exception ex)
            {
                E2EResults.Record("secpol.accessibility.high-contrast.capture-error", false, $"Verified capture failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        bool paletteMatches = string.Equals(sampledColor, "#0080FF", StringComparison.OrdinalIgnoreCase);
        E2EResults.Record(
            "secpol.accessibility.high-contrast-selection-palette",
            rowsReady && listFocused && selected && rowVisible && captureValid && paletteMatches,
            $"Rows ready={rowsReady}; list focused={listFocused}; row selected={selected}; fully visible={rowVisible}; sampled={sampledColor}; expected=#0080FF; row bounds={sampledBounds}; screenshot='{screenshot}'.");
        E2EResults.Record(
            "secpol.accessibility.high-contrast-screenshot-valid",
            captureValid,
            $"Decoded screenshot='{screenshot}', selected row bounds={sampledBounds}, sampled color={sampledColor}.");
        measurements["highContrast"] = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["override"] = "1",
            ["rowsReady"] = rowsReady,
            ["listFocused"] = listFocused,
            ["selected"] = selected,
            ["rowFullyVisible"] = rowVisible,
            ["sampledColor"] = sampledColor,
            ["expectedColor"] = "#0080FF",
            ["rowBounds"] = new[] { sampledBounds.X, sampledBounds.Y, sampledBounds.Width, sampledBounds.Height },
            ["screenshotValid"] = captureValid,
            ["screenshot"] = screenshot,
        };
    }

    private static void RunTextScale(E2EConfig config, Dictionary<string, object?> measurements)
    {
        LayoutMeasure defaults = MeasureLayout(config, "secpol-accessibility-scale-default", string.Empty, "text-scale-default");
        LayoutMeasure scaled = MeasureLayout(
            config,
            "secpol-accessibility-scale-150",
            ScaledFactor.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "text-scale-150");
        LayoutMeasure defaultsAfter = MeasureLayout(config, "secpol-accessibility-scale-default-after", string.Empty, "text-scale-default-after");

        bool scaledMetrics = scaled.Dpi > 0 &&
            scaled.RowsFullyVisible &&
            NearDip(scaled.TreeRowPx, scaled.Dpi, RoundDip(TreeRowBaseDip * ScaledFactor)) &&
            NearDip(scaled.ListRowPx, scaled.Dpi, RoundDip(ListRowBaseDip * ScaledFactor)) &&
            NearDip(scaled.ListHeaderPx, scaled.Dpi, RoundDip(ListHeaderBaseDip * ScaledFactor));
        bool defaultMetricsStable = defaults.Dpi > 0 && defaults.Dpi == defaultsAfter.Dpi &&
            defaults.RowsFullyVisible && defaultsAfter.RowsFullyVisible &&
            Math.Abs(defaults.TreeRowPx - defaultsAfter.TreeRowPx) < 0.1 &&
            Math.Abs(defaults.ListRowPx - defaultsAfter.ListRowPx) < 0.1 &&
            Math.Abs(defaults.ListHeaderPx - defaultsAfter.ListHeaderPx) < 0.1;
        bool defaultMetricsAvailable = defaults.Dpi > 0 &&
            defaults.RowsFullyVisible &&
            defaults.TreeRowPx > 0 && defaults.ListRowPx > 0 && defaults.ListHeaderPx > 0;
        bool defaultCapture = ValidPng(defaults.Screenshot);
        bool scaledCapture = ValidPng(scaled.Screenshot);
        bool defaultAfterCapture = ValidPng(defaultsAfter.Screenshot);

        E2EResults.Record(
            "secpol.accessibility.text-scale-default-metrics",
            defaultMetricsAvailable,
            $"Default system-derived metrics: DPI={defaults.Dpi}; tree={Dip(defaults.TreeRowPx, defaults.Dpi):0.##} DIP, list={Dip(defaults.ListRowPx, defaults.Dpi):0.##} DIP, header={Dip(defaults.ListHeaderPx, defaults.Dpi):0.##} DIP.");
        E2EResults.Record(
            "secpol.accessibility.text-scale-150-metrics",
            scaledMetrics,
            $"Override=1.5, DPI={scaled.Dpi}; tree={Dip(scaled.TreeRowPx, scaled.Dpi):0.##}/{RoundDip(TreeRowBaseDip * ScaledFactor)} DIP, list={Dip(scaled.ListRowPx, scaled.Dpi):0.##}/{RoundDip(ListRowBaseDip * ScaledFactor)} DIP, header={Dip(scaled.ListHeaderPx, scaled.Dpi):0.##}/{RoundDip(ListHeaderBaseDip * ScaledFactor)} DIP.");
        E2EResults.Record(
            "secpol.accessibility.system-text-scale-derived-metrics-unchanged",
            defaultMetricsStable,
            $"Default process metrics before/after 1.5 override: DPI {defaults.Dpi}/{defaultsAfter.Dpi}; tree {defaults.TreeRowPx:0.#}/{defaultsAfter.TreeRowPx:0.#} px, list {defaults.ListRowPx:0.#}/{defaultsAfter.ListRowPx:0.#} px, header {defaults.ListHeaderPx:0.#}/{defaultsAfter.ListHeaderPx:0.#} px.");
        E2EResults.Record(
            "secpol.accessibility.text-scale-screenshots-valid",
            defaultCapture && scaledCapture && defaultAfterCapture,
            $"Default screenshot valid={defaultCapture} ('{defaults.Screenshot}'); scaled screenshot valid={scaledCapture} ('{scaled.Screenshot}'); default-after screenshot valid={defaultAfterCapture} ('{defaultsAfter.Screenshot}').");

        measurements["textScale"] = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["systemSettingProbe"] = "default process metrics before and after the isolated launch override",
            ["overrideFactor"] = ScaledFactor,
            ["default"] = defaults.ToDictionary(),
            ["scaled"] = scaled.ToDictionary(),
            ["defaultAfter"] = defaultsAfter.ToDictionary(),
            ["defaultMetricsAvailable"] = defaultMetricsAvailable,
            ["scaledMetricsMatch"] = scaledMetrics,
            ["defaultMetricsStable"] = defaultMetricsStable,
            ["defaultScreenshotValid"] = defaultCapture && defaultAfterCapture,
            ["scaledScreenshotValid"] = scaledCapture,
        };
    }

    private static LayoutMeasure MeasureLayout(E2EConfig config, string dataScope, string scaleOverride, string imageName)
    {
        using SecpolRun run = SecpolRun.Open(additionalEnvironment: LaunchEnvironment(config, dataScope, (TextScaleVariable, scaleOverride)));
        bool rowsReady = ControlTestSupport.WaitUntil(
            () => RootRows.SequenceEqual(run.ListRows(), StringComparer.Ordinal),
            TimeSpan.FromSeconds(10));
        AutomationElement? treeRow = FindTreeRow(run, "Security Settings");
        AutomationElement? listRow = FindListRow(run, "Account Policies");
        AutomationElement? header = run.Session.Find("ConsoleListHeader_policy");
        AutomationElement? tree = run.Session.Find(SecpolRun.TreeId);
        AutomationElement? list = run.Session.Find(SecpolRun.ListId);
        uint dpi = ControlTestSupport.WindowDpi(run.Session);
        double treeHeight = treeRow?.BoundingRectangle.Height ?? 0;
        double listHeight = listRow?.BoundingRectangle.Height ?? 0;
        double headerHeight = header?.BoundingRectangle.Height ?? 0;
        bool rowsFullyVisible = IsFullyVisibleWithin(tree, treeRow) && IsFullyVisibleWithin(list, listRow);
        string screenshot = ScreenshotPath(config, imageName);
        bool screenshotValid = false;
        try
        {
            _ = WindowCapture.Save(run.Session.MainHwnd, screenshot);
            screenshotValid = ValidPng(screenshot);
        }
        catch (Exception ex)
        {
            E2EResults.Record($"secpol.accessibility.{imageName}.capture-error", false, $"Verified capture failed: {ex.GetType().Name}: {ex.Message}");
        }

        bool measurementsAvailable = rowsReady && rowsFullyVisible && treeHeight > 0 && listHeight > 0 && headerHeight > 0 && dpi > 0;
        E2EResults.Record(
            $"secpol.accessibility.{imageName}.measurements-available",
            measurementsAvailable,
            $"Rows ready={rowsReady}; fully visible={rowsFullyVisible}; DPI={dpi}; tree row={treeHeight:0.#} px; result row={listHeight:0.#} px; header={headerHeight:0.#} px; screenshot valid={screenshotValid}.");
        return new LayoutMeasure(dpi, treeHeight, listHeight, headerHeight, screenshot, screenshotValid, rowsFullyVisible);
    }

    private static void CheckAccessibleName(SecpolRun run, Dictionary<string, string> names, string automationId, string expected)
    {
        string name = SafeName(run.Session.Find(automationId));
        names[automationId] = name;
        E2EResults.Record(
            $"secpol.accessibility.name.{automationId.ToLowerInvariant()}",
            string.Equals(name, expected, StringComparison.Ordinal),
            $"AutomationId='{automationId}', accessible name='{name}', expected='{expected}'.");
    }

    private static AutomationElement? FindListRow(SecpolRun run, string name) =>
        run.Session.Find(SecpolRun.ListId)?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
            .FirstOrDefault(item => string.Equals(SafeName(item), name, StringComparison.Ordinal));

    private static AutomationElement? FindTreeRow(SecpolRun run, string name) =>
        run.Session.Find(SecpolRun.TreeId)?.FindAllDescendants(cf => cf.ByControlType(ControlType.TreeItem))
            .FirstOrDefault(item => string.Equals(SafeName(item), name, StringComparison.Ordinal));

    private static bool IsFullyVisibleWithin(AutomationElement? container, AutomationElement? element)
    {
        if (container is null || element is null)
        {
            return false;
        }

        Rectangle containerBounds = container.BoundingRectangle;
        Rectangle elementBounds = element.BoundingRectangle;
        return containerBounds.Width > 0 && containerBounds.Height > 0 &&
            elementBounds.Width > 0 && elementBounds.Height > 0 &&
            containerBounds.Contains(elementBounds);
    }

    private static bool HasFocusWithin(AutomationElement root, ControlType childType)
    {
        try
        {
            if (root.Properties.HasKeyboardFocus.ValueOrDefault)
            {
                return true;
            }

            return root.FindAllDescendants(cf => cf.ByControlType(childType))
                .Any(element => element.Properties.HasKeyboardFocus.ValueOrDefault);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string SafeName(AutomationElement? element)
    {
        try
        {
            return element?.Name ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static IReadOnlyDictionary<string, string> LaunchEnvironment(
        E2EConfig config,
        string scope,
        params (string Name, string Value)[] overrides)
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [E2EConfig.DataRootEnvironmentVariable] = config.DataRootFor(scope),
            ["BWC_E2E_SECPOL_FIXTURE_PATH"] = string.Empty,
            ["BWC_E2E_SECPOL_FIXTURE_FAIL_READBACK_AFTER_WRITE"] = string.Empty,
            ["BWC_E2E_SECPOL_FIXTURE_FAIL_APPLY_ACCESS_DENIED"] = string.Empty,
            ["BWC_E2E_SECPOL_SACL_PICKER_RESULT"] = string.Empty,
            ["BWC_E2E_SECPOL_USER_RIGHTS_PICKER_RESULT"] = string.Empty,
            ["BWC_E2E_SECPOL_PUBLIC_KEY_SANDBOX_ROOT"] = string.Empty,
            ["BWC_E2E_SECPOL_PUBLIC_KEY_PICKER_CERTIFICATE_PATH"] = string.Empty,
            ["BWC_E2E_SECPOL_APPLOCKER_SANDBOX_ROOT"] = string.Empty,
            ["BWC_E2E_SECPOL_APPLOCKER_EFFECTIVE_XML_PATH"] = string.Empty,
            ["BWC_E2E_SECPOL_SECURITY_OPTIONS_SANDBOX_ROOT"] = string.Empty,
            ["BWC_E2E_SECPOL_SECURITY_OPTIONS_EFFECTIVE_FIXTURE_PATH"] = string.Empty,
            ["BWC_E2E_SECPOL_SECURITY_OPTIONS_DACL_RESULT"] = string.Empty,
            ["BWC_E2E_SECPOL_SECURITY_OPTIONS_PRINCIPAL_RESULT"] = string.Empty,
            ["BWC_E2E_SECPOL_SOFTWARE_RESTRICTION_SANDBOX_ROOT"] = string.Empty,
            ["BWC_E2E_SECPOL_SOFTWARE_RESTRICTION_EFFECTIVE_PATH"] = string.Empty,
            ["BWC_E2E_SECPOL_NETWORK_LIST_FIXTURE"] = string.Empty,
            ["BWC_E2E_SECPOL_WRITABLE_PROBE_PATH"] = string.Empty,
            [HighContrastVariable] = string.Empty,
            [TextScaleVariable] = string.Empty,
        };

        foreach ((string name, string value) in overrides)
        {
            environment[name] = value;
        }

        return environment;
    }

    private static string ScreenshotPath(E2EConfig config, string name)
    {
        string directory = Path.Combine(config.ArtifactsDir, "secpol-accessibility");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, $"{name}-{config.RunId}.png");
    }

    private static bool ValidPng(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length < 64)
            {
                return false;
            }

            using var bitmap = new Bitmap(path);
            return bitmap.Width > 0 && bitmap.Height > 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static double RoundDip(double value) => Math.Round(value, MidpointRounding.AwayFromZero);

    private static double Dip(double pixels, uint dpi) => dpi == 0 ? 0 : pixels * 96.0 / dpi;

    private static bool NearDip(double pixels, uint dpi, double expected) =>
        dpi > 0 && pixels > 0 && Math.Abs(Dip(pixels, dpi) - expected) <= 1.0;

    private static bool TryReadSystemHighContrast(out bool enabled)
    {
        var info = new HighContrastInfo { Size = (uint)Marshal.SizeOf<HighContrastInfo>() };
        bool read = SystemParametersInfoW(SpiGetHighContrast, info.Size, ref info, 0);
        enabled = read && (info.Flags & HcfHighContrastOn) != 0;
        return read;
    }

    private static bool WriteMeasurements(E2EConfig config, Dictionary<string, object?> measurements, out string path, out string error)
    {
        path = Path.Combine(config.ArtifactsDir, "secpol-accessibility", $"measurements-{config.RunId}.json");
        error = string.Empty;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(measurements, new JsonSerializerOptions { WriteIndented = true }));
            return File.Exists(path) && new FileInfo(path).Length > 0;
        }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    private const uint SpiGetHighContrast = 0x0042;
    private const uint HcfHighContrastOn = 0x00000001;

#pragma warning disable SYSLIB1054 // This test project uses a small SystemParametersInfoW read-only surface.
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint parameter, ref HighContrastInfo info, uint flags);
#pragma warning restore SYSLIB1054

    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrastInfo
    {
        public uint Size;
        public uint Flags;
        public IntPtr DefaultScheme;
    }

    private sealed record LayoutMeasure(
        uint Dpi,
        double TreeRowPx,
        double ListRowPx,
        double ListHeaderPx,
        string Screenshot,
        bool ScreenshotValid,
        bool RowsFullyVisible)
    {
        public Dictionary<string, object?> ToDictionary() => new(StringComparer.Ordinal)
        {
            ["dpi"] = Dpi,
            ["treeRowPx"] = TreeRowPx,
            ["resultRowPx"] = ListRowPx,
            ["resultHeaderPx"] = ListHeaderPx,
            ["treeRowDip"] = Dip(TreeRowPx, Dpi),
            ["resultRowDip"] = Dip(ListRowPx, Dpi),
            ["resultHeaderDip"] = Dip(ListHeaderPx, Dpi),
            ["screenshot"] = Screenshot,
            ["screenshotValid"] = ScreenshotValid,
            ["rowsFullyVisible"] = RowsFullyVisible,
        };
    }
}
