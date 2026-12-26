namespace Bwc.Scm;

/// <summary>The exit codes of a service that ended while it should start, pause or resume.</summary>
public sealed record ServiceExit(int Win32ExitCode, int ServiceSpecificExitCode)
{
    internal const int ErrorServiceSpecificError = 1066;

    /// <summary>The service stopped without an error, for example because it had nothing to do.</summary>
    public bool EndedNormally => Win32ExitCode == 0;

    /// <summary>The code that only the service defines, or null. Windows ignores the number without error 1066.</summary>
    public int? SpecificCode => Win32ExitCode == ErrorServiceSpecificError ? ServiceSpecificExitCode : null;
}
