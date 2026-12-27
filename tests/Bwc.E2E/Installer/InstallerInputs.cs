namespace Bwc.E2E.Installer;

/// <summary>
/// What scripts/test-installer-e2e.js passes to the installer tests through the environment, including B's publish folder
/// for a byte-for-byte inventory check of overlapping setups. Without <see cref="GateVariable"/> set to "1" the tests are
/// Inconclusive, so the normal E2E run never installs.
/// </summary>
internal sealed record InstallerInputs(
    string InstallerA,
    string InstallerB,
    string VersionA,
    string VersionB,
    string PublishB,
    string ResultPath,
    string ResultRunId,
    string? OldInstaller = null,
    string? OldVersion = null,
    string? OldTwoToolInstaller = null,
    string? OldTwoToolVersion = null,
    string? OldThreeToolInstaller = null,
    string? OldThreeToolVersion = null,
    string? OldFourToolInstaller = null,
    string? OldFourToolVersion = null)
{
    public const string GateVariable = "BWC_INSTALLER_TEST";
    public const string InstallerAVariable = "BWC_INSTALLER_A";
    public const string InstallerBVariable = "BWC_INSTALLER_B";
    public const string VersionAVariable = "BWC_INSTALLER_VERSION_A";
    public const string VersionBVariable = "BWC_INSTALLER_VERSION_B";
    public const string PublishBVariable = "BWC_INSTALLER_PUBLISH_B";
    public const string ResultPathVariable = "BWC_INSTALLER_RESULT";
    public const string ResultRunIdVariable = "BWC_INSTALLER_RESULT_RUN_ID";

    /// <summary>The 0.1.x layout setup (no Gpedit or Services, two shortcuts), built by the driver.</summary>
    public const string OldInstallerVariable = "BWC_INSTALLER_OLD";
    public const string OldVersionVariable = "BWC_INSTALLER_VERSION_OLD";

    /// <summary>The two-tool 0.2.x layout (no BwcServices.exe or Services shortcut), built by the driver.</summary>
    public const string OldTwoToolInstallerVariable = "BWC_INSTALLER_OLD_TWO_TOOL";
    public const string OldTwoToolVersionVariable = "BWC_INSTALLER_VERSION_OLD_TWO_TOOL";

    /// <summary>The three-tool 0.3.0 layout (no Secpol app or shortcut), built by the driver.</summary>
    public const string OldThreeToolInstallerVariable = "BWC_INSTALLER_OLD_THREE_TOOL";
    public const string OldThreeToolVersionVariable = "BWC_INSTALLER_VERSION_OLD_THREE_TOOL";

    /// <summary>The four-tool 0.4.2 layout (no Task Scheduler app or shortcut), built by the driver.</summary>
    public const string OldFourToolInstallerVariable = "BWC_INSTALLER_OLD_FOUR_TOOL";
    public const string OldFourToolVersionVariable = "BWC_INSTALLER_VERSION_OLD_FOUR_TOOL";

    /// <summary>The inputs, or null when the driver did not start this run.</summary>
    public static InstallerInputs? TryRead()
    {
        if (Environment.GetEnvironmentVariable(GateVariable) != "1")
        {
            return null;
        }

        string? oldInstaller = Environment.GetEnvironmentVariable(OldInstallerVariable);
        string? oldVersion = Environment.GetEnvironmentVariable(OldVersionVariable);
        string? oldTwoToolInstaller = Environment.GetEnvironmentVariable(OldTwoToolInstallerVariable);
        string? oldTwoToolVersion = Environment.GetEnvironmentVariable(OldTwoToolVersionVariable);
        string? oldThreeToolInstaller = Environment.GetEnvironmentVariable(OldThreeToolInstallerVariable);
        string? oldThreeToolVersion = Environment.GetEnvironmentVariable(OldThreeToolVersionVariable);
        string? oldFourToolInstaller = Environment.GetEnvironmentVariable(OldFourToolInstallerVariable);
        string? oldFourToolVersion = Environment.GetEnvironmentVariable(OldFourToolVersionVariable);
        if (string.IsNullOrWhiteSpace(oldInstaller) != string.IsNullOrWhiteSpace(oldVersion))
        {
            throw new InvalidOperationException($"{OldInstallerVariable} and {OldVersionVariable} must be set together. Run scripts/test-installer-e2e.js.");
        }

        if (string.IsNullOrWhiteSpace(oldTwoToolInstaller) != string.IsNullOrWhiteSpace(oldTwoToolVersion))
        {
            throw new InvalidOperationException($"{OldTwoToolInstallerVariable} and {OldTwoToolVersionVariable} must be set together. Run scripts/test-installer-e2e.js.");
        }

        if (string.IsNullOrWhiteSpace(oldThreeToolInstaller) != string.IsNullOrWhiteSpace(oldThreeToolVersion))
        {
            throw new InvalidOperationException($"{OldThreeToolInstallerVariable} and {OldThreeToolVersionVariable} must be set together. Run scripts/test-installer-e2e.js.");
        }

        if (string.IsNullOrWhiteSpace(oldFourToolInstaller) != string.IsNullOrWhiteSpace(oldFourToolVersion))
        {
            throw new InvalidOperationException($"{OldFourToolInstallerVariable} and {OldFourToolVersionVariable} must be set together. Run scripts/test-installer-e2e.js.");
        }

        return new InstallerInputs(
            Required(InstallerAVariable),
            Required(InstallerBVariable),
            Required(VersionAVariable),
            Required(VersionBVariable),
            Required(PublishBVariable),
            Required(ResultPathVariable),
            Required(ResultRunIdVariable),
            string.IsNullOrWhiteSpace(oldInstaller) ? null : oldInstaller,
            string.IsNullOrWhiteSpace(oldVersion) ? null : oldVersion,
            string.IsNullOrWhiteSpace(oldTwoToolInstaller) ? null : oldTwoToolInstaller,
            string.IsNullOrWhiteSpace(oldTwoToolVersion) ? null : oldTwoToolVersion,
            string.IsNullOrWhiteSpace(oldThreeToolInstaller) ? null : oldThreeToolInstaller,
            string.IsNullOrWhiteSpace(oldThreeToolVersion) ? null : oldThreeToolVersion,
            string.IsNullOrWhiteSpace(oldFourToolInstaller) ? null : oldFourToolInstaller,
            string.IsNullOrWhiteSpace(oldFourToolVersion) ? null : oldFourToolVersion);
    }

    private static string Required(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"{name} is not set. Run scripts/test-installer-e2e.js.");
        }

        return value;
    }
}
