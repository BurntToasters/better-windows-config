using System.Runtime.InteropServices;

namespace Bwc.TaskScheduler.Native;

/// <summary>The kind of an account from advapi32.dll (winbase.h).</summary>
internal static partial class AccountInterop
{
    internal const int Group = 2; // SidTypeGroup
    internal const int Alias = 4; // SidTypeAlias
    internal const int WellKnownGroup = 5; // SidTypeWellKnownGroup

    /// <summary>The SID_NAME_USE of a SID, or 0 when this computer does not know it.</summary>
    internal static int KindOf(byte[] sid)
    {
        char[] name = new char[256];
        char[] domain = new char[256];
        int nameLength = name.Length;
        int domainLength = domain.Length;
        return LookupAccountSid(null, sid, name, ref nameLength, domain, ref domainLength, out int kind) ? kind : 0;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "LookupAccountSidW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LookupAccountSid(string? computer, byte[] sid, [Out] char[] name, ref int nameLength, [Out] char[] domain, ref int domainLength, out int kind);
}
