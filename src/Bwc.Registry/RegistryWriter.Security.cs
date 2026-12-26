using System.Security.AccessControl;
using System.Security.Principal;
using Bwc.Registry.Privileges;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.System.Registry;

namespace Bwc.Registry;

/// <summary>
/// Progress for a security change. <see cref="Path"/> is the key that was just changed, and
/// <see cref="KeysChanged"/> is the running count for the whole call.
/// </summary>
public sealed record KeySecurityProgress(RegistryPath Path, int KeysChanged);

/// <summary>
/// Permission propagation for the Permissions dialog. The key receives the descriptor it was given. Each
/// key below it receives only the entries it inherits from its parent. See
/// docs/failure-modes/permissions.md sections 15 to 22 and docs/failure-modes/registry-writer.md section I.
/// </summary>
public sealed partial class RegistryWriter
{
    private const int ErrorInvalidName = 123;
    private const int ErrorInvalidSecurityDescriptor = 1338;
    private const uint OwnerAndGroupAndDacl = (uint)(RegistrySecurityInformation.Owner
        | RegistrySecurityInformation.Group
        | RegistrySecurityInformation.Dacl);

    /// <summary>
    /// Applies <paramref name="securityDescriptor"/> to <paramref name="path"/>. When
    /// <paramref name="propagateToSubkeys"/> is true, every key below it is updated the way classic
    /// "Replace all child object permission entries" works: each child's DACL, owner and group are
    /// computed from its parent, so the child holds only the entries it inherits. Each key goes through
    /// the write policy. The sandbox refuses the whole call, before any key changes, when the subtree
    /// contains a symbolic link. The walk checks <paramref name="cancellationToken"/> before each key and
    /// reports <paramref name="progress"/> after each one. A failure on one key does not stop the walk: the key is
    /// listed in <see cref="RegistrySecurityWalkException"/> and the walk goes on with its siblings. A failure on the
    /// root, or a walk that reaches the depth limit, stops at once. Keys already changed keep their new descriptor,
    /// and no rollback is attempted.
    /// </summary>
    /// <remarks>
    /// Propagation refuses SACL information with <see cref="ArgumentException"/> before any change. Owner and
    /// group are copied to the children only when they are part of <paramref name="information"/>.
    /// </remarks>
    public void SetKeySecurity(
        RegistryPath path,
        ReadOnlySpan<byte> securityDescriptor,
        RegistrySecurityInformation information,
        bool propagateToSubkeys,
        IProgress<KeySecurityProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        cancellationToken.ThrowIfCancellationRequested();

        const string Operation = nameof(RegistryWriteOperation.SetKeySecurity);
        path = StoredPath(path);
        Authorize(path, RegistryWriteOperation.SetKeySecurity);
        ValidateSecurityArguments(information, securityDescriptor);

        if (!propagateToSubkeys)
        {
            SetKeySecurity(path, information, securityDescriptor);
            progress?.Report(new KeySecurityProgress(path, 1));
            return;
        }

        if ((information & RegistrySecurityInformation.Sacl) != 0)
        {
            throw new ArgumentException(
                "Permission propagation does not carry audit entries. Change the audit entries with a separate, non-propagating call.",
                nameof(information));
        }

        byte[] descriptor = securityDescriptor.ToArray();
        RegistrySecurityInformation childInformation = information
            & (RegistrySecurityInformation.Dacl | RegistrySecurityInformation.Owner | RegistrySecurityInformation.Group);

        if (_policy.RejectsSymbolicLinks)
        {
            // Refuse before the first key changes, so a refused propagation leaves every key as it was.
            EnsureSubtreeHasNoSymbolicLinks(path, Operation);
        }

        // The subkey names are listed before the root changes. The new DACL may deny the current user
        // enumeration, and the walk must still reach every key. A key that cannot be listed yet is listed
        // after its change instead.
        IReadOnlyList<string>? rootNames = childInformation == RegistrySecurityInformation.None
            ? null
            : TryListSubkeyNames(path, Operation);

        var walk = new SecurityWalk(progress, cancellationToken);
        SetKeySecurity(path, information, descriptor);
        walk.Report(path);

        if (childInformation != RegistrySecurityInformation.None)
        {
            ReplaceSubkeyEntries(path, rootNames, childInformation, walk);
        }

        walk.ThrowIfAnyFailed();
    }

