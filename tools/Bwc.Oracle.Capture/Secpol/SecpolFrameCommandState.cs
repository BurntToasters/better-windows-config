using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Automation;

namespace Bwc.Oracle.Capture.Secpol;

// Passively reads the already attached frame menu and visible UIA toolbars. It never opens a menu or invokes a command.
internal static class SecpolFrameCommandState
{
    private const uint MenuDisabled = 0x0002;
    private const uint MenuDisabledMask = 0x0003;
    private const uint MenuChecked = 0x0008;
    private const uint MenuSeparator = 0x0800;
    private const int MaxMenuDepth = 6;
    private const int MaxMenuItems = 300;
    private const int MaxUiSearchElements = 400;
    private const int MaxUiSearchDepth = 12;
    private const int MaxToolbarItems = 160;
    private const int MaxToolbarDepth = 8;
    private const int MaxLabelCharacters = 256;

    private sealed class MenuBudget
    {
        internal int Remaining = MaxMenuItems;
        internal bool Truncated;
        internal bool ReadFailed;
    }

    private sealed class UiBudget
    {
        internal int Remaining = MaxUiSearchElements;
        internal bool Truncated;
        internal readonly JsonArray Failures = [];
    }

    private sealed class ToolbarBudget
    {
        internal int Remaining = MaxToolbarItems;
        internal bool Truncated;
        internal int UnclassifiedControls;
    }

    internal static JsonObject Capture(IntPtr window, int expectedProcessId, DateTime deadline)
    {
        var nativeMenu = CaptureNativeMenu(window, expectedProcessId, deadline);
        var toolbars = CaptureToolbars(window, expectedProcessId, deadline);
        bool observed = nativeMenu["status"]?.GetValue<string>() == "observed"
            || toolbars["status"]?.GetValue<string>() == "observed";
        bool staticSourcesCaptured = nativeMenu["status"]?.GetValue<string>() == "observed"
            && toolbars["status"]?.GetValue<string>() == "observed"
            && nativeMenu["truncated"]?.GetValue<bool>() != true
            && toolbars["truncated"]?.GetValue<bool>() != true;
        return new JsonObject
        {
            ["status"] = observed ? "observed" : "unknown",
            ["completeness"] = "incomplete",
            ["staticSourcesCompleteness"] = staticSourcesCaptured ? "captured" : "incomplete",
            ["selectedPathVerified"] = true,
            ["nativeMenu"] = nativeMenu,
            ["uiaToolbars"] = toolbars,
            ["dynamicSubmenus"] = new JsonObject
            {
                ["status"] = "unknown-not-opened",
                ["reason"] = "The inventory never opens a submenu; only items already present in attached HMENU handles are observed.",
            },
            ["contextMenus"] = new JsonObject
            {
                ["status"] = "unknown-not-materialized",
                ["reason"] = "No context menu is opened or queried during frame command inventory.",
            },
            ["bounds"] = new JsonObject
            {
                ["maxMenuDepth"] = MaxMenuDepth,
                ["maxMenuItems"] = MaxMenuItems,
                ["maxUiSearchElements"] = MaxUiSearchElements,
                ["maxUiSearchDepth"] = MaxUiSearchDepth,
                ["maxToolbarItems"] = MaxToolbarItems,
                ["maxToolbarDepth"] = MaxToolbarDepth,
                ["maxLabelCharacters"] = MaxLabelCharacters,
            },
            ["safety"] = new JsonObject
            {
                ["commandsActivated"] = false,
                ["menusOpened"] = false,
                ["inputSent"] = false,
                ["policyStateChanged"] = false,
            },
        };
    }

    internal static JsonObject SelectionMismatch(IReadOnlyList<SecpolInventory.PathPart> expected,
        IReadOnlyList<SecpolInventory.PathPart>? actual, string reason) => new()
    {
        ["status"] = "selection-mismatch",
        ["completeness"] = "incomplete",
        ["selectedPathVerified"] = false,
        ["expectedSelectedPath"] = new JsonArray(expected.Select(part => (JsonNode?)JsonValue.Create(part.Name)).ToArray()),
        ["actualSelectedPath"] = actual is null
            ? null
            : new JsonArray(actual.Select(part => (JsonNode?)JsonValue.Create(part.Name)).ToArray()),
        ["reason"] = reason,
        ["nativeMenu"] = new JsonObject { ["status"] = "not-read-selection-mismatch", ["items"] = new JsonArray() },
        ["uiaToolbars"] = new JsonObject { ["status"] = "not-read-selection-mismatch", ["items"] = new JsonArray() },
        ["dynamicSubmenus"] = new JsonObject { ["status"] = "unknown-not-opened" },
        ["contextMenus"] = new JsonObject { ["status"] = "unknown-not-materialized" },
        ["safety"] = new JsonObject
        {
            ["commandsActivated"] = false,
            ["menusOpened"] = false,
            ["inputSent"] = false,
            ["policyStateChanged"] = false,
        },
    };

