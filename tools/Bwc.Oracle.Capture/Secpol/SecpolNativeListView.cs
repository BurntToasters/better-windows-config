using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows.Automation;
using Bwc.Oracle.Capture.Gpedit.Probe;

namespace Bwc.Oracle.Capture.Secpol;

internal sealed record NativeListViewObservation(
    bool Applicable,
    bool CountVerified,
    int? NativeRowCount,
    int UiAutomationRowCount,
    bool? CountMismatch,
    JsonObject Evidence);

// Adds one integer-only corroborating count. It never reads native row text or allocates memory in the target process.
internal static class SecpolNativeListView
{
    private const int MessageTimeoutMilliseconds = 2000;

    internal static NativeListViewObservation Observe(
        AutomationElement listElement,
        int uiAutomationRowCount,
        int expectedProcessId,
        IntPtr verifiedMainWindow)
    {
        string automationClass;
        int automationProcessId;
        int nativeHandle;
        bool isOffscreen;
        try
        {
            AutomationElement.AutomationElementInformation current = listElement.Current;
            automationClass = current.ClassName;
            automationProcessId = current.ProcessId;
            nativeHandle = current.NativeWindowHandle;
            isOffscreen = current.IsOffscreen;
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException)
        {
            return Unverified(uiAutomationRowCount, "UIA list identity could not be read: " + error.GetType().Name + ": " + error.Message);
        }

        if (!IsSysListViewClass(automationClass))
        {
            return new(false, false, null, uiAutomationRowCount, null, new JsonObject
            {
                ["status"] = "not-applicable",
                ["class"] = automationClass,
                ["uiaAccessibleRowCount"] = uiAutomationRowCount,
                ["reason"] = "the UIA control is not a SysListView32; no native list-view message was sent",
                ["namesSynthesized"] = false,
            });
        }

        if (automationProcessId != expectedProcessId)
            return Unverified(uiAutomationRowCount, $"UIA SysListView32 belongs to pid {automationProcessId}, expected verified pid {expectedProcessId}.");
        if (nativeHandle == 0)
            return Unverified(uiAutomationRowCount, "UIA SysListView32 did not expose a native HWND.");
        if (isOffscreen)
            return Unverified(uiAutomationRowCount, "UIA SysListView32 is offscreen; no native list-view message was sent.");

        IntPtr listHwnd = new(nativeHandle);
        string? verificationFailure = VerifyListWindow(listHwnd, expectedProcessId, verifiedMainWindow, automationClass);
        if (verificationFailure is not null)
            return Unverified(uiAutomationRowCount, verificationFailure, listHwnd);

        bool responded = Win32.SendMessageTimeoutW(
            listHwnd,
            Msg.LVM_GETITEMCOUNT,
            IntPtr.Zero,
            IntPtr.Zero,
            Msg.SMTO_ABORTIFHUNG,
            MessageTimeoutMilliseconds,
            out IntPtr countResult);
        int messageError = responded ? 0 : Marshal.GetLastWin32Error();
        verificationFailure = VerifyListWindow(listHwnd, expectedProcessId, verifiedMainWindow, automationClass);
        if (verificationFailure is not null)
            return Unverified(uiAutomationRowCount, "list identity changed after LVM_GETITEMCOUNT: " + verificationFailure, listHwnd);
        if (!responded)
        {
            string reason = messageError == 0
                ? $"SysListView32 did not answer LVM_GETITEMCOUNT within {MessageTimeoutMilliseconds} ms."
                : $"SysListView32 did not answer LVM_GETITEMCOUNT within {MessageTimeoutMilliseconds} ms ({new Win32Exception(messageError).GetType().Name}, win32={messageError}).";
            return Unverified(uiAutomationRowCount, reason, listHwnd);
        }

        int nativeRows = countResult.ToInt32();
        if (nativeRows < 0)
            return Unverified(uiAutomationRowCount, $"LVM_GETITEMCOUNT returned invalid negative count {nativeRows}.", listHwnd);

        bool mismatch = nativeRows != uiAutomationRowCount;
        return new(true, true, nativeRows, uiAutomationRowCount, mismatch, new JsonObject
        {
            ["status"] = mismatch ? "mismatch" : "verified-match",
            ["class"] = automationClass,
            ["nativeWindowClass"] = ProbeWindows.ClassOf(listHwnd),
            ["hwnd"] = "0x" + listHwnd.ToString("X"),
            ["ownerPid"] = expectedProcessId,
            ["visible"] = true,
            ["targetChildWindowVerified"] = true,
            ["message"] = "LVM_GETITEMCOUNT (0x1004), SMTO_ABORTIFHUNG, bounded integer reply only",
            ["messageTimeoutMilliseconds"] = MessageTimeoutMilliseconds,
            ["uiaAccessibleRowCount"] = uiAutomationRowCount,
            ["nativeItemCount"] = nativeRows,
            ["countsMatch"] = !mismatch,
            ["mismatchMeansIncomplete"] = mismatch,
            ["namesSynthesized"] = false,
            ["remoteMemoryUsed"] = false,
            ["inputSent"] = false,
        });
    }

