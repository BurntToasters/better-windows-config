namespace Bwc.Core;

public static class ToolCatalog
{
    /// <summary>
    /// One tool. <paramref name="IconFile"/> is the icon file name under the app folder (AppContext.BaseDirectory).
    /// The guard in scripts/artifact-signing-selftest.js checks it against scripts/lib/tools.js.
    /// </summary>
    public sealed record Tool(string Id, string DisplayName, string ExeName, string Description, string IconFile);

    public static IReadOnlyList<Tool> Tools { get; } =
    [
        new("regedit", "Registry Editor", "BwcRegedit.exe", "Browse and edit the Windows registry.", "bwc-regedit.ico"),
        new("gpedit", "Local Group Policy Editor", "BwcGpedit.exe", "Browse and edit local group policy.", "bwc-gpo.ico"),
        new("services", "Services", "BwcServices.exe", "Manage Windows services.", "bwc-services.ico"),
        new("secpol", "Local Security Policy", "BwcSecpol.exe", "View and edit local security policy.", "bwc-secpol.ico"),
        new("taskschd", "Task Scheduler", "BwcTaskschd.exe", "Create and manage scheduled tasks.", "bwc-taskschd.ico"),
    ];
}
