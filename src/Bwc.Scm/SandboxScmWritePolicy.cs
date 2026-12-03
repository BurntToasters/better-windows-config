#if BWC_E2E
using System.Text.RegularExpressions;

namespace Bwc.Scm;

public sealed class SandboxScmWritePolicy : IScmWritePolicy
{
    private const int ErrorAccessDenied = 5;
    private static readonly Regex RunIdPattern = new(@"\A[0-9]{8}T[0-9]{6}Z-[0-9A-Fa-f]{8}\z", RegexOptions.CultureInvariant);
    private readonly Regex _serviceNamePattern;
    private readonly string _localComputerName = Environment.MachineName;

    public SandboxScmWritePolicy(string runId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        if (!RunIdPattern.IsMatch(runId))
        {
            throw new ArgumentException("The E2E run identifier is invalid.", nameof(runId));
        }

        _serviceNamePattern = new Regex(
            $"\\A[Bb][Ww][Cc][Ee]2[Ee]-{ToAsciiCaseInsensitivePattern(runId)}-[0-9]+\\z",
            RegexOptions.CultureInvariant);
    }

    public void DemandAllowed(ScmWriteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Operation == ScmWriteOperation.GrantLogonRight
            || !IsLocalComputer(request.ComputerName)
            || string.IsNullOrEmpty(request.ServiceName)
            || !_serviceNamePattern.IsMatch(request.ServiceName)
            || !Enum.IsDefined(request.Operation))
        {
            throw new ScmException(request.Operation.ToString(), ErrorAccessDenied);
        }
    }

    private bool IsLocalComputer(string? computerName)
    {
        if (computerName is null or "" or ".")
        {
            return true;
        }

        return computerName.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || computerName.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || computerName.Equals("::1", StringComparison.OrdinalIgnoreCase)
            || computerName.Equals("[::1]", StringComparison.OrdinalIgnoreCase)
            || computerName.Equals(_localComputerName, StringComparison.OrdinalIgnoreCase);
    }

    private static string ToAsciiCaseInsensitivePattern(string value)
    {
        return string.Concat(value.Select(character =>
            character is >= 'A' and <= 'Z' or >= 'a' and <= 'z'
                ? $"[{char.ToLowerInvariant(character)}{char.ToUpperInvariant(character)}]"
                : Regex.Escape(character.ToString())));
    }
}
#endif
