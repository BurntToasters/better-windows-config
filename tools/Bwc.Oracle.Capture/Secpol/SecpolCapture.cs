using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Windows.Automation;
using Bwc.Oracle.Capture.Gpedit.Probe;
using Bwc.Oracle.Capture.Gpedit.Session;

namespace Bwc.Oracle.Capture.Secpol;

// Read-only observer for one already-open local Security Policy MMC window. It never launches, closes, selects in, or controls a process.
internal static class SecpolCapture
{
    private static readonly TimeSpan UiaReadDeadline = TimeSpan.FromSeconds(15);
    private const int MainTreeElementLimit = 200;
    private const int MainTreeDepthLimit = 4;
    private const int PaneCountLimit = 8;

    // Failure cases considered before this bounded walk: a large MMC control tree can make exhaustive descendants slow;
    // a depth or element cap can omit visible data; collapsed branches and offscreen panes are not explored; and a UIA
    // provider call can stall inside native code despite these between-call bounds. Every observed cap is emitted as truncation.
    private sealed class CaptureBudget
    {
        internal int Remaining = MainTreeElementLimit;
        internal bool Truncated;
        internal int TreeFound;
        internal int ListFound;
        internal int DataGridFound;
        internal int TreeOffscreen;
        internal int ListOffscreen;
        internal int DataGridOffscreen;
        internal readonly JsonArray Trees = [];
        internal readonly JsonArray Lists = [];
        internal readonly JsonArray DataGrids = [];

        internal int CapturedPanes => Trees.Count + Lists.Count + DataGrids.Count;
    }

    internal sealed record Candidate(Process Process, WinInfo Window);