    /// <summary>
    /// Replaces the security of every key below <paramref name="path"/>, which has its new descriptor already.
    /// <paramref name="names"/> are its subkeys, or null when they could not be listed before the change.
    /// </summary>
    private void ReplaceSubkeyEntries(
        RegistryPath path,
        IReadOnlyList<string>? names,
        RegistrySecurityInformation childInformation,
        SecurityWalk walk)
    {
        const string Operation = nameof(RegistryWriteOperation.SetKeySecurity);

        // The children inherit from the key as it now stands, so the parent is read back after the write.
        byte[] parentEffective;
        using (SafeRegistryKeyHandle handle = OpenKey(path, (REG_SAM_FLAGS)ReadControlStandardRight, Operation, path))
        {
            parentEffective = ReadSecurityDescriptor(handle, (RegistrySecurityInformation)OwnerAndGroupAndDacl, Operation, path);
        }

        PropagateToChildren(path, parentEffective, names ?? ListSubkeyNames(path, Operation), childInformation, walk, depth: 0);
    }

    /// <summary>
    /// Sets the owner of <paramref name="path"/> and of every key below it to the owner in
    /// <paramref name="securityDescriptor"/> (classic "Replace owner on subcontainers and objects"). Each key is
    /// opened with WRITE_OWNER alone and receives only the owner. A key that fails is recorded and the walk
    /// continues with the keys below it and with its siblings. The root is written first, and a root failure throws
    /// at once. When any subkey failed, <see cref="RegistrySecurityWalkException"/> lists them after the walk.
    /// </summary>
    public void SetKeyOwnerTree(
        RegistryPath path,
        ReadOnlySpan<byte> securityDescriptor,
        IProgress<KeySecurityProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        cancellationToken.ThrowIfCancellationRequested();

        const string Operation = nameof(RegistryWriteOperation.SetKeySecurity);
        path = StoredPath(path);
        Authorize(path, RegistryWriteOperation.SetKeySecurity);
        ValidateSecurityArguments(RegistrySecurityInformation.Owner, securityDescriptor);

        if (_policy.RejectsSymbolicLinks)
        {
            EnsureSubtreeHasNoSymbolicLinks(path, Operation);
        }

        var walk = new SecurityWalk(progress, cancellationToken);
        WriteOwnerTree(path, securityDescriptor.ToArray(), walk);
        walk.ThrowIfAnyFailed();
    }

    /// <summary>
    /// The key that a security change is about. The walks take the listed subkeys for children of this key and read its
    /// parent, so they never run on a path of the merged HKEY_CLASSES_ROOT (permissions.md section 49).
    /// </summary>
    private RegistryPath StoredPath(RegistryPath path) => _roots.IsRemote ? path : ClassesRootView.StoredPath(path);

    private void WriteOwnerTree(RegistryPath path, byte[] descriptor, SecurityWalk walk)
    {
        const string Operation = nameof(RegistryWriteOperation.SetKeySecurity);

        // SeTakeOwnershipPrivilege, when the token holds it, is on for the whole walk and put back after.
        using OptionalPrivilegeScope privileges = OptionalPrivilegeScope.Enable(OptionalPrivilegeScope.TakeOwnershipPrivilege);

        IReadOnlyList<string>? names = TryListSubkeyNames(path, Operation);
        SetKeySecurity(path, RegistrySecurityInformation.Owner, descriptor);
        walk.Report(path);

        OwnerWalk(path, names ?? ListSubkeyNames(path, Operation), descriptor, walk, depth: 0);
    }

    private void OwnerWalk(
        RegistryPath path,
        IReadOnlyList<string> names,
        byte[] descriptor,
        SecurityWalk walk,
        int depth)
    {
        const string Operation = nameof(RegistryWriteOperation.SetKeySecurity);

        walk.CancellationToken.ThrowIfCancellationRequested();
        EnsureWalkDepth(path, depth, Operation);

        foreach (string name in names)
        {
            walk.CancellationToken.ThrowIfCancellationRequested();

            // The names come from the registry, which allows "." and "..", so the safe append is used (writer section K).
            RegistryPath? childPath = TryAppendChild(path, name, Operation, walk.Failures);
            if (childPath is null)
            {
                continue;
            }

            RegistryPath child = childPath;
            IReadOnlyList<string>? childNames;
            try
            {
                Authorize(child, RegistryWriteOperation.SetKeySecurity);
                childNames = TryListSubkeyNames(child, Operation, asNode: true);

                // When this fails, the owner of this key is unchanged. The keys below it are still walked, because
                // their owners do not depend on this key's security.
                WriteChildOwner(child, descriptor, walk);
                childNames ??= ListSubkeyNames(child, Operation, asNode: true);
            }
            catch (RegistryOperationException error)
            {
                walk.Failures.Add(error);
                continue;
            }

            OwnerWalk(child, childNames, descriptor, walk, depth + 1);
        }
    }

