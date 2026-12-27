#if BWC_E2E
using System.Text.RegularExpressions;

namespace Bwc.TaskScheduler;

/// <summary>
/// The policy of the E2E build: only this computer, only the folder of one test run, and no password
/// (docs/failure-modes/taskschd-engine.md, E3 and E4).
/// </summary>
public sealed partial class SandboxTaskWritePolicy : ITaskWritePolicy
{
    private readonly string _folder;

    public SandboxTaskWritePolicy(string runId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        if (!RunId().IsMatch(runId))
        {
            throw new ArgumentException("The E2E run identifier is invalid.", nameof(runId));
        }

        _folder = "BwcE2E-" + runId;
    }

    public void DemandAllowed(TaskWriteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ComputerName is not null
            || request.HasPassword
            || request.Operation == TaskWriteOperation.SetHistory
            || !Enum.IsDefined(request.Operation)
            || !IsInFolder(request.Path))
        {
            throw DenyAllTaskWritePolicy.Refuse(request);
        }
    }

    private bool IsInFolder(string path)
    {
        string[] parts = path.Split('\\');
        return parts.Length >= 2
            && parts[0].Length == 0
            && string.Equals(parts[1], _folder, StringComparison.OrdinalIgnoreCase)
            && parts.Skip(2).All(part => part.Length > 0 && part is not ("." or "..") && !part.Contains('/'));
    }

    [GeneratedRegex(@"\A[0-9]{8}T[0-9]{6}Z-[0-9A-Fa-f]{8}\z", RegexOptions.CultureInvariant)]
    private static partial Regex RunId();
}
#endif
