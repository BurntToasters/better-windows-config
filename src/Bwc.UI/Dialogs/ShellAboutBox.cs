using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using Bwc.Core;

namespace Bwc.UI.Dialogs;

/// <summary>
/// The native About box (ShellAbout) that the tools show from Help. The tools pass their own resource lookups and
/// their own failure label, so each tool keeps its wording.
/// </summary>
public static partial class ShellAboutBox
{
    private const string ProductFallback = "Better Windows Config";

    /// <summary>
    /// Shows the box owned by <paramref name="owner"/> with <paramref name="text"/> under the title. The icon comes from
    /// the executable when a path is given. Returns false when the call failed, and logs "<paramref name="toolName"/>
    /// could not show the About box."
    /// </summary>
    public static bool Show(nint owner, string applicationName, string text, string executablePath, string toolName)
    {
        nint icon = string.IsNullOrEmpty(executablePath) ? 0 : ExtractIconW(0, executablePath, 0);
        int result;
        try
        {
            result = ShellAboutW(owner, applicationName, text, icon);
        }
        finally
        {
            // ExtractIconW returns a copy the caller owns, so it is released once ShellAbout has used it.
            if (icon != 0)
            {
                _ = DestroyIcon(icon);
            }
        }

        if (result == 0)
        {
            Log.Warn(toolName + " could not show the About box.");
            return false;
        }

        return true;
    }

    /// <summary>
    /// The lines below the title: product, version, and copyright. The version comes from
    /// <see cref="VersionText(Assembly, Func{string})"/>, filled into the text that <paramref name="versionFormat"/>
    /// returns. The product is the assembly product, or the shared name when none is set.
    /// </summary>
    public static string BuildText(Assembly assembly, Func<string> versionFormat, Func<string> unknownVersion)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(versionFormat);
        ArgumentNullException.ThrowIfNull(unknownVersion);

        string product = assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product ?? ProductFallback;
        string copyright = assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? string.Empty;
        return product + "\r\n" +
            versionFormat().Replace("{0}", VersionText(assembly, unknownVersion), StringComparison.Ordinal) + "\r\n" +
            copyright;
    }

    /// <summary>
    /// The informational version without "+metadata". When none is set, the major.minor.build of the assembly version,
    /// or the text from <paramref name="unknownVersion"/> when there is no assembly version.
    /// </summary>
    public static string VersionText(Assembly assembly, Func<string> unknownVersion)
    {
        string? informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            int plus = informational.IndexOf('+', StringComparison.Ordinal);
            return (plus < 0 ? informational : informational[..plus]).Trim();
        }

        Version? version = assembly.GetName().Version;
        if (version is null)
        {
            return unknownVersion();
        }

        return string.Create(CultureInfo.InvariantCulture, $"{version.Major}.{version.Minor}.{version.Build}");
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int ShellAboutW(nint hwnd, string applicationName, string otherStuff, nint icon);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint ExtractIconW(nint instance, string file, uint iconIndex);

    [LibraryImport("user32.dll")]
    private static partial int DestroyIcon(nint icon);
}
