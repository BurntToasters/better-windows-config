using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bwc.E2E.Gpedit.Interop;
using Bwc.E2E.Harness;
using Bwc.E2E.Installer;
using Microsoft.Management.Infrastructure;
using Microsoft.Management.Infrastructure.Options;

namespace Bwc.E2E.Secpol;

/// <summary>Captures evidence only; it has no shipping UI or policy mutation path.</summary>
internal static class FirewallRealSaveReadOnlyPreflight
{
    private const string LiveWriteBlockReason =
        "No firewall write is implemented here; the NetSecurity persistence footprint and bounded exact restore remain unproven.";
    private const string NativeNamespace = "root/StandardCimv2";
    private const string RuleClass = "MSFT_NetFirewallRule";

    private static readonly string[] ShipAssemblies =
    [
        "BwcSecpol.dll",
        "Bwc.Secpol.dll",
        "Bwc.SecurityPolicy.dll",
        "Bwc.Gpo.dll",
        "Bwc.UI.dll",
        "Bwc.Core.dll",
    ];

    private static readonly Association[] FilterAssociations =
    [
        new("MSFT_NetFirewallRuleFilterByAddress", "MSFT_NetAddressFilter"),
        new("MSFT_NetFirewallRuleFilterByApplication", "MSFT_NetApplicationFilter"),
        new("MSFT_NetFirewallRuleFilterByInterface", "MSFT_NetInterfaceFilter"),
        new("MSFT_NetFirewallRuleFilterByInterfaceType", "MSFT_NetInterfaceTypeFilter"),
        new("MSFT_NetFirewallRuleFilterByProtocolPort", "MSFT_NetProtocolPortFilter"),
        new("MSFT_NetFirewallRuleFilterBySecurity", "MSFT_NetNetworkLayerSecurityFilter"),
        new("MSFT_NetFirewallRuleFilterByService", "MSFT_NetServiceFilter"),
    ];