    internal static int CaptureReadOnly(RepoPaths repo)
    {
        string mscPath = Path.Combine(Environment.SystemDirectory, "secpol.msc");
        if (!File.Exists(mscPath))
        {
            throw new FileNotFoundException("Local Security Policy is not installed on this Windows image; no process was inspected", mscPath);
        }

        List<Candidate> candidates = FindOpenSecpolWindows();
        if (candidates.Count != 1)
        {
            foreach (Candidate found in candidates) found.Process.Dispose();
            throw new InvalidOperationException($"refused: expected exactly one already-open local Security Policy MMC window, found {candidates.Count}; no process was started or controlled");
        }

        Candidate candidate = candidates[0];
        try
        {
            VerifyTarget(candidate.Process, candidate.Window);
            AutomationElement root = AutomationElement.FromHandle(candidate.Window.Hwnd);
            JsonObject observation = RunBounded(
                () => CaptureUiAutomation(root),
                UiaReadDeadline,
                "Security Policy UI Automation tree and lists");
            VerifyTarget(candidate.Process, candidate.Window);

            var result = new JsonObject
            {
                ["schemaVersion"] = 1,
                ["tool"] = "secpol-live-observation",
                ["capturedUtc"] = DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ["environment"] = new JsonObject
                {
                    ["os"] = Report.OsInfo(),
                    ["elevated"] = SessionGuards.IsElevated(),
                },
                ["mmc"] = new JsonObject
                {
                    ["pid"] = candidate.Process.Id,
                    ["startUtcTicks"] = candidate.Process.StartTime.ToUniversalTime().Ticks,
                    ["imagePath"] = candidate.Process.MainModule?.FileName,
                    ["window"] = CaptureWindow(candidate.Window),
                    ["processControl"] = "none",
                },
                ["uiAutomation"] = observation,
                ["safety"] = new JsonObject
                {
                    ["scope"] = "local Security Policy console only",
                    ["treeScope"] = "current UI Automation control view; collapsed branches are not expanded",
                    ["processStarted"] = false,
                    ["processClosed"] = false,
                    ["inputInjected"] = false,
                    ["controlsInvoked"] = false,
                    ["securityStateChanged"] = false,
                },
            };

            string outputRoot = Path.Combine(repo.Root, "artifacts", "oracle", "secpol", "live");
            string captureId = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture)
                + "-" + Guid.NewGuid().ToString("N")[..8];
            string output = Path.Combine(outputRoot, captureId + ".json");
            Directory.CreateDirectory(outputRoot);
            string temp = output + ".tmp";
            string json = result.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(temp, SecpolRedactor.RedactJson(json.Replace("\r\n", "\n", StringComparison.Ordinal)) + "\n");
            File.Move(temp, output, overwrite: false);
            Console.WriteLine($"secpol: read-only UI observation written to {output}");
            return 0;
        }
        finally
        {
            candidate.Process.Dispose();
        }
    }

    private static JsonObject CaptureUiAutomation(AutomationElement root)
    {
        var budget = new CaptureBudget();
        JsonObject mainTree = CaptureControlNode(root, 0, budget);
        mainTree["view"] = "control";
        mainTree["truncated"] = budget.Truncated;
        JsonObject trees = PaneGroup("tree", budget.TreeFound, budget.TreeOffscreen, budget.Trees);
        JsonObject lists = PaneGroup("list", budget.ListFound, budget.ListOffscreen, budget.Lists);
        JsonObject dataGrids = PaneGroup("dataGrid", budget.DataGridFound, budget.DataGridOffscreen, budget.DataGrids);
        return new JsonObject
        {
            ["view"] = "UI Automation control view; shallow read-only walk",
            ["mainWindowTree"] = mainTree,
            ["treeViews"] = trees,
            ["lists"] = lists,
            ["dataGrids"] = dataGrids,
            ["elementLimit"] = MainTreeElementLimit,
            ["depthLimit"] = MainTreeDepthLimit,
            ["paneLimit"] = PaneCountLimit,
            ["truncated"] = budget.Truncated,
        };
    }

    private static JsonObject CaptureControlNode(AutomationElement element, int depth, CaptureBudget budget)
    {
        if (budget.Remaining <= 0)
        {
            budget.Truncated = true;
            return new JsonObject { ["error"] = "element-limit" };
        }

        budget.Remaining--;
        JsonObject node;
        ControlType controlType;
        bool offscreen;
        try
        {
            node = ProbeUia.Describe(element);
            controlType = element.Current.ControlType;
            offscreen = element.Current.IsOffscreen;
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return new JsonObject { ["error"] = error.GetType().Name + ": " + SecpolRedactor.RedactText(error.Message) };
        }

        string? kind = controlType == ControlType.Tree ? "tree"
            : controlType == ControlType.List ? "list"
            : controlType == ControlType.DataGrid || controlType == ControlType.Table ? "dataGrid"
            : null;
        JsonObject? paneRecord = null;
        if (kind is not null)
        {
            IncrementPaneCount(budget, kind, offscreen);
            if (offscreen)
            {
                node["childrenOmitted"] = "offscreen-pane";
                return node;
            }
            if (budget.CapturedPanes >= PaneCountLimit)
            {
                budget.Truncated = true;
                node["childrenOmitted"] = "visible-pane-limit";
                return node;
            }

            JsonArray bucket = kind == "tree" ? budget.Trees : kind == "list" ? budget.Lists : budget.DataGrids;
            paneRecord = new JsonObject
            {
                ["index"] = bucket.Count,
                ["kind"] = kind,
            };
            bucket.Add(paneRecord);
        }

        List<AutomationElement> children;
        try
        {
            children = ProbeUia.Find(element, TreeScope.Children, Condition.TrueCondition);
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            node["childrenReadError"] = error.GetType().Name + ": " + SecpolRedactor.RedactText(error.Message);
            CompletePaneCapture(paneRecord, node);
            return node;
        }

        if (children.Count == 0)
        {
            CompletePaneCapture(paneRecord, node);
            return node;
        }
        if (depth >= MainTreeDepthLimit)
        {
            budget.Truncated = true;
            node["childrenCutAtDepth"] = true;
            CompletePaneCapture(paneRecord, node);
            return node;
        }
        if (budget.Remaining <= 0)
        {
            budget.Truncated = true;
            node["childrenCutAtElementLimit"] = true;
            CompletePaneCapture(paneRecord, node);
            return node;
        }

        var childNodes = new JsonArray();
        for (int index = 0; index < children.Count; index++)
        {
            if (budget.Remaining <= 0)
            {
                budget.Truncated = true;
                node["childrenCutAtElementLimit"] = true;
                break;
            }
            childNodes.Add(CaptureControlNode(children[index], depth + 1, budget));
        }
        node["children"] = childNodes;

        CompletePaneCapture(paneRecord, node);
        return node;
    }

    private static void CompletePaneCapture(JsonObject? paneRecord, JsonObject node)
    {
        if (paneRecord is not null) paneRecord["tree"] = node.DeepClone();
    }

    private static void IncrementPaneCount(CaptureBudget budget, string kind, bool offscreen)
    {
        if (kind == "tree")
        {
            budget.TreeFound++;
            if (offscreen) budget.TreeOffscreen++;
        }
        else if (kind == "list")
        {
            budget.ListFound++;
            if (offscreen) budget.ListOffscreen++;
        }
        else
        {
            budget.DataGridFound++;
            if (offscreen) budget.DataGridOffscreen++;
        }
    }

    private static JsonObject PaneGroup(string kind, int found, int offscreen, JsonArray items) => new()
    {
        ["kind"] = kind,
        ["totalFound"] = found,
        ["offscreenOmitted"] = offscreen,
        ["captured"] = items.Count,
        ["limit"] = PaneCountLimit,
        ["limitReached"] = found - offscreen > items.Count,
        ["items"] = items,
    };

    internal static List<Candidate> FindOpenSecpolWindows() => FindOpenSecpolWindows(useBoundedUia: true);

    // Inventory must keep every UIA call on its calling thread; only observational capture uses the bounded worker helper.
    internal static List<Candidate> FindOpenSecpolWindowsForInventory(Action? checkDeadline = null) =>
        FindOpenSecpolWindows(useBoundedUia: false, checkDeadline);

    private static List<Candidate> FindOpenSecpolWindows(bool useBoundedUia, Action? checkDeadline = null)
    {
        var candidates = new List<Candidate>();
        try
        {
            foreach (Process process in Process.GetProcessesByName("mmc"))
            {
                bool retained = false;
                try
                {
                    string imagePath = process.MainModule?.FileName ?? string.Empty;
                    string expectedImage = Path.GetFullPath(Path.Combine(Environment.SystemDirectory, "mmc.exe"));
                    if (!SamePath(imagePath, expectedImage)) continue;

                    foreach (WinInfo window in ProbeWindows.TopLevel(process.Id)
                                 .Where(item => item.Class == "MMCMainFrame" && item.Visible && item.Owner == IntPtr.Zero
                                     && item.Rect.Width > 100 && item.Rect.Height > 100))
                    {
                        VerifyWindowOwner(process.Id, window.Hwnd);
                        checkDeadline?.Invoke();
                        AutomationElement root = AutomationElement.FromHandle(window.Hwnd);
                        checkDeadline?.Invoke();
                        bool hasSecurityMarker = useBoundedUia
                            ? RunBounded(() => HasSecurityPolicyMarker(root, window.Title), UiaReadDeadline, "Security Policy MMC identity")
                            : HasSecurityPolicyMarker(root, window.Title, checkDeadline);
                        checkDeadline?.Invoke();
                        if (!hasSecurityMarker) continue;
                        candidates.Add(new Candidate(process, window));
                        retained = true;
                    }
                }
                catch (System.ComponentModel.Win32Exception error)
                {
                    throw new InvalidOperationException(
                        $"refused: could not verify an MMC process while locating local Security Policy ({error.GetType().Name}); run capture/inventory from an elevated shell. The original Win32 error is retained as the inner exception.",
                        error);
                }
                finally
                {
                    if (!retained) process.Dispose();
                }
            }
        }
        catch
        {
            foreach (Candidate candidate in candidates) candidate.Process.Dispose();
            throw;
        }
        return candidates;
    }

    private static bool HasSecurityPolicyMarker(AutomationElement root, string title, Action? checkDeadline = null)
    {
        if (title.Contains("local security policy", StringComparison.OrdinalIgnoreCase))
            return true;

        var pending = new Queue<(AutomationElement Element, int Depth)>();
        pending.Enqueue((root, 0));
        int inspected = 0;
        while (pending.Count > 0 && inspected < MainTreeElementLimit)
        {
            checkDeadline?.Invoke();
            (AutomationElement element, int depth) = pending.Dequeue();
            inspected++;
            ControlType type = element.Current.ControlType;
            checkDeadline?.Invoke();
            string name = ProbeUia.Clean(ProbeUia.NameOf(element));
            checkDeadline?.Invoke();
            if (type == ControlType.TreeItem
                && string.Equals(name, "Local Security Policy", StringComparison.OrdinalIgnoreCase))
                return true;
            if (depth >= MainTreeDepthLimit) continue;

            checkDeadline?.Invoke();
            List<AutomationElement> children = ProbeUia.Find(element, TreeScope.Children, Condition.TrueCondition);
            checkDeadline?.Invoke();
            foreach (AutomationElement child in children)
            {
                if (pending.Count + inspected >= MainTreeElementLimit) break;
                pending.Enqueue((child, depth + 1));
            }
        }
        return false;
    }

    internal static void VerifyTarget(Process process, WinInfo window) => VerifyTarget(process, window, useBoundedUia: true);

    internal static void VerifyTargetForInventory(Process process, WinInfo window, Action? checkDeadline = null) =>
        VerifyTarget(process, window, useBoundedUia: false, checkDeadline);

    private static void VerifyTarget(Process process, WinInfo window, bool useBoundedUia, Action? checkDeadline = null)
    {
        if (process.HasExited || !process.ProcessName.Equals("mmc", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("refused: the observed MMC process exited or changed identity");
        string imagePath = process.MainModule?.FileName ?? string.Empty;
        string expectedImage = Path.GetFullPath(Path.Combine(Environment.SystemDirectory, "mmc.exe"));
        if (!SamePath(imagePath, expectedImage))
            throw new InvalidOperationException("refused: the observed process is not the system mmc.exe image");
        VerifyWindowOwner(process.Id, window.Hwnd);
        if (!Win32.IsWindowVisible(window.Hwnd)
            || !string.Equals(ProbeWindows.ClassOf(window.Hwnd), "MMCMainFrame", StringComparison.Ordinal)
            || Win32Ext.GetWindow(window.Hwnd, Wm.GW_OWNER) != IntPtr.Zero)
            throw new InvalidOperationException("refused: the local Security Policy window identity changed during observation");
        checkDeadline?.Invoke();
        AutomationElement root = AutomationElement.FromHandle(window.Hwnd);
        checkDeadline?.Invoke();
        string title = ProbeWindows.TitleOf(window.Hwnd);
        bool hasSecurityMarker = useBoundedUia
            ? RunBounded(() => HasSecurityPolicyMarker(root, title), UiaReadDeadline, "Security Policy MMC identity")
            : HasSecurityPolicyMarker(root, title, checkDeadline);
        checkDeadline?.Invoke();
        if (!hasSecurityMarker)
            throw new InvalidOperationException("refused: the local Security Policy window identity changed during observation");
    }

    private static void VerifyWindowOwner(int pid, IntPtr hwnd)
    {
        Win32.GetWindowThreadProcessId(hwnd, out uint owner);
        if (owner != (uint)pid)
            throw new InvalidOperationException($"refused: the candidate window belongs to pid {owner}, not its observed mmc.exe pid {pid}");
    }

    internal static JsonObject CaptureWindow(WinInfo window) => new()
    {
        ["class"] = window.Class,
        ["title"] = window.Title,
        ["visible"] = window.Visible,
        ["owner"] = window.Owner == IntPtr.Zero ? "none" : "present",
        ["bounds"] = new JsonArray(window.Rect.Left, window.Rect.Top, window.Rect.Width, window.Rect.Height),
    };

    internal static T RunBounded<T>(Func<T> operation, TimeSpan timeout, string label)
    {
        Task<T> task = Task.Run(operation);
        if (!task.Wait(timeout)) throw new TimeoutException($"{label} did not complete within {timeout.TotalSeconds:0} seconds.");
        return task.GetAwaiter().GetResult();
    }

    private static bool SamePath(string first, string second) =>
        string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);
}
