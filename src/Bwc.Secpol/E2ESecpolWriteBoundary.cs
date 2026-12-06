#if BWC_E2E
using System.Collections.Immutable;
using Bwc.Core;
using Bwc.SecurityPolicy;

namespace Bwc.Secpol;

/// <summary>Allows native reads in E2E flavor but refuses every write before calling its provider.</summary>
internal sealed class E2ESecpolReadOnlyProvider : ISecurityPolicyProvider
{
    private readonly ISecurityPolicyProvider _inner;

    public SecurityPolicyFamily Family => _inner.Family;

    public E2ESecpolReadOnlyProvider(ISecurityPolicyProvider inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    }

    public Task<SecurityPolicyFamilySnapshot> ReadAsync(
        SecurityPolicyReadRequest request,
        CancellationToken cancellationToken) => _inner.ReadAsync(request, cancellationToken);

    public Task<SecurityPolicyApplyResult> ApplyAsync(
        SecurityPolicyChangeSet changes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var error = new SecurityPolicyException(
            Family,
            "Apply",
            changes.Changes.FirstOrDefault()?.EntryId,
            new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, "E2EFixtureRequired"),
            "Security Policy writes require an explicit E2E fixture.");
        SecurityPolicyValidationResult validation = SecurityPolicyValidationResult.Invalid(
            changes.Changes.IsDefaultOrEmpty
                ? ImmutableArray.Create(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue))
                : changes.Changes.Select(change =>
                    new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, change.EntryId))
                    .ToImmutableArray());
        return Task.FromResult(new SecurityPolicyApplyResult(
            Family,
            changes.Target,
            cancellationToken.IsCancellationRequested
                ? SecurityPolicyApplyStatus.Cancelled
                : SecurityPolicyApplyStatus.ValidationRefused,
            Wrote: false,
            Validation: validation,
            Error: error));
    }
}

/// <summary>
/// A deliberately writable E2E provider used to prove the no-fixture wrapper blocks delegation.
/// If reached, it writes only a marker file under the current E2E data root.
/// </summary>
internal sealed class E2ESecpolWritableProbeProvider : ISecurityPolicyProvider
{
    internal const string ProbePathEnvironmentVariable = "BWC_E2E_SECPOL_WRITABLE_PROBE_PATH";
    private const string EntryId = "firewall.profile.domain.enabled";

    private readonly string _markerPath;

    public SecurityPolicyFamily Family => SecurityPolicyFamily.Firewall;

    private E2ESecpolWritableProbeProvider(string markerPath)
    {
        _markerPath = markerPath;
    }

    internal static ISecurityPolicyProvider? CreateIfRequested(SecurityPolicyFamily family)
    {
        string? configuredPath = Environment.GetEnvironmentVariable(ProbePathEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            return null;
        }

        if (family != SecurityPolicyFamily.Firewall)
        {
            throw ProbeError(family, "The writable E2E probe only supports Firewall.");
        }

        return new E2ESecpolWritableProbeProvider(ValidateMarkerPath(family, configuredPath));
    }

    public Task<SecurityPolicyFamilySnapshot> ReadAsync(
        SecurityPolicyReadRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Family != Family || request.Target != SecurityPolicyTarget.LocalMachine)
        {
            throw ProbeError(Family, "The writable E2E probe received an unsupported read request.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var definition = new SecurityPolicyEntryDefinition(
            EntryId,
            SecurityPolicyValueKind.Boolean,
            SecurityPolicyUnconstrainedValue.Instance);
        var value = new SecurityPolicyBooleanValue(true);
        var entry = new SecurityPolicyEntrySnapshot(
            definition,
            SecurityPolicyConfiguredValue.Configured(value),
            SecurityPolicyEffectiveValue.Available(value));
        var snapshot = new SecurityPolicyFamilySnapshot(
            Family,
            SecurityPolicyTarget.LocalMachine,
            "probe-1",
            DateTimeOffset.UtcNow,
            ImmutableArray.Create(new SecurityPolicyEntryReadOutcome(EntryId, SecurityPolicyEntryReadStatus.Read, entry)));
        return Task.FromResult(snapshot);
    }

    public Task<SecurityPolicyApplyResult> ApplyAsync(
        SecurityPolicyChangeSet changes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);
        cancellationToken.ThrowIfCancellationRequested();
        if (changes.Family != Family || changes.Target != SecurityPolicyTarget.LocalMachine ||
            !string.Equals(changes.ExpectedRevision, "probe-1", StringComparison.Ordinal) ||
            changes.Changes.Length != 1 || !string.Equals(changes.Changes[0].EntryId, EntryId, StringComparison.Ordinal))
        {
            throw ProbeError(Family, "The writable E2E probe received an unsupported change set.");
        }

        File.WriteAllText(_markerPath, "The no-fixture E2E write boundary was bypassed.");
        SecurityPolicyEntryChange change = changes.Changes[0];
        if (change is SecurityPolicySetValueChange { Value: SecurityPolicyBooleanValue boolean })
        {
            var definition = new SecurityPolicyEntryDefinition(
                EntryId,
                SecurityPolicyValueKind.Boolean,
                SecurityPolicyUnconstrainedValue.Instance);
            var value = new SecurityPolicyBooleanValue(boolean.Value);
            var entry = new SecurityPolicyEntrySnapshot(
                definition,
                SecurityPolicyConfiguredValue.Configured(value),
                SecurityPolicyEffectiveValue.Available(value));
            var snapshot = new SecurityPolicyFamilySnapshot(
                Family,
                SecurityPolicyTarget.LocalMachine,
                "probe-2",
                DateTimeOffset.UtcNow,
                ImmutableArray.Create(new SecurityPolicyEntryReadOutcome(EntryId, SecurityPolicyEntryReadStatus.Read, entry)));
            return Task.FromResult(new SecurityPolicyApplyResult(
                Family,
                changes.Target,
                SecurityPolicyApplyStatus.Complete,
                Wrote: true,
                Validation: SecurityPolicyValidationResult.Valid,
                RefreshedSnapshots: ImmutableArray.Create(snapshot)));
        }

        return Task.FromResult(new SecurityPolicyApplyResult(
            Family,
            changes.Target,
            SecurityPolicyApplyStatus.ValidationRefused,
            Wrote: false,
            Validation: SecurityPolicyValidationResult.Invalid(
                ImmutableArray.Create(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, EntryId)))));
    }

    private static string ValidateMarkerPath(SecurityPolicyFamily family, string configuredPath)
    {
        try
        {
            if (!Path.IsPathFullyQualified(configuredPath))
            {
                throw new ArgumentException("The E2E probe marker path must be absolute.");
            }

            string fullPath = Path.GetFullPath(configuredPath);
            string dataRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppPaths.BaseDirectory));
            string prefix = dataRoot + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fullPath, dataRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException("The E2E probe marker path is outside the run data root.");
            }

            string? directory = Path.GetDirectoryName(fullPath);
            if (directory is null || !Directory.Exists(directory))
            {
                throw new DirectoryNotFoundException("The E2E probe marker directory is missing.");
            }

            if (File.Exists(fullPath) && (File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
            {
                throw new UnauthorizedAccessException("The E2E probe marker must not be a reparse point.");
            }

            return fullPath;
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw ProbeError(family, "The E2E probe marker path is invalid.", error);
        }
    }

    private static SecurityPolicyException ProbeError(SecurityPolicyFamily family, string message, Exception? inner = null) =>
        new(
            family,
            "E2EProbe",
            null,
            new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, "E2EProbeRefused"),
            message,
            inner);
}
#endif
