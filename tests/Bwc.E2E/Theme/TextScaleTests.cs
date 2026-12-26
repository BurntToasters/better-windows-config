using System.Runtime.InteropServices;
using System.Text.Json;
using Bwc.E2E.AppServices;
using Bwc.E2E.Controls;
using Bwc.E2E.Dialogs;
using Bwc.E2E.Editing;
using Bwc.E2E.Gpedit;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Theme;

/// <summary>
/// Layout follows the Windows text size. The E2E override BWC_E2E_TEXT_SCALE stands in for
/// UISettings.TextScaleFactor (E2E builds only), so the check does not change the machine. At 1.5 the
/// Registry Editor tree row, list row, and list header heights are the default DIP times 1.5, rounded
/// once. The Find dialog size follows its rounded base units. Without the variable the heights equal the
/// defaults. An out of range value is ignored. The Local Group Policy Editor result list row, menu bar, and
/// status bar follow the same rule. The Registry Editor has no status bar (ClassicWindowShell), so none is
/// measured there. The rows and the text width of a popup menu follow the text size too. Pictures and measured
/// values are written under artifacts/e2e/visual/text-scale/.
/// </summary>
/// <remarks>
/// The override scales layout only. It does not change the Windows setting, and glyph growth at the real
/// setting is checked by hand (docs/failure-modes/text-scale.md). The Group Policy launch sets the variable
/// in this test process, because GpeditRun.Open takes its own environment. The child process inherits the
/// process environment, and the variable is restored afterwards.
/// </remarks>
[TestClass]
public sealed class TextScaleTests
{
    private const string TextScaleVariable = "BWC_E2E_TEXT_SCALE";
    private const string ScaledValue = "1.5";
    private const string InvalidValue = "9";
    private const double Factor = 1.5;
    private const string ConsoleKey = "Console";
    private const string HkcuKey = "HKEY_CURRENT_USER";
    private const string ListHeaderId = "ListHeader";
    private const string ListRow0 = "ListRow_0";
    private const string GpeditListRow0 = "ConsoleListRow_0";
    private const string GpeditStatusBarId = "StatusBar";
    private const string GpeditExtendedTabId = "ConsoleExtendedTab_Extended";
    private const string GpeditStandardTabId = "ConsoleExtendedTab_Standard";
    private const string HubHeaderId = "ToolListHeader";
    private const string DialogRootId = "DialogRoot";
    private const int MenuEdit = 513;
    private const int MenuEditFind = 662;
    private const int MenuFile = 512;
    private const int MenuFileExport = 659;
    private const int ContextCopyKeyName = 675;

    // The parts of a popup item that hold no text, in DIP: the check gutter, the gap before the accelerator column and
    // its right inset (docs/parity/oracle/regedit-menu-metrics.json), and the extra width measured at 144 DPI.
    private const double PopupInsetsDip = 33 + 22 + 22.5;
    private const double PopupExtraPxAt144 = 9.5;
    private const string Computer = "Computer Configuration";
    private const string Admin = "Administrative Templates";
    private const string Oracle = "BWC Oracle";

    // Oracle DIP values at font size 12: DenseMetrics tree 17, list 18, header 20; ConsoleListMetrics row 19.
    private const double TreeDip = 17;
    private const double ListDip = 18;
    private const double HeaderDip = 20;
    private const double GpeditRowDip = 19;

