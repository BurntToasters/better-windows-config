using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Bwc.Gpo.Store;

namespace Bwc.SecurityPolicy.NetworkList;

/// <summary>Reads runtime Network List Manager data and the separate read-only local machine GPO record source.</summary>
public sealed class NetworkListPolicyProvider : ISecurityPolicyProvider
{
    public const string RuntimeEntryPrefix = "network-list.runtime.";
    public const string RuntimeEnumerationFailureEntryId = "network-list.runtime-enumeration";
    public const string LocalPolicyInventoryEntryId = "network-list.local-policy.inventory";
    public const string LocalPolicyRecordEntryPrefix = "network-list.local-policy.record.";

    private readonly NetworkListNativeReader _nativeReader = new();
    private readonly NetworkListLocalPolicyReader? _localPolicyReader;
#if BWC_E2E
    private readonly INetworkListRuntimeReaderForE2E? _readerForE2E;

    /// <summary>
    /// Creates a native runtime reader or E2E fixture readers. E2E local GPO reads require an explicit sandbox store.
    /// </summary>
    public NetworkListPolicyProvider(INetworkListRuntimeReaderForE2E? readerForE2E = null, GpoStore? localPolicyStore = null)
    {
        _readerForE2E = readerForE2E;
        _localPolicyReader = localPolicyStore is null ? null : new NetworkListLocalPolicyReader(localPolicyStore);
    }
#else
    /// <summary>Creates read-only runtime and local-machine GPO readers.</summary>
    public NetworkListPolicyProvider()
    {
        _localPolicyReader = new NetworkListLocalPolicyReader(new GpoStore(new SystemGpoStorePolicy()));
    }
#endif

    /// <inheritdoc />
    public SecurityPolicyFamily Family => SecurityPolicyFamily.NetworkList;

    /// <inheritdoc />
    public Task<SecurityPolicyFamilySnapshot> ReadAsync(
        SecurityPolicyReadRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);
        return Task.Run(() => ReadCore(cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public Task<SecurityPolicyApplyResult> ApplyAsync(
        SecurityPolicyChangeSet changes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(new SecurityPolicyApplyResult(
                Family,
                changes.Target,
                SecurityPolicyApplyStatus.Cancelled,
                Wrote: false,
                Operations: ImmutableArray<SecurityPolicyApplyOperation>.Empty));
        }

        if (changes.Family != Family || changes.Target != SecurityPolicyTarget.LocalMachine)
        {
            var invalidTarget = new SecurityPolicyException(
                Family,
                "ApplyNetworkListPolicy",
                null,
                new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, "InvalidTarget"),
                "Network List Manager runtime information supports only local-machine reads.");
            return Task.FromResult(new SecurityPolicyApplyResult(
                Family,
                changes.Target,
                SecurityPolicyApplyStatus.ValidationRefused,
                Wrote: false,
                Validation: SecurityPolicyValidationResult.Invalid(ImmutableArray.Create(
                    new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidTarget))),
                Operations: ImmutableArray<SecurityPolicyApplyOperation>.Empty,
                Error: invalidTarget));
        }

        ImmutableArray<SecurityPolicyEntryChange> requested = changes.Changes.IsDefault
            ? ImmutableArray<SecurityPolicyEntryChange>.Empty
            : changes.Changes;
        if (requested.IsEmpty)
        {
            return Task.FromResult(new SecurityPolicyApplyResult(
                Family,
                changes.Target,
                SecurityPolicyApplyStatus.NoOp,
                Wrote: false,
                Validation: SecurityPolicyValidationResult.Valid,
                Operations: ImmutableArray<SecurityPolicyApplyOperation>.Empty));
        }