    internal static JsonObject ObservationFailure(IReadOnlyList<SecpolInventory.PathPart> expected,
        IReadOnlyList<SecpolInventory.PathPart>? actual, string reason, bool selectedPathVerified) => new()
    {
        ["status"] = "unknown-capture-failure",
        ["completeness"] = "incomplete",
        ["selectedPathVerified"] = selectedPathVerified,
        ["expectedSelectedPath"] = new JsonArray(expected.Select(part => (JsonNode?)JsonValue.Create(part.Name)).ToArray()),
        ["actualSelectedPath"] = actual is null
            ? null
            : new JsonArray(actual.Select(part => (JsonNode?)JsonValue.Create(part.Name)).ToArray()),
        ["reason"] = reason,
        ["nativeMenu"] = new JsonObject { ["status"] = "unknown-capture-failure", ["items"] = new JsonArray() },
        ["uiaToolbars"] = new JsonObject { ["status"] = "unknown-capture-failure", ["items"] = new JsonArray() },
        ["dynamicSubmenus"] = new JsonObject { ["status"] = "unknown-not-opened" },
        ["contextMenus"] = new JsonObject { ["status"] = "unknown-not-materialized" },
        ["safety"] = new JsonObject
        {
            ["commandsActivated"] = false,
            ["menusOpened"] = false,
            ["inputSent"] = false,
            ["policyStateChanged"] = false,
        },
    };

    private static JsonObject CaptureNativeMenu(IntPtr window, int expectedProcessId, DateTime deadline)
    {
        SecpolInventory.CheckDeadline(deadline, "Secpol frame menu window identity");
        uint threadId = Win32.GetWindowThreadProcessId(window, out uint processId);
        SecpolInventory.CheckDeadline(deadline, "Secpol frame menu window identity");
        if (threadId == 0 || processId != (uint)expectedProcessId)
        {
            return new JsonObject { ["status"] = "unknown-window-identity", ["items"] = new JsonArray() };
        }

        IntPtr menu = Win32.GetMenu(window);
        SecpolInventory.CheckDeadline(deadline, "Secpol frame GetMenu");
        if (menu == IntPtr.Zero)
        {
            return new JsonObject
            {
                ["status"] = "unknown-no-attached-hmenu",
                ["items"] = new JsonArray(),
                ["method"] = "GetMenu on the verified frame HWND; no menu was attached",
            };
        }

        var budget = new MenuBudget();
        JsonArray items = ReadMenu(menu, [], 0, budget, deadline);
        return new JsonObject
        {
            ["status"] = budget.ReadFailed ? "partial" : "observed",
            ["method"] = "passive GetMenu/GetMenuItemCount/GetSubMenu/GetMenuItemID/GetMenuState/GetMenuStringW",
            ["items"] = items,
            ["itemCount"] = items.Count,
            ["truncated"] = budget.Truncated,
            ["readFailed"] = budget.ReadFailed,
        };
    }

