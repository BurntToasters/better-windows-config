using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows.Automation;
using Bwc.Oracle.Capture.Gpedit.Probe;

namespace Bwc.Oracle.Capture.Secpol;

internal sealed record NativeTabSelectionObservation(
    bool Verified,
    int? SelectedIndex,
    int ItemIndex,
    JsonObject Evidence);

// Integer-only native tab count/index observation. It deliberately does not map native order to UIA labels.
internal static class SecpolNativeTabControl
{
    private const uint TcmGetItemCount = 0x1304;
    private const uint TcmGetCurSel = 0x130B;
    private const uint MessageTimeoutMilliseconds = 2000;
    private const int MaxTabs = 32;

    internal static NativeTabSelectionObservation Observe(
        AutomationElement tabControl,
        AutomationElement requestedTabItem,
        IntPtr verifiedDialogWindow,
        int expectedProcessId,
        DateTime deadline)
    {
        int processId;
        int nativeHandle;
        string className;
        bool offscreen;
        try
        {
            AutomationElement.AutomationElementInformation current = tabControl.Current;
            processId = current.ProcessId;
            nativeHandle = current.NativeWindowHandle;
            className = current.ClassName;
            offscreen = current.IsOffscreen;
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException)
        {
            return Unverified("UIA tab control identity could not be read: " + error.GetType().Name);
        }

        if (processId != expectedProcessId) return Unverified($"UIA tab control belongs to pid {processId}, expected verified dialog pid {expectedProcessId}.");
        if (!IsTabClass(className)) return Unverified($"UIA tab control class '{className}' is not a supported SysTabControl32.");
        if (nativeHandle == 0) return Unverified("UIA tab control did not expose a native HWND.");
        if (offscreen) return Unverified("UIA tab control is offscreen.");

        IntPtr tabHwnd = new(nativeHandle);
        string? identityFailure = VerifyIdentity(tabHwnd, className, verifiedDialogWindow, expectedProcessId);
        if (identityFailure is not null) return Unverified(identityFailure, tabHwnd);

        DateTime deadlineLimit = deadline;
        SecpolInventory.CheckDeadline(deadlineLimit, "Secpol native tab item lookup");
        List<AutomationElement> tabItems = ProbeUia.OfType(tabControl, ControlType.TabItem, TreeScope.Children);
        SecpolInventory.CheckDeadline(deadlineLimit, "Secpol native tab item lookup");
        int itemIndex = FindTabItemIndex(tabItems, requestedTabItem, deadline);
        if (itemIndex < 0) return Unverified("requested TabItem was not a direct child in the bounded UIA tab order.", tabHwnd);

        bool countResponded = Win32.SendMessageTimeoutW(tabHwnd, TcmGetItemCount, IntPtr.Zero, IntPtr.Zero,
            Msg.SMTO_ABORTIFHUNG, MessageTimeoutMilliseconds, out IntPtr countResult);
        int countError = countResponded ? 0 : Marshal.GetLastWin32Error();
        if (!countResponded) return Unverified(MessageFailure("TCM_GETITEMCOUNT", countError), tabHwnd);
        int nativeCount = countResult.ToInt32();
        if (nativeCount <= 0 || nativeCount > MaxTabs)
            return Unverified($"TCM_GETITEMCOUNT returned {nativeCount}; expected 1..{MaxTabs}.", tabHwnd);
        if (nativeCount != tabItems.Count)
            return Unverified($"TCM_GETITEMCOUNT returned {nativeCount}, but UIA exposed {tabItems.Count} direct TabItems.", tabHwnd);

        bool selectionResponded = Win32.SendMessageTimeoutW(tabHwnd, TcmGetCurSel, IntPtr.Zero, IntPtr.Zero,
            Msg.SMTO_ABORTIFHUNG, MessageTimeoutMilliseconds, out IntPtr selectionResult);
        int selectionError = selectionResponded ? 0 : Marshal.GetLastWin32Error();
        if (!selectionResponded) return Unverified(MessageFailure("TCM_GETCURSEL", selectionError), tabHwnd);
        int selectedIndex = selectionResult.ToInt32();
        if (selectedIndex < 0 || selectedIndex >= nativeCount)
            return Unverified($"TCM_GETCURSEL returned invalid index {selectedIndex} for {nativeCount} tabs.", tabHwnd);

        identityFailure = VerifyIdentity(tabHwnd, className, verifiedDialogWindow, expectedProcessId);
        if (identityFailure is not null) return Unverified("tab identity changed after selection read: " + identityFailure, tabHwnd);
        SecpolInventory.CheckDeadline(deadlineLimit, "Secpol native tab selection verification");

        return new(true, selectedIndex, itemIndex, new JsonObject
        {
            ["status"] = "native-state-observed",
            ["method"] = "integer-only TCM_GETITEMCOUNT and TCM_GETCURSEL; UIA tab labels and native index order are not mapped",
            ["class"] = className,
            ["nativeWindowClass"] = ProbeWindows.ClassOf(tabHwnd),
            ["hwnd"] = "0x" + tabHwnd.ToString("X"),
            ["ownerPid"] = expectedProcessId,
            ["visible"] = true,
            ["targetDialogChildVerified"] = true,
            ["messageTimeoutMilliseconds"] = MessageTimeoutMilliseconds,
            ["nativeTabCount"] = nativeCount,
            ["uiaTabItemCount"] = tabItems.Count,
            ["nativeSelectedIndex"] = selectedIndex,
            ["uiaEnumerationIndexForInspectedItem"] = itemIndex,
            ["nativeToUiaLabelMappingVerified"] = false,
            ["nativeTabTextRead"] = false,
            ["remoteMemoryUsed"] = false,
            ["inputSent"] = false,
        });
    }

