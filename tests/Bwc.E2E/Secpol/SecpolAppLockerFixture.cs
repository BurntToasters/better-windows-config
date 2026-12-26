using System.Diagnostics;
using System.Text;
using System.Xml.Linq;

namespace Bwc.E2E.Secpol;

/// <summary>Run-root-confined AppLocker XML fixtures and a read-only native decision oracle.</summary>
internal static class SecpolAppLockerFixture
{
    internal const string SandboxRootEnvironmentVariable = "BWC_E2E_SECPOL_APPLOCKER_SANDBOX_ROOT";
    internal const string EffectiveXmlEnvironmentVariable = "BWC_E2E_SECPOL_APPLOCKER_EFFECTIVE_XML_PATH";
    internal const string SandboxPolicyRelativePath = Bwc.Gpo.AppLocker.AppLockerPolicyStore.SandboxPolicyRelativePath;

    private const string PublisherXml = """
        <AppLockerPolicy Version="1">
          <RuleCollection Type="Exe" EnforcementMode="NotConfigured">
            <FilePublisherRule Id="31bbbf90-2512-40a3-9fbf-d10f23596288" Name="Publisher sample" Description="Captured publisher condition" UserOrGroupSid="S-1-5-32-545" Action="Allow">
              <Conditions><FilePublisherCondition PublisherName="O=MICROSOFT CORPORATION, L=REDMOND, S=WASHINGTON, C=US" ProductName="MICROSOFT® WINDOWS® OPERATING SYSTEM" BinaryName="NOTEPAD.EXE"><BinaryVersionRange LowSection="10.0.26100.9818" HighSection="10.0.26100.9818" /></FilePublisherCondition></Conditions>
            </FilePublisherRule>
          </RuleCollection>
        </AppLockerPolicy>
        """;

    private const string PathXml = """
        <AppLockerPolicy Version="1">
          <RuleCollection Type="Exe" EnforcementMode="NotConfigured">
            <FilePathRule Id="07fdf663-6a54-438f-bb55-f0e61e9c83af" Name="Path sample" Description="Captured path condition" UserOrGroupSid="S-1-5-32-545" Action="Allow">
              <Conditions><FilePathCondition Path="%SYSTEM32%\NOTEPAD.EXE" /></Conditions>
            </FilePathRule>
          </RuleCollection>
        </AppLockerPolicy>
        """;

    private const string HashXml = """
        <AppLockerPolicy Version="1">
          <RuleCollection Type="Exe" EnforcementMode="NotConfigured">
            <FileHashRule Id="1978087a-130e-4b81-bcb6-f667ff56d4c9" Name="Hash sample" Description="Captured SHA256 condition" UserOrGroupSid="S-1-5-32-545" Action="Allow">
              <Conditions><FileHashCondition><FileHash Type="SHA256" Data="0x2C486E04288B873D7BFBB23043FD6F9969419135138C1E122BAB27C9CD31AEB1" SourceFileName="notepad.exe" SourceFileLength="360448" /></FileHashCondition></Conditions>
            </FileHashRule>
          </RuleCollection>
        </AppLockerPolicy>
        """;

    private const string PathWithHashExceptionXml = """
        <AppLockerPolicy Version="1">
          <RuleCollection Type="Exe" EnforcementMode="NotConfigured">
            <FilePathRule Id="07fdf663-6a54-438f-bb55-f0e61e9c83af" Name="Path with hash exception" Description="Captured path and hash exception" UserOrGroupSid="S-1-5-32-545" Action="Allow">
              <Conditions><FilePathCondition Path="%SYSTEM32%\NOTEPAD.EXE" /></Conditions>
              <Exceptions><FileHashCondition><FileHash Type="SHA256" Data="0x2C486E04288B873D7BFBB23043FD6F9969419135138C1E122BAB27C9CD31AEB1" SourceFileName="notepad.exe" SourceFileLength="360448" /></FileHashCondition></Exceptions>
            </FilePathRule>
          </RuleCollection>
        </AppLockerPolicy>
        """;

