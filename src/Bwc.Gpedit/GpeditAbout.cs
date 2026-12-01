using System.Reflection;
using Bwc.UI.Dialogs;

namespace Bwc.Gpedit;

/// <summary>
/// The Help command of the editor. It shows the native About box with the product, the version and the copyright, as the
/// Registry Editor's Help does (declared difference DIFF-006 in docs/parity/gpedit-audit.md).
/// </summary>
internal static class GpeditAbout
{
    /// <summary>Shows the box owned by <paramref name="owner"/>. Returns false when the call failed.</summary>
    internal static bool Show(nint owner, string applicationName, string executablePath)
    {
        Assembly assembly = Assembly.GetEntryAssembly() ?? typeof(GpeditAbout).Assembly;
        return ShellAboutBox.Show(owner, applicationName, BuildText(assembly), executablePath, "Local Group Policy Editor");
    }

    /// <summary>The lines under the title: product, version and copyright.</summary>
    internal static string BuildText(Assembly assembly) =>
        ShellAboutBox.BuildText(
            assembly,
            () => GpeditStrings.Commands("GpeditAboutVersion"),
            () => GpeditStrings.Commands("GpeditAboutVersionUnknown"));
}
