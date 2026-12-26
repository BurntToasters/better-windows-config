using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace Bwc.Registry.Tests;

/// <summary>
/// Creates, inspects, and removes symbolic link keys for the guard tests. This is the only file
/// in the registry test projects that calls native registry write APIs; scripts/check-registry-writer.js
/// allowlists it by name. Paths are relative to HKEY_CURRENT_USER and must lie under
/// HKCU\Software\BWC-E2E\&lt;run-id&gt;. The writer under test never creates links, so this fixture is the
/// only way to build the inputs the guard must refuse.
/// </summary>
internal static partial class RegistryLinkFixture
{
    private static readonly nint HkeyCurrentUser = unchecked((nint)0x80000001);
    private const uint KeyQueryValue = 0x0001;
    private const uint KeyAllAccess = 0x000F003F;
    private const uint KeyWow64_64Key = 0x0100;
    private const uint WriteDac = 0x00040000;
    private const uint DaclSecurityInformation = 0x00000004;
    private const uint UnprotectedDaclSecurityInformation = 0x20000000;
    private const uint RegOptionNonVolatile = 0x00000000;
    private const uint RegOptionCreateLink = 0x00000002;
    private const uint RegOptionOpenLink = 0x00000008;
    private const uint RegLinkType = 6;
    private const int ErrorSuccess = 0;
    private const int ErrorFileNotFound = 2;
    private const int ErrorMoreData = 234;
    private const string LinkValueName = "SymbolicLinkValue";
    private const uint KeyWriteTimeInformationClass = 0;
    private const uint ObjectCaseInsensitive = 0x00000040;
    private const int StatusObjectNameNotFound = unchecked((int)0xC0000034);

    /// <summary>The KEY_WRITE_TIME_INFORMATION structure that KeyWriteTimeInformation takes.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyWriteTimeInfo
    {
        public long LastWriteTime;
    }

