#if BWC_E2E
using System.Text;
using Bwc.Core;
using Bwc.Gpo.AppLocker;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.AppLocker;

namespace Bwc.Secpol;

/// <summary>Creates AppLocker UI providers only for a fixed, run-confined sandbox and effective XML fixture.</summary>
internal static class E2ESecpolAppLockerFixtureProvider
{
    internal const string SandboxEnvironmentVariable = "BWC_E2E_SECPOL_APPLOCKER_SANDBOX_ROOT";
    internal const string EffectiveFixtureEnvironmentVariable = "BWC_E2E_SECPOL_APPLOCKER_EFFECTIVE_XML_PATH";
    private const long MaximumFixtureBytes = 16 * 1024 * 1024;

    internal static ISecurityPolicyProvider? CreateIfRequested()
    {
        string? sandboxPath = Environment.GetEnvironmentVariable(SandboxEnvironmentVariable);
        string? effectivePath = Environment.GetEnvironmentVariable(EffectiveFixtureEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(sandboxPath) && string.IsNullOrWhiteSpace(effectivePath))
        {
            return null;
        }

        string runRoot = Path.GetFullPath(AppPaths.BaseDirectory);
        string sandboxRoot = ValidateDirectChild(sandboxPath, runRoot, "sandbox-gpo", requireDirectory: true);
        string effectiveFixture = ValidateDirectChild(effectivePath, runRoot, "effective-policy.xml", requireDirectory: false);
        var policy = new SandboxGpoStorePolicy(
            sandboxRoot,
            runRoot,
            Path.Combine(runRoot, "gpo-backup"));
        return new AppLockerPolicyProvider(policy, effectiveReader: new EffectiveXmlReader(effectiveFixture));
    }

    private static string ValidateDirectChild(string? configuredPath, string runRoot, string expectedName, bool requireDirectory)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(configuredPath) || !Path.IsPathFullyQualified(configuredPath))
            {
                throw new ArgumentException("Both AppLocker fixture paths must be fully qualified.");
            }

            string fullPath = Path.GetFullPath(configuredPath);
            if (!string.Equals(Path.GetDirectoryName(fullPath), runRoot, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetFileName(fullPath), expectedName, StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException("The AppLocker fixture path does not match its fixed run-root child.");
            }

            if (requireDirectory ? !Directory.Exists(fullPath) : !File.Exists(fullPath))
            {
                throw new FileNotFoundException("The AppLocker fixture path is missing.");
            }

            if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(runRoot) & FileAttributes.ReparsePoint) != 0)
            {
                throw new UnauthorizedAccessException("AppLocker fixture paths cannot be reparse points.");
            }

            return fullPath;
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw FixtureError("ValidatePaths", "FixturePathRefused", error);
        }
    }

    private static SecurityPolicyException FixtureError(string operation, string code, Exception? inner = null) =>
        new(
            SecurityPolicyFamily.AppLocker,
            operation,
            null,
            new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, code),
            "The isolated AppLocker fixture was refused (" + code + ").",
            inner);

    private sealed class EffectiveXmlReader : IAppLockerEffectivePolicyReaderForE2E
    {
        private readonly string _path;

        public EffectiveXmlReader(string path) => _path = path;

        public string Read(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var info = new FileInfo(_path);
                if (!info.Exists || info.Length is <= 0 or > MaximumFixtureBytes ||
                    (info.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException("The effective AppLocker XML fixture is missing, too large or a reparse point.");
                }

                using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
                return reader.ReadToEnd();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                throw new AppLockerPolicyStoreException(
                    "ReadEffectiveFixture",
                    error is UnauthorizedAccessException ? "FixtureReadDenied" : "FixtureReadFailed",
                    error.Message,
                    error is UnauthorizedAccessException ? 5 : null,
                    error is UnauthorizedAccessException,
                    error);
            }
        }
    }
}
#endif
