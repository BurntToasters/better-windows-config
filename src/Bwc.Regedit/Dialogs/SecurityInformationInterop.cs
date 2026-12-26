using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Bwc.Regedit.Dialogs;

/// <summary>The Win32 MSG layout, used only to pump messages while a write runs on the worker thread.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NativeMessage
{
    public nint hwnd;
    public uint message;
    public nuint wParam;
    public nint lParam;
    public uint time;
    public int pointX;
    public int pointY;
}

/// <summary>
/// The aclui <c>IEffectivePermission</c> contract. aclui queries for it on the security object, and the Effective
/// Access page of Advanced Security Settings needs it (oracle: "View effective access" in regedit-security.json).
/// </summary>
[GeneratedComInterface]
[Guid("3853DC76-9F35-407c-88A1-D19344365FBC")]
internal unsafe partial interface IEffectivePermission
{
    [PreserveSig]
    int GetEffectivePermission(
        Guid* pguidObjectType,
        nint pUserSid,
        nint pszServerName,
        nint pSD,
        nint* ppObjectTypeList,
        uint* pcObjectTypeListLength,
        uint** ppGrantedAccessList,
        uint* pcGrantedAccessListLength);
}

/// <summary>
/// The aclui <c>ISecurityObjectTypeInfo</c> contract. aclui asks it where each inherited entry comes from, for the
/// "Inherited from" column and to grey out the check boxes an inherited entry sets (permissions.md section 41).
/// </summary>
[GeneratedComInterface]
[Guid("FC3066EB-79EF-444b-9111-D18A75EBF2FA")]
internal unsafe partial interface ISecurityObjectTypeInfo
{
    [PreserveSig]
    int GetInheritSource(uint securityInformation, nint pAcl, nint* ppInheritArray);
}

/// <summary>The accctrl.h <c>INHERITED_FROM</c> layout on 64-bit: a 4 byte gap, padding, then a name pointer.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct InheritedFrom
{
    public int GenerationGap;
    public nint AncestorName;
}