        ImmutableArray<SecurityPolicyValidationError> errors = requested
            .Select(change => new SecurityPolicyValidationError(
                SecurityPolicyValidationErrorCode.UnsupportedValue,
                change.EntryId))
            .ToImmutableArray();
        var error = new SecurityPolicyException(
            Family,
            "ApplyNetworkListPolicy",
            null,
            new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, "ReadOnlyProvider"),
            "Network List Manager runtime observations are read only; no network properties were changed.");
        return Task.FromResult(new SecurityPolicyApplyResult(
            Family,
            changes.Target,
            SecurityPolicyApplyStatus.ValidationRefused,
            Wrote: false,
            Validation: SecurityPolicyValidationResult.Invalid(errors),
            Operations: ImmutableArray.Create(new SecurityPolicyApplyOperation(
                "ApplyNetworkListPolicy",
                requested.Select(change => change.EntryId).ToImmutableArray(),
                SecurityPolicyOperationStatus.NotStarted)),
            Error: error));
    }

    public static bool IsRuntimeNetworkEntry(string entryId) =>
        entryId.StartsWith(RuntimeEntryPrefix, StringComparison.Ordinal) &&
        !string.Equals(entryId, RuntimeEnumerationFailureEntryId, StringComparison.Ordinal);

    public static bool IsLocalPolicyRecordEntry(string entryId) =>
        entryId.StartsWith(LocalPolicyRecordEntryPrefix, StringComparison.Ordinal);

    public static NetworkListLocalPolicyInventory? GetLocalPolicyInventory(SecurityPolicyFamilySnapshot snapshot) =>
        snapshot.Entries.FirstOrDefault(outcome =>
            string.Equals(outcome.EntryId, LocalPolicyInventoryEntryId, StringComparison.Ordinal))?
            .Entry?.Configured.Value as NetworkListLocalPolicyInventory;

    public static NetworkListLocalPolicyRecord? GetLocalPolicyRecord(SecurityPolicyEntryReadOutcome outcome) =>
        outcome.Entry?.Configured.Value as NetworkListLocalPolicyRecord;

    public static ImmutableArray<SecurityPolicyEntryReadOutcome> GetLocalPolicyRecordOutcomes(SecurityPolicyFamilySnapshot snapshot) =>
        snapshot.Entries.Where(outcome => IsLocalPolicyRecordEntry(outcome.EntryId)).ToImmutableArray();

    public static string GetRuntimeEntryId(Guid networkId) =>
        RuntimeEntryPrefix + networkId.ToString("D");

    public static NetworkListRuntimeValue? GetRuntimeValue(SecurityPolicyEntryReadOutcome outcome) =>
        outcome.Entry?.Effective.Value as NetworkListRuntimeValue;

    public static string GetDisplayName(SecurityPolicyEntryReadOutcome outcome)
    {
        NetworkListRuntimeValue? value = GetRuntimeValue(outcome);
        return !string.IsNullOrWhiteSpace(value?.Name)
            ? value.Name
            : value?.NetworkId is { } networkId
                ? $"Unknown network ({networkId:D})"
                : "Unknown network";
    }

    public static int GetRuntimeNetworkCount(SecurityPolicyFamilySnapshot snapshot) =>
        snapshot.Entries.Count(outcome => IsRuntimeNetworkEntry(outcome.EntryId));

    public static SecurityPolicyException? GetEnumerationError(SecurityPolicyFamilySnapshot snapshot) =>
        snapshot.Entries.FirstOrDefault(outcome =>
            string.Equals(outcome.EntryId, RuntimeEnumerationFailureEntryId, StringComparison.Ordinal))?.Error;

    private SecurityPolicyFamilySnapshot ReadCore(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        NetworkListRuntimeReadResult read;
        try
        {
#if BWC_E2E
            read = _readerForE2E?.Read(cancellationToken) ?? _nativeReader.Read(cancellationToken);
#else
            read = _nativeReader.Read(cancellationToken);
#endif
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            read = new NetworkListRuntimeReadResult(
                ImmutableArray<NetworkListRuntimeValue>.Empty,
                ProviderError("EnumerateRuntimeNetworks", "RuntimeEnumerationFailed", error.HResult, error));
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (read.Error is null && read.Networks.IsDefault)
        {
            read = new NetworkListRuntimeReadResult(
                ImmutableArray<NetworkListRuntimeValue>.Empty,
                ProviderError("ValidateRuntimeNetworkResult", "InvalidRuntimeResult", hresult: null));
        }

        var entries = ImmutableArray.CreateBuilder<SecurityPolicyEntryReadOutcome>();
        if (read.Error is not null)
        {
            entries.Add(new SecurityPolicyEntryReadOutcome(
                RuntimeEnumerationFailureEntryId,
                SecurityPolicyEntryReadStatus.Failed,
                Error: read.Error));
        }
        else if (!read.Networks.IsDefault)
        {
            var seenIds = new HashSet<Guid>();
            for (int index = 0; index < read.Networks.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                NetworkListRuntimeValue value = read.Networks[index];
                string entryId = value.NetworkId is { } id && id != Guid.Empty
                    ? GetRuntimeEntryId(id)
                    : RuntimeEntryPrefix + "unidentified-" + index.ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
                var errors = value.Errors.IsDefault ? ImmutableArray<SecurityPolicyException>.Empty : value.Errors;
                if (!value.NetworkId.HasValue || value.NetworkId.Value == Guid.Empty)
                {
                    errors = errors.Add(ProviderError(
                        "ValidateRuntimeNetworkIdentity",
                        "MissingNetworkId",
                        hresult: null,
                        inner: null,
                        entryId: entryId));
                }

                if (value.NetworkId is { } identity && identity != Guid.Empty && !seenIds.Add(identity))
                {
                    errors = errors.Add(ProviderError(
                        "ValidateRuntimeNetworkIdentity",
                        "DuplicateNetworkId",
                        hresult: null,
                        inner: null,
                        entryId: entryId));
                }

                value = value with { Errors = errors };

                SecurityPolicyEntryReadStatus status = errors.Length == 0
                    ? SecurityPolicyEntryReadStatus.Read
                    : errors.Any(item => item.NativeErrorCode?.Code == "UnsupportedVariant")
                        ? SecurityPolicyEntryReadStatus.Unsupported
                        : SecurityPolicyEntryReadStatus.Failed;
                var definition = new SecurityPolicyEntryDefinition(
                    entryId,
                    SecurityPolicyValueKind.String,
                    SecurityPolicyUnconstrainedValue.Instance);
                var entry = new SecurityPolicyEntrySnapshot(
                    definition,
                    SecurityPolicyConfiguredValue.Unknown,
                    SecurityPolicyEffectiveValue.Available(value));
                entries.Add(new SecurityPolicyEntryReadOutcome(entryId, status, entry, errors.FirstOrDefault()));
            }
        }

        NetworkListLocalPolicyInventory localPolicy = _localPolicyReader?.Read(cancellationToken) ?? UnconfiguredLocalPolicy();
        entries.Add(LocalPolicyInventoryOutcome(localPolicy));
        foreach (NetworkListLocalPolicyRecord record in localPolicy.DisplayedRecords)
        {
            entries.Add(LocalPolicyRecordOutcome(record));
        }

        ImmutableArray<SecurityPolicyEntryReadOutcome> outcomes = entries.ToImmutable();
        string revision = CreateRevision(outcomes);
        return new SecurityPolicyFamilySnapshot(
            Family,
            SecurityPolicyTarget.LocalMachine,
            revision,
            DateTimeOffset.UtcNow,
            outcomes);
    }

    private static string CreateRevision(ImmutableArray<SecurityPolicyEntryReadOutcome> outcomes)
    {
        var text = new StringBuilder();
        foreach (SecurityPolicyEntryReadOutcome outcome in outcomes)
        {
            text.Append(outcome.EntryId).Append('\0').Append((int)outcome.Status).Append('\0');
            if (GetRuntimeValue(outcome) is { } value)
            {
                text.Append(value.NetworkId?.ToString("D")).Append('\0')
                    .Append(value.Name).Append('\0').Append(value.Description).Append('\0')
                    .Append(value.Category?.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('\0')
                    .Append(value.DomainType?.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('\0')
                    .Append(value.IsConnected?.ToString()).Append('\0')
                    .Append(value.IsConnectedToInternet?.ToString()).Append('\0');
                foreach (NetworkListPropertyObservation property in value.Properties.IsDefault
                             ? ImmutableArray<NetworkListPropertyObservation>.Empty
                             : value.Properties)
                {
                    text.Append(property.Name).Append('\0').Append((int)property.Status).Append('\0')
                        .Append(property.VariantType).Append('\0').Append(property.Value).Append('\0')
                        .Append(property.HResult).Append('\0');
                }

                foreach (SecurityPolicyException valueError in value.Errors.IsDefault
                             ? ImmutableArray<SecurityPolicyException>.Empty
                             : value.Errors)
                {
                    text.Append(valueError.Operation).Append('\0')
                        .Append(valueError.NativeErrorCode?.Kind).Append(':')
                        .Append(valueError.NativeErrorCode?.Code).Append('\0');
                }
            }

            if (outcome.Entry?.Configured.Value is NetworkListLocalPolicyInventory localPolicy)
            {
                text.Append(localPolicy.SnapshotIdentity).Append('\0');
            }

            if (outcome.Error is { } error)
            {
                text.Append(error.Operation).Append('\0')
                    .Append(error.NativeErrorCode?.Kind).Append(':')
                    .Append(error.NativeErrorCode?.Code).Append('\0');
            }
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static NetworkListLocalPolicyInventory UnconfiguredLocalPolicy()
    {
        const string identitySource = "network-list-local-policy-source-unconfigured";
        string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identitySource))).ToLowerInvariant();
        return new NetworkListLocalPolicyInventory(
            NetworkListLocalPolicySourceStatus.Unavailable,
            NetworkListLocalPolicyReader.SourceLabel,
            string.Empty,
            identity,
            0,
            ImmutableArray<NetworkListLocalPolicyRecord>.Empty,
            false,
            false,
            "LocalSourceNotConfigured",
            "No local machine GPO source was configured for this E2E run.");
    }

    private static SecurityPolicyEntryReadOutcome LocalPolicyInventoryOutcome(NetworkListLocalPolicyInventory inventory)
    {
        SecurityPolicyEntryReadStatus status = inventory.Status switch
        {
            NetworkListLocalPolicySourceStatus.Available or NetworkListLocalPolicySourceStatus.Missing => SecurityPolicyEntryReadStatus.Read,
            NetworkListLocalPolicySourceStatus.Denied => SecurityPolicyEntryReadStatus.Denied,
            NetworkListLocalPolicySourceStatus.Malformed or NetworkListLocalPolicySourceStatus.Failed => SecurityPolicyEntryReadStatus.Failed,
            _ => SecurityPolicyEntryReadStatus.Unknown,
        };
        var definition = new SecurityPolicyEntryDefinition(
            LocalPolicyInventoryEntryId,
            SecurityPolicyValueKind.String,
            SecurityPolicyUnconstrainedValue.Instance);
        var entry = new SecurityPolicyEntrySnapshot(
            definition,
            SecurityPolicyConfiguredValue.Configured(inventory),
            SecurityPolicyEffectiveValue.Unknown);
        SecurityPolicyException? error = status is SecurityPolicyEntryReadStatus.Denied or SecurityPolicyEntryReadStatus.Failed or SecurityPolicyEntryReadStatus.Unknown
            ? LocalPolicyError(inventory)
            : null;
        return new SecurityPolicyEntryReadOutcome(LocalPolicyInventoryEntryId, status, entry, error);
    }

    private static SecurityPolicyEntryReadOutcome LocalPolicyRecordOutcome(NetworkListLocalPolicyRecord record)
    {
        string entryId = LocalPolicyRecordEntryPrefix + record.Identity;
        var definition = new SecurityPolicyEntryDefinition(
            entryId,
            SecurityPolicyValueKind.String,
            SecurityPolicyUnconstrainedValue.Instance);
        var entry = new SecurityPolicyEntrySnapshot(
            definition,
            SecurityPolicyConfiguredValue.Configured(record),
            SecurityPolicyEffectiveValue.Unknown);
        return new SecurityPolicyEntryReadOutcome(entryId, SecurityPolicyEntryReadStatus.Read, entry);
    }

    private static SecurityPolicyException LocalPolicyError(NetworkListLocalPolicyInventory inventory)
    {
        string code = inventory.ErrorCode ?? "LocalPolicyReadFailed";
        SecurityPolicyNativeErrorCode native = inventory.Status == NetworkListLocalPolicySourceStatus.Denied
            ? new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Win32, "5")
            : new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, code);
        string message = inventory.ErrorDetail ?? "The local machine Registry.pol source is unavailable.";
        return new SecurityPolicyException(
            SecurityPolicyFamily.NetworkList,
            "ReadLocalMachineRegistryPol",
            LocalPolicyInventoryEntryId,
            native,
            message);
    }

    private static void ValidateRequest(SecurityPolicyReadRequest request)
    {
        if (request.Family != SecurityPolicyFamily.NetworkList || request.Target != SecurityPolicyTarget.LocalMachine)
        {
            throw new SecurityPolicyException(
                SecurityPolicyFamily.NetworkList,
                "ValidateNetworkListReadRequest",
                null,
                new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, "InvalidTarget"),
                "Network List Manager reads support only the local machine target.");
        }
    }

    internal static SecurityPolicyException ProviderError(
        string operation,
        string code,
        int? hresult,
        Exception? inner = null,
        string? entryId = null) =>
        new(
            SecurityPolicyFamily.NetworkList,
            operation,
            entryId,
            new SecurityPolicyNativeErrorCode(
                hresult is null ? SecurityPolicyNativeErrorKind.Provider : SecurityPolicyNativeErrorKind.HResult,
                hresult is null ? code : FormatHResult(hresult.Value)),
            $"Network List Manager operation '{operation}' failed ({(hresult is null ? code : FormatHResult(hresult.Value))}).",
            inner);

    public static string FormatHResult(int hresult) => $"0x{unchecked((uint)hresult):X8}";
}