    internal static Result Capture(E2EConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        bool elevated = MachineNative.IsCurrentProcessElevated();
        string markerPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "BwcElevatedRunner",
            "real-save.marker");
        bool markerExists = File.Exists(markerPath);
        bool runnerGuardHeld = GuiGate.IsHeld;
        string[] fixtureEnvironmentVariables = Environment.GetEnvironmentVariables().Keys
            .OfType<string>()
            .Where(name => name.StartsWith("BWC_E2E_SECPOL_", StringComparison.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        string shipDirectory = InteropShip.PublishDir();
        string shippingExecutable = Path.Combine(shipDirectory, "BwcSecpol.exe");
        string shipDirectoryRelative = ToRepoRelative(config, shipDirectory);
        string shippingExecutableRelative = ToRepoRelative(config, shippingExecutable);
        bool shippingExecutablePresent = File.Exists(shippingExecutable);
        string shipFlavorProblem = ShipFlavorProblem(shipDirectory, shippingExecutable);

        GpoGuard.Snapshot? gpoBefore = TryCaptureGpo(out string? gpoBeforeError);
        NativeSnapshot? nativeBefore = TryCaptureNative(out string? nativeBeforeError);
        string candidateIdentity = "BWC-Secpol-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        bool candidateIdentityAbsent = nativeBefore is not null &&
            !nativeBefore.PolicyRuleNames.Contains(candidateIdentity, StringComparer.Ordinal);

        GpoGuard.Snapshot? gpoAfter = TryCaptureGpo(out string? gpoAfterError);
        NativeSnapshot? nativeAfter = TryCaptureNative(out string? nativeAfterError);

        IReadOnlyList<string> gpoDifferences = gpoBefore is not null && gpoAfter is not null
            ? GpoGuard.Compare(gpoBefore, gpoAfter)
            : ["before or after snapshot unavailable"];
        bool gpoBeforeComplete = IsCompleteSnapshot(gpoBefore);
        bool gpoAfterComplete = IsCompleteSnapshot(gpoAfter);
        bool gpoUnchanged = gpoBeforeComplete && gpoAfterComplete &&
            gpoDifferences.Count == 0 &&
            string.Equals(gpoBefore!.Digest, gpoAfter!.Digest, StringComparison.Ordinal);
        bool nativeUnchanged = nativeBefore is not null && nativeAfter is not null &&
            string.Equals(nativeBefore.Digest, nativeAfter.Digest, StringComparison.Ordinal);
        string nativeError = JoinErrors(nativeBeforeError, nativeAfterError);
        string gpoError = JoinErrors(gpoBeforeError, gpoAfterError);

        var evidence = new PreflightEvidence(
            SchemaVersion: 1,
            RunId: config.RunId,
            Rid: config.Rid,
            Flavor: config.Flavor,
            Elevated: elevated,
            RunnerGuardHeld: runnerGuardHeld,
            MarkerExists: markerExists,
            ShippingDirectory: shipDirectoryRelative,
            ShippingExecutable: shippingExecutableRelative,
            ShippingExecutablePresent: shippingExecutablePresent,
            ShipFlavorProblem: shipFlavorProblem,
            FixtureEnvironmentVariables: fixtureEnvironmentVariables,
            GpoBaselineComplete: gpoBeforeComplete,
            GpoAfterComplete: gpoAfterComplete,
            GpoUnchanged: gpoUnchanged,
            GpoBeforeDigest: gpoBefore?.Digest,
            GpoAfterDigest: gpoAfter?.Digest,
            GpoDifferences: gpoDifferences,
            GpoError: gpoError,
            NativeBaselineComplete: nativeBefore is not null,
            NativeAfterComplete: nativeAfter is not null,
            NativeUnchanged: nativeUnchanged,
            RuleCountBefore: nativeBefore?.RuleCount,
            RuleCountAfter: nativeAfter?.RuleCount,
            FilterCountsBefore: nativeBefore is null ? null : ToSortedCounts(nativeBefore.FilterCounts),
            FilterCountsAfter: nativeAfter is null ? null : ToSortedCounts(nativeAfter.FilterCounts),
            NativeBeforeDigest: nativeBefore?.Digest,
            NativeAfterDigest: nativeAfter?.Digest,
            NativeError: nativeError,
            CandidateIdentityAbsent: candidateIdentityAbsent,
            LiveWriteBlocked: true,
            LiveWriteBlockReason: LiveWriteBlockReason,
            PolicyWriteAttempts: 0,
            ShippingAppLaunches: 0);
        string evidenceArtifact = FirewallRealSaveArtifacts.WriteJson(config, "preflight.json", evidence);

        return new Result(
            Elevated: elevated,
            MarkerExists: markerExists,
            ShippingDirectoryRelativePath: shipDirectoryRelative,
            ShippingExecutableRelativePath: shippingExecutableRelative,
            ShippingExecutablePresent: shippingExecutablePresent,
            ShipFlavorProblem: shipFlavorProblem,
            FixtureEnvironmentVariables: fixtureEnvironmentVariables,
            RunnerGuardHeld: runnerGuardHeld,
            GpoBaselineComplete: gpoBeforeComplete,
            GpoAfterComplete: gpoAfterComplete,
            GpoUnchanged: gpoUnchanged,
            GpoBeforeDigest: gpoBefore?.Digest ?? "unavailable",
            GpoAfterDigest: gpoAfter?.Digest ?? "unavailable",
            GpoDifferences: gpoDifferences,
            GpoError: gpoError,
            NativeBaselineComplete: nativeBefore is not null,
            NativeAfterComplete: nativeAfter is not null,
            NativeUnchanged: nativeUnchanged,
            RuleCount: nativeBefore?.RuleCount,
            RuleCountAfter: nativeAfter?.RuleCount,
            FilterCounts: nativeBefore is null ? null : ToSortedCounts(nativeBefore.FilterCounts),
            FilterCountsAfter: nativeAfter is null ? null : ToSortedCounts(nativeAfter.FilterCounts),
            NativeBeforeDigest: nativeBefore?.Digest ?? "unavailable",
            NativeAfterDigest: nativeAfter?.Digest ?? "unavailable",
            NativeError: nativeError,
            CandidateIdentityAbsent: candidateIdentityAbsent,
            LiveWriteBlocked: true,
            LiveWriteBlockReason: LiveWriteBlockReason,
            PolicyWriteAttempts: 0,
            ShippingAppLaunches: 0,
            EvidenceArtifact: evidenceArtifact);
    }

    private static GpoGuard.Snapshot? TryCaptureGpo(out string? error)
    {
        try
        {
            error = null;
            return GpoGuard.Capture(GpoGuard.RealRoot);
        }
        catch (Exception exception)
        {
            error = exception.GetType().Name;
            return null;
        }
    }

    private static NativeSnapshot? TryCaptureNative(out string? error)
    {
        try
        {
            error = null;
            return CaptureLocalFirewallState();
        }
        catch (Exception exception) when (
            exception is CimException or InvalidOperationException or IOException or UnauthorizedAccessException or
            PlatformNotSupportedException or ArgumentException)
        {
            error = exception is CimException cimException
                ? $"{exception.GetType().Name}:{cimException.StatusCode}"
                : exception.GetType().Name;
            return null;
        }
    }

    internal static NativeSnapshot CaptureLocalFirewallState()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("The read-only firewall preflight requires Windows.");
        }

