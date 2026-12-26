using System.Runtime.InteropServices;
using Windows.Win32.Foundation;
using Windows.Win32.System.Registry;

namespace Bwc.Registry;

/// <summary>
/// Symbolic link keys under a policy that follows links. RegDeleteTree, RegDeleteKeyEx and RegRenameKey act on the
/// target of a link, which is a key the caller did not name, so a delete removes link nodes here and a rename of a
/// link is refused. See docs/failure-modes/registry-writer.md section L.
/// </summary>
public sealed partial class RegistryWriter
{
    /// <summary>
    /// Removes <paramref name="path"/> itself when it is a link, and returns true then. With
    /// <paramref name="recursive"/>, also removes every link below an ordinary key, so the native delete that follows
    /// meets none. The whole branch is read first: a key that cannot be read could be a link, so it fails the call
    /// before anything is removed. A missing key returns false and is left to the native call to report.
    /// </summary>
    private bool DeleteLinkNodes(SafeRegistryKeyHandle parent, RegistryPath path, bool recursive, string operation)
    {
        string leaf = path.Components[^1];
        WIN32_ERROR error = NativeRegistry.TryOpenNode(
            parent,
            leaf,
            recursive ? REG_SAM_FLAGS.KEY_READ : REG_SAM_FLAGS.KEY_QUERY_VALUE,
            out SafeRegistryKeyHandle? node);
        if (error is WIN32_ERROR.ERROR_FILE_NOT_FOUND or WIN32_ERROR.ERROR_PATH_NOT_FOUND)
        {
            return false;
        }

        ThrowIfFailed(error, operation, path);

        var links = new List<SafeRegistryKeyHandle>();
        try
        {
            using SafeRegistryKeyHandle handle = node!;
            bool isLink = IsLink(handle, operation, path);
            if (isLink)
            {
                links.Add(OpenLinkForDelete(parent, leaf, operation, path));
            }
            else if (recursive)
            {
                CollectLinksBelow(handle, links, operation, path, depth: 0);
            }

            foreach (SafeRegistryKeyHandle link in links)
            {
                ThrowIfFailed(DeleteNode(link), operation, path);
            }

            return isLink;
        }
        finally
        {
            links.ForEach(link => link.Dispose());
        }
    }

    private void CollectLinksBelow(
        SafeRegistryKeyHandle node,
        List<SafeRegistryKeyHandle> links,
        string operation,
        RegistryPath errorPath,
        int depth)
    {
        if (depth >= MaxSubtreeDepth)
        {
            throw new RegistryOperationException(
                operation,
                errorPath,
                ErrorAccessDenied,
                $"The branch is nested more than {MaxSubtreeDepth} levels deep.");
        }

        for (uint index = 0; ; index += 1)
        {
            WIN32_ERROR error = NativeLinkGuard.TryEnumerateSubKey(node, index, out string? name);
            if (error == WIN32_ERROR.ERROR_NO_MORE_ITEMS)
            {
                return;
            }

            ThrowIfFailed(error, operation, errorPath);
            error = NativeRegistry.TryOpenNode(node, name!, REG_SAM_FLAGS.KEY_READ, out SafeRegistryKeyHandle? child);
            if (error == WIN32_ERROR.ERROR_FILE_NOT_FOUND)
            {
                // The name holds a NUL. The native calls cannot open the key either, and report it.
                continue;
            }

            ThrowIfFailed(error, operation, errorPath);

            using SafeRegistryKeyHandle handle = child!;
            if (IsLink(handle, operation, errorPath))
            {
                links.Add(OpenLinkForDelete(node, name!, operation, errorPath));
            }
            else
            {
                CollectLinksBelow(handle, links, operation, errorPath, depth + 1);
            }
        }
    }

    /// <summary>
    /// Refuses when <paramref name="path"/> is a link. A key that cannot be checked fails with the native error.
    /// </summary>
    private void RefuseIfLinkNode(RegistryPath path, string operation)
    {
        WIN32_ERROR error = TryOpenKey(path, REG_SAM_FLAGS.KEY_QUERY_VALUE, out SafeRegistryKeyHandle? node, asNode: true);
        ThrowIfFailed(error, operation, path);

        using SafeRegistryKeyHandle handle = node!;
        if (IsLink(handle, operation, path))
        {
            throw LinkRefusal(operation, path, "The key is a symbolic link to another key.");
        }
    }

    /// <summary>Refuses when a key below <paramref name="path"/> is a link, because a copy would follow it.</summary>
    private void RefuseIfLinkBelow(RegistryPath path, string operation)
    {
        using SafeRegistryKeyHandle node = OpenKey(path, REG_SAM_FLAGS.KEY_READ, operation, path);
        var links = new List<SafeRegistryKeyHandle>();
        try
        {
            CollectLinksBelow(node, links, operation, path, depth: 0);
        }
        finally
        {
            links.ForEach(link => link.Dispose());
        }

        if (links.Count > 0)
        {
            throw LinkRefusal(operation, path, "A key below it is a symbolic link to another key.");
        }
    }

    /// <summary>
    /// Opens a link node with the right to delete it. NtDeleteKey works on a local handle only, and no call of the
    /// remote registry removes a link node, so a remote link is refused.
    /// </summary>
    private SafeRegistryKeyHandle OpenLinkForDelete(
        SafeRegistryKeyHandle parent,
        string name,
        string operation,
        RegistryPath errorPath)
    {
        if (_roots.IsRemote)
        {
            throw LinkRefusal(operation, errorPath, $"'{name}' is a symbolic link to another key on a remote computer.");
        }

        ThrowIfFailed(
            NativeRegistry.TryOpenNode(
                parent,
                name,
                (REG_SAM_FLAGS)DeleteStandardRight,
                out SafeRegistryKeyHandle? link),
            operation,
            errorPath);
        return link!;
    }

    private static bool IsLink(SafeRegistryKeyHandle node, string operation, RegistryPath errorPath)
    {
        ThrowIfFailed(NativeLinkGuard.TryQueryIsSymbolicLink(node, out bool isLink), operation, errorPath);
        return isLink;
    }

    private static RegistryOperationException LinkRefusal(string operation, RegistryPath path, string detail) =>
        new(operation, path, ErrorNotSupported, detail) { IsSymbolicLinkRefusal = true };

    private static WIN32_ERROR DeleteNode(SafeRegistryKeyHandle node)
    {
        int status = NtDeleteKey(node);
        return status >= 0 ? WIN32_ERROR.ERROR_SUCCESS : (WIN32_ERROR)RtlNtStatusToDosError(status);
    }

    [LibraryImport("ntdll.dll")]
    private static partial int NtDeleteKey(SafeRegistryKeyHandle keyHandle);

    [LibraryImport("ntdll.dll")]
    private static partial uint RtlNtStatusToDosError(int status);
}
