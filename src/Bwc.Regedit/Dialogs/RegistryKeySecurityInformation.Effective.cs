using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Bwc.Core;
using Bwc.Registry;

namespace Bwc.Regedit.Dialogs;

/// <summary>What aclui asks for its Effective Access page and its "Inherited from" column.</summary>
internal sealed unsafe partial class RegistryKeySecurityInformation
{
    // The deepest ancestor chain read for the "Inherited from" column. Registry paths are far shallower.
    private const int MaxInheritLevels = 64;

    /// <summary>
    /// Returns the access that <paramref name="pUserSid"/> holds on the key, for the Effective Access page. The DACL is
    /// read in order: the owner holds READ_CONTROL and WRITE_DAC, an allow entry adds the rights not yet denied, and a
    /// deny entry removes the rights not yet allowed. Entries for the SID and for Everyone count. For the current
    /// user, the entries for its groups count too. A null DACL grants everything. Permissions.md section 38.
    /// </summary>
    public int GetEffectivePermission(
        Guid* pguidObjectType,
        nint pUserSid,
        nint pszServerName,
        nint pSD,
        nint* ppObjectTypeList,
        uint* pcObjectTypeListLength,
        uint** ppGrantedAccessList,
        uint* pcGrantedAccessListLength)
    {
        _ = pguidObjectType;
        _ = pszServerName;

        if (ppObjectTypeList is null || pcObjectTypeListLength is null || ppGrantedAccessList is null ||
            pcGrantedAccessListLength is null)
        {
            return E_POINTER;
        }

        *ppObjectTypeList = 0;
        *pcObjectTypeListLength = 0;
        *ppGrantedAccessList = null;
        *pcGrantedAccessListLength = 0;

        try
        {
            byte[] descriptor = pSD != 0
                ? RegistrySecurityDescriptor.CopyFromNative(pSD)
                : _reader.GetKeySecurity(_path, RegistrySecurityInformation.Owner | RegistrySecurityInformation.Dacl);
            SecurityIdentifier sid = pUserSid != 0
                ? new SecurityIdentifier(pUserSid)
                : WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("No current user SID.");

            // aclui frees the granted-access list with LocalFree. The object-type list is one static entry with level 0
            // that points at a zero GUID, the plain object case. It is shared and never freed (permissions.md section 42).
            uint* granted = (uint*)RegistryPermissionsDialog.AllocateLocal(sizeof(uint));
            if (granted is null)
            {
                return E_OUTOFMEMORY;
            }

            *granted = EffectiveMask(descriptor, sid);

            *ppObjectTypeList = PlainObjectTypeList();
            *pcObjectTypeListLength = 1;
            *ppGrantedAccessList = granted;
            *pcGrantedAccessListLength = 1;
            return S_OK;
        }
        catch (RegistryOperationException ex)
        {
            return ex.HResult;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log.Exception("Registry permissions could not compute the effective access.", ex);
            return E_FAIL;
        }
    }

    private static nint _plainObjectTypeList;

    /// <summary>
    /// One OBJECT_TYPE_LIST entry (level 0, sbz 0, pointer to a zero GUID) in native memory that lives as long as the
    /// process. aclui reads it and does not free it.
    /// </summary>
    private static nint PlainObjectTypeList()
    {
        if (_plainObjectTypeList != 0)
        {
            return _plainObjectTypeList;
        }

        // 16 bytes for the zero GUID, then 16 for the entry (WORD, WORD, pad, GUID*).
        nint block = (nint)NativeMemory.AllocZeroed(32);
        *(nint*)(block + 24) = block;
        nint previous = Interlocked.CompareExchange(ref _plainObjectTypeList, block + 16, 0);
        if (previous != 0)
        {
            NativeMemory.Free((void*)block);
            return previous;
        }

        return block + 16;
    }

    private static uint EffectiveMask(byte[] descriptor, SecurityIdentifier sid)
    {
        var raw = new RawSecurityDescriptor(descriptor, 0);
        if (raw.DiscretionaryAcl is null)
        {
            return KEY_ALL_ACCESS;
        }

        uint allowed = 0;
        uint denied = 0;
        if (raw.Owner is not null && raw.Owner.Equals(sid))
        {
            allowed |= READ_CONTROL | WRITE_DAC;
        }

        var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
        using WindowsIdentity current = WindowsIdentity.GetCurrent();
        bool isCurrentUser = current.User is not null && current.User.Equals(sid);

        foreach (GenericAce ace in raw.DiscretionaryAcl)
        {
            if (ace is not QualifiedAce qualified)
            {
                continue;
            }

            if ((qualified.AceFlags & AceFlags.InheritOnly) != 0)
            {
                // An inherit-only entry is for the children, not for the key (permissions.md section 42, item F).
                continue;
            }

            SecurityIdentifier aceSid = qualified.SecurityIdentifier;
            bool applies = aceSid.Equals(sid) || aceSid.Equals(everyone);
            if (!applies && isCurrentUser)
            {
                foreach (IdentityReference group in current.Groups ?? new IdentityReferenceCollection())
                {
                    applies |= group.Equals(aceSid);
                }
            }

            if (!applies)
            {
                continue;
            }

            uint mask = MapGenericRights((uint)qualified.AccessMask);
            if (qualified.AceQualifier == AceQualifier.AccessAllowed)
            {
                allowed |= mask & ~denied;
            }
            else if (qualified.AceQualifier == AceQualifier.AccessDenied)
            {
                denied |= mask & ~allowed;
            }
        }

        return allowed & ~denied;
    }

