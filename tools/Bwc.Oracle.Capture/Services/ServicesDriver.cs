using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Windows.Automation;
using Bwc.Oracle.Capture.Gpedit.Probe;

namespace Bwc.Oracle.Capture.Services;

// Read-only observer for one already-open Services MMC window. It never starts, closes, selects in, or controls a process or service.
internal static class ServicesDriver
{
    internal enum ManualPropertySheetAssociation
    {
        MainOwnerChain,
        HiddenMmcDataWindow,
        OtherVisibleDialog,
    }

    internal sealed record ManualPropertySheetCandidate(WinInfo Window, ManualPropertySheetAssociation Association, IntPtr AssociationWindow);

    private const uint SmtoAbortIfHung = 0x0002;
    private const uint LvmGetItemCount = 0x1004;
    private const uint LvmGetHeader = 0x101F;
    private const uint HdmGetItemCount = 0x1200;
    private static readonly TimeSpan UiaReadDeadline = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ManualStepDeadline = TimeSpan.FromMinutes(2);
    private static readonly HashSet<string> ClassicPageNames = new(StringComparer.Ordinal)
    {
        "General", "Log On", "Recovery", "Dependencies",
    };
    private static readonly Dictionary<string, HashSet<string>> SafeUiLabels = new(StringComparer.Ordinal)
    {
        ["TabItem"] = new HashSet<string>(ClassicPageNames, StringComparer.OrdinalIgnoreCase),
        ["Button"] = new HashSet<string>(["Start", "Stop", "Pause", "Resume", "Continue", "OK", "Cancel", "Apply", "Help", "Browse..."], StringComparer.OrdinalIgnoreCase),
        ["CheckBox"] = new HashSet<string>(["Allow service to interact with desktop"], StringComparer.OrdinalIgnoreCase),
        ["RadioButton"] = new HashSet<string>(["Local System account", "This account", "Local Service account", "Network Service account"], StringComparer.OrdinalIgnoreCase),
    };
    private static readonly ControlType[] SafeControlTypes =
    [
        ControlType.Button,
        ControlType.CheckBox,
        ControlType.ComboBox,
        ControlType.Edit,
        ControlType.List,
        ControlType.RadioButton,
        ControlType.TabItem,
        ControlType.Text,
    ];

    internal static void CaptureReadOnly(string outputPath, IReadOnlyList<string>? requestedGroups = null)
    {
        IReadOnlyList<string> groups = requestedGroups ?? ["L"];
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
            ListViewInfo list = RunBounded(() => FindServicesList(process.Id, window.Hwnd), UiaReadDeadline, "Services list UI Automation");
            var unmeasured = new JsonArray();
            AddUnmeasuredManualGroups(unmeasured, groups);
            JsonArray manualPageObservations = ObserveManualProperties(process.Id, window.Hwnd, groups);
            JsonArray manualDialogObservations = ObserveManualDialogs(process.Id, window.Hwnd, groups);
            var result = new JsonObject
            {
                ["schemaVersion"] = 1,
                ["tool"] = "services-live-observation",
                ["measuredCaseCount"] = 1,
                ["unmeasuredCaseCount"] = unmeasured.Count,
                ["capturedUtc"] = DateTime.UtcNow.ToString("O"),
                ["groups"] = new JsonArray(groups.Select(group => (JsonNode?)JsonValue.Create(group)).ToArray()),
                ["unmeasured"] = unmeasured,
                ["mmc"] = new JsonObject
                {
                    ["pid"] = process.Id,
                    ["startUtcTicks"] = process.StartTime.ToUniversalTime().Ticks,
                    ["imagePath"] = process.MainModule?.FileName,
                    ["window"] = CaptureWindowStructure(window),
                    ["processControl"] = "none",
                },
                ["surface"] = CaptureWindowStructure(window),
                ["L"] = CaptureList(list),
                ["manualPageObservations"] = manualPageObservations,
                ["manualPageObservationStatus"] = ManualPageObservationStatus(groups, manualPageObservations),
                ["manualDialogObservations"] = manualDialogObservations,
                ["manualDialogObservationStatus"] = ManualDialogObservationStatus(groups, manualDialogObservations),
            };
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            string temp = outputPath + ".tmp";
            File.WriteAllText(temp, result.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
            File.Move(temp, outputPath, overwrite: false);
            Console.WriteLine($"services: read-only observation written to {outputPath}; measured 1 case, unmeasured {unmeasured.Count}");
        }
        finally
        {
            process.Dispose();
        }
    }

