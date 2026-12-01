using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Windows.Automation;
using Bwc.Oracle.Capture.Gpedit.Probe;

namespace Bwc.Oracle.Capture.Services;

// Read-only observer for one already-open Services MMC window. It never starts, closes, selects in, or controls a process or service.
internal static class ServicesDriver
{
    internal static readonly string[] ListCases =
    [
        "L/ListAndColumns: read-only UIA headers/tree and Win32 list/header counts from one open Services console",
        "E/EnablementByState: BLOCKED until the protected C5 fixture adapter is integrated; not measured",
    ];

    private const uint SmtoAbortIfHung = 0x0002;
    private const uint LvmGetItemCount = 0x1004;
    private const uint LvmGetHeader = 0x101F;
    private const uint HdmGetItemCount = 0x1200;

    internal static void CaptureReadOnly(string outputPath)
    {
        List<(Process Process, WinInfo Window)> candidates = FindOpenServicesWindows();
        if (candidates.Count != 1)
        {
            foreach ((Process candidate, _) in candidates) candidate.Dispose();
            throw new InvalidOperationException($"refused: expected exactly one already-open Services MMC window, found {candidates.Count}; no process was started or controlled");
        }

        (Process process, WinInfo window) = candidates[0];
        try
        {
            VerifyProcess(process, window);
            ListViewInfo list = FindServicesList(process.Id, window.Hwnd);
            var result = new JsonObject
            {
                ["schemaVersion"] = 1,
                ["tool"] = "services-live-observation",
                ["measuredCaseCount"] = 1,
                ["blockedCaseCount"] = 1,
                ["capturedUtc"] = DateTime.UtcNow.ToString("O"),
                ["groups"] = new JsonArray("L"),
                ["blocked"] = new JsonArray("E: protected C5 fixture adapter is not integrated"),
                ["mmc"] = new JsonObject
                {
                    ["pid"] = process.Id,
                    ["startUtcTicks"] = process.StartTime.ToUniversalTime().Ticks,
                    ["imagePath"] = process.MainModule?.FileName,
                    ["window"] = ProbeWindows.ToJson(window),
                    ["processControl"] = "none",
                },
                ["surface"] = ProbeUia.Tree(AutomationElement.FromHandle(window.Hwnd), 7, 1400, rawView: false),
                ["L"] = CaptureList(process.Id, list),
            };
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            string temp = outputPath + ".tmp";
            File.WriteAllText(temp, result.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
            File.Move(temp, outputPath, overwrite: false);
            Console.WriteLine($"services: read-only L observation written to {outputPath}; measured 1 case, blocked 1 case");
        }
        finally
        {
            process.Dispose();
        }
    }

    private static List<(Process Process, WinInfo Window)> FindOpenServicesWindows()
    {
        var candidates = new List<(Process Process, WinInfo Window)>();
        try
        {
            foreach (Process candidateProcess in Process.GetProcessesByName("mmc"))
            {
                bool retained = false;
                try
                {
                    List<WinInfo> windows = ProbeWindows.TopLevel(candidateProcess.Id)
                        .Where(window => window.Visible && window.Owner == IntPtr.Zero && window.Rect.Width > 100 && window.Rect.Height > 100
                            && window.Title.Contains("Services", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (windows.Count == 0) continue;
                    string image = candidateProcess.MainModule?.FileName ?? string.Empty;
                    string expected = Path.GetFullPath(Path.Combine(Environment.SystemDirectory, "mmc.exe"));
                    if (!SamePath(image, expected))
                        throw new InvalidOperationException($"refused: candidate Services window pid {candidateProcess.Id} is not the system mmc.exe image");
                    if (windows.Count > 1)
                        throw new InvalidOperationException($"refused: mmc.exe pid {candidateProcess.Id} owns multiple Services windows");
                    candidates.Add((candidateProcess, windows[0]));
                    retained = true;
                }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    throw new InvalidOperationException($"refused: could not verify an MMC process while locating Services: {ex.Message}", ex);
                }
                finally
                {
                    if (!retained) candidateProcess.Dispose();
                }
            }
        }
        catch
        {
            foreach ((Process process, _) in candidates) process.Dispose();
            throw;
        }
        return candidates;
    }

    private static void VerifyProcess(Process process, WinInfo window)
    {
        if (process.HasExited || !process.ProcessName.Equals("mmc", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("refused: the observed MMC process exited or changed identity");
        string image = process.MainModule?.FileName ?? string.Empty;
        string expected = Path.GetFullPath(Path.Combine(Environment.SystemDirectory, "mmc.exe"));
        if (!SamePath(image, expected)) throw new InvalidOperationException("refused: the observed process is not the system mmc.exe image");
        Win32.GetWindowThreadProcessId(window.Hwnd, out uint owner);
        if (owner != (uint)process.Id) throw new InvalidOperationException("refused: the Services window owner changed during observation");
    }

    private static ListViewInfo FindServicesList(int pid, IntPtr main)
    {
        List<ListViewInfo> candidates = ProbeWindows.Children(main)
            .Where(window => window.Class == "SysListView32" && window.Visible)
            .Select(window => DescribeList(pid, window))
            .Where(candidate => candidate is not null)
            .Cast<ListViewInfo>()
            .OrderByDescending(candidate => candidate.HeaderCount)
            .ThenByDescending(candidate => candidate.RowCount)
            .ToList();
        ListViewInfo? selected = candidates.FirstOrDefault(candidate => candidate.HeaderCount == 5 && candidate.RowCount > 0);
        if (selected is null)
        {
            string seen = string.Join("; ", candidates.Select(candidate => $"hwnd=0x{candidate.Hwnd:X} headers={candidate.HeaderCount} rows={candidate.RowCount}"));
            throw new InvalidOperationException($"the Services list with five headers and rows was not available. Seen: {seen}");
        }

        AutomationElement element = AutomationElement.FromHandle(selected.Hwnd);
        selected.UiaHeaders = ProbeUia.OfType(element, ControlType.HeaderItem).Select(header => ProbeUia.NameOf(header).Trim()).ToList();
        if (selected.UiaHeaders.Count != 5 || selected.UiaHeaders.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException($"UI Automation did not expose all five Services columns: [{string.Join(" | ", selected.UiaHeaders)}]");
        selected.UiaTree = ProbeUia.Tree(element, 7, 1800, rawView: false);
        return selected;
    }

    private static ListViewInfo? DescribeList(int pid, WinInfo window)
    {
        VerifyOwner(pid, window.Hwnd, "Services list");
        if (!Win32.SendMessageTimeoutW(window.Hwnd, LvmGetItemCount, IntPtr.Zero, IntPtr.Zero, SmtoAbortIfHung, 2000, out IntPtr rowResult)) return null;
        if (!Win32.SendMessageTimeoutW(window.Hwnd, LvmGetHeader, IntPtr.Zero, IntPtr.Zero, SmtoAbortIfHung, 2000, out IntPtr headerResult)) return null;
        IntPtr header = headerResult;
        int headers = 0;
        if (header != IntPtr.Zero)
        {
            VerifyOwner(pid, header, "Services header");
            if (!Win32.SendMessageTimeoutW(header, HdmGetItemCount, IntPtr.Zero, IntPtr.Zero, SmtoAbortIfHung, 2000, out IntPtr count)) return null;
            headers = count.ToInt32();
        }
        return new ListViewInfo(window.Hwnd, rowResult.ToInt32(), header, headers);
    }

    private static JsonObject CaptureList(int pid, ListViewInfo list) => new()
    {
        ["case"] = "L/ListAndColumns",
        ["measured"] = true,
        ["win32"] = new JsonObject
        {
            ["class"] = "SysListView32",
            ["hwnd"] = "0x" + list.Hwnd.ToString("X"),
            ["ownerPid"] = pid,
            ["rowCount"] = list.RowCount,
            ["headerHwnd"] = list.Header == IntPtr.Zero ? null : JsonValue.Create("0x" + list.Header.ToString("X")),
            ["headerCount"] = list.HeaderCount,
        },
        ["uiaHeaders"] = new JsonArray(list.UiaHeaders.Select(name => (JsonNode?)JsonValue.Create(name)).ToArray()),
        ["uiaTree"] = list.UiaTree?.DeepClone(),
    };

    private static void VerifyOwner(int pid, IntPtr hwnd, string label)
    {
        Win32.GetWindowThreadProcessId(hwnd, out uint owner);
        if (owner != (uint)pid) throw new InvalidOperationException($"{label} 0x{hwnd:X} belongs to pid {owner}, not observed mmc.exe pid {pid}");
    }

    private static bool SamePath(string first, string second) =>
        string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);

    private sealed class ListViewInfo(IntPtr hwnd, int rowCount, IntPtr header, int headerCount)
    {
        internal IntPtr Hwnd { get; } = hwnd;
        internal int RowCount { get; } = rowCount;
        internal IntPtr Header { get; } = header;
        internal int HeaderCount { get; } = headerCount;
        internal List<string> UiaHeaders { get; set; } = new();
        internal JsonObject? UiaTree { get; set; }
    }
}
