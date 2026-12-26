using Microsoft.Win32;

namespace Bwc.Update;

/// <summary>
/// The all-users data folder, found without the environment. Windows resolves the ProgramData known folder through the
/// variables ProgramData, ALLUSERSPROFILE and SystemDrive. A user can set all three in HKCU\Environment, and they then
/// reach an elevated process of that user (update-elevation.md HE7). The registry value and the Windows folder used here
/// do not follow them. The file uses nothing else of this project, so another project can compile it too.
/// </summary>
public static class SystemFolders
{
    private const string ProfileListKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";
    private const string ProgramDataName = "ProgramData";

    /// <summary>The folder that <c>%ProgramData%</c> names on this PC. It is read again on each call.</summary>
    public static string ProgramData =>
        ProgramDataFrom(ReadProgramDataText(), Environment.GetFolderPath(Environment.SpecialFolder.Windows));

    /// <summary>
    /// The folder for the unexpanded registry text. Only <c>%SystemDrive%</c> and <c>%SystemRoot%</c> are replaced, from
    /// the Windows folder. A text that is not a plain absolute path of a local folder gives <c>ProgramData</c> on the
    /// Windows drive, which is the Windows default.
    /// </summary>
    internal static string ProgramDataFrom(string? registryText, string windowsFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(windowsFolder);
        var drive = Path.GetPathRoot(windowsFolder)!;
        var fallback = Path.Combine(drive, ProgramDataName);
        if (string.IsNullOrWhiteSpace(registryText))
        {
            return fallback;
        }

        var path = registryText
            .Replace("%SystemDrive%", drive.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
            .Replace("%SystemRoot%", windowsFolder, StringComparison.OrdinalIgnoreCase);
        return IsPlainFolder(path) ? path.TrimEnd('\\') : fallback;
    }

    private static bool IsPlainFolder(string path)
    {
        // "X:\name" at least: a drive letter, no drive root, no share or device path, no name left to expand, and no ".." part.
        if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' || path.Contains('%'))
        {
            return false;
        }

        try
        {
            return string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static string? ReadProgramDataText()
    {
        try
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hive.OpenSubKey(ProfileListKey);
            return key?.GetValue(ProgramDataName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }
}