    private static readonly TimeSpan UiTimeout = TimeSpan.FromSeconds(15);

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("Theme")]
    [TestCategory("E2EOnly")]
    public void TextScale_E2EOnly_RegistryEditorHeightsAndFindFollowTheFactor()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        config.EnsureExecutablesExist();
        string visualDir = PrepareVisualDir(config);

        RegistryMeasure defaults = MeasureRegistry(config, "text-scale-default", scaleValue: null, visualDir: null);
        RegistryMeasure scaled = MeasureRegistry(config, "text-scale-150", ScaledValue, visualDir);

        CheckDip("registry.default.tree", defaults.Tree, TreeDip, defaults.Dpi, "default tree row");
        CheckDip("registry.default.list", defaults.List, ListDip, defaults.Dpi, "default list row");
        CheckDip("registry.default.header", defaults.Header, HeaderDip, defaults.Dpi, "default list header");

        CheckDip("registry.150.tree", scaled.Tree, Scaled(TreeDip), scaled.Dpi, "tree row at 1.5");
        CheckDip("registry.150.list", scaled.List, Scaled(ListDip), scaled.Dpi, "list row at 1.5");
        CheckDip("registry.150.header", scaled.Header, Scaled(HeaderDip), scaled.Dpi, "list header at 1.5");

        CheckFind(scaled.Dpi, defaults, scaled);
        CheckScaledWidths("registry.menuBar.items", defaults.MenuWidths, scaled.MenuWidths);
        CheckScaledPixels("registry.popup.rowHeight", defaults.Popup.RowHeight, scaled.Popup.RowHeight, "File popup row");
        CheckPopupWidth(scaled.Dpi, defaults.Popup.RowWidth, scaled.Popup.RowWidth);
        CheckScaledPixels("registry.contextMenu.rowHeight", defaults.Popup.ContextRowHeight, scaled.Popup.ContextRowHeight, "context menu row of a key");

        WriteJson(
            visualDir,
            "text-scale-measurements.json",
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["factorOverride"] = ScaledValue,
                ["default"] = defaults.ToDictionary(),
                ["scaled"] = scaled.ToDictionary(),
            });
        AssertNoFailures(checkStart, "Registry Editor text scale checks failed");
    }

    [TestMethod]
    [TestCategory("Theme")]
    [TestCategory("E2EOnly")]
    public void TextScale_E2EOnly_OutOfRangeValueIsIgnored()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        config.EnsureExecutablesExist();

        RegistryMeasure invalid = MeasureRegistry(config, "text-scale-invalid", InvalidValue, visualDir: null);
        CheckDip("registry.invalid.tree", invalid.Tree, TreeDip, invalid.Dpi, $"tree row with {TextScaleVariable}={InvalidValue}");
        CheckDip("registry.invalid.list", invalid.List, ListDip, invalid.Dpi, $"list row with {TextScaleVariable}={InvalidValue}");
        CheckDip("registry.invalid.header", invalid.Header, HeaderDip, invalid.Dpi, $"list header with {TextScaleVariable}={InvalidValue}");

        AssertNoFailures(checkStart, "An out of range text scale value was not ignored");
    }

    [TestMethod]
    [TestCategory("Theme")]
    [TestCategory("E2EOnly")]
    public void TextScale_E2EOnly_GroupPolicyEditorListRowFollowsTheFactor()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        config.EnsureExecutablesExist();
        string visualDir = PrepareVisualDir(config);

        GroupPolicyMeasure defaults = MeasureGroupPolicy(config, "text-scale-gpedit-default", scaleValue: null, visualDir: null);
        GroupPolicyMeasure scaled = MeasureGroupPolicy(config, "text-scale-gpedit-150", ScaledValue, visualDir);

        CheckDip("gpedit.default.row", defaults.Row, GpeditRowDip, defaults.Dpi, "Local Group Policy Editor list row at the default size");
        CheckDip("gpedit.150.row", scaled.Row, Scaled(GpeditRowDip), scaled.Dpi, "Local Group Policy Editor list row at 1.5");
        CheckScaledPixels("gpedit.menuBar", defaults.MenuBar, scaled.MenuBar, "Local Group Policy Editor menu bar");
        CheckScaledPixels("gpedit.statusBar", defaults.StatusBar, scaled.StatusBar, "Local Group Policy Editor status bar");
        CheckScaledPixels("gpedit.tab.extended", defaults.TabExtended, scaled.TabExtended, "Extended tab width");
        CheckScaledPixels("gpedit.tab.standard", defaults.TabStandard, scaled.TabStandard, "Standard tab width");

        WriteJson(
            visualDir,
            "text-scale-gpedit-measurements.json",
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["factorOverride"] = ScaledValue,
                ["default"] = defaults.ToDictionary(),
                ["scaled"] = scaled.ToDictionary(),
            });
        AssertNoFailures(checkStart, "Local Group Policy Editor text scale checks failed");
    }

    [TestMethod]
    [TestCategory("Theme")]
    [TestCategory("E2EOnly")]
    public void TextScale_E2EOnly_HubHeaderAndMenuBarFollowTheFactor()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        config.EnsureExecutablesExist();
        string visualDir = PrepareVisualDir(config);

        HubMeasure defaults = MeasureHub(config, "text-scale-hub-default", scaleValue: null, visualDir: null);
        HubMeasure scaled = MeasureHub(config, "text-scale-hub-150", ScaledValue, visualDir);

        CheckScaledPixels("hub.menuBar", defaults.MenuBar, scaled.MenuBar, "Hub menu bar");
        CheckScaledPixels("hub.header", defaults.Header, scaled.Header, "Hub list header");

        WriteJson(
            visualDir,
            "text-scale-hub-measurements.json",
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["factorOverride"] = ScaledValue,
                ["default"] = defaults.ToDictionary(),
                ["scaled"] = scaled.ToDictionary(),
            });
        AssertNoFailures(checkStart, "Hub text scale checks failed");
    }

    private static HubMeasure MeasureHub(E2EConfig config, string scope, string? scaleValue, string? visualDir)
    {
        // The Hub reads <data root>\hub\settings.json at launch. The startup update check is turned off so no first-run
        // dialog covers the main window, as the Hub tests do.
        string dataRoot = config.DataRootFor(scope);
        string settingsDir = Path.Combine(dataRoot, "hub");
        Directory.CreateDirectory(settingsDir);
        File.WriteAllText(Path.Combine(settingsDir, "settings.json"), "{\n  \"CheckForUpdatesOnStartup\": false,\n  \"SettingsVersion\": 2\n}");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
        };
        if (scaleValue is not null)
        {
            environment[TextScaleVariable] = scaleValue;
        }

        string label = scaleValue is null ? "default" : scaleValue;
        using var session = new AppSession(config, config.HubExePath, environment: environment);
        _ = session.WaitForElement(HubHeaderId);
        uint dpi = ControlTestSupport.WindowDpi(session);
        double header = ControlTestSupport.HeightOf(session.Find(HubHeaderId));
        AutomationElement? menu = session.Window.FindFirstDescendant(cf => cf.ByControlType(ControlType.MenuBar));
        double menuBar = ControlTestSupport.HeightOf(menu);
        string screenshot = visualDir is null
            ? string.Empty
            : WindowCapture.SaveArtifact("text-scale.hub." + label, session.MainHwnd, Path.Combine(visualDir, "hub-" + label + ".png"));
        return new HubMeasure(scaleValue, dpi, header, menuBar, screenshot);
    }

    private static double WidthOf(AutomationElement? element) => element is null ? 0 : element.BoundingRectangle.Width;

    private sealed record HubMeasure(string? ScaleValue, uint Dpi, double Header, double MenuBar, string Screenshot)
    {
        public Dictionary<string, object?> ToDictionary() => new(StringComparer.Ordinal)
        {
            ["scaleValue"] = ScaleValue,
            ["dpi"] = Dpi,
            ["headerPx"] = Header,
            ["menuBarPx"] = MenuBar,
            ["screenshot"] = Screenshot,
        };
    }

    /// <summary>Rounds a DIP value the way DenseMetrics does at factor 1.5: once, away from zero.</summary>
    private static double Scaled(double dip) => Math.Round(dip * Factor, MidpointRounding.AwayFromZero);

    /// <summary>
    /// A measured physical size must be the DIP value times the DPI scale, within one DIP (the rounding unit of the
    /// formula). At 96 DPI that is one pixel; at 192 DPI it is two.
    /// </summary>
    private static void CheckDip(string id, double measured, double dip, uint dpi, string what)
    {
        double expected = dip * dpi / 96.0;
        double tolerance = Math.Max(1, dpi / 96.0);
        bool pass = Math.Abs(measured - expected) <= tolerance;
        E2EResults.Record(
            id,
            pass,
            $"{what}: measured {measured:0.#} px, expected {dip:0.#} DIP = {expected:0.#} px (tolerance {tolerance:0.#} px, dpi {dpi}).");
    }

    /// <summary>
    /// The Find dialog is laid out in DLU, and a DLU becomes pixels through the integer base units (average character
    /// width and text height of MS Shell Dlg 8 pt). Those units are rounded to whole pixels when scaled, so the dialog is
    /// not exactly 1.5 times the default. The expectation is the default size times the rounded scaled unit over the
    /// default unit, with the base units measured here with GDI, not read from the app.
    /// </summary>
    private static void CheckFind(uint dpi, RegistryMeasure defaults, RegistryMeasure scaled)
    {
        bool opened = defaults.FindWidth > 0 && scaled.FindWidth > 0;
        E2EResults.Record(
            "registry.find.opened",
            opened,
            $"Edit > Find opened: default={defaults.FindWidth}x{defaults.FindHeight} px, 1.5={scaled.FindWidth}x{scaled.FindHeight} px.");
        if (!opened)
        {
            return;
        }

        (int baseX, int baseY) = MeasureBaseUnits(dpi);
        int scaledX = (int)Math.Round(baseX * Factor, MidpointRounding.AwayFromZero);
        int scaledY = (int)Math.Round(baseY * Factor, MidpointRounding.AwayFromZero);
        double expectedWidth = defaults.FindWidth * scaledX / (double)baseX;
        double expectedHeight = defaults.FindHeight * scaledY / (double)baseY;
        double tolerance = Math.Max(1, dpi / 96.0);
        bool pass = Math.Abs(scaled.FindWidth - expectedWidth) <= tolerance
            && Math.Abs(scaled.FindHeight - expectedHeight) <= tolerance;
        E2EResults.Record(
            "registry.find.150",
            pass,
            $"Find client at 1.5 is {scaled.FindWidth}x{scaled.FindHeight} px; base units {baseX}x{baseY} px at 1.0 became {scaledX}x{scaledY} px, so the expected size is {expectedWidth:0.#}x{expectedHeight:0.#} px (tolerance {tolerance:0.#} px, dpi {dpi}).");
    }

    /// <summary>The base units of MS Shell Dlg 8 pt at a DPI, measured with GDI as a classic dialog does.</summary>
    private static (int X, int Y) MeasureBaseUnits(uint dpi)
    {
        const string letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
        string face = ResolveTemplateFace();
        int height = -(int)((8 * (long)dpi + 36) / 72);
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        IntPtr font = CreateFontW(height, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 0, 0, face);
        IntPtr previous = SelectObject(dc, font);
        try
        {
            var metrics = new byte[256];
            _ = GetTextMetricsW(dc, metrics);
            int tmHeight = BitConverter.ToInt32(metrics, 0);
            _ = GetTextExtentPoint32W(dc, letters, letters.Length, out NativeSize size);
            return ((size.Cx / 26 + 1) / 2, tmHeight);
        }
        finally
        {
            _ = SelectObject(dc, previous);
            _ = DeleteObject(font);
            _ = DeleteDC(dc);
        }
    }

    /// <summary>The face "MS Shell Dlg" maps to in FontSubstitutes, or Microsoft Sans Serif without an entry.</summary>
    private static string ResolveTemplateFace()
    {
        using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
            @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\FontSubstitutes");
        if (key?.GetValue("MS Shell Dlg") is string substitute && substitute.Length > 0)
        {
            int comma = substitute.IndexOf(',', StringComparison.Ordinal);
            string face = (comma < 0 ? substitute : substitute[..comma]).Trim();
            if (face.Length > 0)
            {
                return face;
            }
        }

        return "Microsoft Sans Serif";
    }

    private static RegistryMeasure MeasureRegistry(E2EConfig config, string scope, string? scaleValue, string? visualDir)
    {
        string dataRoot = AppServicesSupport.FreshDataRoot(config, scope);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
        };
        if (scaleValue is not null)
        {
            environment[TextScaleVariable] = scaleValue;
        }

        string label = scaleValue is null ? "default" : scaleValue;
        using var session = new AppSession(config, config.RegeditExePath, environment: environment);
        _ = session.WaitForElement(ControlTestSupport.TreeControl);
        session.Find(ControlTestSupport.TreeControl)?.Focus();

        bool navigated = NavigateToConsole(session);
        bool listRows = ControlTestSupport.WaitUntil(
            () => ControlTestSupport.Rows(session, ControlTestSupport.ListControl, ControlType.DataItem).Length > 0,
            UiTimeout);
        E2EResults.Record($"registry.{label}.navigate", navigated && listRows, $"Console selected={navigated}, list rows shown={listRows}.");

        uint dpi = ControlTestSupport.WindowDpi(session);
        string screenshot = visualDir is null
            ? string.Empty
            : WindowCapture.SaveArtifact("text-scale.registry." + label, session.MainHwnd, Path.Combine(visualDir, "registry-" + label + ".png"));

        double tree = ControlTestSupport.HeightOf(FirstTreeRow(session));
        double list = ControlTestSupport.HeightOf(session.Find(ListRow0));
        double header = ControlTestSupport.HeightOf(session.Find(ListHeaderId));
        // Only the top-level items of the menu bar, not the other menu items the window may expose.
        double[] menuWidths = session.Find("MenuBarRoot")?
            .FindAllChildren(cf => cf.ByControlType(ControlType.MenuItem))
            .Select(item => (double)item.BoundingRectangle.Width)
            .ToArray() ?? Array.Empty<double>();
        PopupMeasure popup = MeasurePopups(session, label, visualDir);
        (int findWidth, int findHeight) = MeasureFind(session, label, visualDir);

        return new RegistryMeasure(scaleValue, dpi, tree, list, header, findWidth, findHeight, menuWidths, popup, screenshot);
    }

    /// <summary>
    /// Opens the File menu and the context menu of the selected key, and reads one row of each. The File > Export row has an
    /// access key and no accelerator, and every row of a popup has the width of the widest one.
    /// </summary>
    private static PopupMeasure MeasurePopups(AppSession session, string label, string? visualDir)
    {
        using var driver = new EditingDriver(session);
        AutomationElement? file = driver.WaitForElement("MenuCommand_" + MenuFile, UiTimeout);
        file?.Patterns.ExpandCollapse.Pattern.Expand();
        AutomationElement? row = driver.WaitForElement("MenuCommand_" + MenuFileExport, UiTimeout);
        Thread.Sleep(600);
        double height = ControlTestSupport.HeightOf(row);
        double width = WidthOf(row);
        if (visualDir is not null && row is not null)
        {
            _ = WindowCapture.SaveArtifact("text-scale.popup." + label, session.MainHwnd, Path.Combine(visualDir, "registry-popup-" + label + ".png"));
        }

        file?.Patterns.ExpandCollapse.Pattern.Collapse();
        _ = ControlTestSupport.CloseOpenMenus(session);

        ControlTestSupport.FindRowByName(session, ControlTestSupport.TreeControl, ControlType.TreeItem, ConsoleKey)?.RightClick();
        AutomationElement? contextRow = driver.WaitForElement("ContextMenuCommand_" + ContextCopyKeyName, UiTimeout);
        Thread.Sleep(600);
        double contextHeight = ControlTestSupport.HeightOf(contextRow);
        session.SendKeys("Escape");
        _ = ControlTestSupport.CloseOpenMenus(session);
        return new PopupMeasure(height, width, contextHeight);
    }

    /// <summary>Opens Edit > Find, reads the client size of the dialog in physical pixels, saves it, and closes it.</summary>
    private static (int Width, int Height) MeasureFind(AppSession session, string label, string? visualDir)
    {
        using var driver = new EditingDriver(session);
        driver.OpenMenu(MenuEdit, MenuEditFind);
        AutomationElement? root = driver.WaitForElement(DialogRootId, UiTimeout);
        if (root is null)
        {
            return (0, 0);
        }

        IntPtr hwnd = ClassicDialogTests.DialogHandle(root);
        (int width, int height) = ClientSize(hwnd);
        if (visualDir is not null)
        {
            _ = WindowCapture.SaveArtifact("text-scale.find." + label, hwnd, Path.Combine(visualDir, "find-" + label + ".png"));
        }

        _ = driver.Invoke("DialogSecondary");
        _ = driver.WaitForNoDialog(TimeSpan.FromSeconds(10));
        return (width, height);
    }

    private static GroupPolicyMeasure MeasureGroupPolicy(E2EConfig config, string scope, string? scaleValue, string? visualDir)
    {
        string label = scaleValue is null ? "default" : scaleValue;
        string? previous = Environment.GetEnvironmentVariable(TextScaleVariable);
        Environment.SetEnvironmentVariable(TextScaleVariable, scaleValue);
        try
        {
            GpeditSandbox sandbox = GpeditSandbox.Create(scope);
            sandbox.SeedStandard();
            using GpeditRun run = GpeditRun.Open(scope, sandbox);
            run.GoTo(GpeditRun.RootName, Computer, Admin, Oracle);
            IntPtr hwnd = run.Shell.Session.MainHwnd;
            uint dpi = AppServicesSupport.DpiOf(hwnd);
            bool rowShown = ControlTestSupport.WaitUntil(() => run.Shell.Find(GpeditListRow0) is not null, UiTimeout);
            E2EResults.Record($"gpedit.{label}.row", rowShown, $"The result list shows a row at {label}.");
            double row = rowShown ? ControlTestSupport.HeightOf(run.Shell.Find(GpeditListRow0)) : 0;
            AutomationElement? menu = run.Shell.Session.Window.FindFirstDescendant(cf => cf.ByControlType(ControlType.MenuBar));
            double menuBar = ControlTestSupport.HeightOf(menu);
            double statusBar = ControlTestSupport.HeightOf(run.Shell.Find(GpeditStatusBarId));
            double tabExtended = WidthOf(run.Shell.Find(GpeditExtendedTabId));
            double tabStandard = WidthOf(run.Shell.Find(GpeditStandardTabId));
            string screenshot = visualDir is null
                ? string.Empty
                : WindowCapture.SaveArtifact("text-scale.gpedit." + label, hwnd, Path.Combine(visualDir, "gpedit-" + label + ".png"));
            return new GroupPolicyMeasure(scaleValue, dpi, row, menuBar, statusBar, tabExtended, tabStandard, screenshot);
        }
        finally
        {
            Environment.SetEnvironmentVariable(TextScaleVariable, previous);
        }
    }

    private static string PrepareVisualDir(E2EConfig config)
    {
        string visualDir = Path.Combine(config.ArtifactsDir, "visual", "text-scale");
        Directory.CreateDirectory(visualDir);
        return visualDir;
    }

    private static AutomationElement? FirstTreeRow(AppSession session) =>
        ControlTestSupport.Rows(session, ControlTestSupport.TreeControl, ControlType.TreeItem).FirstOrDefault();

    /// <summary>Selects HKEY_CURRENT_USER\Console with the keyboard, the same walk ThemeTests uses.</summary>
    private static bool NavigateToConsole(AppSession session)
    {
        for (int step = 0; step < 400; step++)
        {
            AutomationElement[] rows = ControlTestSupport.Rows(session, ControlTestSupport.TreeControl, ControlType.TreeItem);
            AutomationElement? selected = rows.FirstOrDefault(ControlTestSupport.IsSelected);
            string selectedName = ControlTestSupport.SafeName(selected);
            if (string.Equals(selectedName, ConsoleKey, StringComparison.Ordinal))
            {
                return true;
            }

            bool consoleVisible = rows.Any(row => string.Equals(ControlTestSupport.SafeName(row), ConsoleKey, StringComparison.Ordinal));
            if (string.Equals(selectedName, HkcuKey, StringComparison.Ordinal) && !consoleVisible)
            {
                session.SendKeys("Right");
            }
            else
            {
                session.SendKeys("Down");
            }

            Thread.Sleep(80);
        }

        return false;
    }

    private static (int Width, int Height) ClientSize(IntPtr hwnd)
    {
        if (!GetClientRect(hwnd, out NativeRect client))
        {
            return (0, 0);
        }

        return (client.Right - client.Left, client.Bottom - client.Top);
    }

    private static void WriteJson(string visualDir, string fileName, Dictionary<string, object?> values) =>
        File.WriteAllText(Path.Combine(visualDir, fileName), JsonSerializer.Serialize(values, new JsonSerializerOptions { WriteIndented = true }));

    /// <summary>
    /// Each top-level menu item must be as wide at 1.5 as its default width times 1.5, within one pixel. The item count
    /// must match, so a missing item fails the check.
    /// </summary>
    private static void CheckScaledWidths(string id, double[] defaults, double[] scaled)
    {
        bool sameCount = defaults.Length > 0 && defaults.Length == scaled.Length;
        bool pass = sameCount && defaults.Zip(scaled).All(pair => Math.Abs(pair.Second - (pair.First * Factor)) <= 1);
        string defaultText = string.Join(", ", defaults.Select(w => w.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)));
        string scaledText = string.Join(", ", scaled.Select(w => w.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)));
        E2EResults.Record(
            id,
            pass,
            $"Top-level menu item widths: default [{defaultText}] px, at 1.5 [{scaledText}] px; each must be the default times 1.5 within 1 px.");
    }

    /// <summary>
    /// Only the text of a popup item grows with the text size: the insets around it are fixed in the item template. The
    /// expected width is the fixed part plus the rest of the default width times 1.5, within two pixels (two rounded texts).
    /// </summary>
    private static void CheckPopupWidth(uint dpi, double defaultPx, double scaledPx)
    {
        double fixedPx = (PopupInsetsDip * dpi / 96.0) + (dpi == 144 ? PopupExtraPxAt144 : 0);
        double expected = fixedPx + ((defaultPx - fixedPx) * Factor);
        bool pass = defaultPx > fixedPx && Math.Abs(scaledPx - expected) <= 2;
        E2EResults.Record(
            "registry.popup.width",
            pass,
            $"File popup item width: default {defaultPx:0.#} px, at 1.5 {scaledPx:0.#} px, expected {expected:0.#} px ({fixedPx:0.#} px of insets do not grow, dpi {dpi}).");
    }

    /// <summary>A scaled measured height must equal the default measured height times 1.5, within one pixel.</summary>
    private static void CheckScaledPixels(string id, double defaultPx, double scaledPx, string what)
    {
        double expected = defaultPx * Factor;
        bool pass = defaultPx > 0 && Math.Abs(scaledPx - expected) <= 1;
        E2EResults.Record(
            id,
            pass,
            $"{what}: default {defaultPx:0.#} px, at 1.5 {scaledPx:0.#} px, expected {expected:0.#} px (tolerance 1 px).");
    }

    private static void AssertNoFailures(int checkStart, string summary)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"{summary}:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

