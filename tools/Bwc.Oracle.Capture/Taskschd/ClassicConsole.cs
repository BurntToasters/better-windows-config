using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Windows.Automation;
using Bwc.Oracle.Capture.Gpedit.Driver;
using Bwc.Oracle.Capture.Gpedit.Probe;

namespace Bwc.Oracle.Capture.Taskschd;

/// One classic taskschd.msc that this run started, without administrator rights. Only windows of its process get input, and
/// only that process is closed (docs/failure-modes/oracle-taskschd.md, TC-1 to TC-4, TC-7, TC-10 and TC-11).
internal sealed class ClassicConsole : IDisposable
{
    private const ushort VkEscape = 0x1B;
    private const ushort VkAlt = 0x12;
    private const ushort VkApps = 0x5D;
    private static readonly TimeSpan StartTime = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DialogTime = TimeSpan.FromSeconds(15);
    private readonly Process _process;
    private readonly string _outDir;
    private int _shots;

    private ClassicConsole(Process process, string outDir)
    {
        _process = process;
        _outDir = outDir;
        ProbeClickGuard.TargetPid = process.Id;
    }

    internal IntPtr Main { get; private set; }

    private static string SettingsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "MMC", "taskschd");

    /// The console settings of the user, saved before the start. An empty file says that there were none.
    private static string BackupPath(string outDir) => Path.Combine(Path.GetDirectoryName(outDir)!, "mmc-settings-backup");

    internal static ClassicConsole Start(string outDir, Action<string> log)
    {
        string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var start = new ProcessStartInfo(Path.Combine(system, "mmc.exe")) { UseShellExecute = false };
        start.ArgumentList.Add(Path.Combine(system, "taskschd.msc"));
        start.Environment["__COMPAT_LAYER"] = "RunAsInvoker";
        if (File.Exists(BackupPath(outDir)))
        {
            log("restoring the console settings of a run that was stopped");
            RestoreSettings(outDir);
        }

        File.WriteAllBytes(BackupPath(outDir), File.Exists(SettingsPath) ? File.ReadAllBytes(SettingsPath) : []);

        var console = new ClassicConsole(Process.Start(start)!, outDir);
        try
        {
            console.Main = ProbeUia.Wait(
                () => ProbeWindows.TopLevel(console._process.Id).FirstOrDefault(window => window.Visible && window.Class == "MMCMainFrame"),
                StartTime)?.Hwnd ?? throw new DriverException("the classic console has no window", fatal: true);
            ((WindowPattern)console.Window.GetCurrentPattern(WindowPattern.Pattern)).SetWindowVisualState(WindowVisualState.Maximized);
            _ = ProbeUia.Wait(() => console.Node("Task Scheduler Library"), StartTime) ?? throw new DriverException("the tree has no library", fatal: true);
            return console;
        }
        catch
        {
            console.Dispose();
            throw;
        }
    }

    internal AutomationElement Window => AutomationElement.FromHandle(Main);

    internal IReadOnlyList<WinInfo> Dialogs => ProbeWindows.Dialogs(_process.Id, Main);

    internal AutomationElement? Node(string name) => ProbeUia.ByName(Window, ControlType.TreeItem, name, prefix: true);

    internal void SelectNode(params string[] path)
    {
        foreach (string name in path)
        {
            AutomationElement node = ProbeUia.Wait(() => Node(name), DialogTime) ?? throw new DriverException($"no node '{name}'");
            _ = ProbeUia.Select(node);
            _ = ProbeUia.Expand(node);
            Thread.Sleep(800);
        }

        AutomationElement last = Node(path[^1])!;
        if (!((SelectionItemPattern)last.GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected)
        {
            throw new DriverException($"the node '{path[^1]}' is not selected");
        }

        DriverInput.RequireForeground(Main, _process.Id);
        ProbeUia.Focus(last);
    }

    internal void SelectTask(string name)
    {
        AutomationElement row = ProbeUia.Wait(() => Row(name), DialogTime) ?? throw new DriverException($"no task '{name}' in the list");
        DriverInput.RequireForeground(Main, _process.Id);
        ProbeUia.Focus(row);
        if (!ProbeUia.Select(row))
        {
            throw new DriverException($"the task '{name}' cannot be selected");
        }

        Thread.Sleep(1200);
    }

    internal AutomationElement? Row(string name) =>
        ProbeUia.ByName(Window, ControlType.ListItem, name, prefix: false) ?? ProbeUia.ByName(Window, ControlType.DataItem, name, prefix: false);

    /// Opens a top menu by its access key, reads it and closes it.
    internal JsonNode ReadTopMenu(char key, string shot)
    {
        AutomationElement popup = OpenTopMenu(key);
        return ReadAndClose(popup, shot);
    }

    internal JsonNode ReadContextMenu(string shot) => ReadAndClose(OpenContextMenu(), shot);

    private AutomationElement OpenContextMenu()
    {
        DriverInput.RequireForeground(Main, _process.Id);
        DriverInput.Key(VkApps);
        return WaitPopup();
    }

    /// Opens a dialog through a top menu. The item is named by the start of its text.
    internal IntPtr OpenByMenu(char key, string item)
    {
        CloseDialogs();
        AutomationElement popup = OpenTopMenu(key);
        AutomationElement entry = ProbeUia.ByName(popup, ControlType.MenuItem, item, prefix: true) ?? throw new DriverException($"no menu item '{item}'");
        HashSet<IntPtr> known = [.. Dialogs.Select(dialog => dialog.Hwnd)];
        _ = ProbeUia.Invoke(entry, 1500);
        return WaitDialog(known);
    }

    /// The same through the context menu of the selected task and the access key of the item. While the list has the focus,
    /// Alt does not reach the menu bar, and this menu does nothing for an accessibility client.
    internal IntPtr OpenByContextMenu(char item)
    {
        CloseDialogs();
        HashSet<IntPtr> known = [.. Dialogs.Select(dialog => dialog.Hwnd)];
        _ = OpenContextMenu();
        DriverInput.RequireForeground(Main, _process.Id);
        DriverInput.CharKey(item);
        return WaitDialog(known);
    }

    internal IntPtr WaitDialog(HashSet<IntPtr> known)
    {
        WinInfo dialog = ProbeUia.Wait(() => Dialogs.FirstOrDefault(window => !known.Contains(window.Hwnd)), DialogTime)
            ?? throw new DriverException("no dialog came up");
        Thread.Sleep(700);
        return dialog.Hwnd;
    }

    /// Presses a button of a dialog and returns the dialog that it opened.
    internal IntPtr OpenByButton(IntPtr dialog, string button)
    {
        HashSet<IntPtr> known = [.. Dialogs.Select(window => window.Hwnd)];
        Press(dialog, button);
        return WaitDialog(known);
    }

    internal void Press(IntPtr dialog, string button)
    {
        AutomationElement found = ProbeUia.ByName(AutomationElement.FromHandle(dialog), ControlType.Button, button, prefix: true)
            ?? throw new DriverException($"no button '{button}'");
        _ = ProbeUia.Invoke(found, 1500);
        Thread.Sleep(500);
    }

    internal bool WaitClosed(IntPtr dialog) => ProbeUia.Wait(() => Dialogs.All(window => window.Hwnd != dialog) ? "closed" : null, DialogTime) is not null;

    /// Closes every dialog of the console with Cancel, the newest first. The user interface of classic stays usable after it.
    internal void CloseDialogs()
    {
        for (int attempt = 0; attempt < 8 && Dialogs.Count > 0; attempt++)
        {
            WinInfo top = Dialogs[0];
            AutomationElement window = AutomationElement.FromHandle(top.Hwnd);
            AutomationElement? cancel = new[] { "Cancel", "Close", "No", "OK" }
                .Select(name => ProbeUia.ByName(window, ControlType.Button, name, prefix: false, TreeScope.Descendants))
                .FirstOrDefault(button => button is not null && button.Current.IsEnabled);
            if (cancel is null || !ProbeUia.Invoke(cancel, 1500))
            {
                DriverInput.RequireForeground(top.Hwnd, _process.Id);
                DriverInput.Key(VkEscape);
            }

            Thread.Sleep(600);
        }

        if (Dialogs.Count > 0)
        {
            throw new DriverException("a dialog stays open: " + Dialogs[0].Title, fatal: true);
        }
    }

    internal string Shot(IntPtr window, string name)
    {
        string file = $"{++_shots:00}-{name}.png";
        Report.SaveWindow(window, Path.Combine(_outDir, file));
        return file;
    }

    public void Dispose()
    {
        try
        {
            if (!_process.HasExited)
            {
                _ = _process.CloseMainWindow();
                if (!_process.WaitForExit(TimeSpan.FromSeconds(5)))
                {
                    _process.Kill();
                    _ = _process.WaitForExit(TimeSpan.FromSeconds(10));
                }
            }

            RestoreSettings(_outDir);
        }
        finally
        {
            _process.Dispose();
        }
    }

    private static void RestoreSettings(string outDir)
    {
        byte[] saved = File.ReadAllBytes(BackupPath(outDir));
        if (saved.Length == 0)
        {
            File.Delete(SettingsPath);
        }
        else
        {
            File.WriteAllBytes(SettingsPath, saved);
        }

        File.Delete(BackupPath(outDir));
    }

    private AutomationElement OpenTopMenu(char key)
    {
        DriverInput.RequireForeground(Main, _process.Id);
        (ushort Vk, bool Shift) virtualKey = DriverNative.KeyFor(key) ?? throw new DriverException($"no key for '{key}'");
        DriverInput.Chord([VkAlt], virtualKey.Vk);
        return WaitPopup();
    }

    private AutomationElement WaitPopup()
    {
        WinInfo popup = ProbeUia.Wait(() => ProbeWindows.PopupMenus(_process.Id).LastOrDefault(), TimeSpan.FromSeconds(4)) ?? throw new DriverException("no menu came up");
        Thread.Sleep(250);
        return AutomationElement.FromHandle(popup.Hwnd);
    }

    private JsonNode ReadAndClose(AutomationElement popup, string shot)
    {
        var hwnd = new IntPtr(popup.Current.NativeWindowHandle);
        try
        {
            string file = Shot(hwnd, shot);
            bool hasMenu = Win32.SendMessageTimeoutW(hwnd, Wm.MN_GETHMENU, IntPtr.Zero, IntPtr.Zero, Msg.SMTO_ABORTIFHUNG, 2000, out IntPtr menu) && menu != IntPtr.Zero;
            return new JsonObject { ["shot"] = file, ["items"] = hasMenu ? GpeditDriver.ReadMenu(menu, 0) : null };
        }
        finally
        {
            for (int attempt = 0; attempt < 4 && ProbeWindows.PopupMenus(_process.Id).Count > 0; attempt++)
            {
                DriverInput.RequireForeground(Main, _process.Id);
                DriverInput.Key(VkEscape);
            }
        }
    }
}
