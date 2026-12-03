namespace Bwc.Oracle.Capture.Services.Session;

// Synthetic, redacted configuration shape used by the sandbox acceptance harness only.
internal sealed record ServiceConfiguration(
    string Name,
    string DisplayName,
    string BinaryPathSha256,
    string StartMode,
    string StartName,
    string ServiceType,
    string Description,
    string DesktopInteract,
    string ErrorControl,
    string LoadOrderGroup,
    string Dependencies);

internal sealed class OwnedService
{
    public string Name { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string BinaryPathSha256 { get; set; } = string.Empty;
}

internal sealed class ServicesRefusal : Exception
{
    internal ServicesRefusal(string message) : base(message) { }
}

internal sealed class ServicesRestoreException : Exception
{
    internal ServicesRestoreException(IReadOnlyList<string> errors)
        : base("restore FAILED, the manifest was kept. Fix the cause and run `services restore` again:\n  " + string.Join("\n  ", errors))
    {
        Errors = errors;
    }

    internal IReadOnlyList<string> Errors { get; }
}

internal sealed class RestoreResult
{
    internal bool NothingToRestore { get; set; }
    internal List<string> Errors { get; } = new();
    internal bool Ok => Errors.Count == 0;
}