    /// <summary>Writes the owner of one key below the selected one. A refusal is recorded.</summary>
    private void WriteChildOwner(RegistryPath child, byte[] descriptor, SecurityWalk walk)
    {
        const string Operation = nameof(RegistryWriteOperation.SetKeySecurity);

        try
        {
            using (SafeRegistryKeyHandle handle = OpenKey(child, (REG_SAM_FLAGS)WriteOwnerStandardRight, Operation, child, asNode: true))
            {
                WriteSecurityDescriptor(handle, RegistrySecurityInformation.Owner, descriptor, Operation, child);
            }

            walk.Report(child);
        }
        catch (RegistryOperationException error)
        {
            walk.Failures.Add(error);
        }
    }

    /// <summary>
    /// Reads the parent's DACL and returns the request with the parent's inheritable entries appended. A parent that
    /// cannot be read fails the write with the native error: falling back to the explicit-only descriptor would drop
    /// the key's inherited entries.
    /// </summary>
    private byte[] MergeParentEntries(
        RegistryPath path,
        RegistryPath parentPath,
        ReadOnlySpan<byte> request,
        string operation)
    {
        byte[] parent;
        using (SafeRegistryKeyHandle handle = OpenKey(parentPath, (REG_SAM_FLAGS)ReadControlStandardRight, operation, path))
        {
            parent = ReadSecurityDescriptor(handle, RegistrySecurityInformation.Dacl, operation, path);
        }

        // The key's own owner and group stand in for CREATOR OWNER and CREATOR GROUP when the request has none. A key
        // that cannot be read for them keeps the creator entries as inherit-only copies.
        SecurityIdentifier? owner = null;
        SecurityIdentifier? group = null;
        try
        {
            using SafeRegistryKeyHandle own = OpenKey(path, (REG_SAM_FLAGS)ReadControlStandardRight, operation, path);
            var key = new RawSecurityDescriptor(
                ReadSecurityDescriptor(
                    own,
                    RegistrySecurityInformation.Owner | RegistrySecurityInformation.Group,
                    operation,
                    path),
                0);
            owner = key.Owner;
            group = key.Group;
        }
        catch (RegistryOperationException)
        {
            // The merge goes on without them.
        }

        try
        {
            return RegistrySecurityInheritance.MergeInheritedEntries(request, parent, owner, group);
        }
        catch (ArgumentException ex)
        {
            throw new RegistryOperationException(operation, path, ErrorInvalidSecurityDescriptor, ex.Message);
        }
    }

    private void PropagateToChildren(
        RegistryPath path,
        byte[] parentEffective,
        IReadOnlyList<string> names,
        RegistrySecurityInformation childInformation,
        SecurityWalk walk,
        int depth)
    {
        const string Operation = nameof(RegistryWriteOperation.SetKeySecurity);

        walk.CancellationToken.ThrowIfCancellationRequested();
        EnsureWalkDepth(path, depth, Operation);

        foreach (string name in names)
        {
            walk.CancellationToken.ThrowIfCancellationRequested();

            // The names come from the registry, which allows "." and "..", so the safe append is used (writer section K).
            RegistryPath? childPath = TryAppendChild(path, name, Operation, walk.Failures);
            if (childPath is null)
            {
                continue;
            }

            RegistryPath child = childPath;
            byte[] childEffective;
            IReadOnlyList<string>? childNames = null;
            try
            {
                Authorize(child, RegistryWriteOperation.SetKeySecurity);
                WriteOwnerFirst(child, walk);

                // The child's own subkeys are listed before the child's DACL changes. The new DACL may deny the
                // owner KEY_ENUMERATE_SUB_KEYS, which would stop the walk below the child.
                childNames = TryListSubkeyNames(child, Operation, asNode: true);

                childEffective = ReplaceWithInheritedEntries(child, parentEffective, childInformation);

                walk.Report(child);

                childNames ??= ListSubkeyNames(child, Operation, asNode: true);
            }
            catch (RegistryOperationException error)
            {
                // The walk continues with the next sibling. The keys below this one keep their entries, because
                // their inherited entries cannot be computed from this key's new DACL.
                walk.Failures.Add(error);
                WriteOwnersBelow(child, childNames, walk, depth + 1);
                continue;
            }

            PropagateToChildren(child, childEffective, childNames, childInformation, walk, depth + 1);
        }
    }

