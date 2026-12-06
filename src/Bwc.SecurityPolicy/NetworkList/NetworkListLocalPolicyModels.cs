using System.Collections.Immutable;

namespace Bwc.SecurityPolicy.NetworkList;

public enum NetworkListLocalPolicySourceStatus
{
    Available,
    Missing,
    Denied,
    Malformed,
    Failed,
    Unavailable,
}

public enum NetworkListLocalPolicyRecordClassification
{
    Value,
    Directive,
    Opaque,
}

/// <summary>A canonical parsed Machine Registry.pol model entry under the Network List signature policy subtree.</summary>
public sealed record NetworkListLocalPolicyRecord(
    string Identity,
    string Source,
    string Key,
    string ValueName,
    uint RegistryType,
    string RegistryTypeName,
    NetworkListLocalPolicyRecordClassification Classification,
    string StoredData,
    int DataByteCount,
    bool StoredDataTruncated) : SecurityPolicyValue;

/// <summary>
/// A read-only snapshot of parsed unique local machine policy entries; it does not represent classic rows or effective
/// policy.
/// </summary>
public sealed record NetworkListLocalPolicyInventory(
    NetworkListLocalPolicySourceStatus Status,
    string Source,
    string SourcePath,
    string SnapshotIdentity,
    int ParsedUniqueEntryCount,
    ImmutableArray<NetworkListLocalPolicyRecord> DisplayedRecords,
    bool RecordsTruncated,
    bool StoredDataTruncated,
    string? ErrorCode,
    string? ErrorDetail) : SecurityPolicyValue;