    private const string LocalSeedXml = """
        <AppLockerPolicy Version="1">
          <RuleCollection Type="Exe" EnforcementMode="NotConfigured">
            <FilePublisherRule Id="31bbbf90-2512-40a3-9fbf-d10f23596288" Name="Publisher sample" Description="Captured publisher condition" UserOrGroupSid="S-1-5-32-545" Action="Allow">
              <Conditions><FilePublisherCondition PublisherName="O=MICROSOFT CORPORATION, L=REDMOND, S=WASHINGTON, C=US" ProductName="MICROSOFT® WINDOWS® OPERATING SYSTEM" BinaryName="NOTEPAD.EXE"><BinaryVersionRange LowSection="10.0.26100.9818" HighSection="10.0.26100.9818" /></FilePublisherCondition></Conditions>
            </FilePublisherRule>
            <FilePathRule Id="07fdf663-6a54-438f-bb55-f0e61e9c83af" Name="Path sample" Description="Captured path condition" UserOrGroupSid="S-1-5-32-545" Action="Allow">
              <Conditions><FilePathCondition Path="%SYSTEM32%\NOTEPAD.EXE" /></Conditions>
              <Exceptions><FileHashCondition><FileHash Type="SHA256" Data="0x2C486E04288B873D7BFBB23043FD6F9969419135138C1E122BAB27C9CD31AEB1" SourceFileName="notepad.exe" SourceFileLength="360448" /></FileHashCondition></Exceptions>
            </FilePathRule>
            <FileHashRule Id="1978087a-130e-4b81-bcb6-f667ff56d4c9" Name="Hash sample" Description="Captured SHA256 condition" UserOrGroupSid="S-1-5-32-545" Action="Allow">
              <Conditions><FileHashCondition><FileHash Type="SHA256" Data="0x2C486E04288B873D7BFBB23043FD6F9969419135138C1E122BAB27C9CD31AEB1" SourceFileName="notepad.exe" SourceFileLength="360448" /></FileHashCondition></Conditions>
            </FileHashRule>
          </RuleCollection>
          <RuleCollection Type="Msi" EnforcementMode="AuditOnly" />
          <RuleCollection Type="Script" EnforcementMode="NotConfigured" />
          <RuleCollection Type="Appx" EnforcementMode="NotConfigured" />
          <RuleCollection Type="Dll" EnforcementMode="NotConfigured">
            <FilePathRule Id="1b2e2d61-26a0-4c5d-a93c-43da87631e8f" Name="Unshown DLL rule" Description="Preserve without a classic tree row" UserOrGroupSid="S-1-5-32-545" Action="Deny">
              <Conditions><FilePathCondition Path="C:\\Unshown\\*.dll" /></Conditions>
            </FilePathRule>
          </RuleCollection>
        </AppLockerPolicy>
        """;

    private const string EffectiveXml = """
        <AppLockerPolicy Version="1">
          <RuleCollection Type="Exe" EnforcementMode="AuditOnly" />
        </AppLockerPolicy>
        """;

