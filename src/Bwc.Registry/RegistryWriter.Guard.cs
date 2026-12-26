using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Registry;

namespace Bwc.Registry;

/// <summary>
/// Link checks for policies that set <see cref="IRegistryWritePolicy.RejectsSymbolicLinks"/>. Every
/// key on the path is opened without following links, so a link at any component is seen before
/// the write runs. Probes never create keys. The links that the shipping policy meets are handled in
/// RegistryWriter.Links.cs.
/// </summary>
public sealed partial class RegistryWriter
{
    private const uint RegOptionOpenLink = 0x00000008;
    private const int ErrorBadFormat = 11;
    private const int MaxSubtreeDepth = 512;

    /// <summary>
    /// Opens <paramref name="path"/> from its predefined root, one component at a time. Every
    /// component, including the last, is opened as a link node and refused when it is a link.
    /// A missing component fails with the native not-found error. Ancestors are opened with read
    /// rights; the last component gets the rights the caller asked for plus the query right, so the
    /// link check can run on the same handle the write uses.
    /// </summary>
    private SafeRegistryKeyHandle OpenGuardedKey(
        RegistryPath path,
        REG_SAM_FLAGS access,
        string operation,
        RegistryPath errorPath)
    {
        SafeRegistryKeyHandle? current = null;

        try
        {
            WIN32_ERROR error = TryOpenWalkRoot(path.Root, out current);
            ThrowIfFailed(error, operation, errorPath);

            IReadOnlyList<string> components = path.Components;
            for (int index = 0; index < components.Count; index += 1)
            {
                bool last = index == components.Count - 1;
                REG_SAM_FLAGS childAccess = last
                    ? access | REG_SAM_FLAGS.KEY_QUERY_VALUE
                    : REG_SAM_FLAGS.KEY_READ;

                SafeRegistryKeyHandle parent = current!;
                current = null;

                error = NativeRegistry.TryOpenNode(parent, components[index], childAccess, out SafeRegistryKeyHandle? child);
                parent.Dispose();
                ThrowIfFailed(error, operation, errorPath);

                current = child;
                RefuseIfSymbolicLink(current!, PrefixText(path, index + 1), operation, errorPath);
            }

            SafeRegistryKeyHandle result = current ?? throw new InvalidOperationException("The guarded key walk ended without a handle.");
            current = null;
            return result;
        }
        catch
        {
            current?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Opens the walk's base handle. A local root is opened for real, as before. A remote root hands out its own
    /// pin, which the walk closes like any other handle. Pinning throws before any native call for a root the
    /// remote connection does not serve.
    /// </summary>
    private WIN32_ERROR TryOpenWalkRoot(RegistryRoot root, out SafeRegistryKeyHandle? handle)
    {
        if (!_roots.IsRemote)
        {
            return NativeLinkGuard.TryOpenRoot(root, out handle);
        }

        handle = _roots.Pin(root);
        return WIN32_ERROR.ERROR_SUCCESS;
    }

    /// <summary>Opens and closes <paramref name="path"/> through the guard so a link or a missing key fails first.</summary>
    private void EnsureKeyIsReachable(RegistryPath path, string operation)
    {
        OpenKey(path, REG_SAM_FLAGS.KEY_READ, operation, path).Dispose();
    }

    /// <summary>
    /// Refuses when <paramref name="name"/> under <paramref name="parent"/> is a link, and when
    /// <paramref name="recursive"/> is true refuses when any key below it is a link. A missing child
    /// returns without error so the native call reports not-found.
    /// </summary>
    private void EnsureChildIsNotLink(
        SafeRegistryKeyHandle parent,
        string parentText,
        string name,
        bool recursive,
        string operation,
        RegistryPath errorPath)
    {
        string childText = parentText + @"\" + name;

        WIN32_ERROR error = NativeRegistry.TryOpenNode(parent, name, REG_SAM_FLAGS.KEY_READ, out SafeRegistryKeyHandle? child);
        if (error is WIN32_ERROR.ERROR_FILE_NOT_FOUND or WIN32_ERROR.ERROR_PATH_NOT_FOUND)
        {
            return;
        }

        ThrowIfFailed(error, operation, errorPath);

        using SafeRegistryKeyHandle handle = child!;
        RefuseIfSymbolicLink(handle, childText, operation, errorPath);

        if (recursive)
        {
            EnsureSubtreeHasNoSymbolicLinks(handle, childText, operation, errorPath, depth: 0);
        }
    }

    private void EnsureSubtreeHasNoSymbolicLinks(RegistryPath path, string operation)
    {
        using SafeRegistryKeyHandle root = OpenKey(path, REG_SAM_FLAGS.KEY_READ, operation, path);
        EnsureSubtreeHasNoSymbolicLinks(root, path.ToAbbreviatedString(), operation, path, depth: 0);
    }

    /// <summary>
    /// Opens every key below <paramref name="node"/> without following links and refuses when any of
    /// them is a link. A recursive native delete or copy could otherwise enter a link target.
    /// </summary>
    private void EnsureSubtreeHasNoSymbolicLinks(
        SafeRegistryKeyHandle node,
        string nodeText,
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
                $"The write policy refuses to inspect '{nodeText}' because it is nested {MaxSubtreeDepth} levels deep.");
        }

        for (uint index = 0; ; index += 1)
        {
            WIN32_ERROR error = NativeLinkGuard.TryEnumerateSubKey(node, index, out string? name);
            if (error == WIN32_ERROR.ERROR_NO_MORE_ITEMS)
            {
                return;
            }

            ThrowIfFailed(error, operation, errorPath);

            string childText = nodeText + @"\" + name;
            error = NativeRegistry.TryOpenNode(node, name!, REG_SAM_FLAGS.KEY_READ, out SafeRegistryKeyHandle? child);
            if (error == WIN32_ERROR.ERROR_FILE_NOT_FOUND)
            {
                // The name holds a NUL. No Win32 call can open the key, so none can follow it.
                continue;
            }

            ThrowIfFailed(error, operation, errorPath);

            using SafeRegistryKeyHandle handle = child!;
            RefuseIfSymbolicLink(handle, childText, operation, errorPath);
            EnsureSubtreeHasNoSymbolicLinks(handle, childText, operation, errorPath, depth + 1);
        }
    }

