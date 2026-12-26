using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Bwc.Core;

internal enum FolderAccess
{
    Ok,
    Missing,
    Unsafe,
}

internal enum FileOpenResult
{
    Opened,
    Missing,
    Unsafe,
    Failed,
}

internal readonly record struct FileFacts(long Length, DateTime LastWriteUtc);

/// <summary>
/// A data folder that an elevated process holds open and has checked. Each folder from the data root down is opened
/// once without following a link, refused when it is a reparse point or when its final path is not the expected one, and
/// then kept open for the process lifetime without delete sharing, so it cannot be renamed, deleted, or replaced by
/// another folder while held. A non-elevated process can still set a mount point on a held folder that is empty. So every
/// file and every child folder is opened by its name inside the held folder, never through a path. Each opened file is
/// checked (reparse point, hard link count, final path), and it is renamed or deleted through its own handle.
/// </summary>
internal sealed class SafeDataFolder
{
    private const uint OpenExisting = 3;
    private const uint FlagBackupSemantics = 0x02000000;
    private const uint AttributeDirectory = 0x10;
    private const uint AttributeReparsePoint = 0x400;
    private const int FileRenameInfoEx = 22;
    private const int FileDispositionInfoClass = 4;
    private const int FileDispositionInfoExClass = 21;

    private static readonly object Gate = new();
    private static readonly Dictionary<string, SafeDataFolder> Held = new(StringComparer.OrdinalIgnoreCase);

    private readonly SafeFileHandle _handle;

    private SafeDataFolder(string path, string finalPath, SafeFileHandle handle)
    {
        Path = path;
        FinalPath = finalPath;
        _handle = handle;
    }

    /// <summary>The folder path as it was requested.</summary>
    public string Path { get; }

    /// <summary>The path Windows resolved for the held handle, without the device prefix.</summary>
    public string FinalPath { get; }

    /// <summary>Closes every held folder. The process normally keeps them until it exits; tests call this.</summary>
    public static void ReleaseAll()
    {
        lock (Gate)
        {
            foreach (SafeDataFolder folder in Held.Values)
            {
                folder._handle.Dispose();
            }

            Held.Clear();
        }
    }

