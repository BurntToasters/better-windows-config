using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Bwc.UI.Dialogs;

/// <summary>Runs ACLUI against an in-memory DACL using only masks present in that policy descriptor.</summary>
public static partial class DetachedDaclEditor
{
    /// <summary>
    /// Opens the permission editor over a detached SDDL descriptor. The callback has no target handle or writer.
    /// A null result means that the user cancelled or ACLUI made no change.
    /// </summary>
    public static string? Show(nint ownerHwnd, string objectName, string sddl, string policyId)
    {
        if (ownerHwnd == 0)
        {
            throw new ArgumentException("The permission editor needs an owner HWND.", nameof(ownerHwnd));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(objectName);
        ArgumentException.ThrowIfNullOrWhiteSpace(policyId);
        ArgumentNullException.ThrowIfNull(sddl);

        using var information = new DetachedDaclSecurityInformation(objectName, policyId, sddl);
        if (!EditSecurity(ownerHwnd, information))
        {
            int error = Marshal.GetLastWin32Error();
            throw new Win32Exception(error, "The detached permission editor could not be opened.");
        }

        return information.EditedSddl;
    }

    [LibraryImport("aclui.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EditSecurity(nint hwndOwner, IDetachedDaclSecurityInformation securityInformation);
}

[GeneratedComInterface]
[Guid("965FC360-16FF-11D0-91CB-00AA00BBB723")]
internal unsafe partial interface IDetachedDaclSecurityInformation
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

[GeneratedComClass]
internal sealed unsafe partial class DetachedDaclSecurityInformation : IDetachedDaclSecurityInformation, IDisposable
{
    private const int SOk = 0;
    private const int EPointer = unchecked((int)0x80004003);
    private const int EInvalidArg = unchecked((int)0x80070057);
    private const int EOutOfMemory = unchecked((int)0x8007000E);
    private const uint SiEditPermissions = 0x00000001;
    private const uint SiAdvanced = 0x00000010;
    private const uint DaclSecurityInformation = 0x00000004;
    private const uint ProtectedDaclSecurityInformation = 0x80000000;
    private const uint UnprotectedDaclSecurityInformation = 0x20000000;
    private const uint SeSelfRelative = 0x8000;
    private const int ErrorInsufficientBuffer = 122;
    private static readonly int AccessSize = Marshal.SizeOf<DetachedSiAccess>();

    private readonly nint _objectName;
    private readonly nint _policyId;
    private readonly List<nint> _allocatedNames = [];
    private readonly RawSecurityDescriptor _original;
    private nint _accessArray;
    private uint _accessCount;
    private string _currentSddl;

    public DetachedDaclSecurityInformation(string objectName, string policyId, string sddl)
    {
        _objectName = Marshal.StringToCoTaskMemUni(objectName);
        _policyId = Marshal.StringToCoTaskMemUni(policyId);
        _currentSddl = sddl;
        _original = new RawSecurityDescriptor(sddl);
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
            Flags = SiEditPermissions | SiAdvanced,
            ObjectName = _objectName,
            PageTitle = _policyId,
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
        const uint allowed = DaclSecurityInformation | ProtectedDaclSecurityInformation | UnprotectedDaclSecurityInformation;
        if (securityDescriptor == 0 ||
            (securityInformation & DaclSecurityInformation) == 0 ||
            (securityInformation & ~allowed) != 0 ||
            (securityInformation & ProtectedDaclSecurityInformation) != 0 &&
            (securityInformation & UnprotectedDaclSecurityInformation) != 0)
        {
            return EInvalidArg;
        }

        nint relativeBuffer = 0;
        try
        {
            if (!TryGetSelfRelativeDescriptor(securityDescriptor, out relativeBuffer, out int byteLength))
            {
                return EInvalidArg;
            }

            byte[] bytes = new byte[byteLength];
            Marshal.Copy(relativeBuffer, bytes, 0, byteLength);
            RawSecurityDescriptor submitted = new(bytes, 0);
            if (!SameSid(_original.Owner, submitted.Owner) ||
                !SameSid(_original.Group, submitted.Group) ||
                !AclEquals(_original.SystemAcl, submitted.SystemAcl))
            {
                return EInvalidArg;
            }

            ControlFlags daclControlFlags =
                ControlFlags.DiscretionaryAclPresent |
                ControlFlags.DiscretionaryAclDefaulted |
                ControlFlags.DiscretionaryAclAutoInheritRequired |
                ControlFlags.DiscretionaryAclAutoInherited |
                ControlFlags.DiscretionaryAclProtected;
            ControlFlags mergedFlags = (_original.ControlFlags & ~daclControlFlags) |
                (submitted.ControlFlags & daclControlFlags);
            if ((securityInformation & ProtectedDaclSecurityInformation) != 0)
            {
                mergedFlags |= ControlFlags.DiscretionaryAclProtected;
            }
            else if ((securityInformation & UnprotectedDaclSecurityInformation) != 0)
            {
                mergedFlags &= ~ControlFlags.DiscretionaryAclProtected;
            }

            var merged = new RawSecurityDescriptor(
                mergedFlags,
                _original.Owner,
                _original.Group,
                _original.SystemAcl,
                submitted.DiscretionaryAcl);
            string edited = merged.GetSddlForm(AccessControlSections.All);
            if (!TryValidatePolicyDacl(_original, submitted))
            {
                return EInvalidArg;
            }

            _currentSddl = edited;
            EditedSddl = edited;
            return SOk;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or OverflowException or OutOfMemoryException)
        {
            return error is OutOfMemoryException ? EOutOfMemory : EInvalidArg;
        }
        finally
        {
            if (relativeBuffer != 0 && relativeBuffer != securityDescriptor)
            {
                _ = LocalFree(relativeBuffer);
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
            *defaultAccess = 0;
            return SOk;
        }

        try
        {
            uint[] observedMasks = ObservedAccessMasks(_original.DiscretionaryAcl);
            if (observedMasks.Length == 0)
            {
                *access = null;
                *count = 0;
                *defaultAccess = 0;
                return SOk;
            }

            _accessArray = Marshal.AllocCoTaskMem(checked(AccessSize * observedMasks.Length));
            if (_accessArray == 0)
            {
                return EOutOfMemory;
            }

            for (int index = 0; index < observedMasks.Length; index++)
            {
                string label = "Observed access mask 0x" + observedMasks[index].ToString("X8", System.Globalization.CultureInfo.InvariantCulture);
                nint name = Marshal.StringToCoTaskMemUni(label);
                _allocatedNames.Add(name);
                Marshal.StructureToPtr(new DetachedSiAccess
                {
                    Mask = observedMasks[index],
                    Name = name,
                    Flags = 0x00000001,
                }, _accessArray + index * AccessSize, false);
            }

            _accessCount = (uint)observedMasks.Length;
            *access = (DetachedSiAccess*)_accessArray;
            *count = _accessCount;
            *defaultAccess = 0;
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
        return accessMask is null ? EPointer : SOk;
    }

    public int GetInheritTypes(DetachedSiInheritType** inheritTypes, uint* count)
    {
        if (inheritTypes is null || count is null)
        {
            return EPointer;
        }

        *inheritTypes = null;
        *count = 0;
        return SOk;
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
        if (_accessArray != 0)
        {
            Marshal.FreeCoTaskMem(_accessArray);
            _accessArray = 0;
        }

        if (_objectName != 0)
        {
            Marshal.FreeCoTaskMem(_objectName);
        }

        if (_policyId != 0)
        {
            Marshal.FreeCoTaskMem(_policyId);
        }
    }

    private static bool TryGetSelfRelativeDescriptor(nint securityDescriptor, out nint relativeBuffer, out int length)
    {
        relativeBuffer = securityDescriptor;
        length = 0;
        if (!GetSecurityDescriptorControl(securityDescriptor, out ushort control, out _))
        {
            return false;
        }

        if ((control & SeSelfRelative) != 0)
        {
            uint relativeLength = GetSecurityDescriptorLength(securityDescriptor);
            if (relativeLength == 0 || relativeLength > 1024 * 1024)
            {
                return false;
            }

            length = checked((int)relativeLength);
            return true;
        }

        uint required = 0;
        if (MakeSelfRelativeSD(securityDescriptor, 0, ref required) || Marshal.GetLastWin32Error() != ErrorInsufficientBuffer ||
            required == 0 || required > 1024 * 1024)
        {
            return false;
        }

        relativeBuffer = LocalAlloc(0, required);
        if (relativeBuffer == 0)
        {
            return false;
        }

        if (!MakeSelfRelativeSD(securityDescriptor, relativeBuffer, ref required))
        {
            _ = LocalFree(relativeBuffer);
            relativeBuffer = 0;
            return false;
        }

        length = checked((int)required);
        return true;
    }

    private static uint[] ObservedAccessMasks(RawAcl? dacl)
    {
        if (dacl is null)
        {
            return [];
        }

        var masks = new SortedSet<uint>();
        for (int index = 0; index < dacl.Count; index++)
        {
            if (dacl[index] is KnownAce ace && ace.AccessMask != 0)
            {
                masks.Add(unchecked((uint)ace.AccessMask));
            }
        }

        return masks.ToArray();
    }

    private static bool TryValidatePolicyDacl(RawSecurityDescriptor original, RawSecurityDescriptor submitted)
    {
        if (original.DiscretionaryAcl is null || submitted.DiscretionaryAcl is null)
        {
            return original.DiscretionaryAcl is null && submitted.DiscretionaryAcl is null;
        }

        HashSet<uint> establishedMasks = ObservedAccessMasks(original.DiscretionaryAcl).ToHashSet();
        HashSet<string> originalKnownAces = AceBlobs(original.DiscretionaryAcl, known: true).ToHashSet(StringComparer.Ordinal);
        for (int index = 0; index < submitted.DiscretionaryAcl.Count; index++)
        {
            if (submitted.DiscretionaryAcl[index] is KnownAce ace)
            {
                uint mask = unchecked((uint)ace.AccessMask);
                if (!establishedMasks.Contains(mask) && !originalKnownAces.Contains(AceBlob(ace)))
                {
                    return false;
                }
            }
        }

        string[] originalUnknownAces = AceBlobs(original.DiscretionaryAcl, known: false).ToArray();
        string[] submittedUnknownAces = AceBlobs(submitted.DiscretionaryAcl, known: false).ToArray();
        return originalUnknownAces.SequenceEqual(submittedUnknownAces, StringComparer.Ordinal);
    }

    private static IEnumerable<string> AceBlobs(RawAcl acl, bool known)
    {
        for (int index = 0; index < acl.Count; index++)
        {
            GenericAce ace = acl[index];
            if ((ace is KnownAce) == known)
            {
                yield return AceBlob(ace);
            }
        }
    }

    private static string AceBlob(GenericAce ace)
    {
        byte[] bytes = new byte[ace.BinaryLength];
        ace.GetBinaryForm(bytes, 0);
        return Convert.ToHexString(bytes);
    }

    private static bool SameSid(SecurityIdentifier? left, SecurityIdentifier? right) =>
        left is null
            ? right is null
            : right is not null && left.Equals(right);

    private static bool AclEquals(RawAcl? left, RawAcl? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null)
        {
            return false;
        }

        byte[] leftBytes = new byte[left.BinaryLength];
        byte[] rightBytes = new byte[right.BinaryLength];
        left.GetBinaryForm(leftBytes, 0);
        right.GetBinaryForm(rightBytes, 0);
        return leftBytes.AsSpan().SequenceEqual(rightBytes);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint LocalAlloc(uint flags, nuint bytes);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint LocalFree(nint memory);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSecurityDescriptorControl(nint securityDescriptor, out ushort control, out uint revision);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll")]
    private static extern uint GetSecurityDescriptorLength(nint securityDescriptor);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MakeSelfRelativeSD(nint absoluteSecurityDescriptor, nint selfRelativeSecurityDescriptor, ref uint bufferLength);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", EntryPoint = "ConvertSecurityDescriptorToStringSecurityDescriptorW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertSecurityDescriptorToStringSecurityDescriptorW(
        nint securityDescriptor,
        uint stringSDRevision,
        uint securityInformation,
        out nint stringSecurityDescriptor,
        out uint stringSecurityDescriptorLength);
}
