using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Bwc.TaskScheduler;

/// <summary>Finds the text behind "$(@file,-number)", the form in which tasks of Windows store their texts.</summary>
public static partial class ResourceText
{
    private const int BufferLength = 4096;
    private static readonly ConcurrentDictionary<string, string> Known = new(StringComparer.Ordinal);

    /// <summary>
    /// The resolved text, or the given text when it is no reference or has no text. Only a full path on a drive is opened,
    /// so that no reference can send the sign-in data of the user to another computer (failure mode B22).
    /// </summary>
    public static string Resolve(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Match match = Reference().Match(text);
        return match.Success ? Known.GetOrAdd(text, _ => Load(match) ?? text) : text;
    }

    private static string? Load(Match match)
    {
        string file = Environment.ExpandEnvironmentVariables(match.Groups["file"].Value);
        if (!DrivePath().IsMatch(file) || new DriveInfo(file[..1]).DriveType is DriveType.Network or DriveType.NoRootDirectory)
        {
            return null;
        }

        var buffer = new char[BufferLength];
        int result = SHLoadIndirectString($"@{file},-{match.Groups["number"].Value}", buffer, buffer.Length, 0);
        string text = new string(buffer).Split('\0')[0];
        return result == 0 && text.Length > 0 ? text : null;
    }

    [GeneratedRegex(@"\A\$\(@(?<file>[^,]+),-(?<number>[0-9]{1,9})\)\z", RegexOptions.CultureInvariant)]
    private static partial Regex Reference();

    [GeneratedRegex(@"\A[A-Za-z]:\\(?!\\)[^/:]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex DrivePath();

    [LibraryImport("shlwapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int SHLoadIndirectString(string source, [Out] char[] buffer, int length, nint reserved);
}
