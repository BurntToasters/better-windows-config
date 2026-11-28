using System.Globalization;
using Bwc.Gpo.Store;

namespace Bwc.E2E.Gpedit;

/// <summary>Builds a large valuePrefix policy fixture for the Show Contents UI and Apply regression.</summary>
internal static class GpeditLargeListFixture
{
    private const string PrefixListKey = @"Software\Policies\BWC-Oracle\Lists\Prefix";

    internal static void SeedPrefixList(GpeditSandbox sandbox, int count)
    {
        ArgumentNullException.ThrowIfNull(sandbox);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        var records = new List<(string Key, string Name, uint Type, byte[] Data)>(count + 2)
        {
            (GpeditSandbox.BasicsKey, "UserFlag", 4u, BitConverter.GetBytes(1u)),
            (GpeditSandbox.BasicsKey, "BothFlag", 4u, BitConverter.GetBytes(0u)),
        };
        for (int index = 0; index < count; index++)
        {
            string itemIndex = (index + 1).ToString(CultureInfo.InvariantCulture);
            string dataIndex = index.ToString("D4", CultureInfo.InvariantCulture);
            records.Add((
                PrefixListKey,
                "Item" + itemIndex,
                1u,
                System.Text.Encoding.Unicode.GetBytes($"value-{dataIndex}\0")));
        }

        sandbox.SeedRecords(GpoSide.User, records);
    }
}
