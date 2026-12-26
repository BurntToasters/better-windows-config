using Bwc.Regedit.Controllers;

namespace Bwc.Regedit.Dialogs;

/// <summary>
/// Checks the selection and the process token for the commands that must refuse them. A remote
/// computer node is read-only in this version, so every command that would change the registry
/// checks <see cref="IsRemoteSelected"/> first. Elevation is read, never requested: the Registry
/// Editor does not self-elevate, and a restore that needs elevation is refused when it is not held.
/// </summary>
internal static class RegeditSelectionGuards
{
    /// <summary>True when the tree selection is a remote computer or one of its keys.</summary>
    public static bool IsRemoteSelected(RegeditContext context) =>
        context.Shell.TreeContent.SelectedNode?.RegistryPath is { Length: > 0 } displayPath &&
        displayPath.StartsWith(@"\\", StringComparison.Ordinal);

    /// <summary>True when this process runs with an elevated token. It never prompts for elevation.</summary>
    public static bool IsElevated() => Environment.IsPrivilegedProcess;
}