    private static JsonArray ReadMenu(IntPtr menu, IReadOnlyList<string> parentPath, int depth, MenuBudget budget, DateTime deadline)
    {
        var items = new JsonArray();
        SecpolInventory.CheckDeadline(deadline, "Secpol frame HMENU count");
        int count = Win32.GetMenuItemCount(menu);
        SecpolInventory.CheckDeadline(deadline, "Secpol frame HMENU count");
        if (count < 0)
        {
            budget.ReadFailed = true;
            return items;
        }

        if (count > budget.Remaining)
        {
            count = budget.Remaining;
            budget.Truncated = true;
        }

        int index = 0;
        for (; index < count && budget.Remaining > 0; index++)
        {
            SecpolInventory.CheckDeadline(deadline, "Secpol frame HMENU item read");
            var label = new StringBuilder(MaxLabelCharacters + 1);
            int copied = Win32.GetMenuStringW(menu, (uint)index, label, label.Capacity, Wm.MF_BYPOSITION);
            uint state = Win32.GetMenuState(menu, (uint)index, Wm.MF_BYPOSITION);
            IntPtr submenu = Win32.GetSubMenu(menu, index);
            SecpolInventory.CheckDeadline(deadline, "Secpol frame HMENU state read");
            bool stateKnown = state != uint.MaxValue;
            bool separator = stateKnown && (state & MenuSeparator) != 0;
            bool popup = submenu != IntPtr.Zero;
            uint? id = popup || separator ? null : Win32.GetMenuItemID(menu, index);
            if (id == uint.MaxValue) id = null;
            var path = new List<string>(parentPath) { CleanMenuLabel(label.ToString()) };
            var item = new JsonObject
            {
                ["index"] = index,
                ["path"] = new JsonArray(path.Select(part => (JsonNode?)JsonValue.Create(part)).ToArray()),
                ["rawLabel"] = label.ToString(),
                ["label"] = CleanMenuLabel(label.ToString()),
                ["labelTruncated"] = copied >= MaxLabelCharacters,
                ["commandId"] = id is null ? null : JsonValue.Create(id.Value),
                ["kind"] = separator ? "separator" : popup ? "submenu" : "command",
                ["enabled"] = stateKnown ? (state & MenuDisabledMask) == 0 : null,
                ["checked"] = stateKnown ? (state & MenuChecked) != 0 : null,
                ["stateStatus"] = stateKnown ? "observed" : "unknown-getmenustate-failed",
                ["popupItemsMaterialized"] = popup,
            };
            if (!stateKnown) budget.ReadFailed = true;

            budget.Remaining--;
            if (popup)
            {
                if (depth >= MaxMenuDepth)
                {
                    item["childrenStatus"] = "unknown-depth-limit";
                    budget.Truncated = true;
                }
                else
                {
                    item["items"] = ReadMenu(submenu, path, depth + 1, budget, deadline);
                    item["childrenStatus"] = "observed-attached-submenu";
                }
            }
            items.Add(item);
        }
        if (index < count) budget.Truncated = true;
        return items;
    }

