using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Registry;

namespace Bwc.Registry;

/// <summary>
/// Opens keys and always selects the 64-bit registry view. Mutating calls live only in
/// <see cref="RegistryWriter"/>.
/// </summary>
internal static class NativeRegistry
{
    private const uint RegOptionOpenLink = 0x00000008;

    /// <summary>
    /// Opens <paramref name="path"/> under <paramref name="rootOverride"/>, or under the predefined root when that is
    /// null. With <paramref name="asNode"/>, a symbolic link at the last component is opened itself and not followed.
    /// Links above it are followed in both cases.
    /// </summary>
    internal static WIN32_ERROR TryOpenKey(
        RegistryPath path,
        REG_SAM_FLAGS access,
        SafeRegistryKeyHandle? rootOverride,
        out SafeRegistryKeyHandle? handle,
        bool asNode = false)
    {
        uint options = asNode ? RegOptionOpenLink : 0;
        if (rootOverride is null)
        {
            return TryOpenLocalKey(path, options, access, out handle);
        }

        if (path.Root is not RegistryRoot.LocalMachine and not RegistryRoot.Users)
        {
            handle = null;
            return WIN32_ERROR.ERROR_INVALID_PARAMETER;
        }

        if (path.IsRoot)
        {
            // The caller's pin on the root may be released after this call, so the returned handle takes
            // its own reference.
            handle = SafeRegistryKeyHandle.Pin(rootOverride);
            return WIN32_ERROR.ERROR_SUCCESS;
        }

        return OpenKeyUnder(
            (HKEY)rootOverride.DangerousGetHandle(),
            string.Join('\\', path.Components),
            options,
            access,
            out handle);
    }

    /// <summary>
    /// Opens the subkey <paramref name="name"/> of <paramref name="parent"/> as the key that is stored there, so a
    /// symbolic link is opened itself and not followed. A missing key is an error and is never created.
    /// </summary>
    internal static WIN32_ERROR TryOpenNode(
        SafeRegistryKeyHandle parent,
        string name,
        REG_SAM_FLAGS access,
        out SafeRegistryKeyHandle? handle) =>
        OpenKeyUnder((HKEY)parent.DangerousGetHandle(), name, RegOptionOpenLink, access, out handle);

    private static WIN32_ERROR TryOpenLocalKey(
        RegistryPath path,
        uint options,
        REG_SAM_FLAGS access,
        out SafeRegistryKeyHandle? handle)
    {
        if (path.IsRoot)
        {
            handle = SafeRegistryKeyHandle.FromPredefined(path.Root);
            return WIN32_ERROR.ERROR_SUCCESS;
        }

        return OpenKeyUnder(
            (HKEY)path.Root.ToHkey(),
            string.Join('\\', path.Components),
            options,
            access,
            out handle);
    }

    private static unsafe WIN32_ERROR OpenKeyUnder(
        HKEY root,
        string relativePath,
        uint options,
        REG_SAM_FLAGS access,
        out SafeRegistryKeyHandle? handle)
    {
        HKEY opened;

        fixed (char* relativePathPointer = relativePath)
        {
            WIN32_ERROR error = PInvoke.RegOpenKeyEx(
                root,
                relativePathPointer,
                options,
                access | REG_SAM_FLAGS.KEY_WOW64_64KEY,
                &opened);

            if (error != WIN32_ERROR.ERROR_SUCCESS)
            {
                handle = null;
                return error;
            }
        }

        handle = SafeRegistryKeyHandle.FromOwned((nint)opened.Value);
        return WIN32_ERROR.ERROR_SUCCESS;
    }
}
