using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bwc.Gpo.Store;

namespace Bwc.E2E.Secpol;

/// <summary>Creates a Local GPO fixture and public-only recovery-certificate inputs below the per-test data root.</summary>
internal static class SecpolPublicKeyFixture
{
    internal const string SandboxEnvironmentVariable = "BWC_E2E_SECPOL_PUBLIC_KEY_SANDBOX_ROOT";

    internal sealed record Paths(string DataRoot, string GpoRoot, string RecoveryCertificatePath, string RegistryPolPath)
    {
        internal IReadOnlyDictionary<string, string> Environment() =>
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [SandboxEnvironmentVariable] = GpoRoot,
            };
    }

    internal static Paths Create(string dataRoot)
    {
        string root = Path.GetFullPath(dataRoot);
        Directory.CreateDirectory(root);
        string gpoRoot = Path.Combine(root, "sandbox-gpo");
        Directory.CreateDirectory(gpoRoot);
        var policy = new SandboxGpoStorePolicy(gpoRoot, root, Path.Combine(root, "sandbox-backups"));
        _ = new GpoStore(policy).Open();

        string certificatePath = WriteRecoveryCertificate(
            root,
            "recovery-agent.cer",
            "UI Fixture",
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(10));

        return new Paths(root, gpoRoot, certificatePath, GpoFileNames.PolPath(gpoRoot, GpoSide.Machine));
    }

    internal static string CreateExpiredRecoveryCertificate(string dataRoot) =>
        WriteRecoveryCertificate(
            Path.GetFullPath(dataRoot),
            "expired-recovery-agent.cer",
            "Expired UI Fixture",
            DateTimeOffset.UtcNow.AddDays(-30),
            DateTimeOffset.UtcNow.AddDays(-10));

    internal static string CreateFutureRecoveryCertificate(string dataRoot) =>
        WriteRecoveryCertificate(
            Path.GetFullPath(dataRoot),
            "future-recovery-agent.cer",
            "Future UI Fixture",
            DateTimeOffset.UtcNow.AddDays(10),
            DateTimeOffset.UtcNow.AddDays(30));

    private static string WriteRecoveryCertificate(
        string root,
        string fileName,
        string label,
        DateTimeOffset notBefore,
        DateTimeOffset notAfter)
    {
        string path = Path.Combine(root, fileName);
        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest("CN=BWC Public Key " + label, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var usages = new OidCollection { new Oid("1.3.6.1.4.1.311.10.3.4.1") };
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(usages, critical: true));
        using X509Certificate2 certificate = request.CreateSelfSigned(notBefore, notAfter);
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Cert));
        return path;
    }

    internal static string Hash(string path) => File.Exists(path)
        ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))
        : "absent";
}
