#if BWC_E2E
using System.Collections.Immutable;
using Bwc.Core;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.PublicKey;

namespace Bwc.Secpol;

/// <summary>Creates the Public Key provider only for a fixed sandbox rooted under the E2E data directory.</summary>
internal static class E2ESecpolPublicKeyFixtureProvider
{
    internal const string SandboxEnvironmentVariable = "BWC_E2E_SECPOL_PUBLIC_KEY_SANDBOX_ROOT";

    internal static ISecurityPolicyProvider? CreateIfRequested()
    {
        string? configuredRoot = Environment.GetEnvironmentVariable(SandboxEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(configuredRoot))
        {
            return null;
        }

        string runRoot = Path.GetFullPath(AppPaths.BaseDirectory);
        string sandboxRoot = ValidateDirectChild(configuredRoot, runRoot, "sandbox-gpo", requireDirectory: true);
        if (string.Equals(sandboxRoot, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "GroupPolicy"), StringComparison.OrdinalIgnoreCase))
        {
            throw FixtureError("ValidatePaths", "SystemGpoRefused");
        }

        if ((File.GetAttributes(runRoot) & FileAttributes.ReparsePoint) != 0)
        {
            throw FixtureError("ValidatePaths", "RunRootReparsePointRefused");
        }

        var sandbox = new SandboxGpoStorePolicy(
            sandboxRoot,
            runRoot,
            Path.Combine(runRoot, "public-key-policy-backups"));
        return new PublicKeyPolicyProvider(sandbox, effectiveReader: EmptyPkiClientReader.Instance);
    }

    private static string ValidateDirectChild(string? configuredPath, string runRoot, string expectedName, bool requireDirectory)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(configuredPath) || !Path.IsPathFullyQualified(configuredPath))
            {
                throw new ArgumentException("A Public Key fixture path must be fully qualified.");
            }

            string fullPath = Path.GetFullPath(configuredPath);
            if (!string.Equals(Path.GetDirectoryName(fullPath), runRoot, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetFileName(fullPath), expectedName, StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException("A Public Key fixture path is not its fixed child of the E2E data root.");
            }

            if (requireDirectory ? !Directory.Exists(fullPath) : !File.Exists(fullPath))
            {
                throw new FileNotFoundException("A Public Key fixture path is missing.");
            }

            if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
            {
                throw new UnauthorizedAccessException("Public Key fixture paths cannot be reparse points.");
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
            SecurityPolicyFamily.PublicKey,
            operation,
            null,
            new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, code),
            "The isolated Public Key fixture was refused (" + code + ").",
            inner);

    private sealed class EmptyPkiClientReader : IPublicKeyEffectiveReaderForE2E
    {
        public static EmptyPkiClientReader Instance { get; } = new();

        public PublicKeyPkiReadSnapshot Read(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new PublicKeyPkiReadSnapshot(
                new PublicKeyAutoEnrollmentScopeRead("Local", true, "NotConfigured", StoreNames: ImmutableArray<string>.Empty),
                new PublicKeyAutoEnrollmentScopeRead("Applied", true, "NotConfigured", StoreNames: ImmutableArray<string>.Empty),
                new PublicKeyEnrollmentPolicyServerScopeRead("ConfiguredByYou", true, ImmutableArray<string>.Empty),
                new PublicKeyEnrollmentPolicyServerScopeRead("Applied", true, ImmutableArray<string>.Empty),
                new PublicKeyEnrollmentPolicyServerScopeRead("All", true, ImmutableArray<string>.Empty));
        }
    }
}
#endif