        var rows = new List<string>();
        var filterCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (Association association in FilterAssociations)
        {
            filterCounts.TryAdd(association.ResultClass, 0);
        }
        var policyRuleNames = new List<string>();
        int ruleCount = 0;

        using var sessionOptions = new DComSessionOptions();
        using CimSession session = CimSession.Create("localhost", sessionOptions);
        using CimOperationOptions queryOptions = CreatePolicyStoreOptions();
        foreach (CimInstance rule in session.QueryInstances(
            NativeNamespace,
            "WQL",
            $"SELECT * FROM {RuleClass}",
            queryOptions))
        {
            using (rule)
            {
                ruleCount++;
                string? policyRuleName = GetStringProperty(rule, "PolicyRuleName");
                string ruleIdentity = policyRuleName ?? GetStringProperty(rule, "InstanceID") ?? "missing-native-rule-name";
                policyRuleNames.Add(ruleIdentity);
                rows.Add(RuleClass + "|" + SerializeInstance(rule));

                foreach (Association association in FilterAssociations)
                {
                    using CimOperationOptions associationOptions = CreatePolicyStoreOptions();
                    foreach (CimInstance filter in session.EnumerateAssociatedInstances(
                        NativeNamespace,
                        rule,
                        association.AssociationClass,
                        association.ResultClass,
                        "GroupComponent",
                        "PartComponent",
                        associationOptions))
                    {
                        using (filter)
                        {
                            filterCounts[association.ResultClass]++;
                            rows.Add(association.AssociationClass + "|" + association.ResultClass + "|" + SerializeInstance(filter));
                        }
                    }
                }
            }
        }

