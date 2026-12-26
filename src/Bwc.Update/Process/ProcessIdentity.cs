using Bwc.Core;

namespace Bwc.Update;

/// <summary>
/// Whether this process runs elevated or at high integrity. The helper refuses to apply an update in that
/// state: %TEMP% staging is writable by medium-integrity processes, so an elevated helper could load a
/// planted file. Unknown is treated as elevated (fail closed).
/// </summary>
public static class ProcessIdentity
{
#if BWC_E2E
    /// <summary>"1" makes the E2E helper behave as elevated. Compiled only into the E2E flavor.</summary>
    public const string ForceElevatedVariable = "BWC_E2E_UPDATE_FORCE_ELEVATED";

#endif
    public static bool IsElevatedOrHighIntegrity()
    {
#if BWC_E2E
        // E2E flavor only: lets a test drive the elevated refusals of the real helper without a real elevated token. It
        // changes what the helper believes, never what it can do (HB4).
        if (Environment.GetEnvironmentVariable(ForceElevatedVariable) == "1")
        {
            return true;
        }
#endif
        return ElevationProbe.IsElevatedOrHighIntegrity();
    }
}
