using System.Security.AccessControl;
using System.Security.Principal;
using Bwc.Registry.Privileges;
using Windows.Win32.System.Registry;

namespace Bwc.Registry;

/// <summary>
/// The write behind the permission editor: the key itself, and then the subkeys that inherit from it. See
/// docs/failure-modes/permissions.md sections 46, 47 and 49.
/// </summary>
public sealed partial class RegistryWriter
{
    /// <summary>
    /// Applies a change from the permission editor to <paramref name="path"/> and brings its subkeys in line. Every
    /// subkey that is not protected gets its inherited permission and audit entries computed again. Its own entries
    /// stay, unless <paramref name="options"/> asks to replace them. When the user takes the ownership, the owner is
    /// written first, because it can be what allows the rest. Any other owner is written last. A path under
    /// HKEY_CLASSES_ROOT stands for the stored key that it opens, and progress and failures name that one.
    /// </summary>
    /// <remarks>
    /// The call can take long for a large branch, so it belongs on a worker thread. <paramref name="progress"/> is
    /// reported after each write, and <paramref name="cancellationToken"/> is checked before each subkey. A failure on
    /// <paramref name="path"/> itself throws <see cref="RegistryOperationException"/>. A subkey that refuses the change
    /// does not stop the call: it is listed in the <see cref="RegistrySecurityWalkException"/> that ends it. Keys that
    /// changed stay changed.
    /// </remarks>
    public void ApplyKeySecurity(
        RegistryPath path,
        RegistrySecurityInformation information,
        ReadOnlySpan<byte> securityDescriptor,
        RegistrySecurityApplyOptions options = RegistrySecurityApplyOptions.None,
        IProgress<KeySecurityProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        cancellationToken.ThrowIfCancellationRequested();

        const string Operation = nameof(RegistryWriteOperation.SetKeySecurity);
        path = StoredPath(path);
        Authorize(path, RegistryWriteOperation.SetKeySecurity);

        bool replace = (options & RegistrySecurityApplyOptions.ReplaceSubkeyPermissions) != 0;
        if (replace)
        {
            information |= RegistrySecurityInformation.Dacl;
        }

        ValidateSecurityArguments(information, securityDescriptor);

        byte[] descriptor = securityDescriptor.ToArray();
        bool changesOwner = (information & RegistrySecurityInformation.Owner) != 0;
        bool ownerWalk = changesOwner && (options & RegistrySecurityApplyOptions.ReplaceSubkeyOwner) != 0;
        RegistrySecurityInformation permissions = information & ~RegistrySecurityInformation.Owner;

        if (_policy.RejectsSymbolicLinks && (replace || ownerWalk))
        {
            EnsureSubtreeHasNoSymbolicLinks(path, Operation);
        }

        var walk = new SecurityWalk(progress, cancellationToken);
        if (changesOwner && IsInCurrentToken(new RawSecurityDescriptor(descriptor, 0).Owner))
        {
            SetKeySecurity(path, RegistrySecurityInformation.Owner, descriptor);
            walk.Report(path);
            walk.OwnerFirst = ownerWalk ? descriptor : null;
            ApplyPermissions(path, permissions, descriptor, replace, walk);
        }
        else if (ownerWalk)
        {
            // Another owner can end the user's right to write the permissions.
            ApplyPermissions(path, permissions, descriptor, replace, walk);
            WriteOwnerTree(path, descriptor, walk);
        }
        else
        {
            ApplyPermissions(path, information, descriptor, replace, walk);
        }

        walk.ThrowIfAnyFailed();
    }

