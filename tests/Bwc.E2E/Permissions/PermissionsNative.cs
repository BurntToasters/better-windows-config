using System.Runtime.InteropServices;
using System.Text;

namespace Bwc.E2E.Permissions;

/// <summary>
/// Minimal window discovery for the aclui security editor. The editor is a native #32770 window
/// owned by the Regedit main window, so it is outside the UIA window root used by AppSession.
/// </summary>
internal static class PermissionsNative
{
    internal const int GvOwner = 4;
    internal const uint CoinitApartmentThreaded = 0x2;
    internal const int RpcEChangedMode = unchecked((int)0x80010106);

    internal delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

#pragma warning disable SYSLIB1054 // The small P/Invoke surface does not justify LibraryImport plumbing.
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int GetClassName(IntPtr hWnd, StringBuilder className, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindowEnabled(IntPtr hWnd);

    [DllImport("user32.dll")]
    internal static extern IntPtr GetWindow(IntPtr hWnd, int command);

    [DllImport("user32.dll")]
    internal static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    internal static extern int GetDlgCtrlID(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);

    [DllImport("user32.dll")]
    internal static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode)]
    internal static extern IntPtr SendMessageText(IntPtr hWnd, uint msg, IntPtr wParam, StringBuilder lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)]
    internal static extern IntPtr SendMessageTimeout(
        IntPtr hWnd,
        uint msg,
        IntPtr wParam,
        IntPtr lParam,
        uint flags,
        uint timeout,
        out IntPtr result);

    [DllImport("ole32.dll")]
    internal static extern int CoInitializeEx(IntPtr reserved, uint coInit);

    [DllImport("ole32.dll")]
    internal static extern void CoUninitialize();

#pragma warning restore SYSLIB1054

    /// <summary>TCM_GETITEMCOUNT: the number of tabs in a SysTabControl32.</summary>
    internal const uint SmtoAbortIfHung = 0x0002;
    internal const uint WmNull = 0x0000;
    internal const uint BmGetCheck = 0x00F0;
    internal const uint TcmGetItemCount = 0x1304;
    internal const uint LvmGetItemCount = 0x1004;
    internal const uint LvmGetNextItem = 0x100C;
    internal const uint WmKeyDown = 0x0100;
    internal const uint WmKeyUp = 0x0101;
    internal const int VirtualKeyHome = 0x24;
    internal const int ListViewItemSelected = 0x0002;
    internal const uint ComboBoxGetCount = 0x0146;
    internal const uint ComboBoxGetCurrentSelection = 0x0147;
    internal const uint ComboBoxGetItemText = 0x0148;
    internal const uint ComboBoxGetItemTextLength = 0x0149;
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    internal static string ClassOf(IntPtr hWnd)
    {
        var buffer = new StringBuilder(256);
        return GetClassName(hWnd, buffer, buffer.Capacity) > 0 ? buffer.ToString() : string.Empty;
    }

    internal static string TitleOf(IntPtr hWnd)
    {
        var buffer = new StringBuilder(512);
        return GetWindowText(hWnd, buffer, buffer.Capacity) > 0 ? buffer.ToString() : string.Empty;
    }
}