    private static JsonArray ObserveManualProperties(int pid, IntPtr mainWindow, IReadOnlyList<string> groups)
    {
        bool wantsEnablement = groups.Contains("E", StringComparer.Ordinal);
        bool wantsPages = groups.Contains("P", StringComparer.Ordinal);
        var observations = new JsonArray();
        if (!wantsEnablement && !wantsPages) return observations;
        if (Console.IsInputRedirected) return observations;

        Console.WriteLine("Read-only page observation: open one local service Properties sheet in this console; ENTER records fixed known tab/control labels and active control structure. Dynamic names and values are omitted. Do not change controls or select another page. Type Q to skip.");
        string? answer = ReadManualAnswer();
        if (answer is null || answer.Trim().Equals("q", StringComparison.OrdinalIgnoreCase)) return observations;

        List<ManualPropertySheetCandidate> propertySheets = FindManualPropertySheets(pid, mainWindow);
        if (!TryGetUniqueOwnedWindow(propertySheets, out ManualPropertySheetCandidate? uniqueSheet) || uniqueSheet is null)
        {
            observations.Add(UnavailableObservation(propertySheets.Count == 0 ? "no-unique-properties-sheet" : "ambiguous-properties-sheets"));
            return observations;
        }
        ManualPropertySheetCandidate candidate = uniqueSheet;
        WinInfo propertySheet = candidate.Window;
        try
        {
            VerifyManualPropertySheetAssociation(pid, mainWindow, candidate);
            VerifyOwner(pid, propertySheet.Hwnd, "manual Properties sheet");
            VerifyChildOwners(pid, propertySheet.Hwnd);
            JsonObject controls = RunBounded(
                () => CaptureSafeControls(AutomationElement.FromHandle(propertySheet.Hwnd), 2200),
                UiaReadDeadline,
                "manual Properties sheet control metadata");
            JsonObject pageLayout = RunBounded(
                () => CapturePageLayout(propertySheet.Hwnd),
                UiaReadDeadline,
                "manual Properties page layout");
            VerifyManualPropertySheetAssociation(pid, mainWindow, candidate);

            string? selectedPage = pageLayout["selectedPage"] is JsonValue selectedValue
                && selectedValue.TryGetValue(out string? selectedName)
                ? selectedName
                : null;
            JsonObject window = new()
            {
                ["class"] = propertySheet.Class,
                ["visible"] = true,
            };
            foreach ((string key, JsonNode? value) in ManualPropertySheetAssociationMetadata(candidate.Association))
            {
                window[key] = value?.DeepClone();
            }
            observations.Add(new JsonObject
            {
                ["window"] = window,
                ["fixtureBinding"] = "none; ordinary local Properties sheet",
                ["visiblePageNames"] = pageLayout["tabs"]?.DeepClone(),
                ["visiblePageCount"] = pageLayout["visiblePageCount"]?.GetValue<int>() ?? 0,
                ["allFourVisiblePageNamesObserved"] = pageLayout["allFourVisiblePageNamesObserved"]?.GetValue<bool>() == true,
                ["activePage"] = selectedPage,
                ["activePageControls"] = controls,
                ["otherPageControlTrees"] = "unmeasured; the observer never selects tabs",
                ["measurementScope"] = "UI controls only; E/P fixture effects remain unmeasured",
            });
        }
        catch (Exception error) when (error is InvalidOperationException or TimeoutException or System.Runtime.InteropServices.COMException or ElementNotAvailableException)
        {
            observations.Add(new JsonObject
            {
                ["observation"] = "unavailable",
                ["reason"] = error.GetType().Name,
                ["fixtureBinding"] = "none",
            });
        }

        return observations;
    }

    private static List<ManualPropertySheetCandidate> FindManualPropertySheets(int pid, IntPtr mainWindow)
    {
        List<WinInfo> windows = TopLevelWithoutTitles(pid);
        List<WinInfo> visibleDialogs = windows
            .Where(window => window.Class == "#32770" && window.Visible)
            .ToList();
        if (visibleDialogs.Count != 1)
        {
            return visibleDialogs.Select(window => new ManualPropertySheetCandidate(
                window,
                ManualPropertySheetAssociation.OtherVisibleDialog,
                window.Owner)).ToList();
        }

        WinInfo dialog = visibleDialogs[0];
        if (dialog.Rect.Width <= 0 || dialog.Rect.Height <= 0) return [];
        List<WinInfo> directlyOwned = FilterOwnedWindows(
                windows,
                window => window.Visible && window.Hwnd != mainWindow,
                window => window.Hwnd,
                window => window.Owner,
                mainWindow,
                handle => Win32Ext.GetWindow(handle, Wm.GW_OWNER),
                handle => IsOwnedByProcess(pid, handle))
            .Where(window => window.Class == "#32770" && window.Rect.Width > 0 && window.Rect.Height > 0)
            .ToList();
        if (directlyOwned.Count == 1 && directlyOwned[0].Hwnd == dialog.Hwnd)
        {
            ManualPropertySheetCandidate direct = new(dialog, ManualPropertySheetAssociation.MainOwnerChain, mainWindow);
            try
            {
                return ProbeUia.OfType(AutomationElement.FromHandle(dialog.Hwnd), ControlType.TabItem).Count > 0
                    ? [direct]
                    : [];
            }
            catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException or ElementNotAvailableException)
            {
                return [direct];
            }
        }