    private static string? VerifyIdentity(IntPtr tabHwnd, string expectedClass, IntPtr dialogHwnd, int expectedProcessId)
    {
        if (!Win32Ext.IsWindow(tabHwnd)) return "native tab HWND is no longer a window";
        if (!Win32.IsWindowVisible(tabHwnd)) return "native tab HWND is not visible";
        string nativeClass = ProbeWindows.ClassOf(tabHwnd);
        if (!IsTabClass(nativeClass) || !string.Equals(nativeClass, expectedClass, StringComparison.Ordinal))
            return "native tab HWND class does not exactly match the verified UIA tab class";
        Win32.GetWindowThreadProcessId(tabHwnd, out uint ownerPid);
        if (ownerPid != (uint)expectedProcessId) return $"native tab HWND belongs to pid {ownerPid}, expected {expectedProcessId}";
        Win32.GetWindowThreadProcessId(dialogHwnd, out uint dialogPid);
        if (dialogPid != (uint)expectedProcessId) return $"Properties dialog belongs to pid {dialogPid}, expected {expectedProcessId}";
        bool isDialogChild = ProbeWindows.Children(dialogHwnd).Any(child => child.Hwnd == tabHwnd && child.Class == expectedClass);
        if (!isDialogChild) return "native tab HWND is not a descendant of the verified Properties dialog";
        return null;
    }

    private static bool IsTabClass(string className) =>
        string.Equals(className, "SysTabControl32", StringComparison.Ordinal)
        || className.StartsWith("WindowsForms10.SysTabControl32.", StringComparison.Ordinal);

    private static int FindTabItemIndex(IReadOnlyList<AutomationElement> items, AutomationElement requested, DateTime deadline)
    {
        int[] requestedRuntimeId;
        try { requestedRuntimeId = requested.GetRuntimeId(); }
        catch (InvalidOperationException) { requestedRuntimeId = []; }
        SecpolInventory.CheckDeadline(deadline, "Secpol tab item runtime identity read");
        if (requestedRuntimeId.Length > 0)
        {
            List<int> runtimeMatches = items.Select((item, index) => (item, index))
                .Where(entry => entry.item.GetRuntimeId().SequenceEqual(requestedRuntimeId))
                .Select(entry => entry.index)
                .ToList();
            if (runtimeMatches.Count == 1) return runtimeMatches[0];
        }

        string requestedName = ProbeUia.Clean(ProbeUia.NameOf(requested));
        SecpolInventory.CheckDeadline(deadline, "Secpol tab item label mapping");
        if (string.IsNullOrWhiteSpace(requestedName)) return -1;
        List<int> namedMatches = items.Select((item, index) => (item, index))
            .Where(entry => string.Equals(ProbeUia.Clean(ProbeUia.NameOf(entry.item)), requestedName, StringComparison.Ordinal))
            .Select(entry => entry.index)
            .ToList();
        SecpolInventory.CheckDeadline(deadline, "Secpol tab item label mapping");
        return namedMatches.Count == 1 ? namedMatches[0] : -1;
    }

    private static string MessageFailure(string message, int error) => error == 0
        ? $"{message} did not reply within {MessageTimeoutMilliseconds} ms."
        : $"{message} did not reply within {MessageTimeoutMilliseconds} ms (win32={error}).";

    private static NativeTabSelectionObservation Unverified(string reason, IntPtr hwnd = default) =>
        new(false, null, -1, new JsonObject
        {
            ["status"] = "unverified",
            ["hwnd"] = hwnd == IntPtr.Zero ? null : "0x" + hwnd.ToString("X"),
            ["reason"] = reason,
            ["nativeTabTextRead"] = false,
            ["remoteMemoryUsed"] = false,
            ["inputSent"] = false,
        });
}
