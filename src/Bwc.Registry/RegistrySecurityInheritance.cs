using System.Security.AccessControl;
using System.Security.Principal;

namespace Bwc.Registry;

/// <summary>
/// Computes the entries a key inherits from its parent: for the key that is written, for the subkeys after an ordinary
/// change (their own entries stay), and for the subkeys after "Replace all child object permission entries" (their own
/// entries are dropped, and the DACL is unprotected so it keeps inheriting). Inherited entries are marked
/// <c>INHERITED_ACE</c>.
/// </summary>
/// <remarks>
/// The rules follow the ACE inheritance flags for a container child. An entry is passed down only when it
/// carries <c>CONTAINER_INHERIT_ACE</c>. Keys have no object children, so an entry that only has
/// <c>OBJECT_INHERIT_ACE</c> does not apply to a subkey. The copy keeps <c>CONTAINER_INHERIT_ACE</c> so the
/// grandchildren inherit it too. <c>INHERIT_ONLY_ACE</c> is cleared on the copy, because the child applies
/// the entry itself. An entry with generic rights gives one entry for the child and one for the grandchildren.
/// <c>NO_PROPAGATE_INHERIT_ACE</c> stops the copy at the child. An attempt to compute the
/// inherited entries with <c>ConvertToAutoInheritPrivateObjectSecurity</c> returned an empty, protected DACL
/// for a parent with an inheritable entry, so the rules are applied here instead.
/// </remarks>
internal static class RegistrySecurityInheritance
{
    /// <summary>SE_DACL_AUTO_INHERIT_REQ and SE_DACL_AUTO_INHERITED, carried by every DACL this class computes.</summary>
    private const ControlFlags AutoInheritBits =
        ControlFlags.DiscretionaryAclAutoInheritRequired | ControlFlags.DiscretionaryAclAutoInherited;

    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint GenericExecute = 0x20000000;
    private const uint GenericAll = 0x10000000;
    private const uint KeyRead = 0x00020019;
    private const uint KeyWrite = 0x00020006;
    private const uint KeyExecute = 0x00020019;
    private const uint KeyAllAccess = 0x000F003F;

    /// <summary>
    /// Returns the self-relative descriptor for a child whose current descriptor is
    /// <paramref name="current"/>, given the parent's effective descriptor <paramref name="parent"/>.
    /// </summary>
    /// <param name="parent">The parent's effective owner, group and DACL, self-relative.</param>
    /// <param name="current">The child's current owner, group and DACL, self-relative.</param>
    /// <param name="replaceDacl">When true, the DACL is rebuilt from the parent's inheritable entries.</param>
    /// <param name="copyOwner">When true, the child's owner is taken from the parent.</param>
    /// <param name="copyGroup">When true, the child's primary group is taken from the parent.</param>
    public static byte[] ComputeChildDescriptor(
        ReadOnlySpan<byte> parent,
        ReadOnlySpan<byte> current,
        bool replaceDacl,
        bool copyOwner,
        bool copyGroup)
    {
        var parentRaw = new RawSecurityDescriptor(parent.ToArray(), 0);
        var currentRaw = new RawSecurityDescriptor(current.ToArray(), 0);

        // The protected flag is cleared so the child inherits from its parent again.
        ControlFlags flags = currentRaw.ControlFlags & ~ControlFlags.DiscretionaryAclProtected;
        SecurityIdentifier? owner = copyOwner ? parentRaw.Owner : currentRaw.Owner;
        SecurityIdentifier? group = copyGroup ? parentRaw.Group : currentRaw.Group;
        RawAcl dacl = replaceDacl
            ? InheritedAcl(parentRaw.DiscretionaryAcl, owner, group)
            : currentRaw.DiscretionaryAcl ?? new RawAcl(GenericAcl.AclRevision, 0);
        if (replaceDacl)
        {
            flags |= AutoInheritBits;
        }

        var result = new RawSecurityDescriptor(flags, owner, group, null, dacl);
        byte[] binary = new byte[result.BinaryLength];
        result.GetBinaryForm(binary, 0);
        RegistrySecurityDescriptor.Validate(binary);
        return binary;
    }

