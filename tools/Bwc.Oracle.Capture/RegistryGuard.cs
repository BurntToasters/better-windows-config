using System.ComponentModel;
using System.Security.AccessControl;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Bwc.Oracle.Capture;

// The key below HKCU that holds the settings of classic regedit, or the throwaway key that stands in for it in the self test.
internal sealed class AppletKey
{
    private AppletKey(string subPath) => SubPath = subPath;

    internal static AppletKey Regedit { get; } = new(RegistryGuard.AppletSubPath);

    internal string SubPath { get; }

    // A key of its own under the root of the E2E tests. Their sweep of old run keys also removes one that a killed self test left.
    internal static AppletKey ForSelftest() =>
        new($@"Software\BWC-E2E\{DateTime.UtcNow:yyyyMMdd'T'HHmmss'Z'}-{Guid.NewGuid().ToString("N")[..8]}\applet");

    internal string FullPath(string relative) =>
        relative.Length == 0 ? $@"HKEY_CURRENT_USER\{SubPath}" : $@"HKEY_CURRENT_USER\{SubPath}\{relative}";

    internal string SubPathOf(string relative) => relative.Length == 0 ? SubPath : SubPath + @"\" + relative;
}

// The ONLY class in this tool that writes to the registry. Every write asserts that
// its full path sits under one of the two permitted roots, or is the key of the self test, before touching anything.
internal static class RegistryGuard
{
    private static readonly Regex SelftestKey =
        new(@"^HKEY_CURRENT_USER\\Software\\BWC-E2E\\\d{8}T\d{6}Z-[0-9a-f]{8}\\applet(?:\\|$)", RegexOptions.CultureInvariant);

    internal const string OracleRoot = @"HKEY_CURRENT_USER\Software\BWC-Oracle";
    internal const string AppletRoot = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Applets\Regedit";

    private const string OracleSubPath = @"Software\BWC-Oracle";
    internal const string AppletSubPath = @"Software\Microsoft\Windows\CurrentVersion\Applets\Regedit";

    internal static void AssertAllowed(string fullPath)
    {
        if (!IsUnder(fullPath, OracleRoot) && !IsUnder(fullPath, AppletRoot) && !SelftestKey.IsMatch(fullPath))
        {
            throw new InvalidOperationException($"Registry write refused, path outside allowed roots: '{fullPath}'.");
        }
    }

