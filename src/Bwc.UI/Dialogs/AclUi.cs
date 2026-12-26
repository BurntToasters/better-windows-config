using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Security.AccessControl;

namespace Bwc.UI.Dialogs;

/// <summary>
/// The parts of the Windows access control editor (aclui.dll) that BWC uses. The values are those of aclui.h and
/// winnt.h. One definition serves every editor, because a wrong flag is not an error for ACLUI, only a wrong page.
/// </summary>
public static partial class AclUi
{
    // SI_OBJECT_INFO.dwFlags. The permission pages need no flag: SI_EDIT_PERMS is 0.
    public const uint SiEditOwner = 0x00000001;
    public const uint SiEditAudits = 0x00000002;
    public const uint SiContainer = 0x00000004;
    public const uint SiAdvanced = 0x00000010;

    // SI_ACCESS.dwFlags: list the right on the Advanced pages, and list it on the first page.
    public const uint SiAccessSpecific = 0x00010000;
    public const uint SiAccessGeneral = 0x00020000;

    // SECURITY_INFORMATION. The DACL and the SACL each have their own pair of values for a protected list.
    public const uint DaclSecurityInformation = 0x00000004;
    public const uint SaclSecurityInformation = 0x00000008;
    public const uint UnprotectedSaclSecurityInformation = 0x10000000;
    public const uint UnprotectedDaclSecurityInformation = 0x20000000;
    public const uint ProtectedSaclSecurityInformation = 0x40000000;
    public const uint ProtectedDaclSecurityInformation = 0x80000000;

    internal const int SOk = 0;
    internal const int EPointer = unchecked((int)0x80004003);
    internal const int EInvalidArg = unchecked((int)0x80070057);
    internal const int EOutOfMemory = unchecked((int)0x8007000E);

    /// <summary>Shows the editor and returns when the user closes it. The callback gets every submitted descriptor.</summary>
    /// <exception cref="Win32Exception">The editor could not be opened.</exception>
    public static void Show(nint ownerHwnd, ISecurityInformation information, string failure)
    {
        if (!EditSecurity(ownerHwnd, information))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), failure);
        }
    }

    /// <summary>
    /// Copies a descriptor to a LocalAlloc buffer for <see cref="ISecurityInformation.GetSecurity"/>. ACLUI frees it with
    /// LocalFree. Returns 0 when there is no memory.
    /// </summary>
    internal static nint CopyToLocalMemory(RawSecurityDescriptor descriptor)
    {
        byte[] bytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(bytes, 0);
        nint buffer = LocalAlloc(0, (nuint)bytes.Length);
        if (buffer != 0)
        {
            Marshal.Copy(bytes, 0, buffer, bytes.Length);
        }

        return buffer;
    }

    [LibraryImport("aclui.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EditSecurity(nint hwndOwner, ISecurityInformation securityInformation);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint LocalAlloc(uint flags, nuint bytes);
}

/// <summary>The callback that EditSecurity asks for the descriptor and gives the edited one.</summary>
[GeneratedComInterface]
[Guid("965FC360-16FF-11D0-91CB-00AA00BBB723")]
public unsafe partial interface ISecurityInformation
{
    [PreserveSig]
    int GetObjectInformation(SiObjectInfo* objectInformation);

    [PreserveSig]
    int GetSecurity(uint requestedInformation, nint* securityDescriptor, int useDefault);

    [PreserveSig]
    int SetSecurity(uint securityInformation, nint securityDescriptor);

    [PreserveSig]
    int GetAccessRights(Guid* objectType, uint flags, SiAccess** access, uint* count, uint* defaultAccess);

    [PreserveSig]
    int MapGeneric(Guid* objectType, byte* aceFlags, uint* accessMask);

    [PreserveSig]
    int GetInheritTypes(SiInheritType** inheritTypes, uint* count);

    [PreserveSig]
    int PropertySheetPageCallback(nint window, uint message, uint page);
}

/// <summary>SI_OBJECT_INFO. PageTitle is read only with the flag SI_PAGE_TITLE, which BWC does not use.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct SiObjectInfo
{
    public uint Flags;
    public nint Instance;
    public nint ServerName;
    public nint ObjectName;
    public nint PageTitle;
    public Guid ObjectType;
}

/// <summary>SI_ACCESS.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct SiAccess
{
    public nint ObjectType;
    public uint Mask;
    public nint Name;
    public uint Flags;
}

/// <summary>SI_INHERIT_TYPE.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct SiInheritType
{
    public nint ObjectType;
    public uint Flags;
    public nint Name;
}
