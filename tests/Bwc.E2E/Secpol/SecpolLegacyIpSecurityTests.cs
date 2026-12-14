using System.Diagnostics;
using System.Text;
using Bwc.E2E.Harness;
using Microsoft.Win32;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>Read-only acceptance checks for the classic local IP Security Policies page.</summary>
[TestClass]
public sealed class SecpolLegacyIpSecurityTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolLegacyIpSecurity_DeniedStoreIsNotReportedAsEmpty()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;

        NetshResult store = RunNetsh("ipsec", "static", "show", "store");
        NetshResult policies = RunNetsh("ipsec", "static", "show", "policy", "all");
        bool storeCommandResponded = store.Started && !store.TimedOut && store.ExitCode == 0 && store.Output.Length > 0;
        bool policyCommandResponded = policies.Started && !policies.TimedOut && policies.ExitCode.HasValue;
        bool localStoreIdentity = store.Output.Contains("Local Store", StringComparison.OrdinalIgnoreCase);
        bool policyStoreOpenFailed = policies.Started &&
            policies.Output.Contains("05073", StringComparison.OrdinalIgnoreCase);
        bool registryPolicyDenied = IsRegistryAccessDenied(@"SOFTWARE\Policies\Microsoft\Windows\IPSec\Policy");
        bool registryLocalDenied = IsRegistryAccessDenied(@"SOFTWARE\Policies\Microsoft\Windows\IPSec\Policy\Local");
        bool registryAccessDenied = registryPolicyDenied || registryLocalDenied;
        bool denialCorroborated = policyStoreOpenFailed && registryAccessDenied && localStoreIdentity;
        E2EResults.Note("secpol.legacy-ipsec.store-command-exit", store.ExitCode?.ToString() ?? "not started");
        E2EResults.Note("secpol.legacy-ipsec.store-command-timeout", store.TimedOut.ToString());
        E2EResults.Note("secpol.legacy-ipsec.store-identity-label-observed", localStoreIdentity.ToString());
        E2EResults.Note("secpol.legacy-ipsec.policy-command-exit", policies.ExitCode?.ToString() ?? "not started");
        E2EResults.Note("secpol.legacy-ipsec.policy-command-timeout", policies.TimedOut.ToString());
        E2EResults.Note("secpol.legacy-ipsec.policy-command-returned-output", (policies.Output.Length > 0).ToString());
        E2EResults.Note("secpol.legacy-ipsec.policy-diagnostic-05073", policyStoreOpenFailed.ToString());
        E2EResults.Note("secpol.legacy-ipsec.registry-policy-access-denied", registryPolicyDenied.ToString());
        E2EResults.Note("secpol.legacy-ipsec.registry-local-access-denied", registryLocalDenied.ToString());

        using (SecpolRun run = SecpolRun.Open())
        {
            bool opened = run.SelectTreeItem("IP Security Policies on Local Computer") &&
                run.WaitForPageTitle("IP Security Policies on Local Computer", WaitTimeout) &&
                run.WaitForRows(["Local Store"], WaitTimeout);
            string[] headers = run.HeaderNames().ToArray();
            string[] expectedHeaders = ["Name", "Description", "Policy Assigned", "Last Modified Time"];
            string[] rows = run.ListRows().ToArray();
            string description = run.ListCellValue("Local Store", 1);
            string assignment = run.ListCellValue("Local Store", 2);
            string lastModified = run.ListCellValue("Local Store", 3);
            string status = run.PageStatus;

            bool pageUsesCapturedColumns = opened && expectedHeaders.SequenceEqual(headers, StringComparer.Ordinal);
            bool unavailableIsVisible = opened && rows.Contains("Local Store", StringComparer.Ordinal) &&
                description.Contains("unavailable", StringComparison.OrdinalIgnoreCase) &&
                assignment.Contains("unknown", StringComparison.OrdinalIgnoreCase) &&
                lastModified.Contains("unknown", StringComparison.OrdinalIgnoreCase);
            bool providerReportsDenial = status.Contains("access was denied", StringComparison.OrdinalIgnoreCase);
            bool denialIsTruthful = denialCorroborated
                ? providerReportsDenial && status.Contains("05073", StringComparison.Ordinal)
                : !providerReportsDenial;

            E2EResults.Record(
                "secpol.legacy-ipsec.local-store-identity",
                storeCommandResponded && (localStoreIdentity || status.Contains("could not be identified", StringComparison.OrdinalIgnoreCase)),
                $"The independent System32 netsh store command exited {store.ExitCode?.ToString() ?? "unavailable"}; Local Store label found={localStoreIdentity}; page status='{status}'.");
            E2EResults.Record(
                "secpol.legacy-ipsec-policy-outcome-is-not-a-fabricated-empty-store",
                policyCommandResponded && opened && pageUsesCapturedColumns && unavailableIsVisible && denialIsTruthful,
                $"Independent policy command responded={policyCommandResponded}, exit={policies.ExitCode?.ToString() ?? "unavailable"}; 05073={policyStoreOpenFailed}; registry denial corroboration={registryAccessDenied}; page opened={opened}; headers=[{string.Join(" | ", headers)}]; rows=[{string.Join(" | ", rows)}]; local-store description='{description}'; assignment='{assignment}'; last modified='{lastModified}'; page status='{status}'.");
            E2EResults.Record(
                "secpol.legacy-ipsec-no-enabled-apply",
                !run.HasEnabledApplyButton(),
                "Legacy IPsec enumeration remains read-only.");
        }

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Legacy IP Security Policies failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private static NetshResult RunNetsh(params string[] arguments)
    {
        string netshPath = Path.Combine(Environment.SystemDirectory, "netsh.exe");
        var startInfo = new ProcessStartInfo
        {
            FileName = netshPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return new NetshResult(false, null, string.Empty, false);
            }
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new NetshResult(false, null, string.Empty, false);
        }

        Task<byte[]> stdout = ReadBytesAsync(process.StandardOutput.BaseStream);
        Task<byte[]> stderr = ReadBytesAsync(process.StandardError.BaseStream);
        bool exited = process.WaitForExit((int)WaitTimeout.TotalMilliseconds);
        if (!exited)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            process.WaitForExit();
        }

        Task.WaitAll(stdout, stderr);
        return new NetshResult(
            true,
            exited ? process.ExitCode : null,
            DecodeConsoleBytes(stdout.Result) + Environment.NewLine + DecodeConsoleBytes(stderr.Result),
            !exited);
    }

    private static async Task<byte[]> ReadBytesAsync(Stream stream)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer).ConfigureAwait(false);
        return buffer.ToArray();
    }

    private static string DecodeConsoleBytes(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE }))
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.AsSpan().StartsWith(new byte[] { 0xFE, 0xFF }))
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        int evenNulls = 0;
        int oddNulls = 0;
        for (int index = 0; index < bytes.Length; index++)
        {
            if (bytes[index] == 0)
            {
                if ((index & 1) == 0) evenNulls++;
                else oddNulls++;
            }
        }

        if (oddNulls > bytes.Length / 8)
        {
            return Encoding.Unicode.GetString(bytes);
        }

        if (evenNulls > bytes.Length / 8)
        {
            return Encoding.BigEndianUnicode.GetString(bytes);
        }

        return Encoding.UTF8.GetString(bytes);
    }

    private static bool IsRegistryAccessDenied(string path)
    {
        try
        {
            using RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? key = machine.OpenSubKey(path, writable: false);
            return false;
        }
        catch (System.Security.SecurityException error)
        {
            return IsAccessDeniedHResult(error.HResult);
        }
        catch (UnauthorizedAccessException error)
        {
            return IsAccessDeniedHResult(error.HResult);
        }
        catch (IOException error)
        {
            return IsAccessDeniedHResult(error.HResult);
        }
    }

    private static bool IsAccessDeniedHResult(int hresult) =>
        hresult == unchecked((int)0x8013150A) || hresult == unchecked((int)0x80070005);

    private sealed record NetshResult(bool Started, int? ExitCode, string Output, bool TimedOut);
}
