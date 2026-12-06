using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Bwc.UI.Dialogs;

/// <summary>Shows the Windows auditing editor against a detached SDDL descriptor.</summary>
public static partial class DetachedSaclEditor
{
    /// <summary>
    /// Opens ACLUI with an in-memory security descriptor. The callback has no object handle, path, or writer;
    /// a null result means ACLUI did not submit an edited descriptor.
    /// </summary>
    public static string? Show(nint ownerHwnd, string objectName, string sddl)
    {
        if (ownerHwnd == 0)
        {
            throw new ArgumentException("The auditing editor needs an owner HWND.", nameof(ownerHwnd));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(objectName);
        ArgumentNullException.ThrowIfNull(sddl);

        using var information = new DetachedSaclSecurityInformation(objectName, sddl);
        if (!EditSecurity(ownerHwnd, information))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "The Windows auditing editor could not be opened.");
        }

        return information.EditedSddl;
    }

    [LibraryImport("aclui.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EditSecurity(nint hwndOwner, IDetachedSaclSecurityInformation securityInformation);
}

[GeneratedComInterface]
[Guid("965FC360-16FF-11D0-91CB-00AA00BBB723")]
internal unsafe partial interface IDetachedSaclSecurityInformation
{
    [PreserveSig]
    int GetObjectInformation(DetachedSiObjectInfo* objectInformation);

    [PreserveSig]
    int GetSecurity(uint requestedInformation, nint* securityDescriptor, int useDefault);

    [PreserveSig]
    int SetSecurity(uint securityInformation, nint securityDescriptor);

    [PreserveSig]
    int GetAccessRights(Guid* objectType, uint flags, DetachedSiAccess** access, uint* count, uint* defaultAccess);

    [PreserveSig]
    int MapGeneric(Guid* objectType, byte* aceFlags, uint* accessMask);

    [PreserveSig]
    int GetInheritTypes(DetachedSiInheritType** inheritTypes, uint* count);

    [PreserveSig]
    int PropertySheetPageCallback(nint window, uint message, uint page);
}

[StructLayout(LayoutKind.Sequential)]
internal struct DetachedSiObjectInfo
{
    public uint Flags;
    public nint Instance;
    public nint ServerName;
    public nint ObjectName;
    public nint PageTitle;
    public Guid ObjectType;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DetachedSiAccess
{
    public nint ObjectType;
    public uint Mask;
    public nint Name;
    public uint Flags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DetachedSiInheritType
{
    public nint ObjectType;
    public uint Flags;
    public nint Name;
}

[GeneratedComClass]
internal sealed unsafe partial class DetachedSaclSecurityInformation : IDetachedSaclSecurityInformation, IDisposable
{
    private const int SOk = 0;
    private const int EPointer = unchecked((int)0x80004003);
    private const int EInvalidArg = unchecked((int)0x80070057);
    private const int EOutOfMemory = unchecked((int)0x8007000E);
    private const int EFail = unchecked((int)0x80004005);
    private const uint SiAdvanced = 0x00000010;
    private const uint SiContainer = 0x00000004;
    private const uint SiEditAudits = 0x00000002;
    private const uint SiAccessSpecific = 0x00010000;
    private const uint SaclSecurityInformation = 0x00000008;
    private const uint DaclSecurityInformation = 0x00000004;
    private const uint ProtectedSaclSecurityInformation = 0x20000000;
    private const uint UnprotectedSaclSecurityInformation = 0x10000000;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint GenericExecute = 0x20000000;
    private const uint GenericAll = 0x10000000;
    private const uint FileAllAccess = 0x001F01FF;
    private const uint FileReadAccess = 0x00120089;
    private const uint FileWriteAccess = 0x00120116;
    private const uint FileExecuteAccess = 0x001200A0;
    private const uint RegistryAllAccess = 0x000F003F;
    private const uint RegistryReadAccess = 0x00020019;
    private const uint RegistryWriteAccess = 0x00020006;
    private const uint ObjectInheritAce = 0x01;
    private const uint ContainerInheritAce = 0x02;
    private static readonly int AccessSize = Marshal.SizeOf<DetachedSiAccess>();
    private static readonly int InheritTypeSize = Marshal.SizeOf<DetachedSiInheritType>();

    private readonly bool _registry;
    private readonly nint _objectName;
    private readonly List<nint> _allocatedNames = [];
    private nint _accessArray;
    private nint _inheritArray;
    private uint _accessCount;
    private uint _inheritCount;
    private string _currentSddl;

    public DetachedSaclSecurityInformation(string objectName, string sddl)
    {
        _registry = string.Equals(objectName, "Registry", StringComparison.Ordinal);
        _objectName = Marshal.StringToCoTaskMemUni(objectName);
        _currentSddl = sddl;
    }

    public string? EditedSddl { get; private set; }

    public int GetObjectInformation(DetachedSiObjectInfo* objectInformation)
    {
        if (objectInformation is null)
        {
            return EPointer;
        }

        *objectInformation = new DetachedSiObjectInfo
        {
            Flags = SiEditAudits | SiAdvanced | SiContainer,
            ObjectName = _objectName,
            ObjectType = Guid.Empty,
        };
        return SOk;
    }

    public int GetSecurity(uint requestedInformation, nint* securityDescriptor, int useDefault)
    {
        _ = useDefault;
        if (securityDescriptor is null)
        {
            return EPointer;
        }

        *securityDescriptor = 0;
        if (requestedInformation == 0)
        {
            return EInvalidArg;
        }

        try
        {
            RawSecurityDescriptor descriptor = new(_currentSddl);
            bool needsDacl = (requestedInformation & (DaclSecurityInformation | 0x00010000)) != 0;
            if ((needsDacl && descriptor.DiscretionaryAcl is null) || descriptor.Owner is null || descriptor.Group is null)
            {
                descriptor = new RawSecurityDescriptor(
                    descriptor.ControlFlags | ControlFlags.DiscretionaryAclPresent,
                    descriptor.Owner ?? new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    descriptor.Group ?? new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                    descriptor.SystemAcl,
                    descriptor.DiscretionaryAcl ?? new RawAcl(RawAcl.AclRevision, 0));
            }

            byte[] bytes = new byte[descriptor.BinaryLength];
            descriptor.GetBinaryForm(bytes, 0);
            nint buffer = LocalAlloc(0, (nuint)bytes.Length);
            if (buffer == 0)
            {
                return EOutOfMemory;
            }

            Marshal.Copy(bytes, 0, buffer, bytes.Length);
            *securityDescriptor = buffer;
            return SOk;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or OutOfMemoryException)
        {
            return error is OutOfMemoryException ? EOutOfMemory : EInvalidArg;
        }
    }

    public int SetSecurity(uint securityInformation, nint securityDescriptor)
    {
        uint allowed = SaclSecurityInformation | ProtectedSaclSecurityInformation | UnprotectedSaclSecurityInformation;
        if (securityDescriptor == 0 || (securityInformation & SaclSecurityInformation) == 0 || (securityInformation & ~allowed) != 0)
        {
            return EInvalidArg;
        }

        nint sddlBuffer = 0;
        try
        {
            if (!ConvertSecurityDescriptorToStringSecurityDescriptorW(
                    securityDescriptor,
                    1,
                    SaclSecurityInformation,
                    out sddlBuffer,
                    out uint characterCount))
            {
                int error = Marshal.GetLastWin32Error();
                return error == 0 ? EFail : unchecked((int)(0x80070000u | (uint)(error & 0xFFFF)));
            }

            if (sddlBuffer == 0 || characterCount is 0 or > 32769)
            {
                return EInvalidArg;
            }

            string? converted = Marshal.PtrToStringUni(sddlBuffer, checked((int)characterCount));
            if (converted is null)
            {
                return EInvalidArg;
            }

            _currentSddl = converted.TrimEnd('\0');
            EditedSddl = _currentSddl;
            return SOk;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or OverflowException or OutOfMemoryException)
        {
            return error is OutOfMemoryException ? EOutOfMemory : EInvalidArg;
        }
        finally
        {
            if (sddlBuffer != 0)
            {
                _ = LocalFree(sddlBuffer);
            }
        }
    }

    public int GetAccessRights(Guid* objectType, uint flags, DetachedSiAccess** access, uint* count, uint* defaultAccess)
    {
        _ = objectType;
        _ = flags;
        if (access is null || count is null || defaultAccess is null)
        {
            return EPointer;
        }

        if (_accessArray != 0)
        {
            *access = (DetachedSiAccess*)_accessArray;
            *count = _accessCount;
            *defaultAccess = _accessCount - 1;
            return SOk;
        }

        try
        {
            (string Name, uint Mask)[] rights = _registry
                ? [
                    ("Query value", 0x0001), ("Set value", 0x0002), ("Create subkey", 0x0004),
                    ("Enumerate subkeys", 0x0008), ("Notify", 0x0010), ("Create link", 0x0020),
                    ("Delete", 0x00010000), ("Read permissions", 0x00020000),
                    ("Change permissions", 0x00040000), ("Take ownership", 0x00080000),
                    ("Full control", RegistryAllAccess),
                ]
                : [
                    ("Read data / list directory", 0x0001), ("Write data / add file", 0x0002),
                    ("Append data / add subdirectory", 0x0004), ("Read extended attributes", 0x0008),
                    ("Write extended attributes", 0x0010), ("Execute / traverse", 0x0020),
                    ("Delete child", 0x0040), ("Read attributes", 0x0080), ("Write attributes", 0x0100),
                    ("Delete", 0x00010000), ("Read permissions", 0x00020000),
                    ("Change permissions", 0x00040000), ("Take ownership", 0x00080000),
                    ("Synchronize", 0x00100000), ("Full control", FileAllAccess),
                ];

            _accessArray = Marshal.AllocCoTaskMem(checked(AccessSize * rights.Length));
            if (_accessArray == 0)
            {
                return EOutOfMemory;
            }

            for (int index = 0; index < rights.Length; index++)
            {
                nint name = Marshal.StringToCoTaskMemUni(rights[index].Name);
                _allocatedNames.Add(name);
                Marshal.StructureToPtr(new DetachedSiAccess
                {
                    Mask = rights[index].Mask,
                    Name = name,
                    Flags = SiAccessSpecific,
                }, _accessArray + index * AccessSize, false);
            }

            *access = (DetachedSiAccess*)_accessArray;
            *count = (uint)rights.Length;
            *defaultAccess = (uint)(rights.Length - 1);
            _accessCount = (uint)rights.Length;
            return SOk;
        }
        catch (OutOfMemoryException)
        {
            return EOutOfMemory;
        }
    }

    public int MapGeneric(Guid* objectType, byte* aceFlags, uint* accessMask)
    {
        _ = objectType;
        _ = aceFlags;
        if (accessMask is null)
        {
            return EPointer;
        }

        uint all = _registry ? RegistryAllAccess : FileAllAccess;
        uint read = _registry ? RegistryReadAccess : FileReadAccess;
        uint write = _registry ? RegistryWriteAccess : FileWriteAccess;
        uint execute = _registry ? RegistryReadAccess : FileExecuteAccess;
        uint mask = *accessMask;
        if ((mask & GenericAll) != 0) mask = (mask & ~GenericAll) | all;
        if ((mask & GenericRead) != 0) mask = (mask & ~GenericRead) | read;
        if ((mask & GenericWrite) != 0) mask = (mask & ~GenericWrite) | write;
        if ((mask & GenericExecute) != 0) mask = (mask & ~GenericExecute) | execute;
        *accessMask = mask;
        return SOk;
    }

    public int GetInheritTypes(DetachedSiInheritType** inheritTypes, uint* count)
    {
        if (inheritTypes is null || count is null)
        {
            return EPointer;
        }

        if (_inheritArray != 0)
        {
            *inheritTypes = (DetachedSiInheritType*)_inheritArray;
            *count = _inheritCount;
            return SOk;
        }

        try
        {
            string name = _registry ? "Subkeys" : "Files and folders";
            nint namePointer = Marshal.StringToCoTaskMemUni(name);
            _allocatedNames.Add(namePointer);
            _inheritArray = Marshal.AllocCoTaskMem(InheritTypeSize);
            if (_inheritArray == 0)
            {
                return EOutOfMemory;
            }

            Marshal.StructureToPtr(new DetachedSiInheritType
            {
                Flags = _registry ? ContainerInheritAce : ObjectInheritAce | ContainerInheritAce,
                Name = namePointer,
            }, _inheritArray, false);
            *inheritTypes = (DetachedSiInheritType*)_inheritArray;
            *count = 1;
            _inheritCount = 1;
            return SOk;
        }
        catch (OutOfMemoryException)
        {
            return EOutOfMemory;
        }
    }

    public int PropertySheetPageCallback(nint window, uint message, uint page)
    {
        _ = window;
        _ = message;
        _ = page;
        return SOk;
    }

    public void Dispose()
    {
        foreach (nint name in _allocatedNames)
        {
            Marshal.FreeCoTaskMem(name);
        }
        _allocatedNames.Clear();

        if (_objectName != 0)
        {
            Marshal.FreeCoTaskMem(_objectName);
        }
        if (_accessArray != 0)
        {
            Marshal.FreeCoTaskMem(_accessArray);
        }
        if (_inheritArray != 0)
        {
            Marshal.FreeCoTaskMem(_inheritArray);
        }

    }

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalAlloc(uint flags, nuint bytes);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ConvertSecurityDescriptorToStringSecurityDescriptorW(
        nint securityDescriptor,
        uint requestedStringRevision,
        uint securityInformation,
        out nint stringSecurityDescriptor,
        out uint stringSecurityDescriptorLength);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);
}