    /// <summary>
    /// Opens and checks <paramref name="folder"/> and every folder between <paramref name="root"/> and it. A folder
    /// that is already held is reused. With <paramref name="create"/>, missing folders are created under a held,
    /// checked parent; without it, a missing folder reports <see cref="FolderAccess.Missing"/>.
    /// </summary>
    public static SafeDataFolder? Acquire(string root, string folder, bool create, out FolderAccess result)
    {
        result = FolderAccess.Unsafe;
        try
        {
            string rootFull = TrimSeparators(System.IO.Path.GetFullPath(root));
            string folderFull = TrimSeparators(System.IO.Path.GetFullPath(folder));
            string relative = System.IO.Path.GetRelativePath(rootFull, folderFull);
            if (System.IO.Path.IsPathRooted(relative) ||
                relative == ".." ||
                relative.StartsWith(".." + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                return null;
            }

            string[] parts = relative == "."
                ? []
                : relative.Split(System.IO.Path.DirectorySeparatorChar);

            lock (Gate)
            {
                SafeDataFolder? current = OpenRoot(rootFull, create, out result);
                string path = rootFull;
                foreach (string part in parts)
                {
                    if (current is null)
                    {
                        return null;
                    }

                    path = System.IO.Path.Combine(path, part);
                    current = OpenChild(current, path, create, out result);
                }

                return current;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException
            or IOException or UnauthorizedAccessException)
        {
            SafeTrace.WriteLine("Data folder check failed: " + ex.Message);
            result = FolderAccess.Unsafe;
            return null;
        }
    }

    /// <summary>Opens a file in this folder with the checks described on the type. The handle is for the caller.</summary>
    public FileOpenResult OpenFile(
        string name,
        uint access,
        uint share,
        NativeFile.Disposition disposition,
        out SafeFileHandle? handle,
        out FileFacts facts)
    {
        handle = null;
        facts = default;
        if (string.IsNullOrEmpty(name) || name != System.IO.Path.GetFileName(name))
        {
            return FileOpenResult.Unsafe;
        }

        SafeFileHandle? opened = NativeFile.OpenIn(_handle, name, directory: false, access, share, disposition, out int error);
        if (opened is null)
        {
            return error switch
            {
                NativeFile.ErrorFileNotFound or NativeFile.ErrorPathNotFound => FileOpenResult.Missing,
                NativeFile.ErrorCannotResolveName => FileOpenResult.Unsafe,
                _ => FileOpenResult.Failed,
            };
        }

        if (!TryQuery(opened, out uint attributes, out uint links, out facts) ||
            (attributes & AttributeDirectory) != 0 ||
            !DataPathPolicy.AllowFile(
                elevated: true,
                (attributes & AttributeReparsePoint) != 0,
                FinalPathMatches(opened, System.IO.Path.Combine(FinalPath, name)),
                links))
        {
            opened.Dispose();
            facts = default;
            return FileOpenResult.Unsafe;
        }

        handle = opened;
        return FileOpenResult.Opened;
    }

    /// <summary>Appends bytes, creating the file when absent. False when the file is refused or not writable.</summary>
    public bool Append(string name, byte[] bytes)
    {
        if (OpenFile(
                name,
                NativeFile.AppendData,
                NativeFile.ShareAll,
                NativeFile.Disposition.OpenOrCreate,
                out SafeFileHandle? handle,
                out _) != FileOpenResult.Opened)
        {
            return false;
        }

        using (handle)
        {
            NativeFile.AppendTo(handle!, bytes);
        }

        return true;
    }

    /// <summary>Creates the file when absent. False when the file is refused or cannot be opened.</summary>
    public bool EnsureFile(string name)
    {
        if (OpenFile(
                name,
                NativeFile.AppendData,
                NativeFile.ShareAll,
                NativeFile.Disposition.OpenOrCreate,
                out SafeFileHandle? handle,
                out _) != FileOpenResult.Opened)
        {
            return false;
        }

        handle!.Dispose();
        return true;
    }

    /// <summary>The length of a usable file, or 0 when it is missing or refused.</summary>
    public long Length(string name)
    {
        if (OpenForFacts(name, out SafeFileHandle? handle, out FileFacts facts) != FileOpenResult.Opened)
        {
            return 0;
        }

        handle!.Dispose();
        return facts.Length;
    }

    /// <summary>True unless the name is certainly absent. A refused or unreadable entry counts as present.</summary>
    public bool Exists(string name)
    {
        return Probe(name) != FileOpenResult.Missing;
    }

    /// <summary>What an open of this name reports, without reading or changing the file.</summary>
    public FileOpenResult Probe(string name)
    {
        FileOpenResult result = OpenForFacts(name, out SafeFileHandle? handle, out _);
        handle?.Dispose();
        return result;
    }

    /// <summary>The names of the files in this folder that match the pattern.</summary>
    public List<string> Names(string pattern)
    {
        var names = new List<string>();
        foreach (string full in System.IO.Directory.EnumerateFiles(FinalPath, pattern, SearchOption.TopDirectoryOnly))
        {
            names.Add(System.IO.Path.GetFileName(full));
        }

        return names;
    }

    /// <summary>
    /// Deletes a file through a checked handle. With <paramref name="olderThanUtc"/>, only when its last write is older.
    /// False when the file is missing, refused, newer, or the delete failed.
    /// </summary>
    public bool Delete(string name, DateTime? olderThanUtc = null)
    {
        if (OpenFile(
                name,
                NativeFile.DeleteAccess,
                NativeFile.ShareAll,
                NativeFile.Disposition.Open,
                out SafeFileHandle? handle,
                out FileFacts facts) != FileOpenResult.Opened)
        {
            return false;
        }

        using (handle)
        {
            if (olderThanUtc is not null && facts.LastWriteUtc >= olderThanUtc.Value)
            {
                return false;
            }

            return MarkForDeletion(handle!);
        }
    }

    /// <summary>Marks an open handle (opened with delete access) for deletion on close.</summary>
    public static bool MarkForDeletion(SafeFileHandle handle)
    {
        uint flags = 0x3; // FILE_DISPOSITION_FLAG_DELETE | FILE_DISPOSITION_FLAG_POSIX_SEMANTICS
        if (SetFileInformationByHandle(handle, FileDispositionInfoExClass, ref flags, sizeof(uint)))
        {
            return true;
        }

        byte legacy = 1;
        return SetFileInformationByHandle(handle, FileDispositionInfoClass, ref legacy, sizeof(byte));
    }

    /// <summary>
    /// Renames an open file of this folder (opened with delete access) to another name in it. The rename is applied to the
    /// handle, and the target is the held folder's final path (an NT path, since the Win32 call does not accept a root
    /// directory handle). That path stays the folder's own: the folder is held, and the open file keeps it from being
    /// empty, so no mount point can be set on it. Throws <see cref="IOException"/>.
    /// </summary>
    public void Rename(SafeFileHandle file, string newName, bool replace)
    {
        string target = (FinalPath.StartsWith(@"\\", StringComparison.Ordinal)
            ? @"\??\UNC\" + FinalPath[2..]
            : @"\??\" + FinalPath) + @"\" + newName;
        int nameBytes = target.Length * sizeof(char);
        int size = 20 + nameBytes + sizeof(char);
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            // FILE_RENAME_INFO on a 64-bit process: Flags at 0, RootDirectory (null) at 8, FileNameLength at 16, name at 20.
            for (int i = 0; i < size; i++)
            {
                Marshal.WriteByte(buffer, i, 0);
            }

            Marshal.WriteInt32(buffer, 0, replace ? 1 : 0);
            Marshal.WriteInt32(buffer, 16, nameBytes);
            Marshal.Copy(target.ToCharArray(), 0, buffer + 20, target.Length);
            if (!SetFileInformationByHandle(file, FileRenameInfoEx, buffer, (uint)size))
            {
                throw new IOException(
                    "Could not rename to '" + newName + "': " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Flushes a written file to disk.</summary>
    public static void Flush(SafeFileHandle file)
    {
        if (!FlushFileBuffers(file))
        {
            throw new IOException("Could not flush: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
        }
    }

    private static SafeDataFolder? OpenRoot(string rootFull, bool create, out FolderAccess result)
    {
        if (Held.TryGetValue(rootFull, out SafeDataFolder? cached))
        {
            result = FolderAccess.Ok;
            return cached;
        }

        string? parent = System.IO.Path.GetDirectoryName(rootFull);
        if (parent is null)
        {
            result = FolderAccess.Unsafe;
            return null;
        }

        if (create)
        {
            // A folder that does not exist cannot be a link; the final path check below covers a swap.
            System.IO.Directory.CreateDirectory(parent);
        }

        // The profile may legitimately be relocated by a junction above the data root, so the expectation is built
        // from the parent's final path rather than from the requested path.
        using SafeFileHandle parentHandle = CreateFileW(
            parent,
            NativeFile.ReadAttributes,
            NativeFile.ShareAll,
            IntPtr.Zero,
            OpenExisting,
            FlagBackupSemantics,
            IntPtr.Zero);
        if (parentHandle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            result = IsMissing(error) ? FolderAccess.Missing : FolderAccess.Unsafe;
            return null;
        }

        string? parentFinal = ResolvedPath.Of(parentHandle);
        if (parentFinal is null)
        {
            result = FolderAccess.Unsafe;
            return null;
        }

        return OpenHeld(rootFull, parentHandle, ResolvedPath.StripPrefix(parentFinal), create, out result);
    }

    private static SafeDataFolder? OpenChild(SafeDataFolder parent, string path, bool create, out FolderAccess result)
    {
        if (Held.TryGetValue(path, out SafeDataFolder? cached))
        {
            result = FolderAccess.Ok;
            return cached;
        }

        return OpenHeld(path, parent._handle, parent.FinalPath, create, out result);
    }

    /// <summary>
    /// Opens the folder <paramref name="path"/> by its name inside its open parent, and keeps it open. Read and write
    /// sharing, but no delete sharing, so the folder cannot be renamed or replaced while held.
    /// </summary>
    private static SafeDataFolder? OpenHeld(
        string path,
        SafeFileHandle parent,
        string parentFinal,
        bool create,
        out FolderAccess result)
    {
        string name = System.IO.Path.GetFileName(path);
        SafeFileHandle? handle = NativeFile.OpenIn(
            parent,
            name,
            directory: true,
            NativeFile.GenericRead | NativeFile.GenericWrite,
            NativeFile.ShareReadWrite,
            create ? NativeFile.Disposition.OpenOrCreate : NativeFile.Disposition.Open,
            out int error);
        if (handle is null)
        {
            result = IsMissing(error) ? FolderAccess.Missing : FolderAccess.Unsafe;
            return null;
        }

        string expectedFinal = System.IO.Path.Combine(parentFinal, name);
        string? final = ResolvedPath.Of(handle);
        if (!TryQuery(handle, out uint attributes, out _, out _) ||
            (attributes & AttributeDirectory) == 0 ||
            final is null ||
            !DataPathPolicy.AllowFile(
                elevated: true,
                (attributes & AttributeReparsePoint) != 0,
                ResolvedPath.Same(expectedFinal, final),
                linkCount: 1))
        {
            handle.Dispose();
            result = FolderAccess.Unsafe;
            return null;
        }

        var held = new SafeDataFolder(path, ResolvedPath.StripPrefix(final), handle);
        Held[path] = held;
        result = FolderAccess.Ok;
        return held;
    }

    private static bool IsMissing(int error) => error is NativeFile.ErrorFileNotFound or NativeFile.ErrorPathNotFound;

    private FileOpenResult OpenForFacts(string name, out SafeFileHandle? handle, out FileFacts facts) =>
        OpenFile(name, NativeFile.ReadAttributes, NativeFile.ShareAll, NativeFile.Disposition.Open, out handle, out facts);

    private static bool TryQuery(SafeFileHandle handle, out uint attributes, out uint links, out FileFacts facts)
    {
        if (!GetFileInformationByHandle(handle, out ByHandleFileInformation info))
        {
            attributes = 0;
            links = 0;
            facts = default;
            return false;
        }

        attributes = info.FileAttributes;
        links = info.NumberOfLinks;
        long write = ((long)info.LastWriteTime.High << 32) | info.LastWriteTime.Low;
        facts = new FileFacts(((long)info.FileSizeHigh << 32) | info.FileSizeLow, LastWriteOrMissing(write));
        return true;
    }

    /// <summary>The last write as a UTC time. A time outside the range of <see cref="DateTime"/> is missing.</summary>
    private static DateTime LastWriteOrMissing(long fileTime)
    {
        try
        {
            return DateTime.FromFileTimeUtc(fileTime);
        }
        catch (ArgumentOutOfRangeException)
        {
            return default;
        }
    }

    private static bool FinalPathMatches(SafeFileHandle handle, string expected)
    {
        string? final = ResolvedPath.Of(handle);
        return final is not null && ResolvedPath.Same(expected, final);
    }

    private static string TrimSeparators(string path)
    {
        string root = System.IO.Path.GetPathRoot(path) ?? string.Empty;
        return path.Length > root.Length ? path.TrimEnd(System.IO.Path.DirectorySeparatorChar) : path;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public FileTime CreationTime;
        public FileTime LastAccessTime;
        public FileTime LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

#pragma warning disable SYSLIB1054 // DllImport keeps these signatures plain; the buffers are marshalled directly.
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFileW(
        string name,
        uint access,
        uint share,
        IntPtr security,
        uint disposition,
        uint flags,
        IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, IntPtr information, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, ref uint information, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, ref byte information, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlushFileBuffers(SafeFileHandle file);
#pragma warning restore SYSLIB1054
}
