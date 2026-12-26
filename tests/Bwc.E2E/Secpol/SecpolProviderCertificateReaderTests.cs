#if BWC_E2E
using System.Reflection;
using Bwc.E2E.Harness;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.PublicKey;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>
/// The PowerShell child that reads the client certificate policy. It can hold an administrator token, so it must take
/// its commands from the system directory only (docs/failure-modes/secpol-public-key-policies.md, P40 to P42).
/// </summary>
[TestClass]
public sealed class SecpolProviderCertificateReaderTests
{
    private const string MarkerVariable = "BWC_E2E_MODULE_MARKER";

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolProvider_CertificateReaderLoadsOnlySystemModules()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string root = GuiGate.Config.DataRootFor("secpol-provider-module-search");
        string modules = Path.Combine(root, "Modules");
        string marker = Path.Combine(root, "loaded.txt");
        Plant(modules, "PKI", "Get-CertificateAutoEnrollmentPolicy", "Get-CertificateEnrollmentPolicyServer");
        Plant(modules, "Microsoft.PowerShell.Utility", "ConvertTo-Json");

        PublicKeyPkiReadSnapshot snapshot;
        string?[] before = [Variable("PSModulePath"), Variable("PSExecutionPolicyPreference"), Variable(MarkerVariable)];
        try
        {
            Environment.SetEnvironmentVariable("PSModulePath", modules + ";" + before[0]);
            Environment.SetEnvironmentVariable("PSExecutionPolicyPreference", "Bypass");
            Environment.SetEnvironmentVariable(MarkerVariable, marker);
            object reader = Activator.CreateInstance(ReaderType, nonPublic: true)!;
            snapshot = (PublicKeyPkiReadSnapshot)ReaderType.GetMethod("Read")!.Invoke(reader, [CancellationToken.None])!;
        }
        finally
        {
            Environment.SetEnvironmentVariable("PSModulePath", before[0]);
            Environment.SetEnvironmentVariable("PSExecutionPolicyPreference", before[1]);
            Environment.SetEnvironmentVariable(MarkerVariable, before[2]);
        }

        string loaded = File.Exists(marker) ? string.Join(",", File.ReadAllLines(marker)) : "none";
        E2EResults.Record("secpol.provider.certificate-reader.no-foreign-module", loaded == "none", $"Planted modules that ran: {loaded}.");
        E2EResults.Record(
            "secpol.provider.certificate-reader.system-module-answers",
            snapshot.LocalAutoEnrollment.Succeeded && snapshot.LocalAutoEnrollment.PolicyState is "NotConfigured" or "Enabled" or "Disabled",
            $"Local auto-enrollment read succeeded={snapshot.LocalAutoEnrollment.Succeeded}; state={snapshot.LocalAutoEnrollment.PolicyState}; failure={snapshot.LocalAutoEnrollment.Failure?.Code ?? "none"}.");
        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "The certificate policy reader used a module outside the system directory.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolProvider_CertificateReaderKeepsNonAsciiText()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        MethodInfo run = ReaderType.GetMethod("RunPowerShell", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingMethodException(ReaderType.FullName, "RunPowerShell");
        var text = (string)run.Invoke(null, ["[string][char]0xFC + [char]0x65E5 + [char]0x4E2D", CancellationToken.None])!;
        E2EResults.Record(
            "secpol.provider.certificate-reader.non-ascii-text",
            text == "\u00FC\u65E5\u4E2D",
            $"Received code units: {string.Join(" ", text.Select(character => ((int)character).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)))}.");
        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "Text from the certificate policy reader was damaged.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_UnknownAutoEnrollmentStateStaysUnknown()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SandboxGpoStorePolicy policy = SecpolProviderSandbox.Create("provider-certificate-unknown-state");
        var provider = new PublicKeyPolicyProvider(policy, effectiveReader: new UnknownStateReader());
        SecurityPolicyFamilySnapshot snapshot = await SecpolProviderSandbox.ReadAsync(provider);
        SecurityPolicyEntryReadOutcome state = SecpolProviderSandbox.Find(snapshot, PublicKeyPolicyProvider.AutoEnrollmentPolicyStateEntryId);
        E2EResults.Record(
            "secpol.provider.public-key.unknown-state-stays-unknown",
            state.Entry is { Configured.Value: null, Effective.Availability: SecurityPolicyEffectiveValueAvailability.Unknown },
            SecpolProviderSandbox.Describe(state));
        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "An unknown auto-enrollment state was shown as an empty value.");
    }

    private static Type ReaderType =>
        typeof(PublicKeyPolicyProvider).Assembly.GetType("Bwc.SecurityPolicy.PublicKey.PkiClientNativeReader", throwOnError: true)!;

    private static string? Variable(string name) => Environment.GetEnvironmentVariable(name);

    private static void Plant(string modules, string name, params string[] commands)
    {
        string folder = Directory.CreateDirectory(Path.Combine(modules, name)).FullName;
        string functions = string.Join("\r\n", commands.Select(command => $"function {command} {{ }}"));
        File.WriteAllText(
            Path.Combine(folder, name + ".psm1"),
            $"[IO.File]::AppendAllText($env:{MarkerVariable}, '{name}' + [Environment]::NewLine)\r\n{functions}\r\nExport-ModuleMember -Function {string.Join(", ", commands)}\r\n");
    }

    private sealed class UnknownStateReader : IPublicKeyEffectiveReaderForE2E
    {
        public PublicKeyPkiReadSnapshot Read(CancellationToken cancellationToken) => new(
            new PublicKeyAutoEnrollmentScopeRead("Local", true, "Suspended", true, true, false, 25, []),
            new PublicKeyAutoEnrollmentScopeRead("Applied", true, "Suspended", true, true, false, 25, []),
            new PublicKeyEnrollmentPolicyServerScopeRead("ConfiguredByYou", true, []),
            new PublicKeyEnrollmentPolicyServerScopeRead("Applied", true, []),
            new PublicKeyEnrollmentPolicyServerScopeRead("All", true, []));
    }
}
#endif