    internal sealed record FixturePaths(string DataRoot, string GpoRoot, string PolicyXmlPath, string EffectiveXmlPath, string OracleRoot)
    {
        public IReadOnlyDictionary<string, string> Environment => new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Bwc.E2E.Harness.E2EConfig.DataRootEnvironmentVariable] = DataRoot,
            [SandboxRootEnvironmentVariable] = GpoRoot,
            [EffectiveXmlEnvironmentVariable] = EffectiveXmlPath,
        };
    }

    internal static FixturePaths Create(string dataRoot)
    {
        string root = Path.GetFullPath(dataRoot);
        string gpoRoot = Path.Combine(root, "sandbox-gpo");
        string policyPath = Path.Combine(gpoRoot, SandboxPolicyRelativePath);
        string effectivePath = Path.Combine(root, "effective-policy.xml");
        string oracleRoot = Path.Combine(root, "native-oracle");
        Directory.CreateDirectory(Path.GetDirectoryName(policyPath)!);
        Directory.CreateDirectory(oracleRoot);
        File.WriteAllText(policyPath, LocalSeedXml, new UTF8Encoding(false));
        File.WriteAllText(effectivePath, EffectiveXml, new UTF8Encoding(false));
        WriteOracle(oracleRoot, "Publisher.xml", PublisherXml);
        WriteOracle(oracleRoot, "Path.xml", PathXml);
        WriteOracle(oracleRoot, "Hash.xml", HashXml);
        WriteOracle(oracleRoot, "PathWithHashException.xml", PathWithHashExceptionXml);
        return new FixturePaths(root, gpoRoot, policyPath, effectivePath, oracleRoot);
    }

    /// <summary>Changes the local policy file as another program would, for example another administrator.</summary>
    internal static void Edit(string policyXmlPath, Action<XDocument> change)
    {
        XDocument document = XDocument.Load(policyXmlPath, LoadOptions.PreserveWhitespace);
        change(document);
        File.WriteAllText(policyXmlPath, document.ToString(SaveOptions.DisableFormatting), new UTF8Encoding(false));
    }

    internal static XElement? Rule(XDocument document, string idOrName) =>
        document.Descendants("RuleCollection").Elements().FirstOrDefault(rule =>
            (string?)rule.Attribute("Id") == idOrName || (string?)rule.Attribute("Name") == idOrName);

    internal static (bool Success, string Details) CheckNativeDecisions(string oracleRoot)
    {
        string system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        string powershell = Path.Combine(system32, "WindowsPowerShell", "v1.0", "powershell.exe");
        string module = Path.Combine(system32, "WindowsPowerShell", "v1.0", "Modules", "AppLocker", "AppLocker.psd1");
        if (!File.Exists(powershell) || !File.Exists(module))
        {
            return (false, "System32 Windows PowerShell or the inbox AppLocker module was unavailable.");
        }

        string notepad = Path.Combine(system32, "notepad.exe");
        string calculator = Path.Combine(system32, "calc.exe");
        if (!File.Exists(notepad) || !File.Exists(calculator))
        {
            return (false, "The captured native decision targets were not present.");
        }

        const string script = """
            $ErrorActionPreference = 'Stop'
            $module = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\Modules\AppLocker\AppLocker.psd1'
            Import-Module -Name $module -ErrorAction Stop
            $result = Test-AppLockerPolicy -XmlPolicy $env:BWC_TEST_POLICY -Path @($env:BWC_TEST_NOTEPAD, $env:BWC_TEST_CALCULATOR) -User 'S-1-5-32-545' -ErrorAction Stop
            foreach ($item in $result) { '{0}|{1}' -f $item.Path, $item.PolicyDecision }
            """;
        string encodedScript = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        string[][] cases =
        [
            ["Publisher.xml", "Allowed", "DeniedByDefault"],
            ["Path.xml", "Allowed", "DeniedByDefault"],
            ["Hash.xml", "Allowed", "DeniedByDefault"],
            ["PathWithHashException.xml", "DeniedByDefault", "DeniedByDefault"],
        ];
        var observed = new List<string>();
        bool success = true;
        foreach (string[] item in cases)
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo(powershell)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                },
            };
            process.StartInfo.ArgumentList.Add("-NoLogo");
            process.StartInfo.ArgumentList.Add("-NoProfile");
            process.StartInfo.ArgumentList.Add("-NonInteractive");
            process.StartInfo.ArgumentList.Add("-EncodedCommand");
            process.StartInfo.ArgumentList.Add(encodedScript);
            process.StartInfo.Environment["BWC_TEST_POLICY"] = Path.Combine(oracleRoot, item[0]);
            process.StartInfo.Environment["BWC_TEST_NOTEPAD"] = notepad;
            process.StartInfo.Environment["BWC_TEST_CALCULATOR"] = calculator;
            process.Start();
            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();
            string[] decisions = stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split('|').LastOrDefault() ?? string.Empty)
                .ToArray();
            bool match = process.ExitCode == 0 && decisions.Length == 2 &&
                decisions[0].Contains(item[1], StringComparison.OrdinalIgnoreCase) &&
                decisions[1].Contains(item[2], StringComparison.OrdinalIgnoreCase);
            success &= match;
            observed.Add($"{item[0]}: exit={process.ExitCode}, decisions=[{string.Join(", ", decisions)}], stderr='{stderr.Trim()}'");
        }

        return (success, string.Join("; ", observed));
    }

    private static void WriteOracle(string root, string name, string xml) =>
        File.WriteAllText(Path.Combine(root, name), xml, new UTF8Encoding(false));
}