    private void ApplyPermissions(
        RegistryPath path,
        RegistrySecurityInformation information,
        byte[] descriptor,
        bool replace,
        SecurityWalk walk)
    {
        const string Operation = nameof(RegistryWriteOperation.SetKeySecurity);

        // The lists whose entries the subkeys inherit and keep next to their own ones.
        RegistrySecurityInformation lists = information
            & (RegistrySecurityInformation.Dacl | RegistrySecurityInformation.Sacl);
        if (replace)
        {
            lists &= ~RegistrySecurityInformation.Dacl;
        }

        // The privileges that the token holds are on for the whole walk and put back after.
        using OptionalPrivilegeScope privileges = OptionalPrivilegeScope.Enable(SecurityPrivilegesFor(
            walk.OwnerFirst is null ? lists : lists | RegistrySecurityInformation.Owner));

        // Both are read before the write: the old entries tell which entries of a subkey are inherited, and the new
        // ones may take the right to list the subkeys away.
        byte[]? before = lists == RegistrySecurityInformation.None ? null : TryReadLists(path, lists);
        IReadOnlyList<string>? names = TryListSubkeyNames(path, Operation);

        if (information != RegistrySecurityInformation.None)
        {
            byte[] after = WriteKeySecurity(path, information, descriptor);
            walk.Report(path);

            if (replace)
            {
                try
                {
                    ReplaceSubkeyEntries(path, names, RegistrySecurityInformation.Dacl, walk);
                }
                catch (RegistryOperationException error)
                {
                    // The key itself is changed, so this is a report about its subkeys.
                    walk.Failures.Add(error);
                }

                walk.OwnerFirst = null;
            }

            if (new RawSecurityDescriptor(after, 0).DiscretionaryAcl is null)
            {
                // Full access for everyone. It is not a list, so there is nothing that a subkey could inherit.
                lists &= ~RegistrySecurityInformation.Dacl;
            }

            if (lists != RegistrySecurityInformation.None)
            {
                try
                {
                    names ??= ListSubkeyNames(path, Operation);
                }
                catch (RegistryOperationException error)
                {
                    walk.Failures.Add(error);
                    return;
                }

                UpdateSubkeys(path, before, after, names, lists, walk, depth: 0);
                return;
            }
        }

        WriteOwnersBelow(path, names, walk, depth: 0);
    }

    /// <summary>Writes the owner of one subkey before its permissions, when the user takes the branch over.</summary>
    private void WriteOwnerFirst(RegistryPath child, SecurityWalk walk)
    {
        if (walk.OwnerFirst is not null)
        {
            WriteChildOwner(child, walk.OwnerFirst, walk);
        }
    }

    /// <summary>
    /// Continues with the owner alone below a key where the permission walk ends. Does nothing when no owner is written
    /// first.
    /// </summary>
    private void WriteOwnersBelow(RegistryPath path, IReadOnlyList<string>? names, SecurityWalk walk, int depth)
    {
        if (walk.OwnerFirst is null)
        {
            return;
        }

        try
        {
            names ??= ListSubkeyNames(path, nameof(RegistryWriteOperation.SetKeySecurity), asNode: depth > 0);
        }
        catch (RegistryOperationException error)
        {
            walk.Failures.Add(error);
            return;
        }

        OwnerWalk(path, names, walk.OwnerFirst, walk, depth);
    }

    private void UpdateSubkeys(
        RegistryPath path,
        byte[]? before,
        byte[] after,
        IReadOnlyList<string> names,
        RegistrySecurityInformation lists,
        SecurityWalk walk,
        int depth)
    {
        const string Operation = nameof(RegistryWriteOperation.SetKeySecurity);

        EnsureWalkDepth(path, depth, Operation);

        // A subkey that cannot be read missed a change only when the parent passes something else down than before.
        bool parentChanged = before is null || !RegistrySecurityInheritance.PassesDownTheSame(before, after, lists);
        List<RegistryOperationException> unread = parentChanged ? walk.Failures : new List<RegistryOperationException>();

        foreach (string name in names)
        {
            walk.CancellationToken.ThrowIfCancellationRequested();

            if (TryAppendChild(path, name, Operation, unread) is not { } child)
            {
                continue;
            }

            IReadOnlyList<string>? childNames = null;
            byte[] current;
            InheritedEntriesUpdate? update;
            List<RegistryOperationException> failures = unread;
            try
            {
                Authorize(child, RegistryWriteOperation.SetKeySecurity);
                WriteOwnerFirst(child, walk);
                childNames = TryListSubkeyNames(child, Operation, asNode: true);
                current = ReadLists(child, lists, Operation, asNode: true);

                // From here on a refusal is a change that did not happen.
                failures = walk.Failures;
                update = UpdateSubkey(child, current, before, after, lists, Operation);
            }
            catch (RegistryOperationException error)
            {
                // The keys below inherit from this one, which keeps its entries, so they are in line with it.
                failures.Add(error);
                WriteOwnersBelow(child, childNames, walk, depth + 1);
                continue;
            }

            if (update is not null)
            {
                walk.Report(child);
            }

            RegistrySecurityInformation following = lists & RegistrySecurityInheritance.FollowedParts(current);
            if (following == RegistrySecurityInformation.None)
            {
                WriteOwnersBelow(child, childNames, walk, depth + 1);
                continue;
            }

            try
            {
                childNames ??= ListSubkeyNames(child, Operation, asNode: true);
            }
            catch (RegistryOperationException error)
            {
                unread.Add(error);
                continue;
            }

            UpdateSubkeys(child, current, update?.Descriptor ?? current, childNames, following, walk, depth + 1);
        }
    }

