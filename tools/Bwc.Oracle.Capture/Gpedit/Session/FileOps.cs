using System.Security.Cryptography;

namespace Bwc.Oracle.Capture.Gpedit.Session;

// File helpers that never follow a reparse point and retry sharing violations, because the policy service and MMC may hold a file briefly.
internal static class FileOps
{
    private const int Attempts = 6;

    internal static string Sha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    internal static void Retry(Action action)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (attempt < Attempts && (ex is IOException || ex is UnauthorizedAccessException))
            {
                Thread.Sleep(250);
            }
        }
    }

    internal static bool IsReparse(FileSystemInfo info) => (info.Attributes & FileAttributes.ReparsePoint) != 0;

    internal static void RefuseReparse(FileSystemInfo info)
    {
        if (IsReparse(info))
        {
            throw new InvalidOperationException($"refused: {info.FullName} is a reparse point (symlink or junction). The session never follows one.");
        }
    }

    internal static void DeleteFile(string path)
    {
        Retry(() =>
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        });
    }

    // Deletes a folder tree. A link inside is removed as a link; its target is never entered.
    internal static void DeleteTree(string dir)
    {
        var info = new DirectoryInfo(dir);
        if (!info.Exists)
        {
            return;
        }

        if (!IsReparse(info))
        {
            foreach (FileSystemInfo child in info.EnumerateFileSystemInfos().ToList())
            {
                if (child is DirectoryInfo sub)
                {
                    DeleteTree(sub.FullName);
                }
                else
                {
                    DeleteFile(child.FullName);
                }
            }
        }

        Retry(() =>
        {
            File.SetAttributes(dir, FileAttributes.Directory);
            Directory.Delete(dir, recursive: false);
        });
    }

    // Copies src over dst (overwrite allowed) and proves the copy by hash.
    internal static void CopyVerified(string src, string dst, string expectedHash)
    {
        Retry(() =>
        {
            string? dir = Path.GetDirectoryName(dst);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            if (File.Exists(dst))
            {
                File.SetAttributes(dst, FileAttributes.Normal);
            }

            using var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var output = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
            output.Flush(flushToDisk: true);
        });
        string actual = Sha256(dst);
        if (!string.Equals(actual, expectedHash, StringComparison.Ordinal))
        {
            throw new IOException($"copy of {src} to {dst} does not match its hash (expected {expectedHash}, got {actual}).");
        }
    }

    // Stages and verifies a restore file beside its destination, then replaces the destination in one filesystem operation.
    internal static void CopyVerifiedAtomic(
        string src,
        string dst,
        string expectedHash,
        long expectedSize,
        FileAttributes attributes,
        DateTime lastWriteUtc)
    {
        string directory = Path.GetDirectoryName(dst) ?? throw new InvalidOperationException($"destination has no folder: {dst}");
        Directory.CreateDirectory(directory);
        RefuseReparse(new DirectoryInfo(directory));
        string temp = Path.Combine(directory, $".{Path.GetFileName(dst)}.{Guid.NewGuid():N}.restore-tmp");
        try
        {
            RefuseReparse(new FileInfo(src));
            using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                input.CopyTo(output);
                output.Flush(flushToDisk: true);
            }

            var staged = new FileInfo(temp);
            string stagedHash = Sha256(temp);
            if (staged.Length != expectedSize || !string.Equals(stagedHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException($"staged restore copy of {src} does not match the manifest (expected {expectedSize} bytes, SHA-256 {expectedHash}; found {staged.Length} bytes, SHA-256 {stagedHash}).");
            }

            // Do not mark the staged file read-only until after the replace succeeds.
            File.SetAttributes(temp, attributes & ~FileAttributes.ReadOnly);
            File.SetLastWriteTimeUtc(temp, lastWriteUtc);

            bool destinationExists = File.Exists(dst);
            if (destinationExists)
            {
                var destination = new FileInfo(dst);
                RefuseReparse(destination);
                FileAttributes oldAttributes = File.GetAttributes(dst);
                if ((oldAttributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(dst, oldAttributes & ~FileAttributes.ReadOnly);
                try
                {
                    Retry(() => File.Replace(temp, dst, null));
                }
                catch
                {
                    if (File.Exists(dst)) File.SetAttributes(dst, oldAttributes);
                    throw;
                }
            }
            else
            {
                if (Directory.Exists(dst)) throw new IOException($"destination is a folder: {dst}");
                Retry(() => File.Move(temp, dst));
            }

            File.SetLastWriteTimeUtc(dst, lastWriteUtc);
            File.SetAttributes(dst, attributes);
            var restored = new FileInfo(dst);
            string restoredHash = Sha256(dst);
            if (restored.Length != expectedSize || !string.Equals(restoredHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException($"restored file {dst} failed its final size or SHA-256 check.");
            }
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                {
                    File.SetAttributes(temp, FileAttributes.Normal);
                    File.Delete(temp);
                }
            }
            catch
            {
                // Keep the original failure; a leftover named temporary is harmless and can be inspected.
            }
        }
    }

    // Writes a new file. An existing file is never replaced (FileMode.CreateNew).
    internal static void CopyNew(string src, string dst)
    {
        using var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var output = new FileStream(dst, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
        output.Flush(flushToDisk: true);
    }
}
