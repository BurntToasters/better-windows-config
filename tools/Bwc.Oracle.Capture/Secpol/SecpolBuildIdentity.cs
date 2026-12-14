// Build identity failure cases considered before implementation:
// - A change in Windows or in this oracle can explain a console break, so an artifact without both builds cannot be compared with an older one.
// - The FileVersion string can be stale or localized; the numeric VERSIONINFO parts are the version, and a file without a version resource says so.
// - A console module can be missing on a stripped image or replaced during an update; a missing or unreadable file is its own entry and never hides the others.
// - A file under replacement can be locked for writing; hash it with shared read access and keep a failure as that file's entry only.
// - The 32-bit redirected System32 would describe other binaries than the 64-bit console loads; use the native system directory of this process.
// - A path under the user profile would leak the account name; entries carry the environment form of the directory and the bare file name.
// - An assembly bundled into a single file has no location on disk; record that it is unavailable with the reason instead of failing the run.
// - GetFileVersionInfo (and so FileVersionInfo) rewrites the 10.0 of system files to 6.2 for a program without a Windows 10 supportedOS manifest; the version is read from the file's own RT_VERSION resource (VS_FIXEDFILEINFO) loaded as data, so no code of the file runs and no manifest is needed.
// - A file without a version resource, with a malformed one, or that cannot be loaded as data has a null version with its reason; it never fails the run, and the module is always freed.
// - A shimmed version must be detectable: the real Windows major version comes from RtlGetVersion, which is not shimmed.
// - Hashing must not run after the console is already failing; callers record the identity before their first read of the console.
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Bwc.Oracle.Capture.Gpedit.Session;

namespace Bwc.Oracle.Capture.Secpol;

internal static class SecpolBuildIdentity
{
    internal static readonly string[] ConsoleFiles = ["mmc.exe", "mmcndmgr.dll", "mmcbase.dll", "wsecedit.dll", "UIAutomationCore.dll"];

    internal static string ConsoleImageName => ConsoleFiles[0];

    private const string System32Environment = "%SystemRoot%\\System32";

    internal static JsonObject ConsoleBuild() => ConsoleBuild(Environment.SystemDirectory);

    internal static JsonObject ConsoleBuild(string directory)
    {
        var build = new JsonObject();
        foreach (string name in ConsoleFiles)
        {
            JsonObject entry = DescribeFile(Path.Combine(directory, name));
            entry["path"] = System32Environment + "\\" + name;
            build[name] = entry;
        }
        return build;
    }

    internal static JsonObject OracleBuild() => OracleBuild(typeof(SecpolBuildIdentity).Assembly);

    internal static JsonObject OracleBuild(Assembly assembly)
    {
        string location = assembly.Location;
        JsonObject entry = string.IsNullOrEmpty(location)
            ? new JsonObject
            {
                ["status"] = "unavailable",
                ["reason"] = "the capture assembly has no location on disk, so its bytes cannot be hashed",
                ["sha256"] = null,
                ["writeTimeUtc"] = null,
            }
            : DescribeFile(location);
        entry["assembly"] = assembly.GetName().Name;
        entry["version"] = assembly.GetName().Version?.ToString();
        entry["informationalVersion"] = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return entry;
    }

    // The real Windows version, from RtlGetVersion, which is not subject to the manifest-based version shim.
    internal static Version RealWindowsVersion()
    {
        var info = new OsVersionInfo { Size = (uint)Marshal.SizeOf<OsVersionInfo>() };
        return RtlGetVersion(ref info) == 0
            ? new Version((int)info.Major, (int)info.Minor, (int)info.Build)
            : Environment.OSVersion.Version;
    }

