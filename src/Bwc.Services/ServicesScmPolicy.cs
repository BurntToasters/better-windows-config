using Bwc.Core;
using Bwc.Scm;

namespace Bwc.Services;

/// <summary>Creates the write policy used by the Services view's manager.</summary>
public static class ServicesScmPolicy
{
#if BWC_E2E
    private const string RunIdEnvironmentVariable = "BWC_E2E_SCM_RUN_ID";
    private const string SeedEnvironmentVariable = "BWC_E2E_SCM_FAKE";
    private const string JournalEnvironmentVariable = "BWC_E2E_SCM_JOURNAL";
#endif

    /// <summary>
    /// E2E writes are limited to a local seeded run fixture. If its run id or files are absent or outside the app's
    /// isolated data root, writes are denied. Ship delegates to the engine's shipping policy.
    /// </summary>
    public static IScmWritePolicy Create()
    {
#if BWC_E2E
        string? runId = Environment.GetEnvironmentVariable(RunIdEnvironmentVariable);
        string? seedPath = Environment.GetEnvironmentVariable(SeedEnvironmentVariable);
        string? journalPath = Environment.GetEnvironmentVariable(JournalEnvironmentVariable);
        if (runId is not null && IsRunFixtureFile(seedPath) && IsRunFixtureFile(journalPath))
        {
            try
            {
                return new SandboxScmWritePolicy(runId);
            }
            catch (ArgumentException)
            {
                // A malformed run id cannot widen the E2E write policy.
            }
        }

        return new DenyAllScmWritePolicy();
#else
        return new ShippingScmWritePolicy();
#endif
    }

#if BWC_E2E
    private static bool IsRunFixtureFile(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate) || !Path.IsPathFullyQualified(candidate) || !File.Exists(candidate))
        {
            return false;
        }

        try
        {
            string root = Path.GetFullPath(AppPaths.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            string path = Path.GetFullPath(candidate);
            return path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }
#endif
}
