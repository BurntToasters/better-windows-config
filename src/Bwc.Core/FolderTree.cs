namespace Bwc.Core;

/// <summary>Removes a folder with everything in it, for folders where another process may have planted a link.</summary>
public static class FolderTree
{
    /// <summary>
    /// A link entry is removed as a link. Its target is never entered, so a planted junction cannot reach other folders. The
    /// caller checks that <paramref name="folder"/> itself is not a link.
    /// </summary>
    public static void Delete(string folder)
    {
        foreach (string entry in Directory.EnumerateFileSystemEntries(folder))
        {
            FileAttributes attributes = File.GetAttributes(entry);
            bool isFolder = (attributes & FileAttributes.Directory) != 0;
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                if (isFolder)
                {
                    Directory.Delete(entry, recursive: false);
                }
                else
                {
                    File.Delete(entry);
                }

                continue;
            }

            if (isFolder)
            {
                Delete(entry);
            }
            else
            {
                File.SetAttributes(entry, FileAttributes.Normal);
                File.Delete(entry);
            }
        }

        Directory.Delete(folder, recursive: false);
    }
}