        try
        {
            return TryFindIndirectManualPropertySheet(
                windows,
                mainWindow,
                handle => IsOwnedByProcess(pid, handle),
                HasKnownClassicPropertyTabs,
                out ManualPropertySheetCandidate? indirect)
                && indirect is not null
                ? [indirect]
                : [];
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException or ElementNotAvailableException)
        {
            return [];
        }
    }

    internal static bool TryFindIndirectManualPropertySheet(
        IReadOnlyList<WinInfo> windows,
        IntPtr mainWindow,
        Func<IntPtr, bool> belongsToProcess,
        Func<IntPtr, bool> hasKnownClassicPageTabs,
        out ManualPropertySheetCandidate? candidate)
    {
        candidate = null;
        if (mainWindow == IntPtr.Zero || !belongsToProcess(mainWindow)) return false;

        List<WinInfo> mainFrames = windows.Where(window => window.Class == "MMCMainFrame" && window.Visible).ToList();
        if (mainFrames.Count != 1 || mainFrames[0].Hwnd != mainWindow
            || mainFrames[0].Owner != IntPtr.Zero || mainFrames[0].Rect.Width <= 100 || mainFrames[0].Rect.Height <= 100)
            return false;

        List<WinInfo> dataWindows = windows.Where(window => window.Class == "MMCDataWindow").ToList();
        if (dataWindows.Count != 1) return false;
        WinInfo dataWindow = dataWindows[0];
        if (dataWindow.Hwnd == mainWindow || dataWindow.Visible || dataWindow.Owner != IntPtr.Zero || !belongsToProcess(dataWindow.Hwnd))
            return false;

        List<WinInfo> visibleSheets = windows.Where(window => window.Class == "#32770" && window.Visible).ToList();
        if (visibleSheets.Count != 1) return false;
        WinInfo sheet = visibleSheets[0];
        if (sheet.Hwnd == mainWindow || sheet.Hwnd == dataWindow.Hwnd
            || sheet.Rect.Width <= 0 || sheet.Rect.Height <= 0
            || sheet.Owner != dataWindow.Hwnd || !belongsToProcess(sheet.Hwnd)
            || !hasKnownClassicPageTabs(sheet.Hwnd))
            return false;

        candidate = new ManualPropertySheetCandidate(sheet, ManualPropertySheetAssociation.HiddenMmcDataWindow, dataWindow.Hwnd);
        return true;
    }

    internal static JsonObject ManualPropertySheetAssociationMetadata(ManualPropertySheetAssociation association) => association switch
    {
        ManualPropertySheetAssociation.MainOwnerChain => new JsonObject { ["ownerChainVerified"] = true },
        ManualPropertySheetAssociation.HiddenMmcDataWindow => new JsonObject { ["association"] = "unique-hidden-MMCDataWindow-owner" },
        _ => throw new InvalidOperationException("An ambiguous manual dialog cannot be captured as a Properties sheet."),
    };

    private static bool HasKnownClassicPropertyTabs(IntPtr hwnd)
    {
        AutomationElement root = AutomationElement.FromHandle(hwnd);
        List<AutomationElement> tabs = ProbeUia.OfType(root, ControlType.TabItem);
        string[] names = tabs.Select(tab => SafeObservationLabel("TabItem", ProbeUia.Clean(tab.Current.Name ?? string.Empty)) ?? string.Empty).ToArray();
        return HasExactClassicPageLayout(names, tabs.Count);
    }

    private static void VerifyManualPropertySheetAssociation(int pid, IntPtr mainWindow, ManualPropertySheetCandidate expected)
    {
        List<ManualPropertySheetCandidate> refreshed = FindManualPropertySheets(pid, mainWindow);
        if (!TryGetUniqueOwnedWindow(refreshed, out ManualPropertySheetCandidate? current) || current is null
            || current.Window.Hwnd != expected.Window.Hwnd
            || current.Association != expected.Association
            || current.AssociationWindow != expected.AssociationWindow)
            throw new InvalidOperationException("the manual Properties sheet association changed or became ambiguous during observation");

        VerifyLiveWindow(pid, mainWindow, "MMCMainFrame", visible: true, expectedOwner: IntPtr.Zero, label: "Services main frame");
        if (expected.Association == ManualPropertySheetAssociation.HiddenMmcDataWindow)
        {
            VerifyLiveWindow(pid, expected.AssociationWindow, "MMCDataWindow", visible: false, expectedOwner: IntPtr.Zero, label: "hidden MMC data window");
            VerifyLiveWindow(pid, expected.Window.Hwnd, "#32770", visible: true, expectedOwner: expected.AssociationWindow, label: "manual Properties sheet");
        }
        else if (expected.Association == ManualPropertySheetAssociation.MainOwnerChain)
        {
            IntPtr owner = Win32Ext.GetWindow(expected.Window.Hwnd, Wm.GW_OWNER);
            if (!OwnerChainReachesMain(
                    expected.Window.Hwnd,
                    owner,
                    mainWindow,
                    handle => Win32Ext.GetWindow(handle, Wm.GW_OWNER),
                    handle => IsOwnedByProcess(pid, handle)))
                throw new InvalidOperationException("the manual Properties owner chain no longer reaches the Services main frame");
            VerifyLiveWindow(pid, expected.Window.Hwnd, "#32770", visible: true, expectedOwner: null, label: "manual Properties sheet");
        }
        else
        {
            throw new InvalidOperationException("an ambiguous manual dialog cannot be observed as a Properties sheet");
        }
    }

    private static void VerifyLiveWindow(int pid, IntPtr hwnd, string expectedClass, bool visible, IntPtr? expectedOwner, string label)
    {
        if (!Win32Ext.IsWindow(hwnd)) throw new InvalidOperationException($"{label} 0x{hwnd:X} is no longer a live window");
        VerifyOwner(pid, hwnd, label);
        if (!string.Equals(ProbeWindows.ClassOf(hwnd), expectedClass, StringComparison.Ordinal)
            || Win32.IsWindowVisible(hwnd) != visible
            || (expectedOwner is not null && Win32Ext.GetWindow(hwnd, Wm.GW_OWNER) != expectedOwner.Value))
            throw new InvalidOperationException($"{label} 0x{hwnd:X} no longer has the verified class, visibility, and owner");
        if (visible && (!Win32.GetWindowRect(hwnd, out NativeRect rect) || rect.Width <= 0 || rect.Height <= 0))
            throw new InvalidOperationException($"{label} 0x{hwnd:X} is no longer visibly bounded");
    }

    private static JsonObject UnavailableObservation(string reason) => new()
    {
        ["observation"] = "unavailable",
        ["reason"] = reason,
        ["fixtureBinding"] = "none",
    };

    internal static void CaptureUnmeasuredGroups(string outputPath, IReadOnlyList<string> groups, bool sandboxSelfTest = false)
    {
        var unmeasured = new JsonArray();
        AddUnmeasuredManualGroups(unmeasured, groups);
        var manualPageObservations = new JsonArray();
        var manualDialogObservations = new JsonArray();
        JsonObject? mmc = null;
        string manualPageObservationStatus = "not attempted";
        string manualDialogObservationStatus = "not attempted";
        if (sandboxSelfTest)
        {
            manualPageObservationStatus = "sandbox selftest; MMC enumeration skipped";
            manualDialogObservationStatus = "sandbox selftest; MMC enumeration skipped";
        }
        else if (!Console.IsInputRedirected)
        {
            List<(Process Process, WinInfo Window)> candidates = [];
            try
            {
                candidates = FindOpenServicesWindows();
                if (candidates.Count == 1)
                {
                    (Process process, WinInfo window) = candidates[0];
                    VerifyProcess(process, window);
                    mmc = new JsonObject
                    {
                        ["pid"] = process.Id,
                        ["startUtcTicks"] = process.StartTime.ToUniversalTime().Ticks,
                        ["imagePath"] = process.MainModule?.FileName,
                        ["window"] = CaptureWindowStructure(window),
                        ["processControl"] = "none",
                    };
                    manualPageObservations = ObserveManualProperties(process.Id, window.Hwnd, groups);
                    manualDialogObservations = ObserveManualDialogs(process.Id, window.Hwnd, groups);
                    manualPageObservationStatus = ManualPageObservationStatus(groups, manualPageObservations);
                    manualDialogObservationStatus = ManualDialogObservationStatus(groups, manualDialogObservations);
                }
                else
                {
                    string reason = $"read-only observation requires exactly one open Services MMC window; found {candidates.Count}";
                    manualPageObservationStatus = reason;
                    manualDialogObservationStatus = reason;
                }
            }
            catch (Exception error)
            {
                manualPageObservationStatus = $"read-only page observation unavailable ({error.GetType().Name})";
                manualDialogObservationStatus = $"read-only dialog observation unavailable ({error.GetType().Name})";
            }
            finally
            {
                foreach ((Process candidate, _) in candidates) candidate.Dispose();
            }
        }
        else
        {
            manualPageObservationStatus = "manual page observation unavailable because input is redirected";
            manualDialogObservationStatus = "manual dialog observation unavailable because input is redirected";
        }

        var result = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["tool"] = "services-observation-only",
            ["sandboxedSelfTest"] = sandboxSelfTest,
            ["capturedUtc"] = DateTime.UtcNow.ToString("O"),
            ["groups"] = new JsonArray(groups.Select(group => (JsonNode?)JsonValue.Create(group)).ToArray()),
            ["measuredCaseCount"] = 0,
            ["unmeasuredCaseCount"] = unmeasured.Count,
            ["cases"] = new JsonArray(),
            ["unmeasured"] = unmeasured,
            ["mmc"] = mmc,
            ["manualPageObservations"] = manualPageObservations,
            ["manualPageObservationStatus"] = manualPageObservationStatus,
            ["manualDialogObservations"] = manualDialogObservations,
            ["manualDialogObservationStatus"] = manualDialogObservationStatus,
            ["liveMmcObservation"] = sandboxSelfTest ? "none" : "read-only if requested and available",
            ["serviceControl"] = "none",
        };
        WriteArtifact(outputPath, result);
        Console.WriteLine($"services: wrote observation-only artifact to {outputPath}; measured effects 0, unmeasured {unmeasured.Count}, property sheets observed {manualPageObservations.Count}, dialogs observed {manualDialogObservations.Count}");
    }

    internal static void CaptureSandboxedListShape(string outputPath)
    {
        string[] headers = ["Name", "Description", "Status", "Startup Type", "Log On As"];
        var result = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["tool"] = "services-observation-only",
            ["sandboxedSelfTest"] = true,
            ["capturedUtc"] = DateTime.UtcNow.ToString("O"),
            ["groups"] = new JsonArray("L"),
            ["measuredCaseCount"] = 0,
            ["unmeasuredCaseCount"] = 1,
            ["unmeasured"] = new JsonArray(new JsonObject
            {
                ["case"] = "L/ListAndColumns",
                ["measured"] = false,
                ["manualPrerequisite"] = "sandbox artifact-shape regression; no live MMC was read",
            }),
            ["mmc"] = null,
            ["surface"] = new JsonObject
            {
                ["class"] = "MMCMainFrame",
                ["visible"] = true,
                ["owner"] = "none",
                ["bounds"] = new JsonArray(0, 0, 1280, 720),
            },
            ["L"] = new JsonObject
            {
                ["case"] = "L/ListAndColumns",
                ["measured"] = false,
                ["win32"] = new JsonObject
                {
                    ["class"] = "SysListView32",
                    ["rowCount"] = 3,
                    ["headerCount"] = 5,
                },
                ["uiaHeaders"] = new JsonArray(headers.Select(header => (JsonNode?)JsonValue.Create(header)).ToArray()),
            },
            ["liveMmcObservation"] = "none",
            ["serviceControl"] = "none",
        };
        WriteArtifact(outputPath, result);
        Console.WriteLine($"services: wrote sandbox L shape artifact to {outputPath}; no MMC or SCM observation was performed");
    }

    private static JsonArray ObserveManualDialogs(int pid, IntPtr mainWindow, IReadOnlyList<string> groups)
    {
        bool requestsManualGroup = groups.Any(group => group is "M" or "A" or "C");
        var observations = new JsonArray();
        if (!requestsManualGroup || Console.IsInputRedirected) return observations;

        Console.WriteLine("Read-only manual observation: if a relevant dialog is already open in this Services MMC console, press ENTER to record its controls. Do not start/stop/apply/connect or press dialog buttons. Type Q to skip.");
        string? answer = ReadManualAnswer();
        if (answer is null || answer.Trim().Equals("q", StringComparison.OrdinalIgnoreCase)) return observations;

        List<WinInfo> dialogs = FindOwnedVisibleWindows(pid, mainWindow)
            .Where(window => window.Class == "#32770" && window.Rect.Width > 0 && window.Rect.Height > 0)
            .ToList();
        if (!TryGetUniqueOwnedWindow(dialogs, out WinInfo? uniqueDialog) || uniqueDialog is null)
        {
            observations.Add(UnavailableObservation(dialogs.Count == 0 ? "no-owned-dialog" : "ambiguous-owned-dialogs"));
            return observations;
        }

        WinInfo window = uniqueDialog;
        try
        {
            VerifyOwner(pid, window.Hwnd, "manual dialog window");
            JsonObject controls = RunBounded(
                () => CaptureSafeControls(AutomationElement.FromHandle(window.Hwnd), 700),
                UiaReadDeadline,
                "manual MMC dialog control metadata");
            observations.Add(new JsonObject
            {
                ["class"] = window.Class,
            ["visible"] = true,
                ["ownerChainVerified"] = true,
                ["controls"] = controls,
                ["groupEffect"] = "unmeasured; observed controls are not attributed to fixture behavior",
            });
        }
        catch (Exception error) when (error is InvalidOperationException or TimeoutException or System.Runtime.InteropServices.COMException or ElementNotAvailableException)
        {
            observations.Add(new JsonObject
            {
                ["class"] = window.Class,
                ["observation"] = "unavailable",
                ["reason"] = error.GetType().Name,
                ["groupEffect"] = "unmeasured",
            });
        }

        return observations;
    }

    private static string ManualDialogObservationStatus(IReadOnlyList<string> groups, JsonArray observations)
    {
        if (!groups.Any(group => group is "M" or "A" or "C")) return "not requested";
        if (Console.IsInputRedirected) return "not attempted because input is redirected";
        int successful = observations.OfType<JsonObject>().Count(item => item["controls"] is JsonObject);
        int unavailable = observations.OfType<JsonObject>().Count(item => item["observation"]?.GetValue<string>() == "unavailable");
        return $"successful={successful}; unavailable={unavailable}; group effects remain unmeasured";
    }

    private static JsonObject CapturePageLayout(IntPtr propertySheet)
    {
        AutomationElement root = AutomationElement.FromHandle(propertySheet);
        List<AutomationElement> tabs = ProbeUia.OfType(root, ControlType.TabItem);
        JsonArray rows = new();
        var names = new List<string>();
        var selected = new List<string>();
        foreach (AutomationElement tab in tabs)
        {
            string name = ProbeUia.Clean(tab.Current.Name ?? string.Empty);
            string? label = SafeObservationLabel("TabItem", name);
            bool isSelected = tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? pattern)
                && ((SelectionItemPattern)pattern).Current.IsSelected;
            if (label is not null) names.Add(label);
            if (isSelected && label is not null) selected.Add(label);
            var row = new JsonObject { ["type"] = "TabItem", ["selected"] = isSelected };
            if (label is not null) row["label"] = label;
            rows.Add(row);
        }

        string? selectedPage = selected.Count == 1 ? selected[0] : null;
        return new JsonObject
        {
            ["tabs"] = rows,
            ["visiblePageCount"] = tabs.Count,
            ["allFourVisiblePageNamesObserved"] = HasExactClassicPageLayout(names, tabs.Count),
            ["selectedPage"] = selectedPage,
            ["unmeasuredPageNames"] = new JsonArray(names
                .Where(name => !string.Equals(name, selectedPage, StringComparison.Ordinal))
                .Select(name => (JsonNode?)JsonValue.Create(name)).ToArray()),
        };
    }

    private static void VerifyChildOwners(int pid, IntPtr root)
    {
        var children = new List<IntPtr>();
        Win32.EnumChildWindows(root, (hwnd, _) =>
        {
            children.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        foreach (IntPtr child in children) VerifyOwner(pid, child, "Properties control");
    }

    private static string ManualPageObservationStatus(IReadOnlyList<string> groups, JsonArray observations)
    {
        if (!groups.Any(group => group is "E" or "P")) return "not requested";
        if (Console.IsInputRedirected) return "not attempted because input is redirected";
        return SummarizeManualPageObservationStatus(groups, observations);
    }

    internal static string SummarizeManualPageObservationStatus(IReadOnlyList<string> groups, JsonArray observations)
    {
        if (!groups.Any(group => group is "E" or "P")) return "not requested";
        int successful = observations.OfType<JsonObject>().Count(item => item["activePageControls"] is JsonObject);
        int unavailable = observations.OfType<JsonObject>().Count(item => item["observation"]?.GetValue<string>() == "unavailable");
        string observation = successful + unavailable == 0 ? "no observation recorded" : "generic page controls only";
        return $"successful={successful}; unavailable={unavailable}; {observation}; fixture effects remain unmeasured";
    }

    internal static bool HasExactClassicPageNames(IEnumerable<string> names)
    {
        string[] observed = names.ToArray();
        return observed.Length == ClassicPageNames.Count
            && observed.Distinct(StringComparer.Ordinal).Count() == ClassicPageNames.Count
            && observed.ToHashSet(StringComparer.Ordinal).SetEquals(ClassicPageNames);
    }

    internal static bool HasExactClassicPageLayout(IEnumerable<string> names, int visibleTabCount) =>
        visibleTabCount == ClassicPageNames.Count && HasExactClassicPageNames(names);

    internal static string? SafeObservationLabel(string type, string name)
    {
        if (!SafeUiLabels.TryGetValue(type, out HashSet<string>? knownLabels)) return null;
        string normalized = ProbeUia.Clean(name);
        return knownLabels.FirstOrDefault(label => string.Equals(label, normalized, StringComparison.OrdinalIgnoreCase));
    }

    internal static JsonObject SanitizeObservationMetadata(JsonObject source)
    {
        var safe = new JsonObject();
        string type = source["type"]?.GetValue<string>() ?? string.Empty;
        foreach (string key in new[] { "type", "className", "rect", "focusable", "enabled", "offscreen", "hasFocus", "selected", "toggle", "expandState" })
        {
            if (source[key] is JsonNode value) safe[key] = value.DeepClone();
        }

        if (source["label"] is JsonValue labelValue && labelValue.TryGetValue(out string? label) && label is not null)
        {
            string? known = SafeObservationLabel(type, label);
            if (known is not null) safe["label"] = known;
        }

        return safe;
    }

    internal static IReadOnlyList<T> FilterOwnedWindows<T>(
        IEnumerable<T> windows,
        Func<T, bool> isVisible,
        Func<T, IntPtr> getWindow,
        Func<T, IntPtr> getOwner,
        IntPtr mainWindow,
        Func<IntPtr, IntPtr> ownerOf,
        Func<IntPtr, bool> belongsToProcess)
    {
        return windows.Where(window => isVisible(window)
                && getWindow(window) != mainWindow
                && belongsToProcess(getWindow(window))
                && OwnerChainReachesMain(getWindow(window), getOwner(window), mainWindow, ownerOf, belongsToProcess))
            .ToArray();
    }

    internal static bool TryGetUniqueOwnedWindow<T>(IReadOnlyList<T> windows, out T? unique)
    {
        unique = windows.Count == 1 ? windows[0] : default;
        return windows.Count == 1;
    }

    private static bool OwnerChainReachesMain(
        IntPtr window,
        IntPtr firstOwner,
        IntPtr mainWindow,
        Func<IntPtr, IntPtr> ownerOf,
        Func<IntPtr, bool> belongsToProcess)
    {
        var visited = new HashSet<IntPtr> { window };
        IntPtr current = firstOwner;
        while (current != IntPtr.Zero)
        {
            if (!visited.Add(current) || !belongsToProcess(current)) return false;
            if (current == mainWindow) return true;
            current = ownerOf(current);
        }

        return false;
    }

    private static List<WinInfo> FindOwnedVisibleWindows(int pid, IntPtr mainWindow)
    {
        List<WinInfo> windows = TopLevelWithoutTitles(pid);
        return FilterOwnedWindows(
            windows,
            window => window.Visible && window.Hwnd != mainWindow,
            window => window.Hwnd,
            window => window.Owner,
            mainWindow,
            handle => Win32Ext.GetWindow(handle, Wm.GW_OWNER),
            handle => IsOwnedByProcess(pid, handle)).ToList();
    }

    private static List<WinInfo> TopLevelWithoutTitles(int pid)
    {
        var windows = new List<WinInfo>();
        Win32.EnumWindows((hwnd, _) =>
        {
            Win32.GetWindowThreadProcessId(hwnd, out uint ownerPid);
            if (ownerPid != (uint)pid) return true;
            Win32.GetWindowRect(hwnd, out NativeRect rect);
            windows.Add(new WinInfo(
                hwnd,
                ProbeWindows.ClassOf(hwnd),
                string.Empty,
                Win32.IsWindowVisible(hwnd),
                Win32Ext.GetWindow(hwnd, Wm.GW_OWNER),
                rect));
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    private static List<WinInfo> ChildrenWithoutTitles(IntPtr parent)
    {
        var windows = new List<WinInfo>();
        Win32.EnumChildWindows(parent, (hwnd, _) =>
        {
            Win32.GetWindowRect(hwnd, out NativeRect rect);
            windows.Add(new WinInfo(
                hwnd,
                ProbeWindows.ClassOf(hwnd),
                string.Empty,
                Win32.IsWindowVisible(hwnd),
                Win32Ext.GetWindow(hwnd, Wm.GW_OWNER),
                rect));
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    private static bool IsOwnedByProcess(int pid, IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Win32Ext.IsWindow(hwnd)) return false;
        Win32.GetWindowThreadProcessId(hwnd, out uint ownerPid);
        return ownerPid == (uint)pid;
    }

    private static JsonObject CaptureSafeControls(AutomationElement root, int maxElements)
    {
        var elements = new List<AutomationElement>();
        bool truncated = false;
        foreach (ControlType controlType in SafeControlTypes)
        {
            foreach (AutomationElement element in ProbeUia.OfType(root, controlType))
            {
                if (elements.Count >= maxElements)
                {
                    truncated = true;
                    break;
                }
                elements.Add(element);
            }
            if (truncated) break;
        }

        var controls = new JsonArray();
        foreach (AutomationElement element in elements)
        {
            AutomationElement.AutomationElementInformation current = element.Current;
            string type = current.ControlType.ProgrammaticName.Replace("ControlType.", string.Empty, StringComparison.Ordinal);
            var item = new JsonObject
            {
                ["type"] = type,
                ["className"] = current.ClassName,
                ["rect"] = ProbeUia.Rect(current.BoundingRectangle),
                ["focusable"] = current.IsKeyboardFocusable,
                ["enabled"] = current.IsEnabled,
                ["offscreen"] = current.IsOffscreen,
                ["hasFocus"] = current.HasKeyboardFocus,
            };
            if (SafeUiLabels.ContainsKey(type))
            {
                string? label = SafeObservationLabel(type, current.Name ?? string.Empty);
                if (label is not null) item["label"] = label;
            }
            if (type == "TabItem" && element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? selection))
            {
                item["selected"] = ((SelectionItemPattern)selection).Current.IsSelected;
            }
            if (type is "CheckBox" or "RadioButton" && element.TryGetCurrentPattern(TogglePattern.Pattern, out object? toggle))
            {
                item["toggle"] = ((TogglePattern)toggle).Current.ToggleState.ToString();
            }
            controls.Add(SanitizeObservationMetadata(item));
        }

        return new JsonObject
        {
            ["format"] = "flat-fixed-control-metadata",
            ["controlCount"] = controls.Count,
            ["controls"] = controls,
            ["truncated"] = truncated,
        };
    }

    private static void AddUnmeasuredManualGroups(JsonArray unmeasured, IReadOnlyList<string> groups)
    {
        foreach (string description in ServicesCasesLE.ListCases.Concat(ServicesCasesPMAC.ListCases))
        {
            int slash = description.IndexOf('/');
            int colon = description.IndexOf(':');
            if (slash <= 0 || colon <= slash) continue;
            string group = description[..slash];
            if (group is not ("E" or "P" or "M" or "A" or "C") || !groups.Contains(group, StringComparer.Ordinal)) continue;
            unmeasured.Add(new JsonObject
            {
                ["case"] = description[..colon],
                ["measured"] = false,
                ["manualPrerequisite"] = description[(colon + 1)..].Trim(),
            });
        }
    }

    internal static void WriteArtifact(string outputPath, JsonObject result)
    {
        string? directory = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrWhiteSpace(directory)) throw new InvalidOperationException("The Services artifact path has no output directory.");
        Directory.CreateDirectory(directory);
        string temporary = outputPath + ".tmp";
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(
            result.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, outputPath, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static string? ReadManualAnswer()
    {
        using var cancellation = new CancellationTokenSource(ManualStepDeadline);
        try
        {
            return Console.In.ReadLineAsync(cancellation.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private static T RunBounded<T>(Func<T> operation, TimeSpan timeout, string label)
    {
        Task<T> task = Task.Run(operation);
        if (!task.Wait(timeout)) throw new TimeoutException($"{label} did not complete within {timeout.TotalSeconds:0} seconds.");
        return task.GetAwaiter().GetResult();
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
                    IntPtr mainWindow = candidateProcess.MainWindowHandle;
                    if (mainWindow == IntPtr.Zero) continue;
                    Win32.GetWindowThreadProcessId(mainWindow, out uint ownerPid);
                    Win32.GetWindowRect(mainWindow, out NativeRect rect);
                    if (ownerPid != (uint)candidateProcess.Id || !Win32.IsWindowVisible(mainWindow)
                        || Win32Ext.GetWindow(mainWindow, Wm.GW_OWNER) != IntPtr.Zero
                        || rect.Width <= 100 || rect.Height <= 100)
                        continue;

                    string image = candidateProcess.MainModule?.FileName ?? string.Empty;
                    string expected = Path.GetFullPath(Path.Combine(Environment.SystemDirectory, "mmc.exe"));
                    if (!SamePath(image, expected))
                        throw new InvalidOperationException($"refused: candidate Services window pid {candidateProcess.Id} is not the system mmc.exe image");
                    string title = ProbeWindows.TitleOf(mainWindow);
                    if (!IsLocalServicesTitle(title)) continue;
                    var window = new WinInfo(
                        mainWindow,
                        ProbeWindows.ClassOf(mainWindow),
                        title,
                        true,
                        IntPtr.Zero,
                        rect);
                    candidates.Add((candidateProcess, window));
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
        if (owner != (uint)process.Id || !Win32.IsWindowVisible(window.Hwnd)
            || Win32Ext.GetWindow(window.Hwnd, Wm.GW_OWNER) != IntPtr.Zero
            || !IsLocalServicesTitle(ProbeWindows.TitleOf(window.Hwnd)))
            throw new InvalidOperationException("refused: the local Services window identity changed during observation");
    }

    private static ListViewInfo FindServicesList(int pid, IntPtr main)
    {
        List<ListViewInfo> candidates = ChildrenWithoutTitles(main)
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

    private static JsonObject CaptureList(ListViewInfo list) => new()
    {
        ["case"] = "L/ListAndColumns",
        ["measured"] = true,
        ["win32"] = new JsonObject
        {
            ["class"] = "SysListView32",
            ["rowCount"] = list.RowCount,
            ["headerCount"] = list.HeaderCount,
        },
        ["uiaHeaders"] = new JsonArray(list.UiaHeaders.Select(name => (JsonNode?)JsonValue.Create(name)).ToArray()),
    };

    private static JsonObject CaptureWindowStructure(WinInfo window) => new()
    {
        ["class"] = window.Class,
        ["visible"] = window.Visible,
        ["owner"] = window.Owner == IntPtr.Zero ? "none" : "present",
        ["bounds"] = new JsonArray(window.Rect.Left, window.Rect.Top, window.Rect.Width, window.Rect.Height),
    };

    private static void VerifyOwner(int pid, IntPtr hwnd, string label)
    {
        Win32.GetWindowThreadProcessId(hwnd, out uint owner);
        if (owner != (uint)pid) throw new InvalidOperationException($"{label} 0x{hwnd:X} belongs to pid {owner}, not observed mmc.exe pid {pid}");
    }

    private static bool SamePath(string first, string second) =>
        string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);

    private static bool IsLocalServicesTitle(string title) =>
        title.Equals("Services", StringComparison.OrdinalIgnoreCase)
        || title.Equals("Services (Local)", StringComparison.OrdinalIgnoreCase);

    private sealed class ListViewInfo(IntPtr hwnd, int rowCount, IntPtr header, int headerCount)
    {
        internal IntPtr Hwnd { get; } = hwnd;
        internal int RowCount { get; } = rowCount;
        internal IntPtr Header { get; } = header;
        internal int HeaderCount { get; } = headerCount;
        internal List<string> UiaHeaders { get; set; } = new();
    }
}
