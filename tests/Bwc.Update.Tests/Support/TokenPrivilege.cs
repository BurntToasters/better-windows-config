using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Bwc.Update.Tests;

/// <summary>Turns a privilege of the test process on or off, so a test has the same start in every shell.</summary>
internal static class TokenPrivilege
{
    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenQuery = 0x0008;
    private const uint SePrivilegeEnabled = 0x2;

    public static void Set(string name, bool enabled)
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out var token))
        {
            throw new Win32Exception();
        }

        try
        {
            var state = new State { Count = 1, Attributes = enabled ? SePrivilegeEnabled : 0 };
            if (!LookupPrivilegeValueW(null, name, out state.Luid) || !AdjustTokenPrivileges(token, false, in state, 0, IntPtr.Zero, IntPtr.Zero))
            {
                throw new Win32Exception();
            }

            // The call also succeeds when the token does not hold the privilege. The error code tells.
            var error = Marshal.GetLastPInvokeError();
            if (error != 0)
            {
                throw new Win32Exception(error);
            }
        }
        finally
        {
            _ = CloseHandle(token);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct State
    {
        public uint Count;
        public long Luid;
        public uint Attributes;
    }

#pragma warning disable SYSLIB1054 // The structure is marshalled directly.
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "LookupPrivilegeValueW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? systemName, string name, out long luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr tokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        in State newState,
        int bufferLength,
        IntPtr previousState,
        IntPtr returnLength);
#pragma warning restore SYSLIB1054
}