#pragma warning disable SYSLIB1054 // This test project does not use LibraryImport for these small user32 and gdi32 calls.
    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFontW(
        int height,
        int width,
        int escapement,
        int orientation,
        int weight,
        uint italic,
        uint underline,
        uint strikeOut,
        uint charSet,
        uint outputPrecision,
        uint clipPrecision,
        uint quality,
        uint pitchAndFamily,
        string faceName);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetTextMetricsW(IntPtr hdc, [Out] byte[] metrics);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetTextExtentPoint32W(IntPtr hdc, string text, int count, out NativeSize size);
#pragma warning restore SYSLIB1054

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int Cx;
        public int Cy;
    }

    private sealed record PopupMeasure(double RowHeight, double RowWidth, double ContextRowHeight);

    private sealed record RegistryMeasure(
        string? ScaleValue,
        uint Dpi,
        double Tree,
        double List,
        double Header,
        int FindWidth,
        int FindHeight,
        double[] MenuWidths,
        PopupMeasure Popup,
        string Screenshot)
    {
        public Dictionary<string, object?> ToDictionary() => new(StringComparer.Ordinal)
        {
            ["scaleValue"] = ScaleValue,
            ["dpi"] = Dpi,
            ["popupRowPx"] = new[] { Popup.RowWidth, Popup.RowHeight },
            ["contextRowHeightPx"] = Popup.ContextRowHeight,
            ["treeRowPx"] = Tree,
            ["listRowPx"] = List,
            ["headerPx"] = Header,
            ["findClientPx"] = new[] { FindWidth, FindHeight },
            ["menuItemWidthsPx"] = MenuWidths,
            ["screenshot"] = Screenshot,
        };
    }

    private sealed record GroupPolicyMeasure(
        string? ScaleValue,
        uint Dpi,
        double Row,
        double MenuBar,
        double StatusBar,
        double TabExtended,
        double TabStandard,
        string Screenshot)
    {
        public Dictionary<string, object?> ToDictionary() => new(StringComparer.Ordinal)
        {
            ["scaleValue"] = ScaleValue,
            ["dpi"] = Dpi,
            ["listRowPx"] = Row,
            ["menuBarPx"] = MenuBar,
            ["statusBarPx"] = StatusBar,
            ["extendedTabPx"] = TabExtended,
            ["standardTabPx"] = TabStandard,
            ["screenshot"] = Screenshot,
        };
    }
}
