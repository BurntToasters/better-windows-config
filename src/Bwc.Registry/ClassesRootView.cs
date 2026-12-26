using System.Security.Principal;
using Windows.Win32.Foundation;
using Windows.Win32.System.Registry;

namespace Bwc.Registry;

/// <summary>
/// HKEY_CLASSES_ROOT is a view of the classes of the user and those of the computer. A key opens in one of the two hives,
/// but its list of subkeys has the names of both. A change that goes from a key to its subkeys, or that reads the parent,
/// therefore runs on the path of the stored key. See docs/failure-modes/permissions.md section 49.
/// </summary>
internal static class ClassesRootView
{
    private static readonly RegistryPath UserClasses = RegistryPath.Parse(@"HKCU\Software\Classes");
    private static readonly RegistryPath MachineClasses = RegistryPath.Parse(@"HKLM\Software\Classes");

    /// <summary>
    /// The path of the stored key that a path of the local HKEY_CLASSES_ROOT opens. A path under any other root is returned
    /// as it is.
    /// </summary>
    internal static RegistryPath StoredPath(RegistryPath path) =>
        path.Root == RegistryRoot.ClassesRoot ? StoredPath(path, UserHive(), Open) : path;

    /// <summary>
    /// The rule for a path under HKEY_CLASSES_ROOT. <paramref name="userHive"/> is the key that the view takes the classes of
    /// the user from. <paramref name="open"/> opens a key and returns the error. Only "not found" sends the path to
    /// the classes of the computer, so a key that the user has and may not open is never taken for the other one.
    /// </summary>
    internal static RegistryPath StoredPath(RegistryPath path, RegistryPath userHive, Func<RegistryPath, WIN32_ERROR> open)
    {
        bool userHasKey = !path.IsRoot &&
            open(MoveTo(userHive, path)) is not (WIN32_ERROR.ERROR_FILE_NOT_FOUND or WIN32_ERROR.ERROR_PATH_NOT_FOUND);
        return MoveTo(userHasKey ? UserClasses : MachineClasses, path);
    }

    /// <summary>
    /// The target of the link HKCU\Software\Classes. The link itself is not asked: the system account has an ordinary key
    /// there, which the view does not show.
    /// </summary>
    private static RegistryPath UserHive()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new InvalidOperationException("The current Windows identity has no user SID.");
        return RegistryPath.Parse($@"HKU\{sid}_Classes");
    }

    private static RegistryPath MoveTo(RegistryPath classes, RegistryPath path) =>
        path.Components.Aggregate(classes, (parent, name) => parent.AppendEnumeratedName(name));

    private static WIN32_ERROR Open(RegistryPath path)
    {
        WIN32_ERROR error = NativeRegistry.TryOpenKey(
            path,
            REG_SAM_FLAGS.KEY_READ,
            rootOverride: null,
            out SafeRegistryKeyHandle? handle);
        handle?.Dispose();
        return error;
    }
}