    internal static bool RequiresIncompleteObservation(NativeListViewObservation observation, bool uiAutomationTruncated) =>
        uiAutomationTruncated
        || observation.Applicable && (!observation.CountVerified || observation.CountMismatch == true);

    internal static string Completeness(NativeListViewObservation observation, bool uiAutomationTruncated, bool cellValuesTruncated = false) =>
        observation.CountMismatch == true ? "incomplete-ui-automation-native-row-count-mismatch"
        : observation.Applicable && !observation.CountVerified ? "incomplete-native-row-count-unverified"
        : cellValuesTruncated ? "incomplete-cell-value-observation-truncated"
        : uiAutomationTruncated ? "incomplete-ui-automation-row-observation-truncated"
        : "observed-row-counts-match-or-native-list-view-not-applicable";

    private static string? VerifyListWindow(IntPtr listHwnd, int expectedProcessId, IntPtr mainWindow, string expectedClass)
    {
        if (!Win32Ext.IsWindow(listHwnd)) return "the UIA native HWND is no longer a window";
        if (!Win32.IsWindowVisible(listHwnd)) return "the UIA native HWND is no longer visible";
        string nativeClass = ProbeWindows.ClassOf(listHwnd);
        if (!IsSysListViewClass(nativeClass) || !string.Equals(nativeClass, expectedClass, StringComparison.Ordinal))
            return "the native HWND class did not exactly match the verified SysListView32 UIA class";

        Win32.GetWindowThreadProcessId(listHwnd, out uint owner);
        if (owner != (uint)expectedProcessId) return $"the list HWND belongs to pid {owner}, not verified target pid {expectedProcessId}";
        Win32.GetWindowThreadProcessId(mainWindow, out uint mainOwner);
        if (mainOwner != (uint)expectedProcessId) return $"the main window belongs to pid {mainOwner}, not verified target pid {expectedProcessId}";

        bool verifiedChild = ProbeWindows.Children(mainWindow).Any(child => child.Hwnd == listHwnd && child.Class == expectedClass);
        if (!verifiedChild) return "the SysListView32 HWND is not a descendant of the verified MMC main window";
        return null;
    }

    private static bool IsSysListViewClass(string className) =>
        string.Equals(className, "SysListView32", StringComparison.Ordinal)
        || className.StartsWith("WindowsForms10.SysListView32.", StringComparison.Ordinal);

    private static NativeListViewObservation Unverified(int uiAutomationRowCount, string reason, IntPtr hwnd = default) =>
        new(true, false, null, uiAutomationRowCount, null, new JsonObject
        {
            ["status"] = "unverified",
            ["class"] = "SysListView32-compatible verified control",
            ["hwnd"] = hwnd == IntPtr.Zero ? null : "0x" + hwnd.ToString("X"),
            ["uiaAccessibleRowCount"] = uiAutomationRowCount,
            ["reason"] = reason,
            ["mismatchMeansIncomplete"] = true,
            ["namesSynthesized"] = false,
            ["remoteMemoryUsed"] = false,
            ["inputSent"] = false,
        });
}