        rows.Sort(StringComparer.Ordinal);
        string digestInput = "PolicyStore=localhost\n" + string.Join("\n", rows);
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(digestInput))).ToLowerInvariant();
        return new NativeSnapshot(digest, ruleCount, filterCounts, policyRuleNames);
    }

    private static CimOperationOptions CreatePolicyStoreOptions()
    {
        var options = new CimOperationOptions();
        options.SetCustomOption("PolicyStore", "localhost", CimType.String, mustComply: true);
        return options;
    }

    private static string SerializeInstance(CimInstance instance)
    {
        var properties = instance.CimInstanceProperties
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .Select(property => new StableProperty(
                property.Name,
                property.CimType.ToString(),
                property.Value?.GetType().FullName,
                StableValue(property.Value)))
            .ToArray();
        var value = new StableInstance(instance.CimSystemProperties.ClassName, properties);
        return JsonSerializer.Serialize(value);
    }

    private static object? StableValue(object? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value is byte[] bytes)
        {
            return Convert.ToBase64String(bytes);
        }

        if (value is CimInstance embedded)
        {
            return SerializeInstance(embedded);
        }

        if (value is Array array)
        {
            return array.Cast<object?>().Select(StableValue).ToArray();
        }

        if (value is DateTime dateTime)
        {
            return dateTime.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        }

        if (value is IFormattable formattable)
        {
            return formattable.ToString(null, CultureInfo.InvariantCulture);
        }

        return value.ToString();
    }

    private static string? GetStringProperty(CimInstance instance, string propertyName)
    {
        var property = instance.CimInstanceProperties
            .FirstOrDefault(candidate => string.Equals(candidate.Name, propertyName, StringComparison.OrdinalIgnoreCase));
        return property?.Value as string;
    }

    private static string ShipFlavorProblem(string shipDirectory, string shippingExecutable)
    {
        if (!File.Exists(shippingExecutable))
        {
            return "BwcSecpol.exe is missing.";
        }

        foreach (string assembly in ShipAssemblies)
        {
            string path = Path.Combine(shipDirectory, assembly);
            if (!File.Exists(path))
            {
                return $"Required shipping assembly is missing: {assembly}.";
            }

            IReadOnlyList<string> values;
            try
            {
                values = FlavorMetadata.ReadValues(path);
            }
            catch (Exception exception) when (exception is BadImageFormatException or InvalidDataException or IOException or UnauthorizedAccessException)
            {
                return $"Shipping assembly flavor could not be read from {assembly} ({exception.GetType().Name}).";
            }

            if (values.Count != 1 || !string.Equals(values[0], "ship", StringComparison.Ordinal))
            {
                return $"Shipping assembly {assembly} does not declare exactly {FlavorMetadata.AttributeName}=ship.";
            }
        }

        return string.Empty;
    }

    private static bool IsCompleteSnapshot(GpoGuard.Snapshot? snapshot) =>
        snapshot is not null &&
        !snapshot.Entries.Any(entry => entry.Kind.StartsWith("unreadable:", StringComparison.Ordinal));

    private static string JoinErrors(string? first, string? second)
    {
        string[] values = new string?[] { first, second }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .ToArray();
        return values.Length == 0 ? string.Empty : string.Join("; ", values);
    }

    private static IReadOnlyDictionary<string, int> ToSortedCounts(IReadOnlyDictionary<string, int> counts)
    {
        var sorted = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach ((string name, int count) in counts)
        {
            sorted.Add(name, count);
        }

        return sorted;
    }

    private static string ToRepoRelative(E2EConfig config, string path) =>
        Path.GetRelativePath(config.RepoRoot, path).Replace(Path.DirectorySeparatorChar, '/');

    private sealed record Association(string AssociationClass, string ResultClass);

    private sealed record StableProperty(string Name, string CimType, string? RuntimeType, object? Value);

    private sealed record StableInstance(string ClassName, IReadOnlyList<StableProperty> Properties);

    internal sealed record NativeSnapshot(
        string Digest,
        int RuleCount,
        IReadOnlyDictionary<string, int> FilterCounts,
        IReadOnlyList<string> PolicyRuleNames);

    private sealed record PreflightEvidence(
        int SchemaVersion,
        string RunId,
        string Rid,
        string Flavor,
        bool Elevated,
        bool RunnerGuardHeld,
        bool MarkerExists,
        string ShippingDirectory,
        string ShippingExecutable,
        bool ShippingExecutablePresent,
        string ShipFlavorProblem,
        IReadOnlyList<string> FixtureEnvironmentVariables,
        bool GpoBaselineComplete,
        bool GpoAfterComplete,
        bool GpoUnchanged,
        string? GpoBeforeDigest,
        string? GpoAfterDigest,
        IReadOnlyList<string> GpoDifferences,
        string GpoError,
        bool NativeBaselineComplete,
        bool NativeAfterComplete,
        bool NativeUnchanged,
        int? RuleCountBefore,
        int? RuleCountAfter,
        IReadOnlyDictionary<string, int>? FilterCountsBefore,
        IReadOnlyDictionary<string, int>? FilterCountsAfter,
        string? NativeBeforeDigest,
        string? NativeAfterDigest,
        string NativeError,
        bool CandidateIdentityAbsent,
        bool LiveWriteBlocked,
        string LiveWriteBlockReason,
        int PolicyWriteAttempts,
        int ShippingAppLaunches);

    internal sealed record Result(
        bool Elevated,
        bool MarkerExists,
        string ShippingDirectoryRelativePath,
        string ShippingExecutableRelativePath,
        bool ShippingExecutablePresent,
        string ShipFlavorProblem,
        IReadOnlyList<string> FixtureEnvironmentVariables,
        bool RunnerGuardHeld,
        bool GpoBaselineComplete,
        bool GpoAfterComplete,
        bool GpoUnchanged,
        string GpoBeforeDigest,
        string GpoAfterDigest,
        IReadOnlyList<string> GpoDifferences,
        string GpoError,
        bool NativeBaselineComplete,
        bool NativeAfterComplete,
        bool NativeUnchanged,
        int? RuleCount,
        int? RuleCountAfter,
        IReadOnlyDictionary<string, int>? FilterCounts,
        IReadOnlyDictionary<string, int>? FilterCountsAfter,
        string NativeBeforeDigest,
        string NativeAfterDigest,
        string NativeError,
        bool CandidateIdentityAbsent,
        bool LiveWriteBlocked,
        string LiveWriteBlockReason,
        int PolicyWriteAttempts,
        int ShippingAppLaunches,
        string EvidenceArtifact);
}