    /// <summary>
    /// True when a DACL write has to carry the parent's inheritable entries: the request holds a DACL, it is not
    /// protected, and aclui asked for auto-inheritance (<c>UNPROTECTED_DACL_SECURITY_INFORMATION</c> or the
    /// <c>SE_DACL_AUTO_INHERIT_REQ</c> control bit). A plain DACL write from the engine is stored as given.
    /// </summary>
    public static bool NeedsInheritedEntries(RegistrySecurityInformation information, ReadOnlySpan<byte> request)
    {
        if ((information & RegistrySecurityInformation.Dacl) == 0 ||
            (information & RegistrySecurityInformation.ProtectedDacl) != 0)
        {
            return false;
        }

        ControlFlags flags = new RawSecurityDescriptor(request.ToArray(), 0).ControlFlags;
        if ((flags & ControlFlags.DiscretionaryAclPresent) == 0)
        {
            return false;
        }

        bool unprotected = (information & RegistrySecurityInformation.UnprotectedDacl) != 0;
        if (!unprotected && (flags & ControlFlags.DiscretionaryAclProtected) != 0)
        {
            return false;
        }

        return unprotected || (flags & ControlFlags.DiscretionaryAclAutoInheritRequired) != 0;
    }

    /// <summary>
    /// Returns <paramref name="request"/> with its DACL replaced by the request's explicit entries followed by the
    /// entries inherited from <paramref name="parent"/>. An entry in the request that is already marked
    /// <c>INHERITED_ACE</c> is a stale copy from the time the editor opened, so it is dropped and recomputed. Owner,
    /// group, SACL and the control bits of the request are kept.
    /// </summary>
    /// <param name="request">The self-relative descriptor aclui sent.</param>
    /// <param name="parent">The parent key's descriptor with at least its DACL, self-relative.</param>
    /// <param name="childOwner">The key's owner, for a CREATOR OWNER entry. Null keeps the owner of the request.</param>
    /// <param name="childGroup">The key's primary group, for a CREATOR GROUP entry. Null keeps the request's group.</param>
    public static byte[] MergeInheritedEntries(
        ReadOnlySpan<byte> request,
        ReadOnlySpan<byte> parent,
        SecurityIdentifier? childOwner = null,
        SecurityIdentifier? childGroup = null)
    {
        var requestRaw = new RawSecurityDescriptor(request.ToArray(), 0);
        var parentRaw = new RawSecurityDescriptor(parent.ToArray(), 0);
        if (requestRaw.DiscretionaryAcl is null)
        {
            return request.ToArray();
        }

        RawAcl inherited = InheritedAcl(
            parentRaw.DiscretionaryAcl,
            requestRaw.Owner ?? childOwner,
            requestRaw.Group ?? childGroup);
        byte revision = Math.Max(requestRaw.DiscretionaryAcl.Revision, inherited.Revision);
        var merged = new RawAcl(revision, requestRaw.DiscretionaryAcl.Count + inherited.Count);
        foreach (GenericAce ace in requestRaw.DiscretionaryAcl)
        {
            if ((ace.AceFlags & AceFlags.Inherited) == 0)
            {
                merged.InsertAce(merged.Count, ace);
            }
        }

        foreach (GenericAce ace in inherited)
        {
            merged.InsertAce(merged.Count, ace);
        }

        var result = new RawSecurityDescriptor(
            requestRaw.ControlFlags | AutoInheritBits,
            requestRaw.Owner,
            requestRaw.Group,
            requestRaw.SystemAcl,
            merged);
        byte[] binary = new byte[result.BinaryLength];
        result.GetBinaryForm(binary, 0);
        RegistrySecurityDescriptor.Validate(binary);
        return binary;
    }

