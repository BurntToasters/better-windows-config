using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Security.AccessControl;
using Bwc.Core;
using Bwc.Registry;
using Bwc.UI.Dialogs;

namespace Bwc.Regedit.Dialogs;

/// <summary>
/// Writable aclui callback object for one registry key. aclui owns the security descriptor returned by
/// <see cref="GetSecurity"/> and releases it with <c>LocalFree</c>; this class never frees that buffer.
/// </summary>
[GeneratedComClass]
internal sealed unsafe partial class RegistryKeySecurityInformation
    : ISecurityInformation, IEffectivePermission, ISecurityObjectTypeInfo, IDisposable
{
    // aclui.h, beyond the values of AclUi
    private const uint SI_OWNER_RECURSE = 0x00000100;
    private const uint SI_RESET_DACL_TREE = 0x00004000;
    private const uint SI_EDIT_EFFECTIVE = 0x00020000;
    private const uint SI_ACCESS_CONTAINER = 0x00040000;

    // winnt.h registry access masks and generic bits
    private const uint KEY_QUERY_VALUE = 0x0001;
    private const uint KEY_SET_VALUE = 0x0002;
    private const uint KEY_CREATE_SUB_KEY = 0x0004;
    private const uint KEY_ENUMERATE_SUB_KEYS = 0x0008;
    private const uint KEY_NOTIFY = 0x0010;
    private const uint KEY_CREATE_LINK = 0x0020;
    private const uint KEY_READ = 0x00020019;
    private const uint KEY_WRITE = 0x00020006;
    private const uint KEY_EXECUTE = 0x00020019;
    private const uint KEY_ALL_ACCESS = 0x000F003F;
    private const uint DELETE = 0x00010000;
    private const uint READ_CONTROL = 0x00020000;
    private const uint WRITE_DAC = 0x00040000;
    private const uint WRITE_OWNER = 0x00080000;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint GENERIC_EXECUTE = 0x20000000;
    private const uint GENERIC_ALL = 0x10000000;

    // winnt.h ACE flag, cleared by MapGeneric (see there).
    private const byte ObjectInheritAce = 0x01;

    private const int S_OK = 0;

    // From SetSecurity it means: not saved, and the user knows already. aclui stays open and shows no message.
    private const int S_FALSE = 1;
    private const int E_POINTER = unchecked((int)0x80004003);
    private const int E_INVALIDARG = unchecked((int)0x80070057);
    private const int E_FAIL = unchecked((int)0x80004005);
    private const int E_OUTOFMEMORY = unchecked((int)0x8007000E);
    private const int E_PENDING = unchecked((int)0x8000000A);
    private const int E_NOTIMPL = unchecked((int)0x80004001);

    private const int DefaultAccessIndex = 1; // "Read"

    // The first entries of AccessRights are the basic page: Full Control and Read.
    private const uint BasicAccessCount = 2;

    // The SECURITY_INFORMATION bits the engine accepts. aclui's SI_* bits are outside this mask.
    private const uint SecurityInformationMask =
        (uint)(RegistrySecurityInformation.Owner
            | RegistrySecurityInformation.Group
            | RegistrySecurityInformation.Dacl
            | RegistrySecurityInformation.Sacl
            | RegistrySecurityInformation.ProtectedDacl
            | RegistrySecurityInformation.UnprotectedDacl
            | RegistrySecurityInformation.ProtectedSacl
            | RegistrySecurityInformation.UnprotectedSacl);

    // Resource key for the name aclui shows, and the ACE flags. The names are in Resources.resw (oracle 7090 to 7092).
    private static readonly (string NameKey, uint Flags)[] InheritTypes =
    {
        ("PermissionsInheritThisKeyOnly", RegistryInheritanceModes.ThisKeyOnly),
        ("PermissionsInheritThisKeyAndSubkeys", RegistryInheritanceModes.ThisKeyAndSubkeys),
        ("PermissionsInheritSubkeysOnly", RegistryInheritanceModes.SubkeysOnly),
    };

    private int _writeInProgress;
    private readonly nint _ownerHwnd;

    private static readonly (string Name, uint Mask, uint Flags)[] AccessRights =
    {
        ("Full Control", KEY_ALL_ACCESS, AclUi.SiAccessGeneral | AclUi.SiAccessSpecific | SI_ACCESS_CONTAINER),
        ("Read", KEY_READ, AclUi.SiAccessGeneral | SI_ACCESS_CONTAINER),
        // Classic shows only Full Control and Read as general rows, plus a Special row (oracle regedit-security.json).
        ("Write", KEY_WRITE, AclUi.SiAccessSpecific | SI_ACCESS_CONTAINER),
        ("Query Value", KEY_QUERY_VALUE, AclUi.SiAccessSpecific | SI_ACCESS_CONTAINER),
        ("Set Value", KEY_SET_VALUE, AclUi.SiAccessSpecific | SI_ACCESS_CONTAINER),
        ("Create Subkey", KEY_CREATE_SUB_KEY, AclUi.SiAccessSpecific | SI_ACCESS_CONTAINER),
        ("Enumerate Subkeys", KEY_ENUMERATE_SUB_KEYS, AclUi.SiAccessSpecific | SI_ACCESS_CONTAINER),
        ("Notify", KEY_NOTIFY, AclUi.SiAccessSpecific | SI_ACCESS_CONTAINER),
        ("Create Link", KEY_CREATE_LINK, AclUi.SiAccessSpecific | SI_ACCESS_CONTAINER),
        ("Delete", DELETE, AclUi.SiAccessSpecific | SI_ACCESS_CONTAINER),
        ("Read Control", READ_CONTROL, AclUi.SiAccessSpecific | SI_ACCESS_CONTAINER),
        ("Write DAC", WRITE_DAC, AclUi.SiAccessSpecific | SI_ACCESS_CONTAINER),
        ("Write Owner", WRITE_OWNER, AclUi.SiAccessSpecific | SI_ACCESS_CONTAINER),
    };

    private readonly RegistryReader _reader;
    private readonly RegistryWriter _writer;
    private readonly RegistryPath _path;
    private readonly string _objectName;
    private readonly string? _serverName;
    private nint _objectNamePtr;
    private nint _serverNamePtr;
    private nint _accessArray;
    private nint _inheritArray;
    private bool _disposed;

    /// <param name="path">The stored key, so that its parent is the key it inherits from.</param>
    /// <param name="objectName">The name of the key for the user.</param>
    /// <param name="serverName">The remote computer that holds the key, or null for the local computer.</param>
    public RegistryKeySecurityInformation(
        RegistryReader reader,
        RegistryWriter writer,
        RegistryPath path,
        string objectName,
        string? serverName,
        nint ownerHwnd)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentException.ThrowIfNullOrEmpty(objectName);

        _reader = reader;
        _writer = writer;
        _path = path;
        _objectName = objectName;
        _serverName = string.IsNullOrEmpty(serverName) ? null : serverName;
        _ownerHwnd = ownerHwnd;
    }

    public int GetObjectInformation(SiObjectInfo* pObjectInfo)
    {
        if (pObjectInfo is null)
        {
            return E_POINTER;
        }

        if (_objectNamePtr == 0)
        {
            _objectNamePtr = Marshal.StringToCoTaskMemUni(_objectName);
        }

        // A remote key names its computer, so aclui resolves accounts and reads the descriptor there.
        if (_serverName is not null && _serverNamePtr == 0)
        {
            _serverNamePtr = Marshal.StringToCoTaskMemUni(_serverName);
        }

        *pObjectInfo = new SiObjectInfo
        {
            Flags = AclUi.SiEditOwner | AclUi.SiEditAudits | AclUi.SiAdvanced | AclUi.SiContainer |
                SI_RESET_DACL_TREE | SI_OWNER_RECURSE | SI_EDIT_EFFECTIVE,
            ServerName = _serverNamePtr,
            ObjectName = _objectNamePtr,
        };

        return S_OK;
    }

    public int GetSecurity(uint requestedInformation, nint* ppSecurityDescriptor, int fDefault)
    {
        _ = fDefault;

        if (ppSecurityDescriptor is null)
        {
            return E_POINTER;
        }

        *ppSecurityDescriptor = 0;

        try
        {
            byte[] descriptor = PresentInheritance(ReadDescriptor((RegistrySecurityInformation)requestedInformation));
            if (descriptor.Length == 0)
            {
                return E_FAIL;
            }

            nint buffer = RegistryPermissionsDialog.AllocateDescriptorBuffer(descriptor);
            if (buffer == 0)
            {
                return E_OUTOFMEMORY;
            }

            *ppSecurityDescriptor = buffer;
            return S_OK;
        }
        catch (RegistryOperationException ex)
        {
            Log.Warn(
                $"Registry permissions could not read the security descriptor (requested 0x{requestedInformation:X8}, " +
                $"Win32 error {ex.Win32Error}).");
            return ex.HResult;
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or InvalidCastException)
        {
            Log.Exception("Registry permissions could not read the security descriptor.", ex);
            return E_FAIL;
        }
    }

    public int GetAccessRights(
        Guid* pguidObjectType,
        uint dwFlags,
        SiAccess** ppAccess,
        uint* pcAccesses,
        uint* piDefaultAccess)
    {
        _ = pguidObjectType;

        if (ppAccess is null || pcAccesses is null || piDefaultAccess is null)
        {
            return E_POINTER;
        }

        if (_accessArray == 0)
        {
            int count = AccessRights.Length;
            _accessArray = Marshal.AllocCoTaskMem(count * sizeof(SiAccess));
            var entries = (SiAccess*)_accessArray;

            for (var index = 0; index < count; index++)
            {
                entries[index] = new SiAccess
                {
                    Mask = AccessRights[index].Mask,
                    Name = Marshal.StringToCoTaskMemUni(AccessRights[index].Name),
                    Flags = AccessRights[index].Flags,
                };
            }
        }

        *ppAccess = (SiAccess*)_accessArray;
        // The basic page asks with no flags and lists what it is given. The Advanced pages ask with SI_ADVANCED and need
        // every right. Returning the long list to the basic page gave 13 rows where classic shows Full Control, Read and
        // "Special permissions" (permissions.md section 32).
        *pcAccesses = (dwFlags & AclUi.SiAdvanced) != 0 ? (uint)AccessRights.Length : BasicAccessCount;
        *piDefaultAccess = DefaultAccessIndex;
        return S_OK;
    }

    public int MapGeneric(Guid* pguidObjectType, byte* pAceFlags, uint* pMask)
    {
        _ = pguidObjectType;

        // A key has no object children, so OBJECT_INHERIT_ACE (0x1) means nothing on a key. Classic regedit clears it
        // here. Measured in docs/parity/oracle/permissions-inherit.json: 0x1 is labeled like 0x0, 0x3 like 0x2,
        // 0xB like 0xA.
        if (pAceFlags is not null)
        {
            *pAceFlags &= unchecked((byte)~ObjectInheritAce);
        }

        if (pMask is null)
        {
            return E_POINTER;
        }

        uint mask = *pMask;
        if ((mask & GENERIC_READ) != 0) mask |= KEY_READ;
        if ((mask & GENERIC_WRITE) != 0) mask |= KEY_WRITE;
        if ((mask & GENERIC_EXECUTE) != 0) mask |= KEY_EXECUTE;
        if ((mask & GENERIC_ALL) != 0) mask |= KEY_ALL_ACCESS;
        mask &= ~(GENERIC_READ | GENERIC_WRITE | GENERIC_EXECUTE | GENERIC_ALL);
        *pMask = mask;
        return S_OK;
    }

    public int GetInheritTypes(SiInheritType** ppInheritTypes, uint* pcInheritTypes)
    {
        if (ppInheritTypes is null || pcInheritTypes is null)
        {
            return E_POINTER;
        }

        if (_inheritArray == 0)
        {
            int count = InheritTypes.Length;
            _inheritArray = Marshal.AllocCoTaskMem(count * sizeof(SiInheritType));
            var entries = (SiInheritType*)_inheritArray;

            for (var index = 0; index < count; index++)
            {
                entries[index] = new SiInheritType
                {
                    Flags = InheritTypes[index].Flags,
                    Name = Marshal.StringToCoTaskMemUni(RegeditStrings.Get(InheritTypes[index].NameKey)),
                };
            }
        }

        *ppInheritTypes = (SiInheritType*)_inheritArray;
        *pcInheritTypes = (uint)InheritTypes.Length;
        return S_OK;
    }

    public int PropertySheetPageCallback(nint hwnd, uint uMsg, uint uPage)
    {
        _ = hwnd;
        _ = uMsg;
        _ = uPage;
        return S_OK;
    }

    /// <summary>
    /// The registry holds no inherited marks, but aclui needs them to tell inherited entries from explicit ones: they
    /// drive the "Inherited from" column, the greyed check boxes and what Apply sends (permissions.md section 41). A
    /// descriptor with a DACL gets them from the parent's entries. A parent that cannot be read leaves it as stored.
    /// </summary>
    private byte[] PresentInheritance(byte[] descriptor)
    {
        if (_path.Parent is not { } parentPath || !RegistryDescriptorHasDacl(descriptor))
        {
            return descriptor;
        }

        try
        {
            byte[] parent = _reader.GetKeySecurity(parentPath, RegistrySecurityInformation.Dacl);
            return RegistrySecurityPresentation.MarkInheritedEntries(descriptor, parent);
        }
        catch (Exception ex) when (ex is RegistryOperationException or ArgumentException)
        {
            return descriptor;
        }
    }

    private static bool RegistryDescriptorHasDacl(byte[] descriptor) =>
        new RawSecurityDescriptor(descriptor, 0).DiscretionaryAcl is not null;

    /// <summary>
    /// Reads the requested parts. A request for the SACL without SeSecurityPrivilege fails with ERROR_ACCESS_DENIED (5)
    /// from the registry, and the HRESULT reaches aclui, which shows its own "can't be displayed" text. The SACL is
    /// never dropped from the answer silently (permissions.md section 37).
    /// </summary>
    private byte[] ReadDescriptor(RegistrySecurityInformation requested) => _reader.GetKeySecurity(_path, requested);

    /// <summary>
    /// Frees the COM strings and the access-right array after <c>EditSecurity</c> returns. The
    /// security descriptor buffer belongs to aclui and is deliberately not freed here.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_objectNamePtr != 0)
        {
            Marshal.FreeCoTaskMem(_objectNamePtr);
            _objectNamePtr = 0;
        }

        if (_serverNamePtr != 0)
        {
            Marshal.FreeCoTaskMem(_serverNamePtr);
            _serverNamePtr = 0;
        }

        if (_accessArray != 0)
        {
            var entries = (SiAccess*)_accessArray;
            for (var index = 0; index < AccessRights.Length; index++)
            {
                Marshal.FreeCoTaskMem(entries[index].Name);
                entries[index].Name = 0;
            }

            Marshal.FreeCoTaskMem(_accessArray);
            _accessArray = 0;
        }

        if (_inheritArray != 0)
        {
            var entries = (SiInheritType*)_inheritArray;
            for (var index = 0; index < InheritTypes.Length; index++)
            {
                Marshal.FreeCoTaskMem(entries[index].Name);
                entries[index].Name = 0;
            }

            Marshal.FreeCoTaskMem(_inheritArray);
            _inheritArray = 0;
        }
    }
}
