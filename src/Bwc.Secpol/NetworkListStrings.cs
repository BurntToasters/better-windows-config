using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.NetworkList;
using Bwc.UI;

namespace Bwc.Secpol;

internal static class NetworkListStrings
{
    private const string ResourceMap = "Bwc.Secpol/Resources";

    public static string Get(string key) => ResourceStrings.GetOrKey(
        ResourceMap,
        "NetworkList/" + key,
        "Network List Manager",
        Log.Warn);

    public static string Format(string key, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), arguments);

    public static string FormatPageStatus(SecurityPolicyFamilySnapshot snapshot)
    {
        SecurityPolicyException? error = NetworkListPolicyProvider.GetEnumerationError(snapshot);
        string policy = FormatLocalPolicyStatus(NetworkListPolicyProvider.GetLocalPolicyInventory(snapshot));
        if (error is not null)
        {
            string code = error.NativeErrorCode?.Code ?? Get("Unknown");
            return Format("RuntimeEnumerationFailed", code) + " " + policy;
        }

        return Format("RuntimeNetworksCount", NetworkListPolicyProvider.GetRuntimeNetworkCount(snapshot)) + " " + policy;
    }

    public static string FormatLocalPolicyStatus(NetworkListLocalPolicyInventory? inventory)
    {
        if (inventory is null)
        {
            return Get("LocalPolicyInventoryUnavailable");
        }

        string snapshot = inventory.SnapshotIdentity.Length >= 12
            ? inventory.SnapshotIdentity[..12]
            : inventory.SnapshotIdentity;
        if (inventory.Status == NetworkListLocalPolicySourceStatus.Unavailable)
        {
            return Format("LocalPolicyUnavailable", inventory.ErrorCode ?? Get("Unknown"), snapshot);
        }

        return inventory.Status switch
        {
            NetworkListLocalPolicySourceStatus.Available => Format(
                "LocalPolicyAvailable",
                inventory.ParsedUniqueEntryCount,
                inventory.Source,
                snapshot,
                inventory.RecordsTruncated ? Get("LocalPolicyRecordsTruncated") : string.Empty,
                inventory.StoredDataTruncated ? Get("LocalPolicyDataTruncated") : string.Empty),
            NetworkListLocalPolicySourceStatus.Missing => Format("LocalPolicyMissing", inventory.Source, snapshot),
            NetworkListLocalPolicySourceStatus.Denied => Format("LocalPolicyDenied", inventory.Source, inventory.ErrorCode ?? Get("Unknown"), snapshot),
            NetworkListLocalPolicySourceStatus.Malformed => Format("LocalPolicyMalformed", inventory.Source, inventory.ErrorCode ?? Get("Unknown"), snapshot),
            _ => Format("LocalPolicyFailed", inventory.Source, inventory.ErrorCode ?? Get("Unknown"), snapshot),
        };
    }

    public static string FormatDescription(NetworkListRuntimeValue value)
    {
        var parts = new List<string>
        {
            string.IsNullOrWhiteSpace(value.Description)
                ? Get("RuntimeDescriptionUnavailable")
                : Format("RuntimeDescription", value.Description),
            Format("RuntimeCategory", Category(value.Category)),
            value.IsConnected switch
            {
                true => Get("Connected"),
                false => Get("Disconnected"),
                null => Format("RuntimeFieldUnavailable", Get("Connected")),
            },
            value.IsConnectedToInternet switch
            {
                true => Get("Internet"),
                false => Get("NoInternet"),
                null => Format("RuntimeFieldUnavailable", Get("Internet")),
            },
            Format("RuntimeDomainType", DomainType(value.DomainType)),
            Format("RuntimeNetworkClass", NetworkClass(value)),
        };

        foreach (NetworkListPropertyObservation property in value.Properties.IsDefault
                     ? ImmutableArray<NetworkListPropertyObservation>.Empty
                     : value.Properties)
        {
            parts.Add(property.Name + "=" + PropertyValue(property));
        }

        foreach (SecurityPolicyException error in value.Errors.IsDefault
                     ? ImmutableArray<SecurityPolicyException>.Empty
                     : value.Errors)
        {
            parts.Add(Format("RuntimeReadError", error.Operation, error.NativeErrorCode?.Code ?? Get("Unknown")));
        }

        return string.Join("; ", parts);
    }

    private static string Category(uint? category) => category switch
    {
        0 => Get("CategoryPublic"),
        1 => Get("CategoryPrivate"),
        2 => Get("CategoryDomainAuthenticated"),
        { } unknown => Format("UnknownNumber", unknown),
        null => Get("Unknown"),
    };

    private static string DomainType(uint? domainType) => domainType switch
    {
        0 => Get("DomainNonDomain"),
        1 => Get("DomainNetwork"),
        2 => Get("DomainAuthenticated"),
        { } unknown => Format("UnknownNumber", unknown),
        null => Get("Unknown"),
    };

    private static string NetworkClass(NetworkListRuntimeValue value)
    {
        NetworkListPropertyObservation? property = value.Properties.IsDefault
            ? null
            : value.Properties.FirstOrDefault(item => item.Name == "NA_NetworkClass");
        return property?.Status == NetworkListPropertyReadStatus.Read && property.Value is uint raw
            ? raw switch
            {
                1 => Get("ClassIdentifying"),
                2 => Get("ClassIdentified"),
                3 => Get("ClassUnidentified"),
                _ => Format("UnknownNumber", raw),
            }
            : Get("Unknown");
    }

    private static string PropertyValue(NetworkListPropertyObservation property) => property.Status switch
    {
        NetworkListPropertyReadStatus.Read when property.Value is bool boolean => boolean.ToString(CultureInfo.InvariantCulture),
        NetworkListPropertyReadStatus.Read when property.Value is uint unsigned => unsigned.ToString(CultureInfo.InvariantCulture),
        NetworkListPropertyReadStatus.Read => Format("UnsupportedVariant", VariantName(property.VariantType)),
        NetworkListPropertyReadStatus.Failed when property.HResult is { } hresult => Format("HResultUnavailable", NetworkListPolicyProvider.FormatHResult(hresult)),
        NetworkListPropertyReadStatus.Failed => Get("Unavailable"),
        NetworkListPropertyReadStatus.Unsupported => Format("UnsupportedVariant", VariantName(property.VariantType)),
        _ => Get("Unknown"),
    };

    private static string VariantName(ushort? variantType) => variantType is { } raw
        ? Enum.IsDefined(typeof(VarEnum), (VarEnum)raw) ? ((VarEnum)raw).ToString() : $"VT_{raw}"
        : Get("Unknown");
}
