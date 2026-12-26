using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Bwc.Gpo.Pol;
using Bwc.Gpo.Store;

namespace Bwc.E2E.Secpol;

/// <summary>Run-root-confined Registry.pol and independent effective SAFER fixtures.</summary>
internal static class SecpolSoftwareRestrictionFixture
{
    internal const string SandboxEnvironmentVariable = "BWC_E2E_SECPOL_SOFTWARE_RESTRICTION_SANDBOX_ROOT";
    internal const string EffectiveEnvironmentVariable = "BWC_E2E_SECPOL_SOFTWARE_RESTRICTION_EFFECTIVE_PATH";
    internal const string SaferKey = @"Software\Policies\Microsoft\Windows\Safer\CodeIdentifiers";
    internal const string RuleGuid = "07fdf663-6a54-438f-bb55-f0e61e9c83af";
    internal const string HashGuid = "4bf44011-a8f5-4ed2-b735-6fb47fc21f70";
    internal const string ZoneGuid = "941feff2-4fb4-48ed-b3b0-b4c18c5eaee0";
    internal const string RuleDescription = "Path rule sample";
    internal const string PathRuleKey = SaferKey + @"\0\Paths\{" + RuleGuid + "}";
    internal const string PathRuleVendorChildKey = PathRuleKey + @"\VendorData";
    internal const string HashRuleKey = SaferKey + @"\0\Hashes\{" + HashGuid + "}";
    internal const string ZoneRuleKey = SaferKey + @"\0\UrlZones\{" + ZoneGuid + "}";

    internal sealed record FixturePaths(
        string DataRoot,
        string GpoRoot,
        string RegistryPolPath,
        string EffectivePath,
        string OutsideRecordValue,
        string CertificateThumbprint);

    internal static FixturePaths Create(string dataRoot)
    {
        string root = Path.GetFullPath(dataRoot);
        string gpoRoot = Path.Combine(root, "sandbox-gpo");
        string policyPath = GpoFileNames.PolPath(gpoRoot, GpoSide.Machine);
        string effectivePath = Path.Combine(root, "effective-policy.json");
        Directory.CreateDirectory(Path.GetDirectoryName(policyPath)!);

        PolDocument document = PolDocument.Create();
        SetDword(document, SaferKey, "DefaultLevel", 0x00020000);
        SetDword(document, SaferKey, "TransparentEnabled", 1);
        SetDword(document, SaferKey, "PolicyScope", 0);
        SetDword(document, SaferKey, "AuthenticodeEnabled", 0);
        document.SetValue(SaferKey, "ExecutableTypes", PolValueType.MultiString, MultiString("EXE", "MSI", "PS1"));
        SetDword(document, PathRuleKey, "SaferFlags", 0);
        document.SetValue(PathRuleKey, "Description", PolValueType.String, StringData(RuleDescription));
        document.SetValue(PathRuleKey, "ItemData", PolValueType.ExpandString, StringData(@"%SYSTEM32%\NOTEPAD.EXE"));
        document.SetValue(PathRuleKey, "LastModified", PolValueType.QWord, BitConverter.GetBytes(0x01DEC9A4B07C0000L));
        document.SetValue(PathRuleKey, "VendorMetadata", PolValueType.Binary, [0x71, 0x00, 0xFF, 0x18]);
        document.SetValue(PathRuleVendorChildKey, "VendorChildMetadata", PolValueType.Binary, [0xA1, 0x00, 0xFE, 0x2B]);
        document.SetValue(HashRuleKey, "Description", PolValueType.String, StringData("Hash rule sample"));
        document.SetValue(HashRuleKey, "FriendlyName", PolValueType.String, StringData("sample.bin"));
        document.SetValue(HashRuleKey, "ItemData", PolValueType.Binary, Enumerable.Range(0, 16).Select(value => (byte)value).ToArray());
        document.SetValue(HashRuleKey, "ItemSize", PolValueType.QWord, BitConverter.GetBytes(42L));
        SetDword(document, HashRuleKey, "HashAlg", 32771);
        SetDword(document, HashRuleKey, "SaferFlags", 0);
        document.SetValue(ZoneRuleKey, "Description", PolValueType.String, StringData("Internet zone rule"));
        SetDword(document, ZoneRuleKey, "ItemData", 3);
        document.SetValue(ZoneRuleKey, "LastModified", PolValueType.QWord, BitConverter.GetBytes(0x01DEC9A4B07C0000L));
        SetDword(document, ZoneRuleKey, "SaferFlags", 0);
        const string unsupportedRuleKey = SaferKey + @"\0\UnknownRules\{5ce29a9b-4bcb-4a67-b37e-90f3f5a05167}";
        SetDword(document, unsupportedRuleKey, "VendorUnknownValue", 7);

        using RSA keyPair = RSA.Create(2048);
        var request = new CertificateRequest("CN=BWC SRP E2E Fixture", keyPair, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(10));
        string certificateThumbprint = certificate.Thumbprint;
        string certificateKey = $@"Software\Policies\Microsoft\SystemCertificates\TrustedPublisher\Certificates\{certificateThumbprint}";
        document.SetValue(certificateKey, "Blob", PolValueType.Binary, SerializeCertificateStoreElement(certificate.Export(X509ContentType.Cert)));

        const string outsideKey = @"Software\Policies\Bwc\PreservationProbe";
        const string outsideName = "DoNotRewrite";
        const string outsideValue = "kept-byte-for-byte";
        document.SetValue(outsideKey, outsideName, PolValueType.String, StringData(outsideValue));
        File.WriteAllBytes(policyPath, document.ToBytes());
        File.WriteAllText(effectivePath, """
            {
              "levels": [0, 131072, 262144],
              "transparentEnforcement": false,
              "defaultLevel": 262144,
              "evaluateUserScope": true,
              "scopeFlags": 0,
              "defaultLevelFlags": 0,
              "authenticodeEnabled": false
            }
            """, new UTF8Encoding(false));

        return new FixturePaths(root, gpoRoot, policyPath, effectivePath, outsideValue, certificateThumbprint);
    }