    /// <summary>
    /// Returns <paramref name="descriptor"/> with <c>SE_DACL_PROTECTED</c> set when the information holds
    /// <c>PROTECTED_DACL_SECURITY_INFORMATION</c> and cleared when it holds <c>UNPROTECTED_DACL_SECURITY_INFORMATION</c>.
    /// The registry reads the protection from the descriptor, not from the information bits. Only the control word is
    /// changed. An information value with neither bit returns the descriptor as it was.
    /// </summary>
    public static byte[] WithProtection(RegistrySecurityInformation information, ReadOnlySpan<byte> descriptor)
    {
        byte[] result = descriptor.ToArray();
        if (result.Length < 4 || (information & RegistrySecurityInformation.Dacl) == 0)
        {
            return result;
        }

        ushort control = (ushort)(result[2] | (result[3] << 8));
        if ((information & RegistrySecurityInformation.ProtectedDacl) != 0)
        {
            control |= (ushort)ControlFlags.DiscretionaryAclProtected;
        }
        else if ((information & RegistrySecurityInformation.UnprotectedDacl) != 0)
        {
            control = (ushort)(control & ~(ushort)ControlFlags.DiscretionaryAclProtected);
        }

        result[2] = (byte)(control & 0xFF);
        result[3] = (byte)(control >> 8);
        return result;
    }

    /// <summary>
    /// Returns <paramref name="descriptor"/> in auto-inherit form: each entry that equals an entry the parent passes
    /// down is marked <c>INHERITED_ACE</c>, and <c>SE_DACL_AUTO_INHERITED</c> is set. The registry stores no
    /// inherited marks (a key created under a parent holds plain copies), while the system security API and the
    /// classic editor present them. A protected DACL is returned unchanged, because it inherits nothing.
    /// </summary>
    /// <param name="descriptor">The key's self-relative descriptor with a DACL.</param>
    /// <param name="parent">The parent key's descriptor with at least its DACL, self-relative.</param>
    public static byte[] MarkInheritedEntries(ReadOnlySpan<byte> descriptor, ReadOnlySpan<byte> parent)
    {
        var raw = new RawSecurityDescriptor(descriptor.ToArray(), 0);
        RawAcl? dacl = raw.DiscretionaryAcl;
        if (dacl is null || (raw.ControlFlags & ControlFlags.DiscretionaryAclProtected) != 0)
        {
            return descriptor.ToArray();
        }

        bool[] matches = MatchInherited(
            dacl,
            InheritedAcl(new RawSecurityDescriptor(parent.ToArray(), 0).DiscretionaryAcl, raw.Owner, raw.Group));
        var marked = new RawAcl(dacl.Revision, dacl.Count);
        bool changed = false;
        for (int index = 0; index < dacl.Count; index++)
        {
            GenericAce ace = dacl[index];
            if (matches[index] && (ace.AceFlags & AceFlags.Inherited) == 0)
            {
                ace = Copy(ace);
                ace.AceFlags |= AceFlags.Inherited;
                changed = true;
            }

            marked.InsertAce(index, ace);
        }

        if (!changed)
        {
            return descriptor.ToArray();
        }

        var result = new RawSecurityDescriptor(
            raw.ControlFlags | ControlFlags.DiscretionaryAclAutoInherited,
            raw.Owner,
            raw.Group,
            raw.SystemAcl,
            marked);
        byte[] binaryForm = new byte[result.BinaryLength];
        result.GetBinaryForm(binaryForm, 0);
        RegistrySecurityDescriptor.Validate(binaryForm);
        return binaryForm;
    }

