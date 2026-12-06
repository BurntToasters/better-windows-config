#if !BWC_E2E
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Bwc.E2E.Installer;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>Read-only standard-account comparison of the shipped auto-enrollment sheet and PKIClient.</summary>
[TestClass]
public sealed class SecpolPublicKeyShippingTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan NativeRowsTimeout = TimeSpan.FromSeconds(35);
    private static readonly TimeSpan RowSelectionTimeout = TimeSpan.FromSeconds(8);
    private const string SelectedRow = "Certificate Services Client - Auto-Enrollment";
    private const string ValuesListId = "SecpolPublicKeyAutoEnrollmentValues";
    private static readonly string[] RootRows =
    [
        "Encrypting File System",
        "Data Protection",
        "BitLocker Drive Encryption",
        "Certificate Services Client - Certificate Enrollment Policy",
        "Certificate Path Validation Settings",
        SelectedRow,
    ];

    private static readonly FieldSpec[] Fields =
    [
        new("policy-state", "Configuration Model", FieldKind.PolicyState),
        new("my-store-management", "Renew expired certificates, update pending certificates, and remove revoked certificates", FieldKind.ManageMyStore),
        new("template-check", "Update certificates that use certificate templates", FieldKind.TemplateCheck),
        new("expiry-percentage", "Log expiry events and show expiry notifications when the percentage of remaining certificate lifetime is", FieldKind.ExpirationPercentage),
        new("store-names", "Additional stores. Use \",\" to separate multiple stores. For example: \"Store1, Store2, Store3\"", FieldKind.StoreNames),
        new("balloon-notifications", "Display user notifications for expiring certificates in user and machine MY store", FieldKind.BalloonNotifications),
    ];

    private const string NativeReadScript = """
        $ErrorActionPreference = 'Stop'
        $WarningPreference = 'SilentlyContinue'
        Import-Module PKI -ErrorAction Stop | Out-Null
        function Get-NativeFailure($errorRecord) {
            $hresult = [int]$errorRecord.Exception.HResult
            return [ordered]@{ kind = 'HResult'; code = ('0x{0:X8}' -f $hresult) }
        }
        $scopes = @()
        foreach ($scope in @('Local', 'Applied')) {
            try {
                $policy = Get-CertificateAutoEnrollmentPolicy -Scope $scope -Context Machine -ErrorAction Stop
                if ($null -eq $policy) { throw 'The native cmdlet returned no policy object.' }
                $storeNames = @($policy.StoreName | Where-Object { $null -ne $_ -and -not [string]::IsNullOrWhiteSpace([string]$_) } | ForEach-Object { [string]$_ })
                $scopes += [ordered]@{
                    scope = $scope; succeeded = $true
                    policyState = if ($null -eq $policy.PolicyState) { $null } else { [string]$policy.PolicyState }
                    manageMyStore = if ($null -eq $policy.EnableMyStoreManagement) { $null } else { [bool]$policy.EnableMyStoreManagement }
                    templateCheck = if ($null -eq $policy.EnableTemplateCheck) { $null } else { [bool]$policy.EnableTemplateCheck }
                    balloonNotifications = if ($null -eq $policy.EnableBalloonNotifications) { $null } else { [bool]$policy.EnableBalloonNotifications }
                    expirationPercentage = if ($null -eq $policy.ExpirationPercentage) { $null } else { [int]$policy.ExpirationPercentage }
                    storeNames = $storeNames; failure = $null
                }
            } catch {
                $scopes += [ordered]@{
                    scope = $scope; succeeded = $false; policyState = $null; manageMyStore = $null
                    templateCheck = $null; balloonNotifications = $null; expirationPercentage = $null
                    storeNames = @(); failure = (Get-NativeFailure $_)
                }
            }
        }
        [ordered]@{ scopes = $scopes } | ConvertTo-Json -Depth 6 -Compress
        """;

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("ShippingReadOnly")]
    public void SecpolShipping_PublicKeyAutoEnrollmentMatchesIndependentNativeScopes()
    {
        E2EConfig config = GuiGate.Config;
        int checkStart = E2EResults.CheckCount;
        bool shipping = string.Equals(config.Flavor, "ship", StringComparison.Ordinal);
        bool standardAccount = !MachineNative.IsCurrentProcessElevated();
        bool suiteGuardHeld = GuiGate.IsHeld;
        E2EResults.Record(
            "secpol.public-key.shipping-autoenrollment.run-context",
            shipping && standardAccount && suiteGuardHeld,
            $"Flavor={config.Flavor}; standard token={standardAccount}; serialized runner and real-GPO suite guard held={suiteGuardHeld}; publish='{config.PublishDir}'.");

        NativeScope[]? scopes = null;
        string nativeReadDiagnostic;
        try
        {
            scopes = ReadNativeScopes();
            nativeReadDiagnostic = DescribeNativeScopes(scopes);
        }
        catch (Exception error)
        {
            nativeReadDiagnostic = $"{error.GetType().Name}: {error.Message}";
        }

        bool nativeScopesComplete = scopes is { Length: 2 } &&
            string.Equals(scopes[0].Scope, "Local", StringComparison.Ordinal) &&
            string.Equals(scopes[1].Scope, "Applied", StringComparison.Ordinal);
        E2EResults.Record(
            "secpol.public-key.shipping-autoenrollment-independent-native-scopes",
            nativeScopesComplete,
            nativeScopesComplete
                ? nativeReadDiagnostic
                : $"The fixed no-profile PKIClient read did not return both independent Machine scopes. {nativeReadDiagnostic}");
        NativeScope[] nativeScopes = scopes ?? [];

        if (!shipping || !standardAccount || !suiteGuardHeld || !nativeScopesComplete)
        {
            AssertNoFailuresSince(checkStart, "Shipping auto-enrollment native comparison prerequisites failed.");
            return;
        }

        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [E2EConfig.DataRootEnvironmentVariable] = config.DataRootFor("secpol-public-key-shipping-autoenrollment"),
            ["BWC_E2E_SECPOL_FIXTURE_PATH"] = string.Empty,
        };

        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: environment))
        {
            bool rootOpened = run.OpenPublicKeyPolicies();
            bool rowsReady = rootOpened && run.WaitForRows(RootRows, NativeRowsTimeout);
            string[] observedRootRows = run.ListRows().ToArray();
            bool selected = rowsReady && ControlTestSupport.WaitUntil(
                () => run.SelectPolicyRow(SelectedRow) && run.IsPolicyRowSelected(SelectedRow),
                RowSelectionTimeout);
            bool sheetOpened = selected && run.ClickProperties() && run.WaitForDialog(ValuesListId, WaitTimeout);
            if (!sheetOpened)
            {
                E2EResults.Record(
                    "secpol.public-key.shipping-autoenrollment-exact-row-and-six-field-sheet",
                    false,
                    $"Root page opened={rootOpened}; six classic rows ready within {NativeRowsTimeout.TotalSeconds:0}s={rowsReady}; selected exact row '{SelectedRow}' within {RowSelectionTimeout.TotalSeconds:0}s={selected}; sheet opened={sheetOpened}; observed rows=[{string.Join(" | ", observedRootRows)}]; page status='{run.PageStatus}'. Field comparisons were not reached because the actual sheet did not open.");
            }
            else
            {
                IntPtr mainHwnd = run.Session.MainHwnd;
                int processId = run.Session.ProcessId;
                IReadOnlyList<string> rows = run.DialogListItems(ValuesListId);
                bool exactSheet = rows.Count == Fields.Length &&
                    run.DialogAccessibleName("SecpolPublicKeyAutoEnrollmentConfiguredHeader") == "Configured" &&
                    run.DialogAccessibleName("SecpolPublicKeyAutoEnrollmentEffectiveHeader") == "Effective";
                E2EResults.Record(
                    "secpol.public-key.shipping-autoenrollment-exact-row-and-six-field-sheet",
                    exactSheet,
                    $"Root opened={rootOpened}; six classic rows ready={rowsReady}; selected exact root row '{SelectedRow}'={selected}; sheet opened={sheetOpened}; field rows={rows.Count}; headers={run.DialogAccessibleName("SecpolPublicKeyAutoEnrollmentConfiguredHeader")}/{run.DialogAccessibleName("SecpolPublicKeyAutoEnrollmentEffectiveHeader")}; root names=[{string.Join(" | ", observedRootRows)}]; field names=[{string.Join(" | ", rows)}]; page status='{run.PageStatus}'.");

                foreach (FieldSpec field in Fields)
                {
                    NativeScope local = nativeScopes[0];
                    NativeScope applied = nativeScopes[1];
                    string expectedConfigured = Translate(local, field.Kind, configured: true);
                    string expectedEffective = Translate(applied, field.Kind, configured: false);
                    string actualConfigured = run.DialogAccessibleName("SecpolPublicKeyAutoEnrollmentConfigured_" + field.Suffix);
                    string actualEffective = run.DialogAccessibleName("SecpolPublicKeyAutoEnrollmentEffective_" + field.Suffix);
                    string expectedConfiguredText = "Configured: " + expectedConfigured;
                    string expectedEffectiveText = "Effective: " + expectedEffective;
                    bool matches =
                        run.DialogAccessibleName("SecpolPublicKeyAutoEnrollmentCaption_" + field.Suffix) == field.Caption &&
                        actualConfigured == expectedConfiguredText &&
                        actualEffective == expectedEffectiveText;
                    E2EResults.Record(
                        "secpol.public-key.shipping-autoenrollment." + field.Suffix,
                        matches,
                        $"Native Local [{Summarize(local, field.Kind)}] => '{expectedConfiguredText}'; native Applied [{Summarize(applied, field.Kind)}] => '{expectedEffectiveText}'; UI='{actualConfigured}' / '{actualEffective}'.");
                }

                string closeDetails = "The sheet was not opened.";
                bool escapeSent = run.SendEscapeToOwnedPublicKeyAutoEnrollmentDialog(out closeDetails);
                bool dismissedAndRestored = escapeSent && run.WaitForDialogGone(ValuesListId, WaitTimeout) &&
                    run.Session.IsEnabled && run.Session.MainHwnd == mainHwnd && run.Session.ProcessId == processId &&
                    run.IsPolicyRowSelected(SelectedRow);
                E2EResults.Record(
                    "secpol.public-key.shipping-autoenrollment-owned-sheet-dismissed-restores-selection",
                    dismissedAndRestored,
                    $"Guarded Escape sent={escapeSent}; same main HWND/PID=0x{mainHwnd.ToInt64():X}/{processId}; owner enabled={run.Session.IsEnabled}; exact row still selected={run.IsPolicyRowSelected(SelectedRow)}; {closeDetails}");
            }
        }

        AssertNoFailuresSince(checkStart, "The standard-account shipping auto-enrollment sheet did not match the independent PKIClient read or restore its owner state.");
    }

    private static NativeScope[] ReadNativeScopes()
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string executable = Path.Combine(windows, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(executable))
        {
            throw new FileNotFoundException("Windows PowerShell 5.1 is unavailable for the independent PKIClient read.", executable);
        }

        string encodedCommand = Convert.ToBase64String(Encoding.Unicode.GetBytes(NativeReadScript));
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("-NoLogo");
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-EncodedCommand");
        startInfo.ArgumentList.Add(encodedCommand);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException("The independent PKIClient read process did not start.");
        }

        Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
        Task<string> errorTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30_000))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            throw new TimeoutException("The independent PKIClient read exceeded 30 seconds.");
        }

        string output = outputTask.GetAwaiter().GetResult().Trim();
        string error = errorTask.GetAwaiter().GetResult().Trim();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"PowerShell exited with code {process.ExitCode}: {SafeDiagnostic(error)}");
        }

        NativeSnapshot? snapshot = JsonSerializer.Deserialize<NativeSnapshot>(output, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        });
        return snapshot?.Scopes ?? throw new InvalidDataException("PowerShell returned no scope array.");
    }

    private static string Translate(NativeScope scope, FieldKind field, bool configured)
    {
        if (!scope.Succeeded)
        {
            return IsAccessDenied(scope.Failure) ? "Access denied" : "Unknown";
        }

        string? policyState = scope.PolicyState;
        if (field == FieldKind.PolicyState)
        {
            return policyState switch
            {
                "NotConfigured" => "Not configured",
                "Enabled" => "Enabled",
                "Disabled" => "Disabled",
                _ => "Unknown",
            };
        }

        if (!string.Equals(policyState, "Enabled", StringComparison.Ordinal) &&
            !string.Equals(policyState, "Disabled", StringComparison.Ordinal) &&
            !string.Equals(policyState, "NotConfigured", StringComparison.Ordinal))
        {
            return "Unknown";
        }

        if (string.Equals(policyState, "NotConfigured", StringComparison.Ordinal))
        {
            return configured ? "Not configured" : "Not applicable";
        }

        return field switch
        {
            FieldKind.ManageMyStore => Boolean(scope.ManageMyStore),
            FieldKind.TemplateCheck => Boolean(scope.TemplateCheck),
            FieldKind.ExpirationPercentage => scope.ExpirationPercentage is int percentage
                ? percentage.ToString(CultureInfo.GetCultureInfo("en-US")) + "%"
                : "Unknown",
            FieldKind.StoreNames => scope.StoreNames is { Length: > 0 } stores
                ? string.Join(", ", stores)
                : "Empty list",
            FieldKind.BalloonNotifications => Boolean(scope.BalloonNotifications),
            _ => "Unknown",
        };
    }

    private static string Boolean(bool? value) => value switch
    {
        true => "True",
        false => "False",
        null => "Unknown",
    };

    private static bool IsAccessDenied(NativeFailure? failure) =>
        failure is { Kind: "Win32", Code: "5" or "1314" } ||
        failure is { Kind: "HResult", Code: { } code } &&
            (code.Equals("0x80070005", StringComparison.OrdinalIgnoreCase) ||
             code.Equals("0x80070522", StringComparison.OrdinalIgnoreCase));

    private static string Summarize(NativeScope scope, FieldKind field) =>
        scope.Succeeded ? Translate(scope, field, configured: true) : $"{scope.Failure?.Kind}:{scope.Failure?.Code}";

    private static string DescribeNativeScopes(IEnumerable<NativeScope> scopes) =>
        string.Join("; ", scopes.Select(scope => scope.Succeeded
            ? $"{scope.Scope}: state={scope.PolicyState}, myStore={scope.ManageMyStore?.ToString() ?? "null"}, templateCheck={scope.TemplateCheck?.ToString() ?? "null"}, expiration={scope.ExpirationPercentage?.ToString(CultureInfo.InvariantCulture) ?? "null"}, stores=[{string.Join(", ", scope.StoreNames ?? [])}], notifications={scope.BalloonNotifications?.ToString() ?? "null"}"
            : $"{scope.Scope}: failed {scope.Failure?.Kind}:{scope.Failure?.Code}"));

    private static string SafeDiagnostic(string value) => string.IsNullOrWhiteSpace(value)
        ? "no stderr"
        : value.Length <= 500 ? value : value[..500];

    private static void AssertNoFailuresSince(int checkStart, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private sealed record FieldSpec(string Suffix, string Caption, FieldKind Kind);

    private enum FieldKind
    {
        PolicyState,
        ManageMyStore,
        TemplateCheck,
        ExpirationPercentage,
        StoreNames,
        BalloonNotifications,
    }

    private sealed record NativeSnapshot(NativeScope[] Scopes);

    private sealed record NativeScope(
        string Scope,
        bool Succeeded,
        string? PolicyState,
        bool? ManageMyStore,
        bool? TemplateCheck,
        bool? BalloonNotifications,
        int? ExpirationPercentage,
        string[]? StoreNames,
        NativeFailure? Failure);

    private sealed record NativeFailure(string? Kind, string? Code);
}
#endif