    internal static FixturePaths CreateAbsent(string dataRoot)
    {
        string root = Path.GetFullPath(dataRoot);
        string gpoRoot = Path.Combine(root, "sandbox-gpo");
        string policyPath = GpoFileNames.PolPath(gpoRoot, GpoSide.Machine);
        string effectivePath = Path.Combine(root, "effective-policy.json");
        Directory.CreateDirectory(Path.GetDirectoryName(policyPath)!);

        const string outsideKey = @"Software\Policies\Bwc\PreservationProbe";
        const string outsideName = "DoNotRewrite";
        const string outsideValue = "kept-byte-for-byte";
        PolDocument document = PolDocument.Create();
        document.SetValue(outsideKey, outsideName, PolValueType.String, StringData(outsideValue));
        File.WriteAllBytes(policyPath, document.ToBytes());
        File.WriteAllText(effectivePath, """
            {
              "levels": [0, 131072, 262144],
              "transparentEnforcement": true,
              "defaultLevel": 0,
              "evaluateUserScope": false,
              "scopeFlags": 7,
              "defaultLevelFlags": 1,
              "authenticodeEnabled": true
            }
            """, new UTF8Encoding(false));

        return new FixturePaths(root, gpoRoot, policyPath, effectivePath, outsideValue, string.Empty);
    }

    /// <summary>Changes the policy file as another program would, for example another administrator.</summary>
    internal static void Edit(string registryPolPath, Action<PolDocument> change)
    {
        PolDocument document = PolDocument.Parse(File.ReadAllBytes(registryPolPath));
        change(document);
        File.WriteAllBytes(registryPolPath, document.ToBytes());
    }

    /// <summary>Writes a path rule under any security level.</summary>
    internal static void AddPathRule(PolDocument document, uint level, string guid, string description, string path)
    {
        string key = $@"{SaferKey}\{level}\Paths\{{{guid}}}";
        document.SetValue(key, "Description", PolValueType.String, StringData(description));
        document.SetValue(key, "ItemData", PolValueType.String, StringData(path));
        document.SetValue(key, "LastModified", PolValueType.QWord, BitConverter.GetBytes(0x01DEC9A4B07C0000L));
        SetDword(document, key, "SaferFlags", 0);
    }

    /// <summary>Puts every value of a rule under another key, as a change of the level does.</summary>
    internal static void MoveRule(PolDocument document, string from, string to, string friendlyName)
    {
        foreach (PolRecord record in document.GetRecords(from).ToArray())
        {
            document.SetValue(to, record.ValueName, (PolValueType)record.Type, record.Data.ToArray());
        }

        document.RemoveKey(from);
        document.SetValue(to, "FriendlyName", PolValueType.String, StringData(friendlyName));
    }

    internal static string Text(PolDocument document, string key, string name) =>
        document.GetValue(key, name) is { } record ? Encoding.Unicode.GetString(record.Data.Span).TrimEnd('\0') : string.Empty;

    private static void SetDword(PolDocument document, string key, string name, uint value) =>
        document.SetValue(key, name, PolValueType.DWord, BitConverter.GetBytes(value));

    private static byte[] StringData(string value) => Encoding.Unicode.GetBytes(value + "\0");

    private static byte[] MultiString(params string[] values) => Encoding.Unicode.GetBytes(string.Join("\0", values) + "\0\0");

    private static byte[] SerializeCertificateStoreElement(byte[] encodedCertificate)
    {
        const uint AsnEncoding = 0x00000001;
        const uint Pkcs7Encoding = 0x00010000;
        const uint CreateNewStore = 0x00002000;
        const uint AddNew = 1;
        nint store = CertOpenStore((nint)2, AsnEncoding | Pkcs7Encoding, 0, CreateNewStore, 0);
        if (store == 0)
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "The in-memory certificate fixture store could not be opened.");
        }

        nint context = 0;
        try
        {
            if (!CertAddEncodedCertificateToStore(store, AsnEncoding | Pkcs7Encoding, encodedCertificate,
                    checked((uint)encodedCertificate.Length), AddNew, out context))
            {
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "The in-memory certificate fixture could not be added.");
            }

            uint bytes = 0;
            _ = CertSerializeCertificateStoreElement(context, 0, 0, ref bytes);
            if (bytes is 0 or > 1_048_576)
            {
                throw new InvalidDataException("Windows returned an invalid serialized certificate fixture size.");
            }

            nint buffer = Marshal.AllocHGlobal(checked((int)bytes));
            try
            {
                if (!CertSerializeCertificateStoreElement(context, 0, buffer, ref bytes))
                {
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "The in-memory certificate fixture could not be serialized.");
                }

                byte[] serialized = new byte[bytes];
                Marshal.Copy(buffer, serialized, 0, serialized.Length);
                return serialized;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            if (context != 0)
            {
                _ = CertFreeCertificateContext(context);
            }

            _ = CertCloseStore(store, 0);
        }
    }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CertOpenStore(nint provider, uint encoding, nint cryptProvider, uint flags, nint parameter);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CertAddEncodedCertificateToStore(
        nint store,
        uint encoding,
        byte[] encodedCertificate,
        uint encodedCertificateSize,
        uint disposition,
        out nint context);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CertSerializeCertificateStoreElement(nint context, uint flags, nint buffer, ref uint size);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CertFreeCertificateContext(nint context);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CertCloseStore(nint store, uint flags);
}