    /// <summary>UNICODE_STRING, whose length counts characters and so keeps an embedded NUL.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct CountedUnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public nint Buffer;
    }

    /// <summary>OBJECT_ATTRIBUTES, laid out for the native call.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public uint Length;
        public nint RootDirectory;
        public nint ObjectName;
        public uint Attributes;
        public nint SecurityDescriptor;
        public nint SecurityQualityOfService;
    }

    /// <summary>Owns the unmanaged copies of a counted name and its OBJECT_ATTRIBUTES for one native call.</summary>
    private sealed class CountedName : IDisposable
    {
        private readonly nint _text;
        private readonly nint _unicode;
        private ObjectAttributes _attributes;

        internal CountedName(string name)
        {
            int bytes = checked(name.Length * 2);
            _text = Marshal.StringToHGlobalUni(name);
            _unicode = Marshal.AllocHGlobal(Marshal.SizeOf<CountedUnicodeString>());
            Marshal.StructureToPtr(
                new CountedUnicodeString
                {
                    Length = checked((ushort)bytes),
                    MaximumLength = checked((ushort)(bytes + 2)),
                    Buffer = _text,
                },
                _unicode,
                fDeleteOld: false);
            _attributes = new ObjectAttributes
            {
                Length = (uint)Marshal.SizeOf<ObjectAttributes>(),
                ObjectName = _unicode,
                Attributes = ObjectCaseInsensitive,
            };
        }

        /// <summary>The attributes with <paramref name="root"/> as the directory the name is relative to.</summary>
        internal ref ObjectAttributes Attributes(nint root)
        {
            _attributes.RootDirectory = root;
            return ref _attributes;
        }

        public void Dispose()
        {
            Marshal.FreeHGlobal(_unicode);
            Marshal.FreeHGlobal(_text);
        }
    }

    [LibraryImport("advapi32.dll", EntryPoint = "RegOpenKeyExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegOpenKeyEx(nint hKey, string lpSubKey, uint ulOptions, uint samDesired, out nint phkResult);

    [LibraryImport("advapi32.dll", EntryPoint = "RegCreateKeyExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegCreateKeyEx(
        nint hKey,
        string lpSubKey,
        uint reserved,
        string? lpClass,
        uint dwOptions,
        uint samDesired,
        nint lpSecurityAttributes,
        out nint phkResult,
        out uint lpdwDisposition);

    [LibraryImport("advapi32.dll", EntryPoint = "RegSetValueExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegSetValueEx(nint hKey, string lpValueName, uint reserved, uint dwType, byte[] lpData, uint cbData);

    [LibraryImport("advapi32.dll", EntryPoint = "RegQueryValueExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegQueryValueEx(
        nint hKey,
        string lpValueName,
        nint lpReserved,
        out uint lpType,
        nint lpData,
        ref uint lpcbData);

    [LibraryImport("ntdll.dll", EntryPoint = "NtDeleteKey")]
    private static partial int NtDeleteKey(nint keyHandle);

    [LibraryImport("ntdll.dll", EntryPoint = "NtCreateKey")]
    private static partial int NtCreateKey(
        out nint keyHandle,
        uint desiredAccess,
        ref ObjectAttributes objectAttributes,
        uint titleIndex,
        nint keyClass,
        uint createOptions,
        out uint disposition);

    [LibraryImport("ntdll.dll", EntryPoint = "NtOpenKey")]
    private static partial int NtOpenKey(out nint keyHandle, uint desiredAccess, ref ObjectAttributes objectAttributes);

    [LibraryImport("ntdll.dll", EntryPoint = "NtSetInformationKey")]
    private static partial int NtSetInformationKey(nint keyHandle, uint keyInformationClass, ref KeyWriteTimeInfo information, uint length);

    [LibraryImport("advapi32.dll", EntryPoint = "RegSetKeySecurity")]
    private static partial int RegSetKeySecurity(nint hKey, uint securityInformation, byte[] securityDescriptor);

    [LibraryImport("advapi32.dll", EntryPoint = "SetSecurityInfo")]
    private static partial int SetSecurityInfo(
        nint handle,
        int objectType,
        uint securityInformation,
        nint owner,
        nint group,
        byte[]? dacl,
        byte[]? sacl);

    [LibraryImport("advapi32.dll")]
    private static partial int RegCloseKey(nint hKey);

    /// <summary>
    /// Creates a normal key named <paramref name="name"/> under <paramref name="parentPath"/>, with an optional class
    /// name. The name may be "." or "..", which the managed API refuses but the registry allows.
    /// </summary>
    internal static void CreateKey(string parentPath, string name, string? className = null)
    {
        nint parent = OpenKey(parentPath, KeyAllAccess);
        try
        {
            int status = RegCreateKeyEx(
                parent,
                name,
                0,
                className,
                RegOptionNonVolatile,
                KeyAllAccess | KeyWow64_64Key,
                nint.Zero,
                out nint key,
                out _);
            Check(status, "create key " + name);
            RegCloseKey(key);
        }
        finally
        {
            RegCloseKey(parent);
        }
    }

    /// <summary>Writes one value of the given raw bytes under <paramref name="keyPath"/>, relative to HKCU.</summary>
    internal static void WriteValue(string keyPath, string valueName, uint type, byte[] data)
    {
        nint key = OpenKey(keyPath, KeyAllAccess);
        try
        {
            Check(RegSetValueEx(key, valueName, 0, type, data, (uint)data.Length), "write value " + valueName);
        }
        finally
        {
            RegCloseKey(key);
        }
    }

    /// <summary>Creates a link whose target is the given NT path as written, for probes of unusual targets.</summary>
    internal static void CreateRawLink(string parentPath, string name, string ntTargetPath)
    {
        nint parent = OpenKey(parentPath, KeyAllAccess);
        try
        {
            int status = RegCreateKeyEx(
                parent,
                name,
                0,
                null,
                RegOptionCreateLink | RegOptionNonVolatile,
                KeyAllAccess | KeyWow64_64Key,
                nint.Zero,
                out nint link,
                out _);
            Check(status, "create link " + name);

            try
            {
                byte[] target = Encoding.Unicode.GetBytes(ntTargetPath);
                Check(
                    RegSetValueEx(link, LinkValueName, 0, RegLinkType, target, (uint)target.Length),
                    "write link target " + name);
            }
            finally
            {
                RegCloseKey(link);
            }
        }
        finally
        {
            RegCloseKey(parent);
        }
    }

    /// <summary>Creates a symbolic link named <paramref name="name"/> under <paramref name="parentPath"/>.</summary>
    internal static void CreateLink(string parentPath, string name, string targetPath) =>
        CreateRawLink(parentPath, name, NtPath(targetPath));

    /// <summary>
    /// Gives the child <paramref name="name"/> of <paramref name="parentPath"/> the DACL in
    /// <paramref name="descriptor"/>, unprotected, and returns false. When the child is a link node, the link is
    /// removed and the method returns true. The child is opened with REG_OPTION_OPEN_LINK and WRITE_DAC only, so a
    /// link is never followed and its target keeps its DACL. The open needs only WRITE_DAC, which the owner holds
    /// implicitly, so the child may already deny the current user everything. The cleanup walk calls this before it
    /// lists a key's subkeys.
    /// </summary>
    internal static bool RestoreKeyOrRemoveLink(string parentPath, string name, byte[] descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        nint parent = OpenKey(parentPath, KeyQueryValue | KeyWow64_64Key);
        try
        {
            int status = RegCreateKeyEx(
                parent,
                name,
                0,
                null,
                RegOptionOpenLink,
                WriteDac | KeyWow64_64Key,
                nint.Zero,
                out nint node,
                out _);
            Check(status, "open node with WRITE_DAC " + name);

            try
            {
                Check(
                    RegSetKeySecurity(node, DaclSecurityInformation | UnprotectedDaclSecurityInformation, descriptor),
                    "set DACL on " + name);
            }
            finally
            {
                RegCloseKey(node);
            }
        }
        finally
        {
            RegCloseKey(parent);
        }

        // The DACL now grants the current user access to the node, so the link check can read it.
        if (IsLink(parentPath, name))
        {
            RemoveLinkNode(parentPath, name);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Returns true when the child is a symbolic link node. The node is opened without following
    /// the link. A missing child returns false.
    /// </summary>
    internal static bool IsLink(string parentPath, string name)
    {
        nint parent = OpenKey(parentPath, KeyQueryValue | KeyWow64_64Key);
        try
        {
            int status = RegOpenKeyEx(parent, name, RegOptionOpenLink, KeyQueryValue | KeyWow64_64Key, out nint node);
            if (status == ErrorFileNotFound)
            {
                return false;
            }

            Check(status, "open node " + name);

            try
            {
                uint size = 0;
                status = RegQueryValueEx(node, LinkValueName, nint.Zero, out uint type, nint.Zero, ref size);
                if (status == ErrorFileNotFound)
                {
                    return false;
                }

                if (status is not ErrorSuccess and not ErrorMoreData)
                {
                    Check(status, "query link value " + name);
                }

                return type == RegLinkType;
            }
            finally
            {
                RegCloseKey(node);
            }
        }
        finally
        {
            RegCloseKey(parent);
        }
    }

    /// <summary>
    /// Writes the DACL through the security API of Windows, which brings the existing subkeys in line with it. The
    /// permission tests compare the engine with the result.
    /// </summary>
    internal static void SetDaclThroughWindows(string keyPath, uint securityInformation, byte[] dacl)
    {
        const int RegistryKeyObject = 4;
        nint key = OpenKey(keyPath, KeyAllAccess);
        try
        {
            Check(
                SetSecurityInfo(key, RegistryKeyObject, securityInformation, nint.Zero, nint.Zero, dacl, null),
                "set security of " + keyPath);
        }
        finally
        {
            RegCloseKey(key);
        }
    }

    /// <summary>
    /// Removes every symbolic link node below <paramref name="path"/>, then returns. The link node is
    /// opened with REG_OPTION_OPEN_LINK and removed with NtDeleteKey on that handle. RegDeleteKeyEx on
    /// the name fails on a link, so it is not used. Ordinary keys are walked. Cleanup calls this before
    /// deleting a run tree.
    /// </summary>
    internal static void DeleteLinkNodes(string path)
    {
        using RegistryKey? key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(path, writable: false);
        if (key is null)
        {
            return;
        }

        foreach (string child in key.GetSubKeyNames())
        {
            if (IsLink(path, child))
            {
                RemoveLinkNode(path, child);
                continue;
            }

            DeleteLinkNodes(path + @"\" + child);
        }
    }

    /// <summary>Removes one link node, opened with REG_OPTION_OPEN_LINK so the link is not followed.</summary>
    internal static void RemoveLinkNode(string parentPath, string name)
    {
        nint parent = OpenKey(parentPath, KeyAllAccess);
        try
        {
            int status = RegCreateKeyEx(
                parent,
                name,
                0,
                null,
                RegOptionOpenLink,
                KeyAllAccess | KeyWow64_64Key,
                nint.Zero,
                out nint node,
                out _);
            Check(status, "open link node " + name);

            try
            {
                Check(NtDeleteKey(node), "remove link node " + name);
            }
            finally
            {
                RegCloseKey(node);
            }
        }
        finally
        {
            RegCloseKey(parent);
        }
    }

    /// <summary>
    /// Creates a normal key whose name holds an embedded NUL. RegCreateKeyEx stops at the NUL, so the name is passed
    /// to NtCreateKey as a counted string. The key must lie under HKCU\Software\BWC-E2E\&lt;run-id&gt;, and the
    /// caller removes it with <see cref="RemoveKeyWithCountedName"/> before the run tree is deleted.
    /// </summary>
    internal static void CreateKeyWithCountedName(string parentPath, string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        nint parent = OpenKey(parentPath, KeyAllAccess);
        try
        {
            using CountedName counted = new(name);
            int status = NtCreateKey(
                out nint key,
                KeyAllAccess | KeyWow64_64Key,
                ref counted.Attributes(parent),
                0,
                nint.Zero,
                RegOptionNonVolatile,
                out _);
            Check(status, "create key with counted name");
            RegCloseKey(key);
        }
        finally
        {
            RegCloseKey(parent);
        }
    }

    /// <summary>Removes a key made by <see cref="CreateKeyWithCountedName"/>. A missing key is not an error.</summary>
    internal static void RemoveKeyWithCountedName(string parentPath, string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        nint parent = OpenKey(parentPath, KeyAllAccess);
        try
        {
            using CountedName counted = new(name);
            int status = NtOpenKey(out nint key, KeyAllAccess | KeyWow64_64Key, ref counted.Attributes(parent));
            if (status == StatusObjectNameNotFound)
            {
                return;
            }

            Check(status, "open key with counted name");
            try
            {
                Check(NtDeleteKey(key), "remove key with counted name");
            }
            finally
            {
                RegCloseKey(key);
            }
        }
        finally
        {
            RegCloseKey(parent);
        }
    }

    /// <summary>
    /// Sets the last write time of <paramref name="keyPath"/>, relative to HKCU, to a raw 64-bit FILETIME count.
    /// NtSetInformationKey with KeyWriteTimeInformation writes the time that RegQueryInfoKey later reports.
    /// </summary>
    internal static void SetLastWriteTime(string keyPath, long fileTime)
    {
        nint key = OpenKey(keyPath, KeyAllAccess);
        try
        {
            var information = new KeyWriteTimeInfo { LastWriteTime = fileTime };
            uint length = (uint)Marshal.SizeOf<KeyWriteTimeInfo>();
            Check(
                NtSetInformationKey(key, KeyWriteTimeInformationClass, ref information, length),
                "set last write time of " + keyPath);
        }
        finally
        {
            RegCloseKey(key);
        }
    }

    private static nint OpenKey(string path, uint access)
    {
        int status = RegOpenKeyEx(HkeyCurrentUser, path, 0, access | KeyWow64_64Key, out nint handle);
        Check(status, "open " + path);
        return handle;
    }

    private static string NtPath(string relativePath)
    {
        string sid = WindowsIdentity.GetCurrent().User?.Value
            ?? throw new InvalidOperationException("The current user SID is unavailable.");
        return $@"\Registry\User\{sid}\{relativePath}";
    }

    private static void Check(int status, string operation)
    {
        if (status != ErrorSuccess)
        {
            throw new InvalidOperationException(
                $"Registry fixture: {operation} failed with status {status} (0x{status:X8}).",
                new Win32Exception(status));
        }
    }
}