    private static void RefuseIfSymbolicLink(
        SafeHandle key,
        string keyText,
        string operation,
        RegistryPath errorPath)
    {
        WIN32_ERROR error = NativeLinkGuard.TryQueryIsSymbolicLink(key, out bool isLink);
        if (error != WIN32_ERROR.ERROR_SUCCESS)
        {
            throw new RegistryOperationException(
                operation,
                errorPath,
                (int)error,
                $"The write policy could not check '{keyText}' for a symbolic link, so the write is refused.");
        }

        if (isLink)
        {
            throw new RegistryOperationException(
                operation,
                errorPath,
                ErrorAccessDenied,
                $"The write policy refuses writes through a symbolic link at '{keyText}'.");
        }
    }

    /// <summary>
    /// Refuses a hive file that the restore would load with a symbolic link key, and a file the
    /// scanner cannot verify. Runs before the native restore, so the target key is not touched. For a
    /// clean file the returned object keeps the file open with a sharing mode that refuses writers, so
    /// the caller must dispose it only after the native call returns. Otherwise the file could change
    /// between the scan and the load.
    /// </summary>
    private static HeldHiveScan HoldVerifiedHiveFile(string fullPath, string operation, RegistryPath errorPath)
    {
        HeldHiveScan held = HiveFileLinkScanner.OpenAndScan(fullPath);
        HiveScanResult result = held.Result;

        switch (result.Outcome)
        {
            case HiveScanOutcome.Clean:
                return held;

            case HiveScanOutcome.Linked:
                held.Dispose();
                throw new RegistryOperationException(
                    operation,
                    errorPath,
                    ErrorAccessDenied,
                    $"The write policy refuses hive file '{fullPath}' because its key '{result.KeyPath}' is a symbolic link.");

            default:
                held.Dispose();
                throw new RegistryOperationException(
                    operation,
                    errorPath,
                    ErrorBadFormat,
                    $"The sandbox cannot verify that hive file '{fullPath}' contains no symbolic links: {result.Reason}.");
        }
    }

    private static string PrefixText(RegistryPath path, int componentCount)
    {
        RegistryPath prefix = path;
        while (prefix.Components.Count > componentCount)
        {
            prefix = prefix.Parent!;
        }

        return prefix.ToAbbreviatedString();
    }
}