    private static JsonObject CaptureToolbars(IntPtr window, int expectedProcessId, DateTime deadline)
    {
        SecpolInventory.CheckDeadline(deadline, "Secpol frame UIA window identity");
        uint threadId = Win32.GetWindowThreadProcessId(window, out uint processId);
        SecpolInventory.CheckDeadline(deadline, "Secpol frame UIA window identity");
        if (threadId == 0 || processId != (uint)expectedProcessId)
            return new JsonObject { ["status"] = "unknown-window-identity", ["items"] = new JsonArray() };

        var search = new UiBudget();
        var toolbarBudget = new ToolbarBudget();
        var toolbars = new JsonArray();
        AutomationElement root;
        try
        {
            root = AutomationElement.FromHandle(window);
        }
        catch (Exception error) when (IsUiaReadError(error))
        {
            return new JsonObject
            {
                ["status"] = "unknown-uia-root",
                ["items"] = new JsonArray(),
                ["failures"] = new JsonArray(error.GetType().Name),
            };
        }

        var pending = new Queue<(AutomationElement Element, int Depth)>();
        pending.Enqueue((root, 0));
        int inspected = 0;
        while (pending.Count > 0)
        {
            SecpolInventory.CheckDeadline(deadline, "Secpol frame UIA toolbar search");
            if (search.Remaining <= 0)
            {
                search.Truncated = true;
                break;
            }

            (AutomationElement element, int depth) = pending.Dequeue();
            search.Remaining--;
            inspected++;
            ControlType type;
            bool offscreen;
            try
            {
                type = element.Current.ControlType;
                offscreen = element.Current.IsOffscreen;
            }
            catch (Exception error) when (IsUiaReadError(error))
            {
                search.Failures.Add(error.GetType().Name);
                continue;
            }

            if (type == ControlType.ToolBar)
            {
                JsonObject toolbar = CaptureToolbar(element, toolbars.Count, offscreen, toolbarBudget, deadline);
                toolbars.Add(toolbar);
                continue;
            }

            if (depth >= MaxUiSearchDepth)
            {
                SecpolInventory.CheckDeadline(deadline, "Secpol frame toolbar depth bound");
                if (TreeWalker.ControlViewWalker.GetFirstChild(element) is not null) search.Truncated = true;
                continue;
            }
            List<AutomationElement> children = ReadControlChildren(element, search.Remaining, out bool overLimit, deadline);
            if (overLimit) search.Truncated = true;
            foreach (AutomationElement child in children)
            {
                if (search.Remaining <= pending.Count)
                {
                    search.Truncated = true;
                    break;
                }
                pending.Enqueue((child, depth + 1));
            }
        }

        bool truncated = search.Truncated || toolbarBudget.Truncated;
        string status = toolbars.Count > 0
            ? (search.Failures.Count > 0 || search.Truncated || toolbarBudget.Truncated || toolbarBudget.UnclassifiedControls > 0 ? "partial" : "observed")
            : "unknown-no-uia-toolbar";
        return new JsonObject
        {
            ["status"] = status,
            ["method"] = "bounded read-only UIA control-view walk; visible toolbar command state properties only",
            ["toolbarCount"] = toolbars.Count,
            ["toolbars"] = toolbars,
            ["items"] = new JsonArray(toolbars.OfType<JsonObject>()
                .SelectMany(toolbar => (toolbar["items"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                .Select(item => (JsonNode?)item.DeepClone()).ToArray()),
            ["searchElementsRead"] = inspected,
            ["searchElementLimit"] = MaxUiSearchElements,
            ["searchDepthLimit"] = MaxUiSearchDepth,
            ["unclassifiedToolbarControls"] = toolbarBudget.UnclassifiedControls,
            ["truncated"] = truncated,
            ["failures"] = search.Failures,
        };
    }

    private static JsonObject CaptureToolbar(AutomationElement toolbar, int ordinal, bool toolbarOffscreen, ToolbarBudget budget, DateTime deadline)
    {
        string name = ReadProperty(() => toolbar.Current.Name, budget, deadline, "toolbar-name");
        string automationId = ReadProperty(() => toolbar.Current.AutomationId, budget, deadline, "toolbar-automation-id");
        var items = new JsonArray();
        var pending = new Queue<(AutomationElement Element, int Depth, List<int> Path)>();
        List<AutomationElement> roots = ReadControlChildren(toolbar, budget.Remaining, out bool rootsTruncated, deadline);
        budget.Truncated |= rootsTruncated;
        for (int index = 0; index < roots.Count; index++) pending.Enqueue((roots[index], 1, [index]));

        while (pending.Count > 0)
        {
            SecpolInventory.CheckDeadline(deadline, "Secpol frame toolbar command read");
            if (budget.Remaining <= 0)
            {
                budget.Truncated = true;
                break;
            }

            (AutomationElement element, int depth, List<int> path) = pending.Dequeue();
            budget.Remaining--;
            ControlType type;
            bool offscreen;
            try
            {
                type = element.Current.ControlType;
                offscreen = element.Current.IsOffscreen;
            }
            catch (Exception error) when (IsUiaReadError(error))
            {
                budget.UnclassifiedControls++;
                continue;
            }

            if (IsCommandControl(type))
            {
                if (!toolbarOffscreen && !offscreen)
                    items.Add(CaptureToolbarCommand(element, type, ordinal, name, automationId, path, deadline));
            }
            else if (!string.Equals(type.ProgrammaticName, "ControlType.Separator", StringComparison.Ordinal))
            {
                budget.UnclassifiedControls++;
            }

            if (depth >= MaxToolbarDepth)
            {
                SecpolInventory.CheckDeadline(deadline, "Secpol toolbar depth bound");
                if (TreeWalker.ControlViewWalker.GetFirstChild(element) is not null) budget.Truncated = true;
                continue;
            }
            List<AutomationElement> children = ReadControlChildren(element, budget.Remaining, out bool childrenTruncated, deadline);
            if (childrenTruncated) budget.Truncated = true;
            for (int index = 0; index < children.Count; index++)
            {
                if (budget.Remaining <= pending.Count)
                {
                    budget.Truncated = true;
                    break;
                }
                var childPath = new List<int>(path) { index };
                pending.Enqueue((children[index], depth + 1, childPath));
            }
        }

        return new JsonObject
        {
            ["ordinal"] = ordinal,
            ["name"] = name,
            ["automationId"] = automationId,
            ["visible"] = !toolbarOffscreen,
            ["items"] = items,
            ["itemCount"] = items.Count,
            ["unclassifiedControls"] = budget.UnclassifiedControls,
        };
    }

    private static JsonObject CaptureToolbarCommand(AutomationElement element, ControlType type, int toolbarOrdinal,
        string toolbarName, string toolbarAutomationId, IReadOnlyList<int> path, DateTime deadline)
    {
        string? name = null;
        string? automationId = null;
        string? className = null;
        bool? enabled = null;
        string? checkedState = null;
        string checkStatus = "unknown-no-toggle-pattern";
        string? errorType = null;
        try
        {
            SecpolInventory.CheckDeadline(deadline, "Secpol toolbar command properties");
            AutomationElement.AutomationElementInformation current = element.Current;
            name = CleanMenuLabel(current.Name ?? string.Empty);
            SecpolInventory.CheckDeadline(deadline, "Secpol toolbar command properties");
            automationId = current.AutomationId;
            className = current.ClassName;
            enabled = current.IsEnabled;
            SecpolInventory.CheckDeadline(deadline, "Secpol toolbar command pattern lookup");
            if (element.TryGetCurrentPattern(TogglePattern.Pattern, out object? pattern))
            {
                checkedState = ((TogglePattern)pattern).Current.ToggleState.ToString();
                checkStatus = "observed-toggle-pattern";
            }
        }
        catch (Exception error) when (IsUiaReadError(error))
        {
            errorType = error.GetType().Name;
        }

        return new JsonObject
        {
            ["toolbarOrdinal"] = toolbarOrdinal,
            ["toolbarName"] = toolbarName,
            ["toolbarAutomationId"] = toolbarAutomationId,
            ["childPath"] = new JsonArray(path.Select(index => (JsonNode?)JsonValue.Create(index)).ToArray()),
            ["controlType"] = type.ProgrammaticName.Replace("ControlType.", string.Empty, StringComparison.Ordinal),
            ["name"] = name,
            ["automationId"] = automationId,
            ["className"] = className,
            ["enabled"] = enabled,
            ["checked"] = checkedState,
            ["checkedStatus"] = checkStatus,
            ["readErrorType"] = errorType,
        };
    }

    private static List<AutomationElement> ReadControlChildren(AutomationElement parent, int maximum, out bool truncated, DateTime deadline)
    {
        var children = new List<AutomationElement>();
        truncated = false;
        SecpolInventory.CheckDeadline(deadline, "Secpol frame UIA first child lookup");
        AutomationElement? child = TreeWalker.ControlViewWalker.GetFirstChild(parent);
        while (child is not null)
        {
            SecpolInventory.CheckDeadline(deadline, "Secpol frame UIA child enumeration");
            if (children.Count >= Math.Max(0, maximum))
            {
                truncated = true;
                break;
            }
            children.Add(child);
            child = TreeWalker.ControlViewWalker.GetNextSibling(child);
        }
        return children;
    }

    private static bool IsCommandControl(ControlType type) => type == ControlType.Button
        || type == ControlType.MenuItem
        || type == ControlType.CheckBox
        || type == ControlType.RadioButton
        || string.Equals(type.ProgrammaticName, "ControlType.SplitButton", StringComparison.Ordinal);

    private static string ReadProperty(Func<string> read, ToolbarBudget budget, DateTime deadline, string failure)
    {
        try
        {
            SecpolInventory.CheckDeadline(deadline, "Secpol frame " + failure);
            return read() ?? string.Empty;
        }
        catch (Exception error) when (IsUiaReadError(error))
        {
            budget.UnclassifiedControls++;
            return string.Empty;
        }
    }

    private static bool IsUiaReadError(Exception error) => error is ElementNotAvailableException
        or InvalidOperationException
        or System.Runtime.InteropServices.COMException
        or System.ComponentModel.Win32Exception;

    private static string CleanMenuLabel(string raw)
    {
        int accelerator = raw.IndexOf('\t');
        string text = accelerator >= 0 ? raw[..accelerator] : raw;
        return text.Replace("&&", "\u0001", StringComparison.Ordinal)
            .Replace("&", string.Empty, StringComparison.Ordinal)
            .Replace("\u0001", "&", StringComparison.Ordinal)
            .Trim();
    }
}