    /// <summary>
    /// Recomputes the inherited part of a subkey after its parent changed, for the lists in <paramref name="parts"/>
    /// (<see cref="RegistrySecurityInformation.Dacl"/>, <see cref="RegistrySecurityInformation.Sacl"/> or both).
    /// Inherited entries are replaced by what <paramref name="newParent"/> passes down. The subkey's own entries stay, in
    /// their order, before them. Returns null when no entry changes, so the subkey needs no write.
    /// </summary>
    /// <param name="current">The subkey's owner, group and the lists in <paramref name="parts"/>, self-relative.</param>
    /// <param name="oldParent">
    /// The parent's lists before the change, to find the inherited entries that carry no mark. Null when they are not
    /// known; the new lists are compared then.
    /// </param>
    /// <param name="newParent">The parent's lists as they are now.</param>
    public static InheritedEntriesUpdate? UpdateInheritedEntries(
        ReadOnlySpan<byte> current,
        byte[]? oldParent,
        byte[] newParent,
        RegistrySecurityInformation parts)
    {
        var raw = new RawSecurityDescriptor(current.ToArray(), 0);
        RawSecurityDescriptor? before = oldParent is null ? null : new RawSecurityDescriptor(oldParent, 0);
        var after = new RawSecurityDescriptor(newParent, 0);
        RegistrySecurityInformation following = parts & FollowedParts(raw);

        RawAcl? dacl = raw.DiscretionaryAcl;
        RawAcl? sacl = raw.SystemAcl;
        ControlFlags flags = raw.ControlFlags;
        RegistrySecurityInformation changed = RegistrySecurityInformation.None;

        if ((following & RegistrySecurityInformation.Dacl) != 0 && Recompute(
                dacl!,
                (flags & ControlFlags.DiscretionaryAclAutoInherited) != 0,
                before is null ? after.DiscretionaryAcl : before.DiscretionaryAcl,
                after.DiscretionaryAcl,
                raw) is { } newDacl)
        {
            dacl = newDacl;
            flags |= AutoInheritBits;
            changed |= RegistrySecurityInformation.Dacl;
        }

        if ((following & RegistrySecurityInformation.Sacl) != 0 && Recompute(
                sacl ?? new RawAcl(GenericAcl.AclRevision, 0),
                (flags & ControlFlags.SystemAclAutoInherited) != 0,
                before is null ? after.SystemAcl : before.SystemAcl,
                after.SystemAcl,
                raw) is { } newSacl)
        {
            sacl = newSacl;
            flags |= ControlFlags.SystemAclPresent
                | ControlFlags.SystemAclAutoInheritRequired
                | ControlFlags.SystemAclAutoInherited;
            changed |= RegistrySecurityInformation.Sacl;
        }

        if (changed == RegistrySecurityInformation.None)
        {
            return null;
        }

        var result = new RawSecurityDescriptor(flags, raw.Owner, raw.Group, sacl, dacl);
        byte[] binary = new byte[result.BinaryLength];
        result.GetBinaryForm(binary, 0);
        RegistrySecurityDescriptor.Validate(binary);
        return new InheritedEntriesUpdate(binary, changed);
    }

    /// <summary>
    /// The lists of a key that follow its parent: a list that is not protected. A key without a DACL gives everyone full
    /// access and passes nothing down, so its DACL does not follow either.
    /// </summary>
    public static RegistrySecurityInformation FollowedParts(ReadOnlySpan<byte> descriptor) =>
        FollowedParts(new RawSecurityDescriptor(descriptor.ToArray(), 0));

    private static RegistrySecurityInformation FollowedParts(RawSecurityDescriptor descriptor)
    {
        RegistrySecurityInformation parts = RegistrySecurityInformation.None;
        if (descriptor.DiscretionaryAcl is not null &&
            (descriptor.ControlFlags & ControlFlags.DiscretionaryAclProtected) == 0)
        {
            parts |= RegistrySecurityInformation.Dacl;
        }

        if ((descriptor.ControlFlags & ControlFlags.SystemAclProtected) == 0)
        {
            parts |= RegistrySecurityInformation.Sacl;
        }

        return parts;
    }

    /// <summary>True when both parents pass the same entries down in the lists of <paramref name="parts"/>.</summary>
    public static bool PassesDownTheSame(byte[] first, byte[] second, RegistrySecurityInformation parts)
    {
        var left = new RawSecurityDescriptor(first, 0);
        var right = new RawSecurityDescriptor(second, 0);
        return ((parts & RegistrySecurityInformation.Dacl) == 0 ||
                SameEntries(InheritedAcl(left.DiscretionaryAcl), InheritedAcl(right.DiscretionaryAcl))) &&
            ((parts & RegistrySecurityInformation.Sacl) == 0 ||
                SameEntries(InheritedAcl(left.SystemAcl), InheritedAcl(right.SystemAcl)));
    }

    private static RawAcl? Recompute(
        RawAcl current,
        bool autoInherited,
        RawAcl? oldParent,
        RawAcl? newParent,
        RawSecurityDescriptor key)
    {
        // A list in auto-inherit form has its marks. In any other list the inherited entries are plain copies of what
        // the parent passed down when the key was made.
        bool[] matches = autoInherited
            ? new bool[current.Count]
            : MatchInherited(current, InheritedAcl(oldParent, key.Owner, key.Group));
        RawAcl inherited = InheritedAcl(newParent, key.Owner, key.Group);
        var updated = new RawAcl(Math.Max(current.Revision, inherited.Revision), current.Count + inherited.Count);
        for (int index = 0; index < current.Count; index++)
        {
            if (!matches[index] && (current[index].AceFlags & AceFlags.Inherited) == 0)
            {
                updated.InsertAce(updated.Count, current[index]);
            }
        }

        foreach (GenericAce ace in inherited)
        {
            updated.InsertAce(updated.Count, ace);
        }

        return SameEntries(current, updated) ? null : updated;
    }

