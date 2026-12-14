#if BWC_E2E
using System.Collections.Immutable;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.NetworkList;

namespace Bwc.Secpol;

/// <summary>Selects read-only Network List Manager samples from explicit E2E-only input.</summary>
internal static class E2ESecpolNetworkListFixtureProvider
{
    internal const string FixtureEnvironmentVariable = "BWC_E2E_SECPOL_NETWORK_LIST_FIXTURE";
    internal const string LocalGpoRootEnvironmentVariable = "BWC_E2E_SECPOL_NETWORK_LIST_GPO_ROOT";
    internal const string LocalGpoFixtureEnvironmentVariable = "BWC_E2E_SECPOL_NETWORK_LIST_GPO_FIXTURE";
    internal const string DataRootEnvironmentVariable = "BWC_DATA_ROOT";

    internal static ISecurityPolicyProvider? CreateIfRequested()
    {
        string? runtimeFixture = Environment.GetEnvironmentVariable(FixtureEnvironmentVariable);
        string? localGpoFixture = Environment.GetEnvironmentVariable(LocalGpoFixtureEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(runtimeFixture) && string.IsNullOrWhiteSpace(localGpoFixture)) return null;

        INetworkListRuntimeReaderForE2E? reader = null;
        if (!string.IsNullOrWhiteSpace(runtimeFixture))
        {
            NetworkListRuntimeReadResult result = runtimeFixture.Trim().ToLowerInvariant() switch
            {
                "populated" => new NetworkListRuntimeReadResult(ImmutableArray.Create(PopulatedNetwork())),
                "empty" => new NetworkListRuntimeReadResult(ImmutableArray<NetworkListRuntimeValue>.Empty),
                "failed" => new NetworkListRuntimeReadResult(
                    ImmutableArray<NetworkListRuntimeValue>.Empty,
                    new SecurityPolicyException(
                        SecurityPolicyFamily.NetworkList,
                        "EnumerateRuntimeNetworks",
                        null,
                        new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.HResult, "0x80004005"),
                        "Network List Manager runtime enumeration failed (0x80004005).")),
                _ => throw new SecurityPolicyException(
                    SecurityPolicyFamily.NetworkList,
                    "ValidateNetworkListFixture",
                    null,
                    new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, "InvalidFixture"),
                    "The isolated Network List Manager fixture value is not recognized."),
            };
            reader = new FixtureReader(result);
        }

        GpoStore? store = string.IsNullOrWhiteSpace(localGpoFixture)
            ? null
            : OpenLocalGpoFixture(localGpoFixture);
        return new NetworkListPolicyProvider(reader, store);
    }

    private static GpoStore OpenLocalGpoFixture(string fixture)
    {
        if (!string.Equals(fixture.Trim(), "read", StringComparison.OrdinalIgnoreCase))
        {
            throw new SecurityPolicyException(
                SecurityPolicyFamily.NetworkList,
                "ValidateNetworkListGpoFixture",
                null,
                new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, "InvalidFixture"),
                "The local machine GPO E2E provider accepts only a pre-seeded sandbox source in read mode.");
        }

        string root = Environment.GetEnvironmentVariable(LocalGpoRootEnvironmentVariable) ?? string.Empty;
        string dataRoot = Environment.GetEnvironmentVariable(DataRootEnvironmentVariable) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(dataRoot))
        {
            throw new SecurityPolicyException(
                SecurityPolicyFamily.NetworkList,
                "ValidateNetworkListGpoFixture",
                null,
                new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, "FixtureRootRequired"),
                "The local GPO fixture requires explicit sandbox and run-data roots.");
        }

        var policy = new SandboxGpoStorePolicy(root, dataRoot);
        return new GpoStore(policy);
    }

    private static NetworkListRuntimeValue PopulatedNetwork()
    {
        var properties = ImmutableArray.CreateBuilder<NetworkListPropertyObservation>(9);
        properties.Add(new NetworkListPropertyObservation(
            "NA_NetworkClass",
            NetworkListPropertyReadStatus.Read,
            23,
            2U,
            null));
        foreach (string name in new[]
                 {
                     "NA_NameSetByPolicy", "NA_IconSetByPolicy", "NA_DescriptionSetByPolicy", "NA_CategorySetByPolicy",
                     "NA_NameReadOnly", "NA_IconReadOnly", "NA_DescriptionReadOnly", "NA_CategoryReadOnly",
                 })
        {
            properties.Add(new NetworkListPropertyObservation(
                name,
                NetworkListPropertyReadStatus.Read,
                11,
                false,
                null));
        }

        return new NetworkListRuntimeValue(
            Guid.Parse("4df5779e-3219-4d93-89f5-1d5b6b748aea"),
            "BWC E2E Public Network",
            "E2E fixture description",
            0,
            0,
            true,
            true,
            properties.ToImmutable(),
            ImmutableArray<SecurityPolicyException>.Empty);
    }

    private sealed class FixtureReader : INetworkListRuntimeReaderForE2E
    {
        private readonly NetworkListRuntimeReadResult _result;

        public FixtureReader(NetworkListRuntimeReadResult result) => _result = result;

        public NetworkListRuntimeReadResult Read(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return _result;
        }
    }
}
#endif
