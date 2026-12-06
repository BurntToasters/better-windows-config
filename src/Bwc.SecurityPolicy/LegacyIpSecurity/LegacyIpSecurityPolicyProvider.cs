using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Bwc.SecurityPolicy.LegacyIpSecurity;

/// <summary>Reads only the local legacy IPsec store and reports when its policy rows cannot be enumerated.</summary>
public sealed class LegacyIpSecurityPolicyProvider : ISecurityPolicyProvider
{
    public const string LocalStoreEntryId = "legacy-ip-security.local-store";

    private const string StoreOperation = "ReadLegacyIpSecurityStore";
    private const string PolicyOperation = "EnumerateLegacyIpSecurityPolicies";
    private const string RegistryRootPath = @"SOFTWARE\Policies\Microsoft\Windows\IPSec";
    private const string PolicyRegistryPath = @"SOFTWARE\Policies\Microsoft\Windows\IPSec\Policy";
    private const string LocalPolicyRegistryPath = @"SOFTWARE\Policies\Microsoft\Windows\IPSec\Policy\Local";
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(8);

    private static readonly Regex LocalStoreLine = new(
        @"(?im)^\s*Store\s*:\s*Local Store\s*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex Ipsec05073 = new(
        @"ERR\s+IPsec\s*\[\s*05073\s*\]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex IpsecError = new(
        @"ERR\s+IPsec\s*\[\s*([0-9]{5})\s*\]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <inheritdoc />
    public SecurityPolicyFamily Family => SecurityPolicyFamily.LegacyIpSecurity;

    /// <summary>Gets the stable display name for the local store status row.</summary>
    public static string GetDisplayName(string entryId) =>
        string.Equals(entryId, LocalStoreEntryId, StringComparison.Ordinal)
            ? "Local Store"
            : throw new KeyNotFoundException("No captured Legacy IP Security caption exists for this entry.");

    /// <summary>Gets the resource key for the local store status row.</summary>
    public static string GetDisplayNameResourceKey(string entryId) =>
        string.Equals(entryId, LocalStoreEntryId, StringComparison.Ordinal)
            ? "LegacyIpSecurityLocalStore"
            : throw new KeyNotFoundException("No captured Legacy IP Security caption exists for this entry.");

    /// <summary>Returns whether an entry represents the one local store enumeration status.</summary>
    public static bool IsPolicyEntry(string entryId) =>
        string.Equals(entryId, LocalStoreEntryId, StringComparison.Ordinal);

    /// <inheritdoc />
    public async Task<SecurityPolicyFamilySnapshot> ReadAsync(
        SecurityPolicyReadRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);
        cancellationToken.ThrowIfCancellationRequested();

        string netshPath = Path.Combine(Environment.SystemDirectory, "netsh.exe");
        CommandResult store = await RunNetshAsync(netshPath, ["ipsec", "static", "show", "store"], StoreOperation, cancellationToken)
            .ConfigureAwait(false);
        CommandResult policies = await RunNetshAsync(netshPath, ["ipsec", "static", "show", "policy", "all"], PolicyOperation, cancellationToken)
            .ConfigureAwait(false);
        RegistryProbe registry = ProbeRegistryPolicy(cancellationToken);

        SecurityPolicyEntryReadOutcome outcome = CreateOutcome(store, policies, registry);
        string revision = CreateRevision(store, policies, registry, outcome.Status);
        return new SecurityPolicyFamilySnapshot(
            Family,
            SecurityPolicyTarget.LocalMachine,
            revision,
            DateTimeOffset.UtcNow,
            ImmutableArray.Create(outcome));
    }