    private static uint MapGenericRights(uint mask)
    {
        if ((mask & GENERIC_READ) != 0) mask |= KEY_READ;
        if ((mask & GENERIC_WRITE) != 0) mask |= KEY_WRITE;
        if ((mask & GENERIC_EXECUTE) != 0) mask |= KEY_EXECUTE;
        if ((mask & GENERIC_ALL) != 0) mask |= KEY_ALL_ACCESS;
        return mask & ~(GENERIC_READ | GENERIC_WRITE | GENERIC_EXECUTE | GENERIC_ALL);
    }

    /// <summary>
    /// Tells aclui where each entry of <paramref name="pAcl"/> was inherited from. An explicit entry has gap 0 and no
    /// name. An inherited entry names the nearest ancestor that holds the same entry explicitly, as aclui shows it in the
    /// "Inherited from" column (permissions.md section 41). The block is one LocalAlloc, which aclui frees.
    /// </summary>
    public int GetInheritSource(uint securityInformation, nint pAcl, nint* ppInheritArray)
    {
        if (ppInheritArray is null)
        {
            return E_POINTER;
        }

        *ppInheritArray = 0;
        if ((securityInformation & (uint)RegistrySecurityInformation.Dacl) == 0 || pAcl == 0)
        {
            return E_NOTIMPL;
        }

        try
        {
            int size = *(ushort*)(pAcl + 2);
            byte[] aclBytes = new byte[size];
            Marshal.Copy(pAcl, aclBytes, 0, size);
            var acl = new RawAcl(aclBytes, 0);

            (int Gap, string? Name)[] sources = InheritSources(acl);
            nint block = BuildInheritBlock(sources);
            if (block == 0)
            {
                return E_OUTOFMEMORY;
            }

            *ppInheritArray = block;
            return S_OK;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or RegistryOperationException)
        {
            Log.Exception("Registry permissions could not work out where the entries were inherited from.", ex);
            return E_FAIL;
        }
    }

    private (int Gap, string? Name)[] InheritSources(RawAcl acl)
    {
        var sources = new (int Gap, string? Name)[acl.Count];
        List<(RegistryPath Path, RawAcl? Dacl)>? ancestors = null;

        for (int index = 0; index < acl.Count; index++)
        {
            GenericAce ace = acl[index];
            if ((ace.AceFlags & AceFlags.Inherited) == 0)
            {
                continue;
            }

            ancestors ??= ReadAncestorDacls();
            if (ancestors.Count == 0)
            {
                continue;
            }

            // The parent is the fallback when no ancestor holds the entry explicitly any more.
            sources[index] = (1, InheritSourceName(ancestors[0].Path));
            for (int level = 0; level < ancestors.Count; level++)
            {
                GenericAce? match = FindSameEntry(ancestors[level].Dacl, ace);
                if (match is null)
                {
                    break;
                }

                if ((match.AceFlags & AceFlags.Inherited) == 0)
                {
                    sources[index] = (level + 1, InheritSourceName(ancestors[level].Path));
                    break;
                }
            }
        }

        return sources;
    }

    /// <summary>The DACLs of the key's ancestors, nearest first. An ancestor that cannot be read ends the list.</summary>
    private List<(RegistryPath Path, RawAcl? Dacl)> ReadAncestorDacls()
    {
        var ancestors = new List<(RegistryPath Path, RawAcl? Dacl)>();
        RegistryPath? current = _path.Parent;
        while (current is not null && ancestors.Count < MaxInheritLevels)
        {
            try
            {
                byte[] descriptor = _reader.GetKeySecurity(current, RegistrySecurityInformation.Dacl);
                ancestors.Add((current, new RawSecurityDescriptor(descriptor, 0).DiscretionaryAcl));
            }
            catch (RegistryOperationException)
            {
                break;
            }

            current = current.Parent;
        }

        return ancestors;
    }

    private static GenericAce? FindSameEntry(RawAcl? dacl, GenericAce wanted)
    {
        if (dacl is null || wanted is not QualifiedAce wantedAce)
        {
            return null;
        }

        foreach (GenericAce candidate in dacl)
        {
            if (candidate is QualifiedAce qualified &&
                (qualified.AceFlags & AceFlags.ContainerInherit) != 0 &&
                qualified.AceQualifier == wantedAce.AceQualifier &&
                qualified.AccessMask == wantedAce.AccessMask &&
                qualified.SecurityIdentifier.Equals(wantedAce.SecurityIdentifier))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>The root without HKEY_ and the key path, as classic shows it: CURRENT_USER\Software.</summary>
    private static string InheritSourceName(RegistryPath path)
    {
        string root = path.Root.DisplayName();
        const string Prefix = "HKEY_";
        if (root.StartsWith(Prefix, StringComparison.Ordinal))
        {
            root = root[Prefix.Length..];
        }

        return path.Components.Count == 0 ? root : root + "\\" + string.Join('\\', path.Components);
    }

    private static nint BuildInheritBlock((int Gap, string? Name)[] sources)
    {
        int entries = sources.Length * sizeof(InheritedFrom);
        int total = entries;
        foreach ((int _, string? name) in sources)
        {
            total += name is null ? 0 : (name.Length + 1) * sizeof(char);
        }

        nint block = RegistryPermissionsDialog.AllocateLocal(Math.Max(total, 1));
        if (block == 0)
        {
            return 0;
        }

        var array = (InheritedFrom*)block;
        char* text = (char*)(block + entries);
        for (int index = 0; index < sources.Length; index++)
        {
            array[index].GenerationGap = sources[index].Gap;
            array[index].AncestorName = 0;
            string? name = sources[index].Name;
            if (name is null)
            {
                continue;
            }

            array[index].AncestorName = (nint)text;
            name.AsSpan().CopyTo(new Span<char>(text, name.Length));
            text[name.Length] = '\0';
            text += name.Length + 1;
        }

        return block;
    }
}