    /// <summary>
    /// Finds the entries of <paramref name="acl"/> that <paramref name="inherited"/> accounts for. Each inherited entry
    /// accounts for one entry, and for one that carries the mark already before one that does not.
    /// </summary>
    private static bool[] MatchInherited(RawAcl acl, RawAcl inherited)
    {
        var matches = new bool[acl.Count];
        foreach (GenericAce wanted in inherited)
        {
            int found = -1;
            for (int index = 0; index < acl.Count; index++)
            {
                if (matches[index] || !SameEntry(acl[index], wanted))
                {
                    continue;
                }

                if ((acl[index].AceFlags & AceFlags.Inherited) != 0)
                {
                    found = index;
                    break;
                }

                if (found < 0)
                {
                    found = index;
                }
            }

            if (found >= 0)
            {
                matches[found] = true;
            }
        }

        return matches;
    }

    /// <summary>True when both lists hold the same entries in the same order, ignoring <c>INHERITED_ACE</c>.</summary>
    private static bool SameEntries(RawAcl first, RawAcl second)
    {
        if (first.Count != second.Count)
        {
            return false;
        }

        for (int index = 0; index < first.Count; index++)
        {
            GenericAce left = Copy(first[index]);
            GenericAce right = Copy(second[index]);
            left.AceFlags &= ~AceFlags.Inherited;
            right.AceFlags &= ~AceFlags.Inherited;
            if (!left.Equals(right))
            {
                return false;
            }
        }

        return true;
    }

    private static GenericAce Copy(GenericAce ace)
    {
        byte[] binary = new byte[ace.BinaryLength];
        ace.GetBinaryForm(binary, 0);
        return GenericAce.CreateFromBinaryForm(binary, 0);
    }

    /// <summary>True when both entries have the same type, trustee, mask and flags, ignoring <c>INHERITED_ACE</c>.</summary>
    private static bool SameEntry(GenericAce candidate, GenericAce wanted)
    {
        if (candidate is not QualifiedAce left || wanted is not QualifiedAce right)
        {
            return false;
        }

        const AceFlags Ignored = AceFlags.Inherited;
        return left.AceType == right.AceType &&
            MapGeneric((uint)left.AccessMask) == MapGeneric((uint)right.AccessMask) &&
            (left.AceFlags & ~Ignored) == (right.AceFlags & ~Ignored) &&
            left.SecurityIdentifier.Equals(right.SecurityIdentifier) &&
            left.GetOpaque().AsSpan().SequenceEqual(right.GetOpaque());
    }