internal static class FirewallRealSaveArtifacts
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    internal static string WriteJson(E2EConfig config, string fileName, object value) =>
        WriteBytes(config, fileName, JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions));

    internal static string WriteBytes(E2EConfig config, string fileName, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(bytes);
        if (!E2EConfig.IsValidRunId(config.RunId) ||
            string.IsNullOrWhiteSpace(fileName) ||
            !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal) ||
            fileName is "." or "..")
        {
            throw new IOException("The firewall real-save artifact path is invalid.");
        }

        string artifactRoot = Path.GetFullPath(config.ArtifactsDir);
        string artifactDirectory = Path.GetFullPath(Path.Combine(
            artifactRoot,
            "secpol-firewall-real-save",
            config.RunId));
        string prefix = Path.TrimEndingDirectorySeparator(artifactRoot) + Path.DirectorySeparatorChar;
        if (!artifactDirectory.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("The firewall real-save evidence directory escaped the E2E artifacts root.");
        }

        EnsureNoReparseAncestors(artifactDirectory, artifactRoot);
        Directory.CreateDirectory(artifactDirectory);
        EnsureNoReparseAncestors(artifactDirectory, artifactRoot);

        string path = Path.GetFullPath(Path.Combine(artifactDirectory, fileName));
        string artifactPrefix = Path.TrimEndingDirectorySeparator(artifactDirectory) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(artifactPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("The firewall real-save evidence file escaped its run directory.");
        }

        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }

        return Path.GetRelativePath(config.RepoRoot, path).Replace(Path.DirectorySeparatorChar, '/');
    }

    private static void EnsureNoReparseAncestors(string path, string allowedRoot)
    {
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(allowedRoot));
        string current = Path.GetFullPath(path);
        while (current.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("The firewall real-save evidence path contains a reparse point.");
            }

            if (string.Equals(Path.TrimEndingDirectorySeparator(current), fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            current = Directory.GetParent(current)?.FullName ??
                throw new IOException("The firewall real-save evidence path did not reach the artifacts root.");
        }

        throw new IOException("The firewall real-save evidence path is outside the artifacts root.");
    }
}
