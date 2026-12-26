using Bwc.Core;

namespace Bwc.Regedit.Registry;

/// <summary>
/// Writes an export to a temporary file next to its target and moves it over the target when it is complete. A cancel or a
/// failure removes the temporary file and leaves an existing target as it was. The window and the command line use it.
/// </summary>
internal static class ExportFile
{
    /// <summary>Streams one document into the target. Returns what the writer returned.</summary>
    public static T Write<T>(string file, Func<Stream, T> write, CancellationToken cancellationToken = default)
    {
        T result = default!;
        Replace(
            file,
            temporary =>
            {
                using var stream = new FileStream(
                    temporary,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 64 * 1024,
                    FileOptions.SequentialScan);
                result = write(stream);
                stream.Flush(flushToDisk: true);
            },
            cancellationToken);
        return result;
    }

    /// <summary>Lets the caller create the temporary file by name, for a system call that writes a file itself.</summary>
    public static void Replace(string file, Action<string> writeTemporary, CancellationToken cancellationToken = default)
    {
        string target = Path.GetFullPath(file);
        string temporary = target + ".bwc-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            writeTemporary(temporary);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            // Nothing is there after the move. Delete does not complain about a missing file.
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Registry Editor could not delete the partial export '{path}': {ex.Message}");
        }
    }
}