    /// <summary>
    /// Returns the DACL or SACL a container child inherits from <paramref name="parentDacl"/>. A null parent DACL
    /// gives an empty DACL, which grants nothing except the owner's implicit rights. An entry with generic rights,
    /// or for CREATOR OWNER or CREATOR GROUP, gives two entries, as the system does: an effective entry with key
    /// rights, for the child's owner or group in place of the creator, and the inherit-only copy for the grandchildren.
    /// </summary>
    /// <param name="childOwner">The child's owner. Null leaves CREATOR OWNER entries as inherit-only copies.</param>
    /// <param name="childGroup">The child's primary group. Null leaves CREATOR GROUP entries as inherit-only copies.</param>
    internal static RawAcl InheritedAcl(
        RawAcl? parentDacl,
        SecurityIdentifier? childOwner = null,
        SecurityIdentifier? childGroup = null)
    {
        byte revision = parentDacl?.Revision ?? GenericAcl.AclRevision;
        var inherited = new RawAcl(revision, 0);
        if (parentDacl is null)
        {
            return inherited;
        }

        var creatorOwner = new SecurityIdentifier(WellKnownSidType.CreatorOwnerSid, null);
        var creatorGroup = new SecurityIdentifier(WellKnownSidType.CreatorGroupSid, null);

        foreach (GenericAce ace in parentDacl)
        {
            AceFlags flags = ace.AceFlags;
            if ((flags & AceFlags.ContainerInherit) == 0)
            {
                continue;
            }

            if (ace is CommonAce common)
            {
                bool hasGenericRights = MapGeneric((uint)common.AccessMask) != (uint)common.AccessMask;
                SecurityIdentifier? account =
                    common.SecurityIdentifier.Equals(creatorOwner) ? childOwner :
                    common.SecurityIdentifier.Equals(creatorGroup) ? childGroup :
                    hasGenericRights ? common.SecurityIdentifier : null;
                if (account is not null)
                {
                    AddSplitEntry(inherited, common, account);
                    continue;
                }
            }

            AceFlags copyFlags = flags | AceFlags.Inherited;
            if ((flags & AceFlags.NoPropagateInherit) != 0)
            {
                // The copy stops at this child: it carries no inheritance flags for the grandchildren.
                copyFlags &= ~(AceFlags.ContainerInherit
                    | AceFlags.ObjectInherit
                    | AceFlags.InheritOnly
                    | AceFlags.NoPropagateInherit);
            }
            else if (!IsCreatorEntry(ace, creatorOwner, creatorGroup))
            {
                // The child applies the entry itself, so the copy is not inherit-only.
                copyFlags &= ~AceFlags.InheritOnly;
            }
            else
            {
                // A creator entry without a known owner or group applies to nobody here.
                copyFlags |= AceFlags.InheritOnly;
            }

            GenericAce copy = Copy(ace);
            copy.AceFlags = copyFlags;
            inherited.InsertAce(inherited.Count, copy);
        }

        return inherited;
    }

    private static bool IsCreatorEntry(GenericAce ace, SecurityIdentifier creatorOwner, SecurityIdentifier creatorGroup) =>
        ace is QualifiedAce qualified &&
        (qualified.SecurityIdentifier.Equals(creatorOwner) || qualified.SecurityIdentifier.Equals(creatorGroup));

    /// <summary>
    /// Adds the effective entry for <paramref name="account"/> and, unless the parent entry stops at the child, the
    /// inherit-only copy that the grandchildren inherit.
    /// </summary>
    private static void AddSplitEntry(RawAcl inherited, CommonAce parentEntry, SecurityIdentifier account)
    {
        AceFlags auditFlags = parentEntry.AceFlags & AceFlags.AuditFlags;
        inherited.InsertAce(
            inherited.Count,
            new CommonAce(
                AceFlags.Inherited | auditFlags,
                parentEntry.AceQualifier,
                (int)MapGeneric((uint)parentEntry.AccessMask),
                account,
                parentEntry.IsCallback,
                parentEntry.GetOpaque()));

        if ((parentEntry.AceFlags & AceFlags.NoPropagateInherit) != 0)
        {
            return;
        }

        GenericAce copy = Copy(parentEntry);
        copy.AceFlags = (parentEntry.AceFlags & (AceFlags.ContainerInherit | AceFlags.ObjectInherit))
            | AceFlags.InheritOnly
            | AceFlags.Inherited
            | auditFlags;
        inherited.InsertAce(inherited.Count, copy);
    }

    /// <summary>Maps the generic rights of a registry key entry to key rights.</summary>
    internal static uint MapGeneric(uint mask)
    {
        uint result = mask & ~(GenericRead | GenericWrite | GenericExecute | GenericAll);
        if ((mask & GenericRead) != 0)
        {
            result |= KeyRead;
        }

        if ((mask & GenericWrite) != 0)
        {
            result |= KeyWrite;
        }

        if ((mask & GenericExecute) != 0)
        {
            result |= KeyExecute;
        }

        if ((mask & GenericAll) != 0)
        {
            result |= KeyAllAccess;
        }

        return result;
    }
}

/// <summary>
/// The new descriptor of a subkey, and the lists in it that differ from the stored ones and have to be written.
/// </summary>
internal sealed record InheritedEntriesUpdate(byte[] Descriptor, RegistrySecurityInformation Changed);