    // Reads VS_FIXEDFILEINFO from the file's own RT_VERSION resource without loading the file as code.
    internal static string? ReadFixedFileVersion(string path, out string? reason)
    {
        reason = null;
        IntPtr module = LoadLibraryExW(path, IntPtr.Zero, LoadLibraryAsDataFile | LoadLibraryAsImageResource);
        if (module == IntPtr.Zero)
        {
            reason = $"the file could not be loaded as a data file (win32 error {Marshal.GetLastWin32Error()})";
            return null;
        }
        try
        {
            IntPtr resource = FindResourceW(module, new IntPtr(1), new IntPtr(VersionResourceType));
            if (resource == IntPtr.Zero)
            {
                reason = "the file carries no RT_VERSION resource";
                return null;
            }
            uint size = SizeofResource(module, resource);
            IntPtr loaded = LoadResource(module, resource);
            IntPtr locked = loaded == IntPtr.Zero ? IntPtr.Zero : LockResource(loaded);
            if (locked == IntPtr.Zero || size < 92)
            {
                reason = "the RT_VERSION resource is empty or too short";
                return null;
            }
            var data = new byte[size];
            Marshal.Copy(locked, data, 0, (int)size);
            return ParseFixedFileVersion(data, out reason);
        }
        finally
        {
            FreeLibrary(module);
        }
    }

    private static string? ParseFixedFileVersion(byte[] data, out string? reason)
    {
        reason = null;
        const string key = "VS_VERSION_INFO";
        int valueLength = BitConverter.ToUInt16(data, 2);
        int offset = 6 + (key.Length + 1) * 2;
        offset = (offset + 3) & ~3;
        bool keyMatches = System.Text.Encoding.Unicode.GetString(data, 6, key.Length * 2) == key;
        if (!keyMatches || valueLength < 52 || offset + 52 > data.Length || BitConverter.ToUInt32(data, offset) != 0xFEEF04BD)
        {
            reason = "the RT_VERSION resource has no valid VS_FIXEDFILEINFO";
            return null;
        }
        uint ms = BitConverter.ToUInt32(data, offset + 8);
        uint ls = BitConverter.ToUInt32(data, offset + 12);
        return $"{ms >> 16}.{ms & 0xFFFF}.{ls >> 16}.{ls & 0xFFFF}";
    }

    private const uint LoadLibraryAsDataFile = 0x2;
    private const uint LoadLibraryAsImageResource = 0x20;
    private const int VersionResourceType = 16;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OsVersionInfo
    {
        public uint Size;
        public uint Major;
        public uint Minor;
        public uint Build;
        public uint PlatformId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string ServicePack;
    }

    [DllImport("ntdll.dll")]
    private static extern int RtlGetVersion(ref OsVersionInfo info);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryExW(string fileName, IntPtr file, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeLibrary(IntPtr module);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindResourceW(IntPtr module, IntPtr name, IntPtr type);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LoadResource(IntPtr module, IntPtr resource);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LockResource(IntPtr resource);

    [DllImport("kernel32.dll")]
    private static extern uint SizeofResource(IntPtr module, IntPtr resource);

    internal static JsonObject DescribeFile(string path)
    {
        string name = Path.GetFileName(path);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return new JsonObject
                {
                    ["file"] = name,
                    ["status"] = "missing",
                    ["reason"] = "the file does not exist at its expected location",
                    ["fileVersion"] = null,
                    ["sizeBytes"] = null,
                    ["sha256"] = null,
                    ["writeTimeUtc"] = null,
                };
            }

            string? version = ReadFixedFileVersion(path, out string? versionReason);
            return new JsonObject
            {
                ["file"] = name,
                ["status"] = "present",
                ["fileVersion"] = version,
                ["fileVersionReason"] = versionReason,
                ["sizeBytes"] = info.Length,
                ["sha256"] = FileOps.Sha256(path),
                ["writeTimeUtc"] = info.LastWriteTimeUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return new JsonObject
            {
                ["file"] = name,
                ["status"] = "unreadable",
                ["reason"] = error.GetType().Name + ": " + error.Message,
                ["fileVersion"] = null,
                ["sizeBytes"] = null,
                ["sha256"] = null,
                ["writeTimeUtc"] = null,
            };
        }
    }
}
