using System.Text;
using System.Text.RegularExpressions;

namespace Bwc.TaskScheduler;

/// <summary>
/// The files of export and import (docs/failure-modes/taskschd-engine.md, B16, B17 and D11 to D13). Errors of the file are
/// the usual ones of .NET. A file that is no definition raises <see cref="TaskSchedulerException"/>.
/// </summary>
public static partial class TaskFile
{
    private const int DefinitionMalformed = unchecked((int)0x8004131A); // SCHED_E_MALFORMEDXML
    private const int MaxLength = 32 * 1024 * 1024;

    /// <summary>Writes the stored text as UTF-16, as its declaration says. An existing file is replaced as a whole.</summary>
    public static void Write(string path, string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        string target = FullPath(path);
        string temporary = Path.Combine(Path.GetDirectoryName(target) ?? string.Empty, $"~{Path.GetRandomFileName()}");
        try
        {
            File.WriteAllText(temporary, xml, Encoding.Unicode);
            if (File.Exists(target))
            {
                File.Replace(temporary, target, destinationBackupFileName: null);
            }
            else
            {
                File.Move(temporary, target);
            }
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <summary>Reads a definition. Its text has no declaration, because Windows refuses a wrong one.</summary>
    public static TaskDocument Read(string path)
    {
        using var file = new FileStream(FullPath(path), FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length is 0 or > MaxLength)
        {
            throw new TaskSchedulerException("ReadFile", DefinitionMalformed);
        }

        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        try
        {
            string text = Decode(bytes);
            return TaskDocument.Parse(text[Declaration().Match(text).Length..].TrimStart());
        }
        catch (ArgumentException error)
        {
            // Bytes that are not in the encoding, or an encoding that does not exist.
            throw new TaskSchedulerException("ReadFile", DefinitionMalformed, error);
        }
    }

    private static string Decode(byte[] bytes)
    {
        var utf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
        (Encoding encoding, int start) = bytes switch
        {
            [0xFF, 0xFE, ..] => (new UnicodeEncoding(false, false, true), 2),
            [0xFE, 0xFF, ..] => (new UnicodeEncoding(true, false, true), 2),
            [0xEF, 0xBB, 0xBF, ..] => (utf8, 3),
            [(byte)'<', 0, ..] => (new UnicodeEncoding(false, false, true), 0),
            [0, (byte)'<', ..] => (new UnicodeEncoding(true, false, true), 0),
            _ => (Declared(bytes) ?? utf8, 0),
        };
        return encoding.GetString(bytes, start, bytes.Length - start);
    }

    // One byte per character here, so a declaration of a Unicode encoding is either right or wrong for UTF-8.
    private static Encoding? Declared(byte[] bytes)
    {
        string name = Declaration().Match(Encoding.Latin1.GetString(bytes, 0, Math.Min(bytes.Length, 200))).Groups["encoding"].Value;
        return name.Length == 0 || name.StartsWith("UTF", StringComparison.OrdinalIgnoreCase)
            ? null
            : CodePagesEncodingProvider.Instance.GetEncoding(name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
                ?? Encoding.GetEncoding(name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    // The path comes from a file dialog, but a name such as NUL is a device and no file.
    private static string FullPath(string path)
    {
        string full = Path.GetFullPath(path);
        return full.StartsWith(@"\\.\", StringComparison.Ordinal) ? throw new IOException("The name belongs to a device.") : full;
    }

    [GeneratedRegex(@"\A<\?xml\s(?:[^>]*?encoding\s*=\s*[""'](?<encoding>[^""']*)[""'])?[^>]*\?>", RegexOptions.CultureInvariant)]
    private static partial Regex Declaration();
}
