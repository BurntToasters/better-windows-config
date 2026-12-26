using System.Globalization;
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

        string error = inventory.ErrorCode ?? Get("Unknown");
        if (inventory.Status != NetworkListLocalPolicySourceStatus.Available)
        {
            return inventory.Status switch
            {
                NetworkListLocalPolicySourceStatus.Unavailable => Format("LocalPolicyUnavailable", error),
                NetworkListLocalPolicySourceStatus.Missing => Format("LocalPolicyMissing", inventory.Source),
                NetworkListLocalPolicySourceStatus.Denied => Format("LocalPolicyDenied", inventory.Source, error),
                NetworkListLocalPolicySourceStatus.Malformed => Format("LocalPolicyMalformed", inventory.Source, error),
                _ => Format("LocalPolicyFailed", inventory.Source, error),
            };
        }

        string status = Format("LocalPolicyAvailable", inventory.ParsedUniqueEntryCount, inventory.Source);
        if (inventory.RecordsTruncated)
        {
            status += " " + Get("LocalPolicyRecordsTruncated");
        }

        return inventory.StoredDataTruncated ? status + " " + Get("LocalPolicyDataTruncated") : status;
    }

    public static string FormatDescription(NetworkListRuntimeValue value)
    {
        var parts = new List<string>
        {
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
            Format("RuntimeSetByPolicy", FlaggedParts(value, "SetByPolicy")),
            Format("RuntimeReadOnly", FlaggedParts(value, "ReadOnly")),
        };
        if (!string.IsNullOrWhiteSpace(value.Description))
        {
            parts.Insert(0, value.Description);
        }

        parts.AddRange((value.Errors.IsDefault ? [] : value.Errors)
            .Select(error => Format("RuntimeReadError", error.NativeErrorCode?.Code ?? Get("Unknown"))));
        return string.Join("; ", parts);
    }

    /// <summary>Names the parts of a network that have a flag. A part whose flag was not read is named as unknown.</summary>
    private static string FlaggedParts(NetworkListRuntimeValue value, string flag)
    {
        var names = new List<string>();
        foreach ((string part, string labelKey) in new[]
                 {
                     ("Name", "RuntimePartName"),
                     ("Icon", "RuntimePartIcon"),
                     ("Description", "RuntimePartDescription"),
                     ("Category", "RuntimePartCategory"),
                 })
        {
            object? read = (value.Properties.IsDefault ? [] : value.Properties).FirstOrDefault(property =>
                property.Name == "NA_" + part + flag && property.Status == NetworkListPropertyReadStatus.Read)?.Value;
            if (read is not bool set)
            {
                names.Add(Format("RuntimePartUnknownFormat", Get(labelKey)));
            }
            else if (set)
            {
                names.Add(Get(labelKey));
            }
        }

        return names.Count == 0 ? Get("RuntimePartNone") : string.Join(", ", names);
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
}
