using System.Diagnostics;
using System.Text;
using Bwc.Gpo.Store;

namespace Bwc.Gpo.AppLocker;

/// <summary>The two native local-policy calls the store makes. Tests replace them with a fake.</summary>
internal interface IAppLockerNativeLocal
{
    string ReadLocal(CancellationToken cancellationToken);

    void SetLocal(string policyXmlPath, CancellationToken cancellationToken);
}

/// <summary>The shipping native calls: the inbox AppLocker cmdlets run in a child PowerShell process.</summary>
internal sealed class AppLockerNativeLocalProcess : IAppLockerNativeLocal
{
    public static readonly AppLockerNativeLocalProcess Instance = new();

    public string ReadLocal(CancellationToken cancellationToken) => AppLockerNativePolicyProcess.ReadLocal(cancellationToken);

    public void SetLocal(string policyXmlPath, CancellationToken cancellationToken) =>
        AppLockerNativePolicyProcess.SetLocal(policyXmlPath, cancellationToken);
}

internal static class AppLockerNativePolicyProcess
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    // Windows PowerShell searches the user's Documents folder for modules before System32, and this child can hold an
    // administrator token. powershell.exe adds that folder itself, so only the script can take it out of the search.
    // SystemRoot is not used, because a user variable can change it.
    private const string SystemModulesOnly =
        @"$env:PSModulePath = [Environment]::SystemDirectory + '\WindowsPowerShell\v1.0\Modules'" + "\n";

    private const string ReadLocalScript = """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        [Console]::InputEncoding = [System.Text.UTF8Encoding]::new($false)
        [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
        try {
          $module = [IO.Path]::GetFullPath($env:BWC_APPLOCKER_MODULE_PATH)
          $expected = [IO.Path]::Combine([Environment]::SystemDirectory, 'WindowsPowerShell\v1.0\Modules\AppLocker\AppLocker.psd1')
          if (-not [String]::Equals($module, $expected, [StringComparison]::OrdinalIgnoreCase) -or -not [IO.File]::Exists($module)) { throw 'The inbox AppLocker module path is unavailable.' }
          Import-Module -Name $module -ErrorAction Stop
          $xml = Get-AppLockerPolicy -Local -Xml -ErrorAction Stop
          if ([String]::IsNullOrWhiteSpace($xml)) { throw 'Get-AppLockerPolicy -Local returned no XML.' }
          [Console]::Out.WriteLine($env:BWC_APPLOCKER_XML_START_MARKER)
          [Console]::Out.Write($xml)
          [Console]::Out.WriteLine()
          [Console]::Out.WriteLine($env:BWC_APPLOCKER_XML_END_MARKER)
        } catch {
          [Console]::Error.WriteLine(('BWC_HRESULT=0x{0:X8}' -f $_.Exception.HResult))
          [Console]::Error.WriteLine($_.ToString())
          exit 31
        }
        """;

    private const string ReadEffectiveScript = """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        [Console]::InputEncoding = [System.Text.UTF8Encoding]::new($false)
        [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
        try {
          $module = [IO.Path]::GetFullPath($env:BWC_APPLOCKER_MODULE_PATH)
          $expected = [IO.Path]::Combine([Environment]::SystemDirectory, 'WindowsPowerShell\v1.0\Modules\AppLocker\AppLocker.psd1')
          if (-not [String]::Equals($module, $expected, [StringComparison]::OrdinalIgnoreCase) -or -not [IO.File]::Exists($module)) { throw 'The inbox AppLocker module path is unavailable.' }
          Import-Module -Name $module -ErrorAction Stop
          $xml = Get-AppLockerPolicy -Effective -Xml -ErrorAction Stop
          if ([String]::IsNullOrWhiteSpace($xml)) { throw 'Get-AppLockerPolicy -Effective returned no XML.' }
          [Console]::Out.WriteLine($env:BWC_APPLOCKER_XML_START_MARKER)
          [Console]::Out.Write($xml)
          [Console]::Out.WriteLine()
          [Console]::Out.WriteLine($env:BWC_APPLOCKER_XML_END_MARKER)
        } catch {
          [Console]::Error.WriteLine(('BWC_HRESULT=0x{0:X8}' -f $_.Exception.HResult))
          [Console]::Error.WriteLine($_.ToString())
          exit 31
        }
        """;

    private const string SetLocalScript = """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        [Console]::InputEncoding = [System.Text.UTF8Encoding]::new($false)
        [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
        try {
          $module = [IO.Path]::GetFullPath($env:BWC_APPLOCKER_MODULE_PATH)
          $expectedModule = [IO.Path]::Combine([Environment]::SystemDirectory, 'WindowsPowerShell\v1.0\Modules\AppLocker\AppLocker.psd1')
          if (-not [String]::Equals($module, $expectedModule, [StringComparison]::OrdinalIgnoreCase) -or -not [IO.File]::Exists($module)) { throw 'The inbox AppLocker module path is unavailable.' }
          $policyPath = [IO.Path]::GetFullPath($env:BWC_APPLOCKER_POLICY_PATH)
          $expectedRoot = [IO.Path]::Combine([Environment]::SystemDirectory, 'GroupPolicy\Machine\Microsoft\Windows NT\AppLocker')
          $prefix = $expectedRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
          if (-not $policyPath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -or -not $policyPath.EndsWith('.xml', [StringComparison]::OrdinalIgnoreCase)) { throw 'The policy input is outside the fixed local AppLocker staging folder.' }
          Import-Module -Name $module -ErrorAction Stop
          Set-AppLockerPolicy -XmlPolicy $policyPath -Confirm:$false -ErrorAction Stop
        } catch {
          [Console]::Error.WriteLine(('BWC_HRESULT=0x{0:X8}' -f $_.Exception.HResult))
          [Console]::Error.WriteLine($_.ToString())
          exit 31
        }
        """;

    public static string ReadLocal(CancellationToken cancellationToken) => Read(ReadLocalScript, "ReadLocal", cancellationToken);

    public static string ReadEffective(CancellationToken cancellationToken) => Read(ReadEffectiveScript, "ReadEffective", cancellationToken);

    public static void SetLocal(string policyXmlPath, CancellationToken cancellationToken)
    {
        ValidateSystemPolicyPath(policyXmlPath);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BWC_APPLOCKER_POLICY_PATH"] = policyXmlPath,
        };
        _ = Run(SetLocalScript, "SetLocal", environment, cancellationToken);
    }

    private static void ValidateSystemPolicyPath(string policyXmlPath)
    {
        string systemDirectory = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.System));
        string expectedRoot = Path.GetFullPath(Path.Combine(
            systemDirectory,
            "GroupPolicy",
            "Machine",
            "Microsoft",
            "Windows NT",
            "AppLocker"));
        string fullPath = Path.GetFullPath(policyXmlPath);
        if (!GpoPathChecks.IsUnder(expectedRoot, fullPath) || !string.Equals(Path.GetExtension(fullPath), ".xml", StringComparison.OrdinalIgnoreCase))
        {
            throw new AppLockerPolicyStoreException(
                "SetLocal",
                "PolicyPathRefused",
                "The AppLocker policy input is outside the canonical System32 local Group Policy staging folder.");
        }
    }

    private static string Read(string script, string operation, CancellationToken cancellationToken)
    {
        string nonce = Guid.NewGuid().ToString("N");
        string startMarker = "BWC_APPLOCKER_XML_BEGIN_" + nonce;
        string endMarker = "BWC_APPLOCKER_XML_END_" + nonce;
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BWC_APPLOCKER_XML_START_MARKER"] = startMarker,
            ["BWC_APPLOCKER_XML_END_MARKER"] = endMarker,
        };
        ProcessResult result = Run(script, operation, environment, cancellationToken);
        int start = result.StandardOutput.IndexOf(startMarker, StringComparison.Ordinal);
        int end = result.StandardOutput.LastIndexOf(endMarker, StringComparison.Ordinal);
        if (start < 0 || end <= start)
        {
            throw new AppLockerPolicyStoreException(operation, "NativeXmlUnavailable", "The AppLocker PowerShell reader returned no delimited XML policy.");
        }

        start += startMarker.Length;
        string xml = result.StandardOutput[start..end].Trim('\r', '\n');
        if (xml.Length == 0)
        {
            throw new AppLockerPolicyStoreException(operation, "NativeXmlUnavailable", "The AppLocker PowerShell reader returned an empty XML policy.");
        }

        return xml;
    }

    private static ProcessResult Run(
        string script,
        string operation,
        IReadOnlyDictionary<string, string>? environment,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            throw new AppLockerPolicyStoreException(operation, "WindowsRequired", "AppLocker policy access requires Windows.");
        }

        string systemDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System);
        string powershellPath = Path.GetFullPath(Path.Combine(systemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"));
        string modulePath = Path.GetFullPath(Path.Combine(systemDirectory, "WindowsPowerShell", "v1.0", "Modules", "AppLocker", "AppLocker.psd1"));
        string systemRoot = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        if (!GpoPathChecks.IsUnder(systemRoot, powershellPath) || !GpoPathChecks.IsUnder(systemRoot, modulePath) || !File.Exists(powershellPath) || !File.Exists(modulePath))
        {
            throw new AppLockerPolicyStoreException(operation, "InboxModuleUnavailable", "The System32 Windows PowerShell AppLocker module is unavailable.");
        }

        var startInfo = new ProcessStartInfo(powershellPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        startInfo.ArgumentList.Add("-NoLogo");
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-EncodedCommand");
        startInfo.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(SystemModulesOnly + script)));
        startInfo.Environment["BWC_APPLOCKER_MODULE_PATH"] = modulePath;
        if (environment is not null)
        {
            foreach ((string key, string value) in environment)
            {
                startInfo.Environment[key] = value;
            }
        }

        try
        {
            using var process = new Process { StartInfo = startInfo };
            if (!process.Start())
            {
                throw new AppLockerPolicyStoreException(operation, "PowerShellStartFailed", "The inbox Windows PowerShell process did not start.");
            }

            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeoutSource = new CancellationTokenSource(Timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);
            try
            {
                process.WaitForExitAsync(linked.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                }

                cancellationToken.ThrowIfCancellationRequested();
                throw new AppLockerPolicyStoreException(operation, "PowerShellTimeout", "The AppLocker policy command exceeded its 30-second limit.");
            }

            string stdout = stdoutTask.GetAwaiter().GetResult();
            string stderr = stderrTask.GetAwaiter().GetResult();
            if (process.ExitCode != 0)
            {
                int? nativeCode = ParseHResultCode(stderr);
                throw new AppLockerPolicyStoreException(
                    operation,
                    $"PowerShellExitCode:{process.ExitCode}",
                    Truncate(stderr, 4096),
                    nativeCode,
                    accessDenied: nativeCode == 5);
            }

            return new ProcessResult(stdout, stderr);
        }
        catch (AppLockerPolicyStoreException)
        {
            throw;
        }
        catch (UnauthorizedAccessException error)
        {
            throw new AppLockerPolicyStoreException(operation, "PowerShellAccessDenied", error.Message, 5, accessDenied: true, error);
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            throw new AppLockerPolicyStoreException(operation, "PowerShellStartFailed", error.Message, error.NativeErrorCode, error.NativeErrorCode == 5, error);
        }
        catch (IOException error)
        {
            throw new AppLockerPolicyStoreException(operation, "PowerShellIoFailure", error.Message, innerException: error);
        }
    }

    private static int? ParseHResultCode(string stderr)
    {
        const string prefix = "BWC_HRESULT=0x";
        int index = stderr.IndexOf(prefix, StringComparison.Ordinal);
        return index >= 0 && index + prefix.Length + 8 <= stderr.Length &&
            uint.TryParse(stderr.AsSpan(index + prefix.Length, 8), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out uint hresult) &&
            (hresult & 0xFFFF0000u) == 0x80070000u
            ? (int)(hresult & 0xFFFFu)
            : null;
    }

    private static string Truncate(string value, int maximum) =>
        value.Length <= maximum ? value : value[..maximum];

    private sealed record ProcessResult(string StandardOutput, string StandardError);
}
