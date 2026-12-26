using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Bwc.Core;

/// <summary>The file opens that .NET does not offer: relative to a held folder, and with append access only.</summary>
internal static unsafe partial class NativeFile
{
    public const uint GenericRead = 0x80000000;
    public const uint GenericWrite = 0x40000000;
    public const uint DeleteAccess = 0x00010000;
    public const uint ReadAttributes = 0x80;

    /// <summary>
    /// The right to add to the end of a file. Without the right to write data, Windows puts each write at the end of the
    /// file as one step, so two processes can write one log file and lose nothing.
    /// </summary>
    public const uint AppendData = 0x4;

    public const uint ShareRead = 1;
    public const uint ShareReadWrite = 3;
    public const uint ShareAll = 7;

    public const int ErrorFileNotFound = 2;
    public const int ErrorPathNotFound = 3;

    /// <summary>The held folder of a relative open is itself a reparse point now.</summary>
    public const int ErrorCannotResolveName = 1921;

    private const uint OpenAlways = 4;
    private const uint Synchronize = 0x00100000;
    private const uint ObjectCaseInsensitive = 0x40;
    private const uint OptionDirectory = 0x1;
    private const uint OptionSynchronous = 0x20;
    private const uint OptionNotDirectory = 0x40;
    private const uint OptionOpenReparsePoint = 0x00200000;

    /// <summary>What an open does with a file that exists or does not. The values are those of <c>NtCreateFile</c>.</summary>
    public enum Disposition : uint
    {
        /// <summary>Opens an existing file and creates nothing.</summary>
        Open = 1,

        /// <summary>Creates the file and refuses one that exists.</summary>
        Create = 2,

        /// <summary>Opens the file, and creates it when it is missing.</summary>
        OpenOrCreate = 3,
    }

    /// <summary>
    /// Opens a file or a folder by its name inside an open folder. No path is resolved, so nothing that is done to the path
    /// of the folder can lead the open to another place. A link with that name is opened itself, not followed. Returns null
    /// and the Win32 error on failure.
    /// </summary>
    public static SafeFileHandle? OpenIn(
        SafeFileHandle folder,
        string name,
        bool directory,
        uint access,
        uint share,
        Disposition disposition,
        out int error)
    {
        bool added = false;
        try
        {
            folder.DangerousAddRef(ref added);
            fixed (char* text = name)
            {
                var nameText = new UnicodeString
                {
                    Length = checked((ushort)(name.Length * sizeof(char))),
                    MaximumLength = checked((ushort)(name.Length * sizeof(char))),
                    Buffer = text,
                };
                var attributes = new ObjectAttributes
                {
                    Length = (uint)sizeof(ObjectAttributes),
                    RootDirectory = folder.DangerousGetHandle(),
                    ObjectName = &nameText,
                    Attributes = ObjectCaseInsensitive,
                };
                int status = NtCreateFile(
                    out IntPtr handle,
                    access | Synchronize | ReadAttributes,
                    &attributes,
                    out _,
                    IntPtr.Zero,
                    0,
                    share,
                    (uint)disposition,
                    OptionSynchronous | OptionOpenReparsePoint | (directory ? OptionDirectory : OptionNotDirectory),
                    IntPtr.Zero,
                    0);
                error = status >= 0 ? 0 : RtlNtStatusToDosError(status);
                return status >= 0 ? new SafeFileHandle(handle, ownsHandle: true) : null;
            }
        }
        finally
        {
            if (added)
            {
                folder.DangerousRelease();
            }
        }
    }

    /// <summary>Adds bytes to the end of the file as one write. Creates the file when it is missing.</summary>
    public static void AppendTo(string path, byte[] bytes)
    {
        using SafeFileHandle file = CreateFileW(path, AppendData, ShareAll, IntPtr.Zero, OpenAlways, 0, IntPtr.Zero);
        if (file.IsInvalid)
        {
            throw new IOException(
                "Could not open '" + path + "' to append: " + Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError()));
        }

        AppendTo(file, bytes);
    }

    /// <summary>One write to a file that was opened with <see cref="AppendData"/>. Windows ignores the offset then.</summary>
    public static void AppendTo(SafeFileHandle file, byte[] bytes) => RandomAccess.Write(file, bytes, 0);

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public char* Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public uint Length;
        public IntPtr RootDirectory;
        public UnicodeString* ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor;
        public IntPtr SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        public IntPtr Status;
        public IntPtr Information;
    }

    [LibraryImport("ntdll.dll")]
    private static partial int NtCreateFile(
        out IntPtr file,
        uint access,
        ObjectAttributes* attributes,
        out IoStatusBlock status,
        IntPtr allocationSize,
        uint fileAttributes,
        uint share,
        uint disposition,
        uint options,
        IntPtr extendedAttributes,
        uint extendedAttributesLength);

    [LibraryImport("ntdll.dll")]
    private static partial int RtlNtStatusToDosError(int status);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(
        string name,
        uint access,
        uint share,
        IntPtr security,
        uint disposition,
        uint flags,
        IntPtr template);
}
