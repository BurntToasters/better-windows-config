using System.Runtime.InteropServices;
using System.Text;

namespace Bwc.Update.Tests;

/// <summary>
/// Makes the next write of a file that another object of this process holds open fail with a real Windows error, as a full
/// disk does. The handle of the file is closed, and the same handle value then names a second file whose bytes are locked
/// by somebody else. A file that was opened without sharing cannot be made to fail from outside.
/// </summary>
internal sealed partial class FailingFileHandle : IDisposable
{
    private const uint GenericWrite = 0x40000000;
    private const uint ShareReadWrite = 3;
    private const uint OpenExisting = 3;
    private const uint FileTypeDisk = 1;

    private readonly string _lockedFile;
    private readonly FileStream _locker;

    public FailingFileHandle(string folder)
    {
        Directory.CreateDirectory(folder);
        _lockedFile = Path.Combine(folder, "locked.bin");
        File.WriteAllBytes(_lockedFile, new byte[4]);
        _locker = new FileStream(_lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        _locker.Lock(0, long.MaxValue / 2);
    }

    public void TakeTheHandleOf(string path)
    {
        var handle = FindHandle(path);
        Assert.AreNotEqual(0, handle, "no open handle names " + path);
        Assert.IsTrue(CloseHandle(handle), "the handle was not closed");

        // Windows gives the lowest free handle value, so a few opens are enough to get the closed value back.
        var others = new List<nint>();
        try
        {
            for (var i = 0; i < 1000; i++)
            {
                var opened = CreateFileW(_lockedFile, GenericWrite, ShareReadWrite, 0, OpenExisting, 0, 0);
                if (opened == handle)
                {
                    return;
                }

                others.Add(opened);
            }
        }
        finally
        {
            others.ForEach(other => CloseHandle(other));
        }

        Assert.Fail("the handle value was not given out again");
    }

    public void Dispose() => _locker.Dispose();

    private static nint FindHandle(string path)
    {
        var name = new char[1024];
        for (nint handle = 4; handle < 0x10000; handle += 4)
        {
            if (GetFileType(handle) != FileTypeDisk)
            {
                continue;
            }

            var length = GetFinalPathNameByHandleW(handle, name, (uint)name.Length, 0);
            if (length > 0 && length < name.Length
                && new string(name, 0, (int)length).EndsWith(Path.GetFileName(Path.GetDirectoryName(path)!) + "\\" + Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))
            {
                return handle;
            }
        }

        return 0;
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint GetFileType(nint handle);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetFinalPathNameByHandleW(nint handle, [Out] char[] path, uint length, uint flags);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
}