    /// <summary>Writes the lists of one subkey that change, and returns null when none does.</summary>
    private InheritedEntriesUpdate? UpdateSubkey(
        RegistryPath child,
        byte[] current,
        byte[]? parentBefore,
        byte[] parentAfter,
        RegistrySecurityInformation lists,
        string operation)
    {
        InheritedEntriesUpdate? update;
        try
        {
            update = RegistrySecurityInheritance.UpdateInheritedEntries(current, parentBefore, parentAfter, lists);
        }
        catch (ArgumentException ex)
        {
            throw new RegistryOperationException(operation, child, ErrorInvalidSecurityDescriptor, ex.Message);
        }

        if (update is not null)
        {
            using SafeRegistryKeyHandle handle = OpenKey(
                child,
                (REG_SAM_FLAGS)SecurityWriteRights(update.Changed),
                operation,
                child,
                asNode: true);
            WriteSecurityDescriptor(handle, update.Changed, update.Descriptor, operation, child);
        }

        return update;
    }

    private byte[]? TryReadLists(RegistryPath path, RegistrySecurityInformation lists)
    {
        try
        {
            return ReadLists(path, lists, nameof(RegistryWriteOperation.SetKeySecurity), asNode: false);
        }
        catch (RegistryOperationException)
        {
            // The write needs other rights than the read, so it can still succeed.
            return null;
        }
    }

    /// <summary>Reads the owner, the group and <paramref name="lists"/> of one key.</summary>
    private byte[] ReadLists(RegistryPath path, RegistrySecurityInformation lists, string operation, bool asNode)
    {
        uint access = ReadControlStandardRight;
        if ((lists & RegistrySecurityInformation.Sacl) != 0)
        {
            access |= AccessSystemSecurityRight;
        }

        using SafeRegistryKeyHandle handle = OpenKey(path, (REG_SAM_FLAGS)access, operation, path, asNode);
        return ReadSecurityDescriptor(
            handle,
            RegistrySecurityInformation.Owner | RegistrySecurityInformation.Group | lists,
            operation,
            path);
    }

    /// <summary>True for the user of this process and for its enabled groups.</summary>
    private static bool IsInCurrentToken(SecurityIdentifier? sid)
    {
        if (sid is null)
        {
            return false;
        }

        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return sid == identity.User || new WindowsPrincipal(identity).IsInRole(sid);
    }

    private static void EnsureWalkDepth(RegistryPath path, int depth, string operation)
    {
        if (depth >= MaxSubtreeDepth)
        {
            throw new RegistryOperationException(
                operation,
                path,
                ErrorAccessDenied,
                $"The security walk stops at '{path.ToAbbreviatedString()}' because it is nested {MaxSubtreeDepth} levels deep.");
        }
    }

    /// <summary>The state that all parts of one security change share: the count, the failures, and the cancellation.</summary>
    private sealed class SecurityWalk(IProgress<KeySecurityProgress>? progress, CancellationToken cancellationToken)
    {
        private int _changed;

        public CancellationToken CancellationToken { get; } = cancellationToken;

        public List<RegistryOperationException> Failures { get; } = new();

        /// <summary>
        /// The descriptor with the owner that each subkey gets before its permissions. Null when the owner is written by
        /// a walk of its own, or not at all.
        /// </summary>
        public byte[]? OwnerFirst { get; set; }

        public void Report(RegistryPath path)
        {
            _changed += 1;
            progress?.Report(new KeySecurityProgress(path, _changed));
        }

        /// <summary>Throws the failures, one for each key: two walks over a key that refuses both fail for one reason.</summary>
        public void ThrowIfAnyFailed()
        {
            if (Failures.Count > 0)
            {
                throw new RegistrySecurityWalkException(Failures.DistinctBy(failure => failure.Path).ToArray());
            }
        }
    }
}
