using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Bwc.Core;

/// <summary>
/// The path Windows resolves for an open file or folder, with links followed. The elevated checks compare it with the path
/// they expect.
/// </summary>
public static class ResolvedPath
{
    private const int MaxLength = 32768;

    /// <summary>The final path of an open handle, usually with a <c>\\?\</c> prefix. Null when it cannot be read.</summary>
    public static string? Of(SafeFileHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        var buffer = new StringBuilder(MaxLength);
        uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (length == 0 || length >= buffer.Capacity)
        {
            return null;
        }

        return buffer.ToString(0, (int)length);
    }

    /// <summary>True when both paths name the same file, ignoring case and any device prefix.</summary>
    public static bool Same(string expected, string actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        try
        {
            return string.Equals(
                Path.GetFullPath(StripPrefix(expected)),
                Path.GetFullPath(StripPrefix(actual)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>Removes the <c>\\?\</c> or <c>\\?\UNC\</c> prefix that <see cref="Of"/> returns.</summary>
    public static string StripPrefix(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + path[8..];
        }

        return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }

#pragma warning disable SYSLIB1054 // The StringBuilder buffer is marshalled directly.
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetFinalPathNameByHandleW")]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint size, uint flags);
#pragma warning restore SYSLIB1054
}
