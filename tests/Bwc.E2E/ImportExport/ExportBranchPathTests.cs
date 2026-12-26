using System.Security.AccessControl;
using Bwc.E2E.Controls;
using Bwc.E2E.Dialogs;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Bwc.E2E.ImportExport;

/// <summary>
/// The Export save dialog's branch path edit (classic control 1282, DLG-001, DLG-002, BEH-021). The edit is
/// prefilled with the selected key in the classic form, it stays enabled whichever range is chosen, a missing
/// key is refused with RT_STRING 148 while the dialog stays open, and a typed key that exists is the
/// key exported, not the tree selection. The test is mutating and runs only on the e2e flavor.
/// </summary>
[TestClass]
public sealed class ExportBranchPathTests
{
    private const int MenuFile = 512;
    private const int MenuFileExport = 659;
    private const string AlphaName = "AlphaString";
    private const string AlphaData = "alpha";
    private const string BranchChildName = "BranchTarget";
    private const string BranchMarkerName = "Marker";
    private const string BranchMarkerData = "branch-target";
    private const string ClassicMissingBranch =
        "The selected branch does not exist. Make sure that the correct path is given.";

    // RT_STRING 301 is the caption used until the oracle measures the caption of the RT_STRING 148 box (OQ-15).
    private const string ClassicExportTitle = "Export Registry File";

