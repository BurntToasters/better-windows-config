using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Bwc.SecurityPolicy.PublicKey;

/// <summary>Reads PKIClient policy using its documented, read-only scope-aware cmdlets.</summary>
internal sealed class PkiClientNativeReader
{
    private const int MaximumOutputCharacters = 1_048_576;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    // Windows PowerShell searches the user's Documents folder for modules before System32, and this child can hold an
    // administrator token. powershell.exe adds that folder itself, so only the script can take it out of the search.
    // This must stay the first statement. SystemRoot is not used, because a user variable can change it.
    private const string SystemModulesOnly =
        @"$env:PSModulePath = [Environment]::SystemDirectory + '\WindowsPowerShell\v1.0\Modules'" + "\n";

    // Without this, Windows PowerShell writes with the OEM code page and replaces every letter that is not in it.
    private const string Utf8Output = "[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)\n";

    private const string Script = """
        $ErrorActionPreference = 'Stop'
        $WarningPreference = 'SilentlyContinue'
        Import-Module -Name ([Environment]::SystemDirectory + '\WindowsPowerShell\v1.0\Modules\PKI\PKI.psd1') -ErrorAction Stop | Out-Null
        function Get-NativeFailure($errorRecord) {
            $hresult = [int]$errorRecord.Exception.HResult
            return [ordered]@{ kind = 'HResult'; code = ('0x{0:X8}' -f $hresult); message = [string]$errorRecord.Exception.Message }
        }
        $auto = @()
        foreach ($scope in @('Local', 'Applied')) {
            try {
                $policy = Get-CertificateAutoEnrollmentPolicy -Scope $scope -Context Machine -ErrorAction Stop
                if ($null -eq $policy) { throw 'The native cmdlet returned no policy object.' }
                $storeNames = @($policy.StoreName | Where-Object { $null -ne $_ -and -not [string]::IsNullOrWhiteSpace([string]$_) } | ForEach-Object { [string]$_ })
                $auto += [ordered]@{
                    scope = $scope; succeeded = $true; policyState = [string]$policy.PolicyState
                    manageMyStore = if ($null -eq $policy.EnableMyStoreManagement) { $null } else { [bool]$policy.EnableMyStoreManagement }
                    templateCheck = if ($null -eq $policy.EnableTemplateCheck) { $null } else { [bool]$policy.EnableTemplateCheck }
                    balloonNotifications = if ($null -eq $policy.EnableBalloonNotifications) { $null } else { [bool]$policy.EnableBalloonNotifications }
                    expirationPercentage = if ($null -eq $policy.ExpirationPercentage) { $null } else { [int]$policy.ExpirationPercentage }
                    storeNames = $storeNames; failure = $null
                }
            } catch {
                $auto += [ordered]@{ scope = $scope; succeeded = $false; policyState = $null; manageMyStore = $null
                    templateCheck = $null; balloonNotifications = $null; expirationPercentage = $null; storeNames = @(); failure = (Get-NativeFailure $_) }
            }
        }
        $serverScopes = @()
        foreach ($scope in @('ConfiguredByYou', 'Applied', 'All')) {
            try {
                $servers = @(Get-CertificateEnrollmentPolicyServer -Scope $scope -Context Machine -ErrorAction Stop)
                $urls = @($servers | ForEach-Object {
                    if ($null -eq $_.Url) { throw 'A server record had no URL.' }
                    if ($_.Url -is [uri]) { $_.Url.AbsoluteUri } else { [string]$_.Url }
                })
                $serverScopes += [ordered]@{ scope = $scope; succeeded = $true; urls = $urls; failure = $null }
            } catch {
                $serverScopes += [ordered]@{ scope = $scope; succeeded = $false; urls = @(); failure = (Get-NativeFailure $_) }
            }
        }
        [ordered]@{ autoEnrollment = $auto; enrollmentPolicyServers = $serverScopes } | ConvertTo-Json -Depth 8 -Compress
        """;

