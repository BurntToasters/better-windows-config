using System.Collections.Immutable;

namespace Bwc.SecurityPolicy.NetworkList;

public enum NetworkListPropertyReadStatus
{
    Read,
    Failed,
    Unsupported
}

/// <summary>A detached scalar observed through an NLM network's property bag.</summary>
public sealed record NetworkListPropertyObservation(
    string Name,
    NetworkListPropertyReadStatus Status,
    ushort? VariantType,
    object? Value,
    int? HResult);

/// <summary>Read-only runtime information for one Network List Manager network.</summary>
public sealed record NetworkListRuntimeValue(
    Guid? NetworkId,
    string Name,
    string Description,
    uint? Category,
    uint? DomainType,
    bool? IsConnected,
    bool? IsConnectedToInternet,
    ImmutableArray<NetworkListPropertyObservation> Properties,
    ImmutableArray<SecurityPolicyException> Errors) : SecurityPolicyValue;

/// <summary>A completed native runtime enumeration or its typed failure.</summary>
public sealed record NetworkListRuntimeReadResult(
    ImmutableArray<NetworkListRuntimeValue> Networks,
    SecurityPolicyException? Error = null);

#if BWC_E2E
/// <summary>Substitutes deterministic runtime network observations only in E2E flavor.</summary>
public interface INetworkListRuntimeReaderForE2E
{
    NetworkListRuntimeReadResult Read(CancellationToken cancellationToken);
}
#endif