    /// <summary>
    /// Lists the names of the subkeys of <paramref name="path"/>. Returns null when the current access does
    /// not allow the listing, so the caller can list the key after its DACL changes.
    /// </summary>
    private IReadOnlyList<string>? TryListSubkeyNames(RegistryPath path, string operation, bool asNode = false)
    {
        try
        {
            return ListSubkeyNames(path, operation, asNode);
        }
        catch (RegistryOperationException error) when (error.Win32Error == ErrorAccessDenied)
        {
            return null;
        }
    }

    /// <summary>
    /// Appends an enumerated subkey name to <paramref name="parent"/>. A name the path cannot hold, such as one with a
    /// NUL, is recorded as error 123 against the parent, and the walk goes on with the siblings. Returns null then.
    /// </summary>
    private static RegistryPath? TryAppendChild(
        RegistryPath parent,
        string name,
        string operation,
        List<RegistryOperationException> failures)
    {
        try
        {
            return parent.AppendEnumeratedName(name);
        }
        catch (ArgumentException)
        {
            failures.Add(new RegistryOperationException(
                operation,
                parent,
                ErrorInvalidName,
                "A subkey name that the registry path cannot hold was not walked."));
            return null;
        }
    }

    /// <summary>
    /// Lists the names of the subkeys of <paramref name="path"/>. The names are listed before the walk
    /// descends, so a child that is changed does not alter the list. The walks pass <paramref name="asNode"/> for every
    /// key below the named one, so a symbolic link is a key without subkeys and is not followed.
    /// </summary>
    private IReadOnlyList<string> ListSubkeyNames(RegistryPath path, string operation, bool asNode = false)
    {
        var names = new List<string>();
        using SafeRegistryKeyHandle handle = OpenKey(path, REG_SAM_FLAGS.KEY_READ, operation, path, asNode);
        for (uint index = 0; ; index += 1)
        {
            WIN32_ERROR error = NativeLinkGuard.TryEnumerateSubKey(handle, index, out string? name);
            if (error == WIN32_ERROR.ERROR_NO_MORE_ITEMS)
            {
                break;
            }

            ThrowIfFailed(error, operation, path);
            names.Add(name!);
        }

        return names;
    }

    /// <summary>
    /// Replaces the requested parts of one child's descriptor with the system-computed inherited version,
    /// and returns the child's descriptor as it reads back afterwards.
    /// </summary>
    private byte[] ReplaceWithInheritedEntries(
        RegistryPath child,
        byte[] parentEffective,
        RegistrySecurityInformation childInformation)
    {
        const string Operation = nameof(RegistryWriteOperation.SetKeySecurity);

        bool replaceDacl = (childInformation & RegistrySecurityInformation.Dacl) != 0;
        bool copyOwner = (childInformation & RegistrySecurityInformation.Owner) != 0;
        bool copyGroup = (childInformation & RegistrySecurityInformation.Group) != 0;

        REG_SAM_FLAGS access = (REG_SAM_FLAGS)ReadControlStandardRight;
        if (replaceDacl)
        {
            access |= (REG_SAM_FLAGS)WriteDacStandardRight;
        }

        if (copyOwner || copyGroup)
        {
            access |= (REG_SAM_FLAGS)WriteOwnerStandardRight;
        }

        // A child inherits only the requested parts, and the DACL is always unprotected so it can inherit.
        RegistrySecurityInformation setInformation = childInformation & (RegistrySecurityInformation.Dacl
            | RegistrySecurityInformation.Owner
            | RegistrySecurityInformation.Group);
        if (replaceDacl)
        {
            setInformation |= RegistrySecurityInformation.UnprotectedDacl;
        }

        using SafeRegistryKeyHandle handle = OpenKey(child, access, Operation, child, asNode: true);

        byte[] current = ReadSecurityDescriptor(
            handle,
            (RegistrySecurityInformation)OwnerAndGroupAndDacl,
            Operation,
            child);

        byte[] computed;
        try
        {
            computed = RegistrySecurityInheritance.ComputeChildDescriptor(
                parentEffective,
                current,
                replaceDacl,
                copyOwner,
                copyGroup);
        }
        catch (ArgumentException ex)
        {
            throw new RegistryOperationException(Operation, child, ErrorInvalidSecurityDescriptor, ex.Message);
        }

        WriteSecurityDescriptor(handle, setInformation, computed, Operation, child);

        return ReadSecurityDescriptor(
            handle,
            (RegistrySecurityInformation)OwnerAndGroupAndDacl,
            Operation,
            child);
    }

