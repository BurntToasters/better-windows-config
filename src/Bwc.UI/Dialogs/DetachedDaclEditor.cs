using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Security.AccessControl;

namespace Bwc.UI.Dialogs;

/// <summary>Runs ACLUI against an in-memory DACL using only masks present in that policy descriptor.</summary>
public static class DetachedDaclEditor
{
    /// <summary>
    /// Opens the permission editor over a detached SDDL descriptor. The callback has no target handle or writer.
    /// A null result means that the user cancelled or ACLUI made no change.
    /// </summary>
    /// <param name="ownerHwnd">The window that the editor blocks.</param>
    /// <param name="objectName">The name of the policy, for the title.</param>
    /// <param name="sddl">The descriptor to edit.</param>
    /// <param name="policyId">The policy that owns the descriptor. It decides the names of the rights and is not shown.</param>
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
        AclUi.Show(ownerHwnd, information, "The detached permission editor could not be opened.");
        return information.EditedSddl;
    }
}

[GeneratedComClass]
internal sealed unsafe partial class DetachedDaclSecurityInformation : ISecurityInformation, IDisposable
{
    private const uint SeSelfRelative = 0x8000;
    private const int ErrorInsufficientBuffer = 122;
    private static readonly int AccessSize = Marshal.SizeOf<SiAccess>();

    // COM_RIGHTS_EXECUTE. Every DCOM right contains it, so it has no name of its own.
    private const uint ComRightsExecute = 0x01;

    // The rights that the classic page of each policy names. The DCOM bits are the COM_RIGHTS values of the COM headers.
    private static readonly (string Policy, (uint Mask, string Name)[] Rights)[] PolicyRights =
    [
        (@"\DCOM\MachineAccessRestriction", [(0x02, "Local Access"), (0x04, "Remote Access")]),
        (@"\DCOM\MachineLaunchRestriction",
            [(0x02, "Local Launch"), (0x04, "Remote Launch"), (0x08, "Local Activation"), (0x10, "Remote Activation")]),
        (@"\Lsa\RestrictRemoteSAM", [(uint.MaxValue, "Remote Access")]),
        (@"\Netlogon\Parameters\VulnerableChannelAllowList", [(uint.MaxValue, "Create Vulnerable Connections")]),
        (@"\SAM\ComputerAccountReuseAllowList", [(uint.MaxValue, "Trusted Computer Account Owners")]),
    ];

    private readonly nint _objectName;
    private readonly string _policyId;
    private readonly List<nint> _allocatedNames = [];
    private readonly RawSecurityDescriptor _original;
    private nint _accessArray;
    private uint _accessCount;
    private string _currentSddl;

    public DetachedDaclSecurityInformation(string objectName, string policyId, string sddl)
    {
        _objectName = Marshal.StringToCoTaskMemUni(objectName);
        _policyId = policyId;
        _currentSddl = sddl;
        _original = new RawSecurityDescriptor(sddl);
    }

    public string? EditedSddl { get; private set; }

    public int GetObjectInformation(SiObjectInfo* objectInformation)
    {
        if (objectInformation is null)
        {
            return AclUi.EPointer;
        }

        *objectInformation = new SiObjectInfo
        {
            // No SI_EDIT_OWNER: the owner of the policy string is not edited here.
            Flags = AclUi.SiAdvanced,
            ObjectName = _objectName,
            ObjectType = Guid.Empty,
        };
        return AclUi.SOk;
    }

    public int GetSecurity(uint requestedInformation, nint* securityDescriptor, int useDefault)
    {
        _ = useDefault;
        if (securityDescriptor is null)
        {
            return AclUi.EPointer;
        }

        *securityDescriptor = 0;
        if (requestedInformation == 0)
        {
            return AclUi.EInvalidArg;
        }

        try
        {
            *securityDescriptor = AclUi.CopyToLocalMemory(new RawSecurityDescriptor(_currentSddl));
            return *securityDescriptor == 0 ? AclUi.EOutOfMemory : AclUi.SOk;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or OutOfMemoryException)
        {
            return error is OutOfMemoryException ? AclUi.EOutOfMemory : AclUi.EInvalidArg;
        }
    }