    private static readonly TimeSpan UiTimeout = TimeSpan.FromSeconds(15);

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("ImportExport")]
    [TestCategory("Mutating")]
    public void ExportDialogs_BranchPathEditRefusesMissingKey()
    {
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        config.EnsureExecutablesExist();

        var sandbox = new SandboxRegistry(config);
        string tempDir = Path.Combine(config.ArtifactsDir, "import-export", config.RunId, "branch-path");
        try
        {
            sandbox.Cleanup();
            Directory.CreateDirectory(tempDir);
            Seed(sandbox);

            using var session = StartApp(config, sandbox, "export-branch-refuse");
            using var driver = new EditingDriver(session);
            using var dialogs = new SystemFileDialogDriver(session);
            using var automation = new UIA3Automation();

            NavigateToRunRoot(session, config, sandbox, "branch.refuse");
            IntPtr dialog = OpenFileCommand(driver, dialogs, MenuFileExport, "branch.refuse");
            if (dialog == IntPtr.Zero)
            {
                FailIfNeeded(checkStart);
                return;
            }

            CheckPrefillAndRadios(dialogs, dialog, sandbox, "branch.refuse");
            AutomationElement? edit = WaitForBranchEdit(dialogs, dialog);
            string missing = RunRootClassicPath(sandbox) + @"\DoesNotExist";
            string typedBack = "(not typed)";
            bool typed = edit is not null && dialogs.TrySetEditText(dialog, edit, missing, out typedBack);
            E2EResults.Record(
                "branch.refuse.typed",
                typed,
                $"typed '{missing}', edit reads '{(edit is null ? "(no edit)" : typedBack)}'.");

            string missingFile = Path.Combine(tempDir, "missing.reg");
            string nameNotes = "not attempted";
            string acceptNotes = "not attempted";
            bool named = typed && dialogs.TrySetFileName(dialog, missingFile, out nameNotes);
            bool accepted = named && dialogs.TryAccept(dialog, "Save", out acceptNotes);
            E2EResults.Record("branch.refuse.save", accepted, $"{nameNotes} {acceptNotes}");

            AutomationElement? error = null;
            _ = ControlTestSupport.WaitUntil(
                () => (error = dialogs.FindProcessElement("DialogErrorText")) is not null,
                TimeSpan.FromSeconds(10));
            string errorText = error is null ? string.Empty : ReadText(error);
            string errorCaption = error is null ? string.Empty : ControlTestSupport.SafeName(ClassicDialogTests.WindowOf(error));
            E2EResults.Record(
                "branch.refuse.message",
                error is not null &&
                    string.Equals(errorText, ClassicMissingBranch, StringComparison.Ordinal) &&
                    string.Equals(errorCaption, ClassicExportTitle, StringComparison.Ordinal),
                $"text='{errorText}' (expected '{ClassicMissingBranch}'), caption='{errorCaption}' " +
                $"(expected '{ClassicExportTitle}' until OQ-15 is measured).");

            bool stillOpen = Win32.IsWindow(dialog);
            E2EResults.Record(
                "branch.refuse.dialog-open",
                stillOpen && !File.Exists(missingFile),
                $"file dialog still open={stillOpen}, nothing written={!File.Exists(missingFile)}.");

            bool dismissed = error is not null && driver.DismissErrorBox();
            bool openAfterDismiss = Win32.IsWindow(dialog);
            E2EResults.Record(
                "branch.refuse.after-dismiss",
                dismissed && openAfterDismiss,
                $"error dismissed={dismissed}, file dialog still open={openAfterDismiss}.");

            bool cancelled = dialogs.TryCancel(dialog);
            E2EResults.Record(
                "branch.refuse.cancel",
                cancelled && !File.Exists(missingFile),
                $"cancelled={cancelled}, nothing written={!File.Exists(missingFile)}.");

            FailIfNeeded(checkStart);
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
        }
    }

    [TestMethod]
    [TestCategory("ImportExport")]
    [TestCategory("Mutating")]
    public void ExportDialogs_BranchPathEditExportsTheTypedKey()
    {
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        config.EnsureExecutablesExist();

        var sandbox = new SandboxRegistry(config);
        string tempDir = Path.Combine(config.ArtifactsDir, "import-export", config.RunId, "branch-path");
        try
        {
            sandbox.Cleanup();
            Directory.CreateDirectory(tempDir);
            Seed(sandbox);

            using var session = StartApp(config, sandbox, "export-branch-typed");
            using var driver = new EditingDriver(session);
            using var dialogs = new SystemFileDialogDriver(session);
            using var automation = new UIA3Automation();

            NavigateToRunRoot(session, config, sandbox, "branch.typed");
            IntPtr dialog = OpenFileCommand(driver, dialogs, MenuFileExport, "branch.typed");
            if (dialog == IntPtr.Zero)
            {
                FailIfNeeded(checkStart);
                return;
            }

            // The tree selection is the run root. The typed key is the child, so only the child may be exported.
            string typedKey = RunRootClassicPath(sandbox) + @"\" + BranchChildName;
            AutomationElement? edit = WaitForBranchEdit(dialogs, dialog);
            string typedBack = "(not typed)";
            bool typed = edit is not null && dialogs.TrySetEditText(dialog, edit, typedKey, out typedBack);
            E2EResults.Record("branch.typed.edit", typed, $"typed '{typedKey}', edit reads '{typedBack}'.");

            string exportFile = Path.Combine(tempDir, "typed-branch.reg");
            string nameNotes = "not attempted";
            string acceptNotes = "not attempted";
            bool named = typed && dialogs.TrySetFileName(dialog, exportFile, out nameNotes);
            bool accepted = named && dialogs.TryAccept(dialog, "Save", out acceptNotes);
            bool closed = accepted && dialogs.WaitGone(dialog, TimeSpan.FromSeconds(15));
            E2EResults.Record("branch.typed.save", closed, $"{nameNotes} {acceptNotes} closed={closed}.");
            if (!closed)
            {
                _ = dialogs.TryCancel(dialog);
            }

            string text = ControlTestSupport.WaitUntil(() => File.Exists(exportFile), TimeSpan.FromSeconds(20))
                ? File.ReadAllText(exportFile)
                : string.Empty;
            bool exportedChild = text.Contains("[" + typedKey + "]", StringComparison.OrdinalIgnoreCase) &&
                text.Contains("\"" + BranchMarkerName + "\"=\"" + BranchMarkerData + "\"", StringComparison.Ordinal);
            bool notRootTree = !text.Contains("\"" + AlphaName + "\"=\"" + AlphaData + "\"", StringComparison.Ordinal);
            E2EResults.Record(
                "branch.typed.exports-typed-key",
                exportedChild && notRootTree,
                $"file has the typed key={exportedChild}, file has no tree-selection value={notRootTree}, bytes={text.Length}.");

            // The file is moved before the export progress dialog's 700 ms minimum ends, so the test waits
            // for that dialog to close instead of letting teardown race its modal loop.
            bool mainLive = Win32.IsWindow(session.MainHwnd);
            bool idle = ExportRangeTests.WaitForExportIdle(session, automation, TimeSpan.FromSeconds(15));
            E2EResults.Record(
                "branch.typed.idle",
                mainLive && idle,
                $"main window live={mainLive}, no export progress and main enabled={idle}, file exists={File.Exists(exportFile)}.");

            FailIfNeeded(checkStart);
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
        }
    }

    [TestMethod]
    [TestCategory("ImportExport")]
    [TestCategory("Mutating")]
    public void ExportDialogs_SelectedBranchPreservesTrailingSpaceInSelectedKey()
    {
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        config.EnsureExecutablesExist();

        var sandbox = new SandboxRegistry(config);
        string tempDir = Path.Combine(config.ArtifactsDir, "import-export", config.RunId, "branch-exact-name");
        string exportFile = Path.Combine(tempDir, "selected-spaced-branch.reg");
        string spacedPath = RunRootClassicPath(sandbox) + @"\Profile ";
        try
        {
            sandbox.Cleanup();
            Directory.CreateDirectory(tempDir);
            Seed(sandbox);
            sandbox.SetString("Profile", "Marker", "unspaced-sibling");
            sandbox.SetString("Profile ", "Marker", "spaced-selected-key");

            using var session = StartApp(config, sandbox, "export-branch-exact-name");
            using var driver = new EditingDriver(session);
            using var dialogs = new SystemFileDialogDriver(session);
            using var automation = new UIA3Automation();

            bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config);
            if (navigated)
            {
                // Select the exact spaced tree row. Address-bar navigation trims the submitted path at its
                // command boundary, which would make this setup exercise navigation normalization instead.
                ControlTestSupport.SendKeys(session, "Right");
            }

            bool spacedRowVisible = navigated && ControlTestSupport.WaitForTreeRow(session, "Profile ", UiTimeout);
            AutomationElement? spacedRow = spacedRowVisible
                ? ControlTestSupport.FindRowByName(session, ControlTestSupport.TreeControl, ControlType.TreeItem, "Profile ")
                : null;
            if (spacedRow is not null)
            {
                ControlTestSupport.Select(spacedRow);
            }

            bool selected = spacedRow is not null && ControlTestSupport.WaitForTreeSelection(session, "Profile ", UiTimeout);
            bool markerListed = ControlTestSupport.ListRowNames(session).Contains("Marker", StringComparer.OrdinalIgnoreCase);
            E2EResults.Record(
                "branch.exact-name.selected",
                navigated && selected && markerListed,
                $"navigated={navigated}, selected spaced key={selected}, marker listed={markerListed}, address='{session.WaitForText("AddressBar", spacedPath, TimeSpan.FromMilliseconds(500)) ?? "(unavailable)"}'.");
            E2EGuards.RequireSandboxSelection(session, sandbox, "branch.exact-name.sandbox");

            IntPtr dialog = OpenFileCommand(driver, dialogs, MenuFileExport, "branch.exact-name");
            AutomationElement? edit = dialog == IntPtr.Zero ? null : WaitForBranchEdit(dialogs, dialog);
            string prefilled = edit is null ? "(no edit)" : ReadEditValue(edit);
            bool exactPrefill = string.Equals(prefilled, spacedPath, StringComparison.Ordinal);
            E2EResults.Record(
                "branch.exact-name.prefill",
                exactPrefill,
                $"branch edit='{prefilled}', expected exact selected path='{spacedPath}'.");

            string nameNotes = "not attempted";
            string acceptNotes = "not attempted";
            bool named = dialog != IntPtr.Zero && exactPrefill && dialogs.TrySetFileName(dialog, exportFile, out nameNotes);
            bool accepted = named && dialogs.TryAccept(dialog, "Save", out acceptNotes);
            bool closed = accepted && dialogs.WaitGone(dialog, UiTimeout);
            E2EResults.Record("branch.exact-name.save", closed, $"{nameNotes} {acceptNotes} closed={closed}.");
            if (!closed && dialog != IntPtr.Zero)
            {
                _ = dialogs.TryCancel(dialog);
            }

            bool fileExists = ControlTestSupport.WaitUntil(
                () => File.Exists(exportFile),
                TimeSpan.FromSeconds(20));
            string text = fileExists ? File.ReadAllText(exportFile) : string.Empty;
            bool exactHeader = text.Contains("[" + spacedPath + "]", StringComparison.Ordinal);
            bool spacedMarker = text.Contains("\"Marker\"=\"spaced-selected-key\"", StringComparison.Ordinal);
            bool siblingAbsent = !text.Contains("\"Marker\"=\"unspaced-sibling\"", StringComparison.Ordinal);
            E2EResults.Record(
                "branch.exact-name.export",
                closed && fileExists && exactHeader && spacedMarker && siblingAbsent,
                $"closed={closed}, file exists={fileExists}, exact header={exactHeader}, selected marker={spacedMarker}, sibling marker absent={siblingAbsent}, bytes={text.Length}.");

            // The file is moved before the export progress dialog's 700 ms minimum ends, so the test waits
            // for that dialog to close instead of letting teardown race its modal loop.
            bool mainLive = Win32.IsWindow(session.MainHwnd);
            bool idle = ExportRangeTests.WaitForExportIdle(session, automation, TimeSpan.FromSeconds(15));
            E2EResults.Record(
                "branch.exact-name.idle",
                mainLive && idle,
                $"main window live={mainLive}, no export progress and main enabled={idle}, file exists={fileExists}.");

            FailIfNeeded(checkStart);
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
        }
    }

    /// <summary>
    /// A typed branch path that names an existing key the user cannot read (docs/failure-modes/import-export.md, "Branch
    /// path that exists but cannot be read"). The box shows the classic "cannot be opened" text for that key, the dialog
    /// stays open, and nothing is written. The deny ACE is restored in finally.
    /// </summary>
    [TestMethod]
    [TestCategory("ImportExport")]
    [TestCategory("Mutating")]
    public void ExportDialogs_BranchPathEditReportsAnUnreadableKey()
    {
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        config.EnsureExecutablesExist();

        var sandbox = new SandboxRegistry(config);
        string tempDir = Path.Combine(config.ArtifactsDir, "import-export", config.RunId, "branch-unreadable");
        RegistrySecurity? original = null;
        try
        {
            sandbox.Cleanup();
            Directory.CreateDirectory(tempDir);
            Seed(sandbox);
            // QueryValues is denied, so KEY_READ fails with access denied. READ_CONTROL and WRITE_DAC stay open, which
            // the restore needs. A deny on ReadKey would also block READ_CONTROL.
            original = sandbox.DenyCurrentUser(BranchChildName, RegistryRights.QueryValues);
            E2EResults.Record(
                "branch.unreadable.seed",
                original is not null,
                "The typed child key carries a deny-query-values ACE for the current user.");

            using var session = StartApp(config, sandbox, "export-branch-unreadable");
            using var driver = new EditingDriver(session);
            using var dialogs = new SystemFileDialogDriver(session);

            NavigateToRunRoot(session, config, sandbox, "branch.unreadable");
            IntPtr dialog = OpenFileCommand(driver, dialogs, MenuFileExport, "branch.unreadable");
            if (dialog == IntPtr.Zero)
            {
                FailIfNeeded(checkStart);
                return;
            }

            string typedKey = RunRootClassicPath(sandbox) + @"\" + BranchChildName;
            AutomationElement? edit = WaitForBranchEdit(dialogs, dialog);
            string typedBack = "(not typed)";
            bool typed = edit is not null && dialogs.TrySetEditText(dialog, edit, typedKey, out typedBack);
            E2EResults.Record(
                "branch.unreadable.typed",
                typed,
                $"typed '{typedKey}', edit reads '{(edit is null ? "(no edit)" : typedBack)}'.");

            string file = Path.Combine(tempDir, "unreadable.reg");
            string nameNotes = "not attempted";
            string acceptNotes = "not attempted";
            bool named = typed && dialogs.TrySetFileName(dialog, file, out nameNotes);
            bool accepted = named && dialogs.TryAccept(dialog, "Save", out acceptNotes);
            E2EResults.Record("branch.unreadable.save", accepted, $"{nameNotes} {acceptNotes}");

            AutomationElement? error = null;
            _ = ControlTestSupport.WaitUntil(
                () => (error = dialogs.FindProcessElement("DialogErrorText")) is not null,
                TimeSpan.FromSeconds(10));
            string errorText = error is null ? string.Empty : ReadText(error);
            E2EResults.Record(
                "branch.unreadable.message",
                error is not null &&
                    errorText.Contains("cannot be opened", StringComparison.OrdinalIgnoreCase) &&
                    errorText.Contains(BranchChildName, StringComparison.OrdinalIgnoreCase),
                $"box shown={error is not null}, text='{errorText}'.");

            bool stillOpen = Win32.IsWindow(dialog);
            E2EResults.Record(
                "branch.unreadable.dialog-open",
                stillOpen && !File.Exists(file),
                $"file dialog still open={stillOpen}, nothing written={!File.Exists(file)}.");

            bool dismissed = error is not null && driver.DismissErrorBox();
            bool cancelled = dialogs.TryCancel(dialog);
            E2EResults.Record(
                "branch.unreadable.cancel",
                dismissed && cancelled && !File.Exists(file),
                $"error dismissed={dismissed}, cancelled={cancelled}, nothing written={!File.Exists(file)}.");

            FailIfNeeded(checkStart);
        }
        finally
        {
            try
            {
                if (original is not null)
                {
                    sandbox.RestoreSecurity(BranchChildName, original);
                }
            }
            finally
            {
                ControlTestSupport.CleanupRegistry(config);
            }
        }
    }

    /// <summary>
    /// An export that passes over a subkey it cannot read (docs/failure-modes/import-export.md, section 2). The file holds
    /// the rest, a message gives the number of keys that are missing, and the log has it too.
    /// </summary>
    [TestMethod]
    [TestCategory("ImportExport")]
    [TestCategory("Mutating")]
    public void ExportDialogs_SkippedKeyIsReported()
    {
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        config.EnsureExecutablesExist();

        var sandbox = new SandboxRegistry(config);
        string tempDir = Path.Combine(config.ArtifactsDir, "import-export", config.RunId, "skipped");
        string file = Path.Combine(tempDir, "skipped.reg");
        RegistrySecurity? original = null;
        try
        {
            sandbox.Cleanup();
            Directory.CreateDirectory(tempDir);
            Seed(sandbox);
            original = sandbox.DenyCurrentUser(BranchChildName, RegistryRights.QueryValues);

            using (AppSession session = StartApp(config, sandbox, "export-skipped"))
            using (var driver = new EditingDriver(session))
            using (var dialogs = new SystemFileDialogDriver(session))
            {
                NavigateToRunRoot(session, config, sandbox, "export.skipped");
                IntPtr dialog = OpenFileCommand(driver, dialogs, MenuFileExport, "export.skipped");
                string notes = "no dialog";
                string acceptNotes = "not attempted";
                bool accepted = dialog != IntPtr.Zero &&
                    dialogs.TrySetFileName(dialog, file, out notes) &&
                    dialogs.TryAccept(dialog, "Save", out acceptNotes);
                E2EResults.Record("export.skipped.save", accepted, $"{notes} {acceptNotes}");

                bool shown = accepted && ControlTestSupport.WaitUntil(
                    () => driver.TextOf("DialogErrorText").Length > 0,
                    TimeSpan.FromSeconds(15));
                string text = shown ? driver.TextOf("DialogErrorText") : string.Empty;
                E2EResults.Record(
                    "export.skipped.message",
                    text.Contains("could not be read: 1.", StringComparison.Ordinal) && text.Contains(file, StringComparison.Ordinal),
                    $"message shown={shown}, text='{text}'.");
                if (shown)
                {
                    _ = driver.DismissErrorBox();
                }
            }

            string exported = File.Exists(file) ? File.ReadAllText(file) : string.Empty;
            E2EResults.Record(
                "export.skipped.file",
                exported.Contains("\"" + AlphaName + "\"", StringComparison.Ordinal) &&
                    !exported.Contains(BranchChildName, StringComparison.Ordinal),
                $"file has the readable value={exported.Contains(AlphaName, StringComparison.Ordinal)}, " +
                $"names the denied key={exported.Contains(BranchChildName, StringComparison.Ordinal)}.");
        }
        finally
        {
            try
            {
                if (original is not null)
                {
                    sandbox.RestoreSecurity(BranchChildName, original);
                }
            }
            finally
            {
                ControlTestSupport.CleanupRegistry(config);
            }
        }

        FailIfNeeded(checkStart);
    }

    private static AppSession StartApp(E2EConfig config, SandboxRegistry sandbox, string scope)
    {
        string dataRoot = config.DataRootFor(scope);
        if (Directory.Exists(dataRoot))
        {
            Directory.Delete(dataRoot, recursive: true);
        }

        Directory.CreateDirectory(dataRoot);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
            ["BWC_E2E_SANDBOX_ROOT"] = sandbox.RunRootDisplayPath,
        };
        return new AppSession(config, config.RegeditExePath, environment: environment);
    }

    private static void NavigateToRunRoot(AppSession session, E2EConfig config, SandboxRegistry sandbox, string checkId)
    {
        bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config);
        bool seeded = ControlTestSupport.WaitUntil(
            () => ControlTestSupport.ListRowNames(session).Contains(AlphaName, StringComparer.OrdinalIgnoreCase),
            TimeSpan.FromSeconds(15));
        E2EResults.Record(
            checkId + ".navigate",
            navigated && seeded,
            $"navigated={navigated}, seeded={seeded}, rows=[{string.Join(",", ControlTestSupport.ListRowNames(session))}].");
        E2EGuards.RequireSandboxSelection(session, sandbox, checkId + ".sandbox.selection");
    }

    /// <summary>
    /// The Selected branch edit of the export dialog. The dialog wait can return before every control of the
    /// dialog is in the UIA tree, so the lookup is repeated for up to 5 s. Null when it never shows.
    /// </summary>
    private static AutomationElement? WaitForBranchEdit(SystemFileDialogDriver dialogs, IntPtr dialog)
    {
        AutomationElement? edit = null;
        _ = ControlTestSupport.WaitUntil(() => (edit = dialogs.FindBranchEdit(dialog)) is not null, TimeSpan.FromSeconds(5));
        return edit;
    }

    private static void CheckPrefillAndRadios(SystemFileDialogDriver dialogs, IntPtr dialog, SandboxRegistry sandbox, string checkId)
    {
        string expectedPrefill = RunRootClassicPath(sandbox);
        AutomationElement? edit = WaitForBranchEdit(dialogs, dialog);
        string prefill = edit is null ? "(no edit)" : ReadEditValue(edit);
        E2EResults.Record(
            checkId + ".prefill",
            string.Equals(prefill, expectedPrefill, StringComparison.Ordinal),
            $"branch edit='{prefill}', expected the classic form '{expectedPrefill}'.");

        AutomationElement? allRadio = dialogs.FindRadio(dialog, "All");
        AutomationElement? branchRadio = dialogs.FindRadio(dialog, "Selected branch");
        bool branchSelected = dialogs.ReadRadio(branchRadio).Selected;
        E2EResults.Record(checkId + ".branch-default", branchSelected, $"Selected branch selected by default={branchSelected}.");
        bool editEnabledByDefault = SystemFileDialogDriver.IsEnabledElement(edit);
        E2EResults.Record(checkId + ".edit-enabled-default", editEnabledByDefault, $"edit enabled with Selected branch={editEnabledByDefault}.");

        bool allClicked = dialogs.ClickRadio(dialog, allRadio);
        // Classic keeps the branch edit enabled under All too (oracle export-range, after-all enabled=true).
        bool editEnabledWithAll = allClicked && ControlTestSupport.WaitUntil(
            () => SystemFileDialogDriver.IsEnabledElement(dialogs.FindBranchEdit(dialog)),
            TimeSpan.FromSeconds(3));
        E2EResults.Record(
            checkId + ".edit-enabled-with-all",
            editEnabledWithAll,
            $"clicked All={allClicked}, branch edit enabled={editEnabledWithAll} (classic: enabled).");

        bool branchClicked = dialogs.ClickRadio(dialog, dialogs.FindRadio(dialog, "Selected branch"));
        bool editEnabled = branchClicked && ControlTestSupport.WaitUntil(
            () => SystemFileDialogDriver.IsEnabledElement(dialogs.FindBranchEdit(dialog)),
            TimeSpan.FromSeconds(3));
        E2EResults.Record(checkId + ".edit-enabled-with-branch", editEnabled, $"clicked Selected branch={branchClicked}, edit enabled={editEnabled}.");
    }

    private static IntPtr OpenFileCommand(EditingDriver driver, SystemFileDialogDriver dialogs, int commandId, string checkId)
    {
        try
        {
            driver.OpenMenu(MenuFile);
        }
        catch (Exception ex)
        {
            E2EResults.Record(checkId + ".menu", false, $"File menu did not open: {ex.GetType().Name}: {ex.Message}");
            return IntPtr.Zero;
        }

        AutomationElement? command = null;
        _ = ControlTestSupport.WaitUntil(
            () => (command = dialogs.FindProcessElement("MenuCommand_" + commandId)) is not null,
            TimeSpan.FromSeconds(5));
        if (command is null)
        {
            E2EResults.Record(checkId + ".menu", false, $"command {commandId} not found.");
            return IntPtr.Zero;
        }

        command.Focus();
        Thread.Sleep(150);
        Keyboard.Type(VirtualKeyShort.RETURN);
        IntPtr dialog = dialogs.WaitForDialog(TimeSpan.FromSeconds(10));
        E2EResults.Record(checkId + ".dialog", dialog != IntPtr.Zero, $"command={commandId}, file dialog hwnd=0x{dialog.ToInt64():X}.");
        return dialog;
    }

    private static void Seed(SandboxRegistry sandbox)
    {
        sandbox.SetString(string.Empty, AlphaName, AlphaData);
        sandbox.CreateKey(BranchChildName);
        sandbox.SetString(BranchChildName, BranchMarkerName, BranchMarkerData);
    }

    /// <summary>The run root as the branch edit shows it: HKEY_CURRENT_USER and the path.</summary>
    private static string RunRootClassicPath(SandboxRegistry sandbox) => "HKEY_CURRENT_USER\\" + sandbox.RunRootPath;

    private static string ReadEditValue(AutomationElement edit)
    {
        try
        {
            return edit.Patterns.Value.IsSupported ? edit.Patterns.Value.Pattern.Value.Value ?? string.Empty : string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static string ReadText(AutomationElement element)
    {
        try
        {
            return element.Patterns.Value.IsSupported
                ? element.Patterns.Value.Pattern.Value.Value ?? string.Empty
                : element.Name ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static void FailIfNeeded(int startIndex)
    {
        var failures = E2EResults.FailedChecksSince(startIndex);
        Assert.AreEqual(
            0,
            failures.Count,
            $"Export branch path checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