    private static bool IsUnder(string path, string root)
    {
        if (path.Equals(root, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return path.StartsWith(root + @"\", StringComparison.OrdinalIgnoreCase);
    }

    internal static void DeleteOracleTree()
    {
        AssertAllowed(OracleRoot);
        Registry.CurrentUser.DeleteSubKeyTree(OracleSubPath, throwOnMissingSubKey: false);
    }

    // Creates (or opens for writing) a key under the Oracle root. relative is e.g. "Seed\\Nested".
    internal static RegistryKey CreateOracleKey(string relative)
    {
        string full = relative.Length == 0 ? OracleRoot : OracleRoot + @"\" + relative;
        AssertAllowed(full);
        string sub = relative.Length == 0 ? OracleSubPath : OracleSubPath + @"\" + relative;
        RegistryKey? key = SessionGate.Change(() => Registry.CurrentUser.CreateSubKey(sub, writable: true));
        return key ?? throw new IOException($"CreateSubKey returned null for '{full}'.");
    }

    // Writes one value with an exact REG_* type and exact bytes via RegSetValueExW.
    // valueName "" addresses the default value.
    internal static void SetRawValue(RegistryKey key, string keyFullPath, string valueName, uint type, byte[] data)
    {
        AssertAllowed(keyFullPath);
        int rc = RegistryNative.RegSetValueExW(key.Handle, valueName, 0, type, data, (uint)data.Length);
        if (rc != RegistryNative.ErrorSuccess)
        {
            throw new Win32Exception(rc, $"RegSetValueExW failed for '{keyFullPath}\\{valueName}' type {type}.");
        }
    }

    // Writes the DACL of one key under the Oracle root. The key is opened for WRITE_DAC only, for this call.
    internal static void SetOracleKeySecurity(string relative, RegistrySecurity security)
    {
        AssertAllowed(OracleRoot + @"\" + relative);
        // SetAccessControl needs a writable handle (EnsureWriteable) and WRITE_DAC. The rights argument limits the mask.
        using RegistryKey key = Registry.CurrentUser.OpenSubKey(
                OracleSubPath + @"\" + relative,
                RegistryKeyPermissionCheck.ReadWriteSubTree,
                RegistryRights.ChangePermissions)
            ?? throw new IOException($"Could not open '{OracleRoot}\\{relative}' for WRITE_DAC.");
        key.SetAccessControl(security);
    }

    // Same as SetRawValue but stores the bytes exactly (no NUL fix-up). Used only for the seeded no-NUL REG_SZ.
    internal static void SetExactValue(RegistryKey key, string keyFullPath, string valueName, uint type, byte[] data)
    {
        AssertAllowed(keyFullPath);
        RegistryNative.SetExact(key.Handle, valueName, type, data);
    }

    // Opens (creating if needed) a key under the applet key, for the snapshot restore only.
    // relative is "" for the applet key itself or a subkey path such as "Favorites".
    internal static RegistryKey OpenOrCreateAppletKey(AppletKey applet, string relative)
    {
        string full = applet.FullPath(relative);
        AssertAllowed(full);
        return SessionGate.Change(() => Registry.CurrentUser.CreateSubKey(applet.SubPathOf(relative), writable: true))
            ?? throw new IOException($"Could not open '{full}' for writing.");
    }

    internal static void SetAppletValue(string relative, string valueName, uint type, byte[] data) =>
        SetAppletValue(AppletKey.Regedit, relative, valueName, type, data);

    internal static void SetAppletValue(AppletKey applet, string relative, string valueName, uint type, byte[] data) =>
        SessionGate.Change(() =>
        {
            using RegistryKey key = OpenOrCreateAppletKey(applet, relative);
            RegistryNative.SetExact(key.Handle, valueName, type, data);
        });

    internal static void DeleteAppletValue(AppletKey applet, string relative, string valueName)
    {
        AssertAllowed(applet.FullPath(relative));
        SessionGate.Change(() =>
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(applet.SubPathOf(relative), writable: true);
            key?.DeleteValue(valueName, throwOnMissingValue: false);
        });
    }

    // Removes one subkey of the applet key with everything under it. relative must name a subkey, never the applet key.
    internal static void DeleteAppletSubtree(AppletKey applet, string relative)
    {
        if (relative.Length == 0)
        {
            throw new InvalidOperationException("Refusing to delete the whole Regedit applet key.");
        }

        AssertAllowed(applet.FullPath(relative));
        SessionGate.Change(() => Registry.CurrentUser.DeleteSubKeyTree(applet.SubPathOf(relative), throwOnMissingSubKey: false));
    }

    // Removes the applet key itself. Only used when the snapshot found it absent before the run.
    internal static void DeleteAppletKeyTree(AppletKey applet)
    {
        AssertAllowed(applet.FullPath(string.Empty));
        SessionGate.Change(() => Registry.CurrentUser.DeleteSubKeyTree(applet.SubPath, throwOnMissingSubKey: false));
    }

    // Removes the run key of a self test with the applet key in it.
    internal static void DeleteSelftestKey(AppletKey applet)
    {
        if (!SelftestKey.IsMatch(applet.FullPath(string.Empty)))
        {
            throw new InvalidOperationException($"'{applet.SubPath}' is not a key of the self test.");
        }

        Registry.CurrentUser.DeleteSubKeyTree(Path.GetDirectoryName(applet.SubPath)!, throwOnMissingSubKey: false);
    }
}