    public PublicKeyPkiReadSnapshot Read(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            string json = RunPowerShell(Script, cancellationToken);
            return Parse(json);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            PublicKeyNativeFailure failure = new(
                "Provider",
                error is TimeoutException ? "PkiClientTimeout" : error.GetType().Name,
                "The PKIClient scope read did not complete.");
            return FailedSnapshot(failure);
        }
    }

    private static string RunPowerShell(string script, CancellationToken cancellationToken)
    {
        string executable = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(executable))
        {
            throw new FileNotFoundException("Windows PowerShell 5.1 is not installed.", executable);
        }

        string encodedCommand = Convert.ToBase64String(Encoding.Unicode.GetBytes(SystemModulesOnly + Utf8Output + script));
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        startInfo.ArgumentList.Add("-NoLogo");
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-EncodedCommand");
        startInfo.ArgumentList.Add(encodedCommand);

        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        if (!process.Start())
        {
            throw new InvalidOperationException("The PKIClient reader process did not start.");
        }

        Task<string> outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException("The PKIClient read exceeded its fixed timeout.");
        }

        string output = outputTask.GetAwaiter().GetResult();
        string errorText = errorTask.GetAwaiter().GetResult();
        if (output.Length > MaximumOutputCharacters || errorText.Length > MaximumOutputCharacters)
        {
            throw new InvalidDataException("The PKIClient reader produced an oversized response.");
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"The PKIClient reader exited with code {process.ExitCode}.");
        }

        return output.Trim();
    }

    private static PublicKeyPkiReadSnapshot Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 12 });
        JsonElement root = document.RootElement;
        JsonElement auto = root.TryGetProperty("autoEnrollment", out JsonElement autoScopes) ? autoScopes : default;
        JsonElement servers = root.TryGetProperty("enrollmentPolicyServers", out JsonElement serverScopes) ? serverScopes : default;
        return new PublicKeyPkiReadSnapshot(
            ReadAutoSafely(auto, "Local"),
            ReadAutoSafely(auto, "Applied"),
            ReadServersSafely(servers, "ConfiguredByYou"),
            ReadServersSafely(servers, "Applied"),
            ReadServersSafely(servers, "All"));
    }

    private static PublicKeyAutoEnrollmentScopeRead ReadAutoSafely(JsonElement scopes, string scope)
    {
        try
        {
            return ReadAuto(scopes, scope);
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return new PublicKeyAutoEnrollmentScopeRead(
                scope,
                false,
                Failure: new PublicKeyNativeFailure("Provider", "PkiClientMalformedAutoEnrollmentScope", $"PKIClient returned an invalid {scope} auto-enrollment result."));
        }
    }

    private static PublicKeyEnrollmentPolicyServerScopeRead ReadServersSafely(JsonElement scopes, string scope)
    {
        try
        {
            return ReadServers(scopes, scope);
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return new PublicKeyEnrollmentPolicyServerScopeRead(
                scope,
                false,
                Failure: new PublicKeyNativeFailure("Provider", "PkiClientMalformedEnrollmentServerScope", $"PKIClient returned an invalid {scope} enrollment-server result."));
        }
    }

    private static PublicKeyAutoEnrollmentScopeRead ReadAuto(JsonElement scopes, string scope)
    {
        JsonElement item = FindScope(scopes, scope);
        bool succeeded = item.GetProperty("succeeded").GetBoolean();
        if (!succeeded)
        {
            return new PublicKeyAutoEnrollmentScopeRead(scope, false, Failure: ReadFailure(item.GetProperty("failure")));
        }

        string policyState = item.GetProperty("policyState").GetString() ?? string.Empty;
        if (policyState is not ("NotConfigured" or "Enabled" or "Disabled"))
        {
            throw new InvalidDataException("PKIClient returned an unknown auto-enrollment policy state.");
        }

        int? percentage = ReadNullableInt32(item.GetProperty("expirationPercentage"));
        if (percentage is < 0 or > 100)
        {
            throw new InvalidDataException("PKIClient returned an out-of-range expiration percentage.");
        }

        ImmutableArray<string> stores = ReadStoreNames(item.GetProperty("storeNames"));
        return new PublicKeyAutoEnrollmentScopeRead(
            scope,
            true,
            policyState,
            ReadNullableBoolean(item.GetProperty("manageMyStore")),
            ReadNullableBoolean(item.GetProperty("templateCheck")),
            ReadNullableBoolean(item.GetProperty("balloonNotifications")),
            percentage,
            stores);
    }

    private static PublicKeyEnrollmentPolicyServerScopeRead ReadServers(JsonElement scopes, string scope)
    {
        JsonElement item = FindScope(scopes, scope);
        bool succeeded = item.GetProperty("succeeded").GetBoolean();
        return succeeded
            ? new PublicKeyEnrollmentPolicyServerScopeRead(scope, true, ReadStrings(item.GetProperty("urls")))
            : new PublicKeyEnrollmentPolicyServerScopeRead(scope, false, Failure: ReadFailure(item.GetProperty("failure")));
    }

    private static JsonElement FindScope(JsonElement scopes, string scope)
    {
        if (scopes.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("PKIClient returned a malformed scope collection.");
        }

        foreach (JsonElement item in scopes.EnumerateArray())
        {
            if (string.Equals(item.GetProperty("scope").GetString(), scope, StringComparison.Ordinal))
            {
                return item;
            }
        }

        throw new InvalidDataException($"PKIClient omitted required scope '{scope}'.");
    }

    private static ImmutableArray<string> ReadStrings(JsonElement values)
    {
        if (values.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("PKIClient returned a malformed string collection.");
        }

        var result = ImmutableArray.CreateBuilder<string>();
        foreach (JsonElement value in values.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
            {
                throw new InvalidDataException("PKIClient returned an invalid collection element.");
            }

            result.Add(value.GetString()!);
        }

        return result.ToImmutable();
    }

    private static ImmutableArray<string> ReadStoreNames(JsonElement values)
    {
        if (values.ValueKind == JsonValueKind.Null)
        {
            return ImmutableArray<string>.Empty;
        }

        if (values.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("PKIClient returned a malformed store-name collection.");
        }

        var result = ImmutableArray.CreateBuilder<string>();
        foreach (JsonElement value in values.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException("PKIClient returned a malformed store-name element.");
            }

            string? name = value.GetString();
            if (!string.IsNullOrWhiteSpace(name)) result.Add(name);
        }

        return result.ToImmutable();
    }

    private static int? ReadNullableInt32(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.Number when value.TryGetInt32(out int number) => number,
        _ => throw new InvalidDataException("PKIClient returned an invalid integer value."),
    };

    private static bool? ReadNullableBoolean(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw new InvalidDataException("PKIClient returned an invalid Boolean value."),
    };

    private static PublicKeyNativeFailure? ReadFailure(JsonElement failure)
    {
        if (failure.ValueKind == JsonValueKind.Null) return null;
        if (failure.ValueKind != JsonValueKind.Object) throw new InvalidDataException("PKIClient returned a malformed native failure.");
        return new PublicKeyNativeFailure(
            failure.GetProperty("kind").GetString() ?? "Provider",
            failure.GetProperty("code").GetString() ?? "Unknown",
            failure.GetProperty("message").GetString() ?? "The PKIClient operation failed.");
    }

    private static PublicKeyPkiReadSnapshot FailedSnapshot(PublicKeyNativeFailure failure) => new(
        new PublicKeyAutoEnrollmentScopeRead("Local", false, Failure: failure),
        new PublicKeyAutoEnrollmentScopeRead("Applied", false, Failure: failure),
        new PublicKeyEnrollmentPolicyServerScopeRead("ConfiguredByYou", false, Failure: failure),
        new PublicKeyEnrollmentPolicyServerScopeRead("Applied", false, Failure: failure),
        new PublicKeyEnrollmentPolicyServerScopeRead("All", false, Failure: failure));
}
