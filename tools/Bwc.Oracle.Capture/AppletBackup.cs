using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bwc.Oracle.Capture;

// The snapshot of the applet key as a file, so that a capture that was stopped can be undone later (docs/failure-modes/oracle.md,
// section 2). The file holds the user's own settings. It stays under artifacts/ and is not redacted, because it is restored from.
internal static class AppletBackup
{
    private const int Schema = 1;

    // Writes the file and proves that it holds the snapshot. Nothing else may be changed before this returns.
    internal static void Write(string path, string command, AppletSnapshot snapshot)
    {
        var root = new JsonObject
        {
            ["schema"] = Schema,
            ["command"] = command,
            ["createdUtc"] = DateTime.UtcNow.ToString("O"),
            ["snapshot"] = snapshot.ToJson(),
        };
        string temp = path + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(root.ToJsonString(new JsonSerializerOptions { WriteIndented = true })));
            stream.Flush(flushToDisk: true);
        }

        if (Read(temp, snapshot.Key).Describe() != snapshot.Describe())
        {
            File.Delete(temp);
            throw new InvalidOperationException("The saved copy of the Regedit settings is not the same as the settings, so the capture was not started.");
        }

        File.Move(temp, path);
    }

    // Reads the file and restores the key from it. The file goes only after a restore that was verified.
    // Returns false when there is no file. A file that cannot be used throws before the first change.
    internal static bool Restore(string path, AppletKey key)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        AppletSnapshot snapshot;
        try
        {
            snapshot = Read(path, key);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or KeyNotFoundException or NullReferenceException or ArgumentException)
        {
            throw new InvalidOperationException($"The saved Regedit settings in {path} cannot be used ({ex.GetType().Name}: {ex.Message}). Nothing was changed.", ex);
        }

        snapshot.Restore();
        File.Delete(path);
        return true;
    }

    private static AppletSnapshot Read(string path, AppletKey key)
    {
        JsonObject root = JsonNode.Parse(File.ReadAllText(path))?.AsObject() ?? throw new JsonException("The file is empty.");
        if (root["schema"]!.GetValue<int>() != Schema)
        {
            throw new JsonException("The file has another format version.");
        }

        return AppletSnapshot.FromJson(root["snapshot"]!.AsObject(), key);
    }
}