    /// <summary>
    /// Reads the requested parts of a key's descriptor. The result is self-relative and validated, so a
    /// descriptor that does not parse is reported as an error and never passed on.
    /// </summary>
    private static unsafe byte[] ReadSecurityDescriptor(
        SafeRegistryKeyHandle handle,
        RegistrySecurityInformation information,
        string operation,
        RegistryPath path)
    {
        var requested = (OBJECT_SECURITY_INFORMATION)(uint)information;
        return ReadSecurityDescriptor(
            (byte[]? buffer, ref uint size) =>
            {
                if (buffer is null)
                {
                    return PInvoke.RegGetKeySecurity(handle, requested, default, ref size);
                }

                fixed (byte* pointer = buffer)
                {
                    return PInvoke.RegGetKeySecurity(handle, requested, new PSECURITY_DESCRIPTOR(pointer), ref size);
                }
            },
            operation,
            path);
    }

    /// <summary>
    /// The native read of one descriptor. A null buffer asks for the size; otherwise the call fills the buffer and
    /// sets <paramref name="size"/> to the length it used.
    /// </summary>
    internal delegate WIN32_ERROR SecurityDescriptorQuery(byte[]? buffer, ref uint size);

    /// <summary>
    /// Runs the size query and then the read, growing the buffer while the registry reports it too small. The
    /// descriptor is validated before it is returned.
    /// </summary>
    internal static byte[] ReadSecurityDescriptor(SecurityDescriptorQuery query, string operation, RegistryPath path)
    {
        uint size = 0;
        WIN32_ERROR error = query(null, ref size);
        if (error != WIN32_ERROR.ERROR_SUCCESS && error != WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER)
        {
            throw new RegistryOperationException(operation, path, (int)error);
        }

        for (int attempt = 0; attempt < 8; attempt += 1)
        {
            if (size == 0)
            {
                break;
            }

            byte[] buffer = new byte[size];
            error = query(buffer, ref size);

            if (error == WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER)
            {
                continue;
            }

            if (error != WIN32_ERROR.ERROR_SUCCESS)
            {
                throw new RegistryOperationException(operation, path, (int)error);
            }

            // The descriptor can shrink between the two calls. The second call reports the size it filled, and only
            // those bytes are the descriptor.
            if (size == 0 || size > buffer.Length)
            {
                throw new RegistryOperationException(operation, path, ErrorInvalidSecurityDescriptor);
            }

            byte[] descriptor = buffer.AsSpan(0, (int)size).ToArray();
            if (!RegistrySecurityDescriptor.TryGetLength(descriptor, out int declaredLength) ||
                declaredLength != descriptor.Length)
            {
                throw new RegistryOperationException(operation, path, ErrorInvalidSecurityDescriptor);
            }

            return descriptor;
        }

        throw new RegistryOperationException(operation, path, ErrorInvalidSecurityDescriptor);
    }

    private static unsafe void WriteSecurityDescriptor(
        SafeRegistryKeyHandle handle,
        RegistrySecurityInformation information,
        byte[] descriptor,
        string operation,
        RegistryPath path)
    {
        var requested = (OBJECT_SECURITY_INFORMATION)(uint)information;
        WIN32_ERROR error;
        fixed (byte* pointer = descriptor)
        {
            error = PInvoke.RegSetKeySecurity(handle, requested, new PSECURITY_DESCRIPTOR(pointer));
        }

        ThrowIfFailed(error, operation, path);
    }

    private static void ValidateSecurityArguments(
        RegistrySecurityInformation information,
        ReadOnlySpan<byte> securityDescriptor)
    {
        if (information == RegistrySecurityInformation.None)
        {
            throw new ArgumentException(
                "At least one security information flag is required.",
                nameof(information));
        }

        // The layout is checked first, so the Win32 validity check never reads past the buffer. Both run
        // before any registry call, for local and remote writes.
        if (!RegistrySecurityDescriptor.HasSelfRelativeLayout(securityDescriptor) ||
            !RegistrySecurityDescriptor.TryGetLength(securityDescriptor, out int declaredLength) ||
            declaredLength != securityDescriptor.Length)
        {
            throw new ArgumentException(
                "The buffer is not a valid self-relative security descriptor with an exact declared length.",
                nameof(securityDescriptor));
        }
    }
}
