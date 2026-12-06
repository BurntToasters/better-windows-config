using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Bwc.Oracle.Capture.Secpol;

/// <summary>Native menu used only by the standard-integrity offline inventory fixture.</summary>
internal sealed class SecpolCommandStateFixture : IDisposable
{
    internal const uint RootActionId = 0xE101;
    internal const uint RootCheckedId = 0xE102;

    private const uint MfString = 0x0000;
    private const uint MfPopup = 0x0010;
    private const uint MfGrayed = 0x0001;
    private const uint MfEnabled = 0x0000;
    private const uint MfByCommand = 0x0000;
    private const uint MfChecked = 0x0008;
    private const uint MfUnchecked = 0x0000;

    private readonly IntPtr menu;
    private readonly IntPtr submenu;
    private IntPtr attachedWindow;

    internal SecpolCommandStateFixture()
    {
        menu = CreateMenu();
        submenu = CreatePopupMenu();
        if (menu == IntPtr.Zero || submenu == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create the synthetic Secpol command menu.");
        }

        if (!AppendMenuW(submenu, MfString, new UIntPtr(RootActionId), "Enabled for root") ||
            !AppendMenuW(submenu, MfString, new UIntPtr(RootCheckedId), "Checked for root") ||
            !AppendMenuW(menu, MfPopup, new UIntPtr(unchecked((ulong)submenu.ToInt64())), "Fixture commands"))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not add synthetic Secpol command menu items.");
        }
    }

    internal void Attach(IntPtr window)
    {
        if (window == IntPtr.Zero || !SetMenu(window, menu))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not attach the synthetic Secpol command menu.");
        }

        attachedWindow = window;
        _ = DrawMenuBar(window);
    }

    internal void SetRootSelected(bool rootSelected)
    {
        _ = EnableMenuItem(submenu, RootActionId, MfByCommand | (rootSelected ? MfEnabled : MfGrayed));
        _ = CheckMenuItem(submenu, RootCheckedId, MfByCommand | (rootSelected ? MfChecked : MfUnchecked));
        if (attachedWindow != IntPtr.Zero)
        {
            _ = DrawMenuBar(attachedWindow);
        }
    }

    public void Dispose()
    {
        if (attachedWindow != IntPtr.Zero && IsWindow(attachedWindow))
        {
            _ = SetMenu(attachedWindow, IntPtr.Zero);
        }

        if (menu != IntPtr.Zero)
        {
            _ = DestroyMenu(menu);
        }

        attachedWindow = IntPtr.Zero;
    }

#pragma warning disable SYSLIB1054 // Small fixture-only P/Invokes keep the native boundary visible.
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateMenu();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenuW(IntPtr menu, uint flags, UIntPtr item, string text);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetMenu(IntPtr window, IntPtr menu);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DrawMenuBar(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint EnableMenuItem(IntPtr menu, uint item, uint enable);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint CheckMenuItem(IntPtr menu, uint item, uint check);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr window);
#pragma warning restore SYSLIB1054
}