    public int SetSecurity(uint securityInformation, nint securityDescriptor)
    {
        const uint allowed = AclUi.DaclSecurityInformation | AclUi.ProtectedDaclSecurityInformation | AclUi.UnprotectedDaclSecurityInformation;
        if (securityDescriptor == 0 ||
            (securityInformation & AclUi.DaclSecurityInformation) == 0 ||
            (securityInformation & ~allowed) != 0 ||
            (securityInformation & AclUi.ProtectedDaclSecurityInformation) != 0 &&
            (securityInformation & AclUi.UnprotectedDaclSecurityInformation) != 0)
        {
            return AclUi.EInvalidArg;
        }

        nint relativeBuffer = 0;
        try
        {
            if (!TryGetSelfRelativeDescriptor(securityDescriptor, out relativeBuffer, out int byteLength))
            {
                return AclUi.EInvalidArg;
            }

            byte[] bytes = new byte[byteLength];
            Marshal.Copy(relativeBuffer, bytes, 0, byteLength);
            RawSecurityDescriptor submitted = new(bytes, 0);

            // ACLUI submits only the part that the flags name, so the owner, the group and the SACL are absent here and come
            // from the original. It also always asks for automatic inheritance. That is a request to the function that
            // stores a descriptor on an object with a parent, and a policy string has none, so the original flags stay.
            const ControlFlags daclControlFlags =
                ControlFlags.DiscretionaryAclPresent |
                ControlFlags.DiscretionaryAclDefaulted |
                ControlFlags.DiscretionaryAclProtected;
            ControlFlags mergedFlags = (_original.ControlFlags & ~daclControlFlags) |
                (submitted.ControlFlags & daclControlFlags);
            if ((securityInformation & AclUi.ProtectedDaclSecurityInformation) != 0)
            {
                mergedFlags |= ControlFlags.DiscretionaryAclProtected;
            }
            else if ((securityInformation & AclUi.UnprotectedDaclSecurityInformation) != 0)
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
                return AclUi.EInvalidArg;
            }

            _currentSddl = edited;
            EditedSddl = edited;
            return AclUi.SOk;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or OverflowException or OutOfMemoryException)
        {
            return error is OutOfMemoryException ? AclUi.EOutOfMemory : AclUi.EInvalidArg;
        }
        finally
        {
            if (relativeBuffer != 0 && relativeBuffer != securityDescriptor)
            {
                _ = LocalFree(relativeBuffer);
            }
        }
    }

    public int GetAccessRights(Guid* objectType, uint flags, SiAccess** access, uint* count, uint* defaultAccess)
    {
        _ = objectType;
        _ = flags;
        if (access is null || count is null || defaultAccess is null)
        {
            return AclUi.EPointer;
        }

        if (_accessArray != 0)
        {
            *access = (SiAccess*)_accessArray;
            *count = _accessCount;
            *defaultAccess = 0;
            return AclUi.SOk;
        }

        try
        {
            uint[] observedMasks = ObservedAccessMasks(_original.DiscretionaryAcl);
            if (observedMasks.Length == 0)
            {
                *access = null;
                *count = 0;
                *defaultAccess = 0;
                return AclUi.SOk;
            }

            _accessArray = Marshal.AllocCoTaskMem(checked(AccessSize * observedMasks.Length));
            if (_accessArray == 0)
            {
                return AclUi.EOutOfMemory;
            }

            for (int index = 0; index < observedMasks.Length; index++)
            {
                nint name = Marshal.StringToCoTaskMemUni(RightName(observedMasks, index));
                _allocatedNames.Add(name);
                Marshal.StructureToPtr(new SiAccess
                {
                    Mask = observedMasks[index],
                    Name = name,
                    Flags = AclUi.SiAccessGeneral | AclUi.SiAccessSpecific,
                }, _accessArray + index * AccessSize, false);
            }

            _accessCount = (uint)observedMasks.Length;
            *access = (SiAccess*)_accessArray;
            *count = _accessCount;
            *defaultAccess = 0;
            return AclUi.SOk;
        }
        catch (OutOfMemoryException)
        {
            return AclUi.EOutOfMemory;
        }
    }

    public int MapGeneric(Guid* objectType, byte* aceFlags, uint* accessMask)
    {
        _ = objectType;
        _ = aceFlags;
        return accessMask is null ? AclUi.EPointer : AclUi.SOk;
    }

    public int GetInheritTypes(SiInheritType** inheritTypes, uint* count)
    {
        if (inheritTypes is null || count is null)
        {
            return AclUi.EPointer;
        }

        *inheritTypes = null;
        *count = 0;
        return AclUi.SOk;
    }

    public int PropertySheetPageCallback(nint window, uint message, uint page)
    {
        _ = window;
        _ = message;
        _ = page;
        return AclUi.SOk;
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
    }

    /// <summary>
    /// The name of one mask: the classic names of its rights, or the mask itself when the policy or a part of the mask is
    /// not known. Two masks of a policy never get the same name.
    /// </summary>
    private string RightName(uint[] masks, int index)
    {
        string? known = KnownRightName(masks[index]);
        string number = "0x" + masks[index].ToString("X8", CultureInfo.InvariantCulture);
        if (known is null)
        {
            return "Access rights " + number;
        }

        return masks.Count(mask => KnownRightName(mask) == known) > 1 ? $"{known} ({number})" : known;
    }

    private string? KnownRightName(uint mask)
    {
        foreach ((string policy, (uint Mask, string Name)[] rights) in PolicyRights)
        {
            if (_policyId.EndsWith(policy, StringComparison.OrdinalIgnoreCase))
            {
                uint named = rights.Aggregate(0u, (bits, right) => bits | right.Mask);
                return (mask & named) == 0 || (mask & ~(named | ComRightsExecute)) != 0
                    ? null
                    : string.Join(", ", rights.Where(right => (right.Mask & mask) != 0).Select(right => right.Name));
            }
        }

        return null;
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
}