    /// <inheritdoc />
    public Task<SecurityPolicyApplyResult> ApplyAsync(
        SecurityPolicyChangeSet changes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);
        ImmutableArray<SecurityPolicyValidationError> errors = changes.Changes.IsDefault
            ? ImmutableArray<SecurityPolicyValidationError>.Empty
            : changes.Changes.Select(change => new SecurityPolicyValidationError(
                    SecurityPolicyValidationErrorCode.UnsupportedValue,
                    change.EntryId))
                .ToImmutableArray();
        var validation = SecurityPolicyValidationResult.Invalid(errors);
        var error = new SecurityPolicyException(
            Family,
            "ApplyLegacyIpSecurityPolicy",
            null,
            new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, "ReadOnlyProvider"),
            "Legacy IP Security policy authoring is not supported by this provider.");
        return Task.FromResult(new SecurityPolicyApplyResult(
            Family,
            changes.Target,
            cancellationToken.IsCancellationRequested ? SecurityPolicyApplyStatus.Cancelled : SecurityPolicyApplyStatus.ValidationRefused,
            Wrote: false,
            Validation: validation,
            Operations: ImmutableArray<SecurityPolicyApplyOperation>.Empty,
            RefreshedSnapshots: ImmutableArray<SecurityPolicyFamilySnapshot>.Empty,
            Error: error));
    }

    private static async Task<CommandResult> RunNetshAsync(
        string netshPath,
        IReadOnlyList<string> arguments,
        string operation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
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
                return CommandResult.Failed(new SecurityPolicyException(
                    SecurityPolicyFamily.LegacyIpSecurity,
                    operation,
                    LocalStoreEntryId,
                    new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, "ProcessStartFailed"),
                    "The local IPsec query process did not start."));
            }
        }
        catch (Win32Exception error)
        {
            return CommandResult.Failed(new SecurityPolicyException(
                SecurityPolicyFamily.LegacyIpSecurity,
                operation,
                LocalStoreEntryId,
                new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Win32, error.NativeErrorCode.ToString()),
                "The local IPsec query process could not be started.",
                error));
        }
        catch (InvalidOperationException error)
        {
            return CommandResult.Failed(new SecurityPolicyException(
                SecurityPolicyFamily.LegacyIpSecurity,
                operation,
                LocalStoreEntryId,
                new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, "ProcessStartFailed"),
                "The local IPsec query process could not be started.",
                error));
        }

        Task<string> standardOutput = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> standardError = process.StandardError.ReadToEndAsync(cancellationToken);
        Task processExit = process.WaitForExitAsync(cancellationToken);
        using CancellationTokenRegistration killOnCancel = cancellationToken.Register(() => TryKill(process));
        try
        {
            await Task.WhenAll(standardOutput, standardError, processExit)
                .WaitAsync(CommandTimeout, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            TryKill(process);
            await WaitAfterKillAsync(process, standardOutput, standardError).ConfigureAwait(false);
            return CommandResult.Timeout();
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            await WaitAfterKillAsync(process, standardOutput, standardError).ConfigureAwait(false);
            throw;
        }

        return CommandResult.Completed(process.ExitCode, await standardOutput.ConfigureAwait(false), await standardError.ConfigureAwait(false));
    }

    private static SecurityPolicyEntryReadOutcome CreateOutcome(
        CommandResult store,
        CommandResult policies,
        RegistryProbe registry)
    {
        SecurityPolicyException? error;
        SecurityPolicyEntryReadStatus status;

        if (store.TimedOut || policies.TimedOut)
        {
            status = SecurityPolicyEntryReadStatus.Failed;
            error = ProviderError(PolicyOperation, "Timeout", "The local IPsec query exceeded its time limit.");
        }
        else if (store.Error is not null || policies.Error is not null)
        {
            error = store.Error ?? policies.Error!;
            status = SecurityPolicyEntryReadStatus.Failed;
        }
        else if (store.ExitCode is not 0 || policies.ExitCode is not 0)
        {
            status = SecurityPolicyEntryReadStatus.Failed;
            error = ProviderError(PolicyOperation, "CommandFailed", "A local IPsec query returned a nonzero exit code.");
        }
        else if (!IdentifiesLocalStore(store.Output))
        {
            status = SecurityPolicyEntryReadStatus.Unknown;
            error = ProviderError(
                StoreOperation,
                "StoreIdentityUnknown",
                "The query did not confirm the Local Store.",
                registry.ToInnerException());
        }
        else if (Has05073(policies.Output))
        {
            status = registry.IsAccessDenied
                ? SecurityPolicyEntryReadStatus.Denied
                : SecurityPolicyEntryReadStatus.Failed;
            error = ProviderError(
                PolicyOperation,
                "05073",
                registry.IsAccessDenied
                    ? "The local IPsec policy store denied enumeration; its registry access boundary corroborates the denial."
                    : "netsh reported IPsec error 05073, but the local registry access boundary did not corroborate a denial.",
                registry.ToInnerException());
        }
        else if (registry.Error is not null)
        {
            status = SecurityPolicyEntryReadStatus.Unsupported;
            error = registry.Error;
        }
        else if (TryGetIpsecDiagnostic(policies.Output, out string? diagnostic))
        {
            status = SecurityPolicyEntryReadStatus.Failed;
            error = ProviderError(
                PolicyOperation,
                diagnostic ?? "UnknownIpsecError",
                "The local IPsec enumeration returned a native diagnostic that this reader cannot classify as policy data.");
        }
        else
        {
            status = SecurityPolicyEntryReadStatus.Unsupported;
            error = ProviderError(
                PolicyOperation,
                "EnumerationShapeUnsupported",
                "The local IPsec query completed, but its output format is not supported by this read-only provider.");
        }

        return new SecurityPolicyEntryReadOutcome(LocalStoreEntryId, status, Entry: null, Error: error);
    }

    private static RegistryProbe ProbeRegistryPolicy(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new RegistryProbe(
            ProbeRegistryPath(RegistryRootPath, cancellationToken),
            ProbeRegistryPath(PolicyRegistryPath, cancellationToken),
            ProbeRegistryPath(LocalPolicyRegistryPath, cancellationToken));
    }

    private static RegistryPathProbe ProbeRegistryPath(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string operation = $"ReadLegacyIpSecurityRegistryKey:HKLM64\\{path}";
        try
        {
            using RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? key = machine.OpenSubKey(path, writable: false);
            return new RegistryPathProbe(key is null ? "NotPresent" : "Readable", null);
        }
        catch (SecurityException error)
        {
            return new RegistryPathProbe("Failed", CreateRegistryException(operation, error));
        }
        catch (UnauthorizedAccessException error)
        {
            return new RegistryPathProbe("Failed", CreateRegistryException(operation, error));
        }
        catch (System.IO.IOException error)
        {
            return new RegistryPathProbe("Failed", CreateRegistryException(operation, error));
        }
    }

    private static SecurityPolicyException CreateRegistryException(string operation, Exception innerException) => new(
        SecurityPolicyFamily.LegacyIpSecurity,
        operation,
        LocalStoreEntryId,
        new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.HResult, $"0x{innerException.HResult:X8}"),
        "A local IPsec policy registry key could not be read.",
        innerException);

    private static bool IsAccessDenied(SecurityPolicyException error)
    {
        SecurityPolicyNativeErrorCode? native = error.NativeErrorCode;
        return native?.Kind switch
        {
            SecurityPolicyNativeErrorKind.Win32 => native.Code == "5",
            SecurityPolicyNativeErrorKind.HResult =>
                string.Equals(native.Code, "0x80070005", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(native.Code, "0x8013150A", StringComparison.OrdinalIgnoreCase),
            SecurityPolicyNativeErrorKind.Provider => native.Code == "05073",
            _ => false,
        };
    }

    private static bool IdentifiesLocalStore(string output) => LocalStoreLine.IsMatch(output);

    private static bool Has05073(string output) => Ipsec05073.IsMatch(output);

    private static bool TryGetIpsecDiagnostic(string output, out string? diagnostic)
    {
        Match match = IpsecError.Match(output);
        diagnostic = match.Success ? match.Groups[1].Value : null;
        return match.Success;
    }

    private static SecurityPolicyException ProviderError(
        string operation,
        string code,
        string message,
        Exception? innerException = null) => new(
        SecurityPolicyFamily.LegacyIpSecurity,
        operation,
        LocalStoreEntryId,
        new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, code),
        message,
        innerException);

    private static string CreateRevision(CommandResult store, CommandResult policies, RegistryProbe registry, SecurityPolicyEntryReadStatus status)
    {
        string input = string.Join(
            "|",
            store.ExitCode?.ToString() ?? "null",
            store.TimedOut,
            Digest(store.Output),
            store.Error?.NativeErrorCode?.Code ?? string.Empty,
            policies.ExitCode?.ToString() ?? "null",
            policies.TimedOut,
            Digest(policies.Output),
            policies.Error?.NativeErrorCode?.Code ?? string.Empty,
            registry.State,
            registry.Error?.NativeErrorCode?.Code ?? string.Empty,
            status);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }

    private static string Digest(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static async Task WaitAfterKillAsync(Process process, Task<string> standardOutput, Task<string> standardError)
    {
        try
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            await Task.WhenAll(standardOutput, standardError).ConfigureAwait(false);
        }
        catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException or IOException or OperationCanceledException)
        {
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or ObjectDisposedException)
        {
        }
    }

    private static void ValidateRequest(SecurityPolicyReadRequest request)
    {
        if (request.Family != SecurityPolicyFamily.LegacyIpSecurity || request.Target != SecurityPolicyTarget.LocalMachine)
        {
            throw new SecurityPolicyException(
                SecurityPolicyFamily.LegacyIpSecurity,
                "ValidateLegacyIpSecurityReadRequest",
                null,
                new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, "InvalidTarget"),
                "Legacy IP Security reads support only the local machine target.");
        }
    }

    private sealed record CommandResult(
        int? ExitCode,
        string Output,
        bool TimedOut,
        SecurityPolicyException? Error)
    {
        public static CommandResult Completed(int exitCode, string stdout, string stderr) =>
            new(exitCode, stdout + Environment.NewLine + stderr, false, null);

        public static CommandResult Timeout() => new(null, string.Empty, true, null);

        public static CommandResult Failed(SecurityPolicyException error) => new(null, string.Empty, false, error);
    }

    private sealed record RegistryPathProbe(string State, SecurityPolicyException? Error);

    private sealed record RegistryProbe(
        RegistryPathProbe Root,
        RegistryPathProbe Policy,
        RegistryPathProbe Local)
    {
        public string State => $"root:{Root.State};policy:{Policy.State};local:{Local.State}";

        public SecurityPolicyException? Error => Policy.Error ?? Local.Error ?? Root.Error;

        public bool IsAccessDenied =>
            (Root.Error is not null && LegacyIpSecurityPolicyProvider.IsAccessDenied(Root.Error)) ||
            (Policy.Error is not null && LegacyIpSecurityPolicyProvider.IsAccessDenied(Policy.Error)) ||
            (Local.Error is not null && LegacyIpSecurityPolicyProvider.IsAccessDenied(Local.Error));

        public Exception? ToInnerException()
        {
            SecurityPolicyException[] errors = new SecurityPolicyException?[] { Root.Error, Policy.Error, Local.Error }
                .Where(error => error is not null)
                .Select(error => error!)
                .ToArray();
            return errors.Length switch
            {
                0 => null,
                1 => errors[0],
                _ => new AggregateException(errors),
            };
        }
    }
}
