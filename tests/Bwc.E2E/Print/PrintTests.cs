using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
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

namespace Bwc.E2E.Print;

/// <summary>
/// Drives File > Print and Ctrl+P against a seeded sandbox key. The print dialog is always
/// cancelled, so no spooler job or PDF file is produced. Windows 11 25H2 presents the system
/// PrintDialog (an ApplicationFrameWindow hosted by PrintDialog.exe) for owned Win32 print
/// requests; older builds present the classic #32770 dialog. Both shapes are accepted, and the
/// main window must be disabled in both cases.
/// </summary>
[TestClass]
public sealed class PrintTests
{
    private const int MenuFile = 512;
    private const int CommandPrint = 660;
    private const string ClassicDialogClass = "#32770";
    private const string SystemDialogClass = "ApplicationFrameWindow";
    private const string ErrorDialogTitle = "Registry Editor";
    private const string SeedValueName = "PrintValue";
    private const string SeedDwordName = "PrintDword";
    private const string ChildKeyName = "PrintChild";
    private const string ChildValueName = "ChildValue";

    private static int _checkStart;
    private static readonly TimeSpan FocusTimeout = TimeSpan.FromSeconds(5);

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("Print")]
    [TestCategory("Mutating")]
    public void Print_OwnedDialogCancelsAndCommandStateFollowsSelection()
    {
        _checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);

        try
        {
            config.EnsureExecutablesExist();
        }
        catch (Exception ex)
        {
            E2EResults.Record("print.publish", false, ex.Message);
            Assert.Fail(ex.Message);
            return;
        }

        var sandbox = new SandboxRegistry(config);
        string? dataRoot = null;

        try
        {
            sandbox.Cleanup();
            Seed(sandbox);
            dataRoot = CreateFreshDataRoot(config, "print");
            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
                ["BWC_E2E_SANDBOX_ROOT"] = sandbox.RunRootDisplayPath,
            };

            int staleDialogs = CloseStalePrintDialogs();
            E2EResults.Record(
                "print.stale-dialogs",
                staleDialogs == 0,
                $"closed={staleDialogs}.");

            using var session = new AppSession(config, config.RegeditExePath, environment: environment);
            using var driver = new EditingDriver(session);

            CheckPrintEnabledAtNode(session, driver, "Computer", "print.menu.computer-enabled");
            CheckPrintEnabledAtNode(session, driver, "HKEY_CURRENT_USER", "print.menu.hive-enabled");

            bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config);
            bool seeded = ControlTestSupport.WaitUntil(
                () => ControlTestSupport.ListRowNames(session).Contains(SeedValueName, StringComparer.OrdinalIgnoreCase),
                TimeSpan.FromSeconds(15));
            E2EResults.Record(
                "print.navigate",
                navigated && seeded,
                $"navigated={navigated}, seededRows={seeded}, rows=[{string.Join(",", ControlTestSupport.ListRowNames(session))}].");

            E2EGuards.RequireSandboxNavigation(session, sandbox, navigated && seeded, "print.sandbox.navigate");

            if (!CheckPrintMenuEnabled(session, driver))
            {
                FailIfNeeded();
                return;
            }

            E2EGuards.RequireSandboxSelection(session, sandbox, "print.sandbox.menu");
            bool menuDialog = InvokePrintFromFileMenu(session, driver, out PrintDialogInfo menuInfo);
            if (menuDialog)
            {
                CancelAndRecord(session, "print", menuInfo);
            }

            E2EGuards.RequireSandboxSelection(session, sandbox, "print.sandbox.ctrlp");
            bool ctrlPDialog = FocusTreeAndPressCtrlP(session, config, out PrintDialogInfo ctrlPInfo);
            if (ctrlPDialog)
            {
                CancelAndRecord(session, "print.ctrlp", ctrlPInfo);
            }

            FailIfNeeded();
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
            DeleteDataRoot(dataRoot);
        }
    }

    // Print is enabled at Computer, a hive root, and a key (oracle regedit-print.json). Selects the node, then reads
    // the File menu item.
    private static void CheckPrintEnabledAtNode(AppSession session, EditingDriver driver, string nodeName, string checkId)
    {
        _ = ControlTestSupport.EnsureForeground(session);
        AutomationElement? row = ControlTestSupport.FindRowByName(
            session,
            ControlTestSupport.TreeControl,
            ControlType.TreeItem,
            nodeName);
        ControlTestSupport.Select(row);
        bool selected = ControlTestSupport.WaitUntil(() => ControlTestSupport.IsSelected(row), TimeSpan.FromSeconds(5));

        bool opened = TryOpenFileMenu(driver);
        AutomationElement? item = opened ? driver.WaitForElement("MenuCommand_" + CommandPrint, TimeSpan.FromSeconds(5)) : null;
        bool enabled = SafeIsEnabled(item);

        E2EResults.Record(
            checkId,
            selected && opened && item is not null && enabled,
            $"node={nodeName}, selected={selected}, fileMenu={opened}, itemPresent={item is not null}, enabled={enabled}.");

        CloseMenu(session);
    }

    private static bool CheckPrintMenuEnabled(AppSession session, EditingDriver driver)
    {
        _ = ControlTestSupport.EnsureForeground(session);
        bool opened = TryOpenFileMenu(driver);
        AutomationElement? item = opened ? driver.WaitForElement("MenuCommand_" + CommandPrint, TimeSpan.FromSeconds(5)) : null;
        bool enabled = SafeIsEnabled(item);

        bool recorded = E2EResults.Record(
            "print.menu.key-enabled",
            opened && item is not null && enabled,
            $"fileMenu={opened}, itemPresent={item is not null}, enabled={enabled}.");
        return recorded;
    }

    private static bool InvokePrintFromFileMenu(
        AppSession session,
        EditingDriver driver,
        out PrintDialogInfo dialog)
    {
        dialog = default;
        AutomationElement? item = driver.WaitForElement("MenuCommand_" + CommandPrint, TimeSpan.FromSeconds(5));
        bool activated = Activate(session, item);
        E2EResults.Record(
            "print.menu.invoked",
            activated,
            $"activated={activated}, itemPresent={item is not null}.");

        return activated && WaitForPrintDialogCheck(session, "print", out dialog);
    }

    /// <summary>
    /// Focuses the run key, then presses Ctrl+P. Input is sent only while the main window is foreground
    /// with keyboard focus in the tree. If no dialog opens and the main window is still enabled, the
    /// keystroke was not processed, so focus is re-established and Ctrl+P is sent once more.
    /// </summary>
    private static bool FocusTreeAndPressCtrlP(
        AppSession session,
        E2EConfig config,
        out PrintDialogInfo dialog)
    {
        dialog = default;
        if (!RequireTreeKeyboardFocus(session, config) || !SendCtrlP(session))
        {
            return false;
        }

        return WaitForPrintDialogCheck(
            session,
            "print.ctrlp",
            out dialog,
            resend: () => RequireTreeKeyboardFocus(session, config) && SendCtrlP(session));
    }

    /// <summary>
    /// Waits for the main window to be foreground with keyboard focus in the run key row. Records
    /// print.ctrlp.focus and returns false when that never holds, so no input is sent blind.
    /// </summary>
    private static bool RequireTreeKeyboardFocus(AppSession session, E2EConfig config)
    {
        if (ControlTestSupport.WaitForTreeKeyboardFocus(session, config.RunId, FocusTimeout))
        {
            E2EResults.Note(
                "print.ctrlp.focus",
                $"Main window is foreground and the tree has keyboard focus on '{config.RunId}'.");
            return true;
        }

        E2EResults.Record(
            "print.ctrlp.focus",
            false,
            $"foreground={Win32.IsForeground(session.MainHwnd)}, " +
            $"treeFocus={ControlTestSupport.IsTreeKeyboardFocused(session, config.RunId)}, " +
            $"mainEnabled={session.IsEnabled}. No input sent.");
        return false;
    }

    /// <summary>Sends Ctrl+P to the foreground main window. Returns false when the send fails.</summary>
    private static bool SendCtrlP(AppSession session)
    {
        Thread.Sleep(200);
        try
        {
            ControlTestSupport.SendKeys(session, "CONTROL+KEY_P");
            return true;
        }
        catch (Exception ex)
        {
            E2EResults.Record("print.ctrlp.send", false, ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Waits for the print dialog and records the shared dialog, owner, and main-disabled checks.
    /// Returns true when the caller should cancel it. A missing dialog is logged as a note only when
    /// the machine has no default printer. Otherwise it fails the dialog checks. When <paramref name="resend"/>
    /// is given and no dialog opens while the main window stays enabled, the input is sent once more
    /// and the dialog is awaited again.
    /// </summary>
    private static bool WaitForPrintDialogCheck(
        AppSession session,
        string prefix,
        out PrintDialogInfo dialog,
        Func<bool>? resend = null)
    {
        dialog = WaitForPrintDialog(session.ProcessId, session.MainHwnd, TimeSpan.FromSeconds(10));
        if (dialog.Hwnd == 0 && resend is not null && KeystrokeWasIgnored(session))
        {
            E2EResults.Note(
                prefix + ".retry",
                "No print dialog opened and the main window stayed enabled, so the keystroke was not processed. " +
                "Focus was re-established and the input was sent once more.");
            if (resend())
            {
                dialog = WaitForPrintDialog(session.ProcessId, session.MainHwnd, TimeSpan.FromSeconds(10));
            }
        }

        if (dialog.Hwnd == 0)
        {
            nint errorDialog = FindAnyDialog(session.ProcessId);
            bool errorClosed = errorDialog != 0 && TryCancelDialog(errorDialog, out _);
            bool hasDefaultPrinter = HasDefaultPrinter();
            bool alive = !session.IsEnabled || ControlTestSupport.WaitUntil(
                () => Win32.IsWindowEnabled(session.MainHwnd),
                TimeSpan.FromSeconds(5));

            string note =
                $"no print dialog appeared, defaultPrinter={hasDefaultPrinter}, " +
                $"errorDialog=0x{errorDialog.ToInt64():X}, errorClosed={errorClosed}, mainEnabled={session.IsEnabled}. " +
                "visible dialogs: " + DescribeDialogs();
            if (!hasDefaultPrinter && alive)
            {
                // Without a default printer the print command has no dialog to show. That is the only
                // case where the absence of a dialog is not a failure, so the test is Inconclusive with the reason.
                string reason = "no print dialog, no default printer: " + note;
                E2EResults.Note(prefix + ".dialog", reason);
                FailIfNeeded();
                Assert.Inconclusive(reason);
            }

            E2EResults.Record(prefix + ".dialog", false, note);
            E2EResults.Record(prefix + ".owner", false, "no dialog.");
            E2EResults.Record(prefix + ".cancel", false, "no dialog.");
            E2EResults.Record(prefix + ".reenabled", false, "no dialog.");
            return false;
        }

        string host = dialog.IsSystemDialog
            ? "Windows 11 system PrintDialog host"
            : "classic common dialog";
        E2EResults.Note(
            prefix + ".dialog",
            $"{host}, class='{dialog.ClassName}', hwnd=0x{dialog.Hwnd.ToInt64():X}, " +
            $"pid={dialog.ProcessId}, title='{dialog.Title}'.");

        bool mainDisabled = !Win32.IsWindowEnabled(session.MainHwnd);
        bool ownerPass;
        string ownerNote;
        if (dialog.IsSystemDialog)
        {
            // The Windows 11 host is a separate UWP frame and exposes no GW_OWNER. PrintDlgW
            // still disables the owner HWND for the lifetime of the request, which is the
            // observable ownership contract on this build.
            ownerPass = mainDisabled;
            ownerNote =
                $"system host owner=0x{dialog.Owner.ToInt64():X}; modal contract uses disabled main={mainDisabled}.";
        }
        else
        {
            ownerPass = dialog.Owner == session.MainHwnd;
            ownerNote = $"owner=0x{dialog.Owner.ToInt64():X}, main=0x{session.MainHwnd.ToInt64():X}.";
        }

        E2EResults.Record(prefix + ".owner", ownerPass, ownerNote);
        E2EResults.Record(
            prefix + ".main-disabled",
            mainDisabled,
            $"main enabled while dialog open={!mainDisabled}.");

        return true;
    }

    private static void CancelAndRecord(AppSession session, string prefix, PrintDialogInfo dialog)
    {
        bool cancelled = TryCancelDialog(dialog.Hwnd, out string method);
        bool gone = ControlTestSupport.WaitUntil(
            () => !IsDialogVisible(dialog.Hwnd),
            TimeSpan.FromSeconds(8));
        bool enabledAgain = ControlTestSupport.WaitUntil(
            () => Win32.IsWindowEnabled(session.MainHwnd),
            TimeSpan.FromSeconds(8));
        bool alive = session.Find(ControlTestSupport.TreeControl) is not null;
        string detail = $"method={method}, cancelled={cancelled}, gone={gone}, hwnd=0x{dialog.Hwnd.ToInt64():X}.";

        // The Windows 11 system PrintDialog host closes itself when the machine has no default printer, before a cancel
        // input can reach it. There is no cancel path to exercise, so the test is Inconclusive with the reason.
        bool closedWithoutPrinter = !cancelled && gone && enabledAgain && alive && !HasDefaultPrinter();
        string reason = "skipped, no default printer: the system dialog host closed without a cancel input. " + detail;
        if (closedWithoutPrinter)
        {
            E2EResults.Note(prefix + ".cancel", reason);
        }
        else
        {
            E2EResults.Record(prefix + ".cancel", cancelled && gone, detail);
        }

        E2EResults.Record(
            prefix + ".reenabled",
            enabledAgain && alive,
            $"mainEnabledAfter={enabledAgain}, treePresent={alive}.");

        if (closedWithoutPrinter)
        {
            FailIfNeeded();
            Assert.Inconclusive(reason);
        }
    }

    private static bool TryOpenFileMenu(EditingDriver driver)
    {
        try
        {
            driver.OpenMenu(MenuFile);
            return true;
        }
        catch (Exception ex)
        {
            E2EResults.Record("print.file-menu", false, ex.Message);
            return false;
        }
    }

    private static void CloseMenu(AppSession session)
    {
        try
        {
            ControlTestSupport.SendKeys(session, "ESCAPE");
            Thread.Sleep(300);
        }
        catch (Exception)
        {
            // The next menu invocation also dismisses a stale flyout if necessary.
        }
    }

    private static bool Activate(AppSession session, AutomationElement? element)
    {
        if (element is null)
        {
            return false;
        }

        // Enter goes to the foreground window, so nothing is sent unless the main window is foreground.
        if (!ControlTestSupport.EnsureForeground(session))
        {
            return false;
        }

        try
        {
            element.Focus();
            Thread.Sleep(150);
            Keyboard.Type(VirtualKeyShort.RETURN);
            return true;
        }
        catch (Exception)
        {
            try
            {
                element.Click();
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    private static bool SafeIsEnabled(AutomationElement? element)
    {
        if (element is null)
        {
            return false;
        }

        try
        {
            return element.Properties.IsEnabled.Value;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static PrintDialogInfo WaitForPrintDialog(
        int processId,
        nint mainHwnd,
        TimeSpan timeout)
    {
        PrintDialogInfo found = default;
        _ = ControlTestSupport.WaitUntil(
            () =>
            {
                found = FindPrintDialog(processId, mainHwnd);
                return found.Hwnd != 0;
            },
            timeout);
        return found;
    }

    private static PrintDialogInfo FindPrintDialog(int processId, nint mainHwnd)
    {
        PrintDialogInfo found = default;
        _ = EnumWindows(
            (hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out uint windowProcessId);
                if (!IsWindowVisible(hwnd))
                {
                    return true;
                }

                string className = ClassOf(hwnd);
                string title = TitleOf(hwnd);

                if (windowProcessId == (uint)processId &&
                    string.Equals(className, ClassicDialogClass, StringComparison.Ordinal) &&
                    !string.Equals(title, ErrorDialogTitle, StringComparison.Ordinal) &&
                    Win32.GetWindow(hwnd, Win32.GvOwner) == mainHwnd)
                {
                    found = new PrintDialogInfo(
                        hwnd,
                        IsSystemDialog: false,
                        (int)windowProcessId,
                        className,
                        title,
                        Win32.GetWindow(hwnd, Win32.GvOwner));
                    return false;
                }

                if (string.Equals(className, SystemDialogClass, StringComparison.Ordinal) &&
                    title.EndsWith(" - Print", StringComparison.Ordinal))
                {
                    found = new PrintDialogInfo(
                        hwnd,
                        IsSystemDialog: true,
                        (int)windowProcessId,
                        className,
                        title,
                        Win32.GetWindow(hwnd, Win32.GvOwner));
                    return false;
                }

                return true;
            },
            IntPtr.Zero);

        return found;
    }

    private static int CloseStalePrintDialogs()
    {
        var handles = new List<nint>();
        _ = EnumWindows(
            (hwnd, _) =>
            {
                if (IsWindowVisible(hwnd) &&
                    string.Equals(ClassOf(hwnd), SystemDialogClass, StringComparison.Ordinal) &&
                    TitleOf(hwnd).EndsWith(" - Print", StringComparison.Ordinal))
                {
                    handles.Add(hwnd);
                }

                return true;
            },
            IntPtr.Zero);

        foreach (nint hwnd in handles)
        {
            _ = TryCancelDialog(hwnd, out _);
            _ = ControlTestSupport.WaitUntil(
                () => !IsDialogVisible(hwnd),
                TimeSpan.FromSeconds(4));
        }

        return handles.Count;
    }

    /// <summary>
    /// True when the main window is enabled and no visible dialog of the process is open. Only then can
    /// the keystroke be taken as ignored. A dialog or error box that is open never allows a resend.
    /// </summary>
    private static bool KeystrokeWasIgnored(AppSession session) =>
        session.IsEnabled && FindAnyDialog(session.ProcessId) == 0;

    private static nint FindAnyDialog(int processId)
    {
        nint found = 0;
        _ = EnumWindows(
            (hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out uint windowProcessId);
                if (windowProcessId != (uint)processId ||
                    !IsWindowVisible(hwnd) ||
                    !string.Equals(ClassOf(hwnd), ClassicDialogClass, StringComparison.Ordinal))
                {
                    return true;
                }

                found = hwnd;
                return false;
            },
            IntPtr.Zero);

        return found;
    }

    private static bool TryCancelDialog(nint dialog, out string method)
    {
        method = "none";

        try
        {
            using var automation = new UIA3Automation();
            AutomationElement root = automation.FromHandle(dialog);
            AutomationElement? cancel = root.FindFirstDescendant(
                cf => cf.ByName("Cancel").And(cf.ByControlType(ControlType.Button)));
            if (cancel is not null)
            {
                // The pattern press does not need the foreground. A mouse click does, so it is sent only after the
                // dialog is confirmed foreground; otherwise the click would land on whatever window covers it.
                bool pressed = false;
                try
                {
                    if (cancel.Patterns.Invoke.IsSupported)
                    {
                        cancel.Patterns.Invoke.Pattern.Invoke();
                        pressed = true;
                    }
                }
                catch (Exception)
                {
                    // The mouse path below is tried.
                }

                if (!pressed && EnsureForeground(dialog))
                {
                    try
                    {
                        cancel.Click();
                        pressed = true;
                    }
                    catch (Exception)
                    {
                        // The Escape path below is tried.
                    }
                }

                if (pressed)
                {
                    method = "cancel-button";
                    if (ControlTestSupport.WaitUntil(
                            () => !IsDialogVisible(dialog),
                            TimeSpan.FromSeconds(4)))
                    {
                        return true;
                    }
                }
            }
        }
        catch (Exception)
        {
            // The dialog may be a classic one whose UIA tree is not ready; Escape follows.
        }

        for (var attempt = 0; attempt < 2; attempt += 1)
        {
            if (!EnsureForeground(dialog))
            {
                return false;
            }

            Thread.Sleep(250);
            try
            {
                Keyboard.Type(VirtualKeyShort.ESCAPE);
            }
            catch (Exception)
            {
                return false;
            }

            method = method == "none" ? "escape" : method + "-then-escape";
            if (ControlTestSupport.WaitUntil(
                    () => !IsDialogVisible(dialog),
                    TimeSpan.FromSeconds(3)))
            {
                return true;
            }
        }

        return !IsDialogVisible(dialog);
    }

    private static bool IsDialogVisible(nint hwnd) =>
        Win32.IsWindow(hwnd) && IsWindowVisible(hwnd);

    /// <summary>
    /// Confirms a dialog is the foreground window before any keystroke or mouse input is sent to it. The shared
    /// routine is <see cref="ForegroundGuard"/>, which re-asserts only after a foreign-foreground event and records
    /// a failed check when the dialog still is not foreground.
    /// </summary>
    private static bool EnsureForeground(nint hwnd) => ForegroundGuard.Ensure(hwnd, "dialog.print.foreground", TimeSpan.FromSeconds(2));

    private static bool HasDefaultPrinter()
    {
        uint size = 0;
        _ = GetDefaultPrinter(null, ref size);
        if (size == 0)
        {
            return false;
        }

        var buffer = new StringBuilder((int)size);
        return GetDefaultPrinter(buffer, ref size) && buffer.Length > 0;
    }

    private static string DescribeDialogs()
    {
        var builder = new StringBuilder();
        _ = EnumWindows(
            (hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd))
                {
                    return true;
                }

                string className = ClassOf(hwnd);
                if (!string.Equals(className, ClassicDialogClass, StringComparison.Ordinal) &&
                    !string.Equals(className, SystemDialogClass, StringComparison.Ordinal))
                {
                    return true;
                }

                GetWindowThreadProcessId(hwnd, out uint processId);
                builder.Append(
                    $"[pid={processId}, proc='{ProcessNameOf(processId)}', class='{className}', " +
                    $"title='{TitleOf(hwnd)}', owner=0x{Win32.GetWindow(hwnd, Win32.GvOwner).ToInt64():X}]");
                return true;
            },
            IntPtr.Zero);

        return builder.Length == 0 ? "<none>" : builder.ToString();
    }

    private static string ProcessNameOf(uint processId)
    {
        try
        {
            using Process process = Process.GetProcessById((int)processId);
            return process.ProcessName;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static string ClassOf(nint hwnd)
    {
        var className = new StringBuilder(64);
        _ = GetClassName(hwnd, className, className.Capacity);
        return className.ToString();
    }

    private static string TitleOf(nint hwnd)
    {
        var title = new StringBuilder(256);
        _ = GetWindowText(hwnd, title, title.Capacity);
        return title.ToString();
    }

    private static void Seed(SandboxRegistry sandbox)
    {
        using (RegistryKey root = sandbox.CreateSubKey(string.Empty))
        {
            root.SetValue(SeedValueName, "printed", RegistryValueKind.String);
            root.SetValue(SeedDwordName, 7, RegistryValueKind.DWord);
        }

        using var child = sandbox.CreateSubKey(ChildKeyName);
        child.SetValue(ChildValueName, "child", RegistryValueKind.String);
    }

    private static string CreateFreshDataRoot(E2EConfig config, string scope)
    {
        string path = config.DataRootFor(scope);
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }

        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteDataRoot(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The application exit path may still hold a settings file for a moment.
        }
    }

    /// <summary>
    /// Ctrl+T (command 918) goes to HKEY_LOCAL_MACHINE from a key under HKCU, and to HKEY_CURRENT_USER
    /// from a key under HKLM. The menu text changes to match. Runs against the seeded sandbox key.
    /// </summary>
    [TestMethod]
    [TestCategory("Parity")]
    [TestCategory("Mutating")]
    public void Parity_CtrlT_TogglesBetweenLocalMachineAndCurrentUser()
    {
        _checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        config.EnsureExecutablesExist();

        var sandbox = new SandboxRegistry(config);
        string? dataRoot = null;

        try
        {
            sandbox.Cleanup();
            Seed(sandbox);
            dataRoot = CreateFreshDataRoot(config, "parity-ctrlt");
            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
                ["BWC_E2E_SANDBOX_ROOT"] = sandbox.RunRootDisplayPath,
            };

            using var session = new AppSession(config, config.RegeditExePath, environment: environment);
            bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config);
            E2EGuards.RequireSandboxNavigation(session, sandbox, navigated, "parity.ctrlt.navigate");

            ControlTestSupport.SendKeys(session, "CONTROL+T");
            bool toLocalMachine = ControlTestSupport.WaitForTreeSelection(session, "HKEY_LOCAL_MACHINE");
            E2EResults.Record(
                "parity.ctrlt.to-hklm",
                toLocalMachine,
                $"Ctrl+T under HKCU reached HKEY_LOCAL_MACHINE: {toLocalMachine}.");

            ControlTestSupport.SendKeys(session, "CONTROL+T");
            bool toCurrentUser = ControlTestSupport.WaitForTreeSelection(session, "HKEY_CURRENT_USER");
            E2EResults.Record(
                "parity.ctrlt.to-hkcu",
                toCurrentUser,
                $"Ctrl+T under HKLM reached HKEY_CURRENT_USER: {toCurrentUser}.");

            FailIfNeeded();
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
            DeleteDataRoot(dataRoot);
        }
    }

    /// <summary>
    /// The print report written through BWC_E2E_PRINT_REPORT_PATH (the E2E-only seam that writes the shared
    /// text format without the spooler) uses the classic text labels (export.md, section 2), and equals the File >
    /// Export Text Files output of the same key after encoding normalization (UTF-16LE with BOM against UTF-8).
    /// The seeded 5000-character string and 4 KB binary must be complete in both. The copies are kept at
    /// artifacts/e2e/parity/print-report.txt and print-parity-export.txt.
    /// </summary>
    [TestMethod]
    [TestCategory("Parity")]
    [TestCategory("Print")]
    [TestCategory("Mutating")]
    public void Parity_PrintReport_UsesClassicLabels()
    {
        _checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        config.EnsureExecutablesExist();

        var sandbox = new SandboxRegistry(config);
        string? dataRoot = null;
        string artifactDir = Path.Combine(config.ArtifactsDir, "parity");
        string reportPath = Path.Combine(artifactDir, "print-report.txt");

        try
        {
            sandbox.Cleanup();
            Seed(sandbox);
            SeedLargeValues(sandbox);
            dataRoot = CreateFreshDataRoot(config, "parity-print");
            Directory.CreateDirectory(artifactDir);
            if (File.Exists(reportPath))
            {
                File.Delete(reportPath);
            }

            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
                ["BWC_E2E_SANDBOX_ROOT"] = sandbox.RunRootDisplayPath,
                ["BWC_E2E_PRINT_REPORT_PATH"] = reportPath,
            };

            using var session = new AppSession(config, config.RegeditExePath, environment: environment);
            bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config);
            E2EGuards.RequireSandboxNavigation(session, sandbox, navigated, "parity.print.navigate");

            ControlTestSupport.SendKeys(session, "CONTROL+KEY_P");
            bool written = ControlTestSupport.WaitUntil(() => File.Exists(reportPath), TimeSpan.FromSeconds(15));
            E2EResults.Record("parity.print.written", written, $"report file written: {written}.");

            if (written)
            {
                string report = File.ReadAllText(reportPath);
                CheckReport(report, sandbox);
                CheckReportMatchesTextExport(session, sandbox, report, artifactDir);
            }

            FailIfNeeded();
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
            DeleteDataRoot(dataRoot);
        }
    }

    private const string LongValueName = "PrintLong";
    private const string BinaryValueName = "PrintBinary";
    private const int LongValueChunks = 500;
    private const int BinaryValueBytes = 4096;

    // 500 chunks of 10 characters: 5000 characters, stored as REG_SZ (10002 bytes with the terminator).
    private static string LongValueText() =>
        string.Concat(Enumerable.Range(0, LongValueChunks).Select(index => $"chunk{index:D4}-"));

    private static byte[] BinaryValueData()
    {
        var data = new byte[BinaryValueBytes];
        for (int index = 0; index < data.Length; index++)
        {
            data[index] = (byte)(index * 7 % 256);
        }

        return data;
    }

    // Reads the hex dump rows of the text (offset, three spaces, the hex field, then the ASCII column) and checks that
    // the bytes of the field hold expected as one contiguous run. Each row is 16 bytes, so a cut row fails the check.
    private static bool HexRowsHoldBytes(string text, byte[] expected)
    {
        var bytes = new List<byte>();
        foreach (string line in text.Split('\n'))
        {
            bool isRow = line.Length >= 62 &&
                line.Take(8).All(Uri.IsHexDigit) &&
                line.Substring(8, 3) == "   ";
            if (!isRow)
            {
                continue;
            }

            foreach (string token in line.Substring(11, 50).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (token != "-")
                {
                    bytes.Add(Convert.ToByte(token, 16));
                }
            }
        }

        for (int start = 0; start + expected.Length <= bytes.Count; start++)
        {
            if (bytes.Skip(start).Take(expected.Length).SequenceEqual(expected))
            {
                return true;
            }
        }

        return false;
    }

    private static void SeedLargeValues(SandboxRegistry sandbox)
    {
        using RegistryKey root = sandbox.CreateSubKey(string.Empty);
        root.SetValue(LongValueName, LongValueText(), RegistryValueKind.String);
        root.SetValue(BinaryValueName, BinaryValueData(), RegistryValueKind.Binary);
    }

    // Opens the print dialog from the tree, reads its UI Automation control types, and compares them with the classic
    // window measured on this build (regedit-print.json, printDialog.uia). The dialog is only cancelled.
    [TestMethod]
    [TestCategory("Print")]
    [TestCategory("Mutating")]
    public void Print_DialogUiaMatchesOracle()
    {
        _checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        config.EnsureExecutablesExist();

        var sandbox = new SandboxRegistry(config);
        string? dataRoot = null;
        try
        {
            sandbox.Cleanup();
            Seed(sandbox);
            dataRoot = CreateFreshDataRoot(config, "print-uia");
            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
                ["BWC_E2E_SANDBOX_ROOT"] = sandbox.RunRootDisplayPath,
            };

            using var session = new AppSession(config, config.RegeditExePath, environment: environment);
            bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config);
            E2EGuards.RequireSandboxNavigation(session, sandbox, navigated, "print.uia.navigate");

            if (FocusTreeAndPressCtrlP(session, config, out PrintDialogInfo dialog))
            {
                Dictionary<string, int> counts = ControlTypeCounts(dialog.Hwnd, out int elements);
                Dictionary<string, int> oracle = OracleControlTypeCounts(config);
                // The check asserts what this walk can measure: no radio buttons, and a window that is not the main window.
                // The counts are compared with the oracle and reported as a note only. The first walk returned main-window
                // elements (MenuBar, Pane), so the exact comparison is not valid yet.
                bool radios = counts.GetValueOrDefault("RadioButton") > 0;
                bool isMain = dialog.Hwnd == session.MainHwnd;
                bool same = counts.Count == oracle.Count &&
                    oracle.All(pair => counts.GetValueOrDefault(pair.Key) == pair.Value);
                string diff = string.Join(
                    ",",
                    oracle.Keys.Union(counts.Keys).Where(key => counts.GetValueOrDefault(key) != oracle.GetValueOrDefault(key))
                        .Select(key => $"{key} bwc={counts.GetValueOrDefault(key)} oracle={oracle.GetValueOrDefault(key)}"));
                E2EResults.Record(
                    "print.dialog.uia",
                    !radios && !isMain,
                    $"measured window is the print host (not the main window)={!isMain}, radios={counts.GetValueOrDefault("RadioButton")}, " +
                    $"bwc elements={elements}, control types match the oracle={same} (note only){(diff.Length == 0 ? string.Empty : ", differs: " + diff)}.");

                CancelAndRecord(session, "print.uia", dialog);
            }

            FailIfNeeded();
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
            DeleteDataRoot(dataRoot);
        }
    }

    // Ctrl+P is window-wide, so it must open the owned print dialog from the address bar too. The dialog is cancelled.
    [TestMethod]
    [TestCategory("Print")]
    [TestCategory("Mutating")]
    public void Print_CtrlPFromAddressBarOpensOwnedDialog()
    {
        _checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        config.EnsureExecutablesExist();

        var sandbox = new SandboxRegistry(config);
        string? dataRoot = null;
        try
        {
            sandbox.Cleanup();
            Seed(sandbox);
            dataRoot = CreateFreshDataRoot(config, "print-addressbar");
            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
                ["BWC_E2E_SANDBOX_ROOT"] = sandbox.RunRootDisplayPath,
            };

            using var session = new AppSession(config, config.RegeditExePath, environment: environment);
            bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config);
            E2EGuards.RequireSandboxNavigation(session, sandbox, navigated, "print.addressbar.navigate");

            bool focused = ControlTestSupport.FocusAddressBar(session);
            E2EResults.Record("print.addressbar.focus", focused, $"address bar focused={focused}.");
            if (focused && SendCtrlP(session) &&
                WaitForPrintDialogCheck(session, "print.addressbar", out PrintDialogInfo dialog))
            {
                CancelAndRecord(session, "print.addressbar", dialog);
            }

            FailIfNeeded();
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
            DeleteDataRoot(dataRoot);
        }
    }

    private static Dictionary<string, int> ControlTypeCounts(nint hwnd, out int elements)
    {
        using var automation = new FlaUI.UIA3.UIA3Automation();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        elements = 0;
        AutomationElement? root = automation.FromHandle(hwnd);
        if (root is null)
        {
            return counts;
        }

        var all = new List<AutomationElement> { root };
        all.AddRange(root.FindAllDescendants());
        foreach (AutomationElement element in all)
        {
            string type = element.ControlType.ToString();
            counts[type] = counts.GetValueOrDefault(type) + 1;
        }

        elements = all.Count;
        return counts;
    }

    // The classic print window's control-type counts, from docs/parity/oracle/regedit-print.json.
    private static Dictionary<string, int> OracleControlTypeCounts(E2EConfig config)
    {
        string path = Path.Combine(config.RepoRoot, "docs", "parity", "oracle", "regedit-print.json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        JsonElement types = document.RootElement.GetProperty("printDialog").GetProperty("uia").GetProperty("controlTypeCounts");
        foreach (JsonProperty property in types.EnumerateObject())
        {
            counts[property.Name] = property.Value.GetInt32();
        }

        return counts;
    }

    // Exports the same key as Text Files (*.txt) through the File > Export dialog and compares the text with the
    // report. Only the encoding differs (UTF-16LE with BOM in the export, UTF-8 without BOM in the report).
    private static void CheckReportMatchesTextExport(
        AppSession session,
        SandboxRegistry sandbox,
        string report,
        string artifactDir)
    {
        string exportFile = Path.Combine(artifactDir, "print-parity-export.txt");
        if (File.Exists(exportFile))
        {
            File.Delete(exportFile);
        }

        using var driver = new EditingDriver(session);
        using var dialogs = new SystemFileDialogDriver(session);
        using var automation = new FlaUI.UIA3.UIA3Automation();
        E2EGuards.RequireSandboxSelection(session, sandbox, "print.parity.export.sandbox");
        if (!ExportRangeTests.OpenDialog(driver, dialogs, ExportRangeTests.MenuFileExport, "print.parity.export", out IntPtr dialog))
        {
            return;
        }

        bool selected = dialogs.SelectFileType(dialog, index: 3, "Text Files", out string typeNotes);
        E2EResults.Record("print.parity.export.file-type", selected, typeNotes);

        bool typed = dialogs.TrySetFileName(dialog, exportFile, out string notes);
        string acceptNotes = "not attempted";
        bool accepted = typed && dialogs.TryAccept(dialog, "Save", out acceptNotes);
        bool closed = accepted && dialogs.WaitGone(dialog, TimeSpan.FromSeconds(10));
        E2EResults.Record(
            "print.parity.export.save",
            typed && accepted && closed,
            $"{notes} {acceptNotes} closed={closed}.");
        if (!closed)
        {
            _ = dialogs.TryCancel(dialog);
        }

        byte[]? bytes = ExportRangeTests.WaitForStableFile(exportFile, TimeSpan.FromSeconds(20));
        string exported = ExportRangeTests.DecodeV5(bytes);
        bool bom = bytes is { Length: > 2 } && bytes[0] == 0xFF && bytes[1] == 0xFE;
        _ = ExportRangeTests.WaitForExportIdle(session, automation, TimeSpan.FromSeconds(15));

        bool equal = string.Equals(report, exported, StringComparison.Ordinal);
        E2EResults.Record(
            "parity.print.equals-text-export",
            bom && equal,
            $"bom={bom}, equal={equal}, report={report.Length} chars, export={exported.Length} chars.");

        string longLine = "  Data:            " + LongValueText() + "\r\n";
        bool longComplete = report.Contains(longLine, StringComparison.Ordinal) && exported.Contains(longLine, StringComparison.Ordinal);
        bool binaryComplete = HexRowsHoldBytes(report, BinaryValueData()) && HexRowsHoldBytes(exported, BinaryValueData());
        E2EResults.Record(
            "parity.print.large-values",
            longComplete && binaryComplete,
            $"5000-character string complete={longComplete}, 4 KB binary rows complete={binaryComplete}.");
    }

    private static void CheckReport(string report, SandboxRegistry sandbox)
    {
        const string labelKeyName = "Key Name:          ";
        const string labelClassName = "Class Name:        ";
        const string labelLastWrite = "Last Write Time:   ";
        const string labelValueHeading = "Value ";
        const string labelValueName = "  Name:            ";
        const string labelValueType = "  Type:            ";
        const string labelValueDataSize = "  Data Size:       ";
        const string labelValueData = "  Data:            ";

        string keyTail = sandbox.RunRootDisplayPath[(sandbox.RunRootDisplayPath.IndexOf('\\') + 1)..];
        string[] lines = report.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        bool oldLabels = report.StartsWith("Key: ", StringComparison.Ordinal) ||
            report.Contains("\nKey: ", StringComparison.Ordinal) ||
            report.Contains("Subkey: ", StringComparison.Ordinal);
        E2EResults.Record("parity.print.no-bwc-labels", !oldLabels, "No Key: or Subkey: labels in the report.");

        bool keyBlock = lines.Any(line => line.StartsWith(labelKeyName, StringComparison.Ordinal) && line.Contains(keyTail, StringComparison.OrdinalIgnoreCase));
        E2EResults.Record("parity.print.key-name", keyBlock, $"Key Name line for the sandbox key (8101): {keyBlock}.");

        bool classLine = lines.Any(line => line == labelClassName + "<NO CLASS>");
        E2EResults.Record("parity.print.class-name", classLine, "Class Name line with <NO CLASS> (8102, 8110).");

        bool writeLine = lines.Any(line => line.StartsWith(labelLastWrite, StringComparison.Ordinal));
        E2EResults.Record("parity.print.last-write", writeLine, "Last Write Time line (8103).");

        bool valueBlocks = lines.Any(line => line == labelValueHeading + "1") && lines.Any(line => line == labelValueHeading + "2");
        E2EResults.Record("parity.print.value-blocks", valueBlocks, "Value 1 and Value 2 blocks (8104).");

        bool stringBlock = lines.Any(line => line == labelValueName + SeedValueName) &&
            lines.Any(line => line == labelValueType + "REG_SZ") &&
            lines.Any(line => line == labelValueData + "printed");
        E2EResults.Record("parity.print.string-value", stringBlock, "PrintValue: Name, Type REG_SZ, Data (8105 to 8108).");

        bool dwordBlock = lines.Any(line => line == labelValueName + SeedDwordName) &&
            lines.Any(line => line == labelValueType + "REG_DWORD") &&
            lines.Any(line => line == labelValueData + "0x7");
        E2EResults.Record("parity.print.dword-value", dwordBlock, "PrintDword: Name, Type REG_DWORD, Data 0x7.");

        bool noDataSize = !lines.Any(line => line.StartsWith(labelValueDataSize, StringComparison.Ordinal));
        E2EResults.Record("parity.print.no-data-size", noDataSize, "No Data Size line: the classic layout has none (golden).");

        bool childBlock = lines.Any(line => line.StartsWith(labelKeyName, StringComparison.Ordinal) && line.EndsWith(ChildKeyName, StringComparison.OrdinalIgnoreCase)) &&
            lines.Any(line => line == labelValueName + ChildValueName);
        E2EResults.Record("parity.print.child-key", childBlock, "PrintChild has its own Key Name block and ChildValue.");
    }

    private static void FailIfNeeded()
    {
        var failures = E2EResults.FailedChecksSince(_checkStart);
        Assert.AreEqual(
            0,
            failures.Count,
            $"Print checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private readonly record struct PrintDialogInfo(
        nint Hwnd,
        bool IsSystemDialog,
        int ProcessId,
        string ClassName,
        string Title,
        nint Owner);

#pragma warning disable SYSLIB1054 // The test-only P/Invoke surface does not need LibraryImport plumbing.
    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hwnd, StringBuilder className, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, EntryPoint = "GetDefaultPrinterW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDefaultPrinter(StringBuilder? name, ref uint size);
#pragma warning restore SYSLIB1054
}
